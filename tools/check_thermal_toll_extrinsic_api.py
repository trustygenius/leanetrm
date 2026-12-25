"""End-to-end HTTP + PostgreSQL 19 + RiskWorker qualification for extrinsic thermal power tolling (D577).

Verifies:
- Floating power (local_power_all_in) + floating fuel (local_gas) 24-hour combined-cycle thermal toll
  booking with access fee, variable O&M, unit-commitment, min up/down, startup lead, ramp and start cap,
- Strict refusal (422 thermal_toll_extrinsic_marks) when power/fuel curve vols or correlation are absent,
  and strict refusal (422 thermal_toll_extrinsic_kind) on non-thermal operating rights (battery),
- Interactive /physical/power-trades/extrinsic evaluation (with Power/Fuel Delta/Gamma & monthly vega ladder)
  across all three stochastic models (2F Correlated Lattice DP, 2F Correlated Antithetic LSMC, and
  1F Spark-Spread Lattice DP), plus retained-context includeGreeks=true parity,
- Authorized /physical/power-trades/valuation-policy persistence, viewer 403, D238 replay/conflict/status,
  same-head no-op, optimistic concurrency 409, paged history, and explicit reversion to
  thermal_toll_supplied_plan_v1,
- /physical/power-trades/get, /trading/position, and /trading/blotter reflection of
  thermal_toll_extrinsic_present_value (Thermal toll extrinsic PV),
- Shared Portfolio Risk (/portfolio/risk/catalog, /portfolio/risk) delivering Power/Fuel Delta/Gamma,
  monthly Power & Fuel Vegas, Joint Vanna & Volga, and bit-for-bit RiskWorker replay parity.
"""

from __future__ import annotations

from collections.abc import Callable, Mapping
from copy import deepcopy
from datetime import datetime, timedelta
from fractions import Fraction
from typing import Any
from uuid import uuid4

from check_booked_side_programs import runtime_query
from exact_values import fraction
from preview_client import PreviewClient, initial_frame
from preview_fixture import trade_booking
from storage_facility_fixture import literal

TIMEOUT = 180


def scenario_request(
    workspace: dict[str, Any], trade_id: str, start: datetime, hours: int
) -> dict[str, Any]:
    """Build an hourly high-spread path in elapsed time from the stated UTC start."""
    steps = [
        {
            "start": (start + timedelta(hours=hour)).isoformat().replace("+00:00", "Z"),
            "powerDiscount": 1,
            "fuelDiscount": 1,
            "powerLossFraction": 0,
            "fuelTransportFraction": 0,
            "fuelAdder": 0,
            "nodes": [
                {
                    "parent": -1 if hour == 0 else 0,
                    "probability": 1,
                    "powerPerMwh": 100,
                    "fuelPerUnit": 3,
                }
            ],
        }
        for hour in range(hours)
    ]
    return {
        "context": workspace,
        "tradeId": trade_id,
        "inputs": {
            "dispatchLevels": 3,
            "startupCost": 100,
            "shutdownCost": 0,
            "rampUpMinutes": 60,
            "rampDownMinutes": 120,
            "steps": steps,
        },
    }


def check_scenario_previews(
    client: PreviewClient, workspace: dict[str, Any], trade_id: str
) -> None:
    """Exercise the booked plant's binding lead and a clean dark option over HTTP."""
    request = scenario_request(
        workspace, trade_id, datetime.fromisoformat("2021-01-10T00:00:00Z"), 24
    )
    steps = request["inputs"]["steps"]
    path = "physical/power-trades/extrinsic/scenarios"
    preview = client.call(path, request)
    result = preview["result"]
    # One notice hour, 60 MW startup, then 22 hours at 100 MW.
    assert preview["operatingOnly"] and result["expectedMwh"] == 2260, preview
    assert result["operatingPv"] == 2260 * 99.5 - 19480 * 3 - 100, result
    assert result["extrinsicPv"] == 0 and result["expectedStarts"] == 1, result
    steps[1]["start"] = steps[0]["start"]
    assert client.call(path, request, expected=422)["code"] == "thermal_scenario_input"
    trade = {
        "kind": "CleanDark",
        "payoff": "Call",
        "currency": "EUR",
        "signedMwh": 2,
        "strikePerMwh": 0,
        "thermalMwhPerTonne": 5,
        "efficiency": 0.4,
        "tonnesCo2PerMwh": 1,
        "discountFactor": 1,
        "cases": [
            {
                "probability": 1,
                "powerPerMwh": 100,
                "coalPerTonne": 120,
                "carbonPerTonneCo2": 30,
            }
        ],
    }
    path = "physical/power-trades/dark-spread/preview"
    payload = {"context": workspace, "trade": trade}
    assert client.call(path, payload)["presentValue"] == 20
    del trade["tonnesCo2PerMwh"]
    assert client.call(path, payload, expected=422)["code"] == "dark_spread_input"
    print("PASS scenario toll and clean dark spread previews and refusals", flush=True)


