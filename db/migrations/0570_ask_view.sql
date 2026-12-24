-- module: core
-- The Ask view's installation record and the view an account chose (D641).
-- One versioned, audited record per workspace enables Ask and holds its
-- suggested questions. None is seeded, and no record means Ask is not enabled.
-- An account's choice joins its saved preferences. Preferences recorded before
-- anyone chose stay as they are and read as no choice made.
BEGIN;
SET LOCAL search_path=pg_catalog;
SET LOCAL lock_timeout='5s';
SELECT 1 FROM security.epoch WHERE id=true FOR UPDATE;
SELECT pg_advisory_xact_lock(730849102);
DO $guard$DECLARE spec record;helper pg_proc;BEGIN
 FOR spec IN SELECT * FROM(VALUES
  ('presentation.valid_user_preferences(jsonb)','6e6c3c1f34fb2224d400926a3da211da11bebf69c6cda23d0e36aba34b1616f5',
   'openetrm_security_owner',ARRAY['openetrm_security_owner=X/openetrm_security_owner']),
  ('assistant.grant_actor(boolean)','4aaf7c789d860df03d222e891b74008dafb6aae71d01a77b17219c35621a7503',
   'openetrm_security_owner',ARRAY['openetrm_security_owner=X/openetrm_security_owner']),
  ('security.has_permission(text)','5276a5658edf38481447ed27c7e62cf89565bd93c84df0613fd601f68e3e0513',
   'openetrm_security_owner',ARRAY['openetrm_runtime=X/openetrm_security_owner','openetrm_security_owner=X/openetrm_security_owner']),
  ('market_data.guard_knowledge_receipt()','a376e86bfb72c2f4fd49e1659c29ae0df0503c2f98c7b096a92fb11cbac5122d',
   current_user,ARRAY[format('%1$I=X/%1$I',current_user)]))
  s(signature,digest,owner,acl) LOOP
  SELECT * INTO helper FROM pg_proc WHERE oid=to_regprocedure(spec.signature);
  IF helper.oid IS NULL OR encode(sha256(convert_to(pg_get_functiondef(helper.oid),'UTF8')),'hex')<>spec.digest
   OR pg_get_userbyid(helper.proowner)<>spec.owner
   OR(SELECT array_agg(a::text COLLATE "C" ORDER BY a::text COLLATE "C") FROM unnest(coalesce(helper.proacl,acldefault('f',helper.proowner)))a) IS DISTINCT FROM spec.acl
  THEN RAISE EXCEPTION 'ask_view_upgrade: unexpected helper %',spec.signature;END IF;
 END LOOP;
END$guard$;

