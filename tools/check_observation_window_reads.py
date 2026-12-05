"""Native PostgreSQL 19 qualification for scoped observation-window reads.

Covers migration ``0481_observation_window_reads.sql``.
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
MIGRATION = "0481_observation_window_reads.sql"

GUARDED_FUNCTIONS = (
    "security.read_observation_pins(uuid,uuid,uuid[])",
    "security.authority_until(text)",
    "security.exact_observation_policy()",
)

parser = argparse.ArgumentParser(
    description="Qualify 0481 scoped observation-window reads."
)
parser.add_argument("--pg-bin", type=Path, required=True)
PG = parser.parse_args().pg_bin.resolve()
sys.path.insert(0, str(SOURCE / "tools"))
from assistant_context import check_guard, migration_body
from preview_fixture import fixture as baseline
from seed_fixture_market import load_market

env = {k: v for k, v in os.environ.items() if not k.startswith("PG")}
env["PGTZ"] = "UTC"
owned = Path(tempfile.mkdtemp(prefix="openetrm-obs-windows-", dir="/tmp")).resolve()
data = owned / "data"
port = "55478"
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


def query_raw(sql: str, timeout: int = 60) -> subprocess.CompletedProcess[str]:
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


def query(sql: str, timeout: int = 60) -> str:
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
    """Verify migration 0481 rejects an unexpected database precondition."""
    r = query_raw(f"BEGIN;{mutation}\n{body}\nROLLBACK;")
    assert r.returncode != 0 and "observation_window_upgrade" in r.stderr, (
        f"{label}: rc={r.returncode} stderr={r.stderr!r}"
    )
    print("PASS migration 0481 refuses " + label, flush=True)


def sql_str(text: object) -> str:
    """Quote a value as a PostgreSQL single-quoted string literal."""
    return "'" + str(text).replace("'", "''") + "'"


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
    # autovacuum=off ensures tuple-work bounds hold on never-analyzed tables too.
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

    # 1. Upgrade guards: config/body, ACL, owner, attributes, missing helper and RLS policy tamper.
    sql_0481 = target_path.read_text()
    body_0481 = migration_body(sql_0481)
    check_guard(
        query,
        sql_0481,
        "0481",
        "observation_window_upgrade",
        [
            (f"ALTER FUNCTION {sig} SET work_mem='64kB';", sig)
            for sig in GUARDED_FUNCTIONS
        ],
    )
    expect_guard_failure(
        "GRANT EXECUTE ON FUNCTION security.read_observation_pins(uuid,uuid,uuid[]) TO PUBLIC;",
        "PUBLIC execute grant on read_observation_pins",
        body_0481,
    )
    expect_guard_failure(
        "REVOKE EXECUTE ON FUNCTION security.read_observation_pins(uuid,uuid,uuid[]) FROM openetrm_risk_worker;",
        "revoked risk_worker grant",
        body_0481,
    )
    expect_guard_failure(
        "ALTER FUNCTION security.read_observation_pins(uuid,uuid,uuid[]) OWNER TO CURRENT_USER;",
        "owner drift",
        body_0481,
    )
    expect_guard_failure(
        "ALTER FUNCTION security.read_observation_pins(uuid,uuid,uuid[]) SECURITY INVOKER;",
        "SECURITY INVOKER drift",
        body_0481,
    )
    expect_guard_failure(
        "ALTER FUNCTION security.read_observation_pins(uuid,uuid,uuid[]) STRICT;",
        "STRICT attribute drift",
        body_0481,
    )
    expect_guard_failure(
        "ALTER FUNCTION security.read_observation_pins(uuid,uuid,uuid[]) STABLE;",
        "volatility drift",
        body_0481,
    )
    expect_guard_failure(
        "ALTER FUNCTION security.read_observation_pins(uuid,uuid,uuid[]) PARALLEL SAFE;",
        "parallelism drift",
        body_0481,
    )
    expect_guard_failure(
        "CREATE POLICY synthetic_window_tamper ON market_data.observations FOR SELECT TO openetrm_runtime USING(true);",
        "RLS policy tamper",
        body_0481,
    )

    query(sql_0481 + "\n" + "\n".join(p.read_text() for p in later))

    # 2. Function metadata, ACL and GUC configuration.
    meta = query("""
        SELECT p.proowner::regrole::text || '|' || coalesce(p.proacl::text,'') || '|' || p.prosecdef::text || '|' ||
               p.proisstrict::text || '|' || p.proleakproof::text || '|' || p.provolatile::text || '|' ||
               p.proparallel::text || '|' || coalesce(array_to_string(p.proconfig,','),'')
        FROM pg_proc p WHERE p.oid='security.read_observation_windows(uuid,uuid,jsonb,uuid[])'::regprocedure;
    """)
    check(
        "exact function metadata, ACL and config on read_observation_windows",
        meta
        == (
            "openetrm_security_owner|"
            "{openetrm_security_owner=X/openetrm_security_owner,openetrm_runtime=X/openetrm_security_owner,openetrm_risk_worker=X/openetrm_security_owner}|"
            "true|false|false|v|u|search_path=pg_catalog,jit=off,plan_cache_mode=force_generic_plan"
        ),
        meta,
    )
    check(
        "PUBLIC cannot execute read_observation_windows",
        query(
            "SELECT NOT has_function_privilege('public','security.read_observation_windows(uuid,uuid,jsonb,uuid[])','EXECUTE');"
        )
        == "t",
    )

    # Seed baseline synthetic market fixture
    reference, market, security_sql, manifest = baseline(SOURCE)
    query(reference)
    security_sql = load_market(query, market, security_sql, manifest)
    if security_sql.strip():
        query(security_sql)

    catalog = manifest["catalogId"]
    revision = manifest["revisionId"]
    ref_cat = manifest["referenceCatalogId"]
    ref_rev = manifest["referenceRevisionId"]
    tenant = manifest["tenantId"]
    workspace = manifest["workspaceId"]

    def issue(subject: str = "viewer", seconds: int = 120) -> str:
        """Issue a short-lived synthetic request context token for subject."""
        return query(
            "SET SESSION AUTHORIZATION preview_authenticator;"
            f"SELECT security.issue_context('https://preview.invalid',{sql_str(subject)},"
            f"'human_interactive','{tenant}','{workspace}',NULL,'preview_runtime',{seconds});"
        )

    def capture_ctx(day: str, known_at_sql: str = "NULL") -> dict[str, object]:
        """Resolve and return a historical read cut for the given effective date."""
        tok = issue()
        lines = query(
            f"SET SESSION AUTHORIZATION preview_runtime;BEGIN;SELECT security.use_context('{tok}');"
            f"SELECT 'CTX|'||row_to_json(c)::text FROM security.resolve_read_cut('{catalog}',DATE '{day}',{known_at_sql},false) c;"
            "SELECT security.finish_operation_read();COMMIT;"
        ).splitlines()
        out = json.loads(
            next(line.split("|", 1)[1] for line in lines if line.startswith("CTX|"))
        )
        out["effective_on"] = day
        return out

    def bind_ctx(ctx: dict[str, object]) -> str:
        """Build the SQL statement that binds an operation read cut."""
        return (
            f"SELECT security.bind_operation_read('{catalog}','{ctx['id']}',DATE '{ctx['effective_on']}',"
            f"'{ctx['known_at']}'::timestamptz,{ctx['known_through']},'{ctx['system_id']}',{ctx['timeline']});"
        )

    # Seed a dedicated series with multiple timestamps (including a sparse multi-year gap and a correction)
    base_obs = json.loads(
        query(
            f"SELECT row_to_json(o)::text FROM market_data.observations o "
            f"WHERE o.catalog_id='{catalog}' AND o.definition_revision_id='{revision}' ORDER BY o.observed_at,o.id LIMIT 1;"
        )
    )
    series_id = base_obs["series_id"]
    source_code = base_obs["source_code"]
    role = base_obs["role"]
    other_obs = json.loads(
        query(
            f"SELECT row_to_json(o)::text FROM market_data.observations o "
            f"WHERE o.catalog_id='{catalog}' AND o.definition_revision_id='{revision}' AND o.series_id<>'{series_id}' "
            "ORDER BY o.observed_at,o.id LIMIT 1;"
        )
    )

    # Capture an earlier historical context before appending a later correction + future observation
    early_ctx = capture_ctx("2020-12-17")
    late_corr = str(uuid4())
    later_day_obs = str(uuid4())
    query(f"""
        INSERT INTO market_data.observations
        SELECT copied.* FROM market_data.observations o
        CROSS JOIN LATERAL jsonb_populate_record(NULL::market_data.observations, to_jsonb(o) || jsonb_build_object(
            'id','{late_corr}','source_revision_id','window_corr_2','corrects_id',o.id,'received_at',clock_timestamp(),'value',o.value+1)) copied
        WHERE (o.catalog_id,o.id)=('{catalog}','{base_obs["id"]}');
        INSERT INTO market_data.observations
        SELECT copied.* FROM market_data.observations o
        CROSS JOIN LATERAL jsonb_populate_record(NULL::market_data.observations, to_jsonb(o) || jsonb_build_object(
            'id','{later_day_obs}','source_event_id','window_future_day','source_revision_id','1','corrects_id',NULL,
            'observed_at','2020-12-18T16:00:00Z','received_at',clock_timestamp())) copied
        WHERE (o.catalog_id,o.id)=('{catalog}','{base_obs["id"]}');
    """)
    late_ctx = capture_ctx("2020-12-18")

    # 3. Exact row/order equivalence against native RLS in current and historical contexts.
    def rls_oracle(
        windows: list[dict[str, str]],
        pins: list[str],
        ctx: dict[str, object] | None = None,
        rev: str = revision,
    ) -> list[dict[str, object]]:
        """Query matching observations directly through native table RLS as an oracle."""
        w_json = sql_str(json.dumps(windows))
        p_arr = "ARRAY[" + ",".join(f"'{p}'::uuid" for p in pins) + "]::uuid[]"
        bind = "" if ctx is None else bind_ctx(ctx)
        return json.loads(
            query(f"""
            SET SESSION AUTHORIZATION preview_runtime; BEGIN;
            SELECT security.use_context('{issue()}'); {bind}
            WITH requested AS MATERIALIZED(SELECT * FROM jsonb_to_recordset({w_json}::jsonb) r(series uuid,source text,role text,"from" timestamptz,"to" timestamptz)),
            selected AS(
                SELECT o.* FROM market_data.observations o
                WHERE o.catalog_id='{catalog}' AND o.definition_revision_id='{rev}'
                  AND EXISTS(SELECT 1 FROM requested r WHERE o.series_id=r.series AND o.source_code=r.source AND o.role=r.role
                             AND o.observed_at>=r."from" AND o.observed_at<=r."to")
                UNION
                SELECT * FROM market_data.observations WHERE catalog_id='{catalog}' AND definition_revision_id='{rev}' AND id=ANY({p_arr})
            )
            SELECT coalesce(jsonb_agg(to_jsonb(t) ORDER BY t.observed_at,t.received_at,t.id),'[]')::text FROM selected t;
            ROLLBACK;
        """)
        )

    def window_read(
        windows: list[dict[str, str]],
        pins: list[str],
        ctx: dict[str, object] | None = None,
        rev: str = revision,
        cat: str = catalog,
        subject: str = "viewer",
        plan_mode: str = "force_generic_plan",
    ) -> list[dict[str, object]]:
        """Query observations via security.read_observation_windows under a specific plan mode."""
        w_json = sql_str(json.dumps(windows))
        p_arr = "ARRAY[" + ",".join(f"'{p}'::uuid" for p in pins) + "]::uuid[]"
        bind = "" if ctx is None else bind_ctx(ctx)
        return json.loads(
            query(f"""
            SET SESSION AUTHORIZATION preview_runtime; BEGIN;
            SET LOCAL plan_cache_mode={plan_mode};
            SELECT security.use_context('{issue(subject)}'); {bind}
            SELECT coalesce(jsonb_agg(to_jsonb(o)),'[]')::text FROM security.read_observation_windows('{cat}','{rev}',{w_json}::jsonb,{p_arr}) o;
            DO $$BEGIN IF current_setting('plan_cache_mode')<>'{plan_mode}' THEN RAISE EXCEPTION 'plan_cache_mode leaked';END IF;END$$;
            ROLLBACK;
        """)
        )

    window_cases: list[tuple[str, list[dict[str, str]], list[str]]] = [
        (
            "single point window",
            [
                {
                    "series": series_id,
                    "source": source_code,
                    "role": role,
                    "from": base_obs["observed_at"],
                    "to": base_obs["observed_at"],
                }
            ],
            [],
        ),
        (
            "overlapping & duplicate windows",
            [
                {
                    "series": series_id,
                    "source": source_code,
                    "role": role,
                    "from": "2020-12-01T00:00:00Z",
                    "to": "2020-12-17T23:59:59+00:00",
                },
                {
                    "series": series_id,
                    "source": source_code,
                    "role": role,
                    "from": "2020-12-10T00:00:00Z",
                    "to": "2020-12-19T00:00:00Z",
                },
                {
                    "series": series_id,
                    "source": source_code,
                    "role": role,
                    "from": "2020-12-10T00:00:00Z",
                    "to": "2020-12-19T00:00:00Z",
                },
                {
                    "series": series_id,
                    "source": source_code,
                    "role": role,
                    "from": "2020-12-12T00:00:00-05:00",
                    "to": "2020-12-18T16:00:00.000000+00:00",
                },
            ],
            [other_obs["id"], other_obs["id"]],
        ),
        (
            "disjoint multi-interval windows + pins",
            [
                {
                    "series": series_id,
                    "source": source_code,
                    "role": role,
                    "from": "2020-12-01T00:00:00Z",
                    "to": "2020-12-17T23:59:59Z",
                },
                {
                    "series": series_id,
                    "source": source_code,
                    "role": role,
                    "from": "2020-12-18T16:00:00Z",
                    "to": "2020-12-18T16:00:00Z",
                },
            ],
            [other_obs["id"]],
        ),
        ("empty windows with pins", [], [base_obs["id"], other_obs["id"]]),
        ("empty windows and empty pins", [], []),
        (
            "non-matching source/role",
            [
                {
                    "series": series_id,
                    "source": "nonexistent_source",
                    "role": role,
                    "from": "2020-01-01T00:00:00Z",
                    "to": "2025-01-01T00:00:00Z",
                }
            ],
            [],
        ),
    ]
    for ctx_name, ctx in (
        ("current", None),
        ("early_historical", early_ctx),
        ("late_historical", late_ctx),
    ):
        for label, windows, pins in window_cases:
            expected = rls_oracle(windows, pins, ctx)
            for plan_mode in ("force_generic_plan", "force_custom_plan"):
                actual = window_read(windows, pins, ctx, plan_mode=plan_mode)
                check(
                    f"equivalence {ctx_name} / {label} / {plan_mode} ({len(expected)} rows)",
                    actual == expected,
                    (len(actual), len(expected)),
                )
    # Verify early_ctx excludes both late_corr and later_day_obs while late_ctx includes them.
    early_rows = window_read(
        [
            {
                "series": series_id,
                "source": source_code,
                "role": role,
                "from": "2020-12-01T00:00:00Z",
                "to": "2020-12-31T23:59:59Z",
            }
        ],
        [],
        early_ctx,
    )
    late_rows = window_read(
        [
            {
                "series": series_id,
                "source": source_code,
                "role": role,
                "from": "2020-12-01T00:00:00Z",
                "to": "2020-12-31T23:59:59Z",
            }
        ],
        [],
        late_ctx,
    )
    early_ids = {r["id"] for r in early_rows}
    late_ids = {r["id"] for r in late_rows}
    check(
        "historical cutoff excludes later correction and next-day observation",
        late_corr not in early_ids
        and later_day_obs not in early_ids
        and late_corr in late_ids
        and later_day_obs in late_ids,
        (early_ids, late_ids),
    )
    # Wrong revision returns empty
    check(
        "wrong revision returns empty",
        window_read(window_cases[0][1], [base_obs["id"]], late_ctx, rev=str(uuid4()))
        == [],
    )

    # 4. Broad-scan prohibition: replacing security.visible_observations() with a trap proves read_observation_windows never calls it.
    orig_vis = query(
        "SELECT pg_get_functiondef('security.visible_observations()'::regprocedure);"
    )
    try:
        query(
            "CREATE OR REPLACE FUNCTION security.visible_observations() RETURNS TABLE(catalog uuid,revision uuid,observation uuid) "
            "LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog AS $$BEGIN RAISE EXCEPTION 'synthetic_broad_window_scan';END$$;"
        )
        for ctx_name, ctx in (("current", None), ("late_historical", late_ctx)):
            got = window_read(window_cases[1][1], window_cases[1][2], ctx)
            check(
                f"broad-scan trap bypassed safely in {ctx_name} ({len(got)} rows)",
                len(got) >= 2,
                len(got),
            )
    finally:
        query(orig_vis)

    # 5. Authorization, policy/RLS/SELECT drift, worker claim, and malformed input refusals.
    def assert_refused(
        call_sql: str,
        code: str,
        label: str,
        preamble: str = "",
        subject: str | None = "viewer",
        bind_sql: str = "",
    ) -> None:
        """Verify that executing call_sql fails with the expected SQLSTATE."""
        use_ctx = f"SELECT security.use_context('{issue(subject)}');" if subject else ""
        sql = f"""BEGIN;{preamble}
        SET LOCAL SESSION AUTHORIZATION preview_runtime;
        {use_ctx}
        {bind_sql}
        DO $$BEGIN
          PERFORM * FROM {call_sql};
          RAISE EXCEPTION 'expected_refusal';
        EXCEPTION WHEN SQLSTATE '{code}' THEN NULL;
        END$$;
        ROLLBACK;"""
        query(sql)
        print("PASS refuses " + label, flush=True)

    valid_w = sql_str(json.dumps(window_cases[0][1])) + "::jsonb"
    valid_call = f"security.read_observation_windows('{catalog}','{revision}',{valid_w},ARRAY[]::uuid[])"
    empty_call = f"security.read_observation_windows('{catalog}','{revision}','[]'::jsonb,ARRAY[]::uuid[])"

    assert_refused(valid_call, "42501", "admin without ReadMarketData", subject="admin")
    assert_refused(
        empty_call,
        "42501",
        "admin without ReadMarketData even on empty windows/pins",
        subject="admin",
    )
    assert_refused(valid_call, "42501", "unbound request context", subject=None)
    assert_refused(
        f"security.read_observation_windows('{uuid4()}','{revision}',{valid_w},ARRAY[]::uuid[])",
        "42501",
        "unauthorized catalog",
    )

    for label, mutation in [
        (
            "permissive RLS policy addition",
            "CREATE POLICY synthetic_w_allow ON market_data.observations FOR SELECT TO openetrm_runtime USING(true);",
        ),
        (
            "restrictive RLS policy addition",
            "CREATE POLICY synthetic_w_deny ON market_data.observations AS RESTRICTIVE FOR SELECT TO openetrm_runtime USING(false);",
        ),
        (
            "disabled RLS",
            "ALTER TABLE market_data.observations DISABLE ROW LEVEL SECURITY;",
        ),
        (
            "unforced RLS",
            "ALTER TABLE market_data.observations NO FORCE ROW LEVEL SECURITY;",
        ),
        (
            "revoked SELECT privilege",
            "REVOKE SELECT ON market_data.observations FROM openetrm_runtime;",
        ),
        (
            "openetrm_risk_worker without live claim",
            "GRANT openetrm_risk_worker TO preview_runtime;",
        ),
    ]:
        assert_refused(valid_call, "42501", label, preamble=mutation)

    # Malformed inputs -> 22023
    too_many = json.dumps(
        [
            {
                "series": series_id,
                "source": source_code,
                "role": role,
                "from": "2020-12-17T00:00:00Z",
                "to": "2020-12-17T00:00:00Z",
            }
        ]
        * 16385
    )
    malformed = [
        (
            "NULL catalog",
            f"security.read_observation_windows(NULL,'{revision}',{valid_w},ARRAY[]::uuid[])",
        ),
        (
            "NULL revision",
            f"security.read_observation_windows('{catalog}',NULL,{valid_w},ARRAY[]::uuid[])",
        ),
        (
            "NULL windows",
            f"security.read_observation_windows('{catalog}','{revision}',NULL,ARRAY[]::uuid[])",
        ),
        (
            "NULL pins",
            f"security.read_observation_windows('{catalog}','{revision}',{valid_w},NULL)",
        ),
        (
            "NULL pin element",
            f"security.read_observation_windows('{catalog}','{revision}',{valid_w},ARRAY[NULL]::uuid[])",
        ),
        (
            "2-D pins array",
            f"security.read_observation_windows('{catalog}','{revision}',{valid_w},ARRAY[['{base_obs['id']}'],['{other_obs['id']}']]::uuid[])",
        ),
        (
            "non-array windows jsonb",
            f"security.read_observation_windows('{catalog}','{revision}','{{}}'::jsonb,ARRAY[]::uuid[])",
        ),
        (
            "exceeding 16,384 window cap",
            f"security.read_observation_windows('{catalog}','{revision}',{sql_str(too_many)}::jsonb,ARRAY[]::uuid[])",
        ),
        (
            "non-object window element",
            f"security.read_observation_windows('{catalog}','{revision}','[1]'::jsonb,ARRAY[]::uuid[])",
        ),
        (
            "missing required key",
            f"security.read_observation_windows('{catalog}','{revision}',{sql_str(json.dumps([{'series': series_id, 'source': source_code, 'role': role, 'from': '2020-12-17T00:00:00Z'}]))}::jsonb,ARRAY[]::uuid[])",
        ),
        (
            "extra key",
            f"security.read_observation_windows('{catalog}','{revision}',{sql_str(json.dumps([{'series': series_id, 'source': source_code, 'role': role, 'from': '2020-12-17T00:00:00Z', 'to': '2020-12-17T00:00:00Z', 'extra': 'x'}]))}::jsonb,ARRAY[]::uuid[])",
        ),
        (
            "invalid UUID series",
            f"security.read_observation_windows('{catalog}','{revision}',{sql_str(json.dumps([{'series': 'not-a-uuid', 'source': source_code, 'role': role, 'from': '2020-12-17T00:00:00Z', 'to': '2020-12-17T00:00:00Z'}]))}::jsonb,ARRAY[]::uuid[])",
        ),
        (
            "blank source",
            f"security.read_observation_windows('{catalog}','{revision}',{sql_str(json.dumps([{'series': series_id, 'source': '   ', 'role': role, 'from': '2020-12-17T00:00:00Z', 'to': '2020-12-17T00:00:00Z'}]))}::jsonb,ARRAY[]::uuid[])",
        ),
        (
            "timezone-less timestamp",
            f"security.read_observation_windows('{catalog}','{revision}',{sql_str(json.dumps([{'series': series_id, 'source': source_code, 'role': role, 'from': '2020-12-17T16:00:00', 'to': '2020-12-17T16:00:00Z'}]))}::jsonb,ARRAY[]::uuid[])",
        ),
        (
            "infinity timestamp",
            f"security.read_observation_windows('{catalog}','{revision}',{sql_str(json.dumps([{'series': series_id, 'source': source_code, 'role': role, 'from': '-infinity', 'to': 'infinity'}]))}::jsonb,ARRAY[]::uuid[])",
        ),
        (
            "invalid calendar date",
            f"security.read_observation_windows('{catalog}','{revision}',{sql_str(json.dumps([{'series': series_id, 'source': source_code, 'role': role, 'from': '2020-02-30T16:00:00Z', 'to': '2020-03-01T16:00:00Z'}]))}::jsonb,ARRAY[]::uuid[])",
        ),
        (
            "reversed bounds from > to",
            f"security.read_observation_windows('{catalog}','{revision}',{sql_str(json.dumps([{'series': series_id, 'source': source_code, 'role': role, 'from': '2020-12-18T16:00:00Z', 'to': '2020-12-17T16:00:00Z'}]))}::jsonb,ARRAY[]::uuid[])",
        ),
    ]
    for label, call_sql in malformed:
        assert_refused(call_sql, "22023", f"malformed input ({label})")

    # 6. Mid-read authority expiry AND non-extension by a prepublished later-starting grant.
    principal = "(SELECT principal_id FROM security.identity_bindings WHERE issuer='https://preview.invalid' AND subject='viewer')"
    pins_orig = query(
        "SELECT pg_get_functiondef('security.read_observation_pins(uuid,uuid,uuid[])'::regprocedure);"
    )
    assert pins_orig.count("\nBEGIN\n") == 1
    delayed_pins = pins_orig.replace(
        "\nBEGIN\n",
        "\nBEGIN\n IF cardinality(requested_pins)>0 THEN PERFORM pg_sleep(2.3);END IF;\n",
        1,
    )
    expiry_res = query(f"""
        BEGIN;
        {delayed_pins};
        UPDATE security.role_grants SET granted_to=clock_timestamp()+interval '2 seconds' WHERE principal_id={principal} AND NOT revoked;
        INSERT INTO security.role_grants SELECT gen_random_uuid(),principal_id,role_id,tenant_id,workspace_id,granted_to-interval '1 second','9999-12-31',false FROM security.role_grants WHERE principal_id={principal} AND NOT revoked;
        CREATE TEMP TABLE synth_tok(token uuid);GRANT SELECT,INSERT ON synth_tok TO preview_authenticator,preview_runtime;
        SET SESSION AUTHORIZATION preview_authenticator;
        INSERT INTO synth_tok SELECT security.issue_context('https://preview.invalid','viewer','human_interactive','{tenant}','{workspace}',NULL,'preview_runtime',60);
        SET SESSION AUTHORIZATION preview_runtime;
        SELECT security.use_context((SELECT token FROM synth_tok));
        DO $$DECLARE denied boolean=false;until_at timestamptz=security.authority_until('ReadMarketData');BEGIN
          IF until_at IS NULL OR clock_timestamp()>=until_at OR until_at>clock_timestamp()+interval '3 seconds' THEN RAISE EXCEPTION 'bad_initial_grant';END IF;
          BEGIN
            PERFORM * FROM {valid_call};
          EXCEPTION WHEN insufficient_privilege THEN denied=true;
          END;
          IF clock_timestamp()<until_at OR security.market_access('{catalog}','ReadMarketData') IS NOT TRUE THEN RAISE EXCEPTION 'successor_not_live';END IF;
          PERFORM set_config('openetrm.win_denied',denied::text,true);
        END$$;
        SELECT current_setting('openetrm.win_denied');
        ROLLBACK;
    """).splitlines()[-1]
    check(
        "prepublished later-starting grant cannot extend an in-flight observation-window read",
        expiry_res == "true",
        expiry_res,
    )

    # 7. Scale & bounded tuple-work check on never-analyzed tables (32,768 unrelated rows + 1,000-day sparse gap).
    scale_rev = str(uuid4())
    scale_src = json.loads(
        query(f"""
        SELECT row_to_json(o)::text FROM market_data.observations o
        JOIN market_data.series s ON (s.catalog_id,s.revision_id,s.id)=(o.catalog_id,o.definition_revision_id,o.series_id)
        WHERE o.catalog_id='{catalog}' AND o.definition_revision_id='{revision}' AND s.contract_id IS NULL
        ORDER BY o.observed_at,o.id LIMIT 1;
    """)
    )
    query(f"""
        INSERT INTO market_data.revisions VALUES('{catalog}','{scale_rev}','{ref_cat}','{ref_rev}','draft',0);
        INSERT INTO market_data.revision_periods VALUES('{catalog}','{scale_rev}','2015-01-01','2030-01-01');
        INSERT INTO market_data.series
        SELECT copied.* FROM market_data.series s
        CROSS JOIN generate_series(1,2) n
        CROSS JOIN LATERAL jsonb_populate_record(NULL::market_data.series, to_jsonb(s) || jsonb_build_object(
            'revision_id','{scale_rev}','id',md5('win_scale_series_'||n)::uuid,'code','win_scale_'||n)) copied
        WHERE (s.catalog_id,s.revision_id,s.id)=('{catalog}','{revision}','{scale_src["series_id"]}');
        UPDATE market_data.revisions SET state='sealed' WHERE (catalog_id,id)=('{catalog}','{scale_rev}');
    """)
    s1 = query("SELECT md5('win_scale_series_1')::uuid;")
    s2 = query("SELECT md5('win_scale_series_2')::uuid;")
    # Seed 2,000 daily observations on s1 (spanning ~5.5 years) and 32,768 unrelated observations on s2
    query(f"""
        INSERT INTO market_data.observations
        SELECT copied.* FROM market_data.observations o
        CROSS JOIN generate_series(0,1999) d
        CROSS JOIN LATERAL jsonb_populate_record(NULL::market_data.observations, to_jsonb(o) || jsonb_build_object(
            'id',md5('win_s1_'||d)::uuid,'definition_revision_id','{scale_rev}','series_id','{s1}',
            'source_event_id','win_s1_ev_'||d,'source_revision_id','1','corrects_id',NULL,
            'observed_at',(DATE '2016-01-01'+d)+TIME '16:00' AT TIME ZONE 'UTC','received_at',clock_timestamp())) copied
        WHERE (o.catalog_id,o.id)=('{catalog}','{scale_src["id"]}');
    """)
    for start in range(1, 32769, 4096):
        end = min(start + 4095, 32768)
        query(f"""
            INSERT INTO market_data.observations
            SELECT copied.* FROM market_data.observations o
            CROSS JOIN generate_series({start},{end}) n
            CROSS JOIN LATERAL jsonb_populate_record(NULL::market_data.observations, to_jsonb(o) || jsonb_build_object(
                'id',md5('win_s2_'||n)::uuid,'definition_revision_id','{scale_rev}','series_id','{s2}',
                'source_event_id','win_s2_ev_'||n,'source_revision_id','1','corrects_id',NULL,
                'observed_at',TIMESTAMPTZ '2020-06-01T16:00:00Z' + (n * interval '1 minute'),'received_at',clock_timestamp())) copied
            WHERE (o.catalog_id,o.id)=('{catalog}','{scale_src["id"]}');
        """)
    scale_ctx = capture_ctx("2025-12-31")
    # Request 2 disjoint point windows separated by 1,900 days on s1 -> must NOT scan the 1,898 rows in between OR the 32,768 rows on s2!
    sparse_windows = sql_str(
        json.dumps(
            [
                {
                    "series": s1,
                    "source": scale_src["source_code"],
                    "role": scale_src["role"],
                    "from": "2016-01-01T16:00:00Z",
                    "to": "2016-01-01T16:00:00Z",
                },
                {
                    "series": s1,
                    "source": scale_src["source_code"],
                    "role": scale_src["role"],
                    "from": "2021-03-15T16:00:00Z",
                    "to": "2021-03-15T16:00:00Z",
                },
            ]
        )
    )
    work_sql = (
        "SELECT 'WORK|'||coalesce(sum(seq_tup_read+idx_tup_fetch),0) FROM pg_stat_xact_user_tables "
        "WHERE schemaname='market_data' AND relname IN('observations','knowledge_events','market_knowledge_receipts');"
    )
    for plan_mode in ("force_generic_plan", "force_custom_plan"):
        t0 = time.monotonic()
        out = query(f"""
            SET SESSION AUTHORIZATION preview_runtime; BEGIN;
            SET LOCAL plan_cache_mode={plan_mode}; SET LOCAL statement_timeout='5s';
            SELECT security.use_context('{issue()}'); {bind_ctx(scale_ctx)}
            {work_sql}
            SELECT 'ROWS|'||count(*) FROM security.read_observation_windows('{catalog}','{scale_rev}',{sparse_windows}::jsonb,ARRAY[]::uuid[]);
            {work_sql}
            ROLLBACK;
        """).splitlines()
        elapsed = time.monotonic() - t0
        work = [int(line.split("|")[1]) for line in out if line.startswith("WORK|")]
        rows = int(next(line.split("|")[1] for line in out if line.startswith("ROWS|")))
        delta = work[1] - work[0]
        check(
            f"bounded sparse-gap tuple work ({plan_mode}): rows={rows}, tuples={delta}, elapsed={elapsed:.3f}s despite 34,768 observations",
            rows == 2 and delta <= 64 and elapsed < 2.0,
            (rows, delta, elapsed),
        )
finally:
    if startup_attempted:
        subprocess.run(
            [str(PG / "pg_ctl"), "-D", str(data), "-m", "immediate", "stop"],
            check=False,
            capture_output=True,
            env=env,
        )
    shutil.rmtree(owned, ignore_errors=True)
