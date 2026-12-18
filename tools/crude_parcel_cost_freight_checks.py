"""Adversarial SQL, authorization, cutoff, forgery and 10,000-revision budget checks for F4."""

from __future__ import annotations

import json
from collections.abc import Callable
from copy import deepcopy
from datetime import datetime, timedelta
from time import monotonic
from typing import Any
from uuid import uuid4

from native_read_transport import register_captured_input

Query = Callable[..., str]


def _json(value: object) -> str:
    """Quote synthetic JSON for a native SQL call without shell interpolation."""
    return (
        "'" + json.dumps(value, separators=(",", ":")).replace("'", "''") + "'::jsonb"
    )


def _refused(work: Callable[[], str], code: str) -> None:
    """Require the specific named native refusal and fail if admission succeeds."""
    try:
        work()
    except RuntimeError as error:
        assert code in str(error), str(error)
    else:
        raise AssertionError("Expected " + code)


def _counts(query: Query) -> dict[str, int]:
    """Count every F3/F4 financial fact table and publications to detect partial writes."""
    tables = (
        "crude_acquisition_evidence",
        "crude_freight_coverage",
        "crude_freight_claims",
        "crude_freight_revisions",
        "crude_cost_determinations",
        "crude_cost_components",
        "crude_cost_native_sources",
        "crude_cost_dispatches",
        "crude_cost_allocations",
        "crude_cost_statements",
        "crude_cost_commands",
        "crude_freight_adjustments",
        "crude_freight_adjustment_allocations",
    )
    counts = {
        name: int(query(f"SELECT count(*) FROM accounting.{name};")) for name in tables
    }
    counts["publications"] = int(query("SELECT count(*) FROM trading.publications;"))
    return counts


def _check_rls_and_reconciliation(query: Query) -> None:
    """Verify FORCE RLS, zero runtime grants, immutability, and adjustment reconciliation."""
    for table in ("crude_freight_adjustments", "crude_freight_adjustment_allocations"):
        assert (
            query(
                f"SELECT relrowsecurity AND relforcerowsecurity FROM pg_class WHERE oid='accounting.{table}'::regclass;"
            )
            == "t"
        )
        for privilege in ("SELECT", "INSERT", "UPDATE", "DELETE", "TRUNCATE"):
            assert (
                query(
                    f"SELECT has_table_privilege('openetrm_runtime','accounting.{table}','{privilege}');"
                )
                == "f"
            )
    for fn in (
        "accounting.crude_freight_adjustment_result(jsonb)",
        "accounting.crude_freight_adjustment_view(uuid,uuid)",
        "accounting.crude_cost_statement_adjustments(uuid,uuid,integer,timestamp with time zone,integer,boolean)",
        "accounting.require_crude_cost_parcel_access(uuid,uuid,boolean)",
    ):
        assert (
            query(
                f"SELECT has_function_privilege('openetrm_runtime','{fn}','EXECUTE');"
            )
            == "f"
        )
    _refused(
        lambda: query(
            "BEGIN;UPDATE accounting.crude_freight_adjustments SET total_delta=total_delta;ROLLBACK;"
        ),
        "immutable",
    )
    _refused(
        lambda: query(
            "BEGIN;DELETE FROM accounting.crude_freight_adjustment_allocations;ROLLBACK;"
        ),
        "immutable",
    )
    assert (
        query("""
        SELECT count(*) FROM accounting.crude_freight_adjustments a
        WHERE (
          SELECT jsonb_build_array(sum(previous_amount),sum(replacement_amount),sum(delta_amount))
          FROM accounting.crude_freight_adjustment_allocations al
          WHERE(al.catalog_id,al.determination_id)=(a.catalog_id,a.determination_id)
        ) IS DISTINCT FROM jsonb_build_array(a.previous_amount,a.replacement_amount,a.total_delta)
        OR NOT EXISTS(
          SELECT 1 FROM accounting.crude_freight_adjustment_allocations st
          WHERE(st.catalog_id,st.determination_id)=(a.catalog_id,a.determination_id)
            AND st.dispatch_id IS NULL
            AND (st.previous_amount,st.replacement_amount,st.delta_amount)=
              (a.previous_remaining_cost,a.replacement_remaining_cost,a.remaining_cost_delta)
        );
        """)
        == "0"
    )
    print(
        "PASS F4 FORCE RLS, zero runtime table/helper grants, immutability triggers and relational reconciliation",
        flush=True,
    )


