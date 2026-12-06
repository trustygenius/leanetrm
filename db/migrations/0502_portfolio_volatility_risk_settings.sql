-- Typed source-policy custody for configured and explicitly overridden portfolio
-- volatility axes. Legacy numeric requests and retained results are unchanged.
BEGIN;
SELECT 1 FROM security.epoch FOR UPDATE;
CREATE TABLE risk.job_volatility_risk_settings(
 catalog_id uuid NOT NULL,job_id uuid NOT NULL,axis_id text NOT NULL,
 curve_default_id uuid,surface_default_id uuid,
 PRIMARY KEY(job_id,axis_id),
 FOREIGN KEY(catalog_id,job_id) REFERENCES risk.jobs(catalog_id,id),
 FOREIGN KEY(catalog_id,curve_default_id) REFERENCES market_data.curve_vol_shock_defaults(catalog_id,id),
 FOREIGN KEY(catalog_id,surface_default_id) REFERENCES market_data.vol_surface_shock_defaults(catalog_id,id),
 CHECK(num_nonnulls(curve_default_id,surface_default_id)<=1)
);
ALTER TABLE risk.job_volatility_risk_settings ENABLE ROW LEVEL SECURITY;
ALTER TABLE risk.job_volatility_risk_settings FORCE ROW LEVEL SECURITY;
GRANT SELECT,INSERT ON risk.job_volatility_risk_settings TO openetrm_security_owner;
CREATE TRIGGER immutable_job_input BEFORE UPDATE OR DELETE ON risk.job_volatility_risk_settings
 FOR EACH ROW EXECUTE FUNCTION market_data.guard_knowledge_receipt();

CREATE FUNCTION risk.retain_volatility_risk_settings() RETURNS trigger
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog AS $$
DECLARE receipt jsonb;source jsonb;target jsonb;choice record;document jsonb;known timestamptz;
 curve market_data.curve_vol_shock_defaults;surface market_data.vol_surface_shock_defaults;owner market_data.vol_surface_shock_defaults;
