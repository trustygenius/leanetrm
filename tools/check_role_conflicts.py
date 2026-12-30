"""Accounts whose roles conflict need a recorded reason (D651); only run in the owned preview check suite."""

from collections.abc import Callable
from itertools import combinations
from typing import Any
from uuid import uuid4

from assistant_context import check_guard
from preview_client import PreviewClient

# Stated from D651, not read from the application: the role pairs that conflict, and what one person holding both could do.
CONFLICTS = {
    (
        "market_data_editor",
        "trader",
    ): "book trades and enter the prices that value them",
    (
        "market_data_approver",
        "trader",
    ): "book trades and record the market closes that value them",
    ("credit_officer", "trader"): "book trades and clear their counterparty credit",
    ("trade_confirmations", "trader"): "book trades and record their confirmations",
    (
        "settlement_officer",
        "trader",
    ): "book trades and issue their settlement documents",
    ("access_administrator", "trader"): "book trades and change who has access",
    (
        "market_data_approver",
        "market_data_editor",
    ): "draft market definitions and publish them",
}

# Roles the preview and its checks add for their own accounts. The rule covers what they grant; D651 does not name them.
CHECK_ROLES = ("preview_", "synthetic_")


class Accounts:
    """The account changes these checks make, as one signed-in administrator."""

    def __init__(self, client: "PreviewClient | SignedIn") -> None:
        """Keep the administrator's session."""
        self.client = client

    def create(
        self, login: str, roles: list[str], expected: int = 200, **fields: object
    ) -> dict[str, Any]:
        """Ask for one new account with exactly these roles."""
        request = {
            "operationId": str(uuid4()),
            "login": login,
            "name": "Synthetic " + login.replace("_", " "),
            "kind": "human",
            "roles": roles,
            **fields,
        }
        return self.client.call("admin/create", request, expected=expected)

    def update(
        self, account: dict[str, Any], expected: int = 200, **changes: object
    ) -> dict[str, Any]:
        """Save an account as it was read, with these changes."""
        request = {
            "operationId": str(uuid4()),
            "id": account["id"],
            "expectedVersion": account["version"],
            "name": account["name"],
            "enabled": account["enabled"],
            "roles": account["roles"],
            **changes,
        }
        return self.client.call("admin/update", request, expected=expected)

    def read(self, login: str) -> dict[str, Any] | None:
        """Return the account with this login, or none."""
        return next(
            (m for m in self.client.call("admin")["members"] if m["login"] == login),
            None,
        )

    def reasons(self, account: dict[str, Any]) -> dict[str, str | None]:
        """Return the account's listed conflicts in words, each with its reason in force or none."""
        directory = self.client.call("admin")
        words = {c["code"]: c["description"] for c in directory["conflicts"]}
        return {
            words[c["conflict"]]: c["reason"]
            for c in directory["accountConflicts"]
            if c["id"] == account["id"]
        }


def check_upgrade(query: Callable[[str], str], migration: str) -> None:
    """Before 0579 applies: refuse to rewrite an account function that is not the one it was written against."""
    directory = "security.administration_directory()"
    change = "security.apply_administration(jsonb)"
    login = "openetrm_runtime"
    check_guard(
        query,
        migration,
        "0579",
        "conflicting_roles",
        (
            (f"ALTER FUNCTION {change} SET work_mem='64kB';", change),
            (f"ALTER FUNCTION {directory} SECURITY INVOKER;", directory),
            (f"REVOKE EXECUTE ON FUNCTION {change} FROM {login};", change),
            (f"GRANT EXECUTE ON FUNCTION {directory} TO PUBLIC;", directory),
        ),
    )


def changed_text(signature: str) -> str:
    """Return the statement that redefines a function with one more comment in its text."""
    return (
        "DO $change$BEGIN EXECUTE regexp_replace("
        f"pg_get_functiondef('{signature}'::regprocedure),'(AS \\$[a-z]*\\$)','\\1/* changed */');END$change$;"
    )


