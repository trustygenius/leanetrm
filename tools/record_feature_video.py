"""Record a synthetic UI acceptance flow in an isolated API/database/browser."""

import argparse
import hashlib
import json
import math
import os
import re
import shutil
import subprocess
import tempfile
from collections.abc import Callable, Generator
from contextlib import contextmanager, nullcontext
from functools import partial
from itertools import pairwise
from pathlib import Path
from typing import TypedDict

from feature_video_flows import flow_script

ROOT = Path(__file__).resolve().parents[1]
# These flows show assistant answers, so a loopback fake answers their model calls.
ASSISTANT_FLOWS = frozenset({"ask-view", "assistant-answer"})


class Frame(TypedDict):
    """One actual viewport capture at elapsed seconds."""

    file: str
    at: float


class Caption(TypedDict):
    """Plain instructions at elapsed seconds."""

    text: str
    at: float


class Timeline(TypedDict):
    """A completed recording, before encoding."""

    duration: float
    frames: list[Frame]
    captions: list[Caption]


def timestamp(seconds: float) -> str:
    """Return a WebVTT timestamp rounded to milliseconds."""
    milliseconds = round(seconds * 1000)
    minutes, remainder = divmod(milliseconds, 60000)
    hours, minutes = divmod(minutes, 60)
    return f"{hours:02}:{minutes:02}:{remainder // 1000:02}.{remainder % 1000:03}"


def timeline_inputs(timeline: Timeline) -> tuple[str, str]:
    """Validate a short recording and preserve its elapsed time in encoder inputs."""
    duration = timeline["duration"]
    if not math.isfinite(duration) or not 30 <= duration <= 90:
        raise ValueError("Feature videos must last 30–90 seconds")
    frames, captions = timeline["frames"], timeline["captions"]
    for entries in (frames, captions):
        times = [entry["at"] for entry in entries]
        if (
            not times
            or times[0] != 0
            or any(not math.isfinite(at) or not 0 <= at < duration for at in times)
            or any(a >= b for a, b in pairwise(times))
        ):
            raise ValueError("Recording timestamps must increase within its duration")
    concat = "ffconcat version 1.0\n"
    for index, frame in enumerate(frames):
        if frame["file"] != f"frame-{index:04}.jpg":
            raise ValueError("Invalid capture filename")
        until = frames[index + 1]["at"] if index + 1 < len(frames) else duration
        concat += f"file '{frame['file']}'\nduration {until - frame['at']:.6f}\n"
    concat += f"file '{frames[-1]['file']}'\n"
    vtt = "WEBVTT\n\n"
    for index, caption in enumerate(captions):
        text = caption["text"]
        if not text.strip() or re.search(r"[\r\n<>]", text):
            raise ValueError("Captions must be plain single-line text")
        until = captions[index + 1]["at"] if index + 1 < len(captions) else duration
        vtt += f"{timestamp(caption['at'])} --> {timestamp(until)}\n{text}\n\n"
    return concat, vtt


def git_output(*arguments: str) -> bytes:
    """Read source identity without changing the checkout."""
    return subprocess.check_output(["git", *arguments], cwd=ROOT, timeout=30)


def source_identity() -> dict[str, str | bool]:
    """Identify both committed and uncommitted source; omit ignored artifacts."""
    digest = hashlib.sha256()
    paths = sorted(
        set(
            git_output(
                "ls-files", "-z", "--cached", "--others", "--exclude-standard"
            ).split(b"\0")
        )
        - {b""}
    )
    for raw in paths:
        path = ROOT / os.fsdecode(raw)
        content = path.read_bytes() if path.is_file() else b"<deleted>"
        digest.update(raw + b"\0" + hashlib.sha256(content).digest())
    return {
        "commit": git_output("rev-parse", "HEAD").decode().strip(),
        "dirty": bool(git_output("status", "--porcelain", "--untracked-files=all")),
        "sourceSha256": digest.hexdigest(),
    }


