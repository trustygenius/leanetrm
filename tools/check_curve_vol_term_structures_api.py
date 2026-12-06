"""End-to-end HTTP + risk-worker checks for D512 Increment 8A (D537).

Covers /api/curve-vol-shock-defaults/* and /api/curve-vol-surface-bindings/* governance
(ReadMarketData without ReadTrades, SealMarketDefinitions writes, D238 replay/conflict,
D375 effective dates), Risk catalog joint volatility conventions, interactive Joint
Derivatives (Price x Volatility -> Vanna, Volatility 2nd diff -> Volga), Joint Named
Scenarios with surfaceVolatility shifts, and queued worker replay parity.
"""

from __future__ import annotations

from collections.abc import Callable, Mapping
from copy import deepcopy
from decimal import Decimal
from typing import TYPE_CHECKING
from uuid import uuid4

if TYPE_CHECKING:
    from preview_client import PreviewClient

TIMEOUT = 300


def run_checks(
    *,
    viewer: PreviewClient,
    editor: PreviewClient,
    approver: PreviewClient,
    risk: PreviewClient,
    refresh_risk_client: Callable[
        [], tuple[PreviewClient, dict[str, str], dict[str, object]]
    ],
    run_worker: Callable[[], object],
    manifest: Mapping[str, str],
    product_on: Mapping[str, str],
    book_on: str,
    surface_policy: Mapping[str, object],
    val_frame: Mapping[str, str],
    v_frame: Mapping[str, str],
    e_frame: Mapping[str, str],
    a_frame: Mapping[str, str],
) -> None:
    """Verify curve-vol governance, ATM bindings, Joint Vanna/Volga, and worker replay over HTTP."""

    def check(name: str, condition: bool, actual: object = None) -> None:
        assert condition, f"{name}: {actual}"
        print("PASS " + name, flush=True)

    catalog = manifest["catalogId"]
    def_rev = manifest["revisionId"]
    ng_owner = {
        "catalogId": catalog,
        "definitionRevisionId": def_rev,
        "curveCode": "nymex_ng",
    }

    # 1. Curve volatility shock defaults HTTP governance (/api/curve-vol-shock-defaults/*).
    v_cv_setup = viewer.call(
        "curve-vol-shock-defaults/setup", {"snapshotId": v_frame["id"], "owners": []}
    )
    ng_state0 = next(
        (s for s in v_cv_setup["states"] if s["owner"]["curveCode"] == "nymex_ng"), None
    )
    check(
        "viewer without ReadTrades reads curve-vol-shock-defaults auto-discovered curves with canEdit=false",
        v_cv_setup["canEdit"] is False
        and ng_state0 is not None
        and ng_state0["status"] == "missing"
        and ng_state0["headRevision"] == 0,
        (v_cv_setup["canEdit"], ng_state0),
    )

    e_cv_setup = approver.call(
        "curve-vol-shock-defaults/setup",
        {"snapshotId": a_frame["id"], "owners": [ng_owner]},
    )
    e_cv_denied = approver.call(
        "curve-vol-shock-defaults/record",
        {
            "context": e_cv_setup["context"],
            "asOf": e_cv_setup["asOf"],
            "command": {
                "requestId": str(uuid4()),
                "owner": ng_owner,
                "expectedRevision": 0,
                "default": {"basis": "absolute", "amount": "0.01"},
                "effectiveAt": None,
                "reason": "Editor attempt",
            },
        },
        expected=403,
    )
    check(
        "approver without WriteMarketDefinitions is denied curve-vol-shock-defaults/record (403)",
        e_cv_setup["canEdit"] is False
        and e_cv_denied["code"] == "curve_vol_shock_default_denied",
        (e_cv_setup["canEdit"], e_cv_denied),
    )

    a_cv_setup = editor.call(
        "curve-vol-shock-defaults/setup",
        {"snapshotId": e_frame["id"], "owners": [ng_owner]},
    )
    req_d1 = str(uuid4())
    cmd_d1 = {
        "requestId": req_d1,
        "owner": ng_owner,
        "expectedRevision": 0,
        "default": {"basis": "absolute", "amount": "0.01"},
        "effectiveAt": None,
        "reason": "Initial NYMEX NG curve volatility shock default",
    }
    d1 = editor.call(
        "curve-vol-shock-defaults/record",
        {
            "context": a_cv_setup["context"],
            "asOf": a_cv_setup["asOf"],
            "command": cmd_d1,
        },
    )
    d1_replay = editor.call(
        "curve-vol-shock-defaults/record",
        {
            "context": a_cv_setup["context"],
            "asOf": a_cv_setup["asOf"],
            "command": cmd_d1,
        },
    )
    d1_conflict = editor.call(
        "curve-vol-shock-defaults/record",
        {
            "context": a_cv_setup["context"],
            "asOf": a_cv_setup["asOf"],
            "command": {**cmd_d1, "reason": "Different reason"},
        },
        expected=409,
    )
    d1_status = editor.call("curve-vol-shock-defaults/status", {"requestId": req_d1})
    d_missing_status = editor.call(
        "curve-vol-shock-defaults/status", {"requestId": str(uuid4())}
    )
    a_cv_after = editor.call(
        "curve-vol-shock-defaults/setup",
        {"snapshotId": e_frame["id"], "owners": [ng_owner]},
    )
    d2 = editor.call(
        "curve-vol-shock-defaults/record",
        {
            "context": a_cv_after["context"],
            "asOf": a_cv_after["asOf"],
            "command": {
                "requestId": str(uuid4()),
                "owner": ng_owner,
                "expectedRevision": 1,
                "default": {"basis": "relative", "amount": "0.05"},
                "effectiveAt": val_frame["at"],
                "reason": "Dated relative volatility shock default for NYMEX NG",
            },
        },
    )
    a_cv_after2 = editor.call(
        "curve-vol-shock-defaults/setup",
        {"snapshotId": e_frame["id"], "owners": [ng_owner]},
    )
    cv_hist = editor.call(
        "curve-vol-shock-defaults/history",
        {
            "context": a_cv_after2["context"],
            "asOf": a_cv_after2["asOf"],
            "owner": ng_owner,
            "offset": 0,
            "limit": 25,
        },
    )
    check(
        "curve editor records dated curve-vol shock defaults with D238 replay, 409 conflict, status, and history",
        a_cv_setup["canEdit"] is True
        and d1["revision"] == 1
        and d1["changed"] is True
        and d1_replay == d1
        and d1_conflict["code"] == "curve_vol_shock_default_request_conflict"
        and d1_status["state"] == "recorded"
        and d_missing_status["state"] == "not_recorded"
        and d2["revision"] == 2
        and d2["default"] == {"basis": "relative", "amount": "0.05"}
        and len(cv_hist["revisions"]) == 2
        and a_cv_after2["states"][0]["selected"]["revision"] == 2,
        (d1, d1_conflict, d1_status, d2, cv_hist),
    )

    # 2. Curve-to-surface ATM bindings HTTP governance (/api/curve-vol-surface-bindings/*).
    v_cb_setup = viewer.call(
        "curve-vol-surface-bindings/setup",
        {"snapshotId": v_frame["id"], "owners": [ng_owner]},
    )
    check(
        "viewer reads unbound curve-vol-surface-binding defaulting explicitly to direct_curve_marks_v1",
        v_cb_setup["canEdit"] is False
        and v_cb_setup["states"][0]["status"] == "unbound"
        and v_cb_setup["states"][0]["sourceMode"] == "direct_curve_marks_v1",
        v_cb_setup,
    )

    e_cb_setup = editor.call(
        "curve-vol-surface-bindings/setup",
        {"snapshotId": e_frame["id"], "owners": [ng_owner]},
    )
    e_cb_denied = editor.call(
        "curve-vol-surface-bindings/record",
        {
            "context": e_cb_setup["context"],
            "asOf": e_cb_setup["asOf"],
            "command": {
                "requestId": str(uuid4()),
                "owner": ng_owner,
                "expectedRevision": 0,
                "sourceMode": "listed_surface_atm_v1",
                "product": product_on,
                "coordinateRule": "atm_forward_k0_v1",
                "sliceMatchingRule": "exact_delivery_month_v1",
                "effectiveAt": None,
                "reason": "Editor attempt",
            },
        },
        expected=403,
    )
    check(
        "editor without SealMarketDefinitions is denied curve-vol-surface-bindings/record (403)",
        e_cb_denied["code"] == "curve_vol_surface_binding_denied",
        e_cb_denied,
    )

    a_cb_setup = approver.call(
        "curve-vol-surface-bindings/setup",
        {"snapshotId": a_frame["id"], "owners": [ng_owner]},
    )
    req_cb1 = str(uuid4())
    cmd_cb1 = {
        "requestId": req_cb1,
        "owner": ng_owner,
        "expectedRevision": 0,
        "sourceMode": "listed_surface_atm_v1",
        "product": product_on,
        "coordinateRule": "atm_forward_k0_v1",
        "sliceMatchingRule": "exact_delivery_month_v1",
        "effectiveAt": None,
        "reason": "Bind NYMEX NG curve vol to NYMEX ON ATM forward surface",
    }
    cb1 = approver.call(
        "curve-vol-surface-bindings/record",
        {
            "context": a_cb_setup["context"],
            "asOf": a_cb_setup["asOf"],
            "command": cmd_cb1,
        },
    )
    cb1_replay = approver.call(
        "curve-vol-surface-bindings/record",
        {
            "context": a_cb_setup["context"],
            "asOf": a_cb_setup["asOf"],
            "command": cmd_cb1,
        },
    )
    cb1_conflict = approver.call(
        "curve-vol-surface-bindings/record",
        {
            "context": a_cb_setup["context"],
            "asOf": a_cb_setup["asOf"],
            "command": {**cmd_cb1, "reason": "Conflicting binding"},
        },
        expected=409,
    )
    cb1_status = approver.call(
        "curve-vol-surface-bindings/status", {"requestId": req_cb1}
    )
    a_cb_after = approver.call(
        "curve-vol-surface-bindings/setup",
        {"snapshotId": a_frame["id"], "owners": [ng_owner]},
    )
    a_cb_read = approver.call(
        "curve-vol-surface-bindings/read",
        {
            "context": a_cb_after["context"],
            "asOf": a_cb_after["asOf"],
            "owners": [ng_owner],
        },
    )
    cb_hist = approver.call(
        "curve-vol-surface-bindings/history",
        {
            "context": a_cb_after["context"],
            "asOf": a_cb_after["asOf"],
            "owner": ng_owner,
            "offset": 0,
            "limit": 25,
        },
    )
    check(
        "approver binds nymex_ng to listed_surface_atm_v1 (nymex_on) with D238 replay, conflict, status, human productName, and history",
        cb1["revision"] == 1
        and cb1["changed"] is True
        and cb1_replay == cb1
        and cb1_conflict["code"] == "curve_vol_surface_binding_request_conflict"
        and cb1_status["state"] == "recorded"
        and a_cb_after["states"][0]["status"] == "bound"
        and a_cb_after["states"][0]["sourceMode"] == "listed_surface_atm_v1"
        and bool(a_cb_after["states"][0]["selected"].get("productName"))
        and a_cb_read[0]["selected"].get("productName")
        == a_cb_after["states"][0]["selected"].get("productName")
        and len(cb_hist["revisions"]) == 1,
        (cb1, cb1_conflict, cb1_status, a_cb_after, a_cb_read, cb_hist),
    )

    # 3. Joint Derivatives (Price x Volatility -> Vanna, Volatility -> Volga) & Joint Named Scenario surfaceVolatility + worker replay!
    risk_j, _, retained_j = refresh_risk_client()
    surf_cat = risk_j.call(
        "portfolio/risk/catalog",
        {
            "context": retained_j,
            "bookIds": [book_on],
            "portfolioIds": [],
            "pricingPolicy": surface_policy,
        },
        timeout=TIMEOUT,
    )
    joint_caps = surf_cat["joint"]
    target_on = surf_cat["volSurfaceTargets"][0]["target"]
    ng_factor = next(
        f
        for f in surf_cat["factors"]
        if f["curves"] == ["nymex_ng"] and f["deliveryFrom"] == "2026-12-01"
    )
    check(
        "risk catalog exposes joint volatilityBumpConventions and volatilityStressConventions",
        joint_caps["volatilityBumpConventions"]["absolute"]
        == "absolute_annualized_volatility_symmetric_v1"
        and joint_caps["volatilityStressConventions"]["absolute"]
        == "absolute_annualized_volatility_parent_additive_v1",
        joint_caps,
    )

    tol = {"absolute": "100", "relative": "0.5"}
    vanna_req = {
        "context": retained_j,
        "bookIds": [book_on],
        "portfolioIds": [],
        "bumps": [],
        "stress": [],
        "volatilityDynamics": "sticky_strike_v1",
        "convention": surf_cat["convention"],
        "numericalPolicy": surf_cat["numericalPolicy"],
        "pricingPolicy": surface_policy,
        "detail": "holdings",
        "joint": {
            "convention": joint_caps["convention"],
            "scenarios": None,
            "derivatives": {
                "convention": joint_caps["derivativeConvention"],
                "axes": [
                    {
                        "id": "ng_dec",
                        "bump": {
                            "factor": ng_factor["factor"],
                            "size": "0.25",
                            "convention": joint_caps["bumpConvention"],
                        },
                        "deltaTolerance": tol,
                        "gammaTolerance": tol,
                    },
                    {
                        "id": "on_vol",
                        "volatilityBump": {
                            "target": target_on,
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
                        "id": "vanna_ng_on",
                        "firstAxis": "ng_dec",
                        "secondAxis": "on_vol",
                        "tolerance": tol,
                    }
                ],
            },
        },
    }
    vanna_rep = risk_j.call("portfolio/risk", vanna_req, timeout=TIMEOUT)
    j_derivs = {(d["id"], d["formula"]): d for d in vanna_rep["joint"]["derivatives"]}
    vanna_d = j_derivs[("vanna_ng_on", "central_mixed_second_difference_v1")]
    volga_d = j_derivs[("on_vol", "central_diagonal_second_difference_v1")]
    vega_d = j_derivs[("on_vol", "central_first_difference_v1")]
    vanna_nom = Decimal(vanna_d["totals"][0]["values"]["display"]["nominal"])
    volga_nom = Decimal(volga_d["totals"][0]["values"]["display"]["nominal"])
    vega_nom = Decimal(vega_d["totals"][0]["values"]["display"]["nominal"])
    check(
        "interactive Joint Derivatives computes Vanna, Volga, and Vega on listed surface with exact labels and zero calibration solves",
        vanna_d["measure"] == "vanna"
        and vanna_d["measureLabel"] == "Vanna"
        and volga_d["measure"] == "volga"
        and volga_d["measureLabel"] == "Volga"
        and vega_d["measure"] == "vega"
        and vega_d["measureLabel"] == "Vega"
        and vanna_nom != 0
        and volga_nom != 0
        and vega_nom != 0
        and vanna_rep["optionWork"]["calibrationTreePrices"] == 0,
        (vanna_d["measure"], vanna_nom, volga_nom, vega_nom, vanna_rep["optionWork"]),
    )

    # Joint Named Scenario with surfaceVolatility shift.
    sv_scen_req = {
        **vanna_req,
        "joint": {
            "convention": joint_caps["convention"],
            "derivatives": None,
            "scenarios": {
                "id": "on_surface_vol_stress",
                "version": "1",
                "convention": joint_caps["scenarioConvention"],
                "scenarios": [
                    {
                        "id": "vol_up_2pts",
                        "label": "NYMEX ON vol +2 pts",
                        "shifts": [],
                        "surfaceVolatility": [
                            {
                                "target": target_on,
                                "size": "0.02",
                                "convention": joint_caps["volatilityStressConventions"][
                                    "absolute"
                                ],
                            }
                        ],
                    },
                    {
                        "id": "rally_and_vol_up",
                        "label": "NG +0.25 and ON vol +10% rel",
                        "shifts": [
                            {
                                "factor": ng_factor["factor"],
                                "size": "0.25",
                                "convention": joint_caps["shiftConvention"],
                            }
                        ],
                        "surfaceVolatility": [
                            {
                                "target": target_on,
                                "size": "0.10",
                                "convention": joint_caps["volatilityStressConventions"][
                                    "relative"
                                ],
                            }
                        ],
                    },
                ],
            },
        },
    }
    sv_rep = risk_j.call("portfolio/risk", sv_scen_req, timeout=TIMEOUT)
    s0_pnl = Decimal(
        sv_rep["joint"]["samples"][0]["totals"][0]["values"]["display"]["pnl"]
    )
    s1_pnl = Decimal(
        sv_rep["joint"]["samples"][1]["totals"][0]["values"]["display"]["pnl"]
    )
    sv0 = sv_rep["joint"]["samples"][0]["surfaceVolatility"][0]
    check(
        "interactive Joint Named Scenarios admits surfaceVolatility shifts with nonzero P&L, echoed wire fields, and human labels",
        len(sv_rep["joint"]["samples"]) == 2
        and s0_pnl > 0
        and s1_pnl != 0
        and sv0["size"] == "0.02"
        and bool(sv0.get("label"))
        and sv0.get("scopeLabel") == "Volatility surface"
        and sv0.get("unitLabel") == "Annualized volatility"
        and sv_rep["optionWork"]["calibrationTreePrices"] == 0,
        (s0_pnl, s1_pnl, sv0),
    )

    # Queued worker replay of Joint Vanna/Volga job matches interactive bit-for-bit!
    queued = risk_j.call(
        "portfolio/risk/jobs",
        {"requestId": str(uuid4()), "request": vanna_req},
        timeout=TIMEOUT,
    )
    run_worker()
    done = risk_j.call(f"portfolio/risk/jobs/{queued['id']}", timeout=TIMEOUT)
    check(
        "queued Joint Vanna/Volga worker replay completes and matches interactive results bit-for-bit",
        done["state"] == "completed"
        and done["result"]["joint"]["derivatives"] == vanna_rep["joint"]["derivatives"]
        and done["result"]["optionWork"]["calibrationTreePrices"] == 0,
        (done.get("state"), done.get("error")),
    )

    surface_target = surf_cat["volSurfaceTargets"][0]
    source_owner = {
        "catalogId": catalog,
        "definitionId": surface_target["definitionId"],
        "version": surface_target["definitionVersion"],
    }
    opened = editor.call(
        "vol-surface-shock-defaults/setup",
        {"snapshotId": e_frame["id"], "owners": [source_owner]},
    )
    policy = editor.call(
        "vol-surface-shock-defaults/record",
        {
            "context": opened["context"],
            "asOf": opened["asOf"],
            "command": {
                "requestId": str(uuid4()),
                "owner": source_owner,
                "expectedRevision": opened["states"][0]["headRevision"],
                "default": {
                    "basis": "relative",
                    "amount": "0.05",
                    "stability": {"first": "0.11", "second": "0.22"},
                },
                "effectiveAt": val_frame["at"],
                "reason": "Synthetic configured joint stability",
            },
        },
    )
    configured_client, _, configured_context = refresh_risk_client()
    configured_request = deepcopy(vanna_req)
    configured_request["context"] = configured_context
    assert isinstance(configured_request["joint"], dict)
    assert isinstance(configured_request["joint"]["derivatives"], dict)
    vol_axis = configured_request["joint"]["derivatives"]["axes"][1]
    vol_axis["volatilityBump"].update(
        basis="relative",
        size="",
        convention=joint_caps["volatilityBumpConventions"]["relative"],
        settings={
            "version": "configured_volatility_risk_v1",
            "selection": "configured",
        },
    )
    configured_report = configured_client.call(
        "portfolio/risk", configured_request, timeout=TIMEOUT
    )
    receipt = configured_report["volatilitySettings"]["factors"][0]
    assert receipt["surfaceSource"]["id"] == policy["id"] and receipt["stability"] == {
        "first": "0.11",
        "second": "0.22",
    }
    for derivative in configured_report["joint"]["derivatives"]:
        if derivative["id"] == "on_vol":
            relative = (
                "0.11"
                if derivative["formula"] == "central_first_difference_v1"
                else "0.22"
            )
            assert derivative["totals"][0]["values"]["tolerance"] == {
                "absolute": "100",
                "relative": relative,
            }
    queued = configured_client.call(
        "portfolio/risk/jobs",
        {"requestId": str(uuid4()), "request": configured_request},
        timeout=TIMEOUT,
    )
    run_worker()
    replayed = configured_client.call(
        f"portfolio/risk/jobs/{queued['id']}", timeout=TIMEOUT
    )
    assert replayed["state"] == "completed", replayed
    assert (
        replayed["result"]["joint"]["derivatives"]
        == configured_report["joint"]["derivatives"]
    )
    assert (
        replayed["result"]["volatilitySettings"]
        == configured_report["volatilitySettings"]
    )
    print(
        "PASS configured joint volatility retains source-owned first/second relative stability and calculation-owned absolute tolerances through worker replay",
        flush=True,
    )

    # 4. Explicitly unbind nymex_ng back to direct_curve_marks_v1 (rev 2) so later checks see clean state.
    cb2 = approver.call(
        "curve-vol-surface-bindings/record",
        {
            "context": a_cb_after["context"],
            "asOf": a_cb_after["asOf"],
            "command": {
                "requestId": str(uuid4()),
                "owner": ng_owner,
                "expectedRevision": 1,
                "sourceMode": "direct_curve_marks_v1",
                "product": None,
                "coordinateRule": None,
                "sliceMatchingRule": None,
                "effectiveAt": val_frame["at"],
                "reason": "Return NYMEX NG to direct curve marks after Increment 8A API verification",
            },
        },
    )
    a_cb_after2 = approver.call(
        "curve-vol-surface-bindings/setup",
        {"snapshotId": a_frame["id"], "owners": [ng_owner]},
    )
    check(
        "explicit unbinding back to direct_curve_marks_v1 records rev 2 and clears ATM binding",
        cb2["revision"] == 2
        and cb2["sourceMode"] == "direct_curve_marks_v1"
        and a_cb_after2["states"][0]["status"] == "direct"
        and a_cb_after2["states"][0]["sourceMode"] == "direct_curve_marks_v1",
        (cb2, a_cb_after2),
    )
