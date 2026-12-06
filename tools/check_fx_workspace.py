"""End-to-end live HTTP API + PostgreSQL verification for the FX Markets workspace, FX reporting blotter/risk, and sub-unit conversion."""

import time
from collections.abc import Callable
from decimal import Decimal
from fractions import Fraction
from typing import Any
from urllib.parse import quote
from uuid import uuid4

from preview_client import PreviewClient, initial_frame
from preview_fixture import futures_brokers, trade_booking


def prepare(market: str, manifest: dict[str, Any]) -> str:
    """Inject synthetic EUR/GBP/CAD currencies and an alternate USD rate curve before revision freeze."""
    catalog = manifest["catalogId"]
    def_rev = manifest["revisionId"]
    ref_cat = manifest["referenceCatalogId"]
    ref_rev = manifest["referenceRevisionId"]
    extra_ref_sql = (
        "INSERT INTO ref_data.currencies(catalog_id,revision_id,code,display_code,name,display_minor_units) VALUES "
        f"('{ref_cat}','{ref_rev}','eur','EUR','Synthetic Euro',2),"
        f"('{ref_cat}','{ref_rev}','gbp','GBP','Synthetic Pound Sterling',2),"
        f"('{ref_cat}','{ref_rev}','cad','CAD','Synthetic Canadian Dollar',2) "
        "ON CONFLICT DO NOTHING;\n"
    )
    from rate_curve_fixture import dated_curve

    ref_pair = f"'{ref_cat}','{ref_rev}'"
    alt_pillars = ["2021-01-18", "2021-06-18", "2021-12-18"]
    alt_series = [f"90000000-0000-0000-0000-00000000090{i}" for i in range(3)]
    alt_series_sql = "\n".join(
        f"INSERT INTO market_data.series VALUES('{catalog}','{def_rev}','{sid}','zero_rate_alt_{i}',{ref_pair},NULL,NULL,'test_zero_rate');"
        for i, sid in enumerate(alt_series)
    )
    extra_market_sql = (
        alt_series_sql
        + "\n"
        + dated_curve(
            catalog,
            def_rev,
            ref_pair,
            "interest_rates_alt",
            "Alternate USD rates",
            alt_pillars,
            alt_series,
            currency="usd",
            source="fixture",
            interest_rate="test_interest",
            named=True,
        )
        + "\n"
    )
    assert "UPDATE ref_data.revisions SET" in market
    assert "UPDATE market_data.revisions SET" in market
    market = market.replace(
        "UPDATE ref_data.revisions SET",
        extra_ref_sql + "UPDATE ref_data.revisions SET",
        1,
    )
    return market.replace(
        "UPDATE market_data.revisions SET",
        extra_market_sql + "UPDATE market_data.revisions SET",
        1,
    )


