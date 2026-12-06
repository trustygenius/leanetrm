-- Installation-owned assistant settings, for the application and for each page (D543). They only narrow what the
-- assistant may do: the agent version's tools, the person's permissions and the application's catalog of operations still
-- bound every read and proposal. Nothing is seeded: an installation with no settings behaves as before.
BEGIN;
SET LOCAL lock_timeout='5s';
SET LOCAL statement_timeout='15s';
SET LOCAL search_path=pg_catalog;
SELECT pg_advisory_xact_lock(730849102);
DO $assistant_settings_guard$DECLARE expected jsonb;helper pg_proc;actual_acl jsonb;expected_acl jsonb;BEGIN
 FOR expected IN SELECT value FROM jsonb_array_elements($assistant_helpers$
[{"signature":"assistant.is_prompt_page(text)","definition":"1925384262b06c9830158dad431a4031132dfe603812b8eda016bc2d91a049d8","owner":"openetrm_security_owner","config":["search_path=pg_catalog"],"definer":false,"volatility":"i","acl":["openetrm_security_owner=X/openetrm_security_owner"]},{"signature":"assistant.grant_actor(boolean)","definition":"4aaf7c789d860df03d222e891b74008dafb6aae71d01a77b17219c35621a7503","owner":"openetrm_security_owner","config":["search_path=pg_catalog"],"definer":false,"volatility":"v","acl":["openetrm_security_owner=X/openetrm_security_owner"]},{"signature":"security.has_permission(text)","definition":"5276a5658edf38481447ed27c7e62cf89565bd93c84df0613fd601f68e3e0513","owner":"openetrm_security_owner","config":["search_path=pg_catalog"],"definer":true,"volatility":"v","acl":["openetrm_runtime=X/openetrm_security_owner","openetrm_security_owner=X/openetrm_security_owner"]},{"signature":"assistant.start_turn(uuid,bytea)","definition":"e7670671ad222943128bb7afca4348957b2024ed0af3b66a41c6d95bc361b3b6","owner":"openetrm_security_owner","config":["search_path=pg_catalog"],"definer":true,"volatility":"v","acl":["openetrm_runtime=X/openetrm_security_owner","openetrm_security_owner=X/openetrm_security_owner"]},{"signature":"market_data.guard_knowledge_receipt()","definition":"a376e86bfb72c2f4fd49e1659c29ae0df0503c2f98c7b096a92fb11cbac5122d","owner":"@migration_owner","config":["search_path=pg_catalog"],"definer":false,"volatility":"v","acl":["@migration_owner=X/@migration_owner"]}]
$assistant_helpers$::jsonb) LOOP
  SELECT * INTO helper FROM pg_proc WHERE oid=to_regprocedure(expected->>'signature');
  SELECT jsonb_agg(x::text ORDER BY x::text) INTO actual_acl FROM unnest(coalesce(helper.proacl,acldefault('f',helper.proowner))) x;
  SELECT jsonb_agg(value ORDER BY value) INTO expected_acl FROM(
   SELECT replace(value,'@migration_owner',quote_ident(current_user))::aclitem::text value FROM jsonb_array_elements_text(expected->'acl')) a;
  IF helper.oid IS NULL OR encode(sha256(convert_to(pg_get_functiondef(helper.oid),'UTF8')),'hex') IS DISTINCT FROM expected->>'definition' OR
   pg_get_userbyid(helper.proowner) IS DISTINCT FROM(CASE expected->>'owner' WHEN '@migration_owner' THEN current_user ELSE expected->>'owner' END) OR
   helper.prosecdef IS DISTINCT FROM(expected->>'definer')::boolean OR helper.provolatile IS DISTINCT FROM(expected->>'volatility')::"char" OR
   coalesce(to_jsonb(helper.proconfig),'null'::jsonb) IS DISTINCT FROM expected->'config' OR
   actual_acl IS DISTINCT FROM expected_acl THEN RAISE EXCEPTION 'assistant_settings_upgrade: unexpected helper %',expected->>'signature';END IF;
 END LOOP;
END$assistant_settings_guard$;

-- A scope's settings: each member optional, an absent one inheriting. "page", "reads" and "proposals" are allow or deny;
-- "tools" and "operations" map a tool or operation id to allow or deny. The application checks the ids it offers.
CREATE FUNCTION assistant.is_page_settings(settings jsonb) RETURNS boolean LANGUAGE sql IMMUTABLE SET search_path=pg_catalog AS $$
 SELECT jsonb_typeof(settings)='object' AND length(settings::text)<=65536
  AND NOT EXISTS(SELECT 1 FROM jsonb_each(settings) e WHERE NOT(
   e.key IN('page','reads','proposals') AND e.value IN('"allow"'::jsonb,'"deny"'::jsonb) OR
   e.key IN('tools','operations') AND jsonb_typeof(e.value)='object' AND NOT EXISTS(SELECT 1 FROM jsonb_each(e.value) x
    WHERE x.key !~ '^[a-z][a-z0-9_.-]{0,127}$' OR x.value NOT IN('"allow"'::jsonb,'"deny"'::jsonb))));
