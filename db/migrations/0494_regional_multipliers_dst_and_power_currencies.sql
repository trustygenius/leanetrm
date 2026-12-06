-- Phase 2 regional foundations:
-- 1. Support captured IANA DST gas-day clocks (AECO America/Edmonton, NAESB America/Chicago,
--    UK NBP Europe/London, EU TTF Europe/Amsterdam, etc.) via ref_data.clock_captures without
--    host TZDB substitution, including exact 23h/24h/25h program geometry, cash payment, and
--    amendment cutoffs.
-- 2. Lift unit-multiplier-only (multiplier = 1) fences to positive multipliers (multiplier > 0)
--    across UK NBP / sub-unit quotes for HRCO, Certified LNG, Gas Storage, Crude receipt/assessment
--    cash, and curve/spread/vol marks. Exchange settlement/STP intake retains multiplier = 1 until
--    staged feeds carry explicit quote_multiplier metadata, and adds the unambiguous GJ/gigajoule alias.
--
-- Upgrade path (D541): purely additive helpers and relaxed function guards; existing stored rows
-- remain untouched and retain identical semantics for multiplier = 1 and fixed_offset clocks.

BEGIN;
SET LOCAL search_path = pg_catalog;
SET LOCAL lock_timeout = '5s';
SET LOCAL statement_timeout = '30s';
SELECT 1 FROM security.epoch WHERE id FOR UPDATE;
SELECT pg_advisory_xact_lock(730849102);

-- Shared gas-day clock helpers supporting both fixed_offset and published captured IANA clocks.
CREATE FUNCTION ref_data.gas_clock_rules(catalog uuid, revision uuid, clock_name ref_data.code) RETURNS text
LANGUAGE plpgsql STABLE SET search_path = pg_catalog AS $$
DECLARE
  clock ref_data.clock_rules;
  capture ref_data.clock_captures;
BEGIN
  SELECT * INTO clock
  FROM ref_data.clock_rules
  WHERE (catalog_id, revision_id, code) = (catalog, revision, clock_name);
  IF NOT FOUND THEN
    RAISE EXCEPTION 'gas_clock';
  END IF;
  IF clock.kind = 'fixed_offset' THEN
    IF clock.fixed_offset_seconds % 60 <> 0 OR abs(clock.fixed_offset_seconds) > 50400 THEN
      RAISE EXCEPTION 'gas_clock';
    END IF;
    RETURN clock.code || ';' || (clock.fixed_offset_seconds / 60)::text || ';' || clock.code || ';' || clock.code || ';' || clock.code || ';;';
  ELSIF clock.kind = 'iana' THEN
    SELECT * INTO capture
    FROM ref_data.clock_captures
    WHERE (catalog_id, revision_id, clock_code) = (catalog, revision, clock_name);
    IF NOT FOUND THEN
      RAISE EXCEPTION 'gas_clock';
    END IF;
    RETURN capture.payload;
  END IF;
  RAISE EXCEPTION 'gas_clock';
END$$;

CREATE FUNCTION ref_data.gas_day_boundary(
  catalog uuid, revision uuid, clock_name ref_data.code, day date, start_minute integer
) RETURNS timestamptz
LANGUAGE plpgsql STABLE SET search_path = pg_catalog AS $$
DECLARE
  clock ref_data.clock_rules;
  capture ref_data.clock_captures;
  document jsonb;
  candidates integer;
  instant timestamptz;
BEGIN
  IF day IS NULL OR start_minute IS NULL OR start_minute < 0 OR start_minute >= 1440 THEN
    RAISE EXCEPTION 'gas_clock';
  END IF;
  SELECT * INTO clock
  FROM ref_data.clock_rules
  WHERE (catalog_id, revision_id, code) = (catalog, revision, clock_name);
  IF NOT FOUND THEN
    RAISE EXCEPTION 'gas_clock';
  END IF;
  IF clock.kind = 'fixed_offset' THEN
    IF clock.fixed_offset_seconds % 60 <> 0 OR abs(clock.fixed_offset_seconds) > 50400 THEN
      RAISE EXCEPTION 'gas_clock';
    END IF;
    RETURN (day::timestamp AT TIME ZONE 'UTC') + make_interval(mins => start_minute) - make_interval(secs => clock.fixed_offset_seconds);
  ELSIF clock.kind = 'iana' THEN
    SELECT * INTO capture
    FROM ref_data.clock_captures
    WHERE (catalog_id, revision_id, clock_code) = (catalog, revision, clock_name);
    IF NOT FOUND OR day < capture.coverage_from OR day > capture.coverage_to THEN
      RAISE EXCEPTION 'gas_clock';
    END IF;
    document = capture.payload::jsonb;
    SELECT count(*), min(candidate) INTO candidates, instant
    FROM (
      SELECT
        ((day::timestamp AT TIME ZONE 'UTC') + make_interval(mins => start_minute)) - make_interval(mins => (r->>'Minutes')::integer) AS candidate,
        (r->>'From')::timestamptz AS starts,
        lead((r->>'From')::timestamptz) OVER (ORDER BY n) AS ends
      FROM jsonb_array_elements(document->'Runs') WITH ORDINALITY x(r, n)
    ) offsets
    WHERE candidate >= starts
      AND (candidate < ends OR (ends IS NULL AND candidate <= (document->>'To')::timestamptz))
      AND candidate >= (document->>'From')::timestamptz;
    IF candidates <> 1 THEN
      RAISE EXCEPTION 'gas_clock';
    END IF;
    RETURN instant;
  END IF;
  RAISE EXCEPTION 'gas_clock';
