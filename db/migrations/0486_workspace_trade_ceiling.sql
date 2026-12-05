-- D534: a workspace refused every new futures, listed option, financial swap and PPA booking once it held 256 trades of
-- any product. The ceiling dated from the first futures bookings (0011) and was copied into each later booking path; it
-- counts every trade in the catalog, physical gas, crude and LNG included, so a desk that had booked 256 trades of
-- anything could book no further futures. The booking paths now refuse at 100,000 trades, the bound the futures domain
-- already states for a trade set (Futures.cs). Nothing else in these functions changes; each keeps its own refusal code.
BEGIN;
SET LOCAL search_path=pg_catalog;
SET LOCAL lock_timeout='5s';
SELECT 1 FROM security.epoch WHERE id=true FOR UPDATE;
SELECT pg_advisory_xact_lock(730849102);

DO $patch$
DECLARE
 before_text constant text='(SELECT count(*) FROM trading.trades WHERE catalog_id=catalog)>=256';
 after_text constant text='(SELECT count(*) FROM trading.trades WHERE catalog_id=catalog)>=100000';
 target record;definition text;patched integer=0;
BEGIN
 -- Every booking path that states the ceiling, as installed: each states it exactly once. Replacing a definition keeps
 -- its owner, privileges, security and search path.
 FOR target IN SELECT p.oid,p.oid::regprocedure signature FROM pg_proc p JOIN pg_namespace n ON n.oid=p.pronamespace
  WHERE n.nspname='security' AND p.prokind='f' AND strpos(p.prosrc,before_text)>0 ORDER BY p.oid::regprocedure::text LOOP
  definition=pg_get_functiondef(target.oid);
  IF(length(definition)-length(replace(definition,before_text,'')))/length(before_text)<>1
  THEN RAISE EXCEPTION 'workspace_trade_ceiling_upgrade: unexpected text in %',target.signature USING ERRCODE='55000';END IF;
  EXECUTE replace(definition,before_text,after_text);
  patched=patched+1;
 END LOOP;
 IF patched=0 THEN RAISE EXCEPTION 'workspace_trade_ceiling_upgrade: no booking path states the ceiling' USING ERRCODE='55000';END IF;
 IF EXISTS(SELECT FROM pg_proc p JOIN pg_namespace n ON n.oid=p.pronamespace
  WHERE n.nspname IN('security','trading') AND p.prosrc ~ 'count\(\*\) FROM trading\.trades WHERE catalog_id=catalog\)>=256')
 THEN RAISE EXCEPTION 'workspace_trade_ceiling_upgrade: a 256-trade ceiling remains' USING ERRCODE='55000';END IF;
END$patch$;
COMMIT;
