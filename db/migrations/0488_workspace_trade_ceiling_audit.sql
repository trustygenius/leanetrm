-- D534: validate the published 0486 result without rewriting the functions.
-- An installation that does not match the reviewed seven-function result must
-- stop for reconciliation; this audit does not repair or undo migration 0486.
BEGIN;
SET LOCAL search_path=pg_catalog;
SET LOCAL lock_timeout='5s';
SELECT 1 FROM security.epoch WHERE id=true FOR UPDATE;
SELECT pg_advisory_xact_lock(730849102);

DO $audit$
DECLARE
 before_text constant text='(SELECT count(*) FROM trading.trades WHERE catalog_id=catalog)>=256';
 after_text constant text='(SELECT count(*) FROM trading.trades WHERE catalog_id=catalog)>=100000';
 target record;definition text;actual text;targets oid[]=ARRAY[]::oid[];
BEGIN
 FOR target IN SELECT * FROM(VALUES
   ('security.book_futures(uuid,uuid,uuid,uuid,text,uuid,timestamp with time zone,timestamp with time zone,numeric,numeric,text)','7c0158dc3748622adc46c9eb8a3f6e6a465d87292fc474bad5b7fd4359934a7d'),
   ('security.book_futures_annotated(uuid,uuid,uuid,uuid,text,uuid,timestamp with time zone,timestamp with time zone,numeric,numeric,text,uuid,integer,text)','bcd577ec060a56ca8cd03d933f3454156a76a402ea22232c3dbb8f1dac5b09a8'),
   ('security.book_futures_option_before_execution_brokers(uuid,uuid,uuid,uuid,text,numeric,numeric,date,text,timestamp with time zone,timestamp with time zone,text,uuid,integer,text,jsonb)','ae5db5522c57a50e8b321fea8c31e0b7971e5273fc6a6279c7e6c57569f76334'),
   ('security.record_futures_trade(uuid,uuid,uuid,jsonb,uuid,uuid,text,uuid,timestamp with time zone,timestamp with time zone,numeric,numeric,text,uuid,integer,text,jsonb,integer)','42c1a4c10d7b0eaf732be127872dbe9c80dc758ca2bd69bff9f7606d80e95af6'),
   ('security.save_composed_swap(uuid,uuid,uuid,integer,uuid,uuid,uuid,uuid,text,jsonb,jsonb,jsonb,numeric,numeric,boolean,timestamp with time zone,timestamp with time zone,text,text,text,jsonb,uuid[])','db20d8a02b9a0c426d21e36b49830ec26a0cab66a850bf82eace7519e5ade69c'),
   ('security.save_ppa_booking(uuid,uuid,jsonb)','91842b8fcb91294fd2e2a9374c47ee7e5194783859dfdef2fba36ec1cfad6b38'),
   ('security.save_scheduled_swap(uuid,jsonb,jsonb,numeric,timestamp with time zone,jsonb,uuid[])','03e87da865da81be2233669e590071a1ff83a08ba828a5f1bf4925a9b56bde91')
 )v(signature,digest) LOOP
  SELECT pg_get_functiondef(p.oid),encode(sha256(convert_to(
   replace(pg_get_functiondef(p.oid),after_text,before_text)||p.proowner::regrole::text||coalesce(p.proacl::text,''),'UTF8')),'hex')
   INTO definition,actual FROM pg_proc p WHERE p.oid=to_regprocedure(target.signature);
  IF actual IS DISTINCT FROM target.digest
   OR (length(definition)-length(replace(definition,after_text,'')))/length(after_text)<>1
   OR strpos(definition,before_text)>0
  THEN RAISE EXCEPTION 'workspace_trade_ceiling_audit: unexpected helper %',target.signature USING ERRCODE='55000';END IF;
  targets=array_append(targets,to_regprocedure(target.signature)::oid);
 END LOOP;
 IF EXISTS(SELECT FROM pg_proc p JOIN pg_namespace n ON n.oid=p.pronamespace
  WHERE n.nspname IN('security','trading') AND p.prokind='f'
   AND (strpos(p.prosrc,before_text)>0 OR strpos(p.prosrc,after_text)>0) AND NOT p.oid=ANY(targets))
 THEN RAISE EXCEPTION 'workspace_trade_ceiling_audit: unexpected booking path' USING ERRCODE='55000';END IF;
END$audit$;
COMMIT;
