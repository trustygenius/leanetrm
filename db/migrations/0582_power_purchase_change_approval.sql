-- module: power
-- Power purchases join the rule of 0581 that a second person approves a change to a booked trade (D654). An amendment and
-- an early end each state the date they start from, which is one of the terms: a change that starts on another date than the
-- one before it needs approval whatever else it says. The parties are the version's own; an early end does not name them.
BEGIN;
SET LOCAL search_path=pg_catalog;
SET LOCAL lock_timeout='5s';
SELECT 1 FROM security.epoch WHERE id=true FOR UPDATE;
SELECT pg_advisory_xact_lock(730849102);

CREATE FUNCTION trading.ppa_trade_versions(catalog uuid,trade uuid,operation uuid,described integer[]) RETURNS SETOF security.trade_version
LANGUAGE sql VOLATILE SET search_path=pg_catalog AS $$
 SELECT r.trade_id,r.revision::integer,r.effective_at::timestamptz,r.actor_id,r.reason,r.publication_order::integer,r.boundary_at::timestamptz,CASE WHEN r.revision=ANY(described) THEN jsonb_strip_nulls(
  r.request-ARRAY['snapshotId','action','tradeId','expectedRevision','valuationAt','effectiveAt','reason','admission','booking']
   ||jsonb_build_object('product','power_purchase','legalEntityId',r.legal_entity_id,'legalEntityRevision',r.legal_entity_revision,
    'counterpartyId',r.counterparty_id,'counterpartyRevision',r.counterparty_revision,'endsEarly',CASE WHEN r.event_kind='terminated' THEN true END,'memo',r.memo)) END
 FROM trading.ppa_trade_revisions r
 WHERE r.catalog_id=catalog AND r.trade_id=coalesce(trade,(SELECT x.trade_id FROM trading.ppa_trade_revisions x WHERE(x.catalog_id,x.operation_id)=(catalog,operation)))
  AND(operation IS NULL OR r.operation_id=operation)
$$;
ALTER FUNCTION trading.ppa_trade_versions(uuid,uuid,uuid,integer[]) OWNER TO openetrm_security_owner;
REVOKE ALL ON FUNCTION trading.ppa_trade_versions(uuid,uuid,uuid,integer[]) FROM PUBLIC;
INSERT INTO security.trade_version_readers VALUES('power_purchase','trading.ppa_trade_versions');
CREATE CONSTRAINT TRIGGER second_person AFTER INSERT ON trading_ledger.ppa_trade_revisions DEFERRABLE INITIALLY DEFERRED FOR EACH ROW
 WHEN(NEW.official AND NEW.revision>1) EXECUTE FUNCTION security.require_trade_change_approval();
COMMIT;
