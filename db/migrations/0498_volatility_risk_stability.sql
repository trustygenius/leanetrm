-- Relative stability policies retain the exact volatility-family revision.
BEGIN;
SELECT 1 FROM security.epoch FOR UPDATE;
ALTER TABLE market_data.vol_surface_shock_defaults ADD COLUMN first_relative numeric,
 ADD COLUMN second_relative numeric,
 ADD CONSTRAINT vol_surface_shock_stability CHECK((first_relative IS NULL AND second_relative IS NULL)
  OR(first_relative IS NOT NULL AND second_relative IS NOT NULL AND first_relative>=0 AND second_relative>=0
   AND first_relative<1e24 AND second_relative<1e24 AND scale(first_relative)<=18 AND scale(second_relative)<=18));
CREATE OR REPLACE FUNCTION market_data.vol_surface_shock_policy(d market_data.vol_surface_shock_defaults) RETURNS jsonb
LANGUAGE sql IMMUTABLE SET search_path=pg_catalog AS $$
 SELECT jsonb_build_object('basis',d.basis,'amount',trim_scale(d.amount)::text)||CASE WHEN d.first_relative IS NULL THEN '{}'::jsonb ELSE jsonb_build_object('stability',jsonb_build_object('first',trim_scale(d.first_relative)::text,'second',trim_scale(d.second_relative)::text)) END
$$;
CREATE OR REPLACE FUNCTION market_data.vol_surface_shock_stated(d market_data.vol_surface_shock_defaults,policy jsonb) RETURNS market_data.vol_surface_shock_defaults
LANGUAGE plpgsql IMMUTABLE SET search_path=pg_catalog AS $$
BEGIN
 IF trading.rec_keys(policy-'stability',ARRAY['basis','amount']) IS NOT TRUE
  OR jsonb_typeof(policy->'basis') IS DISTINCT FROM 'string'
  OR jsonb_typeof(policy->'amount') IS DISTINCT FROM 'string'
  OR policy->>'amount' !~ '^(0|[1-9][0-9]{0,23})(\.[0-9]{1,18})?$'
 THEN RAISE EXCEPTION 'vol_surface_shock_default_input'; END IF;
 d.basis=policy->>'basis';
 d.amount=(policy->>'amount')::numeric;
 IF ((d.basis='absolute' AND d.amount>0 AND d.amount<1 OR d.basis='relative' AND d.amount>0 AND d.amount<0.5)
  AND mod(d.amount*1000000000000000000,2)=0) IS NOT TRUE
 THEN RAISE EXCEPTION 'vol_surface_shock_default_input'; END IF;
 d.first_relative=(market_data.risk_stability(policy->'stability'))[1];
 d.second_relative=(market_data.risk_stability(policy->'stability'))[2];
 RETURN d;
EXCEPTION WHEN invalid_text_representation OR numeric_value_out_of_range THEN
 RAISE EXCEPTION 'vol_surface_shock_default_input';
