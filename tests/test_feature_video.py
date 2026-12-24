"""Evidence packaging checks independent of Chrome and FFmpeg."""

import argparse
import json
import os
import re
import sys
import tempfile
import unittest
from collections.abc import Callable
from pathlib import Path
from typing import cast
from unittest.mock import patch
from urllib.error import HTTPError
from urllib.request import Request, urlopen

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / "tools"))
from feature_video_flows import RECORDER, available_flows, changed_flows, flow_script
from record_feature_video import (
    ASSISTANT_FLOWS,
    Timeline,
    capture,
    main,
    require_node,
    timeline_inputs,
)


def synthetic_flows(test: unittest.TestCase, *names: str) -> Path:
    """Register a synthetic ``record-NAME.mjs`` per name for the rest of ``test``."""
    temporary = tempfile.TemporaryDirectory()
    test.addCleanup(temporary.cleanup)
    flows = Path(temporary.name)
    for name in names:
        (flows / f"record-{name}.mjs").write_text("// synthetic flow\n")
    test.enterContext(patch("feature_video_flows.FLOWS", flows))
    return flows


def workflow_paths() -> list[str]:
    """Return the path filters that start the Feature video workflow."""
    workflow = (ROOT / ".github" / "workflows" / "feature-video.yml").read_text()
    patterns = []
    for line in workflow.split("\n    paths:\n", 1)[1].splitlines():
        if re.fullmatch(r" +#.*", line):
            continue
        if not (item := re.fullmatch(r" +- '([^']+)'", line)):
            break
        patterns.append(item[1])
    return patterns


def filtered(pattern: str, path: str) -> bool:
    """Match a path the way a workflow path filter does."""
    expression = re.escape(pattern).replace(r"\*\*", ".*").replace(r"\*", "[^/]*")
    return re.fullmatch(expression, path) is not None


class FlowTests(unittest.TestCase):
    def setUp(self) -> None:
        flows = synthetic_flows(self, "alpha", "beta")
        (flows / "alpha-flow.mjs").write_text("// synthetic shared flow\n")

    def test_each_recording_script_names_a_flow(self) -> None:
        self.assertEqual(available_flows(), ["alpha", "beta"])
        self.assertEqual(flow_script("beta"), "tests/browser/record-beta.mjs")

    def test_unknown_or_unsafe_flow_names_are_refused(self) -> None:
        for name in (
            "gamma",
            "../record-alpha",
            "Alpha",
            "record-alpha",
            "alpha.mjs",
            "",
        ):
            with (
                self.subTest(name=name),
                self.assertRaisesRegex(ValueError, "available: alpha, beta"),
            ):
                flow_script(name)

    def test_a_change_records_only_the_flows_it_touches(self) -> None:
        self.assertEqual(changed_flows(["tests/browser/record-beta.mjs"]), ["beta"])
        self.assertEqual(
            changed_flows(["tests/browser/alpha-flow.mjs", "docs/plan.md"]), ["alpha"]
        )
        self.assertEqual(changed_flows(["web/tests/app.test.mjs", "web/srcmap"]), [])
        self.assertEqual(changed_flows(["tests/browser/record-retired.mjs"]), [])

    def test_a_gui_change_records_every_flow(self) -> None:
        # Feature evidence requires a recording for any change under web/src/,
        # and no map says which flows a GUI file appears in.
        self.assertEqual(changed_flows(["web/src/parties.ts"]), ["alpha", "beta"])

    def test_a_misnamed_recording_script_is_reported_not_skipped(self) -> None:
        synthetic_flows(self, "alpha", "Gas_Ticket")
        for select in (available_flows, lambda: changed_flows(None)):
            with self.assertRaisesRegex(ValueError, "record-Gas_Ticket.mjs"):
                select()

    def test_recorder_changes_and_unknown_diffs_record_every_flow(self) -> None:
        for paths in (
            None,
            [".github/workflows/feature-video.yml"],
            ["tests/browser/feature-video.mjs"],
            ["tools/feature_video_flows.py"],
            ["tools/record_feature_video.py"],
            ["tests/browser/owned-browser.mjs"],
            ["tools/owned_lifecycle_browser.py"],
            ["tools/preview_fixture.py"],
            ["tools/check_reference_editing.py"],
            ["tools/fake_model_provider.py"],
        ):
            with self.subTest(paths=paths):
                self.assertEqual(changed_flows(paths), ["alpha", "beta"])

    def test_every_change_that_selects_a_flow_starts_the_workflow(self) -> None:
        patterns = workflow_paths()
        self.assertIn("web/src/**", patterns)
        for path in (
            *sorted(RECORDER),
            "web/src/parties.ts",
            "web/src/trading/ticket.ts",
            "tests/browser/record-alpha.mjs",
            "tests/browser/alpha-flow.mjs",
        ):
            with self.subTest(path=path):
                self.assertTrue(any(filtered(item, path) for item in patterns))

    def test_the_repository_registers_the_party_revision_flow(self) -> None:
        with patch(
            "feature_video_flows.FLOWS",
            Path(__file__).resolve().parent / "browser",
        ):
            flows = available_flows()
            self.assertIn("party-revision", flows)
            self.assertIn("crude-parcel-costs", flows)


