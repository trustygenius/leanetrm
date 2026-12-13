"""Require a documentation statement when a pull request changes the application.

The check reads only the description and the changed paths. It confirms that
the author listed the Markdown files the pull request updates, or stated why
none needed to change, and stated the remaining limitations. Reviewers judge
whether the documentation is right.
"""

import json
import os
import re
import sys
from pathlib import Path

from ci_impact import changed_paths
from pr_description import REASON, sections

APPLICATION = ("src/", "db/", "web/src/", "deploy/", "tools/")
# Pull requests opened before the check (D578) reconcile their documentation
# separately and are not checked.
FIRST_CHECKED = 566
REMAINING = ("Remaining work", "Remaining limitations")
# A repository path to a Markdown file, as written in text, code or a link
# target. A full URL names no repository path and is not read as one.
MARKDOWN_PATH = re.compile(r"(?<![\w/.-])(?:\./)?([\w-][\w./-]*\.md)(?!\w)")

GUIDANCE = (
    " Under it, list the repository paths of the Markdown files this pull request "
    "updates (for example `docs/plan.md`), or start a line with 'Not applicable:' "
    "and say why no documentation changes. See AGENTS.md."
)


def missing_documentation(paths: list[str] | None, body: str) -> str | None:
    """Explain what a pull request description still needs, or return None.

    Args:
        paths: Files the pull request changes, or None when they could not be listed.
        body: The pull request description.
    """
    if paths is not None and not any(path.startswith(APPLICATION) for path in paths):
        return None
    documentation = sections(body, "Documentation")
    if not documentation:
        return (
            f"This pull request changes {', '.join(APPLICATION)}, or its changes "
            "could not be listed, so it needs a 'Documentation' heading." + GUIDANCE
        )
    listed = list(
        dict.fromkeys(
            name for section in documentation for name in MARKDOWN_PATH.findall(section)
        )
    )
    stated = any(REASON.search(section) for section in documentation)
    if not listed and not stated:
        return "The 'Documentation' section lists no Markdown file." + GUIDANCE
    if listed and paths is None:
        return (
            "The changed files could not be listed, so the Markdown files under "
            "'Documentation' cannot be confirmed. Rerun this check."
        )
    absent = [name for name in listed if name not in (paths or [])]
    if absent:
        return (
            f"The 'Documentation' section lists {', '.join(absent)}, which this "
            "pull request does not change. List only the Markdown files it updates."
        )
    if not any(
        section.strip() for title in REMAINING for section in sections(body, title)
    ):
        return (
            "State the remaining limitations under a 'Remaining work' heading, "
            "or say none. See AGENTS.md."
        )
    return None


def main() -> int:
    """Check the pull request whose event started this job."""
    event = os.environ["GITHUB_EVENT_NAME"]
    if event == "merge_group":
        # A merge group has no description to read. Its pull request entered
        # the queue only after this check passed on it.
        print(
            "The merge queue relies on the check of each queued pull request.",
            flush=True,
        )
        return 0
    if event != "pull_request":
        raise SystemExit(
            f"Documentation is checked on pull requests, not {event} events"
        )
    payload = json.loads(Path(os.environ["GITHUB_EVENT_PATH"]).read_text())
    request = payload["pull_request"]
    if request["number"] < FIRST_CHECKED:
        print(
            f"Pull request #{request['number']} was opened before this check.",
            flush=True,
        )
        return 0
    problem = missing_documentation(
        # Editing the description or changing the target runs this check
        # again, so the tested merge can be compared with any target.
        changed_paths(Path.cwd(), event, payload, any_base=True),
        request["body"] or "",
    )
    if problem:
        print("::error title=Documentation::" + problem, flush=True)
        return 1
    print("The documentation statement is complete or not required.", flush=True)
    return 0


if __name__ == "__main__":
    sys.exit(main())
