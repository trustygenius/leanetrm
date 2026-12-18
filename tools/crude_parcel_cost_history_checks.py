"""Qualify F3 retained-history admission budgets with rollback-only native fixtures."""

from __future__ import annotations

import json
from collections.abc import Callable
from datetime import datetime, timedelta
from time import monotonic
from typing import Any
from uuid import uuid4

from native_read_transport import register_captured_input

Query = Callable[..., str]


def _snapshot(query: Query) -> str:
    """Count financial history and publication rows outside each rolled-back probe."""
    return query("""
        SELECT jsonb_build_array(
          (SELECT count(*) FROM accounting.crude_acquisition_evidence),
          (SELECT count(*) FROM accounting.crude_cost_determinations),
          (SELECT count(*) FROM accounting.crude_cost_components),
          (SELECT count(*) FROM accounting.crude_cost_native_sources),
          (SELECT count(*) FROM accounting.crude_cost_dispatches),
          (SELECT count(*) FROM accounting.crude_cost_allocations),
          (SELECT count(*) FROM accounting.crude_cost_statements),
          (SELECT count(*) FROM accounting.crude_cost_commands),
          (SELECT count(*) FROM trading.publications))::text;
        """)


def _seed(kind: str, count: int, prefix: str, catalog: str, head: str) -> str:
    """Append complete relational source/result fixtures with contiguous predecessors.

    These generated histories qualify the boundary guard and its bounded work;
    they do not claim execution of thousands of separate client commands. Every
    determination carries the real fixture's exact quantities, source FKs,
    component cells and native event memberships. No guard is disabled.
    """
    changed = (
        "jsonb_set(b.input-'sourceVersion','{acquisitionEvidenceId}',to_jsonb(r.acquisition_id))"
        if kind == "acquisition"
        else "b.input-'sourceVersion'"
    )
    changed_result = (
        "jsonb_set(b.result,'{components,0,revisionId}',to_jsonb(r.acquisition_id))"
        if kind == "acquisition"
        else "b.result"
    )
    source = (
        f"jsonb_set({changed},'{{components,0,revisionId}}',to_jsonb(r.acquisition_id))"
        if kind == "acquisition"
        else changed
    )
    d_prefix = prefix[:24]
    a_prefix = str(uuid4())[:24]
    while a_prefix == d_prefix:
        a_prefix = str(uuid4())[:24]
    sql = f"""
        CREATE TEMP TABLE f3_history_base ON COMMIT DROP AS
          SELECT d.*,a.revision AS acquisition_revision,a.id AS original_acquisition,
            (SELECT max(publication_order) FROM trading.publications WHERE catalog_id='{catalog}') AS publication_start
          FROM accounting.crude_cost_determinations d
          JOIN accounting.crude_acquisition_evidence a ON(a.catalog_id,a.id)=(d.catalog_id,d.acquisition_id)
          WHERE(d.catalog_id,d.id)=('{catalog}','{head}');
        CREATE TEMP TABLE f3_history_rows ON COMMIT DROP AS
          SELECT n,('{d_prefix}'||lpad(to_hex(n),12,'0'))::uuid AS id,
            CASE WHEN n=1 THEN b.id ELSE ('{d_prefix}'||lpad(to_hex(n-1),12,'0'))::uuid END AS previous_id,
            ('{a_prefix}'||lpad(to_hex(n),12,'0'))::uuid AS acquisition_id,
            CASE WHEN n=1 THEN b.original_acquisition ELSE ('{a_prefix}'||lpad(to_hex(n-1),12,'0'))::uuid END AS previous_acquisition,
            b.publication_start+n AS publication_order
          FROM f3_history_base b CROSS JOIN generate_series(1,{count}) n;
        INSERT INTO trading.publications
          SELECT '{catalog}',publication_order,pg_current_xact_id() FROM f3_history_rows ORDER BY n;
        """
    if kind == "statement":
        return (
            sql
            + """
            INSERT INTO accounting.crude_cost_statements
              SELECT b.catalog_id,r.id,b.id,'Synthetic retained history '||r.n,b.effective_at,r.publication_order
              FROM f3_history_base b CROSS JOIN f3_history_rows r ORDER BY r.n;
            """
        )
    if kind == "acquisition":
        sql += """
            INSERT INTO accounting.crude_acquisition_evidence
              SELECT a.catalog_id,r.acquisition_id,a.enrollment_id,a.revision+r.n,r.previous_acquisition,
                a.receipt_id,a.invoice_id,a.void_id,a.source_kind,a.goods_coverage,a.amount,
                'Synthetic reviewed history '||r.n,a.effective_at,r.publication_order
              FROM f3_history_rows r CROSS JOIN f3_history_base b
              JOIN accounting.crude_acquisition_evidence a ON(a.catalog_id,a.id)=(b.catalog_id,b.original_acquisition)
              ORDER BY r.n;
            """
    if kind == "acquisition":
        sql += f"""
        WITH vals AS (
          SELECT r.*,b.catalog_id,b.enrollment_id,b.revision,b.plan_id,b.freight_coverage_id,
            b.source_context_id,b.source_known_at,b.effective_at,
            {source} AS source,{changed_result} AS assessment
          FROM f3_history_rows r CROSS JOIN f3_history_base b
        ), hashed AS (
          SELECT v.*,encode(sha256(convert_to(v.source::text,'UTF8')),'hex') AS sv
          FROM vals v
        )
        INSERT INTO accounting.crude_cost_determinations
          SELECT h.catalog_id,h.id,h.enrollment_id,h.revision+h.n,h.previous_id,h.plan_id,
            h.acquisition_id,h.freight_coverage_id,
            h.sv,
            h.source||jsonb_build_object('sourceVersion',h.sv),
            h.assessment,h.source_context_id,h.source_known_at,h.effective_at,h.publication_order
          FROM hashed h ORDER BY h.n;
        """
    else:
        sql += """
        WITH base_hash AS (
          SELECT b.*,
            encode(sha256(convert_to((b.input-'sourceVersion')::text,'UTF8')),'hex') AS sv
          FROM f3_history_base b
        )
        INSERT INTO accounting.crude_cost_determinations
          SELECT b.catalog_id,r.id,b.enrollment_id,b.revision+r.n,r.previous_id,b.plan_id,
            b.acquisition_id,b.freight_coverage_id,
            b.sv,
            (b.input-'sourceVersion')||jsonb_build_object('sourceVersion',b.sv),
            b.result,b.source_context_id,b.source_known_at,b.effective_at,r.publication_order
          FROM f3_history_rows r CROSS JOIN base_hash b ORDER BY r.n;
        """
    sql += f"""
        INSERT INTO accounting.crude_cost_native_sources
          SELECT c.catalog_id,r.id,c.event_id FROM f3_history_rows r CROSS JOIN f3_history_base b
          JOIN accounting.crude_cost_native_sources c ON(c.catalog_id,c.determination_id)=(b.catalog_id,b.id)
          ORDER BY r.n,c.event_id;
        INSERT INTO accounting.crude_cost_dispatches
          SELECT c.catalog_id,r.id,c.dispatch_id,c.ordinal,c.quantity FROM f3_history_rows r CROSS JOIN f3_history_base b
          JOIN accounting.crude_cost_dispatches c ON(c.catalog_id,c.determination_id)=(b.catalog_id,b.id)
          ORDER BY r.n,c.dispatch_id;
        INSERT INTO accounting.crude_cost_components
          SELECT c.catalog_id,r.id,c.ordinal,
            {"CASE WHEN c.acquisition_id IS NOT NULL THEN r.acquisition_id END" if kind == "acquisition" else "c.acquisition_id"},
            c.freight_revision_id,c.amount,c.remaining_cost
          FROM f3_history_rows r CROSS JOIN f3_history_base b
          JOIN accounting.crude_cost_components c ON(c.catalog_id,c.determination_id)=(b.catalog_id,b.id)
          ORDER BY r.n,c.ordinal;
        INSERT INTO accounting.crude_cost_allocations
          SELECT c.catalog_id,r.id,c.component_ordinal,c.dispatch_id,c.amount FROM f3_history_rows r CROSS JOIN f3_history_base b
          JOIN accounting.crude_cost_allocations c ON(c.catalog_id,c.determination_id)=(b.catalog_id,b.id)
          ORDER BY r.n,c.component_ordinal,c.dispatch_id;
        """
    return sql


