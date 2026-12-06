"""Independent native F3 numerical and retained-cutoff regressions."""

import json
from collections.abc import Callable
from datetime import datetime, timedelta
from uuid import uuid4

from native_read_transport import register_captured_input


def _literal(value: object) -> str:
    """Quote a synthetic JSON value as a SQL literal, never shell text."""
    return (
        "'" + json.dumps(value, separators=(",", ":")).replace("'", "''") + "'::jsonb"
    )


def _refused(work: Callable[[], str], reason: str) -> None:
    """Require the named refusal instead of accepting any failed request."""
    try:
        work()
    except RuntimeError as error:
        assert reason in str(error), str(error)
    else:
        raise AssertionError("Expected " + reason)


def _numerics(query: Callable[[str], str]) -> None:
    """Check independently known penny allocations and aggregate range limits."""
    components = [
        {
            "componentId": str(uuid4()),
            "revisionId": str(uuid4()),
            "kind": kind,
            "state": "actual",
            "amount": "0.01",
        }
        for kind in ("acquisition", "freight")
    ]
    dispatches = [
        {
            "dispatchId": str(uuid4()),
            "saleTradeId": str(uuid4()),
            "saleRevision": 1,
            "ordinal": ordinal,
            "quantity": "1",
        }
        for ordinal in (1, 2)
    ]
    source = {
        "receiptQuantity": "2",
        "reservedQuantity": "0",
        "freightCoverage": "selected_claims",
        "components": components,
        "dispatches": dispatches,
    }

    def assess(value: object) -> str:
        return query(f"SELECT accounting.crude_cost_result({_literal(value)})::text;")

    result = json.loads(assess(source))
    assert result["total"] == "0.02"
    assert [row["cost"] for row in result["dispatches"]] == ["0", "0.02"]
    assert [row["dispatchCosts"] for row in result["components"]] == [["0", "0.01"]] * 2
    assert result["remainingCost"] == "0"
    missing = source | {
        "components": [
            components[0] | {"state": "missing", "amount": None},
            components[1],
        ]
    }
    result = json.loads(assess(missing))
    assert not result["complete"] and result["total"] is None
    assert [row["cost"] for row in result["dispatches"]] == [None, None]
    assert result["components"][1]["dispatchCosts"] == ["0", "0.01"]
    for field in ("componentId", "revisionId"):
        duplicate = source | {
            "components": [components[0], components[1] | {field: components[0][field]}]
        }
        _refused(lambda: assess(duplicate), "crude_cost_manifest")
    for acquisition in ("0", None):
        large = source | {
            "receiptQuantity": "1",
            "dispatches": [],
            "components": [
                components[0]
                | {
                    "amount": acquisition,
                    "state": "missing" if acquisition is None else "actual",
                },
                components[1] | {"amount": "600000000000000000000000"},
                components[1]
                | {
                    "componentId": str(uuid4()),
                    "revisionId": str(uuid4()),
                    "amount": "600000000000000000000000",
                },
            ],
        }
        _refused(lambda: assess(large), "crude_cost_amount")
    print(
        "PASS native parcel cents, missing-cost suppression and exact aggregate bounds",
        flush=True,
    )


def _instants(query: Callable[[str], str]) -> None:
    """Require lossless UTC service instants at the native command boundary."""
    claim = {
        "claimId": str(uuid4()),
        "claimKey": "synthetic-time-probe",
        "supplierId": str(uuid4()),
        "supplierRevision": 1,
        "supplierRole": "service_vendor",
        "serviceKey": "synthetic-time-service",
        "serviceFrom": "2021-01-14T00:00:00.0000010Z",
        "serviceTo": "2021-01-14T00:00:00.0000020Z",
        "scope": "incurred_inbound_owner_v1",
        "state": "estimate",
        "amount": "1",
        "documentKey": "synthetic-document",
        "documentRevision": "1",
        "lineKey": "1",
        "liabilityEvidence": "Synthetic incurred service",
        "evidence": "Synthetic precision check",
    }
    body = {
        "kind": "adopt_freight",
        "parcelId": str(uuid4()),
        "planId": str(uuid4()),
        "expectedHeadId": None,
        "sourceVersion": "0" * 64,
        "evidence": "Synthetic native service precision",
        "coverage": "selected_claims",
        "currencyCatalogId": str(uuid4()),
        "currencyRevisionId": str(uuid4()),
        "currencyCode": "usd",
        "claims": [claim],
    }

    def normalize(value: object) -> str:
        return query(f"SELECT accounting.crude_cost_command({_literal(value)})::text;")

    normalized = json.loads(normalize(body))
    assert normalized["claims"][0]["serviceFrom"] == "2021-01-14T00:00:00.000001Z"
    for field, instant in (
        ("serviceFrom", "2021-01-14T00:00:00.0000001Z"),
        ("serviceTo", "2021-01-14T00:00:00.0000029Z"),
        ("serviceTo", "9999-12-31T00:00:00Z"),
    ):
        _refused(
            lambda: normalize(body | {"claims": [claim | {field: instant}]}),
            "crude_cost_input",
        )
    print("PASS native service instant precision and trading horizon", flush=True)


