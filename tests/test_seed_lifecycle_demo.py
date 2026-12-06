"""Seed safety and receipt reconciliation without a database or network."""
import json
from pathlib import Path
import sys
import tempfile
import unittest
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1]/'tools'))
import curve_shock_backfill
import preview_client
import run_preview
from seed_lifecycle_demo import DemoCommands, finish_market, install_close


class Client:
    def __init__(self, *_):
        self.calls = []
        self.accepted = {'tradeId':'synthetic-trade'}

    def bootstrap(self):
        self.calls.append(('bootstrap', None))

    def call(self, path, body=None):
        self.calls.append((path, body))
        if path == 'health':
            return {'mode':'local-synthetic-preview', 'runId':'synthetic-run'}
        if path.endswith('/status'):
            return self.accepted
        if path == 'profile':
            return {}
        return {'tradeId':'synthetic-trade'}


class SeedReceipts(unittest.TestCase):
    def test_health_is_checked_before_starting_a_session(self):
        client = Client()
        with tempfile.TemporaryDirectory() as root, patch('seed_lifecycle_demo.PreviewClient', return_value=client):
            with self.assertRaisesRegex(ValueError, 'does not match'):
                DemoCommands('http://127.0.0.1:1', 'baseline', Path(root), 'another-run')
        self.assertEqual(client.calls, [('health', None)])

    def test_accepted_booking_replays_by_status_after_a_new_session(self):
        with tempfile.TemporaryDirectory() as root, patch('seed_lifecycle_demo.PreviewClient', Client):
            a = DemoCommands('http://127.0.0.1:1', 'exchange', Path(root), 'synthetic-run')
            body = {'operationId':'synthetic-operation', 'snapshotId':'original-session-frame'}
            first = a.write('option', 'options/book', body)
            b = DemoCommands('http://127.0.0.1:1', 'exchange', Path(root), 'synthetic-run')
            self.assertEqual(b.write('option', 'options/book', {**body, 'snapshotId':'new-session-frame'}), first)
            self.assertEqual([p for p, _ in b.client.calls if p.startswith('options/')], ['options/status'])

    def test_missing_status_cannot_replace_an_unresolved_requests_source(self):
        with tempfile.TemporaryDirectory() as root, patch('seed_lifecycle_demo.PreviewClient', Client):
            a = DemoCommands('http://127.0.0.1:1', 'baseline', Path(root), 'synthetic-run')
            body = {'operationId':'synthetic-operation', 'snapshotId':'original-session-frame'}
            a.write('gas', 'gas/composition/book', body)
            b = DemoCommands('http://127.0.0.1:1', 'baseline', Path(root), 'synthetic-run')
            b.client.accepted = {'found':False}
            changed = {**body, 'snapshotId':'new-session-frame'}
            with self.assertRaisesRegex(RuntimeError, 'unresolved'):
                b.write('gas', 'gas/composition/book', changed)
            self.assertEqual(b.client.calls[-1], ('gas/composition/status', {'operationId':'synthetic-operation'}))
            self.assertEqual(b.saved['gas']['body'], body)

    def test_configuration_retries_preserve_the_original_timed_body(self):
        with tempfile.TemporaryDirectory() as root, patch('seed_lifecycle_demo.PreviewClient', Client):
            a = DemoCommands('http://127.0.0.1:1', 'baseline', Path(root), 'synthetic-run')
            body = {'schedule':{'requestId':'synthetic-operation', 'dueAt':'2026-12-03T00:00:00Z'}}
            a.write('sweep', 'lifecycle/sweeps/enroll', body)
            b = DemoCommands('http://127.0.0.1:1', 'baseline', Path(root), 'synthetic-run')
            b.write('sweep', 'lifecycle/sweeps/enroll', {'schedule':{'dueAt':'2026-12-04T00:00:00Z'}})
            self.assertEqual(b.client.calls[-1], ('lifecycle/sweeps/enroll', body))

    def test_another_actor_cannot_reuse_a_saved_seed_command_name(self):
        with tempfile.TemporaryDirectory() as root, patch('seed_lifecycle_demo.PreviewClient', Client):
            a = DemoCommands('http://127.0.0.1:1', 'exchange', Path(root), 'synthetic-run')
            body = {'operationId':'synthetic-operation', 'snapshotId':'original-session-frame'}
            a.write('option', 'options/book', body)
            b = DemoCommands('http://127.0.0.1:1', 'exchange', Path(root), 'synthetic-run')
            with self.assertRaisesRegex(ValueError, 'plan changed'):
                b.write('option', 'options/book', body, actor='another-actor')
            self.assertFalse(any(path.startswith('options/') for path, _ in b.client.calls))


