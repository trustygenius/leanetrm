"""Every existing trade table name returns official trades only (D542).

Run alone, this books synthetic futures in an owned PostgreSQL cluster before
migration 0490_official_trade_ledger.sql, applies it over them and checks the
ledger boundary. The unified trading preview calls ``run_preview_checks`` over
its mixed portfolio of futures, swaps, power and gas trades.
"""

import json
from collections.abc import Callable
from pathlib import Path
from uuid import uuid4

ROOT = Path(__file__).resolve().parents[1]
MIGRATION = "0490_official_trade_ledger.sql"
LEDGER = (
    "trades",
    "trade_instruments",
    "trade_revisions",
    "swap_trade_revisions",
    "ppa_trade_revisions",
    "futures_option_trade_revisions",
    "gas_trade_revisions",
    "gas_storage_trade_revisions",
    "crude_trade_revisions",
    "lng_trade_revisions",
    "rec_forward_trade_revisions",
    "heat_rate_call_trade_revisions",
    "operating_trade_revisions",
    "gas_transport_financial_trades",
    "gas_park_loan_trades",
    "gas_park_custody_trades",
)
# The one role besides the migrating owner that may name a ledger table: it
# owns five of them and checks their deferred constraints by name.
LEDGER_ROLES = {"openetrm_security_owner"}
# Every function whose text names the ledger schema, with its reason.
_ASSIGNS = "trade references are assigned by a trigger on the ledger's trades table"
_TIMING = "sets the timing of a deferred constraint that a ledger table carries"
_INSTANT = "timestamp with time zone"
LEDGER_FUNCTIONS = {
    "security.assign_trading_reference()": _ASSIGNS,
    f"security.book_gas_park_custody(uuid,jsonb,{_INSTANT})": _TIMING,
    f"security.book_gas_transport_financial(uuid,jsonb,{_INSTANT})": _TIMING,
    "security.record_gas_balance_fee("
    f"uuid,uuid,uuid,jsonb,{_INSTANT},uuid,{_INSTANT})": _TIMING,
    "security.record_gas_transport_financial("
    f"uuid,uuid,jsonb,{_INSTANT},uuid,{_INSTANT})": _TIMING,
}
# Application source reaches trades only through the official names.
SOURCE_ROOTS = ("src", "web/src")

Query = Callable[[str], str]

# One row for each official view that is not exactly its ledger table's
# official rows, with the same columns, owner and privileges.
INEXACT_VIEWS = """
SELECT coalesce(string_agg(t.relname, ',' ORDER BY t.relname), '')
FROM pg_class t LEFT JOIN pg_class v
 ON v.relnamespace = 'trading'::regnamespace AND v.relname = t.relname
WHERE t.relnamespace = 'trading_ledger'::regnamespace AND t.relkind = 'r'
 AND NOT coalesce(
  v.relkind = 'v' AND v.reloptions = ARRAY['security_invoker=true']
  AND t.relrowsecurity AND t.relforcerowsecurity AND v.relowner = t.relowner
  AND (SELECT array_agg((a.privilege_type, a.grantee)
        ORDER BY a.privilege_type, a.grantee)
       FROM aclexplode(v.relacl) a WHERE a.grantee <> v.relowner)
   IS NOT DISTINCT FROM
      (SELECT array_agg((a.privilege_type, a.grantee)
        ORDER BY a.privilege_type, a.grantee)
       FROM aclexplode(t.relacl) a WHERE a.grantee <> t.relowner)
  AND pg_get_viewdef(v.oid) = format(
   E' SELECT %s\n   FROM trading_ledger.%I\n  WHERE official;',
   (SELECT string_agg(quote_ident(a.attname), E',\n    ' ORDER BY a.attnum)
    FROM pg_attribute a WHERE a.attrelid = t.oid AND a.attnum > 0
     AND NOT a.attisdropped AND a.attname <> 'official'), t.relname),
  false);
"""

