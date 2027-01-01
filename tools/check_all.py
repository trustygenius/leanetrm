#!/usr/bin/env python3
"""Run the synthetic verification suites with explicitly supplied local tools."""
import argparse
import os
import shutil
import subprocess
import sys
import tempfile
import threading
import time
from collections import deque
from collections.abc import Callable, Mapping, Sequence
from concurrent.futures import ThreadPoolExecutor, as_completed
from contextlib import ExitStack
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
CHECK_PROJECTS = (
    ("tests/OpenEtrm.MarketData.Checks/OpenEtrm.MarketData.Checks.csproj", ()),
    (
        "tests/OpenEtrm.MarketData.Checks/OpenEtrm.MarketData.Checks.csproj",
        ("--futures-options",),
    ),
    (
        "tests/OpenEtrm.MarketData.Checks/OpenEtrm.MarketData.Checks.csproj",
        ("--spread-options",),
    ),
    (
        "tests/OpenEtrm.MarketData.Checks/OpenEtrm.MarketData.Checks.csproj",
        ("--unit-reuse",),
    ),
    (
        "tests/OpenEtrm.MarketData.Checks/OpenEtrm.MarketData.Checks.csproj",
        ("--exercise-rights",),
    ),
    (
        "tests/OpenEtrm.MarketData.Checks/OpenEtrm.MarketData.Checks.csproj",
        ("--gas-swing",),
    ),
    (
        "tests/OpenEtrm.MarketData.Checks/OpenEtrm.MarketData.Checks.csproj",
        ("--vol-surface",),
    ),
    (
        "tests/OpenEtrm.MarketData.Checks/OpenEtrm.MarketData.Checks.csproj",
        ("--curve-shock-defaults",),
    ),
    (
        "tests/OpenEtrm.MarketData.Checks/OpenEtrm.MarketData.Checks.csproj",
        ("--vol-surface-definitions",),
    ),
    (
        "tests/OpenEtrm.MarketData.Checks/OpenEtrm.MarketData.Checks.csproj",
        ("--vol-surface-valuation",),
    ),
    (
        "tests/OpenEtrm.MarketData.Checks/OpenEtrm.MarketData.Checks.csproj",
        ("--vol-surface-shocks",),
    ),
    (
        "tests/OpenEtrm.MarketData.Checks/OpenEtrm.MarketData.Checks.csproj",
        ("--vol-surface-sticky-moneyness",),
    ),
    (
        "tests/OpenEtrm.MarketData.Checks/OpenEtrm.MarketData.Checks.csproj",
        ("--vol-surface-model-slice-vegas",),
    ),
    (
        "tests/OpenEtrm.MarketData.Checks/OpenEtrm.MarketData.Checks.csproj",
        ("--vol-surface-svi-arbitrage",),
    ),
    (
        "tests/OpenEtrm.MarketData.Checks/OpenEtrm.MarketData.Checks.csproj",
        ("--vol-surface-otc-coordinates",),
    ),
    (
        "tests/OpenEtrm.MarketData.Checks/OpenEtrm.MarketData.Checks.csproj",
        ("--curve-vol-term-structures",),
    ),
    (
        "tests/OpenEtrm.MarketData.Checks/OpenEtrm.MarketData.Checks.csproj",
        ("--gas-storage-extrinsic",),
    ),
    (
        "tests/OpenEtrm.MarketData.Checks/OpenEtrm.MarketData.Checks.csproj",
        ("--gas-storage-in-term",),
    ),
    (
        "tests/OpenEtrm.MarketData.Checks/OpenEtrm.MarketData.Checks.csproj",
        ("--gas-storage-facility-alloc",),
    ),
    (
        "tests/OpenEtrm.MarketData.Checks/OpenEtrm.MarketData.Checks.csproj",
        ("--gas-storage-owned-bridge",),
    ),
    (
        "tests/OpenEtrm.MarketData.Checks/OpenEtrm.MarketData.Checks.csproj",
        ("--thermal-toll-extrinsic",),
    ),
    (
        "tests/OpenEtrm.MarketData.Checks/OpenEtrm.MarketData.Checks.csproj",
        ("--battery-extrinsic",),
    ),
    (
        "tests/OpenEtrm.MarketData.Checks/OpenEtrm.MarketData.Checks.csproj",
        ("--calendar-policy",),
    ),
    (
        "tests/OpenEtrm.MarketData.Checks/OpenEtrm.MarketData.Checks.csproj",
        ("--payment-date-policy",),
    ),
    (
        "tests/OpenEtrm.MarketData.Checks/OpenEtrm.MarketData.Checks.csproj",
        ("--schedule-pivot",),
    ),
    (
        "tests/OpenEtrm.MarketData.Checks/OpenEtrm.MarketData.Checks.csproj",
        ("--fx-reporting",),
    ),
    (
        "tests/OpenEtrm.MarketData.Checks/OpenEtrm.MarketData.Checks.csproj",
        ("--regional",),
    ),
    ("tests/OpenEtrm.Rates.Checks/OpenEtrm.Rates.Checks.csproj", ()),
    ("tests/OpenEtrm.Shared.Checks/OpenEtrm.Shared.Checks.csproj", ()),
    ("tests/OpenEtrm.Api.Checks/OpenEtrm.Api.Checks.csproj", ("--context-resolution",)),
    ("tests/OpenEtrm.Api.Checks/OpenEtrm.Api.Checks.csproj", ("--read-references",)),
    ("tests/OpenEtrm.Api.Checks/OpenEtrm.Api.Checks.csproj", ("--schedules",)),
    ("tests/OpenEtrm.Api.Checks/OpenEtrm.Api.Checks.csproj", ("--schedule-pivots",)),
    (
        "tests/OpenEtrm.Api.Checks/OpenEtrm.Api.Checks.csproj",
        ("--swap-lifecycle-schedule-api",),
    ),
    ("tests/OpenEtrm.Api.Checks/OpenEtrm.Api.Checks.csproj", ("--power-hedge",)),
    ("tests/OpenEtrm.Api.Checks/OpenEtrm.Api.Checks.csproj", ("--async-reads",)),
    ("tests/OpenEtrm.Api.Checks/OpenEtrm.Api.Checks.csproj", ("--assistant-prompts",)),
    ("tests/OpenEtrm.Api.Checks/OpenEtrm.Api.Checks.csproj", ("--published-clock",)),
    ("tests/OpenEtrm.Api.Checks/OpenEtrm.Api.Checks.csproj", ("--calendar-authoring",)),
    ("tests/OpenEtrm.Api.Checks/OpenEtrm.Api.Checks.csproj", ("--gas-ticket",)),
    ("tests/OpenEtrm.Api.Checks/OpenEtrm.Api.Checks.csproj", ("--gas-payment-split",)),
    (
        "tests/OpenEtrm.Api.Checks/OpenEtrm.Api.Checks.csproj",
        ("--fx-reporting-selection",),
    ),
    (
        "tests/OpenEtrm.Api.Checks/OpenEtrm.Api.Checks.csproj",
        ("--crude-indexed-commands",),
    ),
    ("tests/OpenEtrm.Api.Checks/OpenEtrm.Api.Checks.csproj", ("--crude-parcels",)),
    ("tests/OpenEtrm.Api.Checks/OpenEtrm.Api.Checks.csproj", ("--crude-parcel-costs",)),
    (
        "tests/OpenEtrm.Api.Checks/OpenEtrm.Api.Checks.csproj",
        ("--lng-certified-commands",),
    ),
    ("tests/OpenEtrm.Api.Checks/OpenEtrm.Api.Checks.csproj", ("--curve-mark-editor",)),
    ("tests/OpenEtrm.Api.Checks/OpenEtrm.Api.Checks.csproj", ("--historical-risk",)),
    ("tests/OpenEtrm.Api.Checks/OpenEtrm.Api.Checks.csproj", ("--monte-carlo-risk",)),
    (
        "tests/OpenEtrm.Api.Checks/OpenEtrm.Api.Checks.csproj",
        ("--risk-report-encoding",),
    ),
    (
        "tests/OpenEtrm.Api.Checks/OpenEtrm.Api.Checks.csproj",
        ("--position-adjustment",),
    ),
    (
        "tests/OpenEtrm.MarketData.Checks/OpenEtrm.MarketData.Checks.csproj",
        ("--hybrid-monte-carlo-risk",),
    ),
    (
        "tests/OpenEtrm.MarketData.Checks/OpenEtrm.MarketData.Checks.csproj",
        ("--execution-commissions",),
    ),
    (
        "tests/OpenEtrm.Api.Checks/OpenEtrm.Api.Checks.csproj",
        ("--execution-broker-submissions",),
    ),
    (
        "tests/OpenEtrm.MarketData.Checks/OpenEtrm.MarketData.Checks.csproj",
        ("--exchange-connectors",),
    ),
    (
        "tests/OpenEtrm.MarketData.Checks/OpenEtrm.MarketData.Checks.csproj",
        ("--margin-adapters",),
    ),
    (
        "tests/OpenEtrm.Api.Checks/OpenEtrm.Api.Checks.csproj",
        ("--exchange-connectors",),
    ),
    ("tests/OpenEtrm.Api.Checks/OpenEtrm.Api.Checks.csproj", ("--margin-proxies",)),
    (
        "tests/OpenEtrm.Api.Checks/OpenEtrm.Api.Checks.csproj",
        ("--vol-surface-close-sweeps",),
    ),
    (
        "tests/OpenEtrm.Api.Checks/OpenEtrm.Api.Checks.csproj",
        ("--vol-surface-sticky-moneyness",),
    ),
    (
        "tests/OpenEtrm.Api.Checks/OpenEtrm.Api.Checks.csproj",
        ("--vol-surface-model-slice-vegas",),
    ),
    (
        "tests/OpenEtrm.Api.Checks/OpenEtrm.Api.Checks.csproj",
        ("--vol-surface-svi-arbitrage",),
    ),
    (
        "tests/OpenEtrm.Api.Checks/OpenEtrm.Api.Checks.csproj",
        ("--vol-surface-otc-coordinates",),
    ),
    (
        "tests/OpenEtrm.Api.Checks/OpenEtrm.Api.Checks.csproj",
        ("--curve-vol-term-structures",),
    ),
    (
        "tests/OpenEtrm.Api.Checks/OpenEtrm.Api.Checks.csproj",
        ("--gas-storage-extrinsic",),
    ),
    (
        "tests/OpenEtrm.Api.Checks/OpenEtrm.Api.Checks.csproj",
        ("--gas-storage-draft",),
    ),
    (
        "tests/OpenEtrm.Api.Checks/OpenEtrm.Api.Checks.csproj",
        ("--thermal-toll-extrinsic",),
    ),
    (
        "tests/OpenEtrm.Api.Checks/OpenEtrm.Api.Checks.csproj",
        ("--battery-extrinsic",),
    ),
    ("tests/OpenEtrm.Api.Checks/OpenEtrm.Api.Checks.csproj", ("--programmatic-api",)),
    (
        "tests/OpenEtrm.MarketData.Checks/OpenEtrm.MarketData.Checks.csproj",
        ("--p48b-slab-codec",),
    ),
    (
        "tests/OpenEtrm.Api.Checks/OpenEtrm.Api.Checks.csproj",
        ("--p48b-slab-store",),
    ),
    (
        "tests/OpenEtrm.Api.Checks/OpenEtrm.Api.Checks.csproj",
        ("--p48ab-api",),
    ),
    (
        "tests/OpenEtrm.MarketData.Checks/OpenEtrm.MarketData.Checks.csproj",
        ("--iso-topology",),
    ),
    ("tests/OpenEtrm.Api.Checks/OpenEtrm.Api.Checks.csproj", ("--iso-topology",)),
    ("tests/OpenEtrm.Api.Checks/OpenEtrm.Api.Checks.csproj", ("--perspectives",)),
    ("tests/OpenEtrm.Api.Checks/OpenEtrm.Api.Checks.csproj", ("--trade-changes",)),
    ("tests/OpenEtrm.Api.Checks/OpenEtrm.Api.Checks.csproj", ("--document-scanner",)),
    ("tests/OpenEtrm.Api.Checks/OpenEtrm.Api.Checks.csproj", ("--office-files",)),
    (
        "tests/OpenEtrm.MarketData.Checks/OpenEtrm.MarketData.Checks.csproj",
        ("--iso-ftr",),
    ),
    (
        "tests/OpenEtrm.MarketData.Checks/OpenEtrm.MarketData.Checks.csproj",
        ("--iso-ftr-slice3",),
    ),
    (
        "tests/OpenEtrm.MarketData.Checks/OpenEtrm.MarketData.Checks.csproj",
        ("--iso-virtuals",),
    ),
    ("tests/OpenEtrm.Api.Checks/OpenEtrm.Api.Checks.csproj", ("--iso-ftr",)),
)


