"""Reading a book's swaps together gives what reading each on its own gave (0586).

The functions as they were before the migration are kept as text and created
again inside transactions that are undone. In each case below, both answer for
every booked swap of an owned synthetic preview, and must agree:

- Terms: the booked terms of all swaps, the latest and every revision, the
  terms of the multi-month swaps, and the calendar terms of every side there is,
  seen or not.
- Schedules: the retained programs and their refusals, and which instruments
  the request may read at all. The set answer never adds one, and a set that
  holds unreadable instruments raises the refusal of the first.
- Settlement and commission states of each trade, and the trade rows the
  request sees. Each case also holds synthetic settlement and option records.

The cases change the time asked about, what the request may read, and what is
retained for a swap. A last check ends a permission while a read waits for a
table: the read must not answer from what it was allowed before the wait.
"""

from __future__ import annotations

import json
import time
from concurrent.futures import ThreadPoolExecutor
from typing import TYPE_CHECKING
from uuid import UUID, uuid4

from benchmark_large_book import booking, session, templates

if TYPE_CHECKING:
    from collections.abc import Callable
    from pathlib import Path

MIGRATION = "0586_large_swap_books.sql"
BEFORE = "public.synthetic_before_"
ACTOR = "c0000000-0000-0000-0000-000000000005"
SCOPE = "'b0000000-0000-0000-0000-000000000001','b1000000-0000-0000-0000-000000000001'"
# Each function's predecessor, in the order they are created: a later one may call an earlier one.
PREDECESSORS = (
    "security.side_calendar_policy_document(uuid,uuid)",
    "trading.swap_authoring_terms(uuid,jsonb)",
    "trading.scheduled_swap_terms(uuid,uuid,integer,uuid)",
    "trading.read_swap_revisions(uuid,uuid,boolean,uuid[],uuid[])",
    "security.read_instruments_side_programs(uuid,uuid[],uuid,timestamptz)",
    "security.execution_commission_state(uuid,uuid,integer)",
)
PROJECTION = "trading.swap_revision_projection"
# The one comparison whose answer is no rows.
NONE_ADDED = "set answer without a single one"
RULED = (
    "trading.execution_brokers",
    "settlement_data.execution_commission_determinations",
    "trading.futures_option_events",
    "trading.futures_option_references",
    "trading_ledger.futures_option_trade_revisions",
)


def book_trades(url: str, run_id: str, owned_root: Path) -> None:
    """Book the example's futures and swaps, and more swaps, some of which share a side."""
    requests = templates(url, run_id, owned_root)
    client = session(url, "trader")
    for kind, count in (("monthlySwap", 16), ("threeMonthSwap", 8)):
        for number in range(count):
            client.call(*booking(requests, kind, number))


def predecessors(query: Callable[[str], str]) -> str:
    """Return the statements that create the functions as they are now, under other names."""
    names = [signature.split("(")[0] for signature in PREDECESSORS]
    created = []
    for signature in PREDECESSORS:
        if signature.startswith("trading.read_swap_revisions"):
            view = query(f"SELECT pg_get_viewdef('{PROJECTION}'::regclass);")
            created.append(
                f"CREATE VIEW {PROJECTION} WITH(security_invoker=true) AS {view}"
            )
        created.append(
            query(f"SELECT pg_get_functiondef('{signature}'::regprocedure);") + ";"
        )
    text = "\n".join(created)
    for name in (*names, PROJECTION):
        text = text.replace(name + "(", BEFORE + name.split(".")[1] + "(")
        text = text.replace(name + " ", BEFORE + name.split(".")[1] + " ")
    owned = "".join(
        f"ALTER FUNCTION {BEFORE}{signature.split('.')[1]} OWNER TO openetrm_security_owner;"
        for signature in PREDECESSORS
    )
    return (
        text + owned + "GRANT SELECT ON ALL TABLES IN SCHEMA public TO preview_runtime;"
    )


