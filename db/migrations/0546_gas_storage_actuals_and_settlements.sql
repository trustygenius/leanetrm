-- module: gas
-- Commercial storage statements and monthly obligations. These are not
-- additional physical facility movements, bank payments or valuation inputs.
BEGIN;
SET LOCAL search_path=pg_catalog;
SET LOCAL lock_timeout='5s';
SELECT 1 FROM security.epoch WHERE id=true FOR UPDATE;
SELECT pg_advisory_xact_lock(730849102);

INSERT INTO security.permissions VALUES('PostGasStorageSettlements');
INSERT INTO security.roles VALUES(gen_random_uuid(),'gas_storage_settler','Commercial gas storage settlement');
INSERT INTO security.role_permissions SELECT id,p FROM security.roles
 CROSS JOIN unnest(ARRAY['ReadMarketData','ReadTrades','ReadGasOperations',
                         'ReadPhysical','ReadRecInventory','ReadGasOwnedHoldings','PostGasStorageSettlements'])p
 WHERE code='gas_storage_settler';

CREATE TABLE trading.gas_storage_actuals(
 catalog_id uuid NOT NULL,instrument_id uuid NOT NULL,plan_revision integer NOT NULL,
 id uuid NOT NULL,revision integer NOT NULL CHECK(revision>0),opening ref_data.exact_number NOT NULL,
 convention text NOT NULL CHECK(convention='gas_storage_all_in_statement_v1'),
 actor_id uuid NOT NULL REFERENCES security.principals(id),evidence text NOT NULL,
 publication_order integer NOT NULL,effective_at ref_data.instant NOT NULL,
 PRIMARY KEY(catalog_id,instrument_id,revision),UNIQUE(catalog_id,id),
 FOREIGN KEY(catalog_id,instrument_id,plan_revision) REFERENCES trading.gas_storage_plans(catalog_id,instrument_id,revision),
 FOREIGN KEY(catalog_id,publication_order) REFERENCES trading.publications(catalog_id,publication_order)
);
CREATE TABLE trading.gas_storage_actual_days(
 catalog_id uuid NOT NULL,instrument_id uuid NOT NULL,revision integer NOT NULL,ordinal integer NOT NULL,
 injection ref_data.exact_number NOT NULL CHECK(injection>=0),withdrawal ref_data.exact_number NOT NULL CHECK(withdrawal>=0),
 closing ref_data.exact_number NOT NULL,injection_price ref_data.exact_number,withdrawal_price ref_data.exact_number,
 PRIMARY KEY(catalog_id,instrument_id,revision,ordinal),
 FOREIGN KEY(catalog_id,instrument_id,revision) REFERENCES trading.gas_storage_actuals(catalog_id,instrument_id,revision),
 FOREIGN KEY(catalog_id,instrument_id,ordinal) REFERENCES trading.gas_storage_days(catalog_id,instrument_id,ordinal),
 CHECK(injection>0 OR injection_price IS NULL),CHECK(withdrawal>0 OR withdrawal_price IS NULL)
);
CREATE TABLE trading.gas_storage_settlements(
 catalog_id uuid NOT NULL,instrument_id uuid NOT NULL,actual_revision integer NOT NULL,
 id uuid NOT NULL,month_start date NOT NULL CHECK(extract(day FROM month_start)=1),revision integer NOT NULL CHECK(revision>0),
 convention text NOT NULL CHECK(convention='gas_storage_monthly_exact_v1'),
 payment_at ref_data.instant NOT NULL,commodity numeric NOT NULL,injection_charge numeric NOT NULL,
 withdrawal_charge numeric NOT NULL,capacity_charge numeric NOT NULL,net numeric NOT NULL,adjustment numeric NOT NULL,
 actor_id uuid NOT NULL REFERENCES security.principals(id),evidence text NOT NULL,
 publication_order integer NOT NULL,effective_at ref_data.instant NOT NULL,
 PRIMARY KEY(catalog_id,instrument_id,month_start,revision),UNIQUE(catalog_id,id),
 UNIQUE(catalog_id,instrument_id,month_start,actual_revision),
 FOREIGN KEY(catalog_id,instrument_id,actual_revision) REFERENCES trading.gas_storage_actuals(catalog_id,instrument_id,revision),
 FOREIGN KEY(catalog_id,publication_order) REFERENCES trading.publications(catalog_id,publication_order),
 CHECK(net=commodity+injection_charge+withdrawal_charge+capacity_charge)
);
CREATE TABLE trading.gas_storage_activity_requests(
 catalog_id uuid NOT NULL REFERENCES market_data.catalogs(id),actor_id uuid NOT NULL REFERENCES security.principals(id),
 operation_id uuid NOT NULL,kind text NOT NULL CHECK(kind IN('actuals','settlement')),
 command jsonb NOT NULL,outcome jsonb NOT NULL,PRIMARY KEY(catalog_id,actor_id,operation_id),
 publication_order integer NOT NULL,
 FOREIGN KEY(catalog_id,publication_order) REFERENCES trading.publications(catalog_id,publication_order)
);
DO $$DECLARE t text;BEGIN
 FOREACH t IN ARRAY ARRAY['gas_storage_actuals','gas_storage_actual_days','gas_storage_settlements','gas_storage_activity_requests'] LOOP
  EXECUTE format('ALTER TABLE trading.%I OWNER TO openetrm_security_owner',t);
  EXECUTE format('ALTER TABLE trading.%I ENABLE ROW LEVEL SECURITY',t);
  EXECUTE format('ALTER TABLE trading.%I FORCE ROW LEVEL SECURITY',t);
  EXECUTE format('CREATE POLICY internal_content ON trading.%I TO openetrm_security_owner USING(true) WITH CHECK(true)',t);
  EXECUTE format('CREATE TRIGGER immutable_record BEFORE UPDATE OR DELETE ON trading.%I FOR EACH ROW EXECUTE FUNCTION market_data.guard_knowledge_receipt()',t);
  EXECUTE format('REVOKE ALL ON trading.%I FROM PUBLIC,openetrm_runtime,openetrm_risk_worker',t);
 END LOOP;
