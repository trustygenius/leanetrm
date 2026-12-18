-- module: core
-- DeepSeek and self-hosted ("local") model providers over the chat-completions protocol
-- (docs/provider-adapters.md, Chat completions). Install with the application release that
-- implements these exact mappings. No credential, model capability, attestation, token price,
-- enabled state or endpoint is supplied here.
--
-- A local provider's endpoint is a workspace setting that only ManageModelProviders holders read
-- or change. Each change is a versioned, audited command that advances the provider's version and
-- disables it; the provider qualifies again only once its key is entered after the change, so the
-- key never reaches an address set after it. Each call pins the endpoint version it was sent to.
BEGIN;
SET LOCAL lock_timeout='5s';
SET LOCAL statement_timeout='30s';
-- The pinned definitions print the same under any caller's search path.
SET LOCAL search_path=pg_catalog;
-- Pin the authority, replay, state and qualification helpers these operations rely on.
DO $$
DECLARE helper record;
BEGIN
 PERFORM 1 FROM security.epoch WHERE id=true FOR UPDATE;
 PERFORM pg_advisory_xact_lock(730849102);
 FOR helper IN SELECT * FROM(VALUES
  ('assistant.actor()','57932921c06350d28515175f5af6dc561fad562cfcaa564033b94f6af0b538f5'),
  ('assistant.replayed(security.request_contexts,uuid,jsonb)','848b43fd8f72b0787471d91379f5b9f570daa271fcc669459a04d73f0fb54efd'),
  ('assistant.provider_state(uuid)','209cf47e0039768259964354779b37ee863554a06b4418a7888f3aeb77f312b0'),
  ('assistant.current_attestation(uuid)','142978f0af07358286fbd725af2e4b8e073a04143401f30cef8db1452e78a51c'),
  ('assistant.provider_qualified(uuid)','784555e5e2dd89746140ef3ab3a1a87cc06cb7b4482b4dfcaa0ff0a113d0be18')
 )v(signature,hash) LOOP
  IF NOT EXISTS(SELECT 1 FROM pg_proc p WHERE p.oid=to_regprocedure(helper.signature)
   AND pg_get_userbyid(p.proowner)='openetrm_security_owner'
   AND encode(sha256(convert_to(pg_get_functiondef(p.oid),'UTF8')),'hex')=helper.hash
   AND p.proacl @> ARRAY['openetrm_security_owner=X/openetrm_security_owner']::aclitem[]
   AND cardinality(p.proacl)=1)
  THEN RAISE EXCEPTION 'local_model_providers: unexpected helper %',helper.signature USING ERRCODE='55000';END IF;
 END LOOP;
END$$;

ALTER DOMAIN assistant.vendor DROP CONSTRAINT vendor_check;
ALTER DOMAIN assistant.vendor ADD CONSTRAINT vendor_check CHECK(VALUE IN('anthropic','openai','google','xai','meta','deepseek','local'));

INSERT INTO assistant.confirmed_mappings VALUES
 ('deepseek','deepseek_chat_v1','2026-12-10',ARRAY[
  'https://api-docs.deepseek.com/api/create-chat-completion',
  'https://api-docs.deepseek.com/guides/thinking_mode',
  'https://api-docs.deepseek.com/guides/tool_calls',
  'https://api-docs.deepseek.com/guides/kv_cache',
  'https://api-docs.deepseek.com/quick_start/pricing',
  'https://api-docs.deepseek.com/quick_start/error_codes']),
 ('local','local_chat_v1','2026-12-10',ARRAY[
  'https://github.com/ggml-org/llama.cpp/blob/master/tools/server/README.md',
  'https://github.com/ggml-org/llama.cpp/blob/master/docs/function-calling.md']);
-- DeepSeek: none disables thinking; low, high and max are its thinking efforts. A local server
-- passes the effort to its chat template, and none disables thinking.
INSERT INTO assistant.mapping_efforts VALUES
 ('deepseek','deepseek_chat_v1',ARRAY['none','low','high','max']),
 ('local','local_chat_v1',ARRAY['none','low','medium','high']);
INSERT INTO assistant.adapter_mappings VALUES('deepseek','deepseek_chat_v1'),('local','local_chat_v1');

-- The form of a local endpoint: an absolute http or https base URL without user information, query
-- or fragment. The API also checks the address classes it resolves to, on save and before every call.
CREATE FUNCTION assistant.is_local_endpoint(url text) RETURNS boolean
LANGUAGE sql IMMUTABLE SET search_path=pg_catalog AS $$
 SELECT length(url) BETWEEN 10 AND 2048 AND url~'^https?://[A-Za-z0-9.\[\]:-]+(:[0-9]{1,5})?(/[!-~]*)?$' AND url!~'[@?#\\]'
