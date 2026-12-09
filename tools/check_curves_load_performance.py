"""Native PostgreSQL 19 qualification for curves-load database optimizations.

Covers migration ``0541_curves_load_performance.sql``:
- D560 tamper-attestation upgrade guards and D570 module boundary compliance
- Set-based ``security.certify_market_publications(uuid)`` correctness and scale
- Pure-read fast path in ``security.finish_operation_read()`` with full write/seal parity
- Batched ``security.read_request_catalogues(uuid, date[])`` fast path and scalar-drift fallback
- Set-based ``security.read_market_close_replaced_counts(uuid, text)`` and
  ``security.read_market_close_header_checks(uuid, uuid[])`` parity, fallback and tamper refusal
"""

from __future__ import annotations

import argparse
import json
import os
import shlex
import shutil
import subprocess
import sys
import tempfile
import time
from pathlib import Path
from uuid import uuid4

SOURCE = Path(__file__).resolve().parents[1]
MIGRATION = "0541_curves_load_performance.sql"

GUARDED_FUNCTIONS = (
    "security.finish_operation_read()",
    "security.check_operation_seals()",
    "security.certify_market_publications(uuid)",
    "security.read_request_catalogues(uuid,date[])",
    "security.read_request_catalogue(uuid,date)",
    "security.read_current_catalogue(uuid,date)",
    "security.require_catalogue_sources(uuid,uuid)",
    "security.catalogue_json(uuid,uuid)",
    "security.market_close_visible(uuid,uuid)",
    "security.market_close_batch_visible(uuid,uuid[])",
    "security.market_close_batch_authority(uuid,uuid[],timestamp with time zone)",
    "security.close_in_force(uuid,text,date)",
    "security.exact_market_closes_policy()",
    "security.authority_until(text)",
)


class Cluster:
    """Disposable PostgreSQL 19 cluster for migration qualification."""

    def __init__(self, pg_bin: Path) -> None:
        """Configure temporary cluster paths and psql invocation."""
        self.pg = pg_bin.resolve()
        self.env = {k: v for k, v in os.environ.items() if not k.startswith("PG")}
        self.env["PGTZ"] = "UTC"
        self.owned = Path(
            tempfile.mkdtemp(prefix="openetrm-curves-perf-", dir="/tmp")
        ).resolve()
        self.data = self.owned / "data"
        self.port = "55483"
        self.psql = [
            str(self.pg / "psql"),
            "-X",
            "-h",
            str(self.owned),
            "-p",
            self.port,
            "-U",
            "preview_owner",
            "-d",
            "postgres",
            "-qAt",
            "-v",
            "ON_ERROR_STOP=1",
        ]
        self.started = False

    def start(self) -> None:
        """Initialize and start the isolated PG19 instance."""
        subprocess.run(
            [
                str(self.pg / "initdb"),
                "-D",
                str(self.data),
                "--auth-local=trust",
                "--auth-host=reject",
                "--encoding=UTF8",
                "--locale=C",
                "--no-instructions",
                "--username=preview_owner",
            ],
            check=True,
            capture_output=True,
            env=self.env,
            cwd=SOURCE,
        )
        self.started = True
        subprocess.run(
            [
                str(self.pg / "pg_ctl"),
                "-D",
                str(self.data),
                "-w",
                "-t",
                "15",
                "-l",
                str(self.owned / "postgres.log"),
                "-o",
                shlex.join(
                    [
                        "-k",
                        str(self.owned),
                        "-h",
                        "",
                        "-p",
                        self.port,
                        "-c",
                        "track_commit_timestamp=on",
                        "-c",
                        "work_mem=4MB",
                        "-c",
                        "shared_buffers=256MB",
                        "-c",
                        "synchronous_commit=off",
                        "-c",
                        "autovacuum=off",
                    ]
                ),
                "start",
            ],
            check=True,
            capture_output=True,
            env=self.env,
            cwd=SOURCE,
        )
        assert Path(self.query("SHOW data_directory;")).resolve() == self.data

    def stop(self) -> None:
        """Stop and clean up the disposable PG19 instance."""
        try:
            if self.started:
                subprocess.run(
                    [
                        str(self.pg / "pg_ctl"),
                        "-D",
                        str(self.data),
                        "-m",
                        "immediate",
                        "stop",
                    ],
                    capture_output=True,
                    env=self.env,
                    cwd=SOURCE,
                    check=False,
                )
        finally:
            shutil.rmtree(self.owned, ignore_errors=True)

    def query_raw(
        self, sql: str, timeout: int = 90
    ) -> subprocess.CompletedProcess[str]:
        """Run SQL via psql and return the completed process without raising."""
        return subprocess.run(
            self.psql,
            input=sql,
            text=True,
            capture_output=True,
            env=self.env,
            timeout=timeout,
            cwd=SOURCE,
            check=False,
        )

    def query(self, sql: str, timeout: int = 90) -> str:
        """Run SQL via psql and return stripped stdout, raising on failure."""
        result = self.query_raw(sql, timeout=timeout)
        if result.returncode:
            raise RuntimeError(result.stderr)
        return result.stdout.strip()


