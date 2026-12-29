"""PostgreSQL 19 migration upgrade and live HTTP/Risk/Worker verification for Slice 3 ISO FTR options, ARRs, bids, and credit (D567)."""

from __future__ import annotations

import hashlib
import time
from collections.abc import Callable
from datetime import UTC, datetime, timedelta
from fractions import Fraction
from pathlib import Path
from typing import Any
from uuid import uuid4

ROOT = Path(__file__).resolve().parents[1]
MIGRATION = "0533_iso_ftr_options_arrs_bids_credit.sql"

OPERATIONAL_TABLES = (
    ("trading", "iso_ftr_option_sides"),
    ("trading", "iso_ftr_option_instruments"),
    ("trading", "iso_ftr_option_memberships"),
    ("trading", "iso_ftr_option_trade_revisions"),
    ("settlement_data", "iso_billing_determinants"),
    ("trading", "iso_arr_sides"),
    ("trading", "iso_arr_instruments"),
    ("trading", "iso_arr_allocations"),
    ("trading", "iso_arr_conversions"),
    ("trading", "iso_auction_bid_portfolios"),
    ("trading", "iso_auction_bids"),
    ("trading", "iso_slice3_requests"),
)

RUNTIME_DEFINER_FUNCTIONS = (
    ("security", "iso_slice3_check_request"),
    ("security", "iso_ftr_book_option"),
    ("security", "iso_ftr_record_billing_determinants"),
    ("security", "iso_arr_allocate"),
    ("security", "iso_arr_convert_to_ftr"),
    ("security", "iso_ftr_save_bid_portfolio"),
    ("security", "iso_ftr_read_bid_portfolios"),
    ("security", "iso_ftr_read_billing_determinants"),
)

RISK_WORKER_DEFINER_FUNCTIONS = (
    ("security", "iso_ftr_option_position_scope"),
    ("security", "read_iso_ftr_option_positions"),
    ("security", "read_iso_ftr_option_evidence"),
    ("security", "iso_arr_position_scope"),
    ("security", "read_iso_arr_positions"),
    ("security", "read_iso_arr_clearing_evidence"),
)

TRADES_VIEW: dict[str, Any] = {
    "mode": "trades",
    "bookIds": [],
    "portfolioIds": [],
    "groupBy": [],
    "measures": [],
    "pivotConvention": None,
}


def _sha256_hex(text: str) -> str:
    return hashlib.sha256(text.encode("utf-8")).hexdigest()


def _exact(value: str | float) -> Fraction:
    return Fraction(str(value))


def _expect_sql_error(query: Callable[[str], str], sql: str, needle: str) -> None:
    try:
        query(sql)
    except Exception as exc:
        if needle.lower() not in str(exc).lower():
            raise AssertionError(
                f"Expected SQL error containing '{needle}', got: {exc}"
            ) from exc
        return
    raise AssertionError(f"Expected SQL error containing '{needle}' for: {sql}")


