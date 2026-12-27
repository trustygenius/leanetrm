"""PostgreSQL 19 migration upgrade and live HTTP/Risk/Worker verification for Slice 4 ISO Virtuals & Convergence Bids (D574)."""

from __future__ import annotations

import json
import time
from collections.abc import Callable
from datetime import datetime, timedelta
from fractions import Fraction
from pathlib import Path
from typing import Any
from uuid import uuid4

ROOT = Path(__file__).resolve().parents[1]
MIGRATION = "0538_iso_virtuals_and_utc.sql"

OPERATIONAL_TABLES = (
    ("trading", "iso_virtual_sides"),
    ("trading", "iso_virtual_instruments"),
    ("trading", "iso_virtual_memberships"),
    ("trading", "iso_virtual_hourly_slots"),
    ("trading", "iso_virtual_trade_revisions"),
    ("trading", "iso_virtual_award_batches"),
    ("trading", "iso_virtual_award_rows"),
    ("trading", "iso_virtual_award_bookings"),
    ("settlement_data", "iso_virtual_determinations"),
    ("trading", "iso_virtual_requests"),
)

RUNTIME_DEFINER_FUNCTIONS = (
    ("security", "iso_virtual_check_request"),
    ("security", "iso_virtual_record_batch_receipt"),
    ("security", "iso_virtual_book"),
    ("security", "iso_virtual_stage_awards"),
    ("security", "iso_virtual_book_staged_strip"),
    ("security", "iso_virtual_read_award_batches"),
    ("security", "iso_virtual_record_determination"),
    ("security", "iso_virtual_read_determinations"),
)

RISK_WORKER_DEFINER_FUNCTIONS = (
    ("security", "iso_virtual_position_scope"),
    ("security", "read_iso_virtual_positions"),
    ("security", "read_iso_virtual_evidence"),
)

TRADES_VIEW: dict[str, Any] = {
    "mode": "trades",
    "bookIds": [],
    "portfolioIds": [],
    "groupBy": [],
    "measures": [],
    "pivotConvention": None,
}


def _exact(value: Any) -> Fraction:
    assert value is not None, "Expected exact numeric string, got None"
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
    raise AssertionError(f"Expected SQL error containing '{needle}' for: {sql[:140]}")


def _parse_utc(text: str) -> datetime:
    return datetime.fromisoformat(text)


def _fmt_utc(dt: datetime) -> str:
    return dt.strftime("%Y-%m-%dT%H:%M:%SZ")


def _build_lmp_csv(
    hours: list[dict[str, Any]],
    *,
    interval_minutes: int,
    values_fn: Callable[[int, int], tuple[str, str, str, str]],
    provider_revision: int = 1,
) -> str:
    lines = [
        "starts_at_utc,ends_at_utc,total_lmp,energy_component,congestion_component,loss_component,provider_revision"
    ]
    sub_count = 60 // interval_minutes
    step = timedelta(minutes=interval_minutes)
    for h_idx, h in enumerate(hours):
        start = _parse_utc(h["hourStartUtc"])
        for sub_idx in range(sub_count):
            s = start + step * sub_idx
            e = s + step
            tot, eng, cong, loss = values_fn(h_idx, sub_idx)
            lines.append(
                f"{_fmt_utc(s)},{_fmt_utc(e)},{tot},{eng},{cong},{loss},{provider_revision}"
            )
    return "\n".join(lines) + "\n"


def _build_spp_csv(
    hours: list[dict[str, Any]],
    *,
    values_fn: Callable[[int, int], str],
    sub_count_fn: Callable[[int], int] | None = None,
    provider_revision: int = 1,
) -> str:
    lines = ["starts_at_utc,ends_at_utc,settlement_point_price,provider_revision"]
    step = timedelta(minutes=15)
    for h_idx, h in enumerate(hours):
        start = _parse_utc(h["hourStartUtc"])
        count = sub_count_fn(h_idx) if sub_count_fn is not None else 4
        for sub_idx in range(count):
            s = start + step * sub_idx
            e = s + step
            spp = values_fn(h_idx, sub_idx)
            lines.append(f"{_fmt_utc(s)},{_fmt_utc(e)},{spp},{provider_revision}")
    return "\n".join(lines) + "\n"


