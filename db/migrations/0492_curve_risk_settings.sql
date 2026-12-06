-- Curve-owned model step sizing and ordinary curve-edit authority.
-- Legacy policy documents and retained requests preserve their exact shape.
BEGIN;
ALTER TABLE market_data.curve_shock_defaults ADD COLUMN price_steps integer;
ALTER TABLE market_data.curve_shock_defaults DROP CONSTRAINT curve_shock_defaults_basis_check;
ALTER TABLE market_data.curve_shock_defaults DROP CONSTRAINT curve_shock_defaults_check2;
ALTER TABLE market_data.curve_shock_defaults ADD CONSTRAINT curve_shock_basis
 CHECK(basis IN('absolute','trading_ticks','model_price_steps'));
ALTER TABLE market_data.curve_shock_defaults ADD CONSTRAINT curve_shock_size CHECK((
 basis='absolute' AND amount>0 AND mod(amount*1000000000000000000,2)=0 AND amount*2<1e24 AND ticks IS NULL AND price_steps IS NULL
 OR basis='trading_ticks' AND amount IS NULL AND ticks BETWEEN 1 AND 1000 AND price_steps IS NULL AND owner_kind<>'custom_curve'
 OR basis='model_price_steps' AND amount IS NULL AND ticks BETWEEN 1 AND 1000 AND price_steps IN(2,4) AND owner_kind<>'custom_curve'
 ) IS TRUE);


CREATE OR REPLACE FUNCTION market_data.curve_shock_policy(d market_data.curve_shock_defaults) RETURNS jsonb
LANGUAGE sql IMMUTABLE SET search_path=pg_catalog AS $$
 SELECT jsonb_build_object('basis',d.basis,'amount',trim_scale(d.amount)::text,'ticks',d.ticks)||CASE WHEN d.price_steps IS NULL THEN '{}'::jsonb ELSE jsonb_build_object('priceSteps',d.price_steps) END
$$;

CREATE OR REPLACE FUNCTION market_data.curve_shock_stated(d market_data.curve_shock_defaults,policy jsonb) RETURNS market_data.curve_shock_defaults
LANGUAGE plpgsql IMMUTABLE SET search_path=pg_catalog AS $$
BEGIN
 IF trading.rec_keys(policy,CASE WHEN policy->>'basis'='model_price_steps' THEN ARRAY['basis','amount','ticks','priceSteps'] ELSE ARRAY['basis','amount','ticks'] END) IS NOT TRUE OR jsonb_typeof(policy->'basis') IS DISTINCT FROM 'string'
  OR jsonb_typeof(policy->'amount') NOT IN('string','null') OR jsonb_typeof(policy->'ticks') NOT IN('number','null')
  OR policy->>'amount' IS NOT NULL AND policy->>'amount' !~ '^(0|[1-9][0-9]{0,23})(\.[0-9]{1,18})?$'
  OR policy->>'ticks' IS NOT NULL AND policy->>'ticks' !~ '^[1-9][0-9]{0,3}$'
 THEN RAISE EXCEPTION 'curve_shock_default_input';END IF;
 d.basis=policy->>'basis';d.amount=(policy->>'amount')::numeric;d.ticks=(policy->>'ticks')::integer;
 d.price_steps=(policy->>'priceSteps')::integer;
 IF (d.basis='absolute' AND d.amount>0 AND mod(d.amount*1000000000000000000,2)=0 AND d.amount*2<1e24 AND d.ticks IS NULL AND d.price_steps IS NULL
   OR d.basis='trading_ticks' AND d.amount IS NULL AND d.ticks BETWEEN 1 AND 1000 AND d.owner_kind<>'custom_curve' AND d.price_steps IS NULL
   OR d.basis='model_price_steps' AND d.amount IS NULL AND d.ticks BETWEEN 1 AND 1000 AND d.price_steps IN(2,4) AND jsonb_typeof(policy->'priceSteps')='number' AND policy->>'priceSteps' IN('2','4') AND d.owner_kind<>'custom_curve') IS NOT TRUE
 THEN RAISE EXCEPTION 'curve_shock_default_input';END IF;
 RETURN d;