def check_own_upgrade(query: Callable[[str], str], migration: str) -> None:
    """Before 0580 applies: refuse to replace a function of the rule that is not the one it was written against."""
    directory = "security.administration_directory()"
    settle = (
        "security.settle_duty_exceptions(uuid,uuid,uuid,uuid,text,jsonb,jsonb,boolean)"
    )
    listed = "security.account_conflicts(uuid,uuid)"
    login = "openetrm_runtime"
    check_guard(
        query,
        migration,
        "0580",
        "own_conflict_reason",
        (
            (f"ALTER FUNCTION {settle} SET work_mem='64kB';", settle),
            (changed_text(settle), settle),
            (changed_text(listed), listed),
            (changed_text(directory), directory),
            (f"GRANT EXECUTE ON FUNCTION {settle} TO {login};", settle),
            (f"ALTER FUNCTION {listed} SECURITY DEFINER;", listed),
            (f"ALTER FUNCTION {directory} SECURITY INVOKER;", directory),
            (f"REVOKE EXECUTE ON FUNCTION {directory} FROM {login};", directory),
        ),
    )


def run_checks(
    client: Callable[[], PreviewClient],
    check: Callable[..., None],
    query: Callable[[str], str],
) -> None:
    """Refuse conflicting roles without a reason, keep the reasons, and list every conflict held."""
    admin = client()
    admin.bootstrap()
    admin.call("profile", {"profile": "admin"})
    accounts = Accounts(admin)
    check_conflicting_pairs(accounts, check)
    check_refusals(accounts, check)
    check_recorded_reasons(accounts, check)
    check_changed_roles(accounts, check, query)
    check_earlier_conflicts(accounts, check, query)
    check_storage(accounts, check, query)
    check_own_account(admin, check, query)
    check_sole_administrator(admin, check, query)
    suspend_administrators(Accounts(SignedIn(admin, "admin")), check)


def suspend_administrators(accounts: Accounts, check: Callable[..., None]) -> None:
    """Suspend the administrators these checks created, so the installed one is again the only one."""

    def created() -> list[dict[str, Any]]:
        return [
            member
            for member in accounts.client.call("admin")["members"]
            if member["login"].startswith("conflict_")
            and member["enabled"]
            and "access_administrator" in member["roles"]
        ]

    for member in created():
        accounts.update(member, enabled=False)
    check("the administrators these checks created are suspended again", not created())


def check_conflicting_pairs(accounts: Accounts, check: Callable[..., None]) -> None:
    """Compare every pair of installed assignable roles with the pairs D651 names."""
    directory = accounts.client.call("admin")
    grants = {
        r["code"]: set(r["permissions"] or [])
        for r in directory["roles"]
        if r["assignable"] and not r["code"].startswith(CHECK_ROLES)
    }
    found = {
        pair: conflict["description"]
        for pair in combinations(sorted(grants), 2)
        for conflict in directory["conflicts"]
        if set(conflict["permissions"]) <= grants[pair[0]] | grants[pair[1]]
    }
    check("exactly the seven stated pairs of roles conflict", found == CONFLICTS)
    check(
        "no single role holds both sides of a conflict",
        not any(
            set(conflict["permissions"]) <= set(role["permissions"] or [])
            for role in directory["roles"]
            for conflict in directory["conflicts"]
        ),
    )


