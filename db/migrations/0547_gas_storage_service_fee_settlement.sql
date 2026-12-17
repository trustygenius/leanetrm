-- module: gas
-- D601: Explicit service-fee-only volumetric statement and monthly settlement conventions
-- for leased commercial gas storage contracts (capacity + injection + withdrawal fees,
-- zero commodity cash on the operator statement), alongside D600 bundled settlement.
BEGIN;
SET LOCAL search_path=pg_catalog;
SET LOCAL lock_timeout='5s';
SELECT 1 FROM security.epoch WHERE id=true FOR UPDATE;
SELECT pg_advisory_xact_lock(730849102);

DO $$DECLARE c record;BEGIN
 FOR c IN SELECT conrelid::regclass AS tbl,conname FROM pg_constraint
   WHERE conrelid IN('trading.gas_storage_actuals'::regclass,'trading.gas_storage_settlements'::regclass)
     AND contype='c' AND pg_get_constraintdef(oid) LIKE '%convention%' LOOP
  EXECUTE format('ALTER TABLE %s DROP CONSTRAINT %I',c.tbl,c.conname);
 END LOOP;
END$$;

ALTER TABLE trading.gas_storage_actuals
 ADD CONSTRAINT gas_storage_actuals_convention_v2_check
 CHECK(convention IN('gas_storage_all_in_statement_v1','gas_storage_volume_statement_v1'));

ALTER TABLE trading.gas_storage_settlements
 ADD CONSTRAINT gas_storage_settlements_convention_v2_check
 CHECK(convention IN('gas_storage_monthly_exact_v1','gas_storage_monthly_service_fees_v1')),
 ADD CONSTRAINT gas_storage_settlements_service_fee_commodity_check
 CHECK(convention<>'gas_storage_monthly_service_fees_v1' OR commodity=0);

CREATE OR REPLACE FUNCTION trading.gas_storage_record_actuals(h trading.gas_storage_contracts,body jsonb,actor uuid,effective timestamptz,publication integer)
 RETURNS jsonb LANGUAGE plpgsql SET search_path=pg_catalog AS $$
DECLARE s jsonb=body->'statement';item jsonb;d trading.gas_storage_days;plan trading.gas_storage_plans;
 previous trading.gas_storage_actuals;accepted trading.gas_storage_actuals;days jsonb='[]';opening_amount numeric;
 injected numeric;taken numeric;closing_amount numeric;buy numeric;sell numeric;changed boolean=false;
 statement_convention text;is_volume_only boolean;BEGIN
 IF jsonb_typeof(s) IS DISTINCT FROM 'object' OR NOT s ?& ARRAY['convention','instrumentId','planId','quantity','currency','opening','days']
  OR s-ARRAY['convention','instrumentId','planId','quantity','currency','opening','days']<>'{}'
  OR s->>'convention' NOT IN('gas_storage_all_in_statement_v1','gas_storage_volume_statement_v1')
  OR (s->>'instrumentId')::uuid IS DISTINCT FROM h.instrument_id
  OR jsonb_typeof(s->'quantity')<>'string' OR jsonb_typeof(s->'currency')<>'string'
  OR s->>'quantity' IS DISTINCT FROM h.quantity_code OR s->>'currency' IS DISTINCT FROM h.currency_code
  OR jsonb_typeof(s->'opening')<>'string' OR jsonb_typeof(s->'days')<>'array' OR jsonb_array_length(s->'days') NOT BETWEEN 1 AND 1830
 THEN RAISE EXCEPTION 'gas_storage_input';END IF;
 statement_convention=s->>'convention';
 is_volume_only=(statement_convention='gas_storage_volume_statement_v1');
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
    OR (is_volume_only AND (buy IS NOT NULL OR sell IS NOT NULL))
  THEN RAISE EXCEPTION 'gas_storage_statement';END IF;
  days=days||jsonb_build_array(jsonb_build_object('gasDay',d.gas_day,'injection',injected::text,'withdrawal',taken::text,
    'closing',closing_amount::text,'injectionPrice',buy::text,'withdrawalPrice',sell::text));
 END LOOP;
 IF jsonb_array_length(days)<>jsonb_array_length(s->'days') THEN RAISE EXCEPTION 'gas_storage_statement';END IF;
 SELECT * INTO accepted FROM trading.gas_storage_actuals a
  WHERE(a.catalog_id,a.instrument_id,a.plan_revision,a.effective_at,a.opening,a.convention)=
   (h.catalog_id,h.instrument_id,plan.revision,effective,opening_amount,statement_convention)
   AND trading.gas_storage_statement_days(a)=days;
 IF NOT FOUND THEN
  SELECT * INTO previous FROM trading.gas_storage_actuals a WHERE(a.catalog_id,a.instrument_id)=(h.catalog_id,h.instrument_id)
   ORDER BY a.revision DESC LIMIT 1;
  IF previous.id IS NOT NULL AND previous.convention IS DISTINCT FROM statement_convention
  THEN RAISE EXCEPTION 'gas_storage_settlement_convention';END IF;
  IF coalesce(previous.revision,0)<>(body->>'expectedRevision')::integer OR previous.effective_at>effective
   OR EXISTS(SELECT FROM trading.gas_storage_plans p WHERE(p.catalog_id,p.instrument_id)=(h.catalog_id,h.instrument_id)
      AND p.effective_at<=effective AND p.revision>plan.revision)
   OR EXISTS(SELECT FROM trading.gas_storage_actual_days x WHERE(x.catalog_id,x.instrument_id,x.revision)=(h.catalog_id,h.instrument_id,previous.revision)
      AND x.ordinal>=jsonb_array_length(days))
  THEN RAISE EXCEPTION 'gas_storage_actuals_stale';END IF;
  INSERT INTO trading.gas_storage_actuals VALUES(h.catalog_id,h.instrument_id,plan.revision,gen_random_uuid(),
    coalesce(previous.revision,0)+1,opening_amount,statement_convention,actor,body->>'evidence',publication,effective) RETURNING * INTO accepted;
  INSERT INTO trading.gas_storage_actual_days SELECT h.catalog_id,h.instrument_id,accepted.revision,(n-1)::integer,
    (v->>'injection')::numeric,(v->>'withdrawal')::numeric,(v->>'closing')::numeric,(v->>'injectionPrice')::numeric,(v->>'withdrawalPrice')::numeric
    FROM jsonb_array_elements(days) WITH ORDINALITY x(v,n);
  changed=true;
 END IF;
 RETURN jsonb_build_object('id',accepted.id,'revision',accepted.revision,'changed',changed);