def _check_sql_oracle_and_command(query: Query) -> None:
    """Challenge accounting.crude_freight_adjustment_result and crude_cost_command directly."""
    claim = str(uuid4())
    prev_rev, repl_rev = str(uuid4()), str(uuid4())
    dispatches = [
        {
            "dispatchId": str(uuid4()),
            "saleTradeId": str(uuid4()),
            "saleRevision": 1,
            "ordinal": ordinal,
            "quantity": "1",
        }
        for ordinal in (1, 2, 3)
    ]
    base: dict[str, Any] = {
        "receiptQuantity": "3",
        "reservedQuantity": "0",
        "dispatches": dispatches,
        "freightCorrection": {
            "previous": {
                "componentId": claim,
                "revisionId": prev_rev,
                "predecessorId": None,
                "kind": "freight",
                "state": "estimate",
                "amount": "0.01",
            },
            "replacement": {
                "componentId": claim,
                "revisionId": repl_rev,
                "predecessorId": prev_rev,
                "kind": "freight",
                "state": "actual",
                "amount": "0.02",
            },
        },
    }

    def eval_adj(payload: object) -> str:
        return query(
            f"SELECT accounting.crude_freight_adjustment_result({_json(payload)})::text;"
        )

    bridge = json.loads(eval_adj(base))
    assert bridge["total"] == "0.01"
    assert bridge["remainingCostDelta"] == "0"
    assert [d["delta"] for d in bridge["dispatches"]] == ["0.01", "-0.01", "0.01"]

    downgrade = deepcopy(base)
    downgrade["freightCorrection"]["previous"]["state"] = "actual"
    downgrade["freightCorrection"]["replacement"]["state"] = "estimate"
    _refused(lambda: eval_adj(downgrade), "crude_cost_predecessor")

    wrong_pred = deepcopy(base)
    wrong_pred["freightCorrection"]["replacement"]["predecessorId"] = str(uuid4())
    _refused(lambda: eval_adj(wrong_pred), "crude_cost_predecessor")

    same_rev = deepcopy(base)
    same_rev["freightCorrection"]["replacement"]["revisionId"] = prev_rev
    _refused(lambda: eval_adj(same_rev), "crude_cost_predecessor")

    # MEDIUM-1 parity: null UUIDs, zero/self-loop previous.predecessorId, and invalid dispatch identities
    all_null_ids = deepcopy(base)
    all_null_ids["freightCorrection"]["previous"]["componentId"] = None
    all_null_ids["freightCorrection"]["previous"]["revisionId"] = None
    all_null_ids["freightCorrection"]["replacement"]["componentId"] = None
    all_null_ids["freightCorrection"]["replacement"]["revisionId"] = None
    all_null_ids["freightCorrection"]["replacement"]["predecessorId"] = None
    _refused(lambda: eval_adj(all_null_ids), "crude_cost_predecessor")

    for bad_prev_pred in ("00000000-0000-0000-0000-000000000000", prev_rev):
        bad_pp = deepcopy(base)
        bad_pp["freightCorrection"]["previous"]["predecessorId"] = bad_prev_pred
        _refused(lambda b=bad_pp: eval_adj(b), "crude_cost_predecessor")

    dup_disp = deepcopy(base)
    dup_disp["dispatches"][1]["dispatchId"] = dup_disp["dispatches"][0]["dispatchId"]
    _refused(lambda: eval_adj(dup_disp), "crude_cost_manifest")

    for field, val in (
        ("dispatchId", "00000000-0000-0000-0000-000000000000"),
        ("saleTradeId", "00000000-0000-0000-0000-000000000000"),
        ("saleRevision", 2),
    ):
        bad_d = deepcopy(base)
        bad_d["dispatches"][0][field] = val
        _refused(lambda b=bad_d: eval_adj(b), "crude_cost_manifest")

    for bad_amount in ("-0.01", "0.005", "1000000000000000000000000"):
        bad = deepcopy(base)
        bad["freightCorrection"]["replacement"]["amount"] = bad_amount
        _refused(lambda b=bad: eval_adj(b), "crude_cost_amount")

    cmd = {
        "kind": "revise_freight",
        "parcelId": str(uuid4()),
        "planId": str(uuid4()),
        "expectedHeadId": str(uuid4()),
        "sourceVersion": "a" * 64,
        "evidence": "Synthetic command probe",
        "claimId": claim,
        "previousRevisionId": prev_rev,
        "currencyCatalogId": str(uuid4()),
        "currencyRevisionId": str(uuid4()),
        "currencyCode": "usd",
        "state": "actual",
        "amount": "120000.00",
        "cause": "actualization",
        "reason": "Final invoice",
        "documentKey": "SYNTH-DOC",
        "documentRevision": "1",
        "lineKey": "1",
        "documentDate": "2021-01-14",
    }

    def norm(value: object) -> str:
        return query(f"SELECT accounting.crude_cost_command({_json(value)})::text;")

    normalized = json.loads(norm(cmd))
    assert normalized["amount"] == "120000"
    assert normalized["documentDate"] == "2021-01-14"

    for bad_fields, code in (
        ({"expectedHeadId": None}, "crude_cost_input"),
        ({"documentDate": None}, "crude_cost_input"),
        ({"documentDate": "2021-02-30"}, "crude_cost_input"),
        ({"documentDate": "2021-02-29"}, "crude_cost_input"),
        ({"documentDate": "2021-01-14T00:00:00Z"}, "crude_cost_input"),
        ({"documentDate": "9999-12-31"}, "crude_cost_input"),
        ({"cause": "estimate_revision"}, "crude_cost_input"),
        ({"reason": "\t  \n"}, "crude_cost_input"),
        (
            {"state": "estimate", "cause": "actualization", "documentDate": None},
            "crude_cost_input",
        ),
        ({"amount": "-1"}, "crude_cost_amount"),
        ({"amount": "00100"}, "crude_cost_amount"),
        ({"amount": "1.005"}, "crude_cost_amount"),
        ({"amount": "1e24"}, "crude_cost_amount"),
        ({"amount": "NaN"}, "crude_cost_amount"),
    ):
        _refused(lambda bf=bad_fields: norm(cmd | bf), code)
    print(
        "PASS F4 independent SQL adjustment oracle and closed command normalization",
        flush=True,
    )


