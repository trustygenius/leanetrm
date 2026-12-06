-- D544: Vol surfaces and Options as navigation and walkthrough destinations. Surface definitions is read where it is shown and
-- is not a destination. No grant, permission or command is added here: the application's catalog names the operations, every
-- command remains a proposal the person approves, and an installation's assistant settings may close any of them (D543).
BEGIN;
SET LOCAL lock_timeout='5s';
SET LOCAL statement_timeout='15s';
SET LOCAL search_path=pg_catalog;
DO $guard$
BEGIN
 IF NOT EXISTS(SELECT 1 FROM pg_proc p WHERE p.oid=to_regprocedure('assistant.is_navigation_target(assistant.turns,jsonb)')
  AND encode(sha256(convert_to(pg_get_functiondef(p.oid),'UTF8')),'hex')='fb5c9cfdce0e4e5afcf90de3316658b45622005795363e248aec91242cf878ad'
  AND pg_get_userbyid(p.proowner)='openetrm_security_owner'
  AND to_jsonb(p.proacl)='["openetrm_security_owner=X/openetrm_security_owner"]'::jsonb
  AND to_jsonb(p.proconfig)='["search_path=pg_catalog"]'::jsonb AND NOT p.prosecdef) THEN
  RAISE EXCEPTION 'surface_option_pages_upgrade: unexpected helper assistant.is_navigation_target(assistant.turns,jsonb)';
 END IF;
END $guard$;
DO $upgrade$
DECLARE definition text;before text:='''physical_operations'',''lifecycle''';
BEGIN
 definition:=pg_get_functiondef('assistant.is_navigation_target(assistant.turns,jsonb)'::regprocedure);
 IF (length(definition)-length(replace(definition,before,'')))/length(before)<>1 THEN RAISE EXCEPTION 'surface_option_pages_upgrade: unexpected pages';END IF;
 EXECUTE replace(definition,before,before||',''vol_surfaces'',''options''');
END $upgrade$;
COMMIT;
