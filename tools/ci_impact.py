#!/usr/bin/env python3
"""Select conservative CI groups from the complete local Git diff."""
import json
import os
import re
import subprocess
import urllib.parse
import urllib.request
from collections.abc import Callable, Mapping, Sequence
from contextlib import suppress
from pathlib import Path, PurePosixPath
from typing import Any, NamedTuple

from check_all import ALL_GROUPS, GROUPS, matrix_groups

# Only independently invoked browser scenarios are narrowed. Shared helpers and
# new scenarios deliberately take the full gate until their consumers are known.
BROWSER_GROUPS = {
    'ai-settings.mjs': ('assistant',),
    'agent-settings.mjs': ('assistant',),
    'usage-settings.mjs': ('assistant',),
    'assistant-panel.mjs': ('assistant',),
    'swaps.mjs': ('frontend', 'standard', 'trading'),
    'swap-observations.mjs': ('trading',),
    'factor-swaps.mjs': ('trading',),
    'demo-instruments.mjs': ('trading',),
    'position-popout.mjs': ('trading',),
    'scheduled-authoring.mjs': ('settlement',),
    'scheduled-swaps.mjs': ('settlement',),
    'swap-settlement.mjs': ('settlement',),
    'swap-netting.mjs': ('settlement',),
    'ppa.mjs': ('ppa',),
    'pilot-close.mjs': ('portfolio',),
    'valuation-status.mjs': ('portfolio',),
    'risk.mjs': ('frontend', 'standard', 'risk'),
    'risk-closes.mjs': ('risk',),
    'jobs.mjs': ('workspace',),
}
# API and MarketData check projects also export fixtures and execute database
# modes. Until those relationships are narrower, their edits require every group.
MANAGED_CHECKS = frozenset(('OpenEtrm.Rates.Checks', 'OpenEtrm.Shared.Checks'))
ROOT_DOCUMENTS = frozenset(('README.md', 'CONTRIBUTING.md', 'CLA.md', 'SECURITY.md'))
WORKFLOW = 'ci.yml'
# Enough recent master runs to pass over cancelled and failed pushes. When none
# of them is in the pushed history, the push takes the full gate.
VERIFIED_PUSH_CANDIDATES = 30
VERIFIED_QUEUE_CANDIDATES = 30
# Runs of one pull request head. Later ones follow a reopening or a new target.
TESTED_MERGE_CANDIDATES = 3
# The workflow's name for the selection job, with the commit that its run tested.
SELECTION_JOB = r"Select impacted checks for ([0-9a-f]{40})"
# These decide which checks run and what a passed run is taken to mean.
GATE_DEFINITIONS = frozenset(("tools/ci_impact.py", "tools/check_all.py"))


def consumers(path):
    parts = PurePosixPath(path).parts
    if path in ROOT_DOCUMENTS or (path.startswith('docs/') and path.endswith('.md')):
        return ('repository',)
    if path.startswith('site/'):
        return ('repository',)
    if path.startswith('specs/settlement/'):
        # The PPA settlement previews import this reference model as their oracle.
        return ('repository', 'ppa')
    if len(parts) == 2 and parts[0] == 'tests' and parts[1].startswith('test_') and path.endswith('.py'):
        return ('repository',)
    if path.startswith('web/tests/'):
        return ('frontend',)
    if len(parts) >= 3 and parts[0] == 'tests' and parts[1] in MANAGED_CHECKS:
        return ('managed',)
    if len(parts) == 3 and parts[:2] == ('tests', 'browser') and parts[2] in BROWSER_GROUPS:
        return BROWSER_GROUPS[parts[2]]
    if path.startswith('web/src/'):
        # The shared shell and bundles serve every preview, including the owned
        # database integration consumers. Managed unit tests do
        # not consume presentation source.
        return ('repository', 'frontend', 'database', *GROUPS)
    return ALL_GROUPS


