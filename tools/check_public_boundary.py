#!/usr/bin/env python3
"""Refuse commits that would publish private or commercial material (D583).

This repository is the public, Apache-2.0 core. Commercial add-ons and private
staging material are kept in separate private repositories. This check scans
the commits that a push, pull request or merge group would publish and fails
when any of them:

- adds or changes a path that only a private staging forge uses (`.gitea/`,
  `.forgejo/`) or a top-level `pro/`, `premium/` or `commercial/` tree;
- adds a line carrying the commercial marker that private files declare
  (an SPDX `LicenseRef-` identifier for the commercial licence, or the
  explicit private marker below);
- matches an owner-maintained private pattern. Those patterns never live in
  this repository: they come from the `PUBLIC_BOUNDARY_DENY` environment
  variable (a CI secret) or from a file outside the checkout, and a match is
  reported by pattern number only, so the log never repeats private text.

Usage:
  check_public_boundary.py --outgoing            commits no GitHub remote has yet
  check_public_boundary.py --range BASE..HEAD    an explicit range
  check_public_boundary.py --github-event        derive the range in Actions
  check_public_boundary.py --pre-push REMOTE URL (git pre-push hook; reads stdin)
"""

from __future__ import annotations

import argparse
import json
import os
import re
import subprocess
import sys
from dataclasses import dataclass
from pathlib import Path

ZERO = "0" * 40

# Joined at run time so this file does not match its own rule.
COMMERCIAL_MARKERS = (
    re.compile("LicenseRef-" + r"LeanETRM-Commercial", re.IGNORECASE),
    re.compile("LEANETRM-" + r"PRIVATE(?:-DO-NOT-PUBLISH)?\b"),
)

FORBIDDEN_PATHS = (
    (re.compile(r"(^|/)\.gitea/"), "private staging forge configuration"),
    (re.compile(r"(^|/)\.forgejo/"), "private staging forge configuration"),
    (re.compile(r"^(pro|premium|commercial)/"), "commercial add-on tree"),
)

# Files that must name the markers to describe or test them.
MARKER_EXEMPT = frozenset({
    "AGENTS.md",
    ".github/copilot-instructions.md",
    "docs/public-boundary.md",
    "docs/decisions.md",
    "tools/check_public_boundary.py",
    "tests/test_public_boundary.py",
})

DEFAULT_DENY_FILE = Path.home() / ".config" / "leanetrm" / "public-boundary-deny.txt"


@dataclass(frozen=True)
class Finding:
    commit: str
    where: str
    reason: str

    def __str__(self) -> str:
        return f"{self.commit[:12]} {self.where}: {self.reason}"


def git(*args: str, cwd: Path | None = None) -> str:
    return subprocess.run(
        ["git", *args], cwd=cwd, check=True, text=True, capture_output=True,
        encoding="utf-8", errors="replace",
    ).stdout


def load_private_patterns(environ: dict[str, str] | None = None) -> list[re.Pattern[str]]:
    """Owner patterns from the environment and the out-of-tree file, never from the checkout."""
    environ = os.environ if environ is None else environ
    sources: list[str] = []
    if environ.get("PUBLIC_BOUNDARY_DENY"):
        sources.append(environ["PUBLIC_BOUNDARY_DENY"])
    deny_file = Path(environ.get("PUBLIC_BOUNDARY_DENY_FILE") or DEFAULT_DENY_FILE)
    if deny_file.is_file():
        sources.append(deny_file.read_text(encoding="utf-8"))
    patterns: list[re.Pattern[str]] = []
    for source in sources:
        for line in source.splitlines():
            line = line.strip()
            if line and not line.startswith("#"):
                patterns.append(re.compile(line))
    return patterns


def commits_in(rev_args: list[str], cwd: Path | None = None) -> list[str]:
    out = git("rev-list", "--reverse", *rev_args, cwd=cwd)
    return [line for line in out.splitlines() if line]


def scan_commit(sha: str, private: list[re.Pattern[str]], cwd: Path | None = None) -> list[Finding]:
    findings: list[Finding] = []
    message = git("log", "-1", "--format=%B", sha, cwd=cwd)
    for index, pattern in enumerate(private, 1):
        if pattern.search(message):
            findings.append(Finding(sha, "commit message", f"matches private pattern #{index}"))
    for marker in COMMERCIAL_MARKERS:
        if marker.search(message):
            findings.append(Finding(sha, "commit message", "carries the commercial marker"))

    # A merge is judged by its combined diff: only lines that match none of its
    # parents, which is what conflict resolution or an "evil merge" adds.
    parents = len(git("rev-list", "--parents", "-n", "1", sha, cwd=cwd).split()) - 1
    width = max(parents, 1)
    style = ["--cc"] if parents > 1 else []
    patch = git("show", *style, "--format=", "--no-color", "--no-ext-diff",
                "--unified=0", "--no-renames", sha, cwd=cwd)
    path = ""
    previous = ""
    for line in patch.splitlines():
        line_before, previous = previous, line
        if line.startswith("+++ ") and line_before.startswith("--- "):
            target = line[4:]
            path = target[2:] if target.startswith("b/") else ""
            if not path:
                continue
            for rule, reason in FORBIDDEN_PATHS:
                if rule.search(path):
                    findings.append(Finding(sha, path, reason))
            for index, pattern in enumerate(private, 1):
                if pattern.search(path):
                    findings.append(Finding(sha, path, f"path matches private pattern #{index}"))
            continue
        if line.startswith(("diff ", "new file", "deleted file", "similarity", "rename ")):
            path = ""
            continue
        if not path or line.startswith("@@"):
            continue
        prefix = line[:width]
        if "+" not in prefix or len(prefix) < width or set(prefix) - {"+", " ", "-"} or "-" in prefix:
            continue
        added = line[width:]
        if path not in MARKER_EXEMPT:
            for marker in COMMERCIAL_MARKERS:
                if marker.search(added):
                    findings.append(Finding(sha, path, "adds a line with the commercial marker"))
                    break
        for index, pattern in enumerate(private, 1):
            if pattern.search(added):
                findings.append(Finding(sha, path, f"adds a line matching private pattern #{index}"))
    # One report per file and reason is enough.
    unique: dict[tuple[str, str, str], Finding] = {}
    for finding in findings:
        unique.setdefault((finding.commit, finding.where, finding.reason), finding)
    return list(unique.values())


