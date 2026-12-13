-- module: core
-- D512 Increment 7 (D575): Off-anchor / OTC volatility surface coordinate policies.
-- Adds explicit nullable strike_interpolation_policy ('none' | 'total_variance_linear_v1' |
-- 'residual_cubic_spline_v1'), strike_extrapolation_policy ('refuse' | 'flat_variance_v1' |
-- 'model_continuation_v1'), and time_interpolation_policy ('none' | 'total_variance_linear_v1')
-- to market_data.vol_surface_definition_versions with zero synthetic backfill on pre-0539 rows,
-- byte-identical D238 save replay continuity when omitted, explicit strike extrapolation and
-- static-arbitrage refuse-policy guardrails, and echoing across all definition, binding,
-- surface, library, fit-definition and worker readers.
BEGIN;
SET LOCAL search_path=pg_catalog;
SET LOCAL lock_timeout='5s';
SELECT 1 FROM security.epoch WHERE id FOR UPDATE;
SELECT pg_advisory_xact_lock(730849102);

-- Guard every existing function replaced or patched by this migration.
DO $guard$ DECLARE spec record; p pg_proc; BEGIN
 FOR spec IN SELECT * FROM (VALUES
  ('market_data.vol_surface_binding_document(market_data.vol_surface_bindings,timestamp with time zone)'::regprocedure,
   '72fb4628d882fc4f21836dbaffb059366d70685e13237616f00e4e89348d2b9e',
   false, 's', '{openetrm_security_owner=X/openetrm_security_owner}', ARRAY['search_path=pg_catalog','TimeZone=UTC']::text[]),
  ('risk.read_job_vol_surfaces(uuid,uuid)'::regprocedure,
   'c12df4ba55dcfc671b1449c7111fdf973ceb6165af1407b703004ed2ba80c143',
   true, 'v', '{openetrm_security_owner=X/openetrm_security_owner,openetrm_risk_worker=X/openetrm_security_owner}', ARRAY['search_path=pg_catalog','TimeZone=UTC']::text[]),
  ('risk.read_vol_surface_fit_definition(uuid,uuid)'::regprocedure,
   'd8ddbfc602dfa7204574d9147208af1206fa71bf707a5c30a6b83be8bcce7e82',
   true, 'v', '{openetrm_security_owner=X/openetrm_security_owner,openetrm_risk_worker=X/openetrm_security_owner}', ARRAY['search_path=pg_catalog','TimeZone=UTC']::text[]),
  ('security.read_bound_vol_surface(uuid,uuid,jsonb,date,uuid,timestamp with time zone,uuid[],uuid,integer)'::regprocedure,
   '19e88ff75b1e8d3f033b79ade1c3f3d8fe2d296a6ebf229bb9064d57411b8166',
   true, 'v', '{openetrm_security_owner=X/openetrm_security_owner,openetrm_runtime=X/openetrm_security_owner}', ARRAY['search_path=pg_catalog','TimeZone=UTC']::text[]),
  ('security.read_vol_surface(uuid,uuid,jsonb,date,text,uuid,timestamp with time zone,uuid[],uuid,integer)'::regprocedure,
   '6c52418f028f07ddad41bb7a37de1cf271923f6463f48242a19c3ce49aa397b2',
   true, 'v', '{openetrm_security_owner=X/openetrm_security_owner,openetrm_runtime=X/openetrm_security_owner}', ARRAY['search_path=pg_catalog']::text[]),
  ('security.read_vol_surface_definitions(uuid,uuid)'::regprocedure,
   '52014cb1d7bf43e4b79ed035ff571d49d306bd112f9017eb1551d7d824be8c27',
   true, 'v', '{openetrm_security_owner=X/openetrm_security_owner,openetrm_runtime=X/openetrm_security_owner}', ARRAY['search_path=pg_catalog','TimeZone=UTC']::text[]),
  ('security.record_vol_surface_binding(uuid,uuid,timestamp with time zone,jsonb)'::regprocedure,
   'c849c4b5de3511c0ef1d15c529653d43288909a18f8673a653199881b956021a',
   true, 'v', '{openetrm_security_owner=X/openetrm_security_owner,openetrm_runtime=X/openetrm_security_owner}', ARRAY['search_path=pg_catalog','TimeZone=UTC']::text[]),
  ('security.save_vol_surface_definition(uuid,jsonb)'::regprocedure,
   '01933eeb1f747e154954e68998e7b38da243e36fd8cdcf2b985fab6ceb2933eb',
   true, 'v', '{openetrm_security_owner=X/openetrm_security_owner,openetrm_runtime=X/openetrm_security_owner}', ARRAY['search_path=pg_catalog','TimeZone=UTC']::text[]),
  ('security.vol_surface_library(uuid,uuid,uuid,uuid,text,text,uuid,timestamp with time zone,uuid[],integer,integer,uuid,integer)'::regprocedure,
   '86e30c25bf36490f043c5e2e334a4162aa01d6610c7b9dafe23ddb7b4d0c746f',
   true, 'v', '{openetrm_security_owner=X/openetrm_security_owner,openetrm_runtime=X/openetrm_security_owner}', ARRAY['search_path=pg_catalog']::text[])
 ) v(signature, expected_sha, expected_secdef, expected_volatile, expected_acl, expected_config) LOOP
  SELECT * INTO STRICT p FROM pg_proc WHERE oid=spec.signature;
  IF encode(sha256(convert_to(pg_get_functiondef(p.oid),'UTF8')),'hex')<>spec.expected_sha
   OR p.proowner<>'openetrm_security_owner'::regrole
   OR p.prosecdef IS DISTINCT FROM spec.expected_secdef
   OR p.provolatile::text IS DISTINCT FROM spec.expected_volatile
   OR p.proacl::text IS DISTINCT FROM spec.expected_acl
   OR p.proconfig IS DISTINCT FROM spec.expected_config
   OR p.proisstrict OR p.proleakproof OR p.proparallel<>'u'
  THEN RAISE EXCEPTION 'vol_surface_otc_coordinates_upgrade: unexpected helper %', p.oid::regprocedure; END IF;
 END LOOP;
