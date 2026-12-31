-- module: core
-- A request looks up its permissions once (D656). Every routine checks the permissions it needs, and each check joined the
-- request's grants again, so reading a book repeated one unchanged answer thousands of times.
--
-- security.use_context now records what the request holds when it is admitted: every permission, the instant the first of
-- them ends or a further grant starts, and the count of access changes so far. security.has_permission answers yes or no
-- from that record while the count is unchanged and that instant has not come, and otherwise looks the permission up. An access change by
-- another session waits for the requests that are running, because each holds security.epoch from its admission, and one
-- by the request itself moves the count, so the record is never older than the access it describes.
--
-- Only a person's or a service account's own request is recorded. An agent, an API token and a scheduled run depend on
-- more than grants, so each of their checks is still looked up. Nothing is carried from one request to the next.
-- Current consumers: security.use_context and security.has_permission.
BEGIN;
SET LOCAL search_path=pg_catalog;
SET LOCAL lock_timeout='5s';
SELECT 1 FROM security.epoch WHERE id=true FOR UPDATE;
SELECT pg_advisory_xact_lock(730849102);

-- The functions this migration changes, and the lookup it must agree with, are exactly those it was written against, and
-- every table that lookup reads counts its changes.
DO $guard$
DECLARE spec record;
BEGIN
 FOR spec IN SELECT * FROM(VALUES
  ('security.use_context(uuid)','9fcfc46112bda36df92c2c969a0cc96a','{openetrm_security_owner=X/openetrm_security_owner,openetrm_runtime=X/openetrm_security_owner}'),
  ('security.has_permission(text)','c7066669c122b0e845c43bdee1ca02b1','{openetrm_security_owner=X/openetrm_security_owner,openetrm_runtime=X/openetrm_security_owner}'),
  ('security.principal_has_permission(uuid,uuid,uuid,text,timestamptz)','52564bb1679d073ff4d7e23c00ac91f6','{openetrm_security_owner=X/openetrm_security_owner}')
 )v(signature,source_hash,privileges) LOOP
  PERFORM 1 FROM pg_proc p WHERE p.oid=to_regprocedure(spec.signature) AND md5(p.prosrc)=spec.source_hash
   AND p.proowner='openetrm_security_owner'::regrole AND p.prosecdef AND p.provolatile='v'
   AND p.proconfig=ARRAY['search_path=pg_catalog'] AND p.proacl=spec.privileges::aclitem[];
  IF NOT FOUND THEN RAISE EXCEPTION 'request_permissions: unexpected helper %',spec.signature USING ERRCODE='55000';END IF;
 END LOOP;
 FOR spec IN SELECT * FROM(VALUES('security.principals'),('security.workspace_memberships'),('security.role_grants'),('security.role_permissions'))v(name) LOOP
  -- Before each statement (2) that inserts (4), deletes (8) or updates (16).
  PERFORM 1 FROM pg_trigger t WHERE t.tgrelid=spec.name::regclass AND t.tgfoid='security.guard_control_change()'::regprocedure
   AND t.tgenabled='O' AND t.tgtype=2|4|8|16 AND t.tgqual IS NULL AND t.tgattr=''::int2vector;
  IF NOT FOUND THEN RAISE EXCEPTION 'request_permissions: % does not count its changes',spec.name USING ERRCODE='55000';END IF;
 END LOOP;
END$guard$;

ALTER TABLE security.request_contexts ADD COLUMN held_permissions text[],ADD COLUMN held_until timestamptz,ADD COLUMN held_generation bigint,
 ADD CONSTRAINT request_held_permissions CHECK(num_nonnulls(held_permissions,held_until,held_generation) IN(0,3));

