"""Run an in-place database upgrade reconciliation between two LeanETRM versions."""

import argparse
import json
import os
import secrets
import shlex
import shutil
import signal
import socket
import subprocess
import sys
import tempfile
import time
from collections import Counter
from pathlib import Path
from typing import Any
from urllib.request import urlopen
from uuid import uuid4

from check_frozen_migrations import list_release_tags
from preview_client import PreviewClient
from upgrade_reconcile import (
    load_intended_changes,
    reconcile,
    render_markdown_report,
)

ROOT = Path(__file__).resolve().parents[1]
MIGRATION_GLOB = "[0-9][0-9][0-9][0-9]_*.sql"
MAX_HOLDINGS_BUMPS = 16
REGIONAL_BOOK_NAME = "Synthetic regional currencies"
BOOK_B_ID = "d1000000-0000-0000-0000-000000000002"
PRIMARY_CLOSE_SESSION = "nyc_close"
PRIMARY_CLOSE_ZONE = "America/New_York"
PRIMARY_CLOSE_DAY = "2020-12-18"
OPENING_CLOSE_DAY = "2020-12-17"
REGIONAL_CLOSE_SESSION = "uk_close"
REGIONAL_CLOSE_ZONE = "Europe/London"
REGIONAL_CLOSE_DAY = "2020-12-18"
RISK_BUMP_SIZE = "0.1"
BLOTTER_VIEW = {
    "mode": "trades",
    "bookIds": [],
    "portfolioIds": [],
    "groupBy": [],
    "measures": [],
    "pivotConvention": None,
}


def _git_text(root: Path, *args: str) -> str:
    return subprocess.check_output(
        ["git", *args], cwd=root, text=True, stderr=subprocess.PIPE
    ).strip()


def _resolve_commit(root: Path, ref: str) -> str:
    return _git_text(
        root, "rev-parse", "--verify", "--end-of-options", ref + "^{commit}"
    )


def _is_ancestor(root: Path, ancestor: str, descendant: str) -> bool:
    result = subprocess.run(
        ["git", "merge-base", "--is-ancestor", ancestor, descendant],
        cwd=root,
        capture_output=True,
        check=False,
    )
    return result.returncode == 0


def _migration_count_at(root: Path, ref: str) -> int:
    raw = _git_text(root, "ls-tree", "--name-only", ref, "--", "db/migrations/")
    return sum(1 for line in raw.splitlines() if line.endswith(".sql"))


def resolve_previous_ref(
    root: Path, candidate_ref: str, explicit_ref: str | None = None
) -> tuple[str, str]:
    """Select the previous release reference to upgrade from.

    Prefers the highest `vX.Y.Z` tag that is an ancestor of `candidate_ref`
    (preferring strictly earlier commits when available). Before `v0.1.0` exists,
    falls back to the most recent `deploy-*` ancestor tag with fewer migrations
    than `candidate_ref` (or the most recent strictly earlier `deploy-*` tag).

    Args:
        root: Git repository root.
        candidate_ref: Candidate Git ref being tested.
        explicit_ref: Optional caller-supplied previous ref override.

    Returns:
        Tuple of `(ref_name, baseline_kind)`.

    Raises:
        RuntimeError: No suitable previous release or deploy tag exists.
    """
    if explicit_ref:
        _resolve_commit(root, explicit_ref)
        return explicit_ref, "explicit"

    candidate_commit = _resolve_commit(root, candidate_ref)
    release_tags = [
        tag
        for tag in list_release_tags(root)
        if _is_ancestor(root, f"refs/tags/{tag}", candidate_commit)
    ]
    if release_tags:
        strictly_earlier = [
            tag
            for tag in release_tags
            if _resolve_commit(root, f"refs/tags/{tag}") != candidate_commit
        ]
        chosen = strictly_earlier[-1] if strictly_earlier else release_tags[-1]
        return chosen, "semver-release"

    deploy_tags = _git_text(
        root, "tag", "--list", "deploy-*", "--sort=-creatordate"
    ).splitlines()
    candidate_migs = _migration_count_at(root, candidate_commit)
    earlier_deploy: list[str] = []
    for tag in deploy_tags:
        tag = tag.strip()
        if not tag:
            continue
        commit = _resolve_commit(root, f"refs/tags/{tag}")
        if commit == candidate_commit or not _is_ancestor(
            root, commit, candidate_commit
        ):
            continue
        earlier_deploy.append(tag)
        if _migration_count_at(root, commit) < candidate_migs:
            return tag, "pre-0.1.0-deploy-fallback"
    if earlier_deploy:
        return earlier_deploy[0], "pre-0.1.0-deploy-fallback"
    raise RuntimeError(
        "No previous vX.Y.Z release tag or earlier deploy-* tag found for "
        f"{candidate_ref!r}; pass --previous-ref explicitly."
    )


def _unused_port() -> int:
    with socket.socket() as sock:
        sock.bind(("127.0.0.1", 0))
        return int(sock.getsockname()[1])


def _clean_env() -> dict[str, str]:
    env = {
        key: value
        for key, value in os.environ.items()
        if not key.startswith(("PG", "OPENETRM_PREVIEW_", "ASPNETCORE_", "DOTNET_"))
    }
    env.update(
        {
            "PGTZ": "UTC",
            "DOTNET_CLI_TELEMETRY_OPTOUT": "1",
            "DOTNET_NOLOGO": "1",
        }
    )
    return env


def _build_managed(
    repo_root: Path, dotnet: Path, *, include_seed: bool, env: dict[str, str]
) -> tuple[Path, Path | None]:
    projects = ["src/OpenEtrm.Api/OpenEtrm.Api.csproj"]
    if include_seed:
        projects.append("tools/OpenEtrm.Seed/OpenEtrm.Seed.csproj")
    for project in projects:
        subprocess.run(
            [str(dotnet), "restore", project, "--locked-mode"],
            cwd=repo_root,
            env=env,
            check=True,
            timeout=600,
        )
        subprocess.run(
            [str(dotnet), "build", project, "--no-restore"],
            cwd=repo_root,
            env=env,
            check=True,
            timeout=600,
        )
    api_dll = repo_root / "src/OpenEtrm.Api/bin/Debug/net10.0/OpenEtrm.Api.dll"
    seed_dll = (
        repo_root / "tools/OpenEtrm.Seed/bin/Debug/net10.0/OpenEtrm.Seed.dll"
        if include_seed
        else None
    )
    if not api_dll.is_file():
        raise RuntimeError(f"Built API assembly not found: {api_dll}")
    if seed_dll is not None and not seed_dll.is_file():
        raise RuntimeError(f"Built seed assembly not found: {seed_dll}")
    return api_dll, seed_dll


def _psql_query(psql_cmd: list[str], env: dict[str, str], sql: str) -> str:
    result = subprocess.run(
        psql_cmd,
        input=sql,
        env=env,
        text=True,
        capture_output=True,
        timeout=180,
        check=False,
    )
    if result.returncode != 0:
        raise RuntimeError(f"psql failed:\n{result.stderr}")
    return result.stdout.strip()