def scan(rev_args: list[str], private: list[re.Pattern[str]], cwd: Path | None = None) -> list[Finding]:
    findings: list[Finding] = []
    for sha in commits_in(rev_args, cwd):
        findings.extend(scan_commit(sha, private, cwd))
    return findings


def github_rev_args(event_name: str, event: dict) -> list[str]:
    """The commits an Actions event would publish or merge."""
    if event_name == "pull_request":
        return [event["pull_request"]["head"]["sha"], "--not", event["pull_request"]["base"]["sha"]]
    if event_name == "merge_group":
        group = event["merge_group"]
        return [group["head_sha"], "--not", group["base_sha"]]
    if event_name == "push":
        after = event["after"]
        if after == ZERO:
            return []  # a deleted branch publishes nothing
        default = event["repository"]["default_branch"]
        if event["ref"] == f"refs/heads/{default}" and event.get("before", ZERO) != ZERO:
            return [after, "--not", event["before"]]
        # Any other branch: everything on it that the default branch lacks.
        return [after, "--not", f"origin/{default}"]
    raise SystemExit(f"Unsupported event {event_name!r}")


PUBLIC_HOST = re.compile(r"(^|[@/])github\.com[:/]", re.IGNORECASE)


def is_public_url(url: str) -> bool:
    """Every GitHub remote counts as public; a private forge is anything else."""
    return bool(PUBLIC_HOST.search(url))


def public_exclusions(cwd: Path | None = None) -> list[str]:
    """Exclude only what GitHub remotes already have.

    Commits that exist only on a private forge's remote-tracking refs are not
    public yet, so they are scanned too.
    """
    names = set()
    for line in git("remote", "-v", cwd=cwd).splitlines():
        parts = line.split()
        if len(parts) >= 2 and is_public_url(parts[1]):
            names.add(parts[0])
    return [f"--remotes={name}" for name in sorted(names)]


def pre_push_rev_args(stdin_lines: list[str], exclusions: list[str]) -> list[list[str]]:
    ranges: list[list[str]] = []
    for line in stdin_lines:
        parts = line.split()
        if len(parts) != 4:
            continue
        _local_ref, local_sha, _remote_ref, remote_sha = parts
        if local_sha == ZERO:
            continue  # deleting a remote branch
        excluded = list(exclusions)
        if remote_sha != ZERO:
            excluded.append(remote_sha)
        ranges.append([local_sha, "--not", *excluded] if excluded else [local_sha])
    return ranges


def report(findings: list[Finding], private_count: int) -> int:
    if not findings:
        extra = f" and {private_count} private pattern(s)" if private_count else ""
        print(f"PASS public boundary: no private paths, commercial markers{extra} in the published commits.")
        return 0
    print("FAIL public boundary: these commits would publish private or commercial material.", file=sys.stderr)
    for finding in findings:
        print(f"  {finding}", file=sys.stderr)
    print(
        "This repository is the public Apache-2.0 core. Keep commercial and staging-only work in its\n"
        "private repository. Remove the material from these commits (rewrite the unpublished branch),\n"
        "then push again. See docs/public-boundary.md.",
        file=sys.stderr,
    )
    return 1


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    mode = parser.add_mutually_exclusive_group(required=True)
    mode.add_argument("--outgoing", action="store_true", help="commits on HEAD that no remote-tracking ref has")
    mode.add_argument("--range", help="BASE..HEAD")
    mode.add_argument("--github-event", action="store_true", help="read GITHUB_EVENT_NAME and GITHUB_EVENT_PATH")
    mode.add_argument("--pre-push", nargs=2, metavar=("REMOTE", "URL"), help="run as the git pre-push hook")
    args = parser.parse_args(argv)

    private = load_private_patterns()
    if args.outgoing:
        exclusions = public_exclusions()
        return report(scan(["HEAD", "--not", *exclusions] if exclusions else ["HEAD"], private), len(private))
    if args.range:
        base, _, head = args.range.partition("..")
        return report(scan([head or "HEAD", "--not", base], private), len(private))
    if args.github_event:
        event = json.loads(Path(os.environ["GITHUB_EVENT_PATH"]).read_text(encoding="utf-8"))
        rev_args = github_rev_args(os.environ["GITHUB_EVENT_NAME"], event)
        return report(scan(rev_args, private) if rev_args else [], len(private))
    remote, url = args.pre_push
    if not is_public_url(url):
        print(f"Public boundary not checked: {remote} is not a GitHub remote.")
        return 0
    findings: list[Finding] = []
    for rev_args in pre_push_rev_args(sys.stdin.read().splitlines(), public_exclusions()):
        findings.extend(scan(rev_args, private))
    return report(findings, len(private))


if __name__ == "__main__":
    sys.exit(main())
