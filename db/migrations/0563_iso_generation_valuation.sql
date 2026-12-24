-- module: power
-- A bound series revision and its generation command must commit together.
-- Booking and both kinds of append already take the same publication lock.
BEGIN;
SET LOCAL search_path=pg_catalog;
SET LOCAL lock_timeout='5s';
SELECT 1 FROM security.epoch WHERE id FOR UPDATE;
SELECT pg_advisory_xact_lock(730849102);

CREATE FUNCTION security.iso_generation_require_receipt() RETURNS trigger
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog AS $$
BEGIN
 IF EXISTS(
  SELECT FROM trading.iso_generation_trade_revisions t
  WHERE t.catalog_id=NEW.catalog_id
   AND NEW.series_id IN(t.award_series,t.instruction_series,t.available_series,t.meter_series)
   AND NOT EXISTS(
    SELECT FROM trading.iso_generation_requests r
    WHERE (r.catalog_id,r.trade_id,r.actor_id,r.request_id)=(t.catalog_id,t.trade_id,NEW.actor_id,NEW.request_id)
     AND r.kind=CASE NEW.series_id WHEN t.award_series THEN 'award' WHEN t.instruction_series THEN 'instruction'
       WHEN t.available_series THEN 'available' ELSE 'meter' END
     AND r.outcome->>'seriesId'=NEW.series_id::text AND r.outcome->>'revision'=NEW.revision::text
     AND r.outcome->>'intervals'=NEW.interval_count::text))
 THEN RAISE EXCEPTION 'iso_generation_series_conflict';END IF;
 RETURN NULL;
END$$;
ALTER FUNCTION security.iso_generation_require_receipt() OWNER TO openetrm_security_owner;
REVOKE ALL ON FUNCTION security.iso_generation_require_receipt() FROM PUBLIC;
CREATE CONSTRAINT TRIGGER iso_generation_require_receipt
 AFTER INSERT ON market_data.interval_series_revisions DEFERRABLE INITIALLY DEFERRED
 FOR EACH ROW EXECUTE FUNCTION security.iso_generation_require_receipt();

-- A single set read per valuation window. The one-day interactive fact read
-- resolves its own cutoff. A portfolio already has a certified context and
-- must use that context for positions, series revisions and node prices.
CREATE FUNCTION security.iso_generation_evidence(catalog uuid, trade uuid, first_at timestamptz, last_at timestamptz)
RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog SET TimeZone='UTC' AS $$
DECLARE
 r trading.iso_generation_trade_revisions; i trading.iso_generation_instruments;
 cutoff timestamptz; through_order integer; da uuid[]; rt uuid[]; facts jsonb; prices jsonb;
