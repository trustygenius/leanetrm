"""Adversarial native admission and authenticated recovery for F3 cost sources."""

from __future__ import annotations

import json
from collections.abc import Callable
from copy import deepcopy
from datetime import datetime, timedelta
from typing import Any
from uuid import uuid4

Query = Callable[[str], str]


def _json(value: object) -> str:
    """Quote synthetic JSON for a native call without shell interpolation."""
    return (
        "'" + json.dumps(value, separators=(",", ":")).replace("'", "''") + "'::jsonb"
    )


def _refused(work: Callable[[], str], code: str) -> None:
    """Require the specific native refusal and fail if admission succeeds."""
    try:
        work()
    except RuntimeError as error:
        assert code in str(error), str(error)
    else:
        raise AssertionError("Expected " + code)


def _counts(query: Query) -> dict[str, int]:
    """Count every F3 fact and publication to detect incomplete financial writes."""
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
    )
    counts = {
        name: int(query(f"SELECT count(*) FROM accounting.{name};")) for name in tables
    }
    counts["publications"] = int(query("SELECT count(*) FROM trading.publications;"))
    return counts


def run_checks(
    query: Query, manifest: dict[str, object], report: dict[str, object]
) -> None:
    """Challenge genuine persisted native sources through runtime-authorized SQL."""
    catalog, tenant, workspace = (
        str(manifest[key]) for key in ("catalogId", "tenantId", "workspaceId")
    )
    parcel = str(report["parcel"])
    for table in _counts(query):
        if table == "publications":
            continue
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
    assert (
        query("""
        SELECT count(*) FROM accounting.crude_cost_determinations d
        WHERE (SELECT coalesce(jsonb_agg(s.event_id ORDER BY s.event_id),'[]')
          FROM accounting.crude_cost_native_sources s WHERE(s.catalog_id,s.determination_id)=(d.catalog_id,d.id))
        IS DISTINCT FROM (SELECT coalesce(jsonb_agg((v->>'id')::uuid ORDER BY(v->>'id')::uuid),'[]')
          FROM jsonb_array_elements(d.input->'nativeEvents') x(v));
        """)
        == "0"
    )

    def call(
        sql: str,
        *,
        actor: str = "trader",
        delegation: str | None = None,
        rollback: bool = False,
    ) -> str:
        """Issue a genuine human or delegated identity for one native transaction."""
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

    latest = query(
        "SELECT max(d.effective_at)::text FROM accounting.crude_cost_determinations d "
        "JOIN trading.crude_parcel_cost_enrollments e ON(e.catalog_id,e.id)=(d.catalog_id,d.enrollment_id) "
        f"WHERE(e.catalog_id,e.parcel_id)=('{catalog}','{parcel}');"
    )
    at = (
        (datetime.fromisoformat(latest) + timedelta(microseconds=1))
        .isoformat()
        .replace("+00:00", "Z")
    )

    def context(instant: str = at) -> str:
        """Capture a fresh certified cutoff at the command's explicit business date."""
        return call(
            f"SELECT security.resolve_operation_context('{catalog}','{instant[:10]}',NULL)"
        )

    selected = context()
    bind = (
        f"SELECT security.use_market_context('{catalog}','{selected}');"
        f"SELECT security.use_trading_context('{catalog}','{at}');"
    )
    current: dict[str, Any] = json.loads(
        call(
            bind
            + f"SELECT security.read_crude_cost_assessment('{catalog}','{parcel}')::text"
        )
    )
    expected = current["accepted"]["assessment"]
    assert expected["total"] == "7100000"
    assert [row["cost"] for row in expected["dispatches"]] == ["2840000", "2485000"]
    assert expected["remainingCost"] == "1775000"
    body = {
        "kind": "record_determination",
        "parcelId": parcel,
        "planId": current["input"]["planId"],
        "expectedHeadId": current["headId"],
        "sourceVersion": current["sourceVersion"],
        "evidence": "Synthetic native admission challenge",
    }

    def record(
        operation: str,
        command: dict[str, Any],
        computed: object,
        instant: str = at,
        cutoff: str = selected,
    ) -> str:
        """Build the direct native admission call, without trusting a preview hash."""
        result = "NULL" if computed is None else _json(computed)
        return (
            f"SELECT security.record_crude_cost('{catalog}','{operation}',{_json(command)},"
            f"{result},'{instant}','{cutoff}')::text"
        )

    baseline = _counts(query)
    # Both forged values conserve every component and the aggregate total. The
    # independent contractual volume ratio, not conservation, must reject them.
    forged = deepcopy(expected)
    forged["components"][0]["dispatchCosts"][0] = "2800001"
    forged["components"][0]["remainingCost"] = "1749999"
    forged["dispatches"][0]["cost"] = "2840001"
    forged["remainingCost"] = "1774999"
    _refused(lambda: call(record(str(uuid4()), body, forged)), "crude_cost_result")

    # The same forged allocation on a new evidence revision must leave neither
    # adopted acquisition evidence nor an orphan cost/source outcome.
    operation = str(uuid4())
    adoption = body | {
        "kind": "adopt_acquisition",
        "previousEvidenceId": current["input"]["acquisitionEvidenceId"],
        "sourceKind": "receipt",
        "invoiceId": None,
        "goodsCoverage": "goods_only_v1",
    }
    forged["components"][0]["revisionId"] = operation
    _refused(lambda: call(record(operation, adoption, forged)), "crude_cost_result")
    # Caller-selected UUIDs cannot alias the active freight revision when a new
    # acquisition revision is constructed, even through the direct SQL boundary.
    collision = current["input"]["components"][1]["revisionId"]
    aliased = deepcopy(expected)
    aliased["components"][0]["revisionId"] = collision
    _refused(lambda: call(record(collision, adoption, aliased)), "crude_cost_manifest")
    _refused(
        lambda: call(
            f"SELECT security.preview_crude_cost('{catalog}','{collision}',{_json(adoption)},'{at}','{selected}')"
        ),
        "crude_cost_manifest",
    )

    # An omitted freight component with otherwise conserved amounts still fails
    # against the complete persisted manifest.
    omitted = deepcopy(expected)
    omitted["components"] = omitted["components"][:1]
    omitted["total"] = "7000000"
    omitted["remainingCost"] = "1750000"
    omitted["dispatches"][0]["cost"] = "2800000"
    omitted["dispatches"][1]["cost"] = "2450000"
    _refused(lambda: call(record(str(uuid4()), body, omitted)), "crude_cost_result")
    for changed in (
        body | {"expectedHeadId": str(uuid4())},
        body | {"sourceVersion": "0" * 64},
        body | {"planId": str(uuid4())},
    ):
        _refused(
            lambda: call(record(str(uuid4()), changed, expected)), "crude_cost_stale"
        )
    assert _counts(query) == baseline, (
        "Refused results left financial facts or receipts"
    )
    print(
        "PASS native result forgery, omitted sources, stale heads and atomic refusal",
        flush=True,
    )

    original: dict[str, Any] = json.loads(
        query(
            "SELECT jsonb_build_object('operation',c.operation_id,'request',c.request,'outcome',c.outcome)::text "
            "FROM accounting.crude_cost_commands c "
            "JOIN trading.crude_parcel_cost_enrollments e ON(e.catalog_id,e.id)=(c.catalog_id,c.enrollment_id) "
            f"WHERE(e.catalog_id,e.parcel_id)=('{catalog}','{parcel}') "
            "AND c.request->'command'->>'kind'='adopt_acquisition' ORDER BY c.effective_at LIMIT 1;"
        )
    )
    original_body = original["request"]["command"]
    original_at = original["request"]["effectiveAt"]
    original_context = context(original_at)
    replay = record(
        original["operation"], original_body, None, original_at, original_context
    )
    assert json.loads(call(replay)) == original["outcome"], (
        "Exact recovery used later source heads"
    )
    assert _counts(query) == baseline, "Exact retry created a second financial fact"
    _refused(
        lambda: call(
            record(
                original["operation"],
                original_body | {"evidence": "Changed retry"},
                None,
                original_at,
                original_context,
            )
        ),
        "crude_cost_conflict",
    )
    # Adoption's same business fact survives a fresh review head/source token.
    semantic_body = original_body | {
        "expectedHeadId": current["headId"],
        "sourceVersion": current["sourceVersion"],
    }
    semantic_operation = str(uuid4())
    semantic = record(
        semantic_operation, semantic_body, None, original_at, original_context
    )
    assert json.loads(call(semantic)) == original["outcome"]
    after_semantic = _counts(query)
    assert after_semantic == baseline | {
        "crude_cost_commands": baseline["crude_cost_commands"] + 1
    }
    assert json.loads(call(semantic)) == original["outcome"]
    assert _counts(query) == after_semantic

    query(
        "DELETE FROM security.role_permissions WHERE permission='RecordParcelCosts' AND role_id=(SELECT id FROM security.roles WHERE code='trader');"
    )
    try:
        _refused(lambda: call(replay), "crude_cost_denied")
        _refused(
            lambda: call(
                bind
                + f"SELECT security.crude_cost_source_status('{catalog}','{original['operation']}')"
            ),
            "crude_cost_denied",
        )
        assert (
            json.loads(
                call(
                    bind
                    + f"SELECT security.read_crude_cost_assessment('{catalog}','{parcel}')::text"
                )
            )["headId"]
            == current["headId"]
        )
    finally:
        query(
            "INSERT INTO security.role_permissions SELECT id,'RecordParcelCosts' FROM security.roles WHERE code='trader';"
        )
    print(
        "PASS exact and semantic recovery preserve first outcomes and current authority",
        flush=True,
    )

    actor = str(uuid4())
    subject = "synthetic_f3_" + uuid4().hex[:16]
    human = query(
        "SELECT principal_id FROM security.identity_bindings WHERE issuer='https://preview.invalid' AND subject='trader';"
    )
    delegations = [str(uuid4()), str(uuid4())]
    second_human = str(uuid4())
    query(f"""
        INSERT INTO security.principals VALUES('{actor}','agent',true);
        INSERT INTO security.identity_bindings VALUES('https://preview.invalid','{subject}','{actor}','agent_credential');
        INSERT INTO security.workspace_memberships VALUES('{tenant}','{workspace}','{actor}','{subject}','Synthetic F3 operator',true,1);
        INSERT INTO security.role_grants SELECT '{uuid4()}','{actor}',id,'{tenant}','{workspace}','2020-01-01','9999-12-31',false
        FROM security.roles WHERE code='parcel_cost_recorder_agent';
        INSERT INTO security.principals VALUES('{second_human}','human',true);
        INSERT INTO security.workspace_memberships VALUES('{tenant}','{workspace}','{second_human}','synthetic_f3_delegator','Synthetic second delegator',true,1);
        INSERT INTO security.role_grants SELECT gen_random_uuid(),'{second_human}',role_id,tenant_id,workspace_id,granted_from,granted_to,false
        FROM security.role_grants WHERE principal_id='{human}' AND NOT revoked;
        """)
    for delegation, delegator in zip(delegations, (human, second_human), strict=True):
        query(f"""
            INSERT INTO security.agent_delegations VALUES('{delegation}','{actor}','{delegator}','{tenant}','{workspace}','2020-01-01','9999-12-31',false);
            INSERT INTO security.delegation_permissions SELECT '{delegation}',p.permission FROM security.role_permissions p
            JOIN security.roles r ON r.id=p.role_id WHERE r.code='parcel_cost_recorder_agent';
            """)
    delegated_operation = str(uuid4())
    delegated = record(
        delegated_operation, semantic_body, None, original_at, context(original_at)
    )
    assert (
        json.loads(call(delegated, actor=subject, delegation=delegations[0]))
        == original["outcome"]
    )
    assert (
        json.loads(call(delegated, actor=subject, delegation=delegations[0]))
        == original["outcome"]
    )
    _refused(
        lambda: call(delegated, actor=subject, delegation=delegations[1]),
        "crude_cost_conflict",
    )
    query(
        f"DELETE FROM security.delegation_permissions WHERE delegation_id='{delegations[0]}' AND permission='RecordParcelCosts';"
    )
    _refused(
        lambda: call(delegated, actor=subject, delegation=delegations[0]),
        "crude_cost_denied",
    )
    print(
        "PASS delegated cost recovery uses current capabilities and exact original delegation",
        flush=True,
    )
