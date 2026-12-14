"""End-to-end HTTP + PostgreSQL 19 + RiskWorker qualification for extrinsic battery storage (D579).

Verifies:
- Floating 24-hour grid-scale battery storage booking (10 MW / 20 MWh, 95%/95% AC-AC efficiency,
  40 MWh cumulative throughput cap, variable throughput fee and optional horizon access fee),
- Strict refusals: 422 battery_extrinsic_kind on thermal operating rights, 422 battery_extrinsic_marks
  before volatility marks exist, and 422 battery_extrinsic_policy when throughputLevels=1 on a capped battery,
- Interactive /physical/power-trades/battery/extrinsic evaluation (with Price Delta/Gamma & monthly vega
  ladder) across all three stochastic models (1F Arithmetic OU Lattice DP, 2F Short/Long Antithetic LSMC,
  and Rolling Intrinsic + Spread Option Basket), plus cycling degradation modes (none_v1, deduct_from_pv,
  dispatch_hurdle_only) and retained-context includeGreeks=true parity,
- Authorized /physical/power-trades/battery/valuation-policy persistence, viewer 403, D238 replay/conflict/status,
  same-head no-op, optimistic concurrency 409, paged history, and explicit reversion to battery_supplied_plan_v1,
- /physical/power-trades/get, /trading/position, and /trading/blotter reflection of
  battery_extrinsic_present_value (Battery extrinsic PV),
- Shared Portfolio Risk (/portfolio/risk/catalog, /portfolio/risk) delivering Power Delta/Gamma,
  monthly Power Vega, Joint Vanna & Volga, and bit-for-bit RiskWorker replay parity.
"""

from __future__ import annotations

from collections.abc import Callable
from copy import deepcopy
from fractions import Fraction
from typing import Any
from uuid import uuid4

from preview_client import PreviewClient, initial_frame
from preview_fixture import trade_booking

TIMEOUT = 180


