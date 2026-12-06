"""Qualify F3 parcel source admission and retained statements in disposable PostgreSQL."""

from __future__ import annotations

import argparse
import json
import os
import sys
from collections.abc import Callable
from pathlib import Path
from uuid import uuid4

from check_crude_parcels import fixture
from check_reference_editing import main as native_main
from crude_fixture import REVISION
from crude_parcel_cost_budget_checks import run_checks as check_cost_budgets
from crude_parcel_cost_fixture import grant_financial_fixture
from crude_parcel_cost_history_checks import run_checks as check_cost_history
from crude_parcel_cost_source_admission_checks import (
    run_checks as check_source_admission,
)
from crude_parcel_cost_source_regressions import run_checks as check_source_regressions
from crude_parcel_cost_source_upgrade import run_checks as check_source_upgrade
from owned_lifecycle_browser import build_assets
from owned_lifecycle_browser import run as run_browser
from preview_fixture import catalogue_fixture, trade_booking, trading_fixture
from synthetic_side_calendars import side_calendar_policy


def main() -> None:
    """Run genuine native quantity operations and reviewed cost operations together."""
    parser = argparse.ArgumentParser(description=__doc__)
    for name in ("pg-bin", "dotnet", "browser"):
        parser.add_argument("--" + name, type=Path, required=True)
    parser.add_argument("--no-build", action="store_true")
    parser.add_argument(
        "--upgrade", action="store_true", help="Populate F2 before applying F3"
    )
    args = parser.parse_args()
    os.environ["DOTNET"] = str(args.dotnet.resolve())
    if not args.no_build:
        build_assets(args.dotnet.resolve())
    children: list[object] = []

    def checks(query: Callable[[str], str], manifest: dict[str, object]) -> None:
        """Publish synthetic native sources and qualify their exact cost outcomes."""
        catalog = str(manifest["catalogId"])
        previous = query(
            "SELECT id FROM market_data.catalogue_publications "
            f"WHERE catalog_id='{catalog}' ORDER BY publication_order DESC LIMIT 1;"
        )
        query(
            catalogue_fixture(
                manifest,
                "https://preview.invalid",
                role_revisions={"crude": REVISION},
                expected_head=previous or None,
                request_id=str(uuid4()),
            )
        )
        query(trading_fixture(catalog))
        grant_financial_fixture(query)
        if not args.upgrade:
            query(
                "INSERT INTO security.role_permissions SELECT id,'RecordParcelCosts' FROM security.roles WHERE code='trader';"
            )
        calendar = {
            "revision": {
                "catalogId": manifest["referenceCatalogId"],
                "revisionId": manifest["referenceRevisionId"],
            },
            "code": "test_utc_every_day",
        }
        root = Path(query("SHOW unix_socket_directories;")).resolve()
        packet = {
            "day": "2021-01-15",
            "python": sys.executable,
            "upgradeOnly": args.upgrade,
            "parties": trade_booking(),
            "bookId": query(
                f"SELECT id FROM trading.books WHERE catalog_id='{catalog}' ORDER BY id LIMIT 1;"
            ),
            "physicalCalendar": side_calendar_policy(
                calendar, delivery=True, observation=False, payment=False
            ),
            "cashCalendar": side_calendar_policy(
                calendar, delivery=True, observation=False, payment=True
            ),
            "reportPath": str(root / "parcel-costs.json"),
        }
        run_browser(
            query,
            manifest,
            args.dotnet.resolve(),
            args.browser.resolve(),
            children,
            packet,
            "tests/browser/crude-parcel-costs.mjs",
            worker_enabled=False,
            timeout=600,
        )
        report = json.loads((root / "parcel-costs.json").read_text())
        if args.upgrade:
            check_source_upgrade(query, manifest, report)
            return
        assert report["s1"]["total"] == "7100000"
        assert report["s1"]["remainingCost"] == "1775000"
        check_source_regressions(query, manifest, report)
        check_cost_history(query, manifest, report)
        check_source_admission(query, manifest, report)
        check_cost_budgets(query)
        print(
            "PASS F3 complete source admission and immutable cost statements",
            flush=True,
        )

    native_main(
        checks=checks,
        fixture_factory=fixture,
        arguments=["--pg-bin", str(args.pg_bin.resolve())],
        cleanup_ready=lambda: not children,
        through_migration="0492" if args.upgrade else None,
    )


if __name__ == "__main__":
    main()