def check(name: str, condition: bool, actual: object = None) -> None:
    """Assert a named verification condition and log its pass marker."""
    assert condition, f"{name}: {actual}"
    print("PASS " + name, flush=True)


def expect_guard_failure(
    cluster: Cluster, mutation: str, label: str, body: str
) -> None:
    """Verify migration 0541 rejects an unexpected database precondition."""
    result = cluster.query_raw(f"BEGIN;{mutation}\n{body}\nROLLBACK;")
    assert result.returncode != 0 and "curves_load_upgrade" in result.stderr, (
        f"{label}: rc={result.returncode} stderr={result.stderr!r}"
    )
    print("PASS migration 0541 refuses " + label, flush=True)


def issue_token(
    cluster: Cluster, tenant: str, workspace: str, subject: str = "viewer"
) -> str:
    """Issue a short-lived runtime context token as preview_authenticator."""
    return cluster.query(
        "SET SESSION AUTHORIZATION preview_authenticator;"
        f"SELECT security.issue_context('https://preview.invalid','{subject}','human_interactive',"
        f"'{tenant}','{workspace}',NULL,'preview_runtime',120);"
    )


def verify_upgrade_guards(cluster: Cluster, body: str) -> None:
    """Verify every guarded predecessor helper and market_closes policy rejects drift."""
    for sig in GUARDED_FUNCTIONS:
        expect_guard_failure(
            cluster,
            f"ALTER FUNCTION {sig} SET statement_timeout='30s';",
            f"config drift on {sig}",
            body,
        )
        expect_guard_failure(
            cluster,
            f"GRANT EXECUTE ON FUNCTION {sig} TO PUBLIC;",
            f"ACL drift on {sig}",
            body,
        )
    expect_guard_failure(
        cluster,
        "CREATE POLICY synthetic_close_tamper ON market_data.market_closes "
        "FOR SELECT TO openetrm_runtime USING(true);",
        "market_closes policy tamper",
        body,
    )


