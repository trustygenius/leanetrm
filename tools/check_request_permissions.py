"""Native PostgreSQL 19 check that a request looks up its permissions once (0585).

A request's permissions are recorded when it is admitted, with the instant the
first of them ends and the count of access changes made so far. A permission
check answers from that record only while it is current, and otherwise looks the
permission up as before:

- Work: repeated checks of a permission a request holds look up no grant.
- Answers: every permission of every kind of request is answered as its grants,
  delegation and token say, read independently of the check.
- Time: a permission ends with its grant, and starts with it, within a request.
- Changes: an access change the request itself makes applies at once; another
  session's waits for the request and applies to the next one.
- Custody: a request cannot read or write what it is recorded to hold.
"""

from __future__ import annotations

import argparse
from pathlib import Path
from uuid import uuid4

from check_curves_load_performance import SOURCE, Cluster, check
from check_workspace_saves import WAITED, held, outcome

MIGRATION = "0585_request_permissions.sql"
WORKSPACE = "aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa"
OTHER = "ffffffff-ffff-4fff-8fff-ffffffffffff"
PERSON = "bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb"
SERVICE = "cccccccc-cccc-4ccc-8ccc-cccccccccccc"
AGENT = "dddddddd-dddd-4ddd-8ddd-dddddddddddd"
DELEGATION = "eeeeeeee-eeee-4eee-8eee-eeeeeeeeeeee"
READER = "11111111-1111-4111-8111-111111111111"
BOOKER = "22222222-2222-4222-8222-222222222222"
SCOPE = f"'{WORKSPACE}','{WORKSPACE}'"
LOOKUP = "security.principal_has_permission(uuid,uuid,uuid,text,timestamptz)"
# What each function was when the migration was written, and how it can drift.
GUARDED = (
    "security.use_context(uuid)",
    "security.has_permission(text)",
    LOOKUP,
)

FIXTURE = f"""
INSERT INTO security.tenants VALUES('{WORKSPACE}','tenant_a');
INSERT INTO security.workspaces VALUES({SCOPE},'workspace_a');
INSERT INTO security.tenants VALUES('{OTHER}','tenant_b');
INSERT INTO security.workspaces VALUES('{WORKSPACE}','{OTHER}','workspace_b'),('{OTHER}','{OTHER}','workspace_c');
INSERT INTO security.principals VALUES('{PERSON}','human',true),('{SERVICE}','service',true),('{AGENT}','agent',true);
INSERT INTO security.workspace_memberships VALUES({SCOPE},'{PERSON}','person','Synthetic person',true,1),
 ({SCOPE},'{SERVICE}','service','Synthetic service',true,1),({SCOPE},'{AGENT}','agent','Synthetic agent',true,1);
INSERT INTO security.roles VALUES('{READER}','synthetic_reader','Synthetic reader'),('{BOOKER}','synthetic_booker','Synthetic booker');
INSERT INTO security.role_permissions VALUES('{READER}','ReadMarketData'),('{READER}','ReadTrades'),('{READER}','CreateDelegations'),('{BOOKER}','BookTrade');
INSERT INTO security.role_grants VALUES('{uuid4()}','{PERSON}','{READER}',{SCOPE},'2020-01-01','2100-01-01',false),
 ('{uuid4()}','{SERVICE}','{READER}',{SCOPE},'2020-01-01','2100-01-01',false);
"""


def grant(principal: str, role: str, start: str, end: str) -> str:
    """Return the statement that grants a role between two offsets from now."""
    return (
        f"INSERT INTO security.role_grants VALUES('{uuid4()}','{principal}','{role}',{SCOPE},"
        f"clock_timestamp()+interval '{start}',clock_timestamp()+interval '{end}',false);"
    )