# Anything recorded as depending on a ledger table, or on its row or array
# type, other than the table's own parts, the foreign keys that reference it
# and its official view: another view, a policy on another table, a function
# or column typed by its row, or any other kind of object.
OTHER_READERS = """
WITH ledger AS (SELECT oid, reltype, relname FROM pg_class
 WHERE relnamespace = 'trading_ledger'::regnamespace AND relkind = 'r')
SELECT coalesce(string_agg(DISTINCT reader, ',' ORDER BY reader), '') FROM (
 SELECT pg_describe_object(d.classid, d.objid, 0) AS reader
  FROM pg_depend d JOIN ledger l ON l.oid = d.refobjid
  WHERE d.refclassid = 'pg_class'::regclass AND CASE d.classid
   WHEN 'pg_rewrite'::regclass THEN NOT EXISTS (SELECT FROM pg_rewrite r
    JOIN pg_class v ON v.oid = r.ev_class WHERE r.oid = d.objid
     AND v.relnamespace = 'trading'::regnamespace AND v.relname = l.relname)
   WHEN 'pg_policy'::regclass THEN NOT EXISTS (SELECT FROM pg_policy p
    WHERE p.oid = d.objid AND p.polrelid = l.oid)
   ELSE d.classid NOT IN ('pg_constraint'::regclass, 'pg_trigger'::regclass,
    'pg_class'::regclass, 'pg_attrdef'::regclass, 'pg_type'::regclass) END
 UNION ALL
 SELECT pg_describe_object(d.classid, d.objid, 0)
  FROM pg_depend d JOIN ledger l ON d.refobjid IN (l.reltype,
   (SELECT t.typarray FROM pg_type t WHERE t.oid = l.reltype))
  WHERE d.refclassid = 'pg_type'::regclass AND NOT (
   d.classid = 'pg_type'::regclass AND d.refobjid = l.reltype
   AND d.objid = (SELECT t.typarray FROM pg_type t WHERE t.oid = l.reltype))
) readers;
"""

# Operations that set the timing of a ledger table's deferred constraint under
# the schema the table left, where it would no longer be found.
MISNAMED_CONSTRAINTS = r"""
SELECT coalesce(string_agg(DISTINCT p.oid::regprocedure::text || ' ' || t.tgname,
 ','), '')
FROM pg_proc p
CROSS JOIN LATERAL regexp_matches(p.prosrc, 'SET CONSTRAINTS[^;]*;', 'gi')
 s(statement)
JOIN pg_trigger t ON t.tgdeferrable
JOIN pg_class c ON c.oid = t.tgrelid
 AND c.relnamespace = 'trading_ledger'::regnamespace
WHERE s.statement[1] ~ ('\mtrading\.' || t.tgname || '\M')
 AND s.statement[1] !~ ('\mtrading_ledger\.' || t.tgname || '\M');
"""

# Ledger tables other than trades whose rows are not tied to their trade's
# class, followed by whether an unofficial trade is refused in ordinary use.
CLASS_RULES = """
SELECT coalesce(string_agg(c.relname, ',' ORDER BY c.relname), '') || '|'
 || (SELECT count(*) FROM pg_trigger t
     WHERE t.tgrelid = 'trading_ledger.trades'::regclass
      AND t.tgname = 'official_only' AND t.tgenabled = 'O')
FROM pg_class c
WHERE c.relnamespace = 'trading_ledger'::regnamespace AND c.relkind = 'r'
 AND c.relname <> 'trades' AND NOT EXISTS (SELECT FROM pg_constraint k
  WHERE k.conrelid = c.oid AND k.contype = 'f' AND k.convalidated
   AND k.confrelid = 'trading_ledger.trades'::regclass
   AND pg_get_constraintdef(k.oid) = 'FOREIGN KEY (catalog_id, trade_id, official)'
    ' REFERENCES trading_ledger.trades(catalog_id, id, official)');
"""