def check_refusals(accounts: Accounts, check: Callable[..., None]) -> None:
    """Refuse each conflicting pair without a reason, and a reason that explains nothing."""
    for pair, could in CONFLICTS.items():
        login = "conflict_" + "_".join(pair)[:36]
        for kind in ("human", "service"):
            refused = accounts.create(login, list(pair), expected=422, kind=kind)
            check(
                f"a {kind} account that could {could} is refused, in words, and is not created",
                refused["code"] == "conflicting_roles"
                and f"one person could {could}." in refused["message"]
                and accounts.read(login) is None,
            )
    several = accounts.create(
        "conflict_several",
        ["market_data_editor", "market_data_approver", "trader"],
        expected=422,
    )
    check(
        "a refusal names everything one person could do",
        all(
            CONFLICTS[pair] in several["message"]
            for pair in (
                ("market_data_editor", "trader"),
                ("market_data_approver", "trader"),
                ("market_data_approver", "market_data_editor"),
            )
        ),
    )
    unused = accounts.create(
        "conflict_unused",
        ["trader", "risk_analyst"],
        expected=422,
        conflictReason="Synthetic reason",
    )
    check(
        "a reason without conflicting roles is refused rather than ignored",
        unused["code"] == "conflict_reason_unused",
    )
    # Empty, blank, padded, two lines, a tab, a zero-width space, a blank Hangul filler, punctuation only, NUL, and one
    # character too many.
    wrong = (
        "",
        "   ",
        " padded ",
        "two\nlines",
        "a\tb",
        "\u200b",
        "\u3164",
        "--",
        "a\0b",
        "x" * 501,
    )
    for reason in wrong:
        refused = accounts.create(
            "conflict_wrong_reason",
            ["trader", "market_data_editor"],
            expected=422,
            conflictReason=reason,
        )
        check(
            f"the reason {reason[:10]!r} is refused for what is wrong with it",
            refused["code"] == "conflict_reason_input"
            and "Enter the reason" in refused["message"]
            and accounts.read("conflict_wrong_reason") is None,
        )
    longest = "\u7406" * 500
    kept = accounts.create(
        "conflict_longest", ["trader", "market_data_editor"], conflictReason=longest
    )
    check(
        "a reason of 500 characters in any script is kept whole",
        list(accounts.reasons(kept).values()) == [longest],
    )
    plain = accounts.create("conflict_none", ["trader", "risk_analyst", "viewer"])
    check(
        "roles that do not conflict need no reason and list none",
        plain["roles"] == ["risk_analyst", "trader", "viewer"]
        and accounts.reasons(plain) == {},
    )


def check_recorded_reasons(accounts: Accounts, check: Callable[..., None]) -> None:
    """Record a reason once, list it with its author, and keep it through unrelated changes."""
    could = CONFLICTS["market_data_editor", "trader"]
    reason = "The desk has two people. Risk checks the marks each month."
    operation = str(uuid4())
    roles = ["market_data_editor", "trader"]

    def request() -> dict[str, Any]:
        return accounts.create(
            "conflict_kept", roles, operationId=operation, conflictReason=reason
        )

    account = request()
    check(
        "conflicting roles with a reason are granted",
        account["roles"] == ["market_data_editor", "trader"]
        and accounts.reasons(account) == {could: reason},
    )
    check(
        "the retried request returns the same account and records one change",
        request() == account
        and sum(
            a["operationId"] == operation
            for a in accounts.client.call("admin")["audit"]
        )
        == 1,
    )
    directory = accounts.client.call("admin")
    change = next(a for a in directory["audit"] if a["operationId"] == operation)
    listed = next(c for c in directory["accountConflicts"] if c["id"] == account["id"])
    check(
        "the reason is listed with who recorded it and when, and the change keeps it",
        listed["by"] == change["actor"]
        and listed["at"] == change["at"]
        and change["conflictReason"] == reason,
    )
    renamed = accounts.update(account, name="Synthetic renamed trader")
    check(
        "a change that keeps the roles keeps the recorded reason",
        accounts.reasons(renamed) == {could: reason},
    )
    suspended = accounts.update(renamed, enabled=False)
    restored = accounts.update(suspended, enabled=True)
    check(
        "suspending and restoring an account keeps the recorded reason",
        restored["enabled"] and accounts.reasons(restored) == {could: reason},
    )
    later = "Risk now checks the marks each week."
    replaced = accounts.update(restored, conflictReason=later)
    check(
        "a new reason replaces the one in force",
        accounts.reasons(replaced) == {could: later},
    )


