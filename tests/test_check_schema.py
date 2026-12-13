"""Isolation and admission checks for job-local PostgreSQL templates."""

import argparse
import ast
import os
import sys
import tempfile
import threading
import unittest
from collections.abc import Callable, Iterator, Sequence
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path
from unittest.mock import patch

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / "tools"))
import check_reference_editing
import check_schema


class TemplateTests(unittest.TestCase):
    def setUp(self) -> None:
        self.root = Path(self.enterContext(tempfile.TemporaryDirectory()))
        self.templates = self.root / "templates"
        self.templates.mkdir()
        self.enterContext(
            patch.dict(
                os.environ,
                OPENETRM_TEST_TEMPLATES=str(self.templates),
                OPENETRM_LIFECYCLE_PROBES="",
            )
        )
        self.bootstrap = self.root / "bootstrap.sql"
        self.bootstrap.write_text("bootstrap")
        self.chain = [self.root / "0001_first.sql", self.root / "0002_last.sql"]
        for path in self.chain:
            path.write_text(path.stem)
        self.builds: list[str] = []

    def build(
        self,
        name: str,
        kind: str | None = "native",
        *,
        fail: str = "",
        probe: check_schema.MigrationHook | None = None,
    ) -> Path:
        data = self.root / name
        pid = data / "postmaster.pid"
        relation = data / "relation"

        def start() -> None:
            if not data.exists():
                self.builds.append(name)
                data.mkdir(mode=0o700)
                relation.touch()
            self.assertFalse(pid.exists())
            pid.touch()

        def stop() -> None:
            if fail == "stop":
                raise RuntimeError("failed shutdown")
            pid.unlink()

        def query(sql: str) -> None:
            self.assertTrue(pid.is_file())
            with relation.open("a") as file:
                file.write(sql + "\n")

        def prepare(paths: Sequence[Path], schema: str | None) -> Iterator[Path]:
            return check_schema.start_cluster(
                data,
                self.bootstrap,
                paths,
                kind=schema,
                pg_bin=Path("/pg"),
                start=start,
                stop=stop,
                query=query,
            )

        if probe is None:
            migrations = ((path, None) for path in prepare(self.chain, kind))
        else:
            migrations = check_schema.native_migrations(
                self.chain,
                prepare,
                before_migration=probe,
                custom=False,
            )
        for migration, hook in migrations:
            if hook is not None:
                hook(query, migration)
            if fail == "migration":
                raise RuntimeError("failed migration")
            query(migration.read_text())
        self.assertTrue(pid.is_file())
        return relation

    def test_concurrent_migrations_run_once_and_checks_can_write_independently(
        self,
    ) -> None:
        ready = threading.Barrier(2, timeout=5)

        def run(name: str) -> str:
            ready.wait()
            relation = self.build(name)
            initial = relation.read_text()
            relation.write_text(name)
            ready.wait()
            self.assertEqual(relation.read_text(), name)
            return initial

        expected = "bootstrap\n0001_first\n0002_last\n"
        with ThreadPoolExecutor(max_workers=2) as pool:
            self.assertEqual(list(pool.map(run, ["one", "two"])), [expected, expected])
        self.assertEqual(self.build("three").read_text(), expected)
        self.assertEqual(len(self.builds), 1)

    def test_no_reuse_across_settings_chains_and_bootstrap_contents(self) -> None:
        self.build("native")
        self.build("preview", "preview")
        self.chain[-1].write_text("changed")
        self.assertIn("changed", self.build("migration").read_text())
        self.bootstrap.write_text("changed bootstrap")
        self.assertIn("changed bootstrap", self.build("bootstrap").read_text())
        self.assertEqual(len(self.builds), 4)

    def test_lifecycle_probes_run_once_with_private_sql_from_0262(self) -> None:
        self.enterContext(patch.dict(os.environ, OPENETRM_LIFECYCLE_PROBES="1"))
        self.chain = [
            self.root / f"{number:04}_upgrade.sql" for number in range(260, 264)
        ]
        for path in self.chain:
            path.write_text(path.stem)
        for name in ("first", "second"):
            calls = []

            def probe(query: Callable[[str], object], migration: Path) -> None:
                calls.append(migration)
                if migration.name.startswith("0262"):
                    query(name)

            relation = self.build(name, "native", probe=probe)
            self.assertEqual(calls, self.chain)
            self.assertEqual(
                relation.read_text().splitlines(),
                [
                    "bootstrap",
                    "0260_upgrade",
                    "0261_upgrade",
                    name,
                    "0262_upgrade",
                    "0263_upgrade",
                ],
            )
        self.assertEqual(self.builds, ["first"])

        def early(query: Callable[[str], object], path: Path) -> None:
            query("early")

        with self.assertRaisesRegex(AssertionError, "0260"):
            self.build("early", probe=early)

    def test_migration_hooks_outside_lifecycle_still_get_a_fresh_database(self) -> None:
        def probe(query: Callable[[str], object], path: Path) -> None:
            query("before " + path.stem)

        for name in ("one", "two"):
            relation = self.build(name, probe=probe)
            self.assertIn("before 0001_first", relation.read_text())
        self.assertEqual(self.builds, ["one", "two"])

    def test_custom_and_standalone_runs_always_start_fresh(self) -> None:
        self.build("native")
        self.build("custom", None)
        del os.environ["OPENETRM_TEST_TEMPLATES"]
        self.build("standalone")
        self.assertEqual(len(self.builds), 3)

    def test_failed_migration_or_shutdown_cannot_publish(self) -> None:
        for phase in ("migration", "stop"):
            with self.assertRaisesRegex(RuntimeError, "failed"):
                self.build(phase, fail=phase)
        self.build("good")
        self.build("copy")
        self.assertEqual(self.builds, ["migration", "stop", "good"])

    def test_failed_copy_is_never_a_hit(self) -> None:
        with (
            patch("check_schema.shutil.copytree", side_effect=OSError("copy failed")),
            self.assertRaises(OSError),
        ):
            self.build("first")
        self.build("second")
        self.build("third")
        self.assertEqual(self.builds, ["first", "second"])