END$$;

CREATE OR REPLACE FUNCTION trading.gas_storage_post_month(h trading.gas_storage_contracts,body jsonb,actor uuid,effective timestamptz,publication integer)
 RETURNS jsonb LANGUAGE plpgsql SET search_path=pg_catalog AS $$
DECLARE a trading.gas_storage_actuals;previous trading.gas_storage_settlements;posted trading.gas_storage_settlements;
 first_day date=(body->>'month')::date;next_month date=(first_day+interval '1 month')::date;
 term record;balance numeric;factor numeric;gas numeric=0;in_fee numeric=0;out_fee numeric=0;capacity numeric;
 due timestamptz;total numeric;reviewed numeric;denominator numeric;changed boolean=false;
 settle_convention text=body->>'convention';is_service_fee boolean;BEGIN
 IF settle_convention IS NULL OR settle_convention NOT IN('gas_storage_monthly_exact_v1','gas_storage_monthly_service_fees_v1')
  OR body->>'currency' IS DISTINCT FROM h.currency_code
  OR body->>'month' IS DISTINCT FROM to_char(first_day,'YYYY-MM-DD') OR first_day IS NULL OR extract(day FROM first_day)<>1
  OR first_day>=h.term_to OR next_month<=h.term_from OR jsonb_typeof(body->'expectedNet') IS DISTINCT FROM 'string'
  OR length(body->>'expectedNet')>256 OR body->>'expectedNet' !~ '^-?[0-9]+(\.[0-9]+|/[1-9][0-9]*)?$'
 THEN RAISE EXCEPTION 'gas_storage_input';END IF;
 is_service_fee=(settle_convention='gas_storage_monthly_service_fees_v1');
 reviewed=split_part(body->>'expectedNet','/',1)::numeric;
 denominator=coalesce(nullif(split_part(body->>'expectedNet','/',2),''),'1')::numeric;
 SELECT * INTO a FROM trading.gas_storage_actuals x WHERE(x.catalog_id,x.instrument_id,x.id)=
  (h.catalog_id,h.instrument_id,(body->>'actualsId')::uuid);
 IF a.id IS NULL OR a.effective_at>effective THEN RAISE EXCEPTION 'gas_storage_actuals_stale';END IF;
 IF (is_service_fee AND a.convention IS DISTINCT FROM 'gas_storage_volume_statement_v1')
  OR (NOT is_service_fee AND a.convention IS DISTINCT FROM 'gas_storage_all_in_statement_v1')
 THEN RAISE EXCEPTION 'gas_storage_settlement_convention';END IF;
 SELECT * INTO posted FROM trading.gas_storage_settlements p
  WHERE(p.catalog_id,p.instrument_id,p.month_start,p.actual_revision)=(h.catalog_id,h.instrument_id,first_day,a.revision);
 IF FOUND THEN
  IF posted.convention IS DISTINCT FROM settle_convention THEN RAISE EXCEPTION 'gas_storage_settlement_convention';END IF;
  IF posted.effective_at>effective THEN RAISE EXCEPTION 'gas_storage_settlement_stale';END IF;
  IF posted.net*denominator<>reviewed THEN RAISE EXCEPTION 'gas_storage_settlement_value';END IF;
 ELSE
  IF EXISTS(SELECT FROM trading.gas_storage_actuals x WHERE(x.catalog_id,x.instrument_id)=(h.catalog_id,h.instrument_id)
    AND x.revision>a.revision) THEN RAISE EXCEPTION 'gas_storage_actuals_stale';END IF;
  SELECT * INTO previous FROM trading.gas_storage_settlements p WHERE(p.catalog_id,p.instrument_id,p.month_start)=
   (h.catalog_id,h.instrument_id,first_day) ORDER BY p.revision DESC LIMIT 1;
  IF (previous.id IS NOT NULL AND previous.convention IS DISTINCT FROM settle_convention)
   OR EXISTS(SELECT 1 FROM trading.gas_storage_settlements p WHERE(p.catalog_id,p.instrument_id)=(h.catalog_id,h.instrument_id)
    AND p.convention IS DISTINCT FROM settle_convention)
  THEN RAISE EXCEPTION 'gas_storage_settlement_convention';END IF;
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
   IF due IS NOT NULL AND due<>term.payment_at THEN RAISE EXCEPTION 'gas_storage_settlement_incomplete';END IF;
   IF is_service_fee THEN
    IF term.injection_price IS NOT NULL OR term.withdrawal_price IS NOT NULL THEN RAISE EXCEPTION 'gas_storage_statement';END IF;
   ELSE
    IF (term.injection>0 AND term.injection_price IS NULL) OR (term.withdrawal>0 AND term.withdrawal_price IS NULL)
    THEN RAISE EXCEPTION 'gas_storage_settlement_incomplete';END IF;
    gas=gas+factor*(coalesce(term.withdrawal*term.withdrawal_price,0)-coalesce(term.injection*term.injection_price,0));
   END IF;
   due=term.payment_at;
   in_fee=in_fee-factor*term.injection*h.injection_charge;
   out_fee=out_fee-factor*term.withdrawal*h.withdrawal_charge;
  END LOOP;
  IF due IS NULL THEN RAISE EXCEPTION 'gas_storage_settlement_incomplete';END IF;
  capacity=-factor*h.maximum_inventory*h.monthly_capacity_charge;
  total=gas+in_fee+out_fee+capacity;
  IF total*denominator<>reviewed THEN RAISE EXCEPTION 'gas_storage_settlement_value';END IF;
  INSERT INTO trading.gas_storage_settlements VALUES(h.catalog_id,h.instrument_id,a.revision,gen_random_uuid(),first_day,
   coalesce(previous.revision,0)+1,settle_convention,due,gas,in_fee,out_fee,capacity,total,total-coalesce(previous.net,0),
   actor,body->>'evidence',publication,effective) RETURNING * INTO posted;
  changed=true;
 END IF;
 RETURN jsonb_build_object('id',posted.id,'revision',posted.revision,'changed',changed,'month',first_day,
  'actualsId',a.id,'convention',posted.convention,'net',trim_scale(posted.net)::text,'change',trim_scale(posted.adjustment)::text,
  'currency',h.currency_code,'paymentAt',posted.payment_at);
END$$;

DO $$DECLARE f regprocedure;BEGIN
 FOREACH f IN ARRAY ARRAY[
  'trading.gas_storage_record_actuals(trading.gas_storage_contracts,jsonb,uuid,timestamptz,integer)'::regprocedure,
  'trading.gas_storage_post_month(trading.gas_storage_contracts,jsonb,uuid,timestamptz,integer)'::regprocedure] LOOP
  EXECUTE format('ALTER FUNCTION %s OWNER TO openetrm_security_owner',f);
  EXECUTE format('REVOKE ALL ON FUNCTION %s FROM PUBLIC,openetrm_runtime,openetrm_risk_worker',f);
 END LOOP;
END$$;
COMMIT;