def check_changed_roles(
    accounts: Accounts, check: Callable[..., None], query: Callable[[str], str]
) -> None:
    """Ask again when an account gains another conflict or regains one it lost."""
    first = "Synthetic first reason"
    account = accounts.create(
        "conflict_changed", ["market_data_editor", "trader"], conflictReason=first
    )
    wider = [*account["roles"], "access_administrator"]
    refused = accounts.update(account, expected=422, roles=wider)
    check(
        "another conflict needs its own reason, and the refusal names only what has none",
        refused["code"] == "conflicting_roles"
        and CONFLICTS["access_administrator", "trader"] in refused["message"]
        and CONFLICTS["market_data_editor", "trader"] not in refused["message"],
    )
    unchanged = accounts.read("conflict_changed")
    check(
        "a refused change leaves the account and its reason as they were",
        unchanged == account
        and accounts.reasons(account)
        == {CONFLICTS["market_data_editor", "trader"]: first},
    )
    both = "Synthetic reason for both"
    widened = accounts.update(account, roles=wider, conflictReason=both)
    check(
        "one reason covers every conflict then held and replaces the earlier one",
        accounts.reasons(widened)
        == {
            CONFLICTS["market_data_editor", "trader"]: both,
            CONFLICTS["access_administrator", "trader"]: both,
        },
    )
    narrowed = accounts.update(widened, roles=["trader"])
    check(
        "giving up a role ends the conflict without a reason",
        accounts.reasons(narrowed) == {},
    )
    again = accounts.update(narrowed, expected=422, roles=account["roles"])
    check(
        "an ended reason does not cover the same roles granted again",
        again["code"] == "conflicting_roles",
    )
    lapsed = accounts.create(
        "conflict_lapsed", ["market_data_editor", "trader"], conflictReason=first
    )
    # An operator takes the role away outside Users & access, which ends no reason there and then.
    query(
        f"UPDATE security.role_grants SET revoked=true WHERE principal_id='{lapsed['id']}' "
        "AND role_id=(SELECT id FROM security.roles WHERE code='market_data_editor');"
    )
    again = accounts.update(lapsed, expected=422)
    check(
        "nor does the reason of a conflict that lapsed outside Users & access",
        again["code"] == "conflicting_roles",
    )


def check_earlier_conflicts(
    accounts: Accounts, check: Callable[..., None], query: Callable[[str], str]
) -> None:
    """Treat roles granted before the rule, or by installation setup, as held without a reason."""
    could = CONFLICTS["market_data_editor", "trader"]
    account = accounts.create("conflict_earlier", ["trader"])
    # As an upgraded installation or a newly provisioned owner holds them: granted, with nothing recorded.
    query(
        "INSERT INTO security.role_grants SELECT gen_random_uuid(),principal_id,"
        "(SELECT id FROM security.roles WHERE code='market_data_editor'),tenant_id,workspace_id,clock_timestamp(),'9999-12-31',false "
        f"FROM security.workspace_memberships WHERE principal_id='{account['id']}';"
    )
    account = accounts.read("conflict_earlier")
    assert account is not None
    check(
        "an account that already holds conflicting roles keeps them and is listed without a reason",
        account["roles"] == ["market_data_editor", "trader"]
        and accounts.reasons(account) == {could: None},
    )
    explained = [
        c["reason"] is not None
        for c in accounts.client.call("admin")["accountConflicts"]
    ]
    check(
        "accounts without a reason are listed before those with one",
        explained == sorted(explained) and set(explained) == {False, True},
    )
    accounts.client.call("profile", {"profile": "conflict_earlier"})
    held = set(accounts.client.call("access")["permissions"])
    accounts.client.call("profile", {"profile": "admin"})
    check(
        "its access goes on until an administrator changes it",
        {"BookTrade", "ImportObservations"} <= held,
    )
    refused = accounts.update(account, expected=422, name="Synthetic renamed")
    check("saving it active needs a reason", refused["code"] == "conflicting_roles")
    suspended = accounts.update(account, enabled=False)
    check(
        "suspending it needs no reason, and the missing one stays visible",
        not suspended["enabled"] and accounts.reasons(suspended) == {could: None},
    )
    refused = accounts.update(suspended, expected=422, enabled=True)
    check("restoring it needs a reason", refused["code"] == "conflicting_roles")
    restored = accounts.update(
        suspended, enabled=True, conflictReason="Synthetic later reason"
    )
    check(
        "restoring it with a reason records that reason",
        restored["enabled"]
        and accounts.reasons(restored) == {could: "Synthetic later reason"},
    )