END$guard$;

-- 1. Add nullable off-anchor coordinate policy columns to vol_surface_definition_versions with zero backfill
--    on pre-0539 definitions. Enforce explicit strike extrapolation whenever strike interpolation is active,
--    and require static-arbitrage policy 'refuse' whenever off-anchor strike or time interpolation is active.
ALTER TABLE market_data.vol_surface_definition_versions
 ADD COLUMN strike_interpolation_policy text
  CHECK(strike_interpolation_policy IN('none','total_variance_linear_v1','residual_cubic_spline_v1')),
 ADD COLUMN strike_extrapolation_policy text
  CHECK(strike_extrapolation_policy IN('refuse','flat_variance_v1','model_continuation_v1')),
 ADD COLUMN time_interpolation_policy text
  CHECK(time_interpolation_policy IN('none','total_variance_linear_v1')),
 ADD CONSTRAINT vol_surface_definition_versions_strike_extrap_check
  CHECK(
   (coalesce(strike_interpolation_policy,'none') IN('total_variance_linear_v1','residual_cubic_spline_v1') AND strike_extrapolation_policy IS NOT NULL)
   OR (coalesce(strike_interpolation_policy,'none')='none' AND strike_extrapolation_policy IS NULL)
  ),
 ADD CONSTRAINT vol_surface_definition_versions_otc_arbitrage_refuse_check
  CHECK(
   (coalesce(strike_interpolation_policy,'none') NOT IN('total_variance_linear_v1','residual_cubic_spline_v1')
    AND coalesce(time_interpolation_policy,'none')<>'total_variance_linear_v1')
   OR arbitrage_policy IS NOT DISTINCT FROM 'refuse'
  ),
 ADD CONSTRAINT vol_surface_definition_versions_time_requires_strike_check
  CHECK(
   coalesce(time_interpolation_policy,'none')<>'total_variance_linear_v1'
   OR strike_interpolation_policy IS NOT NULL
  );

