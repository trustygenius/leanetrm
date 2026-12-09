-- module: power
-- Extrinsic battery energy storage valuation policies (D512 Increment 8 Slice 8D / D579):
-- immutable revisable stochastic model and cycling-degradation selection per booked battery
-- operating right with zero silent defaults, D238 request-id and same-fact idempotency,
-- D375 commit-certified visibility, and risk-worker read admission. Existing pre-0542 booked
-- battery rights retain their static supplied-plan valuation unchanged unless a valuation
-- policy revision is explicitly recorded.
BEGIN;
SET LOCAL search_path=pg_catalog;
SET LOCAL lock_timeout='5s';
SELECT 1 FROM security.epoch WHERE id=true FOR UPDATE;
SELECT pg_advisory_xact_lock(730849102);

CREATE TABLE trading.battery_valuation_policies(
 catalog_id uuid NOT NULL,
 instrument_id uuid NOT NULL,
 revision integer NOT NULL CHECK(revision>0),
 id uuid NOT NULL,
 operation_id uuid NOT NULL,
 model text NOT NULL CHECK(model IN(
  'battery_supplied_plan_v1',
  'battery_1f_ou_lattice_dp_v1',
  'battery_2f_lsmc_v1',
  'battery_rolling_intrinsic_spread_v1')),
 parameters jsonb,
 reason text NOT NULL CHECK(length(btrim(reason)) BETWEEN 1 AND 500),
 actor_id uuid NOT NULL REFERENCES security.principals(id),
 publication_order integer NOT NULL,
 effective_at ref_data.instant NOT NULL,
 PRIMARY KEY(catalog_id,instrument_id,revision),
 UNIQUE(catalog_id,id),
 CHECK((model='battery_supplied_plan_v1')=(parameters IS NULL)),
 CHECK(parameters IS NULL OR jsonb_typeof(parameters)='object'),
 FOREIGN KEY(catalog_id,instrument_id) REFERENCES trading.power_operating_instruments(catalog_id,instrument_id),
 FOREIGN KEY(catalog_id,publication_order) REFERENCES trading.publications(catalog_id,publication_order)
);

CREATE TABLE trading.battery_valuation_policy_requests(
 catalog_id uuid NOT NULL,
 actor_id uuid NOT NULL REFERENCES security.principals(id),
 operation_id uuid NOT NULL,
 effective_at ref_data.instant NOT NULL,
 command jsonb NOT NULL,
 outcome jsonb NOT NULL,
 PRIMARY KEY(catalog_id,actor_id,operation_id),
 FOREIGN KEY(catalog_id) REFERENCES market_data.catalogs(id)
);

DO $$DECLARE t text;BEGIN
 FOREACH t IN ARRAY ARRAY['battery_valuation_policies','battery_valuation_policy_requests'] LOOP
  EXECUTE format('ALTER TABLE trading.%I OWNER TO openetrm_security_owner',t);
  EXECUTE format('REVOKE ALL ON TABLE trading.%I FROM PUBLIC, openetrm_runtime, openetrm_risk_worker',t);
  EXECUTE format('ALTER TABLE trading.%I ENABLE ROW LEVEL SECURITY',t);
  EXECUTE format('ALTER TABLE trading.%I FORCE ROW LEVEL SECURITY',t);
  EXECUTE format('CREATE POLICY internal_content ON trading.%I TO openetrm_security_owner USING(true) WITH CHECK(true)',t);
  EXECUTE format('CREATE TRIGGER immutable_record BEFORE UPDATE OR DELETE ON trading.%I FOR EACH ROW EXECUTE FUNCTION market_data.guard_knowledge_receipt()',t);
 END LOOP;
END$$;

-- Enforces both the operating booking scope (including risk.worker_read() for openetrm_risk_worker)
-- and the explicit ReadPhysical permission on every entry and exit boundary.
CREATE FUNCTION trading.battery_require_scope(catalog uuid,writing boolean) RETURNS uuid
 LANGUAGE plpgsql VOLATILE SET search_path=pg_catalog AS $$
DECLARE actor uuid;
BEGIN
 actor=security.operating_booking_scope(catalog,writing);
 IF NOT security.has_permission('ReadPhysical') THEN
  RAISE EXCEPTION 'operating_booking_denied' USING ERRCODE='42501';
 END IF;
 RETURN actor;
END$$;

CREATE FUNCTION trading.battery_valuation_policy_readable(h trading.power_operating_instruments) RETURNS boolean
 LANGUAGE sql STABLE SET search_path=pg_catalog AS $$
 SELECT security.has_permission('ReadPhysical') IS TRUE
  AND security.market_fact_visible(h.catalog_id,h.definition_revision_id,NULL) IS TRUE
  AND security.reference_access(h.reference_catalog_id,'ReadMarketData') IS TRUE
  AND security.reference_version_visible(h.reference_catalog_id,h.reference_revision_id) IS TRUE
