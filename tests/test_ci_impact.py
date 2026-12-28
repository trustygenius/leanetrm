"""Impact selection against synthetic changes and disposable Git history."""
import contextlib
import http.client
import http.server
import io
import json
import os
from pathlib import Path
import re
import subprocess
import sys
import tempfile
import threading
import unittest
import urllib.request
from unittest import mock

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / 'tools'))
from check_all import ALL_GROUPS, GROUPS
import ci_impact
from ci_impact import (
    TestedMerge,
    changed_paths,
    compare_tested_merge,
    plan,
    successful_master_pushes,
    successful_merge_group_commits,
    successful_test_merges,
    verified_push_paths,
)


def expected_matrix(groups: list[str]) -> str:
    """Replace the aggregate in place, preserving every other selected job."""
    jobs = groups.copy()
    if "lifecycle" in jobs:
        index = jobs.index("lifecycle")
        jobs[index : index + 1] = ["lifecycle-actions", "lifecycle-delivery"]
    return "groups=" + json.dumps(jobs, separators=(",", ":")) + "\n"


class ImpactTests(unittest.TestCase):
    def groups(self, *paths, event='pull_request'):
        return plan(paths, event=event)['groups']

    def test_documentation_and_site_only_need_repository_checks(self):
        for path in ('README.md', 'docs/architecture.md', 'site/index.html'):
            self.assertEqual(self.groups(path), ['repository'])

    def test_settlement_reference_model_selects_its_ppa_consumer(self):
        # The PPA settlement previews import this model as their oracle.
        self.assertEqual(self.groups('specs/settlement/reference_model.py'), ['repository', 'ppa'])

    def test_web_unit_tests_do_not_run_database_or_managed_checks(self):
        self.assertEqual(self.groups('web/tests/amount-display.test.mjs'),
                         ['repository', 'frontend'])

    def test_managed_test_edits_select_the_managed_checks(self):
        self.assertEqual(self.groups('tests/OpenEtrm.Rates.Checks/Program.cs'),
                         ['repository', 'managed'])

    def test_managed_integration_helpers_select_every_consumer(self):
        for path in ('tests/OpenEtrm.Api.Checks/GasBookingChecks.cs',
                     'tests/OpenEtrm.MarketData.Checks/PpaAcceptanceFixture.cs',
                     'tests/OpenEtrm.MarketData.Checks/MixedResolutionFixture.cs'):
            self.assertEqual(self.groups(path), list(ALL_GROUPS))

    def test_browser_test_edits_select_their_consumers(self):
        self.assertEqual(self.groups('tests/browser/swaps.mjs'),
                         ['repository', 'frontend', 'standard', 'trading'])
        self.assertEqual(self.groups('tests/browser/assistant-panel.mjs'),
                         ['repository', 'assistant'])
        self.assertEqual(self.groups('tests/browser/scheduled-authoring.mjs'),
                         ['repository', 'settlement'])
        self.assertEqual(self.groups('tests/browser/risk.mjs'),
                         ['repository', 'frontend', 'standard', 'risk'])
        self.assertEqual(self.groups('tests/browser/risk-closes.mjs'),
                         ['repository', 'risk'])

    def test_combined_changes_union_consumers_in_stable_order(self):
        self.assertEqual(self.groups('tests/browser/ppa.mjs', 'web/tests/grid.test.mjs',
                                     'tests/browser/swaps.mjs', 'tests/browser/ppa.mjs'),
                         ['repository', 'frontend', 'standard', 'trading', 'ppa'])

    def test_web_runtime_checks_every_integration_consumer(self):
        selected = self.groups('web/src/amount-display.ts')
        self.assertEqual(selected, ['repository', 'frontend', 'database', *GROUPS])

    def test_unknown_and_cross_cutting_changes_run_everything(self):
        for path in ('src/OpenEtrm.Shared/Temporal.cs', 'db/migrations/0001_base.sql',
                     '.github/workflows/ci.yml', 'global.json', 'deploy/compose.yaml',
                     'tools/run_preview.py', 'tests/browser/new-scenario.mjs',
                     'docs/executable.py', 'new-component/file.txt', 'AGENTS.md',
                     'LICENSE', 'web/package-lock.json',
                     # Inputs of the release bundle and its build.
                     'deploy/Dockerfile', 'db/bootstrap.sql', 'LICENSES/third-party.txt',
                     'tools/package_release.py', 'tools/release_bundle.py',
                     'tools/publish_release.py', '.node-version', 'web/build.mjs'):
            with self.subTest(path=path):
                self.assertEqual(self.groups(path), list(ALL_GROUPS))

    def test_unverified_pushes_and_manual_runs_cannot_use_partial_verification(self):
        for event in ('push', 'workflow_dispatch', 'unexpected'):
            self.assertEqual(self.groups('web/tests/grid.test.mjs', event=event), list(ALL_GROUPS))
        self.assertEqual(self.groups('docs/plan.md', event='push'), list(ALL_GROUPS))
        self.assertEqual(self.groups('docs/plan.md', event='workflow_dispatch'), list(ALL_GROUPS))
        self.assertTrue(plan(['docs/plan.md'], event='push')['full'])
        self.assertTrue(plan(['src/new.cs'], event='push')['full'])

    def test_verified_documentation_push_runs_repository_checks_and_may_publish(self):
        # D405 as amended on 2026-12-03. `verified` means the paths are every
        # change since the last successfully verified master push.
        for paths in (['docs/plan.md'], ['README.md', 'docs/a.md', 'site/index.html'], ['tests/test_tool.py']):
            with self.subTest(paths=paths):
                result = plan(paths, event='push', verified=True)
                self.assertEqual(result['groups'], ['repository'])
                self.assertFalse(result['full'])
                self.assertTrue(result['publish'])

    def test_merge_group_verified_push_skips_the_master_rerun(self):
        result = plan(['src/runtime.cs'], event='push', verified=True, queue_verified=True)
        self.assertEqual(result['groups'], [])
        self.assertFalse(result['full'])
        self.assertTrue(result['publish'])
        self.assertTrue(result['queue_verified'])

    def test_verified_push_with_any_other_consumer_runs_everything(self):
        for paths in (['docs/plan.md', 'src/OpenEtrm.Api/Program.cs'], ['web/tests/grid.test.mjs'],
                      ['specs/settlement/reference_model.py'], ['tests/browser/swaps.mjs'],
                      ['web/src/app.ts'], ['.github/workflows/ci.yml'], ['tools/ci_impact.py'], []):
            with self.subTest(paths=paths):
                result = plan(paths, event='push', verified=True)
                self.assertEqual(result['groups'], list(ALL_GROUPS))
                self.assertTrue(result['full'] and result['publish'])

    def test_only_a_verified_master_push_can_be_narrowed_or_published_without_the_full_gate(self):
        self.assertEqual(plan(['docs/plan.md'], event='push')['groups'], list(ALL_GROUPS))
        for event in ('workflow_dispatch', 'unexpected'):
            self.assertEqual(plan(['docs/plan.md'], event=event, verified=True)['groups'], list(ALL_GROUPS))
        narrowed = plan(['docs/plan.md'], event='pull_request', verified=True)
        self.assertEqual(narrowed['groups'], ['repository'])
        self.assertFalse(narrowed['publish'])

    def test_a_repository_only_consumer_is_not_by_itself_publishable_without_the_gate(self):
        # A path mapped to the repository checks to speed up pull requests must
        # not thereby become a change that master may publish without the gate.
        with mock.patch.object(ci_impact, 'consumers', return_value=('repository',)):
            self.assertEqual(plan(['src/runtime.cs'], event='pull_request')['groups'], ['repository'])
            result = plan(['src/runtime.cs'], event='push', verified=True)
        self.assertEqual(result['groups'], list(ALL_GROUPS))
        for path in ('README.md', 'docs/a.md', 'docs/sub/b.md', 'site/index.html', 'tests/test_tool.py'):
            self.assertTrue(ci_impact.release_neutral(path), path)
        for path in ('docs/executable.py', 'docs/a.MD', 'tests/sub/test_x.py', 'AGENTS.md', 'LICENSE',
                     'specs/settlement/README.md', '.gitattributes', '.gitmodules', 'src/help.md'):
            self.assertFalse(ci_impact.release_neutral(path), path)

    def test_tracked_tree_has_no_symlinks_or_submodules(self):
        # The documentation rule reads path names. A symlink or a submodule would
        # let a documentation path carry, or hide, a runtime input.
        if not (ROOT / '.git').exists():
            self.skipTest('Not a Git checkout')
        listed = subprocess.check_output(['git', 'ls-files', '-s'], cwd=ROOT, text=True).splitlines()
        self.assertEqual([line for line in listed if line.split()[0] in ('120000', '160000')], [])

    def test_all_gas_jobs_are_required_for_shared_changes_and_release(self):
        gas_jobs = {'gas', 'gas-native', 'gas-browser'}
        for event, path in (
            ('pull_request', 'src/OpenEtrm.Api/Program.cs'),
            ('pull_request', 'web/src/app.ts'),
            ('pull_request', 'tests/browser/gas-operations.mjs'),
            ('push', 'docs/plan.md'),
            ('workflow_dispatch', 'docs/plan.md'),
        ):
            with self.subTest(event=event, path=path):
                self.assertTrue(gas_jobs.issubset(self.groups(path, event=event)))

    def test_crude_parcel_cost_changes_route_to_required_ci_groups(self) -> None:
        """Verify crude parcel cost migrations, backend, browser, and tool edits require the full gate and web edits cover physical/assistant/frontend."""
        for path in (
            "db/migrations/0492_crude_parcel_cost_scopes.sql",
            "db/migrations/0522_crude_parcel_cost_sources.sql",
            "db/migrations/0532_crude_parcel_freight_corrections.sql",
            "db/migrations/0536_crude_parcel_cost_workspace.sql",
            "db/migrations/0537_crude_parcels_assistant_page.sql",
            "src/OpenEtrm.MarketData/Crude/CrudeParcelCosts.cs",
            "src/OpenEtrm.Api/CrudeParcelCostSources.cs",
            "src/OpenEtrm.Api/CrudeParcelCostStore.cs",
            "tests/OpenEtrm.MarketData.Checks/CrudeParcelCostChecks.cs",
            "tests/OpenEtrm.Api.Checks/CrudeParcelCostApiChecks.cs",
            "tools/check_crude_parcel_costs.py",
            "tools/check_crude_parcel_cost_f6.py",
            "tools/check_crude_parcel_cost_upgrade.py",
            "tools/check_crude_parcel_cost_assistant.py",
            "tools/crude_parcel_cost_f6_qualification.py",
            "tools/crude_parcel_cost_f6_upgrade.py",
            "tests/browser/crude-parcel-costs.mjs",
            "tests/browser/crude-parcel-costs-ui.mjs",
            "tests/browser/crude-parcel-costs-flow.mjs",
            "tests/browser/record-crude-parcel-costs.mjs",
        ):
            with self.subTest(path=path):
                self.assertEqual(self.groups(path), list(ALL_GROUPS))
        for path in (
            "web/src/crude-parcel-costs-model.ts",
            "web/src/crude-parcel-costs-view.ts",
        ):
            with self.subTest(path=path):
                selected = self.groups(path)
                self.assertEqual(
                    selected, ["repository", "frontend", "database", *GROUPS]
                )
                self.assertTrue(
                    {"frontend", "physical", "assistant"}.issubset(selected)
                )
        self.assertEqual(
            self.groups("web/tests/crude-parcel-costs-browser.test.mjs"),
            ["repository", "frontend"],
        )

    def test_queued_documentation_runs_repository_checks_only(self) -> None:
        paths = ["README.md", "docs/a.md", "site/index.html", "tests/test_tool.py"]
        result = plan(paths, event="merge_group", verified=True)
        self.assertEqual(result["groups"], ["repository"])
        self.assertFalse(result["full"] or result["publish"])
        self.assertFalse(result["queue_verified"])

    def test_queued_change_without_verified_history_runs_everything(self) -> None:
        tested = TestedMerge([], frozenset(ALL_GROUPS))
        for paths in (["docs/a.md"], ["src/runtime.cs"], [], None):
            with self.subTest(paths=paths):
                result = plan(paths, event="merge_group", tested=tested)
                self.assertEqual(result["groups"], list(ALL_GROUPS))
        unchanged = plan([], event="merge_group", verified=True, tested=tested)
        self.assertEqual(unchanged["groups"], list(ALL_GROUPS))

    def test_queued_change_repeats_no_group_its_pull_request_passed(self) -> None:
        # A web change's pull request runs every group but the managed checks.
        web = frozenset(ALL_GROUPS) - {"managed"}
        for differing in ([], ["README.md", "docs/a.md"]):
            for passed, groups in (
                (frozenset(ALL_GROUPS), ["repository"]),
                (web, ["repository", "managed"]),
                (frozenset(), list(ALL_GROUPS)),
            ):
                with self.subTest(differing=differing, groups=groups):
                    result = plan(
                        ["src/runtime.cs"],
                        event="merge_group",
                        verified=True,
                        tested=TestedMerge(differing, passed),
                    )
                    self.assertEqual(result["groups"], groups)

    def test_queued_merge_that_differs_from_the_tested_one_runs_everything(
        self,
    ) -> None:
        for path in ("src/other.cs", "web/tests/grid.test.mjs", "tools/check_all.py"):
            with self.subTest(path=path):
                result = plan(
                    ["src/runtime.cs"],
                    event="merge_group",
                    verified=True,
                    tested=TestedMerge(["docs/a.md", path], frozenset(ALL_GROUPS)),
                )
                self.assertEqual(result["groups"], list(ALL_GROUPS))

    def test_a_change_to_the_gate_does_not_vouch_for_itself(self) -> None:
        for path in (
            ".github/workflows/ci.yml",
            ".github/workflows/new.yml",
            "tools/ci_impact.py",
            "tools/check_all.py",
        ):
            with self.subTest(path=path):
                result = plan(
                    ["src/runtime.cs", path],
                    event="merge_group",
                    verified=True,
                    tested=TestedMerge([], frozenset(ALL_GROUPS)),
                )
                self.assertEqual(result["groups"], list(ALL_GROUPS))

    def test_only_the_merge_queue_reuses_a_pull_request_run(self) -> None:
        tested = TestedMerge([], frozenset(ALL_GROUPS))
        for event in ("push", "workflow_dispatch", "unexpected"):
            with self.subTest(event=event):
                result = plan(
                    ["src/runtime.cs"], event=event, verified=True, tested=tested
                )
                self.assertEqual(result["groups"], list(ALL_GROUPS))

    def test_missing_or_empty_diff_runs_everything(self):
        for paths in (None, []):
            self.assertEqual(plan(paths, event='pull_request')['groups'], list(ALL_GROUPS))


