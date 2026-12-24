"""E2E-04: settle one synthetic PJM operating week on an isolated PostgreSQL preview."""

from __future__ import annotations

import argparse
from copy import deepcopy
from datetime import datetime, timedelta
from fractions import Fraction
from pathlib import Path
from typing import TYPE_CHECKING, Any
from uuid import uuid4

from benchmark_ppa_http import HttpFixture
from check_iso_generation_http import BOOK, ROOT
from check_iso_virtuals import TRADES_VIEW, _build_lmp_csv
from check_power_output_settlement import WHOLE, january_quotes
from check_power_product_resolution import (
    INDEX,
    LOCATION,
    delivery,
    prepare_market,
    request,
)
from check_reference_editing import main as cluster
from check_thermal_toll_delivery_http import PATH, plant_fixture
from check_thermal_toll_extrinsic_api import scenario_request
from crude_parcel_cost_f6_qualification import owned_preview_api
from exact_values import fraction
from power_collection_fixture import Collector
from preview_client import PreviewClient, example_frame, initial_frame
from preview_fixture import (
    CAT,
    REV,
    M,
    R,
    catalogue_fixture,
    gas_purchase,
    trade_booking,
    trading_fixture,
)
from price_publication_fixture import index_binding

if TYPE_CHECKING:
    from collections.abc import Callable

DAY = "2021-01-11"
START = DAY + "T05:00:00Z"
END = "2021-01-18T16:00:00Z"  # After both the final PJM hour and the last Central gas day.
FIRST = datetime.fromisoformat(START)
RISK_AT = "2021-01-10T20:00:00Z"
MARK = "week_rt"
HOURS = 168
CUT = range(10, 14)
OUTAGE = 2 * 24 + 10
DERATE = 4 * 24 + 11
# The first hour is reserved for startup notice. Four hours lost to fuel,
# one to the owner and a further 100 MWh derate settle against the DA award.
AWARD = 167 * 500
OUTPUT = AWARD - 2000 - 500 - 100
REVENUE = AWARD * 50 - 2000 * 80 - 500 * 100 - 100 * 80


def day(index: int) -> str:
    """Return the PJM operating date relative to Monday."""
    return (FIRST.date() + timedelta(days=index)).isoformat()


def stamp(hour: int, minutes: int = 0) -> str:
    """Map the winter week to UTC independently of the captured grid."""
    return (
        (FIRST + timedelta(hours=hour, minutes=minutes))
        .isoformat()
        .replace("+00:00", "Z")
    )


def week_fixture(root: Path) -> tuple[str, str, str, dict[str, Any]]:
    """Publish monthly fuel and power observations and the Monday deviation mark."""
    ref, market, grants, manifest = plant_fixture(root)
    marker = "UPDATE ref_data.revisions SET"
    market = market.replace(
        marker,
        f"""INSERT INTO ref_data.locations
        (catalog_id,revision_id,code,name,type_code,clock_code)
        VALUES ({R},'notice_case','Synthetic notice case','test_physical_site','synthetic_eastern');
        {marker}""",
        1,
    )
    market = january_quotes(prepare_market(market, manifest), manifest)
    frames = manifest["frames"]
    opening = next(f for f in frames if f["at"].startswith("2020-12-18"))
    update = next(f for f in frames if f["at"].startswith("2021-01-09"))
    definitions, marks = [], []
    delivery_pins = {}
    for code, commodity, start, end, old, new in [
        ("week_power", "power", "2021-01-01", "2021-02-01", 60, 50),
        ("week_gas", "gas", "2021-01-01", "2021-02-01", 3, 4),
        (MARK, "power", DAY, day(1), 80, 80),
    ]:
        contract, series = str(uuid4()), str(uuid4())
        target = "test_power_target" if commodity == "power" else "test_index_target"
        quote = f"test_{commodity}_outright"
        definitions.append(f"""INSERT INTO market_data.curves VALUES({M},'{code}',{R},'test_{commodity}',
            'test_hub_a','{quote}','test_uniform','{target}','direct','fixture','trader_mark','Synthetic {code}');
            INSERT INTO market_data.contracts VALUES({M},'{contract}',{R},'forward','{start}','{end}','2021-01-31T23:00:00Z',NULL);
            INSERT INTO market_data.series VALUES({M},'{series}','{code}',{R},'{contract}','{quote}',NULL);
            INSERT INTO market_data.curve_members VALUES({M},'{code}','{contract}',0);""")
        for frame, price in ((opening, old), (update, new)):
            pin = str(uuid4())
            if frame is update:
                delivery_pins[code] = pin
            frame["observationIds"].append(pin)
            frame["curveContracts"][code] = [contract]
            marks.append(f"""INSERT INTO market_data.observations VALUES('{CAT}','{pin}','{REV}',
                '{series}',{R},'fixture','{code}_{price}_{frame["at"][:10]}','1','trader_mark','final',
                '{frame["at"]}',clock_timestamp(),{price},NULL);""")
    for at in [RISK_AT, END, *(f"2021-02-0{n}T16:00:00Z" for n in range(1, 5))]:
        frame = {**deepcopy(update), "at": at}
        if at == END:
            # Delivery projects only the saved power, fuel and deviation marks.
            frame["observationIds"] = list(delivery_pins.values())
            frame["curveContracts"] = {
                code: frame["curveContracts"][code] for code in delivery_pins
            }
        frames.append(frame)
    # The fuel profile and the booked right must name the same curve.
    market = market.replace("'test_gas','local_gas',", "'test_gas','week_gas',")
    marker = "DO $gas$ BEGIN IF to_regclass('market_data.gas_valuation_groups')"
    assert marker in market
    market = market.replace(marker, "\n".join(definitions) + "\n" + marker, 1)
    return (
        ref,
        market.rsplit("COMMIT;", 1)[0] + "\n".join(marks) + "\nCOMMIT;",
        grants,
        manifest,
    )


