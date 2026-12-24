-- module: power
-- Supplemental holder terms. Existing operating and generation bookings stay immutable.
BEGIN;
SET LOCAL search_path=pg_catalog;
SET LOCAL lock_timeout='5s';
SELECT 1 FROM security.epoch WHERE id FOR UPDATE;
SELECT pg_advisory_xact_lock(730849102);

CREATE TABLE trading.thermal_delivery_links(
 catalog_id uuid NOT NULL, toll_id uuid NOT NULL, toll_revision integer NOT NULL,
 generation_id uuid NOT NULL, generation_revision integer NOT NULL,
 starts_at ref_data.instant NOT NULL, ends_at ref_data.instant NOT NULL,
 PRIMARY KEY(catalog_id,toll_id), UNIQUE(catalog_id,generation_id), CHECK(starts_at<ends_at),
 FOREIGN KEY(catalog_id,toll_id,toll_revision) REFERENCES trading_ledger.operating_trade_revisions(catalog_id,trade_id,revision),
 FOREIGN KEY(catalog_id,generation_id,generation_revision) REFERENCES trading.iso_generation_fuel(catalog_id,trade_id,revision)
);

-- Each terms revision replaces the complete selection for the original horizon.
-- Outage and start revisions replace just their half-open native spans.
CREATE TABLE trading.thermal_delivery_revisions(
 catalog_id uuid NOT NULL, toll_id uuid NOT NULL, kind text NOT NULL CHECK(kind IN ('link','outage','start')),
 version integer NOT NULL CHECK(version>0), starts_at ref_data.instant NOT NULL, ends_at ref_data.instant NOT NULL,
 actor_id uuid NOT NULL REFERENCES security.principals(id), request_id uuid NOT NULL,
 command_hash text NOT NULL CHECK(command_hash ~ '^[0-9a-f]{64}$'), command jsonb NOT NULL, outcome jsonb NOT NULL,
 publication_order integer NOT NULL, CHECK(starts_at<ends_at),
 PRIMARY KEY(catalog_id,toll_id,kind,version), UNIQUE(catalog_id,actor_id,request_id),
 FOREIGN KEY(catalog_id,toll_id) REFERENCES trading.thermal_delivery_links(catalog_id,toll_id),
 FOREIGN KEY(catalog_id,publication_order) REFERENCES trading.publications(catalog_id,publication_order)
);
-- Obligation ownership, quantity history and day geometry are resolved by the delivery reader.
CREATE TABLE trading.thermal_delivery_supply(
 catalog_id uuid NOT NULL, toll_id uuid NOT NULL, kind text NOT NULL CHECK(kind='link'), version integer NOT NULL,
 gas_day date NOT NULL, obligation_id uuid NOT NULL,
 PRIMARY KEY(catalog_id,toll_id,version,gas_day,obligation_id),
 FOREIGN KEY(catalog_id,toll_id,kind,version) REFERENCES trading.thermal_delivery_revisions(catalog_id,toll_id,kind,version)
);

DO $storage$
DECLARE tbl text;
BEGIN
 FOREACH tbl IN ARRAY ARRAY['thermal_delivery_links','thermal_delivery_revisions','thermal_delivery_supply'] LOOP
  EXECUTE format('ALTER TABLE trading.%I OWNER TO openetrm_security_owner',tbl);
  EXECUTE format('ALTER TABLE trading.%I ENABLE ROW LEVEL SECURITY',tbl);
  EXECUTE format('ALTER TABLE trading.%I FORCE ROW LEVEL SECURITY',tbl);
  EXECUTE format('CREATE POLICY private_storage ON trading.%I FOR SELECT TO openetrm_runtime USING(false)',tbl);
  EXECUTE format('CREATE POLICY owner_access ON trading.%I FOR ALL TO openetrm_security_owner USING(true) WITH CHECK(true)',tbl);
  EXECUTE format('REVOKE ALL ON trading.%I FROM PUBLIC',tbl);
  EXECUTE format('GRANT SELECT ON trading.%I TO openetrm_runtime',tbl);
  EXECUTE format('CREATE TRIGGER immutable_record BEFORE UPDATE OR DELETE ON trading.%I FOR EACH ROW EXECUTE FUNCTION market_data.guard_knowledge_receipt()',tbl);
 END LOOP;
END$storage$;

