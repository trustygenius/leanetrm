-- Old saved definitions retain their explicit price-unit sizes. New versions may
-- select configured settings, captured together before their run is split into jobs.
BEGIN;
SELECT 1 FROM security.epoch FOR UPDATE;
ALTER TABLE risk.run_definition_versions ADD COLUMN sizing_policy text NOT NULL DEFAULT 'legacy_price_unit_v1'
 CHECK(sizing_policy IN('legacy_price_unit_v1','configured_curve_risk_v1'));
CREATE OR REPLACE FUNCTION risk.guard_run()
 RETURNS trigger
 LANGUAGE plpgsql
 SECURITY DEFINER
 SET search_path TO 'pg_catalog'
AS $function$
DECLARE run jsonb=NEW.frame->'run';
BEGIN
 IF NULLIF(NEW.request->'economic','null'::jsonb) IS NOT NULL THEN
  PERFORM risk.economic_commands(NEW.request);
  IF NEW.frame ? 'run' THEN RAISE EXCEPTION 'risk_job_run';END IF;
 ELSIF NEW.frame ? 'economicLifecycle' THEN RAISE EXCEPTION 'risk_economic_input';END IF;
 IF (jsonb_typeof(NEW.request->'joint')='object' OR jsonb_typeof(NEW.request->'historical')='object' OR jsonb_typeof(NEW.request->'monteCarlo')='object') AND NEW.frame ? 'run' THEN RAISE EXCEPTION 'risk_job_run';END IF;
 IF NOT NEW.frame ? 'run' THEN RETURN NEW;END IF;
 IF jsonb_typeof(run) IS DISTINCT FROM 'object'
  OR(SELECT array_agg(key ORDER BY key) FROM jsonb_object_keys(run) key) IS DISTINCT FROM ARRAY['id','part','parts']
  OR jsonb_typeof(run->'id') IS DISTINCT FROM 'string' OR run->>'id'!~'^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$'
  OR jsonb_typeof(run->'part') IS DISTINCT FROM 'number' OR jsonb_typeof(run->'parts') IS DISTINCT FROM 'number'
  OR run->>'part'!~'^[1-9][0-9]{0,2}$' OR run->>'parts'!~'^[1-9][0-9]{0,2}$'
  OR(run->>'part')::integer>(run->>'parts')::integer OR(run->>'parts')::integer>256
 THEN RAISE EXCEPTION 'risk_job_run';END IF;
 -- The parts of one run are admitted one at a time, so that two sent at once are checked against each other.
 PERFORM pg_advisory_xact_lock(hashtextextended(NEW.tenant_id::text||NEW.workspace_id::text||NEW.actor_id::text||(run->>'id'),730849137));
 IF EXISTS(SELECT 1 FROM risk.jobs j WHERE(j.tenant_id,j.workspace_id,j.actor_id)=(NEW.tenant_id,NEW.workspace_id,NEW.actor_id)
  AND j.frame ? 'run' AND j.frame#>>'{run,id}'=run->>'id'
  AND(j.catalog_id<>NEW.catalog_id OR j.context_id<>NEW.context_id OR j.frame->>'id' IS DISTINCT FROM NEW.frame->>'id'
   OR j.frame->'scope' IS DISTINCT FROM NEW.frame->'scope'
   OR j.frame->'priceSettingsAdmission' IS DISTINCT FROM NEW.frame->'priceSettingsAdmission'
   OR j.frame#>'{run,parts}'<>run->'parts' OR j.frame#>'{run,part}'=run->'part'))
 THEN RAISE EXCEPTION 'risk_job_run';END IF;
 RETURN NEW;
END$function$;


COMMIT;
