-- Configured option fits retain native input identities and exact curve policies
-- at admission. Historical jobs keep their original explicit tick contracts.
BEGIN;
SELECT 1 FROM security.epoch FOR UPDATE;

CREATE TABLE risk.option_fit_commands(
 tenant_id uuid NOT NULL,workspace_id uuid NOT NULL,actor_id uuid NOT NULL,request_id uuid NOT NULL,
 catalog_id uuid NOT NULL,job_id uuid NOT NULL,command jsonb NOT NULL,
 PRIMARY KEY(tenant_id,workspace_id,actor_id,request_id),
 FOREIGN KEY(catalog_id,job_id) REFERENCES risk.jobs(catalog_id,id)
);
ALTER TABLE risk.option_fit_commands ENABLE ROW LEVEL SECURITY;
ALTER TABLE risk.option_fit_commands FORCE ROW LEVEL SECURITY;
GRANT SELECT,INSERT ON risk.option_fit_commands TO openetrm_security_owner;
CREATE TRIGGER immutable_job_input BEFORE UPDATE OR DELETE ON risk.option_fit_commands
 FOR EACH ROW EXECUTE FUNCTION market_data.guard_knowledge_receipt();

CREATE FUNCTION risk.recover_option_fit_command(catalog uuid,operation uuid,command jsonb) RETURNS jsonb
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog AS $$
DECLARE prior jsonb;job risk.jobs;recorded risk.option_fit_commands;
BEGIN
 prior=risk.vol_surface_fit_replay(catalog,operation);
 IF prior IS NULL THEN RETURN NULL;END IF;
 SELECT * INTO job FROM risk.jobs WHERE id=(prior#>>'{summary,jobId}')::uuid;
 IF NOT risk.authorized(job) THEN RAISE EXCEPTION 'risk_job_denied' USING ERRCODE='42501';END IF;
 SELECT * INTO recorded FROM risk.option_fit_commands r
  WHERE(r.tenant_id,r.workspace_id,r.actor_id,r.request_id)=(job.tenant_id,job.workspace_id,job.actor_id,operation);
 IF NOT FOUND THEN RETURN NULL;END IF;
 IF recorded.command IS DISTINCT FROM command OR recorded.job_id IS DISTINCT FROM job.id
 THEN RAISE EXCEPTION 'risk_job_conflict';END IF;
 RETURN prior->'summary';
END$$;
CREATE FUNCTION risk.remember_option_fit_command(catalog uuid,operation uuid,command jsonb,job_id uuid) RETURNS void
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog AS $$
DECLARE prior jsonb;job risk.jobs;recorded risk.option_fit_commands;coordinates record;sensitivity jsonb;caller_clock jsonb;
BEGIN
 prior=risk.vol_surface_fit_replay(catalog,operation);
 IF prior IS NULL OR(prior#>>'{summary,jobId}')::uuid IS DISTINCT FROM job_id
  OR(command->>'requestId')::uuid IS DISTINCT FROM operation THEN RAISE EXCEPTION 'risk_job_conflict';END IF;
 SELECT * INTO STRICT job FROM risk.jobs WHERE id=job_id;
 IF NOT risk.authorized(job) THEN RAISE EXCEPTION 'risk_job_denied' USING ERRCODE='42501';END IF;
 sensitivity=job.request->'sensitivities';
 caller_clock=CASE WHEN sensitivity#>>'{clock,source}'='request' THEN sensitivity#>'{clock,rule}' ELSE 'null'::jsonb END;
 IF jsonb_typeof(command) IS DISTINCT FROM 'object'
  OR command-ARRAY['requestId','snapshotId','product','model','sensitivities','definitionRevisionId','surfaceDefinition','resolvedPrices','preparedContext']<>'{}'::jsonb
  OR(command->>'snapshotId')::uuid IS DISTINCT FROM(job.frame->>'id')::uuid
  OR command->>'product' IS DISTINCT FROM job.request#>>'{product,code}'
  OR command->>'model' IS DISTINCT FROM job.request->>'model'
  OR coalesce((command->>'definitionRevisionId')::uuid,job.revision_id) IS DISTINCT FROM job.revision_id
  OR command->'surfaceDefinition' IS DISTINCT FROM job.request->'surfaceDefinition'
  OR(command->'sensitivities')-ARRAY['clock','volatilityBump','volatilityBumpBasis'] IS DISTINCT FROM
     sensitivity-ARRAY['clock','volatilityBump','volatilityBumpBasis','resolvedPrices','volatilityStability']
  OR(command#>>'{sensitivities,volatilityBump}')::numeric IS DISTINCT FROM(sensitivity->>'volatilityBump')::numeric
  OR coalesce(command#>>'{sensitivities,volatilityBumpBasis}','absolute') IS DISTINCT FROM coalesce(sensitivity->>'volatilityBumpBasis','absolute')
  OR command#>'{sensitivities,clock}' IS DISTINCT FROM caller_clock
  OR command->'resolvedPrices' IS DISTINCT FROM sensitivity->'resolvedPrices'
 THEN RAISE EXCEPTION 'risk_job_conflict';END IF;
 IF sensitivity->>'policy'='option_sensitivities_configured_v1' THEN
  SELECT * INTO STRICT coordinates FROM security.knowledge_from_inputs(job.catalog_id,job.input_business_on,job.input_known_at,job.input_system_id,job.input_timeline);
  IF(command#>>'{preparedContext,contextId}')::uuid IS DISTINCT FROM job.context_id
   OR(command#>>'{preparedContext,effectiveOn}')::date IS DISTINCT FROM coordinates.effective_on
   OR(command#>>'{preparedContext,knownAt}')::timestamptz IS DISTINCT FROM coordinates.known_at
   OR(command#>>'{preparedContext,knownThrough}')::integer IS DISTINCT FROM coordinates.known_through
   OR(command->'preparedContext')-ARRAY['contextId','effectiveOn','knownAt','knownThrough']<>'{}'::jsonb
  THEN RAISE EXCEPTION 'risk_job_conflict';END IF;
 ELSIF command ? 'preparedContext' THEN RAISE EXCEPTION 'risk_job_conflict';END IF;
 INSERT INTO risk.option_fit_commands VALUES(job.tenant_id,job.workspace_id,job.actor_id,operation,catalog,job.id,command)
  ON CONFLICT DO NOTHING;
 SELECT * INTO STRICT recorded FROM risk.option_fit_commands r
  WHERE(r.tenant_id,r.workspace_id,r.actor_id,r.request_id)=(job.tenant_id,job.workspace_id,job.actor_id,operation);
 IF recorded.command IS DISTINCT FROM command OR recorded.job_id IS DISTINCT FROM job.id THEN RAISE EXCEPTION 'risk_job_conflict';END IF;
END$$;
ALTER FUNCTION risk.recover_option_fit_command(uuid,uuid,jsonb) OWNER TO openetrm_security_owner;
ALTER FUNCTION risk.remember_option_fit_command(uuid,uuid,jsonb,uuid) OWNER TO openetrm_security_owner;
REVOKE ALL ON FUNCTION risk.recover_option_fit_command(uuid,uuid,jsonb),risk.remember_option_fit_command(uuid,uuid,jsonb,uuid) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION risk.recover_option_fit_command(uuid,uuid,jsonb),risk.remember_option_fit_command(uuid,uuid,jsonb,uuid) TO openetrm_runtime;

CREATE TABLE risk.job_option_price_factors(
 job_id uuid NOT NULL REFERENCES risk.jobs(id),axis_id text NOT NULL,
 catalog_id uuid NOT NULL,definition_revision_id uuid NOT NULL,series_id uuid NOT NULL,
 amount numeric NOT NULL CHECK(amount>0),PRIMARY KEY(job_id,axis_id),
 UNIQUE(job_id,catalog_id,definition_revision_id,series_id),
 FOREIGN KEY(catalog_id,definition_revision_id,series_id) REFERENCES market_data.series(catalog_id,revision_id,id)
);
CREATE TABLE risk.job_option_price_settings(
 job_id uuid NOT NULL,axis_id text NOT NULL,catalog_id uuid NOT NULL,default_id uuid NOT NULL,
 PRIMARY KEY(job_id,axis_id,default_id),
 FOREIGN KEY(job_id,axis_id) REFERENCES risk.job_option_price_factors(job_id,axis_id),
 FOREIGN KEY(catalog_id,default_id) REFERENCES market_data.curve_shock_defaults(catalog_id,id)
);
ALTER TABLE risk.job_option_price_factors ENABLE ROW LEVEL SECURITY;
ALTER TABLE risk.job_option_price_factors FORCE ROW LEVEL SECURITY;
ALTER TABLE risk.job_option_price_settings ENABLE ROW LEVEL SECURITY;
ALTER TABLE risk.job_option_price_settings FORCE ROW LEVEL SECURITY;
GRANT SELECT,INSERT ON risk.job_option_price_factors,risk.job_option_price_settings TO openetrm_security_owner;
CREATE TRIGGER immutable_job_input BEFORE UPDATE OR DELETE ON risk.job_option_price_factors
 FOR EACH ROW EXECUTE FUNCTION market_data.guard_knowledge_receipt();
CREATE TRIGGER immutable_job_input BEFORE UPDATE OR DELETE ON risk.job_option_price_settings
 FOR EACH ROW EXECUTE FUNCTION market_data.guard_knowledge_receipt();

CREATE FUNCTION risk.retain_option_curve_risk_settings() RETURNS trigger
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog AS $$
DECLARE sensitivity jsonb;receipt jsonb;source jsonb;owner jsonb;canonical jsonb;supplied jsonb;
 target market_data.curve_shock_defaults;selected market_data.curve_shock_defaults;choice record;
 volatility market_data.vol_surface_shock_defaults;
BEGIN
 IF NEW.request->>'convention' IS DISTINCT FROM 'vol_surface_fit_v1' THEN RETURN NULL;END IF;
 sensitivity=NEW.request->'sensitivities';
 SELECT * INTO volatility FROM market_data.vol_surface_shock_defaults
  WHERE(catalog_id,id)=(NEW.catalog_id,(NEW.request#>>'{shockDefault,id}')::uuid);
 IF sensitivity ? 'volatilityStability' AND sensitivity->'volatilityStability'
  IS DISTINCT FROM market_data.vol_surface_shock_policy(volatility)->'stability'
 THEN RAISE EXCEPTION 'risk_settings_receipt';END IF;
 IF sensitivity->>'policy' IS DISTINCT FROM 'option_sensitivities_configured_v1' THEN
  IF sensitivity ?| ARRAY['resolvedPrices','priceSettings','agreement'] THEN RAISE EXCEPTION 'risk_settings_receipt';END IF;
  RETURN NULL;
 END IF;
 IF sensitivity->'bump' IS DISTINCT FROM 'null'::jsonb
  OR sensitivity#>>'{priceSettings,version}' IS DISTINCT FROM 'configured_curve_risk_v1'
  OR jsonb_typeof(sensitivity#>'{priceSettings,overrides}') IS DISTINCT FROM 'array'
  OR jsonb_typeof(sensitivity->'agreement') IS DISTINCT FROM 'object'
  OR jsonb_typeof(sensitivity->'resolvedPrices') IS DISTINCT FROM 'array'
  OR jsonb_array_length(sensitivity->'resolvedPrices')>4096
  OR sensitivity->'volatilityStability' IS DISTINCT FROM market_data.vol_surface_shock_policy(volatility)->'stability'
  OR(SELECT count(DISTINCT value->>'axisId') FROM jsonb_array_elements(sensitivity->'resolvedPrices'))<>jsonb_array_length(sensitivity->'resolvedPrices')
 THEN RAISE EXCEPTION 'risk_settings_receipt';END IF;
 FOR receipt IN SELECT value FROM jsonb_array_elements(sensitivity->'resolvedPrices') LOOP
  IF receipt->>'selection' IS NULL OR receipt->>'selection' NOT IN('configured','override')
   OR receipt->>'convention' IS DISTINCT FROM 'absolute_curve_coordinate_symmetric_v1'
   OR receipt#>>'{factor,coordinate}' IS DISTINCT FROM 'market_quote'
   OR receipt#>>'{factor,target,kind}' IS DISTINCT FROM 'contract'
   OR(receipt#>>'{quoteInput,use}')::integer IS DISTINCT FROM 1
   OR(receipt#>>'{quoteInput,series,revision,catalogId}')::uuid IS DISTINCT FROM NEW.catalog_id
   OR(receipt#>>'{quoteInput,series,revision,revisionId}')::uuid IS DISTINCT FROM NEW.revision_id
   OR jsonb_typeof(receipt->'owners') IS DISTINCT FROM 'array' OR jsonb_array_length(receipt->'owners')=0
   OR jsonb_typeof(receipt->'sources') IS DISTINCT FROM 'array'
   OR(receipt->>'selection'='configured') IS DISTINCT FROM(jsonb_array_length(receipt->'sources')>0)
  THEN RAISE EXCEPTION 'risk_settings_receipt';END IF;
  INSERT INTO risk.job_option_price_factors VALUES(NEW.id,receipt->>'axisId',NEW.catalog_id,NEW.revision_id,
   (receipt#>>'{quoteInput,series,id}')::uuid,(receipt->>'size')::numeric);
  canonical='[]';
  FOR owner IN SELECT value FROM jsonb_array_elements(receipt->'owners') LOOP
   target=market_data.curve_shock_target(NEW.catalog_id,owner,NEW.context_id,false);
   canonical=canonical||jsonb_build_array(market_data.curve_shock_owner(target));
  END LOOP;
  IF receipt->>'selection'='configured' THEN
   SELECT jsonb_agg(value->'owner') INTO supplied FROM jsonb_array_elements(receipt->'sources');
   IF NOT(canonical @> supplied AND supplied @> canonical) THEN RAISE EXCEPTION 'risk_settings_receipt';END IF;
  END IF;
  FOR source IN SELECT value FROM jsonb_array_elements(receipt->'sources') LOOP
   target=market_data.curve_shock_target(NEW.catalog_id,source->'owner',NEW.context_id,false);
   SELECT k.d,k.known_from INTO choice FROM market_data.known_curve_shock_defaults(NEW.catalog_id,NEW.context_id,target) k
    WHERE(k.d).effective_at IS NULL OR(k.d).effective_at<=NEW.valuation_at ORDER BY(k.d).revision DESC LIMIT 1;
   selected=choice.d;
   IF selected.id IS NULL OR selected.id IS DISTINCT FROM(source->>'id')::uuid
    OR selected.revision IS DISTINCT FROM(source->>'revision')::integer
    OR market_data.curve_shock_owner(selected) IS DISTINCT FROM source->'owner'
    OR market_data.curve_shock_policy(selected) IS DISTINCT FROM source->'default'
    OR selected.effective_at IS DISTINCT FROM(source->>'effectiveAt')::timestamptz
    OR choice.known_from IS DISTINCT FROM(source->>'knownAt')::timestamptz
   THEN RAISE EXCEPTION 'risk_settings_receipt';END IF;
   INSERT INTO risk.job_option_price_settings VALUES(NEW.id,receipt->>'axisId',NEW.catalog_id,selected.id);
  END LOOP;
 END LOOP;
 RETURN NULL;
END$$;
ALTER FUNCTION risk.retain_option_curve_risk_settings() OWNER TO openetrm_security_owner;
REVOKE ALL ON FUNCTION risk.retain_option_curve_risk_settings() FROM PUBLIC;
CREATE CONSTRAINT TRIGGER retained_option_curve_risk_settings AFTER INSERT ON risk.jobs
 DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION risk.retain_option_curve_risk_settings();

CREATE FUNCTION risk.read_option_curve_risk_settings(job_id uuid,token uuid) RETURNS jsonb
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog AS $$
DECLARE job risk.jobs;
BEGIN
 job=risk.owned_attempt(job_id,token,false,false);
 IF job.request->>'convention' IS DISTINCT FROM 'vol_surface_fit_v1'
  OR job.request#>>'{sensitivities,policy}' IS DISTINCT FROM 'option_sensitivities_configured_v1'
 THEN RAISE EXCEPTION 'risk_settings_receipt';END IF;
 RETURN job.request#>'{sensitivities,resolvedPrices}';
END$$;
ALTER FUNCTION risk.read_option_curve_risk_settings(uuid,uuid) OWNER TO openetrm_security_owner;
REVOKE ALL ON FUNCTION risk.read_option_curve_risk_settings(uuid,uuid) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION risk.read_option_curve_risk_settings(uuid,uuid) TO openetrm_risk_worker;

CREATE FUNCTION risk.require_option_settings_result(job risk.jobs,surface jsonb) RETURNS void
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog AS $$
DECLARE expected jsonb;sensitivity jsonb=surface->'sensitivities';requested jsonb=job.request->'sensitivities';
BEGIN
 IF requested->>'policy' IS DISTINCT FROM 'option_sensitivities_configured_v1' THEN RETURN;END IF;
 SELECT coalesce(jsonb_agg(jsonb_build_object(
  'input',jsonb_set(r.value->'quoteInput','{use}','"variable"'::jsonb),
  'selection',r.value->'selection','size',r.value->'size','unit',r.value->'unit',
  'tradingTick',r.value->'tradingTick','modelPriceStep',r.value->'modelPriceStep',
  'owners',r.value->'owners','sources',r.value->'sources','stability',r.value->'stability') ORDER BY r.ordinal),'[]')
 INTO expected FROM jsonb_array_elements(requested->'resolvedPrices') WITH ORDINALITY r(value,ordinal);
 IF sensitivity->>'policy' IS DISTINCT FROM requested->>'policy'
  OR sensitivity->'ticks' IS DISTINCT FROM 'null'::jsonb OR sensitivity->'priceSteps' IS DISTINCT FROM 'null'::jsonb
  OR sensitivity->'priceSettings' IS DISTINCT FROM expected
  OR sensitivity->'volatilityStability' IS DISTINCT FROM requested->'volatilityStability'
  OR sensitivity->>'absoluteTolerance' IS DISTINCT FROM requested#>>'{agreement,absoluteTolerance}'
  OR sensitivity->>'deltaRelativeTolerance' IS DISTINCT FROM requested#>>'{agreement,deltaRelativeTolerance}'
  OR sensitivity->>'gammaRelativeTolerance' IS DISTINCT FROM requested#>>'{agreement,gammaRelativeTolerance}'
 THEN RAISE EXCEPTION 'risk_settings_receipt';END IF;
END$$;
ALTER FUNCTION risk.require_option_settings_result(risk.jobs,jsonb) OWNER TO openetrm_security_owner;
REVOKE ALL ON FUNCTION risk.require_option_settings_result(risk.jobs,jsonb) FROM PUBLIC;
DO $$DECLARE body text;needle text=' PERFORM risk.read_vol_surface_fit_definition(job_id,token);';BEGIN
 SELECT pg_get_functiondef('risk.finish_vol_surface_fit(uuid,uuid,uuid[],jsonb,text,jsonb)'::regprocedure) INTO body;
 IF position(needle IN body)=0 THEN RAISE EXCEPTION 'option_settings_upgrade: missing fitted-definition fence';END IF;
 EXECUTE replace(body,needle,needle||E'\n PERFORM risk.require_option_settings_result(job,surface);');
 body=pg_get_functiondef('risk.submit_vol_surface_fit(uuid,uuid,uuid,uuid,timestamptz,jsonb,jsonb)'::regprocedure);
 needle='AND j.valuation_at=submit_vol_surface_fit.valuation_at AND j.frame-''contextId''=submit_vol_surface_fit.frame-''contextId''';
 IF position(needle IN body)=0 THEN RAISE EXCEPTION 'option_settings_upgrade: missing fit deduplication identity';END IF;
 EXECUTE replace(body,needle,needle||E'\n  AND(submit_vol_surface_fit.request#>>''{sensitivities,policy}'' IS DISTINCT FROM ''option_sensitivities_configured_v1'' OR j.context_id=context)');
END$$;
COMMIT;
