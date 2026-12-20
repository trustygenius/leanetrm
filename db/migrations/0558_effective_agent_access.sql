-- module: core
-- Explain the current authority of a published assistant for a workspace member.
-- Only the bound administrator can read the result. No request context is issued
-- and no grant, turn or tool invocation is created.
BEGIN;
SET LOCAL search_path=pg_catalog;
SET LOCAL lock_timeout='5s';

CREATE FUNCTION assistant.effective_agent_access(person uuid) RETURNS jsonb
LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog SET TimeZone='UTC' AS $$
DECLARE
 admin security.request_contexts := assistant.agent_actor();
 subject security.request_contexts;
 candidate assistant.turns;
 checked_at timestamptz := clock_timestamp();
 member_name text;
 member_login text;
 finished_at timestamptz;
 active boolean;
 uses_agents boolean;
 delegates boolean;
 agent record;
 permitted_roles text[];
 matched_roles text[];
 required_permissions text[];
 missing text[];
 blockers text[];
 can_ask boolean;
 effective text[];
 permissions jsonb;
 tools jsonb;
 reports jsonb := '[]'::jsonb;
BEGIN
 IF NOT security.has_permission('ManageIdentities') OR NOT security.has_permission('ManageAccess') THEN
  RAISE EXCEPTION 'No access to agent permissions' USING ERRCODE='42501';
 END IF;
 SELECT m.display_name,m.login_handle,p.enabled AND m.enabled INTO member_name,member_login,active
 FROM security.workspace_memberships m JOIN security.principals p ON p.id=m.principal_id
 WHERE (m.tenant_id,m.workspace_id,m.principal_id)=(admin.tenant_id,admin.workspace_id,person) AND p.kind='human';
 IF NOT FOUND THEN RAISE EXCEPTION 'No access to agent permissions' USING ERRCODE='42501'; END IF;

 -- Supply only the subject and scope to the ordinary coverage lookup. These
 -- local records never replace the administrator's transaction identity.
 subject.actor_id:=person;
 subject.tenant_id:=admin.tenant_id;
 subject.workspace_id:=admin.workspace_id;
 candidate.owner_id:=person;
 candidate.tenant_id:=admin.tenant_id;
 candidate.workspace_id:=admin.workspace_id;
 candidate.draft:=false;
 uses_agents:=security.principal_has_permission(person,admin.tenant_id,admin.workspace_id,'UseAgents',checked_at);
 delegates:=security.principal_has_permission(person,admin.tenant_id,admin.workspace_id,'CreateDelegations',checked_at);

 FOR agent IN
  SELECT a.id,a.name,a.principal_id,a.published_version,v.tools,p.enabled AND m.enabled AS active
  FROM assistant.agents a JOIN assistant.agent_versions v ON (v.agent_id,v.version)=(a.id,a.published_version)
  JOIN security.principals p ON p.id=a.principal_id
  JOIN security.workspace_memberships m ON (m.tenant_id,m.workspace_id,m.principal_id)=(a.tenant_id,a.workspace_id,a.principal_id)
  WHERE (a.tenant_id,a.workspace_id)=(admin.tenant_id,admin.workspace_id) AND a.retired_at IS NULL
  ORDER BY lower(a.name),a.id
 LOOP
  candidate.agent_id:=agent.id;
  candidate.agent_version:=agent.published_version;
  candidate.delegation_id:=assistant.covering_grant(subject,agent.id,agent.published_version);
  required_permissions:=assistant.version_permissions(agent.id,agent.published_version);

  SELECT array_agg(r.name ORDER BY r.name),array_agg(r.name ORDER BY r.name) FILTER (WHERE EXISTS(
   SELECT 1 FROM security.role_grants g WHERE g.role_id=r.id
    AND (g.tenant_id,g.workspace_id,g.principal_id)=(admin.tenant_id,admin.workspace_id,person)
    AND NOT g.revoked AND g.granted_from<=checked_at AND checked_at<g.granted_to))
  INTO permitted_roles,matched_roles
  FROM assistant.agent_version_roles ar JOIN security.roles r ON r.id=ar.role_id
  WHERE (ar.agent_id,ar.version)=(agent.id,agent.published_version);

  missing:=ARRAY(SELECT x FROM unnest(required_permissions) x
   WHERE NOT security.principal_has_permission(person,admin.tenant_id,admin.workspace_id,x,checked_at));
  blockers:=array_remove(ARRAY[
   CASE WHEN NOT active THEN 'person_disabled' END,
   CASE WHEN NOT agent.active THEN 'agent_disabled' END,
   CASE WHEN active AND NOT uses_agents THEN 'use_agents' END,
   CASE WHEN active AND NOT delegates THEN 'delegate' END,
   CASE WHEN matched_roles IS NULL THEN 'role' END,
   CASE WHEN active AND cardinality(missing)>0 THEN 'person_permission' END,
   CASE WHEN candidate.delegation_id IS NULL THEN 'grant' END
  ],NULL);

  -- Use the worker's checks for the exact published version and covering
  -- grant, including the case where an enabled tool needs no permission.
  can_ask:=cardinality(blockers)=0 AND assistant.turn_authorized(candidate) IS TRUE;
  IF NOT can_ask AND cardinality(blockers)=0 THEN blockers:=ARRAY['changed']; END IF;
  effective:=ARRAY(SELECT x FROM unnest(required_permissions) x
   WHERE can_ask AND assistant.agent_permission(candidate,x));

  WITH held AS MATERIALIZED (
   SELECT DISTINCT g.principal_id,r.name,rp.permission FROM security.role_grants g
   JOIN security.roles r ON r.id=g.role_id JOIN security.role_permissions rp ON rp.role_id=r.id
   WHERE (g.tenant_id,g.workspace_id)=(admin.tenant_id,admin.workspace_id)
    AND g.principal_id IN(person,agent.principal_id)
    AND NOT g.revoked AND g.granted_from<=checked_at AND checked_at<g.granted_to
  )
  SELECT coalesce(jsonb_agg(jsonb_build_object(
   'permission',x,'allowed',x=ANY(effective),
   'personRoles',ARRAY(SELECT h.name FROM held h WHERE h.principal_id=person AND h.permission=x ORDER BY h.name),
   'agentRoles',ARRAY(SELECT h.name FROM held h WHERE h.principal_id=agent.principal_id AND h.permission=x ORDER BY h.name),
   'delegated',EXISTS(SELECT 1 FROM security.delegation_permissions dp WHERE dp.delegation_id=candidate.delegation_id AND dp.permission=x)
  ) ORDER BY x),'[]'::jsonb) INTO permissions FROM unnest(required_permissions) x;

  SELECT coalesce(jsonb_agg(jsonb_build_object('code',t.code,'permissions',t.permissions,
   'allowed',can_ask AND effective @> t.permissions) ORDER BY t.code),'[]'::jsonb)
  INTO tools FROM assistant.agent_tools() t WHERE t.code=ANY(agent.tools);

  reports:=reports||jsonb_build_object('agent',agent.name,'version',agent.published_version,
   'canAsk',can_ask,'blockers',blockers,'missing',missing,
   'allowedRoles',coalesce(permitted_roles,'{}'),'matchedRoles',coalesce(matched_roles,'{}'),
   'permissions',permissions,'tools',tools);
 END LOOP;
 -- Shared admission fences changes to control rows, but time can pass during
 -- the live worker checks. Do not mix two different role or grant windows.
 finished_at:=clock_timestamp();
 IF EXISTS(
  SELECT 1 FROM security.role_grants g
  WHERE (g.tenant_id,g.workspace_id)=(admin.tenant_id,admin.workspace_id) AND NOT g.revoked
   AND (g.principal_id=person OR EXISTS(
    SELECT 1 FROM assistant.agents a WHERE a.principal_id=g.principal_id
     AND a.published_version IS NOT NULL AND a.retired_at IS NULL))
   AND ((g.granted_from>checked_at AND g.granted_from<=finished_at) OR (g.granted_to>checked_at AND g.granted_to<=finished_at))
 ) OR EXISTS(
  SELECT 1 FROM security.agent_delegations d
  WHERE (d.tenant_id,d.workspace_id,d.delegator_id)=(admin.tenant_id,admin.workspace_id,person) AND NOT d.revoked
   AND ((d.granted_from>checked_at AND d.granted_from<=finished_at) OR (d.granted_to>checked_at AND d.granted_to<=finished_at))
 ) THEN RAISE EXCEPTION 'agent_access_changed'; END IF;
 PERFORM assistant.agent_actor();
 IF NOT security.has_permission('ManageIdentities') OR NOT security.has_permission('ManageAccess') THEN
  RAISE EXCEPTION 'No access to agent permissions' USING ERRCODE='42501';
 END IF;
 RETURN jsonb_build_object('person',member_name,'login',member_login,'checkedAt',checked_at,'agents',reports);
END $$;
ALTER FUNCTION assistant.effective_agent_access(uuid) OWNER TO openetrm_security_owner;
REVOKE ALL ON FUNCTION assistant.effective_agent_access(uuid) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION assistant.effective_agent_access(uuid) TO openetrm_runtime;
COMMIT;
