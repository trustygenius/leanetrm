"""Behavior checks for the demo contract-date guard and the panels it leaves out."""
from datetime import datetime
import json
from pathlib import Path
import re
import sys
import unittest

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / 'tools'))
from custom_curve_fixture import prepare
from demo_date_plan import verify_instrument_dates
from ppa_fixture import prepare as prepare_ppa
import interval_curve_fixture
import ppa_fixture
import preview_fixture

PILLARS = ['2021-01-18', '2021-06-18']
PLAN = {
    'schedules': [{'definition': {'symbol': 'oe.rate_pillars', 'dates': PILLARS}}],
    'mappings': [
        {'code': 'gas_delivery', 'contracts': [{'start': '2021-01-01', 'end': '2021-02-01', 'lastTradingAt': '2020-12-28T15:30:00+00:00'}]},
        {'code': 'forward_delivery', 'contracts': [{'start': '2021-01-01', 'end': '2021-02-01', 'lastTradingAt': '2021-02-01T00:00:00+00:00'}]},
    ],
}
MAPPED = {'id': 'plan-future', 'kind': 'future', 'delivery_from': '2021-01-01', 'delivery_to': '2021-02-01', 'expiry_at': '2020-12-28T15:30:00+00:00'}
UNMAPPED = {'id': 'panel-future', 'kind': 'future', 'delivery_from': '2020-11-01', 'delivery_to': '2020-12-01', 'expiry_at': '2020-10-28T15:30:00+00:00'}


def verify(rows, *outside_plan):
    def query(sql):
        return json.dumps(rows if 'market_data.contracts' in sql else PILLARS)
    return verify_instrument_dates(query, PLAN, 'catalog', 'revision', *outside_plan)


class VerifyInstrumentDatesTests(unittest.TestCase):
    def test_refuses_a_contract_with_no_source_mapping(self):
        with self.assertRaisesRegex(ValueError, 'no source mapping: panel-future'):
            verify([MAPPED, UNMAPPED])

    def test_declaring_one_contract_outside_the_plan_covers_only_that_contract(self):
        self.assertEqual(verify([MAPPED, UNMAPPED], ['panel-future']), 1)
        other = {**UNMAPPED, 'id': 'undeclared-future'}
        with self.assertRaisesRegex(ValueError, 'no source mapping: undeclared-future'):
            verify([MAPPED, UNMAPPED, other], ['panel-future'])

    def test_refuses_a_revision_with_only_contracts_outside_the_plan(self):
        with self.assertRaisesRegex(ValueError, 'no contracts'):
            verify([UNMAPPED], ['panel-future'])


