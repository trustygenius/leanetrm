-- module: gas
-- D604: Commercial gas storage facility activity allocations and statement provenance.
-- Allocates measured physical storage facility movements (trading.storage_facility_activities)
-- across explicitly linked commercial storage contracts with exact multi-contract conservation
-- (SUM(allocated) <= measured), own-trade read isolation, and optional statement adoption provenance.
BEGIN;
SET LOCAL search_path=pg_catalog;
SET LOCAL lock_timeout='5s';
SELECT 1 FROM security.epoch WHERE id=true FOR UPDATE;
SELECT pg_advisory_xact_lock(730849102);

CREATE TABLE trading.gas_storage_facility_allocation_plans(
 catalog_id uuid NOT NULL,id uuid NOT NULL,facility_id uuid NOT NULL,
 activity_business_key text NOT NULL CHECK(length(btrim(activity_business_key)) BETWEEN 1 AND 128),
 activity_id uuid NOT NULL,revision integer NOT NULL CHECK(revision>0),
 measured_quantity ref_data.exact_number NOT NULL CHECK(measured_quantity>=0 AND scale(measured_quantity)<=18),
 actor_id uuid NOT NULL REFERENCES security.principals(id),
 evidence text NOT NULL CHECK(length(btrim(evidence)) BETWEEN 1 AND 1024),
 publication_order integer NOT NULL,effective_at ref_data.instant NOT NULL,
 PRIMARY KEY(catalog_id,facility_id,activity_business_key,revision),UNIQUE(catalog_id,id),
 FOREIGN KEY(catalog_id,facility_id,activity_id) REFERENCES trading.storage_facility_activities(catalog_id,facility_id,id),
 FOREIGN KEY(catalog_id,publication_order) REFERENCES trading.publications(catalog_id,publication_order)
);
CREATE TABLE trading.gas_storage_facility_allocations(
 catalog_id uuid NOT NULL,plan_id uuid NOT NULL,instrument_id uuid NOT NULL,ordinal integer NOT NULL,
 quantity ref_data.exact_number NOT NULL CHECK(quantity>0 AND scale(quantity)<=18),
 PRIMARY KEY(catalog_id,plan_id,instrument_id,ordinal),
 FOREIGN KEY(catalog_id,plan_id) REFERENCES trading.gas_storage_facility_allocation_plans(catalog_id,id),
 FOREIGN KEY(catalog_id,instrument_id,ordinal) REFERENCES trading.gas_storage_days(catalog_id,instrument_id,ordinal)
);
CREATE INDEX gas_storage_facility_allocations_instrument_idx
 ON trading.gas_storage_facility_allocations(catalog_id,instrument_id,ordinal);
CREATE TABLE trading.gas_storage_facility_allocation_requests(
 catalog_id uuid NOT NULL REFERENCES market_data.catalogs(id),
 actor_id uuid NOT NULL REFERENCES security.principals(id),
 operation_id uuid NOT NULL,command jsonb NOT NULL,outcome jsonb NOT NULL,
 publication_order integer NOT NULL,effective_at ref_data.instant NOT NULL,
 PRIMARY KEY(catalog_id,actor_id,operation_id),
 FOREIGN KEY(catalog_id,publication_order) REFERENCES trading.publications(catalog_id,publication_order)
);
CREATE TABLE trading.gas_storage_actual_facility_sources(
 catalog_id uuid NOT NULL,instrument_id uuid NOT NULL,actual_revision integer NOT NULL,
 ordinal integer NOT NULL,allocation_plan_id uuid NOT NULL,
 PRIMARY KEY(catalog_id,instrument_id,actual_revision,ordinal,allocation_plan_id),
 FOREIGN KEY(catalog_id,instrument_id,actual_revision,ordinal)
  REFERENCES trading.gas_storage_actual_days(catalog_id,instrument_id,revision,ordinal),
 FOREIGN KEY(catalog_id,allocation_plan_id,instrument_id,ordinal)
  REFERENCES trading.gas_storage_facility_allocations(catalog_id,plan_id,instrument_id,ordinal)
);

DO $$DECLARE t text;BEGIN
 FOREACH t IN ARRAY ARRAY[
  'gas_storage_facility_allocation_plans',
  'gas_storage_facility_allocations',
  'gas_storage_facility_allocation_requests',
  'gas_storage_actual_facility_sources'] LOOP
  EXECUTE format('ALTER TABLE trading.%I OWNER TO openetrm_security_owner',t);
  EXECUTE format('ALTER TABLE trading.%I ENABLE ROW LEVEL SECURITY',t);
  EXECUTE format('ALTER TABLE trading.%I FORCE ROW LEVEL SECURITY',t);
  EXECUTE format('CREATE POLICY internal_content ON trading.%I TO openetrm_security_owner USING(true) WITH CHECK(true)',t);
  EXECUTE format('CREATE TRIGGER immutable_record BEFORE UPDATE OR DELETE ON trading.%I FOR EACH ROW EXECUTE FUNCTION market_data.guard_knowledge_receipt()',t);
  EXECUTE format('REVOKE ALL ON trading.%I FROM PUBLIC,openetrm_runtime,openetrm_risk_worker',t);
 END LOOP;
END$$;

-- Facility-pool allocation operations require facility quantity authority alongside trade/market read authority.
-- The risk worker is explicitly excluded.
CREATE FUNCTION security.gas_storage_facility_alloc_actor(catalog uuid,writing boolean) RETURNS uuid
 LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog SET TimeZone='UTC' AS $$
DECLARE actor uuid;deadline timestamptz;BEGIN
 PERFORM 1 FROM security.epoch WHERE id=true FOR SHARE;
 IF pg_has_role(session_user,'openetrm_risk_worker','MEMBER')
  OR security.market_access(catalog,'ReadMarketData') IS NOT TRUE
  OR security.trading_access(catalog,'ReadTrades') IS NOT TRUE
  OR security.trading_access(catalog,'ReadFacilityQuantities') IS NOT TRUE
  OR (writing AND security.trading_access(catalog,'RecordFacilityQuantities') IS NOT TRUE)
 THEN RAISE EXCEPTION 'gas_storage_denied' USING ERRCODE='42501';END IF;
 deadline=least(security.authority_until('ReadMarketData'),security.authority_until('ReadTrades'),
  security.authority_until('ReadFacilityQuantities'));
 IF writing THEN deadline=least(deadline,security.authority_until('RecordFacilityQuantities'));END IF;
 IF deadline IS NULL OR clock_timestamp()>=deadline THEN RAISE EXCEPTION 'gas_storage_denied' USING ERRCODE='42501';END IF;
 IF writing AND security.current_write_context() IS NOT TRUE THEN RAISE EXCEPTION 'historical_read_only';END IF;
 SELECT q.actor_id INTO actor FROM security.request_contexts q WHERE q.backend_pid=pg_backend_pid()
  AND q.transaction_id=pg_current_xact_id_if_assigned() AND q.runtime_login=session_user AND q.expires_at>clock_timestamp();
 IF actor IS NULL THEN RAISE EXCEPTION 'gas_storage_denied' USING ERRCODE='42501';END IF;
 RETURN actor;
END$$;

CREATE FUNCTION security.gas_storage_facility_allocation_status(catalog uuid,operation uuid,command_body jsonb) RETURNS jsonb
 LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog SET TimeZone='UTC' AS $$
