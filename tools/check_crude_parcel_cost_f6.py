"""Qualify F6 live HTTP/concurrency/structural CP09-CP26 invariants and live crude_parcels assistant E2E."""

from __future__ import annotations

import argparse
import os
from collections.abc import Callable
from pathlib import Path

from check_crude_parcel_cost_assistant import (
    run_checks as check_crude_parcel_cost_assistant,
)
from check_crude_parcels import fixture
from check_reference_editing import main as native_main
from crude_parcel_cost_f6_qualification import (
    owned_preview_api,
)
from crude_parcel_cost_f6_qualification import (
    run_live_checks as check_f6_live,
)
from crude_parcel_cost_fixture import prepare_crude_parcel_costs_fixture
from owned_lifecycle_browser import build_assets


def main() -> None:
    """Run F6 live HTTP invariants and dated crude_parcels assistant E2E in disposable PostgreSQL."""
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--pg-bin", required=True, type=Path)
    parser.add_argument("--dotnet", required=True, type=Path)
    parser.add_argument("--no-build", action="store_true")
    args = parser.parse_args()
    dotnet = args.dotnet.resolve()
    os.environ["DOTNET"] = str(dotnet)
    if not args.no_build:
        build_assets(dotnet)

    def checks(query: Callable[[str], str], manifest: dict[str, object]) -> None:
        packet = prepare_crude_parcel_costs_fixture(
            query, manifest, grant_record=True, include_python=False
        )
        with owned_preview_api(query, manifest, dotnet, with_fake_provider=True) as (
            url,
            fake_provider,
            proxy_trap,
        ):
            assert fake_provider is not None
            report = check_f6_live(url, query, manifest, packet)
            check_crude_parcel_cost_assistant(
                url, query, manifest, fake_provider, proxy_trap, report
            )
        print(
            "PASS F6 live CP09-CP26 invariants and dated crude_parcels assistant E2E",
            flush=True,
        )

    native_main(
        checks=checks,
        fixture_factory=fixture,
        arguments=["--pg-bin", str(args.pg_bin.resolve())],
    )


if __name__ == "__main__":
    main()
