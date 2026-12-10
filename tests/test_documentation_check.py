"""Pull requests that change the application state their documentation impact."""

import json
import os
import sys
import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / "tools"))
from check_documentation import FIRST_CHECKED, main, missing_documentation

CODE_CHANGE = ["src/OpenEtrm.Api/Program.cs", "docs/plan.md", "docs/decisions.md"]
REMAINING = "## Remaining work\n\nNone.\n"


def body(documentation: str, remaining: str = REMAINING) -> str:
    """Return a pull request body whose Documentation section holds ``documentation``."""
    return (
        "## Change\n\nSynthetic change.\n\n"
        f"## Documentation\n\n{documentation}\n\n{remaining}"
    )


def check(description: str, paths: list[str] | None = CODE_CHANGE) -> str | None:
    """Check a description for a change to the application."""
    return missing_documentation(paths, description)


class DocumentationTests(unittest.TestCase):
    def test_changes_only_to_docs_or_tests_are_exempt(self) -> None:
        for paths in (
            ["docs/plan.md", "README.md"],
            ["tests/test_roadmap.py", "web/tests/app.test.mjs"],
            [".github/pull_request_template.md"],
            [],
        ):
            with self.subTest(paths=paths):
                self.assertIsNone(missing_documentation(paths, ""))

    def test_each_application_area_needs_a_documentation_section(self) -> None:
        for path in (
            "src/OpenEtrm.Api/Program.cs",
            "db/migrations/0536_synthetic.sql",
            "web/src/parties.ts",
            "deploy/nginx.conf",
            "tools/check_all.py",
        ):
            with self.subTest(path=path):
                problem = missing_documentation([path], "## Change\n\nSynthetic.\n")
                self.assertIn("'Documentation' heading", problem or "")

    def test_listed_markdown_files_changed_in_the_pull_request_satisfy_it(self) -> None:
        for documentation in (
            "- `docs/plan.md`\n- `docs/decisions.md` (D999)",
            "Updated [the roadmap](docs/plan.md) and [D999](docs/decisions.md#d999).",
            "- ./docs/plan.md",
        ):
            with self.subTest(documentation=documentation):
                self.assertIsNone(check(body(documentation)))

    def test_a_listed_file_outside_the_diff_is_refused(self) -> None:
        problem = check(body("- `docs/plan.md`\n- `docs/architecture.md`"))
        self.assertIn("docs/architecture.md", problem or "")
        self.assertNotIn("docs/plan.md", problem or "")

    def test_a_stated_reason_satisfies_it(self) -> None:
        for documentation in (
            "Not applicable: renames a private helper; no contract changes.",
            "- **Not applicable:** test-only refactoring.",
        ):
            with self.subTest(documentation=documentation):
                self.assertIsNone(check(body(documentation), ["tools/check_all.py"]))

    def test_neither_a_list_nor_a_reason_is_refused(self) -> None:
        for documentation in (
            "",
            "Docs to follow.",
            "Not applicable:",
            "<!-- Not applicable: hidden from the rendered description -->",
            "```\n- docs/plan.md\n```",
        ):
            with self.subTest(documentation=documentation):
                self.assertIsNotNone(check(body(documentation)))

    def test_the_list_must_be_under_the_documentation_heading(self) -> None:
        elsewhere = "## Change\n\nUpdated `docs/plan.md`.\n\n## Documentation\n\n"
        self.assertIsNotNone(check(elsewhere + REMAINING))

    def test_remaining_limitations_must_be_stated(self) -> None:
        listed = "- `docs/plan.md`"
        self.assertIn("'Remaining work'", check(body(listed, "")) or "")
        self.assertIsNotNone(check(body(listed, "## Remaining work\n\n")))
        self.assertIsNone(
            check(body(listed, "## Remaining limitations\n\nNo export yet.\n"))
        )

    def test_the_unedited_template_is_refused(self) -> None:
        template = (ROOT / ".github" / "pull_request_template.md").read_text()
        self.assertIsNotNone(check(template))

    def test_an_unreadable_diff_accepts_only_a_stated_reason(self) -> None:
        self.assertIsNotNone(check(body("- `docs/plan.md`"), None))
        self.assertIsNone(check(body("Not applicable: wording only."), None))


class JobTests(unittest.TestCase):
    def run_job(
        self, number: int, description: str | None, event: str = "pull_request"
    ) -> tuple[int, str]:
        """Run the check against a synthetic event payload; return status and output."""
        request = {"number": number, "body": description}
        content = {"pull_request": request} if event == "pull_request" else {}
        with tempfile.TemporaryDirectory() as temporary:
            payload = Path(temporary) / "event.json"
            payload.write_text(json.dumps(content))
            environ = {
                "GITHUB_EVENT_NAME": event,
                "GITHUB_EVENT_PATH": str(payload),
            }
            with (
                patch.dict(os.environ, environ),
                patch(
                    "check_documentation.changed_paths", return_value=CODE_CHANGE
                ) as changed,
                patch("builtins.print") as printed,
            ):
                status = main()
        if event == "pull_request" and number >= FIRST_CHECKED:
            self.assertEqual(changed.call_args.kwargs, {"any_base": True})
        return status, printed.call_args.args[0]

    def test_missing_documentation_fails_the_job_with_an_annotation(self) -> None:
        status, output = self.run_job(FIRST_CHECKED, None)
        self.assertEqual(status, 1)
        self.assertTrue(output.startswith("::error title=Documentation::"))

    def test_a_complete_description_passes_the_job(self) -> None:
        status, _output = self.run_job(FIRST_CHECKED + 1, body("- `docs/plan.md`"))
        self.assertEqual(status, 0)

    def test_pull_requests_before_the_cutoff_are_not_checked(self) -> None:
        status, output = self.run_job(FIRST_CHECKED - 1, None)
        self.assertEqual(status, 0)
        self.assertIn("opened before", output)

    def test_a_merge_queue_run_passes_on_its_pull_request_check(self) -> None:
        # A merge group carries no description; its pull request was checked.
        status, output = self.run_job(FIRST_CHECKED, None, "merge_group")
        self.assertEqual(status, 0)
        self.assertIn("merge queue", output)

    def test_other_events_are_refused(self) -> None:
        with self.assertRaisesRegex(SystemExit, "pull requests"):
            self.run_job(FIRST_CHECKED, None, "push")

    def test_the_workflow_runs_the_rules_and_the_check(self) -> None:
        workflow = (ROOT / ".github" / "workflows" / "documentation.yml").read_text()
        self.assertIn("-p test_documentation_check.py", workflow)
        self.assertIn("python3 tools/check_documentation.py", workflow)
        self.assertIn("  merge_group:\n", workflow)
        self.assertIn(
            "if: github.event_name == 'merge_group' || "
            "github.event.pull_request.state == 'open'",
            workflow,
        )
        # Queued merge groups have no pull request number and must not share
        # one concurrency group, which would cancel each other.
        self.assertIn(
            "documentation-${{ github.event.pull_request.number || github.ref }}",
            workflow,
        )


if __name__ == "__main__":
    unittest.main()