DECLARE actor uuid;prior trading.gas_storage_facility_allocation_requests;BEGIN
 actor=security.gas_storage_facility_alloc_actor(catalog,false);
 SELECT * INTO prior FROM trading.gas_storage_facility_allocation_requests r
  WHERE(r.catalog_id,r.actor_id,r.operation_id)=(catalog,actor,operation);
 IF NOT FOUND THEN RETURN NULL;END IF;
 IF security.trading_access(catalog,'RecordFacilityQuantities') IS NOT TRUE
  OR security.authority_until('RecordFacilityQuantities') IS NULL
  OR clock_timestamp()>=security.authority_until('RecordFacilityQuantities')
 THEN RAISE EXCEPTION 'gas_storage_denied' USING ERRCODE='42501';END IF;
 IF security.current_write_context() IS NOT TRUE
  AND NOT security.trading_visible(catalog,prior.publication_order,prior.effective_at)
 THEN RETURN NULL;END IF;
 IF command_body IS NOT NULL AND prior.command IS DISTINCT FROM command_body
 THEN RAISE EXCEPTION 'gas_storage_request_conflict';END IF;
 RETURN prior.outcome;
END$$;

CREATE FUNCTION trading.gas_storage_facility_plan_items(catalog uuid,selected_plan uuid) RETURNS jsonb
 LANGUAGE sql STABLE SET search_path=pg_catalog AS $$
 SELECT coalesce(jsonb_agg(jsonb_build_object(
   'instrumentId',a.instrument_id,'ordinal',a.ordinal,'quantity',trim_scale(a.quantity)::text)
   ORDER BY a.instrument_id,a.ordinal),'[]'::jsonb)
 FROM trading.gas_storage_facility_allocations a
 WHERE(a.catalog_id,a.plan_id)=(catalog,selected_plan)
$$;

CREATE FUNCTION security.record_gas_storage_facility_allocations(catalog uuid,body jsonb) RETURNS jsonb
 LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog SET TimeZone='UTC' AS $$
DECLARE actor uuid;deadline timestamptz;operation uuid;facility uuid;activity uuid;expected_rev integer;effective timestamptz;
 fields text[]=ARRAY['operationId','facilityId','activityId','expectedRevision','effectiveAt','evidence','allocations'];
 prior jsonb;act trading.storage_facility_activities;ver trading.storage_facility_versions;
 src trading.facility_quantity_revisions;src_ledger trading.facility_quantity_ledgers;
 measured numeric;allocated numeric=0;
 item jsonb;trade uuid;day_val date;qty numeric;
 h trading.gas_storage_contracts;d trading.gas_storage_days;
 normalized jsonb='[]'::jsonb;canonical jsonb;seen_keys text[]=ARRAY[]::text[];pair_key text;
 existing trading.gas_storage_facility_allocation_plans;previous trading.gas_storage_facility_allocation_plans;
 accepted trading.gas_storage_facility_allocation_plans;publication integer;changed boolean=false;outcome jsonb;
