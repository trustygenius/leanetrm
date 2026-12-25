"""Qualify saved toll delivery and replay on an isolated PostgreSQL preview."""

from __future__ import annotations

import argparse
from datetime import datetime, timedelta
from fractions import Fraction
from pathlib import Path
from typing import TYPE_CHECKING, Any
from uuid import uuid4

from benchmark_ppa_http import HttpFixture
from check_iso_generation_http import BOOK, ROOT, synthetic
from check_iso_virtuals import _build_lmp_csv
from check_reference_editing import main as cluster
from crude_parcel_cost_f6_qualification import owned_preview_api
from preview_client import PreviewClient, initial_frame
from preview_fixture import (
    R,
    catalogue_fixture,
    gas_purchase,
    trade_booking,
    trading_fixture,
)

if TYPE_CHECKING:
    from collections.abc import Callable

PATH = "physical/power-trades/delivery/"
DAY = "2021-01-05"
START = "2021-01-05T15:00:00Z"
END = "2021-01-05T16:00:00Z"
LOCAL_DAY = "2021-01-15"


def plant_fixture(root: Path) -> tuple[str, str, str, dict[str, Any]]:
    """Add one Eastern facility to the generation fixture before sealing."""
    ref, market, grants, manifest = synthetic(root)
    marker = "UPDATE ref_data.revisions SET"
    market = market.replace(
        marker,
        f"""INSERT INTO ref_data.locations
        (catalog_id,revision_id,code,name,type_code,clock_code)
        VALUES ({R},'toll_plant','Synthetic toll plant','test_physical_site','synthetic_eastern');
        {marker}""",
        1,
    )
    return ref, market, grants, manifest


