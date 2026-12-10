"""End-to-end PostgreSQL 19 + HTTP API verification for Slice 1 ISO topology (D548).

Verifies multi-component LMPs, exact-rational node remaps, and auction clearing marks.

Supports both:
- Preview/HTTP integration via run_checks(url, query, manifest)
- Standalone PostgreSQL 19 upgrade check from 0504 -> 0505 via --pg-bin
"""

from __future__ import annotations

import json
import time
from collections.abc import Callable
from datetime import datetime, timedelta
from fractions import Fraction
from pathlib import Path
from typing import Any
from uuid import uuid4

from preview_client import PreviewClient, initial_frame
from preview_fixture import fixture_clock_publications, installed_tzdb

ROOT = Path(__file__).resolve().parents[1]


def _expect_sql_error(query: Callable[[str], str], sql: str, fragment: str) -> None:
    try:
        query(sql)
    except RuntimeError as exc:
        assert fragment.lower() in str(exc).lower(), (
            f"Expected {fragment!r} in error: {exc}"
        )
        return
    raise AssertionError(
        f"SQL unexpectedly succeeded (expected {fragment!r}): {sql[:120]}"
    )


def _seed_iso_reference_bundle(
    query: Callable[[str], str],
    ref_catalog: str,
    ref_revision: str,
    tzdb: str,
    catalog_id: str | None = None,
) -> tuple[str, str]:
    """Create and seal a reference revision cloning base rows plus all 7 North American ISO contracts and published clock captures."""
    new_rev = str(uuid4())
    rev_key = f"iso_slice1_{new_rev.replace('-', '')[:12]}"
    rc, rr = ref_catalog, new_rev
    clock_sql = fixture_clock_publications(
        {
            "referenceCatalogId": rc,
            "referenceRevisionId": rr,
            "from": "2025-01-01",
            "to": "2028-01-01",
            "clocks": [
                {
                    "code": "iso_eastern",
                    "kind": "iana",
                    "fixedOffsetSeconds": None,
                    "ianaZone": "America/New_York",
                    "tzdbVersion": tzdb,
                },
                {
                    "code": "iso_central",
                    "kind": "iana",
                    "fixedOffsetSeconds": None,
                    "ianaZone": "America/Chicago",
                    "tzdbVersion": tzdb,
                },
                {
                    "code": "iso_pacific",
                    "kind": "iana",
                    "fixedOffsetSeconds": None,
                    "ianaZone": "America/Los_Angeles",
                    "tzdbVersion": tzdb,
                },
                {
                    "code": "iso_miso_est",
                    "kind": "fixed_offset",
                    "fixedOffsetSeconds": -18000,
                    "ianaZone": None,
                    "tzdbVersion": None,
                },
            ],
        }
    )
    activate_sql = ""
    if catalog_id is not None:
        iso_mkt_rev = str(uuid4())
        activate_sql = f"""
        INSERT INTO market_data.revisions VALUES('{catalog_id}', '{iso_mkt_rev}', '{rc}', '{rr}', 'draft', 0);
        INSERT INTO market_data.revision_periods VALUES('{catalog_id}', '{iso_mkt_rev}', '2020-01-01', '2028-01-01');
        UPDATE market_data.revisions SET state='sealed' WHERE catalog_id='{catalog_id}' AND id='{iso_mkt_rev}';
        """
    query(f"""
        BEGIN;
        INSERT INTO ref_data.revisions(catalog_id, id, revision_key)
        VALUES('{rc}', '{rr}', '{rev_key}');
        DO $$DECLARE t text; BEGIN
         FOREACH t IN ARRAY security.reference_display_tables() LOOP
          EXECUTE format(
           'INSERT INTO ref_data.%I SELECT (jsonb_populate_record(NULL::ref_data.%I, to_jsonb(r)||jsonb_build_object(''revision_id'',''%s''))).* FROM ref_data.%I r WHERE catalog_id=''%s'' AND revision_id=''%s''',
           t, t, '{rr}', t, '{rc}', '{ref_revision}');
         END LOOP;
        END$$;

        INSERT INTO ref_data.dimensions(catalog_id, revision_id, code, mass_power, length_power, time_power, temperature_power, amount_power, current_power, luminous_power)
        VALUES ('{rc}','{rr}','energy',1,2,-2,0,0,0,0), ('{rc}','{rr}','power',1,2,-3,0,0,0,0)
        ON CONFLICT (catalog_id, revision_id, code) DO NOTHING;

        INSERT INTO ref_data.commodities(catalog_id, revision_id, code, name, quantity_dimension_code, icon_code)
        VALUES ('{rc}','{rr}','iso_power','ISO electricity','energy','bolt')
        ON CONFLICT (catalog_id, revision_id, code) DO NOTHING;

        INSERT INTO ref_data.units(catalog_id, revision_id, code, symbol, dimension_code)
        VALUES ('{rc}','{rr}','iso_mwh','MWh','energy'), ('{rc}','{rr}','iso_mw','MW','power')
        ON CONFLICT (catalog_id, revision_id, code) DO NOTHING;

        INSERT INTO ref_data.measurement_bases(catalog_id, revision_id, code, commodity_code, dimension_code)
        VALUES ('{rc}','{rr}','iso_energy_basis','iso_power','energy'), ('{rc}','{rr}','iso_power_basis','iso_power','power')
        ON CONFLICT (catalog_id, revision_id, code) DO NOTHING;

        INSERT INTO ref_data.quantity_specifications(catalog_id, revision_id, code, commodity_code, basis_code, unit_code, dimension_code)
        VALUES
         ('{rc}','{rr}','iso_power_mwh','iso_power','iso_energy_basis','iso_mwh','energy'),
         ('{rc}','{rr}','iso_power_mw','iso_power','iso_power_basis','iso_mw','power')
        ON CONFLICT (catalog_id, revision_id, code) DO NOTHING;

        INSERT INTO ref_data.clock_rules(catalog_id, revision_id, code, kind, fixed_offset_seconds, iana_zone, tzdb_version)
        VALUES
         ('{rc}','{rr}','iso_eastern','iana',NULL,'America/New_York','{tzdb}'),
         ('{rc}','{rr}','iso_central','iana',NULL,'America/Chicago','{tzdb}'),
         ('{rc}','{rr}','iso_pacific','iana',NULL,'America/Los_Angeles','{tzdb}'),
         ('{rc}','{rr}','iso_miso_est','fixed_offset',-18000,NULL,NULL)
        ON CONFLICT (catalog_id, revision_id, code) DO NOTHING;

        {clock_sql}

        INSERT INTO ref_data.calendars(catalog_id, revision_id, code, clock_code, weekend_mask, coverage_from, coverage_to)
        VALUES ('{rc}','{rr}','iso_nerc_2026','iso_eastern',96,'2025-01-01','2028-01-01')
        ON CONFLICT (catalog_id, revision_id, code) DO NOTHING;

        INSERT INTO ref_data.calendar_days(catalog_id, revision_id, calendar_code, business_date, is_business_day, description)
        VALUES ('{rc}','{rr}','iso_nerc_2026','2026-07-03',false,'Independence Day observed (synthetic NERC)')
        ON CONFLICT (catalog_id, revision_id, calendar_code, business_date) DO NOTHING;

        INSERT INTO ref_data.sources(catalog_id, revision_id, code, kind, locator, retrieved_at, distribution_review)
        VALUES ('{rc}','{rr}','iso_feed','synthetic','synthetic://iso-topology-check','2026-01-01T00:00:00Z','redistributable')
        ON CONFLICT (catalog_id, revision_id, code) DO NOTHING;

        INSERT INTO ref_data.iso_markets VALUES
         ('{rc}','{rr}','pjm','PJM Interconnection','iso_eastern','usd','iso_power_mwh','iso_power_mw','iso_nerc_2026',60,5,NULL,'hourly_integrated_rt_lmp','energy_congestion_loss',1,'congestion_component',true,'pro_rata_monthly','rpm',0.01),
         ('{rc}','{rr}','ercot','ERCOT','iso_central','usd','iso_power_mwh','iso_power_mw','iso_nerc_2026',60,15,NULL,'hourly_mean_15m_spp','single_spp',1,'settlement_point_price',true,'upfront_invoice','not_applicable',0.01),
         ('{rc}','{rr}','miso','MISO','iso_miso_est','usd','iso_power_mwh','iso_power_mw','iso_nerc_2026',60,5,NULL,'hourly_integrated_rt_lmp','energy_congestion_loss',1,'congestion_component',false,'pro_rata_daily','pra',0.01),
         ('{rc}','{rr}','caiso','CAISO','iso_pacific','usd','iso_power_mwh','iso_power_mw','iso_nerc_2026',60,5,15,'hourly_mean_15m_fmm_lmp','energy_congestion_loss',1,'congestion_component',false,'bpm_invoice','resource_adequacy',0.01),
         ('{rc}','{rr}','nyiso','NYISO','iso_eastern','usd','iso_power_mwh','iso_power_mw','iso_nerc_2026',60,5,NULL,'hourly_integrated_rt_lmp','energy_congestion_loss',-1,'congestion_component',false,'upfront_or_multi_year','icap',0.01),
         ('{rc}','{rr}','isone','ISO-NE','iso_eastern','usd','iso_power_mwh','iso_power_mw','iso_nerc_2026',60,5,NULL,'hourly_integrated_rt_lmp','energy_congestion_loss',1,'congestion_component',false,'pro_rata_monthly','fcm',0.01),
         ('{rc}','{rr}','spp','SPP','iso_central','usd','iso_power_mwh','iso_power_mw','iso_nerc_2026',60,5,NULL,'hourly_integrated_rt_lmp','energy_congestion_loss',1,'congestion_component',false,'upfront_seasonal','bilateral_seasonal_ra',0.01);

        UPDATE ref_data.revisions SET state='sealed' WHERE catalog_id='{rc}' AND id='{rr}';
        {activate_sql}
        COMMIT;
    """)
    return rc, rr