CREATE OR REPLACE FUNCTION security.use_context(token uuid) RETURNS void
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog AS $$
DECLARE c security.request_contexts;admitted timestamptz;changes bigint;
BEGIN
  IF current_setting('transaction_isolation') <> 'read committed' THEN
    RAISE EXCEPTION 'Runtime requests require read committed isolation' USING ERRCODE='25000';
  END IF;
  SELECT generation INTO changes FROM security.epoch WHERE id=true FOR SHARE;
  SELECT * INTO c FROM security.request_contexts WHERE id=token FOR UPDATE;
  -- Check actual trusted clock AFTER every admission lock wait, not statement
  -- arrival time. A blocked/slow statement must not revive an expired token.
  admitted:=clock_timestamp();
  IF c.id IS NULL OR c.backend_pid IS NOT NULL OR c.runtime_login <> session_user OR c.expires_at <= admitted THEN
    RAISE EXCEPTION 'Invalid, expired or already bound request context' USING ERRCODE='42501';
  END IF;
  c.held_permissions:=NULL;c.held_until:=NULL;
  IF c.delegation_id IS NULL AND c.api_token_id IS NULL
   AND EXISTS(SELECT 1 FROM security.principals p WHERE p.id=c.actor_id AND p.kind IN('human','service'))
   AND NOT EXISTS(SELECT 1 FROM automation.pilot_run_contexts b WHERE b.context_id=c.id) THEN
    -- A permission lasts until the last of its grants ends; the record, until the first of its permissions does or a
    -- grant that has not started could add one.
    SELECT coalesce(array_agg(h.permission),'{}'),least(min(h.until_at),(SELECT min(g.granted_from) FROM security.role_grants g
      WHERE(g.principal_id,g.tenant_id,g.workspace_id)=(c.actor_id,c.tenant_id,c.workspace_id) AND NOT g.revoked AND g.granted_from>admitted),'infinity')
     INTO c.held_permissions,c.held_until
     FROM(SELECT rp.permission,max(g.granted_to) AS until_at
      FROM security.principals p JOIN security.workspace_memberships m ON m.principal_id=p.id
      JOIN security.role_grants g ON(g.principal_id,g.tenant_id,g.workspace_id)=(m.principal_id,m.tenant_id,m.workspace_id)
      JOIN security.role_permissions rp ON rp.role_id=g.role_id
      WHERE p.id=c.actor_id AND p.enabled AND m.enabled AND m.tenant_id=c.tenant_id AND m.workspace_id=c.workspace_id
       AND NOT g.revoked AND g.granted_from<=admitted AND admitted<g.granted_to
      GROUP BY rp.permission)h;
  END IF;
  UPDATE security.request_contexts SET backend_pid=pg_backend_pid(),transaction_id=pg_current_xact_id(),
    held_permissions=c.held_permissions,held_until=c.held_until,held_generation=CASE WHEN c.held_until IS NOT NULL THEN changes END
    WHERE id=token;
END;
$$;

DO $patch$DECLARE source text;first_step constant text:=E' checked_at timestamptz;\nBEGIN\n SELECT c.id, c.actor_id,';BEGIN
 source:=pg_get_functiondef('security.has_permission(text)'::regprocedure);
 IF cardinality(string_to_array(source,first_step))<>2 THEN RAISE EXCEPTION 'request_permissions: unexpected first step' USING ERRCODE='55000';END IF;
 EXECUTE replace(source,first_step,$new$ checked_at timestamptz;
 held boolean;
BEGIN
 -- What the request was recorded to hold (D656), while no access change, end or start has come since.
 SELECT coalesce($1=ANY(c.held_permissions),false) INTO held FROM security.request_contexts c JOIN security.epoch e ON e.id AND e.generation=c.held_generation
  WHERE c.backend_pid=pg_backend_pid() AND c.transaction_id=pg_current_xact_id_if_assigned() AND c.runtime_login=session_user
   AND clock_timestamp()<least(c.held_until,c.expires_at)
   AND NOT EXISTS(SELECT 1 FROM automation.pilot_run_contexts b WHERE b.context_id=c.id);
 IF FOUND THEN RETURN held; END IF;
 SELECT c.id, c.actor_id,$new$);
END$patch$;
COMMIT;