class TimelineTests(unittest.TestCase):
    def test_recording_requires_the_exact_repository_node_version(self) -> None:
        expected = (
            "v"
            + (Path(__file__).resolve().parents[1] / ".node-version")
            .read_text()
            .strip()
        )
        with patch(
            "record_feature_video.subprocess.check_output", return_value=expected
        ):
            self.assertEqual(require_node(), expected)
        with (
            patch(
                "record_feature_video.subprocess.check_output", return_value="v0.0.0"
            ),
            self.assertRaisesRegex(ValueError, "Use Node"),
        ):
            require_node()

    def test_elapsed_time_and_captions_are_preserved(self) -> None:
        concat, captions = timeline_inputs(
            {
                "duration": 32.5,
                "frames": [
                    {"file": "frame-0000.jpg", "at": 0},
                    {"file": "frame-0001.jpg", "at": 12.25},
                ],
                "captions": [
                    {"text": "Create an entity.", "at": 0},
                    {"text": "Saved.", "at": 20.5},
                ],
            }
        )
        self.assertIn("duration 12.250000", concat)
        self.assertIn("duration 20.250000", concat)
        self.assertIn("00:00:00.000 --> 00:00:20.500\nCreate an entity.", captions)
        self.assertIn("00:00:20.500 --> 00:00:32.500\nSaved.", captions)
        self.assertTrue(concat.endswith("file 'frame-0001.jpg'\n"))

    def test_invalid_or_incomplete_recordings_are_refused(self) -> None:
        valid = {
            "duration": 31,
            "frames": [{"file": "frame-0000.jpg", "at": 0}],
            "captions": [{"text": "Saved.", "at": 0}],
        }
        for change in (
            {"duration": 29},
            {"duration": 91},
            {"duration": float("nan")},
            {"frames": []},
            {"captions": []},
            {"frames": [{"file": "../private.jpg", "at": 0}]},
            {"frames": [{"file": "frame-0000.jpg", "at": -1}]},
            {"captions": [{"text": "<script>", "at": 0}]},
            {"captions": [{"text": "Saved.", "at": 32}]},
        ):
            with self.subTest(change=change), self.assertRaises(ValueError):
                timeline_inputs(cast(Timeline, {**valid, **change}))

    def test_unconfirmed_shutdown_retains_frames_with_the_owned_database(self) -> None:
        synthetic_flows(self, "alpha")
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            args = argparse.Namespace(
                dotnet=root / "dotnet",
                browser=root / "chrome",
                pg_bin=root,
                flow="alpha",
            )

            def unresolved(*arguments: object, **_keywords: object) -> None:
                self.assertEqual(arguments[6], "tests/browser/record-alpha.mjs")
                frames = Path(cast(dict[str, str], arguments[5])["frames"])
                (frames / "frame-0000.jpg").write_bytes(b"synthetic capture")
                cast(list[object], arguments[4]).append(object())
                raise RuntimeError("Owned process cleanup is incomplete")

            def owned(
                checks: Callable[[Callable[[str], str], dict[str, object]], None],
                cleanup_ready: Callable[[], bool],
                **_keywords: object,
            ) -> None:
                try:
                    checks(lambda _sql: str(root), {"catalogId": "synthetic"})
                finally:
                    self.assertFalse(cleanup_ready())

            with (
                patch.dict(os.environ),
                patch("record_feature_video.subprocess.run"),
                patch("owned_lifecycle_browser.build_assets"),
                patch("preview_fixture.trading_fixture", return_value="fixture"),
                patch("preview_fixture.catalogue_fixture", return_value="fixture"),
                patch("owned_lifecycle_browser.run", side_effect=unresolved),
                patch("check_reference_editing.main", side_effect=owned),
                self.assertRaisesRegex(RuntimeError, "cleanup is incomplete"),
            ):
                capture(args, root / "output")
            self.assertEqual(
                (root / "feature-frames/frame-0000.jpg").read_bytes(),
                b"synthetic capture",
            )
            self.assertFalse((root / "output").exists())