-- 2. Save optional strikeInterpolationPolicy, strikeExtrapolationPolicy and timeInterpolationPolicy while
--    preserving pre-0539 D238 canonical command digests byte-identically when omitted or null.
CREATE OR REPLACE FUNCTION security.save_vol_surface_definition(catalog uuid,body jsonb) RETURNS jsonb
LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog SET TimeZone='UTC' AS $$
DECLARE deadline timestamptz=security.vol_surface_definition_authority(catalog,'WriteMarketDefinitions',true);
 actor uuid=security.custom_curve_actor(catalog,'WriteMarketDefinitions');
 v_operation uuid;def jsonb;prod jsonb;v_code text;v_name text;v_model text;v_solver text;
 v_wing_rule text;v_arbitrage_policy text;v_strike_interp text;v_strike_extrap text;v_time_interp text;
 ref_catalog uuid;ref_revision uuid;v_product_code text;p ref_data.futures_option_products;
 target_id uuid;target_version integer;target_generation integer;expected_state text;
 canonical_def jsonb;canonical jsonb;v_digest text;prior market_data.vol_surface_definition_requests;
 existing_def market_data.vol_surface_definitions;old market_data.vol_surface_definition_versions;
 def_id uuid;new_version integer;new_generation integer;v_outcome jsonb;
