-- An ask carries no per-question history choice: the replay-only entry point that accepted one is dropped. The turn
-- functions that accepted turns_v22 beside turns_v23 accept only turns_v23, the runtime set the application ships, and
-- the upgrade refuses while a turns_v22 turn is unfinished. Finished turns of every runtime set stay as recorded, so the
-- turn constraints still name turns_v22.
BEGIN;
SET LOCAL search_path=pg_catalog;
SET LOCAL lock_timeout='5s';
SELECT 1 FROM security.epoch WHERE id=true FOR UPDATE;
SELECT pg_advisory_xact_lock(730849102);
DO $guard$DECLARE spec record;p pg_proc;BEGIN
 FOR spec IN SELECT * FROM(VALUES
  ('assistant.ask_turn_core(uuid,text,uuid,uuid,integer,text,jsonb,uuid,text,uuid,uuid,text,text,timestamp with time zone,text,bigint,text,integer,integer,integer)',
   '4307f722d32c349264e2851685cfd5d40f71a362b85b7d4d43cb33b6a1ad0829','{search_path=pg_catalog,TimeZone=UTC}',
   '{openetrm_security_owner=X/openetrm_security_owner}'),
  ('assistant.pin_market_turn(uuid,bytea,date,jsonb)',
   '4cdc782ccb7b4f3feed3934588da454bbe4979fcf74f5184a6f9016f629830bd','{search_path=pg_catalog,TimeZone=UTC}',
   '{openetrm_security_owner=X/openetrm_security_owner}'),
  ('assistant.record_tool_step(uuid,bytea,text,text,jsonb,text,timestamp with time zone,jsonb,jsonb,jsonb)',
   '2d6ec4b0d40d6987afab4da6adc86cdeecfc8cf6ef276c2bb11d675dc2650f37','{search_path=pg_catalog}',
   '{openetrm_security_owner=X/openetrm_security_owner,openetrm_runtime=X/openetrm_security_owner}'),
  ('assistant.resolve_turn_context(uuid,bytea,date,jsonb)',
   '8a3bf74c54d945a94ea62bfdbcf932e991ff0e43e4d448a11be82582bc1de69c','{search_path=pg_catalog,TimeZone=UTC}',
   '{openetrm_security_owner=X/openetrm_security_owner,openetrm_runtime=X/openetrm_security_owner}'),
  ('assistant.start_turn_without_page_prompt(uuid,bytea)',
   '2b6808266540147fdafe5ce206002f85ef3804efa578a574c7e9b5af45c7ea68','{search_path=pg_catalog,TimeZone=UTC}',
   '{openetrm_security_owner=X/openetrm_security_owner}')
 )v(signature,sha,config,acl) LOOP
  SELECT * INTO p FROM pg_proc WHERE oid=to_regprocedure(spec.signature);
  IF NOT FOUND OR encode(sha256(convert_to(p.prosrc,'UTF8')),'hex')<>spec.sha
   OR p.proowner<>'openetrm_security_owner'::regrole OR NOT p.prosecdef OR p.proconfig IS DISTINCT FROM spec.config::text[]
   OR p.provolatile<>'v' OR p.proisstrict OR p.proleakproof OR p.proparallel<>'u' OR p.proacl::text IS DISTINCT FROM spec.acl
   OR p.prolang<>(SELECT oid FROM pg_language WHERE lanname='plpgsql')
  THEN RAISE EXCEPTION 'current_turn_runtime_upgrade: unexpected helper %',spec.signature;END IF;
 END LOOP;
END$guard$;
-- No turn may be admitted or change state while the upgrade decides.
LOCK TABLE assistant.turns IN SHARE MODE;
DO $turns$BEGIN
 IF EXISTS(SELECT 1 FROM assistant.turns WHERE runtime_set='turns_v22' AND state IN('queued','running','cancel_requested'))
 THEN RAISE EXCEPTION 'current_turn_runtime_upgrade: unfinished turns_v22 turns' USING ERRCODE='55000',
  HINT='Start the installed release once and stop it: its assistant worker ends the unfinished turns of earlier worker '||
   'generations as interrupted. Then apply the migration again.';END IF;
END$turns$;
DROP FUNCTION assistant.ask_turn(uuid,text,uuid,uuid,integer,text,jsonb,uuid,text,uuid,uuid,text,text,timestamptz,text,bigint,text,integer,integer,
 integer,boolean);
-- Each guarded definition names both runtime sets exactly once.
DO $runtime$DECLARE change record;BEGIN
 FOR change IN SELECT * FROM(VALUES
  ('assistant.ask_turn_core(uuid,text,uuid,uuid,integer,text,jsonb,uuid,text,uuid,uuid,text,text,timestamp with time zone,text,bigint,text,integer,integer,integer)',
   'runtime_set NOT IN(''turns_v22'',''turns_v23'')','runtime_set<>''turns_v23'''),
  ('assistant.pin_market_turn(uuid,bytea,date,jsonb)','runtime_set IN(''turns_v22'',''turns_v23'')','runtime_set=''turns_v23'''),
  ('assistant.record_tool_step(uuid,bytea,text,text,jsonb,text,timestamp with time zone,jsonb,jsonb,jsonb)',
   'runtime_set NOT IN(''turns_v22'',''turns_v23'')','runtime_set<>''turns_v23'''),
  ('assistant.resolve_turn_context(uuid,bytea,date,jsonb)','runtime_set NOT IN(''turns_v22'',''turns_v23'')','runtime_set<>''turns_v23'''),
  ('assistant.start_turn_without_page_prompt(uuid,bytea)','runtime_set NOT IN(''turns_v22'',''turns_v23'')','runtime_set<>''turns_v23''')
 )v(signature,before,after) LOOP
  EXECUTE replace(pg_get_functiondef(change.signature::regprocedure),change.before,change.after);
 END LOOP;
END$runtime$;
COMMIT;