class AssistantProviderTests(unittest.TestCase):
    """The recorded assistant is answered by a loopback fake, never a real provider."""

    def record(self, flow: str, browser: Callable[..., None]) -> None:
        """Capture ``flow`` with ``browser`` standing in for the owned API and page."""
        flows = synthetic_flows(self, "alpha", "beta")
        self.enterContext(
            patch("record_feature_video.ASSISTANT_FLOWS", frozenset({"alpha"}))
        )
        root = flows / flow
        root.mkdir()
        (root / "output").mkdir()

        def owned(
            checks: Callable[[Callable[[str], str], dict[str, object]], None],
            **_keywords: object,
        ) -> None:
            checks(lambda _sql: str(root), {"catalogId": "synthetic"})

        with (
            patch.dict(os.environ),
            patch("record_feature_video.subprocess.run"),
            patch("record_feature_video.encode", return_value=31.0),
            patch("owned_lifecycle_browser.build_assets"),
            patch("preview_fixture.trading_fixture", return_value="fixture"),
            patch("preview_fixture.catalogue_fixture", return_value="fixture"),
            patch("owned_lifecycle_browser.run", side_effect=browser),
            patch("check_reference_editing.main", side_effect=owned),
        ):
            capture(
                argparse.Namespace(
                    dotnet=root / "dotnet",
                    browser=root / "chrome",
                    pg_bin=root,
                    flow=flow,
                    ffmpeg=root / "ffmpeg",
                    ffprobe=root / "ffprobe",
                ),
                root / "output",
            )

    @staticmethod
    def post(url: str, body: object) -> str:
        """Send one synthetic request to a loopback listener."""
        request = Request(url, json.dumps(body).encode(), method="POST")
        with urlopen(request, timeout=5) as response:
            return response.read().decode()

    def test_an_assistant_flow_is_answered_as_it_scripts(self) -> None:
        reached: list[str] = []

        def browser(*_arguments: object, **options: object) -> None:
            environment = cast(dict[str, str], options["api_environment"])
            endpoint = environment["OPENETRM_PROVIDER_CHECK_ENDPOINT"]
            self.assertRegex(endpoint, r"^http://127\.0\.0\.1:\d+$")
            for name in ("http_proxy", "https_proxy", "HTTPS_PROXY", "ALL_PROXY"):
                self.assertRegex(environment[name], r"^http://127\.0\.0\.1:\d+$")
                self.assertNotEqual(environment[name], endpoint)
            self.assertEqual(environment["NO_PROXY"], "")
            self.post(f"{options['provider']}/respond", [{"text": "Scripted answer."}])
            answer = self.post(endpoint, {"model": "synthetic-model"})
            self.assertIn("Scripted answer.", answer)
            reached.append(endpoint)

        self.record("alpha", browser)
        self.assertEqual(len(reached), 1)
        with self.assertRaises(OSError):
            self.post(reached[0], {"model": "synthetic-model"})

    def test_other_flows_have_no_provider(self) -> None:
        seen: list[dict[str, object]] = []
        self.record("beta", lambda *_arguments, **options: seen.append(options))
        self.assertEqual(len(seen), 1)
        self.assertNotIn("provider", seen[0])
        self.assertNotIn("api_environment", seen[0])

    def test_a_recording_with_a_stray_or_missing_request_is_refused(self) -> None:
        def unused(*_arguments: object, **options: object) -> None:
            self.post(f"{options['provider']}/respond", [{"text": "Never asked for."}])

        def unscripted(*_arguments: object, **options: object) -> None:
            environment = cast(dict[str, str], options["api_environment"])
            with self.assertRaises(HTTPError):
                self.post(environment["OPENETRM_PROVIDER_CHECK_ENDPOINT"], {})

        def strayed(*_arguments: object, **options: object) -> None:
            environment = cast(dict[str, str], options["api_environment"])
            with self.assertRaises(OSError):
                self.post(environment["HTTPS_PROXY"], {})

        for browser in (unused, unscripted, strayed):
            with (
                self.subTest(browser=browser.__name__),
                self.assertRaisesRegex(RuntimeError, "fake provider"),
            ):
                self.record("alpha", browser)

    def test_a_failed_flow_keeps_its_own_error(self) -> None:
        def failed(*_arguments: object, **options: object) -> None:
            self.post(f"{options['provider']}/respond", [{"text": "Not reached."}])
            raise RuntimeError("The browser check failed")

        with self.assertRaisesRegex(RuntimeError, "The browser check failed"):
            self.record("alpha", failed)

    def test_every_assistant_flow_has_a_recording_script(self) -> None:
        self.assertTrue(ASSISTANT_FLOWS)
        self.assertLessEqual(ASSISTANT_FLOWS, set(available_flows()))


