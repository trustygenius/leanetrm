-- module: power
-- Use the facility's sealed operating clock for new rights. Existing UTC
-- schedules, terms, identities and first-outcome receipts remain untouched.
BEGIN;
SET LOCAL search_path=pg_catalog;
SET LOCAL lock_timeout='5s';
SELECT 1 FROM security.epoch WHERE id FOR UPDATE;
SELECT pg_advisory_xact_lock(730849102);

-- Build local labels from elapsed slots, including those before the first
-- selected slot so a plan can start on the second occurrence of a wall time.
CREATE FUNCTION trading.operating_clock_grid(f physical.power_operating_facility_versions,plan jsonb)
 RETURNS jsonb LANGUAGE plpgsql STABLE SET search_path=pg_catalog AS $$
DECLARE
 rule ref_data.clock_rules; capture jsonb; labels jsonb;
 day date; first_slot integer; cells integer;
 step interval=make_interval(mins=>f.interval_minutes);
 midnight timestamptz; next_day timestamptz; finish timestamptz;
BEGIN
 IF jsonb_typeof(plan#>'{grid,operatingDate}') IS DISTINCT FROM 'string'
    OR plan#>>'{grid,operatingDate}' !~ '^[0-9]{4}-[0-9]{2}-[0-9]{2}$'
    OR jsonb_typeof(plan#>'{grid,firstInterval}') IS DISTINCT FROM 'number'
    OR plan#>>'{grid,firstInterval}' !~ '^[1-9][0-9]{0,3}$'
 THEN RAISE EXCEPTION 'operating_booking_grid'; END IF;
 day=(plan#>>'{grid,operatingDate}')::date;
 first_slot=(plan#>>'{grid,firstInterval}')::integer;
 cells=jsonb_array_length(plan->(f.kind||'Dispatch'));
 IF cells IS NULL OR cells NOT BETWEEN 1 AND 1024 THEN RAISE EXCEPTION 'operating_delivery_lifecycle'; END IF;
 SELECT * INTO STRICT rule FROM ref_data.clock_rules
 WHERE (catalog_id,revision_id,code)=(f.reference_catalog_id,f.reference_revision_id,f.clock_code);
 IF rule.kind='fixed_offset' AND rule.fixed_offset_seconds=0 THEN
  midnight=day::timestamp AT TIME ZONE 'UTC';
  next_day=midnight+interval '24 hours';
 ELSIF f.kind='thermal' AND rule.kind='iana' THEN
  SELECT c.payload::jsonb INTO capture FROM ref_data.clock_captures c
  JOIN ref_data.revisions r ON (r.catalog_id,r.id,r.state)=(c.catalog_id,c.revision_id,'sealed')
  WHERE (c.catalog_id,c.revision_id,c.clock_code)=(rule.catalog_id,rule.revision_id,rule.code)
    AND c.tzdb_version=rule.tzdb_version AND c.payload::jsonb->>'Id'=rule.iana_zone
    AND day>=c.coverage_from AND day<c.coverage_to;
  IF NOT FOUND THEN RAISE EXCEPTION 'operating_booking_clock'; END IF;
  midnight=ref_data.captured_clock_boundary(capture,day);
  next_day=ref_data.captured_clock_boundary(capture,day+1);
 ELSE RAISE EXCEPTION 'operating_booking_clock';
 END IF;
 IF midnight+first_slot*step>next_day THEN RAISE EXCEPTION 'operating_booking_grid'; END IF;
 finish=midnight+(first_slot-1+cells)*step;
 IF capture IS NOT NULL THEN
  IF finish>(capture->>'To')::timestamptz OR EXISTS(
    SELECT FROM jsonb_array_elements(capture->'Runs') r
    WHERE (r->>'From')::timestamptz>midnight AND (r->>'From')::timestamptz<finish
      AND mod(extract(epoch FROM ((r->>'From')::timestamptz-midnight)),extract(epoch FROM step))<>0
  ) THEN RAISE EXCEPTION 'operating_booking_clock'; END IF;
  WHILE next_day<finish LOOP
   day=day+1;
   next_day=ref_data.captured_clock_boundary(capture,day+1);
  END LOOP;
  IF mod(extract(epoch FROM (next_day-midnight)),extract(epoch FROM step))<>0
  THEN RAISE EXCEPTION 'operating_booking_grid'; END IF;
 END IF;

 WITH slots AS (
  SELECT i,midnight+i*step AS instant FROM generate_series(0,first_slot+cells-2) i
 ), times AS (
  SELECT i,instant,CASE WHEN capture IS NULL THEN instant AT TIME ZONE 'UTC'
    ELSE ref_data.clock_local(rule.catalog_id,rule.revision_id,rule.code,instant) END AS wall
  FROM slots
 ), numbered AS (
  SELECT *,row_number() OVER (PARTITION BY wall ORDER BY i) AS occurrence FROM times
 )
 SELECT jsonb_agg(jsonb_build_object('start',instant,'wall',wall,'occurrence',occurrence) ORDER BY i)
 INTO labels FROM numbered WHERE i>=first_slot-1;
 RETURN labels;
END$$;
ALTER FUNCTION trading.operating_clock_grid(physical.power_operating_facility_versions,jsonb) OWNER TO openetrm_security_owner;
REVOKE ALL ON FUNCTION trading.operating_clock_grid(physical.power_operating_facility_versions,jsonb) FROM PUBLIC;

-- Preserve the installed booking and schedule checks, including the gas-day
-- fuel path. Each fragment must have exactly the expected number of uses.
CREATE FUNCTION pg_temp.adjust_operating_clock(target regprocedure,prior text,replacement text,uses integer DEFAULT 1)
 RETURNS void LANGUAGE plpgsql SET search_path=pg_catalog AS $$
DECLARE body text=pg_get_functiondef(target);
BEGIN
 IF length(body)-length(replace(body,prior,''))<>length(prior)*uses
 THEN RAISE EXCEPTION 'Unexpected operating clock predecessor %',target; END IF;
 EXECUTE replace(body,prior,replacement);
END$$;

DO $upgrade$
DECLARE
 admission regprocedure='trading.operating_plan_admission(physical.power_operating_facility_versions,jsonb,timestamptz)';
 booking regprocedure='security.book_operating_right(uuid,jsonb,jsonb,timestamptz)';
 shape regprocedure='trading.require_operating_program_shape(uuid,uuid,integer,uuid)';
BEGIN
 PERFORM pg_temp.adjust_operating_clock(admission,'DECLARE kind text=f.kind;', 'DECLARE native_grid jsonb;kind text=f.kind;');
 PERFORM pg_temp.adjust_operating_clock(admission,
 $old$IF NOT EXISTS(SELECT 1 FROM ref_data.clock_rules clock WHERE(clock.catalog_id,clock.revision_id,clock.code,clock.kind,clock.fixed_offset_seconds)=
 (f.reference_catalog_id,f.reference_revision_id,f.clock_code,'fixed_offset',0)) THEN RAISE EXCEPTION 'operating_booking_clock';END IF;
 IF p->'grid'->>'operatingDate' !~ '^[0-9]{4}-[0-9]{2}-[0-9]{2}$' OR jsonb_typeof(p->'grid'->'firstInterval') IS DISTINCT FROM 'number'
 OR(p->'grid'->>'firstInterval')::integer NOT BETWEEN 1 AND 1440/f.interval_minutes THEN RAISE EXCEPTION 'operating_booking_grid';END IF;
 step=make_interval(mins=>f.interval_minutes);hours=trading.operating_ratio(f.interval_minutes,60);
 start_at=(p->'grid'->>'operatingDate')::date::timestamp AT TIME ZONE 'UTC'+((p->'grid'->>'firstInterval')::integer-1)*step;$old$,
 $new$native_grid=trading.operating_clock_grid(f,p);
 step=make_interval(mins=>f.interval_minutes);hours=trading.operating_ratio(f.interval_minutes,60);
 start_at=(native_grid#>>'{0,start}')::timestamptz;$new$);

 -- Carry the operating date only inside this transaction, alongside each
 -- admitted quantity. The ordinary persisted quantity remains UTC-bounded.
 PERFORM pg_temp.adjust_operating_clock(admission,'RETURN result;',
 $new$RETURN (SELECT jsonb_agg(x||jsonb_build_object('operatingDate',
   (native_grid->((x->>'ordinal')::integer)->>'wall')::timestamp::date) ORDER BY admitted.seq)
   FROM jsonb_array_elements(result) WITH ORDINALITY AS admitted(x,seq));$new$);
 PERFORM pg_temp.adjust_operating_clock(booking,
 $old$trading.operating_payment_at((x->>'from')::timestamptz,$old$,
 $new$trading.operating_payment_at((x->>'operatingDate')::timestamp AT TIME ZONE 'UTC',$new$,2);
 PERFORM pg_temp.adjust_operating_clock(booking,
 $old$k.delivery_from<=(start_at AT TIME ZONE 'UTC')::date AND k.delivery_to>((end_at-interval '1 microsecond') AT TIME ZONE 'UTC')::date$old$,
 $new$k.delivery_from<=(rows->0->>'operatingDate')::date AND k.delivery_to>(rows->-1->>'operatingDate')::date$new$);

 -- Independently check the retained guard labels and value dates against
 -- the instrument's exact facility version, including one-time fee rows.
 PERFORM pg_temp.adjust_operating_clock(shape,'DECLARE h trading.power_operating_instruments;',
 'DECLARE native_grid jsonb;wall timestamp;h trading.power_operating_instruments;');
 PERFORM pg_temp.adjust_operating_clock(shape,
 $old$composed=h.terms->'plan' ? 'composition';$old$,
 $new$SELECT trading.operating_clock_grid(f,h.terms->'plan') INTO STRICT native_grid
 FROM physical.power_operating_facility_versions f
 WHERE (f.catalog_id,f.facility_id,f.version)=(catalog,h.facility_id,h.facility_version);
 composed=h.terms->'plan' ? 'composition';$new$);
 PERFORM pg_temp.adjust_operating_clock(shape,
 $old$payment=CASE WHEN delivery THEN cell.interval_to ELSE trading.operating_payment_at(cell.interval_from,$old$,
 $new$wall=(native_grid->cell.ordinal->>'wall')::timestamp;
  IF (native_grid->cell.ordinal->>'start')::timestamptz IS DISTINCT FROM cell.interval_from
  THEN RAISE EXCEPTION 'operating_schedule_time'; END IF;
  payment=CASE WHEN delivery THEN cell.interval_to ELSE trading.operating_payment_at(wall AT TIME ZONE 'UTC',$new$);
 PERFORM pg_temp.adjust_operating_clock(shape,
 $old$((cell.interval_from AT TIME ZONE 'UTC')::date,extract(hour FROM cell.interval_from AT TIME ZONE 'UTC')::smallint,extract(minute FROM cell.interval_from AT TIME ZONE 'UTC')::smallint,1::smallint)$old$,
 $new$(wall::date,extract(hour FROM wall)::smallint,extract(minute FROM wall)::smallint,(native_grid->cell.ordinal->>'occurrence')::smallint)$new$);
END$upgrade$;
DROP FUNCTION pg_temp.adjust_operating_clock(regprocedure,text,text,integer);
COMMIT;
