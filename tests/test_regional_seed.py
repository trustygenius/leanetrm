"""A regional close lists the curves and contracts still live at its own instant, under one session version per curve set."""

import sys
import typing
import unittest
from pathlib import Path
from uuid import UUID, uuid5

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / "tools"))
from regional_seed import (
    DAYS,
    bootstrap_version,
    close_pins,
    july_role,
    live_contracts,
    require_catalogue_period,
    session_versions,
)

CATALOG = UUID("10000000-0000-0000-0000-000000000001")


def command(name: str) -> str:
    """Return the identity a load of this catalog has always given a named command."""
    return str(uuid5(CATALOG, "regional_currency_examples_v1:" + name))


def frames(curves: dict[str, list[str]], *, expired: dict[str, str]) -> list[dict]:
    """Return one frame per seeded day with these primary curves and one regional curve.

    `expired` names the day from which a curve has no live contract.
    """
    every = {curve for day in DAYS for curve in curves[day]} | {"gbp_forward"}
    return [
        {
            "day": day,
            "live": {c for c in every if c not in expired or day < expired[c]},
            "parts": [{"rootCurves": curves[day]}, {"rootCurves": ["gbp_forward"]}],
        }
        for day in DAYS
    ]


class RegionalSessionVersionTests(unittest.TestCase):
    def test_unchanged_curves_keep_the_single_original_version(self) -> None:
        listed = frames({day: ["power", "gas"] for day in DAYS}, expired={})
        self.assertEqual(
            session_versions("nyc_close", listed, command),
            [
                {
                    "effectiveFrom": "2020-07-15",
                    "effectiveTo": "2022-01-01",
                    "curves": ["gas", "gbp_forward", "power"],
                    "saveId": command("nyc_close:save"),
                    "publishId": command("nyc_close:publish"),
                }
            ],
        )

    def test_an_expired_curve_leaves_from_its_first_day_without_it(self) -> None:
        curves = {
            day: ["capacity", "power"] if day < "2020-12-16" else ["power"]
            for day in DAYS
        }
        listed = frames(curves, expired={"capacity": "2020-12-16"})
        first, second = session_versions("uk_close", listed, command)
        # The first version is the one an earlier load saved, so that such a load resumes.
        self.assertEqual(
            (first["effectiveFrom"], first["effectiveTo"]), ("2020-07-15", "2022-01-01")
        )
        self.assertEqual(
            (second["effectiveFrom"], second["effectiveTo"]),
            ("2020-12-16", "2022-01-01"),
        )
        self.assertEqual(set(first["curves"]) - set(second["curves"]), {"capacity"})
        identities = {
            v[key] for v in (first, second) for key in ("saveId", "publishId")
        }
        self.assertEqual(len(identities), 4)
        self.assertEqual(first["saveId"], command("uk_close:save"))

    def test_a_day_without_a_live_curve_is_refused(self) -> None:
        for missing in ("2020-07-15", "2020-12-17"):
            curves = {
                day: ["power"] if day == missing else ["hub", "power"] for day in DAYS
            }
            with (
                self.subTest(day=missing),
                self.assertRaisesRegex(
                    ValueError, f"regional_seed_curve: .*{missing}.*hub"
                ),
            ):
                session_versions("nyc_close", frames(curves, expired={}), command)


class RegionalLiveContractTests(unittest.TestCase):
    def setUp(self) -> None:
        self.curves = {
            "hourly": ["hour-17", "hour-22"],
            "block": ["december", "january"],
        }

    def test_nothing_expired_leaves_every_curve_unchanged(self) -> None:
        self.assertEqual(live_contracts(self.curves, {}), self.curves)

    def test_expired_contracts_leave_and_the_rest_keep_their_order(self) -> None:
        self.assertEqual(
            live_contracts(self.curves, {"hourly": ["hour-17"], "block": ["december"]}),
            {"hourly": ["hour-22"], "block": ["january"]},
        )

    def test_a_contract_leaves_only_the_curves_it_expired_on(self) -> None:
        curves = {"frozen": ["december"], "live_only": ["december", "january"]}
        self.assertEqual(
            live_contracts(curves, {"live_only": ["december"]}),
            {"frozen": ["december"], "live_only": ["january"]},
        )

    def test_a_curve_with_no_live_contract_stays_listed_and_empty(self) -> None:
        live = live_contracts(self.curves, {"hourly": ["hour-17", "hour-22"]})
        self.assertEqual(live["hourly"], [])