HELPERS = """
-- The value of a query, or the refusal it raised.
CREATE FUNCTION public.synthetic_outcome(statement text) RETURNS text LANGUAGE plpgsql AS $$
DECLARE result text;code text;reason text;BEGIN
 EXECUTE statement INTO result;RETURN coalesce(result,'nothing');
EXCEPTION WHEN OTHERS THEN GET STACKED DIAGNOSTICS code=RETURNED_SQLSTATE,reason=MESSAGE_TEXT;RETURN 'refused '||code||' '||reason;END$$;
-- The rows of a trade table the request's visibility rule admits, read past the table's own row rules.
CREATE FUNCTION public.synthetic_admitted(relation text) RETURNS bigint LANGUAGE plpgsql SECURITY DEFINER AS $$
DECLARE admitted bigint;BEGIN
 EXECUTE format('SELECT count(*) FROM %s r WHERE security.trading_visible(r.catalog_id,r.publication_order,r.effective_at::timestamptz)',relation::regclass) INTO admitted;
 RETURN admitted;END$$;
ALTER FUNCTION public.synthetic_admitted(text) OWNER TO openetrm_security_owner;
-- The swaps read together: none where the request is refused, which the reads themselves compare.
CREATE FUNCTION public.synthetic_readable(catalog uuid,instruments uuid[],context uuid,as_of timestamptz) RETURNS TABLE(instrument_id uuid,members integer)
 LANGUAGE plpgsql SECURITY DEFINER AS $$BEGIN RETURN QUERY SELECT * FROM security.readable_swap_schedules(catalog,instruments,context,as_of);
EXCEPTION WHEN insufficient_privilege THEN RETURN;END$$;
ALTER FUNCTION public.synthetic_readable(uuid,uuid[],uuid,timestamptz) OWNER TO openetrm_security_owner;
GRANT EXECUTE ON ALL FUNCTIONS IN SCHEMA public TO preview_runtime;
-- Record a row of a table with only the given columns, past the table's own constraints.
CREATE FUNCTION public.synthetic_row(relation regclass,given jsonb) RETURNS void LANGUAGE plpgsql AS $$
DECLARE part record;BEGIN
 FOR part IN SELECT conname FROM pg_constraint WHERE conrelid=relation AND contype='c' LOOP
  EXECUTE format('ALTER TABLE %s DROP CONSTRAINT %I',relation,part.conname);END LOOP;
 FOR part IN SELECT attname FROM pg_attribute WHERE attrelid=relation AND attnum>0 AND attnotnull AND NOT attisdropped
   AND NOT EXISTS(SELECT 1 FROM pg_index i WHERE i.indrelid=relation AND i.indisprimary AND attnum=ANY(i.indkey)) LOOP
  EXECUTE format('ALTER TABLE %s ALTER COLUMN %I DROP NOT NULL',relation,part.attname);END LOOP;
 EXECUTE format('INSERT INTO %s SELECT * FROM jsonb_populate_record(NULL::%s,$1)',relation,relation) USING given;END$$;
SET LOCAL session_replication_role=replica;
-- One settlement record of each kind, each for a swap of its own, and option records the request knows, knows later and
-- sees later. Each option event books a future of its own.
SELECT public.synthetic_row(('settlement_data.'||k.relation)::regclass,jsonb_build_object('catalog_id',t.catalog_id,'trade_id',t.id,
  'publication_order',t.publication_order,'effective_at',t.effective_at,'id',gen_random_uuid(),'operation_id',gen_random_uuid(),'occurrence_id',gen_random_uuid(),
  'payment_id',gen_random_uuid(),'determination_id',gen_random_uuid(),'sequence',1,'ordinal',0,'amount',1,'evidence','{}','request','{}','outcome','{}'))
 FROM(VALUES(1,'swap_commands'),(2,'swap_occurrences'),(3,'swap_determinations'),(4,'swap_cash_payments'),(5,'swap_payment_allocations'))k(n,relation)
 JOIN(SELECT t.*,row_number() OVER(ORDER BY t.publication_order) AS n FROM trading.trades t
  WHERE EXISTS(SELECT 1 FROM trading_ledger.swap_trade_revisions r WHERE(r.catalog_id,r.trade_id)=(t.catalog_id,t.id)))t USING(n);
SELECT public.synthetic_row(o.relation::regclass,jsonb_build_object('catalog_id',o.catalog_id,'publication_order',o.publication_order,
  'effective_at',to_jsonb(o.at),'id',gen_random_uuid(),'trade_id',gen_random_uuid(),'instrument_id',gen_random_uuid(),'revision',1,'series_code','synthetic','official',true,
  'futures_trade_id',f.id))
 FROM(SELECT k.relation,e.catalog_id,p.publication_order,seen.at,row_number() OVER(PARTITION BY k.relation ORDER BY p.publication_order,seen.at) AS n
  FROM(VALUES('trading.futures_option_events'),('trading.futures_option_references'),('trading_ledger.futures_option_trade_revisions'))k(relation)
  CROSS JOIN(SELECT catalog_id,min(publication_order) AS first,max(publication_order) AS last FROM trading_ledger.trade_revisions GROUP BY catalog_id)e
  CROSS JOIN LATERAL(VALUES(e.first),(e.last))p(publication_order)
  CROSS JOIN(VALUES(timestamptz '2020-01-01 00:00Z'),(timestamptz '2020-12-17 00:00Z'),(timestamptz '2100-01-01 00:00Z'))seen(at))o
 JOIN(SELECT t.catalog_id,t.id,row_number() OVER(PARTITION BY t.catalog_id ORDER BY t.publication_order,t.id) AS n FROM trading.trades t
  WHERE EXISTS(SELECT 1 FROM trading_ledger.trade_revisions r WHERE(r.catalog_id,r.trade_id)=(t.catalog_id,t.id)))f USING(catalog_id,n);
SET LOCAL session_replication_role=origin;
CREATE TABLE public.synthetic_scope AS SELECT
 (SELECT array_agg(id ORDER BY id) FROM trading.sides) AS sides,
 (SELECT array_agg(DISTINCT m.side_id) FROM trading.instrument_side_schedules m JOIN trading.swap_instruments i ON(i.catalog_id,i.instrument_id)=(m.catalog_id,m.instrument_id)) AS swap_sides,
 (SELECT array_agg(DISTINCT instrument_id ORDER BY instrument_id) FROM trading_ledger.swap_trade_revisions) AS instruments,
 (SELECT array_agg(DISTINCT trade_id ORDER BY trade_id) FROM trading_ledger.swap_trade_revisions) AS swaps,
 (SELECT array_agg(trade_id ORDER BY trade_id) FROM(SELECT DISTINCT trade_id FROM trading.execution_brokers
  UNION SELECT DISTINCT trade_id FROM trading_ledger.trade_revisions)t) AS futures;
GRANT SELECT ON public.synthetic_scope TO preview_runtime;
"""