def context(
    actor: str = PERSON,
    delegation: str | None = None,
    lasts: str = "5 minutes",
) -> tuple[str, str]:
    """Return a new request token and the statement that issues it."""
    token = str(uuid4())
    delegated = f"'{delegation}'" if delegation else "NULL"
    return token, (
        "INSERT INTO security.request_contexts(id,actor_id,tenant_id,workspace_id,delegation_id,runtime_login,expires_at)"
        f"VALUES('{token}','{actor}',{SCOPE},{delegated},'openetrm_runtime',clock_timestamp()+interval '{lasts}');"
    )


def admit(token: str) -> str:
    """Return the statements that admit a request as the application does."""
    return (
        "SET LOCAL SESSION AUTHORIZATION openetrm_runtime;"
        f"SELECT 'admitted' FROM security.use_context('{token}');"
    )


def ask(*permissions: str) -> str:
    """Return one statement that asks whether the request holds permissions."""
    asked = "||'|'||".join(
        f"security.has_permission('{name}')::text" for name in permissions
    )
    return f"SELECT {asked};"


AS_OWNER = "RESET SESSION AUTHORIZATION;"
AS_REQUEST = "SET LOCAL SESSION AUTHORIZATION openetrm_runtime;"


def answers(cluster: Cluster, before: str, issued: tuple[str, str], body: str) -> list:
    """Run a request that is undone afterwards; return what it printed."""
    token, issue = issued
    printed = cluster.query(f"BEGIN;{before}{issue}{admit(token)}{body}ROLLBACK;")
    lines = printed.splitlines()
    assert lines[0] == "admitted", printed
    return lines[1:]


def work(cluster: Cluster) -> None:
    """Count the grant lookups of one request that asks many times."""
    looked_up = (
        f"SELECT coalesce(pg_stat_get_xact_function_calls('{LOOKUP}'::regprocedure),0);"
    )
    many = (
        "SELECT count(*) FROM generate_series(1,500) n WHERE "
        "security.has_permission(CASE WHEN n%2=0 THEN 'ReadTrades' ELSE 'ReadMarketData' END);"
    )
    for actor, name in ((PERSON, "person"), (SERVICE, "service account")):
        printed = answers(
            cluster,
            "SET LOCAL track_functions='all';",
            context(actor),
            many + looked_up,
        )
        check(
            f"a {name}'s 500 checks of permissions it holds look up no grant",
            printed == ["500", "0"],
            printed,
        )
    printed = answers(
        cluster,
        "SET LOCAL track_functions='all';",
        context(),
        ask("BookTrade") + looked_up,
    )
    check(
        "a permission the request does not hold is refused without a lookup",
        printed == ["false", "0"],
        printed,
    )


