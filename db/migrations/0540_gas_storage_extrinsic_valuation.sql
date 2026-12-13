-- module: gas
-- Extrinsic commercial gas storage valuation policies (D512 Increment 8 Slice 8B / D576):
-- immutable revisable stochastic model selection per booked gas storage contract with zero
-- silent defaults, D238 request-id and same-fact idempotency, D375 commit-certified visibility,
-- and risk-worker read admission. Existing pre-0540 contracts retain their deterministic plan-in-force
-- valuation unchanged unless a valuation policy revision is explicitly recorded.
BEGIN;
SET LOCAL search_path=pg_catalog;
SET LOCAL lock_timeout='5s';
SELECT 1 FROM security.epoch WHERE id=true FOR UPDATE;
SELECT pg_advisory_xact_lock(730849102);

CREATE TABLE trading.gas_storage_valuation_policies(
 catalog_id uuid NOT NULL,
 instrument_id uuid NOT NULL,
 revision integer NOT NULL CHECK(revision>0),
 id uuid NOT NULL,
 operation_id uuid NOT NULL,
 model text NOT NULL CHECK(model IN(
  'gas_storage_plan_v1',
  'gas_storage_1f_trinomial_dp_v1',
  'gas_storage_2f_lsmc_v1',
  'gas_storage_rolling_intrinsic_cso_v1')),
 parameters jsonb,
 reason text NOT NULL CHECK(length(btrim(reason)) BETWEEN 1 AND 500),
 actor_id uuid NOT NULL REFERENCES security.principals(id),
 publication_order integer NOT NULL,
 effective_at ref_data.instant NOT NULL,
 PRIMARY KEY(catalog_id,instrument_id,revision),
 UNIQUE(catalog_id,id),
 CHECK((model='gas_storage_plan_v1')=(parameters IS NULL)),
 CHECK(parameters IS NULL OR jsonb_typeof(parameters)='object'),
 FOREIGN KEY(catalog_id,instrument_id) REFERENCES trading.gas_storage_contracts(catalog_id,instrument_id),
 FOREIGN KEY(catalog_id,publication_order) REFERENCES trading.publications(catalog_id,publication_order)
);

CREATE TABLE trading.gas_storage_valuation_policy_requests(
 catalog_id uuid NOT NULL,
 actor_id uuid NOT NULL REFERENCES security.principals(id),
 operation_id uuid NOT NULL,
 command jsonb NOT NULL,
 outcome jsonb NOT NULL,
 PRIMARY KEY(catalog_id,actor_id,operation_id),
 FOREIGN KEY(catalog_id) REFERENCES market_data.catalogs(id)
);

DO $$DECLARE t text;BEGIN
 FOREACH t IN ARRAY ARRAY['gas_storage_valuation_policies','gas_storage_valuation_policy_requests'] LOOP
  EXECUTE format('ALTER TABLE trading.%I OWNER TO openetrm_security_owner',t);
  EXECUTE format('REVOKE ALL ON TABLE trading.%I FROM PUBLIC, openetrm_runtime, openetrm_risk_worker',t);
  EXECUTE format('ALTER TABLE trading.%I ENABLE ROW LEVEL SECURITY',t);
  EXECUTE format('ALTER TABLE trading.%I FORCE ROW LEVEL SECURITY',t);
  EXECUTE format('CREATE POLICY internal_content ON trading.%I TO openetrm_security_owner USING(true) WITH CHECK(true)',t);
  EXECUTE format('CREATE TRIGGER immutable_record BEFORE UPDATE OR DELETE ON trading.%I FOR EACH ROW EXECUTE FUNCTION market_data.guard_knowledge_receipt()',t);
 END LOOP;
END$$;

-- Strict closed validation and canonical decimal normalization for all four explicit storage valuation modes.
CREATE FUNCTION trading.gas_storage_valuation_policy_canonical(model text,params jsonb) RETURNS jsonb
 LANGUAGE plpgsql IMMUTABLE SET search_path=pg_catalog AS $$