$$;
CREATE FUNCTION assistant.is_setting_scope(scope text) RETURNS boolean LANGUAGE sql STABLE SET search_path=pg_catalog AS $$
 SELECT scope='application' OR assistant.is_prompt_page(scope);
$$;
CREATE TABLE assistant.page_setting_versions(
 tenant_id uuid NOT NULL,workspace_id uuid NOT NULL,scope text NOT NULL CHECK(assistant.is_setting_scope(scope)),
 version integer NOT NULL CHECK(version>0),settings jsonb NOT NULL CHECK(assistant.is_page_settings(settings)),
 actor_id uuid NOT NULL REFERENCES security.principals(id),recorded_at ref_data.instant NOT NULL,
 PRIMARY KEY(tenant_id,workspace_id,scope,version),
 FOREIGN KEY(tenant_id,workspace_id) REFERENCES security.workspaces(tenant_id,id)
);
CREATE TABLE assistant.page_setting_commands(
 tenant_id uuid NOT NULL,workspace_id uuid NOT NULL,actor_id uuid NOT NULL REFERENCES security.principals(id),request_id uuid NOT NULL,
 scope text NOT NULL,expected_version integer NOT NULL,settings jsonb NOT NULL,version integer NOT NULL,
 PRIMARY KEY(tenant_id,workspace_id,actor_id,request_id),
 FOREIGN KEY(tenant_id,workspace_id,scope,version) REFERENCES assistant.page_setting_versions
);
-- Every scope's version current at ask. Later settings cannot enter an existing turn.
CREATE TABLE assistant.turn_page_setting_pins(
 turn_id uuid NOT NULL REFERENCES assistant.turns(id),tenant_id uuid NOT NULL,workspace_id uuid NOT NULL,scope text NOT NULL,
 version integer NOT NULL CHECK(version>0),PRIMARY KEY(turn_id,scope),
 FOREIGN KEY(tenant_id,workspace_id,scope,version) REFERENCES assistant.page_setting_versions
);
DO $$DECLARE t text;BEGIN
 FOREACH t IN ARRAY ARRAY['page_setting_versions','page_setting_commands','turn_page_setting_pins'] LOOP
  EXECUTE format('ALTER TABLE assistant.%I OWNER TO openetrm_security_owner',t);
  EXECUTE format('ALTER TABLE assistant.%I ENABLE ROW LEVEL SECURITY',t);
  EXECUTE format('ALTER TABLE assistant.%I FORCE ROW LEVEL SECURITY',t);
  EXECUTE format('CREATE POLICY owner_access ON assistant.%I TO openetrm_security_owner USING(true) WITH CHECK(true)',t);
  EXECUTE format('CREATE TRIGGER immutable BEFORE UPDATE OR DELETE ON assistant.%I FOR EACH ROW EXECUTE FUNCTION market_data.guard_knowledge_receipt()',t);
 END LOOP;
END$$;
CREATE FUNCTION assistant.pin_page_settings() RETURNS trigger LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog AS $$
BEGIN
 INSERT INTO assistant.turn_page_setting_pins SELECT NEW.id,NEW.tenant_id,NEW.workspace_id,v.scope,max(v.version)
  FROM assistant.page_setting_versions v WHERE(v.tenant_id,v.workspace_id)=(NEW.tenant_id,NEW.workspace_id) GROUP BY v.scope;
 RETURN NEW;
END$$;
CREATE TRIGGER page_settings AFTER INSERT ON assistant.turns FOR EACH ROW EXECUTE FUNCTION assistant.pin_page_settings();

CREATE FUNCTION assistant.page_setting_directory() RETURNS jsonb LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog AS $$
DECLARE c security.request_contexts:=assistant.grant_actor(false);result jsonb;
BEGIN
 IF NOT security.has_permission('ManageAssistantPrompts') THEN RAISE EXCEPTION 'No prompt administration permission' USING ERRCODE='42501';END IF;
 SELECT jsonb_build_object('settings',coalesce(jsonb_agg(to_jsonb(v)-'tenant_id'-'workspace_id' ORDER BY scope,version DESC),'[]'::jsonb))
 INTO result FROM assistant.page_setting_versions v WHERE(v.tenant_id,v.workspace_id)=(c.tenant_id,c.workspace_id);
 RETURN result;
