"""Behavior checks for the database migrated once per verification run."""

import dis
import functools
import os
import stat
import sys
import tempfile
import types
import unittest
from pathlib import Path
from unittest.mock import patch

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / "tools"))
from migrated_database import CACHE, MigratedDatabase, inputs_digest, step_name
from prepare_migrated_database import CATALOG, STEPS, Watched, resolve


def step(query: object, migration: object) -> None:
    """A synthetic migration step check."""


class MigratedDatabaseTests(unittest.TestCase):
    def setUp(self) -> None:
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        self.directory = Path(directory.name)
        self.root = self.directory / "checkout"
        (self.root / "db/migrations").mkdir(parents=True)
        (self.root / "tools").mkdir()
        (self.root / "db/bootstrap.sql").write_text("SELECT 1;\n")
        (self.root / "db/migrations/0001_first.sql").write_text("SELECT 1;\n")
        (self.root / "tools/check_reference_editing.py").write_text("# synthetic\n")
        self.binaries = self.directory / "bin"
        self.binaries.mkdir()
        self.server("postgres (PostgreSQL) 19.0")

    def server(self, version: str) -> None:
        postgres = self.binaries / "postgres"
        postgres.write_text(f"#!/bin/sh\necho '{version}'\n")
        postgres.chmod(0o755)

    def database(self) -> MigratedDatabase:
        return MigratedDatabase(self.directory / "cache", self.root, self.binaries)

    def stopped_data(self) -> Path:
        data = self.directory / "stopped" / "data"
        (data / "global").mkdir(parents=True)
        data.chmod(0o700)
        (data / "PG_VERSION").write_text("19\n")
        (data / "global/pg_control").write_bytes(b"synthetic control")
        return data

    def test_the_inputs_name_the_server_schema_and_migration_code(self) -> None:
        original = inputs_digest(self.root, self.binaries)
        self.assertEqual(inputs_digest(self.root, self.binaries), original)
        changes = (
            lambda: (self.root / "db/migrations/0001_first.sql").write_text(
                "SELECT 2;\n"
            ),
            lambda: (self.root / "db/migrations/0002_second.sql").write_text(
                "SELECT 1;\n"
            ),
            lambda: (self.root / "db/bootstrap.sql").write_text("SELECT 2;\n"),
            lambda: (self.root / "tools/check_reference_editing.py").write_text(
                "# changed\n"
            ),
            lambda: self.server("postgres (PostgreSQL) 19.1"),
        )
        seen = {original}
        for change in changes:
            change()
            digest = inputs_digest(self.root, self.binaries)
            self.assertNotIn(digest, seen)
            seen.add(digest)

    def test_an_unbuilt_database_covers_no_check(self) -> None:
        database = self.database()
        self.assertIsNone(database.steps())
        self.assertFalse(database.covers(None))
        self.assertFalse(database.covers(step))

    def test_a_built_database_covers_checks_whose_step_ran_while_it_was_built(
        self,
    ) -> None:
        database = self.database()
        with database.locked():
            database.store(self.stopped_data(), [step_name(step)])
        self.assertEqual(database.steps(), ["test_migrated_database.step"])
        self.assertTrue(database.covers(None))
        self.assertTrue(database.covers(step))

        def other(query: object, migration: object) -> None:
            """A step that did not run while the database was built."""

        self.assertFalse(database.covers(other))
        self.assertFalse(database.covers(functools.partial(step, None)))

    def test_a_copy_keeps_the_stopped_folder_and_its_private_mode(self) -> None:
        database = self.database()
        with database.locked():
            database.store(self.stopped_data(), [])
        copy = self.directory / "check" / "data"
        copy.parent.mkdir()
        database.copy_to(copy)
        self.assertEqual(
            (copy / "global/pg_control").read_bytes(), b"synthetic control"
        )
        self.assertEqual(stat.S_IMODE(copy.stat().st_mode), 0o700)
        self.assertEqual(
            sorted(path.name for path in database.cache.iterdir()),
            [".lock", database.folder.name],
        )

    def test_a_run_without_a_cache_directory_has_no_migrated_database(self) -> None:
        with patch.dict(os.environ, {CACHE: ""}):
            self.assertIsNone(MigratedDatabase.for_run(self.root, self.binaries))
        with patch.dict(os.environ, {CACHE: str(self.directory / "cache")}):
            database = MigratedDatabase.for_run(self.root, self.binaries)
        assert database is not None
        self.assertEqual(database.cache, self.directory / "cache")

    def test_a_step_run_as_a_script_is_named_by_its_file(self) -> None:
        script = types.FunctionType(step.__code__, {}, "upgrade_checks")
        script.__module__ = "__main__"
        script.__qualname__ = "upgrade_checks"
        with patch.object(sys, "argv", ["tools/check_synthetic.py", "--pg-bin", "/pg"]):
            self.assertEqual(step_name(script), "check_synthetic.upgrade_checks")


class FakeQuery:
    """Records statements; the catalog reads as `catalog`."""

    def __init__(self) -> None:
        """Start with no statements and an unchanged catalog."""
        self.statements: list[str] = []
        self.catalog = "unchanged"

    def __call__(self, sql: str, timeout: int = 30) -> str:
        """Record `sql`."""
        self.statements.append(sql)
        return self.catalog if sql == CATALOG else ""

    def raw(self, sql: str, timeout: int = 30) -> str:
        """Record `sql` sent without the read transport."""
        self.statements.append("raw " + sql)
        return ""


class PreparedStepTests(unittest.TestCase):
    def test_the_catalog_is_read_once_before_a_step_first_queries(self) -> None:
        query = FakeQuery()
        idle = Watched(query)
        self.assertIsNone(idle.before)
        self.assertEqual(query.statements, [])
        busy = Watched(query)
        busy.raw("SELECT 1;")
        busy("SELECT 2;", timeout=5)
        self.assertEqual(busy.before, "unchanged")
        self.assertEqual(query.statements, [CATALOG, "raw SELECT 1;", "SELECT 2;"])

    def test_each_prepared_step_is_a_function_defined_where_it_is_named(self) -> None:
        self.assertEqual(len(STEPS), len(set(STEPS)))
        for name in STEPS:
            with self.subTest(step=name):
                self.assertEqual(step_name(resolve(name)), name)
        with self.assertRaises(ValueError):
            # Imported there from check_lifecycle_actions, not defined there.
            resolve("check_futures_physical_delivery.upgrade_checks")

    def test_no_prepared_step_keeps_values_for_its_check_to_read(self) -> None:
        """A step that runs once per run must not record values that its own check compares later."""
        for name in STEPS:
            with self.subTest(step=name):
                function = resolve(name)
                instructions = list(dis.get_instructions(function))
                self.assertFalse(
                    [i.argval for i in instructions if i.opname == "STORE_GLOBAL"]
                )
                kept = {
                    i.argval
                    for i in instructions
                    if i.opname == "LOAD_GLOBAL"
                    and isinstance(
                        function.__globals__.get(i.argval), (dict, list, set)
                    )
                }
                self.assertFalse(kept)


if __name__ == "__main__":
    unittest.main()
