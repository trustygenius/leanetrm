#!/usr/bin/env python3
"""Populated D541 upgrade & SQL security checks for migrations 0493 (FX tables & discount defaults) and 0494 (regional multipliers & captured IANA gas clocks)."""

import json
import time
from collections.abc import Callable
from copy import deepcopy
from pathlib import Path
from typing import Any
from uuid import uuid4

from check_heat_rate_call_storage import BOOKED_AT, exercise
from check_reference_editing import main
from preview_fixture import fixture, trade_booking, trading_fixture


def _sql_json(value: Any) -> str:
    return json.dumps(value).replace("'", "''")


def _expect_error(work: Callable[[], Any], fragment: str) -> None:
    try:
        work()
    except RuntimeError as exc:
        assert fragment.lower() in str(exc).lower(), (
            f"Expected {fragment!r} in error: {exc}"
        )
        return
    raise AssertionError(
        f"Expected failure containing {fragment!r}, but call succeeded"
    )


def _runtime(
    query: Callable[[str], str],
    manifest: dict[str, Any],
    sql: str,
    actor: str = "editor",
) -> str:
    token = query(
        "SET SESSION AUTHORIZATION preview_authenticator;"
        "SELECT security.issue_context("
        f"'https://preview.invalid','{actor}','human_interactive',"
        f"'{manifest['tenantId']}','{manifest['workspaceId']}',NULL,'preview_runtime',120);"
    )
    return query(
        "\\set VERBOSITY verbose\n"
        "BEGIN;SET LOCAL SESSION AUTHORIZATION preview_runtime;"
        f"SELECT security.use_context('{token}');" + sql + "COMMIT;"
    )


