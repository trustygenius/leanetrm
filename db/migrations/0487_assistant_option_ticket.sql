-- D535 current consumer: the New futures option page as a walkthrough destination, and unsaved option
-- ticket presentation fields. No business reader, grant, command or runtime contract is added:
-- an agent still cannot book an option.
BEGIN;
SET LOCAL lock_timeout='5s';
SET LOCAL statement_timeout='15s';
SET LOCAL search_path=pg_catalog;
DO $guard$
DECLARE helper record;
BEGIN
 FOR helper IN SELECT * FROM (VALUES
  ('assistant.is_navigation_target(assistant.turns,jsonb)','44dd768fdc0816dbb78601ff4589cc9193f6097e92f01307b48de09b2044a58a'),
  ('assistant.is_walkthrough(assistant.turns,jsonb)','6867732178a92cf77154d93aba5947e391eb8cebde494cded6363ea5c05ce0bb')
 ) AS reviewed(signature,hash) LOOP
  IF NOT EXISTS(SELECT 1 FROM pg_proc p WHERE p.oid=to_regprocedure(helper.signature)
   AND encode(sha256(convert_to(pg_get_functiondef(p.oid),'UTF8')),'hex')=helper.hash
   AND pg_get_userbyid(p.proowner)='openetrm_security_owner'
   AND to_jsonb(p.proacl)='["openetrm_security_owner=X/openetrm_security_owner"]'::jsonb
   AND to_jsonb(p.proconfig)='["search_path=pg_catalog"]'::jsonb AND NOT p.prosecdef) THEN
   RAISE EXCEPTION 'option_ticket_assistant_upgrade: unexpected helper %',helper.signature;
  END IF;
 END LOOP;
END $guard$;
DO $upgrade$
DECLARE definition text;before text;
BEGIN
 definition:=pg_get_functiondef('assistant.is_navigation_target(assistant.turns,jsonb)'::regprocedure);
 before:='''blotter_new_future'',''blotter_new_swap''';
 IF (length(definition)-length(replace(definition,before,'')))/length(before)<>1 THEN RAISE EXCEPTION 'option_ticket_assistant: unexpected pages';END IF;
 EXECUTE replace(definition,before,before||',''blotter_new_option''');
 definition:=pg_get_functiondef('assistant.is_walkthrough(assistant.turns,jsonb)'::regprocedure);
 before:='''swap.fixedDirection'',''swap.priceMode''';
 IF (length(definition)-length(replace(definition,before,'')))/length(before)<>1 THEN RAISE EXCEPTION 'option_ticket_assistant: unexpected fields';END IF;
 EXECUTE replace(definition,before,before||',''option.series'',''option.side'',''option.lots'',''option.premium'',''option.premiumPaymentDate'',''option.premiumStyle''');
END $upgrade$;
COMMIT;