END$$;

-- The storage booker does not implicitly acquire operator or posting authority.
CREATE FUNCTION security.gas_storage_activity_actor(catalog uuid,action text) RETURNS uuid
 LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog AS $$
DECLARE actor uuid;BEGIN
 actor=security.gas_storage_scope(catalog,false);
 IF security.trading_access(catalog,'ReadGasOperations') IS NOT TRUE
    OR pg_has_role(session_user,'openetrm_risk_worker','MEMBER')
    OR (action IS NOT NULL AND security.trading_access(catalog,CASE action
       WHEN 'actuals' THEN 'RecordGasOperations' WHEN 'settlement' THEN 'PostGasStorageSettlements' END) IS NOT TRUE)
 THEN RAISE EXCEPTION 'gas_storage_denied' USING ERRCODE='42501';END IF;
 RETURN actor;
END$$;

CREATE FUNCTION security.gas_storage_activity_status(catalog uuid,operation uuid,command_body jsonb) RETURNS jsonb
 LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog AS $$
DECLARE actor uuid;prior trading.gas_storage_activity_requests;BEGIN
 actor=security.gas_storage_activity_actor(catalog,NULL);
 SELECT * INTO prior FROM trading.gas_storage_activity_requests r WHERE(r.catalog_id,r.actor_id,r.operation_id)=(catalog,actor,operation);
 IF NOT FOUND THEN RETURN NULL;END IF;
 PERFORM security.gas_storage_activity_actor(catalog,prior.kind);
 IF security.current_write_context() IS NOT TRUE AND NOT security.trading_visible(catalog,prior.publication_order,
     (prior.command->>'effectiveAt')::timestamptz) THEN RETURN NULL;END IF;
 IF command_body IS NOT NULL AND prior.command IS DISTINCT FROM command_body THEN RAISE EXCEPTION 'gas_storage_request_conflict';END IF;
 RETURN prior.outcome;
END$$;

