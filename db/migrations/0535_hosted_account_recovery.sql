-- D559: hosted local-account self-service password change, verified recovery email, and password-only reset.
-- Recovery emails are non-unique across workspace accounts so setting an address never discloses another
-- member's address. All functions stay owned by openetrm_security_owner and granted only to openetrm_authenticator
-- (except the existing workspace access_audit export granted to openetrm_runtime).
BEGIN;
SET LOCAL lock_timeout = '5s';
SET LOCAL statement_timeout = '15s';
SET LOCAL search_path = pg_catalog;
SELECT pg_advisory_xact_lock(730849524);

CREATE FUNCTION security.is_email_address(address text) RETURNS boolean
LANGUAGE sql IMMUTABLE STRICT PARALLEL SAFE SET search_path = pg_catalog AS $$
 SELECT octet_length(address) = char_length(address)
  AND char_length(address) BETWEEN 3 AND 254
  AND address ~ '^[a-z0-9.!#$%&''*+/=?^_`{|}~-]{1,64}@[a-z0-9-]+(\.[a-z0-9-]+)+$'
  AND left(split_part(address, '@', 1), 1) <> '.'
  AND right(split_part(address, '@', 1), 1) <> '.'
  AND strpos(split_part(address, '@', 1), '..') = 0
  AND char_length(split_part(address, '@', 2)) BETWEEN 3 AND 253
  AND NOT EXISTS (
   SELECT 1
   FROM unnest(string_to_array(split_part(address, '@', 2), '.')) AS label
   WHERE label !~ '^[a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?$'
  )
  AND (string_to_array(split_part(address, '@', 2), '.'))[array_length(string_to_array(split_part(address, '@', 2), '.'), 1)] ~ '^[a-z]{2,63}$';
$$;

ALTER TABLE security.hosted_accounts
 ADD COLUMN recovery_email text CHECK (recovery_email IS NULL OR security.is_email_address(recovery_email)),
 ADD COLUMN recovery_email_verified_at ref_data.instant,
 ADD CONSTRAINT hosted_accounts_recovery_email_pair CHECK ((recovery_email IS NULL) = (recovery_email_verified_at IS NULL));

CREATE INDEX hosted_accounts_recovery_email
 ON security.hosted_accounts (tenant_id, workspace_id, recovery_email)
 WHERE recovery_email IS NOT NULL;

CREATE TABLE security.hosted_email_verifications (
 token_digest text PRIMARY KEY CHECK (token_digest ~ '^[0-9a-f]{64}$'),
 principal_id uuid NOT NULL REFERENCES security.hosted_accounts(principal_id),
 email text NOT NULL CHECK (security.is_email_address(email)),
 operation_id uuid NOT NULL CHECK (operation_id <> '00000000-0000-0000-0000-000000000000'::uuid),
 request_digest text NOT NULL CHECK (request_digest ~ '^[0-9a-f]{64}$'),
 delivery_state text NOT NULL DEFAULT 'sending' CHECK (delivery_state IN ('sending', 'sent', 'failed')),
 error_code text CHECK (error_code IS NULL OR error_code ~ '^[a-z0-9_]{1,48}$'),
 created_at ref_data.instant NOT NULL DEFAULT clock_timestamp(),
 expires_at ref_data.instant NOT NULL,
 consumed_at ref_data.instant,
 revoked_at ref_data.instant,
 UNIQUE (principal_id, operation_id),
 CHECK (created_at < expires_at),
 CHECK ((delivery_state = 'failed') = (error_code IS NOT NULL)),
 CHECK (consumed_at IS NULL OR revoked_at IS NULL)
);
CREATE INDEX hosted_email_verifications_account
 ON security.hosted_email_verifications (principal_id, created_at DESC);

CREATE TABLE security.hosted_account_commands (
 principal_id uuid NOT NULL REFERENCES security.hosted_accounts(principal_id),
 operation_id uuid NOT NULL CHECK (operation_id <> '00000000-0000-0000-0000-000000000000'::uuid),
 action text NOT NULL CHECK (action IN ('password_change', 'recovery_email_remove')),
 request_digest text NOT NULL CHECK (request_digest ~ '^[0-9a-f]{64}$'),
 response jsonb NOT NULL CHECK (jsonb_typeof(response) = 'object'),
 recorded_at ref_data.instant NOT NULL DEFAULT clock_timestamp(),
 PRIMARY KEY (principal_id, operation_id)
);

DO $$ DECLARE t text; BEGIN
 FOREACH t IN ARRAY ARRAY['hosted_email_verifications', 'hosted_account_commands'] LOOP
  EXECUTE format('ALTER TABLE security.%I OWNER TO openetrm_security_owner', t);
  EXECUTE format('ALTER TABLE security.%I ENABLE ROW LEVEL SECURITY', t);
  EXECUTE format('ALTER TABLE security.%I FORCE ROW LEVEL SECURITY', t);
  EXECUTE format('CREATE POLICY owner_access ON security.%I TO openetrm_security_owner USING (true) WITH CHECK (true)', t);
 END LOOP;
END $$;
CREATE TRIGGER immutable BEFORE UPDATE OR DELETE ON security.hosted_account_commands
 FOR EACH ROW EXECUTE FUNCTION market_data.guard_knowledge_receipt();

ALTER TABLE security.hosted_invitations
 ADD COLUMN created_at ref_data.instant NOT NULL DEFAULT clock_timestamp(),
 ADD COLUMN channel text NOT NULL DEFAULT 'operator' CHECK (channel IN ('operator', 'self_service'));

CREATE INDEX hosted_invitations_account_purpose_created
 ON security.hosted_invitations (principal_id, purpose, created_at DESC);

ALTER TABLE security.hosted_auth_audit
 DROP CONSTRAINT hosted_auth_audit_event_check,
 ADD CONSTRAINT hosted_auth_audit_event_check CHECK (
  event IN (
   'claim', 'reset', 'login', 'logout', 'disabled',
   'password_change',
   'recovery_email_requested', 'recovery_email_verified', 'recovery_email_removed',
   'password_reset_requested'
  )
 );