$$;

CREATE FUNCTION trading.battery_valuation_policy_number(value text) RETURNS numeric
 LANGUAGE plpgsql IMMUTABLE SET search_path=pg_catalog AS $$
BEGIN
 IF value IS NULL OR length(value)>80 OR value !~ '^-?[0-9]+(\.[0-9]{1,18})?$' OR abs(value::numeric)>=1e24 THEN
  RAISE EXCEPTION 'battery_extrinsic_policy';
 END IF;
 RETURN trim_scale(value::numeric);
END$$;

-- Strict closed validation and canonicalization for explicit battery cycling degradation policies.
CREATE FUNCTION trading.battery_degradation_canonical(deg jsonb) RETURNS jsonb
 LANGUAGE plpgsql IMMUTABLE SET search_path=pg_catalog AS $$
DECLARE
 mode text;
 cost numeric;
 basis text;
 val_mode text;
BEGIN
 IF deg IS NULL OR jsonb_typeof(deg) IS DISTINCT FROM 'object' OR jsonb_typeof(deg->'mode') IS DISTINCT FROM 'string' THEN
  RAISE EXCEPTION 'battery_extrinsic_policy';
 END IF;
 mode=deg->>'mode';
 IF mode='none_v1' THEN
  IF physical.power_operating_keys(deg,ARRAY['mode']) IS NOT TRUE THEN
   RAISE EXCEPTION 'battery_extrinsic_policy';
  END IF;
  RETURN jsonb_build_object('mode','none_v1');
 ELSIF mode='linear_throughput_v1' THEN
  IF physical.power_operating_keys(deg,ARRAY['mode','costPerMwh','basis','valuationMode']) IS NOT TRUE
   OR jsonb_typeof(deg->'costPerMwh') IS DISTINCT FROM 'string'
   OR jsonb_typeof(deg->'basis') IS DISTINCT FROM 'string'
   OR jsonb_typeof(deg->'valuationMode') IS DISTINCT FROM 'string'
  THEN RAISE EXCEPTION 'battery_extrinsic_policy'; END IF;
  cost=trading.battery_valuation_policy_number(deg->>'costPerMwh');
  basis=deg->>'basis';
  val_mode=deg->>'valuationMode';
  IF cost<0 OR cost>10000
   OR basis NOT IN('grid_charge_plus_discharge','discharged_energy','full_cycle_equivalent')
   OR val_mode NOT IN('deduct_from_pv','dispatch_hurdle_only')
  THEN RAISE EXCEPTION 'battery_extrinsic_policy'; END IF;
  RETURN jsonb_build_object(
   'mode','linear_throughput_v1',
   'costPerMwh',trim_scale(cost)::text,
   'basis',basis,
   'valuationMode',val_mode);
 ELSE
  RAISE EXCEPTION 'battery_extrinsic_policy';
 END IF;
EXCEPTION WHEN invalid_text_representation OR numeric_value_out_of_range THEN
 RAISE EXCEPTION 'battery_extrinsic_policy';
END$$;

-- Strict closed validation and canonical decimal normalization for all four explicit battery valuation modes.
CREATE FUNCTION trading.battery_valuation_policy_canonical(model text,params jsonb) RETURNS jsonb
 LANGUAGE plpgsql IMMUTABLE SET search_path=pg_catalog AS $$
DECLARE
 alpha numeric;
 alpha_s numeric;
 alpha_l numeric;
 w_s numeric;
 w_l numeric;
 rho_sl numeric;
 decay numeric;
 soc_lv integer;
 tp_lv integer;
 paths integer;
 seed_val bigint;
 basis_ord integer;
 sp_model text;
 pairing text;
 canon_deg jsonb;
