"""Hosted password change, recovery email, and password-only reset checks."""

import hashlib
import hmac
import json
import os
import re
import secrets
import threading
import time
from collections.abc import Callable
from datetime import UTC, datetime, timedelta
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
from typing import Any
from uuid import uuid4


def _digest(label: str) -> str:
    """Return a deterministic 64-hex synthetic SHA-256 digest for tests."""
    return hashlib.sha256(label.encode()).hexdigest()


def _random_digests(count: int = 5) -> list[str]:
    """Return distinct random 64-hex token digests."""
    return [hashlib.sha256(secrets.token_bytes(32)).hexdigest() for _ in range(count)]


def _sql_array(values: list[str]) -> str:
    """Format a PostgreSQL text[] literal from safe hex strings."""
    quoted = ",".join(f"'{v}'" for v in values)
    return f"ARRAY[{quoted}]::text[]"


def run_sql_checks(query: Callable[[str], str], manifest: dict[str, Any]) -> None:
    """Exercise migration 0535 SQL contracts inside a disposable database."""
    tenant = str(manifest["tenantId"])
    workspace = str(manifest["workspaceId"])
    issuer = "https://identity.synthetic.invalid/local"

    def auth(sql: str) -> str:
        return query("SET SESSION AUTHORIZATION preview_authenticator;" + sql)

    def create_claimed_account(
        login: str, display_name: str, password_hash: str
    ) -> str:
        account = str(uuid4())
        invite = _digest(f"invite-{account}")
        query(
            f"INSERT INTO security.principals VALUES('{account}','human',true);"
            f"INSERT INTO security.identity_bindings VALUES('{issuer}','{account}','{account}','human_interactive');"
            f"INSERT INTO security.workspace_memberships VALUES('{tenant}','{workspace}','{account}',"
            f"'pending_{uuid4().hex[:10]}','Pending synthetic',true,1);"
            f"INSERT INTO security.role_grants SELECT gen_random_uuid(),'{account}',id,'{tenant}','{workspace}',"
            f"clock_timestamp(),'9999-12-31',false FROM security.roles WHERE code='viewer';"
            f"INSERT INTO security.hosted_accounts(principal_id,issuer,tenant_id,workspace_id) "
            f"VALUES('{account}','{issuer}','{tenant}','{workspace}');"
            f"SELECT security.issue_hosted_invitation('{invite}','{account}','claim');"
        )
        # Verify positional insert in issue_hosted_invitation populated channel='operator'.
        assert (
            query(
                f"SELECT channel='operator' AND created_at IS NOT NULL "
                f"FROM security.hosted_invitations WHERE token_digest='{invite}';"
            )
            == "t"
        )
        claimed = auth(
            f"SELECT security.claim_hosted_invitation('{invite}','{login}','{display_name}',"
            f"'{password_hash}',18,(security.invitation_access_policy('{invite}')->>'revisionId')::uuid);"
        )
        assert claimed == account
        return account

    # 1. Email validation parity.
    assert (
        query("SELECT security.is_email_address('user.name+tag@example.invalid');")
        == "t"
    )
    for bad_email in [
        "Upper@example.invalid",
        "not-an-email",
        ".lead@example.invalid",
        "trail.@example.invalid",
        "a..b@example.invalid",
        "user@localhost",
        "user@bad..example.invalid",
        "user@example.123",
        "user@example.invalid ",
    ]:
        escaped = bad_email.replace("'", "''")
        assert query(f"SELECT security.is_email_address('{escaped}');") == "f", (
            bad_email
        )

    # 2. Privilege isolation: preview_runtime cannot read tables or call authenticator functions.
    assert (
        query(
            "SELECT NOT has_table_privilege('preview_runtime','security.hosted_email_verifications','SELECT')"
            " AND NOT has_table_privilege('preview_runtime','security.hosted_account_commands','SELECT')"
            " AND NOT has_function_privilege('preview_runtime',"
            "'security.hosted_account_security(text,text,uuid,uuid)','EXECUTE')"
            " AND NOT has_function_privilege('preview_runtime',"
            "'security.change_hosted_password(text,text,uuid,uuid,uuid,text,bigint,text,text,integer,uuid)','EXECUTE')"
            " AND NOT has_function_privilege('preview_runtime',"
            "'security.request_hosted_password_reset(text,text,uuid,uuid,text[])','EXECUTE')"
            " AND NOT has_function_privilege('preview_runtime',"
            "'security.complete_hosted_password_reset(text,text,uuid,uuid,text,integer,uuid)','EXECUTE');"
        )
        == "t"
    )

    # 3. Authenticated password change: keeps current session, revokes sibling session & open reset, D238 replay/conflict.
    acc1 = create_claimed_account(
        "rec_synth_one", "Synthetic Recovery Alpha", "hash_alpha_v1"
    )
    sess_keep = _digest("sess-keep-1")
    sess_other = _digest("sess-other-1")
    assert (
        auth(
            f"SELECT security.finish_hosted_login('{acc1}',1,'hash_alpha_v1',true,'{sess_keep}');"
        )
        == acc1
    )
    assert (
        auth(
            f"SELECT security.finish_hosted_login('{acc1}',1,'hash_alpha_v1',true,'{sess_other}');"
        )
        == acc1
    )

    open_reset = _digest("open-reset-before-change")
    query(f"SELECT security.issue_hosted_invitation('{open_reset}','{acc1}','reset');")

    creds = json.loads(
        auth(
            f"SELECT security.hosted_session_credentials('{sess_keep}','{issuer}','{tenant}','{workspace}',NULL)::text;"
        )
    )
    assert creds["principalId"] == acc1
    assert creds["credentialVersion"] == 1
    assert creds["passwordHash"] == "hash_alpha_v1"

    op_pw = str(uuid4())
    req_pw_digest = _digest(f"pw-change-{op_pw}")
    changed = json.loads(
        auth(
            f"SELECT security.change_hosted_password('{sess_keep}','{issuer}','{tenant}','{workspace}',"
            f"'{op_pw}','{req_pw_digest}',1,'hash_alpha_v1','hash_alpha_v2',20,'{creds['policyRevisionId']}')::text;"
        )
    )
    assert changed["replayed"] is False
    assert changed["response"]["changed"] is True
    assert changed["response"]["revokedOtherSessions"] == 1
    assert changed["revokedDigests"] == [sess_other]

    # Current session stayed valid at bumped credential_version; sibling session & open reset were revoked.
    assert (
        auth(f"SELECT count(*) FROM security.hosted_session_info('{sess_keep}');")
        == "1"
    )
    assert (
        auth(f"SELECT count(*) FROM security.hosted_session_info('{sess_other}');")
        == "0"
    )
    assert (
        query(
            f"SELECT revoked_at IS NOT NULL FROM security.hosted_invitations WHERE token_digest='{open_reset}';"
        )
        == "t"
    )

    # D238 replay succeeds with identical operation_id and request_digest even though password hash changed.
    replayed = json.loads(
        auth(
            f"SELECT security.change_hosted_password('{sess_keep}','{issuer}','{tenant}','{workspace}',"
            f"'{op_pw}','{req_pw_digest}',1,'hash_alpha_v1','hash_alpha_v2',20,'{creds['policyRevisionId']}')::text;"
        )
    )
    assert replayed["replayed"] is True
    assert replayed["response"] == changed["response"]
    assert replayed["revokedDigests"] == []

    # D238 conflict on same operation_id with different request_digest raises serialization_failure (40001).
    conflict_checked = auth(
        "DO $$ BEGIN "
        f"PERFORM security.change_hosted_password('{sess_keep}','{issuer}','{tenant}','{workspace}',"
        f"'{op_pw}','{_digest('different-pw')}',2,'hash_alpha_v2','hash_alpha_v3',20,'{creds['policyRevisionId']}');"
        "RAISE EXCEPTION 'expected conflict'; "
        "EXCEPTION WHEN serialization_failure THEN NULL; END $$; SELECT 'ok';"
    )
    assert conflict_checked == "ok"

    # hosted_account_commands is immutable.
    immutable_ok = query(
        "DO $$ BEGIN "
        f"DELETE FROM security.hosted_account_commands WHERE principal_id='{acc1}'; "
        "RAISE EXCEPTION 'expected immutable'; "
        "EXCEPTION WHEN others THEN NULL; END $$; SELECT 'ok';"
    )
    assert immutable_ok == "ok"

    # 4. Recovery email lifecycle: admit, D238 replay, cooldown, verify, shared email across two accounts, remove.
    shared_email = "shared.recovery@example.invalid"
    op_email = str(uuid4())
    tok_verify_1 = _digest("verify-tok-1")
    req_email_digest = _digest(f"req-email-{op_email}")
    admitted = json.loads(
        auth(
            f"SELECT security.admit_hosted_recovery_email('{sess_keep}','{issuer}','{tenant}','{workspace}',"
            f"'{op_email}','{req_email_digest}','{shared_email}','{tok_verify_1}')::text;"
        )
    )
    assert admitted["replayed"] is False and admitted["shouldSend"] is True
    auth(
        f"SELECT security.complete_hosted_email_verification_delivery('{tok_verify_1}',true,NULL,false);"
    )

    # Replay returns shouldSend=false and deliveryState='sent'.
    admitted_replay = json.loads(
        auth(
            f"SELECT security.admit_hosted_recovery_email('{sess_keep}','{issuer}','{tenant}','{workspace}',"
            f"'{op_email}','{req_email_digest}','{shared_email}','{_digest('unused-tok')}')::text;"
        )
    )
    assert admitted_replay["replayed"] is True
    assert admitted_replay["shouldSend"] is False
    assert admitted_replay["deliveryState"] == "sent"

    # Same-address 60-second cooldown returns rateLimited=true and persists a refused audit row (M1).
    cooldown_res = json.loads(
        auth(
            f"SELECT security.admit_hosted_recovery_email('{sess_keep}','{issuer}','{tenant}','{workspace}',"
            f"'{uuid4()}','{_digest('cooldown-req')}','{shared_email}','{_digest('cooldown-tok')}')::text;"
        )
    )
    assert cooldown_res["rateLimited"] is True and cooldown_res["shouldSend"] is False
    assert (
        query(
            f"SELECT count(*)>=1 FROM security.hosted_auth_audit "
            f"WHERE principal_id='{acc1}' AND event='recovery_email_requested' AND accepted=false;"
        )
        == "t"
    )

    # Pending email visible in hosted_account_security before verification.
    sec_before = json.loads(
        auth(
            f"SELECT security.hosted_account_security('{sess_keep}','{issuer}','{tenant}','{workspace}')::text;"
        )
    )
    assert sec_before["recoveryEmail"] is None
    assert sec_before["pendingRecoveryEmail"] == shared_email

    # Uncertain delivery failure (revoke_token=false) keeps the live token visible in hosted_account_security (H2).
    tok_uncertain = _digest("verify-tok-uncertain")
    auth(
        f"SELECT security.admit_hosted_recovery_email('{sess_keep}','{issuer}','{tenant}','{workspace}',"
        f"'{uuid4()}','{_digest('req-uncertain')}','uncertain.live@example.invalid','{tok_uncertain}');"
    )
    auth(
        f"SELECT security.complete_hosted_email_verification_delivery('{tok_uncertain}',false,'mail_unavailable',false);"
    )
    sec_uncertain = json.loads(
        auth(
            f"SELECT security.hosted_account_security('{sess_keep}','{issuer}','{tenant}','{workspace}')::text;"
        )
    )
    assert sec_uncertain["pendingRecoveryEmail"] == "uncertain.live@example.invalid"

    # Definite delivery failure (revoke_token=true) revokes the token and hides it from hosted_account_security (H2).
    tok_definite = _digest("verify-tok-definite")
    auth(
        f"SELECT security.admit_hosted_recovery_email('{sess_keep}','{issuer}','{tenant}','{workspace}',"
        f"'{uuid4()}','{_digest('req-definite')}','definite.fail@example.invalid','{tok_definite}');"
    )
    auth(
        f"SELECT security.complete_hosted_email_verification_delivery('{tok_definite}',false,'mail_refused',true);"
    )
    sec_definite = json.loads(
        auth(
            f"SELECT security.hosted_account_security('{sess_keep}','{issuer}','{tenant}','{workspace}')::text;"
        )
    )
    assert sec_definite["pendingRecoveryEmail"] is None

    # Verify token sets recovery_email and is single-use (use tok_uncertain? No, reset verified flow cleanly with a fresh token after clearing cooldown clock).
    query(
        f"UPDATE security.hosted_email_verifications SET created_at=clock_timestamp()-interval '2 hours' WHERE principal_id='{acc1}';"
    )
    tok_verify_1_fresh = _digest("verify-tok-1-fresh")
    auth(
        f"SELECT security.admit_hosted_recovery_email('{sess_keep}','{issuer}','{tenant}','{workspace}',"
        f"'{uuid4()}','{_digest('req-email-1-fresh')}','{shared_email}','{tok_verify_1_fresh}');"
    )
    auth(
        f"SELECT security.complete_hosted_email_verification_delivery('{tok_verify_1_fresh}',true,NULL,false);"
    )
    assert (
        auth(
            f"SELECT security.verify_hosted_recovery_email('{tok_verify_1_fresh}','{issuer}','{tenant}','{workspace}');"
        )
        == acc1
    )
    assert (
        auth(
            f"SELECT security.verify_hosted_recovery_email('{tok_verify_1_fresh}','{issuer}','{tenant}','{workspace}') IS NULL;"
        )
        == "t"
    )

    sec_after = json.loads(
        auth(
            f"SELECT security.hosted_account_security('{sess_keep}','{issuer}','{tenant}','{workspace}')::text;"
        )
    )
    assert sec_after["recoveryEmail"] == shared_email
    assert sec_after["recoveryEmailVerifiedAt"] is not None
    assert sec_after["pendingRecoveryEmail"] is None

    # A second account in the same workspace can verify the exact same recovery email (non-unique anti-enumeration).
    acc2 = create_claimed_account(
        "rec_synth_two", "Synthetic Recovery Beta", "hash_beta_v1"
    )
    sess2 = _digest("sess-acc2")
    assert (
        auth(
            f"SELECT security.finish_hosted_login('{acc2}',1,'hash_beta_v1',true,'{sess2}');"
        )
        == acc2
    )
    tok_verify_2 = _digest("verify-tok-2")
    auth(
        f"SELECT security.admit_hosted_recovery_email('{sess2}','{issuer}','{tenant}','{workspace}',"
        f"'{uuid4()}','{_digest('req-email-2')}','{shared_email}','{tok_verify_2}');"
    )
    auth(
        f"SELECT security.complete_hosted_email_verification_delivery('{tok_verify_2}',true,NULL,false);"
    )
    assert (
        auth(
            f"SELECT security.verify_hosted_recovery_email('{tok_verify_2}','{issuer}','{tenant}','{workspace}');"
        )
        == acc2
    )

    # 5. Self-service password reset: shared email returns both accounts, cooldown suppresses repeat,
    # claim_hosted_invitation rejects self_service reset, complete_hosted_password_reset preserves display_name!
    empty_unknown = json.loads(
        auth(
            f"SELECT security.request_hosted_password_reset('nobody@example.invalid','{issuer}','{tenant}','{workspace}',"
            f"{_sql_array(_random_digests())})::text;"
        )
    )
    assert empty_unknown == []

    reset_digests = _random_digests()
    deliveries = json.loads(
        auth(
            f"SELECT security.request_hosted_password_reset('{shared_email}','{issuer}','{tenant}','{workspace}',"
            f"{_sql_array(reset_digests)})::text;"
        )
    )
    assert len(deliveries) == 2
    by_principal = {d["principalId"]: d for d in deliveries}
    assert set(by_principal.keys()) == {acc1, acc2}
    tok_reset_1 = reset_digests[by_principal[acc1]["tokenIndex"]]
    tok_reset_2 = reset_digests[by_principal[acc2]["tokenIndex"]]

    # Cooldown silently suppresses immediate repeat request (returns []).
    suppressed = json.loads(
        auth(
            f"SELECT security.request_hosted_password_reset('{shared_email}','{issuer}','{tenant}','{workspace}',"
            f"{_sql_array(_random_digests())})::text;"
        )
    )
    assert suppressed == []

    # Self-service reset token MUST be refused by claim_hosted_invitation (blocks display_name overwrite).
    pol_reset_1 = json.loads(
        auth(f"SELECT security.invitation_access_policy('{tok_reset_1}')::text;")
    )
    assert (
        pol_reset_1["purpose"] == "reset" and pol_reset_1["channel"] == "self_service"
    )
    assert (
        auth(
            f"SELECT security.claim_hosted_invitation('{tok_reset_1}','rec_synth_one','Hijacked Name','bad_hash',18,"
            f"'{pol_reset_1['revisionId']}') IS NULL;"
        )
        == "t"
    )

    # revoke_hosted_invitation revokes self_service tokens but never operator tokens.
    op_invite = _digest("operator-invite-protected")
    query(f"SELECT security.issue_hosted_invitation('{op_invite}','{acc2}','reset');")
    auth(f"SELECT security.revoke_hosted_invitation('{op_invite}');")
    assert (
        query(
            f"SELECT revoked_at IS NULL FROM security.hosted_invitations WHERE token_digest='{op_invite}';"
        )
        == "t"
    )
    auth(f"SELECT security.revoke_hosted_invitation('{tok_reset_2}');")
    assert (
        query(
            f"SELECT revoked_at IS NOT NULL FROM security.hosted_invitations WHERE token_digest='{tok_reset_2}';"
        )
        == "t"
    )

    # complete_hosted_password_reset resets password, clears lockout, revokes all sessions, and preserves display_name!
    query(
        f"UPDATE security.hosted_accounts SET failed_attempts=5, locked_until=clock_timestamp()+interval '10 minutes' WHERE principal_id='{acc1}';"
    )
    completed = json.loads(
        auth(
            f"SELECT security.complete_hosted_password_reset('{tok_reset_1}','{issuer}','{tenant}','{workspace}',"
            f"'hash_alpha_v3',18,'{pol_reset_1['revisionId']}')::text;"
        )
    )
    assert completed["principalId"] == acc1
    assert completed["revokedDigests"] == [sess_keep]
    assert (
        auth(f"SELECT count(*) FROM security.hosted_session_info('{sess_keep}');")
        == "0"
    )
    assert (
        query(
            f"SELECT a.password_hash='hash_alpha_v3' AND a.failed_attempts=0 AND a.locked_until IS NULL "
            f"AND m.display_name='Synthetic Recovery Alpha' AND m.login_handle='rec_synth_one' "
            f"FROM security.hosted_accounts a JOIN security.workspace_memberships m "
            f"ON (m.tenant_id,m.workspace_id,m.principal_id)=(a.tenant_id,a.workspace_id,a.principal_id) "
            f"WHERE a.principal_id='{acc1}';"
        )
        == "t"
    )
    # Single-use: second completion returns NULL.
    assert (
        auth(
            f"SELECT security.complete_hosted_password_reset('{tok_reset_1}','{issuer}','{tenant}','{workspace}',"
            f"'hash_alpha_v4',18,'{pol_reset_1['revisionId']}') IS NULL;"
        )
        == "t"
    )

    # 6. Remove recovery email clears address and revokes open self-service reset tokens.
    op_rm = str(uuid4())
    req_rm = _digest(f"rm-email-{op_rm}")
    removed = json.loads(
        auth(
            f"SELECT security.remove_hosted_recovery_email('{sess2}','{issuer}','{tenant}','{workspace}',"
            f"'{op_rm}','{req_rm}')::text;"
        )
    )
    assert removed["replayed"] is False and removed["response"]["removed"] is True
    assert removed["response"]["hadRecoveryEmail"] is True
    assert (
        query(
            f"SELECT recovery_email IS NULL AND recovery_email_verified_at IS NULL FROM security.hosted_accounts WHERE principal_id='{acc2}';"
        )
        == "t"
    )

    # D238 replay of remove_hosted_recovery_email.
    removed_replay = json.loads(
        auth(
            f"SELECT security.remove_hosted_recovery_email('{sess2}','{issuer}','{tenant}','{workspace}',"
            f"'{op_rm}','{req_rm}')::text;"
        )
    )
    assert (
        removed_replay["replayed"] is True
        and removed_replay["response"] == removed["response"]
    )

    # H1: open recovery-email verifications are revoked by password change, password reset, and account disablement.
    acc3 = create_claimed_account(
        "rec_synth_three", "Synthetic Recovery Gamma", "hash_gamma_v1"
    )
    sess3 = _digest("sess-acc3-v1")
    assert (
        auth(
            f"SELECT security.finish_hosted_login('{acc3}',1,'hash_gamma_v1',true,'{sess3}');"
        )
        == acc3
    )
    tok_v_pw = _digest("verify-revoked-by-pwchange")
    auth(
        f"SELECT security.admit_hosted_recovery_email('{sess3}','{issuer}','{tenant}','{workspace}',"
        f"'{uuid4()}','{_digest('req-v-pw')}','attacker1@example.invalid','{tok_v_pw}');"
    )
    auth(
        f"SELECT security.complete_hosted_email_verification_delivery('{tok_v_pw}',true,NULL,false);"
    )
    creds3 = json.loads(
        auth(
            f"SELECT security.hosted_session_credentials('{sess3}','{issuer}','{tenant}','{workspace}',NULL)::text;"
        )
    )
    auth(
        f"SELECT security.change_hosted_password('{sess3}','{issuer}','{tenant}','{workspace}',"
        f"'{uuid4()}','{_digest('op-pw3')}',{creds3['credentialVersion']},'hash_gamma_v1','hash_gamma_v2',18,'{creds3['policyRevisionId']}');"
    )
    assert (
        auth(
            f"SELECT security.verify_hosted_recovery_email('{tok_v_pw}','{issuer}','{tenant}','{workspace}') IS NULL;"
        )
        == "t"
    )
    # Revoked by password reset:
    tok_v_reset = _digest("verify-revoked-by-reset")
    auth(
        f"SELECT security.admit_hosted_recovery_email('{sess3}','{issuer}','{tenant}','{workspace}',"
        f"'{uuid4()}','{_digest('req-v-reset')}','attacker2@example.invalid','{tok_v_reset}');"
    )
    auth(
        f"SELECT security.complete_hosted_email_verification_delivery('{tok_v_reset}',true,NULL,false);"
    )
    op_reset3 = _digest("op-reset-acc3")
    query(f"SELECT security.issue_hosted_invitation('{op_reset3}','{acc3}','reset');")
    pol3 = json.loads(
        auth(f"SELECT security.invitation_access_policy('{op_reset3}')::text;")
    )
    auth(
        f"SELECT security.complete_hosted_password_reset('{op_reset3}','{issuer}','{tenant}','{workspace}',"
        f"'hash_gamma_v3',18,'{pol3['revisionId']}');"
    )
    assert (
        auth(
            f"SELECT security.verify_hosted_recovery_email('{tok_v_reset}','{issuer}','{tenant}','{workspace}') IS NULL;"
        )
        == "t"
    )
    # Revoked by account disablement (and self_service reset invitations revoked too):
    sess3_b = _digest("sess-acc3-v3")
    assert (
        auth(
            f"SELECT security.finish_hosted_login('{acc3}',3,'hash_gamma_v3',true,'{sess3_b}');"
        )
        == acc3
    )
    tok_v_dis = _digest("verify-revoked-by-disable")
    auth(
        f"SELECT security.admit_hosted_recovery_email('{sess3_b}','{issuer}','{tenant}','{workspace}',"
        f"'{uuid4()}','{_digest('req-v-dis')}','attacker3@example.invalid','{tok_v_dis}');"
    )
    auth(
        f"SELECT security.complete_hosted_email_verification_delivery('{tok_v_dis}',true,NULL,false);"
    )
    tok_ss_dis = _digest("self-service-reset-revoked-by-disable")
    query(
        f"INSERT INTO security.hosted_invitations(token_digest,principal_id,purpose,channel,expires_at) "
        f"VALUES('{tok_ss_dis}','{acc3}','reset','self_service',clock_timestamp()+interval '30 minutes');"
    )
    query(
        f"UPDATE security.workspace_memberships SET enabled=false WHERE principal_id='{acc3}';"
        f"UPDATE security.workspace_memberships SET enabled=true WHERE principal_id='{acc3}';"
    )
    assert (
        auth(
            f"SELECT security.verify_hosted_recovery_email('{tok_v_dis}','{issuer}','{tenant}','{workspace}') IS NULL;"
        )
        == "t"
    )
    assert (
        query(
            f"SELECT revoked_at IS NOT NULL FROM security.hosted_invitations WHERE token_digest='{tok_ss_dis}';"
        )
        == "t"
    )

    # M2: failed current-password guesses are audited and lock out + revoke sessions at failedAttempts.
    sess3_c = _digest("sess-acc3-lockout")
    assert (
        auth(
            f"SELECT security.finish_hosted_login('{acc3}',3,'hash_gamma_v3',true,'{sess3_c}');"
        )
        == acc3
    )
    for attempt in range(4):
        fail_out = json.loads(
            auth(
                f"SELECT security.record_hosted_password_change_failure('{sess3_c}','{issuer}','{tenant}','{workspace}')::text;"
            )
        )
        assert fail_out["lockedOut"] is False, (attempt, fail_out)
    lock_out = json.loads(
        auth(
            f"SELECT security.record_hosted_password_change_failure('{sess3_c}','{issuer}','{tenant}','{workspace}')::text;"
        )
    )
    assert lock_out["lockedOut"] is True and lock_out["revokedDigests"] == [sess3_c]
    assert (
        auth(f"SELECT count(*) FROM security.hosted_session_info('{sess3_c}');") == "0"
    )
    assert (
        query(
            f"SELECT count(*)>=5 FROM security.hosted_auth_audit "
            f"WHERE principal_id='{acc3}' AND event='password_change' AND accepted=false;"
        )
        == "t"
    )

    # 7. Access audit records all 5 new events and keeps actor=NULL for unauthenticated password_reset_requested.
    today = datetime.now(UTC).date()
    day_from = (today - timedelta(days=1)).isoformat()
    day_to = (today + timedelta(days=2)).isoformat()
    admin = str(uuid4())
    query(
        f"INSERT INTO security.principals VALUES('{admin}','human',true);"
        f"INSERT INTO security.identity_bindings VALUES('{issuer}','{admin}','{admin}','human_interactive');"
        f"INSERT INTO security.workspace_memberships VALUES('{tenant}','{workspace}','{admin}','rec_admin','Recovery Auditor',true,1);"
        f"INSERT INTO security.role_grants SELECT gen_random_uuid(),'{admin}',id,'{tenant}','{workspace}',clock_timestamp(),'9999-12-31',false "
        f"FROM security.roles WHERE code='access_administrator';"
    )
    cap = query(
        f"SELECT security.issue_context('{issuer}','{admin}','human_interactive','{tenant}','{workspace}',NULL,'preview_runtime',60);"
    )
    audit_json = query(
        f"SET SESSION AUTHORIZATION preview_runtime;BEGIN;SELECT security.use_context('{cap}');"
        f"SELECT security.access_audit('UTC','{day_from}','{day_to}',NULL,NULL,NULL,500)::text;COMMIT;"
    )
    entries = json.loads(audit_json)["entries"]
    actions = {e["action"] for e in entries if e["source"] == "sign_in"}
    for expected in (
        "password_change",
        "recovery_email_requested",
        "recovery_email_verified",
        "recovery_email_removed",
        "password_reset_requested",
    ):
        assert expected in actions, f"Missing audit action {expected} in {actions}"
    reset_reqs = [
        e
        for e in entries
        if e["source"] == "sign_in" and e["action"] == "password_reset_requested"
    ]
    assert reset_reqs and all(e["actor"] is None for e in reset_reqs), reset_reqs

    print(
        "PASS hosted SQL account recovery: password change, D238 replay/conflict, non-unique recovery email, "
        "cooldowns, password-only reset preserving display_name, privilege isolation and access audit",
        flush=True,
    )