BEGIN
 actor=security.gas_storage_facility_alloc_actor(catalog,true);
 deadline=least(security.authority_until('ReadMarketData'),security.authority_until('ReadTrades'),
  security.authority_until('ReadFacilityQuantities'),security.authority_until('RecordFacilityQuantities'));
 IF jsonb_typeof(body) IS DISTINCT FROM 'object' OR NOT body ?& fields OR body-fields<>'{}'
  OR jsonb_typeof(body->'operationId')<>'string' OR jsonb_typeof(body->'facilityId')<>'string'
  OR jsonb_typeof(body->'activityId')<>'string'
  OR jsonb_typeof(body->'expectedRevision')<>'number' OR body->>'expectedRevision' !~ '^(0|[1-9][0-9]{0,8})$'
  OR jsonb_typeof(body->'evidence')<>'string' OR length(body->>'evidence')>1024 OR body->>'evidence' !~ '[^[:space:]]'
  OR jsonb_typeof(body->'effectiveAt')<>'string'
  OR body->>'effectiveAt' !~ '^[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}(\.[0-9]{1,6})?Z$'
  OR jsonb_typeof(body->'allocations')<>'array' OR jsonb_array_length(body->'allocations')>256
 THEN RAISE EXCEPTION 'gas_storage_input';END IF;
 operation=(body->>'operationId')::uuid;facility=(body->>'facilityId')::uuid;activity=(body->>'activityId')::uuid;
 expected_rev=(body->>'expectedRevision')::integer;effective=(body->>'effectiveAt')::timestamptz;
 IF '00000000-0000-0000-0000-000000000000'::uuid IN(operation,facility,activity)
  OR NOT isfinite(effective) OR effective>clock_timestamp()
 THEN RAISE EXCEPTION 'gas_storage_input';END IF;

 PERFORM pg_advisory_xact_lock(730849102);
 IF deadline IS NULL OR clock_timestamp()>=deadline THEN RAISE EXCEPTION 'gas_storage_denied' USING ERRCODE='42501';END IF;
 PERFORM security.gas_storage_facility_alloc_actor(catalog,true);
 prior=security.gas_storage_facility_allocation_status(catalog,operation,body);
 IF prior IS NOT NULL THEN RETURN prior;END IF;

 -- Fold reference visibility into selection to avoid missing-vs-unauthorized existence oracles.
 SELECT a.* INTO act FROM trading.storage_facility_activities a
  JOIN trading.storage_facility_versions v ON(v.catalog_id,v.facility_id,v.id)=(a.catalog_id,a.facility_id,a.version_id)
  WHERE(a.catalog_id,a.facility_id,a.id)=(catalog,facility,activity) AND a.effective_at<=effective
   AND security.reference_access(v.reference_catalog_id,'ReadMarketData') IS TRUE
   AND security.reference_version_visible(v.reference_catalog_id,v.reference_revision_id) IS TRUE;
 IF act.id IS NULL THEN RAISE EXCEPTION 'gas_storage_facility_activity';END IF;
 SELECT * INTO STRICT ver FROM trading.storage_facility_versions v
  WHERE(v.catalog_id,v.facility_id,v.id)=(catalog,facility,act.version_id);

 IF act.quantity IS NOT NULL THEN
  measured=trim_scale(act.quantity);
 ELSE
  SELECT r.* INTO src FROM trading.facility_quantity_revisions r
   JOIN trading.facility_quantity_ledgers l ON(l.catalog_id,l.id)=(r.catalog_id,r.ledger_id)
   WHERE(r.catalog_id,r.id)=(catalog,act.source_revision_id) AND r.effective_at<=effective
    AND security.reference_access(l.reference_catalog_id,'ReadMarketData') IS TRUE
    AND security.reference_version_visible(l.reference_catalog_id,l.reference_revision_id) IS TRUE;
  IF src.id IS NULL THEN RAISE EXCEPTION 'gas_storage_facility_activity';END IF;
  SELECT * INTO STRICT src_ledger FROM trading.facility_quantity_ledgers l WHERE(l.catalog_id,l.id)=(catalog,src.ledger_id);
  measured=trim_scale(src.quantity);
 END IF;

 FOR item IN SELECT value FROM jsonb_array_elements(body->'allocations') LOOP
  IF jsonb_typeof(item) IS DISTINCT FROM 'object'
   OR NOT item ?& ARRAY['tradeId','gasDay','quantity']
   OR item-ARRAY['tradeId','gasDay','quantity']<>'{}'
   OR jsonb_typeof(item->'tradeId')<>'string' OR jsonb_typeof(item->'gasDay')<>'string'
   OR jsonb_typeof(item->'quantity')<>'string'
   OR item->>'gasDay' !~ '^[0-9]{4}-[0-9]{2}-[0-9]{2}$'
  THEN RAISE EXCEPTION 'gas_storage_input';END IF;
  trade=(item->>'tradeId')::uuid;
  day_val=(item->>'gasDay')::date;
  qty=trading.gas_storage_number(item->>'quantity');
  IF trade='00000000-0000-0000-0000-000000000000'::uuid OR qty<=0 THEN RAISE EXCEPTION 'gas_storage_input';END IF;

  SELECT s.* INTO h FROM trading.gas_storage_trade_revisions tr
   JOIN trading.gas_storage_contracts s USING(catalog_id,instrument_id)
   WHERE(tr.catalog_id,tr.trade_id)=(catalog,trade) AND tr.effective_at<=effective
   ORDER BY tr.revision DESC LIMIT 1;
  IF h.instrument_id IS NULL OR trading.gas_storage_readable(h) IS NOT TRUE
  THEN RAISE EXCEPTION 'gas_storage_unavailable' USING ERRCODE='42501';END IF;

  -- Commercial storage contract must be explicitly linked to THIS physical facility.
  IF NOT EXISTS(
   SELECT 1 FROM desk.facility_trades ft
   JOIN desk.facility_profiles fp ON(fp.catalog_id,fp.id)=(ft.catalog_id,ft.profile_id)
   JOIN trading.storage_facility_versions sv ON(sv.catalog_id,sv.id)=(fp.catalog_id,fp.storage_version)
   WHERE(ft.catalog_id,ft.trade_id)=(catalog,trade) AND sv.facility_id=facility AND ft.effective_at<=effective)
  THEN RAISE EXCEPTION 'gas_storage_facility_link';END IF;

  IF(h.reference_catalog_id,h.reference_revision_id,h.quantity_code)
    IS DISTINCT FROM(ver.reference_catalog_id,ver.reference_revision_id,ver.quantity_code)
  THEN RAISE EXCEPTION 'gas_storage_facility_unit';END IF;

  SELECT * INTO d FROM trading.gas_storage_days gd
   WHERE(gd.catalog_id,gd.instrument_id,gd.gas_day)=(catalog,h.instrument_id,day_val);
  IF d.ordinal IS NULL OR d.starts_at>act.from_at OR act.through_at>d.ends_at
  THEN RAISE EXCEPTION 'gas_storage_facility_window';END IF;

  pair_key=h.instrument_id::text||':'||d.ordinal::text;
  IF pair_key=ANY(seen_keys) THEN RAISE EXCEPTION 'gas_storage_input';END IF;
  seen_keys=array_append(seen_keys,pair_key);
  allocated=allocated+qty;
  normalized=normalized||jsonb_build_array(jsonb_build_object(
   'instrumentId',h.instrument_id,'ordinal',d.ordinal,'quantity',trim_scale(qty)::text));
 END LOOP;

 IF allocated>measured THEN RAISE EXCEPTION 'gas_storage_facility_conservation';END IF;

 SELECT coalesce(jsonb_agg(v ORDER BY(v->>'instrumentId')::uuid,(v->>'ordinal')::integer),'[]'::jsonb)
  INTO canonical FROM jsonb_array_elements(normalized) v;

 SELECT coalesce(max(publication_order),0)+1 INTO publication FROM trading.publications WHERE catalog_id=catalog;
 INSERT INTO trading.publications VALUES(catalog,publication,pg_current_xact_id());

 SELECT * INTO existing FROM trading.gas_storage_facility_allocation_plans p
  WHERE(p.catalog_id,p.facility_id,p.activity_business_key,p.activity_id,p.measured_quantity,p.effective_at)=
   (catalog,facility,act.business_key,act.id,measured,effective)
   AND trading.gas_storage_facility_plan_items(catalog,p.id)=canonical
  ORDER BY p.revision LIMIT 1;

 IF FOUND THEN
  accepted=existing;
  changed=false;
 ELSE
  -- Refuse allocating against a superseded activity or a linked facility-quantity ledger whose source moved ahead.
  IF EXISTS(SELECT 1 FROM trading.storage_facility_activities newer
    WHERE(newer.catalog_id,newer.facility_id,newer.business_key)=(catalog,facility,act.business_key)
     AND newer.revision>act.revision)
   OR (act.source_revision_id IS NOT NULL AND EXISTS(
    SELECT 1 FROM trading.facility_quantity_revisions newer_src
    WHERE(newer_src.catalog_id,newer_src.ledger_id)=(catalog,src_ledger.id)
     AND newer_src.revision>src.revision))
  THEN RAISE EXCEPTION 'gas_storage_facility_activity_stale';END IF;

  SELECT * INTO previous FROM trading.gas_storage_facility_allocation_plans p
   WHERE(p.catalog_id,p.facility_id,p.activity_business_key)=(catalog,facility,act.business_key)
   ORDER BY p.revision DESC LIMIT 1;
  IF coalesce(previous.revision,0)<>expected_rev OR previous.effective_at>effective
  THEN RAISE EXCEPTION 'gas_storage_facility_alloc_stale';END IF;

  INSERT INTO trading.gas_storage_facility_allocation_plans VALUES(
   catalog,gen_random_uuid(),facility,act.business_key,act.id,coalesce(previous.revision,0)+1,
   measured,actor,body->>'evidence',publication,effective) RETURNING * INTO accepted;

  INSERT INTO trading.gas_storage_facility_allocations
   SELECT catalog,accepted.id,(v->>'instrumentId')::uuid,(v->>'ordinal')::integer,(v->>'quantity')::numeric
   FROM jsonb_array_elements(canonical) v;
  changed=true;
 END IF;

 outcome=jsonb_build_object(
  'operationId',operation,'planId',accepted.id,'revision',accepted.revision,'changed',changed,
  'facilityId',facility,'activityId',accepted.activity_id,'activityBusinessKey',accepted.activity_business_key,
  'direction',act.direction,'quantityUnit',ver.quantity_code,
  'measured',trim_scale(accepted.measured_quantity)::text,
  'allocated',trim_scale(allocated)::text,
  'unallocated',trim_scale(accepted.measured_quantity-allocated)::text,
  'effectiveAt',accepted.effective_at);

 INSERT INTO trading.gas_storage_facility_allocation_requests VALUES(
  catalog,actor,operation,body,outcome,publication,effective);
 IF clock_timestamp()>=deadline THEN RAISE EXCEPTION 'gas_storage_denied' USING ERRCODE='42501';END IF;
 PERFORM security.gas_storage_facility_alloc_actor(catalog,true);
 RETURN outcome;
EXCEPTION WHEN invalid_text_representation OR invalid_datetime_format OR datetime_field_overflow
 OR numeric_value_out_of_range OR null_value_not_allowed OR check_violation OR foreign_key_violation
 OR invalid_parameter_value
 THEN RAISE EXCEPTION 'gas_storage_input';
END$$;

-- Facility-pool read: requires ReadFacilityQuantities + ReadTrades + ReadMarketData.
-- Exposes measured, allocated, unallocated, conservation breach and reconciliationRequired flags.
CREATE FUNCTION security.read_gas_storage_facility_allocations(catalog uuid,facility uuid,selected_key text DEFAULT NULL) RETURNS jsonb
 LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog SET TimeZone='UTC' AS $$
