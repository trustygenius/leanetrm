"""PostgreSQL 19 migration upgrade and live HTTP/Risk/Worker verification for Slice 2 ISO FTR obligations (D561)."""

from __future__ import annotations

import hashlib
import time
from collections.abc import Callable
from fractions import Fraction
from pathlib import Path
from typing import Any
from uuid import uuid4

ROOT = Path(__file__).resolve().parents[1]
MIGRATION = "0527_iso_ftr_obligations.sql"

OPERATIONAL_TABLES = (
    ("settlement_data", "iso_accounts"),
    ("trading", "iso_ftr_account_book_mappings"),
    ("trading", "iso_ftr_sides"),
    ("trading", "iso_ftr_instruments"),
    ("trading", "iso_ftr_memberships"),
    ("trading", "iso_ftr_trade_revisions"),
    ("trading", "iso_ftr_award_intake_batches"),
    ("trading", "iso_ftr_award_intake_rows"),
    ("trading", "iso_ftr_award_bookings"),
    ("settlement_data", "iso_ftr_hourly_funding_factors"),
    ("settlement_data", "iso_ftr_account_hour_determinations"),
    ("settlement_data", "iso_ftr_trade_target_determinations"),
    ("settlement_data", "iso_ftr_period_excess_allocations"),
    ("settlement_data", "iso_ftr_payments"),
    ("trading", "iso_ftr_requests"),
)

RUNTIME_DEFINER_FUNCTIONS = (
    ("security", "iso_ftr_check_request"),
    ("security", "iso_ftr_record_batch_receipt"),
    ("security", "iso_ftr_save_account"),
    ("security", "iso_ftr_save_account_mapping"),
    ("security", "iso_ftr_book_obligation"),
    ("security", "iso_ftr_stage_award_batch"),
    ("security", "iso_ftr_link_award_booking"),
    ("security", "iso_ftr_record_funding_factors"),
    ("security", "iso_ftr_record_account_hour_determination"),
    ("security", "iso_ftr_record_excess_allocation"),
    ("security", "iso_ftr_record_payment"),
    ("security", "iso_ftr_read_accounts_and_mappings"),
    ("security", "iso_ftr_read_award_batches"),
    ("security", "iso_ftr_read_funding"),
)

RISK_WORKER_DEFINER_FUNCTIONS = (
    ("security", "iso_ftr_position_scope"),
    ("security", "read_iso_ftr_positions"),
    ("security", "read_iso_ftr_node_evidence"),
)

OWNER_ONLY_FUNCTIONS = (
    ("security", "iso_ftr_scope"),
    ("security", "iso_ftr_visible"),
    ("security", "iso_ftr_gcd"),
)

ISO_FTR_CURVES = (
    ("pjm_node_a_cong", "PJM Node A congestion", "2.50"),
    ("pjm_node_b_cong", "PJM Node B congestion", "1.25"),
    ("pjm_node_c_cong", "PJM Node C congestion", "6.00"),
    ("pjm_node_d_cong", "PJM Node D congestion", "8.50"),
    ("nyiso_west_cong", "NYISO West congestion", "4.00"),
    ("nyiso_hudv_cong", "NYISO Hudson Valley congestion", "1.50"),
    ("pjm_ac_spread", "PJM Node A to Node C spread", "3.50"),
)

TRADES_VIEW = {
    "mode": "trades",
    "bookIds": [],
    "portfolioIds": [],
    "groupBy": [],
    "measures": [],
    "pivotConvention": None,
}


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


def _sha256_hex(text: str) -> str:
    return hashlib.sha256(text.encode("utf-8")).hexdigest()


def _exact(value: Any) -> Fraction:
    assert value is not None, "Expected exact numeric string, got None"
    return Fraction(str(value))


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


