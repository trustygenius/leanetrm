"""Name the shared acceptance flows that feature videos record."""

import json
import os
import re
from collections.abc import Iterable
from pathlib import Path

from ci_impact import changed_paths

ROOT = Path(__file__).resolve().parents[1]
FLOWS = ROOT / "tests" / "browser"
FLOW_NAME = re.compile(r"[a-z0-9]+(?:-[a-z0-9]+)*")
# Changing the recorder, or a harness file it calls directly, can change every
# recording. The application behind the GUI is checked by CI, not re-recorded.
RECORDER = frozenset(
    {
        ".github/workflows/feature-video.yml",
        "tests/browser/feature-video.mjs",
        "tests/browser/owned-browser.mjs",
        "tools/check_reference_editing.py",
        "tools/fake_model_provider.py",
        "tools/feature_video_flows.py",
        "tools/owned_lifecycle_browser.py",
        "tools/preview_fixture.py",
        "tools/record_feature_video.py",
    }
)
# Feature evidence requires a recording for a change here. No map says which
# flows show a GUI file, so such a change records every flow.
GUI = "web/src/"
FLOW_FILE = re.compile(
    r"tests/browser/(?:record-(?P<script>[^/]+)|(?P<shared>[^/]+)-flow)\.mjs"
)


def available_flows() -> list[str]:
    """Return every flow with a recording script, ``record-NAME.mjs``.

    Raises:
        ValueError: A recording script's NAME is not lowercase words joined by
            hyphens, so it could never be selected or recorded.
    """
    names = {
        path.name: path.name.removeprefix("record-").removesuffix(".mjs")
        for path in FLOWS.glob("record-*.mjs")
    }
    misnamed = sorted(
        file for file, name in names.items() if not FLOW_NAME.fullmatch(name)
    )
    if misnamed:
        raise ValueError(
            "Name recording scripts record-NAME.mjs, with NAME in lowercase words "
            f"joined by hyphens: {', '.join(misnamed)}"
        )
    return sorted(names.values())


def flow_script(name: str) -> str:
    """Return the repository path of a flow's recording script."""
    flows = available_flows()
    if name not in flows:
        raise ValueError(
            f"Unknown feature video flow {name!r}; available: {', '.join(flows)}"
        )
    return f"tests/browser/record-{name}.mjs"


def changed_flows(paths: Iterable[str] | None) -> list[str]:
    """Return the flows a change records; an unknown change records them all.

    A flow is recorded when its script ``record-NAME.mjs`` or the acceptance
    flow it shares, ``NAME-flow.mjs``, changes. A change to the recorder or to
    the GUI under ``web/src/`` records every flow.
    """
    flows = available_flows()
    if paths is None:
        return flows
    changed = set(paths)
    if changed & RECORDER or any(path.startswith(GUI) for path in changed):
        return flows
    touched = {
        match["script"] or match["shared"]
        for path in changed
        if (match := FLOW_FILE.fullmatch(path))
    }
    return [flow for flow in flows if flow in touched]


def main() -> None:
    """Write the flows this workflow run records to its ``flows`` output."""
    event = os.environ["GITHUB_EVENT_NAME"]
    payload = json.loads(Path(os.environ["GITHUB_EVENT_PATH"]).read_text())
    flows = changed_flows(changed_paths(Path.cwd(), event, payload))
    print("Feature video flows: " + (", ".join(flows) or "none"), flush=True)
    with Path(os.environ["GITHUB_OUTPUT"]).open("a") as output:
        output.write("flows=" + json.dumps(flows, separators=(",", ":")) + "\n")


if __name__ == "__main__":
    main()