def release_neutral(path):
    """Whether a master push may change `path` without a new complete gate.

    Stated here, apart from `consumers`, so that mapping another path to the
    repository checks for pull requests cannot also exempt it from the gate
    that precedes publication. No release input is under these paths."""
    parts = PurePosixPath(path).parts
    return consumers(path) == ('repository',) and (
        path in ROOT_DOCUMENTS or (path.startswith('docs/') and path.endswith('.md'))
        or path.startswith('site/')
        or (len(parts) == 2 and parts[0] == 'tests' and parts[1].startswith('test_') and path.endswith('.py')))


def defines_gate(path: str) -> bool:
    """Whether `path` decides which checks run or how a passed run is read."""
    return path.startswith(".github/") or path in GATE_DEFINITIONS


class TestedMerge(NamedTuple):
    """What a pull request's own run says about the queued merge.

    Attributes:
        paths: Every path that differs between the merge it tested and the queued one.
        groups: The verification groups that passed on the merge it tested.
    """

    paths: list[str]
    groups: frozenset[str]


def plan(
    paths: Sequence[str] | None,
    *,
    event: str,
    verified: bool = False,
    queue_verified: bool = False,
    tested: TestedMerge | None = None,
) -> dict[str, Any]:
    """Select the groups an event must run and whether its head may be published.

    Args:
        paths: The changed paths, or None when they are unknown.
        event: The GitHub event name.
        verified: `paths` are every change since the last successfully verified
            master push, as `verified_push_paths` returns them.
        queue_verified: The merge queue already passed this exact commit.
        tested: The queued merge's own pull request run, when one is known.

    Returns:
        The selected groups, the full-gate and publication indicators, the
        reason, and whether the merge queue's result stands for this push.
    """
    selected = {"repository"}
    reason = "Selected the union of declared path consumers."
    queue_push = event == "push" and queue_verified
    documentation = (
        not queue_push
        and event in ("push", "merge_group")
        and verified
        and bool(paths)
        and all(release_neutral(path) for path in paths)
    )
    # The queued merge has the runtime inputs its pull request tested, so what
    # passed there stands. A change to the gate cannot vouch for itself.
    reused = (
        event == "merge_group"
        and verified
        and bool(paths)
        and not any(defines_gate(path) for path in paths)
        and tested is not None
        and all(release_neutral(path) for path in tested.paths)
    )
    if queue_push:
        selected.clear()
        reason = (
            "The merge queue already passed this commit, so it needs no master rerun."
        )
    elif documentation:
        # The runtime inputs are those of that verified push, so its gate stands
        # for them and this head may be published.
        reason = "Every change since the last verified master push is documentation the release does not read."
    elif reused:
        selected.update(group for group in ALL_GROUPS if group not in tested.groups)
        reason = "The pull request passed the other groups on this merge, documentation aside."
    elif event != "pull_request" or not paths:
        selected.update(ALL_GROUPS)
        reason = "Master pushes, queued merges, manual/unknown events and unavailable/empty diffs require the full gate."
    else:
        for path in paths:
            selected.update(consumers(path))
    groups = [group for group in ALL_GROUPS if group in selected]
    full = groups == list(ALL_GROUPS)
    return {
        "groups": groups,
        "full": full,
        "publish": full or queue_push or (event == "push" and documentation),
        "reason": reason,
        "queue_verified": queue_push,
    }


def _git(root: Path, *arguments: str, timeout: float | None = None) -> bytes:
    return subprocess.check_output(
        ["git", *arguments], cwd=root, stderr=subprocess.PIPE, timeout=timeout
    )


def _revision(root, value):
    if not isinstance(value, str) or not re.fullmatch(r'[0-9a-f]{40}', value) or value == '0' * 40:
        raise ValueError('Missing commit identity')
    _git(root, 'cat-file', '-e', value + '^{commit}')
    return value


def _names(root, before, after):
    # A submodule pointer is a change whatever its configured `ignore` says.
    raw = _git(root, 'diff', '--no-ext-diff', '--no-renames', '--ignore-submodules=none', '--name-only', '-z',
               before, after, '--')
    return [os.fsdecode(path) for path in raw.split(b'\0') if path]


class _NoRedirect(urllib.request.HTTPRedirectHandler):
    def redirect_request(self, *arguments, **options):
        return None


def _open(request, timeout):
    # The token is for this one listing. A redirect is an answer that cannot be
    # read, and the token is never sent on to another address.
    return urllib.request.build_opener(_NoRedirect).open(request, timeout=timeout)