NAMING_FUNCTIONS = """
SELECT p.oid::regprocedure::text FROM pg_proc p
WHERE p.prosrc ~ 'trading_ledger' ORDER BY 1;
"""

SCHEMA_ROLES = """
SELECT coalesce(string_agg(r.rolname, ',' ORDER BY r.rolname), '')
FROM pg_roles r, pg_namespace n
WHERE n.nspname = 'trading_ledger' AND r.oid <> n.nspowner AND NOT r.rolsuper
 AND r.rolname !~ '^pg_'
 AND (has_schema_privilege(r.oid, n.oid, 'USAGE')
  OR has_schema_privilege(r.oid, n.oid, 'CREATE'));
"""

# A copy of every official ledger row as a record that is not an official
# trade, in the same book and on the same instrument wherever the table allows
# a second trade there, with its own trade reference and booking fact, so that
# a read which missed the official names would return it. Row triggers and
# foreign keys are off for this transaction only, so the copies are planted
# without a booking. Only the trade's identity changes, and the identifiers of
# a unique key that does not include it.
PLANT_UNOFFICIAL_COPIES = """
BEGIN;
SET LOCAL session_replication_role = replica;
DO $$
DECLARE source record;
BEGIN
 FOR source IN
  SELECT c.oid::regclass::text AS relation,
   string_agg(quote_ident(a.attname), ',' ORDER BY a.attnum) AS names,
   string_agg(CASE
     WHEN a.attname = 'official' THEN 'false'
     WHEN a.attname = 'reference_number' THEN 'reference_number + 1000000000'
     WHEN a.atttypid = 'uuid'::regtype AND a.attname <> 'catalog_id'
      AND (a.attnum = k.attnum OR EXISTS (SELECT FROM pg_index i
       WHERE i.indrelid = c.oid AND i.indisunique AND k.attnum <> ALL(i.indkey)
        AND (a.attnum = ANY(i.indkey) OR EXISTS (SELECT FROM pg_depend d
         WHERE d.classid = 'pg_class'::regclass AND d.objid = i.indexrelid
          AND d.refclassid = 'pg_class'::regclass AND d.refobjid = c.oid
          AND d.refobjsubid = a.attnum))))
     THEN format('md5(%I::text || ''unofficial'')::uuid', a.attname)
     ELSE quote_ident(a.attname) END, ',' ORDER BY a.attnum) AS copies,
   bool_or(a.attname = 'official') AS classed
  FROM pg_class c
  JOIN pg_attribute k ON k.attrelid = c.oid AND k.attname =
   CASE c.relname WHEN 'trades' THEN 'id' ELSE 'trade_id' END
  JOIN pg_attribute a
   ON a.attrelid = c.oid AND a.attnum > 0 AND NOT a.attisdropped
  WHERE c.relnamespace = 'trading_ledger'::regnamespace AND c.relkind = 'r'
   OR c.oid IN ('trading.trade_references'::regclass,
    'trading.booking_facts'::regclass)
  GROUP BY c.oid
 LOOP
  EXECUTE format('INSERT INTO %s(%s) SELECT %s FROM %s%s', source.relation,
   source.names, source.copies, source.relation,
   CASE WHEN source.classed THEN ' WHERE official' ELSE '' END);
 END LOOP;
END$$;
COMMIT;
"""

# Restates every official view over all of its ledger table's rows ({0} empty)
# or over its official rows only ({0} a WHERE clause).
RESTATE_VIEWS = """
DO $$
DECLARE source record;
BEGIN
 FOR source IN
  SELECT c.relname, string_agg(quote_ident(a.attname), ',' ORDER BY a.attnum)
   AS names
  FROM pg_class c JOIN pg_attribute a ON a.attrelid = c.oid AND a.attnum > 0
   AND NOT a.attisdropped AND a.attname <> 'official'
  WHERE c.relnamespace = 'trading_ledger'::regnamespace AND c.relkind = 'r'
  GROUP BY c.relname
 LOOP
  EXECUTE format('CREATE OR REPLACE VIEW trading.%I WITH (security_invoker=true) '
   'AS SELECT %s FROM trading_ledger.%I {0}', source.relname, source.names,
   source.relname);
 END LOOP;
END$$;
"""


