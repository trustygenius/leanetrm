"""Native PostgreSQL 19 check that a save holds up its own workspace only.

Applies every migration to a disposable cluster that holds two synthetic
workspaces, each with its own market catalog. A save publishes a date schedule
and a read resolves current knowledge, which certifies what was published:

- Structure: only work on the whole installation takes one fixed lock for it.
- Waiting: while a workspace's save is open, that workspace's saves and current
  reads wait and another workspace's do not; work on the whole database waits
  for every save, and every save for it.
- Order: with several sessions of both workspaces publishing and reading at once,
  each catalog's publications stay numbered without gaps in commit order.
"""

from __future__ import annotations

import argparse
import re
import subprocess
from concurrent.futures import ThreadPoolExecutor
from contextlib import contextmanager
from dataclasses import dataclass
from pathlib import Path
from typing import TYPE_CHECKING

from check_curves_load_performance import SOURCE, Cluster, check

if TYPE_CHECKING:
    from collections.abc import Generator

SAVES = 730849102
# An advisory lock whose key is not derived from the records it protects.
FIXED_LOCK = re.compile(
    r"pg_(?:try_)?advisory_(?:xact_)?lock(?:_shared)?\s*\("
    r"(?!\s*hashtextextended\(|\s*[0-9]+\s*,\s*hashtext\()",
    re.IGNORECASE,
)
NO_CATALOG = re.compile(r"security\.lock_workspace\(\s*\w+\s*\)", re.IGNORECASE)
# Routines whose lock covers the installation, not one workspace's records.
INSTALLATION_LOCKS = {
    # Create partitions that every workspace's rows share.
    "market_data.ensure_curve_grid_slab_partitions",
    "market_data.ensure_interval_series_partitions",
    "power_data.ensure_price_partitions",
    # Keep one price collector at a time.
    "power_data.update_job",
    "power_data.worker_lock",
    # Seal the whole database for a server upgrade.
    "security.admit_postgresql_upgrade",
    "security.prepare_postgresql_upgrade",
    # Locks one workspace, or the database for a caller without one.
    "security.lock_workspace",
}
# Routines that run only within a request, which names their workspace.
REQUEST_ONLY = {
    "assistant.pin_market_turn",
    "assistant.resolve_turn_context",
    "automation.publish_pilot_close",
    "automation.publish_pilot_report",
    "automation.publish_pilot_report_pre_renewal",
    "market_data.append_interval_series_revision",
}
WAITED = "55P03"
SESSIONS = 3
ROUNDS = 20


@dataclass(frozen=True)
class Workspace:
    """A synthetic workspace; its one key names every record it needs."""

    name: str
    key: str

    def draft(self, number: int) -> str:
        """Return the identifier of one of the workspace's draft schedules."""
        return f"{self.key[:24]}{number:012d}"

    def publish(self, number: int) -> str:
        """Return the statement that publishes a draft schedule."""
        return f"SELECT security.publish_date_schedule('{self.key}','{self.draft(number)}',1,1);"

    def read(self) -> str:
        """Return the statement that resolves the workspace's current knowledge."""
        return (
            f"SELECT security.resolve_operation_context('{self.key}','2026-06-01',NULL);"
            "SELECT security.finish_operation_read();"
        )


A = Workspace("a", "aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa")
B = Workspace("b", "bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb")


def fixture(workspace: Workspace) -> str:
    """Return the SQL that creates a workspace, its person and its drafts."""
    name, key = workspace.name, workspace.key
    return f"""
INSERT INTO security.tenants VALUES('{key}','tenant_{name}');
INSERT INTO security.workspaces VALUES('{key}','{key}','workspace_{name}');
INSERT INTO security.principals VALUES('{key}','human',true);
INSERT INTO security.identity_bindings VALUES('https://identity.invalid','{name}','{key}','human_interactive');
INSERT INTO security.workspace_memberships VALUES('{key}','{key}','{key}','person_{name}','Person {name}',true,1);
INSERT INTO security.roles VALUES('{key}','role_{name}','Role {name}');
INSERT INTO security.role_permissions SELECT '{key}',code FROM security.permissions;
INSERT INTO security.role_grants VALUES('{key}','{key}','{key}','{key}','{key}','2020-01-01','2100-01-01',false);
INSERT INTO market_data.catalogs VALUES('{key}','catalog_{name}');
INSERT INTO security.market_catalog_scopes VALUES('{key}','{key}','{key}');
INSERT INTO market_data.date_schedules SELECT '{key}',('{key[:24]}'||lpad(n::text,12,'0'))::uuid,'oe.s'||n
 FROM generate_series(1,{SESSIONS * ROUNDS + 9}) n;
INSERT INTO market_data.date_schedule_versions(catalog_id,schedule_id,version,generation,state,definition,selection,
 effective_from,effective_to,engine_version)
SELECT catalog_id,id,1,1,'draft',jsonb_build_object('symbol',symbol,'dates',jsonb_build_array('2026-06-01')),'on_or_after','2026-01-01','2027-01-01','date_schedule_v3'
 FROM market_data.date_schedules WHERE catalog_id='{key}';
"""