END$$;
CREATE FUNCTION assistant.save_page_setting(request uuid,scope text,expected integer,settings jsonb) RETURNS jsonb
LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog AS $$
DECLARE c security.request_contexts:=assistant.grant_actor(false);previous assistant.page_setting_commands;head assistant.page_setting_versions;next integer;
BEGIN
 IF NOT security.has_permission('ManageAssistantPrompts') THEN RAISE EXCEPTION 'No prompt administration permission' USING ERRCODE='42501';END IF;
 IF request IS NULL OR request='00000000-0000-0000-0000-000000000000' OR NOT coalesce(assistant.is_setting_scope(scope),false)
  OR expected IS NULL OR expected<0 OR NOT coalesce(assistant.is_page_settings(settings),false) THEN RAISE EXCEPTION 'page_setting_input';END IF;
 PERFORM pg_advisory_xact_lock(hashtextextended(c.workspace_id::text||':assistant_page_setting:'||scope,0));
 IF NOT security.has_permission('ManageAssistantPrompts') THEN RAISE EXCEPTION 'Prompt administration permission expired' USING ERRCODE='42501';END IF;
 SELECT * INTO previous FROM assistant.page_setting_commands x
  WHERE(x.tenant_id,x.workspace_id,x.actor_id,x.request_id)=(c.tenant_id,c.workspace_id,c.actor_id,request);
 IF FOUND THEN
  IF(previous.scope,previous.expected_version,previous.settings) IS DISTINCT FROM(scope,expected,settings) THEN RAISE EXCEPTION 'page_setting_conflict';END IF;
  RETURN jsonb_build_object('scope',scope,'version',previous.version);
 END IF;
 SELECT * INTO head FROM assistant.page_setting_versions v
  WHERE(v.tenant_id,v.workspace_id,v.scope)=(c.tenant_id,c.workspace_id,save_page_setting.scope) ORDER BY version DESC LIMIT 1;
 IF coalesce(head.version,0)<>expected THEN RAISE EXCEPTION 'page_setting_version_conflict';END IF;
 IF head.version IS NOT NULL AND head.settings=settings THEN next:=head.version;
 ELSE
  next:=coalesce(head.version,0)+1;
  INSERT INTO assistant.page_setting_versions VALUES(c.tenant_id,c.workspace_id,scope,next,settings,c.actor_id,clock_timestamp());
 END IF;
 INSERT INTO assistant.page_setting_commands VALUES(c.tenant_id,c.workspace_id,c.actor_id,request,scope,expected,settings,next);
 IF NOT security.has_permission('ManageAssistantPrompts') THEN RAISE EXCEPTION 'Prompt administration permission expired' USING ERRCODE='42501';END IF;
 RETURN jsonb_build_object('scope',scope,'version',next);
END$$;

-- Keep the qualified start behavior intact and add the turn's pinned settings to its worker-only answer.
ALTER FUNCTION assistant.start_turn(uuid,bytea) RENAME TO start_turn_without_page_settings;
REVOKE ALL ON FUNCTION assistant.start_turn_without_page_settings(uuid,bytea) FROM openetrm_runtime;
CREATE FUNCTION assistant.start_turn(turn uuid,token bytea) RETURNS jsonb LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog AS $$
DECLARE result jsonb:=assistant.start_turn_without_page_settings(turn,token);settings jsonb;
BEGIN
 IF result ? 'started' THEN
  SELECT coalesce(jsonb_object_agg(p.scope,v.settings),'{}'::jsonb) INTO settings FROM assistant.turn_page_setting_pins p
   JOIN assistant.page_setting_versions v ON(v.tenant_id,v.workspace_id,v.scope,v.version)=(p.tenant_id,p.workspace_id,p.scope,p.version)
   WHERE p.turn_id=turn;
  result:=jsonb_set(result,'{started}',(result->'started')||jsonb_build_object('pageSettings',settings));
 END IF;
 RETURN result;
END$$;
DO $$DECLARE f text;BEGIN
 FOREACH f IN ARRAY ARRAY['assistant.is_page_settings(jsonb)','assistant.is_setting_scope(text)','assistant.pin_page_settings()',
  'assistant.page_setting_directory()','assistant.save_page_setting(uuid,text,integer,jsonb)','assistant.start_turn(uuid,bytea)'] LOOP
  EXECUTE format('ALTER FUNCTION %s OWNER TO openetrm_security_owner',f);
  EXECUTE format('REVOKE ALL ON FUNCTION %s FROM PUBLIC',f);
 END LOOP;
END$$;
GRANT EXECUTE ON FUNCTION assistant.page_setting_directory(),assistant.save_page_setting(uuid,text,integer,jsonb),assistant.start_turn(uuid,bytea) TO openetrm_runtime;
COMMIT;