EXCEPTION WHEN invalid_text_representation OR numeric_value_out_of_range THEN RAISE EXCEPTION 'curve_shock_default_input';
END$$;

CREATE OR REPLACE FUNCTION market_data.append_curve_shock_default(d market_data.curve_shock_defaults,expected integer,actor uuid,request uuid,reason text)
RETURNS jsonb LANGUAGE plpgsql VOLATILE SET search_path=pg_catalog SET TimeZone='UTC' AS $$
DECLARE head market_data.curve_shock_defaults;matching market_data.curve_shock_defaults;
BEGIN
 SELECT * INTO head FROM market_data.curve_shock_defaults v WHERE v.catalog_id=d.catalog_id
  AND v.owner_key=market_data.curve_shock_owner_key(d) ORDER BY v.revision DESC LIMIT 1;
 SELECT * INTO matching FROM market_data.curve_shock_defaults v WHERE v.catalog_id=d.catalog_id
  AND v.owner_key=market_data.curve_shock_owner_key(d) AND v.effective_at IS NOT DISTINCT FROM d.effective_at
  ORDER BY v.revision DESC LIMIT 1;
 IF matching.id IS NOT NULL AND market_data.curve_shock_policy(matching)=market_data.curve_shock_policy(d) THEN
  RETURN jsonb_build_object('id',matching.id,'owner',market_data.curve_shock_owner(matching),'revision',matching.revision,
   'effectiveAt',matching.effective_at,'default',market_data.curve_shock_policy(matching),'changed',false);
 END IF;
 IF coalesce(head.revision,0)<>expected THEN RAISE EXCEPTION 'curve_shock_default_stale';END IF;
 IF head.id IS NOT NULL AND head.effective_at IS NOT NULL AND(d.effective_at IS NULL OR d.effective_at<head.effective_at)
 THEN RAISE EXCEPTION 'curve_shock_default_time';END IF;
 d.id=gen_random_uuid();d.revision=coalesce(head.revision,0)+1;d.previous_id=head.id;d.actor_id=actor;d.request_id=request;d.reason=btrim(reason);
 SELECT coalesce(max(publication_order),0)+1 INTO d.publication_order FROM trading.publications WHERE catalog_id=d.catalog_id;
 INSERT INTO trading.publications VALUES(d.catalog_id,d.publication_order,pg_current_xact_id());
 INSERT INTO market_data.curve_shock_defaults(catalog_id,id,owner_kind,revision_id,curve_code,definition_id,definition_version,custom_curve_id,
  custom_curve_version,revision,previous_id,basis,amount,ticks,price_steps,effective_at,publication_order,actor_id,request_id,reason)
 VALUES(d.catalog_id,d.id,d.owner_kind,d.revision_id,d.curve_code,d.definition_id,d.definition_version,d.custom_curve_id,
  d.custom_curve_version,d.revision,d.previous_id,d.basis,d.amount,d.ticks,d.price_steps,d.effective_at,d.publication_order,d.actor_id,d.request_id,d.reason);
 RETURN jsonb_build_object('id',d.id,'owner',market_data.curve_shock_owner(d),'revision',d.revision,
  'effectiveAt',d.effective_at,'default',market_data.curve_shock_policy(d),'changed',true);
END$$;

CREATE OR REPLACE FUNCTION security.curve_shock_default_authority(catalog uuid,writing boolean) RETURNS timestamptz
LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog AS $$
DECLARE candidate timestamptz;deadline timestamptz;permission text;
BEGIN
 IF writing IS NULL OR pg_has_role(session_user,'openetrm_risk_worker','MEMBER')
  OR writing AND security.current_write_context() IS NOT TRUE
 THEN RAISE EXCEPTION 'curve_shock_default_denied' USING ERRCODE='42501';END IF;
 FOREACH permission IN ARRAY CASE WHEN writing THEN ARRAY['ReadMarketData','WriteMarketDefinitions'] ELSE ARRAY['ReadMarketData'] END LOOP
  candidate=security.authority_until(permission);
  IF candidate IS NULL OR NOT isfinite(candidate) OR clock_timestamp()>=candidate OR security.market_access(catalog,permission) IS NOT TRUE
  THEN RAISE EXCEPTION 'curve_shock_default_denied' USING ERRCODE='42501';END IF;
  deadline=least(deadline,candidate);
 END LOOP;
 RETURN deadline;
