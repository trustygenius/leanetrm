"""Synthetic PJM position and recorded-fact checks in an isolated PostgreSQL 19 preview."""

from __future__ import annotations

import argparse
import hashlib
import json
import os
import subprocess
from datetime import UTC, datetime, timedelta
from pathlib import Path
from time import perf_counter
from typing import TYPE_CHECKING, Any
from uuid import uuid4

from benchmark_ppa_http import HttpFixture, terms
from check_iso_virtuals import TRADES_VIEW, _build_lmp_csv, _exact
from check_reference_editing import main as cluster
from check_risk_jobs_db import provision_worker
from crude_parcel_cost_f6_qualification import owned_preview_api
from interval_curve_fixture import HOLIDAYS
from interval_curve_fixture import prepare as curves
from ppa_bookings_fixture import prepare as bookings
from ppa_fixture import prepare as assets
from preview_client import PreviewClient, example_frame, initial_frame
from preview_fixture import (
    CAT,
    CURRENCY,
    REV,
    M,
    R,
    catalogue_fixture,
    fixture,
    gas_purchase,
    trade_booking,
    trading_fixture,
)
from rate_curve_fixture import discount_default

if TYPE_CHECKING:
    from collections.abc import Callable

BOOK = "d1000000-0000-0000-0000-000000000001"
DAY = "2026-11-01"
START = "2026-11-01T04:00:00Z"
ROOT = "iso/generation/"
RISK_BOOK = "d1000000-0000-0000-0000-000000000002"
PNL_BOOK = "d1000000-0000-0000-0000-000000000003"
MARK = "unit_rt_mark"


def synthetic(root: Path) -> tuple[str, str, str, dict[str, Any]]:
    """Use one exact reference revision for topology, interval definitions and assets."""
    ref, market, grants, manifest = bookings(*assets(*curves(*fixture(root))))
    # Use a published 09:00 Central delivery convention for the plant's supply.
    path = "'synthetic_gas_point_a','test_gas','test_utc',0"
    assert market.count(path) == 1
    market = market.replace(
        path, "'synthetic_gas_point_a','test_gas','synthetic_central',540"
    )
    market = market.replace(
        "UPDATE ref_data.revisions SET",
        f"""INSERT INTO ref_data.iso_markets VALUES
        ({R},'pjm','Synthetic PJM','synthetic_eastern','usd','test_power_quantity',
         'test_capacity_quantity','{HOLIDAYS}',60,5,NULL,'hourly_integrated_rt_lmp',
         'energy_congestion_loss',1,'congestion_component',true,'pro_rata_monthly','rpm',0.01);
        UPDATE ref_data.revisions SET""",
        1,
    )
    manifest["identityIssuer"] = "https://preview.invalid"
    # The 14:00 Eastern frame is after the normal next-day release. Two
    # independently marked delivery dates let the risk check distinguish axes.
    definitions = [
        f"""INSERT INTO market_data.curves VALUES({M},'{MARK}',{R},'test_power',
        'test_hub_a','test_power_outright','test_uniform','test_power_target',
        'direct','fixture','trader_mark','Synthetic real-time power');"""
    ]
    observations = []
    for ordinal, price in enumerate((100, 80)):
        day = 18 + ordinal
        contract, series, observation = (str(uuid4()) for _ in range(3))
        definitions.append(
            f"""INSERT INTO market_data.contracts VALUES({M},'{contract}',{R},'forward',
              '2020-12-{day}','2020-12-{day + 1}','2020-12-{day}T23:00:00Z',NULL);
            INSERT INTO market_data.series VALUES({M},'{series}','unit_{day}',{R},'{contract}','test_power_outright',NULL);
            INSERT INTO market_data.curve_members VALUES({M},'{MARK}','{contract}',{ordinal});"""
        )
        observations.append(
            f"""INSERT INTO market_data.observations VALUES('{CAT}','{observation}','{REV}',
            '{series}',{R},'fixture','unit_day_{day}','1','trader_mark','final',
            '2020-12-01T12:00:00Z','{datetime.now(UTC).isoformat()}',{price},NULL);"""
        )
        for frame in manifest["frames"]:
            if frame["at"].startswith("2020-12-18"):
                frame["at"] = "2020-12-18T19:00:00Z"
                frame["observationIds"].append(observation)
                frame["curveContracts"].setdefault(MARK, []).append(contract)
    market = market.replace(
        "UPDATE market_data.revisions SET",
        "\n".join(definitions) + "\nUPDATE market_data.revisions SET",
        1,
    )
    market = market.rsplit("COMMIT;", 1)[0] + "\n".join(observations) + "\nCOMMIT;"
    after = next(f for f in manifest["frames"] if f["at"].startswith("2020-12-18"))
    manifest["frames"].append({**after, "at": "2020-12-19T16:00:00Z"})
    return ref, market, grants, manifest