def _api(
    path: str,
    query: Mapping[str, object],
    environ: Mapping[str, str],
    opener: Callable[..., Any],
) -> Any:
    """Read one answer about this repository's workflow runs.

    Raises:
        ValueError: There is no token or repository to ask with.
    """
    token = environ.get("GH_TOKEN") or environ.get("GITHUB_TOKEN")
    repository = environ.get("GITHUB_REPOSITORY", "")
    if not token or not re.fullmatch(r"[\w.-]+/[\w.-]+", repository):
        raise ValueError("No token or repository to ask with")
    base = environ.get("GITHUB_API_URL", "https://api.github.com")
    request = urllib.request.Request(
        f"{base}/repos/{repository}/actions/{path}?{urllib.parse.urlencode(query)}",
        headers={
            "Authorization": "Bearer " + token,
            "Accept": "application/vnd.github+json",
        },
    )
    with opener(request, timeout=20) as response:
        return json.loads(response.read())


def _successful_runs(
    event: str,
    query: Mapping[str, object],
    environ: Mapping[str, str],
    opener: Callable[..., Any],
) -> list[dict[str, Any]]:
    """List this workflow's successful runs for `event`, newest first as listed."""
    runs = _api(
        f"workflows/{WORKFLOW}/runs",
        {"event": event, "status": "success", **query},
        environ,
        opener,
    )["workflow_runs"]
    return [
        run
        for run in runs
        if isinstance(run, dict)
        and run.get("event") == event
        and run.get("status") == "completed"
        and run.get("conclusion") == "success"
        and run.get("path") == ".github/workflows/" + WORKFLOW
        and (run.get("repository") or {}).get("full_name")
        == environ.get("GITHUB_REPOSITORY")
        and isinstance(run.get("head_sha"), str)
    ]


def successful_master_pushes(
    branch: str,
    *,
    environ: Mapping[str, str] = os.environ,
    opener: Callable[..., Any] = _open,
) -> list[str]:
    """Head commits of this workflow's successful pushes to `branch`, as listed.

    Each such run completed the gate its own selection required. Whatever goes
    wrong here names no commit, which leaves the caller on the full gate; it must
    never fail the job that the required check depends on.
    """
    with suppress(Exception):
        if re.fullmatch(r"[\w.-]+", branch):
            query = {"branch": branch, "per_page": VERIFIED_PUSH_CANDIDATES}
            runs = _successful_runs("push", query, environ, opener)
            return [run["head_sha"] for run in runs if run.get("head_branch") == branch]
    return []


def successful_merge_group_commits(
    *, environ: Mapping[str, str] = os.environ, opener: Callable[..., Any] = _open
) -> list[str]:
    """Head commits of successful merge-group runs of this workflow.

    A matching master push is the merge result the merge queue already verified,
    so it must not repeat the gate that the queued merge's selection required. An
    unreadable listing or any ambiguity names no commit and leaves the push on
    the full gate.
    """
    with suppress(Exception):
        query = {"per_page": VERIFIED_QUEUE_CANDIDATES}
        runs = _successful_runs("merge_group", query, environ, opener)
        return [run["head_sha"] for run in runs]
    return []


def _tested_merge_and_groups(
    run: int, environ: Mapping[str, str], opener: Callable[..., Any]
) -> tuple[str, frozenset[str]]:
    """Return the merge `run` tested and the groups whose every job succeeded.

    Raises:
        ValueError: The listing is incomplete or does not name one tested merge.
    """
    answer = _api(
        f"runs/{run}/jobs", {"filter": "latest", "per_page": 100}, environ, opener
    )
    jobs = answer["jobs"]
    if answer["total_count"] != len(jobs):
        raise ValueError("Incomplete job listing")
    conclusions: dict[str, list[object]] = {}
    for job in jobs:
        conclusions.setdefault(job["name"], []).append(job["conclusion"])
    names = (re.fullmatch(SELECTION_JOB, name) for name in conclusions)
    (merge,) = (name.group(1) for name in names if name)
    return merge, frozenset(
        group
        for group in ALL_GROUPS
        if all(
            conclusions.get(f"Synthetic verification ({job})") == ["success"]
            for job in matrix_groups([group])
        )
    )


