"""Native PostgreSQL 19 qualification for D512 Increment 8 Slice 8A (D537).

Verifies dated curve volatility shock defaults, certified curve-to-surface ATM (k = 0)
bindings, retained risk.job_curve_vol_bindings & worker fencing, curve_vol term-structure
and monthly-bucket shocks, and joint derivative volatility axes & named surfaceVolatility
shifts.
"""

from __future__ import annotations

import argparse
import hashlib
import json
import os
import shlex
import shutil
import subprocess
import sys
import tempfile
from collections.abc import Mapping
from datetime import datetime, timedelta
from pathlib import Path
from uuid import uuid4

from assistant_context import migration_body
from check_fact_anchor_upgrade import run_checks as check_upgrade_guard

SOURCE = Path(__file__).resolve().parents[1]
MODEL = "smile_quadratic_log_moneyness_v1"
CRR = "american_futures_option_crr_v1"
MIGRATION = "0489_curve_volatility_term_structures.sql"


def literal(value: object) -> str:
    """Encode a scalar value as a single-quoted PostgreSQL literal."""
    return "'" + str(value).replace("'", "''") + "'"


def jlit(value: object) -> str:
    """Serialize a Python object as a PostgreSQL jsonb literal."""
    return literal(json.dumps(value)) + "::jsonb"


def digest(surface: Mapping[str, object]) -> str:
    """Compute canonical SHA-256 hex digest of a fitted surface payload."""
    return hashlib.sha256(json.dumps(surface, sort_keys=True).encode()).hexdigest()


def check(name: str, condition: bool, actual: object = None) -> None:
    """Assert a named qualification invariant and print a PASS line."""
    if not condition:
        raise AssertionError(f"{name}: {actual}")
    print("PASS " + name, flush=True)


def rejection(body: str, code: str | None = None, state: str = "P0001") -> str:
    """Build an anonymous DO block asserting that SQL body raises the expected SQLSTATE/message."""
    guard = "" if code is None else f"IF SQLERRM<>{literal(code)} THEN RAISE;END IF;"
    return f"DO $$ BEGIN {body};RAISE EXCEPTION 'Expected rejection';EXCEPTION WHEN SQLSTATE '{state}' THEN {guard}END $$;"