def check_http(
    url: str,
    query: Callable[[str], str],
    manifest: dict[str, Any],
    run_worker: Callable[[], None],
) -> None:
    """Book a resource, reject double claims and check its value before clearing."""
    ppa_fixture = HttpFixture(url, manifest, None)
    editor, trader = ppa_fixture.editor, ppa_fixture.client
    frame = initial_frame(trader.call("workspace"), "2020-12-18")["id"]
    # The booked PPA shares the blotter. Give it its own shape and forecast.
    ppa_fixture.load(60, "2031-11-01", "2031-12-01")
    market = {
        "isoReferenceCatalogId": manifest["referenceCatalogId"],
        "isoReferenceRevisionId": manifest["referenceRevisionId"],
        "isoMarketCode": "pjm",
    }
    network = editor.call(
        "iso/network-models/save",
        {
            **market,
            "requestId": str(uuid4()),
            "modelCode": "GEN_NETWORK",
            "effectiveFrom": "2020-01-01",
            "sourceCode": "fixture",
        },
    )
    editor.call(
        "iso/nodes/save",
        {
            "requestId": str(uuid4()),
            "networkModelId": network["id"],
            "nodes": [
                {
                    "nodeCode": "GEN_NODE",
                    "externalNodeId": "G1",
                    "displayName": "Synthetic generator",
                    "nodeKind": "generator",
                    "activeFrom": "2020-01-01",
                },
                {
                    "nodeCode": "HEDGE_HUB",
                    "externalNodeId": "H1",
                    "displayName": "Synthetic hedge hub",
                    "nodeKind": "hub",
                    "activeFrom": "2020-01-01",
                },
                {
                    "nodeCode": "BASIS_HUB",
                    "externalNodeId": "H2",
                    "displayName": "Synthetic comparison hub",
                    "nodeKind": "hub",
                    "activeFrom": "2020-01-01",
                },
            ],
        },
    )
    node = query(
        "SELECT id FROM market_data.iso_pricing_nodes WHERE node_code='GEN_NODE';"
    )
    parties = trade_booking()
    account = editor.call(
        "iso/ftr/accounts/save",
        {
            **market,
            "requestId": str(uuid4()),
            "legalEntityId": parties["legalEntityId"],
            "legalEntityRevision": parties["legalEntityRevision"],
            "externalAccountId": "GEN_01",
            "displayName": "Synthetic generator",
            "accountRole": "generator",
            "effectiveFrom": "2020-01-01",
        },
    )

    def series(kind: str, minutes: int, prefix: str = "unit_") -> str:
        return editor.call(
            "interval-series/define",
            {
                "requestId": str(uuid4()),
                "kind": kind,
                "code": prefix + kind,
                "name": "Generator " + kind,
                "clock": "synthetic_eastern",
                "intervalMinutes": minutes,
                "specification": "test_power_quantity"
                if kind == "metered_energy"
                else "test_capacity_quantity",
            },
        )["seriesId"]

    book: dict[str, Any] = {
        **market,
        **parties,
        "requestId": str(uuid4()),
        "snapshotId": frame,
        "definitionRevisionId": manifest["revisionId"],
        "nodeId": node,
        "bookId": BOOK,
        "isoAccountId": account["accountId"],
        "resource": "test_hub_a",
        "operatorResource": "UNIT_1",
        "tradeDate": "2020-12-18",
        "deliveryFrom": "2026-11-01",
        "deliveryTo": "2027-03-16",
        "quantity": "1",
        "settlementPolicy": "iso_energy_two_settlement_v1",
        "measure": "total_lmp",
        "payment": {
            "frequency": "monthly",
            "rule": "days_after_period_end",
            "days": 3,
            "dayOfMonth": None,
            "dayBasis": "calendar_days",
            "shortMonth": None,
            "adjustment": "unadjusted",
            "calendar": None,
            "implementation": "monthly_payment_date_rules_v1",
        },
        "actualRule": {
            "version": "interval_actual_due_v1",
            "anchor": "interval_end",
            "offsetMinutes": 0,
        },
        "awardProfile": "da_award_flat_within_interval_v1",
        "meterGrid": "native_interval_meter_v1",
        "deadline": {"version": "meter_due_v1", "offsetMinutes": 60},
        "meterRange": "net_output_nonnegative_v1",
        "pendingRule": "gap_until_actual_v1",
        "expectedOutput": "instruction_else_award_capped_by_available_v1",
        "contractRule": "none",
        "mark": None,
        "awardSeries": series("da_award_power", 60),
        "instructionSeries": series("rt_dispatch_power", 5),
        "availableSeries": series("available_power", 5),
        "meterSeries": series("metered_energy", 5),
    }

    def ppa(at_unit: bool, status: int) -> None:
        agreement = terms(manifest, five=False)
        if at_unit:
            agreement["normalizationAssets"] = ["test_asset_a"]
            physical = agreement["memberships"][0]["side"]
            physical["location"] = "test_hub_a"
            physical["quantity"].update(sources=["test_asset_a_60"], stage="delivered")
        result = trader.call(
            "ppa/book",
            {
                "operationId": str(uuid4()),
                "snapshotId": frame,
                "tradeId": None,
                "expectedRevision": None,
                "bookId": BOOK,
                "boundaryAt": None,
                "coverageFrom": "2031-11-02T04:00:00Z",
                "coverageTo": "2031-11-03T05:00:00Z",
                "quantity": "80",
                "reason": "Synthetic booking",
                "memo": "",
                "booking": parties,
                "terms": agreement,
            },
            expected=status,
        )
        if status == 422:
            assert result["code"] == "iso_generation_ppa"

    ppa(False, 200)
    conflict = trader.call(
        ROOT + "book", {**book, "resource": "test_ppa_long_node_60"}, expected=422
    )
    assert conflict["code"] == "iso_generation_ppa", conflict
    for invalid in (
        {"quantity": "0.5"},
        {"isoMarketCode": "ercot"},
        {"mark": "local_gas", "contractRule": "operating_day_contract_v1"},
        {"instructionSeries": book["availableSeries"]},
        {"awardSeries": book["meterSeries"]},
    ):
        trader.call(ROOT + "book", {**book, **invalid}, expected=422)
    calendar = {**book["payment"], "adjustment": "following", "calendar": "absent"}
    error = trader.call(ROOT + "book", {**book, "payment": calendar}, expected=422)
    assert error["code"] == "iso_generation_calendar", error
    # Readings already in a series have no generation receipt. Booking must not
    # turn catalog import authority into settlement authority.
    for key, kind, minutes in (
        ("awardSeries", "da_award_power", 60),
        ("instructionSeries", "rt_dispatch_power", 5),
        ("availableSeries", "available_power", 5),
        ("meterSeries", "metered_energy", 5),
    ):
        imported = series(kind, minutes, "imported_")
        assert (
            editor.call("interval-series/revise", revision(imported))["revision"] == 1
        )
        error = trader.call(ROOT + "book", {**book, key: imported}, expected=409)
        assert error["code"] == "iso_generation_series_conflict", error
        assert "empty series" in error["message"], error
    position = trader.call(ROOT + "book", book)
    assert trader.call(ROOT + "book", book) == position
    ppa(True, 422)
    trader.call(ROOT + "book", {**book, "requestId": str(uuid4())}, expected=409)
    trade = position["tradeId"]
    for key in ("awardSeries", "availableSeries", "meterSeries", "instructionSeries"):
        error = editor.call("interval-series/revise", revision(book[key]), expected=409)
        assert error["code"] == "iso_generation_series_conflict", error
    unbound = series("metered_energy", 5, "unbound_")
    assert editor.call("interval-series/revise", revision(unbound))["revision"] == 1
    # The long open term spans both clock changes and has no awards yet.
    started = perf_counter()
    ws = trader.call(
        "trading/workspace",
        {
            "context": {
                "snapshotId": frame,
                "convention": "trading_workspace_v1",
                "knowledgeMode": "current",
            },
            "view": TRADES_VIEW,
            "summaries": [],
            "bookingCatalog": "directory",
        },
    )
    (row,) = [h for h in ws["blotter"]["holdings"] if h["tradeId"] == trade]
    assert row["presentValue"] == "0" and row["unavailableReason"] is None, row
    assert row["measure"] == "iso_generation_present_value"
    assert row["mark"] is None and row["fixedPrice"] is None
    print(f"135 open days in the trading workspace in {perf_counter() - started:.3f}s")
    check_facts(editor, trader, trade, query, manifest["workspaceId"])
    fuel = trader.call(
        ROOT + "book",
        {
            **book,
            "requestId": str(uuid4()),
            "resource": "test_facility_a",
            "operatorResource": "UNIT_FUEL",
            "deliveryFrom": "2021-01-01",
            "deliveryTo": "2021-02-01",
            "awardSeries": series("da_award_power", 60, "fuel_"),
            "instructionSeries": series("rt_dispatch_power", 5, "fuel_"),
            "availableSeries": series("available_power", 5, "fuel_"),
            "meterSeries": series("metered_energy", 5, "fuel_"),
        },
    )
    check_fuel(editor, trader, manifest, frame, fuel["tradeId"], book["meterSeries"])
    # Settlement hours follow the operating clock, even on an open day.
    for date, count in (("2026-11-01", 25), ("2027-03-14", 23)):
        hours = trader.call(
            ROOT + "settlement", {"tradeId": trade, "operatingDate": date}
        )["hours"]
        assert len(hours) == len({hour["start"] for hour in hours}) == count
    metered = {
        **book,
        "requestId": str(uuid4()),
        "bookId": RISK_BOOK,
        "deliveryFrom": "2020-12-18",
        "deliveryTo": "2020-12-20",
        # A published payment calendar must reach the queued worker as well.
        "payment": {
            **book["payment"],
            "adjustment": "following",
            "calendar": "test_business",
        },
        "actualRule": {
            **book["actualRule"],
            "version": "pjm_da_normal_release_replay_v1",
        },
        "mark": MARK,
        "contractRule": "operating_day_contract_v1",
        "awardSeries": series("da_award_power", 60, "risk_"),
        "instructionSeries": series("rt_dispatch_power", 5, "risk_"),
        "availableSeries": series("available_power", 5, "risk_"),
        "meterSeries": series("metered_energy", 5, "risk_"),
    }
    booked = trader.call(ROOT + "book", metered)
    hub = query(
        "SELECT id FROM market_data.iso_pricing_nodes WHERE node_code='HEDGE_HUB';"
    )
    november = trader.call(
        ROOT + "book",
        {
            **book,
            "requestId": str(uuid4()),
            "bookId": PNL_BOOK,
            "snapshotId": example_frame(trader, "2020-12-16T16:00:00Z")["id"],
            "tradeDate": "2020-12-16",
            "deliveryFrom": "2020-11-30",
            "deliveryTo": "2020-12-01",
            "payment": {**book["payment"], "days": 18},
            "awardSeries": series("da_award_power", 60, "paid_"),
            "instructionSeries": series("rt_dispatch_power", 5, "paid_"),
            "availableSeries": series("available_power", 5, "paid_"),
            "meterSeries": series("metered_energy", 5, "paid_"),
        },
    )
    comparison = query(
        "SELECT id FROM market_data.iso_pricing_nodes WHERE node_code='BASIS_HUB';"
    )
    pending = trader.call(
        ROOT + "book",
        {
            **book,
            "requestId": str(uuid4()),
            "deliveryFrom": "2021-01-01",
            "deliveryTo": "2021-02-01",
            "pendingRule": "estimate_until_meter_deadline_v1",
            "deadline": {"version": "meter_due_v1", "offsetMinutes": 10080},
            "awardSeries": series("da_award_power", 60, "pending_"),
            "instructionSeries": series("rt_dispatch_power", 5, "pending_"),
            "availableSeries": series("available_power", 5, "pending_"),
            "meterSeries": series("metered_energy", 5, "pending_"),
        },
    )
    check_portfolio(
        url,
        editor,
        trader,
        metered,
        booked["tradeId"],
        hub,
        november["tradeId"],
        comparison,
        pending["tradeId"],
        run_worker,
    )