END$$;

CREATE FUNCTION ref_data.gas_day_boundary_if_covered(
  catalog uuid, revision uuid, clock_name ref_data.code, day date, start_minute integer
) RETURNS timestamptz
LANGUAGE plpgsql STABLE SET search_path = pg_catalog AS $$
BEGIN
  RETURN ref_data.gas_day_boundary(catalog, revision, clock_name, day, start_minute);
EXCEPTION WHEN OTHERS THEN
  IF SQLERRM = 'gas_clock' THEN
    RETURN NULL;
  END IF;
  RAISE;
END$$;

CREATE FUNCTION ref_data.gas_lump_sum_end_day(
  catalog uuid, revision uuid, clock_name ref_data.code, payment timestamptz, start_minute integer
) RETURNS date
LANGUAGE plpgsql STABLE SET search_path = pg_catalog AS $$
DECLARE
  payment_day date := (payment AT TIME ZONE 'UTC')::date;
  payment_start timestamptz := (payment_day::timestamp AT TIME ZONE 'UTC');
  probe date;
  boundary timestamptz;
  step integer;
BEGIN
  FOR step IN 0..3 LOOP
    probe := payment_day - step;
    IF probe <= date '0001-01-01' THEN
      RAISE EXCEPTION 'gas_composition_input';
    END IF;
    boundary := ref_data.gas_day_boundary_if_covered(catalog, revision, clock_name, probe, start_minute);
    IF boundary IS NOT NULL AND boundary <= payment_start THEN
      RETURN probe;
    END IF;
  END LOOP;
  RAISE EXCEPTION 'gas_composition_input';
END$$;

ALTER FUNCTION ref_data.gas_clock_rules(uuid, uuid, ref_data.code) OWNER TO openetrm_security_owner;
ALTER FUNCTION ref_data.gas_day_boundary(uuid, uuid, ref_data.code, date, integer) OWNER TO openetrm_security_owner;
ALTER FUNCTION ref_data.gas_day_boundary_if_covered(uuid, uuid, ref_data.code, date, integer) OWNER TO openetrm_security_owner;
ALTER FUNCTION ref_data.gas_lump_sum_end_day(uuid, uuid, ref_data.code, timestamptz, integer) OWNER TO openetrm_security_owner;
REVOKE ALL ON FUNCTION ref_data.gas_clock_rules(uuid, uuid, ref_data.code) FROM PUBLIC;
REVOKE ALL ON FUNCTION ref_data.gas_day_boundary(uuid, uuid, ref_data.code, date, integer) FROM PUBLIC;
REVOKE ALL ON FUNCTION ref_data.gas_day_boundary_if_covered(uuid, uuid, ref_data.code, date, integer) FROM PUBLIC;
REVOKE ALL ON FUNCTION ref_data.gas_lump_sum_end_day(uuid, uuid, ref_data.code, timestamptz, integer) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION ref_data.gas_clock_rules(uuid, uuid, ref_data.code) TO openetrm_security_owner, openetrm_runtime, openetrm_risk_worker;
GRANT EXECUTE ON FUNCTION ref_data.gas_day_boundary(uuid, uuid, ref_data.code, date, integer) TO openetrm_security_owner, openetrm_runtime, openetrm_risk_worker;
GRANT EXECUTE ON FUNCTION ref_data.gas_day_boundary_if_covered(uuid, uuid, ref_data.code, date, integer) TO openetrm_security_owner, openetrm_runtime, openetrm_risk_worker;
GRANT EXECUTE ON FUNCTION ref_data.gas_lump_sum_end_day(uuid, uuid, ref_data.code, timestamptz, integer) TO openetrm_security_owner, openetrm_runtime, openetrm_risk_worker;

-- Patch existing functions deterministically while preserving owner, SECURITY DEFINER, search_path, and grants.
DO $patch$
DECLARE
  body text;
  patched text;
  patch_rec record;
  occ integer;
