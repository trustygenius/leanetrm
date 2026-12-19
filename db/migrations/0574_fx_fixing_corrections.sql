-- module: core
-- FX fixing corrections (D552). security.record_fx_fixing (0520) held the
-- observation a correction replaces in a variable named like a column of
-- market_data.observations, so PL/pgSQL refused every correction as an
-- ambiguous column reference and no FX fixing correction could be recorded.
-- The function is replaced with that variable renamed. Its inputs, outcomes,
-- stored commands, replay and authorization are unchanged; no stored data
-- changes. Current consumers: FxWorkspaceStore (POST /api/fx/fixings/record)
-- and the FX markets fixing form.
BEGIN;
SET LOCAL search_path=pg_catalog;
SET LOCAL lock_timeout='5s';
SELECT 1 FROM security.epoch WHERE id=true FOR UPDATE;
SELECT pg_advisory_xact_lock(730849102);

-- Replace only the exact function 0520 installed.
DO $upgrade$
DECLARE p record;acl_sorted text[];BEGIN
 SELECT f.*,l.lanname INTO p FROM pg_proc f JOIN pg_language l ON l.oid=f.prolang
  WHERE f.oid=to_regprocedure('security.record_fx_fixing(uuid,jsonb)');
 IF NOT FOUND THEN RAISE EXCEPTION 'fx_fixing_upgrade: unexpected helper %','security.record_fx_fixing(uuid,jsonb)';END IF;
 SELECT array_agg(a::text ORDER BY a::text COLLATE "C") INTO acl_sorted FROM unnest(coalesce(p.proacl,acldefault('f',p.proowner))) a;
 IF md5(p.prosrc) IS DISTINCT FROM 'ba3c24f7e6b49f4941ad5f6d5dcb8aa3' OR p.lanname IS DISTINCT FROM 'plpgsql'
  OR p.proowner<>'openetrm_security_owner'::regrole OR NOT p.prosecdef
  OR p.prorettype<>'jsonb'::regtype OR p.prokind<>'f' OR p.proretset OR p.proisstrict OR p.proleakproof
  OR p.provolatile<>'v' OR p.proparallel<>'u'
  OR p.proconfig IS DISTINCT FROM ARRAY['search_path=pg_catalog','TimeZone=UTC']
  OR p.proargnames IS DISTINCT FROM ARRAY['catalog','body'] OR p.proargmodes IS NOT NULL OR p.proallargtypes IS NOT NULL
  OR p.provariadic<>0 OR p.pronargs<>2 OR p.pronargdefaults<>0 OR p.proargdefaults IS NOT NULL
  OR p.probin IS NOT NULL OR p.prosqlbody IS NOT NULL OR p.procost<>100 OR p.prorows<>0
  OR p.prosupport<>0 OR p.protrftypes IS NOT NULL
  OR acl_sorted IS DISTINCT FROM ARRAY['openetrm_runtime=X/openetrm_security_owner','openetrm_security_owner=X/openetrm_security_owner']
 THEN RAISE EXCEPTION 'fx_fixing_upgrade: unexpected helper %','security.record_fx_fixing(uuid,jsonb)';END IF;
END$upgrade$;

CREATE OR REPLACE FUNCTION security.record_fx_fixing(catalog uuid,body jsonb) RETURNS jsonb
LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog SET TimeZone='UTC' AS $$
DECLARE
 deadline timestamptz=security.fx_authority(catalog,ARRAY['ReadMarketData','ImportObservations'],true);
 actor uuid=security.custom_curve_actor(catalog,'ImportObservations');
 operation uuid; def_rev uuid; ccode text; anchor_at timestamptz; published_at timestamptz;
 val_num numeric; event_id text; rev_id text; corrected_id uuid;
 fx_def market_data.fx_curves; prior_cmd market_data.fx_fixing_commands;
 existing_obs market_data.observations; existing_rel market_data.fx_fixing_releases;
 prev_obs market_data.observations; prev_rel market_data.fx_fixing_releases;
 first_obs uuid; obs_id uuid; received_at timestamptz; canonical jsonb; outcome jsonb;