def tokens(cluster: Cluster, workspace: Workspace, count: int) -> list[str]:
    """Issue request tokens to the workspace's person."""
    return cluster.query(
        "SET SESSION AUTHORIZATION openetrm_authenticator;SELECT security.issue_context("
        f"'https://identity.invalid','{workspace.name}','human_interactive','{workspace.key}',"
        f"'{workspace.key}',NULL,'openetrm_runtime',300) FROM generate_series(1,{count});"
    ).splitlines()


def request(token: str, body: str) -> str:
    """Return a runtime request left open after its body."""
    return (
        "SET SESSION AUTHORIZATION openetrm_runtime;BEGIN;"
        f"SELECT security.use_context('{token}');{body}"
    )


@contextmanager
def held(cluster: Cluster, sql: str) -> Generator[None]:
    """Keep a transaction open while the caller tries others beside it."""
    with subprocess.Popen(
        cluster.psql,
        env=cluster.env,
        stdin=subprocess.PIPE,
        stdout=subprocess.PIPE,
        stderr=subprocess.STDOUT,
        text=True,
    ) as process:
        assert process.stdin
        assert process.stdout
        process.stdin.write(f"{sql}\n\\echo READY\n")
        process.stdin.flush()
        printed = []
        for line in process.stdout:
            if line.strip() == "READY":
                break
            printed.append(line)
        else:
            raise AssertionError("".join(printed))
        try:
            yield
        finally:
            process.stdin.write("COMMIT;\n")
            process.stdin.close()


def outcome(cluster: Cluster, sql: str) -> str:
    """Run a transaction that gives up on a lock quickly; return its error code."""
    done = cluster.query_raw(
        f"\\set VERBOSITY verbose\nSET lock_timeout='400ms';{sql}COMMIT;"
    )
    if done.returncode == 0:
        return "done"
    code = re.search(r"ERROR: +([0-9A-Z]{5}):", done.stderr)
    assert code, done.stderr
    return code[1]


def structure(cluster: Cluster) -> None:
    """Check that no save takes a lock shared by every workspace."""
    bodies = cluster.query(
        "SELECT p.oid::regproc||'|'||replace(p.prosrc,chr(10),' ') FROM pg_proc p "
        "WHERE p.pronamespace::regnamespace::text !~ '^pg_|^information_schema$';"
    ).splitlines()
    fixed = {line.partition("|")[0] for line in bodies if FIXED_LOCK.search(line)}
    check(
        "only installation-wide routines take a fixed lock",
        fixed == INSTALLATION_LOCKS,
        sorted(fixed ^ INSTALLATION_LOCKS),
    )
    unnamed = {line.partition("|")[0] for line in bodies if NO_CATALOG.search(line)}
    check(
        "every routine a worker can run names its catalog",
        unnamed == REQUEST_ONLY,
        sorted(unnamed ^ REQUEST_ONLY),
    )
    sources = {
        path.name
        for path in (SOURCE / "src").rglob("*.cs")
        if FIXED_LOCK.search(path.read_text())
    }
    check(
        "only the single agent worker takes a fixed lock in the application",
        sources == {"AgentWorker.cs"},
        sorted(sources),
    )


