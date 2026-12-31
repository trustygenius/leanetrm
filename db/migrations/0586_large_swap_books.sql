-- module: core
-- A book's swaps are read together (D657). Reading a swap's retained schedules asked the same questions for every one of
-- its sides: whether the request may read trades, which publications its context knows, and which reference data, market
-- and calendar publications it may see. Those answers belong to the request and its context, not to the swap.
--
-- security.readable_swap_schedules asks each question once for a set of booked swaps and names those the request may read.
-- It only ever answers yes: any other instrument is read on its own, by the same functions as before, which decide it and
-- name its refusal. The batch read of retained programs and the recheck made after they are decoded both start from it.
-- Settlement state, a side's calendar terms, a multi-month swap's terms and the commissions of a trade are likewise read
-- for all the trades asked for. The row rules of five commission and option tables ask each question once for a read.
--
-- A set of visible publications is compared as one hashed set, never joined: PostgreSQL cannot count the rows a function
-- returns, and with an estimate of one row it searches the whole set again for every trade.
--
-- The new indexes serve lookups that scanned every booked instrument, revision or settlement record for one trade.
-- Current consumers: the trade list, risk and the daily close of swaps, and the publication recheck of a retained read.
--
-- Saving a swap also looks up its own staged side in the table of every side. The lookup only reads, so it is declared
-- STABLE: PostgreSQL then asks it once and uses the table's key, instead of asking it again for every side there is.
BEGIN;
SET LOCAL search_path=pg_catalog;
SET LOCAL lock_timeout='5s';
SELECT 1 FROM security.epoch WHERE id=true FOR UPDATE;
SELECT pg_advisory_xact_lock(730849102);

-- The functions this migration changes, and those whose rules it applies to a set, are exactly those it was written against.
DO $guard$
DECLARE spec record;
BEGIN
 FOR spec IN SELECT * FROM(VALUES
  ('security.read_instruments_side_programs(uuid,uuid[],uuid,timestamptz)','1a2c57687cf06bfe9fee3aedda5e422e',true,'v','{search_path=pg_catalog}','{openetrm_security_owner=X/openetrm_security_owner,openetrm_runtime=X/openetrm_security_owner}'),
  ('security.side_calendar_policy_document(uuid,uuid)','d9645c1f563e4e169b5182683192a265',false,'s','{search_path=pg_catalog}','{openetrm_security_owner=X/openetrm_security_owner,openetrm_runtime=X/openetrm_security_owner,openetrm_risk_worker=X/openetrm_security_owner}'),
  ('security.read_instrument_side_programs(uuid,uuid,uuid,timestamptz)','566eb1a0823d4fa8d4c715272e9db115',true,'v','{search_path=pg_catalog}','{openetrm_security_owner=X/openetrm_security_owner,openetrm_runtime=X/openetrm_security_owner,openetrm_risk_worker=X/openetrm_security_owner}'),
  ('security.read_instrument_side_schedule_headers(uuid,uuid,uuid,timestamptz)','2ca9285a73a960a11c69b7a2900b00ba',true,'v','{search_path=pg_catalog,jit=off}','{openetrm_security_owner=X/openetrm_security_owner,openetrm_runtime=X/openetrm_security_owner,openetrm_risk_worker=X/openetrm_security_owner}'),
  ('security.require_side_schedule_read(uuid,uuid,uuid,uuid,timestamptz)','2cf643a32008c075a1d7a4a5958aeddb',true,'v','{search_path=pg_catalog,jit=off}','{openetrm_security_owner=X/openetrm_security_owner}'),
  ('security.ppa_visible_at(uuid,integer,timestamptz,uuid,timestamptz)','7fbe5f55dd6c14a3b69dfe18d0456b9a',true,'v','{search_path=pg_catalog}','{openetrm_security_owner=X/openetrm_security_owner}'),
  ('security.trading_visible(uuid,integer,timestamptz)','42151f2ec53b64d62f284c185507fca9',true,'v','{search_path=pg_catalog}','{openetrm_security_owner=X/openetrm_security_owner,openetrm_runtime=X/openetrm_security_owner,openetrm_risk_worker=X/openetrm_security_owner}'),
  ('security.side_calendar_visible(uuid,uuid)','12bc5da35b5e17a68ff90fcaaaaaa1bc',true,'v','{search_path=pg_catalog}','{openetrm_security_owner=X/openetrm_security_owner,openetrm_runtime=X/openetrm_security_owner,openetrm_risk_worker=X/openetrm_security_owner}'),
  ('settlement_data.swap_state(uuid,uuid)','3fc904436ae0c31db537f3dba7e37fc9',true,'v','{search_path=pg_catalog}','{openetrm_security_owner=X/openetrm_security_owner,openetrm_runtime=X/openetrm_security_owner,openetrm_risk_worker=X/openetrm_security_owner}'),
  ('settlement_data.swap_determination_state(uuid,uuid)','76f3e163849c04dde007a742875725fc',true,'v','{search_path=pg_catalog}','{openetrm_security_owner=X/openetrm_security_owner}'),
  ('trading.read_swap_revisions(uuid,uuid,boolean,uuid[],uuid[])','cd0f9ea6202ea5d2dab0cff61aa20d4d',false,'s','{search_path=pg_catalog,jit=off,join_collapse_limit=1}','{openetrm_security_owner=X/openetrm_security_owner,openetrm_runtime=X/openetrm_security_owner,openetrm_risk_worker=X/openetrm_security_owner}'),
  ('trading.swap_revision_terms(uuid,uuid,integer)','9ca80ca53889ae34b168bd5e7b2ef68f',false,'s','{search_path=pg_catalog}','{openetrm_security_owner=X/openetrm_security_owner,openetrm_runtime=X/openetrm_security_owner,openetrm_risk_worker=X/openetrm_security_owner}'),
  ('trading.swap_authoring_terms(uuid,jsonb)','c045d24317b594f7ee8d3c17ddc5698e',false,'s','{search_path=pg_catalog}','{openetrm_security_owner=X/openetrm_security_owner,openetrm_runtime=X/openetrm_security_owner,openetrm_risk_worker=X/openetrm_security_owner}'),
  ('security.execution_commission_state(uuid,uuid,integer)','6fbb89a1e30ad00d972fd91f30be9684',false,'v','{search_path=pg_catalog}','{openetrm_security_owner=X/openetrm_security_owner,openetrm_runtime=X/openetrm_security_owner}'),
  ('security.side_schedule_visible(uuid,uuid)','a2a931de10c385159d89a8e95ff666c1',true,'v','{search_path=pg_catalog}','{openetrm_security_owner=X/openetrm_security_owner,openetrm_runtime=X/openetrm_security_owner,openetrm_risk_worker=X/openetrm_security_owner}'),
  ('security.side_calendar_proofs_visible(uuid,uuid,uuid)','c3db841049aa47aa60cfe2298a749b63',true,'v','{search_path=pg_catalog}','{openetrm_security_owner=X/openetrm_security_owner}'),
  ('security.side_calendar_cutoff(uuid,uuid)','ccabcf9cb016989d0676f9ee81fad73a',true,'v','{search_path=pg_catalog}','{openetrm_security_owner=X/openetrm_security_owner}'),
  ('security.require_side_schedule_read_scope(uuid,uuid,timestamptz)','99d2976cf2e343e43872d1dcb20df6d7',true,'v','{search_path=pg_catalog}','{openetrm_security_owner=X/openetrm_security_owner}'),
  ('security.visible_trading_publications()','79c9332f4f751634a4afaad9c3e4a90a',true,'v','{search_path=pg_catalog}','{openetrm_security_owner=X/openetrm_security_owner,openetrm_runtime=X/openetrm_security_owner,openetrm_risk_worker=X/openetrm_security_owner}'),
  ('security.reference_version_visible(uuid,uuid)','56c40884c3531e4b2d5d8e5a9ae9474e',true,'v','{search_path=pg_catalog,plan_cache_mode=force_generic_plan}','{openetrm_security_owner=X/openetrm_security_owner,openetrm_runtime=X/openetrm_security_owner,openetrm_risk_worker=X/openetrm_security_owner}'),
  ('security.staged_economic_side(uuid,uuid,integer)','4052cd048de9432e3dd401a1a1b61345',true,'v','{search_path=pg_catalog}','{openetrm_security_owner=X/openetrm_security_owner}')
 )v(signature,source_hash,definer,volatility,settings,privileges) LOOP
  PERFORM 1 FROM pg_proc p WHERE p.oid=to_regprocedure(spec.signature) AND md5(p.prosrc)=spec.source_hash
   AND p.proowner='openetrm_security_owner'::regrole AND p.prosecdef=spec.definer AND p.provolatile=spec.volatility::"char"
   AND p.proconfig=spec.settings::text[] AND p.proacl=spec.privileges::aclitem[];
  IF NOT FOUND THEN RAISE EXCEPTION 'large_swap_books: unexpected helper %',spec.signature USING ERRCODE='55000';END IF;
 END LOOP;
 IF(SELECT array_agg(p.polname||' '||p.polpermissive||' '||pg_get_expr(p.polqual,p.polrelid) ORDER BY p.polname)
   FROM pg_policy p WHERE p.polrelid='trading.side_calendar_bindings'::regclass)
  IS DISTINCT FROM ARRAY['internal_content true true','scoped_read true true','temporal_read false security.side_calendar_visible(catalog_id, side_id)']
 THEN RAISE EXCEPTION 'large_swap_books: unexpected calendar row rules' USING ERRCODE='55000';END IF;