DECLARE ver trading.storage_facility_versions;linked uuid;result jsonb;unreadable boolean;BEGIN
 PERFORM security.gas_storage_facility_alloc_actor(catalog,false);
 IF facility IS NULL OR facility='00000000-0000-0000-0000-000000000000'::uuid THEN RAISE EXCEPTION 'gas_storage_input';END IF;
 -- Fold facility existence and reference visibility into one refusal to avoid existence oracles.
 SELECT v.* INTO ver FROM trading.storage_facilities f
  JOIN trading.storage_facility_versions v ON(v.catalog_id,v.facility_id)=(f.catalog_id,f.id)
  WHERE(f.catalog_id,f.id)=(catalog,facility)
   AND security.trading_visible(catalog,f.publication_order,f.effective_at)
   AND security.trading_visible(catalog,v.publication_order,v.effective_at)
   AND security.reference_access(v.reference_catalog_id,'ReadMarketData') IS TRUE
   AND security.reference_version_visible(v.reference_catalog_id,v.reference_revision_id) IS TRUE
  ORDER BY v.revision DESC LIMIT 1;
 IF ver.id IS NULL THEN RAISE EXCEPTION 'gas_storage_facility_activity';END IF;

 FOR linked IN SELECT DISTINCT s.ledger_id FROM trading.storage_facility_visible_activities(catalog,facility) a
  JOIN trading.facility_quantity_revisions s ON(s.catalog_id,s.id)=(a.catalog_id,a.source_revision_id)
  WHERE selected_key IS NULL OR a.business_key=selected_key LOOP
  PERFORM security.read_facility_quantity_ledger(catalog,linked);
 END LOOP;

 WITH acts AS MATERIALIZED(
  SELECT a.*,coalesce(a.quantity,s.quantity) AS measured_qty,
   (a.source_revision_id IS NOT NULL AND EXISTS(
    SELECT 1 FROM trading.facility_quantity_revisions newer_s
    WHERE(newer_s.catalog_id,newer_s.ledger_id)=(a.catalog_id,s.ledger_id)
     AND newer_s.revision>s.revision
     AND security.trading_visible(catalog,newer_s.publication_order,TIMESTAMPTZ '0001-01-01 00:00:00Z')
   )) AS source_corrected,
   (security.reference_access(av.reference_catalog_id,'ReadMarketData') IS TRUE
    AND security.reference_version_visible(av.reference_catalog_id,av.reference_revision_id) IS TRUE) AS act_ref_readable
  FROM trading.storage_facility_visible_activities(catalog,facility) a
  JOIN trading.storage_facility_versions av ON(av.catalog_id,av.facility_id,av.id)=(a.catalog_id,a.facility_id,a.version_id)
  LEFT JOIN trading.facility_quantity_revisions s ON(s.catalog_id,s.id)=(a.catalog_id,a.source_revision_id)
   AND security.trading_visible(catalog,s.publication_order,s.effective_at)
  WHERE selected_key IS NULL OR a.business_key=selected_key
 ), plans AS MATERIALIZED(
  -- Match storage_facility_visible_activities D375 semantics: latest known revision first, then effective_at cutoff.
  SELECT h.* FROM(
   SELECT DISTINCT ON(p.activity_business_key) p.*
   FROM trading.gas_storage_facility_allocation_plans p
   JOIN acts a ON a.business_key=p.activity_business_key
   WHERE(p.catalog_id,p.facility_id)=(catalog,facility)
    AND security.trading_visible(catalog,p.publication_order,TIMESTAMPTZ '0001-01-01 00:00:00Z')
   ORDER BY p.activity_business_key,p.revision DESC
  ) h WHERE security.trading_visible(catalog,h.publication_order,h.effective_at)
 ), slices AS MATERIALIZED(
  SELECT al.plan_id,al.instrument_id,al.ordinal,al.quantity,tr.trade_id,gd.gas_day,
   trading.gas_storage_readable(hc) AS readable
  FROM plans pl
  JOIN trading.gas_storage_facility_allocations al ON(al.catalog_id,al.plan_id)=(catalog,pl.id)
  JOIN trading.gas_storage_contracts hc ON(hc.catalog_id,hc.instrument_id)=(catalog,al.instrument_id)
  JOIN trading.gas_storage_trade_revisions tr ON(tr.catalog_id,tr.instrument_id)=(catalog,al.instrument_id)
  JOIN trading.gas_storage_days gd ON(gd.catalog_id,gd.instrument_id,gd.ordinal)=(catalog,al.instrument_id,al.ordinal)
 )
 SELECT EXISTS(SELECT 1 FROM slices WHERE readable IS NOT TRUE)
     OR EXISTS(SELECT 1 FROM acts WHERE act_ref_readable IS NOT TRUE),
  jsonb_build_object(
   'facilityId',facility,'quantityUnit',ver.quantity_code,
   'activities',coalesce((
    SELECT jsonb_agg(jsonb_build_object(
     'activityId',a.id,'activityRevision',a.revision,'activityBusinessKey',a.business_key,
     'direction',a.direction,'fromAt',a.from_at,'throughAt',a.through_at,'effectiveAt',a.effective_at,
     'measured',trim_scale(a.measured_qty)::text,
     'planId',pl.id,'planRevision',coalesce(pl.revision,0),
     'planActivityId',pl.activity_id,'planMeasured',CASE WHEN pl.id IS NOT NULL THEN trim_scale(pl.measured_quantity)::text END,
     'planEffectiveAt',pl.effective_at,'planEvidence',pl.evidence,
     'allocated',trim_scale(coalesce(tot.alloc_sum,0))::text,
     'unallocated',trim_scale(a.measured_qty-coalesce(tot.alloc_sum,0))::text,
     'exceedsMeasured',coalesce(tot.alloc_sum,0)>a.measured_qty,
     'reconciliationRequired',pl.id IS NOT NULL AND (
      pl.activity_id<>a.id OR pl.measured_quantity<>a.measured_qty
      OR a.source_corrected OR coalesce(tot.alloc_sum,0)>a.measured_qty),
     'allocations',coalesce((
      SELECT jsonb_agg(jsonb_build_object(
       'tradeId',s.trade_id,'instrumentId',s.instrument_id,'ordinal',s.ordinal,
       'gasDay',s.gas_day,'quantity',trim_scale(s.quantity)::text) ORDER BY s.trade_id,s.ordinal)
      FROM slices s WHERE s.plan_id=pl.id),'[]'::jsonb)
    ) ORDER BY a.from_at,a.business_key)
    FROM acts a
    LEFT JOIN plans pl ON pl.activity_business_key=a.business_key
    LEFT JOIN LATERAL(SELECT sum(s.quantity) AS alloc_sum FROM slices s WHERE s.plan_id=pl.id) tot ON true
   ),'[]'::jsonb))
 INTO unreadable,result;

 IF unreadable THEN RAISE EXCEPTION 'gas_storage_denied' USING ERRCODE='42501';END IF;
 PERFORM security.gas_storage_facility_alloc_actor(catalog,false);
 RETURN result;
END$$;

-- Own-trade projection: requires ONLY gas operations + trade read authority (NO ReadFacilityQuantities).
-- Never exposes facility measured totals, unallocated capacity, or other counterparties' allocations.
CREATE FUNCTION security.read_trade_storage_facility_allocations(catalog uuid,trade uuid) RETURNS jsonb
 LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog SET TimeZone='UTC' AS $$
