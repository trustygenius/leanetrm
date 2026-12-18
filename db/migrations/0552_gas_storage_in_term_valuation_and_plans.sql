-- module: gas
-- Started-term commercial gas storage valuation actuals-head reads and explicit
-- in-term forward plan revisions (D606):
--   1. Adds nullable actual_revision FK on trading.gas_storage_plans pinning
--      in-term plan revisions to the exact D600 actuals head they branched from.
--   2. Exposes actual_revision on security.read_gas_storage_positions plan output.
--   3. Adds security.read_gas_storage_actuals_heads(uuid, uuid[]) granted to
--      openetrm_runtime and openetrm_risk_worker under certified D375 visibility.
--   4. Extends security.record_gas_storage_plan(uuid, jsonb, timestamptz) to
--      admit explicit convention 'gas_storage_in_term_plan_v1' while preserving
--      the gas_storage_started refusal on pre-term 'gas_storage_plan_v1'.
BEGIN;
SET LOCAL search_path=pg_catalog;
SET LOCAL lock_timeout='5s';
SELECT 1 FROM security.epoch WHERE id=true FOR UPDATE;
SELECT pg_advisory_xact_lock(730849102);

ALTER TABLE trading.gas_storage_plans
 ADD COLUMN actual_revision integer,
 ADD CONSTRAINT gas_storage_plans_actual_revision_fkey
  FOREIGN KEY(catalog_id,instrument_id,actual_revision)
  REFERENCES trading.gas_storage_actuals(catalog_id,instrument_id,revision);

DO $$DECLARE definition text; before text='''effective_at'',p.effective_at,''flows'',p.flows)'; BEGIN
 definition=pg_get_functiondef('security.read_gas_storage_positions(uuid,uuid[],uuid[],uuid[])'::regprocedure);
 IF(length(definition)-length(replace(definition,before,'')))/length(before)<>1 THEN
  RAISE EXCEPTION 'gas_storage_positions_plan_predecessor';
 END IF;
 EXECUTE replace(definition,before,'''effective_at'',p.effective_at,''actual_revision'',p.actual_revision,''flows'',p.flows)');
END$$;

-- Latest visible D600 operator actuals head (volumetric schedule only) per gas storage
-- instrument under the certified D375 knowledge context.
-- Callable by both openetrm_runtime and openetrm_risk_worker.
CREATE FUNCTION security.read_gas_storage_actuals_heads(catalog uuid,instruments uuid[]) RETURNS jsonb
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
   'instrumentId',a.instrument_id,
   'actualsId',a.id,
   'revision',a.revision,
   'planRevision',a.plan_revision,
   'convention',a.convention,
   'opening',trim_scale(a.opening)::text,
   'effectiveAt',a.effective_at,
   'publicationOrder',a.publication_order,
   'days',(SELECT coalesce(jsonb_agg(jsonb_build_object(
     'ordinal',x.ordinal,
     'gasDay',d.gas_day,
     'injection',trim_scale(x.injection)::text,
     'withdrawal',trim_scale(x.withdrawal)::text,
     'closing',trim_scale(x.closing)::text) ORDER BY x.ordinal),'[]')
    FROM trading.gas_storage_actual_days x
    JOIN trading.gas_storage_days d USING(catalog_id,instrument_id,ordinal)
    WHERE(x.catalog_id,x.instrument_id,x.revision)=(a.catalog_id,a.instrument_id,a.revision))) ORDER BY a.instrument_id),'[]')
  INTO result
  FROM (
   SELECT DISTINCT ON (ac.instrument_id) ac.*
   FROM trading.gas_storage_actuals ac
   JOIN trading.gas_storage_trade_revisions r ON(r.catalog_id,r.instrument_id)=(ac.catalog_id,ac.instrument_id)
   JOIN trading.books b ON(b.catalog_id,b.id)=(r.catalog_id,r.book_id)
   JOIN trading.portfolios pt ON(pt.catalog_id,pt.id)=(b.catalog_id,b.portfolio_id)
   JOIN trading.gas_storage_contracts h ON(h.catalog_id,h.instrument_id)=(ac.catalog_id,ac.instrument_id)
   WHERE ac.catalog_id=catalog
    AND ac.instrument_id=ANY(instruments)
    AND trading.gas_storage_readable(h) IS TRUE
    AND security.trading_visible(r.catalog_id,r.publication_order,r.effective_at)
    AND security.trading_visible(b.catalog_id,b.publication_order,b.effective_at)
    AND security.trading_visible(pt.catalog_id,pt.publication_order,pt.effective_at)
    AND security.trading_visible(ac.catalog_id,ac.publication_order,ac.effective_at)
   ORDER BY ac.instrument_id,ac.revision DESC
  ) a;

 PERFORM security.gas_storage_scope(catalog,false);
 RETURN result;