def check_fuel(
    editor: PreviewClient,
    trader: PreviewClient,
    manifest: dict[str, Any],
    frame: str,
    trade: str,
    wrong_meter: str,
) -> None:
    """Use the facility's physical rate, a real delivery obligation and two operating dates."""

    def record(
        kind: str, day: int, hour: int, values: list[str | None], expected: int = 200
    ) -> dict[str, Any]:
        first = datetime(2021, 1, day, hour, tzinfo=UTC) + timedelta(hours=5)
        return trader.call(
            ROOT + ("record-burn" if kind == "burn" else "record"),
            {
                "requestId": str(uuid4()),
                "tradeId": trade,
                "operatingDate": f"2021-01-{day:02}",
                "kind": kind,
                "reason": "Synthetic plant reading",
                "intervals": [
                    {
                        "start": (
                            first
                            + timedelta(minutes=i * (5 if kind == "available" else 60))
                        )
                        .isoformat()
                        .replace("+00:00", "Z"),
                        "value": v,
                    }
                    for i, v in enumerate(values)
                ],
            },
            expected=expected,
        )

    assert record("burn", 5, 10, ["3500"], 422)["code"] == "iso_generation_burn"

    def cutoff() -> str:
        return trader.call("interval-series")["knownAt"]

    def meter(prefix: str, quantity: str = "test_gas_quantity") -> str:
        return editor.call(
            "interval-series/define",
            {
                "requestId": str(uuid4()),
                "kind": "metered_energy",
                "code": prefix + "_burn",
                "name": "Synthetic fuel",
                "clock": "synthetic_eastern",
                "intervalMinutes": 60,
                "specification": quantity,
            },
        )["seriesId"]

    facility = str(uuid4())
    editor.call(
        "physical/power-facilities/save",
        {
            "snapshotId": initial_frame(editor.call("workspace"), "2020-12-18")["id"],
            "requestId": str(uuid4()),
            "expectedVersion": 0,
            "facility": {
                "id": facility,
                "version": 1,
                "effectiveFrom": "2020-01-01T00:00:00Z",
                "effectiveTo": "2022-01-01T00:00:00Z",
                "terms": {
                    "kind": "thermal",
                    "definitionCatalogId": manifest["catalogId"],
                    "definitionRevisionId": manifest["revisionId"],
                    "referenceCatalogId": manifest["referenceCatalogId"],
                    "referenceRevisionId": manifest["referenceRevisionId"],
                    "facilityCode": "test_facility_a",
                    "clockCode": "test_utc",
                    "intervalMinutes": 60,
                    "powerQuantityCode": "test_capacity_quantity",
                    "energyQuantityCode": "test_power_quantity",
                    "fuelQuantityCode": "test_gas_quantity",
                    "battery": None,
                    "solar": None,
                    "thermal": {
                        "minimumOutputMw": "0",
                        "maximumOutputMw": "500",
                        "rampUpMwPerHour": "500",
                        "rampDownMwPerHour": "500",
                        "startupMaximumOutputMw": "500",
                        "shutdownMaximumOutputMw": "500",
                        "minimumUpMinutes": 60,
                        "minimumDownMinutes": 60,
                        "startupLeadMinutes": 0,
                        "maximumStarts": 4,
                        "consumptionHeatRate": "7",
                        "consumptionNoLoadFuelPerHour": "0",
                        "consumptionStartupFuel": "0",
                    },
                    "implementation": "structured_power_facility_v1",
                },
            },
        },
    )
    operator = PreviewClient(trader.url)
    operator.bootstrap()
    operator.call("profile", {"profile": "operator"})
    profile_terms = {
        "kind": "thermal",
        "code": "unit_fuel",
        "name": "Synthetic generator fuel",
        "expectedRevision": 0,
        "definitionRevisionId": manifest["revisionId"],
        "effectiveAt": "2020-12-01T00:00:00Z",
        "plantId": facility,
        "plantVersion": 1,
        "fuelPipeline": "test_pipeline_a",
        "fuelZone": "synthetic_gas_zone_a",
        "fuelPoint": "synthetic_gas_point_a",
        "fuelProduct": "test_gas",
        "powerLocation": "test_hub_a",
        "powerAssignment": "local_power_all_in",
    }

    def save_profile(**changes: str) -> str:
        return operator.call(
            "desk/facility-profile",
            {"operationId": str(uuid4()), "record": {**profile_terms, **changes}},
        )["id"]

    profile = save_profile()
    utc_profile = save_profile(code="unit_other", fuelPoint="synthetic_gas_point_d")
    series = meter("unit")
    bind = {
        "requestId": str(uuid4()),
        "tradeId": trade,
        "profileId": profile,
        "burnSeries": series,
    }
    editor.call(ROOT + "bind-burn", bind, expected=403)
    for other in (wrong_meter, meter("electric", "test_power_quantity")):
        trader.call(ROOT + "bind-burn", {**bind, "burnSeries": other}, expected=422)
    used = meter("used")
    editor.call("interval-series/revise", revision(used))
    trader.call(ROOT + "bind-burn", {**bind, "burnSeries": used}, expected=409)
    # An incompatible delivery clock must not consume the immutable binding.
    assert (
        trader.call(
            ROOT + "bind-burn", {**bind, "profileId": utc_profile}, expected=422
        )["code"]
        == "iso_generation_fuel"
    )
    prior = cutoff()
    bound = trader.call(ROOT + "bind-burn", bind)
    assert all(bound[k] == v for k, v in bind.items())
    assert trader.call(ROOT + "bind-burn", bind) == bound
    trader.call(ROOT + "bind-burn", {**bind, "profileId": str(uuid4())}, expected=409)
    trader.call(
        ROOT + "bind-burn",
        {**bind, "requestId": str(uuid4()), "burnSeries": meter("next")},
        expected=409,
    )
    assert (
        editor.call("interval-series/revise", revision(series), expected=409)["code"]
        == "iso_generation_series_conflict"
    )
    record("burn", 5, 10, ["-1"], 422)
    obligations: list[str] = []
    before = "2020-12-19T16:00:00Z"
    after = "2021-01-06T15:00:00Z"

    def read(
        day: int = 5, at: str = before, known: str | None = None, expected: int = 200
    ) -> dict[str, Any]:
        return trader.call(
            ROOT + "fuel-coverage",
            {
                "tradeId": trade,
                "gasDay": f"2021-01-{day:02}",
                "effectiveAt": at,
                "knownAt": known or cutoff(),
                "obligationIds": obligations,
            },
            expected=expected,
        )

    assert read(known=prior, expected=422)["code"] == "iso_generation_burn"
    empty = read()
    assert empty["fuelPoint"] == "synthetic_gas_point_a" and empty["heatRate"] == "7"
    assert empty["awardCoverage"] == {
        "postedHours": 0,
        "participatingHours": 24,
        "complete": False,
    }
    assert read(at=after, expected=422)["code"] == "iso_generation_gap"
    record("award", 5, 0, ["500"] * 24)
    assert read(4)["openFuel"] == "35000"
    open_day = read()
    assert open_day["openFuel"] == "49000" and open_day["awardedMwh"] == "7000"
    assert (
        open_day["awardCoverage"]["postedHours"] == 14
        and not open_day["awardCoverage"]["complete"]
    )
    record("award", 5, 10, ["300"])
    record("available", 5, 10, ["500"] * 12)
    assert read()["intervals"][0]["uncommittedMw"] == "200"
    print("PASS TM-08 and RT-13 gas-day award coverage and uncommitted capacity")

    context = {
        "snapshotId": frame,
        "convention": "physical_gas_fixed_quantity_v4",
        "knowledgeMode": "current",
    }
    catalog = trader.call("gas/catalog", context)

    def buy(point: str) -> tuple[str, str]:
        purchase = gas_purchase(context, catalog, point=point, fee=None)
        purchase["physicalSides"][0].update(
            quantity="49000", deliveryFrom="2021-01-05", deliveryTo="2021-01-06"
        )
        gas = trader.call("gas/composition/book", purchase)["tradeId"]
        obligation = trader.call(
            "gas/quantities/read",
            {
                "context": context,
                "tradeId": gas,
                "selectionPolicy": "operational_projection_v1",
            },
        )["rows"][0]["obligationId"]
        return gas, obligation

    gas, obligation = buy("synthetic_gas_point_a")
    _, wrong_point = buy("synthetic_gas_point_d")
    obligations.append(wrong_point)
    assert read(expected=422)["code"] == "delivery_supply"
    obligations[:] = [obligation, obligation]
    assert read(expected=422)["code"] == "delivery_supply"
    obligations.pop()

    def quantity(kind: str, value: str, previous: str | None = None) -> str:
        return trader.call(
            "gas/quantities/record",
            {
                "context": context
                if previous is None
                else {**context, "snapshotId": example_frame(trader, before)["id"]},
                "tradeId": gas,
                "expectedRevision": 1,
                "operationId": str(uuid4()),
                "obligationId": obligation,
                "kind": kind,
                "status": "provisional",
                "day": "2021-01-05",
                "quantity": value,
                "evidence": "Synthetic pipeline",
                "expectedPreviousId": previous,
            },
        )["revisionId"]

    record("award", 5, 10, [None] * 14)
    nomination = quantity("nominated", "42000")
    original = cutoff()
    quantity("nominated", "49000", nomination)
    assert read(known=original)["nominatedSupply"] == "42000"
    assert read(at="2020-12-19T15:59:59Z")["nominatedSupply"] == "42000"
    assert read()["nominatedSupply"] == "49000"
    allocation = quantity("allocated", "34000")
    assert read(expected=422)["code"] == "iso_generation_allocation"
    quantity("confirmed", "49000")
    long = read()
    assert long["uncommittedGas"] == "49000" and long["openFuel"] == "-49000"
    assert long["awardCoverage"]["postedHours"] == 0
    print("PASS TM-09 and TM-10 uncommitted gas, confirmation and nomination replay")

    record("award", 5, 10, ["500"] * 14)
    record("award", 6, 0, ["0"] * 10)
    record("available", 5, 10, ["0"] * 48)
    quantity("scheduled", "35000")
    cut = read()
    assert cut["coversWholeGasDay"] and cut["awardCoverage"]["complete"]
    assert cut["openFuel"] == "0" and cut["pipelineCut"] == "14000"
    assert cut["fuelLimitedMwh"] == "5000" and cut["energyShortfallMwh"] == "2000"
    assert cut["intervals"][47]["unavailableAwardMw"] == "500"
    assert cut["intervals"][48]["unavailableAwardMw"] is None
    assert len(cut["supplyHeads"]) == 4 and all(
        r["obligationId"] == obligation for r in cut["supplyHeads"]
    )
    assert read(at=after)["actualBurn"] is None
    record("burn", 5, 10, ["0"] * 4 + ["3500"] * 10)
    assert read(at=after)["actualBurn"] is None
    record("burn", 6, 0, ["0"] * 10)
    initial = cutoff()
    delivered = read(at=after, known=initial)
    assert (
        delivered["actualBurn"] == "35000" and delivered["burnLessAllocation"] == "1000"
    )
    assert len(delivered["burn"]) == 24 and read()["actualBurn"] is None
    assert record("burn", 5, 14, ["3500"])["intervals"] == 0
    correction = {
        "requestId": str(uuid4()),
        "tradeId": trade,
        "operatingDate": "2021-01-05",
        "kind": "burn",
        "reason": "Synthetic correction",
        "intervals": [{"start": "2021-01-05T19:00:00Z", "value": "3000"}],
    }
    receipt = trader.call(ROOT + "record-burn", correction)
    revised = read(at=after)
    assert revised["burnLessAllocation"] == "500"
    assert revised["burn"][4]["revision"] == receipt["revision"]
    assert datetime.fromisoformat(
        revised["burn"][4]["knownAt"]
    ) > datetime.fromisoformat(delivered["burn"][4]["knownAt"])
    record("burn", 5, 14, [None])
    assert read(at=after)["burnLessAllocation"] is None
    assert trader.call(ROOT + "record-burn", correction) == receipt
    trader.call(
        ROOT + "record-burn", {**correction, "reason": "Different"}, expected=409
    )
    assert read(at=after, known=initial) == delivered
    quantity("allocated", "50000", allocation)
    assert read(at=after)["aboveConfirmation"] == [obligation]
    print(
        "PASS TM-11, TM-12 and E2E-04 steps 9 and 11 pipeline cut, outage, burn and allocation replay"
    )


