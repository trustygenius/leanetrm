-- module: core
-- An administrator does not record the reason for their own conflicting roles while another administrator can (D652).
-- Until now the person a reason excuses could write it, even where someone else administered the workspace.
--
-- Another administrator is another person with current access administration. A service is not a second person. A
-- workspace with one administrator still works: that administrator records their own reason, and the list says so.
--
-- A reason already recorded stays in force. No account, role, grant or reason changes.
-- Current consumers: security.apply_administration and security.administration_directory.
BEGIN;
SET LOCAL search_path=pg_catalog;
SET LOCAL lock_timeout='5s';
SELECT 1 FROM security.epoch WHERE id=true FOR UPDATE;
SELECT pg_advisory_xact_lock(730849102);

-- The three functions this migration replaces are exactly those of 0579.
DO $guard$
DECLARE spec record;
BEGIN
 FOR spec IN SELECT * FROM(VALUES
  ('security.settle_duty_exceptions(uuid,uuid,uuid,uuid,text,jsonb,jsonb,boolean)','98f65ccb6e4eb9d7077bfe18c2727493',false,
   '{openetrm_security_owner=X/openetrm_security_owner}'),
  ('security.account_conflicts(uuid,uuid)','e1c7a511ff704cbceb1b224301f9fa07',false,'{openetrm_security_owner=X/openetrm_security_owner}'),
  ('security.administration_directory()','1704c80c6acad2d42ebc8d3a12507692',true,
   '{openetrm_security_owner=X/openetrm_security_owner,openetrm_runtime=X/openetrm_security_owner}')
 )v(signature,source_hash,definer,privileges) LOOP
  PERFORM 1 FROM pg_proc p WHERE p.oid=to_regprocedure(spec.signature) AND md5(p.prosrc)=spec.source_hash
   AND p.proowner='openetrm_security_owner'::regrole AND p.prosecdef=spec.definer AND p.provolatile='v'
   AND p.proconfig=ARRAY['search_path=pg_catalog'] AND p.proacl=spec.privileges::aclitem[];
  IF NOT FOUND THEN RAISE EXCEPTION 'own_conflict_reason: unexpected helper %',spec.signature USING ERRCODE='55000';END IF;
 END LOOP;
END$guard$;

-- Whether a person other than this one can change accounts in the workspace now. That takes both permissions and, where
-- people sign in with a password set by accepting an invitation, that they have accepted it.
CREATE FUNCTION security.another_administrator(tenant uuid,workspace uuid,principal uuid) RETURNS boolean
LANGUAGE sql VOLATILE SET search_path=pg_catalog AS $$
 SELECT EXISTS(SELECT 1 FROM security.workspace_memberships m JOIN security.principals p ON p.id=m.principal_id
  WHERE(m.tenant_id,m.workspace_id)=(tenant,workspace) AND m.principal_id<>principal AND p.kind='human'
   AND security.principal_has_permission(m.principal_id,tenant,workspace,'ManageAccess',clock_timestamp())
   AND security.principal_has_permission(m.principal_id,tenant,workspace,'ManageIdentities',clock_timestamp())
   AND NOT EXISTS(SELECT 1 FROM security.hosted_accounts h WHERE h.principal_id=m.principal_id AND h.password_hash IS NULL))
$$;
ALTER FUNCTION security.another_administrator(uuid,uuid,uuid) OWNER TO openetrm_security_owner;
REVOKE ALL ON FUNCTION security.another_administrator(uuid,uuid,uuid) FROM PUBLIC;

-- As in 0579, except that a change to one's own account records no reason while another administrator can record it, and
-- that another administrator's reason replaces one the account's holder recorded, even in the same words.
CREATE OR REPLACE FUNCTION security.settle_duty_exceptions(tenant uuid,workspace uuid,principal uuid,operation uuid,given_reason text,
 earlier_roles jsonb,new_roles jsonb,active boolean) RETURNS void
LANGUAGE plpgsql VOLATILE SET search_path=pg_catalog AS $$
DECLARE held text[]=security.role_conflicts(new_roles);earlier text[]=security.role_conflicts(earlier_roles);unexplained jsonb;
 own boolean;another boolean;