def run_checks(
    query: Query,
    manifest: dict[str, object],
    report: dict[str, object],
) -> None:
    """Admit exactly the last allowed row, then refuse both one-over entry points."""
    catalog, tenant, workspace = (
        str(manifest[key]) for key in ("catalogId", "tenantId", "workspaceId")
    )
    parcel = str(report["parcel"])
    source: dict[str, Any] = json.loads(
        query(f"""
        SELECT jsonb_build_object('head',d.id,'enrollment',d.enrollment_id,'determination',d.revision,
          'acquisition',a.revision,'statement',(SELECT count(*) FROM accounting.crude_cost_statements s
            JOIN accounting.crude_cost_determinations x ON(x.catalog_id,x.id)=(s.catalog_id,s.determination_id)
            WHERE(x.catalog_id,x.enrollment_id)=(d.catalog_id,d.enrollment_id)),
          'effectiveAt',d.effective_at)::text
        FROM accounting.crude_cost_determinations d
        JOIN accounting.crude_acquisition_evidence a ON(a.catalog_id,a.id)=(d.catalog_id,d.acquisition_id)
        JOIN trading.crude_parcel_cost_enrollments e ON(e.catalog_id,e.id)=(d.catalog_id,d.enrollment_id)
        WHERE(e.catalog_id,e.parcel_id)=('{catalog}','{parcel}') ORDER BY d.revision DESC LIMIT 1;
        """)
    )
    at = (
        (datetime.fromisoformat(source["effectiveAt"]) + timedelta(microseconds=1))
        .isoformat()
        .replace("+00:00", "Z")
    )

    def token() -> str:
        """Issue a fresh explicit human identity for the bounded native probe."""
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
    before = _snapshot(query)
    for kind, maximum in (
        ("determination", 20000),
        ("acquisition", 10000),
        ("statement", 10000),
    ):
        count = maximum - 1 - int(source[kind])
        assert count > 0
        operation, next_operation = str(uuid4()), str(uuid4())
        last = (
            "b.id"
            if kind == "statement"
            else "(SELECT id FROM f3_history_rows ORDER BY n DESC LIMIT 1)"
        )
        command = (
            f"jsonb_build_object('kind','retain_statement','parcelId','{parcel}','determinationId',d.id,'evidence','Synthetic history boundary')"
            if kind == "statement"
            else f"jsonb_build_object('kind','{'adopt_acquisition' if kind == 'acquisition' else 'record_determination'}',"
            f"'parcelId','{parcel}','planId',d.plan_id,'expectedHeadId',d.id,'sourceVersion',d.source_version,'evidence','Synthetic history boundary')"
        )
        if kind == "acquisition":
            command += "||jsonb_build_object('previousEvidenceId',d.acquisition_id,'sourceKind','receipt','invoiceId',NULL,'goodsCoverage','goods_only_v1')"
        computed = (
            f"jsonb_set(d.result,'{{components,0,revisionId}}',to_jsonb('{operation}'::uuid))"
            if kind == "acquisition"
            else "d.result"
        )
        next_head = (
            ""
            if kind == "statement"
            else "body=body||jsonb_build_object('expectedHeadId',accepted->'determinationId','sourceVersion',preview->'sourceVersion');"
        )
        if kind == "acquisition":
            next_head += "body=body||jsonb_build_object('previousEvidenceId',accepted->'acquisitionEvidenceId');"
        table = {
            "acquisition": "crude_acquisition_evidence",
            "determination": "crude_cost_determinations",
            "statement": "crude_cost_statements",
        }[kind]
        maximum_value = (
            f"(SELECT count(*) FROM accounting.crude_cost_statements s JOIN accounting.crude_cost_determinations d ON(d.catalog_id,d.id)=(s.catalog_id,s.determination_id) WHERE(d.catalog_id,d.enrollment_id)=('{catalog}','{source['enrollment']}'))"
            if kind == "statement"
            else f"(SELECT max(revision) FROM accounting.{table} WHERE(catalog_id,enrollment_id)=('{catalog}','{source['enrollment']}'))"
        )
        sql = f"""
            BEGIN;SET LOCAL statement_timeout='25s';SELECT pg_advisory_xact_lock(730849102);
            {_seed(kind, count, str(uuid4()), catalog, source["head"])}
            CREATE TEMP TABLE f3_history_probe ON COMMIT DROP AS
              SELECT {command} AS body,{computed} AS computed
              FROM f3_history_base b JOIN accounting.crude_cost_determinations d ON(d.catalog_id,d.id)=(b.catalog_id,{last});
            GRANT SELECT ON f3_history_probe TO preview_runtime;
            SET SESSION AUTHORIZATION preview_runtime;SELECT security.use_context('{token()}');
            DO $probe$
            DECLARE body jsonb;computed jsonb;preview jsonb;accepted jsonb;refused boolean;
            BEGIN
              SELECT p.body,p.computed INTO STRICT body,computed FROM pg_temp.f3_history_probe p;
              preview=security.preview_crude_cost('{catalog}','{operation}',body,'{at}','{context}');
              PERFORM security.finish_operation_read();SET CONSTRAINTS ALL DEFERRED;{registration}
              accepted=security.record_crude_cost('{catalog}','{operation}',body,computed,'{at}','{context}');
              IF coalesce(accepted->>'statementId',accepted->>'determinationId')<>'{operation}' THEN RAISE EXCEPTION 'history maximum did not admit its own outcome';END IF;
              PERFORM security.finish_operation_read();SET CONSTRAINTS ALL DEFERRED;{registration}
              body=body||jsonb_build_object('evidence','Synthetic history one over');{next_head}
              refused=false;
              BEGIN
                PERFORM security.preview_crude_cost('{catalog}','{next_operation}',body,'{at}','{context}');
              EXCEPTION WHEN SQLSTATE 'P0001' THEN
                IF SQLERRM<>'crude_cost_budget' THEN RAISE;END IF;refused=true;
              END;
              IF NOT refused THEN RAISE EXCEPTION 'history_limit_preview_accepted:{kind}';END IF;
              PERFORM security.finish_operation_read();SET CONSTRAINTS ALL DEFERRED;{registration}
              refused=false;
              BEGIN
                PERFORM security.record_crude_cost('{catalog}','{next_operation}',body,computed,'{at}','{context}');
              EXCEPTION WHEN SQLSTATE 'P0001' THEN
                IF SQLERRM<>'crude_cost_budget' THEN RAISE;END IF;refused=true;
              END;
              IF NOT refused THEN RAISE EXCEPTION 'history_limit_record_accepted:{kind}';END IF;
              PERFORM security.finish_operation_read();
            END $probe$;
            RESET SESSION AUTHORIZATION;
            DO $owned$ BEGIN IF {maximum_value}<>{maximum} THEN RAISE EXCEPTION 'history maximum row missing';END IF;END $owned$;
            ROLLBACK;
            """
        started = monotonic()
        query(sql, timeout=120)
        assert _snapshot(query) == before, "A generated history probe escaped rollback"
        print(
            f"PASS native {kind} history: {maximum} admitted, one-over preview/record refused in {monotonic() - started:.3f}s",
            flush=True,
        )
