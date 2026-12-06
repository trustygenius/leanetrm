-- A generated close retains risk sizing in the same transaction as its marks.
-- Its report replays that receipt across the publication/read phase boundary.
BEGIN;
SELECT 1 FROM security.epoch FOR UPDATE;
CREATE TABLE automation.pilot_risk_settings(
 run_id uuid PRIMARY KEY REFERENCES automation.runs(id),catalog_id uuid NOT NULL,
 context_id uuid NOT NULL,valuation_at timestamptz NOT NULL,receipts jsonb NOT NULL
);
CREATE TABLE automation.pilot_risk_setting_sources(
 run_id uuid NOT NULL REFERENCES automation.pilot_risk_settings(run_id),axis_id text NOT NULL,
 catalog_id uuid NOT NULL,default_id uuid NOT NULL,
 PRIMARY KEY(run_id,axis_id,default_id),
 FOREIGN KEY(catalog_id,default_id) REFERENCES market_data.curve_shock_defaults(catalog_id,id)
);
CREATE TABLE automation.pilot_risk_factors(
 run_id uuid NOT NULL REFERENCES automation.pilot_risk_settings(run_id),axis_id text NOT NULL,
 catalog_id uuid NOT NULL,definition_revision_id uuid NOT NULL,series_id uuid NOT NULL,bump numeric NOT NULL CHECK(bump>0),
 PRIMARY KEY(run_id,axis_id),UNIQUE(run_id,series_id),
 FOREIGN KEY(catalog_id,definition_revision_id,series_id) REFERENCES market_data.series(catalog_id,revision_id,id)
);
ALTER TABLE automation.pilot_risk_settings ENABLE ROW LEVEL SECURITY;
ALTER TABLE automation.pilot_risk_settings FORCE ROW LEVEL SECURITY;
ALTER TABLE automation.pilot_risk_setting_sources ENABLE ROW LEVEL SECURITY;
ALTER TABLE automation.pilot_risk_setting_sources FORCE ROW LEVEL SECURITY;
ALTER TABLE automation.pilot_risk_factors ENABLE ROW LEVEL SECURITY;
ALTER TABLE automation.pilot_risk_factors FORCE ROW LEVEL SECURITY;
GRANT SELECT,INSERT ON automation.pilot_risk_settings,automation.pilot_risk_setting_sources,automation.pilot_risk_factors TO openetrm_security_owner;
CREATE TRIGGER immutable_pilot_settings BEFORE UPDATE OR DELETE ON automation.pilot_risk_settings
 FOR EACH ROW EXECUTE FUNCTION market_data.guard_knowledge_receipt();
CREATE TRIGGER immutable_pilot_settings_source BEFORE UPDATE OR DELETE ON automation.pilot_risk_setting_sources
 FOR EACH ROW EXECUTE FUNCTION market_data.guard_knowledge_receipt();
CREATE TRIGGER immutable_pilot_risk_factor BEFORE UPDATE OR DELETE ON automation.pilot_risk_factors
 FOR EACH ROW EXECUTE FUNCTION market_data.guard_knowledge_receipt();

CREATE FUNCTION automation.retain_pilot_risk_settings(settings jsonb) RETURNS void
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog AS $$
DECLARE r automation.runs;j automation.jobs;p automation.pilot_close_profiles;q security.request_contexts;
 prior automation.pilot_risk_settings;receipt jsonb;source jsonb;owner jsonb;canonical jsonb;supplied jsonb;
 target market_data.curve_shock_defaults;selected market_data.curve_shock_defaults;choice record;coordinates security.operation_read_coordinates;