def _write_private(path: Path, text: str) -> None:
    """Write a mode-0600 private secret file."""
    fd = os.open(path, os.O_WRONLY | os.O_CREAT | os.O_TRUNC, 0o600)
    with os.fdopen(fd, "w", encoding="utf-8") as handle:
        handle.write(text)


def _verify_sigv4(
    region: str,
    access_key_id: str,
    secret_access_key: str,
    path: str,
    host: str,
    content_type: str,
    amz_date: str,
    payload_hash: str,
    authorization: str,
    body: bytes,
) -> None:
    """Independently verify an AWS SES v2 SigV4 Authorization header."""
    assert path == "/v2/email/outbound-emails", path
    assert host == f"email.{region}.amazonaws.com", host
    assert content_type == "application/json", content_type
    actual_hash = hashlib.sha256(body).hexdigest()
    assert payload_hash == actual_hash, (payload_hash, actual_hash)
    date_stamp = amz_date[:8]
    canonical = "\n".join(
        [
            "POST",
            path,
            "",
            f"content-type:{content_type}",
            f"host:{host}",
            f"x-amz-content-sha256:{payload_hash}",
            f"x-amz-date:{amz_date}",
            "",
            "content-type;host;x-amz-content-sha256;x-amz-date",
            payload_hash,
        ]
    )
    scope = f"{date_stamp}/{region}/ses/aws4_request"
    string_to_sign = "\n".join(
        [
            "AWS4-HMAC-SHA256",
            amz_date,
            scope,
            hashlib.sha256(canonical.encode("ascii")).hexdigest(),
        ]
    )

    def sign(key: bytes, msg: str) -> bytes:
        return hmac.new(key, msg.encode("utf-8"), hashlib.sha256).digest()

    k_date = sign(("AWS4" + secret_access_key).encode("utf-8"), date_stamp)
    k_region = sign(k_date, region)
    k_service = sign(k_region, "ses")
    k_signing = sign(k_service, "aws4_request")
    expected_sig = hmac.new(
        k_signing, string_to_sign.encode("utf-8"), hashlib.sha256
    ).hexdigest()
    expected_auth = (
        f"AWS4-HMAC-SHA256 Credential={access_key_id}/{scope}, "
        f"SignedHeaders=content-type;host;x-amz-content-sha256;x-amz-date, "
        f"Signature={expected_sig}"
    )
    assert hmac.compare_digest(authorization, expected_auth), (
        authorization,
        expected_auth,
    )