class DisposableRepository(unittest.TestCase):
    def setUp(self):
        temporary = tempfile.TemporaryDirectory(prefix='openetrm-impact-')
        self.addCleanup(temporary.cleanup)
        self.repo = Path(temporary.name)
        self.git('init', '-q', '--initial-branch=master')
        self.git('config', 'user.name', 'Synthetic CI Check')
        self.git('config', 'user.email', 'ci@example.invalid')
        self.git('config', 'commit.gpgsign', 'false')
        self.git('config', 'core.hooksPath', '/dev/null')
        self.write('README.md', 'synthetic baseline')
        self.commit()
        self.base = self.git('rev-parse', 'HEAD').strip()

    def git(self, *args):
        return subprocess.check_output(['git', *args], cwd=self.repo, text=True,
                                       stderr=subprocess.PIPE)

    def write(self, path, value):
        target = self.repo / path
        target.parent.mkdir(parents=True, exist_ok=True)
        target.write_text(value)

    def commit(self, message='Synthetic change'):
        self.git('add', '--all')
        self.git('commit', '-qm', message)
        return self.git('rev-parse', 'HEAD').strip()

    @staticmethod
    def pull(base, head, target='master'):
        return {'pull_request': {'base': {'sha': base, 'ref': target}, 'head': {'sha': head}},
                'repository': {'default_branch': 'master'}}

    def topic(self, *paths):
        # A distinct message keeps a topic commit from sharing an identity with
        # a target commit that makes the same change in the same second.
        self.git('checkout', '-qb', 'topic')
        for path in paths:
            self.write(path, 'synthetic ' + path)
        head = self.commit('Synthetic topic change')
        self.git('checkout', '-q', 'master')
        return head

    def merge_topic(self):
        self.git('merge', '--no-ff', '-qm', 'Synthetic merge', 'topic')

    @staticmethod
    def pushed(before, after, ref='refs/heads/master'):
        return {'ref': ref, 'before': before, 'after': after, 'repository': {'default_branch': 'master'}}


