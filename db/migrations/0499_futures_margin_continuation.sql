-- Every futures margin determination names its delivery continuation, NULL for none. The three-argument
-- determination, kept beside it since migration 0275, has had no caller in any released API, which has always
-- named the continuation, and is dropped.
BEGIN;
SET LOCAL search_path=pg_catalog;
SET LOCAL lock_timeout='5s';
SELECT 1 FROM security.epoch WHERE id=true FOR UPDATE;
SELECT pg_advisory_xact_lock(730849102);
DROP FUNCTION settlement_data.determine_futures_margin(uuid,jsonb,jsonb);
COMMIT;