def successful_test_merges(
    head: str | None,
    *,
    environ: Mapping[str, str] = os.environ,
    opener: Callable[..., Any] = _open,
) -> list[tuple[str, frozenset[str]]]:
    """Test merges of a pull request head and the groups that passed on each.

    A run's `head_sha` is the pull request's head, not the merge it checked out,
    so the workflow names its selection job after that merge. The run's title is
    never evidence: under a workflow without that name, a pull request's author
    could write it. A pull request from another repository is not reused, since
    its author controls what its earlier runs cached. Whatever goes wrong names
    no merge, which leaves the queued merge on the full gate.
    """
    if head is None or not re.fullmatch(r"[0-9a-f]{40}", head):
        return []
    with suppress(Exception):
        query = {"head_sha": head, "per_page": TESTED_MERGE_CANDIDATES}
        return [
            _tested_merge_and_groups(run["id"], environ, opener)
            for run in _successful_runs("pull_request", query, environ, opener)
            if run["head_sha"] == head
            and isinstance(run["id"], int)
            and (run["head_repository"] or {}).get("full_name")
            == environ.get("GITHUB_REPOSITORY")
        ]
    return []


def _default_branch_head(root: Path, payload: Mapping[str, Any]) -> str:
    """Return the checked-out commit that is, or is queued to be, the default branch.

    Raises:
        ValueError: The event is for another branch or another commit is checked out.
    """
    if group := payload.get("merge_group"):
        ref, head = group["base_ref"], group["head_sha"]
    else:
        ref, head = payload["ref"], payload["after"]
    if ref != "refs/heads/" + payload["repository"]["default_branch"]:
        raise ValueError("Not the default branch")
    if _git(root, "rev-parse", "HEAD").decode("ascii").strip() != _revision(root, head):
        raise ValueError("Checkout is not the reported head")
    return head


def verified_push_paths(
    root: Path, payload: Mapping[str, Any], candidates: Sequence[str] | None
) -> list[str] | None:
    """Every path changed since the last verified push to the default branch.

    `candidates` are verified head commits as listed. The comparison starts at
    the first of them that is a strict ancestor of the pushed or queued head, so
    a cancelled or failed push between them, or another queued change below this
    one, stays in the comparison. An older ancestor listed first only widens it.
    None means no verified ancestor is known.
    """
    try:
        head = _default_branch_head(root, payload)
        for candidate in candidates or ():
            try:
                if _revision(root, candidate) != head:
                    _git(root, "merge-base", "--is-ancestor", candidate, head)
                    return _names(root, candidate, head)
            except (ValueError, subprocess.CalledProcessError):
                continue
        return None
    except (KeyError, TypeError, ValueError, OSError, subprocess.CalledProcessError):
        return None


def queued_pull_request_head(root: Path, payload: Mapping[str, Any]) -> str | None:
    """Return the pull request head that the checked-out queued merge brings in."""
    try:
        head = _default_branch_head(root, payload)
        parents = _git(root, "rev-list", "--parents", "-n", "1", head)
        _, _, topic = parents.decode("ascii").split()
        return topic
    except (KeyError, TypeError, ValueError, OSError, subprocess.CalledProcessError):
        return None


def _fetched_revision(root: Path, commit: str) -> str:
    """Return `commit`, fetching it by its identity when the checkout lacks it."""
    try:
        return _revision(root, commit)
    except subprocess.CalledProcessError:
        # The job is stopped after five minutes, which the few fetches and API
        # reads together must not reach.
        fetch = ("fetch", "--quiet", "--no-tags", "origin", commit)
        _git(root, *fetch, timeout=20)
        return _revision(root, commit)