def check_storage(
    accounts: Accounts, check: Callable[..., None], query: Callable[[str], str]
) -> None:
    """Keep ended reasons unchanged, and keep the application's own login away from them."""
    account = accounts.read("conflict_kept")
    assert account is not None
    kept = f"FROM security.duty_exceptions WHERE principal_id='{account['id']}'"
    check(
        "a replaced reason stays on record beside the one in force",
        query(f"SELECT count(*),count(ended_operation) {kept};").strip() == "2|1",
    )
    for statement in (
        f"UPDATE security.duty_exceptions SET reason='Rewritten' WHERE principal_id='{account['id']}'",
        f"UPDATE security.duty_exceptions SET ended_operation=NULL WHERE principal_id='{account['id']}' AND ended_operation IS NOT NULL",
        f"UPDATE security.duty_exceptions SET ended_operation=recorded_operation WHERE principal_id='{account['id']}' AND ended_operation IS NOT NULL",
        f"UPDATE security.duty_exceptions SET ended_operation=recorded_operation,reason='Rewritten' WHERE principal_id='{account['id']}' AND ended_operation IS NULL",
        f"DELETE {kept}",
    ):
        guarded = (
            f"DO $$BEGIN {statement};RAISE EXCEPTION 'The statement was accepted';"
            "EXCEPTION WHEN object_not_in_prerequisite_state THEN NULL;END$$;"
        )
        query(guarded)
    check(
        "a recorded reason cannot be rewritten, reopened, ended twice or deleted, even by the owner"
    )
    check(
        "the application's login reaches the list and the reasons only through account administration",
        query(
            "SELECT count(*) FROM(VALUES('security.duty_conflicts'),('security.duty_exceptions'))t(name) "
            "WHERE has_table_privilege('openetrm_runtime',name,'SELECT,INSERT,UPDATE,DELETE');"
        ).strip()
        == "0"
        and query(
            "SELECT count(*) FROM pg_proc WHERE oid IN('security.settle_duty_exceptions(uuid,uuid,uuid,uuid,text,jsonb,jsonb,boolean)'::regprocedure,"
            "'security.account_conflicts(uuid,uuid)'::regprocedure,'security.role_conflicts(jsonb)'::regprocedure,"
            "'security.another_administrator(uuid,uuid,uuid)'::regprocedure) "
            "AND has_function_privilege('openetrm_runtime',oid,'EXECUTE');"
        ).strip()
        == "0",
    )


class SignedIn:
    """One person of a shared session, which can sign in only as the accounts it created."""

    def __init__(self, session: PreviewClient, login: str) -> None:
        """Keep the shared session and the person's login."""
        self.session = session
        self.login = login

    def call(self, path: str, *arguments: object, **options: object) -> dict[str, Any]:
        """Sign in as this person, then make the request."""
        self.session.call("profile", {"profile": self.login})
        return self.session.call(path, *arguments, **options)


def recorded(accounts: Accounts, account: dict[str, Any]) -> list[tuple[Any, ...]]:
    """Return who recorded each reason of the account, and whether it was the account's own holder."""
    return [
        (c["reason"], c["by"], c["own"])
        for c in accounts.client.call("admin")["accountConflicts"]
        if c["id"] == account["id"]
    ]


