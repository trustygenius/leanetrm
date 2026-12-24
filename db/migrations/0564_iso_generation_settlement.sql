-- module: power
-- A generation settlement is an explicit publication. Keep each native line
-- readable with its original quantities, prices and source revisions.
BEGIN;
SET LOCAL search_path=pg_catalog;
SET LOCAL lock_timeout='5s';
SELECT 1 FROM security.epoch WHERE id FOR UPDATE;
SELECT pg_advisory_xact_lock(730849102);

ALTER TABLE trading.iso_generation_requests DROP CONSTRAINT iso_generation_requests_kind_check,
 ADD CONSTRAINT iso_generation_requests_kind_check
 CHECK(kind IN('book','award','instruction','available','meter','determine'));

CREATE TABLE settlement_data.iso_generation_determinations(
 catalog_id uuid NOT NULL, id uuid NOT NULL, trade_id uuid NOT NULL, revision integer NOT NULL,
 binding_id uuid NOT NULL, operating_date date NOT NULL CHECK(isfinite(operating_date)),
 sequence_no integer NOT NULL CHECK(sequence_no>0),
 input_sha256 text NOT NULL CHECK(input_sha256 ~ '^[0-9a-f]{64}$'),
 valuation_at ref_data.instant NOT NULL, known_at ref_data.instant NOT NULL,
 da_version text NOT NULL, rt_version text NOT NULL,
 totals jsonb NOT NULL CHECK(jsonb_typeof(totals)='object'),
 changes jsonb NOT NULL CHECK(jsonb_typeof(changes)='array'),
 actor_id uuid NOT NULL REFERENCES security.principals(id), recorded_at ref_data.instant NOT NULL,
 publication_order integer NOT NULL,
 PRIMARY KEY(catalog_id,id),
 UNIQUE(catalog_id,trade_id,binding_id,operating_date,sequence_no),
 FOREIGN KEY(catalog_id,trade_id,revision) REFERENCES trading.iso_generation_trade_revisions(catalog_id,trade_id,revision),
 FOREIGN KEY(catalog_id,binding_id) REFERENCES trading.iso_generation_trade_revisions(catalog_id,binding_id),
 FOREIGN KEY(catalog_id,publication_order) REFERENCES trading.publications(catalog_id,publication_order)
);

CREATE TABLE settlement_data.iso_generation_lines(
 catalog_id uuid NOT NULL, determination_id uuid NOT NULL, starts_at ref_data.instant NOT NULL,
 side text NOT NULL CHECK(side IN('day_ahead','deviation')), line jsonb NOT NULL,
 PRIMARY KEY(catalog_id,determination_id,starts_at,side),
 FOREIGN KEY(catalog_id,determination_id) REFERENCES settlement_data.iso_generation_determinations(catalog_id,id),
 CHECK(jsonb_typeof(line)='object' AND line ?& ARRAY['state','reason','amount','price','award','meter','instruction','available']
   AND line->>'state' IS NOT NULL AND line->>'state' IN('realised','estimated','gap')
   AND (line->>'state'='gap')=(line->>'amount' IS NULL)
   AND (line->>'state'='gap')=(line->>'reason' IS NOT NULL))
);

DO $storage$
DECLARE tbl text;
BEGIN
 FOREACH tbl IN ARRAY ARRAY['iso_generation_determinations','iso_generation_lines'] LOOP
  EXECUTE format('ALTER TABLE settlement_data.%I OWNER TO openetrm_security_owner',tbl);
  EXECUTE format('ALTER TABLE settlement_data.%I ENABLE ROW LEVEL SECURITY',tbl);
  EXECUTE format('ALTER TABLE settlement_data.%I FORCE ROW LEVEL SECURITY',tbl);
  EXECUTE format('CREATE POLICY private_storage ON settlement_data.%I FOR SELECT TO openetrm_runtime USING(false)',tbl);
  EXECUTE format('CREATE POLICY owner_access ON settlement_data.%I FOR ALL TO openetrm_security_owner USING(true) WITH CHECK(true)',tbl);
  EXECUTE format('REVOKE ALL ON settlement_data.%I FROM PUBLIC',tbl);
  EXECUTE format('GRANT SELECT ON settlement_data.%I TO openetrm_runtime',tbl);
  EXECUTE format('CREATE TRIGGER immutable_record BEFORE UPDATE OR DELETE ON settlement_data.%I FOR EACH ROW EXECUTE FUNCTION market_data.guard_knowledge_receipt()',tbl);
 END LOOP;
