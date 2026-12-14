"""F6 qualification closing CP01-CP26 direct SQL, RLS, concurrency, scope and live HTTP invariants."""

from __future__ import annotations

import contextlib
import json
import os
import secrets
import shutil
import socket
import subprocess
import time
from collections.abc import Callable, Generator
from concurrent.futures import ThreadPoolExecutor
from copy import deepcopy
from datetime import UTC, datetime, timedelta
from pathlib import Path
from threading import Barrier
from typing import Any
from urllib.request import urlopen
from uuid import uuid4

from fake_model_provider import FakeProvider, Trap
from native_read_transport import register_captured_input
from owned_lifecycle_browser import api_artifact
from owned_process import stop_owned_groups
from preview_client import PreviewClient, example_frame

ROOT = Path(__file__).resolve().parents[1]
Query = Callable[[str], str]


def _json_sql(value: object) -> str:
    """Encode value as a PostgreSQL jsonb literal without shell interpolation."""
    return (
        "'" + json.dumps(value, separators=(",", ":")).replace("'", "''") + "'::jsonb"
    )


def _refused(work: Callable[[], object], expected_code: str) -> None:
    """Require work to fail with expected_code and fail loudly if it succeeds."""
    try:
        work()
    except RuntimeError as error:
        assert expected_code in str(error), str(error)
    else:
        raise AssertionError(f"Expected refusal containing {expected_code!r}")


def _call_as(
    query: Query,
    manifest: dict[str, object],
    subject: str,
    sql: str,
    *,
    rollback: bool = False,
) -> str:
    """Execute sql as subject inside a runtime-authorized transaction."""
    tenant, workspace = str(manifest["tenantId"]), str(manifest["workspaceId"])
    token = query(
        "SET SESSION AUTHORIZATION preview_authenticator;"
        f"SELECT security.issue_context('https://preview.invalid','{subject}','human_interactive',"
        f"'{tenant}','{workspace}',NULL,'preview_runtime',60);"
    )
    finish = "ROLLBACK;" if rollback else "COMMIT;"
    return query(
        "SET SESSION AUTHORIZATION preview_runtime;BEGIN;"
        f"SELECT security.use_context('{token}');{sql};{finish}"
    )


def _bound_prefix(
    query: Query,
    manifest: dict[str, object],
    subject: str,
    *,
    day: str = "2021-01-15",
    at: str = "2021-01-15T23:59:59Z",
    known_at: str | None = None,
) -> tuple[str, str]:
    """Resolve an operation context and return (context_id, bind_sql_prefix)."""
    catalog = str(manifest["catalogId"])
    known_arg = "NULL" if known_at is None else f"'{known_at}'"
    ctx = _call_as(
        query,
        manifest,
        subject,
        f"SELECT security.resolve_operation_context('{catalog}','{day}',{known_arg})",
    )
    bind = (
        f"SELECT security.use_market_context('{catalog}','{ctx}');"
        f"SELECT security.use_trading_context('{catalog}','{at}');"
    )
    return ctx, bind


def _check_cp14_partial_source_hiding(
    query: Query, manifest: dict[str, object], report: dict[str, Any]
) -> None:
    """CP14: hiding any sale, purchase or freight supplier refuses every cost surface without leaks."""
    catalog, tenant, workspace = (
        str(manifest["catalogId"]),
        str(manifest["tenantId"]),
        str(manifest["workspaceId"]),
    )
    parcel = str(report["parcel"])
    purchase = str(report["purchase"])
    sale0 = str(report["sales"][0])
    supplier = str(report["parties"]["counterpartyId"])
    statement_id = str(report["statementId"])

    ctx, bind = _bound_prefix(query, manifest, "trader")
    current = json.loads(
        _call_as(
            query,
            manifest,
            "trader",
            bind
            + f"SELECT security.read_crude_cost_assessment('{catalog}','{parcel}')::text",
        )
    )
    existing_op = query(
        "SELECT c.operation_id::text FROM accounting.crude_cost_commands c "
        "JOIN trading.crude_parcel_cost_enrollments e ON(e.catalog_id,e.id)=(c.catalog_id,c.enrollment_id) "
        f"WHERE(e.catalog_id,e.parcel_id)=('{catalog}','{parcel}') ORDER BY c.effective_at DESC LIMIT 1;"
    )
    assert existing_op, "Expected an existing cost command operation id"

    latest = query(
        "SELECT max(d.effective_at)::text FROM accounting.crude_cost_determinations d "
        "JOIN trading.crude_parcel_cost_enrollments e ON(e.catalog_id,e.id)=(d.catalog_id,d.enrollment_id) "
        f"WHERE(e.catalog_id,e.parcel_id)=('{catalog}','{parcel}');"
    )
    next_at = (
        (datetime.fromisoformat(latest) + timedelta(microseconds=5))
        .isoformat()
        .replace("+00:00", "Z")
    )
    det_cmd = {
        "kind": "record_determination",
        "parcelId": parcel,
        "planId": current["input"]["planId"],
        "expectedHeadId": current["headId"],
        "sourceVersion": current["sourceVersion"],
        "evidence": "Synthetic hidden-source probe",
    }
    expected_result = current["accepted"]["assessment"]

    cases = [
        (
            "hidden_sale",
            (
                f"UPDATE trading_ledger.crude_trade_revisions SET effective_at='2021-01-16T00:00:00Z' "
                f"WHERE(catalog_id,trade_id)=('{catalog}','{sale0}');"
            ),
        ),
        (
            "hidden_purchase",
            (
                f"UPDATE trading_ledger.crude_trade_revisions SET effective_at='2021-01-16T00:00:00Z' "
                f"WHERE(catalog_id,trade_id)=('{catalog}','{purchase}');"
            ),
        ),
        (
            "hidden_supplier",
            (
                f"UPDATE trading.counterparties SET effective_at='2021-01-16T00:00:00Z' "
                f"WHERE(catalog_id,id)=('{catalog}','{supplier}');"
            ),
        ),
        (
            "revoked_read_trades",
            "DELETE FROM security.role_permissions WHERE permission='ReadTrades';",
        ),
    ]
    registration = register_captured_input(query, ctx).replace(
        "SELECT security.", "PERFORM security.", 1
    )
    for label, hide_sql in cases:
        read_token = query(
            "SET SESSION AUTHORIZATION preview_authenticator;"
            "SELECT security.issue_context('https://preview.invalid','trader','human_interactive',"
            f"'{tenant}','{workspace}',NULL,'preview_runtime',60);"
        )
        read_probe = json.loads(
            query(f"""
            BEGIN;
            SET SESSION AUTHORIZATION preview_runtime;
            SELECT security.use_context('{read_token}');
            SELECT security.use_market_context('{catalog}','{ctx}');
            SELECT security.use_trading_context('{catalog}','2021-01-15T23:59:59Z');
            RESET SESSION AUTHORIZATION;
            SET LOCAL session_replication_role = replica;
            {hide_sql}
            SET LOCAL session_replication_role = origin;
            SET LOCAL SESSION AUTHORIZATION preview_runtime;
            DO $$
            DECLARE
             res jsonb := '{{}}'::jsonb;
            BEGIN
             BEGIN
              PERFORM security.read_crude_cost_workspace('{catalog}','{parcel}');
              res := res || jsonb_build_object('workspace', 'ALLOWED');
             EXCEPTION WHEN OTHERS THEN
              res := res || jsonb_build_object('workspace', SQLERRM);
             END;

             BEGIN
              PERFORM security.read_crude_cost_assessment('{catalog}','{parcel}');
              res := res || jsonb_build_object('assessment', 'ALLOWED');
             EXCEPTION WHEN OTHERS THEN
              res := res || jsonb_build_object('assessment', SQLERRM);
             END;

             BEGIN
              PERFORM security.read_crude_cost_statement('{catalog}','{parcel}','{statement_id}');
              res := res || jsonb_build_object('statement', 'ALLOWED');
             EXCEPTION WHEN OTHERS THEN
              res := res || jsonb_build_object('statement', SQLERRM);
             END;

             BEGIN
              PERFORM security.crude_cost_source_status('{catalog}','{existing_op}');
              res := res || jsonb_build_object('status', 'ALLOWED');
             EXCEPTION WHEN OTHERS THEN
              res := res || jsonb_build_object('status', SQLERRM);
             END;

             PERFORM set_config('app.f6_cp14_probe', res::text, true);
            END$$;
            SELECT current_setting('app.f6_cp14_probe');
            ROLLBACK;
            """)
        )
        prev_token = query(
            "SET SESSION AUTHORIZATION preview_authenticator;"
            "SELECT security.issue_context('https://preview.invalid','trader','human_interactive',"
            f"'{tenant}','{workspace}',NULL,'preview_runtime',60);"
        )
        rec_token = query(
            "SET SESSION AUTHORIZATION preview_authenticator;"
            "SELECT security.issue_context('https://preview.invalid','trader','human_interactive',"
            f"'{tenant}','{workspace}',NULL,'preview_runtime',60);"
        )
        preview_err = query(f"""
            BEGIN;
            SET LOCAL session_replication_role = replica;
            {hide_sql}
            SET LOCAL session_replication_role = origin;
            SET LOCAL SESSION AUTHORIZATION preview_runtime;
            DO $$
            DECLARE err text := 'ALLOWED';
            BEGIN
             PERFORM security.use_context('{prev_token}');
             {registration}
             BEGIN
              PERFORM security.preview_crude_cost('{catalog}','{uuid4()}',{_json_sql(det_cmd)},'{next_at}','{ctx}');
             EXCEPTION WHEN OTHERS THEN
              err := SQLERRM;
             END;
             PERFORM set_config('app.f6_cp14_prev', err, true);
            END$$;
            SELECT current_setting('app.f6_cp14_prev');
            ROLLBACK;
            """)
        record_err = query(f"""
            BEGIN;
            SET LOCAL session_replication_role = replica;
            {hide_sql}
            SET LOCAL session_replication_role = origin;
            SET LOCAL SESSION AUTHORIZATION preview_runtime;
            DO $$
            DECLARE err text := 'ALLOWED';
            BEGIN
             PERFORM security.use_context('{rec_token}');
             {registration}
             BEGIN
              PERFORM security.record_crude_cost('{catalog}','{uuid4()}',{_json_sql(det_cmd)},{_json_sql(expected_result)},'{next_at}','{ctx}');
             EXCEPTION WHEN OTHERS THEN
              err := SQLERRM;
             END;
             PERFORM set_config('app.f6_cp14_rec', err, true);
            END$$;
            SELECT current_setting('app.f6_cp14_rec');
            ROLLBACK;
            """)
        probe = {**read_probe, "preview": preview_err, "record": record_err}
        for surface, err in probe.items():
            assert err != "ALLOWED", (label, surface, probe)
            assert any(
                code in err
                for code in (
                    "crude_cost_source",
                    "crude_parcel_source",
                    "crude_parcel_denied",
                    "crude_cost_denied",
                    "crude_lifecycle_denied",
                    "crude_lifecycle_trade",
                )
            ), (label, surface, err)
            assert "7100000" not in err and "1775000" not in err, (label, surface, err)
            assert (
                current["headId"] not in err and current["sourceVersion"] not in err
            ), (
                label,
                surface,
                err,
            )


def _check_cp14_statement_pagination_cap(
    query: Query, manifest: dict[str, object], report: dict[str, Any]
) -> None:
    """CP14: >200 statements cap workspace page at 200 with hasMore=true without weakening full admission."""
    catalog, tenant, workspace = (
        str(manifest["catalogId"]),
        str(manifest["tenantId"]),
        str(manifest["workspaceId"]),
    )
    parcel = str(report["parcel"])
    det_id = str(report["determinationId"])
    existing_count = int(
        query(
            "SELECT count(*) FROM accounting.crude_cost_statements s "
            "JOIN accounting.crude_cost_determinations d ON(d.catalog_id,d.id)=(s.catalog_id,s.determination_id) "
            "JOIN trading.crude_parcel_cost_enrollments e ON(e.catalog_id,e.id)=(d.catalog_id,d.enrollment_id) "
            f"WHERE(e.catalog_id,e.parcel_id)=('{catalog}','{parcel}');"
        )
    )
    det_pub = int(
        query(
            f"SELECT publication_order FROM accounting.crude_cost_determinations WHERE(catalog_id,id)=('{catalog}','{det_id}');"
        )
    )
    det_eff = query(
        f"SELECT to_char(effective_at AT TIME ZONE 'UTC','YYYY-MM-DD\"T\"HH24:MI:SS.US\"Z\"') "
        f"FROM accounting.crude_cost_determinations WHERE(catalog_id,id)=('{catalog}','{det_id}');"
    )
    ctx, _ = _bound_prefix(query, manifest, "trader")
    token = query(
        "SET SESSION AUTHORIZATION preview_authenticator;"
        "SELECT security.issue_context('https://preview.invalid','trader','human_interactive',"
        f"'{tenant}','{workspace}',NULL,'preview_runtime',60);"
    )
    probe = json.loads(
        query(f"""
        BEGIN;
        INSERT INTO accounting.crude_cost_statements(catalog_id,id,determination_id,evidence,effective_at,publication_order)
        SELECT '{catalog}',gen_random_uuid(),'{det_id}','Synthetic paged statement '||n,
               '{det_eff}'::timestamptz + (n * interval '1 microsecond'),{det_pub}
        FROM generate_series(1,205) AS n;
        SET LOCAL SESSION AUTHORIZATION preview_runtime;
        SELECT security.use_context('{token}');
        SELECT security.use_market_context('{catalog}','{ctx}');
        SELECT security.use_trading_context('{catalog}','2021-01-15T23:59:59Z');
        WITH ws AS (SELECT security.read_crude_cost_workspace('{catalog}','{parcel}') AS w),
             ass AS (SELECT security.read_crude_cost_assessment('{catalog}','{parcel}') AS a)
        SELECT jsonb_build_object(
         'pageLen', jsonb_array_length(ws.w->'parcel'->'statements'),
         'total', (ws.w->'parcel'->>'statementsTotal')::integer,
         'hasMore', (ws.w->'parcel'->>'statementsHasMore')::boolean,
         'assessmentTotal', ass.a->'accepted'->'assessment'->>'total',
         'dispatchCount', jsonb_array_length(ass.a->'input'->'dispatches')
        )::text FROM ws, ass;
        ROLLBACK;
        """)
    )
    assert probe["pageLen"] == 200, probe
    assert probe["total"] == existing_count + 205, probe
    assert probe["hasMore"] is True, probe
    assert probe["assessmentTotal"] == "7100000", probe
    assert probe["dispatchCount"] == 2, probe