def verify_certify_market_publications(
    cluster: Cluster, manifest: dict[str, object]
) -> None:
    """Verify set-based certify_market_publications correctness, error guards and bulk speed."""
    catalog = str(manifest["catalogId"])
    revision = str(manifest["revisionId"])
    ref_catalog = str(manifest["referenceCatalogId"])
    ref_revision = str(manifest["referenceRevisionId"])
    tenant = str(manifest["tenantId"])
    workspace = str(manifest["workspaceId"])
    series_id = cluster.query(
        f"SELECT id FROM market_data.series WHERE catalog_id='{catalog}' AND revision_id='{revision}' LIMIT 1;"
    )
    token = issue_token(cluster, tenant, workspace)

    # First ensure existing publications are certified.
    cluster.query(
        "SET SESSION AUTHORIZATION preview_runtime;"
        f"BEGIN;SELECT security.use_context('{token}');"
        f"SELECT security.resolve_operation_context('{catalog}',DATE '2020-12-18',NULL);"
        "SELECT security.finish_operation_read();COMMIT;"
    )

    # Seed 10,000 synthetic observations across two committed transactions (2 publication_xids).
    for batch_index in range(2):
        cluster.query(
            f"""
            BEGIN;
            INSERT INTO market_data.observations(
                catalog_id,id,definition_revision_id,series_id,reference_catalog_id,reference_revision_id,
                source_code,source_event_id,source_revision_id,role,publication_state,observed_at,received_at,value,corrects_id
            )
            SELECT '{catalog}'::uuid,gen_random_uuid(),'{revision}'::uuid,'{series_id}'::uuid,
                   '{ref_catalog}'::uuid,'{ref_revision}'::uuid,'fixture',
                   'synthetic_cert_batch_{batch_index}_'||g,'1','daily_settlement','final',
                   TIMESTAMPTZ '2020-12-18 16:00:00+00',TIMESTAMPTZ '2020-12-18 16:00:00+00',
                   (10 + (g % 100) * 0.01)::numeric,NULL
            FROM generate_series(1,5000) g;
            COMMIT;
            """
        )

    before_head = int(
        cluster.query(
            f"SELECT market_certified_head FROM market_data.knowledge_clocks WHERE catalog_id='{catalog}';"
        )
    )
    token = issue_token(cluster, tenant, workspace)
    started = time.perf_counter()
    cluster.query(
        "SET SESSION AUTHORIZATION preview_runtime;"
        f"BEGIN;SELECT security.use_context('{token}');"
        f"SELECT security.resolve_operation_context('{catalog}',DATE '2020-12-18',NULL);"
        "SELECT security.finish_operation_read();COMMIT;"
    )
    elapsed_ms = (time.perf_counter() - started) * 1000.0
    after_head = int(
        cluster.query(
            f"SELECT market_certified_head FROM market_data.knowledge_clocks WHERE catalog_id='{catalog}';"
        )
    )
    mismatch = int(
        cluster.query(
            f"""
            SELECT count(*) FROM market_data.knowledge_events e
            LEFT JOIN market_data.market_knowledge_receipts r
              ON (r.catalog_id,r.event_order,r.publication_xid)=(e.catalog_id,e.event_order,e.publication_xid)
            WHERE e.catalog_id='{catalog}' AND e.event_order>{before_head}
              AND (r.known_from IS NULL OR r.known_from <> security.checked_commit_time(e.publication_xid));
            """
        )
    )
    check(
        f"certify_market_publications certified 10,000 events set-based in {elapsed_ms:.1f} ms with exact receipts",
        after_head == before_head + 10000 and mismatch == 0 and elapsed_ms < 400.0,
        (before_head, after_head, mismatch, round(elapsed_ms, 1)),
    )

    # Gap in event_order (missing head+2 while head+1 and head+3 exist) must raise knowledge_coverage.
    gap_res = cluster.query_raw(
        f"""
        BEGIN;
        ALTER TABLE market_data.market_knowledge_receipts DISABLE TRIGGER USER;
        ALTER TABLE market_data.knowledge_events DISABLE TRIGGER USER;
        UPDATE market_data.knowledge_clocks
        SET market_certified_head={after_head - 3}
        WHERE catalog_id='{catalog}';
        DELETE FROM market_data.market_knowledge_receipts
        WHERE catalog_id='{catalog}' AND event_order>{after_head - 3};
        DELETE FROM market_data.knowledge_events
        WHERE catalog_id='{catalog}' AND event_order={after_head - 1};
        ALTER TABLE market_data.market_knowledge_receipts ENABLE TRIGGER USER;
        ALTER TABLE market_data.knowledge_events ENABLE TRIGGER USER;
        SET LOCAL SESSION AUTHORIZATION preview_runtime;
        SELECT security.use_context('{issue_token(cluster, tenant, workspace)}');
        SELECT security.resolve_operation_context('{catalog}',DATE '2020-12-18',NULL);
        ROLLBACK;
        """
    )
    check(
        "certify_market_publications still rejects event_order gap with knowledge_coverage",
        gap_res.returncode != 0 and "knowledge_coverage" in gap_res.stderr,
        gap_res.stderr,
    )

    # Non-monotonic commit_at vs certified_through must still raise knowledge_clock.
    clock_res = cluster.query_raw(
        f"""
        BEGIN;
        ALTER TABLE market_data.market_knowledge_receipts DISABLE TRIGGER USER;
        UPDATE market_data.knowledge_clocks
        SET market_certified_head={after_head - 1}, certified_through=TIMESTAMPTZ '2099-01-01 00:00:00+00'
        WHERE catalog_id='{catalog}';
        DELETE FROM market_data.market_knowledge_receipts
        WHERE catalog_id='{catalog}' AND event_order={after_head};
        ALTER TABLE market_data.market_knowledge_receipts ENABLE TRIGGER USER;
        SET LOCAL SESSION AUTHORIZATION preview_runtime;
        SELECT security.use_context('{issue_token(cluster, tenant, workspace)}');
        SELECT security.resolve_operation_context('{catalog}',DATE '2020-12-18',NULL);
        ROLLBACK;
        """
    )
    check(
        "certify_market_publications still rejects commit_at <= certified_through with knowledge_clock",
        clock_res.returncode != 0 and "knowledge_clock" in clock_res.stderr,
        clock_res.stderr,
    )