class SeedFramesAndBackfillTarget(unittest.TestCase):
    def manifest(self, example):
        if example == 'baseline':
            frames = [
                {'at': '2020-12-18T16:00:00Z', 'observationIds': ['00000000-0000-0000-0000-000000000001'],
                 'curveContracts': {'future': ['50000000-0000-0000-0000-000000000001']},
                 'closeId': 'c0000000-0000-0000-0000-000000000018'},
                {'at': '2021-01-15T08:00:00Z', 'observationIds': ['00000000-0000-0000-0000-000000000002'],
                 'curveContracts': {'future': ['50000000-0000-0000-0000-000000000001']},
                 'closeId': 'c0000000-0000-0000-0000-000000000015'},
            ]
        else:
            frames = [
                {'at': '2026-10-16T16:00:00Z', 'observationIds': ['00000000-0000-0000-0000-000000000001'],
                 'curveContracts': {'nymex_ng': ['50000000-0000-0000-0000-000000000001']}},
            ]
        return {
            'catalogId': '40000000-0000-0000-0000-000000000001',
            'revisionId': '60000000-0000-0000-0000-000000000001',
            'referenceCatalogId': '10000000-0000-0000-0000-000000000001',
            'referenceRevisionId': '20000000-0000-0000-0000-000000000001',
            'tenantId': 'b0000000-0000-0000-0000-000000000001',
            'workspaceId': 'b1000000-0000-0000-0000-000000000001',
            'frames': frames,
            'example': {'at': frames[0]['at'], 'curve': 'local_power'},
            'inputMarkets': [],
        }

    def query_stub(self, sql):
        if 'jsonb_agg(id ORDER BY id)' in sql:
            return json.dumps(['00000000-0000-0000-0000-000000000099'])
        if 'jsonb_object_agg' in sql:
            return '{}'
        return ''

    def test_finish_market_keeps_a_single_initial_frame_on_the_source_day(self):
        for example, day in (('baseline', '2020-12-18'), ('exchange', '2026-10-16')):
            with self.subTest(example=example):
                manifest = self.manifest(example)
                finish_market(self.query_stub, manifest, example)
                workspace_frames = [{'id': f.get('closeId') or f'work-{i}', 'at': f['at']}
                                    for i, f in enumerate(manifest['frames'])]
                workspace = {'frames': workspace_frames, 'initialFrameIds': [f['id'] for f in workspace_frames]}
                selected = preview_client.initial_frame(workspace, day)
                self.assertEqual(selected['at'], day + 'T16:00:00Z')

    def test_install_close_assigns_close_id_on_every_recorded_eod_frame(self):
        for example in ('baseline', 'exchange'):
            with self.subTest(example=example):
                manifest = self.manifest(example)
                finish_market(self.query_stub, manifest, example)
                recorded = []
                def fake_record(_query, _manifest, code, version, frame, retained=()):
                    cid = f'eod-close-{len(recorded) + 1}'
                    recorded.append((code, version, frame['at'], cid))
                    return cid
                with patch('seed_session_closes.publish_session'), patch('seed_session_closes.record_close', side_effect=fake_record):
                    install_close(self.query_stub, manifest)
                for at in manifest['eodDemo']['closeAts']:
                    eod_frames = [f for f in manifest['frames'] if f['at'] == at]
                    self.assertEqual(len(eod_frames), 1)
                    self.assertIn('closeId', eod_frames[0])
                self.assertEqual(manifest['eodDemo']['closeId'], recorded[-1][3])

    def test_example_frame_picks_exact_example_instant_over_later_eod_and_fixing_closes(self):
        frames = [
            {'id': 'dec18', 'at': '2020-12-18T16:00:00+00:00', 'businessDate': '2020-12-18',
             'close': {'session': 'demo_close_1600', 'sessionVersion': 1, 'businessDate': '2020-12-18', 'replacedBy': None}},
            {'id': 'jan31', 'at': '2021-01-31T08:00:00+00:00', 'businessDate': '2021-01-31',
             'close': {'session': 'demo_close_0800', 'sessionVersion': 1, 'businessDate': '2021-01-31', 'replacedBy': None}},
            {'id': 'feb01', 'at': '2021-02-01T16:00:00+00:00', 'businessDate': '2021-02-01',
             'close': {'session': 'demo_eod', 'sessionVersion': 1, 'businessDate': '2021-02-01', 'replacedBy': None}},
        ]
        workspace = {'frames': frames, 'initialFrameIds': [f['id'] for f in frames]}
        class WorkspaceClient:
            def __init__(self):
                self.calls = []
            def call(self, path, body=None):
                self.calls.append(path)
                if path == 'workspace':
                    return workspace
                raise AssertionError(f'Unexpected call: {path}')
        client = WorkspaceClient()
        selected = preview_client.example_frame(client, '2020-12-18T16:00:00Z')
        self.assertEqual(selected['id'], 'dec18')
        self.assertEqual(client.calls, ['workspace'])

    def test_example_frame_uses_explicit_chosen_session_when_demo_close_is_unlisted(self):
        frames = [
            {'id': 'uk', 'at': '2020-12-18T16:30:00+00:00', 'businessDate': '2020-12-18',
             'close': {'session': 'uk_close', 'sessionVersion': 1, 'businessDate': '2020-12-18', 'replacedBy': None}},
            {'id': 'nyc-old', 'at': '2020-12-18T21:00:00+00:00', 'businessDate': '2020-12-18',
             'close': {'session': 'nyc_close', 'sessionVersion': 1, 'businessDate': '2020-12-18', 'replacedBy': 'nyc-live'}},
            {'id': 'nyc-live', 'at': '2020-12-18T21:00:00+00:00', 'businessDate': '2020-12-18',
             'close': {'session': 'nyc_close', 'sessionVersion': 1, 'businessDate': '2020-12-18', 'replacedBy': None}},
            {'id': 'feb01', 'at': '2021-02-01T16:00:00+00:00', 'businessDate': '2021-02-01',
             'close': {'session': 'demo_eod', 'sessionVersion': 1, 'businessDate': '2021-02-01', 'replacedBy': None}},
        ]
        workspace = {'frames': frames, 'initialFrameIds': ['feb01']}
        class RegionalClient:
            def call(self, path, body=None):
                if path == 'workspace':
                    return workspace
                if path == 'close-sessions/choice':
                    return {'session': 'nyc_close'}
                raise AssertionError(f'Unexpected call: {path}')
        selected = preview_client.example_frame(RegionalClient(), '2020-12-18T16:00:00Z')
        self.assertEqual(selected['id'], 'nyc-live')

    def test_example_frame_refuses_missing_or_ambiguous_targets_without_fallback(self):
        for mode in ('duplicate_exact', 'no_choice', 'ambiguous_choice', 'missing_choice_day', 'non_utc'):
            with self.subTest(mode=mode):
                if mode == 'duplicate_exact':
                    workspace = {
                        'frames': [{'id': 'a', 'at': '2020-12-18T16:00:00Z'}, {'id': 'b', 'at': '2020-12-18T16:00:00+00:00'}],
                        'initialFrameIds': ['a', 'b'],
                    }
                    choice = {'session': None}
                    target = '2020-12-18T16:00:00Z'
                elif mode == 'no_choice':
                    workspace = {
                        'frames': [{'id': 'feb01', 'at': '2021-02-01T16:00:00Z'}],
                        'initialFrameIds': ['feb01'],
                    }
                    choice = {'session': None}
                    target = '2020-12-18T16:00:00Z'
                elif mode == 'ambiguous_choice':
                    workspace = {
                        'frames': [
                            {'id': 'a', 'at': '2020-12-18T21:00:00Z', 'close': {'session': 'nyc_close', 'businessDate': '2020-12-18', 'replacedBy': None}},
                            {'id': 'b', 'at': '2020-12-18T21:00:00Z', 'close': {'session': 'nyc_close', 'businessDate': '2020-12-18', 'replacedBy': None}},
                        ],
                        'initialFrameIds': [],
                    }
                    choice = {'session': 'nyc_close'}
                    target = '2020-12-18T16:00:00Z'
                elif mode == 'missing_choice_day':
                    workspace = {
                        'frames': [{'id': 'feb01', 'at': '2021-02-01T16:00:00Z', 'close': {'session': 'nyc_close', 'businessDate': '2021-02-01', 'replacedBy': None}}],
                        'initialFrameIds': [],
                    }
                    choice = {'session': 'nyc_close'}
                    target = '2020-12-18T16:00:00Z'
                else:
                    workspace = {'frames': [], 'initialFrameIds': []}
                    choice = {'session': None}
                    target = '2020-12-18T16:00:00-05:00'
                class RefusalClient:
                    def call(self, path, body=None):
                        return workspace if path == 'workspace' else choice
                with self.assertRaises(ValueError):
                    preview_client.example_frame(RefusalClient(), target)

    def test_demo_curve_shock_backfill_targets_the_example_close_not_the_eod_close(self):
        frames = [
            {'id': 'dec18', 'at': '2020-12-18T16:00:00+00:00', 'businessDate': '2020-12-18',
             'close': {'session': 'demo_close_1600', 'sessionVersion': 1, 'businessDate': '2020-12-18', 'replacedBy': None}},
            {'id': 'feb01', 'at': '2021-02-01T16:00:00+00:00', 'businessDate': '2021-02-01',
             'close': {'session': 'demo_eod', 'sessionVersion': 1, 'businessDate': '2021-02-01', 'replacedBy': None}},
        ]
        workspace = {'frames': frames, 'initialFrameIds': ['dec18', 'feb01']}
        class RiskClient:
            def __init__(self, _url):
                pass
            def bootstrap(self):
                return {}
            def call(self, path, body=None):
                if path == 'profile':
                    return {}
                if path == 'workspace':
                    return workspace
                raise AssertionError(f'Unexpected call: {path}')
        captured = {}
        def fake_backfill(url, snapshot_id, ticks, reason, record):
            captured.update(url=url, snapshot_id=snapshot_id, ticks=ticks, reason=reason, record=record)
            return {'recorded': [{'label': 'future'}], 'keptWithRevisions': [], 'customNeedingAmount': []}
        manifest = {'example': {'at': '2020-12-18T16:00:00Z', 'curve': 'local_power'}}
        with patch('preview_client.PreviewClient', RiskClient), patch('curve_shock_backfill.backfill', side_effect=fake_backfill):
            result = run_preview.seed_demo_curve_shocks('http://127.0.0.1:1', manifest)
        self.assertEqual(captured['snapshot_id'], 'dec18')
        self.assertEqual(captured['ticks'], 1)
        self.assertTrue(captured['record'])
        self.assertEqual(len(result['recorded']), 1)

    def test_curve_shock_seed_uses_curve_edit_authority(self) -> None:
        owner = {"kind": "native", "curveVersionId": "synthetic-curve"}
        writes = []

        class SettingsClient:
            def __init__(self, _url: str) -> None:
                self.profile = None

            def bootstrap(self) -> dict:
                return {}

            def call(self, path: str, body: dict | None = None) -> dict:
                if path == "profile":
                    assert body is not None
                    self.profile = body["profile"]
                    return {}
                if path == "portfolio/risk/catalog":
                    return {
                        "scenarioTargets": [
                            {
                                "shockDefault": {
                                    "sources": [
                                        {"owner": owner, "default": None},
                                        {"owner": owner, "default": None},
                                    ]
                                }
                            }
                        ]
                    }
                if path == "curve-shock-defaults/record-first":
                    if self.profile != "editor":
                        raise PermissionError(
                            "Recording risk settings requires curve-edit authority."
                        )
                    writes.append(body)
                    return {
                        "recorded": [owner],
                        "keptWithRevisions": [],
                        "customNeedingAmount": [],
                    }
                raise AssertionError(f"Unexpected call: {path}")

        with patch("curve_shock_backfill.PreviewClient", SettingsClient):
            result = curve_shock_backfill.backfill(
                "http://127.0.0.1:1",
                "synthetic-close",
                3,
                "Explicit synthetic policy",
                True,
            )
        self.assertEqual(result["recorded"], [owner])
        self.assertEqual(len(writes), 1)
        self.assertEqual(writes[0]["owners"], [owner])
        self.assertEqual(writes[0]["ticks"], 3)
        self.assertEqual(writes[0]["snapshotId"], "synthetic-close")


if __name__ == '__main__':
    unittest.main()