END$storage$;

-- A comparison uses the same certified cut and native roles as the generator.
-- It may never change the booked settlement node or enter a determination.
CREATE FUNCTION security.iso_generation_reference(catalog uuid,trade uuid,node uuid,first_day date,last_day date,
 first_at timestamptz,last_at timestamptz) RETURNS jsonb
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog SET TimeZone='UTC' AS $$
DECLARE cutoff timestamptz; through_order integer; da uuid[]; rt uuid[]; prices jsonb;
BEGIN
 PERFORM security.iso_ftr_scope(catalog,'ReadTrades',false);
 SELECT k.known_at,t.known_through INTO cutoff,through_order
 FROM security.request_contexts c JOIN security.operation_knowledge k
 ON (k.catalog_id,k.id)=(c.market_catalog_id,c.market_context_id)
 JOIN security.operation_trading t ON(t.catalog_id,t.context_id)=(k.catalog_id,k.id)
 WHERE c.backend_pid=pg_backend_pid() AND c.transaction_id=pg_current_xact_id_if_assigned()
  AND c.runtime_login=session_user AND c.market_catalog_id=catalog;
 IF cutoff IS NULL OR through_order IS NULL OR trade IS NULL OR first_at IS NULL OR last_at IS NULL
  OR first_at>=last_at OR last_at-first_at>interval '32 days'
  OR jsonb_array_length(security.iso_generation_positions(catalog,'{}','{}',trade,NULL))<>1
  OR NOT EXISTS(SELECT FROM trading.iso_generation_trade_revisions t
    JOIN trading.iso_generation_instruments i USING(catalog_id,instrument_id)
    JOIN market_data.iso_pricing_nodes n ON (n.catalog_id,n.iso_market_code,n.id)=(catalog,i.market_code,node)
    JOIN market_data.iso_network_models net ON(net.catalog_id,net.id)=(catalog,n.network_model_id)
    WHERE(t.catalog_id,t.trade_id)=(catalog,trade) AND i.node_id<>node
     AND (net.iso_reference_catalog_id,net.iso_reference_revision_id)=(i.reference_catalog_id,i.reference_revision_id)
     AND i.delivery_from<=first_day AND i.delivery_to>=last_day AND first_day<last_day
     AND n.active_from<=first_day AND (n.active_to IS NULL OR n.active_to>=last_day)
     AND net.effective_from<=first_day AND (net.effective_to IS NULL OR net.effective_to>=last_day)
     AND security.iso_ftr_visible(catalog,n.publication_order) AND security.iso_ftr_visible(catalog,net.publication_order))
 THEN RAISE EXCEPTION 'iso_generation_reference';END IF;

 SELECT array_agg(s.id) FILTER(WHERE s.market='DA'),array_agg(s.id) FILTER(WHERE s.market='RT') INTO da,rt
 FROM trading.iso_generation_trade_revisions t JOIN trading.iso_generation_instruments i USING(catalog_id,instrument_id)
 JOIN power_data.component_sources s ON(s.catalog_id,s.iso_reference_catalog_id,s.iso_reference_revision_id,s.iso_market_code,s.node_id)
  =(catalog,i.reference_catalog_id,i.reference_revision_id,i.market_code,node)
 WHERE(t.catalog_id,t.trade_id)=(catalog,trade)
  AND (s.market,s.series_role,s.interval_minutes) IN (('DA','da_hourly_lmp',60),('RT','rt_physical_interval_lmp',5))
  AND security.iso_ftr_visible(catalog,s.publication_order);
 IF cardinality(da)>1 OR cardinality(rt)>1 THEN
  RETURN jsonb_build_object('cutoff',cutoff,'ambiguousRole',CASE WHEN cardinality(da)>1 THEN 'DA' ELSE 'RT' END);
 END IF;
 WITH latest AS (
  SELECT DISTINCT ON(p.source_id,p.starts_at) p.source_id,p.starts_at,p.ends_at,p.batch_id,p.provider_revision,
   p.publication_order,k.known_from
  FROM power_data.component_prices p JOIN trading.knowledge_receipts k USING(catalog_id,publication_order)
  WHERE p.catalog_id=catalog AND p.source_id IN(da[1],rt[1]) AND p.price_measure='total_lmp'
   AND p.starts_at>=first_at AND p.starts_at<last_at AND p.publication_order<=through_order AND k.known_from<=cutoff
  ORDER BY p.source_id,p.starts_at,p.provider_revision DESC,p.publication_order DESC
 ), components AS (
  SELECT a.source_id IS NOT DISTINCT FROM da[1] AS day_ahead,a.starts_at,a.ends_at,a.batch_id,a.provider_revision,a.known_from,
   jsonb_object_agg(p.price_measure,trim_scale(p.price)::text) AS measures
  FROM latest a JOIN power_data.component_prices p
   ON (p.catalog_id,p.source_id,p.batch_id,p.starts_at,p.ends_at,p.provider_revision,p.publication_order)
     =(catalog,a.source_id,a.batch_id,a.starts_at,a.ends_at,a.provider_revision,a.publication_order)
  GROUP BY a.source_id,a.starts_at,a.ends_at,a.batch_id,a.provider_revision,a.known_from
 )
 SELECT coalesce(jsonb_agg(to_jsonb(c) ORDER BY c.starts_at,c.day_ahead),'[]') INTO prices FROM components c;
 RETURN jsonb_build_object('prices',prices,'cutoff',cutoff);