GROUPS = ('workspace', 'reference', 'standard', 'exchange', 'assistant', 'risk',
          'trading', 'lifecycle', 'physical', 'gas', 'gas-native', 'gas-browser',
          'portfolio', 'settlement', 'ppa', 'recovery')
SHARED_GROUPS = ('repository', 'frontend', 'managed', 'database')
ALL_GROUPS = (*SHARED_GROUPS, *GROUPS)
LIFECYCLE_JOBS = ("lifecycle-actions", "lifecycle-delivery")
INTEGRATION_JOBS = (*GROUPS, *LIFECYCLE_JOBS)


def matrix_groups(groups: Sequence[str]) -> list[str]:
    """Expand the selected lifecycle group only at the CI scheduling boundary."""
    return [
        job
        for group in groups
        for job in (LIFECYCLE_JOBS if group == "lifecycle" else (group,))
    ]


def lifecycle_job(command: Sequence[str]) -> str:
    """Keep margin, physical delivery and gas checks together, including browsers."""
    helper = Path(command[1]).stem
    delivery = helper.startswith(
        ("check_futures_", "check_physical_", "check_selected_physical_", "check_gas_")
    ) or ("--kind" in command and command[command.index("--kind") + 1] == "physical")
    return "lifecycle-delivery" if delivery else "lifecycle-actions"


def copy_checkout(destination: Path, *, source: Path = ROOT) -> None:
    """Copy tracked and unignored files so each lane builds and runs in its own tree."""
    destination.mkdir(parents=True, exist_ok=True)
    git_env = {
        key: value
        for key, value in os.environ.items()
        if key not in ("GIT_DIR", "GIT_WORK_TREE", "GIT_INDEX_FILE", "GIT_COMMON_DIR")
    }
    names = subprocess.check_output(
        ["git", "ls-files", "--cached", "--others", "--exclude-standard", "-z"],
        cwd=source,
        env=git_env,
    )
    for name in dict.fromkeys(filter(None, names.split(b"\0"))):
        original = source / os.fsdecode(name)
        if original.is_symlink() or original.is_file():
            # A tracked file can be deleted in the working tree.
            copy = destination / os.fsdecode(name)
            copy.parent.mkdir(parents=True, exist_ok=True)
            shutil.copy2(original, copy, follow_symlinks=False)


def run_lanes(
    preparation: Sequence[tuple[str, list[str]]],
    checks: Sequence[tuple[str, list[str]]],
    jobs: int,
    environment: Mapping[str, str],
    run: Callable[..., object],
    checkout: Callable[[Path], object],
) -> None:
    """Run the checks in `jobs` concurrent lanes.

    Each lane owns a copy of the checkout, prepares it, then takes the next
    unstarted check until none remains. Lanes share no build output, so a check
    that rebuilds or publishes a project cannot disturb another lane. A failure
    lets running checks finish, starts no further check and is raised.
    """
    pending = deque(checks)
    queue_lock = threading.Lock()
    printing = threading.Lock()
    stop = threading.Event()

    def execute(lane: int, root: Path, label: str, command: list[str]) -> None:
        started = time.monotonic()
        with printing:
            print(f"START {label} [lane {lane}]", flush=True)
        failed = False
        with tempfile.TemporaryFile() as output:
            try:
                run(
                    command,
                    cwd=root,
                    env=environment,
                    check=True,
                    stdout=output,
                    stderr=subprocess.STDOUT,
                )
            except BaseException:
                # Signal sibling lanes before blocking on printing.
                failed = True
                stop.set()
                raise
            finally:
                output.seek(0)
                text = output.read().decode(errors="replace")
                if text and not text.endswith("\n"):
                    text += "\n"
                heading = "FAIL" if failed else "CHECK"
                with printing:
                    print(
                        f"{heading} {label} [lane {lane}, {time.monotonic() - started:.0f}s]"
                    )
                    print(text, end="", flush=True)

    def work(lane: int, root: Path) -> None:
        try:
            if stop.is_set():
                return
            try:
                checkout(root)
            except BaseException as failure:
                stop.set()
                with printing:
                    print(
                        f"FAIL checkout [lane {lane}]: {type(failure).__name__}: {failure}",
                        flush=True,
                    )
                raise
            for label, command in preparation:
                if stop.is_set():
                    return
                execute(lane, root, label, command)
            while True:
                with queue_lock:
                    if stop.is_set() or not pending:
                        return
                    label, command = pending.popleft()
                execute(lane, root, label, command)
        except BaseException:
            stop.set()
            raise

    first_failure: BaseException | None = None
    with (
        tempfile.TemporaryDirectory(
            prefix="openetrm-lanes-", ignore_cleanup_errors=True
        ) as directory,
        ThreadPoolExecutor(max_workers=jobs) as pool,
    ):
        futures = [
            pool.submit(work, number, Path(directory) / f"lane-{number}")
            for number in range(1, jobs + 1)
        ]
        try:
            for future in as_completed(futures):
                if (failure := future.exception()) is None:
                    continue
                if first_failure is None:
                    first_failure = failure
                else:
                    with printing:
                        print(
                            f"FAIL additional lane error: {type(failure).__name__}: {failure}",
                            flush=True,
                        )
                    if not isinstance(failure, Exception) and isinstance(
                        first_failure, Exception
                    ):
                        first_failure = failure
        except BaseException:
            stop.set()
            raise
    if first_failure is not None:
        raise first_failure