def _seed_published_tou(
    query: Callable[[str], str],
    catalog_id: str,
    ref_catalog: str,
    ref_revision: str,
    code: str,
    name: str,
    clock_code: str,
    start_hour: int,
    end_hour: int,
    peak_saturday: bool,
) -> str:
    prod_id = str(uuid4())
    query(f"""
        BEGIN;
        INSERT INTO market_data.tou_products(catalog_id, id, code)
        VALUES('{catalog_id}', '{prod_id}', '{code}');
        INSERT INTO market_data.tou_product_versions(
         catalog_id, product_id, version, generation, state, name,
         clock_catalog_id, clock_revision_id, clock_code,
         calendar_catalog_id, calendar_revision_id, calendar_code, holiday_treatment,
         peak_start_hour, peak_end_hour, peak_saturday,
         publication_order, published_at)
        VALUES(
         '{catalog_id}', '{prod_id}', 1, 1, 'published', '{name}',
         '{ref_catalog}', '{ref_revision}', '{clock_code}',
         '{ref_catalog}', '{ref_revision}', 'iso_nerc_2026', 'weekly_mask_explicit_closures_v1',
         {start_hour}, {end_hour}, {str(peak_saturday).lower()},
         (SELECT coalesce(max(publication_order),0)+1 FROM market_data.tou_product_versions WHERE catalog_id='{catalog_id}'),
         clock_timestamp());
        COMMIT;
    """)
    return prod_id


