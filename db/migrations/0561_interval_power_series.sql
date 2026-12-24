-- module: core
-- Award, dispatch and availability series require a power quantity specification.
BEGIN;
SET LOCAL search_path=pg_catalog;
SET LOCAL lock_timeout='5s';
SELECT 1 FROM security.epoch WHERE id FOR UPDATE;
SELECT pg_advisory_xact_lock(730849102);

ALTER TABLE market_data.interval_series
 DROP CONSTRAINT interval_series_kind_check,
 DROP CONSTRAINT interval_series_check,
 ADD CONSTRAINT interval_series_kind_check CHECK(kind IN(
  'additive_price_shape','multiplicative_price_shape','capacity_factor_forecast',
  'metered_energy','da_award_power','rt_dispatch_power','available_power')),
 ADD CONSTRAINT interval_series_check CHECK(
  (quote_code IS NOT NULL)=(kind='additive_price_shape')
  AND (value_code IS NOT NULL)=(kind IN('multiplicative_price_shape','capacity_factor_forecast'))
  AND (quantity_code IS NOT NULL)=(kind IN('metered_energy','da_award_power','rt_dispatch_power','available_power')));

-- Keep the certified definition operation, its current grants and its replay contract.
DO $definition$
DECLARE body text; test text:='WHEN define_interval_series.kind=''metered_energy'' THEN EXISTS';
 assignment text:='WHEN define_interval_series.kind=''metered_energy'' THEN specification END';
BEGIN
 body:=pg_get_functiondef('market_data.define_interval_series(uuid,text,uuid,uuid,uuid,text,text,text,text,text,integer)'::regprocedure);
 IF strpos(body,test)=0 OR strpos(body,assignment)=0 THEN RAISE EXCEPTION 'interval_series_definition_upgrade';END IF;
 body:=replace(body,test,$insert$WHEN define_interval_series.kind IN('da_award_power','rt_dispatch_power','available_power')
    THEN EXISTS(SELECT 1 FROM ref_data.quantity_specifications q
     WHERE(q.catalog_id,q.revision_id,q.code,q.dimension_code)=(reference_catalog,reference_revision,specification,'power'))
   $insert$||test);
 EXECUTE replace(body,assignment,
  $insert$WHEN define_interval_series.kind IN('metered_energy','da_award_power','rt_dispatch_power','available_power') THEN specification END$insert$);
END$definition$;
COMMIT;