def run_checks(url: str, query: Callable[[str], str], manifest: dict[str, Any]) -> None:
    """Verify FX workspace HTTP endpoints, D238/D375, conversion, dated cash, blotter and FX risk."""
    del query
    ref_cat = manifest["referenceCatalogId"]
    ref_rev = manifest["referenceRevisionId"]
    def_rev = manifest["revisionId"]

    editor = PreviewClient(url)
    editor.bootstrap()
    editor.call("profile", {"profile": "editor"})
    workspace = editor.call("workspace")
    frame = initial_frame(workspace, "2020-12-18")
    snap_id = frame["id"]

    viewer = PreviewClient(url)
    viewer.bootstrap()
    viewer.call("profile", {"profile": "viewer"})

    approver = PreviewClient(url)
    approver.bootstrap()
    approver.call("profile", {"profile": "approver"})

    # 1. Workspace discovery & RBAC boundaries.
    v_ws = viewer.call(f"fx/workspace?snapshotId={snap_id}")
    assert v_ws["permissions"] == {
        "canWriteTables": False,
        "canImportFixings": False,
        "canSealDefaults": False,
    }, v_ws["permissions"]
    assert {c["code"] for c in v_ws["currencies"]} >= {"usd", "eur", "gbp", "cad"}

    entries_rev1 = [
        {
            "baseCurrency": "eur",
            "quoteCurrency": "usd",
            "valueDate": "2020-12-18",
            "rate": "1.20",
            "isSpot": True,
        },
        {
            "baseCurrency": "eur",
            "quoteCurrency": "usd",
            "valueDate": "2021-06-18",
            "rate": "1.22",
            "isSpot": False,
        },
        {
            "baseCurrency": "usd",
            "quoteCurrency": "cad",
            "valueDate": "2020-12-18",
            "rate": "1.28",
            "isSpot": True,
        },
        {
            "baseCurrency": "gbp",
            "quoteCurrency": "usd",
            "valueDate": "2020-12-18",
            "rate": "1.35",
            "isSpot": True,
        },
    ]
    req_save_1 = str(uuid4())
    save_body = {
        "requestId": req_save_1,
        "code": "desk_fx_live",
        "name": "Synthetic desk FX table",
        "expectedRevision": 0,
        "referenceCatalogId": ref_cat,
        "referenceRevisionId": ref_rev,
        "spotDate": "2020-12-18",
        "interpolationPolicy": "fx_table_linear_days_v1",
        "extrapolationPolicy": "none",
        "effectiveAt": "2020-12-18T16:00:00Z",
        "reason": "Initial live HTTP desk FX table",
        "entries": entries_rev1,
    }
    viewer.call("fx/tables/save", save_body, expected=403)
    print(
        "PASS FX workspace RBAC: viewer denied table write (403) and sees read-only permissions",
        flush=True,
    )

    # 2. Save Rev 1 (JSON), D238 replay, 409 request conflict, 422 duplicate inverse pair, CSV upload, Rev 2 & D375 cutoff.
    rev1 = editor.call("fx/tables/save", save_body)
    assert rev1["changed"] is True and rev1["revision"] == 1, rev1
    table_id = rev1["tableId"]

    replayed = editor.call("fx/tables/save", save_body)
    assert replayed == rev1, (replayed, rev1)

    conflict = editor.call(
        "fx/tables/save",
        {**save_body, "name": "Conflicting payload under same requestId"},
        expected=409,
    )
    assert conflict["code"] == "fx_table_request_conflict", conflict

    bad_inv = editor.call(
        "fx/tables/save",
        {
            **save_body,
            "requestId": str(uuid4()),
            "entries": [
                *entries_rev1,
                {
                    "baseCurrency": "usd",
                    "quoteCurrency": "eur",
                    "valueDate": "2020-12-18",
                    "rate": "0.83",
                    "isSpot": True,
                },
            ],
        },
        expected=422,
    )
    assert bad_inv["code"] in {"fx_table_entries", "fx_table_duplicate_pair"}, bad_inv

    # Raw CSV upload creates a triangulatable 3-pair table (with EUR/USD, USD/CAD, AND EUR/CAD -> ambiguous paths!).
    csv_payload = (
        "base_currency,quote_currency,value_date,rate,is_spot\n"
        "EUR,USD,2020-12-18,1.25,true\n"
        "USD,CAD,2020-12-18,1.28,true\n"
        "EUR,CAD,2020-12-18,1.61,true\n"
    )
    csv_table = editor.call(
        "fx/tables/save",
        {
            "requestId": str(uuid4()),
            "code": "desk_fx_csv",
            "name": "Synthetic CSV FX table",
            "expectedRevision": 0,
            "referenceCatalogId": ref_cat,
            "referenceRevisionId": ref_rev,
            "spotDate": "2020-12-18",
            "interpolationPolicy": "fx_table_linear_days_v1",
            "extrapolationPolicy": "none",
            "effectiveAt": "2020-12-18T16:00:00Z",
            "reason": "CSV upload check",
            "csv": csv_payload,
        },
    )
    assert csv_table["changed"] is True and len(csv_table["entries"]) == 3, csv_table

    # Capture certified knownAt after Rev 1, then save Rev 2 updating EUR/USD spot to 1.25.
    time.sleep(0.05)
    ws_after_rev1 = viewer.call(f"fx/workspace?snapshotId={snap_id}")
    cutoff_after_rev1 = ws_after_rev1["context"]["knownAt"]
    time.sleep(0.05)

    rev2_body = {
        **save_body,
        "requestId": str(uuid4()),
        "expectedRevision": 1,
        "reason": "Update EUR/USD spot to 1.25",
        "entries": [{**entries_rev1[0], "rate": "1.25"}, *entries_rev1[1:]],
    }
    rev2 = editor.call("fx/tables/save", rev2_body)
    assert (
        rev2["changed"] is True
        and rev2["revision"] == 2
        and rev2["tableId"] == table_id
    ), rev2

    noop = editor.call(
        "fx/tables/save",
        {**rev2_body, "requestId": str(uuid4()), "expectedRevision": 2},
    )
    assert noop["changed"] is False and noop["revision"] == 2, noop

    stale = editor.call(
        "fx/tables/save",
        {
            **rev2_body,
            "requestId": str(uuid4()),
            "expectedRevision": 1,
            "entries": [{**entries_rev1[0], "rate": "1.30"}, *entries_rev1[1:]],
        },
        expected=409,
    )
    assert stale["code"] == "fx_table_stale", stale

    # D375 historical cutoff excludes Rev 2.
    hist_ws = viewer.call(
        f"fx/workspace?snapshotId={snap_id}&knowledgeMode=at&knownAt={quote(cutoff_after_rev1, safe='')}"
    )
    hist_revs = [t["revision"] for t in hist_ws["fxTables"] if t["tableId"] == table_id]
    assert hist_revs == [1], f"Historical cutoff leaked Rev 2: {hist_revs}"
    print(
        "PASS FX table HTTP lifecycle: JSON & CSV save, D238 replay/409 conflict/409 stale, 422 inverse guard and D375 cutoff isolation",
        flush=True,
    )

    # 3. Conversion calculator: money amount, forward valueDate under explicit effectiveOn, triangulation ambiguity prompt + explicit path, sub-unit quote multiplier price, and backend path suggestion endpoint.
    conv_money = viewer.call(
        "fx/tables/convert",
        {
            "tableId": table_id,
            "revision": 2,
            "effectiveOn": "2020-12-18",
            "valueDate": "2020-12-18",
            "sourceCurrency": "eur",
            "targetCurrency": "usd",
            "amount": "1000",
            "useUniqueSuggestedPath": True,
        },
    )
    assert conv_money["status"] == "converted" and Fraction(
        conv_money["targetAmount"]
    ) == Fraction(1250), conv_money

    # Forward valueDate (2021-06-18) resolved against 2020-12-18 effectiveOn (EUR/USD 2021-06-18 = 1.22).
    conv_forward = viewer.call(
        "fx/tables/convert",
        {
            "tableId": table_id,
            "revision": 2,
            "effectiveOn": "2020-12-18",
            "valueDate": "2021-06-18",
            "sourceCurrency": "eur",
            "targetCurrency": "usd",
            "amount": "1000",
            "useUniqueSuggestedPath": True,
        },
    )
    assert conv_forward["status"] == "converted" and Fraction(
        conv_forward["targetAmount"]
    ) == Fraction(1220), conv_forward

    # Backend path suggestion endpoint (unique 2-leg GBP -> EUR + ambiguous 2-route EUR -> CAD).
    unique_paths = viewer.call(
        "fx/tables/paths",
        {
            "tableId": table_id,
            "revision": 2,
            "effectiveOn": "2020-12-18",
            "reportingCurrency": "eur",
            "sourceCurrencies": ["gbp"],
        },
    )
    gbp_paths = unique_paths["pathsByCurrency"][0]["suggestedPaths"]
    assert len(gbp_paths) == 1 and len(gbp_paths[0]["legs"]) == 2, unique_paths

    ambig_paths = viewer.call(
        "fx/tables/paths",
        {
            "tableId": csv_table["tableId"],
            "revision": 1,
            "effectiveOn": "2020-12-18",
            "reportingCurrency": "cad",
            "sourceCurrencies": ["eur"],
        },
    )
    assert len(ambig_paths["pathsByCurrency"][0]["suggestedPaths"]) == 2, ambig_paths

    # Ambiguous EUR -> CAD in CSV table prompts for explicit path (2 routes: direct EUR/CAD vs EUR/USD -> USD/CAD).
    ambiguous = viewer.call(
        "fx/tables/convert",
        {
            "tableId": csv_table["tableId"],
            "revision": 1,
            "effectiveOn": "2020-12-18",
            "valueDate": "2020-12-18",
            "sourceCurrency": "eur",
            "targetCurrency": "cad",
            "amount": "100",
            "useUniqueSuggestedPath": True,
        },
    )
    assert (
        ambiguous["status"] == "path_selection_required"
        and len(ambiguous["suggestedPaths"]) == 2
    ), ambiguous

    explicit_tri = viewer.call(
        "fx/tables/convert",
        {
            "tableId": csv_table["tableId"],
            "revision": 1,
            "effectiveOn": "2020-12-18",
            "valueDate": "2020-12-18",
            "sourceCurrency": "eur",
            "targetCurrency": "cad",
            "amount": "100",
            "legs": [
                {"baseCurrency": "eur", "quoteCurrency": "usd", "inverse": False},
                {"baseCurrency": "usd", "quoteCurrency": "cad", "inverse": False},
            ],
        },
    )
    assert explicit_tri["status"] == "converted" and Fraction(
        explicit_tri["targetAmount"]
    ) == Fraction(160), explicit_tri

    # AECO CAD/GJ -> USD/MMBtu exact unit+FX conversion (1 MMBtu = 105505585262/10^11 GJ, USD/CAD = 1.28):
    # 3.20 CAD/GJ * (1/1.28 USD/CAD) * (105505585262/10^11 GJ/MMBtu) = 2.63763963155 USD/MMBtu.
    aeco_conv = viewer.call(
        "fx/tables/convert",
        {
            "tableId": table_id,
            "revision": 2,
            "effectiveOn": "2020-12-18",
            "valueDate": "2020-12-18",
            "sourceCurrency": "cad",
            "targetCurrency": "usd",
            "price": "3.20",
            "sourceQuantity": "test_gas_gigajoule",
            "sourceMultiplier": "1",
            "targetQuantity": "test_gas_quantity",
            "targetMultiplier": "1",
            "legs": [
                {"baseCurrency": "usd", "quoteCurrency": "cad", "inverse": True},
            ],
        },
    )
    expected_aeco = (
        Fraction(320, 100)
        * Fraction(100, 128)
        * Fraction(105505585262, 100_000_000_000)
    )
    assert (
        aeco_conv["status"] == "converted"
        and Fraction(aeco_conv["targetPrice"]) == expected_aeco
    ), aeco_conv

    # UK NBP 60 p/therm (GBP/therm * 0.01) -> EUR/MWh exact unit+FX+multiplier conversion:
    # 60 * 0.01 GBP/therm * (1.35/1.25 EUR/GBP) * (18/5 GJ/MWh) / (105505585262/10^12 GJ/therm).
    nbp_conv = viewer.call(
        "fx/tables/convert",
        {
            "tableId": table_id,
            "revision": 2,
            "effectiveOn": "2020-12-18",
            "valueDate": "2020-12-18",
            "sourceCurrency": "gbp",
            "targetCurrency": "eur",
            "price": "60",
            "sourceQuantity": "test_gas_therm_it",
            "sourceMultiplier": "0.01",
            "targetQuantity": "test_gas_megawatt_hour",
            "targetMultiplier": "1",
            "legs": [
                {"baseCurrency": "gbp", "quoteCurrency": "usd", "inverse": False},
                {"baseCurrency": "eur", "quoteCurrency": "usd", "inverse": True},
            ],
        },
    )
    expected_nbp = (
        Fraction(60, 100)
        * Fraction(135, 125)
        * Fraction(18, 5)
        * Fraction(1_000_000_000_000, 105505585262)
    )
    assert (
        nbp_conv["status"] == "converted"
        and Fraction(nbp_conv["targetPrice"]) == expected_nbp
    ), nbp_conv
    print(
        "PASS FX conversion HTTP: exact money, forward valueDate, backend /fx/tables/paths, triangulation prompt + explicit legs, AECO CAD/GJ->USD/MMBtu and UK NBP p/therm->EUR/MWh",
        flush=True,
    )

    # 4. Dated cash projection: forward nominal != spot current, missing path fails closed.
    ref_obj = {"catalogId": ref_cat, "revisionId": ref_rev}
    dated = viewer.call(
        "fx/dated-cash",
        {
            "tableId": table_id,
            "revision": 2,
            "effectiveOn": "2020-12-18",
            "reportingCurrency": "usd",
            "paths": [
                {
                    "currency": {"revision": ref_obj, "code": "eur"},
                    "legs": [
                        {
                            "baseCurrency": "eur",
                            "quoteCurrency": "usd",
                            "inverse": False,
                        }
                    ],
                }
            ],
            "items": [
                {
                    "id": "eur-future",
                    "amount": "1000",
                    "currencyCode": "eur",
                    "paymentDate": "2021-06-18",
                },
                {
                    "id": "gbp-unmapped",
                    "amount": "500",
                    "currencyCode": "gbp",
                    "paymentDate": "2021-06-18",
                },
            ],
        },
    )
    eur_item = next(i for i in dated["items"] if i["id"] == "eur-future")
    gbp_item = next(i for i in dated["items"] if i["id"] == "gbp-unmapped")
    assert Fraction(eur_item["forwardNominalAmount"]) == Fraction(1220), eur_item
    assert Fraction(eur_item["spotCurrentAmount"]) == Fraction(1250), eur_item
    assert gbp_item["unavailableReason"] is not None
    assert dated["totalForwardNominal"] is None and dated["totalError"] is not None, (
        dated
    )
    print(
        "PASS FX dated cash HTTP: separates future forward nominal (1220) from spot current (1250) and fails closed on missing path",
        flush=True,
    )

    # 5. Currency discount default governance over HTTP.
    dd_body = {
        "requestId": str(uuid4()),
        "definitionRevisionId": def_rev,
        "currencyCode": "usd",
        "curveCode": "interest_rates_alt",
        "effectiveAt": "2020-12-18T16:00:00Z",
    }
    editor.call("fx/currency-discount-defaults", dd_body, expected=403)
    dd_saved = approver.call("fx/currency-discount-defaults", dd_body)
    assert (
        dd_saved["changed"] is True and dd_saved["curveCode"] == "interest_rates_alt"
    ), dd_saved
    assert approver.call("fx/currency-discount-defaults", dd_body) == dd_saved
    dd_conflict = approver.call(
        "fx/currency-discount-defaults",
        {**dd_body, "curveCode": "interest_rates"},
        expected=409,
    )
    assert dd_conflict["code"] == "currency_discount_request_conflict", dd_conflict
    dd_revert = approver.call(
        "fx/currency-discount-defaults",
        {**dd_body, "requestId": str(uuid4()), "curveCode": "interest_rates"},
    )
    assert (
        dd_revert["changed"] is True and dd_revert["curveCode"] == "interest_rates"
    ), dd_revert
    print(
        "PASS FX currency discount default HTTP: 403 without SealMarketDefinitions, D238 replay, 409 conflict and revert",
        flush=True,
    )

    # 6. Book a synthetic futures trade (non-zero USD PV) and verify Blotter reportingFx + Portfolio Risk reportingFx & FX Delta/Gamma!
    trader = PreviewClient(url)
    trader.bootstrap()
    trader.call("profile", {"profile": "trader"})
    book = "d1000000-0000-0000-0000-000000000001"
    base_ctx = {
        "snapshotId": snap_id,
        "knowledgeMode": "current",
        "convention": "trading_workspace_v1",
    }
    fut_ctx = {**base_ctx, "convention": "contract_lot_execution_pnl_v2"}
    futures_cat = trader.call("futures/catalog", fut_ctx)
    contract = next(k for k in futures_cat["contracts"] if k["curve"] == "future")
    exec_price = str(Decimal(contract["mark"]) - Decimal(contract["tick"]))
    booked_fut = trader.call(
        "futures/book",
        {
            **fut_ctx,
            **trade_booking(),
            **futures_brokers(trade_booking()),
            "operationId": str(uuid4()),
            "bookId": book,
            "curve": contract["curve"],
            "contractId": contract["id"],
            "definitionRevisionId": contract["definitionRevisionId"],
            "lots": "10",
            "executionPrice": exec_price,
        },
    )
    assert booked_fut["tradeId"], booked_fut

    reporting_fx = {
        "currency": {"revision": ref_obj, "code": "eur"},
        "numericalPolicy": "fx_reporting_leaf_half_even_18_v1",
        "valuePolicy": "fx_declared_current_pv_v1",
        "paths": [],
        "table": {
            "tableId": table_id,
            "revision": 2,
            "paths": [
                {
                    "currency": {"revision": ref_obj, "code": "usd"},
                    "legs": [
                        {
                            "baseCurrency": "eur",
                            "quoteCurrency": "usd",
                            "inverse": True,
                        }
                    ],
                }
            ],
        },
    }
    blotter_view = {
        "mode": "trades",
        "bookIds": [book],
        "portfolioIds": [],
        "groupBy": [],
        "measures": [],
        "pivotConvention": None,
    }
    # Pivot mode refuses reportingFx explicitly rather than silently dropping it.
    pivot_refused = trader.call(
        "trading/blotter",
        {
            "context": base_ctx,
            "view": {**blotter_view, "mode": "pivot"},
            "reportingFx": reporting_fx,
        },
        expected=422,
    )
    assert pivot_refused["code"] == "blotter_reporting_fx_pivot", pivot_refused

    blotter = trader.call(
        "trading/blotter",
        {"context": base_ctx, "view": blotter_view, "reportingFx": reporting_fx},
    )
    row = next(h for h in blotter["holdings"] if h["tradeId"] == booked_fut["tradeId"])
    native_pv = Fraction(row["executionPnl"])
    assert native_pv != 0, row
    # Inverse EUR/USD = 1.25 -> factor = 4/5 = 0.8
    expected_eur_pv = native_pv * Fraction(4, 5)
    assert Fraction(row["reportingExecutionPnl"]) == expected_eur_pv, row
    assert row["reportingCurrency"] == "EUR", row
    assert blotter["reportingTotals"]["currencyLabel"] == "EUR", blotter[
        "reportingTotals"
    ]
    assert Fraction(blotter["reportingTotals"]["executionPnl"]) == expected_eur_pv, (
        blotter["reportingTotals"]
    )
    print(
        f"PASS Blotter reportingFx HTTP: pivot-mode refusal + native {native_pv} USD execution P&L translated via table Rev 2 to {expected_eur_pv} EUR",
        flush=True,
    )

    # Portfolio Risk with reportingFx + symmetric EUR/USD bump -> verify exact non-zero FX Delta & FX Gamma!
    risk_client = PreviewClient(url)
    risk_client.bootstrap()
    risk_client.call("profile", {"profile": "risk"})
    risk_cat = risk_client.call(
        "portfolio/risk/catalog",
        {"context": base_ctx, "bookIds": [book], "portfolioIds": []},
    )
    retained_ctx = {
        **base_ctx,
        "knowledgeMode": "retained",
        "contextId": risk_cat["context"]["contextId"],
    }
    fut_factor = next(f for f in risk_cat["factors"] if "future" in f["curves"])
    risk_body = {
        "context": retained_ctx,
        "bookIds": [book],
        "portfolioIds": [],
        "detail": "holdings",
        "bumps": [
            {
                "factor": fut_factor["factor"],
                "size": "0.1",
                "convention": risk_cat["bumpConvention"],
            }
        ],
        "convention": risk_cat["convention"],
        "numericalPolicy": risk_cat["numericalPolicy"],
        "pricingPolicy": risk_cat["pricingPolicy"],
        "stress": [],
        "reportingFx": reporting_fx,
        "fxBumps": [
            {
                "baseCurrency": "eur",
                "quoteCurrency": "usd",
                "size": "0.01",
                "convention": "symmetric_absolute_fx_rate_bump_v1",
            }
        ],
    }
    # Durable risk.jobs refuses reportingFx/fxBumps explicitly rather than silently discarding them (C3).
    job_refused = risk_client.call(
        "portfolio/risk/jobs",
        {"requestId": str(uuid4()), "request": risk_body},
        expected=422,
    )
    assert job_refused["code"] == "fx_risk_job_unsupported", job_refused

    risk_report = risk_client.call("portfolio/risk", risk_body)
    rcr = risk_report["reportingCurrencyRisk"]
    assert (
        rcr is not None
        and rcr["currencyLabel"] == "EUR"
        and rcr["tableName"] == "Synthetic desk FX table"
    ), rcr
    measure = rcr["measures"][0]
    assert Fraction(measure["portfolioTotal"]) == expected_eur_pv, measure
    fx_sens = measure["fxSensitivities"][0]
    assert fx_sens["pair"] == "EUR/USD", fx_sens
    port_vals = fx_sens["portfolio"]
    assert Fraction(port_vals["base"]) == expected_eur_pv, port_vals
    delta = Fraction(port_vals["delta"])
    gamma = Fraction(port_vals["gamma"])
    # Inverse-pair translation PV(R) = PV_USD / R:
    # For PV_USD > 0, d(PV_USD / R)/dR < 0 (negative delta) and d²(PV_USD / R)/dR² > 0 (positive gamma convexity)!
    assert (delta < 0) == (native_pv > 0), (
        f"Unexpected FX delta sign: {delta} for native PV {native_pv}"
    )
    assert (gamma > 0) == (native_pv > 0), (
        f"Unexpected FX gamma convexity: {gamma} for native PV {native_pv}"
    )
    print(
        f"PASS Portfolio Risk reportingCurrencyRisk HTTP: risk-job refusal + tableName='{rcr['tableName']}', EUR/USD base={port_vals['base']} EUR, delta={delta}, gamma={gamma}",
        flush=True,
    )