class _FakeMailServer:
    """Loopback fake AWS SES v2 or HTTP relay mail server for hosted HTTP checks."""

    def __init__(
        self,
        mode: str,
        *,
        region: str = "us-east-1",
        access_key_id: str = "",
        secret_access_key: str = "",
        bearer_token: str = "",
    ) -> None:
        """Start the loopback HTTP listener in either aws_ses_v2 or http_relay mode."""
        self.mode = mode
        self.messages: list[dict[str, Any]] = []
        self.next_status: int | None = None
        server_ref = self

        class Handler(BaseHTTPRequestHandler):
            def log_message(self, *_args: object, **_kwargs: object) -> None:
                pass

            def do_POST(self) -> None:
                length = int(self.headers.get("Content-Length", "0"))
                raw = self.rfile.read(length)
                if server_ref.mode == "aws_ses_v2":
                    _verify_sigv4(
                        region=region,
                        access_key_id=access_key_id,
                        secret_access_key=secret_access_key,
                        path=self.path,
                        host=self.headers.get("Host", ""),
                        content_type=self.headers.get("Content-Type", ""),
                        amz_date=self.headers.get("X-Amz-Date", ""),
                        payload_hash=self.headers.get("X-Amz-Content-Sha256", ""),
                        authorization=self.headers.get("Authorization", ""),
                        body=raw,
                    )
                    payload = json.loads(raw.decode("utf-8"))
                    text = payload["Content"]["Simple"]["Body"]["Text"]["Data"]
                    server_ref.messages.append(
                        {
                            "from": payload["FromEmailAddress"],
                            "to": payload["Destination"]["ToAddresses"][0],
                            "subject": payload["Content"]["Simple"]["Subject"]["Data"],
                            "text": text,
                        }
                    )
                    status = server_ref.next_status or 200
                    server_ref.next_status = None
                    reply = (
                        json.dumps(
                            {"MessageId": f"ses-synth-{len(server_ref.messages)}"}
                        ).encode("utf-8")
                        if status < 300
                        else b'{"message":"synthetic failure"}'
                    )
                else:
                    assert self.path == "/api/mail/send", self.path
                    assert (
                        self.headers.get("Authorization") == f"Bearer {bearer_token}"
                    ), self.headers.get("Authorization")
                    payload = json.loads(raw.decode("utf-8"))
                    server_ref.messages.append(payload)
                    status = server_ref.next_status or 202
                    server_ref.next_status = None
                    reply = (
                        json.dumps(
                            {"messageId": f"relay-synth-{len(server_ref.messages)}"}
                        ).encode("utf-8")
                        if status < 300
                        else b'{"message":"synthetic failure"}'
                    )
                self.send_response(status)
                self.send_header("Content-Type", "application/json")
                self.send_header("Content-Length", str(len(reply)))
                self.end_headers()
                self.wfile.write(reply)

        self._httpd = ThreadingHTTPServer(("127.0.0.1", 0), Handler)
        self.url = f"http://127.0.0.1:{self._httpd.server_port}"
        self._thread = threading.Thread(target=self._httpd.serve_forever, daemon=True)
        self._thread.start()

    def close(self) -> None:
        """Stop and close the loopback listener."""
        self._httpd.shutdown()
        self._httpd.server_close()
        self._thread.join(timeout=5)