def run_checks(url: str, query: Callable[[str], str], manifest: dict[str, Any]) -> None:
    """Run live PostgreSQL 19 + HTTP API verification for Slice 1 ISO topology and LMPs."""
    tzdb = installed_tzdb()
    catalog_id = manifest["catalogId"]
    base_ref_cat = manifest["referenceCatalogId"]
    base_ref_rev = manifest["referenceRevisionId"]
    ref_cat, ref_rev = _seed_iso_reference_bundle(
        query, base_ref_cat, base_ref_rev, tzdb, catalog_id=catalog_id
    )

    # 1. Sealed ref_data.iso_markets immutability & reference_display_tables() inclusion
    assert (
        query("SELECT 'iso_markets'=ANY(security.reference_display_tables());").strip()
        == "t"
    ), "iso_markets must be registered in security.reference_display_tables()"
    _expect_sql_error(
        query,
        f"UPDATE ref_data.iso_markets SET congestion_payoff_sign=-1 WHERE catalog_id='{ref_cat}' AND revision_id='{ref_rev}' AND code='pjm';",
        "immutable",
    )
    # Create an unsealed draft reference revision to verify draft iso_markets are never exposed
    draft_rev = str(uuid4())
    query(f"""
        BEGIN;
        INSERT INTO ref_data.revisions(catalog_id, id, revision_key, state)
        VALUES('{ref_cat}', '{draft_rev}', 'iso_draft_{draft_rev[:8]}', 'draft');
        DO $$DECLARE t text; BEGIN
         FOREACH t IN ARRAY security.reference_display_tables() LOOP
          EXECUTE format(
           'INSERT INTO ref_data.%I SELECT (jsonb_populate_record(NULL::ref_data.%I, to_jsonb(r)||jsonb_build_object(''revision_id'',''%s''))).* FROM ref_data.%I r WHERE catalog_id=''%s'' AND revision_id=''%s''',
           t, t, '{draft_rev}', t, '{ref_cat}', '{ref_rev}');
         END LOOP;
        END$$;
        COMMIT;
    """)
    print(
        "PASS ISO ref_data contract: 7 North American ISOs sealed, clock captures published, guard_definition immutable",
        flush=True,
    )

    # 2. Published TOU products for PJM (HE08-23 = HB07-23), ERCOT (HE07-22 = HB06-22), NYISO
    pjm_tou_id = _seed_published_tou(
        query,
        catalog_id,
        ref_cat,
        ref_rev,
        "iso_pjm_5x16",
        "PJM 5x16 Peak",
        "iso_eastern",
        7,
        23,
        False,
    )
    ercot_tou_id = _seed_published_tou(
        query,
        catalog_id,
        ref_cat,
        ref_rev,
        "iso_ercot_5x16",
        "ERCOT Peak",
        "iso_central",
        6,
        22,
        False,
    )
    nyiso_tou_id = _seed_published_tou(
        query,
        catalog_id,
        ref_cat,
        ref_rev,
        "iso_nyiso_5x16",
        "NYISO 5x16 Peak",
        "iso_eastern",
        7,
        23,
        False,
    )

    # 3. HTTP clients: viewer vs editor authority separation + GET query-key allowlist + draft isolation
    editor = PreviewClient(url)
    editor.bootstrap()
    editor.call("profile", {"profile": "editor"})
    workspace = editor.call("workspace")
    snap_id = initial_frame(workspace, "2020-12-18")["id"]

    viewer = PreviewClient(url)
    viewer.bootstrap()
    viewer.call("profile", {"profile": "viewer"})

    # Viewer reads sealed 7 ISOs, cannot write; unknown query key refused (422); unsealed draft returns 0 markets
    v_topo = viewer.call(
        f"iso/topology?referenceCatalogId={ref_cat}&referenceRevisionId={ref_rev}"
    )
    assert len(v_topo["markets"]) == 7, v_topo["markets"]
    assert (
        v_topo["working"] is True
        and v_topo["canEditDefinitions"] is False
        and v_topo["canImportMarks"] is False
    )
    v_topo_pjm = viewer.call(
        f"iso/topology?referenceCatalogId={ref_cat}&referenceRevisionId={ref_rev}&iso=pjm"
    )
    assert len(v_topo_pjm["markets"]) == 7, (
        "iso filter must keep all sealed markets for switcher"
    )
    v_draft = viewer.call(
        f"iso/topology?referenceCatalogId={ref_cat}&referenceRevisionId={draft_rev}"
    )
    assert len(v_draft["markets"]) == 0, (
        f"Unsealed draft ref_data leaked markets: {v_draft['markets']}"
    )
    bad_q = viewer.call(
        f"iso/topology?referenceCatalogId={ref_cat}&referenceRevisionId={ref_rev}&bogus=1",
        expected=422,
    )
    assert bad_q["code"] == "iso_page_input", bad_q

    viewer.call(
        "iso/network-models/save",
        {
            "requestId": str(uuid4()),
            "isoReferenceCatalogId": ref_cat,
            "isoReferenceRevisionId": ref_rev,
            "isoMarketCode": "pjm",
            "modelCode": "PJM_UNAUTH",
            "effectiveFrom": "2026-06-01",
            "sourceCode": "iso_feed",
        },
        expected=403,
    )
    print(
        "PASS ISO RBAC, query allowlist & draft isolation: viewer reads 7 sealed ISOs, unsealed draft hidden, unknown query 422, write 403",
        flush=True,
    )

    # 4. Bind ISO TOU classes + verify clock mismatch refusal
    editor.call(
        "iso/tou-classes/save",
        {
            "requestId": str(uuid4()),
            "isoReferenceCatalogId": ref_cat,
            "isoReferenceRevisionId": ref_rev,
            "isoMarketCode": "pjm",
            "touClassCode": "on_peak",
            "displayName": "PJM On-Peak 5x16",
            "touProductId": pjm_tou_id,
            "touProductVersion": 1,
            "touSelection": "on_peak",
        },
    )
    editor.call(
        "iso/tou-classes/save",
        {
            "requestId": str(uuid4()),
            "isoReferenceCatalogId": ref_cat,
            "isoReferenceRevisionId": ref_rev,
            "isoMarketCode": "ercot",
            "touClassCode": "peak_wd",
            "displayName": "ERCOT PeakWD",
            "touProductId": ercot_tou_id,
            "touProductVersion": 1,
            "touSelection": "on_peak",
        },
    )
    editor.call(
        "iso/tou-classes/save",
        {
            "requestId": str(uuid4()),
            "isoReferenceCatalogId": ref_cat,
            "isoReferenceRevisionId": ref_rev,
            "isoMarketCode": "nyiso",
            "touClassCode": "on_peak",
            "displayName": "NYISO On-Peak",
            "touProductId": nyiso_tou_id,
            "touProductVersion": 1,
            "touSelection": "on_peak",
        },
    )
    bad_tou = editor.call(
        "iso/tou-classes/save",
        {
            "requestId": str(uuid4()),
            "isoReferenceCatalogId": ref_cat,
            "isoReferenceRevisionId": ref_rev,
            "isoMarketCode": "pjm",
            "touClassCode": "wrong_clock",
            "displayName": "Wrong clock",
            "touProductId": ercot_tou_id,
            "touProductVersion": 1,
            "touSelection": "on_peak",
        },
        expected=422,
    )
    assert bad_tou["code"] == "iso_tou_product_clock_mismatch", bad_tou
    print(
        "PASS ISO TOU bindings: PJM/ERCOT/NYISO bound and cross-clock mismatch refused (422)",
        flush=True,
    )

    # 5. Network models + pricing nodes + D238 replay & conflict (including altered invalid payload -> 409) + location link
    nm_req_id = str(uuid4())
    nm_pjm_body = {
        "requestId": nm_req_id,
        "isoReferenceCatalogId": ref_cat,
        "isoReferenceRevisionId": ref_rev,
        "isoMarketCode": "pjm",
        "modelCode": "PJM_2026_06",
        "effectiveFrom": "2026-06-01",
        "sourceCode": "iso_feed",
    }
    nm_pjm = editor.call("iso/network-models/save", nm_pjm_body)
    nm_pjm_replay = editor.call("iso/network-models/save", nm_pjm_body)
    assert nm_pjm_replay == nm_pjm, (nm_pjm, nm_pjm_replay)
    nm_conflict = editor.call(
        "iso/network-models/save",
        {**nm_pjm_body, "modelCode": "PJM_2026_07"},
        expected=409,
    )
    assert nm_conflict["code"] == "iso_request_conflict", nm_conflict
    # Reusing same requestId with altered invalid/empty target must still return 409 iso_request_conflict (P1-4)
    nm_conflict_bad = editor.call(
        "iso/network-models/save",
        {**nm_pjm_body, "sourceCode": "nonexistent_src"},
        expected=409,
    )
    assert nm_conflict_bad["code"] == "iso_request_conflict", nm_conflict_bad

    nm_ercot = editor.call(
        "iso/network-models/save",
        {
            "requestId": str(uuid4()),
            "isoReferenceCatalogId": ref_cat,
            "isoReferenceRevisionId": ref_rev,
            "isoMarketCode": "ercot",
            "modelCode": "ERCOT_2026_06",
            "effectiveFrom": "2026-06-01",
            "sourceCode": "iso_feed",
        },
    )
    nm_nyiso = editor.call(
        "iso/network-models/save",
        {
            "requestId": str(uuid4()),
            "isoReferenceCatalogId": ref_cat,
            "isoReferenceRevisionId": ref_rev,
            "isoMarketCode": "nyiso",
            "modelCode": "NYISO_2026_06",
            "effectiveFrom": "2026-06-01",
            "sourceCode": "iso_feed",
        },
    )
    # Second PJM network model to test shared node_code ambiguity detection on auction clearing upload
    nm_pjm_v2 = editor.call(
        "iso/network-models/save",
        {
            "requestId": str(uuid4()),
            "isoReferenceCatalogId": ref_cat,
            "isoReferenceRevisionId": ref_rev,
            "isoMarketCode": "pjm",
            "modelCode": "PJM_2026_12",
            "effectiveFrom": "2026-12-01",
            "sourceCode": "iso_feed",
        },
    )

    pjm_nodes = editor.call(
        "iso/nodes/save",
        {
            "requestId": str(uuid4()),
            "networkModelId": nm_pjm["id"],
            "nodes": [
                {
                    "externalNodeId": "51288",
                    "nodeCode": "WEST_HUB",
                    "displayName": "PJM Western Hub",
                    "nodeKind": "hub",
                    "activeFrom": "2026-06-01",
                },
                {
                    "externalNodeId": "51291",
                    "nodeCode": "EAST_HUB",
                    "displayName": "PJM Eastern Hub",
                    "nodeKind": "hub",
                    "activeFrom": "2026-06-01",
                },
                {
                    "externalNodeId": "99001",
                    "nodeCode": "OLD_GEN",
                    "displayName": "Retired Gen Bus",
                    "nodeKind": "generator",
                    "activeFrom": "2026-06-01",
                },
                {
                    "externalNodeId": "99002",
                    "nodeCode": "SPLIT_A",
                    "displayName": "Replacement Bus A",
                    "nodeKind": "generator",
                    "activeFrom": "2026-06-01",
                },
                {
                    "externalNodeId": "99003",
                    "nodeCode": "SPLIT_B",
                    "displayName": "Replacement Bus B",
                    "nodeKind": "generator",
                    "activeFrom": "2026-06-01",
                },
            ],
        },
    )
    pjm_by_code = {n["nodeCode"]: n["id"] for n in pjm_nodes["nodes"]}
    assert pjm_nodes["insertedCount"] == 5

    # Node active_from earlier than network model effective_from must refuse (P2-6)
    bad_node_date = editor.call(
        "iso/nodes/save",
        {
            "requestId": str(uuid4()),
            "networkModelId": nm_pjm_v2["id"],
            "nodes": [
                {
                    "externalNodeId": "51288",
                    "nodeCode": "WEST_HUB",
                    "displayName": "PJM Western Hub v2",
                    "nodeKind": "hub",
                    "activeFrom": "2026-06-01",
                }
            ],
        },
        expected=422,
    )
    assert bad_node_date["code"] == "iso_pricing_node_input", bad_node_date

    # Add shared WEST_HUB code inside second PJM model with valid activeFrom >= 2026-12-01
    editor.call(
        "iso/nodes/save",
        {
            "requestId": str(uuid4()),
            "networkModelId": nm_pjm_v2["id"],
            "nodes": [
                {
                    "externalNodeId": "51288",
                    "nodeCode": "WEST_HUB",
                    "displayName": "PJM Western Hub (Dec model)",
                    "nodeKind": "hub",
                    "activeFrom": "2026-12-01",
                }
            ],
        },
    )

    ercot_nodes = editor.call(
        "iso/nodes/save",
        {
            "requestId": str(uuid4()),
            "networkModelId": nm_ercot["id"],
            "nodes": [
                {
                    "externalNodeId": "HB_NORTH",
                    "nodeCode": "HB_NORTH",
                    "displayName": "ERCOT North Hub",
                    "nodeKind": "trading_hub",
                    "settlementPointType": "HU",
                    "activeFrom": "2026-06-01",
                },
                {
                    "externalNodeId": "LZ_HOUSTON",
                    "nodeCode": "LZ_HOUSTON",
                    "displayName": "ERCOT Houston Load Zone",
                    "nodeKind": "zone",
                    "settlementPointType": "LZ",
                    "activeFrom": "2026-06-01",
                },
                {
                    "externalNodeId": "RN_SOLAR1",
                    "nodeCode": "RN_SOLAR1",
                    "displayName": "ERCOT Synthetic Solar RN",
                    "nodeKind": "resource_node",
                    "settlementPointType": "RN",
                    "activeFrom": "2026-06-01",
                },
            ],
        },
    )
    ercot_by_code = {n["nodeCode"]: n["id"] for n in ercot_nodes["nodes"]}

    ny_nodes = editor.call(
        "iso/nodes/save",
        {
            "requestId": str(uuid4()),
            "networkModelId": nm_nyiso["id"],
            "nodes": [
                {
                    "externalNodeId": "61752",
                    "nodeCode": "ZONE_A",
                    "displayName": "NYISO West Zone A",
                    "nodeKind": "zone",
                    "activeFrom": "2026-06-01",
                },
                {
                    "externalNodeId": "61761",
                    "nodeCode": "ZONE_J",
                    "displayName": "NYISO NYC Zone J",
                    "nodeKind": "zone",
                    "activeFrom": "2026-06-01",
                },
            ],
        },
    )
    ny_by_code = {n["nodeCode"]: n["id"] for n in ny_nodes["nodes"]}

    # Verify paged search over pricing nodes (scoped to nm_pjm so count=2)
    paged = editor.call(
        f"iso/topology?referenceCatalogId={ref_cat}&referenceRevisionId={ref_rev}&iso=pjm&modelId={nm_pjm['id']}&search=HUB&limit=1&offset=0"
    )
    assert (
        paged["nodesPage"]["total"] == 2
        and len(paged["nodesPage"]["rows"]) == 1
        and paged["nodesPage"]["hasMore"] is True
    )

    # Link PJM WEST_HUB to an existing sealed ref_data.location
    sample_loc = query(
        f"SELECT code FROM ref_data.locations WHERE catalog_id='{ref_cat}' AND revision_id='{ref_rev}' ORDER BY code LIMIT 1;"
    ).strip()
    editor.call(
        "iso/location-links/save",
        {
            "requestId": str(uuid4()),
            "nodeId": pjm_by_code["WEST_HUB"],
            "referenceCatalogId": ref_cat,
            "referenceRevisionId": ref_rev,
            "locationCode": sample_loc,
        },
    )

    # 6. Exact-rational node remaps (1/3 + 2/3 = 1), GCD reduction dedup (2/6 + 4/6), bad sum, cycle, resolution & missing-node 404
    first_remap = editor.call(
        "iso/remaps/record",
        {
            "requestId": str(uuid4()),
            "fromNodeId": pjm_by_code["OLD_GEN"],
            "effectiveDate": "2026-07-01",
            "reason": "Substation bus split 1/3 + 2/3",
            "splits": [
                {
                    "toNodeId": pjm_by_code["SPLIT_A"],
                    "weightNumerator": 1,
                    "weightDenominator": 3,
                },
                {
                    "toNodeId": pjm_by_code["SPLIT_B"],
                    "weightNumerator": 2,
                    "weightDenominator": 3,
                },
            ],
        },
    )
    # Submitting unreduced 2/6 + 4/6 under a new requestId must canonicalize via GCD and deduplicate cleanly (P1-4)
    unreduced_remap = editor.call(
        "iso/remaps/record",
        {
            "requestId": str(uuid4()),
            "fromNodeId": pjm_by_code["OLD_GEN"],
            "effectiveDate": "2026-07-01",
            "reason": "Substation bus split 1/3 + 2/3",
            "splits": [
                {
                    "toNodeId": pjm_by_code["SPLIT_A"],
                    "weightNumerator": 2,
                    "weightDenominator": 6,
                },
                {
                    "toNodeId": pjm_by_code["SPLIT_B"],
                    "weightNumerator": 4,
                    "weightDenominator": 6,
                },
            ],
        },
    )
    assert unreduced_remap["remapGroupId"] == first_remap["remapGroupId"], (
        first_remap,
        unreduced_remap,
    )

    bad_wt = editor.call(
        "iso/remaps/record",
        {
            "requestId": str(uuid4()),
            "fromNodeId": pjm_by_code["SPLIT_A"],
            "effectiveDate": "2026-08-01",
            "reason": "Invalid non-unit sum",
            "splits": [
                {
                    "toNodeId": pjm_by_code["SPLIT_B"],
                    "weightNumerator": 1,
                    "weightDenominator": 2,
                }
            ],
        },
        expected=422,
    )
    assert bad_wt["code"] == "iso_remap_weights", bad_wt

    bad_cycle = editor.call(
        "iso/remaps/record",
        {
            "requestId": str(uuid4()),
            "fromNodeId": pjm_by_code["SPLIT_A"],
            "effectiveDate": "2026-08-01",
            "reason": "Cycle back to retired node",
            "splits": [
                {
                    "toNodeId": pjm_by_code["OLD_GEN"],
                    "weightNumerator": 1,
                    "weightDenominator": 1,
                }
            ],
        },
        expected=422,
    )
    assert bad_cycle["code"] == "iso_remap_cycle", bad_cycle

    resolved = editor.call(
        "iso/remaps/resolve",
        {
            "isoMarketCode": "pjm",
            "nodeId": pjm_by_code["OLD_GEN"],
            "asOfDate": "2026-07-15",
            "referenceCatalogId": ref_cat,
            "referenceRevisionId": ref_rev,
        },
    )
    fracs = {t["nodeCode"]: t["weightFraction"] for t in resolved["targets"]}
    assert fracs == {"SPLIT_A": "1/3", "SPLIT_B": "2/3"}, fracs

    # Unremapped existing node returns populated nodeCode and displayName (P1-6)
    unremapped = editor.call(
        "iso/remaps/resolve",
        {
            "isoMarketCode": "pjm",
            "nodeId": pjm_by_code["WEST_HUB"],
            "asOfDate": "2026-07-15",
            "referenceCatalogId": ref_cat,
            "referenceRevisionId": ref_rev,
        },
    )
    assert unremapped["targets"][0]["nodeCode"] == "WEST_HUB", unremapped
    assert unremapped["targets"][0]["displayName"] == "PJM Western Hub", unremapped

    # Nonexistent or wrong-ISO nodeId returns 404 iso_node_missing (P1-6)
    missing_node = editor.call(
        "iso/remaps/resolve",
        {
            "isoMarketCode": "pjm",
            "nodeId": str(uuid4()),
            "asOfDate": "2026-07-15",
            "referenceCatalogId": ref_cat,
            "referenceRevisionId": ref_rev,
        },
        expected=404,
    )
    assert missing_node["code"] == "iso_node_missing", missing_node
    cross_iso_node = editor.call(
        "iso/remaps/resolve",
        {
            "isoMarketCode": "pjm",
            "nodeId": ercot_by_code["HB_NORTH"],
            "asOfDate": "2026-07-15",
            "referenceCatalogId": ref_cat,
            "referenceRevisionId": ref_rev,
        },
        expected=404,
    )
    assert cross_iso_node["code"] == "iso_node_missing", cross_iso_node
    print(
        "PASS ISO topology & remaps: paged nodes, GCD remap dedup, weight/cycle refusal, and validated backend resolution",
        flush=True,
    )

    # 7. Multi-component LMP sources, cadence validation, CSV/JSON file import, 4-component identity, NYISO -1 spread, subhourly aggregation
    bad_src = editor.call(
        "iso/lmp/sources/save",
        {
            "requestId": str(uuid4()),
            "nodeId": ercot_by_code["HB_NORTH"],
            "isoReferenceCatalogId": ref_cat,
            "isoReferenceRevisionId": ref_rev,
            "provider": "ERCOT",
            "dataset": "np6-905-cd/spp_node_zone_hub",
            "market": "RT",
            "intervalMinutes": 5,
            "seriesRole": "rt_physical_interval_lmp",
        },
        expected=422,
    )
    assert bad_src["code"] == "iso_source_cadence_mismatch", bad_src

    src_pjm_west = editor.call(
        "iso/lmp/sources/save",
        {
            "requestId": str(uuid4()),
            "nodeId": pjm_by_code["WEST_HUB"],
            "isoReferenceCatalogId": ref_cat,
            "isoReferenceRevisionId": ref_rev,
            "provider": "PJM",
            "dataset": "da_hrl_lmps",
            "market": "DA",
            "intervalMinutes": 60,
            "seriesRole": "da_hourly_lmp",
        },
    )
    src_pjm_east = editor.call(
        "iso/lmp/sources/save",
        {
            "requestId": str(uuid4()),
            "nodeId": pjm_by_code["EAST_HUB"],
            "isoReferenceCatalogId": ref_cat,
            "isoReferenceRevisionId": ref_rev,
            "provider": "PJM",
            "dataset": "da_hrl_lmps",
            "market": "DA",
            "intervalMinutes": 60,
            "seriesRole": "da_hourly_lmp",
        },
    )
    src_pjm_east_rt_hrl = editor.call(
        "iso/lmp/sources/save",
        {
            "requestId": str(uuid4()),
            "nodeId": pjm_by_code["EAST_HUB"],
            "isoReferenceCatalogId": ref_cat,
            "isoReferenceRevisionId": ref_rev,
            "provider": "PJM",
            "dataset": "rt_hrl_lmps",
            "market": "RT",
            "intervalMinutes": 60,
            "seriesRole": "rt_virtual_hourly_lmp",
        },
    )
    src_ny_a = editor.call(
        "iso/lmp/sources/save",
        {
            "requestId": str(uuid4()),
            "nodeId": ny_by_code["ZONE_A"],
            "isoReferenceCatalogId": ref_cat,
            "isoReferenceRevisionId": ref_rev,
            "provider": "NYISO",
            "dataset": "da_lbmp",
            "market": "DA",
            "intervalMinutes": 60,
            "seriesRole": "da_hourly_lmp",
        },
    )
    src_ny_j = editor.call(
        "iso/lmp/sources/save",
        {
            "requestId": str(uuid4()),
            "nodeId": ny_by_code["ZONE_J"],
            "isoReferenceCatalogId": ref_cat,
            "isoReferenceRevisionId": ref_rev,
            "provider": "NYISO",
            "dataset": "da_lbmp",
            "market": "DA",
            "intervalMinutes": 60,
            "seriesRole": "da_hourly_lmp",
        },
    )
    src_ercot_n = editor.call(
        "iso/lmp/sources/save",
        {
            "requestId": str(uuid4()),
            "nodeId": ercot_by_code["HB_NORTH"],
            "isoReferenceCatalogId": ref_cat,
            "isoReferenceRevisionId": ref_rev,
            "provider": "ERCOT",
            "dataset": "np6-905-cd/spp_node_zone_hub",
            "market": "RT",
            "intervalMinutes": 15,
            "seriesRole": "rt_physical_interval_lmp",
        },
    )
    src_ercot_h = editor.call(
        "iso/lmp/sources/save",
        {
            "requestId": str(uuid4()),
            "nodeId": ercot_by_code["LZ_HOUSTON"],
            "isoReferenceCatalogId": ref_cat,
            "isoReferenceRevisionId": ref_rev,
            "provider": "ERCOT",
            "dataset": "np6-905-cd/spp_node_zone_hub",
            "market": "RT",
            "intervalMinutes": 15,
            "seriesRole": "rt_physical_interval_lmp",
        },
    )

    # Unknown query param on GET /api/iso/lmp/prices must return 422 (P0-1)
    bad_lmp_q = editor.call(
        f"iso/lmp/prices?sourceId={src_pjm_west['id']}&unknownParam=1", expected=422
    )
    assert bad_lmp_q["code"] == "iso_lmp_input", bad_lmp_q

    # Cross-session/cross-role spread (DA hourly vs RT virtual hourly) must return 422 (P1-5)
    cross_role_sp = editor.call(
        "iso/lmp/spread",
        {
            "sourceNodeSourceId": src_pjm_west["id"],
            "sinkNodeSourceId": src_pjm_east_rt_hrl["id"],
        },
        expected=422,
    )
    assert cross_role_sp["code"] == "iso_lmp_input", cross_role_sp

    # PJM 4-component sum mismatch must refuse atomically with zero rows stored
    bad_lmp_csv = (
        "starts_at_utc,ends_at_utc,total_lmp,energy_component,congestion_component,loss_component,provider_revision\n"
        "2026-07-15T14:00:00Z,2026-07-15T15:00:00Z,99.00,30.00,5.50,1.50,1\n"
    )
    bad_lmp = editor.call(
        "iso/lmp/import",
        {
            "requestId": str(uuid4()),
            "sourceId": src_pjm_west["id"],
            "provenanceKind": "OperatorRetainedFile",
            "fileFormat": "csv",
            "fileContent": bad_lmp_csv,
        },
        expected=422,
    )
    assert bad_lmp["code"] == "iso_lmp_component_mismatch", bad_lmp

    # Valid PJM DA CSV import
    pjm_west_csv = (
        "starts_at_utc,ends_at_utc,total_lmp,energy_component,congestion_component,loss_component,provider_revision\n"
        "2026-07-15T14:00:00Z,2026-07-15T15:00:00Z,39.35,32.10,5.50,1.75,1\n"
    )
    pjm_east_csv = (
        "starts_at_utc,ends_at_utc,total_lmp,energy_component,congestion_component,loss_component,provider_revision\n"
        "2026-07-15T14:00:00Z,2026-07-15T15:00:00Z,51.85,32.10,18.00,1.75,1\n"
    )
    imp_w = editor.call(
        "iso/lmp/import",
        {
            "requestId": str(uuid4()),
            "sourceId": src_pjm_west["id"],
            "provenanceKind": "OperatorRetainedFile",
            "fileFormat": "csv",
            "fileContent": pjm_west_csv,
        },
    )
    assert imp_w["insertedMeasures"] == 4 and imp_w["duplicateMeasures"] == 0, imp_w
    editor.call(
        "iso/lmp/import",
        {
            "requestId": str(uuid4()),
            "sourceId": src_pjm_east["id"],
            "provenanceKind": "OperatorRetainedFile",
            "fileFormat": "csv",
            "fileContent": pjm_east_csv,
        },
    )

    # Re-importing identical PJM CSV under a new requestId is a D238 no-op (0 inserted, 4 duplicates)
    imp_w_dup = editor.call(
        "iso/lmp/import",
        {
            "requestId": str(uuid4()),
            "sourceId": src_pjm_west["id"],
            "provenanceKind": "OperatorRetainedFile",
            "fileFormat": "csv",
            "fileContent": pjm_west_csv,
        },
    )
    assert imp_w_dup["insertedMeasures"] == 0 and imp_w_dup["duplicateMeasures"] == 4, (
        imp_w_dup
    )

    # Duplicate-only structured batch with invalid provenanceKind must still be rejected upfront (422, P1-4)
    bad_prov_dup = editor.call(
        "iso/lmp/import",
        {
            "requestId": str(uuid4()),
            "sourceId": src_pjm_west["id"],
            "provenanceKind": "BogusProvenance",
            "documentSha256": "a" * 64,
            "rows": [
                {
                    "startsAtUtc": "2026-07-15T14:00:00Z",
                    "endsAtUtc": "2026-07-15T15:00:00Z",
                    "totalLmp": "39.35",
                    "energyComponent": "32.10",
                    "congestionComponent": "5.50",
                    "lossComponent": "1.75",
                    "providerRevision": 1,
                }
            ],
        },
        expected=422,
    )
    assert bad_prov_dup["code"] == "iso_lmp_input", bad_prov_dup

    # Conflicting price on same provider_revision=1 must return 409 iso_lmp_revision_conflict
    pjm_west_conflict_csv = (
        "starts_at_utc,ends_at_utc,total_lmp,energy_component,congestion_component,loss_component,provider_revision\n"
        "2026-07-15T14:00:00Z,2026-07-15T15:00:00Z,40.35,33.10,5.50,1.75,1\n"
    )
    lmp_conf = editor.call(
        "iso/lmp/import",
        {
            "requestId": str(uuid4()),
            "sourceId": src_pjm_west["id"],
            "provenanceKind": "OperatorRetainedFile",
            "fileFormat": "csv",
            "fileContent": pjm_west_conflict_csv,
        },
        expected=409,
    )
    assert lmp_conf["code"] == "iso_lmp_revision_conflict", lmp_conf

    pjm_spread = editor.call(
        "iso/lmp/spread",
        {
            "sourceNodeSourceId": src_pjm_west["id"],
            "sinkNodeSourceId": src_pjm_east["id"],
        },
    )
    assert (
        pjm_spread["measure"] == "congestion_component"
        and pjm_spread["meanSpread"] == "12.5"
    ), pjm_spread

    # NYISO -1 sign LBMP import & negated spread (-12.5)
    ny_a_json = json.dumps(
        [
            {
                "starts_at_utc": "2026-07-15T14:00:00Z",
                "ends_at_utc": "2026-07-15T15:00:00Z",
                "total_lmp": "26.00",
                "energy_component": "30.00",
                "congestion_component": "5.50",
                "loss_component": "1.50",
                "provider_revision": 1,
            },
        ]
    )
    ny_j_json = json.dumps(
        [
            {
                "starts_at_utc": "2026-07-15T14:00:00Z",
                "ends_at_utc": "2026-07-15T15:00:00Z",
                "total_lmp": "13.50",
                "energy_component": "30.00",
                "congestion_component": "18.00",
                "loss_component": "1.50",
                "provider_revision": 1,
            },
        ]
    )
    editor.call(
        "iso/lmp/import",
        {
            "requestId": str(uuid4()),
            "sourceId": src_ny_a["id"],
            "provenanceKind": "OperatorRetainedFile",
            "fileFormat": "json",
            "fileContent": ny_a_json,
        },
    )
    editor.call(
        "iso/lmp/import",
        {
            "requestId": str(uuid4()),
            "sourceId": src_ny_j["id"],
            "provenanceKind": "OperatorRetainedFile",
            "fileFormat": "json",
            "fileContent": ny_j_json,
        },
    )
    ny_spread = editor.call(
        "iso/lmp/spread",
        {"sourceNodeSourceId": src_ny_a["id"], "sinkNodeSourceId": src_ny_j["id"]},
    )
    assert (
        ny_spread["congestionPayoffSign"] == -1 and ny_spread["meanSpread"] == "-12.5"
    ), ny_spread

    # Misaligned 15m ERCOT interval (14:07-14:22) must be rejected (422, P2-1)
    bad_ercot_align = editor.call(
        "iso/lmp/import",
        {
            "requestId": str(uuid4()),
            "sourceId": src_ercot_n["id"],
            "provenanceKind": "OperatorRetainedFile",
            "documentSha256": "b" * 64,
            "rows": [
                {
                    "startsAtUtc": "2026-07-15T14:07:00Z",
                    "endsAtUtc": "2026-07-15T14:22:00Z",
                    "settlementPointPrice": "20",
                    "providerRevision": 1,
                }
            ],
        },
        expected=422,
    )
    assert bad_ercot_align["code"] == "iso_lmp_interval", bad_ercot_align

    # ERCOT 15m RT SPP (4 intervals -> hourly mean: North=40, Houston=52 -> spread=+12)
    ercot_n_csv = (
        "starts_at_utc,ends_at_utc,settlement_point_price,provider_revision\n"
        "2026-07-15T14:00:00Z,2026-07-15T14:15:00Z,20,1\n"
        "2026-07-15T14:15:00Z,2026-07-15T14:30:00Z,30,1\n"
        "2026-07-15T14:30:00Z,2026-07-15T14:45:00Z,50,1\n"
        "2026-07-15T14:45:00Z,2026-07-15T15:00:00Z,60,1\n"
    )
    ercot_h_csv = (
        "starts_at_utc,ends_at_utc,settlement_point_price,provider_revision\n"
        "2026-07-15T14:00:00Z,2026-07-15T14:15:00Z,32,1\n"
        "2026-07-15T14:15:00Z,2026-07-15T14:30:00Z,42,1\n"
        "2026-07-15T14:30:00Z,2026-07-15T14:45:00Z,62,1\n"
        "2026-07-15T14:45:00Z,2026-07-15T15:00:00Z,72,1\n"
    )
    editor.call(
        "iso/lmp/import",
        {
            "requestId": str(uuid4()),
            "sourceId": src_ercot_n["id"],
            "provenanceKind": "OperatorRetainedFile",
            "fileFormat": "csv",
            "fileContent": ercot_n_csv,
        },
    )
    editor.call(
        "iso/lmp/import",
        {
            "requestId": str(uuid4()),
            "sourceId": src_ercot_h["id"],
            "provenanceKind": "OperatorRetainedFile",
            "fileFormat": "csv",
            "fileContent": ercot_h_csv,
        },
    )
    ercot_spread = editor.call(
        "iso/lmp/spread",
        {
            "sourceNodeSourceId": src_ercot_n["id"],
            "sinkNodeSourceId": src_ercot_h["id"],
            "aggregateToHourly": True,
        },
    )
    assert (
        ercot_spread["intervalMinutes"] == 60
        and ercot_spread["intervalCount"] == 1
        and ercot_spread["meanSpread"] == "12"
    ), ercot_spread
    print(
        "PASS ISO LMPs & spreads: PJM +1, NYISO -1, ERCOT 4x15m hourly mean (PublishedClocks), alignment, cross-role & D238 conflict gates",
        flush=True,
    )

    # 8. Auctions, clearing prices (per_mw_hour vs per_mw_period), scheduled refusal, ambiguous node_code, NYISO option refusal, MTA normalization
    auc_pjm = editor.call(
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
            "clearingKnownAtUtc": "2026-06-20T18:00:00Z",
            "status": "cleared",
        },
    )
    auc_pjm_sched = editor.call(
        "iso/auctions/save",
        {
            "requestId": str(uuid4()),
            "isoReferenceCatalogId": ref_cat,
            "isoReferenceRevisionId": ref_rev,
            "isoMarketCode": "pjm",
            "auctionKind": "monthly",
            "auctionCode": "PJM_2026_09_M",
            "roundNumber": 1,
            "deliveryFrom": "2026-09-01",
            "deliveryTo": "2026-10-01",
            "clearingKnownAtUtc": "2026-08-20T18:00:00Z",
            "status": "scheduled",
        },
    )
    auc_ercot = editor.call(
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
            "clearingKnownAtUtc": "2026-06-20T18:00:00Z",
            "status": "cleared",
        },
    )
    auc_nyiso = editor.call(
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
            "clearingKnownAtUtc": "2026-06-20T18:00:00Z",
            "status": "cleared",
        },
    )

    # Unknown query param on GET /api/iso/auctions/clearing-prices must return 422 (P0-1)
    bad_auc_q = editor.call(
        f"iso/auctions/clearing-prices?auctionId={auc_pjm['id']}&extra=1", expected=422
    )
    assert bad_auc_q["code"] == "iso_auction_input", bad_auc_q

    # Clearing prices on a scheduled auction must refuse (422 iso_auction_not_cleared, P2-3)
    sched_refusal = editor.call(
        "iso/auctions/clearing-prices/import",
        {
            "requestId": str(uuid4()),
            "auctionId": auc_pjm_sched["id"],
            "provenanceKind": "OperatorRetainedFile",
            "documentSha256": "c" * 64,
            "rows": [
                {
                    "touClassCode": "on_peak",
                    "rightType": "obligation",
                    "nodeId": pjm_by_code["WEST_HUB"],
                    "clearingPrice": "1000",
                    "priceUnitBasis": "per_mw_period",
                    "currencyCode": "usd",
                }
            ],
        },
        expected=422,
    )
    assert sched_refusal["code"] == "iso_auction_not_cleared", sched_refusal

    # Intra-batch duplicate row on clearing price import must refuse (422 iso_auction_duplicate_row, P2-3)
    dup_row_refusal = editor.call(
        "iso/auctions/clearing-prices/import",
        {
            "requestId": str(uuid4()),
            "auctionId": auc_pjm["id"],
            "provenanceKind": "OperatorRetainedFile",
            "documentSha256": "d" * 64,
            "rows": [
                {
                    "touClassCode": "on_peak",
                    "rightType": "obligation",
                    "nodeId": pjm_by_code["WEST_HUB"],
                    "clearingPrice": "1000",
                    "priceUnitBasis": "per_mw_period",
                    "currencyCode": "usd",
                },
                {
                    "touClassCode": "on_peak",
                    "rightType": "obligation",
                    "nodeId": pjm_by_code["WEST_HUB"],
                    "clearingPrice": "1100",
                    "priceUnitBasis": "per_mw_period",
                    "currencyCode": "usd",
                },
            ],
        },
        expected=422,
    )
    assert dup_row_refusal["code"] == "iso_auction_duplicate_row", dup_row_refusal

    # PJM per_mw_period marks: WEST_HUB exists in BOTH PJM_2026_06 and PJM_2026_12 -> omitting networkModelId must refuse (422, P1-5)
    pjm_auc_csv = (
        "tou_class_code,right_type,node_code,source_node_code,sink_node_code,clearing_price,price_unit_basis,currency_code\n"
        "on_peak,obligation,WEST_HUB,,,1000,per_mw_period,usd\n"
        "on_peak,obligation,EAST_HUB,,,1500,per_mw_period,usd\n"
    )
    ambig_pjm = editor.call(
        "iso/auctions/clearing-prices/import",
        {
            "requestId": str(uuid4()),
            "auctionId": auc_pjm["id"],
            "provenanceKind": "OperatorRetainedFile",
            "fileFormat": "csv",
            "fileContent": pjm_auc_csv,
        },
        expected=422,
    )
    assert ambig_pjm["code"] == "iso_auction_mark_input", ambig_pjm

    # Supplying explicit networkModelId disambiguates WEST_HUB cleanly
    editor.call(
        "iso/auctions/clearing-prices/import",
        {
            "requestId": str(uuid4()),
            "auctionId": auc_pjm["id"],
            "provenanceKind": "OperatorRetainedFile",
            "fileFormat": "csv",
            "fileContent": pjm_auc_csv,
            "networkModelId": nm_pjm["id"],
        },
    )

    # ERCOT per_mw_hour marks: HB_NORTH=1.50, LZ_HOUSTON=3.50 -> path hourly rate = $2/MWh; 352h -> $704
    ercot_auc_csv = (
        "tou_class_code,right_type,node_code,source_node_code,sink_node_code,clearing_price,price_unit_basis,currency_code\n"
        "peak_wd,obligation,HB_NORTH,,,1.50,per_mw_hour,usd\n"
        "peak_wd,obligation,LZ_HOUSTON,,,3.50,per_mw_hour,usd\n"
        "peak_wd,option,,HB_NORTH,LZ_HOUSTON,2.25,per_mw_hour,usd\n"
    )
    editor.call(
        "iso/auctions/clearing-prices/import",
        {
            "requestId": str(uuid4()),
            "auctionId": auc_ercot["id"],
            "provenanceKind": "OperatorRetainedFile",
            "fileFormat": "csv",
            "fileContent": ercot_auc_csv,
        },
    )

    # NYISO must refuse option clearing marks (422 iso_option_unsupported)
    ny_opt_csv = (
        "tou_class_code,right_type,node_code,source_node_code,sink_node_code,clearing_price,price_unit_basis,currency_code\n"
        "on_peak,option,,ZONE_A,ZONE_J,400,per_mw_period,usd\n"
    )
    ny_opt = editor.call(
        "iso/auctions/clearing-prices/import",
        {
            "requestId": str(uuid4()),
            "auctionId": auc_nyiso["id"],
            "provenanceKind": "OperatorRetainedFile",
            "fileFormat": "csv",
            "fileContent": ny_opt_csv,
        },
        expected=422,
    )
    assert ny_opt["code"] == "iso_option_unsupported", ny_opt

    # Normalize must refuse missing mwQuantity and conflicting nodeId + sourceNodeId/sinkNodeId (P1-5 & P2-3)
    bad_norm_mw = editor.call(
        "iso/auctions/normalize",
        {
            "auctionId": auc_pjm["id"],
            "touClassCode": "on_peak",
            "rightType": "obligation",
            "nodeId": pjm_by_code["WEST_HUB"],
        },
        expected=422,
    )
    assert bad_norm_mw["code"] == "iso_auction_mark_input", bad_norm_mw
    bad_norm_both = editor.call(
        "iso/auctions/normalize",
        {
            "auctionId": auc_pjm["id"],
            "touClassCode": "on_peak",
            "rightType": "obligation",
            "nodeId": pjm_by_code["WEST_HUB"],
            "sourceNodeId": pjm_by_code["WEST_HUB"],
            "sinkNodeId": pjm_by_code["EAST_HUB"],
            "mwQuantity": "10",
        },
        expected=422,
    )
    assert bad_norm_both["code"] == "iso_auction_mark_input", bad_norm_both

    # Normalize PJM per_mw_period (352 eligible hours in Jul 2026 w/ Jul 3 NERC holiday)
    pjm_norm = editor.call(
        "iso/auctions/normalize",
        {
            "auctionId": auc_pjm["id"],
            "touClassCode": "on_peak",
            "rightType": "obligation",
            "sourceNodeId": pjm_by_code["WEST_HUB"],
            "sinkNodeId": pjm_by_code["EAST_HUB"],
            "mwQuantity": "10",
            "asOfOperatingDate": "2026-07-16",
        },
    )
    assert pjm_norm["totalEligibleHours"] == 352, pjm_norm
    assert pjm_norm["fullPeriodValue"] == "5000", pjm_norm
    assert pjm_norm["remainingEligibleHours"] == 192, pjm_norm
    assert Fraction(pjm_norm["normalizedHourlyRate"]) == Fraction(500, 352), pjm_norm
    assert Fraction(pjm_norm["remainingPeriodValue"]) == Fraction(5000 * 192, 352), (
        pjm_norm
    )

    # Normalize ERCOT per_mw_hour ($2/MW-hr stays $2/MWh; 352h * 10 MW = $7040; 192h * 10 MW = $3840)
    ercot_norm = editor.call(
        "iso/auctions/normalize",
        {
            "auctionId": auc_ercot["id"],
            "touClassCode": "peak_wd",
            "rightType": "obligation",
            "sourceNodeId": ercot_by_code["HB_NORTH"],
            "sinkNodeId": ercot_by_code["LZ_HOUSTON"],
            "mwQuantity": "10",
            "asOfOperatingDate": "2026-07-16",
        },
    )
    assert (
        ercot_norm["totalEligibleHours"] == 352
        and ercot_norm["normalizedHourlyRate"] == "2"
    ), ercot_norm
    assert (
        ercot_norm["fullPeriodValue"] == "7040"
        and ercot_norm["remainingPeriodValue"] == "3840"
    ), ercot_norm
    print(
        "PASS ISO auction clearing & MTA normalization: PJM per_mw_period, ERCOT per_mw_hour, model disambiguation, scheduled/dup/NYISO refusals",
        flush=True,
    )

    # 9. RLS private_storage and append-only immutability on all 11 operational tables
    private_tables = [
        "market_data.iso_market_tou_classes",
        "market_data.iso_network_models",
        "market_data.iso_pricing_nodes",
        "market_data.iso_node_remaps",
        "market_data.iso_node_location_links",
        "market_data.iso_auctions",
        "market_data.iso_auction_clearing_prices",
        "market_data.iso_topology_requests",
        "power_data.component_sources",
        "power_data.component_batches",
        "power_data.component_prices",
    ]
    for tbl in private_tables:
        direct_count = query(
            f"SET SESSION AUTHORIZATION preview_runtime; SELECT count(*) FROM {tbl};"
        ).strip()
        assert direct_count == "0", (
            f"RLS private_storage leaked rows on {tbl}: {direct_count}"
        )
        _expect_sql_error(query, f"DELETE FROM {tbl};", "immutable")
    print(
        "PASS ISO RLS & immutability: all 11 operational tables enforce private_storage (0 direct rows) and append-only triggers",
        flush=True,
    )

    # 10. D375 commit-certified historical cutoff isolation & historical write refusal
    time.sleep(0.05)
    cutoff_utc = query(
        "SELECT to_char(clock_timestamp() AT TIME ZONE 'UTC', 'YYYY-MM-DD\"T\"HH24:MI:SS.US\"Z\"');"
    ).strip()
    time.sleep(0.05)

    # Record a later LMP revision (rev 2: WEST_HUB congestion changes 5.50 -> 7.50) AFTER cutoff_utc
    pjm_west_rev2_csv = (
        "starts_at_utc,ends_at_utc,total_lmp,energy_component,congestion_component,loss_component,provider_revision\n"
        "2026-07-15T14:00:00Z,2026-07-15T15:00:00Z,41.35,32.10,7.50,1.75,2\n"
    )
    editor.call(
        "iso/lmp/import",
        {
            "requestId": str(uuid4()),
            "sourceId": src_pjm_west["id"],
            "provenanceKind": "OperatorRetainedFile",
            "fileFormat": "csv",
            "fileContent": pjm_west_rev2_csv,
        },
    )
    # Current working read sees rev 2 (spread = 18.00 - 7.50 = 10.5)
    spread_now = editor.call(
        "iso/lmp/spread",
        {
            "sourceNodeSourceId": src_pjm_west["id"],
            "sinkNodeSourceId": src_pjm_east["id"],
        },
    )
    assert spread_now["meanSpread"] == "10.5", spread_now

    # Switch to historical cutoff BEFORE rev 2 -> must still see rev 1 (spread = 12.5)
    hist_ctx = editor.call(
        "market/context",
        {
            "effectiveOn": "2020-12-18",
            "knownAt": cutoff_utc,
            "mode": "at",
            "selection": "latest_correction",
            "snapshotId": snap_id,
            "frameSelectionPolicy": "preserve_origin_or_unique_asof_frame_v1",
        },
    )
    hist_snap = hist_ctx.get("snapshotId") or snap_id
    spread_hist = editor.call(
        "iso/lmp/spread",
        {
            "sourceNodeSourceId": src_pjm_west["id"],
            "sinkNodeSourceId": src_pjm_east["id"],
            "snapshotId": hist_snap,
        },
    )
    assert spread_hist["meanSpread"] == "12.5", (
        f"Historical cutoff leaked post-cutoff rev 2: {spread_hist}"
    )

    # Writes under historical context must be refused
    hist_write = editor.call(
        "iso/network-models/save",
        {
            "requestId": str(uuid4()),
            "isoReferenceCatalogId": ref_cat,
            "isoReferenceRevisionId": ref_rev,
            "isoMarketCode": "pjm",
            "modelCode": "PJM_HIST_BLOCKED",
            "effectiveFrom": "2026-09-01",
            "sourceCode": "iso_feed",
        },
        expected=422,
    )
    assert hist_write["code"] == "iso_historical", hist_write

    editor.call("market/current", {})
    print(
        "PASS ISO D375 temporal cutoff: historical context sees rev 1 (12.5), excludes post-cutoff rev 2 (10.5), and refuses writes",
        flush=True,
    )

    _check_component_collection(
        query,
        manifest,
        editor,
        src_pjm_east_rt_hrl["id"],
        src_ercot_n["id"],
        src_pjm_west["id"],
    )