def check_portfolio(
    url: str,
    editor: PreviewClient,
    trader: PreviewClient,
    book: dict[str, Any],
    trade: str,
    hub: str,
    november: str,
    comparison: str,
    pending: str,
    run_worker: Callable[[], None],
) -> None:
    """Trace delivered deviations and two independent open marks through the generic risk path."""
    risk = PreviewClient(url)
    risk.bootstrap()
    risk.call("profile", {"profile": "risk"})
    workspace = risk.call("workspace")
    context = {
        "snapshotId": initial_frame(workspace, "2020-12-18")["id"],
        "convention": "trading_workspace_v1",
        "knowledgeMode": "current",
    }
    scope = {"context": context, "bookIds": [RISK_BOOK], "portfolioIds": []}
    choices = risk.call(
        "portfolio/risk/scope", {**scope, "tradeIds": [trade], "offset": 0, "limit": 10}
    )
    (choice,) = choices["selectedTrades"]
    assert choice["product"] == "iso_generation" and choice["tradeId"] == trade
    start = datetime(2020, 12, 18, 5, tzinfo=UTC)
    prior = datetime(2020, 11, 30, 5, tzinfo=UTC)

    def record(
        kind: str,
        day: int,
        offset: int,
        values: list[int | str | None],
        position: str = trade,
    ) -> None:
        midnight = (prior if position == november else start) + timedelta(days=day)
        step = timedelta(minutes=60 if kind == "award" else 5)
        trader.call(
            ROOT + "record",
            {
                "requestId": str(uuid4()),
                "tradeId": position,
                "kind": kind,
                "operatingDate": midnight.date().isoformat(),
                "reason": "Synthetic portfolio check",
                "intervals": [
                    {
                        "start": (midnight + step * (i + offset)).isoformat(),
                        "value": None if v is None else str(v),
                    }
                    for i, v in enumerate(values)
                ],
            },
        )

    def holding(
        selected: dict[str, Any], position: str = trade
    ) -> tuple[dict[str, Any], dict[str, Any]]:
        reply = risk.call(
            "trading/blotter",
            {
                "context": selected,
                "view": {
                    **TRADES_VIEW,
                    "bookIds": [PNL_BOOK if position == november else RISK_BOOK],
                },
            },
        )
        (row,) = [r for r in reply["holdings"] if r["tradeId"] == position]
        return row, {
            **context,
            "knowledgeMode": "retained",
            "contextId": reply["context"]["contextId"],
        }

    def source(session: str, step: int, dataset: str, role: str, node: str) -> str:
        saved = editor.call(
            "iso/lmp/sources/save",
            {
                "requestId": str(uuid4()),
                "nodeId": node,
                "isoReferenceCatalogId": book["isoReferenceCatalogId"],
                "isoReferenceRevisionId": book["isoReferenceRevisionId"],
                "provider": "PJM",
                "dataset": dataset,
                "market": session,
                "intervalMinutes": step,
                "seriesRole": role,
            },
        )
        return str(saved["id"])

    def publish(
        handle: str,
        minutes: int,
        prices: list[int],
        rev: int = 1,
        first: datetime = start,
    ) -> None:
        editor.call(
            "iso/lmp/import",
            {
                "requestId": str(uuid4()),
                "sourceId": handle,
                "provenanceKind": "SyntheticFixture",
                "fileFormat": "csv",
                "fileContent": _build_lmp_csv(
                    [
                        {"hourStartUtc": (first + timedelta(hours=h)).isoformat()}
                        for h in range(len(prices))
                    ],
                    interval_minutes=minutes,
                    provider_revision=rev,
                    values_fn=lambda h, _: (
                        str(prices[h]),
                        str(prices[h] - 3),
                        "2",
                        "1",
                    ),
                ),
            },
        )

    record("award", 0, 0, [500] + [0] * 13)
    record("meter", 0, 0, [42] * 11 + [38] + [0] * (13 * 12))
    assert holding(context)[0]["unavailableReason"] == "iso_generation_gap"
    da = source("DA", 60, "da_hrl_lmps", "da_hourly_lmp", book["nodeId"])
    rt = source("RT", 5, "rt_five_min_lmps", "rt_physical_interval_lmp", book["nodeId"])
    publish(da, 60, [48] + [50] * 47)
    assert holding(context)[0]["unavailableReason"] == "iso_generation_gap"
    publish(rt, 5, [80] * 14)
    publish(source("RT", 60, "rt_hrl_lmps", "rt_virtual_hourly_lmp", hub), 60, [60])
    hedge = trader.call(
        "iso/virtuals/book",
        {
            **trade_booking(),
            **{
                key: book[key]
                for key in (
                    "snapshotId",
                    "bookId",
                    "definitionRevisionId",
                    "isoReferenceCatalogId",
                    "isoReferenceRevisionId",
                    "isoMarketCode",
                    "isoAccountId",
                )
            },
            "requestId": str(uuid4()),
            "tradeId": None,
            "tradeDate": "2020-12-17",
            "operatingDate": "2020-12-18",
            "sourceNodeId": hub,
            "sinkNodeId": None,
            "virtualKind": "virtual_demand",
            "settlementPolicy": "energy_da_rt_spread_v1",
            "rtSourcePolicy": "hourly_integrated_rt_lmp_v1",
            "valuationPolicy": "intraday_rt_forward_mark_v1",
            "paymentAtUtc": "2020-12-24T18:00:00Z",
            "quantityScale": "1",
            "externalStripId": "UNIT-HEDGE",
            "memo": "Synthetic hub hedge",
            "slots": [
                {
                    "hourStartUtc": "2020-12-18T05:00:00Z",
                    "hourEndUtc": "2020-12-18T06:00:00Z",
                    "hourBeginning": 0,
                    "dstOccurrence": 1,
                    "clearedMw": "500",
                    "clearedDaPrice": "50",
                }
            ],
        },
    )

    def hedge_value() -> None:
        rows = risk.call(
            "trading/blotter",
            {"context": context, "view": {**TRADES_VIEW, "bookIds": [RISK_BOOK]}},
        )["holdings"]
        (hedged,) = [r for r in rows if r["tradeId"] == hedge["tradeId"]]
        assert (
            _exact(hedged["daClearedCash"]) == -25000
            and _exact(hedged["presentValue"]) == 5000
        ), hedged

    hedge_value()
    # RT-09. Exactly 500 MWh at the generator's 48. A correction to a
    # five-minute meter changes the deviation alone (E2E-04 step 10).
    row, original = holding(context)
    assert _exact(row["presentValue"]) == 24000, row
    record("meter", 0, 0, [32])
    assert _exact(holding(context)[0]["presentValue"]) == 23200
    assert _exact(holding(original)[0]["presentValue"]) == 24000
    record("meter", 0, 0, [42])
    publish(da, 60, [0], 2)
    assert _exact(holding(context)[0]["presentValue"]) == 0
    hedge_value()
    assert _exact(holding(original)[0]["presentValue"]) == 24000

    def delta(day: str, expected: int, amount: int) -> dict[str, Any]:
        row, pinned = holding(context)
        assert _exact(row["presentValue"]) == amount, row
        selection = {**scope, "context": pinned, "tradeIds": [trade]}
        catalog = risk.call("portfolio/risk/catalog", selection)
        (axis,) = [f for f in catalog["factors"] if MARK in f["curves"]]
        assert axis["deliveryFrom"] == day, axis
        request = {
            **selection,
            "detail": "holdings",
            "stress": [],
            **{
                key: catalog[key]
                for key in ("convention", "numericalPolicy", "pricingPolicy")
            },
            "bumps": [
                {
                    "factor": axis["factor"],
                    "size": "1",
                    "convention": catalog["bumpConvention"],
                }
            ],
        }
        report = risk.call("portfolio/risk", request)
        (result,) = report["factors"][0]["positions"]
        assert (
            result["tradeId"] == trade and _exact(result["values"]["delta"]) == expected
        ), result
        return request

    # RT-11. One hour unavailable, then the award is withdrawn. Today's mark must
    # disappear when only tomorrow's four-hour fuel cut remains (TM-11).
    record("award", 0, 14, [500])
    record("available", 0, 14 * 12, [0] * 12)
    delta("2020-12-18", -500, -25000)
    record("award", 0, 14, [None])
    record("award", 1, 0, [500] * 14)
    record("available", 1, 0, [0] * 48)
    request = delta("2020-12-19", -2000, 190000)
    report = risk.call("portfolio/risk", {**request, "tradeIds": None})
    contributions = report["factors"][0]["positions"]
    (unit,) = [p for p in contributions if p["tradeId"] == trade]
    assert _exact(unit["values"]["delta"]) == -2000, contributions
    # The worker has its own database login. It must price the whole book, the
    # generation position included, and agree with the interactive run.
    job = risk.call(
        "portfolio/risk/jobs",
        {"requestId": str(uuid4()), "request": {**request, "tradeIds": None}},
    )
    run_worker()
    queued = risk.call(f"portfolio/risk/jobs/{job['id']}")
    assert queued["state"] == "completed", queued
    (unit,) = [
        p for p in queued["result"]["factors"][0]["positions"] if p["tradeId"] == trade
    ]
    assert _exact(unit["values"]["delta"]) == -2000, queued["result"]["factors"]
    print("PASS queued portfolio risk prices a book that holds generation", flush=True)

    # A partial November pays on 18 December. A withdrawal remains a gap
    # before that date and cannot poison the position on the payment date.
    record("award", 0, 0, [480] + [0] * 23, november)
    record("meter", 0, 0, [40] * 12 + [0] * 276, november)
    publish(da, 60, [50] * 24, first=prior)
    publish(rt, 5, [80] * 24, first=prior)
    before = {**context, "snapshotId": initial_frame(workspace, "2020-12-17")["id"]}
    assert _exact(holding(before, november)[0]["presentValue"]) == 24000
    assert _exact(holding(context, november)[0]["presentValue"]) == 0
    record("meter", 0, 0, [None], november)
    assert holding(before, november)[0]["unavailableReason"] == "iso_generation_gap"
    assert _exact(holding(context, november)[0]["presentValue"]) == 0
    record("meter", 0, 0, [40], november)

    check_accounting(risk, trader, workspace, november, record)
    record("meter", 0, 0, [None])
    for ids in ([trade], None):
        error = risk.call(
            "portfolio/risk",
            {**request, "context": context, "tradeIds": ids},
            expected=422,
        )
        assert (
            error["code"] == "iso_generation_gap" and "test_hub_a" in error["message"]
        ), error
        assert (
            "2020-12-18T05:00" in error["message"]
            and "reading_missing" in error["message"]
        ), error
    assert _exact(holding(request["context"])[0]["presentValue"]) == 190000
    # A second source cannot displace the original price or poison the hub holding.
    record("meter", 0, 0, [42])
    # RT-10. Match the two settlement legs independently. The difference
    # against the chosen hub is explanatory and never changes revenue.
    hub_da = source("DA", 60, "da_hrl_lmps", "da_hourly_lmp", comparison)
    hub_rt = source("RT", 5, "rt_five_min_lmps", "rt_physical_interval_lmp", comparison)
    record("award", 0, 14, [0] * 10)
    record("meter", 0, 168, [0] * 120)
    record("award", 1, 0, [0] * 24)
    record("meter", 1, 0, ["0.2"] * 5 + [0] * 283)

    def components(
        handle: str, step: int, values: Callable[[int, int], tuple[str, str, str, str]]
    ) -> None:
        editor.call(
            "iso/lmp/import",
            {
                "requestId": str(uuid4()),
                "sourceId": handle,
                "provenanceKind": "SyntheticFixture",
                "fileFormat": "csv",
                "fileContent": _build_lmp_csv(
                    [
                        {"hourStartUtc": (start + timedelta(hours=h)).isoformat()}
                        for h in range(48)
                    ],
                    interval_minutes=step,
                    provider_revision=3,
                    values_fn=values,
                ),
            },
        )

    components(
        da,
        60,
        lambda h, _: ("48", "50", "-1.5", "-0.5") if h == 0 else ("50", "50", "0", "0"),
    )
    components(hub_da, 60, lambda *_: ("50", "50", "0", "0"))
    components(hub_rt, 5, lambda *_: ("80", "80", "0", "0"))
    components(
        rt,
        5,
        lambda h, i: (
            ("80", "80", "0", "0")
            if h != 24
            else (("100", "100", "0", "0") if i < 6 else ("-100", "-100", "0", "0"))
        ),
    )
    chosen = {"tradeId": trade, "operatingDate": "2020-12-18"}
    read = ROOT + "settlement"
    save = ROOT + "determine"
    assert trade in [p["tradeId"] for p in trader.call(ROOT + "positions")]
    first = trader.call(read, {**chosen, "referenceNodeId": comparison})
    assert first["days"][0]["basis"]["amount"] == "-1000"
    assert first["days"][0]["basis"]["congestion"] == "-750"
    assert first["days"][0]["basis"]["loss"] == "-250"
    assert first["days"][1]["basis"]["amount"] == "20"
    assert first["days"][0]["totals"]["net"] == "24000"
    assert first["totals"]["net"] == "24100" and first["totals"]["gaps"] == 0
    # RT-08. The first five readings earn 100 even though the hourly mean is zero.
    second = trader.call(read, {**chosen, "operatingDate": "2020-12-19"})
    assert second["days"][1]["totals"]["net"] == "100"
    assert second["days"][1]["basis"] is None
    assert len(second["hours"]) == 24 and second["hours"][0]["totals"]["net"] == "100"
    assert sum(_exact(hour["totals"]["net"]) for hour in second["hours"]) == 100
    assert len(second["lines"]) == 312
    assert sum(_exact(line["amount"]) for line in second["lines"]) == 100
    assert sum(_exact(d["totals"]["net"]) for d in second["days"]) == 24100
    assert not any(d["sequence"] for d in second["days"])
    other = {**chosen, "operatingDate": "2020-12-19"}
    other_receipt = trader.call(save, {**other, "requestId": str(uuid4())})
    assert other_receipt["totals"] == second["days"][1]["totals"]
    # RT-15, E2E-04 steps 14 and 15. Correct just one reading.
    publish(da, 60, [50], 4)
    record("meter", 0, 0, [33] * 11 + [37])
    command = {**chosen, "requestId": str(uuid4())}
    trader.call(save, {**command, "valuationAt": "2020-12-19T04:59:59Z"}, expected=422)
    risk.call(save, command, expected=403)
    receipt = trader.call(save, command)
    assert receipt["sequence"] == 1 and receipt["totals"]["net"] == "17000"
    assert receipt["totals"]["meteredMwh"] == "400" and receipt["changes"] == []
    assert len(receipt["lines"]) == 312
    retry = {**chosen, "requestId": str(uuid4())}
    assert trader.call(save, retry) == receipt
    assert (
        trader.call(
            save,
            {
                **chosen,
                "requestId": str(uuid4()),
                "valuationAt": "2020-12-19T05:00:00Z",
            },
        )
        == receipt
    )
    assert not trader.call(read, {**chosen, "referenceNodeId": comparison})["days"][0][
        "stale"
    ]
    assert (
        trader.call(read, {**chosen, "referenceNodeId": hub})["basis"]["amount"] is None
    )
    trader.call(read, {**chosen, "referenceNodeId": book["nodeId"]}, expected=422)
    record("meter", 0, 11, [47])
    stale = trader.call(read, chosen)
    assert stale["days"][0]["stale"] and not stale["days"][1]["stale"]
    assert stale["days"][1]["sequence"] == 1
    assert stale["totals"]["net"] == "17900"
    historical = trader.call(read, {**chosen, "knownAt": receipt["knownAt"]})
    assert historical["days"][0]["totals"]["net"] == "17000"
    assert historical["receipts"] == []
    trader.call(
        save,
        {**chosen, "requestId": str(uuid4()), "valuationAt": "2020-12-19T05:00:00Z"},
        expected=409,
    )
    revised = trader.call(save, {**chosen, "requestId": str(uuid4())})
    assert revised["sequence"] == 2 and revised["totals"]["net"] == "17800"
    assert revised["totals"]["deviationMwh"] == "-90"
    (change,) = revised["changes"]
    assert change["label"] == "adjustment" and change["difference"] == "800"
    assert change["inputs"] == ["meter"]
    assert _exact(change["afterAmount"]) - _exact(change["beforeAmount"]) == 800
    assert trader.call(ROOT + "receipt", {**chosen, "sequence": 1}) == receipt
    assert trader.call(save, retry) == trader.call(save, command) == receipt
    trader.call(save, {**command, "operatingDate": "2020-12-19"}, expected=409)
    assert not trader.call(read, chosen)["days"][0]["stale"]
    trader.call(
        save,
        {**chosen, "requestId": str(uuid4()), "knownAt": receipt["knownAt"]},
        expected=409,
    )
    record("meter", 0, 11, [None])
    gap = trader.call(save, {**chosen, "requestId": str(uuid4())})
    assert (
        gap["totals"]["gaps"] == 1
        and gap["changes"][0]["label"] == "realised_withdrawn"
    )
    assert gap["changes"][0]["afterAmount"] is None
    record("meter", 0, 11, [47])
    restored = trader.call(save, {**chosen, "requestId": str(uuid4())})
    assert (
        restored["sequence"] == 4 and restored["changes"][0]["label"] == "gap_resolved"
    )
    assert restored["totals"] == revised["totals"]
    # One amount can have two causes. Neither the changed meter nor the
    # provider correction is apportioned a fictitious share of the change.
    record("meter", 0, 11, [48])
    publish(rt, 5, [90], 4)
    both = trader.call(save, {**chosen, "requestId": str(uuid4())})
    affected = [c for c in both["changes"] if "meter" in c["inputs"]]
    assert len(affected) == 1 and affected[0]["inputs"] == ["meter", "price"]
    assert (
        sum(_exact(c["difference"]) for c in both["changes"])
        == _exact(both["totals"]["net"]) - 17800
    )
    assert trader.call(ROOT + "receipt", {**chosen, "sequence": 1}) == receipt

    # New evidence with identical economics advances the receipt without
    # manufacturing an adjustment or marking the adjacent day stale.
    publish(rt, 5, [90], 5)
    days = trader.call(read, chosen)["days"]
    assert [d["stale"] for d in days] == [True, False]
    unchanged = trader.call(save, {**chosen, "requestId": str(uuid4())})
    assert unchanged["sequence"] == both["sequence"] + 1
    assert unchanged["inputSha256"] != both["inputSha256"]
    assert unchanged["totals"] == both["totals"] and unchanged["changes"] == []

    # Exercise every estimate transition on a separate position. No estimate
    # needs a forward curve once delivery has ended.
    first_day = datetime(2021, 1, 1, 5, tzinfo=UTC)
    day = {"tradeId": pending, "operatingDate": "2021-01-01"}
    publish(da, 60, [50] * 24, first=first_day)
    publish(rt, 5, [80] * 24, first=first_day)
    trader.call(
        ROOT + "record",
        {
            **day,
            "requestId": str(uuid4()),
            "kind": "award",
            "reason": "No award",
            "notCleared": True,
        },
    )

    def estimate(at: str = "2021-01-02T05:00:00Z") -> dict[str, Any]:
        return trader.call(save, {**day, "requestId": str(uuid4()), "valuationAt": at})

    initial = estimate()
    assert initial["totals"]["estimatedCount"] == 288
    for kind, value, label in (
        ("instruction", "120", "estimate_restated"),
        ("meter", "8", "estimate_settled"),
    ):
        trader.call(
            ROOT + "record",
            {
                **day,
                "kind": kind,
                "reason": "Updated output",
                "requestId": str(uuid4()),
                "intervals": [{"start": first_day.isoformat(), "value": value}],
            },
        )
        updated = estimate()
        assert len(updated["changes"]) == 1 and updated["changes"][0]["label"] == label
    overdue = estimate("2021-01-09T05:00:00Z")
    assert len(overdue["changes"]) == 287 and all(
        c["label"] == "estimate_withdrawn" for c in overdue["changes"]
    )
    started = perf_counter()
    full = trader.call(read, day)
    assert (
        len(full["days"]) == 31
        and full["totals"]["intervals"] == 8928
        and full["totals"]["hours"] == 744
    )
    assert full["totals"]["gaps"] == 287 + 30 * 312 and not full["days"][0]["stale"]
    print(
        f"31 PJM operating days (9,672 native lines) in {perf_counter() - started:.3f}s"
    )
    print("PASS RT-08, RT-10, RT-15 and E2E-04 steps 14 and 15 generation settlement")
    source("DA", 60, "second_da", "da_hourly_lmp", book["nodeId"])
    assert holding(context)[0]["unavailableReason"] == "iso_generation_source_ambiguous"
    # The current price can no longer be selected. Original lines still read.
    assert trader.call(ROOT + "receipt", {**chosen, "sequence": 1}) == receipt
    hedge_value()
    error = risk.call("portfolio/risk", {**request, "context": context}, expected=422)
    assert error["code"] == "iso_generation_source_ambiguous", error
    assert "test_hub_a" in error["message"] and "DA" in error["message"], error
    assert _exact(holding(request["context"])[0]["presentValue"]) == 190000
    print("PASS RT-09, RT-11, TM-11 and E2E-04 step 10 portfolio and risk replay")