def check_http(url: str, query: Callable[[str], str], manifest: dict[str, Any]) -> None:
    """Reconcile an independently priced hour and restate its native lines."""
    clients = HttpFixture(url, manifest, None)
    editor, trader = clients.editor, clients.client
    frame = initial_frame(trader.call("workspace"), "2020-12-18")["id"]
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
        "resource": "toll_plant",
        "operatorResource": "UNIT_1",
        "tradeDate": "2020-12-18",
        "deliveryFrom": DAY,
        "deliveryTo": "2021-01-06",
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

    trade = trader.call(ROOT + "book", book)["tradeId"]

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
                    "facilityCode": "toll_plant",
                    "clockCode": "synthetic_eastern",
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
    burn_series = meter("unit")
    bind = {
        "requestId": str(uuid4()),
        "tradeId": trade,
        "profileId": profile,
        "burnSeries": burn_series,
    }
    workspace = manifest["workspaceId"]
    query(f"""INSERT INTO security.role_grants
        SELECT gen_random_uuid(), t.principal_id, e.role_id, t.tenant_id, t.workspace_id,
               CURRENT_TIMESTAMP-interval '1 day', CURRENT_TIMESTAMP+interval '1 day', false
        FROM security.workspace_memberships t JOIN security.workspace_memberships u USING(tenant_id,workspace_id)
        JOIN security.role_grants e ON e.principal_id=u.principal_id
        WHERE t.workspace_id='{workspace}' AND t.login_handle='trader' AND u.login_handle='editor';""")
    trader.bootstrap()
    editor.bootstrap()
    assert trader.call("interval-series")["canRevise"]
    trader.call(ROOT + "bind-burn", bind)

    def price(quote: str, value: str) -> dict[str, Any]:
        return {
            "mode": "fixed",
            "quoteCode": quote,
            "fixedPrice": value,
            "curveCode": None,
            "contractId": None,
        }

    valuation = {
        "perspective": "resource_right_holder_v1",
        "measure": "remaining_operating_value_v1",
        "currencyCode": "usd",
        "rightQuantityCode": "test_resource_right_quantity",
        "discounting": False,
        "paymentRule": {**book["payment"], "days": 20},
        "energyPrice": price("test_power_outright", "50"),
        "chargingPrice": None,
        "fuelPrice": price("test_gas_outright", "4"),
        "fuelQuantityBasis": "guaranteed",
        "accessQuoteCode": None,
        "accessPrice": None,
        "accessFeeBasis": None,
        "variablePrice": "3",
        "variableQuantityBasis": "energy_output",
        "startupQuoteCode": None,
        "startupPrice": None,
        "startupFeeBasis": None,
    }
    plan = {
        "snapshotId": frame,
        "facilityId": facility,
        "facilityVersion": 1,
        "grid": {"operatingDate": DAY, "firstInterval": 11},
        "batteryState": None,
        "batteryDispatch": [],
        "thermalState": {
            "at": START,
            "commitment": "online",
            "elapsedMinutes": 180,
            "previousOutputMw": "500",
            "startsUsed": 0,
            "guaranteedHeatRate": "7",
            "guaranteedNoLoadFuelPerHour": "0",
            "guaranteedStartupFuel": "0",
            "terminalPolicy": "require_minimum_times_satisfied",
            "numericalPolicy": "thermal_exact_elapsed_quantity_v1",
        },
        "thermalDispatch": [
            {
                "commitment": "online",
                "outputMw": "500",
                "availableMw": "500",
                "startupInstructionAt": None,
            }
        ],
        "solarRight": None,
        "solarDispatch": [],
        "valuation": valuation,
    }
    booking = dict(
        operationId=str(uuid4()),
        tradeId=None,
        expectedRevision=0,
        bookId=BOOK,
        **parties,
        reason="Synthetic plant right",
        convention="supplied_operating_right_trade_v1",
        plan=plan,
    )
    toll = trader.call("physical/power-trades/book", booking)["tradeId"]
    pair = {"tollId": toll, "generationId": trade}
    terms = dict(
        requestId=str(uuid4()),
        **pair,
        expectedVersion=0,
        contractedMw="500",
        monthlyFee="1000000",
        creditRate="10",
        fuelRule="guaranteed",
        supply=[],
    )
    cutoff = clients.cutoff
    before = cutoff()
    editor.call(PATH + "link", terms, expected=403)
    trader.call(PATH + "link", {**terms, "contractedMw": "501"}, expected=422)

    def another(hour: int, *, fee: bool = False, book_id: str = BOOK) -> str:
        values = (
            valuation
            if not fee
            else {
                **valuation,
                "accessQuoteCode": "test_resource_right_quote",
                "accessPrice": "250",
                "accessFeeBasis": "preview_horizon_once_v1",
            }
        )
        right = {
            **plan,
            "grid": {"operatingDate": DAY, "firstInterval": hour + 1},
            "valuation": values,
            "thermalState": {
                **plan["thermalState"],
                "at": f"{DAY}T{hour + 5:02}:00:00Z",
            },
        }
        return trader.call(
            "physical/power-trades/book",
            {**booking, "operationId": str(uuid4()), "bookId": book_id, "plan": right},
        )["tradeId"]

    legacy = another(11, fee=True)
    other_book = another(12, book_id="d1000000-0000-0000-0000-000000000002")
    for invalid in [legacy, other_book]:
        assert (
            trader.call(PATH + "link", {**terms, "tollId": invalid}, expected=422)[
                "code"
            ]
            == "thermal_toll_delivery_terms"
        )
    receipt = trader.call(PATH + "link", terms)
    assert receipt["version"] == 1 and trader.call(PATH + "link", terms) == receipt
    trader.call(PATH + "link", {**terms, "monthlyFee": "0"}, expected=409)
    trader.call(PATH + "link", {**terms, "requestId": str(uuid4())}, expected=409)

    competing = another(13)
    trader.call(
        PATH + "link",
        {**terms, "requestId": str(uuid4()), "tollId": competing},
        expected=409,
    )

    def read(
        known: str, at: str = END, prior: str | None = None, status: int = 200
    ) -> dict[str, Any]:
        return trader.call(
            PATH + "read",
            {**pair, "knownAt": known, "valuationAt": at, "compareKnownAt": prior},
            expected=status,
        )

    read(before, status=422)
    assert read(cutoff(), START)["hours"][0]["forwardMwh"] == "500"
    print("PASS saved delivery link, authority, conflict, retry and cutoff", flush=True)

    start = datetime.fromisoformat(START)

    # A full Eastern day runs from 05:00Z to 05:00Z: 24 hours at 500 MW, with
    # 7 units of fuel for each MWh. Neither neighbouring local day holds any of it.
    trader.call(
        "physical/power-trades/book",
        {
            **booking,
            "operationId": str(uuid4()),
            "plan": {
                **plan,
                "grid": {"operatingDate": LOCAL_DAY, "firstInterval": 1},
                "thermalState": {
                    **plan["thermalState"],
                    "at": f"{LOCAL_DAY}T05:00:00Z",
                },
                "thermalDispatch": plan["thermalDispatch"] * 24,
            },
        },
    )

    def planned(first: str, end: str) -> dict[str, Fraction]:
        report = operator.call(
            "desk/facility-activity",
            {
                "profileId": profile,
                "context": {
                    "effectiveOn": "2020-12-18",
                    "knowledgeMode": "current",
                    "retained": None,
                    "convention": "facility_business_date_end_utc_v1",
                },
                "from": first,
                "to": end,
            },
        )
        return {
            row["stage"]: Fraction(int(row["numerator"]), int(row["denominator"]))
            for row in report["totals"]
            if row["stage"].startswith("Planned")
        }

    assert planned(LOCAL_DAY, "2021-01-16") == {
        "Planned power output": 12000,
        "Planned fuel input": 84000,
    }, planned(LOCAL_DAY, "2021-01-16")
    for quiet in (("2021-01-14", LOCAL_DAY), ("2021-01-16", "2021-01-17")):
        assert planned(*quiet) == {}, planned(*quiet)
    # A plant on fixed UTC keeps midnight UTC and needs no captured clock.
    day_start = f"""SELECT trading.operating_day_start(jsonb_populate_record(v,
        jsonb_build_object('clock_code',c.code)),'{LOCAL_DAY}')
        FROM physical.power_operating_facility_versions v,(VALUES('%s')) c(code)
        WHERE v.facility_id='{facility}';"""
    instants = {
        clock: datetime.fromisoformat(query(day_start % clock))
        for clock in ("test_utc", "synthetic_eastern")
    }
    assert instants == {
        "test_utc": datetime.fromisoformat(f"{LOCAL_DAY}T00:00:00Z"),
        "synthetic_eastern": datetime.fromisoformat(f"{LOCAL_DAY}T05:00:00Z"),
    }, instants
    print("PASS facility activity follows the plant's local operating day", flush=True)

    def record(kind: str, values: list[str | None]) -> None:
        trader.call(
            ROOT + ("record-burn" if kind == "burn" else "record"),
            {
                "requestId": str(uuid4()),
                "tradeId": trade,
                "operatingDate": DAY,
                "kind": kind,
                "reason": "Synthetic delivery readings",
                "intervals": [
                    {
                        "start": (start + timedelta(minutes=i * 5))
                        .isoformat()
                        .replace("+00:00", "Z"),
                        "value": v,
                    }
                    for i, v in enumerate(values)
                ],
            },
        )

    def evidence(
        kind: str,
        version: int,
        amount: str | None,
        source: str = "Operator statement",
        status: int = 200,
    ) -> dict[str, Any]:
        body = dict(
            **pair,
            requestId=str(uuid4()),
            expectedVersion=version,
            source=source,
            cause="owner_forced" if kind == "outage" else None,
            value=amount,
        )
        body.update({"from": START, "to": END})
        result = trader.call(PATH + kind, body, expected=status)
        if status == 200:
            assert trader.call(PATH + kind, body) == result
        return result

    record("instruction", ["400"] * 12)
    unawarded = read(cutoff(), START)
    assert unawarded["hours"][0]["fuelGap"] == "no_award"
    assert unawarded["hours"][0]["planningFuel"] == "2800"
    assert unawarded["totals"]["toll"] is None
    record("instruction", [None] * 12)
    record("award", ["500"])
    record("available", ["400"] * 12)
    record("meter", ["34"] * 4 + ["33"] * 8)
    record("burn", ["2800"])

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

    publish(source("DA", 60, "da_hrl_lmps", "da_hourly_lmp", node), 60, [50])
    rt = source("RT", 5, "rt_five_min_lmps", "rt_physical_interval_lmp", node)
    publish(rt, 5, [80])
    evidence("outage", 0, "0")
    original = cutoff()
    delivered = read(original)
    hour = delivered["hours"][0]
    identity = delivered["identity"]
    assert identity["facilityId"] == facility and identity["facilityVersion"] == 1
    assert identity["tollRevision"] == identity["generationRevision"] == 1
    assert identity["guaranteedHeatRate"] == "7"
    assert identity["plan"][0]["plannedMw"] == "500"
    assert identity["plan"][0]["guaranteedFuel"] == "3500"
    assert hour["generation"] == "17000" and hour["closed"]
    assert hour["holderFuel"] == "2800" and hour["ownerFuel"] == "0"
    assert delivered["totals"]["plantMargin"] == "4600"
    assert delivered["fees"][0]["netFee"] == "999000"
    assert delivered["gas"][0]["required"] == "2800"
    assert not delivered["gas"][0]["matched"]  # partial gas day
    assert delivered["supply"][0]["cutoff"] == delivered["knownAt"]

    determination = trader.call(
        ROOT + "determine",
        {
            "requestId": str(uuid4()),
            "tradeId": trade,
            "operatingDate": DAY,
            "valuationAt": "2021-01-06T05:00:00Z",
        },
    )
    assert determination["sequence"] == 1
    assert not read(cutoff(), "2021-01-06T05:00:00Z")["days"][0]["stale"]
    record("meter", ["44"])
    revised = cutoff()
    corrected = read(revised, prior=original)
    assert corrected["hours"][0]["ownerFuel"] == "-70"
    assert corrected["previous"]["hours"] == delivered["hours"]
    assert corrected["previous"]["history"] == delivered["history"]
    assert corrected["totals"]["plantMargin"] == "5090"
    assert {r["kind"]: r["difference"] for r in corrected["changes"]} == {
        "deviation": "800",
        "fuel_in_kind": "-280",
        "variable_cost": "-30",
    }
    assert len(corrected["changes"]) == 3
    assert read(revised, "2021-01-06T05:00:00Z")["days"][0]["stale"]
    assert read(original) == delivered
    print(
        "PASS TL-05/07/10 native deviations, burn, stale determination and signed correction",
        flush=True,
    )

    evidence("outage", 1, "450")
    reduced = cutoff()
    assert read(reduced, prior=revised)["changes"][0]["difference"] == "-500"
    evidence("outage", 2, None)
    assert read(cutoff())["fees"][0]["credit"] == "0"
    evidence("start", 0, "125", " ", 422)
    evidence("start", 0, "125")
    started = read(cutoff(), prior=reduced)
    assert started["totals"]["plantMargin"] == "4965"
    assert {row["kind"]: row["difference"] for row in started["changes"]} == {
        "start": "-125",
        "credit": "-500",
    }
    due = read(cutoff(), "2021-02-05T00:00:00Z")["totals"]
    assert (
        due["generationDue"] and due["combined"] is None and due["plantMargin"] is None
    )
    print(
        "PASS TL-12 fee credit revision, withdrawal, start evidence and payment boundary",
        flush=True,
    )

    record("meter", [None])
    gap = read(cutoff())
    assert gap["hours"][0]["slots"][0]["gap"] == "reading_missing"
    assert gap["totals"]["plantMargin"] is None
    record("meter", ["44"])
    trader.call(
        PATH + "link",
        {
            **terms,
            "requestId": str(uuid4()),
            "expectedVersion": 1,
            "fuelRule": "metered",
        },
    )
    record("burn", [None])
    assert read(cutoff())["hours"][0]["fuelGap"] == "burn_missing"
    record("burn", ["3200"])
    assert read(cutoff())["hours"][0]["holderFuel"] == "3200"
    assert read(original) == delivered

    context = {
        "snapshotId": frame,
        "convention": "physical_gas_fixed_quantity_v4",
        "knowledgeMode": "current",
    }
    catalog = trader.call("gas/catalog", context)

    def buy(point: str) -> tuple[str, str]:
        purchase = gas_purchase(context, catalog, point=point, fee=None)
        purchase["physicalSides"][0].update(
            quantity="3500", deliveryFrom="2021-01-05", deliveryTo="2021-01-06"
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

    def select(ids: list[str], status: int = 200) -> dict[str, Any]:
        return trader.call(
            PATH + "link",
            {
                **terms,
                "requestId": str(uuid4()),
                "expectedVersion": 2,
                "fuelRule": "metered",
                "supply": [
                    {"gasDay": DAY, "obligationId": identity} for identity in ids
                ],
            },
            expected=status,
        )

    select([obligation, obligation], 422)
    wrong = select([wrong_point], 422)
    assert wrong["code"] == "delivery_supply", wrong
    assert select([obligation])["version"] == 3
    without = cutoff()
    for kind, amount in [
        ("confirmed", "3500"),
        ("scheduled", "3000"),
        ("allocated", "2950"),
    ]:
        trader.call(
            "gas/quantities/record",
            {
                "context": context,
                "tradeId": gas,
                "expectedRevision": 1,
                "operationId": str(uuid4()),
                "obligationId": obligation,
                "kind": kind,
                "status": "provisional",
                "day": DAY,
                "quantity": amount,
                "evidence": "Synthetic delivery",
                "expectedPreviousId": None,
            },
        )
    supplied = read(cutoff())
    row = supplied["gas"][0]
    assert (
        row["confirmed"] == "3500"
        and row["scheduled"] == "3000"
        and row["allocated"] == "2950"
    )
    assert row["required"] == "3200" and row["scheduledBalance"] == "200"
    assert (
        row["pipelineCut"] == "500"
        and row["openFuel"] is None
        and row["burnLessAllocation"] is None
    )
    assert (
        supplied["totals"]["combined"] is None
        and supplied["totals"]["purchaseValueUnavailable"]
    )
    assert read(without)["gas"][0]["confirmed"] == "0"
    assert supplied["history"][-1]["obligations"] == [
        {"gasDay": DAY, "obligationId": obligation}
    ]
    old_terms = cutoff()
    evidence("start", 1, None)
    trader.call(
        PATH + "link",
        {
            **terms,
            "requestId": str(uuid4()),
            "expectedVersion": 3,
            "monthlyFee": "900000",
            "fuelRule": "metered",
            "supply": [{"gasDay": DAY, "obligationId": obligation}],
        },
    )
    restated = read(cutoff(), prior=old_terms)
    assert restated["fees"][0]["netFee"] == "900000"
    assert restated["previous"]["fees"] == supplied["fees"]
    assert len(restated["changes"]) == 2
    assert {r["kind"]: r["difference"] for r in restated["changes"]} == {
        "capacity": "100000",
        "start": "125",
    }
    assert trader.call(PATH + "link", terms) == receipt
    assert read(original) == delivered
    print(
        "PASS TL-04 supply identity, gas-day cut, metered fuel and historical replay",
        flush=True,
    )

    # Reverse booking order. The right spans the whole intersection of this
    # short participation term with the January 4 gas day.
    previous = "2021-01-04"
    from_at = previous + "T15:00:00Z"
    retained = {
        **plan,
        "grid": {"operatingDate": previous, "firstInterval": 11},
        "thermalState": {**plan["thermalState"], "at": from_at},
        "thermalDispatch": plan["thermalDispatch"] * 14,
    }
    earlier_toll = trader.call(
        "physical/power-trades/book",
        {**booking, "operationId": str(uuid4()), "plan": retained},
    )["tradeId"]
    prior_book = {
        **book,
        "requestId": str(uuid4()),
        "deliveryFrom": previous,
        "deliveryTo": DAY,
        "awardSeries": series("da_award_power", 60, "prior_"),
        "availableSeries": series("available_power", 5, "prior_"),
        "instructionSeries": series("rt_dispatch_power", 5, "prior_"),
        "meterSeries": series("metered_energy", 5, "prior_"),
    }
    generation = trader.call(ROOT + "book", prior_book)["tradeId"]
    trader.call(
        ROOT + "bind-burn",
        {
            **bind,
            "requestId": str(uuid4()),
            "tradeId": generation,
            "burnSeries": meter("prior"),
        },
    )
    earlier_pair = {"tollId": earlier_toll, "generationId": generation}
    trader.call(PATH + "link", {**terms, **earlier_pair, "requestId": str(uuid4())})
    trader.call(
        PATH + "link",
        {
            **terms,
            "generationId": generation,
            "requestId": str(uuid4()),
            "expectedVersion": 3,
        },
        expected=409,
    )
    trader.call(
        ROOT + "record",
        {
            "requestId": str(uuid4()),
            "tradeId": generation,
            "operatingDate": previous,
            "kind": "award",
            "reason": "Synthetic partial award",
            "intervals": [{"start": from_at, "value": "300"}],
        },
    )
    known = cutoff()
    matched = trader.call(
        PATH + "read", {**earlier_pair, "valuationAt": from_at, "knownAt": known}
    )
    coverage = trader.call(
        ROOT + "fuel-coverage",
        {
            "tradeId": generation,
            "gasDay": previous,
            "effectiveAt": from_at,
            "knownAt": known,
            "obligationIds": [],
        },
    )
    assert matched["hours"][0]["forwardMwh"] == "200"
    assert matched["gas"][0]["matched"] and matched["gas"][0]["required"] == "49000"
    assert matched["gas"][0]["openFuel"] == coverage["openFuel"] == "2100"
    assert matched["supply"][0]["cutoff"] == coverage["knownAt"]
    assert (
        matched["supply"][0]["reference"]["revisionId"]
        == coverage["isoReferenceRevisionId"]
    )
    print(
        "PASS reverse booking order, open handoff and full-span commitment comparison",
        flush=True,
    )


def main() -> None:
    """Launch the test against a fresh preview database."""
    parser = argparse.ArgumentParser()
    parser.add_argument("--pg-bin", required=True)
    parser.add_argument("--dotnet", type=Path, required=True)
    args = parser.parse_args()

    def exercise(query: Callable[[str], str], manifest: dict[str, Any]) -> None:
        catalog = manifest["catalogId"]
        query(trading_fixture(catalog))
        query(catalogue_fixture(manifest, manifest["identityIssuer"]))
        with owned_preview_api(query, manifest, args.dotnet) as (url, _, _):
            check_http(url, query, manifest)

    cluster(
        checks=exercise,
        fixture_factory=plant_fixture,
        arguments=["--pg-bin", args.pg_bin],
    )


if __name__ == "__main__":
    main()