def _check_forgery_authority_and_cutoffs(
    query: Query, manifest: dict[str, object], report: dict[str, Any]
) -> None:
    """Verify native forgery refusals, authority revocation, delegation and D375 cutoffs."""
    catalog, tenant, workspace = (
        str(manifest[key]) for key in ("catalogId", "tenantId", "workspaceId")
    )
    f4: dict[str, Any] = report["f4"]
    currency: dict[str, Any] = report["currency"]

    def call(
        sql: str,
        *,
        actor: str = "trader",
        delegation: str | None = None,
        rollback: bool = False,
    ) -> str:
        mode = "human_interactive" if delegation is None else "agent_credential"
        selected = "NULL" if delegation is None else f"'{delegation}'"
        token = query(
            "SET SESSION AUTHORIZATION preview_authenticator;"
            f"SELECT security.issue_context('https://preview.invalid','{actor}','{mode}',"
            f"'{tenant}','{workspace}',{selected},'preview_runtime',60);"
        )
        return query(
            "SET SESSION AUTHORIZATION preview_runtime;BEGIN;"
            f"SELECT security.use_context('{token}');{sql};"
            + ("ROLLBACK;" if rollback else "COMMIT;")
        )

    def resolve_ctx(instant: str, known_at: str | None = None) -> str:
        cutoff = "NULL" if known_at is None else f"'{known_at}'::timestamptz"
        return call(
            f"SELECT security.resolve_operation_context('{catalog}','{instant[:10]}',{cutoff})"
        )

    # Direct SQL forgery on the 3-barrel penny parcel (0.02 -> 0.01)
    penny_parcel = str(f4["pennyParcelId"])
    penny_latest = query(
        "SELECT max(d.effective_at)::text FROM accounting.crude_cost_determinations d "
        "JOIN trading.crude_parcel_cost_enrollments e ON(e.catalog_id,e.id)=(d.catalog_id,d.enrollment_id) "
        f"WHERE(e.catalog_id,e.parcel_id)=('{catalog}','{penny_parcel}');"
    )
    penny_at = (
        (datetime.fromisoformat(penny_latest) + timedelta(microseconds=1))
        .isoformat()
        .replace("+00:00", "Z")
    )
    penny_ctx = resolve_ctx(penny_at)
    penny_bind = (
        f"SELECT security.use_market_context('{catalog}','{penny_ctx}');"
        f"SELECT security.use_trading_context('{catalog}','{penny_at}');"
    )
    penny_cur: dict[str, Any] = json.loads(
        call(
            penny_bind
            + f"SELECT security.read_crude_cost_assessment('{catalog}','{penny_parcel}')::text"
        )
    )
    penny_op = str(uuid4())
    penny_cmd = {
        "kind": "revise_freight",
        "parcelId": penny_parcel,
        "planId": str(f4["pennyPlanId"]),
        "expectedHeadId": penny_cur["headId"],
        "sourceVersion": penny_cur["sourceVersion"],
        "evidence": "Synthetic penny forgery challenge",
        "claimId": str(f4["pennyClaimId"]),
        "previousRevisionId": str(f4["pennyRev2Id"]),
        "currencyCatalogId": currency["catalogId"],
        "currencyRevisionId": currency["revisionId"],
        "currencyCode": currency["code"],
        "state": "actual",
        "amount": "0.01",
        "cause": "actual_correction",
        "reason": "Direct SQL forgery check",
        "documentKey": "SYNTH-F4-PENNY-FORGE",
        "documentRevision": "1",
        "lineKey": "1",
        "documentDate": "2021-01-15",
    }
    prepared = json.loads(
        call(
            f"SELECT security.preview_crude_cost('{catalog}','{penny_op}',{_json(penny_cmd)},'{penny_at}','{penny_ctx}')::text",
            rollback=True,
        )
    )
    valid_assess = json.loads(
        query(
            f"SELECT accounting.crude_cost_result({_json(prepared)}-'freightCorrection')::text;"
        )
    )
    valid_adj = json.loads(
        query(
            f"SELECT accounting.crude_freight_adjustment_result({_json(prepared)})::text;"
        )
    )
    assert [d["delta"] for d in valid_adj["dispatches"]] == ["-0.01", "0.01", "-0.01"]

    baseline = _counts(query)

    # Attack 1: delta-allocated [0, -0.01, 0] instead of predecessor-differenced [-0.01, +0.01, -0.01]
    forged_adj = deepcopy(valid_adj)
    forged_adj["dispatches"][0]["cost"] = "0.01"
    forged_adj["dispatches"][0]["delta"] = "0"
    forged_adj["dispatches"][1]["cost"] = "-0.01"
    forged_adj["dispatches"][1]["delta"] = "-0.01"
    forged_adj["dispatches"][2]["cost"] = "0.01"
    forged_adj["dispatches"][2]["delta"] = "0"
    _refused(
        lambda: call(
            f"SELECT security.record_crude_cost('{catalog}','{penny_op}',{_json(penny_cmd)},"
            f"{_json({'assessment': valid_assess, 'freightAdjustment': forged_adj})},'{penny_at}','{penny_ctx}')"
        ),
        "crude_cost_result",
    )

    # Attack 2: valid freightAdjustment paired with forged assessment cell
    forged_assess = deepcopy(valid_assess)
    forged_assess["components"][1]["dispatchCosts"] = ["0.01", "0", "0"]
    forged_assess["dispatches"][0]["cost"] = "1.01"
    forged_assess["dispatches"][1]["cost"] = "1"
    _refused(
        lambda: call(
            f"SELECT security.record_crude_cost('{catalog}','{penny_op}',{_json(penny_cmd)},"
            f"{_json({'assessment': forged_assess, 'freightAdjustment': valid_adj})},'{penny_at}','{penny_ctx}')"
        ),
        "crude_cost_result",
    )

    # Attack 3 & 4: extra key in computed wrapper / bare assessment without wrapper
    _refused(
        lambda: call(
            f"SELECT security.record_crude_cost('{catalog}','{penny_op}',{_json(penny_cmd)},"
            f"{_json({'assessment': valid_assess, 'freightAdjustment': valid_adj, 'extra': True})},'{penny_at}','{penny_ctx}')"
        ),
        "crude_cost_result",
    )
    _refused(
        lambda: call(
            f"SELECT security.record_crude_cost('{catalog}','{penny_op}',{_json(penny_cmd)},"
            f"{_json(valid_assess)},'{penny_at}','{penny_ctx}')"
        ),
        "crude_cost_result",
    )

    # Attack 5: operationId aliasing existing claim/revision IDs or prior determination IDs
    for collision, record_code in (
        (str(f4["pennyClaimId"]), "crude_cost_manifest"),
        (str(f4["pennyRev2Id"]), "crude_cost_conflict"),
        (str(f4["mainDet3Id"]), "crude_cost_conflict"),
    ):
        _refused(
            lambda cid=collision: call(
                f"SELECT security.preview_crude_cost('{catalog}','{cid}',{_json(penny_cmd)},'{penny_at}','{penny_ctx}')",
                rollback=True,
            ),
            "crude_cost_manifest",
        )
        _refused(
            lambda cid=collision: call(
                f"SELECT security.record_crude_cost('{catalog}','{cid}',{_json(penny_cmd)},"
                f"{_json({'assessment': valid_assess, 'freightAdjustment': valid_adj})},'{penny_at}','{penny_ctx}')"
            ),
            record_code,
        )
    assert _counts(query) == baseline, (
        "Refused F4 forgery attacks left partial rows or publications"
    )
    print(
        "PASS F4 direct SQL adjustment forgery, wrapper tampering, ID aliasing and atomic refusal",
        flush=True,
    )

    # Policy withdrawal refusal (rollback-only probe)
    main_parcel = str(f4["mainParcelId"])
    main_latest = query(
        "SELECT max(d.effective_at)::text FROM accounting.crude_cost_determinations d "
        "JOIN trading.crude_parcel_cost_enrollments e ON(e.catalog_id,e.id)=(d.catalog_id,d.enrollment_id) "
        f"WHERE(e.catalog_id,e.parcel_id)=('{catalog}','{main_parcel}');"
    )
    main_at = (
        (datetime.fromisoformat(main_latest) + timedelta(microseconds=1))
        .isoformat()
        .replace("+00:00", "Z")
    )
    main_ctx = resolve_ctx(main_at)
    main_bind = (
        f"SELECT security.use_market_context('{catalog}','{main_ctx}');"
        f"SELECT security.use_trading_context('{catalog}','{main_at}');"
    )
    main_cur: dict[str, Any] = json.loads(
        call(
            main_bind
            + f"SELECT security.read_crude_cost_assessment('{catalog}','{main_parcel}')::text"
        )
    )
    # MEDIUM-2 direct SQL cross-parcel statement mismatch refuses crude_cost_source (42501)
    _refused(
        lambda: call(
            main_bind
            + f"SELECT security.read_crude_cost_statement('{catalog}','{f4['edgeParcelId']}','{f4['s1Id']}')::text"
        ),
        "crude_cost_source",
    )

    main_next_op = str(uuid4())
    main_next_cmd = {
        "kind": "revise_freight",
        "parcelId": main_parcel,
        "planId": str(f4["mainPlanId"]),
        "expectedHeadId": main_cur["headId"],
        "sourceVersion": main_cur["sourceVersion"],
        "evidence": "Synthetic policy and same-xact probe",
        "claimId": str(f4["mainClaimId"]),
        "previousRevisionId": str(f4["mainRev3Id"]),
        "currencyCatalogId": currency["catalogId"],
        "currencyRevisionId": currency["revisionId"],
        "currencyCode": currency["code"],
        "state": "actual",
        "amount": "125000",
        "cause": "actual_correction",
        "reason": "Rollback-only probe",
        "documentKey": "SYNTH-F4-PROBE-125K",
        "documentRevision": "1",
        "lineKey": "1",
        "documentDate": "2021-01-15",
    }
    withdrawal = {
        "kind": "withdraw_book",
        "coverageId": main_cur["input"]["coverageId"],
        "evidence": "Synthetic F4 policy withdrawal probe",
    }
    _refused(
        lambda: call(
            f"DO $p$ BEGIN PERFORM security.record_crude_cost_scope('{catalog}','{uuid4()}',"
            f"{_json(withdrawal)},'{main_at}','{main_ctx}');"
            "PERFORM security.finish_operation_read();END $p$;SET CONSTRAINTS ALL DEFERRED;"
            + register_captured_input(query, main_ctx)
            + f"SELECT security.preview_crude_cost('{catalog}','{main_next_op}',{_json(main_next_cmd)},'{main_at}','{main_ctx}')",
            rollback=True,
        ),
        "crude_cost_policy",
    )

    # Same-transaction historical visibility probe
    main_prep = json.loads(
        call(
            f"SELECT security.preview_crude_cost('{catalog}','{main_next_op}',{_json(main_next_cmd)},'{main_at}','{main_ctx}')::text",
            rollback=True,
        )
    )
    main_comp = {
        "assessment": json.loads(
            query(
                f"SELECT accounting.crude_cost_result({_json(main_prep)}-'freightCorrection')::text;"
            )
        ),
        "freightAdjustment": json.loads(
            query(
                f"SELECT accounting.crude_freight_adjustment_result({_json(main_prep)})::text;"
            )
        ),
    }
    observed_head = call(
        f"DO $p$ BEGIN PERFORM security.record_crude_cost('{catalog}','{main_next_op}',"
        f"{_json(main_next_cmd)},{_json(main_comp)},'{main_at}','{main_ctx}');END $p$;"
        + f"SELECT security.read_crude_cost_assessment('{catalog}','{main_parcel}')->>'headId'",
        rollback=True,
    )
    assert observed_head == main_cur["headId"], (
        "Same-transaction freight revision leaked into an earlier certified context read"
    )

    # Historical trading cutoff 1us before rev2 sees ONLY rev1
    pre_rev2_at = (
        (datetime.fromisoformat(str(f4["mainRev2At"])) - timedelta(microseconds=1))
        .isoformat()
        .replace("+00:00", "Z")
    )
    pre_rev2_bind = (
        f"SELECT security.use_market_context('{catalog}','{main_ctx}');"
        f"SELECT security.use_trading_context('{catalog}','{pre_rev2_at}');"
    )
    historical_eff = json.loads(
        call(
            pre_rev2_bind
            + f"SELECT security.read_crude_cost_assessment('{catalog}','{main_parcel}')::text"
        )
    )
    assert historical_eff["accepted"]["assessment"]["total"] == "7100000"
    assert historical_eff["accepted"]["freightAdjustment"] is None
    assert historical_eff["freightClaims"][0]["revision"] == 1
    assert historical_eff["freightClaims"][0]["amount"] == "100000"
    _refused(
        lambda: call(
            pre_rev2_bind
            + f"SELECT security.read_crude_cost_statement('{catalog}','{main_parcel}','{f4['s2Id']}')::text"
        ),
        "crude_cost_source",
    )

    # True D375 knowledge-cutoff (market_context_id) isolation: resolve historical market_context_id
    # at S1's acceptedKnownAt (strictly BEFORE rev2 publication), bind WITH trading_as_of = main_at
    # (AFTER rev2 effective_at!) -> ONLY rev1 is visible and S2 refuses crude_cost_source!
    s1_known_ctx = resolve_ctx(main_at, str(f4["s1KnownAt"]))
    s1_known_bind = (
        f"SELECT security.use_market_context('{catalog}','{s1_known_ctx}');"
        f"SELECT security.use_trading_context('{catalog}','{main_at}');"
    )
    historical_known = json.loads(
        call(
            s1_known_bind
            + f"SELECT security.read_crude_cost_assessment('{catalog}','{main_parcel}')::text"
        )
    )
    assert historical_known["accepted"]["assessment"]["total"] == "7100000"
    assert historical_known["accepted"]["freightAdjustment"] is None
    assert historical_known["freightClaims"][0]["revision"] == 1
    assert historical_known["freightClaims"][0]["state"] == "estimate"
    assert historical_known["freightClaims"][0]["amount"] == "100000"
    _refused(
        lambda: call(
            s1_known_bind
            + f"SELECT security.read_crude_cost_statement('{catalog}','{main_parcel}','{f4['s2Id']}')::text"
        ),
        "crude_cost_source",
    )

    # Revoked RecordParcelCosts vs revoked ReadParcelCosts
    rev2_cmd_row: dict[str, Any] = json.loads(
        query(
            "SELECT jsonb_build_object('operation',operation_id,'request',request,'outcome',outcome)::text "
            "FROM accounting.crude_cost_commands "
            f"WHERE(catalog_id,operation_id)=('{catalog}','{f4['mainRev2Op']}');"
        )
    )
    rev2_body = rev2_cmd_row["request"]["command"]
    rev2_eff = rev2_cmd_row["request"]["effectiveAt"]
    rev2_ctx = resolve_ctx(rev2_eff)
    query(
        "DELETE FROM security.role_permissions WHERE permission='RecordParcelCosts' "
        "AND role_id=(SELECT id FROM security.roles WHERE code='trader');"
    )
    try:
        _refused(
            lambda: call(
                f"SELECT security.preview_crude_cost('{catalog}','{main_next_op}',{_json(main_next_cmd)},'{main_at}','{main_ctx}')",
                rollback=True,
            ),
            "crude_cost_denied",
        )
        _refused(
            lambda: call(
                f"SELECT security.record_crude_cost('{catalog}','{f4['mainRev2Op']}',{_json(rev2_body)},NULL,'{rev2_eff}','{rev2_ctx}')"
            ),
            "crude_cost_denied",
        )
        _refused(
            lambda: call(
                main_bind
                + f"SELECT security.crude_cost_source_status('{catalog}','{f4['mainRev2Op']}')"
            ),
            "crude_cost_denied",
        )
        ro_stmt = json.loads(
            call(
                main_bind
                + f"SELECT security.read_crude_cost_statement('{catalog}','{main_parcel}','{f4['s2Id']}')::text"
            )
        )
        assert ro_stmt["freightAdjustment"]["total"] == "20000"
    finally:
        query(
            "INSERT INTO security.role_permissions SELECT id,'RecordParcelCosts' FROM security.roles WHERE code='trader';"
        )

    query(
        "DELETE FROM security.role_permissions WHERE permission='ReadParcelCosts' "
        "AND role_id=(SELECT id FROM security.roles WHERE code='trader');"
    )
    try:
        _refused(
            lambda: call(
                main_bind
                + f"SELECT security.read_crude_cost_assessment('{catalog}','{main_parcel}')"
            ),
            "crude_cost_denied",
        )
        _refused(
            lambda: call(
                main_bind
                + f"SELECT security.read_crude_cost_statement('{catalog}','{main_parcel}','{f4['s2Id']}')"
            ),
            "crude_cost_denied",
        )
        _refused(
            lambda: call(
                f"SELECT security.preview_crude_cost('{catalog}','{main_next_op}',{_json(main_next_cmd)},'{main_at}','{main_ctx}')",
                rollback=True,
            ),
            "crude_cost_denied",
        )
    finally:
        query(
            "INSERT INTO security.role_permissions SELECT id,'ReadParcelCosts' FROM security.roles WHERE code='trader';"
        )

    # Unauthorized principal with ReadParcelCosts + RecordParcelCosts + ReadMarketData but NO ReadTrades
    # must fail 42501 on reads AND on probing mainRev2Op (MEDIUM-4: never leak crude_cost_conflict).
    blind_role = str(uuid4())
    blind_user = str(uuid4())
    blind_sub = "synthetic_f4_blind_" + uuid4().hex[:12]
    query(f"""
        INSERT INTO security.roles(id,code,name) VALUES('{blind_role}','synthetic_f4_blind','Synthetic no-trade cost role');
        INSERT INTO security.role_permissions VALUES
          ('{blind_role}','ReadMarketData'),('{blind_role}','ReadParcelCosts'),('{blind_role}','RecordParcelCosts');
        INSERT INTO security.principals VALUES('{blind_user}','human',true);
        INSERT INTO security.identity_bindings VALUES('https://preview.invalid','{blind_sub}','{blind_user}','human_interactive');
        INSERT INTO security.workspace_memberships VALUES('{tenant}','{workspace}','{blind_user}','{blind_sub}','Synthetic blind user',true,1);
        INSERT INTO security.role_grants VALUES('{uuid4()}','{blind_user}','{blind_role}','{tenant}','{workspace}','2020-01-01','9999-12-31',false);
    """)
    blind_ctx = call(
        f"SELECT security.resolve_operation_context('{catalog}','{main_at[:10]}',NULL)",
        actor=blind_sub,
    )
    blind_market_bind = (
        f"SELECT security.use_market_context('{catalog}','{blind_ctx}');"
    )
    _refused(
        lambda: call(
            blind_market_bind
            + f"SELECT security.use_trading_context('{catalog}','{main_at}')",
            actor=blind_sub,
        ),
        "No trading access",
    )
    probe_body = rev2_body | {"reason": "Altered probe on existing operationId"}
    _refused(
        lambda: call(
            blind_market_bind
            + f"SELECT security.read_crude_cost_assessment('{catalog}','{main_parcel}')",
            actor=blind_sub,
        ),
        "crude_parcel_denied",
    )
    _refused(
        lambda: call(
            blind_market_bind
            + f"SELECT security.read_crude_cost_statement('{catalog}','{main_parcel}','{f4['s2Id']}')",
            actor=blind_sub,
        ),
        "crude_parcel_denied",
    )
    _refused(
        lambda: call(
            f"SELECT security.recover_crude_cost('{catalog}','{f4['mainRev2Op']}',{_json(probe_body)},'{rev2_eff}','{blind_ctx}')",
            actor=blind_sub,
            rollback=True,
        ),
        "crude_parcel_denied",
    )
    _refused(
        lambda: call(
            f"SELECT security.record_crude_cost('{catalog}','{f4['mainRev2Op']}',{_json(probe_body)},NULL,'{rev2_eff}','{blind_ctx}')",
            actor=blind_sub,
            rollback=True,
        ),
        "crude_parcel_denied",
    )
    # MEDIUM-4: even with full permissions, probing an operationId whose determination is not
    # visible at the bound effective time refuses crude_cost_source before crude_cost_conflict.
    _refused(
        lambda: call(
            f"SELECT security.recover_crude_cost('{catalog}','{f4['mainRev2Op']}',{_json(probe_body)},'{pre_rev2_at}','{main_ctx}')",
            rollback=True,
        ),
        "crude_cost_source",
    )
    _refused(
        lambda: call(
            f"SELECT security.record_crude_cost('{catalog}','{f4['mainRev2Op']}',{_json(probe_body)},NULL,'{pre_rev2_at}','{main_ctx}')",
            rollback=True,
        ),
        "crude_cost_source",
    )

    # Delegated agent (parcel_cost_recorder_agent) semantic recovery & revocation boundary
    agent_id = str(uuid4())
    agent_sub = "synthetic_f4_" + uuid4().hex[:16]
    human_id = query(
        "SELECT principal_id FROM security.identity_bindings WHERE issuer='https://preview.invalid' AND subject='trader';"
    )
    second_human = str(uuid4())
    del1, del2 = str(uuid4()), str(uuid4())
    query(f"""
        INSERT INTO security.principals VALUES('{agent_id}','agent',true);
        INSERT INTO security.identity_bindings VALUES('https://preview.invalid','{agent_sub}','{agent_id}','agent_credential');
        INSERT INTO security.workspace_memberships VALUES('{tenant}','{workspace}','{agent_id}','{agent_sub}','Synthetic F4 agent',true,1);
        INSERT INTO security.role_grants SELECT '{uuid4()}','{agent_id}',id,'{tenant}','{workspace}','2020-01-01','9999-12-31',false
        FROM security.roles WHERE code='parcel_cost_recorder_agent';
        INSERT INTO security.principals VALUES('{second_human}','human',true);
        INSERT INTO security.workspace_memberships VALUES('{tenant}','{workspace}','{second_human}','synthetic_f4_del2','Synthetic F4 delegator 2',true,1);
        INSERT INTO security.role_grants SELECT gen_random_uuid(),'{second_human}',role_id,tenant_id,workspace_id,granted_from,granted_to,false
        FROM security.role_grants WHERE principal_id='{human_id}' AND NOT revoked;
    """)
    for del_id, delegator in ((del1, human_id), (del2, second_human)):
        query(f"""
            INSERT INTO security.agent_delegations VALUES('{del_id}','{agent_id}','{delegator}','{tenant}','{workspace}','2020-01-01','9999-12-31',false);
            INSERT INTO security.delegation_permissions SELECT '{del_id}',p.permission FROM security.role_permissions p
            JOIN security.roles r ON r.id=p.role_id WHERE r.code='parcel_cost_recorder_agent';
        """)
    agent_op = str(uuid4())
    agent_body = rev2_body | {
        "expectedHeadId": main_cur["headId"],
        "sourceVersion": main_cur["sourceVersion"],
    }
    agent_call = (
        f"SELECT security.record_crude_cost('{catalog}','{agent_op}',{_json(agent_body)},"
        f"NULL,'{rev2_eff}','{rev2_ctx}')::text"
    )
    assert (
        json.loads(call(agent_call, actor=agent_sub, delegation=del1))
        == rev2_cmd_row["outcome"]
    )
    _refused(
        lambda: call(agent_call, actor=agent_sub, delegation=del2),
        "crude_cost_conflict",
    )
    query(
        f"DELETE FROM security.delegation_permissions WHERE delegation_id='{del1}' AND permission='RecordParcelCosts';"
    )
    _refused(
        lambda: call(agent_call, actor=agent_sub, delegation=del1),
        "crude_cost_denied",
    )
    print(
        "PASS F4 policy withdrawal, same-xact and D375 knowledge cutoffs, cross-parcel/blind-user privacy, revoked rights and delegated recovery",
        flush=True,
    )