def waiting(cluster: Cluster) -> None:
    """Check who waits for an open save, and for work on the whole database."""
    supply = {workspace: iter(tokens(cluster, workspace, 20)) for workspace in (A, B)}

    def act(workspace: Workspace, body: str) -> str:
        return outcome(cluster, request(next(supply[workspace]), body))

    def attempts(workspace: Workspace) -> tuple[str, str]:
        # The save is undone, so its draft serves every attempt.
        return (
            act(workspace, f"{workspace.publish(2)}ROLLBACK;BEGIN;"),
            act(workspace, workspace.read()),
        )

    done, waited = ("done", "done"), (WAITED, WAITED)
    everything = f"BEGIN;SELECT pg_advisory_xact_lock({SAVES});"

    def pair(label: str, expected: dict[Workspace, tuple[str, str]]) -> None:
        found = {workspace: attempts(workspace) for workspace in (A, B)}
        check(label, found == expected, found)

    with held(cluster, request(next(supply[A]), A.publish(1))):
        pair(
            "an open save holds up its own workspace only",
            {A: waited, B: done},
        )
        check(
            "work on the whole database waits for an open save",
            outcome(cluster, everything) == WAITED,
        )
    with held(cluster, everything):
        pair("every save waits for work on the whole database", {A: waited, B: waited})
    with held(
        cluster,
        request(next(supply[B]), f"SELECT security.lock_workspace({SAVES},'{A.key}');"),
    ):
        pair(
            "a request that names another workspace's catalog locks its own workspace",
            {A: done, B: waited},
        )
    with held(cluster, f"BEGIN;SELECT security.lock_workspace({SAVES},'{A.key}');"):
        pair(
            "a worker without a request locks its catalog's workspace",
            {A: waited, B: done},
        )
    for label, argument in (
        ("no catalog", ""),
        ("an unknown catalog", ",gen_random_uuid()"),
    ):
        with held(cluster, f"BEGIN;SELECT security.lock_workspace({SAVES}{argument});"):
            pair(
                f"a worker without a request and {label} locks every workspace",
                {A: waited, B: waited},
            )


def order(cluster: Cluster) -> None:
    """Check each catalog's publication order under concurrent saves and reads."""
    scripts = []
    for workspace in (A, B):
        supply = iter(tokens(cluster, workspace, SESSIONS * ROUNDS * 2))
        for session in range(SESSIONS):
            numbers = range(10 + session * ROUNDS, 10 + (session + 1) * ROUNDS)
            scripts.append(
                "\n".join(
                    request(
                        next(supply), f"{workspace.publish(n)}SELECT pg_sleep(0.01);"
                    )
                    + "COMMIT;"
                    + request(next(supply), f"{workspace.read()}COMMIT;")
                    for n in numbers
                )
            )
    with ThreadPoolExecutor(len(scripts)) as pool:
        results = list(pool.map(cluster.query_raw, scripts))
    failures = {r.stderr.strip() for r in results if r.returncode}
    check("concurrent saves and reads all finish", not failures, failures)
    for workspace in (A, B):
        published = cluster.query(
            "SELECT count(*) FROM market_data.date_schedule_versions "
            f"WHERE catalog_id='{workspace.key}' AND state='published';"
        )
        assert int(published) >= SESSIONS * ROUNDS
        found = cluster.query(
            "SELECT count(*),max(publication_order),bool_and(coalesce(known_from>before,true)) FROM("
            "SELECT publication_order,known_from,lag(known_from) OVER(ORDER BY publication_order) before "
            f"FROM market_data.knowledge_publications WHERE catalog_id='{workspace.key}') p;"
        )
        check(
            f"workspace {workspace.name}'s publications are numbered in commit order",
            found == f"{published}|{published}|t",
            found,
        )


def main() -> None:
    """Run the check in a disposable cluster."""
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--pg-bin", type=Path, required=True)
    cluster = Cluster(parser.parse_args().pg_bin)
    try:
        cluster.start()
        cluster.query((SOURCE / "db/bootstrap.sql").read_text())
        for migration in sorted((SOURCE / "db/migrations").glob("*.sql")):
            cluster.query(migration.read_text())
        cluster.query(fixture(A) + fixture(B))
        verify(cluster)
    finally:
        cluster.stop()


def verify(cluster: Cluster) -> None:
    """Check a cluster that holds the complete schema and both workspaces."""
    structure(cluster)
    waiting(cluster)
    order(cluster)
    print("Workspace save check passed")


if __name__ == "__main__":
    main()
