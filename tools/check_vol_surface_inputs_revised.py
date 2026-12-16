"""Native PostgreSQL 19 qualification of ``security.vol_surface_inputs_revised``.

A stored surface's inputs count as revised when a later, visible revision of a
pinned observation is known at the bound context. The check establishes the
answers at contexts captured before and after synthetic revisions, the
refusals and the function's definition, under two planning conditions.

Its planner statistics were gathered before the exchange example's catalog
held any row and never since, and each read carries a statement bound. A
function that finds the later revisions in a separate step but is planned for
its literal catalog runs past that bound here. The function as it stood
before migration 0544 does not: its failure under such statistics is the
``--vol-surface-valuation-check`` preview's to show.

The reads are then repeated with the planner's index and hash strategies
disabled, and must give the same answers from a number of
knowledge-visibility evaluations bounded by the revisions that exist, not by
the observations scanned. The function before migration 0544 runs past the
bound there.
"""

from __future__ import annotations

import argparse
import hashlib
import json
import os
import shlex
import shutil
import subprocess
import sys
import tempfile
from pathlib import Path
from uuid import uuid4

SOURCE = Path(__file__).resolve().parents[1]
MODEL = "smile_quadratic_log_moneyness_v1"
CRR = "american_futures_option_crr_v1"
FUNCTION = "security.vol_surface_inputs_revised(uuid,uuid)"
VISIBILITY = "security.market_fact_visible(uuid,uuid,uuid)"
PORT = "55526"
# Strategies that let a join reach its rows without evaluating a filter on
# every row of the table: without them only the statement's own shape bounds
# how often the visibility function runs.
ADVERSARIAL_PLANNER = (
    "enable_indexscan",
    "enable_indexonlyscan",
    "enable_bitmapscan",
    "enable_hashjoin",
    "enable_mergejoin",
    "enable_material",
    "enable_memoize",
)
# Below the 15 s request deadline; a read that keys its joins answers in
# milliseconds.
STATEMENT_BOUND = "10s"
# The number of inputs the example's fitted surface pins.
PINS = 138


class Cluster:
    """Disposable PostgreSQL 19 cluster owned by this check."""

    def __init__(self, pg_bin: Path) -> None:
        """Choose the temporary directory and the psql invocation."""
        self.pg = pg_bin.resolve()
        self.env = {k: v for k, v in os.environ.items() if not k.startswith("PG")}
        self.env["PGTZ"] = "UTC"
        self.owned = Path(
            tempfile.mkdtemp(prefix="openetrm-vol-revised-", dir="/tmp")
        ).resolve()
        self.data = self.owned / "data"
        self.psql = [
            str(self.pg / "psql"),
            "-X",
            "-h",
            str(self.owned),
            "-p",
            PORT,
            "-U",
            "preview_owner",
            "-d",
            "postgres",
            "-qAt",
            "-v",
            "ON_ERROR_STOP=1",
        ]
        self.started = False
        self.transport = None

    def start(self) -> None:
        """Initialize and start the cluster, counting function calls."""
        subprocess.run(
            [
                str(self.pg / "initdb"),
                "-D",
                str(self.data),
                "--auth-local=trust",
                "--auth-host=reject",
                "--encoding=UTF8",
                "--locale=C",
                "--no-instructions",
                "--username=preview_owner",
            ],
            check=True,
            capture_output=True,
            env=self.env,
            cwd=SOURCE,
        )
        self.started = True
        options = ["-k", str(self.owned), "-h", "", "-p", PORT]
        for setting in (
            "track_commit_timestamp=on",
            "track_functions=pl",
            "autovacuum=off",
        ):
            options += ["-c", setting]
        subprocess.run(
            [
                str(self.pg / "pg_ctl"),
                "-D",
                str(self.data),
                "-w",
                "-t",
                "15",
                "-l",
                str(self.owned / "postgres.log"),
                "-o",
                shlex.join(options),
                "start",
            ],
            check=True,
            capture_output=True,
            env=self.env,
            cwd=SOURCE,
        )
        assert Path(self.query("SHOW data_directory;")).resolve() == self.data

    def stop(self) -> None:
        """Stop the cluster and remove everything it owned."""
        try:
            if self.started:
                subprocess.run(
                    [
                        str(self.pg / "pg_ctl"),
                        "-D",
                        str(self.data),
                        "-m",
                        "immediate",
                        "stop",
                    ],
                    capture_output=True,
                    env=self.env,
                    cwd=SOURCE,
                    check=False,
                )
        finally:
            shutil.rmtree(self.owned, ignore_errors=True)

    def query(self, sql: str) -> str:
        """Run SQL through psql and return its stripped output."""
        prepared = self.transport.prepare(sql) if self.transport else sql
        result = subprocess.run(
            self.psql,
            input=prepared,
            text=True,
            capture_output=True,
            env=self.env,
            timeout=120,
            cwd=SOURCE,
            check=False,
        )
        if result.returncode:
            raise RuntimeError(result.stderr)
        output = result.stdout
        if self.transport:
            output = self.transport.receive(output)
        return output.strip()