def _check_component_collection(
    query: Callable[[str], str],
    manifest: dict[str, Any],
    editor: PreviewClient,
    pjm_source: str,
    ercot_source: str,
    unlinked_source: str,
) -> None:
    """Scheduled collection records ISO components only through the fenced collector."""
    for function, collector in (
        ("power_data.component_source_config(uuid)", "true"),
        ("power_data.finish_component_attempt(uuid,jsonb,jsonb)", "true"),
        ("power_data.record_components(uuid,jsonb)", "false"),
    ):
        privileges = query(
            f"SELECT has_function_privilege('openetrm_runtime','{function}','EXECUTE')::text"
            f"||','||has_function_privilege('openetrm_collector','{function}','EXECUTE')::text;"
        )
        assert privileges == "false," + collector, (function, privileges)
    c, r, rr, t, w = (
        manifest[k]
        for k in (
            "catalogId",
            "referenceCatalogId",
            "referenceRevisionId",
            "tenantId",
            "workspaceId",
        )
    )
    login = "synthetic_iso_collector_" + uuid4().hex[:8]
    actor, pjm_job, ercot_job, pjm_price, ercot_price = (str(uuid4()) for _ in range(5))
    day = "2026-07-16"

    def capture(clock: str) -> str:
        return (
            "(SELECT encode(definition_digest,'hex') FROM ref_data.clock_captures "
            f"WHERE(catalog_id,revision_id,clock_code)=('{r}','{rr}','{clock}'))"
        )

    query(f"""CREATE ROLE {login} LOGIN IN ROLE openetrm_collector;
    INSERT INTO security.principals VALUES('{actor}','service',true);
    INSERT INTO security.workspace_memberships VALUES('{t}','{w}','{actor}','{login}','Synthetic ISO collector',true,1);
    INSERT INTO security.role_grants SELECT gen_random_uuid(),'{actor}',id,'{t}','{w}',clock_timestamp(),'9999-12-31',false FROM security.roles WHERE code='market_data_editor';
    INSERT INTO power_data.collectors VALUES('{login}','{actor}','{t}','{w}','{c}');
    INSERT INTO power_data.sources VALUES('{pjm_price}','{c}','Synthetic ISO PJM delivery prices','PJM','rt_hrl_lmps','RT','51291',60,'{r}','{rr}','test_hub_a','synthetic_eastern','usd','test_power_quantity');
    INSERT INTO power_data.sources VALUES('{ercot_price}','{c}','Synthetic ISO ERCOT delivery prices','ERCOT','np6-905-cd/spp_node_zone_hub','RT','HB_NORTH',15,'{r}','{rr}','test_hub_a','synthetic_central','usd','test_power_quantity');
    INSERT INTO power_data.jobs VALUES('{pjm_job}',gen_random_uuid(),'Synthetic ISO PJM components','{login}','{c}','PJM',true,false,'0 8 * * *','UTC',-7,-1);
    INSERT INTO power_data.jobs VALUES('{ercot_job}',gen_random_uuid(),'Synthetic ISO ERCOT components','{login}','{c}','ERCOT',true,false,'0 8 * * *','UTC',-7,-1);
    INSERT INTO power_data.job_sources VALUES('{pjm_job}','{pjm_price}','{c}'),('{ercot_job}','{ercot_price}','{c}');
    INSERT INTO power_data.component_job_sources VALUES('{pjm_job}','{c}','{pjm_source}'),('{ercot_job}','{c}','{ercot_source}');
    INSERT INTO power_data.operating_days VALUES('{r}','{rr}','synthetic_eastern','{day}','2026-07-16T04:00:00Z','2026-07-17T04:00:00Z',{capture("synthetic_eastern")}) ON CONFLICT DO NOTHING;
    INSERT INTO power_data.operating_days VALUES('{r}','{rr}','synthetic_central','{day}','2026-07-16T05:00:00Z','2026-07-17T05:00:00Z',{capture("synthetic_central")}) ON CONFLICT DO NOTHING;""")

    config = json.loads(
        query(
            f"SET SESSION AUTHORIZATION {login};"
            f"SELECT power_data.component_source_config('{pjm_job}')::text;"
        ).splitlines()[-1]
    )
    assert len(config) == 1 and config[0]["id"] == pjm_source, config
    assert config[0]["point"] == "51291" and config[0]["contract"]["code"] == "pjm", (
        config
    )
    assert config[0]["clockCapture"]["clock_code"] == "iso_eastern", config

    def interval(start: str, n: int, minutes: int) -> tuple[str, str]:
        base = datetime.fromisoformat(start)
        return (
            (base + timedelta(minutes=n * minutes)).strftime("%Y-%m-%dT%H:%M:%SZ"),
            (base + timedelta(minutes=(n + 1) * minutes)).strftime(
                "%Y-%m-%dT%H:%M:%SZ"
            ),
        )

    def prices(
        source: str, start: str, count: int, minutes: int, revision: int | None
    ) -> str:
        rows = []
        for n in range(count):
            begins, ends = interval(start, n, minutes)
            rows.append(
                {"start": begins, "end": ends, "price": "1", "revision": revision}
            )
        return json.dumps([{"sourceId": source, "rows": rows}])

    def pjm_rows(
        count: int = 24, total: str = "36.75", revised_hour: int | None = None
    ) -> str:
        rows = []
        for n in range(count):
            begins, ends = interval("2026-07-16T04:00:00Z", n, 60)
            rows.append(
                {
                    "startsAtUtc": begins,
                    "endsAtUtc": ends,
                    "totalLmp": "40.75" if n == revised_hour else total,
                    "energyComponent": "34" if n == revised_hour else "30",
                    "congestionComponent": "5.5",
                    "lossComponent": "1.25",
                    "providerRevision": 2 if n == revised_hour else 1,
                }
            )
        return json.dumps([{"componentSourceId": pjm_source, "rows": rows}])

    def ercot_rows(changed: int | None = None) -> str:
        rows = []
        for n in range(96):
            begins, ends = interval("2026-07-16T05:00:00Z", n, 15)
            rows.append(
                {
                    "startsAtUtc": begins,
                    "endsAtUtc": ends,
                    "settlementPointPrice": "-26.5" if n == changed else "25",
                    "providerRevision": None,
                }
            )
        return json.dumps([{"componentSourceId": ercot_source, "rows": rows}])

    def publish(job: str, regular: str, components: str) -> None:
        query(f"""SET SESSION AUTHORIZATION {login};SELECT power_data.worker_lock();
        DO $$DECLARE a uuid;BEGIN a=power_data.begin_attempt('{job}','{day}','{day}');
        PERFORM power_data.finish_component_attempt(a,'{regular}'::jsonb,'{components}'::jsonb);END$$;""")

    def stored(source: str) -> str:
        return query(
            "SELECT count(*)::text||','||coalesce(max(provider_revision),0)::text||','||"
            "(SELECT count(*) FROM power_data.component_batches b WHERE b.source_id=p.source_id "
            f"AND b.provenance_kind='OfficialIsoApi' AND b.actor_id='{actor}')::text "
            f"FROM power_data.component_prices p WHERE source_id='{source}' "
            "AND starts_at>='2026-07-16T00:00:00Z' AND starts_at<'2026-07-18T00:00:00Z' GROUP BY source_id;"
        )

    pjm_regular = prices(pjm_price, "2026-07-16T04:00:00Z", 24, 60, 1)
    ercot_regular = prices(ercot_price, "2026-07-16T05:00:00Z", 96, 15, None)
    publish(pjm_job, pjm_regular, pjm_rows())
    assert stored(pjm_source) == "96,1,1", stored(pjm_source)
    # D238: an unchanged collection publishes nothing new.
    publish(pjm_job, pjm_regular, pjm_rows())
    assert stored(pjm_source) == "96,1,1", stored(pjm_source)
    # A provider revision of one hour publishes only its four new measures.
    publish(pjm_job, pjm_regular, pjm_rows(revised_hour=5))
    assert stored(pjm_source) == "100,2,2", stored(pjm_source)
    for components, refusal in (
        (pjm_rows(total="99"), "iso_lmp_component_mismatch"),
        (pjm_rows(count=23), "collection_coverage"),
        (
            json.dumps(
                [
                    {
                        "componentSourceId": unlinked_source,
                        "rows": json.loads(pjm_rows())[0]["rows"],
                    }
                ]
            ),
            "collection_input",
        ),
    ):
        _expect_sql_error(
            query,
            f"""SET SESSION AUTHORIZATION {login};SELECT power_data.worker_lock();
            DO $$DECLARE a uuid;BEGIN a=power_data.begin_attempt('{pjm_job}','{day}','{day}');
            PERFORM power_data.finish_component_attempt(a,'{pjm_regular}'::jsonb,'{components}'::jsonb);END$$;""",
            refusal,
        )
    assert stored(pjm_source) == "100,2,2", stored(pjm_source)
    # Hour 5 now holds version 2: an older version than the one recorded is refused.
    _expect_sql_error(
        query,
        f"""SET SESSION AUTHORIZATION {login};SELECT power_data.worker_lock();
        DO $$DECLARE a uuid;BEGIN a=power_data.begin_attempt('{pjm_job}','{day}','{day}');
        PERFORM power_data.finish_component_attempt(a,'{pjm_regular}'::jsonb,'{pjm_rows()}'::jsonb);END$$;""",
        "iso_lmp_revision_conflict",
    )
    # Components need this worker's own running attempt: none, or one already finished.
    finished = query(
        f"SELECT id FROM power_data.attempts WHERE job_id='{pjm_job}' AND state='succeeded' ORDER BY started_at LIMIT 1;"
    )
    for token in (str(uuid4()), finished):
        _expect_sql_error(
            query,
            f"SET SESSION AUTHORIZATION {login};SELECT power_data.worker_lock();"
            f"SELECT power_data.finish_component_attempt('{token}','{pjm_regular}'::jsonb,'{pjm_rows()}'::jsonb);",
            "collection_fence",
        )
    assert stored(pjm_source) == "100,2,2", stored(pjm_source)
    # Collected rows read back like imported rows, latest revision first.
    read = editor.call(
        f"iso/lmp/prices?sourceId={pjm_source}&fromUtc=2026-07-16T04:00:00Z&toUtc=2026-07-17T04:00:00Z&limit=100"
    )
    by_start = {row["startsAtUtc"][:19]: row for row in read["rows"]}
    assert len(by_start) == 24, read
    revised = by_start["2026-07-16T09:00:00"]
    assert (
        revised["totalLmp"],
        revised["providerRevision"],
        revised["provenanceKind"],
    ) == (
        "40.75",
        2,
        "OfficialIsoApi",
    ), revised
    # ERCOT has no provider revision: a changed price is the next local revision.
    publish(ercot_job, ercot_regular, ercot_rows())
    assert stored(ercot_source) == "96,1,1", stored(ercot_source)
    publish(ercot_job, ercot_regular, ercot_rows())
    assert stored(ercot_source) == "96,1,1", stored(ercot_source)
    publish(ercot_job, ercot_regular, ercot_rows(changed=10))
    assert stored(ercot_source) == "97,2,2", stored(ercot_source)
    print(
        "PASS ISO component collection: collector-only entry points, complete PJM components and ERCOT SPP per attempt, "
        "D238 no-op repeats, provider and local revisions, sum, coverage, membership and fence refusals",
        flush=True,
    )