DECLARE held jsonb;instrument uuid;linked_facility uuid;result jsonb;BEGIN
 PERFORM security.gas_storage_activity_actor(catalog,NULL);
 held=security.gas_storage_position_scope(catalog,ARRAY[]::uuid[],ARRAY[]::uuid[],ARRAY[trade]);
 IF jsonb_array_length(held)<>1 THEN RAISE EXCEPTION 'gas_storage_unavailable' USING ERRCODE='42501';END IF;
 instrument=(held->0->>'instrument_id')::uuid;

 SELECT sv.facility_id INTO linked_facility
  FROM desk.facility_trades ft
  JOIN desk.facility_profiles fp ON(fp.catalog_id,fp.id)=(ft.catalog_id,ft.profile_id)
  JOIN trading.storage_facility_versions sv ON(sv.catalog_id,sv.id)=(fp.catalog_id,fp.storage_version)
  WHERE(ft.catalog_id,ft.trade_id)=(catalog,trade)
   AND security.trading_visible(catalog,ft.publication_order,ft.effective_at)
   AND security.trading_visible(catalog,fp.publication_order,fp.effective_at)
   AND security.trading_visible(catalog,sv.publication_order,sv.effective_at)
  LIMIT 1;

 IF linked_facility IS NULL THEN
  PERFORM security.gas_storage_activity_actor(catalog,NULL);
  RETURN jsonb_build_object('tradeId',trade,'instrumentId',instrument,'facilityId',NULL,'linked',false,'allocations','[]'::jsonb);
 END IF;

 WITH latest_acts AS MATERIALIZED(
  SELECT a.business_key,a.id,coalesce(a.quantity,s.quantity) AS measured_qty,
   (a.source_revision_id IS NOT NULL AND EXISTS(
    SELECT 1 FROM trading.facility_quantity_revisions newer_s
    WHERE(newer_s.catalog_id,newer_s.ledger_id)=(a.catalog_id,s.ledger_id)
     AND newer_s.revision>s.revision
     AND security.trading_visible(catalog,newer_s.publication_order,TIMESTAMPTZ '0001-01-01 00:00:00Z')
   )) AS source_corrected
  FROM trading.storage_facility_visible_activities(catalog,linked_facility) a
  LEFT JOIN trading.facility_quantity_revisions s ON(s.catalog_id,s.id)=(a.catalog_id,a.source_revision_id)
   AND security.trading_visible(catalog,s.publication_order,s.effective_at)
 ), latest_plans AS MATERIALIZED(
  -- Match storage_facility_visible_activities D375 semantics: latest known revision first, then effective_at cutoff.
  SELECT h.* FROM(
   SELECT DISTINCT ON(p.activity_business_key) p.*
   FROM trading.gas_storage_facility_allocation_plans p
   JOIN latest_acts la ON la.business_key=p.activity_business_key
   WHERE(p.catalog_id,p.facility_id)=(catalog,linked_facility)
    AND security.trading_visible(catalog,p.publication_order,TIMESTAMPTZ '0001-01-01 00:00:00Z')
   ORDER BY p.activity_business_key,p.revision DESC
  ) h WHERE security.trading_visible(catalog,h.publication_order,h.effective_at)
 )
 SELECT jsonb_build_object(
  'tradeId',trade,'instrumentId',instrument,'facilityId',linked_facility,'linked',true,
  'allocations',coalesce((
   SELECT jsonb_agg(jsonb_build_object(
    'planId',pl.id,'planRevision',pl.revision,'activityId',pl.activity_id,
    'activityBusinessKey',pl.activity_business_key,'fromAt',act.from_at,'throughAt',act.through_at,
    'direction',act.direction,'ordinal',al.ordinal,'gasDay',gd.gas_day,
    'quantity',trim_scale(al.quantity)::text,'effectiveAt',pl.effective_at,
    'reconciliationRequired',la.id IS DISTINCT FROM pl.activity_id
      OR la.measured_qty IS DISTINCT FROM pl.measured_quantity
      OR la.source_corrected
   ) ORDER BY al.ordinal,act.from_at,pl.activity_business_key)
   FROM latest_plans pl
   JOIN trading.gas_storage_facility_allocations al ON(al.catalog_id,al.plan_id,al.instrument_id)=(catalog,pl.id,instrument)
   JOIN trading.storage_facility_activities act ON(act.catalog_id,act.facility_id,act.id)=(catalog,linked_facility,pl.activity_id)
   JOIN trading.gas_storage_days gd ON(gd.catalog_id,gd.instrument_id,gd.ordinal)=(catalog,instrument,al.ordinal)
   JOIN latest_acts la ON la.business_key=pl.activity_business_key
  ),'[]'::jsonb))
 INTO result;

 PERFORM security.gas_storage_activity_actor(catalog,NULL);
 RETURN result;
END$$;

-- Include sorted facilityAllocationPlanIds when provenance exists; omit when manual for full backward compatibility.
CREATE OR REPLACE FUNCTION trading.gas_storage_statement_days(a trading.gas_storage_actuals) RETURNS jsonb
 LANGUAGE sql STABLE SET search_path=pg_catalog AS $$
 SELECT jsonb_agg(
  jsonb_build_object('gasDay',d.gas_day,'injection',trim_scale(x.injection)::text,
   'withdrawal',trim_scale(x.withdrawal)::text,'closing',trim_scale(x.closing)::text,
   'injectionPrice',trim_scale(x.injection_price)::text,'withdrawalPrice',trim_scale(x.withdrawal_price)::text)
  || CASE WHEN src.plan_ids IS NOT NULL THEN jsonb_build_object('facilityAllocationPlanIds',src.plan_ids) ELSE '{}'::jsonb END
  ORDER BY x.ordinal)
 FROM trading.gas_storage_actual_days x
 JOIN trading.gas_storage_days d USING(catalog_id,instrument_id,ordinal)
 LEFT JOIN LATERAL(
  SELECT jsonb_agg(s.allocation_plan_id::text ORDER BY s.allocation_plan_id) AS plan_ids
  FROM trading.gas_storage_actual_facility_sources s
  WHERE(s.catalog_id,s.instrument_id,s.actual_revision,s.ordinal)=(x.catalog_id,x.instrument_id,x.revision,x.ordinal)
 ) src ON true
 WHERE(x.catalog_id,x.instrument_id,x.revision)=(a.catalog_id,a.instrument_id,a.revision)
$$;

-- Extend D601 gas_storage_record_actuals to validate and retain optional facilityAllocationPlanIds provenance.
CREATE OR REPLACE FUNCTION trading.gas_storage_record_actuals(h trading.gas_storage_contracts,body jsonb,actor uuid,effective timestamptz,publication integer)
 RETURNS jsonb LANGUAGE plpgsql SET search_path=pg_catalog AS $$
DECLARE s jsonb=body->'statement';item jsonb;d trading.gas_storage_days;plan trading.gas_storage_plans;
 previous trading.gas_storage_actuals;accepted trading.gas_storage_actuals;days jsonb='[]';opening_amount numeric;
 injected numeric;taken numeric;closing_amount numeric;buy numeric;sell numeric;changed boolean=false;
 statement_convention text;is_volume_only boolean;day_obj jsonb;
 raw_pids jsonb;pid_text text;pid uuid;seen_pids uuid[];sorted_pids jsonb;
 fplan trading.gas_storage_facility_allocation_plans;fact trading.storage_facility_activities;
 falloc trading.gas_storage_facility_allocations;adopted_inj numeric;adopted_wdr numeric;
 src_rows jsonb='[]'::jsonb;src_item jsonb;