BEGIN
 r=automation.lock_pilot_run();
 SELECT * INTO j FROM automation.jobs WHERE id=r.job_id;
 SELECT * INTO p FROM automation.pilot_close_profiles WHERE(id,version)=(j.pilot_profile_id,j.pilot_profile_version);
 IF j.operation IS DISTINCT FROM 'generated_pilot_close_v1' OR p.valuation_policy->>'bumpBasis' IS DISTINCT FROM 'curve_default'
 THEN RAISE EXCEPTION 'risk_settings_receipt';END IF;
 SELECT * INTO q FROM security.request_contexts WHERE backend_pid=pg_backend_pid() AND transaction_id=pg_current_xact_id_if_assigned() AND runtime_login=session_user;
 PERFORM security.require_bound_market_context(p.catalog_id,q.market_context_id,r.due_at);
 coordinates=automation.occurrence_read_inputs();
 IF(coordinates.catalog_id,coordinates.id) IS DISTINCT FROM(p.catalog_id,q.market_context_id)
 THEN RAISE EXCEPTION 'risk_settings_receipt';END IF;
 SELECT * INTO prior FROM automation.pilot_risk_settings WHERE run_id=r.id;
 IF FOUND THEN
  IF(prior.context_id,prior.valuation_at,prior.receipts) IS DISTINCT FROM(q.market_context_id,r.due_at,settings)
  THEN RAISE EXCEPTION 'risk_settings_receipt';END IF;
  RETURN;
 END IF;
 IF EXISTS(SELECT 1 FROM market_data.market_closes WHERE run_id=r.id)
  OR jsonb_typeof(settings) IS DISTINCT FROM 'array' OR jsonb_array_length(settings)>4096
  OR(SELECT count(DISTINCT value->>'axisId') FROM jsonb_array_elements(settings))<>jsonb_array_length(settings)
 THEN RAISE EXCEPTION 'risk_settings_receipt';END IF;
 INSERT INTO automation.pilot_risk_settings VALUES(r.id,p.catalog_id,q.market_context_id,r.due_at,settings);
 FOR receipt IN SELECT value FROM jsonb_array_elements(settings) LOOP
  IF receipt->>'selection' IS DISTINCT FROM 'configured'
   OR receipt->>'convention' IS DISTINCT FROM 'absolute_curve_coordinate_symmetric_v1'
   OR jsonb_typeof(receipt->'owners') IS DISTINCT FROM 'array' OR jsonb_array_length(receipt->'owners')=0
   OR jsonb_typeof(receipt->'sources') IS DISTINCT FROM 'array' OR jsonb_array_length(receipt->'sources')=0
   OR(receipt->>'size')::numeric<=0
   OR(receipt#>>'{quoteInput,series,revision,catalogId}')::uuid IS DISTINCT FROM p.catalog_id
   OR(receipt#>>'{quoteInput,series,revision,revisionId}')::uuid IS DISTINCT FROM p.definition_revision_id
  THEN RAISE EXCEPTION 'risk_settings_receipt';END IF;
  INSERT INTO automation.pilot_risk_factors VALUES(r.id,receipt->>'axisId',p.catalog_id,p.definition_revision_id,
   (receipt#>>'{quoteInput,series,id}')::uuid,(receipt->>'size')::numeric);
  canonical='[]';
  FOR owner IN SELECT value FROM jsonb_array_elements(receipt->'owners') LOOP
   target=market_data.curve_shock_target(p.catalog_id,owner,q.market_context_id,false);
   canonical=canonical||jsonb_build_array(market_data.curve_shock_owner(target));
  END LOOP;
  SELECT jsonb_agg(value->'owner') INTO supplied FROM jsonb_array_elements(receipt->'sources');
  IF NOT(canonical @> supplied AND supplied @> canonical) THEN RAISE EXCEPTION 'risk_settings_receipt';END IF;
  FOR source IN SELECT value FROM jsonb_array_elements(receipt->'sources') LOOP
   target=market_data.curve_shock_target(p.catalog_id,source->'owner',q.market_context_id,false);
   SELECT k.d,k.known_from INTO choice FROM market_data.known_curve_shock_defaults(p.catalog_id,q.market_context_id,target) k
    WHERE(k.d).effective_at IS NULL OR(k.d).effective_at<=r.due_at ORDER BY(k.d).revision DESC LIMIT 1;
   selected=choice.d;
   IF selected.id IS NULL OR selected.id IS DISTINCT FROM(source->>'id')::uuid
    OR selected.revision IS DISTINCT FROM(source->>'revision')::integer
    OR market_data.curve_shock_owner(selected) IS DISTINCT FROM source->'owner'
    OR market_data.curve_shock_policy(selected) IS DISTINCT FROM source->'default'
    OR selected.effective_at IS DISTINCT FROM(source->>'effectiveAt')::timestamptz
    OR choice.known_from IS DISTINCT FROM(source->>'knownAt')::timestamptz
   THEN RAISE EXCEPTION 'risk_settings_receipt';END IF;
   INSERT INTO automation.pilot_risk_setting_sources VALUES(r.id,receipt->>'axisId',p.catalog_id,selected.id);
  END LOOP;
 END LOOP;
END$$;
CREATE FUNCTION automation.pilot_risk_settings_receipt() RETURNS jsonb
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog AS $$
DECLARE r automation.runs;receipt jsonb;
BEGIN
 r=automation.lock_pilot_run();
 SELECT s.receipts INTO receipt FROM automation.pilot_risk_settings s
 JOIN market_data.market_closes c ON(c.run_id,c.catalog_id,c.preflight_context_id)=(s.run_id,s.catalog_id,s.context_id)
 WHERE s.run_id=r.id AND security.market_close_visible(c.catalog_id,c.id);
 IF receipt IS NULL THEN RAISE EXCEPTION 'risk_settings_receipt';END IF;
 RETURN receipt;
END$$;
ALTER FUNCTION automation.retain_pilot_risk_settings(jsonb) OWNER TO openetrm_security_owner;
ALTER FUNCTION automation.pilot_risk_settings_receipt() OWNER TO openetrm_security_owner;
REVOKE ALL ON FUNCTION automation.retain_pilot_risk_settings(jsonb),automation.pilot_risk_settings_receipt() FROM PUBLIC;
GRANT EXECUTE ON FUNCTION automation.retain_pilot_risk_settings(jsonb),automation.pilot_risk_settings_receipt() TO openetrm_runtime;

CREATE FUNCTION automation.require_pilot_settings_report(run uuid,payload jsonb) RETURNS void
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog AS $$
DECLARE settings jsonb;
BEGIN
 SELECT receipts INTO settings FROM automation.pilot_risk_settings WHERE run_id=run;
 IF settings IS NULL THEN
  IF payload ? 'priceSettings' THEN RAISE EXCEPTION 'risk_settings_receipt';END IF;
  RETURN;
 END IF;
 IF payload->'priceSettings' IS DISTINCT FROM settings
  OR jsonb_array_length(payload->'factors')<>jsonb_array_length(settings)
  OR EXISTS(
   SELECT 1 FROM(SELECT * FROM automation.pilot_risk_factors WHERE run_id=run) s
   FULL JOIN jsonb_to_recordset(payload->'factors') f(series uuid,bump numeric) ON f.series=s.series_id
   WHERE s.series_id IS NULL OR f.series IS NULL OR s.bump IS DISTINCT FROM f.bump)
 THEN RAISE EXCEPTION 'risk_settings_receipt';END IF;
END$$;
ALTER FUNCTION automation.require_pilot_settings_report(uuid,jsonb) OWNER TO openetrm_security_owner;
REVOKE ALL ON FUNCTION automation.require_pilot_settings_report(uuid,jsonb) FROM PUBLIC;

-- Preserve the complete current profile constraint while admitting the new
-- explicit null-tick policy. Existing profiles and commands remain unchanged.
DO $$
DECLARE c record;old_expression text;counted integer=0;definition text;needle text;
BEGIN
 FOR c IN SELECT conname,pg_get_expr(conbin,conrelid) expression FROM pg_constraint
  WHERE conrelid='automation.pilot_close_profiles'::regclass AND contype='c' AND pg_get_expr(conbin,conrelid) LIKE '%valuation_policy%' LOOP
  counted=counted+1;old_expression=c.expression;
  EXECUTE format('ALTER TABLE automation.pilot_close_profiles DROP CONSTRAINT %I',c.conname);
  EXECUTE format('ALTER TABLE automation.pilot_close_profiles ADD CONSTRAINT %I CHECK((%s) OR
   (valuation_policy->>''bumpBasis''=''curve_default'' AND valuation_policy->''bumpTicks''=''null''::jsonb AND (%s)))',
   c.conname,old_expression,replace(old_expression,'valuation_policy','jsonb_set(valuation_policy,''{bumpTicks}'',''1''::jsonb)'));
 END LOOP;
 IF counted<>1 THEN RAISE EXCEPTION 'pilot risk policy predecessor differs';END IF;
 definition=pg_get_functiondef('automation.publish_pilot_close(jsonb,jsonb,jsonb)'::regprocedure);
 needle='SELECT * INTO p FROM automation.pilot_close_profiles WHERE(id,version)=(j.pilot_profile_id,j.pilot_profile_version);';
 IF position(needle IN definition)=0 THEN RAISE EXCEPTION 'pilot publication predecessor differs';END IF;
 definition=replace(definition,needle,needle||E'\n IF p.valuation_policy->>''bumpBasis''=''curve_default'' AND NOT EXISTS(SELECT 1 FROM automation.pilot_risk_settings s WHERE s.run_id=r.id) THEN RAISE EXCEPTION ''risk_settings_receipt'';END IF;');
 EXECUTE definition;
 definition=pg_get_functiondef('automation.publish_pilot_report_pre_renewal(uuid,jsonb)'::regprocedure);
 needle='digest=encode(sha256(convert_to(payload::text,''UTF8'')),''hex'');';
 IF position(needle IN definition)=0 THEN RAISE EXCEPTION 'pilot report predecessor differs';END IF;
 definition=replace(definition,needle,'PERFORM automation.require_pilot_settings_report(expected_run,payload);'||E'\n '||needle);
 EXECUTE definition;
 definition=pg_get_functiondef('automation.read_pilot_report(uuid,uuid)'::regprocedure);
 needle='RETURN result;';
 IF position(needle IN definition)=0 THEN RAISE EXCEPTION 'pilot read predecessor differs';END IF;
 definition=replace(definition,needle,'IF EXISTS(SELECT 1 FROM automation.pilot_risk_settings WHERE run_id=report) THEN
  result=result||jsonb_build_object(''priceSettings'',(SELECT receipts FROM automation.pilot_risk_settings WHERE run_id=report));
 END IF; RETURN result;');
 EXECUTE definition;
END$$;
COMMIT;
