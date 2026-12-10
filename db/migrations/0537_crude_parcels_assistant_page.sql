-- module: core
-- F5: admit operating-date-pinned crude_parcels assistant page reports on turns_v24,
-- preserving exact close/frame exclusions and existing prompt/setting governance (D562).
BEGIN;
SET LOCAL lock_timeout='5s';
SET LOCAL statement_timeout='15s';
SET LOCAL search_path=pg_catalog;
SELECT 1 FROM security.epoch WHERE id FOR UPDATE;

DO $$
DECLARE
 item record;
 helper pg_proc;
 definition text;
 updated text;
BEGIN
 FOR item IN SELECT * FROM(VALUES
  ('assistant.composite_page_report_valid(jsonb)',
   '935524da6e00bfc68ce989dbe862de878374c89d7f4c0d259764f834d21726ff',
   ARRAY['openetrm_security_owner=X/openetrm_security_owner'],
   'p->>''kind'' NOT IN(''facility_quantities'',''physical_operations'')',
   'p->>''kind'' NOT IN(''facility_quantities'',''physical_operations'',''crude_parcels'')'),
  ('assistant.pin_installation_instructions()',
   '77fa7267c4a558f810b66d36ce323efa03f21906cd48a271dc6bdeabf6fc62d6',
   ARRAY['openetrm_security_owner=X/openetrm_security_owner'],
   'WHERE p ? ''businessDate'' OR p->>''kind''=''facility_quantities''',
   'WHERE p ? ''businessDate'' OR p->>''kind'' IN(''facility_quantities'',''crude_parcels'')'),
  ('assistant.resolve_turn_context(uuid,bytea,date,jsonb)',
   'ec2e855b9c6713213db93806af83a17d810af0a0a1dc64d102c1112d166ba85c',
   ARRAY['openetrm_runtime=X/openetrm_security_owner','openetrm_security_owner=X/openetrm_security_owner'],
   'WHERE p ? ''businessDate'' OR p->>''kind''=''facility_quantities''',
   'WHERE p ? ''businessDate'' OR p->>''kind'' IN(''facility_quantities'',''crude_parcels'')'),
  ('assistant.pin_turn(uuid,bytea,date,jsonb)',
   '289ac57998b6d9abbae211dba634b5fa838b01969f3a9dcd067b8dc102dd41bb',
   ARRAY['openetrm_runtime=X/openetrm_security_owner','openetrm_security_owner=X/openetrm_security_owner'],
   'WHERE p->>''kind''=''facility_quantities'' AND NOT(p ? ''businessDate'')',
   'WHERE p->>''kind'' IN(''facility_quantities'',''crude_parcels'') AND NOT(p ? ''businessDate'')')
 ) v(signature,digest,expected_acl,before_sql,after_sql) LOOP
  SELECT * INTO helper FROM pg_proc WHERE oid=to_regprocedure(item.signature);
  IF helper.oid IS NULL THEN
   RAISE EXCEPTION 'crude_parcels_assistant_upgrade: missing helper %',item.signature;
  END IF;
  definition:=pg_get_functiondef(helper.oid);
  IF encode(sha256(convert_to(definition,'UTF8')),'hex') IS DISTINCT FROM item.digest
   OR pg_get_userbyid(helper.proowner) IS DISTINCT FROM 'openetrm_security_owner'
   OR (SELECT array_agg(x::text ORDER BY x::text COLLATE "C") FROM unnest(coalesce(helper.proacl,acldefault('f',helper.proowner))) x)
    IS DISTINCT FROM item.expected_acl THEN
   RAISE EXCEPTION 'crude_parcels_assistant_upgrade: unexpected helper %',item.signature;
  END IF;
  IF (length(definition)-length(replace(definition,item.before_sql,'')))/length(item.before_sql)<>1 THEN
   RAISE EXCEPTION 'crude_parcels_assistant_upgrade: unexpected patch target in %',item.signature;
  END IF;
  updated:=replace(definition,item.before_sql,item.after_sql);
  IF item.signature='assistant.pin_turn(uuid,bytea,date,jsonb)' THEN
   IF (length(updated)-length(replace(updated,'NOT IN(''facility_quantities'',''physical_operations'')','')))/length('NOT IN(''facility_quantities'',''physical_operations'')')<>1 THEN
    RAISE EXCEPTION 'crude_parcels_assistant_upgrade: unexpected date panel list in %',item.signature;
   END IF;
   updated:=replace(updated,
    'NOT IN(''facility_quantities'',''physical_operations'')',
    'NOT IN(''facility_quantities'',''physical_operations'',''crude_parcels'')');
  END IF;
  EXECUTE updated;
 END LOOP;
END$$;
COMMIT;
