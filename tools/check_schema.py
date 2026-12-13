"""Reuse stopped, fully migrated PostgreSQL clusters within one verification run."""

import argparse
import fcntl
import hashlib
import os
import shutil
import tempfile
from collections.abc import Callable, Iterator, Sequence
from pathlib import Path

# These previews change the inputs to the 0052 or 0215 upgrade probes, run
# additional migration checks, or apply a different chain. A test checks this
# list against the fixture setup and migration loop in run_preview.py.
CUSTOM_PREVIEWS = {
    "assistant_check",
    "assistant_runtime_check",
    "assistant_workspace_check",
    "cash_pnl_check",
    "close_risk_check",
    "close_risk_settings_upgrade_check",
    "connected_portfolio_check",
    "contract_dates_check",
    "contract_observation_curve_check",
    "curve_eligibility_check",
    "curve_marks_check",
    "curve_risk_upgrade_check",
    "ephemeral_context_check",
    "exchange_check",
    "execution_check",
    "fx_workspace_check",
    "gas_billing_check",
    "gas_charges_check",
    "gas_delivery_quantity_check",
    "gas_exercise_check",
    "gas_imbalance_check",
    "gas_in_term_check",
    "gas_indexed_check",
    "gas_pricing_check",
    "gas_swing_check",
    "gas_swing_workload_check",
    "historical_risk_check",
    "indexed_crude_check",
    "jobs_check",
    "lng_cargo_check",
    "market_dates_check",
    "monte_carlo_risk_check",
    "option_risk_settings_check",
    "physical_gas_check",
    "provider_adapters_check",
    "risk_pool_workload_check",
    "risk_report_check",
    "scheduled_swap_check",
    "structured_power_check",
    "vol_surface_otc_check",
    "vol_surface_svi_check",
    "vol_surface_valuation_check",
}


def preview_kind(args: argparse.Namespace, *, fixing_frames: bool) -> str | None:
    """Identify previews with identical schema preparation and probe fixtures."""
    if (
        not args.check
        or args.example != "standard"
        or any(vars(args).get(flag) for flag in CUSTOM_PREVIEWS)
    ):
        return None
    return "preview-fixings" if fixing_frames else "preview"


def _key(kind: str, pg_bin: Path, bootstrap: Path, chain: Sequence[Path]) -> str:
    digest = hashlib.sha256(f"{kind}\0{pg_bin.resolve()}\0".encode())
    for path in (bootstrap, *chain):
        content = path.read_bytes()
        digest.update(f"{path.name}\0{len(content)}\0".encode())
        digest.update(content)
    return digest.hexdigest()


def start_cluster(
    data: Path,
    bootstrap: Path,
    chain: Sequence[Path],
    *,
    kind: str | None,
    pg_bin: Path,
    start: Callable[[], None],
    stop: Callable[[], None],
    query: Callable[[str], object],
) -> Iterator[Path]:
    """Start a private cluster, yielding each migration the caller must apply.

    Exhaust the iterator before loading fixtures. The first compatible caller
    runs the original migration loop including its upgrade checks, then stops
    PostgreSQL before publishing a copy. Other callers start their own copies.
    The caller retains normal shutdown responsibility on success and on error.
    """
    directory = os.environ.get("OPENETRM_TEST_TEMPLATES")
    if kind is None or not directory:
        start()
        query(bootstrap.read_text())
        yield from chain
        return

    key = _key(kind, pg_bin, bootstrap, chain)
    root = Path(directory)
    template = root / key
    with (root / f"{key}.lock").open("a") as lock:
        fcntl.flock(lock, fcntl.LOCK_EX)
        reuse = template.is_dir()
        if not reuse:
            start()
            query(bootstrap.read_text())
            yield from chain
            stop()
            if (data / "postmaster.pid").exists():
                raise RuntimeError("Cannot snapshot a running PostgreSQL cluster")
            if key != _key(kind, pg_bin, bootstrap, chain):
                raise RuntimeError("Schema changed during migration")
            with tempfile.TemporaryDirectory(dir=root) as staging:
                copy = Path(staging) / "data"
                shutil.copytree(data, copy)
                copy.rename(template)
            print(f"Prepared migrated PostgreSQL template ({kind}).", flush=True)

    # The template is immutable once published. Never start it in place.
    if reuse:
        shutil.copytree(template, data)
        print(f"Copied migrated PostgreSQL template ({kind}).", flush=True)
    start()
