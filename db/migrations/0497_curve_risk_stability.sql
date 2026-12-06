-- Optional relative tolerances belong to the same immutable policy revision as
-- sizing. Absolute tolerances retain their calculation/result-unit ownership.
BEGIN;
SELECT 1 FROM security.epoch FOR UPDATE;
ALTER TABLE market_data.curve_shock_defaults ADD COLUMN first_relative numeric,
 ADD COLUMN second_relative numeric,
 ADD CONSTRAINT curve_shock_stability CHECK((first_relative IS NULL AND second_relative IS NULL)
  OR(first_relative IS NOT NULL AND second_relative IS NOT NULL AND first_relative>=0 AND second_relative>=0
   AND first_relative<1e24 AND second_relative<1e24 AND scale(first_relative)<=18 AND scale(second_relative)<=18));
CREATE FUNCTION market_data.risk_stability(stability jsonb) RETURNS numeric[]
LANGUAGE plpgsql IMMUTABLE SET search_path=pg_catalog AS $$
BEGIN
 IF stability IS NULL THEN RETURN NULL;END IF;
 IF trading.rec_keys(stability,ARRAY['first','second']) IS NOT TRUE
  OR jsonb_typeof(stability->'first') IS DISTINCT FROM 'string' OR jsonb_typeof(stability->'second') IS DISTINCT FROM 'string'
  OR stability->>'first' !~ '^(0|[1-9][0-9]{0,23})(\.[0-9]{1,18})?$'
  OR stability->>'second' !~ '^(0|[1-9][0-9]{0,23})(\.[0-9]{1,18})?$'
 THEN RAISE EXCEPTION 'curve_shock_default_input';END IF;
 RETURN ARRAY[(stability->>'first')::numeric,(stability->>'second')::numeric];
END$$;
ALTER FUNCTION market_data.risk_stability(jsonb) OWNER TO openetrm_security_owner;
REVOKE ALL ON FUNCTION market_data.risk_stability(jsonb) FROM PUBLIC;
CREATE OR REPLACE FUNCTION market_data.curve_shock_policy(d market_data.curve_shock_defaults) RETURNS jsonb
LANGUAGE sql IMMUTABLE SET search_path=pg_catalog AS $$
 SELECT jsonb_build_object('basis',d.basis,'amount',trim_scale(d.amount)::text,'ticks',d.ticks)||CASE WHEN d.price_steps IS NULL THEN '{}'::jsonb ELSE jsonb_build_object('priceSteps',d.price_steps) END||CASE WHEN d.first_relative IS NULL THEN '{}'::jsonb ELSE jsonb_build_object('stability',jsonb_build_object('first',trim_scale(d.first_relative)::text,'second',trim_scale(d.second_relative)::text)) END
$$;

CREATE OR REPLACE FUNCTION market_data.curve_shock_stated(d market_data.curve_shock_defaults,policy jsonb) RETURNS market_data.curve_shock_defaults
LANGUAGE plpgsql IMMUTABLE SET search_path=pg_catalog AS $$
BEGIN
 IF trading.rec_keys(policy-'stability',CASE WHEN policy->>'basis'='model_price_steps' THEN ARRAY['basis','amount','ticks','priceSteps'] ELSE ARRAY['basis','amount','ticks'] END) IS NOT TRUE OR jsonb_typeof(policy->'basis') IS DISTINCT FROM 'string'
  OR jsonb_typeof(policy->'amount') NOT IN('string','null') OR jsonb_typeof(policy->'ticks') NOT IN('number','null')
  OR policy->>'amount' IS NOT NULL AND policy->>'amount' !~ '^(0|[1-9][0-9]{0,23})(\.[0-9]{1,18})?$'
  OR policy->>'ticks' IS NOT NULL AND policy->>'ticks' !~ '^[1-9][0-9]{0,3}$'
 THEN RAISE EXCEPTION 'curve_shock_default_input';END IF;
 d.basis=policy->>'basis';d.amount=(policy->>'amount')::numeric;d.ticks=(policy->>'ticks')::integer;
 d.price_steps=(policy->>'priceSteps')::integer;
 d.first_relative=(market_data.risk_stability(policy->'stability'))[1];
 d.second_relative=(market_data.risk_stability(policy->'stability'))[2];
 IF (d.basis='absolute' AND d.amount>0 AND mod(d.amount*1000000000000000000,2)=0 AND d.amount*2<1e24 AND d.ticks IS NULL AND d.price_steps IS NULL
   OR d.basis='trading_ticks' AND d.amount IS NULL AND d.ticks BETWEEN 1 AND 1000 AND d.owner_kind<>'custom_curve' AND d.price_steps IS NULL
   OR d.basis='model_price_steps' AND d.amount IS NULL AND d.ticks BETWEEN 1 AND 1000 AND d.price_steps IN(2,4) AND jsonb_typeof(policy->'priceSteps')='number' AND policy->>'priceSteps' IN('2','4') AND d.owner_kind<>'custom_curve') IS NOT TRUE
 THEN RAISE EXCEPTION 'curve_shock_default_input';END IF;
 RETURN d;