BEGIN
 IF NOT NEW.frame ? 'volatilitySettings' THEN RETURN NULL;END IF;
 IF NEW.request->>'convention' IS DISTINCT FROM 'portfolio_instrument_repricing_v1'
  OR jsonb_typeof(NEW.frame->'volatilitySettings') IS DISTINCT FROM 'array'
  OR jsonb_array_length(NEW.frame->'volatilitySettings') NOT BETWEEN 1 AND 4096
 THEN RAISE EXCEPTION 'risk_settings_receipt';END IF;
 FOR receipt IN SELECT value FROM jsonb_array_elements(NEW.frame->'volatilitySettings') LOOP
  curve=NULL;surface=NULL;document=NULL;known=NULL;
  target=receipt#>'{bump,target}';
  IF receipt#>>'{requested,settings,version}' IS DISTINCT FROM 'configured_volatility_risk_v1'
   OR receipt#>>'{requested,settings,selection}' IS NULL
   OR receipt#>>'{requested,settings,selection}' NOT IN('configured','override')
   OR jsonb_typeof(receipt->'inputIds') IS DISTINCT FROM 'array'
   OR jsonb_array_length(receipt->'inputIds')=0
   OR(SELECT count(DISTINCT value::uuid) FROM jsonb_array_elements_text(receipt->'inputIds'))<>jsonb_array_length(receipt->'inputIds')
   OR(receipt->'requested')-ARRAY['settings','size','target'] IS DISTINCT FROM(receipt->'bump')-ARRAY['size','target']
   OR(receipt#>'{requested,target}')-'slice' IS DISTINCT FROM target-'slice'
   OR(receipt#>>'{requested,target,slice,expiryAt}')::timestamptz IS DISTINCT FROM(target#>>'{slice,expiryAt}')::timestamptz
   OR receipt#>>'{requested,target,slice,underlyingCode}' IS DISTINCT FROM target#>>'{slice,underlyingCode}'
   OR(SELECT count(*) FROM(
     SELECT value FROM jsonb_array_elements(coalesce(NULLIF(NEW.request->'volatilityBumps','null'::jsonb),'[]'))
     UNION ALL SELECT value->'volatilityBump' FROM jsonb_array_elements(coalesce(NEW.request#>'{joint,derivatives,axes}','[]'))
    ) b WHERE b.value=receipt->'bump')<>1
  THEN RAISE EXCEPTION 'risk_settings_receipt';END IF;
  IF receipt#>>'{requested,settings,selection}'='override' THEN
   IF(receipt#>>'{requested,size}')::numeric IS DISTINCT FROM(receipt#>>'{bump,size}')::numeric
    OR receipt->'curveSource' IS DISTINCT FROM 'null'::jsonb OR receipt->'surfaceSource' IS DISTINCT FROM 'null'::jsonb
    OR receipt->'stability' IS DISTINCT FROM 'null'::jsonb THEN RAISE EXCEPTION 'risk_settings_receipt';END IF;
  ELSE
   IF receipt#>>'{requested,size}' IS DISTINCT FROM '' OR receipt#>'{bump,parameter}' IS NOT NULL
   THEN RAISE EXCEPTION 'risk_settings_receipt';END IF;
   IF target->>'kind'='curve_vol' THEN
    source=receipt->'curveSource';
    IF receipt->'surfaceSource' IS DISTINCT FROM 'null'::jsonb THEN RAISE EXCEPTION 'risk_settings_receipt';END IF;
    SELECT k.d,k.known_from INTO choice FROM market_data.known_curve_vol_shock_defaults(NEW.catalog_id,NEW.context_id,
     (target->>'definitionRevisionId')::uuid,target->>'curve') k
     WHERE(k.d).effective_at IS NULL OR(k.d).effective_at<=NEW.valuation_at ORDER BY(k.d).revision DESC LIMIT 1;
    curve=choice.d;known=choice.known_from;
    IF curve.id IS NULL THEN RAISE EXCEPTION 'risk_settings_receipt';END IF;
    document=market_data.curve_vol_shock_document(curve,known);
   ELSE
    source=receipt->'surfaceSource';
    IF receipt->'curveSource' IS DISTINCT FROM 'null'::jsonb THEN RAISE EXCEPTION 'risk_settings_receipt';END IF;
    SELECT NEW.catalog_id,v.definition_id,v.definition_version INTO owner.catalog_id,owner.definition_id,owner.definition_version
     FROM risk.job_vol_surfaces v WHERE(v.catalog_id,v.job_id,v.definition_revision_id,v.reference_catalog_id,v.reference_revision_id,v.product_code)=
     (NEW.catalog_id,NEW.id,(target->>'definitionRevisionId')::uuid,(target#>>'{product,referenceCatalogId}')::uuid,
      (target#>>'{product,referenceRevisionId}')::uuid,target#>>'{product,code}');
    IF NOT FOUND THEN RAISE EXCEPTION 'risk_settings_receipt';END IF;
    SELECT k.d,k.known_from INTO choice FROM market_data.known_vol_surface_shock_defaults(NEW.catalog_id,NEW.context_id,owner) k
     WHERE(k.d).effective_at IS NULL OR(k.d).effective_at<=NEW.valuation_at ORDER BY(k.d).revision DESC LIMIT 1;
    surface=choice.d;known=choice.known_from;
    IF surface.id IS NULL THEN RAISE EXCEPTION 'risk_settings_receipt';END IF;
    document=market_data.vol_surface_shock_document(surface,known);
   END IF;
   IF source-ARRAY['knownAt','effectiveAt'] IS DISTINCT FROM document-ARRAY['knownAt','effectiveAt']
    OR(source->>'knownAt')::timestamptz IS DISTINCT FROM known
    OR(source->>'effectiveAt')::timestamptz IS DISTINCT FROM(document->>'effectiveAt')::timestamptz
    OR receipt#>>'{bump,basis}' IS DISTINCT FROM document#>>'{default,basis}'
    OR(receipt#>>'{bump,size}')::numeric IS DISTINCT FROM(document#>>'{default,amount}')::numeric
    OR receipt->'stability' IS DISTINCT FROM coalesce(document#>'{default,stability}','null'::jsonb)
   THEN RAISE EXCEPTION 'risk_settings_receipt';END IF;
  END IF;
  INSERT INTO risk.job_volatility_risk_settings VALUES(NEW.catalog_id,NEW.id,receipt->>'axisId',curve.id,surface.id);
 END LOOP;
 RETURN NULL;
END$$;
ALTER FUNCTION risk.retain_volatility_risk_settings() OWNER TO openetrm_security_owner;
REVOKE ALL ON FUNCTION risk.retain_volatility_risk_settings() FROM PUBLIC;
CREATE CONSTRAINT TRIGGER retained_volatility_risk_settings AFTER INSERT ON risk.jobs
 DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION risk.retain_volatility_risk_settings();

CREATE FUNCTION risk.read_job_volatility_risk_settings(job_id uuid,token uuid) RETURNS jsonb
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog AS $$
DECLARE job risk.jobs;
BEGIN
 job=risk.owned_attempt(job_id,token,false,false);
 IF NOT job.frame ? 'volatilitySettings' THEN RAISE EXCEPTION 'risk_settings_receipt';END IF;
 RETURN job.frame->'volatilitySettings';
END$$;
ALTER FUNCTION risk.read_job_volatility_risk_settings(uuid,uuid) OWNER TO openetrm_security_owner;
REVOKE ALL ON FUNCTION risk.read_job_volatility_risk_settings(uuid,uuid) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION risk.read_job_volatility_risk_settings(uuid,uuid) TO openetrm_risk_worker;
COMMIT;
