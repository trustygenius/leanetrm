-- Admin-issued scoped programmatic API tokens for human and service principals (D531).
-- Tokens are stored only as SHA-256 digests under openetrm_security_owner with forced RLS.
-- Effective authority is always the live intersection of the token's explicit v1 read/risk
-- scopes, the principal's current role grants, active membership, and unexpired/unrevoked state.
BEGIN;
SET LOCAL search_path=pg_catalog;
SET LOCAL lock_timeout='5s';
SELECT 1 FROM security.epoch WHERE id=true FOR UPDATE;
SELECT pg_advisory_xact_lock(730849102);

DO $guard$
DECLARE
 spec record;
 p pg_proc;
 expected_acl aclitem[];
BEGIN
 FOR spec IN SELECT * FROM (VALUES
  ('security.has_permission(text)',
   '3f4d20798afd63670c8d428ec9f9f6c909627541c3e308815793e4c2e8006121',
   '{openetrm_security_owner=X/openetrm_security_owner,openetrm_runtime=X/openetrm_security_owner}'),
  ('security.authority_until(text)',
   '1dcba370068feeea50f5211ba5dab275921c36bfe379797d22ffdd11aec607ca',
   '{openetrm_security_owner=X/openetrm_security_owner,openetrm_runtime=X/openetrm_security_owner,openetrm_risk_worker=X/openetrm_security_owner}'),
  ('risk.owner(uuid)',
   '932d7e8d8766f3e83d4867dcf248f963400930d7a74882c07e64ac0b31ca9b84',
   '{openetrm_security_owner=X/openetrm_security_owner}'),
  ('risk.list(uuid,text)',
   'b79460f5dc1a870874253bf61ee5f71a4a150a31659c99f81095fc18de057da9',
   '{openetrm_security_owner=X/openetrm_security_owner,openetrm_runtime=X/openetrm_security_owner}'),
  ('risk.authorized(risk.jobs)',
   '1eef9c679c5a752aef2a63590a720b8789e279c27bdb506c15a2501caa3dee60',
   '{openetrm_security_owner=X/openetrm_security_owner}'),
  ('risk.submit(uuid,uuid,uuid,uuid,timestamp with time zone,jsonb,jsonb)',
   'f4149b63428ae78b73ce0d4d932a866d46c19ef3200728c93f38417b222fba6d',
   '{openetrm_security_owner=X/openetrm_security_owner,openetrm_runtime=X/openetrm_security_owner}'),
  ('risk.bind(uuid,uuid)',
   '406dbff166b5f541d4755fe882a23cab023bd578bc3cd9d2fc0d42e0ad1e344c',
   '{openetrm_security_owner=X/openetrm_security_owner,openetrm_risk_worker=X/openetrm_security_owner}'),
  ('risk.replay_submission(uuid,uuid,jsonb)',
   'd6c30cd5c29eb1edae08c3944bd3f7da5d6c358c1b9f2d8e48d961e588b1481d',
   '{openetrm_security_owner=X/openetrm_security_owner,openetrm_runtime=X/openetrm_security_owner}')
 ) AS v(signature, expected_sha, expected_acl_text)
 LOOP
  SELECT * INTO p FROM pg_proc WHERE oid=to_regprocedure(spec.signature);
  expected_acl := spec.expected_acl_text::aclitem[];
  IF NOT FOUND
   OR encode(sha256(convert_to(pg_get_functiondef(p.oid),'UTF8')),'hex')<>spec.expected_sha
   OR p.proowner<>'openetrm_security_owner'::regrole
   OR p.proacl IS NULL
   OR NOT (p.proacl @> expected_acl AND p.proacl <@ expected_acl)
   OR NOT p.prosecdef
   OR p.proconfig IS DISTINCT FROM ARRAY['search_path=pg_catalog']
   OR p.proisstrict OR p.proleakproof OR p.provolatile<>'v' OR p.proparallel<>'u'
  THEN RAISE EXCEPTION 'programmatic_api_tokens_upgrade: unexpected helper %', spec.signature; END IF;
 END LOOP;
END$guard$;

CREATE TABLE security.api_tokens (
 id uuid PRIMARY KEY,
 tenant_id uuid NOT NULL,
 workspace_id uuid NOT NULL,
 principal_id uuid NOT NULL REFERENCES security.principals(id),
 identity_issuer text NOT NULL,
 identity_subject text NOT NULL,
 login_kind text NOT NULL CHECK(login_kind IN ('human_interactive','service_credential')),
 name text NOT NULL CHECK(btrim(name)<>'' AND length(name)<=80 AND name !~ '[[:cntrl:]]'),
 token_prefix text NOT NULL CHECK(token_prefix ~ '^oet_[0-9a-f]{8}$'),
 token_digest text NOT NULL UNIQUE CHECK(token_digest ~ '^[0-9a-f]{64}$'),
 scopes text[] NOT NULL CHECK(
  array_length(scopes,1) BETWEEN 1 AND 3
  AND scopes <@ ARRAY['ReadMarketData','ReadTrades','RunScenario']::text[]
 ),
 operation_id uuid NOT NULL CHECK(operation_id<>'00000000-0000-0000-0000-000000000000'::uuid),
 created_by uuid NOT NULL REFERENCES security.principals(id),
 created_at ref_data.instant NOT NULL DEFAULT clock_timestamp(),
 expires_at ref_data.instant NOT NULL,
 revoked_at timestamptz,
 revoked_by uuid REFERENCES security.principals(id),
 revocation_reason text CHECK(revocation_reason IS NULL OR (btrim(revocation_reason)<>'' AND length(revocation_reason)<=200 AND revocation_reason !~ '[[:cntrl:]]')),
 CHECK(created_at < expires_at AND expires_at <= created_at + interval '366 days'),
 CHECK((revoked_at IS NULL) = (revocation_reason IS NULL)),
 UNIQUE(tenant_id,workspace_id,operation_id),
 FOREIGN KEY(tenant_id,workspace_id) REFERENCES security.workspaces(tenant_id,id),
 FOREIGN KEY(tenant_id,workspace_id,principal_id) REFERENCES security.workspace_memberships(tenant_id,workspace_id,principal_id),
 FOREIGN KEY(identity_issuer,identity_subject) REFERENCES security.identity_bindings(issuer,subject)
);
CREATE INDEX api_tokens_active_principal ON security.api_tokens(principal_id) WHERE revoked_at IS NULL;
CREATE INDEX api_tokens_workspace ON security.api_tokens(tenant_id,workspace_id,created_at DESC,id);
CREATE TRIGGER guard_control_change BEFORE INSERT OR UPDATE OR DELETE ON security.api_tokens
 FOR EACH STATEMENT EXECUTE FUNCTION security.guard_control_change();

CREATE TABLE security.api_token_audit (
 id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
 tenant_id uuid NOT NULL,
 workspace_id uuid NOT NULL,
 token_id uuid NOT NULL REFERENCES security.api_tokens(id),
 principal_id uuid NOT NULL REFERENCES security.principals(id),
 actor_id uuid REFERENCES security.principals(id),
 operation_id uuid,
 event text NOT NULL CHECK(event IN ('issued','revoked','disabled')),
 recorded_at ref_data.instant NOT NULL DEFAULT clock_timestamp(),
 detail jsonb NOT NULL,
 FOREIGN KEY(tenant_id,workspace_id) REFERENCES security.workspaces(tenant_id,id)
);
CREATE INDEX api_token_audit_workspace ON security.api_token_audit(tenant_id,workspace_id,recorded_at DESC,id DESC);
CREATE UNIQUE INDEX api_token_audit_revoke_op ON security.api_token_audit(tenant_id,workspace_id,operation_id)
 WHERE event='revoked' AND operation_id IS NOT NULL;