-- Exact native days, with decimal spellings normalized for fact identity.
CREATE FUNCTION trading.gas_storage_statement_days(a trading.gas_storage_actuals) RETURNS jsonb
 LANGUAGE sql STABLE SET search_path=pg_catalog AS $$
 SELECT jsonb_agg(jsonb_build_object('gasDay',d.gas_day,'injection',trim_scale(x.injection)::text,
   'withdrawal',trim_scale(x.withdrawal)::text,'closing',trim_scale(x.closing)::text,
   'injectionPrice',trim_scale(x.injection_price)::text,'withdrawalPrice',trim_scale(x.withdrawal_price)::text) ORDER BY x.ordinal)
 FROM trading.gas_storage_actual_days x JOIN trading.gas_storage_days d USING(catalog_id,instrument_id,ordinal)
 WHERE(x.catalog_id,x.instrument_id,x.revision)=(a.catalog_id,a.instrument_id,a.revision)
$$;

CREATE FUNCTION trading.gas_storage_record_actuals(h trading.gas_storage_contracts,body jsonb,actor uuid,effective timestamptz,publication integer)
 RETURNS jsonb LANGUAGE plpgsql SET search_path=pg_catalog AS $$
DECLARE s jsonb=body->'statement';item jsonb;d trading.gas_storage_days;plan trading.gas_storage_plans;
 previous trading.gas_storage_actuals;accepted trading.gas_storage_actuals;days jsonb='[]';opening_amount numeric;
 injected numeric;taken numeric;closing_amount numeric;buy numeric;sell numeric;changed boolean=false;BEGIN
 IF jsonb_typeof(s) IS DISTINCT FROM 'object' OR NOT s ?& ARRAY['convention','instrumentId','planId','quantity','currency','opening','days']
  OR s-ARRAY['convention','instrumentId','planId','quantity','currency','opening','days']<>'{}'
  OR s->>'convention' IS DISTINCT FROM 'gas_storage_all_in_statement_v1' OR (s->>'instrumentId')::uuid IS DISTINCT FROM h.instrument_id
  OR jsonb_typeof(s->'quantity')<>'string' OR jsonb_typeof(s->'currency')<>'string'
  OR s->>'quantity' IS DISTINCT FROM h.quantity_code OR s->>'currency' IS DISTINCT FROM h.currency_code
  OR jsonb_typeof(s->'opening')<>'string' OR jsonb_typeof(s->'days')<>'array' OR jsonb_array_length(s->'days') NOT BETWEEN 1 AND 1830
 THEN RAISE EXCEPTION 'gas_storage_input';END IF;
 SELECT * INTO plan FROM trading.gas_storage_plans p WHERE(p.catalog_id,p.instrument_id)=(h.catalog_id,h.instrument_id)
   AND p.effective_at<=effective AND p.id=(s->>'planId')::uuid;
 IF plan.id IS NULL THEN RAISE EXCEPTION 'gas_storage_actuals_stale';END IF;
 opening_amount=trading.gas_storage_number(s->>'opening');
 FOR d IN SELECT * FROM trading.gas_storage_days x WHERE(x.catalog_id,x.instrument_id)=(h.catalog_id,h.instrument_id)
   AND x.ordinal<jsonb_array_length(s->'days') ORDER BY x.ordinal LOOP
  item=s->'days'->d.ordinal;
  IF jsonb_typeof(item)<>'object' OR NOT item ?& ARRAY['gasDay','injection','withdrawal','closing','injectionPrice','withdrawalPrice']
    OR item-ARRAY['gasDay','injection','withdrawal','closing','injectionPrice','withdrawalPrice']<>'{}'
    OR jsonb_typeof(item->'injection')<>'string' OR jsonb_typeof(item->'withdrawal')<>'string' OR jsonb_typeof(item->'closing')<>'string'
    OR jsonb_typeof(item->'injectionPrice') NOT IN('string','null') OR jsonb_typeof(item->'withdrawalPrice') NOT IN('string','null')
  THEN RAISE EXCEPTION 'gas_storage_input';END IF;
  IF item->>'gasDay' IS DISTINCT FROM d.gas_day::text OR d.ends_at>effective THEN RAISE EXCEPTION 'gas_storage_statement';END IF;
  injected=trading.gas_storage_number(item->>'injection');taken=trading.gas_storage_number(item->>'withdrawal');
  closing_amount=trading.gas_storage_number(item->>'closing');
  buy=CASE WHEN item->>'injectionPrice' IS NOT NULL THEN trading.gas_storage_number(item->>'injectionPrice') END;
  sell=CASE WHEN item->>'withdrawalPrice' IS NOT NULL THEN trading.gas_storage_number(item->>'withdrawalPrice') END;
  IF injected<0 OR taken<0 OR (injected=0 AND buy IS NOT NULL) OR (taken=0 AND sell IS NOT NULL)
  THEN RAISE EXCEPTION 'gas_storage_statement';END IF;
  days=days||jsonb_build_array(jsonb_build_object('gasDay',d.gas_day,'injection',injected::text,'withdrawal',taken::text,
    'closing',closing_amount::text,'injectionPrice',buy::text,'withdrawalPrice',sell::text));
 END LOOP;
 IF jsonb_array_length(days)<>jsonb_array_length(s->'days') THEN RAISE EXCEPTION 'gas_storage_statement';END IF;
 SELECT * INTO accepted FROM trading.gas_storage_actuals a WHERE(a.catalog_id,a.instrument_id,a.plan_revision,a.effective_at,a.opening)=
   (h.catalog_id,h.instrument_id,plan.revision,effective,opening_amount) AND trading.gas_storage_statement_days(a)=days;
 IF NOT FOUND THEN
  SELECT * INTO previous FROM trading.gas_storage_actuals a WHERE(a.catalog_id,a.instrument_id)=(h.catalog_id,h.instrument_id)
   ORDER BY a.revision DESC LIMIT 1;
  IF coalesce(previous.revision,0)<>(body->>'expectedRevision')::integer OR previous.effective_at>effective
   OR EXISTS(SELECT FROM trading.gas_storage_plans p WHERE(p.catalog_id,p.instrument_id)=(h.catalog_id,h.instrument_id)
      AND p.effective_at<=effective AND p.revision>plan.revision)
   OR EXISTS(SELECT FROM trading.gas_storage_actual_days x WHERE(x.catalog_id,x.instrument_id,x.revision)=(h.catalog_id,h.instrument_id,previous.revision)
      AND x.ordinal>=jsonb_array_length(days))
  THEN RAISE EXCEPTION 'gas_storage_actuals_stale';END IF;
  INSERT INTO trading.gas_storage_actuals VALUES(h.catalog_id,h.instrument_id,plan.revision,gen_random_uuid(),
    coalesce(previous.revision,0)+1,opening_amount,s->>'convention',actor,body->>'evidence',publication,effective) RETURNING * INTO accepted;
  INSERT INTO trading.gas_storage_actual_days SELECT h.catalog_id,h.instrument_id,accepted.revision,(n-1)::integer,
    (v->>'injection')::numeric,(v->>'withdrawal')::numeric,(v->>'closing')::numeric,(v->>'injectionPrice')::numeric,(v->>'withdrawalPrice')::numeric
    FROM jsonb_array_elements(days) WITH ORDINALITY x(v,n);
  changed=true;
 END IF;
 RETURN jsonb_build_object('id',accepted.id,'revision',accepted.revision,'changed',changed);
