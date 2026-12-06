-- Since migration 0475, security.has_permission answers in one pass. The three stacked rules it replaced, kept under
-- their renamed signatures, call only one another and nothing else calls them, so they are dropped.
BEGIN;
SET LOCAL search_path=pg_catalog;
SET LOCAL lock_timeout='5s';
SELECT 1 FROM security.epoch WHERE id=true FOR UPDATE;
SELECT pg_advisory_xact_lock(730849102);
DROP FUNCTION security.has_permission_pre_vol_surface_sweeps(text);
DROP FUNCTION security.has_permission_pre_lifecycle_jobs(text);
DROP FUNCTION security.has_pre_pilot_permission(text);
COMMIT;