class NativeEligibilityTests(unittest.TestCase):
    def test_native_hooks_partial_upgrades_and_custom_settings_build_from_scratch(
        self,
    ) -> None:
        with tempfile.TemporaryDirectory() as directory:
            for binary in ("initdb", "pg_ctl", "psql"):
                (Path(directory) / binary).touch()
            for options in (
                {},
                {"through_migration": "0424"},
                {"before_migration": lambda query, path: None},
                {"server_settings": ("autovacuum=off",)},
            ):
                with (
                    self.subTest(options=options),
                    patch.object(
                        check_schema, "start_cluster", side_effect=InterruptedError
                    ) as start,
                    self.assertRaises(InterruptedError),
                ):
                    check_reference_editing.main(
                        arguments=["--pg-bin", directory], **options
                    )
                self.assertEqual(
                    start.call_args.kwargs["kind"], None if options else "native"
                )


class PreviewEligibilityTests(unittest.TestCase):
    def test_only_compatible_preview_probes_share_a_cluster(self) -> None:
        def kind(
            *flags: str, fixing: bool = False, example: str = "standard"
        ) -> str | None:
            args = argparse.Namespace(
                check=True, example=example, **dict.fromkeys(flags, True)
            )
            return check_schema.preview_kind(args, fixing_frames=fixing)

        self.assertIsNotNone(kind())
        self.assertEqual(kind("browser_check"), kind("unit_check"))
        self.assertNotEqual(kind(), kind(fixing=True))
        self.assertIsNone(kind(example="mixed-gas"))
        for flag in (
            "gas_exercise_check",
            "gas_indexed_check",
            "curve_risk_upgrade_check",
            "jobs_check",
            "ephemeral_context_check",
            "contract_dates_check",
        ):
            self.assertIsNone(kind(flag), flag)

    def test_all_scenario_specific_migration_and_fixture_switches_are_accounted_for(
        self,
    ) -> None:
        tree = ast.parse((ROOT / "tools/run_preview.py").read_text())
        # Track the entire fixture setup, including independent top-level
        # conditionals introduced between fixture selection and migration.
        loop = next(
            node
            for node in ast.walk(tree)
            if isinstance(node, ast.For)
            and isinstance(node.target, ast.Name)
            and node.target.id == "migration"
        )
        first_fixture = next(
            node
            for node in ast.walk(tree)
            if isinstance(node, ast.If)
            and isinstance(node.test, ast.Compare)
            and isinstance(node.test.left, ast.Attribute)
            and node.test.left.attr == "example"
            and any(
                isinstance(value, ast.Constant) and value.value == "mixed-gas"
                for value in node.test.comparators
            )
        )
        assert loop.end_lineno is not None
        flags = {
            node.attr
            for node in ast.walk(tree)
            if isinstance(node, ast.Attribute)
            and isinstance(node.value, ast.Name)
            and node.value.id == "args"
            and first_fixture.lineno <= node.lineno <= loop.end_lineno
        }
        self.assertIn("gas_swing_check", flags)
        self.assertIn("gas_indexed_check", flags)
        self.assertEqual(
            flags - {"check", "example", "browser_check"}, check_schema.CUSTOM_PREVIEWS
        )