BEGIN
 IF model='battery_supplied_plan_v1' THEN
  IF params IS NOT NULL AND jsonb_typeof(params) IS DISTINCT FROM 'null' THEN
   RAISE EXCEPTION 'battery_extrinsic_policy';
  END IF;
  RETURN NULL;
 END IF;

 IF params IS NULL OR jsonb_typeof(params) IS DISTINCT FROM 'object' OR pg_column_size(params)>65536 THEN
  RAISE EXCEPTION 'battery_extrinsic_policy';
 END IF;

 IF model='battery_1f_ou_lattice_dp_v1' THEN
  IF physical.power_operating_keys(params,ARRAY['meanReversionRate','socLevels','throughputLevels','degradation']) IS NOT TRUE
   OR jsonb_typeof(params->'meanReversionRate') IS DISTINCT FROM 'string'
   OR jsonb_typeof(params->'socLevels') IS DISTINCT FROM 'number'
   OR jsonb_typeof(params->'throughputLevels') IS DISTINCT FROM 'number'
   OR params->>'socLevels' !~ '^[1-9][0-9]?$'
   OR params->>'throughputLevels' !~ '^[1-9][0-9]?$'
  THEN RAISE EXCEPTION 'battery_extrinsic_policy'; END IF;
  alpha=trading.battery_valuation_policy_number(params->>'meanReversionRate');
  soc_lv=(params->>'socLevels')::integer;
  tp_lv=(params->>'throughputLevels')::integer;
  canon_deg=trading.battery_degradation_canonical(params->'degradation');
  IF alpha<0 OR alpha>50 OR soc_lv NOT BETWEEN 5 AND 65 OR tp_lv NOT BETWEEN 1 AND 17 THEN
   RAISE EXCEPTION 'battery_extrinsic_policy';
  END IF;
  RETURN jsonb_build_object(
   'meanReversionRate',trim_scale(alpha)::text,
   'socLevels',soc_lv,
   'throughputLevels',tp_lv,
   'degradation',canon_deg);

 ELSIF model='battery_2f_lsmc_v1' THEN
  IF physical.power_operating_keys(params,ARRAY[
    'shortMeanReversionRate','longMeanReversionRate','shortFactorWeight','longFactorWeight',
    'shortLongCorrelation','socLevels','throughputLevels','pathCount','seed','basisOrder','degradation']) IS NOT TRUE
   OR jsonb_typeof(params->'shortMeanReversionRate') IS DISTINCT FROM 'string'
   OR jsonb_typeof(params->'longMeanReversionRate') IS DISTINCT FROM 'string'
   OR jsonb_typeof(params->'shortFactorWeight') IS DISTINCT FROM 'string'
   OR jsonb_typeof(params->'longFactorWeight') IS DISTINCT FROM 'string'
   OR jsonb_typeof(params->'shortLongCorrelation') IS DISTINCT FROM 'string'
   OR jsonb_typeof(params->'socLevels') IS DISTINCT FROM 'number'
   OR jsonb_typeof(params->'throughputLevels') IS DISTINCT FROM 'number'
   OR jsonb_typeof(params->'pathCount') IS DISTINCT FROM 'number'
   OR jsonb_typeof(params->'seed') IS DISTINCT FROM 'number'
   OR jsonb_typeof(params->'basisOrder') IS DISTINCT FROM 'number'
   OR params->>'socLevels' !~ '^[1-9][0-9]?$'
   OR params->>'throughputLevels' !~ '^[1-9][0-9]?$'
   OR params->>'pathCount' !~ '^[1-9][0-9]{0,5}$'
   OR params->>'seed' !~ '^-?(0|[1-9][0-9]{0,18})$'
   OR params->>'basisOrder' !~ '^[12]$'
  THEN RAISE EXCEPTION 'battery_extrinsic_policy'; END IF;
  alpha_s=trading.battery_valuation_policy_number(params->>'shortMeanReversionRate');
  alpha_l=trading.battery_valuation_policy_number(params->>'longMeanReversionRate');
  w_s=trading.battery_valuation_policy_number(params->>'shortFactorWeight');
  w_l=trading.battery_valuation_policy_number(params->>'longFactorWeight');
  rho_sl=trading.battery_valuation_policy_number(params->>'shortLongCorrelation');
  soc_lv=(params->>'socLevels')::integer;
  tp_lv=(params->>'throughputLevels')::integer;
  paths=(params->>'pathCount')::integer;
  seed_val=(params->>'seed')::bigint;
  basis_ord=(params->>'basisOrder')::integer;
  canon_deg=trading.battery_degradation_canonical(params->'degradation');
  IF alpha_s<0 OR alpha_s>50 OR alpha_l<0 OR alpha_l>50 OR alpha_s<alpha_l
   OR w_s<0 OR w_s>10 OR w_l<0 OR w_l>10 OR (w_s=0 AND w_l=0)
   OR rho_sl<-1 OR rho_sl>1
   OR (alpha_s=alpha_l AND w_s=w_l AND rho_sl=-1)
   OR soc_lv NOT BETWEEN 5 AND 65 OR tp_lv NOT BETWEEN 1 AND 17
   OR paths<64 OR paths>16384 OR (paths%2)<>0
   OR seed_val<-9007199254740991 OR seed_val>9007199254740991
   OR basis_ord NOT IN(1,2)
  THEN RAISE EXCEPTION 'battery_extrinsic_policy'; END IF;
  RETURN jsonb_build_object(
   'shortMeanReversionRate',trim_scale(alpha_s)::text,
   'longMeanReversionRate',trim_scale(alpha_l)::text,
   'shortFactorWeight',trim_scale(w_s)::text,
   'longFactorWeight',trim_scale(w_l)::text,
   'shortLongCorrelation',trim_scale(rho_sl)::text,
   'socLevels',soc_lv,
   'throughputLevels',tp_lv,
   'pathCount',paths,
   'seed',seed_val,
   'basisOrder',basis_ord,
   'degradation',canon_deg);

 ELSIF model='battery_rolling_intrinsic_spread_v1' THEN
  IF physical.power_operating_keys(params,ARRAY[
    'socLevels','throughputLevels','spreadOptionModel','correlationDecayRatePerHour','basketPairingPolicy','degradation']) IS NOT TRUE
   OR jsonb_typeof(params->'socLevels') IS DISTINCT FROM 'number'
   OR jsonb_typeof(params->'throughputLevels') IS DISTINCT FROM 'number'
   OR jsonb_typeof(params->'spreadOptionModel') IS DISTINCT FROM 'string'
   OR jsonb_typeof(params->'correlationDecayRatePerHour') IS DISTINCT FROM 'string'
   OR jsonb_typeof(params->'basketPairingPolicy') IS DISTINCT FROM 'string'
   OR params->>'socLevels' !~ '^[1-9][0-9]?$'
   OR params->>'throughputLevels' !~ '^[1-9][0-9]?$'
  THEN RAISE EXCEPTION 'battery_extrinsic_policy'; END IF;
  soc_lv=(params->>'socLevels')::integer;
  tp_lv=(params->>'throughputLevels')::integer;
  sp_model=params->>'spreadOptionModel';
  decay=trading.battery_valuation_policy_number(params->>'correlationDecayRatePerHour');
  pairing=params->>'basketPairingPolicy';
  canon_deg=trading.battery_degradation_canonical(params->'degradation');
  IF soc_lv NOT BETWEEN 5 AND 65 OR tp_lv NOT BETWEEN 1 AND 17
   OR sp_model NOT IN('bachelier_normal_v1','kirk_lognormal_v1')
   OR decay<0 OR decay>10
   OR pairing IS DISTINCT FROM 'intraday_greedy_envelope_v1'
  THEN RAISE EXCEPTION 'battery_extrinsic_policy'; END IF;
  RETURN jsonb_build_object(
   'socLevels',soc_lv,
   'throughputLevels',tp_lv,
   'spreadOptionModel',sp_model,
   'correlationDecayRatePerHour',trim_scale(decay)::text,
   'basketPairingPolicy',pairing,
   'degradation',canon_deg);
 ELSE
  RAISE EXCEPTION 'battery_extrinsic_policy';
 END IF;
