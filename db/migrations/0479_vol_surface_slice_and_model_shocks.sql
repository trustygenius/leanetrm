-- D512 Increment 5 (D528): per-slice volatility shocks (target.slice) and model-parameter
-- volatility bumps/stress layers (basis='model_parameter', model_parameter_volatility_symmetric_v1,
-- model_parameter_volatility_parent_additive_v1), with fitted-slice, model-parameter, and
-- model-aware collinearity enforcement at both submission and worker replay. Zero new tables or columns.
BEGIN;
SET LOCAL search_path=pg_catalog;
SET LOCAL lock_timeout='5s';
SELECT 1 FROM security.epoch WHERE id FOR UPDATE;
SELECT pg_advisory_xact_lock(730849102);

-- Guard every existing function replaced by this migration.
DO $guard$ DECLARE spec record; p pg_proc; BEGIN
 FOR spec IN SELECT * FROM (VALUES
  ('risk.axis_commands_pre_economic_lifecycle(jsonb)'::regprocedure,
   '39c7feb2fb28bf487659f25f2193b0cd8c26f21130ffc5f95088af7dc97e0e70',
   false, 'v', '{openetrm_security_owner=X/openetrm_security_owner}', ARRAY['search_path=pg_catalog']::text[]),
  ('risk.read_job_vol_surfaces(uuid,uuid)'::regprocedure,
   '7640d35cfeda588031dccb84303e0fd7f4f729a2efd1dde8a34a9b842e9c6b4e',
   true, 'v', '{openetrm_security_owner=X/openetrm_security_owner,openetrm_risk_worker=X/openetrm_security_owner}', ARRAY['search_path=pg_catalog','TimeZone=UTC']::text[]),
  ('risk.retain_vol_surfaces()'::regprocedure,
   '9d2489a7fb57b94caededac5ffeb32bae2ad64bf56bc7b5e0f4948505de5565a',
   true, 'v', '{openetrm_security_owner=X/openetrm_security_owner}', ARRAY['search_path=pg_catalog','TimeZone=UTC']::text[])
 ) v(signature, expected_sha, expected_secdef, expected_volatile, expected_acl, expected_config) LOOP
  SELECT * INTO STRICT p FROM pg_proc WHERE oid=spec.signature;
  IF encode(sha256(convert_to(pg_get_functiondef(p.oid),'UTF8')),'hex')<>spec.expected_sha
   OR p.proowner<>'openetrm_security_owner'::regrole
   OR p.prosecdef IS DISTINCT FROM spec.expected_secdef
   OR p.provolatile::text IS DISTINCT FROM spec.expected_volatile
   OR p.proacl::text IS DISTINCT FROM spec.expected_acl
   OR p.proconfig IS DISTINCT FROM spec.expected_config
   OR p.proisstrict OR p.proleakproof OR p.proparallel<>'u'
  THEN RAISE EXCEPTION 'vol_surface_model_slice_upgrade: unexpected helper %', p.oid::regprocedure; END IF;
 END LOOP;
END$guard$;

-- 1. Admit optional target.slice and model_parameter bumps/stress layers in risk.axis_commands_pre_economic_lifecycle.
CREATE OR REPLACE FUNCTION risk.axis_commands_pre_economic_lifecycle(request jsonb)
RETURNS jsonb LANGUAGE plpgsql SET search_path=pg_catalog AS $function$
DECLARE joint jsonb=NULLIF(request->'joint','null'::jsonb);named jsonb;derivatives jsonb;sample jsonb;axis jsonb;pair jsonb;tolerance jsonb;field text;amount numeric;bumps jsonb;shifts jsonb;
 vol_bumps jsonb=coalesce(NULLIF(request->'volatilityBumps','null'::jsonb),'[]'::jsonb);
 vol_stress jsonb=coalesce(NULLIF(request->'volatilityStress','null'::jsonb),'[]'::jsonb);
 vol_dynamics jsonb=NULLIF(request->'volatilityDynamics','null'::jsonb);
 vitem jsonb;vtarget jsonb;vprod jsonb;vslice jsonb;vparam jsonb;vslice_ts timestamptz;