END$guard$;

ALTER FUNCTION security.staged_economic_side(uuid,uuid,integer) STABLE;

CREATE INDEX instrument_side_schedules_by_schedule ON trading.instrument_side_schedules(catalog_id,schedule_id);
CREATE INDEX swap_trade_revisions_by_instrument ON trading_ledger.swap_trade_revisions(catalog_id,instrument_id);
CREATE INDEX swap_commands_by_trade ON settlement_data.swap_commands(catalog_id,trade_id);
CREATE INDEX swap_determinations_by_trade ON settlement_data.swap_determinations(catalog_id,trade_id);
CREATE INDEX swap_payment_allocations_by_trade ON settlement_data.swap_payment_allocations(catalog_id,trade_id);

-- Of the instruments given, the booked swaps whose two retained schedules security.require_side_schedule_read would allow
-- at an explicit context, each with its number of sides. Each rule is that function's, asked once for each distinct
-- publication cut, catalog and set of calendar publications rather than once for every side.
CREATE FUNCTION security.readable_swap_schedules(catalog uuid,instruments uuid[],context uuid,as_of timestamptz)
RETURNS TABLE(instrument_id uuid,members integer)
LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog SET jit=off AS $$
DECLARE known_through integer;known_at timestamptz;
BEGIN
 PERFORM security.require_side_schedule_read_scope(catalog,context,as_of);
 SELECT i.trading_prefix,i.known_at INTO known_through,known_at FROM security.operation_read_inputs i
  WHERE(i.catalog_id,i.id,i.effective_on)=(catalog,context,(as_of AT TIME ZONE 'UTC')::date);
 IF NOT FOUND THEN RETURN;END IF;
 RETURN QUERY
 WITH visible AS MATERIALIZED(
   -- security.ppa_visible_at, for the instrument and for a revision of a trade that holds it.
   SELECT w.instrument_id AS id FROM trading.swap_instruments w
    JOIN trading.instruments i ON(i.catalog_id,i.id)=(w.catalog_id,w.instrument_id)
    JOIN trading.knowledge_receipts k ON(k.catalog_id,k.publication_order)=(i.catalog_id,i.publication_order)
    WHERE w.catalog_id=catalog AND w.instrument_id=ANY(instruments)
     AND k.publication_order<=known_through AND k.known_from<=known_at AND i.effective_at<=as_of
     AND EXISTS(SELECT 1 FROM trading.instrument_schedule_compositions c WHERE(c.catalog_id,c.instrument_id)=(w.catalog_id,w.instrument_id))
     AND EXISTS(SELECT 1 FROM trading.swap_trade_revisions r
      JOIN trading.knowledge_receipts t ON(t.catalog_id,t.publication_order)=(r.catalog_id,r.publication_order)
      WHERE(r.catalog_id,r.instrument_id)=(w.catalog_id,w.instrument_id)
       AND t.publication_order<=known_through AND t.known_from<=known_at AND r.effective_at<=as_of)),
  member AS MATERIALIZED(
   SELECT m.instrument_id AS id,m.schedule_id,s.reference_catalog_id,
    m.operating_side_id IS NULL AND EXISTS(SELECT 1 FROM trading.side_schedule_publications p WHERE(p.catalog_id,p.schedule_id)=(m.catalog_id,m.schedule_id)) AS complete,
    (SELECT array_agg(DISTINCT ROW(b.source_catalog_id,b.source_event_order,b.reference_catalog_id,b.reference_revision_id)::text)
     FROM trading.side_calendar_bindings b WHERE(b.catalog_id,b.side_id)=(h.catalog_id,h.side_id) AND b.applicable) AS calendars
   FROM visible v JOIN trading.instrument_side_schedules m ON(m.catalog_id,m.instrument_id)=(catalog,v.id)
   JOIN trading.side_schedules h ON(h.catalog_id,h.id)=(m.catalog_id,m.schedule_id)
   JOIN trading.sides s ON(s.catalog_id,s.id)=(h.catalog_id,h.side_id)),
  source AS MATERIALIZED(
   SELECT m.schedule_id,'reference' AS kind,m.reference_catalog_id AS id FROM member m
   UNION SELECT a.schedule_id,a.kind,a.authority_catalog_id FROM trading.side_schedule_authorities a
    WHERE a.catalog_id=catalog AND a.schedule_id IN(SELECT m.schedule_id FROM member m)),
  denied AS MATERIALIZED(
   SELECT d.kind,d.id FROM(SELECT DISTINCT s.kind,s.id FROM source s)d
    WHERE CASE d.kind WHEN 'reference' THEN security.reference_access(d.id,'ReadMarketData') ELSE security.market_access(d.id,'ReadMarketData') END IS NOT TRUE),
  -- Schedules with the same calendar publications have one answer.
  calendared AS MATERIALIZED(
   SELECT c.calendars FROM(SELECT m.calendars,(array_agg(m.schedule_id))[1] AS schedule FROM member m GROUP BY m.calendars)c
    WHERE security.side_calendar_proofs_visible(catalog,c.schedule,context))
 SELECT m.id,count(*)::integer FROM member m GROUP BY m.id
  HAVING count(*)=2 AND bool_and(m.complete
   AND EXISTS(SELECT 1 FROM calendared c WHERE c.calendars IS NOT DISTINCT FROM m.calendars)
   AND NOT EXISTS(SELECT 1 FROM source s JOIN denied d USING(kind,id) WHERE s.schedule_id=m.schedule_id));
 -- Waiting for a relation lock must not carry the first check past the end of a permission.
 PERFORM security.require_side_schedule_read_scope(catalog,context,as_of);