def passed(name: str) -> None:
    """Report one passed check."""
    print("PASS trade ledger: " + name, flush=True)


def ledger_counts(query: Query) -> dict[str, tuple[int, int]]:
    """Count each ledger table's official rows and all of its rows."""
    rows = query(
        " UNION ALL ".join(
            f"SELECT '{name}|' || count(*) FILTER (WHERE official) || '|' || count(*) "
            f"FROM trading_ledger.{name}"
            for name in LEDGER
        )
        + ";"
    )
    counts = {}
    for row in rows.splitlines():
        name, official, total = row.split("|")
        counts[name] = (int(official), int(total))
    return counts


def official_rows(query: Query) -> dict[str, str]:
    """Read every row under each existing trade table name, as its owner."""
    return {
        name: query(
            "SELECT coalesce(json_agg(to_jsonb(t) ORDER BY to_jsonb(t)::text), '[]')"
            f"::text FROM trading.{name} t;"
        )
        for name in LEDGER
    }


def plant_unofficial_copies(query: Query) -> set[str]:
    """Plant an unofficial copy of every ledger row; name the tables with rows.

    Raises:
        AssertionError: If a populated table did not exactly double, or its
            copies are not all unofficial.
    """
    before = ledger_counts(query)
    query(PLANT_UNOFFICIAL_COPIES)
    after = ledger_counts(query)
    for name, (official, total) in before.items():
        assert official == total, f"{name} already held unofficial rows"
        doubled = (official, 2 * official)
        assert after[name] == doubled, (name, before[name], after[name])
    return {name for name, (official, _) in before.items() if official}


def structure_checks(query: Query) -> None:
    """Check that only the official views read the ledger and nothing is unofficial.

    Raises:
        AssertionError: If the catalog or the application source departs from
            the boundary.
    """
    tables = query(
        "SELECT string_agg(relname, ',' ORDER BY relname) FROM pg_class "
        "WHERE relnamespace = 'trading_ledger'::regnamespace AND relkind = 'r';"
    )
    assert tables == ",".join(sorted(LEDGER)), tables
    inexact = query(INEXACT_VIEWS)
    assert inexact == "", "Not exactly its official rows: " + inexact
    passed(
        "each of the sixteen trade table names is a view of its ledger table's "
        "official rows, with the table's columns, owner and privileges"
    )
    readers = query(OTHER_READERS)
    assert readers == "", "Bound to a ledger table: " + readers
    naming = set(query(NAMING_FUNCTIONS).splitlines())
    assert naming == set(LEDGER_FUNCTIONS), naming ^ set(LEDGER_FUNCTIONS)
    misnamed = query(MISNAMED_CONSTRAINTS)
    assert misnamed == "", "Sets a ledger constraint by its former schema: " + misnamed
    roles = set(filter(None, query(SCHEMA_ROLES).split(",")))
    assert roles == LEDGER_ROLES, roles ^ LEDGER_ROLES
    for root in SOURCE_ROOTS:
        named = [
            str(path.relative_to(ROOT))
            for path in sorted((ROOT / root).rglob("*"))
            if path.is_file()
            and path.suffix in (".cs", ".ts", ".sql", ".json")
            and "trading_ledger" in path.read_text(errors="replace")
        ]
        assert not named, "Application source names the ledger: " + ", ".join(named)
    passed(
        "nothing else depends on a ledger table or its row type, no runtime role "
        "or application source can name one, and each function that names the "
        "ledger schema has a stated reason"
    )
    unclassed, refusing = query(CLASS_RULES).split("|")
    assert unclassed == "", "Rows not tied to their trade's class: " + unclassed
    assert refusing == "1", "The refusal of unofficial trades is not in force"
    refusal = "unofficial_trade_unsupported"
    try:
        query(
            "INSERT INTO trading_ledger.trades(catalog_id, id, official) "
            "VALUES (gen_random_uuid(), gen_random_uuid(), false);"
        )
    except RuntimeError as error:
        assert refusal in str(error), str(error)
    else:
        raise AssertionError("An unofficial trade was saved")
    passed(
        "every ledger row carries its trade's class, and a record that is not "
        "an official trade is refused"
    )


