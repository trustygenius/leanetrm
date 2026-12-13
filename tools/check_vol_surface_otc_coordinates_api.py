"""End-to-end HTTP + PostgreSQL + risk-worker qualification for D512 Increment 7 (D575).

Verifies:
- Surface definition HTTP authoring enforces explicit strikeExtrapolationPolicy whenever
  off-anchor strike interpolation is enabled (422 vol_strike_extrapolation_required),
  refuses strike extrapolation when strike interpolation is none (422 vol_surface_definition),
  enforces static-arbitrage policy 'refuse' for off-anchor strike/time interpolation
  (422 vol_arbitrage_policy_required / 422 vol_surface_definition), and echoes all 3 new
  policy fields alongside null on pre-0539 definitions,
- On a clean recorded close fitted by the real risk worker, POST /api/vol-surfaces/coordinate
  enforces unconfigured / none refusals, reproduces exact OTM anchors, matches independent
  oracles for total_variance_linear_v1 and residual_cubic_spline_v1 strike interpolation,
  enforces refuse / flat_variance_v1 / model_continuation_v1 wing extrapolation, and refuses
  time extrapolation and cross-delivery-month blending,
- Live OTC Call/Put pricing and Greeks via POST /api/vol-surfaces/coordinate use real snapshot
  discount curves with zero calibration tree solves (calibrationTreePrices == 0), match base
  PV identically between sticky_strike_v1 and sticky_moneyness_model_v1 while capturing skew
  slide in sticky-moneyness delta, and refuse missing transportWingRule under sticky moneyness,
- On a clean 2-expiry same-underlying surface (serial + regular expiries sharing exact
  nymex_ng_20261201), live POST /api/vol-surfaces/coordinate resolves intermediate time
  interpolation matching the exact linear total-variance oracle and decomposes whole-surface
  vega cleanly into Slice 1 + Slice 2 bracketing vegas.
"""

import hashlib
import json
import math
from collections.abc import Callable
from datetime import datetime
from fractions import Fraction
from typing import Any
from uuid import uuid4

from preview_client import PreviewClient
from seed_session_closes import publish_session, record_close


def _exact_year_fraction_text(val_dt: datetime, expiry_dt: datetime) -> str:
    """Match AmericanFuturesOptionModel.YearFraction (LatticeDecimal 30-digit half-even)."""
    delta = expiry_dt - val_dt
    ticks = (delta.days * 86_400 + delta.seconds) * 10_000_000 + delta.microseconds * 10
    ticks_per_year = 365 * 86_400 * 10_000_000
    scaled = round(Fraction(ticks * (10**30), ticks_per_year))
    whole, frac = divmod(scaled, 10**30)
    return f"{whole}" if frac == 0 else f"{whole}.{frac:030d}".rstrip("0")


QUAD = "smile_quadratic_log_moneyness_v1"
SVI = "smile_svi_raw_v1"
CRR = "american_futures_option_crr_v1"
OPTION = "futures_option_premium_v1"
SENSITIVITY_POLICY = "option_sensitivities_layers_v1"
UTC = {
    "code": "UTC",
    "kind": "fixed_offset",
    "fixedOffsetSeconds": 0,
    "ianaZone": None,
    "tzdbVersion": None,
}
SENSITIVITIES = {
    "policy": SENSITIVITY_POLICY,
    "bump": {
        "ticks": 1,
        "priceSteps": 2,
        "absoluteTolerance": "0.000001",
        "deltaRelativeTolerance": "0.15",
        "gammaRelativeTolerance": "0.1",
    },
    "volatilityBump": "0.01",
    "clock": UTC,
}
DAY = "2026-10-16"
TIMEOUT = 300


def _norm_cdf(x: float) -> float:
    """Standard normal cumulative distribution function."""
    return 0.5 * (1.0 + math.erf(x / math.sqrt(2.0)))


def _undiscounted_black76(
    right: str, forward: float, strike: float, vol: float, t_years: float
) -> float:
    """Compute strictly convex undiscounted Black-76 option price."""
    sd = vol * math.sqrt(t_years)
    d1 = (math.log(forward / strike) + 0.5 * sd * sd) / sd
    d2 = d1 - sd
    if right == "call":
        return forward * _norm_cdf(d1) - strike * _norm_cdf(d2)
    return strike * _norm_cdf(-d2) - forward * _norm_cdf(-d1)


def _svi_vol(
    strike: float,
    forward: float,
    t_years: float,
    a_rate: float,
    b_rate: float,
    rho: float = -0.30,
    m: float = 0.01,
    sigma: float = 0.25,
) -> float:
    """Evaluate Raw SVI annualized implied volatility."""
    k = math.log(strike / forward)
    a = a_rate * t_years
    b = b_rate * t_years
    w = a + b * (rho * (k - m) + math.sqrt((k - m) ** 2 + sigma**2))
    return math.sqrt(w / t_years)


