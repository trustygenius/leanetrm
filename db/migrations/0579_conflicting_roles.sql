-- module: core
-- An account whose roles let one person act on both sides of a check needs a recorded reason (D651). Until now
-- Users & access granted any combination of roles, so one person could book trades and enter the prices that value them.
--
-- security.duty_conflicts lists the pairs of permissions one person should not hold together. It names permissions
-- rather than roles, so a role a later release adds is covered by what it grants. security.duty_exceptions keeps the
-- reason for each conflict an account holds, tied to the audited change that recorded it.
--
-- No grant changes and no reason is made up: an account that already holds conflicting roles keeps them and is listed
-- without a reason until an administrator saves it. Agents hold no permission this list names.
-- Current consumers: security.apply_administration and security.administration_directory.
BEGIN;
SET LOCAL search_path=pg_catalog;
SET LOCAL lock_timeout='5s';
SELECT 1 FROM security.epoch WHERE id=true FOR UPDATE;
SELECT pg_advisory_xact_lock(730849102);

-- A description completes the sentence "One person could …".
CREATE TABLE security.duty_conflicts(
 code text PRIMARY KEY CHECK(code~'^[a-z][a-z_]{0,47}$'),
 first_permission text NOT NULL REFERENCES security.permissions(code),
 second_permission text NOT NULL REFERENCES security.permissions(code),
 description text NOT NULL CHECK(btrim(description)<>''),
 UNIQUE(first_permission,second_permission),CHECK(first_permission<>second_permission)
);
INSERT INTO security.duty_conflicts VALUES
 ('market_definition_publication','WriteMarketDefinitions','SealMarketDefinitions','draft market definitions and publish them'),
 ('trade_access','BookTrade','ManageAccess','book trades and change who has access'),
 ('trade_close','BookTrade','PublishMarketData','book trades and record the market closes that value them'),
 ('trade_confirmation','BookTrade','ConfirmBilateralTrades','book trades and record their confirmations'),
 ('trade_credit','BookTrade','ManageCounterpartyCredit','book trades and clear their counterparty credit'),
 ('trade_price','BookTrade','ImportObservations','book trades and enter the prices that value them'),
 ('trade_settlement','BookTrade','IssueSettlementDocuments','book trades and issue their settlement documents');
ALTER TABLE security.duty_conflicts OWNER TO openetrm_security_owner;

-- One line of up to 500 characters, with at least one letter of any script or digit 0-9. The four Hangul fillers count as
-- letters but print as nothing.
CREATE FUNCTION security.is_conflict_reason(reason text) RETURNS boolean LANGUAGE sql IMMUTABLE SET search_path=pg_catalog AS $$
 SELECT coalesce(length(reason)<=500 AND assistant.is_plain_text(reason)
  AND translate(reason,U&'\115F\1160\3164\FFA0','') COLLATE pg_c_utf8~'[[:alnum:]]',false)
$$;
ALTER FUNCTION security.is_conflict_reason(text) OWNER TO openetrm_security_owner;
REVOKE ALL ON FUNCTION security.is_conflict_reason(text) FROM PUBLIC;

-- One reason for one conflict of one account, from the change that recorded it until the change that ended it.
CREATE TABLE security.duty_exceptions(
 tenant_id uuid NOT NULL,workspace_id uuid NOT NULL,principal_id uuid NOT NULL,
 conflict text NOT NULL REFERENCES security.duty_conflicts(code),
 reason text NOT NULL CHECK(security.is_conflict_reason(reason)),
 recorded_operation uuid NOT NULL,ended_operation uuid,
 PRIMARY KEY(tenant_id,workspace_id,recorded_operation,conflict),
 FOREIGN KEY(tenant_id,workspace_id,principal_id) REFERENCES security.workspace_memberships(tenant_id,workspace_id,principal_id),
 FOREIGN KEY(tenant_id,workspace_id,recorded_operation) REFERENCES security.administration_audit(tenant_id,workspace_id,operation_id),
 FOREIGN KEY(tenant_id,workspace_id,ended_operation) REFERENCES security.administration_audit(tenant_id,workspace_id,operation_id)
);
CREATE UNIQUE INDEX duty_exceptions_in_force ON security.duty_exceptions(tenant_id,workspace_id,principal_id,conflict) WHERE ended_operation IS NULL;
ALTER TABLE security.duty_exceptions OWNER TO openetrm_security_owner;
ALTER TABLE security.duty_exceptions ENABLE ROW LEVEL SECURITY;
ALTER TABLE security.duty_exceptions FORCE ROW LEVEL SECURITY;
CREATE POLICY owner_access ON security.duty_exceptions TO openetrm_security_owner USING(true) WITH CHECK(true);