def check_own_account(
    session: PreviewClient, check: Callable[..., None], query: Callable[[str], str]
) -> None:
    """Refuse an administrator's reason for their own account while another administrator can record it."""
    could = CONFLICTS["access_administrator", "trader"]
    accounts = Accounts(SignedIn(session, "admin"))
    first = accounts.create("conflict_first_admin", ["access_administrator"])
    second = accounts.create("conflict_second_admin", ["access_administrator"])
    as_first = Accounts(SignedIn(session, "conflict_first_admin"))
    as_second = Accounts(SignedIn(session, "conflict_second_admin"))
    both = ["access_administrator", "trader"]
    for name, given in (
        ("without a reason", {}),
        ("with one", {"conflictReason": "Synthetic own reason"}),
    ):
        refused = as_first.update(first, roles=both, expected=422, **given)
        check(
            f"an administrator cannot give their own account conflicting roles {name}",
            refused["code"] == "own_conflict_reason"
            and could in refused["message"]
            and "Another administrator" in refused["message"]
            and accounts.read("conflict_first_admin") == first,
        )
    check(
        "each administrator is told that another has to record the reason for their own account",
        as_first.client.call("admin")["reasonNeedsAnother"] == first["id"]
        and as_second.client.call("admin")["reasonNeedsAnother"] == second["id"],
    )
    approved = as_second.update(
        first, roles=both, conflictReason="Synthetic second opinion"
    )
    by_second = [("Synthetic second opinion", second["name"], False)]
    check(
        "another administrator records the reason",
        recorded(accounts, first) == by_second,
    )
    renamed = as_first.update(approved, name="Synthetic renamed administrator")
    check(
        "the account's holder can save it without a reason and keeps the one recorded",
        recorded(accounts, first) == by_second,
    )
    refused = as_first.update(renamed, conflictReason="Synthetic own", expected=422)
    check(
        "the account's holder cannot replace the reason another administrator recorded",
        refused["code"] == "own_conflict_reason"
        and recorded(accounts, first) == by_second,
    )
    as_first.update(renamed, roles=["access_administrator"])
    check("the account's holder can give the role up", recorded(accounts, first) == [])
    # Roles held from before the rule, with no reason.
    query(
        "INSERT INTO security.role_grants(id,principal_id,role_id,tenant_id,workspace_id,granted_from,granted_to,revoked) "
        f"SELECT gen_random_uuid(),'{first['id']}',(SELECT id FROM security.roles WHERE code='trader'),tenant_id,workspace_id,"
        "clock_timestamp()-INTERVAL '1 minute','9999-12-31',false FROM security.workspace_memberships "
        f"WHERE principal_id='{first['id']}';"
    )
    held = accounts.read("conflict_first_admin")
    assert held is not None
    refused = as_first.update(held, expected=422)
    check(
        "an administrator with earlier conflicting roles is sent to another administrator",
        refused["code"] == "own_conflict_reason",
    )
    as_second.update(held, conflictReason="Synthetic earlier roles")
    check(
        "who records the reason for them",
        recorded(accounts, first)
        == [("Synthetic earlier roles", second["name"], False)],
    )


def counted_administrator(query: Callable[[str], str], sole: str) -> dict[str, bool]:
    """Return whether the trader counts as another administrator, by what they hold and whether they can sign in.

    Every change is made in one transaction, which is rolled back.
    """
    role = str(uuid4())
    trader = "(SELECT principal_id FROM security.workspace_memberships WHERE login_handle='trader')"
    grant = f"UPDATE security.role_grants SET granted_to={{}} WHERE role_id='{role}';"
    enabled = f"UPDATE security.principals SET enabled={{}} WHERE id={trader};"
    steps = {
        "one administration permission": (
            f"INSERT INTO security.roles(id,code,name) VALUES('{role}','synthetic_partial','Synthetic partial');"
            f"INSERT INTO security.role_permissions VALUES('{role}','ManageAccess');"
            "INSERT INTO security.role_grants(id,principal_id,role_id,tenant_id,workspace_id,granted_from,granted_to,revoked) "
            f"SELECT gen_random_uuid(),principal_id,'{role}',tenant_id,workspace_id,"
            "clock_timestamp()-INTERVAL '1 hour','9999-12-31',false "
            f"FROM security.workspace_memberships WHERE principal_id={trader};"
        ),
        "both": f"INSERT INTO security.role_permissions VALUES('{role}','ManageIdentities');",
        "both, expired": grant.format("clock_timestamp()-INTERVAL '1 minute'"),
        "both, disabled": grant.format("'9999-12-31'") + enabled.format("false"),
        "both, invited": enabled.format("true")
        + "INSERT INTO security.hosted_accounts(principal_id,issuer,tenant_id,workspace_id) "
        "SELECT principal_id,'https://synthetic.invalid',tenant_id,workspace_id "
        f"FROM security.workspace_memberships WHERE principal_id={trader};",
        "both, invitation accepted": "UPDATE security.hosted_accounts "
        f"SET login='synthetic_trader',password_hash='synthetic' WHERE principal_id={trader};",
    }
    answer = (
        "SELECT 'counted '||security.another_administrator(tenant_id,workspace_id,principal_id) "
        f"FROM security.workspace_memberships WHERE principal_id='{sole}';"
    )
    output = query(
        f"BEGIN;{''.join(step + answer for step in steps.values())}ROLLBACK;"
    )
    counted = [
        line.endswith("true")
        for line in output.splitlines()
        if line.startswith("counted")
    ]
    return dict(zip(steps, counted, strict=True))