def _extract_fragment_token(text: str, prefix: str) -> str:
    """Extract a 64-hex fragment token from an outbound plain-text email."""
    match = re.search(rf"#{re.escape(prefix)}=([0-9a-f]{{64}})", text)
    assert match is not None, f"Missing #{prefix}=<token> in email body: {text}"
    return match.group(1)


def run_http_checks(
    client_factory: Callable[[], Any],
    provision: Callable[[str, list[str]], str],
    query: Callable[[str], str],
    restart: Callable[[], None],
    config: dict[str, Any],
    config_path: Path,
    app_environment: dict[str, str],
    directory: Path,
    trap: Any,
    password: str,
) -> None:
    """Qualify hosted password change, recovery email, and forgot-password over HTTPS."""
    # Start a fresh native local-auth rate window (12/min) for Phase A.
    restart()
    # Phase A: Mail disabled (default host.json without 'mail').
    anon = client_factory()
    auth_html, _ = anon.call("/auth")
    assert (
        'id="forgot-link"' not in auth_html and 'action="/auth/forgot"' not in auth_html
    )
    anon.call("/api/account/security", expected=401)
    anon.call(
        "/auth/forgot",
        {"identifier": "rec_http_one", "__RequestVerificationToken": anon.form_token()},
        form=True,
        expected=404,
    )

    acc1 = provision("rec_http_one", ["trader"])
    sess_a = client_factory()
    sess_a.login("rec_http_one", password)
    sess_a.bootstrap()
    sess_b = client_factory()
    sess_b.login("rec_http_one", password)
    sess_b.bootstrap()

    sec, _ = sess_a.call("/api/account/security")
    assert (
        sec["hosted"] is True
        and sec["mailConfigured"] is False
        and sec["login"] == "rec_http_one"
    )
    assert sec["recoveryEmail"] is None and sec["pendingRecoveryEmail"] is None

    no_mail, _ = sess_a.call(
        "/api/account/recovery-email",
        {"operationId": str(uuid4()), "email": "no-mail@example.invalid"},
        expected=503,
    )
    assert no_mail["code"] == "mail_not_configured"

    wrong_pw, _ = sess_a.call(
        "/api/account/password",
        {
            "operationId": str(uuid4()),
            "currentPassword": "Wrong password 12345",
            "newPassword": password + " v2",
        },
        expected=422,
    )
    assert wrong_pw["code"] == "current_password_invalid"

    short_pw, _ = sess_a.call(
        "/api/account/password",
        {
            "operationId": str(uuid4()),
            "currentPassword": password,
            "newPassword": "short",
        },
        expected=422,
    )
    assert short_pw["code"] == "password_policy"

    same_pw, _ = sess_a.call(
        "/api/account/password",
        {
            "operationId": str(uuid4()),
            "currentPassword": password,
            "newPassword": password,
        },
        expected=422,
    )
    assert same_pw["code"] == "password_unchanged"

    pw2 = password + " rotated-v2"
    op_pw = str(uuid4())
    changed, _ = sess_a.call(
        "/api/account/password",
        {"operationId": op_pw, "currentPassword": password, "newPassword": pw2},
    )
    assert changed["changed"] is True and changed["revokedOtherSessions"] == 1
    # Current session stays valid; sibling session is immediately revoked.
    sess_a.call("/api/account/security", expected=200)
    sess_b.call("/api/account/security", expected=401)
    # D238 replay returns the first receipt; conflict with different payload returns 409.
    restart()
    replayed, _ = sess_a.call(
        "/api/account/password",
        {"operationId": op_pw, "currentPassword": password, "newPassword": pw2},
    )
    assert replayed == changed
    conflict, _ = sess_a.call(
        "/api/account/password",
        {"operationId": op_pw, "currentPassword": pw2, "newPassword": pw2 + " diff"},
        expected=409,
    )
    assert conflict["code"] == "account_command_conflict"

    # Operator-issued reset token works via password-only /auth/reset even without outbound mail.
    op_reset_token = secrets.token_hex(32)
    op_reset_digest = hashlib.sha256(op_reset_token.encode("ascii")).hexdigest()
    query(
        f"SELECT security.issue_hosted_invitation('{op_reset_digest}','{acc1}','reset');"
    )
    pw3 = password + " operator-reset-v3"
    resetter = client_factory()
    _, reset_headers = resetter.call(
        "/auth/reset",
        {
            "token": op_reset_token,
            "password": pw3,
            "confirm": pw3,
            "__RequestVerificationToken": resetter.form_token(),
        },
        form=True,
        expected=302,
    )
    assert reset_headers["Location"] == "/auth?reset=1"
    sess_a.call("/api/account/security", expected=401)
    assert (
        query(
            f"SELECT display_name='Synthetic hosted human' AND login_handle='rec_http_one' "
            f"FROM security.workspace_memberships WHERE principal_id='{acc1}';"
        )
        == "t"
    )

    # Phase B: Mail enabled with AWS SES v2 (verifies real SigV4 signing, recovery email, non-unique email, forgot/reset).
    ses_key_id = "AKIASYNTHETICHTTP001"
    ses_secret = "SyntheticSesSecretKeyForHostedHttpChecks0123456789"
    key_id_file = directory / "ses-key-id"
    secret_file = directory / "ses-secret"
    relay_token = "synthetic-relay-bearer-token-hosted-http-0123456789"
    relay_token_file = directory / "relay-token"
    _write_private(key_id_file, ses_key_id + "\n")
    _write_private(secret_file, ses_secret + "\n")
    _write_private(relay_token_file, relay_token + "\n")

    ses_server = _FakeMailServer(
        "aws_ses_v2",
        region="us-east-1",
        access_key_id=ses_key_id,
        secret_access_key=ses_secret,
    )
    relay_server = _FakeMailServer("http_relay", bearer_token=relay_token)
    original_config = dict(config)
    try:
        config["mail"] = {
            "provider": "aws_ses_v2",
            "fromAddress": "no-reply@workspace.synthetic.invalid",
            "fromDisplayName": "Synthetic Workspace",
            "region": "us-east-1",
            "accessKeyIdFile": str(key_id_file),
            "secretAccessKeyFile": str(secret_file),
            "connectSeconds": 5,
            "responseSeconds": 10,
            "maximumResponseBytes": 65536,
        }
        config_path.write_text(json.dumps(config))
        app_environment["OPENETRM_MAIL_CHECK_ENDPOINT"] = ses_server.url
        restart()

        anon_mail = client_factory()
        mail_auth_html, _ = anon_mail.call("/auth")
        assert (
            'id="forgot-link"' in mail_auth_html
            and 'action="/auth/forgot"' in mail_auth_html
        )

        user1 = client_factory()
        user1.login("rec_http_one", pw3)
        user1.bootstrap()
        sec1, _ = user1.call("/api/account/security")
        assert sec1["mailConfigured"] is True

        bad_email, _ = user1.call(
            "/api/account/recovery-email",
            {"operationId": str(uuid4()), "email": "bad\r\n@example.invalid"},
            expected=422,
        )
        assert bad_email["code"] == "invalid_email"

        shared_email = "shared.http@example.invalid"
        op_email_1 = str(uuid4())
        sent1, _ = user1.call(
            "/api/account/recovery-email",
            {"operationId": op_email_1, "email": shared_email},
        )
        assert sent1["verificationSent"] is True and sent1["email"] == shared_email
        assert len(ses_server.messages) == 1
        assert ses_server.messages[0]["to"] == shared_email
        verify_tok_1 = _extract_fragment_token(
            ses_server.messages[0]["text"], "verify-email"
        )

        # D238 replay does not send a second email.
        sent1_replay, _ = user1.call(
            "/api/account/recovery-email",
            {"operationId": op_email_1, "email": shared_email},
        )
        assert sent1_replay == sent1 and len(ses_server.messages) == 1

        # GET /auth does not consume the token; POST /auth/verify-email while signed in succeeds once.
        user1.call("/auth")
        sec_pending, _ = user1.call("/api/account/security")
        assert (
            sec_pending["recoveryEmail"] is None
            and sec_pending["pendingRecoveryEmail"] == shared_email
        )

        _, ver_hdr = user1.call(
            "/auth/verify-email",
            {"token": verify_tok_1, "__RequestVerificationToken": user1.form_token()},
            form=True,
            expected=302,
        )
        assert ver_hdr["Location"] == "/auth?verified=1"
        sec_ver, _ = user1.call("/api/account/security")
        assert (
            sec_ver["recoveryEmail"] == shared_email
            and sec_ver["recoveryEmailVerifiedAt"] is not None
        )
        assert sec_ver["pendingRecoveryEmail"] is None
        # Single-use verification token cannot be reused.
        _, ver_again = user1.call(
            "/auth/verify-email",
            {"token": verify_tok_1, "__RequestVerificationToken": user1.form_token()},
            form=True,
            expected=302,
        )
        assert ver_again["Location"] == "/auth?failed=1"

        # Provision second account and verify the exact same recovery email (non-unique anti-enumeration).
        acc2 = provision("rec_http_two", ["trader"])
        user2 = client_factory()
        user2.login("rec_http_two", password)
        user2.bootstrap()
        user2.call(
            "/api/account/recovery-email",
            {"operationId": str(uuid4()), "email": shared_email},
        )
        assert len(ses_server.messages) == 2
        verify_tok_2 = _extract_fragment_token(
            ses_server.messages[1]["text"], "verify-email"
        )
        _, ver2_hdr = user2.call(
            "/auth/verify-email",
            {"token": verify_tok_2, "__RequestVerificationToken": user2.form_token()},
            form=True,
            expected=302,
        )
        assert ver2_hdr["Location"] == "/auth?verified=1"

        # Fresh native local-auth rate window before forgot/reset checks.
        restart()

        # Already-authenticated user posting to /auth/forgot is redirected to / (L6).
        _, auth_forgot_hdr = user1.call(
            "/auth/forgot",
            {
                "identifier": shared_email,
                "__RequestVerificationToken": user1.form_token(),
            },
            form=True,
            expected=302,
        )
        assert auth_forgot_hdr["Location"] == "/"

        # Forgot password: unknown email returns constant neutral redirect with 0 mails.
        forgot_client = client_factory()
        _, unk_hdr = forgot_client.call(
            "/auth/forgot",
            {
                "identifier": "nobody.here@example.invalid",
                "__RequestVerificationToken": forgot_client.form_token(),
            },
            form=True,
            expected=302,
        )
        assert unk_hdr["Location"] == "/auth?forgot=1" and len(ses_server.messages) == 2

        # Forgot password on shared email sends one reset link per matched account asynchronously.
        _, shared_hdr = forgot_client.call(
            "/auth/forgot",
            {
                "identifier": shared_email,
                "__RequestVerificationToken": forgot_client.form_token(),
            },
            form=True,
            expected=302,
        )
        assert shared_hdr["Location"] == "/auth?forgot=1"
        deadline = time.monotonic() + 5.0
        while len(ses_server.messages) < 4 and time.monotonic() < deadline:
            time.sleep(0.02)
        assert len(ses_server.messages) == 4, len(ses_server.messages)
        reset_msg_2 = next(
            m for m in ses_server.messages[2:] if "'rec_http_two'" in m["text"]
        )
        reset_tok_2 = _extract_fragment_token(reset_msg_2["text"], "reset")

        # Self-service reset token MUST be refused by /auth/claim (blocks display_name overwrite).
        _, claim_refused = forgot_client.call(
            "/auth/claim",
            {
                "invitation": reset_tok_2,
                "login": "rec_http_two",
                "name": "Overwritten Name",
                "password": password + " hijacked",
                "__RequestVerificationToken": forgot_client.form_token(),
            },
            form=True,
            expected=302,
        )
        assert claim_refused["Location"] == "/auth?failed=1"

        # Mismatched confirmation fails without consuming token; matching reset succeeds and revokes sessions.
        pw_reset = password + " self-reset-v4"
        _, mismatch_hdr = forgot_client.call(
            "/auth/reset",
            {
                "token": reset_tok_2,
                "password": pw_reset,
                "confirm": pw_reset + "x",
                "__RequestVerificationToken": forgot_client.form_token(),
            },
            form=True,
            expected=302,
        )
        assert mismatch_hdr["Location"] == "/auth?failed=1"

        _, ok_reset_hdr = forgot_client.call(
            "/auth/reset",
            {
                "token": reset_tok_2,
                "password": pw_reset,
                "confirm": pw_reset,
                "__RequestVerificationToken": forgot_client.form_token(),
            },
            form=True,
            expected=302,
        )
        assert ok_reset_hdr["Location"] == "/auth?reset=1"
        user2.call("/api/account/security", expected=401)
        assert (
            query(
                f"SELECT display_name='Synthetic hosted human' AND login_handle='rec_http_two' "
                f"FROM security.workspace_memberships WHERE principal_id='{acc2}';"
            )
            == "t"
        )

        # Sign in with reset password and remove recovery email (with D238 replay & conflict).
        user2_new = client_factory()
        user2_new.login("rec_http_two", pw_reset)
        user2_new.bootstrap()
        op_rm = str(uuid4())
        rm_resp, _ = user2_new.call(
            "/api/account/recovery-email/remove", {"operationId": op_rm}
        )
        assert rm_resp["removed"] is True and rm_resp["hadRecoveryEmail"] is True
        rm_replay, _ = user2_new.call(
            "/api/account/recovery-email/remove", {"operationId": op_rm}
        )
        assert rm_replay == rm_resp
        sec2_after, _ = user2_new.call("/api/account/security")
        assert sec2_after["recoveryEmail"] is None

        # Phase C: Mail enabled with generic HTTPS Bearer relay.
        config["mail"] = {
            "provider": "http_relay",
            "fromAddress": "no-reply@workspace.synthetic.invalid",
            "fromDisplayName": "Synthetic Workspace",
            "relayUrl": "https://mail-relay.synthetic.invalid/api/mail/send",
            "relayTokenFile": str(relay_token_file),
            "connectSeconds": 5,
            "responseSeconds": 10,
            "maximumResponseBytes": 65536,
        }
        config_path.write_text(json.dumps(config))
        app_environment["OPENETRM_MAIL_CHECK_ENDPOINT"] = relay_server.url
        restart()

        # Definite provider failure returns 503 and replaying that same operationId returns 503 without resending.
        relay_server.next_status = 400
        op_fail = str(uuid4())
        fail_resp, _ = user2_new.call(
            "/api/account/recovery-email",
            {"operationId": op_fail, "email": "fail.first@example.invalid"},
            expected=503,
        )
        assert fail_resp["code"] == "mail_refused" and len(relay_server.messages) == 1
        fail_replay, _ = user2_new.call(
            "/api/account/recovery-email",
            {"operationId": op_fail, "email": "fail.first@example.invalid"},
            expected=503,
        )
        assert fail_replay["code"] == "mail_refused" and len(relay_server.messages) == 1

        op_relay = str(uuid4())
        relay_resp, _ = user2_new.call(
            "/api/account/recovery-email",
            {"operationId": op_relay, "email": "relay.user@example.invalid"},
        )
        assert relay_resp["verificationSent"] is True
        assert len(relay_server.messages) == 2
        relayed = relay_server.messages[1]
        assert relayed["from"] == "no-reply@workspace.synthetic.invalid"
        assert relayed["fromName"] == "Synthetic Workspace"
        assert relayed["to"] == "relay.user@example.invalid"
        assert relayed["kind"] == "recovery_email_verify"
        assert relayed["requestId"] == op_relay
        assert _extract_fragment_token(relayed["text"], "verify-email")
        assert trap.connections == 0, (
            f"Outbound mail touched proxy trap {trap.connections} times"
        )
        print(
            "PASS hosted HTTPS account recovery: password change, sibling session revocation, D238 replay/conflict, "
            "AWS SES v2 SigV4 and HTTP relay verification/reset, non-unique recovery email, display_name preserved, zero proxy hits",
            flush=True,
        )
    finally:
        ses_server.close()
        relay_server.close()
        config.clear()
        config.update(original_config)
        config_path.write_text(json.dumps(config))
        app_environment.pop("OPENETRM_MAIL_CHECK_ENDPOINT", None)
        restart()