BEGIN
  FOR patch_rec IN
    SELECT * FROM (VALUES
      -- 1. Physical gas single-point booking (0142): captured IANA + fixed_offset gas-day clocks
      (
        'book_physical_gas_clock',
        'security.book_physical_gas(uuid,jsonb,timestamptz)'::regprocedure,
        $old$IF clock.kind<>'fixed_offset' THEN RAISE EXCEPTION 'gas_clock';END IF;
 start_at=first_day::timestamp AT TIME ZONE 'UTC'+make_interval(mins=>delivery.day_start_minute)-make_interval(secs=>clock.fixed_offset_seconds);
 end_at=last_day::timestamp AT TIME ZONE 'UTC'+make_interval(mins=>delivery.day_start_minute)-make_interval(secs=>clock.fixed_offset_seconds);$old$,
        $new$PERFORM ref_data.gas_clock_rules(assignment.reference_catalog_id,assignment.reference_revision_id,delivery.clock_code);
 start_at=ref_data.gas_day_boundary(assignment.reference_catalog_id,assignment.reference_revision_id,delivery.clock_code,first_day,delivery.day_start_minute);
 end_at=ref_data.gas_day_boundary(assignment.reference_catalog_id,assignment.reference_revision_id,delivery.clock_code,last_day,delivery.day_start_minute);$new$,
        1
      ),
      -- 2. Gas setup editor materialization (0143): allow fixed_offset or captured IANA clocks
      (
        'materialize_gas_setup_clock',
        'security.materialize_gas_setup(uuid,uuid)'::regprocedure,
        $old$IF NOT EXISTS(SELECT 1 FROM ref_data.clock_rules WHERE(catalog_id,revision_id,code,kind)=(v.reference_catalog_id,v.reference_revision_id,x->>'clock','fixed_offset')) THEN RAISE EXCEPTION 'gas_setup_clock';END IF;$old$,
        $new$IF NOT EXISTS(SELECT 1 FROM ref_data.clock_rules ck WHERE(ck.catalog_id,ck.revision_id,ck.code)=(v.reference_catalog_id,v.reference_revision_id,x->>'clock') AND(ck.kind='fixed_offset' OR(ck.kind='iana' AND EXISTS(SELECT 1 FROM ref_data.clock_captures cap WHERE(cap.catalog_id,cap.revision_id,cap.clock_code)=(ck.catalog_id,ck.revision_id,ck.code))))) THEN RAISE EXCEPTION 'gas_setup_clock';END IF;$new$,
        1
      ),
      -- 3. Gas composition booking/amendment (0144/0209/0400): captured IANA + fixed_offset gas-day clocks (physical + cash)
      (
        'write_gas_composition_clock_guard',
        'security.write_gas_composition(uuid,jsonb,timestamptz,boolean)'::regprocedure,
        $old$IF clock.kind<>'fixed_offset' THEN RAISE EXCEPTION 'gas_clock';END IF;$old$,
        $new$PERFORM ref_data.gas_clock_rules(a.reference_catalog_id,a.reference_revision_id,d.clock_code);$new$,
        1
      ),
      (
        'write_gas_composition_clock_bounds',
        'security.write_gas_composition(uuid,jsonb,timestamptz,boolean)'::regprocedure,
        $old$start_at=first_day::timestamp AT TIME ZONE 'UTC'+make_interval(mins=>d.day_start_minute)-make_interval(secs=>clock.fixed_offset_seconds);
   end_at=last_day::timestamp AT TIME ZONE 'UTC'+make_interval(mins=>d.day_start_minute)-make_interval(secs=>clock.fixed_offset_seconds);$old$,
        $new$start_at=ref_data.gas_day_boundary(a.reference_catalog_id,a.reference_revision_id,d.clock_code,first_day,d.day_start_minute);
   end_at=ref_data.gas_day_boundary(a.reference_catalog_id,a.reference_revision_id,d.clock_code,last_day,d.day_start_minute);$new$,
        1
      ),
      (
        'write_gas_composition_cash_bounds',
        'security.write_gas_composition(uuid,jsonb,timestamptz,boolean)'::regprocedure,
        $old$start_at=first_day::timestamp AT TIME ZONE 'UTC'+make_interval(mins=>d.day_start_minute)-make_interval(secs=>clock.fixed_offset_seconds);
  end_at=last_day::timestamp AT TIME ZONE 'UTC'+make_interval(mins=>d.day_start_minute)-make_interval(secs=>clock.fixed_offset_seconds);$old$,
        $new$start_at=ref_data.gas_day_boundary(a.reference_catalog_id,a.reference_revision_id,d.clock_code,first_day,d.day_start_minute);
  end_at=ref_data.gas_day_boundary(a.reference_catalog_id,a.reference_revision_id,d.clock_code,last_day,d.day_start_minute);$new$,
        1
      ),
      -- 4. Gas indexed cash shape (0229 + 0326): captured IANA + fixed_offset gas-day clocks
      (
        'gas_index_cash_clock_guard',
        'trading.require_gas_index_cash_shape(uuid,uuid,trading.gas_component_terms,market_data.gas_valuation_assignments,jsonb)'::regprocedure,
        $old$IF clock.kind<>'fixed_offset' THEN RAISE EXCEPTION 'gas_index_terms';END IF;$old$,
        $new$IF clock.kind NOT IN('fixed_offset','iana') OR(clock.kind='iana' AND NOT EXISTS(SELECT 1 FROM ref_data.clock_captures cap WHERE(cap.catalog_id,cap.revision_id,cap.clock_code)=(clock.catalog_id,clock.revision_id,clock.code))) THEN RAISE EXCEPTION 'gas_index_terms';END IF;$new$,
        1
      ),
      (
        'gas_index_cash_day_end',
        'trading.require_gas_index_cash_shape(uuid,uuid,trading.gas_component_terms,market_data.gas_valuation_assignments,jsonb)'::regprocedure,
        $old$day_end=(from_day+1)::timestamp AT TIME ZONE 'UTC'+make_interval(mins=>delivery.day_start_minute)-make_interval(secs=>clock.fixed_offset_seconds);$old$,
        $new$day_end=ref_data.gas_day_boundary(a.reference_catalog_id,a.reference_revision_id,delivery.clock_code,from_day+1,delivery.day_start_minute);$new$,
        1
      ),
      -- 5. Gas completion guard (0326): captured IANA + fixed_offset clock rules and boundaries
      (
        'gas_completion_clock_rules',
        'trading.require_gas_completion(uuid,uuid,boolean,date,date,market_data.gas_valuation_assignments,ref_data.gas_delivery_conventions)'::regprocedure,
        $old$IF clock.kind<>'fixed_offset' OR clock.fixed_offset_seconds%60<>0 OR abs(clock.fixed_offset_seconds)>50400 THEN RAISE EXCEPTION 'gas_schedule_completion';END IF;
 expected_clock=jsonb_build_object('contract','gas_day_clock_v1','Key',trading.gas_identity_reference(clock.catalog_id,clock.revision_id,clock.code),
  'StartMinute',delivery.day_start_minute,'Rules',clock.code||';'||(clock.fixed_offset_seconds/60)::text||';'||clock.code||';'||clock.code||';'||clock.code||';;');$old$,
        $new$expected_clock=jsonb_build_object('contract','gas_day_clock_v1','Key',trading.gas_identity_reference(clock.catalog_id,clock.revision_id,clock.code),
  'StartMinute',delivery.day_start_minute,'Rules',ref_data.gas_clock_rules(clock.catalog_id,clock.revision_id,clock.code));$new$,
        1
      ),
      (
        'gas_completion_boundary',
        'trading.require_gas_completion(uuid,uuid,boolean,date,date,market_data.gas_valuation_assignments,ref_data.gas_delivery_conventions)'::regprocedure,
        $old$completion=ends::timestamp AT TIME ZONE 'UTC'+make_interval(mins=>delivery.day_start_minute)-make_interval(secs=>clock.fixed_offset_seconds);$old$,
        $new$completion=ref_data.gas_day_boundary(clock.catalog_id,clock.revision_id,clock.code,ends,delivery.day_start_minute);$new$,
        1
      ),
      -- 6. Gas charge entries (0399 + 0400): captured IANA + fixed_offset clock boundaries & lump-sum end day
      (
        'save_gas_charge_clock',
        'trading.save_gas_charge(uuid,uuid,uuid,integer,numeric,jsonb,timestamptz)'::regprocedure,
        $old$IF clock.kind<>'fixed_offset' OR clock.fixed_offset_seconds%60<>0 OR abs(clock.fixed_offset_seconds)>50400 THEN RAISE EXCEPTION 'gas_composition_input';END IF;
 offset_interval=make_interval(mins=>delivery.day_start_minute)-make_interval(secs=>clock.fixed_offset_seconds);$old$,
        $new$BEGIN PERFORM ref_data.gas_clock_rules(clock.catalog_id,clock.revision_id,clock.code); EXCEPTION WHEN OTHERS THEN RAISE EXCEPTION 'gas_composition_input'; END;$new$,
        1
      ),
      (
        'save_gas_charge_lump_sum_day',
        'trading.save_gas_charge(uuid,uuid,uuid,integer,numeric,jsonb,timestamptz)'::regprocedure,
        $old$last_day=((payment AT TIME ZONE 'UTC')::date::timestamp-offset_interval)::date;first_day=last_day-1;daily=1;$old$,
        $new$last_day=ref_data.gas_lump_sum_end_day(clock.catalog_id,clock.revision_id,clock.code,payment,delivery.day_start_minute);first_day=last_day-1;daily=1;$new$,
        1
      ),
      (
        'save_gas_charge_first_start',
        'trading.save_gas_charge(uuid,uuid,uuid,integer,numeric,jsonb,timestamptz)'::regprocedure,
        $old$first_start=(first_day::timestamp AT TIME ZONE 'UTC')+offset_interval;$old$,
        $new$first_start=ref_data.gas_day_boundary(clock.catalog_id,clock.revision_id,clock.code,first_day,delivery.day_start_minute);$new$,
        1
      ),
      (
        'save_gas_charge_completion',
        'trading.save_gas_charge(uuid,uuid,uuid,integer,numeric,jsonb,timestamptz)'::regprocedure,
        $old$completion=(ends::timestamp AT TIME ZONE 'UTC')+offset_interval;$old$,
        $new$completion=ref_data.gas_day_boundary(clock.catalog_id,clock.revision_id,clock.code,ends,delivery.day_start_minute);$new$,
        1
      ),
      -- 7. Facility trading profile & activity (0378, 0379): allow captured IANA clocks on storage facilities
      (
        'desk_save_profile_clock',
        'desk.save_profile(uuid,uuid,jsonb)'::regprocedure,
        $old$JOIN ref_data.clock_rules clk ON(clk.catalog_id,clk.revision_id,clk.code,clk.kind)=(ic.catalog_id,ic.revision_id,ic.clock_code,'fixed_offset')$old$,
        $new$JOIN ref_data.clock_rules clk ON(clk.catalog_id,clk.revision_id,clk.code)=(ic.catalog_id,ic.revision_id,ic.clock_code) AND(clk.kind='fixed_offset' OR(clk.kind='iana' AND EXISTS(SELECT 1 FROM ref_data.clock_captures cap WHERE(cap.catalog_id,cap.revision_id,cap.clock_code)=(clk.catalog_id,clk.revision_id,clk.code))))$new$,
        1
      ),
      (
        'desk_facility_activity_clock',
        'desk.facility_activity(uuid,uuid,date,date,timestamptz)'::regprocedure,
        $old$JOIN ref_data.clock_rules clk ON(clk.catalog_id,clk.revision_id,clk.code,clk.kind)=(cv.catalog_id,cv.revision_id,cv.clock_code,'fixed_offset')
   CROSS JOIN LATERAL(SELECT make_interval(mins=>cv.day_start_minute,secs=>-clk.fixed_offset_seconds) day_offset)clock
   WHERE f.quantity IS NOT NULL AND f.from_at>=(first_day::timestamp AT TIME ZONE 'UTC')+clock.day_offset
    AND f.through_at<=(end_day::timestamp AT TIME ZONE 'UTC')+clock.day_offset$old$,
        $new$JOIN ref_data.clock_rules clk ON(clk.catalog_id,clk.revision_id,clk.code)=(cv.catalog_id,cv.revision_id,cv.clock_code) AND clk.kind IN('fixed_offset','iana')
   WHERE f.quantity IS NOT NULL AND f.from_at>=ref_data.gas_day_boundary(cv.catalog_id,cv.revision_id,cv.clock_code,first_day,cv.day_start_minute)
    AND f.through_at<=ref_data.gas_day_boundary(cv.catalog_id,cv.revision_id,cv.clock_code,end_day,cv.day_start_minute)$new$,
        1
      ),
      -- 8. Spread option marks & HRCO booking (0368, 0468): allow positive quote multipliers (e.g. UK NBP p/therm)
      (
        'spread_marks_multiplier',
        'trading.require_spread_mark_curves(uuid,uuid,text,text)'::regprocedure,
        $old$IF short_quote.code IS NULL OR(long_quote.kind,long_quote.multiplier,short_quote.kind,short_quote.multiplier) IS DISTINCT FROM('outright',1::numeric,'outright',1::numeric)$old$,
        $new$IF short_quote.code IS NULL OR(long_quote.kind,short_quote.kind) IS DISTINCT FROM('outright','outright') OR long_quote.multiplier<=0 OR short_quote.multiplier<=0$new$,
        1
      ),
      (
        'hrco_booking_multiplier',
        'security.book_heat_rate_call(uuid,jsonb,jsonb,timestamptz)'::regprocedure,
        $old$OR(power_quote.kind,power_quote.multiplier,fuel_quote.kind,fuel_quote.multiplier) IS DISTINCT FROM('outright',1::numeric,'outright',1::numeric)$old$,
        $new$OR(power_quote.kind,fuel_quote.kind) IS DISTINCT FROM('outright','outright') OR power_quote.multiplier<=0 OR fuel_quote.multiplier<=0$new$,
        1
      ),
      -- 9. Gas storage booking (0370): allow positive quote multipliers
      (
        'gas_storage_multiplier',
        'security.book_gas_storage(uuid,jsonb,jsonb,timestamptz)'::regprocedure,
        $old$OR(injection_quote.kind,injection_quote.multiplier,injection_quote.quantity_code) IS DISTINCT FROM('outright',1::numeric,t->>'quantity')$old$,
        $new$OR(injection_quote.kind,injection_quote.quantity_code) IS DISTINCT FROM('outright',t->>'quantity') OR injection_quote.multiplier<=0$new$,
        1
      ),
      -- 10. Curve marks & vol term structures (0393, 0401, 0489): allow positive quote multipliers
      (
        'curve_mark_sources_multiplier',
        'trading.require_curve_mark_sources(uuid,uuid,text[],boolean)'::regprocedure,
        $old$AND q.kind='outright' AND q.multiplier=1;$old$,
        $new$AND q.kind='outright' AND q.multiplier>0;$new$,
        1
      ),
      (
        'curve_mark_editor_multiplier',
        'security.curve_mark_editor_setup(uuid,uuid,timestamptz,jsonb,text,integer,integer)'::regprocedure,
        $old$AND q.kind='outright' AND q.multiplier=1$old$,
        $new$AND q.kind='outright' AND q.multiplier>0$new$,
        1
      ),
      (
        'guard_curve_vol_bindings_multiplier',
        'market_data.guard_curve_vol_surface_bindings()'::regprocedure,
        $old$IF c.code IS NULL OR q.code IS NULL OR q.kind IS DISTINCT FROM 'outright' OR q.multiplier IS DISTINCT FROM 1 THEN$old$,
        $new$IF c.code IS NULL OR q.code IS NULL OR q.kind IS DISTINCT FROM 'outright' OR q.multiplier IS NULL OR q.multiplier<=0 THEN$new$,
        1
      ),
      (
        'curve_vol_curve_multiplier',
        'market_data.curve_vol_curve(uuid,jsonb,uuid,text,text)'::regprocedure,
        $old$IF q.code IS NULL OR q.kind IS DISTINCT FROM 'outright' OR q.multiplier IS DISTINCT FROM 1$old$,
        $new$IF q.code IS NULL OR q.kind IS DISTINCT FROM 'outright' OR q.multiplier IS NULL OR q.multiplier<=0$new$,
        1
      ),
      (
        'retain_vol_surfaces_multiplier',
        'risk.retain_vol_surfaces()'::regprocedure,
        $old$IF q_row.code IS NULL OR q_row.kind IS DISTINCT FROM 'outright' OR q_row.multiplier IS DISTINCT FROM 1 THEN$old$,
        $new$IF q_row.code IS NULL OR q_row.kind IS DISTINCT FROM 'outright' OR q_row.multiplier IS NULL OR q_row.multiplier<=0 THEN$new$,
        1
      ),
      -- 11. Crude lifecycle & assessment sources (0157, 0420): allow positive quote multipliers
      (
        'crude_lifecycle_purchase_multiplier',
        'security.record_crude_lifecycle(uuid,text,jsonb,timestamptz,uuid)'::regprocedure,
        $old$WHERE(v.catalog_id,v.revision_id,v.code)=(catalog,i.definition_revision_id,a.curve_code) AND q.multiplier=1) THEN RAISE EXCEPTION 'crude_lifecycle_profile';END IF;$old$,
        $new$WHERE(v.catalog_id,v.revision_id,v.code)=(catalog,i.definition_revision_id,a.curve_code) AND q.multiplier>0) THEN RAISE EXCEPTION 'crude_lifecycle_profile';END IF;$new$,
        1
      ),
      (
        'crude_lifecycle_sale_multiplier',
        'security.record_crude_lifecycle(uuid,text,jsonb,timestamptz,uuid)'::regprocedure,
        $old$WHERE(v.catalog_id,v.revision_id,v.code)=(catalog,si.definition_revision_id,sa.curve_code) AND q.multiplier=1) THEN RAISE EXCEPTION 'crude_sale_profile';END IF;$old$,
        $new$WHERE(v.catalog_id,v.revision_id,v.code)=(catalog,si.definition_revision_id,sa.curve_code) AND q.multiplier>0) THEN RAISE EXCEPTION 'crude_sale_profile';END IF;$new$,
        1
      ),
      (
        'crude_assessment_multiplier',
        'trading.require_assessment_sources(uuid,uuid)'::regprocedure,
        $old$IF quote.kind<>'outright' OR quote.multiplier<>1 OR$old$,
        $new$IF quote.kind<>'outright' OR quote.multiplier<=0 OR$new$,
        1
      ),
      -- 12. Certified LNG cash (0433, 0434, 0435): allow positive quote multipliers, expose quote_multiplier in head, and scale certified_energy by q.multiplier
      (
        'lng_certified_cash_multiplier',
        'trading.require_lng_certified_cash(jsonb,market_data.lng_valuation_assignments)'::regprocedure,
        $old$WHERE(c.catalog_id,c.revision_id,c.code)=(assignment.catalog_id,assignment.revision_id,assignment.curve_code) AND q.multiplier=1)$old$,
        $new$WHERE(c.catalog_id,c.revision_id,c.code)=(assignment.catalog_id,assignment.revision_id,assignment.curve_code) AND q.multiplier>0)$new$,
        1
      ),
      (
        'read_lng_cash_expose_multiplier',
        'security.read_lng_cash(uuid,uuid)'::regprocedure,
        $old$'decimal_places',cu.display_minor_units,'quantity_unit',u.symbol,'currency_label',cu.display_code)$old$,
        $new$'decimal_places',cu.display_minor_units,'quantity_unit',u.symbol,'currency_label',cu.display_code,'quote_multiplier',trim_scale(q.multiplier)::text)$new$,
        1
      ),
      (
        'lng_cash_candidate_declare_mult',
        'trading.lng_cash_candidate(uuid,text,jsonb,timestamptz,uuid)'::regprocedure,
        $old$qty numeric;energy numeric;exact numeric;rounded numeric;$old$,
        $new$qty numeric;energy numeric;quote_mult numeric;exact numeric;rounded numeric;$new$,
        1
      ),
      (
        'lng_cash_candidate_select_mult',
        'trading.lng_cash_candidate(uuid,text,jsonb,timestamptz,uuid)'::regprocedure,
        $old$SELECT cu.display_minor_units INTO STRICT places FROM market_data.lng_valuation_assignments a$old$,
        $new$SELECT cu.display_minor_units,q.multiplier INTO STRICT places,quote_mult FROM market_data.lng_valuation_assignments a$new$,
        1
      ),
      (
        'lng_cash_candidate_scale_certified_energy',
        'trading.lng_cash_candidate(uuid,text,jsonb,timestamptz,uuid)'::regprocedure,
        $old$IF component->>'basis'='certified_energy' THEN exact=exact*certificate.gross_energy;END IF;$old$,
        $new$IF component->>'basis'='certified_energy' THEN exact=exact*quote_mult*certificate.gross_energy;END IF;$new$,
        1
      ),
      -- 13. Physical gas program shape, cash payment, and amendment cutoffs (0201/0399/0400/0417): exact 23h/24h/25h DST gas-day boundaries
      (
        'gas_program_shape_grid_dst',
        'trading.require_gas_program_shape(uuid,uuid,integer,date,date,timestamptz,numeric,numeric,market_data.gas_valuation_assignments,ref_data.gas_delivery_conventions,timestamptz,jsonb,numeric,date[],timestamptz[],text)'::regprocedure,
        $old$g.ordinal>=days OR g.local_key<>'gas/'||g.ordinal||'/day' OR g.origin<>start_at+g.ordinal*interval '1 day' OR g.step_ticks<>864000000000 OR$old$,
        $new$g.ordinal>=days OR g.local_key<>'gas/'||g.ordinal||'/day'
    OR g.origin<>ref_data.gas_day_boundary(assignment.reference_catalog_id,assignment.reference_revision_id,delivery.clock_code,first_day+g.ordinal,delivery.day_start_minute)
    OR g.step_ticks<>(extract(epoch FROM (ref_data.gas_day_boundary(assignment.reference_catalog_id,assignment.reference_revision_id,delivery.clock_code,first_day+g.ordinal+1,delivery.day_start_minute)-g.origin))::bigint*10000000::bigint) OR$new$,
        1
      ),
      (
        'gas_program_shape_row_value_at_dst',
        'trading.require_gas_program_shape(uuid,uuid,integer,date,date,timestamptz,numeric,numeric,market_data.gas_valuation_assignments,ref_data.gas_delivery_conventions,timestamptz,jsonb,numeric,date[],timestamptz[],text)'::regprocedure,
        $old$IF grid>=days OR row.value_at IS DISTINCT FROM(CASE WHEN row.operation='sum_cells' THEN NULL ELSE start_at+(grid+1)*interval '1 day' END) OR$old$,
        $new$IF grid>=days OR row.value_at IS DISTINCT FROM(CASE WHEN row.operation='sum_cells' THEN NULL ELSE ref_data.gas_day_boundary(assignment.reference_catalog_id,assignment.reference_revision_id,delivery.clock_code,first_day+grid+1,delivery.day_start_minute) END) OR$new$,
        1
      ),
      (
        'gas_cash_payment_charge_day_end_dst',
        'security.record_gas_cash_payment(uuid,jsonb,timestamptz)'::regprocedure,
        $old$SELECT g.origin+(guard.delivery_from+1-s.delivery_from)*interval '24 hours' INTO day_end$old$,
        $new$SELECT ref_data.gas_day_boundary(g.clock_catalog_id,g.clock_revision_id,g.clock_code,guard.delivery_from+1,g.local_minutes[1]) INTO day_end$new$,
        1
      ),
      (
        'gas_amendment_refusal_charge_start_dst',
        'security.gas_amendment_refusal(uuid,uuid,integer,uuid,timestamptz)'::regprocedure,
        $old$AND g.origin+(m.delivery_from-w.delivery_from)*interval '24 hours'<=valuation)$old$,
        $new$AND ref_data.gas_day_boundary(g.clock_catalog_id,g.clock_revision_id,g.clock_code,m.delivery_from,g.local_minutes[1])<=valuation)$new$,
        1
      ),
      (
        'gas_running_amendment_refusal_effective_dst',
        'security.gas_running_amendment_refusal(uuid,uuid,integer,uuid,timestamptz,date)'::regprocedure,
        $old$AND g.origin+(effective-(date '0001-01-01'+g.operating_days[1]))*interval '24 hours'<=valuation))$old$,
        $new$AND coalesce(ref_data.gas_day_boundary_if_covered(g.clock_catalog_id,g.clock_revision_id,g.clock_code,effective,g.local_minutes[1])<=valuation,true)))$new$,
        1
      ),
      -- 14. Exchange settlement promotion, STP booking & amendments (0478, 0480, 0491): retain multiplier = 1 until staged feeds carry explicit quote_multiplier metadata; add unambiguous GJ/gigajoule alias only
      (
        'exchange_promote_gj_alias',
        'market_data.promote_exchange_settlement(uuid,uuid,jsonb)'::regprocedure,
        $old$IF q_multiplier IS DISTINCT FROM 1
  OR NOT (
   lower(staged.quote_unit_code)=lower(u_code)
   OR lower(staged.quote_unit_code)=lower(u_symbol)
   OR (u_code='mmbtu_it' AND lower(staged.quote_unit_code)='mmbtu')
   OR (u_code='petroleum_barrel' AND lower(staged.quote_unit_code)='bbl')
   OR (u_code='megawatt_hour' AND lower(staged.quote_unit_code)='mwh')
  ) THEN$old$,
        $new$IF q_multiplier IS DISTINCT FROM 1
  OR NOT (
   lower(staged.quote_unit_code)=lower(u_code)
   OR lower(staged.quote_unit_code)=lower(u_symbol)
   OR (u_code='mmbtu_it' AND lower(staged.quote_unit_code)='mmbtu')
   OR (u_code='petroleum_barrel' AND lower(staged.quote_unit_code)='bbl')
   OR (u_code='megawatt_hour' AND lower(staged.quote_unit_code)='mwh')
   OR (u_code IN('gj','gigajoule') AND lower(staged.quote_unit_code) IN('gj','gigajoule'))
  ) THEN$new$,
        1
      ),
      (
        'exchange_stp_prepare_gj_alias',
        'market_data.prepare_exchange_execution_booking(uuid,uuid,jsonb)'::regprocedure,
        $old$IF q_multiplier IS DISTINCT FROM 1
  OR NOT (
   lower(staged.price_unit_code)=lower(u_code)
   OR lower(staged.price_unit_code)=lower(u_symbol)
   OR (u_code='mmbtu_it' AND lower(staged.price_unit_code)='mmbtu')
   OR (u_code='petroleum_barrel' AND lower(staged.price_unit_code)='bbl')
   OR (u_code='megawatt_hour' AND lower(staged.price_unit_code)='mwh')
  ) THEN$old$,
        $new$IF q_multiplier IS DISTINCT FROM 1
  OR NOT (
   lower(staged.price_unit_code)=lower(u_code)
   OR lower(staged.price_unit_code)=lower(u_symbol)
   OR (u_code='mmbtu_it' AND lower(staged.price_unit_code)='mmbtu')
   OR (u_code='petroleum_barrel' AND lower(staged.price_unit_code)='bbl')
   OR (u_code='megawatt_hour' AND lower(staged.price_unit_code)='mwh')
   OR (u_code IN('gj','gigajoule') AND lower(staged.price_unit_code) IN('gj','gigajoule'))
  ) THEN$new$,
        1
      ),
      (
        'exchange_stp_complete_gj_alias',
        'market_data.complete_exchange_execution_booking(uuid,uuid,jsonb)'::regprocedure,
        $old$IF q_multiplier IS DISTINCT FROM 1
  OR NOT (
   lower(staged.price_unit_code)=lower(u_code)
   OR lower(staged.price_unit_code)=lower(u_symbol)
   OR (u_code='mmbtu_it' AND lower(staged.price_unit_code)='mmbtu')
   OR (u_code='petroleum_barrel' AND lower(staged.price_unit_code)='bbl')
   OR (u_code='megawatt_hour' AND lower(staged.price_unit_code)='mwh')
  ) THEN$old$,
        $new$IF q_multiplier IS DISTINCT FROM 1
  OR NOT (
   lower(staged.price_unit_code)=lower(u_code)
   OR lower(staged.price_unit_code)=lower(u_symbol)
   OR (u_code='mmbtu_it' AND lower(staged.price_unit_code)='mmbtu')
   OR (u_code='petroleum_barrel' AND lower(staged.price_unit_code)='bbl')
   OR (u_code='megawatt_hour' AND lower(staged.price_unit_code)='mwh')
   OR (u_code IN('gj','gigajoule') AND lower(staged.price_unit_code) IN('gj','gigajoule'))
  ) THEN$new$,
        1
      ),
      (
        'exchange_amend_gj_alias',
        'market_data.exchange_amendment_plan(uuid,jsonb,integer)'::regprocedure,
        $old$IF q_multiplier IS DISTINCT FROM 1 OR NOT(lower(staged.price_unit_code) IN(lower(u_code),lower(u_symbol))
   OR(u_code,lower(staged.price_unit_code)) IN(('mmbtu_it','mmbtu'),('petroleum_barrel','bbl'),('megawatt_hour','mwh'))) THEN$old$,
        $new$IF q_multiplier IS DISTINCT FROM 1 OR NOT(lower(staged.price_unit_code) IN(lower(u_code),lower(u_symbol))
   OR(u_code,lower(staged.price_unit_code)) IN(('mmbtu_it','mmbtu'),('petroleum_barrel','bbl'),('megawatt_hour','mwh'),('gj','gigajoule'),('gigajoule','gj'))) THEN$new$,
        1
      )
    ) AS v(label, fn_sig, needle, replacement, expected_count)
  LOOP
    body := pg_get_functiondef(patch_rec.fn_sig);
    occ := (length(body) - length(replace(body, patch_rec.needle, ''))) / length(patch_rec.needle);
    IF occ <> patch_rec.expected_count THEN
      RAISE EXCEPTION '0494_patch_mismatch:% (expected %, found %)', patch_rec.label, patch_rec.expected_count, occ;
    END IF;
    patched := replace(body, patch_rec.needle, patch_rec.replacement);
    EXECUTE patched;
  END LOOP;
END$patch$;

COMMIT;