def check_sole_administrator(
    session: PreviewClient, check: Callable[..., None], query: Callable[[str], str]
) -> None:
    """Let the only administrator record their own reason, listed as their own until another replaces it."""
    accounts = Accounts(SignedIn(session, "admin"))
    sole = accounts.create("conflict_sole_admin", ["access_administrator"])
    other = accounts.create("conflict_other_admin", ["access_administrator"])
    accounts.create("conflict_admin_service", ["access_administrator"], kind="service")
    as_sole = Accounts(SignedIn(session, "conflict_sole_admin"))
    as_other = Accounts(SignedIn(session, "conflict_other_admin"))
    # Every other person who administers access stands down for this check, and is restored after it.
    others = (
        "FROM security.workspace_memberships m JOIN security.principals p ON p.id=m.principal_id "
        "WHERE m.enabled AND p.kind='human' AND security.principal_has_permission("
        "m.principal_id,m.tenant_id,m.workspace_id,'ManageAccess',clock_timestamp()) "
        f"AND m.principal_id NOT IN('{sole['id']}','{other['id']}')"
    )
    standing_down = query(
        f"SELECT string_agg(quote_literal(m.principal_id),',') {others};"
    )
    change = (
        "UPDATE security.workspace_memberships SET enabled={} "
        f"WHERE principal_id IN({standing_down.strip()});"
    )
    query(change.format("false"))
    try:
        both = ["access_administrator", "trader"]
        refused = as_sole.update(
            sole, roles=both, conflictReason="Synthetic one-person desk", expected=422
        )
        suspended = as_sole.update(other, enabled=False)
        check(
            "one other administrator is enough to refuse, and a suspended one or a service is not",
            refused["code"] == "own_conflict_reason"
            and as_sole.client.call("admin")["reasonNeedsAnother"] is None,
        )
        check(
            "only someone who can sign in and change accounts counts, not before their invitation is accepted",
            counted_administrator(query, sole["id"])
            == {
                "one administration permission": False,
                "both": True,
                "both, expired": False,
                "both, disabled": False,
                "both, invited": False,
                "both, invitation accepted": True,
            },
        )
        operation = str(uuid4())
        own = as_sole.update(
            sole,
            roles=both,
            conflictReason="Synthetic one-person desk",
            operationId=operation,
        )
        by_holder = [("Synthetic one-person desk", sole["name"], True)]
        check(
            "the only administrator records their own reason, listed as their own",
            recorded(as_sole, sole) == by_holder,
        )
        as_sole.update(suspended, enabled=True)
        retried = as_sole.update(
            sole,
            roles=both,
            conflictReason="Synthetic one-person desk",
            operationId=operation,
        )
        check(
            "a second administrator leaves that reason in force and a retry returns its outcome",
            recorded(as_other, sole) == by_holder and retried == own,
        )
        as_other.update(own, conflictReason="Synthetic one-person desk")
        check(
            "another administrator who gives the same reason replaces it with their own record",
            recorded(as_other, sole)
            == [("Synthetic one-person desk", other["name"], False)],
        )
    finally:
        query(change.format("true"))