def prepare_iso_ftr_fixture(
    query: Callable[[str], str],
    manifest: dict[str, Any],
) -> dict[str, Any]:
    """Seed a sealed ISO reference revision and forward nodal congestion market bundle before session closes."""
    from preview_fixture import fixture_clock_publications, installed_tzdb
    from seed_fixture_market import load_market

    tzdb = installed_tzdb()
    cat = manifest["catalogId"]
    rc = manifest["referenceCatalogId"]
    base_rr = manifest["referenceRevisionId"]
    rr = str(uuid4())
    iso_mkt_rev = str(uuid4())
    rev_key = f"iso_slice2_{rr.replace('-', '')[:12]}"

    clock_sql = fixture_clock_publications(
        {
            "referenceCatalogId": rc,
            "referenceRevisionId": rr,
            "from": "2020-01-01",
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

    main_frames = [f for f in manifest["frames"] if not f.get("ppaBundle")]
    assert main_frames, "ISO FTR fixture requires explicit baseline frames"

    contracts_by_curve: dict[str, str] = {}
    series_by_curve: dict[str, str] = {}
    market_sql_parts = [
        "BEGIN;",
        f"INSERT INTO ref_data.revisions(catalog_id, id, revision_key) VALUES('{rc}', '{rr}', '{rev_key}');",
        f"""DO $$DECLARE t text; BEGIN
         FOREACH t IN ARRAY security.reference_display_tables() LOOP
          EXECUTE format(
           'INSERT INTO ref_data.%I SELECT (jsonb_populate_record(NULL::ref_data.%I, to_jsonb(r)||jsonb_build_object(''revision_id'',''%s''))).* FROM ref_data.%I r WHERE catalog_id=''%s'' AND revision_id=''%s''',
           t, t, '{rr}', t, '{rc}', '{base_rr}');
         END LOOP;
        END$$;""",
        f"""INSERT INTO ref_data.dimensions(catalog_id, revision_id, code, mass_power, length_power, time_power, temperature_power, amount_power, current_power, luminous_power)
        VALUES ('{rc}','{rr}','energy',1,2,-2,0,0,0,0), ('{rc}','{rr}','power',1,2,-3,0,0,0,0)
        ON CONFLICT (catalog_id, revision_id, code) DO NOTHING;""",
        f"""INSERT INTO ref_data.commodities(catalog_id, revision_id, code, name, quantity_dimension_code, icon_code)
        VALUES ('{rc}','{rr}','iso_power','ISO electricity','energy','bolt')
        ON CONFLICT (catalog_id, revision_id, code) DO NOTHING;""",
        f"""INSERT INTO ref_data.units(catalog_id, revision_id, code, symbol, dimension_code)
        VALUES ('{rc}','{rr}','iso_mwh','MWh','energy'), ('{rc}','{rr}','iso_mw','MW','power')
        ON CONFLICT (catalog_id, revision_id, code) DO NOTHING;""",
        f"""INSERT INTO ref_data.commodity_units(catalog_id, revision_id, commodity_code, unit_code, dimension_code)
        VALUES ('{rc}','{rr}','iso_power','iso_mwh','energy')
        ON CONFLICT (catalog_id, revision_id, commodity_code, unit_code) DO NOTHING;""",
        f"""INSERT INTO ref_data.commodity_locations(catalog_id, revision_id, commodity_code, location_code)
        VALUES ('{rc}','{rr}','iso_power','test_hub_a')
        ON CONFLICT (catalog_id, revision_id, commodity_code, location_code) DO NOTHING;""",
        f"""INSERT INTO ref_data.measurement_bases(catalog_id, revision_id, code, commodity_code, dimension_code)
        VALUES ('{rc}','{rr}','iso_energy_basis','iso_power','energy'), ('{rc}','{rr}','iso_power_basis','iso_power','power')
        ON CONFLICT (catalog_id, revision_id, code) DO NOTHING;""",
        f"""INSERT INTO ref_data.quantity_specifications(catalog_id, revision_id, code, commodity_code, basis_code, unit_code, dimension_code)
        VALUES
         ('{rc}','{rr}','iso_power_mwh','iso_power','iso_energy_basis','iso_mwh','energy'),
         ('{rc}','{rr}','iso_power_mw','iso_power','iso_power_basis','iso_mw','power')
        ON CONFLICT (catalog_id, revision_id, code) DO NOTHING;""",
        f"""INSERT INTO ref_data.clock_rules(catalog_id, revision_id, code, kind, fixed_offset_seconds, iana_zone, tzdb_version)
        VALUES
         ('{rc}','{rr}','iso_eastern','iana',NULL,'America/New_York','{tzdb}'),
         ('{rc}','{rr}','iso_central','iana',NULL,'America/Chicago','{tzdb}'),
         ('{rc}','{rr}','iso_pacific','iana',NULL,'America/Los_Angeles','{tzdb}'),
         ('{rc}','{rr}','iso_miso_est','fixed_offset',-18000,NULL,NULL)
        ON CONFLICT (catalog_id, revision_id, code) DO NOTHING;""",
        clock_sql,
        f"""INSERT INTO ref_data.calendars(catalog_id, revision_id, code, clock_code, weekend_mask, coverage_from, coverage_to)
        VALUES ('{rc}','{rr}','iso_nerc_2026','iso_eastern',96,'2020-01-01','2028-01-01')
        ON CONFLICT (catalog_id, revision_id, code) DO NOTHING;""",
        f"""INSERT INTO ref_data.calendar_days(catalog_id, revision_id, calendar_code, business_date, is_business_day, description)
        VALUES ('{rc}','{rr}','iso_nerc_2026','2026-07-03',false,'Independence Day observed (synthetic NERC)')
        ON CONFLICT (catalog_id, revision_id, calendar_code, business_date) DO NOTHING;""",
        f"""INSERT INTO ref_data.sources(catalog_id, revision_id, code, kind, locator, retrieved_at, distribution_review)
        VALUES ('{rc}','{rr}','iso_feed','synthetic','synthetic://iso-ftr-check','2020-12-01T00:00:00Z','redistributable')
        ON CONFLICT (catalog_id, revision_id, code) DO NOTHING;""",
        f"""INSERT INTO ref_data.quote_specifications(
         catalog_id, revision_id, code, commodity_code, kind, quantity_code, currency_code,
         multiplier, trading_tick, clearing_increment, minimum, maximum)
        VALUES ('{rc}','{rr}','iso_cong_quote','iso_power','outright','iso_power_mwh','usd',1,0.01,0.01,-1000,1000)
        ON CONFLICT (catalog_id, revision_id, code) DO NOTHING;""",
        f"""INSERT INTO ref_data.price_index_definitions(
         catalog_id, revision_id, code, commodity_code, location_code, currency_code,
         quote_unit_code, quote_multiplier, calendar_code)
        VALUES ('{rc}','{rr}','iso_cong_index','iso_power','test_hub_a','usd','iso_mwh',1,'iso_nerc_2026')
        ON CONFLICT (catalog_id, revision_id, code) DO NOTHING;""",
        f"""INSERT INTO ref_data.delivery_profiles(
         catalog_id, revision_id, code, kind, clock_code, calendar_code, quantity_basis, interval_minutes)
        VALUES ('{rc}','{rr}','iso_uniform','uniform','iso_eastern','iso_nerc_2026','fixed_total',60)
        ON CONFLICT (catalog_id, revision_id, code) DO NOTHING;""",
        f"""INSERT INTO ref_data.settlement_targets(catalog_id, revision_id, code, kind, index_a_code, index_b_code)
        VALUES ('{rc}','{rr}','iso_cong_target','index','iso_cong_index',NULL)
        ON CONFLICT (catalog_id, revision_id, code) DO NOTHING;""",
        f"""INSERT INTO ref_data.iso_markets VALUES
         ('{rc}','{rr}','pjm','PJM Interconnection','iso_eastern','usd','iso_power_mwh','iso_power_mw','iso_nerc_2026',60,5,NULL,'hourly_integrated_rt_lmp','energy_congestion_loss',1,'congestion_component',true,'pro_rata_monthly','rpm',0.01),
         ('{rc}','{rr}','ercot','ERCOT','iso_central','usd','iso_power_mwh','iso_power_mw','iso_nerc_2026',60,15,NULL,'hourly_mean_15m_spp','single_spp',1,'settlement_point_price',true,'upfront_invoice','not_applicable',0.01),
         ('{rc}','{rr}','miso','MISO','iso_miso_est','usd','iso_power_mwh','iso_power_mw','iso_nerc_2026',60,5,NULL,'hourly_integrated_rt_lmp','energy_congestion_loss',1,'congestion_component',false,'pro_rata_daily','pra',0.01),
         ('{rc}','{rr}','caiso','CAISO','iso_pacific','usd','iso_power_mwh','iso_power_mw','iso_nerc_2026',60,5,15,'hourly_mean_15m_fmm_lmp','energy_congestion_loss',1,'congestion_component',false,'bpm_invoice','resource_adequacy',0.01),
         ('{rc}','{rr}','nyiso','NYISO','iso_eastern','usd','iso_power_mwh','iso_power_mw','iso_nerc_2026',60,5,NULL,'hourly_integrated_rt_lmp','energy_congestion_loss',-1,'congestion_component',false,'upfront_or_multi_year','icap',0.01),
         ('{rc}','{rr}','isone','ISO-NE','iso_eastern','usd','iso_power_mwh','iso_power_mw','iso_nerc_2026',60,5,NULL,'hourly_integrated_rt_lmp','energy_congestion_loss',1,'congestion_component',false,'pro_rata_monthly','fcm',0.01),
         ('{rc}','{rr}','spp','SPP','iso_central','usd','iso_power_mwh','iso_power_mw','iso_nerc_2026',60,5,NULL,'hourly_integrated_rt_lmp','energy_congestion_loss',1,'congestion_component',false,'upfront_seasonal','bilateral_seasonal_ra',0.01);""",
        f"UPDATE ref_data.revisions SET state='sealed' WHERE catalog_id='{rc}' AND id='{rr}';",
        f"INSERT INTO market_data.revisions VALUES('{cat}','{iso_mkt_rev}','{rc}','{rr}','draft',0);",
        f"INSERT INTO market_data.revision_periods VALUES('{cat}','{iso_mkt_rev}','2020-01-01','2028-01-01');",
    ]

    for curve_code, curve_name, _price in ISO_FTR_CURVES:
        cid = str(uuid4())
        sid = str(uuid4())
        contracts_by_curve[curve_code] = cid
        series_by_curve[curve_code] = sid
        market_sql_parts.extend(
            [
                f"INSERT INTO market_data.contracts VALUES('{cat}','{iso_mkt_rev}','{cid}','{rc}','{rr}','forward','2026-07-01','2026-08-01','2026-08-01 00:00:00+00',NULL);",
                f"INSERT INTO market_data.curves VALUES('{cat}','{iso_mkt_rev}','{curve_code}','{rc}','{rr}','iso_power','test_hub_a','iso_cong_quote','iso_uniform','iso_cong_target','direct','iso_feed','trader_mark','{curve_name}');",
                f"INSERT INTO market_data.series VALUES('{cat}','{iso_mkt_rev}','{sid}','{curve_code}_202607','{rc}','{rr}','{cid}','iso_cong_quote',NULL);",
                f"INSERT INTO market_data.curve_members VALUES('{cat}','{iso_mkt_rev}','{curve_code}','{cid}',0);",
            ]
        )

    market_sql_parts.append(
        f"UPDATE market_data.revisions SET state='sealed' WHERE catalog_id='{cat}' AND id='{iso_mkt_rev}';"
    )

    frames: list[dict[str, Any]] = []
    for frame in main_frames:
        pins: list[str] = []
        at_ts = frame["at"]
        for curve_code, _curve_name, price_str in ISO_FTR_CURVES:
            oid = str(uuid4())
            pins.append(oid)
            sid = series_by_curve[curve_code]
            market_sql_parts.append(
                f"INSERT INTO market_data.observations("
                f"catalog_id,id,definition_revision_id,series_id,reference_catalog_id,reference_revision_id,"
                f"source_code,source_event_id,source_revision_id,role,publication_state,observed_at,received_at,value) "
                f"VALUES('{cat}','{oid}','{iso_mkt_rev}','{sid}','{rc}','{rr}','iso_feed','{oid}','1',"
                f"'trader_mark','final','{at_ts}',clock_timestamp(),{price_str});"
            )
        frames.append(
            {
                "at": at_ts,
                "frozenObservationIds": [],
                "observationIds": pins,
                "curveContracts": {
                    code: [contracts_by_curve[code]] for code, _, _ in ISO_FTR_CURVES
                },
            }
        )

    market_sql_parts.append("COMMIT;")
    assert load_market(query, "\n".join(market_sql_parts), "", manifest) == ""

    manifest.setdefault("inputMarkets", []).append(
        {"revisionId": iso_mkt_rev, "frames": frames}
    )
    info = {
        "referenceCatalogId": rc,
        "referenceRevisionId": rr,
        "definitionRevisionId": iso_mkt_rev,
        "contracts": contracts_by_curve,
    }
    manifest["isoFtrFixture"] = info
    return info


def run_checks(
    url: str,
    query: Callable[[str], str],
    manifest: dict[str, Any],
    run_worker: Callable[[], None] | None = None,
) -> None:
    """Run live PostgreSQL 19 + HTTP + Blotter + Position Directory + RiskEngine + Worker E2E checks for Slice 2."""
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

    # Seed published TOU products in the ISO reference revision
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

    # 1. Bind TOU classes, network models, pricing nodes, and cleared ERCOT auction (Slice 1 foundation)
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
            "modelCode": "PJM_2026_M07",
            "effectiveFrom": "2026-06-01",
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
            "modelCode": "ERCOT_2026_M07",
            "effectiveFrom": "2026-06-01",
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
            "modelCode": "NYISO_2026_M07",
            "effectiveFrom": "2026-06-01",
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
                    "activeFrom": "2026-06-01",
                },
                {
                    "nodeCode": "NODE_B",
                    "externalNodeId": "50002",
                    "displayName": "PJM Node B",
                    "nodeKind": "hub",
                    "activeFrom": "2026-06-01",
                },
                {
                    "nodeCode": "NODE_C",
                    "externalNodeId": "50003",
                    "displayName": "PJM Node C",
                    "nodeKind": "hub",
                    "activeFrom": "2026-06-01",
                },
                {
                    "nodeCode": "NODE_D",
                    "externalNodeId": "50004",
                    "displayName": "PJM Node D",
                    "nodeKind": "hub",
                    "activeFrom": "2026-06-01",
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
                    "activeFrom": "2026-06-01",
                },
                {
                    "nodeCode": "HB_HOUSTON",
                    "externalNodeId": "HB_HOUSTON",
                    "displayName": "ERCOT Houston Hub",
                    "nodeKind": "trading_hub",
                    "settlementPointType": "HU",
                    "activeFrom": "2026-06-01",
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
                    "activeFrom": "2026-06-01",
                },
                {
                    "nodeCode": "NY_HUDV",
                    "externalNodeId": "70002",
                    "displayName": "NYISO Hudson Valley",
                    "nodeKind": "zone",
                    "activeFrom": "2026-06-01",
                },
            ],
        },
    )

    # Cleared ERCOT auction (clearingKnownAtUtc before Dec 18 2020 snapshot!)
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

    cat0 = trader.call(
        f"iso/ftr/catalog?referenceCatalogId={ref_cat}&referenceRevisionId={ref_rev}"
    )
    assert cat0["definitionRevisionId"] == def_rev, (
        f"Expected ISO definitionRevisionId {def_rev}, got {cat0['definitionRevisionId']}"
    )
    returned_curves = {c["curveCode"] for c in cat0["curves"]}
    assert {
        "pjm_node_a_cong",
        "pjm_node_c_cong",
        "nyiso_hudv_cong",
        "pjm_ac_spread",
    }.issubset(returned_curves), f"Missing ISO curves in catalog: {returned_curves}"

    nodes_by_code = {
        (n["isoMarketCode"], n["nodeCode"]): n["id"] for n in cat0["nodes"]
    }
    node_a = nodes_by_code[("pjm", "NODE_A")]
    node_b = nodes_by_code[("pjm", "NODE_B")]
    node_c = nodes_by_code[("pjm", "NODE_C")]
    node_d = nodes_by_code[("pjm", "NODE_D")]
    hb_west = nodes_by_code[("ercot", "HB_WEST")]
    hb_houston = nodes_by_code[("ercot", "HB_HOUSTON")]
    ny_west = nodes_by_code[("nyiso", "NY_WEST")]
    ny_hudv = nodes_by_code[("nyiso", "NY_HUDV")]

    # Upload ERCOT nodal auction clearing marks (HB_WEST=1.00, HB_HOUSTON=4.25 per MW-hour)
    ercot_marks_doc = "HB_WEST=1.00;HB_HOUSTON=4.25"
    editor.call(
        "iso/auctions/clearing-prices/import",
        {
            "requestId": str(uuid4()),
            "auctionId": ercot_auction["id"],
            "provenanceKind": "SyntheticFixture",
            "documentSha256": _sha256_hex(ercot_marks_doc),
            "rows": [
                {
                    "touClassCode": "on_peak_5x16",
                    "rightType": "obligation",
                    "nodeId": hb_west,
                    "clearingPrice": "1.00",
                    "priceUnitBasis": "per_mw_hour",
                    "currencyCode": "usd",
                },
                {
                    "touClassCode": "on_peak_5x16",
                    "rightType": "obligation",
                    "nodeId": hb_houston,
                    "clearingPrice": "4.25",
                    "priceUnitBasis": "per_mw_hour",
                    "currencyCode": "usd",
                },
            ],
        },
    )

    books = cat0["books"]
    assert len(books) >= 2, f"Expected at least 2 trading books, found {len(books)}"
    book1_id: str = books[0]["id"]
    book2_id: str = books[1]["id"]
    le = cat0["legalEntities"][0]
    cp = cat0["counterparties"][0]

    # 2. ISO participant accounts, account-book mappings, D238 idempotency, RBAC & closed query params
    acct_req_id = str(uuid4())
    pjm_acct_payload = {
        "requestId": acct_req_id,
        "isoReferenceCatalogId": ref_cat,
        "isoReferenceRevisionId": ref_rev,
        "isoMarketCode": "pjm",
        "legalEntityId": le["id"],
        "legalEntityRevision": le["revision"],
        "externalAccountId": "PJM-ACCT-01",
        "displayName": "Synthetic PJM Participant",
        "accountRole": "ftr_participant",
        "effectiveFrom": "2020-01-01",
    }
    pjm_acct = editor.call("iso/ftr/accounts/save", pjm_acct_payload)
    pjm_acct_replay = editor.call("iso/ftr/accounts/save", pjm_acct_payload)
    assert pjm_acct_replay["accountId"] == pjm_acct["accountId"]
    assert pjm_acct_replay.get("replayed") is True
    editor.call(
        "iso/ftr/accounts/save",
        {**pjm_acct_payload, "displayName": "Mutated Name"},
        expected=409,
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
            "externalAccountId": "ERCOT-ACCT-01",
            "displayName": "Synthetic ERCOT CRR Account",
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
            "externalAccountId": "NYISO-ACCT-01",
            "displayName": "Synthetic NYISO TCC Account",
            "accountRole": "ftr_participant",
            "effectiveFrom": "2020-01-01",
        },
    )

    # RBAC & closed query parameter refusals
    viewer.call("iso/ftr/catalog", expected=403)
    viewer.call(
        "iso/ftr/accounts/save",
        {**pjm_acct_payload, "requestId": str(uuid4())},
        expected=403,
    )
    editor_cat = editor.call(
        f"iso/ftr/catalog?referenceCatalogId={ref_cat}&referenceRevisionId={ref_rev}"
    )
    editor_caps = editor_cat["capabilities"]
    assert editor_caps["canReadTrades"] is False, editor_caps
    assert editor_caps["canStageAwards"] is True, editor_caps
    assert editor_caps["canRecordFundingFactors"] is True, editor_caps
    assert editor_caps["canBookAwards"] is False, editor_caps
    assert editor_cat["books"] == [] and editor_cat["legalEntities"] == [], editor_cat
    assert editor_cat["primaryEntitlementTrades"] == [], editor_cat
    assert len(editor_cat["accounts"]) >= 3 and all(
        a["legalEntityName"] is None and a["legalEntityId"] is None
        for a in editor_cat["accounts"]
    ), editor_cat["accounts"]

    editor.call(
        "iso/ftr/account-mappings/save",
        {
            "requestId": str(uuid4()),
            "isoAccountId": ercot_acct["accountId"],
            "bookId": book1_id,
            "counterpartyId": cp["id"],
            "counterpartyRevision": cp["revision"],
        },
        expected=403,
    )
    trader.call("iso/ftr/catalog?bogus=1", expected=422)
    trader.call("iso/ftr/awards?bogus=1", expected=422)
    trader.call("iso/ftr/funding?bogus=1", expected=422)

    ercot_mapping = trader.call(
        "iso/ftr/account-mappings/save",
        {
            "requestId": str(uuid4()),
            "isoAccountId": ercot_acct["accountId"],
            "bookId": book1_id,
            "counterpartyId": cp["id"],
            "counterpartyRevision": cp["revision"],
        },
    )
    pjm_mapping = trader.call(
        "iso/ftr/account-mappings/save",
        {
            "requestId": str(uuid4()),
            "isoAccountId": pjm_acct["accountId"],
            "bookId": book1_id,
            "counterpartyId": cp["id"],
            "counterpartyRevision": cp["revision"],
        },
    )
    assert ercot_mapping["created"] is True and pjm_mapping["created"] is True
    print(
        "PASS ISO FTR setup: accounts, editor ReadMarketData isolation, BookTrade-gated mappings, D238 replay/409, RBAC 403, and closed query params 422",
        flush=True,
    )

    def _pjm_period(src_curve: str, sink_curve: str) -> list[dict[str, Any]]:
        return [
            {
                "deliveryFrom": "2026-07-01",
                "deliveryTo": "2026-08-01",
                "paymentAtUtc": "2026-08-05T16:00:00Z",
                "sourceCurveCode": src_curve,
                "sourceContractId": contracts[src_curve],
                "sinkCurveCode": sink_curve,
                "sinkContractId": contracts[sink_curve],
            }
        ]

    # 3. D516 cross-book instrument deduplication (PJM NODE_A -> NODE_C: 25 MW Book 1 & 15 MW Book 2)
    # July 2026 5x16 on-peak = 22 non-holiday weekdays * 16 hours = 352 hours
    expected_hours = 352
    t1_req = {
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
        "valuationPolicy": "nodal_congestion_curve_v1",
        "actualRuleVersion": "pjm_da_normal_release_replay_v1",
        "billingSchedulePolicy": "pro_rata_monthly_installment_v1",
        "paymentLagDays": 10,
        "priceUnitBasis": "per_mw_hour",
        "acquisitionPrice": "2.00",
        "mwQuantity": "25",
        "acquisitionKind": "primary_auction",
        "tradeDate": "2020-12-18",
        "legalEntityId": le["id"],
        "legalEntityRevision": le["revision"],
        "counterpartyId": cp["id"],
        "counterpartyRevision": cp["revision"],
        "periods": _pjm_period("pjm_node_a_cong", "pjm_node_c_cong"),
        "memo": "Synthetic PJM A->C Book 1",
    }
    t1 = trader.call("iso/ftr/book", t1_req)
    t1_replay = trader.call("iso/ftr/book", t1_req)
    assert t1_replay["tradeId"] == t1["tradeId"] and t1_replay.get("replayed") is True
    trader.call("iso/ftr/book", {**t1_req, "mwQuantity": "30"}, expected=409)

    t2 = trader.call(
        "iso/ftr/book",
        {
            **t1_req,
            "requestId": str(uuid4()),
            "bookId": book2_id,
            "mwQuantity": "15",
            "memo": "Synthetic PJM A->C Book 2",
        },
    )
    assert t1["instrumentId"] == t2["instrumentId"], (
        "D516 violation: identical PJM A->C terms across books must share one Instrument"
    )
    assert t1["instrumentReused"] is False and t2["instrumentReused"] is True
    assert t1["bindingId"] != t2["bindingId"]

    # Detail without snapshotId must omit valuation (no silent snapshot substitution!)
    t1_no_snap = trader.call(f"iso/ftr/trades/{t1['tradeId']}")
    assert t1_no_snap.get("valuation") is None
    assert t1_no_snap["instrument"]["tou_class_display_name"] == "PJM 5x16 On-Peak", (
        t1_no_snap["instrument"]
    )

    # Trader catalog exposes booked primary trades by human TR-reference for secondary passthrough pinning
    trader_cat_after = trader.call(
        f"iso/ftr/catalog?referenceCatalogId={ref_cat}&referenceRevisionId={ref_rev}"
    )
    prim_refs = {
        p["tradeId"]: p["tradeReference"]
        for p in trader_cat_after["primaryEntitlementTrades"]
    }
    assert t1["tradeId"] in prim_refs and prim_refs[t1["tradeId"]].startswith("TR-"), (
        prim_refs
    )

    # Detail with snapshotId reconciles to exact independent math
    # Target = (6.00 - 2.50) * 352 * 25 = 30800; Acq = 2.00 * 352 * 25 = 17600; Net = 13200
    t1_detail = trader.call(f"iso/ftr/trades/{t1['tradeId']}?snapshotId={snap_id}")
    v1 = t1_detail["valuation"]
    assert v1 is not None, f"Expected valuation, got: {t1_detail}"
    assert _exact(v1["targetAllocationPv"]) == Fraction(30800), v1
    assert _exact(v1["acquisitionCostPv"]) == Fraction(17600), v1
    assert _exact(v1["netPresentValue"]) == Fraction(13200), v1
    assert v1["totalHours"] == expected_hours
    assert v1["settledHours"] == 0 and v1["unsettledHours"] == expected_hours

    # Position Directory + Blotter cross-book scaling check (15/25)
    ws_ctx = {
        "snapshotId": snap_id,
        "convention": "trading_workspace_v1",
        "knowledgeMode": "current",
    }
    pos_dir = trader.call(
        "trading/positions",
        {
            "context": ws_ctx,
            "bookIds": [book1_id, book2_id],
            "portfolioIds": [],
            "offset": 0,
            "limit": 64,
        },
    )
    dir_ftr = {
        p["tradeId"]: p
        for p in pos_dir["positions"]
        if p["instrumentType"] == "iso_ftr_obligation"
    }
    assert t1["tradeId"] in dir_ftr and t2["tradeId"] in dir_ftr

    ws_resp = trader.call(
        "trading/workspace",
        {
            "context": ws_ctx,
            "view": TRADES_VIEW,
            "summaries": [],
            "bookingCatalog": "directory",
        },
    )
    blotter_ftr = {
        h["tradeId"]: h
        for h in ws_resp["blotter"]["holdings"]
        if h["instrumentType"] == "iso_ftr_obligation"
    }
    assert _exact(blotter_ftr[t1["tradeId"]]["presentValue"]) == Fraction(13200)
    assert _exact(blotter_ftr[t2["tradeId"]]["presentValue"]) == Fraction(7920)
    assert _exact(blotter_ftr[t2["tradeId"]]["presentValue"]) / _exact(
        blotter_ftr[t1["tradeId"]]["presentValue"]
    ) == Fraction(15, 25)
    print(
        "PASS ISO FTR D516 cross-book reuse: shared Instrument, distinct bindings, Blotter & Position Directory exact 15/25 scaling",
        flush=True,
    )

    # 4. 3-path shared node (A->C, B->C, C->D) + generic RiskEngine nodal Delta & async worker parity
    # B->C: 20 MW, acq 1.50 -> Target (6.00-1.25)*352*20 = 33440, Acq 10560, Net 22880
    # C->D: 10 MW, acq 1.00 -> Target (8.50-6.00)*352*10 = 8800, Acq 3520, Net 5280
    t3_bc = trader.call(
        "iso/ftr/book",
        {
            **t1_req,
            "requestId": str(uuid4()),
            "sourceNodeId": node_b,
            "sinkNodeId": node_c,
            "acquisitionPrice": "1.50",
            "mwQuantity": "20",
            "periods": _pjm_period("pjm_node_b_cong", "pjm_node_c_cong"),
            "memo": "Synthetic PJM B->C Book 1",
        },
    )
    t4_cd = trader.call(
        "iso/ftr/book",
        {
            **t1_req,
            "requestId": str(uuid4()),
            "sourceNodeId": node_c,
            "sinkNodeId": node_d,
            "acquisitionPrice": "1.00",
            "mwQuantity": "10",
            "periods": _pjm_period("pjm_node_c_cong", "pjm_node_d_cong"),
            "memo": "Synthetic PJM C->D Book 1",
        },
    )

    # Verify all 3 instruments share ONE exact Node C side_id in trading.iso_ftr_memberships!
    node_c_side_rows = query(
        f"SELECT count(DISTINCT m.side_id) || ',' || count(*) "
        f"FROM trading.iso_ftr_memberships m "
        f"JOIN trading.iso_ftr_sides s ON (s.catalog_id, s.id) = (m.catalog_id, m.side_id) "
        f"WHERE m.catalog_id = '{catalog_id}' "
        f"AND m.instrument_id IN ('{t1['instrumentId']}','{t3_bc['instrumentId']}','{t4_cd['instrumentId']}') "
        f"AND s.side_kind = 'node_congestion' AND s.terms->>'nodeId' = '{node_c}';"
    ).strip()
    assert node_c_side_rows == "1,3", (
        f"Expected 1 distinct shared Node C side across 3 paths (A->C, B->C, C->D), got {node_c_side_rows}"
    )

    # Generic RiskEngine nodal Delta on pjm_node_c_cong
    blotter_read = risk_client.call(
        "trading/blotter",
        {
            "context": {
                "snapshotId": snap_id,
                "convention": "trading_workspace_v1",
                "knowledgeMode": "current",
            },
            "view": TRADES_VIEW,
        },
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
        (
            f["factor"]
            for f in risk_cat["factors"]
            if f["curves"] == ["pjm_node_c_cong"] and f["deliveryFrom"] == "2026-07-01"
        ),
        None,
    )
    assert node_c_factor is not None, (
        f"pjm_node_c_cong missing from portfolio/risk/catalog: {risk_cat['factors']}"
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
    ftr_factor_rows = [
        r
        for r in risk_rep["factors"][0]["positions"]
        if r["tradeId"]
        in {t1["tradeId"], t2["tradeId"], t3_bc["tradeId"], t4_cd["tradeId"]}
    ]
    by_trade_risk = {r["tradeId"]: r["values"] for r in ftr_factor_rows}
    # Expected per-trade deltas on pjm_node_c_cong:
    # A->C (25 MW): +25*352 = +8800; A->C Book2 (15 MW): +5280; B->C (20 MW): +7040; C->D (10 MW): -3520
    assert _exact(by_trade_risk[t1["tradeId"]]["delta"]) == Fraction(8800), (
        by_trade_risk[t1["tradeId"]]
    )
    assert _exact(by_trade_risk[t2["tradeId"]]["delta"]) == Fraction(5280), (
        by_trade_risk[t2["tradeId"]]
    )
    assert _exact(by_trade_risk[t3_bc["tradeId"]]["delta"]) == Fraction(7040), (
        by_trade_risk[t3_bc["tradeId"]]
    )
    assert _exact(by_trade_risk[t4_cd["tradeId"]]["delta"]) == Fraction(-3520), (
        by_trade_risk[t4_cd["tradeId"]]
    )
    assert all(_exact(v["gamma"]) == 0 for v in by_trade_risk.values())
    book1_node_c_delta = sum(
        _exact(by_trade_risk[tid]["delta"])
        for tid in (t1["tradeId"], t3_bc["tradeId"], t4_cd["tradeId"])
    )
    assert book1_node_c_delta == Fraction(12320), (
        f"Expected Book 1 net Node C delta 12320, got {book1_node_c_delta}"
    )

    # Durable async risk worker parity check (proves openetrm_risk_worker reads FTR positions + node evidence cleanly!)
    if run_worker is not None:
        job = risk_client.call(
            "portfolio/risk/jobs",
            {"requestId": str(uuid4()), "request": risk_req},
        )
        run_worker()
        completed = risk_client.call(f"portfolio/risk/jobs/{job['id']}")
        assert completed["state"] == "completed", completed
        worker_rows = {
            r["tradeId"]: r["values"]
            for r in completed["result"]["factors"][0]["positions"]
            if r["tradeId"] in by_trade_risk
        }
        assert worker_rows == by_trade_risk, (
            f"Worker risk mismatch: {worker_rows} != {by_trade_risk}"
        )
    print(
        "PASS ISO FTR 3-path shared Node C Side + generic RiskEngine nodal Delta (+12320 Book 1 / +5280 Book 2, Gamma=0) & async worker parity",
        flush=True,
    )

    # 5. ERCOT upfront auction invoice (mark_to_auction_nodal_v1) + full upfront payment -> Acq PV drops to 0
    ercot_trade = trader.call(
        "iso/ftr/book",
        {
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
            "valuationPolicy": "mark_to_auction_nodal_v1",
            "actualRuleVersion": "interval_actual_due_v1",
            "billingSchedulePolicy": "upfront_auction_invoice_v1",
            "paymentLagDays": 10,
            "priceUnitBasis": "per_mw_hour",
            "acquisitionPrice": "2.50",
            "mwQuantity": "10",
            "acquisitionKind": "primary_auction",
            "auctionId": ercot_auction["id"],
            "tradeDate": "2020-12-18",
            "legalEntityId": le["id"],
            "legalEntityRevision": le["revision"],
            "counterpartyId": cp["id"],
            "counterpartyRevision": cp["revision"],
            "upfrontPaymentAtUtc": "2020-12-20T16:00:00Z",
            "memo": "Synthetic ERCOT CRR upfront MTA",
        },
    )
    # Target = (4.25 - 1.00) * 352 * 10 = 11440; Acq = 2.50 * 352 * 10 = 8800; Net = 2640
    ercot_unpaid = trader.call(
        f"iso/ftr/trades/{ercot_trade['tradeId']}?snapshotId={snap_id}"
    )
    assert _exact(ercot_unpaid["valuation"]["targetAllocationPv"]) == Fraction(11440), (
        ercot_unpaid["valuation"]
    )
    assert _exact(ercot_unpaid["valuation"]["acquisitionCostPv"]) == Fraction(8800), (
        ercot_unpaid["valuation"]
    )
    assert _exact(ercot_unpaid["valuation"]["netPresentValue"]) == Fraction(2640), (
        ercot_unpaid["valuation"]
    )

    pay_req = {
        "requestId": str(uuid4()),
        "tradeId": ercot_trade["tradeId"],
        "bindingId": ercot_trade["bindingId"],
        "installmentOrdinal": 0,
        "paymentReference": "ERCOT-INV-202607-01",
        "determinedAtUtc": "2020-12-18T12:00:00Z",
        "paidAtUtc": "2020-12-18T14:00:00Z",
        "amount": "-8800",
        "currencyCode": "usd",
    }
    # Atomic SQL payment conservation, sign direction, and installment ordinal bounds
    bad_ord = trader.call(
        "iso/ftr/payments/record",
        {**pay_req, "requestId": str(uuid4()), "installmentOrdinal": 1},
        expected=422,
    )
    assert bad_ord["code"] == "iso_ftr_payment_ordinal", bad_ord
    bad_sign = trader.call(
        "iso/ftr/payments/record",
        {**pay_req, "requestId": str(uuid4()), "amount": "100"},
        expected=422,
    )
    assert bad_sign["code"] == "iso_ftr_payment_direction", bad_sign
    bad_over = trader.call(
        "iso/ftr/payments/record",
        {**pay_req, "requestId": str(uuid4()), "amount": "-8801"},
        expected=422,
    )
    assert bad_over["code"] == "iso_ftr_payment_conservation", bad_over

    pay_res = trader.call("iso/ftr/payments/record", pay_req)
    pay_replay = trader.call("iso/ftr/payments/record", pay_req)
    assert (
        pay_replay["paymentId"] == pay_res["paymentId"]
        and pay_replay.get("replayed") is True
    )
    trader.call("iso/ftr/payments/record", {**pay_req, "amount": "-8700"}, expected=409)
    # Cumulative overpayment after -8800 already recorded must also refuse
    bad_cum_over = trader.call(
        "iso/ftr/payments/record",
        {
            **pay_req,
            "requestId": str(uuid4()),
            "paymentReference": "ERCOT-INV-202607-EXTRA",
            "amount": "-1",
        },
        expected=422,
    )
    assert bad_cum_over["code"] == "iso_ftr_payment_conservation", bad_cum_over

    ercot_paid = trader.call(
        f"iso/ftr/trades/{ercot_trade['tradeId']}?snapshotId={snap_id}"
    )
    assert ercot_paid["valuation"] is not None, ercot_paid
    assert _exact(ercot_paid["valuation"]["acquisitionCostPv"]) == Fraction(0), (
        ercot_paid["valuation"]
    )
    assert _exact(ercot_paid["valuation"]["netPresentValue"]) == Fraction(11440), (
        ercot_paid["valuation"]
    )
    assert len(ercot_paid["payments"]) == 1
    assert ercot_paid["payments"][0].get("amountFormatted"), ercot_paid["payments"][0]
    print(
        "PASS ISO FTR ERCOT MTA upfront invoice: payment conservation/direction/ordinal 422s, unpaid 2640 -> paid -8800 -> Acq PV 0 and Net PV 11440",
        flush=True,
    )

    # 6. NYISO -1 congestion sign convention (valuation & generic RiskEngine inverted Delta)
    nyiso_trade = trader.call(
        "iso/ftr/book",
        {
            "requestId": str(uuid4()),
            "bookId": book1_id,
            "definitionRevisionId": def_rev,
            "isoReferenceCatalogId": ref_cat,
            "isoReferenceRevisionId": ref_rev,
            "isoMarketCode": "nyiso",
            "isoAccountId": nyiso_acct["accountId"],
            "sourceNodeId": ny_west,
            "sinkNodeId": ny_hudv,
            "touClassId": nyiso_tou["id"],
            "deliveryFrom": "2026-07-01",
            "deliveryTo": "2026-08-01",
            "valuationPolicy": "nodal_congestion_curve_v1",
            "actualRuleVersion": "interval_actual_due_v1",
            "billingSchedulePolicy": "upfront_auction_invoice_v1",
            "priceUnitBasis": "per_mw_hour",
            "acquisitionPrice": "1.00",
            "mwQuantity": "10",
            "acquisitionKind": "primary_auction",
            "tradeDate": "2020-12-18",
            "legalEntityId": le["id"],
            "legalEntityRevision": le["revision"],
            "counterpartyId": cp["id"],
            "counterpartyRevision": cp["revision"],
            "upfrontPaymentAtUtc": "2020-12-20T16:00:00Z",
            "periods": _pjm_period("nyiso_west_cong", "nyiso_hudv_cong"),
            "memo": "Synthetic NYISO TCC -1 sign",
        },
    )
    # NYISO payoff = (-1) * (1.50 - 4.00) * 352 * 10 = +8800; Acq = 3520; Net = 5280
    ny_detail = trader.call(
        f"iso/ftr/trades/{nyiso_trade['tradeId']}?snapshotId={snap_id}"
    )
    assert _exact(ny_detail["valuation"]["targetAllocationPv"]) == Fraction(8800), (
        ny_detail["valuation"]
    )
    assert _exact(ny_detail["valuation"]["acquisitionCostPv"]) == Fraction(3520), (
        ny_detail["valuation"]
    )
    assert _exact(ny_detail["valuation"]["netPresentValue"]) == Fraction(5280), (
        ny_detail["valuation"]
    )

    blotter_ny = risk_client.call(
        "trading/blotter",
        {
            "context": {
                "snapshotId": snap_id,
                "convention": "trading_workspace_v1",
                "knowledgeMode": "current",
            },
            "view": TRADES_VIEW,
        },
    )
    ny_ctx = {
        "snapshotId": snap_id,
        "convention": "trading_workspace_v1",
        "knowledgeMode": "retained",
        "contextId": blotter_ny["context"]["contextId"],
    }
    ny_cat = risk_client.call(
        "portfolio/risk/catalog",
        {"context": ny_ctx, "bookIds": [book1_id], "portfolioIds": []},
    )
    hudv_factor = next(
        f["factor"]
        for f in ny_cat["factors"]
        if f["curves"] == ["nyiso_hudv_cong"] and f["deliveryFrom"] == "2026-07-01"
    )
    ny_risk = risk_client.call(
        "portfolio/risk",
        {
            "context": ny_ctx,
            "bookIds": [book1_id],
            "portfolioIds": [],
            "detail": "holdings",
            "stress": [],
            "convention": ny_cat["convention"],
            "numericalPolicy": ny_cat["numericalPolicy"],
            "pricingPolicy": ny_cat["pricingPolicy"],
            "bumps": [
                {
                    "factor": hudv_factor,
                    "size": "0.5",
                    "convention": ny_cat["bumpConvention"],
                }
            ],
        },
    )
    ny_pos_risk = next(
        r["values"]
        for r in ny_risk["factors"][0]["positions"]
        if r["tradeId"] == nyiso_trade["tradeId"]
    )
    assert _exact(ny_pos_risk["delta"]) == Fraction(-3520), (
        f"Expected NYISO -1 inverted sink delta -3520, got {ny_pos_risk}"
    )
    print(
        "PASS ISO FTR NYISO -1 congestion sign: Target +8800, Net +5280, inverted generic RiskEngine sink Delta -3520",
        flush=True,
    )

    # 7. Validation refusals (zero silent defaults + domain invariants) + ARR zero-cost path-spread + secondary sold entitlement
    refusal_missing_rule = trader.call(
        "iso/ftr/book",
        {**t1_req, "requestId": str(uuid4()), "actualRuleVersion": None},
        expected=422,
    )
    assert refusal_missing_rule["code"] == "iso_ftr_actual_rule", refusal_missing_rule

    refusal_missing_lag = trader.call(
        "iso/ftr/book",
        {**t1_req, "requestId": str(uuid4()), "paymentLagDays": None},
        expected=422,
    )
    assert refusal_missing_lag["code"] == "iso_ftr_acquisition", refusal_missing_lag

    refusal_missing_upfront = trader.call(
        "iso/ftr/book",
        {
            **t1_req,
            "requestId": str(uuid4()),
            "billingSchedulePolicy": "upfront_auction_invoice_v1",
            "upfrontPaymentAtUtc": None,
        },
        expected=422,
    )
    assert refusal_missing_upfront["code"] == "iso_ftr_acquisition", (
        refusal_missing_upfront
    )

    refusal_sec_bill_on_primary = trader.call(
        "iso/ftr/book",
        {
            **t1_req,
            "requestId": str(uuid4()),
            "billingSchedulePolicy": "secondary_bilateral_v1",
            "upfrontPaymentAtUtc": "2020-12-20T16:00:00Z",
        },
        expected=422,
    )
    assert refusal_sec_bill_on_primary["code"] == "iso_ftr_billing_schedule", (
        refusal_sec_bill_on_primary
    )

    refusal_neg_primary = trader.call(
        "iso/ftr/book",
        {**t1_req, "requestId": str(uuid4()), "mwQuantity": "-5"},
        expected=422,
    )
    assert refusal_neg_primary["code"] == "iso_ftr_primary_quantity", (
        refusal_neg_primary
    )

    refusal_arr_cost = trader.call(
        "iso/ftr/book",
        {
            **t1_req,
            "requestId": str(uuid4()),
            "acquisitionKind": "arr_self_schedule_zero_cost",
            "acquisitionPrice": "1.25",
        },
        expected=422,
    )
    assert refusal_arr_cost["code"] == "iso_ftr_arr_cost", refusal_arr_cost

    refusal_sec_basis = trader.call(
        "iso/ftr/book",
        {
            **t1_req,
            "requestId": str(uuid4()),
            "acquisitionKind": "secondary_transfer",
            "billingSchedulePolicy": "secondary_bilateral_v1",
            "upfrontPaymentAtUtc": "2020-12-20T16:00:00Z",
            "mwQuantity": "-10",
            "entitlementSettlementBasis": None,
        },
        expected=422,
    )
    assert refusal_sec_basis["code"] == "iso_ftr_settlement_basis", refusal_sec_basis

    refusal_pass_pin = trader.call(
        "iso/ftr/book",
        {
            **t1_req,
            "requestId": str(uuid4()),
            "acquisitionKind": "secondary_transfer",
            "billingSchedulePolicy": "secondary_bilateral_v1",
            "upfrontPaymentAtUtc": "2020-12-20T16:00:00Z",
            "mwQuantity": "-10",
            "entitlementSettlementBasis": "iso_funded_passthrough_v1",
            "pinnedEntitlementTradeId": None,
        },
        expected=422,
    )
    assert refusal_pass_pin["code"] == "iso_ftr_passthrough_pin", refusal_pass_pin

    # Valid path-spread ARR self-schedule (zero cost, 5 MW -> 3.50 * 352 * 5 = 6160)
    arr_trade = trader.call(
        "iso/ftr/book",
        {
            **t1_req,
            "requestId": str(uuid4()),
            "valuationPolicy": "path_spread_curve_v1",
            "acquisitionKind": "arr_self_schedule_zero_cost",
            "acquisitionPrice": "0",
            "mwQuantity": "5",
            "periods": [
                {
                    "deliveryFrom": "2026-07-01",
                    "deliveryTo": "2026-08-01",
                    "paymentAtUtc": "2026-08-05T16:00:00Z",
                    "pathCurveCode": "pjm_ac_spread",
                    "pathContractId": contracts["pjm_ac_spread"],
                }
            ],
            "memo": "Synthetic PJM ARR zero-cost path spread",
        },
    )
    arr_detail = trader.call(
        f"iso/ftr/trades/{arr_trade['tradeId']}?snapshotId={snap_id}"
    )
    assert _exact(arr_detail["valuation"]["targetAllocationPv"]) == Fraction(6160)
    assert _exact(arr_detail["valuation"]["acquisitionCostPv"]) == Fraction(0)
    assert _exact(arr_detail["valuation"]["netPresentValue"]) == Fraction(6160)
    # Zero-cost ARR refuses any acquisition payment
    arr_pay_err = trader.call(
        "iso/ftr/payments/record",
        {
            "requestId": str(uuid4()),
            "tradeId": arr_trade["tradeId"],
            "bindingId": arr_trade["bindingId"],
            "installmentOrdinal": 0,
            "paymentReference": "ARR-BOGUS-PAY",
            "determinedAtUtc": "2020-12-18T12:00:00Z",
            "paidAtUtc": "2020-12-18T14:00:00Z",
            "amount": "-1",
            "currencyCode": "usd",
        },
        expected=422,
    )
    assert arr_pay_err["code"] == "iso_ftr_payment_conservation", arr_pay_err

    # Valid secondary sold entitlement (-10 MW, gross_target_allocation_v1)
    sec_trade = trader.call(
        "iso/ftr/book",
        {
            **t1_req,
            "requestId": str(uuid4()),
            "acquisitionKind": "secondary_transfer",
            "billingSchedulePolicy": "secondary_bilateral_v1",
            "upfrontPaymentAtUtc": "2020-12-20T16:00:00Z",
            "entitlementSettlementBasis": "gross_target_allocation_v1",
            "mwQuantity": "-10",
            "memo": "Synthetic secondary sold entitlement",
        },
    )
    assert sec_trade["tradeId"]
    print(
        "PASS ISO FTR validation refusals (422), ARR path-spread zero-cost (6160), and secondary sold entitlement (-10 MW)",
        flush=True,
    )

    # 8. Bulk CSV award staging (editor) + reviewed atomic booking (trader) + D238 zero-phantom-batch replay
    awards_csv = (
        "external_award_id,external_account_id,source_node_code,sink_node_code,"
        "tou_class_code,delivery_from,delivery_to,mw_quantity,clearing_price,"
        "price_unit_basis,billing_schedule_policy,valuation_policy,acquisition_kind,currency_code\n"
        "ERCOT-AWD-001,ERCOT-ACCT-01,HB_WEST,HB_HOUSTON,on_peak_5x16,2026-07-01,2026-08-01,"
        "12,2.10,per_mw_hour,upfront_auction_invoice_v1,mark_to_auction_nodal_v1,primary_auction,usd\n"
        "ERCOT-AWD-002,ERCOT-ACCT-01,HB_HOUSTON,HB_WEST,on_peak_5x16,2026-07-01,2026-08-01,"
        "8,0.50,per_mw_hour,upfront_auction_invoice_v1,mark_to_auction_nodal_v1,primary_auction,usd"
    )
    import_req = {
        "requestId": str(uuid4()),
        "isoMarketCode": "ercot",
        "auctionId": ercot_auction["id"],
        "networkModelId": ercot_model["id"],
        "provenanceKind": "SyntheticFixture",
        "format": "csv",
        "contentText": awards_csv,
        "documentSha256": _sha256_hex(awards_csv),
    }
    staged = editor.call("iso/ftr/awards/import", import_req)
    staged_replay = editor.call("iso/ftr/awards/import", import_req)
    assert (
        staged_replay["batchId"] == staged["batchId"]
        and staged_replay.get("replayed") is True
    )
    editor.call(
        "iso/ftr/awards/import",
        {**import_req, "provenanceKind": "OperatorRetainedFile"},
        expected=409,
    )
    batch_count = query(
        f"SELECT count(*) FROM trading.iso_ftr_award_intake_batches WHERE catalog_id='{catalog_id}';"
    ).strip()
    assert batch_count == "1", (
        f"Expected zero phantom batches on replay, got {batch_count}"
    )

    awards_list = trader.call(
        f"iso/ftr/awards?iso=ercot&auctionId={ercot_auction['id']}"
    )
    open_row_ids = [r["id"] for r in awards_list["rows"] if not r["bookedTradeId"]]
    assert len(open_row_ids) == 2, awards_list

    book_awards_req = {
        "requestId": str(uuid4()),
        "accountMappingId": ercot_mapping["mappingId"],
        "definitionRevisionId": def_rev,
        "tradeDate": "2020-12-18",
        "stagedRowIds": open_row_ids,
        "actualRuleVersion": "interval_actual_due_v1",
        "paymentLagDays": 10,
        "upfrontPaymentAtUtc": "2020-12-20T16:00:00Z",
        "memo": "Synthetic reviewed ERCOT award intake",
    }
    booked_awards = trader.call("iso/ftr/awards/book", book_awards_req)
    assert booked_awards["bookedCount"] == 2, booked_awards
    # Parent D238 receipt: exact retry replays first outcome; prefix/modified retry with same requestId conflicts (409)
    booked_replay = trader.call("iso/ftr/awards/book", book_awards_req)
    assert (
        booked_replay["bookedCount"] == 2
        and booked_replay.get("replayed") is True
        and booked_replay["bookings"] == booked_awards["bookings"]
    ), booked_replay
    trader.call(
        "iso/ftr/awards/book",
        {**book_awards_req, "stagedRowIds": [open_row_ids[0]]},
        expected=409,
    )
    rebook_err = trader.call(
        "iso/ftr/awards/book",
        {**book_awards_req, "requestId": str(uuid4())},
        expected=409,
    )
    assert rebook_err["code"] == "iso_ftr_award_already_booked", rebook_err
    print(
        "PASS ISO FTR bulk CSV award intake: D238 zero-phantom-batch replay, atomic reviewed booking (2 rows), parent receipt replay/409, re-book 409",
        flush=True,
    )

    # 9. Native participant-account + operating-hour netted funding computed strictly from certified DA hourly LMPs
    # Register DA hourly LMP sources for PJM Nodes A, B, C, D and ingest real synthetic DA LMPs at 2026-07-06T12:00:00Z (Mon HE 09 EPT, On-Peak 5x16):
    # Energy=30.00, Loss=1.00; Congestion: A=2.00, B=10.00, C=6.00, D=5.00
    # Active primary trades on PJM-ACCT-01:
    #   t1 (A->C, 25 MW): 25*(6-2) = +100
    #   t2 (A->C, 15 MW): 15*(6-2) = +60
    #   arr_trade (A->C, 5 MW): 5*(6-2) = +20
    #   t3_bc (B->C, 20 MW): 20*(6-10) = -80
    #   t4_cd (C->D, 10 MW): 10*(5-6) = -10
    #   (sec_trade is secondary_transfer -> excluded!)
    # GrossPositive = +180, GrossNegative = -90, NetTarget = +90
    # At 85/100: Funded = 76.5, Shortfall = -13.5; pro-rata attribution: t1=-7.5, t2=-4.5, arr=-1.5, t3_bc=0, t4_cd=0
    pjm_da_nodes = (
        (node_a, "33.00", "2.00"),
        (node_b, "41.00", "10.00"),
        (node_c, "37.00", "6.00"),
        (node_d, "36.00", "5.00"),
    )
    for nid, total_lmp, cong_comp in pjm_da_nodes:
        lmp_src = editor.call(
            "iso/lmp/sources/save",
            {
                "requestId": str(uuid4()),
                "nodeId": nid,
                "isoReferenceCatalogId": ref_cat,
                "isoReferenceRevisionId": ref_rev,
                "provider": "PJM",
                "dataset": "da_hrl_lmps",
                "market": "DA",
                "intervalMinutes": 60,
                "seriesRole": "da_hourly_lmp",
            },
        )
        lmp_csv = (
            "starts_at_utc,ends_at_utc,total_lmp,energy_component,congestion_component,loss_component,provider_revision\n"
            f"2026-07-06T12:00:00Z,2026-07-06T13:00:00Z,{total_lmp},30.00,{cong_comp},1.00,1\n"
        )
        imp = editor.call(
            "iso/lmp/import",
            {
                "requestId": str(uuid4()),
                "sourceId": lmp_src["id"],
                "provenanceKind": "SyntheticFixture",
                "fileFormat": "csv",
                "fileContent": lmp_csv,
            },
        )
        assert imp["insertedMeasures"] == 4, imp

    factor_req = {
        "requestId": str(uuid4()),
        "isoReferenceCatalogId": ref_cat,
        "isoReferenceRevisionId": ref_rev,
        "isoMarketCode": "pjm",
        "provenanceKind": "SyntheticFixture",
        "documentSha256": _sha256_hex("pjm-funding-2026-07-06-he13"),
        "factors": [
            {
                "hourStartUtc": "2026-07-06T12:00:00Z",
                "hourEndUtc": "2026-07-06T13:00:00Z",
                "fundingNumerator": 85,
                "fundingDenominator": 100,
                "revisionNumber": 1,
            }
        ],
    }
    factor_res = editor.call("iso/ftr/funding-factors/record", factor_req)
    factor_replay = editor.call("iso/ftr/funding-factors/record", factor_req)
    assert factor_replay.get("replayed") is True and factor_res["inserted"] == 1, (
        factor_res
    )
    editor.call(
        "iso/ftr/funding-factors/record",
        {**factor_req, "provenanceKind": "OperatorRetainedFile"},
        expected=409,
    )

    det_req = {
        "requestId": str(uuid4()),
        "isoAccountId": pjm_acct["accountId"],
        "hourStartUtc": "2026-07-06T12:00:00Z",
        "attributionPolicy": "pro_rata_positive_targets_v1",
    }
    det_res = trader.call("iso/ftr/funding/determine", det_req)
    assert _exact(det_res["grossPositiveTargets"]) == Fraction(180), det_res
    assert _exact(det_res["grossNegativeTargets"]) == Fraction(-90), det_res
    assert _exact(det_res["netTarget"]) == Fraction(90), det_res
    assert _exact(det_res["fundedAmount"]) == Fraction("76.5"), det_res
    assert _exact(det_res["fundingShortfall"]) == Fraction("-13.5"), det_res
    targets_by_trade = {t["tradeId"]: t for t in det_res["tradeTargets"]}
    assert set(targets_by_trade.keys()) == {
        t1["tradeId"],
        t2["tradeId"],
        t3_bc["tradeId"],
        t4_cd["tradeId"],
        arr_trade["tradeId"],
    }, targets_by_trade
    assert _exact(targets_by_trade[t1["tradeId"]]["attributedShortfall"]) == Fraction(
        "-7.5"
    )
    assert _exact(targets_by_trade[t2["tradeId"]]["attributedShortfall"]) == Fraction(
        "-4.5"
    )
    assert _exact(
        targets_by_trade[arr_trade["tradeId"]]["attributedShortfall"]
    ) == Fraction("-1.5")
    assert _exact(
        targets_by_trade[t3_bc["tradeId"]]["attributedShortfall"]
    ) == Fraction(0)
    assert _exact(
        targets_by_trade[t4_cd["tradeId"]]["attributedShortfall"]
    ) == Fraction(0)

    # D238 replay, conflict, and natural-key no-op (different requestId, identical inputs -> created=False, 1 row)
    det_replay = trader.call("iso/ftr/funding/determine", det_req)
    assert (
        det_replay["determinationId"] == det_res["determinationId"]
        and det_replay.get("replayed") is True
    ), det_replay
    trader.call(
        "iso/ftr/funding/determine",
        {**det_req, "attributionPolicy": None},
        expected=409,
    )
    det_noop = trader.call(
        "iso/ftr/funding/determine",
        {**det_req, "requestId": str(uuid4())},
    )
    assert (
        det_noop["determinationId"] == det_res["determinationId"]
        and det_noop["created"] is False
    ), det_noop

    # Capture a D375 historical cutoff BEFORE recording the excess allocation
    time.sleep(0.05)
    cutoff_before_excess = query(
        "SELECT to_char(clock_timestamp() AT TIME ZONE 'UTC','YYYY-MM-DD\"T\"HH24:MI:SS.US\"Z\"');"
    ).strip()
    time.sleep(0.05)

    excess_res = trader.call(
        "iso/ftr/excess-allocations/record",
        {
            "requestId": str(uuid4()),
            "isoAccountId": pjm_acct["accountId"],
            "periodFrom": "2026-07-01",
            "periodTo": "2026-08-01",
            "allocationKind": "monthly_excess_allocation",
            "amount": "2.50",
            "currencyCode": "usd",
            "revisionNumber": 1,
            "provenanceKind": "SyntheticFixture",
            "documentSha256": _sha256_hex("pjm-excess-2026-07"),
        },
    )
    assert excess_res["allocationId"], excess_res

    funding_view = trader.call(f"iso/ftr/funding?isoAccountId={pjm_acct['accountId']}")
    assert len(funding_view["summaries"]) == 1, funding_view
    summary = funding_view["summaries"][0]
    assert _exact(summary["totalNetTargets"]) == Fraction(90), summary
    assert _exact(summary["totalHourlyFunded"]) == Fraction("76.5"), summary
    assert _exact(summary["totalHourlyShortfalls"]) == Fraction("-13.5"), summary
    assert _exact(summary["totalPeriodExcessAllocations"]) == Fraction("2.5"), summary
    assert _exact(summary["netPeriodFundedCash"]) == Fraction(79), summary
    assert funding_view["accountHourDeterminations"][0]["isLatestRevision"] is True
    assert funding_view["excessAllocations"][0]["isLatestRevision"] is True
    print(
        "PASS ISO FTR participant-hour netted funding from real DA LMPs (+180/-90 @ 85/100 -> 76.5 funded, -13.5 shortfall) + D238 replay/no-op + separate +2.50 excess allocation (79.0 total)",
        flush=True,
    )

    # 10. Security, immutability & D375 temporal/effective-date visibility isolation (HTTP historical cutoff + effectiveOn + RLS + immutable_record)
    # Book a trade with effective tradeDate 2020-12-20 (after 2020-12-18) to prove GET /iso/ftr/trades/{id} enforces effective_at under historical contexts
    future_trade = trader.call(
        "iso/ftr/book",
        {
            **t1_req,
            "requestId": str(uuid4()),
            "tradeDate": "2020-12-20",
            "mwQuantity": "3",
            "memo": "Synthetic future tradeDate 2020-12-20",
        },
    )
    assert (
        trader.call(f"iso/ftr/trades/{future_trade['tradeId']}")["head"]["trade_id"]
        == future_trade["tradeId"]
    )
    time.sleep(0.05)
    cutoff_after_future = query(
        "SELECT to_char(clock_timestamp() AT TIME ZONE 'UTC','YYYY-MM-DD\"T\"HH24:MI:SS.US\"Z\"');"
    ).strip()
    time.sleep(0.05)

    for schema_name, table_name in OPERATIONAL_TABLES:
        vis = query(
            f"BEGIN; SET LOCAL ROLE openetrm_runtime; "
            f"SELECT count(*) FROM {schema_name}.{table_name}; ROLLBACK;"
        ).strip()
        assert vis.endswith("0"), (
            f"openetrm_runtime saw non-zero rows in {schema_name}.{table_name}: {vis}"
        )

    for sql_stmt in (
        f"UPDATE trading.iso_ftr_instruments SET acquisition_price = 999 WHERE catalog_id = '{catalog_id}';",
        f"DELETE FROM trading.iso_ftr_trade_revisions WHERE catalog_id = '{catalog_id}';",
        f"UPDATE settlement_data.iso_ftr_account_hour_determinations SET funded_num = 0 WHERE catalog_id = '{catalog_id}';",
        f"DELETE FROM settlement_data.iso_ftr_payments WHERE catalog_id = '{catalog_id}';",
    ):
        _expect_sql_error(query, sql_stmt, "immutable")

    # Verify D375 historical cutoff via live HTTP hides the later-recorded excess allocation and refuses writes
    trader.call(
        "market/context",
        {
            "effectiveOn": "2020-12-18",
            "knownAt": cutoff_before_excess,
            "mode": "at",
            "selection": "latest_correction",
            "snapshotId": snap_id,
            "frameSelectionPolicy": "preserve_origin_or_unique_asof_frame_v1",
        },
    )
    hist_funding = trader.call(f"iso/ftr/funding?isoAccountId={pjm_acct['accountId']}")
    assert len(hist_funding["excessAllocations"]) == 0, (
        f"D375 violation: historical cutoff saw later excess allocations: {hist_funding['excessAllocations']}"
    )
    assert len(hist_funding["accountHourDeterminations"]) == 1, hist_funding
    hist_write = trader.call(
        "iso/ftr/excess-allocations/record",
        {
            "requestId": str(uuid4()),
            "isoAccountId": pjm_acct["accountId"],
            "periodFrom": "2026-07-01",
            "periodTo": "2026-08-01",
            "allocationKind": "monthly_excess_allocation",
            "amount": "1.00",
            "currencyCode": "usd",
            "revisionNumber": 2,
            "provenanceKind": "SyntheticFixture",
            "documentSha256": _sha256_hex("pjm-excess-hist-blocked"),
        },
        expected=422,
    )
    assert hist_write["code"] == "iso_ftr_historical", hist_write
    trader.call("market/current", {})

    # Even with knownAt AFTER future_trade was booked, effectiveOn=2020-12-18 must hide tradeDate=2020-12-20 on GET /iso/ftr/trades/{id}
    hist2 = trader.call(
        "market/context",
        {
            "effectiveOn": "2020-12-18",
            "knownAt": cutoff_after_future,
            "mode": "at",
            "selection": "latest_correction",
            "snapshotId": snap_id,
            "frameSelectionPolicy": "preserve_origin_or_unique_asof_frame_v1",
        },
    )
    hist2_snap = hist2.get("snapshotId") or snap_id
    trader.call(f"iso/ftr/trades/{future_trade['tradeId']}", expected=404)
    trader.call(
        f"iso/ftr/trades/{future_trade['tradeId']}?snapshotId={hist2_snap}",
        expected=404,
    )
    assert (
        trader.call(f"iso/ftr/trades/{t1['tradeId']}")["head"]["trade_id"]
        == t1["tradeId"]
    )
    assert (
        trader.call(f"iso/ftr/trades/{t1['tradeId']}?snapshotId={hist2_snap}")["head"][
            "trade_id"
        ]
        == t1["tradeId"]
    )

    trader.call("market/current", {})
    print(
        "PASS ISO FTR security & D375 isolation: 15 private_storage FORCE RLS tables hidden from openetrm_runtime, immutable_record enforced, HTTP historical cutoff hides later excess allocation and future-effective trades",
        flush=True,
    )

    # 11. D220: an obligation without a cleared auction mark states a fixed reason code, and the others keep their values
    unmarked = trader.call(
        "iso/ftr/book",
        {
            **{k: v for k, v in t1_req.items() if k != "periods"},
            "requestId": str(uuid4()),
            "sourceNodeId": node_d,
            "sinkNodeId": node_b,
            "valuationPolicy": "mark_to_auction_nodal_v1",
            "memo": "Synthetic PJM D->B without auction marks",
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
    assert (
        rows[unmarked["tradeId"]]["unavailableReason"],
        rows[unmarked["tradeId"]]["presentValue"],
    ) == ("iso_ftr_mta_missing", None), rows[unmarked["tradeId"]]
    assert rows[t1["tradeId"]]["unavailableReason"] is None
    assert _exact(rows[t1["tradeId"]]["presentValue"]) == Fraction(13200)
    assert report["unvaluedPositions"] == 1, report["unvaluedPositions"]
    print(
        "PASS ISO FTR unvalued obligation: fixed reason code without message text, and the other positions keep their values",
        flush=True,
    )

    # 12. D220: a node with two visible DA sources leaves only its own position unvalued; explicit runs refuse to choose one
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
                    "activeFrom": "2026-06-01",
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
    da_source = {
        "nodeId": node_e,
        "isoReferenceCatalogId": ref_cat,
        "isoReferenceRevisionId": ref_rev,
        "provider": "PJM",
        "dataset": "da_hrl_lmps",
        "market": "DA",
        "intervalMinutes": 60,
        "seriesRole": "da_hourly_lmp",
    }
    editor.call("iso/lmp/sources/save", {**da_source, "requestId": str(uuid4())})
    two_source = trader.call(
        "iso/ftr/book",
        {
            **t1_req,
            "requestId": str(uuid4()),
            "bookId": book2_id,
            "sinkNodeId": node_e,
            "mwQuantity": "5",
            "periods": _pjm_period("pjm_node_a_cong", "pjm_node_d_cong"),
            "memo": "Synthetic PJM A->E Book 2",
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

    pjm_credit = {
        "context": {
            "snapshotId": snap_id,
            "convention": manifest["futuresConvention"],
            "knowledgeMode": "current",
        },
        "methodology": "IsoPjmFtrCredit",
        "bookIds": [book2_id],
        "isoMarketCode": "pjm",
        "parameterSetVersion": "pjm_tariff_2026_r1",
        "minimumPerMwhFloor": "0.10",
        "undiversifiedAdderPerMwh": "0.25",
        "postedCreditLimit": "50000",
    }
    one_source_risk = _book2_risk()
    risk_client.call("portfolio/risk", one_source_risk)
    assessed = risk_client.call("margin/evaluate", pjm_credit)
    assert two_source["tradeId"] not in {
        e["tradeId"] for e in assessed["excludedPositions"]
    }, assessed["excludedPositions"]
    editor.call(
        "iso/lmp/sources/save",
        {
            **da_source,
            "requestId": str(uuid4()),
            "provider": "OPERATOR_FILE",
            "dataset": "da_second",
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
    assert (
        rows[two_source["tradeId"]]["unavailableReason"],
        rows[two_source["tradeId"]]["presentValue"],
    ) == ("iso_ftr_da_source_ambiguous", None), rows[two_source["tradeId"]]
    assert rows[unmarked["tradeId"]]["unavailableReason"] == "iso_ftr_mta_missing", (
        rows[unmarked["tradeId"]]
    )
    for booked, value in ((t1, 13200), (t2, 7920), (t3_bc, 22880), (t4_cd, 5280)):
        assert rows[booked["tradeId"]]["unavailableReason"] is None
        assert _exact(rows[booked["tradeId"]]["presentValue"]) == value
    assert report["unvaluedPositions"] == 2, report["unvaluedPositions"]

    # A view from before the second source knows only one: (8.50 - 2.50 - 2.00) * 352 * 5 = 7040
    earlier = risk_client.call(
        "trading/blotter",
        {"context": one_source_risk["context"], "view": TRADES_VIEW},
    )
    earlier_row = next(
        h for h in earlier["holdings"] if h["tradeId"] == two_source["tradeId"]
    )
    assert _exact(earlier_row["presentValue"]) == Fraction(7040), earlier_row

    detail = trader.call(f"iso/ftr/trades/{two_source['tradeId']}?snapshotId={snap_id}")
    assert (detail["valuation"], detail["valuationError"]) == (
        None,
        "Multiple visible day-ahead hourly LMP sources match this pricing node.",
    ), detail
    two_source_risk = _book2_risk()
    for path, body in (
        ("portfolio/risk", two_source_risk),
        (
            "portfolio/risk/jobs",
            {"requestId": str(uuid4()), "request": two_source_risk},
        ),
        ("margin/evaluate", pjm_credit),
        ("iso/ftr/credit/evaluate", pjm_credit),
    ):
        refused = risk_client.call(path, body, expected=422)
        assert refused["code"] == "iso_ftr_da_source_ambiguous", (path, refused)
    refused = trader.call(
        "iso/ftr/funding/determine",
        {**det_req, "requestId": str(uuid4())},
        expected=422,
    )
    assert refused["code"] == "iso_ftr_da_source_ambiguous", refused
    print(
        "PASS ISO FTR two DA sources on one node: only its position is unvalued, and trade valuation, risk, credit and funding refuse to choose a source",
        flush=True,
    )


def run_upgrade_check() -> None:
    """Verify live PostgreSQL 19 migration upgrade from 0526 -> 0527 on a populated database."""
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
        assert query("SELECT assistant.is_prompt_scope('blotter_new_ftr');") == "f"
        assert query("SELECT assistant.is_prompt_scope('blotter_iso_ftr');") == "f"
        retained["manifest"] = manifest

    def after(query: Callable[[str], str], _manifest: dict[str, Any]) -> None:
        assert "manifest" in retained, "Migration 0527 before-hook did not execute"

        # 1. Assistant prompt pages registered without granting tools/writes
        assert query("SELECT assistant.is_prompt_scope('blotter_new_ftr');") == "t"
        assert query("SELECT assistant.is_prompt_scope('blotter_iso_ftr');") == "t"

        # 2. All 15 operational tables enforce owner, FORCE RLS, private_storage, and immutable_record trigger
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

        # 3. Runtime-only SECURITY DEFINER functions (explicitly denied to PUBLIC and openetrm_risk_worker)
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

        # 4. Position scope, position read, and node evidence read also admit openetrm_risk_worker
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

        # 5. Owner-only internal helpers (revoked from PUBLIC, openetrm_runtime, and openetrm_risk_worker)
        for schema_name, func_name in OWNER_ONLY_FUNCTIONS:
            row = query(
                f"SELECT pg_get_userbyid(p.proowner) || ',' "
                f"|| ('search_path=pg_catalog' = ANY(coalesce(p.proconfig, ARRAY[]::text[])))::text || ',' "
                f"|| has_function_privilege('public', p.oid, 'EXECUTE')::text || ',' "
                f"|| has_function_privilege('openetrm_runtime', p.oid, 'EXECUTE')::text || ',' "
                f"|| has_function_privilege('openetrm_risk_worker', p.oid, 'EXECUTE')::text "
                f"FROM pg_proc p JOIN pg_namespace n ON n.oid=p.pronamespace "
                f"WHERE n.nspname='{schema_name}' AND p.proname='{func_name}';"
            ).strip()
            assert row == "openetrm_security_owner,true,false,false,false", (
                f"{schema_name}.{func_name}: {row}"
            )

        # 6. Verify D542 official trade-ledger boundary remains 100% intact after 0527
        check_trade_ledger.structure_checks(query)

        print(
            "PASS ISO FTR upgrade 0526 -> 0527: 15 RLS/append-only tables, 14 runtime + 3 risk-worker + 3 owner-only "
            "functions, assistant prompt pages, and D542 official trade-ledger boundary verified",
            flush=True,
        )

    run_with_cluster(
        checks=after,
        before_migration=before,
        fixture_factory=lambda _: ("", "", "", retained.get("manifest", {})),
    )


if __name__ == "__main__":
    run_upgrade_check()
