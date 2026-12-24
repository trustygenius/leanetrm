-- module: power
-- A separately published link leaves all existing bookings and settlements intact.
BEGIN;
SET LOCAL search_path=pg_catalog;
SET LOCAL lock_timeout='5s';
SELECT 1 FROM security.epoch WHERE id FOR UPDATE;
SELECT pg_advisory_xact_lock(730849102);

ALTER TABLE trading.iso_generation_requests DROP CONSTRAINT iso_generation_requests_kind_check,
 ADD CONSTRAINT iso_generation_requests_kind_check
 CHECK(kind IN('book','award','instruction','available','meter','determine','operator_amount','bind_burn','burn'));

CREATE TABLE trading.iso_generation_fuel(
 catalog_id uuid NOT NULL, trade_id uuid NOT NULL, revision integer NOT NULL,
 profile_id uuid NOT NULL, burn_series uuid NOT NULL, publication_order integer NOT NULL,
 PRIMARY KEY(catalog_id,trade_id,revision), UNIQUE(catalog_id,burn_series),
 FOREIGN KEY(catalog_id,trade_id,revision) REFERENCES trading.iso_generation_trade_revisions(catalog_id,trade_id,revision),
 FOREIGN KEY(catalog_id,profile_id) REFERENCES desk.facility_profiles(catalog_id,id),
 FOREIGN KEY(catalog_id,burn_series) REFERENCES market_data.interval_series(catalog_id,id),
 FOREIGN KEY(catalog_id,publication_order) REFERENCES trading.publications(catalog_id,publication_order)
);
ALTER TABLE trading.iso_generation_fuel OWNER TO openetrm_security_owner;
ALTER TABLE trading.iso_generation_fuel ENABLE ROW LEVEL SECURITY;
ALTER TABLE trading.iso_generation_fuel FORCE ROW LEVEL SECURITY;
CREATE POLICY private_storage ON trading.iso_generation_fuel FOR SELECT TO openetrm_runtime USING(false);
CREATE POLICY owner_access ON trading.iso_generation_fuel FOR ALL TO openetrm_security_owner USING(true) WITH CHECK(true);
REVOKE ALL ON trading.iso_generation_fuel FROM PUBLIC;
GRANT SELECT ON trading.iso_generation_fuel TO openetrm_runtime;
CREATE TRIGGER immutable_record BEFORE UPDATE OR DELETE ON trading.iso_generation_fuel
 FOR EACH ROW EXECUTE FUNCTION market_data.guard_knowledge_receipt();

-- Extend the existing receipt and native-grid checks. Refuse a changed upgrade target.
DO $upgrade$
DECLARE body text; marker text; replacement text;
BEGIN
 body:=pg_get_functiondef('security.iso_generation_replay(uuid,uuid,text,text)'::regprocedure);
 marker:=$old$action NOT IN('book','award','instruction','available','meter')$old$;
 IF array_length(string_to_array(body,marker),1) IS DISTINCT FROM 2 THEN RAISE EXCEPTION 'iso_generation_replay_upgrade';END IF;
 replacement:=$new$action NOT IN('book','award','instruction','available','meter','burn','bind_burn')$new$;
 body:=replace(body,marker,replacement);
 marker:=$old$SELECT * INTO prior FROM trading.iso_generation_requests$old$;
 IF array_length(string_to_array(body,marker),1) IS DISTINCT FROM 2 THEN RAISE EXCEPTION 'iso_generation_replay_upgrade';END IF;
 EXECUTE replace(body,marker,$new$IF action IN('burn','bind_burn') THEN PERFORM physical.power_operating_scope(catalog,false);END IF;
 $new$||marker);

 body:=pg_get_functiondef('security.iso_generation_record(uuid,uuid,text,uuid,text,date,text,text,text,timestamptz[],text[])'::regprocedure);
 marker:=$old$step:=CASE WHEN action='award' THEN interval '1 hour'$old$;
 IF array_length(string_to_array(body,marker),1) IS DISTINCT FROM 2 THEN RAISE EXCEPTION 'iso_generation_record_upgrade';END IF;
 EXECUTE replace(body,marker,$new$IF action='burn' THEN
  SELECT b.burn_series INTO series FROM trading.iso_generation_fuel b
   WHERE(b.catalog_id,b.trade_id,b.revision)=(catalog,trade,r.revision);
  IF series IS NULL THEN RAISE EXCEPTION 'iso_generation_burn';END IF;
 ELSIF series IS NULL THEN RAISE EXCEPTION 'iso_generation_input';END IF;
 step:=CASE WHEN action IN('award','burn') THEN interval '1 hour'$new$);
END$upgrade$;

