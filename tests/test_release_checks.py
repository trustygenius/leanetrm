"""Release check declarations of staged pull requests (D581)."""

import json
import os
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / "tools"))
from check_all import ALL_GROUPS
from release_checks import (
    FRONTIER_MODELS,
    Declaration,
    DeclarationError,
    changed_paths,
    parse,
    select,
)

MODEL = min(FRONTIER_MODELS)


def description(*lines: str) -> str:
    return "\n".join(
        [
            "Adds a column.",
            "",
            "## Release checks",
            "",
            *lines,
            "",
            "## Documentation",
            "- docs/x.md",
        ]
    )


class DeclarationTests(unittest.TestCase):
    def test_declared_groups_reason_and_model_are_read_from_their_own_section(
        self,
    ) -> None:
        declaration = parse(
            description(
                f"Declared by: {MODEL}",
                "Groups: trading, frontend",
                "Reason: Blotter column only.",
            )
        )
        self.assertEqual(declaration.model, MODEL)
        self.assertEqual(declaration.groups, ("frontend", "trading"))
        self.assertEqual(declaration.reason, "Blotter column only.")

    def test_none_declares_only_the_floor_and_all_declares_every_group(self) -> None:
        none = parse(
            description(f"Declared by: {MODEL}", "Groups: none", "Reason: Wording.")
        )
        self.assertEqual(none.groups, ())
        every = parse(
            description(f"Declared by: {MODEL}", "Groups: all", "Reason: Shared core.")
        )
        self.assertEqual(every.groups, ALL_GROUPS)

    def test_an_absent_or_incomplete_declaration_is_refused_rather_than_defaulted(
        self,
    ) -> None:
        refused = {
            "no section": "Adds a column.\n\n## Documentation\n- docs/x.md",
            "no model": description("Groups: trading", "Reason: Blotter."),
            "no groups": description(f"Declared by: {MODEL}", "Reason: Blotter."),
            "no reason": description(f"Declared by: {MODEL}", "Groups: trading"),
            "empty reason": description(
                f"Declared by: {MODEL}", "Groups: trading", "Reason:  "
            ),
            "empty groups": description(
                f"Declared by: {MODEL}", "Groups: ", "Reason: Blotter."
            ),
            "repeated field": description(
                f"Declared by: {MODEL}",
                "Groups: trading",
                "Groups: risk",
                "Reason: Blotter.",
            ),
            "repeated section": description(
                f"Declared by: {MODEL}", "Groups: trading", "Reason: B."
            )
            + "\n\n## Release checks\n\nGroups: all",
            "unknown line": description(
                f"Declared by: {MODEL}",
                "Groups: trading",
                "Reason: Blotter.",
                "Skip: gas",
            ),
        }
        for case, text in refused.items():
            with self.subTest(case), self.assertRaises(DeclarationError):
                parse(text)

    def test_only_known_groups_named_once_are_accepted(self) -> None:
        for groups in (
            "trading, tradng",
            "trading, trading",
            "all, trading",
            "none, trading",
            "Trading",
        ):
            with self.subTest(groups), self.assertRaises(DeclarationError):
                parse(
                    description(
                        f"Declared by: {MODEL}", f"Groups: {groups}", "Reason: Blotter."
                    )
                )

    def test_only_a_listed_frontier_model_may_declare(self) -> None:
        for model in ("someone", MODEL.upper(), MODEL + "-mini", ""):
            with self.subTest(model), self.assertRaises(DeclarationError):
                parse(
                    description(
                        f"Declared by: {model}", "Groups: trading", "Reason: Blotter."
                    )
                )

    def test_a_missing_description_is_refused(self) -> None:
        for value in (None, "", 7):
            with self.subTest(value), self.assertRaises(DeclarationError):
                parse(value)