END$$;

CREATE FUNCTION security.iso_generation_history(catalog uuid,trade uuid,first_day date,last_day date) RETURNS jsonb
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog SET TimeZone='UTC' AS $$
BEGIN
 IF trade IS NULL OR first_day IS NULL OR last_day IS NULL OR last_day-first_day NOT BETWEEN 1 AND 31
  OR jsonb_array_length(security.iso_generation_positions(catalog,'{}','{}',trade,NULL))<>1
 THEN RAISE EXCEPTION 'iso_generation_window';END IF;
 RETURN (SELECT coalesce(jsonb_agg(jsonb_build_object('operatingDate',d.operating_date,'sequence',d.sequence_no,
   'valuationAt',d.valuation_at,'knownAt',d.known_at,'inputSha256',d.input_sha256,'totals',d.totals)
   ORDER BY d.operating_date,d.sequence_no DESC),'[]')
  FROM settlement_data.iso_generation_determinations d
  WHERE (d.catalog_id,d.trade_id)=(catalog,trade) AND d.operating_date>=first_day AND d.operating_date<last_day
   AND security.iso_ftr_visible(catalog,d.publication_order));
END$$;

-- Read the original document directly, even if its pricing implementation has since changed.
CREATE FUNCTION security.iso_generation_receipt(catalog uuid,trade uuid,op_day date,seq integer) RETURNS jsonb
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog SET TimeZone='UTC' AS $$
DECLARE d settlement_data.iso_generation_determinations;
BEGIN
 IF trade IS NULL OR jsonb_array_length(security.iso_generation_positions(catalog,'{}','{}',trade,NULL))<>1
 THEN RAISE EXCEPTION 'iso_generation_denied' USING ERRCODE='42501';END IF;
 SELECT * INTO d FROM settlement_data.iso_generation_determinations h
 WHERE(h.catalog_id,h.trade_id,h.operating_date)=(catalog,trade,op_day) AND (seq IS NULL OR h.sequence_no=seq)
  AND security.iso_ftr_visible(catalog,h.publication_order) ORDER BY h.sequence_no DESC LIMIT 1;
 IF NOT FOUND THEN RETURN 'null'::jsonb;END IF;
 RETURN jsonb_build_object('id',d.id,'tradeId',trade,'bindingId',d.binding_id,'revision',d.revision,
  'operatingDate',op_day,'sequence',d.sequence_no,'inputSha256',d.input_sha256,'daVersion',d.da_version,
  'rtVersion',d.rt_version,'knownAt',d.known_at,'valuationAt',d.valuation_at,'recordedAt',d.recorded_at,
  'actorId',d.actor_id,'totals',d.totals,'changes',d.changes,
  'lines',(SELECT jsonb_agg(l.line ORDER BY l.starts_at,l.side) FROM settlement_data.iso_generation_lines l
     WHERE(l.catalog_id,l.determination_id)=(catalog,d.id)));