CREATE OR REPLACE FUNCTION security.access_audit(zone text, from_day date, to_day date, after_at timestamptz, after_source text, after_entry text, page_size integer)
RETURNS jsonb LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path = pg_catalog SET TimeZone = 'UTC' AS $$
DECLARE c security.request_contexts; result jsonb; from_at timestamptz; until_at timestamptz;
BEGIN
 IF NOT security.has_permission('ManageIdentities') OR NOT security.has_permission('ManageAccess') THEN
  RAISE EXCEPTION 'No administration access' USING ERRCODE = '42501';
 END IF;
 IF zone IS NULL OR zone IN ('localtime', 'posixrules', 'Factory') OR starts_with(zone, 'posix/') OR starts_with(zone, 'right/')
  OR NOT EXISTS (SELECT 1 FROM pg_timezone_names z WHERE z.name = zone) THEN RAISE EXCEPTION 'access_log_zone'; END IF;
 IF from_day IS NULL OR to_day IS NULL OR NOT isfinite(from_day) OR NOT isfinite(to_day) OR from_day >= to_day OR to_day - from_day > 366 THEN
  RAISE EXCEPTION 'access_log_range';
 END IF;
 IF page_size IS NULL OR page_size NOT BETWEEN 1 AND 1000
  OR (after_at IS NULL) <> (after_source IS NULL) OR (after_at IS NULL) <> (after_entry IS NULL)
  OR after_source NOT IN ('access_change', 'log_read', 'sign_in') THEN
  RAISE EXCEPTION 'access_log_cursor';
 END IF;
 PERFORM set_config('TimeZone', zone, true);
 from_at := least(from_day::timestamptz, (from_day::timestamp - interval '1 microsecond')::timestamptz + interval '1 microsecond');
 until_at := least(to_day::timestamptz, (to_day::timestamp - interval '1 microsecond')::timestamptz + interval '1 microsecond');
 PERFORM set_config('TimeZone', 'UTC', true);
 SELECT * INTO c FROM security.request_contexts WHERE backend_pid = pg_backend_pid() AND transaction_id = pg_current_xact_id_if_assigned() AND runtime_login = session_user;
 IF after_at IS NULL THEN
  INSERT INTO security.access_log_reads(tenant_id, workspace_id, actor_id, read_at, zone, from_day, to_day)
  VALUES (c.tenant_id, c.workspace_id, c.actor_id, clock_timestamp(), zone, from_day, to_day);
 END IF;
 WITH entries AS (
  SELECT h.at, 'sign_in'::text source, lpad(h.id::text, 20, '0') entry, h.event action, h.accepted,
   m.display_name person, m.login_handle login,
   CASE WHEN h.event IN ('disabled', 'password_reset_requested') THEN NULL ELSE m.display_name END actor,
   NULL::jsonb before_state, NULL::jsonb after_state, NULL::jsonb period
  FROM security.hosted_auth_audit h
  JOIN security.hosted_accounts ha ON ha.principal_id = h.principal_id AND (ha.tenant_id, ha.workspace_id) = (c.tenant_id, c.workspace_id)
  JOIN security.workspace_memberships m ON (m.tenant_id, m.workspace_id, m.principal_id) = (ha.tenant_id, ha.workspace_id, ha.principal_id)
  WHERE h.at >= from_at AND h.at < until_at
  UNION ALL
  SELECT a.recorded_at, 'access_change', a.operation_id::text, a.request->>'action', true,
   t.display_name, t.login_handle, actor.display_name, a.before_state, a.after_state, NULL
  FROM security.administration_audit a
  JOIN security.workspace_memberships t ON (t.tenant_id, t.workspace_id, t.principal_id) = (a.tenant_id, a.workspace_id, a.target_id)
  JOIN security.workspace_memberships actor ON (actor.tenant_id, actor.workspace_id, actor.principal_id) = (a.tenant_id, a.workspace_id, a.actor_id)
  WHERE (a.tenant_id, a.workspace_id) = (c.tenant_id, c.workspace_id) AND a.recorded_at >= from_at AND a.recorded_at < until_at
  UNION ALL
  SELECT r.read_at, 'log_read', lpad(r.id::text, 20, '0'), 'read', true, m.display_name, m.login_handle, m.display_name, NULL, NULL,
   jsonb_build_object('zone', r.zone, 'from', r.from_day, 'to', r.to_day)
  FROM security.access_log_reads r JOIN security.workspace_memberships m ON (m.tenant_id, m.workspace_id, m.principal_id) = (r.tenant_id, r.workspace_id, r.actor_id)
  WHERE (r.tenant_id, r.workspace_id) = (c.tenant_id, c.workspace_id) AND r.read_at >= from_at AND r.read_at < until_at
 ), page AS (
  SELECT * FROM entries e WHERE after_at IS NULL OR (e.at, e.source, e.entry) > (after_at, after_source, after_entry)
  ORDER BY e.at, e.source, e.entry LIMIT page_size + 1
 ), numbered AS (SELECT p.*, row_number() OVER (ORDER BY p.at, p.source, p.entry) ordinal FROM page p)
 SELECT jsonb_build_object('zone', zone, 'from', from_day, 'to', to_day, 'utcFrom', from_at, 'utcTo', until_at,
  'entries', coalesce(jsonb_agg(jsonb_build_object('at', n.at, 'source', n.source, 'entry', n.entry, 'action', n.action, 'accepted', n.accepted,
   'person', n.person, 'login', n.login, 'actor', n.actor, 'before', n.before_state, 'after', n.after_state, 'period', n.period) ORDER BY n.ordinal)
   FILTER (WHERE n.ordinal <= page_size), '[]'::jsonb),
  'next', (SELECT jsonb_build_object('at', l.at, 'source', l.source, 'entry', l.entry) FROM numbered l WHERE l.ordinal = page_size
   AND EXISTS (SELECT 1 FROM numbered x WHERE x.ordinal > page_size)))
 INTO result FROM numbered n;
 IF NOT security.has_permission('ManageIdentities') OR NOT security.has_permission('ManageAccess') THEN
  RAISE EXCEPTION 'Administration access expired' USING ERRCODE = '42501';
 END IF;
 RETURN result;
END $$;

-- Expose invitation purpose and channel so /auth/claim rejects reset tokens and /auth/reset rejects claim tokens.
CREATE OR REPLACE FUNCTION security.invitation_access_policy(digest text) RETURNS jsonb
LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path = pg_catalog AS $$
DECLARE inv security.hosted_invitations; account security.hosted_accounts;
BEGIN
 SELECT i.* INTO inv FROM security.hosted_invitations i
 WHERE i.token_digest = digest AND i.consumed_at IS NULL AND i.revoked_at IS NULL AND i.expires_at > clock_timestamp();
 IF inv.token_digest IS NULL THEN RETURN NULL; END IF;
 SELECT a.* INTO account FROM security.hosted_accounts a
 WHERE a.principal_id = inv.principal_id AND security.hosted_account_active(a.principal_id);
 IF account.principal_id IS NULL THEN RETURN NULL; END IF;
 RETURN security.hosted_access_policy(account.tenant_id, account.workspace_id)
  || jsonb_build_object('tenantId', account.tenant_id, 'workspaceId', account.workspace_id, 'purpose', inv.purpose, 'channel', inv.channel);