BEGIN
 IF jsonb_typeof(vol_bumps) IS DISTINCT FROM 'array' OR jsonb_typeof(vol_stress) IS DISTINCT FROM 'array' THEN
  RAISE EXCEPTION 'risk_axis_input';
 END IF;
 IF vol_dynamics IS NOT NULL THEN
  IF jsonb_typeof(vol_dynamics) IS DISTINCT FROM 'string'
   OR request->>'volatilityDynamics' NOT IN('sticky_strike_v1','sticky_moneyness_model_v1')
  THEN RAISE EXCEPTION 'vol_dynamics'; END IF;
  IF NULLIF(request->'monteCarlo','null'::jsonb) IS NOT NULL
   OR NULLIF(request->'historical','null'::jsonb) IS NOT NULL
   OR NULLIF(request->'parametric','null'::jsonb) IS NOT NULL
  THEN RAISE EXCEPTION 'vol_dynamics_policy'; END IF;
 END IF;
 IF NULLIF(request->'monteCarlo','null'::jsonb) IS NOT NULL THEN
  IF jsonb_typeof(request->'monteCarlo') IS DISTINCT FROM 'object' OR NULLIF(request->'historical','null'::jsonb) IS NOT NULL
   OR NULLIF(request->'parametric','null'::jsonb) IS NOT NULL OR joint IS NOT NULL
   OR request->'bumps' IS DISTINCT FROM '[]'::jsonb OR request->'stress' IS DISTINCT FROM '[]'::jsonb
   OR vol_bumps<>'[]'::jsonb OR vol_stress<>'[]'::jsonb
   OR jsonb_typeof(request#>'{monteCarlo,factors}') IS DISTINCT FROM 'array'
   OR jsonb_array_length(request#>'{monteCarlo,factors}') NOT BETWEEN 1 AND 128
   OR EXISTS(SELECT 1 FROM jsonb_array_elements(request#>'{monteCarlo,factors}')f WHERE jsonb_typeof(f) IS DISTINCT FROM 'object'
    OR f->>'coordinate' IS DISTINCT FROM 'market_quote' OR f#>>'{target,kind}' IS NULL OR f#>>'{target,kind}' NOT IN('contract','points'))
   OR(SELECT count(*)<>count(DISTINCT jsonb_strip_nulls(f)) FROM jsonb_array_elements(request#>'{monteCarlo,factors}')f)
  THEN RAISE EXCEPTION 'risk_monte_carlo_input';END IF;
  SELECT jsonb_agg(jsonb_build_object('factor',f)) INTO shifts FROM jsonb_array_elements(request#>'{monteCarlo,factors}')f;
  RETURN jsonb_build_object('bumps','[]'::jsonb,'stress','[]'::jsonb,'factors',shifts,'volatilityBumps','[]'::jsonb,'volatilityStress','[]'::jsonb);
 END IF;
 IF NULLIF(request->'historical','null'::jsonb) IS NOT NULL THEN
  IF jsonb_typeof(request->'historical') IS DISTINCT FROM 'object' OR NULLIF(request->'parametric','null'::jsonb) IS NOT NULL OR joint IS NOT NULL
   OR request->'bumps' IS DISTINCT FROM '[]'::jsonb OR request->'stress' IS DISTINCT FROM '[]'::jsonb
   OR vol_bumps<>'[]'::jsonb OR vol_stress<>'[]'::jsonb
   OR jsonb_typeof(request#>'{historical,factors}') IS DISTINCT FROM 'array'
   OR jsonb_array_length(request#>'{historical,factors}') NOT BETWEEN 1 AND 128
   OR EXISTS(SELECT 1 FROM jsonb_array_elements(request#>'{historical,factors}')f WHERE jsonb_typeof(f) IS DISTINCT FROM 'object'
    OR f->>'coordinate' IS DISTINCT FROM 'market_quote' OR f#>>'{target,kind}' IS NULL OR f#>>'{target,kind}' NOT IN('contract','points'))
   OR(SELECT count(*)<>count(DISTINCT jsonb_strip_nulls(f)) FROM jsonb_array_elements(request#>'{historical,factors}')f)
  THEN RAISE EXCEPTION 'risk_historical_input';END IF;
  SELECT jsonb_agg(jsonb_build_object('factor',f)) INTO shifts FROM jsonb_array_elements(request#>'{historical,factors}')f;
  RETURN jsonb_build_object('bumps','[]'::jsonb,'stress','[]'::jsonb,'factors',shifts,'volatilityBumps','[]'::jsonb,'volatilityStress','[]'::jsonb);
 END IF;
 IF NULLIF(request->'parametric','null'::jsonb) IS NOT NULL AND(vol_bumps<>'[]'::jsonb OR vol_stress<>'[]'::jsonb) THEN
  RAISE EXCEPTION 'risk_axis_input';
 END IF;
 -- Validate volatilityStress entries (allowed on sensitivity and joint runs, combined stress layers <= 16).
 IF vol_stress<>'[]'::jsonb THEN
  IF jsonb_typeof(request->'stress') IS DISTINCT FROM 'array' OR jsonb_array_length(request->'stress')+jsonb_array_length(vol_stress)>16 THEN
   RAISE EXCEPTION 'risk_axis_input';
  END IF;
  FOR vitem IN SELECT value FROM jsonb_array_elements(vol_stress) LOOP
   IF jsonb_typeof(vitem) IS DISTINCT FROM 'object' OR vitem-ARRAY['target','size','convention','parameter']<>'{}'::jsonb
    OR jsonb_typeof(vitem->'target') IS DISTINCT FROM 'object' OR jsonb_typeof(vitem->'size') IS DISTINCT FROM 'string'
    OR jsonb_typeof(vitem->'convention') IS DISTINCT FROM 'string'
    OR vitem->>'convention' NOT IN(
     'absolute_annualized_volatility_parent_additive_v1',
     'relative_annualized_volatility_parent_multiplicative_v1',
     'model_parameter_volatility_parent_additive_v1')
    OR vitem->>'size' !~ '^-?(0|[1-9][0-9]{0,23})(\.[0-9]{1,18})?$'
   THEN RAISE EXCEPTION 'risk_axis_input'; END IF;
   vparam=NULLIF(vitem->'parameter','null'::jsonb);
   IF vitem->>'convention'='model_parameter_volatility_parent_additive_v1' THEN
    IF vparam IS NULL OR jsonb_typeof(vparam) IS DISTINCT FROM 'string'
     OR vitem->>'parameter' !~ '^[a-z][a-z0-9_]{0,31}$'
    THEN RAISE EXCEPTION 'risk_axis_input'; END IF;
   ELSIF vparam IS NOT NULL THEN
    RAISE EXCEPTION 'risk_axis_input';
   END IF;
   amount=(vitem->>'size')::numeric;
   IF amount=0 OR abs(amount)>=1e24 OR(vitem->>'convention'='relative_annualized_volatility_parent_multiplicative_v1' AND amount<=-1)
   THEN RAISE EXCEPTION 'risk_axis_input'; END IF;
   vtarget=vitem->'target';vprod=vtarget->'product';vslice=NULLIF(vtarget->'slice','null'::jsonb);
   IF vtarget-ARRAY['definitionRevisionId','product','slice']<>'{}'::jsonb
    OR jsonb_typeof(vtarget->'definitionRevisionId') IS DISTINCT FROM 'string'
    OR vtarget->>'definitionRevisionId' !~* '^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$'
    OR (vtarget->>'definitionRevisionId')::uuid='00000000-0000-0000-0000-000000000000'::uuid
    OR jsonb_typeof(vprod) IS DISTINCT FROM 'object' OR vprod-ARRAY['referenceCatalogId','referenceRevisionId','code']<>'{}'::jsonb
    OR jsonb_typeof(vprod->'referenceCatalogId') IS DISTINCT FROM 'string' OR vprod->>'referenceCatalogId' !~* '^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$'
    OR (vprod->>'referenceCatalogId')::uuid='00000000-0000-0000-0000-000000000000'::uuid
    OR jsonb_typeof(vprod->'referenceRevisionId') IS DISTINCT FROM 'string' OR vprod->>'referenceRevisionId' !~* '^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$'
    OR (vprod->>'referenceRevisionId')::uuid='00000000-0000-0000-0000-000000000000'::uuid
    OR jsonb_typeof(vprod->'code') IS DISTINCT FROM 'string' OR length(btrim(vprod->>'code')) NOT BETWEEN 1 AND 64 OR vprod->>'code'<>btrim(vprod->>'code')
   THEN RAISE EXCEPTION 'risk_axis_input'; END IF;
   IF vslice IS NOT NULL THEN
    IF jsonb_typeof(vslice) IS DISTINCT FROM 'object' OR vslice-ARRAY['expiryAt','underlyingCode']<>'{}'::jsonb
     OR jsonb_typeof(vslice->'expiryAt') IS DISTINCT FROM 'string'
     OR vslice->>'expiryAt' !~ '^[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}(\.[0-9]{1,6})?(Z|[+-](0[0-9]|1[0-4]):[0-5][0-9])$'
     OR jsonb_typeof(vslice->'underlyingCode') IS DISTINCT FROM 'string'
     OR length(btrim(vslice->>'underlyingCode')) NOT BETWEEN 1 AND 64
     OR vslice->>'underlyingCode'<>btrim(vslice->>'underlyingCode')
    THEN RAISE EXCEPTION 'risk_axis_input'; END IF;
    vslice_ts=(vslice->>'expiryAt')::timestamptz;
   END IF;
  END LOOP;
 END IF;
 IF joint IS NULL THEN
  -- Validate volatilityBumps on sensitivity runs.
  IF vol_bumps<>'[]'::jsonb THEN
   IF jsonb_array_length(vol_bumps)>4096 THEN RAISE EXCEPTION 'risk_axis_input'; END IF;
   FOR vitem IN SELECT value FROM jsonb_array_elements(vol_bumps) LOOP
    IF jsonb_typeof(vitem) IS DISTINCT FROM 'object' OR vitem-ARRAY['target','basis','size','convention','parameter']<>'{}'::jsonb
     OR jsonb_typeof(vitem->'target') IS DISTINCT FROM 'object' OR jsonb_typeof(vitem->'basis') IS DISTINCT FROM 'string'
     OR jsonb_typeof(vitem->'size') IS DISTINCT FROM 'string' OR jsonb_typeof(vitem->'convention') IS DISTINCT FROM 'string'
     OR NOT(vitem->>'basis'='absolute' AND vitem->>'convention'='absolute_annualized_volatility_symmetric_v1'
         OR vitem->>'basis'='relative' AND vitem->>'convention'='relative_annualized_volatility_symmetric_v1'
         OR vitem->>'basis'='model_parameter' AND vitem->>'convention'='model_parameter_volatility_symmetric_v1')
     OR vitem->>'size' !~ '^(0|[1-9][0-9]{0,23})(\.[0-9]{1,18})?$'
    THEN RAISE EXCEPTION 'risk_axis_input'; END IF;
    vparam=NULLIF(vitem->'parameter','null'::jsonb);
    amount=(vitem->>'size')::numeric;
    IF vitem->>'basis'='model_parameter' THEN
     IF vparam IS NULL OR jsonb_typeof(vparam) IS DISTINCT FROM 'string'
      OR vitem->>'parameter' !~ '^[a-z][a-z0-9_]{0,31}$'
      OR amount<=0 OR amount>=10
     THEN RAISE EXCEPTION 'risk_axis_input'; END IF;
    ELSE
     IF vparam IS NOT NULL OR amount<=0 OR amount>=1 THEN RAISE EXCEPTION 'risk_axis_input'; END IF;
    END IF;
    vtarget=vitem->'target';vprod=vtarget->'product';vslice=NULLIF(vtarget->'slice','null'::jsonb);
    IF vtarget-ARRAY['definitionRevisionId','product','slice']<>'{}'::jsonb
     OR jsonb_typeof(vtarget->'definitionRevisionId') IS DISTINCT FROM 'string'
     OR vtarget->>'definitionRevisionId' !~* '^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$'
     OR (vtarget->>'definitionRevisionId')::uuid='00000000-0000-0000-0000-000000000000'::uuid
     OR jsonb_typeof(vprod) IS DISTINCT FROM 'object' OR vprod-ARRAY['referenceCatalogId','referenceRevisionId','code']<>'{}'::jsonb
     OR jsonb_typeof(vprod->'referenceCatalogId') IS DISTINCT FROM 'string' OR vprod->>'referenceCatalogId' !~* '^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$'
     OR (vprod->>'referenceCatalogId')::uuid='00000000-0000-0000-0000-000000000000'::uuid
     OR jsonb_typeof(vprod->'referenceRevisionId') IS DISTINCT FROM 'string' OR vprod->>'referenceRevisionId' !~* '^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$'
     OR (vprod->>'referenceRevisionId')::uuid='00000000-0000-0000-0000-000000000000'::uuid
     OR jsonb_typeof(vprod->'code') IS DISTINCT FROM 'string' OR length(btrim(vprod->>'code')) NOT BETWEEN 1 AND 64 OR vprod->>'code'<>btrim(vprod->>'code')
    THEN RAISE EXCEPTION 'risk_axis_input'; END IF;
    IF vslice IS NOT NULL THEN
     IF jsonb_typeof(vslice) IS DISTINCT FROM 'object' OR vslice-ARRAY['expiryAt','underlyingCode']<>'{}'::jsonb
      OR jsonb_typeof(vslice->'expiryAt') IS DISTINCT FROM 'string'
      OR vslice->>'expiryAt' !~ '^[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}(\.[0-9]{1,6})?(Z|[+-](0[0-9]|1[0-4]):[0-5][0-9])$'
      OR jsonb_typeof(vslice->'underlyingCode') IS DISTINCT FROM 'string'
      OR length(btrim(vslice->>'underlyingCode')) NOT BETWEEN 1 AND 64
      OR vslice->>'underlyingCode'<>btrim(vslice->>'underlyingCode')
     THEN RAISE EXCEPTION 'risk_axis_input'; END IF;
     vslice_ts=(vslice->>'expiryAt')::timestamptz;
    END IF;
   END LOOP;
   IF (SELECT count(*)<>count(DISTINCT (
       (v#>>'{target,definitionRevisionId}')::uuid,
       (v#>>'{target,product,referenceCatalogId}')::uuid,
       (v#>>'{target,product,referenceRevisionId}')::uuid,
       v#>>'{target,product,code}',
       coalesce((NULLIF(v#>'{target,slice}','null'::jsonb)->>'expiryAt')::timestamptz,'-infinity'::timestamptz),
       coalesce(NULLIF(v#>'{target,slice}','null'::jsonb)->>'underlyingCode',''),
       v->>'basis',
       coalesce(NULLIF(v->>'parameter',''),'')))
      FROM jsonb_array_elements(vol_bumps) v)
   THEN RAISE EXCEPTION 'risk_axis_input'; END IF;
  END IF;
  RETURN jsonb_build_object('bumps',request->'bumps','stress',request->'stress','volatilityBumps',vol_bumps,'volatilityStress',vol_stress);
 END IF;
 IF vol_bumps<>'[]'::jsonb THEN RAISE EXCEPTION 'risk_joint_input'; END IF;
 IF jsonb_typeof(joint) IS DISTINCT FROM 'object' OR joint-ARRAY['convention','scenarios','derivatives']<>'{}'::jsonb
  OR joint->>'convention' IS DISTINCT FROM 'portfolio_joint_risk_v1' OR request->'bumps' IS DISTINCT FROM '[]'::jsonb
  OR jsonb_typeof(request->'stress') IS DISTINCT FROM 'array' OR jsonb_array_length(request->'stress')>16
 THEN RAISE EXCEPTION 'risk_joint_input';END IF;
 named=NULLIF(joint->'scenarios','null'::jsonb);derivatives=NULLIF(joint->'derivatives','null'::jsonb);
 IF(named IS NULL)=(derivatives IS NULL) THEN RAISE EXCEPTION 'risk_joint_input';END IF;
 IF named IS NOT NULL THEN
  IF jsonb_typeof(named) IS DISTINCT FROM 'object' OR named-ARRAY['id','version','convention','scenarios']<>'{}'::jsonb
   OR jsonb_typeof(named->'id') IS DISTINCT FROM 'string' OR length(btrim(named->>'id')) NOT BETWEEN 1 AND 128
   OR jsonb_typeof(named->'version') IS DISTINCT FROM 'string' OR length(btrim(named->>'version')) NOT BETWEEN 1 AND 128
   OR named->>'convention' IS DISTINCT FROM 'independent_joint_absolute_curve_scenarios_v1'
   OR jsonb_typeof(named->'scenarios') IS DISTINCT FROM 'array' OR jsonb_array_length(named->'scenarios') NOT BETWEEN 1 AND 32
  THEN RAISE EXCEPTION 'risk_joint_input';END IF;
  FOR sample IN SELECT value FROM jsonb_array_elements(named->'scenarios') LOOP
   IF sample ? 'volatility' THEN
    IF jsonb_typeof(sample->'volatility') IS DISTINCT FROM 'array' THEN RAISE EXCEPTION 'risk_joint_input';END IF;
    IF jsonb_array_length(sample->'volatility')>16
     OR EXISTS(SELECT 1 FROM jsonb_array_elements(sample->'volatility') v WHERE jsonb_typeof(v)<>'object')
    THEN RAISE EXCEPTION 'risk_joint_input';END IF;
    IF EXISTS(SELECT 1 FROM jsonb_array_elements(sample->'volatility') v WHERE v-ARRAY['inputId','size','convention']<>'{}'::jsonb
      OR jsonb_typeof(v->'inputId') IS DISTINCT FROM 'string'
      OR v->>'inputId' !~* '^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$'
      OR (v->>'inputId')::uuid='00000000-0000-0000-0000-000000000000'::uuid
      OR jsonb_typeof(v->'convention') IS DISTINCT FROM 'string'
      OR v->>'convention' NOT IN('absolute_annualized_volatility_parent_additive_v1','relative_annualized_volatility_parent_multiplicative_v1')
      OR jsonb_typeof(v->'size') IS DISTINCT FROM 'string'
      OR v->>'size' !~ '^-?(0|[1-9][0-9]{0,23})(\.[0-9]{1,18})?$' OR (v->>'size')::numeric=0
      OR v->>'convention'='relative_annualized_volatility_parent_multiplicative_v1' AND (v->>'size')::numeric<=-1)
     OR (SELECT count(*)<>count(DISTINCT (v->>'inputId')::uuid) FROM jsonb_array_elements(sample->'volatility') v)
    THEN RAISE EXCEPTION 'risk_joint_input';END IF;
   END IF;
   IF jsonb_typeof(sample) IS DISTINCT FROM 'object' OR sample-ARRAY['id','label','shifts','volatility']<>'{}'::jsonb
    OR jsonb_typeof(sample->'id') IS DISTINCT FROM 'string' OR length(btrim(sample->>'id')) NOT BETWEEN 1 AND 128
    OR jsonb_typeof(sample->'label') IS DISTINCT FROM 'string' OR length(btrim(sample->>'label')) NOT BETWEEN 1 AND 160
    OR jsonb_typeof(sample->'shifts') IS DISTINCT FROM 'array' OR jsonb_array_length(sample->'shifts')+coalesce(jsonb_array_length(sample->'volatility'),0) NOT BETWEEN 1 AND 16
    OR(SELECT count(*)<>count(DISTINCT jsonb_strip_nulls(value->'factor')) FROM jsonb_array_elements(sample->'shifts'))
   THEN RAISE EXCEPTION 'risk_joint_input';END IF;
  END LOOP;
  IF(SELECT count(*)<>count(DISTINCT value->>'id') FROM jsonb_array_elements(named->'scenarios')) THEN RAISE EXCEPTION 'risk_joint_input';END IF;
  SELECT coalesce(jsonb_agg(shift),'[]'::jsonb) INTO shifts FROM jsonb_array_elements(named->'scenarios') s CROSS JOIN LATERAL jsonb_array_elements(s->'shifts') shift;
  RETURN jsonb_build_object('bumps','[]'::jsonb,'stress',shifts||(request->'stress'),'volatilityBumps','[]'::jsonb,'volatilityStress',vol_stress);
 END IF;
 IF jsonb_typeof(derivatives) IS DISTINCT FROM 'object' OR derivatives-ARRAY['convention','axes','mixed']<>'{}'::jsonb
  OR derivatives->>'convention' IS DISTINCT FROM 'exact_central_half_nominal_double_v1'
  OR jsonb_typeof(derivatives->'axes') IS DISTINCT FROM 'array' OR jsonb_array_length(derivatives->'axes') NOT BETWEEN 1 AND 16
  OR jsonb_typeof(derivatives->'mixed') IS DISTINCT FROM 'array' OR jsonb_array_length(derivatives->'mixed')>16
 THEN RAISE EXCEPTION 'risk_joint_input';END IF;
 FOR axis IN SELECT value FROM jsonb_array_elements(derivatives->'axes') LOOP
  IF jsonb_typeof(axis) IS DISTINCT FROM 'object' OR axis-ARRAY['id','bump','deltaTolerance','gammaTolerance']<>'{}'::jsonb
   OR jsonb_typeof(axis->'id') IS DISTINCT FROM 'string' OR length(btrim(axis->>'id')) NOT BETWEEN 1 AND 128
   OR jsonb_typeof(axis->'bump') IS DISTINCT FROM 'object'
  THEN RAISE EXCEPTION 'risk_joint_input';END IF;
  IF jsonb_typeof(axis#>'{bump,size}') IS DISTINCT FROM 'string' THEN RAISE EXCEPTION 'risk_joint_input';END IF;
  amount=(axis#>>'{bump,size}')::numeric;
  IF amount IN('NaN'::numeric,'Infinity'::numeric,'-Infinity'::numeric) OR amount<=0 OR amount*2>=1e24
   OR amount*1e18<>trunc(amount*1e18) OR mod(amount*1e18,2)<>0 THEN RAISE EXCEPTION 'risk_joint_input';END IF;
 END LOOP;
 IF(SELECT count(*)<>count(DISTINCT value->>'id') FROM jsonb_array_elements(derivatives->'axes')) THEN RAISE EXCEPTION 'risk_joint_input';END IF;
 FOR pair IN SELECT value FROM jsonb_array_elements(derivatives->'mixed') LOOP
  IF jsonb_typeof(pair) IS DISTINCT FROM 'object' OR pair-ARRAY['id','firstAxis','secondAxis','tolerance']<>'{}'::jsonb
   OR jsonb_typeof(pair->'id') IS DISTINCT FROM 'string' OR length(btrim(pair->>'id')) NOT BETWEEN 1 AND 128
   OR pair->>'firstAxis' IS NOT DISTINCT FROM pair->>'secondAxis'
   OR(SELECT count(*) FROM jsonb_array_elements(derivatives->'axes') a WHERE a->>'id'=pair->>'firstAxis')<>1
   OR(SELECT count(*) FROM jsonb_array_elements(derivatives->'axes') a WHERE a->>'id'=pair->>'secondAxis')<>1
  THEN RAISE EXCEPTION 'risk_joint_input';END IF;
 END LOOP;
 IF(SELECT count(*)<>count(DISTINCT value->>'id') FROM jsonb_array_elements(derivatives->'mixed')) OR EXISTS(
  SELECT 1 FROM jsonb_array_elements(derivatives->'mixed') p GROUP BY least(p->>'firstAxis',p->>'secondAxis'),greatest(p->>'firstAxis',p->>'secondAxis') HAVING count(*)>1)
 THEN RAISE EXCEPTION 'risk_joint_input';END IF;
 FOR tolerance IN
  SELECT a->'deltaTolerance' FROM jsonb_array_elements(derivatives->'axes') a
  UNION ALL SELECT a->'gammaTolerance' FROM jsonb_array_elements(derivatives->'axes') a
  UNION ALL SELECT p->'tolerance' FROM jsonb_array_elements(derivatives->'mixed') p
 LOOP
  IF jsonb_typeof(tolerance) IS DISTINCT FROM 'object' OR tolerance-ARRAY['absolute','relative']<>'{}'::jsonb THEN RAISE EXCEPTION 'risk_joint_input';END IF;
  FOREACH field IN ARRAY ARRAY['absolute','relative'] LOOP
   IF jsonb_typeof(tolerance->field) IS DISTINCT FROM 'string' THEN RAISE EXCEPTION 'risk_joint_input';END IF;
   amount=(tolerance->>field)::numeric;
   IF amount IN('NaN'::numeric,'Infinity'::numeric,'-Infinity'::numeric) OR amount<0 OR amount>=1e24 OR scale(amount)>18 THEN RAISE EXCEPTION 'risk_joint_input';END IF;
  END LOOP;
 END LOOP;
 SELECT jsonb_agg(a->'bump') INTO bumps FROM jsonb_array_elements(derivatives->'axes') a;
 RETURN jsonb_build_object('bumps',bumps,'stress',request->'stress','volatilityBumps','[]'::jsonb,'volatilityStress',vol_stress);
EXCEPTION WHEN invalid_text_representation OR numeric_value_out_of_range OR datetime_field_overflow OR invalid_datetime_format OR invalid_time_zone_displacement_value THEN
 RAISE EXCEPTION 'risk_axis_input';
END$function$;

-- 2. Enforce pinned slice existence/active holding, model-parameter validity/bounds/fittedness,
--    and model-aware collinearity at job submission in risk.retain_vol_surfaces().
CREATE OR REPLACE FUNCTION risk.retain_vol_surfaces() RETURNS trigger
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog SET TimeZone='UTC' AS $$
DECLARE policy text;entries jsonb;entry jsonb;ordinal integer;req_solver text;
 def_rev uuid;p ref_data.futures_option_products;bind_id uuid;bind_rev integer;def_id uuid;def_ver integer;surf_id uuid;
 active_bind market_data.vol_surface_bindings;sdef market_data.vol_surface_definition_versions;surf trading.vol_surface_revisions;
 source_frame jsonb;cut security.operation_read_coordinates;
 vol_bumps jsonb;vol_stress jsonb;has_vol_shocks boolean;shock_item jsonb;is_bump boolean;
 vol_dynamics_raw jsonb;vol_dynamics text;
 pin_jvs risk.job_vol_surfaces;pin_surf trading.vol_surface_revisions;pin_def market_data.vol_surface_definition_versions;
 vslice jsonb;slice_expiry timestamptz;slice_underlying text;slice_status text;
 vparam_raw jsonb;vparam text;is_model_param boolean;vamount numeric;
BEGIN
 IF NEW.request->>'convention' IS DISTINCT FROM 'portfolio_instrument_repricing_v1' THEN RETURN NEW; END IF;
 vol_bumps=NULLIF(NEW.request->'volatilityBumps','null'::jsonb);
 vol_stress=NULLIF(NEW.request->'volatilityStress','null'::jsonb);
 vol_dynamics_raw=NULLIF(NEW.request->'volatilityDynamics','null'::jsonb);
 IF vol_bumps IS NOT NULL AND jsonb_typeof(vol_bumps) IS DISTINCT FROM 'array'
  OR vol_stress IS NOT NULL AND jsonb_typeof(vol_stress) IS DISTINCT FROM 'array'
 THEN RAISE EXCEPTION 'risk_axis_input'; END IF;
 IF vol_dynamics_raw IS NOT NULL THEN
  IF jsonb_typeof(vol_dynamics_raw) IS DISTINCT FROM 'string'
   OR NEW.request->>'volatilityDynamics' NOT IN('sticky_strike_v1','sticky_moneyness_model_v1')
  THEN RAISE EXCEPTION 'vol_dynamics'; END IF;
  vol_dynamics=NEW.request->>'volatilityDynamics';
 END IF;
 has_vol_shocks=coalesce(jsonb_array_length(vol_bumps),0)>0 OR coalesce(jsonb_array_length(vol_stress),0)>0;
 policy=NEW.request#>>'{pricingPolicy,futuresOptions,scenarioPolicy}';
 IF policy IS DISTINCT FROM 'vol_surface_bound_v1' THEN
  IF vol_dynamics IS NOT NULL THEN RAISE EXCEPTION 'vol_dynamics_policy'; END IF;
  IF has_vol_shocks THEN RAISE EXCEPTION 'vol_surface_shock_policy'; END IF;
  IF NEW.frame ? 'volSurfaceBindings' AND NEW.frame->'volSurfaceBindings'<>'null'::jsonb
  THEN RAISE EXCEPTION 'risk_job_input'; END IF;
  RETURN NEW;
 END IF;
 IF vol_dynamics IS NOT NULL AND(
   NULLIF(NEW.request->'economic','null'::jsonb) IS NOT NULL
   OR NULLIF(NEW.request->'parametric','null'::jsonb) IS NOT NULL
   OR NULLIF(NEW.request->'historical','null'::jsonb) IS NOT NULL
   OR NULLIF(NEW.request->'monteCarlo','null'::jsonb) IS NOT NULL)
 THEN RAISE EXCEPTION 'vol_dynamics_policy'; END IF;
 IF NULLIF(NEW.request->'economic','null'::jsonb) IS NOT NULL
  OR NULLIF(NEW.request#>'{pricingPolicy,futuresOptions,physical}','null'::jsonb) IS NOT NULL
  OR NULLIF(NEW.request#>'{pricingPolicy,futuresOptions,cashFunding}','null'::jsonb) IS NOT NULL
 THEN RAISE EXCEPTION 'option_policy'; END IF;
 entries=NEW.frame->'volSurfaceBindings';
 IF jsonb_typeof(entries) IS DISTINCT FROM 'array' OR jsonb_array_length(entries)>4096
  OR jsonb_typeof(NEW.frame->'optionCalibrations')='array' AND jsonb_array_length(NEW.frame->'optionCalibrations')>0 AND jsonb_array_length(entries)=0
 THEN RAISE EXCEPTION 'risk_job_input'; END IF;
 IF jsonb_array_length(entries)=0 THEN
  IF has_vol_shocks THEN RAISE EXCEPTION 'risk_job_input'; END IF;
  RETURN NEW;
 END IF;
 SELECT * INTO STRICT cut FROM security.operation_read_inputs i WHERE(i.catalog_id,i.id)=(NEW.catalog_id,NEW.context_id);
 FOR entry,ordinal IN SELECT value,position::integer FROM jsonb_array_elements(entries) WITH ORDINALITY e(value,position) LOOP
  IF trading.rec_keys(entry,ARRAY['definitionRevisionId','product','bindingId','bindingRevision','definitionId','definitionVersion','surfaceRevisionId','model','solverPolicy']) IS NOT TRUE
   OR jsonb_typeof(entry->'definitionRevisionId') IS DISTINCT FROM 'string'
   OR jsonb_typeof(entry->'bindingId') IS DISTINCT FROM 'string'
   OR jsonb_typeof(entry->'bindingRevision') IS DISTINCT FROM 'number'
   OR jsonb_typeof(entry->'definitionId') IS DISTINCT FROM 'string'
   OR jsonb_typeof(entry->'definitionVersion') IS DISTINCT FROM 'number'
   OR jsonb_typeof(entry->'surfaceRevisionId') IS DISTINCT FROM 'string'
   OR jsonb_typeof(entry->'model') IS DISTINCT FROM 'string'
   OR jsonb_typeof(entry->'solverPolicy') IS DISTINCT FROM 'string'
  THEN RAISE EXCEPTION 'risk_job_input'; END IF;
  def_rev=(entry->>'definitionRevisionId')::uuid;
  bind_id=(entry->>'bindingId')::uuid;
  bind_rev=(entry->>'bindingRevision')::integer;
  def_id=(entry->>'definitionId')::uuid;
  def_ver=(entry->>'definitionVersion')::integer;
  surf_id=(entry->>'surfaceRevisionId')::uuid;
  p=market_data.vol_surface_binding_product(NEW.catalog_id,entry->'product');
  source_frame=CASE WHEN def_rev=NEW.revision_id THEN NEW.frame ELSE NEW.frame->'supplementalMarkets'->def_rev::text END;
  IF source_frame IS NULL THEN RAISE EXCEPTION 'risk_job_input'; END IF;
  SELECT (k.b).* INTO active_bind FROM market_data.known_vol_surface_bindings(NEW.catalog_id,NEW.context_id,p) k
   WHERE (k.b).effective_at IS NULL OR (k.b).effective_at<=NEW.valuation_at
   ORDER BY (k.b).revision DESC LIMIT 1;
  IF active_bind.id IS NULL THEN RAISE EXCEPTION 'vol_surface_binding_missing'; END IF;
  IF active_bind.id IS DISTINCT FROM bind_id OR active_bind.revision IS DISTINCT FROM bind_rev
   OR active_bind.definition_id IS DISTINCT FROM def_id OR active_bind.definition_version IS DISTINCT FROM def_ver
  THEN RAISE EXCEPTION 'vol_surface_binding_stale'; END IF;
  SELECT * INTO sdef FROM market_data.vol_surface_definition_versions v
   WHERE(v.catalog_id,v.definition_id,v.version)=(NEW.catalog_id,def_id,def_ver) AND v.state='published';
  IF NOT FOUND OR(sdef.reference_catalog_id,sdef.reference_revision_id,sdef.product_code) IS DISTINCT FROM(p.catalog_id,p.revision_id,p.code)
   OR sdef.model_id IS DISTINCT FROM(entry->>'model') OR sdef.solver_policy IS DISTINCT FROM(entry->>'solverPolicy')
   OR security.vol_surface_definition_visible(NEW.catalog_id,def_id,def_ver) IS NOT TRUE
   OR NOT EXISTS(SELECT 1 FROM trading.knowledge_receipts kv WHERE(kv.catalog_id,kv.publication_order)=(NEW.catalog_id,sdef.publication_order)
     AND sdef.publication_order<=cut.trading_prefix AND kv.known_from<=cut.known_at)
  THEN RAISE EXCEPTION 'vol_surface_definition_source' USING ERRCODE='42501'; END IF;
  req_solver=CASE WHEN p.exercise_style='european' THEN NEW.request#>>'{pricingPolicy,futuresOptions,european,numericalPolicy}'
   ELSE NEW.request#>>'{pricingPolicy,futuresOptions,numericalPolicy}' END;
  IF req_solver IS DISTINCT FROM sdef.solver_policy THEN RAISE EXCEPTION 'vol_surface_solver_policy'; END IF;
  IF vol_dynamics='sticky_moneyness_model_v1' AND sdef.transport_wing_rule IS NULL THEN
   RAISE EXCEPTION 'vol_dynamics_wing_rule_missing';
  END IF;
  SELECT * INTO surf FROM trading.vol_surface_revisions r
   WHERE(r.catalog_id,r.id)=(NEW.catalog_id,surf_id)
    AND(r.definition_revision_id,r.reference_catalog_id,r.reference_revision_id,r.product_code,r.effective_on,r.model_id,r.solver_policy,r.valuation_at)
     =(def_rev,p.catalog_id,p.revision_id,p.code,cut.effective_on,sdef.model_id,sdef.solver_policy,NEW.valuation_at)
    AND r.close_id IS NOT DISTINCT FROM (source_frame->>'originCloseId')::uuid
    AND(r.surface_definition_id,r.surface_definition_version)=(def_id,def_ver)
    AND security.trading_visible(r.catalog_id,r.publication_order,r.effective_on::timestamp AT TIME ZONE 'UTC');
  IF NOT FOUND THEN RAISE EXCEPTION 'vol_surface_missing'; END IF;
  IF vol_dynamics='sticky_moneyness_model_v1' THEN
   IF jsonb_typeof(NEW.frame->'optionCalibrations') IS DISTINCT FROM 'array' THEN RAISE EXCEPTION 'risk_job_input'; END IF;
   IF EXISTS(
     SELECT 1 FROM jsonb_array_elements(NEW.frame->'optionCalibrations') cal
     WHERE jsonb_typeof(cal)='object' AND cal->>'mode'='solved' AND (cal#>>'{surface,surfaceRevisionId}')::uuid=surf.id
      AND NOT EXISTS(
       SELECT 1 FROM jsonb_array_elements(surf.content->'series') ss
       JOIN jsonb_array_elements(surf.content->'expiries') se
        ON (se->>'expiryAt')::timestamptz=(ss#>>'{series,expiryAt}')::timestamptz
         AND se->>'underlyingCode'=ss#>>'{series,underlyingCode}'
       WHERE ss#>>'{series,code}'=cal#>>'{series,code}' AND ss#>>'{series,outcome}'='solved' AND se->>'status'='fitted'))
   THEN RAISE EXCEPTION 'vol_dynamics_unfitted'; END IF;
  END IF;
  IF EXISTS(SELECT 1 FROM trading.vol_surface_inputs i WHERE(i.catalog_id,i.revision_id)=(NEW.catalog_id,surf.id)
     AND NOT(source_frame->'observationIds' @> jsonb_build_array(i.observation_id::text)))
   OR EXISTS(
     WITH pinned AS MATERIALIZED (
      SELECT obs_p.catalog_id,obs_p.id,obs_p.definition_revision_id,obs_p.series_id,obs_p.source_code,obs_p.source_event_id,obs_p.role,obs_p.observed_at,pe.event_order
      FROM trading.vol_surface_inputs i
      JOIN market_data.observations obs_p ON obs_p.catalog_id=i.catalog_id AND obs_p.id=i.observation_id
      JOIN market_data.knowledge_events pe ON pe.catalog_id=obs_p.catalog_id AND pe.observation_id=obs_p.id
      WHERE i.catalog_id=NEW.catalog_id AND i.revision_id=surf.id
     ), candidates AS MATERIALIZED (
      SELECT obs_o.catalog_id,obs_o.id,obs_o.definition_revision_id,pin.event_order AS pinned_order
      FROM pinned pin
      JOIN market_data.observations obs_o ON obs_o.catalog_id=pin.catalog_id
       AND obs_o.series_id=pin.series_id AND obs_o.role=pin.role AND obs_o.observed_at=pin.observed_at
       AND obs_o.definition_revision_id=pin.definition_revision_id
       AND obs_o.source_code=pin.source_code AND obs_o.source_event_id=pin.source_event_id AND obs_o.id<>pin.id
     )
     SELECT 1 FROM candidates cand
     JOIN market_data.knowledge_events oe ON oe.catalog_id=cand.catalog_id AND oe.observation_id=cand.id
     WHERE oe.event_order>cand.pinned_order
      AND security.market_fact_visible(cand.catalog_id,cand.definition_revision_id,cand.id))
  THEN RAISE EXCEPTION 'vol_surface_stale'; END IF;
  INSERT INTO risk.job_vol_surfaces VALUES(
   NEW.catalog_id,NEW.id,ordinal,def_rev,p.catalog_id,p.revision_id,p.code,bind_id,def_id,def_ver,surf_id);
 END LOOP;
 IF jsonb_typeof(NEW.frame->'optionCalibrations') IS DISTINCT FROM 'array'
  OR EXISTS(
   SELECT 1 FROM jsonb_array_elements(NEW.frame->'optionCalibrations') cal
   WHERE cal->>'mode'='solved'
    AND (jsonb_typeof(cal) IS DISTINCT FROM 'object'
     OR NULLIF(cal#>>'{surface,surfaceRevisionId}','') IS NULL
     OR NOT EXISTS(SELECT 1 FROM risk.job_vol_surfaces jvs
      WHERE(jvs.catalog_id,jvs.job_id,jvs.surface_revision_id)=(NEW.catalog_id,NEW.id,(cal#>>'{surface,surfaceRevisionId}')::uuid))))
 THEN RAISE EXCEPTION 'risk_job_input'; END IF;
 IF has_vol_shocks THEN
  FOR shock_item,is_bump IN
   SELECT value,true FROM jsonb_array_elements(coalesce(vol_bumps,'[]'::jsonb))
   UNION ALL
   SELECT value,false FROM jsonb_array_elements(coalesce(vol_stress,'[]'::jsonb))
  LOOP
   IF jsonb_typeof(shock_item) IS DISTINCT FROM 'object'
    OR jsonb_typeof(shock_item->'target') IS DISTINCT FROM 'object'
    OR jsonb_typeof(shock_item#>'{target,product}') IS DISTINCT FROM 'object'
   THEN RAISE EXCEPTION 'risk_job_input'; END IF;
   SELECT jvs.* INTO pin_jvs FROM risk.job_vol_surfaces jvs
    WHERE(jvs.catalog_id,jvs.job_id,jvs.definition_revision_id,jvs.reference_catalog_id,jvs.reference_revision_id,jvs.product_code)
     =(NEW.catalog_id,NEW.id,(shock_item#>>'{target,definitionRevisionId}')::uuid,
       (shock_item#>>'{target,product,referenceCatalogId}')::uuid,(shock_item#>>'{target,product,referenceRevisionId}')::uuid,
       shock_item#>>'{target,product,code}');
   IF NOT FOUND THEN RAISE EXCEPTION 'risk_job_input'; END IF;
   SELECT * INTO STRICT pin_surf FROM trading.vol_surface_revisions r
    WHERE(r.catalog_id,r.id)=(NEW.catalog_id,pin_jvs.surface_revision_id);
   SELECT * INTO STRICT pin_def FROM market_data.vol_surface_definition_versions v
    WHERE(v.catalog_id,v.definition_id,v.version)=(NEW.catalog_id,pin_jvs.definition_id,pin_jvs.definition_version);
   vslice=NULLIF(shock_item#>'{target,slice}','null'::jsonb);
   slice_expiry=NULL;slice_underlying=NULL;slice_status=NULL;
   IF vslice IS NOT NULL THEN
    IF jsonb_typeof(vslice) IS DISTINCT FROM 'object' OR vslice-ARRAY['expiryAt','underlyingCode']<>'{}'::jsonb
     OR jsonb_typeof(vslice->'expiryAt') IS DISTINCT FROM 'string'
     OR vslice->>'expiryAt' !~ '^[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}(\.[0-9]{1,6})?(Z|[+-](0[0-9]|1[0-4]):[0-5][0-9])$'
     OR jsonb_typeof(vslice->'underlyingCode') IS DISTINCT FROM 'string'
     OR length(btrim(vslice->>'underlyingCode')) NOT BETWEEN 1 AND 64
     OR vslice->>'underlyingCode'<>btrim(vslice->>'underlyingCode')
    THEN RAISE EXCEPTION 'risk_axis_input'; END IF;
    BEGIN
     slice_expiry=(vslice->>'expiryAt')::timestamptz;
    EXCEPTION WHEN invalid_text_representation OR datetime_field_overflow OR invalid_datetime_format OR invalid_time_zone_displacement_value THEN
     RAISE EXCEPTION 'risk_axis_input';
    END;
    slice_underlying=vslice->>'underlyingCode';
    SELECT se->>'status' INTO slice_status
     FROM jsonb_array_elements(pin_surf.content->'expiries') se
     WHERE (se->>'expiryAt')::timestamptz=slice_expiry AND se->>'underlyingCode'=slice_underlying
     LIMIT 1;
    IF NOT FOUND THEN RAISE EXCEPTION 'risk_job_input'; END IF;
    IF NOT EXISTS(
      SELECT 1 FROM jsonb_array_elements(NEW.frame->'optionCalibrations') cal
      JOIN jsonb_array_elements(pin_surf.content->'series') ss
       ON ss#>>'{series,code}'=cal#>>'{series,code}'
      WHERE jsonb_typeof(cal)='object' AND cal->>'mode'='solved'
       AND (cal#>>'{surface,surfaceRevisionId}')::uuid=pin_surf.id
       AND ss#>>'{series,outcome}'='solved'
       AND (ss#>>'{series,expiryAt}')::timestamptz=slice_expiry
       AND ss#>>'{series,underlyingCode}'=slice_underlying)
    THEN RAISE EXCEPTION 'risk_job_input'; END IF;
   END IF;
   vparam_raw=NULLIF(shock_item->'parameter','null'::jsonb);
   IF is_bump THEN
    IF shock_item-ARRAY['target','basis','size','convention','parameter']<>'{}'::jsonb
     OR jsonb_typeof(shock_item->'basis') IS DISTINCT FROM 'string'
     OR jsonb_typeof(shock_item->'convention') IS DISTINCT FROM 'string'
     OR jsonb_typeof(shock_item->'size') IS DISTINCT FROM 'string'
     OR shock_item->>'size' !~ '^(0|[1-9][0-9]{0,23})(\.[0-9]{1,18})?$'
     OR NOT(shock_item->>'basis'='absolute' AND shock_item->>'convention'='absolute_annualized_volatility_symmetric_v1'
         OR shock_item->>'basis'='relative' AND shock_item->>'convention'='relative_annualized_volatility_symmetric_v1'
         OR shock_item->>'basis'='model_parameter' AND shock_item->>'convention'='model_parameter_volatility_symmetric_v1')
    THEN RAISE EXCEPTION 'risk_axis_input'; END IF;
    vamount=(shock_item->>'size')::numeric;
    is_model_param=(shock_item->>'basis'='model_parameter');
    IF NOT is_model_param AND (vamount<=0 OR vamount>=1) THEN RAISE EXCEPTION 'risk_axis_input'; END IF;
   ELSE
    IF shock_item-ARRAY['target','size','convention','parameter']<>'{}'::jsonb
     OR jsonb_typeof(shock_item->'convention') IS DISTINCT FROM 'string'
     OR jsonb_typeof(shock_item->'size') IS DISTINCT FROM 'string'
     OR shock_item->>'size' !~ '^-?(0|[1-9][0-9]{0,23})(\.[0-9]{1,18})?$'
     OR shock_item->>'convention' NOT IN(
      'absolute_annualized_volatility_parent_additive_v1',
      'relative_annualized_volatility_parent_multiplicative_v1',
      'model_parameter_volatility_parent_additive_v1')
    THEN RAISE EXCEPTION 'risk_axis_input'; END IF;
    vamount=(shock_item->>'size')::numeric;
    IF vamount=0 OR abs(vamount)>=1e24
     OR(shock_item->>'convention'='relative_annualized_volatility_parent_multiplicative_v1' AND vamount<=-1)
    THEN RAISE EXCEPTION 'risk_axis_input'; END IF;
    is_model_param=(shock_item->>'convention'='model_parameter_volatility_parent_additive_v1');
   END IF;
   IF is_model_param THEN
    IF vparam_raw IS NULL OR jsonb_typeof(vparam_raw) IS DISTINCT FROM 'string' THEN
     RAISE EXCEPTION 'risk_axis_input';
    END IF;
    vparam=shock_item->>'parameter';
    IF pin_def.model_id='smile_quadratic_log_moneyness_v1' THEN
     IF vparam NOT IN('a','b','c') THEN RAISE EXCEPTION 'vol_model_param'; END IF;
     IF is_bump THEN
      IF vamount<=0 OR(vparam='a' AND vamount>=1) OR(vparam IN('b','c') AND vamount>=10) THEN
       RAISE EXCEPTION 'risk_axis_input';
      END IF;
     END IF;
    ELSE
     RAISE EXCEPTION 'vol_model_param';
    END IF;
    IF vslice IS NOT NULL THEN
     IF slice_status IS DISTINCT FROM 'fitted' THEN RAISE EXCEPTION 'vol_model_param_unfitted'; END IF;
    ELSE
     IF NOT EXISTS(SELECT 1 FROM jsonb_array_elements(pin_surf.content->'expiries') se WHERE se->>'status'='fitted')
      OR EXISTS(
       SELECT 1 FROM jsonb_array_elements(NEW.frame->'optionCalibrations') cal
       WHERE jsonb_typeof(cal)='object' AND cal->>'mode'='solved'
        AND (cal#>>'{surface,surfaceRevisionId}')::uuid=pin_surf.id
        AND NOT EXISTS(
         SELECT 1 FROM jsonb_array_elements(pin_surf.content->'series') ss
         JOIN jsonb_array_elements(pin_surf.content->'expiries') se
          ON (se->>'expiryAt')::timestamptz=(ss#>>'{series,expiryAt}')::timestamptz
           AND se->>'underlyingCode'=ss#>>'{series,underlyingCode}'
         WHERE ss#>>'{series,code}'=cal#>>'{series,code}' AND ss#>>'{series,outcome}'='solved' AND se->>'status'='fitted'))
     THEN RAISE EXCEPTION 'vol_model_param_unfitted'; END IF;
    END IF;
   ELSIF vparam_raw IS NOT NULL THEN
    RAISE EXCEPTION 'risk_axis_input';
   END IF;
  END LOOP;
  IF vol_bumps IS NOT NULL AND jsonb_array_length(vol_bumps)>1 THEN
   IF EXISTS(
     SELECT 1
     FROM jsonb_array_elements(vol_bumps) b_abs
     JOIN jsonb_array_elements(vol_bumps) b_mod
      ON (b_abs#>>'{target,definitionRevisionId}')::uuid=(b_mod#>>'{target,definitionRevisionId}')::uuid
      AND (b_abs#>>'{target,product,referenceCatalogId}')::uuid=(b_mod#>>'{target,product,referenceCatalogId}')::uuid
      AND (b_abs#>>'{target,product,referenceRevisionId}')::uuid=(b_mod#>>'{target,product,referenceRevisionId}')::uuid
      AND b_abs#>>'{target,product,code}'=b_mod#>>'{target,product,code}'
      AND (NULLIF(b_abs#>'{target,slice}','null'::jsonb)->>'expiryAt')::timestamptz
          IS NOT DISTINCT FROM (NULLIF(b_mod#>'{target,slice}','null'::jsonb)->>'expiryAt')::timestamptz
      AND (NULLIF(b_abs#>'{target,slice}','null'::jsonb)->>'underlyingCode')
          IS NOT DISTINCT FROM (NULLIF(b_mod#>'{target,slice}','null'::jsonb)->>'underlyingCode')
     JOIN risk.job_vol_surfaces jvs
      ON (jvs.catalog_id,jvs.job_id,jvs.definition_revision_id,jvs.reference_catalog_id,jvs.reference_revision_id,jvs.product_code)
       =(NEW.catalog_id,NEW.id,(b_abs#>>'{target,definitionRevisionId}')::uuid,
         (b_abs#>>'{target,product,referenceCatalogId}')::uuid,(b_abs#>>'{target,product,referenceRevisionId}')::uuid,
         b_abs#>>'{target,product,code}')
     JOIN market_data.vol_surface_definition_versions sdef2
      ON (sdef2.catalog_id,sdef2.definition_id,sdef2.version)=(NEW.catalog_id,jvs.definition_id,jvs.definition_version)
     WHERE b_abs->>'basis'='absolute'
      AND b_mod->>'basis'='model_parameter'
      AND sdef2.model_id='smile_quadratic_log_moneyness_v1'
      AND b_mod->>'parameter'='a')
   THEN RAISE EXCEPTION 'vol_surface_shock_collinear'; END IF;
  END IF;
 END IF;
 RETURN NEW;
EXCEPTION WHEN invalid_text_representation OR numeric_value_out_of_range OR unique_violation OR not_null_violation OR datetime_field_overflow OR invalid_datetime_format OR invalid_time_zone_displacement_value THEN
 RAISE EXCEPTION 'risk_job_input';
END$$;

-- 3. Enforce identical pinned slice, model-parameter, fitted-status, and collinearity checks on worker replay.
CREATE OR REPLACE FUNCTION risk.read_job_vol_surfaces(job_id uuid,token uuid) RETURNS jsonb
LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog SET TimeZone='UTC' AS $$
DECLARE job risk.jobs;cut security.operation_read_coordinates;rec record;result jsonb='[]';source_frame jsonb;
 p ref_data.futures_option_products;req_solver text;
 b market_data.vol_surface_bindings;v market_data.vol_surface_definition_versions;d market_data.vol_surface_definitions;
 r trading.vol_surface_revisions;kb timestamptz;kv timestamptz;kr timestamptz;revised boolean;
 vol_bumps jsonb;vol_stress jsonb;has_vol_shocks boolean;shock_item jsonb;is_bump boolean;
 pin_jvs risk.job_vol_surfaces;pin_surf trading.vol_surface_revisions;pin_def market_data.vol_surface_definition_versions;
 vslice jsonb;slice_expiry timestamptz;slice_underlying text;slice_status text;
 vparam_raw jsonb;vparam text;is_model_param boolean;vamount numeric;
BEGIN
 job=risk.owned_attempt(job_id,token,false,false);
 IF job.request->>'convention' IS DISTINCT FROM 'portfolio_instrument_repricing_v1'
  OR job.request#>>'{pricingPolicy,futuresOptions,scenarioPolicy}' IS DISTINCT FROM 'vol_surface_bound_v1'
 THEN RAISE EXCEPTION 'risk_job_input'; END IF;
 IF NOT security.principal_has_permission(job.actor_id,job.tenant_id,job.workspace_id,'RunScenario',clock_timestamp())
  OR NOT security.principal_has_permission(job.actor_id,job.tenant_id,job.workspace_id,'ReadMarketData',clock_timestamp())
  OR NOT security.principal_has_permission(job.actor_id,job.tenant_id,job.workspace_id,'ReadTrades',clock_timestamp())
 THEN RAISE EXCEPTION 'risk_job_authority_changed' USING ERRCODE='42501'; END IF;
 cut=security.coordinates_from_inputs(job.catalog_id,job.input_business_on,job.input_known_at,job.input_system_id,job.input_timeline);
 BEGIN
  IF NOT EXISTS(SELECT 1 FROM risk.job_vol_surfaces s WHERE(s.catalog_id,s.job_id)=(job.catalog_id,job.id)) THEN
   IF NULLIF(job.frame->'optionCalibrations','null'::jsonb) IS NOT NULL
    AND (jsonb_typeof(job.frame->'optionCalibrations') IS DISTINCT FROM 'array'
     OR jsonb_array_length(job.frame->'optionCalibrations')>0)
   THEN RAISE EXCEPTION 'risk_job_input'; END IF;
  ELSE
   IF jsonb_typeof(job.frame->'optionCalibrations') IS DISTINCT FROM 'array'
    OR EXISTS(
     SELECT 1 FROM jsonb_array_elements(job.frame->'optionCalibrations') cal
     WHERE cal->>'mode'='solved'
      AND (jsonb_typeof(cal) IS DISTINCT FROM 'object'
       OR NULLIF(cal#>>'{surface,surfaceRevisionId}','') IS NULL
       OR NOT EXISTS(SELECT 1 FROM risk.job_vol_surfaces jvs
        WHERE(jvs.catalog_id,jvs.job_id,jvs.surface_revision_id)=(job.catalog_id,job.id,(cal#>>'{surface,surfaceRevisionId}')::uuid))))
   THEN RAISE EXCEPTION 'risk_job_input'; END IF;
  END IF;
 EXCEPTION WHEN invalid_text_representation THEN
  RAISE EXCEPTION 'risk_job_input';
 END;
 FOR rec IN SELECT * FROM risk.job_vol_surfaces s WHERE(s.catalog_id,s.job_id)=(job.catalog_id,job.id) ORDER BY s.ordinal LOOP
  SELECT * INTO p FROM ref_data.futures_option_products x
   WHERE(x.catalog_id,x.revision_id,x.code)=(rec.reference_catalog_id,rec.reference_revision_id,rec.product_code);
  SELECT * INTO b FROM market_data.vol_surface_bindings x WHERE(x.catalog_id,x.id)=(job.catalog_id,rec.binding_id);
  SELECT * INTO v FROM market_data.vol_surface_definition_versions x
   WHERE(x.catalog_id,x.definition_id,x.version)=(job.catalog_id,rec.definition_id,rec.definition_version) AND x.state='published';
  SELECT * INTO d FROM market_data.vol_surface_definitions x WHERE(x.catalog_id,x.id)=(job.catalog_id,rec.definition_id);
  SELECT * INTO r FROM trading.vol_surface_revisions x WHERE(x.catalog_id,x.id)=(job.catalog_id,rec.surface_revision_id);
  source_frame=CASE WHEN rec.definition_revision_id=job.revision_id THEN job.frame ELSE job.frame->'supplementalMarkets'->rec.definition_revision_id::text END;
  IF p.code IS NULL OR b.id IS NULL OR v.definition_id IS NULL OR d.id IS NULL OR r.id IS NULL OR source_frame IS NULL
   OR(b.reference_catalog_id,b.reference_revision_id,b.product_code) IS DISTINCT FROM(rec.reference_catalog_id,rec.reference_revision_id,rec.product_code)
   OR(v.reference_catalog_id,v.reference_revision_id,v.product_code) IS DISTINCT FROM(rec.reference_catalog_id,rec.reference_revision_id,rec.product_code)
   OR(r.reference_catalog_id,r.reference_revision_id,r.product_code) IS DISTINCT FROM(rec.reference_catalog_id,rec.reference_revision_id,rec.product_code)
   OR(b.definition_id,b.definition_version) IS DISTINCT FROM(rec.definition_id,rec.definition_version)
   OR(r.surface_definition_id,r.surface_definition_version) IS DISTINCT FROM(rec.definition_id,rec.definition_version)
   OR r.definition_revision_id IS DISTINCT FROM rec.definition_revision_id
   OR r.effective_on IS DISTINCT FROM cut.effective_on
   OR r.model_id IS DISTINCT FROM v.model_id OR r.solver_policy IS DISTINCT FROM v.solver_policy
   OR r.valuation_at IS DISTINCT FROM job.valuation_at OR r.close_id IS DISTINCT FROM (source_frame->>'originCloseId')::uuid
  THEN RAISE EXCEPTION 'risk_job_input'; END IF;
  req_solver=CASE WHEN p.exercise_style='european' THEN job.request#>>'{pricingPolicy,futuresOptions,european,numericalPolicy}'
   ELSE job.request#>>'{pricingPolicy,futuresOptions,numericalPolicy}' END;
  IF req_solver IS DISTINCT FROM v.solver_policy THEN RAISE EXCEPTION 'vol_surface_solver_policy'; END IF;
  IF job.request->>'volatilityDynamics'='sticky_moneyness_model_v1' THEN
   IF v.transport_wing_rule IS NULL THEN RAISE EXCEPTION 'vol_dynamics_wing_rule_missing'; END IF;
   IF jsonb_typeof(job.frame->'optionCalibrations') IS DISTINCT FROM 'array' THEN RAISE EXCEPTION 'risk_job_input'; END IF;
   IF EXISTS(
     SELECT 1 FROM jsonb_array_elements(job.frame->'optionCalibrations') cal
     WHERE jsonb_typeof(cal)='object' AND cal->>'mode'='solved' AND (cal#>>'{surface,surfaceRevisionId}')::uuid=r.id
      AND NOT EXISTS(
       SELECT 1 FROM jsonb_array_elements(r.content->'series') ss
       JOIN jsonb_array_elements(r.content->'expiries') se
        ON (se->>'expiryAt')::timestamptz=(ss#>>'{series,expiryAt}')::timestamptz
         AND se->>'underlyingCode'=ss#>>'{series,underlyingCode}'
       WHERE ss#>>'{series,code}'=cal#>>'{series,code}' AND ss#>>'{series,outcome}'='solved' AND se->>'status'='fitted'))
   THEN RAISE EXCEPTION 'vol_dynamics_unfitted'; END IF;
  END IF;
  SELECT k.known_from INTO kb FROM trading.knowledge_receipts k WHERE(k.catalog_id,k.publication_order)=(job.catalog_id,b.publication_order);
  SELECT k.known_from INTO kv FROM trading.knowledge_receipts k WHERE(k.catalog_id,k.publication_order)=(job.catalog_id,v.publication_order);
  SELECT k.known_from INTO kr FROM trading.knowledge_receipts k WHERE(k.catalog_id,k.publication_order)=(job.catalog_id,r.publication_order);
  IF kb IS NULL OR b.publication_order>cut.trading_prefix OR kb>cut.known_at
   OR kv IS NULL OR v.publication_order>cut.trading_prefix OR kv>cut.known_at
   OR kr IS NULL OR r.publication_order>cut.trading_prefix OR kr>cut.known_at
   OR b.effective_at IS NOT NULL AND b.effective_at>job.valuation_at
  THEN RAISE EXCEPTION 'vol_surface_binding_context'; END IF;
  IF EXISTS(SELECT 1 FROM market_data.vol_surface_bindings newer
    JOIN trading.knowledge_receipts kn ON(kn.catalog_id,kn.publication_order)=(newer.catalog_id,newer.publication_order)
    WHERE(newer.catalog_id,newer.reference_catalog_id,newer.reference_revision_id,newer.product_code)
     =(job.catalog_id,b.reference_catalog_id,b.reference_revision_id,b.product_code)
     AND newer.publication_order<=cut.trading_prefix AND kn.known_from<=cut.known_at
     AND(newer.effective_at IS NULL OR newer.effective_at<=job.valuation_at)
     AND newer.revision>b.revision)
  THEN RAISE EXCEPTION 'vol_surface_binding_stale'; END IF;
  SELECT EXISTS(
   WITH pinned AS MATERIALIZED (
    SELECT obs_p.catalog_id,obs_p.id,obs_p.definition_revision_id,obs_p.series_id,obs_p.source_code,obs_p.source_event_id,obs_p.role,obs_p.observed_at,pe.event_order
    FROM trading.vol_surface_inputs i
    JOIN market_data.observations obs_p ON obs_p.catalog_id=i.catalog_id AND obs_p.id=i.observation_id
    JOIN market_data.knowledge_events pe ON pe.catalog_id=obs_p.catalog_id AND pe.observation_id=obs_p.id
    WHERE i.catalog_id=job.catalog_id AND i.revision_id=r.id
   ), candidates AS MATERIALIZED (
    SELECT obs_o.catalog_id,obs_o.id,obs_o.definition_revision_id,obs_o.observed_at,pin.event_order AS pinned_order
    FROM pinned pin
    JOIN market_data.observations obs_o ON obs_o.catalog_id=pin.catalog_id
     AND obs_o.series_id=pin.series_id AND obs_o.role=pin.role AND obs_o.observed_at=pin.observed_at
     AND obs_o.definition_revision_id=pin.definition_revision_id
     AND obs_o.source_code=pin.source_code AND obs_o.source_event_id=pin.source_event_id AND obs_o.id<>pin.id
   )
   SELECT 1 FROM candidates cand
   JOIN market_data.knowledge_events oe ON oe.catalog_id=cand.catalog_id AND oe.observation_id=cand.id
   JOIN market_data.market_knowledge_receipts ok ON ok.catalog_id=oe.catalog_id AND ok.event_order=oe.event_order AND ok.publication_xid=oe.publication_xid
   JOIN market_data.revision_periods rp ON rp.catalog_id=cand.catalog_id AND rp.revision_id=cand.definition_revision_id
   WHERE oe.event_order>cand.pinned_order
    AND oe.event_order<=cut.market_prefix AND ok.known_from<=cut.known_at
    AND rp.effective_from<=cut.effective_on AND cut.effective_on<rp.effective_to
    AND cand.observed_at<((cut.effective_on+1)::timestamp AT TIME ZONE 'UTC')) INTO revised;
  result=result||jsonb_build_array(jsonb_build_object(
   'definitionRevisionId',r.definition_revision_id,
   'product',jsonb_build_object('referenceCatalogId',r.reference_catalog_id,'referenceRevisionId',r.reference_revision_id,'code',r.product_code),
   'bindingId',b.id,'bindingRevision',b.revision,
   'definitionId',v.definition_id,'definitionVersion',v.version,'definitionCode',d.code,'definitionName',v.name,
   'model',v.model_id,'solverPolicy',r.solver_policy,'transportWingRule',v.transport_wing_rule,
   'surfaceRevisionId',r.id,'valuationAt',r.valuation_at,'closeId',r.close_id,
   'inputsRevised',revised,
   'inputs',(SELECT jsonb_agg(i.observation_id ORDER BY i.observation_id) FROM trading.vol_surface_inputs i WHERE(i.catalog_id,i.revision_id)=(job.catalog_id,r.id)),
   'content',r.content));
 END LOOP;
 vol_bumps=NULLIF(job.request->'volatilityBumps','null'::jsonb);
 vol_stress=NULLIF(job.request->'volatilityStress','null'::jsonb);
 IF vol_bumps IS NOT NULL AND jsonb_typeof(vol_bumps) IS DISTINCT FROM 'array'
  OR vol_stress IS NOT NULL AND jsonb_typeof(vol_stress) IS DISTINCT FROM 'array'
 THEN RAISE EXCEPTION 'risk_axis_input'; END IF;
 has_vol_shocks=coalesce(jsonb_array_length(vol_bumps),0)>0 OR coalesce(jsonb_array_length(vol_stress),0)>0;
 IF has_vol_shocks THEN
  BEGIN
   FOR shock_item,is_bump IN
    SELECT value,true FROM jsonb_array_elements(coalesce(vol_bumps,'[]'::jsonb))
    UNION ALL
    SELECT value,false FROM jsonb_array_elements(coalesce(vol_stress,'[]'::jsonb))
   LOOP
    IF jsonb_typeof(shock_item) IS DISTINCT FROM 'object'
     OR jsonb_typeof(shock_item->'target') IS DISTINCT FROM 'object'
     OR jsonb_typeof(shock_item#>'{target,product}') IS DISTINCT FROM 'object'
    THEN RAISE EXCEPTION 'risk_job_input'; END IF;
    SELECT jvs.* INTO pin_jvs FROM risk.job_vol_surfaces jvs
     WHERE(jvs.catalog_id,jvs.job_id,jvs.definition_revision_id,jvs.reference_catalog_id,jvs.reference_revision_id,jvs.product_code)
      =(job.catalog_id,job.id,(shock_item#>>'{target,definitionRevisionId}')::uuid,
        (shock_item#>>'{target,product,referenceCatalogId}')::uuid,(shock_item#>>'{target,product,referenceRevisionId}')::uuid,
        shock_item#>>'{target,product,code}');
    IF NOT FOUND THEN RAISE EXCEPTION 'risk_job_input'; END IF;
    SELECT * INTO STRICT pin_surf FROM trading.vol_surface_revisions sr
     WHERE(sr.catalog_id,sr.id)=(job.catalog_id,pin_jvs.surface_revision_id);
    SELECT * INTO STRICT pin_def FROM market_data.vol_surface_definition_versions sd
     WHERE(sd.catalog_id,sd.definition_id,sd.version)=(job.catalog_id,pin_jvs.definition_id,pin_jvs.definition_version);
    vslice=NULLIF(shock_item#>'{target,slice}','null'::jsonb);
    slice_expiry=NULL;slice_underlying=NULL;slice_status=NULL;
    IF vslice IS NOT NULL THEN
     IF jsonb_typeof(vslice) IS DISTINCT FROM 'object' OR vslice-ARRAY['expiryAt','underlyingCode']<>'{}'::jsonb
      OR jsonb_typeof(vslice->'expiryAt') IS DISTINCT FROM 'string'
      OR vslice->>'expiryAt' !~ '^[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}(\.[0-9]{1,6})?(Z|[+-](0[0-9]|1[0-4]):[0-5][0-9])$'
      OR jsonb_typeof(vslice->'underlyingCode') IS DISTINCT FROM 'string'
      OR length(btrim(vslice->>'underlyingCode')) NOT BETWEEN 1 AND 64
      OR vslice->>'underlyingCode'<>btrim(vslice->>'underlyingCode')
     THEN RAISE EXCEPTION 'risk_axis_input'; END IF;
     BEGIN
      slice_expiry=(vslice->>'expiryAt')::timestamptz;
     EXCEPTION WHEN invalid_text_representation OR datetime_field_overflow OR invalid_datetime_format OR invalid_time_zone_displacement_value THEN
      RAISE EXCEPTION 'risk_axis_input';
     END;
     slice_underlying=vslice->>'underlyingCode';
     SELECT se->>'status' INTO slice_status
      FROM jsonb_array_elements(pin_surf.content->'expiries') se
      WHERE (se->>'expiryAt')::timestamptz=slice_expiry AND se->>'underlyingCode'=slice_underlying
      LIMIT 1;
     IF NOT FOUND THEN RAISE EXCEPTION 'risk_job_input'; END IF;
     IF NOT EXISTS(
       SELECT 1 FROM jsonb_array_elements(job.frame->'optionCalibrations') cal
       JOIN jsonb_array_elements(pin_surf.content->'series') ss
        ON ss#>>'{series,code}'=cal#>>'{series,code}'
       WHERE jsonb_typeof(cal)='object' AND cal->>'mode'='solved'
        AND (cal#>>'{surface,surfaceRevisionId}')::uuid=pin_surf.id
        AND ss#>>'{series,outcome}'='solved'
        AND (ss#>>'{series,expiryAt}')::timestamptz=slice_expiry
        AND ss#>>'{series,underlyingCode}'=slice_underlying)
     THEN RAISE EXCEPTION 'risk_job_input'; END IF;
    END IF;
    vparam_raw=NULLIF(shock_item->'parameter','null'::jsonb);
    IF is_bump THEN
     IF shock_item-ARRAY['target','basis','size','convention','parameter']<>'{}'::jsonb
      OR jsonb_typeof(shock_item->'basis') IS DISTINCT FROM 'string'
      OR jsonb_typeof(shock_item->'convention') IS DISTINCT FROM 'string'
      OR jsonb_typeof(shock_item->'size') IS DISTINCT FROM 'string'
      OR shock_item->>'size' !~ '^(0|[1-9][0-9]{0,23})(\.[0-9]{1,18})?$'
      OR NOT(shock_item->>'basis'='absolute' AND shock_item->>'convention'='absolute_annualized_volatility_symmetric_v1'
          OR shock_item->>'basis'='relative' AND shock_item->>'convention'='relative_annualized_volatility_symmetric_v1'
          OR shock_item->>'basis'='model_parameter' AND shock_item->>'convention'='model_parameter_volatility_symmetric_v1')
     THEN RAISE EXCEPTION 'risk_axis_input'; END IF;
     vamount=(shock_item->>'size')::numeric;
     is_model_param=(shock_item->>'basis'='model_parameter');
     IF NOT is_model_param AND (vamount<=0 OR vamount>=1) THEN RAISE EXCEPTION 'risk_axis_input'; END IF;
    ELSE
     IF shock_item-ARRAY['target','size','convention','parameter']<>'{}'::jsonb
      OR jsonb_typeof(shock_item->'convention') IS DISTINCT FROM 'string'
      OR jsonb_typeof(shock_item->'size') IS DISTINCT FROM 'string'
      OR shock_item->>'size' !~ '^-?(0|[1-9][0-9]{0,23})(\.[0-9]{1,18})?$'
      OR shock_item->>'convention' NOT IN(
       'absolute_annualized_volatility_parent_additive_v1',
       'relative_annualized_volatility_parent_multiplicative_v1',
       'model_parameter_volatility_parent_additive_v1')
     THEN RAISE EXCEPTION 'risk_axis_input'; END IF;
     vamount=(shock_item->>'size')::numeric;
     IF vamount=0 OR abs(vamount)>=1e24
      OR(shock_item->>'convention'='relative_annualized_volatility_parent_multiplicative_v1' AND vamount<=-1)
     THEN RAISE EXCEPTION 'risk_axis_input'; END IF;
     is_model_param=(shock_item->>'convention'='model_parameter_volatility_parent_additive_v1');
    END IF;
    IF is_model_param THEN
     IF vparam_raw IS NULL OR jsonb_typeof(vparam_raw) IS DISTINCT FROM 'string' THEN
      RAISE EXCEPTION 'risk_axis_input';
     END IF;
     vparam=shock_item->>'parameter';
     IF pin_def.model_id='smile_quadratic_log_moneyness_v1' THEN
      IF vparam NOT IN('a','b','c') THEN RAISE EXCEPTION 'vol_model_param'; END IF;
      IF is_bump THEN
       IF vamount<=0 OR(vparam='a' AND vamount>=1) OR(vparam IN('b','c') AND vamount>=10) THEN
        RAISE EXCEPTION 'risk_axis_input';
       END IF;
      END IF;
     ELSE
      RAISE EXCEPTION 'vol_model_param';
     END IF;
     IF vslice IS NOT NULL THEN
      IF slice_status IS DISTINCT FROM 'fitted' THEN RAISE EXCEPTION 'vol_model_param_unfitted'; END IF;
     ELSE
      IF NOT EXISTS(SELECT 1 FROM jsonb_array_elements(pin_surf.content->'expiries') se WHERE se->>'status'='fitted')
       OR EXISTS(
        SELECT 1 FROM jsonb_array_elements(job.frame->'optionCalibrations') cal
        WHERE jsonb_typeof(cal)='object' AND cal->>'mode'='solved'
         AND (cal#>>'{surface,surfaceRevisionId}')::uuid=pin_surf.id
         AND NOT EXISTS(
          SELECT 1 FROM jsonb_array_elements(pin_surf.content->'series') ss
          JOIN jsonb_array_elements(pin_surf.content->'expiries') se
           ON (se->>'expiryAt')::timestamptz=(ss#>>'{series,expiryAt}')::timestamptz
            AND se->>'underlyingCode'=ss#>>'{series,underlyingCode}'
          WHERE ss#>>'{series,code}'=cal#>>'{series,code}' AND ss#>>'{series,outcome}'='solved' AND se->>'status'='fitted'))
      THEN RAISE EXCEPTION 'vol_model_param_unfitted'; END IF;
     END IF;
    ELSIF vparam_raw IS NOT NULL THEN
     RAISE EXCEPTION 'risk_axis_input';
    END IF;
   END LOOP;
   IF vol_bumps IS NOT NULL AND jsonb_array_length(vol_bumps)>1 THEN
    IF (SELECT count(*)<>count(DISTINCT (
         (vb#>>'{target,definitionRevisionId}')::uuid,
         (vb#>>'{target,product,referenceCatalogId}')::uuid,
         (vb#>>'{target,product,referenceRevisionId}')::uuid,
         vb#>>'{target,product,code}',
         coalesce((NULLIF(vb#>'{target,slice}','null'::jsonb)->>'expiryAt')::timestamptz,'-infinity'::timestamptz),
         coalesce(NULLIF(vb#>'{target,slice}','null'::jsonb)->>'underlyingCode',''),
         vb->>'basis',
         coalesce(NULLIF(vb->>'parameter',''),'')))
        FROM jsonb_array_elements(vol_bumps) vb)
    THEN RAISE EXCEPTION 'risk_axis_input'; END IF;
    IF EXISTS(
      SELECT 1
      FROM jsonb_array_elements(vol_bumps) b_abs
      JOIN jsonb_array_elements(vol_bumps) b_mod
       ON (b_abs#>>'{target,definitionRevisionId}')::uuid=(b_mod#>>'{target,definitionRevisionId}')::uuid
       AND (b_abs#>>'{target,product,referenceCatalogId}')::uuid=(b_mod#>>'{target,product,referenceCatalogId}')::uuid
       AND (b_abs#>>'{target,product,referenceRevisionId}')::uuid=(b_mod#>>'{target,product,referenceRevisionId}')::uuid
       AND b_abs#>>'{target,product,code}'=b_mod#>>'{target,product,code}'
       AND (NULLIF(b_abs#>'{target,slice}','null'::jsonb)->>'expiryAt')::timestamptz
           IS NOT DISTINCT FROM (NULLIF(b_mod#>'{target,slice}','null'::jsonb)->>'expiryAt')::timestamptz
       AND (NULLIF(b_abs#>'{target,slice}','null'::jsonb)->>'underlyingCode')
           IS NOT DISTINCT FROM (NULLIF(b_mod#>'{target,slice}','null'::jsonb)->>'underlyingCode')
      JOIN risk.job_vol_surfaces jvs
       ON (jvs.catalog_id,jvs.job_id,jvs.definition_revision_id,jvs.reference_catalog_id,jvs.reference_revision_id,jvs.product_code)
        =(job.catalog_id,job.id,(b_abs#>>'{target,definitionRevisionId}')::uuid,
          (b_abs#>>'{target,product,referenceCatalogId}')::uuid,(b_abs#>>'{target,product,referenceRevisionId}')::uuid,
          b_abs#>>'{target,product,code}')
      JOIN market_data.vol_surface_definition_versions sdef2
       ON (sdef2.catalog_id,sdef2.definition_id,sdef2.version)=(job.catalog_id,jvs.definition_id,jvs.definition_version)
      WHERE b_abs->>'basis'='absolute'
       AND b_mod->>'basis'='model_parameter'
       AND sdef2.model_id='smile_quadratic_log_moneyness_v1'
       AND b_mod->>'parameter'='a')
    THEN RAISE EXCEPTION 'vol_surface_shock_collinear'; END IF;
   END IF;
  EXCEPTION WHEN invalid_text_representation OR numeric_value_out_of_range OR datetime_field_overflow OR invalid_datetime_format OR invalid_time_zone_displacement_value THEN
   RAISE EXCEPTION 'risk_job_input';
  END;
 END IF;
 RETURN result;
END$$;

COMMIT;