def run_checks(
    url: str,
    query: Callable[[str], str],
    manifest: dict[str, Any],
    run_worker: Callable[[], None] | None = None,
) -> None:
    """Run live PostgreSQL 19 + HTTP + Blotter + RiskEngine + Margin + Worker E2E checks for Slice 3."""
    from check_iso_ftr import _seed_published_tou
    from preview_client import PreviewClient, initial_frame

    fixture_info = manifest.get("isoFtrFixture")
    assert fixture_info is not None, (
        "prepare_iso_ftr_fixture must run before seed_session_closes"
    )
    catalog_id: str = manifest["catalogId"]
    ref_cat: str = fixture_info["referenceCatalogId"]
    ref_rev: str = fixture_info["referenceRevisionId"]
    def_rev: str = fixture_info["definitionRevisionId"]
    contracts: dict[str, str] = fixture_info["contracts"]

    pjm_tou_prod = _seed_published_tou(
        query,
        catalog_id,
        ref_cat,
        ref_rev,
        "iso_pjm_5x16",
        "PJM 5x16 On-Peak",
        "iso_eastern",
        7,
        23,
        False,
    )
    ercot_tou_prod = _seed_published_tou(
        query,
        catalog_id,
        ref_cat,
        ref_rev,
        "iso_ercot_5x16",
        "ERCOT 5x16 On-Peak",
        "iso_central",
        6,
        22,
        False,
    )
    nyiso_tou_prod = _seed_published_tou(
        query,
        catalog_id,
        ref_cat,
        ref_rev,
        "iso_nyiso_5x16",
        "NYISO 5x16 On-Peak",
        "iso_eastern",
        7,
        23,
        False,
    )

    editor = PreviewClient(url)
    editor.bootstrap()
    editor.call("profile", {"profile": "editor"})

    trader = PreviewClient(url)
    trader.bootstrap()
    trader.call("profile", {"profile": "trader"})

    risk_client = PreviewClient(url)
    risk_client.bootstrap()
    risk_client.call("profile", {"profile": "risk"})

    viewer = PreviewClient(url)
    viewer.bootstrap()
    viewer.call("profile", {"profile": "viewer"})

    workspace = trader.call("workspace")
    dec18 = initial_frame(workspace, "2020-12-18")
    snap_id: str = dec18["id"]

    # 1. Seed ISO TOU classes, network models, pricing nodes (including ERCOT HU/LZ/RN), auctions, and marks
    pjm_tou = editor.call(
        "iso/tou-classes/save",
        {
            "requestId": str(uuid4()),
            "isoReferenceCatalogId": ref_cat,
            "isoReferenceRevisionId": ref_rev,
            "isoMarketCode": "pjm",
            "touClassCode": "on_peak_5x16",
            "displayName": "PJM 5x16 On-Peak",
            "touProductId": pjm_tou_prod,
            "touProductVersion": 1,
            "touSelection": "on_peak",
        },
    )
    ercot_tou = editor.call(
        "iso/tou-classes/save",
        {
            "requestId": str(uuid4()),
            "isoReferenceCatalogId": ref_cat,
            "isoReferenceRevisionId": ref_rev,
            "isoMarketCode": "ercot",
            "touClassCode": "on_peak_5x16",
            "displayName": "ERCOT 5x16 On-Peak",
            "touProductId": ercot_tou_prod,
            "touProductVersion": 1,
            "touSelection": "on_peak",
        },
    )
    nyiso_tou = editor.call(
        "iso/tou-classes/save",
        {
            "requestId": str(uuid4()),
            "isoReferenceCatalogId": ref_cat,
            "isoReferenceRevisionId": ref_rev,
            "isoMarketCode": "nyiso",
            "touClassCode": "on_peak_5x16",
            "displayName": "NYISO 5x16 On-Peak",
            "touProductId": nyiso_tou_prod,
            "touProductVersion": 1,
            "touSelection": "on_peak",
        },
    )

    pjm_model = editor.call(
        "iso/network-models/save",
        {
            "requestId": str(uuid4()),
            "isoReferenceCatalogId": ref_cat,
            "isoReferenceRevisionId": ref_rev,
            "isoMarketCode": "pjm",
            "modelCode": "PJM_SLICE3_MODEL",
            "effectiveFrom": "2020-01-01",
            "sourceCode": "iso_feed",
        },
    )
    ercot_model = editor.call(
        "iso/network-models/save",
        {
            "requestId": str(uuid4()),
            "isoReferenceCatalogId": ref_cat,
            "isoReferenceRevisionId": ref_rev,
            "isoMarketCode": "ercot",
            "modelCode": "ERCOT_SLICE3_MODEL",
            "effectiveFrom": "2020-01-01",
            "sourceCode": "iso_feed",
        },
    )
    nyiso_model = editor.call(
        "iso/network-models/save",
        {
            "requestId": str(uuid4()),
            "isoReferenceCatalogId": ref_cat,
            "isoReferenceRevisionId": ref_rev,
            "isoMarketCode": "nyiso",
            "modelCode": "NYISO_SLICE3_MODEL",
            "effectiveFrom": "2020-01-01",
            "sourceCode": "iso_feed",
        },
    )

    editor.call(
        "iso/nodes/save",
        {
            "requestId": str(uuid4()),
            "networkModelId": pjm_model["id"],
            "nodes": [
                {
                    "nodeCode": "NODE_A",
                    "externalNodeId": "50001",
                    "displayName": "PJM Node A",
                    "nodeKind": "hub",
                    "activeFrom": "2020-01-01",
                },
                {
                    "nodeCode": "NODE_C",
                    "externalNodeId": "50003",
                    "displayName": "PJM Node C",
                    "nodeKind": "hub",
                    "activeFrom": "2020-01-01",
                },
            ],
        },
    )
    editor.call(
        "iso/nodes/save",
        {
            "requestId": str(uuid4()),
            "networkModelId": ercot_model["id"],
            "nodes": [
                {
                    "nodeCode": "HB_WEST",
                    "externalNodeId": "HB_WEST",
                    "displayName": "ERCOT West Hub",
                    "nodeKind": "trading_hub",
                    "settlementPointType": "HU",
                    "activeFrom": "2020-01-01",
                },
                {
                    "nodeCode": "HB_HOUSTON",
                    "externalNodeId": "HB_HOUSTON",
                    "displayName": "ERCOT Houston Hub",
                    "nodeKind": "trading_hub",
                    "settlementPointType": "HU",
                    "activeFrom": "2020-01-01",
                },
                {
                    "nodeCode": "GEN_RN_1",
                    "externalNodeId": "GEN_RN_1",
                    "displayName": "ERCOT Synthetic Generator RN",
                    "nodeKind": "resource_node",
                    "settlementPointType": "RN",
                    "activeFrom": "2020-01-01",
                },
            ],
        },
    )
    editor.call(
        "iso/nodes/save",
        {
            "requestId": str(uuid4()),
            "networkModelId": nyiso_model["id"],
            "nodes": [
                {
                    "nodeCode": "NY_WEST",
                    "externalNodeId": "70001",
                    "displayName": "NYISO West Zone",
                    "nodeKind": "zone",
                    "activeFrom": "2020-01-01",
                },
                {
                    "nodeCode": "NY_HUDV",
                    "externalNodeId": "70002",
                    "displayName": "NYISO Hudson Valley",
                    "nodeKind": "zone",
                    "activeFrom": "2020-01-01",
                },
            ],
        },
    )

    pjm_auction = editor.call(
        "iso/auctions/save",
        {
            "requestId": str(uuid4()),
            "isoReferenceCatalogId": ref_cat,
            "isoReferenceRevisionId": ref_rev,
            "isoMarketCode": "pjm",
            "auctionKind": "monthly",
            "auctionCode": "PJM_2026_07_M",
            "roundNumber": 1,
            "deliveryFrom": "2026-07-01",
            "deliveryTo": "2026-08-01",
            "clearingKnownAtUtc": "2020-12-15T12:00:00Z",
            "status": "cleared",
        },
    )
    ercot_auction = editor.call(
        "iso/auctions/save",
        {
            "requestId": str(uuid4()),
            "isoReferenceCatalogId": ref_cat,
            "isoReferenceRevisionId": ref_rev,
            "isoMarketCode": "ercot",
            "auctionKind": "monthly",
            "auctionCode": "ERCOT_2026_07_M",
            "roundNumber": 1,
            "deliveryFrom": "2026-07-01",
            "deliveryTo": "2026-08-01",
            "clearingKnownAtUtc": "2020-12-15T12:00:00Z",
            "status": "cleared",
        },
    )
    nyiso_auction = editor.call(
        "iso/auctions/save",
        {
            "requestId": str(uuid4()),
            "isoReferenceCatalogId": ref_cat,
            "isoReferenceRevisionId": ref_rev,
            "isoMarketCode": "nyiso",
            "auctionKind": "monthly",
            "auctionCode": "NYISO_2026_07_M",
            "roundNumber": 1,
            "deliveryFrom": "2026-07-01",
            "deliveryTo": "2026-08-01",
            "clearingKnownAtUtc": "2020-12-15T12:00:00Z",
            "status": "cleared",
        },
    )

    cat0 = trader.call(
        f"iso/ftr/catalog?referenceCatalogId={ref_cat}&referenceRevisionId={ref_rev}"
    )
    nodes_by_code = {
        (n["isoMarketCode"], n["nodeCode"]): n["id"] for n in cat0["nodes"]
    }
    node_a = nodes_by_code[("pjm", "NODE_A")]
    node_c = nodes_by_code[("pjm", "NODE_C")]
    hb_west = nodes_by_code[("ercot", "HB_WEST")]
    hb_houston = nodes_by_code[("ercot", "HB_HOUSTON")]
    gen_rn = nodes_by_code[("ercot", "GEN_RN_1")]
    ny_west = nodes_by_code[("nyiso", "NY_WEST")]
    ny_hudv = nodes_by_code[("nyiso", "NY_HUDV")]

    # Upload PJM obligation nodal marks (for ARR valuation & MTA) + PJM option path mark
    editor.call(
        "iso/auctions/clearing-prices/import",
        {
            "requestId": str(uuid4()),
            "auctionId": pjm_auction["id"],
            "provenanceKind": "SyntheticFixture",
            "documentSha256": _sha256_hex("pjm-slice3-marks-v1"),
            "rows": [
                {
                    "touClassCode": "on_peak_5x16",
                    "rightType": "obligation",
                    "nodeId": node_a,
                    "clearingPrice": "2.00",
                    "priceUnitBasis": "per_mw_hour",
                    "currencyCode": "usd",
                },
                {
                    "touClassCode": "on_peak_5x16",
                    "rightType": "obligation",
                    "nodeId": node_c,
                    "clearingPrice": "6.00",
                    "priceUnitBasis": "per_mw_hour",
                    "currencyCode": "usd",
                },
                {
                    "touClassCode": "on_peak_5x16",
                    "rightType": "option",
                    "sourceNodeId": node_a,
                    "sinkNodeId": node_c,
                    "clearingPrice": "4.75",
                    "priceUnitBasis": "per_mw_hour",
                    "currencyCode": "usd",
                },
            ],
        },
    )
    # Upload ERCOT option path marks (per_mw_hour for HU->HU, per_mw_period for HU->RN)
    editor.call(
        "iso/auctions/clearing-prices/import",
        {
            "requestId": str(uuid4()),
            "auctionId": ercot_auction["id"],
            "provenanceKind": "SyntheticFixture",
            "documentSha256": _sha256_hex("ercot-slice3-marks-v1"),
            "rows": [
                {
                    "touClassCode": "on_peak_5x16",
                    "rightType": "option",
                    "sourceNodeId": hb_west,
                    "sinkNodeId": hb_houston,
                    "clearingPrice": "3.50",
                    "priceUnitBasis": "per_mw_hour",
                    "currencyCode": "usd",
                },
                {
                    "touClassCode": "on_peak_5x16",
                    "rightType": "option",
                    "sourceNodeId": hb_west,
                    "sinkNodeId": gen_rn,
                    "clearingPrice": "1056.00",
                    "priceUnitBasis": "per_mw_period",
                    "currencyCode": "usd",
                },
            ],
        },
    )

    books = cat0["books"]
    book1_id: str = books[0]["id"]
    book2_id: str = books[1]["id"]
    le = cat0["legalEntities"][0]
    cp = cat0["counterparties"][0]

    pjm_acct = editor.call(
        "iso/ftr/accounts/save",
        {
            "requestId": str(uuid4()),
            "isoReferenceCatalogId": ref_cat,
            "isoReferenceRevisionId": ref_rev,
            "isoMarketCode": "pjm",
            "legalEntityId": le["id"],
            "legalEntityRevision": le["revision"],
            "externalAccountId": "PJM-S3-01",
            "displayName": "Synthetic PJM Slice 3 Participant",
            "accountRole": "lse",
            "effectiveFrom": "2020-01-01",
        },
    )
    ercot_acct = editor.call(
        "iso/ftr/accounts/save",
        {
            "requestId": str(uuid4()),
            "isoReferenceCatalogId": ref_cat,
            "isoReferenceRevisionId": ref_rev,
            "isoMarketCode": "ercot",
            "legalEntityId": le["id"],
            "legalEntityRevision": le["revision"],
            "externalAccountId": "ERCOT-S3-01",
            "displayName": "Synthetic ERCOT Slice 3 CRRAH",
            "accountRole": "qse",
            "effectiveFrom": "2020-01-01",
        },
    )
    nyiso_acct = editor.call(
        "iso/ftr/accounts/save",
        {
            "requestId": str(uuid4()),
            "isoReferenceCatalogId": ref_cat,
            "isoReferenceRevisionId": ref_rev,
            "isoMarketCode": "nyiso",
            "legalEntityId": le["id"],
            "legalEntityRevision": le["revision"],
            "externalAccountId": "NYISO-S3-01",
            "displayName": "Synthetic NYISO Participant",
            "accountRole": "ftr_participant",
            "effectiveFrom": "2020-01-01",
        },
    )

    # 2. PJM Bachelier Option: D238 idempotency, D516 cross-book reuse, secondary short, refusals, & RiskEngine Gamma + Worker parity
    bachelier_req = {
        "requestId": str(uuid4()),
        "bookId": book1_id,
        "definitionRevisionId": def_rev,
        "isoReferenceCatalogId": ref_cat,
        "isoReferenceRevisionId": ref_rev,
        "isoMarketCode": "pjm",
        "isoAccountId": pjm_acct["accountId"],
        "sourceNodeId": node_a,
        "sinkNodeId": node_c,
        "touClassId": pjm_tou["id"],
        "deliveryFrom": "2026-07-01",
        "deliveryTo": "2026-08-01",
        "valuationPolicy": "bachelier_hourly_spread_option_v1",
        "optionSettlementPolicy": "standard_da_spread_option_v1",
        "volatilityInputMode": "nodal_normal_vol_with_correlation_v1",
        "actualRuleVersion": "pjm_da_normal_release_replay_v1",
        "billingSchedulePolicy": "pro_rata_monthly_installment_v1",
        "paymentLagDays": 10,
        "priceUnitBasis": "per_mw_hour",
        "acquisitionPrice": "2.00",
        "mwQuantity": "10",
        "acquisitionKind": "primary_auction",
        "tradeDate": "2020-12-18",
        "legalEntityId": le["id"],
        "legalEntityRevision": le["revision"],
        "counterpartyId": cp["id"],
        "counterpartyRevision": cp["revision"],
        "periods": [
            {
                "deliveryFrom": "2026-07-01",
                "deliveryTo": "2026-08-01",
                "paymentAtUtc": "2026-08-05T16:00:00Z",
                "sourceCurveCode": "pjm_node_a_cong",
                "sourceContractId": contracts["pjm_node_a_cong"],
                "sinkCurveCode": "pjm_node_c_cong",
                "sinkContractId": contracts["pjm_node_c_cong"],
                "sourceNormalVol": "6.0",
                "sinkNormalVol": "8.0",
                "nodalCorrelation": "0.25",
            }
        ],
        "memo": "Synthetic PJM Bachelier FTR option Book 1",
    }
    opt1 = trader.call("iso/ftr/options/book", bachelier_req)
    opt1_replay = trader.call("iso/ftr/options/book", bachelier_req)
    assert (
        opt1_replay["tradeId"] == opt1["tradeId"]
        and opt1_replay.get("replayed") is True
    ), opt1_replay
    trader.call(
        "iso/ftr/options/book", {**bachelier_req, "mwQuantity": "12"}, expected=409
    )

    opt2 = trader.call(
        "iso/ftr/options/book",
        {
            **bachelier_req,
            "requestId": str(uuid4()),
            "bookId": book2_id,
            "mwQuantity": "5",
            "memo": "Synthetic PJM Bachelier FTR option Book 2",
        },
    )
    assert opt1["instrumentId"] == opt2["instrumentId"], "D516 option instrument reuse"
    assert opt1["instrumentReused"] is False and opt2["instrumentReused"] is True
    assert opt1["bindingId"] != opt2["bindingId"]

    opt_short = trader.call(
        "iso/ftr/options/book",
        {
            **bachelier_req,
            "requestId": str(uuid4()),
            "mwQuantity": "-1",
            "acquisitionKind": "secondary_transfer",
            "entitlementSettlementBasis": "gross_target_allocation_v1",
            "memo": "Synthetic PJM secondary short option",
        },
    )
    assert opt_short["instrumentId"] == opt1["instrumentId"]

    # Refusal checks: primary negative MW, ARR self-schedule on option, NYISO unsupported options
    bad_neg = trader.call(
        "iso/ftr/options/book",
        {**bachelier_req, "requestId": str(uuid4()), "mwQuantity": "-5"},
        expected=422,
    )
    assert bad_neg["code"] == "iso_ftr_primary_quantity", bad_neg
    trader.call(
        "iso/ftr/options/book",
        {
            **bachelier_req,
            "requestId": str(uuid4()),
            "acquisitionKind": "arr_self_schedule_zero_cost",
            "acquisitionPrice": "0",
        },
        expected=422,
    )
    bad_nyiso = trader.call(
        "iso/ftr/options/book",
        {
            **bachelier_req,
            "requestId": str(uuid4()),
            "isoMarketCode": "nyiso",
            "isoAccountId": nyiso_acct["accountId"],
            "sourceNodeId": ny_west,
            "sinkNodeId": ny_hudv,
            "touClassId": nyiso_tou["id"],
            "actualRuleVersion": "interval_actual_due_v1",
        },
        expected=422,
    )
    assert bad_nyiso["code"] == "iso_ftr_options_unsupported", bad_nyiso

    # PJM Option MTA (per_mw_hour): mark 4.75, acq 2.00, 352 hrs, 10 MW -> Target 16720, Acq 7040, Net 9680
    opt_pjm_mta = trader.call(
        "iso/ftr/options/book",
        {
            "requestId": str(uuid4()),
            "bookId": book1_id,
            "definitionRevisionId": def_rev,
            "isoReferenceCatalogId": ref_cat,
            "isoReferenceRevisionId": ref_rev,
            "isoMarketCode": "pjm",
            "isoAccountId": pjm_acct["accountId"],
            "sourceNodeId": node_a,
            "sinkNodeId": node_c,
            "touClassId": pjm_tou["id"],
            "deliveryFrom": "2026-07-01",
            "deliveryTo": "2026-08-01",
            "valuationPolicy": "mark_to_auction_option_v1",
            "optionSettlementPolicy": "standard_da_spread_option_v1",
            "actualRuleVersion": "pjm_da_normal_release_replay_v1",
            "billingSchedulePolicy": "pro_rata_monthly_installment_v1",
            "paymentLagDays": 10,
            "priceUnitBasis": "per_mw_hour",
            "acquisitionPrice": "2.00",
            "mwQuantity": "10",
            "acquisitionKind": "primary_auction",
            "auctionId": pjm_auction["id"],
            "tradeDate": "2020-12-18",
            "legalEntityId": le["id"],
            "legalEntityRevision": le["revision"],
            "counterpartyId": cp["id"],
            "counterpartyRevision": cp["revision"],
            "memo": "Synthetic PJM MTA option",
        },
    )
    mta_det = trader.call(
        f"iso/ftr/options/trades/{opt_pjm_mta['tradeId']}?snapshotId={snap_id}"
    )
    assert _exact(mta_det["valuation"]["targetAllocationPv"]) == Fraction(16720), (
        mta_det
    )
    assert _exact(mta_det["valuation"]["acquisitionCostPv"]) == Fraction(7040), mta_det
    assert _exact(mta_det["valuation"]["netPresentValue"]) == Fraction(9680), mta_det

    # Verify Bachelier detail, Blotter exact 5/10 & -1/10 scaling, and RiskEngine positive Gamma + Worker parity
    opt1_det = trader.call(
        f"iso/ftr/options/trades/{opt1['tradeId']}?snapshotId={snap_id}"
    )
    opt1_pv = _exact(opt1_det["valuation"]["netPresentValue"])
    assert opt1_pv > 0, opt1_det
    opt1_target = _exact(opt1_det["valuation"]["targetAllocationPv"])
    # Intrinsic spread is 6.00 - 2.50 = 3.50/MWh -> 12320; Bachelier time value must make Target strictly > intrinsic!
    assert opt1_target > Fraction(12320), (
        f"Bachelier option target {opt1_target} must exceed intrinsic 12320"
    )

    ws_ctx = {
        "snapshotId": snap_id,
        "convention": "trading_workspace_v1",
        "knowledgeMode": "current",
    }
    ws_resp = trader.call(
        "trading/workspace",
        {
            "context": ws_ctx,
            "view": TRADES_VIEW,
            "summaries": [],
            "bookingCatalog": "directory",
        },
    )
    blotter_opts = {
        h["tradeId"]: h
        for h in ws_resp["blotter"]["holdings"]
        if h["instrumentType"] == "iso_ftr_option"
    }
    assert _exact(blotter_opts[opt1["tradeId"]]["presentValue"]) == opt1_pv
    assert _exact(blotter_opts[opt2["tradeId"]]["presentValue"]) * 2 == opt1_pv
    assert _exact(blotter_opts[opt_short["tradeId"]]["presentValue"]) * -10 == opt1_pv

    # Generic RiskEngine bump on pjm_node_c_cong: positive Delta AND strictly positive Gamma!
    blotter_read = risk_client.call(
        "trading/blotter", {"context": ws_ctx, "view": TRADES_VIEW}
    )
    retained_ctx = {
        "snapshotId": snap_id,
        "convention": "trading_workspace_v1",
        "knowledgeMode": "retained",
        "contextId": blotter_read["context"]["contextId"],
    }
    risk_cat = risk_client.call(
        "portfolio/risk/catalog",
        {"context": retained_ctx, "bookIds": [book1_id, book2_id], "portfolioIds": []},
    )
    node_c_factor = next(
        f["factor"]
        for f in risk_cat["factors"]
        if f["curves"] == ["pjm_node_c_cong"] and f["deliveryFrom"] == "2026-07-01"
    )
    risk_req = {
        "context": retained_ctx,
        "bookIds": [book1_id, book2_id],
        "portfolioIds": [],
        "detail": "holdings",
        "stress": [],
        "convention": risk_cat["convention"],
        "numericalPolicy": risk_cat["numericalPolicy"],
        "pricingPolicy": risk_cat["pricingPolicy"],
        "bumps": [
            {
                "factor": node_c_factor,
                "size": "0.5",
                "convention": risk_cat["bumpConvention"],
            }
        ],
    }
    risk_rep = risk_client.call("portfolio/risk", risk_req)
    opt_risk = {
        r["tradeId"]: r["values"]
        for r in risk_rep["factors"][0]["positions"]
        if r["tradeId"] in {opt1["tradeId"], opt2["tradeId"], opt_short["tradeId"]}
    }
    assert _exact(opt_risk[opt1["tradeId"]]["delta"]) > 0, opt_risk[opt1["tradeId"]]
    assert _exact(opt_risk[opt1["tradeId"]]["gamma"]) > 0, (
        f"Expected strictly positive Bachelier Gamma, got {opt_risk[opt1['tradeId']]}"
    )
    assert _exact(opt_risk[opt_short["tradeId"]]["delta"]) < 0
    assert _exact(opt_risk[opt_short["tradeId"]]["gamma"]) < 0

    if run_worker is not None:
        job = risk_client.call(
            "portfolio/risk/jobs", {"requestId": str(uuid4()), "request": risk_req}
        )
        run_worker()
        completed = risk_client.call(f"portfolio/risk/jobs/{job['id']}")
        assert completed["state"] == "completed", completed
        worker_opt_risk = {
            r["tradeId"]: r["values"]
            for r in completed["result"]["factors"][0]["positions"]
            if r["tradeId"] in opt_risk
        }
        assert worker_opt_risk == opt_risk, (
            f"Worker option risk mismatch: {worker_opt_risk} != {opt_risk}"
        )
    print(
        "PASS Slice 3 PJM Bachelier & MTA options: D516 reuse, secondary short, NYISO refusal, positive Gamma & durable worker parity",
        flush=True,
    )

    # 3. ERCOT CRR Option Hub/LZ vs Resource-Node admission & §7.9.1.2 derated settlement
    ercot_hu_req = {
        "requestId": str(uuid4()),
        "bookId": book1_id,
        "definitionRevisionId": def_rev,
        "isoReferenceCatalogId": ref_cat,
        "isoReferenceRevisionId": ref_rev,
        "isoMarketCode": "ercot",
        "isoAccountId": ercot_acct["accountId"],
        "sourceNodeId": hb_west,
        "sinkNodeId": hb_houston,
        "touClassId": ercot_tou["id"],
        "deliveryFrom": "2026-07-01",
        "deliveryTo": "2026-08-01",
        "valuationPolicy": "mark_to_auction_option_v1",
        "optionSettlementPolicy": "ercot_crr_option_hub_lz_v1",
        "actualRuleVersion": "interval_actual_due_v1",
        "billingSchedulePolicy": "upfront_auction_invoice_v1",
        "upfrontPaymentAtUtc": "2020-12-20T16:00:00Z",
        "paymentLagDays": 10,
        "priceUnitBasis": "per_mw_hour",
        "acquisitionPrice": "1.50",
        "mwQuantity": "10",
        "acquisitionKind": "primary_auction",
        "auctionId": ercot_auction["id"],
        "tradeDate": "2020-12-18",
        "legalEntityId": le["id"],
        "legalEntityRevision": le["revision"],
        "counterpartyId": cp["id"],
        "counterpartyRevision": cp["revision"],
        "memo": "Synthetic ERCOT HU->HU CRR option",
    }
    ercot_hu = trader.call("iso/ftr/options/book", ercot_hu_req)
    ercot_hu_det = trader.call(
        f"iso/ftr/options/trades/{ercot_hu['tradeId']}?snapshotId={snap_id}"
    )
    assert _exact(ercot_hu_det["valuation"]["targetAllocationPv"]) == Fraction(12320)
    assert _exact(ercot_hu_det["valuation"]["acquisitionCostPv"]) == Fraction(5280)
    assert _exact(ercot_hu_det["valuation"]["netPresentValue"]) == Fraction(7040)

    # RN sink refused under ercot_crr_option_hub_lz_v1; option_with_refund refused
    bad_rn = trader.call(
        "iso/ftr/options/book",
        {**ercot_hu_req, "requestId": str(uuid4()), "sinkNodeId": gen_rn},
        expected=422,
    )
    assert bad_rn["code"] == "ercot_resource_node_option_derating_unsupported", bad_rn
    bad_refund = trader.call(
        "iso/ftr/options/book",
        {
            **ercot_hu_req,
            "requestId": str(uuid4()),
            "optionSettlementPolicy": "option_with_refund",
        },
        expected=422,
    )
    assert bad_refund["code"] == "ercot_ptp_option_with_refund_unsupported", bad_refund

    # Seed 16 hourly ERCOT DA SPP actuals for Wed 2020-12-16 (HB 06..21 CST = 12:00Z..04:00Z+1):
    # HB_WEST = 20.00, GEN_RN_1 = 120.00 -> gross spread Target = 100.00/MWh per hour
    base_hr = datetime(2020, 12, 16, 12, 0, tzinfo=UTC)
    for nid, spp_price in ((hb_west, "20.00"), (gen_rn, "120.00")):
        spp_src = editor.call(
            "iso/lmp/sources/save",
            {
                "requestId": str(uuid4()),
                "nodeId": nid,
                "isoReferenceCatalogId": ref_cat,
                "isoReferenceRevisionId": ref_rev,
                "provider": "ERCOT",
                "dataset": "da_spp",
                "market": "DA",
                "intervalMinutes": 60,
                "seriesRole": "da_hourly_lmp",
            },
        )
        spp_lines = [
            "starts_at_utc,ends_at_utc,settlement_point_price,provider_revision"
        ]
        for h in range(16):
            s_hr = base_hr + timedelta(hours=h)
            e_hr = s_hr + timedelta(hours=1)
            spp_lines.append(
                f"{s_hr.strftime('%Y-%m-%dT%H:%M:%SZ')},{e_hr.strftime('%Y-%m-%dT%H:%M:%SZ')},{spp_price},1"
            )
        spp_imp = editor.call(
            "iso/lmp/import",
            {
                "requestId": str(uuid4()),
                "sourceId": spp_src["id"],
                "provenanceKind": "SyntheticFixture",
                "fileFormat": "csv",
                "fileContent": "\n".join(spp_lines) + "\n",
            },
        )
        assert spp_imp["insertedMeasures"] == 16, spp_imp

    # Settled ERCOT §7.9.1.2 RN option (Wed 2020-12-16 -> 16 on-peak CST hours = 12:00Z..04:00Z+1, all due before 2020-12-18!)
    ercot_rn_settled = trader.call(
        "iso/ftr/options/book",
        {
            **ercot_hu_req,
            "requestId": str(uuid4()),
            "sinkNodeId": gen_rn,
            "auctionId": None,
            "deliveryFrom": "2020-12-16",
            "deliveryTo": "2020-12-17",
            "optionSettlementPolicy": "ercot_rn_ptp_option_derated_v1",
            "priceUnitBasis": "per_mw_period",
            "acquisitionPrice": "500",
            "mwQuantity": "10",
            "memo": "Synthetic ERCOT §7.9.1.2 settled RN option",
        },
    )
    # Before determinants exist -> explicit refusal (valuation=null, error names §7.9.1.2 determinants)
    rn_missing = trader.call(
        f"iso/ftr/options/trades/{ercot_rn_settled['tradeId']}?snapshotId={snap_id}"
    )
    assert (
        rn_missing["valuation"] is None
        and rn_missing["valuationError"]
        and "determinant" in rn_missing["valuationError"].lower()
    ), rn_missing

    # Record 16 certified hourly ERCOT §7.9.1.2 determinants (HB 06..21 CST = 12:00Z..03:00Z next day) via editor (ImportObservations)
    det_rows = []
    for h in range(16):
        s_hr = base_hr + timedelta(hours=h)
        e_hr = s_hr + timedelta(hours=1)
        det_rows.append(
            {
                "sourceNodeId": hb_west,
                "sinkNodeId": gen_rn,
                "hourStartUtc": s_hr.strftime("%Y-%m-%dT%H:%M:%SZ"),
                "hourEndUtc": e_hr.strftime("%Y-%m-%dT%H:%M:%SZ"),
                "deratingAmountPerMw": "20",
                "hedgeValuePerMw": "80",
                "revisionNumber": 1,
            }
        )
    det_req = {
        "requestId": str(uuid4()),
        "isoReferenceCatalogId": ref_cat,
        "isoReferenceRevisionId": ref_rev,
        "isoMarketCode": "ercot",
        "determinantKind": "ercot_rn_ptp_option_derating_v1",
        "provenanceKind": "SyntheticFixture",
        "documentSha256": _sha256_hex("ercot-7912-20201216"),
        "rows": det_rows,
    }
    det_saved = editor.call("iso/ftr/options/determinants/record", det_req)
    assert det_saved["insertedCount"] == 16 and det_saved["idempotentCount"] == 0
    det_replay = editor.call("iso/ftr/options/determinants/record", det_req)
    assert det_replay.get("replayed") is True

    # Re-value settled ERCOT §7.9.1.2 RN option: Target = 80*16*10 = 12800, DeratingAdj = -20*16*10 = -3200, Acq = 500*10 = 5000, Net = 7800
    rn_settled = trader.call(
        f"iso/ftr/options/trades/{ercot_rn_settled['tradeId']}?snapshotId={snap_id}"
    )
    rv = rn_settled["valuation"]
    assert rv is not None, rn_settled
    assert _exact(rv["targetAllocationPv"]) == Fraction(12800), rv
    assert _exact(rv["deratingAdjustment"]) == Fraction(-3200), rv
    assert _exact(rv["acquisitionCostPv"]) == Fraction(5000), rv
    assert _exact(rv["netPresentValue"]) == Fraction(7800), rv
    assert rv["settledHours"] == 16 and rv["unsettledHours"] == 0, rv

    dets_list = trader.call("iso/ftr/options/determinants?iso=ercot")
    assert len(dets_list["determinants"]) == 16, dets_list
    print(
        "PASS Slice 3 ERCOT options: HU->HU MTA, RN refused under hub_lz, refund refused, and §7.9.1.2 certified derating (+12800 target, -3200 derating)",
        flush=True,
    )

    # 4. ARRs & Atomic Self-Schedule Conversion (50 MW -> 20 MW + 30 MW, conservation, zero double-count, D375 replay)
    arr_req = {
        "requestId": str(uuid4()),
        "bookId": book1_id,
        "definitionRevisionId": def_rev,
        "isoReferenceCatalogId": ref_cat,
        "isoReferenceRevisionId": ref_rev,
        "isoMarketCode": "pjm",
        "isoAccountId": pjm_acct["accountId"],
        "sourceNodeId": node_a,
        "sinkNodeId": node_c,
        "touClassId": pjm_tou["id"],
        "stageCode": "Stage 1A",
        "linkedAuctionId": pjm_auction["id"],
        "deliveryFrom": "2026-07-01",
        "deliveryTo": "2026-08-01",
        "allocatedMw": "50",
        "tradeDate": "2020-12-18",
        "legalEntityId": le["id"],
        "legalEntityRevision": le["revision"],
        "counterpartyId": cp["id"],
        "counterpartyRevision": cp["revision"],
        "externalAllocationId": "PJM-ARR-S1A-001",
        "paymentLagDays": 10,
        "memo": "Synthetic PJM Stage 1A ARR",
    }
    arr_alloc = trader.call("iso/ftr/arrs/allocate", arr_req)
    arr_replay = trader.call("iso/ftr/arrs/allocate", arr_req)
    assert (
        arr_replay["tradeId"] == arr_alloc["tradeId"]
        and arr_replay.get("replayed") is True
    )
    trader.call("iso/ftr/arrs/allocate", {**arr_req, "allocatedMw": "60"}, expected=409)

    arrs_before = trader.call(f"iso/ftr/arrs?snapshotId={snap_id}")
    arr_row0 = next(
        a for a in arrs_before["allocations"] if a["arrTradeId"] == arr_alloc["tradeId"]
    )
    # (6.00 - 2.00) * 352 * 50 = 70400
    assert _exact(arr_row0["remainingCashArrMw"]) == Fraction(50), arr_row0
    assert _exact(arr_row0["presentValue"]) == Fraction(70400), arr_row0

    time.sleep(0.05)
    cutoff_before_conv = query(
        "SELECT to_char(clock_timestamp() AT TIME ZONE 'UTC','YYYY-MM-DD\"T\"HH24:MI:SS.US\"Z\"');"
    ).strip()
    time.sleep(0.05)

    conv1_req = {
        "requestId": str(uuid4()),
        "arrTradeId": arr_alloc["tradeId"],
        "convertMw": "20",
        "valuationPolicy": "mark_to_auction_nodal_v1",
        "billingSchedulePolicy": "pro_rata_monthly_installment_v1",
        "priceUnitBasis": "per_mw_hour",
        "tradeDate": "2020-12-18",
        "legalEntityId": le["id"],
        "legalEntityRevision": le["revision"],
        "counterpartyId": cp["id"],
        "counterpartyRevision": cp["revision"],
        "actualRuleVersion": "pjm_da_normal_release_replay_v1",
        "paymentLagDays": 10,
        "memo": "Partial self-schedule 20 MW",
    }
    conv1 = trader.call("iso/ftr/arrs/convert", conv1_req)
    assert _exact(conv1["convertedMw"]) == Fraction(20)
    assert _exact(conv1["remainingCashArrMw"]) == Fraction(30)
    assert conv1["linkedFtrTradeReference"].startswith("TR-")
    conv1_replay = trader.call("iso/ftr/arrs/convert", conv1_req)
    assert (
        conv1_replay.get("replayed") is True
        and conv1_replay["linkedFtrTradeId"] == conv1["linkedFtrTradeId"]
    )

    # Over-conversion must refuse (31 > 30 remaining)
    bad_over = trader.call(
        "iso/ftr/arrs/convert",
        {**conv1_req, "requestId": str(uuid4()), "convertMw": "31"},
        expected=422,
    )
    assert bad_over["code"] == "iso_arr_over_conversion", bad_over

    # Verify partial state: 30 MW remaining ARR = 42240; linked 20 MW zero-cost FTR = 28160; sum = 70400!
    arrs_mid = trader.call(f"iso/ftr/arrs?snapshotId={snap_id}")
    arr_mid = next(
        a for a in arrs_mid["allocations"] if a["arrTradeId"] == arr_alloc["tradeId"]
    )
    assert _exact(arr_mid["remainingCashArrMw"]) == Fraction(30)
    assert _exact(arr_mid["presentValue"]) == Fraction(42240), arr_mid
    linked_ftr_det = trader.call(
        f"iso/ftr/trades/{conv1['linkedFtrTradeId']}?snapshotId={snap_id}"
    )
    assert _exact(linked_ftr_det["valuation"]["netPresentValue"]) == Fraction(28160), (
        linked_ftr_det
    )
    assert _exact(linked_ftr_det["valuation"]["acquisitionCostPv"]) == Fraction(0)

    # Second ARR (10 MW) converted in full -> remainingCashArrMw == 0, PV == 0 (no double-counting!)
    arr_full = trader.call(
        "iso/ftr/arrs/allocate",
        {
            **arr_req,
            "requestId": str(uuid4()),
            "stageCode": "Stage 1B",
            "allocatedMw": "10",
            "externalAllocationId": "PJM-ARR-S1B-001",
        },
    )
    conv_full = trader.call(
        "iso/ftr/arrs/convert",
        {
            **conv1_req,
            "requestId": str(uuid4()),
            "arrTradeId": arr_full["tradeId"],
            "convertMw": "10",
            "memo": "Full conversion 10 MW",
        },
    )
    assert _exact(conv_full["remainingCashArrMw"]) == Fraction(0)
    arrs_after = trader.call(f"iso/ftr/arrs?snapshotId={snap_id}")
    arr_full_row = next(
        a for a in arrs_after["allocations"] if a["arrTradeId"] == arr_full["tradeId"]
    )
    assert _exact(arr_full_row["remainingCashArrMw"]) == Fraction(0)
    assert _exact(arr_full_row["presentValue"]) == Fraction(0), arr_full_row

    # D375 historical cutoff before conversion still sees 50 MW remaining cash ARR & 0 conversions
    hist_ctx = trader.call(
        "market/context",
        {
            "effectiveOn": "2020-12-18",
            "knownAt": cutoff_before_conv,
            "mode": "at",
            "selection": "latest_correction",
            "snapshotId": snap_id,
            "frameSelectionPolicy": "preserve_origin_or_unique_asof_frame_v1",
        },
    )
    hist_snap = hist_ctx.get("snapshotId") or snap_id
    arrs_hist = trader.call(f"iso/ftr/arrs?snapshotId={hist_snap}")
    arr_hist = next(
        a for a in arrs_hist["allocations"] if a["arrTradeId"] == arr_alloc["tradeId"]
    )
    assert (
        _exact(arr_hist["remainingCashArrMw"]) == Fraction(50)
        and len(arr_hist["conversions"]) == 0
    ), arr_hist
    trader.call("market/current", {})
    print(
        "PASS Slice 3 ARRs & self-schedule conversions: 50 MW -> 20 MW zero-cost FTR + 30 MW cash ARR (exact 70400 conservation), full conversion=0 PV, over-conversion refused, D375 replay intact",
        flush=True,
    )

    # 5. Pre-auction bid staging & live merit-order reconciliation against staged Slice 2 awards
    award_csv = (
        "external_award_id,external_account_id,source_node_code,sink_node_code,tou_class_code,"
        "delivery_from,delivery_to,mw_quantity,clearing_price,price_unit_basis,"
        "billing_schedule_policy,valuation_policy,acquisition_kind,currency_code\n"
        "AWD-PJM-S3-01,PJM-S3-01,NODE_A,NODE_C,on_peak_5x16,2026-07-01,2026-08-01,35,3.00,"
        "per_mw_hour,pro_rata_monthly_installment_v1,mark_to_auction_nodal_v1,primary_auction,usd\n"
    )
    editor.call(
        "iso/ftr/awards/import",
        {
            "requestId": str(uuid4()),
            "isoMarketCode": "pjm",
            "auctionId": pjm_auction["id"],
            "networkModelId": pjm_model["id"],
            "provenanceKind": "SyntheticFixture",
            "format": "csv",
            "contentText": award_csv,
            "documentSha256": _sha256_hex(award_csv),
        },
    )
    bid_req = {
        "requestId": str(uuid4()),
        "isoReferenceCatalogId": ref_cat,
        "isoReferenceRevisionId": ref_rev,
        "isoMarketCode": "pjm",
        "isoAccountId": pjm_acct["accountId"],
        "bookId": book1_id,
        "auctionId": pjm_auction["id"],
        "portfolioCode": "PJM-2026-07-BIDS",
        "revisionNumber": 1,
        "creditLimit": "50000",
        "memo": "Synthetic pre-auction bid stack",
        "bids": [
            {
                "bidCode": "BID-HIGH",
                "sourceNodeId": node_a,
                "sinkNodeId": node_c,
                "touClassId": pjm_tou["id"],
                "rightKind": "obligation",
                "bidMw": "25",
                "bidPricePerMw": "5.00",
                "priceUnitBasis": "per_mw_hour",
                "estimatedCreditRequired": "15000",
            },
            {
                "bidCode": "BID-MID",
                "sourceNodeId": node_a,
                "sinkNodeId": node_c,
                "touClassId": pjm_tou["id"],
                "rightKind": "obligation",
                "bidMw": "20",
                "bidPricePerMw": "3.50",
                "priceUnitBasis": "per_mw_hour",
                "estimatedCreditRequired": "12000",
            },
            {
                "bidCode": "BID-LOW",
                "sourceNodeId": node_a,
                "sinkNodeId": node_c,
                "touClassId": pjm_tou["id"],
                "rightKind": "obligation",
                "bidMw": "15",
                "bidPricePerMw": "2.00",
                "priceUnitBasis": "per_mw_hour",
                "estimatedCreditRequired": "8000",
            },
        ],
    }
    bid_saved = trader.call("iso/ftr/bids/save", bid_req)
    assert bid_saved["created"] is True and bid_saved["bidCount"] == 3

    # NYISO option bid refused
    bad_ny_bid = trader.call(
        "iso/ftr/bids/save",
        {
            **bid_req,
            "requestId": str(uuid4()),
            "isoMarketCode": "nyiso",
            "isoAccountId": nyiso_acct["accountId"],
            "auctionId": nyiso_auction["id"],
            "portfolioCode": "NYISO-OPT-BAD",
            "bids": [
                {
                    "bidCode": "NY-OPT-1",
                    "sourceNodeId": ny_west,
                    "sinkNodeId": ny_hudv,
                    "touClassId": nyiso_tou["id"],
                    "rightKind": "option",
                    "bidMw": "5",
                    "bidPricePerMw": "1.00",
                    "priceUnitBasis": "per_mw_hour",
                    "estimatedCreditRequired": "500",
                }
            ],
        },
        expected=422,
    )
    assert bad_ny_bid["code"] == "iso_ftr_options_unsupported", bad_ny_bid

    bids_view = trader.call("iso/ftr/bids?iso=pjm")
    port = next(
        p for p in bids_view["portfolios"] if p["id"] == bid_saved["bidPortfolioId"]
    )
    rec = port["reconciliation"]
    assert _exact(rec["totalBidMw"]) == Fraction(60), rec
    assert _exact(rec["totalClearedMw"]) == Fraction(35), rec
    assert _exact(rec["totalRejectedMw"]) == Fraction(25), rec
    assert _exact(rec["totalEstimatedCredit"]) == Fraction(35000), rec
    assert _exact(rec["creditHeadroom"]) == Fraction(15000), rec
    assert (
        rec["fullClearedCount"] == 1
        and rec["partialClearedCount"] == 1
        and rec["rejectedCount"] == 1
    ), rec
    by_bid = {line["bidCode"]: line for line in rec["lines"]}
    assert by_bid["BID-HIGH"]["status"] == "ClearedFull" and _exact(
        by_bid["BID-HIGH"]["clearingMarginPerMw"]
    ) == Fraction(2)
    assert by_bid["BID-MID"]["status"] == "ClearedPartial" and _exact(
        by_bid["BID-MID"]["clearedMw"]
    ) == Fraction(10)
    assert by_bid["BID-LOW"]["status"] == "Rejected" and _exact(
        by_bid["BID-LOW"]["clearedMw"]
    ) == Fraction(0)
    print(
        "PASS Slice 3 pre-auction bids & merit-order reconciliation (25 full / 10 partial / 15 rejected, headroom 15000, NYISO option bid refused)",
        flush=True,
    )

    # 6. ISO FTR/CRR Credit Methodologies in Risk -> Margin (/api/margin/catalog, /api/margin/evaluate, /api/iso/ftr/credit/evaluate)
    margin_ctx = {
        "snapshotId": snap_id,
        "convention": manifest["futuresConvention"],
        "knowledgeMode": "current",
        "contextId": None,
    }
    mcat = risk_client.call("margin/catalog", {"context": margin_ctx})
    families = {m["methodFamily"]: m["methodVersion"] for m in mcat["methodologies"]}
    assert families.get("IsoPjmFtrCredit") == "pjm_ftr_credit_v1", families
    assert families.get("IsoErcotCrrCredit") == "ercot_crr_credit_v1", families

    # Missing explicit tariff parameters must refuse (zero silent defaults!)
    bad_credit = risk_client.call(
        "margin/evaluate",
        {
            "context": margin_ctx,
            "methodology": "IsoPjmFtrCredit",
            "bookIds": [book1_id],
        },
        expected=422,
    )
    assert bad_credit["code"] == "iso_credit_parameters", bad_credit

    pjm_credit_req = {
        "context": margin_ctx,
        "methodology": "IsoPjmFtrCredit",
        "bookIds": [book1_id],
        "isoMarketCode": "pjm",
        "parameterSetVersion": "pjm_tariff_2026_r1",
        "minimumPerMwhFloor": "0.10",
        "undiversifiedAdderPerMwh": "0.25",
        "postedCreditLimit": "50000",
    }
    pjm_credit1 = risk_client.call("margin/evaluate", pjm_credit_req)
    pjm_credit2 = risk_client.call("margin/evaluate", pjm_credit_req)
    assert pjm_credit1["resultKind"] == "InternalEstimate", pjm_credit1
    assert pjm_credit1["methodFamily"] == "IsoPjmFtrCredit", pjm_credit1
    assert pjm_credit1["methodVersion"] == "pjm_ftr_credit_v1", pjm_credit1
    assert pjm_credit1["isOfficialClearingStatement"] is False
    assert len(pjm_credit1["currencySummaries"]) == 1, pjm_credit1
    pjm_sum = pjm_credit1["currencySummaries"][0]
    assert pjm_sum["inputSha256"] == pjm_credit2["currencySummaries"][0]["inputSha256"]
    assert (
        pjm_sum["outputSha256"] == pjm_credit2["currencySummaries"][0]["outputSha256"]
    )
    assert _exact(pjm_sum["portfolioInitialMargin"]) > 0, pjm_sum
    assert any(
        "ercot" in e["reason"].lower() for e in pjm_credit1["excludedPositions"]
    ), (
        f"Expected ERCOT positions explicitly excluded from PJM credit run: {pjm_credit1['excludedPositions']}"
    )

    # Direct ISO credit route matches Risk -> Margin route exactly
    pjm_direct = risk_client.call(
        "iso/ftr/credit/evaluate",
        {
            "context": margin_ctx,
            "methodology": "IsoPjmFtrCredit",
            "isoMarketCode": "pjm",
            "bookIds": [book1_id],
            "parameterSetVersion": "pjm_tariff_2026_r1",
            "minimumPerMwhFloor": "0.10",
            "undiversifiedAdderPerMwh": "0.25",
            "postedCreditLimit": "50000",
        },
    )
    assert (
        pjm_direct["currencySummaries"][0]["portfolioInitialMargin"]
        == pjm_sum["portfolioInitialMargin"]
    )
    assert pjm_direct["currencySummaries"][0]["inputSha256"] == pjm_sum["inputSha256"]

    ercot_credit_req = {
        "context": margin_ctx,
        "methodology": "IsoErcotCrrCredit",
        "bookIds": [book1_id],
        "isoMarketCode": "ercot",
        "parameterSetVersion": "ercot_proto_2026_r1",
        "minimumPerMwhFloor": "0.15",
        "forwardAuctionExposureMultiplier": "1.10",
        "negativeObligationBufferMultiplier": "1.25",
        "postedCreditLimit": "25000",
    }
    ercot_credit = risk_client.call("margin/evaluate", ercot_credit_req)
    assert ercot_credit["resultKind"] == "InternalEstimate", ercot_credit
    assert ercot_credit["methodFamily"] == "IsoErcotCrrCredit", ercot_credit
    assert ercot_credit["methodVersion"] == "ercot_crr_credit_v1", ercot_credit
    ercot_sum = ercot_credit["currencySummaries"][0]
    assert _exact(ercot_sum["portfolioInitialMargin"]) > 0, ercot_sum
    print(
        f"PASS Slice 3 ISO Credit via Risk->Margin: PJM={pjm_sum['portfolioInitialMargin']} USD, ERCOT={ercot_sum['portfolioInitialMargin']} USD (InternalEstimate, SHA-256 deterministic, zero silent defaults)",
        flush=True,
    )

    # 7. RBAC, closed query params, RLS isolation, and append-only immutability
    viewer.call("iso/ftr/arrs", expected=403)
    viewer.call("iso/ftr/bids", expected=403)
    viewer.call("iso/ftr/options/determinants", expected=403)
    trader.call("iso/ftr/arrs?bogus=1", expected=422)
    trader.call("iso/ftr/bids?bogus=1", expected=422)
    trader.call("iso/ftr/options/determinants?bogus=1", expected=422)

    for schema_name, table_name in OPERATIONAL_TABLES:
        vis = query(
            f"BEGIN; SET LOCAL ROLE openetrm_runtime; "
            f"SELECT count(*) FROM {schema_name}.{table_name}; ROLLBACK;"
        ).strip()
        assert vis.endswith("0"), (
            f"openetrm_runtime saw non-zero rows in {schema_name}.{table_name}: {vis}"
        )

    for sql_stmt in (
        f"UPDATE trading.iso_ftr_option_instruments SET acquisition_price = 999 WHERE catalog_id = '{catalog_id}';",
        f"DELETE FROM trading.iso_arr_conversions WHERE catalog_id = '{catalog_id}';",
        f"UPDATE trading.iso_auction_bid_portfolios SET credit_limit = 0 WHERE catalog_id = '{catalog_id}';",
        f"DELETE FROM settlement_data.iso_billing_determinants WHERE catalog_id = '{catalog_id}';",
    ):
        _expect_sql_error(query, sql_stmt, "immutable")

    print(
        "PASS Slice 3 security & RLS: 12 private_storage FORCE RLS tables isolated, immutable_record enforced, RBAC 403 & closed query params 422",
        flush=True,
    )

    # 8. D220: an option without a path mark and an ARR whose auction has no clearing prices state fixed reason codes
    unmarked_option = trader.call(
        "iso/ftr/options/book",
        {
            **ercot_hu_req,
            "requestId": str(uuid4()),
            "sourceNodeId": hb_houston,
            "sinkNodeId": hb_west,
            "memo": "Synthetic ERCOT option without an auction mark",
        },
    )
    unpriced_auction = editor.call(
        "iso/auctions/save",
        {
            "requestId": str(uuid4()),
            "isoReferenceCatalogId": ref_cat,
            "isoReferenceRevisionId": ref_rev,
            "isoMarketCode": "pjm",
            "auctionKind": "monthly",
            "auctionCode": "PJM_2026_08_M",
            "roundNumber": 1,
            "deliveryFrom": "2026-08-01",
            "deliveryTo": "2026-09-01",
            "clearingKnownAtUtc": "2020-12-15T12:00:00Z",
            "status": "cleared",
        },
    )
    unpriced_arr = trader.call(
        "iso/ftr/arrs/allocate",
        {
            **arr_req,
            "requestId": str(uuid4()),
            "stageCode": "Stage 2",
            "linkedAuctionId": unpriced_auction["id"],
            "deliveryFrom": "2026-08-01",
            "deliveryTo": "2026-09-01",
            "externalAllocationId": "PJM-ARR-S2-001",
            "memo": "Synthetic PJM Stage 2 ARR without clearing prices",
        },
    )
    report = trader.call(
        "trading/workspace",
        {
            "context": ws_ctx,
            "view": TRADES_VIEW,
            "summaries": [],
            "bookingCatalog": "directory",
        },
    )["blotter"]
    rows = {h["tradeId"]: h for h in report["holdings"]}
    for booked, reason in (
        (unmarked_option, "iso_ftr_mta_missing"),
        (unpriced_arr, "iso_arr_clearing_missing"),
    ):
        row = rows[booked["tradeId"]]
        assert (row["unavailableReason"], row["presentValue"]) == (reason, None), row
    assert _exact(rows[opt1["tradeId"]]["presentValue"]) == opt1_pv
    # 30 MW of the Stage 1A ARR remain cash: (6.00 - 2.00) * 352 * 30 = 42240
    assert _exact(rows[arr_alloc["tradeId"]]["presentValue"]) == Fraction(42240)
    assert report["unvaluedPositions"] == 2, report["unvaluedPositions"]
    print(
        "PASS Slice 3 unvalued option and ARR: fixed reason codes without message text, and the other positions keep their values",
        flush=True,
    )

    # 9. D220: an option on a node with two visible DA sources is unvalued alone, and explicit runs refuse to choose one
    editor.call(
        "iso/nodes/save",
        {
            "requestId": str(uuid4()),
            "networkModelId": pjm_model["id"],
            "nodes": [
                {
                    "nodeCode": "NODE_E",
                    "externalNodeId": "50005",
                    "displayName": "PJM Node E",
                    "nodeKind": "hub",
                    "activeFrom": "2020-01-01",
                }
            ],
        },
    )
    node_e = next(
        n["id"]
        for n in trader.call(
            f"iso/ftr/catalog?referenceCatalogId={ref_cat}&referenceRevisionId={ref_rev}"
        )["nodes"]
        if n["nodeCode"] == "NODE_E"
    )
    two_source = trader.call(
        "iso/ftr/options/book",
        {
            **bachelier_req,
            "requestId": str(uuid4()),
            "bookId": book2_id,
            "sinkNodeId": node_e,
            "memo": "Synthetic PJM A->E option Book 2",
        },
    )

    def _save_da_source(provider: str, dataset: str) -> None:
        editor.call(
            "iso/lmp/sources/save",
            {
                "requestId": str(uuid4()),
                "nodeId": node_e,
                "isoReferenceCatalogId": ref_cat,
                "isoReferenceRevisionId": ref_rev,
                "provider": provider,
                "dataset": dataset,
                "market": "DA",
                "intervalMinutes": 60,
                "seriesRole": "da_hourly_lmp",
            },
        )

    # Book 2 holds no other unvalued position, so its risk runs until the second source is saved
    def _book2_risk() -> dict[str, Any]:
        read = risk_client.call(
            "trading/blotter", {"context": ws_ctx, "view": TRADES_VIEW}
        )
        return {
            **risk_req,
            "context": {**retained_ctx, "contextId": read["context"]["contextId"]},
            "bookIds": [book2_id],
        }

    _save_da_source("PJM", "da_hrl_lmps")
    risk_client.call("portfolio/risk", _book2_risk())
    _save_da_source("OPERATOR_FILE", "da_second")

    report = trader.call(
        "trading/workspace",
        {
            "context": ws_ctx,
            "view": TRADES_VIEW,
            "summaries": [],
            "bookingCatalog": "directory",
        },
    )["blotter"]
    rows = {h["tradeId"]: h for h in report["holdings"]}
    for booked, reason in (
        (two_source, "iso_ftr_da_source_ambiguous"),
        (unmarked_option, "iso_ftr_mta_missing"),
        (unpriced_arr, "iso_arr_clearing_missing"),
    ):
        row = rows[booked["tradeId"]]
        assert (row["unavailableReason"], row["presentValue"]) == (reason, None), row
    assert _exact(rows[opt1["tradeId"]]["presentValue"]) == opt1_pv
    assert _exact(rows[ercot_hu["tradeId"]]["presentValue"]) == Fraction(7040)
    assert _exact(rows[arr_alloc["tradeId"]]["presentValue"]) == Fraction(42240)
    assert report["unvaluedPositions"] == 3, report["unvaluedPositions"]

    message = "Multiple visible day-ahead hourly LMP sources match this pricing node."
    detail = trader.call(
        f"iso/ftr/options/trades/{two_source['tradeId']}?snapshotId={snap_id}"
    )
    assert (detail["valuation"], detail["valuationError"]) == (None, message), detail
    pjm_book2_credit = {**pjm_credit_req, "bookIds": [book2_id]}
    for path, body in (
        ("portfolio/risk", _book2_risk()),
        ("margin/evaluate", pjm_book2_credit),
        ("iso/ftr/credit/evaluate", pjm_book2_credit),
    ):
        refused = risk_client.call(path, body, expected=422)
        assert refused["code"] == "iso_ftr_da_source_ambiguous", (path, refused)
    # The refusal stays narrow: ERCOT credit over the same books answers, and still excludes an option without a mark
    ercot_after = risk_client.call(
        "margin/evaluate", {**ercot_credit_req, "bookIds": [book1_id, book2_id]}
    )
    assert (
        ercot_after["currencySummaries"][0]["portfolioInitialMargin"]
        == ercot_sum["portfolioInitialMargin"]
    ), ercot_after["currencySummaries"]
    excluded = {e["tradeId"]: e["reason"] for e in ercot_after["excludedPositions"]}
    assert "MTA clearing mark is missing" in excluded[unmarked_option["tradeId"]], (
        excluded
    )
    print(
        "PASS Slice 3 two DA sources on one node: only its option is unvalued, and trade valuation, risk and credit refuse to choose a source",
        flush=True,
    )