BEGIN
 IF actor IS NULL OR pg_column_size(body)>16384
  OR trading.rec_keys(body,ARRAY['requestId','definition','id','version','generation','expectedState']) IS NOT TRUE
  OR jsonb_typeof(body->'requestId') IS DISTINCT FROM 'string'
  OR jsonb_typeof(body->'definition') IS DISTINCT FROM 'object'
  OR jsonb_typeof(body->'id') NOT IN('string','null')
  OR jsonb_typeof(body->'version') NOT IN('number','null')
  OR jsonb_typeof(body->'generation') NOT IN('number','null')
  OR jsonb_typeof(body->'expectedState') NOT IN('string','null')
 THEN RAISE EXCEPTION 'vol_surface_definition'; END IF;
 v_operation=(body->>'requestId')::uuid;
 IF v_operation='00000000-0000-0000-0000-000000000000'::uuid THEN RAISE EXCEPTION 'vol_surface_definition'; END IF;
 def=body->'definition';
 IF NOT(def ?& ARRAY['code','name','product','model','solverPolicy']
   AND (def - ARRAY['code','name','product','model','solverPolicy','transportWingRule','arbitragePolicy',
                    'strikeInterpolationPolicy','strikeExtrapolationPolicy','timeInterpolationPolicy'])='{}'::jsonb)
  OR jsonb_typeof(def->'code') IS DISTINCT FROM 'string'
  OR jsonb_typeof(def->'name') IS DISTINCT FROM 'string'
  OR jsonb_typeof(def->'product') IS DISTINCT FROM 'object'
  OR jsonb_typeof(def->'model') IS DISTINCT FROM 'string'
  OR jsonb_typeof(def->'solverPolicy') IS DISTINCT FROM 'string'
  OR(def ? 'transportWingRule' AND jsonb_typeof(def->'transportWingRule') NOT IN('string','null'))
  OR(def ? 'arbitragePolicy' AND jsonb_typeof(def->'arbitragePolicy') NOT IN('string','null'))
  OR(def ? 'strikeInterpolationPolicy' AND jsonb_typeof(def->'strikeInterpolationPolicy') NOT IN('string','null'))
  OR(def ? 'strikeExtrapolationPolicy' AND jsonb_typeof(def->'strikeExtrapolationPolicy') NOT IN('string','null'))
  OR(def ? 'timeInterpolationPolicy' AND jsonb_typeof(def->'timeInterpolationPolicy') NOT IN('string','null'))
 THEN RAISE EXCEPTION 'vol_surface_definition'; END IF;
 v_wing_rule=CASE WHEN def ? 'transportWingRule' AND jsonb_typeof(def->'transportWingRule')='string' THEN def->>'transportWingRule' ELSE NULL END;
 IF v_wing_rule IS NOT NULL AND v_wing_rule NOT IN('model_continuation_v1','refuse')
 THEN RAISE EXCEPTION 'vol_surface_definition'; END IF;
 v_arbitrage_policy=CASE WHEN def ? 'arbitragePolicy' AND jsonb_typeof(def->'arbitragePolicy')='string' THEN def->>'arbitragePolicy' ELSE NULL END;
 IF v_arbitrage_policy IS NOT NULL AND v_arbitrage_policy NOT IN('report','refuse')
 THEN RAISE EXCEPTION 'vol_surface_definition'; END IF;
 v_strike_interp=CASE WHEN def ? 'strikeInterpolationPolicy' AND jsonb_typeof(def->'strikeInterpolationPolicy')='string' THEN def->>'strikeInterpolationPolicy' ELSE NULL END;
 IF v_strike_interp IS NOT NULL AND v_strike_interp NOT IN('none','total_variance_linear_v1','residual_cubic_spline_v1')
 THEN RAISE EXCEPTION 'vol_surface_definition'; END IF;
 v_strike_extrap=CASE WHEN def ? 'strikeExtrapolationPolicy' AND jsonb_typeof(def->'strikeExtrapolationPolicy')='string' THEN def->>'strikeExtrapolationPolicy' ELSE NULL END;
 IF v_strike_extrap IS NOT NULL AND v_strike_extrap NOT IN('refuse','flat_variance_v1','model_continuation_v1')
 THEN RAISE EXCEPTION 'vol_surface_definition'; END IF;
 v_time_interp=CASE WHEN def ? 'timeInterpolationPolicy' AND jsonb_typeof(def->'timeInterpolationPolicy')='string' THEN def->>'timeInterpolationPolicy' ELSE NULL END;
 IF v_time_interp IS NOT NULL AND v_time_interp NOT IN('none','total_variance_linear_v1')
 THEN RAISE EXCEPTION 'vol_surface_definition'; END IF;
 prod=def->'product';
 IF trading.rec_keys(prod,ARRAY['referenceCatalogId','referenceRevisionId','code']) IS NOT TRUE
  OR jsonb_typeof(prod->'referenceCatalogId') IS DISTINCT FROM 'string'
  OR jsonb_typeof(prod->'referenceRevisionId') IS DISTINCT FROM 'string'
  OR jsonb_typeof(prod->'code') IS DISTINCT FROM 'string'
 THEN RAISE EXCEPTION 'vol_surface_product'; END IF;
 v_code=btrim(def->>'code');v_name=btrim(def->>'name');v_model=def->>'model';v_solver=def->>'solverPolicy';
 ref_catalog=(prod->>'referenceCatalogId')::uuid;ref_revision=(prod->>'referenceRevisionId')::uuid;v_product_code=btrim(prod->>'code');
 IF v_model NOT IN('smile_quadratic_log_moneyness_v1','smile_svi_raw_v1') THEN RAISE EXCEPTION 'vol_model_unknown'; END IF;
 IF v_model='smile_svi_raw_v1' AND v_arbitrage_policy IS NULL THEN RAISE EXCEPTION 'vol_arbitrage_policy_required'; END IF;
 IF v_strike_interp IN('total_variance_linear_v1','residual_cubic_spline_v1') THEN
  IF v_strike_extrap IS NULL THEN RAISE EXCEPTION 'vol_strike_extrapolation_required'; END IF;
 ELSIF v_strike_extrap IS NOT NULL THEN
  RAISE EXCEPTION 'vol_surface_definition';
 END IF;
 IF v_time_interp='total_variance_linear_v1' AND v_strike_interp IS NULL THEN
  RAISE EXCEPTION 'vol_surface_definition';
 END IF;
 IF v_strike_interp IN('total_variance_linear_v1','residual_cubic_spline_v1') OR v_time_interp='total_variance_linear_v1' THEN
  IF v_arbitrage_policy IS NULL THEN RAISE EXCEPTION 'vol_arbitrage_policy_required'; END IF;
  IF v_arbitrage_policy<>'refuse' THEN RAISE EXCEPTION 'vol_surface_definition'; END IF;
 END IF;
 IF v_code !~ '^[a-z][a-z0-9_.-]{0,63}$' OR length(v_name) NOT BETWEEN 1 AND 80
  OR v_solver NOT IN('american_futures_option_crr_v1','european_futures_option_black76_v1')
 THEN RAISE EXCEPTION 'vol_surface_definition'; END IF;
 IF NOT security.reference_access(ref_catalog,'ReadMarketData')
  OR NOT security.reference_version_visible(ref_catalog,ref_revision)
 THEN RAISE EXCEPTION 'vol_surface_product'; END IF;
 SELECT * INTO p FROM ref_data.futures_option_products x
  WHERE(x.catalog_id,x.revision_id,x.code)=(ref_catalog,ref_revision,v_product_code);
 IF NOT FOUND THEN RAISE EXCEPTION 'vol_surface_product'; END IF;
 IF v_solver IS DISTINCT FROM(CASE p.exercise_style WHEN 'american' THEN 'american_futures_option_crr_v1'
                                                    WHEN 'european' THEN 'european_futures_option_black76_v1' END)
 THEN RAISE EXCEPTION 'vol_surface_definition'; END IF;
 target_id=(body->>'id')::uuid;target_version=(body->>'version')::integer;
 target_generation=(body->>'generation')::integer;expected_state=body->>'expectedState';
 canonical_def=jsonb_build_object('code',v_code,'name',v_name,
  'product',jsonb_build_object('referenceCatalogId',ref_catalog,'referenceRevisionId',ref_revision,'code',v_product_code),
  'model',v_model,'solverPolicy',v_solver)
  ||CASE WHEN v_wing_rule IS NOT NULL THEN jsonb_build_object('transportWingRule',v_wing_rule) ELSE '{}'::jsonb END
  ||CASE WHEN v_arbitrage_policy IS NOT NULL THEN jsonb_build_object('arbitragePolicy',v_arbitrage_policy) ELSE '{}'::jsonb END
  ||CASE WHEN v_strike_interp IS NOT NULL THEN jsonb_build_object('strikeInterpolationPolicy',v_strike_interp) ELSE '{}'::jsonb END
  ||CASE WHEN v_strike_extrap IS NOT NULL THEN jsonb_build_object('strikeExtrapolationPolicy',v_strike_extrap) ELSE '{}'::jsonb END
  ||CASE WHEN v_time_interp IS NOT NULL THEN jsonb_build_object('timeInterpolationPolicy',v_time_interp) ELSE '{}'::jsonb END;
 canonical=jsonb_build_object('requestId',v_operation,'definition',canonical_def,
  'id',target_id,'version',target_version,'generation',target_generation,'expectedState',expected_state);
 v_digest=upper(encode(sha256(convert_to(canonical::text,'UTF8')),'hex'));
 PERFORM pg_advisory_xact_lock(730849102);
 PERFORM pg_advisory_xact_lock(730849154);
 SELECT * INTO prior FROM market_data.vol_surface_definition_requests r
  WHERE(r.catalog_id,r.actor_id,r.request_id)=(catalog,actor,v_operation);
 IF FOUND THEN
  IF prior.operation<>'save' OR prior.payload_sha256<>v_digest THEN RAISE EXCEPTION 'vol_surface_definition_conflict'; END IF;
  PERFORM security.vol_surface_definition_authority(catalog,'WriteMarketDefinitions',true);
  IF clock_timestamp()>=deadline THEN RAISE EXCEPTION 'vol_surface_definition_denied' USING ERRCODE='42501'; END IF;
  RETURN prior.outcome;
 END IF;
 IF target_id IS NULL THEN
  IF target_version IS NOT NULL OR target_generation IS NOT NULL OR expected_state IS NOT NULL
   OR EXISTS(SELECT 1 FROM market_data.vol_surface_definitions d WHERE(d.catalog_id,d.code)=(catalog,v_code))
  THEN RAISE EXCEPTION 'vol_surface_definition_conflict'; END IF;
  IF (SELECT count(*) FROM market_data.vol_surface_definitions d WHERE d.catalog_id=catalog)>=64
  THEN RAISE EXCEPTION 'vol_surface_definition'; END IF;
  def_id=gen_random_uuid();new_version=1;new_generation=1;
  INSERT INTO market_data.vol_surface_definitions(catalog_id,id,code) VALUES(catalog,def_id,v_code);
  INSERT INTO market_data.vol_surface_definition_versions(
   catalog_id,definition_id,version,generation,state,name,reference_catalog_id,reference_revision_id,product_code,model_id,solver_policy,
   transport_wing_rule,arbitrage_policy,strike_interpolation_policy,strike_extrapolation_policy,time_interpolation_policy)
  VALUES(catalog,def_id,new_version,new_generation,'draft',v_name,ref_catalog,ref_revision,v_product_code,v_model,v_solver,
   v_wing_rule,v_arbitrage_policy,v_strike_interp,v_strike_extrap,v_time_interp);
 ELSE
  IF target_version IS NULL OR target_generation IS NULL OR expected_state NOT IN('draft','published')
  THEN RAISE EXCEPTION 'vol_surface_definition_conflict'; END IF;
  SELECT * INTO existing_def FROM market_data.vol_surface_definitions d WHERE(d.catalog_id,d.id)=(catalog,target_id);
  SELECT * INTO old FROM market_data.vol_surface_definition_versions v
   WHERE(v.catalog_id,v.definition_id,v.version)=(catalog,target_id,target_version) FOR UPDATE;
  IF NOT FOUND OR existing_def.code IS DISTINCT FROM v_code
   OR old.generation IS DISTINCT FROM target_generation OR old.state IS DISTINCT FROM expected_state
  THEN RAISE EXCEPTION 'vol_surface_definition_conflict'; END IF;
  def_id=target_id;
  IF old.state='published' THEN
   IF(old.reference_catalog_id,old.product_code) IS DISTINCT FROM(ref_catalog,v_product_code)
   THEN RAISE EXCEPTION 'vol_surface_definition'; END IF;
   IF EXISTS(SELECT 1 FROM market_data.vol_surface_definition_versions v
     WHERE(v.catalog_id,v.definition_id)=(catalog,def_id) AND v.state='draft')
   THEN RAISE EXCEPTION 'vol_surface_definition_conflict'; END IF;
   SELECT max(v.version)+1 INTO new_version FROM market_data.vol_surface_definition_versions v
    WHERE(v.catalog_id,v.definition_id)=(catalog,def_id);
   IF new_version>64 THEN RAISE EXCEPTION 'vol_surface_definition'; END IF;
   new_generation=1;
   INSERT INTO market_data.vol_surface_definition_versions(
    catalog_id,definition_id,version,generation,state,name,reference_catalog_id,reference_revision_id,product_code,model_id,solver_policy,
    transport_wing_rule,arbitrage_policy,strike_interpolation_policy,strike_extrapolation_policy,time_interpolation_policy)
   VALUES(catalog,def_id,new_version,new_generation,'draft',v_name,ref_catalog,ref_revision,v_product_code,v_model,v_solver,
    v_wing_rule,v_arbitrage_policy,v_strike_interp,v_strike_extrap,v_time_interp);
  ELSE
   new_version=old.version;new_generation=old.generation+1;
   UPDATE market_data.vol_surface_definition_versions
    SET generation=new_generation,name=v_name,
        reference_catalog_id=ref_catalog,reference_revision_id=ref_revision,
        product_code=v_product_code,model_id=v_model,solver_policy=v_solver,
        transport_wing_rule=v_wing_rule,arbitrage_policy=v_arbitrage_policy,
        strike_interpolation_policy=v_strike_interp,
        strike_extrapolation_policy=v_strike_extrap,
        time_interpolation_policy=v_time_interp
    WHERE(catalog_id,definition_id,version)=(catalog,def_id,new_version);
  END IF;
 END IF;
 v_outcome=jsonb_build_object('requestId',v_operation,'id',def_id,'version',new_version,'generation',new_generation,'state','draft');
 INSERT INTO market_data.vol_surface_definition_requests VALUES(catalog,actor,v_operation,'save',v_digest,def_id,new_version,new_generation,'draft',v_outcome);
 PERFORM security.vol_surface_definition_authority(catalog,'WriteMarketDefinitions',true);
 IF clock_timestamp()>=deadline THEN RAISE EXCEPTION 'vol_surface_definition_denied' USING ERRCODE='42501'; END IF;
 RETURN v_outcome;