CREATE FUNCTION security.guard_duty_exception() RETURNS trigger LANGUAGE plpgsql SET search_path=pg_catalog AS $$
BEGIN
 IF TG_OP='DELETE' OR OLD.ended_operation IS NOT NULL OR NEW.ended_operation IS NULL
  OR to_jsonb(NEW)-'ended_operation' IS DISTINCT FROM to_jsonb(OLD)-'ended_operation' THEN
  RAISE EXCEPTION 'A recorded reason never changes and ends once' USING ERRCODE='55000';
 END IF;
 RETURN NEW;
END$$;
ALTER FUNCTION security.guard_duty_exception() OWNER TO openetrm_security_owner;
REVOKE ALL ON FUNCTION security.guard_duty_exception() FROM PUBLIC;
CREATE TRIGGER guard_duty_exception BEFORE UPDATE OR DELETE ON security.duty_exceptions FOR EACH ROW EXECUTE FUNCTION security.guard_duty_exception();

-- The conflicts among everything these roles grant together.
CREATE FUNCTION security.role_conflicts(roles jsonb) RETURNS text[] LANGUAGE sql STABLE SET search_path=pg_catalog AS $$
 WITH granted AS MATERIALIZED(
  SELECT p.permission FROM security.roles r JOIN security.role_permissions p ON p.role_id=r.id
  WHERE r.code IN(SELECT jsonb_array_elements_text(roles))
 )
 SELECT coalesce(array_agg(d.code ORDER BY d.code),'{}') FROM security.duty_conflicts d
 WHERE d.first_permission IN(SELECT permission FROM granted) AND d.second_permission IN(SELECT permission FROM granted)
$$;
ALTER FUNCTION security.role_conflicts(jsonb) OWNER TO openetrm_security_owner;
REVOKE ALL ON FUNCTION security.role_conflicts(jsonb) FROM PUBLIC;

-- Settles an account's reasons after an audited change from its earlier roles to its new ones. A reason given covers
-- every conflict the new roles hold. One in force stays while the account goes on holding its conflict and no other reason
-- replaces it; a conflict that lapsed outside this function needs a new one. An active account with a conflict that has no
-- reason is refused, naming what one person could do. Suspending an account never needs a reason.
CREATE FUNCTION security.settle_duty_exceptions(tenant uuid,workspace uuid,principal uuid,operation uuid,given_reason text,
 earlier_roles jsonb,new_roles jsonb,active boolean) RETURNS void
LANGUAGE plpgsql VOLATILE SET search_path=pg_catalog AS $$
DECLARE held text[]=security.role_conflicts(new_roles);earlier text[]=security.role_conflicts(earlier_roles);unexplained jsonb;
BEGIN
 IF given_reason IS NOT NULL AND cardinality(held)=0 THEN RAISE EXCEPTION 'conflict_reason_unused' USING ERRCODE='P0001';END IF;
 UPDATE security.duty_exceptions e SET ended_operation=operation
 WHERE(e.tenant_id,e.workspace_id,e.principal_id)=(tenant,workspace,principal) AND e.ended_operation IS NULL
  AND(e.conflict<>ALL(held) OR e.conflict<>ALL(earlier) OR e.reason<>given_reason);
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
  RAISE EXCEPTION 'conflicting_roles' USING ERRCODE='P0001',HINT=unexplained::text;
 END IF;
END$$;
ALTER FUNCTION security.settle_duty_exceptions(uuid,uuid,uuid,uuid,text,jsonb,jsonb,boolean) OWNER TO openetrm_security_owner;
REVOKE ALL ON FUNCTION security.settle_duty_exceptions(uuid,uuid,uuid,uuid,text,jsonb,jsonb,boolean) FROM PUBLIC;

