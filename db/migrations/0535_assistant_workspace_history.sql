-- module: core
-- Earlier turns that read the workspace stay in a follow-up's history (§7.6).
-- A workspace source records the owner's own access (a permission, catalog scope or installation capability), which
-- the agent reaches only through UseAssistantWorkspace (assistant.agent_access). The history check required the current
-- grant to list the recorded permission itself, which an agent grant never does for a permission such as ManageAccess,
-- so a follow-up withheld every earlier turn that had used a workspace tool. For those sources the grant now has to list
-- UseAssistantWorkspace, as agent_access requires; assistant.sources_readable still rechecks the owner's recorded access.
BEGIN;
SET LOCAL lock_timeout='5s';
SET LOCAL statement_timeout='15s';
SET LOCAL search_path=pg_catalog;
-- No request is admitted while the rule changes.
SELECT 1 FROM security.epoch WHERE id FOR UPDATE;

DO $$
DECLARE
 signature constant text:='assistant.ask_turn_core(uuid,text,uuid,uuid,integer,text,jsonb,uuid,text,uuid,uuid,text,text,timestamp with time zone,text,bigint,text,integer,integer,integer)';
 helper pg_proc;
 definition text;
BEGIN
 SELECT * INTO helper FROM pg_proc WHERE oid=to_regprocedure(signature);
 definition:=pg_get_functiondef(helper.oid);
 -- The released definition exactly, with its owner and privileges; anything else is refused rather than patched.
 IF helper.oid IS NULL
  OR encode(sha256(convert_to(definition,'UTF8')),'hex') IS DISTINCT FROM 'cd132b80185919fdacc37fcbb7723c67128ddf2c70cd724ccc22219adcf65156'
  OR pg_get_userbyid(helper.proowner) IS DISTINCT FROM 'openetrm_security_owner'
  OR (SELECT array_agg(x::text ORDER BY x::text) FROM unnest(coalesce(helper.proacl,acldefault('f',helper.proowner))) x)
   IS DISTINCT FROM ARRAY['openetrm_security_owner=X/openetrm_security_owner'] THEN
  RAISE EXCEPTION 'assistant_workspace_history: unexpected helper %',signature;
 END IF;
 EXECUTE replace(definition,
  'WHERE p.delegation_id=delegation AND p.permission=s.permission)',
  'WHERE p.delegation_id=delegation AND p.permission=CASE WHEN s.access IN(''workspace_access'','
   ||'''workspace_market_access'',''workspace_reference_access'',''workspace_installation_jobs'','
   ||'''workspace_installation_infrastructure'') THEN ''UseAssistantWorkspace'' ELSE s.permission END)');
END$$;
COMMIT;