END $$;

-- Self-service reset tokens must never enter claim_hosted_invitation (which updates display_name).
CREATE OR REPLACE FUNCTION security.claim_hosted_invitation(digest text, desired_login text, display_name text, hash text, password_length integer, expected_policy uuid) RETURNS uuid
LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path = pg_catalog AS $$
DECLARE policy jsonb;
BEGIN
 PERFORM 1 FROM security.epoch WHERE id = true FOR UPDATE;
 policy := security.invitation_access_policy(digest);
 IF policy IS NULL OR policy->>'channel' = 'self_service' OR expected_policy IS NULL
  OR (policy->>'revisionId')::uuid <> expected_policy OR password_length IS NULL
  OR password_length NOT BETWEEN (policy->'values'->>'passwordMinimum')::integer AND 1024
 THEN RETURN NULL; END IF;
 RETURN security.claim_hosted_invitation_unchecked(digest, desired_login, display_name, hash);
END $$;

CREATE FUNCTION security.hosted_account_security(session_digest text, expected_issuer text, tenant uuid, workspace uuid) RETURNS jsonb
LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path = pg_catalog SET TimeZone = 'UTC' AS $$
DECLARE account security.hosted_accounts; policy jsonb; pending record;
BEGIN
 SELECT a.* INTO account
 FROM security.hosted_session_info(session_digest) s
 JOIN security.hosted_accounts a ON a.principal_id = s.principal_id
 WHERE a.issuer = expected_issuer AND a.tenant_id = tenant AND a.workspace_id = workspace;
 IF account.principal_id IS NULL THEN RETURN NULL; END IF;
 policy := security.hosted_access_policy(account.tenant_id, account.workspace_id);
 SELECT v.email, v.expires_at INTO pending
 FROM security.hosted_email_verifications v
 WHERE v.principal_id = account.principal_id
  AND v.consumed_at IS NULL
  AND v.revoked_at IS NULL
  AND v.expires_at > clock_timestamp()
 ORDER BY v.created_at DESC
 LIMIT 1;
 RETURN jsonb_build_object(
  'principalId', account.principal_id,
  'login', account.login,
  'passwordMinimum', (policy->'values'->>'passwordMinimum')::integer,
  'recoveryEmail', account.recovery_email,
  'recoveryEmailVerifiedAt', account.recovery_email_verified_at,
  'pendingRecoveryEmail', CASE WHEN pending.email IS NOT NULL THEN pending.email END,
  'pendingExpiresAt', CASE WHEN pending.expires_at IS NOT NULL THEN pending.expires_at END
 );
END $$;

CREATE FUNCTION security.hosted_session_credentials(session_digest text, expected_issuer text, tenant uuid, workspace uuid, operation_id uuid DEFAULT NULL) RETURNS jsonb
LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path = pg_catalog SET TimeZone = 'UTC' AS $$
DECLARE account security.hosted_accounts; policy jsonb; prev security.hosted_account_commands;
BEGIN
 SELECT a.* INTO account
 FROM security.hosted_session_info(session_digest) s
 JOIN security.hosted_accounts a ON a.principal_id = s.principal_id
 WHERE a.issuer = expected_issuer AND a.tenant_id = tenant AND a.workspace_id = workspace;
 IF account.principal_id IS NULL OR account.password_hash IS NULL THEN RETURN NULL; END IF;
 policy := security.hosted_access_policy(account.tenant_id, account.workspace_id);
 IF operation_id IS NOT NULL THEN
  SELECT * INTO prev FROM security.hosted_account_commands c
  WHERE c.principal_id = account.principal_id AND c.operation_id = hosted_session_credentials.operation_id;
 END IF;
 RETURN jsonb_build_object(
  'principalId', account.principal_id,
  'credentialVersion', account.credential_version,
  'passwordHash', account.password_hash,
  'policyRevisionId', (policy->>'revisionId')::uuid,
  'passwordMinimum', (policy->'values'->>'passwordMinimum')::integer,
  'existingCommand', CASE WHEN prev.operation_id IS NOT NULL THEN jsonb_build_object(
   'action', prev.action,
   'requestDigest', prev.request_digest,
   'response', prev.response
  ) END
 );
END $$;

CREATE FUNCTION security.change_hosted_password(
 session_digest text, expected_issuer text, tenant uuid, workspace uuid,
 operation_id uuid, request_digest text,
 expected_version bigint, expected_hash text,
 new_hash text, password_length integer, expected_policy uuid
) RETURNS jsonb
LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path = pg_catalog SET TimeZone = 'UTC' AS $$
DECLARE
 target_principal uuid;
 sess security.hosted_sessions;
 account security.hosted_accounts;
 prev_cmd security.hosted_account_commands;
 policy jsonb;
 n ref_data.instant;
 next_version bigint;
 revoked_digests jsonb;
 revoked_count integer;
 resp jsonb;
