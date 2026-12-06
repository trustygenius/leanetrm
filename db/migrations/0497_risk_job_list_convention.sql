-- Every risk job list names its convention filter, NULL for all conventions. The one-argument risk.list,
-- kept beside the filtered list since migration 0074, has had no caller in the API since the release that
-- first carries migration 0080, and is dropped.
BEGIN;
SET LOCAL search_path=pg_catalog;
SET LOCAL lock_timeout='5s';
SELECT 1 FROM security.epoch WHERE id=true FOR UPDATE;
SELECT pg_advisory_xact_lock(730849102);
DROP FUNCTION risk.list(uuid);
COMMIT;