def verify_finish_operation_read(cluster: Cluster, manifest: dict[str, object]) -> None:
    """Verify finish_operation_read fast path on pure reads and exact seal enforcement on writes."""
    catalog = str(manifest["catalogId"])
    tenant = str(manifest["tenantId"])
    workspace = str(manifest["workspaceId"])

    # 1. Pure read fast path (use_context + use_close_session + finish_operation_read) must be fast (< 3 ms/call).
    token = issue_token(cluster, tenant, workspace)
    elapsed_ms = float(
        cluster.query(
            f"""
            SET SESSION AUTHORIZATION preview_runtime;
            BEGIN;
            SELECT security.use_context('{token}');
            SELECT security.use_close_session('{catalog}','demo_close_1600');
            DO $$
            DECLARE t0 timestamptz; i integer;
            BEGIN
             PERFORM security.finish_operation_read();
             t0 := clock_timestamp();
             FOR i IN 1..20 LOOP
              PERFORM security.finish_operation_read();
             END LOOP;
             PERFORM set_config('openetrm.perf_ms', (extract(epoch from (clock_timestamp()-t0))*1000.0/20.0)::text, true);
            END$$;
            SELECT current_setting('openetrm.perf_ms');
            ROLLBACK;
            """
        ).splitlines()[-1]
    )
    check(
        f"finish_operation_read pure-read fast path averages {elapsed_ms:.3f} ms/call (< 3.0 ms)",
        elapsed_ms < 3.0,
        elapsed_ms,
    )

    # 1b. Consecutive committed transactions on one pooled connection must stay on the fast path
    # (no cross-transaction pg_stat_get_xact_tuples carryover).
    pooled_tokens = [issue_token(cluster, tenant, workspace) for _ in range(10)]
    tx_blocks = "\n".join(
        f"BEGIN;SELECT security.use_context('{tok}');"
        f"SELECT security.use_close_session('{catalog}','demo_close_1600');"
        "SELECT security.finish_operation_read();COMMIT;"
        for tok in pooled_tokens
    )
    pooled_started = time.perf_counter()
    cluster.query(
        f"SET SESSION AUTHORIZATION preview_runtime;\n{tx_blocks}\nSELECT 'ok';"
    )
    pooled_per_tx_ms = (
        (time.perf_counter() - pooled_started) * 1000.0 / len(pooled_tokens)
    )
    check(
        f"finish_operation_read stays fast across 10 consecutive pooled transactions ({pooled_per_tx_ms:.2f} ms/tx < 12.0 ms)",
        pooled_per_tx_ms < 12.0,
        round(pooled_per_tx_ms, 2),
    )

    # 2. A deferred constraint violated on another table MUST STILL fail during finish_operation_read().
    deferred_fail = cluster.query_raw(
        """
        BEGIN;
        CREATE TABLE public.synthetic_defer_probe(id integer PRIMARY KEY);
        CREATE FUNCTION public.synthetic_defer_fail() RETURNS trigger
         LANGUAGE plpgsql AS $$BEGIN RAISE EXCEPTION 'synthetic_deferred_seal_fired';END$$;
        CREATE CONSTRAINT TRIGGER synthetic_seal AFTER INSERT ON public.synthetic_defer_probe
         DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION public.synthetic_defer_fail();
        INSERT INTO public.synthetic_defer_probe VALUES (1);
        SELECT security.finish_operation_read();
        ROLLBACK;
        """
    )
    check(
        "finish_operation_read still enforces deferred constraints when another table was written",
        deferred_fail.returncode != 0
        and "synthetic_deferred_seal_fired" in deferred_fail.stderr,
        deferred_fail.stderr,
    )

    # 3. Updating netting_operation_id on security.request_contexts (with NO other table written)
    # MUST STILL enforce cross_net_commit_authority during finish_operation_read().
    token = issue_token(cluster, tenant, workspace)
    netting_fail = cluster.query_raw(
        f"""
        BEGIN;
        SET LOCAL SESSION AUTHORIZATION preview_runtime;
        SELECT security.use_context('{token}');
        RESET SESSION AUTHORIZATION;
        UPDATE security.request_contexts
        SET netting_catalog_id='{catalog}'::uuid,
            netting_operation_id='{uuid4()}'::uuid,
            netting_permission='ManageNettingAgreements',
            netting_until=clock_timestamp() + interval '1 minute',
            netting_check_source=false
        WHERE backend_pid=pg_backend_pid() AND transaction_id=pg_current_xact_id_if_assigned();
        SET LOCAL SESSION AUTHORIZATION preview_runtime;
        SELECT security.finish_operation_read();
        ROLLBACK;
        """
    )
    check(
        "finish_operation_read still enforces cross_net_commit_authority on request_contexts-only updates",
        netting_fail.returncode != 0,
        netting_fail.stderr,
    )

    # 4. Historical read clears all read-source columns and passes read_sources_released.
    token = issue_token(cluster, tenant, workspace)
    cleared = cluster.query(
        f"""
        SET SESSION AUTHORIZATION preview_runtime;
        BEGIN;
        SELECT security.use_context('{token}');
        SELECT security.use_market_context('{catalog}',
            security.resolve_operation_context('{catalog}',DATE '2020-12-18',NULL));
        SELECT security.finish_operation_read();
        COMMIT;
        SELECT 'ok';
        """
    ).splitlines()[-1]
    check(
        "finish_operation_read releases historical read_sources cleanly",
        cleared == "ok",
        cleared,
    )

    # 5. If security.check_operation_seals() drifts, finish_operation_read() falls back to calling it.
    seals_def = cluster.query(
        "SELECT pg_get_functiondef('security.check_operation_seals()'::regprocedure);"
    )
    patched = seals_def.replace(
        "\nBEGIN\n", "\nBEGIN\n RAISE EXCEPTION 'synthetic_seals_fallback';\n", 1
    )
    token = issue_token(cluster, tenant, workspace)
    drift_res = cluster.query_raw(
        f"""
        BEGIN;
        {patched};
        SET LOCAL SESSION AUTHORIZATION preview_runtime;
        SELECT security.use_context('{token}');
        SELECT security.finish_operation_read();
        ROLLBACK;
        """
    )
    check(
        "finish_operation_read falls back to check_operation_seals when its definition drifts",
        drift_res.returncode != 0 and "synthetic_seals_fallback" in drift_res.stderr,
        drift_res.stderr,
    )

    # 6. Calling finish_operation_read() mid-transaction on a pure read must NOT flip
    # other tables' INITIALLY DEFERRED constraints to IMMEDIATE for later statements (0405 contract).
    cluster.query(
        """
        CREATE TABLE public.synthetic_later_defer(id integer PRIMARY KEY);
        CREATE FUNCTION public.synthetic_later_fail() RETURNS trigger
         LANGUAGE plpgsql AS $$BEGIN RAISE EXCEPTION 'later_defer_fired_too_early';END$$;
        CREATE CONSTRAINT TRIGGER synthetic_later_seal AFTER INSERT ON public.synthetic_later_defer
         DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION public.synthetic_later_fail();
        """
    )
    try:
        token = issue_token(cluster, tenant, workspace)
        defer_kept = cluster.query(
            f"""
            BEGIN;
            SET LOCAL SESSION AUTHORIZATION preview_runtime;
            SELECT security.use_context('{token}');
            SELECT security.finish_operation_read();
            RESET SESSION AUTHORIZATION;
            INSERT INTO public.synthetic_later_defer VALUES (1);
            SELECT 'still_deferred';
            ROLLBACK;
            """
        ).splitlines()[-1]
    finally:
        cluster.query(
            "DROP TABLE IF EXISTS public.synthetic_later_defer;"
            "DROP FUNCTION IF EXISTS public.synthetic_later_fail();"
        )
    check(
        "finish_operation_read pure-read fast path keeps other INITIALLY DEFERRED constraints deferred for later statements",
        defer_kept == "still_deferred",
        defer_kept,
    )

    # 7. On the fallback path, read sources populated during check_operation_seals() must still be cleared.
    patched_pop = seals_def.replace(
        "\nBEGIN\n",
        "\nBEGIN\n UPDATE security.request_contexts SET trading_as_of=clock_timestamp() "
        "WHERE backend_pid=pg_backend_pid() AND transaction_id=pg_current_xact_id_if_assigned() "
        "AND runtime_login=session_user;\n",
        1,
    )
    token = issue_token(cluster, tenant, workspace)
    fallback_cleared = cluster.query(
        f"""
        BEGIN;
        {patched_pop};
        SET LOCAL SESSION AUTHORIZATION preview_runtime;
        SELECT security.use_context('{token}');
        SELECT security.finish_operation_read();
        SELECT 'cleared_after_fallback';
        ROLLBACK;
        """
    ).splitlines()[-1]
    check(
        "finish_operation_read fallback clears read sources populated during check_operation_seals",
        fallback_cleared == "cleared_after_fallback",
        fallback_cleared,
    )