def run_checks(
    pg_bin: Path,
    dotnet: Path,
    browser: Path,
    *,
    group: str = "all",
    jobs: int = 1,
    run: Callable[..., object] = subprocess.run,
    checkout: Callable[[Path], object] = copy_checkout,
) -> None:
    """Run the selected verification group sequentially or in concurrent lanes."""
    if group not in ("all", *ALL_GROUPS, *LIFECYCLE_JOBS):
        raise ValueError(f"Unknown verification group: {group}")
    if jobs < 1:
        raise ValueError("--jobs must be at least 1.")
    if jobs > 1 and group in ("all", "repository"):
        raise ValueError(
            f"--jobs above 1 is not supported for --group {group}; "
            "use a lane-capable verification group or --jobs 1."
        )
    if not __debug__ or os.environ.get("PYTHONOPTIMIZE") not in (None, "", "0"):
        raise ValueError("Python assertions must remain enabled for verification.")
    environment = {
        **os.environ,
        "DOTNET_CLI_TELEMETRY_OPTOUT": "1",
        "DOTNET_NOLOGO": "1",
        "CHROME_BIN": str(browser),
        "OPENETRM_CHECK_BROWSER": str(browser),
        "DOTNET": str(dotnet),
    }

    selected: list[tuple[bool, str, list[str]]] = []

    def check(
        label: str,
        command: list[str],
        *,
        suite: str = "repository",
        prepares: bool = False,
    ) -> None:
        """Select a command; `prepares` marks setup each concurrent lane repeats."""
        if group in LIFECYCLE_JOBS and suite == "lifecycle":
            suite = lifecycle_job(command)
        if group == "all" or suite == group:
            selected.append((prepares, label, command))

    check('verification runner', [sys.executable, '-m', 'unittest', 'discover',
                                  '-s', 'tests', '-p', 'test_*.py'])
    check('PostgreSQL major upgrade and retained history',
          [sys.executable, 'tools/check_postgresql_upgrade.py'], suite='recovery')
    check('independent settlement specification', [sys.executable, '-m', 'unittest', 'discover', '-s', 'specs/settlement', '-v'])
    check('standalone dependencies', [sys.executable, 'tools/check_standalone.py'])
    if group in ('all','reference','trading','ppa','portfolio'):
        regional_group='reference' if group=='all' else group
        check('locked regional seed restore',[str(dotnet),'restore','tools/OpenEtrm.Seed/OpenEtrm.Seed.csproj','--locked-mode'],suite=regional_group,prepares=True)
        check('regional seed build',[str(dotnet),'build','tools/OpenEtrm.Seed/OpenEtrm.Seed.csproj','--no-restore'],suite=regional_group,prepares=True)
    check('owned process cleanup', [sys.executable, 'tools/check_owned_process.py'])
    check('owned browser readiness', ['node', '--test', 'tests/browser/owned-browser.test.mjs', 'tests/browser/recalculations.test.mjs', 'tests/browser/gas-ticket.test.mjs', 'tests/browser/booking-release.test.mjs'])
    check('feature video capture', ['node', '--test', 'tests/browser/feature-video.test.mjs'])
    check('hosted diagnostic request guards', ['node', '--test', 'tests/browser/hosted-benchmark.test.mjs', 'tests/browser/hosted-fence.test.mjs'])
    # Each integration checkout builds its own assets; shared behavior checks
    # execute only in their named groups.
    if group in ('database', *INTEGRATION_JOBS):
        check('locked frontend install', ['npm', 'ci', '--prefix', 'web', '--ignore-scripts'], suite=group, prepares=True)
        check('frontend build', ['npm', 'run', 'build', '--prefix', 'web'], suite=group, prepares=True)
        for project in (
            "tests/OpenEtrm.Api.Checks/OpenEtrm.Api.Checks.csproj",
            "src/OpenEtrm.Worker/OpenEtrm.Worker.csproj",
            "tests/OpenEtrm.MarketData.Checks/OpenEtrm.MarketData.Checks.csproj",
        ):
            check(
                f"locked integration restore: {Path(project).stem}",
                [str(dotnet), "restore", project, "--locked-mode"],
                suite=group,
                prepares=True,
            )
            check(
                f"integration build: {Path(project).stem}",
                [str(dotnet), "build", project, "--no-restore"],
                suite=group,
                prepares=True,
            )
    check(
        "locked frontend install",
        ["npm", "ci", "--prefix", "web", "--ignore-scripts"],
        suite="frontend",
        prepares=True,
    )
    check(
        "frontend build and checks",
        ["npm", "test", "--prefix", "web"],
        suite="frontend",
    )
    for project in dict.fromkeys(project for project, _ in CHECK_PROJECTS):
        check(
            f"locked restore: {Path(project).stem}",
            [str(dotnet), "restore", project, "--locked-mode"],
            suite="managed",
            prepares=True,
        )
        check(
            f"managed build: {Path(project).stem}",
            [str(dotnet), "build", project, "--no-restore"],
            suite="managed",
            prepares=True,
        )
    api_checks = "tests/OpenEtrm.Api.Checks/OpenEtrm.Api.Checks.csproj"
    market_checks = "tests/OpenEtrm.MarketData.Checks/OpenEtrm.MarketData.Checks.csproj"

    def managed(label: str, project: str, *arguments: str) -> None:
        """Run a mode of a project already built in this checkout."""
        command = [str(dotnet), "run", "--no-build", "--project", project]
        if arguments:
            command.extend(["--", *arguments])
        check(label, command, suite="managed")

    for project, arguments in CHECK_PROJECTS:
        managed(" ".join((Path(project).stem, *arguments)), project, *arguments)
    for argument in (
        "--power-flat",
        "--power-atc",
        "--power-product-averages",
        "--power-interval-quantities",
        "--ppa-sides",
    ):
        managed("native power " + argument, market_checks, argument)
    managed("power worker admission", api_checks, "--close-risk")
    check('independent Monte Carlo generator and quantile intervals',[sys.executable,'tools/check_monte_carlo_numerics.py','--dotnet',str(dotnet)], suite='managed')
    check('independent gas swing finite-grid and analytic references',
          [sys.executable, 'tools/check_gas_swing_unit_numerics.py', '--dotnet', str(dotnet)], suite='managed')
    worker_project='src/OpenEtrm.Worker/OpenEtrm.Worker.csproj'
    check('locked worker restore',[str(dotnet),'restore',worker_project,'--locked-mode'], suite='managed', prepares=True)
    check('independent worker build',[str(dotnet),'build',worker_project,'--no-restore'], suite='managed', prepares=True)
    check('running lifecycle schedulers and explicit demo policies',
          [sys.executable,'tools/run_preview.py','--pg-bin',str(pg_bin),'--dotnet',str(dotnet),'--no-build','--scheduler-check'],suite='lifecycle')
    check('isolated database login boundaries',[sys.executable,'tools/check_database_login_boundaries.py',
          '--pg-bin',str(pg_bin),'--dotnet',str(dotnet),'--no-build'], suite='database')
    managed("managed automation contracts", api_checks, "--automation")
    managed("managed live context contracts", api_checks, "--live-calculation")
    managed("managed private reference intake", api_checks, "--reference-intake")
    managed("managed issue tracker adapter", api_checks, "--issue-tracker")
    managed("managed preview data", api_checks, "--preview-data")
    managed(
        "managed side observation compatibility",
        api_checks,
        "--side-observation-compatibility",
    )
    check('owned automation database',[sys.executable,'tools/check_automation.py','--pg-bin',str(pg_bin),'--dotnet',str(dotnet)], suite='database')
    check('owned operating settings database',[sys.executable,'tools/check_operating_settings.py','--pg-bin',str(pg_bin)], suite='database')
    check(
        'changes to booked trades that a second person approves',
        [sys.executable, 'tools/check_trade_changes.py', '--pg-bin', str(pg_bin)],
        suite='database',
    )
    check('owned issue report database',[sys.executable,'tools/check_issue_reports.py','--pg-bin',str(pg_bin)], suite='database')
    check(
        "populated parcel cost-scope upgrade",
        [
            sys.executable,
            "tools/check_crude_parcel_cost_upgrade.py",
            "--pg-bin",
            str(pg_bin),
        ],
        suite="physical",
    )
    check('owned operating facility versions',[sys.executable,'tools/check_operating_facilities.py','--pg-bin',str(pg_bin)],suite='physical')
    for helper, label in (
        (
            "check_operating_schedule_storage",
            "operating schedule grammar and predecessor contracts",
        ),
        ("check_operating_trades", "native operating-right admission"),
        ("check_rec_inventory", "evidenced certificate ownership and conservation"),
        ("check_rec_forward_storage", "native certificate forward admission"),
        ("check_heat_rate_call_storage", "native heat-rate call option admission"),
        ("check_spread_mark_storage", "native spread-option mark publication"),
        ("check_bilateral_desk", "bilateral agreement and credit admission"),
        (
            "check_document_register",
            "document register, scan receipts and per-kind authority",
        ),
        ("check_facility_desk", "commercial facility pricing and operating limits"),
    ):
        check(label,[sys.executable,f'tools/{helper}.py','--pg-bin',str(pg_bin)],suite='physical')
    check(
        "gas storage booking, settlement, title and mixed holdings",
        [
            sys.executable,
            "tools/check_gas_storage_contract_storage.py",
            "--pg-bin",
            str(pg_bin),
            "--dotnet",
            str(dotnet),
        ],
        suite="physical",
    )
    check('native volatility-fit admission expiry',[sys.executable,'tools/check_vol_surface_admission_expiry.py','--pg-bin',str(pg_bin)], suite='database')
    check('native volatility surface definitions and defaults',[sys.executable,'tools/check_vol_surface_definitions.py','--pg-bin',str(pg_bin)], suite='database')
    check('native volatility surface bindings and worker pinning',[sys.executable,'tools/check_vol_surface_bindings.py','--pg-bin',str(pg_bin)], suite='database')
    check(
        "native volatility surface revised inputs under an adversarial planner (0545)",
        [
            sys.executable,
            "tools/check_vol_surface_inputs_revised.py",
            "--pg-bin",
            str(pg_bin),
        ],
        suite="database",
    )
    check('native volatility surface shocks and relative defaults',[sys.executable,'tools/check_vol_surface_shocks.py','--pg-bin',str(pg_bin)], suite='database')
    check('native volatility surface close sweeps',[sys.executable,'tools/check_vol_surface_close_sweeps.py','--pg-bin',str(pg_bin)], suite='database')
    check('native volatility surface sticky moneyness',[sys.executable,'tools/check_vol_surface_sticky_moneyness.py','--pg-bin',str(pg_bin)], suite='database')
    check('native volatility surface model-parameter and per-slice vegas',[sys.executable,'tools/check_vol_surface_model_slice_vegas.py','--pg-bin',str(pg_bin)], suite='database')
    check(
        "native curve volatility term structures and ATM bindings (0486)",
        [
            sys.executable,
            "tools/check_curve_vol_term_structures.py",
            "--pg-bin",
            str(pg_bin),
        ],
        suite="database",
    )
    check(
        "native Raw SVI and static-arbitrage policies (0525)",
        [
            sys.executable,
            "tools/check_vol_surface_svi_arbitrage.py",
            "--pg-bin",
            str(pg_bin),
        ],
        suite="database",
    )
    check(
        "native off-anchor / OTC volatility surface coordinate policies (0539)",
        [
            sys.executable,
            "tools/check_vol_surface_otc_coordinates.py",
            "--pg-bin",
            str(pg_bin),
        ],
        suite="database",
    )
    check(
        "native extrinsic commercial gas storage valuation policies (0540)",
        [
            sys.executable,
            "tools/check_gas_storage_extrinsic.py",
            "--pg-bin",
            str(pg_bin),
        ],
        suite="database",
    )
    check(
        "native extrinsic thermal tolling valuation policies (0542)",
        [
            sys.executable,
            "tools/check_thermal_toll_extrinsic.py",
            "--pg-bin",
            str(pg_bin),
        ],
        suite="database",
    )
    check(
        "native extrinsic battery valuation policies (0543)",
        [
            sys.executable,
            "tools/check_battery_extrinsic.py",
            "--pg-bin",
            str(pg_bin),
        ],
        suite="database",
    )
    check('single-pass permission dispatch (0475)',[sys.executable,'tools/check_permission_dispatch.py','--pg-bin',str(pg_bin)], suite='database')
    check(
        "a request looks up its permissions once (0585)",
        [
            sys.executable,
            "tools/check_request_permissions.py",
            "--pg-bin",
            str(pg_bin),
        ],
        suite="database",
    )
    check(
        "official trade ledger boundary over booked futures (0490)",
        [sys.executable, "tools/check_trade_ledger.py", "--pg-bin", str(pg_bin)],
        suite="database",
    )
    check(
        "packed FTR curve-grid slabs, partitioning and statement-level guards (0504)",
        [
            sys.executable,
            "tools/check_curve_grid_slabs.py",
            "--pg-bin",
            str(pg_bin),
            "--dotnet",
            str(dotnet),
            "--no-build",
        ],
        suite="database",
    )
    check(
        "binary64 risk receipts, sealed curve-model cache and curve-grid slab routes (0523)",
        [
            sys.executable,
            "tools/check_binary64_receipts_and_slabs.py",
            "--pg-bin",
            str(pg_bin),
            "--dotnet",
            str(dotnet),
            "--no-build",
        ],
        suite="database",
    )
    check(
        "deterministic relation grants with preserved permissions (0519)",
        [sys.executable, "tools/check_relation_grant_order.py", "--pg-bin", str(pg_bin)],
        suite="database",
    )
    check(
        "scoped observation-window reads (0481)",
        [
            sys.executable,
            "tools/check_observation_window_reads.py",
            "--pg-bin",
            str(pg_bin),
        ],
        suite="database",
    )
    check(
        "bounded close visibility and headers (0482)",
        [
            sys.executable,
            "tools/check_close_visibility_scale.py",
            "--pg-bin",
            str(pg_bin),
        ],
        suite="database",
    )
    check(
        "bounded trading visibility and lifecycle authorization (0526)",
        [
            sys.executable,
            "tools/check_trading_visibility_and_lifecycle_auth.py",
            "--pg-bin",
            str(pg_bin),
            "--dotnet",
            str(dotnet),
            "--no-build",
        ],
        suite="database",
    )
    check(
        "programmatic API v1 (0483)",
        [
            sys.executable,
            "tools/check_programmatic_api.py",
            "--pg-bin",
            str(pg_bin),
            "--dotnet",
            str(dotnet),
            "--no-build",
        ],
        suite="database",
    )
    check('workspace trade ceiling upgrade (0486)',[sys.executable,'tools/check_workspace_trade_ceiling.py','--pg-bin',str(pg_bin)], suite='database')
    check(
        "ISO market topology, LMP components and auction clearing upgrade (0505)",
        [sys.executable, "tools/check_iso_topology.py", "--pg-bin", str(pg_bin)],
        suite="database",
    )
    check(
        "ISO FTR/CRR/TCR/TCC obligations migration upgrade (0527)",
        [sys.executable, "tools/check_iso_ftr.py", "--pg-bin", str(pg_bin)],
        suite="database",
    )
    check(
        "ISO FTR options, ARRs, bid staging and credit migration upgrade (0533)",
        [sys.executable, "tools/check_iso_ftr_slice3.py", "--pg-bin", str(pg_bin)],
        suite="database",
    )
    check(
        "ISO virtuals, convergence bids and UTC migration upgrade (0538)",
        [sys.executable, "tools/check_iso_virtuals.py", "--pg-bin", str(pg_bin)],
        suite="database",
    )
    check(
        "ISO virtual evidence reads by publication (0556)",
        [
            sys.executable,
            "tools/check_iso_virtual_evidence_reads.py",
            "--pg-bin",
            str(pg_bin),
        ],
        suite="database",
    )
    check(
        "tenant separation across the complete schema",
        [sys.executable, "tools/check_client_separation.py", "--pg-bin", str(pg_bin)],
        suite="database",
    )
    check(
        "a save holds up its own workspace only (0577)",
        [sys.executable, "tools/check_workspace_saves.py", "--pg-bin", str(pg_bin)],
        suite="database",
    )
    check('owned reference metadata database',[sys.executable,'tools/check_reference_editing.py','--pg-bin',str(pg_bin)], suite='database')
    check('price index display authorization',[sys.executable,'tools/check_index_display.py','--pg-bin',str(pg_bin)], suite='database')
    check('populated price index display upgrade',[sys.executable,'tools/check_index_display_upgrade.py','--pg-bin',str(pg_bin)], suite='database')
    check('populated payment-day program upgrade',[sys.executable,'tools/check_payment_day_upgrade.py','--pg-bin',str(pg_bin)], suite='database')
    check('calendar migration helper contracts',[sys.executable,'tools/check_calendar_upgrade.py','--pg-bin',str(pg_bin)], suite='database')
    check('native Side calendar bindings',[sys.executable,'tools/check_side_calendar_policies.py','--pg-bin',str(pg_bin)], suite='database')
    check('recorded cash upgrade over existing option bookings',[sys.executable,'tools/check_recorded_cash_upgrade.py','--pg-bin',str(pg_bin)], suite='database')
    check('populated unit instrument reuse upgrade (0468 and 0469)',[sys.executable,'tools/check_unit_reuse_upgrade.py','--pg-bin',str(pg_bin)], suite='database')
    check(
        "populated saved risk definition dynamics upgrade (0503)",
        [
            sys.executable,
            "tools/check_risk_definition_dynamics_upgrade.py",
            "--pg-bin",
            str(pg_bin),
        ],
        suite="database",
    )
    check(
        "populated FX tables and regional foundations upgrade (0520 and 0521)",
        [
            sys.executable,
            "tools/check_fx_and_regional_upgrade.py",
            "--pg-bin",
            str(pg_bin),
        ],
        suite="database",
    )
    check(
        "populated scheduled FX cash fixing upgrade (0573)",
        [
            sys.executable,
            "tools/check_fx_cash_fixing_upgrade.py",
            "--pg-bin",
            str(pg_bin),
        ],
        suite="database",
    )
    check(
        "populated FX fixing correction upgrade (0574)",
        [
            sys.executable,
            "tools/check_fx_fixing_correction_upgrade.py",
            "--pg-bin",
            str(pg_bin),
        ],
        suite="database",
    )
    check(
        "populated power location markets upgrade (0584)",
        [
            sys.executable,
            "tools/check_power_location_market_upgrade.py",
            "--pg-bin",
            str(pg_bin),
        ],
        suite="database",
    )
    # The projection-source qualifier also runs the complete native journal.
    for part in ('sources','adoption','projection_sources'):
        check('owned futures margin '+part,[sys.executable,f'tools/check_futures_margin_{part}.py','--pg-bin',str(pg_bin)],suite='lifecycle')
    check('explicit trading business dates and command source admission',[sys.executable,'tools/check_trading_business_date.py','--pg-bin',str(pg_bin)],suite='lifecycle')
    for helper,label in (
        ('check_lifecycle_actions','shared lifecycle actions and native option history'),
        ('check_lifecycle_swaps','shared swap settlement, netting and exact task sources'),
        ('check_cross_trade_netting','cross-trade payment conservation, source identity, admission and shared-writer guards'),
        ('check_futures_physical_delivery','physical futures final margin and delivery obligation'),
        ('check_futures_delivery_settings','bounded retained physical delivery settings'),
        ('check_selected_physical_authority','selected physical action authority'),
        ('check_physical_delivery_authority','physical delivery original authority'),
        ('check_physical_margin_qualification','new physical futures require qualified delivery terms'),
        ('check_lifecycle_option_scheduling','actual option expiry scheduling and linked futures'),
        ('check_lifecycle_option_expiries','historical option expiry and immutable instruction review'),
        ('check_european_option','European option style, value beside an American series, refused early exercise and expiry'),
        ('check_lifecycle_scheduling','lifecycle scheduler source admission and replay'),
        ('check_lifecycle_scheduled_bookings','scheduled native bookings retain exact lifecycle policies'),
        ('check_close_sweeps','close-triggered lifecycle sweeps across closes, replacements, limits and physical delivery'),
        ('check_lifecycle_dispatch','fair lifecycle polling, expiry and scoped waiting reasons'),
        ('check_end_of_day','end-of-day calendar, enrollment and authority status'),
        ('check_gas_source_ancestors','applied gas corrections, pending financial writes and captured source ancestry'),
        ('check_gas_physical_known','captured physical gas delivery dependencies'),
        ('check_gas_cashout_projection','cashout profiles, native valuation and retained economic workers'),
        ('check_gas_accepted_projection','accepted physical gas movements, exact remainders and native economic workers'),
        ('check_gas_quantity_reconciliation','native quantity corrections, exact source allocations and retained principal refunds'),
        ('check_gas_quantity_reconciliation_batches','atomic linked gas corrections, exact review metadata and complete native principal prefixes'),
        ('check_gas_owned_quantity_choices','ordinary gas corrections, exact member choices and encoded source budgets'),
        ('check_gas_mixed_quantity_reconciliation','atomic ordinary and physical quantity corrections, exact source closure and sealed first outcomes'),
        ('check_gas_lifecycle_agents','opt-in gas lifecycle role, delegated review and current actor authority'),
        ('check_physical_option_value','selected native physical option value, source admission and retained workers'),
        ('check_cash_accumulation','explicit cash funding choices, native source custody and economic worker replay'),
        ('check_gas_principal_carrying','saved delivery principal carrying and exact residual curve demand'),
        ('check_risk_fit_authority','volatility fitting actor and delegated worker authority'),
        ('check_retained_swap_schedule_reads','retained swap hydration and original worker read admission')):
        check(label,[sys.executable,f'tools/{helper}.py','--pg-bin',str(pg_bin)],suite='lifecycle')
    for helper,label in (
        ('check_lifecycle_risk_jobs','economic lifecycle custody and native worker scope'),
        ('check_lifecycle_risk_scope','consumer-specific gas authority in risk jobs'),
        ('check_lifecycle_final_scope','native lifecycle final-result scope'),
        ('check_lifecycle_projection_horizon','economic horizon and retained projection profiles'),
        ('check_lifecycle_projection_horizon_upgrade','historical populated horizon migration'),
        ('check_lifecycle_swap_worker','economic swap replay in separate workers'),
        ('check_lifecycle_future_worker','economic futures replay in separate workers'),
        ('check_gas_projection_scope','original gas projection scope authority, fixed source tuples and actual economic workers'),
        ('check_physical_futures_value','full native physical futures value and exact linked-source economic workers')):
        check(label,[sys.executable,f'tools/{helper}.py','--pg-bin',str(pg_bin)],suite='portfolio')
    for helper,label in (
        ('check_gas_park_loan','booked Park and Loan, native ownership and independent whole-book price scenarios'),
        ('check_gas_park_loan_upgrade','populated Park and Loan schema upgrade preserves existing native owners and cash'),
        ('check_gas_park_loan_worker','retained Park and Loan price workers preserve exact scope, source and original authority'),
        ('check_gas_park_loan_balance_fee','outstanding-balance fee accrual, independent cash and whole-book price scenarios'),
        ('check_gas_balance_fee_upgrade','populated fixed-fee upgrade retains exact owners and rejects predecessor drift'),
        ('check_gas_balance_fee_worker','balance-time fee PRICE workers and explicit economic-continuation refusals'),
        ('check_gas_park_custody','retained-title custody, explicit reservations, independent cash and native price scenarios'),
        ('check_gas_park_custody_upgrade','populated custody upgrade retains predecessor owners and rejects boundary drift'),
        ('check_gas_park_custody_worker','retained custody PRICE workers preserve exact source, scope and original authority'),
        ('check_gas_transport_financial','booked Transport rights, independent fee cash and explicit lifecycle execution'),
        ('check_gas_transport_financial_upgrade','populated financial Transport upgrade preserves operating sources and rejects boundary drift'),
        ('check_gas_transport_financial_presence','scoped Transport absence preserves independent clocks and original read authority'),
        ('check_gas_transport_financial_presence_upgrade','populated Transport presence upgrade preserves native facts and helper contracts'),
        ('check_gas_transport_financial_worker','retained Transport PRICE workers preserve exact state, sources and original authority'),
        ('check_point_trader_marks','ordinary direct point publication, exact source authority and explicit financial adoption'),
        ('check_point_trader_marks_upgrade','populated point publisher upgrade preserves existing facts and unrelated helper privileges'),
        ('check_gas_fee_existing_origins','fixed loan fee upgrade preserves exact existing financial origins and bank history'),
        ('check_gas_loan_quantity_reconciliation','loan withdrawal, exact source authority and cash-only maturity'),
        ('check_gas_owned_fact_acknowledgements','original gas commands acknowledge accepted financial snapshots without new effects'),
        ('check_gas_owned_title_acknowledgements','original title and loan commands retain exact accepted facts and valid source contexts'),
        ('check_gas_read_authority','original gas read authority survives the complete final helper boundary'),
        ('check_gas_operator_existing_origins','operator upgrades preserve exact financial origins and original bank history'),
        ('check_gas_operator_upgrade','operator source upgrades retain exact predecessor execution metadata and privileges'),
        ('check_gas_operator_native_upgrade','native operator continuation retains exact dependencies, function identities and privileges')):
        check(label,[sys.executable,f'tools/{helper}.py','--pg-bin',str(pg_bin)],suite='gas-native')
    check('populated cash-out binding upgrade and legacy settlement replay',
          [sys.executable, 'tools/check_gas_cashout_upgrade.py', '--pg-bin', str(pg_bin), '--dotnet', str(dotnet)], suite='gas-native')
    for helper,label in (
        ('check_gas_operator_physical_value','corrected operator stock and debt through complete economic workers'),
        ('check_gas_operator_ordinary_value','ordinary and zero operator corrections retain exact owners through economic workers'),
        ('check_gas_known_cashout','source-known future cashouts retain exact commodity and independent cash owners')):
        check(label,[sys.executable,f'tools/{helper}.py','--pg-bin',str(pg_bin),'--dotnet',str(dotnet),'--no-build'],suite='portfolio')
    for helper,suite in (('check_gas_park_loan_browser','gas-browser'),('check_gas_balance_fee_browser','gas-browser'),('check_gas_park_custody_browser','gas-browser'),('check_gas_transport_financial_browser','gas-browser'),('check_point_trader_marks_browser','gas-browser'),('check_gas_mixed_quantity_browser','lifecycle'),('check_lifecycle_browser','lifecycle'),('check_gas_fee_browser','gas-browser'),
                         ('check_gas_storage_activity_browser','gas-browser'),
                         ('check_gas_loan_quantity_browser','gas-browser'),('check_gas_operator_quantity_browser','gas-browser'),('check_lifecycle_economic_browser','portfolio'),
                         ('check_agent_operating_settings','assistant')):
        check(helper,[sys.executable,f'tools/{helper}.py','--pg-bin',str(pg_bin),'--dotnet',str(dotnet),
            '--browser',str(browser),'--no-build'],suite=suite)
    check('foreign custody operations without owned-gas or bank-payment authority',
        [sys.executable,'tools/check_gas_park_custody_browser.py','--pg-bin',str(pg_bin),'--dotnet',str(dotnet),
         '--browser',str(browser),'--no-build','--provider-only'],suite='gas-browser')
    for flag in ('--gas-park-custody','--gas-park-custody-ticket','--gas-park-custody-evidence',
        '--gas-park-custody-actions','--gas-park-custody-effects','--gas-park-custody-handler',
        '--gas-park-custody-setup','--gas-park-custody-overview','--ticket-status-routing',
        '--cash-payment-status','--gas-instant-ingress','--lifecycle-context-ingress'):
        managed("managed custody " + flag, api_checks, flag)
    for flag in (
        "--gas-transport-capacity-adapters",
        "--gas-transport-capacity-source",
        "--gas-transport-capacity-metadata",
        "--operational-business-context",
    ):
        managed("managed Transport capacity " + flag, api_checks, flag)
    for flag in (
        "--gas-transport-route-adapters",
        "--gas-transport-route-source",
        "--gas-transport-route-metadata",
    ):
        managed("managed chosen Transport route " + flag, api_checks, flag)
    for flag in ("--delivery-workbench", "--delivery-nomination-batch"):
        managed("managed delivery workbench " + flag, api_checks, flag)
    for name in (
        "commands",
        "source",
        "ticket",
        "positions",
        "adapters",
        "labels",
        "setup",
    ):
        flag = "--gas-transport-financial-" + name
        managed("managed financial Transport " + flag, api_checks, flag)
    for name in ("identity", "inputs", "commands", "receipts"):
        flag = "--point-trader-mark-" + name
        managed("managed ordinary point publication " + flag, api_checks, flag)
    check('fresh storage native and managed source allocation',
        [sys.executable,'tools/check_storage_facility.py','--pg-bin',str(pg_bin)],suite='physical')
    check('physical facility authoring and measured activity in the application',
        [sys.executable,'tools/check_storage_facility_browser.py','--pg-bin',str(pg_bin),'--dotnet',str(dotnet),
         '--browser',str(browser),'--no-build'],suite='physical')
    for helper in ('check_gas_transport_capacity','check_gas_transport_capacity_upgrade'):
        check(helper,[sys.executable,f'tools/{helper}.py','--pg-bin',str(pg_bin)],suite='physical')
    check('commercial Transport capacity operations in the application',
        [sys.executable,'tools/check_gas_transport_capacity_browser.py','--pg-bin',str(pg_bin),'--dotnet',str(dotnet),
         '--browser',str(browser),'--no-build'],suite='physical')
    for helper in ('check_gas_transport_route','check_gas_transport_route_upgrade'):
        check(helper,[sys.executable,f'tools/{helper}.py','--pg-bin',str(pg_bin)],suite='physical')
    check('retained chosen Transport routes in the application',
        [sys.executable,'tools/check_gas_transport_route_browser.py','--pg-bin',str(pg_bin),'--dotnet',str(dotnet),
         '--browser',str(browser),'--no-build'],suite='physical')
    check('native delivery fulfillment relationships',
        [sys.executable,'tools/check_delivery_workbench.py','--pg-bin',str(pg_bin)],suite='physical')
    check('shared gas and crude delivery workbench in the application',
        [sys.executable,'tools/check_delivery_workbench_http.py','--pg-bin',str(pg_bin),'--dotnet',str(dotnet),
         '--browser',str(browser),'--no-build'],suite='physical')
    check(
        "physical crude parcels, API MPMS 11.1 measurement and allocations in the application",
        [
            sys.executable,
            "tools/check_crude_parcels.py",
            "--pg-bin",
            str(pg_bin),
            "--dotnet",
            str(dotnet),
            "--browser",
            str(browser),
            "--no-build",
        ],
        suite="physical",
    )
    for upgrade in (False, True):
        check(
            "populated parcel cost source upgrade"
            if upgrade
            else "reviewed parcel cost sources and immutable statements",
            [
                sys.executable,
                "tools/check_crude_parcel_costs.py",
                "--pg-bin",
                str(pg_bin),
                "--dotnet",
                str(dotnet),
                "--browser",
                str(browser),
                "--no-build",
                *(["--upgrade"] if upgrade else []),
            ],
            suite="physical",
        )
    check(
        "F6 crude parcel cost live invariants and assistant E2E",
        [
            sys.executable,
            "tools/check_crude_parcel_cost_f6.py",
            "--pg-bin",
            str(pg_bin),
            "--dotnet",
            str(dotnet),
            "--no-build",
        ],
        suite="physical",
    )
    for kind in ("physical", "cash"):
        check('native '+kind+' option models in the application',[sys.executable,'tools/check_lifecycle_valuation_browser.py',
            '--pg-bin',str(pg_bin),'--dotnet',str(dotnet),'--browser',str(browser),'--kind',kind,'--no-build'],suite='lifecycle')
    for flag in ('--lifecycle-actions','--economic-risk-contract','--lifecycle-schedule-contract','--gas-billing-operating','--gas-billing-enrollment','--gas-owned-setup',
        '--shared-native-markets','--derivative-methods','--gas-accepted-order','--lifecycle-residual-currencies','--gas-operator-contract'):
        managed("managed lifecycle " + flag, api_checks, flag)
    check('exact runtime temporal sources and claimed worker replay',
          [sys.executable,'tools/check_context_resolution.py','--pg-bin',str(pg_bin),'--dotnet',str(dotnet)], suite='database')
    check('historical populated recorded-close migration',
          [sys.executable,'tools/check_context_resolution.py','--upgrade-existing-close','--pg-bin',str(pg_bin),'--dotnet',str(dotnet)], suite='database')
    check('owned recorded-close observation batches',[sys.executable,'tools/check_observation_batch_reads.py','--pg-bin',str(pg_bin)], suite='database')
    check('owned publication definitions and final releases',[sys.executable,'tools/check_price_publications.py','--pg-bin',str(pg_bin)], suite='database')
    check('owned contract pricing terms',[sys.executable,'tools/check_contract_price_terms.py','--pg-bin',str(pg_bin)], suite='database')
    check('owned delivery catalog integrity',[sys.executable,'tools/check_power_integrity.py','--pg-bin',str(pg_bin)], suite='database')
    check('stock database schema', [sys.executable, 'tools/check_reference_schema.py',
                                   '--pg-bin', str(pg_bin), '--market', '--security'], suite='database')
    preview = [sys.executable, 'tools/run_preview.py', '--pg-bin', str(pg_bin),
               '--dotnet', str(dotnet), '--no-build', '--check']
    def preview_check(label, command, *, suite='workspace'):
        check(label, command, suite=suite)

    preview_check('structured power facilities, trading, REC inventory and browser',[*preview,'--structured-power-check','--browser-check','--browser',str(browser)],suite='physical')
    preview_check(
        "extrinsic thermal power tolling models, valuation policies and shared volatility risk",
        [*preview, "--thermal-toll-extrinsic-check"],
        suite="physical",
    )
    preview_check(
        "extrinsic battery storage models, degradation policies and shared volatility risk",
        [*preview, "--battery-extrinsic-check"],
        suite="physical",
    )
    preview_check('installed role access to REC inventory and owned gas',[*preview,'--inventory-access-check'],suite='physical')
    preview_check(
        "trade changes a second person approves",
        [
            *preview,
            "--trade-changes-check",
            "--browser-check",
            "--browser",
            str(browser),
        ],
        suite="trading",
    )
    preview_check('integrated live calculation and browser',[*preview,'--live-calculation-check','--browser-check','--browser',str(browser)])
    preview_check('private inactive reference intake',[*preview,'--reference-import-check'], suite='reference')
    preview_check('standard preview and browser', [*preview, '--browser-check', '--browser', str(browser)], suite='standard')
    preview_check('atomic curve marks, market history and editor browser', [*preview, '--curve-marks-check', '--browser-check', '--browser', str(browser)], suite='standard')
    preview_check('runtime context removal, exact replay and worker reconstruction', [*preview,'--ephemeral-context-check','--browser-check','--browser',str(browser)],suite='standard')
    preview_check('context read demand and grouped header', [*preview,'--context-read-check','--browser-check','--browser',str(browser)])
    preview_check('asynchronous workbench reads', [*preview,'--async-workbench-check','--browser-check','--browser',str(browser)])
    preview_check('isolated party maintenance and power browser', [*preview, '--party-check', '--browser-check', '--browser', str(browser)])
    preview_check('isolated page-assistant administration and browser', [*preview, '--assistant-check', '--browser-check', '--browser', str(browser)], suite='assistant')
    preview_check('physical assistant context and native approvals', [*preview, '--physical-assistant-check', '--browser-check', '--browser', str(browser)], suite='assistant')
    preview_check('assistant page operations, approvals and guidance', [*preview, '--assistant-workspace-check', '--browser-check', '--browser', str(browser)], suite='assistant')
    preview_check('issue reports against a synthetic tracker', [*preview, '--issue-report-check'], suite='assistant')
    preview_check('isolated units and deal precision browser', [*preview, '--unit-check', '--browser-check', '--browser', str(browser)])
    preview_check('independent swap sides, spreads and reviewed par pricing', [*preview, '--draft-check', '--browser-check', '--browser', str(browser)], suite='trading')
    preview_check('explicit Side calendars, native booking and retained replay',[*preview,'--side-calendar-check'],suite='trading')
    preview_check('shared booking workflow and mixed gas portfolio', [*preview, '--unified-trading-check', '--browser-check', '--browser', str(browser)], suite='trading')
    preview_check('physical crude booking, portfolio risk, delivery cash and record corrections', [*preview, '--crude-lifecycle-check', '--browser-check', '--browser', str(browser)], suite='physical')
    preview_check('indexed crude pricing, populated upgrades, receipt cash and browser', [*preview, '--indexed-crude-check', '--browser-check', '--browser', str(browser)], suite='physical')
    preview_check('maintained crude setup, original pricing bindings and recovery', [*preview, '--crude-setup-check', '--browser-check', '--browser', str(browser)], suite='physical')
    preview_check('gas basis history and final facility inputs', [*preview, '--gas-basis-demo-check', '--browser-check', '--browser', str(browser)], suite='gas')
    preview_check('manual gas scheduling, imbalance and request recovery', [*preview, '--gas-operations-check', '--browser-check', '--browser', str(browser)], suite='gas')
    preview_check('final daily gas billing, corrections and request recovery', [*preview, '--gas-billing-check', '--browser-check', '--browser', str(browser)], suite='gas')
    preview_check('settlement terms and counterparty statements', [*preview, '--settlement-statements-check'], suite='gas')
    preview_check('document routes and the scan gate', [*preview, '--document-register-check'], suite='physical')
    preview_check('physical gas booking, facility allocation, setup and daily quantities', [*preview, '--facility-quantity-check', '--gas-daily-quantity-check', '--gas-composition-check', '--gas-setup-check', '--browser-check', '--browser', str(browser)], suite='gas')
    preview_check('gas payment entries, named index pricing and exercise rights', [*preview, '--gas-exercise-check', '--gas-pricing-check', '--browser-check', '--browser', str(browser)], suite='gas')
    preview_check('independent gas charges, payment admission and browser', [*preview, '--gas-charges-check', '--browser-check', '--browser', str(browser)], suite='gas')
    preview_check(
        "gas swing periods, continuous elections, risk and browser",
        [*preview, "--gas-swing-check", "--browser-check", "--browser", str(browser)],
        suite="gas-browser",
    )
    preview_check('gas imbalance cash-out, statement authority and browser', [*preview, '--gas-imbalance-check', '--browser-check', '--browser', str(browser)], suite='gas-browser')
    preview_check('selected gas delivery quantities, temporal evidence and retained risk', [*preview, '--gas-delivery-quantity-check', '--browser-check', '--browser', str(browser)], suite='gas')
    preview_check('future gas amendments, immutable revisions and ticket recovery', [*preview, '--gas-amendments-check', '--browser-check', '--browser', str(browser)], suite='gas')
    preview_check('daily indexed gas payments, shared Side inspection and retained risk', [*preview, '--gas-indexed-check', '--browser-check', '--browser', str(browser)], suite='gas')
    preview_check('in-term gas admission, recorded payments and the owner-only in-term load', [*preview, '--gas-in-term-check'], suite='gas')
    preview_check(
        "extrinsic commercial gas storage models, valuation policies and shared volatility risk",
        [*preview, "--gas-storage-extrinsic-check"],
        suite="gas",
    )
    preview_check('physical LNG cargo, Incoterms, upgrade, recovery and retained worker valuation', [*preview, '--lng-cargo-check', '--browser-check', '--browser', str(browser)], suite='physical')
    preview_check('retained graph admission and reverse-boundary independent Side reuse', [*preview, '--retained-schedule-check'], suite='trading')
    preview_check('mixed PPA and heat-rate trades, exact worker custody and browser', [*preview, '--demo-instruments-check', '--browser-check', '--browser', str(browser)], suite='trading')
    preview_check('scheduled swap settlement, delegated operations and lifecycle browser', [*preview, '--scheduled-swap-check', '--browser-check', '--browser', str(browser)], suite='settlement')
    preview_check(
        "whole swap books read as one, compared with each swap read alone (0586)",
        [*preview, "--large-swap-books-check"],
        suite="portfolio",
    )
    preview_check('typed factor units, cross-commodity lifecycle and risk', [*preview, '--factor-swap-check', '--browser-check', '--browser', str(browser)], suite='trading')
    preview_check('published index fixing price and risk', [*preview, '--index-fixing-check'], suite='trading')
    preview_check('Blotter close-out drafts, settled periods, refusals and browser', [*preview, '--close-out-drafts-check', '--browser-check', '--browser', str(browser)], suite='trading')
    preview_check('side observation authoring, storage and valued schedules', [*preview, '--side-observation-check', '--browser-check', '--browser', str(browser)], suite='trading')
    preview_check('mapped collected power interval settlement', [*preview, '--power-actual-check','--browser-check','--browser',str(browser)])
    preview_check('audited interval series', [*preview, '--interval-series-check', '--browser-check', '--browser', str(browser)])
    preview_check('interval curves, block shaping and resolution', [*preview, '--interval-curves-check', '--browser-check', '--browser', str(browser)])
    preview_check('physical power product curves, saved profiles, captures and corrections',[*preview,'--power-booked-roll-check','--browser-check','--browser',str(browser)],suite='ppa')
    preview_check('power recorded sources and historical close admission',[*preview,'--power-context-check'],suite='ppa')
    preview_check('PPA reference and quantity sources', [*preview, '--ppa-check'], suite='ppa')
    check('interactive PPA preview startup', [sys.executable, 'tools/run_preview.py', '--pg-bin', str(pg_bin),
          '--dotnet', str(dotnet), '--no-build', '--ppa-startup-check'], suite='ppa')
    preview_check('quarter-hour fixed and indexed settlement preview', [*preview, '--settlement-quarter-check'], suite='ppa')
    preview_check('Durable PPA bookings, HTTP oracles, revision admission and browser', [*preview, '--ppa-bookings-check', '--browser-check', '--browser', str(browser)], suite='ppa')
    preview_check('read-only existing-close risk and fenced workers', [*preview, '--close-risk-check'], suite='ppa')
    preview_check('renewable existing-close completion and recovery', [*preview, '--close-risk-lease-check'], suite='recovery')
    preview_check('standard futures execution policies', [*preview, '--execution-check'])
    preview_check('shared contract-date library', [*preview, '--contract-dates-check', '--browser-check', '--browser', str(browser)], suite='reference')
    preview_check('stored mixed portfolio valuation and swap risk', [*preview, '--swap-risk-holdings-check'], suite='portfolio')
    preview_check('generated pilot close, actual worker and immutable report', [*preview, '--pilot-close-check', '--browser-check', '--browser', str(browser)], suite='portfolio')
    preview_check('connected published portfolio and retained workers', [*preview, '--connected-portfolio-check'], suite='portfolio')
    preview_check('custom curve graphs and editor', [*preview, '--custom-curves-check', '--browser-check', '--browser', str(browser)], suite='reference')
    preview_check('contract observation curves', [*preview, '--contract-observation-curve-check', '--browser-check', '--browser', str(browser)], suite='reference')
    preview_check('publication ingestion and contract pricing authoring', [*preview, '--price-authoring-check', '--browser-check', '--browser', str(browser)], suite='reference')
    preview_check('persisted exchange settlement intake, native observation promotion and clearing reconciliation', [*preview, '--exchange-intake-check', '--browser-check', '--browser', str(browser)], suite='portfolio')
    preview_check(
        "FX Markets workspace, conversion, dated cash, blotter reporting, FX risk and a person's default reporting currency in the browser",
        [
            *preview,
            "--fx-workspace-check",
            "--browser-check",
            "--browser",
            str(browser),
        ],
        suite="portfolio",
    )
    preview_check('market close calendar', [*preview, '--market-dates-check', '--browser-check', '--browser', str(browser)], suite='reference')
    preview_check('market calendar read scaling and authority', [*preview, '--market-dates-reads-check'], suite='reference')
    preview_check('live outputs and frozen dependencies', [*preview, '--curve-eligibility-check'], suite='reference')
    preview_check('close sessions and bounded observation reads', [*preview, '--regional-closes-check'], suite='reference')
    preview_check('positions a close cannot value', [*preview, '--valuation-status-check', '--browser-check', '--browser', str(browser)], suite='portfolio')
    preview_check('Blotter commodity, swap direction, mark minus price, summaries and curve shapes', [*preview, '--desk-fields-check'], suite='portfolio')
    check('commission upgrade retries, no-op receipts, native due rules and exact currency identity',
          [sys.executable, 'tools/check_execution_commission_regressions.py', '--pg-bin', str(pg_bin)], suite='trading')
    preview_check('brokered futures execution, commission schedules and native/managed determination',
                  [*preview, '--execution-commissions-check'], suite='trading')
    preview_check('isolated exchange futures, option reference storage, option booking and browser', [*preview, '--exchange-check', '--browser-check', '--browser', str(browser)], suite='exchange')
    preview_check('isolated hosted authentication and browser', [*preview, '--hosted-check', '--browser-check', '--browser', str(browser)])
    preview_check('isolated jobs and infrastructure browser', [*preview, '--jobs-check', '--historical-pool-check', '--browser-check', '--browser', str(browser)])
    preview_check('additive reference demo and exact-version discounting',[*preview,'--reference-demo-check'], suite='reference')
    preview_check('regional closes and independent currency pricing seed',[*preview,'--regional-seed-check'],suite='reference')
    regional_startup = [
        sys.executable,
        "tools/run_preview.py",
        "--pg-bin",
        str(pg_bin),
        "--dotnet",
        str(dotnet),
        "--no-build",
        "--regional-seed-startup-check",
    ]
    check(
        "interactive regional and date seed startup", regional_startup, suite="trading"
    )
    check(
        "interactive regional seed startup with PPA examples",
        [*regional_startup, "--with-ppa"],
        suite="ppa",
    )
    check(
        "interactive regional seed startup with custom curves",
        [*regional_startup, "--with-custom-curves"],
        suite="portfolio",
    )
    preview_check('isolated reference metadata editor',[*preview,'--reference-check','--browser-check','--browser',str(browser)], suite='reference')
    check(
        "risk worker transactional polling and cutover recovery",
        [
            sys.executable,
            "tools/check_risk_worker_recovery.py",
            "--pg-bin",
            str(pg_bin),
            "--dotnet",
            str(dotnet),
            "--no-build",
        ],
        suite="risk",
    )
    preview_check(
        "ISO market topology, multi-component LMPs and auction clearing marks",
        [*preview, "--iso-topology-check"],
        suite="ppa",
    )
    preview_check(
        "ISO FTR/CRR/TCR/TCC obligations, D516 reuse, nodal RiskEngine shocks, award intake, funding and browser",
        [*preview, "--iso-ftr-check", "--browser-check", "--browser", str(browser)],
        suite="ppa",
    )
    preview_check(
        "ISO FTR/CRR options (Bachelier/MTA/ERCOT 7.9.1.2), ARRs, bid staging, ISO credit and browser",
        [
            *preview,
            "--iso-ftr-slice3-check",
            "--browser-check",
            "--browser",
            str(browser),
        ],
        suite="ppa",
    )
    preview_check(
        "PJM generation booking, settlement, risk and trading P&L (0561–0565)",
        [
            sys.executable,
            "tools/check_iso_generation_http.py",
            "--pg-bin",
            str(pg_bin),
            "--dotnet",
            str(dotnet),
        ],
        suite="ppa",
    )
    preview_check(
        "Saved thermal toll delivery and corrections (0569)",
        [
            sys.executable,
            "tools/check_thermal_toll_delivery_http.py",
            "--pg-bin",
            str(pg_bin),
            "--dotnet",
            str(dotnet),
        ],
        suite="ppa",
    )
    preview_check(
        "PJM thermal operating week through corrected settlement (E2E-04)",
        [
            sys.executable,
            "tools/check_e2e_04_operating_week.py",
            "--pg-bin",
            str(pg_bin),
            "--dotnet",
            str(dotnet),
        ],
        suite="ppa",
    )
    preview_check(
        "ISO virtuals & convergence bids (INC/DEC/UTC/ERCOT DAM PTP), DST slots, RiskEngine/Worker parity, award intake and browser",
        [
            *preview,
            "--iso-virtuals-check",
            "--browser-check",
            "--browser",
            str(browser),
        ],
        suite="ppa",
    )
    preview_check('isolated nested risk and durable workers', [*preview, '--risk-jobs-check', '--browser-check', '--browser', str(browser)], suite='risk')
    preview_check('curve-owned risk settings and editor authority', [*preview, '--curve-risk-settings-check'], suite='risk')
    preview_check('large retained report custody and exact reconstruction', [*preview, '--risk-report-check', '--browser-check', '--browser', str(browser)], suite='risk')
    preview_check('active worker scope authority and concurrent risk workload', [*preview, '--risk-pool-workload-check'], suite='risk')
    preview_check('Monte Carlo full-PV and hybrid VaR/ES, explicit consent, custody and graphical reports', [*preview, '--with-exchange', '--monte-carlo-risk-check', '--browser-check', '--browser', str(browser)], suite='risk')
    preview_check('historical full-PV VaR/ES, custody and graphical reports', [*preview, '--historical-risk-check', '--browser-check', '--browser', str(browser)], suite='risk')
    preview_check('parametric VaR/ES, retained history custody and graphical reports', [*preview, '--parametric-risk-check', '--browser-check', '--browser', str(browser)], suite='risk')
    preview_check('aligned held-factor history and graphical diagnostics', [*preview, '--factor-history-check', '--browser-check', '--browser', str(browser)], suite='risk')
    check(
        "recorded prices and settlements in the interactive custom-curve preview",
        [
            sys.executable,
            "tools/run_preview.py",
            "--pg-bin",
            str(pg_bin),
            "--dotnet",
            str(dotnet),
            "--no-build",
            "--custom-curves-startup-check",
        ],
        suite="risk",
    )
    preview_check(
        "bound option surfaces, sticky moneyness and statistical risk",
        [*preview, "--vol-surface-valuation-check"],
        suite="risk",
    )
    preview_check(
        "volatility dynamics on /api/v1 and saved risk runs",
        [*preview, "--vol-dynamics-http-check"],
        suite="risk",
    )
    preview_check('mixed-period preview', [*preview, '--example', 'mixed-gas'])
    preparation = [
        (label, command) for prepares, label, command in selected if prepares
    ]
    checks = [(label, command) for prepares, label, command in selected if not prepares]
    # Each check still owns a private cluster. Only this invocation's stopped,
    # migrated templates are visible across lanes, including during failure cleanup.
    environment.pop("OPENETRM_TEST_TEMPLATES", None)
    environment.pop("OPENETRM_LIFECYCLE_PROBES", None)
    with ExitStack() as resources:
        if sum("--pg-bin" in command for _, command in checks) > 1:
            templates = resources.enter_context(
                tempfile.TemporaryDirectory(prefix="openetrm-templates-")
            )
            environment["OPENETRM_TEST_TEMPLATES"] = str(Path(templates).resolve())
            if group in ("lifecycle", *LIFECYCLE_JOBS):
                environment["OPENETRM_LIFECYCLE_PROBES"] = "1"
        if min(jobs, len(checks)) > 1:
            run_lanes(
                preparation, checks, min(jobs, len(checks)), environment, run, checkout
            )
        else:
            for _, label, command in selected:
                print(f"CHECK {label}", flush=True)
                run(command, cwd=ROOT, env=environment, check=True)
    message = (
        "All synthetic verification suites passed."
        if group == "all"
        else f"Synthetic verification group {group} passed."
    )
    print(message, flush=True)