BEGIN
 IF jsonb_typeof(s) IS DISTINCT FROM 'object' OR NOT s ?& ARRAY['convention','instrumentId','planId','quantity','currency','opening','days']
  OR s-ARRAY['convention','instrumentId','planId','quantity','currency','opening','days']<>'{}'
  OR s->>'convention' NOT IN('gas_storage_all_in_statement_v1','gas_storage_volume_statement_v1')
  OR (s->>'instrumentId')::uuid IS DISTINCT FROM h.instrument_id
  OR jsonb_typeof(s->'quantity')<>'string' OR jsonb_typeof(s->'currency')<>'string'
  OR s->>'quantity' IS DISTINCT FROM h.quantity_code OR s->>'currency' IS DISTINCT FROM h.currency_code
  OR jsonb_typeof(s->'opening')<>'string' OR jsonb_typeof(s->'days')<>'array' OR jsonb_array_length(s->'days') NOT BETWEEN 1 AND 1830
 THEN RAISE EXCEPTION 'gas_storage_input';END IF;
 statement_convention=s->>'convention';
 is_volume_only=(statement_convention='gas_storage_volume_statement_v1');
 SELECT * INTO plan FROM trading.gas_storage_plans p WHERE(p.catalog_id,p.instrument_id)=(h.catalog_id,h.instrument_id)
   AND p.effective_at<=effective AND p.id=(s->>'planId')::uuid;
 IF plan.id IS NULL THEN RAISE EXCEPTION 'gas_storage_actuals_stale';END IF;
 opening_amount=trading.gas_storage_number(s->>'opening');
 FOR d IN SELECT * FROM trading.gas_storage_days x WHERE(x.catalog_id,x.instrument_id)=(h.catalog_id,h.instrument_id)
   AND x.ordinal<jsonb_array_length(s->'days') ORDER BY x.ordinal LOOP
  item=s->'days'->d.ordinal;
  IF jsonb_typeof(item)<>'object'
    OR NOT item ?& ARRAY['gasDay','injection','withdrawal','closing','injectionPrice','withdrawalPrice']
    OR item-ARRAY['gasDay','injection','withdrawal','closing','injectionPrice','withdrawalPrice','facilityAllocationPlanIds']<>'{}'
    OR jsonb_typeof(item->'injection')<>'string' OR jsonb_typeof(item->'withdrawal')<>'string' OR jsonb_typeof(item->'closing')<>'string'
    OR jsonb_typeof(item->'injectionPrice') NOT IN('string','null') OR jsonb_typeof(item->'withdrawalPrice') NOT IN('string','null')
  THEN RAISE EXCEPTION 'gas_storage_input';END IF;
  IF item->>'gasDay' IS DISTINCT FROM d.gas_day::text OR d.ends_at>effective THEN RAISE EXCEPTION 'gas_storage_statement';END IF;
  injected=trading.gas_storage_number(item->>'injection');taken=trading.gas_storage_number(item->>'withdrawal');
  closing_amount=trading.gas_storage_number(item->>'closing');
  buy=CASE WHEN item->>'injectionPrice' IS NOT NULL THEN trading.gas_storage_number(item->>'injectionPrice') END;
  sell=CASE WHEN item->>'withdrawalPrice' IS NOT NULL THEN trading.gas_storage_number(item->>'withdrawalPrice') END;
  IF injected<0 OR taken<0 OR (injected=0 AND buy IS NOT NULL) OR (taken=0 AND sell IS NOT NULL)
    OR (is_volume_only AND (buy IS NOT NULL OR sell IS NOT NULL))
  THEN RAISE EXCEPTION 'gas_storage_statement';END IF;

  day_obj=jsonb_build_object('gasDay',d.gas_day,'injection',injected::text,'withdrawal',taken::text,
    'closing',closing_amount::text,'injectionPrice',buy::text,'withdrawalPrice',sell::text);

  IF item ? 'facilityAllocationPlanIds' AND item->'facilityAllocationPlanIds'<>'null'::jsonb THEN
   raw_pids=item->'facilityAllocationPlanIds';
   IF jsonb_typeof(raw_pids)<>'array' OR jsonb_array_length(raw_pids)>32 THEN RAISE EXCEPTION 'gas_storage_input';END IF;
   IF jsonb_array_length(raw_pids)>0 THEN
    IF injected>0 AND taken>0 THEN RAISE EXCEPTION 'gas_storage_statement';END IF;
    seen_pids=ARRAY[]::uuid[];adopted_inj=0;adopted_wdr=0;
    FOR src_item IN SELECT value FROM jsonb_array_elements(raw_pids) LOOP
     IF jsonb_typeof(src_item) IS DISTINCT FROM 'string' THEN RAISE EXCEPTION 'gas_storage_input';END IF;
     pid_text=src_item#>>'{}';
     pid=pid_text::uuid;
     IF pid='00000000-0000-0000-0000-000000000000'::uuid OR pid=ANY(seen_pids) THEN RAISE EXCEPTION 'gas_storage_input';END IF;
     seen_pids=array_append(seen_pids,pid);
     SELECT * INTO fplan FROM trading.gas_storage_facility_allocation_plans p
      WHERE(p.catalog_id,p.id)=(h.catalog_id,pid) AND p.effective_at<=effective;
     IF fplan.id IS NULL THEN RAISE EXCEPTION 'gas_storage_facility_adoption';END IF;
     SELECT * INTO falloc FROM trading.gas_storage_facility_allocations al
      WHERE(al.catalog_id,al.plan_id,al.instrument_id,al.ordinal)=(h.catalog_id,fplan.id,h.instrument_id,d.ordinal);
     IF falloc.plan_id IS NULL THEN RAISE EXCEPTION 'gas_storage_facility_adoption';END IF;
     SELECT * INTO STRICT fact FROM trading.storage_facility_activities a
      WHERE(a.catalog_id,a.facility_id,a.id)=(h.catalog_id,fplan.facility_id,fplan.activity_id);
     IF fact.direction='inject' THEN adopted_inj=adopted_inj+falloc.quantity;
     ELSE adopted_wdr=adopted_wdr+falloc.quantity;END IF;
     src_rows=src_rows||jsonb_build_array(jsonb_build_object('ordinal',d.ordinal,'planId',fplan.id));
    END LOOP;
    IF adopted_inj>0 AND adopted_wdr>0 THEN RAISE EXCEPTION 'gas_storage_statement';END IF;
    IF adopted_inj<>injected OR adopted_wdr<>taken THEN RAISE EXCEPTION 'gas_storage_facility_adoption';END IF;
    SELECT jsonb_agg(u::text ORDER BY u) INTO sorted_pids FROM unnest(seen_pids) u;
    day_obj=day_obj||jsonb_build_object('facilityAllocationPlanIds',sorted_pids);
   END IF;
  END IF;
  days=days||jsonb_build_array(day_obj);
 END LOOP;
 IF jsonb_array_length(days)<>jsonb_array_length(s->'days') THEN RAISE EXCEPTION 'gas_storage_statement';END IF;

 SELECT * INTO accepted FROM trading.gas_storage_actuals a
  WHERE(a.catalog_id,a.instrument_id,a.plan_revision,a.effective_at,a.opening,a.convention)=
   (h.catalog_id,h.instrument_id,plan.revision,effective,opening_amount,statement_convention)
   AND trading.gas_storage_statement_days(a)=days;
 IF NOT FOUND THEN
  SELECT * INTO previous FROM trading.gas_storage_actuals a WHERE(a.catalog_id,a.instrument_id)=(h.catalog_id,h.instrument_id)
   ORDER BY a.revision DESC LIMIT 1;
  IF previous.id IS NOT NULL AND previous.convention IS DISTINCT FROM statement_convention
  THEN RAISE EXCEPTION 'gas_storage_settlement_convention';END IF;
  IF coalesce(previous.revision,0)<>(body->>'expectedRevision')::integer OR previous.effective_at>effective
   OR EXISTS(SELECT FROM trading.gas_storage_plans p WHERE(p.catalog_id,p.instrument_id)=(h.catalog_id,h.instrument_id)
      AND p.effective_at<=effective AND p.revision>plan.revision)
   OR EXISTS(SELECT FROM trading.gas_storage_actual_days x WHERE(x.catalog_id,x.instrument_id,x.revision)=(h.catalog_id,h.instrument_id,previous.revision)
      AND x.ordinal>=jsonb_array_length(days))
  THEN RAISE EXCEPTION 'gas_storage_actuals_stale';END IF;

  -- For any NEW actuals revision citing facility allocation plans, require current non-superseded plans,
  -- activities, and linked facility-quantity ledger revisions (no effective_at bypass of committed revisions).
  FOR src_item IN SELECT value FROM jsonb_array_elements(src_rows) LOOP
   SELECT * INTO STRICT fplan FROM trading.gas_storage_facility_allocation_plans p
    WHERE(p.catalog_id,p.id)=(h.catalog_id,(src_item->>'planId')::uuid);
   IF EXISTS(SELECT 1 FROM trading.gas_storage_facility_allocation_plans newer
     WHERE(newer.catalog_id,newer.facility_id,newer.activity_business_key)=(h.catalog_id,fplan.facility_id,fplan.activity_business_key)
      AND newer.revision>fplan.revision)
   THEN RAISE EXCEPTION 'gas_storage_facility_adoption';END IF;
   SELECT * INTO STRICT fact FROM trading.storage_facility_activities a
    WHERE(a.catalog_id,a.facility_id,a.id)=(h.catalog_id,fplan.facility_id,fplan.activity_id);
   IF EXISTS(SELECT 1 FROM trading.storage_facility_activities newer
     WHERE(newer.catalog_id,newer.facility_id,newer.business_key)=(h.catalog_id,fplan.facility_id,fplan.activity_business_key)
      AND newer.revision>fact.revision)
    OR (fact.source_revision_id IS NOT NULL AND EXISTS(
     SELECT 1 FROM trading.facility_quantity_revisions orig_r
     JOIN trading.facility_quantity_revisions newer_r
      ON(newer_r.catalog_id,newer_r.ledger_id)=(orig_r.catalog_id,orig_r.ledger_id)
     WHERE(orig_r.catalog_id,orig_r.id)=(h.catalog_id,fact.source_revision_id)
      AND newer_r.revision>orig_r.revision))
   THEN RAISE EXCEPTION 'gas_storage_facility_reconciliation_required';END IF;
  END LOOP;

  INSERT INTO trading.gas_storage_actuals VALUES(h.catalog_id,h.instrument_id,plan.revision,gen_random_uuid(),
    coalesce(previous.revision,0)+1,opening_amount,statement_convention,actor,body->>'evidence',publication,effective) RETURNING * INTO accepted;
  INSERT INTO trading.gas_storage_actual_days SELECT h.catalog_id,h.instrument_id,accepted.revision,(n-1)::integer,
    (v->>'injection')::numeric,(v->>'withdrawal')::numeric,(v->>'closing')::numeric,(v->>'injectionPrice')::numeric,(v->>'withdrawalPrice')::numeric
    FROM jsonb_array_elements(days) WITH ORDINALITY x(v,n);
  INSERT INTO trading.gas_storage_actual_facility_sources
    SELECT h.catalog_id,h.instrument_id,accepted.revision,(v->>'ordinal')::integer,(v->>'planId')::uuid
    FROM jsonb_array_elements(src_rows) v;
  changed=true;
 END IF;
 RETURN jsonb_build_object('id',accepted.id,'revision',accepted.revision,'changed',changed);