class FloorTests(unittest.TestCase):
    def declared(self, groups: str) -> Declaration:
        return parse(
            description(f"Declared by: {MODEL}", f"Groups: {groups}", "Reason: Change.")
        )

    def test_repository_checks_always_run_in_check_order(self) -> None:
        self.assertEqual(
            select(self.declared("none"), ["docs/x.md"])["groups"], ["repository"]
        )
        self.assertEqual(
            select(self.declared("trading, frontend"), ["web/src/blotter.ts"])[
                "groups"
            ],
            ["repository", "frontend", "trading"],
        )

    def test_a_database_change_always_runs_the_database_checks(self) -> None:
        for path in ("db/migrations/0600_example.sql", "db/seed/example.sql"):
            with self.subTest(path):
                result = select(self.declared("none"), [path])
                self.assertEqual(result["groups"], ["repository", "database"])
                self.assertEqual(result["floor"], ["repository", "database"])

    def test_a_change_to_the_selection_itself_runs_every_group(self) -> None:
        for path in (
            ".gitea/workflows/staged-release.yml",
            "tools/release_checks.py",
            "tools/check_all.py",
            "tools/ci_impact.py",
            "tests/test_release_checks.py",
        ):
            with self.subTest(path):
                result = select(self.declared("none"), [path])
                self.assertEqual(result["groups"], list(ALL_GROUPS))
                self.assertEqual(result["floor"], list(ALL_GROUPS))

    def test_the_selection_states_who_declared_what_and_why(self) -> None:
        result = select(self.declared("risk"), ["src/OpenEtrm.Api/Risk.cs"])
        self.assertEqual(result["declared"], ["risk"])
        self.assertEqual(result["model"], MODEL)
        self.assertEqual(result["reason"], "Change.")
        self.assertFalse(result["full"])
        self.assertTrue(select(self.declared("all"), ["src/x.cs"])["full"])


class ChangedPathTests(unittest.TestCase):
    def setUp(self) -> None:
        self.directory = tempfile.TemporaryDirectory()
        self.root = Path(self.directory.name)
        environment = {
            **os.environ,
            "GIT_CONFIG_GLOBAL": os.devnull,
            "GIT_CONFIG_NOSYSTEM": "1",
        }
        self.git = lambda *arguments: subprocess.check_output(
            ["git", *arguments], cwd=self.root, env=environment, text=True
        ).strip()
        self.git("init", "-q", "-b", "master")
        self.git("config", "user.email", "checks@example.invalid")
        self.git("config", "user.name", "Checks")
        self.commit("README.md")

    def tearDown(self) -> None:
        self.directory.cleanup()

    def commit(self, path: str) -> str:
        file = self.root / path
        file.parent.mkdir(parents=True, exist_ok=True)
        file.write_text(path)
        self.git("add", path)
        self.git("commit", "-q", "-m", path)
        return self.git("rev-parse", "HEAD")

    def test_paths_are_what_the_head_changes_since_it_left_its_base(self) -> None:
        base = self.git("rev-parse", "HEAD")
        self.git("switch", "-q", "-c", "topic")
        self.commit("db/migrations/0600_example.sql")
        head = self.git("rev-parse", "HEAD")
        self.git("switch", "-q", "master")
        moved = self.commit("web/src/other.ts")
        self.git("checkout", "-q", head)
        payload = {"pull_request": {"base": {"sha": moved}, "head": {"sha": head}}}
        self.assertEqual(
            changed_paths(self.root, payload), ["db/migrations/0600_example.sql"]
        )
        self.assertNotEqual(base, moved)

    def test_a_checkout_other_than_the_reported_head_is_refused(self) -> None:
        base = self.git("rev-parse", "HEAD")
        head = self.commit("src/x.cs")
        self.git("checkout", "-q", base)
        payload = {"pull_request": {"base": {"sha": base}, "head": {"sha": head}}}
        with self.assertRaises(DeclarationError):
            changed_paths(self.root, payload)

    def test_missing_or_unknown_revisions_are_refused(self) -> None:
        head = self.git("rev-parse", "HEAD")
        for payload in (
            {},
            {"pull_request": {"base": {"sha": "0" * 40}, "head": {"sha": head}}},
        ):
            with self.subTest(json.dumps(payload)), self.assertRaises(DeclarationError):
                changed_paths(self.root, payload)


if __name__ == "__main__":
    unittest.main()
