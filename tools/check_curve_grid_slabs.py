#!/usr/bin/env python3
"""Native PostgreSQL 19 qualification for Proposal P48B (migration 0492).

Verifies:
- D541 predecessor helper upgrade guards (drift & missing-helper refusals
  across all 10 guarded helpers),
- D541 populated-database upgrade converting power_data.prices and
  market_data.interval_series_values to monthly RANGE partitioning + BRIN
  (including Dec-9999 overflow rows routed safely to *_p_default) with 100%
  row/constraint/FK/RLS preservation, partition pruning, and default-occupied
  structured refusal,
- Packed FTR curve-grid slabs (curve_grids, curve_grid_slabs,
  curve_grid_slab_publications, curve_grid_slab_knowledge_receipts):
  * C1: READ COMMITTED isolation guard + catalog-global publication_order
    journal + concurrent cross-date publication serialization,
  * C2: openetrm_risk_worker service-revocation & attempt-lease fence on
    direct SELECT, read_curve_grid_slab, and read_curve_grid_slab_headers,
  * H1: D375 temporal visibility across all 4 tables, historical hidden
    definition-revision refusal, and same-transaction publish+read safety,
  * H2: installation-operator-only ManageInfrastructure DDL guard (refusing
    PublishMarketData, viewer, and delegated agents) and
    vol_surface_close_sweep_v1 write-scope trigger enforcement,
  * H4: SECURITY DEFINER read_curve_grid_slab_headers certifying freshly
    committed slabs, bounded span, and openetrm_runtime partition pruning,
  * H5: full SQL binary header/dimension/flags/scale/reserved/trailing-mask
    validation including 2x3 into 3x2 transposed slab refusal,
  * M1: statement-level guard_definition (single generation bump per bulk
    INSERT), statement-level guard_observation, and statement-level
    z_record_market_observation firing after guard_observation without
    blocking invalid inserts on 730849102,
  * M2: PG18->19 continuity digest locking relkind IN ('r','p') and
    prepare_postgresql_upgrade xid8 inventory classification,
  * M4/L4: pre-lock validations, reference_access before revision-state leak,
    preliminary-after-final refusal, and 120k-pt LZ4 compression,
- Live C# CurveGridSlabStore & typed binary observation hydration parity.
"""

from __future__ import annotations

import argparse
import hashlib
import json
import os
import shlex
import shutil
import struct
import subprocess
import sys
import tempfile
import threading
import time
from pathlib import Path
from uuid import uuid4

SOURCE = Path(__file__).resolve().parents[1]
MIGRATION = "0492_curve_grid_slabs_and_partitioning.sql"


def sql_literal(value: object) -> str:
    """Encode a scalar value as a single-quoted PostgreSQL literal."""
    return "'" + str(value).replace("'", "''") + "'"


def bytea_literal(data: bytes) -> str:
    """Encode raw bytes as a PostgreSQL hex bytea literal."""
    return "'\\x" + data.hex() + "'::bytea"


def check(name: str, condition: bool, detail: object = None) -> None:
    """Assert a named verification invariant and emit a PASS line."""
    if not condition:
        raise AssertionError(f"{name}: {detail}")
    print("PASS p48b: " + name, flush=True)


def rejection(body: str, message: str | None = None, state: str = "P0001") -> str:
    """Build a DO block asserting that body raises the expected SQLSTATE/message."""
    guard = (
        ""
        if message is None
        else f"IF SQLERRM <> {sql_literal(message)} THEN RAISE; END IF;"
    )
    return (
        f"DO $$ BEGIN {body}; RAISE EXCEPTION 'Expected rejection'; "
        f"EXCEPTION WHEN SQLSTATE '{state}' THEN {guard} END $$;"
    )