END$$;

CREATE OR REPLACE FUNCTION security.record_curve_shock_default(catalog uuid,context uuid,as_of timestamptz,body jsonb) RETURNS jsonb
LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog SET TimeZone='UTC' AS $$
DECLARE deadline timestamptz=security.curve_shock_default_authority(catalog,true);actor uuid=security.custom_curve_actor(catalog,'WriteMarketDefinitions');
 d market_data.curve_shock_defaults;prior market_data.curve_shock_default_commands;cut security.operation_read_coordinates;
 operation uuid;outcome jsonb;
BEGIN
 IF trading.rec_keys(body,ARRAY['requestId','owner','expectedRevision','default','effectiveAt','reason']) IS NOT TRUE
  OR jsonb_typeof(body->'requestId') IS DISTINCT FROM 'string' OR jsonb_typeof(body->'effectiveAt') NOT IN('string','null')
  OR jsonb_typeof(body->'reason') IS DISTINCT FROM 'string' OR length(btrim(body->>'reason')) NOT BETWEEN 1 AND 500
  OR jsonb_typeof(body->'expectedRevision') IS DISTINCT FROM 'number' OR body->>'expectedRevision' !~ '^(0|[1-9][0-9]{0,8})$'
  OR pg_column_size(body)>16384 OR actor IS NULL THEN RAISE EXCEPTION 'curve_shock_default_input';END IF;
 operation=(body->>'requestId')::uuid;
 IF operation='00000000-0000-0000-0000-000000000000'::uuid THEN RAISE EXCEPTION 'curve_shock_default_input';END IF;
 PERFORM pg_advisory_xact_lock(730849102);
 PERFORM security.require_curve_shock_default_commit(catalog,context,as_of,body->'owner',true,deadline);
 SELECT * INTO STRICT cut FROM security.operation_read_inputs i WHERE(i.catalog_id,i.id)=(catalog,context);
 d=market_data.curve_shock_stated(market_data.curve_shock_target(catalog,body->'owner',context,false),body->'default');
 d.effective_at=(body->>'effectiveAt')::timestamptz;
 IF d.effective_at IS NOT NULL AND(NOT isfinite(d.effective_at) OR d.effective_at<TIMESTAMPTZ '1901-01-01Z' OR d.effective_at>=TIMESTAMPTZ '2200-01-01Z')
 THEN RAISE EXCEPTION 'curve_shock_default_input';END IF;
 body=body||jsonb_build_object('owner',market_data.curve_shock_owner(d),'default',market_data.curve_shock_policy(d),'effectiveAt',d.effective_at,'reason',btrim(body->>'reason'));
 SELECT * INTO prior FROM market_data.curve_shock_default_commands r WHERE(r.catalog_id,r.actor_id,r.request_id)=(catalog,actor,operation);
 IF FOUND THEN
  IF prior.command<>body THEN RAISE EXCEPTION 'curve_shock_default_request_conflict';END IF;
  RETURN prior.outcome;
 END IF;
 outcome=market_data.append_curve_shock_default(d,(body->>'expectedRevision')::integer,actor,operation,body->>'reason')||jsonb_build_object('requestId',operation);
 INSERT INTO market_data.curve_shock_default_commands VALUES(catalog,actor,operation,body,(outcome->>'id')::uuid,outcome,
  jsonb_build_object('businessOn',cut.effective_on,'knownAt',cut.known_at,'systemId',cut.system_id,'timeline',cut.timeline),as_of,deadline);
 PERFORM security.require_curve_shock_default_commit(catalog,context,as_of,body->'owner',true,deadline);
 RETURN outcome;
