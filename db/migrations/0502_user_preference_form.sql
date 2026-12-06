-- A preference save states the current form: every member, with only the sidebar's current groups collapsed. Versions
-- saved before stay as recorded and a save recorded in one replays its first outcome, so the validator of recorded
-- versions admits every form a release saved, now with the current sidebar groups, which it had refused.
BEGIN;
SET LOCAL search_path=pg_catalog;
SET LOCAL lock_timeout='5s';
SELECT 1 FROM security.epoch WHERE id=true FOR UPDATE;
SELECT pg_advisory_xact_lock(730849102);
DO $guard$DECLARE spec record;p pg_proc;BEGIN
 FOR spec IN SELECT * FROM(VALUES
  ('presentation.valid_user_preferences(jsonb)','ee872f4d8a9ca2f694df2e3b98ff69a33ccee47c253e8d8af41358cb51398136',false,'s',
   '{openetrm_security_owner=X/openetrm_security_owner}'),
  ('presentation.save_user_preferences(text,uuid,integer,jsonb,text)','1592ac763b41717dc5e86fbbbbb8b3658c367f7f659afccfdb0953c7f706293a',true,'v',
   '{openetrm_security_owner=X/openetrm_security_owner,openetrm_runtime=X/openetrm_security_owner}'))
  s(signature,digest,definer,volatility,acl) LOOP
  SELECT * INTO p FROM pg_proc WHERE oid=spec.signature::regprocedure;
  IF encode(sha256(convert_to(p.prosrc,'UTF8')),'hex')<>spec.digest
   OR p.proowner<>'openetrm_security_owner'::regrole OR p.prosecdef<>spec.definer OR p.proconfig IS DISTINCT FROM ARRAY['search_path=pg_catalog']
   OR p.provolatile<>spec.volatility OR p.proisstrict OR p.proleakproof OR p.proparallel<>'u' OR p.proacl::text IS DISTINCT FROM spec.acl
   OR p.prolang<>(SELECT oid FROM pg_language WHERE lanname='plpgsql')
  THEN RAISE EXCEPTION 'user_preference_form_upgrade: unexpected helper %',spec.signature;END IF;
 END LOOP;
