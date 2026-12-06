-- Native finite differences may resolve curve-owned settings. Statistical
-- assumptions, PCA directions and existing retained tick contracts are unchanged.
BEGIN;
SELECT 1 FROM security.epoch FOR UPDATE;
DO $upgrade$
DECLARE body text;needle text;replacement text;entry record;
BEGIN
 body=pg_get_functiondef('risk.validate_parametric_contract(jsonb)'::regprocedure);
 needle=$old$OR fd-ARRAY['convention','tradingTicks','deltaTolerance']<>'{}'::jsonb OR fd->>'convention' IS DISTINCT FROM 'native_tick_central_half_nominal_double_v1'
  OR jsonb_typeof(fd->'tradingTicks') IS DISTINCT FROM 'number' OR coalesce(fd->>'tradingTicks','')!~'^[1-9][0-9]{0,3}$'
  OR(fd->>'tradingTicks')::integer NOT BETWEEN 1 AND 1000 OR fd->>'tradingTicks' IS NULL$old$;
 replacement=$new$OR fd-ARRAY['convention','tradingTicks','deltaTolerance']<>'{}'::jsonb
  OR (CASE fd->>'convention'
   WHEN 'native_tick_central_half_nominal_double_v1' THEN
    jsonb_typeof(fd->'tradingTicks')='number' AND coalesce(fd->>'tradingTicks','')~'^[1-9][0-9]{0,3}$'
    AND(fd->>'tradingTicks')::integer BETWEEN 1 AND 1000 AND NULLIF(spec->'priceSettings','null'::jsonb) IS NULL
   WHEN 'configured_native_central_half_nominal_double_v1' THEN
    jsonb_typeof(fd->'tradingTicks')='null' AND jsonb_typeof(spec->'priceSettings')='object'
    AND trading.rec_keys(spec->'priceSettings',ARRAY['version','overrides'])
    AND spec#>>'{priceSettings,version}'='configured_curve_risk_v1'
    AND jsonb_typeof(spec#>'{priceSettings,overrides}')='array'
   ELSE false END) IS NOT TRUE$new$;
 IF position(needle IN body)=0 THEN RAISE EXCEPTION 'configured_statistical_upgrade: validator changed';END IF;
 EXECUTE replace(body,needle,replacement);

 -- Patch the statistical implementation underneath the economic dispatch wrapper.
 FOR entry IN SELECT * FROM(VALUES
  ('risk.retain_parametric_pre_economic_lifecycle(risk.jobs)',
   'spec-ARRAY[''history'',''policy'',''finiteDifference'']',
   'spec-ARRAY[''history'',''policy'',''finiteDifference'',''priceSettings'']',
   'spec','jsonb_array_length(job.request->''bumps'')'),
  ('risk.retain_historical(risk.jobs)',
   'comparison-ARRAY[''policy'',''finiteDifference'']',
   'comparison-ARRAY[''policy'',''finiteDifference'',''priceSettings'']',
   'comparison','jsonb_array_length(job.request#>''{historical,factors}'')')
 ) AS patches(signature,old_keys,new_keys,selection,factor_count) LOOP
  body=pg_get_functiondef(entry.signature::regprocedure);
  IF position(entry.old_keys IN body)=0 THEN RAISE EXCEPTION 'configured_statistical_upgrade: retention changed';END IF;
  body=replace(body,entry.old_keys,entry.new_keys);
  needle='PERFORM risk.validate_parametric_contract('||entry.selection||');';
  replacement=needle||format($guard$
 IF %s#>>'{finiteDifference,convention}'='configured_native_central_half_nominal_double_v1'
  AND (jsonb_typeof(job.frame->'priceSettings') IS DISTINCT FROM 'array'
   OR jsonb_array_length(job.frame->'priceSettings') IS DISTINCT FROM %s
   OR(SELECT count(*)<>count(DISTINCT value->>'axisId') FROM jsonb_array_elements(job.frame->'priceSettings')))
 THEN RAISE EXCEPTION 'risk_settings_receipt';END IF;$guard$,entry.selection,entry.factor_count);
  IF position(needle IN body)=0 THEN RAISE EXCEPTION 'configured_statistical_upgrade: retention validator changed';END IF;
  EXECUTE replace(body,needle,replacement);
 END LOOP;
END$upgrade$;
COMMIT;
