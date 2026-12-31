"""Qualify F3-F6 parcel source admission, late freight revisions, shared UI workspace and SQL invariants in disposable PostgreSQL."""

from __future__ import annotations

import argparse
import json
import os
from collections.abc import Callable
from contextlib import nullcontext
from pathlib import Path

from check_crude_parcels import fixture
from check_reference_editing import main as native_main
from crude_parcel_cost_budget_checks import run_checks as check_cost_budgets
from crude_parcel_cost_f6_qualification import run_sql_checks as check_f6_sql
from crude_parcel_cost_f6_upgrade import indexed_crude_fixture, pre_release_reader
from crude_parcel_cost_f6_upgrade import (
    run_0491_full_history_upgrade_checks as check_0491_full_history_upgrade,
)
from crude_parcel_cost_fixture import prepare_crude_parcel_costs_fixture
from crude_parcel_cost_freight_checks import run_checks as check_freight_corrections
from crude_parcel_cost_freight_upgrade import run_checks as check_freight_upgrade
from crude_parcel_cost_history_checks import run_checks as check_cost_history
from crude_parcel_cost_source_admission_checks import (
    run_checks as check_source_admission,
)
from crude_parcel_cost_source_regressions import run_checks as check_source_regressions
from crude_parcel_cost_source_upgrade import run_checks as check_source_upgrade
from crude_parcel_cost_workspace_checks import (
    run_0535_to_0537_upgrade_checks as check_0535_to_0537_upgrade,
)
from crude_parcel_cost_workspace_checks import run_checks as check_workspace
from crude_parcel_cost_workspace_checks import (
    run_upgrade_checks as check_workspace_upgrade,
)
from owned_lifecycle_browser import build_assets
from owned_lifecycle_browser import run as run_browser


def main() -> None:
    """Run genuine native quantity operations, reviewed cost operations, F5 workspace UI and F6 SQL checks."""
    parser = argparse.ArgumentParser(description=__doc__)
    for name in ("pg-bin", "dotnet", "browser"):
        parser.add_argument("--" + name, type=Path, required=True)
    parser.add_argument("--no-build", action="store_true")
    parser.add_argument(
        "--upgrade",
        action="store_true",
        help="Verify populated F2, F3 and F5 upgrades and preserve pre-cost history from 0491 through the latest migration",
    )
    args = parser.parse_args()
    os.environ["DOTNET"] = str(args.dotnet.resolve())
    if not args.no_build:
        build_assets(args.dotnet.resolve())
    children: list[object] = []

    def checks(query: Callable[[str], str], manifest: dict[str, object]) -> None:
        """Publish synthetic native sources and qualify their exact cost outcomes."""
        root = Path(query("SHOW unix_socket_directories;")).resolve()
        packet = prepare_crude_parcel_costs_fixture(
            query,
            manifest,
            grant_record=not args.upgrade,
            include_python=True,
        ) | {
            "upgradeOnly": args.upgrade,
            "reportPath": str(root / "parcel-costs.json"),
        }
        with pre_release_reader(query) if args.upgrade else nullcontext():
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
            check_freight_upgrade(query, manifest, report)
            check_workspace_upgrade(query, manifest, report)
            return
        assert report["s1"]["total"] == "7100000"
        assert report["s1"]["remainingCost"] == "1775000"
        check_source_regressions(query, manifest, report)
        check_cost_history(query, manifest, report)
        check_source_admission(query, manifest, report)
        check_cost_budgets(query)
        check_freight_corrections(query, manifest, report)
        check_workspace(query, manifest, report)
        check_f6_sql(query, manifest, report)
        print(
            "PASS F3-F6 complete source admission, immutable cost statements, late freight corrections, SQL workspace and direct-SQL invariants",
            flush=True,
        )

    native_main(
        checks=checks,
        fixture_factory=fixture,
        arguments=["--pg-bin", str(args.pg_bin.resolve())],
        cleanup_ready=lambda: not children,
        through_migration="0492" if args.upgrade else None,
    )

    if args.upgrade:
        native_main(
            checks=check_0535_to_0537_upgrade,
            fixture_factory=fixture,
            arguments=["--pg-bin", str(args.pg_bin.resolve())],
            through_migration="0535",
        )
        native_main(
            checks=lambda query, manifest: check_0491_full_history_upgrade(
                query, manifest, args.dotnet.resolve()
            ),
            fixture_factory=indexed_crude_fixture,
            arguments=["--pg-bin", str(args.pg_bin.resolve())],
            through_migration="0491",
        )
        return

    ui_children: list[object] = []

    def ui_checks(query: Callable[[str], str], manifest: dict[str, object]) -> None:
        """Exercise the shared F5 practitioner UI acceptance workflow in an isolated DB."""
        packet = prepare_crude_parcel_costs_fixture(
            query, manifest, grant_record=True, include_python=True
        )
        run_browser(
            query,
            manifest,
            args.dotnet.resolve(),
            args.browser.resolve(),
            ui_children,
            packet,
            "tests/browser/crude-parcel-costs-ui.mjs",
            worker_enabled=False,
            timeout=300,
        )

    native_main(
        checks=ui_checks,
        fixture_factory=fixture,
        arguments=["--pg-bin", str(args.pg_bin.resolve())],
        cleanup_ready=lambda: not ui_children,
    )


if __name__ == "__main__":
    main()