END$$;

-- The database independently checks the reviewed amount against typed source
-- rows under the publication fence. No caller can supply a replacement fee,
-- multiplier, payment date or payable balance.
CREATE FUNCTION trading.gas_storage_post_month(h trading.gas_storage_contracts,body jsonb,actor uuid,effective timestamptz,publication integer)
 RETURNS jsonb LANGUAGE plpgsql SET search_path=pg_catalog AS $$
DECLARE a trading.gas_storage_actuals;previous trading.gas_storage_settlements;posted trading.gas_storage_settlements;
 first_day date=(body->>'month')::date;next_month date=(first_day+interval '1 month')::date;
 term record;balance numeric;factor numeric;gas numeric=0;in_fee numeric=0;out_fee numeric=0;capacity numeric;
 due timestamptz;total numeric;reviewed numeric;denominator numeric;changed boolean=false;BEGIN
 IF body->>'convention' IS DISTINCT FROM 'gas_storage_monthly_exact_v1' OR body->>'currency' IS DISTINCT FROM h.currency_code
  OR body->>'month' IS DISTINCT FROM to_char(first_day,'YYYY-MM-DD') OR first_day IS NULL OR extract(day FROM first_day)<>1
  OR first_day>=h.term_to OR next_month<=h.term_from OR jsonb_typeof(body->'expectedNet') IS DISTINCT FROM 'string'
  OR length(body->>'expectedNet')>256 OR body->>'expectedNet' !~ '^-?[0-9]+(\.[0-9]+|/[1-9][0-9]*)?$'
 THEN RAISE EXCEPTION 'gas_storage_input';END IF;
 reviewed=split_part(body->>'expectedNet','/',1)::numeric;
 denominator=coalesce(nullif(split_part(body->>'expectedNet','/',2),''),'1')::numeric;
 SELECT * INTO a FROM trading.gas_storage_actuals x WHERE(x.catalog_id,x.instrument_id,x.id)=
  (h.catalog_id,h.instrument_id,(body->>'actualsId')::uuid);
 IF a.id IS NULL OR a.effective_at>effective THEN RAISE EXCEPTION 'gas_storage_actuals_stale';END IF;
 SELECT * INTO posted FROM trading.gas_storage_settlements p
  WHERE(p.catalog_id,p.instrument_id,p.month_start,p.actual_revision)=(h.catalog_id,h.instrument_id,first_day,a.revision);
 IF FOUND THEN
  IF posted.effective_at>effective THEN RAISE EXCEPTION 'gas_storage_settlement_stale';END IF;
  IF posted.net*denominator<>reviewed THEN RAISE EXCEPTION 'gas_storage_settlement_value';END IF;
 ELSE
  IF EXISTS(SELECT FROM trading.gas_storage_actuals x WHERE(x.catalog_id,x.instrument_id)=(h.catalog_id,h.instrument_id)
    AND x.revision>a.revision) THEN RAISE EXCEPTION 'gas_storage_actuals_stale';END IF;
  SELECT * INTO previous FROM trading.gas_storage_settlements p WHERE(p.catalog_id,p.instrument_id,p.month_start)=
   (h.catalog_id,h.instrument_id,first_day) ORDER BY p.revision DESC LIMIT 1;
  IF coalesce(previous.revision,0)<>(body->>'expectedRevision')::integer OR previous.effective_at>effective
  THEN RAISE EXCEPTION 'gas_storage_settlement_stale';END IF;
  SELECT multiplier INTO STRICT factor FROM ref_data.quote_specifications q
   WHERE(q.catalog_id,q.revision_id,q.code,q.quantity_code,q.currency_code)=
    (h.reference_catalog_id,h.reference_revision_id,h.quote_code,h.quantity_code,h.currency_code);
  balance=a.opening;
  IF balance<>h.opening_inventory THEN RAISE EXCEPTION 'gas_storage_settlement_balance';END IF;
  FOR term IN SELECT d.gas_day,d.payment_at,d.ends_at,x.* FROM trading.gas_storage_days d
    LEFT JOIN trading.gas_storage_actual_days x ON(x.catalog_id,x.instrument_id,x.ordinal,x.revision)=(d.catalog_id,d.instrument_id,d.ordinal,a.revision)
    WHERE(d.catalog_id,d.instrument_id)=(h.catalog_id,h.instrument_id) AND d.gas_day<next_month ORDER BY d.ordinal LOOP
   IF term.ordinal IS NULL OR term.ends_at>effective THEN RAISE EXCEPTION 'gas_storage_settlement_incomplete';END IF;
   -- Cross multiplication preserves the exact fuel law even for recurring fractions.
   IF (term.injection>0 AND term.withdrawal>0)
    OR (balance+term.injection*(1-h.injection_fuel)-term.closing)*(1-h.withdrawal_fuel)<>term.withdrawal
    OR term.closing NOT BETWEEN h.minimum_inventory AND h.maximum_inventory
    OR (term.gas_day=h.term_to-1 AND term.closing NOT BETWEEN h.terminal_minimum AND h.terminal_maximum)
    OR NOT EXISTS(SELECT FROM trading.gas_storage_ratchets b WHERE(b.catalog_id,b.instrument_id)=(h.catalog_id,h.instrument_id)
      AND balance>=b.lower_inventory AND (balance<b.upper_inventory OR balance=b.upper_inventory AND balance=h.maximum_inventory)
      AND term.injection<=b.maximum_daily_injection AND term.withdrawal<=b.maximum_daily_withdrawal)
   THEN RAISE EXCEPTION 'gas_storage_settlement_balance';END IF;
   balance=term.closing;
   IF term.gas_day<first_day THEN CONTINUE;END IF;
   IF (term.injection>0 AND term.injection_price IS NULL) OR (term.withdrawal>0 AND term.withdrawal_price IS NULL)
    OR (due IS NOT NULL AND due<>term.payment_at)
   THEN RAISE EXCEPTION 'gas_storage_settlement_incomplete';END IF;
   due=term.payment_at;
   gas=gas+factor*(coalesce(term.withdrawal*term.withdrawal_price,0)-coalesce(term.injection*term.injection_price,0));
   in_fee=in_fee-factor*term.injection*h.injection_charge;
   out_fee=out_fee-factor*term.withdrawal*h.withdrawal_charge;
  END LOOP;
  IF due IS NULL THEN RAISE EXCEPTION 'gas_storage_settlement_incomplete';END IF;
  capacity=-factor*h.maximum_inventory*h.monthly_capacity_charge;
  total=gas+in_fee+out_fee+capacity;
  IF total*denominator<>reviewed THEN RAISE EXCEPTION 'gas_storage_settlement_value';END IF;
  INSERT INTO trading.gas_storage_settlements VALUES(h.catalog_id,h.instrument_id,a.revision,gen_random_uuid(),first_day,
   coalesce(previous.revision,0)+1,body->>'convention',due,gas,in_fee,out_fee,capacity,total,total-coalesce(previous.net,0),
   actor,body->>'evidence',publication,effective) RETURNING * INTO posted;
  changed=true;
 END IF;
 RETURN jsonb_build_object('id',posted.id,'revision',posted.revision,'changed',changed,'month',first_day,
  'actualsId',a.id,'net',trim_scale(posted.net)::text,'change',trim_scale(posted.adjustment)::text,'currency',h.currency_code,'paymentAt',posted.payment_at);