$$;
-- Each local endpoint version, the highest current. Versions are never changed or removed.
CREATE TABLE assistant.local_endpoints(
 provider_id uuid NOT NULL REFERENCES assistant.providers(id),version integer NOT NULL CHECK(version>0),
 url text NOT NULL CHECK(assistant.is_local_endpoint(url)),
 set_by uuid NOT NULL REFERENCES security.principals(id),set_at ref_data.instant NOT NULL,
 PRIMARY KEY(provider_id,version)
);
CREATE TRIGGER immutable_local_endpoint BEFORE UPDATE OR DELETE ON assistant.local_endpoints FOR EACH ROW EXECUTE FUNCTION market_data.guard_knowledge_receipt();
-- The endpoint version each local call was sent to, pinned when the call is prepared.
CREATE TABLE assistant.call_endpoints(
 call_id uuid PRIMARY KEY REFERENCES assistant.model_calls(id),provider_id uuid NOT NULL,endpoint_version integer NOT NULL,
 FOREIGN KEY(provider_id,endpoint_version) REFERENCES assistant.local_endpoints(provider_id,version)
);
CREATE TRIGGER immutable_call_endpoint BEFORE UPDATE OR DELETE ON assistant.call_endpoints FOR EACH ROW EXECUTE FUNCTION market_data.guard_knowledge_receipt();
ALTER TABLE assistant.administration_audit ADD CONSTRAINT administration_audit_local_endpoint
 CHECK(action<>'set_local_endpoint' OR provider_id IS NOT NULL AND key_digest IS NULL);

-- As in 0058, and a local provider also needs an endpoint set before its current key. The sealed
-- key is sent only to an address that was in place when the key was entered: after an endpoint
-- change an administrator enters the key again, and attests it, before any Test or call.
CREATE OR REPLACE FUNCTION assistant.provider_qualified(provider uuid) RETURNS boolean
LANGUAGE sql STABLE SET search_path=pg_catalog AS $$
 SELECT EXISTS(SELECT 1 FROM assistant.providers p JOIN assistant.adapter_mappings m ON m.vendor=p.vendor WHERE p.id=provider
   AND(p.vendor<>'local' OR(SELECT e.set_at FROM assistant.local_endpoints e WHERE e.provider_id=p.id ORDER BY e.version DESC LIMIT 1)
    <(SELECT k.set_at FROM assistant.credentials k WHERE k.provider_id=p.id ORDER BY k.version DESC LIMIT 1)))
  AND EXISTS(SELECT 1 FROM assistant.current_attestation(provider));
$$;
-- The current local endpoint of a provider, with who set it.
CREATE FUNCTION assistant.local_endpoint_state(provider uuid) RETURNS jsonb
LANGUAGE sql STABLE SET search_path=pg_catalog AS $$
 SELECT jsonb_build_object('version',e.version,'url',e.url,'setBy',m.display_name,'setAt',e.set_at)
 FROM assistant.local_endpoints e JOIN assistant.providers p ON p.id=e.provider_id
  JOIN security.workspace_memberships m ON(m.tenant_id,m.workspace_id,m.principal_id)=(p.tenant_id,p.workspace_id,e.set_by)
 WHERE e.provider_id=provider ORDER BY e.version DESC LIMIT 1;
$$;
-- The workspace's local endpoint for the Providers directory; administrators only.
CREATE FUNCTION assistant.local_endpoint() RETURNS jsonb
LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog SET TimeZone='UTC' AS $$
DECLARE c security.request_contexts:=assistant.actor();
BEGIN
 RETURN(SELECT assistant.local_endpoint_state(p.id) FROM assistant.providers p WHERE(p.tenant_id,p.workspace_id,p.vendor)=(c.tenant_id,c.workspace_id,'local'));
END $$;
-- Sets the workspace's local endpoint as its next version for the acting administrator. The first
-- setting creates the local provider at version 1; a later one advances it and disables it, and
-- the provider is qualified again only once its key is entered after the change.
CREATE FUNCTION assistant.set_local_endpoint(operation uuid,expected_version integer,url text) RETURNS jsonb
LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog SET TimeZone='UTC' AS $$
DECLARE c security.request_contexts:=assistant.actor();p assistant.providers;replay jsonb;before jsonb;after jsonb;n timestamptz;
 request jsonb:=jsonb_build_object('action','set_local_endpoint','vendor','local','expectedVersion',expected_version,'url',url);
