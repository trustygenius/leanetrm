#!/usr/bin/env python3
"""Native PostgreSQL 19 qualification for D512 Increment 7 (D575, migration 0539).

Verifies off-anchor / OTC volatility surface coordinate policies
(strike_interpolation_policy, strike_extrapolation_policy, time_interpolation_policy)
on market_data.vol_surface_definition_versions:
- predecessor SHA-256 function guard refusal on drift,
- clean upgrade over populated pre-0539 definitions with zero synthetic backfill,
- byte-identical D238 save replay continuity when the new fields are omitted,
- explicit strike extrapolation requirement and static-arbitrage refuse-policy guardrail
  at both SQL function and table CHECK constraint layers,
- draft creation, draft editing, branching from published versions, and echoing across
  every definition, binding, surface, library, fit-definition and worker reader.
"""

import argparse
import hashlib
import json
import os
import shlex
import shutil
import subprocess
import tempfile
from collections.abc import Mapping
from pathlib import Path
from uuid import uuid4

from check_risk_jobs_db import provision_worker
from exchange_fixture import fixture as exchange
from native_read_transport import NativeReadTransport
from preview_fixture import fixture as baseline
from seed_fixture_market import load_market

SOURCE = Path(__file__).resolve().parents[1]
QUAD = "smile_quadratic_log_moneyness_v1"
SVI = "smile_svi_raw_v1"
CRR = "american_futures_option_crr_v1"
MIGRATION = "0539_vol_surface_otc_coordinates.sql"

parser = argparse.ArgumentParser(
    description="Qualify 0539 off-anchor / OTC volatility surface coordinate policies migration."
)
parser.add_argument("--pg-bin", type=Path, required=True)
PG = parser.parse_args().pg_bin.resolve()

env = {k: v for k, v in os.environ.items() if not k.startswith("PG")}
env["PGTZ"] = "UTC"
owned = Path(tempfile.mkdtemp(prefix="openetrm-vol-otc-", dir="/tmp")).resolve()
data = owned / "data"
marker = str(uuid4())
(owned / ".check-owned").write_text(marker)
port = "55525"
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
transport: NativeReadTransport | None = None


def query(sql: str, checked: bool = True) -> str | subprocess.CompletedProcess[str]:
    """Run SQL against the disposable PostgreSQL 19 cluster."""
    r = subprocess.run(
        psql,
        check=False,
        input=transport.prepare(sql) if transport else sql,
        text=True,
        capture_output=True,
        env=env,
        timeout=240,
        cwd=SOURCE,
    )
    if checked and r.returncode:
        raise RuntimeError(r.stderr)
    if transport and r.returncode == 0:
        r.stdout = transport.receive(r.stdout)
    return r.stdout.strip() if checked else r


def qstr(sql: str) -> str:
    """Run a checked SQL query and return stripped stdout text."""
    result = query(sql, checked=True)
    assert isinstance(result, str)
    return result


def literal(value: object) -> str:
    """Format a scalar SQL single-quoted string literal."""
    return "'" + str(value).replace("'", "''") + "'"


def jlit(value: object) -> str:
    """Serialize a Python value as a PostgreSQL jsonb literal."""
    return literal(json.dumps(value)) + "::jsonb"


def digest(surface: Mapping[str, object]) -> str:
    """Compute canonical SHA-256 hex digest of a surface JSON object."""
    return hashlib.sha256(json.dumps(surface, sort_keys=True).encode()).hexdigest()


def check(name: str, condition: bool, actual: object = None) -> None:
    """Assert a qualification invariant and log PASS on success."""
    assert condition, f"{name}: {actual}"
    print("PASS " + name, flush=True)


