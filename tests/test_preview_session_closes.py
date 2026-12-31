"""Built-in preview frames become recorded closes, including after one of their curves has run out of contracts."""

import sys
import unittest
from copy import deepcopy
from pathlib import Path
from unittest.mock import patch

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / "tools"))
import interval_curve_fixture
import ppa_fixture
import preview_fixture
import seed_lifecycle_demo
import seed_session_closes
from seed_preview_positions import EXECUTIONS

CAPACITY = "test_capacity_period"


class Recorder:
    """The sessions published and the closes recorded, in place of the owned database."""

    def __init__(self) -> None:
        """Start with nothing published or recorded."""
        self.sessions: dict[str, list[dict]] = {}
        self.closes: dict[str, tuple[str, int, dict]] = {}

    def publish(
        self,
        _query: object,
        _manifest: dict,
        code: str,
        _name: str,
        versions: list[dict],
        **_: object,
    ) -> None:
        self.sessions[code] = versions

    def record(
        self,
        _query: object,
        _manifest: dict,
        code: str,
        version: int,
        frame: dict,
        *_: object,
        **__: object,
    ) -> str:
        self.closes[frame["at"]] = (code, version, frame)
        return f"close-{frame['at']}"

    def session_curves(self, at: str) -> set[str]:
        """Return the curves of the session version the close at this instant was recorded under."""
        code, version, _ = self.closes[at]
        return set(self.sessions[code][version - 1]["curves"])


class PpaPreviewCloseTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls) -> None:
        inputs = interval_curve_fixture.prepare(
            *preview_fixture.fixture(ROOT, publish_clocks=False)
        )
        cls.prepared = ppa_fixture.prepare(*inputs)[3]

    def setUp(self) -> None:
        self.manifest = deepcopy(self.prepared)
        self.recorder = Recorder()
        for name, replacement in (
            ("publish_session", self.recorder.publish),
            ("record_close", self.recorder.record),
        ):
            patcher = patch.object(seed_session_closes, name, replacement)
            patcher.start()
            self.addCleanup(patcher.stop)

    def test_every_trading_day_of_the_example_has_a_recorded_close(self) -> None:
        seed_session_closes.seed(lambda _sql: "", self.manifest)
        days = [f"{day}T16:00:00Z" for day, *_ in EXECUTIONS]
        self.assertIn(self.manifest["example"]["at"], days)
        self.assertLessEqual(set(days), set(self.recorder.closes))

    def test_only_the_capacity_curve_leaves_the_session_once_its_price_is_published(
        self,
    ) -> None:
        seed_session_closes.seed(lambda _sql: "", self.manifest)
        # Its one contract expires at 12:00 on 16 December, when its fixing is published.
        before = self.recorder.session_curves("2020-12-15T16:00:00Z")
        fixing = self.manifest["intervalCurves"]["capacityFixing"]
        for day in ("16", "17", "18"):
            with self.subTest(day=day):
                at = f"2020-12-{day}T16:00:00Z"
                self.assertEqual(before - self.recorder.session_curves(at), {CAPACITY})
                self.assertIn(fixing, self.recorder.closes[at][2]["observationIds"])

    def test_the_end_of_day_session_does_not_list_the_expired_capacity_curve(
        self,
    ) -> None:
        seed_lifecycle_demo.finish_market(
            lambda sql: "[]" if "jsonb_agg" in sql else "", self.manifest, "baseline"
        )
        seed_lifecycle_demo.install_close(lambda _sql: "", self.manifest)
        listed = self.recorder.session_curves(self.manifest["eodDemo"]["at"])
        self.assertIn("local_power", listed)
        self.assertNotIn(CAPACITY, listed)

    def test_a_frame_missing_a_live_curves_contracts_is_not_recorded(self) -> None:
        at = self.manifest["example"]["at"]
        frame = next(f for f in self.manifest["frames"] if f["at"] == at)
        frame["curveContracts"]["local_power"] = []
        seed_session_closes.seed(lambda _sql: "", self.manifest)
        self.assertNotIn(at, self.recorder.closes)
        self.assertNotIn("closeId", frame)


if __name__ == "__main__":
    unittest.main()