EXCEPTION WHEN invalid_text_representation OR numeric_value_out_of_range OR datetime_field_overflow THEN
 RAISE EXCEPTION 'battery_extrinsic_policy';
END$$;

CREATE FUNCTION security.battery_valuation_policy_status(catalog uuid,operation uuid) RETURNS jsonb
 LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog SET TimeZone='UTC' AS $$
DECLARE actor uuid; result jsonb;
BEGIN
 actor=trading.battery_require_scope(catalog,false);
 IF operation IS NULL OR operation='00000000-0000-0000-0000-000000000000'::uuid THEN
  RAISE EXCEPTION 'battery_extrinsic_input';
 END IF;
 SELECT r.outcome INTO result FROM trading.battery_valuation_policy_requests r
  WHERE(r.catalog_id,r.actor_id,r.operation_id)=(catalog,actor,operation);
 PERFORM trading.battery_require_scope(catalog,false);
 RETURN result;
END$$;

CREATE FUNCTION security.battery_valuation_policy_replay(catalog uuid,body jsonb,effective timestamptz) RETURNS jsonb
 LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog SET TimeZone='UTC' AS $$
DECLARE actor uuid; operation uuid; r trading.battery_valuation_policy_requests;
BEGIN
 actor=trading.battery_require_scope(catalog,false);
 IF effective IS NULL OR NOT isfinite(effective)
  OR body IS NULL OR jsonb_typeof(body) IS DISTINCT FROM 'object' OR jsonb_typeof(body->'operationId') IS DISTINCT FROM 'string'
 THEN
  RAISE EXCEPTION 'battery_extrinsic_input';
 END IF;
 operation=(body->>'operationId')::uuid;
 IF operation='00000000-0000-0000-0000-000000000000'::uuid THEN
  RAISE EXCEPTION 'battery_extrinsic_input';
 END IF;
 SELECT * INTO r FROM trading.battery_valuation_policy_requests
  WHERE(catalog_id,actor_id,operation_id)=(catalog,actor,operation);
 IF NOT FOUND THEN
  PERFORM trading.battery_require_scope(catalog,false);
  RETURN NULL;
 END IF;
 IF r.command IS DISTINCT FROM body OR r.effective_at IS DISTINCT FROM effective THEN
  RAISE EXCEPTION 'battery_request_conflict';
 END IF;
 PERFORM trading.battery_require_scope(catalog,false);
 RETURN r.outcome;