def _psql_apply_files(
    psql_cmd: list[str], env: dict[str, str], files: list[Path]
) -> None:
    if not files:
        return
    script = "\n".join(
        "\\i '" + str(path.resolve()).replace("'", "''") + "'" for path in files
    )
    result = subprocess.run(
        psql_cmd,
        input=script + "\n",
        env=env,
        text=True,
        capture_output=True,
        timeout=300,
        check=False,
    )
    if result.returncode != 0:
        raise RuntimeError(f"psql migration batch failed:\n{result.stderr}")


def _use_previous_modules(prev_root: Path) -> None:
    """Import seeding modules from the previous release, whose seed program and API read their output.

    This script's own directory, the candidate's, would otherwise come first.
    """
    sys.path.insert(0, str(prev_root.resolve() / "tools"))
    sys.modules.pop("preview_client", None)


def _seed_db_worker(args: argparse.Namespace) -> int:
    """Seed the disposable DB using the previous release's own preview modules."""
    prev_root = args.prev_root.resolve()
    temporary = args.cluster_dir.resolve()
    psql_cmd = [
        str(args.psql),
        "-X",
        "-h",
        str(temporary),
        "-p",
        str(args.pg_port),
        "-U",
        "preview_owner",
        "-d",
        "postgres",
        "-qAt",
        "-v",
        "ON_ERROR_STOP=1",
    ]
    env = _clean_env()

    def query(sql: str) -> str:
        return _psql_query(psql_cmd, env, sql)

    from factor_history_fixture import calendar as history_calendar
    from factor_history_fixture import seed as seed_history
    from preview_fixture import (
        catalogue_fixture,
        clock_capture_request,
        fixture,
        trading_fixture,
    )
    from regional_seed import install as install_regional
    from seed_fixture_market import load_market
    from seed_session_closes import seed as seed_session_closes
    from swap_fixture import fixture as swap_fixture

    reference, market, security, manifest = fixture(
        prev_root,
        fixing_frames=False,
        date_plan=None,
        window_frames=False,
        publish_clocks=False,
    )
    reference = history_calendar(reference, manifest)
    query(reference)

    clock_request = temporary / "clock-captures.json"
    clock_sql = temporary / "clock-captures.sql"
    clock_request.write_text(
        json.dumps(clock_capture_request(manifest)), encoding="utf-8"
    )
    subprocess.run(
        [
            str(args.dotnet),
            str(args.api_dll),
            "--render-clock-captures",
            str(clock_request),
            str(clock_sql),
        ],
        cwd=prev_root,
        env=env,
        check=True,
        timeout=90,
    )
    marker = "UPDATE ref_data.revisions SET state="
    if marker not in market:
        raise RuntimeError("Synthetic reference sealing point is missing.")
    market = market.replace(marker, clock_sql.read_text(encoding="utf-8") + marker, 1)

    security = load_market(query, market, security, manifest)
    swap_market, swap_manifest = swap_fixture()
    load_market(query, swap_market, "", manifest)
    manifest["inputMarkets"] = [swap_manifest]
    if security:
        query(security)
    query(
        f"SELECT security.initialize_operating_policies("
        f"'{manifest['tenantId']}','{manifest['workspaceId']}');"
    )
    seed_history(query, manifest)
    query(trading_fixture(manifest["catalogId"], swap_defaults=True))
    query(catalogue_fixture(manifest, "https://preview.invalid"))

    regional_info = install_regional(query, manifest)
    seed_session_closes(
        query, manifest, working=(), input_markets=manifest["inputMarkets"]
    )
    manifest_file = temporary / "manifest.json"
    manifest_file.write_text(json.dumps(manifest), encoding="utf-8")
    manifest_file.chmod(0o600)
    (temporary / "regional-info.json").write_text(
        json.dumps(regional_info), encoding="utf-8"
    )
    return 0


def _seed_trades_worker(args: argparse.Namespace) -> int:
    """Book standard + regional trades using the previous release's own seeders."""
    prev_root = args.prev_root.resolve()
    temporary = args.cluster_dir.resolve()
    psql_cmd = [
        str(args.psql),
        "-X",
        "-h",
        str(temporary),
        "-p",
        str(args.pg_port),
        "-U",
        "preview_owner",
        "-d",
        "postgres",
        "-qAt",
        "-v",
        "ON_ERROR_STOP=1",
    ]
    env = _clean_env()

    def query(sql: str) -> str:
        return _psql_query(psql_cmd, env, sql)

    from preview_fixture import trade_booking
    from regional_seed import plan as regional_plan
    from seed_demo_instruments import owned_client, seed_heat_rates
    from seed_preview_positions import seed_positions
    from seed_preview_swaps import seed_swaps

    run_id = (temporary / ".openetrm-preview").read_text(encoding="utf-8").strip()
    manifest = json.loads((temporary / "manifest.json").read_text(encoding="utf-8"))
    regional_info = json.loads(
        (temporary / "regional-info.json").read_text(encoding="utf-8")
    )

    seed_positions(args.url, run_id, temporary)
    seed_swaps(args.url, run_id, temporary)
    seed_heat_rates(owned_client(args.url, run_id, temporary))

    approver = query(
        "SELECT principal_id FROM security.workspace_memberships "
        f"WHERE (tenant_id,workspace_id,login_handle)="
        f"('{manifest['tenantId']}','{manifest['workspaceId']}','approver');"
    )
    seed_plan = regional_plan(
        query,
        manifest,
        regional_info,
        actors={
            "author": "editor",
            "publisher": "approver",
            "administrator": "admin",
            "trader": "trader",
        },
        principals=[approver],
        portfolio_id="d0000000-0000-0000-0000-000000000001",
        parties=trade_booking(),
        select_for=["viewer", "editor", "approver", "trader", "risk"],
    )
    seed_file = temporary / "regional-seed.json"
    seed_file.write_text(json.dumps(seed_plan), encoding="utf-8")
    seed_file.chmod(0o600)

    seed_env = {
        **env,
        "OPENETRM_PREVIEW_ROOT": str(temporary),
        "OPENETRM_PREVIEW_PORT": str(args.api_port),
        "OPENETRM_PREVIEW_WEB": str(temporary / "web"),
        "OPENETRM_PREVIEW_RUNTIME": (
            f"Host={temporary};Port={args.pg_port};Database=postgres;"
            "Username=preview_runtime;SSL Mode=Disable;Timeout=5;"
            "Command Timeout=30;Maximum Pool Size=8"
        ),
        "OPENETRM_PREVIEW_AUTHENTICATOR": (
            f"Host={temporary};Port={args.pg_port};Database=postgres;"
            "Username=preview_authenticator;SSL Mode=Disable;Timeout=5;"
            "Command Timeout=5;Maximum Pool Size=8"
        ),
        "OPENETRM_PREVIEW_CREDENTIAL_KEY": str(temporary / "credential.key"),
        "OPENETRM_PREVIEW_CREDENTIAL_RETRY_KEY": str(
            temporary / "credential-retry.key"
        ),
    }
    subprocess.run(
        [
            str(args.dotnet),
            str(args.seed_dll),
            "--apply",
            str(temporary),
            str(seed_file),
        ],
        cwd=prev_root,
        env=seed_env,
        check=True,
        timeout=300,
    )
    query("ANALYZE;")
    return 0