CREATE FUNCTION security.thermal_delivery_scope(catalog uuid,toll uuid,generation uuid,writing boolean) RETURNS uuid
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog SET TimeZone='UTC' AS $$
DECLARE actor uuid;
BEGIN
 actor:=security.iso_ftr_scope(catalog,CASE WHEN writing THEN 'AmendTrade' ELSE 'ReadTrades' END,writing);
 PERFORM physical.power_operating_scope(catalog,false);
 PERFORM security.operating_booking_scope(catalog,false);
 IF toll IS NULL OR generation IS NULL OR jsonb_array_length(security.iso_generation_positions(catalog,'{}','{}',generation,NULL))<>1
  OR NOT EXISTS(SELECT FROM trading.operating_trade_revisions r JOIN trading.power_operating_instruments i USING(catalog_id,instrument_id)
   WHERE (r.catalog_id,r.trade_id)=(catalog,toll) AND security.market_fact_visible(catalog,i.definition_revision_id,NULL)
   AND security.reference_access(i.reference_catalog_id,'ReadMarketData')
   AND security.reference_version_visible(i.reference_catalog_id,i.reference_revision_id))
 THEN RAISE EXCEPTION 'thermal_toll_delivery_denied' USING ERRCODE='42501';END IF;
 IF NOT writing AND jsonb_array_length(security.operating_position_scope(catalog,'{}','{}',ARRAY[toll]))<>1
 THEN RAISE EXCEPTION 'thermal_toll_delivery_denied' USING ERRCODE='42501';END IF;
 RETURN actor;
END$$;

CREATE FUNCTION security.thermal_delivery_replay(catalog uuid,req uuid,action text,digest text) RETURNS jsonb
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog AS $$
DECLARE actor uuid; prior trading.thermal_delivery_revisions; generation uuid;
BEGIN
 actor:=security.iso_ftr_scope(catalog,'AmendTrade',true);
 IF req IS NULL OR req='00000000-0000-0000-0000-000000000000' OR digest IS NULL OR digest !~ '^[0-9a-f]{64}$'
  OR action IS NULL OR action NOT IN ('link','outage','start') THEN RAISE EXCEPTION 'thermal_toll_delivery_input';END IF;
 SELECT * INTO prior FROM trading.thermal_delivery_revisions r WHERE(r.catalog_id,r.actor_id,r.request_id)=(catalog,actor,req);
 IF NOT FOUND THEN RETURN NULL;END IF;
 SELECT l.generation_id INTO generation FROM trading.thermal_delivery_links l WHERE(l.catalog_id,l.toll_id)=(catalog,prior.toll_id);
 PERFORM security.thermal_delivery_scope(catalog,prior.toll_id,generation,true);
 IF (prior.kind,prior.command_hash)<>(action,digest) THEN RAISE EXCEPTION 'thermal_toll_delivery_conflict';END IF;
 RETURN prior.outcome;
END$$;

CREATE FUNCTION security.thermal_delivery_save(catalog uuid,action text,digest text,body jsonb) RETURNS jsonb
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog SET TimeZone='UTC' AS $$
DECLARE actor uuid; req uuid:=(body->>'requestId')::uuid; toll uuid:=(body->>'tollId')::uuid;
 generation uuid:=(body->>'generationId')::uuid; link trading.thermal_delivery_links; seq integer; pub integer;
 first_at timestamptz; last_at timestamptz; rating numeric; result jsonb; item jsonb;