def verify_read_request_catalogues(
    cluster: Cluster, manifest: dict[str, object]
) -> None:
    """Verify read_request_catalogues fast path, missing-date handling, and scalar-drift fallback."""
    catalog = str(manifest["catalogId"])
    tenant = str(manifest["tenantId"])
    workspace = str(manifest["workspaceId"])
    token = issue_token(cluster, tenant, workspace)

    # Compare 30-day batch (including an out-of-range missing date) against per-day read_request_catalogue.
    parity = json.loads(
        cluster.query(
            f"""
            SET SESSION AUTHORIZATION preview_runtime;
            BEGIN;
            SELECT security.use_context('{token}');
            WITH days AS (
                SELECT (DATE '2020-11-25' + g)::date AS d FROM generate_series(0, 29) g
                UNION ALL SELECT DATE '1999-01-01'
            ),
            batched AS (
                SELECT effective_on, publication, error, denied
                FROM security.read_request_catalogues('{catalog}', ARRAY(SELECT d FROM days))
            ),
            scalar AS (
                SELECT d AS effective_on,
                       CASE WHEN d = DATE '1999-01-01' THEN NULL ELSE security.read_request_catalogue('{catalog}', d) END AS publication,
                       CASE WHEN d = DATE '1999-01-01' THEN 'catalogue_missing' ELSE NULL END AS error,
                       false AS denied
                FROM (SELECT DISTINCT d FROM days) q
            )
            SELECT json_build_object(
                'count', (SELECT count(*) FROM batched),
                'diffs', (
                    SELECT count(*) FROM batched b FULL OUTER JOIN scalar s USING (effective_on)
                    WHERE b.publication IS DISTINCT FROM s.publication
                       OR b.error IS DISTINCT FROM s.error
                       OR b.denied IS DISTINCT FROM s.denied
                )
            )::text;
            ROLLBACK;
            """
        ).splitlines()[-1]
    )
    check(
        "read_request_catalogues fast path matches scalar read_request_catalogue across 31 dates",
        parity["count"] == 31 and parity["diffs"] == 0,
        parity,
    )

    # Drift in read_request_catalogue must fall back to calling the mutated scalar.
    scalar_def = cluster.query(
        "SELECT pg_get_functiondef('security.read_request_catalogue(uuid,date)'::regprocedure);"
    )
    patched = scalar_def.replace(
        "\nBEGIN\n",
        "\nBEGIN\n IF effective_on = DATE '2020-12-18' THEN RAISE EXCEPTION 'catalogue_missing' USING ERRCODE='P0001'; END IF;\n",
        1,
    )
    token = issue_token(cluster, tenant, workspace)
    drifted = json.loads(
        cluster.query(
            f"""
            BEGIN;
            {patched};
            SET LOCAL SESSION AUTHORIZATION preview_runtime;
            SELECT security.use_context('{token}');
            SELECT json_agg(json_build_object('day',effective_on,'error',error,'hasPub',publication IS NOT NULL) ORDER BY effective_on)::text
            FROM security.read_request_catalogues('{catalog}', ARRAY[DATE '2020-12-17', DATE '2020-12-18']);
            ROLLBACK;
            """
        ).splitlines()[-1]
    )
    check(
        "read_request_catalogues falls back to scalar when read_request_catalogue drifts",
        drifted[0]["hasPub"] is True
        and drifted[0]["error"] is None
        and drifted[1]["hasPub"] is False
        and drifted[1]["error"] == "catalogue_missing",
        drifted,
    )