BEGIN
 IF trading.rec_keys(body,ARRAY['requestId','definitionRevisionId','curveCode','anchorAt','publishedAt',
   'value','sourceEventId','sourceRevisionId','correctsObservationId']) IS NOT TRUE
  OR jsonb_typeof(body->'requestId') IS DISTINCT FROM 'string'
  OR jsonb_typeof(body->'definitionRevisionId') IS DISTINCT FROM 'string'
  OR jsonb_typeof(body->'curveCode') IS DISTINCT FROM 'string'
  OR jsonb_typeof(body->'anchorAt') IS DISTINCT FROM 'string'
  OR jsonb_typeof(body->'publishedAt') IS DISTINCT FROM 'string'
  OR jsonb_typeof(body->'value') IS DISTINCT FROM 'string'
  OR body->>'value' !~ '^(0|[1-9][0-9]{0,23})(\.[0-9]{1,18})?$'
  OR jsonb_typeof(body->'sourceEventId') IS DISTINCT FROM 'string'
  OR jsonb_typeof(body->'sourceRevisionId') IS DISTINCT FROM 'string'
  OR jsonb_typeof(body->'correctsObservationId') NOT IN('string','null')
  OR pg_column_size(body)>16384
  OR actor IS NULL
 THEN RAISE EXCEPTION 'fx_fixing_input'; END IF;

 operation=(body->>'requestId')::uuid;
 def_rev=(body->>'definitionRevisionId')::uuid;
 ccode=btrim(body->>'curveCode');
 anchor_at=(body->>'anchorAt')::timestamptz;
 published_at=(body->>'publishedAt')::timestamptz;
 val_num=(body->>'value')::numeric;
 event_id=btrim(body->>'sourceEventId');
 rev_id=btrim(body->>'sourceRevisionId');
 corrected_id=CASE WHEN body->>'correctsObservationId' IS NULL THEN NULL ELSE (body->>'correctsObservationId')::uuid END;

 IF operation='00000000-0000-0000-0000-000000000000'::uuid OR val_num<=0
  OR length(event_id) NOT BETWEEN 1 AND 200 OR length(rev_id) NOT BETWEEN 1 AND 64
  OR NOT isfinite(anchor_at) OR NOT isfinite(published_at)
  OR published_at<anchor_at OR published_at>clock_timestamp()
 THEN RAISE EXCEPTION 'fx_fixing_input'; END IF;

 SELECT * INTO fx_def FROM market_data.fx_curves f
  WHERE(f.catalog_id,f.revision_id,f.code)=(catalog,def_rev,ccode);
 IF NOT FOUND
  OR NOT EXISTS(SELECT 1 FROM market_data.revisions mr WHERE(mr.catalog_id,mr.id)=(catalog,def_rev) AND mr.state='sealed')
  OR NOT EXISTS(SELECT 1 FROM ref_data.revisions rr WHERE(rr.catalog_id,rr.id)=(fx_def.reference_catalog_id,fx_def.reference_revision_id) AND rr.state='sealed')
  OR security.custom_curve_source_visible(catalog,def_rev) IS NOT TRUE
  OR security.reference_access(fx_def.reference_catalog_id,'ReadMarketData') IS NOT TRUE
  OR security.reference_version_visible(fx_def.reference_catalog_id,fx_def.reference_revision_id) IS NOT TRUE
 THEN RAISE EXCEPTION 'fx_fixing_source' USING ERRCODE='42501'; END IF;

 canonical=jsonb_build_object(
  'requestId',operation,'definitionRevisionId',def_rev,'curveCode',ccode,
  'anchorAt',anchor_at,'publishedAt',published_at,'value',trim_scale(val_num)::text,
  'sourceEventId',event_id,'sourceRevisionId',rev_id,'correctsObservationId',corrected_id);

 PERFORM pg_advisory_xact_lock(730849102);

 SELECT * INTO prior_cmd FROM market_data.fx_fixing_commands r WHERE(r.catalog_id,r.actor_id,r.request_id)=(catalog,actor,operation);
 IF FOUND THEN
  IF clock_timestamp()>=deadline THEN RAISE EXCEPTION 'fx_denied' USING ERRCODE='42501'; END IF;
  IF prior_cmd.command<>canonical THEN RAISE EXCEPTION 'fx_fixing_request_conflict'; END IF;
  RETURN prior_cmd.outcome;
 END IF;

 -- Duplicate-fact idempotency (D238): identical source event/revision + value returns existing fact.
 SELECT * INTO existing_obs FROM market_data.observations o
  WHERE(o.catalog_id,o.source_code,o.source_event_id,o.source_revision_id)=(catalog,fx_def.source_code,event_id,rev_id);
 IF FOUND THEN
  SELECT * INTO existing_rel FROM market_data.fx_fixing_releases r WHERE(r.catalog_id,r.observation_id)=(catalog,existing_obs.id);
  IF existing_rel.observation_id IS NULL
   OR existing_obs.definition_revision_id IS DISTINCT FROM def_rev
   OR existing_obs.series_id IS DISTINCT FROM fx_def.spot_series_id
   OR existing_obs.observed_at IS DISTINCT FROM anchor_at
   OR existing_obs.value IS DISTINCT FROM val_num
   OR existing_obs.corrects_id IS DISTINCT FROM corrected_id
   OR existing_rel.curve_code IS DISTINCT FROM ccode
   OR existing_rel.published_at IS DISTINCT FROM published_at
  THEN RAISE EXCEPTION 'fx_fixing_conflict'; END IF;
  outcome=jsonb_build_object(
   'observationId',existing_obs.id,'firstObservationId',existing_rel.first_observation_id,
   'correctsObservationId',existing_obs.corrects_id,'definitionRevisionId',def_rev,'curveCode',ccode,
   'anchorAt',existing_rel.anchor_at,'publishedAt',existing_rel.published_at,
   'value',trim_scale(existing_obs.value)::text,'sourceEventId',event_id,'sourceRevisionId',rev_id,
   'changed',false,'requestId',operation);
  INSERT INTO market_data.fx_fixing_commands VALUES(catalog,actor,operation,canonical,existing_obs.id,outcome,deadline);
  IF clock_timestamp()>=deadline THEN RAISE EXCEPTION 'fx_denied' USING ERRCODE='42501'; END IF;
  RETURN outcome;
 END IF;

 received_at=greatest(published_at,clock_timestamp());
 IF corrected_id IS NOT NULL THEN
  SELECT * INTO prev_obs FROM market_data.observations o WHERE(o.catalog_id,o.id)=(catalog,corrected_id);
  SELECT * INTO prev_rel FROM market_data.fx_fixing_releases r WHERE(r.catalog_id,r.observation_id)=(catalog,corrected_id);
  IF prev_obs.id IS NULL OR prev_rel.observation_id IS NULL
   OR prev_obs.source_event_id IS DISTINCT FROM event_id
   OR (prev_rel.definition_revision_id,prev_rel.curve_code,prev_rel.anchor_at,prev_rel.published_at)
     IS DISTINCT FROM (def_rev,ccode,anchor_at,published_at)
  THEN RAISE EXCEPTION 'fx_fixing_lineage'; END IF;
  first_obs=prev_rel.first_observation_id;
  IF received_at<prev_obs.received_at THEN received_at=prev_obs.received_at; END IF;
 END IF;

 obs_id=gen_random_uuid();
 IF first_obs IS NULL THEN first_obs=obs_id; END IF;

 INSERT INTO market_data.observations(
  catalog_id,id,definition_revision_id,series_id,reference_catalog_id,reference_revision_id,
  source_code,source_event_id,source_revision_id,role,publication_state,observed_at,received_at,value,corrects_id)
 VALUES(
  catalog,obs_id,def_rev,fx_def.spot_series_id,fx_def.reference_catalog_id,fx_def.reference_revision_id,
  fx_def.source_code,event_id,rev_id,'index_fixing','final',anchor_at,received_at,val_num,corrected_id);

 INSERT INTO market_data.fx_fixing_releases(
  catalog_id,observation_id,definition_revision_id,curve_code,first_observation_id,anchor_at,published_at)
 VALUES(
  catalog,obs_id,def_rev,ccode,first_obs,anchor_at,published_at);

 outcome=jsonb_build_object(
  'observationId',obs_id,'firstObservationId',first_obs,'correctsObservationId',corrected_id,
  'definitionRevisionId',def_rev,'curveCode',ccode,'anchorAt',anchor_at,'publishedAt',published_at,
  'value',trim_scale(val_num)::text,'sourceEventId',event_id,'sourceRevisionId',rev_id,
  'changed',true,'requestId',operation);
 INSERT INTO market_data.fx_fixing_commands VALUES(catalog,actor,operation,canonical,obs_id,outcome,deadline);
 IF clock_timestamp()>=deadline THEN RAISE EXCEPTION 'fx_denied' USING ERRCODE='42501'; END IF;
 RETURN outcome;
EXCEPTION WHEN invalid_text_representation OR numeric_value_out_of_range OR invalid_datetime_format OR datetime_field_overflow THEN
 RAISE EXCEPTION 'fx_fixing_input';
END$$;
COMMIT;