MIGRATION = "0505_iso_topology_and_lmp_components.sql"
PRIVATE_TABLES = (
    ("market_data", "iso_market_tou_classes"),
    ("market_data", "iso_network_models"),
    ("market_data", "iso_pricing_nodes"),
    ("market_data", "iso_node_remaps"),
    ("market_data", "iso_node_location_links"),
    ("market_data", "iso_auctions"),
    ("market_data", "iso_auction_clearing_prices"),
    ("market_data", "iso_topology_requests"),
    ("power_data", "component_sources"),
    ("power_data", "component_batches"),
    ("power_data", "component_prices"),
)
RUNTIME_DEFINER_FUNCTIONS = (
    ("market_data", "iso_read_topology"),
    ("market_data", "iso_read_component_prices"),
    ("market_data", "iso_read_auction_clearing_prices"),
    ("market_data", "iso_save_tou_class"),
    ("market_data", "iso_save_network_model"),
    ("market_data", "iso_save_pricing_nodes"),
    ("market_data", "iso_record_node_remap_group"),
    ("market_data", "iso_save_node_location_link"),
    ("market_data", "iso_save_auction"),
    ("market_data", "iso_record_auction_clearing_prices"),
    ("power_data", "iso_save_component_source"),
    ("power_data", "iso_record_component_lmp_batch"),
)
OWNER_ONLY_DEFINER_FUNCTIONS = (("market_data", "iso_topology_visible"),)


