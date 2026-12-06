-- Every worker claim names the operations it supports. The claims that named none, kept when migration 0056
-- added the pilot flag and migration 0094 the operation list, have had no caller in the worker since the
-- release that first carries migration 0094, and are dropped.
BEGIN;
SET LOCAL search_path=pg_catalog;
SET LOCAL lock_timeout='5s';
SELECT 1 FROM security.epoch WHERE id=true FOR UPDATE;
SELECT pg_advisory_xact_lock(730849102);
DROP FUNCTION automation.claim_next(uuid,integer);
DROP FUNCTION automation.claim_next(uuid,integer,boolean);
COMMIT;