CREATE TRIGGER immutable_api_token_audit BEFORE UPDATE OR DELETE ON security.api_token_audit
 FOR EACH ROW EXECUTE FUNCTION market_data.guard_knowledge_receipt();

ALTER TABLE security.request_contexts ADD COLUMN api_token_id uuid REFERENCES security.api_tokens(id);
ALTER TABLE security.request_contexts ADD CONSTRAINT request_contexts_single_credential
 CHECK(NOT (hosted_session_digest IS NOT NULL AND api_token_id IS NOT NULL));

ALTER TABLE risk.jobs ADD COLUMN api_token_id uuid REFERENCES security.api_tokens(id);
ALTER TABLE risk.jobs ADD CONSTRAINT risk_jobs_single_credential
 CHECK(NOT (delegation_id IS NOT NULL AND api_token_id IS NOT NULL));

DO $$ DECLARE t text; BEGIN
 FOREACH t IN ARRAY ARRAY['api_tokens','api_token_audit'] LOOP
  EXECUTE format('ALTER TABLE security.%I OWNER TO openetrm_security_owner',t);
  EXECUTE format('ALTER TABLE security.%I ENABLE ROW LEVEL SECURITY',t);
  EXECUTE format('ALTER TABLE security.%I FORCE ROW LEVEL SECURITY',t);
  EXECUTE format('REVOKE ALL ON TABLE security.%I FROM PUBLIC',t);
 END LOOP;
END $$;
GRANT SELECT,INSERT,UPDATE ON security.api_tokens TO openetrm_security_owner;
GRANT SELECT,INSERT ON security.api_token_audit TO openetrm_security_owner;
GRANT USAGE ON SEQUENCE security.api_token_audit_id_seq TO openetrm_security_owner;

CREATE FUNCTION security.api_token_description(token_id uuid) RETURNS jsonb
LANGUAGE sql VOLATILE SECURITY DEFINER SET search_path=pg_catalog AS $$
 SELECT jsonb_build_object(
  'id',t.id,
  'name',t.name,
  'tokenPrefix',t.token_prefix,
  'principalId',t.principal_id,
  'principalLogin',m.login_handle,
  'principalName',m.display_name,
  'principalKind',p.kind,
  'loginKind',t.login_kind,
  'scopes',to_jsonb(t.scopes),
  'createdAt',t.created_at,
  'expiresAt',t.expires_at,
  'revokedAt',t.revoked_at,
  'revocationReason',t.revocation_reason,
  'createdBy',creator.display_name,
  'revokedBy',revoker.display_name,
  'active',t.revoked_at IS NULL AND t.expires_at>clock_timestamp() AND p.enabled AND m.enabled
 )
 FROM security.api_tokens t
 JOIN security.principals p ON p.id=t.principal_id
 JOIN security.workspace_memberships m ON(m.tenant_id,m.workspace_id,m.principal_id)=(t.tenant_id,t.workspace_id,t.principal_id)
 LEFT JOIN security.workspace_memberships creator ON(creator.tenant_id,creator.workspace_id,creator.principal_id)=(t.tenant_id,t.workspace_id,t.created_by)
 LEFT JOIN security.workspace_memberships revoker ON(revoker.tenant_id,revoker.workspace_id,revoker.principal_id)=(t.tenant_id,t.workspace_id,t.revoked_by)
 WHERE t.id=token_id;
$$;

CREATE FUNCTION security.api_token_info(digest text,expected_issuer text,expected_tenant uuid,expected_workspace uuid)
RETURNS TABLE(token_id uuid,principal_id uuid,principal_kind text,login_kind text,issuer text,subject text,
 login text,name text,tenant_id uuid,workspace_id uuid,token_name text,token_prefix text,scopes text[],expires_at timestamptz)
LANGUAGE sql VOLATILE SECURITY DEFINER SET search_path=pg_catalog AS $$
 SELECT t.id,t.principal_id,p.kind,t.login_kind,b.issuer,b.subject,m.login_handle,m.display_name,
  t.tenant_id,t.workspace_id,t.name,t.token_prefix,t.scopes,t.expires_at
 FROM security.api_tokens t
 JOIN security.principals p ON p.id=t.principal_id
 JOIN security.workspace_memberships m ON(m.tenant_id,m.workspace_id,m.principal_id)=(t.tenant_id,t.workspace_id,t.principal_id)
 JOIN security.identity_bindings b ON(b.issuer,b.subject)=(t.identity_issuer,t.identity_subject)
  AND b.principal_id=t.principal_id AND b.login_kind=t.login_kind
 WHERE digest IS NOT NULL AND digest ~ '^[0-9a-f]{64}$'
  AND t.token_digest=digest
  AND t.identity_issuer=expected_issuer
  AND (t.tenant_id,t.workspace_id)=(expected_tenant,expected_workspace)
  AND t.revoked_at IS NULL AND t.expires_at>clock_timestamp()
  AND p.enabled AND p.kind IN ('human','service')
  AND m.enabled
  AND t.login_kind=CASE p.kind WHEN 'human' THEN 'human_interactive' ELSE 'service_credential' END;
$$;

CREATE FUNCTION security.issue_api_token_context(digest text,expected_issuer text,expected_tenant uuid,expected_workspace uuid,
 runtime_login name,ttl_seconds integer DEFAULT 60) RETURNS uuid
LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog AS $$
DECLARE info record; effective_ttl integer; capability uuid;
BEGIN
 IF ttl_seconds IS NULL OR ttl_seconds<1 OR ttl_seconds>300 THEN
  RAISE EXCEPTION 'Invalid request context' USING ERRCODE='42501';
 END IF;
 PERFORM 1 FROM security.epoch WHERE id=true FOR SHARE;
 SELECT * INTO info FROM security.api_token_info(digest,expected_issuer,expected_tenant,expected_workspace);
 IF NOT FOUND THEN
  RAISE EXCEPTION 'The API token is unavailable' USING ERRCODE='42501';
 END IF;
 effective_ttl := LEAST(ttl_seconds, GREATEST(1, FLOOR(EXTRACT(EPOCH FROM (info.expires_at - clock_timestamp())))::integer));
 capability := security.issue_context(info.issuer,info.subject,info.login_kind,info.tenant_id,info.workspace_id,NULL,runtime_login,effective_ttl);
 UPDATE security.request_contexts SET api_token_id=info.token_id, expires_at=LEAST(expires_at, info.expires_at) WHERE id=capability;
 RETURN capability;
END$$;

CREATE FUNCTION security.require_api_token() RETURNS void
LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog AS $$
DECLARE bound security.request_contexts;
BEGIN
 SELECT * INTO bound FROM security.request_contexts
  WHERE backend_pid=pg_backend_pid() AND transaction_id=pg_current_xact_id_if_assigned()
   AND runtime_login=session_user AND expires_at>clock_timestamp();
 IF bound.id IS NULL OR bound.api_token_id IS NULL OR NOT EXISTS(
  SELECT 1 FROM security.api_tokens t
  JOIN security.principals p ON p.id=t.principal_id
  JOIN security.workspace_memberships m ON(m.tenant_id,m.workspace_id,m.principal_id)=(t.tenant_id,t.workspace_id,t.principal_id)
  JOIN security.identity_bindings b ON(b.issuer,b.subject)=(t.identity_issuer,t.identity_subject)
   AND b.principal_id=t.principal_id AND b.login_kind=t.login_kind
  WHERE t.id=bound.api_token_id
   AND (t.tenant_id,t.workspace_id,t.principal_id)=(bound.tenant_id,bound.workspace_id,bound.actor_id)
   AND (t.identity_issuer,t.identity_subject)=(bound.identity_issuer,bound.identity_subject)
   AND t.revoked_at IS NULL AND t.expires_at>clock_timestamp()
   AND p.enabled AND p.kind IN ('human','service') AND m.enabled
   AND t.login_kind=CASE p.kind WHEN 'human' THEN 'human_interactive' ELSE 'service_credential' END
 ) THEN
  RAISE EXCEPTION 'The API token is unavailable' USING ERRCODE='42501';
 END IF;