def check(name: str, condition: bool, actual: object = None) -> None:
    """Assert a named condition and print its pass marker."""
    assert condition, f"{name}: {actual}"
    print("PASS " + name, flush=True)


def rejection(body: str, message: str, state: str) -> str:
    """Return a block that fails unless ``body`` raises this state and message."""
    return (
        f"DO $$ BEGIN {body};RAISE EXCEPTION 'Expected rejection';"
        f"EXCEPTION WHEN SQLSTATE '{state}' THEN "
        f"IF SQLERRM<>'{message}' THEN RAISE;END IF;END $$;"
    )


def run_checks(cluster: Cluster, manifest: dict) -> None:
    """Record a surface, correct observations and qualify the reads."""
    from seed_vol_surface_definitions import publish_definition

    query = cluster.query
    catalog = manifest["catalogId"]
    issuer = manifest["identityIssuer"]
    tenant, workspace = manifest["tenantId"], manifest["workspaceId"]
    frame = manifest["frames"][0]
    frame_at = frame["at"]
    day = frame_at[:10]
    product = {
        "referenceCatalogId": manifest["referenceCatalogId"],
        "referenceRevisionId": manifest["referenceRevisionId"],
        "code": "nymex_on",
    }
    pins, unpinned = frame["observationIds"][:PINS], frame["observationIds"][PINS]
    assert len(pins) == PINS
    check(
        "the planner statistics predate the catalog's observations and knowledge events",
        query(
            "SELECT bool_and(c.reltuples>0 AND c.reltuples<(SELECT count(*) FROM market_data.observations o"
            f" WHERE o.catalog_id='{catalog}')) FROM pg_class c WHERE c.oid IN("
            "'market_data.observations'::regclass,"
            "'market_data.knowledge_events'::regclass);"
        )
        == "t",
    )

    def as_user(subject: str, sql: str, end: str = "ROLLBACK") -> str:
        token = query(
            "SET SESSION AUTHORIZATION preview_authenticator;"
            f"SELECT security.issue_context('{issuer}','{subject}',"
            f"'human_interactive','{tenant}','{workspace}',NULL,'preview_runtime',60);"
        )
        return query(
            "SET SESSION AUTHORIZATION preview_runtime;BEGIN;"
            f"SELECT security.use_context('{token}');{sql}{end};"
        )

    def capture() -> str:
        return as_user(
            "trader",
            f"SELECT security.resolve_operation_context('{catalog}','{day}',NULL);",
            end="COMMIT",
        )

    def bound(context: str) -> str:
        return (
            f"SELECT security.use_market_context('{catalog}','{context}');"
            f"SELECT security.use_trading_context('{catalog}','{frame_at}');"
        )

    def revised(revision: str) -> str:
        return f"security.vol_surface_inputs_revised('{catalog}','{revision}')"

    def read(context: str) -> str:
        return counted_read(context)[0]

    def refused(
        subject: str, binding: str, call: str, message: str, state: str
    ) -> bool:
        """Whether the call is refused with this message and state; raises otherwise."""
        as_user(subject, binding + rejection(f"PERFORM {call}", message, state))
        return True

    def counted_read(context: str, planner: tuple[str, ...] = ()) -> tuple[str, int]:
        """Read with these planner strategies off: the answer and its visibility calls."""
        calls = (
            "SELECT coalesce(pg_stat_get_xact_function_calls("
            f"'{VISIBILITY}'::regprocedure),0);"
        )
        before, answer, after = as_user(
            "trader",
            bound(context)
            + "".join(f"SET LOCAL {name}=off;" for name in planner)
            + f"SET LOCAL statement_timeout='{STATEMENT_BOUND}';"
            + calls
            + f"SELECT {revised(surface)};"
            + calls,
        ).split()[-3:]
        return answer, int(after) - int(before)

    def correct(observation: str) -> None:
        """Record a later revision of one source fact, as its provider would."""
        query(
            "INSERT INTO market_data.observations SELECT(jsonb_populate_record("
            "NULL::market_data.observations,to_jsonb(o)||jsonb_build_object("
            f"'id','{uuid4()}','source_revision_id',o.source_revision_id||'_rev2',"
            "'received_at',clock_timestamp(),'value',o.value+0.01))).* "
            "FROM market_data.observations o "
            f"WHERE(o.catalog_id,o.id)=('{catalog}','{observation}');"
        )

    definition = publish_definition(
        query, manifest, "nymex_on", "on_revised_inputs", "NYMEX ON Revised Inputs"
    )
    shock = definition["shockDefault"]
    content = {
        "modelId": MODEL,
        "strikeAxis": [],
        "expiries": [],
        "series": [],
        "sensitivities": {
            "policy": "option_sensitivities_layers_v1",
            "volatilityBump": shock["amount"],
        },
        "surfaceDefinition": {
            "id": definition["id"],
            "version": definition["version"],
            "code": "on_revised_inputs",
            "name": "NYMEX ON Revised Inputs",
        },
        "shockDefault": {
            "revisionId": shock["id"],
            "revision": 1,
            "basis": shock["basis"],
            "amount": shock["amount"],
        },
    }
    trader_id = query(
        "SELECT principal_id FROM security.identity_bindings "
        f"WHERE issuer='{issuer}' AND subject='trader';"
    )
    digest = hashlib.sha256(json.dumps(content, sort_keys=True).encode()).hexdigest()
    pinned = "ARRAY[" + ",".join(f"'{pin}'" for pin in pins) + "]::uuid[]"
    surface = json.loads(
        query(
            f"SELECT trading.record_vol_surface_revision('{catalog}','{trader_id}',"
            f"'{uuid4()}','{json.dumps(product)}'::jsonb,'{day}','{MODEL}','{CRR}',"
            f"'{uuid4()}',NULL,'{frame_at}'::timestamptz,{pinned},"
            f"'{json.dumps(content)}'::jsonb,'{digest}','{definition['id']}',"
            f"{definition['version']},'{shock['id']}')::text;"
        )
    )["revision"]

    fitted = capture()
    # No observation has a later revision yet, so these visibility evaluations are
    # the read's own, of the surface's source.
    unrevised, own_calls = counted_read(fitted)
    check(
        "a surface whose inputs have no later revision is not revised", unrevised == "f"
    )
    correct(unpinned)
    unrelated = capture()
    check(
        "a later revision of an observation the surface did not pin does not revise it",
        read(unrelated) == "f",
    )
    correct(pins[0])
    corrected = capture()
    check(
        "a later visible revision of a pinned observation revises the surface",
        read(corrected) == "t",
    )
    check(
        "a context captured before that revision was known does not see it",
        read(fitted) == "f" and read(unrelated) == "f",
    )

    check(
        "a caller without trade read authority is refused",
        refused(
            "viewer",
            f"SELECT security.use_market_context('{catalog}','{corrected}');",
            revised(surface),
            "No volatility surface read access",
            "42501",
        ),
    )
    check(
        "a read without a bound market and trading context is refused",
        refused("trader", "", revised(surface), "knowledge_coverage", "P0001"),
    )
    check(
        "an unknown surface revision is refused",
        refused(
            "trader",
            bound(corrected),
            revised(str(uuid4())),
            "vol_surface_input",
            "P0001",
        ),
    )

    # One revision of a pinned observation exists, so one more fact's visibility
    # decides each answer, however the planner orders the joins.
    for name, context, expected in (
        ("before the pinned revision was known", unrelated, "f"),
        ("once the pinned revision is known", corrected, "t"),
    ):
        answer, calls = counted_read(context, ADVERSARIAL_PLANNER)
        check(
            f"without index or hash strategies, the read {name} gives the same answer "
            "and evaluates knowledge visibility only for revisions of pinned inputs",
            answer == expected and calls <= own_calls + 1,
            (answer, calls, own_calls),
        )

    check(
        "the function stays a security definer owned by the security owner, with "
        "a fixed search path, a generic plan and execution granted to the runtime only",
        query(
            "SELECT concat_ws('|',pg_get_userbyid(p.proowner),p.prosecdef,p.proconfig,"
            "p.proacl,p.provolatile,p.proparallel,p.proisstrict) "
            f"FROM pg_proc p WHERE p.oid='{FUNCTION}'::regprocedure;"
        )
        == "openetrm_security_owner|t|"
        "{search_path=pg_catalog,plan_cache_mode=force_generic_plan}|"
        "{openetrm_security_owner=X/openetrm_security_owner,"
        "openetrm_runtime=X/openetrm_security_owner}|v|u|f",
    )


