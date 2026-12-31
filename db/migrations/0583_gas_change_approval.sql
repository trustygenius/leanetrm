-- module: gas
-- Physical gas trades join the rule of 0581 that a second person approves a change to a booked trade (D654). A booking's
-- terms are the request on the trade, an amendment's the request of its command. The amendment's method is not one of them:
-- it is the running method exactly when the request names the day its terms start, which is one (0417).
BEGIN;
SET LOCAL search_path=pg_catalog;
SET LOCAL lock_timeout='5s';
SELECT 1 FROM security.epoch WHERE id=true FOR UPDATE;
SELECT pg_advisory_xact_lock(730849102);

CREATE FUNCTION trading.gas_trade_versions(catalog uuid,trade uuid,operation uuid,described integer[]) RETURNS SETOF security.trade_version
LANGUAGE sql VOLATILE SET search_path=pg_catalog AS $$
 SELECT r.trade_id,r.revision::integer,r.effective_at::timestamptz,r.actor_id,a.reason,r.publication_order::integer,trading.gas_effective_day(a.request->>'effectiveDay')::timestamp AT TIME ZONE 'UTC',CASE WHEN r.revision=ANY(described) AND(r.revision=1 OR a.operation_id IS NOT NULL)
  THEN jsonb_strip_nulls(coalesce(a.request,t.request)-ARRAY['operationId','snapshotId','tradeId','expectedRevision','bindingId','reason','knowledgeMode','amendmentPolicy']||jsonb_build_object('product','gas')) END
 FROM trading.gas_trade_revisions r JOIN trading.trades t ON(t.catalog_id,t.id)=(r.catalog_id,r.trade_id)
 LEFT JOIN trading.gas_amendment_commands a ON(a.catalog_id,a.operation_id)=(r.catalog_id,r.operation_id)
 WHERE r.catalog_id=catalog AND r.trade_id=coalesce(trade,(SELECT x.trade_id FROM trading.gas_trade_revisions x WHERE(x.catalog_id,x.operation_id)=(catalog,operation)))
  AND(operation IS NULL OR r.operation_id=operation)
$$;
ALTER FUNCTION trading.gas_trade_versions(uuid,uuid,uuid,integer[]) OWNER TO openetrm_security_owner;
REVOKE ALL ON FUNCTION trading.gas_trade_versions(uuid,uuid,uuid,integer[]) FROM PUBLIC;
INSERT INTO security.trade_version_readers VALUES('gas','trading.gas_trade_versions');
CREATE CONSTRAINT TRIGGER second_person AFTER INSERT ON trading_ledger.gas_trade_revisions DEFERRABLE INITIALLY DEFERRED FOR EACH ROW
 WHEN(NEW.official AND NEW.revision>1) EXECUTE FUNCTION security.require_trade_change_approval();
COMMIT;