def rejection(body: str, code: str | None = None, state: str = "P0001") -> str:
    """Build a PL/pgSQL DO block asserting a specific SQLSTATE and message."""
    guard = "" if code is None else f"IF SQLERRM<>{literal(code)} THEN RAISE;END IF;"
    return f"DO $$ BEGIN {body};RAISE EXCEPTION 'Expected rejection';EXCEPTION WHEN SQLSTATE '{state}' THEN {guard}END $$;"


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
                ]
            ),
            "start",
        ],
        check=True,
        capture_output=True,
        env=env,
        cwd=SOURCE,
    )

    migrations = sorted((SOURCE / "db" / "migrations").glob("*.sql"))
    mig_idx = next(i for i, p in enumerate(migrations) if p.name == MIGRATION)
    pre_migs = migrations[:mig_idx]
    post_migs = migrations[mig_idx:]

    # Apply bootstrap + all migrations strictly before 0539.
    qstr((SOURCE / "db" / "bootstrap.sql").read_text())
    for p in pre_migs:
        qstr(p.read_text())

    # 1. Verify predecessor SHA-256 guard refuses drifted helper before 0539 applies.
    drift = query(
        "BEGIN;"
        "ALTER FUNCTION security.read_vol_surface_definitions(uuid,uuid) SET TimeZone='America/New_York';"
        + (SOURCE / "db" / "migrations" / MIGRATION)
        .read_text()
        .replace("BEGIN;", "")
        .replace("COMMIT;", "")
        + "ROLLBACK;",
        checked=False,
    )
    assert isinstance(drift, subprocess.CompletedProcess)
    check(
        "0539 migration guard refuses drifted predecessor function definition or config",
        drift.returncode != 0
        and "vol_surface_otc_coordinates_upgrade: unexpected helper" in drift.stderr,
        drift.stderr,
    )

    transport = NativeReadTransport()
    reference, market, security, baseline_manifest = baseline(SOURCE)
    qstr(reference)
    security = load_market(query, market, security, baseline_manifest)
    if security.strip():
        qstr(security)
    reference, market, security, trading, manifest = exchange(SOURCE)
    qstr(reference)
    security = load_market(query, market, security, manifest)
    if security.strip():
        qstr(security)
    qstr(trading)

    catalog, tenant, workspace = (
        manifest[k] for k in ("catalogId", "tenantId", "workspaceId")
    )
    issuer = manifest["identityIssuer"]
    ref_catalog, ref_revision = (
        manifest["referenceCatalogId"],
        manifest["referenceRevisionId"],
    )
    rev_id = manifest["revisionId"]
    frame_spec = next(f for f in manifest["frames"] if f["at"].startswith("2026-10-16"))
    frame_at = frame_spec["at"]
    day = frame_at[:10]
    product_on = {
        "referenceCatalogId": ref_catalog,
        "referenceRevisionId": ref_revision,
        "code": "nymex_on",
    }
    product_lo = {
        "referenceCatalogId": ref_catalog,
        "referenceRevisionId": ref_revision,
        "code": "nymex_lo",
    }
    obs_rows = [
        row.split("|")
        for row in qstr(
            f"SELECT id||'|'||series_id FROM market_data.observations "
            f"WHERE(catalog_id,definition_revision_id,observed_at)=('{catalog}','{rev_id}','{frame_at}') ORDER BY id LIMIT 2;"
        ).splitlines()
    ]
    pins = [obs_rows[0][0], obs_rows[1][0]]
    all_pins = list(dict.fromkeys(list(frame_spec["observationIds"]) + pins))
    book_id = qstr(
        f"SELECT id FROM trading.books WHERE catalog_id='{catalog}' ORDER BY id LIMIT 1;"
    )
    trader_id = qstr(
        f"SELECT principal_id FROM security.identity_bindings WHERE issuer='{issuer}' AND subject='trader';"
    )

    worker_login = "preview_risk_worker"
    provision_worker(query, manifest, worker_login)
    fitter_role, fitter_grant = str(uuid4()), str(uuid4())
    qstr(
        f"INSERT INTO security.roles VALUES('{fitter_role}','synthetic_vol_otc_fitter','Synthetic vol OTC fitter');"
        f"INSERT INTO security.role_permissions VALUES('{fitter_role}','PublishMarketData');"
        f"INSERT INTO security.role_grants VALUES('{fitter_grant}','{trader_id}','{fitter_role}','{tenant}','{workspace}',clock_timestamp(),'9999-12-31',false);"
    )

    def as_user(subject: str, sql: str, end: str = "COMMIT") -> str:
        """Execute SQL under a freshly issued interactive user context."""
        token = qstr(
            f"SET SESSION AUTHORIZATION preview_authenticator;SELECT security.issue_context("
            f"'{issuer}','{subject}','human_interactive','{tenant}','{workspace}',NULL,'preview_runtime',60);"
        )
        return qstr(
            f"SET SESSION AUTHORIZATION preview_runtime;BEGIN;SELECT security.use_context('{token}');{sql}{end};"
        )

    def as_worker(sql: str) -> str:
        """Execute SQL under the provisioned background risk-worker login."""
        return qstr(f"SET SESSION AUTHORIZATION {worker_login};BEGIN;{sql}COMMIT;")

    def capture(subject: str = "approver") -> str:
        """Resolve an operation context id for the named subject."""
        return as_user(
            subject,
            f"SELECT security.resolve_operation_context('{catalog}','{day}',NULL);",
        )

    def bound(ctx: str) -> str:
        """Bind market and trading contexts for subsequent security calls."""
        return f"SELECT security.use_market_context('{catalog}','{ctx}');SELECT security.use_trading_context('{catalog}','{frame_at}');"

    # 2. Seed populated pre-0539 quadratic and Raw SVI definitions BEFORE applying 0539.
    pre_quad_req = str(uuid4())
    pre_quad_body = {
        "requestId": pre_quad_req,
        "definition": {
            "code": "on_pre_0539_quad",
            "name": "ON Pre 0539 Quad",
            "product": product_on,
            "model": QUAD,
            "solverPolicy": CRR,
        },
        "id": None,
        "version": None,
        "generation": None,
        "expectedState": None,
    }
    pre_quad = json.loads(
        as_user(
            "editor",
            f"SELECT security.save_vol_surface_definition('{catalog}',{jlit(pre_quad_body)})::text;",
        )
    )
    as_user(
        "approver",
        f"SELECT security.publish_vol_surface_definition('{catalog}',"
        f"{jlit({'requestId': str(uuid4()), 'id': pre_quad['id'], 'version': 1, 'generation': 1, 'shockDefault': {'basis': 'absolute', 'amount': '0.01'}})})::text;",
    )

    pre_svi_req = str(uuid4())
    pre_svi_body = {
        "requestId": pre_svi_req,
        "definition": {
            "code": "on_pre_0539_svi",
            "name": "ON Pre 0539 SVI",
            "product": product_on,
            "model": SVI,
            "solverPolicy": CRR,
            "transportWingRule": "model_continuation_v1",
            "arbitragePolicy": "refuse",
        },
        "id": None,
        "version": None,
        "generation": None,
        "expectedState": None,
    }
    pre_svi = json.loads(
        as_user(
            "editor",
            f"SELECT security.save_vol_surface_definition('{catalog}',{jlit(pre_svi_body)})::text;",
        )
    )
    as_user(
        "approver",
        f"SELECT security.publish_vol_surface_definition('{catalog}',"
        f"{jlit({'requestId': str(uuid4()), 'id': pre_svi['id'], 'version': 1, 'generation': 1, 'shockDefault': {'basis': 'absolute', 'amount': '0.01'}})})::text;",
    )

    # Apply 0539 (and any subsequent migrations) as preview_owner.
    qstr(
        "SET SESSION AUTHORIZATION preview_owner;\n"
        + "\n".join(p.read_text() for p in post_migs)
    )
    check(
        "0539_vol_surface_otc_coordinates.sql applies cleanly over populated pre-0539 definitions",
        True,
    )

    # Verify owner preservation on all 9 updated functions.
    bad_owners = qstr(
        "SELECT count(*) FROM pg_proc WHERE oid IN ("
        "'security.save_vol_surface_definition(uuid,jsonb)'::regprocedure,"
        "'security.read_vol_surface_definitions(uuid,uuid)'::regprocedure,"
        "'market_data.vol_surface_binding_document(market_data.vol_surface_bindings,timestamp with time zone)'::regprocedure,"
        "'security.record_vol_surface_binding(uuid,uuid,timestamp with time zone,jsonb)'::regprocedure,"
        "'security.read_bound_vol_surface(uuid,uuid,jsonb,date,uuid,timestamp with time zone,uuid[],uuid,integer)'::regprocedure,"
        "'risk.read_vol_surface_fit_definition(uuid,uuid)'::regprocedure,"
        "'security.read_vol_surface(uuid,uuid,jsonb,date,text,uuid,timestamp with time zone,uuid[],uuid,integer)'::regprocedure,"
        "'security.vol_surface_library(uuid,uuid,uuid,uuid,text,text,uuid,timestamp with time zone,uuid[],integer,integer,uuid,integer)'::regprocedure,"
        "'risk.read_job_vol_surfaces(uuid,uuid)'::regprocedure"
        ") AND proowner<>'openetrm_security_owner'::regrole;"
    )
    check(
        "all 9 functions updated by 0539 retain openetrm_security_owner ownership",
        bad_owners == "0",
        bad_owners,
    )

    # 3. Zero synthetic backfill + byte-identical D238 replay for both pre-0539 definitions.
    defs_after = json.loads(
        as_user(
            "editor",
            f"SELECT security.read_vol_surface_definitions('{catalog}',NULL::uuid)::text;",
        )
    )
    pre_quad_row = next(d for d in defs_after if d["id"] == pre_quad["id"])
    pre_svi_row = next(d for d in defs_after if d["id"] == pre_svi["id"])
    check(
        "pre-0539 definitions preserve null OTC coordinate policies with zero synthetic backfill",
        pre_quad_row["strikeInterpolationPolicy"] is None
        and pre_quad_row["strikeExtrapolationPolicy"] is None
        and pre_quad_row["timeInterpolationPolicy"] is None
        and pre_svi_row["strikeInterpolationPolicy"] is None
        and pre_svi_row["strikeExtrapolationPolicy"] is None
        and pre_svi_row["timeInterpolationPolicy"] is None,
        (pre_quad_row, pre_svi_row),
    )

    replay_quad = json.loads(
        as_user(
            "editor",
            f"SELECT security.save_vol_surface_definition('{catalog}',{jlit(pre_quad_body)})::text;",
        )
    )
    replay_svi = json.loads(
        as_user(
            "editor",
            f"SELECT security.save_vol_surface_definition('{catalog}',{jlit(pre_svi_body)})::text;",
        )
    )
    replay_svi_nulls = json.loads(
        as_user(
            "editor",
            f"SELECT security.save_vol_surface_definition('{catalog}',"
            f"{jlit({**pre_svi_body, 'definition': {**pre_svi_body['definition'], 'strikeInterpolationPolicy': None, 'strikeExtrapolationPolicy': None, 'timeInterpolationPolicy': None}})})::text;",
        )
    )
    check(
        "D238 save replay after 0539 matches pre-0539 canonical digests byte-identically (omitted and explicit-null OTC keys)",
        replay_quad == pre_quad
        and replay_svi == pre_svi
        and replay_svi_nulls == pre_svi,
        (replay_quad, pre_quad, replay_svi, replay_svi_nulls, pre_svi),
    )

    # Mutating a replayed requestId with a new OTC policy raises vol_surface_definition_conflict.
    mutated_svi = {
        **pre_svi_body,
        "definition": {
            **pre_svi_body["definition"],
            "strikeInterpolationPolicy": "none",
        },
    }
    as_user(
        "editor",
        rejection(
            f"PERFORM security.save_vol_surface_definition('{catalog}',{jlit(mutated_svi)})",
            "vol_surface_definition_conflict",
        ),
        end="ROLLBACK",
    )
    check(
        "D238 save replay refuses mutated OTC policy under existing requestId with vol_surface_definition_conflict",
        True,
    )

    # 4. Full policy rejection matrix in security.save_vol_surface_definition and table CHECK constraints.
    def save_attempt(code: str, extra: dict[str, object]) -> dict[str, object]:
        """Build a synthetic definition save payload with override fields."""
        return {
            "requestId": str(uuid4()),
            "definition": {
                "code": code,
                "name": f"Def {code}",
                "product": product_on,
                "model": SVI,
                "solverPolicy": CRR,
                "arbitragePolicy": "refuse",
                **extra,
            },
            "id": None,
            "version": None,
            "generation": None,
            "expectedState": None,
        }

    bad_cases: list[tuple[dict[str, object], str]] = [
        # Invalid enum values
        (
            save_attempt("bad_s1", {"strikeInterpolationPolicy": "cubic_v1"}),
            "vol_surface_definition",
        ),
        (
            save_attempt(
                "bad_s2",
                {
                    "strikeInterpolationPolicy": "total_variance_linear_v1",
                    "strikeExtrapolationPolicy": "linear_v1",
                },
            ),
            "vol_surface_definition",
        ),
        (
            save_attempt("bad_t1", {"timeInterpolationPolicy": "spline_v1"}),
            "vol_surface_definition",
        ),
        # Missing strike extrapolation when strike interpolation is active
        (
            save_attempt(
                "bad_e1", {"strikeInterpolationPolicy": "total_variance_linear_v1"}
            ),
            "vol_strike_extrapolation_required",
        ),
        (
            save_attempt(
                "bad_e2",
                {
                    "strikeInterpolationPolicy": "residual_cubic_spline_v1",
                    "strikeExtrapolationPolicy": None,
                },
            ),
            "vol_strike_extrapolation_required",
        ),
        # Non-null strike extrapolation when strike interpolation is none or omitted
        (
            save_attempt(
                "bad_e3",
                {
                    "strikeInterpolationPolicy": "none",
                    "strikeExtrapolationPolicy": "refuse",
                },
            ),
            "vol_surface_definition",
        ),
        (
            save_attempt("bad_e4", {"strikeExtrapolationPolicy": "flat_variance_v1"}),
            "vol_surface_definition",
        ),
        # Arbitrage=refuse guardrail: report or missing arbitragePolicy refused for strike/time off-anchor
        (
            save_attempt(
                "bad_a1",
                {
                    "model": QUAD,
                    "arbitragePolicy": None,
                    "strikeInterpolationPolicy": "total_variance_linear_v1",
                    "strikeExtrapolationPolicy": "refuse",
                },
            ),
            "vol_arbitrage_policy_required",
        ),
        (
            save_attempt(
                "bad_a2",
                {
                    "arbitragePolicy": "report",
                    "strikeInterpolationPolicy": "residual_cubic_spline_v1",
                    "strikeExtrapolationPolicy": "flat_variance_v1",
                },
            ),
            "vol_surface_definition",
        ),
        (
            save_attempt(
                "bad_a3",
                {
                    "arbitragePolicy": "report",
                    "strikeInterpolationPolicy": "none",
                    "timeInterpolationPolicy": "total_variance_linear_v1",
                },
            ),
            "vol_surface_definition",
        ),
        (
            save_attempt(
                "bad_t_nostrike",
                {
                    "arbitragePolicy": "refuse",
                    "timeInterpolationPolicy": "total_variance_linear_v1",
                },
            ),
            "vol_surface_definition",
        ),
        (
            save_attempt(
                "bad_a4",
                {
                    "model": QUAD,
                    "arbitragePolicy": None,
                    "strikeInterpolationPolicy": "none",
                    "timeInterpolationPolicy": "total_variance_linear_v1",
                },
            ),
            "vol_arbitrage_policy_required",
        ),
    ]
    for payload, expected_code in bad_cases:
        as_user(
            "editor",
            rejection(
                f"PERFORM security.save_vol_surface_definition('{catalog}',{jlit(payload)})",
                expected_code,
            ),
            end="ROLLBACK",
        )
    check(
        "save_vol_surface_definition enforces all OTC coordinate validation and arbitrage=refuse guardrails",
        True,
    )

    # Table-level CHECK constraints independently block invalid combinations on direct DML (including 3VL NULL cases!).
    check_def_id = str(uuid4())
    qstr(
        "SET SESSION AUTHORIZATION preview_owner;BEGIN;"
        f"INSERT INTO market_data.vol_surface_definitions(catalog_id,id,code) VALUES('{catalog}','{check_def_id}','on_check_probe');"
        + rejection(
            f"INSERT INTO market_data.vol_surface_definition_versions("
            f"catalog_id,definition_id,version,generation,state,name,reference_catalog_id,reference_revision_id,product_code,model_id,solver_policy,"
            f"arbitrage_policy,strike_interpolation_policy,strike_extrapolation_policy,time_interpolation_policy)"
            f" VALUES('{catalog}','{check_def_id}',1,1,'draft','Probe','{ref_catalog}','{ref_revision}','nymex_on','{SVI}','{CRR}','refuse','total_variance_linear_v1',NULL,NULL)",
            None,
            "23514",
        )
        + rejection(
            f"INSERT INTO market_data.vol_surface_definition_versions("
            f"catalog_id,definition_id,version,generation,state,name,reference_catalog_id,reference_revision_id,product_code,model_id,solver_policy,"
            f"arbitrage_policy,strike_interpolation_policy,strike_extrapolation_policy,time_interpolation_policy)"
            f" VALUES('{catalog}','{check_def_id}',1,1,'draft','Probe','{ref_catalog}','{ref_revision}','nymex_on','{SVI}','{CRR}','report','total_variance_linear_v1','refuse',NULL)",
            None,
            "23514",
        )
        + rejection(
            f"INSERT INTO market_data.vol_surface_definition_versions("
            f"catalog_id,definition_id,version,generation,state,name,reference_catalog_id,reference_revision_id,product_code,model_id,solver_policy,"
            f"arbitrage_policy,strike_interpolation_policy,strike_extrapolation_policy,time_interpolation_policy)"
            f" VALUES('{catalog}','{check_def_id}',1,1,'draft','Probe','{ref_catalog}','{ref_revision}','nymex_on','{SVI}','{CRR}','refuse',NULL,'refuse',NULL)",
            None,
            "23514",
        )
        + rejection(
            f"INSERT INTO market_data.vol_surface_definition_versions("
            f"catalog_id,definition_id,version,generation,state,name,reference_catalog_id,reference_revision_id,product_code,model_id,solver_policy,"
            f"arbitrage_policy,strike_interpolation_policy,strike_extrapolation_policy,time_interpolation_policy)"
            f" VALUES('{catalog}','{check_def_id}',1,1,'draft','Probe','{ref_catalog}','{ref_revision}','nymex_on','{QUAD}','{CRR}',NULL,'total_variance_linear_v1','refuse',NULL)",
            None,
            "23514",
        )
        + rejection(
            f"INSERT INTO market_data.vol_surface_definition_versions("
            f"catalog_id,definition_id,version,generation,state,name,reference_catalog_id,reference_revision_id,product_code,model_id,solver_policy,"
            f"arbitrage_policy,strike_interpolation_policy,strike_extrapolation_policy,time_interpolation_policy)"
            f" VALUES('{catalog}','{check_def_id}',1,1,'draft','Probe','{ref_catalog}','{ref_revision}','nymex_on','{QUAD}','{CRR}',NULL,'none',NULL,'total_variance_linear_v1')",
            None,
            "23514",
        )
        + rejection(
            f"INSERT INTO market_data.vol_surface_definition_versions("
            f"catalog_id,definition_id,version,generation,state,name,reference_catalog_id,reference_revision_id,product_code,model_id,solver_policy,"
            f"arbitrage_policy,strike_interpolation_policy,strike_extrapolation_policy,time_interpolation_policy)"
            f" VALUES('{catalog}','{check_def_id}',1,1,'draft','Probe','{ref_catalog}','{ref_revision}','nymex_on','{SVI}','{CRR}','refuse',NULL,NULL,'total_variance_linear_v1')",
            None,
            "23514",
        )
        + "ROLLBACK;"
    )
    check(
        "table CHECK constraints independently enforce strike extrapolation, time-requires-strike, and arbitrage=refuse invariants across NULL 3VL cases",
        True,
    )

    # 5. Authoring lifecycle: draft create, draft edit, publish, branch v2, plus report+none allowed.
    otc_create_body = save_attempt(
        "on_otc_svi",
        {
            "transportWingRule": "model_continuation_v1",
            "strikeInterpolationPolicy": "total_variance_linear_v1",
            "strikeExtrapolationPolicy": "model_continuation_v1",
            "timeInterpolationPolicy": "total_variance_linear_v1",
        },
    )
    otc_v1_g1 = json.loads(
        as_user(
            "editor",
            f"SELECT security.save_vol_surface_definition('{catalog}',{jlit(otc_create_body)})::text;",
        )
    )
    otc_id = otc_v1_g1["id"]

    # Edit draft in-place to residual_cubic_spline_v1 + flat_variance_v1.
    otc_edit_body = {
        "requestId": str(uuid4()),
        "definition": {
            "code": "on_otc_svi",
            "name": "ON OTC SVI Spline",
            "product": product_on,
            "model": SVI,
            "solverPolicy": CRR,
            "transportWingRule": "model_continuation_v1",
            "arbitragePolicy": "refuse",
            "strikeInterpolationPolicy": "residual_cubic_spline_v1",
            "strikeExtrapolationPolicy": "flat_variance_v1",
            "timeInterpolationPolicy": "total_variance_linear_v1",
        },
        "id": otc_id,
        "version": 1,
        "generation": 1,
        "expectedState": "draft",
    }
    otc_v1_g2 = json.loads(
        as_user(
            "editor",
            f"SELECT security.save_vol_surface_definition('{catalog}',{jlit(otc_edit_body)})::text;",
        )
    )
    otc_v1_pub = json.loads(
        as_user(
            "approver",
            f"SELECT security.publish_vol_surface_definition('{catalog}',"
            f"{jlit({'requestId': str(uuid4()), 'id': otc_id, 'version': 1, 'generation': otc_v1_g2['generation'], 'shockDefault': {'basis': 'absolute', 'amount': '0.01'}})})::text;",
        )
    )
    otc_v1_shock = otc_v1_pub["shockDefault"]["id"]

    # Branch v2 from published v1 changing to total_variance_linear_v1 + refuse + time=none.
    otc_v2_body = {
        "requestId": str(uuid4()),
        "definition": {
            "code": "on_otc_svi",
            "name": "ON OTC SVI Linear",
            "product": product_on,
            "model": SVI,
            "solverPolicy": CRR,
            "transportWingRule": "model_continuation_v1",
            "arbitragePolicy": "refuse",
            "strikeInterpolationPolicy": "total_variance_linear_v1",
            "strikeExtrapolationPolicy": "refuse",
            "timeInterpolationPolicy": "none",
        },
        "id": otc_id,
        "version": 1,
        "generation": otc_v1_g2["generation"],
        "expectedState": "published",
    }
    otc_v2 = json.loads(
        as_user(
            "editor",
            f"SELECT security.save_vol_surface_definition('{catalog}',{jlit(otc_v2_body)})::text;",
        )
    )

    # Confirm explicit none/none is allowed under arbitragePolicy='report'.
    report_none_body = {
        "requestId": str(uuid4()),
        "definition": {
            "code": "lo_report_none",
            "name": "LO Report Anchors Only",
            "product": product_lo,
            "model": SVI,
            "solverPolicy": CRR,
            "arbitragePolicy": "report",
            "strikeInterpolationPolicy": "none",
            "timeInterpolationPolicy": "none",
        },
        "id": None,
        "version": None,
        "generation": None,
        "expectedState": None,
    }
    report_none = json.loads(
        as_user(
            "editor",
            f"SELECT security.save_vol_surface_definition('{catalog}',{jlit(report_none_body)})::text;",
        )
    )

    defs_live = json.loads(
        as_user(
            "editor",
            f"SELECT security.read_vol_surface_definitions('{catalog}',NULL::uuid)::text;",
        )
    )
    row_v1 = next(d for d in defs_live if d["id"] == otc_id and d["version"] == 1)
    row_v2 = next(d for d in defs_live if d["id"] == otc_id and d["version"] == 2)
    row_rn = next(d for d in defs_live if d["id"] == report_none["id"])
    check(
        "read_vol_surface_definitions echoes edited draft, published v1, branched v2, and report+none policies",
        (
            row_v1["strikeInterpolationPolicy"],
            row_v1["strikeExtrapolationPolicy"],
            row_v1["timeInterpolationPolicy"],
        )
        == ("residual_cubic_spline_v1", "flat_variance_v1", "total_variance_linear_v1")
        and (
            row_v2["strikeInterpolationPolicy"],
            row_v2["strikeExtrapolationPolicy"],
            row_v2["timeInterpolationPolicy"],
        )
        == ("total_variance_linear_v1", "refuse", "none")
        and (
            row_rn["arbitragePolicy"],
            row_rn["strikeInterpolationPolicy"],
            row_rn["strikeExtrapolationPolicy"],
            row_rn["timeInterpolationPolicy"],
        )
        == ("report", "none", None, "none")
        and otc_v2["version"] == 2,
        (row_v1, row_v2, row_rn),
    )

    # 6. Echoing across fit-definition, surface read, library, binding, bound-surface, and worker risk reader.
    ctx_t = capture("trader")
    fit_frame = {
        "id": str(uuid4()),
        "name": "Synthetic OTC fit frame",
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
        "model": SVI,
        "solverPolicy": CRR,
        "futuresConvention": "contract_lot_execution_pnl_v2",
        "sensitivities": {
            "policy": "option_sensitivities_layers_v1",
            "volatilityBump": "0.01",
            "volatilityBumpBasis": "absolute",
        },
        "surfaceDefinition": {"id": otc_id, "version": 1},
        "shockDefault": {
            "id": otc_v1_shock,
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
    claimed = json.loads(as_worker("SELECT risk.claim(60,'engine_v1')::text;"))
    job_id, lease = claimed["jobId"], claimed["leaseToken"]
    fit_def = json.loads(
        as_worker(
            f"SELECT risk.read_vol_surface_fit_definition('{job_id}','{lease}')::text;"
        )
    )
    check(
        "risk.read_vol_surface_fit_definition echoes all 3 OTC coordinate policies",
        (
            fit_def["definition"]["strikeInterpolationPolicy"],
            fit_def["definition"]["strikeExtrapolationPolicy"],
            fit_def["definition"]["timeInterpolationPolicy"],
        )
        == ("residual_cubic_spline_v1", "flat_variance_v1", "total_variance_linear_v1"),
        fit_def["definition"],
    )

    clean_surf = {
        "modelId": SVI,
        "strikeAxis": ["3.25"],
        "sensitivities": {
            "policy": "option_sensitivities_layers_v1",
            "volatilityBump": "0.01",
            "volatilityBumpBasis": "absolute",
        },
        "surfaceDefinition": {
            "id": otc_id,
            "version": 1,
            "code": "on_otc_svi",
            "name": "ON OTC SVI Spline",
            "transportWingRule": "model_continuation_v1",
            "arbitragePolicy": "refuse",
            "strikeInterpolationPolicy": "residual_cubic_spline_v1",
            "strikeExtrapolationPolicy": "flat_variance_v1",
            "timeInterpolationPolicy": "total_variance_linear_v1",
        },
        "shockDefault": {
            "revisionId": otc_v1_shock,
            "revision": 1,
            "basis": "absolute",
            "amount": "0.01",
        },
        "arbitrage": {
            "policy": "refuse",
            "status": "clean",
            "discreteButterflyChecked": True,
            "continuousButterflyChecked": False,
            "sameUnderlyingCalendarPairsChecked": 0,
            "violationCount": 0,
            "violations": [],
        },
        "expiries": [
            {
                "expiryAt": "2026-11-24T19:30:00Z",
                "underlyingCode": "ng_z26",
                "futures": "3.20",
                "status": "fitted",
                "yearFraction": "0.106849315068493151",
                "parameters": {
                    "a": "0.012",
                    "b": "0.04",
                    "rho": "-0.3",
                    "m": "0",
                    "sigma": "0.25",
                },
                "points": 5,
                "rmsResidual": "0",
                "maxAbsResidual": "0",
                "grid": [],
                "atTheMoneyStrike": "3.25",
                "atTheMoneyVolatility": "0.35",
            }
        ],
        "series": [
            {
                "series": {
                    "code": "on_otc_call",
                    "right": "call",
                    "strike": "3.25",
                    "expiryAt": "2026-11-24T19:30:00Z",
                    "underlyingCode": "ng_z26",
                    "settlement": "0.1",
                    "outcome": "solved",
                    "marketVolatility": "0.35",
                },
                "logMoneyness": "0.0155",
                "fitted": "0.35",
                "richCheap": "0",
                "fitPoint": True,
                "inTheMoney": False,
            }
        ],
    }
    pins_arr = "ARRAY[" + ",".join(literal(p) for p in pins) + "]::uuid[]"
    all_pins_arr = "ARRAY[" + ",".join(literal(p) for p in all_pins) + "]::uuid[]"
    measures = {
        "series": 1,
        "solves": 1,
        "elapsedMs": 1,
        "analyticsTreePrices": 0,
        "analyticsMs": 1,
    }
    done = as_worker(
        f"SELECT risk.finish_vol_surface_fit('{job_id}','{lease}',{pins_arr},{jlit(clean_surf)},{literal(digest(clean_surf))},{jlit(measures)});"
    )
    assert done == "completed", done
    surf_rev_id = qstr(
        f"SELECT id FROM trading.vol_surface_revisions WHERE(catalog_id,surface_definition_id,surface_definition_version)=('{catalog}','{otc_id}',1) ORDER BY publication_order DESC LIMIT 1;"
    )

    ctx_read = capture("trader")
    read_s = json.loads(
        as_user(
            "trader",
            bound(ctx_read)
            + f"SELECT security.read_vol_surface('{catalog}','{rev_id}',{jlit(product_on)},'{day}','{SVI}',NULL::uuid,'{frame_at}'::timestamptz,{all_pins_arr},'{otc_id}',1)::text;",
        )
    )
    lib_s = json.loads(
        as_user(
            "trader",
            bound(ctx_read)
            + f"SELECT security.vol_surface_library('{catalog}','{rev_id}','{ref_catalog}','{ref_revision}','nymex_on','{SVI}',NULL::uuid,'{frame_at}'::timestamptz,{all_pins_arr},0,10,'{otc_id}',1)::text;",
        )
    )
    expected_triple = (
        "residual_cubic_spline_v1",
        "flat_variance_v1",
        "total_variance_linear_v1",
    )
    check(
        "read_vol_surface and vol_surface_library echo all 3 OTC coordinate policies in surfaceDefinition",
        (
            read_s["surfaceDefinition"]["strikeInterpolationPolicy"],
            read_s["surfaceDefinition"]["strikeExtrapolationPolicy"],
            read_s["surfaceDefinition"]["timeInterpolationPolicy"],
        )
        == expected_triple
        and (
            lib_s["surfaces"][0]["surfaceDefinition"]["strikeInterpolationPolicy"],
            lib_s["surfaces"][0]["surfaceDefinition"]["strikeExtrapolationPolicy"],
            lib_s["surfaces"][0]["surfaceDefinition"]["timeInterpolationPolicy"],
        )
        == expected_triple,
        (read_s["surfaceDefinition"], lib_s["surfaces"][0]["surfaceDefinition"]),
    )

    ctx_bind = capture("approver")
    bind_on = json.loads(
        as_user(
            "approver",
            f"SELECT security.record_vol_surface_binding('{catalog}','{ctx_bind}','{frame_at}'::timestamptz,"
            f"{jlit({'requestId': str(uuid4()), 'product': product_on, 'expectedRevision': 0, 'definition': {'id': otc_id, 'version': 1}, 'effectiveAt': None, 'reason': 'Bind OTC SVI spline'})})::text;",
        )
    )
    ctx_after_bind = capture("trader")
    bindings_read = json.loads(
        as_user(
            "trader",
            f"SELECT security.read_vol_surface_bindings('{catalog}','{ctx_after_bind}','{frame_at}'::timestamptz,{jlit([product_on])})::text;",
        )
    )
    bound_on = json.loads(
        as_user(
            "trader",
            bound(ctx_after_bind)
            + f"SELECT security.read_bound_vol_surface('{catalog}','{rev_id}',{jlit(product_on)},'{day}',NULL::uuid,'{frame_at}'::timestamptz,{all_pins_arr},'{otc_id}',1)::text;",
        )
    )
    check(
        "record_vol_surface_binding, read_vol_surface_bindings and read_bound_vol_surface echo all 3 OTC policies",
        (
            bind_on["definition"]["strikeInterpolationPolicy"],
            bind_on["definition"]["strikeExtrapolationPolicy"],
            bind_on["definition"]["timeInterpolationPolicy"],
        )
        == expected_triple
        and (
            bindings_read[0]["selected"]["definition"]["strikeInterpolationPolicy"],
            bindings_read[0]["selected"]["definition"]["strikeExtrapolationPolicy"],
            bindings_read[0]["selected"]["definition"]["timeInterpolationPolicy"],
        )
        == expected_triple
        and (
            bound_on["strikeInterpolationPolicy"],
            bound_on["strikeExtrapolationPolicy"],
            bound_on["timeInterpolationPolicy"],
        )
        == expected_triple
        and (
            bound_on["surfaceDefinition"]["strikeInterpolationPolicy"],
            bound_on["surfaceDefinition"]["strikeExtrapolationPolicy"],
            bound_on["surfaceDefinition"]["timeInterpolationPolicy"],
        )
        == expected_triple,
        (bind_on["definition"], bound_on.get("surfaceDefinition")),
    )

    # Submit a surface-bound risk job and confirm worker risk.read_job_vol_surfaces echoes all 3 policies.
    ctx_risk = capture("risk")
    risk_frame_id = str(uuid4())
    risk_req = {
        "context": {
            "knowledgeMode": "retained",
            "contextId": ctx_risk,
            "snapshotId": risk_frame_id,
            "convention": "trading_workspace_v1",
        },
        "bookIds": [book_id],
        "portfolioIds": [],
        "bumps": [],
        "stress": [],
        "volatilityBumps": [
            {
                "target": {"definitionRevisionId": rev_id, "product": product_on},
                "basis": "absolute",
                "size": "0.01",
                "convention": "absolute_annualized_volatility_symmetric_v1",
            }
        ],
        "convention": "portfolio_instrument_repricing_v1",
        "numericalPolicy": "exact_rational_portfolio_repricing_v1",
        "pricingPolicy": {
            "curveNumericalPolicy": "exact_18_fractional_abs_lt_1e24_v1",
            "riskNumericalPolicy": "exact_rational_portfolio_repricing_v1",
            "futuresConvention": "contract_lot_execution_pnl_v2",
            "swapConvention": "independent_side_financial_swap_v2",
            "rateNumericalPolicy": "rate_curve_lattice30_to_even_18_v1",
            "discountInterpolationPolicy": "log_discount_geometric_root_to_even_18_v1",
            "bumpConvention": "absolute_quote_v1",
            "bumpBasis": "trading_tick",
            "bumpTicks": 1,
            "futuresOptions": {
                "numericalPolicy": CRR,
                "scenarioPolicy": "vol_surface_bound_v1",
                "observationRole": "daily_settlement",
                "calibrationFallback": "option_settlement_at_intrinsic_v1",
            },
        },
        "detail": "holdings",
        "engineVersion": "engine_v1",
    }
    risk_frame = {
        "id": risk_frame_id,
        "name": "Synthetic OTC risk frame",
        "contextId": ctx_risk,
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
        "connectedMarkets": [
            {
                "revisionId": rev_id,
                "manifestId": "c" * 64,
                "sourceExecutionConvention": "contract_lot_execution_pnl_v2",
                "recipes": [],
                "samples": [],
            }
        ],
        "scenarioAxes": [],
        "excludedPositions": [],
        "optionCalibrations": [],
        "ppaReadContexts": [],
        "scope": {"bookIds": [book_id], "portfolioIds": []},
        "volSurfaceBindings": [
            {
                "definitionRevisionId": rev_id,
                "product": product_on,
                "bindingId": bind_on["id"],
                "bindingRevision": 1,
                "definitionId": otc_id,
                "definitionVersion": 1,
                "surfaceRevisionId": surf_rev_id,
                "model": SVI,
                "solverPolicy": CRR,
            }
        ],
    }
    as_user(
        "risk",
        bound(ctx_risk)
        + f"SELECT risk.submit('{catalog}','{uuid4()}','{ctx_risk}','{rev_id}','{frame_at}'::timestamptz,{jlit(risk_req)},{jlit(risk_frame)})::text;",
    )
    risk_claimed = json.loads(as_worker("SELECT risk.claim(60,'engine_v1')::text;"))
    worker_surfs = json.loads(
        as_worker(
            f"SELECT risk.read_job_vol_surfaces('{risk_claimed['jobId']}','{risk_claimed['leaseToken']}')::text;"
        )
    )
    check(
        "worker risk.read_job_vol_surfaces echoes all 3 OTC coordinate policies",
        len(worker_surfs) == 1
        and (
            worker_surfs[0]["strikeInterpolationPolicy"],
            worker_surfs[0]["strikeExtrapolationPolicy"],
            worker_surfs[0]["timeInterpolationPolicy"],
        )
        == expected_triple,
        worker_surfs,
    )

    print("Vol surface OTC coordinates PostgreSQL checks passed.", flush=True)
finally:
    if startup_attempted and data.exists():
        subprocess.run(
            [str(PG / "pg_ctl"), "-D", str(data), "-m", "immediate", "stop"],
            check=False,
            capture_output=True,
            env=env,
            cwd=SOURCE,
        )
    if (owned / ".check-owned").exists() and (
        owned / ".check-owned"
    ).read_text() == marker:
        shutil.rmtree(owned, ignore_errors=True)