def check_accounting(
    risk: PreviewClient,
    trader: PreviewClient,
    workspace: dict[str, Any],
    trade: str,
    record: Callable[[str, int, int, list[int | str | None], str], None],
) -> None:
    """Reconcile a whole book before, on and after the November payment date."""
    policies = risk.call("portfolio/pnl/policies")
    day = {"tradeId": trade, "operatingDate": "2020-11-30"}

    def cutoff() -> str:
        return trader.call("interval-series")["knownAt"]

    def endpoint(date: int) -> dict[str, str]:
        hour = 19 if date == 18 else 16
        frame = example_frame(risk, f"2020-12-{date}T{hour}:00:00Z", workspace)
        return {
            "snapshotId": frame["id"],
            "convention": "trading_workspace_v1",
            "knowledgeMode": "at",
        }

    def report(
        first: str,
        last: str,
        *,
        opening: int = 17,
        reject: bool = False,
        fx: dict[str, Any] | None = None,
    ) -> dict[str, Any]:
        result = risk.call(
            "portfolio/pnl/run",
            {
                "opening": endpoint(opening),
                "closing": endpoint(opening + 1),
                "fx": fx,
                "knowledge": {
                    "mode": "original_endpoints_v1",
                    "openingKnownAt": first,
                    "closingKnownAt": last,
                },
                "bookIds": [PNL_BOOK],
                "portfolioIds": [],
                "tradeIds": [trade] if opening == 18 else None,
                "accountingPolicy": policies["accounting"],
                "attributionPolicy": policies["attribution"],
                "factorPolicy": policies["factors"],
                "factorBump": policies["factorBump"]["offered"],
                "time": {
                    "mode": "opening_to_closing_clock_v1",
                    "policy": policies["clockPolicy"],
                    "clock": None,
                },
            },
            expected=422 if reject else 200,
        )
        if reject:
            assert result["code"] == "iso_generation_determination_required", result
            assert (
                "2020-11-30" in result["message"] and "test_hub_a" in result["message"]
            )
            return result
        (total,) = result["report"]["totals"]
        (holding,) = result["report"]["positions"]
        assert holding["position"]["tradeId"] == trade
        assert total["values"] == holding["values"]
        assert total["bridge"][-1]["end"] == total["values"]["economicPnl"]
        return result

    def determine() -> dict[str, Any]:
        return trader.call(ROOT + "determine", {**day, "requestId": str(uuid4())})

    def amounts(run: dict[str, Any]) -> list[str]:
        values = run["report"]["totals"][0]["values"]
        return [
            values[key]["amount"]
            for key in (
                "openingValue",
                "closingValue",
                "cash",
                "priorCash",
                "economicPnl",
            )
        ]

    missing = cutoff()
    report(missing, missing, reject=True)
    first = determine()
    assert first["totals"]["net"] == "24000"
    settled = cutoff()
    clean = report(settled, settled)
    assert amounts(clean) == ["24000", "0", "24000", "0", "0"]
    assert not clean["report"]["positions"][0]["operatorLines"]
    report(missing, missing, reject=True)

    url = ROOT + "operator-amount"
    command = {**day, "requestId": str(uuid4()), "kind": "uplift", "amount": "75"}
    risk.call(url, command, expected=403)
    for invalid in (
        {"operatingDate": "2020-12-01"},
        {"kind": "energy"},
        {"amount": ""},
    ):
        trader.call(url, {**command, **invalid}, expected=422)
    uplift = trader.call(url, command)
    assert uplift["revision"] == 1 and uplift["amount"] == "75"
    repeat = {**command, "requestId": str(uuid4()), "amount": "75.00"}
    assert trader.call(url, repeat) == uplift
    trader.call(url, {**command, "amount": "76"}, expected=409)
    trader.call(
        url,
        {**command, "requestId": str(uuid4()), "kind": "make_whole", "amount": "-10"},
    )
    stated = cutoff()
    before = report(stated, stated, opening=16)
    assert amounts(before) == ["24000", "24000", "0", "0", "0"]
    assert not before["report"]["positions"][0]["operatorLines"]
    run = report(stated, stated)
    assert amounts(run) == amounts(clean)
    position = run["report"]["positions"][0]
    assert position["values"]["operatorSupplied"]["amount"] == "65"
    assert {
        (line["label"], line["amount"]["amount"], line["operatingDate"])
        for line in position["operatorLines"]
    } == {("Uplift", "75", "2020-11-30"), ("Make-whole", "-10", "2020-11-30")}
    assert (
        run["report"]["totals"][0]["bridge"] == clean["report"]["totals"][0]["bridge"]
    )
    # The generation instrument has no declared FX value basis. Requesting
    # translation cannot turn a statement into translated economic cash.
    translated = report(
        stated,
        stated,
        fx={
            "currency": run["report"]["totals"][0]["currency"],
            "numericalPolicy": "fx_reporting_leaf_half_even_18_v1",
            "valuePolicy": "fx_declared_current_pv_v1",
            "paths": [],
        },
    )["report"]["reportingCurrency"]
    assert (
        translated["total"] is None and translated["totalError"] == "fx_pnl_incomplete"
    ), translated
    assert translated["positions"][0]["errorCode"] == "fx_value_basis"
    corrected = trader.call(url, {**command, "requestId": str(uuid4()), "amount": "70"})
    assert corrected["revision"] == 2
    assert trader.call(url, command) == trader.call(url, repeat) == uplift

    # The recognised amount stays at 24,000 until a new receipt is published.
    record("meter", 0, 0, [50], trade)
    stale = cutoff()
    assert amounts(report(stated, stale, opening=18)) == ["0"] * 5
    second = determine()
    assert second["sequence"] == 2 and second["totals"]["net"] == "24800"
    revised = cutoff()
    later = report(stated, revised, opening=18)
    assert amounts(later) == ["0", "0", "0", "800", "800"]
    assert later["report"]["totals"][0]["values"]["operatorSupplied"]["amount"] == "-5"
    (adjustment,) = later["report"]["positions"][0]["operatorLines"]
    assert adjustment["revision"] == 2 and adjustment["stated"]["amount"] == "70"
    assert adjustment["amount"]["amount"] == "-5"
    assert amounts(report(stated, revised)) == ["24000", "0", "24800", "0", "800"]
    assert amounts(report(revised, revised)) == ["24800", "0", "24800", "0", "0"]
    record("meter", 0, 0, [None], trade)
    assert determine()["totals"]["gaps"] == 1
    report(stated, cutoff(), reject=True)
    assert amounts(report(stated, stated)) == amounts(clean)
    saved = risk.call(
        "portfolio/pnl/save",
        {
            "requestId": str(uuid4()),
            "artifact": run["artifact"],
            "name": "Generation payment",
        },
    )
    assert saved["report"] == run["report"]
    record("meter", 0, 0, [40], trade)
    assert determine()["sequence"] == 4
    print(
        "PASS RT-18 operator amounts and E2E-04 step 14 generation P&L across payment and correction"
    )