EXCEPTION WHEN invalid_text_representation OR numeric_value_out_of_range OR invalid_datetime_format OR datetime_field_overflow
 THEN RAISE EXCEPTION 'curve_shock_default_input';
END$$;

CREATE OR REPLACE FUNCTION security.curve_shock_default_status(catalog uuid,operation uuid) RETURNS jsonb
LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog SET TimeZone='UTC' AS $$
DECLARE deadline timestamptz=security.curve_shock_default_authority(catalog,true);actor uuid=security.custom_curve_actor(catalog,'WriteMarketDefinitions');
 command market_data.curve_shock_default_commands;
BEGIN
 SELECT * INTO command FROM market_data.curve_shock_default_commands r WHERE(r.catalog_id,r.actor_id,r.request_id)=(catalog,actor,operation);
 IF NOT FOUND THEN RETURN jsonb_build_object('state','not_recorded','outcome',NULL);END IF;
 IF clock_timestamp()>=deadline THEN RAISE EXCEPTION 'curve_shock_default_denied' USING ERRCODE='42501';END IF;
 RETURN jsonb_build_object('state','recorded','outcome',command.outcome,'command',command.command,'sourceInputs',command.source_inputs,'asOf',command.source_as_of);
END$$;

CREATE OR REPLACE FUNCTION security.curve_shock_first_defaults_status(catalog uuid,request uuid,command jsonb) RETURNS jsonb
LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog SET TimeZone='UTC' AS $$
DECLARE deadline timestamptz=security.curve_shock_default_authority(catalog,true);actor uuid=security.custom_curve_actor(catalog,'WriteMarketDefinitions');
 prior market_data.curve_shock_first_default_requests;
BEGIN
 IF actor IS NULL OR request IS NULL OR jsonb_typeof(command) IS DISTINCT FROM 'object' THEN RAISE EXCEPTION 'curve_shock_default_input';END IF;
 SELECT * INTO prior FROM market_data.curve_shock_first_default_requests r WHERE(r.catalog_id,r.actor_id,r.request_id)=(catalog,actor,request);
 IF NOT FOUND THEN RETURN jsonb_build_object('state','not_recorded');END IF;
 IF clock_timestamp()>=deadline THEN RAISE EXCEPTION 'curve_shock_default_denied' USING ERRCODE='42501';END IF;
 IF prior.command<>command THEN RAISE EXCEPTION 'curve_shock_default_request_conflict';END IF;
 RETURN jsonb_build_object('state','recorded','outcome',prior.outcome);
END$$;

CREATE OR REPLACE FUNCTION security.record_curve_shock_first_defaults(catalog uuid,request uuid,command jsonb,outcome jsonb) RETURNS jsonb
LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog SET TimeZone='UTC' AS $$
DECLARE deadline timestamptz=security.curve_shock_default_authority(catalog,true);actor uuid=security.custom_curve_actor(catalog,'WriteMarketDefinitions');
 prior market_data.curve_shock_first_default_requests;
BEGIN
 IF actor IS NULL OR request IS NULL OR request='00000000-0000-0000-0000-000000000000'::uuid
  OR jsonb_typeof(command) IS DISTINCT FROM 'object' OR jsonb_typeof(outcome) IS DISTINCT FROM 'object'
  OR outcome->>'requestId' IS DISTINCT FROM request::text THEN RAISE EXCEPTION 'curve_shock_default_input';END IF;
 PERFORM pg_advisory_xact_lock(730849102);
 SELECT * INTO prior FROM market_data.curve_shock_first_default_requests r WHERE(r.catalog_id,r.actor_id,r.request_id)=(catalog,actor,request);
 IF FOUND THEN
  IF prior.command<>command THEN RAISE EXCEPTION 'curve_shock_default_request_conflict';END IF;
  RETURN prior.outcome;
 END IF;
 IF clock_timestamp()>=deadline THEN RAISE EXCEPTION 'curve_shock_default_denied' USING ERRCODE='42501';END IF;
 INSERT INTO market_data.curve_shock_first_default_requests VALUES(catalog,actor,request,command,outcome);
 RETURN outcome;