END$$;

CREATE FUNCTION security.iso_generation_determination_replay(catalog uuid,req uuid,digest text) RETURNS jsonb
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog AS $$
DECLARE actor uuid; prior trading.iso_generation_requests;
BEGIN
 actor:=security.iso_ftr_scope(catalog,'AmendTrade',true);
 PERFORM security.iso_ftr_scope(catalog,'ReadTrades',false);
 IF req IS NULL OR req='00000000-0000-0000-0000-000000000000' OR digest IS NULL OR digest !~ '^[0-9a-f]{64}$'
 THEN RAISE EXCEPTION 'iso_generation_input';END IF;
 SELECT * INTO prior FROM trading.iso_generation_requests r WHERE(r.catalog_id,r.actor_id,r.request_id)=(catalog,actor,req);
 IF NOT FOUND THEN RETURN NULL;END IF;
 IF prior.kind<>'determine' OR prior.command_hash<>digest THEN RAISE EXCEPTION 'iso_generation_request_conflict';END IF;
 IF jsonb_array_length(security.iso_generation_positions(catalog,'{}','{}',prior.trade_id,NULL))<>1
 THEN RAISE EXCEPTION 'iso_generation_denied' USING ERRCODE='42501';END IF;
 RETURN prior.outcome;
END$$;

CREATE FUNCTION security.iso_generation_determine(catalog uuid,req uuid,digest text,payload jsonb) RETURNS jsonb
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog SET TimeZone='UTC' AS $$
DECLARE
 actor uuid; result jsonb; current_head settlement_data.iso_generation_determinations;
 trade uuid:=(payload->>'tradeId')::uuid; binding uuid:=(payload->>'bindingId')::uuid;
 rev integer:=(payload->>'revision')::integer; op_day date:=(payload->>'operatingDate')::date;
 at_time timestamptz:=(payload->>'valuationAt')::timestamptz; cutoff timestamptz:=(payload->>'knownAt')::timestamptz;
 input_hash text:=payload->>'inputSha256'; day_start timestamptz; day_end timestamptz;
 pub integer; seq integer; det_id uuid; hours integer;
