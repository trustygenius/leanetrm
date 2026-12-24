-- module: power
-- Since 0568 a thermal right can run on its plant's local clock. Facility
-- activity then selects planned output and fuel by that operating day. Rights
-- on fixed UTC keep their UTC day. No stored plan changes.
BEGIN;
SET LOCAL search_path=pg_catalog;
SET LOCAL lock_timeout='5s';
SELECT 1 FROM security.epoch WHERE id FOR UPDATE;

-- Booking keeps every planned interval inside the captured coverage. A report
-- day before it therefore precedes the whole plan, and a day after it follows it.
CREATE FUNCTION trading.operating_day_start(f physical.power_operating_facility_versions,day date)
 RETURNS timestamptz LANGUAGE plpgsql STABLE SET search_path=pg_catalog AS $$
DECLARE rule ref_data.clock_rules; capture ref_data.clock_captures;
BEGIN
 SELECT * INTO STRICT rule FROM ref_data.clock_rules
  WHERE(catalog_id,revision_id,code)=(f.reference_catalog_id,f.reference_revision_id,f.clock_code);
 IF rule.kind='fixed_offset' THEN
  RETURN (day::timestamp AT TIME ZONE 'UTC')-make_interval(secs=>rule.fixed_offset_seconds);
 END IF;
 SELECT * INTO capture FROM ref_data.clock_captures
  WHERE(catalog_id,revision_id,clock_code)=(rule.catalog_id,rule.revision_id,rule.code);
 IF day<capture.coverage_from THEN RETURN '-infinity';END IF;
 IF day>capture.coverage_to THEN RETURN 'infinity';END IF;
 RETURN ref_data.clock_boundary(rule.catalog_id,rule.revision_id,rule.code,day);
END$$;
ALTER FUNCTION trading.operating_day_start(physical.power_operating_facility_versions,date) OWNER TO openetrm_security_owner;
REVOKE ALL ON FUNCTION trading.operating_day_start(physical.power_operating_facility_versions,date) FROM PUBLIC;

DO $upgrade$
DECLARE step text[]; body text;
BEGIN
 body:=pg_get_functiondef('desk.facility_activity(uuid,uuid,date,date,timestamptz)'::regprocedure);
 FOREACH step SLICE 1 IN ARRAY ARRAY[
  [$old$ ), amounts(trade_id,stage,unit,n,d) AS($old$,
   $new$ ), operating_days AS MATERIALIZED(
  SELECT h.trade_id,i.instrument_id,trading.operating_day_start(v,first_day) day_from,trading.operating_day_start(v,end_day) day_to
   FROM held h JOIN trading.operating_trade_revisions r ON(r.catalog_id,r.trade_id,r.revision)=(catalog,h.trade_id,h.revision)
   JOIN trading.power_operating_instruments i ON(i.catalog_id,i.instrument_id)=(r.catalog_id,r.instrument_id)
   JOIN physical.power_operating_facility_versions v ON(v.catalog_id,v.facility_id,v.version)=(i.catalog_id,i.facility_id,i.facility_version)
 ), amounts(trade_id,stage,unit,n,d) AS($new$],
  [$old$FROM held t JOIN trading.operating_trade_revisions r ON(r.catalog_id,r.trade_id,r.revision)=(catalog,t.trade_id,t.revision)
   JOIN trading.operating_plan_quantities q ON(q.catalog_id,q.instrument_id)=(r.catalog_id,r.instrument_id)$old$,
   $new$FROM operating_days t JOIN trading.operating_plan_quantities q ON(q.catalog_id,q.instrument_id)=(catalog,t.instrument_id)$new$],
  [$old$q.interval_from>=first_day::timestamp AT TIME ZONE 'UTC' AND q.interval_to<=end_day::timestamp AT TIME ZONE 'UTC'$old$,
   $new$q.interval_from>=t.day_from AND q.interval_to<=t.day_to$new$]]
 LOOP
  IF array_length(string_to_array(body,step[1]),1) IS DISTINCT FROM 2 THEN RAISE EXCEPTION 'facility_activity_upgrade';END IF;
  body:=replace(body,step[1],step[2]);
 END LOOP;
 EXECUTE body;
END$upgrade$;
COMMIT;