def run_checks(
    url: str,
    query: Callable[[str], str],
    manifest: dict[str, Any],
    run_worker: Callable[[], None] | None = None,
    *,
    bookings_only: bool = False,
) -> None:
    """Run live PostgreSQL 19 + HTTP + Blotter + RiskEngine + Worker E2E checks for Slice 4 ISO Virtuals & UTC.

    With ``bookings_only`` it stops once the nodes, accounts, actuals and virtual
    positions are recorded (sections 1-6), before the valuation, Blotter and risk
    checks that need recorded session closes.
    """
    from preview_client import PreviewClient, initial_frame

    fixture_info = manifest.get("isoFtrFixture")
    assert fixture_info is not None, (
        "prepare_iso_ftr_fixture must run before seed_session_closes"
    )
    ref_cat: str = fixture_info["referenceCatalogId"]
    ref_rev: str = fixture_info["referenceRevisionId"]
    def_rev: str = fixture_info["definitionRevisionId"]
    contracts: dict[str, str] = fixture_info["contracts"]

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
    dec18_at = _parse_utc(dec18["at"])

    # 1. Seed ISO network models, nodes, accounts, and account-book mappings across PJM, ERCOT, CAISO, and MISO
    pjm_model = editor.call(
        "iso/network-models/save",
        {
            "requestId": str(uuid4()),
            "isoReferenceCatalogId": ref_cat,
            "isoReferenceRevisionId": ref_rev,
            "isoMarketCode": "pjm",
            "modelCode": "PJM_SLICE4_MODEL",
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
            "modelCode": "ERCOT_SLICE4_MODEL",
            "effectiveFrom": "2020-01-01",
            "sourceCode": "iso_feed",
        },
    )
    caiso_model = editor.call(
        "iso/network-models/save",
        {
            "requestId": str(uuid4()),
            "isoReferenceCatalogId": ref_cat,
            "isoReferenceRevisionId": ref_rev,
            "isoMarketCode": "caiso",
            "modelCode": "CAISO_SLICE4_MODEL",
            "effectiveFrom": "2020-01-01",
            "sourceCode": "iso_feed",
        },
    )
    miso_model = editor.call(
        "iso/network-models/save",
        {
            "requestId": str(uuid4()),
            "isoReferenceCatalogId": ref_cat,
            "isoReferenceRevisionId": ref_rev,
            "isoMarketCode": "miso",
            "modelCode": "MISO_SLICE4_MODEL",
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
                    "externalNodeId": "41001",
                    "displayName": "PJM Node A",
                    "nodeKind": "hub",
                    "activeFrom": "2020-01-01",
                },
                {
                    "nodeCode": "NODE_B",
                    "externalNodeId": "41002",
                    "displayName": "PJM Node B (5m only)",
                    "nodeKind": "hub",
                    "activeFrom": "2020-01-01",
                },
                {
                    "nodeCode": "NODE_C",
                    "externalNodeId": "41003",
                    "displayName": "PJM Node C",
                    "nodeKind": "hub",
                    "activeFrom": "2020-01-01",
                },
                {
                    "nodeCode": "NODE_CONFLICT",
                    "externalNodeId": "41004",
                    "displayName": "PJM Node Conflict",
                    "nodeKind": "hub",
                    "activeFrom": "2020-01-01",
                },
                {
                    "nodeCode": "NODE_TWO_SOURCES",
                    "externalNodeId": "41005",
                    "displayName": "PJM Node Two Sources",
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
                    "nodeCode": "HB_NORTH",
                    "externalNodeId": "HB_NORTH",
                    "displayName": "ERCOT North Hub",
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
                    "nodeCode": "HB_INCOMPLETE",
                    "externalNodeId": "HB_INCOMPLETE",
                    "displayName": "ERCOT Incomplete Hub",
                    "nodeKind": "trading_hub",
                    "settlementPointType": "HU",
                    "activeFrom": "2020-01-01",
                },
            ],
        },
    )
    editor.call(
        "iso/nodes/save",
        {
            "requestId": str(uuid4()),
            "networkModelId": caiso_model["id"],
            "nodes": [
                {
                    "nodeCode": "TH_NP15",
                    "externalNodeId": "TH_NP15_GEN-APND",
                    "displayName": "CAISO NP15 Hub",
                    "nodeKind": "hub",
                    "activeFrom": "2020-01-01",
                }
            ],
        },
    )
    editor.call(
        "iso/nodes/save",
        {
            "requestId": str(uuid4()),
            "networkModelId": miso_model["id"],
            "nodes": [
                {
                    "nodeCode": "MISO_HUB",
                    "externalNodeId": "INDY.HUB",
                    "displayName": "MISO Indiana Hub",
                    "nodeKind": "hub",
                    "activeFrom": "2020-01-01",
                },
                {
                    "nodeCode": "MISO_OTHER_HUB",
                    "externalNodeId": "SYNTHETIC.OTHER.HUB",
                    "displayName": "MISO Synthetic Other Hub",
                    "nodeKind": "hub",
                    "activeFrom": "2020-01-01",
                },
            ],
        },
    )

    ftr_cat = trader.call(
        f"iso/ftr/catalog?snapshotId={snap_id}&referenceCatalogId={ref_cat}&referenceRevisionId={ref_rev}"
    )
    nodes_by_iso: dict[tuple[str, str], str] = {
        (n["isoMarketCode"], n["nodeCode"]): n["id"] for n in ftr_cat["nodes"]
    }
    node_a = nodes_by_iso[("pjm", "NODE_A")]
    node_b = nodes_by_iso[("pjm", "NODE_B")]
    node_c = nodes_by_iso[("pjm", "NODE_C")]
    node_conflict = nodes_by_iso[("pjm", "NODE_CONFLICT")]
    node_two_sources = nodes_by_iso[("pjm", "NODE_TWO_SOURCES")]
    hb_north = nodes_by_iso[("ercot", "HB_NORTH")]
    hb_houston = nodes_by_iso[("ercot", "HB_HOUSTON")]
    hb_incomplete = nodes_by_iso[("ercot", "HB_INCOMPLETE")]
    th_np15 = nodes_by_iso[("caiso", "TH_NP15")]
    miso_hub = nodes_by_iso[("miso", "MISO_HUB")]
    miso_other_hub = nodes_by_iso[("miso", "MISO_OTHER_HUB")]

    books = ftr_cat["books"]
    assert len(books) >= 2, books
    book1_id: str = books[0]["id"]
    book2_id: str = books[1]["id"]
    le = ftr_cat["legalEntities"][0]
    cp = ftr_cat["counterparties"][0]

    pjm_acct = editor.call(
        "iso/ftr/accounts/save",
        {
            "requestId": str(uuid4()),
            "isoReferenceCatalogId": ref_cat,
            "isoReferenceRevisionId": ref_rev,
            "isoMarketCode": "pjm",
            "externalAccountId": "PJM-VIRT-01",
            "displayName": "PJM Virtual Desk Account",
            "accountRole": "ftr_participant",
            "effectiveFrom": "2020-01-01",
            "legalEntityId": le["id"],
            "legalEntityRevision": le["revision"],
        },
    )
    ercot_acct = editor.call(
        "iso/ftr/accounts/save",
        {
            "requestId": str(uuid4()),
            "isoReferenceCatalogId": ref_cat,
            "isoReferenceRevisionId": ref_rev,
            "isoMarketCode": "ercot",
            "externalAccountId": "ERCOT-VIRT-01",
            "displayName": "ERCOT Virtual Desk Account",
            "accountRole": "qse",
            "effectiveFrom": "2020-01-01",
            "legalEntityId": le["id"],
            "legalEntityRevision": le["revision"],
        },
    )
    caiso_acct = editor.call(
        "iso/ftr/accounts/save",
        {
            "requestId": str(uuid4()),
            "isoReferenceCatalogId": ref_cat,
            "isoReferenceRevisionId": ref_rev,
            "isoMarketCode": "caiso",
            "externalAccountId": "CAISO-VIRT-01",
            "displayName": "CAISO Convergence Account",
            "accountRole": "ftr_participant",
            "effectiveFrom": "2020-01-01",
            "legalEntityId": le["id"],
            "legalEntityRevision": le["revision"],
        },
    )
    miso_acct = editor.call(
        "iso/ftr/accounts/save",
        {
            "requestId": str(uuid4()),
            "isoReferenceCatalogId": ref_cat,
            "isoReferenceRevisionId": ref_rev,
            "isoMarketCode": "miso",
            "externalAccountId": "MISO-VIRT-01",
            "displayName": "MISO Virtual Account",
            "accountRole": "ftr_participant",
            "effectiveFrom": "2020-01-01",
            "legalEntityId": le["id"],
            "legalEntityRevision": le["revision"],
        },
    )
    pjm_map = trader.call(
        "iso/ftr/account-mappings/save",
        {
            "requestId": str(uuid4()),
            "isoAccountId": pjm_acct["accountId"],
            "bookId": book1_id,
            "counterpartyId": cp["id"],
            "counterpartyRevision": cp["revision"],
        },
    )

    # 2. Verify backend DST operating-day compiler across 23h/24h/25h and fixed-EST MISO
    pjm_spring = trader.call(
        "iso/virtuals/operating-hours?iso=pjm&operatingDate=2020-03-08"
    )
    assert pjm_spring["hourCount"] == 23, pjm_spring

    pjm_fallback = trader.call(
        "iso/virtuals/operating-hours?iso=pjm&operatingDate=2020-11-01"
    )
    assert pjm_fallback["hourCount"] == 25, pjm_fallback
    hb1_slots = [h for h in pjm_fallback["hours"] if h["hourBeginning"] == 1]
    assert [h["dstOccurrence"] for h in hb1_slots] == [1, 2], hb1_slots

    miso_spring = trader.call(
        "iso/virtuals/operating-hours?iso=miso&operatingDate=2020-03-08"
    )
    assert miso_spring["hourCount"] == 24, (
        f"MISO fixed-EST must have 24h on 2020-03-08, got {miso_spring}"
    )

    pjm_dec18 = trader.call(
        "iso/virtuals/operating-hours?iso=pjm&operatingDate=2020-12-18"
    )
    assert pjm_dec18["hourCount"] == 24, pjm_dec18
    pjm_dec18_settled = [
        h for h in pjm_dec18["hours"] if _parse_utc(h["hourEndUtc"]) <= dec18_at
    ]
    pjm_dec18_open = [
        h for h in pjm_dec18["hours"] if _parse_utc(h["hourEndUtc"]) > dec18_at
    ]
    assert len(pjm_dec18_settled) > 0 and len(pjm_dec18_open) > 0, (
        f"Expected mixed settled/open hours on 2020-12-18 vs {dec18['at']}"
    )

    ercot_dec17 = trader.call(
        "iso/virtuals/operating-hours?iso=ercot&operatingDate=2020-12-17"
    )
    assert ercot_dec17["hourCount"] == 24
    assert ercot_dec17["expectedRtSourcePolicy"] == "hourly_mean_15m_spp_v1"

    caiso_dec17 = trader.call(
        "iso/virtuals/operating-hours?iso=caiso&operatingDate=2020-12-17"
    )
    assert caiso_dec17["hourCount"] == 24
    assert caiso_dec17["expectedRtSourcePolicy"] == "hourly_mean_15m_fmm_lmp_v1"

    # 3. Seed RT LMP / SPP / FMM actuals across all 4 ISOs
    def save_source(
        nid: str,
        provider: str,
        dataset: str,
        interval_minutes: int,
        role: str,
        market: str = "RT",
    ) -> str:
        res = editor.call(
            "iso/lmp/sources/save",
            {
                "requestId": str(uuid4()),
                "nodeId": nid,
                "isoReferenceCatalogId": ref_cat,
                "isoReferenceRevisionId": ref_rev,
                "provider": provider,
                "dataset": dataset,
                "market": market,
                "intervalMinutes": interval_minutes,
                "seriesRole": role,
            },
        )
        return str(res["id"])

    def import_csv(source_id: str, csv_text: str) -> dict[str, Any]:
        return editor.call(
            "iso/lmp/import",
            {
                "requestId": str(uuid4()),
                "sourceId": source_id,
                "provenanceKind": "SyntheticFixture",
                "fileFormat": "csv",
                "fileContent": csv_text,
            },
        )

    # PJM NODE_A: 60m hourly-integrated RT LMP (36.00) AND 12x5m physical RT LMP (alternating 34/38 -> exact mean 36.00)
    src_a_60 = save_source(node_a, "PJM", "rt_hrl_lmps", 60, "rt_virtual_hourly_lmp")
    src_a_5 = save_source(
        node_a, "PJM", "rt_five_min_lmps", 5, "rt_physical_interval_lmp"
    )
    import_csv(
        src_a_60,
        _build_lmp_csv(
            pjm_fallback["hours"],
            interval_minutes=60,
            values_fn=lambda _h, _s: ("36.00", "30.00", "5.00", "1.00"),
        ),
    )
    import_csv(
        src_a_5,
        _build_lmp_csv(
            pjm_fallback["hours"],
            interval_minutes=5,
            values_fn=lambda _h, s: (
                ("34.00", "28.00", "5.00", "1.00")
                if s < 6
                else ("38.00", "32.00", "5.00", "1.00")
            ),
        ),
    )

    # PJM NODE_B: ONLY 12x5m RT LMP (exact mean 36.00 -> must equal NODE_A 60m)
    src_b_5 = save_source(
        node_b, "PJM", "rt_five_min_lmps", 5, "rt_physical_interval_lmp"
    )
    import_csv(
        src_b_5,
        _build_lmp_csv(
            pjm_fallback["hours"],
            interval_minutes=5,
            values_fn=lambda _h, s: (
                ("34.00", "28.00", "5.00", "1.00")
                if s < 6
                else ("38.00", "32.00", "5.00", "1.00")
            ),
        ),
    )

    # PJM NODE_C: 60m RT LMP on 2020-11-01 (congestion 11.00, loss 2.50 -> UTC spread vs NODE_A: cong +6, loss +1.5)
    src_c_60 = save_source(node_c, "PJM", "rt_hrl_lmps", 60, "rt_virtual_hourly_lmp")
    import_csv(
        src_c_60,
        _build_lmp_csv(
            pjm_fallback["hours"],
            interval_minutes=60,
            values_fn=lambda _h, _s: ("43.50", "30.00", "11.00", "2.50"),
        ),
    )

    # PJM NODE_CONFLICT: 60m = 36.00 vs 12x5m mean = 37.00 on hour 0 -> must refuse with iso_virtual_rt_source_conflict
    src_conf_60 = save_source(
        node_conflict, "PJM", "rt_hrl_lmps", 60, "rt_virtual_hourly_lmp"
    )
    src_conf_5 = save_source(
        node_conflict, "PJM", "rt_five_min_lmps", 5, "rt_physical_interval_lmp"
    )
    import_csv(
        src_conf_60,
        _build_lmp_csv(
            pjm_fallback["hours"],
            interval_minutes=60,
            values_fn=lambda _h, _s: ("36.00", "30.00", "5.00", "1.00"),
        ),
    )
    import_csv(
        src_conf_5,
        _build_lmp_csv(
            pjm_fallback["hours"][:1],
            interval_minutes=5,
            values_fn=lambda _h, _s: ("37.00", "31.00", "5.00", "1.00"),
        ),
    )

    # PJM 2020-12-18 settled intraday hours ONLY (leaving evening hours open for forward curves!)
    import_csv(
        src_a_60,
        _build_lmp_csv(
            pjm_dec18_settled,
            interval_minutes=60,
            values_fn=lambda _h, _s: ("32.00", "27.00", "4.00", "1.00"),
        ),
    )
    import_csv(
        src_c_60,
        _build_lmp_csv(
            pjm_dec18_settled,
            interval_minutes=60,
            values_fn=lambda _h, _s: ("38.00", "27.00", "9.00", "2.00"),
        ),
    )

    # ERCOT 2020-12-17 4x15m RT SPP (North exact mean = 30.00, Houston exact mean = 42.00 -> spread = +12.00)
    src_ercot_n = save_source(
        hb_north, "ERCOT", "rt_spp_15m", 15, "rt_physical_interval_lmp"
    )
    src_ercot_h = save_source(
        hb_houston, "ERCOT", "rt_spp_15m", 15, "rt_physical_interval_lmp"
    )
    src_ercot_inc = save_source(
        hb_incomplete, "ERCOT", "rt_spp_15m", 15, "rt_physical_interval_lmp"
    )
    import_csv(
        src_ercot_n,
        _build_spp_csv(
            ercot_dec17["hours"],
            values_fn=lambda _h, s: ("20.00", "28.00", "32.00", "40.00")[s],
        ),
    )
    import_csv(
        src_ercot_h,
        _build_spp_csv(
            ercot_dec17["hours"],
            values_fn=lambda _h, s: ("32.00", "40.00", "44.00", "52.00")[s],
        ),
    )
    import_csv(
        src_ercot_inc,
        _build_spp_csv(
            ercot_dec17["hours"],
            values_fn=lambda _h, s: ("32.00", "40.00", "44.00", "52.00")[s],
            sub_count_fn=lambda h: 3 if h == 0 else 4,
        ),
    )

    # CAISO 2020-12-17 4x15m RT FMM LMP (exact mean = 45.00; rt_fmm_lmp requires market='FMM')
    src_caiso_fmm = save_source(
        th_np15, "CAISO", "rt_fmm_15m", 15, "rt_fmm_lmp", market="FMM"
    )
    import_csv(
        src_caiso_fmm,
        _build_lmp_csv(
            caiso_dec17["hours"],
            interval_minutes=15,
            values_fn=lambda _h, s: (
                ("41.00", "35.00", "5.00", "1.00")
                if s < 2
                else ("49.00", "43.00", "5.00", "1.00")
            ),
        ),
    )

    # MISO 2020-03-08 24h fixed-EST RT hourly LMP (28.00)
    src_miso_60 = save_source(
        miso_hub, "MISO", "rt_hrl_lmps", 60, "rt_virtual_hourly_lmp"
    )
    import_csv(
        src_miso_60,
        _build_lmp_csv(
            miso_spring["hours"],
            interval_minutes=60,
            values_fn=lambda _h, _s: ("28.00", "24.00", "3.00", "1.00"),
        ),
    )

    def make_slots(
        hours: list[dict[str, Any]], mw: str, da_price: str
    ) -> list[dict[str, Any]]:
        return [
            {
                "hourStartUtc": h["hourStartUtc"],
                "hourEndUtc": h["hourEndUtc"],
                "hourBeginning": h["hourBeginning"],
                "dstOccurrence": h["dstOccurrence"],
                "clearedMw": mw,
                "clearedDaPrice": da_price,
            }
            for h in hours
        ]

    # 4. Book PJM 25h DST fall-back INC + D238 replay/409 + D516 cross-book instrument reuse
    pjm_inc_req: dict[str, Any] = {
        "requestId": str(uuid4()),
        "snapshotId": snap_id,
        "tradeId": None,
        "bookId": book1_id,
        "definitionRevisionId": def_rev,
        "isoReferenceCatalogId": ref_cat,
        "isoReferenceRevisionId": ref_rev,
        "isoMarketCode": "pjm",
        "isoAccountId": pjm_acct["accountId"],
        "operatingDate": "2020-11-01",
        "virtualKind": "virtual_supply",
        "sourceNodeId": node_a,
        "sinkNodeId": None,
        "settlementPolicy": "energy_da_rt_spread_v1",
        "rtSourcePolicy": "hourly_integrated_rt_lmp_v1",
        "valuationPolicy": "intraday_rt_forward_mark_v1",
        "paymentAtUtc": "2020-11-08T18:00:00Z",
        "tradeDate": "2020-10-31",
        "legalEntityId": le["id"],
        "legalEntityRevision": le["revision"],
        "counterpartyId": cp["id"],
        "counterpartyRevision": cp["revision"],
        "slots": make_slots(pjm_fallback["hours"], "10", "40.00"),
        "quantityScale": "1",
        "externalStripId": "PJM-20201101-INC-A",
        "memo": "Synthetic PJM 25h fall-back INC",
    }
    pjm_inc_1 = trader.call("iso/virtuals/book", pjm_inc_req)
    assert pjm_inc_1["instrumentReused"] is False, pjm_inc_1

    # D238 exact replay and 409 conflict
    pjm_inc_replay = trader.call("iso/virtuals/book", pjm_inc_req)
    assert pjm_inc_replay["tradeId"] == pjm_inc_1["tradeId"], pjm_inc_replay
    trader.call(
        "iso/virtuals/book",
        {**pjm_inc_req, "memo": "Conflicting replay memo"},
        expected=409,
    )

    # D516 cross-book unit reuse: identical 25h economic strip in book2 with quantityScale = 0.5
    pjm_inc_book2 = trader.call(
        "iso/virtuals/book",
        {
            **pjm_inc_req,
            "requestId": str(uuid4()),
            "bookId": book2_id,
            "quantityScale": "0.5",
            "externalStripId": "PJM-20201101-INC-A-B2",
        },
    )
    assert pjm_inc_book2["instrumentReused"] is True, pjm_inc_book2
    assert pjm_inc_book2["instrumentId"] == pjm_inc_1["instrumentId"]
    assert pjm_inc_book2["bindingId"] != pjm_inc_1["bindingId"]

    # PJM 25h INC on NODE_B (12x5m physical RT LMP only -> must equal NODE_A 60m exact PV = +1000)
    pjm_inc_5m = trader.call(
        "iso/virtuals/book",
        {
            **pjm_inc_req,
            "requestId": str(uuid4()),
            "sourceNodeId": node_b,
            "externalStripId": "PJM-20201101-INC-B-5M",
        },
    )

    # Negative policy guard checks (422)
    trader.call(
        "iso/virtuals/book",
        {
            **pjm_inc_req,
            "requestId": str(uuid4()),
            "sinkNodeId": node_c,
        },
        expected=422,
    )
    trader.call(
        "iso/virtuals/book",
        {
            **pjm_inc_req,
            "requestId": str(uuid4()),
            "settlementPolicy": "pjm_utc_congestion_plus_loss_v1",
        },
        expected=422,
    )
    trader.call(
        "iso/virtuals/book",
        {
            **pjm_inc_req,
            "requestId": str(uuid4()),
            "isoMarketCode": "ercot",
            "isoAccountId": ercot_acct["accountId"],
            "sourceNodeId": hb_north,
            "sinkNodeId": hb_houston,
            "virtualKind": "up_to_congestion",
            "settlementPolicy": "pjm_utc_congestion_only_v1",
            "rtSourcePolicy": "hourly_mean_15m_spp_v1",
            "operatingDate": "2020-12-17",
            "slots": make_slots(ercot_dec17["hours"], "5", "9.00"),
        },
        expected=422,
    )

    # 5. Book PJM 2020-12-18 intraday mixed strips for RiskEngine + Worker parity + UTC loss toggle
    dec_intraday = trader.call(
        "iso/virtuals/book",
        {
            **pjm_inc_req,
            "requestId": str(uuid4()),
            "operatingDate": "2020-12-18",
            "virtualKind": "virtual_demand",
            "sourceNodeId": node_a,
            "sinkNodeId": None,
            "settlementPolicy": "energy_da_rt_spread_v1",
            "rtSourcePolicy": "hourly_integrated_rt_lmp_v1",
            "valuationPolicy": "intraday_rt_forward_mark_v1",
            "paymentAtUtc": "2020-12-24T18:00:00Z",
            "tradeDate": "2020-12-17",
            "slots": make_slots(pjm_dec18["hours"], "10", "30.00"),
            "curves": {
                "rtNodeCurve": {
                    "curveCode": "pjm_node_a_cong",
                    "contractId": contracts["pjm_node_a_cong"],
                }
            },
            "externalStripId": "PJM-20201218-DEC-INTRADAY",
            "memo": "Synthetic PJM intraday DEC with RT forward curve",
        },
    )
    utc_cong_only = trader.call(
        "iso/virtuals/book",
        {
            **pjm_inc_req,
            "requestId": str(uuid4()),
            "operatingDate": "2020-12-18",
            "virtualKind": "up_to_congestion",
            "sourceNodeId": node_a,
            "sinkNodeId": node_c,
            "settlementPolicy": "pjm_utc_congestion_only_v1",
            "rtSourcePolicy": "hourly_integrated_rt_lmp_v1",
            "valuationPolicy": "intraday_rt_forward_mark_v1",
            "paymentAtUtc": "2020-12-24T18:00:00Z",
            "tradeDate": "2020-12-17",
            "slots": make_slots(pjm_dec18["hours"], "10", "3.00"),
            "curves": {
                "rtSinkCurve": {
                    "curveCode": "pjm_node_c_cong",
                    "contractId": contracts["pjm_node_c_cong"],
                },
                "rtSourceCurve": {
                    "curveCode": "pjm_node_a_cong",
                    "contractId": contracts["pjm_node_a_cong"],
                },
            },
            "externalStripId": "PJM-20201218-UTC-CONG",
            "memo": "Synthetic PJM UTC congestion-only",
        },
    )
    # Loss curves must be refused when congestion-only policy is selected
    trader.call(
        "iso/virtuals/book",
        {
            **pjm_inc_req,
            "requestId": str(uuid4()),
            "operatingDate": "2020-12-18",
            "virtualKind": "up_to_congestion",
            "sourceNodeId": node_a,
            "sinkNodeId": node_c,
            "settlementPolicy": "pjm_utc_congestion_only_v1",
            "rtSourcePolicy": "hourly_integrated_rt_lmp_v1",
            "valuationPolicy": "intraday_rt_forward_mark_v1",
            "paymentAtUtc": "2020-12-24T18:00:00Z",
            "tradeDate": "2020-12-17",
            "slots": make_slots(pjm_dec18["hours"], "10", "3.00"),
            "curves": {
                "rtSinkCurve": {
                    "curveCode": "pjm_node_c_cong",
                    "contractId": contracts["pjm_node_c_cong"],
                },
                "rtSourceCurve": {
                    "curveCode": "pjm_node_a_cong",
                    "contractId": contracts["pjm_node_a_cong"],
                },
                "rtSinkLossCurve": {
                    "curveCode": "pjm_node_d_cong",
                    "contractId": contracts["pjm_node_d_cong"],
                },
            },
        },
        expected=422,
    )
    utc_cong_loss = trader.call(
        "iso/virtuals/book",
        {
            **pjm_inc_req,
            "requestId": str(uuid4()),
            "operatingDate": "2020-12-18",
            "virtualKind": "up_to_congestion",
            "sourceNodeId": node_a,
            "sinkNodeId": node_c,
            "settlementPolicy": "pjm_utc_congestion_plus_loss_v1",
            "rtSourcePolicy": "hourly_integrated_rt_lmp_v1",
            "valuationPolicy": "intraday_rt_forward_mark_v1",
            "paymentAtUtc": "2020-12-24T18:00:00Z",
            "tradeDate": "2020-12-17",
            "slots": make_slots(pjm_dec18["hours"], "10", "3.00"),
            "curves": {
                "rtSinkCurve": {
                    "curveCode": "pjm_node_c_cong",
                    "contractId": contracts["pjm_node_c_cong"],
                },
                "rtSourceCurve": {
                    "curveCode": "pjm_node_a_cong",
                    "contractId": contracts["pjm_node_a_cong"],
                },
                "rtSinkLossCurve": {
                    "curveCode": "pjm_node_d_cong",
                    "contractId": contracts["pjm_node_d_cong"],
                },
                "rtSourceLossCurve": {
                    "curveCode": "pjm_node_b_cong",
                    "contractId": contracts["pjm_node_b_cong"],
                },
            },
            "externalStripId": "PJM-20201218-UTC-CONG-LOSS",
            "memo": "Synthetic PJM UTC congestion + marginal loss",
        },
    )
    dec_dart_mark = trader.call(
        "iso/virtuals/book",
        {
            **pjm_inc_req,
            "requestId": str(uuid4()),
            "operatingDate": "2020-12-18",
            "virtualKind": "virtual_demand",
            "sourceNodeId": node_a,
            "sinkNodeId": None,
            "settlementPolicy": "energy_da_rt_spread_v1",
            "rtSourcePolicy": "hourly_integrated_rt_lmp_v1",
            "valuationPolicy": "explicit_dart_spread_mark_v1",
            "paymentAtUtc": "2020-12-24T18:00:00Z",
            "tradeDate": "2020-12-17",
            "slots": make_slots(pjm_dec18["hours"], "10", "30.00"),
            "curves": {
                "dartSpreadCurve": {
                    "curveCode": "pjm_ac_spread",
                    "contractId": contracts["pjm_ac_spread"],
                }
            },
            "externalStripId": "PJM-20201218-DEC-DART",
            "memo": "Synthetic PJM DEC explicit DART spread mark",
        },
    )
    inc_dart_mark = trader.call(
        "iso/virtuals/book",
        {
            **pjm_inc_req,
            "requestId": str(uuid4()),
            "operatingDate": "2020-12-18",
            "virtualKind": "virtual_supply",
            "sourceNodeId": node_a,
            "sinkNodeId": None,
            "settlementPolicy": "energy_da_rt_spread_v1",
            "rtSourcePolicy": "hourly_integrated_rt_lmp_v1",
            "valuationPolicy": "explicit_dart_spread_mark_v1",
            "paymentAtUtc": "2020-12-24T18:00:00Z",
            "tradeDate": "2020-12-17",
            "slots": make_slots(pjm_dec18["hours"], "10", "30.00"),
            "curves": {
                "dartSpreadCurve": {
                    "curveCode": "pjm_ac_spread",
                    "contractId": contracts["pjm_ac_spread"],
                }
            },
            "externalStripId": "PJM-20201218-INC-DART",
            "memo": "Synthetic PJM INC explicit DART spread mark (offsets DEC)",
        },
    )

    # 6. Book ERCOT 4x15m DAM PTP (complete + incomplete refusal), CAISO 4x15m FMM INC, MISO 24h fixed-EST DEC
    ercot_ptp = trader.call(
        "iso/virtuals/book",
        {
            **pjm_inc_req,
            "requestId": str(uuid4()),
            "isoMarketCode": "ercot",
            "isoAccountId": ercot_acct["accountId"],
            "operatingDate": "2020-12-17",
            "virtualKind": "dam_ptp_obligation",
            "sourceNodeId": hb_north,
            "sinkNodeId": hb_houston,
            "settlementPolicy": "ercot_dam_ptp_spp_v1",
            "rtSourcePolicy": "hourly_mean_15m_spp_v1",
            "valuationPolicy": "intraday_rt_forward_mark_v1",
            "paymentAtUtc": "2020-12-24T18:00:00Z",
            "tradeDate": "2020-12-16",
            "slots": make_slots(ercot_dec17["hours"], "5", "9.00"),
            "externalStripId": "ERCOT-20201217-PTP",
            "memo": "Synthetic ERCOT DAM PTP 4x15m SPP",
        },
    )
    caiso_inc = trader.call(
        "iso/virtuals/book",
        {
            **pjm_inc_req,
            "requestId": str(uuid4()),
            "isoMarketCode": "caiso",
            "isoAccountId": caiso_acct["accountId"],
            "operatingDate": "2020-12-17",
            "virtualKind": "virtual_supply",
            "sourceNodeId": th_np15,
            "sinkNodeId": None,
            "settlementPolicy": "energy_da_rt_spread_v1",
            "rtSourcePolicy": "hourly_mean_15m_fmm_lmp_v1",
            "valuationPolicy": "intraday_rt_forward_mark_v1",
            "paymentAtUtc": "2020-12-24T18:00:00Z",
            "tradeDate": "2020-12-16",
            "slots": make_slots(caiso_dec17["hours"], "4", "50.00"),
            "externalStripId": "CAISO-20201217-FMM-INC",
            "memo": "Synthetic CAISO 4x15m FMM INC",
        },
    )
    miso_dec = trader.call(
        "iso/virtuals/book",
        {
            **pjm_inc_req,
            "requestId": str(uuid4()),
            "isoMarketCode": "miso",
            "isoAccountId": miso_acct["accountId"],
            "operatingDate": "2020-03-08",
            "virtualKind": "virtual_demand",
            "sourceNodeId": miso_hub,
            "sinkNodeId": None,
            "settlementPolicy": "energy_da_rt_spread_v1",
            "rtSourcePolicy": "hourly_integrated_rt_lmp_v1",
            "valuationPolicy": "intraday_rt_forward_mark_v1",
            "paymentAtUtc": "2020-03-16T18:00:00Z",
            "tradeDate": "2020-03-07",
            "slots": make_slots(miso_spring["hours"], "5", "25.00"),
            "externalStripId": "MISO-20200308-DEC",
            "memo": "Synthetic MISO fixed-EST 24h DEC",
        },
    )

    if bookings_only:
        return

    # 7. Verify exact valuations, 12x5m == 60m equivalence, signed hourly sums, and Blotter summary tiles
    d_pjm1 = trader.call(
        f"iso/virtuals/trades/{pjm_inc_1['tradeId']}?snapshotId={snap_id}"
    )
    d_pjm2 = trader.call(
        f"iso/virtuals/trades/{pjm_inc_book2['tradeId']}?snapshotId={snap_id}"
    )
    d_pjm5m = trader.call(
        f"iso/virtuals/trades/{pjm_inc_5m['tradeId']}?snapshotId={snap_id}"
    )
    d_ercot = trader.call(
        f"iso/virtuals/trades/{ercot_ptp['tradeId']}?snapshotId={snap_id}"
    )
    d_caiso = trader.call(
        f"iso/virtuals/trades/{caiso_inc['tradeId']}?snapshotId={snap_id}"
    )
    d_miso = trader.call(
        f"iso/virtuals/trades/{miso_dec['tradeId']}?snapshotId={snap_id}"
    )

    assert _exact(d_pjm1["valuation"]["daClearedCash"]) == Fraction(10000), d_pjm1
    assert _exact(d_pjm1["valuation"]["rtFloatingValue"]) == Fraction(-9000), d_pjm1
    assert _exact(d_pjm1["valuation"]["netDartPnl"]) == Fraction(1000), d_pjm1
    assert d_pjm1["valuation"]["totalHours"] == 25
    assert sum(_exact(h["daCash"]) for h in d_pjm1["hours"]) == Fraction(10000), d_pjm1[
        "hours"
    ]
    assert sum(_exact(h["rtCash"]) for h in d_pjm1["hours"]) == Fraction(-9000), d_pjm1[
        "hours"
    ]
    assert all(
        _exact(h["daCash"]) + _exact(h["rtCash"]) == _exact(h["dartPnl"])
        for h in d_pjm1["hours"]
    ), d_pjm1["hours"]
    assert _exact(d_pjm2["valuation"]["netDartPnl"]) == Fraction(500), d_pjm2
    assert _exact(d_pjm5m["valuation"]["netDartPnl"]) == Fraction(1000), (
        f"12x5m RT LMP must match hourly-integrated RT LMP exactly: {d_pjm5m}"
    )
    assert _exact(d_ercot["valuation"]["netDartPnl"]) == Fraction(360), d_ercot
    assert _exact(d_caiso["valuation"]["netDartPnl"]) == Fraction(480), d_caiso
    assert _exact(d_miso["valuation"]["netDartPnl"]) == Fraction(360), d_miso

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
    blotter_v = {
        h["tradeId"]: h
        for h in ws_resp["blotter"]["holdings"]
        if h["instrumentType"] == "iso_virtual"
    }
    assert _exact(blotter_v[pjm_inc_1["tradeId"]]["presentValue"]) == Fraction(1000)
    assert _exact(blotter_v[pjm_inc_book2["tradeId"]]["presentValue"]) == Fraction(500)
    assert _exact(blotter_v[ercot_ptp["tradeId"]]["presentValue"]) == Fraction(360)
    assert _exact(blotter_v[inc_dart_mark["tradeId"]]["presentValue"]) + _exact(
        blotter_v[dec_dart_mark["tradeId"]]["presentValue"]
    ) == Fraction(0), (
        blotter_v[inc_dart_mark["tradeId"]],
        blotter_v[dec_dart_mark["tradeId"]],
    )
    # Verify half-open exclusive deliveryTo (OperatingDate + 1 day)
    assert blotter_v[pjm_inc_1["tradeId"]]["deliveryFrom"] == "2020-11-01"
    assert blotter_v[pjm_inc_1["tradeId"]]["deliveryTo"] == "2020-11-02"

    # 8. Generic RiskEngine repricing + UTC loss-toggle Delta + explicit DART fence + Worker parity
    blotter_before_rev2 = risk_client.call(
        "trading/blotter", {"context": ws_ctx, "view": TRADES_VIEW}
    )
    retained_before_rev2 = {
        "snapshotId": snap_id,
        "convention": "trading_workspace_v1",
        "knowledgeMode": "retained",
        "contextId": blotter_before_rev2["context"]["contextId"],
    }
    risk_cat = risk_client.call(
        "portfolio/risk/catalog",
        {
            "context": retained_before_rev2,
            "bookIds": [book1_id, book2_id],
            "portfolioIds": [],
        },
    )
    open_mwh = Fraction(len(pjm_dec18_open) * 10)

    def find_factor(curve_code: str) -> Any:
        return next(
            f["factor"]
            for f in risk_cat["factors"]
            if f["curves"] == [curve_code] and f["deliveryFrom"] == "2026-07-01"
        )

    fac_node_a = find_factor("pjm_node_a_cong")
    fac_node_d = find_factor("pjm_node_d_cong")
    fac_dart = find_factor("pjm_ac_spread")

    risk_req = {
        "context": retained_before_rev2,
        "bookIds": [book1_id, book2_id],
        "portfolioIds": [],
        "detail": "holdings",
        "stress": [],
        "convention": risk_cat["convention"],
        "numericalPolicy": risk_cat["numericalPolicy"],
        "pricingPolicy": risk_cat["pricingPolicy"],
        "bumps": [
            {
                "factor": fac_node_a,
                "size": "1",
                "convention": risk_cat["bumpConvention"],
            },
            {
                "factor": fac_node_d,
                "size": "1",
                "convention": risk_cat["bumpConvention"],
            },
            {
                "factor": fac_dart,
                "size": "1",
                "convention": risk_cat["bumpConvention"],
            },
        ],
    }
    risk_rep = risk_client.call("portfolio/risk", risk_req)

    def factor_deltas(report: dict[str, Any], idx: int) -> dict[str, Fraction]:
        fac = report["factors"][idx]
        return {
            p["tradeId"]: _exact(p["values"]["delta"])
            for p in fac["positions"]
            if p["values"].get("delta") is not None
        }

    d_node_a = factor_deltas(risk_rep, 0)
    d_node_d = factor_deltas(risk_rep, 1)
    d_dart = factor_deltas(risk_rep, 2)

    assert d_node_a[dec_intraday["tradeId"]] == open_mwh, d_node_a
    assert d_node_a[utc_cong_only["tradeId"]] == -open_mwh, d_node_a
    assert d_node_a[utc_cong_loss["tradeId"]] == -open_mwh, d_node_a
    # Explicit DART spread mark must NOT leak exposure to outright RT node curve and obeys uniform DART = DA - RT
    assert d_node_a.get(dec_dart_mark["tradeId"], Fraction(0)) == Fraction(0), d_node_a
    assert d_node_a.get(inc_dart_mark["tradeId"], Fraction(0)) == Fraction(0), d_node_a
    assert d_dart[inc_dart_mark["tradeId"]] == open_mwh, d_dart
    assert d_dart[dec_dart_mark["tradeId"]] == -open_mwh, d_dart
    assert d_dart[inc_dart_mark["tradeId"]] + d_dart[
        dec_dart_mark["tradeId"]
    ] == Fraction(0), d_dart
    # PJM UTC loss toggle: congestion-only has ZERO sensitivity to sink loss curve; congestion+loss has exact +open_mwh!
    assert d_node_d.get(utc_cong_only["tradeId"], Fraction(0)) == Fraction(0), d_node_d
    assert d_node_d[utc_cong_loss["tradeId"]] == open_mwh, d_node_d

    if run_worker is not None:
        job = risk_client.call(
            "portfolio/risk/jobs", {"requestId": str(uuid4()), "request": risk_req}
        )
        run_worker()
        completed = risk_client.call(f"portfolio/risk/jobs/{job['id']}")
        deadline = time.monotonic() + 15
        while (
            completed["state"] not in ("completed", "failed")
            and time.monotonic() < deadline
        ):
            time.sleep(0.2)
            completed = risk_client.call(f"portfolio/risk/jobs/{job['id']}")
        assert completed["state"] == "completed", completed
        w_rep = completed["result"]
        assert factor_deltas(w_rep, 0) == d_node_a
        assert factor_deltas(w_rep, 1) == d_node_d
        assert factor_deltas(w_rep, 2) == d_dart

    # 8b. Refusal & Blotter unavailableReason diagnostics: conflicting 60m vs 12x5m, incomplete 3x15m SPP, and missing RT actuals (P1-1)
    pjm_inc_conflict = trader.call(
        "iso/virtuals/book",
        {
            **pjm_inc_req,
            "requestId": str(uuid4()),
            "sourceNodeId": node_conflict,
            "externalStripId": "PJM-20201101-INC-CONF",
        },
    )
    ercot_ptp_inc = trader.call(
        "iso/virtuals/book",
        {
            **pjm_inc_req,
            "requestId": str(uuid4()),
            "isoMarketCode": "ercot",
            "isoAccountId": ercot_acct["accountId"],
            "operatingDate": "2020-12-17",
            "virtualKind": "dam_ptp_obligation",
            "sourceNodeId": hb_north,
            "sinkNodeId": hb_incomplete,
            "settlementPolicy": "ercot_dam_ptp_spp_v1",
            "rtSourcePolicy": "hourly_mean_15m_spp_v1",
            "valuationPolicy": "intraday_rt_forward_mark_v1",
            "paymentAtUtc": "2020-12-24T18:00:00Z",
            "tradeDate": "2020-12-16",
            "slots": make_slots(ercot_dec17["hours"], "5", "9.00"),
            "externalStripId": "ERCOT-20201217-PTP-INC",
            "memo": "Synthetic ERCOT DAM PTP incomplete 3x15m refusal",
        },
    )
    pjm_missing_rt = trader.call(
        "iso/virtuals/book",
        {
            **pjm_inc_req,
            "requestId": str(uuid4()),
            "operatingDate": "2020-03-08",
            "paymentAtUtc": "2020-03-16T18:00:00Z",
            "tradeDate": "2020-03-07",
            "slots": make_slots(pjm_spring["hours"], "2", "35.00"),
            "externalStripId": "PJM-20200308-INC-NO-RT",
            "memo": "Synthetic PJM 23h spring-forward INC awaiting RT actuals",
        },
    )
    d_conf = trader.call(
        f"iso/virtuals/trades/{pjm_inc_conflict['tradeId']}?snapshotId={snap_id}"
    )
    d_ercot_inc = trader.call(
        f"iso/virtuals/trades/{ercot_ptp_inc['tradeId']}?snapshotId={snap_id}"
    )
    d_missing = trader.call(
        f"iso/virtuals/trades/{pjm_missing_rt['tradeId']}?snapshotId={snap_id}"
    )
    assert d_conf["valuation"] is None and d_conf["valuationError"] is not None, d_conf
    assert (
        d_ercot_inc["valuation"] is None and d_ercot_inc["valuationError"] is not None
    ), d_ercot_inc
    assert d_missing["valuation"] is None and d_missing["valuationError"] is not None, (
        d_missing
    )

    ws_err = trader.call(
        "trading/workspace",
        {
            "context": ws_ctx,
            "view": TRADES_VIEW,
            "summaries": [],
            "bookingCatalog": "directory",
        },
    )
    blotter_err = {
        h["tradeId"]: h
        for h in ws_err["blotter"]["holdings"]
        if h["instrumentType"] == "iso_virtual"
    }
    assert blotter_err[pjm_inc_conflict["tradeId"]]["unavailableReason"] is not None
    assert blotter_err[ercot_ptp_inc["tradeId"]]["unavailableReason"] is not None
    assert blotter_err[pjm_missing_rt["tradeId"]]["unavailableReason"] is not None
    # RiskEngine must refuse explicitly (never silently drop a conflicting holding)
    blotter_with_err = risk_client.call(
        "trading/blotter", {"context": ws_ctx, "view": TRADES_VIEW}
    )
    conflict_cat = risk_client.call(
        "portfolio/risk/catalog",
        {
            "context": {
                "snapshotId": snap_id,
                "convention": "trading_workspace_v1",
                "knowledgeMode": "retained",
                "contextId": blotter_with_err["context"]["contextId"],
            },
            "bookIds": [book1_id],
            "portfolioIds": [],
        },
        expected=409,
    )
    assert conflict_cat["code"] == "iso_virtual_rt_source_conflict", conflict_cat

    # 8c. D220: two real-time sources on a node leave only the virtual on that node unvalued, and risk refuses it
    two_sources = trader.call(
        "iso/virtuals/book",
        {
            **pjm_inc_req,
            "requestId": str(uuid4()),
            "sourceNodeId": node_two_sources,
            "externalStripId": "PJM-20201101-INC-TWO",
        },
    )
    for provider, dataset in (("PJM", "rt_hrl_lmps"), ("OPERATOR_FILE", "rt_copy")):
        save_source(node_two_sources, provider, dataset, 60, "rt_virtual_hourly_lmp")
    report = trader.call(
        "trading/workspace",
        {
            "context": ws_ctx,
            "view": TRADES_VIEW,
            "summaries": [],
            "bookingCatalog": "directory",
        },
    )["blotter"]
    values = {
        h["tradeId"]: (h["presentValue"], h["unavailableReason"])
        for h in report["holdings"]
    }
    assert values.pop(two_sources["tradeId"]) == (
        None,
        "iso_virtual_rt_source_ambiguous",
    )
    assert values == {
        h["tradeId"]: (h["presentValue"], h["unavailableReason"])
        for h in ws_err["blotter"]["holdings"]
    }
    assert _exact(values[pjm_inc_1["tradeId"]][0]) == Fraction(1000), values
    # The trade list and the trade's own detail read the same evidence
    listed = {
        t["tradeId"]: t
        for t in trader.call(f"iso/virtuals/trades?snapshotId={snap_id}&iso=pjm")[
            "trades"
        ]
    }
    assert _exact(listed[pjm_inc_1["tradeId"]]["netDartPnl"]) == Fraction(1000)
    ambiguous = "Multiple visible real-time LMP sources match this pricing node and role; resolve the duplicate source before valuing."
    assert (
        listed[two_sources["tradeId"]]["netDartPnl"],
        listed[two_sources["tradeId"]]["valuationError"],
    ) == (None, ambiguous), listed[two_sources["tradeId"]]
    detail = trader.call(
        f"iso/virtuals/trades/{two_sources['tradeId']}?snapshotId={snap_id}"
    )
    assert (detail["valuation"], detail["valuationError"]) == (None, ambiguous), detail
    current = risk_client.call(
        "trading/blotter", {"context": ws_ctx, "view": TRADES_VIEW}
    )
    refused = risk_client.call(
        "portfolio/risk/catalog",
        {
            "context": {
                "snapshotId": snap_id,
                "convention": "trading_workspace_v1",
                "knowledgeMode": "retained",
                "contextId": current["context"]["contextId"],
            },
            "bookIds": [book1_id],
            "portfolioIds": [],
        },
        expected=422,
    )
    assert refused["code"] == "iso_virtual_rt_source_ambiguous", refused
    refused = trader.call(
        "iso/virtuals/determinations/record",
        {
            "requestId": str(uuid4()),
            "snapshotId": snap_id,
            "tradeId": two_sources["tradeId"],
        },
        expected=422,
    )
    assert refused["code"] == "iso_virtual_rt_source_ambiguous", refused
    print(
        "PASS ISO virtual node with two real-time sources: its position alone is unvalued in the workspace and the trade list, and risk and determination refuse it",
        flush=True,
    )

    # 9. Daily cleared virtual award CSV intake + 1 MB cap + atomic multi-strip booking + 409 double-book guard
    csv_lines = [
        (
            "external_award_id,external_account_id,operating_date,virtual_kind,source_node_code,sink_node_code,"
            "hour_start_utc,hour_end_utc,hour_beginning,dst_occurrence,cleared_mw,cleared_da_price,"
            "cleared_da_source_price,cleared_da_sink_price,settlement_policy,rt_source_policy,valuation_policy,currency_code"
        )
    ]
    for idx, h in enumerate(pjm_fallback["hours"]):
        csv_lines.append(
            f"AWD-INC-{idx:02d},PJM-VIRT-01,2020-11-01,virtual_supply,NODE_A,,"
            f"{h['hourStartUtc']},{h['hourEndUtc']},{h['hourBeginning']},{h['dstOccurrence']},"
            f"2,42.00,,,energy_da_rt_spread_v1,hourly_integrated_rt_lmp_v1,intraday_rt_forward_mark_v1,usd"
        )
        csv_lines.append(
            f"AWD-UTC-{idx:02d},PJM-VIRT-01,2020-11-01,up_to_congestion,NODE_A,NODE_C,"
            f"{h['hourStartUtc']},{h['hourEndUtc']},{h['hourBeginning']},{h['dstOccurrence']},"
            f"3,4.00,5.00,9.00,pjm_utc_congestion_only_v1,hourly_integrated_rt_lmp_v1,intraday_rt_forward_mark_v1,usd"
        )
    award_csv = "\n".join(csv_lines) + "\n"
    imp_req = {
        "requestId": str(uuid4()),
        "isoReferenceCatalogId": ref_cat,
        "isoReferenceRevisionId": ref_rev,
        "isoMarketCode": "pjm",
        "provenanceKind": "SyntheticFixture",
        "fileFormat": "csv",
        "fileContent": award_csv,
        "networkModelId": pjm_model["id"],
    }
    imp_res = editor.call("iso/virtuals/awards/import", imp_req)
    assert imp_res["insertedRows"] == 50 and imp_res["insertedStrips"] == 2, imp_res

    # Exact D238 replay with same requestId returns first outcome with replayed=True (P2-5)
    imp_replay = editor.call("iso/virtuals/awards/import", imp_req)
    assert (
        imp_replay["replayed"] is True and imp_replay["batchId"] == imp_res["batchId"]
    ), imp_replay

    # Identical payload re-import with new requestId is idempotent (0 inserted, 50 duplicate)
    imp_dup = editor.call(
        "iso/virtuals/awards/import", {**imp_req, "requestId": str(uuid4())}
    )
    assert (
        imp_dup["insertedRows"] == 0
        and imp_dup["duplicateRows"] == 50
        and imp_dup["batchId"] == imp_res["batchId"]
    ), imp_dup

    # Partial-overlap strip re-import with a new award ID on an existing stripKey -> 409 (P2-5)
    partial_lines = [csv_lines[0]]
    for idx, h in enumerate(pjm_fallback["hours"]):
        aid = f"AWD-INC-{idx:02d}" if idx < 24 else "AWD-INC-NEW-24"
        partial_lines.append(
            f"{aid},PJM-VIRT-01,2020-11-01,virtual_supply,NODE_A,,"
            f"{h['hourStartUtc']},{h['hourEndUtc']},{h['hourBeginning']},{h['dstOccurrence']},"
            f"2,42.00,,,energy_da_rt_spread_v1,hourly_integrated_rt_lmp_v1,intraday_rt_forward_mark_v1,usd"
        )
    editor.call(
        "iso/virtuals/awards/import",
        {
            **imp_req,
            "requestId": str(uuid4()),
            "fileContent": "\n".join(partial_lines) + "\n",
        },
        expected=409,
    )

    # Conflicting payload with same requestId -> 409
    editor.call(
        "iso/virtuals/awards/import",
        {**imp_req, "provenanceKind": "OperatorRetainedFile"},
        expected=409,
    )
    # Oversized > 1 MB payload refused (422)
    editor.call(
        "iso/virtuals/awards/import",
        {**imp_req, "requestId": str(uuid4()), "fileContent": "x" * (1024 * 1024 + 64)},
        expected=422,
    )

    batches = trader.call("iso/virtuals/awards/batches?iso=pjm")
    batch_strips = [s for s in batches["strips"] if s["batchId"] == imp_res["batchId"]]
    assert len(batch_strips) == 2, batches
    assert all(s["bookedTradeId"] is None for s in batch_strips), batch_strips

    book_batch_req = {
        "requestId": str(uuid4()),
        "snapshotId": snap_id,
        "definitionRevisionId": def_rev,
        "tradeDate": "2020-10-31",
        "paymentAtUtc": "2020-11-08T18:00:00Z",
        "strips": [
            {
                "batchId": s["batchId"],
                "stripKey": s["stripKey"],
                "accountMappingId": pjm_map["mappingId"],
            }
            for s in batch_strips
        ],
        "memo": "Synthetic atomic multi-strip intake booking",
    }
    booked_batch = trader.call("iso/virtuals/awards/book", book_batch_req)
    assert len(booked_batch["bookings"]) == 2, booked_batch
    # Replay returns first outcome; new requestId for already-booked strip refuses with 409
    booked_replay = trader.call("iso/virtuals/awards/book", book_batch_req)
    assert booked_replay["bookings"] == booked_batch["bookings"]
    trader.call(
        "iso/virtuals/awards/book",
        {**book_batch_req, "requestId": str(uuid4())},
        expected=409,
    )

    # Check the booked UTC strip exact valuation: 25h x 3 MW = 75 MWh, DA spread=4.00, RT cong spread=(11-5)=6.00 -> +150.00!
    utc_booked = next(
        b for b in booked_batch["bookings"] if "up_to_congestion" in b["stripKey"]
    )
    utc_booked_det = trader.call(
        f"iso/virtuals/trades/{utc_booked['tradeId']}?snapshotId={snap_id}"
    )
    assert _exact(utc_booked_det["valuation"]["netDartPnl"]) == Fraction(150), (
        utc_booked_det
    )

    # Staged stripKey values longer than 128 chars (up to 256 in award_rows) must book cleanly
    # with external_strip_id bounded to <= 128 chars while preserving the trailing 16-hex hash.
    long_csv_lines = [csv_lines[0]]
    for idx, h in enumerate(pjm_fallback["hours"]):
        long_csv_lines.append(
            f"AWD-UTC-LOSS-{idx:02d},PJM-VIRT-01,2020-11-01,up_to_congestion,NODE_A,NODE_C,"
            f"{h['hourStartUtc']},{h['hourEndUtc']},{h['hourBeginning']},{h['dstOccurrence']},"
            f"1,5.00,5.00,10.00,pjm_utc_congestion_plus_loss_v1,hourly_integrated_rt_lmp_v1,"
            f"intraday_rt_forward_mark_v1,usd"
        )
    long_imp = editor.call(
        "iso/virtuals/awards/import",
        {
            **imp_req,
            "requestId": str(uuid4()),
            "fileContent": "\n".join(long_csv_lines) + "\n",
        },
    )
    assert long_imp["insertedRows"] == 25 and long_imp["insertedStrips"] == 1, long_imp
    long_batches = trader.call("iso/virtuals/awards/batches?iso=pjm")
    long_strip = next(
        s for s in long_batches["strips"] if s["batchId"] == long_imp["batchId"]
    )
    assert len(long_strip["stripKey"]) > 128, long_strip["stripKey"]
    long_book_req = {
        "requestId": str(uuid4()),
        "snapshotId": snap_id,
        "definitionRevisionId": def_rev,
        "tradeDate": "2020-10-31",
        "paymentAtUtc": "2020-11-08T18:00:00Z",
        "strips": [
            {
                "batchId": long_strip["batchId"],
                "stripKey": long_strip["stripKey"],
                "accountMappingId": pjm_map["mappingId"],
            }
        ],
        "memo": "Synthetic >128-char stripKey intake booking regression",
    }
    long_booked = trader.call("iso/virtuals/awards/book", long_book_req)
    assert len(long_booked["bookings"]) == 1, long_booked
    assert long_booked["bookings"][0]["stripKey"] == long_strip["stripKey"], long_booked
    persisted_ext_strip = query(
        "SELECT external_strip_id FROM trading.iso_virtual_trade_revisions "
        f"WHERE catalog_id='{manifest['catalogId']}' "
        f"AND trade_id='{long_booked['bookings'][0]['tradeId']}' AND revision=1;"
    ).strip()
    assert 1 <= len(persisted_ext_strip) <= 128, persisted_ext_strip
    assert persisted_ext_strip.endswith(long_strip["stripKey"][-17:]), (
        persisted_ext_strip,
        long_strip["stripKey"],
    )

    # 10. Immutable DART determination recording + idempotent second call
    det_req = {
        "requestId": str(uuid4()),
        "snapshotId": snap_id,
        "tradeId": pjm_inc_1["tradeId"],
    }
    det1 = trader.call("iso/virtuals/determinations/record", det_req)
    assert det1["created"] is True and len(det1["inputSha256"]) == 64, det1
    det2 = trader.call(
        "iso/virtuals/determinations/record", {**det_req, "requestId": str(uuid4())}
    )
    assert det2["created"] is False and det2["inputSha256"] == det1["inputSha256"], det2
    dets = trader.call(f"iso/virtuals/determinations?tradeId={pjm_inc_1['tradeId']}")
    assert len(dets["determinations"]) == 1, dets

    # A later knowledge cutoff does not make a trade effective on an earlier day.
    historical = PreviewClient(url)
    historical.bootstrap()
    historical.call("profile", {"profile": "trader"})
    cutoff_after_determination = query(
        "SELECT to_char(clock_timestamp() AT TIME ZONE 'UTC',"
        '\'YYYY-MM-DD"T"HH24:MI:SS.US"Z"\');'
    ).strip()
    for effective_on, expected_count in (("2020-12-17", 0), ("2020-12-18", 1)):
        historical.call(
            "market/context",
            {
                "effectiveOn": effective_on,
                "knownAt": cutoff_after_determination,
                "mode": "at",
                "selection": "latest_correction",
            },
        )
        visible_trades = historical.call(
            f"iso/virtuals/trades?tradeId={pjm_inc_1['tradeId']}"
        )["trades"]
        assert len(visible_trades) == expected_count, visible_trades
        filtered_determinations = historical.call(
            f"iso/virtuals/determinations?tradeId={pjm_inc_1['tradeId']}"
        )["determinations"]
        assert len(filtered_determinations) == expected_count, (
            f"Historical business date {effective_on} exposed determinations "
            f"outside its visible trade scope: {filtered_determinations}"
        )
        all_determinations = historical.call("iso/virtuals/determinations")[
            "determinations"
        ]
        assert (
            sum(d["tradeId"] == pjm_inc_1["tradeId"] for d in all_determinations)
            == expected_count
        ), all_determinations

    # Runtime SQL must reject non-PJM UTC even when callers bypass managed parsing.
    from check_booked_side_programs import runtime_query

    for settlement_policy in (
        "pjm_utc_congestion_only_v1",
        "pjm_utc_congestion_plus_loss_v1",
    ):
        refused = trader.call(
            "iso/virtuals/book",
            {
                **pjm_inc_req,
                "requestId": str(uuid4()),
                "isoMarketCode": "miso",
                "isoAccountId": miso_acct["accountId"],
                "sourceNodeId": miso_hub,
                "sinkNodeId": miso_other_hub,
                "virtualKind": "up_to_congestion",
                "settlementPolicy": settlement_policy,
                "operatingDate": "2020-03-08",
                "slots": make_slots(miso_spring["hours"], "5", "4.00"),
            },
            expected=422,
        )
        assert refused["code"] == "iso_virtual_policy_mismatch", refused

        row = {
            **make_slots(miso_spring["hours"][:1], "5", "4.00")[0],
            "stripKey": "synthetic-miso-utc-refusal",
            "isoAccountId": miso_acct["accountId"],
            "externalAwardId": "synthetic-miso-utc-refusal",
            "operatingDate": "2020-03-08",
            "virtualKind": "up_to_congestion",
            "sourceNodeId": miso_hub,
            "sinkNodeId": miso_other_hub,
            "settlementPolicy": settlement_policy,
            "rtSourcePolicy": "hourly_integrated_rt_lmp_v1",
            "valuationPolicy": "intraday_rt_forward_mark_v1",
            "currencyCode": "usd",
        }
        stage_payload = (
            json.dumps(
                {
                    "isoReferenceCatalogId": ref_cat,
                    "isoReferenceRevisionId": ref_rev,
                    "isoMarketCode": "miso",
                    "provenanceKind": "SyntheticFixture",
                    "sourceFormat": "json",
                    "documentSha256": "0" * 64,
                    "rows": [row],
                }
            )
            .encode()
            .hex()
        )
        _expect_sql_error(
            lambda sql: runtime_query(
                query, manifest, sql, profile="editor", commit=False
            ),
            f"SELECT security.iso_virtual_stage_awards('{manifest['catalogId']}',"
            f"'{uuid4()}',convert_from(decode('{stage_payload}','hex'),'UTF8')::jsonb);",
            "iso_virtual_policy_mismatch",
        )

        # Reuse a real persisted booking payload and change its market admission.
        book_payload = json.loads(
            query(
                "SELECT request::text FROM trading.trades "
                f"WHERE catalog_id='{manifest['catalogId']}' AND id='{miso_dec['tradeId']}';"
            )
        )
        book_payload.update(
            tradeId=str(uuid4()),
            virtualKind="up_to_congestion",
            sinkNodeId=miso_other_hub,
            settlementPolicy=settlement_policy,
        )
        encoded_booking = json.dumps(book_payload).encode().hex()
        _expect_sql_error(
            lambda sql: runtime_query(query, manifest, sql, commit=False),
            f"SELECT security.iso_virtual_book('{manifest['catalogId']}','{uuid4()}',"
            f"convert_from(decode('{encoded_booking}','hex'),'UTF8')::jsonb,"
            f"'{_fmt_utc(dec18_at)}'::timestamptz);",
            "iso_virtual_policy_mismatch",
        )

    # 11. D375 knowledge-cutoff isolation: import provider_revision=2 on NODE_A 2020-11-01 hour 0 (36 -> 38)
    import_csv(
        src_a_60,
        _build_lmp_csv(
            pjm_fallback["hours"][:1],
            interval_minutes=60,
            values_fn=lambda _h, _s: ("38.00", "32.00", "5.00", "1.00"),
            provider_revision=2,
        ),
    )
    import_csv(
        src_a_5,
        _build_lmp_csv(
            pjm_fallback["hours"][:1],
            interval_minutes=5,
            values_fn=lambda _h, _s: ("38.00", "32.00", "5.00", "1.00"),
            provider_revision=2,
        ),
    )
    # Current knowledge sees revised RT price (hour 0: 38 instead of 36 -> INC DART P&L drops by 10*(38-36)=20 -> 980)
    blotter_current = risk_client.call(
        "trading/blotter", {"context": ws_ctx, "view": TRADES_VIEW}
    )
    pv_current = _exact(
        next(
            h["presentValue"]
            for h in blotter_current["holdings"]
            if h["tradeId"] == pjm_inc_1["tradeId"]
        )
    )
    assert pv_current == Fraction(980), (
        f"Expected revised DART P&L 980, got {pv_current}"
    )

    # Historical retained context BEFORE rev2 MUST still see 1000!
    blotter_hist = risk_client.call(
        "trading/blotter", {"context": retained_before_rev2, "view": TRADES_VIEW}
    )
    pv_hist = _exact(
        next(
            h["presentValue"]
            for h in blotter_hist["holdings"]
            if h["tradeId"] == pjm_inc_1["tradeId"]
        )
    )
    assert pv_hist == Fraction(1000), (
        f"D375 violation: historical cutoff saw {pv_hist} instead of 1000"
    )

    # 12. RBAC 403, closed query params 422, FORCE RLS private_storage, and immutable_record checks
    viewer.call(
        "iso/virtuals/book", {**pjm_inc_req, "requestId": str(uuid4())}, expected=403
    )
    viewer.call(
        "iso/virtuals/awards/import",
        {**imp_req, "requestId": str(uuid4())},
        expected=403,
    )
    viewer.call(
        "iso/virtuals/awards/book",
        {**book_batch_req, "requestId": str(uuid4())},
        expected=403,
    )
    viewer.call(
        "iso/virtuals/determinations/record",
        {**det_req, "requestId": str(uuid4())},
        expected=403,
    )
    bad_q = trader.call("iso/virtuals/trades?bogus=1", expected=422)
    assert bad_q["code"] == "iso_virtual_input", bad_q

    for schema_name, table_name in OPERATIONAL_TABLES:
        cnt = query(
            f"BEGIN; SET LOCAL ROLE openetrm_runtime; "
            f"SELECT count(*) FROM {schema_name}.{table_name}; ROLLBACK;"
        ).strip()
        assert cnt == "0", f"RLS bypass on {schema_name}.{table_name}: {cnt}"

    _expect_sql_error(
        query,
        "UPDATE trading.iso_virtual_instruments SET iso_market_code='ercot';",
        "immutable",
    )
    _expect_sql_error(
        query,
        "DELETE FROM settlement_data.iso_virtual_determinations;",
        "immutable",
    )

    print(
        "PASS ISO Virtuals & UTC (Slice 4) live E2E: 23h/24h/25h DST + MISO fixed-EST, "
        "12x5m==60m RT LMP equivalence & conflict refusal, ERCOT 4x15m SPP & incomplete refusal, "
        "CAISO 4x15m FMM, PJM UTC congestion vs +loss RiskEngine & Worker parity, D516 reuse, "
        "CSV intake/booking, DART determinations, D375 cutoff isolation, and RLS/immutability verified",
        flush=True,
    )


def run_upgrade_check() -> None:
    """Verify live PostgreSQL 19 migration upgrade from 0537 -> 0538 on a populated database."""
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
        assert "manifest" in retained, "Migration 0538 before-hook did not execute"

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

        check_trade_ledger.structure_checks(query)

        print(
            "PASS ISO Virtuals Slice 4 upgrade 0537 -> 0538: 10 RLS/append-only tables, "
            "8 runtime + 3 risk-worker functions, and D542 official trade-ledger boundary verified",
            flush=True,
        )

    run_with_cluster(
        checks=after,
        before_migration=before,
        fixture_factory=lambda _: ("", "", "", retained.get("manifest", {})),
    )


if __name__ == "__main__":
    run_upgrade_check()