class GitChangesTests(DisposableRepository):
    def test_deletion_and_rename_include_old_and_new_paths(self) -> None:
        self.write("src/shared.cs", "synthetic")
        before = self.commit()
        (self.repo / "docs").mkdir()
        self.git("mv", "src/shared.cs", "docs/shared.md")
        after = self.commit()
        paths = changed_paths(self.repo, "push", {"before": before, "after": after})
        self.assertEqual(set(paths or ()), {"src/shared.cs", "docs/shared.md"})
        self.assertTrue(plan(paths, event="push")["full"])

    def test_pull_request_selects_what_it_changes_in_the_tested_merge(self) -> None:
        # D405 as amended. The reported base stays at the common ancestor while
        # the target moves on, so the comparison uses the tested merge's first
        # parent: a documentation topic behind a runtime change stays documentation.
        head = self.topic("docs/topic.md")
        self.write("src/shared.cs", "synthetic target change")
        self.commit()
        self.merge_topic()
        paths = changed_paths(self.repo, "pull_request", self.pull(self.base, head))
        self.assertEqual(set(paths or ()), {"docs/topic.md"})
        self.assertEqual(plan(paths, event="pull_request")["groups"], ["repository"])

    def test_pull_request_runtime_change_behind_its_target_still_runs_everything(
        self,
    ) -> None:
        head = self.topic("src/topic.cs")
        self.write("docs/target.md", "synthetic target description")
        self.commit()
        self.merge_topic()
        paths = changed_paths(self.repo, "pull_request", self.pull(self.base, head))
        self.assertEqual(set(paths or ()), {"src/topic.cs"})
        self.assertEqual(plan(paths, event="pull_request")["groups"], list(ALL_GROUPS))

    def test_stale_reported_base_cannot_hide_a_change_the_merge_makes(self) -> None:
        # The target landed a runtime file at the reported base and removed it
        # again. A topic that adds the same file changes the merge result, even
        # though the reported base and the result agree about that file.
        head = self.topic("src/landed.cs", "docs/topic.md")
        self.write("src/landed.cs", "synthetic src/landed.cs")
        reported_base = self.commit()
        self.git("rm", "-q", "src/landed.cs")
        self.commit()
        self.merge_topic()
        paths = changed_paths(self.repo, "pull_request", self.pull(reported_base, head))
        self.assertEqual(set(paths or ()), {"src/landed.cs", "docs/topic.md"})
        self.assertEqual(plan(paths, event="pull_request")["groups"], list(ALL_GROUPS))

    def test_topic_that_already_merged_its_target_compares_only_its_changes(
        self,
    ) -> None:
        self.write("src/shared.cs", "synthetic target change")
        base = self.commit()
        self.git("checkout", "-qb", "topic", self.base)
        self.write("web/tests/topic.test.mjs", "synthetic test")
        self.commit()
        self.git("merge", "--no-ff", "-qm", "Synthetic update from target", "master")
        head = self.git("rev-parse", "HEAD").strip()
        self.git("checkout", "-q", "master")
        self.merge_topic()
        paths = changed_paths(self.repo, "pull_request", self.pull(base, head))
        self.assertEqual(set(paths or ()), {"web/tests/topic.test.mjs"})

    def test_topic_whose_changes_are_already_on_its_target_runs_everything(self):
        head = self.topic('docs/same.md')
        self.write('docs/same.md', 'synthetic docs/same.md')
        self.commit()
        self.merge_topic()
        paths = changed_paths(self.repo, 'pull_request', self.pull(self.base, head))
        self.assertEqual(paths, [])
        self.assertEqual(plan(paths, event='pull_request')['groups'], list(ALL_GROUPS))

    def test_checkout_that_is_not_the_reported_merge_runs_everything(self):
        head = self.topic('docs/topic.md')
        # The topic itself, with no merge.
        self.git('checkout', '-q', 'topic')
        self.assertIsNone(changed_paths(self.repo, 'pull_request', self.pull(self.base, head)))
        # A merge of some other head than the one reported.
        self.git('checkout', '-q', 'master')
        self.merge_topic()
        self.assertIsNone(changed_paths(self.repo, 'pull_request', self.pull(self.base, self.base)))

    def test_reported_base_outside_the_tested_target_runs_everything(self):
        self.git('checkout', '-qb', 'elsewhere')
        self.write('src/elsewhere.cs', 'synthetic unrelated history')
        elsewhere = self.commit()
        self.git('checkout', '-q', 'master')
        head = self.topic('docs/topic.md')
        self.merge_topic()
        self.assertIsNone(changed_paths(self.repo, 'pull_request', self.pull(elsewhere, head)))

    def test_pull_request_to_another_branch_runs_everything(self):
        # A later change of target does not run CI again, so a result computed
        # against another branch must already be the complete gate.
        head = self.topic('docs/topic.md')
        self.merge_topic()
        self.assertIsNone(changed_paths(self.repo, 'pull_request', self.pull(self.base, head, target='feature')))
        payload = self.pull(self.base, head)
        del payload['repository']
        self.assertIsNone(changed_paths(self.repo, 'pull_request', payload))

    def test_a_check_rerun_on_target_changes_compares_with_any_target(self) -> None:
        # The Feature evidence check runs again when the target changes, so the
        # tested merge's first parent is the right comparison for any target.
        head = self.topic("docs/topic.md")
        self.merge_topic()
        payload = self.pull(self.base, head, target="feature")
        del payload["repository"]
        paths = changed_paths(self.repo, "pull_request", payload, any_base=True)
        self.assertEqual(paths, ["docs/topic.md"])

    def test_documentation_push_compares_with_the_last_verified_push(self):
        self.write('docs/one.md', 'synthetic')
        before = self.commit()
        self.write('docs/two.md', 'synthetic')
        after = self.commit()
        paths = verified_push_paths(self.repo, self.pushed(before, after), [self.base])
        self.assertEqual(set(paths), {'docs/one.md', 'docs/two.md'})
        self.assertEqual(plan(paths, event='push', verified=True)['groups'], ['repository'])

    def test_runtime_change_since_the_verified_push_is_not_lost_behind_a_documentation_push(self):
        # The runtime push's own run was cancelled or failed, so it is not a
        # candidate. The documentation push that follows must still see it.
        self.write('src/runtime.cs', 'synthetic runtime')
        unverified = self.commit()
        self.write('docs/later.md', 'synthetic')
        after = self.commit()
        paths = verified_push_paths(self.repo, self.pushed(unverified, after), [self.base])
        self.assertEqual(set(paths), {'src/runtime.cs', 'docs/later.md'})
        self.assertEqual(plan(paths, event='push', verified=True)['groups'], list(ALL_GROUPS))

    def test_runtime_change_and_its_removal_since_the_verified_push_leave_documentation(self):
        self.write('src/runtime.cs', 'synthetic runtime')
        self.commit()
        self.git('rm', '-q', 'src/runtime.cs')
        self.write('docs/later.md', 'synthetic')
        after = self.commit()
        paths = verified_push_paths(self.repo, self.pushed(self.base, after), [self.base])
        self.assertEqual(set(paths), {'docs/later.md'})

    def test_candidates_outside_the_pushed_history_and_the_head_itself_are_skipped(self):
        self.git('checkout', '-qb', 'elsewhere')
        self.write('src/elsewhere.cs', 'synthetic unrelated history')
        elsewhere = self.commit('Synthetic unrelated change')
        self.git('checkout', '-q', 'master')
        self.write('docs/one.md', 'synthetic')
        after = self.commit()
        candidates = [after, elsewhere, 'f' * 40, 'not-a-commit', None, self.base]
        paths = verified_push_paths(self.repo, self.pushed(self.base, after), candidates)
        self.assertEqual(paths, ['docs/one.md'])

    def test_listing_order_decides_the_verified_ancestor_and_can_only_widen_the_comparison(self):
        self.write('src/runtime.cs', 'synthetic runtime')
        newer = self.commit()
        self.write('docs/later.md', 'synthetic')
        after = self.commit()
        paths = verified_push_paths(self.repo, self.pushed(newer, after), [self.base, newer])
        self.assertEqual(set(paths), {'src/runtime.cs', 'docs/later.md'})
        self.assertEqual(plan(paths, event='push', verified=True)['groups'], list(ALL_GROUPS))

    def test_merged_branches_are_compared_by_what_they_change(self):
        for path, groups in (('docs/topic.md', ['repository']), ('src/topic.cs', list(ALL_GROUPS))):
            with self.subTest(path=path):
                verified = self.git('rev-parse', 'HEAD').strip()
                self.git('checkout', '-qb', 'topic')
                self.write(path, 'synthetic ' + path)
                self.commit('Synthetic topic change')
                self.git('checkout', '-q', 'master')
                self.merge_topic()
                self.git('branch', '-qD', 'topic')
                after = self.git('rev-parse', 'HEAD').strip()
                paths = verified_push_paths(self.repo, self.pushed(verified, after), [verified])
                self.assertEqual(paths, [path])
                self.assertEqual(plan(paths, event='push', verified=True)['groups'], groups)

    def test_a_submodule_pointer_change_is_compared_even_when_configured_as_ignored(self):
        # Staged explicitly: `git add --all` would drop a pointer that has no checkout.
        def staged_commit(pointer, path, value):
            self.write(path, value)
            self.git('add', path)
            self.git('update-index', '--add', '--cacheinfo', '160000,' + pointer * 40 + ',src/vendor')
            self.git('commit', '-qm', 'Synthetic pointer ' + pointer)
            return self.git('rev-parse', 'HEAD').strip()
        verified = staged_commit('a', '.gitmodules',
                                 '[submodule "src/vendor"]\n\tpath = src/vendor\n\turl = ./vendor\n\tignore = all\n')
        after = staged_commit('b', 'docs/later.md', 'synthetic')
        paths = verified_push_paths(self.repo, self.pushed(verified, after), [verified])
        self.assertEqual(set(paths), {'src/vendor', 'docs/later.md'})
        self.assertEqual(plan(paths, event='push', verified=True)['groups'], list(ALL_GROUPS))

    @staticmethod
    def queued(head: str, ref: str = "refs/heads/master") -> dict[str, object]:
        """Return a merge-group event for the synthetic default branch."""
        return {
            "merge_group": {"head_sha": head, "base_ref": ref},
            "repository": {"default_branch": "master"},
        }

    def queue_topic(self, *, between: str) -> tuple[str, str, str]:
        """Merge a topic twice, before and after `between` reaches its target.

        Returns:
            The topic head, its pull request's test merge and the queued merge.
        """
        head = self.topic("src/topic.cs")
        self.git("checkout", "-q", "--detach", "master")
        self.merge_topic()
        test_merge = self.git("rev-parse", "HEAD").strip()
        self.git("checkout", "-q", "master")
        self.write(between, "synthetic change merged in between")
        self.commit()
        self.merge_topic()
        return head, test_merge, self.git("rev-parse", "HEAD").strip()

    def test_queued_merge_compares_with_the_last_verified_push(self) -> None:
        # Another queued change below this one is still unverified, so it counts.
        self.write("src/queued-first.cs", "synthetic")
        self.commit()
        self.topic("docs/topic.md")
        self.merge_topic()
        head = self.git("rev-parse", "HEAD").strip()
        paths = verified_push_paths(self.repo, self.queued(head), [self.base])
        self.assertEqual(paths, ["docs/topic.md", "src/queued-first.cs"])
        for payload in (
            self.queued(head, "refs/heads/feature"),
            self.queued(self.base),
            {"merge_group": {}, "repository": {"default_branch": "master"}},
        ):
            with self.subTest(payload=payload):
                self.assertIsNone(verified_push_paths(self.repo, payload, [self.base]))

    def test_queued_merge_is_compared_with_its_pull_request_test_merge(self) -> None:
        _, test_merge, queued = self.queue_topic(between="docs/between.md")
        groups = frozenset({"gas"})
        tested = compare_tested_merge(
            self.repo, self.queued(queued), [(test_merge, groups)]
        )
        self.assertEqual(tested, TestedMerge(["docs/between.md"], groups))

    def test_runtime_change_merged_in_between_is_reported(self) -> None:
        _, test_merge, queued = self.queue_topic(between="src/between.cs")
        tested = compare_tested_merge(
            self.repo, self.queued(queued), [(test_merge, frozenset(ALL_GROUPS))]
        )
        self.assertEqual(tested, TestedMerge(["src/between.cs"], frozenset(ALL_GROUPS)))

    def test_a_test_merge_missing_from_the_checkout_is_fetched(self) -> None:
        _, test_merge, queued = self.queue_topic(between="docs/between.md")
        with tempfile.TemporaryDirectory(prefix="openetrm-impact-") as temporary:
            clone = Path(temporary) / "clone"
            subprocess.run(
                ["git", "clone", "-q", self.repo.as_uri(), str(clone)], check=True
            )
            absent = subprocess.run(
                ["git", "cat-file", "-e", test_merge],
                cwd=clone,
                capture_output=True,
                check=False,
            )
            self.assertNotEqual(absent.returncode, 0)
            tested = compare_tested_merge(
                clone, self.queued(queued), [(test_merge, frozenset({"gas"}))]
            )
        self.assertEqual(tested, TestedMerge(["docs/between.md"], frozenset({"gas"})))

    def test_an_unanswered_fetch_is_limited_and_not_repeated(self) -> None:
        _, _, queued = self.queue_topic(between="docs/between.md")
        limits = []
        run_git = ci_impact._git

        def unanswered(
            root: Path, *arguments: str, timeout: float | None = None
        ) -> bytes:
            if arguments[0] == "fetch":
                limits.append(timeout)
                raise subprocess.TimeoutExpired("git", timeout or 0)
            return run_git(root, *arguments)

        candidates = [("e" * 40, frozenset({"gas"})), ("f" * 40, frozenset({"gas"}))]
        with mock.patch.object(ci_impact, "_git", unanswered):
            self.assertIsNone(
                compare_tested_merge(self.repo, self.queued(queued), candidates)
            )
        # The selection job is stopped after five minutes.
        self.assertEqual(limits, [20])

    def test_unusable_test_merges_are_passed_over(self) -> None:
        _, test_merge, queued = self.queue_topic(between="docs/between.md")
        groups = frozenset({"gas"})
        for candidates in ([], None, [("f" * 40, groups)], [("--all", groups)]):
            with self.subTest(candidates=candidates):
                self.assertIsNone(
                    compare_tested_merge(self.repo, self.queued(queued), candidates)
                )
        self.assertIsNotNone(
            compare_tested_merge(
                self.repo,
                self.queued(queued),
                [("f" * 40, groups), (test_merge, groups)],
            )
        )
        self.assertIsNone(
            compare_tested_merge(
                self.repo, self.queued(self.base), [(test_merge, groups)]
            )
        )

    def test_push_without_a_verified_ancestor_has_no_verified_paths(self):
        self.write('docs/one.md', 'synthetic')
        after = self.commit()
        for candidates in ([], [after], ['f' * 40], None):
            with self.subTest(candidates=candidates):
                self.assertIsNone(verified_push_paths(self.repo, self.pushed(self.base, after), candidates))

    def test_only_the_default_branch_head_that_is_checked_out_has_verified_paths(self):
        self.write('docs/one.md', 'synthetic')
        middle = self.commit()
        self.write('docs/two.md', 'synthetic')
        after = self.commit()
        candidates = [self.base]
        self.assertIsNone(verified_push_paths(self.repo, self.pushed(self.base, after, 'refs/heads/feature'), candidates))
        self.assertIsNone(verified_push_paths(self.repo, self.pushed(self.base, middle), candidates))
        payload = self.pushed(self.base, after)
        del payload['repository']
        self.assertIsNone(verified_push_paths(self.repo, payload, candidates))
        self.assertIsNone(verified_push_paths(self.repo, {}, candidates))

    def test_verified_ancestor_is_the_newest_candidate_in_the_pushed_history(self):
        self.write('src/runtime.cs', 'synthetic runtime')
        verified_runtime = self.commit()
        self.write('docs/later.md', 'synthetic')
        after = self.commit()
        paths = verified_push_paths(self.repo, self.pushed(verified_runtime, after), [verified_runtime, self.base])
        self.assertEqual(paths, ['docs/later.md'])

    def test_multicommit_push_and_unusual_filenames_are_complete(self) -> None:
        self.write("src/first.cs", "synthetic")
        self.commit()
        self.write("docs/a\nstrange name.md", "synthetic")
        after = self.commit()
        paths = changed_paths(self.repo, "push", {"before": self.base, "after": after})
        self.assertEqual(set(paths or ()), {"src/first.cs", "docs/a\nstrange name.md"})

    def test_unrelated_checkout_cannot_qualify_only_its_documentation(self):
        self.git('checkout', '-qb', 'topic')
        self.write('src/runtime.cs', 'synthetic topic runtime')
        head = self.commit()
        self.git('checkout', '-q', 'master')
        self.write('docs/unrelated.md', 'synthetic unrelated description')
        self.commit()
        paths = changed_paths(self.repo, 'pull_request', self.pull(self.base, head))
        self.assertIsNone(paths)

    def test_bad_missing_or_unavailable_revisions_fall_back_to_full(self):
        for revision in ('0' * 40, 'f' * 40, '--output=bad', '', None):
            with self.subTest(revision=revision):
                self.assertIsNone(changed_paths(self.repo, 'push',
                                               {'before': revision, 'after': self.base}))
        self.assertIsNone(changed_paths(self.repo, 'pull_request', {}))

    def test_web_source_runs_both_lifecycle_jobs_in_a_partial_matrix(self) -> None:
        head = self.topic("web/src/synthetic.ts")
        self.merge_topic()
        event = self.repo / "event.json"
        output = self.repo / "matrix"
        event.write_text(json.dumps(self.pull(self.base, head)))
        with (
            mock.patch.dict(
                os.environ,
                GITHUB_EVENT_NAME="pull_request",
                GITHUB_EVENT_PATH=str(event),
                GITHUB_OUTPUT=str(output),
            ),
            mock.patch("pathlib.Path.cwd", return_value=self.repo),
            contextlib.redirect_stdout(io.StringIO()),
        ):
            ci_impact.main()
        written = output.read_text()
        self.assertIn(
            expected_matrix(["repository", "frontend", "database", *GROUPS]), written
        )
        self.assertIn("full=false\n", written)

    def test_cli_emits_nonempty_matrix_and_release_admission(self) -> None:
        self.write("docs/only.md", "synthetic")
        after = self.commit()
        head = self.topic("docs/topic.md")
        self.merge_topic()
        event_file = self.repo / "event.json"
        for event, payload, groups, full in (
            ("push", {"before": self.base, "after": after}, list(ALL_GROUPS), "true"),
            ("push", self.pushed(self.base, after), list(ALL_GROUPS), "true"),
            ("pull_request", self.pull(after, head), ["repository"], "false"),
        ):
            with self.subTest(event=event):
                event_file.write_text(json.dumps(payload))
                output = self.repo / (event + "-output")
                result = subprocess.run(
                    [sys.executable, str(ROOT / "tools/ci_impact.py")],
                    cwd=self.repo,
                    text=True,
                    capture_output=True,
                    check=True,
                    env={
                        **{
                            key: value
                            for key, value in os.environ.items()
                            if key not in ("GH_TOKEN", "GITHUB_TOKEN")
                        },
                        "GITHUB_EVENT_NAME": event,
                        "GITHUB_EVENT_PATH": str(event_file),
                        "GITHUB_OUTPUT": str(output),
                    },
                )
                self.assertEqual(json.loads(result.stdout)["groups"], groups)
                self.assertIn(expected_matrix(groups), output.read_text())
                self.assertIn("full=" + full + "\n", output.read_text())
                # Without a token no verified push is known, so a push is never narrowed.
                self.assertIn("publish=" + full + "\n", output.read_text())

    def test_cli_narrows_a_documentation_push_after_a_verified_push(self) -> None:
        self.write("docs/only.md", "synthetic")
        after = self.commit()
        event_file = self.repo / "event.json"
        event_file.write_text(json.dumps(self.pushed(self.base, after)))
        output = self.repo / "output"
        environment = {
            "GITHUB_EVENT_NAME": "push",
            "GITHUB_EVENT_PATH": str(event_file),
            "GITHUB_OUTPUT": str(output),
        }
        for candidates, groups, full, publish in (
            ([self.base], ["repository"], "false", "true"),
            ([], list(ALL_GROUPS), "true", "true"),
        ):
            with self.subTest(candidates=candidates):
                output.write_text("")
                with (
                    mock.patch.dict(os.environ, environment),
                    mock.patch.object(
                        ci_impact, "successful_master_pushes", return_value=candidates
                    ),
                    mock.patch("pathlib.Path.cwd", return_value=self.repo),
                    contextlib.redirect_stdout(io.StringIO()),
                ):
                    ci_impact.main()
                written = output.read_text()
                self.assertIn(expected_matrix(groups), written)
                self.assertIn("full=" + full + "\n", written)
                self.assertIn("publish=" + publish + "\n", written)

    def test_cli_skips_a_push_whose_commit_the_merge_queue_verified(self):
        self.write('src/queued.cs', 'synthetic queued commit')
        after = self.commit()
        event_file = self.repo / 'event.json'
        event_file.write_text(json.dumps(self.pushed(self.base, after)))
        output = self.repo / 'output'
        environment = {'GITHUB_EVENT_NAME': 'push', 'GITHUB_EVENT_PATH': str(event_file), 'GITHUB_OUTPUT': str(output)}
        output.write_text('')
        with mock.patch.dict(os.environ, environment), \
                mock.patch.object(ci_impact, 'successful_master_pushes', return_value=[]), \
                mock.patch.object(ci_impact, 'successful_merge_group_commits', return_value=[after]), \
                mock.patch('pathlib.Path.cwd', return_value=self.repo), \
                contextlib.redirect_stdout(io.StringIO()):
            ci_impact.main()
        written = output.read_text()
        self.assertIn('groups=[]\n', written)
        self.assertIn('full=false\n', written)
        self.assertIn('publish=true\n', written)
        self.assertIn('queue_verified=true\n', written)