END$$;

CREATE OR REPLACE FUNCTION security.has_permission(permission text) RETURNS boolean
 LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog AS $$
DECLARE
 ctx record;
 op text;
 d security.agent_delegations;
 checked_at timestamptz;
BEGIN
 SELECT c.id, c.actor_id, c.tenant_id, c.workspace_id, c.delegation_id, c.expires_at, c.pilot_publication,
        c.api_token_id, p.kind AS actor_kind, b.run_id AS pilot_run_id
 INTO ctx
 FROM security.request_contexts c
 JOIN security.principals p ON p.id=c.actor_id
 LEFT JOIN automation.pilot_run_contexts b ON b.context_id=c.id
 WHERE c.backend_pid=pg_backend_pid() AND c.transaction_id=pg_current_xact_id_if_assigned() AND c.runtime_login=session_user;
 IF NOT FOUND THEN RETURN false; END IF;
 IF ctx.pilot_run_id IS NOT NULL THEN
  SELECT j.operation INTO op FROM automation.runs r JOIN automation.jobs j ON j.id=r.job_id WHERE r.id=ctx.pilot_run_id;
  IF op='vol_surface_close_sweep_v1' THEN
   RETURN (automation.vol_surface_sweep_context_until(ctx.id, permission) > clock_timestamp()) IS TRUE;
  ELSIF op='lifecycle_action_v1' THEN
   RETURN (automation.lifecycle_context_until(ctx.id, permission) > clock_timestamp()) IS TRUE;
  END IF;
 END IF;
 checked_at := clock_timestamp();
 IF (ctx.expires_at > checked_at) IS NOT TRUE
  OR security.principal_has_permission(ctx.actor_id, ctx.tenant_id, ctx.workspace_id, permission, checked_at) IS NOT TRUE
 THEN RETURN false; END IF;
 IF ctx.api_token_id IS NOT NULL THEN
  IF ctx.actor_kind NOT IN ('human','service') OR NOT EXISTS (
   SELECT 1 FROM security.api_tokens t
   WHERE t.id=ctx.api_token_id
    AND (t.tenant_id,t.workspace_id,t.principal_id)=(ctx.tenant_id,ctx.workspace_id,ctx.actor_id)
    AND t.revoked_at IS NULL AND t.expires_at > checked_at
    AND permission=ANY(t.scopes)
    AND permission=ANY(ARRAY['ReadMarketData','ReadTrades','RunScenario']::text[])
  ) THEN RETURN false; END IF;
 END IF;
 IF ctx.actor_kind='agent' THEN
  SELECT * INTO d FROM security.agent_delegations WHERE id=ctx.delegation_id;
  IF (d.id IS NOT NULL AND d.agent_id=ctx.actor_id AND d.tenant_id=ctx.tenant_id AND d.workspace_id=ctx.workspace_id
   AND NOT d.revoked AND d.granted_from <= checked_at AND checked_at < d.granted_to
   AND security.principal_has_permission(d.delegator_id, ctx.tenant_id, ctx.workspace_id, permission, checked_at)
   AND security.principal_has_permission(d.delegator_id, ctx.tenant_id, ctx.workspace_id, 'CreateDelegations', checked_at)
   AND EXISTS (SELECT 1 FROM security.delegation_permissions dp WHERE dp.delegation_id=d.id AND dp.permission=$1)) IS NOT TRUE
  THEN RETURN false; END IF;
 ELSIF ctx.delegation_id IS NOT NULL THEN
  RETURN false;
 END IF;
 IF ctx.pilot_run_id IS NOT NULL THEN
  RETURN (automation.pilot_context_live(ctx.id) AND (permission NOT IN ('ImportObservations', 'PublishMarketData') OR ctx.pilot_publication)) IS TRUE;
 END IF;
 RETURN true;
END$$;

CREATE OR REPLACE FUNCTION security.authority_until(permission text) RETURNS timestamptz
 LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog AS $$
DECLARE
 token uuid;
 ctx record;
 base_until timestamptz;
 token_until timestamptz;
BEGIN
 SELECT q.id INTO token FROM security.request_contexts q
 JOIN automation.pilot_run_contexts b ON b.context_id=q.id
 JOIN automation.runs r ON r.id=b.run_id
 JOIN automation.jobs j ON j.id=r.job_id
 WHERE q.runtime_login=session_user AND q.backend_pid=pg_backend_pid() AND q.transaction_id=pg_current_xact_id_if_assigned()
  AND j.operation='vol_surface_close_sweep_v1';
 IF FOUND THEN RETURN automation.vol_surface_sweep_context_until(token,permission); END IF;
 base_until := security.authority_until_pre_vol_surface_sweeps(permission);
 IF base_until = '-infinity'::timestamptz THEN RETURN '-infinity'::timestamptz; END IF;
 SELECT c.actor_id, c.tenant_id, c.workspace_id, c.api_token_id, p.kind AS actor_kind
 INTO ctx
 FROM security.request_contexts c
 JOIN security.principals p ON p.id=c.actor_id
 WHERE c.backend_pid=pg_backend_pid() AND c.transaction_id=pg_current_xact_id_if_assigned() AND c.runtime_login=session_user;
 IF NOT FOUND THEN RETURN '-infinity'::timestamptz; END IF;
 IF ctx.api_token_id IS NOT NULL THEN
  IF ctx.actor_kind NOT IN ('human','service') THEN RETURN '-infinity'::timestamptz; END IF;
  SELECT t.expires_at INTO token_until
  FROM security.api_tokens t
  WHERE t.id=ctx.api_token_id
   AND (t.tenant_id,t.workspace_id,t.principal_id)=(ctx.tenant_id,ctx.workspace_id,ctx.actor_id)
   AND t.revoked_at IS NULL AND t.expires_at > clock_timestamp()
   AND permission=ANY(t.scopes)
   AND permission=ANY(ARRAY['ReadMarketData','ReadTrades','RunScenario']::text[]);
  IF NOT FOUND THEN RETURN '-infinity'::timestamptz; END IF;
  RETURN least(base_until, token_until);
 END IF;
 RETURN base_until;
END$$;

CREATE OR REPLACE FUNCTION risk.authorized(job risk.jobs) RETURNS boolean
 LANGUAGE sql VOLATILE SECURITY DEFINER SET search_path=pg_catalog AS $$
 SELECT risk.authorized_pre_vol_surface_sweeps(job)
  AND (NOT EXISTS(SELECT 1 FROM automation.vol_surface_sweep_children ch WHERE ch.risk_job_id=job.id)
       OR EXISTS(
        SELECT 1 FROM automation.vol_surface_sweep_children ch
        JOIN automation.jobs pj ON pj.id=ch.job_id
        WHERE ch.risk_job_id=job.id
         AND pj.state<>'cancelled'
         AND automation.vol_surface_sweep_authorized(pj,job.actor_id,clock_timestamp())
       ))
  AND (job.api_token_id IS NULL OR (
   NOT risk.needs_gas(job)
   AND NOT risk.needs_gas_park_custody(job,false)
   AND EXISTS(
    SELECT 1 FROM security.api_tokens t
    JOIN security.principals p ON p.id=t.principal_id
    JOIN security.workspace_memberships m ON(m.tenant_id,m.workspace_id,m.principal_id)=(t.tenant_id,t.workspace_id,t.principal_id)
    WHERE t.id=job.api_token_id
     AND (t.tenant_id,t.workspace_id,t.principal_id)=(job.tenant_id,job.workspace_id,job.actor_id)
     AND t.revoked_at IS NULL AND t.expires_at>clock_timestamp()
     AND p.enabled AND p.kind IN ('human','service') AND m.enabled
     AND ARRAY['ReadMarketData','ReadTrades','RunScenario']::text[] <@ t.scopes
   )
  ));