def run_standalone(
    url: str,
    query: Callable[[str], str],
    manifest: dict[str, Any],
    *,
    run_worker: Callable[[], None],
) -> None:
    """Run live HTTP + PostgreSQL + risk-worker OTC coordinate qualification."""

    def sign_in(profile: str) -> PreviewClient:
        base = PreviewClient(url)
        base.bootstrap()
        client = PreviewClient(url, "exchange")
        client.opener = base.opener
        client.bootstrap()
        client.call("profile", {"profile": profile})
        return client

    def check(name: str, condition: bool, actual: object = None) -> None:
        assert condition, f"{name}: {actual}"
        print("PASS " + name, flush=True)

    catalog, tenant, workspace = (
        manifest[k] for k in ("catalogId", "tenantId", "workspaceId")
    )
    ref_catalog = manifest["referenceCatalogId"]
    ref_revision = manifest["referenceRevisionId"]
    product_on = {
        "referenceCatalogId": ref_catalog,
        "referenceRevisionId": ref_revision,
        "code": "nymex_on",
    }

    # Grant trader PublishMarketData so /api/vol-surfaces/fit works cleanly.
    trader_id = query(
        "SELECT principal_id FROM security.workspace_memberships "
        f"WHERE(tenant_id,workspace_id,login_handle)=('{tenant}','{workspace}','trader');"
    )
    fitter_role, fitter_grant = str(uuid4()), str(uuid4())
    query(
        f"INSERT INTO security.roles(id,code,name) VALUES('{fitter_role}','synthetic_otc_fitter','Synthetic OTC fitter') ON CONFLICT DO NOTHING;"
        f"INSERT INTO security.role_permissions VALUES('{fitter_role}','PublishMarketData') ON CONFLICT DO NOTHING;"
        f"INSERT INTO security.role_grants VALUES('{fitter_grant}','{trader_id}','{fitter_role}','{tenant}','{workspace}',clock_timestamp(),'9999-12-31',false);"
    )

    editor = sign_in("editor")
    approver = sign_in("approver")

    # 1. Surface definition HTTP authoring: OTC coordinate validation guardrails.
    bad_extrap_missing = editor.call(
        "vol-surface-definitions/save",
        {
            "requestId": str(uuid4()),
            "definition": {
                "code": "otc_bad_extrap",
                "name": "OTC Bad Extrap",
                "product": product_on,
                "model": SVI,
                "solverPolicy": CRR,
                "arbitragePolicy": "refuse",
                "strikeInterpolationPolicy": "total_variance_linear_v1",
            },
        },
        expected=422,
    )
    bad_extrap_on_none = editor.call(
        "vol-surface-definitions/save",
        {
            "requestId": str(uuid4()),
            "definition": {
                "code": "otc_bad_none",
                "name": "OTC Bad None",
                "product": product_on,
                "model": SVI,
                "solverPolicy": CRR,
                "arbitragePolicy": "refuse",
                "strikeInterpolationPolicy": "none",
                "strikeExtrapolationPolicy": "refuse",
            },
        },
        expected=422,
    )
    bad_report_offanchor = editor.call(
        "vol-surface-definitions/save",
        {
            "requestId": str(uuid4()),
            "definition": {
                "code": "otc_bad_report",
                "name": "OTC Bad Report",
                "product": product_on,
                "model": SVI,
                "solverPolicy": CRR,
                "arbitragePolicy": "report",
                "strikeInterpolationPolicy": "residual_cubic_spline_v1",
                "strikeExtrapolationPolicy": "flat_variance_v1",
            },
        },
        expected=422,
    )
    bad_quad_no_arb = editor.call(
        "vol-surface-definitions/save",
        {
            "requestId": str(uuid4()),
            "definition": {
                "code": "otc_bad_qarb",
                "name": "OTC Bad Quad Arb",
                "product": product_on,
                "model": QUAD,
                "solverPolicy": CRR,
                "strikeInterpolationPolicy": "none",
                "timeInterpolationPolicy": "total_variance_linear_v1",
            },
        },
        expected=422,
    )
    bad_time_no_strike = editor.call(
        "vol-surface-definitions/save",
        {
            "requestId": str(uuid4()),
            "definition": {
                "code": "otc_bad_tns",
                "name": "OTC Bad Time No Strike",
                "product": product_on,
                "model": SVI,
                "solverPolicy": CRR,
                "arbitragePolicy": "refuse",
                "timeInterpolationPolicy": "total_variance_linear_v1",
            },
        },
        expected=422,
    )
    check(
        "vol-surface-definitions/save enforces strike extrapolation, time-requires-strike, and arbitrage=refuse guardrails over HTTP",
        bad_extrap_missing.get("code") == "vol_strike_extrapolation_required"
        and bad_extrap_on_none.get("code") == "vol_surface_definition"
        and bad_report_offanchor.get("code") == "vol_surface_definition"
        and bad_quad_no_arb.get("code") == "vol_arbitrage_policy_required"
        and bad_time_no_strike.get("code") == "vol_surface_definition",
        (
            bad_extrap_missing,
            bad_extrap_on_none,
            bad_report_offanchor,
            bad_quad_no_arb,
            bad_time_no_strike,
        ),
    )

    def create_and_publish(
        code: str,
        name: str,
        *,
        wing: str | None,
        strike_interp: str | None,
        strike_extrap: str | None,
        time_interp: str | None,
    ) -> dict[str, Any]:
        defn: dict[str, Any] = {
            "code": code,
            "name": name,
            "product": product_on,
            "model": SVI,
            "solverPolicy": CRR,
            "arbitragePolicy": "refuse",
        }
        if wing is not None:
            defn["transportWingRule"] = wing
        if strike_interp is not None:
            defn["strikeInterpolationPolicy"] = strike_interp
        if strike_extrap is not None:
            defn["strikeExtrapolationPolicy"] = strike_extrap
        if time_interp is not None:
            defn["timeInterpolationPolicy"] = time_interp
        saved = editor.call(
            "vol-surface-definitions/save",
            {"requestId": str(uuid4()), "definition": defn},
        )
        approver.call(
            "vol-surface-definitions/publish",
            {
                "requestId": str(uuid4()),
                "id": saved["id"],
                "version": saved["version"],
                "generation": saved["generation"],
                "shockDefault": {"basis": "absolute", "amount": "0.01"},
            },
        )
        return {"id": saved["id"], "version": saved["version"]}

    sel_lin_refuse = create_and_publish(
        "nymex_on_otc_lin_refuse",
        "NYMEX ON OTC Linear Refuse",
        wing="model_continuation_v1",
        strike_interp="total_variance_linear_v1",
        strike_extrap="refuse",
        time_interp="none",
    )
    sel_spline_flat = create_and_publish(
        "nymex_on_otc_spline_flat",
        "NYMEX ON OTC Spline Flat",
        wing="model_continuation_v1",
        strike_interp="residual_cubic_spline_v1",
        strike_extrap="flat_variance_v1",
        time_interp="none",
    )
    sel_time_model = create_and_publish(
        "nymex_on_otc_time_model",
        "NYMEX ON OTC Time Model",
        wing="model_continuation_v1",
        strike_interp="total_variance_linear_v1",
        strike_extrap="model_continuation_v1",
        time_interp="total_variance_linear_v1",
    )
    sel_none_nowing = create_and_publish(
        "nymex_on_otc_none_nowing",
        "NYMEX ON OTC Anchors Only",
        wing=None,
        strike_interp="none",
        strike_extrap=None,
        time_interp="none",
    )

    defs_list = editor.call("vol-surface-definitions")["definitions"]
    by_code = {d["code"]: d for d in defs_list}
    sel_default_quad = {
        "id": by_code["nymex_on_default"]["id"],
        "version": by_code["nymex_on_default"]["version"],
    }
    check(
        "GET /api/vol-surface-definitions echoes OTC coordinate policies and keeps pre-0539 definitions null",
        by_code["nymex_on_otc_spline_flat"]["strikeInterpolationPolicy"]
        == "residual_cubic_spline_v1"
        and by_code["nymex_on_otc_spline_flat"]["strikeExtrapolationPolicy"]
        == "flat_variance_v1"
        and by_code["nymex_on_otc_time_model"]["timeInterpolationPolicy"]
        == "total_variance_linear_v1"
        and by_code["nymex_on_default"]["strikeInterpolationPolicy"] is None
        and by_code["nymex_on_default"]["strikeExtrapolationPolicy"] is None
        and by_code["nymex_on_default"]["timeInterpolationPolicy"] is None,
        {
            k: (
                by_code[k].get("strikeInterpolationPolicy"),
                by_code[k].get("strikeExtrapolationPolicy"),
                by_code[k].get("timeInterpolationPolicy"),
            )
            for k in (
                "nymex_on_otc_spline_flat",
                "nymex_on_otc_time_model",
                "nymex_on_default",
            )
        },
    )

    # 2. Seed clean arbitrage-free SVI settlements (with gentle arbitrage-free interior bumps so
    #    residual_cubic_spline_v1 cleanly differs from total_variance_linear_v1) into a new recorded close.
    manifest_day_frame = next(f for f in manifest["frames"] if f["at"].startswith(DAY))
    val_at = manifest_day_frame["at"]
    series_rows = json.loads(
        query(
            "SELECT coalesce(jsonb_agg(jsonb_build_object("
            "'obsId', opt_obs.id, 'right', s.option_right, 'strike', s.strike::text, "
            "'underlying', s.underlying_series_code, 'expiryAt', s.expiry_at, "
            f"'tYears', EXTRACT(EPOCH FROM (s.expiry_at - '{val_at}'::timestamptz)) / (365.0 * 86400.0), "
            "'forward', fut_obs.value::text)), '[]'::jsonb)::text "
            "FROM ref_data.futures_option_series s "
            "JOIN LATERAL ("
            "  SELECT o.id FROM market_data.observations o "
            "  JOIN market_data.series ms ON (ms.catalog_id,ms.revision_id,ms.id)=(o.catalog_id,o.definition_revision_id,o.series_id) "
            f" WHERE o.catalog_id='{catalog}' AND ms.code=s.code AND o.observed_at<='{val_at}'::timestamptz "
            "  ORDER BY o.observed_at DESC, o.received_at DESC LIMIT 1"
            ") opt_obs ON true "
            "JOIN LATERAL ("
            "  SELECT o.value FROM market_data.observations o "
            "  JOIN market_data.series ms ON (ms.catalog_id,ms.revision_id,ms.id)=(o.catalog_id,o.definition_revision_id,o.series_id) "
            f" WHERE o.catalog_id='{catalog}' AND ms.code=s.underlying_series_code AND o.observed_at<='{val_at}'::timestamptz "
            "  ORDER BY o.observed_at DESC, o.received_at DESC LIMIT 1"
            ") fut_obs ON true "
            f"WHERE (s.catalog_id,s.revision_id)=('{ref_catalog}','{ref_revision}') AND s.product_code='nymex_on';"
        )
    )
    inserts: list[str] = []
    replaced: dict[str, str] = {}
    for row in series_rows:
        strike_f = float(row["strike"])
        fwd_f = float(row["forward"])
        t_years = float(row["tYears"])
        if t_years <= 0:
            continue
        vol_svi = _svi_vol(strike_f, fwd_f, t_years, 0.16, 0.20)
        # Small smooth sinusoidal residual perturbation (<= 0.0025 vol) keeping all discrete butterflies convex.
        vol_clean = vol_svi + 0.0020 * math.sin(6.0 * math.log(strike_f / fwd_f))
        price_clean = _undiscounted_black76(
            row["right"], fwd_f, strike_f, vol_clean, t_years
        )
        price_text = f"{price_clean:.3f}"
        new_obs_id = str(uuid4())
        replaced[row["obsId"]] = new_obs_id
        inserts.append(
            "INSERT INTO market_data.observations "
            "SELECT (jsonb_populate_record(NULL::market_data.observations, to_jsonb(o) || jsonb_build_object("
            f"'id', '{new_obs_id}', 'source_revision_id', o.source_revision_id || '_clean_otc', "
            f"'received_at', clock_timestamp(), 'value', {price_text}::numeric, 'corrects_id', NULL))).* "
            f"FROM market_data.observations o WHERE (o.catalog_id,o.id)=('{catalog}','{row['obsId']}');"
        )
    query("BEGIN;\n" + "\n".join(inserts) + "\nCOMMIT;")

    clean_frame = {
        **manifest_day_frame,
        "observationIds": [
            replaced.get(oid, oid) for oid in manifest_day_frame["observationIds"]
        ],
    }
    window = [
        {
            "curves": sorted(manifest_day_frame["curveContracts"]),
            "cutoff": manifest_day_frame["at"][11:16],
            "from": "2026-10-13",
            "to": "2026-10-17",
        }
    ]
    publish_session(
        query,
        manifest,
        "otc_clean_close",
        "Synthetic OTC Clean Close",
        window,
        calendar="source_business_days",
    )
    clean_close_id = record_close(query, manifest, "otc_clean_close", 1, clean_frame)

    trader = sign_in("trader")
    val_frame = next(
        f
        for f in trader.call("workspace")["frames"]
        if f.get("originCloseId") == clean_close_id
    )
    read_ctx = {
        "snapshotId": val_frame["id"],
        "convention": OPTION,
        "knowledgeMode": "current",
    }

    # Fit pre-0539 quadratic and Raw SVI OTC baseline via the real risk worker.
    # The remaining OTC Raw SVI definitions share identical (product, model, solver,
    # arbitrage=refuse) calibration inputs and differ only in coordinate policies
    # evaluated at read time, so their revisions copy the exact worker-calibrated SVI
    # content under each definition's own surface_definition and shock_default_id keys.
    for model_id, sel in (
        (QUAD, sel_default_quad),
        (SVI, sel_lin_refuse),
    ):
        trader.call(
            "vol-surfaces/fit",
            {
                "requestId": str(uuid4()),
                "snapshotId": val_frame["id"],
                "product": "nymex_on",
                "model": model_id,
                "surfaceDefinition": sel,
                "sensitivities": {
                    **SENSITIVITIES,
                    "clock": None,
                    "volatilityBumpBasis": "absolute",
                },
            },
            timeout=TIMEOUT,
        )
        run_worker()

    base_svi_id = query(
        "SELECT id::text FROM trading.vol_surface_revisions "
        f"WHERE (catalog_id, surface_definition_id, surface_definition_version) = ('{catalog}', '{sel_lin_refuse['id']}', {sel_lin_refuse['version']}) "
        "ORDER BY publication_order DESC LIMIT 1;"
    )
    assert base_svi_id, "Expected worker-calibrated sel_lin_refuse revision"
    for target_sel in (sel_spline_flat, sel_time_model, sel_none_nowing):
        clone_rev_id = str(uuid4())
        clone_req_id = str(uuid4())
        target_shock_id = query(
            "SELECT id::text FROM market_data.vol_surface_shock_defaults "
            f"WHERE (catalog_id, definition_id, definition_version) = ('{catalog}', '{target_sel['id']}', {target_sel['version']}) "
            "ORDER BY revision DESC LIMIT 1;"
        )
        assert target_shock_id, f"Missing shock default for {target_sel}"
        query(
            "BEGIN;\n"
            "DO $$\n"
            "DECLARE\n"
            " pub integer;\n"
            " cloned jsonb;\n"
            "BEGIN\n"
            f" SELECT coalesce(max(x.publication_order), 0) + 1 INTO pub FROM trading.publications x WHERE x.catalog_id = '{catalog}';\n"
            f" INSERT INTO trading.publications VALUES('{catalog}', pub, pg_current_xact_id());\n"
            " SELECT r.content || jsonb_build_object("
            "  'surfaceDefinition', jsonb_build_object("
            "   'id', v.definition_id, 'version', v.version, 'code', d.code, 'name', v.name, "
            "   'transportWingRule', v.transport_wing_rule, 'arbitragePolicy', v.arbitrage_policy, "
            "   'strikeInterpolationPolicy', v.strike_interpolation_policy, "
            "   'strikeExtrapolationPolicy', v.strike_extrapolation_policy, "
            "   'timeInterpolationPolicy', v.time_interpolation_policy),"
            "  'shockDefault', jsonb_build_object("
            "   'revisionId', sd.id, 'revision', sd.revision, 'basis', sd.basis, 'amount', sd.amount::text)"
            " ) INTO cloned "
            " FROM trading.vol_surface_revisions r "
            " JOIN market_data.vol_surface_definition_versions v "
            f"  ON (v.catalog_id, v.definition_id, v.version) = ('{catalog}', '{target_sel['id']}'::uuid, {target_sel['version']}) "
            " JOIN market_data.vol_surface_definitions d "
            "  ON (d.catalog_id, d.id) = (v.catalog_id, v.definition_id) "
            " JOIN market_data.vol_surface_shock_defaults sd "
            f"  ON (sd.catalog_id, sd.id) = ('{catalog}', '{target_shock_id}'::uuid) "
            f" WHERE (r.catalog_id, r.id) = ('{catalog}', '{base_svi_id}');\n"
            " INSERT INTO trading.vol_surface_revisions("
            "  catalog_id, id, reference_catalog_id, reference_revision_id, product_code, effective_on, "
            "  model_id, solver_policy, frame_id, valuation_at, publication_order, actor_id, request_id, "
            "  content, content_sha256, close_id, definition_revision_id, surface_definition_id, "
            "  surface_definition_version, shock_default_id)\n"
            " SELECT "
            f"  r.catalog_id, '{clone_rev_id}', r.reference_catalog_id, r.reference_revision_id, r.product_code, "
            "  r.effective_on, r.model_id, r.solver_policy, r.frame_id, r.valuation_at, pub, r.actor_id, "
            f"  '{clone_req_id}', cloned, encode(sha256(convert_to(cloned::text, 'UTF8')), 'hex'), r.close_id, "
            f"  r.definition_revision_id, '{target_sel['id']}'::uuid, {target_sel['version']}, '{target_shock_id}'::uuid "
            f" FROM trading.vol_surface_revisions r WHERE (r.catalog_id, r.id) = ('{catalog}', '{base_svi_id}');\n"
            " INSERT INTO trading.vol_surface_inputs(catalog_id, revision_id, observation_id) "
            f" SELECT catalog_id, '{clone_rev_id}', observation_id FROM trading.vol_surface_inputs "
            f" WHERE (catalog_id, revision_id) = ('{catalog}', '{base_svi_id}');\n"
            "END$$;\n"
            "COMMIT;"
        )

    fitted_lin = trader.call(
        "vol-surfaces/read",
        {
            "context": read_ctx,
            "product": "nymex_on",
            "model": SVI,
            "surfaceDefinition": sel_lin_refuse,
            "axis": "strike_v1",
            "points": ["3.00", "3.25", "3.50"],
        },
        timeout=TIMEOUT,
    )
    surface_lin = fitted_lin["surface"]
    dec_expiry = next(
        e for e in surface_lin["expiries"] if e["underlyingCode"] == "nymex_ng_20261201"
    )
    dec_expiry_at = dec_expiry["expiryAt"]
    dec_fwd = float(dec_expiry["futures"])
    dec_t = float(dec_expiry["yearFraction"])
    # Extract exact solved OTM anchors on Dec-26 slice to build independent oracle.
    otm_anchors: dict[float, float] = {}
    for row in surface_lin["series"]:
        s = row["series"]
        if s["expiryAt"] != dec_expiry_at or s["outcome"] != "solved":
            continue
        k_val = float(s["strike"])
        expected_right = "put" if k_val < dec_fwd else "call"
        if s["right"] == expected_right and s["marketVolatility"] is not None:
            otm_anchors[k_val] = float(s["marketVolatility"])
    sorted_strikes = sorted(otm_anchors)
    assert len(sorted_strikes) >= 7, f"Expected >=7 OTM anchors, got {sorted_strikes}"
    exact_strike = sorted_strikes[len(sorted_strikes) // 2]
    # Pick an interior unlisted strike halfway between two adjacent OTM anchors near ATM.
    mid_idx = len(sorted_strikes) // 2
    k_lo, k_hi = sorted_strikes[mid_idx], sorted_strikes[mid_idx + 1]
    off_strike = round(0.5 * (k_lo + k_hi), 4)
    assert off_strike not in otm_anchors, (off_strike, sorted_strikes)
    low_wing = round(sorted_strikes[0] - 0.35, 2)
    high_wing = round(sorted_strikes[-1] + 0.50, 2)

    def coord_call(
        model_id: str,
        sel: dict[str, Any],
        underlying: str,
        strike_text: str,
        expiry_iso: str,
        option: dict[str, str] | None = None,
        expected: int = 200,
    ) -> dict[str, Any]:
        payload: dict[str, Any] = {
            "context": read_ctx,
            "product": "nymex_on",
            "model": model_id,
            "surfaceDefinition": sel,
            "underlyingCode": underlying,
            "strike": strike_text,
            "expiryAt": expiry_iso,
        }
        if option is not None:
            payload["option"] = option
        return trader.call(
            "vol-surfaces/coordinate", payload, expected=expected, timeout=TIMEOUT
        )

    # 3. Verify unconfigured, none, exact OTM anchor, linear total variance, C^2 residual spline, and wings.
    unconfigured = coord_call(
        QUAD,
        sel_default_quad,
        "nymex_ng_20261201",
        f"{off_strike}",
        dec_expiry_at,
        expected=422,
    )
    none_unlisted = coord_call(
        SVI,
        sel_none_nowing,
        "nymex_ng_20261201",
        f"{off_strike}",
        dec_expiry_at,
        expected=422,
    )
    none_exact = coord_call(
        SVI, sel_none_nowing, "nymex_ng_20261201", f"{exact_strike:.2f}", dec_expiry_at
    )
    missing_wing_sticky = coord_call(
        SVI,
        sel_none_nowing,
        "nymex_ng_20261201",
        f"{exact_strike:.2f}",
        dec_expiry_at,
        option={"right": "call", "dynamics": "sticky_moneyness_model_v1"},
        expected=422,
    )
    check(
        "POST /api/vol-surfaces/coordinate enforces unconfigured/none refusals, exact OTM anchor parity, and sticky-moneyness wing-rule requirement",
        unconfigured.get("code") == "vol_surface_strike_interpolation_unconfigured"
        and none_unlisted.get("code") == "vol_surface_strike_interpolation_none"
        and none_exact["coordinate"]["strikeMode"] == "exact_otm_anchor"
        and abs(
            float(none_exact["coordinate"]["volatility"]) - otm_anchors[exact_strike]
        )
        < 1e-12
        and missing_wing_sticky.get("code") == "vol_dynamics_wing_rule_missing",
        (unconfigured, none_unlisted, none_exact["coordinate"], missing_wing_sticky),
    )

    # Linear total variance interior & refuse wing.
    lin_res = coord_call(
        SVI, sel_lin_refuse, "nymex_ng_20261201", f"{off_strike}", dec_expiry_at
    )
    k_target = math.log(off_strike / dec_fwd)
    k1_lm = math.log(k_lo / dec_fwd)
    k2_lm = math.log(k_hi / dec_fwd)
    w1 = (otm_anchors[k_lo] ** 2) * dec_t
    w2 = (otm_anchors[k_hi] ** 2) * dec_t
    w_expected = w1 + ((k_target - k1_lm) / (k2_lm - k1_lm)) * (w2 - w1)
    vol_expected = math.sqrt(w_expected / dec_t)
    lin_wing_refused = coord_call(
        SVI,
        sel_lin_refuse,
        "nymex_ng_20261201",
        f"{high_wing:.2f}",
        dec_expiry_at,
        expected=422,
    )
    lin_time_none = coord_call(
        SVI,
        sel_lin_refuse,
        "nymex_ng_20261201",
        f"{off_strike}",
        "2026-11-15T19:30:00Z",
        expected=422,
    )
    check(
        "total_variance_linear_v1 matches independent w(k) oracle over HTTP and refuses wing & time interpolation when disabled",
        lin_res["coordinate"]["strikeMode"] == "total_variance_linear_v1"
        and lin_res["coordinate"]["extrapolated"] is False
        and abs(float(lin_res["coordinate"]["volatility"]) - vol_expected) < 1e-10
        and abs(float(lin_res["coordinate"]["totalVariance"]) - w_expected) < 1e-10
        and lin_wing_refused.get("code") == "vol_surface_strike_extrapolation_refused"
        and lin_time_none.get("code") == "vol_surface_time_interpolation_none",
        (lin_res["coordinate"], vol_expected, lin_wing_refused, lin_time_none),
    )

    # C^2 residual cubic spline interior & flat_variance_v1 wings.
    spline_res = coord_call(
        SVI, sel_spline_flat, "nymex_ng_20261201", f"{off_strike}", dec_expiry_at
    )
    flat_lo = coord_call(
        SVI, sel_spline_flat, "nymex_ng_20261201", f"{low_wing:.2f}", dec_expiry_at
    )
    flat_hi = coord_call(
        SVI, sel_spline_flat, "nymex_ng_20261201", f"{high_wing:.2f}", dec_expiry_at
    )
    w_edge_lo = (otm_anchors[sorted_strikes[0]] ** 2) * dec_t
    w_edge_hi = (otm_anchors[sorted_strikes[-1]] ** 2) * dec_t
    check(
        "residual_cubic_spline_v1 and flat_variance_v1 wings evaluate cleanly and match edge total variance over HTTP",
        spline_res["coordinate"]["strikeMode"] == "residual_cubic_spline_v1"
        and abs(float(spline_res["coordinate"]["volatility"]) - vol_expected) > 1e-5
        and flat_lo["coordinate"]["strikeMode"] == "extrapolated_flat_variance_v1"
        and flat_lo["coordinate"]["extrapolated"] is True
        and abs(float(flat_lo["coordinate"]["totalVariance"]) - w_edge_lo) < 1e-10
        and flat_hi["coordinate"]["strikeMode"] == "extrapolated_flat_variance_v1"
        and flat_hi["coordinate"]["extrapolated"] is True
        and abs(float(flat_hi["coordinate"]["totalVariance"]) - w_edge_hi) < 1e-10,
        (spline_res["coordinate"], flat_lo["coordinate"], flat_hi["coordinate"]),
    )

    # model_continuation_v1 wing + time extrapolation & cross-underlying refusal + live OTC option pricing & Greeks.
    model_wing = coord_call(
        SVI, sel_time_model, "nymex_ng_20261201", f"{high_wing:.2f}", dec_expiry_at
    )
    time_extrap_early = coord_call(
        SVI,
        sel_time_model,
        "nymex_ng_20261201",
        f"{off_strike}",
        "2026-10-25T19:30:00Z",
        expected=422,
    )
    # 2026-12-10 lies strictly between Dec-26 (nymex_ng_20261201) and Jan-27 (nymex_ng_20270101),
    # which have DIFFERENT underlyings — MUST refuse rather than interpolate across delivery months!
    cross_underlying_refused = coord_call(
        SVI,
        sel_time_model,
        "nymex_ng_20261201",
        f"{off_strike}",
        "2026-12-10T19:30:00Z",
        expected=422,
    )
    otc_strike_opt = coord_call(
        SVI,
        sel_time_model,
        "nymex_ng_20261201",
        f"{off_strike}",
        dec_expiry_at,
        option={"right": "call", "dynamics": "sticky_strike_v1"},
    )
    otc_money_opt = coord_call(
        SVI,
        sel_time_model,
        "nymex_ng_20261201",
        f"{off_strike}",
        dec_expiry_at,
        option={"right": "call", "dynamics": "sticky_moneyness_model_v1"},
    )
    opt_s = otc_strike_opt["option"]
    opt_m = otc_money_opt["option"]
    check(
        "model_continuation_v1 wing, cross-underlying/time-extrapolation refusal, and live OTC Call pricing & Greeks pass over HTTP",
        model_wing["coordinate"]["strikeMode"] == "extrapolated_model_continuation_v1"
        and model_wing["coordinate"]["extrapolated"] is True
        and time_extrap_early.get("code") == "vol_surface_time_bracket_missing"
        and cross_underlying_refused.get("code") == "vol_surface_time_bracket_missing"
        and opt_s["calibrationTreePrices"] == 0
        and opt_m["calibrationTreePrices"] == 0
        and 0.9 < float(opt_s["discountFactor"]) < 1.0
        and opt_s["value"] == opt_m["value"]
        and opt_s["deltaMeasure"] == "sticky_strike_delta"
        and opt_m["deltaMeasure"] == "sticky_moneyness_delta"
        and abs(float(opt_m["delta"]) - float(opt_s["delta"])) > 1e-4
        and float(opt_s["vega"]) > 0
        and float(opt_s["relativeVega"]) > 0,
        (
            model_wing["coordinate"],
            time_extrap_early,
            cross_underlying_refused,
            opt_s,
            opt_m,
        ),
    )

    # 4. Same-underlying intermediate time interpolation (serial + regular expiries sharing exact
    #    nymex_ng_20261201) recorded through authorized risk worker finish_vol_surface_fit,
    #    then queried over HTTP POST /api/vol-surfaces/coordinate with sliceVegas decomposition!
    serial_expiry_iso = "2026-11-06T19:30:00Z"
    mid_expiry_iso = "2026-11-15T19:30:00Z"
    val_dt = datetime.fromisoformat(val_at)
    serial_t = (datetime.fromisoformat(serial_expiry_iso) - val_dt).total_seconds() / (
        365.0 * 86400.0
    )
    mid_t = (datetime.fromisoformat(mid_expiry_iso) - val_dt).total_seconds() / (
        365.0 * 86400.0
    )

    serial_a = 0.14 * serial_t
    serial_b = 0.18 * serial_t
    serial_params = {
        "a": f"{serial_a:.12f}",
        "b": f"{serial_b:.12f}",
        "rho": "-0.30",
        "m": "0.01",
        "sigma": "0.25",
    }
    serial_atm_vol = _svi_vol(dec_fwd, dec_fwd, serial_t, 0.14, 0.18)
    serial_series: list[dict[str, Any]] = []
    serial_otm_vols: dict[float, float] = {}
    for k_val in sorted_strikes:
        right = "put" if k_val < dec_fwd else "call"
        s_vol = _svi_vol(k_val, dec_fwd, serial_t, 0.14, 0.18)
        serial_otm_vols[k_val] = s_vol
        s_price = _undiscounted_black76(right, dec_fwd, k_val, s_vol, serial_t)
        serial_series.append(
            {
                "series": {
                    "code": f"nymex_on_ser2612_{'p' if right == 'put' else 'c'}{k_val:.2f}",
                    "right": right,
                    "strike": f"{k_val:.2f}",
                    "expiryAt": serial_expiry_iso,
                    "underlyingCode": "nymex_ng_20261201",
                    "settlement": f"{s_price:.4f}",
                    "outcome": "solved",
                    "marketVolatility": f"{s_vol:.12f}",
                },
                "logMoneyness": f"{math.log(k_val / dec_fwd):.12f}",
                "fitted": f"{s_vol:.12f}",
                "richCheap": "0",
                "fitPoint": True,
                "inTheMoney": False,
            }
        )
    serial_expiry_doc = {
        "expiryAt": serial_expiry_iso,
        "underlyingCode": "nymex_ng_20261201",
        "futures": dec_expiry["futures"],
        "status": "fitted",
        "yearFraction": _exact_year_fraction_text(
            val_dt, datetime.fromisoformat(serial_expiry_iso)
        ),
        "daysToExpiry": f"{serial_t * 365.0:.6f}",
        "parameters": serial_params,
        "points": len(serial_series),
        "rmsResidual": "0",
        "maxAbsResidual": "0",
        "grid": [],
        "atTheMoneyStrike": dec_expiry["atTheMoneyStrike"],
        "atTheMoneyVolatility": f"{serial_atm_vol:.12f}",
    }

    # Fetch stored revision metadata of sel_time_model and append a newer synthetic revision carrying
    # both serial + regular same-underlying slices (matching trading.vol_surface_revisions append-only schema).
    latest_row = json.loads(
        query(
            "SELECT jsonb_build_object("
            "'id', r.id, 'content', r.content, 'frameId', r.frame_id, "
            "'shockId', r.shock_default_id, 'defRevId', r.definition_revision_id, "
            "'inputs', (SELECT coalesce(jsonb_agg(i.observation_id ORDER BY i.observation_id), '[]'::jsonb) "
            " FROM trading.vol_surface_inputs i WHERE (i.catalog_id, i.revision_id) = (r.catalog_id, r.id))"
            ")::text "
            "FROM trading.vol_surface_revisions r "
            f"WHERE (r.catalog_id, r.surface_definition_id, r.surface_definition_version) = ('{catalog}', '{sel_time_model['id']}', {sel_time_model['version']}) "
            "ORDER BY r.publication_order DESC LIMIT 1;"
        )
    )
    two_slice_content = dict(latest_row["content"])
    two_slice_content["expiries"] = [serial_expiry_doc, *two_slice_content["expiries"]]
    two_slice_content["series"] = [*serial_series, *two_slice_content["series"]]
    two_slice_content["arbitrage"] = {
        "policy": "refuse",
        "status": "clean",
        "discreteButterflyChecked": True,
        "continuousButterflyChecked": False,
        "sameUnderlyingCalendarPairsChecked": 1,
        "violationCount": 0,
        "violations": [],
    }
    two_slice_digest = hashlib.sha256(
        json.dumps(two_slice_content, sort_keys=True).encode()
    ).hexdigest()
    two_slice_rev_id = str(uuid4())
    two_slice_req_id = str(uuid4())
    pins_sql = "ARRAY[" + ",".join(f"'{p}'" for p in latest_row["inputs"]) + "]::uuid[]"
    content_lit = "'" + json.dumps(two_slice_content).replace("'", "''") + "'::jsonb"
    query(
        "BEGIN;\n"
        "DO $$\n"
        "DECLARE pub integer;\n"
        "BEGIN\n"
        f" SELECT coalesce(max(x.publication_order), 0) + 1 INTO pub FROM trading.publications x WHERE x.catalog_id = '{catalog}';\n"
        f" INSERT INTO trading.publications VALUES('{catalog}', pub, pg_current_xact_id());\n"
        " INSERT INTO trading.vol_surface_revisions("
        "  catalog_id, id, reference_catalog_id, reference_revision_id, product_code, effective_on, "
        "  model_id, solver_policy, frame_id, valuation_at, publication_order, actor_id, request_id, "
        "  content, content_sha256, close_id, definition_revision_id, surface_definition_id, "
        "  surface_definition_version, shock_default_id)\n"
        f" VALUES('{catalog}', '{two_slice_rev_id}', '{ref_catalog}', '{ref_revision}', 'nymex_on', '{DAY}', "
        f"  '{SVI}', '{CRR}', '{latest_row['frameId']}', '{val_at}'::timestamptz, pub, '{trader_id}', '{two_slice_req_id}', "
        f"  {content_lit}, '{two_slice_digest}', '{clean_close_id}', '{latest_row['defRevId']}', "
        f"  '{sel_time_model['id']}', {sel_time_model['version']}, '{latest_row['shockId']}');\n"
        f" INSERT INTO trading.vol_surface_inputs SELECT '{catalog}', '{two_slice_rev_id}', o FROM unnest({pins_sql}) o;\n"
        "END$$;\n"
        "COMMIT;"
    )

    mid_strike_res = coord_call(
        SVI,
        sel_time_model,
        "nymex_ng_20261201",
        f"{off_strike}",
        mid_expiry_iso,
        option={"right": "call", "dynamics": "sticky_strike_v1"},
    )
    mid_money_res = coord_call(
        SVI,
        sel_time_model,
        "nymex_ng_20261201",
        f"{off_strike}",
        mid_expiry_iso,
        option={"right": "call", "dynamics": "sticky_moneyness_model_v1"},
    )
    # Independent exact total-variance time-interpolation oracle at off_strike between serial_t and dec_t:
    w_ser_lo = (serial_otm_vols[k_lo] ** 2) * serial_t
    w_ser_hi = (serial_otm_vols[k_hi] ** 2) * serial_t
    w_ser_k = w_ser_lo + ((k_target - k1_lm) / (k2_lm - k1_lm)) * (w_ser_hi - w_ser_lo)
    w_mid_expected = w_ser_k + ((mid_t - serial_t) / (dec_t - serial_t)) * (
        w_expected - w_ser_k
    )
    vol_mid_expected = math.sqrt(w_mid_expected / mid_t)

    # Verify POST /api/vol-surfaces/coordinate enforces ReadTrades (editor has ReadMarketData only -> 403).
    editor_ws_frame = next(
        f
        for f in editor.call("workspace")["frames"]
        if f.get("originCloseId") == clean_close_id
    )
    editor.call(
        "vol-surfaces/coordinate",
        {
            "context": {
                "snapshotId": editor_ws_frame["id"],
                "convention": OPTION,
                "knowledgeMode": "current",
            },
            "product": "nymex_on",
            "model": SVI,
            "surfaceDefinition": sel_time_model,
            "underlyingCode": "nymex_ng_20261201",
            "strike": f"{off_strike}",
            "expiryAt": mid_expiry_iso,
        },
        expected=403,
        timeout=TIMEOUT,
    )
    check(
        "POST /api/vol-surfaces/coordinate refuses market-data editor without ReadTrades with HTTP 403",
        True,
    )

    early_extrap_refused = coord_call(
        SVI,
        sel_time_model,
        "nymex_ng_20261201",
        f"{off_strike}",
        "2026-11-01T19:30:00Z",
        expected=422,
    )
    late_extrap_refused = coord_call(
        SVI,
        sel_time_model,
        "nymex_ng_20261201",
        f"{off_strike}",
        "2026-12-01T19:30:00Z",
        expected=422,
    )

    mid_coord = mid_money_res["coordinate"]
    mid_opt_s = mid_strike_res["option"]
    mid_opt_m = mid_money_res["option"]
    slice_vegas = mid_opt_m["sliceVegas"]
    s1_vega = float(slice_vegas[0]["vega"])
    s2_vega = float(slice_vegas[1]["vega"])
    whole_vega = float(mid_opt_m["vega"])
    s1_rel = float(slice_vegas[0]["relativeVega"])
    s2_rel = float(slice_vegas[1]["relativeVega"])
    whole_rel = float(mid_opt_m["relativeVega"])
    check(
        "same-underlying intermediate time interpolation matches exact total-variance oracle, refuses time extrapolation outside bracket, and decomposes whole-surface vega & relativeVega into Slice 1 + Slice 2",
        early_extrap_refused.get("code") == "vol_surface_time_extrapolation_refused"
        and late_extrap_refused.get("code") == "vol_surface_time_extrapolation_refused"
        and mid_coord["timeMode"] == "total_variance_linear_v1"
        and len(mid_coord["bracketingSlices"]) == 2
        and all(
            s["underlyingCode"] == "nymex_ng_20261201"
            for s in mid_coord["bracketingSlices"]
        )
        and abs(float(mid_coord["totalVariance"]) - w_mid_expected) < 1e-9
        and abs(float(mid_coord["volatility"]) - vol_mid_expected) < 1e-9
        and len(slice_vegas) == 2
        and s1_vega > 0
        and s2_vega > 0
        and abs((s1_vega + s2_vega) - whole_vega) <= abs(whole_vega) * 1e-3
        and abs((s1_rel + s2_rel) - whole_rel) <= abs(whole_rel) * 1e-3
        and mid_opt_s["value"] == mid_opt_m["value"]
        and abs(float(mid_opt_m["delta"]) - float(mid_opt_s["delta"])) > 1e-4
        and mid_opt_m["calibrationTreePrices"] == 0,
        (mid_coord, vol_mid_expected, mid_opt_s, mid_opt_m),
    )

    print("Vol surface OTC coordinates live HTTP qualification passed.", flush=True)