def compared(catalog: str, as_of: str) -> str:
    """Return one query of named pairs: what the predecessor and the current read answer."""
    scope = f"'{catalog}'"
    at = f"'{as_of}'"
    batch = "string_agg(to_jsonb(x)::text,'|' ORDER BY x.instrument_id,x.slot)"
    each = "SELECT string_agg(i.id||' '||public.synthetic_outcome(format({}, i.id)),'|' ORDER BY i.id) FROM public.synthetic_scope s,unnest(s.{}) i(id)"
    pairs = {}
    for name, latest in (
        ("latest terms", "true"),
        ("the terms of every revision", "false"),
    ):
        pairs[name] = tuple(
            f"SELECT public.synthetic_outcome($q$SELECT string_agg(x::text,'|') FROM {reader}({scope},NULL,{latest},ARRAY[]::uuid[],NULL) x$q$)"
            for reader in (
                BEFORE + "read_swap_revisions",
                "trading.read_swap_revisions",
            )
        )
    one_by_one = (
        "SELECT public.synthetic_outcome($q$SELECT string_agg({}(r.catalog_id,r.trade_id,r.revision,r.instrument_id)::text,'|' ORDER BY r.trade_id,r.revision) "
        "FROM trading.swap_trade_revisions r$q$)"
    )
    pairs["multi-month terms"] = tuple(
        one_by_one.format(reader)
        for reader in (BEFORE + "scheduled_swap_terms", "trading.scheduled_swap_terms")
    )
    # Every key is asked for twice, and answered once.
    pairs["multi-month terms together"] = (
        one_by_one.format(BEFORE + "scheduled_swap_terms"),
        (
            "SELECT public.synthetic_outcome($q$SELECT string_agg(t.scheduled_data::text,'|' ORDER BY t.trade_id,t.revision) FROM "
            "(SELECT array_agg(r.trade_id) AS trades,array_agg(r.revision) AS revisions,array_agg(r.instrument_id) AS instruments FROM trading.swap_trade_revisions r) k,"
            f"trading.scheduled_swap_terms_of({scope},k.trades||k.trades,k.revisions||k.revisions,k.instruments||k.instruments) t$q$)"
        ),
    )
    calendar = each.format(
        f"'SELECT {BEFORE}side_calendar_policy_document(''{catalog}'',%L)'", "sides"
    )
    pairs["calendar terms of a side"] = (
        calendar,
        each.format(
            f"'SELECT security.read_side_calendar_policy(''{catalog}'',%L)'", "sides"
        ),
    )
    pairs["calendar terms of every side"] = (
        calendar,
        (
            f"WITH p AS MATERIALIZED(SELECT * FROM security.side_calendar_policies({scope},(SELECT sides FROM public.synthetic_scope))) "
            "SELECT string_agg(i.id||' '||coalesce(p.policy::text,'nothing'),'|' ORDER BY i.id) FROM public.synthetic_scope s CROSS JOIN unnest(s.sides) i(id) LEFT JOIN p ON p.side_id=i.id"
        ),
    )
    # Swaps that share a schedule have its content once, on the first of their rows. The two reads return the swaps in
    # different orders, so that can be another swap's row; which row it is does not matter to a reader of the whole set.
    apart = batch.replace("to_jsonb(x)", "(to_jsonb(x)-'schedule')")
    carried = (
        "string_agg(c.v,'|' ORDER BY c.v) FROM(SELECT concat_ws(' ',x.schedule_id,count(x.schedule),"
        "min(x.ordinality) FILTER(WHERE x.schedule IS NOT NULL)=min(x.ordinality),min(x.schedule::text)) AS v"
    )
    for name, picked, rest in (
        ("retained programs", apart, "x"),
        (
            "schedules of the retained programs",
            carried,
            "WITH ORDINALITY x GROUP BY x.schedule_id) c",
        ),
    ):
        pairs[name] = tuple(
            f"SELECT public.synthetic_outcome(format('SELECT {picked.replace(chr(39), chr(39) * 2)} FROM {reader}(%L,%L,%L,%L) {rest}',{scope},s.instruments,current_setting('synthetic.context'),{at})) FROM public.synthetic_scope s"
            for reader in (
                BEFORE + "read_instruments_side_programs",
                "security.read_instruments_side_programs",
            )
        )
    pairs["retained programs of each swap"] = tuple(
        each.format(
            f"'SELECT {batch.replace(chr(39), chr(39) * 2)} FROM {reader}(''{catalog}'',ARRAY[%L]::uuid[],'''||current_setting('synthetic.context')||''',''{as_of}'') x'",
            "instruments",
        )
        for reader in (
            BEFORE + "read_instruments_side_programs",
            "security.read_instruments_side_programs",
        )
    )
    single = f"'SELECT count(*) FROM security.read_instrument_side_schedule_headers(''{catalog}'',%L,'''||current_setting('synthetic.context')||''',''{as_of}'')'"
    together = f"'SELECT members FROM security.require_instruments_side_schedules(''{catalog}'',ARRAY[%L]::uuid[],'''||current_setting('synthetic.context')||''',''{as_of}'')'"
    pairs["authority recheck"] = (
        each.format(single, "instruments"),
        each.format(together, "instruments"),
    )
    context = "current_setting('synthetic.context')::uuid"
    # The last of these asks about a day that is not the day of the request's context.
    for name, order, instant in (
        ("whole set from the first", "", at),
        ("whole set from the last", " DESC", at),
        ("whole set on another day", "", f"{at}::timestamptz+interval '1 day'"),
    ):
        chosen = f"(SELECT array_agg(i.id ORDER BY i.id{order}) FROM public.synthetic_scope s,unnest(s.instruments) i(id))"
        pairs[f"authority recheck of the {name}"] = (
            (
                f"SELECT public.synthetic_outcome($q$SELECT string_agg(h.members::text,',' ORDER BY u.n) FROM unnest({chosen}) WITH ORDINALITY u(id,n) "
                f"CROSS JOIN LATERAL(SELECT count(*) AS members FROM security.read_instrument_side_schedule_headers({scope},u.id,{context},{instant})) h$q$)"
            ),
            (
                f"SELECT public.synthetic_outcome($q$SELECT string_agg(r.members::text,',' ORDER BY r.ordinal) "
                f"FROM security.require_instruments_side_schedules({scope},{chosen},{context},{instant}) r$q$)"
            ),
        )
    pairs["settlement states"] = (
        each.format(f"'SELECT settlement_data.swap_state(''{catalog}'',%L)'", "swaps"),
        each.format(
            f"'SELECT state FROM settlement_data.swap_states(''{catalog}'',ARRAY[%L]::uuid[])'",
            "swaps",
        ),
    )
    pairs["commission states"] = (
        each.format(
            f"'SELECT {BEFORE}execution_commission_state(''{catalog}'',%L,1)'",
            "futures",
        ),
        (
            "SELECT string_agg(x.trade_id||' '||x.state::text,'|' ORDER BY x.trade_id) FROM public.synthetic_scope s,"
            f"security.execution_commission_states({scope},s.futures||s.futures,array_fill(1,ARRAY[2*cardinality(s.futures)])) x"
        ),
    )
    for table in RULED:
        pairs[f"visible rows of {table.split('.')[1]}"] = (
            f"SELECT public.synthetic_admitted('{table}')::text",
            f"SELECT count(*)::text FROM {table.replace('trading_ledger.', 'trading.')}",
        )
    # The set answer is compared one way only: an instrument it leaves out is read on its own.
    pairs[NONE_ADDED] = (
        "SELECT '0'",
        (
            f"SELECT count(*)::text FROM public.synthetic_scope s,public.synthetic_readable({scope},s.instruments,current_setting('synthetic.context')::uuid,{at}) r "
            f"WHERE public.synthetic_outcome(format({single},r.instrument_id))<>r.members::text"
        ),
    )
    rows = ",".join(
        f"jsonb_build_object('name','{name}','before',md5(b.v),'now',md5(n.v),'length',length(b.v),'empty',coalesce(b.v IN('0','nothing'),true),'detail',CASE WHEN b.v IS DISTINCT FROM n.v THEN left(b.v,300)||' <> '||left(n.v,300) END)"
        f" FROM (SELECT ({before}) AS v) b,(SELECT ({now}) AS v) n"
        for name, (before, now) in pairs.items()
    ).replace(",jsonb_build_object", " UNION ALL SELECT jsonb_build_object")
    counted = (
        f"(SELECT count(*) FROM public.synthetic_scope s,public.synthetic_readable({scope},s.instruments,"
        f"current_setting('synthetic.context')::uuid,{at}))"
    )
    return (
        f"SELECT jsonb_build_object('pairs',(SELECT jsonb_agg(p.v) FROM (SELECT {rows}) p(v)),"
        f"'together',{counted},'instruments',(SELECT cardinality(instruments) FROM public.synthetic_scope));"
    )