END$$;

CREATE OR REPLACE FUNCTION security.vol_surface_shock_default_authority(catalog uuid,writing boolean) RETURNS timestamptz
LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog AS $$
DECLARE candidate timestamptz;deadline timestamptz;permission text;
BEGIN
 IF writing IS NULL OR pg_has_role(session_user,'openetrm_risk_worker','MEMBER')
  OR writing AND security.current_write_context() IS NOT TRUE
 THEN RAISE EXCEPTION 'vol_surface_shock_default_denied' USING ERRCODE='42501'; END IF;
 FOREACH permission IN ARRAY CASE WHEN writing THEN ARRAY['ReadMarketData','WriteMarketDefinitions'] ELSE ARRAY['ReadMarketData'] END LOOP
  candidate=security.authority_until(permission);
  IF candidate IS NULL OR NOT isfinite(candidate) OR clock_timestamp()>=candidate
   OR security.market_access(catalog,permission) IS NOT TRUE
  THEN RAISE EXCEPTION 'vol_surface_shock_default_denied' USING ERRCODE='42501'; END IF;
  deadline=least(deadline,candidate);
 END LOOP;
 RETURN deadline;
END$$;

CREATE OR REPLACE FUNCTION security.record_vol_surface_shock_default(catalog uuid,context uuid,as_of timestamptz,body jsonb) RETURNS jsonb
LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog SET TimeZone='UTC' AS $$
DECLARE deadline timestamptz=security.vol_surface_shock_default_authority(catalog,true);
 actor uuid=security.custom_curve_actor(catalog,'WriteMarketDefinitions');
 d market_data.vol_surface_shock_defaults;prior market_data.vol_surface_shock_default_commands;
 cut security.operation_read_coordinates;operation uuid;outcome jsonb;
BEGIN
 IF trading.rec_keys(body,ARRAY['requestId','owner','expectedRevision','default','effectiveAt','reason']) IS NOT TRUE
  OR jsonb_typeof(body->'requestId') IS DISTINCT FROM 'string' OR jsonb_typeof(body->'effectiveAt') NOT IN('string','null')
  OR jsonb_typeof(body->'reason') IS DISTINCT FROM 'string' OR length(btrim(body->>'reason')) NOT BETWEEN 1 AND 500
  OR jsonb_typeof(body->'expectedRevision') IS DISTINCT FROM 'number' OR body->>'expectedRevision' !~ '^(0|[1-9][0-9]{0,8})$'
  OR pg_column_size(body)>16384 OR actor IS NULL
 THEN RAISE EXCEPTION 'vol_surface_shock_default_input'; END IF;
 operation=(body->>'requestId')::uuid;
 IF operation='00000000-0000-0000-0000-000000000000'::uuid THEN RAISE EXCEPTION 'vol_surface_shock_default_input'; END IF;
 PERFORM pg_advisory_xact_lock(730849102);
 PERFORM security.require_vol_surface_shock_default_commit(catalog,context,as_of,body->'owner',true,deadline);
 SELECT * INTO STRICT cut FROM security.operation_read_inputs i WHERE(i.catalog_id,i.id)=(catalog,context);
 d=market_data.vol_surface_shock_stated(market_data.vol_surface_shock_target(catalog,body->'owner',context,false),body->'default');
 d.effective_at=(body->>'effectiveAt')::timestamptz;
 IF d.effective_at IS NOT NULL AND(NOT isfinite(d.effective_at) OR d.effective_at<TIMESTAMPTZ '1901-01-01Z' OR d.effective_at>=TIMESTAMPTZ '2200-01-01Z')
 THEN RAISE EXCEPTION 'vol_surface_shock_default_input'; END IF;
 body=body||jsonb_build_object('owner',market_data.vol_surface_shock_owner(d),'default',market_data.vol_surface_shock_policy(d),
  'effectiveAt',d.effective_at,'reason',btrim(body->>'reason'));
 SELECT * INTO prior FROM market_data.vol_surface_shock_default_commands r WHERE(r.catalog_id,r.actor_id,r.request_id)=(catalog,actor,operation);
 IF FOUND THEN
  IF prior.command<>body THEN RAISE EXCEPTION 'vol_surface_shock_default_request_conflict'; END IF;
  RETURN prior.outcome;
 END IF;
 outcome=market_data.append_vol_surface_shock_default(d,(body->>'expectedRevision')::integer,actor,operation,body->>'reason')||jsonb_build_object('requestId',operation);
 INSERT INTO market_data.vol_surface_shock_default_commands VALUES(catalog,actor,operation,body,(outcome->>'id')::uuid,outcome,
  jsonb_build_object('businessOn',cut.effective_on,'knownAt',cut.known_at,'systemId',cut.system_id,'timeline',cut.timeline),as_of,deadline);
 PERFORM security.require_vol_surface_shock_default_commit(catalog,context,as_of,body->'owner',true,deadline);
 RETURN outcome;