END$$;
ALTER FUNCTION security.readable_swap_schedules(uuid,uuid[],uuid,timestamptz) OWNER TO openetrm_security_owner;
REVOKE ALL ON FUNCTION security.readable_swap_schedules(uuid,uuid[],uuid,timestamptz) FROM PUBLIC;

-- The number of retained sides of each instrument, in the order given, after checking that the request may read them all.
-- The first it may not read raises the refusal of security.read_instrument_side_schedule_headers.
CREATE FUNCTION security.require_instruments_side_schedules(catalog uuid,instruments uuid[],context uuid,as_of timestamptz)
RETURNS TABLE(ordinal bigint,members bigint)
LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog AS $$
DECLARE counts bigint[];single record;
BEGIN
 WITH readable AS MATERIALIZED(SELECT * FROM security.readable_swap_schedules(catalog,instruments,context,as_of))
 SELECT array_agg(r.members ORDER BY u.n) INTO counts FROM unnest(instruments) WITH ORDINALITY u(id,n) LEFT JOIN readable r ON r.instrument_id=u.id;
 FOR single IN SELECT u.id,u.n FROM unnest(instruments) WITH ORDINALITY u(id,n) WHERE counts[u.n] IS NULL ORDER BY u.n LOOP
  counts[single.n]=(SELECT count(*) FROM security.read_instrument_side_schedule_headers(catalog,single.id,context,as_of));
 END LOOP;
 RETURN QUERY SELECT c.n,c.members FROM unnest(counts) WITH ORDINALITY c(members,n) ORDER BY c.n;
END$$;
ALTER FUNCTION security.require_instruments_side_schedules(uuid,uuid[],uuid,timestamptz) OWNER TO openetrm_security_owner;
REVOKE ALL ON FUNCTION security.require_instruments_side_schedules(uuid,uuid[],uuid,timestamptz) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION security.require_instruments_side_schedules(uuid,uuid[],uuid,timestamptz) TO openetrm_runtime,openetrm_risk_worker;

-- The batch read answers the readable swaps with one query and reads every other instrument as it did.
-- The readable swaps come first, so the row that carries a shared schedule can belong to another instrument than before.
DO $patch$DECLARE source text;item record;BEGIN
 source:=pg_get_functiondef('security.read_instruments_side_programs(uuid,uuid[],uuid,timestamptz)'::regprocedure);
 FOR item IN SELECT * FROM(VALUES
  ('DECLARE selected uuid;','DECLARE together uuid[];selected uuid;'),
  (' FOREACH selected IN ARRAY instruments LOOP',$new$ -- The booked swaps the request may read, with every program present and supported.
 together=ARRAY(SELECT r.instrument_id FROM security.readable_swap_schedules(catalog,instruments,context,as_of) r
  WHERE NOT EXISTS(SELECT 1 FROM trading.instrument_side_schedules m LEFT JOIN trading.side_schedule_programs p ON(p.catalog_id,p.schedule_id)=(m.catalog_id,m.schedule_id)
   WHERE(m.catalog_id,m.instrument_id)=(catalog,r.instrument_id) AND p.version IS DISTINCT FROM 'booked_side_program_v2'));
 IF cardinality(together)<>0 THEN
  PERFORM security.require_trading_history(catalog,context);
  RETURN QUERY SELECT m.instrument_id,NULL::text,m.side_id,m.schedule_id,m.slot,p.version,p.content,encode(p.content_hash,'hex'),
    encode(h.content_hash,'hex'),s.family,s.economic_identity,s.pricing_binding_identity,h.schema_version,h.generator_version,
    CASE WHEN row_number() OVER(PARTITION BY m.schedule_id ORDER BY m.instrument_id,m.slot)=1
      AND greatest(h.row_count,h.edge_count,h.binding_count,h.root_count,h.port_count,h.grid_count)<=1024
     THEN trading.side_schedule_content(catalog,m.schedule_id) END
   FROM trading.instrument_side_schedules m JOIN trading.side_schedule_programs p ON(p.catalog_id,p.schedule_id)=(m.catalog_id,m.schedule_id)
   JOIN trading.side_schedules h ON(h.catalog_id,h.id)=(p.catalog_id,p.schedule_id)
   JOIN trading.sides s ON(s.catalog_id,s.id)=(h.catalog_id,h.side_id)
   WHERE m.catalog_id=catalog AND m.instrument_id=ANY(together) ORDER BY m.instrument_id,m.slot;
  emitted=ARRAY(SELECT DISTINCT m.schedule_id FROM trading.instrument_side_schedules m WHERE m.catalog_id=catalog AND m.instrument_id=ANY(together));
 END IF;
 FOREACH selected IN ARRAY instruments LOOP
  CONTINUE WHEN selected=ANY(together);$new$)
 )v(old,new) LOOP
  IF cardinality(string_to_array(source,item.old))<>2 THEN RAISE EXCEPTION 'large_swap_books: unexpected batch read' USING ERRCODE='55000';END IF;
  source:=replace(source,item.old,item.new);
 END LOOP;
 EXECUTE source;