-- Every conflict held in the workspace, with its reason in force or none; those without one come first.
CREATE FUNCTION security.account_conflicts(tenant uuid,workspace uuid) RETURNS jsonb
LANGUAGE sql VOLATILE SET search_path=pg_catalog AS $$
 SELECT coalesce(jsonb_agg(jsonb_build_object('id',m.principal_id,'conflict',h.conflict,'reason',e.reason,'by',actor.display_name,'at',a.recorded_at)
  ORDER BY e.reason IS NOT NULL,m.display_name,m.principal_id,h.conflict),'[]'::jsonb)
 FROM security.workspace_memberships m
 CROSS JOIN LATERAL unnest(security.role_conflicts(security.member_description(m.tenant_id,m.workspace_id,m.principal_id)->'roles'))h(conflict)
 LEFT JOIN security.duty_exceptions e ON(e.tenant_id,e.workspace_id,e.principal_id,e.conflict)=(m.tenant_id,m.workspace_id,m.principal_id,h.conflict)
  AND e.ended_operation IS NULL
 LEFT JOIN security.administration_audit a ON(a.tenant_id,a.workspace_id,a.operation_id)=(e.tenant_id,e.workspace_id,e.recorded_operation)
 LEFT JOIN security.workspace_memberships actor ON(actor.tenant_id,actor.workspace_id,actor.principal_id)=(a.tenant_id,a.workspace_id,a.actor_id)
 WHERE(m.tenant_id,m.workspace_id)=(tenant,workspace)
$$;
ALTER FUNCTION security.account_conflicts(uuid,uuid) OWNER TO openetrm_security_owner;
REVOKE ALL ON FUNCTION security.account_conflicts(uuid,uuid) FROM PUBLIC;

-- Both installed functions are rewritten in place, and only as the text this migration was written against.
DO $upgrade$
DECLARE spec record;source text;
BEGIN
 FOR spec IN SELECT * FROM(VALUES
  ('security.apply_administration(jsonb)','d04f6dde1cb97b457164424132d37b1f',ARRAY[
   $needle$OR jsonb_typeof(request->'roles') IS DISTINCT FROM 'array' THEN RAISE EXCEPTION 'admin_input' USING ERRCODE='P0001'; END IF;$needle$,
   $needle$request,before_value,after_value);$needle$],ARRAY[
   $change$OR jsonb_typeof(request->'roles') IS DISTINCT FROM 'array' THEN RAISE EXCEPTION 'admin_input' USING ERRCODE='P0001'; END IF;
 IF request?'conflictReason' AND(jsonb_typeof(request->'conflictReason')<>'string' OR NOT security.is_conflict_reason(request->>'conflictReason'))
 THEN RAISE EXCEPTION 'conflict_reason_input' USING ERRCODE='P0001';END IF;$change$,
   $change$request,before_value,after_value);
 PERFORM security.settle_duty_exceptions(c.tenant_id,c.workspace_id,target,operation,request->>'conflictReason',before_value->'roles',request->'roles',desired_enabled);$change$]),
  ('security.administration_directory()','3735071fcd458bfb1154cc2cf92711af',ARRAY[
   $needle$'audit',coalesce($needle$,
   $needle$a.request->>'action',$needle$],ARRAY[
   $change$'conflicts',(SELECT jsonb_agg(jsonb_build_object('code',d.code,'description',d.description,'permissions',jsonb_build_array(d.first_permission,d.second_permission)) ORDER BY d.code)
  FROM security.duty_conflicts d),
 'accountConflicts',security.account_conflicts(c.tenant_id,c.workspace_id),
 'audit',coalesce($change$,
   $change$a.request->>'action','conflictReason',a.request->>'conflictReason',$change$])
 )v(signature,source_hash,needles,changes) LOOP
  SELECT pg_get_functiondef(p.oid) INTO source FROM pg_proc p WHERE p.oid=to_regprocedure(spec.signature)
   AND md5(p.prosrc)=spec.source_hash AND p.proowner='openetrm_security_owner'::regrole AND p.prosecdef
   AND p.proconfig=ARRAY['search_path=pg_catalog']
   AND p.proacl='{openetrm_security_owner=X/openetrm_security_owner,openetrm_runtime=X/openetrm_security_owner}'::aclitem[];
  IF NOT FOUND THEN RAISE EXCEPTION 'conflicting_roles: unexpected helper %',spec.signature USING ERRCODE='55000';END IF;
  FOR i IN 1..cardinality(spec.needles) LOOP
   IF length(source)-length(replace(source,spec.needles[i],''))<>length(spec.needles[i])
   THEN RAISE EXCEPTION 'conflicting_roles: unexpected helper %',spec.signature USING ERRCODE='55000';END IF;
   source=replace(source,spec.needles[i],spec.changes[i]);
  END LOOP;
  EXECUTE source;
 END LOOP;
END$upgrade$;
COMMIT;