DECLARE
 step numeric;
 alpha numeric;
 w_short numeric;
 w_long numeric;
 rho numeric;
 paths integer;
 seed_val bigint;
 basis_ord integer;
 spread_model text;
 corr_policy text;
 beta numeric;
 basket_policy text;
 item jsonb;
 m1 text;
 m2 text;
 cval numeric;
 seen text[]=ARRAY[]::text[];
 pairs jsonb='[]';
BEGIN
 IF model='gas_storage_plan_v1' THEN
  IF params IS NOT NULL AND jsonb_typeof(params) IS DISTINCT FROM 'null' THEN
   RAISE EXCEPTION 'gas_storage_extrinsic_policy';
  END IF;
  RETURN NULL;
 END IF;

 IF params IS NULL OR jsonb_typeof(params) IS DISTINCT FROM 'object' OR pg_column_size(params)>65536 THEN
  RAISE EXCEPTION 'gas_storage_extrinsic_policy';
 END IF;

 IF model='gas_storage_1f_trinomial_dp_v1' THEN
  IF trading.rec_keys(params,ARRAY['inventoryStep','meanReversionRate']) IS NOT TRUE
   OR jsonb_typeof(params->'inventoryStep') IS DISTINCT FROM 'string'
   OR jsonb_typeof(params->'meanReversionRate') IS DISTINCT FROM 'string'
  THEN RAISE EXCEPTION 'gas_storage_extrinsic_policy'; END IF;
  step=trading.gas_storage_number(params->>'inventoryStep');
  alpha=trading.gas_storage_number(params->>'meanReversionRate');
  IF step<=0 OR alpha<0 OR alpha>50 THEN RAISE EXCEPTION 'gas_storage_extrinsic_policy'; END IF;
  RETURN jsonb_build_object(
   'inventoryStep',trim_scale(step)::text,
   'meanReversionRate',trim_scale(alpha)::text);

 ELSIF model='gas_storage_2f_lsmc_v1' THEN
  IF trading.rec_keys(params,ARRAY['inventoryStep','meanReversionRate','shortFactorWeight','longFactorWeight','shortLongCorrelation','pathCount','seed','basisOrder']) IS NOT TRUE
   OR jsonb_typeof(params->'inventoryStep') IS DISTINCT FROM 'string'
   OR jsonb_typeof(params->'meanReversionRate') IS DISTINCT FROM 'string'
   OR jsonb_typeof(params->'shortFactorWeight') IS DISTINCT FROM 'string'
   OR jsonb_typeof(params->'longFactorWeight') IS DISTINCT FROM 'string'
   OR jsonb_typeof(params->'shortLongCorrelation') IS DISTINCT FROM 'string'
   OR jsonb_typeof(params->'pathCount') IS DISTINCT FROM 'number'
   OR jsonb_typeof(params->'seed') IS DISTINCT FROM 'number'
   OR jsonb_typeof(params->'basisOrder') IS DISTINCT FROM 'number'
   OR params->>'pathCount' !~ '^[1-9][0-9]{0,5}$'
   OR params->>'seed' !~ '^-?(0|[1-9][0-9]{0,18})$'
   OR params->>'basisOrder' !~ '^[12]$'
  THEN RAISE EXCEPTION 'gas_storage_extrinsic_policy'; END IF;
  step=trading.gas_storage_number(params->>'inventoryStep');
  alpha=trading.gas_storage_number(params->>'meanReversionRate');
  w_short=trading.gas_storage_number(params->>'shortFactorWeight');
  w_long=trading.gas_storage_number(params->>'longFactorWeight');
  rho=trading.gas_storage_number(params->>'shortLongCorrelation');
  paths=(params->>'pathCount')::integer;
  seed_val=(params->>'seed')::bigint;
  basis_ord=(params->>'basisOrder')::integer;
  IF step<=0 OR alpha<0 OR alpha>50 OR w_short<0 OR w_short>10 OR w_long<0 OR w_long>10
   OR (w_short+w_long)<=0 OR rho<-1 OR rho>1
   OR (rho=-1 AND w_short=w_long AND w_short>0)
   OR paths<64 OR paths>16384 OR (paths%2)<>0
   OR seed_val<-9007199254740991 OR seed_val>9007199254740991
   OR basis_ord NOT IN(1,2)
  THEN RAISE EXCEPTION 'gas_storage_extrinsic_policy'; END IF;
  RETURN jsonb_build_object(
   'inventoryStep',trim_scale(step)::text,
   'meanReversionRate',trim_scale(alpha)::text,
   'shortFactorWeight',trim_scale(w_short)::text,
   'longFactorWeight',trim_scale(w_long)::text,
   'shortLongCorrelation',trim_scale(rho)::text,
   'pathCount',paths,
   'seed',seed_val,
   'basisOrder',basis_ord);

 ELSIF model='gas_storage_rolling_intrinsic_cso_v1' THEN
  IF trading.rec_keys(params,ARRAY['inventoryStep','spreadOptionModel','correlationPolicy','correlationDecayRate','pairCorrelations','basketPairingPolicy']) IS NOT TRUE
   OR jsonb_typeof(params->'inventoryStep') IS DISTINCT FROM 'string'
   OR jsonb_typeof(params->'spreadOptionModel') IS DISTINCT FROM 'string'
   OR jsonb_typeof(params->'correlationPolicy') IS DISTINCT FROM 'string'
   OR jsonb_typeof(params->'basketPairingPolicy') IS DISTINCT FROM 'string'
  THEN RAISE EXCEPTION 'gas_storage_extrinsic_policy'; END IF;
  step=trading.gas_storage_number(params->>'inventoryStep');
  spread_model=params->>'spreadOptionModel';
  corr_policy=params->>'correlationPolicy';
  basket_policy=params->>'basketPairingPolicy';
  IF step<=0
   OR spread_model NOT IN('kirk_lognormal_v1','bachelier_normal_v1')
   OR basket_policy IS DISTINCT FROM 'monthly_greedy_capacity_v1'
  THEN RAISE EXCEPTION 'gas_storage_extrinsic_policy'; END IF;

  IF corr_policy='exponential_decay_v1' THEN
   IF jsonb_typeof(params->'correlationDecayRate') IS DISTINCT FROM 'string'
    OR jsonb_typeof(params->'pairCorrelations') IS DISTINCT FROM 'null'
   THEN RAISE EXCEPTION 'gas_storage_extrinsic_policy'; END IF;
   beta=trading.gas_storage_number(params->>'correlationDecayRate');
   IF beta<0 OR beta>50 THEN RAISE EXCEPTION 'gas_storage_extrinsic_policy'; END IF;
   RETURN jsonb_build_object(
    'inventoryStep',trim_scale(step)::text,
    'spreadOptionModel',spread_model,
    'correlationPolicy',corr_policy,
    'correlationDecayRate',trim_scale(beta)::text,
    'pairCorrelations',NULL,
    'basketPairingPolicy',basket_policy);

  ELSIF corr_policy='explicit_matrix_v1' THEN
   IF jsonb_typeof(params->'correlationDecayRate') IS DISTINCT FROM 'null'
    OR jsonb_typeof(params->'pairCorrelations') IS DISTINCT FROM 'array'
    OR jsonb_array_length(params->'pairCorrelations')>2048
   THEN RAISE EXCEPTION 'gas_storage_extrinsic_policy'; END IF;
   FOR item IN SELECT value FROM jsonb_array_elements(params->'pairCorrelations') LOOP
    IF trading.rec_keys(item,ARRAY['firstMonth','secondMonth','correlation']) IS NOT TRUE
     OR jsonb_typeof(item->'firstMonth') IS DISTINCT FROM 'string'
     OR jsonb_typeof(item->'secondMonth') IS DISTINCT FROM 'string'
     OR jsonb_typeof(item->'correlation') IS DISTINCT FROM 'string'
     OR item->>'firstMonth' !~ '^(19[0-9]{2}|20[0-9]{2}|21[0-9]{2})-(0[1-9]|1[0-2])$'
     OR item->>'secondMonth' !~ '^(19[0-9]{2}|20[0-9]{2}|21[0-9]{2})-(0[1-9]|1[0-2])$'
    THEN RAISE EXCEPTION 'gas_storage_extrinsic_correlation'; END IF;
    m1=item->>'firstMonth'; m2=item->>'secondMonth';
    cval=trading.gas_storage_number(item->>'correlation');
    IF m1>=m2 OR cval<-1 OR cval>1 OR (m1||'|'||m2)=ANY(seen) THEN
     RAISE EXCEPTION 'gas_storage_extrinsic_correlation';
    END IF;
    seen=array_append(seen,m1||'|'||m2);
    pairs=pairs||jsonb_build_array(jsonb_build_object('firstMonth',m1,'secondMonth',m2,'correlation',trim_scale(cval)::text));
   END LOOP;
   SELECT coalesce(jsonb_agg(x ORDER BY x->>'firstMonth',x->>'secondMonth'),'[]') INTO pairs FROM jsonb_array_elements(pairs) x;
   RETURN jsonb_build_object(
    'inventoryStep',trim_scale(step)::text,
    'spreadOptionModel',spread_model,
    'correlationPolicy',corr_policy,
    'correlationDecayRate',NULL,
    'pairCorrelations',pairs,
    'basketPairingPolicy',basket_policy);
  ELSE
   RAISE EXCEPTION 'gas_storage_extrinsic_policy';
  END IF;
 ELSE
  RAISE EXCEPTION 'gas_storage_extrinsic_policy';
 END IF;