END$patch$;
-- Queued risk reads its book's swaps the same way.
GRANT EXECUTE ON FUNCTION security.read_instruments_side_programs(uuid,uuid[],uuid,timestamptz) TO openetrm_risk_worker;

-- The settlement state of each trade given. A trade the request sees that has no settlement record at all has the empty
-- state; any other is read, or refused, by settlement_data.swap_state.
CREATE FUNCTION settlement_data.swap_states(catalog uuid,trades uuid[]) RETURNS TABLE(trade_id uuid,state jsonb)
LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog SET jit=off AS $$
DECLARE as_of timestamptz=security.request_trading_as_of();
BEGIN
 PERFORM settlement_data.require_swap_authority(catalog,false);
 RETURN QUERY WITH empty AS MATERIALIZED(
   -- IS TRUE keeps the visible publications one hashed set. As a join they can be searched again for every trade.
   SELECT DISTINCT r.trade_id AS id FROM trading.swap_trade_revisions r
    WHERE r.catalog_id=swap_states.catalog AND r.trade_id=ANY(trades) AND r.effective_at<=as_of
     AND((r.catalog_id,r.publication_order)IN(SELECT v.catalog,v.ordinal FROM security.visible_trading_publications() v(catalog,ordinal)))IS TRUE
     AND NOT EXISTS(SELECT 1 FROM settlement_data.swap_commands x WHERE(x.catalog_id,x.trade_id)=(r.catalog_id,r.trade_id))
     AND NOT EXISTS(SELECT 1 FROM settlement_data.swap_occurrences x WHERE(x.catalog_id,x.trade_id)=(r.catalog_id,r.trade_id))
     AND NOT EXISTS(SELECT 1 FROM settlement_data.swap_determinations x WHERE(x.catalog_id,x.trade_id)=(r.catalog_id,r.trade_id))
     AND NOT EXISTS(SELECT 1 FROM settlement_data.swap_cash_payments x WHERE(x.catalog_id,x.trade_id)=(r.catalog_id,r.trade_id))
     AND NOT EXISTS(SELECT 1 FROM settlement_data.swap_payment_allocations x WHERE(x.catalog_id,x.trade_id)=(r.catalog_id,r.trade_id)))
  SELECT t.id,CASE WHEN e.id IS NOT NULL THEN '{"version":0,"occurrences":[],"determinations":[],"payments":[],"allocations":[]}'::jsonb
    ELSE settlement_data.swap_state(swap_states.catalog,t.id) END
   FROM unnest(trades) WITH ORDINALITY t(id,n) LEFT JOIN empty e ON e.id=t.id ORDER BY t.n;
 PERFORM settlement_data.require_swap_authority(catalog,false);
END$$;
ALTER FUNCTION settlement_data.swap_states(uuid,uuid[]) OWNER TO openetrm_security_owner;
REVOKE ALL ON FUNCTION settlement_data.swap_states(uuid,uuid[]) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION settlement_data.swap_states(uuid,uuid[]) TO openetrm_runtime,openetrm_risk_worker;

-- A side's three calendar bindings are seen together or not at all, so a reader's side is checked once, not once a row.
CREATE FUNCTION security.read_side_calendar_policy(catalog uuid,side uuid) RETURNS jsonb
LANGUAGE sql VOLATILE SECURITY DEFINER SET search_path=pg_catalog AS $$
 SELECT CASE WHEN security.side_calendar_visible(catalog,side) THEN security.side_calendar_policy_document(catalog,side) END
$$;
ALTER FUNCTION security.read_side_calendar_policy(uuid,uuid) OWNER TO openetrm_security_owner;
REVOKE ALL ON FUNCTION security.read_side_calendar_policy(uuid,uuid) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION security.read_side_calendar_policy(uuid,uuid) TO openetrm_runtime,openetrm_risk_worker;
CREATE OR REPLACE FUNCTION security.side_calendar_policy_document(catalog uuid,side uuid) RETURNS jsonb
LANGUAGE sql STABLE SET search_path=pg_catalog AS $$
 SELECT CASE WHEN row_security_active('trading.side_calendar_bindings') AND NOT pg_has_role(current_user,'openetrm_security_owner','USAGE')
  THEN security.read_side_calendar_policy(catalog,side)
  ELSE(SELECT jsonb_build_object('implementation','side_calendar_policy_v1')||jsonb_object_agg(lower(b.purpose),
   jsonb_build_object('applicable',b.applicable,'calendar',CASE WHEN b.applicable THEN
    jsonb_build_object('revision',jsonb_build_object('catalogId',b.reference_catalog_id,'revisionId',b.reference_revision_id),'code',b.calendar_code) END))
   FROM trading.side_calendar_bindings b WHERE(b.catalog_id,b.side_id)=(catalog,side) HAVING count(*)=3) END
$$;

-- The retained calendar terms of each side given that the request may see, by the rules of security.side_calendar_visible.
-- A side with no row here has no visible terms.
CREATE FUNCTION security.side_calendar_policies(catalog uuid,sides uuid[]) RETURNS TABLE(side_id uuid,policy jsonb)
LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog SET jit=off AS $$
DECLARE as_of timestamptz=security.request_trading_as_of();worker boolean=pg_has_role(session_user,'openetrm_risk_worker','MEMBER');
 seen uuid[];policies jsonb[];operated boolean[];
