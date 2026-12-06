"""Qualify F3 against populated native history and accepted F2 scope."""

import json
from collections.abc import Callable
from pathlib import Path

from check_fact_anchor_upgrade import run_checks as guard_checks


def run_checks(
    query: Callable[[str], str], manifest: dict[str, object], report: dict[str, object]
) -> None:
    """Preserve predecessor rows and add typed invoice participation exactly once."""
    migration = (
        Path(__file__).resolve().parents[1]
        / "db/migrations/0493_crude_parcel_cost_sources.sql"
    )
    guard_checks(
        query,
        migration,
        number="0493",
        guard="crude_cost_sources_upgrade",
        signatures=(
            "security.guard_agent_roles()",
            "security.administration_directory()",
            "security.apply_administration(jsonb)",
        ),
    )
    tables = json.loads(
        query("""
        SELECT jsonb_agg(quote_ident(schemaname)||'.'||quote_ident(tablename))::text
        FROM pg_tables WHERE (schemaname='trading' AND
          (tablename LIKE 'crude_%' OR tablename IN('publications','knowledge_receipts')))
          OR (schemaname='accounting' AND tablename<>'book_source_participation')
          OR (schemaname='security' AND tablename IN('role_grants','agent_delegations'));
        """)
    )

    def snapshot(table: str) -> str:
        """Compare complete rows without depending on insertion order."""
        return query(
            f"SELECT coalesce(jsonb_agg(to_jsonb(t) ORDER BY to_jsonb(t)::text),'[]')::text FROM {table} t;"
        )

    original = {table: snapshot(table) for table in tables}
    participation = snapshot("accounting.book_source_participation")
    assert query("SELECT count(*) FROM trading.crude_parcel_cost_dispatches;") == "2"
    assert query("SELECT count(*) FROM trading.crude_invoices;") == "2"
    assert query("SELECT count(*) FROM trading.crude_invoice_voids;") == "1"
    query(migration.read_text())
    for table, expected in original.items():
        assert snapshot(table) == expected, (
            f"Upgrade changed predecessor rows in {table}"
        )
    assert (
        query("""
        SELECT jsonb_agg(to_jsonb(t)-'invoice_id'-'invoice_void_id'
          ORDER BY (to_jsonb(t)-'invoice_id'-'invoice_void_id')::text)::text
        FROM accounting.book_source_participation t
        WHERE invoice_id IS NULL AND invoice_void_id IS NULL;
        """)
        == participation
    )
    assert (
        query("""
        SELECT string_agg(generation::text,',' ORDER BY generation)
        FROM accounting.book_source_participation;
        """)
        == "1,2,3,4,5,6"
    )
    assert (
        query(
            "SELECT count(*) FROM accounting.book_source_participation WHERE invoice_id IS NOT NULL;"
        )
        == "2"
    )
    assert (
        query(
            "SELECT count(*) FROM accounting.book_source_participation WHERE invoice_void_id IS NOT NULL;"
        )
        == "1"
    )
    for table in (
        "crude_acquisition_evidence",
        "crude_freight_coverage",
        "crude_cost_determinations",
        "crude_cost_statements",
        "crude_cost_commands",
    ):
        assert query(f"SELECT count(*) FROM accounting.{table};") == "0"
    assert (
        query("""
        SELECT count(*) FROM security.role_grants g JOIN security.role_permissions p ON p.role_id=g.role_id
        WHERE p.permission='RecordParcelCosts';
        """)
        == "0"
    )
    catalog, receipt = str(manifest["catalogId"]), str(report["receipt"])
    assert (
        query(f"""
        SELECT count(*) FROM accounting.book_source_participation p
        JOIN trading.crude_invoices i ON(i.catalog_id,i.id)=(p.catalog_id,p.invoice_id)
        WHERE(i.catalog_id,i.receipt_id)=('{catalog}','{receipt}');
        """)
        == "2"
    )
    print(
        "PASS populated F2-to-F3 upgrade: native facts, retained receipts, dispatch ordinals, original generations and opt-in rights preserved",
        flush=True,
    )