def revision(series: str) -> dict[str, Any]:
    """Attempt an otherwise valid catalog edit at the start of a new series."""
    return {
        "requestId": str(uuid4()),
        "seriesId": series,
        "expectedRevision": 0,
        "reason": "Synthetic observation",
        "segments": [{"start": START, "values": ["1"]}],
    }


def check_facts(
    editor: PreviewClient,
    trader: PreviewClient,
    trade: str,
    query: Callable[[str], str],
    workspace: str,
) -> None:
    """Check corrections, first outcomes and explicit native quantities."""

    def cutoff() -> str:
        return trader.call("interval-series")["knownAt"]

    def read(at: str | None = None) -> list[dict[str, Any]]:
        return trader.call(
            ROOT + "read",
            {"tradeId": trade, "operatingDate": DAY, "knownAt": at or cutoff()},
        )["intervals"]

    def command(kind: str, **fields: Any) -> dict[str, Any]:
        return {
            "requestId": str(uuid4()),
            "tradeId": trade,
            "operatingDate": DAY,
            "kind": kind,
            "reason": "Synthetic operating record",
            **fields,
        }

    def record(data: dict[str, Any], expected: int = 200) -> dict[str, Any]:
        return trader.call(ROOT + "record", data, expected=expected)

    def interval(kind: str, value: str | None) -> dict[str, Any]:
        return command(kind, intervals=[{"start": START, "value": value}])

    # RT-12. A missing award is distinct from an explicitly uncleared day.
    empty = cutoff()
    rows = read(empty)
    assert len(rows) == 300 and all(r["awardMw"] is None for r in rows)
    zero = command("award", notCleared=True)
    # The editor can import, the trader can amend. Neither alone can record.
    editor.call(ROOT + "record", zero, expected=403)
    record(zero, 403)
    query(f"""INSERT INTO security.role_grants
        SELECT gen_random_uuid(), t.principal_id, e.role_id, t.tenant_id, t.workspace_id,
               CURRENT_TIMESTAMP-interval '1 day', CURRENT_TIMESTAMP+interval '1 day', false
        FROM security.workspace_memberships t JOIN security.workspace_memberships u USING(tenant_id,workspace_id)
        JOIN security.role_grants e ON e.principal_id=u.principal_id
        WHERE t.workspace_id='{workspace}' AND t.login_handle='trader' AND u.login_handle='editor';""")
    trader.bootstrap()
    assert trader.call("interval-series")["canRevise"]
    assert record(zero)["intervals"] == 25
    assert (
        record({**zero, "requestId": str(uuid4()), "operatingDate": "2027-03-14"})[
            "intervals"
        ]
        == 23
    )
    assert all(r["awardMw"] == "0" for r in read())
    assert read(empty)[0]["awardMw"] is None

    # E2E-04 step 6. A repeat document leaves a receipt even if no value changed.
    first = datetime(2026, 11, 1, 4, tzinfo=UTC)
    csv = "start,occurrence,mw\n" + "".join(
        f"{(first + timedelta(hours=i)).isoformat()},{2 if i == 2 else 1},{480 if i == 0 else 0}\n"
        for i in range(25)
    )
    file = command("award", document=csv, operatorReference="CLEAR1")
    saved = record(file)
    assert saved["intervals"] == 1
    noop = {**file, "requestId": str(uuid4())}
    unchanged = record(noop)
    assert unchanged["intervals"] == 0 and saved["revision"] == unchanged["revision"]
    digest = hashlib.sha256(csv.encode("utf-8")).hexdigest()
    assert unchanged["documentSha256"] == saved["documentSha256"] == digest
    assert digest in query(
        f"SELECT reason FROM market_data.interval_series_revisions WHERE request_id='{file['requestId']}';"
    )
    assert (
        query(
            f"SELECT count(*) FROM trading.iso_generation_requests WHERE request_id='{noop['requestId']}' AND operator_reference='CLEAR1';"
        )
        == "1"
    )
    record({**file, "operatorReference": "another"}, 409)

    # RT-14, RT-11, E2E-04 steps 9 and 11. Instruction, output and outage are independent.
    record(interval("instruction", "420"))
    meter = interval("meter", "30")
    initial = record(meter)
    before = cutoff()
    row = read(before)[0]
    assert (
        row["awardMw"],
        row["instructionMw"],
        row["meterMwh"],
        row["expectedMw"],
        row["instructedMinusMeteredMwh"],
    ) == ("480", "420", "30", "420", "5")
    record(interval("available", "0"))
    record(interval("meter", "35"))
    assert record(meter) == initial
    assert read(before)[0] == row
    now = read()[0]
    assert now["expectedMw"] == "0" and now["meterMwh"] == "35"
    record(command("meter", intervals=[{"start": START}]), 422)
    record(command("meter", intervals=[]), 422)
    record(command("meter", intervals=[{"start": START, "value": "1"}] * 2), 422)
    assert read()[0] == now
    withdrawal = record(interval("meter", None))
    withdrawn = read()[0]
    assert (
        withdrawn["meterMwh"] is None and withdrawn["instructedMinusMeteredMwh"] is None
    )
    assert withdrawn["sources"]["meter"]["withdrawn"] is True
    assert withdrawn["sources"]["meter"]["revision"] == withdrawal["revision"]
    assert read(before)[0] == row
    record(interval("meter", "-1"), 422)
    record(interval("instruction", "-1"), 422)
    record(
        command("award", intervals=[{"start": "2026-11-01T04:05:00Z", "value": "1"}]),
        422,
    )
    record(interval("award", "400"))
    assert (
        record(noop) == unchanged
        and record(file) == saved
        and read()[0]["awardMw"] == "400"
    )
    print(
        "PASS PJM generation booking, location exclusions, RT-11, RT-12, RT-14 and E2E-04 generation facts"
    )