def _check_cp18_direct_sql_forgery(
    query: Query, manifest: dict[str, object], report: dict[str, Any]
) -> None:
    """CP18: omitting a sale/dispatch while conserving total or substituting source revisions refuses atomically."""
    catalog = str(manifest["catalogId"])
    parcel = str(report["parcel"])
    ctx, bind = _bound_prefix(query, manifest, "trader")
    current = json.loads(
        _call_as(
            query,
            manifest,
            "trader",
            bind
            + f"SELECT security.read_crude_cost_assessment('{catalog}','{parcel}')::text",
        )
    )
    expected = current["accepted"]["assessment"]
    latest = query(
        "SELECT max(d.effective_at)::text FROM accounting.crude_cost_determinations d "
        "JOIN trading.crude_parcel_cost_enrollments e ON(e.catalog_id,e.id)=(d.catalog_id,d.enrollment_id) "
        f"WHERE(e.catalog_id,e.parcel_id)=('{catalog}','{parcel}');"
    )
    next_at = (
        (datetime.fromisoformat(latest) + timedelta(microseconds=5))
        .isoformat()
        .replace("+00:00", "Z")
    )
    cmd = {
        "kind": "record_determination",
        "parcelId": parcel,
        "planId": current["input"]["planId"],
        "expectedHeadId": current["headId"],
        "sourceVersion": current["sourceVersion"],
        "evidence": "Synthetic CP18 direct SQL forgery",
    }

    def counts() -> tuple[str, str, str]:
        return (
            query(
                f"SELECT count(*) FROM accounting.crude_cost_determinations WHERE catalog_id='{catalog}';"
            ),
            query(
                f"SELECT count(*) FROM accounting.crude_cost_commands WHERE catalog_id='{catalog}';"
            ),
            query(
                f"SELECT count(*) FROM trading.publications WHERE catalog_id='{catalog}';"
            ),
        )

    before_counts = counts()

    # (a) Omit sale/dispatch #2 while rolling its 2,485,000 into remainingCost (grand total 7,100,000 conserved).
    omitted_sale = deepcopy(expected)
    omitted_sale["dispatches"] = omitted_sale["dispatches"][:1]
    omitted_sale["remainingCost"] = "4260000"
    omitted_sale["ownedQuantity"] = "60000"
    omitted_sale["components"][0]["dispatchCosts"] = omitted_sale["components"][0][
        "dispatchCosts"
    ][:1]
    omitted_sale["components"][0]["remainingCost"] = "4200000"
    omitted_sale["components"][1]["dispatchCosts"] = omitted_sale["components"][1][
        "dispatchCosts"
    ][:1]
    omitted_sale["components"][1]["remainingCost"] = "60000"
    _refused(
        lambda: _call_as(
            query,
            manifest,
            "trader",
            f"SELECT security.record_crude_cost('{catalog}','{uuid4()}',{_json_sql(cmd)},{_json_sql(omitted_sale)},'{next_at}','{ctx}')",
        ),
        "crude_cost_result",
    )

    # (b) Substitute a component source revisionId while keeping amounts identical.
    swapped_rev = deepcopy(expected)
    swapped_rev["components"][1]["revisionId"] = str(uuid4())
    _refused(
        lambda: _call_as(
            query,
            manifest,
            "trader",
            f"SELECT security.record_crude_cost('{catalog}','{uuid4()}',{_json_sql(cmd)},{_json_sql(swapped_rev)},'{next_at}','{ctx}')",
        ),
        "crude_cost_result",
    )

    # (c) Substitute a dispatchId while keeping amounts identical.
    swapped_dispatch = deepcopy(expected)
    swapped_dispatch["dispatches"][0]["dispatchId"] = str(uuid4())
    _refused(
        lambda: _call_as(
            query,
            manifest,
            "trader",
            f"SELECT security.record_crude_cost('{catalog}','{uuid4()}',{_json_sql(cmd)},{_json_sql(swapped_dispatch)},'{next_at}','{ctx}')",
        ),
        "crude_cost_result",
    )
    assert counts() == before_counts, (before_counts, counts())


def _check_cp20_acquisition_sql_invariants(
    query: Query, manifest: dict[str, object], report: dict[str, Any]
) -> None:
    """CP20: direct SQL checks on crude_acquisition_amount and prepare_crude_cost reject every invalid source."""
    catalog, tenant, workspace = (
        str(manifest["catalogId"]),
        str(manifest["tenantId"]),
        str(manifest["workspaceId"]),
    )
    parcel = str(report["parcel"])
    purchase = str(report["purchase"])
    enrollment_id = query(
        f"SELECT id::text FROM trading.crude_parcel_cost_enrollments WHERE(catalog_id,parcel_id)=('{catalog}','{parcel}');"
    )
    instrument_id = query(
        f"SELECT instrument_id::text FROM trading.crude_trade_revisions WHERE(catalog_id,trade_id,revision)=('{catalog}','{purchase}',1);"
    )
    quote_key = json.loads(
        query(
            "SELECT jsonb_build_object('cat',q.catalog_id,'rev',q.revision_id,'code',q.code)::text "
            "FROM trading.crude_instruments i "
            "JOIN market_data.crude_valuation_assignments a ON(a.catalog_id,a.revision_id,a.code)=(i.catalog_id,i.definition_revision_id,i.assignment_code) "
            "JOIN market_data.curves c ON(c.catalog_id,c.revision_id,c.code)=(a.catalog_id,a.revision_id,a.curve_code) "
            "JOIN ref_data.quote_specifications q ON(q.catalog_id,q.revision_id,q.code)=(a.reference_catalog_id,a.reference_revision_id,c.quote_code) "
            f"WHERE(i.catalog_id,i.instrument_id)=('{catalog}','{instrument_id}');"
        )
    )

    # First verify baseline returns exact +7,000,000.
    baseline_amount = query(
        f"SELECT trim_scale(accounting.crude_acquisition_amount('{catalog}','{enrollment_id}'))::text;"
    )
    assert baseline_amount == "7000000", baseline_amount

    # Rolled-back superuser mutations targeting each CP20 guard in accounting.crude_acquisition_amount.
    mutations = [
        (
            "sale_direction",
            "trading_ledger.crude_trade_revisions",
            f"UPDATE trading_ledger.crude_trade_revisions SET direction=-1 WHERE(catalog_id,trade_id,revision)=('{catalog}','{purchase}',1);",
        ),
        (
            "consideration_direction_plus_one",
            "trading.crude_instruments",
            f"UPDATE trading.crude_instruments SET consideration_direction=1 WHERE(catalog_id,instrument_id)=('{catalog}','{instrument_id}');",
        ),
        (
            "zero_fixed_price",
            "trading.crude_instruments",
            f"UPDATE trading.crude_instruments SET fixed_price=0 WHERE(catalog_id,instrument_id)=('{catalog}','{instrument_id}');",
        ),
        (
            "non_null_handling_fee",
            "trading.crude_instruments",
            f"UPDATE trading.crude_instruments SET handling_fee=1, handling_fee_direction=-1, handling_fee_payment_at=payment_at WHERE(catalog_id,instrument_id)=('{catalog}','{instrument_id}');",
        ),
        (
            "quote_multiplier_not_one",
            "ref_data.quote_specifications",
            f"UPDATE ref_data.quote_specifications SET multiplier=10 WHERE(catalog_id,revision_id,code)=('{quote_key['cat']}','{quote_key['rev']}','{quote_key['code']}');",
        ),
        (
            "mismatched_currency",
            "ref_data.quote_specifications",
            f"UPDATE ref_data.quote_specifications SET currency_code='eur' WHERE(catalog_id,revision_id,code)=('{quote_key['cat']}','{quote_key['rev']}','{quote_key['code']}');",
        ),
    ]
    for label, table, update_sql in mutations:
        outcome = query(f"""
        BEGIN;
        SET LOCAL session_replication_role = replica;
        {update_sql}
        SET LOCAL session_replication_role = origin;
        DO $$
        DECLARE err text := 'ALLOWED';
        BEGIN
         BEGIN
          PERFORM accounting.crude_acquisition_amount('{catalog}','{enrollment_id}');
         EXCEPTION WHEN OTHERS THEN
          err := SQLERRM;
         END;
         PERFORM set_config('app.cp20_res', err, true);
        END$$;
        SELECT current_setting('app.cp20_res');
        ROLLBACK;
        """)
        assert "crude_cost_acquisition" in outcome, (label, table, outcome)

    # Rolled-back invoice-field forgery mutations tested through prepare_crude_cost on an active invoice.
    invoice_id = str(report["invoice"])
    receipt_id = str(report["receipt"])
    sale0_id = str(report["sales"][0])
    persisted_invoice = json.loads(
        query(
            "SELECT jsonb_build_object('amount',trim_scale(amount)::text,'direction',direction)::text "
            f"FROM trading.crude_invoices WHERE(catalog_id,id)=('{catalog}','{invoice_id}');"
        )
    )
    assert persisted_invoice == {"amount": "7000000", "direction": -1}, (
        persisted_invoice
    )
    ctx, bind = _bound_prefix(query, manifest, "trader")
    baseline_assess = json.loads(
        _call_as(
            query,
            manifest,
            "trader",
            bind
            + f"SELECT security.read_crude_cost_assessment('{catalog}','{parcel}')::text",
        )
    )
    inv_cmd = {
        "kind": "adopt_acquisition",
        "parcelId": parcel,
        "planId": baseline_assess["input"]["planId"],
        "expectedHeadId": baseline_assess["headId"],
        "sourceVersion": baseline_assess["sourceVersion"],
        "previousEvidenceId": baseline_assess["input"]["acquisitionEvidenceId"],
        "sourceKind": "invoice",
        "invoiceId": invoice_id,
        "goodsCoverage": "goods_only_v1",
        "evidence": "Synthetic CP20 invoice forgery",
    }
    inv_registration = register_captured_input(query, ctx).replace(
        "SELECT security.", "PERFORM security.", 1
    )
    # Remove voids for report["invoice"] inside the rolled-back probe so it is the sole active invoice,
    # then corrupt one invoice invariant at a time and verify prepare_crude_cost refuses crude_cost_acquisition.
    inv_mutations = [
        (
            "fee_slot_2",
            f"UPDATE trading.crude_invoices SET slot=2 WHERE(catalog_id,id)=('{catalog}','{invoice_id}');",
        ),
        (
            "wrong_direction_plus_1",
            f"UPDATE trading.crude_invoices SET direction=1 WHERE(catalog_id,id)=('{catalog}','{invoice_id}');",
        ),
        (
            "negative_amount",
            f"UPDATE trading.crude_invoices SET amount=-7000000 WHERE(catalog_id,id)=('{catalog}','{invoice_id}');",
        ),
        (
            "fabricated_magnitude",
            f"UPDATE trading.crude_invoices SET amount=7000001 WHERE(catalog_id,id)=('{catalog}','{invoice_id}');",
        ),
        (
            "mismatched_invoice_currency",
            f"UPDATE trading.crude_invoices SET currency_code='eur' WHERE(catalog_id,id)=('{catalog}','{invoice_id}');",
        ),
        (
            "wrong_trade_linkage",
            f"UPDATE trading.crude_invoices SET trade_id='{sale0_id}' WHERE(catalog_id,id)=('{catalog}','{invoice_id}');",
        ),
        (
            "wrong_receipt_linkage",
            f"UPDATE trading.crude_invoices SET receipt_id=gen_random_uuid() WHERE(catalog_id,id)=('{catalog}','{invoice_id}');",
        ),
    ]
    latest = query(
        "SELECT max(d.effective_at)::text FROM accounting.crude_cost_determinations d "
        f"WHERE(d.catalog_id,d.enrollment_id)=('{catalog}','{enrollment_id}');"
    )
    next_at = (
        (datetime.fromisoformat(latest) + timedelta(microseconds=10))
        .isoformat()
        .replace("+00:00", "Z")
    )
    for label, mut_sql in [("valid_invoice", ""), *inv_mutations]:
        token = query(
            "SET SESSION AUTHORIZATION preview_authenticator;"
            "SELECT security.issue_context('https://preview.invalid','trader','human_interactive',"
            f"'{tenant}','{workspace}',NULL,'preview_runtime',60);"
        )
        res = query(f"""
        BEGIN;
        SET LOCAL session_replication_role = replica;
        DELETE FROM trading.crude_invoice_voids WHERE(catalog_id,invoice_id)=('{catalog}','{invoice_id}');
        DELETE FROM trading.crude_invoices WHERE(catalog_id,receipt_id)=('{catalog}','{receipt_id}') AND id<>'{invoice_id}';
        {mut_sql}
        SET LOCAL session_replication_role = origin;
        SET LOCAL SESSION AUTHORIZATION preview_runtime;
        DO $$
        DECLARE
         sv text;
         err text := 'ALLOWED';
        BEGIN
         PERFORM security.use_context('{token}');
         {inv_registration}
         BEGIN
          PERFORM security.use_market_context('{catalog}','{ctx}');
          PERFORM security.use_trading_context('{catalog}','2021-01-15T23:59:59Z');
          sv := security.read_crude_cost_assessment('{catalog}','{parcel}')->>'sourceVersion';
          RAISE EXCEPTION USING ERRCODE='PZ343';
         EXCEPTION WHEN SQLSTATE 'PZ343' THEN NULL;
         END;
         BEGIN
          PERFORM security.preview_crude_cost('{catalog}','{uuid4()}',
           {_json_sql(inv_cmd)} || jsonb_build_object('sourceVersion', sv),'{next_at}','{ctx}');
         EXCEPTION WHEN OTHERS THEN
          err := SQLERRM;
         END;
         PERFORM set_config('app.cp20_inv_res', err, true);
        END$$;
        SELECT current_setting('app.cp20_inv_res');
        ROLLBACK;
        """)
        if label == "valid_invoice":
            assert res == "ALLOWED", res
        else:
            assert "crude_cost_acquisition" in res, (label, res)


def _check_cp22_sql_immutability(
    query: Query, manifest: dict[str, object], report: dict[str, Any]
) -> None:
    """CP22: direct SQL mutation of trading_ledger.crude_trade_revisions.book_id or coverage revisions refuses."""
    catalog = str(manifest["catalogId"])
    purchase = str(report["purchase"])
    coverage_id = str(report["coverageId"])
    _refused(
        lambda: query(
            f"UPDATE trading_ledger.crude_trade_revisions SET book_id='{uuid4()}' "
            f"WHERE(catalog_id,trade_id,revision)=('{catalog}','{purchase}',1);"
        ),
        "immutable",
    )
    _refused(
        lambda: query(
            f"UPDATE accounting.book_coverage_revisions SET evidence='mutated' "
            f"WHERE(catalog_id,id)=('{catalog}','{coverage_id}');"
        ),
        "immutable",
    )
    _refused(
        lambda: query(
            f"DELETE FROM accounting.book_coverage_revisions "
            f"WHERE(catalog_id,id)=('{catalog}','{coverage_id}');"
        ),
        "immutable",
    )
    # Inserting a second revision (revision=2) for the same accounting book must fail CHECK/UNIQUE.
    try:
        query(
            "INSERT INTO accounting.book_coverage_revisions("
            "catalog_id,id,book_id,revision,trading_book_id,profile,"
            "currency_catalog_id,currency_revision_id,currency_code,"
            "quantity_catalog_id,quantity_revision_id,quantity_code,"
            "actor_id,human_id,delegation_id,source_context_id,"
            "publication_order,effective_at,evidence) "
            "SELECT catalog_id,gen_random_uuid(),book_id,2,trading_book_id,profile,"
            "currency_catalog_id,currency_revision_id,currency_code,"
            "quantity_catalog_id,quantity_revision_id,quantity_code,"
            "actor_id,human_id,delegation_id,source_context_id,"
            "publication_order,effective_at,'second revision' "
            f"FROM accounting.book_coverage_revisions WHERE(catalog_id,id)=('{catalog}','{coverage_id}');"
        )
    except RuntimeError as error:
        err = str(error).lower()
        assert (
            "check constraint" in err
            or "unique constraint" in err
            or "duplicate key" in err
        ), str(error)
    else:
        raise AssertionError("Second book coverage revision was admitted")


