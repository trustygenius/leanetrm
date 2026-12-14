"""Migrate one database for a verification run; its checks copy it instead of migrating their own.

`check_all.py` runs this as a preparation step in each lane of a group that
names a database cache. The first lane migrates from scratch, running the shared
upgrade checks inside the migration loop and every migration step check in
`STEPS`, then stores the stopped database. Later lanes find it and reuse it.

A step listed here runs once per run instead of once per check, so it must
leave nothing behind that its own check later reads. Each one below either
rolls back what it changes or removes what it creates, and the build fails if
the steps for a migration leave a relation, function, schema, role or database
behind. These steps stay with their checks, which still migrate from scratch,
because the check reads what the step recorded:

- `check_lifecycle_scheduling`, `check_lifecycle_scheduled_bookings`,
  `check_gas_cashout_projection`, `check_gas_accepted_projection`,
  `check_risk_fit_authority` and `check_cash_option_value` (the cash option
  models browser check) record function identities before a migration and
  compare them afterwards.
- `check_cash_accumulation` and `check_retained_swap_schedule_reads` create
  tables, functions or views before a migration that their checks read.
"""

import argparse
import importlib
import os
from collections.abc import Callable
from pathlib import Path
from types import FunctionType
from typing import Protocol

from check_reference_editing import main as migrate
from migrated_database import CACHE, MigratedDatabase, step_name

STEPS = (
    "check_lifecycle_actions.upgrade_checks",
    "check_lifecycle_swaps.upgrade_checks",
    "check_cross_trade_netting.upgrade",
    "check_futures_delivery_settings.upgrade_checks",
    "check_physical_margin_qualification.upgrade_checks",
    "check_lifecycle_option_expiries.upgrade_checks",
    "check_close_sweeps.upgrade_checks",
    "check_lifecycle_dispatch.upgrade_checks",
    "check_gas_pending_writes.upgrade_checks",
    "check_gas_physical_known.upgrade_checks",
    "check_gas_quantity_reconciliation.upgrade_checks",
    "gas_owned_reconciliation_seal.upgrade_checks",
    "gas_quantity_bundle_seal.upgrade_checks",
    "gas_lifecycle_agent_upgrade.checks",
)


# The names of every relation, function, schema, role and database: what a step could leave behind.
CATALOG = (
    "SELECT md5(string_agg(name,E'\\n' ORDER BY name)) FROM("
    "SELECT 'relation '||oid::regclass::text FROM pg_class UNION ALL "
    "SELECT 'function '||oid::regprocedure::text FROM pg_proc UNION ALL "
    "SELECT 'schema '||nspname FROM pg_namespace UNION ALL "
    "SELECT 'role '||rolname FROM pg_roles UNION ALL "
    "SELECT 'database '||datname FROM pg_database)objects(name);"
)


class Query(Protocol):
    """The query `check_reference_editing.main` gives a step, with its `raw` form that skips the read transport."""

    raw: Callable[..., str]

    def __call__(self, sql: str, timeout: int = 30) -> str:
        """Run `sql` and return its output."""
        ...


class Watched:
    """A step's query that first reads the catalog: most steps do nothing for most migrations."""

    def __init__(self, query: Query) -> None:
        """Watch `query`; the catalog is read before the step's first statement."""
        self.query = query
        self.before: str | None = None

    def first(self) -> None:
        """Read the catalog before the first statement of any step for this migration."""
        if self.before is None:
            self.before = self.query(CATALOG)

    def __call__(self, sql: str, timeout: int = 30) -> str:
        """Run `sql` as `query` would."""
        self.first()
        return self.query(sql, timeout)

    def raw(self, sql: str, timeout: int = 30) -> str:
        """Run `sql` as `query.raw` would."""
        self.first()
        return self.query.raw(sql, timeout)


def resolve(name: str) -> FunctionType:
    """Import a migration step check by the name `step_name` gives it."""
    module, function = name.rsplit(".", 1)
    step = getattr(importlib.import_module(module), function)
    if not isinstance(step, FunctionType) or step_name(step) != name:
        raise ValueError(f"{name} is not a migration step check defined there")
    return step


def main(arguments: list[str] | None = None) -> None:
    """Build the run's migrated database, or confirm that another lane built it with the same steps."""
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    parser.add_argument("--pg-bin", type=Path, required=True)
    args = parser.parse_args(arguments)
    if not os.environ.get(CACHE):
        parser.error(f"{CACHE} must name the run's database cache directory")
    root = Path(__file__).resolve().parents[1]
    database = MigratedDatabase.for_run(root, args.pg_bin.resolve())
    assert database is not None
    steps = [resolve(name) for name in STEPS]
    with database.locked():
        stored = database.steps()
        if stored is not None:
            if stored != list(STEPS):
                raise ValueError(
                    f"The run's migrated database ran other steps: {stored}"
                )
            print(
                "PASS reused the database another lane migrated for this run",
                flush=True,
            )
            return

        def each_step(query: Query, migration: Path) -> None:
            watched = Watched(query)
            for step in steps:
                step(watched, migration)
            if watched.before is not None and query(CATALOG) != watched.before:
                raise AssertionError(
                    f"A migration step check before {migration.name} left objects behind"
                )

        migrate(
            before_migration=each_step,
            arguments=["--pg-bin", str(args.pg_bin)],
            store_migrated=lambda data: database.store(data, list(STEPS)),
        )
    print(
        f"PASS migrated the database once for this run, with {len(STEPS)} migration step checks",
        flush=True,
    )


if __name__ == "__main__":
    main()
