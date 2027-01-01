"""Refused combinations of preview checks, before any build, database or network."""

import contextlib
import io
import sys
import unittest
from pathlib import Path
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "tools"))
import run_preview


class StartupCheckArguments(unittest.TestCase):
    """A startup check that could not run must be refused, not left out of a passing run."""

    def refusal(self, *flags: str) -> str:
        """Return the message with which the preview refuses these flags."""
        arguments = ["run_preview.py", "--pg-bin", "missing", "--dotnet", "missing"]
        errors = io.StringIO()
        with (
            patch.object(sys, "argv", [*arguments, *flags]),
            patch("check_standalone.main"),
            contextlib.redirect_stderr(errors),
            self.assertRaises(SystemExit) as refused,
        ):
            run_preview.main()
        self.assertEqual(refused.exception.code, 2, errors.getvalue())
        return errors.getvalue()

    def test_startup_checks_run_alone(self) -> None:
        """Each of these would be left out, replace the check, or open a preview that it cannot read."""
        regional = "--regional-seed-startup-check"
        startup = (regional, "--ppa-startup-check", "--custom-curves-startup-check")
        for check in startup:
            for other in (
                *(flag for flag in startup if flag != check),
                "--check",
                "--scheduler-check",
                "--custom-curves-check",
                "--factor-history-check",
                "--gas-quantity-benchmark",
                *(() if check == regional else ("--with-regional-seed",)),
            ):
                with self.subTest(check=check, other=other):
                    self.assertIn(
                        "startup-check runs alone in the interactive preview",
                        self.refusal(check, other),
                    )

    def test_regional_startup_check_accepts_other_examples(self) -> None:
        """It reads the regional closes of a preview that holds further examples; only the missing binary stops these."""
        for example in ("--with-regional-seed", "--with-ppa", "--with-custom-curves"):
            with self.subTest(example=example):
                self.assertIn(
                    "Missing installed binary",
                    self.refusal("--regional-seed-startup-check", example),
                )


if __name__ == "__main__":
    unittest.main()