BEGIN
 PERFORM 1 FROM security.epoch WHERE id = true FOR UPDATE;
 IF session_digest IS NULL OR session_digest !~ '^[0-9a-f]{64}$'
  OR operation_id IS NULL OR operation_id = '00000000-0000-0000-0000-000000000000'::uuid
  OR request_digest IS NULL OR request_digest !~ '^[0-9a-f]{64}$'
  OR new_hash IS NULL OR length(new_hash) NOT BETWEEN 1 AND 2048
  OR password_length IS NULL OR password_length NOT BETWEEN 1 AND 1024
  OR expected_policy IS NULL
 THEN RAISE EXCEPTION 'account_input' USING ERRCODE = '22023'; END IF;

 SELECT s.principal_id INTO target_principal FROM security.hosted_sessions s WHERE s.token_digest = session_digest;
 IF NOT FOUND THEN RAISE EXCEPTION 'account_session_unavailable' USING ERRCODE = '42501'; END IF;

 SELECT * INTO account FROM security.hosted_accounts a WHERE a.principal_id = target_principal FOR UPDATE;
 IF NOT FOUND OR NOT security.hosted_account_active(account.principal_id)
  OR account.issuer IS DISTINCT FROM expected_issuer
  OR account.tenant_id IS DISTINCT FROM tenant
  OR account.workspace_id IS DISTINCT FROM workspace
  OR account.password_hash IS NULL
 THEN RAISE EXCEPTION 'account_session_unavailable' USING ERRCODE = '42501'; END IF;

 SELECT * INTO sess FROM security.hosted_sessions s
 WHERE s.token_digest = session_digest AND s.principal_id = account.principal_id
  AND s.revoked_at IS NULL AND s.expires_at > clock_timestamp()
  AND s.credential_version = account.credential_version FOR UPDATE;
 IF NOT FOUND THEN RAISE EXCEPTION 'account_session_unavailable' USING ERRCODE = '42501'; END IF;

 SELECT * INTO prev_cmd FROM security.hosted_account_commands c
 WHERE c.principal_id = account.principal_id AND c.operation_id = change_hosted_password.operation_id;
 IF FOUND THEN
  IF prev_cmd.action <> 'password_change' OR prev_cmd.request_digest <> change_hosted_password.request_digest THEN
   RAISE EXCEPTION 'account_command_conflict' USING ERRCODE = '40001';
  END IF;
  RETURN jsonb_build_object('replayed', true, 'response', prev_cmd.response, 'revokedDigests', '[]'::jsonb);
 END IF;
 IF EXISTS (SELECT 1 FROM security.hosted_email_verifications v WHERE v.principal_id = account.principal_id AND v.operation_id = change_hosted_password.operation_id) THEN
  RAISE EXCEPTION 'account_command_conflict' USING ERRCODE = '40001';
 END IF;

 IF account.credential_version <> expected_version OR account.password_hash IS DISTINCT FROM expected_hash THEN
  RAISE EXCEPTION 'account_credential_changed' USING ERRCODE = '40001';
 END IF;

 policy := security.hosted_access_policy(account.tenant_id, account.workspace_id);
 IF (policy->>'revisionId')::uuid <> expected_policy
  OR password_length < (policy->'values'->>'passwordMinimum')::integer
 THEN RAISE EXCEPTION 'account_policy_changed' USING ERRCODE = '40001'; END IF;

 n := clock_timestamp();
 next_version := account.credential_version + 1;
 UPDATE security.hosted_accounts
 SET password_hash = new_hash, credential_version = next_version, failed_attempts = 0, locked_until = NULL
 WHERE principal_id = account.principal_id;

 UPDATE security.hosted_sessions
 SET credential_version = next_version
 WHERE token_digest = session_digest;

 WITH revoked AS (
  UPDATE security.hosted_sessions
  SET revoked_at = n
  WHERE principal_id = account.principal_id AND token_digest <> session_digest AND revoked_at IS NULL
  RETURNING token_digest
 )
 SELECT coalesce(jsonb_agg(token_digest), '[]'::jsonb), count(*)::integer
 INTO revoked_digests, revoked_count
 FROM revoked;

 UPDATE security.hosted_invitations
 SET revoked_at = n
 WHERE principal_id = account.principal_id AND purpose = 'reset' AND consumed_at IS NULL AND revoked_at IS NULL;

 UPDATE security.hosted_email_verifications
 SET revoked_at = n
 WHERE principal_id = account.principal_id AND consumed_at IS NULL AND revoked_at IS NULL;

 INSERT INTO security.hosted_auth_audit(principal_id, event, accepted)
 VALUES (account.principal_id, 'password_change', true);

 resp := jsonb_build_object('changed', true, 'changedAt', n, 'revokedOtherSessions', revoked_count);
 INSERT INTO security.hosted_account_commands(principal_id, operation_id, action, request_digest, response, recorded_at)
 VALUES (account.principal_id, operation_id, 'password_change', request_digest, resp, n);

 RETURN jsonb_build_object('replayed', false, 'response', resp, 'revokedDigests', revoked_digests);
END $$;

CREATE FUNCTION security.admit_hosted_recovery_email(
 session_digest text, expected_issuer text, tenant uuid, workspace uuid,
 operation_id uuid, request_digest text, desired_email text, token_digest text
) RETURNS jsonb
LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path = pg_catalog SET TimeZone = 'UTC' AS $$
DECLARE
 target_principal uuid;
 sess security.hosted_sessions;
 account security.hosted_accounts;
 prev security.hosted_email_verifications;
 n ref_data.instant;
 hourly_count integer;
 same_recent boolean;
BEGIN
 PERFORM 1 FROM security.epoch WHERE id = true FOR SHARE;
 IF session_digest IS NULL OR session_digest !~ '^[0-9a-f]{64}$'
  OR operation_id IS NULL OR operation_id = '00000000-0000-0000-0000-000000000000'::uuid
  OR request_digest IS NULL OR request_digest !~ '^[0-9a-f]{64}$'
  OR token_digest IS NULL OR token_digest !~ '^[0-9a-f]{64}$'
  OR desired_email IS NULL OR NOT security.is_email_address(desired_email)
 THEN RAISE EXCEPTION 'account_input' USING ERRCODE = '22023'; END IF;

 SELECT s.principal_id INTO target_principal FROM security.hosted_sessions s WHERE s.token_digest = session_digest;
 IF NOT FOUND THEN RAISE EXCEPTION 'account_session_unavailable' USING ERRCODE = '42501'; END IF;

 SELECT * INTO account FROM security.hosted_accounts a WHERE a.principal_id = target_principal FOR UPDATE;
 IF NOT FOUND OR NOT security.hosted_account_active(account.principal_id)
  OR account.issuer IS DISTINCT FROM expected_issuer
  OR account.tenant_id IS DISTINCT FROM tenant
  OR account.workspace_id IS DISTINCT FROM workspace
  OR account.password_hash IS NULL
 THEN RAISE EXCEPTION 'account_session_unavailable' USING ERRCODE = '42501'; END IF;

 SELECT * INTO sess FROM security.hosted_sessions s
 WHERE s.token_digest = session_digest AND s.principal_id = account.principal_id
  AND s.revoked_at IS NULL AND s.expires_at > clock_timestamp()
  AND s.credential_version = account.credential_version;
 IF NOT FOUND THEN RAISE EXCEPTION 'account_session_unavailable' USING ERRCODE = '42501'; END IF;

 IF EXISTS (SELECT 1 FROM security.hosted_account_commands c WHERE c.principal_id = account.principal_id AND c.operation_id = admit_hosted_recovery_email.operation_id) THEN
  RAISE EXCEPTION 'account_command_conflict' USING ERRCODE = '40001';
 END IF;

 SELECT * INTO prev FROM security.hosted_email_verifications v
 WHERE v.principal_id = account.principal_id AND v.operation_id = admit_hosted_recovery_email.operation_id;
 IF FOUND THEN
  IF prev.request_digest <> admit_hosted_recovery_email.request_digest OR prev.email <> desired_email THEN
   RAISE EXCEPTION 'account_command_conflict' USING ERRCODE = '40001';
  END IF;
  RETURN jsonb_build_object(
   'replayed', true, 'shouldSend', false, 'email', prev.email,
   'deliveryState', prev.delivery_state, 'errorCode', prev.error_code,
   'expiresAt', prev.expires_at, 'login', account.login
  );
 END IF;

 IF account.recovery_email IS NOT DISTINCT FROM desired_email THEN
  RAISE EXCEPTION 'account_email_unchanged' USING ERRCODE = '22023';
 END IF;

 n := clock_timestamp();
 SELECT
  count(*) FILTER (WHERE v.created_at > n - interval '1 hour')::integer,
  coalesce(bool_or(v.email = desired_email AND v.created_at > n - interval '60 seconds'), false)
 INTO hourly_count, same_recent
 FROM security.hosted_email_verifications v
 WHERE v.principal_id = account.principal_id AND v.created_at > n - interval '1 hour';

 IF same_recent OR hourly_count >= 3 THEN
  INSERT INTO security.hosted_auth_audit(principal_id, event, accepted)
  VALUES (account.principal_id, 'recovery_email_requested', false);
  RETURN jsonb_build_object('rateLimited', true, 'shouldSend', false);
 END IF;

 UPDATE security.hosted_email_verifications
 SET revoked_at = n
 WHERE principal_id = account.principal_id AND consumed_at IS NULL AND revoked_at IS NULL;

 INSERT INTO security.hosted_email_verifications(
  token_digest, principal_id, email, operation_id, request_digest, delivery_state, created_at, expires_at
 ) VALUES (
  token_digest, account.principal_id, desired_email, operation_id, request_digest, 'sending', n, n + interval '30 minutes'
 );

 INSERT INTO security.hosted_auth_audit(principal_id, event, accepted)
 VALUES (account.principal_id, 'recovery_email_requested', true);

 RETURN jsonb_build_object(
  'replayed', false, 'shouldSend', true, 'email', desired_email,
  'deliveryState', 'sending', 'errorCode', NULL,
  'expiresAt', n + interval '30 minutes', 'login', account.login
 );