-- The existing deferred trigger checks the command and the actual delta at commit.
CREATE OR REPLACE FUNCTION security.iso_generation_require_receipt() RETURNS trigger
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog AS $$
BEGIN
 IF EXISTS(
  SELECT FROM (
   SELECT t.trade_id,CASE NEW.series_id WHEN t.award_series THEN 'award' WHEN t.instruction_series THEN 'instruction'
     WHEN t.available_series THEN 'available' ELSE 'meter' END AS kind
   FROM trading.iso_generation_trade_revisions t WHERE t.catalog_id=NEW.catalog_id
    AND NEW.series_id IN(t.award_series,t.instruction_series,t.available_series,t.meter_series)
   UNION ALL
   SELECT b.trade_id,'burn' FROM trading.iso_generation_fuel b
    WHERE (b.catalog_id,b.burn_series)=(NEW.catalog_id,NEW.series_id)
  ) bound WHERE NOT EXISTS(
   SELECT FROM trading.iso_generation_requests r
   WHERE (r.catalog_id,r.trade_id,r.actor_id,r.request_id,r.kind)=
    (NEW.catalog_id,bound.trade_id,NEW.actor_id,NEW.request_id,bound.kind)
    AND r.outcome->>'seriesId'=NEW.series_id::text AND r.outcome->>'revision'=NEW.revision::text
    AND r.outcome->>'intervals'=NEW.interval_count::text))
 THEN RAISE EXCEPTION 'iso_generation_series_conflict';END IF;
 RETURN NULL;
END$$;

CREATE FUNCTION security.iso_generation_bind_burn(catalog uuid,req uuid,digest text,trade uuid,profile uuid,series uuid)
RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog AS $$
DECLARE actor uuid; result jsonb; rev integer; pub integer; prior trading.iso_generation_fuel;
BEGIN
 PERFORM security.iso_ftr_scope(catalog,'AmendTrade',true);
 PERFORM pg_advisory_xact_lock(730849102);
 result:=security.iso_generation_replay(catalog,req,'bind_burn',digest);
 IF result IS NOT NULL THEN RETURN result;END IF;
 actor:=security.iso_ftr_scope(catalog,'AmendTrade',true);
 IF trade IS NULL OR jsonb_array_length(security.iso_generation_positions(catalog,'{}','{}',trade,NULL))<>1
 THEN RAISE EXCEPTION 'iso_generation_denied' USING ERRCODE='42501';END IF;
 SELECT t.revision,jsonb_build_object('assignment',p.input_assignment,'fuel',v.fuel_quantity_code,
   'definitionRevisionId',i.definition_revision_id,'deliveryFrom',i.delivery_from,
   'referenceCatalogId',i.reference_catalog_id,'referenceRevisionId',i.reference_revision_id)
 INTO rev,result FROM trading.iso_generation_trade_revisions t
 JOIN trading.iso_generation_instruments i USING(catalog_id,instrument_id)
 JOIN ref_data.iso_markets m ON(m.catalog_id,m.revision_id,m.code)=(i.reference_catalog_id,i.reference_revision_id,i.market_code)
 JOIN desk.facility_profiles p ON(p.catalog_id,p.id,p.definition_id)=(catalog,profile,i.definition_revision_id)
 JOIN physical.power_operating_facility_versions v ON(v.catalog_id,v.facility_id,v.version)=(catalog,p.plant_id,p.plant_version)
 JOIN market_data.interval_series s ON(s.catalog_id,s.id)=(catalog,series)
 WHERE (t.catalog_id,t.trade_id)=(catalog,trade) AND p.effective_at<=clock_timestamp()
  AND (v.kind,v.facility_code,v.reference_catalog_id,v.reference_revision_id,v.energy_quantity_code)=
   ('thermal',i.resource,i.reference_catalog_id,i.reference_revision_id,m.energy_quantity_code)
  AND v.effective_from<=security.ppa_day_start(i.reference_catalog_id,i.reference_revision_id,m.clock_code,i.delivery_from)
  AND v.effective_to>=security.ppa_day_start(i.reference_catalog_id,i.reference_revision_id,m.clock_code,i.delivery_to)
  AND (s.kind,s.interval_minutes,s.reference_catalog_id,s.reference_revision_id,s.clock_code,s.quantity_code)=
   ('metered_energy',60,i.reference_catalog_id,i.reference_revision_id,m.clock_code,v.fuel_quantity_code);
 IF rev IS NULL THEN RAISE EXCEPTION 'iso_generation_burn';END IF;
 SELECT * INTO prior FROM trading.iso_generation_fuel b
 WHERE (b.catalog_id,b.trade_id,b.revision)=(catalog,trade,rev);
 IF FOUND THEN
  IF (prior.burn_series,prior.profile_id)<>(series,profile) THEN RAISE EXCEPTION 'iso_generation_series_conflict';END IF;
 ELSE
  -- A pre-populated meter would import readings without generation receipts.
  IF EXISTS(SELECT FROM trading.iso_generation_fuel b WHERE (b.catalog_id,b.burn_series)=(catalog,series))
   OR EXISTS(SELECT FROM market_data.interval_series_revisions h WHERE(h.catalog_id,h.series_id)=(catalog,series))
  THEN RAISE EXCEPTION 'iso_generation_series_conflict';END IF;
  SELECT coalesce(max(publication_order),0)+1 INTO pub FROM trading.publications WHERE catalog_id=catalog;
  INSERT INTO trading.publications VALUES(catalog,pub,pg_current_xact_id());
  INSERT INTO trading.iso_generation_fuel VALUES(catalog,trade,rev,profile,series,pub);
 END IF;
 result:=result||jsonb_build_object('requestId',req,'tradeId',trade,'profileId',profile,'burnSeries',series);
 INSERT INTO trading.iso_generation_requests VALUES(catalog,actor,req,trade,rev,'bind_burn',digest,NULL,NULL,result,clock_timestamp());
 RETURN security.iso_generation_replay(catalog,req,'bind_burn',digest);