def run_standalone(
    url: str,
    query: Callable[[str], str],
    manifest: dict[str, Any],
    *,
    run_worker: Callable[[], object],
) -> None:
    """Run live HTTP + PostgreSQL + RiskWorker extrinsic battery storage checks."""
    del query  # Verified via HTTP API + RiskWorker parity; native SQL checks cover DB internals.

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

    # 1. Save synthetic 10 MW / 20 MWh throughput-capped battery facility + a thermal facility (for kind refusal).
    battery_facility_id = str(uuid4())
    battery_terms: dict[str, object] = {
        **fac_catalog["pins"],
        "kind": "battery",
        "facilityCode": "test_facility_a",
        "clockCode": "test_utc",
        "intervalMinutes": 60,
        "powerQuantityCode": "test_power_megawatt",
        "energyQuantityCode": "test_power_quantity",
        "fuelQuantityCode": None,
        "battery": {
            "maximumChargeMw": "10",
            "maximumDischargeMw": "10",
            "minimumStoredMwh": "0",
            "maximumStoredMwh": "20",
            "chargeEfficiency": "0.95",
            "dischargeEfficiency": "0.95",
            "meterBoundary": "grid_side_ac",
            "lossPolicy": "zero_auxiliary_and_self_discharge",
            "capacityPolicy": "fixed",
            "simultaneousPolicy": "prohibited",
            "chargingOrigin": "grid",
            "throughputPolicy": "grid_charge_plus_discharge",
            "maximumThroughputMwh": "40",
        },
        "thermal": None,
        "solar": None,
        "implementation": "structured_power_facility_v1",
    }
    battery_facility: dict[str, object] = {
        "id": battery_facility_id,
        "version": 1,
        "effectiveFrom": "2020-01-01T00:00:00Z",
        "effectiveTo": "2022-01-01T00:00:00Z",
        "terms": battery_terms,
    }
    fac_save = client.call(
        "physical/power-facilities/save",
        {
            "snapshotId": frame,
            "requestId": str(uuid4()),
            "expectedVersion": 0,
            "facility": battery_facility,
        },
        timeout=TIMEOUT,
    )
    assert fac_save["changed"] is True

    thermal_facility_id = str(uuid4())
    thermal_terms: dict[str, object] = deepcopy(battery_terms)
    thermal_terms.update(
        kind="thermal",
        fuelQuantityCode="test_gas_quantity",
        battery=None,
        thermal={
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
    )
    client.call(
        "physical/power-facilities/save",
        {
            "snapshotId": frame,
            "requestId": str(uuid4()),
            "expectedVersion": 0,
            "facility": {
                "id": thermal_facility_id,
                "version": 1,
                "effectiveFrom": "2020-01-01T00:00:00Z",
                "effectiveTo": "2022-01-01T00:00:00Z",
                "terms": thermal_terms,
            },
        },
        timeout=TIMEOUT,
    )

    # 2. Book floating 24h battery right (idle supplied baseline) and a thermal right as trader.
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
    battery_plan: dict[str, Any] = {
        "snapshotId": frame,
        "facilityId": battery_facility_id,
        "facilityVersion": 1,
        "grid": {"operatingDate": "2021-01-10", "firstInterval": 1},
        "batteryState": {
            "at": "2021-01-10T00:00:00Z",
            "storedMwh": "10",
            "cumulativeGridThroughputMwh": "0",
            "terminalMinimumMwh": "5",
            "terminalMaximumMwh": "15",
        },
        # Static supplied baseline idles across all 24h (operating PV = 0).
        "batteryDispatch": [
            {"chargeMw": "0", "dischargeMw": "0", "availablePowerFraction": "1"}
            for _ in range(24)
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
                "mode": "selected_contract_flat_v1",
                "quoteCode": power_quote["code"],
                "fixedPrice": None,
                "curveCode": "local_power_all_in",
                "contractId": jan_power_contract,
            },
            "chargingPrice": {
                "mode": "selected_contract_flat_v1",
                "quoteCode": power_quote["code"],
                "fixedPrice": None,
                "curveCode": "local_power_all_in",
                "contractId": jan_power_contract,
            },
            "fuelPrice": None,
            "fuelQuantityBasis": None,
            "accessQuoteCode": None,
            "accessPrice": None,
            "accessFeeBasis": None,
            "variablePrice": "0.5",
            "variableQuantityBasis": "grid_charge_plus_discharge",
            "startupQuoteCode": None,
            "startupPrice": None,
            "startupFeeBasis": None,
        },
    }
    right_quotes = [
        q
        for q in fac_catalog["quotes"]
        if q["quantityCode"] == right_qty["code"]
        and q["currencyCode"] == power_quote["currencyCode"]
    ]
    expected_access_fee = Fraction(0)
    if right_quotes:
        battery_plan["valuation"].update(
            accessQuoteCode=right_quotes[0]["code"],
            accessPrice="100",
            accessFeeBasis="preview_horizon_once_v1",
        )
        expected_access_fee = Fraction(-100) * Fraction(right_quotes[0]["multiplier"])

    book_req = {
        "operationId": str(uuid4()),
        "tradeId": None,
        "expectedRevision": 0,
        "bookId": book_id,
        **trade_booking(),
        "reason": "Synthetic 24h floating grid-scale battery storage right",
        "convention": trade_catalog["convention"],
        "plan": battery_plan,
    }
    booked = client.call("physical/power-trades/book", book_req, timeout=TIMEOUT)
    trade_id = booked["tradeId"]
    binding_id = booked["bindingId"]
    revision = booked["revision"]

    thermal_plan = {
        "snapshotId": frame,
        "facilityId": thermal_facility_id,
        "facilityVersion": 1,
        "grid": {"operatingDate": "2021-01-11", "firstInterval": 1},
        "batteryState": None,
        "batteryDispatch": [],
        "thermalState": {
            "at": "2021-01-11T00:00:00Z",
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
        "thermalDispatch": [
            {
                "commitment": "offline",
                "outputMw": "0",
                "availableMw": "100",
                "startupInstructionAt": None,
            }
            for _ in range(4)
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
            "variablePrice": None,
            "variableQuantityBasis": None,
            "startupQuoteCode": None,
            "startupPrice": None,
            "startupFeeBasis": None,
        },
    }
    thermal_booked = client.call(
        "physical/power-trades/book",
        {
            **book_req,
            "operationId": str(uuid4()),
            "reason": "Synthetic thermal right for battery kind refusal check",
            "plan": thermal_plan,
        },
        timeout=TIMEOUT,
    )
    thermal_trade_id = thermal_booked["tradeId"]

    # 3. Pre-policy baseline: no fabricated policy, 4 model descriptors exposed, supplied-plan measure.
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
        "booked battery right exposes 4 extrinsic model descriptors and retains supplied-plan baseline without fabricated policy",
        initial.get("valuationPolicy") is None
        and initial.get("extrinsicValuation") is None
        and initial.get("extrinsicRefusal") is None
        and len(initial["extrinsicModels"]) == 4
        and initial_pos["measure"] == "operating_contractual_present_value"
        and Fraction(initial_pos["presentValue"]) == expected_access_fee,
        (initial.get("valuationPolicy"), initial.get("extrinsicModels"), initial_pos),
    )

    # 4. Zero silent defaults: kind refusal on thermal trade, missing vol refusal, and throughputLevels=1 refusal on capped battery.
    deg_none: dict[str, object] = {"mode": "none_v1"}
    deg_deduct: dict[str, object] = {
        "mode": "linear_throughput_v1",
        "costPerMwh": "1.5",
        "basis": "grid_charge_plus_discharge",
        "valuationMode": "deduct_from_pv",
    }
    deg_hurdle: dict[str, object] = {
        "mode": "linear_throughput_v1",
        "costPerMwh": "1.5",
        "basis": "grid_charge_plus_discharge",
        "valuationMode": "dispatch_hurdle_only",
    }
    ou1f_params: dict[str, object] = {
        "meanReversionRate": "35",
        "socLevels": 11,
        "throughputLevels": 5,
        "degradation": deg_deduct,
    }
    lsmc2f_params: dict[str, object] = {
        "shortMeanReversionRate": "35",
        "longMeanReversionRate": "1.5",
        "shortFactorWeight": "0.8",
        "longFactorWeight": "0.2",
        "shortLongCorrelation": "0.15",
        "socLevels": 11,
        "throughputLevels": 5,
        "pathCount": 512,
        "seed": 42,
        "basisOrder": 2,
        "degradation": deg_deduct,
    }
    rolling_params: dict[str, object] = {
        "socLevels": 11,
        "throughputLevels": 5,
        "spreadOptionModel": "bachelier_normal_v1",
        "correlationDecayRatePerHour": "0.25",
        "basketPairingPolicy": "intraday_greedy_envelope_v1",
        "degradation": deg_deduct,
    }

    kind_err = client.call(
        "physical/power-trades/battery/extrinsic",
        {
            "context": workspace,
            "tradeId": thermal_trade_id,
            "model": "battery_1f_ou_lattice_dp_v1",
            "parameters": ou1f_params,
            "includeGreeks": False,
        },
        expected=422,
        timeout=TIMEOUT,
    )
    missing_vols = client.call(
        "physical/power-trades/battery/extrinsic",
        {
            "context": workspace,
            "tradeId": trade_id,
            "model": "battery_1f_ou_lattice_dp_v1",
            "parameters": ou1f_params,
            "includeGreeks": False,
        },
        expected=422,
        timeout=TIMEOUT,
    )
    check(
        "battery extrinsic refuses thermal trades and missing monthly curve volatility marks cleanly",
        kind_err["code"] == "battery_extrinsic_kind"
        and missing_vols["code"] == "battery_extrinsic_marks",
        (kind_err, missing_vols),
    )

    # 5. Record monthly curve volatility mark on local_power_all_in (editor).
    client.call("profile", {"profile": "editor"})
    rec_v = client.call(
        "volatility-marks/record",
        {
            "context": workspace,
            "operationId": str(uuid4()),
            "definitionRevisionId": manifest["revisionId"],
            "curve": "local_power_all_in",
            "reason": "Synthetic Jan 2021 volatility mark for battery extrinsic checks",
            "marks": [
                {"month": "2021-01", "expectedRevision": 0, "volatility": "0.85"}
            ],
        },
        timeout=TIMEOUT,
    )
    assert rec_v["marks"][0]["changed"] is True

    # Verify throughputLevels=1 is refused on a capped battery (grid_charge_plus_discharge).
    client.call("profile", {"profile": "trader"})
    bad_tp_params = deepcopy(ou1f_params)
    bad_tp_params["throughputLevels"] = 1
    bad_tp_err = client.call(
        "physical/power-trades/battery/extrinsic",
        {
            "context": workspace,
            "tradeId": trade_id,
            "model": "battery_1f_ou_lattice_dp_v1",
            "parameters": bad_tp_params,
            "includeGreeks": False,
        },
        expected=422,
        timeout=TIMEOUT,
    )
    check(
        "capped battery refuses throughputLevels=1 explicitly with battery_extrinsic_policy",
        bad_tp_err["code"] == "battery_extrinsic_policy",
        bad_tp_err,
    )

    # 6. Interactive evaluation across all 3 stochastic models + degradation mode comparison + retained-context Greeks!
    ou_eval = client.call(
        "physical/power-trades/battery/extrinsic",
        {
            "context": workspace,
            "tradeId": trade_id,
            "model": "battery_1f_ou_lattice_dp_v1",
            "parameters": ou1f_params,
            "includeGreeks": True,
        },
        timeout=TIMEOUT,
    )
    lsmc_eval = client.call(
        "physical/power-trades/battery/extrinsic",
        {
            "context": workspace,
            "tradeId": trade_id,
            "model": "battery_2f_lsmc_v1",
            "parameters": lsmc2f_params,
            "includeGreeks": True,
        },
        timeout=TIMEOUT,
    )
    roll_eval = client.call(
        "physical/power-trades/battery/extrinsic",
        {
            "context": workspace,
            "tradeId": trade_id,
            "model": "battery_rolling_intrinsic_spread_v1",
            "parameters": rolling_params,
            "includeGreeks": True,
        },
        timeout=TIMEOUT,
    )
    roll_none = client.call(
        "physical/power-trades/battery/extrinsic",
        {
            "context": workspace,
            "tradeId": trade_id,
            "model": "battery_rolling_intrinsic_spread_v1",
            "parameters": {**rolling_params, "degradation": deg_none},
            "includeGreeks": False,
        },
        timeout=TIMEOUT,
    )
    roll_hurdle = client.call(
        "physical/power-trades/battery/extrinsic",
        {
            "context": workspace,
            "tradeId": trade_id,
            "model": "battery_rolling_intrinsic_spread_v1",
            "parameters": {**rolling_params, "degradation": deg_hurdle},
            "includeGreeks": False,
        },
        timeout=TIMEOUT,
    )

    ou_total = Fraction(ou_eval["totalPresentValueExact"])
    lsmc_total = Fraction(lsmc_eval["totalPresentValueExact"])
    roll_total = Fraction(roll_eval["totalPresentValueExact"])
    check(
        "all 3 stochastic battery models produce positive extrinsic PV, 24 intervals, spread basket, degradation separation and interactive Greeks",
        ou_eval["measure"] == "battery_extrinsic_present_value"
        and len(ou_eval["expectedIntervals"]) == 24
        and len(lsmc_eval["expectedIntervals"]) == 24
        and len(roll_eval["expectedIntervals"]) == 24
        and len(roll_eval["spreadBasket"]) > 0
        and Fraction(ou_eval["extrinsicValueExact"]) > 0
        and Fraction(lsmc_eval["extrinsicValueExact"]) > 0
        and Fraction(roll_eval["extrinsicValueExact"]) > 0
        and Fraction(roll_none["totalPresentValueExact"]) > roll_total
        and Fraction(roll_hurdle["totalPresentValueExact"]) > roll_total
        and len(ou_eval["greeks"]["curves"]) == 1
        and len(roll_eval["greeks"]["monthlyVegas"]) == 1
        and Fraction(roll_eval["greeks"]["monthlyVegas"][0]["vega"]) > 0,
        (
            ou_eval["extrinsicValue"],
            lsmc_eval["extrinsicValue"],
            roll_eval["extrinsicValue"],
            roll_none["totalPresentValue"],
            roll_hurdle["totalPresentValue"],
            len(roll_eval["spreadBasket"]),
        ),
    )

    # Retained-context includeGreeks=true parity (Blotter detail panel flow).
    retained_ctx = {
        **workspace,
        "knowledgeMode": "retained",
        "contextId": roll_eval["context"]["contextId"],
    }
    roll_retained = client.call(
        "physical/power-trades/battery/extrinsic",
        {
            "context": retained_ctx,
            "tradeId": trade_id,
            "model": "battery_rolling_intrinsic_spread_v1",
            "parameters": rolling_params,
            "includeGreeks": True,
        },
        timeout=TIMEOUT,
    )
    check(
        "retained-context battery extrinsic evaluation with includeGreeks=true matches current context bit-for-bit",
        Fraction(roll_retained["totalPresentValueExact"]) == roll_total
        and roll_retained["greeks"] == roll_eval["greeks"],
        (roll_retained["totalPresentValue"], roll_eval["totalPresentValue"]),
    )

    # 7. Viewer 403, policy recording, D238 replay/conflict/status, same-head no-op, optimistic lock 409.
    client.call("profile", {"profile": "viewer"})
    viewer_err = client.call(
        "physical/power-trades/battery/valuation-policy",
        {
            "context": workspace,
            "operationId": str(uuid4()),
            "tradeId": trade_id,
            "expectedRevision": 0,
            "reason": "Viewer write must be refused",
            "model": "battery_rolling_intrinsic_spread_v1",
            "parameters": rolling_params,
        },
        expected=403,
        timeout=TIMEOUT,
    )
    check(
        "viewer profile is refused 403 on battery valuation-policy write",
        viewer_err is not None,
        viewer_err,
    )

    client.call("profile", {"profile": "trader"})
    op1 = str(uuid4())
    rec1_body = {
        "context": workspace,
        "operationId": op1,
        "tradeId": trade_id,
        "expectedRevision": 0,
        "reason": "Adopt Rolling Intrinsic spread basket for battery storage",
        "model": "battery_rolling_intrinsic_spread_v1",
        "parameters": rolling_params,
    }
    rec1 = client.call(
        "physical/power-trades/battery/valuation-policy", rec1_body, timeout=TIMEOUT
    )
    rec1_replay = client.call(
        "physical/power-trades/battery/valuation-policy", rec1_body, timeout=TIMEOUT
    )
    rec1_status = client.call(
        "physical/power-trades/battery/valuation-policy/status",
        {"operationId": op1},
        timeout=TIMEOUT,
    )
    conflict_body = deepcopy(rec1_body)
    conflict_body["reason"] = "Different reason reusing operationId"
    conflict_err = client.call(
        "physical/power-trades/battery/valuation-policy",
        conflict_body,
        expected=409,
        timeout=TIMEOUT,
    )
    stale_err = client.call(
        "physical/power-trades/battery/valuation-policy",
        {
            "context": workspace,
            "operationId": str(uuid4()),
            "tradeId": trade_id,
            "expectedRevision": 0,
            "reason": "Stale revision write",
            "model": "battery_1f_ou_lattice_dp_v1",
            "parameters": ou1f_params,
        },
        expected=409,
        timeout=TIMEOUT,
    )
    noop_res = client.call(
        "physical/power-trades/battery/valuation-policy",
        {**rec1_body, "operationId": str(uuid4())},
        timeout=TIMEOUT,
    )
    check(
        "battery valuation-policy D238 replay, status, conflict 409, stale 409 and same-head no-op verified",
        rec1["changed"] is True
        and rec1["revision"] == 1
        and rec1_replay == rec1
        and rec1_status == rec1
        and conflict_err["code"] == "battery_request_conflict"
        and stale_err["code"] == "battery_policy_stale"
        and noop_res["changed"] is False
        and noop_res["policyId"] == rec1["policyId"],
        (rec1, conflict_err, stale_err, noop_res),
    )

    # 8. /physical/power-trades/get, /trading/position, and /trading/blotter reflect battery_extrinsic_present_value identically.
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
        "/physical/power-trades/get, /trading/position and /trading/blotter reflect battery_extrinsic_present_value identically",
        after_get["valuationPolicy"]["revision"] == 1
        and after_get["valuationPolicy"]["model"]
        == "battery_rolling_intrinsic_spread_v1"
        and after_get["extrinsicValuation"] is not None
        and Fraction(after_get["extrinsicValuation"]["totalPresentValueExact"])
        == roll_total
        and pos_read["measure"] == "battery_extrinsic_present_value"
        and pos_read["measureLabel"] == "Battery extrinsic PV"
        and Fraction(pos_read["presentValue"]) == roll_total
        and blotter_row["measure"] == "battery_extrinsic_present_value"
        and blotter_row["measureLabel"] == "Battery extrinsic PV"
        and blotter_row["valuationModel"] == "battery_rolling_intrinsic_spread_v1"
        and blotter_row["valuationPolicyRevision"] == "1"
        and Fraction(blotter_row["presentValue"]) == roll_total,
        (after_get.get("valuationPolicy"), pos_read, blotter_row),
    )

    # 9. Record explicit direct_curve_marks_v1 binding on local_power_all_in, then verify Portfolio Risk + queued RiskWorker bit-for-bit parity!
    client.call("profile", {"profile": "approver"})
    owner = {
        "catalogId": manifest["catalogId"],
        "definitionRevisionId": manifest["revisionId"],
        "curveCode": "local_power_all_in",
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
                "reason": "Explicit direct curve volatility marks for battery storage",
            },
        },
        timeout=TIMEOUT,
    )
    assert b_rec["changed"] and b_rec["sourceMode"] == "direct_curve_marks_v1", b_rec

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
    check(
        "portfolio/risk/catalog discovers local_power_all_in curve_vol target and battery_extrinsic_present_value measure",
        power_cv is not None
        and any(b["month"] == "2021-01" for b in power_cv["buckets"])
        and any(
            m["measure"] == "battery_extrinsic_present_value"
            for m in risk_cat.get("measures", [])
        ),
        (cv_targets, risk_cat.get("measures")),
    )
    assert power_cv is not None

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
    power_jan_bucket = next(b for b in power_cv["buckets"] if b["month"] == "2021-01")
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
            }
        ],
        "volatilityBumps": [
            {
                "target": power_jan_bucket["target"],
                "basis": "absolute",
                "size": "0.01",
                "convention": risk_cat["volatilityBumpConventions"]["absolute"],
            }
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
                        "id": "bess_pwr_px",
                        "bump": {
                            "factor": power_factor["factor"],
                            "size": "0.5",
                            "convention": joint_caps["bumpConvention"],
                        },
                        "deltaTolerance": tol,
                        "gammaTolerance": tol,
                    },
                    {
                        "id": "bess_pwr_vol",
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
                        "id": "bess_vanna",
                        "firstAxis": "bess_pwr_px",
                        "secondAxis": "bess_pwr_vol",
                        "tolerance": tol,
                    }
                ],
            },
        },
    }
    report = client.call("portfolio/risk", sens_req, timeout=TIMEOUT)
    p_tot = report["factors"][0]["totals"][0]
    pv_tot = report["volatilityFactors"][0]["totals"][0]

    joint_report = client.call("portfolio/risk", joint_req, timeout=TIMEOUT)
    derivs = {(d["id"], d["formula"]): d for d in joint_report["joint"]["derivatives"]}
    volga_d = derivs.get(("bess_pwr_vol", "central_diagonal_second_difference_v1"))
    vanna_d = derivs.get(("bess_vanna", "central_mixed_second_difference_v1"))
    check(
        "portfolio/risk delivers Power Delta/Gamma, monthly Power Vega, and Joint Vanna & Volga on extrinsic battery",
        p_tot["measure"] == "battery_extrinsic_present_value"
        and p_tot["measureLabel"] == "Battery extrinsic PV"
        and Fraction(p_tot["values"]["base"]) == roll_total
        and Fraction(pv_tot["values"]["vega"]) > 0
        and volga_d is not None
        and volga_d["measure"] == "volga"
        and vanna_d is not None
        and vanna_d["measure"] == "vanna",
        (p_tot, pv_tot, sorted(derivs.keys())),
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
        "queued RiskWorker reproduces extrinsic battery factors, monthly vegas and Joint Vanna/Volga bit-for-bit",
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

    # 10. Switch to 1F OU Lattice DP (rev 2), 2F LSMC (rev 3), back to Rolling Intrinsic (rev 4), then revert to supplied plan (rev 5).
    client.call("profile", {"profile": "trader"})
    rec2 = client.call(
        "physical/power-trades/battery/valuation-policy",
        {
            "context": workspace,
            "operationId": str(uuid4()),
            "tradeId": trade_id,
            "expectedRevision": 1,
            "reason": "Switch battery valuation to 1F arithmetic OU lattice DP",
            "model": "battery_1f_ou_lattice_dp_v1",
            "parameters": ou1f_params,
        },
        timeout=TIMEOUT,
    )
    after_ou = client.call(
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
        "policy rev 2 switches battery PV immediately to 1F arithmetic OU lattice DP",
        rec2["revision"] == 2 and Fraction(after_ou["presentValue"]) == ou_total,
        (rec2, after_ou),
    )

    rec3 = client.call(
        "physical/power-trades/battery/valuation-policy",
        {
            "context": workspace,
            "operationId": str(uuid4()),
            "tradeId": trade_id,
            "expectedRevision": 2,
            "reason": "Switch battery valuation to 2F short/long LSMC",
            "model": "battery_2f_lsmc_v1",
            "parameters": lsmc2f_params,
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
        "policy rev 3 switches battery PV immediately to 2F short/long LSMC",
        rec3["revision"] == 3 and Fraction(after_lsmc["presentValue"]) == lsmc_total,
        (rec3, after_lsmc),
    )

    rec4 = client.call(
        "physical/power-trades/battery/valuation-policy",
        {
            "context": workspace,
            "operationId": str(uuid4()),
            "tradeId": trade_id,
            "expectedRevision": 3,
            "reason": "Revert A->B->C->A back to Rolling Intrinsic at same snapshot",
            "model": "battery_rolling_intrinsic_spread_v1",
            "parameters": rolling_params,
        },
        timeout=TIMEOUT,
    )
    check(
        "policy rev 4 allows A->B->C->A reversion back to Rolling Intrinsic at same snapshot",
        rec4["changed"] is True
        and rec4["revision"] == 4
        and rec4["policyId"] != rec1["policyId"],
        rec4,
    )

    rec5 = client.call(
        "physical/power-trades/battery/valuation-policy",
        {
            "context": workspace,
            "operationId": str(uuid4()),
            "tradeId": trade_id,
            "expectedRevision": 4,
            "reason": "Revert explicitly to booked supplied-plan valuation",
            "model": "battery_supplied_plan_v1",
            "parameters": None,
        },
        timeout=TIMEOUT,
    )
    hist = client.call(
        "physical/power-trades/battery/valuation-policy/history",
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
        "policy rev 5 reverts cleanly to battery_supplied_plan_v1 and history returns revisions [5, 4, 3, 2, 1]",
        rec5["revision"] == 5
        and [r["revision"] for r in hist["revisions"]] == [5, 4, 3, 2, 1]
        and after_revert_get.get("extrinsicValuation") is None
        and after_revert_pos["measure"] == "operating_contractual_present_value"
        and Fraction(after_revert_pos["presentValue"]) == expected_access_fee,
        (rec5, hist, after_revert_pos),
    )
    print("Battery extrinsic HTTP + RiskWorker checks passed.", flush=True)