BEGIN
 IF security.trading_access(catalog,'ReadTrades') IS NOT TRUE OR worker AND risk.worker_read() IS NOT TRUE THEN RETURN;END IF;
 WITH held AS MATERIALIZED(
   SELECT h.id AS schedule_id,h.side_id AS side,s.reference_catalog_id,s.reference_revision_id,
    EXISTS(SELECT 1 FROM trading.instrument_side_schedules m WHERE(m.catalog_id,m.schedule_id)=(h.catalog_id,h.id) AND m.operating_side_id IS NOT NULL) AS physical,
    (SELECT array_agg(DISTINCT ROW(b.source_catalog_id,b.source_event_order,b.reference_catalog_id,b.reference_revision_id)::text)
     FROM trading.side_calendar_bindings b WHERE(b.catalog_id,b.side_id)=(h.catalog_id,h.side_id) AND b.applicable) AS calendars
   FROM trading.side_schedules h JOIN trading.sides s ON(s.catalog_id,s.id)=(h.catalog_id,h.side_id)
   WHERE h.catalog_id=side_calendar_policies.catalog AND h.side_id=ANY(sides)
    AND EXISTS(SELECT 1 FROM trading.side_schedule_publications p WHERE(p.catalog_id,p.schedule_id)=(h.catalog_id,h.id))
    AND EXISTS(SELECT 1 FROM trading.instrument_side_schedules m JOIN trading.instruments i ON(i.catalog_id,i.id)=(m.catalog_id,m.instrument_id)
     WHERE(m.catalog_id,m.schedule_id)=(h.catalog_id,h.id) AND i.effective_at<=as_of
      AND((i.catalog_id,i.publication_order)IN(SELECT v.catalog,v.ordinal FROM security.visible_trading_publications() v(catalog,ordinal)))IS TRUE)),
  denied AS MATERIALIZED(
   SELECT d.kind,d.id FROM(SELECT DISTINCT a.kind,a.authority_catalog_id AS id FROM trading.side_schedule_authorities a
     WHERE a.catalog_id=side_calendar_policies.catalog AND a.schedule_id IN(SELECT h.schedule_id FROM held h))d
    WHERE CASE d.kind WHEN 'reference' THEN security.reference_access(d.id,'ReadMarketData') ELSE security.market_access(d.id,'ReadMarketData') END IS NOT TRUE),
  reference AS MATERIALIZED(
   SELECT r.catalog_id,r.revision_id FROM(SELECT DISTINCT h.reference_catalog_id AS catalog_id,h.reference_revision_id AS revision_id FROM held h)r
    WHERE security.reference_version_visible(r.catalog_id,r.revision_id)),
  calendared AS MATERIALIZED(
   SELECT c.calendars FROM(SELECT h.calendars,(array_agg(h.schedule_id))[1] AS schedule FROM held h GROUP BY h.calendars)c
    WHERE security.side_calendar_proofs_visible(side_calendar_policies.catalog,c.schedule,NULL)),
  visible AS MATERIALIZED(
   SELECT h.side,bool_and(h.physical) AS physical FROM held h JOIN reference r ON(r.catalog_id,r.revision_id)=(h.reference_catalog_id,h.reference_revision_id)
    WHERE EXISTS(SELECT 1 FROM calendared c WHERE c.calendars IS NOT DISTINCT FROM h.calendars)
     AND NOT EXISTS(SELECT 1 FROM trading.side_schedule_authorities a JOIN denied d ON(d.kind,d.id)=(a.kind,a.authority_catalog_id)
      WHERE(a.catalog_id,a.schedule_id)=(side_calendar_policies.catalog,h.schedule_id)) GROUP BY h.side)
 SELECT array_agg(v.side),array_agg(security.side_calendar_policy_document(side_calendar_policies.catalog,v.side)),array_agg(v.physical)
  INTO seen,policies,operated FROM visible v;
 -- Waiting for a relation lock, here or in a function above, must not carry an answer past the end of a permission or a claim.
 IF security.trading_access(catalog,'ReadTrades') IS NOT TRUE OR worker AND risk.worker_read() IS NOT TRUE THEN RETURN;END IF;
 RETURN QUERY SELECT u.side,u.terms FROM unnest(seen,policies,operated) u(side,terms,physical)
  WHERE NOT u.physical OR(SELECT security.has_permission('ReadPhysical'));
END$$;
ALTER FUNCTION security.side_calendar_policies(uuid,uuid[]) OWNER TO openetrm_security_owner;
REVOKE ALL ON FUNCTION security.side_calendar_policies(uuid,uuid[]) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION security.side_calendar_policies(uuid,uuid[]) TO openetrm_runtime,openetrm_risk_worker;

-- The authored terms and side bindings of each multi-month swap revision given.
CREATE FUNCTION trading.scheduled_swap_terms_of(catalog uuid,trades uuid[],revisions integer[],instruments uuid[])
RETURNS TABLE(trade_id uuid,revision integer,instrument_id uuid,scheduled_data jsonb)
LANGUAGE sql STABLE SET search_path=pg_catalog SET jit=off SET join_collapse_limit='8' AS $$
 WITH slots AS MATERIALIZED(
   SELECT r.catalog_id,r.trade_id,r.revision,r.instrument_id,i.implementation,i.quantity_factor_id,selected.slot,selected.side_id
   FROM(SELECT DISTINCT x.* FROM unnest($2,$3,$4) x(trade_id,revision,instrument_id)) k
   JOIN trading.swap_trade_revisions r ON(r.catalog_id,r.trade_id,r.revision,r.instrument_id)=($1,k.trade_id,k.revision,k.instrument_id)
   JOIN trading.swap_instruments i ON(i.catalog_id,i.instrument_id)=(r.catalog_id,r.instrument_id)
   CROSS JOIN LATERAL(VALUES(0,i.scheduled_first_id),(1,i.scheduled_second_id))selected(slot,side_id)
   WHERE i.scheduled_first_id IS NOT NULL),
  calendars AS MATERIALIZED(SELECT * FROM security.side_calendar_policies($1,ARRAY(SELECT DISTINCT s.side_id FROM slots s))),
  side_terms AS MATERIALIZED(
   SELECT s.catalog_id,s.trade_id,s.revision,s.instrument_id,s.implementation,s.quantity_factor_id,s.slot,
    jsonb_build_object('calendarPolicy',c.policy,'basis',a.basis,
     'quantity',jsonb_build_object('revision',jsonb_build_object('catalogId',a.reference_catalog_id,'revisionId',a.reference_revision_id),'code',a.quantity_code),
     'amount',trim_scale(a.contract_amount::numeric)::text,'allocation',a.allocation,'priceApplication',a.price_application,
     'power',CASE WHEN a.clock_code IS NOT NULL THEN jsonb_build_object(
       'clock',jsonb_build_object('revision',jsonb_build_object('catalogId',a.reference_catalog_id,'revisionId',a.reference_revision_id),'code',a.clock_code),
       'product',a.delivery_product,'startHour',a.start_hour,'endHour',a.end_hour,'saturday',a.saturday,'calendar',NULL::jsonb) END,
     'periods',periods.inputs) AS terms,
    jsonb_build_object('id',s.side_id,'periods',periods.bindings) AS binding
   FROM slots s JOIN trading.swap_quantity_authoring a ON(a.catalog_id,a.trade_id,a.revision,a.slot)=(s.catalog_id,s.trade_id,s.revision,s.slot)
   LEFT JOIN calendars c ON c.side_id=s.side_id
   JOIN LATERAL(SELECT jsonb_agg(p.input||jsonb_build_object('amount',trim_scale(q.amount::numeric)::text) ORDER BY p.ordinal) AS inputs,
     jsonb_agg(p.binding ORDER BY p.ordinal) AS bindings
    FROM(SELECT p.ordinal,x.input,jsonb_build_object('contract_observations',x.evidence,'id',p.id,
       'n',trim_scale(p.quantity_numerator)::text,'d',trim_scale(p.quantity_denominator)::text,
       'projection_contracts',projection.contracts,'projection_weights',projection.weights) AS binding
      FROM trading.swap_side_periods p
      LEFT JOIN LATERAL(SELECT e.input,e.evidence FROM trading.swap_period_input_projection e
       WHERE(e.catalog_id,e.side_id,e.ordinal)=(p.catalog_id,p.side_id,p.ordinal) OFFSET 0)x ON true
      CROSS JOIN LATERAL(SELECT jsonb_agg(j.contract_id ORDER BY j.ordinal) AS contracts,jsonb_agg(j.weight::text ORDER BY j.ordinal) AS weights
       FROM trading.swap_period_projections j WHERE(j.catalog_id,j.side_id,j.period_ordinal)=(p.catalog_id,p.side_id,p.ordinal))projection
      WHERE(p.catalog_id,p.side_id)=(s.catalog_id,s.side_id) OFFSET 0)p
    LEFT JOIN trading.swap_quantity_amounts q ON(q.catalog_id,q.trade_id,q.revision,q.slot,q.ordinal)=(s.catalog_id,s.trade_id,s.revision,s.slot,p.ordinal)
    HAVING count(*)<>0)periods ON true)
 SELECT t.trade_id,t.revision,t.instrument_id,jsonb_build_object('terms',
   jsonb_build_object('implementation',t.implementation,'first',jsonb_agg(t.terms ORDER BY t.slot)->0,'second',jsonb_agg(t.terms ORDER BY t.slot)->1)||
   coalesce((SELECT jsonb_build_object('factor',jsonb_build_object('value',trim_scale(f.value::numeric)::text,
     'numeratorQuantity',jsonb_build_object('revision',jsonb_build_object('catalogId',f.reference_catalog_id,'revisionId',f.reference_revision_id),'code',f.numerator_quantity),
     'denominatorQuantity',jsonb_build_object('revision',jsonb_build_object('catalogId',f.reference_catalog_id,'revisionId',f.reference_revision_id),'code',f.denominator_quantity),
     'implementation',f.implementation,'unitConversionImplementation',f.conversion_implementation))
    FROM trading.swap_quantity_factors f WHERE(f.catalog_id,f.id)=(t.catalog_id,t.quantity_factor_id)),'{}'),
   'bindings',jsonb_agg(t.binding ORDER BY t.slot))
  FROM side_terms t GROUP BY t.catalog_id,t.trade_id,t.revision,t.instrument_id,t.implementation,t.quantity_factor_id
