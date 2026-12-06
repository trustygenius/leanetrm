-- New configured requests retain immutable policy references alongside their compiled
-- absolute bumps. Existing jobs and their payloads are not changed.
BEGIN;
SELECT 1 FROM security.epoch FOR UPDATE;

CREATE TABLE risk.job_curve_risk_settings(
 catalog_id uuid NOT NULL,job_id uuid NOT NULL,axis_id text NOT NULL,default_id uuid NOT NULL,
 PRIMARY KEY(job_id,axis_id,default_id),
 FOREIGN KEY(catalog_id,job_id) REFERENCES risk.jobs(catalog_id,id),
 FOREIGN KEY(job_id,axis_id) REFERENCES risk.job_scenario_axes(job_id,axis_id),
 FOREIGN KEY(catalog_id,default_id) REFERENCES market_data.curve_shock_defaults(catalog_id,id)
);
ALTER TABLE risk.job_curve_risk_settings ENABLE ROW LEVEL SECURITY;
ALTER TABLE risk.job_curve_risk_settings FORCE ROW LEVEL SECURITY;
GRANT SELECT,INSERT ON risk.job_curve_risk_settings TO openetrm_security_owner;
CREATE TRIGGER immutable_job_input BEFORE UPDATE OR DELETE ON risk.job_curve_risk_settings
 FOR EACH ROW EXECUTE FUNCTION market_data.guard_knowledge_receipt();

CREATE FUNCTION risk.retain_curve_risk_settings() RETURNS trigger
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog AS $$
DECLARE receipt jsonb;source jsonb;target market_data.curve_shock_defaults;selected market_data.curve_shock_defaults;known timestamptz;choice record;
 owner jsonb;canonical jsonb;supplied jsonb;
BEGIN
 IF NOT NEW.frame ? 'priceSettings' THEN RETURN NULL;END IF;
 IF jsonb_typeof(NEW.frame->'priceSettings') IS DISTINCT FROM 'array'
  OR jsonb_array_length(NEW.frame->'priceSettings') NOT BETWEEN 1 AND 4096
 THEN RAISE EXCEPTION 'risk_settings_receipt';END IF;
 FOR receipt IN SELECT value FROM jsonb_array_elements(NEW.frame->'priceSettings') LOOP
  IF NOT EXISTS(SELECT 1 FROM risk.job_scenario_axes a WHERE(a.job_id,a.axis_id,a.factor)=(NEW.id,receipt->>'axisId',jsonb_strip_nulls(receipt->'factor')))
   OR receipt->>'convention' IS DISTINCT FROM 'absolute_curve_coordinate_symmetric_v1'
   OR receipt->>'selection' NOT IN('configured','override') OR jsonb_typeof(receipt->'sources') IS DISTINCT FROM 'array'
   OR (receipt->>'selection'='configured') IS DISTINCT FROM(jsonb_array_length(receipt->'sources')>0)
  THEN RAISE EXCEPTION 'risk_settings_receipt';END IF;
  IF receipt->>'selection'='configured' THEN
   IF jsonb_typeof(receipt->'owners') IS DISTINCT FROM 'array' OR jsonb_array_length(receipt->'owners')=0
   THEN RAISE EXCEPTION 'risk_settings_receipt';END IF;
   canonical='[]';
   FOR owner IN SELECT value FROM jsonb_array_elements(receipt->'owners') LOOP
    target=market_data.curve_shock_target(NEW.catalog_id,owner,NEW.context_id,false);
    canonical=canonical||jsonb_build_array(market_data.curve_shock_owner(target));
   END LOOP;
   SELECT jsonb_agg(value->'owner') INTO supplied FROM jsonb_array_elements(receipt->'sources');
   IF NOT(canonical @> supplied AND supplied @> canonical) THEN RAISE EXCEPTION 'risk_settings_receipt';END IF;
  END IF;
  FOR source IN SELECT value FROM jsonb_array_elements(receipt->'sources') LOOP
   target=market_data.curve_shock_target(NEW.catalog_id,source->'owner',NEW.context_id,false);
   SELECT k.d,k.known_from INTO choice FROM market_data.known_curve_shock_defaults(NEW.catalog_id,NEW.context_id,target) k
    WHERE(k.d).effective_at IS NULL OR(k.d).effective_at<=NEW.valuation_at ORDER BY(k.d).revision DESC LIMIT 1;
   selected=choice.d;known=choice.known_from;
   IF selected.id IS NULL OR selected.id IS DISTINCT FROM(source->>'id')::uuid
    OR selected.revision IS DISTINCT FROM(source->>'revision')::integer
    OR market_data.curve_shock_owner(selected) IS DISTINCT FROM source->'owner'
    OR market_data.curve_shock_policy(selected) IS DISTINCT FROM source->'default'
    OR selected.effective_at IS DISTINCT FROM(source->>'effectiveAt')::timestamptz
    OR known IS DISTINCT FROM(source->>'knownAt')::timestamptz
   THEN RAISE EXCEPTION 'risk_settings_receipt';END IF;
   INSERT INTO risk.job_curve_risk_settings VALUES(NEW.catalog_id,NEW.id,receipt->>'axisId',selected.id);
  END LOOP;
 END LOOP;
 RETURN NULL;
END$$;
ALTER FUNCTION risk.retain_curve_risk_settings() OWNER TO openetrm_security_owner;
REVOKE ALL ON FUNCTION risk.retain_curve_risk_settings() FROM PUBLIC;
CREATE CONSTRAINT TRIGGER retained_curve_risk_settings AFTER INSERT ON risk.jobs
 DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION risk.retain_curve_risk_settings();

CREATE FUNCTION risk.read_job_curve_risk_settings(job_id uuid,token uuid) RETURNS jsonb
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog AS $$
DECLARE job risk.jobs;
BEGIN
 job=risk.owned_attempt(job_id,token,false,false);
 IF job.request->>'convention' IS DISTINCT FROM 'portfolio_instrument_repricing_v1' OR NOT job.frame ? 'priceSettings'
 THEN RAISE EXCEPTION 'risk_settings_receipt';END IF;
 -- owned_attempt rechecks the submitter's current authority and the retained source closure.
 RETURN job.frame->'priceSettings';
END$$;
ALTER FUNCTION risk.read_job_curve_risk_settings(uuid,uuid) OWNER TO openetrm_security_owner;
REVOKE ALL ON FUNCTION risk.read_job_curve_risk_settings(uuid,uuid) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION risk.read_job_curve_risk_settings(uuid,uuid) TO openetrm_risk_worker;
COMMIT;
