"""Behavior checks for frozen released database migrations."""

import subprocess
import sys
import tempfile
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / "tools"))

import check_frozen_migrations as frozen


def _git(repo: Path, *args: str) -> str:
    return subprocess.check_output(
        ["git", *args], cwd=repo, text=True, stderr=subprocess.PIPE
    ).strip()


def _init_repo(repo: Path) -> None:
    _git(repo, "init", "-b", "master")
    _git(repo, "config", "user.name", "Synthetic Maintainer")
    _git(repo, "config", "user.email", "maintainer@synthetic.invalid")
    _git(repo, "config", "commit.gpgsign", "false")


def _commit_files(repo: Path, files: dict[str, str], message: str) -> str:
    for relative, content in files.items():
        path = repo / relative
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_text(content, encoding="utf-8")
    _git(repo, "add", "-A")
    _git(repo, "commit", "-m", message)
    return _git(repo, "rev-parse", "HEAD")


class FrozenMigrationsTests(unittest.TestCase):
    def setUp(self) -> None:
        self._temporary = tempfile.TemporaryDirectory(prefix="openetrm-frozen-migs-")
        self.repo = Path(self._temporary.name) / "repo"
        self.repo.mkdir()
        _init_repo(self.repo)

    def tearDown(self) -> None:
        self._temporary.cleanup()

    def test_passes_without_semver_tag_when_migrations_are_contiguous(self) -> None:
        _commit_files(
            self.repo,
            {
                "db/migrations/0001_first.sql": "SELECT 1;\n",
                "db/migrations/0002_second.sql": "SELECT 2;\n",
            },
            "Initial migrations",
        )
        _git(
            self.repo,
            "tag",
            "deploy-" + "a" * 40,
        )
        result = frozen.check_repository(self.repo)
        self.assertTrue(result.ok, result.errors)
        self.assertIsNone(result.release_tag)
        self.assertEqual(result.checked_released_count, 0)
        self.assertEqual(result.total_migrations, 2)

    def test_detects_semver_ordering_and_ignores_rc_and_deploy_tags(self) -> None:
        _commit_files(
            self.repo,
            {"db/migrations/0001_first.sql": "SELECT 1;\n"},
            "v0.1.0",
        )
        _git(self.repo, "tag", "-a", "v0.1.0", "-m", "Release 0.1.0")
        _commit_files(
            self.repo,
            {"db/migrations/0002_second.sql": "SELECT 2;\n"},
            "v0.2.0",
        )
        _git(self.repo, "tag", "-a", "v0.2.0", "-m", "Release 0.2.0")
        _commit_files(
            self.repo,
            {"db/migrations/0003_third.sql": "SELECT 3;\n"},
            "v0.10.0",
        )
        _git(self.repo, "tag", "-a", "v0.10.0", "-m", "Release 0.10.0")
        _commit_files(
            self.repo,
            {"db/migrations/0004_fourth.sql": "SELECT 4;\n"},
            "v0.11.0-rc.1",
        )
        _git(self.repo, "tag", "-a", "v0.11.0-rc.1", "-m", "RC 1")
        _git(self.repo, "tag", "deploy-" + "b" * 40)

        self.assertEqual(frozen.latest_release_tag(self.repo), "v0.10.0")
        # Editing unreleased 0004 (only in rc.1) is allowed; 0001-0003 are frozen.
        _commit_files(
            self.repo,
            {"db/migrations/0004_fourth.sql": "SELECT 40;\n"},
            "Update unreleased migration",
        )
        result = frozen.check_repository(self.repo)
        self.assertTrue(result.ok, result.errors)
        self.assertEqual(result.release_tag, "v0.10.0")
        self.assertEqual(result.checked_released_count, 3)

    def test_allows_adding_new_migrations_after_release(self) -> None:
        _commit_files(
            self.repo,
            {
                "db/migrations/0001_first.sql": "SELECT 1;\n",
                "db/migrations/0002_second.sql": "SELECT 2;\n",
            },
            "Release 0.1.0",
        )
        _git(self.repo, "tag", "-a", "v0.1.0", "-m", "Release 0.1.0")
        _commit_files(
            self.repo,
            {"db/migrations/0003_third.sql": "SELECT 3;\n"},
            "Add third migration",
        )
        result = frozen.check_repository(self.repo)
        self.assertTrue(result.ok, result.errors)
        self.assertEqual(result.release_tag, "v0.1.0")
        self.assertEqual(result.checked_released_count, 2)
        self.assertEqual(result.total_migrations, 3)

    def test_rejects_modified_released_migration(self) -> None:
        _commit_files(
            self.repo,
            {
                "db/migrations/0001_first.sql": "SELECT 1;\n",
                "db/migrations/0002_second.sql": "SELECT 2;\n",
            },
            "Release 0.1.0",
        )
        _git(self.repo, "tag", "-a", "v0.1.0", "-m", "Release 0.1.0")
        _commit_files(
            self.repo,
            {"db/migrations/0001_first.sql": "SELECT 1; -- trailing comment\n"},
            "Edit released migration",
        )
        result = frozen.check_repository(self.repo)
        self.assertFalse(result.ok)
        self.assertTrue(
            any(
                "0001_first.sql" in error and "v0.1.0" in error
                for error in result.errors
            ),
            result.errors,
        )

    def test_rejects_deleted_or_renamed_released_migration(self) -> None:
        _commit_files(
            self.repo,
            {
                "db/migrations/0001_first.sql": "SELECT 1;\n",
                "db/migrations/0002_second.sql": "SELECT 2;\n",
            },
            "Release 0.1.0",
        )
        _git(self.repo, "tag", "-a", "v0.1.0", "-m", "Release 0.1.0")
        (self.repo / "db/migrations/0002_second.sql").unlink()
        _commit_files(
            self.repo,
            {"db/migrations/0002_renamed.sql": "SELECT 2;\n"},
            "Rename released migration",
        )
        result = frozen.check_repository(self.repo)
        self.assertFalse(result.ok)
        self.assertTrue(
            any("0002_second.sql" in error for error in result.errors),
            result.errors,
        )

    def test_rejects_symlink_replacing_released_migration(self) -> None:
        _commit_files(
            self.repo,
            {"db/migrations/0001_first.sql": "SELECT 1;\n"},
            "Release 0.1.0",
        )
        _git(self.repo, "tag", "-a", "v0.1.0", "-m", "Release 0.1.0")
        target = self.repo / "db/migrations/0001_first.sql"
        target.unlink()
        (self.repo / "db/alt.sql").write_text("SELECT 1;\n", encoding="utf-8")
        target.symlink_to("../alt.sql")
        _git(self.repo, "add", "-A")
        _git(self.repo, "commit", "-m", "Symlink migration")
        result = frozen.check_repository(self.repo)
        self.assertFalse(result.ok)
        self.assertTrue(
            any("0001_first.sql" in error for error in result.errors),
            result.errors,
        )

    def test_rejects_noncontiguous_or_malformed_migration_names(self) -> None:
        _commit_files(
            self.repo,
            {
                "db/migrations/0001_first.sql": "SELECT 1;\n",
                "db/migrations/0003_gap.sql": "SELECT 3;\n",
            },
            "Gap in numbering",
        )
        result = frozen.check_repository(self.repo)
        self.assertFalse(result.ok)
        self.assertTrue(
            any("contiguous" in error.lower() for error in result.errors),
            result.errors,
        )

    def test_explicit_tag_override_and_worktree_mode(self) -> None:
        _commit_files(
            self.repo,
            {"db/migrations/0001_first.sql": "SELECT 1;\n"},
            "Deploy tag",
        )
        deploy_tag = "deploy-" + "c" * 40
        _git(self.repo, "tag", deploy_tag)
        # Uncommitted worktree edit caught only when worktree=True.
        (self.repo / "db/migrations/0001_first.sql").write_text(
            "SELECT 99;\n", encoding="utf-8"
        )
        committed = frozen.check_repository(self.repo, release_tag=deploy_tag)
        self.assertTrue(committed.ok, committed.errors)
        dirty = frozen.check_repository(
            self.repo, release_tag=deploy_tag, check_worktree=True
        )
        self.assertFalse(dirty.ok)
        self.assertTrue(
            any("0001_first.sql" in error for error in dirty.errors),
            dirty.errors,
        )

    def test_workflow_configuration_is_fast_and_pr_scoped(self) -> None:
        workflow = (ROOT / ".github" / "workflows" / "frozen-migrations.yml").read_text(
            encoding="utf-8"
        )
        self.assertIn("pull_request:", workflow)
        self.assertIn("push:", workflow)
        self.assertIn("timeout-minutes: 2", workflow)
        self.assertIn("fetch-depth: 0", workflow)
        self.assertIn("fetch-tags: true", workflow)
        self.assertIn("tools/check_frozen_migrations.py", workflow)
        self.assertIn("test_frozen_migrations.py", workflow)

    def test_rejects_empty_migrations_directory_even_without_release_tag(self) -> None:
        _commit_files(self.repo, {"README.md": "empty\n"}, "No migrations")
        result = frozen.check_repository(self.repo)
        self.assertFalse(result.ok)
        self.assertTrue(
            any("db/migrations" in error for error in result.errors), result.errors
        )

    def test_rejects_symlink_replacing_migrations_directory_in_git_and_worktree(
        self,
    ) -> None:
        _commit_files(
            self.repo,
            {"db/migrations/0001_first.sql": "SELECT 1;\n"},
            "Release 0.1.0",
        )
        _git(self.repo, "tag", "-a", "v0.1.0", "-m", "Release 0.1.0")
        (self.repo / "db/alt").mkdir(parents=True)
        (self.repo / "db/alt/0001_first.sql").write_text(
            "SELECT 1;\n", encoding="utf-8"
        )
        (self.repo / "db/migrations/0001_first.sql").unlink()
        (self.repo / "db/migrations").rmdir()
        (self.repo / "db/migrations").symlink_to("alt")

        worktree_result = frozen.check_repository(self.repo, check_worktree=True)
        self.assertFalse(worktree_result.ok)
        self.assertTrue(
            any("symlink" in error.lower() for error in worktree_result.errors),
            worktree_result.errors,
        )

        _git(self.repo, "add", "-A")
        _git(self.repo, "commit", "-m", "Replace migrations dir with symlink")
        tree_result = frozen.check_repository(self.repo)
        self.assertFalse(tree_result.ok)
        self.assertTrue(
            any("db/migrations" in error for error in tree_result.errors),
            tree_result.errors,
        )

    def test_rejects_shallow_clone_without_release_tags_unless_explicitly_allowed(
        self,
    ) -> None:
        _commit_files(
            self.repo,
            {"db/migrations/0001_first.sql": "SELECT 1;\n"},
            "First",
        )
        _commit_files(
            self.repo,
            {"db/migrations/0002_second.sql": "SELECT 2;\n"},
            "Second",
        )
        shallow = Path(self._temporary.name) / "shallow"
        subprocess.check_call(
            ["git", "clone", "--depth", "1", f"file://{self.repo}", str(shallow)],
            stdout=subprocess.DEVNULL,
            stderr=subprocess.DEVNULL,
        )
        rejected = frozen.check_repository(shallow)
        self.assertFalse(rejected.ok)
        self.assertTrue(
            any("shallow" in error.lower() for error in rejected.errors),
            rejected.errors,
        )
        allowed = frozen.check_repository(shallow, allow_shallow=True)
        self.assertTrue(allowed.ok, allowed.errors)

    def test_handles_branch_shadowing_tag_name_and_rejects_flag_injection(
        self,
    ) -> None:
        _commit_files(
            self.repo,
            {"db/migrations/0001_first.sql": "SELECT 1;\n"},
            "Release 0.1.0",
        )
        _git(self.repo, "tag", "-a", "v0.1.0", "-m", "Release 0.1.0")
        _commit_files(
            self.repo,
            {"db/migrations/0001_first.sql": "SELECT 999;\n"},
            "Tamper released migration",
        )
        # Create a branch with the exact same name as the tag pointing at the tampered commit.
        _git(self.repo, "branch", "v0.1.0")
        result = frozen.check_repository(self.repo)
        self.assertFalse(result.ok)
        self.assertTrue(
            any("0001_first.sql" in error for error in result.errors), result.errors
        )

        flag_injected = frozen.check_repository(self.repo, candidate_ref="--all")
        self.assertFalse(flag_injected.ok)


if __name__ == "__main__":
    unittest.main()