def verify_close_batch_readers(cluster: Cluster, manifest: dict[str, object]) -> None:
    """Verify read_market_close_replaced_counts and read_market_close_header_checks parity & guards."""
    catalog = str(manifest["catalogId"])
    tenant = str(manifest["tenantId"])
    workspace = str(manifest["workspaceId"])
    close_ids = json.loads(
        cluster.query(
            f"SELECT json_agg(id ORDER BY id)::text FROM market_data.market_closes WHERE catalog_id='{catalog}' AND session_code='demo_close_1600';"
        )
    )
    assert len(close_ids) >= 2, close_ids
    ids_sql = "ARRAY[" + ",".join(f"'{cid}'::uuid" for cid in close_ids) + "]"
    token = issue_token(cluster, tenant, workspace)

    # 1. Exact parity against direct RLS queries in current mode.
    parity = json.loads(
        cluster.query(
            f"""
            SET SESSION AUTHORIZATION preview_runtime;
            BEGIN;
            SELECT security.use_context('{token}');
            SELECT json_build_object(
                'replacedFast', coalesce((SELECT json_agg(json_build_object('d',business_date,'r',replaced) ORDER BY business_date)
                    FROM security.read_market_close_replaced_counts('{catalog}','demo_close_1600')),'[]'::json),
                'replacedRls', coalesce((SELECT json_agg(json_build_object('d',business_date,'r',cnt) ORDER BY business_date)
                    FROM (SELECT business_date, (count(*)-1)::integer AS cnt FROM market_data.market_closes
                          WHERE catalog_id='{catalog}' AND session_code='demo_close_1600' GROUP BY business_date) x),'[]'::json),
                'headersFast', coalesce((SELECT json_agg(json_build_object('id',id,'at',at,'d',business_date,'s',session_code,'v',session_version,'c',current_close_id) ORDER BY id)
                    FROM security.read_market_close_header_checks('{catalog}',{ids_sql})),'[]'::json),
                'headersRls', coalesce((SELECT json_agg(json_build_object('id',id,'at',at,'d',business_date,'s',session_code,'v',session_version,'c',security.close_in_force(catalog_id,session_code,business_date)) ORDER BY id)
                    FROM market_data.market_closes WHERE catalog_id='{catalog}' AND id=ANY({ids_sql})),'[]'::json)
            )::text;
            ROLLBACK;
            """
        ).splitlines()[-1]
    )
    check(
        "read_market_close_replaced_counts matches table RLS oracle",
        parity["replacedFast"] == parity["replacedRls"]
        and len(parity["replacedFast"]) > 0,
        parity,
    )
    check(
        "read_market_close_header_checks matches table RLS oracle",
        parity["headersFast"] == parity["headersRls"]
        and len(parity["headersFast"]) == len(close_ids),
        parity,
    )

    # 1b. Unlisted close sessions must keep exact parity with market_data.market_closes RLS.
    token = issue_token(cluster, tenant, workspace)
    unlisted = json.loads(
        cluster.query(
            f"""
            BEGIN;
            INSERT INTO presentation.close_session_listings
            SELECT v.catalog_id,v.code,
                   coalesce((SELECT max(l.version) FROM presentation.close_session_listings l
                             WHERE (l.catalog_id,l.code)=(v.catalog_id,v.code)),0)+1,
                   max(v.version),'Synthetic unlisted session',false,pg_current_xact_id()
            FROM market_data.close_session_versions v
            WHERE v.catalog_id='{catalog}' AND v.code='demo_close_1600'
            GROUP BY v.catalog_id,v.code;
            SET LOCAL SESSION AUTHORIZATION preview_runtime;
            SELECT security.use_context('{token}');
            SELECT json_build_object(
                'listed', security.close_session_is_listed('{catalog}','demo_close_1600'),
                'replacedFast', coalesce((SELECT json_agg(json_build_object('d',business_date,'r',replaced) ORDER BY business_date)
                    FROM security.read_market_close_replaced_counts('{catalog}','demo_close_1600')),'[]'::json),
                'replacedRls', coalesce((SELECT json_agg(json_build_object('d',business_date,'r',cnt) ORDER BY business_date)
                    FROM (SELECT business_date, (count(*)-1)::integer AS cnt FROM market_data.market_closes
                          WHERE catalog_id='{catalog}' AND session_code='demo_close_1600' GROUP BY business_date) x),'[]'::json),
                'headersFast', coalesce((SELECT json_agg(id ORDER BY id)
                    FROM security.read_market_close_header_checks('{catalog}',{ids_sql})),'[]'::json),
                'headersRls', coalesce((SELECT json_agg(id ORDER BY id)
                    FROM market_data.market_closes WHERE catalog_id='{catalog}' AND id=ANY({ids_sql})),'[]'::json)
            )::text;
            ROLLBACK;
            """
        ).splitlines()[-1]
    )
    check(
        "close batch readers preserve RLS parity on unlisted close sessions",
        unlisted["listed"] is False
        and unlisted["replacedFast"] == unlisted["replacedRls"]
        and len(unlisted["replacedFast"]) > 0
        and unlisted["headersFast"] == unlisted["headersRls"]
        and len(unlisted["headersFast"]) == len(close_ids),
        unlisted,
    )

    # 2. Scalar drift in market_close_visible hiding one close must match table RLS via fallback.
    hidden_id = close_ids[0]
    scalar_def = cluster.query(
        "SELECT pg_get_functiondef('security.market_close_visible(uuid,uuid)'::regprocedure);"
    )
    patched = scalar_def.replace(
        "\nBEGIN\n",
        f"\nBEGIN\n IF close_id='{hidden_id}'::uuid THEN RETURN false; END IF;\n",
        1,
    )
    token = issue_token(cluster, tenant, workspace)
    fallback = json.loads(
        cluster.query(
            f"""
            BEGIN;
            {patched};
            SET LOCAL SESSION AUTHORIZATION preview_runtime;
            SELECT security.use_context('{token}');
            SELECT json_build_object(
                'replacedFast', coalesce((SELECT json_agg(json_build_object('d',business_date,'r',replaced) ORDER BY business_date)
                    FROM security.read_market_close_replaced_counts('{catalog}','demo_close_1600')),'[]'::json),
                'replacedRls', coalesce((SELECT json_agg(json_build_object('d',business_date,'r',cnt) ORDER BY business_date)
                    FROM (SELECT business_date, (count(*)-1)::integer AS cnt FROM market_data.market_closes
                          WHERE catalog_id='{catalog}' AND session_code='demo_close_1600' GROUP BY business_date) x),'[]'::json),
                'headersFast', coalesce((SELECT json_agg(id ORDER BY id)
                    FROM security.read_market_close_header_checks('{catalog}',{ids_sql})),'[]'::json),
                'headersRls', coalesce((SELECT json_agg(id ORDER BY id)
                    FROM market_data.market_closes WHERE catalog_id='{catalog}' AND id=ANY({ids_sql})),'[]'::json)
            )::text;
            ROLLBACK;
            """
        ).splitlines()[-1]
    )
    check(
        "close batch readers fall back to scalar predicate when market_close_visible drifts",
        fallback["replacedFast"] == fallback["replacedRls"]
        and fallback["headersFast"] == fallback["headersRls"]
        and hidden_id not in fallback["headersFast"],
        fallback,
    )

    # 3. Restrictive policy tamper on market_data.market_closes must refuse with 42501.
    token = issue_token(cluster, tenant, workspace)
    for call in (
        f"security.read_market_close_replaced_counts('{catalog}','demo_close_1600')",
        f"security.read_market_close_header_checks('{catalog}',{ids_sql})",
    ):
        tamper = cluster.query_raw(
            f"""
            BEGIN;
            CREATE POLICY synthetic_restrict ON market_data.market_closes
              AS RESTRICTIVE FOR SELECT TO openetrm_runtime USING(false);
            SET LOCAL SESSION AUTHORIZATION preview_runtime;
            SELECT security.use_context('{token}');
            SELECT * FROM {call};
            ROLLBACK;
            """
        )
        check(
            f"{call.split('(')[0]} refuses tampered market_closes RLS policy",
            tamper.returncode != 0 and "pilot_close_denied" in tamper.stderr,
            tamper.stderr,
        )

    # 4. Unauthorized subject (admin without ReadMarketData) must be refused.
    admin_token = issue_token(cluster, tenant, workspace, subject="admin")
    for call in (
        f"security.read_market_close_replaced_counts('{catalog}','demo_close_1600')",
        f"security.read_market_close_header_checks('{catalog}',{ids_sql})",
    ):
        denied = cluster.query_raw(
            f"""
            SET SESSION AUTHORIZATION preview_runtime;
            BEGIN;
            SELECT security.use_context('{admin_token}');
            SELECT * FROM {call};
            ROLLBACK;
            """
        )
        check(
            f"{call.split('(')[0]} refuses unauthorized principal",
            denied.returncode != 0 and "pilot_close_denied" in denied.stderr,
            denied.stderr,
        )