def run_preview_checks(url: str, query: Query) -> None:
    """Plant unofficial copies of a mixed portfolio; the Blotter must not change.

    Args:
        url: The owned preview's address.
        query: Runs SQL in the preview's database as its owner.

    The comparison is then shown to be able to fail: with the official views
    restated over every ledger row, the Blotter must read the copies, either
    returning them or refusing a copy it cannot price.

    Raises:
        AssertionError: If any read under an existing trade table name, or the
            Blotter's trades and totals, changes once the copies exist, or if
            a copy that reached the Blotter would have gone unnoticed.
    """
    from preview_client import PreviewClient
    from seed_preview_positions import BOOKS

    structure_checks(query)
    client = PreviewClient(url)
    client.bootstrap()
    client.call("profile", {"profile": "trader"})
    frame = next(
        f
        for f in client.call("workspace")["frames"]
        if f["at"].startswith("2020-12-18T16:00:00")
    )
    context = {
        "snapshotId": frame["id"],
        "convention": "trading_workspace_v1",
        "knowledgeMode": "current",
    }

    view = {
        "mode": "trades",
        "bookIds": list(BOOKS),
        "portfolioIds": [],
        "groupBy": [],
        "measures": [],
        "pivotConvention": None,
    }
    totals = {
        **view,
        "mode": "pivot",
        "groupBy": ["commodity"],
        "measures": ["tradeCount", "quantity"],
        "pivotConvention": "trading_blotter_totals_v1",
    }

    def blotter() -> tuple[list[dict], list[dict]]:
        body = {
            "context": context,
            "view": view,
            "bookingCatalog": "priced_contracts",
            "summaries": [totals],
        }
        read = client.call("trading/workspace", body)
        return read["blotter"]["holdings"], read["summaries"]

    trades, summaries = blotter()
    kinds = {row["instrumentType"] for row in trades}
    assert {"future", "financial_swap", "heat_rate", "ppa"} <= kinds, kinds
    assert summaries[0]["groups"], summaries
    rows = official_rows(query)
    populated = plant_unofficial_copies(query)
    expected = {
        "trades",
        "trade_instruments",
        "trade_revisions",
        "swap_trade_revisions",
        "ppa_trade_revisions",
        "gas_trade_revisions",
    }
    assert expected <= populated, expected - populated
    assert official_rows(query) == rows
    passed(
        f"unofficial copies of every row in {len(populated)} populated ledger "
        "tables are absent under the existing trade table names"
    )
    assert blotter() == (trades, summaries)
    exposed: object
    query(RESTATE_VIEWS.format(""))
    try:
        exposed = blotter()
    except AssertionError as refused:
        exposed = str(refused)
    finally:
        query(RESTATE_VIEWS.format("WHERE official"))
    assert exposed != (trades, summaries), "The Blotter cannot see a leaked copy"
    assert query(INEXACT_VIEWS) == ""
    assert blotter() == (trades, summaries)
    passed(
        f"the Blotter's {len(trades)} trades across {len(kinds)} products and their "
        "backend totals by commodity are unchanged by the unofficial copies, which "
        "it reads only while the official views are restated over every ledger row"
    )