class VerifiedPushSourceTests(unittest.TestCase):
    ENVIRONMENT = {'GH_TOKEN': 'synthetic-token', 'GITHUB_REPOSITORY': 'example/openetrm',
                   'GITHUB_API_URL': 'https://api.example.invalid'}

    @staticmethod
    def run_record(sha, **changes):
        return {'event': 'push', 'head_branch': 'master', 'head_sha': sha, 'status': 'completed',
                'conclusion': 'success', 'path': '.github/workflows/ci.yml',
                'repository': {'full_name': 'example/openetrm'}, **changes}

    def fetch(self, body, environment=None):
        requests = []
        def opener(request, timeout):
            requests.append((request, timeout))
            return io.BytesIO(body if isinstance(body, bytes) else json.dumps(body).encode())
        result = successful_master_pushes('master', environ=self.ENVIRONMENT if environment is None else environment,
                                          opener=opener)
        return result, requests

    def test_lists_only_successful_default_branch_pushes_of_this_workflow_in_order(self):
        runs = [self.run_record('a' * 40), self.run_record('b' * 40, event='workflow_dispatch'),
                self.run_record('c' * 40, head_branch='feature'), self.run_record('d' * 40, conclusion='failure'),
                self.run_record('e' * 40, status='in_progress'), self.run_record('f' * 40, path='.github/workflows/other.yml'),
                self.run_record('1' * 40, repository={'full_name': 'someone/else'}), self.run_record('2' * 40)]
        result, requests = self.fetch({'workflow_runs': runs})
        self.assertEqual(result, ['a' * 40, '2' * 40])
        request, timeout = requests[0]
        self.assertTrue(request.full_url.startswith(
            'https://api.example.invalid/repos/example/openetrm/actions/workflows/ci.yml/runs?'))
        for part in ('branch=master', 'event=push', 'status=success'):
            self.assertIn(part, request.full_url)
        self.assertEqual(request.get_header('Authorization'), 'Bearer synthetic-token')
        self.assertLessEqual(timeout, 30)

    def test_no_token_asks_nothing_and_knows_no_verified_push(self):
        result, requests = self.fetch({'workflow_runs': [self.run_record('a' * 40)]},
                                      environment={'GITHUB_REPOSITORY': 'example/openetrm'})
        self.assertEqual((result, requests), ([], []))

    def test_lists_only_successful_merge_group_commits(self):
        requests = []

        def opener(request, timeout):
            requests.append((request, timeout))
            return io.BytesIO(
                json.dumps(
                    {
                        "workflow_runs": [
                            self.run_record("a" * 40, event="merge_group"),
                            self.run_record("b" * 40, event="push"),
                            self.run_record(
                                "c" * 40, event="merge_group", conclusion="failure"
                            ),
                            self.run_record(
                                "d" * 40,
                                event="merge_group",
                                repository={"full_name": "someone/else"},
                            ),
                        ]
                    }
                ).encode()
            )

        result = successful_merge_group_commits(environ=self.ENVIRONMENT, opener=opener)
        self.assertEqual(result, ["a" * 40])
        request, timeout = requests[0]
        self.assertIn("event=merge_group", request.full_url)
        self.assertIn("status=success", request.full_url)
        self.assertLessEqual(timeout, 30)

    HEAD = "a" * 40
    MERGE = "b" * 40

    def pull_run(self, **changes: object) -> dict[str, object]:
        """Return a successful pull request run of the synthetic head."""
        return self.run_record(
            self.HEAD,
            **{
                "id": 7,
                "event": "pull_request",
                "head_branch": "topic",
                "display_title": "Synthetic change",
                "head_repository": {"full_name": "example/openetrm"},
                **changes,
            },
        )

    @staticmethod
    def jobs(
        groups: list[str],
        *,
        selection: str = "Select impacted checks for " + MERGE,
        also: str = "Stock database and browser checks",
        skipped: str = "",
        **changes: object,
    ) -> dict[str, object]:
        """Return the job listing of a run whose matrix jobs passed but `skipped`."""
        names = [
            selection,
            *(f"Synthetic verification ({group})" for group in groups),
            also,
        ]
        jobs = [
            {
                "name": name,
                "status": "completed",
                "conclusion": "skipped" if f"({skipped})" in name else "success",
            }
            for name in names
        ]
        return {"total_count": len(jobs), "jobs": jobs, **changes}

    def read_merges(
        self, run: dict[str, object], jobs: dict[str, object]
    ) -> tuple[list[tuple[str, frozenset[str]]], list[str]]:
        """Read test merges from a synthetic run listing and job listing."""
        urls = []

        def opener(request: urllib.request.Request, timeout: float) -> io.BytesIO:
            self.assertLessEqual(timeout, 30)
            urls.append(request.full_url)
            answer = jobs if "/jobs?" in request.full_url else {"workflow_runs": [run]}
            return io.BytesIO(json.dumps(answer).encode())

        found = successful_test_merges(
            self.HEAD, environ=self.ENVIRONMENT, opener=opener
        )
        return found, urls

    def test_lists_the_groups_a_pull_request_passed_and_the_merge_it_tested(
        self,
    ) -> None:
        every_job = ci_impact.matrix_groups(ALL_GROUPS)
        found, urls = self.read_merges(self.pull_run(), self.jobs(every_job))
        self.assertEqual(found, [(self.MERGE, frozenset(ALL_GROUPS))])
        for part in ("event=pull_request", "status=success", "head_sha=" + self.HEAD):
            self.assertIn(part, urls[0])
        self.assertIn("/actions/runs/7/jobs?", urls[1])
        self.assertIn("filter=latest", urls[1])

    def test_a_group_counts_only_when_each_of_its_jobs_passed(self) -> None:
        found, _ = self.read_merges(
            self.pull_run(), self.jobs(["gas", "lifecycle-actions", "unknown"])
        )
        self.assertEqual(found, [(self.MERGE, frozenset({"gas"}))])
        listing = self.jobs(["gas", "risk"], skipped="gas")
        found, _ = self.read_merges(self.pull_run(), listing)
        self.assertEqual(found, [(self.MERGE, frozenset({"risk"}))])
        # Two jobs of one name do not say which of them the gate relied on.
        found, _ = self.read_merges(self.pull_run(), self.jobs(["gas", "risk", "risk"]))
        self.assertEqual(found, [(self.MERGE, frozenset({"gas"}))])

    def test_only_the_workflow_can_name_the_tested_merge(self) -> None:
        # A run of a workflow older than this rule names no merge in its jobs, and
        # its title is whatever the pull request's author wrote.
        forged = f"Synthetic change (merge {self.MERGE})"
        for title in (forged, f"Select impacted checks for {self.MERGE}"):
            with self.subTest(title=title):
                found, _ = self.read_merges(
                    self.pull_run(display_title=title),
                    self.jobs(["gas"], selection="Select impacted checks"),
                )
                self.assertEqual(found, [])
        for selection in (
            f"Select impacted checks for {self.MERGE[:39]}",
            f"Select impacted checks for {self.MERGE} more",
            f"Select impacted checks for {self.MERGE}\n",
            f"Other checks for {self.MERGE}",
        ):
            with self.subTest(selection=selection):
                listing = self.jobs(["gas"], selection=selection)
                self.assertEqual(self.read_merges(self.pull_run(), listing)[0], [])
        # Two names do not say which merge the groups ran on.
        listing = self.jobs(["gas"], also="Select impacted checks for " + "c" * 40)
        self.assertEqual(self.read_merges(self.pull_run(), listing)[0], [])

    def test_other_runs_and_incomplete_job_listings_name_no_test_merge(self) -> None:
        for changes in (
            {"event": "push"},
            {"head_sha": "d" * 40},
            {"conclusion": "failure"},
            {"status": "in_progress"},
            {"path": ".github/workflows/other.yml"},
            {"repository": {"full_name": "someone/else"}},
            {"head_repository": {"full_name": "someone/fork"}},
            {"head_repository": None},
            {"id": "7/../8"},
        ):
            with self.subTest(changes=changes):
                found, _ = self.read_merges(
                    self.pull_run(**changes), self.jobs(["gas"])
                )
                self.assertEqual(found, [])
        for listing in (self.jobs(["gas"], total_count=101), {}, {"jobs": None}):
            with self.subTest(listing=listing):
                self.assertEqual(self.read_merges(self.pull_run(), listing)[0], [])

    def test_no_token_or_head_asks_for_no_test_merge(self) -> None:
        def unused(request: urllib.request.Request, timeout: float) -> io.BytesIO:
            self.fail(f"Asked for {request.full_url} within {timeout}")

        for head, environ in (
            (self.HEAD, {"GITHUB_REPOSITORY": "example/openetrm"}),
            ("master", self.ENVIRONMENT),
            (None, self.ENVIRONMENT),
        ):
            with self.subTest(head=head):
                self.assertEqual(
                    successful_test_merges(head, environ=environ, opener=unused), []
                )

    def test_the_workflow_names_its_jobs_as_the_selection_reads_them(self) -> None:
        workflow = (ROOT / ".github/workflows/ci.yml").read_text()
        impact, verification = workflow.split("  impact:\n", 1)[1].split(
            "  verification:\n", 1
        )
        name = re.search(r"^    name: (.+)$", impact, re.MULTILINE)
        if name is None:
            self.fail("The selection job has no name")
        self.assertIn("${{ github.sha }}", name.group(1))
        listing = self.jobs(
            ["gas"], selection=name.group(1).replace("${{ github.sha }}", self.MERGE)
        )
        found, _ = self.read_merges(self.pull_run(), listing)
        self.assertEqual(found, [(self.MERGE, frozenset({"gas"}))])
        self.assertIn(
            "    name: Synthetic verification (${{ matrix.group }})\n", verification
        )

    def test_unreadable_or_unexpected_answers_know_no_verified_push(self):
        for body in (b'not json', {}, {'workflow_runs': 'nothing'}, {'workflow_runs': [None, 7, {}]}, []):
            with self.subTest(body=body):
                self.assertEqual(self.fetch(body)[0], [])
        for failure in (OSError('synthetic network failure'), http.client.IncompleteRead(b''),
                        http.client.BadStatusLine('synthetic'), RecursionError(), AttributeError()):
            with self.subTest(failure=type(failure).__name__):
                def failing(request, timeout, failure=failure):
                    raise failure
                self.assertEqual(successful_master_pushes('master', environ=self.ENVIRONMENT, opener=failing), [])
        def unused(request, timeout):
            self.fail('Asked for an unsupported branch name')
        for name in ('feature/x', 'master&event=x', '', None, 7, ['master']):
            with self.subTest(name=name):
                self.assertEqual(successful_master_pushes(name, environ=self.ENVIRONMENT, opener=unused), [])