EXCEPTION WHEN invalid_text_representation OR numeric_value_out_of_range OR datetime_field_overflow THEN
 RAISE EXCEPTION 'gas_storage_extrinsic_policy';
END$$;

CREATE FUNCTION security.gas_storage_valuation_policy_status(catalog uuid,operation uuid) RETURNS jsonb
 LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog SET TimeZone='UTC' AS $$
DECLARE actor uuid; result jsonb;
BEGIN
 actor=security.gas_storage_scope(catalog,false);
 SELECT r.outcome INTO result FROM trading.gas_storage_valuation_policy_requests r
  WHERE(r.catalog_id,r.actor_id,r.operation_id)=(catalog,actor,operation);
 PERFORM security.gas_storage_scope(catalog,false);
 RETURN result;
END$$;

CREATE FUNCTION security.gas_storage_valuation_policy_replay(catalog uuid,body jsonb) RETURNS jsonb
 LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog SET TimeZone='UTC' AS $$
DECLARE actor uuid; operation uuid; r trading.gas_storage_valuation_policy_requests;
BEGIN
 actor=security.gas_storage_scope(catalog,false);
 IF body IS NULL OR jsonb_typeof(body) IS DISTINCT FROM 'object' OR jsonb_typeof(body->'operationId') IS DISTINCT FROM 'string' THEN
  RAISE EXCEPTION 'gas_storage_input';
 END IF;
 operation=(body->>'operationId')::uuid;
 IF operation='00000000-0000-0000-0000-000000000000'::uuid THEN
  RAISE EXCEPTION 'gas_storage_input';
 END IF;
 SELECT * INTO r FROM trading.gas_storage_valuation_policy_requests
  WHERE(catalog_id,actor_id,operation_id)=(catalog,actor,operation);
 IF NOT FOUND THEN RETURN NULL; END IF;
 IF r.command IS DISTINCT FROM body THEN RAISE EXCEPTION 'gas_storage_request_conflict'; END IF;
 PERFORM security.gas_storage_scope(catalog,false);
 RETURN r.outcome;