EXCEPTION WHEN invalid_text_representation OR numeric_value_out_of_range OR invalid_datetime_format OR datetime_field_overflow THEN
 RAISE EXCEPTION 'vol_surface_shock_default_input';
END$$;

CREATE OR REPLACE FUNCTION security.vol_surface_shock_default_status(catalog uuid,operation uuid) RETURNS jsonb
LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog SET TimeZone='UTC' AS $$
DECLARE deadline timestamptz=security.vol_surface_shock_default_authority(catalog,true);
 actor uuid=security.custom_curve_actor(catalog,'WriteMarketDefinitions');
 command market_data.vol_surface_shock_default_commands;
BEGIN
 SELECT * INTO command FROM market_data.vol_surface_shock_default_commands r WHERE(r.catalog_id,r.actor_id,r.request_id)=(catalog,actor,operation);
 IF NOT FOUND THEN RETURN jsonb_build_object('state','not_recorded','outcome',NULL); END IF;
 IF clock_timestamp()>=deadline THEN RAISE EXCEPTION 'vol_surface_shock_default_denied' USING ERRCODE='42501'; END IF;
 RETURN jsonb_build_object('state','recorded','outcome',command.outcome,'command',command.command,'sourceInputs',command.source_inputs,'asOf',command.source_as_of);
END$$;

CREATE OR REPLACE FUNCTION security.curve_vol_shock_default_authority(catalog uuid,writing boolean) RETURNS timestamptz
LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog AS $$
DECLARE candidate timestamptz; deadline timestamptz; permission text;
BEGIN
 PERFORM 1 FROM security.epoch WHERE id=true FOR SHARE;
 IF writing IS NULL OR pg_has_role(session_user,'openetrm_risk_worker','MEMBER')
  OR writing AND security.current_write_context() IS NOT TRUE
  OR writing AND EXISTS(SELECT 1 FROM security.request_contexts c JOIN security.principals p ON p.id=c.actor_id
    WHERE c.backend_pid=pg_backend_pid() AND c.transaction_id=pg_current_xact_id_if_assigned()
      AND c.runtime_login=session_user AND c.expires_at>clock_timestamp() AND p.kind='agent')
 THEN RAISE EXCEPTION 'curve_vol_shock_default_denied' USING ERRCODE='42501'; END IF;
 FOREACH permission IN ARRAY CASE WHEN writing THEN ARRAY['ReadMarketData','WriteMarketDefinitions'] ELSE ARRAY['ReadMarketData'] END LOOP
  candidate=security.authority_until(permission);
  IF candidate IS NULL OR NOT isfinite(candidate) OR clock_timestamp()>=candidate
   OR security.market_access(catalog,permission) IS NOT TRUE
  THEN RAISE EXCEPTION 'curve_vol_shock_default_denied' USING ERRCODE='42501'; END IF;
  deadline=least(deadline,candidate);
 END LOOP;
 RETURN deadline;
END$$;