EXCEPTION WHEN invalid_text_representation OR numeric_value_out_of_range THEN
 RAISE EXCEPTION 'vol_surface_definition';
END$$;

-- 3. Surgically update the remaining 8 guarded readers/writers to echo strikeInterpolationPolicy,
--    strikeExtrapolationPolicy and timeInterpolationPolicy alongside arbitragePolicy.
DO $patch$
DECLARE
  spec record;
  body text;
  hits integer;
BEGIN
  FOR spec IN SELECT * FROM (VALUES
    (
      'read_vol_surface_definitions_otc',
      'security.read_vol_surface_definitions(uuid,uuid)'::regprocedure,
      $old$'model',v.model_id,'solverPolicy',v.solver_policy,'transportWingRule',v.transport_wing_rule,'arbitragePolicy',v.arbitrage_policy,$old$,
      $new$'model',v.model_id,'solverPolicy',v.solver_policy,'transportWingRule',v.transport_wing_rule,'arbitragePolicy',v.arbitrage_policy,'strikeInterpolationPolicy',v.strike_interpolation_policy,'strikeExtrapolationPolicy',v.strike_extrapolation_policy,'timeInterpolationPolicy',v.time_interpolation_policy,$new$,
      1
    ),
    (
      'vol_surface_binding_document_otc',
      'market_data.vol_surface_binding_document(market_data.vol_surface_bindings,timestamp with time zone)'::regprocedure,
      $old$'model',v.model_id,'solverPolicy',v.solver_policy,'transportWingRule',v.transport_wing_rule,'arbitragePolicy',v.arbitrage_policy)$old$,
      $new$'model',v.model_id,'solverPolicy',v.solver_policy,'transportWingRule',v.transport_wing_rule,'arbitragePolicy',v.arbitrage_policy,'strikeInterpolationPolicy',v.strike_interpolation_policy,'strikeExtrapolationPolicy',v.strike_extrapolation_policy,'timeInterpolationPolicy',v.time_interpolation_policy)$new$,
      1
    ),
    (
      'record_vol_surface_binding_otc',
      'security.record_vol_surface_binding(uuid,uuid,timestamp with time zone,jsonb)'::regprocedure,
      $old$def_doc=jsonb_build_object('id',v.definition_id,'version',v.version,'code',d.code,'name',v.name,'model',v.model_id,'solverPolicy',v.solver_policy,'transportWingRule',v.transport_wing_rule,'arbitragePolicy',v.arbitrage_policy);$old$,
      $new$def_doc=jsonb_build_object('id',v.definition_id,'version',v.version,'code',d.code,'name',v.name,'model',v.model_id,'solverPolicy',v.solver_policy,'transportWingRule',v.transport_wing_rule,'arbitragePolicy',v.arbitrage_policy,'strikeInterpolationPolicy',v.strike_interpolation_policy,'strikeExtrapolationPolicy',v.strike_extrapolation_policy,'timeInterpolationPolicy',v.time_interpolation_policy);$new$,
      1
    ),
    (
      'read_bound_vol_surface_otc',
      'security.read_bound_vol_surface(uuid,uuid,jsonb,date,uuid,timestamp with time zone,uuid[],uuid,integer)'::regprocedure,
      $old$'transportWingRule',sdef.transport_wing_rule,'arbitragePolicy',sdef.arbitrage_policy,
   'surfaceDefinition',(SELECT jsonb_build_object('id',v.definition_id,'version',v.version,'code',d.code,'name',v.name,'transportWingRule',v.transport_wing_rule,'arbitragePolicy',v.arbitrage_policy)$old$,
      $new$'transportWingRule',sdef.transport_wing_rule,'arbitragePolicy',sdef.arbitrage_policy,'strikeInterpolationPolicy',sdef.strike_interpolation_policy,'strikeExtrapolationPolicy',sdef.strike_extrapolation_policy,'timeInterpolationPolicy',sdef.time_interpolation_policy,
   'surfaceDefinition',(SELECT jsonb_build_object('id',v.definition_id,'version',v.version,'code',d.code,'name',v.name,'transportWingRule',v.transport_wing_rule,'arbitragePolicy',v.arbitrage_policy,'strikeInterpolationPolicy',v.strike_interpolation_policy,'strikeExtrapolationPolicy',v.strike_extrapolation_policy,'timeInterpolationPolicy',v.time_interpolation_policy)$new$,
      1
    ),
    (
      'read_vol_surface_fit_definition_otc',
      'risk.read_vol_surface_fit_definition(uuid,uuid)'::regprocedure,
      $old$'model',v.model_id,'solverPolicy',v.solver_policy,'transportWingRule',v.transport_wing_rule,'arbitragePolicy',v.arbitrage_policy,$old$,
      $new$'model',v.model_id,'solverPolicy',v.solver_policy,'transportWingRule',v.transport_wing_rule,'arbitragePolicy',v.arbitrage_policy,'strikeInterpolationPolicy',v.strike_interpolation_policy,'strikeExtrapolationPolicy',v.strike_extrapolation_policy,'timeInterpolationPolicy',v.time_interpolation_policy,$new$,
      1
    ),
    (
      'read_vol_surface_otc',
      'security.read_vol_surface(uuid,uuid,jsonb,date,text,uuid,timestamp with time zone,uuid[],uuid,integer)'::regprocedure,
      $old$(SELECT jsonb_build_object('id',v.definition_id,'version',v.version,'code',d.code,'name',v.name,'transportWingRule',v.transport_wing_rule,'arbitragePolicy',v.arbitrage_policy)$old$,
      $new$(SELECT jsonb_build_object('id',v.definition_id,'version',v.version,'code',d.code,'name',v.name,'transportWingRule',v.transport_wing_rule,'arbitragePolicy',v.arbitrage_policy,'strikeInterpolationPolicy',v.strike_interpolation_policy,'strikeExtrapolationPolicy',v.strike_extrapolation_policy,'timeInterpolationPolicy',v.time_interpolation_policy)$new$,
      1
    ),
    (
      'vol_surface_library_otc',
      'security.vol_surface_library(uuid,uuid,uuid,uuid,text,text,uuid,timestamp with time zone,uuid[],integer,integer,uuid,integer)'::regprocedure,
      $old$(SELECT jsonb_build_object('id',v.definition_id,'version',v.version,'code',d.code,'name',v.name,'transportWingRule',v.transport_wing_rule,'arbitragePolicy',v.arbitrage_policy)$old$,
      $new$(SELECT jsonb_build_object('id',v.definition_id,'version',v.version,'code',d.code,'name',v.name,'transportWingRule',v.transport_wing_rule,'arbitragePolicy',v.arbitrage_policy,'strikeInterpolationPolicy',v.strike_interpolation_policy,'strikeExtrapolationPolicy',v.strike_extrapolation_policy,'timeInterpolationPolicy',v.time_interpolation_policy)$new$,
      1
    ),
    (
      'read_job_vol_surfaces_otc',
      'risk.read_job_vol_surfaces(uuid,uuid)'::regprocedure,
      $old$'model',v.model_id,'solverPolicy',r.solver_policy,'transportWingRule',v.transport_wing_rule,'arbitragePolicy',v.arbitrage_policy,$old$,
      $new$'model',v.model_id,'solverPolicy',r.solver_policy,'transportWingRule',v.transport_wing_rule,'arbitragePolicy',v.arbitrage_policy,'strikeInterpolationPolicy',v.strike_interpolation_policy,'strikeExtrapolationPolicy',v.strike_extrapolation_policy,'timeInterpolationPolicy',v.time_interpolation_policy,$new$,
      1
    )
  ) AS v(label, signature, old_text, new_text, expected_hits) LOOP
    body := pg_get_functiondef(spec.signature);
    hits := (length(body) - length(replace(body, spec.old_text, ''))) / length(spec.old_text);
    IF hits <> spec.expected_hits THEN
      RAISE EXCEPTION 'vol_surface_otc_coordinates_upgrade: patch % expected % hit(s) in %, found %',
        spec.label, spec.expected_hits, spec.signature, hits;
    END IF;
    EXECUTE replace(body, spec.old_text, spec.new_text);
  END LOOP;
END$patch$;

COMMIT;