EXCEPTION WHEN invalid_text_representation THEN
 RAISE EXCEPTION 'gas_storage_input';
END$$;

CREATE FUNCTION security.record_gas_storage_valuation_policy(catalog uuid,body jsonb,effective timestamptz) RETURNS jsonb
 LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog SET TimeZone='UTC' AS $$
DECLARE
 actor uuid;
 operation uuid;
 trade uuid;
 instrument uuid;
 model text;
 canonical_params jsonb;
 prior trading.gas_storage_valuation_policy_requests;
 head trading.gas_storage_valuation_policies;
 contract trading.gas_storage_contracts;
 publication integer;
 policy_id uuid;
 outcome jsonb;
BEGIN
 actor=security.gas_storage_scope(catalog,true);
 IF effective IS NULL OR NOT isfinite(effective) OR effective>clock_timestamp() OR pg_column_size(body)>131072
  OR trading.rec_keys(body,ARRAY['operationId','convention','tradeId','expectedRevision','reason','model','parameters']) IS NOT TRUE
  OR jsonb_typeof(body->'operationId') IS DISTINCT FROM 'string'
  OR jsonb_typeof(body->'convention') IS DISTINCT FROM 'string'
  OR jsonb_typeof(body->'tradeId') IS DISTINCT FROM 'string'
  OR jsonb_typeof(body->'expectedRevision') IS DISTINCT FROM 'number'
  OR jsonb_typeof(body->'reason') IS DISTINCT FROM 'string'
  OR jsonb_typeof(body->'model') IS DISTINCT FROM 'string'
  OR jsonb_typeof(body->'parameters') NOT IN('null','object')
  OR body->>'convention' IS DISTINCT FROM 'gas_storage_valuation_policy_v1'
  OR body->>'expectedRevision' !~ '^(0|[1-9][0-9]{0,8})$'
  OR nullif(btrim(body->>'reason'),'') IS NULL OR length(btrim(body->>'reason'))>500
 THEN RAISE EXCEPTION 'gas_storage_input'; END IF;

 operation=(body->>'operationId')::uuid;
 trade=(body->>'tradeId')::uuid;
 model=body->>'model';
 IF '00000000-0000-0000-0000-000000000000'::uuid IN(operation,trade) THEN
  RAISE EXCEPTION 'gas_storage_input';
 END IF;
 canonical_params=trading.gas_storage_valuation_policy_canonical(model,
  CASE WHEN jsonb_typeof(body->'parameters')='null' THEN NULL ELSE body->'parameters' END);

 PERFORM pg_advisory_xact_lock(730849102);
 PERFORM security.gas_storage_scope(catalog,true);

 SELECT * INTO prior FROM trading.gas_storage_valuation_policy_requests
  WHERE(catalog_id,actor_id,operation_id)=(catalog,actor,operation);
 IF FOUND THEN
  IF prior.command IS DISTINCT FROM body THEN RAISE EXCEPTION 'gas_storage_request_conflict'; END IF;
  RETURN prior.outcome;
 END IF;

 SELECT h.* INTO contract
  FROM trading.gas_storage_trade_revisions r
  JOIN trading.gas_storage_contracts h USING(catalog_id,instrument_id)
  WHERE(r.catalog_id,r.trade_id)=(catalog,trade) AND r.effective_at<=effective
  ORDER BY r.revision DESC LIMIT 1;
 IF contract.instrument_id IS NULL OR trading.gas_storage_readable(contract) IS NOT TRUE THEN
  RAISE EXCEPTION 'gas_storage_unavailable' USING ERRCODE='42501';
 END IF;
 instrument=contract.instrument_id;

 IF EXISTS(SELECT 1 FROM trading.gas_storage_days d WHERE(d.catalog_id,d.instrument_id,d.ordinal)=(catalog,instrument,0) AND d.starts_at<=effective) THEN
  RAISE EXCEPTION 'gas_storage_started';
 END IF;

 -- Check current head first: identical (model, canonical parameters, effective_at) on the active head is a D238 no-op;
 -- reverting A -> B -> A supersedes B and appends a new revision under expectedRevision optimistic locking.
 SELECT * INTO head FROM trading.gas_storage_valuation_policies p
  WHERE(p.catalog_id,p.instrument_id)=(catalog,instrument) ORDER BY p.revision DESC LIMIT 1;
 IF head.id IS NOT NULL
  AND head.model=model
  AND head.parameters IS NOT DISTINCT FROM canonical_params
  AND head.effective_at=effective
 THEN
  outcome=jsonb_build_object('operationId',operation,'tradeId',trade,'policyId',head.id,'revision',head.revision,'model',head.model,'changed',false);
 ELSE
  IF coalesce(head.revision,0)<>(body->>'expectedRevision')::integer THEN
   RAISE EXCEPTION 'gas_storage_policy_stale';
  END IF;
  IF head.effective_at>effective THEN
   RAISE EXCEPTION 'gas_storage_policy_time';
  END IF;
  SELECT coalesce(max(publication_order),0)+1 INTO publication FROM trading.publications WHERE catalog_id=catalog;
  INSERT INTO trading.publications VALUES(catalog,publication,pg_current_xact_id());
  policy_id=gen_random_uuid();
  INSERT INTO trading.gas_storage_valuation_policies VALUES(
   catalog,instrument,coalesce(head.revision,0)+1,policy_id,operation,model,canonical_params,
   btrim(body->>'reason'),actor,publication,effective);
  outcome=jsonb_build_object('operationId',operation,'tradeId',trade,'policyId',policy_id,'revision',coalesce(head.revision,0)+1,'model',model,'changed',true);
 END IF;

 INSERT INTO trading.gas_storage_valuation_policy_requests VALUES(catalog,actor,operation,body,outcome);
 PERFORM security.gas_storage_scope(catalog,true);
 IF trading.gas_storage_readable(contract) IS NOT TRUE THEN
  RAISE EXCEPTION 'gas_storage_denied' USING ERRCODE='42501';
 END IF;
 RETURN outcome;