def compare_tested_merge(
    root: Path,
    payload: Mapping[str, Any],
    candidates: Sequence[tuple[str, frozenset[str]]] | None,
) -> TestedMerge | None:
    """Compare the queued merge with the first readable test merge.

    `candidates` are as `successful_test_merges` lists them. None means no test
    merge can be read. A test merge is on no branch, so a checkout lacks it.
    """
    try:
        head = _default_branch_head(root, payload)
        for commit, groups in candidates or ():
            try:
                merge = _fetched_revision(root, commit)
                return TestedMerge(_names(root, merge, head), groups)
            except (ValueError, subprocess.CalledProcessError):
                continue
        return None
    except (KeyError, TypeError, ValueError, OSError, subprocess.SubprocessError):
        return None


def changed_paths(
    root: Path, event: str, payload: Mapping[str, Any], *, any_base: bool = False
) -> list[str] | None:
    """Return the paths a push or pull request changes, or None when unknown.

    Args:
        root: The checkout holding the tested revision.
        event: The GitHub event name.
        payload: The GitHub event payload.
        any_base: Compare a pull request to any target branch. Leave it off for
            the CI selection, whose result must be the complete gate.

    Returns:
        The changed repository paths, or None when they cannot be determined.
    """

    def git(*arguments: str) -> bytes:
        return _git(root, *arguments)

    def revision(value: str) -> str:
        return _revision(root, value)

    try:
        if event == "pull_request":
            request = payload["pull_request"]
            base, head = (revision(request[side]["sha"]) for side in ("base", "head"))
            # A later change of target runs no CI, so a result computed against
            # another branch must already be the complete gate. A caller that
            # runs again whenever the target changes may compare with any target.
            if not any_base:
                default = payload["repository"]["default_branch"]
                if request["base"]["ref"] != default:
                    raise ValueError("Not a pull request to the default branch")
            # Checkout must be the PR merge result: the target first, the reported
            # head second. The reported base is not that target once the target
            # moves on, so compare the merge with its own first parent. That is
            # exactly what this pull request changes in the tested result.
            parents = git("rev-list", "--parents", "-n", "1", "HEAD")
            target, *others = parents.decode("ascii").split()[1:]
            if others != [head]:
                raise ValueError("Checkout is not the reported merge result")
            git("merge-base", "--is-ancestor", base, target)
            before, after = target, "HEAD"
        elif event == "push":
            before, after = (revision(payload[key]) for key in ("before", "after"))
        else:
            return None
        return _names(root, before, after)
    except (KeyError, TypeError, ValueError, OSError, subprocess.CalledProcessError):
        return None


def main() -> None:
    """Report the selected groups and emit their individual jobs to CI."""
    event = os.environ.get("GITHUB_EVENT_NAME", "")
    root = Path.cwd()
    verified = False
    queue_verified = False
    tested = None
    try:
        payload = json.loads(Path(os.environ["GITHUB_EVENT_PATH"]).read_text())
        paths = None
        if event in ("push", "merge_group"):
            # Each lookup is optional. A failed lookup must keep its full-gate default.
            with suppress(Exception):
                branch = payload["repository"]["default_branch"]
                paths = verified_push_paths(
                    root, payload, successful_master_pushes(branch)
                )
            verified = paths is not None
        if event == "push":
            with suppress(Exception):
                after = payload["after"]
                queue_verified = after in successful_merge_group_commits()
        elif paths and not all(release_neutral(path) for path in paths):
            # Only a queued merge has paths here; others are compared below.
            with suppress(Exception):
                topic = queued_pull_request_head(root, payload)
                tested = compare_tested_merge(
                    root, payload, successful_test_merges(topic)
                )
        if paths is None:
            paths = changed_paths(root, event, payload)
    except (AttributeError, KeyError, ValueError, OSError):
        paths, verified = None, False
    result = plan(
        paths,
        event=event,
        verified=verified,
        queue_verified=queue_verified,
        tested=tested,
    )
    print(json.dumps(result))
    if output := os.environ.get("GITHUB_OUTPUT"):
        with Path(output).open("a") as stream:
            jobs = matrix_groups(result["groups"])
            stream.write("groups=" + json.dumps(jobs, separators=(",", ":")) + "\n")
            stream.write("full=" + str(result["full"]).lower() + "\n")
            stream.write("publish=" + str(result["publish"]).lower() + "\n")
            stream.write(
                "queue_verified=" + str(result["queue_verified"]).lower() + "\n"
            )


if __name__ == '__main__':
    main()