def _start_api(
    *,
    dotnet: Path,
    api_dll: Path,
    cwd: Path,
    temporary: Path,
    pg_port: int,
    run_id: str,
    env: dict[str, str],
    log_name: str,
) -> tuple[subprocess.Popen[str], str, int, Path]:
    port = _unused_port()
    url = f"http://127.0.0.1:{port}"
    api_env = {
        **env,
        "OPENETRM_PREVIEW_ROOT": str(temporary),
        "OPENETRM_PREVIEW_PORT": str(port),
        "OPENETRM_PREVIEW_WEB": str(temporary / "web"),
        "OPENETRM_PREVIEW_RUNTIME": (
            f"Host={temporary};Port={pg_port};Database=postgres;"
            "Username=preview_runtime;SSL Mode=Disable;Timeout=5;"
            "Command Timeout=30;Maximum Pool Size=8"
        ),
        "OPENETRM_PREVIEW_AUTHENTICATOR": (
            f"Host={temporary};Port={pg_port};Database=postgres;"
            "Username=preview_authenticator;SSL Mode=Disable;Timeout=5;"
            "Command Timeout=5;Maximum Pool Size=8"
        ),
        "OPENETRM_PREVIEW_CREDENTIAL_KEY": str(temporary / "credential.key"),
        "OPENETRM_PREVIEW_CREDENTIAL_RETRY_KEY": str(
            temporary / "credential-retry.key"
        ),
    }
    log_path = temporary / log_name
    log_file = log_path.open("w", encoding="utf-8")
    try:
        proc = subprocess.Popen(
            [str(dotnet), str(api_dll), "--local-preview"],
            cwd=cwd,
            env=api_env,
            stdout=log_file,
            stderr=subprocess.STDOUT,
            text=True,
        )
    finally:
        log_file.close()

    deadline = time.monotonic() + 60.0
    try:
        while time.monotonic() < deadline:
            if proc.poll() is not None:
                raise RuntimeError(
                    f"API exited prematurely ({log_name}):\n"
                    + log_path.read_text(encoding="utf-8", errors="replace")
                )
            try:
                with urlopen(url + "/api/health", timeout=1.0) as response:
                    health = json.load(response)
                if health.get("runId") != run_id:
                    raise RuntimeError("HTTP port responded with unexpected runId.")
                return proc, url, port, log_path
            except OSError:
                time.sleep(0.1)
        raise RuntimeError(
            f"API did not become ready within 60 s ({log_name}):\n"
            + log_path.read_text(encoding="utf-8", errors="replace")
        )
    except BaseException:
        _stop_process(proc)
        raise


def _stop_process(proc: subprocess.Popen[str] | None) -> None:
    if proc is None or proc.poll() is not None:
        return
    proc.terminate()
    try:
        proc.wait(timeout=15)
    except subprocess.TimeoutExpired:
        proc.kill()
        proc.wait(timeout=10)


def _money_amount(value: Any) -> str | None:
    if value is None:
        return None
    if isinstance(value, dict):
        amount = value.get("amount")
        return None if amount is None else str(amount)
    return str(value)


def _currency_code(value: Any) -> str:
    if isinstance(value, dict):
        return str(value.get("code") or value.get("displayCode") or "").lower()
    return str(value or "").lower()


def _find_close_frame(
    client: PreviewClient, session: str, time_zone: str, business_date: str
) -> dict[str, Any]:
    dates = client.call(
        "market/dates",
        {"curve": None, "timeZone": time_zone, "session": session},
        timeout=60,
    )
    for day in dates["dates"]:
        if day["date"] == business_date:
            frames = day["frames"]
            if len(frames) != 1:
                raise RuntimeError(
                    f"Expected 1 close frame for {session} {business_date}, got {len(frames)}"
                )
            return dict(frames[0])
    raise RuntimeError(f"Close frame not found: {session} {business_date}")


def _blotter_position_record(
    session_name: str,
    row: dict[str, Any],
    lots_by_trade: dict[str, str],
) -> dict[str, Any]:
    trade_id = str(row["tradeId"])
    binding_id = str(row.get("bindingId") or row.get("pricingBindingId") or "")
    pos_metrics: dict[str, str | None] = {
        "quantity": _money_amount(row.get("quantity"))
    }
    row_lots = row.get("lots")
    if row_lots is not None:
        pos_metrics["lots"] = str(row_lots)
    elif session_name == PRIMARY_CLOSE_SESSION and trade_id in lots_by_trade:
        pos_metrics["lots"] = lots_by_trade[trade_id]
    val_metrics: dict[str, str | None] = {
        "presentValue": _money_amount(row.get("presentValue")),
        "executionPnl": _money_amount(row.get("executionPnl")),
        "mark": _money_amount(row.get("mark")),
        "fixedPrice": _money_amount(row.get("fixedPrice")),
        "executionPrice": _money_amount(row.get("executionPrice")),
        "markMinusPrice": _money_amount(row.get("markMinusPrice")),
    }
    return {
        "closeSession": session_name,
        "tradeId": trade_id,
        "bindingId": binding_id,
        "book": str(row.get("book") or ""),
        "bookId": str(row.get("bookId") or ""),
        "instrumentType": str(row.get("instrumentType") or ""),
        "currency": _currency_code(row.get("currencyReference") or row.get("currency")),
        "policy": "exact",
        "positionMetrics": pos_metrics,
        "valuationMetrics": val_metrics,
    }