def admitted(catalog: str, as_of: str, known: str | None) -> str:
    """Return the statements that admit a trader's request at a business instant and knowledge time."""
    token = str(uuid4())
    cutoff = f"'{known}'" if known else "NULL"
    return (
        "INSERT INTO security.request_contexts(id,actor_id,tenant_id,workspace_id,runtime_login,expires_at) "
        f"VALUES('{token}','{ACTOR}',{SCOPE},'preview_runtime',clock_timestamp()+interval '2 minutes');"
        f"SET LOCAL SESSION AUTHORIZATION preview_runtime;SELECT FROM security.use_context('{token}');"
        f"SELECT set_config('synthetic.context',security.resolve_operation_context('{catalog}','{as_of[:10]}',{cutoff})::text,true);"
        f"SELECT security.use_market_context('{catalog}',current_setting('synthetic.context')::uuid);"
        f"SELECT security.use_trading_context('{catalog}','{as_of}');"
    )


def waits(query: Callable[[str], str], catalog: str, close: str) -> None:
    """A permission that ends while a read waits for a table is not honoured after the wait."""
    grants = f"principal_id='{ACTOR}'"
    ends = "clock_timestamp()+interval '3 seconds'"
    # The request takes this lock just before it reads, and the table is freed once the permission has ended after that.
    reading = 730849657

    def alone(permission: str) -> str:
        """End one right by itself, so that nothing else the request may read hides what it still answers."""
        role = str(uuid4())
        return (
            f"INSERT INTO security.roles VALUES('{role}','synthetic_reader','Synthetic reader');"
            f"DELETE FROM security.role_permissions WHERE permission='{permission}' AND role_id IN(SELECT role_id FROM security.role_grants WHERE {grants});"
            f"INSERT INTO security.role_permissions VALUES('{role}','{permission}');"
            f"INSERT INTO security.role_grants VALUES('{uuid4()}','{ACTOR}','{role}',{SCOPE},clock_timestamp()-interval '1 minute',{ends},false);"
        )

    physical = (
        "SET LOCAL session_replication_role=replica;"
        "UPDATE trading.instrument_side_schedules SET operating_side_id=side_id,swap_fixed_side_id=NULL,swap_floating_side_id=NULL,swap_whole_term_side_id=NULL "
        "WHERE instrument_id IN(SELECT instrument_id FROM trading.swap_instruments);SET LOCAL session_replication_role=origin;"
    )
    recheck = (
        "SELECT public.synthetic_outcome(format('SELECT count(*) FROM security.require_instruments_side_schedules(%L,%L,%L,%L)',"
        f"'{catalog}',s.instruments,current_setting('synthetic.context'),'{close}')) FROM public.synthetic_scope s;"
    )
    policies = f"SELECT count(*)>0 FROM public.synthetic_scope s,security.side_calendar_policies('{catalog}',s.swap_sides);"
    # A risk worker's request, whose claim on its job ends.
    worker = (
        "RESET SESSION AUTHORIZATION;CREATE ROLE synthetic_risk_worker LOGIN IN ROLE openetrm_risk_worker;"
        f"SELECT set_config('synthetic.claimed',({ends})::text,true);"
        "CREATE OR REPLACE FUNCTION risk.worker_read() RETURNS boolean LANGUAGE sql SECURITY DEFINER SET search_path=pg_catalog AS "
        "$$SELECT clock_timestamp()<current_setting('synthetic.claimed')::timestamptz$$;"
        "GRANT USAGE ON SCHEMA public TO synthetic_risk_worker;GRANT SELECT ON public.synthetic_scope TO synthetic_risk_worker;"
        "UPDATE security.request_contexts SET runtime_login='synthetic_risk_worker' WHERE backend_pid=pg_backend_pid() AND transaction_id=pg_current_xact_id_if_assigned();"
        "SET LOCAL SESSION AUTHORIZATION synthetic_risk_worker;"
    )
    trades = "security.has_permission('ReadTrades')"
    # Each case: what ends, the table the read waits for, how it is set to end before and after the request is admitted,
    # what the request may still do just before the read, the read, and its answer once that has ended.
    cases = (
        (
            "the right to read trades, before retained schedules are rechecked",
            "trading.instrument_schedule_compositions",
            alone("ReadTrades"),
            "",
            trades,
            recheck,
            "refused 42501 No current schedule read authority",
        ),
        (
            "the right to read trades, before calendar terms are read",
            "trading.side_schedule_publications",
            alone("ReadTrades"),
            "",
            trades,
            policies,
            "f",
        ),
        (
            "the right to read trades, while calendar terms are read",
            "market_data.revision_periods",
            alone("ReadTrades"),
            "",
            trades,
            policies,
            "f",
        ),
        (
            "the right to read physical trades, while calendar terms are read",
            "market_data.revision_periods",
            alone("ReadPhysical") + physical,
            "",
            "security.has_permission('ReadPhysical')",
            policies,
            "f",
        ),
        (
            "a risk worker's claim, before calendar terms are read",
            "trading.side_schedule_publications",
            "",
            worker,
            "risk.worker_read()",
            policies,
            "f",
        ),
    )
    for name, table, before, after, allowed, read, expected in cases:
        request = (
            f"BEGIN;{HELPERS}{before}{admitted(catalog, close, None)}{after}"
            f"SELECT pg_advisory_xact_lock({reading});SELECT {allowed};{read}ROLLBACK;"
        )
        with ThreadPoolExecutor(max_workers=1) as pool:
            # The request starts once the table is held.
            holding = pool.submit(
                query,
                f"BEGIN;LOCK TABLE {table} IN ACCESS EXCLUSIVE MODE;"
                "DO $$DECLARE until timestamptz=clock_timestamp()+interval '30 seconds';BEGIN "
                f"WHILE pg_try_advisory_lock({reading}) LOOP PERFORM pg_advisory_unlock({reading});"
                "IF clock_timestamp()>until THEN RAISE EXCEPTION 'The read did not start';END IF;PERFORM pg_sleep(0.05);END LOOP;END$$;"
                "SELECT pg_sleep(3.5);ROLLBACK;",
            )
            held = f"SELECT count(*) FROM pg_locks WHERE relation='{table}'::regclass AND mode='AccessExclusiveLock' AND granted;"
            until = time.monotonic() + 30
            while query(held) == "0":
                assert time.monotonic() < until and not holding.done(), name
                time.sleep(0.02)
            held_before, answer = query(request).splitlines()[-2:]
            holding.result()
        assert held_before == "t" and answer == expected, (name, held_before, answer)
        print(
            f"PASS large swap books: ending {name}, ends the read that waited",
            flush=True,
        )


