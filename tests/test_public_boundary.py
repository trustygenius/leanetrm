"""Synthetic checks for the public boundary check (D583)."""

from __future__ import annotations

import importlib.util
import os
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
SPEC = importlib.util.spec_from_file_location("check_public_boundary", ROOT / "tools/check_public_boundary.py")
boundary = importlib.util.module_from_spec(SPEC)
assert SPEC.loader is not None
sys.modules[SPEC.name] = boundary
SPEC.loader.exec_module(boundary)

# Built here so this file only names the marker inside a test.
MARKER = "SPDX-License-Identifier: " + "LicenseRef-" + "LeanETRM-Commercial"


class PublicBoundaryTests(unittest.TestCase):
    def setUp(self) -> None:
        self.directory = tempfile.TemporaryDirectory()
        self.repo = Path(self.directory.name)
        self.git("init", "-q", "-b", "master")
        self.git("config", "user.name", "Synthetic CI Check")
        self.git("config", "user.email", "ci@example.invalid")
        self.git("config", "commit.gpgsign", "false")
        self.git("config", "core.hooksPath", "/dev/null")
        self.write("README.md", "synthetic baseline\n")
        self.base = self.commit("baseline")

    def tearDown(self) -> None:
        self.directory.cleanup()

    def git(self, *args: str) -> str:
        return subprocess.run(["git", *args], cwd=self.repo, check=True, text=True,
                              capture_output=True).stdout.strip()

    def write(self, relative: str, text: str) -> None:
        path = self.repo / relative
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_text(text, encoding="utf-8")

    def commit(self, message: str) -> str:
        self.git("add", "-A")
        self.git("commit", "-q", "--allow-empty", "-m", message)
        return self.git("rev-parse", "HEAD")

    def findings(self, private: list[str] | None = None) -> list[str]:
        patterns = boundary.load_private_patterns({"PUBLIC_BOUNDARY_DENY": "\n".join(private or []),
                                                   "PUBLIC_BOUNDARY_DENY_FILE": "/nonexistent"})
        return [f"{f.where}: {f.reason}" for f in boundary.scan(["HEAD", "--not", self.base], patterns, self.repo)]

    def test_ordinary_change_passes(self) -> None:
        self.write("src/Pricing.cs", "class Pricing {}\n")
        self.commit("Add pricing")
        self.assertEqual(self.findings(), [])

    def test_staging_forge_files_are_refused(self) -> None:
        self.write(".gitea/workflows/staged.yml", "on: push\n")
        self.commit("Add staging workflow")
        self.assertEqual(self.findings(), [".gitea/workflows/staged.yml: private staging forge configuration"])

    def test_commercial_tree_is_refused(self) -> None:
        self.write("pro/kernel.rs", "fn main() {}\n")
        self.commit("Add kernel")
        self.assertIn("pro/kernel.rs: commercial add-on tree", self.findings())

    def test_commercial_marker_is_refused_even_if_removed_later(self) -> None:
        self.write("src/Turbo.cs", f"// {MARKER}\nclass Turbo {{}}\n")
        self.commit("Add turbo")
        self.write("src/Turbo.cs", "class Turbo {}\n")
        self.commit("Drop header")
        self.assertEqual(self.findings(), ["src/Turbo.cs: adds a line with the commercial marker"])

    def test_private_pattern_is_reported_by_number_only(self) -> None:
        self.write("src/Cache.cs", "class SecretWidgetCache {}\n")
        self.commit("Add cache")
        found = self.findings([r"# comment line", r"Unrelated", r"SecretWidget\w*"])
        self.assertEqual(found, ["src/Cache.cs: adds a line matching private pattern #2"])
        self.assertNotIn("SecretWidget", " ".join(found))

    def test_private_pattern_in_path_and_message(self) -> None:
        self.write("tools/secret_widget_bench.py", "print(1)\n")
        self.commit("Bench the secret_widget path")
        found = self.findings([r"secret_widget"])
        self.assertIn("tools/secret_widget_bench.py: path matches private pattern #1", found)
        self.assertIn("commit message: matches private pattern #1", found)

    def test_clean_merge_of_public_history_passes(self) -> None:
        self.git("checkout", "-q", "-b", "topic")
        self.write("a.txt", "topic\n")
        self.commit("Topic")
        self.git("checkout", "-q", "master")
        self.write("b.txt", "master\n")
        self.commit("Master")
        self.git("checkout", "-q", "topic")
        self.git("merge", "-q", "--no-edit", "master")
        self.assertEqual(self.findings(), [])

    def test_line_added_only_by_a_merge_is_refused(self) -> None:
        self.git("checkout", "-q", "-b", "topic")
        self.write("a.txt", "topic\n")
        self.commit("Topic")
        self.git("checkout", "-q", "master")
        self.write("b.txt", "master\n")
        self.commit("Master")
        self.git("checkout", "-q", "topic")
        self.git("merge", "-q", "--no-commit", "master")
        self.write("a.txt", f"topic\n{MARKER}\n")
        self.git("add", "-A")
        self.git("commit", "-q", "--no-edit")
        self.assertEqual(self.findings(), ["a.txt: adds a line with the commercial marker"])

    def test_exempt_documentation_may_name_the_marker(self) -> None:
        self.write("docs/public-boundary.md", f"Private files carry `{MARKER}`.\n")
        self.commit("Document the marker")
        self.assertEqual(self.findings(), [])

    def test_public_url_detection(self) -> None:
        self.assertTrue(boundary.is_public_url("https://github.com/example/repo"))
        self.assertTrue(boundary.is_public_url("git@github.com:example/repo.git"))
        self.assertFalse(boundary.is_public_url("http://forge.example.invalid:3000/team/repo.git"))
        self.assertFalse(boundary.is_public_url("ssh://git@forge.example.invalid/team/repo.git"))

    def test_pre_push_ranges(self) -> None:
        zero = boundary.ZERO
        ranges = boundary.pre_push_rev_args([
            f"refs/heads/a {'1' * 40} refs/heads/a {zero}",
            f"(delete) {zero} refs/heads/b {'2' * 40}",
            f"refs/heads/c {'3' * 40} refs/heads/c {'4' * 40}",
        ], ["--remotes=origin"])
        self.assertEqual(ranges, [["1" * 40, "--not", "--remotes=origin"],
                                  ["3" * 40, "--not", "--remotes=origin", "4" * 40]])

    def test_private_forge_refs_do_not_count_as_published(self) -> None:
        self.git("remote", "add", "origin", "https://github.com/example/public.git")
        self.git("remote", "add", "stage", "http://forge.example.invalid:3000/team/repo.git")
        self.assertEqual(boundary.public_exclusions(self.repo), ["--remotes=origin"])

    def test_github_event_ranges(self) -> None:
        repo = {"default_branch": "master"}
        self.assertEqual(boundary.github_rev_args("push", {
            "ref": "refs/heads/topic", "before": boundary.ZERO, "after": "b" * 40, "repository": repo}),
            ["b" * 40, "--not", "origin/master"])
        self.assertEqual(boundary.github_rev_args("push", {
            "ref": "refs/heads/master", "before": "a" * 40, "after": "b" * 40, "repository": repo}),
            ["b" * 40, "--not", "a" * 40])
        self.assertEqual(boundary.github_rev_args("push", {
            "ref": "refs/heads/topic", "before": "a" * 40, "after": boundary.ZERO, "repository": repo}), [])
        self.assertEqual(boundary.github_rev_args("pull_request", {
            "pull_request": {"head": {"sha": "h"}, "base": {"sha": "b"}}}), ["h", "--not", "b"])
        self.assertEqual(boundary.github_rev_args("merge_group", {
            "merge_group": {"head_sha": "h", "base_sha": "b"}}), ["h", "--not", "b"])


if __name__ == "__main__":
    unittest.main()
