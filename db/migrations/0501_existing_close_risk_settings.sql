-- Existing-close admission owns the exact curve settings used by its worker.
-- Earlier profiles retain their original numeric-only contract.
BEGIN;
SELECT 1 FROM security.epoch FOR UPDATE;
CREATE TABLE automation.close_risk_settings(
 profile_id uuid PRIMARY KEY REFERENCES automation.close_risk_profiles(id),receipts jsonb NOT NULL
);
CREATE TABLE automation.close_risk_setting_sources(
 profile_id uuid NOT NULL REFERENCES automation.close_risk_settings(profile_id),series_id uuid NOT NULL,
 catalog_id uuid NOT NULL,default_id uuid NOT NULL,
 PRIMARY KEY(profile_id,series_id,default_id),
 FOREIGN KEY(profile_id,series_id) REFERENCES automation.close_risk_factors(profile_id,series_id),
 FOREIGN KEY(catalog_id,default_id) REFERENCES market_data.curve_shock_defaults(catalog_id,id)
);
ALTER TABLE automation.close_risk_settings ENABLE ROW LEVEL SECURITY;
ALTER TABLE automation.close_risk_settings FORCE ROW LEVEL SECURITY;
ALTER TABLE automation.close_risk_setting_sources ENABLE ROW LEVEL SECURITY;
ALTER TABLE automation.close_risk_setting_sources FORCE ROW LEVEL SECURITY;
GRANT SELECT,INSERT ON automation.close_risk_settings,automation.close_risk_setting_sources TO openetrm_security_owner;
CREATE TRIGGER immutable_close_risk_settings BEFORE UPDATE OR DELETE ON automation.close_risk_settings
 FOR EACH ROW EXECUTE FUNCTION market_data.guard_knowledge_receipt();
CREATE TRIGGER immutable_close_risk_setting_sources BEFORE UPDATE OR DELETE ON automation.close_risk_setting_sources
 FOR EACH ROW EXECUTE FUNCTION market_data.guard_knowledge_receipt();

CREATE FUNCTION automation.retain_close_risk_settings(profile uuid,factors jsonb) RETURNS void
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog AS $$
DECLARE p automation.close_risk_profiles;receipt jsonb;source jsonb;owner jsonb;canonical jsonb;supplied jsonb;
 target market_data.curve_shock_defaults;selected market_data.curve_shock_defaults;choice record;settings jsonb;series uuid;