def risk_worker(
    query: Callable[[str], str], manifest: dict[str, Any], dotnet: Path
) -> Callable[[], None]:
    """Run one queued job under the separate risk worker login."""
    provision_worker(query, manifest)
    stage = Path(query("SHOW unix_socket_directories;")).resolve()
    connection = stage / "risk-worker-connection"
    connection.write_text(
        f"Host={stage};Port={query('SHOW port;').strip()};"
        f"Database={query('SELECT current_database();').strip()};"
        "Username=preview_risk_worker;SSL Mode=Disable;Timeout=5;"
        "Command Timeout=30;Maximum Pool Size=2"
    )
    connection.chmod(0o600)
    config = stage / "risk-worker.json"
    config.write_text(
        json.dumps(
            {
                "connectionFile": str(connection),
                "leaseSeconds": 30,
                "pollSeconds": 1,
                "timeoutSeconds": 60,
            }
        )
    )
    config.chmod(0o600)
    environment = {
        key: value
        for key, value in os.environ.items()
        if not key.startswith(("PG", "OPENETRM_", "ASPNETCORE_"))
    }
    environment["OPENETRM_RISK_WORKER_CONFIG"] = str(config)

    def run() -> None:
        subprocess.run(
            [
                str(dotnet),
                str(stage / "api/OpenEtrm.Api.dll"),
                "--risk-worker",
                "once",
            ],
            env=environment,
            check=True,
            timeout=90,
        )

    return run


