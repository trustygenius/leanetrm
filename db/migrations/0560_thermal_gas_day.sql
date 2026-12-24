-- module: power
-- Explicit thermal gas-day strips. Existing dated and flat contracts keep their terms.
BEGIN;
SET LOCAL search_path=pg_catalog;
SET LOCAL lock_timeout='5s';
SELECT 1 FROM security.epoch WHERE id FOR UPDATE;
SELECT pg_advisory_xact_lock(730849102);

ALTER TABLE trading.operating_side_prices
 DROP CONSTRAINT operating_side_prices_mode_check,
 ADD CONSTRAINT operating_side_prices_mode_check CHECK (
  mode='fixed' OR mode='selected_contract_flat_v1' AND curve_code IS NOT NULL AND contract_id IS NOT NULL
  OR mode='gas_day_0900_central_v1' AND curve_code IS NOT NULL AND contract_id IS NULL
 );

-- Independent native validation against the reference revision's captured offsets.
-- A Central 09:00 boundary falls on the same UTC date in both seasons.
CREATE FUNCTION trading.thermal_flow_date(rc uuid,rr uuid,instant_at timestamptz) RETURNS date
LANGUAGE plpgsql STABLE STRICT SET search_path=pg_catalog AS $$
DECLARE central ref_data.code; d date=(instant_at AT TIME ZONE 'UTC')::date;
BEGIN
 SELECT min(c.code) INTO central FROM ref_data.clock_rules c
 WHERE (c.catalog_id,c.revision_id,c.kind,c.iana_zone)=(rc,rr,'iana','America/Chicago') HAVING count(*)=1;
 IF central IS NULL THEN RAISE EXCEPTION 'operating_booking_price'; END IF;
 IF instant_at<ref_data.gas_day_boundary(rc,rr,central,d,540) THEN d=d-1; END IF;
 IF instant_at<ref_data.gas_day_boundary(rc,rr,central,d,540)
    OR instant_at>=ref_data.gas_day_boundary(rc,rr,central,d+1,540)
 THEN RAISE EXCEPTION 'operating_booking_price'; END IF;
 RETURN d;
END$$;

-- Price one half-open program cell on exactly one gas day, even when the
-- contracts on either side of the boundary have the same monthly identifier.
CREATE FUNCTION trading.thermal_cell_date(rc uuid,rr uuid,starts_at timestamptz,ends_at timestamptz) RETURNS date
LANGUAGE plpgsql STABLE STRICT SET search_path=pg_catalog AS $$
DECLARE d date=trading.thermal_flow_date(rc,rr,starts_at);
BEGIN
 IF ends_at<=starts_at OR d<>trading.thermal_flow_date(rc,rr,ends_at-interval '1 microsecond')
 THEN RAISE EXCEPTION 'operating_schedule_price'; END IF;
 RETURN d;
END$$;

CREATE FUNCTION trading.thermal_dated_contract(market uuid,rev uuid,curve_name text,d date) RETURNS uuid
LANGUAGE sql STABLE STRICT SET search_path=pg_catalog AS $$
 SELECT (array_agg(k.id))[1]
 FROM market_data.curve_members m
 JOIN market_data.contracts k ON (k.catalog_id,k.revision_id,k.id)=(m.catalog_id,m.revision_id,m.contract_id)
 WHERE (m.catalog_id,m.revision_id,m.curve_code)=(market,rev,curve_name) AND k.delivery_from<=d AND d<k.delivery_to
 AND NOT EXISTS (SELECT FROM market_data.contract_intervals i WHERE (i.catalog_id,i.revision_id,i.contract_id)=(market,rev,k.id))
 HAVING count(*)=1
$$;