BEGIN
 SELECT * INTO STRICT p FROM automation.close_risk_profiles WHERE id=profile;
 IF p.valuation_policy->>'bumpBasis' IS DISTINCT FROM 'curve_default' THEN
  IF EXISTS(SELECT 1 FROM jsonb_array_elements(factors) f WHERE f ? 'settings') THEN RAISE EXCEPTION 'risk_settings_receipt';END IF;
  RETURN;
 END IF;
 PERFORM security.require_bound_market_context(p.catalog_id,p.context_id,p.known_at);
 SELECT coalesce(jsonb_agg(value->'settings' ORDER BY(value->>'seriesId')::uuid),'[]') INTO settings FROM jsonb_array_elements(factors);
 IF jsonb_array_length(settings)<>(SELECT count(*) FROM automation.close_risk_factors WHERE profile_id=profile)
  OR(SELECT count(DISTINCT value->>'axisId') FROM jsonb_array_elements(settings))<>jsonb_array_length(settings)
 THEN RAISE EXCEPTION 'risk_settings_receipt';END IF;
 INSERT INTO automation.close_risk_settings VALUES(profile,settings);
 FOR receipt IN SELECT value FROM jsonb_array_elements(settings) LOOP
  series=(receipt#>>'{quoteInput,series,id}')::uuid;
  IF receipt->>'selection' IS DISTINCT FROM 'configured'
   OR receipt->>'convention' IS DISTINCT FROM 'absolute_curve_coordinate_symmetric_v1'
   OR jsonb_typeof(receipt->'owners') IS DISTINCT FROM 'array' OR jsonb_array_length(receipt->'owners')=0
   OR jsonb_typeof(receipt->'sources') IS DISTINCT FROM 'array' OR jsonb_array_length(receipt->'sources')=0
   OR(receipt#>>'{quoteInput,series,revision,catalogId}')::uuid IS DISTINCT FROM p.catalog_id
   OR(receipt#>>'{quoteInput,series,revision,revisionId}')::uuid IS DISTINCT FROM p.definition_revision_id
   OR NOT EXISTS(SELECT 1 FROM automation.close_risk_factors f WHERE(f.profile_id,f.series_id,f.bump)=(profile,series,(receipt->>'size')::numeric))
  THEN RAISE EXCEPTION 'risk_settings_receipt';END IF;
  canonical='[]';
  FOR owner IN SELECT value FROM jsonb_array_elements(receipt->'owners') LOOP
   target=market_data.curve_shock_target(p.catalog_id,owner,p.context_id,false);
   canonical=canonical||jsonb_build_array(market_data.curve_shock_owner(target));
  END LOOP;
  SELECT jsonb_agg(value->'owner') INTO supplied FROM jsonb_array_elements(receipt->'sources');
  IF NOT(canonical @> supplied AND supplied @> canonical) THEN RAISE EXCEPTION 'risk_settings_receipt';END IF;
  FOR source IN SELECT value FROM jsonb_array_elements(receipt->'sources') LOOP
   target=market_data.curve_shock_target(p.catalog_id,source->'owner',p.context_id,false);
   SELECT k.d,k.known_from INTO choice FROM market_data.known_curve_shock_defaults(p.catalog_id,p.context_id,target) k
    WHERE(k.d).effective_at IS NULL OR(k.d).effective_at<=p.known_at ORDER BY(k.d).revision DESC LIMIT 1;
   selected=choice.d;
   IF selected.id IS NULL OR selected.id IS DISTINCT FROM(source->>'id')::uuid
    OR selected.revision IS DISTINCT FROM(source->>'revision')::integer
    OR market_data.curve_shock_owner(selected) IS DISTINCT FROM source->'owner'
    OR market_data.curve_shock_policy(selected) IS DISTINCT FROM source->'default'
    OR selected.effective_at IS DISTINCT FROM(source->>'effectiveAt')::timestamptz
    OR choice.known_from IS DISTINCT FROM(source->>'knownAt')::timestamptz
   THEN RAISE EXCEPTION 'risk_settings_receipt';END IF;
   INSERT INTO automation.close_risk_setting_sources VALUES(profile,series,p.catalog_id,selected.id);
  END LOOP;
 END LOOP;
END$$;
ALTER FUNCTION automation.retain_close_risk_settings(uuid,jsonb) OWNER TO openetrm_security_owner;
REVOKE ALL ON FUNCTION automation.retain_close_risk_settings(uuid,jsonb) FROM PUBLIC;

CREATE OR REPLACE FUNCTION automation.require_pilot_settings_report(run uuid,payload jsonb) RETURNS void
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog AS $$
DECLARE settings jsonb;profile uuid;
BEGIN
 SELECT receipts INTO settings FROM automation.pilot_risk_settings WHERE run_id=run;
 IF settings IS NULL THEN
  SELECT j.close_risk_profile_id,s.receipts INTO profile,settings FROM automation.runs r
   JOIN automation.jobs j ON j.id=r.job_id JOIN automation.close_risk_settings s ON s.profile_id=j.close_risk_profile_id WHERE r.id=run;
 END IF;
 IF settings IS NULL THEN
  IF payload ? 'priceSettings' THEN RAISE EXCEPTION 'risk_settings_receipt';END IF;
  RETURN;
 END IF;
 IF payload->'priceSettings' IS DISTINCT FROM settings
  OR jsonb_array_length(payload->'factors') IS DISTINCT FROM jsonb_array_length(settings)
  OR EXISTS(
   SELECT 1 FROM(
    SELECT series_id,bump FROM automation.pilot_risk_factors WHERE run_id=run
    UNION ALL SELECT series_id,bump FROM automation.close_risk_factors WHERE profile_id=profile
   ) s FULL JOIN jsonb_to_recordset(payload->'factors') f(series uuid,bump numeric) ON f.series=s.series_id
   WHERE s.series_id IS NULL OR f.series IS NULL OR s.bump IS DISTINCT FROM f.bump)
 THEN RAISE EXCEPTION 'risk_settings_receipt';END IF;
END$$;

DO $$
DECLARE definition text;needle text;
BEGIN
 definition=pg_get_functiondef('automation.create_close_risk_job(jsonb,uuid,jsonb,bigint,bigint)'::regprocedure);
 needle='INSERT INTO automation.jobs SELECT(j).*;';
 IF position(needle IN definition)=0 OR position('INSERT INTO automation.close_risk_factors' IN definition)=0
 THEN RAISE EXCEPTION 'close risk admission predecessor differs';END IF;
 EXECUTE replace(definition,needle,'PERFORM automation.retain_close_risk_settings(p.id,factors);'||E'\n '||needle);
 definition=pg_get_functiondef('automation.close_risk_run_definition()'::regprocedure);
 needle='RETURN result;';
 IF position(needle IN definition)=0 THEN RAISE EXCEPTION 'close risk worker predecessor differs';END IF;
 EXECUTE replace(definition,needle,'RETURN result||coalesce((SELECT jsonb_build_object(''priceSettings'',s.receipts)
  FROM automation.jobs j JOIN automation.close_risk_settings s ON s.profile_id=j.close_risk_profile_id WHERE j.id=r.job_id),''{}''::jsonb);');
 definition=pg_get_functiondef('automation.read_pilot_report(uuid,uuid)'::regprocedure);
 needle='RETURN result;';
 IF position(needle IN definition)=0 THEN RAISE EXCEPTION 'close risk read predecessor differs';END IF;
 EXECUTE replace(definition,needle,'RETURN result||coalesce((SELECT jsonb_build_object(''priceSettings'',s.receipts)
  FROM automation.runs r JOIN automation.jobs j ON j.id=r.job_id
  JOIN automation.close_risk_settings s ON s.profile_id=j.close_risk_profile_id WHERE r.id=report),''{}''::jsonb);');
END$$;
COMMIT;