def kinds(cluster: Cluster) -> None:
    """Compare every permission of every kind of request with its grants."""
    delegated = (
        f"INSERT INTO security.role_grants SELECT '{uuid4()}','{AGENT}',id,{SCOPE},'2020-01-01','2100-01-01',false FROM security.roles WHERE code='agent_reader';"
        f"INSERT INTO security.agent_delegations VALUES('{DELEGATION}','{AGENT}','{PERSON}',{SCOPE},'2020-01-01','2100-01-01',false);"
        f"INSERT INTO security.delegation_permissions VALUES('{DELEGATION}','ReadMarketData'),('{DELEGATION}','BookTrade');"
    )
    every = (
        "SELECT coalesce(string_agg(code,',' ORDER BY code),'') FROM security.permissions "
        "WHERE security.has_permission(code);"
    )
    booking = grant(PERSON, BOOKER, "-1 minute", "1 hour")
    elsewhere = "".join(
        f"INSERT INTO security.workspace_memberships VALUES({scope},'{PERSON}','person','Synthetic person',true,1);"
        f"INSERT INTO security.role_grants VALUES('{uuid4()}','{PERSON}','{BOOKER}',{scope},'2020-01-01','2100-01-01',false);"
        for scope in (f"'{WORKSPACE}','{OTHER}'", f"'{OTHER}','{OTHER}'")
    )
    # A scheduled run's request holds what its run allows, and this one's run is not running.
    run, scheduled = context(SERVICE)
    scheduled += (
        "SET LOCAL session_replication_role=replica;"
        f"INSERT INTO automation.pilot_run_contexts VALUES('{run}','{uuid4()}',1,'{uuid4()}','openetrm_runtime');"
        "SET LOCAL session_replication_role=origin;"
    )
    filled, agent = context(AGENT, DELEGATION)
    agent += (
        "UPDATE security.request_contexts SET held_permissions=ARRAY['BookTrade'],held_until='infinity',"
        f"held_generation=(SELECT generation FROM security.epoch) WHERE id='{filled}';"
    )
    cases = (
        (
            "a person",
            booking,
            context(),
            "BookTrade,CreateDelegations,ReadMarketData,ReadTrades",
        ),
        (
            "a service account",
            booking,
            context(SERVICE),
            "CreateDelegations,ReadMarketData,ReadTrades",
        ),
        ("an agent", booking + delegated, context(AGENT, DELEGATION), "ReadMarketData"),
        ("an agent without its delegation", delegated, context(AGENT), ""),
        (
            "a person presenting a delegation",
            delegated,
            context(PERSON, DELEGATION),
            "",
        ),
        ("a scheduled run that has ended", "", (run, scheduled), ""),
        (
            "an agent whose request already had a record",
            delegated,
            (filled, agent),
            "ReadMarketData",
        ),
        (
            "a person with more in another workspace and another tenant",
            elsewhere,
            context(),
            "CreateDelegations,ReadMarketData,ReadTrades",
        ),
        (
            "a person whose account was disabled before the request",
            f"UPDATE security.principals SET enabled=false WHERE id='{PERSON}';",
            context(),
            "",
        ),
        (
            "a person whose membership was disabled before the request",
            f"UPDATE security.workspace_memberships SET enabled=false WHERE principal_id='{PERSON}';",
            context(),
            "",
        ),
    )
    for name, before, issued, expected in cases:
        printed = answers(
            cluster,
            "GRANT SELECT ON security.permissions TO openetrm_runtime;" + before,
            issued,
            every,
        )
        held_now = "".join(printed)
        check(
            f"{name} holds exactly what the grants give", held_now == expected, held_now
        )
    recorded = (
        AS_OWNER + "SELECT held_permissions IS NOT NULL FROM security.request_contexts "
        "WHERE backend_pid=pg_backend_pid();"
    )
    token, issue = context()
    api_token = str(uuid4())
    limited = (
        "INSERT INTO security.identity_bindings VALUES('https://identity.invalid','person',"
        f"'{PERSON}','human_interactive');INSERT INTO security.api_tokens(id,tenant_id,workspace_id,principal_id,"
        "identity_issuer,identity_subject,login_kind,name,token_prefix,token_digest,scopes,operation_id,created_by,expires_at)"
        f"VALUES('{api_token}',{SCOPE},'{PERSON}','https://identity.invalid','person','human_interactive','Synthetic',"
        f"'oet_00000000',repeat('0',64),ARRAY['ReadTrades'],'{uuid4()}','{PERSON}',clock_timestamp()+interval '1 day');"
    )
    issue += f"UPDATE security.request_contexts SET api_token_id='{api_token}' WHERE id='{token}';"
    printed = answers(
        cluster, limited, (token, issue), ask("ReadTrades", "ReadMarketData") + recorded
    )
    check(
        "an API token holds only its scopes and is looked up each time",
        printed == ["true|false", "f"],
        printed,
    )
    printed = answers(cluster, delegated, context(AGENT, DELEGATION), recorded)
    check("an agent is looked up each time", printed == ["f"], printed)
    printed = answers(cluster, "", context(), recorded)
    check("a person's own request is recorded", printed == ["t"], printed)
    token, issue = context()
    unbound = cluster.query(
        f"BEGIN;{issue}SET LOCAL SESSION AUTHORIZATION openetrm_runtime;{ask('ReadTrades')}ROLLBACK;"
    )
    check("a request that was not admitted holds nothing", unbound == "false", unbound)
    nothing = answers(
        cluster, "", (token, issue), "SELECT security.has_permission(NULL);"
    )
    check("no permission is not a permission", nothing == ["f"], nothing)