-- A daily exercise keeps one fuel contract. A stated lag is in calendar days
-- from power delivery. Otherwise both ends of the selected block must agree.
CREATE FUNCTION trading.heat_rate_fuel_contract(market uuid,terms jsonb,d date) RETURNS uuid
LANGUAGE plpgsql STABLE STRICT SET search_path=pg_catalog AS $$
DECLARE
 rc uuid=(terms->>'referenceCatalogId')::uuid; rr uuid=(terms->>'referenceRevisionId')::uuid;
 rev uuid=(terms->>'definitionRevisionId')::uuid; c text=terms->>'fuelCurve';
 power_clock ref_data.code=terms->>'clock'; hours jsonb=terms->'hours'; rule jsonb=terms->'exerciseRule';
 block market_data.tou_product_versions; first_hour integer=0; end_hour integer=24;
 first_day date; last_day date; fuel uuid; active boolean;
BEGIN
 IF rule ? 'gasIndexLagDays' THEN
  RETURN trading.thermal_dated_contract(market,rev,c,d-(rule->>'gasIndexLagDays')::integer);
 END IF;
 IF hours->>'membership'<>'all' THEN
  SELECT v.* INTO block FROM market_data.tou_product_versions v
   WHERE (v.catalog_id,v.product_id,v.version,v.state,v.clock_catalog_id,v.clock_revision_id,v.clock_code,v.calendar_code)=
    (market,(hours->>'touProduct')::uuid,(hours->>'touVersion')::integer,'published',rc,rr,power_clock,hours->>'calendar');
  IF NOT FOUND THEN RAISE EXCEPTION 'heat_rate_call_terms'; END IF;
  active=extract(isodow FROM d)<=CASE WHEN block.peak_saturday THEN 6 ELSE 5 END
    AND NOT EXISTS (SELECT FROM ref_data.calendar_days x WHERE (x.catalog_id,x.revision_id,x.calendar_code,x.business_date) =
      (rc,rr,block.calendar_code,d) AND NOT x.is_business_day);
  IF hours->>'membership'='peak' THEN
   IF NOT active THEN RAISE EXCEPTION 'heat_rate_call_exercise'; END IF;
   first_hour=block.peak_start_hour; end_hour=block.peak_end_hour;
  ELSIF active THEN
   IF block.peak_start_hour=0 THEN first_hour=block.peak_end_hour; END IF;
   IF block.peak_end_hour=24 THEN end_hour=block.peak_start_hour; END IF;
  END IF;
 END IF;
 IF first_hour>=end_hour THEN RAISE EXCEPTION 'heat_rate_call_exercise'; END IF;
 first_day=trading.thermal_flow_date(rc,rr,ref_data.gas_day_boundary(rc,rr,power_clock,d,first_hour*60));
 last_day=trading.thermal_flow_date(rc,rr,ref_data.gas_day_boundary(rc,rr,power_clock,d+end_hour/24,(end_hour%24)*60)-interval '1 microsecond');
 fuel=trading.thermal_dated_contract(market,rev,c,first_day);
 IF fuel IS NULL OR last_day<first_day OR EXISTS (
    SELECT FROM generate_series(1,last_day-first_day) n
    WHERE trading.thermal_dated_contract(market,rev,c,first_day+n) IS DISTINCT FROM fuel)
 THEN RAISE EXCEPTION 'heat_rate_call_contract'; END IF;
 RETURN fuel;
END$$;

ALTER FUNCTION trading.thermal_flow_date(uuid,uuid,timestamptz) OWNER TO openetrm_security_owner;
ALTER FUNCTION trading.thermal_cell_date(uuid,uuid,timestamptz,timestamptz) OWNER TO openetrm_security_owner;
ALTER FUNCTION trading.thermal_dated_contract(uuid,uuid,text,date) OWNER TO openetrm_security_owner;
ALTER FUNCTION trading.heat_rate_fuel_contract(uuid,jsonb,date) OWNER TO openetrm_security_owner;
REVOKE ALL ON FUNCTION trading.thermal_flow_date(uuid,uuid,timestamptz),
 trading.thermal_cell_date(uuid,uuid,timestamptz,timestamptz),
 trading.thermal_dated_contract(uuid,uuid,text,date),trading.heat_rate_fuel_contract(uuid,jsonb,date) FROM PUBLIC;