END$$;

-- Records either a pre-term plan ('gas_storage_plan_v1', before first gas day starts)
-- or an explicit started-term plan revision ('gas_storage_in_term_plan_v1') whose completed
-- days match the pinned breach-free D600 actuals head verbatim.
CREATE OR REPLACE FUNCTION security.record_gas_storage_plan(catalog uuid,body jsonb,effective timestamptz) RETURNS jsonb
 LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog SET TimeZone='UTC' AS $$
DECLARE actor uuid;operation uuid;trade uuid;instrument uuid;convention text;source jsonb;item jsonb;outcome jsonb;
 prior trading.gas_storage_requests;head trading.gas_storage_plans;contract trading.gas_storage_contracts;
 actual_rec trading.gas_storage_actuals;actuals_id uuid;actual_rev integer;term_row record;balance numeric;
 days integer;completed_count integer=0;ordinal integer=0;injected numeric;taken numeric;step numeric;
 flows jsonb='[]';publication integer;plan uuid;new_rev integer;
BEGIN
 actor=security.gas_storage_scope(catalog,true);
 IF effective IS NULL OR NOT isfinite(effective) OR effective>clock_timestamp() OR body IS NULL
  OR jsonb_typeof(body) IS DISTINCT FROM 'object' OR pg_column_size(body)>1048576
  OR jsonb_typeof(body->'convention') IS DISTINCT FROM 'string'
 THEN RAISE EXCEPTION 'gas_storage_input';END IF;
 convention=body->>'convention';
 IF convention='gas_storage_plan_v1' THEN
  IF trading.rec_keys(body,ARRAY['operationId','convention','tradeId','expectedRevision','reason','source','days']) IS NOT TRUE
   OR EXISTS(SELECT 1 FROM jsonb_each(body)e WHERE jsonb_typeof(e.value) IS DISTINCT FROM CASE
    WHEN e.key='days' THEN 'array' WHEN e.key='source' THEN 'object' WHEN e.key='expectedRevision' THEN 'number' ELSE 'string' END)
  THEN RAISE EXCEPTION 'gas_storage_input';END IF;
 ELSIF convention='gas_storage_in_term_plan_v1' THEN
  IF trading.rec_keys(body,ARRAY['operationId','convention','tradeId','expectedRevision','reason','source','days','actualsId']) IS NOT TRUE
   OR EXISTS(SELECT 1 FROM jsonb_each(body)e WHERE
    CASE e.key
     WHEN 'days' THEN jsonb_typeof(e.value) IS DISTINCT FROM 'array'
     WHEN 'source' THEN jsonb_typeof(e.value) IS DISTINCT FROM 'object'
     WHEN 'expectedRevision' THEN jsonb_typeof(e.value) IS DISTINCT FROM 'number'
     WHEN 'actualsId' THEN jsonb_typeof(e.value) NOT IN('string','null')
     ELSE jsonb_typeof(e.value) IS DISTINCT FROM 'string' END)
  THEN RAISE EXCEPTION 'gas_storage_input';END IF;
 ELSE
  RAISE EXCEPTION 'gas_storage_input';
 END IF;
 IF body->>'expectedRevision' !~ '^(0|[1-9][0-9]{0,8})$'
  OR nullif(btrim(body->>'reason'),'') IS NULL OR length(body->>'reason')>500
  OR jsonb_array_length(body->'days') NOT BETWEEN 1 AND 1830
 THEN RAISE EXCEPTION 'gas_storage_input';END IF;
 source=body->'source';
 IF trading.rec_keys(source,ARRAY['kind','inventoryStep']) IS NOT TRUE OR jsonb_typeof(source->'kind') IS DISTINCT FROM 'string'
  OR source->>'kind' NOT IN('supplied','gas_storage_inventory_lattice_search_v1','gas_storage_inventory_range_search_v2')
  OR(source->>'kind'='supplied')<>(jsonb_typeof(source->'inventoryStep')='null') OR jsonb_typeof(source->'inventoryStep') NOT IN('null','string')
 THEN RAISE EXCEPTION 'gas_storage_input';END IF;
 IF source->>'kind'<>'supplied' THEN step=trading.gas_storage_number(source->>'inventoryStep');IF step<=0 THEN RAISE EXCEPTION 'gas_storage_input';END IF;END IF;
 operation=(body->>'operationId')::uuid;trade=(body->>'tradeId')::uuid;
 IF '00000000-0000-0000-0000-000000000000'::uuid IN(operation,trade) THEN RAISE EXCEPTION 'gas_storage_input';END IF;
 PERFORM pg_advisory_xact_lock(730849102);PERFORM security.gas_storage_scope(catalog,true);
 SELECT * INTO prior FROM trading.gas_storage_requests WHERE(catalog_id,actor_id,operation_id)=(catalog,actor,operation);
 IF FOUND THEN IF prior.kind<>'plan' OR prior.command IS DISTINCT FROM body THEN RAISE EXCEPTION 'gas_storage_request_conflict';END IF;RETURN prior.outcome;END IF;
 SELECT h.* INTO contract FROM trading.gas_storage_trade_revisions r JOIN trading.gas_storage_contracts h USING(catalog_id,instrument_id)
  WHERE(r.catalog_id,r.trade_id)=(catalog,trade) AND r.effective_at<=effective ORDER BY r.revision DESC LIMIT 1;
 IF contract.instrument_id IS NULL OR trading.gas_storage_readable(contract) IS NOT TRUE THEN RAISE EXCEPTION 'gas_storage_unavailable' USING ERRCODE='42501';END IF;
 instrument=contract.instrument_id;
 SELECT count(*) INTO days FROM trading.gas_storage_days d WHERE(d.catalog_id,d.instrument_id)=(catalog,instrument);
 IF convention='gas_storage_plan_v1' THEN
  IF EXISTS(SELECT 1 FROM trading.gas_storage_days d WHERE(d.catalog_id,d.instrument_id,d.ordinal)=(catalog,instrument,0) AND d.starts_at<=effective)
  THEN RAISE EXCEPTION 'gas_storage_started';END IF;
 ELSE
  IF NOT EXISTS(SELECT 1 FROM trading.gas_storage_days d WHERE(d.catalog_id,d.instrument_id,d.ordinal)=(catalog,instrument,0) AND d.starts_at<=effective)
  THEN RAISE EXCEPTION 'gas_storage_input';END IF;
  IF NOT EXISTS(SELECT 1 FROM trading.gas_storage_days d WHERE(d.catalog_id,d.instrument_id)=(catalog,instrument) AND d.ends_at>effective)
  THEN RAISE EXCEPTION 'gas_storage_matured';END IF;
 END IF;
 IF jsonb_array_length(body->'days')<>days THEN RAISE EXCEPTION 'gas_storage_plan';END IF;
 FOR item IN SELECT value FROM jsonb_array_elements(body->'days') LOOP
  IF trading.rec_keys(item,ARRAY['gasDay','injection','withdrawal']) IS NOT TRUE
   OR EXISTS(SELECT 1 FROM jsonb_each(item)e WHERE jsonb_typeof(e.value) IS DISTINCT FROM 'string')
   OR item->>'gasDay' !~ '^[0-9]{4}-[0-9]{2}-[0-9]{2}$' THEN RAISE EXCEPTION 'gas_storage_input';END IF;
  injected=trading.gas_storage_number(item->>'injection');taken=trading.gas_storage_number(item->>'withdrawal');
  IF(item->>'gasDay')::date<>contract.term_from+ordinal OR injected<0 OR taken<0 OR injected>=1e15 OR taken>=1e15 OR(injected>0 AND taken>0)
  THEN RAISE EXCEPTION 'gas_storage_plan';END IF;
  flows=flows||jsonb_build_array(jsonb_build_array(trim_scale(injected)::text,trim_scale(taken)::text));ordinal=ordinal+1;
 END LOOP;
 IF convention='gas_storage_in_term_plan_v1' THEN
  SELECT count(*) INTO completed_count FROM trading.gas_storage_days d
   WHERE(d.catalog_id,d.instrument_id)=(catalog,instrument) AND d.ends_at<=effective;
  IF completed_count=0 THEN
   IF jsonb_typeof(body->'actualsId') IS DISTINCT FROM 'null' THEN RAISE EXCEPTION 'gas_storage_actuals_stale';END IF;
   actual_rev=NULL;
  ELSE
   IF jsonb_typeof(body->'actualsId') IS DISTINCT FROM 'string' THEN RAISE EXCEPTION 'gas_storage_actuals_missing';END IF;
   actuals_id=(body->>'actualsId')::uuid;
   IF actuals_id='00000000-0000-0000-0000-000000000000'::uuid THEN RAISE EXCEPTION 'gas_storage_input';END IF;
   SELECT * INTO actual_rec FROM trading.gas_storage_actuals a
    WHERE(a.catalog_id,a.instrument_id,a.id)=(catalog,instrument,actuals_id);
   IF actual_rec.id IS NULL OR actual_rec.effective_at>effective THEN RAISE EXCEPTION 'gas_storage_actuals_stale';END IF;
   balance=actual_rec.opening;
   IF balance<>contract.opening_inventory THEN RAISE EXCEPTION 'gas_storage_actuals_breach';END IF;
   FOR term_row IN
    SELECT d.ordinal,d.gas_day,x.ordinal AS actual_ordinal,x.injection,x.withdrawal,x.closing
    FROM trading.gas_storage_days d
    LEFT JOIN trading.gas_storage_actual_days x
     ON(x.catalog_id,x.instrument_id,x.revision,x.ordinal)=(d.catalog_id,d.instrument_id,actual_rec.revision,d.ordinal)
    WHERE(d.catalog_id,d.instrument_id)=(catalog,instrument) AND d.ordinal<completed_count
    ORDER BY d.ordinal
   LOOP
    IF term_row.actual_ordinal IS NULL THEN RAISE EXCEPTION 'gas_storage_actuals_missing';END IF;
    IF(term_row.injection>0 AND term_row.withdrawal>0)
     OR(balance+term_row.injection*(1-contract.injection_fuel)-term_row.closing)*(1-contract.withdrawal_fuel)<>term_row.withdrawal
     OR term_row.closing NOT BETWEEN contract.minimum_inventory AND contract.maximum_inventory
     OR NOT EXISTS(SELECT FROM trading.gas_storage_ratchets b WHERE(b.catalog_id,b.instrument_id)=(catalog,instrument)
       AND balance>=b.lower_inventory AND(balance<b.upper_inventory OR balance=b.upper_inventory AND balance=contract.maximum_inventory)
       AND term_row.injection<=b.maximum_daily_injection AND term_row.withdrawal<=b.maximum_daily_withdrawal)
    THEN RAISE EXCEPTION 'gas_storage_actuals_breach';END IF;
    IF(flows->term_row.ordinal->>0)::numeric<>term_row.injection
     OR(flows->term_row.ordinal->>1)::numeric<>term_row.withdrawal
    THEN RAISE EXCEPTION 'gas_storage_in_term_plan_breach';END IF;
    balance=term_row.closing;
   END LOOP;
   actual_rev=actual_rec.revision;
  END IF;
 END IF;
 SELECT (candidate.plan).* INTO head
 FROM (SELECT p AS plan FROM trading.gas_storage_plans p
       WHERE(p.catalog_id,p.instrument_id)=(catalog,instrument)) candidate
 WHERE (candidate.plan).flows=flows
   AND ((candidate.plan).source,(candidate.plan).inventory_step,(candidate.plan).effective_at,(candidate.plan).actual_revision)
       IS NOT DISTINCT FROM (source->>'kind',step,effective,actual_rev)
 ORDER BY (candidate.plan).revision LIMIT 1;
 IF FOUND THEN
  outcome=jsonb_build_object('operationId',operation,'tradeId',trade,'planId',head.id,'revision',head.revision,'changed',false);
  IF convention='gas_storage_in_term_plan_v1' THEN
   outcome=outcome||jsonb_build_object('actualRevision',head.actual_revision);
  END IF;
 ELSE
  IF actual_rev IS NOT NULL AND EXISTS(SELECT 1 FROM trading.gas_storage_actuals a
    WHERE(a.catalog_id,a.instrument_id)=(catalog,instrument) AND a.revision>actual_rev)
  THEN RAISE EXCEPTION 'gas_storage_actuals_stale';END IF;
  SELECT p.* INTO head FROM trading.gas_storage_plans p
  WHERE(p.catalog_id,p.instrument_id)=(catalog,instrument) ORDER BY p.revision DESC LIMIT 1;
  IF coalesce(head.revision,0)<>(body->>'expectedRevision')::integer THEN RAISE EXCEPTION 'gas_storage_plan_stale';END IF;
  IF head.effective_at>effective THEN RAISE EXCEPTION 'gas_storage_plan_time';END IF;
  SELECT coalesce(max(publication_order),0)+1 INTO publication FROM trading.publications WHERE catalog_id=catalog;
  INSERT INTO trading.publications VALUES(catalog,publication,pg_current_xact_id());
  plan=gen_random_uuid();new_rev=coalesce(head.revision,0)+1;
  INSERT INTO trading.gas_storage_plans(catalog_id,instrument_id,revision,id,operation_id,source,inventory_step,flows,actor_id,publication_order,effective_at,actual_revision)
   VALUES(catalog,instrument,new_rev,plan,operation,source->>'kind',step,flows,actor,publication,effective,actual_rev);
  INSERT INTO trading.gas_storage_plan_days SELECT catalog,instrument,new_rev,(x.n-1)::integer,(x.value->>0)::numeric,(x.value->>1)::numeric
   FROM jsonb_array_elements(flows) WITH ORDINALITY x(value,n);
  outcome=jsonb_build_object('operationId',operation,'tradeId',trade,'planId',plan,'revision',new_rev,'changed',true);
  IF convention='gas_storage_in_term_plan_v1' THEN
   outcome=outcome||jsonb_build_object('actualRevision',actual_rev);
  END IF;
 END IF;
 INSERT INTO trading.gas_storage_requests VALUES(catalog,actor,operation,'plan',body,outcome);
 PERFORM security.gas_storage_scope(catalog,true);
 IF trading.gas_storage_readable(contract) IS NOT TRUE THEN RAISE EXCEPTION 'gas_storage_denied' USING ERRCODE='42501';END IF;
 RETURN outcome;
EXCEPTION WHEN invalid_text_representation OR invalid_datetime_format OR datetime_field_overflow OR numeric_value_out_of_range OR null_value_not_allowed
  OR check_violation OR foreign_key_violation THEN RAISE EXCEPTION 'gas_storage_input';
END$$;

ALTER FUNCTION security.read_gas_storage_actuals_heads(uuid,uuid[]) OWNER TO openetrm_security_owner;
REVOKE ALL ON FUNCTION security.read_gas_storage_actuals_heads(uuid,uuid[]) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION security.read_gas_storage_actuals_heads(uuid,uuid[]) TO openetrm_runtime,openetrm_risk_worker;

ALTER FUNCTION security.record_gas_storage_plan(uuid,jsonb,timestamptz) OWNER TO openetrm_security_owner;
REVOKE ALL ON FUNCTION security.record_gas_storage_plan(uuid,jsonb,timestamptz) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION security.record_gas_storage_plan(uuid,jsonb,timestamptz) TO openetrm_runtime;
COMMIT;