EXCEPTION WHEN invalid_text_representation THEN
 RAISE EXCEPTION 'battery_extrinsic_input';
END$$;

CREATE FUNCTION security.record_battery_valuation_policy(catalog uuid,body jsonb,effective timestamptz) RETURNS jsonb
 LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog SET TimeZone='UTC' AS $$
DECLARE
 actor uuid;
 operation uuid;
 trade uuid;
 instrument uuid;
 model text;
 canonical_params jsonb;
 prior trading.battery_valuation_policy_requests;
 head trading.battery_valuation_policies;
 held trading.power_operating_instruments;
 facility_kind text;
 publication integer;
 policy_id uuid;
 outcome jsonb;
BEGIN
 actor=trading.battery_require_scope(catalog,true);
 IF effective IS NULL OR NOT isfinite(effective) OR effective>clock_timestamp() OR pg_column_size(body)>131072
  OR physical.power_operating_keys(body,ARRAY['operationId','convention','tradeId','expectedRevision','reason','model','parameters']) IS NOT TRUE
  OR jsonb_typeof(body->'operationId') IS DISTINCT FROM 'string'
  OR jsonb_typeof(body->'convention') IS DISTINCT FROM 'string'
  OR jsonb_typeof(body->'tradeId') IS DISTINCT FROM 'string'
  OR jsonb_typeof(body->'expectedRevision') IS DISTINCT FROM 'number'
  OR jsonb_typeof(body->'reason') IS DISTINCT FROM 'string'
  OR jsonb_typeof(body->'model') IS DISTINCT FROM 'string'
  OR jsonb_typeof(body->'parameters') NOT IN('null','object')
  OR body->>'convention' IS DISTINCT FROM 'battery_valuation_policy_v1'
  OR body->>'expectedRevision' !~ '^(0|[1-9][0-9]{0,8})$'
  OR nullif(btrim(body->>'reason'),'') IS NULL OR length(btrim(body->>'reason'))>500
 THEN RAISE EXCEPTION 'battery_extrinsic_input'; END IF;

 operation=(body->>'operationId')::uuid;
 trade=(body->>'tradeId')::uuid;
 model=body->>'model';
 IF '00000000-0000-0000-0000-000000000000'::uuid IN(operation,trade) THEN
  RAISE EXCEPTION 'battery_extrinsic_input';
 END IF;
 canonical_params=trading.battery_valuation_policy_canonical(model,
  CASE WHEN jsonb_typeof(body->'parameters')='null' THEN NULL ELSE body->'parameters' END);

 PERFORM pg_advisory_xact_lock(730849102);
 PERFORM trading.battery_require_scope(catalog,true);

 SELECT * INTO prior FROM trading.battery_valuation_policy_requests
  WHERE(catalog_id,actor_id,operation_id)=(catalog,actor,operation);
 IF FOUND THEN
  IF prior.command IS DISTINCT FROM body OR prior.effective_at IS DISTINCT FROM effective THEN
   RAISE EXCEPTION 'battery_request_conflict';
  END IF;
  PERFORM trading.battery_require_scope(catalog,true);
  RETURN prior.outcome;
 END IF;

 SELECT h.* INTO held
  FROM trading.operating_trade_revisions r
  JOIN trading.books b ON(b.catalog_id,b.id)=(r.catalog_id,r.book_id)
  JOIN trading.portfolios pt ON(pt.catalog_id,pt.id)=(b.catalog_id,b.portfolio_id)
  JOIN trading.power_operating_instruments h ON(h.catalog_id,h.instrument_id)=(r.catalog_id,r.instrument_id)
  WHERE(r.catalog_id,r.trade_id)=(catalog,trade)
   AND r.effective_at<=effective AND b.effective_at<=effective AND pt.effective_at<=effective
  ORDER BY r.revision DESC LIMIT 1;
 IF held.instrument_id IS NULL OR trading.battery_valuation_policy_readable(held) IS NOT TRUE THEN
  RAISE EXCEPTION 'operating_position_unavailable' USING ERRCODE='42501';
 END IF;
 SELECT f.kind INTO facility_kind FROM physical.power_operating_facility_versions f
  WHERE(f.catalog_id,f.facility_id,f.version)=(held.catalog_id,held.facility_id,held.facility_version);
 IF facility_kind IS DISTINCT FROM 'battery' THEN
  RAISE EXCEPTION 'battery_extrinsic_kind';
 END IF;
 instrument=held.instrument_id;

 IF held.delivery_from<=effective THEN
  RAISE EXCEPTION 'operating_delivery_lifecycle';
 END IF;

 -- Identical (model, canonical parameters, effective_at) on the active head is a D238 no-op;
 -- reverting A -> B -> A supersedes B and appends a new revision under expectedRevision optimistic locking.
 SELECT * INTO head FROM trading.battery_valuation_policies p
  WHERE(p.catalog_id,p.instrument_id)=(catalog,instrument) ORDER BY p.revision DESC LIMIT 1;
 IF head.id IS NOT NULL
  AND head.model=model
  AND head.parameters IS NOT DISTINCT FROM canonical_params
  AND head.effective_at=effective
 THEN
  outcome=jsonb_build_object('operationId',operation,'tradeId',trade,'policyId',head.id,'revision',head.revision,'model',head.model,'changed',false);
 ELSE
  IF coalesce(head.revision,0)<>(body->>'expectedRevision')::integer THEN
   RAISE EXCEPTION 'battery_policy_stale';
  END IF;
  IF head.effective_at>effective THEN
   RAISE EXCEPTION 'battery_policy_time';
  END IF;
  SELECT coalesce(max(publication_order),0)+1 INTO publication FROM trading.publications WHERE catalog_id=catalog;
  INSERT INTO trading.publications VALUES(catalog,publication,pg_current_xact_id());
  policy_id=gen_random_uuid();
  INSERT INTO trading.battery_valuation_policies VALUES(
   catalog,instrument,coalesce(head.revision,0)+1,policy_id,operation,model,canonical_params,
   btrim(body->>'reason'),actor,publication,effective);
  outcome=jsonb_build_object('operationId',operation,'tradeId',trade,'policyId',policy_id,'revision',coalesce(head.revision,0)+1,'model',model,'changed',true);
 END IF;

 INSERT INTO trading.battery_valuation_policy_requests VALUES(catalog,actor,operation,effective,body,outcome);
 PERFORM trading.battery_require_scope(catalog,true);
 IF trading.battery_valuation_policy_readable(held) IS NOT TRUE THEN
  RAISE EXCEPTION 'operating_booking_denied' USING ERRCODE='42501';
 END IF;
 RETURN outcome;