def _check_cp26_dispatch_under_finance_cap(
    query: Query,
    manifest: dict[str, object],
    parcel_id: str,
    purchase_id: str,
    receipt_id: str,
    alloc_id: str,
) -> None:
    """CP26: native partial dispatch still commits bounded pending participation at the 20,000-determination cap."""
    catalog, tenant, workspace = (
        str(manifest["catalogId"]),
        str(manifest["tenantId"]),
        str(manifest["workspaceId"]),
    )
    info = json.loads(
        query(
            "SELECT jsonb_build_object("
            "'enrollment',e.id,"
            "'det',(SELECT d.id FROM accounting.crude_cost_determinations d WHERE(d.catalog_id,d.enrollment_id)=(e.catalog_id,e.id) ORDER BY d.revision DESC LIMIT 1),"
            "'detAt',(SELECT max(d.effective_at)::text FROM accounting.crude_cost_determinations d WHERE(d.catalog_id,d.enrollment_id)=(e.catalog_id,e.id)),"
            "'ver',(SELECT max(v.version) FROM trading.crude_operational_events v WHERE(v.catalog_id,v.trade_id)=(e.catalog_id,e.purchase_trade_id)),"
            "'evAt',(SELECT max(v.effective_at)::text FROM trading.crude_operational_events v WHERE(v.catalog_id,v.trade_id)=(e.catalog_id,e.purchase_trade_id))"
            ")::text "
            "FROM trading.crude_parcel_cost_enrollments e "
            f"WHERE(e.catalog_id,e.parcel_id)=('{catalog}','{parcel_id}');"
        )
    )
    assert info and info["det"], f"Expected enrolled determination on {parcel_id}"
    ctx, bind = _bound_prefix(query, manifest, "trader")
    cap_registration = register_captured_input(query, ctx).replace(
        "SELECT security.", "PERFORM security.", 1
    )
    cand_assess = json.loads(
        _call_as(
            query,
            manifest,
            "trader",
            bind
            + f"SELECT security.read_crude_cost_assessment('{catalog}','{parcel_id}')::text",
        )
    )
    cand_cmd = {
        "kind": "record_determination",
        "parcelId": parcel_id,
        "planId": cand_assess["input"]["planId"],
        "expectedHeadId": cand_assess["headId"],
        "sourceVersion": cand_assess["sourceVersion"],
        "evidence": "Synthetic CP26 dispatch cap probe",
    }
    cand_before_ord = int(
        query(
            f"SELECT coalesce(max(ordinal),0) FROM trading.crude_parcel_cost_dispatches WHERE(catalog_id,enrollment_id)=('{catalog}','{info['enrollment']}');"
        )
    )
    cand_before_part = int(
        query(
            f"SELECT count(*) FROM accounting.book_source_participation WHERE(catalog_id,enrollment_id)=('{catalog}','{info['enrollment']}');"
        )
    )
    cand_fin_at = (
        (
            max(
                datetime.fromisoformat(info["detAt"]),
                datetime.fromisoformat(info["evAt"]),
                datetime.fromisoformat(
                    query(
                        f"SELECT trading.crude_parcel_latest_effective('{catalog}','{parcel_id}')::text;"
                    )
                ),
            )
            + timedelta(seconds=1)
        )
        .isoformat()
        .replace("+00:00", "Z")
    )
    cand_disp_at = (
        (datetime.fromisoformat(cand_fin_at) + timedelta(seconds=1))
        .isoformat()
        .replace("+00:00", "Z")
    )
    disp_token = query(
        "SET SESSION AUTHORIZATION preview_authenticator;"
        "SELECT security.issue_context('https://preview.invalid','trader','human_interactive',"
        f"'{tenant}','{workspace}',NULL,'preview_runtime',60);"
    )
    disp_probe = json.loads(
        query(f"""
        BEGIN;
        SET LOCAL session_replication_role = replica;
        UPDATE accounting.crude_cost_determinations SET revision = 20000 WHERE(catalog_id,id)=('{catalog}','{info["det"]}');
        SET LOCAL session_replication_role = origin;
        SET SESSION AUTHORIZATION preview_runtime;
        DO $$
        DECLARE
         fin_err text := 'ALLOWED';
         disp_out jsonb;
        BEGIN
         PERFORM security.use_context('{disp_token}');
         {cap_registration}
         BEGIN
          PERFORM security.preview_crude_cost('{catalog}','{uuid4()}',{_json_sql(cand_cmd)},'{cand_fin_at}','{ctx}');
         EXCEPTION WHEN OTHERS THEN
          fin_err := SQLERRM;
         END;
         disp_out := security.record_crude_lifecycle(
          '{catalog}','dispatch',
          jsonb_build_object(
           'context',jsonb_build_object('snapshotId','{uuid4()}','convention','physical_crude_fixed_volume_v1','knowledgeMode','current'),
           'tradeId','{purchase_id}','expectedRevision',1,'expectedVersion',{info["ver"]},'operationId','{uuid4()}',
           'businessKey','SYNTHETIC-CP26-DISP','profile','physical_crude_receipt_cash_v1',
           'effectiveAt','{cand_disp_at}','evidence','Synthetic CP26 dispatch under cap',
           'receiptId','{receipt_id}','allocationId','{alloc_id}','quantity','1','titleTransferred',true
          ),'2021-01-15T23:59:59Z','{ctx}'
         );
         PERFORM security.finish_operation_read();
         PERFORM set_config('app.cp26_disp_err', fin_err, true);
         PERFORM set_config('app.cp26_disp_id', disp_out->>'eventId', true);
        END$$;
        RESET SESSION AUTHORIZATION;
        SELECT jsonb_build_object(
         'finErr', current_setting('app.cp26_disp_err'),
         'dispatchId', current_setting('app.cp26_disp_id'),
         'afterOrd', (SELECT coalesce(max(ordinal),0) FROM trading.crude_parcel_cost_dispatches
           WHERE(catalog_id,enrollment_id)=('{catalog}','{info["enrollment"]}')),
         'afterPart', (SELECT count(*) FROM accounting.book_source_participation
           WHERE(catalog_id,enrollment_id)=('{catalog}','{info["enrollment"]}'))
        )::text;
        ROLLBACK;
        """)
    )
    assert "crude_cost_budget" in disp_probe["finErr"], disp_probe
    assert disp_probe["afterOrd"] == cand_before_ord + 1, (
        cand_before_ord,
        disp_probe,
    )
    assert disp_probe["afterPart"] == cand_before_part + 1, (
        cand_before_part,
        disp_probe,
    )
    assert disp_probe["dispatchId"], disp_probe


def _check_cp26_invoice_void_under_finance_cap(
    query: Query,
    manifest: dict[str, object],
    parcel_id: str,
    purchase_id: str,
    invoice_id: str,
) -> None:
    """CP26: at the 20,000-determination finance cap, finance writes refuse crude_cost_budget while native invoice void still commits bounded participation."""
    catalog, tenant, workspace = (
        str(manifest["catalogId"]),
        str(manifest["tenantId"]),
        str(manifest["workspaceId"]),
    )
    inv = json.loads(
        query(
            "SELECT jsonb_build_object("
            "'enrollment',e.id,"
            "'det',(SELECT d.id FROM accounting.crude_cost_determinations d WHERE(d.catalog_id,d.enrollment_id)=(e.catalog_id,e.id) ORDER BY d.revision DESC LIMIT 1),"
            "'detAt',(SELECT max(d.effective_at)::text FROM accounting.crude_cost_determinations d WHERE(d.catalog_id,d.enrollment_id)=(e.catalog_id,e.id)),"
            "'ver',(SELECT max(v.version) FROM trading.crude_operational_events v WHERE(v.catalog_id,v.trade_id)=(e.catalog_id,e.purchase_trade_id)),"
            "'evAt',(SELECT max(v.effective_at)::text FROM trading.crude_operational_events v WHERE(v.catalog_id,v.trade_id)=(e.catalog_id,e.purchase_trade_id))"
            ")::text "
            "FROM trading.crude_parcel_cost_enrollments e "
            f"WHERE(e.catalog_id,e.parcel_id)=('{catalog}','{parcel_id}');"
        )
    )
    assert inv and inv["det"], f"Expected enrolled determination on {parcel_id}"
    ctx, bind = _bound_prefix(query, manifest, "trader")
    cap_registration = register_captured_input(query, ctx).replace(
        "SELECT security.", "PERFORM security.", 1
    )
    parcel_assess = json.loads(
        _call_as(
            query,
            manifest,
            "trader",
            bind
            + f"SELECT security.read_crude_cost_assessment('{catalog}','{parcel_id}')::text",
        )
    )
    cap_cmd = {
        "kind": "record_determination",
        "parcelId": parcel_id,
        "planId": parcel_assess["input"]["planId"],
        "expectedHeadId": parcel_assess["headId"],
        "sourceVersion": parcel_assess["sourceVersion"],
        "evidence": "Synthetic CP26 cap probe",
    }
    token = query(
        "SET SESSION AUTHORIZATION preview_authenticator;"
        "SELECT security.issue_context('https://preview.invalid','trader','human_interactive',"
        f"'{tenant}','{workspace}',NULL,'preview_runtime',60);"
    )
    fin_at = (
        (
            max(
                datetime.fromisoformat(inv["detAt"]),
                datetime.fromisoformat(inv["evAt"]),
                datetime.fromisoformat(
                    query(
                        f"SELECT trading.crude_parcel_latest_effective('{catalog}','{parcel_id}')::text;"
                    )
                ),
            )
            + timedelta(seconds=1)
        )
        .isoformat()
        .replace("+00:00", "Z")
    )
    void_at = (
        (datetime.fromisoformat(fin_at) + timedelta(seconds=1))
        .isoformat()
        .replace("+00:00", "Z")
    )
    before_part = int(
        query(
            f"SELECT count(*) FROM accounting.book_source_participation WHERE(catalog_id,enrollment_id)=('{catalog}','{inv['enrollment']}');"
        )
    )
    probe = json.loads(
        query(f"""
        BEGIN;
        SET LOCAL session_replication_role = replica;
        UPDATE accounting.crude_cost_determinations
        SET revision = 20000
        WHERE(catalog_id,id)=('{catalog}','{inv["det"]}');
        SET LOCAL session_replication_role = origin;
        SET SESSION AUTHORIZATION preview_runtime;
        DO $$
        DECLARE
         fin_err text := 'ALLOWED';
         void_out jsonb;
        BEGIN
         PERFORM security.use_context('{token}');
         {cap_registration}
         BEGIN
          PERFORM security.preview_crude_cost('{catalog}','{uuid4()}',{_json_sql(cap_cmd)},'{fin_at}','{ctx}');
         EXCEPTION WHEN OTHERS THEN
          fin_err := SQLERRM;
         END;

         void_out := security.record_crude_lifecycle(
          '{catalog}','invoice_void',
          jsonb_build_object(
           'context',jsonb_build_object('snapshotId','{uuid4()}','convention','physical_crude_fixed_volume_v1','knowledgeMode','current'),
           'tradeId','{purchase_id}','expectedRevision',1,'expectedVersion',{inv["ver"]},'operationId','{uuid4()}',
           'businessKey','SYNTHETIC-CP26-VOID','profile','physical_crude_receipt_cash_v1',
           'effectiveAt','{void_at}','evidence','Synthetic CP26 void under cap',
           'invoiceId','{invoice_id}','reversalPolicy','crude_record_correction_v1'
          ),'2021-01-15T23:59:59Z','{ctx}'
         );
         PERFORM security.finish_operation_read();
         PERFORM set_config('app.cp26_fin_err', fin_err, true);
         PERFORM set_config('app.cp26_void_id', void_out->>'eventId', true);
        END$$;
        RESET SESSION AUTHORIZATION;
        SELECT jsonb_build_object(
         'finErr', current_setting('app.cp26_fin_err'),
         'voidEventId', current_setting('app.cp26_void_id'),
         'afterPart', (SELECT count(*) FROM accounting.book_source_participation
           WHERE(catalog_id,enrollment_id)=('{catalog}','{inv["enrollment"]}'))
        )::text;
        ROLLBACK;
        """)
    )
    assert "crude_cost_budget" in probe["finErr"], probe
    assert probe["afterPart"] == before_part + 1, (before_part, probe)
    assert probe["voidEventId"], probe


def run_sql_checks(
    query: Query, manifest: dict[str, object], report: dict[str, Any]
) -> None:
    """Run rolled-back SQL F6 qualification probes (CP14, CP18, CP20, CP22)."""
    _check_cp14_partial_source_hiding(query, manifest, report)
    _check_cp14_statement_pagination_cap(query, manifest, report)
    _check_cp18_direct_sql_forgery(query, manifest, report)
    _check_cp20_acquisition_sql_invariants(query, manifest, report)
    _check_cp22_sql_immutability(query, manifest, report)
    print(
        "PASS F6 SQL qualification: CP14 partial-source visibility/revocation hiding & >200 statement cap, "
        "CP18 omitted-sale/source forgery, CP20 direct acquisition/invoice guards, "
        "CP22 trade-book & coverage immutability",
        flush=True,
    )


@contextlib.contextmanager
def owned_preview_api(
    query: Query,
    manifest: dict[str, object],
    dotnet: Path,
    *,
    with_fake_provider: bool = False,
) -> Generator[tuple[str, FakeProvider | None, Trap | None]]:
    """Start an isolated local-preview OpenEtrm.Api process against the active PG19 socket."""
    pg_socket = Path(query("SHOW unix_socket_directories;")).resolve()
    pg_port = query("SHOW port;").strip()
    pg_db = query("SELECT current_database();").strip()
    api_source = api_artifact(ROOT / "src/OpenEtrm.Api/bin/Debug/net10.0")
    children: list[object] = []
    fake_provider: FakeProvider | None = None
    proxy_trap: Trap | None = None
    stage = pg_socket
    run_id = str(uuid4())
    (stage / ".openetrm-preview").write_text(run_id)
    (stage / "manifest.json").write_text(json.dumps(manifest))
    (stage / "manifest.json").chmod(0o600)
    shutil.copyfile(
        ROOT / "deploy/process-limits.example.json", stage / "process-limits.json"
    )
    if not (stage / "web").exists():
        shutil.copytree(ROOT / "web/dist", stage / "web")
    if not (stage / "api").exists():
        shutil.copytree(api_source, stage / "api")
    env = {
        k: v
        for k, v in os.environ.items()
        if not k.startswith(("PG", "OPENETRM_", "ASPNETCORE_", "DOTNET_"))
    }
    env.update(
        OPENETRM_PREVIEW_ROOT=str(stage),
        OPENETRM_PREVIEW_WEB=str(stage / "web"),
    )
    for var, fname in (
        ("OPENETRM_PREVIEW_CREDENTIAL_KEY", "credential.key"),
        ("OPENETRM_PREVIEW_CREDENTIAL_RETRY_KEY", "credential-retry.key"),
    ):
        key_path = stage / fname
        if not key_path.exists():
            key_path.write_bytes(secrets.token_bytes(32))
            key_path.chmod(0o600)
        env[var] = str(key_path)

    def conn(login: str, cmd_timeout: int) -> str:
        return (
            f"Host={pg_socket};Port={pg_port};Database={pg_db};Username={login};"
            f"SSL Mode=Disable;Timeout=5;Command Timeout={cmd_timeout};Maximum Pool Size=8"
        )

    env.update(
        OPENETRM_PREVIEW_RUNTIME=conn("preview_runtime", 30),
        OPENETRM_PREVIEW_AUTHENTICATOR=conn("preview_authenticator", 5),
    )
    with socket.socket() as sock:
        sock.bind(("127.0.0.1", 0))
        port = sock.getsockname()[1]
    env["OPENETRM_PREVIEW_PORT"] = str(port)
    url = f"http://127.0.0.1:{port}"
    log_path = stage / f"f6-api-{run_id[:8]}.log"
    try:
        if with_fake_provider:
            fake_provider = FakeProvider()
            proxy_trap = Trap()
            env.update(
                OPENETRM_PROVIDER_CHECK_ENDPOINT=fake_provider.url,
                no_proxy="",
                NO_PROXY="",
                http_proxy=proxy_trap.url,
                https_proxy=proxy_trap.url,
                all_proxy=proxy_trap.url,
                HTTP_PROXY=proxy_trap.url,
                HTTPS_PROXY=proxy_trap.url,
                ALL_PROXY=proxy_trap.url,
            )
        with log_path.open("w") as api_log:
            proc = subprocess.Popen(
                [
                    str(dotnet),
                    str(stage / "api/OpenEtrm.Api.dll"),
                    "--local-preview",
                ],
                cwd=ROOT,
                env=env,
                stdout=api_log,
                stderr=subprocess.STDOUT,
                start_new_session=True,
            )
            children.append(proc)
            deadline = time.monotonic() + 25
            while True:
                if proc.poll() is not None:
                    raise RuntimeError(log_path.read_text())
                try:
                    with urlopen(url + "/api/health", timeout=0.5) as resp:
                        health = json.load(resp)
                    assert health["runId"] == run_id
                    break
                except OSError:
                    if time.monotonic() > deadline:
                        raise RuntimeError(
                            "Owned F6 preview API did not start.\n"
                            + log_path.read_text()
                        ) from None
                    time.sleep(0.1)
            yield url, fake_provider, proxy_trap
    finally:
        stop_owned_groups(children)
        if fake_provider is not None:
            fake_provider.close()
        if proxy_trap is not None:
            proxy_trap.close()


def _normalize_native_response(payload: Any, replacements: dict[str, str]) -> Any:
    """Replace parcel/trade/event/operation-specific IDs and dynamic timestamps for equivalence assertions."""
    if isinstance(payload, dict):
        out: dict[str, Any] = {}
        for key, value in payload.items():
            if key in ("knownAt", "knownFrom", "contextId", "ownerId", "at"):
                out[key] = "<TS>"
            elif key in ("effectiveAt", "recordedAt", "bookedAt"):
                out[key] = "<EFF>"
            else:
                out[key] = _normalize_native_response(value, replacements)
        return out
    if isinstance(payload, list):
        return [_normalize_native_response(item, replacements) for item in payload]
    if isinstance(payload, str):
        text = payload
        for raw, token in replacements.items():
            if raw:
                text = text.replace(raw, token)
        return text
    return payload