$$;

CREATE OR REPLACE FUNCTION risk.owner(job_id uuid) RETURNS risk.jobs
 LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog AS $$
DECLARE job risk.jobs;c security.request_contexts;
BEGIN
 PERFORM 1 FROM security.epoch FOR SHARE;
 SELECT * INTO c FROM security.request_contexts WHERE backend_pid=pg_backend_pid() AND transaction_id=pg_current_xact_id_if_assigned()
  AND runtime_login=session_user AND expires_at>clock_timestamp();
 SELECT * INTO job FROM risk.jobs WHERE id=job_id AND(actor_id,tenant_id,workspace_id)=(c.actor_id,c.tenant_id,c.workspace_id);
 IF job.id IS NULL OR NOT risk.authorized(job) OR NOT security.has_permission('ReadTrades') OR NOT security.has_permission('RunScenario')
  OR NOT security.market_access(job.catalog_id,'ReadMarketData')
  OR (risk.needs_gas(job) AND NOT security.has_permission('ReadGasOwnedHoldings'))
  OR (risk.needs_gas_park_custody(job,false) AND NOT security.has_permission('ReadGasOperations'))
 THEN RAISE EXCEPTION 'risk_job_denied' USING ERRCODE='42501';END IF;
 RETURN job;
END$$;

CREATE OR REPLACE FUNCTION risk.list(catalog uuid, convention text) RETURNS jsonb
 LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog AS $$
DECLARE c security.request_contexts;result jsonb;job_id uuid;
BEGIN
 PERFORM 1 FROM security.epoch FOR SHARE;
 IF NOT security.has_permission('RunScenario') OR NOT security.trading_access(catalog,'ReadTrades') THEN RAISE EXCEPTION 'risk_job_denied' USING ERRCODE='42501';END IF;
 SELECT * INTO c FROM security.request_contexts WHERE backend_pid=pg_backend_pid() AND transaction_id=pg_current_xact_id_if_assigned() AND runtime_login=session_user;
 SELECT coalesce(jsonb_agg(risk.summary(j) ORDER BY j.created_at DESC,j.id),'[]'::jsonb) INTO result FROM
 (SELECT * FROM risk.jobs WHERE catalog_id=catalog AND(actor_id,tenant_id,workspace_id)=(c.actor_id,c.tenant_id,c.workspace_id)
  AND(convention IS NULL OR request->>'convention'=convention)
  AND risk.authorized(jobs)
  AND (NOT risk.needs_gas(jobs) OR security.has_permission('ReadGasOwnedHoldings'))
  AND (NOT risk.needs_gas_park_custody(jobs,false) OR security.has_permission('ReadGasOperations'))
  ORDER BY created_at DESC,id LIMIT 50) j;
 FOR job_id IN SELECT(value->>'jobId')::uuid FROM jsonb_array_elements(result) LOOP
  PERFORM risk.owner(job_id);
 END LOOP;
 IF NOT security.has_permission('RunScenario') OR NOT security.trading_access(catalog,'ReadTrades')
 THEN RAISE EXCEPTION 'risk_job_denied' USING ERRCODE='42501';END IF;
 RETURN result;
END$$;

CREATE OR REPLACE FUNCTION risk.replay_submission(catalog uuid, operation uuid, submission jsonb) RETURNS uuid
 LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog AS $$
DECLARE c security.request_contexts;job risk.jobs;
BEGIN
 PERFORM 1 FROM security.epoch WHERE id=true FOR SHARE;
 SELECT * INTO c FROM security.request_contexts q WHERE q.backend_pid=pg_backend_pid()
 AND q.transaction_id=pg_current_xact_id_if_assigned() AND q.runtime_login=session_user AND q.expires_at>clock_timestamp();
 IF c.id IS NULL OR security.has_permission('RunScenario') IS NOT TRUE
 OR security.trading_access(catalog,'ReadTrades') IS NOT TRUE OR security.market_access(catalog,'ReadMarketData') IS NOT TRUE
 THEN RAISE EXCEPTION 'risk_job_denied' USING ERRCODE='42501';END IF;
 IF operation IS NULL OR operation='00000000-0000-0000-0000-000000000000'::uuid
 OR jsonb_typeof(submission) IS DISTINCT FROM 'object' OR pg_column_size(submission)>1000000
 THEN RAISE EXCEPTION 'risk_job_input' USING ERRCODE='P0001';END IF;
 PERFORM pg_advisory_xact_lock(hashtextextended(c.tenant_id::text||c.workspace_id::text||c.actor_id::text||operation::text,730849136));
 SELECT * INTO job FROM risk.jobs WHERE(tenant_id,workspace_id,actor_id,request_id)=(c.tenant_id,c.workspace_id,c.actor_id,operation);
 IF NOT FOUND THEN RETURN NULL;END IF;
 IF job.catalog_id IS DISTINCT FROM catalog OR job.delegation_id IS DISTINCT FROM c.delegation_id
  OR job.api_token_id IS DISTINCT FROM c.api_token_id OR job.http_submission IS DISTINCT FROM submission
 THEN RAISE EXCEPTION 'risk_job_conflict' USING ERRCODE='P0001';END IF;
 job=risk.owner(job.id);RETURN job.id;
END$$;

CREATE OR REPLACE FUNCTION risk.submit(catalog uuid, operation uuid, context uuid, revision uuid, valuation_at timestamptz, request jsonb, frame jsonb) RETURNS jsonb
 LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog AS $$
