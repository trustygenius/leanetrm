"""End-to-end HTTP + PostgreSQL 19 + RiskWorker qualification for extrinsic commercial gas storage (D576).

Verifies:
- Multi-month commercial gas storage booking on local_gas (2021-01 to 2021-03),
- Strict refusal (422 gas_storage_extrinsic_marks) when curve volatility marks are absent,
- Interactive /gas-storage/extrinsic evaluation (with Greeks & monthly vega ladder) across all
  three stochastic models (1F Trinomial DP, 2F Schwartz-Smith LSMC, Rolling Intrinsic + CSO
  under both Kirk exponential-decay and Bachelier explicit-matrix configurations),
- Authorized /gas-storage/valuation-policy persistence, viewer 403, D238 replay/conflict/status,
  optimistic concurrency 409, paged history, and explicit reversion to gas_storage_plan_v1,
- Blotter (/trading/blotter, /trading/position) and /gas-storage/get reflection of
  gas_storage_extrinsic_present_value (Storage extrinsic PV),
- Shared Portfolio Risk (/portfolio/risk/catalog, /portfolio/risk) delivering curve Delta/Gamma,
  whole-curve and monthly-bucket Vegas, Joint Vanna & Volga, and bit-for-bit RiskWorker replay
  parity with pinned curveVolSurfaceBindings.
"""

from __future__ import annotations

import json
from collections.abc import Callable
from copy import deepcopy
from fractions import Fraction
from typing import Any
from uuid import uuid4

from preview_client import PreviewClient, initial_frame
from preview_fixture import trade_booking
from storage_facility_fixture import commercial_storage_profile

TIMEOUT = 180