def _check_freight_history_budget(
    query: Query, manifest: dict[str, object], report: dict[str, Any]
) -> None:
    """Qualify CP26 10,000 freight revisions total across claims and >16 MiB statement refusal."""
    catalog, tenant, workspace = (
        str(manifest[key]) for key in ("catalogId", "tenantId", "workspaceId")
    )
    f4: dict[str, Any] = report["f4"]
    currency: dict[str, Any] = report["currency"]
    parcel = str(f4["edgeParcelId"])
    claim_a = str(f4["edgeClaimAId"])
    claim_b = str(f4["edgeClaimBId"])
    info: dict[str, Any] = json.loads(
        query(f"""
        SELECT jsonb_build_object(
          'enrollment',e.id,
          'head',d.id,
          'plan',d.plan_id,
          'claimCount',(SELECT count(*) FROM accounting.crude_freight_claims l
            WHERE(l.catalog_id,l.enrollment_id)=(e.catalog_id,e.id)),
          'totalRevisions',(SELECT count(*) FROM accounting.crude_freight_revisions r
            WHERE(r.catalog_id,r.enrollment_id)=(e.catalog_id,e.id)),
          'claimARevId',(SELECT r.id FROM accounting.crude_freight_revisions r
            WHERE(r.catalog_id,r.claim_id)=(e.catalog_id,'{claim_a}') ORDER BY r.revision DESC LIMIT 1),
          'claimBRevId',(SELECT r.id FROM accounting.crude_freight_revisions r
            WHERE(r.catalog_id,r.claim_id)=(e.catalog_id,'{claim_b}') ORDER BY r.revision DESC LIMIT 1),
          'effectiveAt',d.effective_at
        )::text
        FROM trading.crude_parcel_cost_enrollments e
        JOIN accounting.crude_cost_determinations d ON(d.catalog_id,d.enrollment_id)=(e.catalog_id,e.id)
        WHERE(e.catalog_id,e.parcel_id)=('{catalog}','{parcel}')
        ORDER BY d.revision DESC LIMIT 1;
        """)
    )
    count = 9999 - int(info["totalRevisions"])
    expected_adjustments = 10000 - int(info["claimCount"])
    assert count > 0
    at = (
        (datetime.fromisoformat(info["effectiveAt"]) + timedelta(microseconds=1))
        .isoformat()
        .replace("+00:00", "Z")
    )

    def token() -> str:
        return query(
            "SET SESSION AUTHORIZATION preview_authenticator;"
            f"SELECT security.issue_context('https://preview.invalid','trader','human_interactive','{tenant}','{workspace}',NULL,'preview_runtime',60);"
        )

    context = query(
        "SET SESSION AUTHORIZATION preview_runtime;BEGIN;"
        f"SELECT security.use_context('{token()}');"
        f"SELECT security.resolve_operation_context('{catalog}','{at[:10]}',NULL);COMMIT;"
    )
    registration = register_captured_input(query, context).replace(
        "SELECT security.", "PERFORM security.", 1
    )
    before = _counts(query)
    prefix = str(uuid4())
    op_10000 = str(uuid4())
    op_10001 = str(uuid4())
    stmt_op = str(uuid4())
    claim_b_cmd_base = {
        "kind": "revise_freight",
        "parcelId": parcel,
        "planId": info["plan"],
        "evidence": "Synthetic 10000th freight revision boundary",
        "claimId": claim_b,
        "previousRevisionId": info["claimBRevId"],
        "currencyCatalogId": currency["catalogId"],
        "currencyRevisionId": currency["revisionId"],
        "currencyCode": currency["code"],
        "state": "actual",
        "amount": "0",
        "cause": "actual_correction",
        "reason": "Boundary revision #10000 across multi-claim parcel",
        "documentKey": "SYNTH-F4-LIMIT-10000",
        "documentRevision": "1",
        "lineKey": "1",
        "documentDate": "2021-01-15",
    }

    def run_history_probe(*, oversized_reason: bool) -> None:
        reason_expr = (
            "repeat('R',500)"
            if oversized_reason
            else "'Synthetic boundary history '||hr.n"
        )
        doc_expr = (
            "repeat('D',100)||lpad(hr.n::text,8,'0')"
            if oversized_reason
            else f"'SYNTH-F4-HIST-{prefix[:8]}-'||hr.n"
        )
        doc_rev_expr = "repeat('V',120)" if oversized_reason else "'1'"
        line_expr = "repeat('L',120)" if oversized_reason else "'1'"
        # 120 s guards a hang; the probe takes 6-11 s on CI.
        sql = f"""
            BEGIN;SET LOCAL statement_timeout='120s';SELECT pg_advisory_xact_lock(730849102);
            CREATE TEMP TABLE f4_hist_base ON COMMIT DROP AS
              SELECT d.*,
                (SELECT max(publication_order) FROM trading.publications WHERE catalog_id='{catalog}') AS pub_start,
                (SELECT (n::integer-1) FROM jsonb_array_elements(d.input->'components') WITH ORDINALITY x(v,n)
                 WHERE (v->>'componentId')::uuid='{claim_a}') AS claim_a_idx,
                (SELECT (n::integer-1) FROM jsonb_array_elements(d.input->'components') WITH ORDINALITY x(v,n)
                 WHERE (v->>'componentId')::uuid='{claim_b}') AS claim_b_idx
              FROM accounting.crude_cost_determinations d
              WHERE(d.catalog_id,d.id)=('{catalog}','{info["head"]}');
            CREATE TEMP TABLE f4_hist_rows ON COMMIT DROP AS
              SELECT n,
                ('{prefix[:24]}'||lpad(to_hex(n),12,'0'))::uuid AS id,
                CASE WHEN n=1 THEN b.id ELSE ('{prefix[:24]}'||lpad(to_hex(n-1),12,'0'))::uuid END AS prev_det_id,
                CASE WHEN n=1 THEN '{info["claimARevId"]}'::uuid ELSE ('{prefix[:24]}'||lpad(to_hex(n-1),12,'0'))::uuid END AS prev_rev_id,
                b.pub_start+n AS pub_order
              FROM f4_hist_base b CROSS JOIN generate_series(1,{count}) n;
            INSERT INTO trading.publications
              SELECT '{catalog}',pub_order,pg_current_xact_id() FROM f4_hist_rows ORDER BY n;
            INSERT INTO accounting.crude_freight_revisions(
              catalog_id,id,claim_id,enrollment_id,revision,previous_id,state,amount,
              supplier_id,document_key,document_revision,line_key,evidence,effective_at,publication_order,
              cause,reason,document_date)
            SELECT r0.catalog_id,hr.id,r0.claim_id,r0.enrollment_id,r0.revision+hr.n,hr.prev_rev_id,
              'actual',0,r0.supplier_id,{doc_expr},{doc_rev_expr},{line_expr},
              'Synthetic freight history '||hr.n,b.effective_at,hr.pub_order,
              'actual_correction',{reason_expr},DATE '2021-01-15'
            FROM f4_hist_rows hr CROSS JOIN f4_hist_base b
            JOIN accounting.crude_freight_revisions r0 ON(r0.catalog_id,r0.id)=(b.catalog_id,'{info["claimARevId"]}')
            ORDER BY hr.n;
            WITH vals AS (
              SELECT s.*,encode(sha256(convert_to(s.src::text,'UTF8')),'hex') AS sv
              FROM (
                SELECT hr.*,
                  jsonb_set(b.input-'sourceVersion',ARRAY['components',b.claim_a_idx::text,'revisionId'],to_jsonb(hr.id)) AS src,
                  jsonb_set(b.result,ARRAY['components',b.claim_a_idx::text,'revisionId'],to_jsonb(hr.id)) AS res
                FROM f4_hist_rows hr CROSS JOIN f4_hist_base b
              ) s
            )
            INSERT INTO accounting.crude_cost_determinations
              SELECT b.catalog_id,v.id,b.enrollment_id,b.revision+v.n,v.prev_det_id,b.plan_id,
                b.acquisition_id,b.freight_coverage_id,
                v.sv,
                v.src||jsonb_build_object('sourceVersion',v.sv),
                v.res,b.source_context_id,b.source_known_at,b.effective_at,v.pub_order
              FROM vals v CROSS JOIN f4_hist_base b ORDER BY v.n;
            INSERT INTO accounting.crude_cost_components
              SELECT c.catalog_id,hr.id,c.ordinal,c.acquisition_id,
                CASE WHEN c.ordinal=b.claim_a_idx+1 THEN hr.id ELSE c.freight_revision_id END,
                c.amount,c.remaining_cost
              FROM f4_hist_rows hr CROSS JOIN f4_hist_base b
              JOIN accounting.crude_cost_components c ON(c.catalog_id,c.determination_id)=(b.catalog_id,b.id)
              WHERE hr.n={count};
            INSERT INTO accounting.crude_freight_adjustments(
              catalog_id,determination_id,enrollment_id,claim_id,previous_revision_id,revision_id,
              previous_amount,replacement_amount,total_delta,
              previous_remaining_cost,replacement_remaining_cost,remaining_cost_delta,
              effective_at,publication_order)
            SELECT b.catalog_id,hr.id,b.enrollment_id,'{claim_a}'::uuid,hr.prev_rev_id,hr.id,
              0,0,0,0,0,0,b.effective_at,hr.pub_order
            FROM f4_hist_rows hr CROSS JOIN f4_hist_base b ORDER BY hr.n;
            -- A vacuum that runs before these rows commit counts only the few committed ones, and the
            -- statement read then joins the history by catalog alone: 10000 x 10000 rows. Statistics of the
            -- loaded history are what a real one has, and the lock keeps autovacuum off until the rollback.
            ANALYZE accounting.crude_cost_determinations,accounting.crude_cost_components,
              accounting.crude_freight_revisions,accounting.crude_freight_adjustments;
            CREATE TEMP TABLE f4_hist_probe ON COMMIT DROP AS
              SELECT d.id AS head_id,d.source_version,d.result,
                jsonb_build_object(
                  'assessment',jsonb_set(d.result,ARRAY['components',b.claim_b_idx::text,'revisionId'],to_jsonb('{op_10000}'::uuid)),
                  'freightAdjustment',accounting.crude_freight_adjustment_result(
                    d.input||jsonb_build_object('freightCorrection',jsonb_build_object(
                      'previous',jsonb_build_object('componentId','{claim_b}'::uuid,'revisionId','{info["claimBRevId"]}'::uuid,
                        'predecessorId','{claim_b}'::uuid,'kind','freight','state','actual','amount','0'),
                      'replacement',jsonb_build_object('componentId','{claim_b}'::uuid,'revisionId','{op_10000}'::uuid,
                        'predecessorId','{info["claimBRevId"]}'::uuid,'kind','freight','state','actual','amount','0'))))
                ) AS computed
              FROM f4_hist_base b
              JOIN accounting.crude_cost_determinations d ON(d.catalog_id,d.id)=(b.catalog_id,(SELECT id FROM f4_hist_rows WHERE n={count}));
            GRANT SELECT ON f4_hist_probe TO preview_runtime;
            SET SESSION AUTHORIZATION preview_runtime;SELECT security.use_context('{token()}');
            DO $probe$
            DECLARE head_id uuid;src_ver text;computed jsonb;res jsonb;body jsonb;stmt_cmd jsonb;preview jsonb;accepted jsonb;refused boolean;
            BEGIN
              SELECT p.head_id,p.source_version,p.computed,p.result INTO STRICT head_id,src_ver,computed,res FROM pg_temp.f4_hist_probe p;
              body={_json(claim_b_cmd_base)}||jsonb_build_object('expectedHeadId',head_id,'sourceVersion',src_ver);
              preview=security.preview_crude_cost('{catalog}','{op_10000}',body,'{at}','{context}');
              PERFORM security.finish_operation_read();SET CONSTRAINTS ALL DEFERRED;{registration}
              accepted=security.record_crude_cost('{catalog}','{op_10000}',body,computed,'{at}','{context}');
              IF (accepted->>'freightRevisionId')::uuid<>'{op_10000}'::uuid THEN RAISE EXCEPTION '10000th revision failed';END IF;
              PERFORM security.finish_operation_read();SET CONSTRAINTS ALL DEFERRED;{registration}
              stmt_cmd=jsonb_build_object('kind','retain_statement','parcelId','{parcel}','determinationId',accepted->>'determinationId','evidence','Boundary statement at 10000 revisions');
              IF {"true" if oversized_reason else "false"} THEN
                refused=false;
                BEGIN
                  PERFORM security.preview_crude_cost('{catalog}','{stmt_op}',stmt_cmd,'{at}','{context}');
                EXCEPTION WHEN SQLSTATE 'P0001' THEN
                  IF SQLERRM<>'crude_cost_budget' THEN RAISE;END IF;refused=true;
                END;
                IF NOT refused THEN RAISE EXCEPTION 'oversized_statement_preview_accepted';END IF;
                PERFORM security.finish_operation_read();SET CONSTRAINTS ALL DEFERRED;{registration}
                refused=false;
                BEGIN
                  PERFORM security.record_crude_cost('{catalog}','{stmt_op}',stmt_cmd,computed->'assessment','{at}','{context}');
                EXCEPTION WHEN SQLSTATE 'P0001' THEN
                  IF SQLERRM<>'crude_cost_budget' THEN RAISE;END IF;refused=true;
                END;
                IF NOT refused THEN RAISE EXCEPTION 'oversized_statement_record_accepted';END IF;
                PERFORM security.finish_operation_read();
              ELSE
                PERFORM security.preview_crude_cost('{catalog}','{stmt_op}',stmt_cmd,'{at}','{context}');
                PERFORM security.finish_operation_read();SET CONSTRAINTS ALL DEFERRED;{registration}
                PERFORM security.record_crude_cost('{catalog}','{stmt_op}',stmt_cmd,computed->'assessment','{at}','{context}');
                PERFORM security.finish_operation_read();SET CONSTRAINTS ALL DEFERRED;{registration}
                body=body||jsonb_build_object(
                  'expectedHeadId',accepted->'determinationId',
                  'sourceVersion',preview->'sourceVersion',
                  'previousRevisionId',accepted->'freightRevisionId',
                  'documentKey','SYNTH-F4-LIMIT-10001',
                  'reason','One over lifetime 10000 revision limit');
                refused=false;
                BEGIN
                  PERFORM security.preview_crude_cost('{catalog}','{op_10001}',body,'{at}','{context}');
                EXCEPTION WHEN SQLSTATE 'P0001' THEN
                  IF SQLERRM<>'crude_cost_budget' THEN RAISE;END IF;refused=true;
                END;
                IF NOT refused THEN RAISE EXCEPTION 'freight_history_preview_accepted_10001';END IF;
                PERFORM security.finish_operation_read();SET CONSTRAINTS ALL DEFERRED;{registration}
                refused=false;
                BEGIN
                  PERFORM security.record_crude_cost('{catalog}','{op_10001}',body,computed,'{at}','{context}');
                EXCEPTION WHEN SQLSTATE 'P0001' THEN
                  IF SQLERRM<>'crude_cost_budget' THEN RAISE;END IF;refused=true;
                END;
                IF NOT refused THEN RAISE EXCEPTION 'freight_history_record_accepted_10001';END IF;
                PERFORM security.finish_operation_read();
              END IF;
            END $probe$;
            RESET SESSION AUTHORIZATION;
            DO $owned$
            DECLARE adj jsonb;
            BEGIN
              IF (SELECT count(*) FROM accounting.crude_freight_revisions
                  WHERE(catalog_id,enrollment_id)=('{catalog}','{info["enrollment"]}'))<>10000
              THEN RAISE EXCEPTION 'expected exactly 10000 freight revisions';END IF;
              IF {"true" if oversized_reason else "false"} THEN
                IF EXISTS(SELECT 1 FROM accounting.crude_cost_statements WHERE(catalog_id,id)=('{catalog}','{stmt_op}'))
                THEN RAISE EXCEPTION 'oversized statement committed a row';END IF;
              ELSE
                SELECT accounting.crude_cost_statement_adjustments('{catalog}','{info["enrollment"]}',d.revision,d.effective_at,d.publication_order,true)
                INTO adj FROM accounting.crude_cost_determinations d WHERE(d.catalog_id,d.id)=('{catalog}','{op_10000}');
                IF jsonb_array_length(adj)<>{expected_adjustments}
                THEN RAISE EXCEPTION 'expected % statement adjustments, got %',{expected_adjustments},jsonb_array_length(adj);END IF;
              END IF;
            END $owned$;
            ROLLBACK;
            """
        started = monotonic()
        # The process limit must outlast the probe's own 120 s statement timeout.
        query(sql, timeout=150)
        assert _counts(query) == before, "Freight history probe escaped rollback"
        label = (
            "oversized >16 MiB statement refused atomically before commit"
            if oversized_reason
            else f"10000 revisions + {expected_adjustments} adjustments + statement admitted, 10001 preview/record refused"
        )
        print(
            f"PASS native multi-claim freight revision history ({label}) in {monotonic() - started:.3f}s",
            flush=True,
        )

    run_history_probe(oversized_reason=False)
    run_history_probe(oversized_reason=True)


def run_checks(
    query: Query, manifest: dict[str, object], report: dict[str, Any]
) -> None:
    """Run F4 adversarial SQL, forgery, authority, cutoff and lifetime revision checks."""
    _check_rls_and_reconciliation(query)
    _check_sql_oracle_and_command(query)
    _check_forgery_authority_and_cutoffs(query, manifest, report)
    _check_freight_history_budget(query, manifest, report)
