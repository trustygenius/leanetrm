-- module: core
-- A trade drafted against a position offsets or adds to what the position is at
-- the selected close (D650). The close hides what takes effect after it, so the
-- draft could offset terms the trade no longer has. security.later_position_change
-- states the latest such change that the read's knowledge cutoff knows, or none.
-- No table changes and no row is rewritten.
-- Current consumers: TradeReads.CloseOutDraft and TradeReads.PositionAdjustmentDraft.
BEGIN;
SET LOCAL search_path=pg_catalog;
SET LOCAL lock_timeout='5s';
SELECT 1 FROM security.epoch WHERE id=true FOR UPDATE;
SELECT pg_advisory_xact_lock(730849102);

-- `terms` is a revision of the future or swap. `settlement` is the first
-- determination of a period of one of a swap's Sides; a correction or a payment
-- leaves what is open as it was. A read bound to no trading context is refused.
-- The caller has already read the position in the same context.
CREATE FUNCTION security.later_position_change(catalog uuid,trade uuid) RETURNS TABLE(kind text,effective_at timestamptz)
LANGUAGE plpgsql STABLE SECURITY DEFINER SET search_path=pg_catalog AS $$
DECLARE
 as_of timestamptz;
 known_at timestamptz;
 known_through integer;
BEGIN
 PERFORM settlement_data.require_swap_authority(catalog,false);
 SELECT c.trading_as_of,t.known_at,x.known_through INTO as_of,known_at,known_through
 FROM security.request_contexts c
 JOIN security.operation_knowledge t ON(t.catalog_id,t.id)=(c.market_catalog_id,c.market_context_id)
 JOIN security.operation_trading x ON(x.catalog_id,x.context_id)=(t.catalog_id,t.id)
 WHERE c.backend_pid=pg_backend_pid() AND c.transaction_id=pg_current_xact_id_if_assigned()
  AND c.runtime_login=session_user AND t.catalog_id=catalog;
 IF as_of IS NULL THEN RAISE EXCEPTION 'trading_context'; END IF;
 RETURN QUERY
 SELECT l.kind,l.effective_at::timestamptz FROM(
  SELECT 'terms' AS kind,r.effective_at,r.publication_order FROM trading.trade_revisions r
   WHERE(r.catalog_id,r.trade_id)=(catalog,trade)
  UNION ALL
  SELECT 'terms',r.effective_at,r.publication_order FROM trading.swap_trade_revisions r
   WHERE(r.catalog_id,r.trade_id)=(catalog,trade)
  UNION ALL
  SELECT 'settlement',d.effective_at,d.publication_order FROM settlement_data.swap_occurrences o
   JOIN settlement_data.swap_determinations d ON(d.catalog_id,d.occurrence_id,d.ordinal)=(o.catalog_id,o.id,1)
   WHERE(o.catalog_id,o.trade_id)=(catalog,trade)
 )l
 JOIN trading.knowledge_receipts k ON(k.catalog_id,k.publication_order)=(catalog,l.publication_order)
 WHERE l.effective_at>as_of AND l.publication_order<=known_through AND k.known_from<=known_at
 ORDER BY l.effective_at DESC,l.publication_order DESC LIMIT 1;
END$$;
ALTER FUNCTION security.later_position_change(uuid,uuid) OWNER TO openetrm_security_owner;
REVOKE ALL ON FUNCTION security.later_position_change(uuid,uuid) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION security.later_position_change(uuid,uuid) TO openetrm_runtime;
COMMIT;