def time(cluster: Cluster) -> None:
    """Check permissions whose grants end or start while a request runs."""
    asked = ask("ReadTrades", "BookTrade")
    later = "SELECT FROM pg_sleep(1.3);"
    cases = (
        (
            "a permission ends with its grant and leaves the others",
            grant(PERSON, BOOKER, "-1 minute", "1 second"),
            ["true|true", "true|false"],
        ),
        (
            "a permission starts with its grant",
            grant(PERSON, BOOKER, "1 second", "1 hour"),
            ["true|false", "true|true"],
        ),
        (
            "a permission lasts until the last of its grants ends",
            grant(PERSON, BOOKER, "-1 minute", "1 second")
            + grant(PERSON, BOOKER, "-1 minute", "1 hour"),
            ["true|true", "true|true"],
        ),
        (
            "a permission passes from one grant to the next",
            grant(PERSON, BOOKER, "-1 minute", "1 second")
            + grant(PERSON, BOOKER, "500 milliseconds", "1 hour"),
            ["true|true", "true|true"],
        ),
    )
    for name, before, expected in cases:
        printed = answers(cluster, before, context(), asked + later + asked)
        check(name, printed == expected, printed)
    printed = answers(cluster, "", context(lasts="1 second"), asked + later + asked)
    check(
        "every permission ends with the request's own time",
        printed == ["true|false", "false|false"],
        printed,
    )


def own_changes(cluster: Cluster) -> None:
    """Check access changes made by the request's own transaction."""
    person = f"principal_id='{PERSON}'"
    asked = ask("ReadTrades", "BookTrade")
    removals = {
        "its grant is revoked": f"UPDATE security.role_grants SET revoked=true WHERE {person};",
        "its grant is shortened": f"UPDATE security.role_grants SET granted_to=clock_timestamp() WHERE {person};",
        "its role loses the permission": f"DELETE FROM security.role_permissions WHERE role_id='{READER}' AND permission='ReadTrades';",
        "its membership is disabled": f"UPDATE security.workspace_memberships SET enabled=false WHERE {person};",
        "its account is disabled": f"UPDATE security.principals SET enabled=false WHERE id='{PERSON}';",
    }
    for name, change in removals.items():
        printed = answers(
            cluster, "", context(), asked + AS_OWNER + change + AS_REQUEST + asked
        )
        check(
            f"a permission ends at once when {name}",
            printed == ["true|false", "false|false"],
            printed,
        )
        printed = answers(
            cluster,
            "",
            context(),
            f"SAVEPOINT s;{AS_OWNER}{change}{AS_REQUEST}{asked}ROLLBACK TO s;{asked}",
        )
        check(
            f"undoing it restores the permission when {name}",
            printed == ["false|false", "true|false"],
            printed,
        )
    printed = answers(
        cluster,
        "",
        context(),
        asked
        + AS_OWNER
        + grant(PERSON, BOOKER, "-1 minute", "1 hour")
        + AS_REQUEST
        + asked,
    )
    check(
        "a permission granted within the request is held at once",
        printed == ["true|false", "true|true"],
        printed,
    )