def run_checks(
    query: Callable[[str], str],
    manifest: dict,
    before: str,
) -> None:
    """Compare both reads in every case; each case is undone."""
    catalog = str(UUID(manifest["catalogId"]))
    close = "2020-12-18T21:00:00Z"
    chosen = json.loads(
        query(
            "SELECT jsonb_agg(jsonb_build_array(m.instrument_id,m.schedule_id,m.side_id) ORDER BY m.instrument_id) FROM trading.instrument_side_schedules m "
            "JOIN trading.swap_instruments i ON(i.catalog_id,i.instrument_id)=(m.catalog_id,m.instrument_id) WHERE m.slot=0;"
        )
    )
    instrument, schedule, side = chosen[len(chosen) // 2]
    # A side of its own, of the first of the swaps that share their other side.
    sharing = query(
        "SELECT m.schedule_id FROM(SELECT schedule_id,(array_agg(instrument_id ORDER BY instrument_id))[1] AS first FROM trading.instrument_side_schedules "
        "GROUP BY schedule_id HAVING count(DISTINCT instrument_id)>1) s JOIN trading.instrument_side_schedules m ON m.instrument_id=s.first "
        "WHERE NOT EXISTS(SELECT 1 FROM trading.instrument_side_schedules o WHERE o.schedule_id=m.schedule_id AND o.instrument_id<>m.instrument_id) "
        "ORDER BY m.schedule_id LIMIT 1;"
    )
    source = query(
        f"SELECT reference_catalog_id FROM trading.side_calendar_bindings WHERE side_id='{side}' AND applicable LIMIT 1;"
    )
    middle = query(
        "SELECT to_json(percentile_disc(0.5) WITHIN GROUP(ORDER BY k.known_from))#>>'{}' FROM trading_ledger.swap_trade_revisions r "
        "JOIN trading.knowledge_receipts k ON(k.catalog_id,k.publication_order)=(r.catalog_id,r.publication_order);"
    )

    def unguarded(statement: str) -> str:
        """Change retained rows that their triggers keep from changing."""
        return f"SET LOCAL session_replication_role=replica;{statement};SET LOCAL session_replication_role=origin;"

    grants = f"principal_id='{ACTOR}'"
    roles = f"role_id IN(SELECT role_id FROM security.role_grants WHERE {grants})"
    hidden = (
        "INSERT INTO trading.side_schedule_authorities "
        "SELECT h.catalog_id,h.id,'reference',c.id,NULL,c.id FROM trading.side_schedules h,ref_data.catalogs c "
        "WHERE h.id IN({}) AND NOT EXISTS(SELECT 1 FROM security.reference_catalog_scopes s WHERE s.catalog_id=c.id) "
        "AND c.id=(SELECT min(o.id::text)::uuid FROM ref_data.catalogs o WHERE NOT EXISTS(SELECT 1 FROM security.reference_catalog_scopes s WHERE s.catalog_id=o.id))"
    )
    operating, operating_shared = (
        unguarded(
            f"UPDATE trading.instrument_side_schedules SET operating_side_id=side_id,swap_fixed_side_id=NULL,swap_floating_side_id=NULL,swap_whole_term_side_id=NULL WHERE schedule_id='{physical}'"
        )
        for physical in (schedule, sharing)
    )
    # History before the latest knowledge is archived. Only a request can read the cut that names it.
    cut = json.loads(
        query(
            f"BEGIN;{admitted(catalog, close, None)}SELECT row_to_json(i) FROM security.operation_read_inputs i;ROLLBACK;"
        ).splitlines()[-1]
    )
    archived = unguarded(
        f"INSERT INTO trading.history_boundaries VALUES('{catalog}','{uuid4()}','{cut['id']}','{cut['effective_on']}',"
        f"'{cut['known_at']}','{cut['system_id']}',{cut['timeline']})"
    )
    # Each case: what changes, the business instant, the knowledge time and how many swaps are read on their own; None is some.
    cases = {
        "an ordinary read": ("", close, None, 0),
        "an earlier business day": ("", "2020-12-16T21:00:00Z", None, None),
        "an earlier knowledge time": ("", close, middle, None),
        "an earlier knowledge time that is archived": (
            archived,
            close,
            middle,
            None,
        ),
        "a schedule with a source the request may not read": (
            unguarded(hidden.format(f"'{schedule}'")),
            close,
            None,
            None,
        ),
        "reference data withdrawn from the workspace": (
            f"DELETE FROM security.reference_catalog_scopes WHERE catalog_id='{source}';",
            close,
            None,
            None,
        ),
        "a side of a reference version the request may not see": (
            unguarded(
                f"UPDATE trading.sides SET reference_revision_id=gen_random_uuid() WHERE id='{side}'"
            ),
            close,
            None,
            0,
        ),
        "a side whose calendars were published after the read": (
            unguarded(
                f"UPDATE trading.side_calendar_bindings SET source_event_order=2147483647 WHERE side_id='{side}' AND applicable"
            ),
            close,
            None,
            None,
        ),
        "a schedule that was not published": (
            unguarded(
                f"DELETE FROM trading.side_schedule_publications WHERE schedule_id='{schedule}'"
            ),
            close,
            None,
            None,
        ),
        "a physical side": (operating, close, None, None),
        "a physical side of a swap that shares its other side": (
            operating_shared,
            close,
            None,
            1,
        ),
        "a physical side without the right to read it": (
            operating
            + f"DELETE FROM security.role_permissions WHERE {roles} AND permission='ReadPhysical';",
            close,
            None,
            None,
        ),
        "a swap without its composition": (
            unguarded(
                f"DELETE FROM trading.instrument_schedule_compositions WHERE instrument_id='{instrument}'",
            ),
            close,
            None,
            1,
        ),
        "a swap that has lost one side's schedule": (
            unguarded(
                f"DELETE FROM trading.instrument_side_schedules WHERE instrument_id='{instrument}' AND slot=1",
            ),
            close,
            None,
            1,
        ),
        "a schedule without its program": (
            unguarded(
                f"DELETE FROM trading.side_schedule_programs WHERE schedule_id='{schedule}'",
            ),
            close,
            None,
            0,
        ),
        # The first of the set lacks a side's schedule, and the last with a schedule of its own has a source that may not be read.
        "swaps refused for different reasons": (
            unguarded(
                "DELETE FROM trading.instrument_side_schedules m USING public.synthetic_scope s WHERE m.instrument_id=s.instruments[1] AND m.slot=1"
            )
            + unguarded(
                hidden.format(
                    "SELECT o.schedule_id FROM(SELECT m.schedule_id,min(m.instrument_id::text) AS instrument FROM trading.instrument_side_schedules m "
                    "JOIN trading.swap_instruments i ON(i.catalog_id,i.instrument_id)=(m.catalog_id,m.instrument_id) GROUP BY m.schedule_id "
                    "HAVING count(*)=1 ORDER BY instrument DESC LIMIT 1) o"
                )
            ),
            close,
            None,
            2,
        ),
        "a member that may no longer read trades": (
            f"DELETE FROM security.role_permissions WHERE {roles} AND permission='ReadTrades';",
            close,
            None,
            None,
        ),
        "a member that has lost its roles": (
            f"UPDATE security.role_grants SET revoked=true WHERE {grants};",
            close,
            None,
            None,
        ),
    }
    for name, (change, as_of, known, alone) in cases.items():
        # The change follows the request's admission: what it was recorded to hold must not outlast it.
        printed = query(
            f"BEGIN;{before}{HELPERS}{admitted(catalog, as_of, known)}RESET SESSION AUTHORIZATION;{change}"
            f"SET LOCAL SESSION AUTHORIZATION preview_runtime;{compared(catalog, as_of)}ROLLBACK;"
        )
        result = json.loads(printed.splitlines()[-1])
        different = [pair for pair in result["pairs"] if pair["before"] != pair["now"]]
        assert not different, (name, different)
        if name == "an ordinary read":
            empty = {pair["name"] for pair in result["pairs"] if pair["empty"]}
            assert empty == {NONE_ADDED}, empty
        total, read = result["instruments"], result["together"]
        assert read < total if alone is None else read == total - alone, (name, read)
        print(
            f"PASS large swap books: {name}: {len(result['pairs'])} reads agree, {read} of {total} swaps read together",
            flush=True,
        )
    waits(query, catalog, close)