CREATE OR REPLACE FUNCTION security.record_curve_vol_shock_default(catalog uuid,context uuid,as_of timestamptz,body jsonb) RETURNS jsonb
LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog SET TimeZone='UTC' AS $$
DECLARE deadline timestamptz=security.curve_vol_shock_default_authority(catalog,true);
 actor uuid=security.custom_curve_actor(catalog,'WriteMarketDefinitions');
 c market_data.curves; d market_data.curve_vol_shock_defaults; prior market_data.curve_vol_shock_default_commands;
 cut security.operation_read_coordinates; operation uuid; expected integer; outcome jsonb;
BEGIN
 IF trading.rec_keys(body,ARRAY['requestId','owner','expectedRevision','default','effectiveAt','reason']) IS NOT TRUE
  OR jsonb_typeof(body->'requestId') IS DISTINCT FROM 'string' OR jsonb_typeof(body->'effectiveAt') NOT IN('string','null')
  OR jsonb_typeof(body->'reason') IS DISTINCT FROM 'string' OR length(btrim(body->>'reason')) NOT BETWEEN 1 AND 500
  OR jsonb_typeof(body->'expectedRevision') IS DISTINCT FROM 'number' OR body->>'expectedRevision' !~ '^(0|[1-9][0-9]{0,8})$'
  OR pg_column_size(body)>16384 OR actor IS NULL
 THEN RAISE EXCEPTION 'curve_vol_shock_default_input'; END IF;
 operation=(body->>'requestId')::uuid;
 expected=(body->>'expectedRevision')::integer;
 IF operation='00000000-0000-0000-0000-000000000000'::uuid THEN RAISE EXCEPTION 'curve_vol_shock_default_input'; END IF;
 PERFORM pg_advisory_xact_lock(730849102);
 PERFORM security.require_curve_vol_shock_default_commit(catalog,context,as_of,body->'owner',true,deadline);
 SELECT * INTO STRICT cut FROM security.operation_read_inputs i WHERE(i.catalog_id,i.id)=(catalog,context);
 c=market_data.curve_vol_curve(catalog,body->'owner',context,'curve_vol_shock_owner','curve_vol_shock_default_source');
 d.catalog_id=catalog; d.definition_revision_id=c.revision_id; d.curve_code=c.code;
 d=market_data.curve_vol_shock_stated(d,body->'default');
 d.effective_at=(body->>'effectiveAt')::timestamptz;
 IF d.effective_at IS NOT NULL AND(NOT isfinite(d.effective_at) OR d.effective_at<TIMESTAMPTZ '1901-01-01Z' OR d.effective_at>=TIMESTAMPTZ '2200-01-01Z')
 THEN RAISE EXCEPTION 'curve_vol_shock_default_input'; END IF;
 body=body||jsonb_build_object(
  'requestId',operation,'expectedRevision',expected,
  'owner',market_data.curve_vol_owner_json(catalog,c.revision_id,c.code),
  'default',market_data.curve_vol_shock_policy(d),
  'effectiveAt',d.effective_at,'reason',btrim(body->>'reason'));
 SELECT * INTO prior FROM market_data.curve_vol_shock_default_commands r WHERE(r.catalog_id,r.actor_id,r.request_id)=(catalog,actor,operation);
 IF FOUND THEN
  IF prior.command<>body THEN RAISE EXCEPTION 'curve_vol_shock_default_request_conflict'; END IF;
  RETURN prior.outcome;
 END IF;
 outcome=market_data.append_curve_vol_shock_default(d,expected,actor,operation,body->>'reason')||jsonb_build_object('requestId',operation);
 INSERT INTO market_data.curve_vol_shock_default_commands VALUES(catalog,actor,operation,body,(outcome->>'id')::uuid,outcome,
  jsonb_build_object('businessOn',cut.effective_on,'knownAt',cut.known_at,'systemId',cut.system_id,'timeline',cut.timeline),as_of,deadline);
 PERFORM security.require_curve_vol_shock_default_commit(catalog,context,as_of,body->'owner',true,deadline);
 RETURN outcome;