class PublicationTests(unittest.TestCase):
    def setUp(self) -> None:
        temporary = tempfile.TemporaryDirectory()
        self.addCleanup(temporary.cleanup)
        self.root = Path(temporary.name)
        self.output = self.root / "evidence"
        executable = str(Path(sys.executable).resolve())
        arguments = ["record_feature_video.py", "--output", str(self.output)]
        for name in ("dotnet", "browser", "ffmpeg", "ffprobe", "pg-bin"):
            arguments.extend(["--" + name, executable])
        self.arguments = arguments
        synthetic_flows(self, "alpha")
        self.enterContext(patch.object(sys, "argv", [*arguments, "--flow", "alpha"]))
        self.enterContext(
            patch("record_feature_video.require_node", return_value="synthetic")
        )
        self.source = self.enterContext(patch("record_feature_video.source_identity"))
        self.source.return_value = {
            "commit": "synthetic",
            "dirty": False,
            "sourceSha256": "before",
        }
        self.versions = self.enterContext(
            patch("record_feature_video.subprocess.check_output")
        )
        self.versions.return_value = b"synthetic version\n"
        self.capture = self.enterContext(patch("record_feature_video.capture"))
        self.capture.side_effect = self.captured

    def captured(self, _args: argparse.Namespace, output: Path) -> None:
        """Model completed capture so tests exercise the real publication boundary."""
        (output / "duration.json").write_text("31")
        (output / "feature.mp4").write_bytes(b"synthetic media")

    def test_source_change_prevents_publication(self) -> None:
        before = self.source.return_value
        self.source.side_effect = [before, {**before, "sourceSha256": "after"}]
        with self.assertRaisesRegex(RuntimeError, "Source changed during recording"):
            main()
        self.capture.assert_called_once()
        self.assertEqual(list(self.root.iterdir()), [])

    def test_capture_failure_discards_staged_evidence(self) -> None:
        def incomplete(args: argparse.Namespace, output: Path) -> None:
            self.captured(args, output)
            raise RuntimeError("Owned process cleanup is incomplete")

        self.capture.side_effect = incomplete
        with self.assertRaisesRegex(RuntimeError, "cleanup is incomplete"):
            main()
        self.assertEqual(list(self.root.iterdir()), [])

    def test_missing_tool_provenance_prevents_publication(self) -> None:
        self.versions.side_effect = OSError("Tool version unavailable")
        with self.assertRaisesRegex(OSError, "Tool version unavailable"):
            main()
        self.capture.assert_called_once()
        self.assertEqual(list(self.root.iterdir()), [])

    def test_the_manifest_names_the_recorded_flow(self) -> None:
        main()
        manifest = json.loads((self.output / "manifest.json").read_text())
        self.assertEqual(manifest["scenario"], "alpha")
        self.assertEqual(self.capture.call_args.args[0].flow, "alpha")

    def test_a_missing_or_unknown_flow_is_refused_before_capture(self) -> None:
        for flow in ([], ["--flow", "unregistered-flow"]):
            with self.subTest(flow=flow):
                with (
                    patch.object(sys, "argv", [*self.arguments, *flow]),
                    patch("sys.stderr"),
                    self.assertRaises(SystemExit) as refused,
                ):
                    main()
                self.assertEqual(refused.exception.code, 2)
                self.capture.assert_not_called()
                self.assertEqual(list(self.root.iterdir()), [])

    def test_existing_evidence_is_preserved_without_starting_capture(self) -> None:
        self.output.mkdir()
        evidence = self.output / "feature.mp4"
        evidence.write_bytes(b"previously verified evidence")
        with patch("sys.stderr"), self.assertRaises(SystemExit) as refused:
            main()
        self.assertEqual(refused.exception.code, 2)
        self.capture.assert_not_called()
        self.assertEqual(evidence.read_bytes(), b"previously verified evidence")
        self.assertEqual(list(self.root.iterdir()), [self.output])
        self.assertEqual(list(self.output.iterdir()), [evidence])


if __name__ == "__main__":
    unittest.main()