EXCEPTION WHEN invalid_text_representation OR invalid_datetime_format OR datetime_field_overflow
  OR numeric_value_out_of_range OR null_value_not_allowed OR check_violation OR foreign_key_violation THEN
 RAISE EXCEPTION 'battery_extrinsic_input';
END$$;

-- Active visible valuation policy per battery operating instrument under the certified knowledge context.
-- Callable by both openetrm_runtime and openetrm_risk_worker.
CREATE FUNCTION security.read_battery_valuation_policies(catalog uuid,instruments uuid[]) RETURNS jsonb
 LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog SET TimeZone='UTC' AS $$
DECLARE context uuid; result jsonb;
BEGIN
 PERFORM trading.battery_require_scope(catalog,false);
 IF instruments IS NULL OR cardinality(instruments)>512 OR array_position(instruments,NULL) IS NOT NULL THEN
  RAISE EXCEPTION 'battery_extrinsic_input';
 END IF;
 SELECT c.market_context_id INTO context
  FROM security.request_contexts c
  JOIN security.operation_trading t ON(t.catalog_id,t.context_id)=(c.market_catalog_id,c.market_context_id)
  WHERE c.market_catalog_id=catalog AND c.backend_pid=pg_backend_pid()
   AND c.transaction_id=pg_current_xact_id_if_assigned()
   AND c.runtime_login=session_user AND c.trading_as_of IS NOT NULL;
 IF context IS NULL THEN RAISE EXCEPTION 'knowledge_coverage'; END IF;
 PERFORM security.require_trading_history(catalog,context);

 IF cardinality(instruments)=0 THEN
  PERFORM trading.battery_require_scope(catalog,false);
  RETURN '[]'::jsonb;
 END IF;

 SELECT coalesce(jsonb_agg(jsonb_build_object(
   'instrumentId',p.instrument_id,
   'policyId',p.id,
   'revision',p.revision,
   'model',p.model,
   'parameters',p.parameters,
   'reason',p.reason,
   'effectiveAt',p.effective_at,
   'publicationOrder',p.publication_order) ORDER BY p.instrument_id),'[]')
  INTO result
  FROM (
   SELECT DISTINCT ON (vp.instrument_id) vp.*
   FROM trading.battery_valuation_policies vp
   JOIN trading.operating_trade_revisions r ON(r.catalog_id,r.instrument_id)=(vp.catalog_id,vp.instrument_id)
   JOIN trading.books b ON(b.catalog_id,b.id)=(r.catalog_id,r.book_id)
   JOIN trading.portfolios pt ON(pt.catalog_id,pt.id)=(b.catalog_id,b.portfolio_id)
   JOIN trading.power_operating_instruments h ON(h.catalog_id,h.instrument_id)=(vp.catalog_id,vp.instrument_id)
   JOIN physical.power_operating_facility_versions f ON(f.catalog_id,f.facility_id,f.version)=(h.catalog_id,h.facility_id,h.facility_version)
   WHERE vp.catalog_id=catalog
    AND vp.instrument_id=ANY(instruments)
    AND f.kind='battery'
    AND trading.battery_valuation_policy_readable(h) IS TRUE
    AND security.trading_visible(h.catalog_id,h.publication_order,h.effective_at)
    AND security.trading_visible(r.catalog_id,r.publication_order,r.effective_at)
    AND security.trading_visible(b.catalog_id,b.publication_order,b.effective_at)
    AND security.trading_visible(pt.catalog_id,pt.publication_order,pt.effective_at)
    AND security.trading_visible(vp.catalog_id,vp.publication_order,vp.effective_at)
   ORDER BY vp.instrument_id,vp.revision DESC
  ) p;

 PERFORM trading.battery_require_scope(catalog,false);
 RETURN result;