class CustomCurveFixtureTests(unittest.TestCase):
    MARKET = "INSERT INTO market_data.contracts VALUES('c','plan-future');UPDATE ref_data.revisions SET a=1;UPDATE market_data.revisions SET b=1;COMMIT;"

    def test_declares_exactly_the_contracts_it_adds(self) -> None:
        for daily_lifecycle in (False, True):
            with self.subTest(daily_lifecycle=daily_lifecycle):
                _, market, manifest = prepare(
                    "",
                    self.MARKET,
                    {"frames": [], "schedules": []},
                    daily_lifecycle=daily_lifecycle,
                    missing_final=True,
                )
                added = re.findall(
                    r"INSERT INTO market_data\.contracts VALUES\('[^']+','[^']+','([^']+)'",
                    market,
                )
                self.assertTrue(added)
                self.assertCountEqual(manifest['contractsOutsideDatePlan'], added)

    def test_leaves_the_published_final_out_of_one_day_only_when_asked(self) -> None:
        final = "f0000000-0000-0000-0000-000000900000"
        for missing_final, expected in ((True, ["2020-12-17"]), (False, [])):
            with self.subTest(missing_final=missing_final):
                _, _, manifest = prepare(
                    "",
                    self.MARKET,
                    {"frames": [], "schedules": []},
                    missing_final=missing_final,
                )
                # The contract's final settlement is published on 28 November 2020.
                without = [
                    frame["at"][:10]
                    for frame in manifest["frames"]
                    if frame["at"] >= "2020-11-28"
                    and final not in frame["observationIds"]
                ]
                self.assertEqual(without, expected)

    def test_has_the_monthly_price_of_each_day_at_every_named_close(self) -> None:
        def prices(closes: tuple[tuple[str, str], ...]) -> tuple[dict, set, dict]:
            _, market, manifest = prepare(
                "",
                self.MARKET,
                {"frames": [], "schedules": []},
                missing_final=False,
                closes=closes,
            )
            rows = re.findall(
                r"observations VALUES\('[^']+','([^']+)','[^']+','(e0000000-0000-0000-0000-00000000(?:10[0-9]{2}))',.*?'daily_settlement','final','([^']+)','[^']+',([0-9.]+),NULL\)",
                market,
            )
            found = {
                (series, datetime.fromisoformat(at)): (value, row)
                for row, series, at, value in rows
            }
            self.assertEqual(len(found), len(rows), "one price at a time")
            return found, {row[0] for row in rows}, manifest

        plain, plain_ids, plain_manifest = prices(())
        regional, regional_ids, regional_manifest = prices(
            (("America/New_York", "16:00"), ("Europe/London", "16:30"))
        )
        self.assertEqual({at.strftime("%H:%M") for _, at in plain}, {"16:00"})
        self.assertEqual(len(regional), 3 * len(plain))
        self.assertEqual(len(regional_ids), 3 * len(plain_ids))
        named = {}
        for frame in regional_manifest["frames"]:
            for instant, again in frame.pop("pricesAtClose").items():
                for pin, later in again.items():
                    named[pin, datetime.fromisoformat(instant)] = later
        for (series, at), (value, pin) in plain.items():
            for close in (at.replace(hour=21), at.replace(minute=30)):
                self.assertEqual(
                    regional[series, close], (value, named.pop((pin, close)))
                )
        self.assertFalse(named)
        self.assertEqual(
            regional_manifest["frames"],
            plain_manifest["frames"],
            "the daily frames keep their own prices",
        )


class PpaFixtureTests(unittest.TestCase):
    MARKET = "UPDATE ref_data.revisions SET a=1;UPDATE market_data.revisions SET b=1;COMMIT;"

    def test_declares_exactly_the_contracts_it_adds_beside_those_already_declared(self):
        manifest = {'frames': [{'observationIds': [], 'curveContracts': {}}], 'intervalCurves': {'capacity': 'synthetic_capacity'},
                    'contractsOutsideDatePlan': ['earlier-fixture-contract']}
        _, market, _, prepared = prepare_ppa('', self.MARKET, '', manifest)
        added = re.findall(r"INSERT INTO market_data\.contracts VALUES\('[^']+','[^']+','([^']+)'", market)
        self.assertEqual(len(added), 3)
        self.assertCountEqual(prepared['contractsOutsideDatePlan'], ['earlier-fixture-contract', *added])
        self.assertEqual(manifest['contractsOutsideDatePlan'], ['earlier-fixture-contract'], 'The caller\'s manifest is left unchanged.')


class ComposedPpaFixtureTests(unittest.TestCase):
    def test_every_contract_the_interval_and_ppa_fixtures_add_is_declared_outside_the_plan(self):
        contracts = lambda sql: re.findall(r"INSERT INTO market_data\.contracts VALUES ?\('[^']+','[^']+','([^']+)'", sql)
        base = preview_fixture.fixture(ROOT)
        inputs = ppa_fixture.prepare(*interval_curve_fixture.prepare(*base))
        added = set(contracts(inputs[1])) - set(contracts(base[1]))
        self.assertGreater(len(added), 3)
        self.assertCountEqual(inputs[3]['contractsOutsideDatePlan'], added)


if __name__ == '__main__':
    unittest.main()