def other_changes(cluster: Cluster) -> None:
    """Check access changes that another session makes while a request runs."""
    revoke = (
        f"UPDATE security.role_grants SET revoked=true WHERE principal_id='{PERSON}';"
    )
    tokens = [context() for _ in range(2)]
    cluster.query("".join(issue for _, issue in tokens))
    with held(cluster, f"BEGIN;{admit(tokens[0][0])}{ask('ReadTrades')}"):
        waited = outcome(cluster, f"BEGIN;{revoke}")
    check("revoking access waits for a request that holds it", waited == WAITED, waited)
    cluster.query(revoke)
    printed = cluster.query(f"BEGIN;{admit(tokens[1][0])}{ask('ReadTrades')}COMMIT;")
    check(
        "the next request no longer holds revoked access",
        printed.splitlines() == ["admitted", "false"],
        printed,
    )
    cluster.query(revoke.replace("true", "false"))


def custody(cluster: Cluster) -> None:
    """Check that only the admission records what a request holds."""
    columns = "held_permissions,held_until,held_generation"
    for name, sql in (
        ("read", f"SELECT {columns} FROM security.request_contexts;"),
        (
            "write",
            "UPDATE security.request_contexts SET held_permissions=ARRAY['BookTrade'];",
        ),
        ("reset the change count", "UPDATE security.epoch SET generation=0;"),
    ):
        token, issue = context()
        refused = cluster.query_raw(f"BEGIN;{issue}{admit(token)}{sql}ROLLBACK;")
        check(
            f"a request cannot {name}"
            + ("" if " " in name else " what it is recorded to hold"),
            refused.returncode != 0 and "permission denied" in refused.stderr,
            refused.stderr,
        )
    recorded = f"SELECT count(*) FROM security.request_contexts WHERE num_nonnulls({columns}) NOT IN(0,3);"
    partial = cluster.query_raw(
        f"BEGIN;{context()[1]}UPDATE security.request_contexts SET held_until=clock_timestamp();ROLLBACK;"
    )
    check(
        "a request's record is complete or absent",
        cluster.query(recorded) == "0" and "request_held_permissions" in partial.stderr,
        partial.stderr,
    )


def upgrade(cluster: Cluster, migration: str) -> None:
    """Check that the migration refuses functions it was not written against."""
    drifts = [
        f"ALTER TABLE security.{table} DISABLE TRIGGER USER;"
        for table in (
            "principals",
            "workspace_memberships",
            "role_grants",
            "role_permissions",
        )
    ]
    for signature in GUARDED:
        drifts += (
            f"ALTER FUNCTION {signature} SET work_mem='64kB';",
            f"ALTER FUNCTION {signature} STABLE;",
            f"ALTER FUNCTION {signature} SECURITY INVOKER;",
            f"ALTER FUNCTION {signature} OWNER TO CURRENT_USER;",
            f"GRANT EXECUTE ON FUNCTION {signature} TO PUBLIC;",
        )
    body = migration.replace("BEGIN;", "", 1).rsplit("COMMIT;", 1)[0]
    for drift in drifts:
        refused = cluster.query_raw(f"BEGIN;{drift}{body}ROLLBACK;")
        check(
            f"the upgrade refuses {drift.split(';')[0]}",
            "request_permissions" in refused.stderr,
            refused.stderr,
        )


def main() -> None:
    """Run the checks against a disposable cluster."""
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--pg-bin", type=Path, required=True)
    cluster = Cluster(parser.parse_args().pg_bin)
    try:
        cluster.start()
        migrations = sorted((SOURCE / "db/migrations").glob("[0-9]*_*.sql"))
        cluster.query(
            (SOURCE / "db/bootstrap.sql").read_text()
            + "\n".join(p.read_text() for p in migrations if p.name < MIGRATION)
        )
        cluster.query(FIXTURE)
        target = SOURCE / "db/migrations" / MIGRATION
        if target.exists():
            upgrade(cluster, target.read_text())
            cluster.query(
                "\n".join(p.read_text() for p in migrations if p.name >= MIGRATION)
            )
        kinds(cluster)
        time(cluster)
        own_changes(cluster)
        other_changes(cluster)
        work(cluster)
        custody(cluster)
    finally:
        cluster.stop()


if __name__ == "__main__":
    main()