BEGIN
 actor:=security.thermal_delivery_scope(catalog,toll,generation,true);
 PERFORM pg_advisory_xact_lock(730849102);
 result:=security.thermal_delivery_replay(catalog,req,action,digest);
 IF result IS NOT NULL THEN RETURN result;END IF;
 SELECT coalesce(max(r.version),0)+1 INTO seq FROM trading.thermal_delivery_revisions r
 WHERE (r.catalog_id,r.toll_id,r.kind)=(catalog,toll,action);
 IF jsonb_typeof(body->'expectedVersion') IS DISTINCT FROM 'number'
  OR (body->>'expectedVersion')::integer IS DISTINCT FROM seq-1 THEN RAISE EXCEPTION 'thermal_toll_delivery_conflict';END IF;
 SELECT * INTO link FROM trading.thermal_delivery_links l WHERE l.catalog_id=catalog AND (l.toll_id=toll OR l.generation_id=generation);
 IF FOUND AND (link.toll_id,link.generation_id)<>(toll,generation) THEN RAISE EXCEPTION 'thermal_toll_delivery_conflict';END IF;
 IF action='link' THEN
  SELECT h.delivery_from,h.delivery_to,(v.parameters->>'maximumOutputMw')::numeric INTO first_at,last_at,rating
  FROM trading.operating_trade_revisions r JOIN trading.power_operating_instruments h USING(catalog_id,instrument_id)
  JOIN physical.power_operating_facility_versions v ON (v.catalog_id,v.facility_id,v.version)=(catalog,h.facility_id,h.facility_version)
  JOIN trading.iso_generation_trade_revisions t ON (t.catalog_id,t.trade_id,t.book_id,t.legal_entity_id)=(catalog,generation,r.book_id,r.legal_entity_id)
  JOIN trading.iso_generation_instruments i ON (i.catalog_id,i.instrument_id)=(catalog,t.instrument_id)
  JOIN trading.iso_generation_fuel b ON (b.catalog_id,b.trade_id,b.revision)=(catalog,generation,t.revision)
  JOIN desk.facility_profiles p ON (p.catalog_id,p.id,p.plant_id,p.plant_version)=(catalog,b.profile_id,h.facility_id,h.facility_version)
  JOIN ref_data.iso_markets m ON (m.catalog_id,m.revision_id,m.code)=(i.reference_catalog_id,i.reference_revision_id,i.market_code)
  WHERE (r.catalog_id,r.trade_id)=(catalog,toll)
   AND (v.kind,v.reference_catalog_id,v.facility_code,v.clock_code,v.power_quantity_code,v.energy_quantity_code,h.currency_code)=
       ('thermal',i.reference_catalog_id,i.resource,m.clock_code,m.power_quantity_code,m.energy_quantity_code,m.currency_code)
   AND i.meter_range='net_output_nonnegative_v1' AND t.quantity=1
   AND h.delivery_from>=security.ppa_day_start(i.reference_catalog_id,i.reference_revision_id,m.clock_code,i.delivery_from)
   AND h.delivery_to<=security.ppa_day_start(i.reference_catalog_id,i.reference_revision_id,m.clock_code,i.delivery_to)
   AND date_trunc('hour',h.delivery_from)=h.delivery_from AND date_trunc('hour',h.delivery_to)=h.delivery_to
   AND h.terms#>>'{plan,valuation,perspective}'='resource_right_holder_v1'
   AND h.terms#>>'{plan,valuation,accessPrice}' IS NULL
   AND coalesce((h.terms#>>'{plan,valuation,variablePrice}')::numeric,0)>=0
   AND (h.terms#>>'{plan,thermalState,guaranteedStartupFuel}')::numeric=0
   AND (h.terms#>>'{plan,thermalState,guaranteedNoLoadFuelPerHour}')::numeric=0;
  IF rating IS NULL OR NOT physical.power_operating_keys(body,ARRAY['requestId','tollId','generationId','expectedVersion','fuelRule','monthlyFee','creditRate','contractedMw','supply'])
   OR jsonb_typeof(body->'monthlyFee') IS DISTINCT FROM 'string'
   OR jsonb_typeof(body->'contractedMw') IS DISTINCT FROM 'string'
   OR jsonb_typeof(body->'creditRate') NOT IN ('string','null')
   OR coalesce(body->>'fuelRule','') NOT IN ('guaranteed','metered')
   OR coalesce((trading.operating_decimal(body->>'monthlyFee'))[1],-1)<0
   OR coalesce((trading.operating_decimal(body->>'contractedMw'))[1],0)<=0 OR (body->>'contractedMw')::numeric>rating
   OR (body->>'creditRate' IS NOT NULL AND (trading.operating_decimal(body->>'creditRate'))[1]<0)
   OR jsonb_typeof(body->'supply') IS DISTINCT FROM 'array' OR jsonb_array_length(body->'supply')>4096
  THEN RAISE EXCEPTION 'thermal_toll_delivery_terms';END IF;
  IF link.toll_id IS NULL THEN
   INSERT INTO trading.thermal_delivery_links VALUES(catalog,toll,1,generation,1,first_at,last_at);
  END IF;
 ELSE
  first_at:=trading.operating_instant(body->>'from');
  last_at:=trading.operating_instant(body->>'to');
  IF link.toll_id IS NULL OR first_at IS NULL OR last_at IS NULL OR first_at>=last_at
   OR first_at<link.starts_at OR last_at>link.ends_at OR mod(extract(epoch FROM first_at),300)<>0
   OR mod(extract(epoch FROM last_at),300)<>0
   OR NOT physical.power_operating_keys(body,ARRAY['requestId','tollId','generationId','expectedVersion','from','to','source','cause','value'])
   OR jsonb_typeof(body->'source') IS DISTINCT FROM 'string' OR length(btrim(body->>'source')) NOT BETWEEN 1 AND 256
   OR body->>'source' !~ '[^[:space:]]' OR jsonb_typeof(body->'value') NOT IN ('string','null')
   OR (body->>'value' IS NOT NULL AND (trading.operating_decimal(body->>'value'))[1]<0)
   OR (action='start' AND (body->>'cause' IS NOT NULL OR date_trunc('hour',first_at)<>first_at OR last_at-first_at<>interval '1 hour'))
   OR (action='outage' AND coalesce(body->>'cause','') NOT IN ('owner_forced','planned','fuel_supply','dispatch','unspecified'))
  THEN RAISE EXCEPTION 'thermal_toll_delivery_evidence';END IF;
 END IF;
 SELECT coalesce(max(publication_order),0)+1 INTO pub FROM trading.publications WHERE catalog_id=catalog;
 INSERT INTO trading.publications VALUES(catalog,pub,pg_current_xact_id());
 result:=jsonb_build_object('requestId',req,'tollId',toll,'generationId',generation,'kind',action,'version',seq,
  'from',first_at,'to',last_at,'publication',pub);
 INSERT INTO trading.thermal_delivery_revisions VALUES(catalog,toll,action,seq,first_at,last_at,actor,req,digest,body,result,pub);
 IF action='link' THEN
  FOR item IN SELECT value FROM jsonb_array_elements(body->'supply') LOOP
   IF NOT physical.power_operating_keys(item,ARRAY['gasDay','obligationId'])
    OR jsonb_typeof(item->'gasDay') IS DISTINCT FROM 'string' OR jsonb_typeof(item->'obligationId') IS DISTINCT FROM 'string'
    OR (item->>'obligationId')::uuid='00000000-0000-0000-0000-000000000000'
   THEN RAISE EXCEPTION 'thermal_toll_delivery_supply';END IF;
   INSERT INTO trading.thermal_delivery_supply VALUES(catalog,toll,action,seq,(item->>'gasDay')::date,(item->>'obligationId')::uuid);
  END LOOP;
 END IF;
 RETURN result;
END$$;

CREATE FUNCTION security.thermal_delivery_history(catalog uuid,toll uuid,generation uuid) RETURNS jsonb
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog SET TimeZone='UTC' AS $$
DECLARE result jsonb;
BEGIN
 PERFORM security.thermal_delivery_scope(catalog,toll,generation,false);
 SELECT jsonb_agg(r.outcome||jsonb_build_object('knownAt',k.known_from,'command',r.command,
   'obligations',CASE WHEN r.kind='link' THEN coalesce((SELECT jsonb_agg(
      jsonb_build_object('gasDay',s.gas_day,'obligationId',s.obligation_id) ORDER BY s.gas_day,s.obligation_id)
    FROM trading.thermal_delivery_supply s WHERE(s.catalog_id,s.toll_id,s.version)=(catalog,toll,r.version)),'[]') END)
   ORDER BY r.publication_order)
 INTO result FROM trading.thermal_delivery_links l JOIN trading.thermal_delivery_revisions r USING(catalog_id,toll_id)
 JOIN trading.knowledge_receipts k ON (k.catalog_id,k.publication_order)=(r.catalog_id,r.publication_order)
 WHERE (l.catalog_id,l.toll_id,l.generation_id)=(catalog,toll,generation) AND security.iso_ftr_visible(catalog,r.publication_order);
 IF result IS NULL THEN RAISE EXCEPTION 'thermal_toll_delivery_unlinked';END IF;
 RETURN result;
END$$;

DO $grants$
DECLARE f regprocedure;
BEGIN
 FOREACH f IN ARRAY ARRAY['security.thermal_delivery_scope(uuid,uuid,uuid,boolean)'::regprocedure,
  'security.thermal_delivery_replay(uuid,uuid,text,text)'::regprocedure,
  'security.thermal_delivery_save(uuid,text,text,jsonb)'::regprocedure,
  'security.thermal_delivery_history(uuid,uuid,uuid)'::regprocedure] LOOP
  EXECUTE format('ALTER FUNCTION %s OWNER TO openetrm_security_owner',f);
  EXECUTE format('REVOKE ALL ON FUNCTION %s FROM PUBLIC',f);
  IF f<>'security.thermal_delivery_scope(uuid,uuid,uuid,boolean)'::regprocedure THEN
   EXECUTE format('GRANT EXECUTE ON FUNCTION %s TO openetrm_runtime',f);
  END IF;
 END LOOP;
END$grants$;
COMMIT;