END$$;

-- Reads the pinned battery facility version and its certified reference location clock for an
-- authorized battery operating instrument under the active trading knowledge context.
-- Callable by both openetrm_runtime and openetrm_risk_worker (enforcing risk.worker_read() lease fence).
CREATE FUNCTION security.read_battery_facility(catalog uuid,instrument uuid) RETURNS jsonb
 LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog SET TimeZone='UTC' AS $$
DECLARE context uuid; result jsonb;
BEGIN
 PERFORM trading.battery_require_scope(catalog,false);
 IF instrument IS NULL OR instrument='00000000-0000-0000-0000-000000000000'::uuid THEN
  RAISE EXCEPTION 'battery_extrinsic_input';
 END IF;
 SELECT c.market_context_id INTO context
  FROM security.request_contexts c
  JOIN security.operation_trading t ON(t.catalog_id,t.context_id)=(c.market_catalog_id,c.market_context_id)
  WHERE c.market_catalog_id=catalog AND c.backend_pid=pg_backend_pid()
   AND c.transaction_id=pg_current_xact_id_if_assigned()
   AND c.runtime_login=session_user AND c.trading_as_of IS NOT NULL;
 IF context IS NULL THEN RAISE EXCEPTION 'knowledge_coverage'; END IF;
 PERFORM security.require_trading_history(catalog,context);

 SELECT jsonb_build_object(
   'facility',physical.power_operating_envelope(f),
   'hasLocation',(loc.code IS NOT NULL),
   'locationClockCode',loc.clock_code)
  INTO result
  FROM trading.power_operating_instruments h
  JOIN trading.operating_trade_revisions r ON(r.catalog_id,r.instrument_id)=(h.catalog_id,h.instrument_id)
  JOIN trading.books b ON(b.catalog_id,b.id)=(r.catalog_id,r.book_id)
  JOIN trading.portfolios pt ON(pt.catalog_id,pt.id)=(b.catalog_id,b.portfolio_id)
  JOIN physical.power_operating_facility_versions f ON(f.catalog_id,f.facility_id,f.version)=(h.catalog_id,h.facility_id,h.facility_version)
  LEFT JOIN ref_data.locations loc ON(loc.catalog_id,loc.revision_id,loc.code)=(h.reference_catalog_id,h.reference_revision_id,f.facility_code)
  WHERE(h.catalog_id,h.instrument_id)=(catalog,instrument)
   AND f.kind='battery'
   AND trading.battery_valuation_policy_readable(h) IS TRUE
   AND physical.power_operating_visible(f,context) IS TRUE
   AND security.trading_visible(h.catalog_id,h.publication_order,h.effective_at)
   AND security.trading_visible(r.catalog_id,r.publication_order,r.effective_at)
   AND security.trading_visible(b.catalog_id,b.publication_order,b.effective_at)
   AND security.trading_visible(pt.catalog_id,pt.publication_order,pt.effective_at)
  ORDER BY r.revision DESC LIMIT 1;

 IF result IS NULL THEN
  RAISE EXCEPTION 'operating_position_unavailable' USING ERRCODE='42501';
 END IF;
 PERFORM trading.battery_require_scope(catalog,false);
 RETURN result;
END$$;

CREATE FUNCTION security.battery_valuation_policy_history(catalog uuid,trade uuid,page_offset integer,page_limit integer) RETURNS jsonb
 LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog SET TimeZone='UTC' AS $$