$$;
ALTER FUNCTION trading.scheduled_swap_terms_of(uuid,uuid[],integer[],uuid[]) OWNER TO openetrm_security_owner;
REVOKE ALL ON FUNCTION trading.scheduled_swap_terms_of(uuid,uuid[],integer[],uuid[]) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION trading.scheduled_swap_terms_of(uuid,uuid[],integer[],uuid[]) TO openetrm_runtime,openetrm_risk_worker;

-- One revision's terms are the same query for one key. The empty read keeps the view's own privileges in force.
DO $patch$DECLARE source text=pg_get_functiondef('trading.scheduled_swap_terms(uuid,uuid,integer,uuid)'::regprocedure);BEGIN
 source:=regexp_replace(source,' SELECT exact\.scheduled_data FROM \(.*\) exact;',
  ' SELECT t.scheduled_data FROM trading.scheduled_swap_terms_of($1,ARRAY[$2],ARRAY[$3],ARRAY[$4]) t;');
 IF(SELECT md5(prosrc) FROM pg_proc WHERE oid='trading.scheduled_swap_terms(uuid,uuid,integer,uuid)'::regprocedure)<>'73d59d35bb2e17c2feffdce77ea8448d'
  OR position('scheduled_swap_terms_of' IN source)=0 THEN RAISE EXCEPTION 'large_swap_books: unexpected scheduled terms' USING ERRCODE='55000';END IF;
 EXECUTE source;
END$patch$;

-- trading.swap_revision_facts is the retained revision without its multi-month terms, which the projection adds for one
-- revision and the book read adds for all of them.
DO $views$DECLARE projection text=pg_get_viewdef('trading.swap_revision_projection'::regclass);facts text;fields text;BEGIN
 facts:=regexp_replace(projection,'\s+CASE\s+WHEN \(i\.scheduled_first_id IS NULL\) THEN NULL::jsonb\s+ELSE trading\.scheduled_swap_terms\([^)]*\)\s+END AS scheduled_data,','');
 IF md5(projection)<>'b6e564f17d84d44c01020b9227bf1bd0' OR length(facts)>=length(projection) OR position('scheduled_swap_terms' IN facts)<>0
 THEN RAISE EXCEPTION 'large_swap_books: unexpected swap projection' USING ERRCODE='55000';END IF;
 EXECUTE 'CREATE VIEW trading.swap_revision_facts WITH(security_invoker=true) AS '||facts;
 SELECT string_agg(CASE a.attname WHEN 'scheduled_data' THEN
   'CASE WHEN f.scheduled_first_id IS NOT NULL THEN trading.scheduled_swap_terms(f.catalog_id,f.trade_id,f.revision,f.instrument_id) END AS scheduled_data'
   ELSE format('f.%I',a.attname) END,',' ORDER BY a.attnum) INTO fields
  FROM pg_attribute a WHERE a.attrelid='trading.swap_revision_projection'::regclass AND a.attnum>0;
 EXECUTE format('CREATE OR REPLACE VIEW trading.swap_revision_projection WITH(security_invoker=true) AS SELECT %s FROM trading.swap_revision_facts f',fields);
END$views$;
ALTER VIEW trading.swap_revision_facts OWNER TO openetrm_security_owner;
REVOKE ALL ON trading.swap_revision_facts FROM PUBLIC;
GRANT SELECT ON trading.swap_revision_facts TO openetrm_runtime,openetrm_risk_worker;

-- The authoring terms take the calendar policies their caller read, one side at a time or for a whole book.
CREATE FUNCTION trading.swap_authoring_terms(document jsonb,fixed_policy jsonb,floating_policy jsonb,first_floating_policy jsonb) RETURNS jsonb
LANGUAGE sql IMMUTABLE SET search_path=pg_catalog AS $$
 SELECT document||jsonb_build_object(
  'fixed_calendar_policy',fixed_policy,'floating_calendar_policy',floating_policy,
  'fixed_payment_rule',CASE WHEN document->>'fixed_payment_rule' IS NOT NULL THEN jsonb_set(document->'fixed_payment_rule','{calendar}','null') END,
  'floating_payment_rule',CASE WHEN document->>'floating_payment_rule' IS NOT NULL THEN jsonb_set(document->'floating_payment_rule','{calendar}','null') END,
  'first_floating',CASE WHEN document->>'first_floating' IS NOT NULL THEN jsonb_set(document->'first_floating','{paymentSchedule,calendar}','null')||
   jsonb_build_object('calendarPolicy',first_floating_policy) END)