END$$;

CREATE FUNCTION security.record_gas_storage_activity(catalog uuid,body jsonb) RETURNS jsonb
 LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog AS $$
DECLARE actor uuid;action text=body->>'kind';operation uuid;trade uuid;effective timestamptz;result jsonb;
 h trading.gas_storage_contracts;publication integer;fields text[];BEGIN
 IF action IS NULL OR action NOT IN('actuals','settlement') OR jsonb_typeof(body)<>'object' THEN RAISE EXCEPTION 'gas_storage_input';END IF;
 actor=security.gas_storage_activity_actor(catalog,action);
 IF security.current_write_context() IS NOT TRUE THEN RAISE EXCEPTION 'historical_read_only';END IF;
 fields=ARRAY['kind','operationId','tradeId','expectedRevision','effectiveAt','evidence']||
  CASE WHEN action='actuals' THEN ARRAY['statement'] ELSE ARRAY['month','convention','actualsId','expectedNet','currency'] END;
 IF NOT body ?& fields OR body-fields<>'{}' OR jsonb_typeof(body->'expectedRevision')<>'number'
  OR body->>'expectedRevision' !~ '^(0|[1-9][0-9]{0,8})$' OR jsonb_typeof(body->'evidence')<>'string'
  OR length(body->>'evidence')>1024 OR body->>'evidence' !~ '[^[:space:]]' OR jsonb_typeof(body->'effectiveAt')<>'string'
  OR body->>'effectiveAt' !~ '^[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}(\.[0-9]{1,6})?Z$'
 THEN RAISE EXCEPTION 'gas_storage_input';END IF;
 operation=(body->>'operationId')::uuid;trade=(body->>'tradeId')::uuid;effective=(body->>'effectiveAt')::timestamptz;
 IF operation IS NULL OR trade IS NULL OR '00000000-0000-0000-0000-000000000000'::uuid IN(operation,trade)
  OR NOT isfinite(effective) OR effective>clock_timestamp()
 THEN RAISE EXCEPTION 'gas_storage_input';END IF;
 PERFORM pg_advisory_xact_lock(730849102);
 PERFORM security.gas_storage_activity_actor(catalog,action);
 result=security.gas_storage_activity_status(catalog,operation,body);
 IF result IS NOT NULL THEN RETURN result;END IF;
 SELECT s.* INTO h FROM trading.gas_storage_trade_revisions r JOIN trading.gas_storage_contracts s USING(catalog_id,instrument_id)
  WHERE(r.catalog_id,r.trade_id)=(catalog,trade) AND r.effective_at<=effective;
 IF h.instrument_id IS NULL OR trading.gas_storage_readable(h) IS NOT TRUE THEN RAISE EXCEPTION 'gas_storage_unavailable' USING ERRCODE='42501';END IF;
 SELECT coalesce(max(publication_order),0)+1 INTO publication FROM trading.publications WHERE catalog_id=catalog;
 -- A distinct request for an existing fact has its own knowledge time.
 INSERT INTO trading.publications VALUES(catalog,publication,pg_current_xact_id());
 result=CASE action WHEN 'actuals' THEN trading.gas_storage_record_actuals(h,body,actor,effective,publication)
   ELSE trading.gas_storage_post_month(h,body,actor,effective,publication) END;
 result=result||jsonb_build_object('operationId',operation,'kind',action,'tradeId',trade);
 INSERT INTO trading.gas_storage_activity_requests VALUES(catalog,actor,operation,action,body,result,publication);
 PERFORM security.gas_storage_activity_actor(catalog,action);
 RETURN result;