EXCEPTION WHEN invalid_text_representation OR invalid_datetime_format OR datetime_field_overflow
  OR numeric_value_out_of_range OR null_value_not_allowed OR check_violation OR foreign_key_violation THEN
 RAISE EXCEPTION 'gas_storage_input';
END$$;

-- Active visible valuation policy per gas storage instrument under the certified knowledge context.
-- Callable by both openetrm_runtime and openetrm_risk_worker.
CREATE FUNCTION security.read_gas_storage_valuation_policies(catalog uuid,instruments uuid[]) RETURNS jsonb
 LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog SET TimeZone='UTC' AS $$
DECLARE context uuid; result jsonb;
BEGIN
 PERFORM security.gas_storage_scope(catalog,false);
 IF instruments IS NULL OR cardinality(instruments)>512 OR array_position(instruments,NULL) IS NOT NULL THEN
  RAISE EXCEPTION 'gas_storage_input';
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
  PERFORM security.gas_storage_scope(catalog,false);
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
   FROM trading.gas_storage_valuation_policies vp
   JOIN trading.gas_storage_trade_revisions r ON(r.catalog_id,r.instrument_id)=(vp.catalog_id,vp.instrument_id)
   JOIN trading.books b ON(b.catalog_id,b.id)=(r.catalog_id,r.book_id)
   JOIN trading.portfolios pt ON(pt.catalog_id,pt.id)=(b.catalog_id,b.portfolio_id)
   JOIN trading.gas_storage_contracts h ON(h.catalog_id,h.instrument_id)=(vp.catalog_id,vp.instrument_id)
   WHERE vp.catalog_id=catalog
    AND vp.instrument_id=ANY(instruments)
    AND trading.gas_storage_readable(h) IS TRUE
    AND security.trading_visible(r.catalog_id,r.publication_order,r.effective_at)
    AND security.trading_visible(b.catalog_id,b.publication_order,b.effective_at)
    AND security.trading_visible(pt.catalog_id,pt.publication_order,pt.effective_at)
    AND security.trading_visible(vp.catalog_id,vp.publication_order,vp.effective_at)
   ORDER BY vp.instrument_id,vp.revision DESC
  ) p;

 PERFORM security.gas_storage_scope(catalog,false);
 RETURN result;