$$;
ALTER FUNCTION trading.swap_authoring_terms(jsonb,jsonb,jsonb,jsonb) OWNER TO openetrm_security_owner;
REVOKE ALL ON FUNCTION trading.swap_authoring_terms(jsonb,jsonb,jsonb,jsonb) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION trading.swap_authoring_terms(jsonb,jsonb,jsonb,jsonb) TO openetrm_runtime,openetrm_risk_worker;

DO $patch$DECLARE source text;item record;BEGIN
 FOR item IN SELECT v.signature,array_agg(v.old ORDER BY v.n) AS old,array_agg(v.new ORDER BY v.n) AS new FROM(VALUES
  (1,'trading.swap_revision_terms(uuid,uuid,integer)','trading.swap_authoring_terms(catalog,to_jsonb(v))',$new$trading.swap_authoring_terms(to_jsonb(v),security.side_calendar_policy_document(catalog,v.fixed_side_id),
   security.side_calendar_policy_document(catalog,v.floating_side_id),security.side_calendar_policy_document(catalog,v.first_floating_side_id))$new$)
 )v(n,signature,old,new) GROUP BY v.signature LOOP
  source:=pg_get_functiondef(item.signature::regprocedure);
  FOR part IN 1..cardinality(item.old) LOOP
   IF cardinality(string_to_array(source,item.old[part]))<>2 THEN RAISE EXCEPTION 'large_swap_books: unexpected %',item.signature USING ERRCODE='55000';END IF;
   source:=replace(source,item.old[part],item.new[part]);
  END LOOP;
  EXECUTE source;
 END LOOP;
END$patch$;
-- The retained revisions named, in one read. Its declared row count keeps the reader below from joining a whole book row by
-- row, whatever the statistics of a newly loaded database say.
CREATE FUNCTION trading.swap_revision_facts_of(catalog uuid,trades uuid[],revisions integer[],bindings uuid[]) RETURNS SETOF trading.swap_revision_facts
LANGUAGE sql STABLE ROWS 1000 SET search_path=pg_catalog SET jit=off SET join_collapse_limit=1 AS $$
 SELECT p.* FROM unnest(trades,revisions,bindings) r(trade_id,revision,binding_id)
 CROSS JOIN LATERAL(SELECT p.* FROM trading.swap_revision_facts p
  WHERE(p.catalog_id,p.trade_id,p.revision,p.binding_id)=(catalog,r.trade_id,r.revision,r.binding_id) OFFSET 0)p
$$;
ALTER FUNCTION trading.swap_revision_facts_of(uuid,uuid[],integer[],uuid[]) OWNER TO openetrm_security_owner;
REVOKE ALL ON FUNCTION trading.swap_revision_facts_of(uuid,uuid[],integer[],uuid[]) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION trading.swap_revision_facts_of(uuid,uuid[],integer[],uuid[]) TO openetrm_runtime,openetrm_risk_worker;

CREATE OR REPLACE FUNCTION trading.read_swap_revisions(catalog uuid,trade uuid,latest_only boolean,books uuid[],trades uuid[]) RETURNS SETOF jsonb
LANGUAGE sql STABLE SET search_path=pg_catalog SET jit=off SET join_collapse_limit=1 AS $$
 WITH visible_revisions AS MATERIALIZED(
  SELECT r.* FROM trading.swap_trade_revisions r
  WHERE r.catalog_id=$1 AND($2::uuid IS NULL OR r.trade_id=$2) AND($5::uuid[] IS NULL OR r.trade_id=ANY($5::uuid[]))
 ), latest_revisions AS MATERIALIZED(
  SELECT DISTINCT ON(catalog_id,trade_id) * FROM visible_revisions WHERE $3::boolean
  ORDER BY catalog_id,trade_id,revision DESC
 ), selected_revisions AS MATERIALIZED(
  SELECT * FROM visible_revisions WHERE NOT $3::boolean
  UNION ALL
  SELECT * FROM latest_revisions WHERE cardinality($4::uuid[])=0 OR book_id=ANY($4::uuid[])
 ), projected AS MATERIALIZED(
  -- Resolve only the selected exact revisions before projecting their terms.
  SELECT p.* FROM(SELECT array_agg(r.trade_id ORDER BY r.trade_id,r.revision) AS trades,array_agg(r.revision ORDER BY r.trade_id,r.revision) AS revisions,
    array_agg(r.binding_id ORDER BY r.trade_id,r.revision) AS bindings FROM selected_revisions r)k
  CROSS JOIN LATERAL trading.swap_revision_facts_of($1,k.trades,k.revisions,k.bindings)p
 ), scheduled AS MATERIALIZED(
  SELECT t.* FROM(SELECT array_agg(p.trade_id) AS trades,array_agg(p.revision) AS revisions,array_agg(p.instrument_id) AS instruments
    -- No row, and so no read, without a multi-month swap: the others do not depend on its relations.
    FROM projected p WHERE p.scheduled_first_id IS NOT NULL HAVING count(*)<>0)k
  CROSS JOIN LATERAL trading.scheduled_swap_terms_of($1,k.trades,k.revisions,k.instruments)t
 ), calendars AS MATERIALIZED(
  SELECT c.* FROM security.side_calendar_policies($1,ARRAY(SELECT DISTINCT side.id FROM projected p
   CROSS JOIN LATERAL(VALUES(p.fixed_side_id),(p.floating_side_id),(p.first_floating_side_id))side(id) WHERE side.id IS NOT NULL))c
 ), rendered AS MATERIALIZED(
  SELECT trading.swap_authoring_terms(to_jsonb(v)||jsonb_build_object('scheduled_data',s.scheduled_data),fixed.policy,floating.policy,first_floating.policy)||
    jsonb_build_object('recorded_at',k.known_from) AS payload,v.trade_id,v.revision,v.binding_id
  FROM projected v
  JOIN trading.knowledge_receipts k ON(k.catalog_id,k.publication_order)=(v.catalog_id,v.publication_order)
  LEFT JOIN scheduled s ON(s.trade_id,s.revision,s.instrument_id)=(v.trade_id,v.revision,v.instrument_id)
  LEFT JOIN calendars fixed ON fixed.side_id=v.fixed_side_id
  LEFT JOIN calendars floating ON floating.side_id=v.floating_side_id
  LEFT JOIN calendars first_floating ON first_floating.side_id=v.first_floating_side_id
 )
 SELECT payload FROM(
  SELECT payload,trade_id,revision FROM rendered
  UNION ALL
  -- A selected revision that did not render is reported, never left out.
  SELECT jsonb_build_object('__missing_swap_revision',true),NULL::uuid,NULL::integer
  WHERE $3::boolean AND EXISTS(SELECT trade_id,revision,binding_id FROM selected_revisions EXCEPT SELECT trade_id,revision,binding_id FROM rendered)
 )result ORDER BY trade_id,revision