class ClosePinTests(unittest.TestCase):
    FRAME: typing.ClassVar[dict] = {
        "observationIds": ["future", "spread"],
        "pricesAtClose": {
            "2020-12-18T16:30:00+00:00": {"future": "future-uk"},
            "2020-12-18T21:00:00+00:00": {"future": "future-nyc"},
        },
    }

    def test_a_close_keeps_the_price_of_its_own_instant(self) -> None:
        for close, future in (
            ("2020-12-18T16:30:00+00:00", "future-uk"),
            ("2020-12-18T16:00:00-05:00", "future-nyc"),
        ):
            with self.subTest(close=close):
                self.assertEqual(close_pins(self.FRAME, close), [future, "spread"])

    def test_a_frame_without_prices_at_the_closes_keeps_its_own(self) -> None:
        frame = {"observationIds": ["future", "spread"]}
        self.assertEqual(
            close_pins(frame, "2020-12-18T16:30:00+00:00"), ["future", "spread"]
        )

    def test_a_close_at_an_instant_the_frame_does_not_name_is_refused(self) -> None:
        with self.assertRaisesRegex(ValueError, "no prices at 2020-12-18T16:45"):
            close_pins(self.FRAME, "2020-12-18T16:45:00+00:00")


class RegionalJulyPriceTests(unittest.TestCase):
    def test_marks_and_parameters_keep_their_role(self) -> None:
        for role in ("trader_mark", "daily_settlement", "parameter"):
            self.assertEqual(july_role(role, []), role)

    def test_a_contract_still_trading_in_july_has_a_live_price_not_a_final(
        self,
    ) -> None:
        self.assertEqual(
            july_role("final_contract_settlement", ["daily_settlement"]),
            "daily_settlement",
        )

    def test_a_price_without_one_live_role_is_refused(self) -> None:
        for role, live in (
            ("final_contract_settlement", []),
            ("final_contract_settlement", ["daily_settlement", "trader_mark"]),
            ("index_fixing", ["trader_mark"]),
        ):
            with (
                self.subTest(role=role, live=live),
                self.assertRaisesRegex(ValueError, "regional_seed_source: .*July"),
            ):
                july_role(role, live)


class RegionalRetirementTests(unittest.TestCase):
    def test_the_latest_version_of_an_unchanged_bootstrap_session_is_retired(
        self,
    ) -> None:
        original = {"calendar": "test_utc_every_day", "cutoff": "16:00"}
        self.assertEqual(bootstrap_version([{"version": 1, **original}]), 1)
        self.assertEqual(
            bootstrap_version([{"version": v, **original} for v in (1, 2)]), 2
        )

    def test_a_session_given_another_clock_is_not_a_bootstrap_session(self) -> None:
        first = {"version": 1, "calendar": "test_utc_every_day", "cutoff": "16:00"}
        for changed in ({"calendar": "test_new_york_days"}, {"cutoff": "17:00"}):
            with self.subTest(changed=changed):
                later = {**first, "version": 2, **changed}
                self.assertIsNone(bootstrap_version([first, later]))
        self.assertIsNone(bootstrap_version([]))


class RegionalPeriodTests(unittest.TestCase):
    def test_sources_must_cover_the_whole_catalogue_period(self) -> None:
        recorded = {"effective_from": "2020-01-01", "effective_to": "2022-01-01"}
        inside = {"effectiveFrom": "2020-01-01", "effectiveTo": "2022-01-01"}
        require_catalogue_period(recorded, inside)
        for beyond in (
            {"effectiveFrom": "2019-12-31"},
            {"effectiveTo": "2027-01-01"},
        ):
            with (
                self.subTest(beyond=beyond),
                self.assertRaisesRegex(
                    ValueError, "regional_seed_period: .*2020-01-01.*2022-01-01"
                ),
            ):
                require_catalogue_period(recorded, {**inside, **beyond})


if __name__ == "__main__":
    unittest.main()