def encode(frames: Path, output: Path, ffmpeg: Path, ffprobe: Path) -> float:
    """Encode real elapsed captures and captions, then verify the resulting media."""
    timeline: Timeline = json.loads((frames / "timeline.json").read_text())
    concat, vtt = timeline_inputs(timeline)
    (frames / "frames.ffconcat").write_text(concat)
    (output / "captions.vtt").write_text(vtt)
    subprocess.run(
        [
            str(ffmpeg),
            "-nostdin",
            "-hide_banner",
            "-loglevel",
            "error",
            "-n",
            "-f",
            "concat",
            "-safe",
            "1",
            "-i",
            str(frames / "frames.ffconcat"),
            "-i",
            str(output / "captions.vtt"),
            "-map",
            "0:v:0",
            "-map",
            "1:s:0",
            "-c:v",
            "libx264",
            "-preset",
            "fast",
            "-crf",
            "20",
            "-pix_fmt",
            "yuv420p",
            "-r",
            "30",
            "-c:s",
            "mov_text",
            "-disposition:s:0",
            "default",
            "-metadata:s:s:0",
            "language=eng",
            "-t",
            str(timeline["duration"]),
            "-movflags",
            "+faststart",
            str(output / "feature.mp4"),
        ],
        check=True,
        timeout=120,
    )
    media = json.loads(
        subprocess.check_output(
            [
                str(ffprobe),
                "-v",
                "error",
                "-show_streams",
                "-show_format",
                "-of",
                "json",
                str(output / "feature.mp4"),
            ],
            timeout=15,
        )
    )
    duration = float(media["format"]["duration"])
    video = next(
        stream for stream in media["streams"] if stream["codec_type"] == "video"
    )
    if (
        abs(duration - timeline["duration"]) > 0.15
        or not 30 <= duration <= 90
        or (video["width"], video["height"], video["codec_name"])
        != (1440, 1000, "h264")
        or not any(stream["codec_name"] == "mov_text" for stream in media["streams"])
    ):
        raise ValueError(
            "Encoded media does not match the recorded viewport and timeline"
        )
    shutil.copyfile(
        frames / timeline["frames"][-1]["file"], output / "saved-result.jpg"
    )
    (output / "transcript.txt").write_text(
        "\n".join(caption["text"] for caption in timeline["captions"]) + "\n"
    )
    return duration


def iso_flow_fixture(
    flow: str, query: Callable[[str], str], manifest: dict[str, object]
) -> tuple[list[str], Callable[[str], None] | None]:
    """Seed the synthetic ISO market data an ISO flow shows.

    Returns the extra curve definition revisions to publish and an optional
    step that runs against the started API before the browser opens.
    """
    if flow not in ("iso-markets-ui", "iso-virtuals"):
        return [], None
    from check_iso_ftr import prepare_iso_ftr_fixture
    from check_iso_virtuals import run_checks as iso_virtuals_checks

    iso = prepare_iso_ftr_fixture(query, manifest)
    if flow == "iso-markets-ui":
        # Its network models are registered through the page during the recording.
        return [iso["definitionRevisionId"]], None

    def book_positions(url: str) -> None:
        """Record the acceptance checks' nodes, actuals and positions the flow shows."""
        iso_virtuals_checks(url, query, manifest, bookings_only=True)

    return [iso["definitionRevisionId"]], book_positions


class ProviderOptions(TypedDict, total=False):
    """The harness options that point a flow at its fake model provider."""

    provider: str
    api_environment: dict[str, str]


@contextmanager
def fake_provider() -> Generator[ProviderOptions]:
    """Answer the recorded assistant from loopback; yield the harness options for it.

    Raises:
        RuntimeError: A model call the flow did not script, a scripted answer
            nothing asked for, or a request that left for another address.
    """
    from fake_model_provider import FakeProvider, Trap, provider_environment

    fake, trap = FakeProvider(), Trap()
    try:
        yield {
            "provider": fake.control(),
            "api_environment": provider_environment(fake, trap),
        }
        if (
            len(fake.received) != fake.controlled
            or fake.script
            or trap.connections != 0
        ):
            raise RuntimeError(
                "The recorded flow and its fake provider disagree: "
                f"{fake.controlled} answers scripted, {len(fake.received)} model "
                f"calls received, {trap.connections} requests sent elsewhere"
            )
    finally:
        fake.close()
        trap.close()