def run_upgrade_check() -> None:
    """Verify live PostgreSQL 19 migration upgrade from 0532 -> 0533 on a populated database."""
    import check_trade_ledger
    from check_reference_editing import main as run_with_cluster
    from preview_fixture import fixture as baseline
    from preview_fixture import trading_fixture
    from seed_fixture_market import load_fixture

    retained: dict[str, Any] = {}

    def before(query: Callable[[str], str], migration: Path) -> None:
        if migration.name != MIGRATION:
            return
        ref, market, sec, manifest = baseline(ROOT)
        load_fixture(query, ref, market, sec, manifest)
        query(trading_fixture(manifest["catalogId"]))
        retained["manifest"] = manifest

    def after(query: Callable[[str], str], _manifest: dict[str, Any]) -> None:
        assert "manifest" in retained, "Migration 0533 before-hook did not execute"

        # 1. All 12 Slice 3 operational tables enforce owner, FORCE RLS, private_storage, and immutable_record trigger
        for schema_name, table_name in OPERATIONAL_TABLES:
            row = query(
                f"SELECT pg_get_userbyid(c.relowner) || ',' || c.relrowsecurity::text || ',' || c.relforcerowsecurity::text "
                f"FROM pg_class c JOIN pg_namespace n ON n.oid=c.relnamespace "
                f"WHERE n.nspname='{schema_name}' AND c.relname='{table_name}';"
            ).strip()
            assert row == "openetrm_security_owner,true,true", (
                f"{schema_name}.{table_name}: {row}"
            )
            pols = query(
                f"SELECT string_agg(polname, ',' ORDER BY polname) FROM pg_policy p "
                f"JOIN pg_class c ON c.oid=p.polrelid JOIN pg_namespace n ON n.oid=c.relnamespace "
                f"WHERE n.nspname='{schema_name}' AND c.relname='{table_name}';"
            ).strip()
            assert pols == "owner_access,private_storage", (
                f"{schema_name}.{table_name} policies: {pols}"
            )
            trg = query(
                f"SELECT count(*) FROM pg_trigger t JOIN pg_class c ON c.oid=t.tgrelid "
                f"JOIN pg_namespace n ON n.oid=c.relnamespace "
                f"WHERE n.nspname='{schema_name}' AND c.relname='{table_name}' AND t.tgname='immutable_record';"
            ).strip()
            assert trg == "1", f"{schema_name}.{table_name} missing immutable_record"

        # 2. Runtime-only SECURITY DEFINER functions (explicitly denied to PUBLIC and openetrm_risk_worker)
        for schema_name, func_name in RUNTIME_DEFINER_FUNCTIONS:
            row = query(
                f"SELECT p.prosecdef::text || ',' || pg_get_userbyid(p.proowner) || ',' "
                f"|| ('search_path=pg_catalog' = ANY(coalesce(p.proconfig, ARRAY[]::text[])))::text || ',' "
                f"|| ('TimeZone=UTC' = ANY(coalesce(p.proconfig, ARRAY[]::text[])))::text || ',' "
                f"|| has_function_privilege('public', p.oid, 'EXECUTE')::text || ',' "
                f"|| has_function_privilege('openetrm_runtime', p.oid, 'EXECUTE')::text || ',' "
                f"|| has_function_privilege('openetrm_risk_worker', p.oid, 'EXECUTE')::text "
                f"FROM pg_proc p JOIN pg_namespace n ON n.oid=p.pronamespace "
                f"WHERE n.nspname='{schema_name}' AND p.proname='{func_name}';"
            ).strip()
            assert row == "true,openetrm_security_owner,true,true,false,true,false", (
                f"{schema_name}.{func_name}: {row}"
            )

        # 3. Position scope, position read, and evidence read functions also admit openetrm_risk_worker
        for schema_name, func_name in RISK_WORKER_DEFINER_FUNCTIONS:
            row = query(
                f"SELECT p.prosecdef::text || ',' || pg_get_userbyid(p.proowner) || ',' "
                f"|| ('search_path=pg_catalog' = ANY(coalesce(p.proconfig, ARRAY[]::text[])))::text || ',' "
                f"|| ('TimeZone=UTC' = ANY(coalesce(p.proconfig, ARRAY[]::text[])))::text || ',' "
                f"|| has_function_privilege('public', p.oid, 'EXECUTE')::text || ',' "
                f"|| has_function_privilege('openetrm_runtime', p.oid, 'EXECUTE')::text || ',' "
                f"|| has_function_privilege('openetrm_risk_worker', p.oid, 'EXECUTE')::text "
                f"FROM pg_proc p JOIN pg_namespace n ON n.oid=p.pronamespace "
                f"WHERE n.nspname='{schema_name}' AND p.proname='{func_name}';"
            ).strip()
            assert row == "true,openetrm_security_owner,true,true,false,true,true", (
                f"{schema_name}.{func_name}: {row}"
            )

        # 4. Verify D542 official trade-ledger boundary remains 100% intact after 0533
        check_trade_ledger.structure_checks(query)

        print(
            "PASS ISO FTR Slice 3 upgrade 0532 -> 0533: 12 RLS/append-only tables, "
            "8 runtime + 6 risk-worker functions, and D542 official trade-ledger boundary verified",
            flush=True,
        )

    run_with_cluster(
        checks=after,
        before_migration=before,
        fixture_factory=lambda _: ("", "", "", retained.get("manifest", {})),
    )


if __name__ == "__main__":
    run_upgrade_check()