def _capture_snapshot(
    *,
    url: str,
    ref: str,
    commit: str,
    migration_count: int,
    last_migration: str,
    root_definition_revision_id: str,
    psql_cmd: list[str],
    env: dict[str, str],
    known_at_cutoff: str | None = None,
) -> dict[str, Any]:
    client = PreviewClient(url)
    client.bootstrap()
    client.call("profile", {"profile": "trader"})

    retained_trader_ctx_id: str | None = None
    if known_at_cutoff is not None:
        selected = client.call(
            "market/context",
            {
                "effectiveOn": PRIMARY_CLOSE_DAY,
                "mode": "at",
                "knownAt": known_at_cutoff,
                "selection": "latest_correction",
            },
            timeout=60,
        )["context"]
        retained_trader_ctx_id = str(selected["contextId"])

    primary_close = _find_close_frame(
        client, PRIMARY_CLOSE_SESSION, PRIMARY_CLOSE_ZONE, PRIMARY_CLOSE_DAY
    )
    regional_close = _find_close_frame(
        client, REGIONAL_CLOSE_SESSION, REGIONAL_CLOSE_ZONE, REGIONAL_CLOSE_DAY
    )

    # 1. Curves at primary close (nyc_close 2020-12-18) and regional close (uk_close 2020-12-18).
    navigation = client.call("workspace/navigation", timeout=60)
    nav_curves = sorted(
        navigation.get("curves", []),
        key=lambda item: (item.get("code", ""), item.get("marketType", "")),
    )
    curve_records: list[dict[str, Any]] = []
    seen_curve_keys: set[tuple[str, str, str]] = set()
    regional_curve_codes = {
        "gbp_forward",
        "eur_forward",
        "cad_forward",
        "gbp_interest_rates",
        "eur_interest_rates",
        "cad_interest_rates",
        "interest_rates",
    }
    saw_commodity_mark = False
    saw_rate_discount = False
    for session_name, frame, only_codes in (
        (PRIMARY_CLOSE_SESSION, primary_close, None),
        (REGIONAL_CLOSE_SESSION, regional_close, regional_curve_codes),
    ):
        for curve_entry in nav_curves:
            code = curve_entry["code"]
            if only_codes is not None and code not in only_codes:
                continue
            shown = client.call(
                "evaluate",
                {"snapshotId": frame["id"], "curve": code},
                expected=(200, 422),
                timeout=60,
            )
            if client.last_status != 200:
                continue
            raw_policy = shown.get("numericalPolicy")
            if not raw_policy:
                raise RuntimeError(
                    f"Curve evaluation for {code!r} at {session_name} omitted numericalPolicy."
                )
            policy = str(raw_policy)
            currency = str(shown.get("currency") or "").lower()
            for index, point in enumerate(shown.get("points", [])):
                if point.get("maturity"):
                    point_key = str(point["maturity"])
                elif point.get("deliveryFrom") and point.get("deliveryTo"):
                    point_key = f"{point['deliveryFrom']}..{point['deliveryTo']}"
                else:
                    point_key = str(
                        point.get("deliveryFrom")
                        or point.get("label")
                        or point.get("contractId")
                        or point.get("seriesId")
                        or index
                    )
                dedup = (session_name, code, point_key)
                if dedup in seen_curve_keys:
                    disambiguator = (
                        point.get("contractId")
                        or point.get("seriesId")
                        or f"idx{index}"
                    )
                    point_key = f"{point_key}|{disambiguator}"
                    dedup = (session_name, code, point_key)
                seen_curve_keys.add(dedup)
                metrics: dict[str, str | None] = {}
                if "mark" in point:
                    metrics["mark"] = _money_amount(point["mark"])
                elif "value" in point:
                    metrics["mark"] = _money_amount(point["value"])
                elif "price" in point:
                    metrics["mark"] = _money_amount(point["price"])
                if "discountFactor" in point:
                    metrics["discountFactor"] = _money_amount(point["discountFactor"])
                    if metrics["discountFactor"] is not None:
                        saw_rate_discount = True
                elif metrics.get("mark") is not None:
                    saw_commodity_mark = True
                if not metrics:
                    raise RuntimeError(
                        f"Evaluated curve {code!r} point {point_key!r} returned no numeric metrics."
                    )
                curve_records.append(
                    {
                        "closeSession": session_name,
                        "curve": code,
                        "pointKey": point_key,
                        "currency": currency,
                        "policy": policy,
                        "metrics": metrics,
                    }
                )
    if not saw_commodity_mark or not saw_rate_discount:
        raise RuntimeError(
            "Incomplete curve capture: expected both commodity curve marks and rate discount factors "
            f"(commodity={saw_commodity_mark}, rate={saw_rate_discount})."
        )

    # 2. Positions & Valuations via trading/blotter and futures/holdings.
    def _read_context(snapshot_id: str, convention: str) -> dict[str, Any]:
        if retained_trader_ctx_id is not None:
            return {
                "snapshotId": snapshot_id,
                "convention": convention,
                "knowledgeMode": "retained",
                "contextId": retained_trader_ctx_id,
            }
        return {
            "snapshotId": snapshot_id,
            "convention": convention,
            "knowledgeMode": "current",
        }

    futures_holdings = client.call(
        "futures/holdings",
        _read_context(primary_close["id"], "contract_lot_execution_pnl_v2"),
        timeout=60,
    )
    lots_by_trade = {
        row["tradeId"]: str(row["lots"])
        for row in futures_holdings.get("holdings", [])
        if row.get("lots") is not None
    }

    primary_blotter = client.call(
        "trading/blotter",
        {
            "context": _read_context(primary_close["id"], "trading_workspace_v1"),
            "view": BLOTTER_VIEW,
        },
        timeout=120,
    )
    regional_blotter = client.call(
        "trading/blotter",
        {
            "context": _read_context(regional_close["id"], "trading_workspace_v1"),
            "view": BLOTTER_VIEW,
        },
        timeout=120,
    )

    primary_records = [
        _blotter_position_record(PRIMARY_CLOSE_SESSION, row, lots_by_trade)
        for row in primary_blotter.get("holdings", [])
    ]
    regional_records = [
        _blotter_position_record(REGIONAL_CLOSE_SESSION, row, lots_by_trade)
        for row in regional_blotter.get("holdings", [])
    ]
    position_records: list[dict[str, Any]] = [*primary_records, *regional_records]

    # When replaying a pre-upgrade cutoff on the upgraded candidate, also verify
    # that live post-upgrade current-knowledge reads match the historical cutoff
    # (catching any migration that silently mutated business facts at T_mig > T_1).
    if known_at_cutoff is not None:
        live_client = PreviewClient(url)
        live_client.bootstrap()
        live_client.call("profile", {"profile": "trader"})
        live_primary = _find_close_frame(
            live_client, PRIMARY_CLOSE_SESSION, PRIMARY_CLOSE_ZONE, PRIMARY_CLOSE_DAY
        )
        live_blotter = live_client.call(
            "trading/blotter",
            {
                "context": {
                    "snapshotId": live_primary["id"],
                    "convention": "trading_workspace_v1",
                    "knowledgeMode": "current",
                },
                "view": BLOTTER_VIEW,
            },
            timeout=120,
        )
        live_records = [
            _blotter_position_record(PRIMARY_CLOSE_SESSION, row, lots_by_trade)
            for row in live_blotter.get("holdings", [])
        ]
        retained_by_key = {(r["tradeId"], r["bindingId"]): r for r in primary_records}
        live_by_key = {(r["tradeId"], r["bindingId"]): r for r in live_records}
        if live_by_key != retained_by_key:
            for key in sorted(set(retained_by_key) | set(live_by_key)):
                if retained_by_key.get(key) != live_by_key.get(key):
                    record = dict(live_by_key.get(key) or retained_by_key[key])
                    record["closeSession"] = f"{PRIMARY_CLOSE_SESSION}_current"
                    position_records.append(record)

    # Book size statistics directly from live holdings + database curve inventory.
    primary_holdings = primary_blotter.get("holdings", [])
    by_book = dict(Counter(str(row.get("book") or "") for row in primary_holdings))
    by_type = dict(
        Counter(str(row.get("instrumentType") or "") for row in primary_holdings)
    )
    by_currency = dict(
        Counter(
            _currency_code(row.get("currencyReference") or row.get("currency"))
            for row in primary_holdings
        )
    )
    book_names = {
        str(row["bookId"]): str(row.get("book") or "") for row in primary_holdings
    }
    inst_types = {
        (
            str(row["tradeId"]),
            str(row.get("bindingId") or row.get("pricingBindingId") or ""),
        ): str(row.get("instrumentType") or "")
        for row in primary_holdings
    }
    db_counts = json.loads(
        _psql_query(
            psql_cmd,
            env,
            "SELECT json_build_object("
            "'books',(SELECT count(*) FROM trading.books),"
            "'trades',(SELECT count(*) FROM trading.trades),"
            "'distinctCurves',(SELECT count(DISTINCT code) FROM ("
            "  SELECT code FROM market_data.curves UNION SELECT code FROM market_data.rate_curves"
            ") c),"
            "'curveObjects',(SELECT count(*) FROM market_data.curves) + (SELECT count(*) FROM market_data.rate_curves)"
            ")::text;",
        )
    )
    book_size = {
        "books": int(db_counts["books"]),
        "trades": int(db_counts["trades"]),
        "positions": len(primary_holdings),
        "distinctCurves": int(db_counts["distinctCurves"]),
        "curveObjects": int(db_counts["curveObjects"]),
        "byBook": by_book,
        "byInstrumentType": by_type,
        "byCurrency": by_currency,
    }

    # 3. Trading P&L (opening nyc_close 2020-12-17 -> closing nyc_close 2020-12-18).
    # TradingPnlReport binds the root market revision without supplemental market bundles
    # and excludes futures under default AccountingPricingPolicy. All 16 root-market Book B
    # swaps (8 monthly gas/power swaps + 8 heat-rate swaps) are covered here; futures and
    # supplemental-market swaps (8 daily swaps + 3 regional currency swaps) are reconciled
    # in blotter valuations and portfolio risk.
    pnl_client = PreviewClient(url)
    pnl_client.bootstrap()
    pnl_client.call("profile", {"profile": "risk"})
    pnl_opening_close = _find_close_frame(
        pnl_client, PRIMARY_CLOSE_SESSION, PRIMARY_CLOSE_ZONE, OPENING_CLOSE_DAY
    )
    pnl_primary_close = _find_close_frame(
        pnl_client, PRIMARY_CLOSE_SESSION, PRIMARY_CLOSE_ZONE, PRIMARY_CLOSE_DAY
    )
    policies = pnl_client.call("portfolio/pnl/policies", timeout=60)
    root_rev = root_definition_revision_id.lower()
    book_b_pnl_trades = sorted(
        {
            str(row["tradeId"])
            for row in primary_holdings
            if row.get("bookId") == BOOK_B_ID
            and row.get("instrumentType") in ("financial_swap", "heat_rate")
            and str(row.get("definitionRevisionId") or "").lower() == root_rev
        }
    )
    if not book_b_pnl_trades:
        raise RuntimeError(
            "Expected root-market Book B swaps for Trading P&L reconciliation, found none."
        )

    pnl_cutoff = str(known_at_cutoff or primary_blotter["context"]["knownAt"])
    pnl_records: list[dict[str, Any]] = []
    pnl_scopes: list[tuple[str, list[str], list[str] | None]] = [
        ("book_b_root_swaps_and_heat_rates", [BOOK_B_ID], book_b_pnl_trades),
    ]
    pnl_value_fields = (
        "openingValue",
        "closingValue",
        "valueMovement",
        "cash",
        "priorCash",
        "transfers",
        "economicPnl",
        "commissions",
        "explained",
        "residual",
    )
    for scope_name, book_ids, trade_ids in pnl_scopes:
        pnl_request = {
            "opening": {
                "snapshotId": pnl_opening_close["id"],
                "convention": "trading_workspace_v1",
                "knowledgeMode": "at",
            },
            "closing": {
                "snapshotId": pnl_primary_close["id"],
                "convention": "trading_workspace_v1",
                "knowledgeMode": "at",
            },
            "knownAt": pnl_cutoff,
            "bookIds": book_ids,
            "portfolioIds": [],
            "tradeIds": trade_ids,
            "accountingPolicy": policies["accounting"],
            "attributionPolicy": policies["attribution"],
            "factorPolicy": policies["factors"],
            "factorBump": policies["factorBump"]["offered"],
            "time": {
                "mode": "one_calendar_day_model_decay_v1",
                "policy": policies["clockPolicy"],
                "clock": None,
            },
        }
        pnl_response = pnl_client.call("portfolio/pnl/run", pnl_request, timeout=180)
        pnl_report = pnl_response["report"]
        pnl_policy = pnl_report.get("version")
        if not pnl_policy:
            raise RuntimeError("Trading P&L report omitted version/policy.")
        time_by_currency = {
            _currency_code(entry.get("currency")): _money_amount(entry.get("value"))
            for entry in (pnl_report.get("time", {}).get("totals") or [])
        }
        for total in pnl_report.get("totals", []):
            currency = _currency_code(total.get("currency"))
            values = total.get("values") or {}
            metrics = {
                field: _money_amount(values.get(field)) for field in pnl_value_fields
            }
            if currency in time_by_currency:
                metrics["time"] = time_by_currency[currency]
            pnl_records.append(
                {
                    "pnlScope": scope_name,
                    "entryKind": "total",
                    "book": book_names.get(book_ids[0], "Book B"),
                    "bookId": book_ids[0],
                    "tradeId": None,
                    "bindingId": None,
                    "instrumentType": None,
                    "currency": currency,
                    "policy": str(pnl_policy),
                    "metrics": metrics,
                }
            )
        for pos in pnl_report.get("positions", []):
            pos_info = pos.get("position") or {}
            values = pos.get("values") or {}
            currency = _currency_code(
                (values.get("economicPnl") or {}).get("currency")
                or pos_info.get("currency")
            )
            metrics = {
                field: _money_amount(values.get(field)) for field in pnl_value_fields
            }
            pos_book_id = str(pos_info.get("bookId") or book_ids[0])
            pos_trade_id = str(pos_info.get("tradeId") or "")
            pos_binding_id = str(pos_info.get("bindingId") or "")
            pnl_records.append(
                {
                    "pnlScope": scope_name,
                    "entryKind": "position",
                    "book": book_names.get(pos_book_id, ""),
                    "bookId": pos_book_id,
                    "tradeId": pos_trade_id,
                    "bindingId": pos_binding_id,
                    "instrumentType": inst_types.get(
                        (pos_trade_id, pos_binding_id), ""
                    ),
                    "currency": currency,
                    "policy": str(pnl_policy),
                    "metrics": metrics,
                }
            )

    # 4. Portfolio Risk across ALL 3 books at nyc_close 2020-12-18 (every discovered factor).
    risk_client = PreviewClient(url)
    risk_client.bootstrap()
    risk_client.call("profile", {"profile": "risk"})
    if known_at_cutoff is not None:
        risk_selected = risk_client.call(
            "market/context",
            {
                "effectiveOn": PRIMARY_CLOSE_DAY,
                "mode": "at",
                "knownAt": known_at_cutoff,
                "selection": "latest_correction",
            },
            timeout=60,
        )["context"]
        risk_primary_close = _find_close_frame(
            risk_client, PRIMARY_CLOSE_SESSION, PRIMARY_CLOSE_ZONE, PRIMARY_CLOSE_DAY
        )
        risk_context_id = str(risk_selected["contextId"])
    else:
        risk_primary_close = _find_close_frame(
            risk_client, PRIMARY_CLOSE_SESSION, PRIMARY_CLOSE_ZONE, PRIMARY_CLOSE_DAY
        )
        risk_blotter = risk_client.call(
            "trading/blotter",
            {
                "context": {
                    "snapshotId": risk_primary_close["id"],
                    "convention": "trading_workspace_v1",
                    "knowledgeMode": "current",
                },
                "view": BLOTTER_VIEW,
            },
            timeout=120,
        )
        risk_context_id = str(risk_blotter["context"]["contextId"])

    retained_context = {
        "snapshotId": risk_primary_close["id"],
        "convention": "trading_workspace_v1",
        "knowledgeMode": "retained",
        "contextId": risk_context_id,
    }
    catalog = risk_client.call(
        "portfolio/risk/catalog",
        {"context": retained_context, "bookIds": [], "portfolioIds": []},
        timeout=120,
    )
    factors = sorted(
        catalog.get("factors", []),
        key=lambda item: (
            tuple(sorted(item.get("curves") or ())),
            str(item.get("deliveryFrom") or ""),
            str(item.get("deliveryTo") or ""),
            str(item.get("seriesId") or ""),
        ),
    )

    risk_records: list[dict[str, Any]] = []
    risk_fields = ("base", "up", "down", "upPnl", "downPnl", "delta", "gamma")
    for offset in range(0, len(factors), MAX_HOLDINGS_BUMPS):
        chunk = factors[offset : offset + MAX_HOLDINGS_BUMPS]
        risk_request: dict[str, Any] = {
            "context": retained_context,
            "bookIds": [],
            "portfolioIds": [],
            "detail": "holdings",
            "convention": catalog["convention"],
            "numericalPolicy": catalog["numericalPolicy"],
            "pricingPolicy": catalog["pricingPolicy"],
            "stress": [],
            "bumps": [
                {
                    "factor": item["factor"],
                    "size": RISK_BUMP_SIZE,
                    "convention": catalog["bumpConvention"],
                }
                for item in chunk
            ],
        }
        if catalog.get("volatilityDynamicsChoices"):
            risk_request["volatilityDynamics"] = catalog["volatilityDynamicsChoices"][
                0
            ]["id"]
        risk_report = risk_client.call("portfolio/risk", risk_request, timeout=180)
        raw_num_policy = risk_report.get("numericalPolicy") or catalog.get(
            "numericalPolicy"
        )
        if not raw_num_policy:
            raise RuntimeError("Portfolio risk report omitted numericalPolicy.")
        num_policy = str(raw_num_policy)
        raw_disp_policy = (risk_report.get("displayPolicy") or {}).get("implementation")
        if not raw_disp_policy:
            raise RuntimeError(
                "Portfolio risk report omitted displayPolicy.implementation."
            )
        disp_policy = str(raw_disp_policy)
        returned_factors = risk_report.get("factors", [])
        if len(returned_factors) != len(chunk):
            raise RuntimeError(
                f"Expected {len(chunk)} factor risk results, got {len(returned_factors)}."
            )
        for factor_result in returned_factors:
            factor_meta = factor_result.get("factor") or {}
            curves_label = "+".join(sorted(factor_meta.get("curves") or ()))
            delivery_from = str(factor_meta.get("deliveryFrom") or "")
            series_id = str(factor_meta.get("seriesId") or "")
            if delivery_from or series_id:
                factor_key = f"{curves_label}|{delivery_from}|{series_id}"
            else:
                factor_key = str(
                    factor_meta.get("coordinate")
                    or factor_meta.get("id")
                    or curves_label
                )
            for row in factor_result.get("totals", []):
                values = row.get("values") or {}
                display = values.get("display") or {}
                book_id = str(row.get("bookId") or "")
                risk_records.append(
                    {
                        "entryKind": "total",
                        "numericalPolicy": num_policy,
                        "displayPolicy": disp_policy,
                        "factor": factor_key,
                        "book": book_names.get(book_id, ""),
                        "bookId": book_id,
                        "tradeId": None,
                        "bindingId": None,
                        "instrumentType": None,
                        "measure": str(row.get("measure") or ""),
                        "currency": _currency_code(
                            values.get("currencyReference") or values.get("currency")
                        ),
                        "metrics": {
                            field: _money_amount(values.get(field))
                            for field in risk_fields
                        },
                        "displayMetrics": {
                            field: _money_amount(display.get(field))
                            for field in risk_fields
                        },
                    }
                )
            for row in factor_result.get("positions", []):
                values = row.get("values") or {}
                display = values.get("display") or {}
                book_id = str(row.get("bookId") or "")
                trade_id = str(row.get("tradeId") or "")
                binding_id = str(row.get("bindingId") or "")
                risk_records.append(
                    {
                        "entryKind": "position",
                        "numericalPolicy": num_policy,
                        "displayPolicy": disp_policy,
                        "factor": factor_key,
                        "book": book_names.get(book_id, ""),
                        "bookId": book_id,
                        "tradeId": trade_id,
                        "bindingId": binding_id,
                        "instrumentType": str(
                            row.get("instrumentType")
                            or inst_types.get((trade_id, binding_id), "")
                        ),
                        "measure": str(row.get("measure") or ""),
                        "currency": _currency_code(
                            values.get("currencyReference") or values.get("currency")
                        ),
                        "metrics": {
                            field: _money_amount(values.get(field))
                            for field in risk_fields
                        },
                        "displayMetrics": {
                            field: _money_amount(display.get(field))
                            for field in risk_fields
                        },
                    }
                )

    return {
        "ref": ref,
        "commit": commit,
        "knownAt": pnl_cutoff,
        "migrationCount": migration_count,
        "lastMigration": last_migration,
        "bookSize": book_size,
        "closes": {
            "primary": {
                "session": PRIMARY_CLOSE_SESSION,
                "businessDate": PRIMARY_CLOSE_DAY,
                "at": primary_close["at"],
            },
            "opening": {
                "session": PRIMARY_CLOSE_SESSION,
                "businessDate": OPENING_CLOSE_DAY,
                "at": pnl_opening_close["at"],
            },
            "regional": {
                "session": REGIONAL_CLOSE_SESSION,
                "businessDate": REGIONAL_CLOSE_DAY,
                "at": regional_close["at"],
            },
        },
        "curves": curve_records,
        "positions": position_records,
        "pnl": pnl_records,
        "risk": risk_records,
    }