BEGIN
 replay=assistant.replayed(c,operation,request);
 IF replay IS NOT NULL THEN RETURN replay;END IF;
 IF expected_version IS NULL OR expected_version<0 OR assistant.is_local_endpoint(url) IS NOT TRUE THEN RAISE EXCEPTION 'model_admin_input';END IF;
 SELECT * INTO p FROM assistant.providers x WHERE(x.tenant_id,x.workspace_id,x.vendor)=(c.tenant_id,c.workspace_id,'local') FOR UPDATE;
 -- The row wait can outlive the authority; assignment preserves FOUND.
 c:=assistant.actor();
 IF NOT FOUND THEN
  IF expected_version<>0 THEN RAISE EXCEPTION 'model_admin_conflict';END IF;
  -- Another administrator administering the local provider first at once makes this a unique violation.
  INSERT INTO assistant.providers(id,tenant_id,workspace_id,vendor,version) VALUES(gen_random_uuid(),c.tenant_id,c.workspace_id,'local',1) RETURNING * INTO p;
 ELSE
  IF p.version<>expected_version THEN RAISE EXCEPTION 'model_admin_conflict';END IF;
  before=assistant.provider_state(p.id)||jsonb_build_object('localEndpoint',assistant.local_endpoint_state(p.id));
  UPDATE assistant.providers x SET version=x.version+1,enabled=false WHERE x.id=p.id;
 END IF;
 n=clock_timestamp();
 INSERT INTO assistant.local_endpoints VALUES(p.id,coalesce((SELECT max(e.version) FROM assistant.local_endpoints e WHERE e.provider_id=p.id),0)+1,url,c.actor_id,n);
 after=assistant.provider_state(p.id)||jsonb_build_object('localEndpoint',assistant.local_endpoint_state(p.id));
 INSERT INTO assistant.administration_audit(tenant_id,workspace_id,operation_id,actor_id,action,provider_id,request,before_state,after_state,recorded_at)
  VALUES(c.tenant_id,c.workspace_id,operation,c.actor_id,'set_local_endpoint',p.id,request,before,after,n);
 -- Storage or foreign-key waits can also outlive the authority checked above.
 PERFORM assistant.actor();
 RETURN after;
END $$;
-- The endpoint a prepared local call is sent to, for the holder of the call's token: a test's own
-- token, or its turn's. The first answer pins the current endpoint version to the call and later
-- answers repeat it. Null when the local provider has no endpoint.
CREATE FUNCTION assistant.call_endpoint(call uuid,token bytea) RETURNS text
LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog SET TimeZone='UTC' AS $$
DECLARE k assistant.model_calls;current integer;
BEGIN
 SELECT x.* INTO k FROM assistant.model_calls x LEFT JOIN assistant.turns t ON t.id=x.turn_id
  WHERE x.id=call_endpoint.call AND token IS NOT NULL AND encode(sha256(token),'hex')=CASE WHEN x.turn_id IS NULL THEN x.token_digest ELSE t.token_digest END;
 IF k.id IS NULL OR NOT EXISTS(SELECT 1 FROM assistant.providers p WHERE p.id=k.provider_id AND p.vendor='local') THEN RAISE EXCEPTION 'agent_runtime_unavailable';END IF;
 IF NOT EXISTS(SELECT 1 FROM assistant.call_endpoints e WHERE e.call_id=k.id) THEN
  SELECT max(e.version) INTO current FROM assistant.local_endpoints e WHERE e.provider_id=k.provider_id;
  IF current IS NULL THEN RETURN NULL;END IF;
  INSERT INTO assistant.call_endpoints VALUES(k.id,k.provider_id,current) ON CONFLICT(call_id) DO NOTHING;
 END IF;
 RETURN(SELECT e.url FROM assistant.call_endpoints x JOIN assistant.local_endpoints e ON(e.provider_id,e.version)=(x.provider_id,x.endpoint_version) WHERE x.call_id=k.id);
END $$;

DO $$DECLARE t record;f record;BEGIN
 FOR t IN SELECT tablename FROM pg_tables WHERE schemaname='assistant' AND tablename IN('local_endpoints','call_endpoints') LOOP
  EXECUTE format('ALTER TABLE assistant.%I OWNER TO openetrm_security_owner',t.tablename);
  EXECUTE format('ALTER TABLE assistant.%I ENABLE ROW LEVEL SECURITY',t.tablename);
  EXECUTE format('ALTER TABLE assistant.%I FORCE ROW LEVEL SECURITY',t.tablename);
 END LOOP;
 FOR f IN SELECT p.oid::regprocedure signature FROM pg_proc p JOIN pg_namespace n ON n.oid=p.pronamespace WHERE n.nspname='assistant'
  AND p.proname IN('is_local_endpoint','provider_qualified','local_endpoint_state','local_endpoint','set_local_endpoint','call_endpoint') LOOP
  EXECUTE format('ALTER FUNCTION %s OWNER TO openetrm_security_owner',f.signature);
  EXECUTE format('REVOKE ALL ON FUNCTION %s FROM PUBLIC',f.signature);
 END LOOP;
END $$;
GRANT EXECUTE ON FUNCTION assistant.local_endpoint(),assistant.set_local_endpoint(uuid,integer,text),assistant.call_endpoint(uuid,bytea) TO openetrm_runtime;
COMMIT;