EXCEPTION WHEN invalid_text_representation OR invalid_datetime_format OR datetime_field_overflow OR numeric_value_out_of_range
 OR null_value_not_allowed OR check_violation OR foreign_key_violation OR invalid_parameter_value
 THEN RAISE EXCEPTION 'gas_storage_input';
END$$;

-- One selected statement, current monthly obligations and a bounded history.
-- The cursor applies only to history. Selecting older measurements never
-- changes which postings were in force at the certified cutoff.
CREATE FUNCTION security.read_gas_storage_activity(catalog uuid,trade uuid,selected uuid,before_publication integer)
 RETURNS jsonb LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog AS $$
DECLARE held jsonb;instrument uuid;current_revision integer;statement jsonb;payments jsonb;history jsonb;cursor_value integer;BEGIN
 PERFORM security.gas_storage_activity_actor(catalog,NULL);
 held=security.gas_storage_position_scope(catalog,ARRAY[]::uuid[],ARRAY[]::uuid[],ARRAY[trade]);
 IF jsonb_array_length(held)<>1 THEN RAISE EXCEPTION 'gas_storage_unavailable';END IF;
 instrument=(held->0->>'instrument_id')::uuid;
 SELECT max(a.revision) INTO current_revision FROM trading.gas_storage_actuals a
  WHERE(a.catalog_id,a.instrument_id)=(catalog,instrument) AND security.trading_visible(catalog,a.publication_order,a.effective_at);
 SELECT jsonb_build_object('id',a.id,'revision',a.revision,'effectiveAt',a.effective_at,'evidence',a.evidence,
   'actorId',a.actor_id,'publicationOrder',a.publication_order,
   'plan',jsonb_build_object('plan_id',p.id,'revision',p.revision,'flows',p.flows),
   'statement',jsonb_build_object('instrumentId',instrument,'planId',p.id,
    'convention',a.convention,'quantity',h.quantity_code,'currency',h.currency_code,'opening',trim_scale(a.opening)::text,
    'days',trading.gas_storage_statement_days(a)))
 INTO statement FROM trading.gas_storage_actuals a
 JOIN trading.gas_storage_contracts h USING(catalog_id,instrument_id)
 JOIN trading.gas_storage_plans p ON(p.catalog_id,p.instrument_id,p.revision)=(a.catalog_id,a.instrument_id,a.plan_revision)
 WHERE(a.catalog_id,a.instrument_id)=(catalog,instrument) AND CASE WHEN selected IS NULL THEN a.revision=current_revision ELSE a.id=selected END
  AND security.trading_visible(catalog,a.publication_order,a.effective_at) AND security.trading_visible(catalog,p.publication_order,p.effective_at);
 IF statement IS NULL AND (current_revision IS NOT NULL OR selected IS NOT NULL) THEN RAISE EXCEPTION 'gas_storage_unavailable';END IF;

 WITH visible AS MATERIALIZED(
  SELECT p.*,a.id AS actuals_id FROM trading.gas_storage_settlements p
  JOIN trading.gas_storage_actuals a ON(a.catalog_id,a.instrument_id,a.revision)=(p.catalog_id,p.instrument_id,p.actual_revision)
  WHERE(p.catalog_id,p.instrument_id)=(catalog,instrument) AND security.trading_visible(catalog,p.publication_order,p.effective_at)
    AND security.trading_visible(catalog,a.publication_order,a.effective_at)
 ), latest AS(
  SELECT DISTINCT ON(month_start) * FROM visible ORDER BY month_start,revision DESC
 ), events AS(
  SELECT 'actuals' AS kind,a.id,a.revision,a.actor_id,a.evidence,a.publication_order,a.effective_at,a.id AS actuals_id,
    NULL::date AS month_start,NULL::numeric AS net,NULL::numeric AS adjustment
  FROM trading.gas_storage_actuals a WHERE(a.catalog_id,a.instrument_id)=(catalog,instrument)
    AND security.trading_visible(catalog,a.publication_order,a.effective_at)
  UNION ALL
  SELECT 'settlement',p.id,p.revision,p.actor_id,p.evidence,p.publication_order,p.effective_at,p.actuals_id,
   p.month_start,p.net,p.adjustment FROM visible p
 ), page AS(
  SELECT *,row_number() OVER(ORDER BY publication_order DESC) AS n FROM events
   WHERE before_publication IS NULL OR publication_order<before_publication ORDER BY publication_order DESC LIMIT 51
 )
 SELECT (SELECT coalesce(jsonb_agg(jsonb_build_object('id',p.id,'month',p.month_start,'revision',p.revision,
   'actualsId',p.actuals_id,'requiresReview',p.actual_revision<>current_revision,'convention',p.convention,
   'effectiveAt',p.effective_at,'paymentAt',p.payment_at,'commodity',trim_scale(p.commodity)::text,
   'capacity',trim_scale(p.capacity_charge)::text,'injectionCharge',trim_scale(p.injection_charge)::text,
   'withdrawalCharge',trim_scale(p.withdrawal_charge)::text,'net',trim_scale(p.net)::text,'change',trim_scale(p.adjustment)::text)
    ORDER BY p.month_start),'[]') FROM latest p),
  coalesce(jsonb_agg(jsonb_build_object('kind',kind,'id',id,'revision',revision,'actorId',actor_id,'evidence',evidence,
   'publicationOrder',publication_order,'effectiveAt',effective_at,'actualsId',actuals_id,'month',month_start,
   'net',trim_scale(net)::text,'change',trim_scale(adjustment)::text) ORDER BY publication_order DESC) FILTER(WHERE n<=50),'[]'),
  CASE WHEN count(*)>50 THEN min(publication_order) FILTER(WHERE n<=50) END
 INTO payments,history,cursor_value FROM page;
 PERFORM security.gas_storage_activity_actor(catalog,NULL);
 RETURN jsonb_build_object('actuals',statement,'currentRevision',coalesce(current_revision,0),'settlements',payments,
  'history',history,'nextBeforePublication',cursor_value);