def check_transition_days(
    client: PreviewClient,
    query: Callable[[str], str],
    workspace: dict[str, Any],
    catalog: dict[str, Any],
    facility: dict[str, Any],
    booking: dict[str, Any],
    parameters: dict[str, Any],
    fee: Fraction,
) -> None:
    """Book and reprice complete Eastern days and the last local interval in March."""
    frame = workspace["snapshotId"]
    site = "physical/power-facilities/"
    trade = "physical/power-trades/"
    assert "synthetic_eastern" in catalog["thermalPlanClockCodes"]
    assert "synthetic_eastern" not in catalog["operatingBookingClockCodes"]
    assert "synthetic_fixed_est" not in catalog["thermalPlanClockCodes"]
    plant = deepcopy(facility)
    plant["id"] = str(uuid4())
    plant["terms"].update(
        facilityCode="test_eastern_plant", clockCode="synthetic_eastern"
    )
    client.call("profile", {"profile": "editor"})
    client.call(
        site + "save",
        {
            "snapshotId": frame,
            "requestId": str(uuid4()),
            "expectedVersion": 0,
            "facility": plant,
        },
    )
    client.call("profile", {"profile": "trader"})
    loaded = client.call(
        site + "get", {"snapshotId": frame, "facilityId": plant["id"], "version": 1}
    )
    assert loaded["terms"]["clockCode"] == "synthetic_eastern"

    # Starting partway through a day must preserve the first hour's fold.
    # Probe native admission separately from the managed request checks.
    query(f"""
        DO $check$
        DECLARE plant physical.power_operating_facility_versions; slot jsonb;
        BEGIN
         SELECT * INTO STRICT plant FROM physical.power_operating_facility_versions
         WHERE facility_id='{plant["id"]}' AND version=1;
         plant.interval_minutes=15;
         slot=trading.operating_clock_grid(plant,
          '{{"grid":{{"operatingDate":"2021-11-07","firstInterval":9}},"thermalDispatch":[{{}}]}}')->0;
         IF (slot->>'start')::timestamptz IS DISTINCT FROM '2021-11-07T06:00:00Z'::timestamptz
           OR slot->>'occurrence' IS DISTINCT FROM '2' THEN RAISE EXCEPTION 'Missing second hour'; END IF;
         BEGIN
          PERFORM trading.operating_clock_grid(plant,
           '{{"grid":{{"operatingDate":"2021-03-14","firstInterval":93}},"thermalDispatch":[{{}}]}}');
          RAISE EXCEPTION 'Spring day admitted interval 93';
         EXCEPTION WHEN raise_exception THEN
          IF SQLERRM<>'operating_booking_grid' THEN RAISE; END IF;
         END;
         plant.kind='battery';
         BEGIN
          PERFORM trading.operating_clock_grid(plant,
           '{{"grid":{{"operatingDate":"2021-11-07","firstInterval":1}},"batteryDispatch":[{{}}]}}');
          RAISE EXCEPTION 'Battery admitted a non-UTC clock';
         EXCEPTION WHEN raise_exception THEN
          IF SQLERRM<>'operating_booking_clock' THEN RAISE; END IF;
         END;
        END$check$;
    """)

    for day, first, utc, labels, pay, power, gas in (
        (
            "2021-03-14",
            1,
            "2021-03-14T05:00:00Z",
            [0, 1, *range(3, 24)],
            "2021-04-20",
            "30.16",
            "3.40",
        ),
        (
            "2021-11-07",
            1,
            "2021-11-07T04:00:00Z",
            [0, 1, *range(1, 24)],
            "2021-12-20",
            "35",
            "3.92",
        ),
        ("2021-03-31", 24, "2021-04-01T03:00:00Z", [23], "2021-04-20", "30.16", "3.40"),
    ):
        hours = len(labels)
        start = datetime.fromisoformat(utc)
        request = deepcopy(booking)
        request.update(
            operationId=str(uuid4()),
            reason=f"Synthetic Eastern operating right for {day}",
        )
        plan = request["plan"]
        plan.update(
            facilityId=plant["id"], grid={"operatingDate": day, "firstInterval": first}
        )
        plan["thermalState"].update(at=utc, commitment="online", previousOutputMw="60")
        plan["thermalDispatch"] = [
            dict(plan["thermalDispatch"][0], commitment="online", outputMw="60")
            for _ in labels
        ]
        for leg in ("energyPrice", "fuelPrice"):
            price = plan["valuation"][leg]
            (price["contractId"],) = (
                c["contractId"]
                for c in catalog["priceContracts"]
                if c["curveCode"] == price["curveCode"]
                and c["deliveryFrom"] == day[:7] + "-01"
            )
        if day == "2021-03-14":
            bad = deepcopy(request)
            bad["operationId"] = str(uuid4())
            bad["plan"]["grid"]["firstInterval"] = 24
            assert (
                client.call(trade + "book", bad, expected=422)["code"]
                == "structured_power_grid"
            )
        receipt = client.call(trade + "book", request, timeout=TIMEOUT)
        assert receipt["changed"] and client.call(trade + "book", request) == receipt
        selected = {"snapshotId": frame, "tradeId": receipt["tradeId"]}
        reopened = client.call(trade + "get", selected)
        assert reopened["terms"] == request
        value = client.call(trade + "valuation", selected)["valuation"]
        operating = hours * (
            60 * (Fraction(power) - Fraction("0.5")) - 520 * Fraction(gas)
        )
        assert fraction(value["value"]) == operating + fee, value["value"]
        rows = value["sides"][0]["rows"]
        for n, (row, hour) in enumerate(zip(rows, labels, strict=True)):
            cell = row["interval"]
            assert cell["operatingDate"] == day and cell["hourBeginning"] == hour
            assert cell["occurrence"] == (2 if n == 2 and hour == 1 else 1)
            assert datetime.fromisoformat(cell["start"]) == start + timedelta(hours=n)
            assert datetime.fromisoformat(cell["end"]) == start + timedelta(hours=n + 1)
            assert datetime.fromisoformat(row["paymentAt"]) == datetime.fromisoformat(
                pay + "T00:00:00Z"
            )
            assert fraction(row["quantity"]) == 60
        if hours == 1:
            print(
                "PASS Eastern month-end uses March contracts and April payment",
                flush=True,
            )
            continue
        evaluation = client.call(
            trade + "extrinsic",
            {
                "context": workspace,
                "tradeId": receipt["tradeId"],
                "model": "thermal_toll_2f_lattice_dp_v1",
                "parameters": parameters,
                "includeGreeks": False,
            },
            timeout=TIMEOUT,
        )
        # The lattice accumulates the supplied plan in binary64 before rounding
        # to 12 decimals. The saved trade valuation above is exact.
        supplied = Fraction(evaluation["suppliedOperatingPresentValueExact"])
        assert abs(supplied - operating) < Fraction(1, 10**9), (supplied, operating)
        assert Fraction(evaluation["accessFeePresentValueExact"]) == fee
        for n, (cell, hour) in enumerate(
            zip(evaluation["expectedIntervals"], labels, strict=True)
        ):
            assert cell["operatingDate"] == day and cell["hourBeginning"] == hour
            assert datetime.fromisoformat(cell["start"]) == start + timedelta(hours=n)
        path = scenario_request(workspace, receipt["tradeId"], start, hours)
        scenario = client.call(trade + "extrinsic/scenarios", path)["result"]
        assert (
            scenario["expectedMwh"] == hours * 100 and scenario["expectedStarts"] == 0
        ), scenario
        assert scenario["operatingPv"] == hours * (100 * 99.5 - 860 * 3)
        print(
            f"PASS Eastern {hours}-hour thermal booking, replay, valuation, lattice and dispatch scenario",
            flush=True,
        )


def check_fractional_notice(
    client: PreviewClient,
    query: Callable[[str], str],
    facility: dict[str, Any],
    booking: dict[str, Any],
    policy: dict[str, Any],
) -> None:
    """Refuse a lead that does not fit the grid and recover a policy saved earlier."""
    changed = deepcopy(facility)
    head = int(
        query(
            "SELECT max(version) FROM physical.power_operating_facility_versions "
            f"WHERE facility_id='{facility['id']}';"
        )
    )
    changed["version"] = head + 1
    changed["terms"]["thermal"]["startupLeadMinutes"] = 30
    client.call("profile", {"profile": "editor"})
    client.call(
        "physical/power-facilities/save",
        {
            "snapshotId": booking["plan"]["snapshotId"],
            "requestId": str(uuid4()),
            "expectedVersion": head,
            "facility": changed,
        },
        timeout=TIMEOUT,
    )
    client.call("profile", {"profile": "trader"})
    booked = client.call(
        "physical/power-trades/book",
        {
            **booking,
            "operationId": str(uuid4()),
            "plan": {
                **booking["plan"],
                "facilityVersion": head + 1,
                "grid": {"operatingDate": "2021-01-20", "firstInterval": 1},
                "thermalState": {
                    **booking["plan"]["thermalState"],
                    "at": "2021-01-20T00:00:00Z",
                },
            },
        },
        timeout=TIMEOUT,
    )
    save = "physical/power-trades/valuation-policy"
    command = {
        **policy,
        "operationId": str(uuid4()),
        "tradeId": booked["tradeId"],
        "expectedRevision": 0,
    }
    refused = client.call(save, command, expected=422, timeout=TIMEOUT)
    assert refused["code"] == "thermal_toll_extrinsic_terms", refused
    assert "whole number of dispatch intervals" in refused["message"], refused
    assert "thermal_toll_supplied_plan_v1" in refused["message"], refused

    # An earlier release accepted this policy. Store the row as that release did.
    query(f"""INSERT INTO trading.thermal_toll_valuation_policies
      SELECT (jsonb_populate_record(p,jsonb_build_object('id',gen_random_uuid(),'instrument_id',t.instrument_id))).*
      FROM trading.thermal_toll_valuation_policies p
      JOIN trading.operating_trade_revisions s ON (s.catalog_id,s.instrument_id)=(p.catalog_id,p.instrument_id)
      JOIN trading.operating_trade_revisions t ON t.catalog_id=p.catalog_id AND t.trade_id='{booked["tradeId"]}'
      WHERE s.trade_id='{policy["tradeId"]}' AND p.revision=1;""")

    def holding() -> dict[str, Any]:
        return client.call(
            "trading/position",
            {
                "context": policy["context"],
                "tradeId": booked["tradeId"],
                "bindingId": booked["bindingId"],
                "revision": booked["revision"],
                "instrumentType": "operating_right",
            },
            timeout=TIMEOUT,
        )["holding"]

    held = holding()
    assert held["presentValue"] is None, held
    assert held["unavailableReason"] == "thermal_toll_extrinsic_terms", held
    # Risk does not leave the toll out. It refuses the other trade as well.
    scope = {
        "context": policy["context"],
        "bookIds": [booking["bookId"]],
        "portfolioIds": [],
        "tradeIds": [policy["tradeId"], booked["tradeId"]],
    }
    client.call("profile", {"profile": "risk"})
    error = client.call("portfolio/risk/catalog", scope, expected=422, timeout=TIMEOUT)
    assert error["code"] == "thermal_toll_extrinsic_terms", error
    client.call("profile", {"profile": "trader"})
    client.call(
        save,
        {
            **command,
            "operationId": str(uuid4()),
            "expectedRevision": 1,
            "model": "thermal_toll_supplied_plan_v1",
            "parameters": None,
        },
        timeout=TIMEOUT,
    )
    held = holding()
    assert held["measure"] == "operating_contractual_present_value", held
    assert held["unavailableReason"] is None and held["presentValue"] is not None, held
    client.call("profile", {"profile": "risk"})
    client.call("portfolio/risk/catalog", scope, timeout=TIMEOUT)
    print(
        "PASS fractional startup lead: refused at policy save, and an earlier policy "
        "returns to the supplied plan",
        flush=True,
    )


