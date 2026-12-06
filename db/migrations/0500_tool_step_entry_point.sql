-- Every tool step is recorded through the entry point that checks presentation plans. The nine-argument
-- recorder it runs under the owner's rights, granted to the application since migration 0086, has had no caller
-- in the API since the release that first carries migration 0195, and the application may no longer call it.
BEGIN;
SET LOCAL search_path=pg_catalog;
SET LOCAL lock_timeout='5s';
SELECT 1 FROM security.epoch WHERE id=true FOR UPDATE;
SELECT pg_advisory_xact_lock(730849102);
REVOKE EXECUTE ON FUNCTION assistant.record_tool_step(uuid,bytea,text,text,jsonb,text,timestamptz,jsonb,jsonb)
 FROM openetrm_runtime;
COMMIT;
