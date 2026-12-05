"""Native PostgreSQL 19 qualification for bounded close visibility and header discovery.

Covers migration ``0482_bounded_close_visibility.sql``.
"""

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
MIGRATION = "0482_bounded_close_visibility.sql"

GUARDED_FUNCTIONS = (
    "security.authority_until(text)",
    "security.market_close_visible(uuid,uuid)",
    "security.market_close_batch_visible(uuid,uuid[])",
    "security.read_market_close_parts(uuid,uuid[],uuid)",
    "security.close_in_force(uuid,text,date)",
    "security.close_session_is_listed(uuid,text)",
)

parser = argparse.ArgumentParser(
    description="Qualify 0482 bounded close visibility and header reads."
)
parser.add_argument("--pg-bin", type=Path, required=True)
PG = parser.parse_args().pg_bin.resolve()
sys.path.insert(0, str(SOURCE / "tools"))
from assistant_context import check_guard, migration_body
from preview_fixture import fixture as baseline
from seed_fixture_market import load_market

env = {k: v for k, v in os.environ.items() if not k.startswith("PG")}
env["PGTZ"] = "UTC"
owned = Path(tempfile.mkdtemp(prefix="openetrm-close-vis-", dir="/tmp")).resolve()
data = owned / "data"
port = "55479"
psql = [
    str(PG / "psql"),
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


def query_raw(sql: str, timeout: int = 90) -> subprocess.CompletedProcess[str]:
    """Run SQL via psql and return the completed process without raising."""
    return subprocess.run(
        psql,
        input=sql,
        text=True,
        capture_output=True,
        env=env,
        timeout=timeout,
        cwd=SOURCE,
        check=False,
    )


def query(sql: str, timeout: int = 90) -> str:
    """Run SQL via psql and return stripped stdout, raising on failure."""
    r = query_raw(sql, timeout=timeout)
    if r.returncode:
        raise RuntimeError(r.stderr)
    return r.stdout.strip()


def check(name: str, condition: bool, actual: object = None) -> None:
    """Assert a named verification condition and log its pass marker."""
    assert condition, f"{name}: {actual}"
    print("PASS " + name, flush=True)


def expect_guard_failure(mutation: str, label: str, body: str) -> None:
    """Verify migration 0482 rejects an unexpected database precondition."""
    r = query_raw(f"BEGIN;{mutation}\n{body}\nROLLBACK;")
    assert r.returncode != 0 and "close_visibility_upgrade" in r.stderr, (
        f"{label}: rc={r.returncode} stderr={r.stderr!r}"
    )
    print("PASS migration 0482 refuses " + label, flush=True)


startup_attempted = False
try:
    subprocess.run(
        [
            str(PG / "initdb"),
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
            str(PG / "pg_ctl"),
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
        env=env,
        cwd=SOURCE,
    )
    assert Path(query("SHOW data_directory;")).resolve() == data

    migrations = sorted((SOURCE / "db/migrations").glob("[0-9][0-9][0-9][0-9]_*.sql"))
    target_path = next((p for p in migrations if p.name == MIGRATION), None)
    assert target_path is not None, f"Missing migration {MIGRATION}"
    prior = [p for p in migrations if p.name < MIGRATION]
    later = [p for p in migrations if p.name > MIGRATION]
    query(
        (SOURCE / "db/bootstrap.sql").read_text()
        + "\n"
        + "\n".join(p.read_text() for p in prior)
    )

    # 1. Upgrade guards: config/body, ACL, owner, attributes, and market_closes RLS policy tamper.
    sql_0482 = target_path.read_text()
    body_0482 = migration_body(sql_0482)
    check_guard(
        query,
        sql_0482,
        "0482",
        "close_visibility_upgrade",
        [
            (f"ALTER FUNCTION {sig} SET work_mem='64kB';", sig)
            for sig in GUARDED_FUNCTIONS
        ],
    )
    expect_guard_failure(
        "GRANT EXECUTE ON FUNCTION security.market_close_visible(uuid,uuid) TO PUBLIC;",
        "PUBLIC execute on market_close_visible",
        body_0482,
    )
    expect_guard_failure(
        "GRANT EXECUTE ON FUNCTION security.market_close_batch_visible(uuid,uuid[]) TO openetrm_runtime;",
        "runtime execute on owner-only batch helper",
        body_0482,
    )
    expect_guard_failure(
        "ALTER FUNCTION security.read_market_close_parts(uuid,uuid[],uuid) OWNER TO CURRENT_USER;",
        "owner drift",
        body_0482,
    )
    expect_guard_failure(
        "ALTER FUNCTION security.market_close_visible(uuid,uuid) SECURITY INVOKER;",
        "SECURITY INVOKER drift",
        body_0482,
    )
    expect_guard_failure(
        "ALTER FUNCTION security.market_close_visible(uuid,uuid) STRICT;",
        "STRICT drift",
        body_0482,
    )
    expect_guard_failure(
        "ALTER FUNCTION security.market_close_visible(uuid,uuid) STABLE;",
        "volatility drift",
        body_0482,
    )
    expect_guard_failure(
        "ALTER FUNCTION security.market_close_visible(uuid,uuid) PARALLEL SAFE;",
        "parallelism drift",
        body_0482,
    )
    expect_guard_failure(
        "CREATE POLICY synthetic_close_tamper ON market_data.market_closes FOR SELECT TO openetrm_runtime USING(true);",
        "market_closes RLS policy tamper",
        body_0482,
    )

    query(sql_0482 + "\n" + "\n".join(p.read_text() for p in later))

    # 2. Metadata, ACL, GUC config, and covering indexes.
    def fn_meta(sig: str) -> str:
        """Read owner, ACL, security, volatility, parallelism and config metadata for a function."""
        return query(f"""
            SELECT p.proowner::regrole::text || '|' || coalesce(p.proacl::text,'') || '|' || p.prosecdef::text || '|' ||
                   p.proisstrict::text || '|' || p.proleakproof::text || '|' || p.provolatile::text || '|' ||
                   p.proparallel::text || '|' || coalesce(array_to_string(p.proconfig,','),'')
            FROM pg_proc p WHERE p.oid='{sig}'::regprocedure;
        """)

    rt_acl = "{openetrm_security_owner=X/openetrm_security_owner,openetrm_runtime=X/openetrm_security_owner}"
    own_acl = "{openetrm_security_owner=X/openetrm_security_owner}"
    check(
        "market_close_visible metadata/ACL/config",
        fn_meta("security.market_close_visible(uuid,uuid)")
        == f"openetrm_security_owner|{rt_acl}|true|false|false|v|u|search_path=pg_catalog,jit=off",
        fn_meta("security.market_close_visible(uuid,uuid)"),
    )
    check(
        "market_close_batch_visible remains owner-only with jit=off",
        fn_meta("security.market_close_batch_visible(uuid,uuid[])")
        == f"openetrm_security_owner|{own_acl}|true|false|false|v|u|search_path=pg_catalog,jit=off",
        fn_meta("security.market_close_batch_visible(uuid,uuid[])"),
    )
    check(
        "market_close_batch_authority is owner-only",
        fn_meta(
            "security.market_close_batch_authority(uuid,uuid[],timestamp with time zone)"
        )
        == f"openetrm_security_owner|{own_acl}|true|false|false|v|u|search_path=pg_catalog,jit=off",
        fn_meta(
            "security.market_close_batch_authority(uuid,uuid[],timestamp with time zone)"
        ),
    )
    check(
        "exact_market_closes_policy is owner-only",
        fn_meta("security.exact_market_closes_policy()")
        == f"openetrm_security_owner|{own_acl}|true|false|false|s|u|search_path=pg_catalog",
        fn_meta("security.exact_market_closes_policy()"),
    )
    check(
        "read_market_close_parts metadata/ACL/config",
        fn_meta("security.read_market_close_parts(uuid,uuid[],uuid)")
        == f"openetrm_security_owner|{rt_acl}|true|false|false|v|u|search_path=pg_catalog,jit=off",
        fn_meta("security.read_market_close_parts(uuid,uuid[],uuid)"),
    )
    check(
        "read_market_close_headers metadata/ACL/config",
        fn_meta("security.read_market_close_headers(uuid,uuid,integer)")
        == f"openetrm_security_owner|{rt_acl}|true|false|false|v|u|search_path=pg_catalog,jit=off",
        fn_meta("security.read_market_close_headers(uuid,uuid,integer)"),
    )
    for sig in (
        "security.market_close_batch_visible(uuid,uuid[])",
        "security.market_close_batch_authority(uuid,uuid[],timestamp with time zone)",
        "security.exact_market_closes_policy()",
    ):
        check(
            f"openetrm_runtime cannot execute {sig}",
            query(
                f"SELECT NOT has_function_privilege('openetrm_runtime','{sig}','EXECUTE');"
            )
            == "t",
        )
    for sig in (
        "security.read_market_close_headers(uuid,uuid,integer)",
        "security.read_market_close_parts(uuid,uuid[],uuid)",
        "security.market_close_visible(uuid,uuid)",
    ):
        check(
            f"PUBLIC cannot execute {sig}",
            query(f"SELECT NOT has_function_privilege('public','{sig}','EXECUTE');")
            == "t",
        )
    idx_names = set(
        query(
            "SELECT indexname FROM pg_indexes WHERE schemaname='market_data' AND indexname LIKE '%_visibility';"
        ).splitlines()
    )
    expected_idx = {
        "market_close_pins_visibility",
        "observations_visibility",
        "knowledge_events_visibility",
        "market_knowledge_receipts_visibility",
    }
    check(
        "all 4 covering visibility indexes exist", expected_idx <= idx_names, idx_names
    )

    # Seed baseline synthetic market fixture
    reference, market, security_sql, manifest = baseline(SOURCE)
    query(reference)
    security_sql = load_market(query, market, security_sql, manifest)
    if security_sql.strip():
        query(security_sql)

    catalog = manifest["catalogId"]
    def_rev = manifest["revisionId"]
    ref_cat = manifest["referenceCatalogId"]
    ref_rev = manifest["referenceRevisionId"]
    tenant = manifest["tenantId"]
    workspace = manifest["workspaceId"]
    actor = query(
        "SELECT principal_id FROM security.identity_bindings WHERE subject='approver';"
    )

    def issue(subject: str = "viewer", ttl: int = 120) -> str:
        """Issue a short-lived synthetic request context token for subject."""
        return query(
            "SET SESSION AUTHORIZATION preview_authenticator;"
            f"SELECT security.issue_context('https://preview.invalid','{subject}',"
            f"'human_interactive','{tenant}','{workspace}',NULL,'preview_runtime',{ttl});"
        )

    def capture_ctx(day: str) -> dict[str, object]:
        """Resolve and return a historical read cut for the given effective date."""
        tok = issue()
        lines = query(
            f"SET SESSION AUTHORIZATION preview_runtime;BEGIN;SELECT security.use_context('{tok}');"
            f"SELECT 'CTX|'||row_to_json(c)::text FROM security.resolve_read_cut('{catalog}','{day}',NULL,false) c;"
            "SELECT security.finish_operation_read();COMMIT;"
        ).splitlines()
        out = json.loads(
            next(line.split("|", 1)[1] for line in lines if line.startswith("CTX|"))
        )
        out["effective_on"] = day
        return out

    def bind_sql(ctx: dict[str, object]) -> str:
        """Build the SQL statement that binds an operation read cut."""
        return (
            f"SELECT security.bind_operation_read('{catalog}','{ctx['id']}','{ctx['effective_on']}',"
            f"'{ctx['known_at']}',{ctx['known_through']},'{ctx['system_id']}',{ctx['timeline']});"
        )

    # Seed 121 scale closes x 1,000 pins = 121,000 pins/obs (exercises >8 batch materialized path AND scale!)
    scale_rev = str(uuid4())
    orig_obs = query(
        f"SELECT o.id FROM market_data.observations o "
        f"JOIN market_data.series s ON (s.catalog_id,s.revision_id,s.id)=(o.catalog_id,o.definition_revision_id,o.series_id) "
        f"WHERE o.catalog_id='{catalog}' AND o.definition_revision_id='{def_rev}' AND s.contract_id IS NULL "
        "AND o.observed_at::date='2020-12-17' LIMIT 1;"
    )
    sample = json.loads(
        query(
            f"SELECT row_to_json(o)::text FROM market_data.observations o WHERE (o.catalog_id,o.id)=('{catalog}','{orig_obs}');"
        )
    )
    n_closes = 121
    n_series = 1000
    query(f"""
        INSERT INTO market_data.revisions VALUES('{catalog}','{scale_rev}','{ref_cat}','{ref_rev}','draft',0);
        INSERT INTO market_data.revision_periods VALUES('{catalog}','{scale_rev}','2020-01-01','2022-01-01');
        INSERT INTO market_data.series
        SELECT copied.* FROM market_data.series s
        JOIN market_data.observations o ON (o.catalog_id,o.definition_revision_id,o.series_id)=(s.catalog_id,s.revision_id,s.id)
        CROSS JOIN generate_series(1,{n_series}) n
        CROSS JOIN LATERAL jsonb_populate_record(NULL::market_data.series, to_jsonb(s) || jsonb_build_object(
            'revision_id','{scale_rev}','id',md5('cv_series_'||n)::uuid,'code','cv_'||n)) copied
        WHERE (o.catalog_id,o.id)=('{catalog}','{orig_obs}');
        UPDATE market_data.revisions SET state='sealed' WHERE catalog_id='{catalog}' AND id='{scale_rev}';
    """)
    _ = capture_ctx("2020-12-18")  # certify scale_rev bundle event first
    base_event = int(
        query(
            f"SELECT max(event_order) FROM market_data.knowledge_events WHERE catalog_id='{catalog}';"
        )
    )
    base_close_ord = int(
        query(
            f"SELECT coalesce(max(publication_order),0) FROM market_data.market_closes WHERE catalog_id='{catalog}';"
        )
    )
    query(f"""
        BEGIN;
        INSERT INTO market_data.close_sessions VALUES('{catalog}','cv_scale','Synthetic scale close');
        INSERT INTO market_data.close_session_versions(catalog_id,code,version,state,generation,definition_revision_id,reference_catalog_id,reference_revision_id,calendar_code,cutoff_local,effective_from,effective_to,actor_id,request_id,request,publisher_id,publish_request_id)
        VALUES('{catalog}','cv_scale',1,'published',1,'{scale_rev}','{ref_cat}','{ref_rev}','test_utc_every_day','16:00','2020-01-01','2022-01-01','{actor}','{uuid4()}','{{}}','{actor}','{uuid4()}');
        INSERT INTO presentation.close_session_listings VALUES('{catalog}','cv_scale',1,1,'Synthetic scale close',true,pg_current_xact_id());
        SET LOCAL session_replication_role = replica;
        INSERT INTO market_data.observations(catalog_id,id,definition_revision_id,series_id,reference_catalog_id,reference_revision_id,source_code,source_event_id,source_revision_id,role,publication_state,observed_at,received_at,value,corrects_id)
        SELECT '{catalog}', md5('cv_obs_'||d||'_'||n)::uuid, '{scale_rev}', md5('cv_series_'||n)::uuid, '{ref_cat}', '{ref_rev}',
               '{sample["source_code"]}', 'cv_ev_'||d||'_'||n, '1', '{sample["role"]}', '{sample["publication_state"]}',
               (DATE '2020-06-01' + d) + TIME '16:00' AT TIME ZONE 'UTC',
               (DATE '2020-06-01' + d) + TIME '16:01' AT TIME ZONE 'UTC',
               {sample["value"]}, NULL
        FROM generate_series(0,{n_closes - 1}) d CROSS JOIN generate_series(1,{n_series}) n;
        INSERT INTO market_data.knowledge_events(catalog_id,event_order,revision_id,observation_id,publication_xid)
        SELECT '{catalog}', {base_event} + d * {n_series} + n, '{scale_rev}', md5('cv_obs_'||d||'_'||n)::uuid, pg_current_xact_id()
        FROM generate_series(0,{n_closes - 1}) d CROSS JOIN generate_series(1,{n_series}) n;
        INSERT INTO market_data.market_knowledge_receipts(catalog_id,event_order,publication_xid,known_from)
        SELECT '{catalog}', {base_event} + d * {n_series} + n, pg_current_xact_id(), clock_timestamp() - interval '1 minute'
        FROM generate_series(0,{n_closes - 1}) d CROSS JOIN generate_series(1,{n_series}) n;
        UPDATE market_data.knowledge_clocks SET market_certified_head = {base_event + n_closes * n_series} WHERE catalog_id='{catalog}';
        INSERT INTO market_data.market_closes(catalog_id,id,definition_revision_id,reference_catalog_id,reference_revision_id,name,at,kind,actor_id,request_id,request,publication_order,publication_xid,session_code,session_version,business_date)
        SELECT '{catalog}', md5('cv_close_'||d)::uuid, '{scale_rev}', '{ref_cat}', '{ref_rev}', 'Scale close '||d,
               (DATE '2020-06-01' + d) + TIME '16:00' AT TIME ZONE 'UTC', 'retained_input', '{actor}', md5('cv_req_'||d)::uuid, '{{}}',
               {base_close_ord} + d + 1, pg_current_xact_id(), 'cv_scale', 1, DATE '2020-06-01' + d
        FROM generate_series(0,{n_closes - 1}) d;
        INSERT INTO market_data.market_close_sources(catalog_id,close_id,definition_revision_id,reference_catalog_id,reference_revision_id)
        SELECT '{catalog}', md5('cv_close_'||d)::uuid, '{scale_rev}', '{ref_cat}', '{ref_rev}'
        FROM generate_series(0,{n_closes - 1}) d;
        INSERT INTO market_data.market_close_receipts(catalog_id,publication_order,publication_xid,known_from)
        SELECT '{catalog}', {base_close_ord} + d + 1, pg_current_xact_id(), clock_timestamp() - interval '1 minute'
        FROM generate_series(0,{n_closes - 1}) d;
        INSERT INTO market_data.market_close_pins(catalog_id,close_id,definition_revision_id,series_id,observation_id,input_use)
        SELECT '{catalog}', md5('cv_close_'||d)::uuid, '{scale_rev}', md5('cv_series_'||n)::uuid, md5('cv_obs_'||d||'_'||n)::uuid, 'variable'
        FROM generate_series(0,{n_closes - 1}) d CROSS JOIN generate_series(1,{n_series}) n;
        SET LOCAL session_replication_role = origin;
        COMMIT;
    """)
    query("VACUUM ANALYZE;")

    ctx_all = capture_ctx("2020-12-18")

    # 3. Exact equivalence: read_market_close_headers vs native RLS in current and historical modes (including limits 0, 1, 10, 128).
    def native_headers(ctx: dict[str, object] | None, limit: int) -> str:
        """Query close headers directly via market_data.market_closes RLS as an oracle."""
        tok = issue()
        b = bind_sql(ctx) if ctx else ""
        return query(f"""
            SET SESSION AUTHORIZATION preview_runtime;BEGIN;SELECT security.use_context('{tok}');{b}
            SELECT coalesce(jsonb_agg(row_to_json(t)),'[]'::jsonb)::text FROM(
              SELECT id,name,at,session_code,session_version,business_date,
                     security.close_in_force(catalog_id,session_code,business_date) in_force
              FROM market_data.market_closes
              WHERE catalog_id='{catalog}' AND security.close_session_is_listed(catalog_id,session_code)
              ORDER BY at DESC,id DESC LIMIT {limit + 1}
            )t;ROLLBACK;
        """).splitlines()[-1]

    def fast_headers(ctx: dict[str, object] | None, limit: int) -> str:
        """Query close headers via security.read_market_close_headers."""
        tok = issue()
        b = bind_sql(ctx) if ctx else ""
        ctx_arg = f"'{ctx['id']}'::uuid" if ctx else "NULL"
        return query(f"""
            SET SESSION AUTHORIZATION preview_runtime;BEGIN;SELECT security.use_context('{tok}');{b}
            SELECT coalesce(jsonb_agg(row_to_json(t)),'[]'::jsonb)::text FROM security.read_market_close_headers('{catalog}',{ctx_arg},{limit}) t;ROLLBACK;
        """).splitlines()[-1]

    for limit in (0, 1, 10, 128):
        check(
            f"current headers match native RLS (limit={limit})",
            fast_headers(None, limit) == native_headers(None, limit),
        )
    for limit in (0, 1, 10, 128):
        check(
            f"historical headers match native RLS (limit={limit})",
            fast_headers(ctx_all, limit) == native_headers(ctx_all, limit),
        )

    # Historical cutoff in middle of cv_scale (business_date <= 2020-07-15) excludes later dates cleanly!
    ctx_mid = capture_ctx("2020-07-15")
    mid_fast = json.loads(fast_headers(ctx_mid, 128))
    mid_native = json.loads(native_headers(ctx_mid, 128))
    check(
        "mid-window historical headers match native RLS and exclude future closes",
        mid_fast == mid_native
        and len(mid_fast) == 45
        and all(r["business_date"] <= "2020-07-15" for r in mid_fast),
        len(mid_fast),
    )

    # 4. All 9 replica faults must flip scalar, 1-close batch, >8-close batch, AND drop from read_market_close_headers!
    # Pick a close in cv_scale so both small-batch and large-batch (>8 closes) cover it.
    target_close = query(
        f"SELECT id FROM market_data.market_closes WHERE catalog_id='{catalog}' AND session_code='cv_scale' "
        "ORDER BY business_date DESC LIMIT 1;"
    )
    ten_closes_sql = query(
        "SELECT 'ARRAY['||string_agg(quote_literal(id)||'::uuid',',')||']' "
        f"FROM (SELECT id FROM market_data.market_closes WHERE catalog_id='{catalog}' AND session_code='cv_scale' "
        "ORDER BY business_date DESC LIMIT 10) t;"
    )
    selected_pin = json.loads(
        query(f"""
        SELECT jsonb_build_object('observation',p.observation_id,'definition',p.definition_revision_id,'event',e.event_order)
        FROM market_data.market_close_pins p
        JOIN market_data.knowledge_events e ON(e.catalog_id,e.observation_id)=(p.catalog_id,p.observation_id)
        WHERE(p.catalog_id,p.close_id)=('{catalog}','{target_close}') ORDER BY e.event_order DESC LIMIT 1;
    """)
    )
    obs_id = selected_pin["observation"]
    rev_id = selected_pin["definition"]
    ev_ord = int(selected_pin["event"])
    instant = f"'{ctx_all['known_at']}'::timestamptz"
    next_day = "((DATE '2020-12-18'+1)::timestamp AT TIME ZONE 'UTC')"
    receipt = f"catalog_id='{catalog}' AND event_order={ev_ord}"
    faults = {
        "missing pin event": f"DELETE FROM market_data.knowledge_events WHERE {receipt};",
        "missing pin receipt": f"DELETE FROM market_data.market_knowledge_receipts WHERE {receipt};",
        "mismatched publication_xid": f"UPDATE market_data.market_knowledge_receipts SET publication_xid=pg_current_xact_id() WHERE {receipt};",
        "pin outside certified prefix": (
            f"UPDATE security.request_contexts q SET read_sources=ARRAY(SELECT jsonb_populate_record("
            f"NULL::security.operation_read_coordinates,to_jsonb(s)||jsonb_build_object('market_prefix',{ev_ord - 1})) "
            "FROM unnest(q.read_sources) s) WHERE backend_pid=pg_backend_pid() AND transaction_id=pg_current_xact_id_if_assigned();"
        ),
        "later-known pin": f"UPDATE market_data.market_knowledge_receipts SET known_from={instant}+interval '1 second' WHERE {receipt};",
        "observation at next-day equality": (
            f"UPDATE market_data.observations SET observed_at={next_day},received_at=greatest(received_at,{next_day}) "
            f"WHERE(catalog_id,id)=('{catalog}','{obs_id}');"
        ),
        "ineffective definition": f"UPDATE market_data.revision_periods SET effective_to=DATE '2020-12-18' WHERE(catalog_id,revision_id)=('{catalog}','{rev_id}');",
        "later-known close": (
            f"UPDATE market_data.market_close_receipts SET known_from={instant}+interval '1 second' "
            f"WHERE(catalog_id,publication_order) IN(SELECT catalog_id,publication_order FROM market_data.market_closes WHERE(catalog_id,id)=('{catalog}','{target_close}'));"
        ),
        "wrong bound catalog": (
            "UPDATE security.request_contexts SET market_catalog_id='ffffffff-ffff-ffff-ffff-ffffffffffff' "
            "WHERE backend_pid=pg_backend_pid() AND transaction_id=pg_current_xact_id_if_assigned();"
        ),
    }
    # Helper owned by openetrm_security_owner to invoke private market_close_batch_visible as runtime for parity verification.
    query("""
        CREATE FUNCTION public.synthetic_cv_batch(c uuid, ids uuid[]) RETURNS boolean
        LANGUAGE sql VOLATILE SECURITY DEFINER SET search_path=pg_catalog AS $$
          SELECT security.market_close_batch_visible(c, ids);
        $$;
        ALTER FUNCTION public.synthetic_cv_batch(uuid,uuid[]) OWNER TO openetrm_security_owner;
        GRANT EXECUTE ON FUNCTION public.synthetic_cv_batch(uuid,uuid[]) TO openetrm_runtime;
    """)
    try:
        for fname, fsql in faults.items():
            tok = issue()
            header_after = (
                f"DO $$BEGIN PERFORM * FROM security.read_market_close_headers('{catalog}','{ctx_all['id']}'::uuid,128); "
                "RAISE EXCEPTION 'missed'; EXCEPTION WHEN insufficient_privilege THEN NULL; END$$; SELECT 'refused';"
                if fname == "wrong bound catalog"
                else f"SELECT EXISTS(SELECT 1 FROM security.read_market_close_headers('{catalog}','{ctx_all['id']}'::uuid,128) WHERE id='{target_close}');"
            )
            res = query(f"""
                BEGIN;
                SET LOCAL SESSION AUTHORIZATION preview_runtime;
                SELECT security.use_context('{tok}');
                {bind_sql(ctx_all)}
                SELECT security.market_close_visible('{catalog}','{target_close}');
                SELECT public.synthetic_cv_batch('{catalog}',ARRAY['{target_close}'::uuid]);
                SELECT public.synthetic_cv_batch('{catalog}',{ten_closes_sql});
                SELECT EXISTS(SELECT 1 FROM security.read_market_close_headers('{catalog}','{ctx_all["id"]}'::uuid,128) WHERE id='{target_close}');
                RESET SESSION AUTHORIZATION;
                SET LOCAL session_replication_role=replica;
                {fsql}
                SET LOCAL session_replication_role=origin;
                SET LOCAL SESSION AUTHORIZATION preview_runtime;
                SELECT security.market_close_visible('{catalog}','{target_close}');
                SELECT public.synthetic_cv_batch('{catalog}',ARRAY['{target_close}'::uuid]);
                SELECT public.synthetic_cv_batch('{catalog}',{ten_closes_sql});
                {header_after}
                ROLLBACK;
            """).splitlines()
            expected_before = ["t", "t", "t", "t"]
            expected_after = [
                "f",
                "f",
                "f",
                "refused" if fname == "wrong bound catalog" else "f",
            ]
            check(
                f"replica fault ({fname}) flips scalar, small-batch, large-batch and headers",
                res[-8:] == expected_before + expected_after,
                res[-8:],
            )

        # Fallback promotion check: hiding one close in top 5 promotes the 6th visible close so limit=5 still returns 6 rows!
        tok = issue()
        promoted = query(f"""
            BEGIN;
            SET LOCAL session_replication_role=replica;
            DELETE FROM market_data.market_knowledge_receipts WHERE {receipt};
            SET LOCAL session_replication_role=origin;
            SET LOCAL SESSION AUTHORIZATION preview_runtime;
            SELECT security.use_context('{tok}');
            {bind_sql(ctx_all)}
            SELECT (SELECT coalesce(jsonb_agg(row_to_json(t)),'[]'::jsonb) FROM security.read_market_close_headers('{catalog}','{ctx_all["id"]}'::uuid,5) t)
                 = (SELECT coalesce(jsonb_agg(row_to_json(n)),'[]'::jsonb) FROM (
                     SELECT id,name,at,session_code,session_version,business_date,security.close_in_force(catalog_id,session_code,business_date) in_force
                     FROM market_data.market_closes WHERE catalog_id='{catalog}' AND security.close_session_is_listed(catalog_id,session_code)
                     ORDER BY at DESC,id DESC LIMIT 6) n);
            ROLLBACK;
        """).splitlines()[-1]
        check(
            "fallback path promotes next visible close identically to RLS when one top candidate is hidden",
            promoted == "t",
            promoted,
        )

        # 5. Scalar drift fallback on batch_visible, batch_authority, and read_market_close_headers.
        scalar_def = query(
            "SELECT pg_get_functiondef('security.market_close_visible(uuid,uuid)'::regprocedure);"
        )
        assert scalar_def.count("\nBEGIN\n") == 1
        patched_scalar = scalar_def.replace(
            "\nBEGIN\n",
            f"\nBEGIN\n IF close_id='{target_close}'::uuid THEN RETURN false;END IF;\n",
            1,
        )
        tok = issue()
        drift = query(f"""
            BEGIN;
            {patched_scalar};
            SET LOCAL SESSION AUTHORIZATION preview_runtime;
            SELECT security.use_context('{tok}');
            {bind_sql(ctx_all)}
            SELECT public.synthetic_cv_batch('{catalog}',{ten_closes_sql});
            SELECT EXISTS(SELECT 1 FROM security.read_market_close_headers('{catalog}','{ctx_all["id"]}'::uuid,128) WHERE id='{target_close}');
            ROLLBACK;
        """).splitlines()[-2:]
        check(
            "scalar drift immediately falls back in batch_visible and read_market_close_headers",
            drift == ["f", "f"],
            drift,
        )

        # Drifted scalar returning NULL is treated as invisible, and empty/NULL/duplicate arrays are still refused.
        null_scalar = scalar_def.replace("\nBEGIN\n", "\nBEGIN\n RETURN NULL;\n", 1)
        tok = issue()
        drift_edge = query(f"""
            BEGIN;
            {null_scalar};
            SET LOCAL SESSION AUTHORIZATION preview_runtime;
            SELECT security.use_context('{tok}');
            {bind_sql(ctx_all)}
            SELECT public.synthetic_cv_batch('{catalog}',ARRAY['{target_close}'::uuid]);
            SELECT public.synthetic_cv_batch('{catalog}',ARRAY[]::uuid[]);
            SELECT public.synthetic_cv_batch('{catalog}',ARRAY['{target_close}'::uuid,NULL::uuid]);
            SELECT public.synthetic_cv_batch('{catalog}',ARRAY['{target_close}'::uuid,'{target_close}'::uuid]);
            ROLLBACK;
        """).splitlines()[-4:]
        check(
            "drifted scalar treats NULL as invisible and rejects empty/NULL/duplicate arrays",
            drift_edge == ["f", "f", "f", "f"],
            drift_edge,
        )

        # Hidden/future session isolation: close_session_is_listed must NEVER be called for sessions with zero visible closes
        # (both fast path and fallback path, and at max_count=0).
        listed_def = query(
            "SELECT pg_get_functiondef('security.close_session_is_listed(uuid,text)'::regprocedure);"
        )
        assert listed_def.count("\nBEGIN\n") == 1
        trap_listed = listed_def.replace(
            "\nBEGIN\n",
            "\nBEGIN\n IF $2='cv_hidden_future' THEN RAISE EXCEPTION 'hidden_session_listed_probed';END IF;\n",
            1,
        )
        hidden_close = str(uuid4())
        tok_fast = issue()
        tok_fb = issue()
        ctx_empty = capture_ctx("2020-01-01")
        tok_empty = issue()
        r_hidden = query_raw(f"""
            BEGIN;
            INSERT INTO market_data.close_sessions VALUES('{catalog}','cv_hidden_future','Hidden future close');
            INSERT INTO market_data.close_session_versions(catalog_id,code,version,state,generation,definition_revision_id,reference_catalog_id,reference_revision_id,calendar_code,cutoff_local,effective_from,effective_to,actor_id,request_id,request,publisher_id,publish_request_id)
            VALUES('{catalog}','cv_hidden_future',1,'published',1,'{scale_rev}','{ref_cat}','{ref_rev}','test_utc_every_day','16:00','2020-01-01','2022-01-01','{actor}','{uuid4()}','{{}}','{actor}','{uuid4()}');
            SET LOCAL session_replication_role = replica;
            INSERT INTO market_data.market_closes(catalog_id,id,definition_revision_id,reference_catalog_id,reference_revision_id,name,at,kind,actor_id,request_id,request,publication_order,publication_xid,session_code,session_version,business_date)
            VALUES('{catalog}','{hidden_close}','{scale_rev}','{ref_cat}','{ref_rev}','Future close','2021-06-01T16:00:00Z','retained_input','{actor}','{uuid4()}','{{}}',{base_close_ord + n_closes + 10},pg_current_xact_id(),'cv_hidden_future',1,'2021-06-01');
            INSERT INTO market_data.market_close_sources(catalog_id,close_id,definition_revision_id,reference_catalog_id,reference_revision_id)
            VALUES('{catalog}','{hidden_close}','{scale_rev}','{ref_cat}','{ref_rev}');
            INSERT INTO market_data.market_close_receipts(catalog_id,publication_order,publication_xid,known_from)
            VALUES('{catalog}',{base_close_ord + n_closes + 10},pg_current_xact_id(),clock_timestamp() - interval '1 minute');
            SET LOCAL session_replication_role = origin;
            {trap_listed};
            -- Fast path at 2020-12-18 (cv_hidden_future is future -> invisible)
            SAVEPOINT sp_fast;
            SET LOCAL SESSION AUTHORIZATION preview_runtime;
            SELECT security.use_context('{tok_fast}');
            {bind_sql(ctx_all)}
            SELECT count(*) FROM security.read_market_close_headers('{catalog}','{ctx_all["id"]}'::uuid,128);
            ROLLBACK TO SAVEPOINT sp_fast;
            -- Empty visible set at 2020-01-01 (max_count=0 and 10)
            SAVEPOINT sp_empty;
            SET LOCAL SESSION AUTHORIZATION preview_runtime;
            SELECT security.use_context('{tok_empty}');
            {bind_sql(ctx_empty)}
            SELECT count(*) FROM security.read_market_close_headers('{catalog}','{ctx_empty["id"]}'::uuid,0);
            SELECT count(*) FROM security.read_market_close_headers('{catalog}','{ctx_empty["id"]}'::uuid,10);
            ROLLBACK TO SAVEPOINT sp_empty;
            -- Fallback path: hide one top close so read_market_close_headers enters CASE fallback
            SET LOCAL session_replication_role = replica;
            DELETE FROM market_data.market_knowledge_receipts WHERE {receipt};
            SET LOCAL session_replication_role = origin;
            SET LOCAL SESSION AUTHORIZATION preview_runtime;
            SELECT security.use_context('{tok_fb}');
            {bind_sql(ctx_all)}
            SELECT count(*) FROM security.read_market_close_headers('{catalog}','{ctx_all["id"]}'::uuid,5);
            ROLLBACK;
        """)
        check(
            "read_market_close_headers never calls close_session_is_listed on hidden/future sessions (fast, empty, fallback)",
            r_hidden.returncode == 0,
            r_hidden.stderr,
        )

        # 6. Refusal checks: malformed inputs (22023), wrong context / missing authority / RLS tamper / SELECT revoke (42501).
        for bad_label, bad_call in [
            ("NULL catalog", "security.read_market_close_headers(NULL,NULL,10)"),
            (
                "NULL max_count",
                f"security.read_market_close_headers('{catalog}',NULL,NULL)",
            ),
            (
                "negative max_count",
                f"security.read_market_close_headers('{catalog}',NULL,-1)",
            ),
            (
                "max_count > 128",
                f"security.read_market_close_headers('{catalog}',NULL,129)",
            ),
        ]:
            tok = issue()
            r = query_raw(
                f"SET SESSION AUTHORIZATION preview_runtime;BEGIN;SELECT security.use_context('{tok}');SELECT * FROM {bad_call};ROLLBACK;"
            )
            check(
                f"malformed input refused ({bad_label})",
                r.returncode != 0 and "ERROR:" in r.stderr,
                r.stderr,
            )
            code = query_raw(
                f"SET SESSION AUTHORIZATION preview_runtime;BEGIN;SELECT security.use_context('{tok}');"
                f"DO $$BEGIN PERFORM * FROM {bad_call};RAISE EXCEPTION 'missed';EXCEPTION WHEN invalid_parameter_value THEN NULL;END$$;ROLLBACK;"
            )
            check(
                f"malformed input SQLSTATE=22023 ({bad_label})",
                code.returncode == 0,
                code.stderr,
            )

        for ref_label, setup_sql, ctx_arg, bind_s, subj in [
            (
                "wrong expected_context",
                "",
                f"'{uuid4()}'::uuid",
                bind_sql(ctx_all),
                "viewer",
            ),
            (
                "context bound but expected_context NULL",
                "",
                "NULL",
                bind_sql(ctx_all),
                "viewer",
            ),
            ("no ReadMarketData role", "", "NULL", "", "admin"),
            (
                "revoked market_catalog_scopes",
                f"DELETE FROM security.market_catalog_scopes WHERE catalog_id='{catalog}';",
                "NULL",
                "",
                "viewer",
            ),
            (
                "revoked SELECT on market_closes",
                "REVOKE SELECT ON market_data.market_closes FROM openetrm_runtime;",
                "NULL",
                "",
                "viewer",
            ),
            (
                "added RESTRICTIVE RLS policy on market_closes",
                "CREATE POLICY synthetic_restrict ON market_data.market_closes AS RESTRICTIVE FOR SELECT TO openetrm_runtime USING(false);",
                "NULL",
                "",
                "viewer",
            ),
        ]:
            tok = issue(subj)
            r = query_raw(f"""
                BEGIN;
                {setup_sql}
                SET LOCAL SESSION AUTHORIZATION preview_runtime;
                SELECT security.use_context('{tok}');
                {bind_s}
                DO $$BEGIN
                  PERFORM * FROM security.read_market_close_headers('{catalog}',{ctx_arg},10);
                  RAISE EXCEPTION 'unexpected_allow';
                EXCEPTION WHEN insufficient_privilege THEN NULL;
                END$$;
                ROLLBACK;
            """)
            check(f"refused with 42501 ({ref_label})", r.returncode == 0, r.stderr)

        # 7. Prepublished later-starting grant cannot extend read_market_close_headers or read_market_close_parts past initial until_at.
        principal = "(SELECT principal_id FROM security.identity_bindings WHERE issuer='https://preview.invalid' AND subject='viewer')"
        for fn_label, sig, call_sql in [
            (
                "read_market_close_headers",
                "security.close_in_force(uuid,text,date)",
                f"security.read_market_close_headers('{catalog}','{ctx_all['id']}'::uuid,5)",
            ),
            (
                "read_market_close_parts",
                "security.market_close_batch_visible(uuid,uuid[])",
                f"security.read_market_close_parts('{catalog}',ARRAY['{target_close}'::uuid],'{ctx_all['id']}'::uuid)",
            ),
        ]:
            orig_fn = query(f"SELECT pg_get_functiondef('{sig}'::regprocedure);")
            assert orig_fn.count("\nBEGIN\n") == 1
            sleep_fn = orig_fn.replace(
                "\nBEGIN\n",
                "\nBEGIN\n IF current_setting('openetrm.cv_slept',true) IS DISTINCT FROM '1' THEN PERFORM set_config('openetrm.cv_slept','1',true); PERFORM pg_sleep(2.3); END IF;\n",
                1,
            )
            actual = query(f"""
                BEGIN;
                {sleep_fn};
                UPDATE security.role_grants SET granted_to=clock_timestamp()+interval '2 seconds' WHERE principal_id={principal} AND NOT revoked;
                INSERT INTO security.role_grants SELECT gen_random_uuid(),principal_id,role_id,tenant_id,workspace_id,granted_to-interval '1 second','9999-12-31',false FROM security.role_grants WHERE principal_id={principal} AND NOT revoked;
                CREATE TEMP TABLE cv_tok(token uuid);
                GRANT SELECT,INSERT ON cv_tok TO preview_authenticator,preview_runtime;
                SET SESSION AUTHORIZATION preview_authenticator;
                INSERT INTO cv_tok SELECT security.issue_context('https://preview.invalid','viewer','human_interactive','{tenant}','{workspace}',NULL,'preview_runtime',60);
                SET SESSION AUTHORIZATION preview_runtime;
                SELECT security.use_context((SELECT token FROM cv_tok));
                {bind_sql(ctx_all)}
                DO $$DECLARE denied boolean=false;until_at timestamptz=security.authority_until('ReadMarketData');BEGIN
                  IF until_at IS NULL OR clock_timestamp()>=until_at OR until_at>clock_timestamp()+interval '3 seconds' THEN RAISE EXCEPTION 'bad_initial_grant';END IF;
                  BEGIN PERFORM * FROM {call_sql}; EXCEPTION WHEN insufficient_privilege THEN denied=true; END;
                  IF clock_timestamp()<until_at OR security.market_access('{catalog}','ReadMarketData') IS NOT TRUE THEN RAISE EXCEPTION 'successor_not_live';END IF;
                  PERFORM set_config('openetrm.cv_denied',denied::text,true);
                END$$;
                SELECT current_setting('openetrm.cv_denied');
                ROLLBACK;
            """).splitlines()[-1]
            check(
                f"{fn_label} refuses expiry despite prepublished later-starting grant",
                actual == "true",
                actual,
            )

        # 8. Scale timing & plan verification: 121 closes x 1,000 pins = 121,000 pins at work_mem=4MB!
        tok = issue()
        t0 = time.monotonic()
        rows_json = query(f"""
            SET SESSION AUTHORIZATION preview_runtime;BEGIN;SELECT security.use_context('{tok}');
            {bind_sql(ctx_all)}
            SELECT count(*) FROM security.read_market_close_headers('{catalog}','{ctx_all["id"]}'::uuid,128);
            ROLLBACK;
        """).splitlines()[-1]
        dt_hist_headers = time.monotonic() - t0
        check(
            f"scale historical read_market_close_headers (121+ closes, 121k pins, work_mem=4MB) bounded ({dt_hist_headers:.3f}s < 3.0s)",
            int(rows_json) >= 121 and dt_hist_headers < 3.0,
            (rows_json, dt_hist_headers),
        )

        tok = issue()
        t0 = time.monotonic()
        vis_one = query(f"""
            SET SESSION AUTHORIZATION preview_runtime;BEGIN;SELECT security.use_context('{tok}');
            {bind_sql(ctx_all)}
            SELECT security.market_close_visible('{catalog}','{target_close}');
            ROLLBACK;
        """).splitlines()[-1]
        dt_one = time.monotonic() - t0
        check(
            f"scale single-close market_close_visible (1k pins) fast ({dt_one:.3f}s < 0.5s)",
            vis_one == "t" and dt_one < 0.5,
            (vis_one, dt_one),
        )

        tok = issue()
        t0 = time.monotonic()
        cur_rows = query(f"""
            SET SESSION AUTHORIZATION preview_runtime;BEGIN;SELECT security.use_context('{tok}');
            SELECT count(*) FROM security.read_market_close_headers('{catalog}',NULL,128);
            ROLLBACK;
        """).splitlines()[-1]
        dt_cur = time.monotonic() - t0
        check(
            f"scale current read_market_close_headers (121+ closes) fast ({dt_cur:.3f}s < 0.5s)",
            int(cur_rows) >= 121 and dt_cur < 0.5,
            (cur_rows, dt_cur),
        )

        # 9. Noise-row independence: adding 150,000 unrelated observations/knowledge_events/receipts causes ZERO seq_scan
        # on knowledge_events or market_knowledge_receipts and keeps historical read_market_close_headers bounded.
        noise_base = int(
            query(
                f"SELECT max(event_order) FROM market_data.knowledge_events WHERE catalog_id='{catalog}';"
            )
        )
        noise_count = 150000
        query(f"""
            BEGIN;
            SET LOCAL session_replication_role = replica;
            INSERT INTO market_data.observations(catalog_id,id,definition_revision_id,series_id,reference_catalog_id,reference_revision_id,source_code,source_event_id,source_revision_id,role,publication_state,observed_at,received_at,value,corrects_id)
            SELECT '{catalog}', md5('cv_noise_'||g)::uuid, '{scale_rev}', md5('cv_series_'||((g - 1) % {n_series} + 1))::uuid, '{ref_cat}', '{ref_rev}',
                   '{sample["source_code"]}', 'cv_noise_ev_'||g, '1', '{sample["role"]}', '{sample["publication_state"]}',
                   (DATE '2020-02-01' + (g % 90)) + TIME '12:00' AT TIME ZONE 'UTC',
                   (DATE '2020-02-01' + (g % 90)) + TIME '12:01' AT TIME ZONE 'UTC',
                   {sample["value"]}, NULL
            FROM generate_series(1,{noise_count}) g;
            INSERT INTO market_data.knowledge_events(catalog_id,event_order,revision_id,observation_id,publication_xid)
            SELECT '{catalog}', {noise_base} + g, '{scale_rev}', md5('cv_noise_'||g)::uuid, pg_current_xact_id()
            FROM generate_series(1,{noise_count}) g;
            INSERT INTO market_data.market_knowledge_receipts(catalog_id,event_order,publication_xid,known_from)
            SELECT '{catalog}', {noise_base} + g, pg_current_xact_id(), clock_timestamp() - interval '1 minute'
            FROM generate_series(1,{noise_count}) g;
            UPDATE market_data.knowledge_clocks SET market_certified_head = {noise_base + noise_count} WHERE catalog_id='{catalog}';
            SET LOCAL session_replication_role = origin;
            COMMIT;
        """)
        query("VACUUM ANALYZE;")
        ctx_noise = capture_ctx("2020-12-18")

        def seq_scans() -> dict[str, int]:
            """Read current sequential-scan counts for market_data visibility tables."""
            query("SELECT pg_stat_force_next_flush();")
            rows = query(
                "SELECT relname||':'||seq_scan FROM pg_stat_user_tables "
                "WHERE schemaname='market_data' AND relname IN ('knowledge_events','market_knowledge_receipts','observations') "
                "ORDER BY relname;"
            ).splitlines()
            return {name: int(count) for name, count in (r.split(":") for r in rows)}

        before_scans = seq_scans()
        tok = issue()
        t0 = time.monotonic()
        noise_rows = query(f"""
            SET SESSION AUTHORIZATION preview_runtime;BEGIN;SELECT security.use_context('{tok}');
            {bind_sql(ctx_noise)}
            SELECT 'ROWS|'||count(*)::text FROM security.read_market_close_headers('{catalog}','{ctx_noise["id"]}'::uuid,128);
            SELECT security.finish_operation_read();
            COMMIT;
        """)
        noise_count_out = next(
            line.split("|", 1)[1]
            for line in noise_rows.splitlines()
            if line.startswith("ROWS|")
        )
        dt_noise = time.monotonic() - t0
        after_scans = seq_scans()
        delta_scans = {k: after_scans[k] - before_scans[k] for k in before_scans}
        check(
            f"noise-row independence (121k pins + 150k unrelated history, work_mem=4MB): bounded ({dt_noise:.3f}s < 3.5s) and zero seq_scans ({delta_scans})",
            int(noise_count_out) >= 121
            and dt_noise < 3.5
            and all(v == 0 for v in delta_scans.values()),
            (noise_count_out, dt_noise, delta_scans),
        )
    finally:
        query("DROP FUNCTION IF EXISTS public.synthetic_cv_batch(uuid,uuid[]);")
finally:
    if startup_attempted:
        subprocess.run(
            [str(PG / "pg_ctl"), "-D", str(data), "-m", "immediate", "stop"],
            check=False,
            capture_output=True,
            env=env,
        )
    shutil.rmtree(owned, ignore_errors=True)