def encode_slab_i64e6_v1(
    node_count: int,
    tenor_count: int,
    grid_hash: bytes,
    values: list[int | None],
) -> tuple[bytes, bytes]:
    """Encode a synthetic ftr_slab_i64e6_v1 binary slab and return (payload, sha256)."""
    point_count = node_count * tenor_count
    if len(grid_hash) != 32:
        raise ValueError("grid_hash must be 32 bytes")
    if len(values) != point_count:
        raise ValueError("values length mismatch")
    mask = bytearray((point_count + 7) // 8)
    raw_values = bytearray(point_count * 8)
    for idx, val in enumerate(values):
        if val is None:
            continue
        mask[idx >> 3] |= 1 << (idx & 7)
        struct.pack_into("<q", raw_values, idx * 8, val)
    header = struct.pack(
        "<8sIIIi32s8s",
        b"OETRMG01",
        0,
        node_count,
        tenor_count,
        -6,
        grid_hash,
        b"\x00" * 8,
    )
    payload = header + bytes(mask) + bytes(raw_values)
    return payload, hashlib.sha256(payload).digest()


def plan_uses_only_relation(
    plan_node: dict[str, object], expected_relation: str
) -> tuple[bool, set[str]]:
    """Collect all scanned relation names in an EXPLAIN JSON tree."""
    relations: set[str] = set()

    def walk(node: dict[str, object]) -> None:
        rel = node.get("Relation Name")
        if isinstance(rel, str):
            relations.add(rel)
        subplans = node.get("Plans")
        if isinstance(subplans, list):
            for child in subplans:
                if isinstance(child, dict):
                    walk(child)

    walk(plan_node)
    return relations == {expected_relation}, relations


def resolve_api_checks_dll(
    dotnet: Path | None,
    api_checks_dll: Path | None,
    no_build: bool,
    env: dict[str, str],
) -> Path | None:
    """Resolve or build OpenEtrm.Api.Checks.dll when --dotnet is supplied."""
    if api_checks_dll is not None:
        return api_checks_dll.resolve()
    if dotnet is None:
        return None
    if not no_build:
        subprocess.run(
            [
                str(dotnet),
                "build",
                "tests/OpenEtrm.Api.Checks/OpenEtrm.Api.Checks.csproj",
                "--no-restore",
            ],
            cwd=SOURCE,
            env=env,
            check=True,
        )
    for config in ("Debug", "Release"):
        candidate = (
            SOURCE
            / f"tests/OpenEtrm.Api.Checks/bin/{config}/net10.0/OpenEtrm.Api.Checks.dll"
        )
        if candidate.is_file():
            return candidate
    raise FileNotFoundError(
        "OpenEtrm.Api.Checks.dll not found under bin/Debug or bin/Release."
    )


def main() -> None:
    """Run all native PostgreSQL 19 checks for migration 0492."""
    parser = argparse.ArgumentParser(
        description="Qualify P48B migration 0492 on disposable PG19."
    )
    parser.add_argument(
        "--pg-bin",
        type=Path,
        required=True,
        help="Directory with PostgreSQL 19 binaries",
    )
    parser.add_argument(
        "--dotnet",
        type=Path,
        default=None,
        help="Optional dotnet executable for live store checks",
    )
    parser.add_argument(
        "--api-checks-dll",
        type=Path,
        default=None,
        help="Optional prebuilt OpenEtrm.Api.Checks.dll for live typed binary store checks",
    )
    parser.add_argument(
        "--no-build",
        action="store_true",
        help="Skip building OpenEtrm.Api.Checks when --dotnet is supplied",
    )
    args = parser.parse_args()
    pg_bin = args.pg_bin.resolve()

    sys.path.insert(0, str(SOURCE / "tools"))
    from assistant_context import migration_body
    from check_fact_anchor_upgrade import run_checks as check_upgrade_guard
    from native_read_transport import NativeReadTransport
    from preview_fixture import fixture as baseline
    from seed_fixture_market import load_market

    env = {k: v for k, v in os.environ.items() if not k.startswith("PG")}
    env["PGTZ"] = "UTC"
    owned = Path(tempfile.mkdtemp(prefix="openetrm-p48b-", dir="/tmp")).resolve()
    data = owned / "data"
    port = "55492"
    transport: NativeReadTransport | None = None
    psql = [
        str(pg_bin / "psql"),
        "-X",
        "-h",
        str(owned),
        "-p",
        port,
        "-U",
        "preview_owner",
        "-d",
        "postgres",
        "-qAt",
        "-v",
        "ON_ERROR_STOP=1",
    ]

    def run_sql(
        sql: str,
        *,
        checked: bool = True,
        timeout: int = 90,
        user: str | None = None,
    ) -> subprocess.CompletedProcess[str]:
        cmd = list(psql)
        if user is not None:
            cmd[cmd.index("-U") + 1] = user
        result = subprocess.run(
            cmd,
            input=transport.prepare(sql)
            if (transport is not None and user is None)
            else sql,
            text=True,
            capture_output=True,
            env=env,
            timeout=timeout,
            cwd=SOURCE,
            check=False,
        )
        if checked and result.returncode != 0:
            raise RuntimeError(result.stderr)
        if transport is not None and user is None and result.returncode == 0:
            result.stdout = transport.receive(result.stdout)
        return result

    def query(sql: str, *, user: str | None = None) -> str:
        return run_sql(sql, checked=True, user=user).stdout.strip()

    passed = 0

    def record(name: str, condition: bool, detail: object = None) -> None:
        nonlocal passed
        check(name, condition, detail)
        passed += 1

    startup_attempted = False
    try:
        subprocess.run(
            [
                str(pg_bin / "initdb"),
                "-D",
                str(data),
                "--auth-local=trust",
                "--auth-host=reject",
                "--encoding=UTF8",
                "--locale=C",
                "--no-instructions",
                "--username=preview_owner",
            ],
            check=True,
            capture_output=True,
            env=env,
            cwd=SOURCE,
        )
        startup_attempted = True
        subprocess.run(
            [
                str(pg_bin / "pg_ctl"),
                "-D",
                str(data),
                "-w",
                "-t",
                "15",
                "-l",
                str(owned / "postgres.log"),
                "-o",
                shlex.join(
                    [
                        "-k",
                        str(owned),
                        "-h",
                        "",
                        "-p",
                        port,
                        "-c",
                        "track_commit_timestamp=on",
                    ]
                ),
                "start",
            ],
            check=True,
            capture_output=True,
            env=env,
            cwd=SOURCE,
        )
        assert Path(query("SHOW data_directory;")).resolve() == data

        # ------------------------------------------------------------------
        # 1. Apply 0001..0491 and test D541 upgrade guards (all 10 helpers)
        # ------------------------------------------------------------------
        all_migrations = sorted(
            (SOURCE / "db/migrations").glob("[0-9][0-9][0-9][0-9]_*.sql")
        )
        mig_0492 = next((p for p in all_migrations if p.name == MIGRATION), None)
        assert mig_0492 is not None, f"Missing {MIGRATION}"
        pre_migs = [p for p in all_migrations if p.name < MIGRATION]
        query(
            (SOURCE / "db/bootstrap.sql").read_text()
            + "\n"
            + "\n".join(p.read_text() for p in pre_migs)
        )

        guarded_signatures = (
            "market_data.guard_definition()",
            "market_data.guard_observation()",
            "security.record_market_event()",
            "security.certify_knowledge(uuid)",
            "security.postgresql_upgrade_data_digest()",
            "security.prepare_postgresql_upgrade(uuid,text,text)",
            "risk.worker_read()",
            "risk.require_worker_attempt()",
            "automation.operator(text)",
            "automation.guard_vol_surface_sweep_non_fit()",
        )
        check_upgrade_guard(
            query,
            mig_0492,
            number="0492",
            guard="p48b_upgrade",
            signatures=guarded_signatures,
        )
        for sig in guarded_signatures:
            res = run_sql(
                f"BEGIN; ALTER FUNCTION {sig} RENAME TO synthetic_missing_p48b_helper;"
                + migration_body(mig_0492.read_text())
                + "ROLLBACK;",
                checked=False,
            )
            assert res.returncode != 0 and "p48b_upgrade" in res.stderr, (
                sig,
                res.stderr,
            )
        record(
            "D541 upgrade guards refuse drifted or missing predecessor helpers (all 10 helpers)",
            True,
        )

        # ------------------------------------------------------------------
        # 2. Populate pre-0492 database across multiple months + Dec-9999 (H3)
        # ------------------------------------------------------------------
        transport = NativeReadTransport()
        reference, market, security_sql, manifest = baseline(
            SOURCE, market_effective_to="2028-01-01"
        )
        query(reference)
        security_sql = load_market(query, market, security_sql, manifest)
        if security_sql.strip():
            query(security_sql)

        catalog = str(manifest["catalogId"])
        revision = str(manifest["revisionId"])
        ref_catalog = str(manifest["referenceCatalogId"])
        ref_revision = str(manifest["referenceRevisionId"])
        tenant = str(manifest["tenantId"])
        workspace = str(manifest["workspaceId"])

        def issue(
            profile: str = "viewer",
            seconds: int = 120,
            login: str = "preview_runtime",
            login_kind: str = "human_interactive",
            delegation: str | None = None,
        ) -> str:
            del_sql = "NULL" if delegation is None else sql_literal(delegation)
            return query(
                "SET SESSION AUTHORIZATION preview_authenticator; "
                f"SELECT security.issue_context('https://preview.invalid','{profile}','{login_kind}',"
                f"'{tenant}','{workspace}',{del_sql},'{login}',{seconds});"
            )

        def runtime_tx(
            profile: str,
            sql: str,
            *,
            commit: bool = True,
            seconds: int = 120,
            isolation: str | None = None,
            login_kind: str = "human_interactive",
            delegation: str | None = None,
        ) -> str:
            token = issue(
                profile,
                seconds=seconds,
                login_kind=login_kind,
                delegation=delegation,
            )
            begin = (
                "BEGIN;" if isolation is None else f"BEGIN ISOLATION LEVEL {isolation};"
            )
            end = "COMMIT;" if commit else "ROLLBACK;"
            return (
                f"{begin} SET LOCAL SESSION AUTHORIZATION preview_runtime; "
                f"SELECT security.use_context('{token}'); {sql} {end}"
            )

        # Seed power_data.prices across 3 months + Dec-9999 extreme row (H3).
        collector_principal = str(uuid4())
        collector_login = "p48b_seed_collector"
        power_source = str(uuid4())
        power_job = str(uuid4())
        power_attempt = str(uuid4())
        query(
            f"""BEGIN;
            INSERT INTO security.principals VALUES ('{collector_principal}','service',true);
            INSERT INTO security.workspace_memberships
              VALUES ('{tenant}','{workspace}','{collector_principal}','{collector_login}','Synthetic collector',true,1);
            INSERT INTO power_data.collectors
              VALUES ('{collector_login}','{collector_principal}','{tenant}','{workspace}','{catalog}');
            INSERT INTO power_data.jobs
              VALUES ('{power_job}',gen_random_uuid(),'Synthetic P48B job','{collector_login}','{catalog}',
                      'PJM',true,false,'0 8 * * *','UTC',-1,-1);
            INSERT INTO power_data.sources
              (id,catalog_id,name,provider,dataset,market,point,minutes,reference_catalog_id,reference_revision_id,
               location_code,clock_code,currency_code,quantity_code)
            SELECT '{power_source}','{catalog}','Synthetic P48B source','PJM','da_hrl_lmps','DA','p48b_node',60,
                   '{ref_catalog}','{ref_revision}',
                   (SELECT code FROM ref_data.locations WHERE catalog_id='{ref_catalog}' AND revision_id='{ref_revision}' ORDER BY code LIMIT 1),
                   (SELECT code FROM ref_data.clock_rules WHERE catalog_id='{ref_catalog}' AND revision_id='{ref_revision}' ORDER BY code LIMIT 1),
                   (SELECT code FROM ref_data.currencies WHERE catalog_id='{ref_catalog}' AND revision_id='{ref_revision}' ORDER BY code LIMIT 1),
                   (SELECT code FROM ref_data.quantity_specifications WHERE catalog_id='{ref_catalog}' AND revision_id='{ref_revision}' ORDER BY code LIMIT 1);
            INSERT INTO power_data.attempts
              (id,job_id,generation,worker_pid,security_generation,from_date,through_date,started_at,state,finished_at,error_code,catalog_id)
            VALUES ('{power_attempt}','{power_job}',gen_random_uuid(),pg_backend_pid(),1,
                    '2025-11-15','2025-11-15',clock_timestamp(),'succeeded',clock_timestamp(),NULL,'{catalog}');
            INSERT INTO power_data.batches(id,catalog_id,publication_xid)
            VALUES ('{power_attempt}','{catalog}',pg_current_xact_id());
            INSERT INTO power_data.prices(batch_id,source_id,starts_at,ends_at,price,provider_revision,catalog_id)
            VALUES
              ('{power_attempt}','{power_source}','2025-11-15T05:00:00Z','2025-11-15T06:00:00Z',31.25,1,'{catalog}'),
              ('{power_attempt}','{power_source}','2025-11-15T06:00:00Z','2025-11-15T07:00:00Z',32.50,1,'{catalog}'),
              ('{power_attempt}','{power_source}','2025-12-20T10:00:00Z','2025-12-20T11:00:00Z',45.75,1,'{catalog}'),
              ('{power_attempt}','{power_source}','2026-01-10T14:00:00Z','2026-01-10T15:00:00Z',52.125,1,'{catalog}'),
              ('{power_attempt}','{power_source}','9999-12-15T00:00:00Z','9999-12-15T01:00:00Z',60.0,1,'{catalog}');
            COMMIT;"""
        )

        # Seed market_data.interval_series_values across 3 months + Dec-9999 extreme row (H3).
        req_def = str(uuid4())
        req_rev = str(uuid4())
        value_spec = query(
            f"SELECT code FROM ref_data.value_specifications "
            f"WHERE catalog_id='{ref_catalog}' AND revision_id='{ref_revision}' AND kind='dimensionless' ORDER BY code LIMIT 1;"
        )
        clock_code = query(
            f"SELECT code FROM ref_data.clock_rules "
            f"WHERE catalog_id='{ref_catalog}' AND revision_id='{ref_revision}' ORDER BY code LIMIT 1;"
        )
        def_resp = json.loads(
            query(
                runtime_tx(
                    "editor",
                    f"SELECT market_data.define_interval_series('{req_def}',"
                    f"'{hashlib.sha256(req_def.encode()).hexdigest()}','{catalog}','{ref_catalog}','{ref_revision}',"
                    f"'p48b_pre_series','Synthetic P48B interval series','capacity_factor_forecast',"
                    f"'{value_spec}','{clock_code}',60);",
                )
            )
        )
        series_id = str(def_resp["seriesId"])
        query(
            runtime_tx(
                "editor",
                f"SELECT market_data.append_interval_series_revision('{series_id}','{req_rev}',"
                f"'{hashlib.sha256(req_rev.encode()).hexdigest()}',0,'Pre-0492 multi-month seed',"
                "ARRAY['2025-11-15T05:00:00Z','2026-01-10T14:00:00Z','2026-02-05T08:00:00Z']::timestamptz[],"
                "ARRAY['2025-11-15T06:00:00Z','2026-01-10T15:00:00Z','2026-02-05T09:00:00Z']::timestamptz[],"
                "ARRAY['0.45','0.55','0.65']::text[]);",
            )
        )
        # Seed a Dec-9999 legacy row directly on revision 1 to test Dec-9999 upgrade safety (H3).
        query(
            f"INSERT INTO market_data.interval_series_values VALUES "
            f"('{catalog}','{series_id}',1,'9999-12-15T00:00:00Z','9999-12-15T01:00:00Z',0.75);"
        )

        pre_prices_json = query(
            "SELECT jsonb_agg(to_jsonb(p) ORDER BY p.batch_id, p.source_id, p.starts_at)::text "
            "FROM power_data.prices p;"
        )
        pre_isv_json = query(
            "SELECT jsonb_agg(to_jsonb(v) ORDER BY v.catalog_id, v.series_id, v.revision, v.starts_at)::text "
            "FROM market_data.interval_series_values v;"
        )

        # Apply migration 0492 onto the populated database (including Dec-9999 rows)!
        query(mig_0492.read_text())
        record(
            "0492 applies cleanly to a populated 0491 database including Dec-9999 rows (H3)",
            True,
        )

        post_prices_json = query(
            "SELECT jsonb_agg(to_jsonb(p) ORDER BY p.batch_id, p.source_id, p.starts_at)::text "
            "FROM power_data.prices p;"
        )
        post_isv_json = query(
            "SELECT jsonb_agg(to_jsonb(v) ORDER BY v.catalog_id, v.series_id, v.revision, v.starts_at)::text "
            "FROM market_data.interval_series_values v;"
        )
        record(
            "D541 upgrade preserves 100% of power_data.prices rows (incl. Dec-9999 in prices_p_default)",
            json.loads(post_prices_json) == json.loads(pre_prices_json)
            and len(json.loads(post_prices_json)) == 5
            and query("SELECT count(*) FROM power_data.prices_p_default;") == "1",
            post_prices_json,
        )
        record(
            "D541 upgrade preserves 100% of interval_series_values rows (incl. Dec-9999 in default)",
            json.loads(post_isv_json) == json.loads(pre_isv_json)
            and len(json.loads(post_isv_json)) == 4
            and query(
                "SELECT count(*) FROM market_data.interval_series_values_p_default;"
            )
            == "1",
            post_isv_json,
        )

        # H3: default-occupied refusal when an out-of-window month already landed in *_p_default.
        query(
            f"""BEGIN;
            INSERT INTO power_data.prices VALUES
              ('{power_attempt}','{power_source}','2031-05-10T00:00:00Z','2031-05-10T01:00:00Z',10,1,'{catalog}');
            """
            + rejection(
                "PERFORM power_data.ensure_price_partitions(DATE '2031-05-01', DATE '2031-05-01')",
                "price_partition_default_occupied",
                "23514",
            )
            + f"""
            INSERT INTO market_data.interval_series_values VALUES
              ('{catalog}','{series_id}',1,'2031-05-10T00:00:00Z','2031-05-10T01:00:00Z',0.5);
            """
            + rejection(
                "PERFORM market_data.ensure_interval_series_partitions(DATE '2031-05-01', DATE '2031-05-01')",
                "interval_series_partition_default_occupied",
                "23514",
            )
            + "ROLLBACK;"
        )
        record(
            "ensure_price_partitions and ensure_interval_series_partitions refuse default-occupied months cleanly (H3)",
            True,
        )

        record(
            "power_data.prices and interval_series_values are RANGE-partitioned with BRIN(pages_per_range=32)",
            query(
                """SELECT
                  (SELECT relkind FROM pg_class WHERE oid='power_data.prices'::regclass) = 'p'
                  AND (SELECT relkind FROM pg_class WHERE oid='market_data.interval_series_values'::regclass) = 'p'
                  AND (SELECT pg_get_indexdef('power_data.prices_starts_at_brin'::regclass)) LIKE '%USING brin (starts_at) WITH (pages_per_range=''32'')%'
                  AND (SELECT pg_get_indexdef('market_data.interval_series_values_starts_at_brin'::regclass)) LIKE '%USING brin (starts_at) WITH (pages_per_range=''32'')%'
                  AND to_regclass('power_data.prices_source_interval') IS NOT NULL
                  AND to_regclass('market_data.interval_series_value_history') IS NOT NULL
                  AND to_regclass('power_data.prices_p_2025_11') IS NOT NULL
                  AND to_regclass('market_data.interval_series_values_p_2025_11') IS NOT NULL;"""
            )
            == "t",
        )
        record(
            "incoming FK from settlement_data.meter_finality_heads survives partitioning swap",
            query(
                """SELECT count(*) FROM pg_constraint
                   WHERE conrelid='settlement_data.meter_finality_heads'::regclass
                     AND confrelid='market_data.interval_series_values'::regclass
                     AND conname='meter_finality_heads_catalog_id_series_id_reading_revision_fkey';"""
            )
            == "1",
        )
        record(
            "all market_data and power_data tables and partitions enforce forced RLS",
            query(
                """SELECT count(*) FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
                   WHERE n.nspname IN ('market_data', 'power_data')
                     AND c.relkind IN ('r', 'p')
                     AND (NOT c.relrowsecurity OR NOT c.relforcerowsecurity);"""
            )
            == "0",
        )

        prices_plan = json.loads(
            query(
                f"EXPLAIN (FORMAT JSON) SELECT * FROM power_data.prices "
                f"WHERE source_id='{power_source}' AND starts_at >= '2025-11-01T00:00:00Z' "
                f"AND starts_at < '2025-12-01T00:00:00Z';"
            )
        )[0]["Plan"]
        pruned_p, rels_p = plan_uses_only_relation(prices_plan, "prices_p_2025_11")
        record("power_data.prices prunes to exact monthly partition", pruned_p, rels_p)

        isv_plan = json.loads(
            query(
                f"EXPLAIN (FORMAT JSON) SELECT * FROM market_data.interval_series_values "
                f"WHERE catalog_id='{catalog}' AND series_id='{series_id}' "
                f"AND starts_at >= '2026-02-01T00:00:00Z' AND starts_at < '2026-03-01T00:00:00Z';"
            )
        )[0]["Plan"]
        pruned_i, rels_i = plan_uses_only_relation(
            isv_plan, "interval_series_values_p_2026_02"
        )
        record(
            "market_data.interval_series_values prunes to exact monthly partition",
            pruned_i,
            rels_i,
        )

        query(
            "BEGIN; "
            + rejection(
                f"UPDATE power_data.prices SET price = 0 WHERE batch_id = '{power_attempt}'",
                state="55000",
            )
            + rejection(
                f"UPDATE market_data.interval_series_values SET value = 0 WHERE series_id = '{series_id}'",
                state="55000",
            )
            + "ROLLBACK;"
        )
        isv_read = json.loads(
            query(
                runtime_tx(
                    "viewer",
                    f"SELECT market_data.read_interval_series('{series_id}',"
                    "'2025-11-01T00:00:00Z','2026-03-01T00:00:00Z',clock_timestamp());",
                )
            )
        )
        record(
            "upgraded interval_series_values preserves immutability, RLS, and reader output",
            len(isv_read["rows"]) == 3
            and [r["value"] for r in isv_read["rows"]] == ["0.45", "0.55", "0.65"],
            isv_read,
        )
        record(
            "interval_series_values RLS denies unbound runtime and direct child partition reads",
            query(
                "SET SESSION AUTHORIZATION preview_runtime; SELECT count(*) FROM market_data.interval_series_values;"
            )
            == "0"
            and run_sql(
                "SET SESSION AUTHORIZATION preview_runtime; SELECT count(*) FROM market_data.interval_series_values_p_2025_11;",
                checked=False,
            ).returncode
            != 0,
        )

        # ------------------------------------------------------------------
        # 3. curve_grids & curve_grid_slabs: C1, C2, H1, H2, H4, H5, M4, L4, LZ4
        # ------------------------------------------------------------------
        quote_code = query(
            f"SELECT code FROM ref_data.quote_specifications "
            f"WHERE catalog_id='{ref_catalog}' AND revision_id='{ref_revision}' AND kind='outright' ORDER BY code LIMIT 1;"
        )
        source_code = query(
            f"SELECT code FROM ref_data.sources "
            f"WHERE catalog_id='{ref_catalog}' AND revision_id='{ref_revision}' ORDER BY code LIMIT 1;"
        )
        grid_id = str(uuid4())
        topology = b"ftr_topology_v1:synthetic_p48b_3x2"
        grid_hash = hashlib.sha256(topology).digest()

        # Verify PUBLIC has zero privileges on all 4 new tables and 5 new functions.
        record(
            "PUBLIC has zero privileges on all curve-grid tables and functions",
            query(
                """SELECT NOT has_table_privilege('public','market_data.curve_grids','SELECT')
                   AND NOT has_table_privilege('public','market_data.curve_grid_slabs','SELECT')
                   AND NOT has_table_privilege('public','market_data.curve_grid_slab_publications','SELECT')
                   AND NOT has_table_privilege('public','market_data.curve_grid_slab_knowledge_receipts','SELECT')
                   AND NOT has_function_privilege('public','market_data.define_curve_grid(uuid,uuid,uuid,text,text,integer,integer,text,bytea,bytea)','EXECUTE')
                   AND NOT has_function_privilege('public','market_data.publish_curve_grid_slab(uuid,date,uuid,uuid,text,text,text,text,text,timestamptz,timestamptz,uuid,text,bytea,bytea)','EXECUTE')
                   AND NOT has_function_privilege('public','market_data.read_curve_grid_slab(uuid,uuid,date,text,timestamptz)','EXECUTE')
                   AND NOT has_function_privilege('public','market_data.read_curve_grid_slab_headers(uuid,uuid,date,date,text,timestamptz)','EXECUTE')
                   AND NOT has_function_privilege('public','market_data.ensure_curve_grid_slab_partitions(date,date)','EXECUTE');"""
            )
            == "t",
        )

        # Viewer denied 42501 on define_curve_grid.
        query(
            runtime_tx(
                "viewer",
                rejection(
                    f"PERFORM * FROM market_data.define_curve_grid('{catalog}','{revision}','{grid_id}',"
                    f"'p48b_grid','{quote_code}',3,2,'ftr_topology_v1',{bytea_literal(grid_hash)},{bytea_literal(topology)})",
                    "curve_grid_denied",
                    "42501",
                ),
                commit=False,
            )
        )

        # M4: missing reference_access refuses with 42501 BEFORE leaking whether a revision is draft!
        draft_hidden_rev = str(uuid4())
        query(
            f"INSERT INTO market_data.revisions VALUES ('{catalog}','{draft_hidden_rev}','{ref_catalog}','{ref_revision}','draft',0);"
        )
        tok_ref_revoke = issue("approver")
        query(
            f"""BEGIN;
            DELETE FROM security.reference_catalog_scopes
            WHERE (catalog_id,tenant_id,workspace_id)=('{ref_catalog}','{tenant}','{workspace}');
            SET LOCAL SESSION AUTHORIZATION preview_runtime;
            SELECT security.use_context('{tok_ref_revoke}');
            """
            + rejection(
                f"PERFORM * FROM market_data.define_curve_grid('{catalog}','{draft_hidden_rev}','{uuid4()}',"
                f"'p48b_leak','{quote_code}',3,2,'ftr_topology_v1',{bytea_literal(grid_hash)},{bytea_literal(topology)})",
                "curve_grid_denied",
                "42501",
            )
            + "ROLLBACK;"
        )
        record(
            "define_curve_grid checks reference_access before revealing revision state (M4)",
            True,
        )

        # C1: REPEATABLE READ refused on define_curve_grid, publish_curve_grid_slab, certify_curve_grid_slabs!
        slab_rr_payload, slab_rr_sha = encode_slab_i64e6_v1(
            3, 2, grid_hash, [10_000_000] * 6
        )
        query(
            "BEGIN ISOLATION LEVEL REPEATABLE READ; SET LOCAL SESSION AUTHORIZATION preview_runtime; "
            + rejection(
                f"PERFORM * FROM market_data.define_curve_grid('{catalog}','{revision}','{grid_id}',"
                f"'p48b_grid','{quote_code}',3,2,'ftr_topology_v1',{bytea_literal(grid_hash)},{bytea_literal(topology)})",
                "curve_grid_isolation",
                "25000",
            )
            + rejection(
                f"PERFORM * FROM market_data.publish_curve_grid_slab('{catalog}','2026-06-15','{uuid4()}','{grid_id}',"
                f"'{source_code}','rr_evt','v1','daily_settlement','final',"
                f"'2026-06-15T20:00:00Z','2026-06-15T20:01:00Z',NULL,'ftr_slab_i64e6_v1',"
                f"{bytea_literal(slab_rr_sha)},{bytea_literal(slab_rr_payload)})",
                "curve_grid_isolation",
                "25000",
            )
            + "ROLLBACK;"
        )
        # Also test certify_curve_grid_slabs under REPEATABLE READ directly via owner/security_owner.
        query(
            "BEGIN ISOLATION LEVEL REPEATABLE READ; SET LOCAL ROLE openetrm_security_owner; "
            + rejection(
                f"PERFORM market_data.certify_curve_grid_slabs('{catalog}')",
                "curve_grid_isolation",
                "25000",
            )
            + "ROLLBACK;"
        )
        record(
            "REPEATABLE READ rejected with 25000 curve_grid_isolation on define, publish, and certify (C1)",
            True,
        )

        # Approver defines grid; D238 replay returns created=false; conflict raises 23505.
        def1 = query(
            runtime_tx(
                "approver",
                f"SELECT grid_id::text || '|' || created::text FROM market_data.define_curve_grid("
                f"'{catalog}','{revision}','{grid_id}','p48b_grid','{quote_code}',3,2,"
                f"'ftr_topology_v1',{bytea_literal(grid_hash)},{bytea_literal(topology)});",
            )
        )
        def_replay = query(
            runtime_tx(
                "approver",
                f"SELECT grid_id::text || '|' || created::text FROM market_data.define_curve_grid("
                f"'{catalog}','{revision}','{grid_id}','p48b_grid','{quote_code}',3,2,"
                f"'ftr_topology_v1',{bytea_literal(grid_hash)},{bytea_literal(topology)});",
            )
        )
        other_topo = b"ftr_topology_v1:conflicting"
        query(
            runtime_tx(
                "approver",
                rejection(
                    f"PERFORM * FROM market_data.define_curve_grid('{catalog}','{revision}','{grid_id}',"
                    f"'p48b_grid','{quote_code}',3,2,'ftr_topology_v1',"
                    f"{bytea_literal(hashlib.sha256(other_topo).digest())},{bytea_literal(other_topo)})",
                    "curve_grid_conflict",
                    "23505",
                ),
                commit=False,
            )
        )
        record(
            "define_curve_grid enforces PublishMarketData, D238 replay no-op, and conflict refusal",
            def1 == f"{grid_id}|true" and def_replay == f"{grid_id}|false",
            (def1, def_replay),
        )

        # H5: Full SQL binary header validation — transposed 2x3 slab, non-zero flags,
        # bad scale_exp, non-zero reserved, and non-zero trailing mask bits all refused!
        slab1_id = str(uuid4())
        slab1_payload, slab1_sha = encode_slab_i64e6_v1(
            3, 2, grid_hash, [40_000_000, 41_500_000, None, -5_250_000, 0, 12_000_001]
        )
        transposed_payload, _ = encode_slab_i64e6_v1(
            2, 3, grid_hash, [40_000_000, 41_500_000, None, -5_250_000, 0, 12_000_001]
        )
        bad_flags = bytearray(slab1_payload)
        struct.pack_into("<I", bad_flags, 8, 1)
        bad_scale = bytearray(slab1_payload)
        struct.pack_into("<i", bad_scale, 20, -4)
        bad_reserved = bytearray(slab1_payload)
        bad_reserved[63] = 1
        bad_mask_tail = bytearray(slab1_payload)
        bad_mask_tail[64] |= 0x80  # 6 points -> bits 6..7 must be 0
        bad_magic = b"BADMAGIC" + slab1_payload[8:]
        for bad_bytes in (
            transposed_payload,
            bytes(bad_flags),
            bytes(bad_scale),
            bytes(bad_reserved),
            bytes(bad_mask_tail),
            bad_magic,
        ):
            bad_sha = hashlib.sha256(bad_bytes).digest()
            query(
                runtime_tx(
                    "approver",
                    rejection(
                        f"PERFORM * FROM market_data.publish_curve_grid_slab('{catalog}','2026-06-15','{uuid4()}','{grid_id}',"
                        f"'{source_code}','eod_bad','v1','daily_settlement','final',"
                        f"'2026-06-15T20:00:00Z','2026-06-15T20:02:00Z',NULL,'ftr_slab_i64e6_v1',"
                        f"{bytea_literal(bad_sha)},{bytea_literal(bad_bytes)})",
                        "curve_grid_slab_payload",
                        "23514",
                    ),
                    commit=False,
                )
            )
        record(
            "SQL publish_curve_grid_slab rejects transposed 2x3, flags, scale, reserved, trailing mask & magic (H5)",
            True,
        )

        # M4: pre-lock validation of future received_at and unknown source_code.
        query(
            runtime_tx(
                "approver",
                rejection(
                    f"PERFORM * FROM market_data.publish_curve_grid_slab('{catalog}','2026-06-15','{uuid4()}','{grid_id}',"
                    f"'{source_code}','future_rcpt','v1','daily_settlement','final',"
                    f"'2026-06-15T20:00:00Z',clock_timestamp()+interval '1 hour',NULL,'ftr_slab_i64e6_v1',"
                    f"{bytea_literal(slab1_sha)},{bytea_literal(slab1_payload)})",
                    "curve_grid_slab_input",
                    "23514",
                )
                + rejection(
                    f"PERFORM * FROM market_data.publish_curve_grid_slab('{catalog}','2026-06-15','{uuid4()}','{grid_id}',"
                    f"'absent_source_code','bad_src','v1','daily_settlement','final',"
                    f"'2026-06-15T20:00:00Z','2026-06-15T20:01:00Z',NULL,'ftr_slab_i64e6_v1',"
                    f"{bytea_literal(slab1_sha)},{bytea_literal(slab1_payload)})",
                    "curve_grid_slab_input",
                    "23503",
                ),
                commit=False,
            )
        )
        record(
            "publish_curve_grid_slab validates future received_at and source_code pre-lock (M4)",
            True,
        )

        # Publish slab v1 + D238 replay + conflict + reused slab_id conflict + L4 preliminary-after-final refusal!
        pub1 = query(
            runtime_tx(
                "approver",
                f"SELECT slab_id::text || '|' || publication_order::text || '|' || replayed::text "
                f"FROM market_data.publish_curve_grid_slab('{catalog}','2026-06-15','{slab1_id}','{grid_id}',"
                f"'{source_code}','eod_20260615','v1','daily_settlement','final',"
                f"'2026-06-15T20:00:00Z','2026-06-15T20:01:00Z',NULL,'ftr_slab_i64e6_v1',"
                f"{bytea_literal(slab1_sha)},{bytea_literal(slab1_payload)});",
            )
        )
        pub1_replay = query(
            runtime_tx(
                "approver",
                f"SELECT slab_id::text || '|' || publication_order::text || '|' || replayed::text "
                f"FROM market_data.publish_curve_grid_slab('{catalog}','2026-06-15','{uuid4()}','{grid_id}',"
                f"'{source_code}','eod_20260615','v1','daily_settlement','final',"
                f"'2026-06-15T20:00:00Z','2026-06-15T20:02:00Z',NULL,'ftr_slab_i64e6_v1',"
                f"{bytea_literal(slab1_sha)},{bytea_literal(slab1_payload)});",
            )
        )
        slab_conflict_payload, slab_conflict_sha = encode_slab_i64e6_v1(
            3, 2, grid_hash, [99_000_000, 41_500_000, None, -5_250_000, 0, 12_000_001]
        )
        query(
            runtime_tx(
                "approver",
                # Conflicting payload on same business key
                rejection(
                    f"PERFORM * FROM market_data.publish_curve_grid_slab('{catalog}','2026-06-15','{uuid4()}','{grid_id}',"
                    f"'{source_code}','eod_20260615','v1','daily_settlement','final',"
                    f"'2026-06-15T20:00:00Z','2026-06-15T20:02:00Z',NULL,'ftr_slab_i64e6_v1',"
                    f"{bytea_literal(slab_conflict_sha)},{bytea_literal(slab_conflict_payload)})",
                    "curve_grid_slab_conflict",
                    "23505",
                )
                # M4: Reused slab_id on different business key mapped cleanly to curve_grid_slab_conflict
                + rejection(
                    f"PERFORM * FROM market_data.publish_curve_grid_slab('{catalog}','2026-06-15','{slab1_id}','{grid_id}',"
                    f"'{source_code}','eod_other_evt','v1','daily_settlement','final',"
                    f"'2026-06-15T20:00:00Z','2026-06-15T20:02:00Z',NULL,'ftr_slab_i64e6_v1',"
                    f"{bytea_literal(slab1_sha)},{bytea_literal(slab1_payload)})",
                    "curve_grid_slab_conflict",
                    "23505",
                )
                # L4: Preliminary slab cannot supersede already-published final slab!
                + rejection(
                    f"PERFORM * FROM market_data.publish_curve_grid_slab('{catalog}','2026-06-15','{uuid4()}','{grid_id}',"
                    f"'{source_code}','eod_20260615','v2_prelim','daily_settlement','preliminary',"
                    f"'2026-06-15T20:00:00Z','2026-06-15T20:02:00Z','{slab1_id}','ftr_slab_i64e6_v1',"
                    f"{bytea_literal(slab1_sha)},{bytea_literal(slab1_payload)})",
                    "curve_grid_slab_state",
                    "23514",
                ),
                commit=False,
            )
        )
        record(
            "publish_curve_grid_slab enforces D238 replay, slab_id conflict mapping (M4), and preliminary-after-final refusal (L4)",
            pub1 == f"{slab1_id}|1|false"
            and pub1_replay == f"{slab1_id}|1|true"
            and query(
                f"SELECT count(*) FROM market_data.curve_grid_slab_publications WHERE catalog_id='{catalog}';"
            )
            == "1",
            (pub1, pub1_replay),
        )

        # H4: read_curve_grid_slab_headers immediately certifies & returns freshly committed slab1
        # WITHOUT calling read_curve_grid_slab first!
        time.sleep(0.05)
        cutoff_v1 = query(
            "SELECT to_char(clock_timestamp() AT TIME ZONE 'UTC','YYYY-MM-DD\"T\"HH24:MI:SS.US\"Z\"');"
        )
        immediate_hdr = query(
            runtime_tx(
                "viewer",
                f"SELECT slab_id::text || '|' || publication_order::text "
                f"FROM market_data.read_curve_grid_slab_headers('{catalog}','{grid_id}',"
                f"'2026-06-01','2026-06-30','daily_settlement','{cutoff_v1}');",
            )
        )
        # Also verify > 3660-day range is refused with 22023.
        query(
            runtime_tx(
                "viewer",
                rejection(
                    f"PERFORM * FROM market_data.read_curve_grid_slab_headers('{catalog}','{grid_id}',"
                    f"'2015-01-01','2027-01-01','daily_settlement','{cutoff_v1}')",
                    "curve_grid_read_input",
                    "22023",
                ),
                commit=False,
            )
        )
        record(
            "read_curve_grid_slab_headers certifies freshly committed slab immediately and enforces bounded span (H4)",
            immediate_hdr == f"{slab1_id}|1",
            immediate_hdr,
        )

        # H1: Same-transaction publish + read does NOT crash (skips uncommitted current_xid cleanly).
        same_tx_lines = query(
            runtime_tx(
                "approver",
                f"SELECT slab_id FROM market_data.publish_curve_grid_slab('{catalog}','2026-06-16','{uuid4()}','{grid_id}',"
                f"'{source_code}','same_tx','v1','daily_settlement','final',"
                f"'2026-06-16T20:00:00Z','2026-06-16T20:01:00Z',NULL,'ftr_slab_i64e6_v1',"
                f"{bytea_literal(slab1_sha)},{bytea_literal(slab1_payload)}); "
                f"SELECT slab_id::text FROM market_data.read_curve_grid_slab('{catalog}','{grid_id}','2026-06-15','daily_settlement',clock_timestamp());",
                commit=False,
            )
        ).splitlines()
        record(
            "same-transaction publish + read skips uncommitted current_xid without crashing (H1)",
            bool(same_tx_lines) and same_tx_lines[-1] == slab1_id,
            same_tx_lines,
        )

        time.sleep(0.05)
        slab2_id = str(uuid4())
        slab2_payload, slab2_sha = encode_slab_i64e6_v1(
            3, 2, grid_hash, [44_250_000, 41_500_000, None, -5_250_000, 0, 12_000_001]
        )
        pub2 = query(
            runtime_tx(
                "approver",
                f"SELECT slab_id::text || '|' || publication_order::text || '|' || replayed::text "
                f"FROM market_data.publish_curve_grid_slab('{catalog}','2026-06-15','{slab2_id}','{grid_id}',"
                f"'{source_code}','eod_20260615','v2','daily_settlement','final',"
                f"'2026-06-15T20:00:00Z','2026-06-15T20:05:00Z','{slab1_id}','ftr_slab_i64e6_v1',"
                f"{bytea_literal(slab2_sha)},{bytea_literal(slab2_payload)});",
            )
        )
        time.sleep(0.05)
        cutoff_v2 = query(
            "SELECT to_char(clock_timestamp() AT TIME ZONE 'UTC','YYYY-MM-DD\"T\"HH24:MI:SS.US\"Z\"');"
        )

        # C1: Concurrent cross-date publications into two different partitions (2026-06-20 and 2026-07-20)
        # serialize cleanly through 730849102 and get distinct monotonic publication_orders in curve_grid_slab_publications!
        concurrent_orders: list[int] = []
        concurrent_errors: list[Exception] = []
        conc_lock = threading.Lock()
        conc_tokens = [issue("approver"), issue("approver")]
        conc_dates = [("2026-06-20", "conc_jun"), ("2026-07-20", "conc_jul")]

        def publish_concurrent(idx: int) -> None:
            bdate_c, evt_c = conc_dates[idx]
            tok_c = conc_tokens[idx]
            try:
                out = subprocess.run(
                    psql,
                    input=(
                        f"BEGIN; SET LOCAL SESSION AUTHORIZATION preview_runtime; "
                        f"SELECT security.use_context('{tok_c}'); "
                        f"SELECT publication_order FROM market_data.publish_curve_grid_slab("
                        f"'{catalog}','{bdate_c}','{uuid4()}','{grid_id}','{source_code}','{evt_c}','v1',"
                        f"'daily_settlement','final','{bdate_c}T20:00:00Z','{bdate_c}T20:01:00Z',NULL,"
                        f"'ftr_slab_i64e6_v1',{bytea_literal(slab1_sha)},{bytea_literal(slab1_payload)}); COMMIT;"
                    ),
                    text=True,
                    capture_output=True,
                    env=env,
                    timeout=30,
                    cwd=SOURCE,
                    check=True,
                ).stdout.strip()
                with conc_lock:
                    concurrent_orders.append(int(out.splitlines()[-1]))
            except (subprocess.CalledProcessError, ValueError, OSError) as exc:
                with conc_lock:
                    concurrent_errors.append(exc)

        threads = [
            threading.Thread(target=publish_concurrent, args=(0,)),
            threading.Thread(target=publish_concurrent, args=(1,)),
        ]
        for t in threads:
            t.start()
        for t in threads:
            t.join()
        # Structural duplicate publication_order across two different partitions is impossible via journal PK!
        dup_slab_id = str(uuid4())
        query(
            f"""BEGIN; SET LOCAL ROLE openetrm_security_owner;
            INSERT INTO market_data.curve_grid_slabs
            SELECT catalog_id, DATE '2026-07-25', '{dup_slab_id}', definition_revision_id, grid_id,
                   reference_catalog_id, reference_revision_id, source_code, 'dup_ord', 'v1',
                   role, publication_state, observed_at, received_at, NULL,
                   1, publication_xid, payload_format, payload_sha256, payload, actor_id, tenant_id, workspace_id
            FROM market_data.curve_grid_slabs WHERE slab_id = '{slab1_id}';
            """
            + rejection(
                f"INSERT INTO market_data.curve_grid_slab_publications "
                f"VALUES ('{catalog}', 1, DATE '2026-07-25', '{dup_slab_id}', pg_current_xact_id())",
                state="23505",
            )
            + "ROLLBACK;"
        )
        record(
            "concurrent cross-date publications assign distinct catalog-global publication_orders and journal blocks duplicates (C1)",
            not concurrent_errors and sorted(concurrent_orders) == [3, 4],
            (concurrent_orders, concurrent_errors),
        )

        # D375 cutoff isolation + H1 receipts/publications hidden in historical context + hidden revision refusal!
        read_at_v1 = query(
            runtime_tx(
                "viewer",
                f"SELECT slab_id::text || '|' || encode(payload_sha256,'hex') "
                f"FROM market_data.read_curve_grid_slab('{catalog}','{grid_id}','2026-06-15','daily_settlement','{cutoff_v1}');",
            )
        )
        read_at_v2 = query(
            runtime_tx(
                "viewer",
                f"SELECT slab_id::text || '|' || encode(payload_sha256,'hex') "
                f"FROM market_data.read_curve_grid_slab('{catalog}','{grid_id}','2026-06-15','daily_settlement','{cutoff_v2}');",
            )
        )
        record(
            "D375 bi-temporal cutoff isolates earlier slab v1 from later correction slab v2",
            pub2 == f"{slab2_id}|2|false"
            and read_at_v1 == f"{slab1_id}|{slab1_sha.hex()}"
            and read_at_v2 == f"{slab2_id}|{slab2_sha.hex()}",
            (pub2, read_at_v1, read_at_v2),
        )

        hist_ctx = query(
            runtime_tx(
                "viewer",
                f"SELECT security.resolve_operation_context('{catalog}','2026-06-15','{cutoff_v1}');",
            )
        )
        hist_visibility = query(
            runtime_tx(
                "viewer",
                f"SELECT security.use_market_context('{catalog}','{hist_ctx}'); "
                "SELECT (SELECT string_agg(slab_id::text,',' ORDER BY publication_order) FROM market_data.curve_grid_slabs) || '|' || "
                "(SELECT string_agg(slab_id::text,',' ORDER BY publication_order) FROM market_data.curve_grid_slab_publications) || '|' || "
                "(SELECT string_agg(publication_order::text,',' ORDER BY publication_order) FROM market_data.curve_grid_slab_knowledge_receipts);",
                commit=False,
            )
        )
        # Historical context at 2019-01-01 where revision is NOT visible in visible_market_revisions() -> 0 rows!
        outside_ctx = query(
            runtime_tx(
                "viewer",
                f"SELECT security.resolve_operation_context('{catalog}','2019-01-01','{cutoff_v2}');",
            )
        )
        hidden_rev_counts = query(
            runtime_tx(
                "viewer",
                f"SELECT security.use_market_context('{catalog}','{outside_ctx}'); "
                f"SELECT (SELECT count(*) FROM market_data.read_curve_grid_slab('{catalog}','{grid_id}','2019-01-01','daily_settlement','{cutoff_v2}')) || '|' || "
                f"(SELECT count(*) FROM market_data.read_curve_grid_slab_headers('{catalog}','{grid_id}','2019-01-01','2019-01-01','daily_settlement','{cutoff_v2}'));",
                commit=False,
            )
        )
        # Also test a grid bound to a revision that was NOT visible at an earlier effective date (2026-06-15 slab
        # read under a historical context whose effective_on=2019-01-01 hides definition_revision_id).
        # Even better: create a second sealed revision effective only from 2027-01-01, attach a grid & 2026-06-15 slab to it,
        # and verify reading it under hist_ctx (effective_on=2026-06-15, known_at=cutoff_v2) returns 0 rows!
        future_rev = str(uuid4())
        future_grid = str(uuid4())
        future_topo = b"ftr_topology_v1:future_rev_3x2"
        future_hash = hashlib.sha256(future_topo).digest()
        future_payload, future_sha = encode_slab_i64e6_v1(
            3, 2, future_hash, [11_000_000] * 6
        )
        query(
            f"""BEGIN;
            INSERT INTO market_data.revisions VALUES ('{catalog}','{future_rev}','{ref_catalog}','{ref_revision}','draft',0);
            INSERT INTO market_data.revision_periods VALUES ('{catalog}','{future_rev}','2027-01-01','2028-01-01');
            UPDATE market_data.revisions SET state='sealed' WHERE (catalog_id,id)=('{catalog}','{future_rev}');
            COMMIT;"""
        )
        query(
            runtime_tx(
                "approver",
                f"SELECT grid_id FROM market_data.define_curve_grid('{catalog}','{future_rev}','{future_grid}',"
                f"'p48b_future_grid','{quote_code}',3,2,'ftr_topology_v1',{bytea_literal(future_hash)},{bytea_literal(future_topo)}); "
                f"SELECT slab_id FROM market_data.publish_curve_grid_slab('{catalog}','2026-06-15','{uuid4()}','{future_grid}',"
                f"'{source_code}','future_rev_evt','v1','daily_settlement','final',"
                f"'2026-06-15T20:00:00Z','2026-06-15T20:01:00Z',NULL,'ftr_slab_i64e6_v1',"
                f"{bytea_literal(future_sha)},{bytea_literal(future_payload)});",
            )
        )
        time.sleep(0.05)
        cutoff_v3 = query(
            "SELECT to_char(clock_timestamp() AT TIME ZONE 'UTC','YYYY-MM-DD\"T\"HH24:MI:SS.US\"Z\"');"
        )
        ctx_2026 = query(
            runtime_tx(
                "viewer",
                f"SELECT security.resolve_operation_context('{catalog}','2026-06-15','{cutoff_v3}');",
            )
        )
        hidden_future_rev = query(
            runtime_tx(
                "viewer",
                f"SELECT security.use_market_context('{catalog}','{ctx_2026}'); "
                f"SELECT (SELECT count(*) FROM market_data.read_curve_grid_slab('{catalog}','{future_grid}','2026-06-15','daily_settlement','{cutoff_v3}')) || '|' || "
                f"(SELECT count(*) FROM market_data.read_curve_grid_slab_headers('{catalog}','{future_grid}','2026-06-01','2026-06-15','daily_settlement','{cutoff_v3}'));",
                commit=False,
            )
        )
        # Cutoff escalation refused under bound historical context.
        query(
            runtime_tx(
                "viewer",
                f"SELECT security.use_market_context('{catalog}','{hist_ctx}'); "
                + rejection(
                    f"PERFORM * FROM market_data.read_curve_grid_slab('{catalog}','{grid_id}','2026-06-15','daily_settlement','{cutoff_v2}')",
                    "curve_grid_denied",
                    "42501",
                )
                + rejection(
                    f"PERFORM * FROM market_data.read_curve_grid_slab_headers('{catalog}','{grid_id}','2026-06-01','2026-06-15','daily_settlement','{cutoff_v2}')",
                    "curve_grid_denied",
                    "42501",
                ),
                commit=False,
            )
        )
        record(
            "bound historical context hides future receipts/publications, hides non-visible revisions, and refuses escalation (H1)",
            hist_visibility == f"{slab1_id}|{slab1_id}|1"
            and hidden_rev_counts == "0|0"
            and hidden_future_rev == "0|0",
            (hist_visibility, hidden_rev_counts, hidden_future_rev),
        )

        # H4: Verify openetrm_runtime EXPLAIN partition pruning as viewer (not just superuser)!
        runtime_plan = json.loads(
            query(
                runtime_tx(
                    "viewer",
                    f"EXPLAIN (FORMAT JSON) SELECT slab_id FROM market_data.curve_grid_slabs "
                    f"WHERE catalog_id='{catalog}' AND grid_id='{grid_id}' AND business_date = DATE '2026-06-15';",
                    commit=False,
                )
            )
        )[0]["Plan"]
        pruned_rt, rels_rt = plan_uses_only_relation(
            runtime_plan, "curve_grid_slabs_p_2026_06"
        )
        record(
            "curve_grid_slabs prunes to exact monthly partition under openetrm_runtime RLS (H4)",
            pruned_rt,
            rels_rt,
        )

        # C2: openetrm_risk_worker service-revocation and unleased attempt refusal!
        worker_principal = str(uuid4())
        worker_login = "p48b_risk_worker"
        query(
            f"""BEGIN;
            CREATE ROLE {worker_login} LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOBYPASSRLS INHERIT IN ROLE openetrm_risk_worker;
            INSERT INTO security.principals VALUES ('{worker_principal}','service',true);
            INSERT INTO security.identity_bindings VALUES ('https://preview.invalid','{worker_login}','{worker_principal}','service_credential');
            INSERT INTO security.workspace_memberships VALUES ('{tenant}','{workspace}','{worker_principal}','{worker_login}','P48B Risk Worker',true,1);
            INSERT INTO risk.workers(login,principal_id,tenant_id,workspace_id,catalog_id,enabled)
            VALUES ('{worker_login}','{worker_principal}','{tenant}','{workspace}','{catalog}',true);
            COMMIT;"""
        )
        # Without a bound worker attempt lease (and without service grants), worker sees 0 rows on all 4 tables
        # and is refused 42501 risk_job_denied on read_curve_grid_slab & read_curve_grid_slab_headers!
        worker_direct = query(
            "SELECT (SELECT count(*) FROM market_data.curve_grids) || '|' || "
            "(SELECT count(*) FROM market_data.curve_grid_slabs) || '|' || "
            "(SELECT count(*) FROM market_data.curve_grid_slab_publications) || '|' || "
            "(SELECT count(*) FROM market_data.curve_grid_slab_knowledge_receipts);",
            user=worker_login,
        )
        worker_slab_res = run_sql(
            f"SELECT * FROM market_data.read_curve_grid_slab('{catalog}','{grid_id}','2026-06-15','daily_settlement','{cutoff_v2}');",
            checked=False,
            user=worker_login,
        )
        worker_hdr_res = run_sql(
            f"SELECT * FROM market_data.read_curve_grid_slab_headers('{catalog}','{grid_id}','2026-06-01','2026-06-30','daily_settlement','{cutoff_v2}');",
            checked=False,
            user=worker_login,
        )
        # Even with a valid request_context bound (without a live worker attempt lease OR with worker disabled),
        # risk_worker_service denies direct SELECT and require_worker_attempt denies both readers!
        worker_role_id = str(uuid4())
        query(
            f"""BEGIN;
            INSERT INTO security.roles(id,code,name) VALUES ('{worker_role_id}','p48b_worker_role','P48B Worker Role');
            INSERT INTO security.role_permissions VALUES
              ('{worker_role_id}','ReadMarketData'),('{worker_role_id}','ReadTrades'),('{worker_role_id}','RunScenario');
            INSERT INTO security.role_grants VALUES
              (gen_random_uuid(),'{worker_principal}','{worker_role_id}','{tenant}','{workspace}',
               clock_timestamp()-interval '1 day',clock_timestamp()+interval '1 day',false);
            COMMIT;"""
        )
        # Bind a worker request_context WITHOUT an attempt lease:
        # 1) When worker is enabled, direct SELECT sees the bound historical slab (confirming valid worker binding)
        #    while read_curve_grid_slab and read_curve_grid_slab_headers still refuse with 42501 risk_job_denied!
        # 2) When worker is disabled (service revoked), risk_worker_service denies direct SELECT on all 4 tables (0|0|0|0)!
        worker_bind_sql = (
            "INSERT INTO security.request_contexts "
            "(id,actor_id,tenant_id,workspace_id,delegation_id,runtime_login,expires_at,"
            "backend_pid,transaction_id,market_catalog_id,market_context_id) "
            f"VALUES (gen_random_uuid(),'{worker_principal}','{tenant}','{workspace}',NULL,'{worker_login}',"
            f"clock_timestamp()+interval '5 minutes',pg_backend_pid(),pg_current_xact_id(),'{catalog}','{hist_ctx}'); "
        )
        worker_enabled_direct = query(
            f"BEGIN; {worker_bind_sql} SET LOCAL SESSION AUTHORIZATION {worker_login}; "
            "SELECT count(*) FROM market_data.curve_grid_slabs; ROLLBACK;"
        ).splitlines()[-1]
        query(
            f"BEGIN; {worker_bind_sql} SET LOCAL SESSION AUTHORIZATION {worker_login}; "
            + rejection(
                f"PERFORM * FROM market_data.read_curve_grid_slab('{catalog}','{grid_id}','2026-06-15','daily_settlement','{cutoff_v1}')",
                "risk_job_denied",
                "42501",
            )
            + rejection(
                f"PERFORM * FROM market_data.read_curve_grid_slab_headers('{catalog}','{grid_id}','2026-06-01','2026-06-15','daily_settlement','{cutoff_v1}')",
                "risk_job_denied",
                "42501",
            )
            + "ROLLBACK;"
        )
        worker_disabled_direct = query(
            f"""BEGIN;
            UPDATE risk.workers SET enabled=false WHERE login='{worker_login}';
            {worker_bind_sql}
            SET LOCAL SESSION AUTHORIZATION {worker_login};
            SELECT (SELECT count(*) FROM market_data.curve_grids) || '|' ||
                   (SELECT count(*) FROM market_data.curve_grid_slabs) || '|' ||
                   (SELECT count(*) FROM market_data.curve_grid_slab_publications) || '|' ||
                   (SELECT count(*) FROM market_data.curve_grid_slab_knowledge_receipts);
            ROLLBACK;"""
        ).splitlines()[-1]
        worker_policy_count = query(
            """SELECT count(*) FROM pg_policies
               WHERE schemaname = 'market_data'
                 AND policyname = 'risk_worker_service'
                 AND permissive = 'RESTRICTIVE'
                 AND cmd = 'SELECT'
                 AND 'openetrm_risk_worker' = ANY(roles)
                 AND tablename IN (
                   'curve_grids',
                   'curve_grid_slabs',
                   'curve_grid_slab_publications',
                   'curve_grid_slab_knowledge_receipts'
                 );"""
        )
        record(
            "openetrm_risk_worker service-revocation and attempt-lease fence enforced on tables and readers (C2)",
            worker_policy_count == "4"
            and worker_direct == "0|0|0|0"
            and worker_slab_res.returncode != 0
            and "risk_job_denied" in worker_slab_res.stderr
            and worker_hdr_res.returncode != 0
            and "risk_job_denied" in worker_hdr_res.stderr
            and worker_enabled_direct == "0"
            and worker_disabled_direct == "0|0|0|0",
            (
                worker_policy_count,
                worker_direct,
                worker_slab_res.stderr,
                worker_hdr_res.stderr,
                worker_enabled_direct,
                worker_disabled_direct,
            ),
        )

        # H2: ensure_curve_grid_slab_partitions restricted strictly to installation operator
        # (PublishMarketData, viewer, and delegated agents are ALL refused 42501);
        # plus vol_surface_close_sweep_v1 scope triggers refuse define_curve_grid & publish_curve_grid_slab!
        op_principal = str(uuid4())
        agent_principal = str(uuid4())
        delegation_id = str(uuid4())
        query(
            f"""BEGIN;
            INSERT INTO security.principals VALUES
              ('{op_principal}','human',true),
              ('{agent_principal}','agent',true);
            INSERT INTO security.identity_bindings VALUES
              ('https://preview.invalid','p48b_operator','{op_principal}','human_interactive'),
              ('https://preview.invalid','p48b_agent','{agent_principal}','agent_credential');
            INSERT INTO security.workspace_memberships VALUES
              ('{tenant}','{workspace}','{op_principal}','p48b_operator','P48B Infra Operator',true,1),
              ('{tenant}','{workspace}','{agent_principal}','p48b_agent','P48B Agent',true,1);
            INSERT INTO security.role_grants VALUES
              (gen_random_uuid(),'{op_principal}','a0000000-0000-0000-0000-000000000002',
               '{tenant}','{workspace}',clock_timestamp()-interval '1 day',clock_timestamp()+interval '1 day',false),
              (gen_random_uuid(),'{agent_principal}','a0000000-0000-0000-0000-000000000007',
               '{tenant}','{workspace}',clock_timestamp()-interval '1 day',clock_timestamp()+interval '1 day',false);
            INSERT INTO automation.installation_operators(principal_id,capability,expires_at)
            VALUES
              ('{op_principal}','ManageInfrastructure',clock_timestamp()+interval '1 day'),
              ('{agent_principal}','ManageInfrastructure',clock_timestamp()+interval '1 day');
            INSERT INTO security.agent_delegations
              (id,agent_id,delegator_id,tenant_id,workspace_id,granted_from,granted_to,revoked)
            VALUES
              ('{delegation_id}','{agent_principal}','{op_principal}','{tenant}','{workspace}',
               clock_timestamp()-interval '1 hour',clock_timestamp()+interval '1 day',false);
            INSERT INTO security.delegation_permissions VALUES ('{delegation_id}','ReadMarketData');
            COMMIT;"""
        )
        # Tenant approver (PublishMarketData), viewer, AND delegated agent (even if listed in installation_operators!)
        # must ALL be refused 42501 curve_grid_denied!
        for prof, kind, deleg in (
            ("approver", "human_interactive", None),
            ("viewer", "human_interactive", None),
            ("p48b_agent", "agent_credential", delegation_id),
        ):
            query(
                runtime_tx(
                    prof,
                    rejection(
                        "PERFORM market_data.ensure_curve_grid_slab_partitions(DATE '2029-06-01', DATE '2029-06-01')",
                        "curve_grid_denied",
                        "42501",
                    ),
                    commit=False,
                    login_kind=kind,
                    delegation=deleg,
                )
            )
        # Unprovisioned historical month (2024-06) refused cleanly before operator creates it.
        query(
            runtime_tx(
                "approver",
                rejection(
                    f"PERFORM * FROM market_data.publish_curve_grid_slab('{catalog}','2024-06-15','{uuid4()}','{grid_id}',"
                    f"'{source_code}','unprovisioned','v1','daily_settlement','final',"
                    f"'2024-06-15T20:00:00Z','2024-06-15T20:01:00Z',NULL,'ftr_slab_i64e6_v1',"
                    f"{bytea_literal(slab1_sha)},{bytea_literal(slab1_payload)})",
                    "curve_grid_partition_missing",
                    "23514",
                ),
                commit=False,
            )
        )
        # Operator refuses >60 months span, succeeds for 2024-06!
        query(
            runtime_tx(
                "p48b_operator",
                rejection(
                    "PERFORM market_data.ensure_curve_grid_slab_partitions(DATE '2029-01-01', DATE '2035-01-01')",
                    "curve_grid_partition_bounds",
                    "22023",
                ),
                commit=False,
            )
        )
        created_parts = query(
            runtime_tx(
                "p48b_operator",
                "SELECT market_data.ensure_curve_grid_slab_partitions(DATE '2024-06-01', DATE '2024-06-01');",
            )
        )
        pub_2024 = query(
            runtime_tx(
                "approver",
                f"SELECT replayed FROM market_data.publish_curve_grid_slab('{catalog}','2024-06-15','{uuid4()}','{grid_id}',"
                f"'{source_code}','provisioned_2024','v1','daily_settlement','final',"
                f"'2024-06-15T20:00:00Z','2024-06-15T20:01:00Z',NULL,'ftr_slab_i64e6_v1',"
                f"{bytea_literal(slab1_sha)},{bytea_literal(slab1_payload)});",
            )
        )
        # H2: Verify vol_surface_close_sweep_v1 triggers exist and block define_curve_grid & publish_curve_grid_slab!
        sweep_trig_count = query(
            """SELECT count(*) FROM pg_trigger t
               JOIN pg_class c ON c.oid = t.tgrelid JOIN pg_namespace n ON n.oid = c.relnamespace
               WHERE NOT t.tgisinternal AND n.nspname = 'market_data'
                 AND t.tgfoid = 'automation.guard_vol_surface_sweep_non_fit()'::regprocedure
                 AND ((c.relname = 'curve_grids' AND t.tgname = 'vol_surface_sweep_forbid_curve_grid_writes')
                   OR (c.relname = 'curve_grid_slabs' AND t.tgname = 'vol_surface_sweep_forbid_curve_grid_slab_writes'));"""
        )
        sweep_tok = issue("approver")
        query(
            f"""BEGIN;
            CREATE OR REPLACE FUNCTION automation.vol_surface_sweep_context() RETURNS automation.vol_surface_sweep_admissions
            LANGUAGE sql VOLATILE SECURITY DEFINER SET search_path=pg_catalog AS $$
              SELECT ROW('{sweep_tok}'::uuid, 1::bigint, clock_timestamp()+interval '1 hour', clock_timestamp())::automation.vol_surface_sweep_admissions;
            $$;
            SET LOCAL SESSION AUTHORIZATION preview_runtime;
            SELECT security.use_context('{sweep_tok}');
            """
            + rejection(
                f"PERFORM * FROM market_data.define_curve_grid('{catalog}','{revision}','{uuid4()}',"
                f"'sweep_blocked','{quote_code}',3,2,'ftr_topology_v1',{bytea_literal(grid_hash)},{bytea_literal(topology)})",
                "vol_surface_sweep_scope",
                "42501",
            )
            + rejection(
                f"PERFORM * FROM market_data.publish_curve_grid_slab('{catalog}','2026-06-15','{uuid4()}','{grid_id}',"
                f"'{source_code}','sweep_blocked','v1','daily_settlement','final',"
                f"'2026-06-15T20:00:00Z','2026-06-15T20:01:00Z',NULL,'ftr_slab_i64e6_v1',"
                f"{bytea_literal(slab1_sha)},{bytea_literal(slab1_payload)})",
                "vol_surface_sweep_scope",
                "42501",
            )
            + "ROLLBACK;"
        )
        record(
            "ensure_curve_grid_slab_partitions enforces installation-operator-only DDL and vol-sweep triggers refuse writes (H2)",
            created_parts == "1" and pub_2024 == "f" and sweep_trig_count == "2",
            (created_parts, pub_2024, sweep_trig_count),
        )

        # Immutability across all 4 slab tables.
        for tbl in (
            "curve_grids",
            "curve_grid_slabs",
            "curve_grid_slab_publications",
            "curve_grid_slab_knowledge_receipts",
        ):
            query(
                "BEGIN; "
                + rejection(
                    f"UPDATE market_data.{tbl} SET catalog_id = catalog_id",
                    state="55000",
                )
                + rejection(f"DELETE FROM market_data.{tbl}", state="55000")
                + "ROLLBACK;"
            )
            query(
                runtime_tx(
                    "approver",
                    rejection(f"DELETE FROM market_data.{tbl}", state="42501"),
                    commit=False,
                )
            )
        record(
            "curve_grids, curve_grid_slabs, publications, and knowledge receipts are immutable",
            True,
        )

        # D282 RLS isolation: unbound runtime, second tenant, and expired grant!
        other_tenant = str(uuid4())
        other_ws = str(uuid4())
        other_principal = str(uuid4())
        query(
            f"""BEGIN;
            INSERT INTO security.tenants VALUES ('{other_tenant}','p48b_other');
            INSERT INTO security.workspaces VALUES ('{other_tenant}','{other_ws}','other_ws');
            INSERT INTO security.principals VALUES ('{other_principal}','human',true);
            INSERT INTO security.identity_bindings
              VALUES ('https://preview.invalid','p48b_other_viewer','{other_principal}','human_interactive');
            INSERT INTO security.workspace_memberships
              VALUES ('{other_tenant}','{other_ws}','{other_principal}','p48b_other_viewer','Other viewer',true,1);
            INSERT INTO security.role_grants
              VALUES (gen_random_uuid(),'{other_principal}','a0000000-0000-0000-0000-000000000001',
                      '{other_tenant}','{other_ws}',clock_timestamp()-interval '1 day',clock_timestamp()+interval '1 day',false);
            COMMIT;"""
        )
        other_token = query(
            "SET SESSION AUTHORIZATION preview_authenticator; "
            f"SELECT security.issue_context('https://preview.invalid','p48b_other_viewer','human_interactive',"
            f"'{other_tenant}','{other_ws}',NULL,'preview_runtime',60);"
        )
        unbound_count = query(
            "SET SESSION AUTHORIZATION preview_runtime; SELECT count(*) FROM market_data.curve_grid_slabs;"
        )
        other_count = query(
            f"BEGIN; SET LOCAL SESSION AUTHORIZATION preview_runtime; SELECT security.use_context('{other_token}'); "
            "SELECT count(*) FROM market_data.curve_grid_slabs; ROLLBACK;"
        )
        expiring_token = issue("viewer", seconds=60)
        expired_count = query(
            f"""BEGIN;
            UPDATE security.role_grants SET granted_to = clock_timestamp() + interval '0.03 seconds'
            WHERE principal_id = (
              SELECT principal_id FROM security.workspace_memberships
              WHERE (tenant_id,workspace_id,login_handle)=('{tenant}','{workspace}','viewer')
            );
            SET LOCAL SESSION AUTHORIZATION preview_runtime;
            SELECT security.use_context('{expiring_token}');
            SELECT pg_sleep(0.06);
            SELECT count(*) FROM market_data.curve_grid_slabs;
            ROLLBACK;"""
        ).splitlines()[-1]
        query(
            f"""BEGIN;
            UPDATE security.role_grants SET granted_to = clock_timestamp() + interval '0.03 seconds'
            WHERE principal_id = (
              SELECT principal_id FROM security.workspace_memberships
              WHERE (tenant_id,workspace_id,login_handle)=('{tenant}','{workspace}','viewer')
            );
            SET LOCAL SESSION AUTHORIZATION preview_runtime;
            SELECT security.use_context('{issue("viewer", seconds=60)}');
            SELECT pg_sleep(0.06);
            """
            + rejection(
                f"PERFORM * FROM market_data.read_curve_grid_slab('{catalog}','{grid_id}','2026-06-15','daily_settlement','{cutoff_v2}')",
                "curve_grid_denied",
                "42501",
            )
            + "ROLLBACK;"
        )
        record(
            "D282 set-based RLS isolates unbound, cross-tenant, and expired-authority reads",
            unbound_count == "0" and other_count == "0" and expired_count == "0",
            (unbound_count, other_count, expired_count),
        )

        # Synthetic 120,000-point (5,000 nodes x 24 months) LZ4 storage compression check!
        big_grid_id = str(uuid4())
        big_nodes, big_tenors = 5000, 24
        big_topo = b"ftr_topology_v1:synthetic_5000x24"
        big_hash = hashlib.sha256(big_topo).digest()
        big_values: list[int | None] = [
            None
            if (i % 101 == 0)
            else (
                42_000_000
                + ((i // big_tenors) % 64) * 25_000
                + (i % big_tenors) * 50_000
            )
            for i in range(big_nodes * big_tenors)
        ]
        big_payload, big_sha = encode_slab_i64e6_v1(
            big_nodes, big_tenors, big_hash, big_values
        )
        big_slab_id = str(uuid4())
        query(
            runtime_tx(
                "approver",
                f"SELECT grid_id FROM market_data.define_curve_grid('{catalog}','{revision}','{big_grid_id}',"
                f"'p48b_120k_grid','{quote_code}',{big_nodes},{big_tenors},'ftr_topology_v1',"
                f"{bytea_literal(big_hash)},{bytea_literal(big_topo)}); "
                f"SELECT slab_id FROM market_data.publish_curve_grid_slab('{catalog}','2026-08-01','{big_slab_id}','{big_grid_id}',"
                f"'{source_code}','eod_120k','v1','daily_settlement','final',"
                f"'2026-08-01T20:00:00Z','2026-08-01T20:01:00Z',NULL,'ftr_slab_i64e6_v1',"
                f"{bytea_literal(big_sha)},{bytea_literal(big_payload)});",
            )
        )
        comp_stats = query(
            f"SELECT coalesce(pg_column_compression(payload),'none') || '|' || octet_length(payload)::text || '|' || pg_column_size(payload)::text "
            f"FROM market_data.curve_grid_slabs WHERE catalog_id='{catalog}' AND business_date=DATE '2026-08-01' AND slab_id='{big_slab_id}';"
        ).split("|")
        comp_algo, raw_bytes, stored_bytes = (
            comp_stats[0],
            int(comp_stats[1]),
            int(comp_stats[2]),
        )
        ratio = raw_bytes / stored_bytes
        print(
            f"INFO p48b 120k-pt slab LZ4 storage: algo={comp_algo}, raw={raw_bytes:,} B, "
            f"stored={stored_bytes:,} B ({ratio:.2f}x compression)",
            flush=True,
        )
        record(
            "120k-pt slab stores with LZ4 compression well below raw size",
            comp_algo == "lz4"
            and raw_bytes == len(big_payload)
            and stored_bytes < raw_bytes // 2,
            comp_stats,
        )

        # ------------------------------------------------------------------
        # 4. Statement-level guard_definition, guard_observation & z_record_market_observation (M1)
        # ------------------------------------------------------------------
        draft_rev = str(uuid4())
        query(
            f"INSERT INTO market_data.revisions VALUES ('{catalog}','{draft_rev}','{ref_catalog}','{ref_revision}','draft',0);"
        )
        gen_before = int(
            query(
                f"SELECT generation FROM market_data.revisions WHERE catalog_id='{catalog}' AND id='{draft_rev}';"
            )
        )
        query(
            f"""INSERT INTO market_data.contracts
                (catalog_id,revision_id,id,reference_catalog_id,reference_revision_id,kind,delivery_from,delivery_to,expiry_at,futures_series_code)
                SELECT '{catalog}','{draft_rev}',gen_random_uuid(),'{ref_catalog}','{ref_revision}','forward',
                       DATE '2042-01-01' + n, DATE '2042-01-02' + n, TIMESTAMPTZ '2042-01-02T00:00:00Z' + make_interval(days => n), NULL
                FROM generate_series(0, 49) n;"""
        )
        gen_after_50 = int(
            query(
                f"SELECT generation FROM market_data.revisions WHERE catalog_id='{catalog}' AND id='{draft_rev}';"
            )
        )
        query(
            f"""INSERT INTO market_data.contracts
                SELECT * FROM market_data.contracts WHERE catalog_id='{catalog}' AND revision_id='{draft_rev}' AND false;"""
        )
        gen_after_0 = int(
            query(
                f"SELECT generation FROM market_data.revisions WHERE catalog_id='{catalog}' AND id='{draft_rev}';"
            )
        )
        query(
            "BEGIN; "
            + rejection(
                f"INSERT INTO market_data.contracts VALUES ('{catalog}','{revision}',gen_random_uuid(),'{ref_catalog}','{ref_revision}','forward','2042-05-01','2042-06-01','2042-06-01T00:00:00Z',NULL)",
                "Market revision is absent or frozen",
                "55000",
            )
            + rejection(
                f"UPDATE market_data.contracts SET kind='forward' WHERE catalog_id='{catalog}' AND revision_id='{draft_rev}'",
                "Market definitions are immutable; create another revision",
                "55000",
            )
            + rejection(
                f"DELETE FROM market_data.contracts WHERE catalog_id='{catalog}' AND revision_id='{draft_rev}'",
                "Market definitions are immutable; create another revision",
                "55000",
            )
            + "ROLLBACK;"
        )
        record(
            "statement-level guard_definition increments revisions.generation once per 50-row INSERT and blocks frozen/mutations",
            gen_before == 0 and gen_after_50 == 1 and gen_after_0 == 1,
            (gen_before, gen_after_50, gen_after_0),
        )

        price_series = query(
            f"SELECT id FROM market_data.series WHERE catalog_id='{catalog}' AND revision_id='{revision}' "
            "AND quote_code IS NOT NULL ORDER BY id LIMIT 1;"
        )
        param_series = query(
            f"SELECT id FROM market_data.series WHERE catalog_id='{catalog}' AND revision_id='{revision}' "
            "AND quote_code IS NULL ORDER BY id LIMIT 1;"
        )
        # M1: Bulk 25-row valid insert appends 25 contiguous knowledge_events in one statement!
        bulk_obs_res = query(
            f"""BEGIN;
            WITH before_ev AS (SELECT coalesce(max(event_order),0) AS m FROM market_data.knowledge_events WHERE catalog_id='{catalog}')
            SELECT m FROM before_ev;
            INSERT INTO market_data.observations
              (catalog_id,id,definition_revision_id,series_id,reference_catalog_id,reference_revision_id,
               source_code,source_event_id,source_revision_id,role,publication_state,observed_at,received_at,value,corrects_id)
            SELECT '{catalog}',gen_random_uuid(),'{revision}','{price_series}','{ref_catalog}','{ref_revision}',
                   '{source_code}','p48b_bulk_' || n::text,'1','trader_mark','final',
                   TIMESTAMPTZ '2020-12-18T16:00:00Z',TIMESTAMPTZ '2020-12-18T16:01:00Z',3.5 + n * 0.01,NULL
            FROM generate_series(1, 25) n;
            SELECT (SELECT count(*) FROM market_data.observations WHERE catalog_id='{catalog}' AND source_event_id LIKE 'p48b_bulk_%')
                   || '|' || (SELECT coalesce(max(event_order),0) FROM market_data.knowledge_events WHERE catalog_id='{catalog}');
            ROLLBACK;"""
        ).splitlines()
        ev_before = int(bulk_obs_res[0])
        bulk_cnt_str, ev_after_str = bulk_obs_res[-1].split("|")

        # M1: Hold advisory lock 730849102 in a separate psql session and prove an invalid observation
        # fails IMMEDIATELY in guard_observation WITHOUT waiting on 730849102!
        holder = subprocess.Popen(
            psql,
            stdin=subprocess.PIPE,
            stdout=subprocess.PIPE,
            stderr=subprocess.PIPE,
            text=True,
            env=env,
            cwd=SOURCE,
        )
        try:
            assert holder.stdin is not None and holder.stdout is not None
            holder.stdin.write(
                "BEGIN; DO $$ BEGIN PERFORM pg_advisory_xact_lock(730849102); END $$; SELECT 'LOCKED';\n"
            )
            holder.stdin.flush()
            assert holder.stdout.readline().strip() == "LOCKED"
            no_wait = run_sql(
                f"BEGIN; SET LOCAL lock_timeout='1s'; "
                f"INSERT INTO market_data.observations VALUES "
                f"('{catalog}',gen_random_uuid(),'{revision}','{price_series}','{ref_catalog}','{ref_revision}',"
                f"'{source_code}','no_lock_bad','1','trader_mark','final','2020-12-18T16:00:00Z','2020-12-18T16:01:00Z',1001,NULL); "
                "ROLLBACK;",
                checked=False,
                timeout=10,
            )
            assert (
                no_wait.returncode != 0
                and "Price observation role/domain mismatch" in no_wait.stderr
                and "lock timeout" not in no_wait.stderr.lower()
            ), no_wait.stderr
        finally:
            if holder.stdin is not None:
                holder.stdin.write("ROLLBACK;\n\\q\n")
                holder.stdin.flush()
            holder.wait(timeout=10)

        obs_a = str(uuid4())
        obs_b = str(uuid4())
        existing_obs = query(
            f"SELECT id FROM market_data.observations "
            f"WHERE catalog_id='{catalog}' AND definition_revision_id='{revision}' AND series_id='{price_series}' "
            "ORDER BY id LIMIT 1;"
        )
        query(
            "BEGIN; "
            + rejection(
                f"INSERT INTO market_data.observations VALUES "
                f"('{catalog}',gen_random_uuid(),'{revision}','{price_series}','{ref_catalog}','{ref_revision}','{source_code}','bad_dom_1','1','trader_mark','final','2020-12-18T16:00:00Z','2020-12-18T16:01:00Z',3.5,NULL),"
                f"('{catalog}',gen_random_uuid(),'{revision}','{price_series}','{ref_catalog}','{ref_revision}','{source_code}','bad_dom_2','1','trader_mark','final','2020-12-18T16:00:00Z','2020-12-18T16:01:00Z',1001,NULL)",
                "Price observation role/domain mismatch",
                "23514",
            )
            + rejection(
                f"INSERT INTO market_data.observations VALUES "
                f"('{catalog}',gen_random_uuid(),'{revision}','{price_series}','{ref_catalog}','{ref_revision}','{source_code}','bad_tick','1','daily_settlement','final','2020-12-18T16:00:00Z','2020-12-18T16:01:00Z',3.0001,NULL)",
                "Settlement observation violates explicit clearing increment",
                "23514",
            )
            + rejection(
                f"INSERT INTO market_data.observations VALUES "
                f"('{catalog}',gen_random_uuid(),'{revision}','{param_series}','{ref_catalog}','{ref_revision}','{source_code}','bad_num','1','trader_mark','final','2020-12-18T16:00:00Z','2020-12-18T16:01:00Z',5,NULL)",
                "Numeric observation role/domain mismatch",
                "23514",
            )
            + rejection(
                f"INSERT INTO market_data.observations VALUES "
                f"('{catalog}','{obs_a}','{revision}','{price_series}','{ref_catalog}','{ref_revision}','{source_code}','fwd_evt','2','trader_mark','final','2020-12-18T16:00:00Z','2020-12-18T16:02:00Z',3.5,'{obs_b}'),"
                f"('{catalog}','{obs_b}','{revision}','{price_series}','{ref_catalog}','{ref_revision}','{source_code}','fwd_evt','1','trader_mark','final','2020-12-18T16:00:00Z','2020-12-18T16:01:00Z',3.4,NULL)",
                "Correction predecessor must already exist",
                "23503",
            )
            + rejection(
                f"INSERT INTO market_data.observations VALUES "
                f"('{catalog}','{obs_a}','{revision}','{price_series}','{ref_catalog}','{ref_revision}','{source_code}','cyc_evt','1','trader_mark','final','2020-12-18T16:00:00Z','2020-12-18T16:01:00Z',3.4,'{obs_b}'),"
                f"('{catalog}','{obs_b}','{revision}','{price_series}','{ref_catalog}','{ref_revision}','{source_code}','cyc_evt','2','trader_mark','final','2020-12-18T16:00:00Z','2020-12-18T16:02:00Z',3.5,'{obs_a}')",
                "Correction predecessor must already exist",
                "23503",
            )
            + rejection(
                f"INSERT INTO market_data.observations VALUES "
                f"('{catalog}',gen_random_uuid(),'{revision}','{price_series}','{ref_catalog}','{ref_revision}','{source_code}','wrong_evt','9','trader_mark','final','2020-12-18T16:00:00Z','2040-12-19T16:02:00Z',3.5,'{existing_obs}')",
                "Correction must preserve source fact identity and receipt ordering",
                "23514",
            )
            + rejection(
                f"UPDATE market_data.observations SET value = 0 WHERE id = '{existing_obs}'",
                "Observations are immutable; append a correction",
                "55000",
            )
            + "ROLLBACK;"
        )
        record(
            "statement-level guard_observation & z_record_market_observation batch-record valid rows and reject invalid rows before locking 730849102 (M1)",
            bulk_cnt_str == "25" and int(ev_after_str) == ev_before + 25,
            (bulk_cnt_str, ev_before, ev_after_str),
        )

        # ------------------------------------------------------------------
        # 5. PG major-upgrade continuity digest & prepare_postgresql_upgrade (M2)
        # ------------------------------------------------------------------
        upgrade_digest = query("SELECT security.postgresql_upgrade_data_digest();")
        digest_def = query(
            "SELECT pg_get_functiondef('security.postgresql_upgrade_data_digest()'::regprocedure);"
        )
        prep_def = query(
            "SELECT pg_get_functiondef('security.prepare_postgresql_upgrade(uuid,text,text)'::regprocedure);"
        )
        # Call prepare_postgresql_upgrade directly (compiles & executes through version check on PG19 -> postgresql_upgrade_source)
        query(
            "BEGIN; "
            + rejection(
                f"PERFORM security.prepare_postgresql_upgrade('{uuid4()}','{upgrade_digest}','{upgrade_digest}')",
                "postgresql_upgrade_source",
                "P0001",
            )
            + "CREATE UNLOGGED TABLE public.p48b_unlogged(id integer); "
            + rejection(
                "PERFORM security.postgresql_upgrade_data_digest()",
                "postgresql_upgrade_relation",
                "P0001",
            )
            + "ROLLBACK;"
        )
        # Verify the exact xid8 inventory classification accepts all P48B tables/partitions and catches an unreviewed xid8 table!
        unclassified_count = query(
            """SELECT count(*) FROM pg_attribute a
               JOIN pg_class c ON c.oid = a.attrelid JOIN pg_namespace n ON n.oid = c.relnamespace
               WHERE c.relkind = 'r' AND a.atttypid = 'xid8'::regtype AND a.attnum > 0 AND NOT a.attisdropped
                 AND left(n.nspname, 3) <> 'pg_' AND n.nspname <> 'information_schema'
                 AND NOT (n.nspname = 'security' AND c.relname IN ('postgresql_upgrade_source','postgresql_upgrade_times'))
                 AND NOT (a.attname = 'publication_xid' AND EXISTS (
                   SELECT 1 FROM pg_inherits ih WHERE ih.inhrelid = c.oid AND ih.inhparent = 'market_data.curve_grid_slabs'::regclass
                 ))
                 AND (n.nspname || '.' || c.relname || '.' || a.attname) NOT IN (
                   'automation.pilot_report_receipts.publication_xid','automation.pilot_reports.publication_xid',
                   'market_data.catalogue_knowledge_receipts.publication_xid','market_data.catalogue_publications.publication_xid',
                   'market_data.contract_date_admission_receipts.publication_xid','market_data.contract_date_admissions.publication_xid',
                   'market_data.contract_date_knowledge_receipts.publication_xid','market_data.contract_date_versions.publication_xid',
                   'market_data.crude_setup_receipts.publication_xid','market_data.crude_setup_versions.publication_xid',
                   'market_data.curve_definition_knowledge_receipts.publication_xid','market_data.curve_definition_versions.publication_xid',
                   'market_data.curve_grid_slab_knowledge_receipts.publication_xid','market_data.curve_grid_slab_publications.publication_xid',
                   'market_data.custom_curve_activation_plans.publication_xid','market_data.custom_curve_activation_receipts.publication_xid',
                   'market_data.custom_curve_knowledge_receipts.publication_xid','market_data.custom_curve_versions.publication_xid',
                   'market_data.date_schedule_versions.publication_xid','market_data.gas_setup_receipts.publication_xid',
                   'market_data.gas_setup_versions.publication_xid','market_data.interval_series_knowledge_receipts.publication_xid',
                   'market_data.interval_series_revisions.publication_xid','market_data.knowledge_clocks.origin_xid',
                   'market_data.knowledge_events.publication_xid','market_data.knowledge_publications.publication_xid',
                   'market_data.market_close_receipts.publication_xid','market_data.market_closes.publication_xid',
                   'market_data.market_knowledge_receipts.publication_xid','market_data.vol_surface_definition_versions.publication_xid',
                   'power_data.batches.publication_xid','presentation.close_session_listing_receipts.publication_xid',
                   'presentation.close_session_listings.publication_xid','risk.definition_run_publications.publication_xid',
                   'risk.definition_run_receipts.publication_xid','settlement_data.meter_finality_heads.publication_xid',
                   'settlement_data.meter_finality_receipts.publication_xid','trading.knowledge_receipts.publication_xid',
                   'trading.publications.publication_xid','trading.rec_inventory_facts.publication_xid',
                   'security.request_contexts.transaction_id','risk.pending_clock_attestations.transaction_id',
                   'security.pending_crude_measurement_attestations.transaction_id'
                 );"""
        )
        record(
            "PG major-upgrade continuity locks relkind IN ('r','p') and classifies all P48B xid8 columns (M2)",
            len(upgrade_digest) == 64
            and "c.relkind IN('r','p')" in digest_def
            and "market_data.curve_grid_slab_publications.publication_xid" in prep_def
            and "market_data.curve_grid_slab_knowledge_receipts.publication_xid"
            in prep_def
            and unclassified_count == "0",
            (unclassified_count, upgrade_digest),
        )

        # ------------------------------------------------------------------
        # 6. Live C# CurveGridSlabStore & typed binary observation check (M5)
        # ------------------------------------------------------------------
        api_dll = resolve_api_checks_dll(
            args.dotnet, args.api_checks_dll, args.no_build, env
        )
        if api_dll is not None and args.dotnet is not None:
            fixture_path = owned / "p48b-live-store.json"
            fixture_payload = {
                "connectionString": f"Host={owned};Port={port};Username=preview_runtime;Database=postgres;Timezone=UTC",
                "catalogId": catalog,
                "definitionRevisionId": revision,
                "quoteCode": quote_code,
                "sourceCode": source_code,
                "publishToken1": issue("approver"),
                "publishToken2": issue("approver"),
                "operatorToken": issue("p48b_operator"),
                "readToken1": issue("viewer"),
                "readToken2": issue("viewer"),
                "readToken3": issue("viewer"),
                "observationId": existing_obs,
            }
            fixture_path.write_text(json.dumps(fixture_payload))
            live = subprocess.run(
                [
                    str(args.dotnet),
                    str(api_dll),
                    "--p48b-slab-store-live",
                    str(fixture_path),
                ],
                text=True,
                capture_output=True,
                env=env,
                timeout=60,
                cwd=SOURCE,
                check=False,
            )
            if live.returncode != 0:
                raise RuntimeError(
                    f"Live CurveGridSlabStore check failed:\n{live.stdout}\n{live.stderr}"
                )
            print(live.stdout.strip(), flush=True)
            record(
                "live C# CurveGridSlabStore & typed binary ReadObservationRows end-to-end parity",
                True,
            )

        print(
            f"All {passed} P48B PostgreSQL 19 storage and partitioning checks passed.",
            flush=True,
        )
    finally:
        if startup_attempted:
            subprocess.run(
                [
                    str(pg_bin / "pg_ctl"),
                    "-D",
                    str(data),
                    "-m",
                    "immediate",
                    "-w",
                    "-t",
                    "15",
                    "stop",
                ],
                capture_output=True,
                env=env,
                check=False,
            )
        shutil.rmtree(owned, ignore_errors=True)


if __name__ == "__main__":
    main()