def run_standalone(
    url: str,
    query: Callable[[str], str],
    manifest: dict[str, Any],
    *,
    run_worker: Callable[[], object],
) -> None:
    """Run live HTTP + PostgreSQL + RiskWorker extrinsic commercial gas storage checks."""

    def check(name: str, condition: bool, actual: object = None) -> None:
        assert condition, f"{name}: {actual}"
        print("PASS " + name, flush=True)

    client = PreviewClient(url)
    client.bootstrap()
    client.call("profile", {"profile": "trader"})
    client.call("market/current", {})

    frame = initial_frame(client.call("workspace"), "2020-12-15")["id"]
    context = {
        "snapshotId": frame,
        "convention": "gas_storage_trade_v1",
        "knowledgeMode": "current",
        "contextId": None,
    }
    workspace = {
        "snapshotId": frame,
        "convention": "trading_workspace_v1",
        "knowledgeMode": "current",
    }
    book_id = "d1000000-0000-0000-0000-000000000001"
    profile_id = commercial_storage_profile(query, manifest)

    def band(lower: str, upper: str, inj: str, wdr: str) -> dict[str, str]:
        return {
            "lower": lower,
            "upper": upper,
            "maximumDailyInjection": inj,
            "maximumDailyWithdrawal": wdr,
        }

    terms = {
        "facilityProfileId": profile_id,
        "definitionRevisionId": manifest["revisionId"],
        "referenceCatalogId": manifest["referenceCatalogId"],
        "referenceRevisionId": manifest["referenceRevisionId"],
        "quantity": "test_gas_quantity",
        "injectionCurve": "local_gas",
        "withdrawalCurve": "local_gas",
        "minimumInventory": "0",
        "maximumInventory": "100000",
        "ratchets": [
            band("0", "30000", "2000", "500"),
            band("30000", "70000", "1500", "1000"),
            band("70000", "100000", "1000", "1500"),
        ],
        "injectionFuel": "0.01",
        "withdrawalFuel": "0",
        "ratchetBasis": "gas_day_opening_inventory_band_v1",
        "flowPolicy": "single_direction_per_gas_day_v1",
        "fuelBasis": "in_kind_fuel_at_storage_point_v1",
        "openingInventory": "50000",
        "terminalMinimum": "50000",
        "terminalMaximum": "50000",
        "injectionCharge": "0.01",
        "withdrawalCharge": "0.01",
        "monthlyCapacityCharge": "0.005",
        "termFrom": "2021-01-01",
        "termTo": "2021-04-01",
        "clock": "test_utc",
        "dayStartMinute": 0,
        "paymentRule": {
            "frequency": "monthly",
            "rule": "days_after_period_end",
            "days": 20,
            "dayOfMonth": None,
            "dayBasis": "calendar_days",
            "shortMonth": None,
            "adjustment": "unadjusted",
            "calendar": None,
            "implementation": "monthly_payment_date_rules_v1",
        },
    }
    book_cmd = {
        "context": context,
        "operationId": str(uuid4()),
        "bookId": book_id,
        **trade_booking(),
        "reason": "Synthetic 3-month extrinsic gas storage contract",
        "terms": terms,
    }
    booked = client.call("gas-storage/book", book_cmd, timeout=TIMEOUT)
    trade_id = booked["tradeId"]
    instrument_id = booked["instrumentId"]
    selected = {"context": context, "tradeId": trade_id}

    # 1. Pre-policy baseline: no fabricated policy, 4 model descriptors exposed, plan measure retained.
    initial = client.call("gas-storage/get", selected, timeout=TIMEOUT)
    check(
        "booked gas storage exposes 4 extrinsic model descriptors and keeps plan-mode baseline without fabricated policy",
        initial["valuationPolicy"] is None
        and initial["extrinsicValuation"] is None
        and len(initial["extrinsicModels"]) == 4
        and initial["position"]["measure"] == "gas_storage_plan_present_value"
        and initial["position"]["unavailableReason"] == "gas_storage_plan",
        initial["position"],
    )

    # 2. Zero silent default: /gas-storage/extrinsic refuses cleanly before curve volatility marks exist.
    dp_params = {"inventoryStep": "495", "meanReversionRate": "2.5"}
    missing_marks = client.call(
        "gas-storage/extrinsic",
        {
            "context": context,
            "tradeId": trade_id,
            "model": "gas_storage_1f_trinomial_dp_v1",
            "parameters": dp_params,
            "includeGreeks": False,
        },
        expected=422,
        timeout=TIMEOUT,
    )
    check(
        "extrinsic evaluation refuses cleanly with gas_storage_extrinsic_marks when curve volatility marks are absent",
        missing_marks["code"] == "gas_storage_extrinsic_marks",
        missing_marks,
    )

    # 3. Record monthly curve volatility marks on local_gas for 2021-01, 2021-02 and 2021-03 (editor profile).
    client.call("profile", {"profile": "editor"})
    vol_rec = client.call(
        "volatility-marks/record",
        {
            "context": context,
            "operationId": str(uuid4()),
            "definitionRevisionId": manifest["revisionId"],
            "curve": "local_gas",
            "reason": "Synthetic Q1 2021 gas curve volatilities for extrinsic storage",
            "marks": [
                {"month": "2021-01", "expectedRevision": 0, "volatility": "0.48"},
                {"month": "2021-02", "expectedRevision": 0, "volatility": "0.45"},
                {"month": "2021-03", "expectedRevision": 0, "volatility": "0.42"},
            ],
        },
        timeout=TIMEOUT,
    )
    check(
        "editor records monthly curve volatility marks for local_gas (2021-01, 2021-02, 2021-03)",
        len(vol_rec["marks"]) == 3 and all(m["changed"] for m in vol_rec["marks"]),
        vol_rec,
    )
    client.call("profile", {"profile": "trader"})

    # 4. Evaluate ALL THREE stochastic models via /gas-storage/extrinsic (including Greeks & monthly vega ladder).
    dp_eval = client.call(
        "gas-storage/extrinsic",
        {
            "context": context,
            "tradeId": trade_id,
            "model": "gas_storage_1f_trinomial_dp_v1",
            "parameters": dp_params,
            "includeGreeks": True,
        },
        timeout=TIMEOUT,
    )
    dp_total = Fraction(dp_eval["totalPresentValueExact"])
    dp_intr = Fraction(dp_eval["intrinsicPresentValueExact"])
    dp_ext = Fraction(dp_eval["extrinsicValueExact"])
    dp_par_vega = Fraction(dp_eval["greeks"]["parallelVegas"][0]["vega"])
    dp_month_vegas = [Fraction(v["vega"]) for v in dp_eval["greeks"]["monthlyVegas"]]
    check(
        "1F trinomial DP returns exact decomposition, 90 expected days, curve Delta/Gamma, and Euler-additive monthly bucket vega ladder",
        dp_ext > 0
        and dp_total == dp_intr + dp_ext
        and len(dp_eval["expectedDays"]) == 90
        and dp_eval["volatilitySources"][0]["sourceMode"] == "direct_curve_marks_v1"
        and len(dp_eval["greeks"]["curves"]) == 1
        and dp_par_vega > 0
        and len(dp_month_vegas) == 3
        and all(v != 0 for v in dp_month_vegas)
        and abs(sum(dp_month_vegas) - dp_par_vega) <= dp_par_vega * Fraction(1, 20),
        {
            "total": str(dp_total),
            "intr": str(dp_intr),
            "ext": str(dp_ext),
            "parVega": str(dp_par_vega),
            "monthVegas": [str(v) for v in dp_month_vegas],
        },
    )

    lsmc_params = {
        "inventoryStep": "495",
        "meanReversionRate": "6.0",
        "shortFactorWeight": "0.7",
        "longFactorWeight": "0.3",
        "shortLongCorrelation": "0.35",
        "pathCount": 1024,
        "seed": 42,
        "basisOrder": 2,
    }
    lsmc_1 = client.call(
        "gas-storage/extrinsic",
        {
            "context": context,
            "tradeId": trade_id,
            "model": "gas_storage_2f_lsmc_v1",
            "parameters": lsmc_params,
            "includeGreeks": False,
        },
        timeout=TIMEOUT,
    )
    lsmc_2 = client.call(
        "gas-storage/extrinsic",
        {
            "context": context,
            "tradeId": trade_id,
            "model": "gas_storage_2f_lsmc_v1",
            "parameters": lsmc_params,
            "includeGreeks": False,
        },
        timeout=TIMEOUT,
    )
    check(
        "2F Schwartz-Smith LSMC evaluates strictly positive extrinsic value and is bit-identical across repeats",
        Fraction(lsmc_1["extrinsicValueExact"]) > 0
        and lsmc_1["totalPresentValueExact"] == lsmc_2["totalPresentValueExact"]
        and lsmc_1["work"]["paths"] == 1024,
        (lsmc_1["totalPresentValue"], lsmc_1["extrinsicValue"], lsmc_1["work"]),
    )

    cso_kirk_params = {
        "inventoryStep": "495",
        "spreadOptionModel": "kirk_lognormal_v1",
        "correlationPolicy": "exponential_decay_v1",
        "correlationDecayRate": "1.5",
        "pairCorrelations": None,
        "basketPairingPolicy": "monthly_greedy_capacity_v1",
    }
    cso_kirk = client.call(
        "gas-storage/extrinsic",
        {
            "context": context,
            "tradeId": trade_id,
            "model": "gas_storage_rolling_intrinsic_cso_v1",
            "parameters": cso_kirk_params,
            "includeGreeks": True,
        },
        timeout=TIMEOUT,
    )
    cso_bach_params = {
        "inventoryStep": "495",
        "spreadOptionModel": "bachelier_normal_v1",
        "correlationPolicy": "explicit_matrix_v1",
        "correlationDecayRate": None,
        "pairCorrelations": [
            {
                "firstMonth": "2021-01",
                "secondMonth": "2021-02",
                "correlation": "0.75",
            },
            {
                "firstMonth": "2021-01",
                "secondMonth": "2021-03",
                "correlation": "0.55",
            },
            {
                "firstMonth": "2021-02",
                "secondMonth": "2021-03",
                "correlation": "0.75",
            },
        ],
        "basketPairingPolicy": "monthly_greedy_capacity_v1",
    }
    cso_bach = client.call(
        "gas-storage/extrinsic",
        {
            "context": context,
            "tradeId": trade_id,
            "model": "gas_storage_rolling_intrinsic_cso_v1",
            "parameters": cso_bach_params,
            "includeGreeks": False,
        },
        timeout=TIMEOUT,
    )
    bad_cso_matrix = client.call(
        "gas-storage/extrinsic",
        {
            "context": context,
            "tradeId": trade_id,
            "model": "gas_storage_rolling_intrinsic_cso_v1",
            "parameters": {**cso_bach_params, "pairCorrelations": []},
            "includeGreeks": False,
        },
        expected=422,
        timeout=TIMEOUT,
    )
    check(
        "Rolling Intrinsic + CSO evaluates Kirk decay and Bachelier explicit matrix baskets and refuses incomplete matrices",
        Fraction(cso_kirk["extrinsicValueExact"]) > 0
        and len(cso_kirk["csoBasket"]) >= 1
        and Fraction(cso_bach["extrinsicValueExact"]) > 0
        and len(cso_bach["csoBasket"]) >= 1
        and bad_cso_matrix["code"] == "gas_storage_extrinsic_correlation",
        (cso_kirk["csoBasket"], cso_bach["extrinsicValue"], bad_cso_matrix),
    )

    # 5. Record valuation policy rev 1 (1F Trinomial DP): viewer 403, D238 replay/conflict/status, stale 409.
    pol_op = str(uuid4())
    pol_cmd = {
        "context": context,
        "operationId": pol_op,
        "tradeId": trade_id,
        "expectedRevision": 0,
        "reason": "Adopt 1F trinomial DP valuation for Q1 storage",
        "model": "gas_storage_1f_trinomial_dp_v1",
        "parameters": dp_params,
    }
    client.call("profile", {"profile": "viewer"})
    client.call("gas-storage/valuation-policy", pol_cmd, expected=403, timeout=TIMEOUT)
    client.call("profile", {"profile": "trader"})

    rec1 = client.call("gas-storage/valuation-policy", pol_cmd, timeout=TIMEOUT)
    rec1_replay = client.call("gas-storage/valuation-policy", pol_cmd, timeout=TIMEOUT)
    rec1_status = client.call(
        "gas-storage/valuation-policy/status", {"operationId": pol_op}, timeout=TIMEOUT
    )
    pol_conflict = deepcopy(pol_cmd)
    pol_conflict["reason"] = "Different reason same op"
    client.call(
        "gas-storage/valuation-policy", pol_conflict, expected=409, timeout=TIMEOUT
    )
    pol_stale = {
        **pol_cmd,
        "operationId": str(uuid4()),
        "model": "gas_storage_2f_lsmc_v1",
        "parameters": lsmc_params,
    }
    client.call(
        "gas-storage/valuation-policy", pol_stale, expected=409, timeout=TIMEOUT
    )
    check(
        "POST /gas-storage/valuation-policy records rev 1 with viewer 403, D238 replay/status/conflict, and stale 409",
        rec1["changed"] is True
        and rec1["revision"] == 1
        and rec1["model"] == "gas_storage_1f_trinomial_dp_v1"
        and rec1_replay == rec1
        and rec1_status == rec1,
        (rec1, rec1_replay, rec1_status),
    )

    # 6. /gas-storage/get, /trading/position, and /trading/blotter reflect gas_storage_extrinsic_present_value!
    after_get = client.call("gas-storage/get", selected, timeout=TIMEOUT)
    pos_read = client.call(
        "trading/position",
        {
            "context": workspace,
            "tradeId": trade_id,
            "bindingId": instrument_id,
            "revision": 1,
            "instrumentType": "gas_storage",
        },
        timeout=TIMEOUT,
    )["holding"]
    blotter_res = client.call(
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
    blotter_row = next(h for h in blotter_res["holdings"] if h["tradeId"] == trade_id)
    retained_dp = client.call(
        "gas-storage/extrinsic",
        {
            "context": {
                "snapshotId": frame,
                "convention": "gas_storage_trade_v1",
                "knowledgeMode": "retained",
                "contextId": blotter_res["context"]["contextId"],
            },
            "tradeId": trade_id,
            "model": "gas_storage_1f_trinomial_dp_v1",
            "parameters": dp_params,
            "includeGreeks": True,
        },
        timeout=TIMEOUT,
    )
    check(
        "/gas-storage/get, /trading/position, /trading/blotter, and retained-context /gas-storage/extrinsic with Greeks match interactive DP PV",
        after_get["valuationPolicy"]["revision"] == 1
        and after_get["extrinsicValuation"] is not None
        and after_get["position"]["measure"] == "gas_storage_extrinsic_present_value"
        and after_get["position"]["measureLabel"] == "Storage extrinsic PV"
        and Fraction(after_get["position"]["presentValue"]) == dp_total
        and pos_read["measure"] == "gas_storage_extrinsic_present_value"
        and Fraction(pos_read["presentValue"]) == dp_total
        and blotter_row["measure"] == "gas_storage_extrinsic_present_value"
        and Fraction(blotter_row["presentValue"]) == dp_total
        and Fraction(retained_dp["totalPresentValueExact"]) == dp_total
        and retained_dp["greeks"] == dp_eval["greeks"],
        (after_get["position"], pos_read, blotter_row, retained_dp.get("greeks")),
    )

    # 7. Record explicit direct_curve_marks_v1 binding on local_gas, then run Portfolio Risk + Joint Vanna/Volga + RiskWorker!
    client.call("profile", {"profile": "approver"})
    gas_owner = {
        "catalogId": manifest["catalogId"],
        "definitionRevisionId": manifest["revisionId"],
        "curveCode": "local_gas",
    }
    b_setup = client.call(
        "curve-vol-surface-bindings/setup",
        {"snapshotId": frame, "owners": [gas_owner]},
        timeout=TIMEOUT,
    )
    b_rec = client.call(
        "curve-vol-surface-bindings/record",
        {
            "context": b_setup["context"],
            "asOf": b_setup["asOf"],
            "command": {
                "requestId": str(uuid4()),
                "owner": gas_owner,
                "expectedRevision": 0,
                "sourceMode": "direct_curve_marks_v1",
                "product": None,
                "coordinateRule": None,
                "sliceMatchingRule": None,
                "effectiveAt": None,
                "reason": "Explicit direct curve volatility marks for local_gas storage",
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
    catalog = client.call("portfolio/risk/catalog", risk_scope, timeout=TIMEOUT)
    cv_targets = {t["curveCode"]: t for t in catalog.get("curveVolTargets", [])}
    gas_cv = cv_targets.get("local_gas")
    check(
        "portfolio/risk/catalog discovers local_gas curve_vol target with 2021-01, 2021-02 and 2021-03 monthly buckets",
        gas_cv is not None
        and {b["month"] for b in gas_cv["buckets"]} == {"2021-01", "2021-02", "2021-03"}
        and len(catalog["factors"]) >= 1,
        (gas_cv, catalog["factors"]),
    )
    assert gas_cv is not None

    retained_ctx = {
        **workspace,
        "knowledgeMode": "retained",
        "contextId": catalog["context"]["contextId"],
    }
    feb_factor = next(
        f for f in catalog["factors"] if f["deliveryFrom"] == "2021-02-01"
    )
    jan_bucket = next(b for b in gas_cv["buckets"] if b["month"] == "2021-01")
    feb_bucket = next(b for b in gas_cv["buckets"] if b["month"] == "2021-02")
    mar_bucket = next(b for b in gas_cv["buckets"] if b["month"] == "2021-03")
    joint_caps = catalog["joint"]
    tol = {"absolute": "100", "relative": "0.5"}

    base_risk_req = {
        "context": retained_ctx,
        "bookIds": [book_id],
        "portfolioIds": [],
        "tradeIds": [trade_id],
        "detail": "holdings",
        "convention": catalog["convention"],
        "numericalPolicy": catalog["numericalPolicy"],
        "pricingPolicy": catalog["pricingPolicy"],
        "stress": [],
    }
    sens_req = {
        **base_risk_req,
        "bumps": [
            {
                "factor": feb_factor["factor"],
                "size": "0.05",
                "convention": catalog["bumpConvention"],
            }
        ],
        "volatilityBumps": [
            {
                "target": gas_cv["target"],
                "basis": "absolute",
                "size": "0.01",
                "convention": catalog["volatilityBumpConventions"]["absolute"],
            },
            {
                "target": jan_bucket["target"],
                "basis": "absolute",
                "size": "0.01",
                "convention": catalog["volatilityBumpConventions"]["absolute"],
            },
            {
                "target": feb_bucket["target"],
                "basis": "absolute",
                "size": "0.01",
                "convention": catalog["volatilityBumpConventions"]["absolute"],
            },
            {
                "target": mar_bucket["target"],
                "basis": "absolute",
                "size": "0.01",
                "convention": catalog["volatilityBumpConventions"]["absolute"],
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
                        "id": "gas_feb_px",
                        "bump": {
                            "factor": feb_factor["factor"],
                            "size": "0.05",
                            "convention": joint_caps["bumpConvention"],
                        },
                        "deltaTolerance": tol,
                        "gammaTolerance": tol,
                    },
                    {
                        "id": "gas_feb_vol",
                        "volatilityBump": {
                            "target": feb_bucket["target"],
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
                        "id": "gas_feb_vanna",
                        "firstAxis": "gas_feb_px",
                        "secondAxis": "gas_feb_vol",
                        "tolerance": tol,
                    }
                ],
            },
        },
    }
    report = client.call("portfolio/risk", sens_req, timeout=TIMEOUT)
    vf = report["volatilityFactors"]
    v_all = Fraction(vf[0]["totals"][0]["values"]["vega"])
    v_jan = Fraction(vf[1]["totals"][0]["values"]["vega"])
    v_feb = Fraction(vf[2]["totals"][0]["values"]["vega"])
    v_mar = Fraction(vf[3]["totals"][0]["values"]["vega"])
    factor_total = report["factors"][0]["totals"][0]

    joint_report = client.call("portfolio/risk", joint_req, timeout=TIMEOUT)
    derivs = {(d["id"], d["formula"]): d for d in joint_report["joint"]["derivatives"]}
    volga_d = derivs.get(("gas_feb_vol", "central_diagonal_second_difference_v1"))
    vanna_d = derivs.get(("gas_feb_vanna", "central_mixed_second_difference_v1"))
    check(
        "portfolio/risk computes curve Delta/Gamma, Euler-additive monthly-bucket Vegas, and Joint Vanna & Volga on extrinsic storage",
        factor_total["measure"] == "gas_storage_extrinsic_present_value"
        and factor_total["measureLabel"] == "Storage extrinsic PV"
        and Fraction(factor_total["values"]["base"]) == dp_total
        and v_all > 0
        and v_jan != 0
        and v_feb != 0
        and v_mar != 0
        and abs((v_jan + v_feb + v_mar) - v_all) <= v_all * Fraction(1, 20)
        and volga_d is not None
        and volga_d["measure"] == "volga"
        and volga_d["measureLabel"] == "Volga"
        and vanna_d is not None
        and vanna_d["measure"] == "vanna"
        and vanna_d["measureLabel"] == "Vanna",
        {
            "factorTotal": factor_total,
            "vegas": (str(v_all), str(v_jan), str(v_feb), str(v_mar)),
            "derivKeys": sorted(derivs.keys()),
        },
    )

    # Submit queued sensitivity & joint risk jobs and verify bit-for-bit RiskWorker replay parity + curveVolSurfaceBindings pin!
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
    pinned_frame = json.loads(
        query(f"SELECT frame::text FROM risk.jobs WHERE id='{sens_job['id']}';")
    )
    joint_done_data = {
        k: v for k, v in joint_done["result"]["joint"].items() if k != "partitions"
    }
    joint_live_data = {
        k: v for k, v in joint_report["joint"].items() if k != "partitions"
    }
    check(
        "queued RiskWorker reproduces extrinsic storage factors, monthly vegas, and Joint Vanna/Volga bit-for-bit with pinned curveVolSurfaceBindings",
        sens_done["state"] == "completed"
        and sens_done["result"]["factors"] == report["factors"]
        and sens_done["result"]["volatilityFactors"] == report["volatilityFactors"]
        and joint_done["state"] == "completed"
        and joint_done_data == joint_live_data
        and any(
            pin["curveCode"] == "local_gas" and pin["bindingId"] == b_rec["id"]
            for pin in pinned_frame.get("curveVolSurfaceBindings", [])
        ),
        (
            sens_done.get("state"),
            sens_done.get("error"),
            joint_done.get("state"),
            joint_done.get("error"),
            pinned_frame.get("curveVolSurfaceBindings"),
        ),
    )

    # 8. Switch to CSO (rev 2), revert A->B->A back to 1F DP at same snapshot (rev 3), then revert to plan (rev 4)!
    client.call("profile", {"profile": "trader"})
    rec2 = client.call(
        "gas-storage/valuation-policy",
        {
            "context": context,
            "operationId": str(uuid4()),
            "tradeId": trade_id,
            "expectedRevision": 1,
            "reason": "Switch storage valuation to Rolling Intrinsic + CSO",
            "model": "gas_storage_rolling_intrinsic_cso_v1",
            "parameters": cso_kirk_params,
        },
        timeout=TIMEOUT,
    )
    after_cso = client.call("gas-storage/get", selected, timeout=TIMEOUT)
    check(
        "policy rev 2 switches contract PV immediately to Rolling Intrinsic + CSO",
        rec2["revision"] == 2
        and Fraction(after_cso["position"]["presentValue"])
        == Fraction(cso_kirk["totalPresentValueExact"]),
        (rec2, after_cso["position"]),
    )

    rec3 = client.call(
        "gas-storage/valuation-policy",
        {
            "context": context,
            "operationId": str(uuid4()),
            "tradeId": trade_id,
            "expectedRevision": 2,
            "reason": "Revert A->B->A back to 1F Trinomial DP at same snapshot",
            "model": "gas_storage_1f_trinomial_dp_v1",
            "parameters": dp_params,
        },
        timeout=TIMEOUT,
    )
    check(
        "policy rev 3 allows A->B->A reversion back to 1F Trinomial DP at same snapshot",
        rec3["changed"] is True
        and rec3["revision"] == 3
        and rec3["policyId"] != rec1["policyId"],
        rec3,
    )

    rec4 = client.call(
        "gas-storage/valuation-policy",
        {
            "context": context,
            "operationId": str(uuid4()),
            "tradeId": trade_id,
            "expectedRevision": 3,
            "reason": "Revert explicitly to deterministic plan valuation",
            "model": "gas_storage_plan_v1",
            "parameters": None,
        },
        timeout=TIMEOUT,
    )
    hist = client.call(
        "gas-storage/valuation-policy/history",
        {"context": context, "tradeId": trade_id, "offset": 0, "limit": 10},
        timeout=TIMEOUT,
    )
    after_revert = client.call("gas-storage/get", selected, timeout=TIMEOUT)
    check(
        "policy rev 4 reverts cleanly to gas_storage_plan_v1 and history returns revisions [4, 3, 2, 1]",
        rec4["revision"] == 4
        and [r["revision"] for r in hist["revisions"]] == [4, 3, 2, 1]
        and after_revert["position"]["measure"] == "gas_storage_plan_present_value"
        and after_revert["position"]["unavailableReason"] == "gas_storage_plan"
        and after_revert["extrinsicValuation"] is None,
        (rec4, hist, after_revert["position"]),
    )
    print("Gas storage extrinsic HTTP + RiskWorker checks passed.", flush=True)