END $$;

CREATE FUNCTION security.complete_hosted_email_verification_delivery(token_digest text, succeeded boolean, error_code text DEFAULT NULL, revoke_token boolean DEFAULT false) RETURNS void
LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path = pg_catalog AS $$
BEGIN
 IF token_digest IS NULL OR token_digest !~ '^[0-9a-f]{64}$' THEN RETURN; END IF;
 IF succeeded IS TRUE THEN
  UPDATE security.hosted_email_verifications
  SET delivery_state = 'sent', error_code = NULL
  WHERE security.hosted_email_verifications.token_digest = complete_hosted_email_verification_delivery.token_digest
   AND delivery_state = 'sending';
 ELSE
  UPDATE security.hosted_email_verifications
  SET delivery_state = 'failed',
   error_code = CASE WHEN complete_hosted_email_verification_delivery.error_code ~ '^[a-z0-9_]{1,48}$'
    THEN complete_hosted_email_verification_delivery.error_code ELSE 'mail_unavailable' END,
   revoked_at = CASE WHEN revoke_token IS TRUE AND consumed_at IS NULL AND revoked_at IS NULL
    THEN clock_timestamp() ELSE revoked_at END
  WHERE security.hosted_email_verifications.token_digest = complete_hosted_email_verification_delivery.token_digest
   AND delivery_state = 'sending';
 END IF;
END $$;

CREATE FUNCTION security.verify_hosted_recovery_email(token_digest text, expected_issuer text, tenant uuid, workspace uuid) RETURNS uuid
LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path = pg_catalog AS $$
DECLARE target_principal uuid; v security.hosted_email_verifications; account security.hosted_accounts; n ref_data.instant;
BEGIN
 PERFORM 1 FROM security.epoch WHERE id = true FOR SHARE;
 IF token_digest IS NULL OR token_digest !~ '^[0-9a-f]{64}$' THEN
  INSERT INTO security.hosted_auth_audit(event, accepted) VALUES ('recovery_email_verified', false);
  RETURN NULL;
 END IF;

 SELECT e.principal_id INTO target_principal FROM security.hosted_email_verifications e
 WHERE e.token_digest = verify_hosted_recovery_email.token_digest;
 IF NOT FOUND THEN
  INSERT INTO security.hosted_auth_audit(event, accepted) VALUES ('recovery_email_verified', false);
  RETURN NULL;
 END IF;

 SELECT * INTO account FROM security.hosted_accounts a WHERE a.principal_id = target_principal FOR UPDATE;
 IF NOT FOUND OR NOT security.hosted_account_active(account.principal_id)
  OR account.password_hash IS NULL
  OR account.issuer IS DISTINCT FROM expected_issuer
  OR account.tenant_id IS DISTINCT FROM tenant
  OR account.workspace_id IS DISTINCT FROM workspace
 THEN
  INSERT INTO security.hosted_auth_audit(principal_id, event, accepted) VALUES (target_principal, 'recovery_email_verified', false);
  RETURN NULL;
 END IF;

 SELECT * INTO v FROM security.hosted_email_verifications e
 WHERE e.token_digest = verify_hosted_recovery_email.token_digest FOR UPDATE;
 IF NOT FOUND OR v.consumed_at IS NOT NULL OR v.revoked_at IS NOT NULL OR v.expires_at <= clock_timestamp() THEN
  INSERT INTO security.hosted_auth_audit(principal_id, event, accepted)
  VALUES (account.principal_id, 'recovery_email_verified', false);
  RETURN NULL;
 END IF;

 n := clock_timestamp();
 UPDATE security.hosted_accounts
 SET recovery_email = v.email, recovery_email_verified_at = n
 WHERE principal_id = account.principal_id;

 UPDATE security.hosted_email_verifications
 SET consumed_at = n
 WHERE security.hosted_email_verifications.token_digest = v.token_digest;

 UPDATE security.hosted_email_verifications
 SET revoked_at = n
 WHERE principal_id = account.principal_id
  AND security.hosted_email_verifications.token_digest <> v.token_digest
  AND consumed_at IS NULL AND revoked_at IS NULL;

 INSERT INTO security.hosted_auth_audit(principal_id, event, accepted)
 VALUES (account.principal_id, 'recovery_email_verified', true);

 RETURN account.principal_id;
END $$;

CREATE FUNCTION security.remove_hosted_recovery_email(
 session_digest text, expected_issuer text, tenant uuid, workspace uuid,
 operation_id uuid, request_digest text
) RETURNS jsonb
LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path = pg_catalog SET TimeZone = 'UTC' AS $$
DECLARE
 target_principal uuid;
 sess security.hosted_sessions;
 account security.hosted_accounts;
 prev_cmd security.hosted_account_commands;
 n ref_data.instant;
 had_email boolean;
 resp jsonb;