END$$;

CREATE FUNCTION security.iso_generation_fuel_terms(catalog uuid,trade uuid,first_at timestamptz,last_at timestamptz) RETURNS jsonb
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog AS $$
DECLARE result jsonb; cutoff timestamptz; facts jsonb; r trading.iso_generation_trade_revisions;
BEGIN
 PERFORM physical.power_operating_scope(catalog,false);
 SELECT k.known_at INTO cutoff FROM security.request_contexts c
 JOIN security.operation_knowledge k ON(k.catalog_id,k.id)=(c.market_catalog_id,c.market_context_id)
 WHERE c.backend_pid=pg_backend_pid() AND c.transaction_id=pg_current_xact_id_if_assigned()
  AND c.runtime_login=session_user AND c.market_catalog_id=catalog;
 IF cutoff IS NULL OR first_at IS NULL OR last_at IS NULL OR first_at>=last_at OR last_at-first_at>interval '50 hours'
 THEN RAISE EXCEPTION 'iso_generation_window';END IF;
 IF trade IS NULL OR jsonb_array_length(security.iso_generation_positions(catalog,'{}','{}',trade,NULL))<>1
 THEN RAISE EXCEPTION 'iso_generation_denied' USING ERRCODE='42501';END IF;
 SELECT jsonb_build_object('profileId',p.id,'plantId',p.plant_id,'plantVersion',p.plant_version,
   'assignment',p.input_assignment,'burnSeries',b.burn_series,'fuel',v.fuel_quantity_code,
   'heatRate',v.parameters->>'consumptionHeatRate','knownAt',k.known_from)
 INTO result FROM trading.iso_generation_fuel b
 JOIN trading.knowledge_receipts k USING(catalog_id,publication_order)
 JOIN desk.facility_profiles p ON(p.catalog_id,p.id)=(catalog,b.profile_id)
 JOIN physical.power_operating_facility_versions v ON(v.catalog_id,v.facility_id,v.version)=(catalog,p.plant_id,p.plant_version)
 WHERE (b.catalog_id,b.trade_id)=(catalog,trade) AND security.iso_ftr_visible(catalog,b.publication_order)
  AND security.trading_visible(catalog,p.publication_order,p.effective_at)
  AND security.iso_ftr_visible(catalog,v.publication_order);
 IF result IS NULL THEN RAISE EXCEPTION 'iso_generation_burn';END IF;
 SELECT * INTO STRICT r FROM trading.iso_generation_trade_revisions t WHERE(t.catalog_id,t.trade_id)=(catalog,trade);
 -- Rank after knowledge selection, before dropping withdrawals. Use one cut for all three series.
 SELECT coalesce(jsonb_agg(to_jsonb(h) ORDER BY h.start_at,h.kind),'[]') INTO facts
 FROM (
  SELECT DISTINCT ON(v.series_id,v.starts_at) v.series_id,v.starts_at start_at,v.ends_at end_at,v.revision,
   trim_scale(v.value)::text amount,k.known_from,source.kind
  FROM (VALUES(r.award_series,'award'),(r.available_series,'available'),((result->>'burnSeries')::uuid,'burn')) source(id,kind)
  JOIN market_data.interval_series_values v ON(v.catalog_id,v.series_id)=(catalog,source.id)
  JOIN market_data.interval_series_revisions h USING(catalog_id,series_id,revision)
  JOIN market_data.interval_series_knowledge_receipts k USING(catalog_id,publication_order,publication_xid)
  WHERE v.starts_at>=first_at AND v.starts_at<last_at AND k.known_from<=cutoff
  ORDER BY v.series_id,v.starts_at,k.known_from DESC,v.revision DESC
 ) h;
 RETURN result||jsonb_build_object('facts',facts,'cutoff',cutoff);
END$$;

DO $access$
DECLARE f regprocedure;
BEGIN
 FOREACH f IN ARRAY ARRAY[
  'security.iso_generation_bind_burn(uuid,uuid,text,uuid,uuid,uuid)'::regprocedure,
  'security.iso_generation_fuel_terms(uuid,uuid,timestamptz,timestamptz)'::regprocedure
 ] LOOP
  EXECUTE format('ALTER FUNCTION %s OWNER TO openetrm_security_owner',f);
  EXECUTE format('REVOKE ALL ON FUNCTION %s FROM PUBLIC',f);
  EXECUTE format('GRANT EXECUTE ON FUNCTION %s TO openetrm_runtime',f);
 END LOOP;
END$access$;
COMMIT;