def run_checks(
    query: Callable[[str], str], manifest: dict[str, object], report: dict[str, object]
) -> None:
    """Use the owned browser's real parcel; leave transactional probes rolled back."""
    _numerics(query)
    _instants(query)
    catalog, tenant, workspace = (
        str(manifest[key]) for key in ("catalogId", "tenantId", "workspaceId")
    )
    parcel = str(report["parcel"])

    def call(sql: str, *, rollback: bool = False) -> str:
        token = query(
            "SET SESSION AUTHORIZATION preview_authenticator;"
            "SELECT security.issue_context('https://preview.invalid','trader','human_interactive',"
            f"'{tenant}','{workspace}',NULL,'preview_runtime',60);"
        )
        return query(
            "SET SESSION AUTHORIZATION preview_runtime;BEGIN;"
            f"SELECT security.use_context('{token}');"
            + sql
            + (";ROLLBACK;" if rollback else ";COMMIT;")
        )

    latest = query(
        "SELECT max(effective_at)::text FROM ("
        "SELECT d.effective_at FROM accounting.crude_cost_determinations d "
        "JOIN trading.crude_parcel_cost_enrollments e ON(e.catalog_id,e.id)=(d.catalog_id,d.enrollment_id) "
        f"WHERE(e.catalog_id,e.parcel_id)=('{catalog}','{parcel}') UNION ALL "
        "SELECT v.effective_at FROM trading.crude_operational_events v "
        "JOIN trading.crude_parcel_cost_enrollments e ON(e.catalog_id,e.purchase_trade_id)=(v.catalog_id,v.trade_id) "
        f"WHERE(e.catalog_id,e.parcel_id)=('{catalog}','{parcel}') UNION ALL "
        "SELECT effective_at FROM trading.crude_parcel_cost_enrollments "
        f"WHERE catalog_id='{catalog}') moments;"
    )
    at = (
        (datetime.fromisoformat(latest) + timedelta(microseconds=1))
        .isoformat()
        .replace("+00:00", "Z")
    )
    context = call(
        f"SELECT security.resolve_operation_context('{catalog}','{at[:10]}',NULL)"
    )
    bind = f"SELECT security.use_market_context('{catalog}','{context}');SELECT security.use_trading_context('{catalog}','{at}');"
    current = json.loads(
        call(
            bind
            + f"SELECT security.read_crude_cost_assessment('{catalog}','{parcel}')::text"
        )
    )
    body = {
        "kind": "record_determination",
        "parcelId": parcel,
        "planId": current["input"]["planId"],
        "expectedHeadId": current["headId"],
        "sourceVersion": current["sourceVersion"],
        "evidence": "Synthetic same-transaction cutoff probe",
    }
    computed = json.loads(
        query(
            f"SELECT accounting.crude_cost_result({_literal(current['input'])})::text;"
        )
    )
    # The result is calculated before this transaction. Its new determination must
    # not appear through the earlier certified context, even on the same connection.
    operation = str(uuid4())
    observed = call(
        f"DO $probe$ BEGIN PERFORM security.record_crude_cost('{catalog}','{operation}',"
        f"{_literal(body)},{_literal(computed)},'{at}','{context}');END $probe$;"
        + f"SELECT security.read_crude_cost_assessment('{catalog}','{parcel}')->>'headId'",
        rollback=True,
    )
    assert observed == current["headId"], (
        "A historical read included its transaction's later cost determination"
    )
    coverage = current["input"]["coverageId"]
    withdrawal = {
        "kind": "withdraw_book",
        "coverageId": coverage,
        "evidence": "Synthetic preview admission probe",
    }
    statement = {
        "kind": "retain_statement",
        "parcelId": parcel,
        "determinationId": current["headId"],
        "evidence": "Synthetic retained statement",
    }
    _refused(
        lambda: call(
            f"DO $probe$ BEGIN PERFORM security.record_crude_cost_scope('{catalog}','{uuid4()}',"
            f"{_literal(withdrawal)},'{at}','{context}');"
            "PERFORM security.finish_operation_read();END $probe$;SET CONSTRAINTS ALL DEFERRED;"
            + register_captured_input(query, context)
            + f"SELECT security.preview_crude_cost('{catalog}','{uuid4()}',{_literal(statement)},'{at}','{context}')",
            rollback=True,
        ),
        "crude_cost_policy",
    )
    print(
        "PASS same-transaction historical visibility and statement preview policy admission",
        flush=True,
    )
    early_parcel = str(report["earlyParcel"])
    original_invoice, replacement_invoice = (
        str(report[key]) for key in ("preEnrollmentVoided", "preEnrollmentInvoice")
    )
    void_id = query(
        "SELECT id FROM trading.crude_invoice_voids "
        f"WHERE(catalog_id,invoice_id)=('{catalog}','{original_invoice}');"
    )
    history_sql = (
        "SELECT jsonb_agg(jsonb_build_array(p.invoice_id,p.invoice_void_id) ORDER BY p.generation)::text "
        "FROM accounting.book_source_participation p JOIN trading.crude_parcel_cost_enrollments e "
        "ON(e.catalog_id,e.id)=(p.catalog_id,p.enrollment_id) "
        f"WHERE(e.catalog_id,e.parcel_id)=('{catalog}','{early_parcel}');"
    )
    expected_history = [
        [None, None],
        [original_invoice, None],
        [None, void_id],
        [replacement_invoice, None],
    ]
    history = json.loads(query(history_sql))
    assert history[:4] == expected_history
    # The upgrade and enrollment paths share the same capture operation. Repeating
    # it cannot create another generation or reorder retained native documents.
    query(
        "SELECT accounting.capture_crude_invoice_participation(catalog_id,id) "
        "FROM trading.crude_parcel_cost_enrollments "
        f"WHERE(catalog_id,parcel_id)=('{catalog}','{early_parcel}');"
    )
    assert json.loads(query(history_sql)) == history
    print(
        "PASS enrollment retains existing invoice/void/reissue participation exactly once",
        flush=True,
    )