BEGIN
 IF given_reason IS NOT NULL AND cardinality(held)=0 THEN RAISE EXCEPTION 'conflict_reason_unused' USING ERRCODE='P0001';END IF;
 SELECT a.actor_id=principal INTO STRICT own FROM security.administration_audit a
 WHERE(a.tenant_id,a.workspace_id,a.operation_id)=(tenant,workspace,operation);
 another=own AND security.another_administrator(tenant,workspace,principal);
 IF another AND given_reason IS NOT NULL THEN
  RAISE EXCEPTION 'own_conflict_reason' USING ERRCODE='P0001',
   HINT=(SELECT jsonb_agg(d.description ORDER BY d.code) FROM security.duty_conflicts d WHERE d.code=ANY(held))::text;
 END IF;
 UPDATE security.duty_exceptions e SET ended_operation=operation
 WHERE(e.tenant_id,e.workspace_id,e.principal_id)=(tenant,workspace,principal) AND e.ended_operation IS NULL
  AND(e.conflict<>ALL(held) OR e.conflict<>ALL(earlier) OR e.reason<>given_reason
   OR given_reason IS NOT NULL AND NOT own AND EXISTS(SELECT 1 FROM security.administration_audit a
    WHERE(a.tenant_id,a.workspace_id,a.operation_id,a.actor_id)=(e.tenant_id,e.workspace_id,e.recorded_operation,e.principal_id)));
 IF given_reason IS NOT NULL THEN
  INSERT INTO security.duty_exceptions(tenant_id,workspace_id,principal_id,conflict,reason,recorded_operation)
  SELECT tenant,workspace,principal,h.conflict,given_reason,operation FROM unnest(held)h(conflict)
  WHERE NOT EXISTS(SELECT 1 FROM security.duty_exceptions e
   WHERE(e.tenant_id,e.workspace_id,e.principal_id,e.conflict)=(tenant,workspace,principal,h.conflict) AND e.ended_operation IS NULL);
 END IF;
 SELECT jsonb_agg(d.description ORDER BY d.code) INTO unexplained FROM security.duty_conflicts d
 WHERE d.code=ANY(held) AND NOT EXISTS(SELECT 1 FROM security.duty_exceptions e
  WHERE(e.tenant_id,e.workspace_id,e.principal_id,e.conflict)=(tenant,workspace,principal,d.code) AND e.ended_operation IS NULL);
 IF active AND unexplained IS NOT NULL THEN
  RAISE EXCEPTION '%',CASE WHEN another THEN 'own_conflict_reason' ELSE 'conflicting_roles' END USING ERRCODE='P0001',HINT=unexplained::text;
 END IF;
END$$;

-- As in 0579, with whether the account's holder recorded the reason.
CREATE OR REPLACE FUNCTION security.account_conflicts(tenant uuid,workspace uuid) RETURNS jsonb
LANGUAGE sql VOLATILE SET search_path=pg_catalog AS $$
 SELECT coalesce(jsonb_agg(jsonb_build_object('id',m.principal_id,'conflict',h.conflict,'reason',e.reason,'by',actor.display_name,
   'own',coalesce(a.actor_id=m.principal_id,false),'at',a.recorded_at)
  ORDER BY e.reason IS NOT NULL,m.display_name,m.principal_id,h.conflict),'[]'::jsonb)
 FROM security.workspace_memberships m
 CROSS JOIN LATERAL unnest(security.role_conflicts(security.member_description(m.tenant_id,m.workspace_id,m.principal_id)->'roles'))h(conflict)
 LEFT JOIN security.duty_exceptions e ON(e.tenant_id,e.workspace_id,e.principal_id,e.conflict)=(m.tenant_id,m.workspace_id,m.principal_id,h.conflict)
  AND e.ended_operation IS NULL
 LEFT JOIN security.administration_audit a ON(a.tenant_id,a.workspace_id,a.operation_id)=(e.tenant_id,e.workspace_id,e.recorded_operation)
 LEFT JOIN security.workspace_memberships actor ON(actor.tenant_id,actor.workspace_id,actor.principal_id)=(a.tenant_id,a.workspace_id,a.actor_id)
 WHERE(m.tenant_id,m.workspace_id)=(tenant,workspace)
$$;

-- While another administrator exists, the directory names the reader's own account: that administrator records its reason.
DO $upgrade$
DECLARE source text=pg_get_functiondef('security.administration_directory()'::regprocedure);
 needle constant text=$needle$'accountConflicts',security.account_conflicts(c.tenant_id,c.workspace_id),$needle$;
BEGIN
 IF length(source)-length(replace(source,needle,''))<>length(needle)
 THEN RAISE EXCEPTION 'own_conflict_reason: unexpected helper security.administration_directory()' USING ERRCODE='55000';END IF;
 EXECUTE replace(source,needle,needle||$change$
 'reasonNeedsAnother',CASE WHEN security.another_administrator(c.tenant_id,c.workspace_id,c.actor_id) THEN c.actor_id END,$change$);
END$upgrade$;
COMMIT;