BEGIN
 PERFORM security.iso_ftr_scope(catalog,'AmendTrade',true);
 -- The trading publication lock also serializes request IDs with all generation fact writes.
 PERFORM pg_advisory_xact_lock(730849102);
 result:=security.iso_generation_determination_replay(catalog,req,digest);
 IF result IS NOT NULL THEN RETURN result;END IF;
 actor:=security.iso_ftr_scope(catalog,'AmendTrade',true);
 IF trade IS NULL OR jsonb_array_length(security.iso_generation_positions(catalog,'{}','{}',trade,NULL))<>1
 THEN RAISE EXCEPTION 'iso_generation_denied' USING ERRCODE='42501';END IF;
 SELECT security.ppa_day_start(i.reference_catalog_id,i.reference_revision_id,m.clock_code,op_day),
        security.ppa_day_start(i.reference_catalog_id,i.reference_revision_id,m.clock_code,op_day+1)
 INTO day_start,day_end FROM trading.iso_generation_trade_revisions t
 JOIN trading.iso_generation_instruments i USING(catalog_id,instrument_id)
 JOIN ref_data.iso_markets m ON(m.catalog_id,m.revision_id,m.code)=(i.reference_catalog_id,i.reference_revision_id,i.market_code)
 WHERE(t.catalog_id,t.trade_id,t.revision,t.binding_id)=(catalog,trade,rev,binding)
   AND op_day>=i.delivery_from AND op_day<i.delivery_to;
 IF day_start IS NULL OR day_end IS NULL OR at_time IS NULL OR cutoff IS NULL
  OR day_end>at_time OR day_end>cutoff OR greatest(at_time,cutoff)>clock_timestamp()
 THEN RAISE EXCEPTION 'iso_generation_open';END IF;

 SELECT * INTO current_head FROM settlement_data.iso_generation_determinations d
 WHERE(d.catalog_id,d.trade_id,d.binding_id,d.operating_date)=(catalog,trade,binding,op_day)
 ORDER BY d.sequence_no DESC LIMIT 1;
 seq:=coalesce(current_head.sequence_no,0);
 IF input_hash=current_head.input_sha256 THEN
  -- Equal identity comes first, even for an earlier valuation of the same facts.
  IF payload->'totals' IS DISTINCT FROM current_head.totals THEN RAISE EXCEPTION 'iso_generation_input';END IF;
 ELSE
  IF cutoff<current_head.known_at OR at_time<current_head.valuation_at OR
    (payload->>'previous')::integer IS DISTINCT FROM seq
  THEN RAISE EXCEPTION 'iso_generation_order_conflict';END IF;
  hours:=extract(epoch FROM day_end-day_start)/3600;
  IF hours NOT BETWEEN 23 AND 25 OR jsonb_array_length(payload->'lines') IS DISTINCT FROM hours*13
   OR (payload#>>'{totals,hours}')::integer IS DISTINCT FROM hours
   OR (payload#>>'{totals,intervals}')::integer IS DISTINCT FROM hours*12
   OR (payload#>>'{totals,gaps}')::integer IS DISTINCT FROM
     (SELECT count(*) FROM jsonb_array_elements(payload->'lines') l WHERE l->>'state'='gap')
   OR EXISTS(SELECT FROM jsonb_array_elements(payload->'lines') l
     CROSS JOIN LATERAL (SELECT (l->>'start')::timestamptz s,(l->>'end')::timestamptz e,
       CASE l->>'side' WHEN 'day_ahead' THEN interval '1 hour' ELSE interval '5 minutes' END step) span
     WHERE s IS NULL OR e IS NULL OR s<day_start OR e>day_end OR e-s<>step OR date_bin(step,s,day_start)<>s
       OR l->>'referencePrice' IS NOT NULL OR l->>'basis' IS NOT NULL)
  THEN RAISE EXCEPTION 'iso_generation_input';END IF;
  seq:=seq+1;
  SELECT coalesce(max(publication_order),0)+1 INTO pub FROM trading.publications WHERE catalog_id=catalog;
  INSERT INTO trading.publications VALUES(catalog,pub,pg_current_xact_id());
  det_id:=gen_random_uuid();
  INSERT INTO settlement_data.iso_generation_determinations VALUES(
    catalog,det_id,trade,rev,binding,op_day,seq,input_hash,at_time,cutoff,payload->>'daVersion',payload->>'rtVersion',
    payload->'totals',payload->'changes',actor,clock_timestamp(),pub);
  INSERT INTO settlement_data.iso_generation_lines
    SELECT catalog,det_id,(l->>'start')::timestamptz,l->>'side',l FROM jsonb_array_elements(payload->'lines') l;
 END IF;
 result:=jsonb_build_object('tradeId',trade,'operatingDate',op_day,'sequence',seq);
 INSERT INTO trading.iso_generation_requests VALUES(catalog,actor,req,trade,rev,'determine',digest,NULL,NULL,result,clock_timestamp());
 PERFORM security.iso_ftr_scope(catalog,'AmendTrade',true);
 RETURN result;
END$$;

DO $access$
DECLARE f regprocedure;
BEGIN
 FOREACH f IN ARRAY ARRAY[
  'security.iso_generation_reference(uuid,uuid,uuid,date,date,timestamptz,timestamptz)'::regprocedure,
  'security.iso_generation_history(uuid,uuid,date,date)'::regprocedure,
  'security.iso_generation_receipt(uuid,uuid,date,integer)'::regprocedure,
  'security.iso_generation_determination_replay(uuid,uuid,text)'::regprocedure,
  'security.iso_generation_determine(uuid,uuid,text,jsonb)'::regprocedure
 ] LOOP
  EXECUTE format('ALTER FUNCTION %s OWNER TO openetrm_security_owner',f);
  EXECUTE format('REVOKE ALL ON FUNCTION %s FROM PUBLIC',f);
  EXECUTE format('GRANT EXECUTE ON FUNCTION %s TO openetrm_runtime',f);
 END LOOP;
END$access$;
COMMIT;