def qualification() -> None:
    """Apply the migration over booked futures in an owned cluster and check it."""
    from check_reference_editing import main
    from preview_fixture import (
        catalogue_fixture,
        fixture,
        futures_brokers_sql,
        trade_booking,
        trading_fixture,
    )
    from seed_fixture_market import load_fixture
    from seed_session_closes import seed as seed_session_closes

    retained: dict = {}

    def book(query: Query) -> str:
        manifest = retained["manifest"]
        catalog, tenant, workspace = (
            manifest[key] for key in ("catalogId", "tenantId", "workspaceId")
        )
        frame = next(f for f in manifest["frames"] if f["at"].startswith("2020-12-18"))
        token = query(
            "SET SESSION AUTHORIZATION preview_authenticator;"
            "SELECT security.issue_context('https://preview.invalid','trader',"
            f"'human_interactive','{tenant}','{workspace}',NULL,'preview_runtime',120);"
        )
        operation = str(uuid4())
        parties = json.dumps(trade_booking())
        query(
            "BEGIN;SET LOCAL SESSION AUTHORIZATION preview_runtime;"
            f"SELECT security.use_context('{token}');"
            f"SELECT security.book_futures_with_brokers('{catalog}','{operation}',"
            f"'d1000000-0000-0000-0000-000000000001','{manifest['revisionId']}',"
            f"'future','{frame['curveContracts']['future'][0]}','{frame['at']}',NULL,"
            "1,3,'contract_lot_execution_pnl_v2',NULL,NULL,NULL,"
            f"'{parties}'::jsonb,'{futures_brokers_sql(parties)}'::jsonb);COMMIT;"
        )
        return operation

    def before(query: Query, migration: Path) -> None:
        if migration.name != MIGRATION:
            return
        reference, market, security, manifest = fixture(ROOT)
        load_fixture(query, reference, market, security, manifest)
        query(trading_fixture(manifest["catalogId"]))
        query(
            "SELECT security.initialize_operating_policies("
            f"'{manifest['tenantId']}','{manifest['workspaceId']}');"
        )
        query(catalogue_fixture(manifest, "https://preview.invalid"))
        seed_session_closes(query, manifest, working=(), input_markets=[])
        retained["manifest"] = manifest
        retained["operations"] = [book(query), book(query)]
        retained["rows"] = {
            name: query(
                "SELECT coalesce(json_agg(to_jsonb(t) ORDER BY to_jsonb(t)::text),"
                f" '[]')::text FROM trading.{name} t;"
            )
            for name in LEDGER
        }
        assert all(
            retained["rows"][name] != "[]"
            for name in ("trades", "trade_instruments", "trade_revisions")
        )

    def after(query: Query, _: dict) -> None:
        assert "rows" in retained, "The migration was not applied over booked trades"
        assert official_rows(query) == retained["rows"]
        counts = ledger_counts(query)
        assert all(official == total for official, total in counts.values()), counts
        passed(
            "the migration keeps every booked row, reads the same under its "
            "existing name and classes each as official"
        )
        structure_checks(query)
        highest = query("SELECT max(reference_number) FROM trading.trade_references;")
        populated = plant_unofficial_copies(query)
        assert {"trades", "trade_instruments", "trade_revisions"} <= populated
        assert official_rows(query) == retained["rows"]
        passed("unofficial copies are absent under the existing trade table names")
        operation = book(query)
        assert (
            query(
                "SELECT count(*) FROM trading.trades WHERE operation_id = ANY(ARRAY['"
                + "','".join([*retained["operations"], operation])
                + "']::uuid[]);"
            )
            == "3"
        )
        reference = query(
            "SELECT r.reference_number FROM trading.trade_references r "
            "JOIN trading.trades t ON (t.catalog_id, t.id) = (r.catalog_id, r.trade_id)"
            f" WHERE t.operation_id = '{operation}';"
        )
        assert int(reference) == int(highest) + 1, (reference, highest)
        assert ledger_counts(query)["trades"] == (3, 5)
        passed(
            "a booking beside unofficial copies is official and takes the next "
            "trade reference"
        )

    main(
        checks=after,
        before_migration=before,
        fixture_factory=lambda _: ("", "", "", retained.get("manifest", {})),
    )


if __name__ == "__main__":
    qualification()