END$$;

-- Include own-trade facilitySources provenance on the selected actuals revision (without leaking pool totals).
-- Reads use the selected cutoff. New financial events check the committed
-- source head while holding the publication fence.
CREATE FUNCTION trading.gas_storage_source_changed(
 pl trading.gas_storage_facility_allocation_plans,act trading.storage_facility_activities,visible_only boolean)
 RETURNS boolean LANGUAGE sql STABLE SET search_path=pg_catalog AS $$
 SELECT
      EXISTS(SELECT 1 FROM trading.gas_storage_facility_allocation_plans newer_p
        WHERE(newer_p.catalog_id,newer_p.facility_id,newer_p.activity_business_key)=(pl.catalog_id,pl.facility_id,pl.activity_business_key)
         AND newer_p.revision>pl.revision AND (NOT visible_only OR security.trading_visible(pl.catalog_id,newer_p.publication_order,newer_p.effective_at)))
      OR EXISTS(SELECT 1 FROM trading.storage_facility_activities newer_a
        WHERE(newer_a.catalog_id,newer_a.facility_id,newer_a.business_key)=(pl.catalog_id,pl.facility_id,pl.activity_business_key)
         AND newer_a.revision>act.revision AND (NOT visible_only OR security.trading_visible(pl.catalog_id,newer_a.publication_order,newer_a.effective_at)))
      OR (act.source_revision_id IS NOT NULL AND EXISTS(
        SELECT 1 FROM trading.facility_quantity_revisions orig_r
        JOIN trading.facility_quantity_revisions newer_r
         ON(newer_r.catalog_id,newer_r.ledger_id)=(orig_r.catalog_id,orig_r.ledger_id)
        WHERE(orig_r.catalog_id,orig_r.id)=(pl.catalog_id,act.source_revision_id)
         AND newer_r.revision>orig_r.revision
         AND (NOT visible_only OR security.trading_visible(pl.catalog_id,newer_r.publication_order,TIMESTAMPTZ '0001-01-01 00:00:00Z'))))
$$;

CREATE FUNCTION trading.gas_storage_first_stale_source(catalog uuid,instrument uuid,actual_rev integer,visible_only boolean)
 RETURNS integer LANGUAGE sql STABLE SET search_path=pg_catalog AS $$
 SELECT min(s.ordinal)
 FROM trading.gas_storage_actual_facility_sources s
 JOIN trading.gas_storage_facility_allocation_plans pl ON(pl.catalog_id,pl.id)=(s.catalog_id,s.allocation_plan_id)
 JOIN trading.storage_facility_activities act ON(act.catalog_id,act.facility_id,act.id)=(pl.catalog_id,pl.facility_id,pl.activity_id)
 WHERE(s.catalog_id,s.instrument_id,s.actual_revision)=(catalog,instrument,actual_rev)
  AND trading.gas_storage_source_changed(pl,act,visible_only)
$$;

CREATE FUNCTION trading.guard_gas_storage_settlement_sources() RETURNS trigger
 LANGUAGE plpgsql SET search_path=pg_catalog AS $$
BEGIN
 IF EXISTS(SELECT 1 FROM trading.gas_storage_days d
  WHERE(d.catalog_id,d.instrument_id,d.ordinal)=(NEW.catalog_id,NEW.instrument_id,
   trading.gas_storage_first_stale_source(NEW.catalog_id,NEW.instrument_id,NEW.actual_revision,false))
   AND d.gas_day<NEW.month_start+INTERVAL '1 month')
 THEN RAISE EXCEPTION 'gas_storage_actuals_stale';END IF;
 RETURN NEW;
END$$;
CREATE TRIGGER require_current_storage_sources BEFORE INSERT ON trading.gas_storage_settlements
 FOR EACH ROW EXECUTE FUNCTION trading.guard_gas_storage_settlement_sources();

CREATE OR REPLACE FUNCTION security.read_gas_storage_activity(catalog uuid,trade uuid,selected uuid,before_publication integer)
 RETURNS jsonb LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog SET TimeZone='UTC' AS $$