END$$;

DO $$DECLARE f regprocedure;BEGIN
 FOREACH f IN ARRAY ARRAY[
  'security.gas_storage_activity_actor(uuid,text)'::regprocedure,
  'security.gas_storage_activity_status(uuid,uuid,jsonb)'::regprocedure,
  'trading.gas_storage_statement_days(trading.gas_storage_actuals)'::regprocedure,
  'trading.gas_storage_record_actuals(trading.gas_storage_contracts,jsonb,uuid,timestamptz,integer)'::regprocedure,
  'trading.gas_storage_post_month(trading.gas_storage_contracts,jsonb,uuid,timestamptz,integer)'::regprocedure,
  'security.record_gas_storage_activity(uuid,jsonb)'::regprocedure,
  'security.read_gas_storage_activity(uuid,uuid,uuid,integer)'::regprocedure] LOOP
  EXECUTE format('ALTER FUNCTION %s OWNER TO openetrm_security_owner',f);
  EXECUTE format('REVOKE ALL ON FUNCTION %s FROM PUBLIC,openetrm_runtime,openetrm_risk_worker',f);
 END LOOP;
END$$;
GRANT EXECUTE ON FUNCTION security.gas_storage_activity_status(uuid,uuid,jsonb),
 security.record_gas_storage_activity(uuid,jsonb),security.read_gas_storage_activity(uuid,uuid,uuid,integer) TO openetrm_runtime;
COMMIT;