def main() -> int:
    """Parse CLI tool paths and run the requested synthetic verification group."""
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument(
        "--pg-bin", type=Path, required=True, help="Installed stock PostgreSQL binaries"
    )
    parser.add_argument(
        "--dotnet", type=Path, required=True, help="Installed SDK matching global.json"
    )
    parser.add_argument(
        "--browser",
        type=Path,
        required=True,
        help="Installed Chromium-compatible executable",
    )
    parser.add_argument(
        "--group",
        choices=("all", *ALL_GROUPS, *LIFECYCLE_JOBS),
        default="all",
        help="CI partition; integration groups build assets without repeating shared checks",
    )
    parser.add_argument(
        "--jobs",
        type=int,
        default=1,
        help="Concurrent lanes; above 1, each lane prepares and runs checks in its own copy of the checkout",
    )
    args = parser.parse_args()
    pg_bin, dotnet, browser = (
        p.resolve() for p in (args.pg_bin, args.dotnet, args.browser)
    )
    binaries = [dotnet, browser]
    if args.group in ("all", "database", *INTEGRATION_JOBS):
        binaries.extend(pg_bin / name for name in ("initdb", "pg_ctl", "psql"))
    for binary in binaries:
        if not binary.is_file():
            parser.error(f"Missing installed binary: {binary}")
    expected_node = "v" + (ROOT / ".node-version").read_text().strip()
    actual_node = subprocess.check_output(
        ["node", "--version"], cwd=ROOT, text=True
    ).strip()
    if actual_node != expected_node:
        parser.error(
            f"Use Node {expected_node} from .node-version; found {actual_node}"
        )
    try:
        run_checks(pg_bin, dotnet, browser, group=args.group, jobs=args.jobs)
    except ValueError as error:
        parser.error(str(error))
    except subprocess.CalledProcessError as error:
        print(
            f"Verification stopped after exit status {error.returncode}.",
            file=sys.stderr,
        )
        return error.returncode
    return 0


if __name__ == '__main__':
    sys.exit(main())