class LoopbackApiTests(DisposableRepository):
    """The real request code against a local stand-in for the runs listing."""

    def serve(self, respond):
        seen = []
        class Handler(http.server.BaseHTTPRequestHandler):
            def do_GET(handler):
                seen.append((handler.path, handler.headers.get('Authorization')))
                respond(handler)
            def log_message(handler, *args):
                pass
        server = http.server.ThreadingHTTPServer(('127.0.0.1', 0), Handler)
        threading.Thread(target=server.serve_forever, daemon=True).start()
        self.addCleanup(server.server_close)
        self.addCleanup(server.shutdown)
        return 'http://127.0.0.1:%d' % server.server_address[1], seen

    @staticmethod
    def answer(body, declared=None):
        def respond(handler):
            handler.send_response(200)
            handler.send_header('Content-Type', 'application/json')
            handler.send_header('Content-Length', str(len(body) if declared is None else declared))
            handler.end_headers()
            handler.wfile.write(body)
        return respond

    def runs(self, *commits):
        return json.dumps({'workflow_runs': [VerifiedPushSourceTests.run_record(commit) for commit in commits]}).encode()

    def environment(self, api):
        return {'GH_TOKEN': 'synthetic-token', 'GITHUB_REPOSITORY': 'example/openetrm', 'GITHUB_API_URL': api}

    def cli(self, api, payload):
        event_file, output = self.repo / 'event.json', self.repo / 'output'
        event_file.write_text(json.dumps(payload))
        output.write_text('')
        result = subprocess.run([sys.executable, str(ROOT / 'tools/ci_impact.py')], cwd=self.repo, text=True,
                                capture_output=True,
                                env={**os.environ, **self.environment(api), 'GITHUB_EVENT_NAME': 'push',
                                     'GITHUB_EVENT_PATH': str(event_file), 'GITHUB_OUTPUT': str(output)})
        return result, output.read_text()

    def test_documentation_push_is_narrowed_through_the_listing(self):
        self.write('docs/only.md', 'synthetic')
        after = self.commit()
        api, seen = self.serve(self.answer(self.runs(self.base)))
        result, written = self.cli(api, self.pushed(self.base, after))
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertIn('groups=["repository"]\n', written)
        self.assertIn('full=false\n', written)
        self.assertIn('publish=true\n', written)
        self.assertEqual(seen[0][1], 'Bearer synthetic-token')

    def test_cut_short_or_malformed_answers_select_everything_and_do_not_fail_the_job(
        self,
    ) -> None:
        self.write("docs/only.md", "synthetic")
        after = self.commit()
        body = self.runs(self.base)

        def garbage(handler: http.server.BaseHTTPRequestHandler) -> None:
            handler.wfile.write(b"synthetic garbage\r\n\r\n")

        for name, respond in (
            ("cut short", self.answer(body[:19], declared=5000)),
            ("not http", garbage),
            ("not json", self.answer(b"<html>synthetic</html>")),
            ("server error", lambda handler: handler.send_error(500)),
        ):
            with self.subTest(answer=name):
                api, _ = self.serve(respond)
                result, written = self.cli(api, self.pushed(self.base, after))
                self.assertEqual(result.returncode, 0, result.stderr)
                self.assertIn(expected_matrix(list(ALL_GROUPS)), written)
                self.assertIn("publish=true\n", written)

    def queue_cli(
        self, *, between: str, topic: str, passed: list[str], forged: bool = False
    ) -> tuple[list[str], list[str]]:
        """Run the selection for a queued merge against a stand-in for the API.

        `forged` stands for a run of an older workflow, whose jobs name no merge,
        with a title written to look as if it had tested the queued one.

        Returns:
            The selected matrix jobs and the requested paths.
        """
        head = self.topic(topic)
        self.git("checkout", "-q", "--detach", "master")
        self.merge_topic()
        test_merge = self.git("rev-parse", "HEAD").strip()
        self.git("checkout", "-q", "master")
        self.write(between, "synthetic change merged in between")
        verified = self.commit()
        self.merge_topic()
        queued = self.git("rev-parse", "HEAD").strip()
        pull_run = VerifiedPushSourceTests.run_record(
            head,
            id=7,
            event="pull_request",
            display_title=f"Synthetic change (merge {queued if forged else test_merge})",
            head_repository={"full_name": "example/openetrm"},
        )
        selection = "Select impacted checks"
        if not forged:
            selection += " for " + test_merge

        def respond(handler: http.server.BaseHTTPRequestHandler) -> None:
            if "/jobs?" in handler.path:
                listing = VerifiedPushSourceTests.jobs(passed, selection=selection)
                body = json.dumps(listing).encode()
            elif "event=pull_request" in handler.path:
                body = json.dumps({"workflow_runs": [pull_run]}).encode()
            else:
                body = self.runs(verified)
            self.answer(body)(handler)

        api, seen = self.serve(respond)
        event_file, output = self.repo / "event.json", self.repo / "output"
        event_file.write_text(json.dumps(GitChangesTests.queued(queued)))
        result = subprocess.run(
            [sys.executable, str(ROOT / "tools/ci_impact.py")],
            cwd=self.repo,
            text=True,
            capture_output=True,
            check=False,
            env={
                **os.environ,
                **self.environment(api),
                "GITHUB_EVENT_NAME": "merge_group",
                "GITHUB_EVENT_PATH": str(event_file),
                "GITHUB_OUTPUT": str(output),
            },
        )
        self.assertEqual(result.returncode, 0, result.stderr)
        written = dict(line.split("=", 1) for line in output.read_text().splitlines())
        self.assertEqual(written["queue_verified"], "false")
        return json.loads(written["groups"]), [path for path, _ in seen]

    def test_queued_documentation_is_narrowed_without_asking_for_its_pull_request(
        self,
    ) -> None:
        groups, seen = self.queue_cli(
            between="src/between.cs", topic="docs/topic.md", passed=[]
        )
        self.assertEqual(groups, ["repository"])
        self.assertEqual(len(seen), 1)

    def test_queued_runtime_change_reuses_its_pull_request_run(self) -> None:
        every_job = ci_impact.matrix_groups(ALL_GROUPS)
        groups, _ = self.queue_cli(
            between="docs/between.md", topic="src/topic.cs", passed=every_job
        )
        self.assertEqual(groups, ["repository"])

    def test_a_title_cannot_claim_the_queued_merge_was_tested(self) -> None:
        every_job = ci_impact.matrix_groups(ALL_GROUPS)
        groups, _ = self.queue_cli(
            between="src/between.cs",
            topic="src/topic.cs",
            passed=every_job,
            forged=True,
        )
        self.assertEqual(groups, every_job)

    def test_queued_runtime_change_behind_another_runs_everything(self) -> None:
        every_job = ci_impact.matrix_groups(ALL_GROUPS)
        groups, _ = self.queue_cli(
            between="src/between.cs", topic="src/topic.cs", passed=every_job
        )
        self.assertEqual(groups, every_job)

    def test_a_redirect_is_refused_and_the_token_goes_nowhere_else(self):
        elsewhere, received = self.serve(self.answer(self.runs(self.base)))
        def redirect(handler):
            handler.send_response(302)
            handler.send_header('Location', elsewhere + '/elsewhere')
            handler.send_header('Content-Length', '0')
            handler.end_headers()
        api, _ = self.serve(redirect)
        self.assertEqual(successful_master_pushes('master', environ=self.environment(api)), [])
        self.assertEqual(received, [])

if __name__ == '__main__':
    unittest.main()
