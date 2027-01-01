-- module: crude
-- What each started crude trade still holds, read from its recorded receipts, dispatches and cash (D658).
-- Until now a crude trade had no value from the moment its delivery window opened, although its receipts were on record.
--
-- One call returns the facts of every selected trade that has any, in the row shapes the operations screens already
-- reconcile. A trade without facts is left out of the answer: all of its quantity is still to be delivered. Only facts
-- effective by the valuation instant and known by the selected cutoff are read, and a trade, purchase or sale whose
-- terms cannot be read fails the whole call instead of leaving barrels out.
--
-- No booked trade, program, receipt or cash record changes.
-- Current consumers: CrudeHeldStore, for the Blotter, portfolio risk and its queued replay.
BEGIN;
SET LOCAL search_path=pg_catalog;
SET LOCAL lock_timeout='5s';
SELECT 1 FROM security.epoch WHERE id=true FOR UPDATE;
SELECT pg_advisory_xact_lock(730849102);

-- A sale finds its own dispatches among those of every purchase.
CREATE INDEX crude_dispatch_sales_by_sale ON trading.crude_dispatch_sales(catalog_id,sale_trade_id,sale_revision);

CREATE FUNCTION security.read_crude_held_facts(catalog uuid,trades uuid[]) RETURNS jsonb
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog SET jit=off AS $function$
DECLARE result jsonb;context uuid;complete boolean;
BEGIN
 IF security.trading_access(catalog,'ReadTrades') IS NOT TRUE OR security.market_access(catalog,'ReadMarketData') IS NOT TRUE
 OR(pg_has_role(session_user,'openetrm_risk_worker','MEMBER') AND NOT risk.worker_read())
 THEN RAISE EXCEPTION 'No crude position authority' USING ERRCODE='42501';END IF;
 IF trades IS NULL OR array_position(trades,NULL) IS NOT NULL OR(SELECT count(DISTINCT id) FROM unnest(trades) id)<>cardinality(trades)
 THEN RAISE EXCEPTION 'crude_position_scope';END IF;
 SELECT c.market_context_id INTO context FROM security.request_contexts c
 JOIN security.operation_knowledge t ON(t.catalog_id,t.id)=(c.market_catalog_id,c.market_context_id)
 JOIN security.operation_trading h ON(h.catalog_id,h.context_id)=(t.catalog_id,t.id)
 WHERE c.market_catalog_id=catalog AND c.backend_pid=pg_backend_pid()
 AND c.transaction_id=pg_current_xact_id_if_assigned() AND c.runtime_login=session_user AND c.trading_as_of IS NOT NULL;
 IF context IS NULL THEN RAISE EXCEPTION 'knowledge_coverage';END IF;
 PERFORM security.require_trading_history(catalog,context);

 WITH heads AS MATERIALIZED(
  SELECT DISTINCT ON(r.trade_id) r.* FROM trading.crude_trade_revisions r
  WHERE r.catalog_id=catalog AND r.trade_id=ANY(trades) AND security.trading_visible(r.catalog_id,r.publication_order,r.effective_at)
  ORDER BY r.trade_id,r.revision DESC
 ), events AS MATERIALIZED(
  SELECT e.* FROM trading.crude_operational_events e
  WHERE e.catalog_id=catalog AND e.id IN(
   SELECT x.id FROM trading.crude_operational_events x WHERE x.catalog_id=catalog AND x.trade_id=ANY(trades)
   UNION SELECT s.dispatch_id FROM trading.crude_dispatch_sales s JOIN heads h ON(h.catalog_id,h.trade_id,h.revision)=(s.catalog_id,s.sale_trade_id,s.sale_revision))
  AND security.trading_visible(e.catalog_id,e.publication_order,e.effective_at)
 ), rows AS MATERIALIZED(
  SELECT e.trade_id,'receipts' kind,e.id,e.version,NULL::uuid partner,to_jsonb(e)||to_jsonb(r)||jsonb_build_object('quantity',trim_scale(r.quantity)::text) fact
   FROM events e JOIN trading.crude_receipts r USING(catalog_id,id,trade_id) WHERE e.trade_id=ANY(trades)
  UNION ALL SELECT e.trade_id,'allocations',e.id,e.version,NULL,to_jsonb(e)||to_jsonb(a)||jsonb_build_object('quantity',trim_scale(a.quantity)::text)
   FROM events e JOIN trading.crude_inventory_allocations a USING(catalog_id,id,trade_id) WHERE e.trade_id=ANY(trades)
  UNION ALL SELECT e.trade_id,'dispatches',e.id,e.version,NULL,to_jsonb(e)||to_jsonb(d)||jsonb_build_object('quantity',trim_scale(d.quantity)::text)
   FROM events e JOIN trading.crude_dispatches d USING(catalog_id,id,trade_id) WHERE e.trade_id=ANY(trades)
  -- A sale delivers through the dispatches of the purchases it drew on.
  UNION ALL SELECT s.sale_trade_id,'dispatches',e.id,e.version,e.trade_id,to_jsonb(e)||to_jsonb(d)||jsonb_build_object('quantity',trim_scale(d.quantity)::text)
   FROM events e JOIN trading.crude_dispatches d USING(catalog_id,id,trade_id)
   JOIN trading.crude_dispatch_sales s ON(s.catalog_id,s.dispatch_id)=(d.catalog_id,d.id)
   JOIN heads h ON(h.catalog_id,h.trade_id,h.revision)=(s.catalog_id,s.sale_trade_id,s.sale_revision)
  UNION ALL SELECT e.trade_id,'invoices',e.id,e.version,NULL,to_jsonb(e)||to_jsonb(i)||jsonb_build_object('quantity',trim_scale(i.quantity)::text,
    'cumulative_quantity',trim_scale(i.cumulative_quantity)::text,'exact_amount',trim_scale(i.exact_amount)::text,'amount',trim_scale(i.amount)::text)
   FROM events e JOIN trading.crude_invoices i USING(catalog_id,id,trade_id) WHERE e.trade_id=ANY(trades)
  UNION ALL SELECT e.trade_id,'payments',e.id,e.version,NULL,to_jsonb(e)||to_jsonb(p)||jsonb_build_object('amount',trim_scale(p.amount)::text)
   FROM events e JOIN trading.crude_payments p USING(catalog_id,id,trade_id) WHERE e.trade_id=ANY(trades)
  UNION ALL SELECT e.trade_id,'paymentReversals',e.id,e.version,NULL,to_jsonb(e)||to_jsonb(v)
   FROM events e JOIN trading.crude_payment_reversals v USING(catalog_id,id,trade_id) WHERE e.trade_id=ANY(trades)
  -- A corrected release stays recorded but no longer counts.
  UNION ALL SELECT e.trade_id,'releases',e.id,e.version,NULL,to_jsonb(e)||to_jsonb(l)||jsonb_build_object('quantity',trim_scale(l.quantity)::text,
    'in_force',NOT EXISTS(SELECT 1 FROM trading.crude_releases y JOIN events v USING(catalog_id,id) WHERE(y.catalog_id,y.previous_id)=(l.catalog_id,l.id)))
   FROM events e JOIN trading.crude_releases l USING(catalog_id,id,trade_id) WHERE e.trade_id=ANY(trades)
  UNION ALL SELECT e.trade_id,'invoiceVoids',e.id,e.version,NULL,to_jsonb(e)||to_jsonb(v)
   FROM events e JOIN trading.crude_invoice_voids v USING(catalog_id,id,trade_id) WHERE e.trade_id=ANY(trades)
 ), listed AS(
  SELECT trade_id,jsonb_object_agg(kind,facts) state FROM(
   SELECT trade_id,kind,jsonb_agg(fact ORDER BY version,id) facts FROM rows GROUP BY trade_id,kind) kinds GROUP BY trade_id
 ), linked AS(
  -- The exact sale revision each reservation of a purchase names.
  SELECT DISTINCT trade_id,(fact->>'sale_trade_id')::uuid sale,(fact->>'sale_revision')::integer revision
  FROM rows WHERE kind IN('receipts','allocations') AND fact->>'sale_trade_id' IS NOT NULL
 ), sales AS(
  SELECT l.trade_id,jsonb_agg(to_jsonb(r)||jsonb_build_object('quantity',trim_scale(r.quantity)::text,'delivery_from',i.delivery_from,'delivery_to',i.delivery_to)
    ORDER BY r.trade_id,r.revision) facts
  FROM linked l JOIN trading.crude_trade_revisions r ON(r.catalog_id,r.trade_id,r.revision)=(catalog,l.sale,l.revision)
  JOIN trading.crude_instruments i ON(i.catalog_id,i.instrument_id)=(r.catalog_id,r.instrument_id)
  WHERE security.trading_visible(r.catalog_id,r.publication_order,r.effective_at) GROUP BY l.trade_id
 ), terms AS(
  SELECT h.trade_id,i.profile,to_jsonb(h)||to_jsonb(i)||jsonb_build_object('reference_catalog_id',a.reference_catalog_id,'reference_revision_id',a.reference_revision_id,
   'currency_code',q.currency_code,'quantity_code',q.quantity_code,'quote_multiplier',trim_scale(q.multiplier)::text,'decimal_places',c.display_minor_units,
   'quantity',trim_scale(h.quantity)::text,'fixed_price',trim_scale(i.fixed_price)::text,'handling_fee',trim_scale(i.handling_fee)::text,
   'quantity_unit',qs.unit_code,'quantity_basis',qs.basis_code,'quantity_dimension',qs.dimension_code,'commodity_code',qs.commodity_code,
   'grade_code',a.grade_code,'facility_code',a.facility_code,'custody_point_code',a.custody_point_code) head
  FROM heads h JOIN trading.crude_instruments i ON(i.catalog_id,i.instrument_id)=(h.catalog_id,h.instrument_id)
  JOIN market_data.crude_valuation_assignments a ON(a.catalog_id,a.revision_id,a.code)=(i.catalog_id,i.definition_revision_id,i.assignment_code)
  JOIN market_data.curves v ON(v.catalog_id,v.revision_id,v.code)=(a.catalog_id,a.revision_id,a.curve_code)
  JOIN ref_data.quote_specifications q ON(q.catalog_id,q.revision_id,q.code)=(a.reference_catalog_id,a.reference_revision_id,v.quote_code)
  JOIN ref_data.currencies c ON(c.catalog_id,c.revision_id,c.code)=(q.catalog_id,q.revision_id,q.currency_code)
  JOIN ref_data.quantity_specifications qs ON(qs.catalog_id,qs.revision_id,qs.code)=(q.catalog_id,q.revision_id,q.quantity_code)
 ), sources AS(
  -- Every trade whose barrels or cash the answer rests on: the selected ones, their counterpart purchases and sales.
  SELECT id trade_id FROM unnest(trades) id UNION SELECT partner FROM rows WHERE partner IS NOT NULL UNION SELECT sale FROM linked
 ), readable AS(
  SELECT s.trade_id,EXISTS(SELECT 1 FROM trading.crude_trade_revisions r JOIN trading.crude_instruments i USING(catalog_id,instrument_id)
   JOIN market_data.crude_valuation_assignments a ON(a.catalog_id,a.revision_id,a.code)=(i.catalog_id,i.definition_revision_id,i.assignment_code)
   WHERE(r.catalog_id,r.trade_id)=(catalog,s.trade_id) AND security.trading_visible(r.catalog_id,r.publication_order,r.effective_at)
   AND security.market_fact_visible(a.catalog_id,a.revision_id,NULL) AND security.reference_version_visible(a.reference_catalog_id,a.reference_revision_id)
   AND security.reference_access(a.reference_catalog_id,'ReadMarketData') AND(a.setup_id IS NULL OR security.crude_setup_visible(catalog,a.setup_id))) complete_terms
  FROM sources s
 )
 SELECT(SELECT bool_and(complete_terms) FROM readable) AND(SELECT count(*) FROM terms)=cardinality(trades),
  coalesce((SELECT jsonb_agg(CASE t.profile WHEN 'physical_crude_monthly_assessment_v1' THEN security.read_crude_indexed_cash(catalog,t.trade_id)
   ELSE '{"receipts":[],"allocations":[],"dispatches":[],"invoices":[],"payments":[],"paymentReversals":[],"invoiceVoids":[],"releases":[],"sales":[]}'::jsonb||l.state||
    jsonb_strip_nulls(jsonb_build_object('sales',s.facts))||jsonb_build_object('tradeId',t.trade_id,'head',t.head,
     'profile',CASE WHEN(t.head->>'direction')::integer=-1 THEN 'physical_crude_sale_cash_v1' ELSE 'physical_crude_receipt_cash_v1' END) END ORDER BY t.trade_id)
   FROM terms t JOIN listed l ON l.trade_id=t.trade_id LEFT JOIN sales s ON s.trade_id=t.trade_id),'[]'::jsonb)
 INTO complete,result;
 IF cardinality(trades)>0 AND complete IS NOT TRUE THEN RAISE EXCEPTION 'No complete visible crude position sources' USING ERRCODE='42501';END IF;
 IF security.trading_access(catalog,'ReadTrades') IS NOT TRUE OR security.market_access(catalog,'ReadMarketData') IS NOT TRUE
 OR(pg_has_role(session_user,'openetrm_risk_worker','MEMBER') AND NOT risk.worker_read())
 THEN RAISE EXCEPTION 'Crude position authority expired' USING ERRCODE='42501';END IF;
 RETURN result;
END$function$;
ALTER FUNCTION security.read_crude_held_facts(uuid,uuid[]) OWNER TO openetrm_security_owner;
REVOKE ALL ON FUNCTION security.read_crude_held_facts(uuid,uuid[]) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION security.read_crude_held_facts(uuid,uuid[]) TO openetrm_runtime,openetrm_risk_worker;
COMMIT;
