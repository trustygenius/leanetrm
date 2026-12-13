"""Behavior of the shared setup inside a single verification job."""

import io
import json
import os
import subprocess
import sys
import threading
import unittest
from contextlib import redirect_stdout
from pathlib import Path
from unittest.mock import patch

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / "tools"))
import check_all


class CheckPreparationTests(unittest.TestCase):
    def test_lifecycle_matrix_preserves_every_command_and_prepares_both_jobs(
        self,
    ) -> None:
        def commands(group: str) -> list[tuple[str, ...]]:
            recorded: list[tuple[str, ...]] = []
            with redirect_stdout(io.StringIO()):
                check_all.run_checks(
                    Path("/pg"),
                    Path("/sdk"),
                    Path("/browser"),
                    group=group,
                    run=lambda cmd, **kw: recorded.append(tuple(cmd)),
                )
            return recorded

        whole = commands("lifecycle")
        preparation = [cmd for cmd in whole if "--pg-bin" not in cmd]
        checks = [cmd for cmd in whole if "--pg-bin" in cmd]
        combined = []
        for group in ("lifecycle-actions", "lifecycle-delivery"):
            job = commands(group)
            self.assertEqual(job[: len(preparation)], preparation)
            assigned = job[len(preparation) :]
            self.assertGreaterEqual(len(assigned), len(checks) // 3)
            self.assertTrue(any("--browser" in cmd for cmd in assigned))
            combined.extend(assigned)
        self.assertCountEqual(combined, checks)

    def test_only_lifecycle_jobs_enable_shared_upgrade_prefixes(self) -> None:
        for group in (
            "database",
            "all",
            "lifecycle",
            "lifecycle-actions",
            "lifecycle-delivery",
        ):
            settings = set()
            with (
                patch.dict(os.environ, OPENETRM_LIFECYCLE_PROBES="1"),
                redirect_stdout(io.StringIO()),
            ):
                check_all.run_checks(
                    Path("/pg"),
                    Path("/sdk"),
                    Path("/browser"),
                    group=group,
                    run=lambda command, **kw: settings.add(
                        kw["env"].get("OPENETRM_LIFECYCLE_PROBES")
                    ),
                )
            self.assertEqual(settings, {"1" if group.startswith("lifecycle") else None})

    def test_db_lanes_share_one_private_directory_for_just_one_run(self) -> None:
        directories: set[Path] = set()
        for _ in range(2):
            observed: dict[Path, Path] = {}
            barrier = threading.Barrier(2, timeout=5)

            def run(
                command: list[str], *, cwd: Path, env: dict[str, str], **kwargs: object
            ) -> None:
                if "--pg-bin" not in command or cwd in observed:
                    return
                directory = Path(env["OPENETRM_TEST_TEMPLATES"])
                self.assertTrue(directory.is_absolute() and directory.is_dir())
                self.assertEqual(directory.stat().st_mode & 0o077, 0)
                self.assertNotIn(cwd, directory.parents)
                self.assertNotIn(directory, directories)
                observed[cwd] = directory
                barrier.wait()

            with (
                redirect_stdout(io.StringIO()),
                patch.dict(os.environ, {"OPENETRM_TEST_TEMPLATES": "/unused"}),
            ):
                check_all.run_checks(
                    Path("/pg"),
                    Path("/sdk"),
                    Path("/browser"),
                    group="gas",
                    run=run,
                    checkout=lambda root: root.mkdir(),
                    jobs=2,
                )
            self.assertEqual(len(observed), 2)
            self.assertEqual(len(set(observed.values())), 1)
            directories.update(observed.values())
            self.assertFalse(any(path.exists() for path in directories))

    def test_sequential_failure_releases_its_templates(self) -> None:
        seen = []

        def fail(command: list[str], *, env: dict[str, str], **kwargs: object) -> None:
            if "--pg-bin" in command:
                directory = Path(env["OPENETRM_TEST_TEMPLATES"])
                (directory / "example").touch()
                seen.append(directory)
                raise subprocess.CalledProcessError(23, command)

        with (
            self.assertRaises(subprocess.CalledProcessError),
            redirect_stdout(io.StringIO()),
        ):
            check_all.run_checks(
                Path("/pg"), Path("/sdk"), Path("/browser"), group="database", run=fail
            )
        self.assertEqual(len(seen), 1)
        self.assertFalse(seen[0].exists())

    def test_managed_modes_use_their_already_built_project(self) -> None:
        for group in ("managed", "all"):
            commands: list[list[str]] = []
            with redirect_stdout(io.StringIO()):
                check_all.run_checks(
                    Path("/pg"),
                    Path("/sdk"),
                    Path("/browser"),
                    group=group,
                    run=lambda command, **kwargs: commands.append(command),
                )
            built = set()
            executed = set()
            for command in commands:
                if command[:2] == ["/sdk", "build"]:
                    built.add(command[2])
                if command[:2] == ["/sdk", "run"]:
                    project = command[command.index("--project") + 1]
                    self.assertIn(project, built)
                    self.assertIn("--no-build", command)
                    executed.add(project)
            self.assertEqual(
                executed, {project for project, _ in check_all.CHECK_PROJECTS}
            )

    def test_frontend_suite_uses_two_workers_after_a_single_build(self) -> None:
        scripts = json.loads((ROOT / "web/package.json").read_text())["scripts"]
        self.assertEqual(scripts["test"].count("npm run build"), 1)
        self.assertIn(
            "node --test --test-concurrency=2 tests/*.test.mjs", scripts["test"]
        )