END$$;
CREATE OR REPLACE FUNCTION market_data.append_vol_surface_shock_default(d market_data.vol_surface_shock_defaults,expected integer,actor uuid,request uuid,reason text)
RETURNS jsonb LANGUAGE plpgsql VOLATILE SET search_path=pg_catalog SET TimeZone='UTC' AS $$
DECLARE head market_data.vol_surface_shock_defaults;matching market_data.vol_surface_shock_defaults;
BEGIN
 SELECT * INTO head FROM market_data.vol_surface_shock_defaults v
  WHERE(v.catalog_id,v.definition_id,v.definition_version)=(d.catalog_id,d.definition_id,d.definition_version)
  ORDER BY v.revision DESC LIMIT 1;
 SELECT * INTO matching FROM market_data.vol_surface_shock_defaults v
  WHERE(v.catalog_id,v.definition_id,v.definition_version)=(d.catalog_id,d.definition_id,d.definition_version)
   AND v.effective_at IS NOT DISTINCT FROM d.effective_at
   AND market_data.vol_surface_shock_policy(v)=market_data.vol_surface_shock_policy(d)
  ORDER BY v.revision LIMIT 1;
 IF matching.id IS NOT NULL THEN
  RETURN jsonb_build_object('id',matching.id,'owner',market_data.vol_surface_shock_owner(matching),'revision',matching.revision,
   'effectiveAt',matching.effective_at,'default',market_data.vol_surface_shock_policy(matching),'changed',false);
 END IF;
 IF coalesce(head.revision,0)<>expected THEN RAISE EXCEPTION 'vol_surface_shock_default_stale'; END IF;
 IF head.id IS NOT NULL AND head.effective_at IS NOT NULL AND(d.effective_at IS NULL OR d.effective_at<head.effective_at)
 THEN RAISE EXCEPTION 'vol_surface_shock_default_time'; END IF;
 d.id=gen_random_uuid();d.revision=coalesce(head.revision,0)+1;d.previous_id=head.id;
 d.actor_id=actor;d.request_id=request;d.reason=btrim(reason);
 SELECT coalesce(max(publication_order),0)+1 INTO d.publication_order FROM trading.publications WHERE catalog_id=d.catalog_id;
 INSERT INTO trading.publications VALUES(d.catalog_id,d.publication_order,pg_current_xact_id());
 INSERT INTO market_data.vol_surface_shock_defaults(
  catalog_id,id,definition_id,definition_version,revision,previous_id,basis,amount,effective_at,publication_order,actor_id,request_id,reason,first_relative,second_relative)
 VALUES(d.catalog_id,d.id,d.definition_id,d.definition_version,d.revision,d.previous_id,d.basis,d.amount,d.effective_at,
  d.publication_order,d.actor_id,d.request_id,d.reason,d.first_relative,d.second_relative);
 RETURN jsonb_build_object('id',d.id,'owner',market_data.vol_surface_shock_owner(d),'revision',d.revision,
  'effectiveAt',d.effective_at,'default',market_data.vol_surface_shock_policy(d),'changed',true);
END$$;
ALTER TABLE market_data.curve_vol_shock_defaults ADD COLUMN first_relative numeric,
 ADD COLUMN second_relative numeric,
 ADD CONSTRAINT curve_vol_shock_stability CHECK((first_relative IS NULL AND second_relative IS NULL)
  OR(first_relative IS NOT NULL AND second_relative IS NOT NULL AND first_relative>=0 AND second_relative>=0
   AND first_relative<1e24 AND second_relative<1e24 AND scale(first_relative)<=18 AND scale(second_relative)<=18));
CREATE OR REPLACE FUNCTION market_data.curve_vol_shock_policy(d market_data.curve_vol_shock_defaults) RETURNS jsonb
LANGUAGE sql IMMUTABLE SET search_path=pg_catalog AS $$
 SELECT jsonb_build_object('basis',d.basis,'amount',trim_scale(d.amount)::text)||CASE WHEN d.first_relative IS NULL THEN '{}'::jsonb ELSE jsonb_build_object('stability',jsonb_build_object('first',trim_scale(d.first_relative)::text,'second',trim_scale(d.second_relative)::text)) END;
$$;
CREATE OR REPLACE FUNCTION market_data.curve_vol_shock_stated(d market_data.curve_vol_shock_defaults,policy jsonb)
RETURNS market_data.curve_vol_shock_defaults
LANGUAGE plpgsql IMMUTABLE SET search_path=pg_catalog AS $$
BEGIN
 IF trading.rec_keys(policy-'stability',ARRAY['basis','amount']) IS NOT TRUE
  OR jsonb_typeof(policy->'basis') IS DISTINCT FROM 'string'
  OR jsonb_typeof(policy->'amount') IS DISTINCT FROM 'string'
  OR policy->>'amount' !~ '^(0|[1-9][0-9]{0,23})(\.[0-9]{1,18})?$'
 THEN RAISE EXCEPTION 'curve_vol_shock_default_input'; END IF;
 d.basis=policy->>'basis';
 d.amount=(policy->>'amount')::numeric;
 IF ((d.basis='absolute' AND d.amount>0 AND d.amount<1 OR d.basis='relative' AND d.amount>0 AND d.amount<0.5)
  AND mod(d.amount*1000000000000000000,2)=0) IS NOT TRUE
 THEN RAISE EXCEPTION 'curve_vol_shock_default_input'; END IF;
 d.first_relative=(market_data.risk_stability(policy->'stability'))[1];
 d.second_relative=(market_data.risk_stability(policy->'stability'))[2];
 RETURN d;