def main() -> None:
    """Launch the test against a fresh preview database."""
    parser = argparse.ArgumentParser()
    parser.add_argument("--pg-bin", required=True)
    parser.add_argument("--dotnet", type=Path, required=True)
    args = parser.parse_args()

    def exercise(query: Callable[[str], str], manifest: dict[str, Any]) -> None:
        catalog = manifest["catalogId"]
        # The synthetic market has one definition revision. Pin the PPA's
        # discount default in the same publication as the book directory.
        default = discount_default(
            catalog,
            str(uuid4()),
            manifest["revisionId"],
            R,
            CURRENCY,
            "interest_rates",
            1,
            "2020-01-01 00:00:00+00",
        )
        pnl_book = f"""INSERT INTO trading.books VALUES ('{catalog}','{PNL_BOOK}',
            'd0000000-0000-0000-0000-000000000001','Generation',1,'2020-01-01 00:00:00+00');"""
        query(
            trading_fixture(catalog).removesuffix("COMMIT;")
            + pnl_book
            + default
            + "\nCOMMIT;"
        )
        query(catalogue_fixture(manifest, manifest["identityIssuer"]))
        with owned_preview_api(query, manifest, args.dotnet) as (url, _, _):
            check_http(url, query, manifest, risk_worker(query, manifest, args.dotnet))

    cluster(
        checks=exercise, fixture_factory=synthetic, arguments=["--pg-bin", args.pg_bin]
    )


if __name__ == "__main__":
    main()