BEGIN
 PERFORM 1 FROM security.epoch WHERE id = true FOR SHARE;
 IF session_digest IS NULL OR session_digest !~ '^[0-9a-f]{64}$'
  OR operation_id IS NULL OR operation_id = '00000000-0000-0000-0000-000000000000'::uuid
  OR request_digest IS NULL OR request_digest !~ '^[0-9a-f]{64}$'
 THEN RAISE EXCEPTION 'account_input' USING ERRCODE = '22023'; END IF;

 SELECT s.principal_id INTO target_principal FROM security.hosted_sessions s WHERE s.token_digest = session_digest;
 IF NOT FOUND THEN RAISE EXCEPTION 'account_session_unavailable' USING ERRCODE = '42501'; END IF;

 SELECT * INTO account FROM security.hosted_accounts a WHERE a.principal_id = target_principal FOR UPDATE;
 IF NOT FOUND OR NOT security.hosted_account_active(account.principal_id)
  OR account.issuer IS DISTINCT FROM expected_issuer
  OR account.tenant_id IS DISTINCT FROM tenant
  OR account.workspace_id IS DISTINCT FROM workspace
  OR account.password_hash IS NULL
 THEN RAISE EXCEPTION 'account_session_unavailable' USING ERRCODE = '42501'; END IF;

 SELECT * INTO sess FROM security.hosted_sessions s
 WHERE s.token_digest = session_digest AND s.principal_id = account.principal_id
  AND s.revoked_at IS NULL AND s.expires_at > clock_timestamp()
  AND s.credential_version = account.credential_version;
 IF NOT FOUND THEN RAISE EXCEPTION 'account_session_unavailable' USING ERRCODE = '42501'; END IF;

 SELECT * INTO prev_cmd FROM security.hosted_account_commands c
 WHERE c.principal_id = account.principal_id AND c.operation_id = remove_hosted_recovery_email.operation_id;
 IF FOUND THEN
  IF prev_cmd.action <> 'recovery_email_remove' OR prev_cmd.request_digest <> remove_hosted_recovery_email.request_digest THEN
   RAISE EXCEPTION 'account_command_conflict' USING ERRCODE = '40001';
  END IF;
  RETURN jsonb_build_object('replayed', true, 'response', prev_cmd.response);
 END IF;
 IF EXISTS (SELECT 1 FROM security.hosted_email_verifications v WHERE v.principal_id = account.principal_id AND v.operation_id = remove_hosted_recovery_email.operation_id) THEN
  RAISE EXCEPTION 'account_command_conflict' USING ERRCODE = '40001';
 END IF;

 n := clock_timestamp();
 had_email := account.recovery_email IS NOT NULL;
 UPDATE security.hosted_accounts
 SET recovery_email = NULL, recovery_email_verified_at = NULL
 WHERE principal_id = account.principal_id;

 UPDATE security.hosted_email_verifications
 SET revoked_at = n
 WHERE principal_id = account.principal_id AND consumed_at IS NULL AND revoked_at IS NULL;

 UPDATE security.hosted_invitations
 SET revoked_at = n
 WHERE principal_id = account.principal_id AND purpose = 'reset' AND channel = 'self_service' AND consumed_at IS NULL AND revoked_at IS NULL;

 INSERT INTO security.hosted_auth_audit(principal_id, event, accepted)
 VALUES (account.principal_id, 'recovery_email_removed', true);

 resp := jsonb_build_object('removed', true, 'removedAt', n, 'hadRecoveryEmail', had_email);
 INSERT INTO security.hosted_account_commands(principal_id, operation_id, action, request_digest, response, recorded_at)
 VALUES (account.principal_id, operation_id, 'recovery_email_remove', request_digest, resp, n);

 RETURN jsonb_build_object('replayed', false, 'response', resp);
END $$;

CREATE FUNCTION security.request_hosted_password_reset(
 identifier text, expected_issuer text, tenant uuid, workspace uuid, token_digests text[]
) RETURNS jsonb
LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path = pg_catalog SET TimeZone = 'UTC' AS $$
DECLARE
 acc security.hosted_accounts;
 policy security.operating_policy_versions;
 n ref_data.instant;
 recent_cooldown boolean;
 hourly_count integer;
 deliveries jsonb := '[]'::jsonb;
 idx integer := 1;
 norm text;
 is_login boolean;
 is_email boolean;
BEGIN
 PERFORM 1 FROM security.epoch WHERE id = true FOR SHARE;
 IF token_digests IS NULL OR array_length(token_digests, 1) <> 5
  OR EXISTS (SELECT 1 FROM unnest(token_digests) d WHERE d IS NULL OR d !~ '^[0-9a-f]{64}$')
  OR (SELECT count(DISTINCT d) FROM unnest(token_digests) d) <> 5
 THEN RAISE EXCEPTION 'account_input' USING ERRCODE = '22023'; END IF;

 IF identifier IS NULL THEN RETURN '[]'::jsonb; END IF;
 norm := lower(btrim(identifier));
 is_login := norm ~ '^[a-z][a-z0-9_]{0,47}$';
 is_email := NOT is_login AND security.is_email_address(norm);
 IF NOT is_login AND NOT is_email THEN RETURN '[]'::jsonb; END IF;

 n := clock_timestamp();
 FOR acc IN
  SELECT a.*
  FROM security.hosted_accounts a
  WHERE a.issuer = expected_issuer
   AND a.tenant_id = tenant
   AND a.workspace_id = workspace
   AND a.password_hash IS NOT NULL
   AND a.login IS NOT NULL
   AND a.recovery_email IS NOT NULL
   AND security.hosted_account_active(a.principal_id)
   AND ((is_login AND a.login = norm) OR (is_email AND a.recovery_email = norm))
  ORDER BY a.principal_id
  LIMIT 5
  FOR UPDATE OF a
 LOOP
  SELECT
   coalesce(bool_or(i.created_at > n - interval '2 minutes'), false),
   count(*) FILTER (WHERE i.created_at > n - interval '1 hour')::integer
  INTO recent_cooldown, hourly_count
  FROM security.hosted_invitations i
  WHERE i.principal_id = acc.principal_id
   AND i.purpose = 'reset'
   AND i.channel = 'self_service'
   AND i.created_at > n - interval '1 hour';

  IF recent_cooldown OR hourly_count >= 3 THEN
   INSERT INTO security.hosted_auth_audit(principal_id, event, accepted)
   VALUES (acc.principal_id, 'password_reset_requested', false);
   CONTINUE;
  END IF;

  policy := security.operating_policy_current(acc.tenant_id, acc.workspace_id, 'access');

  UPDATE security.hosted_invitations
  SET revoked_at = n
  WHERE principal_id = acc.principal_id
   AND purpose = 'reset'
   AND channel = 'self_service'
   AND consumed_at IS NULL
   AND revoked_at IS NULL;

  INSERT INTO security.hosted_invitations(token_digest, principal_id, purpose, expires_at, consumed_at, revoked_at, created_at, channel)
  VALUES (token_digests[idx], acc.principal_id, 'reset', n + interval '30 minutes', NULL, NULL, n, 'self_service');

  INSERT INTO security.hosted_invitation_policy_pins(token_digest, tenant_id, workspace_id, kind, revision_id, created_at)
  VALUES (token_digests[idx], acc.tenant_id, acc.workspace_id, 'access', policy.revision_id, n);

  INSERT INTO security.hosted_auth_audit(principal_id, event, accepted)
  VALUES (acc.principal_id, 'password_reset_requested', true);

  deliveries := deliveries || jsonb_build_array(jsonb_build_object(
   'principalId', acc.principal_id,
   'login', acc.login,
   'email', acc.recovery_email,
   'tokenIndex', idx - 1,
   'expiresAt', n + interval '30 minutes'
  ));
  idx := idx + 1;
 END LOOP;

 RETURN deliveries;