-- Preserve the installed authority, replay, clock and pricing checks. Refuse an
-- unexpected predecessor rather than replacing a different function body.
CREATE FUNCTION pg_temp.thermal_extend(target regprocedure,old_part text,new_part text) RETURNS void
LANGUAGE plpgsql SET search_path=pg_catalog AS $$
DECLARE body text=pg_get_functiondef(target);
BEGIN
 IF (length(body)-length(replace(body,old_part,'')))/length(old_part)<>1
 THEN RAISE EXCEPTION 'Unexpected thermal booking predecessor %',target; END IF;
 EXECUTE replace(body,old_part,new_part);
END$$;

SELECT pg_temp.thermal_extend('trading.side_schedule_parameters(text,jsonb)',
 $old$parameters->>'selection' IS DISTINCT FROM 'selected_contract_flat_v1'$old$,
 $new$coalesce(parameters->>'selection','') NOT IN ('selected_contract_flat_v1','gas_day_0900_central_v1')$new$);

SELECT pg_temp.thermal_extend('trading.require_operating_composition(jsonb,text)',
 $old$ELSIF p->>'mode'='selected_contract_flat_v1' THEN$old$,
 $new$ELSIF p->>'mode'='gas_day_0900_central_v1' THEN
   IF kind<>'thermal' OR side->>'quantitySource' NOT IN ('guaranteed_fuel','consumption_fuel')
    OR p->'fixedPrice' IS DISTINCT FROM 'null'::jsonb OR p->'contractId' IS DISTINCT FROM 'null'::jsonb
    OR jsonb_typeof(p->'curveCode') IS DISTINCT FROM 'string'
   THEN RAISE EXCEPTION 'operating_booking_price'; END IF;
  ELSIF p->>'mode'='selected_contract_flat_v1' THEN$new$);

SELECT pg_temp.thermal_extend('security.book_operating_right(uuid,jsonb,jsonb,timestamptz)',
 $old$ELSIF price->>'mode'='selected_contract_flat_v1' THEN
   IF price->'fixedPrice' IS DISTINCT FROM$old$,
 $new$ELSIF price->>'mode'='gas_day_0900_central_v1' THEN
   IF kind<>'thermal' OR price IS DISTINCT FROM v->'fuelPrice' OR price=v->'energyPrice'
     OR price->'fixedPrice' IS DISTINCT FROM 'null'::jsonb OR price->'contractId' IS DISTINCT FROM 'null'::jsonb
     OR jsonb_typeof(price->'curveCode') IS DISTINCT FROM 'string'
   THEN RAISE EXCEPTION 'operating_booking_price'; END IF;
  ELSIF price->>'mode'='selected_contract_flat_v1' THEN
   IF price->'fixedPrice' IS DISTINCT FROM$new$);

SELECT pg_temp.thermal_extend('security.book_operating_right(uuid,jsonb,jsonb,timestamptz)',
 $old$ELSIF price->>'mode'='selected_contract_flat_v1' THEN
   IF price->'fixedPrice'<>'null'::jsonb$old$,
 $new$ELSIF price->>'mode'='gas_day_0900_central_v1' THEN
   IF kind<>'thermal' OR (CASE WHEN composed THEN side->>'quantitySource' ELSE name END)
       NOT IN ('guaranteed_fuel','consumption_fuel','fuel_input')
    OR NOT EXISTS (SELECT FROM market_data.curves c WHERE (c.catalog_id,c.revision_id,c.code,c.quote_code)=
       (catalog,f.definition_revision_id,price->>'curveCode',quote.code))
   THEN RAISE EXCEPTION 'operating_booking_price'; END IF;
  ELSIF price->>'mode'='selected_contract_flat_v1' THEN
   IF price->'fixedPrice'<>'null'::jsonb$new$);