def reporting_default_step(
    flow: str, manifest: dict[str, object]
) -> Callable[[str], None] | None:
    """Return the step that records the FX table the reporting-default flow starts from."""
    if flow != "reporting-default":
        return None
    from reporting_default_fixture import record_desk_table

    return lambda url: record_desk_table(url, manifest)


def capture(args: argparse.Namespace, output: Path) -> None:
    """Build current assets and run the shared flow against newly owned resources."""
    from check_gas_storage_activity_browser import (
        grant_storage_activity,
        storage_activity_fixture,
    )
    from check_reference_editing import main as native_main
    from crude_parcel_cost_fixture import prepare_crude_parcel_costs_fixture
    from owned_lifecycle_browser import build_assets, run
    from preview_fixture import catalogue_fixture, trading_fixture

    os.environ["DOTNET"] = str(args.dotnet)
    subprocess.run(
        ["npm", "ci", "--prefix", "web", "--ignore-scripts"],
        cwd=ROOT,
        check=True,
        timeout=120,
    )
    build_assets(args.dotnet)
    children: list[subprocess.Popen[bytes]] = []
    crude_costs = args.flow == "crude-parcel-costs"
    crude = crude_costs or args.flow == "crude-store"
    fixture_factory = None
    if crude:
        from check_crude_parcels import fixture as crude_fixture_factory

        # The store flow values barrels in mid-January, so its month's price is still to be published then.
        fixture_factory = (
            crude_fixture_factory
            if crude_costs
            else partial(
                crude_fixture_factory, next_month=True, fixing_at="2021-01-15T08:30:00Z"
            )
        )
    elif args.flow == "fx-markets":
        # The FX workspace check's fixture adds the FX curve whose fixing form the flow shows.
        from check_fx_workspace import fixture as fx_fixture_factory

        fixture_factory = fx_fixture_factory
    elif args.flow == "reporting-default":
        # The standard fixture has one currency; this flow shows a second.
        from reporting_default_fixture import fixture as fx_fixture_factory

        fixture_factory = fx_fixture_factory
    elif args.flow == "gas-storage-activity":
        fixture_factory = storage_activity_fixture
    elif args.flow == "power-location-market":
        # The hub's monthly forwards, from which its two hourly curves are built.
        from check_power_location_markets import fixture as power_fixture_factory

        fixture_factory = power_fixture_factory

    def checks(query: Callable[[str], str], manifest: dict[str, object]) -> None:
        """Prepare synthetic parties and exercise the UI with ordinary authority."""
        frames = (
            Path(query("SHOW unix_socket_directories;")).resolve() / "feature-frames"
        )
        frames.mkdir()
        packet: dict[str, object] = {"frames": str(frames)}
        prepare = None
        if crude:
            packet |= prepare_crude_parcel_costs_fixture(query, manifest)
        else:
            if args.flow == "blotter-query":
                from seed_fixture_market import load_market
                from swap_fixture import fixture as swap_fixture

                market, inputs = swap_fixture()
                load_market(query, market, "", manifest)
                manifest["inputMarkets"] = [inputs]
            query(
                trading_fixture(
                    manifest["catalogId"], swap_defaults=args.flow == "blotter-query"
                )
            )
            if args.flow == "gas-storage-activity":
                grant_storage_activity(query)
            curve_sources, prepare = iso_flow_fixture(args.flow, query, manifest)
            prepare = prepare or reporting_default_step(args.flow, manifest)
            if args.flow == "power-location-market":
                from check_power_location_markets import price_hub

                prepare = partial(price_hub, manifest=manifest)
            query(
                catalogue_fixture(
                    manifest, "https://preview.invalid", curve_sources=curve_sources
                )
            )
        if args.flow == "blotter-query":
            from seed_preview_positions import seed_positions
            from seed_preview_swaps import seed_swaps
            from seed_session_closes import seed as record_closes

            record_closes(query, manifest, input_markets=manifest["inputMarkets"])

            def book_trades(url: str) -> None:
                root = frames.parent
                run_id = (root / ".openetrm-preview").read_text()
                seed_positions(url, run_id, root)
                seed_swaps(url, run_id, root)

            prepare = book_trades
        with (
            fake_provider()
            if args.flow in ASSISTANT_FLOWS
            else nullcontext(ProviderOptions()) as provided
        ):
            run(
                query,
                manifest,
                args.dotnet,
                args.browser,
                children,
                packet,
                flow_script(args.flow),
                worker_enabled=False,
                timeout=240 if crude else 180,
                prepare=prepare,
                **provided,
            )
        duration = encode(frames, output, args.ffmpeg, args.ffprobe)
        (output / "duration.json").write_text(json.dumps(duration))

    if fixture_factory is not None:
        native_main(
            checks=checks,
            fixture_factory=fixture_factory,
            arguments=["--pg-bin", str(args.pg_bin)],
            cleanup_ready=lambda: not children,
        )
    else:
        native_main(
            checks=checks,
            arguments=["--pg-bin", str(args.pg_bin)],
            cleanup_ready=lambda: not children,
        )