-- At most eight questions, each one line of 1 to 200 characters with no space at either end, none repeated.
CREATE FUNCTION assistant.is_suggested_questions(questions jsonb) RETURNS boolean LANGUAGE sql IMMUTABLE SET search_path=pg_catalog AS $$
 SELECT CASE WHEN jsonb_typeof(questions) IS DISTINCT FROM 'array' THEN false ELSE
  jsonb_array_length(questions)<=8
  AND NOT EXISTS(SELECT 1 FROM jsonb_array_elements(questions) q WHERE jsonb_typeof(q)<>'string' OR length(q#>>'{}') NOT BETWEEN 1 AND 200
   OR q#>>'{}' ~ '^\s|\s$|[\u0001-\u001F\u007F-\u009F\u2028\u2029]')
  AND jsonb_array_length(questions)=(SELECT count(DISTINCT q) FROM jsonb_array_elements(questions) q) END;
$$;
CREATE TABLE assistant.ask_view_versions(
 tenant_id uuid NOT NULL,workspace_id uuid NOT NULL,version integer NOT NULL CHECK(version>0),
 enabled boolean NOT NULL,suggested_questions jsonb NOT NULL CHECK(assistant.is_suggested_questions(suggested_questions)),
 actor_id uuid NOT NULL REFERENCES security.principals(id),recorded_at ref_data.instant NOT NULL,
 PRIMARY KEY(tenant_id,workspace_id,version),
 FOREIGN KEY(tenant_id,workspace_id) REFERENCES security.workspaces(tenant_id,id)
);
CREATE TABLE assistant.ask_view_commands(
 tenant_id uuid NOT NULL,workspace_id uuid NOT NULL,actor_id uuid NOT NULL REFERENCES security.principals(id),request_id uuid NOT NULL,
 expected_version integer NOT NULL,enabled boolean NOT NULL,suggested_questions jsonb NOT NULL,version integer NOT NULL,
 PRIMARY KEY(tenant_id,workspace_id,actor_id,request_id),
 FOREIGN KEY(tenant_id,workspace_id,version) REFERENCES assistant.ask_view_versions
);
DO $$DECLARE t text;BEGIN
 FOREACH t IN ARRAY ARRAY['ask_view_versions','ask_view_commands'] LOOP
  EXECUTE format('ALTER TABLE assistant.%I OWNER TO openetrm_security_owner',t);
  EXECUTE format('ALTER TABLE assistant.%I ENABLE ROW LEVEL SECURITY',t);
  EXECUTE format('ALTER TABLE assistant.%I FORCE ROW LEVEL SECURITY',t);
  EXECUTE format('CREATE POLICY owner_access ON assistant.%I TO openetrm_security_owner USING(true) WITH CHECK(true)',t);
  EXECUTE format('CREATE TRIGGER immutable BEFORE UPDATE OR DELETE ON assistant.%I FOR EACH ROW EXECUTE FUNCTION market_data.guard_knowledge_receipt()',t);
 END LOOP;
END$$;

-- The current record, for its editors.
CREATE FUNCTION assistant.ask_view_directory() RETURNS jsonb LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog SET TimeZone='UTC' AS $$
DECLARE c security.request_contexts:=assistant.grant_actor(false);result jsonb;
BEGIN
 IF NOT security.has_permission('ManageAssistantPrompts') THEN RAISE EXCEPTION 'No prompt administration permission' USING ERRCODE='42501';END IF;
 SELECT jsonb_build_object('version',v.version,'enabled',v.enabled,'suggestedQuestions',v.suggested_questions,'recordedAt',v.recorded_at,
   'recordedBy',(SELECT m.display_name FROM security.workspace_memberships m WHERE(m.tenant_id,m.workspace_id,m.principal_id)=(v.tenant_id,v.workspace_id,v.actor_id)))
 INTO result FROM assistant.ask_view_versions v WHERE(v.tenant_id,v.workspace_id)=(c.tenant_id,c.workspace_id) ORDER BY v.version DESC LIMIT 1;
 RETURN jsonb_build_object('current',result);
END$$;
-- What a person who may use agents reads. Questions are given only while Ask is enabled.
CREATE FUNCTION assistant.ask_view() RETURNS jsonb LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog AS $$
DECLARE c security.request_contexts:=assistant.grant_actor(true);head assistant.ask_view_versions;
BEGIN
 SELECT * INTO head FROM assistant.ask_view_versions v WHERE(v.tenant_id,v.workspace_id)=(c.tenant_id,c.workspace_id) ORDER BY v.version DESC LIMIT 1;
 IF head.version IS NULL OR NOT head.enabled THEN RETURN jsonb_build_object('enabled',false,'suggestedQuestions','[]'::jsonb);END IF;
 RETURN jsonb_build_object('enabled',true,'suggestedQuestions',head.suggested_questions);
END$$;
CREATE FUNCTION assistant.save_ask_view(request uuid,expected integer,enable boolean,questions jsonb) RETURNS jsonb
LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog AS $$
DECLARE c security.request_contexts:=assistant.grant_actor(false);previous assistant.ask_view_commands;head assistant.ask_view_versions;next integer;
BEGIN
 IF NOT security.has_permission('ManageAssistantPrompts') THEN RAISE EXCEPTION 'No prompt administration permission' USING ERRCODE='42501';END IF;
 IF request IS NULL OR request='00000000-0000-0000-0000-000000000000' OR expected IS NULL OR expected<0 OR enable IS NULL
  OR NOT assistant.is_suggested_questions(questions) THEN RAISE EXCEPTION 'ask_view_input';END IF;
 PERFORM pg_advisory_xact_lock(hashtextextended(c.workspace_id::text||':assistant_ask_view',0));
 IF NOT security.has_permission('ManageAssistantPrompts') THEN RAISE EXCEPTION 'Prompt administration permission expired' USING ERRCODE='42501';END IF;
 SELECT * INTO previous FROM assistant.ask_view_commands x
  WHERE(x.tenant_id,x.workspace_id,x.actor_id,x.request_id)=(c.tenant_id,c.workspace_id,c.actor_id,request);
 IF FOUND THEN
  IF(previous.expected_version,previous.enabled,previous.suggested_questions) IS DISTINCT FROM(expected,enable,questions) THEN RAISE EXCEPTION 'ask_view_conflict';END IF;
  RETURN jsonb_build_object('version',previous.version);
 END IF;
 SELECT * INTO head FROM assistant.ask_view_versions v WHERE(v.tenant_id,v.workspace_id)=(c.tenant_id,c.workspace_id) ORDER BY v.version DESC LIMIT 1;
 IF coalesce(head.version,0)<>expected THEN RAISE EXCEPTION 'ask_view_version_conflict';END IF;
 IF head.version IS NOT NULL AND(head.enabled,head.suggested_questions)=(enable,questions) THEN next:=head.version;
 ELSE
  next:=coalesce(head.version,0)+1;
  INSERT INTO assistant.ask_view_versions VALUES(c.tenant_id,c.workspace_id,next,enable,questions,c.actor_id,clock_timestamp());
 END IF;
 INSERT INTO assistant.ask_view_commands VALUES(c.tenant_id,c.workspace_id,c.actor_id,request,expected,enable,questions,next);
 IF NOT security.has_permission('ManageAssistantPrompts') THEN RAISE EXCEPTION 'Prompt administration permission expired' USING ERRCODE='42501';END IF;
 RETURN jsonb_build_object('version',next);
END$$;
DO $$DECLARE f text;BEGIN
 FOREACH f IN ARRAY ARRAY['assistant.is_suggested_questions(jsonb)','assistant.ask_view_directory()','assistant.ask_view()',
  'assistant.save_ask_view(uuid,integer,boolean,jsonb)'] LOOP
  EXECUTE format('ALTER FUNCTION %s OWNER TO openetrm_security_owner',f);
  EXECUTE format('REVOKE ALL ON FUNCTION %s FROM PUBLIC',f);
 END LOOP;
END$$;
GRANT EXECUTE ON FUNCTION assistant.ask_view_directory(),assistant.ask_view(),assistant.save_ask_view(uuid,integer,boolean,jsonb) TO openetrm_runtime;

-- A chosen view is an optional member: a profile saved before anyone chose stays valid. The guard above pins the body
-- this inserts into, where the first member check appears once.
DO $preference$DECLARE first_member text:=$old$ IF settings?'assistantSearchHistory' THEN$old$;BEGIN
 EXECUTE replace(pg_get_functiondef('presentation.valid_user_preferences(jsonb)'::regprocedure),first_member,
  $new$ IF settings?'assistantView' THEN
  IF settings->'assistantView' NOT IN('"ask"'::jsonb,'"traditional"'::jsonb) THEN RETURN false;END IF;
  RETURN presentation.valid_user_preferences(settings-'assistantView');
 END IF;
$new$||first_member);
END$preference$;
COMMIT;