EXCEPTION WHEN invalid_text_representation OR numeric_value_out_of_range OR invalid_datetime_format OR datetime_field_overflow THEN
 RAISE EXCEPTION 'curve_vol_shock_default_input';
END$$;

CREATE OR REPLACE FUNCTION security.curve_vol_shock_default_status(catalog uuid,operation uuid) RETURNS jsonb
LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog SET TimeZone='UTC' AS $$
DECLARE deadline timestamptz=security.curve_vol_shock_default_authority(catalog,true);
 actor uuid=security.custom_curve_actor(catalog,'WriteMarketDefinitions');
 command market_data.curve_vol_shock_default_commands;
BEGIN
 SELECT * INTO command FROM market_data.curve_vol_shock_default_commands r WHERE(r.catalog_id,r.actor_id,r.request_id)=(catalog,actor,operation);
 IF NOT FOUND THEN RETURN jsonb_build_object('state','not_recorded','outcome',NULL); END IF;
 IF clock_timestamp()>=deadline THEN RAISE EXCEPTION 'curve_vol_shock_default_denied' USING ERRCODE='42501'; END IF;
 RETURN jsonb_build_object('state','recorded','outcome',command.outcome,'command',command.command,'sourceInputs',command.source_inputs,'asOf',command.source_as_of);
END$$;

CREATE OR REPLACE FUNCTION security.publish_curve_shock_default(catalog uuid,owner jsonb,policy jsonb,request uuid) RETURNS jsonb
LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog SET TimeZone='UTC' AS $$
DECLARE actor uuid=security.custom_curve_actor(catalog,'SealMarketDefinitions');d market_data.curve_shock_defaults;
 first market_data.curve_shock_defaults;published xid8;visible boolean;
BEGIN
 PERFORM security.curve_shock_default_authority(catalog,false);
 IF actor IS NULL OR request IS NULL OR owner->>'kind' NOT IN('defined_curve','custom_curve') THEN RAISE EXCEPTION 'curve_shock_default_input';END IF;
 PERFORM pg_advisory_xact_lock(730849102);
 d=market_data.curve_shock_stated(market_data.curve_shock_identity(catalog,owner),policy);
 IF d.owner_kind='defined_curve' THEN
  SELECT v.publication_xid INTO published FROM market_data.curve_definition_versions v
   WHERE(v.catalog_id,v.definition_id,v.version)=(catalog,d.definition_id,d.definition_version) AND v.state='published';
  visible=security.curve_definition_visible(catalog,d.definition_id,d.definition_version);
 ELSE
  SELECT v.publication_xid INTO published FROM market_data.custom_curve_versions v
   WHERE(v.catalog_id,v.curve_id,v.version)=(catalog,d.custom_curve_id,d.custom_curve_version) AND v.state='published';
  visible=security.custom_curve_visible(catalog,d.custom_curve_id,d.custom_curve_version);
 END IF;
 IF published IS DISTINCT FROM pg_current_xact_id() THEN
  IF published IS NULL OR visible IS NOT TRUE THEN RAISE EXCEPTION 'curve_shock_default_source' USING ERRCODE='42501';END IF;
  SELECT * INTO first FROM market_data.curve_shock_defaults v
   WHERE v.catalog_id=catalog AND v.owner_key=market_data.curve_shock_owner_key(d) AND v.revision=1;
  IF first.id IS NULL OR first.effective_at IS NOT NULL OR market_data.curve_shock_policy(first)<>market_data.curve_shock_policy(d)
  THEN RAISE EXCEPTION 'curve_shock_default_publication';END IF;
  RETURN jsonb_build_object('id',first.id,'owner',market_data.curve_shock_owner(first),'revision',1,
   'effectiveAt',NULL,'default',market_data.curve_shock_policy(first),'changed',false);
 END IF;
 d=market_data.curve_shock_stated(market_data.curve_shock_target(catalog,owner,NULL,true),policy);
 RETURN market_data.append_curve_shock_default(d,0,actor,request,'Published with the curve version.');
END$$;


COMMIT;