def require_node() -> str:
    """Refuse an unpinned Node runtime before installing or building assets."""
    expected = "v" + (ROOT / ".node-version").read_text().strip()
    actual = subprocess.check_output(
        ["node", "--version"], cwd=ROOT, text=True, timeout=15
    ).strip()
    if actual != expected:
        raise ValueError(f"Use Node {expected} from .node-version; found {actual}")
    return actual


def main() -> None:
    """Publish a completed evidence directory only after all checks succeed."""
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument(
        "--flow", required=True, help="Flow recorded by tests/browser/record-FLOW.mjs"
    )
    for name in ("pg-bin", "dotnet", "browser", "ffmpeg", "ffprobe", "output"):
        parser.add_argument("--" + name, type=Path, required=True)
    args = parser.parse_args()
    try:
        flow_script(args.flow)
    except ValueError as error:
        parser.error(str(error))
    node_version = require_node()
    for name in ("dotnet", "browser", "ffmpeg", "ffprobe"):
        path = getattr(args, name).resolve()
        if not path.is_file() or not os.access(path, os.X_OK):
            parser.error("An executable is required: " + str(path))
        setattr(args, name, path)
    args.pg_bin = args.pg_bin.resolve()
    output = args.output.resolve()
    if output.exists():
        parser.error(
            "Use a new output directory; existing evidence is never overwritten"
        )
    if output.is_relative_to(ROOT) and not output.is_relative_to(ROOT / ".local"):
        parser.error("In-repository recordings belong under ignored .local/")
    source = source_identity()
    output.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(
        prefix=".feature-video-", dir=output.parent
    ) as temporary:
        staging = Path(temporary) / "bundle"
        staging.mkdir()
        capture(args, staging)
        if source_identity() != source:
            raise RuntimeError("Source changed during recording; record again")
        duration = json.loads((staging / "duration.json").read_text())
        (staging / "duration.json").unlink()
        artifacts = {
            path.name: hashlib.sha256(path.read_bytes()).hexdigest()
            for path in sorted(staging.iterdir())
        }
        versions = {
            name: subprocess.check_output([str(getattr(args, name)), flag], timeout=15)
            .decode()
            .splitlines()[0]
            for name, flag in (
                ("dotnet", "--version"),
                ("browser", "--version"),
                ("ffmpeg", "-version"),
                ("ffprobe", "-version"),
            )
        }
        versions["node"] = node_version
        versions["postgresql"] = (
            subprocess.check_output(
                [str(args.pg_bin / "postgres"), "--version"], timeout=15
            )
            .decode()
            .strip()
        )
        manifest = {
            "schema": "feature_video_v1",
            "scenario": args.flow,
            "source": source,
            "synthetic": True,
            "result": "passed",
            "durationSeconds": duration,
            "viewport": {"width": 1440, "height": 1000},
            "tools": versions,
            "artifacts": artifacts,
        }
        (staging / "manifest.json").write_text(json.dumps(manifest, indent=2) + "\n")
        staging.rename(output)
    print("PASS feature video: " + str(output), flush=True)


if __name__ == "__main__":
    main()