EXCEPTION WHEN invalid_text_representation OR numeric_value_out_of_range THEN
 RAISE EXCEPTION 'curve_vol_shock_default_input';
END$$;
CREATE OR REPLACE FUNCTION market_data.append_curve_vol_shock_default(d market_data.curve_vol_shock_defaults,expected integer,actor uuid,request uuid,reason text)
RETURNS jsonb LANGUAGE plpgsql VOLATILE SET search_path=pg_catalog SET TimeZone='UTC' AS $$
DECLARE head market_data.curve_vol_shock_defaults; matched market_data.curve_vol_shock_defaults;
BEGIN
 -- A repeated fact returns its original revision even when a later correction is the head.
 SELECT * INTO matched FROM market_data.curve_vol_shock_defaults v
  WHERE(v.catalog_id,v.definition_revision_id,v.curve_code)=(d.catalog_id,d.definition_revision_id,d.curve_code)
   AND v.effective_at IS NOT DISTINCT FROM d.effective_at
   AND market_data.curve_vol_shock_policy(v)=market_data.curve_vol_shock_policy(d)
  ORDER BY v.revision LIMIT 1;
 IF matched.id IS NOT NULL THEN
  RETURN jsonb_build_object(
   'id',matched.id,
   'owner',market_data.curve_vol_owner_json(matched.catalog_id,matched.definition_revision_id,matched.curve_code),
   'revision',matched.revision,'effectiveAt',matched.effective_at,
   'default',market_data.curve_vol_shock_policy(matched),'changed',false);
 END IF;
 SELECT * INTO head FROM market_data.curve_vol_shock_defaults v
  WHERE(v.catalog_id,v.definition_revision_id,v.curve_code)=(d.catalog_id,d.definition_revision_id,d.curve_code)
  ORDER BY v.revision DESC LIMIT 1;
 IF coalesce(head.revision,0)<>expected THEN RAISE EXCEPTION 'curve_vol_shock_default_stale'; END IF;
 IF head.id IS NOT NULL AND head.effective_at IS NOT NULL AND(d.effective_at IS NULL OR d.effective_at<head.effective_at)
 THEN RAISE EXCEPTION 'curve_vol_shock_default_time'; END IF;
 d.id=gen_random_uuid();d.revision=coalesce(head.revision,0)+1;d.previous_id=head.id;
 d.actor_id=actor;d.request_id=request;d.reason=btrim(reason);
 SELECT coalesce(max(publication_order),0)+1 INTO d.publication_order FROM trading.publications WHERE catalog_id=d.catalog_id;
 INSERT INTO trading.publications VALUES(d.catalog_id,d.publication_order,pg_current_xact_id());
 INSERT INTO market_data.curve_vol_shock_defaults(
  catalog_id,id,definition_revision_id,curve_code,revision,previous_id,basis,amount,effective_at,publication_order,actor_id,request_id,reason,first_relative,second_relative)
 VALUES(d.catalog_id,d.id,d.definition_revision_id,d.curve_code,d.revision,d.previous_id,d.basis,d.amount,d.effective_at,
  d.publication_order,d.actor_id,d.request_id,d.reason,d.first_relative,d.second_relative);
 RETURN jsonb_build_object(
  'id',d.id,
  'owner',market_data.curve_vol_owner_json(d.catalog_id,d.definition_revision_id,d.curve_code),
  'revision',d.revision,'effectiveAt',d.effective_at,
  'default',market_data.curve_vol_shock_policy(d),'changed',true);
END$$;
COMMIT;
