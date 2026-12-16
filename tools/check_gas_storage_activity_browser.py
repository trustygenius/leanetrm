"""Exercise reported storage inventory and monthly posting in an owned browser."""

import argparse
import os
import subprocess
from collections.abc import Callable
from pathlib import Path

from check_reference_editing import main as native_main
from owned_lifecycle_browser import build_assets, run
from preview_fixture import catalogue_fixture, fixture, trading_fixture


def storage_activity_fixture(root: Path) -> tuple:
    """Include a January close after the three synthetic contract days."""
    reference, market, security, manifest = fixture(root, fixing_frames=True)
    # Retain the January delivery contract on the December booking frame.
    # At the operating close the live curve starts with February.
    frames = manifest["frames"]
    operating = next(f for f in frames if f["at"] == "2021-01-15T08:00:00Z")
    for contracts in operating["curveContracts"].values():
        del contracts[0]
    manifest["frames"] = [f for f in frames if f["at"].startswith("2020-12-")]
    manifest["frames"].append(operating)
    return reference, market, security, manifest


def grant_storage_activity(query: Callable[[str], str]) -> None:
    """Give only the disposable workflow actor both operating responsibilities."""
    query(
        "INSERT INTO security.role_permissions SELECT id,p FROM security.roles "
        "CROSS JOIN unnest(ARRAY['ReadGasOperations','RecordGasOperations','PostGasStorageSettlements']) p "
        "WHERE code='trader' ON CONFLICT DO NOTHING;"
    )


def main() -> None:
    """Run the same booked storage workflow used by the recorder."""
    parser = argparse.ArgumentParser(description=__doc__)
    for name in ("pg-bin", "dotnet", "browser"):
        parser.add_argument("--" + name, type=Path, required=True)
    parser.add_argument("--no-build", action="store_true")
    args = parser.parse_args()
    os.environ["DOTNET"] = str(args.dotnet.resolve())
    children: list[subprocess.Popen[bytes]] = []
    if not args.no_build:
        build_assets(args.dotnet)

    def checks(query: Callable[[str], str], manifest: dict[str, object]) -> None:
        """Populate the new database and open the selected trade."""
        query(trading_fixture(manifest["catalogId"]))
        query(catalogue_fixture(manifest, "https://preview.invalid"))
        grant_storage_activity(query)
        run(
            query,
            manifest,
            args.dotnet,
            args.browser,
            children,
            {},
            "tests/browser/gas-storage-activity.mjs",
            worker_enabled=False,
        )

    native_main(
        checks=checks,
        arguments=["--pg-bin", str(args.pg_bin)],
        fixture_factory=storage_activity_fixture,
        cleanup_ready=lambda: not children,
    )


if __name__ == "__main__":
    main()
