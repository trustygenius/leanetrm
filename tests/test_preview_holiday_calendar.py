"""The preview's published TOU products bind a calendar that closes the six NERC holidays of every covered year."""

import re
import sys
import unittest
from datetime import date, timedelta
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / "tools"))
import interval_curve_fixture
import preview_fixture

MONDAY, THURSDAY = 0, 3
CALENDAR = "synthetic_eastern_holidays"


def first_weekday(year: int, month: int, weekday: int) -> date:
    day = date(year, month, 1)
    return day + timedelta(days=(weekday - day.weekday()) % 7)


def last_weekday(year: int, month: int, weekday: int) -> date:
    return first_weekday(year + month // 12, month % 12 + 1, weekday) - timedelta(
        days=7
    )


def expected_holidays(year: int) -> list[date]:
    """The six holidays of a year, each on its own calendar date.

    Derived here from the holidays' definitions, not from the fixture: Memorial Day is the last Monday of May,
    Labor Day the first Monday of September and Thanksgiving the fourth Thursday of November.
    """
    return [
        date(year, 1, 1),
        last_weekday(year, 5, MONDAY),
        date(year, 7, 4),
        first_weekday(year, 9, MONDAY),
        first_weekday(year, 11, THURSDAY) + timedelta(days=21),
        date(year, 12, 25),
    ]


def calendar_rows(sql: str, table: str) -> list[str]:
    return re.findall(
        rf"INSERT INTO ref_data\.{table} VALUES ?\({re.escape(preview_fixture.R)},'{CALENDAR}',([^;]*)\);",
        sql,
    )


class PreviewHolidayCalendarTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls) -> None:
        cls.inputs = preview_fixture.fixture(ROOT)
        cls.market = cls.inputs[1]

    def coverage(self) -> tuple[date, date]:
        calendars = calendar_rows(self.market, "calendars")
        self.assertEqual(len(calendars), 1)
        clock, mask, first, last = calendars[0].split(",")
        self.assertEqual((clock, mask), ("'synthetic_eastern'", "96"))
        return date.fromisoformat(first.strip("'")), date.fromisoformat(last.strip("'"))

    def closures(self, sql: str) -> list[date]:
        rows = [row.split(",") for row in calendar_rows(sql, "calendar_days")]
        self.assertTrue(
            all(row[1] == "false" for row in rows), "the calendar only closes dates"
        )
        return [date.fromisoformat(row[0].strip("'")) for row in rows]

    def test_calendar_closes_the_six_holidays_of_every_covered_year(self) -> None:
        first, last = self.coverage()
        self.assertEqual(
            (first.month, first.day, last.month, last.day),
            (1, 1, 1, 1),
            "coverage is whole years",
        )
        expected = [
            day
            for year in range(first.year, last.year)
            for day in expected_holidays(year)
        ]
        self.assertEqual(sorted(self.closures(self.market)), expected)

    def test_covered_years_include_every_year_the_power_checks_price(self) -> None:
        # The standard preview's contracts deliver in 2021 from a December 2020 frame; the interval-curve
        # fixtures deliver in December 2020 and in 2031, and keep January 2032 outside the calendar on purpose.
        self.assertEqual(self.coverage(), (date(2020, 1, 1), date(2032, 1, 1)))

    def test_every_published_product_binds_the_holiday_calendar(self) -> None:
        bound = re.findall(
            r"VALUES\('[^']+','[^']+',1,1,'published','([^']+)',[^;]*?,'([a-z_]+)','weekly_mask_explicit_closures_v1'\);",
            self.market,
        )
        self.assertEqual(
            [name for name, _ in bound],
            [product[1] for product in preview_fixture.TOU_PRODUCTS],
        )
        self.assertEqual({calendar for _, calendar in bound}, {CALENDAR})

    def test_interval_curve_fixture_reuses_the_same_calendar(self) -> None:
        market = interval_curve_fixture.prepare(*self.inputs)[1]
        self.assertEqual(interval_curve_fixture.HOLIDAYS, CALENDAR)
        self.assertEqual(len(calendar_rows(market, "calendars")), 1)
        self.assertEqual(
            sorted(self.closures(market)), sorted(self.closures(self.market))
        )


if __name__ == "__main__":
    unittest.main()