DECLARE context uuid; held trading.power_operating_instruments; facility_kind text; result jsonb;
BEGIN
 PERFORM trading.battery_require_scope(catalog,false);
 IF trade IS NULL OR trade='00000000-0000-0000-0000-000000000000'::uuid
  OR page_offset IS NULL OR page_offset<0 OR page_limit IS NULL OR page_limit NOT BETWEEN 1 AND 100
 THEN RAISE EXCEPTION 'battery_extrinsic_input'; END IF;

 SELECT c.market_context_id INTO context
  FROM security.request_contexts c
  JOIN security.operation_trading t ON(t.catalog_id,t.context_id)=(c.market_catalog_id,c.market_context_id)
  WHERE c.market_catalog_id=catalog AND c.backend_pid=pg_backend_pid()
   AND c.transaction_id=pg_current_xact_id_if_assigned()
   AND c.runtime_login=session_user AND c.trading_as_of IS NOT NULL;
 IF context IS NULL THEN RAISE EXCEPTION 'knowledge_coverage'; END IF;
 PERFORM security.require_trading_history(catalog,context);

 SELECT h.* INTO held
  FROM trading.operating_trade_revisions r
  JOIN trading.books b ON(b.catalog_id,b.id)=(r.catalog_id,r.book_id)
  JOIN trading.portfolios pt ON(pt.catalog_id,pt.id)=(b.catalog_id,b.portfolio_id)
  JOIN trading.power_operating_instruments h ON(h.catalog_id,h.instrument_id)=(r.catalog_id,r.instrument_id)
  WHERE(r.catalog_id,r.trade_id)=(catalog,trade)
   AND security.trading_visible(h.catalog_id,h.publication_order,h.effective_at)
   AND security.trading_visible(r.catalog_id,r.publication_order,r.effective_at)
   AND security.trading_visible(b.catalog_id,b.publication_order,b.effective_at)
   AND security.trading_visible(pt.catalog_id,pt.publication_order,pt.effective_at)
  ORDER BY r.revision DESC LIMIT 1;
 IF held.instrument_id IS NULL OR trading.battery_valuation_policy_readable(held) IS NOT TRUE THEN
  RAISE EXCEPTION 'operating_position_unavailable' USING ERRCODE='42501';
 END IF;
 SELECT f.kind INTO facility_kind FROM physical.power_operating_facility_versions f
  WHERE(f.catalog_id,f.facility_id,f.version)=(held.catalog_id,held.facility_id,held.facility_version);
 IF facility_kind IS DISTINCT FROM 'battery' THEN
  RAISE EXCEPTION 'battery_extrinsic_kind';
 END IF;

 WITH visible AS(
  SELECT vp.id,vp.revision,vp.model,vp.parameters,vp.reason,vp.effective_at,vp.publication_order
  FROM trading.battery_valuation_policies vp
  WHERE(vp.catalog_id,vp.instrument_id)=(catalog,held.instrument_id)
   AND security.trading_visible(vp.catalog_id,vp.publication_order,vp.effective_at)
  ORDER BY vp.revision DESC OFFSET page_offset LIMIT page_limit+1
 ), numbered AS(SELECT *,row_number() OVER(ORDER BY revision DESC) n FROM visible)
 SELECT jsonb_build_object(
  'tradeId',trade,
  'instrumentId',held.instrument_id,
  'revisions',coalesce(jsonb_agg(jsonb_build_object(
   'policyId',id,'revision',revision,'model',model,'parameters',parameters,
   'reason',reason,'effectiveAt',effective_at,'publicationOrder',publication_order) ORDER BY n) FILTER(WHERE n<=page_limit),'[]'),
  'hasMore',count(*)>page_limit)
 INTO result FROM numbered;

 PERFORM trading.battery_require_scope(catalog,false);
 RETURN result;
END$$;

DO $$DECLARE f regprocedure;BEGIN
 FOR f IN SELECT p.oid::regprocedure FROM pg_proc p JOIN pg_namespace n ON n.oid=p.pronamespace
  WHERE n.nspname IN('security','trading') AND (p.proname LIKE '%battery_valuation_polic%' OR p.proname IN('battery_require_scope','battery_degradation_canonical','read_battery_facility')) LOOP
  EXECUTE format('ALTER FUNCTION %s OWNER TO openetrm_security_owner',f);
  EXECUTE format('REVOKE ALL ON FUNCTION %s FROM PUBLIC',f);
 END LOOP;
END$$;

GRANT EXECUTE ON FUNCTION
 security.battery_valuation_policy_status(uuid,uuid),
 security.battery_valuation_policy_replay(uuid,jsonb,timestamptz),
 security.record_battery_valuation_policy(uuid,jsonb,timestamptz),
 security.battery_valuation_policy_history(uuid,uuid,integer,integer)
 TO openetrm_runtime;
GRANT EXECUTE ON FUNCTION
 security.read_battery_valuation_policies(uuid,uuid[]),
 security.read_battery_facility(uuid,uuid)
 TO openetrm_runtime,openetrm_risk_worker;
COMMIT;