DECLARE c security.request_contexts;job risk.jobs;pin uuid;entry record;new_id uuid=gen_random_uuid();
BEGIN
 PERFORM security.require_frame_inputs(catalog,revision,frame);
 PERFORM 1 FROM security.epoch FOR SHARE;
 SELECT * INTO c FROM security.request_contexts WHERE backend_pid=pg_backend_pid() AND transaction_id=pg_current_xact_id_if_assigned()
  AND runtime_login=session_user AND expires_at>clock_timestamp();
 IF c.id IS NULL OR NOT security.has_permission('RunScenario') OR NOT security.trading_access(catalog,'ReadTrades')
  OR(c.market_catalog_id,c.market_context_id,c.trading_as_of) IS DISTINCT FROM(catalog,context,valuation_at)
 THEN RAISE EXCEPTION 'risk_job_denied' USING ERRCODE='42501';END IF;
 IF operation IS NULL OR operation='00000000-0000-0000-0000-000000000000'::uuid OR context IS NULL OR revision IS NULL OR valuation_at IS NULL
  OR jsonb_typeof(request) IS DISTINCT FROM 'object' OR jsonb_typeof(frame) IS DISTINCT FROM 'object'
  OR pg_column_size(request)>1000000 OR pg_column_size(frame)>8000000
  OR coalesce(length(request->>'engineVersion'),0) NOT BETWEEN 1 AND 256
  OR jsonb_typeof(request->'bookIds') IS DISTINCT FROM 'array' OR jsonb_array_length(request->'bookIds') NOT BETWEEN 1 AND 4096
  OR request->'portfolioIds' IS DISTINCT FROM '[]'::jsonb OR jsonb_typeof(request->'stress') IS DISTINCT FROM 'array'
  OR request#>>'{context,knowledgeMode}' IS DISTINCT FROM 'retained'
  OR(request#>>'{context,contextId}')::uuid IS DISTINCT FROM context OR(frame->>'contextId')::uuid IS DISTINCT FROM context
  OR(request#>>'{context,snapshotId}')::uuid IS DISTINCT FROM(frame->>'id')::uuid OR(frame->>'id')::uuid IS NULL
  OR(frame->>'at')::timestamptz IS DISTINCT FROM valuation_at OR jsonb_typeof(frame->'observationIds') IS DISTINCT FROM 'array'
  OR jsonb_array_length(frame->'observationIds') NOT BETWEEN (CASE WHEN request#>>'{economic,policy,implementation}'='economic_lifecycle_no_variable_factors_v1' THEN 0 ELSE 1 END) AND 100000 OR jsonb_typeof(frame->'curveContracts') IS DISTINCT FROM 'object'
  OR jsonb_typeof(frame->'frozenObservationIds') IS DISTINCT FROM 'array'
  OR jsonb_array_length(frame->'frozenObservationIds')>jsonb_array_length(frame->'observationIds')
 THEN RAISE EXCEPTION 'risk_job_input';END IF;
 IF EXISTS(SELECT 1 FROM jsonb_array_elements_text(frame->'frozenObservationIds') frozen(value)
  WHERE NOT(frame->'observationIds' @> jsonb_build_array(frozen.value)))
  OR(SELECT count(*)<>count(DISTINCT value) FROM jsonb_array_elements_text(frame->'frozenObservationIds'))
 THEN RAISE EXCEPTION 'risk_job_input';END IF;
 IF request->>'convention' IS DISTINCT FROM 'portfolio_instrument_repricing_v1'
  OR request->>'numericalPolicy' IS DISTINCT FROM 'exact_rational_portfolio_repricing_v1'
  OR jsonb_typeof(request->'pricingPolicy') IS DISTINCT FROM 'object'
  OR NOT(request->'pricingPolicy' ?& ARRAY['curveNumericalPolicy','riskNumericalPolicy','futuresConvention','swapConvention',
   'rateNumericalPolicy','discountInterpolationPolicy','bumpConvention','bumpBasis','bumpTicks'])
  OR jsonb_typeof(frame->'supplementalMarkets') IS DISTINCT FROM 'object'
  OR jsonb_typeof(frame->'swapMarketSelections') IS DISTINCT FROM 'object'
 THEN RAISE EXCEPTION 'risk_job_input';END IF;
 IF(SELECT count(*) FROM jsonb_each(frame->'supplementalMarkets'))>64
  OR frame->'swapMarketSelections' IS DISTINCT FROM
   (SELECT coalesce(jsonb_object_agg(key,value->'observationIds'),'{}'::jsonb) FROM jsonb_each(frame->'supplementalMarkets'))
 THEN RAISE EXCEPTION 'risk_job_input';END IF;
 -- The operation key is serialized before checking an earlier identical request.
 PERFORM pg_advisory_xact_lock(hashtextextended(c.tenant_id::text||c.workspace_id::text||c.actor_id::text||operation::text,730849136));
 SELECT * INTO job FROM risk.jobs WHERE(tenant_id,workspace_id,actor_id,request_id)=(c.tenant_id,c.workspace_id,c.actor_id,operation);
 IF FOUND THEN
  IF(job.catalog_id,job.context_id,job.revision_id,job.valuation_at,job.request,job.frame,job.delegation_id,job.api_token_id)
   IS DISTINCT FROM(catalog,context,revision,valuation_at,request,frame,c.delegation_id,c.api_token_id) THEN RAISE EXCEPTION 'risk_job_conflict';END IF;
  RETURN risk.summary(risk.owner(job.id));
 END IF;
 IF NOT security.market_fact_visible(catalog,revision,NULL) OR NOT EXISTS(SELECT 1 FROM market_data.revisions r
  WHERE(r.catalog_id,r.id)=(catalog,revision) AND r.state='sealed' AND security.reference_access(r.reference_catalog_id,'ReadMarketData'))
  OR frame->>'originCloseId' IS NOT NULL AND NOT security.market_close_visible(catalog,(frame->>'originCloseId')::uuid)
 THEN RAISE EXCEPTION 'risk_job_denied' USING ERRCODE='42501';END IF;
 INSERT INTO risk.jobs(id,catalog_id,request_id,actor_id,tenant_id,workspace_id,delegation_id,api_token_id,context_id,revision_id,origin_close_id,valuation_at,request,frame,security_generation,created_at,state,attempt)
 VALUES(new_id,catalog,operation,c.actor_id,c.tenant_id,c.workspace_id,c.delegation_id,c.api_token_id,context,revision,(frame->>'originCloseId')::uuid,valuation_at,request,frame,(SELECT generation FROM security.epoch),clock_timestamp(),'queued',0);
 FOR pin IN SELECT value::uuid FROM jsonb_array_elements_text(request->'bookIds') LOOP
  IF NOT EXISTS(SELECT 1 FROM trading.books b WHERE(b.catalog_id,b.id)=(catalog,pin) AND security.trading_visible(b.catalog_id,b.publication_order,b.effective_at)) THEN RAISE EXCEPTION 'risk_job_denied' USING ERRCODE='42501';END IF;
  INSERT INTO risk.job_books VALUES(catalog,new_id,pin);
 END LOOP;
 FOR pin IN SELECT value::uuid FROM jsonb_array_elements_text(frame->'observationIds') LOOP
  IF NOT EXISTS(SELECT 1 FROM market_data.observations o WHERE(o.catalog_id,o.id,o.definition_revision_id)=(catalog,pin,revision)
   AND o.observed_at<=valuation_at AND security.market_fact_visible(catalog,revision,pin)) THEN RAISE EXCEPTION 'risk_job_denied' USING ERRCODE='42501';END IF;
  INSERT INTO risk.job_observations VALUES(catalog,new_id,pin);
 END LOOP;
 FOR entry IN SELECT key,value FROM jsonb_each(frame->'curveContracts') LOOP
  IF jsonb_typeof(entry.value)<>'array' OR jsonb_array_length(entry.value)>100000 THEN RAISE EXCEPTION 'risk_job_input';END IF;
  FOR pin IN SELECT value::uuid FROM jsonb_array_elements_text(entry.value) LOOP
   INSERT INTO risk.job_contracts VALUES(catalog,new_id,revision,entry.key,pin);
  END LOOP;
 END LOOP;
 SELECT * INTO job FROM risk.jobs WHERE id=new_id;
 FOR entry IN SELECT key,value FROM jsonb_each(frame->'supplementalMarkets') LOOP
  PERFORM risk.retain_market(job,entry.key::uuid,entry.value);
 END LOOP;
 PERFORM risk.retain_connected(job,frame->'connectedMarkets');
 PERFORM risk.retain_axes(job,frame->'scenarioAxes');
 PERFORM risk.retain_parametric(job);
 job=risk.owner(new_id);
 RETURN risk.summary(job);
END$$;

CREATE OR REPLACE FUNCTION risk.bind(job_id uuid, token uuid) RETURNS uuid
 LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog AS $$
DECLARE checked_at timestamptz=clock_timestamp();captured_generation bigint;candidate_until timestamptz;gas_until timestamptz;custody_until timestamptz;permission_until timestamptz;
 job risk.jobs;worker risk.workers;delegation security.agent_delegations;api_tok security.api_tokens;required text;context_token uuid=gen_random_uuid();day date;source security.operation_read_coordinates;
BEGIN
 -- Plain MVCC reads take no epoch row lock and expose no business-source data.
 SELECT generation INTO captured_generation FROM security.epoch;
 worker=risk.bind_worker_identity(checked_at);
 SELECT * INTO job FROM risk.jobs j WHERE j.id=job_id AND(j.catalog_id,j.tenant_id,j.workspace_id)=(worker.catalog_id,worker.tenant_id,worker.workspace_id);
 IF job.id IS NULL OR job.worker_login IS DISTINCT FROM session_user OR job.lease_token IS DISTINCT FROM token OR token IS NULL
  OR job.lease_expires_at<=checked_at OR job.state NOT IN('running','cancellation_requested') THEN RAISE EXCEPTION 'risk_job_fence' USING ERRCODE='42501';END IF;
 IF captured_generation IS NULL OR job.security_generation IS DISTINCT FROM captured_generation OR job.attempt_security_generation IS DISTINCT FROM captured_generation
 THEN RAISE EXCEPTION 'risk_job_authority_changed' USING ERRCODE='42501';END IF;
 IF job.delegation_id IS NOT NULL THEN
  SELECT * INTO delegation FROM security.agent_delegations d WHERE d.id=job.delegation_id;
  IF delegation.id IS NULL OR(delegation.agent_id,delegation.tenant_id,delegation.workspace_id) IS DISTINCT FROM(job.actor_id,job.tenant_id,job.workspace_id)
   OR delegation.revoked OR checked_at<delegation.granted_from OR checked_at>=delegation.granted_to
  THEN RAISE EXCEPTION 'risk_job_denied' USING ERRCODE='42501';END IF;
 END IF;
 IF job.api_token_id IS NOT NULL THEN
  SELECT * INTO api_tok FROM security.api_tokens t WHERE t.id=job.api_token_id;
  IF api_tok.id IS NULL OR (api_tok.tenant_id,api_tok.workspace_id,api_tok.principal_id) IS DISTINCT FROM (job.tenant_id,job.workspace_id,job.actor_id)
   OR api_tok.revoked_at IS NOT NULL OR api_tok.expires_at<=checked_at
  THEN RAISE EXCEPTION 'risk_job_denied' USING ERRCODE='42501';END IF;
 END IF;
 candidate_until=least(job.lease_expires_at,checked_at+interval '60 seconds');
 -- Capture the optional gas candidate at the same original instant, before
 -- deriving whether the immutable native contract closure actually needs it.
 FOREACH required IN ARRAY ARRAY['ReadMarketData','ReadTrades',CASE WHEN job.request->>'convention'='vol_surface_fit_v1' THEN 'PublishMarketData' ELSE 'RunScenario' END,'ReadGasOwnedHoldings','ReadGasOperations'] LOOP
  permission_until=least(security.grant_until(job.actor_id,job.tenant_id,job.workspace_id,required,checked_at),
   security.grant_until(worker.principal_id,job.tenant_id,job.workspace_id,CASE WHEN job.request->>'convention'='vol_surface_fit_v1' AND required='PublishMarketData' THEN 'RunScenario' ELSE required END,checked_at));
  IF job.delegation_id IS NOT NULL THEN
   permission_until=least(permission_until,delegation.granted_to,
    security.grant_until(delegation.delegator_id,job.tenant_id,job.workspace_id,required,checked_at),
    security.grant_until(delegation.delegator_id,job.tenant_id,job.workspace_id,'CreateDelegations',checked_at));
   IF NOT EXISTS(SELECT 1 FROM security.delegation_permissions p WHERE p.delegation_id=delegation.id AND p.permission=required)
   THEN permission_until='-infinity';END IF;
  END IF;
  IF job.api_token_id IS NOT NULL THEN
   permission_until=least(permission_until,api_tok.expires_at);
   IF NOT (required=ANY(api_tok.scopes) AND required=ANY(ARRAY['ReadMarketData','ReadTrades','RunScenario']::text[]))
   THEN permission_until='-infinity';END IF;
  END IF;
  IF required='ReadGasOwnedHoldings' THEN gas_until=permission_until;ELSIF required='ReadGasOperations' THEN custody_until=permission_until;ELSE candidate_until=least(candidate_until,permission_until);END IF;
 END LOOP;
 IF candidate_until<=clock_timestamp() THEN RAISE EXCEPTION 'risk_job_denied' USING ERRCODE='42501';END IF;
 IF risk.needs_gas(job) THEN candidate_until=least(candidate_until,gas_until);END IF;
 IF risk.needs_gas_park_custody(job,false) THEN candidate_until=least(candidate_until,custody_until);END IF;
 IF candidate_until<=clock_timestamp() THEN RAISE EXCEPTION 'risk_job_denied' USING ERRCODE='42501';END IF;
 -- This is the first epoch SHARE wait. Recheck the exact current ownership and
 -- authority afterwards, while preserving the original grant/lease deadline.
 job=risk.owned_attempt(job_id,token,false,false);
 IF captured_generation IS DISTINCT FROM(SELECT generation FROM security.epoch) THEN RAISE EXCEPTION 'risk_job_authority_changed' USING ERRCODE='42501';END IF;
 IF candidate_until<=clock_timestamp() THEN RAISE EXCEPTION 'risk_job_denied' USING ERRCODE='42501';END IF;
 source=security.coordinates_from_inputs(job.catalog_id,job.input_business_on,job.input_known_at,job.input_system_id,job.input_timeline);
 day=(job.frame->>'businessDate')::date;
 IF day IS NULL OR NOT EXISTS(SELECT 1 FROM LATERAL security.knowledge_from_inputs(job.catalog_id,job.input_business_on,job.input_known_at,job.input_system_id,job.input_timeline) t WHERE(t.catalog_id,t.id,t.effective_on)=(job.catalog_id,job.context_id,day))
 THEN RAISE EXCEPTION 'risk_job_business_date';END IF;
 INSERT INTO security.request_contexts(id,actor_id,tenant_id,workspace_id,delegation_id,api_token_id,runtime_login,expires_at,read_sources)
 VALUES(context_token,job.actor_id,job.tenant_id,job.workspace_id,job.delegation_id,job.api_token_id,session_user,least(job.lease_expires_at,candidate_until),ARRAY[source]);
 INSERT INTO risk.worker_attempt_contexts VALUES(context_token,job_id,token);
 PERFORM security.use_context(context_token);
 PERFORM security.use_market_context(job.catalog_id,job.context_id);
 PERFORM security.use_trading_context(job.catalog_id,job.valuation_at,day);
 PERFORM security.require_frame_inputs(job.catalog_id,job.revision_id,job.frame);
 PERFORM risk.owned_attempt(job_id,token,false,false);RETURN context_token;
END$$;

CREATE FUNCTION security.revoke_disabled_api_tokens() RETURNS trigger
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog AS $$
DECLARE row_token record; reason text;
BEGIN
 IF OLD.enabled AND NOT NEW.enabled THEN
  IF TG_TABLE_NAME='principals' THEN
   reason := 'principal_disabled';
   FOR row_token IN
    UPDATE security.api_tokens SET revoked_at=clock_timestamp(),revocation_reason=reason
     WHERE principal_id=NEW.id AND revoked_at IS NULL
     RETURNING id,tenant_id,workspace_id,principal_id,name,token_prefix
   LOOP
    INSERT INTO security.api_token_audit(tenant_id,workspace_id,token_id,principal_id,actor_id,operation_id,event,detail)
    VALUES(row_token.tenant_id,row_token.workspace_id,row_token.id,row_token.principal_id,NULL,NULL,'disabled',
     jsonb_build_object('name',row_token.name,'tokenPrefix',row_token.token_prefix,'reason',reason));
   END LOOP;
  ELSE
   reason := 'membership_disabled';
   FOR row_token IN
    UPDATE security.api_tokens SET revoked_at=clock_timestamp(),revocation_reason=reason
     WHERE (tenant_id,workspace_id,principal_id)=(NEW.tenant_id,NEW.workspace_id,NEW.principal_id) AND revoked_at IS NULL
     RETURNING id,tenant_id,workspace_id,principal_id,name,token_prefix
   LOOP
    INSERT INTO security.api_token_audit(tenant_id,workspace_id,token_id,principal_id,actor_id,operation_id,event,detail)
    VALUES(row_token.tenant_id,row_token.workspace_id,row_token.id,row_token.principal_id,NULL,NULL,'disabled',
     jsonb_build_object('name',row_token.name,'tokenPrefix',row_token.token_prefix,'reason',reason));
   END LOOP;
  END IF;
 END IF;
 RETURN NEW;
END$$;
CREATE TRIGGER revoke_disabled_api_tokens_member AFTER UPDATE OF enabled ON security.workspace_memberships
 FOR EACH ROW EXECUTE FUNCTION security.revoke_disabled_api_tokens();
CREATE TRIGGER revoke_disabled_api_tokens_principal AFTER UPDATE OF enabled ON security.principals
 FOR EACH ROW EXECUTE FUNCTION security.revoke_disabled_api_tokens();

CREATE FUNCTION security.list_api_tokens() RETURNS jsonb
LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog AS $$
DECLARE c security.request_contexts; result jsonb;
BEGIN
 IF NOT security.has_permission('ManageIdentities') OR NOT security.has_permission('ManageAccess') THEN
  RAISE EXCEPTION 'No administration access' USING ERRCODE='42501';
 END IF;
 SELECT * INTO c FROM security.request_contexts
  WHERE backend_pid=pg_backend_pid() AND transaction_id=pg_current_xact_id_if_assigned() AND runtime_login=session_user;
 IF NOT FOUND OR c.api_token_id IS NOT NULL THEN
  RAISE EXCEPTION 'No administration access' USING ERRCODE='42501';
 END IF;
 SELECT jsonb_build_object(
  'allowedScopes',to_jsonb(ARRAY['ReadMarketData','ReadTrades','RunScenario']::text[]),
  'maxLifetimeDays',366,
  'tokens',coalesce((SELECT jsonb_agg(security.api_token_description(t.id) ORDER BY t.created_at DESC,t.id)
   FROM (SELECT id,created_at FROM security.api_tokens WHERE(tenant_id,workspace_id)=(c.tenant_id,c.workspace_id)
    ORDER BY created_at DESC,id LIMIT 512) t),'[]'::jsonb),
  'audit',coalesce((SELECT jsonb_agg(jsonb_build_object(
    'id',a.id,'tokenId',a.token_id,'principalId',a.principal_id,'event',a.event,'at',a.recorded_at,
    'operationId',a.operation_id,'actor',a.actor_name,'detail',a.detail) ORDER BY a.recorded_at DESC,a.id DESC)
   FROM (SELECT x.*,m.display_name AS actor_name FROM security.api_token_audit x
    LEFT JOIN security.workspace_memberships m ON(m.tenant_id,m.workspace_id,m.principal_id)=(x.tenant_id,x.workspace_id,x.actor_id)
    WHERE(x.tenant_id,x.workspace_id)=(c.tenant_id,c.workspace_id)
    ORDER BY x.recorded_at DESC,x.id DESC LIMIT 100) a),'[]'::jsonb)
 ) INTO result;
 IF NOT security.has_permission('ManageIdentities') OR NOT security.has_permission('ManageAccess') THEN
  RAISE EXCEPTION 'Administration access expired' USING ERRCODE='42501';
 END IF;
 RETURN result;
END$$;

CREATE FUNCTION security.issue_api_token(operation uuid,target_principal uuid,token_name text,prefix text,digest text,
 requested_scopes text[],expires timestamptz) RETURNS jsonb
LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog AS $$
DECLARE
 c security.request_contexts;
 existing security.api_tokens;
 target_kind text;
 target_login_kind text;
 target_subject text;
 binding_count integer;
 cleaned_name text;
 canonical_scopes text[];
 missing_scope text;
 now_at timestamptz;
 created_id uuid;
 allowed constant text[] := ARRAY['ReadMarketData','ReadTrades','RunScenario']::text[];
 zero constant uuid := '00000000-0000-0000-0000-000000000000'::uuid;
BEGIN
 IF NOT security.has_permission('ManageIdentities') OR NOT security.has_permission('ManageAccess') THEN
  RAISE EXCEPTION 'No administration access' USING ERRCODE='42501';
 END IF;
 SELECT * INTO c FROM security.request_contexts
  WHERE backend_pid=pg_backend_pid() AND transaction_id=pg_current_xact_id_if_assigned()
   AND runtime_login=session_user AND administration;
 IF NOT FOUND OR c.market_context_id IS NOT NULL OR c.api_token_id IS NOT NULL THEN
  RAISE EXCEPTION 'Exclusive current administration context required' USING ERRCODE='42501';
 END IF;
 cleaned_name := btrim(coalesce(token_name,''));
 IF operation IS NULL OR operation=zero OR target_principal IS NULL OR target_principal=zero
  OR cleaned_name='' OR length(cleaned_name)>80 OR cleaned_name ~ '[[:cntrl:]]'
  OR prefix IS NULL OR prefix !~ '^oet_[0-9a-f]{8}$'
  OR digest IS NULL OR digest !~ '^[0-9a-f]{64}$'
  OR requested_scopes IS NULL OR coalesce(array_length(requested_scopes,1),0) NOT BETWEEN 1 AND 3
  OR expires IS NULL OR NOT isfinite(expires)
 THEN RAISE EXCEPTION 'api_token_input' USING ERRCODE='P0001'; END IF;
 IF EXISTS(SELECT 1 FROM unnest(requested_scopes) s WHERE s IS NULL OR NOT(s=ANY(allowed)))
  OR (SELECT count(*) FROM unnest(requested_scopes))<>(SELECT count(DISTINCT s) FROM unnest(requested_scopes) s)
 THEN RAISE EXCEPTION 'api_token_scope_invalid' USING ERRCODE='P0001'; END IF;
 SELECT array_agg(s ORDER BY s) INTO canonical_scopes FROM unnest(requested_scopes) s;
 SELECT * INTO existing FROM security.api_tokens
  WHERE (tenant_id,workspace_id,operation_id)=(c.tenant_id,c.workspace_id,operation);
 IF FOUND THEN
  IF existing.created_by<>c.actor_id OR existing.principal_id<>target_principal
   OR existing.name<>cleaned_name OR existing.scopes<>canonical_scopes OR existing.expires_at<>expires
  THEN RAISE EXCEPTION 'api_token_conflict' USING ERRCODE='P0001'; END IF;
  IF NOT security.has_permission('ManageIdentities') OR NOT security.has_permission('ManageAccess') THEN
   RAISE EXCEPTION 'Administration access expired during change' USING ERRCODE='42501';
  END IF;
  RETURN jsonb_build_object('replayed',true,'record',security.api_token_description(existing.id));
 END IF;
 now_at := clock_timestamp();
 IF expires<=now_at OR expires>now_at + interval '366 days' THEN
  RAISE EXCEPTION 'api_token_expiry' USING ERRCODE='P0001';
 END IF;
 SELECT p.kind INTO target_kind
 FROM security.principals p
 JOIN security.workspace_memberships m ON(m.tenant_id,m.workspace_id,m.principal_id)=(c.tenant_id,c.workspace_id,p.id)
 WHERE p.id=target_principal AND p.enabled AND m.enabled AND p.kind IN ('human','service');
 IF NOT FOUND THEN
  RAISE EXCEPTION 'api_token_principal' USING ERRCODE='P0001';
 END IF;
 target_login_kind := CASE target_kind WHEN 'human' THEN 'human_interactive' ELSE 'service_credential' END;
 SELECT count(*), min(b.subject) INTO binding_count, target_subject
 FROM security.identity_bindings b
 WHERE b.principal_id=target_principal AND b.issuer=c.identity_issuer AND b.login_kind=target_login_kind;
 IF binding_count<>1 OR target_subject IS NULL THEN
  RAISE EXCEPTION 'api_token_principal' USING ERRCODE='P0001';
 END IF;
 SELECT s INTO missing_scope FROM unnest(canonical_scopes) s
  WHERE NOT security.principal_has_permission(target_principal,c.tenant_id,c.workspace_id,s,now_at) LIMIT 1;
 IF missing_scope IS NOT NULL THEN
  RAISE EXCEPTION 'api_token_scope_unavailable' USING ERRCODE='P0001', HINT=missing_scope;
 END IF;
 IF (SELECT count(*) FROM security.api_tokens
  WHERE (tenant_id,workspace_id)=(c.tenant_id,c.workspace_id) AND revoked_at IS NULL AND expires_at>now_at) >= 256 THEN
  RAISE EXCEPTION 'api_token_limit' USING ERRCODE='P0001';
 END IF;
 created_id := gen_random_uuid();
 INSERT INTO security.api_tokens(id,tenant_id,workspace_id,principal_id,identity_issuer,identity_subject,login_kind,name,
  token_prefix,token_digest,scopes,operation_id,created_by,created_at,expires_at)
 VALUES(created_id,c.tenant_id,c.workspace_id,target_principal,c.identity_issuer,target_subject,target_login_kind,cleaned_name,
  prefix,digest,canonical_scopes,operation,c.actor_id,now_at,expires);
 INSERT INTO security.api_token_audit(tenant_id,workspace_id,token_id,principal_id,actor_id,operation_id,event,recorded_at,detail)
 VALUES(c.tenant_id,c.workspace_id,created_id,target_principal,c.actor_id,operation,'issued',now_at,
  jsonb_build_object('name',cleaned_name,'tokenPrefix',prefix,'scopes',to_jsonb(canonical_scopes),'expiresAt',expires));
 IF NOT security.has_permission('ManageIdentities') OR NOT security.has_permission('ManageAccess') THEN
  RAISE EXCEPTION 'Administration access expired during change' USING ERRCODE='42501';
 END IF;
 RETURN jsonb_build_object('replayed',false,'record',security.api_token_description(created_id));
END$$;

CREATE FUNCTION security.revoke_api_token(operation uuid,target_token uuid,reason text) RETURNS jsonb
LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path=pg_catalog AS $$
DECLARE
 c security.request_contexts;
 prior security.api_token_audit;
 token_row security.api_tokens;
 cleaned_reason text;
 now_at timestamptz;
 zero constant uuid := '00000000-0000-0000-0000-000000000000'::uuid;
BEGIN
 IF NOT security.has_permission('ManageIdentities') OR NOT security.has_permission('ManageAccess') THEN
  RAISE EXCEPTION 'No administration access' USING ERRCODE='42501';
 END IF;
 SELECT * INTO c FROM security.request_contexts
  WHERE backend_pid=pg_backend_pid() AND transaction_id=pg_current_xact_id_if_assigned()
   AND runtime_login=session_user AND administration;
 IF NOT FOUND OR c.market_context_id IS NOT NULL OR c.api_token_id IS NOT NULL THEN
  RAISE EXCEPTION 'Exclusive current administration context required' USING ERRCODE='42501';
 END IF;
 cleaned_reason := btrim(coalesce(reason,''));
 IF operation IS NULL OR operation=zero OR target_token IS NULL OR target_token=zero
  OR cleaned_reason='' OR length(cleaned_reason)>200 OR cleaned_reason ~ '[[:cntrl:]]'
 THEN RAISE EXCEPTION 'api_token_input' USING ERRCODE='P0001'; END IF;
 SELECT * INTO prior FROM security.api_token_audit
  WHERE (tenant_id,workspace_id,operation_id)=(c.tenant_id,c.workspace_id,operation) AND event='revoked';
 IF FOUND THEN
  IF prior.actor_id IS DISTINCT FROM c.actor_id OR prior.token_id<>target_token
   OR prior.detail->>'reason' IS DISTINCT FROM cleaned_reason
  THEN RAISE EXCEPTION 'api_token_conflict' USING ERRCODE='P0001'; END IF;
  IF NOT security.has_permission('ManageIdentities') OR NOT security.has_permission('ManageAccess') THEN
   RAISE EXCEPTION 'Administration access expired during change' USING ERRCODE='42501';
  END IF;
  RETURN jsonb_build_object('replayed',true,'record',security.api_token_description(target_token));
 END IF;
 SELECT * INTO token_row FROM security.api_tokens
  WHERE id=target_token AND (tenant_id,workspace_id)=(c.tenant_id,c.workspace_id) FOR UPDATE;
 IF NOT FOUND THEN
  RAISE EXCEPTION 'api_token_not_found' USING ERRCODE='P0001';
 END IF;
 now_at := clock_timestamp();
 IF token_row.revoked_at IS NULL THEN
  UPDATE security.api_tokens SET revoked_at=now_at,revoked_by=c.actor_id,revocation_reason=cleaned_reason
   WHERE id=target_token;
  INSERT INTO security.api_token_audit(tenant_id,workspace_id,token_id,principal_id,actor_id,operation_id,event,recorded_at,detail)
  VALUES(c.tenant_id,c.workspace_id,target_token,token_row.principal_id,c.actor_id,operation,'revoked',now_at,
   jsonb_build_object('name',token_row.name,'tokenPrefix',token_row.token_prefix,'reason',cleaned_reason,'alreadyRevoked',false));
 ELSE
  INSERT INTO security.api_token_audit(tenant_id,workspace_id,token_id,principal_id,actor_id,operation_id,event,recorded_at,detail)
  VALUES(c.tenant_id,c.workspace_id,target_token,token_row.principal_id,c.actor_id,operation,'revoked',now_at,
   jsonb_build_object('name',token_row.name,'tokenPrefix',token_row.token_prefix,'reason',cleaned_reason,'alreadyRevoked',true));
 END IF;
 IF NOT security.has_permission('ManageIdentities') OR NOT security.has_permission('ManageAccess') THEN
  RAISE EXCEPTION 'Administration access expired during change' USING ERRCODE='42501';
 END IF;
 RETURN jsonb_build_object('replayed',false,'record',security.api_token_description(target_token));
END$$;

DO $$ DECLARE f regprocedure; BEGIN
 FOR f IN SELECT oid::regprocedure FROM pg_proc
  WHERE pronamespace='security'::regnamespace AND proname IN(
   'api_token_description','api_token_info','issue_api_token_context','require_api_token',
   'revoke_disabled_api_tokens','list_api_tokens','issue_api_token','revoke_api_token')
 LOOP
  EXECUTE format('ALTER FUNCTION %s OWNER TO openetrm_security_owner',f);
  EXECUTE format('REVOKE ALL ON FUNCTION %s FROM PUBLIC',f);
 END LOOP;
END $$;

GRANT EXECUTE ON FUNCTION security.api_token_info(text,text,uuid,uuid) TO openetrm_authenticator;
GRANT EXECUTE ON FUNCTION security.issue_api_token_context(text,text,uuid,uuid,name,integer) TO openetrm_authenticator;
GRANT EXECUTE ON FUNCTION security.require_api_token() TO openetrm_runtime;
GRANT EXECUTE ON FUNCTION security.list_api_tokens() TO openetrm_runtime;
GRANT EXECUTE ON FUNCTION security.issue_api_token(uuid,uuid,text,text,text,text[],timestamptz) TO openetrm_runtime;
GRANT EXECUTE ON FUNCTION security.revoke_api_token(uuid,uuid,text) TO openetrm_runtime;
COMMIT;