def main() -> None:
    """Build the owned exchange example and run the checks."""
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--pg-bin", type=Path, required=True)
    args = parser.parse_args()
    sys.path.insert(0, str(SOURCE / "tools"))
    from exchange_fixture import fixture as exchange
    from native_read_transport import NativeReadTransport
    from preview_fixture import fixture as baseline
    from seed_fixture_market import load_market

    cluster = Cluster(args.pg_bin)
    try:
        cluster.start()
        migrations = sorted(
            (SOURCE / "db/migrations").glob("[0-9][0-9][0-9][0-9]_*.sql")
        )
        cluster.query(
            (SOURCE / "db/bootstrap.sql").read_text()
            + "\n"
            + "\n".join(p.read_text() for p in migrations)
        )
        cluster.transport = NativeReadTransport()
        reference, market, security, baseline_manifest = baseline(SOURCE)
        cluster.query(reference)
        security = load_market(cluster.query, market, security, baseline_manifest)
        if security.strip():
            cluster.query(security)
        # Statistics as autoanalyze leaves them when it runs before a bulk load:
        # they describe the tables without the catalog loaded next.
        cluster.query("ANALYZE;")
        reference, market, security, trading, manifest = exchange(SOURCE)
        cluster.query(reference)
        security = load_market(cluster.query, market, security, manifest)
        if security.strip():
            cluster.query(security)
        cluster.query(trading)
        run_checks(cluster, manifest)
        print("All volatility surface revised-input checks passed.")
    finally:
        cluster.stop()


if __name__ == "__main__":
    main()
