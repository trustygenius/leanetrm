"""Require a recording or a stated reason when a pull request changes the GUI."""

import json
import os
import re
import sys
import urllib.error
import urllib.request
from collections.abc import Callable, Mapping
from pathlib import Path
from typing import Any

# One opener for GitHub API calls with a token: it never follows a redirect.
from ci_impact import _open, changed_paths
from pr_description import REASON, sections

GUI = "web/src/"
WORKFLOW = ".github/workflows/feature-video.yml"


class RunLookupError(Exception):
    """GitHub could not say whether a linked run recorded the pull request."""


def missing_evidence(
    paths: list[str] | None,
    body: str,
    repository: str,
    confirmed: Callable[[str], bool],
) -> str | None:
    """Explain what a pull request still needs, or return None when nothing is missing.

    Args:
        paths: Files the pull request changes, or None when they could not be listed.
        body: The pull request description.
        repository: The ``owner/name`` whose workflow runs hold its recordings.
        confirmed: Whether a linked run ID is a recording of this pull request.
    """
    if paths is not None and not any(path.startswith(GUI) for path in paths):
        return None
    evidence = sections(body, "Feature evidence")
    if any(REASON.search(section) for section in evidence):
        return None
    link = re.compile(
        rf"https://github\.com/{re.escape(repository)}/actions/runs/([0-9]+)",
        re.IGNORECASE,
    )
    runs = list(
        dict.fromkeys(run for section in evidence for run in link.findall(section))
    )
    if any(confirmed(run) for run in runs):
        return None
    scope = (
        f"changes {GUI}"
        if paths is not None
        else "has changes that could not be listed"
    )
    found = (
        f" None of the linked runs ({', '.join(runs)}) is a successful Feature video "
        "run of this branch that still keeps its video."
        if runs
        else ""
    )
    return (
        f"This pull request {scope}.{found} Under a 'Feature evidence' heading, link "
        f"the Feature video run that recorded it (https://github.com/{repository}/"
        "actions/runs/...) or start a line with 'Not applicable:' and the reason. "
        "See docs/feature-evidence.md."
    )


def recording_run(
    run: str,
    *,
    repository: str,
    head: Mapping[str, Any],
    environ: Mapping[str, str] = os.environ,
    opener: Callable[..., Any] = _open,
) -> bool:
    """Return whether a linked run is a Feature video recording of the head branch.

    The run must be a completed, successful run of the Feature video workflow
    in ``repository``, on the pull request's head branch and head repository,
    that still keeps a video. An earlier recording of the branch counts.

    Args:
        run: The workflow run ID from the link.
        repository: The ``owner/name`` the pull request targets.
        head: The pull request's ``head`` from the event payload.
        environ: Supplies ``GH_TOKEN`` and, on GitHub Enterprise, ``GITHUB_API_URL``.
        opener: Opens an API request without following redirects.

    Returns:
        False when the run is unknown to ``repository`` or is not such a recording.

    Raises:
        RunLookupError: GitHub could not be asked or gave no readable answer.
    """
    token = environ.get("GH_TOKEN") or environ.get("GITHUB_TOKEN")
    if not token:
        raise RunLookupError("GH_TOKEN is not set, so the run cannot be read")
    if not (
        re.fullmatch(r"[\w.-]+/[\w.-]+", repository) and re.fullmatch(r"[0-9]+", run)
    ):
        raise ValueError(f"Not a repository and run ID: {repository!r}, {run!r}")
    api = environ.get("GITHUB_API_URL", "https://api.github.com")
    url = f"{api}/repos/{repository}/actions/runs/{run}"

    def read(address: str) -> Any:
        request = urllib.request.Request(
            address,
            headers={
                "Authorization": "Bearer " + token,
                "Accept": "application/vnd.github+json",
            },
        )
        with opener(request, timeout=20) as response:
            return json.loads(response.read())

    head_repository = (head.get("repo") or {}).get("full_name")
    try:
        details = read(url)
        if not (
            isinstance(head_repository, str)
            and details.get("path") == WORKFLOW
            and details.get("status") == "completed"
            and details.get("conclusion") == "success"
            and details.get("head_branch") == head.get("ref")
            and (details.get("head_repository") or {}).get("full_name")
            == head_repository
            and (details.get("repository") or {}).get("full_name") == repository
        ):
            return False
        artifacts = read(url + "/artifacts?per_page=100")["artifacts"]
        return any(
            str(artifact.get("name", "")).endswith(".mp4")
            and artifact.get("expired") is False
            for artifact in artifacts
        )
    except urllib.error.HTTPError as error:
        if error.code == 404:
            return False
        raise RunLookupError(f"GitHub answered {error.code} for run {run}") from error
    except (OSError, ValueError, KeyError, TypeError, AttributeError) as error:
        raise RunLookupError(f"Run {run} could not be read: {error}") from error


def main() -> int:
    """Check the pull request whose event started this job."""
    event = os.environ["GITHUB_EVENT_NAME"]
    if event != "pull_request":
        raise SystemExit(
            f"Feature evidence is checked on pull requests, not {event} events"
        )
    payload = json.loads(Path(os.environ["GITHUB_EVENT_PATH"]).read_text())
    request = payload["pull_request"]
    repository = os.environ["GITHUB_REPOSITORY"]
    try:
        problem = missing_evidence(
            # Editing the description or changing the target runs this check
            # again, so the tested merge can be compared with any target.
            changed_paths(Path.cwd(), event, payload, any_base=True),
            request["body"] or "",
            repository,
            lambda run: recording_run(run, repository=repository, head=request["head"]),
        )
    except RunLookupError as error:
        problem = f"Could not confirm the linked recording: {error}. Rerun this check."
    if problem:
        print("::error title=Feature evidence::" + problem, flush=True)
        return 1
    print("Feature evidence is complete or not required.", flush=True)
    return 0


if __name__ == "__main__":
    sys.exit(main())