def residual(
    client: PreviewClient, query: Callable[[str], str], manifest: dict[str, Any]
) -> int:
    """Derive the week's peak mark from five fixed days and the January quote."""
    frame = initial_frame(client.call("workspace"), "2020-12-21")["id"]
    catalog = client.call("custom-curves")
    product = next(p for p in catalog["powerProducts"] if p["code"] == "pjm")
    prices = client.call("price-publications?snapshotId=" + frame)
    member = next(
        i
        for i in prices["indices"]
        if i["key"]["code"] == INDEX and i["quote"]["code"] == "test_power_outright"
    )
    publication = str(uuid4())

    def key() -> dict[str, Any]:
        return {"catalogId": prices["catalogId"], "id": str(uuid4()), "version": 1}

    source = manifest["powerProductSource"]
    refs = prices["references"]
    definition = {
        "key": {**key(), "id": publication},
        "references": refs,
        "publisher": {"key": key(), "name": "Synthetic hourly publisher"},
        "name": "Synthetic PJM power",
        "commodities": [member["commodity"]],
        "indices": [
            index_binding(
                member, symbol="WEEK_RT", statistic="real_time_hourly_total_lmp"
            )
        ],
        "calendar": {"revision": refs, "code": "synthetic_eastern_holidays"},
        "clock": {"revision": refs, "code": "synthetic_eastern"},
        "implementation": "power_captured_hourly_v1",
    }
    client.call(
        "price-publications/save",
        {
            "requestId": str(uuid4()),
            "snapshotId": frame,
            "expectedVersion": 0,
            "definition": definition,
        },
    )
    hours = dict(
        implementation="flat_forward_only_v1",
        profileMapping="exact_native_grid_terms_v1",
        product=product["id"],
        productVersion=str(product["version"]),
        profile="test_hourly_eastern",
        market="RT",
        settlementPublication=publication,
        settlementVersion="1",
        settlementIndex=INDEX,
        settlementSource=source,
        settlementPolicy="captured_required_for_ended_v1",
        projectionPolicy=WHOLE,
        **{"from": "2021-01-01", "to": "2021-02-01"},
    )
    recipe = {
        "code": "week_residual",
        "name": "January whole month",
        "output": "result",
        "nodes": [
            {
                "id": "peak",
                "kind": "source",
                "parameters": {"curve": "test_jan_peak"},
                "inputs": {},
            },
            {
                "id": "off",
                "kind": "source",
                "parameters": {"curve": "test_jan_off"},
                "inputs": {},
            },
            {
                "id": "hours",
                "kind": "power_intervals",
                "parameters": hours,
                "inputs": {"peak": "peak", "offPeak": "off"},
            },
            {
                "id": "result",
                "kind": "output",
                "parameters": {},
                "inputs": {"values": "hours"},
            },
        ],
    }
    saved = client.call(
        "custom-curves/save",
        {
            "requestId": str(uuid4()),
            "snapshotId": frame,
            "definition": recipe,
            "layout": {},
        },
    )
    client.call("profile", {"profile": "approver"})
    client.call(
        "custom-curves/publish",
        {
            "snapshotId": frame,
            "requestId": str(uuid4()),
            "shockDefault": {"basis": "absolute", "amount": "0.01", "ticks": None},
            "id": saved["id"],
            "version": 1,
            "generation": saved["generation"],
        },
    )
    client.call(
        "power-location-bindings",
        {
            "requestId": str(uuid4()),
            "definitionRevisionId": manifest["revisionId"],
            "location": LOCATION,
            "market": "RT",
            "deliveryFrom": "2021-01-01T05:00:00Z",
            "deliveryTo": "2021-02-01T05:00:00Z",
            "curveId": saved["id"],
            "policy": "follow_location_activation_v1",
            "reason": "Synthetic January power",
            "segments": [
                {
                    "effectiveFrom": "2020-01-01",
                    "effectiveTo": "2032-01-01",
                    "version": 1,
                    "outputNode": "result",
                }
            ],
        },
    )
    collector = Collector(
        query,
        manifest,
        {"rt": {"provider": "PJM", "sourceId": source, "clock": "synthetic_eastern"}},
    )
    for date in range(4, 9):
        label = f"2021-01-{date:02}"
        collector.publish(
            "rt",
            label,
            datetime.fromisoformat(label + "T05:00:00Z"),
            24,
            60,
            ["90"] * 24,
            1,
        )
    client.call("profile", {"profile": "trader"})
    snapshot = initial_frame(client.call("workspace"), "2021-01-09")["id"]
    body = request(
        manifest,
        snapshot,
        client.call("interval-series")["knownAt"],
        "peak",
        product,
        "2021-01-01T05:00:00Z",
        "2021-02-01T05:00:00Z",
    )
    body["terms"]["delivery"].update({"from": "2021-01-01", "to": "2021-02-01"})
    body["terms"]["memberships"][0]["side"]["location"] = LOCATION
    body["detailMonths"] = ["2021-01-01"]
    result = client.call("ppa/preview", body)
    assert result["receipt"]["powerLocations"][0]["settlement"]["projection"] == WHOLE
    hourly = [
        fraction(r["amount"]) / fraction(r["quantity"])
        for r in delivery(result)["rows"]
    ]
    assert hourly == [90] * 80 + [50] * 240 and sum(hourly) == 320 * 60
    return int(hourly[80])


