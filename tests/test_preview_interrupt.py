"""An interruption inside an owned required stage cannot qualify the gate."""
import io
import sys
import unittest
from contextlib import redirect_stdout
from pathlib import Path
from unittest.mock import patch

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / 'tools'))
import run_preview
from check_all import run_checks


class PreviewInterruptTests(unittest.TestCase):
    def test_required_stage_interrupt_stops_qualification_and_cleans_up(self) -> None:
        output = io.StringIO()
        commands: list[list[str]] = []
        binaries = Path("/synthetic/pg").resolve()
        dotnet = Path("/synthetic/dotnet").resolve()
        available = {
            dotnet,
            *(binaries / name for name in ("initdb", "pg_ctl", "psql")),
            ROOT / "src/OpenEtrm.Api/bin/Debug/net10.0/OpenEtrm.Api.dll",
            ROOT / "web/dist/index.html",
        }
        is_file = Path.is_file

        def installed(path: Path) -> bool:
            # Fixture discovery must see the host's real timezone files.
            return path in available or is_file(path)

        def interrupt(command: list[str], **options: object) -> None:
            self.assertEqual(command[0], str(binaries / "initdb"))
            raise KeyboardInterrupt

        def stage(command: list[str], **options: object) -> None:
            commands.append(command)
            if "tools/run_preview.py" not in command:
                return
            argv = [
                "run_preview.py",
                "--pg-bin",
                str(binaries),
                "--dotnet",
                str(dotnet),
                "--no-build",
                "--check",
            ]
            with (
                patch.object(sys, "argv", argv),
                patch("check_standalone.main"),
                patch.object(Path, "is_file", installed),
                patch.object(run_preview.signal, "signal"),
                patch.object(run_preview.subprocess, "run", side_effect=interrupt),
            ):
                run_preview.main()

        with redirect_stdout(output), self.assertRaises(KeyboardInterrupt):
            run_checks(binaries, dotnet, Path("/synthetic/browser"), run=stage)
        self.assertIn("Removed owned disposable preview database.", output.getvalue())
        self.assertNotIn("All synthetic verification suites passed", output.getvalue())
        self.assertEqual(sum("tools/run_preview.py" in c for c in commands), 1)


if __name__ == '__main__':
    unittest.main()