END $$;

CREATE FUNCTION security.revoke_hosted_invitation(digest text) RETURNS void
LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path = pg_catalog AS $$
BEGIN
 IF digest IS NULL OR digest !~ '^[0-9a-f]{64}$' THEN RETURN; END IF;
 UPDATE security.hosted_invitations
 SET revoked_at = clock_timestamp()
 WHERE token_digest = digest AND channel = 'self_service' AND consumed_at IS NULL AND revoked_at IS NULL;
END $$;

CREATE FUNCTION security.complete_hosted_password_reset(
 digest text, expected_issuer text, tenant uuid, workspace uuid,
 hash text, password_length integer, expected_policy uuid
) RETURNS jsonb
LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path = pg_catalog SET TimeZone = 'UTC' AS $$
DECLARE
 target_principal uuid;
 inv security.hosted_invitations;
 account security.hosted_accounts;
 policy jsonb;
 n ref_data.instant;
 revoked_digests jsonb;
BEGIN
 PERFORM 1 FROM security.epoch WHERE id = true FOR UPDATE;
 IF digest IS NULL OR digest !~ '^[0-9a-f]{64}$'
  OR hash IS NULL OR length(hash) NOT BETWEEN 1 AND 2048
  OR password_length IS NULL OR password_length NOT BETWEEN 1 AND 1024
  OR expected_policy IS NULL
 THEN
  INSERT INTO security.hosted_auth_audit(event, accepted) VALUES ('reset', false);
  RETURN NULL;
 END IF;

 SELECT i.principal_id INTO target_principal FROM security.hosted_invitations i WHERE i.token_digest = digest;
 IF NOT FOUND THEN
  INSERT INTO security.hosted_auth_audit(event, accepted) VALUES ('reset', false);
  RETURN NULL;
 END IF;

 SELECT * INTO account FROM security.hosted_accounts a WHERE a.principal_id = target_principal FOR UPDATE;
 IF NOT FOUND OR NOT security.hosted_account_active(account.principal_id)
  OR account.password_hash IS NULL OR account.login IS NULL
  OR account.issuer IS DISTINCT FROM expected_issuer
  OR account.tenant_id IS DISTINCT FROM tenant
  OR account.workspace_id IS DISTINCT FROM workspace
 THEN
  INSERT INTO security.hosted_auth_audit(principal_id, event, accepted) VALUES (target_principal, 'reset', false);
  RETURN NULL;
 END IF;

 SELECT * INTO inv FROM security.hosted_invitations i WHERE i.token_digest = digest FOR UPDATE;
 IF NOT FOUND OR inv.purpose <> 'reset' OR inv.consumed_at IS NOT NULL OR inv.revoked_at IS NOT NULL OR inv.expires_at <= clock_timestamp() THEN
  INSERT INTO security.hosted_auth_audit(principal_id, event, accepted) VALUES (account.principal_id, 'reset', false);
  RETURN NULL;
 END IF;

 policy := security.hosted_access_policy(account.tenant_id, account.workspace_id);
 IF (policy->>'revisionId')::uuid <> expected_policy
  OR password_length < (policy->'values'->>'passwordMinimum')::integer
 THEN
  INSERT INTO security.hosted_auth_audit(principal_id, event, accepted) VALUES (account.principal_id, 'reset', false);
  RETURN NULL;
 END IF;

 n := clock_timestamp();
 UPDATE security.hosted_accounts
 SET password_hash = hash, credential_version = credential_version + 1, failed_attempts = 0, locked_until = NULL
 WHERE principal_id = account.principal_id;

 UPDATE security.hosted_invitations SET consumed_at = n WHERE token_digest = digest;
 UPDATE security.hosted_invitations
 SET revoked_at = n
 WHERE principal_id = account.principal_id AND token_digest <> digest AND consumed_at IS NULL AND revoked_at IS NULL;

 UPDATE security.hosted_email_verifications
 SET revoked_at = n
 WHERE principal_id = account.principal_id AND consumed_at IS NULL AND revoked_at IS NULL;

 WITH revoked AS (
  UPDATE security.hosted_sessions
  SET revoked_at = n
  WHERE principal_id = account.principal_id AND revoked_at IS NULL
  RETURNING token_digest
 )
 SELECT coalesce(jsonb_agg(token_digest), '[]'::jsonb) INTO revoked_digests FROM revoked;

 INSERT INTO security.hosted_auth_audit(principal_id, event, accepted)
 VALUES (account.principal_id, 'reset', true);

 RETURN jsonb_build_object(
  'principalId', account.principal_id,
  'subject', account.principal_id::text,
  'revokedDigests', revoked_digests
 );
END $$;

CREATE FUNCTION security.record_hosted_password_change_failure(
 session_digest text, expected_issuer text, tenant uuid, workspace uuid
) RETURNS jsonb
LANGUAGE plpgsql VOLATILE SECURITY DEFINER SET search_path = pg_catalog SET TimeZone = 'UTC' AS $$
DECLARE
 target_principal uuid;
 sess security.hosted_sessions;
 account security.hosted_accounts;
 policy jsonb;
 max_attempts integer;
 lock_mins integer;
 next_attempts integer;
 locked boolean;
 n ref_data.instant;
 revoked_digests jsonb := '[]'::jsonb;