$$;
DROP FUNCTION trading.swap_authoring_terms(uuid,jsonb);

-- The commissions of each trade revision given. One trade's state is the same query for one key.
CREATE FUNCTION security.execution_commission_states(catalog uuid,trades uuid[],revisions integer[]) RETURNS TABLE(trade_id uuid,state jsonb)
LANGUAGE sql VOLATILE SET search_path=pg_catalog SET jit=off AS $$
 WITH selected AS MATERIALIZED(SELECT DISTINCT x.trade_id,x.revision FROM unnest($2,$3) x(trade_id,revision)),
 brokers AS MATERIALIZED(SELECT b.trade_id,b.revision,b.executing_broker_id FROM selected x
   JOIN trading.execution_brokers b ON(b.catalog_id,b.trade_id,b.revision)=($1,x.trade_id,x.revision)),
 assessed AS MATERIALIZED(SELECT x.trade_id,x.revision,b.executing_broker_id,CASE
    WHEN EXISTS(SELECT 1 FROM trading.futures_option_events e WHERE(e.catalog_id,e.futures_trade_id)=($1,x.trade_id)) THEN 'event_booked_future'
    WHEN b.trade_id IS NULL THEN 'no_broker_recorded' END AS reason
   FROM selected x LEFT JOIN brokers b ON(b.trade_id,b.revision)=(x.trade_id,x.revision)),
 latest AS MATERIALIZED(SELECT DISTINCT ON(d.trade_id,d.revision,d.kind) d.* FROM selected x
   JOIN settlement_data.execution_commission_determinations d ON(d.catalog_id,d.trade_id,d.revision,d.entry)=($1,x.trade_id,x.revision,'determination')
   ORDER BY d.trade_id,d.revision,d.kind,d.publication_order DESC)
 SELECT a.trade_id,jsonb_build_object('revision',a.revision,'commissions',jsonb_agg(
   CASE WHEN a.reason IS NOT NULL OR l.id IS NULL THEN jsonb_build_object('kind',kinds.k,'status',CASE WHEN a.reason IS NULL THEN 'undetermined' ELSE 'unassessed' END,'reason',a.reason,
     'exactAmount',NULL,'amount',NULL,'currency',NULL,'currencyDisplay',NULL,'paymentDate',NULL,'row',NULL,'cash',NULL,'recordedAt',NULL)
    ELSE jsonb_build_object('kind',l.kind,'status',l.status,'reason',l.reason,'exactAmount',l.exact_amount::text,
     'amount',l.amount::text,'currency',r.currency_code,'currencyDisplay',cur.display_code,'paymentDate',l.payment_date,
     'row',CASE WHEN r.id IS NULL THEN NULL ELSE jsonb_build_object('id',r.id,'revision',r.revision,'basis',r.basis,'rate',r.rate::text) END,
     'cash',l.cash_binding_id,'recordedAt',k.known_from) END ORDER BY kinds.k))
  FROM assessed a CROSS JOIN unnest(ARRAY['clearing_commission','execution_commission']) kinds(k)
  LEFT JOIN latest l ON(l.trade_id,l.revision,l.kind)=(a.trade_id,a.revision,kinds.k) AND a.reason IS NULL
  LEFT JOIN trading.execution_commission_rows r ON(r.catalog_id,r.id,r.revision)=(l.catalog_id,l.row_id,l.row_revision)
  LEFT JOIN ref_data.currencies cur ON(cur.catalog_id,cur.revision_id,cur.code)=(r.reference_catalog_id,r.reference_revision_id,r.currency_code)
  LEFT JOIN trading.knowledge_receipts k ON(k.catalog_id,k.publication_order)=(l.catalog_id,l.publication_order)
  -- An execution commission applies only where an executing broker is recorded.
  WHERE a.reason IS NOT NULL OR kinds.k='clearing_commission' OR a.executing_broker_id IS NOT NULL
  GROUP BY a.trade_id,a.revision
$$;
ALTER FUNCTION security.execution_commission_states(uuid,uuid[],integer[]) OWNER TO openetrm_security_owner;
REVOKE ALL ON FUNCTION security.execution_commission_states(uuid,uuid[],integer[]) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION security.execution_commission_states(uuid,uuid[],integer[]) TO openetrm_runtime;
CREATE OR REPLACE FUNCTION security.execution_commission_state(catalog uuid,trade uuid,selected_revision integer) RETURNS jsonb
LANGUAGE sql VOLATILE SET search_path=pg_catalog AS $$
 SELECT s.state FROM security.execution_commission_states($1,ARRAY[$2],ARRAY[$3]) s
$$;

-- These trade tables asked the visibility rule for every row. They state it as the other trade tables do: against the
-- publications the request knows, resolved once for a statement.
DO $policies$DECLARE rule text;item record;BEGIN
 SELECT pg_get_expr(p.polqual,p.polrelid) INTO rule FROM pg_policy p WHERE p.polrelid='trading_ledger.swap_trade_revisions'::regclass AND p.polname='scoped_read';
 IF md5(rule) IS DISTINCT FROM 'd602c96910f771831878e2d4beeb13c2' THEN RAISE EXCEPTION 'large_swap_books: unexpected trade row rule' USING ERRCODE='55000';END IF;
 FOR item IN SELECT v.relation::regclass AS relation,v.policy FROM(VALUES
  ('trading.execution_brokers','scoped_read'),('settlement_data.execution_commission_determinations','scoped_read'),
  ('trading.futures_option_events','history_scope'),('trading.futures_option_events','risk_worker_history_scope'),
  ('trading.futures_option_references','history_scope'),('trading.futures_option_references','risk_worker_history_scope'),
  ('trading_ledger.futures_option_trade_revisions','history_scope'),('trading_ledger.futures_option_trade_revisions','risk_worker_history_scope')
 )v(relation,policy) LOOP
  PERFORM 1 FROM pg_policy p WHERE p.polrelid=item.relation AND p.polname=item.policy
   AND pg_get_expr(p.polqual,p.polrelid)='security.trading_visible(catalog_id, publication_order, (effective_at)::timestamp with time zone)';
  IF NOT FOUND THEN RAISE EXCEPTION 'large_swap_books: unexpected row rule on %',item.relation USING ERRCODE='55000';END IF;
  EXECUTE format('ALTER POLICY %I ON %s USING(%s)',item.policy,item.relation,rule);
 END LOOP;
END$policies$;
COMMIT;