def qualification() -> None:
    """Run populated 0492 -> 0493 -> 0494 upgrade, RLS/D238/D375, and regional unlock checks."""
    retained: dict[str, Any] = {}

    def before(query: Callable[[str], str], migration: Path) -> None:
        if migration.name != "0493_fx_tables_and_discount_defaults.sql":
            return
        root = migration.parents[2]
        reference, market, security_sql, manifest = fixture(root)
        from seed_fixture_market import load_market

        catalog = manifest["catalogId"]
        ref_cat = manifest["referenceCatalogId"]
        ref_rev = manifest["referenceRevisionId"]
        def_rev = manifest["revisionId"]

        extra_ref_sql = (
            "INSERT INTO ref_data.currencies(catalog_id,revision_id,code,display_code,name,display_minor_units) VALUES "
            f"('{ref_cat}','{ref_rev}','eur','EUR','Synthetic Euro',2),"
            f"('{ref_cat}','{ref_rev}','gbp','GBP','Synthetic Pound Sterling',2),"
            f"('{ref_cat}','{ref_rev}','cad','CAD','Synthetic Canadian Dollar',2) "
            "ON CONFLICT DO NOTHING;\n"
            "INSERT INTO ref_data.quote_specifications "
            "SELECT (jsonb_populate_record(NULL::ref_data.quote_specifications,"
            "row_to_json(q)::jsonb || jsonb_build_object("
            "'code','test_nbp_pence_quote','currency_code','gbp','multiplier',0.01))).* "
            "FROM ref_data.quote_specifications q "
            f"WHERE(q.catalog_id,q.revision_id,q.code)=('{ref_cat}','{ref_rev}','test_gas_outright');\n"
            "INSERT INTO ref_data.price_index_definitions "
            "SELECT (jsonb_populate_record(NULL::ref_data.price_index_definitions,"
            "row_to_json(p)::jsonb || jsonb_build_object("
            "'code','test_nbp_pence_index','currency_code','gbp','quote_multiplier',0.01))).* "
            "FROM ref_data.price_index_definitions p "
            f"WHERE(p.catalog_id,p.revision_id,p.code)=('{ref_cat}','{ref_rev}','test_price');\n"
            "INSERT INTO ref_data.settlement_targets(catalog_id,revision_id,code,kind,index_a_code,index_b_code) "
            f"VALUES('{ref_cat}','{ref_rev}','test_nbp_pence_target','index','test_nbp_pence_index',NULL);\n"
        )
        from rate_curve_fixture import dated_curve

        ref_pair = f"'{ref_cat}','{ref_rev}'"
        alt_pillars = ["2021-01-18", "2021-06-18", "2021-12-18"]
        alt_series = [f"90000000-0000-0000-0000-00000000090{i}" for i in range(3)]
        alt_series_sql = "\n".join(
            f"INSERT INTO market_data.series VALUES('{catalog}','{def_rev}','{sid}','zero_rate_alt_{i}',{ref_pair},NULL,NULL,'test_zero_rate');"
            for i, sid in enumerate(alt_series)
        )
        alt_curve_sql = dated_curve(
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
        nbp_contract = "50000000-0000-0000-0000-000000000901"
        nbp_series = "90000000-0000-0000-0000-000000000999"
        extra_market_sql = (
            alt_series_sql + "\n" + alt_curve_sql + "\n"
            f"INSERT INTO market_data.contracts VALUES('{catalog}','{def_rev}','{nbp_contract}',{ref_pair},"
            "'forward','2021-02-01','2021-03-01','2021-03-01T00:00:00Z',NULL);\n"
            f"INSERT INTO market_data.series VALUES('{catalog}','{def_rev}','{nbp_series}','uk_nbp_pence_202102',"
            f"{ref_pair},'{nbp_contract}','test_nbp_pence_quote',NULL);\n"
            "INSERT INTO market_data.curves(catalog_id,revision_id,code,reference_catalog_id,reference_revision_id,"
            "commodity_code,location_code,quote_code,profile_code,settlement_target_code,rule,direct_source_code,direct_role,name) "
            f"VALUES('{catalog}','{def_rev}','uk_nbp_pence',{ref_pair},'test_gas','test_hub_a','test_nbp_pence_quote',"
            "'test_uniform','test_nbp_pence_target','direct','fixture','trader_mark','Synthetic UK NBP (p/unit)');\n"
            f"INSERT INTO market_data.curve_members VALUES('{catalog}','{def_rev}','uk_nbp_pence','{nbp_contract}',1);\n"
        )
        assert "UPDATE ref_data.revisions SET" in market
        assert "UPDATE market_data.revisions SET" in market
        market = market.replace(
            "UPDATE ref_data.revisions SET",
            extra_ref_sql + "UPDATE ref_data.revisions SET",
            1,
        )
        market = market.replace(
            "UPDATE market_data.revisions SET",
            extra_market_sql + "UPDATE market_data.revisions SET",
            1,
        )

        query(reference)
        security_sql = load_market(query, market, security_sql, manifest)
        if security_sql:
            query(security_sql)
        query(trading_fixture(catalog))

        # Verify pre-0494 refusal: recording a volatility mark on a 0.01 quote multiplier curve fails before 0493.
        vol_mark_body = {
            "operationId": str(uuid4()),
            "convention": "curve_marks_log_return_held_v1",
            "definitionRevisionId": def_rev,
            "curve": "uk_nbp_pence",
            "reason": "Synthetic UK NBP vol mark",
            "marks": [
                {"month": "2021-02", "expectedRevision": 0, "volatility": "0.42"}
            ],
        }
        _expect_error(
            lambda: _runtime(
                query,
                manifest,
                f"SELECT security.record_volatility_marks('{catalog}','{_sql_json(vol_mark_body)}'::jsonb,'{BOOKED_AT}');",
                actor="editor",
            ),
            "curve_mark_source",
        )

        # Book a pre-0493 HRCO trade and capture baseline pre-upgrade trade/default rows (D541).
        terms = {
            "definitionRevisionId": def_rev,
            "referenceCatalogId": ref_cat,
            "referenceRevisionId": ref_rev,
            "quantity": "50",
            "capacityQuantity": "test_power_quantity",
            "powerCurve": "local_power",
            "fuelCurve": "local_gas",
            "heatRate": "7.5",
            "strike": "3",
            "exerciseStyle": "daily_automatic_cash_exercise_v1",
            "model": "spread_call_kirk_lognormal_v1",
            "dayCount": "act_365_fixed_instant_v1",
            "deliveryFrom": "2021-02-01",
            "deliveryTo": "2021-02-04",
            "clock": "test_utc",
            "intervalMinutes": 60,
            "hours": {
                "membership": "all",
                "touProduct": None,
                "touVersion": None,
                "calendar": "test_business",
            },
            "exerciseRule": {
                "implementation": "business_day_lead_local_cutoff_v1",
                "leadBusinessDays": 1,
                "localCutoff": "15:00",
                "calendar": "test_business",
            },
            "paymentRule": {
                "frequency": "monthly",
                "rule": "days_after_period_end",
                "days": 10,
                "dayOfMonth": None,
                "dayBasis": "calendar_days",
                "shortMonth": None,
                "adjustment": "unadjusted",
                "calendar": None,
                "implementation": "monthly_payment_date_rules_v1",
            },
        }
        body = {
            "operationId": str(uuid4()),
            "convention": "heat_rate_call_trade_v1",
            "bookId": "d1000000-0000-0000-0000-000000000001",
            **trade_booking(),
            "reason": "Pre-0493 baseline HRCO",
            "terms": terms,
        }
        prepared = {
            "instrumentId": str(uuid4()),
            "exercises": [
                exercise("2021-02-01", "2021-01-29T15:00:00.000000Z"),
                exercise("2021-02-02", "2021-02-01T15:00:00.000000Z"),
                exercise("2021-02-03", "2021-02-02T15:00:00.000000Z"),
            ],
        }
        booked = json.loads(
            _runtime(
                query,
                manifest,
                f"SELECT security.book_heat_rate_call('{catalog}','{_sql_json(body)}'::jsonb,'{_sql_json(prepared)}'::jsonb,'{BOOKED_AT}');",
                actor="trader",
            )
        )
        assert booked["changed"] is True, booked

        baseline_hrco = query(
            "SELECT row_to_json(r)::text FROM trading.heat_rate_call_trade_revisions r "
            f"WHERE r.catalog_id='{catalog}' AND r.trade_id='{booked['tradeId']}';"
        )
        baseline_defaults = query(
            "SELECT coalesce(jsonb_agg(row_to_json(d) ORDER BY d.publication_order),'[]'::jsonb)::text "
            f"FROM trading.currency_discount_defaults d WHERE d.catalog_id='{catalog}';"
        )
        retained.update(
            manifest=manifest,
            booked=booked,
            baseline_hrco=baseline_hrco,
            baseline_defaults=baseline_defaults,
        )

    def after(query: Callable[[str], str], _: dict[str, Any]) -> None:
        manifest: dict[str, Any] = retained["manifest"]
        catalog: str = manifest["catalogId"]
        ref_cat: str = manifest["referenceCatalogId"]
        ref_rev: str = manifest["referenceRevisionId"]
        def_rev: str = manifest["revisionId"]
        booked: dict[str, Any] = retained["booked"]

        # 1. D541 zero-drift check: pre-existing booked trades and discount defaults are unchanged.
        post_hrco = query(
            "SELECT row_to_json(r)::text FROM trading.heat_rate_call_trade_revisions r "
            f"WHERE r.catalog_id='{catalog}' AND r.trade_id='{booked['tradeId']}';"
        )
        post_defaults = query(
            "SELECT coalesce(jsonb_agg(row_to_json(d) ORDER BY d.publication_order),'[]'::jsonb)::text "
            f"FROM trading.currency_discount_defaults d WHERE d.catalog_id='{catalog}';"
        )
        assert post_hrco == retained["baseline_hrco"], (
            "Pre-0493 HRCO drifted after upgrade"
        )
        assert post_defaults == retained["baseline_defaults"], (
            "Pre-0493 currency discount defaults drifted after upgrade"
        )
        print(
            "PASS D541 populated upgrade (0492 -> 0493 -> 0494): existing trades and currency discount defaults preserved with zero drift",
            flush=True,
        )

        # 2. RLS private_storage refusal on all 6 new 0493 tables.
        for schema, table in (
            ("market_data", "fx_table_identities"),
            ("market_data", "fx_tables"),
            ("market_data", "fx_table_rates"),
            ("market_data", "fx_table_commands"),
            ("market_data", "fx_fixing_commands"),
            ("trading", "currency_discount_default_commands"),
        ):
            _expect_error(
                lambda s=schema, t=table: _runtime(
                    query, manifest, f"SELECT count(*) FROM {s}.{t};", actor="editor"
                ),
                "permission denied",
            )
        print(
            "PASS 0493 storage security: direct openetrm_runtime access refused on all 6 FX tables",
            flush=True,
        )

        # 3. RBAC enforcement + FX table lifecycle (create, D238 replay/no-op/conflict/revert, D375 cutoff isolation).
        base_entries = [
            {
                "baseCurrency": "eur",
                "quoteCurrency": "usd",
                "valueDate": "2021-01-15",
                "rate": "1.20",
                "isSpot": True,
            },
            {
                "baseCurrency": "eur",
                "quoteCurrency": "usd",
                "valueDate": "2021-07-15",
                "rate": "1.22",
                "isSpot": False,
            },
            {
                "baseCurrency": "usd",
                "quoteCurrency": "cad",
                "valueDate": "2021-01-15",
                "rate": "1.28",
                "isSpot": True,
            },
            {
                "baseCurrency": "gbp",
                "quoteCurrency": "usd",
                "valueDate": "2021-01-15",
                "rate": "1.35",
                "isSpot": True,
            },
        ]
        req1 = str(uuid4())
        save_payload = {
            "requestId": req1,
            "code": "desk_fx_main",
            "name": "Synthetic desk FX table",
            "expectedRevision": 0,
            "referenceCatalogId": ref_cat,
            "referenceRevisionId": ref_rev,
            "spotDate": "2021-01-15",
            "interpolationPolicy": "fx_table_linear_days_v1",
            "extrapolationPolicy": "none",
            "effectiveAt": "2021-01-15T16:00:00Z",
            "reason": "Initial synthetic desk FX curve",
            "entries": base_entries,
        }

        def save_fx(payload: dict[str, Any], actor: str = "editor") -> dict[str, Any]:
            raw = _runtime(
                query,
                manifest,
                f"SELECT security.save_fx_table('{catalog}','{_sql_json(payload)}'::jsonb)::text;",
                actor=actor,
            )
            return json.loads(raw)

        # Viewer lacks WriteMarketDefinitions -> fx_denied.
        _expect_error(lambda: save_fx(save_payload, actor="viewer"), "fx_denied")

        # Duplicate inverse pair (eur/usd + usd/eur) -> fx_table_duplicate_pair.
        inv_payload = {
            **save_payload,
            "requestId": str(uuid4()),
            "entries": [
                *base_entries,
                {
                    "baseCurrency": "usd",
                    "quoteCurrency": "eur",
                    "valueDate": "2021-01-15",
                    "rate": "0.83",
                    "isSpot": True,
                },
            ],
        }
        _expect_error(lambda: save_fx(inv_payload), "fx_table_duplicate_pair")

        # Spot-only policy with non-spot pillar -> fx_table_input.
        spot_bad = {
            **save_payload,
            "requestId": str(uuid4()),
            "interpolationPolicy": "fx_table_spot_only_v1",
        }
        _expect_error(lambda: save_fx(spot_bad), "fx_table_input")

        # Create Rev 1.
        rev1 = save_fx(save_payload)
        assert rev1["changed"] is True and rev1["revision"] == 1, rev1

        # Immutability triggers block UPDATE and DELETE on persisted rows.
        _expect_error(
            lambda: query(
                f"UPDATE market_data.fx_tables SET name='Tampered' WHERE id='{rev1['id']}';"
            ),
            "immutable",
        )
        _expect_error(
            lambda: query(
                f"DELETE FROM market_data.fx_table_rates WHERE table_revision_id='{rev1['id']}';"
            ),
            "fx_table_immutable",
        )
        _expect_error(
            lambda: query(
                f"DELETE FROM market_data.fx_table_commands WHERE request_id='{req1}';"
            ),
            "immutable",
        )

        # D238 exact requestId replay returns identical outcome with zero extra rows.
        replayed = save_fx(save_payload)
        assert replayed == rev1, (replayed, rev1)

        # D238 requestId reused with different payload -> fx_table_request_conflict.
        conflict_payload = {
            **save_payload,
            "name": "Changed name under same requestId",
        }
        _expect_error(lambda: save_fx(conflict_payload), "fx_table_request_conflict")

        # D238 new requestId with identical head state -> changed=false, revision=1.
        noop_payload = {**save_payload, "requestId": str(uuid4())}
        noop_res = save_fx(noop_payload)
        assert (
            noop_res["changed"] is False
            and noop_res["revision"] == 1
            and noop_res["id"] == rev1["id"]
        ), noop_res

        # Pin a D375 certified context BEFORE Rev 2 is committed.
        time.sleep(0.05)
        ctx_after_rev1 = _runtime(
            query,
            manifest,
            f"SELECT security.resolve_operation_context('{catalog}','2021-01-15',NULL)::text;",
            actor="viewer",
        )
        time.sleep(0.05)

        # Save Rev 2 updating EUR/USD spot rate.
        rev2_payload = {
            **save_payload,
            "requestId": str(uuid4()),
            "expectedRevision": 1,
            "entries": [{**base_entries[0], "rate": "1.25"}, *base_entries[1:]],
        }
        rev2 = save_fx(rev2_payload)
        assert (
            rev2["changed"] is True
            and rev2["revision"] == 2
            and rev2["tableId"] == rev1["tableId"]
        ), rev2

        # D238 revert check: reverting back to Rev 1's rate with expectedRevision=2 MUST write Rev 3!
        rev3_payload = deepcopy(save_payload)
        rev3_payload["requestId"] = str(uuid4())
        rev3_payload["expectedRevision"] = 2
        rev3_payload["reason"] = "Revert to original rate"
        rev3 = save_fx(rev3_payload)
        assert (
            rev3["changed"] is True
            and rev3["revision"] == 3
            and rev3["tableId"] == rev1["tableId"]
        ), rev3

        # Stale expectedRevision=1 -> fx_table_stale.
        stale_payload = deepcopy(rev2_payload)
        stale_payload["requestId"] = str(uuid4())
        _expect_error(lambda: save_fx(stale_payload), "fx_table_stale")

        # D375 historical cutoff isolation: ctx_after_rev1 sees ONLY Rev 1, current sees [3, 2, 1].
        hist_tables = json.loads(
            _runtime(
                query,
                manifest,
                f"SELECT security.read_fx_tables('{catalog}','{ctx_after_rev1}')::text;",
                actor="viewer",
            )
        )
        assert [t["revision"] for t in hist_tables] == [1], hist_tables

        ctx_current = _runtime(
            query,
            manifest,
            f"SELECT security.resolve_operation_context('{catalog}','2021-01-15',NULL)::text;",
            actor="viewer",
        )
        curr_tables = json.loads(
            _runtime(
                query,
                manifest,
                f"SELECT security.read_fx_tables('{catalog}','{ctx_current}')::text;",
                actor="viewer",
            )
        )
        assert [t["revision"] for t in curr_tables] == [3, 2, 1], curr_tables
        print(
            "PASS 0493 FX tables: RBAC, immutability, D238 replay/no-op/conflict/revert, inverse-pair guard and D375 cutoff isolation",
            flush=True,
        )

        # 4. Currency discount defaults governance (0493).
        def set_default(
            payload: dict[str, Any], actor: str = "approver"
        ) -> dict[str, Any]:
            raw = _runtime(
                query,
                manifest,
                f"SELECT security.set_currency_discount_default('{catalog}','{_sql_json(payload)}'::jsonb)::text;",
                actor=actor,
            )
            return json.loads(raw)

        eff_at = "2021-01-15T16:00:00Z"
        dd_req1 = str(uuid4())
        dd_payload = {
            "requestId": dd_req1,
            "definitionRevisionId": def_rev,
            "currencyCode": "usd",
            "curveCode": "interest_rates_alt",
            "effectiveAt": eff_at,
        }
        # Viewer and editor lack SealMarketDefinitions -> fx_denied.
        _expect_error(lambda: set_default(dd_payload, actor="viewer"), "fx_denied")
        _expect_error(lambda: set_default(dd_payload, actor="editor"), "fx_denied")
        # Currency mismatch -> currency_discount_source.
        bad_ccy = {**dd_payload, "requestId": str(uuid4()), "currencyCode": "eur"}
        _expect_error(
            lambda: set_default(bad_ccy, actor="approver"), "currency_discount_source"
        )

        dd1 = set_default(dd_payload, actor="approver")
        assert dd1["changed"] is True and dd1["curveCode"] == "interest_rates_alt", dd1
        # Exact replay returns original outcome.
        assert set_default(dd_payload, actor="approver") == dd1
        # Request conflict raises currency_discount_request_conflict.
        _expect_error(
            lambda: set_default(
                {**dd_payload, "curveCode": "interest_rates"}, actor="approver"
            ),
            "currency_discount_request_conflict",
        )
        # New requestId repeating current head -> changed=false.
        dd_noop = set_default(
            {**dd_payload, "requestId": str(uuid4())}, actor="approver"
        )
        assert dd_noop["changed"] is False and dd_noop["id"] == dd1["id"], dd_noop
        # Revert back to original curve at same effective_at -> MUST write a new row (changed=true).
        dd_revert = set_default(
            {**dd_payload, "requestId": str(uuid4()), "curveCode": "interest_rates"},
            actor="approver",
        )
        assert (
            dd_revert["changed"] is True and dd_revert["curveCode"] == "interest_rates"
        ), dd_revert

        # Verify read_currency_discount_defaults shows interest_rates active now and hides changes at ctx_after_rev1.
        ctx_dd_now = _runtime(
            query,
            manifest,
            f"SELECT security.resolve_operation_context('{catalog}','2021-01-15',NULL)::text;",
            actor="viewer",
        )
        dd_now = json.loads(
            _runtime(
                query,
                manifest,
                f"SELECT security.read_currency_discount_defaults('{catalog}','{ctx_dd_now}','2021-01-16T00:00:00Z'::timestamptz)::text;",
                actor="viewer",
            )
        )
        active_usd = [d for d in dd_now if d["currencyCode"] == "usd" and d["active"]]
        assert (
            len(active_usd) == 1 and active_usd[0]["curveCode"] == "interest_rates"
        ), active_usd

        dd_hist = json.loads(
            _runtime(
                query,
                manifest,
                f"SELECT security.read_currency_discount_defaults('{catalog}','{ctx_after_rev1}','2021-01-16T00:00:00Z'::timestamptz)::text;",
                actor="viewer",
            )
        )
        assert all(d["curveCode"] != "interest_rates_alt" for d in dd_hist), dd_hist

        # H4: Unsealed (draft) reference/market revisions must be refused by FX writes.
        draft_ref_rev = str(uuid4())
        draft_def_rev = str(uuid4())
        query(
            f"INSERT INTO ref_data.revisions(catalog_id,id,revision_key,state) "
            f"VALUES('{ref_cat}','{draft_ref_rev}','draft_fx_h4','draft');"
            f"INSERT INTO market_data.revisions(catalog_id,id,reference_catalog_id,reference_revision_id,state,generation) "
            f"VALUES('{catalog}','{draft_def_rev}','{ref_cat}','{ref_rev}','draft',0);"
            "INSERT INTO market_data.rate_curves "
            "SELECT (jsonb_populate_record(NULL::market_data.rate_curves,"
            f"row_to_json(r)::jsonb || jsonb_build_object('revision_id','{draft_def_rev}'))).* "
            "FROM market_data.rate_curves r "
            f"WHERE(r.catalog_id,r.revision_id,r.code)=('{catalog}','{def_rev}','interest_rates_alt');"
        )
        _expect_error(
            lambda: save_fx(
                {
                    **save_payload,
                    "requestId": str(uuid4()),
                    "code": "desk_fx_draft_ref",
                    "expectedRevision": 0,
                    "referenceRevisionId": draft_ref_rev,
                }
            ),
            "fx_denied",
        )
        _expect_error(
            lambda: set_default(
                {
                    **dd_payload,
                    "requestId": str(uuid4()),
                    "definitionRevisionId": draft_def_rev,
                },
                actor="approver",
            ),
            "currency_discount_source",
        )
        print(
            "PASS 0493 currency discount defaults & H4 sealed-revision guards: SealMarketDefinitions RBAC, D238 replay/no-op/conflict/revert, D375 isolation and draft-revision refusal",
            flush=True,
        )

        # 5. 0494 captured IANA DST gas-day clocks verification (C1 + M3).
        assert (
            query(
                f"SELECT ref_data.gas_clock_rules('{ref_cat}','{ref_rev}','test_utc') IS NOT NULL "
                f"AND ref_data.gas_clock_rules('{ref_cat}','{ref_rev}','synthetic_eastern') IS NOT NULL;"
            )
            == "t"
        )
        _expect_error(
            lambda: query(
                f"SELECT ref_data.gas_clock_rules('{ref_cat}','{ref_rev}','nonexistent_clock');"
            ),
            "gas_clock",
        )
        # America/New_York gas-day 09:00 local:
        # - 2021-03-13 09:00 EST (14:00Z) -> 2021-03-14 09:00 EDT (13:00Z) = 23 hours
        # - 2021-06-15 09:00 EDT (13:00Z) -> 2021-06-16 09:00 EDT (13:00Z) = 24 hours
        # - 2021-11-06 09:00 EDT (13:00Z) -> 2021-11-07 09:00 EST (14:00Z) = 25 hours
        durations = query(
            "SELECT "
            f"(EXTRACT(EPOCH FROM ref_data.gas_day_boundary('{ref_cat}','{ref_rev}','synthetic_eastern',DATE '2021-03-14',540) "
            f"- ref_data.gas_day_boundary('{ref_cat}','{ref_rev}','synthetic_eastern',DATE '2021-03-13',540))/3600)::int || '|' || "
            f"(EXTRACT(EPOCH FROM ref_data.gas_day_boundary('{ref_cat}','{ref_rev}','synthetic_eastern',DATE '2021-06-16',540) "
            f"- ref_data.gas_day_boundary('{ref_cat}','{ref_rev}','synthetic_eastern',DATE '2021-06-15',540))/3600)::int || '|' || "
            f"(EXTRACT(EPOCH FROM ref_data.gas_day_boundary('{ref_cat}','{ref_rev}','synthetic_eastern',DATE '2021-11-07',540) "
            f"- ref_data.gas_day_boundary('{ref_cat}','{ref_rev}','synthetic_eastern',DATE '2021-11-06',540))/3600)::int;"
        )
        assert durations == "23|24|25", (
            f"Expected 23|24|25 DST gas-day hours, got {durations}"
        )
        lump_end = query(
            f"SELECT ref_data.gas_lump_sum_end_day('{ref_cat}','{ref_rev}','synthetic_eastern',"
            f"'2021-03-15T00:00:00Z'::timestamptz,540)::text;"
        )
        assert lump_end == "2021-03-14", lump_end
        # M3: At payment_day = capture.coverage_to with start_minute > 0, lump-sum end day steps cleanly to coverage_to - 1.
        cov_check = query(
            "SELECT (ref_data.gas_lump_sum_end_day(c.catalog_id,c.revision_id,c.clock_code,"
            "(c.coverage_to::timestamp AT TIME ZONE 'UTC'),540) = (c.coverage_to - 1))::text "
            "FROM ref_data.clock_captures c "
            f"WHERE (c.catalog_id,c.revision_id,c.clock_code)=('{ref_cat}','{ref_rev}','synthetic_eastern');"
        )
        assert cov_check == "true", (
            f"M3 coverage_to lump-sum boundary check failed: {cov_check}"
        )
        # C1: Patched physical-gas SQL functions use gas_day_boundary and no fixed 24-hour gas-day step/cutoff math.
        for fn_sig, forbidden in (
            (
                "trading.require_gas_program_shape(uuid,uuid,integer,date,date,timestamptz,numeric,numeric,market_data.gas_valuation_assignments,ref_data.gas_delivery_conventions,timestamptz,jsonb,numeric,date[],timestamptz[],text)",
                "864000000000",
            ),
            (
                "security.record_gas_cash_payment(uuid,jsonb,timestamptz)",
                "interval '24 hours'",
            ),
            (
                "security.gas_amendment_refusal(uuid,uuid,integer,uuid,timestamptz)",
                "interval '24 hours'",
            ),
            (
                "security.gas_running_amendment_refusal(uuid,uuid,integer,uuid,timestamptz,date)",
                "interval '24 hours'",
            ),
        ):
            fn_def = query(f"SELECT pg_get_functiondef('{fn_sig}'::regprocedure);")
            assert "gas_day_boundary" in fn_def, (
                f"C1 missing gas_day_boundary in {fn_sig}"
            )
            assert forbidden not in fn_def, (
                f"C1 stale {forbidden!r} remained in {fn_sig}"
            )
        print(
            "PASS 0494 captured IANA DST gas clocks (C1 + M3): exact 23h/24h/25h boundaries, coverage_to lump-sum step and DST-patched gas functions",
            flush=True,
        )

        # 6. 0494 positive sub-unit quote multiplier unlock: record_volatility_marks now accepts uk_nbp_pence (0.01).
        vol_mark_post = {
            "operationId": str(uuid4()),
            "convention": "curve_marks_log_return_held_v1",
            "definitionRevisionId": def_rev,
            "curve": "uk_nbp_pence",
            "reason": "Synthetic UK NBP vol mark post-0494",
            "marks": [
                {"month": "2021-02", "expectedRevision": 0, "volatility": "0.42"}
            ],
        }
        vol_saved = json.loads(
            _runtime(
                query,
                manifest,
                f"SELECT security.record_volatility_marks('{catalog}','{_sql_json(vol_mark_post)}'::jsonb,'{BOOKED_AT}')::text;",
                actor="editor",
            )
        )
        assert (
            len(vol_saved["marks"]) == 1 and vol_saved["marks"][0]["changed"] is True
        ), vol_saved
        print(
            "PASS 0494 regional sub-unit quote multiplier (0.01): refused pre-0494 and accepted by native volatility marks post-0494",
            flush=True,
        )

    main(
        checks=after,
        before_migration=before,
        fixture_factory=lambda _root: ("", "", "", {}),
    )


if __name__ == "__main__":
    qualification()