BEGIN
 PERFORM 1 FROM security.epoch WHERE id = true FOR SHARE;
 IF session_digest IS NULL OR session_digest !~ '^[0-9a-f]{64}$' THEN
  RETURN jsonb_build_object('lockedOut', false, 'revokedDigests', '[]'::jsonb);
 END IF;

 SELECT s.principal_id INTO target_principal FROM security.hosted_sessions s WHERE s.token_digest = session_digest;
 IF NOT FOUND THEN
  RETURN jsonb_build_object('lockedOut', false, 'revokedDigests', '[]'::jsonb);
 END IF;

 SELECT * INTO account FROM security.hosted_accounts a WHERE a.principal_id = target_principal FOR UPDATE;
 IF NOT FOUND OR NOT security.hosted_account_active(account.principal_id)
  OR account.issuer IS DISTINCT FROM expected_issuer
  OR account.tenant_id IS DISTINCT FROM tenant
  OR account.workspace_id IS DISTINCT FROM workspace
  OR account.password_hash IS NULL
 THEN
  RETURN jsonb_build_object('lockedOut', false, 'revokedDigests', '[]'::jsonb);
 END IF;

 SELECT * INTO sess FROM security.hosted_sessions s
 WHERE s.token_digest = session_digest AND s.principal_id = account.principal_id
  AND s.revoked_at IS NULL AND s.expires_at > clock_timestamp()
  AND s.credential_version = account.credential_version;
 IF NOT FOUND THEN
  RETURN jsonb_build_object('lockedOut', false, 'revokedDigests', '[]'::jsonb);
 END IF;

 policy := security.hosted_access_policy(account.tenant_id, account.workspace_id);
 max_attempts := (policy->'values'->>'failedAttempts')::integer;
 lock_mins := (policy->'values'->>'lockoutMinutes')::integer;
 n := clock_timestamp();
 next_attempts := CASE WHEN account.locked_until IS NOT NULL AND account.locked_until <= n THEN 1 ELSE account.failed_attempts + 1 END;
 locked := next_attempts >= max_attempts;

 UPDATE security.hosted_accounts
 SET failed_attempts = next_attempts,
  locked_until = CASE WHEN locked THEN n + make_interval(mins => lock_mins) ELSE locked_until END
 WHERE principal_id = account.principal_id;

 INSERT INTO security.hosted_auth_audit(principal_id, event, accepted)
 VALUES (account.principal_id, 'password_change', false);

 IF locked THEN
  WITH revoked AS (
   UPDATE security.hosted_sessions
   SET revoked_at = n
   WHERE principal_id = account.principal_id AND revoked_at IS NULL
   RETURNING token_digest
  )
  SELECT coalesce(jsonb_agg(token_digest), '[]'::jsonb) INTO revoked_digests FROM revoked;
 END IF;

 RETURN jsonb_build_object(
  'lockedOut', locked,
  'subject', account.principal_id::text,
  'revokedDigests', revoked_digests
 );
END $$;

CREATE OR REPLACE FUNCTION security.revoke_disabled_hosted_sessions() RETURNS trigger
LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog AS $$
DECLARE target uuid; n ref_data.instant;
BEGIN
 IF NOT NEW.enabled THEN
  IF TG_TABLE_NAME = 'principals' THEN target = NEW.id; ELSE target = NEW.principal_id; END IF;
  PERFORM 1 FROM security.hosted_accounts WHERE principal_id = target FOR UPDATE;
  n := clock_timestamp();
  UPDATE security.hosted_sessions SET revoked_at = n WHERE principal_id = target AND revoked_at IS NULL;
  UPDATE security.hosted_email_verifications SET revoked_at = n WHERE principal_id = target AND consumed_at IS NULL AND revoked_at IS NULL;
  UPDATE security.hosted_invitations SET revoked_at = n WHERE principal_id = target AND channel = 'self_service' AND consumed_at IS NULL AND revoked_at IS NULL;
  INSERT INTO security.hosted_auth_audit(principal_id, event, accepted)
  SELECT target, 'disabled', true WHERE EXISTS(SELECT 1 FROM security.hosted_accounts WHERE principal_id = target);
 END IF;
 RETURN NEW;
END $$;

DO $$ DECLARE f record; BEGIN
 FOR f IN
  SELECT p.oid::regprocedure signature, p.proname
  FROM pg_proc p JOIN pg_namespace n ON n.oid = p.pronamespace
  WHERE n.nspname = 'security'
   AND p.proname IN (
    'is_email_address', 'access_audit', 'invitation_access_policy', 'claim_hosted_invitation',
    'hosted_account_security', 'hosted_session_credentials', 'change_hosted_password',
    'record_hosted_password_change_failure', 'revoke_disabled_hosted_sessions',
    'admit_hosted_recovery_email', 'complete_hosted_email_verification_delivery',
    'verify_hosted_recovery_email', 'remove_hosted_recovery_email',
    'request_hosted_password_reset', 'revoke_hosted_invitation', 'complete_hosted_password_reset'
   )
 LOOP
  EXECUTE format('ALTER FUNCTION %s OWNER TO openetrm_security_owner', f.signature);
  EXECUTE format('REVOKE ALL ON FUNCTION %s FROM PUBLIC', f.signature);
 END LOOP;
END $$;

GRANT EXECUTE ON FUNCTION security.access_audit(text, date, date, timestamptz, text, text, integer) TO openetrm_runtime;
GRANT EXECUTE ON FUNCTION
 security.invitation_access_policy(text),
 security.claim_hosted_invitation(text, text, text, text, integer, uuid),
 security.hosted_account_security(text, text, uuid, uuid),
 security.hosted_session_credentials(text, text, uuid, uuid, uuid),
 security.change_hosted_password(text, text, uuid, uuid, uuid, text, bigint, text, text, integer, uuid),
 security.record_hosted_password_change_failure(text, text, uuid, uuid),
 security.admit_hosted_recovery_email(text, text, uuid, uuid, uuid, text, text, text),
 security.complete_hosted_email_verification_delivery(text, boolean, text, boolean),
 security.verify_hosted_recovery_email(text, text, uuid, uuid),
 security.remove_hosted_recovery_email(text, text, uuid, uuid, uuid, text),
 security.request_hosted_password_reset(text, text, uuid, uuid, text[]),
 security.revoke_hosted_invitation(text),
 security.complete_hosted_password_reset(text, text, uuid, uuid, text, integer, uuid)
TO openetrm_authenticator;

COMMIT;