def run_upgrade_reconciliation(
    *,
    root: Path,
    pg_bin: Path,
    dotnet: Path,
    previous_ref: str | None = None,
    candidate_ref: str = "HEAD",
    intended_changes_path: Path | None = None,
    markdown_output: Path | None = None,
    json_output: Path | None = None,
    use_worktree: bool = False,
) -> int:
    """Execute the full in-place upgrade reconciliation and emit reports."""
    resolved_prev, baseline_kind = resolve_previous_ref(
        root, candidate_ref, explicit_ref=previous_ref
    )
    prev_commit = _resolve_commit(root, resolved_prev)
    cand_commit = _resolve_commit(root, candidate_ref)

    bins = {name: pg_bin.resolve() / name for name in ("initdb", "pg_ctl", "psql")}
    for binary in (dotnet.resolve(), *bins.values()):
        if not binary.is_file():
            raise RuntimeError(f"Missing required executable: {binary}")

    env = _clean_env()
    temporary = Path(tempfile.mkdtemp(prefix="openetrm-upgrade-", dir="/tmp")).resolve()
    os.chmod(temporary, 0o700)
    worktrees: list[Path] = []
    pg_started = False
    data_dir = temporary / "cluster/data"
    api_proc: subprocess.Popen[str] | None = None
    previous_sigterm = signal.getsignal(signal.SIGTERM)

    def _handle_sigterm(_signum: int, _frame: Any) -> None:
        raise SystemExit(143)

    signal.signal(signal.SIGTERM, _handle_sigterm)

    try:
        prev_root = temporary / "prev-src"
        subprocess.run(
            ["git", "worktree", "add", "--detach", str(prev_root), prev_commit],
            cwd=root,
            check=True,
            capture_output=True,
            text=True,
        )
        worktrees.append(prev_root)

        if use_worktree:
            cand_root = root
        else:
            cand_root = temporary / "cand-src"
            subprocess.run(
                ["git", "worktree", "add", "--detach", str(cand_root), cand_commit],
                cwd=root,
                check=True,
                capture_output=True,
                text=True,
            )
            worktrees.append(cand_root)

        intended_file = intended_changes_path or (
            cand_root / "docs/releases/intended-changes.json"
        )
        intended_changes = load_intended_changes(intended_file)

        print(
            f"Building previous release {resolved_prev} ({prev_commit[:12]})...",
            flush=True,
        )
        prev_api_dll, prev_seed_dll = _build_managed(
            prev_root, dotnet.resolve(), include_seed=True, env=env
        )
        assert prev_seed_dll is not None
        print(f"Building candidate {candidate_ref} ({cand_commit[:12]})...", flush=True)
        cand_api_dll, _ = _build_managed(
            cand_root, dotnet.resolve(), include_seed=False, env=env
        )

        # Initialize disposable PostgreSQL 19 cluster.
        cluster_dir = temporary / "cluster"
        cluster_dir.mkdir(mode=0o700)
        (cluster_dir / "web").mkdir()
        run_id = str(uuid4())
        (cluster_dir / ".openetrm-preview").write_text(run_id, encoding="utf-8")
        for key_name in ("credential.key", "credential-retry.key"):
            key_path = cluster_dir / key_name
            with os.fdopen(
                os.open(key_path, os.O_WRONLY | os.O_CREAT | os.O_EXCL, 0o600), "wb"
            ) as handle:
                handle.write(secrets.token_bytes(32))
        shutil.copyfile(
            prev_root / "deploy/process-limits.example.json",
            cluster_dir / "process-limits.json",
        )

        pg_port = _unused_port()
        subprocess.run(
            [
                str(bins["initdb"]),
                "-D",
                str(data_dir),
                "--auth-local=trust",
                "--auth-host=reject",
                "--encoding=UTF8",
                "--locale=C",
                "--no-instructions",
                "--username=preview_owner",
            ],
            env=env,
            check=True,
            capture_output=True,
            text=True,
            timeout=90,
        )
        subprocess.run(
            [
                str(bins["pg_ctl"]),
                "-D",
                str(data_dir),
                "-w",
                "-t",
                "15",
                "-l",
                str(cluster_dir / "postgres.log"),
                "-o",
                shlex.join(
                    [
                        "-k",
                        str(cluster_dir),
                        "-h",
                        "",
                        "-p",
                        str(pg_port),
                        "-c",
                        "track_commit_timestamp=on",
                        "-c",
                        "track_activity_query_size=16384",
                    ]
                ),
                "start",
            ],
            env=env,
            check=True,
            capture_output=True,
            text=True,
            timeout=90,
        )
        pg_started = True
        psql_cmd = [
            str(bins["psql"]),
            "-X",
            "-h",
            str(cluster_dir),
            "-p",
            str(pg_port),
            "-U",
            "preview_owner",
            "-d",
            "postgres",
            "-qAt",
            "-v",
            "ON_ERROR_STOP=1",
        ]

        # Step (a): Apply previous release bootstrap + migrations, then seed.
        print(
            f"Applying bootstrap and previous migrations from {resolved_prev}...",
            flush=True,
        )
        prev_migrations = sorted((prev_root / "db/migrations").glob(MIGRATION_GLOB))
        _psql_apply_files(
            psql_cmd, env, [prev_root / "db/bootstrap.sql", *prev_migrations]
        )
        prev_migration_names = {migration.name for migration in prev_migrations}

        print("Seeding standard synthetic data + regional market inputs...", flush=True)
        subprocess.run(
            [
                sys.executable,
                str(Path(__file__).resolve()),
                "--seed-phase",
                "db",
                "--prev-root",
                str(prev_root),
                "--cluster-dir",
                str(cluster_dir),
                "--pg-port",
                str(pg_port),
                "--psql",
                str(bins["psql"]),
                "--dotnet",
                str(dotnet.resolve()),
                "--api-dll",
                str(prev_api_dll),
            ],
            cwd=prev_root,
            env=env,
            check=True,
            timeout=300,
        )
        seeded_manifest = json.loads(
            (cluster_dir / "manifest.json").read_text(encoding="utf-8")
        )
        root_definition_revision_id = str(seeded_manifest["revisionId"])

        api_proc, prev_url, prev_api_port, _ = _start_api(
            dotnet=dotnet.resolve(),
            api_dll=prev_api_dll,
            cwd=prev_root,
            temporary=cluster_dir,
            pg_port=pg_port,
            run_id=run_id,
            env=env,
            log_name="prev-api.log",
        )
        print(
            "Booking standard + regional synthetic trades on previous release...",
            flush=True,
        )
        subprocess.run(
            [
                sys.executable,
                str(Path(__file__).resolve()),
                "--seed-phase",
                "trades",
                "--prev-root",
                str(prev_root),
                "--cluster-dir",
                str(cluster_dir),
                "--pg-port",
                str(pg_port),
                "--psql",
                str(bins["psql"]),
                "--dotnet",
                str(dotnet.resolve()),
                "--seed-dll",
                str(prev_seed_dll),
                "--url",
                prev_url,
                "--api-port",
                str(prev_api_port),
            ],
            cwd=prev_root,
            env=env,
            check=True,
            timeout=300,
        )

        # Step (b): Record valuations, positions, curves, P&L, and risk on previous release.
        print(
            "Recording pre-upgrade valuations, positions, curves, P&L, and risk...",
            flush=True,
        )
        before_snapshot = _capture_snapshot(
            url=prev_url,
            ref=resolved_prev,
            commit=prev_commit,
            migration_count=len(prev_migrations),
            last_migration=prev_migrations[-1].name,
            root_definition_revision_id=root_definition_revision_id,
            psql_cmd=psql_cmd,
            env=env,
            known_at_cutoff=None,
        )
        _stop_process(api_proc)
        api_proc = None

        # Step (c): Upgrade the SAME database in place with new migrations ONLY (never re-seeding).
        cand_migrations = sorted((cand_root / "db/migrations").glob(MIGRATION_GLOB))
        cand_names = {migration.name for migration in cand_migrations}
        missing = sorted(prev_migration_names - cand_names)
        if missing:
            raise RuntimeError(
                f"Candidate is missing previously applied migrations: {missing[:5]}"
            )
        new_migrations = [
            migration
            for migration in cand_migrations
            if migration.name not in prev_migration_names
        ]
        print(
            f"Upgrading database in place: applying {len(new_migrations)} new migration(s)...",
            flush=True,
        )
        for migration in new_migrations:
            _psql_query(psql_cmd, env, migration.read_text(encoding="utf-8"))
        _psql_query(psql_cmd, env, "ANALYZE;")

        shutil.copyfile(
            cand_root / "deploy/process-limits.example.json",
            cluster_dir / "process-limits.json",
        )

        # Step (d): Start candidate API against the upgraded database and record again
        # at the exact pre-upgrade knowledge cutoff (plus live current-knowledge verification).
        api_proc, cand_url, _, _ = _start_api(
            dotnet=dotnet.resolve(),
            api_dll=cand_api_dll,
            cwd=cand_root,
            temporary=cluster_dir,
            pg_port=pg_port,
            run_id=run_id,
            env=env,
            log_name="cand-api.log",
        )
        print(
            "Recording post-upgrade valuations, positions, curves, P&L, and risk...",
            flush=True,
        )
        after_snapshot = _capture_snapshot(
            url=cand_url,
            ref=candidate_ref,
            commit=cand_commit,
            migration_count=len(cand_migrations),
            last_migration=cand_migrations[-1].name,
            root_definition_revision_id=root_definition_revision_id,
            psql_cmd=psql_cmd,
            env=env,
            known_at_cutoff=str(before_snapshot["knownAt"]),
        )
        _stop_process(api_proc)
        api_proc = None

        report = reconcile(
            before_snapshot,
            after_snapshot,
            intended_changes=intended_changes,
            migrations_applied=[migration.name for migration in new_migrations],
            baseline_kind=baseline_kind,
        )
        markdown = render_markdown_report(report)
        print("\n" + markdown, flush=True)
        if markdown_output is not None:
            markdown_output.parent.mkdir(parents=True, exist_ok=True)
            markdown_output.write_text(markdown + "\n", encoding="utf-8")
        if json_output is not None:
            json_output.parent.mkdir(parents=True, exist_ok=True)
            json_output.write_text(
                json.dumps(report.to_dict(), indent=2, sort_keys=True) + "\n",
                encoding="utf-8",
            )
        return 0 if report.ok else 1
    finally:
        signal.signal(signal.SIGTERM, previous_sigterm)
        try:
            _stop_process(api_proc)
        except (OSError, subprocess.SubprocessError) as exc:
            print(
                f"Warning: failed to stop API process cleanly: {exc}", file=sys.stderr
            )
        if pg_started or (data_dir / "postmaster.pid").exists():
            try:
                subprocess.run(
                    [
                        str(bins["pg_ctl"]),
                        "-D",
                        str(data_dir),
                        "-m",
                        "immediate",
                        "-w",
                        "stop",
                    ],
                    env=env,
                    capture_output=True,
                    check=False,
                    timeout=30,
                )
            except (OSError, subprocess.SubprocessError) as exc:
                print(
                    f"Warning: failed to stop throwaway PostgreSQL cleanly: {exc}",
                    file=sys.stderr,
                )
        for worktree in worktrees:
            try:
                subprocess.run(
                    ["git", "worktree", "remove", "--force", str(worktree)],
                    cwd=root,
                    capture_output=True,
                    check=False,
                    timeout=30,
                )
            except (OSError, subprocess.SubprocessError) as exc:
                print(
                    f"Warning: failed to remove temporary worktree {worktree}: {exc}",
                    file=sys.stderr,
                )
        try:
            subprocess.run(
                ["git", "worktree", "prune"],
                cwd=root,
                capture_output=True,
                check=False,
                timeout=30,
            )
        except (OSError, subprocess.SubprocessError) as exc:
            print(
                f"Warning: failed to prune temporary git worktrees: {exc}",
                file=sys.stderr,
            )
        shutil.rmtree(temporary, ignore_errors=True)