def run_upgrade_check() -> None:
    """Verify live PostgreSQL 19 migration upgrade from 0504 -> 0505 on a populated database."""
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
        before_tables = json.loads(
            query("SELECT to_json(security.reference_display_tables())::text;")
        )
        assert "clock_captures" in before_tables, before_tables
        assert "incoterms_rules" in before_tables, before_tables
        assert "iso_markets" not in before_tables, before_tables
        retained["manifest"] = manifest
        retained["before_tables"] = before_tables

    def after(query: Callable[[str], str], _manifest: dict[str, Any]) -> None:
        assert "manifest" in retained, "Migration 0505 before-hook did not execute"
        manifest = retained["manifest"]
        after_tables = json.loads(
            query("SELECT to_json(security.reference_display_tables())::text;")
        )
        assert "clock_captures" in after_tables, after_tables
        assert (
            after_tables.index("iso_markets")
            == after_tables.index("incoterms_rules") + 1
        ), after_tables
        assert (
            query(
                "SELECT security.reference_display_editor_fields('iso_markets')::text;"
            )
            == "[]"
        )

        # Verify ref_data.iso_markets owner, RLS, openetrm_risk_worker SELECT grant and mirrored clock_rules SELECT policies (P0-2)
        iso_meta = query(
            "SELECT pg_get_userbyid(c.relowner) || ',' || c.relrowsecurity::text || ',' || c.relforcerowsecurity::text || ',' "
            "|| has_table_privilege('openetrm_runtime', 'ref_data.iso_markets', 'SELECT')::text || ',' "
            "|| has_table_privilege('openetrm_risk_worker', 'ref_data.iso_markets', 'SELECT')::text "
            "FROM pg_class c JOIN pg_namespace n ON n.oid=c.relnamespace "
            "WHERE n.nspname='ref_data' AND c.relname='iso_markets';"
        ).strip()
        assert iso_meta == "openetrm_security_owner,true,true,true,true", iso_meta
        clock_policies = json.loads(
            query(
                "SELECT coalesce(jsonb_agg(polname ORDER BY polname),'[]'::jsonb)::text "
                "FROM pg_policy WHERE polrelid='ref_data.clock_rules'::regclass AND polcmd IN('r','*');"
            )
        )
        iso_policies = json.loads(
            query(
                "SELECT coalesce(jsonb_agg(polname ORDER BY polname),'[]'::jsonb)::text "
                "FROM pg_policy WHERE polrelid='ref_data.iso_markets'::regclass AND polcmd IN('r','*');"
            )
        )
        assert "risk_worker_service" in iso_policies, iso_policies
        assert iso_policies == sorted([*clock_policies, "owner_access"]), (
            iso_policies,
            clock_policies,
        )

        # Verify all 11 operational tables have RLS + FORCE RLS + owner + private_storage + immutable trigger
        for schema_name, table_name in PRIVATE_TABLES:
            row = query(
                f"SELECT c.relrowsecurity::text || ',' || c.relforcerowsecurity::text || ',' "
                f"|| pg_get_userbyid(c.relowner) || ',' "
                f"|| EXISTS(SELECT 1 FROM pg_policy p WHERE p.polrelid=c.oid AND p.polname='private_storage')::text || ',' "
                f"|| EXISTS(SELECT 1 FROM pg_trigger t WHERE t.tgrelid=c.oid AND NOT t.tgisinternal AND t.tgname='immutable_record')::text "
                f"FROM pg_class c JOIN pg_namespace n ON n.oid=c.relnamespace "
                f"WHERE n.nspname='{schema_name}' AND c.relname='{table_name}';"
            ).strip()
            assert row == "true,true,openetrm_security_owner,true,true", (
                f"{schema_name}.{table_name}: {row}"
            )

        # Verify all 12 runtime-callable SECURITY DEFINER functions have pinned search_path, UTC TimeZone, owner, and runtime-only EXECUTE
        for schema_name, func_name in RUNTIME_DEFINER_FUNCTIONS:
            row = query(
                f"SELECT p.prosecdef::text || ',' || pg_get_userbyid(p.proowner) || ',' "
                f"|| ('search_path=pg_catalog' = ANY(coalesce(p.proconfig, ARRAY[]::text[])))::text || ',' "
                f"|| ('TimeZone=UTC' = ANY(coalesce(p.proconfig, ARRAY[]::text[])))::text || ',' "
                f"|| has_function_privilege('public', p.oid, 'EXECUTE')::text || ',' "
                f"|| has_function_privilege('openetrm_runtime', p.oid, 'EXECUTE')::text "
                f"FROM pg_proc p JOIN pg_namespace n ON n.oid=p.pronamespace "
                f"WHERE n.nspname='{schema_name}' AND p.proname='{func_name}';"
            ).strip()
            assert row == "true,openetrm_security_owner,true,true,false,true", (
                f"{schema_name}.{func_name}: {row}"
            )

        # Verify internal iso_topology_visible helper is owner-only (NOT executable by openetrm_runtime or PUBLIC, P1-2)
        for schema_name, func_name in OWNER_ONLY_DEFINER_FUNCTIONS:
            row = query(
                f"SELECT p.prosecdef::text || ',' || pg_get_userbyid(p.proowner) || ',' "
                f"|| ('search_path=pg_catalog' = ANY(coalesce(p.proconfig, ARRAY[]::text[])))::text || ',' "
                f"|| ('TimeZone=UTC' = ANY(coalesce(p.proconfig, ARRAY[]::text[])))::text || ',' "
                f"|| has_function_privilege('public', p.oid, 'EXECUTE')::text || ',' "
                f"|| has_function_privilege('openetrm_runtime', p.oid, 'EXECUTE')::text "
                f"FROM pg_proc p JOIN pg_namespace n ON n.oid=p.pronamespace "
                f"WHERE n.nspname='{schema_name}' AND p.proname='{func_name}';"
            ).strip()
            assert row == "true,openetrm_security_owner,true,true,false,false", (
                f"{schema_name}.{func_name}: {row}"
            )

        # Verify ref_data.iso_markets accepts all 7 North American ISO contracts and refuses wrong dimensions
        tzdb = installed_tzdb()
        ref_cat, ref_rev = _seed_iso_reference_bundle(
            query, manifest["referenceCatalogId"], manifest["referenceRevisionId"], tzdb
        )
        cnt = int(
            query(
                f"SELECT count(*) FROM ref_data.iso_markets WHERE catalog_id='{ref_cat}' AND revision_id='{ref_rev}';"
            ).strip()
        )
        assert cnt == 7, cnt

        bad_rev = str(uuid4())
        _expect_sql_error(
            query,
            f"""
            INSERT INTO ref_data.revisions(catalog_id,id,revision_key,state)
            VALUES('{ref_cat}','{bad_rev}','iso_bad_dim','draft');
            DO $$DECLARE t text; BEGIN
             FOREACH t IN ARRAY security.reference_display_tables() LOOP
              IF t <> 'iso_markets' THEN
               EXECUTE format(
                'INSERT INTO ref_data.%I SELECT (jsonb_populate_record(NULL::ref_data.%I, to_jsonb(r)||jsonb_build_object(''revision_id'',''%s''))).* FROM ref_data.%I r WHERE catalog_id=''%s'' AND revision_id=''%s''',
                t, t, '{bad_rev}', t, '{ref_cat}', '{ref_rev}');
              END IF;
             END LOOP;
            END$$;
            INSERT INTO ref_data.iso_markets(
                catalog_id,revision_id,code,name,clock_code,currency_code,energy_quantity_code,
                power_quantity_code,holiday_calendar_code,da_settlement_minutes,
                rt_physical_settlement_minutes,rt_fmm_minutes,rt_virtual_settlement_basis,
                lmp_structure,congestion_payoff_sign,ftr_settlement_measure,ftr_supports_options,
                ftr_billing_style,capacity_market_kind,lmp_sum_tolerance
            )
            SELECT '{ref_cat}','{bad_rev}','bad_iso','Bad ISO',clock_code,currency_code,
                energy_quantity_code,energy_quantity_code,holiday_calendar_code,da_settlement_minutes,
                rt_physical_settlement_minutes,rt_fmm_minutes,rt_virtual_settlement_basis,
                lmp_structure,congestion_payoff_sign,ftr_settlement_measure,ftr_supports_options,
                ftr_billing_style,capacity_market_kind,lmp_sum_tolerance
            FROM ref_data.iso_markets
            WHERE catalog_id='{ref_cat}' AND revision_id='{ref_rev}' AND code='pjm';
            """,
            "iso_market_power_quantity",
        )
        print(
            "PASS ISO upgrade 0504 -> 0505: reference display tables, risk worker access, 11 RLS/append-only tables, "
            "12 runtime + 1 owner-only SECURITY DEFINER functions, 7 ISO contracts and SI dimension trigger verified",
            flush=True,
        )

    run_with_cluster(
        checks=after,
        before_migration=before,
        fixture_factory=lambda _: ("", "", "", retained.get("manifest", {})),
    )


if __name__ == "__main__":
    run_upgrade_check()