EXCEPTION WHEN invalid_text_representation OR numeric_value_out_of_range THEN RAISE EXCEPTION 'curve_shock_default_input';
END$$;

CREATE OR REPLACE FUNCTION market_data.append_curve_shock_default(d market_data.curve_shock_defaults,expected integer,actor uuid,request uuid,reason text)
RETURNS jsonb LANGUAGE plpgsql VOLATILE SET search_path=pg_catalog SET TimeZone='UTC' AS $$
DECLARE head market_data.curve_shock_defaults;matching market_data.curve_shock_defaults;
BEGIN
 SELECT * INTO head FROM market_data.curve_shock_defaults v WHERE v.catalog_id=d.catalog_id
  AND v.owner_key=market_data.curve_shock_owner_key(d) ORDER BY v.revision DESC LIMIT 1;
 SELECT * INTO matching FROM market_data.curve_shock_defaults v WHERE v.catalog_id=d.catalog_id
  AND v.owner_key=market_data.curve_shock_owner_key(d) AND v.effective_at IS NOT DISTINCT FROM d.effective_at
  AND market_data.curve_shock_policy(v)=market_data.curve_shock_policy(d)
  ORDER BY v.revision LIMIT 1;
 IF matching.id IS NOT NULL THEN
  RETURN jsonb_build_object('id',matching.id,'owner',market_data.curve_shock_owner(matching),'revision',matching.revision,
   'effectiveAt',matching.effective_at,'default',market_data.curve_shock_policy(matching),'changed',false);
 END IF;
 IF coalesce(head.revision,0)<>expected THEN RAISE EXCEPTION 'curve_shock_default_stale';END IF;
 IF head.id IS NOT NULL AND head.effective_at IS NOT NULL AND(d.effective_at IS NULL OR d.effective_at<head.effective_at)
 THEN RAISE EXCEPTION 'curve_shock_default_time';END IF;
 d.id=gen_random_uuid();d.revision=coalesce(head.revision,0)+1;d.previous_id=head.id;d.actor_id=actor;d.request_id=request;d.reason=btrim(reason);
 SELECT coalesce(max(publication_order),0)+1 INTO d.publication_order FROM trading.publications WHERE catalog_id=d.catalog_id;
 INSERT INTO trading.publications VALUES(d.catalog_id,d.publication_order,pg_current_xact_id());
 INSERT INTO market_data.curve_shock_defaults(catalog_id,id,owner_kind,revision_id,curve_code,definition_id,definition_version,custom_curve_id,
  custom_curve_version,revision,previous_id,basis,amount,ticks,price_steps,effective_at,publication_order,actor_id,request_id,reason,first_relative,second_relative)
 VALUES(d.catalog_id,d.id,d.owner_kind,d.revision_id,d.curve_code,d.definition_id,d.definition_version,d.custom_curve_id,
  d.custom_curve_version,d.revision,d.previous_id,d.basis,d.amount,d.ticks,d.price_steps,d.effective_at,d.publication_order,d.actor_id,d.request_id,d.reason,d.first_relative,d.second_relative);
 RETURN jsonb_build_object('id',d.id,'owner',market_data.curve_shock_owner(d),'revision',d.revision,
  'effectiveAt',d.effective_at,'default',market_data.curve_shock_policy(d),'changed',true);
END$$;

COMMIT;