def main(argv: list[str] | None = None) -> int:
    """CLI entry point for the in-place upgrade reconciliation harness."""
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--root", type=Path, default=ROOT)
    parser.add_argument("--pg-bin", type=Path)
    parser.add_argument("--dotnet", type=Path)
    parser.add_argument("--previous-ref", default=None)
    parser.add_argument("--candidate-ref", default="HEAD")
    parser.add_argument("--intended-changes", type=Path, default=None)
    parser.add_argument("--markdown-output", type=Path, default=None)
    parser.add_argument("--json-output", type=Path, default=None)
    parser.add_argument(
        "--worktree",
        action="store_true",
        help="Build and test the current working tree instead of a clean detached worktree.",
    )

    # Internal seeding subprocess flags.
    parser.add_argument("--seed-phase", choices=("db", "trades"), default=None)
    parser.add_argument("--prev-root", type=Path, default=None)
    parser.add_argument("--cluster-dir", type=Path, default=None)
    parser.add_argument("--pg-port", type=int, default=None)
    parser.add_argument("--psql", type=Path, default=None)
    parser.add_argument("--api-dll", type=Path, default=None)
    parser.add_argument("--seed-dll", type=Path, default=None)
    parser.add_argument("--url", default=None)
    parser.add_argument("--api-port", type=int, default=None)

    args = parser.parse_args(argv)
    if args.seed_phase is not None:
        _use_previous_modules(args.prev_root)
    if args.seed_phase == "db":
        return _seed_db_worker(args)
    if args.seed_phase == "trades":
        return _seed_trades_worker(args)

    if args.pg_bin is None or args.dotnet is None:
        parser.error("--pg-bin and --dotnet are required.")
    return run_upgrade_reconciliation(
        root=args.root.resolve(),
        pg_bin=args.pg_bin,
        dotnet=args.dotnet,
        previous_ref=args.previous_ref,
        candidate_ref=args.candidate_ref,
        intended_changes_path=args.intended_changes,
        markdown_output=args.markdown_output,
        json_output=args.json_output,
        use_worktree=args.worktree,
    )


if __name__ == "__main__":
    sys.exit(main())
