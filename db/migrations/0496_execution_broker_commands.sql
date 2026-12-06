-- Every futures and futures-option booking and amendment names its execution brokers (D494). The signatures that
-- reconciled commands accepted before brokers were recorded, and their admission check, are dropped, so such a command
-- retried now is refused. Revisions recorded without brokers stay as recorded, and their private writers remain the
-- bodies of the broker-aware operations.
BEGIN;
SET LOCAL search_path=pg_catalog;
SET LOCAL lock_timeout='5s';
SELECT 1 FROM security.epoch WHERE id=true FOR UPDATE;
SELECT pg_advisory_xact_lock(730849102);
DROP FUNCTION security.book_futures_with_parties(uuid,uuid,uuid,uuid,text,uuid,timestamptz,timestamptz,numeric,numeric,text,uuid,integer,
 text,jsonb);
DROP FUNCTION security.amend_futures_with_parties(uuid,uuid,uuid,integer,uuid,uuid,text,uuid,timestamptz,timestamptz,timestamptz,numeric,
 numeric,text,text,text,uuid,integer,text,jsonb);
DROP FUNCTION security.book_futures_option(uuid,uuid,uuid,uuid,text,numeric,numeric,date,text,timestamptz,timestamptz,text,uuid,integer,
 text,jsonb);
DROP FUNCTION security.require_legacy_execution_replay(uuid,uuid,text,boolean);
COMMIT;
