#!/usr/bin/env python3
"""Select the check groups a staged pull request declares it needs (D581).

The frontier model that wrote the pull request states in its description which
check groups the change needs. This tool reads that declaration, adds the floor
every staged release runs, and emits the groups for the staged workflow. A
missing or malformed declaration is refused, never replaced by a default.
"""

import json
import os
import re
import subprocess
import sys
from collections.abc import Iterable, Mapping
from dataclasses import dataclass
from pathlib import Path
from typing import Any

from check_all import ALL_GROUPS
from ci_impact import _names, _revision

# Models whose declaration a staged pull request accepts. The repository owner
# maintains this list; a declaration names one of these exact identifiers.
FRONTIER_MODELS = frozenset(("claude-fable-5-2", "claude-opus-5-5"))
HEADING = "## Release checks"
# The staged selection: its workflow, this tool, its tests and the group and
# path definitions it imports.
SELECTION = (
    ".gitea/",
    "tools/release_checks.py",
    "tools/check_all.py",
    "tools/ci_impact.py",
    "tests/test_release_checks.py",
)
FIELDS = ("Declared by", "Groups", "Reason")
_FIELD = re.compile(r"(?P<key>[^:]+):(?P<value>.*)")
_HEADING = re.compile(r"#{1,6}\s")


class DeclarationError(ValueError):
    """The pull request does not declare its release checks usably."""


@dataclass(frozen=True)
class Declaration:
    """What the declaring model states a pull request needs."""

    model: str
    groups: tuple[str, ...]
    reason: str


def _section(description: object) -> list[str]:
    if not isinstance(description, str) or not description.strip():
        raise DeclarationError("The pull request has no description.")
    lines = description.splitlines()
    starts = [index for index, line in enumerate(lines) if line.rstrip() == HEADING]
    if len(starts) != 1:
        raise DeclarationError(
            f"The description needs exactly one '{HEADING}' section."
        )
    section = []
    for line in lines[starts[0] + 1 :]:
        if _HEADING.match(line):
            break
        if line.strip():
            section.append(line.strip())
    return section


def _groups(value: str) -> tuple[str, ...]:
    names = [name.strip() for name in value.split(",")]
    if names == ["none"]:
        return ()
    if names == ["all"]:
        return ALL_GROUPS
    unknown = [name for name in names if name not in ALL_GROUPS]
    if unknown or len(set(names)) != len(names):
        raise DeclarationError(
            "Groups must name each check group once, from: "
            + ", ".join(ALL_GROUPS)
            + "; or be exactly 'none' or 'all'."
        )
    return tuple(group for group in ALL_GROUPS if group in names)


def parse(description: object) -> Declaration:
    """Read the release check declaration from a pull request description."""
    fields: dict[str, str] = {}
    for line in _section(description):
        match = _FIELD.fullmatch(line)
        key = match["key"].strip() if match else None
        if key not in FIELDS or key in fields:
            raise DeclarationError(
                f"Each line of '{HEADING}' is one of {', '.join(FIELDS)}, given once: {line!r}"
            )
        fields[key] = match["value"].strip() if match else ""
    missing = [key for key in FIELDS if not fields.get(key)]
    if missing:
        raise DeclarationError(f"'{HEADING}' is missing: {', '.join(missing)}.")
    if fields["Declared by"] not in FRONTIER_MODELS:
        raise DeclarationError(
            "Declared by must name a listed frontier model: "
            + ", ".join(sorted(FRONTIER_MODELS))
        )
    return Declaration(
        fields["Declared by"], _groups(fields["Groups"]), fields["Reason"]
    )


def floor(paths: Iterable[str]) -> tuple[str, ...]:
    """Groups a staged release runs whatever is declared.

    Repository checks are cheap and hold the repository-wide contracts. A
    database change runs the database checks, because pull requests merge
    without being brought up to date and two of them can claim one migration.
    The selection runs from the pull request itself, so a change to it is
    checked by every group rather than by the groups it declares.
    """
    paths = list(paths)
    if any(path.startswith(SELECTION) for path in paths):
        return ALL_GROUPS
    groups = {"repository"}
    if any(path.startswith("db/") for path in paths):
        groups.add("database")
    return tuple(group for group in ALL_GROUPS if group in groups)


def select(declaration: Declaration, paths: Iterable[str]) -> dict[str, Any]:
    """The declared groups and the floor, in check order, with who declared them and why."""
    required = floor(paths)
    groups = [
        group
        for group in ALL_GROUPS
        if group in required or group in declaration.groups
    ]
    return {
        "groups": groups,
        "full": groups == list(ALL_GROUPS),
        "floor": list(required),
        "declared": list(declaration.groups),
        "model": declaration.model,
        "reason": declaration.reason,
    }


def changed_paths(root: Path, payload: Mapping[str, Any]) -> list[str]:
    """Paths the checked-out head changes since it left its base branch."""
    try:
        request = payload["pull_request"]
        base, head = (
            _revision(root, request[side]["sha"]) for side in ("base", "head")
        )
        checked_out = subprocess.check_output(
            ["git", "rev-parse", "HEAD"], cwd=root, text=True
        )
        if checked_out.strip() != head:
            raise DeclarationError("The checkout is not the pull request head.")
        fork = subprocess.check_output(
            ["git", "merge-base", base, head], cwd=root, text=True
        )
        return _names(root, fork.strip(), head)
    except (
        KeyError,
        TypeError,
        ValueError,
        OSError,
        subprocess.CalledProcessError,
    ) as error:
        if isinstance(error, DeclarationError):
            raise
        raise DeclarationError(
            "The pull request's changes cannot be determined."
        ) from error


def main() -> int:
    """Emit the groups for the pull request event, or refuse the declaration."""
    try:
        payload = json.loads(Path(os.environ["GITHUB_EVENT_PATH"]).read_text())
        declaration = parse(payload.get("pull_request", {}).get("body"))
        result = select(declaration, changed_paths(Path.cwd(), payload))
    except (KeyError, AttributeError, OSError, ValueError) as error:
        message = (
            str(error)
            if isinstance(error, DeclarationError)
            else "No pull request event."
        )
        print("RELEASE_CHECKS_REFUSED " + message, file=sys.stderr)
        return 1
    print(json.dumps(result))
    if output := os.environ.get("GITHUB_OUTPUT"):
        with Path(output).open("a") as stream:
            stream.write(
                "groups=" + json.dumps(result["groups"], separators=(",", ":")) + "\n"
            )
    return 0


if __name__ == "__main__":
    sys.exit(main())
