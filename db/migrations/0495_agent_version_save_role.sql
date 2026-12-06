-- An agent version is saved only with its explicit operating role. The original save signature, which recorded
-- no operating role and which only the removed /settings/ai/agents/save route called, is dropped. Versions it
-- saved hold no operating role, as a save naming none does, and stay as recorded.
BEGIN;
SET LOCAL search_path=pg_catalog;
SET LOCAL lock_timeout='5s';
SELECT 1 FROM security.epoch WHERE id=true FOR UPDATE;
SELECT pg_advisory_xact_lock(730849102);
DROP FUNCTION assistant.save_agent_version(uuid,uuid,integer,text,text,uuid,integer,text,boolean,text[],text[],integer,bigint,integer,integer,
 integer,integer,integer,integer,integer,integer);
COMMIT;