SELECT pg_temp.thermal_extend('trading.require_operating_program_shape(uuid,uuid,integer,uuid)',
 $old$price.parameters->>'selection'<>'selected_contract_flat_v1'$old$,
 $new$price.parameters->>'selection' IS DISTINCT FROM p.mode
    OR (p.mode='gas_day_0900_central_v1' AND
     (price.interval_from,price.interval_to,price.payment_ordinal) IS DISTINCT FROM (cell.interval_from,cell.interval_to,cell.ordinal))$new$);
SELECT pg_temp.thermal_extend('trading.require_operating_program_shape(uuid,uuid,integer,uuid)',
 $old$h.definition_revision_id,p.curve_code,p.contract_id))$old$,
 $new$h.definition_revision_id,p.curve_code,CASE WHEN p.mode='gas_day_0900_central_v1' THEN
       trading.thermal_dated_contract(catalog,h.definition_revision_id,p.curve_code,
        trading.thermal_cell_date(h.reference_catalog_id,h.reference_revision_id,cell.interval_from,cell.interval_to))
      ELSE p.contract_id END))$new$);

SELECT pg_temp.thermal_extend('desk.attach_booking()',
 $old$coalesce(held.terms->'composition'->'sides'->m.slot->>'quantitySource',m.name)$old$,
 $new$coalesce(held.terms->'plan'->'composition'->'sides'->m.slot->>'quantitySource',m.name)$new$);
SELECT pg_temp.thermal_extend('desk.attach_booking()',
 $old$(m.catalog_id,m.instrument_id,sp.mode)=(NEW.catalog_id,NEW.instrument_id,'selected_contract_flat_v1')$old$,
 $new$(m.catalog_id,m.instrument_id)=(NEW.catalog_id,NEW.instrument_id)
      AND sp.mode IN ('selected_contract_flat_v1','gas_day_0900_central_v1')$new$);

SELECT pg_temp.thermal_extend('security.book_heat_rate_call(uuid,jsonb,jsonb,timestamptz)',
 $old$trading.rec_keys(rule,ARRAY['implementation','leadBusinessDays','localCutoff','calendar']) IS NOT TRUE$old$,
 $new$trading.rec_keys(rule-'fuelDateMode'-'gasIndexLagDays',ARRAY['implementation','leadBusinessDays','localCutoff','calendar']) IS NOT TRUE
  OR (rule ? 'fuelDateMode' AND rule->>'fuelDateMode' IS DISTINCT FROM 'gas_day_0900_central_v1')
  OR (rule ? 'gasIndexLagDays' AND (NOT rule ? 'fuelDateMode' OR jsonb_typeof(rule->'gasIndexLagDays') IS DISTINCT FROM 'number'
      OR rule->>'gasIndexLagDays' !~ '^(0|[1-9][0-9]{0,6})$' OR (rule->>'gasIndexLagDays')::integer > (t->>'deliveryFrom')::date-date '0001-01-01'))$new$);
SELECT pg_temp.thermal_extend('security.book_heat_rate_call(uuid,jsonb,jsonb,timestamptz)',
 $old$IF(SELECT array_agg(k.id) FROM market_data.curve_members m JOIN market_data.contracts k$old$,
 $new$IF curve=t->>'fuelCurve' AND rule ? 'fuelDateMode' THEN
    IF trading.heat_rate_fuel_contract(catalog,t,day) IS DISTINCT FROM contract THEN RAISE EXCEPTION 'heat_rate_call_contract'; END IF;
   ELSIF(SELECT array_agg(k.id) FROM market_data.curve_members m JOIN market_data.contracts k$new$);

SELECT pg_temp.thermal_extend('security.read_heat_rate_call_positions(uuid,uuid[],uuid[],uuid[])',
 $old$'exercise_rule',h.exercise_rule,$old$,
 $new$'fuel_date_mode',h.terms#>>'{terms,exerciseRule,fuelDateMode}',
   'gas_index_lag_days',h.terms#>'{terms,exerciseRule,gasIndexLagDays}',
   'exercise_rule',h.exercise_rule,$new$);
DROP FUNCTION pg_temp.thermal_extend(regprocedure,text,text);
COMMIT;