def main() -> None:
    """Run all native PostgreSQL 19 qualification checks for migration 0489."""
    parser = argparse.ArgumentParser(
        description="Qualify 0489 curve volatility term structures migration."
    )
    parser.add_argument("--pg-bin", type=Path, required=True)
    pg_bin = parser.parse_args().pg_bin.resolve()

    sys.path.insert(0, str(SOURCE / "tools"))
    from check_risk_jobs_db import provision_worker
    from check_heat_rate_call_storage import run_checks as check_legacy_heat_rate_storage
    from exchange_fixture import fixture as exchange
    from native_read_transport import NativeReadTransport
    from preview_fixture import fixture as baseline
    from seed_fixture_market import load_market

    env = {k: v for k, v in os.environ.items() if not k.startswith("PG")}
    env["PGTZ"] = "UTC"
    owned = Path(tempfile.mkdtemp(prefix="openetrm-curve-vol-", dir="/tmp")).resolve()
    data = owned / "data"
    marker = str(uuid4())
    (owned / ".check-owned").write_text(marker)
    port = "55486"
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
    transport: NativeReadTransport | None = None

    def query(sql: str, checked: bool = True) -> str | subprocess.CompletedProcess[str]:
        result = subprocess.run(
            psql,
            input=transport.prepare(sql) if transport else sql,
            text=True,
            capture_output=True,
            env=env,
            timeout=60,
            cwd=SOURCE,
            check=False,
        )
        if checked and result.returncode:
            raise RuntimeError(result.stderr)
        if transport and result.returncode == 0:
            result.stdout = transport.receive(result.stdout)
        return result.stdout.strip() if checked else result

    def query_text(sql: str) -> str:
        result = query(sql, checked=True)
        assert isinstance(result, str)
        return result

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
        assert Path(query_text("SHOW data_directory;")).resolve() == data

        # Apply pre-0489 migrations first, then 0489+ to verify the exact pre-0489 SHA-256 upgrade guard.
        all_migrations = sorted(
            (SOURCE / "db/migrations").glob("[0-9][0-9][0-9][0-9]_*.sql")
        )
        mig_0489 = next((p for p in all_migrations if p.name == MIGRATION), None)
        assert mig_0489 is not None, f"Missing migration {MIGRATION}"
        pre_migs = [p for p in all_migrations if p.name < MIGRATION]
        post_migs = [p for p in all_migrations if p.name >= MIGRATION]
        query(
            (SOURCE / "db/bootstrap.sql").read_text()
            + "\n"
            + "\n".join(p.read_text() for p in pre_migs)
        )
        signatures=("risk.axis_commands_pre_economic_lifecycle(jsonb)","risk.read_job_vol_surfaces(uuid,uuid)","risk.retain_vol_surfaces()")
        check_upgrade_guard(query_text, mig_0489, number="0489", guard="curve_vol_term_structures_upgrade", signatures=signatures)
        for signature in signatures:
            result=query(f"BEGIN;ALTER FUNCTION {signature} RENAME TO synthetic_missing_guard_helper;"+migration_body(mig_0489.read_text())+"ROLLBACK;",checked=False)
            assert isinstance(result, subprocess.CompletedProcess)
            assert result.returncode != 0 and signature.split("(")[0] in result.stderr, (signature,result.stderr)
        check("0489 refuses missing predecessor helpers", True)
        # Populate real predecessor bookings and pair-specific marks before the
        # upgrade. Compare complete retained rows and reader definitions afterward.
        transport = NativeReadTransport()
        reference, market, security, baseline_manifest = baseline(SOURCE)
        query(reference)
        security = load_market(query, market, security, baseline_manifest)
        if security.strip():
            query(security)
        check_legacy_heat_rate_storage(query_text, baseline_manifest)
        old_catalog=baseline_manifest['catalogId']
        old_mark={'operationId':str(uuid4()),'convention':'spread_marks_log_return_held_v1',
            'definitionRevisionId':baseline_manifest['revisionId'],'longCurve':'local_power','shortCurve':'local_gas',
            'reason':'Synthetic predecessor pair mark','marks':[{'month':'2021-02','expectedRevision':0,
            'longVolatility':'0.6','shortVolatility':'0.45','correlation':'0.8'}]}
        editor=query_text("SET SESSION AUTHORIZATION preview_authenticator;SELECT security.issue_context("
            f"'https://preview.invalid','editor','human_interactive','{baseline_manifest['tenantId']}',"
            f"'{baseline_manifest['workspaceId']}',NULL,'preview_runtime',120);")
        outcome=query_text("BEGIN;SET LOCAL SESSION AUTHORIZATION preview_runtime;"
            f"SELECT security.use_context('{editor}');SELECT security.record_spread_marks('{old_catalog}',{jlit(old_mark)},'2020-12-15T16:00:00Z');COMMIT;")
        assert json.loads(outcome)['marks'][0]['changed'] is True
        legacy_tables=('trades','heat_rate_call_instruments','heat_rate_call_exercises','heat_rate_call_trade_revisions',
            'heat_rate_call_booking_requests','spread_marks','spread_mark_requests')
        def legacy_snapshot():
            return {table:query_text(f"SELECT coalesce(jsonb_agg(to_jsonb(t) ORDER BY to_jsonb(t)::text),'[]'::jsonb)::text FROM trading.{table} t;") for table in legacy_tables}
        before_upgrade=legacy_snapshot()
        assert json.loads(before_upgrade['spread_marks']) and json.loads(before_upgrade['heat_rate_call_instruments'])
        readers_before=query_text("SELECT pg_get_functiondef('security.read_spread_marks(uuid,uuid,text,text,date[])'::regprocedure);")
        query("\n".join(p.read_text() for p in post_migs))
        check("0489 upgrade guard passes cleanly against pre-0489 schema", True)
        check("0489 preserves populated legacy heat-rate bookings, pair marks, receipts and reader",
            legacy_snapshot()==before_upgrade and query_text("SELECT pg_get_functiondef('security.read_spread_marks(uuid,uuid,text,text,date[])'::regprocedure);")==readers_before)

        # Verify preserved function ownership, SECURITY DEFINER, ACL, and config on all replaced & new functions.
        meta = query_text(
            "SELECT oid::regprocedure::text||'|'||proowner::regrole::text||'|'||prosecdef::text||'|'||proacl::text||'|'||coalesce(array_to_string(proconfig,','),'') "
            "FROM pg_proc WHERE oid IN("
            "'risk.axis_commands_pre_economic_lifecycle(jsonb)'::regprocedure,"
            "'risk.retain_vol_surfaces()'::regprocedure,"
            "'risk.read_job_vol_surfaces(uuid,uuid)'::regprocedure,"
            "'risk.read_job_curve_vol_bindings(uuid,uuid)'::regprocedure) ORDER BY 1;"
        )
        expected_meta = (
            "risk.axis_commands_pre_economic_lifecycle(jsonb)|openetrm_security_owner|false|{openetrm_security_owner=X/openetrm_security_owner}|search_path=pg_catalog\n"
            "risk.read_job_curve_vol_bindings(uuid,uuid)|openetrm_security_owner|true|{openetrm_security_owner=X/openetrm_security_owner,openetrm_risk_worker=X/openetrm_security_owner}|search_path=pg_catalog,TimeZone=UTC\n"
            "risk.read_job_vol_surfaces(uuid,uuid)|openetrm_security_owner|true|{openetrm_security_owner=X/openetrm_security_owner,openetrm_risk_worker=X/openetrm_security_owner}|search_path=pg_catalog,TimeZone=UTC\n"
            "risk.retain_vol_surfaces()|openetrm_security_owner|true|{openetrm_security_owner=X/openetrm_security_owner}|search_path=pg_catalog,TimeZone=UTC"
        )
        check(
            "function ownership, SECURITY DEFINER, ACL, and config preserved after 0489",
            meta == expected_meta,
            meta,
        )

        reference, market, security, trading, manifest = exchange(SOURCE)
        query(reference)
        security = load_market(query, market, security, manifest)
        if security.strip():
            query(security)
        query(trading)

        catalog, tenant, workspace = (
            manifest[k] for k in ("catalogId", "tenantId", "workspaceId")
        )
        issuer = manifest["identityIssuer"]
        ref_catalog, ref_revision = (
            manifest["referenceCatalogId"],
            manifest["referenceRevisionId"],
        )
        rev_id = manifest["revisionId"]
        frame_spec = next(
            f for f in manifest["frames"] if f["at"].startswith("2026-10-16")
        )
        frame_at = frame_spec["at"]
        at_dt = datetime.fromisoformat(frame_at)
        day = frame_at[:10]
        product_on = {
            "referenceCatalogId": ref_catalog,
            "referenceRevisionId": ref_revision,
            "code": "nymex_on",
        }
        all_pins = query_text(
            f"SELECT id FROM market_data.observations WHERE(catalog_id,definition_revision_id,observed_at)=('{catalog}','{rev_id}','{frame_at}') ORDER BY id;"
        ).splitlines()
        pins = all_pins[:2]
        book_id = query_text(
            f"SELECT id FROM trading.books WHERE catalog_id='{catalog}' ORDER BY id LIMIT 1;"
        )
        trader_id = query_text(
            f"SELECT principal_id FROM security.identity_bindings WHERE issuer='{issuer}' AND subject='trader';"
        )

        # Identify outright USD gas curve, second outright curve, and a basis curve in the seeded fixture.
        outright_curves = query_text(
            f"SELECT c.code FROM market_data.curves c JOIN ref_data.quote_specifications q "
            f"ON (q.catalog_id,q.revision_id,q.code)=(c.reference_catalog_id,c.reference_revision_id,c.quote_code) "
            f"WHERE (c.catalog_id,c.revision_id)=('{catalog}','{rev_id}') AND q.kind='outright' AND q.multiplier=1 AND q.currency_code='usd' "
            f"ORDER BY (c.code='nymex_ng') DESC, c.code LIMIT 2;"
        ).splitlines()
        assert len(outright_curves) >= 2, outright_curves
        gas_curve, second_curve = outright_curves[0], outright_curves[1]

        basis_curve = query_text(
            f"SELECT c.code FROM market_data.curves c JOIN ref_data.quote_specifications q "
            f"ON (q.catalog_id,q.revision_id,q.code)=(c.reference_catalog_id,c.reference_revision_id,c.quote_code) "
            f"WHERE (c.catalog_id,c.revision_id)=('{catalog}','{rev_id}') AND q.kind='basis' LIMIT 1;"
        )

        # Provision risk worker and roles: market_only (ReadMarketData only, NO ReadTrades), agent (with SealMarketDefinitions).
        worker_login = "openetrm_curve_vol_worker"
        provision_worker(query, manifest, worker_login)
        fitter_role, fitter_grant = str(uuid4()), str(uuid4())
        query(
            f"INSERT INTO security.roles VALUES('{fitter_role}','synthetic_cv_fitter_0489','Synthetic fitter');"
            f"INSERT INTO security.role_permissions VALUES('{fitter_role}','PublishMarketData');"
            f"INSERT INTO security.role_grants VALUES('{fitter_grant}','{trader_id}','{fitter_role}','{tenant}','{workspace}',clock_timestamp(),'9999-12-31',false);"
        )
        market_only_id, agent_id = str(uuid4()), str(uuid4())
        read_role_id = str(uuid4())
        query(
            f"INSERT INTO security.roles VALUES('{read_role_id}','market_read_only_0489','Market Read Only 0489');"
            f"INSERT INTO security.role_permissions VALUES('{read_role_id}','ReadMarketData');"
            f"INSERT INTO security.principals(id,kind,enabled) VALUES('{market_only_id}','human',true),('{agent_id}','agent',true);"
            f"INSERT INTO security.identity_bindings(issuer,subject,principal_id,login_kind) VALUES"
            f"('{issuer}','market_only_0489','{market_only_id}','human_interactive'),"
            f"('{issuer}','agent_0489','{agent_id}','agent_credential');"
            f"INSERT INTO security.workspace_memberships(tenant_id,workspace_id,principal_id,login_handle,display_name,enabled,version) VALUES"
            f"('{tenant}','{workspace}','{market_only_id}','market_only_0489','Market Read Only 0489',true,1),"
            f"('{tenant}','{workspace}','{agent_id}','agent_0489','Autonomous Agent 0489',true,1);"
            f"INSERT INTO security.role_grants VALUES"
            f"('{uuid4()}','{market_only_id}','{read_role_id}','{tenant}','{workspace}',clock_timestamp(),'9999-12-31',false),"
            f"('{uuid4()}','{agent_id}','a0000000-0000-0000-0000-000000000007','{tenant}','{workspace}',clock_timestamp(),'9999-12-31',false);"
        )

        def as_user(
            subject: str,
            body: str,
            end: str = "COMMIT",
            login_kind: str = "human_interactive",
        ) -> str:
            token = query_text(
                f"SET SESSION AUTHORIZATION preview_authenticator;SELECT security.issue_context("
                f"'{issuer}','{subject}','{login_kind}','{tenant}','{workspace}',NULL,'preview_runtime',60);"
            )
            return query_text(
                f"SET SESSION AUTHORIZATION preview_runtime;BEGIN;SELECT security.use_context('{token}');{body}{end};"
            )

        def as_worker(body: str, end: str = "COMMIT") -> str:
            return query_text(
                f"SET SESSION AUTHORIZATION {worker_login};BEGIN;{body}{end};"
            )

        def capture(subject: str, login_kind: str = "human_interactive") -> str:
            return as_user(
                subject,
                f"SELECT security.resolve_operation_context('{catalog}','{day}',NULL);",
                login_kind=login_kind,
            )

        def bound(ctx: str) -> str:
            return f"SELECT security.use_market_context('{catalog}','{ctx}');SELECT security.use_trading_context('{catalog}','{frame_at}');"

        gas_owner = {
            "catalogId": catalog,
            "definitionRevisionId": rev_id,
            "curveCode": gas_curve,
        }

        # =====================================================================
        # PART 1: Curve volatility shock defaults governance, D238 & D375
        # =====================================================================
        ctx0 = capture("market_only_0489")
        initial_reads = json.loads(
            as_user(
                "market_only_0489",
                f"SELECT security.read_curve_vol_shock_defaults('{catalog}','{ctx0}','{frame_at}'::timestamptz,{jlit([gas_owner])})::text;",
            )
        )
        check(
            "ReadMarketData without ReadTrades reads curve vol shock defaults (initially missing)",
            len(initial_reads) == 1
            and initial_reads[0]["status"] == "missing"
            and initial_reads[0]["headRevision"] == 0,
            initial_reads,
        )

        # Direct table read denied to openetrm_runtime and openetrm_risk_worker.
        for role_name in ("openetrm_runtime", worker_login):
            for tbl in (
                "market_data.curve_vol_shock_defaults",
                "market_data.curve_vol_surface_bindings",
                "risk.job_curve_vol_bindings",
            ):
                res = query(
                    f"SET SESSION AUTHORIZATION {role_name};SELECT count(*) FROM {tbl};",
                    checked=False,
                )
                assert (
                    isinstance(res, subprocess.CompletedProcess) and res.returncode != 0
                ), (role_name, tbl)
        check(
            "RLS & REVOKE block direct reads of all new 0489 tables for runtime and risk worker",
            True,
        )

        # Unprivileged human & agent denied writes; worker denied read & write.
        bad_req_body = {
            "requestId": str(uuid4()),
            "owner": gas_owner,
            "expectedRevision": 0,
            "default": {"basis": "absolute", "amount": "0.01"},
            "effectiveAt": None,
            "reason": "Unauthorized attempt",
        }
        as_user(
            "market_only_0489",
            rejection(
                f"PERFORM security.record_curve_vol_shock_default('{catalog}','{ctx0}','{frame_at}'::timestamptz,{jlit(bad_req_body)})",
                "curve_vol_shock_default_denied",
                "42501",
            ),
            end="ROLLBACK",
        )
        ctx_agent = str(uuid4())
        as_user(
            "agent_0489",
            rejection(
                f"PERFORM security.record_curve_vol_shock_default('{catalog}','{ctx_agent}','{frame_at}'::timestamptz,{jlit(bad_req_body)})",
                "curve_vol_shock_default_denied",
                "42501",
            ),
            end="ROLLBACK",
            login_kind="agent_credential",
        )
        worker_denied = query(
            f"SET SESSION AUTHORIZATION {worker_login};SELECT security.read_curve_vol_shock_defaults('{catalog}','{ctx0}','{frame_at}'::timestamptz,{jlit([gas_owner])});",
            checked=False,
        )
        assert (
            isinstance(worker_denied, subprocess.CompletedProcess)
            and worker_denied.returncode != 0
        )
        check(
            "non-sealer, agent, and risk worker are denied curve_vol_shock_default mutations/reads",
            True,
        )

        # Approver records rev 1 (absolute 0.01, effective from start), tests D238 replay/conflict/same-fact/stale/bounds.
        ctx_a1 = capture("approver")
        req1_id = str(uuid4())
        rec1_body = {
            "requestId": req1_id,
            "owner": gas_owner,
            "expectedRevision": 0,
            "default": {"basis": "absolute", "amount": "0.01"},
            "effectiveAt": None,
            "reason": "Initial gas curve vol default",
        }
        rec1 = json.loads(
            as_user(
                "approver",
                f"SELECT security.record_curve_vol_shock_default('{catalog}','{ctx_a1}','{frame_at}'::timestamptz,{jlit(rec1_body)})::text;",
            )
        )
        check(
            "record_curve_vol_shock_default creates rev 1",
            rec1["revision"] == 1 and rec1["changed"] is True,
            rec1,
        )

        # Same requestId replay -> exact same outcome.
        rec1_replay = json.loads(
            as_user(
                "approver",
                f"SELECT security.record_curve_vol_shock_default('{catalog}','{ctx_a1}','{frame_at}'::timestamptz,{jlit(rec1_body)})::text;",
            )
        )
        check(
            "same requestId replays first outcome identically (D238)",
            rec1_replay == rec1,
            rec1_replay,
        )

        # Same requestId with different payload -> conflict.
        as_user(
            "approver",
            rejection(
                f"PERFORM security.record_curve_vol_shock_default('{catalog}','{ctx_a1}','{frame_at}'::timestamptz,{jlit({**rec1_body, 'default': {'basis': 'absolute', 'amount': '0.02'}})})",
                "curve_vol_shock_default_request_conflict",
            ),
            end="ROLLBACK",
        )

        # Same fact with new requestId -> changed = False, rev 1.
        same_fact = json.loads(
            as_user(
                "approver",
                f"SELECT security.record_curve_vol_shock_default('{catalog}','{ctx_a1}','{frame_at}'::timestamptz,{jlit({**rec1_body, 'requestId': str(uuid4()), 'expectedRevision': 1})})::text;",
            )
        )
        check(
            "same fact with new requestId returns changed=false (D238)",
            same_fact["changed"] is False and same_fact["revision"] == 1,
            same_fact,
        )

        # Status lookup returns recorded outcome.
        status1 = json.loads(
            as_user(
                "approver",
                f"SELECT security.curve_vol_shock_default_status('{catalog}','{req1_id}')::text;",
            )
        )
        check(
            "curve_vol_shock_default_status returns recorded command and outcome",
            status1["state"] == "recorded" and status1["outcome"] == rec1,
            status1,
        )

        # Validation refusals: relative >= 0.5, odd 18th digit, stale expectedRevision, basis curve.
        for bad_def in (
            {"basis": "relative", "amount": "0.5"},
            {"basis": "absolute", "amount": "0.000000000000000001"},
            {"basis": "absolute", "amount": "1"},
        ):
            as_user(
                "approver",
                rejection(
                    f"PERFORM security.record_curve_vol_shock_default('{catalog}','{ctx_a1}','{frame_at}'::timestamptz,{jlit({**rec1_body, 'requestId': str(uuid4()), 'expectedRevision': 1, 'default': bad_def})})",
                    "curve_vol_shock_default_input",
                ),
                end="ROLLBACK",
            )
        as_user(
            "approver",
            rejection(
                f"PERFORM security.record_curve_vol_shock_default('{catalog}','{ctx_a1}','{frame_at}'::timestamptz,{jlit({**rec1_body, 'requestId': str(uuid4()), 'expectedRevision': 0, 'default': {'basis': 'relative', 'amount': '0.05'}})})",
                "curve_vol_shock_default_stale",
            ),
            end="ROLLBACK",
        )
        if basis_curve:
            as_user(
                "approver",
                rejection(
                    f"PERFORM security.record_curve_vol_shock_default('{catalog}','{ctx_a1}','{frame_at}'::timestamptz,{jlit({**rec1_body, 'requestId': str(uuid4()), 'owner': {'catalogId': catalog, 'definitionRevisionId': rev_id, 'curveCode': basis_curve}})})",
                    "curve_vol_shock_default_source",
                    "42501",
                ),
                end="ROLLBACK",
            )
        check(
            "curve_vol_shock_default refuses invalid bounds, odd half-step, stale revision, and basis curves",
            True,
        )

        # Dated rev 2 (relative 0.05 effective at frame_at + 1h) + D375 knowledge cutoff & effective_at time travel.
        ctx_before_rev2 = capture("market_only_0489")
        t_rev2 = (at_dt + timedelta(hours=1)).strftime("%Y-%m-%dT%H:%M:%SZ")
        t_before = (at_dt + timedelta(minutes=30)).strftime("%Y-%m-%dT%H:%M:%SZ")
        ctx_a2 = capture("approver")
        rec2 = json.loads(
            as_user(
                "approver",
                f"SELECT security.record_curve_vol_shock_default('{catalog}','{ctx_a2}','{frame_at}'::timestamptz,"
                f"{jlit({'requestId': str(uuid4()), 'owner': gas_owner, 'expectedRevision': 1, 'default': {'basis': 'relative', 'amount': '0.05'}, 'effectiveAt': t_rev2, 'reason': 'Switch to 5% relative'})})::text;",
            )
        )
        check(
            "dated rev 2 (relative 0.05) recorded cleanly",
            rec2["revision"] == 2 and rec2["changed"] is True,
            rec2,
        )

        # Non-monotonic effectiveAt refused with curve_vol_shock_default_time.
        as_user(
            "approver",
            rejection(
                f"PERFORM security.record_curve_vol_shock_default('{catalog}','{ctx_a2}','{frame_at}'::timestamptz,"
                f"{jlit({'requestId': str(uuid4()), 'owner': gas_owner, 'expectedRevision': 2, 'default': {'basis': 'absolute', 'amount': '0.02'}, 'effectiveAt': t_before, 'reason': 'Backdated'})})",
                "curve_vol_shock_default_time",
            ),
            end="ROLLBACK",
        )

        # D375 knowledge cutoff isolation + effective_at selection + history pagination.
        ctx_after_rev2 = capture("market_only_0489")
        at_old_cut = json.loads(
            as_user(
                "market_only_0489",
                f"SELECT security.read_curve_vol_shock_defaults('{catalog}','{ctx_before_rev2}','{t_rev2}'::timestamptz,{jlit([gas_owner])})::text;",
            )
        )[0]
        at_new_cut_before_eff = json.loads(
            as_user(
                "market_only_0489",
                f"SELECT security.read_curve_vol_shock_defaults('{catalog}','{ctx_after_rev2}','{t_before}'::timestamptz,{jlit([gas_owner])})::text;",
            )
        )[0]
        at_new_cut_after_eff = json.loads(
            as_user(
                "market_only_0489",
                f"SELECT security.read_curve_vol_shock_defaults('{catalog}','{ctx_after_rev2}','{t_rev2}'::timestamptz,{jlit([gas_owner])})::text;",
            )
        )[0]
        hist = json.loads(
            as_user(
                "market_only_0489",
                f"SELECT security.curve_vol_shock_default_history('{catalog}','{ctx_after_rev2}','{t_rev2}'::timestamptz,{jlit(gas_owner)},0,1)::text;",
            )
        )
        check(
            "D375 cutoff isolation, effectiveAt selection, and history pagination work for curve_vol_shock_defaults",
            at_old_cut["selected"]["revision"] == 1
            and at_new_cut_before_eff["selected"]["revision"] == 1
            and at_new_cut_after_eff["selected"]["revision"] == 2
            and at_new_cut_after_eff["selected"]["default"]
            == {"basis": "relative", "amount": "0.05"}
            and len(hist["revisions"]) == 1
            and hist["hasMore"] is True,
            (at_old_cut, at_new_cut_before_eff, at_new_cut_after_eff, hist),
        )

        # Immutability trigger on curve_vol_shock_defaults.
        query(
            f"""BEGIN;{rejection("UPDATE market_data.curve_vol_shock_defaults SET reason='tamper'", None, "55000")}"""
            f"{rejection('DELETE FROM market_data.curve_vol_shock_defaults', None, '55000')}ROLLBACK;"
        )
        check(
            "market_data.curve_vol_shock_defaults is immutable against UPDATE and DELETE",
            True,
        )

        # =====================================================================
        # PART 2: Curve-to-surface ATM (k = 0) bindings governance, D238 & D375
        # =====================================================================
        bind_read0 = json.loads(
            as_user(
                "market_only_0489",
                f"SELECT security.read_curve_vol_surface_bindings('{catalog}','{ctx_after_rev2}','{frame_at}'::timestamptz,{jlit([gas_owner])})::text;",
            )
        )[0]
        check(
            "unbound curve reports status=unbound and sourceMode=direct_curve_marks_v1",
            bind_read0["status"] == "unbound"
            and bind_read0["sourceMode"] == "direct_curve_marks_v1",
            bind_read0,
        )

        # Agent & non-sealer denied recording curve bindings.
        cb1_req_id = str(uuid4())
        cb1_body = {
            "requestId": cb1_req_id,
            "owner": gas_owner,
            "expectedRevision": 0,
            "sourceMode": "listed_surface_atm_v1",
            "product": product_on,
            "coordinateRule": "atm_forward_k0_v1",
            "sliceMatchingRule": "exact_delivery_month_v1",
            "effectiveAt": None,
            "reason": "Bind gas curve ATM to NYMEX ON",
        }
        as_user(
            "agent_0489",
            rejection(
                f"PERFORM security.record_curve_vol_surface_binding('{catalog}','{ctx_agent}','{frame_at}'::timestamptz,{jlit(cb1_body)})",
                "curve_vol_surface_binding_denied",
                "42501",
            ),
            end="ROLLBACK",
            login_kind="agent_credential",
        )

        # Retain a Risk cut before any curve binding exists.
        ctx_before_curve_binding = capture("risk")
        # Approver records rev 1 -> listed_surface_atm_v1.
        ctx_cb1 = capture("approver")
        cb1 = json.loads(
            as_user(
                "approver",
                f"SELECT security.record_curve_vol_surface_binding('{catalog}','{ctx_cb1}','{frame_at}'::timestamptz,{jlit(cb1_body)})::text;",
            )
        )
        check(
            "record_curve_vol_surface_binding binds curve ATM to nymex_on (rev 1)",
            cb1["revision"] == 1
            and cb1["changed"] is True
            and cb1["sourceMode"] == "listed_surface_atm_v1",
            cb1,
        )

        # Replay, conflict, same-fact, status, bad coordinateRule, non-null product under direct mode.
        cb1_replay = json.loads(
            as_user(
                "approver",
                f"SELECT security.record_curve_vol_surface_binding('{catalog}','{ctx_cb1}','{frame_at}'::timestamptz,{jlit(cb1_body)})::text;",
            )
        )
        check(
            "curve binding requestId replay returns identical outcome",
            cb1_replay == cb1,
            cb1_replay,
        )
        as_user(
            "approver",
            rejection(
                f"PERFORM security.record_curve_vol_surface_binding('{catalog}','{ctx_cb1}','{frame_at}'::timestamptz,{jlit({**cb1_body, 'reason': 'Different reason'})})",
                "curve_vol_surface_binding_request_conflict",
            ),
            end="ROLLBACK",
        )
        cb1_same = json.loads(
            as_user(
                "approver",
                f"SELECT security.record_curve_vol_surface_binding('{catalog}','{ctx_cb1}','{frame_at}'::timestamptz,{jlit({**cb1_body, 'requestId': str(uuid4()), 'expectedRevision': 1})})::text;",
            )
        )
        check(
            "curve binding same-fact returns changed=false",
            cb1_same["changed"] is False and cb1_same["id"] == cb1["id"],
            cb1_same,
        )
        as_user(
            "approver",
            rejection(
                f"PERFORM security.record_curve_vol_surface_binding('{catalog}','{ctx_cb1}','{frame_at}'::timestamptz,{jlit({**cb1_body, 'requestId': str(uuid4()), 'expectedRevision': 1, 'coordinateRule': 'atm_delta_50_v1'})})",
                "curve_vol_surface_binding_input",
            ),
            end="ROLLBACK",
        )
        as_user(
            "approver",
            rejection(
                f"PERFORM security.record_curve_vol_surface_binding('{catalog}','{ctx_cb1}','{frame_at}'::timestamptz,{jlit({**cb1_body, 'requestId': str(uuid4()), 'expectedRevision': 1, 'sourceMode': 'direct_curve_marks_v1'})})",
                "curve_vol_surface_binding_input",
            ),
            end="ROLLBACK",
        )
        cb_status = json.loads(
            as_user(
                "approver",
                f"SELECT security.curve_vol_surface_binding_status('{catalog}','{cb1_req_id}')::text;",
            )
        )
        check(
            "curve_vol_surface_binding_status returns recorded command",
            cb_status["state"] == "recorded" and cb_status["outcome"] == cb1,
            cb_status,
        )

        # Immutability on market_data.curve_vol_surface_bindings.
        query(
            f"""BEGIN;{rejection("UPDATE market_data.curve_vol_surface_bindings SET reason='tamper'", "curve_vol_surface_binding_immutable", "55000")}"""
            f"{rejection('DELETE FROM market_data.curve_vol_surface_bindings', 'curve_vol_surface_binding_immutable', '55000')}ROLLBACK;"
        )
        check(
            "market_data.curve_vol_surface_bindings is immutable against UPDATE and DELETE",
            True,
        )

        # =====================================================================
        # PART 3: Publish & fit listed option surface on nymex_on, then test risk jobs & worker replay
        # =====================================================================
        saved = json.loads(
            as_user(
                "editor",
                f"SELECT security.save_vol_surface_definition('{catalog}',"
                f"{jlit({'requestId': str(uuid4()), 'definition': {'code': 'on_cv_v1', 'name': 'ON Curve Vol', 'product': product_on, 'model': MODEL, 'solverPolicy': CRR, 'transportWingRule': 'model_continuation_v1'}, 'id': None, 'version': None, 'generation': None, 'expectedState': None})})::text;",
            )
        )
        pub = json.loads(
            as_user(
                "approver",
                f"SELECT security.publish_vol_surface_definition('{catalog}',"
                f"{jlit({'requestId': str(uuid4()), 'id': saved['id'], 'version': saved['version'], 'generation': saved['generation'], 'shockDefault': {'basis': 'absolute', 'amount': '0.01'}})})::text;",
            )
        )
        def_id, def_ver, shock_id = (
            saved["id"],
            saved["version"],
            pub["shockDefault"]["id"],
        )

        slice_fit = {"expiryAt": "2026-11-24T19:30:00Z", "underlyingCode": "ng_z26"}
        slice_gap = {"expiryAt": "2027-02-24T19:30:00Z", "underlyingCode": "ng_h27"}
        expiries = [
            {
                "expiryAt": slice_fit["expiryAt"],
                "underlyingCode": slice_fit["underlyingCode"],
                "futures": "3.2",
                "status": "fitted",
                "parameters": {"a": "0.4", "b": "-0.2", "c": "0.3"},
                "points": 5,
                "rmsResidual": "0",
                "maxAbsResidual": "0",
                "grid": [],
                "atTheMoneyStrike": "3.25",
            },
            {
                "expiryAt": slice_gap["expiryAt"],
                "underlyingCode": slice_gap["underlyingCode"],
                "futures": "3.6",
                "status": "vol_fit_insufficient_strikes",
                "parameters": None,
                "points": 0,
                "rmsResidual": None,
                "maxAbsResidual": None,
                "grid": [],
                "atTheMoneyStrike": "3.6",
            },
        ]
        series = [
            {
                "series": {
                    "code": "on_fit1_call",
                    "right": "call",
                    "strike": "3.25",
                    "expiryAt": slice_fit["expiryAt"],
                    "underlyingCode": slice_fit["underlyingCode"],
                    "settlement": "0.1",
                    "outcome": "solved",
                    "marketVolatility": "0.4",
                },
                "logMoneyness": "0.0155",
                "fitted": "0.4",
                "richCheap": "0",
                "fitPoint": True,
                "inTheMoney": False,
            },
            {
                "series": {
                    "code": "on_gap_call",
                    "right": "call",
                    "strike": "3.6",
                    "expiryAt": slice_gap["expiryAt"],
                    "underlyingCode": slice_gap["underlyingCode"],
                    "settlement": "0.14",
                    "outcome": "solved",
                    "marketVolatility": "0.35",
                },
                "logMoneyness": "0",
                "fitted": None,
                "richCheap": None,
                "fitPoint": False,
                "inTheMoney": False,
            },
        ]

        ctx_t = capture("trader")
        fit_frame = {
            "id": str(uuid4()),
            "name": "Synthetic 0489 fit frame",
            "contextId": ctx_t,
            "at": frame_at,
            "businessDate": day,
            "sourceInputs": None,
            "resolvesLatestCorrection": False,
            "source": {
                "definitionRevisionId": rev_id,
                "referenceCatalogId": ref_catalog,
                "referenceRevisionId": ref_revision,
            },
            "observationIds": all_pins,
            "curveContracts": frame_spec["curveContracts"],
            "frozenObservationIds": [],
        }
        fit_req = {
            "convention": "vol_surface_fit_v1",
            "engineVersion": "engine_v1",
            "product": product_on,
            "businessDate": day,
            "model": MODEL,
            "solverPolicy": CRR,
            "futuresConvention": "contract_lot_execution_pnl_v2",
            "sensitivities": {
                "policy": "option_sensitivities_layers_v1",
                "volatilityBump": "0.01",
                "volatilityBumpBasis": "absolute",
            },
            "surfaceDefinition": {"id": def_id, "version": def_ver},
            "shockDefault": {
                "id": shock_id,
                "revision": 1,
                "basis": "absolute",
                "amount": "0.01",
            },
        }
        as_user(
            "trader",
            bound(ctx_t)
            + f"SELECT risk.submit_vol_surface_fit('{catalog}','{uuid4()}','{ctx_t}','{rev_id}','{frame_at}'::timestamptz,{jlit(fit_req)},{jlit(fit_frame)})::text;",
        )
        claimed_fit = json.loads(as_worker("SELECT risk.claim(60,'engine_v1')::text;"))
        surf_doc = {
            "modelId": MODEL,
            "strikeAxis": ["3.25", "3.6"],
            "sensitivities": {
                "policy": "option_sensitivities_layers_v1",
                "volatilityBump": "0.01",
                "volatilityBumpBasis": "absolute",
            },
            "surfaceDefinition": {
                "id": def_id,
                "version": def_ver,
                "code": "on_cv_v1",
                "name": "ON Curve Vol",
            },
            "shockDefault": {
                "revisionId": shock_id,
                "revision": 1,
                "basis": "absolute",
                "amount": "0.01",
            },
            "expiries": expiries,
            "series": series,
        }
        pins_arr = "ARRAY[" + ",".join(literal(p) for p in pins) + "]::uuid[]"
        done = as_worker(
            f"SELECT risk.finish_vol_surface_fit('{claimed_fit['jobId']}','{claimed_fit['leaseToken']}',{pins_arr},{jlit(surf_doc)},{literal(digest(surf_doc))},{jlit({'series': 2, 'solves': 2, 'elapsedMs': 1, 'analyticsTreePrices': 0, 'analyticsMs': 1})});"
        )
        assert done == "completed", done
        surf_id = query_text(
            f"SELECT id FROM trading.vol_surface_revisions WHERE(catalog_id,surface_definition_id,surface_definition_version)=('{catalog}','{def_id}',{def_ver}) ORDER BY publication_order DESC LIMIT 1;"
        )

        ctx_b = capture("approver")
        prod_bind = json.loads(
            as_user(
                "approver",
                f"SELECT security.record_vol_surface_binding('{catalog}','{ctx_b}','{frame_at}'::timestamptz,"
                f"{jlit({'requestId': str(uuid4()), 'product': product_on, 'expectedRevision': 0, 'definition': {'id': def_id, 'version': def_ver}, 'effectiveAt': None, 'reason': 'Bind ON for 0489'})})::text;",
            )
        )
        # A binding known now but effective after the valuation instant must not affect this job.
        future_binding = {"requestId":str(uuid4()),"owner":{**gas_owner,"curveCode":second_curve},"expectedRevision":0,
            "sourceMode":"direct_curve_marks_v1","product":None,"coordinateRule":None,"sliceMatchingRule":None,
            "effectiveAt":t_rev2,"reason":"Future direct binding"}
        future_cut = capture("approver")
        as_user("approver", f"SELECT security.record_curve_vol_surface_binding('{catalog}','{future_cut}','{frame_at}'::timestamptz,{jlit(future_binding)})::text;")
        ctx_r = capture("risk")

        connected_market = [
            {
                "revisionId": rev_id,
                "manifestId": "c" * 64,
                "sourceExecutionConvention": "contract_lot_execution_pnl_v2",
                "recipes": [],
                "samples": [],
            }
        ]
        sample_point_id = str(uuid4())
        sample_curve_factor = {
            "coordinate": "market_quote",
            "target": {
                "kind": "parallel",
                "curve": {
                    "revision": {"catalogId": catalog, "revisionId": rev_id},
                    "code": second_curve,
                },
            },
        }
        sample_axis_id = hashlib.sha256(
            json.dumps(sample_curve_factor, sort_keys=True).encode()
        ).hexdigest()
        sample_scenario_axis = {
            "id": sample_axis_id,
            "marketRevisionId": rev_id,
            "factor": sample_curve_factor,
            "points": [
                {
                    "curve": sample_curve_factor["target"]["curve"],
                    "pointId": sample_point_id,
                }
            ],
        }

        def base_policy(
            include_options: bool = False, scenario_policy: str = "vol_surface_bound_v1"
        ) -> dict[str, object]:
            pol: dict[str, object] = {
                "curveNumericalPolicy": "exact_18_fractional_abs_lt_1e24_v1",
                "riskNumericalPolicy": "exact_rational_portfolio_repricing_v1",
                "futuresConvention": "contract_lot_execution_pnl_v2",
                "swapConvention": "independent_side_financial_swap_v2",
                "rateNumericalPolicy": "rate_curve_lattice30_to_even_18_v1",
                "discountInterpolationPolicy": "log_discount_geometric_root_to_even_18_v1",
                "bumpConvention": "absolute_quote_v1",
                "bumpBasis": "trading_tick",
                "bumpTicks": 1,
            }
            if include_options:
                pol["futuresOptions"] = {
                    "numericalPolicy": CRR,
                    "scenarioPolicy": scenario_policy,
                    "observationRole": "daily_settlement",
                    "calibrationFallback": "option_settlement_at_intrinsic_v1",
                }
            return pol

        def curve_target(
            curve_code: str, bucket_month: str | None = None
        ) -> dict[str, object]:
            t: dict[str, object] = {
                "kind": "curve_vol",
                "definitionRevisionId": rev_id,
                "curve": curve_code,
            }
            if bucket_month is not None:
                t["bucketMonth"] = bucket_month
            return t

        def surf_target(sl: dict[str, str] | None = None) -> dict[str, object]:
            t: dict[str, object] = {
                "definitionRevisionId": rev_id,
                "product": product_on,
            }
            if sl is not None:
                t["slice"] = sl
            return t

        def make_job(
            *,
            vol_bumps: list[dict[str, object]] | None = None,
            vol_stress: list[dict[str, object]] | None = None,
            joint: Mapping[str, object] | None = None,
            include_atm_binding: bool = False,
            include_options: bool = False,
            scenario_policy: str = "vol_surface_bound_v1",
            option_cals: list[dict[str, object]] | None = None,
            scenario_axes: list[dict[str, object]] | None = None,
            vol_dynamics: str | None = None,
        ) -> tuple[dict[str, object], dict[str, object]]:
            frame_id = str(uuid4())
            req: dict[str, object] = {
                "context": {
                    "knowledgeMode": "retained",
                    "contextId": ctx_r,
                    "snapshotId": frame_id,
                    "convention": "trading_workspace_v1",
                },
                "bookIds": [book_id],
                "portfolioIds": [],
                "bumps": [],
                "stress": [],
                "volatilityBumps": vol_bumps or [],
                "convention": "portfolio_instrument_repricing_v1",
                "numericalPolicy": "exact_rational_portfolio_repricing_v1",
                "pricingPolicy": base_policy(include_options, scenario_policy),
                "detail": "holdings",
                "engineVersion": "engine_v1",
            }
            if vol_stress is not None:
                req["volatilityStress"] = vol_stress
            if joint is not None:
                req["joint"] = joint
            if vol_dynamics is not None:
                req["volatilityDynamics"] = vol_dynamics
            frame: dict[str, object] = {
                "id": frame_id,
                "name": "Synthetic 0489 job frame",
                "contextId": ctx_r,
                "at": frame_at,
                "businessDate": day,
                "sourceInputs": None,
                "resolvesLatestCorrection": False,
                "source": {
                    "definitionRevisionId": rev_id,
                    "referenceCatalogId": ref_catalog,
                    "referenceRevisionId": ref_revision,
                },
                "observationIds": all_pins,
                "curveContracts": frame_spec["curveContracts"],
                "frozenObservationIds": [],
                "supplementalMarkets": {},
                "swapMarketSelections": {},
                "connectedMarkets": connected_market,
                "scenarioAxes": scenario_axes or [],
                "excludedPositions": [],
                "optionCalibrations": option_cals or [],
                "ppaReadContexts": [],
                "scope": {"bookIds": [book_id], "portfolioIds": []},
            }
            if include_atm_binding:
                frame["curveVolSurfaceBindings"] = [
                    {
                        "definitionRevisionId": rev_id,
                        "curveCode": gas_curve,
                        "bindingId": cb1["id"],
                        "bindingRevision": cb1["revision"],
                        "sourceMode": "listed_surface_atm_v1",
                        "product": product_on,
                        "coordinateRule": "atm_forward_k0_v1",
                        "sliceMatchingRule": "exact_delivery_month_v1",
                    }
                ]
                frame["volSurfaceBindings"] = [
                    {
                        "definitionRevisionId": rev_id,
                        "product": product_on,
                        "bindingId": prod_bind["id"],
                        "bindingRevision": prod_bind["revision"],
                        "definitionId": def_id,
                        "definitionVersion": def_ver,
                        "surfaceRevisionId": surf_id,
                        "model": MODEL,
                        "solverPolicy": CRR,
                    }
                ]
            return req, frame

        def submit(
            req: dict[str, object],
            frame: dict[str, object],
            expect_error: str | None = None,
        ) -> dict[str, object] | None:
            stmt = f"risk.submit('{catalog}','{uuid4()}','{ctx_r}','{rev_id}','{frame_at}'::timestamptz,{jlit(req)},{jlit(frame)})"
            if expect_error is None:
                return json.loads(
                    as_user("risk", bound(ctx_r) + f"SELECT {stmt}::text;")
                )
            as_user(
                "risk",
                bound(ctx_r) + rejection(f"PERFORM {stmt}", expect_error),
                end="ROLLBACK",
            )
            return None

        # Job A: Direct curve_vol whole-curve & monthly bucket bumps + stress WITHOUT vol_surface_bound_v1 or listed options!
        req_a, frm_a = make_job(
            vol_bumps=[
                {
                    "target": curve_target(second_curve),
                    "basis": "absolute",
                    "size": "0.01",
                    "convention": "absolute_annualized_volatility_symmetric_v1",
                },
                {
                    "target": curve_target(second_curve, "2027-01"),
                    "basis": "absolute",
                    "size": "0.01",
                    "convention": "absolute_annualized_volatility_symmetric_v1",
                },
                {
                    "target": curve_target(second_curve, "2027-02"),
                    "basis": "relative",
                    "size": "0.05",
                    "convention": "relative_annualized_volatility_symmetric_v1",
                },
            ],
            vol_stress=[
                {
                    "target": curve_target(second_curve, "2027-01"),
                    "size": "0.02",
                    "convention": "absolute_annualized_volatility_parent_additive_v1",
                },
            ],
        )
        job_a = submit(req_a, frm_a)
        assert job_a is not None
        check(
            "direct curve_vol whole-curve & monthly bucket shocks admit without vol_surface_bound_v1",
            job_a["shocks"] == 3,
            job_a,
        )

        # Refusals on curve_vol targets: model_parameter, invalid bucketMonth, duplicate target.
        submit(
            *make_job(
                vol_bumps=[
                    {
                        "target": curve_target(second_curve),
                        "basis": "model_parameter",
                        "size": "0.01",
                        "convention": "model_parameter_volatility_symmetric_v1",
                        "parameter": "a",
                    }
                ]
            ),
            expect_error="risk_axis_input",
        )
        submit(
            *make_job(
                vol_bumps=[
                    {
                        "target": curve_target(second_curve, "2027-13"),
                        "basis": "absolute",
                        "size": "0.01",
                        "convention": "absolute_annualized_volatility_symmetric_v1",
                    }
                ]
            ),
            expect_error="risk_axis_input",
        )
        submit(
            *make_job(
                vol_bumps=[
                    {
                        "target": curve_target(second_curve, "2027-01"),
                        "basis": "absolute",
                        "size": "0.01",
                        "convention": "absolute_annualized_volatility_symmetric_v1",
                    },
                    {
                        "target": curve_target(second_curve, "2027-01"),
                        "basis": "absolute",
                        "size": "0.02",
                        "convention": "absolute_annualized_volatility_symmetric_v1",
                    },
                ]
            ),
            expect_error="risk_axis_input",
        )
        check(
            "curve_vol refuses model_parameter, invalid bucketMonth, and duplicate bucket bumps",
            True,
        )

        # Job B: ATM-bound curve (listed_surface_atm_v1) with ZERO held listed options (no pricingPolicy.futuresOptions!).
        req_b, frm_b = make_job(
            vol_bumps=[
                {
                    "target": surf_target(),
                    "basis": "absolute",
                    "size": "0.01",
                    "convention": "absolute_annualized_volatility_symmetric_v1",
                },
                {
                    "target": surf_target(slice_fit),
                    "basis": "model_parameter",
                    "size": "0.01",
                    "convention": "model_parameter_volatility_symmetric_v1",
                    "parameter": "a",
                },
                {
                    "target": surf_target(slice_fit),
                    "basis": "model_parameter",
                    "size": "0.05",
                    "convention": "model_parameter_volatility_symmetric_v1",
                    "parameter": "b",
                },
            ],
            include_atm_binding=True,
            vol_dynamics="sticky_moneyness_model_v1",
        )
        job_b = submit(req_b, frm_b)
        assert job_b is not None
        job_b_id = str(job_b["jobId"])
        pin_curve_row = query_text(
            f"SELECT binding_id||'|'||binding_revision||'|'||source_mode||'|'||product_code FROM risk.job_curve_vol_bindings WHERE(catalog_id,job_id)=('{catalog}','{job_b_id}');"
        )
        pin_surf_row = query_text(
            f"SELECT binding_id||'|'||surface_revision_id FROM risk.job_vol_surfaces WHERE(catalog_id,job_id)=('{catalog}','{job_b_id}');"
        )
        check(
            "ATM-bound curve with zero held listed options pins both risk.job_curve_vol_bindings and risk.job_vol_surfaces",
            pin_curve_row == f"{cb1['id']}|1|listed_surface_atm_v1|nymex_on"
            and pin_surf_row == f"{prod_bind['id']}|{surf_id}",
            (pin_curve_row, pin_surf_row),
        )

        # Refusals on ATM-bound curve job: shocking bound curve as curve_vol -> curve_vol_surface_bound_target; gap slice -> risk_job_input; collinear -> vol_surface_shock_collinear.
        submit(
            *make_job(
                vol_bumps=[
                    {
                        "target": curve_target(gas_curve),
                        "basis": "absolute",
                        "size": "0.01",
                        "convention": "absolute_annualized_volatility_symmetric_v1",
                    }
                ],
                include_atm_binding=True,
            ),
            expect_error="curve_vol_surface_bound_target",
        )
        submit(
            *make_job(
                vol_bumps=[
                    {
                        "target": surf_target(slice_gap),
                        "basis": "absolute",
                        "size": "0.01",
                        "convention": "absolute_annualized_volatility_symmetric_v1",
                    }
                ],
                include_atm_binding=True,
            ),
            expect_error="risk_job_input",
        )
        submit(
            *make_job(
                vol_bumps=[
                    {
                        "target": surf_target(slice_fit),
                        "basis": "absolute",
                        "size": "0.01",
                        "convention": "absolute_annualized_volatility_symmetric_v1",
                    },
                    {
                        "target": surf_target(slice_fit),
                        "basis": "model_parameter",
                        "size": "0.01",
                        "convention": "model_parameter_volatility_symmetric_v1",
                        "parameter": "a",
                    },
                ],
                include_atm_binding=True,
            ),
            expect_error="vol_surface_shock_collinear",
        )
        check(
            "ATM-bound curve refuses curve_vol_surface_bound_target, unfitted gap slice, and collinear absolute+a bumps",
            True,
        )

        # Job C1: Joint derivatives Vanna/Volga (mixed curve bump + curve_vol bucket volatilityBump).
        tol = {"absolute": "1", "relative": "0.05"}
        joint_vanna = {
            "convention": "portfolio_joint_risk_v1",
            "scenarios": None,
            "derivatives": {
                "convention": "exact_central_half_nominal_double_v1",
                "axes": [
                    {
                        "id": "price_axis",
                        "bump": {
                            "factor": sample_curve_factor,
                            "size": "0.5",
                            "convention": "absolute_curve_coordinate_symmetric_v1",
                        },
                        "deltaTolerance": tol,
                        "gammaTolerance": tol,
                    },
                    {
                        "id": "vol_axis",
                        "volatilityBump": {
                            "target": curve_target(second_curve, "2027-01"),
                            "basis": "absolute",
                            "size": "0.01",
                            "convention": "absolute_annualized_volatility_symmetric_v1",
                        },
                        "deltaTolerance": tol,
                        "gammaTolerance": tol,
                    },
                ],
                "mixed": [
                    {
                        "id": "vanna_pair",
                        "firstAxis": "price_axis",
                        "secondAxis": "vol_axis",
                        "tolerance": tol,
                    }
                ],
            },
        }
        job_c1 = submit(
            *make_job(joint=joint_vanna, scenario_axes=[sample_scenario_axis])
        )
        assert job_c1 is not None
        check(
            "joint derivatives mixed curve + curve_vol Vanna/Volga job admits cleanly",
            True,
        )

        # Job C2: Pure-volatility joint derivatives (ZERO curve bumps, ZERO scenarioAxes, listed surface Volga + Cross-Volga!).
        joint_volga = {
            "convention": "portfolio_joint_risk_v1",
            "scenarios": None,
            "derivatives": {
                "convention": "exact_central_half_nominal_double_v1",
                "axes": [
                    {
                        "id": "surf_vol",
                        "volatilityBump": {
                            "target": surf_target(slice_fit),
                            "basis": "absolute",
                            "size": "0.01",
                            "convention": "absolute_annualized_volatility_symmetric_v1",
                        },
                        "deltaTolerance": tol,
                        "gammaTolerance": tol,
                    },
                    {
                        "id": "curve_vol",
                        "volatilityBump": {
                            "target": curve_target(second_curve, "2027-01"),
                            "basis": "absolute",
                            "size": "0.01",
                            "convention": "absolute_annualized_volatility_symmetric_v1",
                        },
                        "deltaTolerance": tol,
                        "gammaTolerance": tol,
                    },
                ],
                "mixed": [
                    {
                        "id": "cross_volga",
                        "firstAxis": "surf_vol",
                        "secondAxis": "curve_vol",
                        "tolerance": tol,
                    }
                ],
            },
        }
        job_c2 = submit(*make_job(joint=joint_volga, include_atm_binding=True))
        assert job_c2 is not None
        check(
            "pure-volatility joint derivatives (0 curve bumps, 0 scenarioAxes) admits cleanly",
            True,
        )

        # Joint derivative refusals: both bump & volatilityBump, neither, amount*2 >= 1, odd 18th digit, collinear.
        bad_both = {
            "convention": "portfolio_joint_risk_v1",
            "scenarios": None,
            "derivatives": {
                "convention": "exact_central_half_nominal_double_v1",
                "axes": [
                    {
                        "id": "bad",
                        "bump": {
                            "factor": sample_curve_factor,
                            "size": "0.5",
                            "convention": "absolute_curve_coordinate_symmetric_v1",
                        },
                        "volatilityBump": {
                            "target": curve_target(second_curve),
                            "basis": "absolute",
                            "size": "0.01",
                            "convention": "absolute_annualized_volatility_symmetric_v1",
                        },
                        "deltaTolerance": tol,
                        "gammaTolerance": tol,
                    }
                ],
                "mixed": [],
            },
        }
        submit(
            *make_job(joint=bad_both, scenario_axes=[sample_scenario_axis]),
            expect_error="risk_joint_input",
        )
        bad_double = {
            "convention": "portfolio_joint_risk_v1",
            "scenarios": None,
            "derivatives": {
                "convention": "exact_central_half_nominal_double_v1",
                "axes": [
                    {
                        "id": "too_big",
                        "volatilityBump": {
                            "target": curve_target(second_curve),
                            "basis": "absolute",
                            "size": "0.5",
                            "convention": "absolute_annualized_volatility_symmetric_v1",
                        },
                        "deltaTolerance": tol,
                        "gammaTolerance": tol,
                    }
                ],
                "mixed": [],
            },
        }
        submit(*make_job(joint=bad_double), expect_error="risk_joint_input")
        bad_collinear_joint = {
            "convention": "portfolio_joint_risk_v1",
            "scenarios": None,
            "derivatives": {
                "convention": "exact_central_half_nominal_double_v1",
                "axes": [
                    {
                        "id": "v1",
                        "volatilityBump": {
                            "target": surf_target(slice_fit),
                            "basis": "absolute",
                            "size": "0.01",
                            "convention": "absolute_annualized_volatility_symmetric_v1",
                        },
                        "deltaTolerance": tol,
                        "gammaTolerance": tol,
                    },
                    {
                        "id": "v2",
                        "volatilityBump": {
                            "target": surf_target(slice_fit),
                            "basis": "model_parameter",
                            "size": "0.01",
                            "convention": "model_parameter_volatility_symmetric_v1",
                            "parameter": "a",
                        },
                        "deltaTolerance": tol,
                        "gammaTolerance": tol,
                    },
                ],
                "mixed": [],
            },
        }
        submit(
            *make_job(joint=bad_collinear_joint, include_atm_binding=True),
            expect_error="vol_surface_shock_collinear",
        )
        check(
            "joint derivatives refuses dual bump/volBump, amount*2>=1, and collinear absolute+a axes",
            True,
        )

        # Job D: Joint named scenarios with surfaceVolatility shifts (listed surface + curve_vol bucket).
        joint_named = {
            "convention": "portfolio_joint_risk_v1",
            "derivatives": None,
            "scenarios": {
                "id": "curve_vol_stress_pack",
                "version": "v1",
                "convention": "independent_joint_absolute_curve_scenarios_v1",
                "scenarios": [
                    {
                        "id": "winter_vol_spike",
                        "label": "Winter Vol Spike",
                        "shifts": [],
                        "surfaceVolatility": [
                            {
                                "target": surf_target(slice_fit),
                                "size": "0.05",
                                "convention": "absolute_annualized_volatility_parent_additive_v1",
                            },
                            {
                                "target": curve_target(second_curve, "2027-01"),
                                "size": "0.1",
                                "convention": "relative_annualized_volatility_parent_multiplicative_v1",
                            },
                        ],
                    }
                ],
            },
        }
        job_d = submit(*make_job(joint=joint_named, include_atm_binding=True))
        assert job_d is not None
        check("joint named scenario with surfaceVolatility shifts admits cleanly", True)

        # A native request can omit the retained bindings even when a required curve is bound.
        # Its worker must refuse before reading direct marks, using the job's certified cut.
        missing_request, missing_frame = make_job(scenario_axes=[sample_scenario_axis])
        missing_request["bumps"] = [{"factor": sample_curve_factor, "size": "0.5", "convention": "absolute_curve_coordinate_symmetric_v1"}]
        missing_pins = submit(missing_request, missing_frame)
        assert missing_pins is not None
        missing_pins_id = str(missing_pins["jobId"])
        old_request, old_frame = make_job(scenario_axes=[sample_scenario_axis])
        old_request["bumps"] = [{"factor": sample_curve_factor, "size": "0.5", "convention": "absolute_curve_coordinate_symmetric_v1"}]
        old_request["context"]["contextId"] = ctx_before_curve_binding
        old_frame["contextId"] = ctx_before_curve_binding
        old_job = json.loads(as_user("risk", bound(ctx_before_curve_binding) + f"SELECT risk.submit('{catalog}','{uuid4()}','{ctx_before_curve_binding}','{rev_id}','{frame_at}'::timestamptz,{jlit(old_request)},{jlit(old_frame)})::text;"))
        old_job_id = str(old_job["jobId"])
        as_user("risk",rejection(f"PERFORM risk.require_unbound_curve_volatility('{catalog}','{rev_id}',ARRAY[{literal(gas_curve)}]::text[])",None,"42501"),end="ROLLBACK")
        as_worker(rejection(f"PERFORM risk.require_unbound_curve_volatility('{catalog}','{rev_id}',ARRAY[{literal(gas_curve)}]::text[])","risk_job_denied","42501"),end="ROLLBACK")
        checked_missing_pins = False
        checked_old_cut = False

        # Advance curve binding to rev 2 (explicit unbind back to direct_curve_marks_v1) AFTER Job B/C2/D submission!
        ctx_cb2 = capture("approver")
        cb2 = json.loads(
            as_user(
                "approver",
                f"SELECT security.record_curve_vol_surface_binding('{catalog}','{ctx_cb2}','{frame_at}'::timestamptz,"
                f"{jlit({'requestId': str(uuid4()), 'owner': gas_owner, 'expectedRevision': 1, 'sourceMode': 'direct_curve_marks_v1', 'product': None, 'coordinateRule': None, 'sliceMatchingRule': None, 'effectiveAt': frame_at, 'reason': 'Unbind back to direct marks'})})::text;",
            )
        )
        check(
            "explicit unbinding back to direct_curve_marks_v1 records rev 2",
            cb2["revision"] == 2 and cb2["sourceMode"] == "direct_curve_marks_v1",
            cb2,
        )

        # Worker claims all queued jobs and replays risk.read_job_curve_vol_bindings + risk.read_job_vol_surfaces!
        replayed_atm = 0
        replayed_total = 0
        checked_fence = False
        while True:
            claimed_raw = as_worker(
                "SELECT coalesce(risk.claim(60,'engine_v1')::text,'');"
            )
            if not claimed_raw:
                break
            claimed = json.loads(claimed_raw)
            jid, tok = claimed["jobId"], claimed["leaseToken"]
            cbinds = json.loads(
                as_worker(
                    f"SELECT risk.read_job_curve_vol_bindings('{jid}','{tok}')::text;"
                )
            )
            if jid == old_job_id:
                assert cbinds == [], cbinds
                as_worker(f"SELECT risk.bind('{jid}','{tok}');SELECT risk.require_unbound_curve_volatility('{catalog}','{rev_id}',ARRAY[{literal(gas_curve)}]::text[]);",end="ROLLBACK")
                checked_old_cut = True
            elif jid == missing_pins_id:
                assert cbinds == [], cbinds
                binding = f"SELECT risk.bind('{jid}','{tok}');"
                as_worker(binding + rejection(
                    f"PERFORM risk.require_unbound_curve_volatility('{catalog}','{rev_id}',ARRAY[{literal(gas_curve)}]::text[])",
                    "risk_job_input"), end="ROLLBACK")
                as_worker(binding + f"SELECT risk.require_unbound_curve_volatility('{catalog}','{rev_id}',ARRAY[{literal(second_curve)}]::text[]);", end="ROLLBACK")
                for bad_catalog,bad_revision in [(str(uuid4()),rev_id),(catalog,str(uuid4()))]:
                    as_worker(binding + rejection(f"PERFORM risk.require_unbound_curve_volatility('{bad_catalog}','{bad_revision}',ARRAY[{literal(second_curve)}]::text[])","risk_job_input"),end="ROLLBACK")
                checked_missing_pins = True
            elif jid in (job_b_id, str(job_c2["jobId"]), str(job_d["jobId"])):
                assert (
                    len(cbinds) == 1
                    and cbinds[0]["bindingId"] == cb1["id"]
                    and cbinds[0]["bindingRevision"] == 1
                ), cbinds
                surfs = json.loads(
                    as_worker(
                        f"SELECT risk.read_job_vol_surfaces('{jid}','{tok}')::text;"
                    )
                )
                assert len(surfs) == 1 and surfs[0]["surfaceRevisionId"] == surf_id, (
                    surfs
                )
                replayed_atm += 1
                if not checked_fence:
                    as_worker(
                        rejection(
                            f"PERFORM risk.read_job_curve_vol_bindings('{jid}','{uuid4()}')",
                            "risk_job_fence",
                            "42501",
                        ),
                        end="ROLLBACK",
                    )
                    checked_fence = True
            else:
                assert cbinds == [], cbinds
            as_worker(f"SELECT risk.finish('{jid}','{tok}',NULL,'cancelled');")
            replayed_total += 1
        check("worker refuses omitted active bindings but permits future-effective and old-cut unbound curves", checked_missing_pins and checked_old_cut)
        check(
            "worker replays pinned rev-1 curve bindings & surfaces immutably after post-submit unbinding and enforces lease fencing",
            replayed_total == 7 and replayed_atm == 3 and checked_fence,
            (replayed_total, replayed_atm, checked_fence),
        )

        # Policy safety regression: held listed option under option_implied_volatility_held_v1 on nymex_on STILL refuses listed-surface shock even if gas_curve is ATM-bound to nymex_on!
        opt_series_code = query_text(
            f"SELECT code FROM ref_data.futures_option_series WHERE(catalog_id,revision_id,product_code)=('{ref_catalog}','{ref_revision}','nymex_on') LIMIT 1;"
        )
        assert opt_series_code, "Expected seeded nymex_on option series"
        # Re-bind gas_curve to nymex_on at rev 3 to test mixed held-IV listed option + ATM curve binding.
        ctx_cb3 = capture("approver")
        cb3 = json.loads(
            as_user(
                "approver",
                f"SELECT security.record_curve_vol_surface_binding('{catalog}','{ctx_cb3}','{frame_at}'::timestamptz,"
                f"{jlit({**cb1_body, 'requestId': str(uuid4()), 'expectedRevision': 2, 'effectiveAt': frame_at, 'reason': 'Rebind for policy guard check'})})::text;",
            )
        )
        ctx_r = capture("risk")
        req_mix, frm_mix = make_job(
            vol_bumps=[
                {
                    "target": surf_target(slice_fit),
                    "basis": "absolute",
                    "size": "0.01",
                    "convention": "absolute_annualized_volatility_symmetric_v1",
                }
            ],
            include_atm_binding=True,
            include_options=True,
            scenario_policy="option_implied_volatility_held_v1",
            option_cals=[
                {
                    "instrumentId": str(uuid4()),
                    "series": {
                        "revision": {
                            "catalogId": ref_catalog,
                            "revisionId": ref_revision,
                        },
                        "code": opt_series_code,
                    },
                    "numericalPolicy": CRR,
                    "scenarioPolicy": "option_implied_volatility_held_v1",
                    "baseFutures": "3.2",
                    "settlement": "0.1",
                    "discountToExpiry": "1",
                    "mode": "solved",
                    "volatility": "0.4",
                }
            ],
        )
        curve_bindings_mix = frm_mix["curveVolSurfaceBindings"]
        assert isinstance(curve_bindings_mix, list) and len(curve_bindings_mix) == 1
        curve_bindings_mix[0]["bindingId"] = cb3["id"]
        curve_bindings_mix[0]["bindingRevision"] = cb3["revision"]
        submit(req_mix, frm_mix, expect_error="vol_surface_shock_policy")
        check(
            "held listed option under option_implied_volatility_held_v1 still refuses listed-surface shock with vol_surface_shock_policy even with ATM-bound curve",
            True,
        )

        # High #3 regression: omitting curveVolSurfaceBindings while gas_curve is actively bound (rev 3) STILL refuses curve_vol shock with curve_vol_surface_bound_target!
        req_omit, frm_omit = make_job(
            vol_bumps=[
                {
                    "target": curve_target(gas_curve, "2026-12"),
                    "basis": "absolute",
                    "size": "0.01",
                    "convention": "absolute_annualized_volatility_symmetric_v1",
                }
            ],
            include_atm_binding=False,
        )
        submit(req_omit, frm_omit, expect_error="curve_vol_surface_bound_target")
        check(
            "omitting curveVolSurfaceBindings on an actively ATM-bound curve still refuses curve_vol shock with curve_vol_surface_bound_target",
            True,
        )

        # Medium #8 regression: duplicate listed-surface shocks differing only in product UUID hex case are refused as risk_axis_input!
        product_on_upper = {
            **product_on,
            "referenceCatalogId": product_on["referenceCatalogId"].upper(),
        }
        req_case, frm_case = make_job(
            vol_bumps=[
                {
                    "target": surf_target(slice_fit),
                    "basis": "absolute",
                    "size": "0.01",
                    "convention": "absolute_annualized_volatility_symmetric_v1",
                },
                {
                    "target": {
                        "definitionRevisionId": rev_id,
                        "product": product_on_upper,
                        "slice": slice_fit,
                    },
                    "basis": "absolute",
                    "size": "0.02",
                    "convention": "absolute_annualized_volatility_symmetric_v1",
                },
            ],
            include_atm_binding=True,
        )
        curve_bindings_case = frm_case["curveVolSurfaceBindings"]
        assert isinstance(curve_bindings_case, list) and len(curve_bindings_case) == 1
        curve_bindings_case[0]["bindingId"] = cb3["id"]
        curve_bindings_case[0]["bindingRevision"] = cb3["revision"]
        submit(req_case, frm_case, expect_error="risk_axis_input")
        check(
            "duplicate listed-surface shocks differing only in UUID hex case are refused with risk_axis_input",
            True,
        )

        # D238: a repeated historical fact is a no-op even when it is not the head.
        ctx_h2 = capture("approver")
        publication_before = query_text(f"SELECT count(*)::text||','||coalesce(max(publication_order),0)::text FROM trading.publications WHERE catalog_id='{catalog}';")
        duplicate_shock_body = {**rec1_body, "requestId": str(uuid4()), "expectedRevision": 0, "reason": "Repeat original default"}
        duplicate_shock = json.loads(as_user("approver", f"SELECT security.record_curve_vol_shock_default('{catalog}','{ctx_h2}','{frame_at}'::timestamptz,{jlit(duplicate_shock_body)})::text;"))
        check("historical shock fact returns original revision without changing head", duplicate_shock["id"] == rec1["id"] and duplicate_shock["revision"] == 1 and duplicate_shock["changed"] is False, duplicate_shock)
        duplicate_binding_body = {**cb1_body, "requestId": str(uuid4()), "expectedRevision": 0, "reason": "Repeat original binding"}
        duplicate_binding = json.loads(as_user("approver", f"SELECT security.record_curve_vol_surface_binding('{catalog}','{ctx_h2}','{frame_at}'::timestamptz,{jlit(duplicate_binding_body)})::text;"))
        check("historical binding fact returns original revision without changing head", duplicate_binding["id"] == cb1["id"] and duplicate_binding["revision"] == 1 and duplicate_binding["changed"] is False, duplicate_binding)
        assert query_text(f"SELECT count(*)::text||','||coalesce(max(publication_order),0)::text FROM trading.publications WHERE catalog_id='{catalog}';") == publication_before
        # Two distinct facts at one effective time followed by the earlier one must not reactivate it.
        shock3_body = {**rec1_body, "requestId": str(uuid4()), "expectedRevision": 2, "default": {"basis": "absolute", "amount": "0.02"}, "effectiveAt": t_rev2, "reason": "Same-time correction"}
        shock3 = json.loads(as_user("approver", f"SELECT security.record_curve_vol_shock_default('{catalog}','{ctx_h2}','{frame_at}'::timestamptz,{jlit(shock3_body)})::text;"))
        assert shock3["revision"] == 3 and shock3["changed"] is True
        publication_after_correction = query_text(f"SELECT count(*)::text||','||coalesce(max(publication_order),0)::text FROM trading.publications WHERE catalog_id='{catalog}';")
        same_time_shock_body = {**shock3_body, "requestId": str(uuid4()), "expectedRevision": 3, "default": {"basis": "relative", "amount": "0.05"}}
        same_time_shock = json.loads(as_user("approver", f"SELECT security.record_curve_vol_shock_default('{catalog}','{ctx_h2}','{frame_at}'::timestamptz,{jlit(same_time_shock_body)})::text;"))
        check("same-time superseded shock fact does not reactivate", same_time_shock["id"] == rec2["id"] and same_time_shock["revision"] == 2 and same_time_shock["changed"] is False, same_time_shock)
        same_time_binding_body = {**cb1_body, "requestId": str(uuid4()), "expectedRevision": 3, "sourceMode": "direct_curve_marks_v1", "product": None, "coordinateRule": None, "sliceMatchingRule": None, "effectiveAt": frame_at, "reason": "Repeat same-time direct mode"}
        same_time_binding = json.loads(as_user("approver", f"SELECT security.record_curve_vol_surface_binding('{catalog}','{ctx_h2}','{frame_at}'::timestamptz,{jlit(same_time_binding_body)})::text;"))
        check("same-time superseded binding fact does not reactivate", same_time_binding["id"] == cb2["id"] and same_time_binding["revision"] == 2 and same_time_binding["changed"] is False, same_time_binding)
        assert query_text(f"SELECT count(*)::text||','||coalesce(max(publication_order),0)::text FROM trading.publications WHERE catalog_id='{catalog}';") == publication_after_correction
        current_cut = capture("market_only_0489")
        selected_shock = json.loads(as_user("market_only_0489", f"SELECT security.read_curve_vol_shock_defaults('{catalog}','{current_cut}','{t_rev2}'::timestamptz,{jlit([gas_owner])})::text;"))[0]
        selected_binding = json.loads(as_user("market_only_0489", f"SELECT security.read_curve_vol_surface_bindings('{catalog}','{current_cut}','{frame_at}'::timestamptz,{jlit([gas_owner])})::text;"))[0]
        check("acknowledging old facts retains the latest selected correction", selected_shock["selected"]["id"] == shock3["id"] and selected_binding["selected"]["id"] == cb3["id"], (selected_shock,selected_binding))
        for bad, code in [({**cb1_body, "requestId": str(uuid4()), "expectedRevision": 3, "sourceMode": "direct_curve_marks_v1", "product": None, "coordinateRule": None, "sliceMatchingRule": None, "effectiveAt": None}, "curve_vol_surface_binding_time"), ({**cb1_body, "requestId": str(uuid4()), "expectedRevision": 2, "sourceMode": "direct_curve_marks_v1", "product": None, "coordinateRule": None, "sliceMatchingRule": None, "effectiveAt": t_rev2}, "curve_vol_surface_binding_stale")]:
            as_user("approver", rejection(f"PERFORM security.record_curve_vol_surface_binding('{catalog}','{ctx_h2}','{frame_at}'::timestamptz,{jlit(bad)})",code),end="ROLLBACK")
        check("new stale or backdated binding facts still refuse",True)
        counts = query_text(f"SELECT (SELECT count(*) FROM market_data.curve_vol_shock_defaults WHERE catalog_id='{catalog}' AND definition_revision_id='{rev_id}' AND curve_code='{gas_curve}')::text || ',' || (SELECT count(*) FROM market_data.curve_vol_surface_bindings WHERE catalog_id='{catalog}' AND definition_revision_id='{rev_id}' AND curve_code='{gas_curve}')::text;")
        check("duplicate facts add no shock or binding revisions", counts == "3,3", counts)
        for body, outcome, status_fn in [(duplicate_shock_body, duplicate_shock, "curve_vol_shock_default_status"), (duplicate_binding_body, duplicate_binding, "curve_vol_surface_binding_status"), (same_time_shock_body, same_time_shock, "curve_vol_shock_default_status"), (same_time_binding_body, same_time_binding, "curve_vol_surface_binding_status")]:
            status = json.loads(as_user("approver", f"SELECT security.{status_fn}('{catalog}','{body['requestId']}')::text;"))
            assert status["state"] == "recorded" and status["outcome"] == outcome
            writer = "record_curve_vol_shock_default" if status_fn == "curve_vol_shock_default_status" else "record_curve_vol_surface_binding"
            replay = json.loads(as_user("approver", f"SELECT security.{writer}('{catalog}','{ctx_h2}','{frame_at}'::timestamptz,{jlit(body)})::text;"))
            assert replay == outcome, (replay,outcome)
            changed_body = {**body, "reason": "Changed replay payload"}
            conflict = "curve_vol_shock_default_request_conflict" if status_fn == "curve_vol_shock_default_status" else "curve_vol_surface_binding_request_conflict"
            as_user("approver", rejection(f"PERFORM security.{writer}('{catalog}','{ctx_h2}','{frame_at}'::timestamptz,{jlit(changed_body)})",conflict),end="ROLLBACK")
        check("duplicate commands retain their original outcomes for retry", True)

        print("Curve volatility term structure SQL checks passed.")
    finally:
        if startup_attempted:
            subprocess.run(
                [str(pg_bin / "pg_ctl"), "-D", str(data), "-m", "fast", "stop"],
                capture_output=True,
                env=env,
                cwd=SOURCE,
                check=False,
            )
        if owned.exists() and (owned / ".check-owned").read_text().strip() == marker:
            shutil.rmtree(owned)


if __name__ == "__main__":
    main()
