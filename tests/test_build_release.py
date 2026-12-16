"""Release builds overlap independent work and require both results."""

import subprocess
import sys
import threading
import unittest
from pathlib import Path
from unittest.mock import patch

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / "tools"))
import build_release


class BuildReleaseTests(unittest.TestCase):
    def test_independent_builds_overlap_and_each_keeps_its_prerequisites(self) -> None:
        ready = threading.Barrier(2, timeout=5)
        calls: dict[str, list[list[str]]] = {"npm": [], "dotnet": []}

        def run(command: list[str], *, check: bool, cwd: Path) -> None:
            self.assertTrue(check)
            self.assertEqual(cwd, ROOT)
            commands = calls[command[0]]
            commands.append(command)
            if len(commands) == 1:
                ready.wait()

        with patch.object(build_release.subprocess, "run", side_effect=run):
            build_release.build(Path("/synthetic outputs"))
        self.assertEqual(
            calls["npm"],
            [
                ["npm", "ci", "--prefix", "web", "--ignore-scripts"],
                ["npm", "run", "build", "--prefix", "web"],
            ],
        )
        expected = []
        for name in ("Api", "Worker"):
            project = f"src/OpenEtrm.{name}/OpenEtrm.{name}.csproj"
            expected.append(["dotnet", "restore", project, "--locked-mode"])
            expected.append(
                [
                    "dotnet",
                    "publish",
                    project,
                    "--no-restore",
                    "--no-self-contained",
                    "--configuration",
                    "Release",
                    "--output",
                    "/synthetic outputs/" + name.lower(),
                ]
            )
        self.assertEqual(calls["dotnet"], expected)

    def test_any_failed_build_step_prevents_packaging(self) -> None:
        for step in ("ci", "run", "restore", "publish"):

            def fail(command: list[str], **kwargs: object) -> None:
                if command[1] == step:
                    raise subprocess.CalledProcessError(1, command)

            with (
                self.subTest(step=step),
                patch.object(build_release.subprocess, "run", side_effect=fail),
                self.assertRaises(subprocess.CalledProcessError),
            ):
                build_release.build(Path("/synthetic"))

    def test_verified_release_build_precedes_packaging(self) -> None:
        workflow = (
            (ROOT / ".github/workflows/ci.yml").read_text().split("\n  publish:\n")[1]
        )
        self.assertLess(
            workflow.index('python3 tools/build_release.py "$RUNNER_TEMP"'),
            workflow.index("python3 tools/package_release.py"),
        )
