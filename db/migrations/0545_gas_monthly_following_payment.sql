-- module: gas
-- Monthly indexed gas can explicitly select a following roll on the contractual 25th.
-- Preserve the retained day and existing unadjusted convention on every previous booking.
BEGIN;
SET LOCAL search_path=pg_catalog;
SET LOCAL lock_timeout='5s';
SELECT 1 FROM security.epoch WHERE id=true FOR UPDATE;
SELECT pg_advisory_xact_lock(730849102);

DO $upgrade$
DECLARE item record; p pg_proc; definition text; marker text; replacement text;
BEGIN
 FOR item IN SELECT * FROM (VALUES
  ('trading.require_gas_index_cash_shape(uuid,uuid,trading.gas_component_terms,market_data.gas_valuation_assignments,jsonb)',
   '4d629f1969a9696d52ff973473a6533203a468b9b1e7b38d199891e9612076f1',ARRAY['search_path=pg_catalog','jit=off']),
  ('security.swap_business_day(uuid,uuid,text,date)',
   '04d5dd69cd5216f2034b68e3b45fbf1de41bb0992e617fe153b0cbabff7b6614',ARRAY['search_path=pg_catalog'])
 ) helpers(signature,digest,settings) LOOP
  SELECT * INTO p FROM pg_proc WHERE oid=to_regprocedure(item.signature);
  IF NOT FOUND OR encode(sha256(convert_to(pg_get_functiondef(p.oid),'UTF8')),'hex')<>item.digest
   OR p.proowner<>'openetrm_security_owner'::regrole OR p.proacl::text IS DISTINCT FROM '{openetrm_security_owner=X/openetrm_security_owner}'
   OR p.proconfig IS DISTINCT FROM item.settings OR NOT p.prosecdef OR p.proisstrict OR p.proleakproof
   OR p.provolatile<>'v' OR p.proparallel<>'u'
  THEN RAISE EXCEPTION 'gas_payment_upgrade: unexpected helper %',item.signature;END IF;
 END LOOP;

 definition=pg_get_functiondef('trading.require_gas_index_cash_shape(uuid,uuid,trading.gas_component_terms,market_data.gas_valuation_assignments,jsonb)'::regprocedure);
 FOR marker,replacement IN SELECT * FROM (VALUES
  ($old$terms->>'paymentConvention' IS DISTINCT FROM 'next_month_day_utc_v1'$old$,
   $new$(terms->>'paymentConvention' IS DISTINCT FROM 'next_month_day_utc_v1' AND
     (terms->>'paymentConvention' IS DISTINCT FROM 'next_month_25_following_utc_v1' OR
      terms->>'observationConvention' IS DISTINCT FROM 'named_index_monthly_v1' OR
      terms->'paymentDay' IS DISTINCT FROM '25'::jsonb))$new$),
  ($old$payment_day integer;$old$,
   $new$payment_day integer;payment_key jsonb;anchor date;due date;$new$),
  ($old$ FOR day_number IN 0..days-1 LOOP$old$,
   $new$ IF terms->>'paymentConvention'='next_month_25_following_utc_v1' THEN
  SELECT s.economic_identity::jsonb#>'{CalendarPolicy,Payment,Calendar,Key}' INTO STRICT payment_key
  FROM trading.side_schedules h JOIN trading.sides s ON(s.catalog_id,s.id)=(h.catalog_id,h.side_id)
  WHERE(h.catalog_id,h.id)=(catalog,schedule);
  IF payment_key IS NULL OR payment_key->>2 IS NULL THEN RAISE EXCEPTION 'calendar_reference';END IF;
 END IF;
 FOR day_number IN 0..days-1 LOOP$new$),
  ($old$  payment=(date_trunc('month',from_day::timestamp)+interval '1 month'+make_interval(days=>payment_day-1)) AT TIME ZONE 'UTC';$old$,
   $new$  IF anchor IS DISTINCT FROM date_trunc('month',from_day::timestamp)::date THEN
   anchor=date_trunc('month',from_day::timestamp)::date;
   due=(anchor+interval '1 month')::date+payment_day-1;
   IF payment_key IS NOT NULL THEN
    WHILE NOT security.swap_business_day((payment_key->1->>1)::uuid,(payment_key->1->>2)::uuid,payment_key->>2,due) LOOP
     due=due+1;
    END LOOP;
   END IF;
   payment=due::timestamp AT TIME ZONE 'UTC';
  END IF;$new$)
 ) edits(old_text,new_text) LOOP
  IF (length(definition)-length(replace(definition,marker,'')))<>length(marker)
  THEN RAISE EXCEPTION 'gas_payment_upgrade: unexpected schedule definition';END IF;
  definition=replace(definition,marker,replacement);
 END LOOP;
 EXECUTE definition;
END$upgrade$;

ALTER TABLE trading.gas_index_cash_terms DROP CONSTRAINT gas_index_cash_terms_payment_convention_check,
 ADD CONSTRAINT gas_index_cash_terms_payment_convention_check CHECK(
  payment_convention='next_month_day_utc_v1' OR
  (payment_convention='next_month_25_following_utc_v1' AND payment_day=25 AND observation_convention='named_index_monthly_v1'));
COMMIT;