BEGIN
 PERFORM security.iso_ftr_scope(catalog,'ReadTrades',false);
 SELECT k.known_at,t.known_through INTO cutoff,through_order
 FROM security.request_contexts c
 JOIN security.operation_knowledge k ON(k.catalog_id,k.id)=(c.market_catalog_id,c.market_context_id)
 JOIN security.operation_trading t ON(t.catalog_id,t.context_id)=(k.catalog_id,k.id)
 WHERE c.backend_pid=pg_backend_pid() AND c.transaction_id=pg_current_xact_id_if_assigned()
  AND c.runtime_login=session_user AND c.market_catalog_id=catalog;
 IF cutoff IS NULL OR through_order IS NULL OR trade IS NULL OR first_at IS NULL OR last_at IS NULL
  OR NOT isfinite(first_at) OR NOT isfinite(last_at) OR first_at>=last_at OR last_at-first_at>interval '32 days'
  OR jsonb_array_length(security.iso_generation_positions(catalog,'{}','{}',trade,NULL))<>1
 THEN RAISE EXCEPTION 'iso_generation_window';END IF;
 SELECT * INTO STRICT r FROM trading.iso_generation_trade_revisions t WHERE(t.catalog_id,t.trade_id)=(catalog,trade);
 SELECT * INTO STRICT i FROM trading.iso_generation_instruments g WHERE(g.catalog_id,g.instrument_id)=(catalog,r.instrument_id);

 SELECT coalesce(jsonb_agg(to_jsonb(latest) ORDER BY latest.start_at,latest.kind),'[]') INTO facts
 FROM (
  SELECT DISTINCT ON(v.series_id,v.starts_at) v.series_id,v.starts_at start_at,v.ends_at end_at,v.revision,
   trim_scale(v.value)::text amount,k.known_from,source.kind
  FROM (VALUES(r.award_series,'award'),(r.instruction_series,'instruction'),
   (r.available_series,'available'),(r.meter_series,'meter')) source(id,kind)
  JOIN market_data.interval_series_values v ON(v.catalog_id,v.series_id)=(catalog,source.id)
  JOIN market_data.interval_series_revisions h USING(catalog_id,series_id,revision)
  JOIN market_data.interval_series_knowledge_receipts k USING(catalog_id,publication_order,publication_xid)
  WHERE v.starts_at>=first_at AND v.starts_at<last_at AND k.known_from<=cutoff
  ORDER BY v.series_id,v.starts_at,k.known_from DESC,v.revision DESC
 ) latest;

 -- Select a single visible source per native role, never the virtual hourly RT series.
 SELECT array_agg(s.id) FILTER(WHERE s.market='DA'),array_agg(s.id) FILTER(WHERE s.market='RT')
 INTO da,rt FROM power_data.component_sources s
 WHERE (s.catalog_id,s.iso_reference_catalog_id,s.iso_reference_revision_id,s.iso_market_code,s.node_id)
  =(catalog,i.reference_catalog_id,i.reference_revision_id,i.market_code,i.node_id)
  AND (s.market,s.series_role,s.interval_minutes) IN (('DA','da_hourly_lmp',60),('RT','rt_physical_interval_lmp',5))
  AND security.iso_ftr_visible(catalog,s.publication_order);
 IF cardinality(da)>1 OR cardinality(rt)>1 THEN
  -- Leave the transaction usable for the other holdings on the blotter.
  RETURN jsonb_build_object('cutoff',cutoff,'ambiguousRole',CASE WHEN cardinality(da)>1 THEN 'DA' ELSE 'RT' END);
 END IF;

 -- Take all components from the same batch and provider revision. Corrections
 -- outside the bound context cannot displace the original publication.
 WITH latest AS (
  SELECT DISTINCT ON(p.source_id,p.starts_at) p.source_id,p.starts_at,p.ends_at,p.batch_id,p.provider_revision,
   k.known_from
  FROM power_data.component_prices p
  JOIN trading.knowledge_receipts k USING(catalog_id,publication_order)
  WHERE p.catalog_id=catalog AND p.source_id IN(da[1],rt[1]) AND p.price_measure='total_lmp'
   AND p.starts_at>=first_at AND p.starts_at<last_at AND p.publication_order<=through_order AND k.known_from<=cutoff
  ORDER BY p.source_id,p.starts_at,p.provider_revision DESC,p.publication_order DESC
 ), components AS (
  SELECT a.source_id IS NOT DISTINCT FROM da[1] AS day_ahead,a.starts_at,a.ends_at,a.batch_id,a.provider_revision,a.known_from,
   jsonb_object_agg(p.price_measure,trim_scale(p.price)::text) AS measures
  FROM latest a JOIN power_data.component_prices p
   ON (p.catalog_id,p.source_id,p.batch_id,p.starts_at,p.ends_at,p.provider_revision)
     =(catalog,a.source_id,a.batch_id,a.starts_at,a.ends_at,a.provider_revision)
  GROUP BY a.source_id,a.starts_at,a.ends_at,a.batch_id,a.provider_revision,a.known_from
 )
 SELECT coalesce(jsonb_agg(to_jsonb(c) ORDER BY c.starts_at,c.day_ahead),'[]') INTO prices FROM components c;
 PERFORM security.iso_ftr_scope(catalog,'ReadTrades',false);
 RETURN jsonb_build_object('facts',facts,'prices',prices,'cutoff',cutoff);
END$$;
ALTER FUNCTION security.iso_generation_evidence(uuid,uuid,timestamptz,timestamptz) OWNER TO openetrm_security_owner;
REVOKE ALL ON FUNCTION security.iso_generation_evidence(uuid,uuid,timestamptz,timestamptz) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION security.iso_generation_evidence(uuid,uuid,timestamptz,timestamptz)
 TO openetrm_runtime,openetrm_risk_worker;
GRANT EXECUTE ON FUNCTION security.iso_generation_positions(uuid,uuid[],uuid[],uuid,timestamptz)
 TO openetrm_risk_worker;
COMMIT;