def check_http(url: str, query: Callable[[str], str], manifest: dict[str, Any]) -> None:
    """Carry the same saved pair, supply and market through every cut."""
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

    def series(kind: str, minutes: int) -> str:
        return editor.call(
            "interval-series/define",
            {
                "requestId": str(uuid4()),
                "kind": kind,
                "code": "unit_" + kind,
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
        "snapshotId": initial_frame(trader.call("workspace"), "2021-01-09")["id"],
        "definitionRevisionId": manifest["revisionId"],
        "nodeId": node,
        "bookId": BOOK,
        "isoAccountId": account["accountId"],
        "resource": "toll_plant",
        "operatorResource": "UNIT_1",
        "tradeDate": "2021-01-09",
        "deliveryFrom": DAY,
        "deliveryTo": day(7),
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
            "version": "pjm_da_normal_release_replay_v1",
            "anchor": "interval_end",
            "offsetMinutes": 0,
        },
        "awardProfile": "da_award_flat_within_interval_v1",
        "meterGrid": "native_interval_meter_v1",
        "deadline": {"version": "meter_due_v1", "offsetMinutes": 60},
        "meterRange": "net_output_nonnegative_v1",
        "pendingRule": "gap_until_actual_v1",
        "expectedOutput": "instruction_else_award_capped_by_available_v1",
        "contractRule": "operating_day_contract_v1",
        "mark": MARK,
        "awardSeries": series("da_award_power", 60),
        "instructionSeries": series("rt_dispatch_power", 5),
        "availableSeries": series("available_power", 5),
        "meterSeries": series("metered_energy", 5),
    }

    trade = trader.call(ROOT + "book", book)["tradeId"]

    def burn_meter() -> str:
        return editor.call(
            "interval-series/define",
            {
                "requestId": str(uuid4()),
                "kind": "metered_energy",
                "code": "unit_burn",
                "name": "Synthetic fuel",
                "clock": "synthetic_eastern",
                "intervalMinutes": 60,
                "specification": "test_gas_quantity",
            },
        )["seriesId"]

    facility = str(uuid4())
    facility_request: dict[str, Any] = {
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
                    "minimumOutputMw": "100",
                    "maximumOutputMw": "500",
                    "rampUpMwPerHour": "500",
                    "rampDownMwPerHour": "500",
                    "startupMaximumOutputMw": "500",
                    "shutdownMaximumOutputMw": "500",
                    "minimumUpMinutes": 60,
                    "minimumDownMinutes": 60,
                    "startupLeadMinutes": 60,
                    "maximumStarts": 4,
                    "consumptionHeatRate": "7",
                    "consumptionNoLoadFuelPerHour": "0",
                    "consumptionStartupFuel": "0",
                },
                "implementation": "structured_power_facility_v1",
            },
        },
    }
    editor.call("physical/power-facilities/save", facility_request)
    replica = deepcopy(facility_request)
    replica["requestId"] = str(uuid4())
    replica["facility"]["id"] = scenario_id = str(uuid4())
    replica["facility"]["terms"]["facilityCode"] = "notice_case"
    editor.call("physical/power-facilities/save", replica)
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
        "powerAssignment": "week_power",
    }

    def save_profile(**changes: str) -> str:
        return operator.call(
            "desk/facility-profile",
            {"operationId": str(uuid4()), "record": {**profile_terms, **changes}},
        )["id"]

    profile = save_profile()
    burn_series = burn_meter()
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

    catalog = trader.call("physical/power-facilities/catalog", {"snapshotId": frame})
    assert "synthetic_eastern" in catalog["thermalPlanClockCodes"]

    def price(commodity: str) -> dict[str, Any]:
        code = "week_" + commodity
        (contract,) = (
            row["contractId"]
            for row in catalog["priceContracts"]
            if row["curveCode"] == code
        )
        return {
            "mode": "selected_contract_flat_v1",
            "quoteCode": f"test_{commodity}_outright",
            "fixedPrice": None,
            "curveCode": code,
            "contractId": contract,
        }

    valuation = {
        "perspective": "resource_right_holder_v1",
        "measure": "remaining_operating_value_v1",
        "currencyCode": "usd",
        "rightQuantityCode": "test_resource_right_quantity",
        "discounting": False,
        "paymentRule": {**book["payment"], "days": 20},
        "energyPrice": price("power"),
        "chargingPrice": None,
        "fuelPrice": price("gas"),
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
        "grid": {"operatingDate": DAY, "firstInterval": 1},
        "batteryState": None,
        "batteryDispatch": [],
        "thermalState": {
            "at": START,
            "commitment": "offline",
            "elapsedMinutes": 60,
            "previousOutputMw": "0",
            "startsUsed": 0,
            "guaranteedHeatRate": "7",
            "guaranteedNoLoadFuelPerHour": "0",
            "guaranteedStartupFuel": "0",
            "terminalPolicy": "require_minimum_times_satisfied",
            "numericalPolicy": "thermal_exact_elapsed_quantity_v1",
        },
        "thermalDispatch": [
            {
                "commitment": "online" if h else "offline",
                "outputMw": "500" if h else "0",
                "availableMw": "500",
                "startupInstructionAt": START if h == 1 else None,
            }
            for h in range(HOURS)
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
    assert trader.call(PATH + "link", terms)["version"] == 1
    assert (
        trader.call(
            "physical/power-trades/get", {"snapshotId": frame, "tradeId": toll}
        )["terms"]
        == booking
    )
    print("PASS Eastern thermal week, PJM position and saved delivery link", flush=True)
    peak = residual(editor, query, manifest)
    print("PASS whole-month residual", peak, flush=True)

    editor.call("profile", {"profile": "editor"})
    weekly_option(editor, trader, frame, toll, manifest["revisionId"])
    supplies = supply_week(trader, frame)
    # Select the cut day's purchase on the saved link. G5 independently
    # reconciles all eight daily supply heads below.
    obligations = [{"gasDay": DAY, "obligationId": supplies[DAY]["obligationId"]}]
    link = {
        **terms,
        "requestId": str(uuid4()),
        "expectedVersion": 1,
        "supply": obligations,
    }
    assert trader.call(PATH + "link", link)["version"] == 2
    print("PASS supply link", flush=True)
    risk = PreviewClient(url)
    risk.bootstrap()
    risk.call("profile", {"profile": "risk"})
    context = {
        "snapshotId": initial_frame(trader.call("workspace"), "2021-01-09")["id"],
        "convention": "physical_gas_fixed_quantity_v4",
        "knowledgeMode": "current",
    }
    for date, supply in supplies.items():
        gas_quantity(
            trader,
            context,
            date,
            supply,
            "scheduled",
            supply["quantity"] - (14000 if date == DAY else 0),
        )
    lmps(editor, book, peak)
    print("PASS native market observations", flush=True)
    awards = [record(trader, trade, "award", 0, [0] + [500] * 23)]
    record(trader, trade, "available", CUT.start, [0] * 48)
    check_risk(risk, trade)
    check_value(trader, toll, frame, peak, booking, scenario_id)
    for d in range(1, 7):
        awards.append(record(trader, trade, "award", 24 * d, [500] * 24))
    record(trader, trade, "available", OUTAGE, [0] * 12)
    outage = dict(
        **pair,
        requestId=str(uuid4()),
        expectedVersion=0,
        source="Synthetic forced outage log 17",
        cause="owner_forced",
        value="0",
        **{"from": stamp(OUTAGE), "to": stamp(OUTAGE + 1)},
    )
    assert trader.call(PATH + "outage", outage)["version"] == 1
    readings, burns = [], []
    for d in range(7):
        hours = range(24 * d, 24 * d + 24)
        readings.append(
            record(trader, trade, "meter", 24 * d, [q for h in hours for q in meter(h)])
        )
        burns.append(
            record(trader, trade, "burn", 24 * d, [7 * sum(meter(h)) for h in hours])
        )
    end_frame = example_frame(trader, END)["id"]
    after = {**context, "snapshotId": end_frame}
    for date, supply in supplies.items():
        loss = {DAY: 14000, day(2): 3500, day(4): 700}.get(date, 0)
        gas_quantity(
            trader, after, date, supply, "allocated", supply["quantity"] - loss
        )
    known = clients.cutoff()
    for index in range(-1, 7):
        date = day(index)
        supply = supplies[date]
        coverage = trader.call(
            ROOT + "fuel-coverage",
            {
                "tradeId": trade,
                "gasDay": date,
                "effectiveAt": END,
                "knownAt": known,
                "obligationIds": [supply["obligationId"]],
            },
        )
        assert (
            coverage["gasClock"] == "synthetic_central"
            and coverage["startMinute"] == 540
        )
        assert coverage["profileId"] == profile and coverage["plantId"] == facility
        assert coverage["awardCoverage"]["complete"] and coverage["openFuel"] == "0"
        assert (
            coverage["impliedFuel"]
            == coverage["confirmedSupply"]
            == coverage["nominatedSupply"]
            == str(supply["quantity"])
        )
        assert {r["kind"]: r["revisionId"] for r in coverage["supplyHeads"]} == supply[
            "heads"
        ]
        hours = {-1: 10, 6: 14}.get(index, 24)
        assert len(coverage["burn"]) == hours
        assert all(
            head["tradeId"] == supply["tradeId"]
            and head["obligationId"] == supply["obligationId"]
            for head in coverage["supplyHeads"]
        )
        assert coverage["burnSeries"] == burn_series
        assert coverage["actualBurn"] == coverage["allocatedSupply"]
        supply["burn"] = int(coverage["actualBurn"])
        assert coverage["burnLessAllocation"] == ("0" if hours == 24 else None)
        if date == DAY:
            assert (
                coverage["pipelineCut"] == "14000"
                and coverage["fuelLimitedMwh"] == "10000"
            )
            assert (
                coverage["energyShortfallMwh"] == "2000"
                and coverage["actualBurn"] == "70000"
            )
            assert coverage["burnLessAllocation"] == "0"
    check_pipeline(trader, after, supplies[DAY])
    print(
        "PASS Central gas-day boundary, eight nominations, pipeline cut and metered burn",
        flush=True,
    )
    check_settlement(
        clients,
        risk,
        pair,
        book,
        facility,
        bind,
        link,
        outage,
        supplies,
        awards,
        readings,
        burns,
        end_frame,
    )


def check_value(
    trader: PreviewClient,
    toll: str,
    frame: str,
    peak: int,
    booking: dict[str, Any],
    scenario_id: str,
) -> None:
    """Reprice the saved plan and isolate the effect of a binding hour of notice."""
    path = "physical/power-trades/"
    selected = {"snapshotId": frame, "tradeId": toll}
    original = trader.call(path + "valuation", selected)["valuation"]
    assert fraction(original["value"]) == AWARD * (60 - 3 * 7 - 3)
    context = {
        "snapshotId": frame,
        "convention": "trading_workspace_v1",
        "knowledgeMode": "current",
    }
    # The scenario route accepts 32 KiB. Replay Monday's decisions on an
    # identical first-day slice in a separate book, outside settlement and risk.
    monday = deepcopy(booking)
    monday.update(
        bookId="d1000000-0000-0000-0000-000000000002",
        operationId=str(uuid4()),
        reason="Synthetic Monday notice scenario",
    )
    monday["plan"]["facilityId"] = scenario_id
    monday["plan"]["thermalDispatch"] = monday["plan"]["thermalDispatch"][:24]
    reference = trader.call(path + "book", monday)["tradeId"]
    monday_mwh = 23 * 500
    tree = scenario_request(context, reference, FIRST, 24)
    tree["inputs"].update(startupCost=0, rampDownMinutes=60)
    # Two equally likely, persistent regimes. The initial 60 and 3 are
    # the unconditional means. Even the high path cannot earn the first hour.
    for h, step in enumerate(tree["inputs"]["steps"]):
        step["nodes"] = [
            {
                "parent": branch if h else -1,
                "probability": 1 if h else 0.5,
                "powerPerMwh": p,
                "fuelPerUnit": 3,
            }
            for branch, p in enumerate((110, 10))
        ]
    result = trader.call(path + "extrinsic/scenarios", tree)["result"]
    assert result["model"] == "thermal_toll_binding_notice_tree_v1"
    assert (
        result["expectedMwh"] == monday_mwh / 2 and result["expectedStarts"] == 0.5
    ), result
    assert result["intrinsicPv"] == monday_mwh * 36
    assert (
        result["operatingPv"] == monday_mwh * 43
        and result["extrinsicPv"] == monday_mwh * 7
    )
    updated = initial_frame(trader.call("workspace"), "2021-01-09")["id"]
    rerun = trader.call(path + "valuation", {**selected, "snapshotId": updated})[
        "valuation"
    ]
    assert fraction(rerun["value"]) == AWARD * (peak - 4 * 7 - 3)
    tree["context"]["snapshotId"] = updated
    for index, step in enumerate(tree["inputs"]["steps"]):
        step["nodes"] = [
            {
                "parent": 0 if index else -1,
                "probability": 1,
                "powerPerMwh": peak if index < 23 else 15,
                "fuelPerUnit": 4,
            }
        ]
    # Avoid the loss-making final hour while the first hour remains unavailable.
    result = trader.call(path + "extrinsic/scenarios", tree)["result"]
    assert result["expectedMwh"] == monday_mwh - 500 and result["expectedStops"] == 1, (
        result
    )
    assert result["operatingPv"] == result["intrinsicPv"] == (monday_mwh - 500) * 19
    assert result["extrinsicPv"] == 0
    print(
        "PASS monthly marks, notice-constrained intrinsic, option value and re-optimisation",
        flush=True,
    )


def supply_week(trader: PreviewClient, frame: str) -> dict[str, dict[str, Any]]:
    """Book the two partial gas days and six full gas days, preserving each daily head."""
    context = {
        "snapshotId": frame,
        "convention": "physical_gas_fixed_quantity_v4",
        "knowledgeMode": "current",
    }
    catalog = trader.call("gas/catalog", context)
    supplies: dict[str, dict[str, Any]] = {}
    for first, last, quantity in [(-1, 0, 31500), (0, 6, 84000), (6, 7, 49000)]:
        ticket = gas_purchase(context, catalog, fee=None)
        ticket["bookId"] = BOOK
        ticket["physicalSides"][0].update(
            quantity=str(quantity),
            quantityBasis="per_operating_day",
            deliveryFrom=day(first),
            deliveryTo=day(last),
        )
        ticket["cashSides"][0]["price"] = "4"
        gas = trader.call("gas/composition/book", ticket)["tradeId"]
        rows = trader.call(
            "gas/quantities/read",
            {
                "context": context,
                "tradeId": gas,
                "selectionPolicy": "operational_projection_v1",
            },
        )["rows"]
        assert len(rows) == last - first
        for row in rows:
            assert fraction(row["contractual"]) == quantity
            supplies[row["day"]] = {
                "tradeId": gas,
                "obligationId": row["obligationId"],
                "quantity": quantity,
                "heads": {},
            }
    assert set(supplies) == {day(i) for i in range(-1, 7)}
    for date, supply in supplies.items():
        for kind in ("nominated", "confirmed"):
            gas_quantity(trader, context, date, supply, kind, supply["quantity"])
    return supplies


def gas_quantity(
    trader: PreviewClient,
    context: dict[str, Any],
    date: str,
    supply: dict[str, Any],
    kind: str,
    amount: int,
) -> None:
    """Keep the source revision for comparison with the delivery read."""
    receipt = trader.call(
        "gas/quantities/record",
        {
            "context": context,
            "tradeId": supply["tradeId"],
            "expectedRevision": 1,
            "operationId": str(uuid4()),
            "obligationId": supply["obligationId"],
            "kind": kind,
            "status": "final" if kind == "allocated" else "provisional",
            "day": date,
            "quantity": str(amount),
            "evidence": f"Synthetic pipeline {kind} {date}",
            "expectedPreviousId": None,
        },
    )
    supply["heads"][kind] = receipt["revisionId"]


def meter(hour: int) -> list[int]:
    """Use exact native MWh readings even where the MW award is not divisible by twelve."""
    if not hour or hour in CUT or hour == OUTAGE:
        return [0] * 12
    if hour == DERATE:
        return [34] * 4 + [33] * 8
    return [42] * 8 + [41] * 4


def record(
    trader: PreviewClient, trade: str, kind: str, hour: int, values: list[int]
) -> dict[str, Any]:
    """Record native five-minute energy, availability or hourly awards and burn."""
    step = 60 if kind in ("award", "burn") else 5
    receipt = trader.call(
        ROOT + ("record-burn" if kind == "burn" else "record"),
        {
            "requestId": str(uuid4()),
            "tradeId": trade,
            "operatingDate": day(hour // 24),
            "kind": kind,
            "reason": f"Synthetic {kind} at {stamp(hour)}",
            "intervals": [
                {"start": stamp(hour, i * step), "value": str(v)}
                for i, v in enumerate(values)
            ],
        },
    )
    assert receipt["intervals"] == len(values)
    return receipt


def lmps(editor: PreviewClient, book: dict[str, Any], peak: int) -> None:
    """Import the generator's hourly clearing and native real-time observations."""
    for session, step, dataset, role in [
        ("DA", 60, "da_hrl_lmps", "da_hourly_lmp"),
        ("RT", 5, "rt_five_min_lmps", "rt_physical_interval_lmp"),
    ]:
        source = editor.call(
            "iso/lmp/sources/save",
            {
                "requestId": str(uuid4()),
                "nodeId": book["nodeId"],
                "isoReferenceCatalogId": book["isoReferenceCatalogId"],
                "isoReferenceRevisionId": book["isoReferenceRevisionId"],
                "provider": "PJM",
                "dataset": dataset,
                "market": session,
                "intervalMinutes": step,
                "seriesRole": role,
            },
        )

        def prices(h: int, slot: int) -> tuple[str, str, str, str]:
            value = peak if session == "DA" else 100 if h == OUTAGE else 80
            return str(value), str(value - 3), "2", "1"

        editor.call(
            "iso/lmp/import",
            {
                "requestId": str(uuid4()),
                "sourceId": source["id"],
                "provenanceKind": "SyntheticFixture",
                "fileFormat": "csv",
                "fileContent": _build_lmp_csv(
                    [{"hourStartUtc": stamp(h)} for h in range(HOURS)],
                    interval_minutes=step,
                    values_fn=prices,
                ),
            },
        )


def check_risk(risk: PreviewClient, trade: str) -> None:
    """The four lost hours expose exactly 2,000 MWh of the Monday position."""
    context = {
        "snapshotId": example_frame(risk, RISK_AT)["id"],
        "convention": "trading_workspace_v1",
        "knowledgeMode": "current",
    }
    blotter = risk.call(
        "trading/blotter",
        {"context": context, "view": {**TRADES_VIEW, "bookIds": [BOOK]}},
    )
    (holding,) = (r for r in blotter["holdings"] if r["tradeId"] == trade)
    assert holding["presentValue"] == "415000", holding
    scope = {
        "context": {
            **context,
            "knowledgeMode": "retained",
            "contextId": blotter["context"]["contextId"],
        },
        "bookIds": [BOOK],
        "portfolioIds": [],
        "tradeIds": [trade],
    }
    catalog = risk.call("portfolio/risk/catalog", scope)
    (axis,) = (f for f in catalog["factors"] if MARK in f["curves"])
    assert axis["deliveryFrom"] == DAY
    result = risk.call(
        "portfolio/risk",
        dict(
            **scope,
            detail="holdings",
            stress=[],
            **{
                key: catalog[key]
                for key in ("convention", "numericalPolicy", "pricingPolicy")
            },
            bumps=[
                {
                    "factor": axis["factor"],
                    "size": "1",
                    "convention": catalog["bumpConvention"],
                }
            ],
        ),
    )
    (position,) = result["factors"][0]["positions"]
    assert (
        position["tradeId"] == trade and Fraction(position["values"]["delta"]) == -2000
    )
    print("PASS TM-11 open deviation PV and Monday risk", flush=True)


def pnl(
    risk: PreviewClient,
    trade: str,
    opening: int,
    before: str,
    after: str,
    amounts: tuple[int, int, int, int, int],
) -> dict[str, Any]:
    """Run a daily generation-only bridge, keeping the stated uplift outside economics."""
    workspace = risk.call("workspace")
    policies = risk.call("portfolio/pnl/policies")

    def endpoint(n: int) -> dict[str, str]:
        return {
            "snapshotId": example_frame(risk, f"2021-02-0{n}T16:00:00Z", workspace)[
                "id"
            ],
            "convention": "trading_workspace_v1",
            "knowledgeMode": "at",
        }

    response = risk.call(
        "portfolio/pnl/run",
        {
            "opening": endpoint(opening),
            "closing": endpoint(opening + 1),
            "fx": None,
            "knowledge": {
                "mode": "original_endpoints_v1",
                "openingKnownAt": before,
                "closingKnownAt": after,
            },
            "bookIds": [BOOK],
            "portfolioIds": [],
            "tradeIds": [trade],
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
    )
    (position,) = response["report"]["positions"]
    (total,) = response["report"]["totals"]
    assert (
        position["position"]["tradeId"] == trade
        and position["values"] == total["values"]
    )
    values = position["values"]
    assert total["bridge"][-1]["end"] == values["economicPnl"]
    keys = ("openingValue", "closingValue", "cash", "priorCash", "economicPnl")
    assert tuple(Fraction(values[k]["amount"]) for k in keys) == amounts, values
    return position


def check_settlement(
    clients: HttpFixture,
    risk: PreviewClient,
    pair: dict[str, str],
    book: dict[str, Any],
    facility: str,
    bind: dict[str, Any],
    link: dict[str, Any],
    outage: dict[str, Any],
    supplies: dict[str, dict[str, Any]],
    awards: list[dict[str, Any]],
    readings: list[dict[str, Any]],
    burns: list[dict[str, Any]],
    end_frame: str,
) -> None:
    """Cross-foot settlement, delivery and cash against independently counted quantities."""
    trader = clients.client
    trade = pair["generationId"]

    def read(known: str, earlier: str | None = None) -> dict[str, Any]:
        return trader.call(
            PATH + "read",
            dict(
                **pair,
                knownAt=known,
                compareKnownAt=earlier,
                valuationAt=END,
                snapshotId=end_frame,
            ),
            timeout=90,
        )

    chosen = {"tradeId": trade, "operatingDate": day(4)}
    receipts = []
    expected_days = [415000, 600000, 550000, 600000, 592000, 600000, 600000]
    for d, total in enumerate(expected_days):
        command = {"requestId": str(uuid4()), "tradeId": trade, "operatingDate": day(d)}
        receipt = trader.call(ROOT + "determine", command)
        assert receipt["sequence"] == 1 and not receipt["changes"]
        assert len(receipt["lines"]) == 312 and receipt["totals"]["net"] == str(total)
        assert (
            receipt["totals"]["gaps"] == 0 and receipt["totals"]["realisedCount"] == 312
        )
        assert sum(Fraction(line["amount"]) for line in receipt["lines"]) == total
        for line in receipt["lines"]:
            assert (
                line["price"]["nodeId"] == book["nodeId"] and line["price"]["batchId"]
            )
            assert line["price"]["providerRevision"] == 1
            assert line["award"]["seriesId"] == book["awardSeries"]
            assert line["award"]["revision"] == awards[d]["revision"]
            if line["side"] == "deviation":
                assert line["meter"]["seriesId"] == book["meterSeries"]
                assert line["meter"]["revision"] == readings[d]["revision"]
        receipts.append(receipt)
    month = trader.call(ROOT + "settlement", chosen)
    totals = month["totals"]
    assert (
        totals["hours"] == HOURS and totals["intervals"] == 2016 and totals["gaps"] == 0
    )
    assert [r["totals"] for r in month["days"]] == [r["totals"] for r in receipts]
    assert int(totals["net"]) == REVENUE == sum(expected_days)
    assert int(totals["meteredMwh"]) == OUTPUT and int(totals["awardedMwh"]) == AWARD
    assert int(totals["deviation"]) == -218000 and int(totals["dayAhead"]) == AWARD * 50
    print(
        "PASS seven determinations, 168 awards and 2,016 deviations reconcile to the month",
        flush=True,
    )
    known = clients.cutoff()
    original = read(known)
    identity = original["identity"]
    assert identity["facilityId"] == facility and identity["facilityVersion"] == 1
    assert (
        identity["deskProfile"] == bind["profileId"]
        and identity["burnSeries"] == bind["burnSeries"]
    )
    assert (
        identity["powerClock"] == "synthetic_eastern"
        and identity["gasClock"] == "synthetic_central"
    )
    assert identity["nodeId"] == book["nodeId"] and identity["bookId"] == BOOK
    assert identity["guaranteedHeatRate"] == "7" and identity["variablePrice"] == "3"
    assert (
        identity["energyPrice"]["curveCode"] == "week_power"
        and identity["fuelPrice"]["curveCode"] == "week_gas"
    )
    assert (
        identity["generationPayment"]["days"] == 3
        and identity["paymentRule"]["days"] == 20
    )
    assert len(identity["plan"]) == len(original["hours"]) == HOURS
    for d, row in enumerate(original["days"]):
        assert not row["stale"] and row["receipt"] == receipts[d]
        assert row["determination"]["digest"] == receipts[d]["inputSha256"]
    for i, hour in enumerate(original["hours"]):
        assert hour["closed"] and len(hour["slots"]) == 12 and not hour["estimated"]
        assert hour["gasDay"] == day((i - 10) // 24)
        assert hour["burnSource"]["series_id"] == bind["burnSeries"]
        assert hour["burnSource"]["revision"] == burns[i // 24]["revision"]
        assert int(hour["outputMwh"]) == sum(meter(i))
        assert int(hour["burn"]) == int(hour["holderFuel"]) == 7 * sum(meter(i))
        assert int(hour["variableCost"]) == 3 * sum(meter(i))
        assert [int(slot["meterMwh"]) for slot in hour["slots"]] == meter(i)
        assert all(
            slot["rtPrice"] == ("100" if i == OUTAGE else "80")
            for slot in hour["slots"]
        )
    assert original["hours"][OUTAGE]["generation"] == "-25000"
    assert original["hours"][DERATE]["generation"] == "17000"
    assert all(original["hours"][h]["generation"] == "-15000" for h in CUT)
    history = {r["requestId"]: r for r in original["history"]}
    assert history[link["requestId"]]["obligations"] == link["supply"]
    assert history[outage["requestId"]]["command"]["source"] == outage["source"]
    for source in original["supply"]:
        if source["gasDay"] != DAY:
            assert not source["obligations"] and not source["heads"]
            continue
        selected = supplies[source["gasDay"]]
        assert source["obligations"] == [selected["obligationId"]]
        assert {r["kind"]: r["id"] for r in source["heads"]} == selected["heads"]
        assert all(r["tradeId"] == selected["tradeId"] for r in source["heads"])
    assert {g["day"] for g in original["gas"]} == set(supplies)
    for gas in original["gas"]:
        # Compare every delivered fuel charge with the independently read
        # purchase allocation, even when the saved link selects only the cut.
        volume = supplies[gas["day"]]["burn"]
        assert gas["matched"] and gas["price"] == "4"
        assert int(gas["required"]) == volume
        assert int(gas["fuelInKind"]) == -4 * volume
    assert sum(int(g["fuelInKind"]) for g in original["gas"]) == -OUTPUT * 28
    (fee,) = original["fees"]
    assert (
        fee["charge"] == "-1000000"
        and fee["credit"] == "5000"
        and fee["netFee"] == "995000"
    ), fee
    assert fee["paymentAt"].startswith("2021-02-20") and fee["closed"]
    amounts = original["totals"]
    assert int(amounts["remainingGeneration"]) == REVENUE
    assert int(amounts["plantMargin"]) == REVENUE - 31 * OUTPUT
    assert int(amounts["toll"]) == -31 * OUTPUT - 995000
    assert int(amounts["tollCash"]) == -3 * OUTPUT - 995000
    assert (
        amounts["purchaseValueUnavailable"]
        and amounts["combined"] is None
        and amounts["projectedCash"] is None
    )
    print(
        "PASS TL-10/TL-12 metered delivery, variable O&M, owner credit and monthly fee",
        flush=True,
    )
    check_correction(clients, risk, chosen, known, original, receipts[4], read)


def check_correction(
    clients: HttpFixture,
    risk: PreviewClient,
    chosen: dict[str, str],
    known: str,
    original: dict[str, Any],
    first: dict[str, Any],
    read: Callable[..., dict[str, Any]],
) -> None:
    """Trace Friday's meter correction into a single adjustment after payment."""
    trader = clients.client
    trade = chosen["tradeId"]
    paid = (REVENUE, 0, REVENUE, 0, 0)
    clean = pnl(risk, trade, 2, known, known, paid)
    assert not clean["operatorLines"]
    uplift = trader.call(
        ROOT + "operator-amount",
        dict(**chosen, requestId=str(uuid4()), kind="uplift", amount="75"),
    )
    stated = clients.cutoff()
    before = pnl(risk, trade, 1, stated, stated, (REVENUE, REVENUE, 0, 0, 0))
    assert not before["operatorLines"]
    paid_position = pnl(risk, trade, 2, stated, stated, paid)
    assert paid_position["values"]["operatorSupplied"]["amount"] == "75"
    (line,) = paid_position["operatorLines"]
    assert line["label"] == "Uplift" and line["operatingDate"] == day(4)
    assert (
        line["amount"]["amount"] == uplift["amount"] == "75"
        and line["revision"] == uplift["revision"]
    )
    print(
        "PASS RT-18 daily generation P&L across 3 February and separate uplift",
        flush=True,
    )

    correction = record(trader, trade, "meter", DERATE, [44])
    stale = clients.cutoff()
    revised = read(stale, known)
    assert revised["previous"]["hours"] == original["hours"]
    assert revised["previous"]["history"] == original["history"]
    assert revised["previous"]["days"] == original["days"]
    assert [d["operatingDate"] for d in revised["days"] if d["stale"]] == [day(4)]
    assert revised["days"][4]["receipt"] == first
    assert revised["hours"][DERATE]["ownerFuel"] == "-70"
    assert len(revised["changes"]) == 3 and {
        r["kind"]: r["difference"] for r in revised["changes"]
    } == {"deviation": "800", "fuel_in_kind": "-280", "variable_cost": "-30"}
    assert (
        int(revised["totals"]["plantMargin"]) - int(original["totals"]["plantMargin"])
        == 490
    )
    assert revised["fees"] == original["fees"]
    pnl(risk, trade, 3, stated, stale, (0, 0, 0, 0, 0))
    command = dict(**chosen, requestId=str(uuid4()))
    second = trader.call(ROOT + "determine", command)
    assert trader.call(ROOT + "determine", command) == second
    assert (
        second["sequence"] == 2
        and first["sequence"] == 1
        and second["inputSha256"] != first["inputSha256"]
        and second["bindingId"] == first["bindingId"]
        and second["totals"]["net"] == "592800"
    )
    (delta,) = second["changes"]
    assert delta["label"] == "adjustment" and delta["inputs"] == ["meter"]
    assert datetime.fromisoformat(delta["start"]) == datetime.fromisoformat(
        stamp(DERATE)
    )
    assert (
        Fraction(delta["afterAmount"]) - Fraction(delta["beforeAmount"])
        == Fraction(delta["difference"])
        == 800
    )
    (changed,) = [
        r
        for r in second["lines"]
        if r["side"] == "deviation" and r["start"] == delta["start"]
    ]
    assert (
        changed["meter"]["revision"] == correction["revision"]
        and changed["meter"]["value"] == "44"
    )
    assert trader.call(ROOT + "receipt", dict(**chosen, sequence=1)) == first
    settled = clients.cutoff()
    final = read(settled)
    assert (
        not any(d["stale"] for d in final["days"])
        and final["days"][4]["receipt"] == second
    )
    assert final["totals"] == revised["totals"]
    assert read(known) == original
    month = trader.call(ROOT + "settlement", chosen)
    assert int(month["totals"]["net"]) == REVENUE + 800
    assert [d["sequence"] for d in month["days"]] == [1, 1, 1, 1, 2, 1, 1]
    later = pnl(risk, trade, 3, stated, settled, (0, 0, 0, 800, 800))
    assert not later["operatorLines"]
    assert pnl(risk, trade, 2, stated, stated, paid) == paid_position
    print(
        "PASS RT-15 retained receipt, stale delivery, +800 prior cash and +490 plant margin",
        flush=True,
    )


def check_pipeline(
    trader: PreviewClient, context: dict[str, Any], supply: dict[str, Any]
) -> None:
    """Reconcile the cut day's scheduled and burned gas to the final pipeline statement."""
    trade = supply["tradeId"]
    scope = {"context": context, "tradeId": trade, "day": DAY}

    def save(kind: str, details: dict[str, Any]) -> dict[str, Any]:
        preview = dict(**scope, expectedRevision=1, kind=kind, details=details)
        review = trader.call("gas/operations/preview", preview)
        route = "configure" if kind == "service" else "record"
        return trader.call(
            "gas/operations/" + route,
            {
                "preview": preview,
                "operationId": str(uuid4()),
                "previewHash": review["previewHash"],
            },
        )

    service = save(
        "service",
        {
            "obligationId": supply["obligationId"],
            "holderRole": "legal_entity",
            "externalReference": "week-service",
            "expectedPreviousId": None,
            "validFrom": DAY,
            "validTo": day(6),
            "active": True,
            "statementPolicy": "final_statement_balance_v1",
            "termsReference": "Synthetic supply service",
            "evidence": "Synthetic pipeline contract",
        },
    )
    state = trader.call("gas/operations/read", scope)["state"]
    account = next(a for a in state["accounts"] if a["id"] == service["accountId"])
    statement = save(
        "statement",
        {
            "accountId": account["id"],
            "serviceVersionId": account["version_id"],
            "externalReference": "week-flow-11",
            "expectedPreviousId": None,
            "balance": "0",
            "status": "final",
            "reportedAt": "2021-01-13T12:00:00Z",
            "includedMovementId": None,
            "evidence": "Synthetic balanced pipeline statement",
        },
    )
    report = trader.call("gas/operations/read", scope)
    balance = next(b for b in report["balances"] if b["accountId"] == account["id"])
    assert balance["amount"] == "0" and balance["statementId"] == statement["id"]
    billed = trader.call(
        "gas/quantities/read",
        {
            "context": context,
            "tradeId": trade,
            "selectionPolicy": "final_allocated_billing_v1",
        },
    )
    row = next(r for r in billed["rows"] if r["day"] == DAY)
    assert (
        row["revisionId"] == supply["heads"]["allocated"]
        and fraction(row["selected"]) == 70000
    )


def weekly_option(
    editor: PreviewClient, trader: PreviewClient, frame: str, toll: str, revision: str
) -> None:
    """Check all 168 intervals on the actual right before admitting dispatch evidence."""
    context = {
        "snapshotId": frame,
        "convention": "trading_workspace_v1",
        "knowledgeMode": "current",
    }
    context["snapshotId"] = initial_frame(editor.call("workspace"), "2020-12-18")["id"]
    for curve, vol in (("week_power", "0.95"), ("week_gas", "0.40")):
        editor.call(
            "volatility-marks/record",
            {
                "context": context,
                "operationId": str(uuid4()),
                "definitionRevisionId": revision,
                "curve": curve,
                "reason": "Synthetic weekly valuation",
                "marks": [
                    {"month": "2021-01", "expectedRevision": 0, "volatility": vol}
                ],
            },
        )
    editor.call(
        "correlation-marks/record",
        {
            "context": context,
            "operationId": str(uuid4()),
            "definitionRevisionId": revision,
            "firstCurve": "week_gas",
            "secondCurve": "week_power",
            "reason": "Synthetic joint valuation",
            "marks": [
                {"month": "2021-01", "expectedRevision": 0, "correlation": "0.35"}
            ],
        },
    )
    context["snapshotId"] = frame
    result = trader.call(
        "physical/power-trades/extrinsic",
        {
            "context": context,
            "tradeId": toll,
            "model": "thermal_toll_1f_spark_lattice_dp_v1",
            "parameters": {"meanReversionRate": "2.0", "dispatchLevels": 2},
            "includeGreeks": False,
        },
        timeout=60,
    )
    assert len(result["expectedIntervals"]) == HOURS
    intrinsic = Fraction(result["intrinsicPresentValueExact"])
    extra = Fraction(result["extrinsicValueExact"])
    assert abs(
        Fraction(result["suppliedOperatingPresentValueExact"]) - AWARD * 36
    ) < Fraction(1, 10**8)
    assert extra > 0 and abs(
        Fraction(result["totalPresentValueExact"]) - intrinsic - extra
    ) < Fraction(1, 10**8)
    print("PASS full-week spark lattice, intrinsic and extrinsic value", flush=True)


def main() -> None:
    """Launch the test against a fresh preview database."""
    parser = argparse.ArgumentParser()
    parser.add_argument("--pg-bin", required=True)
    parser.add_argument("--dotnet", type=Path, required=True)
    args = parser.parse_args()

    def exercise(query: Callable[[str], str], manifest: dict[str, Any]) -> None:
        assert int(query("SHOW server_version_num")) // 10000 == 19
        catalog = manifest["catalogId"]
        query(trading_fixture(catalog))
        query(catalogue_fixture(manifest, manifest["identityIssuer"]))
        query(f"""INSERT INTO security.role_grants
            SELECT gen_random_uuid(),m.principal_id,r.id,m.tenant_id,m.workspace_id,
                   CURRENT_TIMESTAMP-interval '1 day',CURRENT_TIMESTAMP+interval '1 day',false
            FROM security.workspace_memberships m CROSS JOIN security.roles r
            WHERE m.workspace_id='{manifest["workspaceId"]}' AND m.login_handle='trader'
              AND r.code IN ('gas_operator','gas_service_admin');""")
        with owned_preview_api(query, manifest, args.dotnet) as (url, _, _):
            check_http(url, query, manifest)

    cluster(
        checks=exercise,
        fixture_factory=week_fixture,
        arguments=["--pg-bin", args.pg_bin],
    )


if __name__ == "__main__":
    main()
