-- module: power
-- Queued risk prepares a generation position exactly as interactive risk does,
-- so its worker needs the same accounting read. New positions bind only empty
-- series: an earlier import has no generation receipt. Bookings made before
-- this migration keep their series and readings.
BEGIN;
SET LOCAL search_path=pg_catalog;
SET LOCAL lock_timeout='5s';
SELECT 1 FROM security.epoch WHERE id FOR UPDATE;
SELECT pg_advisory_xact_lock(730849102);

GRANT EXECUTE ON FUNCTION security.iso_generation_accounting(uuid,uuid,uuid) TO openetrm_risk_worker;

DO $upgrade$
DECLARE body text; marker text;
BEGIN
 body:=pg_get_functiondef('security.iso_generation_book(uuid,uuid,text,jsonb,timestamptz)'::regprocedure);
 marker:=$old$ THEN RAISE EXCEPTION 'iso_generation_series';END IF;$old$;
 IF array_length(string_to_array(body,marker),1) IS DISTINCT FROM 2 THEN RAISE EXCEPTION 'iso_generation_book_upgrade';END IF;
 EXECUTE replace(body,marker,marker||$new$
 -- Interval publication takes the lock this booking already holds, so a series
 -- found empty here stays empty until the position is bound.
 IF EXISTS(SELECT FROM market_data.interval_series_revisions h WHERE h.catalog_id=catalog AND h.series_id IN(
    (b->>'awardSeries')::uuid,(b->>'instructionSeries')::uuid,(b->>'availableSeries')::uuid,(b->>'meterSeries')::uuid))
 THEN RAISE EXCEPTION 'iso_generation_series_conflict';END IF;$new$);
END$upgrade$;
COMMIT;