def run_standalone(
    url: str,
    query: Callable[[str], str],
    manifest: dict[str, Any],
    *,
    run_worker: Callable[[], object],
) -> None:
    """Run live HTTP + PostgreSQL + RiskWorker extrinsic thermal power tolling checks."""
    def check(name: str, condition: bool, actual: object = None) -> None:
        assert condition, f"{name}: {actual}"
        print("PASS " + name, flush=True)

    client = PreviewClient(url)
    client.bootstrap()
    client.call("profile", {"profile": "editor"})
    client.call("market/current", {})

    frame = initial_frame(client.call("workspace"), "2020-12-15")["id"]
    workspace = {
        "snapshotId": frame,
        "convention": "trading_workspace_v1",
        "knowledgeMode": "current",
        "contextId": None,
    }
    book_id = "d1000000-0000-0000-0000-000000000001"

    fac_catalog = client.call(
        "physical/power-facilities/catalog", {"snapshotId": frame}, timeout=TIMEOUT
    )

    def one(rows: list[dict[str, Any]], code: str) -> dict[str, Any]:
        matches = [row for row in rows if row["code"] == code]
        assert len(matches) == 1, f"Expected exact reference {code}: {matches}"
        return matches[0]

    power_quote = one(fac_catalog["quotes"], "test_power_outright")
    gas_quote = one(fac_catalog["quotes"], "test_gas_outright")
    right_qty = one(fac_catalog["rightQuantities"], "test_resource_right_quantity")

    jan_power_contract = next(
        row["contractId"]
        for row in fac_catalog["priceContracts"]
        if row["curveCode"] == "local_power_all_in"
        and row["deliveryFrom"] == "2021-01-01"
    )
    jan_gas_contract = next(
        row["contractId"]
        for row in fac_catalog["priceContracts"]
        if row["curveCode"] == "local_gas" and row["deliveryFrom"] == "2021-01-01"
    )

    # 1. Save synthetic combined-cycle thermal facility and a battery facility (for kind-refusal check).
    thermal_facility_id = str(uuid4())
    thermal_terms: dict[str, object] = {
        **fac_catalog["pins"],
        "kind": "thermal",
        "facilityCode": "test_facility_a",
        "clockCode": "test_utc",
        "intervalMinutes": 60,
        "powerQuantityCode": "test_power_megawatt",
        "energyQuantityCode": "test_power_quantity",
        "fuelQuantityCode": "test_gas_quantity",
        "battery": None,
        "thermal": {
            "minimumOutputMw": "40",
            "maximumOutputMw": "100",
            "rampUpMwPerHour": "60",
            "rampDownMwPerHour": "60",
            "startupMaximumOutputMw": "60",
            "shutdownMaximumOutputMw": "60",
            "minimumUpMinutes": 120,
            "minimumDownMinutes": 120,
            "startupLeadMinutes": 60,
            "maximumStarts": 3,
            "consumptionHeatRate": "8.5",
            "consumptionNoLoadFuelPerHour": "10",
            "consumptionStartupFuel": "40",
        },
        "solar": None,
        "implementation": "structured_power_facility_v1",
    }
    thermal_facility: dict[str, object] = {
        "id": thermal_facility_id,
        "version": 1,
        "effectiveFrom": "2020-01-01T00:00:00Z",
        "effectiveTo": "2022-01-01T00:00:00Z",
        "terms": thermal_terms,
    }
    fac_save = client.call(
        "physical/power-facilities/save",
        {
            "snapshotId": frame,
            "requestId": str(uuid4()),
            "expectedVersion": 0,
            "facility": thermal_facility,
        },
        timeout=TIMEOUT,
    )
    assert fac_save["changed"] is True

    battery_facility_id = str(uuid4())
    battery_terms: dict[str, object] = deepcopy(thermal_terms)
    battery_terms.update(
        kind="battery",
        fuelQuantityCode=None,
        thermal=None,
        battery={
            "maximumChargeMw": "10",
            "maximumDischargeMw": "10",
            "minimumStoredMwh": "0",
            "maximumStoredMwh": "10",
            "chargeEfficiency": "0.9",
            "dischargeEfficiency": "0.9",
            "meterBoundary": "grid_side_ac",
            "lossPolicy": "zero_auxiliary_and_self_discharge",
            "capacityPolicy": "fixed",
            "simultaneousPolicy": "prohibited",
            "chargingOrigin": "grid",
            "throughputPolicy": "uncapped",
            "maximumThroughputMwh": None,
        },
    )
    battery_facility: dict[str, object] = {
        "id": battery_facility_id,
        "version": 1,
        "effectiveFrom": "2020-01-01T00:00:00Z",
        "effectiveTo": "2022-01-01T00:00:00Z",
        "terms": battery_terms,
    }
    client.call(
        "physical/power-facilities/save",
        {
            "snapshotId": frame,
            "requestId": str(uuid4()),
            "expectedVersion": 0,
            "facility": battery_facility,
        },
        timeout=TIMEOUT,
    )

    # 2. Book floating thermal toll right (24h in 2021-01-10) and a battery right as trader.
    client.call("profile", {"profile": "trader"})
    trade_catalog = client.call(
        "physical/power-trades/catalog", {"snapshotId": frame}, timeout=TIMEOUT
    )
    payment_rule = {
        "frequency": "monthly",
        "rule": "days_after_period_end",
        "days": 20,
        "dayOfMonth": None,
        "dayBasis": "calendar_days",
        "shortMonth": None,
        "adjustment": "unadjusted",
        "calendar": None,
        "implementation": fac_catalog["paymentImplementation"],
    }
    thermal_plan = {
        "snapshotId": frame,
        "facilityId": thermal_facility_id,
        "facilityVersion": 1,
        "grid": {"operatingDate": "2021-01-10", "firstInterval": 1},
        "batteryState": None,
        "batteryDispatch": [],
        "thermalState": {
            "at": "2021-01-10T00:00:00Z",
            "commitment": "offline",
            "elapsedMinutes": 180,
            "previousOutputMw": "0",
            "startsUsed": 0,
            "guaranteedHeatRate": "8.5",
            "guaranteedNoLoadFuelPerHour": "10",
            "guaranteedStartupFuel": "40",
            "terminalPolicy": "require_minimum_times_satisfied",
            "numericalPolicy": "thermal_exact_elapsed_quantity_v1",
        },
        # Suboptimal supplied baseline: stays offline all 24h (operating PV = 0, access fee = -250).
        "thermalDispatch": [
            {
                "commitment": "offline",
                "outputMw": "0",
                "availableMw": "100",
                "startupInstructionAt": None,
            }
            for _ in range(24)
        ],
        "solarRight": None,
        "solarDispatch": [],
        "valuation": {
            "perspective": "resource_right_holder_v1",
            "measure": "remaining_operating_value_v1",
            "currencyCode": power_quote["currencyCode"],
            "rightQuantityCode": right_qty["code"],
            "discounting": False,
            "paymentRule": payment_rule,
            "energyPrice": {
                "mode": "selected_contract_flat_v1",
                "quoteCode": power_quote["code"],
                "fixedPrice": None,
                "curveCode": "local_power_all_in",
                "contractId": jan_power_contract,
            },
            "chargingPrice": None,
            "fuelPrice": {
                "mode": "selected_contract_flat_v1",
                "quoteCode": gas_quote["code"],
                "fixedPrice": None,
                "curveCode": "local_gas",
                "contractId": jan_gas_contract,
            },
            "fuelQuantityBasis": "guaranteed",
            "accessQuoteCode": None,
            "accessPrice": None,
            "accessFeeBasis": None,
            "variablePrice": "0.5",
            "variableQuantityBasis": "energy_output",
            "startupQuoteCode": None,
            "startupPrice": None,
            "startupFeeBasis": None,
        },
    }
    # Check if an access quote exists on right_qty in the synthetic reference catalog.
    right_quotes = [
        q
        for q in fac_catalog["quotes"]
        if q["quantityCode"] == right_qty["code"]
        and q["currencyCode"] == power_quote["currencyCode"]
    ]
    expected_access_fee = Fraction(0)
    if right_quotes:
        thermal_plan["valuation"].update(
            accessQuoteCode=right_quotes[0]["code"],
            accessPrice="250",
            accessFeeBasis="preview_horizon_once_v1",
        )
        expected_access_fee = Fraction(-250) * Fraction(right_quotes[0]["multiplier"])

    book_req = {
        "operationId": str(uuid4()),
        "tradeId": None,
        "expectedRevision": 0,
        "bookId": book_id,
        **trade_booking(),
        "reason": "Synthetic 24h floating combined-cycle thermal toll right",
        "convention": trade_catalog["convention"],
        "plan": thermal_plan,
    }
    booked = client.call("physical/power-trades/book", book_req, timeout=TIMEOUT)
    trade_id = booked["tradeId"]
    binding_id = booked["bindingId"]
    revision = booked["revision"]

    battery_plan = {
        "snapshotId": frame,
        "facilityId": battery_facility_id,
        "facilityVersion": 1,
        "grid": {"operatingDate": "2021-01-11", "firstInterval": 1},
        "batteryState": {
            "at": "2021-01-11T00:00:00Z",
            "storedMwh": "0",
            "cumulativeGridThroughputMwh": "0",
            "terminalMinimumMwh": "0",
            "terminalMaximumMwh": "0",
        },
        "batteryDispatch": [
            {"chargeMw": "10", "dischargeMw": "0", "availablePowerFraction": "1"},
            {"chargeMw": "0", "dischargeMw": "8.1", "availablePowerFraction": "1"},
        ],
        "thermalState": None,
        "thermalDispatch": [],
        "solarRight": None,
        "solarDispatch": [],
        "valuation": {
            "perspective": "resource_right_holder_v1",
            "measure": "remaining_operating_value_v1",
            "currencyCode": power_quote["currencyCode"],
            "rightQuantityCode": right_qty["code"],
            "discounting": False,
            "paymentRule": payment_rule,
            "energyPrice": {
                "mode": "fixed",
                "quoteCode": power_quote["code"],
                "fixedPrice": "100",
                "curveCode": None,
                "contractId": None,
            },
            "chargingPrice": {
                "mode": "fixed",
                "quoteCode": power_quote["code"],
                "fixedPrice": "20",
                "curveCode": None,
                "contractId": None,
            },
            "fuelPrice": None,
            "fuelQuantityBasis": None,
            "accessQuoteCode": None,
            "accessPrice": None,
            "accessFeeBasis": None,
            "variablePrice": None,
            "variableQuantityBasis": None,
            "startupQuoteCode": None,
            "startupPrice": None,
            "startupFeeBasis": None,
        },
    }
    battery_booked = client.call(
        "physical/power-trades/book",
        {
            **book_req,
            "operationId": str(uuid4()),
            "reason": "Synthetic battery right for kind refusal check",
            "plan": battery_plan,
        },
        timeout=TIMEOUT,
    )
    battery_trade_id = battery_booked["tradeId"]

    # 3. Pre-policy baseline: no fabricated policy, 4 model descriptors exposed, static supplied-plan measure.
    initial = client.call(
        "physical/power-trades/get",
        {"snapshotId": frame, "tradeId": trade_id},
        timeout=TIMEOUT,
    )
    initial_pos = client.call(
        "trading/position",
        {
            "context": workspace,
            "tradeId": trade_id,
            "bindingId": binding_id,
            "revision": revision,
            "instrumentType": "operating_right",
        },
        timeout=TIMEOUT,
    )["holding"]
    check(
        "booked thermal toll exposes 4 extrinsic model descriptors and retains supplied-plan baseline without fabricated policy",
        initial.get("valuationPolicy") is None
        and initial.get("extrinsicValuation") is None
        and initial.get("extrinsicRefusal") is None
        and len(initial["extrinsicModels"]) == 4
        and initial_pos["measure"] == "operating_contractual_present_value"
        and Fraction(initial_pos["presentValue"]) == expected_access_fee,
        (initial.get("valuationPolicy"), initial.get("extrinsicModels"), initial_pos),
    )

    check_scenario_previews(client, workspace, trade_id)

    # 4. Zero silent default: refusal on non-thermal kind and before curve vols / correlations exist.
    dp2f_params = {
        "powerMeanReversionRate": "2.5",
        "fuelMeanReversionRate": "1.25",
        "dispatchLevels": 5,
    }
    kind_err = client.call(
        "physical/power-trades/extrinsic",
        {
            "context": workspace,
            "tradeId": battery_trade_id,
            "model": "thermal_toll_2f_lattice_dp_v1",
            "parameters": dp2f_params,
            "includeGreeks": False,
        },
        expected=422,
        timeout=TIMEOUT,
    )
    missing_vols = client.call(
        "physical/power-trades/extrinsic",
        {
            "context": workspace,
            "tradeId": trade_id,
            "model": "thermal_toll_2f_lattice_dp_v1",
            "parameters": dp2f_params,
            "includeGreeks": False,
        },
        expected=422,
        timeout=TIMEOUT,
    )
    check(
        "extrinsic evaluation refuses non-thermal kinds and missing curve volatility marks cleanly",
        kind_err["code"] == "thermal_toll_extrinsic_kind"
        and missing_vols["code"] == "thermal_toll_extrinsic_marks",
        (kind_err, missing_vols),
    )

    # 5. Record monthly curve vols on local_power_all_in and local_gas (editor), verify missing correlation still refuses.
    client.call("profile", {"profile": "editor"})
    for curve, vol in (("local_power_all_in", "0.55"), ("local_gas", "0.40")):
        rec_v = client.call(
            "volatility-marks/record",
            {
                "context": workspace,
                "operationId": str(uuid4()),
                "definitionRevisionId": manifest["revisionId"],
                "curve": curve,
                "reason": f"Synthetic thermal volatility marks on {curve}",
                "marks": [
                    {"month": month, "expectedRevision": 0, "volatility": vol}
                    for month in ("2021-01", "2021-03", "2021-11")
                ],
            },
            timeout=TIMEOUT,
        )
        assert rec_v["marks"][0]["changed"] is True

    client.call("profile", {"profile": "trader"})
    missing_corr = client.call(
        "physical/power-trades/extrinsic",
        {
            "context": workspace,
            "tradeId": trade_id,
            "model": "thermal_toll_2f_lattice_dp_v1",
            "parameters": dp2f_params,
            "includeGreeks": False,
        },
        expected=422,
        timeout=TIMEOUT,
    )
    check(
        "extrinsic evaluation refuses cleanly with thermal_toll_extrinsic_marks when cross-curve correlation is still absent",
        missing_corr["code"] == "thermal_toll_extrinsic_marks",
        missing_corr,
    )

    # Record cross-curve correlation between local_gas and local_power_all_in.
    client.call("profile", {"profile": "editor"})
    corr_rec = client.call(
        "correlation-marks/record",
        {
            "context": workspace,
            "operationId": str(uuid4()),
            "definitionRevisionId": manifest["revisionId"],
            "firstCurve": "local_gas",
            "secondCurve": "local_power_all_in",
            "reason": "Synthetic thermal power-gas correlations",
            "marks": [
                {"month": month, "expectedRevision": 0, "correlation": "0.35"}
                for month in ("2021-01", "2021-03", "2021-11")
            ],
        },
        timeout=TIMEOUT,
    )
    check(
        "editor records monthly volatility marks on both curves and cross-curve power-fuel correlation",
        corr_rec["marks"][0]["changed"] is True,
        corr_rec,
    )
    client.call("profile", {"profile": "trader"})

    check_transition_days(
        client,
        query,
        workspace,
        fac_catalog,
        thermal_facility,
        book_req,
        dp2f_params,
        expected_access_fee,
    )

    # 6. Evaluate ALL THREE stochastic models via /physical/power-trades/extrinsic (+ retained-context includeGreeks regression).
    dp2f_eval = client.call(
        "physical/power-trades/extrinsic",
        {
            "context": workspace,
            "tradeId": trade_id,
            "model": "thermal_toll_2f_lattice_dp_v1",
            "parameters": dp2f_params,
            "includeGreeks": True,
        },
        timeout=TIMEOUT,
    )
    dp2f_total = Fraction(dp2f_eval["totalPresentValueExact"])
    dp2f_intr = Fraction(dp2f_eval["intrinsicPresentValueExact"])
    dp2f_ext = Fraction(dp2f_eval["extrinsicValueExact"])
    dp2f_intr_op = Fraction(dp2f_eval["intrinsicOperatingPresentValueExact"])
    dp2f_sup_op = Fraction(dp2f_eval["suppliedOperatingPresentValueExact"])
    dp2f_fee = Fraction(dp2f_eval["accessFeePresentValueExact"])
    curve_greeks = {g["role"]: g for g in dp2f_eval["greeks"]["curves"]}
    p_delta = Fraction(curve_greeks["power"]["delta"])
    f_delta = Fraction(curve_greeks["fuel"]["delta"])
    p_gamma = Fraction(curve_greeks["power"]["gamma"])
    f_gamma = Fraction(curve_greeks["fuel"]["gamma"])
    par_vegas = {
        v["curve"]: Fraction(v["vega"]) for v in dp2f_eval["greeks"]["parallelVegas"]
    }
    month_vegas = [Fraction(v["vega"]) for v in dp2f_eval["greeks"]["monthlyVegas"]]
    check(
        "2F correlated lattice DP returns exact decomposition, 24 hourly intervals, Power/Fuel Delta/Gamma and positive Vegas",
        dp2f_ext > 0
        and dp2f_total == dp2f_intr + dp2f_ext
        and dp2f_intr_op > dp2f_sup_op
        and dp2f_fee == expected_access_fee
        and len(dp2f_eval["expectedIntervals"]) == 24
        and len(dp2f_eval["volatilitySources"]) == 2
        and len(dp2f_eval["correlationSources"]) == 1
        and p_delta > 0
        and f_delta < 0
        and p_gamma >= 0
        and f_gamma >= 0
        and len(par_vegas) == 2
        and all(v > 0 for v in par_vegas.values())
        and len(month_vegas) == 2
        and all(v > 0 for v in month_vegas),
        {
            "total": str(dp2f_total),
            "intr": str(dp2f_intr),
            "ext": str(dp2f_ext),
            "pDelta": str(p_delta),
            "fDelta": str(f_delta),
            "parVegas": {k: str(v) for k, v in par_vegas.items()},
        },
    )

    # Retained-context includeGreeks=true regression test!
    retained_ctx = {
        **workspace,
        "knowledgeMode": "retained",
        "contextId": dp2f_eval["context"]["contextId"],
    }
    dp2f_retained = client.call(
        "physical/power-trades/extrinsic",
        {
            "context": retained_ctx,
            "tradeId": trade_id,
            "model": "thermal_toll_2f_lattice_dp_v1",
            "parameters": dp2f_params,
            "includeGreeks": True,
        },
        timeout=TIMEOUT,
    )
    check(
        "retained-context extrinsic evaluation with includeGreeks=true succeeds and reproduces exact PV and Greeks",
        dp2f_retained["totalPresentValueExact"] == dp2f_eval["totalPresentValueExact"]
        and dp2f_retained["greeks"] == dp2f_eval["greeks"],
        (
            dp2f_retained.get("totalPresentValueExact"),
            dp2f_eval.get("totalPresentValueExact"),
        ),
    )

    lsmc_params = {
        "powerMeanReversionRate": "2.5",
        "fuelMeanReversionRate": "1.25",
        "dispatchLevels": 5,
        "pathCount": 512,
        "seed": 42,
        "basisOrder": 2,
    }
    lsmc_1 = client.call(
        "physical/power-trades/extrinsic",
        {
            "context": workspace,
            "tradeId": trade_id,
            "model": "thermal_toll_2f_lsmc_v1",
            "parameters": lsmc_params,
            "includeGreeks": False,
        },
        timeout=TIMEOUT,
    )
    lsmc_2 = client.call(
        "physical/power-trades/extrinsic",
        {
            "context": workspace,
            "tradeId": trade_id,
            "model": "thermal_toll_2f_lsmc_v1",
            "parameters": lsmc_params,
            "includeGreeks": False,
        },
        timeout=TIMEOUT,
    )
    lsmc_total = Fraction(lsmc_1["totalPresentValueExact"])
    lsmc_ext = Fraction(lsmc_1["extrinsicValueExact"])
    check(
        "2F correlated antithetic LSMC is bit-for-bit seed-repeatable and tracks 2F lattice DP closely",
        lsmc_1["totalPresentValueExact"] == lsmc_2["totalPresentValueExact"]
        and lsmc_1["expectedIntervals"] == lsmc_2["expectedIntervals"]
        and lsmc_ext > 0
        and abs(lsmc_total - dp2f_total)
        <= max(dp2f_total * Fraction(15, 100), Fraction(500)),
        {"lsmc": str(lsmc_total), "dp2f": str(dp2f_total), "lsmcExt": str(lsmc_ext)},
    )

    spark1f_params = {"meanReversionRate": "2.0", "dispatchLevels": 5}
    spark1f_eval = client.call(
        "physical/power-trades/extrinsic",
        {
            "context": workspace,
            "tradeId": trade_id,
            "model": "thermal_toll_1f_spark_lattice_dp_v1",
            "parameters": spark1f_params,
            "includeGreeks": True,
        },
        timeout=TIMEOUT,
    )
    spark_ext = Fraction(spark1f_eval["extrinsicValueExact"])
    spark_curves = {g["role"]: g for g in spark1f_eval["greeks"]["curves"]}
    check(
        "1F spark-spread arithmetic OU lattice DP produces positive extrinsic value and directional Power/Fuel Greeks",
        spark_ext > 0
        and Fraction(spark_curves["power"]["delta"]) > 0
        and Fraction(spark_curves["fuel"]["delta"]) < 0
        and all(
            Fraction(v["vega"]) > 0 for v in spark1f_eval["greeks"]["parallelVegas"]
        ),
        {
            "sparkTotal": spark1f_eval["totalPresentValueExact"],
            "sparkExt": str(spark_ext),
            "curves": spark_curves,
        },
    )

    bad_policy = client.call(
        "physical/power-trades/extrinsic",
        {
            "context": workspace,
            "tradeId": trade_id,
            "model": "thermal_toll_2f_lattice_dp_v1",
            "parameters": {
                "powerMeanReversionRate": "2.5",
                "fuelMeanReversionRate": "1.25",
                "dispatchLevels": 99,
            },
            "includeGreeks": False,
        },
        expected=422,
        timeout=TIMEOUT,
    )
    check(
        "out-of-range extrinsic parameters refuse cleanly with thermal_toll_extrinsic_policy",
        bad_policy["code"] == "thermal_toll_extrinsic_policy",
        bad_policy,
    )

    # 7. Persist valuation policy rev 1 (2F Lattice DP): viewer 403, D238 replay/status/conflict, no-op, stale 409.
    policy_cmd = {
        "context": workspace,
        "operationId": str(uuid4()),
        "tradeId": trade_id,
        "expectedRevision": 0,
        "reason": "Adopt 2F correlated lattice DP for combined-cycle thermal toll",
        "model": "thermal_toll_2f_lattice_dp_v1",
        "parameters": dp2f_params,
    }
    client.call("profile", {"profile": "viewer"})
    client.call(
        "physical/power-trades/valuation-policy",
        policy_cmd,
        expected=403,
        timeout=TIMEOUT,
    )
    client.call("profile", {"profile": "trader"})

    rec1 = client.call(
        "physical/power-trades/valuation-policy", policy_cmd, timeout=TIMEOUT
    )
    rec1_replay = client.call(
        "physical/power-trades/valuation-policy", policy_cmd, timeout=TIMEOUT
    )
    rec1_status = client.call(
        "physical/power-trades/valuation-policy/status",
        {"operationId": policy_cmd["operationId"]},
        timeout=TIMEOUT,
    )
    conflict_cmd = {**policy_cmd, "reason": "Conflicting retry payload"}
    conflict_err = client.call(
        "physical/power-trades/valuation-policy",
        conflict_cmd,
        expected=409,
        timeout=TIMEOUT,
    )
    noop_cmd = {**policy_cmd, "operationId": str(uuid4()), "expectedRevision": 1}
    rec1_noop = client.call(
        "physical/power-trades/valuation-policy", noop_cmd, timeout=TIMEOUT
    )
    stale_cmd = {
        **policy_cmd,
        "operationId": str(uuid4()),
        "expectedRevision": 0,
        "model": "thermal_toll_1f_spark_lattice_dp_v1",
        "parameters": spark1f_params,
    }
    stale_err = client.call(
        "physical/power-trades/valuation-policy",
        stale_cmd,
        expected=409,
        timeout=TIMEOUT,
    )
    check(
        "valuation policy enforces viewer 403, D238 replay/status/conflict 409, same-head no-op and optimistic concurrency 409",
        rec1["changed"] is True
        and rec1["revision"] == 1
        and rec1_replay == rec1
        and rec1_status == rec1
        and conflict_err["code"] == "thermal_toll_request_conflict"
        and rec1_noop["changed"] is False
        and rec1_noop["policyId"] == rec1["policyId"]
        and stale_err["code"] == "thermal_toll_policy_stale",
        (rec1, conflict_err, rec1_noop, stale_err),
    )

    # 8. /physical/power-trades/get, /trading/position, and /trading/blotter reflect thermal_toll_extrinsic_present_value!
    after_get = client.call(
        "physical/power-trades/get",
        {"snapshotId": frame, "tradeId": trade_id},
        timeout=TIMEOUT,
    )
    pos_read = client.call(
        "trading/position",
        {
            "context": workspace,
            "tradeId": trade_id,
            "bindingId": binding_id,
            "revision": revision,
            "instrumentType": "operating_right",
        },
        timeout=TIMEOUT,
    )["holding"]
    blotter = client.call(
        "trading/blotter",
        {
            "context": workspace,
            "view": {
                "mode": "trades",
                "bookIds": [book_id],
                "portfolioIds": [],
                "groupBy": [],
                "measures": [],
                "pivotConvention": None,
            },
        },
        timeout=TIMEOUT,
    )
    blotter_row = next(r for r in blotter["holdings"] if r["tradeId"] == trade_id)
    check(
        "/physical/power-trades/get, /trading/position and /trading/blotter reflect thermal_toll_extrinsic_present_value identically",
        after_get["valuationPolicy"]["revision"] == 1
        and after_get["valuationPolicy"]["model"] == "thermal_toll_2f_lattice_dp_v1"
        and after_get["extrinsicValuation"] is not None
        and Fraction(after_get["extrinsicValuation"]["totalPresentValueExact"])
        == dp2f_total
        and pos_read["measure"] == "thermal_toll_extrinsic_present_value"
        and pos_read["measureLabel"] == "Thermal toll extrinsic PV"
        and Fraction(pos_read["presentValue"]) == dp2f_total
        and blotter_row["measure"] == "thermal_toll_extrinsic_present_value"
        and blotter_row["measureLabel"] == "Thermal toll extrinsic PV"
        and blotter_row["valuationModel"] == "thermal_toll_2f_lattice_dp_v1"
        and blotter_row["valuationPolicyRevision"] == "1"
        and Fraction(blotter_row["presentValue"]) == dp2f_total,
        (after_get.get("valuationPolicy"), pos_read, blotter_row),
    )

    # 9. Record explicit direct_curve_marks_v1 bindings on both curves, then run Shared Portfolio Risk + queued RiskWorker bit-for-bit parity!
    client.call("profile", {"profile": "approver"})
    for curve_code in ("local_power_all_in", "local_gas"):
        owner = {
            "catalogId": manifest["catalogId"],
            "definitionRevisionId": manifest["revisionId"],
            "curveCode": curve_code,
        }
        b_setup = client.call(
            "curve-vol-surface-bindings/setup",
            {"snapshotId": frame, "owners": [owner]},
            timeout=TIMEOUT,
        )
        b_rec = client.call(
            "curve-vol-surface-bindings/record",
            {
                "context": b_setup["context"],
                "asOf": b_setup["asOf"],
                "command": {
                    "requestId": str(uuid4()),
                    "owner": owner,
                    "expectedRevision": 0,
                    "sourceMode": "direct_curve_marks_v1",
                    "product": None,
                    "coordinateRule": None,
                    "sliceMatchingRule": None,
                    "effectiveAt": None,
                    "reason": f"Explicit direct curve volatility marks for {curve_code} thermal toll",
                },
            },
            timeout=TIMEOUT,
        )
        assert b_rec["changed"] and b_rec["sourceMode"] == "direct_curve_marks_v1", (
            b_rec
        )

    client.call("profile", {"profile": "risk"})
    risk_scope = {
        "context": workspace,
        "bookIds": [book_id],
        "portfolioIds": [],
        "tradeIds": [trade_id],
    }
    risk_cat = client.call("portfolio/risk/catalog", risk_scope, timeout=TIMEOUT)
    cv_targets = {t["curveCode"]: t for t in risk_cat.get("curveVolTargets", [])}
    power_cv = cv_targets.get("local_power_all_in")
    gas_cv = cv_targets.get("local_gas")
    check(
        "portfolio/risk/catalog discovers both local_power_all_in and local_gas curve_vol targets and thermal_toll_extrinsic_present_value measure",
        power_cv is not None
        and gas_cv is not None
        and any(b["month"] == "2021-01" for b in power_cv["buckets"])
        and any(b["month"] == "2021-01" for b in gas_cv["buckets"])
        and any(
            m["measure"] == "thermal_toll_extrinsic_present_value"
            for m in risk_cat.get("measures", [])
        ),
        (cv_targets, risk_cat.get("measures")),
    )
    assert power_cv is not None and gas_cv is not None

    risk_retained = {
        **workspace,
        "knowledgeMode": "retained",
        "contextId": risk_cat["context"]["contextId"],
    }
    power_factor = next(
        f
        for f in risk_cat["factors"]
        if f["factor"]["target"]["curve"]["code"] == "local_power_all_in"
        and f["deliveryFrom"] == "2021-01-01"
    )
    # local_gas is a spread curve derived from future + bridge_basis + gas_basis; bumping gas_basis shocks local_gas 1:1.
    gas_factor = next(
        f
        for f in risk_cat["factors"]
        if f["factor"]["target"]["curve"]["code"] == "gas_basis"
        and f["deliveryFrom"] == "2021-01-01"
    )
    power_jan_bucket = next(b for b in power_cv["buckets"] if b["month"] == "2021-01")
    gas_jan_bucket = next(b for b in gas_cv["buckets"] if b["month"] == "2021-01")
    joint_caps = risk_cat["joint"]
    tol = {"absolute": "250", "relative": "0.5"}

    base_risk_req = {
        "context": risk_retained,
        "bookIds": [book_id],
        "portfolioIds": [],
        "tradeIds": [trade_id],
        "detail": "holdings",
        "convention": risk_cat["convention"],
        "numericalPolicy": risk_cat["numericalPolicy"],
        "pricingPolicy": risk_cat["pricingPolicy"],
        "stress": [],
    }
    sens_req = {
        **base_risk_req,
        "bumps": [
            {
                "factor": power_factor["factor"],
                "size": "0.5",
                "convention": risk_cat["bumpConvention"],
            },
            {
                "factor": gas_factor["factor"],
                "size": "0.05",
                "convention": risk_cat["bumpConvention"],
            },
        ],
        "volatilityBumps": [
            {
                "target": power_jan_bucket["target"],
                "basis": "absolute",
                "size": "0.01",
                "convention": risk_cat["volatilityBumpConventions"]["absolute"],
            },
            {
                "target": gas_jan_bucket["target"],
                "basis": "absolute",
                "size": "0.01",
                "convention": risk_cat["volatilityBumpConventions"]["absolute"],
            },
        ],
    }
    joint_req = {
        **base_risk_req,
        "bumps": [],
        "volatilityBumps": [],
        "joint": {
            "convention": joint_caps["convention"],
            "scenarios": None,
            "derivatives": {
                "convention": joint_caps["derivativeConvention"],
                "axes": [
                    {
                        "id": "pwr_jan_px",
                        "bump": {
                            "factor": power_factor["factor"],
                            "size": "0.5",
                            "convention": joint_caps["bumpConvention"],
                        },
                        "deltaTolerance": tol,
                        "gammaTolerance": tol,
                    },
                    {
                        "id": "pwr_jan_vol",
                        "volatilityBump": {
                            "target": power_jan_bucket["target"],
                            "basis": "absolute",
                            "size": "0.01",
                            "convention": joint_caps["volatilityBumpConventions"][
                                "absolute"
                            ],
                        },
                        "deltaTolerance": tol,
                        "gammaTolerance": tol,
                    },
                ],
                "mixed": [
                    {
                        "id": "pwr_jan_vanna",
                        "firstAxis": "pwr_jan_px",
                        "secondAxis": "pwr_jan_vol",
                        "tolerance": tol,
                    }
                ],
            },
        },
    }
    report = client.call("portfolio/risk", sens_req, timeout=TIMEOUT)
    p_tot = report["factors"][0]["totals"][0]
    g_tot = report["factors"][1]["totals"][0]
    pv_tot = report["volatilityFactors"][0]["totals"][0]
    gv_tot = report["volatilityFactors"][1]["totals"][0]

    joint_report = client.call("portfolio/risk", joint_req, timeout=TIMEOUT)
    derivs = {(d["id"], d["formula"]): d for d in joint_report["joint"]["derivatives"]}
    volga_d = derivs.get(("pwr_jan_vol", "central_diagonal_second_difference_v1"))
    vanna_d = derivs.get(("pwr_jan_vanna", "central_mixed_second_difference_v1"))
    check(
        "portfolio/risk delivers Power/Fuel Delta/Gamma, Power & Fuel monthly Vegas, and Joint Vanna & Volga on extrinsic thermal toll",
        p_tot["measure"] == "thermal_toll_extrinsic_present_value"
        and p_tot["measureLabel"] == "Thermal toll extrinsic PV"
        and Fraction(p_tot["values"]["base"]) == dp2f_total
        and Fraction(p_tot["values"]["delta"]) > 0
        and Fraction(g_tot["values"]["delta"]) < 0
        and Fraction(pv_tot["values"]["vega"]) > 0
        and Fraction(gv_tot["values"]["vega"]) > 0
        and volga_d is not None
        and volga_d["measure"] == "volga"
        and vanna_d is not None
        and vanna_d["measure"] == "vanna",
        (p_tot, g_tot, pv_tot, gv_tot, sorted(derivs.keys())),
    )

    sens_job = client.call(
        "portfolio/risk/jobs",
        {"requestId": str(uuid4()), "request": sens_req},
        timeout=TIMEOUT,
    )
    run_worker()
    joint_job = client.call(
        "portfolio/risk/jobs",
        {"requestId": str(uuid4()), "request": joint_req},
        timeout=TIMEOUT,
    )
    run_worker()
    sens_done = client.call(f"portfolio/risk/jobs/{sens_job['id']}", timeout=TIMEOUT)
    joint_done = client.call(f"portfolio/risk/jobs/{joint_job['id']}", timeout=TIMEOUT)
    joint_done_data = {
        k: v for k, v in joint_done["result"]["joint"].items() if k != "partitions"
    }
    joint_live_data = {
        k: v for k, v in joint_report["joint"].items() if k != "partitions"
    }
    check(
        "queued RiskWorker reproduces extrinsic thermal toll factors, Power/Fuel vegas and Joint Vanna/Volga bit-for-bit",
        sens_done["state"] == "completed"
        and sens_done["result"]["factors"] == report["factors"]
        and sens_done["result"]["volatilityFactors"] == report["volatilityFactors"]
        and joint_done["state"] == "completed"
        and joint_done_data == joint_live_data,
        (
            sens_done.get("state"),
            sens_done.get("error"),
            joint_done.get("state"),
            joint_done.get("error"),
        ),
    )

    # 10. Switch to 2F LSMC (rev 2), 1F Spark DP (rev 3), back to 2F Lattice DP (rev 4), then revert to supplied plan (rev 5).
    client.call("profile", {"profile": "trader"})
    rec2 = client.call(
        "physical/power-trades/valuation-policy",
        {
            "context": workspace,
            "operationId": str(uuid4()),
            "tradeId": trade_id,
            "expectedRevision": 1,
            "reason": "Switch thermal toll valuation to 2F correlated LSMC",
            "model": "thermal_toll_2f_lsmc_v1",
            "parameters": lsmc_params,
        },
        timeout=TIMEOUT,
    )
    after_lsmc = client.call(
        "trading/position",
        {
            "context": workspace,
            "tradeId": trade_id,
            "bindingId": binding_id,
            "revision": revision,
            "instrumentType": "operating_right",
        },
        timeout=TIMEOUT,
    )["holding"]
    check(
        "policy rev 2 switches contract PV immediately to 2F correlated LSMC",
        rec2["revision"] == 2 and Fraction(after_lsmc["presentValue"]) == lsmc_total,
        (rec2, after_lsmc),
    )

    rec3 = client.call(
        "physical/power-trades/valuation-policy",
        {
            "context": workspace,
            "operationId": str(uuid4()),
            "tradeId": trade_id,
            "expectedRevision": 2,
            "reason": "Switch thermal toll valuation to 1F spark-spread lattice DP",
            "model": "thermal_toll_1f_spark_lattice_dp_v1",
            "parameters": spark1f_params,
        },
        timeout=TIMEOUT,
    )
    after_1f = client.call(
        "trading/position",
        {
            "context": workspace,
            "tradeId": trade_id,
            "bindingId": binding_id,
            "revision": revision,
            "instrumentType": "operating_right",
        },
        timeout=TIMEOUT,
    )["holding"]
    check(
        "policy rev 3 switches contract PV immediately to 1F spark-spread lattice DP",
        rec3["revision"] == 3
        and Fraction(after_1f["presentValue"])
        == Fraction(spark1f_eval["totalPresentValueExact"]),
        (rec3, after_1f),
    )

    rec4 = client.call(
        "physical/power-trades/valuation-policy",
        {
            "context": workspace,
            "operationId": str(uuid4()),
            "tradeId": trade_id,
            "expectedRevision": 3,
            "reason": "Revert A->B->C->A back to 2F correlated lattice DP at same snapshot",
            "model": "thermal_toll_2f_lattice_dp_v1",
            "parameters": dp2f_params,
        },
        timeout=TIMEOUT,
    )
    check(
        "policy rev 4 allows A->B->C->A reversion back to 2F lattice DP at same snapshot",
        rec4["changed"] is True
        and rec4["revision"] == 4
        and rec4["policyId"] != rec1["policyId"],
        rec4,
    )

    rec5 = client.call(
        "physical/power-trades/valuation-policy",
        {
            "context": workspace,
            "operationId": str(uuid4()),
            "tradeId": trade_id,
            "expectedRevision": 4,
            "reason": "Revert explicitly to booked supplied-plan valuation",
            "model": "thermal_toll_supplied_plan_v1",
            "parameters": None,
        },
        timeout=TIMEOUT,
    )
    hist = client.call(
        "physical/power-trades/valuation-policy/history",
        {"context": workspace, "tradeId": trade_id, "offset": 0, "limit": 10},
        timeout=TIMEOUT,
    )
    after_revert_get = client.call(
        "physical/power-trades/get",
        {"snapshotId": frame, "tradeId": trade_id},
        timeout=TIMEOUT,
    )
    after_revert_pos = client.call(
        "trading/position",
        {
            "context": workspace,
            "tradeId": trade_id,
            "bindingId": binding_id,
            "revision": revision,
            "instrumentType": "operating_right",
        },
        timeout=TIMEOUT,
    )["holding"]
    check(
        "policy rev 5 reverts cleanly to thermal_toll_supplied_plan_v1 and history returns revisions [5, 4, 3, 2, 1]",
        rec5["revision"] == 5
        and [r["revision"] for r in hist["revisions"]] == [5, 4, 3, 2, 1]
        and after_revert_get.get("extrinsicValuation") is None
        and after_revert_pos["measure"] == "operating_contractual_present_value"
        and Fraction(after_revert_pos["presentValue"]) == expected_access_fee,
        (rec5, hist, after_revert_pos),
    )
    # Start at midnight Eastern on February 1. The first 10 hours use January gas.
    # Keep the original facility, trades and valuation frame intact.
    client.call("profile", {"profile": "editor"})
    parameters = thermal_terms["thermal"]
    assert isinstance(parameters, dict)
    uprated = dict(
        parameters,
        maximumOutputMw="500",
        rampUpMwPerHour="500",
        rampDownMwPerHour="500",
        startupMaximumOutputMw="500",
        shutdownMaximumOutputMw="500",
    )
    enlarged = dict(
        thermal_facility, version=2, terms=dict(thermal_terms, thermal=uprated)
    )
    client.call(
        "physical/power-facilities/save",
        {
            "snapshotId": frame,
            "requestId": str(uuid4()),
            "expectedVersion": 1,
            "facility": enlarged,
        },
        timeout=TIMEOUT,
    )
    # The synthetic December 15 base forwards are 3.07 and 3.125. Set only
    # the regional basis to produce exact January and February prices of 3 and 5.
    basis = client.call("evaluate", {"snapshotId": frame, "curve": "gas_basis"})[
        "points"
    ]
    strip = frame
    for point, amount in zip(basis[:2], ("-0.07", "1.875"), strict=True):
        (observation,) = point["lineage"]
        strip = client.call(
            "corrections",
            {"snapshotId": strip, "observationId": observation, "value": amount},
        )["frame"]["id"]
    points = client.call("evaluate", {"snapshotId": strip, "curve": "local_gas"})[
        "points"
    ]
    assert [Fraction(p["value"]) for p in points[:2]] == [3, 5]
    strip_context = dict(workspace, snapshotId=strip)
    feb_power = next(
        row["contractId"]
        for row in fac_catalog["priceContracts"]
        if row["curveCode"] == "local_power_all_in"
        and row["deliveryFrom"] == "2021-02-01"
    )
    gas = dict(
        thermal_plan["valuation"]["fuelPrice"],
        mode="gas_day_0900_central_v1",
        contractId=None,
    )
    power = dict(thermal_plan["valuation"]["energyPrice"], contractId=feb_power)
    sides = [
        {
            "key": "output",
            "name": "Power",
            "coefficient": "1",
            "quantitySource": "energy_output",
            "kind": "payment",
            "paymentRule": payment_rule,
            "price": power,
        },
        {
            "key": "input",
            "name": "Gas",
            "coefficient": "-1",
            "quantitySource": "guaranteed_fuel",
            "kind": "payment",
            "paymentRule": payment_rule,
            "price": gas,
        },
    ]
    composition = {
        k: thermal_plan["valuation"][k]
        for k in (
            "perspective",
            "measure",
            "currencyCode",
            "rightQuantityCode",
            "discounting",
        )
    }
    composition.update(implementation="operating_side_composition_v2", sides=sides)
    state = thermal_plan["thermalState"]
    dispatch = thermal_plan["thermalDispatch"]
    assert isinstance(state, dict) and isinstance(dispatch, list)
    plan = dict(
        thermal_plan,
        snapshotId=strip,
        facilityVersion=2,
        grid={"operatingDate": "2021-02-01", "firstInterval": 6},
        valuation=None,
        composition=composition,
        thermalState=dict(
            state,
            at="2021-02-01T05:00:00Z",
            commitment="online",
            previousOutputMw="500",
            guaranteedHeatRate="7",
            guaranteedNoLoadFuelPerHour="0",
            guaranteedStartupFuel="0",
        ),
        thermalDispatch=[
            dict(row, commitment="online", outputMw="500", availableMw="500")
            for row in dispatch
        ],
    )
    # The facility assigns local_gas. Both flat and gas-day prices must follow
    # guaranteed_fuel even though the composed Side's display name is "Gas".
    client.call("profile", {"profile": "operator"})
    profile = client.call(
        "desk/facility-profile",
        {
            "operationId": str(uuid4()),
            "record": {
                "kind": "thermal",
                "code": "synthetic_thermal_strip",
                "name": "Synthetic thermal strip",
                "expectedRevision": 0,
                "definitionRevisionId": manifest["revisionId"],
                "effectiveAt": "2020-12-01T00:00:00Z",
                "plantId": thermal_facility_id,
                "plantVersion": 2,
                "fuelPipeline": "test_pipeline_a",
                "fuelZone": "synthetic_gas_zone_a",
                "fuelPoint": "synthetic_gas_point_a",
                "fuelProduct": "test_gas",
                "powerLocation": "test_hub_a",
                "powerAssignment": "local_power_all_in",
            },
        },
        timeout=TIMEOUT,
    )
    request = dict(
        book_req, operationId=str(uuid4()), plan=plan, facilityProfileId=profile["id"]
    )
    client.call("profile", {"profile": "trader"})

    def with_price(slot: int, price: Mapping[str, object]) -> dict[str, object]:
        changed = [
            dict(side, price=price) if i == slot else side
            for i, side in enumerate(sides)
        ]
        return dict(
            request, plan=dict(plan, composition=dict(composition, sides=changed))
        )

    def refuse_booking(candidate: Mapping[str, object], code: str) -> None:
        refused = client.call(
            "physical/power-trades/book",
            dict(candidate, operationId=str(uuid4())),
            expected=422,
            timeout=TIMEOUT,
        )
        assert refused["code"] == code, refused

    # Exercise the native command separately. Invalid prices must fail before
    # the missing schedule stage that a valid but unstaged request reaches.
    def native_refusal(candidate: Mapping[str, object], code: str) -> None:
        body = dict(candidate, operationId=str(uuid4()))
        prepared = {"instrumentId": str(uuid4()), "members": []}
        try:
            runtime_query(
                query,
                manifest,
                f"SELECT security.book_operating_right('{manifest['catalogId']}',"
                f"{literal(body)},{literal(prepared)},'2020-12-15T16:00:00Z');",
                commit=False,
            )
        except RuntimeError as error:
            assert code in str(error).split(), error
        else:
            raise AssertionError(
                f"Native booking accepted a request expected to fail with {code}"
            )

    native_refusal(request, "operating_schedule")
    gas_on_power = dict(power, mode=gas["mode"], contractId=None)
    battery_prices = battery_plan["valuation"]
    assert isinstance(battery_prices, dict)
    invalid_battery = dict(
        battery_plan, valuation=dict(battery_prices, energyPrice=gas_on_power)
    )
    battery_request = dict(book_req, plan=invalid_battery)
    refuse_booking(battery_request, "structured_power_price")
    native_refusal(battery_request, "operating_booking_price")
    for invalid in (
        with_price(1, dict(gas, contractId=jan_gas_contract)),
        with_price(1, dict(gas, fixedPrice="3")),
        with_price(0, gas_on_power),
    ):
        refuse_booking(invalid, "structured_power_price")
        native_refusal(invalid, "operating_booking_price")
    print("PASS thermal gas-day HTTP and native price refusals", flush=True)

    feb_base = next(
        row["contractId"]
        for row in fac_catalog["priceContracts"]
        if row["curveCode"] == "base_forward" and row["deliveryFrom"] == "2021-02-01"
    )
    for mode, contract in (
        (gas["mode"], None),
        ("selected_contract_flat_v1", feb_base),
    ):
        mismatch = with_price(
            1, dict(gas, mode=mode, curveCode="base_forward", contractId=contract)
        )
        refuse_booking(mismatch, "desk_facility")
    saved = client.call("physical/power-trades/book", request, timeout=TIMEOUT)
    assert (
        query(
            f"SELECT profile_id FROM desk.facility_trades WHERE catalog_id='{manifest['catalogId']}' "
            f"AND trade_id='{saved['tradeId']}';"
        )
        == profile["id"]
    )
    print(
        "PASS composed fuel follows the facility curve for flat and gas-day prices",
        flush=True,
    )
    assert client.call("physical/power-trades/book", request, timeout=TIMEOUT) == saved
    selection = {"snapshotId": strip, "tradeId": saved["tradeId"]}
    read = client.call("physical/power-trades/get", selection, timeout=TIMEOUT)
    assert read["terms"]["plan"]["composition"] == composition

    # The UTC booking grid is aligned. Test the native cell check on the last
    # January fuel price row, then extend just its exclusive end by one microsecond.
    def cell_date(extra_micros: int) -> str:
        return query(f"""
            SELECT trading.thermal_cell_date(unit_catalog_id,unit_revision_id,
                interval_from,interval_to + {extra_micros} * interval '1 microsecond')
            FROM trading.side_schedule_rows
            WHERE catalog_id='{manifest["catalogId"]}'
              AND schedule_id='{read["sides"][1]["scheduleId"]}'
              AND operation='operating_contract_price'
              AND interval_to='2021-02-01T15:00:00Z';
        """)

    assert cell_date(0) == "2021-01-31"
    try:
        cell_date(1)
    except RuntimeError as error:
        assert "operating_schedule_price" in str(error).split(), error
    else:
        raise AssertionError("A fuel program cell crossed the Central gas-day boundary")
    print("PASS native fuel program rejects a cell spanning two gas days", flush=True)

    values = {
        term["label"]: term["value"]
        for section in read["sideGroups"][0]["sides"][1]["overviewSections"]
        for term in section["values"]
    }
    assert (
        values["Price policy"] == gas["mode"] and values["Market curve"] == "local_gas"
    ), values
    assert "Market contract" not in values, values
    expense = client.call(
        "physical/power-trades/valuation", selection, timeout=TIMEOUT
    )["valuation"]["sides"][1]
    rows = expense["rows"]
    assert len(rows) == 24 and sum(fraction(r["quantity"]) for r in rows[:10]) == 35000
    assert sum(fraction(r["quantity"]) for r in rows[10:]) == 49000
    assert [fraction(r["amount"]) for r in rows] == [10500] * 10 + [17500] * 14
    assert fraction(expense["contribution"]) == -350000
    client.call("profile", {"profile": "editor"})
    for curve in ("local_gas", "local_power_all_in"):
        client.call(
            "volatility-marks/record",
            {
                "context": strip_context,
                "operationId": str(uuid4()),
                "definitionRevisionId": manifest["revisionId"],
                "curve": curve,
                "reason": "Synthetic February volatility",
                "marks": [
                    {"month": "2021-02", "expectedRevision": 0, "volatility": "0.40"}
                ],
            },
            timeout=TIMEOUT,
        )
    client.call(
        "correlation-marks/record",
        {
            "context": strip_context,
            "operationId": str(uuid4()),
            "definitionRevisionId": manifest["revisionId"],
            "firstCurve": "local_gas",
            "secondCurve": "local_power_all_in",
            "reason": "Synthetic February correlation",
            "marks": [
                {"month": "2021-02", "expectedRevision": 0, "correlation": "0.35"}
            ],
        },
        timeout=TIMEOUT,
    )
    client.call("profile", {"profile": "trader"})
    result = client.call(
        "physical/power-trades/extrinsic",
        {
            "context": strip_context,
            "tradeId": saved["tradeId"],
            "model": "thermal_toll_2f_lattice_dp_v1",
            "parameters": dp2f_params,
            "includeGreeks": False,
        },
        timeout=TIMEOUT,
    )
    fuels = [Fraction(row["forwardFuelPrice"]) for row in result["expectedIntervals"]]
    assert fuels == [3] * 10 + [5] * 14, fuels
    print(
        "PASS TM-02 HTTP saved composition, replay and booked valuation: 35000/49000 fuel units, 350000 expense",
        flush=True,
    )
    check_fractional_notice(client, query, thermal_facility, book_req, policy_cmd)
    print("Thermal toll extrinsic HTTP + RiskWorker checks passed.", flush=True)