END$guard$;
-- Every form a release saved: the history search choice (0375) and the contract display (0253) are absent from versions
-- saved before them, and collapsed menus name the earlier sidebar's groups or the current one's.
CREATE OR REPLACE FUNCTION presentation.valid_user_preferences(settings jsonb) RETURNS boolean
LANGUAGE plpgsql STABLE SET search_path=pg_catalog AS $$
DECLARE key text;item jsonb;
BEGIN
 IF settings?'assistantSearchHistory' THEN
  IF jsonb_typeof(settings->'assistantSearchHistory') IS DISTINCT FROM 'boolean' THEN RETURN false;END IF;
  RETURN presentation.valid_user_preferences(settings-'assistantSearchHistory');
 END IF;
 IF settings?'contractDisplay' THEN
  IF jsonb_typeof(settings->'contractDisplay') IS DISTINCT FROM 'object'
   OR(SELECT array_agg(k ORDER BY k) FROM jsonb_object_keys(settings->'contractDisplay')k) IS DISTINCT FROM ARRAY['contracts','version']::text[]
   OR settings#>>'{contractDisplay,version}' IS DISTINCT FROM 'curve_display_v1'
   OR coalesce(settings#>>'{contractDisplay,contracts}','') NOT IN('captured_contracts_with_status_v1','eligible_contracts_v1')
  THEN RETURN false;END IF;
  RETURN presentation.valid_user_preferences(settings-'contractDisplay');
 END IF;

 IF jsonb_typeof(settings) IS DISTINCT FROM 'object' OR(SELECT array_agg(k ORDER BY k) FROM jsonb_object_keys(settings)k) IS DISTINCT FROM
 ARRAY['assistantHidden','assistantMinimized','browseBy','collapsedCurveGroups','collapsedMenus','libraryCollapsed','market','marketType','sidebarCollapsed','tab','timeZone','version']::text[]
 OR settings->'version' IS DISTINCT FROM '1'::jsonb OR jsonb_typeof(settings->'timeZone') IS DISTINCT FROM 'string'
 OR (settings->>'timeZone')!~'^(UTC|(Africa|America|Antarctica|Arctic|Asia|Atlantic|Australia|Europe|Indian|Pacific|Etc)/[A-Za-z0-9_+/-]+)$'
 OR NOT EXISTS(SELECT 1 FROM pg_timezone_names z WHERE z.name=settings->>'timeZone')
 OR coalesce(settings->>'browseBy','') NOT IN('commodity','marketType') OR coalesce(settings->>'marketType','') NOT IN('all','futures','forwards','rates')
 OR coalesce(settings->>'tab','') NOT IN('prices','inputs','dependencies')
 OR NOT(settings->'market'='null'::jsonb OR jsonb_typeof(settings->'market')='string' AND length(settings->>'market') BETWEEN 1 AND 128)
 THEN RETURN false;END IF;
 FOREACH key IN ARRAY ARRAY['assistantHidden','assistantMinimized','libraryCollapsed','sidebarCollapsed'] LOOP
  IF jsonb_typeof(settings->key) IS DISTINCT FROM 'boolean' THEN RETURN false;END IF;
 END LOOP;
 FOREACH key IN ARRAY ARRAY['collapsedCurveGroups','collapsedMenus'] LOOP
  IF jsonb_typeof(settings->key) IS DISTINCT FROM 'array' OR jsonb_array_length(settings->key)>64 THEN RETURN false;END IF;
  FOR item IN SELECT * FROM jsonb_array_elements(settings->key) LOOP
   IF jsonb_typeof(item) IS DISTINCT FROM 'string' OR length(item#>>'{}')>128 THEN RETURN false;END IF;
  END LOOP;
  IF(SELECT count(*) FROM jsonb_array_elements(settings->key))<>(SELECT count(DISTINCT v) FROM jsonb_array_elements(settings->key)v) THEN RETURN false;END IF;
 END LOOP;
 IF EXISTS(SELECT 1 FROM jsonb_array_elements_text(settings->'collapsedMenus')m WHERE m NOT IN('overview','trading','markets','operations','settings',
  'admin','risk','scheduling','settlements','reference','administration')) THEN RETURN false;END IF;
 RETURN true;
END$$;
CREATE OR REPLACE FUNCTION presentation.save_user_preferences(scope text,operation uuid,expected integer,preferences jsonb,expected_owner text) RETURNS jsonb
LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog AS $$
DECLARE c security.request_contexts:=security.presentation_actor();previous presentation.user_preference_commands;
 head presentation.user_preference_versions;next presentation.user_preference_versions;response jsonb;n timestamptz;
BEGIN
 IF expected_owner IS NULL OR expected_owner<>presentation.preference_owner(c,scope) THEN RAISE EXCEPTION 'user_preferences_owner_changed';END IF;
 IF scope IS NULL OR scope NOT IN('api','exchange') OR operation IS NULL OR operation='00000000-0000-0000-0000-000000000000'
 OR expected IS NULL OR expected<0 OR preferences IS NULL OR octet_length(preferences::text)>24000 OR NOT presentation.valid_user_preferences(preferences)
 THEN RAISE EXCEPTION 'user_preferences_input';END IF;
 PERFORM pg_advisory_xact_lock(hashtextextended(c.tenant_id::text||c.workspace_id::text||c.actor_id::text||':preferences:'||scope,0));
 c:=security.presentation_actor();
 SELECT * INTO previous FROM presentation.user_preference_commands x WHERE(x.tenant_id,x.workspace_id,x.principal_id,x.operation_id)=(c.tenant_id,c.workspace_id,c.actor_id,operation);
 IF FOUND THEN
  IF(previous.namespace,previous.expected_version,previous.preferences) IS DISTINCT FROM(scope,expected,preferences) THEN RAISE EXCEPTION 'user_preferences_conflict';END IF;
  PERFORM security.presentation_actor();
  RETURN previous.response;
 END IF;
 -- A new save states every member and collapses only the sidebar's current groups.
 IF NOT(preferences?'contractDisplay' AND preferences?'assistantSearchHistory')
 OR EXISTS(SELECT 1 FROM jsonb_array_elements_text(preferences->'collapsedMenus')m
  WHERE m NOT IN('overview','trading','markets','risk','scheduling','settlements','reference','administration'))
 THEN RAISE EXCEPTION 'user_preferences_input';END IF;
 SELECT * INTO head FROM presentation.user_preference_versions v WHERE(v.tenant_id,v.workspace_id,v.principal_id,v.namespace)=(c.tenant_id,c.workspace_id,c.actor_id,scope)
 ORDER BY recorded_at DESC LIMIT 1;
 IF coalesce(head.version,0)<>expected THEN RAISE EXCEPTION 'user_preferences_conflict';END IF;
 next:=head;
 IF head.preferences IS DISTINCT FROM preferences THEN
  n:=clock_timestamp();IF head.recorded_at IS NOT NULL AND n<=head.recorded_at THEN RAISE EXCEPTION 'user_preferences_clock';END IF;
  INSERT INTO presentation.user_preference_versions VALUES(c.tenant_id,c.workspace_id,c.actor_id,scope,expected+1,gen_random_uuid(),preferences,n) RETURNING * INTO next;
 END IF;
 response:=presentation.user_preference_state(next);
 INSERT INTO presentation.user_preference_commands VALUES(c.tenant_id,c.workspace_id,c.actor_id,operation,scope,expected,preferences,next.version,response);
 PERFORM security.presentation_actor();
 RETURN response;
END$$;
COMMIT;