def run_live_checks(
    url: str,
    query: Query,
    manifest: dict[str, object],
    packet: dict[str, Any],
) -> dict[str, Any]:
    """Qualify remaining CP09-CP26 live HTTP, concurrency, structural and non-disclosure invariants."""
    catalog = str(manifest["catalogId"])
    day = "2021-01-15"
    business: dict[str, Any] = {
        "effectiveOn": day,
        "knowledgeMode": "current",
        "retained": None,
        "convention": "facility_business_date_end_utc_v1",
    }

    def make_client(
        profile: str,
    ) -> tuple[PreviewClient, dict[str, Any], dict[str, Any]]:
        client = PreviewClient(url)
        client.bootstrap()
        client.call("profile", {"profile": profile})
        ws = client.call("workspace")
        b_frame = example_frame(client, "2020-12-18T16:00:00Z", ws)
        n_frame = example_frame(client, day + "T08:00:00Z", ws)
        return (
            client,
            {
                "snapshotId": b_frame["id"],
                "convention": "physical_crude_fixed_volume_v1",
                "knowledgeMode": "current",
            },
            {
                "snapshotId": n_frame["id"],
                "convention": "physical_crude_fixed_volume_v1",
                "knowledgeMode": "current",
            },
        )

    trader, booking_ctx, native_ctx = make_client("trader")
    editor, _, editor_native_ctx = make_client("editor")
    risk, _, _ = make_client("risk")

    parties: dict[str, Any] = packet["parties"]
    book_a: str = str(packet["bookId"])
    physical_cal: dict[str, Any] = packet["physicalCalendar"]
    cash_cal: dict[str, Any] = packet["cashCalendar"]

    crude_catalog = trader.call("crude/catalog", booking_ctx)
    assignment = crude_catalog["assignments"][0]
    profile = crude_catalog["profiles"][0]
    directory = trader.call("crude/parcels/directory", {"context": business})
    point = directory["choices"]["deliveryPoints"][0]
    currency: dict[str, Any] = {
        "catalogId": point["deliveryReferenceCatalogId"],
        "revisionId": point["deliveryReferenceRevisionId"],
        "code": "usd",
    }
    trader_owner: str = str(directory["ownerId"])
    risk_owner: str = str(
        risk.call("crude/parcels/directory", {"context": business})["ownerId"]
    )

    # Ensure a second same-entity trading book Book B exists for CP22 cross-book tests.
    book_b = str(uuid4())
    query(
        "INSERT INTO trading.books(catalog_id,id,portfolio_id,name,publication_order,effective_at) "
        f"SELECT catalog_id,'{book_b}',portfolio_id,'Synthetic F6 Book B',publication_order,effective_at "
        f"FROM trading.books WHERE(catalog_id,id)=('{catalog}','{book_a}');"
    )

    cursor = datetime(2021, 1, 15, 7, 10, 0, tzinfo=UTC)

    def tick() -> str:
        nonlocal cursor
        cursor += timedelta(seconds=1)
        assert cursor < datetime(2021, 1, 15, 8, 0, 0, tzinfo=UTC)
        return cursor.strftime("%Y-%m-%dT%H:%M:%SZ")

    def book_trade(
        direction: str,
        quantity: str,
        price: str,
        *,
        book_id: str = book_a,
        handling_fee: str | None = None,
    ) -> str:
        return str(
            trader.call(
                "crude/book",
                {
                    **booking_ctx,
                    **parties,
                    "operationId": str(uuid4()),
                    "bookId": book_id,
                    "definitionRevisionId": assignment["definitionRevisionId"],
                    "assignmentCode": assignment["code"],
                    "profile": profile["code"],
                    "quantityBasis": profile["quantityBasis"],
                    "tolerance": profile["tolerance"],
                    "discounting": profile["discounting"],
                    "direction": direction,
                    "quantity": quantity,
                    "deliveryFrom": "2021-01-01T00:00:00Z",
                    "deliveryTo": "2021-02-01T00:00:00Z",
                    "paymentAt": "2021-02-01T00:00:00Z",
                    "fixedPrice": price,
                    "considerationDirection": "pay"
                    if direction == "receive"
                    else "receive",
                    "handlingFee": handling_fee,
                    "handlingFeeDirection": "pay" if handling_fee is not None else None,
                    "handlingFeePaymentAt": "2021-02-01T00:00:00Z"
                    if handling_fee is not None
                    else None,
                    "deliveryCalendarPolicy": physical_cal,
                    "considerationCalendarPolicy": cash_cal,
                    "feeCalendarPolicy": cash_cal if handling_fee is not None else None,
                },
            )["tradeId"]
        )

    def parcel_write(
        cmd: dict[str, Any], *, at: str | None = None, expected: int = 200
    ) -> dict[str, Any]:
        return trader.call(
            "crude/parcels/record",
            {
                "context": business,
                "ownerId": trader_owner,
                "operationId": str(uuid4()),
                "effectiveAt": at or tick(),
                "command": cmd,
            },
            expected=expected,
        )

    def read_parcel(parcel_id: str, client: PreviewClient = trader) -> dict[str, Any]:
        return client.call(
            "crude/parcels/read", {"context": business, "parcelId": parcel_id}
        )

    def parcel_head(parcel_id: str) -> dict[str, Any]:
        return json.loads(
            query(
                "SELECT jsonb_build_object("
                f"'stateVersion',trading.crude_parcel_state_version('{catalog}','{parcel_id}',NULL,NULL,true),"
                "'stageRevision',(SELECT max(revision) FROM trading.crude_parcel_stages "
                f"WHERE(catalog_id,parcel_id)=('{catalog}','{parcel_id}')),"
                "'governingRevision',(SELECT max(revision) FROM trading.crude_parcel_governing_selections "
                f"WHERE(catalog_id,parcel_id)=('{catalog}','{parcel_id}')),"
                "'planId',(SELECT id FROM trading.crude_parcel_allocation_plans "
                f"WHERE(catalog_id,parcel_id)=('{catalog}','{parcel_id}') ORDER BY revision DESC LIMIT 1),"
                "'lines',coalesce((SELECT jsonb_agg(jsonb_build_object("
                "'ordinal',a.ordinal,'role',a.allocation_role,'tradeId',a.trade_id) ORDER BY a.ordinal) "
                "FROM trading.crude_parcel_allocations a "
                "WHERE(a.catalog_id,a.plan_id)=("
                f"'{catalog}',(SELECT id FROM trading.crude_parcel_allocation_plans "
                f"WHERE(catalog_id,parcel_id)=('{catalog}','{parcel_id}') ORDER BY revision DESC LIMIT 1)"
                ")),'[]'))::text;"
            )
        )

    def native_op(
        client: PreviewClient,
        context: dict[str, Any],
        trade_id: str,
        kind: str,
        fields: dict[str, Any],
        *,
        at: str | None = None,
        business_key: str | None = None,
        operation_id: str | None = None,
        expected: int = 200,
    ) -> dict[str, Any]:
        state = client.call(
            "crude/operations/read", {"context": context, "tradeId": trade_id}
        )
        body = {
            "context": context,
            "tradeId": trade_id,
            "expectedRevision": state["head"]["revision"],
            "expectedVersion": state["version"],
            "operationId": operation_id or str(uuid4()),
            "businessKey": business_key or ("SYNTHETIC-F6-" + uuid4().hex),
            "profile": state["profile"],
            "effectiveAt": at or tick(),
            "evidence": "Synthetic F6 physical operation",
            **fields,
        }
        if kind == "invoice":
            body["previewHash"] = client.call("crude/operations/invoice/preview", body)[
                "previewHash"
            ]
            return client.call(
                "crude/operations/invoice/issue", body, expected=expected
            )
        return client.call("crude/operations/" + kind, body, expected=expected)

    def create_parcel(key: str, quantity: str, *, mode: str = "marine_vessel") -> str:
        return str(
            parcel_write(
                {
                    "kind": "create",
                    "parcelKey": key,
                    "transportMode": mode,
                    "legalEntityId": parties["legalEntityId"],
                    "legalEntityRevision": parties["legalEntityRevision"],
                    "deliveryReferenceCatalogId": point["deliveryReferenceCatalogId"],
                    "deliveryReferenceRevisionId": point["deliveryReferenceRevisionId"],
                    "commodityCode": point["commodityCode"],
                    "gradeCode": point["gradeCode"],
                    "originFacilityCode": point["facilityCode"],
                    "originCustodyPointCode": point["custodyPointCode"],
                    "destinationFacilityCode": point["facilityCode"],
                    "destinationCustodyPointCode": point["custodyPointCode"],
                    "stage": "planned",
                    "liftingFrom": f"{day}T00:00:00Z",
                    "liftingTo": f"{day}T23:00:00Z",
                    "quantity": quantity,
                    "carrierReference": key,
                    "discrepancyTolerancePercent": None,
                    "evidence": "Synthetic F6 parcel",
                }
            )["parcelId"]
        )

    def make_claim(
        key: str,
        service: str,
        amount: str,
        *,
        scope: str = "incurred_inbound_owner_v1",
        service_to: str = "2021-01-15T06:00:00Z",
        liability: str = "Owner separately bears completed inbound leg; purchase is goods only",
    ) -> dict[str, Any]:
        return {
            "claimId": str(uuid4()),
            "claimKey": key,
            "supplierId": parties["counterpartyId"],
            "supplierRevision": parties["counterpartyRevision"],
            "supplierRole": "service_vendor",
            "serviceKey": service,
            "serviceFrom": "2021-01-14T00:00:00Z",
            "serviceTo": service_to,
            "scope": scope,
            "state": "estimate",
            "amount": amount,
            "documentKey": "SYNTHETIC-F6-DOC-" + key,
            "documentRevision": "1",
            "lineKey": "1",
            "liabilityEvidence": liability,
            "evidence": "Synthetic F6 freight claim",
        }

    def scope_record(
        cmd: dict[str, Any],
        *,
        at: str | None = None,
        client: PreviewClient = trader,
        owner: str = trader_owner,
        expected: int = 200,
    ) -> dict[str, Any]:
        return client.call(
            "crude/parcels/cost-scope/record",
            {
                "context": business,
                "ownerId": owner,
                "operationId": str(uuid4()),
                "effectiveAt": at or tick(),
                "command": cmd,
            },
            expected=expected,
        )

    coverage_id = str(
        scope_record(
            {
                "kind": "propose_book",
                "bookId": str(uuid4()),
                "legalEntityId": parties["legalEntityId"],
                "legalEntityRevision": parties["legalEntityRevision"],
                "tradingBookId": book_a,
                "currencyCatalogId": currency["catalogId"],
                "currencyRevisionId": currency["revisionId"],
                "currencyCode": currency["code"],
                "quantityCatalogId": point["deliveryReferenceCatalogId"],
                "quantityRevisionId": point["deliveryReferenceRevisionId"],
                "quantityCode": point["quantityCode"],
                "profile": "crude_parcel_cost_v1",
                "evidence": "Synthetic F6 Book-A coverage",
            }
        )["coverageId"]
    )
    scope_record(
        {
            "kind": "accept_book",
            "coverageId": coverage_id,
            "evidence": "Synthetic F6 independent approval",
        },
        client=risk,
        owner=risk_owner,
    )

    def setup_enrolled_parcel(
        key: str,
        quantity: str,
        sale_specs: list[tuple[str, str] | tuple[str, str, str]],
        *,
        remaining_owned: str | None = None,
        cov_id: str = coverage_id,
        check_cp24_pre_enroll: bool = False,
    ) -> dict[str, Any]:
        p_trade = book_trade("receive", quantity, "70")
        s_trades = [
            book_trade("deliver", spec[2] if len(spec) == 3 else spec[0], spec[1])
            for spec in sale_specs
        ]
        pid = create_parcel(key, quantity)
        head = parcel_head(pid)
        lines: list[dict[str, Any]] = [
            {
                "role": "supply",
                "custodySide": "origin",
                "tradeId": p_trade,
                "tradeRevision": 1,
                "quantity": quantity,
            }
        ]
        for s_id, spec in zip(s_trades, sale_specs, strict=True):
            qty = spec[0]
            lines.append(
                {
                    "role": "sale",
                    "custodySide": "destination",
                    "tradeId": s_id,
                    "tradeRevision": 1,
                    "quantity": qty,
                }
            )
        if remaining_owned and remaining_owned != "0":
            lines.append(
                {
                    "role": "owned_inventory",
                    "custodySide": "destination",
                    "tradeId": None,
                    "tradeRevision": None,
                    "quantity": remaining_owned,
                }
            )
        parcel_write(
            {
                "kind": "allocate",
                "parcelId": pid,
                "expectedStateVersion": head["stateVersion"],
                "expectedAllocationPlanId": None,
                "lines": lines,
                "evidence": "Synthetic F6 allocation",
            }
        )
        head = parcel_head(pid)
        plan_id = str(head["planId"])
        supply = next(line for line in head["lines"] if line["role"] == "supply")
        receipt_id = str(
            native_op(
                trader,
                native_ctx,
                p_trade,
                "receipt",
                {
                    "quantity": quantity,
                    "titleTransferred": True,
                    "disposition": "owned_inventory",
                    "saleTradeId": None,
                    "saleRevision": None,
                    "parcelAllocations": [
                        {"planId": plan_id, "ordinal": supply["ordinal"]}
                    ],
                },
            )["eventId"]
        )
        res_ids: list[str] = []
        for s_id, spec in zip(s_trades, sale_specs, strict=True):
            qty = spec[0]
            s_line = next(line for line in head["lines"] if line["tradeId"] == s_id)
            res_ids.append(
                str(
                    native_op(
                        trader,
                        native_ctx,
                        p_trade,
                        "allocation",
                        {
                            "receiptId": receipt_id,
                            "quantity": qty,
                            "saleTradeId": s_id,
                            "saleRevision": 1,
                            "parcelAllocations": [
                                {"planId": plan_id, "ordinal": s_line["ordinal"]}
                            ],
                        },
                    )["eventId"]
                )
            )
        pre_head = parcel_head(pid)
        stale_state_version = pre_head["stateVersion"]
        pre_enroll_growth_cmd: dict[str, Any] | None = None
        if check_cp24_pre_enroll:
            pre_detail = read_parcel(pid)
            assert pre_detail["costStructure"]["enrolled"] is False
            assert pre_detail["costStructure"]["constraintRevision"] is None
            # Preview enroll at stale_state_version, then mutate parcel stage so stateVersion advances
            # and the stale enroll proposal refuses with 409 crude_cost_stale.
            stale_enroll_cmd = {
                "kind": "enroll",
                "coverageId": cov_id,
                "parcelId": pid,
                "receiptId": receipt_id,
                "planId": plan_id,
                "supplyOrdinal": supply["ordinal"],
                "expectedStateVersion": stale_state_version,
                "evidence": "Synthetic stale enroll before stage",
            }
            trader.call(
                "crude/parcels/cost-scope/preview",
                {
                    "context": business,
                    "ownerId": trader_owner,
                    "operationId": str(uuid4()),
                    "effectiveAt": tick(),
                    "command": stale_enroll_cmd,
                },
            )
            parcel_write(
                {
                    "kind": "stage",
                    "parcelId": pid,
                    "expectedStateVersion": stale_state_version,
                    "expectedStageRevision": pre_head["stageRevision"],
                    "stage": "nominated",
                    "liftingFrom": f"{day}T00:00:00Z",
                    "liftingTo": f"{day}T23:00:00Z",
                    "quantity": quantity,
                    "carrierReference": key,
                    "discrepancyTolerancePercent": None,
                    "evidence": "Advance parcel stage before enrollment",
                }
            )
            stale_enroll_err = scope_record(stale_enroll_cmd, expected=409)
            assert stale_enroll_err["code"] == "crude_cost_stale", stale_enroll_err
            pre_head = parcel_head(pid)
            assert pre_head["stateVersion"] > stale_state_version
            # Preview a quantity-growing stage BEFORE enrollment (200 OK), which enrollment must invalidate.
            pre_enroll_growth_cmd = {
                "kind": "stage",
                "parcelId": pid,
                "expectedStateVersion": pre_head["stateVersion"],
                "expectedStageRevision": pre_head["stageRevision"],
                "stage": "nominated",
                "liftingFrom": f"{day}T00:00:00Z",
                "liftingTo": f"{day}T23:00:00Z",
                "quantity": str(int(quantity) + 1000),
                "carrierReference": key,
                "discrepancyTolerancePercent": None,
                "evidence": "Pre-enrollment growth preview",
            }
            trader.call(
                "crude/parcels/preview",
                {
                    "context": business,
                    "ownerId": trader_owner,
                    "operationId": str(uuid4()),
                    "effectiveAt": tick(),
                    "command": pre_enroll_growth_cmd,
                },
            )
        scope_record(
            {
                "kind": "enroll",
                "coverageId": cov_id,
                "parcelId": pid,
                "receiptId": receipt_id,
                "planId": plan_id,
                "supplyOrdinal": supply["ordinal"],
                "expectedStateVersion": pre_head["stateVersion"],
                "evidence": "Synthetic F6 enrollment",
            }
        )
        return {
            "parcelId": pid,
            "purchaseId": p_trade,
            "saleIds": s_trades,
            "receiptId": receipt_id,
            "planId": plan_id,
            "supplyOrdinal": supply["ordinal"],
            "reservations": res_ids,
            "staleStateVersion": stale_state_version,
            "preEnrollGrowthCmd": pre_enroll_growth_cmd,
        }

    # --- 0. Seed canonical 100,000-bbl enrolled parcel (7,100,000 total, 1,775,000 stock, retained S1) ---
    main_p = setup_enrolled_parcel(
        "SYNTHETIC-F6-MAIN",
        "100000",
        [("40000", "80"), ("35000", "82")],
        remaining_owned="25000",
    )
    for res_id, qty in zip(main_p["reservations"], ("40000", "35000"), strict=True):
        native_op(
            trader,
            native_ctx,
            main_p["purchaseId"],
            "dispatch",
            {
                "receiptId": main_p["receiptId"],
                "allocationId": res_id,
                "quantity": qty,
                "titleTransferred": True,
            },
        )
    main_ass0 = trader.call(
        "crude/parcels/cost-scope/assessment",
        {"context": business, "parcelId": main_p["parcelId"]},
    )
    scope_record(
        {
            "kind": "adopt_acquisition",
            "parcelId": main_p["parcelId"],
            "planId": main_ass0["input"]["planId"],
            "expectedHeadId": main_ass0["headId"],
            "sourceVersion": main_ass0["sourceVersion"],
            "previousEvidenceId": None,
            "sourceKind": "receipt",
            "invoiceId": None,
            "goodsCoverage": "goods_only_v1",
            "evidence": "Adopt canonical 7,000,000 acquisition receipt",
        }
    )
    main_ass1 = trader.call(
        "crude/parcels/cost-scope/assessment",
        {"context": business, "parcelId": main_p["parcelId"]},
    )
    main_det = scope_record(
        {
            "kind": "adopt_freight",
            "parcelId": main_p["parcelId"],
            "planId": main_ass1["input"]["planId"],
            "expectedHeadId": main_ass1["headId"],
            "sourceVersion": main_ass1["sourceVersion"],
            "coverage": "selected_claims",
            "currencyCatalogId": currency["catalogId"],
            "currencyRevisionId": currency["revisionId"],
            "currencyCode": currency["code"],
            "claims": [make_claim("MAIN-FRT-1", "MAIN-SVC-1", "100000")],
            "evidence": "Adopt canonical 100,000 freight claim",
        }
    )
    assert main_det["assessment"]["total"] == "7100000"
    assert main_det["assessment"]["remainingCost"] == "1775000"
    main_s1_id = str(
        scope_record(
            {
                "kind": "retain_statement",
                "parcelId": main_p["parcelId"],
                "determinationId": main_det["determinationId"],
                "evidence": "Retain canonical S1 statement",
            }
        )["statementId"]
    )
    report: dict[str, Any] = {
        "parcel": main_p["parcelId"],
        "purchase": main_p["purchaseId"],
        "receipt": main_p["receiptId"],
        "planId": main_p["planId"],
        "coverageId": coverage_id,
        "determinationId": main_det["determinationId"],
        "statementId": main_s1_id,
    }

    # --- 1. CP10: Fulfilled D533 receipt remains non-correctable after financial adoption ---
    main_receipt_key = query(
        f"SELECT business_key FROM trading.crude_operational_events WHERE(catalog_id,id)=('{catalog}','{report['receipt']}');"
    )
    corr_refusal = native_op(
        trader,
        native_ctx,
        str(report["purchase"]),
        "receipt",
        {
            "quantity": "99000",
            "titleTransferred": True,
            "disposition": "owned_inventory",
            "saleTradeId": None,
            "saleRevision": None,
        },
        business_key=main_receipt_key,
        expected=422,
    )
    assert corr_refusal["code"] == "crude_correction_requires_reversal", corr_refusal

    # --- 2. CP10: Duplicate parcel/receipt enrollment & second adopt_freight refuse ---
    main_head = parcel_head(str(report["parcel"]))
    dup_enroll = scope_record(
        {
            "kind": "enroll",
            "coverageId": coverage_id,
            "parcelId": str(report["parcel"]),
            "receiptId": str(report["receipt"]),
            "planId": str(report["planId"]),
            "supplyOrdinal": 1,
            "expectedStateVersion": main_head["stateVersion"],
            "evidence": "Duplicate enrollment attempt",
        },
        expected=422,
    )
    assert dup_enroll["code"] == "crude_cost_scope", dup_enroll

    main_ass = trader.call(
        "crude/parcels/cost-scope/assessment",
        {"context": business, "parcelId": str(report["parcel"])},
    )
    second_freight = scope_record(
        {
            "kind": "adopt_freight",
            "parcelId": str(report["parcel"]),
            "planId": main_ass["input"]["planId"],
            "expectedHeadId": main_ass["headId"],
            "sourceVersion": main_ass["sourceVersion"],
            "coverage": "selected_claims",
            "currencyCatalogId": currency["catalogId"],
            "currencyRevisionId": currency["revisionId"],
            "currencyCode": currency["code"],
            "claims": [make_claim("EXTRA-CLAIM", "EXTRA-SVC", "1000")],
            "evidence": "Attempt to add claim after freight coverage set",
        },
        expected=422,
    )
    assert second_freight["code"] == "crude_cost_coverage", second_freight

    # --- 3. CP11: Live HTTP unavailable exact replay before S1 retention refuses ---
    enroll_known = query(
        "SELECT to_char(k.known_from AT TIME ZONE 'UTC','YYYY-MM-DD\"T\"HH24:MI:SS.US\"Z\"') "
        "FROM trading.crude_parcel_cost_enrollments e "
        "JOIN trading.knowledge_receipts k ON(k.catalog_id,k.publication_order)=(e.catalog_id,e.publication_order) "
        f"WHERE e.parcel_id='{report['parcel']}';"
    )
    pre_s1_ctx = trader.call(
        "market/context",
        {
            "effectiveOn": day,
            "knownAt": enroll_known,
            "mode": "at",
            "selection": "latest_correction",
        },
    )["context"]
    try:
        unavailable = trader.call(
            "crude/parcels/cost-scope/statement",
            {
                "context": {
                    "effectiveOn": day,
                    "knowledgeMode": "retained",
                    "retained": pre_s1_ctx,
                    "convention": "facility_business_date_end_utc_v1",
                },
                "parcelId": str(report["parcel"]),
                "statementId": str(report["statementId"]),
            },
            expected=403,
        )
        assert unavailable["code"] == "crude_cost_source", unavailable
    finally:
        trader.call("market/current", {})

    # --- 4. CP09 & CP17: Handling fee refuses enroll; bad scope, blank liability, unperformed freight refuse ---
    fee_purchase = book_trade("receive", "10000", "70", handling_fee="500")
    fee_pid = create_parcel("SYNTHETIC-F6-FEE", "10000")
    parcel_write(
        {
            "kind": "allocate",
            "parcelId": fee_pid,
            "expectedStateVersion": parcel_head(fee_pid)["stateVersion"],
            "expectedAllocationPlanId": None,
            "lines": [
                {
                    "role": "supply",
                    "custodySide": "origin",
                    "tradeId": fee_purchase,
                    "tradeRevision": 1,
                    "quantity": "10000",
                },
                {
                    "role": "owned_inventory",
                    "custodySide": "destination",
                    "tradeId": None,
                    "tradeRevision": None,
                    "quantity": "10000",
                },
            ],
            "evidence": "Handling fee purchase allocation",
        }
    )
    fee_head = parcel_head(fee_pid)
    fee_plan_id = str(fee_head["planId"])
    fee_supply = next(line for line in fee_head["lines"] if line["role"] == "supply")
    fee_receipt = str(
        native_op(
            trader,
            native_ctx,
            fee_purchase,
            "receipt",
            {
                "quantity": "10000",
                "titleTransferred": True,
                "disposition": "owned_inventory",
                "saleTradeId": None,
                "saleRevision": None,
                "parcelAllocations": [
                    {"planId": fee_plan_id, "ordinal": fee_supply["ordinal"]}
                ],
            },
        )["eventId"]
    )
    fee_ws = trader.call(
        "crude/parcels/cost-scope/workspace",
        {"context": business, "parcelId": fee_pid},
    )
    assert fee_ws["parcel"]["enrollmentCandidate"]["eligible"] is False
    fee_enroll = scope_record(
        {
            "kind": "enroll",
            "coverageId": coverage_id,
            "parcelId": fee_pid,
            "receiptId": fee_receipt,
            "planId": fee_plan_id,
            "supplyOrdinal": fee_supply["ordinal"],
            "expectedStateVersion": parcel_head(fee_pid)["stateVersion"],
            "evidence": "Handling fee enrollment refusal",
        },
        expected=422,
    )
    assert fee_enroll["code"] == "crude_cost_scope", fee_enroll
    other_parcel_invoice = str(
        native_op(
            trader,
            native_ctx,
            fee_purchase,
            "invoice",
            {
                "receiptId": fee_receipt,
                "component": "consideration",
                "decimalPlaces": 2,
                "roundingPolicy": "crude_cumulative_receipt_cash_v1",
            },
        )["eventId"]
    )
    # 4b. CP09: Partial receipt (5,000 bbl received against a 10,000-bbl purchase) refuses enrollment.
    partial_purchase = book_trade("receive", "10000", "70")
    partial_pid = create_parcel("SYNTHETIC-F6-PARTIAL", "5000")
    parcel_write(
        {
            "kind": "allocate",
            "parcelId": partial_pid,
            "expectedStateVersion": parcel_head(partial_pid)["stateVersion"],
            "expectedAllocationPlanId": None,
            "lines": [
                {
                    "role": "supply",
                    "custodySide": "origin",
                    "tradeId": partial_purchase,
                    "tradeRevision": 1,
                    "quantity": "5000",
                },
                {
                    "role": "owned_inventory",
                    "custodySide": "destination",
                    "tradeId": None,
                    "tradeRevision": None,
                    "quantity": "5000",
                },
            ],
            "evidence": "Partial-receipt purchase allocation",
        }
    )
    partial_head = parcel_head(partial_pid)
    partial_plan_id = str(partial_head["planId"])
    partial_supply = next(
        line for line in partial_head["lines"] if line["role"] == "supply"
    )
    partial_receipt = str(
        native_op(
            trader,
            native_ctx,
            partial_purchase,
            "receipt",
            {
                "quantity": "5000",
                "titleTransferred": True,
                "disposition": "owned_inventory",
                "saleTradeId": None,
                "saleRevision": None,
                "parcelAllocations": [
                    {"planId": partial_plan_id, "ordinal": partial_supply["ordinal"]}
                ],
            },
        )["eventId"]
    )
    partial_ws = trader.call(
        "crude/parcels/cost-scope/workspace",
        {"context": business, "parcelId": partial_pid},
    )
    assert partial_ws["parcel"]["enrollmentCandidate"]["eligible"] is False, partial_ws[
        "parcel"
    ]["enrollmentCandidate"]
    partial_enroll = scope_record(
        {
            "kind": "enroll",
            "coverageId": coverage_id,
            "parcelId": partial_pid,
            "receiptId": partial_receipt,
            "planId": partial_plan_id,
            "supplyOrdinal": partial_supply["ordinal"],
            "expectedStateVersion": parcel_head(partial_pid)["stateVersion"],
            "evidence": "Partial receipt enrollment refusal",
        },
        expected=422,
    )
    assert partial_enroll["code"] == "crude_cost_scope", partial_enroll

    # --- 5. CP19: onward_delivery, split parcel, and multi-receipt parcel refuse enrollment ---
    # 5a. onward_delivery receipt creates no owned stock and refuses enrollment.
    onward_buy = book_trade("receive", "10000", "70")
    onward_sell = book_trade("deliver", "10000", "80")
    onward_pid = create_parcel("SYNTHETIC-F6-ONWARD", "10000")
    parcel_write(
        {
            "kind": "allocate",
            "parcelId": onward_pid,
            "expectedStateVersion": parcel_head(onward_pid)["stateVersion"],
            "expectedAllocationPlanId": None,
            "lines": [
                {
                    "role": "supply",
                    "custodySide": "origin",
                    "tradeId": onward_buy,
                    "tradeRevision": 1,
                    "quantity": "10000",
                },
                {
                    "role": "sale",
                    "custodySide": "destination",
                    "tradeId": onward_sell,
                    "tradeRevision": 1,
                    "quantity": "10000",
                },
            ],
            "evidence": "Onward delivery allocation",
        }
    )
    onward_head = parcel_head(onward_pid)
    onward_plan_id = str(onward_head["planId"])
    onward_supply = next(
        line for line in onward_head["lines"] if line["role"] == "supply"
    )
    onward_sale_line = next(
        line for line in onward_head["lines"] if line["role"] == "sale"
    )
    onward_receipt = str(
        native_op(
            trader,
            native_ctx,
            onward_buy,
            "receipt",
            {
                "quantity": "10000",
                "titleTransferred": True,
                "disposition": "onward_delivery",
                "saleTradeId": onward_sell,
                "saleRevision": 1,
                "parcelAllocations": [
                    {"planId": onward_plan_id, "ordinal": onward_supply["ordinal"]},
                    {
                        "planId": onward_plan_id,
                        "ordinal": onward_sale_line["ordinal"],
                    },
                ],
            },
        )["eventId"]
    )
    onward_ops = trader.call(
        "crude/operations/read", {"context": native_ctx, "tradeId": onward_buy}
    )
    assert (
        onward_ops["balances"]["ownedInventoryQuantity"] == "0"
        and onward_ops["balances"]["reservedQuantity"] == "10000"
    ), onward_ops["balances"]
    onward_enroll = scope_record(
        {
            "kind": "enroll",
            "coverageId": coverage_id,
            "parcelId": onward_pid,
            "receiptId": onward_receipt,
            "planId": onward_plan_id,
            "supplyOrdinal": onward_supply["ordinal"],
            "expectedStateVersion": parcel_head(onward_pid)["stateVersion"],
            "evidence": "Onward delivery enrollment refusal",
        },
        expected=422,
    )
    assert onward_enroll["code"] == "crude_cost_scope", onward_enroll

    # 5b. Split parcel (parent & child) refuses enrollment.
    split_parent = create_parcel("SYNTHETIC-F6-SPLIT", "10000")
    split_res = parcel_write(
        {
            "kind": "split",
            "parcelId": split_parent,
            "expectedStateVersion": parcel_head(split_parent)["stateVersion"],
            "childParcelKey": "SYNTHETIC-F6-SPLIT-CHILD",
            "childTransportMode": "marine_vessel",
            "childOriginFacilityCode": point["facilityCode"],
            "childOriginCustodyPointCode": point["custodyPointCode"],
            "childDestinationFacilityCode": point["facilityCode"],
            "childDestinationCustodyPointCode": point["custodyPointCode"],
            "childLiftingFrom": f"{day}T00:00:00Z",
            "childLiftingTo": f"{day}T23:00:00Z",
            "quantity": "4000",
            "carrierReference": "SYNTHETIC-F6-SPLIT-CHILD",
            "discrepancyTolerancePercent": None,
            "evidence": "Synthetic F6 split before enrollment",
        }
    )
    split_child = str(split_res["outcome"]["childParcelId"])
    for label_sp, pid_sp, qty_sp in (
        ("parent", split_parent, "6000"),
        ("child", split_child, "4000"),
    ):
        sp_buy = book_trade("receive", qty_sp, "70")
        parcel_write(
            {
                "kind": "allocate",
                "parcelId": pid_sp,
                "expectedStateVersion": parcel_head(pid_sp)["stateVersion"],
                "expectedAllocationPlanId": None,
                "lines": [
                    {
                        "role": "supply",
                        "custodySide": "origin",
                        "tradeId": sp_buy,
                        "tradeRevision": 1,
                        "quantity": qty_sp,
                    },
                    {
                        "role": "owned_inventory",
                        "custodySide": "destination",
                        "tradeId": None,
                        "tradeRevision": None,
                        "quantity": qty_sp,
                    },
                ],
                "evidence": f"Split {label_sp} allocation",
            }
        )
        sp_head = parcel_head(pid_sp)
        sp_plan_id = str(sp_head["planId"])
        sp_sup = next(line for line in sp_head["lines"] if line["role"] == "supply")
        sp_rcpt = str(
            native_op(
                trader,
                native_ctx,
                sp_buy,
                "receipt",
                {
                    "quantity": qty_sp,
                    "titleTransferred": True,
                    "disposition": "owned_inventory",
                    "saleTradeId": None,
                    "saleRevision": None,
                    "parcelAllocations": [
                        {"planId": sp_plan_id, "ordinal": sp_sup["ordinal"]}
                    ],
                },
            )["eventId"]
        )
        sp_err = scope_record(
            {
                "kind": "enroll",
                "coverageId": coverage_id,
                "parcelId": pid_sp,
                "receiptId": sp_rcpt,
                "planId": sp_plan_id,
                "supplyOrdinal": sp_sup["ordinal"],
                "expectedStateVersion": parcel_head(pid_sp)["stateVersion"],
                "evidence": f"Split {label_sp} enrollment refusal",
            },
            expected=422,
        )
        assert sp_err["code"] == "crude_cost_structure", (label_sp, sp_err)

    # 5c. Multi-supply-receipt parcel refuses enrollment.
    multi_buy_1 = book_trade("receive", "5000", "70")
    multi_buy_2 = book_trade("receive", "5000", "70")
    multi_pid = create_parcel("SYNTHETIC-F6-MULTI-SUPPLY", "10000")
    parcel_write(
        {
            "kind": "allocate",
            "parcelId": multi_pid,
            "expectedStateVersion": parcel_head(multi_pid)["stateVersion"],
            "expectedAllocationPlanId": None,
            "lines": [
                {
                    "role": "supply",
                    "custodySide": "origin",
                    "tradeId": multi_buy_1,
                    "tradeRevision": 1,
                    "quantity": "5000",
                },
                {
                    "role": "supply",
                    "custodySide": "origin",
                    "tradeId": multi_buy_2,
                    "tradeRevision": 1,
                    "quantity": "5000",
                },
                {
                    "role": "owned_inventory",
                    "custodySide": "destination",
                    "tradeId": None,
                    "tradeRevision": None,
                    "quantity": "10000",
                },
            ],
            "evidence": "Two supply receipts allocation",
        }
    )
    multi_head = parcel_head(multi_pid)
    multi_plan_id = str(multi_head["planId"])
    s_line_1 = next(
        line
        for line in multi_head["lines"]
        if line["role"] == "supply" and line["tradeId"] == multi_buy_1
    )
    s_line_2 = next(
        line
        for line in multi_head["lines"]
        if line["role"] == "supply" and line["tradeId"] == multi_buy_2
    )
    multi_r1 = str(
        native_op(
            trader,
            native_ctx,
            multi_buy_1,
            "receipt",
            {
                "quantity": "5000",
                "titleTransferred": True,
                "disposition": "owned_inventory",
                "saleTradeId": None,
                "saleRevision": None,
                "parcelAllocations": [
                    {"planId": multi_plan_id, "ordinal": s_line_1["ordinal"]}
                ],
            },
        )["eventId"]
    )
    native_op(
        trader,
        native_ctx,
        multi_buy_2,
        "receipt",
        {
            "quantity": "5000",
            "titleTransferred": True,
            "disposition": "owned_inventory",
            "saleTradeId": None,
            "saleRevision": None,
            "parcelAllocations": [
                {"planId": multi_plan_id, "ordinal": s_line_2["ordinal"]}
            ],
        },
    )
    multi_err = scope_record(
        {
            "kind": "enroll",
            "coverageId": coverage_id,
            "parcelId": multi_pid,
            "receiptId": multi_r1,
            "planId": multi_plan_id,
            "supplyOrdinal": s_line_1["ordinal"],
            "expectedStateVersion": parcel_head(multi_pid)["stateVersion"],
            "evidence": "Multi-supply enrollment refusal",
        },
        expected=422,
    )
    assert multi_err["code"] == "crude_cost_structure", multi_err

    # --- 6. CP22: Unenrolled Book-A purchase + Book-B sale succeeds natively, then refuses enrollment ---
    xb_buy = book_trade("receive", "10000", "70", book_id=book_a)
    xb_sell = book_trade("deliver", "4000", "80", book_id=book_b)
    xb_pid = create_parcel("SYNTHETIC-F6-XBOOK", "10000")
    parcel_write(
        {
            "kind": "allocate",
            "parcelId": xb_pid,
            "expectedStateVersion": parcel_head(xb_pid)["stateVersion"],
            "expectedAllocationPlanId": None,
            "lines": [
                {
                    "role": "supply",
                    "custodySide": "origin",
                    "tradeId": xb_buy,
                    "tradeRevision": 1,
                    "quantity": "10000",
                },
                {
                    "role": "sale",
                    "custodySide": "destination",
                    "tradeId": xb_sell,
                    "tradeRevision": 1,
                    "quantity": "4000",
                },
                {
                    "role": "owned_inventory",
                    "custodySide": "destination",
                    "tradeId": None,
                    "tradeRevision": None,
                    "quantity": "6000",
                },
            ],
            "evidence": "Unenrolled cross-book allocation",
        }
    )
    xb_head = parcel_head(xb_pid)
    xb_plan_id = str(xb_head["planId"])
    xb_sup = next(line for line in xb_head["lines"] if line["role"] == "supply")
    xb_sale_line = next(line for line in xb_head["lines"] if line["role"] == "sale")
    xb_rcpt = str(
        native_op(
            trader,
            native_ctx,
            xb_buy,
            "receipt",
            {
                "quantity": "10000",
                "titleTransferred": True,
                "disposition": "owned_inventory",
                "saleTradeId": None,
                "saleRevision": None,
                "parcelAllocations": [
                    {"planId": xb_plan_id, "ordinal": xb_sup["ordinal"]}
                ],
            },
        )["eventId"]
    )
    # Cross-book native reservation succeeds on unenrolled parcel!
    native_op(
        trader,
        native_ctx,
        xb_buy,
        "allocation",
        {
            "receiptId": xb_rcpt,
            "quantity": "4000",
            "saleTradeId": xb_sell,
            "saleRevision": 1,
            "parcelAllocations": [
                {"planId": xb_plan_id, "ordinal": xb_sale_line["ordinal"]}
            ],
        },
    )
    xb_enroll = scope_record(
        {
            "kind": "enroll",
            "coverageId": coverage_id,
            "parcelId": xb_pid,
            "receiptId": xb_rcpt,
            "planId": xb_plan_id,
            "supplyOrdinal": xb_sup["ordinal"],
            "expectedStateVersion": parcel_head(xb_pid)["stateVersion"],
            "evidence": "Cross-book enrollment refusal",
        },
        expected=422,
    )
    assert xb_enroll["code"] == "crude_cost_structure", xb_enroll

    # --- 7. CP11 + CP19 + CP21 + CP22 + CP23 + CP24 on a dedicated enrolled parcel ---
    live = setup_enrolled_parcel(
        "SYNTHETIC-F6-STRUCT",
        "10000",
        [("4000", "80", "5000")],
        remaining_owned="6000",
        check_cp24_pre_enroll=True,
    )
    live_pid = live["parcelId"]
    live_det = read_parcel(live_pid)
    constraint_rev = live_det["costStructure"]["constraintRevision"]
    assert live_det["costStructure"]["enrolled"] is True
    assert constraint_rev is not None

    # CP24: Enrollment advances costStructure.constraintRevision and 0492 structural triggers refuse
    # incompatible pre-enrollment proposals (422 crude_cost_structure), while 0485 stateVersion
    # intentionally excludes enrollments so pre-existing determinations preserve sourceVersion across
    # upgrade and outdated structural stateVersion refuses with 409 crude_parcel_stale.
    post_enroll_growth = parcel_write(live["preEnrollGrowthCmd"], expected=422)
    assert post_enroll_growth["code"] == "crude_cost_structure", post_enroll_growth
    stale_stage = parcel_write(
        {
            "kind": "stage",
            "parcelId": live_pid,
            "expectedStateVersion": live["staleStateVersion"],
            "expectedStageRevision": live_det["stages"][-1]["revision"],
            "stage": "nominated",
            "liftingFrom": f"{day}T00:00:00Z",
            "liftingTo": f"{day}T23:00:00Z",
            "quantity": "10000",
            "carrierReference": "SYNTHETIC-F6-STRUCT",
            "discrepancyTolerancePercent": None,
            "evidence": "Stale structural stateVersion proposal",
        },
        expected=409,
    )
    assert stale_stage["code"] == "crude_parcel_stale", stale_stage

    # CP19: Post-enrollment split refuses.
    post_split = parcel_write(
        {
            "kind": "split",
            "parcelId": live_pid,
            "expectedStateVersion": live_det["stateVersion"],
            "childParcelKey": "SYNTHETIC-F6-POST-SPLIT",
            "childTransportMode": "marine_vessel",
            "childOriginFacilityCode": point["facilityCode"],
            "childOriginCustodyPointCode": point["custodyPointCode"],
            "childDestinationFacilityCode": point["facilityCode"],
            "childDestinationCustodyPointCode": point["custodyPointCode"],
            "childLiftingFrom": f"{day}T00:00:00Z",
            "childLiftingTo": f"{day}T23:00:00Z",
            "quantity": "1000",
            "carrierReference": "SYNTHETIC-F6-POST-SPLIT",
            "discrepancyTolerancePercent": None,
            "evidence": "Post-enrollment split refusal",
        },
        expected=422,
    )
    assert post_split["code"] == "crude_parcel_conservation", post_split
    # Also verify the direct-SQL guard_crude_cost_split trigger refuses inserting a split row for live_pid.
    split_trigger_res = query(
        "DO $$DECLARE p trading.crude_parcels; st uuid; child_id uuid:=gen_random_uuid(); split_id uuid:=gen_random_uuid(); BEGIN "
        f"SELECT * INTO STRICT p FROM trading.crude_parcels WHERE(catalog_id,id)=('{catalog}','{live_pid}'); "
        f"SELECT id INTO STRICT st FROM trading.crude_parcel_stages WHERE(catalog_id,parcel_id)=('{catalog}','{live_pid}') ORDER BY revision DESC LIMIT 1; "
        "BEGIN "
        "INSERT INTO trading.crude_parcels("
        "catalog_id,id,parcel_key,parent_parcel_id,parent_split_id,transport_mode,"
        "legal_entity_id,legal_entity_revision,delivery_reference_catalog_id,delivery_reference_revision_id,"
        "commodity_code,grade_code,quantity_code,origin_facility_code,origin_custody_point_code,"
        "destination_facility_code,destination_custody_point_code,source_context_id,actor_id,publication_order,effective_at"
        ") VALUES("
        "p.catalog_id,child_id,'SYNTHETIC-F6-SQL-SPLIT',p.id,split_id,p.transport_mode,"
        "p.legal_entity_id,p.legal_entity_revision,p.delivery_reference_catalog_id,p.delivery_reference_revision_id,"
        "p.commodity_code,p.grade_code,p.quantity_code,p.origin_facility_code,p.origin_custody_point_code,"
        "p.destination_facility_code,p.destination_custody_point_code,p.source_context_id,p.actor_id,p.publication_order,p.effective_at); "
        "BEGIN "
        "INSERT INTO trading.crude_parcel_splits("
        "catalog_id,id,parent_parcel_id,parent_stage_id,child_parcel_id,quantity,evidence,source_context_id,actor_id,publication_order,effective_at"
        ") VALUES("
        "p.catalog_id,split_id,p.id,st,child_id,1000,'Direct SQL split trigger probe',p.source_context_id,p.actor_id,p.publication_order,p.effective_at); "
        "RAISE EXCEPTION 'split_trigger_missed'; "
        "EXCEPTION WHEN OTHERS THEN IF SQLERRM<>'crude_cost_structure' THEN RAISE; END IF; END; "
        "RAISE EXCEPTION USING ERRCODE='PZ343'; "
        "EXCEPTION WHEN SQLSTATE 'PZ343' THEN NULL; END; END$$; SELECT 'ok';"
    )
    assert split_trigger_res == "ok", split_trigger_res

    # CP19: Recording an overage measurement succeeds as evidence without changing cost Q,
    # while governing to that changed quantity refuses with crude_cost_structure.
    overage_meas = parcel_write(
        {
            "kind": "measure",
            "parcelId": live_pid,
            "expectedStateVersion": parcel_head(live_pid)["stateVersion"],
            "role": "load_shore",
            "ticketKey": "SYNTHETIC-F6-OVERAGE",
            "expectedPreviousMeasurementId": None,
            "observedAt": "2021-01-15T06:30:00Z",
            "method": "direct_certified_nsv_v1",
            "netStandardVolume": "10149",
            "grossStandardVolume": "10200",
            "bswPercent": "0.5",
            "obqRobVolume": None,
            "evidence": "Synthetic post-enrollment overage observation",
        }
    )
    overage_meas_id = str(overage_meas["outcome"]["measurementId"])
    assert overage_meas_id
    live_ass_over = trader.call(
        "crude/parcels/cost-scope/assessment",
        {"context": business, "parcelId": live_pid},
    )
    assert live_ass_over["input"]["receiptQuantity"] == "10000"
    gov_head = parcel_head(live_pid)
    gov_refuse = parcel_write(
        {
            "kind": "governing",
            "parcelId": live_pid,
            "expectedStateVersion": gov_head["stateVersion"],
            "expectedGoverningRevision": gov_head["governingRevision"],
            "supplyBasisKind": "measurement_ticket",
            "supplyMeasurementId": overage_meas_id,
            "dispositionBasisKind": "planned_schedule",
            "dispositionMeasurementId": None,
            "evidence": "Post-enrollment quantity governance change refusal",
        },
        expected=422,
    )
    assert gov_refuse["code"] == "crude_cost_structure", gov_refuse

    # CP22: Post-enrollment cross-book native reservation refuses.
    post_xb_sell = book_trade("deliver", "2000", "80", book_id=book_b)
    post_xb_res = native_op(
        trader,
        native_ctx,
        live["purchaseId"],
        "allocation",
        {
            "receiptId": live["receiptId"],
            "quantity": "2000",
            "saleTradeId": post_xb_sell,
            "saleRevision": 1,
        },
        expected=422,
    )
    assert post_xb_res["code"] == "crude_cost_reservation", post_xb_res

    # CP23: Second reservation for same enrolled (sale_trade_id, revision, custody_side) refuses BEFORE plan replacement.
    second_res_before = native_op(
        trader,
        native_ctx,
        live["purchaseId"],
        "allocation",
        {
            "receiptId": live["receiptId"],
            "quantity": "1000",
            "saleTradeId": live["saleIds"][0],
            "saleRevision": 1,
        },
        expected=422,
    )
    assert second_res_before["code"] == "crude_cost_reservation", second_res_before

    # CP09/CP17/CP21/CP25 negative checks on live_pid before valid adoption:
    # - Wrong freight scope
    ass_live = trader.call(
        "crude/parcels/cost-scope/assessment",
        {"context": business, "parcelId": live_pid},
    )
    for bad_label, bad_claim, exp_status, exp_code in (
        (
            "non_inbound_scope",
            make_claim("BAD-SCOPE", "BAD-SVC-1", "5000", scope="outbound_delivery_v1"),
            422,
            "crude_cost_input",
        ),
        (
            "blank_liability",
            make_claim("BAD-LIAB", "BAD-SVC-2", "5000", liability="   "),
            422,
            "crude_cost_input",
        ),
        (
            "unperformed_estimate",
            make_claim(
                "BAD-UNPERF",
                "BAD-SVC-3",
                "5000",
                service_to="2021-01-15T12:00:00Z",
            ),
            422,
            "crude_cost_coverage",
        ),
    ):
        bad_res = trader.call(
            "crude/parcels/cost-scope/preview",
            {
                "context": business,
                "ownerId": trader_owner,
                "operationId": str(uuid4()),
                "effectiveAt": "2021-01-15T07:55:00Z",
                "command": {
                    "kind": "adopt_freight",
                    "parcelId": live_pid,
                    "planId": ass_live["input"]["planId"],
                    "expectedHeadId": ass_live["headId"],
                    "sourceVersion": ass_live["sourceVersion"],
                    "coverage": "selected_claims",
                    "currencyCatalogId": currency["catalogId"],
                    "currencyRevisionId": currency["revisionId"],
                    "currencyCode": currency["code"],
                    "claims": [bad_claim],
                    "evidence": f"Synthetic refusal {bad_label}",
                },
            },
            expected=exp_status,
        )
        assert bad_res["code"] == exp_code, (bad_label, bad_res)
    wrong_ccy_res = trader.call(
        "crude/parcels/cost-scope/preview",
        {
            "context": business,
            "ownerId": trader_owner,
            "operationId": str(uuid4()),
            "effectiveAt": "2021-01-15T07:55:00Z",
            "command": {
                "kind": "adopt_freight",
                "parcelId": live_pid,
                "planId": ass_live["input"]["planId"],
                "expectedHeadId": ass_live["headId"],
                "sourceVersion": ass_live["sourceVersion"],
                "coverage": "selected_claims",
                "currencyCatalogId": currency["catalogId"],
                "currencyRevisionId": currency["revisionId"],
                "currencyCode": "eur",
                "claims": [make_claim("BAD-CCY", "BAD-SVC-CCY", "5000")],
                "evidence": "Synthetic refusal wrong freight currency",
            },
        },
        expected=422,
    )
    assert wrong_ccy_res["code"] == "crude_cost_amount", wrong_ccy_res

    # CP25 negative repair refusals: issue an active invoice on live_pid, then verify
    # (a) adopt_acquisition(sourceKind='receipt') while active invoice exists refuses crude_cost_acquisition,
    # (b) adopt_acquisition(sourceKind='invoice', invoiceId=other_parcel_invoice) refuses crude_cost_acquisition.
    live_inv = str(
        native_op(
            trader,
            native_ctx,
            live["purchaseId"],
            "invoice",
            {
                "receiptId": live["receiptId"],
                "component": "consideration",
                "decimalPlaces": 2,
                "roundingPolicy": "crude_cumulative_receipt_cash_v1",
            },
        )["eventId"]
    )
    ass_live = trader.call(
        "crude/parcels/cost-scope/assessment",
        {"context": business, "parcelId": live_pid},
    )
    for repair_label, src_kind, inv_arg in (
        ("receipt_with_active_invoice", "receipt", None),
        ("other_parcel_invoice", "invoice", other_parcel_invoice),
    ):
        rep_err = trader.call(
            "crude/parcels/cost-scope/preview",
            {
                "context": business,
                "ownerId": trader_owner,
                "operationId": str(uuid4()),
                "effectiveAt": tick(),
                "command": {
                    "kind": "adopt_acquisition",
                    "parcelId": live_pid,
                    "planId": ass_live["input"]["planId"],
                    "expectedHeadId": ass_live["headId"],
                    "sourceVersion": ass_live["sourceVersion"],
                    "previousEvidenceId": None,
                    "sourceKind": src_kind,
                    "invoiceId": inv_arg,
                    "goodsCoverage": "goods_only_v1",
                    "evidence": f"Synthetic refusal {repair_label}",
                },
            },
            expected=422,
        )
        assert rep_err["code"] == "crude_cost_acquisition", (repair_label, rep_err)

    # CP24: Capture native parcel read before F3/F4 cost adoption/revision and assert invariance!
    native_before_cost = read_parcel(live_pid, editor)
    assert native_before_cost["costStructure"]["constraintRevision"] == constraint_rev

    # Adopt acquisition invoice + freight + retain S1 on live_pid
    ass_live = trader.call(
        "crude/parcels/cost-scope/assessment",
        {"context": business, "parcelId": live_pid},
    )
    scope_record(
        {
            "kind": "adopt_acquisition",
            "parcelId": live_pid,
            "planId": ass_live["input"]["planId"],
            "expectedHeadId": ass_live["headId"],
            "sourceVersion": ass_live["sourceVersion"],
            "previousEvidenceId": None,
            "sourceKind": "invoice",
            "invoiceId": live_inv,
            "goodsCoverage": "goods_only_v1",
            "evidence": "Adopt valid invoice",
        }
    )
    ass_live = trader.call(
        "crude/parcels/cost-scope/assessment",
        {"context": business, "parcelId": live_pid},
    )
    live_claim = make_claim("F6-LIVE-CLM", "F6-LIVE-SVC", "10000")
    f_acc = scope_record(
        {
            "kind": "adopt_freight",
            "parcelId": live_pid,
            "planId": ass_live["input"]["planId"],
            "expectedHeadId": ass_live["headId"],
            "sourceVersion": ass_live["sourceVersion"],
            "coverage": "selected_claims",
            "currencyCatalogId": currency["catalogId"],
            "currencyRevisionId": currency["revisionId"],
            "currencyCode": currency["code"],
            "claims": [live_claim],
            "evidence": "Adopt freight on struct parcel",
        }
    )
    live_s1_id = str(
        scope_record(
            {
                "kind": "retain_statement",
                "parcelId": live_pid,
                "determinationId": f_acc["determinationId"],
                "evidence": "Retain S1 before replacement plan",
            }
        )["statementId"]
    )
    live_s1_before = trader.call(
        "crude/parcels/cost-scope/statement",
        {"context": business, "parcelId": live_pid, "statementId": live_s1_id},
    )
    # Revise freight too and verify CP24 constraintRevision & native read remain identical!
    ass_live = trader.call(
        "crude/parcels/cost-scope/assessment",
        {"context": business, "parcelId": live_pid},
    )
    scope_record(
        {
            "kind": "revise_freight",
            "parcelId": live_pid,
            "planId": ass_live["input"]["planId"],
            "expectedHeadId": ass_live["headId"],
            "sourceVersion": ass_live["sourceVersion"],
            "claimId": live_claim["claimId"],
            "previousRevisionId": live_claim["claimId"],
            "currencyCatalogId": currency["catalogId"],
            "currencyRevisionId": currency["revisionId"],
            "currencyCode": currency["code"],
            "state": "actual",
            "amount": "12000",
            "cause": "actualization",
            "reason": "CP24 invariance freight revision",
            "documentKey": "SYNTHETIC-F6-INV-12K",
            "documentRevision": "1",
            "lineKey": "1",
            "documentDate": "2021-01-15",
            "evidence": "CP24 freight actualization",
        }
    )
    native_after_cost = read_parcel(live_pid, editor)
    assert native_after_cost["costStructure"] == native_before_cost["costStructure"]
    assert native_after_cost["stateVersion"] == native_before_cost["stateVersion"]
    assert _normalize_native_response(
        native_after_cost, {}
    ) == _normalize_native_response(native_before_cost, {})

    # CP11 + CP23: Compatible replacement allocation plan adding a new Book-A sale does NOT leak into S1,
    # AND second reservation for original sale STILL refuses after replacement plan!
    new_sale = book_trade("deliver", "2000", "82", book_id=book_a)
    cur_head = parcel_head(live_pid)
    parcel_write(
        {
            "kind": "allocate",
            "parcelId": live_pid,
            "expectedStateVersion": cur_head["stateVersion"],
            "expectedAllocationPlanId": cur_head["planId"],
            "lines": [
                {
                    "role": "supply",
                    "custodySide": "origin",
                    "tradeId": live["purchaseId"],
                    "tradeRevision": 1,
                    "quantity": "10000",
                    "nativeEventId": live["receiptId"],
                },
                {
                    "role": "sale",
                    "custodySide": "destination",
                    "tradeId": live["saleIds"][0],
                    "tradeRevision": 1,
                    "quantity": "4000",
                    "nativeEventId": live["reservations"][0],
                },
                {
                    "role": "sale",
                    "custodySide": "destination",
                    "tradeId": new_sale,
                    "tradeRevision": 1,
                    "quantity": "2000",
                },
                {
                    "role": "owned_inventory",
                    "custodySide": "destination",
                    "tradeId": None,
                    "tradeRevision": None,
                    "quantity": "4000",
                },
            ],
            "evidence": "Compatible post-S1 replacement plan with new sale",
        }
    )
    live_s1_after = trader.call(
        "crude/parcels/cost-scope/statement",
        {"context": business, "parcelId": live_pid, "statementId": live_s1_id},
    )
    assert live_s1_after == live_s1_before, "Post-S1 plan/sale leaked into S1 replay"
    assert new_sale not in json.dumps(live_s1_after)

    # CP23 after compatible replacement plan: second reservation for original sale STILL refuses!
    second_res_after = native_op(
        trader,
        native_ctx,
        live["purchaseId"],
        "allocation",
        {
            "receiptId": live["receiptId"],
            "quantity": "500",
            "saleTradeId": live["saleIds"][0],
            "saleRevision": 1,
        },
        expected=422,
    )
    assert second_res_after["code"] == "crude_cost_reservation", second_res_after

    # CP26: Native invoice void and partial dispatch both commit bounded pending participation at the 20,000-determination cap.
    _check_cp26_invoice_void_under_finance_cap(
        query,
        manifest,
        live_pid,
        live["purchaseId"],
        live_inv,
    )
    _check_cp26_dispatch_under_finance_cap(
        query,
        manifest,
        live_pid,
        live["purchaseId"],
        live["receiptId"],
        live["reservations"][0],
    )

    # --- 8. CP10 & CP22: Acquisition-invoice voiding non-disclosure equivalence ---
    # Create a dedicated accepted coverage on Book B (and withdraw it on parcel A only) or two dedicated coverages on Book A/B
    # so we can hold native inputs & structural enrollment identical while varying hidden adoption + withdrawal!
    cov_nd_a = str(
        scope_record(
            {
                "kind": "propose_book",
                "bookId": str(uuid4()),
                "legalEntityId": parties["legalEntityId"],
                "legalEntityRevision": parties["legalEntityRevision"],
                "tradingBookId": book_a,
                "currencyCatalogId": currency["catalogId"],
                "currencyRevisionId": currency["revisionId"],
                "currencyCode": currency["code"],
                "quantityCatalogId": point["deliveryReferenceCatalogId"],
                "quantityRevisionId": point["deliveryReferenceRevisionId"],
                "quantityCode": point["quantityCode"],
                "profile": "crude_parcel_cost_v1",
                "evidence": "Non-disclosure probe coverage A",
            }
        )["coverageId"]
    )
    scope_record(
        {
            "kind": "accept_book",
            "coverageId": cov_nd_a,
            "evidence": "Accept coverage A",
        },
        client=risk,
        owner=risk_owner,
    )
    nd_a = setup_enrolled_parcel(
        "SYNTHETIC-F6-ND-A", "10000", [], remaining_owned="10000", cov_id=cov_nd_a
    )
    nd_b = setup_enrolled_parcel(
        "SYNTHETIC-F6-ND-B", "10000", [], remaining_owned="10000", cov_id=coverage_id
    )
    inv_a = str(
        native_op(
            trader,
            native_ctx,
            nd_a["purchaseId"],
            "invoice",
            {
                "receiptId": nd_a["receiptId"],
                "component": "consideration",
                "decimalPlaces": 2,
                "roundingPolicy": "crude_cumulative_receipt_cash_v1",
            },
            business_key="SYNTHETIC-ND-INV",
        )["eventId"]
    )
    inv_b = str(
        native_op(
            trader,
            native_ctx,
            nd_b["purchaseId"],
            "invoice",
            {
                "receiptId": nd_b["receiptId"],
                "component": "consideration",
                "decimalPlaces": 2,
                "roundingPolicy": "crude_cumulative_receipt_cash_v1",
            },
            business_key="SYNTHETIC-ND-INV",
        )["eventId"]
    )
    # Vary HIDDEN financial state on nd_a ONLY: adopt invoice + no_freight + retain statement + withdraw coverage!
    ass_a = trader.call(
        "crude/parcels/cost-scope/assessment",
        {"context": business, "parcelId": nd_a["parcelId"]},
    )
    scope_record(
        {
            "kind": "adopt_acquisition",
            "parcelId": nd_a["parcelId"],
            "planId": ass_a["input"]["planId"],
            "expectedHeadId": ass_a["headId"],
            "sourceVersion": ass_a["sourceVersion"],
            "previousEvidenceId": None,
            "sourceKind": "invoice",
            "invoiceId": inv_a,
            "goodsCoverage": "goods_only_v1",
            "evidence": "Hidden adoption on A",
        }
    )
    ass_a = trader.call(
        "crude/parcels/cost-scope/assessment",
        {"context": business, "parcelId": nd_a["parcelId"]},
    )
    nd_det_a = scope_record(
        {
            "kind": "adopt_freight",
            "parcelId": nd_a["parcelId"],
            "planId": ass_a["input"]["planId"],
            "expectedHeadId": ass_a["headId"],
            "sourceVersion": ass_a["sourceVersion"],
            "coverage": "no_freight",
            "currencyCatalogId": currency["catalogId"],
            "currencyRevisionId": currency["revisionId"],
            "currencyCode": currency["code"],
            "claims": [],
            "evidence": "Hidden freight adoption on A",
        }
    )
    retain_a = {
        "kind": "retain_statement",
        "parcelId": nd_a["parcelId"],
        "determinationId": nd_det_a["determinationId"],
        "evidence": "Hidden statement on A",
    }
    statement_a = scope_record(retain_a)["statementId"]
    read_a = {
        "context": business,
        "parcelId": nd_a["parcelId"],
        "statementId": statement_a,
    }
    retained_a = trader.call("crude/parcels/cost-scope/statement", read_a)
    scope_record(
        {
            "kind": "withdraw_book",
            "coverageId": cov_nd_a,
            "evidence": "Hidden withdrawal on A",
        },
        client=risk,
        owner=risk_owner,
    )
    refused = scope_record({**retain_a, "evidence": "After withdrawal"}, expected=422)
    assert refused["code"] == "crude_cost_policy", refused
    assert trader.call("crude/parcels/cost-scope/statement", read_a) == retained_a
    # Now act as native operator `editor` (NO ReadParcelCosts): read parcel, void invoice,
    # check status, and replay void on BOTH A and B with normalized structural equivalence!
    void_op_a, void_op_b = str(uuid4()), str(uuid4())
    void_at = tick()
    state_a = editor.call(
        "crude/operations/read",
        {"context": editor_native_ctx, "tradeId": nd_a["purchaseId"]},
    )
    state_b = editor.call(
        "crude/operations/read",
        {"context": editor_native_ctx, "tradeId": nd_b["purchaseId"]},
    )
    void_body_a = {
        "context": editor_native_ctx,
        "tradeId": nd_a["purchaseId"],
        "expectedRevision": state_a["head"]["revision"],
        "expectedVersion": state_a["version"],
        "operationId": void_op_a,
        "businessKey": "SYNTHETIC-ND-VOID",
        "profile": state_a["profile"],
        "effectiveAt": void_at,
        "evidence": "Synthetic F6 physical void",
        "invoiceId": inv_a,
        "reversalPolicy": "crude_record_correction_v1",
    }
    void_body_b = {
        "context": editor_native_ctx,
        "tradeId": nd_b["purchaseId"],
        "expectedRevision": state_b["head"]["revision"],
        "expectedVersion": state_b["version"],
        "operationId": void_op_b,
        "businessKey": "SYNTHETIC-ND-VOID",
        "profile": state_b["profile"],
        "effectiveAt": void_at,
        "evidence": "Synthetic F6 physical void",
        "invoiceId": inv_b,
        "reversalPolicy": "crude_record_correction_v1",
    }
    void_a = editor.call("crude/operations/invoice/void", void_body_a)
    void_b = editor.call("crude/operations/invoice/void", void_body_b)
    replay_a = editor.call("crude/operations/invoice/void", void_body_a)
    replay_b = editor.call("crude/operations/invoice/void", void_body_b)
    status_a = editor.call("crude/operations/status", {"operationId": void_op_a})
    status_b = editor.call("crude/operations/status", {"operationId": void_op_b})
    read_nd_a = read_parcel(nd_a["parcelId"], editor)
    read_nd_b = read_parcel(nd_b["parcelId"], editor)
    norm_a = {
        nd_a["parcelId"]: "<PARCEL>",
        nd_a["purchaseId"]: "<TRADE>",
        nd_a["receiptId"]: "<RECEIPT>",
        nd_a["planId"]: "<PLAN>",
        str(read_nd_a["costStructure"]["constraintRevision"]): "<CONSTRAINT>",
        inv_a: "<INV>",
        str(void_a["eventId"]): "<VOID>",
        void_op_a: "<OP>",
    }
    norm_b = {
        nd_b["parcelId"]: "<PARCEL>",
        nd_b["purchaseId"]: "<TRADE>",
        nd_b["receiptId"]: "<RECEIPT>",
        nd_b["planId"]: "<PLAN>",
        str(read_nd_b["costStructure"]["constraintRevision"]): "<CONSTRAINT>",
        inv_b: "<INV>",
        str(void_b["eventId"]): "<VOID>",
        void_op_b: "<OP>",
    }
    # Admission, replay, status, and costStructure outcomes must be deeply equivalent across hidden financial state differences!
    assert _normalize_native_response(void_a, norm_a) == _normalize_native_response(
        void_b, norm_b
    ), (void_a, void_b)
    assert _normalize_native_response(replay_a, norm_a) == _normalize_native_response(
        replay_b, norm_b
    ), (replay_a, replay_b)
    assert _normalize_native_response(status_a, norm_a) == _normalize_native_response(
        status_b, norm_b
    ), (status_a, status_b)
    assert _normalize_native_response(
        read_nd_a["costStructure"], norm_a
    ) == _normalize_native_response(read_nd_b["costStructure"], norm_b), (
        read_nd_a["costStructure"],
        read_nd_b["costStructure"],
    )
    assert "withdrawalId" not in json.dumps(read_nd_a)
    assert "acquisitionEvidenceId" not in json.dumps(read_nd_a)
    assert "determinationId" not in json.dumps(read_nd_a)
    assert nd_det_a["determinationId"] not in json.dumps(void_a)
    assert nd_det_a["determinationId"] not in json.dumps(read_nd_a)

    # --- 9. CP12: Concurrent native dispatches on an enrolled parcel preserve capacity & contiguous ordinals ---
    race_p = setup_enrolled_parcel(
        "SYNTHETIC-F6-DISP-RACE",
        "100000",
        [("50000", "80"), ("50000", "82")],
    )
    racer_1, _, racer_1_ctx = make_client("editor")
    racer_2, _, racer_2_ctx = make_client("editor")
    race_state = racer_1.call(
        "crude/operations/read",
        {"context": racer_1_ctx, "tradeId": race_p["purchaseId"]},
    )

    def make_dispatch_body(
        ctx_arg: dict[str, Any],
        version: int,
        alloc_id: str,
        qty: str,
        key: str,
        at_str: str,
    ) -> dict[str, Any]:
        return {
            "context": ctx_arg,
            "tradeId": race_p["purchaseId"],
            "expectedRevision": race_state["head"]["revision"],
            "expectedVersion": version,
            "operationId": str(uuid4()),
            "businessKey": key,
            "profile": race_state["profile"],
            "effectiveAt": at_str,
            "evidence": "Synthetic CP12 concurrent enrolled dispatch",
            "receiptId": race_p["receiptId"],
            "allocationId": alloc_id,
            "quantity": qty,
            "titleTransferred": True,
        }

    # 9a. Two concurrent 35,000 dispatches against the same 50,000 reservation (same expectedVersion):
    # exactly one commits, the other refuses cleanly (409/422), preserving capacity <= 50,000.
    barrier_a = Barrier(2)
    at_race_a = tick()
    body_a1 = make_dispatch_body(
        racer_1_ctx,
        race_state["version"],
        race_p["reservations"][0],
        "35000",
        "SYNTHETIC-CP12-A1",
        at_race_a,
    )
    body_a2 = make_dispatch_body(
        racer_2_ctx,
        race_state["version"],
        race_p["reservations"][0],
        "35000",
        "SYNTHETIC-CP12-A2",
        at_race_a,
    )

    def submit_dispatch(
        client: PreviewClient, barrier: Barrier, payload: dict[str, Any]
    ) -> tuple[int, dict[str, Any]]:
        barrier.wait(timeout=10)
        res = client.call(
            "crude/operations/dispatch", payload, expected=(200, 409, 422)
        )
        assert client.last_status is not None
        return int(client.last_status), res

    with ThreadPoolExecutor(max_workers=2) as pool:
        fut_a1 = pool.submit(submit_dispatch, racer_1, barrier_a, body_a1)
        fut_a2 = pool.submit(submit_dispatch, racer_2, barrier_a, body_a2)
        st_a1, res_a1 = fut_a1.result(timeout=30)
        st_a2, res_a2 = fut_a2.result(timeout=30)
    assert sorted((st_a1, st_a2)) in ([200, 409], [200, 422]), (
        st_a1,
        res_a1,
        st_a2,
        res_a2,
    )
    loser_a_res = res_a1 if st_a1 != 200 else res_a2
    assert loser_a_res.get("code") in (
        "crude_conflict",
        "crude_onward_capacity",
        "crude_lifecycle",
        "crude_dispatch_capacity",
    ), loser_a_res

    # Attempting another 35,000 against res[0] with fresh version must refuse (only 15,000 remains).
    cap_refusal = native_op(
        racer_1,
        racer_1_ctx,
        race_p["purchaseId"],
        "dispatch",
        {
            "receiptId": race_p["receiptId"],
            "allocationId": race_p["reservations"][0],
            "quantity": "35000",
            "titleTransferred": True,
        },
        expected=422,
    )
    assert cap_refusal.get("code") in (
        "crude_onward_capacity",
        "crude_dispatch_capacity",
        "crude_lifecycle",
    ), cap_refusal

    # 9b. Race 15,000 on res[0] against 20,000 on res[1]; winner commits, loser retries with fresh version,
    # then complete final 30,000 on res[1], proving contiguous ordinals 1..4 and exact 100,000 conservation.
    race_state_b = racer_1.call(
        "crude/operations/read",
        {"context": racer_1_ctx, "tradeId": race_p["purchaseId"]},
    )
    barrier_b = Barrier(2)
    at_race_b = tick()
    body_b1 = make_dispatch_body(
        racer_1_ctx,
        race_state_b["version"],
        race_p["reservations"][0],
        "15000",
        "SYNTHETIC-CP12-B1",
        at_race_b,
    )
    body_b2 = make_dispatch_body(
        racer_2_ctx,
        race_state_b["version"],
        race_p["reservations"][1],
        "20000",
        "SYNTHETIC-CP12-B2",
        at_race_b,
    )
    with ThreadPoolExecutor(max_workers=2) as pool:
        fut_b1 = pool.submit(submit_dispatch, racer_1, barrier_b, body_b1)
        fut_b2 = pool.submit(submit_dispatch, racer_2, barrier_b, body_b2)
        st_b1, res_b1 = fut_b1.result(timeout=30)
        st_b2, res_b2 = fut_b2.result(timeout=30)
    assert sorted((st_b1, st_b2)) == [200, 409], (st_b1, res_b1, st_b2, res_b2)
    loser_b_res = res_b1 if st_b1 != 200 else res_b2
    assert loser_b_res.get("code") in ("crude_conflict", "crude_lifecycle"), loser_b_res
    loser_alloc, loser_qty = (
        (race_p["reservations"][0], "15000")
        if st_b1 != 200
        else (race_p["reservations"][1], "20000")
    )
    native_op(
        racer_1,
        racer_1_ctx,
        race_p["purchaseId"],
        "dispatch",
        {
            "receiptId": race_p["receiptId"],
            "allocationId": loser_alloc,
            "quantity": loser_qty,
            "titleTransferred": True,
        },
    )
    native_op(
        racer_2,
        racer_2_ctx,
        race_p["purchaseId"],
        "dispatch",
        {
            "receiptId": race_p["receiptId"],
            "allocationId": race_p["reservations"][1],
            "quantity": "30000",
            "titleTransferred": True,
        },
    )
    race_ordinals = query(
        "SELECT string_agg(d.ordinal::text,',' ORDER BY d.ordinal) "
        "FROM trading.crude_parcel_cost_dispatches d "
        "JOIN trading.crude_parcel_cost_enrollments e ON(e.catalog_id,e.id)=(d.catalog_id,d.enrollment_id) "
        f"WHERE(e.catalog_id,e.parcel_id)=('{catalog}','{race_p['parcelId']}');"
    )
    assert race_ordinals == "1,2,3,4", race_ordinals
    race_distinct = query(
        "SELECT count(DISTINCT d.dispatch_id) "
        "FROM trading.crude_parcel_cost_dispatches d "
        "JOIN trading.crude_parcel_cost_enrollments e ON(e.catalog_id,e.id)=(d.catalog_id,d.enrollment_id) "
        f"WHERE(e.catalog_id,e.parcel_id)=('{catalog}','{race_p['parcelId']}');"
    )
    assert race_distinct == "4", race_distinct
    race_ws = trader.call(
        "crude/parcels/cost-scope/workspace",
        {"context": business, "parcelId": race_p["parcelId"]},
    )
    assert race_ws["parcel"]["dispatchedQuantity"] == "100000", race_ws["parcel"]

    # --- 10. CP10 (zero-downstream receipt guard) & CP26 (100 claims retry/no-op/rollback) ---
    claims_p = setup_enrolled_parcel(
        "SYNTHETIC-F6-100-CLAIMS", "10000", [], remaining_owned="10000"
    )
    # CP10: Enrolled fulfilled receipt with ZERO reservations/dispatches/invoices refuses correction
    # directly via 0485's fulfillment guard both before and after receipt-based acquisition adoption.
    claims_receipt_key = query(
        f"SELECT business_key FROM trading.crude_operational_events WHERE(catalog_id,id)=('{catalog}','{claims_p['receiptId']}');"
    )
    pre_acq_corr = native_op(
        trader,
        native_ctx,
        claims_p["purchaseId"],
        "receipt",
        {
            "quantity": "9900",
            "titleTransferred": True,
            "disposition": "owned_inventory",
            "saleTradeId": None,
            "saleRevision": None,
        },
        business_key=claims_receipt_key,
        expected=422,
    )
    assert pre_acq_corr["code"] == "crude_correction_requires_reversal", pre_acq_corr
    ass_100 = trader.call(
        "crude/parcels/cost-scope/assessment",
        {"context": business, "parcelId": claims_p["parcelId"]},
    )
    scope_record(
        {
            "kind": "adopt_acquisition",
            "parcelId": claims_p["parcelId"],
            "planId": ass_100["input"]["planId"],
            "expectedHeadId": ass_100["headId"],
            "sourceVersion": ass_100["sourceVersion"],
            "previousEvidenceId": None,
            "sourceKind": "receipt",
            "invoiceId": None,
            "goodsCoverage": "goods_only_v1",
            "evidence": "CP26 100-claim acquisition",
        }
    )
    post_acq_corr = native_op(
        trader,
        native_ctx,
        claims_p["purchaseId"],
        "receipt",
        {
            "quantity": "9900",
            "titleTransferred": True,
            "disposition": "owned_inventory",
            "saleTradeId": None,
            "saleRevision": None,
        },
        business_key=claims_receipt_key,
        expected=422,
    )
    assert post_acq_corr["code"] == "crude_correction_requires_reversal", post_acq_corr
    ass_100 = trader.call(
        "crude/parcels/cost-scope/assessment",
        {"context": business, "parcelId": claims_p["parcelId"]},
    )
    hundred_claims = [
        make_claim(f"C100-{i:03d}", f"S100-{i:03d}", "10") for i in range(100)
    ]
    # 101 claims refuses before commit
    over_101 = trader.call(
        "crude/parcels/cost-scope/preview",
        {
            "context": business,
            "ownerId": trader_owner,
            "operationId": str(uuid4()),
            "effectiveAt": tick(),
            "command": {
                "kind": "adopt_freight",
                "parcelId": claims_p["parcelId"],
                "planId": ass_100["input"]["planId"],
                "expectedHeadId": ass_100["headId"],
                "sourceVersion": ass_100["sourceVersion"],
                "coverage": "selected_claims",
                "currencyCatalogId": currency["catalogId"],
                "currencyRevisionId": currency["revisionId"],
                "currencyCode": currency["code"],
                "claims": [*hundred_claims, make_claim("C100-101", "S100-101", "10")],
                "evidence": "101 claims refusal",
            },
        },
        expected=422,
    )
    assert over_101["code"] == "crude_cost_input", over_101

    # Commit exact 100 lifetime claims
    body_100 = {
        "context": business,
        "ownerId": trader_owner,
        "operationId": str(uuid4()),
        "effectiveAt": tick(),
        "command": {
            "kind": "adopt_freight",
            "parcelId": claims_p["parcelId"],
            "planId": ass_100["input"]["planId"],
            "expectedHeadId": ass_100["headId"],
            "sourceVersion": ass_100["sourceVersion"],
            "coverage": "selected_claims",
            "currencyCatalogId": currency["catalogId"],
            "currencyRevisionId": currency["revisionId"],
            "currencyCode": currency["code"],
            "claims": hundred_claims,
            "evidence": "Commit exact 100 claims",
        },
    }
    committed_100 = trader.call("crude/parcels/cost-scope/record", body_100)
    assert committed_100["assessment"]["total"] == "701000"  # 10000*70 + 100*10
    assert len(committed_100["assessment"]["components"]) == 101
    # Exact retry AND semantic no-op (fresh operationId, identical fact) at 100 claims succeed without consuming capacity
    assert trader.call("crude/parcels/cost-scope/record", body_100) == committed_100
    assert (
        trader.call(
            "crude/parcels/cost-scope/record",
            {**body_100, "operationId": str(uuid4())},
        )
        == committed_100
    )
    # Failed revision at 100 claims rolls back cleanly and leaves claim count at 100
    ass_after_100 = trader.call(
        "crude/parcels/cost-scope/assessment",
        {"context": business, "parcelId": claims_p["parcelId"]},
    )
    bad_rev_100 = scope_record(
        {
            "kind": "revise_freight",
            "parcelId": claims_p["parcelId"],
            "planId": ass_after_100["input"]["planId"],
            "expectedHeadId": ass_after_100["headId"],
            "sourceVersion": ass_after_100["sourceVersion"],
            "claimId": hundred_claims[0]["claimId"],
            "previousRevisionId": hundred_claims[0]["claimId"],
            "currencyCatalogId": currency["catalogId"],
            "currencyRevisionId": currency["revisionId"],
            "currencyCode": currency["code"],
            "state": "actual",
            "amount": "15",
            "cause": "actual_correction",
            "reason": "Wrong cause rolls back cleanly",
            "documentKey": "SYNTHETIC-C100-BAD",
            "documentRevision": "1",
            "lineKey": "1",
            "documentDate": "2021-01-15",
            "evidence": "Bad cause at 100 claims",
        },
        expected=422,
    )
    assert bad_rev_100["code"] == "crude_cost_predecessor", bad_rev_100
    assert (
        query(
            "SELECT count(*) FROM accounting.crude_freight_claims l "
            "JOIN trading.crude_parcel_cost_enrollments e ON(e.catalog_id,e.id)=(l.catalog_id,l.enrollment_id) "
            f"WHERE(e.catalog_id,e.parcel_id)=('{catalog}','{claims_p['parcelId']}');"
        )
        == "100"
    )
    # Valid revision on claim #1 at 100 claims succeeds (100 claims, 101 revisions <= 10,000)
    rev_100 = scope_record(
        {
            "kind": "revise_freight",
            "parcelId": claims_p["parcelId"],
            "planId": ass_after_100["input"]["planId"],
            "expectedHeadId": ass_after_100["headId"],
            "sourceVersion": ass_after_100["sourceVersion"],
            "claimId": hundred_claims[0]["claimId"],
            "previousRevisionId": hundred_claims[0]["claimId"],
            "currencyCatalogId": currency["catalogId"],
            "currencyRevisionId": currency["revisionId"],
            "currencyCode": currency["code"],
            "state": "actual",
            "amount": "15",
            "cause": "actualization",
            "reason": "Actualize claim 1 at 100-claim boundary",
            "documentKey": "SYNTHETIC-C100-ACT-1",
            "documentRevision": "1",
            "lineKey": "1",
            "documentDate": "2021-01-15",
            "evidence": "Actualize claim 1",
        }
    )
    assert rev_100["assessment"]["total"] == "701005"

    print(
        "PASS F6 live HTTP qualification: CP09/CP17 scope/liability/handling-fee refusals, "
        "CP10 non-correctable fulfilled receipt & void non-disclosure equivalence, "
        "CP11 post-S1 plan isolation & unavailable replay refusal, CP12 concurrent enrolled dispatches, "
        "CP19 onward/split/multi-supply/post-enroll guards & overage evidence, "
        "CP21/CP25 unperformed freight & negative repair refusals, "
        "CP22/CP23/CP24 cross-book, second-reservation & constraintRevision invariance, "
        "CP26 committed 100-claim boundary",
        flush=True,
    )
    return report