def main() -> None:
    """Run all 0541 migration guards and behavioral checks against disposable PG19."""
    parser = argparse.ArgumentParser(
        description="Qualify 0541 curves-load performance optimizations."
    )
    parser.add_argument("--pg-bin", type=Path, required=True)
    args = parser.parse_args()

    sys.path.insert(0, str(SOURCE / "tools"))
    import seed_session_closes
    from assistant_context import migration_body
    from preview_fixture import catalogue_fixture
    from preview_fixture import fixture as baseline
    from seed_fixture_market import load_market

    # Static repo checks first: module boundaries and frozen migrations.
    frozen_cmd = [sys.executable, str(SOURCE / "tools/check_frozen_migrations.py")]
    if (SOURCE / ".git/shallow").exists():
        frozen_cmd.append("--allow-shallow")
    for label, cmd in (
        (
            "tools/check_module_boundaries.py",
            [sys.executable, str(SOURCE / "tools/check_module_boundaries.py")],
        ),
        ("tools/check_frozen_migrations.py", frozen_cmd),
    ):
        proc = subprocess.run(
            cmd, cwd=SOURCE, capture_output=True, text=True, check=False
        )
        check(f"{label} passes", proc.returncode == 0, proc.stdout + proc.stderr)

    migrations = sorted((SOURCE / "db/migrations").glob("[0-9][0-9][0-9][0-9]_*.sql"))
    target_path = next((p for p in migrations if p.name == MIGRATION), None)
    assert target_path is not None, f"Missing migration {MIGRATION}"
    prior = [p for p in migrations if p.name < MIGRATION]
    later = [p for p in migrations if p.name > MIGRATION]

    cluster = Cluster(args.pg_bin)
    try:
        cluster.start()
        cluster.query(
            (SOURCE / "db/bootstrap.sql").read_text()
            + "\n"
            + "\n".join(p.read_text() for p in prior)
        )
        body = migration_body(target_path.read_text())
        verify_upgrade_guards(cluster, body)

        cluster.query(
            target_path.read_text()
            + ("\n" + "\n".join(p.read_text() for p in later) if later else "")
        )
        print("PASS migration 0541 applied cleanly", flush=True)

        # Seed synthetic baseline market, published catalogue and demo close session.
        reference, market, security_sql, manifest = baseline(SOURCE)
        cluster.query(reference)
        security_sql = load_market(cluster.query, market, security_sql, manifest)
        if security_sql.strip():
            cluster.query(security_sql)
        cluster.query(
            f"SELECT security.initialize_operating_policies('{manifest['tenantId']}','{manifest['workspaceId']}');"
        )
        cluster.query(catalogue_fixture(manifest, "https://preview.invalid"))
        seed_session_closes.seed(cluster.query, manifest)

        verify_certify_market_publications(cluster, manifest)
        verify_finish_operation_read(cluster, manifest)
        verify_read_request_catalogues(cluster, manifest)
        verify_close_batch_readers(cluster, manifest)
        print("ALL 0541 curves-load performance checks passed.", flush=True)
    finally:
        cluster.stop()


if __name__ == "__main__":
    main()