DECLARE held jsonb;instrument uuid;current_revision integer;statement jsonb;payments jsonb;history jsonb;cursor_value integer;BEGIN
 PERFORM security.gas_storage_activity_actor(catalog,NULL);
 held=security.gas_storage_position_scope(catalog,ARRAY[]::uuid[],ARRAY[]::uuid[],ARRAY[trade]);
 IF jsonb_array_length(held)<>1 THEN RAISE EXCEPTION 'gas_storage_unavailable' USING ERRCODE='42501';END IF;
 instrument=(held->0->>'instrument_id')::uuid;
 SELECT max(a.revision) INTO current_revision FROM trading.gas_storage_actuals a
  WHERE(a.catalog_id,a.instrument_id)=(catalog,instrument) AND security.trading_visible(catalog,a.publication_order,a.effective_at);
 SELECT jsonb_build_object('id',a.id,'revision',a.revision,'effectiveAt',a.effective_at,'evidence',a.evidence,
   'actorId',a.actor_id,'publicationOrder',a.publication_order,
   'plan',jsonb_build_object('plan_id',p.id,'revision',p.revision,'flows',p.flows),
   'statement',jsonb_build_object('instrumentId',instrument,'planId',p.id,
    'convention',a.convention,'quantity',h.quantity_code,'currency',h.currency_code,'opening',trim_scale(a.opening)::text,
    'days',trading.gas_storage_statement_days(a)),
   'facilitySources',coalesce((
    SELECT jsonb_agg(jsonb_build_object(
     'ordinal',s.ordinal,'gasDay',gd.gas_day,'allocationPlanId',pl.id,'planRevision',pl.revision,
     'facilityId',pl.facility_id,'activityBusinessKey',pl.activity_business_key,'activityId',pl.activity_id,
     'direction',act.direction,'quantity',trim_scale(al.quantity)::text,
     'reconciliationRequired',
      trading.gas_storage_source_changed(pl,act,true)
    ) ORDER BY s.ordinal,pl.activity_business_key,pl.id)
    FROM trading.gas_storage_actual_facility_sources s
    JOIN trading.gas_storage_days gd ON(gd.catalog_id,gd.instrument_id,gd.ordinal)=(s.catalog_id,s.instrument_id,s.ordinal)
    JOIN trading.gas_storage_facility_allocation_plans pl ON(pl.catalog_id,pl.id)=(s.catalog_id,s.allocation_plan_id)
    JOIN trading.gas_storage_facility_allocations al ON(al.catalog_id,al.plan_id,al.instrument_id,al.ordinal)=(s.catalog_id,s.allocation_plan_id,s.instrument_id,s.ordinal)
    JOIN trading.storage_facility_activities act ON(act.catalog_id,act.facility_id,act.id)=(pl.catalog_id,pl.facility_id,pl.activity_id)
    WHERE(s.catalog_id,s.instrument_id,s.actual_revision)=(a.catalog_id,a.instrument_id,a.revision)
   ),'[]'::jsonb))
 INTO statement FROM trading.gas_storage_actuals a
 JOIN trading.gas_storage_contracts h USING(catalog_id,instrument_id)
 JOIN trading.gas_storage_plans p ON(p.catalog_id,p.instrument_id,p.revision)=(a.catalog_id,a.instrument_id,a.plan_revision)
 WHERE(a.catalog_id,a.instrument_id)=(catalog,instrument) AND CASE WHEN selected IS NULL THEN a.revision=current_revision ELSE a.id=selected END
  AND security.trading_visible(catalog,a.publication_order,a.effective_at) AND security.trading_visible(catalog,p.publication_order,a.effective_at);
 IF statement IS NULL AND (current_revision IS NOT NULL OR selected IS NOT NULL) THEN RAISE EXCEPTION 'gas_storage_unavailable';END IF;

 WITH visible AS MATERIALIZED(
  SELECT p.*,a.id AS actuals_id FROM trading.gas_storage_settlements p
  JOIN trading.gas_storage_actuals a ON(a.catalog_id,a.instrument_id,a.revision)=(p.catalog_id,p.instrument_id,p.actual_revision)
  WHERE(p.catalog_id,p.instrument_id)=(catalog,instrument) AND security.trading_visible(catalog,p.publication_order,p.effective_at)
    AND security.trading_visible(catalog,a.publication_order,a.effective_at)
 ), latest AS(
  SELECT DISTINCT ON(month_start) * FROM visible ORDER BY month_start,revision DESC
 ), events AS(
  SELECT 'actuals' AS kind,a.id,a.revision,a.actor_id,a.evidence,a.publication_order,a.effective_at,a.id AS actuals_id,
    NULL::date AS month_start,NULL::numeric AS net,NULL::numeric AS adjustment
  FROM trading.gas_storage_actuals a WHERE(a.catalog_id,a.instrument_id)=(catalog,instrument)
    AND security.trading_visible(catalog,a.publication_order,a.effective_at)
  UNION ALL
  SELECT 'settlement',p.id,p.revision,p.actor_id,p.evidence,p.publication_order,p.effective_at,p.actuals_id,
   p.month_start,p.net,p.adjustment FROM visible p
 ), page AS(
  SELECT *,row_number() OVER(ORDER BY publication_order DESC) AS n FROM events
   WHERE before_publication IS NULL OR publication_order<before_publication ORDER BY publication_order DESC LIMIT 51
 )
 SELECT (SELECT coalesce(jsonb_agg(jsonb_build_object('id',p.id,'month',p.month_start,'revision',p.revision,
   'actualsId',p.actuals_id,'requiresReview',p.actual_revision<>current_revision,'convention',p.convention,
   'effectiveAt',p.effective_at,'paymentAt',p.payment_at,'commodity',trim_scale(p.commodity)::text,
   'capacity',trim_scale(p.capacity_charge)::text,'injectionCharge',trim_scale(p.injection_charge)::text,
   'withdrawalCharge',trim_scale(p.withdrawal_charge)::text,'net',trim_scale(p.net)::text,'change',trim_scale(p.adjustment)::text)
    ORDER BY p.month_start),'[]') FROM latest p),
  coalesce(jsonb_agg(jsonb_build_object('kind',kind,'id',id,'revision',revision,'actorId',actor_id,'evidence',evidence,
   'publicationOrder',publication_order,'effectiveAt',effective_at,'actualsId',actuals_id,'month',month_start,
   'net',trim_scale(net)::text,'change',trim_scale(adjustment)::text) ORDER BY publication_order DESC) FILTER(WHERE n<=50),'[]'),
  CASE WHEN count(*)>50 THEN min(publication_order) FILTER(WHERE n<=50) END
 INTO payments,history,cursor_value FROM page;
 PERFORM security.gas_storage_activity_actor(catalog,NULL);
 RETURN jsonb_build_object('actuals',statement,'currentRevision',coalesce(current_revision,0),'settlements',payments,
  'history',history,'nextBeforePublication',cursor_value);
END$$;

DO $$DECLARE f regprocedure;BEGIN
 FOREACH f IN ARRAY ARRAY[
  'trading.gas_storage_source_changed(trading.gas_storage_facility_allocation_plans,trading.storage_facility_activities,boolean)'::regprocedure,
  'trading.gas_storage_first_stale_source(uuid,uuid,integer,boolean)'::regprocedure,
  'trading.guard_gas_storage_settlement_sources()'::regprocedure,
  'security.gas_storage_facility_alloc_actor(uuid,boolean)'::regprocedure,
  'security.gas_storage_facility_allocation_status(uuid,uuid,jsonb)'::regprocedure,
  'trading.gas_storage_facility_plan_items(uuid,uuid)'::regprocedure,
  'security.record_gas_storage_facility_allocations(uuid,jsonb)'::regprocedure,
  'security.read_gas_storage_facility_allocations(uuid,uuid,text)'::regprocedure,
  'security.read_trade_storage_facility_allocations(uuid,uuid)'::regprocedure,
  'trading.gas_storage_statement_days(trading.gas_storage_actuals)'::regprocedure,
  'trading.gas_storage_record_actuals(trading.gas_storage_contracts,jsonb,uuid,timestamptz,integer)'::regprocedure,
  'security.read_gas_storage_activity(uuid,uuid,uuid,integer)'::regprocedure] LOOP
  EXECUTE format('ALTER FUNCTION %s OWNER TO openetrm_security_owner',f);
  EXECUTE format('REVOKE ALL ON FUNCTION %s FROM PUBLIC,openetrm_runtime,openetrm_risk_worker',f);
 END LOOP;
END$$;

GRANT EXECUTE ON FUNCTION
 security.gas_storage_facility_allocation_status(uuid,uuid,jsonb),
 security.record_gas_storage_facility_allocations(uuid,jsonb),
 security.read_gas_storage_facility_allocations(uuid,uuid,text),
 security.read_trade_storage_facility_allocations(uuid,uuid),
 security.read_gas_storage_activity(uuid,uuid,uuid,integer)
 TO openetrm_runtime;
COMMIT;