END$$;

CREATE FUNCTION security.gas_storage_valuation_policy_history(catalog uuid,trade uuid,page_offset integer,page_limit integer) RETURNS jsonb
 LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog SET TimeZone='UTC' AS $$
DECLARE context uuid; contract trading.gas_storage_contracts; result jsonb;
BEGIN
 PERFORM security.gas_storage_scope(catalog,false);
 IF trade IS NULL OR trade='00000000-0000-0000-0000-000000000000'::uuid
  OR page_offset IS NULL OR page_offset<0 OR page_limit IS NULL OR page_limit NOT BETWEEN 1 AND 100
 THEN RAISE EXCEPTION 'gas_storage_input'; END IF;

 SELECT c.market_context_id INTO context
  FROM security.request_contexts c
  JOIN security.operation_trading t ON(t.catalog_id,t.context_id)=(c.market_catalog_id,c.market_context_id)
  WHERE c.market_catalog_id=catalog AND c.backend_pid=pg_backend_pid()
   AND c.transaction_id=pg_current_xact_id_if_assigned()
   AND c.runtime_login=session_user AND c.trading_as_of IS NOT NULL;
 IF context IS NULL THEN RAISE EXCEPTION 'knowledge_coverage'; END IF;
 PERFORM security.require_trading_history(catalog,context);

 SELECT h.* INTO contract
  FROM trading.gas_storage_trade_revisions r
  JOIN trading.books b ON(b.catalog_id,b.id)=(r.catalog_id,r.book_id)
  JOIN trading.portfolios pt ON(pt.catalog_id,pt.id)=(b.catalog_id,b.portfolio_id)
  JOIN trading.gas_storage_contracts h ON(h.catalog_id,h.instrument_id)=(r.catalog_id,r.instrument_id)
  WHERE(r.catalog_id,r.trade_id)=(catalog,trade)
   AND security.trading_visible(r.catalog_id,r.publication_order,r.effective_at)
   AND security.trading_visible(b.catalog_id,b.publication_order,b.effective_at)
   AND security.trading_visible(pt.catalog_id,pt.publication_order,pt.effective_at)
  ORDER BY r.revision DESC LIMIT 1;
 IF contract.instrument_id IS NULL OR trading.gas_storage_readable(contract) IS NOT TRUE THEN
  RAISE EXCEPTION 'gas_storage_unavailable' USING ERRCODE='42501';
 END IF;

 WITH visible AS(
  SELECT vp.id,vp.revision,vp.model,vp.parameters,vp.reason,vp.effective_at,vp.publication_order
  FROM trading.gas_storage_valuation_policies vp
  WHERE(vp.catalog_id,vp.instrument_id)=(catalog,contract.instrument_id)
   AND security.trading_visible(vp.catalog_id,vp.publication_order,vp.effective_at)
  ORDER BY vp.revision DESC OFFSET page_offset LIMIT page_limit+1
 ), numbered AS(SELECT *,row_number() OVER(ORDER BY revision DESC) n FROM visible)
 SELECT jsonb_build_object(
  'tradeId',trade,
  'instrumentId',contract.instrument_id,
  'revisions',coalesce(jsonb_agg(jsonb_build_object(
   'policyId',id,'revision',revision,'model',model,'parameters',parameters,
   'reason',reason,'effectiveAt',effective_at,'publicationOrder',publication_order) ORDER BY n) FILTER(WHERE n<=page_limit),'[]'),
  'hasMore',count(*)>page_limit)
 INTO result FROM numbered;

 PERFORM security.gas_storage_scope(catalog,false);
 RETURN result;
END$$;

DO $$DECLARE f regprocedure;BEGIN
 FOR f IN SELECT p.oid::regprocedure FROM pg_proc p JOIN pg_namespace n ON n.oid=p.pronamespace
  WHERE n.nspname IN('security','trading') AND p.proname LIKE '%gas_storage_valuation_polic%' LOOP
  EXECUTE format('ALTER FUNCTION %s OWNER TO openetrm_security_owner',f);
  EXECUTE format('REVOKE ALL ON FUNCTION %s FROM PUBLIC',f);
 END LOOP;
END$$;

GRANT EXECUTE ON FUNCTION
 security.gas_storage_valuation_policy_status(uuid,uuid),
 security.gas_storage_valuation_policy_replay(uuid,jsonb),
 security.record_gas_storage_valuation_policy(uuid,jsonb,timestamptz),
 security.gas_storage_valuation_policy_history(uuid,uuid,integer,integer)
 TO openetrm_runtime;
GRANT EXECUTE ON FUNCTION
 security.read_gas_storage_valuation_policies(uuid,uuid[])
 TO openetrm_runtime,openetrm_risk_worker;
COMMIT;
