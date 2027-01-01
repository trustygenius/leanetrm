"""Qualify full populated 0491-to-HEAD upgrade preserving D533 fulfillments, fixed crude, indexed crude and older knowledge views."""

from __future__ import annotations

import json
from collections.abc import Callable, Generator
from contextlib import contextmanager
from pathlib import Path
from typing import Any
from uuid import uuid4

from crude_fixture import REVISION
from crude_fixture import prepare as prepare_crude
from crude_parcel_cost_f6_qualification import owned_preview_api
from preview_client import PreviewClient, example_frame
from preview_fixture import catalogue_fixture, trade_booking, trading_fixture
from preview_fixture import fixture as preview_fixture
from synthetic_side_calendars import side_calendar_policy

Query = Callable[[str], str]


@contextmanager
def pre_release_reader(query: Query) -> Generator[None, None, None]:
    """Let the current preview populate a disposable 0491 or 0492 database."""
    # Fixed and indexed reads share this reader. Only extend its output while
    # seeding. The upgrade must run against the original function and tables.
    if query("SELECT to_regclass('trading.crude_releases') IS NULL;") != "t":
        raise AssertionError("A database with releases requires its own reader")
    definition = "SELECT pg_get_functiondef('security.read_crude_lifecycle(uuid,uuid)'::regprocedure);"
    identity = (
        "SELECT oid, proowner, proacl FROM pg_proc "
        "WHERE oid='security.read_crude_lifecycle(uuid,uuid)'::regprocedure;"
    )
    original = query(definition)
    authority = query(identity)
    result = "RETURN result;"
    if (
        original.count(result) != 1
        or "'releases'" in original
        or "late_acceptance" in original
    ):
        raise AssertionError("Unexpected pre-release crude reader")
    projected = """
    IF jsonb_array_length(result->'receipts') > 0 THEN
        result = jsonb_set(result, '{receipts}', (
            SELECT jsonb_agg(jsonb_build_object('late_acceptance', NULL) || receipt ORDER BY ordinal)
            FROM jsonb_array_elements(result->'receipts') WITH ORDINALITY AS r(receipt, ordinal)
        ));
    END IF;
    RETURN result || jsonb_build_object('releases','[]'::jsonb);
    """
    query(original.replace(result, projected))
    try:
        assert query(identity) == authority
        yield
    finally:
        query(original)
        assert query(definition) == original, "The upgrade requires the original reader"
        assert query(identity) == authority


def indexed_crude_fixture(root: Path) -> tuple[str, str, str, dict[str, object]]:
    """Build synthetic preview fixture with both fixed and indexed crude assessment markets enabled."""
    reference, market, access, manifest = preview_fixture(root, fixing_frames=True)
    reference, market, manifest = prepare_crude(
        reference, market, manifest, indexed=True
    )
    manifest["inputMarkets"] = [manifest.pop("crudeMarket")]
    manifest["identityIssuer"] = "https://preview.invalid"
    return reference, market, access, manifest


def run_0491_full_history_upgrade_checks(
    query: Query, manifest: dict[str, object], dotnet: Path
) -> None:
    """Populate fixed crude, indexed crude and D533 parcel fulfillments at 0491, upgrade to HEAD, and verify zero mutation or auto-enrollment."""
    catalog, tenant, workspace = (
        str(manifest[key]) for key in ("catalogId", "tenantId", "workspaceId")
    )
    previous = query(
        f"SELECT id FROM market_data.catalogue_publications WHERE catalog_id='{catalog}' ORDER BY publication_order DESC LIMIT 1;"
    )
    query(
        catalogue_fixture(
            manifest,
            "https://preview.invalid",
            role_revisions={"crude": REVISION},
            expected_head=previous or None,
            request_id=str(uuid4()),
        )
    )
    query(trading_fixture(catalog))

    book_id = query(
        f"SELECT id FROM trading.books WHERE catalog_id='{catalog}' ORDER BY id LIMIT 1;"
    )
    point = json.loads(
        query(
            "SELECT to_jsonb(p)::text FROM ref_data.crude_delivery_points p "
            f"WHERE catalog_id='{manifest['referenceCatalogId']}' AND revision_id='{manifest['referenceRevisionId']}' "
            "ORDER BY commodity_code,grade_code,facility_code,custody_point_code LIMIT 1;"
        )
    )
    parties = trade_booking()
    calendar = {
        "revision": {
            "catalogId": manifest["referenceCatalogId"],
            "revisionId": manifest["referenceRevisionId"],
        },
        "code": "test_utc_every_day",
    }
    physical_cal = side_calendar_policy(
        calendar, delivery=True, observation=False, payment=False
    )
    cash_cal = side_calendar_policy(
        calendar, delivery=True, observation=False, payment=True
    )
    indexed_cash_cal = side_calendar_policy(
        calendar, delivery=True, observation=True, payment=True
    )

    def parcel_sql(
        command: dict[str, object],
        *,
        effective_at: str,
    ) -> dict[str, Any]:
        token = query(
            "SET SESSION AUTHORIZATION preview_authenticator;"
            "SELECT security.issue_context('https://preview.invalid','trader','human_interactive',"
            f"'{tenant}','{workspace}',NULL,'preview_runtime',60);"
        )
        encoded = json.dumps(command).replace("'", "''")
        return json.loads(
            query(
                "SET SESSION AUTHORIZATION preview_runtime;BEGIN;"
                f"SELECT security.use_context('{token}');"
                f"SELECT security.record_crude_parcel_command('{catalog}','{uuid4()}','{command['kind']}',"
                f"'{encoded}'::jsonb,NULL,'{effective_at}',"
                f"security.resolve_operation_context('{catalog}','2021-01-15',NULL))::text;COMMIT;"
            )
        )

    day = "2021-01-15"
    fixed_replay_req: dict[str, Any]
    fixed_replay_out: dict[str, Any]
    indexed_replay_req: dict[str, Any]
    indexed_replay_out: dict[str, Any]

    with (
        pre_release_reader(query),
        owned_preview_api(query, manifest, dotnet, with_fake_provider=False) as (
            url,
            _,
            _,
        ),
    ):
        client = PreviewClient(url)
        client.bootstrap()
        client.call("profile", {"profile": "trader"})
        ws = client.call("workspace")
        b_frame = example_frame(client, "2020-12-18T16:00:00Z", ws)
        n_frame = example_frame(client, day + "T08:00:00Z", ws)
        booking_ctx = {
            "snapshotId": b_frame["id"],
            "convention": "physical_crude_fixed_volume_v1",
            "knowledgeMode": "current",
        }
        native_ctx = {
            "snapshotId": n_frame["id"],
            "convention": "physical_crude_fixed_volume_v1",
            "knowledgeMode": "current",
        }
        crude_cat = client.call("crude/catalog", booking_ctx)
        assignment = crude_cat["assignments"][0]
        profile = crude_cat["profiles"][0]

        def book_fixed(direction: str, quantity: str, price: str) -> str:
            return str(
                client.call(
                    "crude/book",
                    {
                        **booking_ctx,
                        **parties,
                        "operationId": str(uuid4()),
                        "bookId": book_id,
                        "definitionRevisionId": assignment["definitionRevisionId"],
                        "assignmentCode": assignment["code"],
                        "profile": profile["code"],
                        "quantityBasis": profile["quantityBasis"],
                        "tolerance": profile["tolerance"],
                        "discounting": profile["discounting"],
                        "direction": direction,
                        "quantity": quantity,
                        "deliveryFrom": "2021-01-01T00:00:00Z",
                        "deliveryTo": "2021-02-01T00:00:00Z",
                        "paymentAt": "2021-02-01T00:00:00Z",
                        "fixedPrice": price,
                        "considerationDirection": "pay"
                        if direction == "receive"
                        else "receive",
                        "handlingFee": None,
                        "handlingFeeDirection": None,
                        "handlingFeePaymentAt": None,
                        "deliveryCalendarPolicy": physical_cal,
                        "considerationCalendarPolicy": cash_cal,
                        "feeCalendarPolicy": None,
                    },
                )["tradeId"]
            )

        fixed_buy = book_fixed("receive", "10000", "70")
        fixed_sell = book_fixed("deliver", "4000", "80")

        # Create D533 parcel + allocation plan at 0491 and link fixed receipt + allocation + dispatch!
        p_create = parcel_sql(
            {
                "kind": "create",
                "parcelKey": "SYNTHETIC-0491-FULL",
                "transportMode": "pipeline",
                "legalEntityId": parties["legalEntityId"],
                "legalEntityRevision": parties["legalEntityRevision"],
                "deliveryReferenceCatalogId": point["catalog_id"],
                "deliveryReferenceRevisionId": point["revision_id"],
                "commodityCode": point["commodity_code"],
                "gradeCode": point["grade_code"],
                "originFacilityCode": point["facility_code"],
                "originCustodyPointCode": point["custody_point_code"],
                "destinationFacilityCode": point["facility_code"],
                "destinationCustodyPointCode": point["custody_point_code"],
                "stage": "planned",
                "liftingFrom": "2021-01-15T00:00:00Z",
                "liftingTo": "2021-01-15T23:00:00Z",
                "quantity": "10000",
                "carrierReference": "SYNTHETIC-0491-BATCH",
                "discrepancyTolerancePercent": None,
                "evidence": "Synthetic 0491 fulfilled parcel",
            },
            effective_at="2021-01-15T07:00:00Z",
        )
        parcel_id = str(p_create["outcome"]["parcelId"])
        p_alloc = parcel_sql(
            {
                "kind": "allocate",
                "parcelId": parcel_id,
                "expectedStateVersion": p_create["outcome"]["stateVersion"],
                "expectedAllocationPlanId": None,
                "lines": [
                    {
                        "role": "supply",
                        "custodySide": "origin",
                        "tradeId": fixed_buy,
                        "tradeRevision": 1,
                        "quantity": "10000",
                    },
                    {
                        "role": "sale",
                        "custodySide": "destination",
                        "tradeId": fixed_sell,
                        "tradeRevision": 1,
                        "quantity": "4000",
                    },
                    {
                        "role": "owned_inventory",
                        "custodySide": "destination",
                        "tradeId": None,
                        "tradeRevision": None,
                        "quantity": "6000",
                    },
                ],
                "evidence": "Synthetic 0491 parcel allocation plan",
            },
            effective_at="2021-01-15T07:01:00Z",
        )
        plan_id = str(p_alloc["outcome"]["allocationPlanId"])

        def native_fixed(
            kind: str, fields: dict[str, Any], at_str: str
        ) -> tuple[dict[str, Any], dict[str, Any]]:
            st = client.call(
                "crude/operations/read",
                {"context": native_ctx, "tradeId": fixed_buy},
            )
            body = {
                "context": native_ctx,
                "tradeId": fixed_buy,
                "expectedRevision": st["head"]["revision"],
                "expectedVersion": st["version"],
                "operationId": str(uuid4()),
                "businessKey": "SYNTHETIC-0491-" + uuid4().hex,
                "profile": st["profile"],
                "effectiveAt": at_str,
                "evidence": "Synthetic 0491 fixed crude history",
                **fields,
            }
            if kind == "invoice":
                body["previewHash"] = client.call(
                    "crude/operations/invoice/preview", body
                )["previewHash"]
                return body, client.call("crude/operations/invoice/issue", body)
            return body, client.call("crude/operations/" + kind, body)

        _, rcpt = native_fixed(
            "receipt",
            {
                "quantity": "10000",
                "titleTransferred": True,
                "disposition": "owned_inventory",
                "saleTradeId": None,
                "saleRevision": None,
                "parcelAllocations": [{"planId": plan_id, "ordinal": 1}],
            },
            "2021-01-15T07:02:00Z",
        )
        receipt_id = str(rcpt["eventId"])
        _, alloc = native_fixed(
            "allocation",
            {
                "receiptId": receipt_id,
                "quantity": "4000",
                "saleTradeId": fixed_sell,
                "saleRevision": 1,
                "parcelAllocations": [{"planId": plan_id, "ordinal": 2}],
            },
            "2021-01-15T07:03:00Z",
        )
        native_fixed(
            "dispatch",
            {
                "receiptId": receipt_id,
                "allocationId": str(alloc["eventId"]),
                "quantity": "4000",
                "titleTransferred": True,
            },
            "2021-01-15T07:04:00Z",
        )
        _, inv1 = native_fixed(
            "invoice",
            {
                "receiptId": receipt_id,
                "component": "consideration",
                "decimalPlaces": 2,
                "roundingPolicy": "crude_cumulative_receipt_cash_v1",
            },
            "2021-01-15T07:05:00Z",
        )
        inv1_id = str(inv1["eventId"])
        _, pmt1 = native_fixed(
            "payment",
            {"invoiceId": inv1_id, "amount": "500000", "direction": "pay"},
            "2021-01-15T07:06:00Z",
        )

        # Book an indexed crude trade and record receipt, provisional determination, document and payment at 0491.
        def source_ref(name: str) -> dict[str, Any]:
            row = next(
                s for s in crude_cat["assessment"]["sources"] if s["curve"] == name
            )
            return {k: row[k] for k in ("curve", "contractId", "seriesId")}

        clock_ref = next(
            s["reference"]
            for s in crude_cat["assessment"]["clocks"]
            if s["reference"]["code"] == "test_utc"
        )
        indexed_trade = str(
            client.call(
                "crude/book",
                {
                    **booking_ctx,
                    **parties,
                    "operationId": str(uuid4()),
                    "bookId": book_id,
                    "definitionRevisionId": assignment["definitionRevisionId"],
                    "assignmentCode": assignment["code"],
                    "profile": "physical_crude_monthly_assessment_v1",
                    "quantityBasis": profile["quantityBasis"],
                    "tolerance": profile["tolerance"],
                    "discounting": profile["discounting"],
                    "direction": "receive",
                    "quantity": "1000",
                    "deliveryFrom": "2021-01-01T00:00:00Z",
                    "deliveryTo": "2021-02-01T00:00:00Z",
                    "paymentAt": "2021-02-05T00:00:00Z",
                    "fixedPrice": None,
                    "considerationDirection": "pay",
                    "handlingFee": None,
                    "handlingFeeDirection": None,
                    "handlingFeePaymentAt": None,
                    "deliveryCalendarPolicy": physical_cal,
                    "considerationCalendarPolicy": indexed_cash_cal,
                    "feeCalendarPolicy": None,
                    "assessment": {
                        "pricingMonth": "2021-01-01",
                        "publicationClock": clock_ref,
                        "publicationTime": "12:00",
                        "assessment": source_ref("synthetic_crude_assessment"),
                        "forecasts": [
                            {
                                "day": f"2021-01-{d:02d}",
                                "source": source_ref("synthetic_crude_forecast"),
                            }
                            for d in range(1, 32)
                        ],
                        "differential": "2",
                        "provisionalPrice": "75",
                        "provisionalDueAt": "2021-02-02T00:00:00Z",
                    },
                },
            )["tradeId"]
        )
        indexed_bus = {
            "convention": "facility_business_date_end_utc_v1",
            "effectiveOn": day,
            "knowledgeMode": "current",
            "retained": None,
        }
        indexed_ver = 0

        def indexed_op(
            kind: str, fields: dict[str, Any], at_str: str
        ) -> tuple[dict[str, Any], dict[str, Any]]:
            nonlocal indexed_ver
            req = {
                "context": indexed_bus,
                "tradeId": indexed_trade,
                "expectedRevision": 1,
                "expectedVersion": indexed_ver,
                "operationId": str(uuid4()),
                "businessKey": "SYNTHETIC-0491-IDX-" + kind,
                "profile": "crude_indexed_receipt_cash_v1",
                "effectiveAt": at_str,
                "evidence": "Synthetic 0491 indexed crude history",
                **fields,
            }
            preview = client.call(f"crude/indexed/{kind}/preview", req)
            req["previewHash"] = preview["previewHash"]
            out = client.call(f"crude/indexed/{kind}", req)
            indexed_ver += 1
            return req, out

        _, idx_rcpt = indexed_op(
            "receipt",
            {"quantity": "1000", "titleTransferred": True},
            "2021-01-15T07:07:00Z",
        )
        _, idx_det = indexed_op(
            "determination",
            {
                "receiptId": idx_rcpt["eventId"],
                "stage": "provisional",
                "dueAt": "2021-02-02T00:00:00Z",
            },
            "2021-01-15T07:08:00Z",
        )
        indexed_op(
            "document",
            {"determinationIds": [idx_det["eventId"]], "adjusts": []},
            "2021-01-15T07:09:00Z",
        )

        # Capture an older knowledge cutoff BEFORE payment reversal, invoice void/reissue, and indexed payment!
        early_known_at = str(
            client.call(
                "date-schedules/context",
                {"effectiveOn": day, "mode": "current"},
            )["context"]["knownAt"]
        )
        # Ensure subsequent writes land at a strictly later DB clock instant than early_known_at.
        assert query(
            f"SELECT clock_timestamp() > '{early_known_at}'::timestamptz;"
        ) == "t" or query(
            f"SELECT pg_sleep(0.01), clock_timestamp() > '{early_known_at}'::timestamptz;"
        ).endswith("|t")

        native_fixed(
            "payment/reverse",
            {
                "paymentId": str(pmt1["eventId"]),
                "reversalPolicy": "crude_record_correction_v1",
            },
            "2021-01-15T07:10:00Z",
        )
        native_fixed(
            "invoice/void",
            {"invoiceId": inv1_id, "reversalPolicy": "crude_record_correction_v1"},
            "2021-01-15T07:11:00Z",
        )
        fixed_replay_req, fixed_replay_out = native_fixed(
            "invoice",
            {
                "receiptId": receipt_id,
                "component": "consideration",
                "decimalPlaces": 2,
                "roundingPolicy": "crude_cumulative_receipt_cash_v1",
            },
            "2021-01-15T07:12:00Z",
        )
        indexed_replay_req, indexed_replay_out = indexed_op(
            "payment",
            {"determinationId": idx_det["eventId"], "amount": "-60000"},
            "2021-01-15T07:13:00Z",
        )

    # At 0491 the official trade relations in trading are views over trading_ledger.
    preserved_tables: list[str] = json.loads(
        query("""
            SELECT jsonb_agg(format('%I.%I',schemaname,tablename) ORDER BY schemaname,tablename)::text
            FROM pg_tables
            WHERE (schemaname='trading' AND (starts_with(tablename,'crude_') OR tablename IN
                ('sides','side_schedules','side_schedule_programs','publications','knowledge_receipts')))
               OR (schemaname='trading_ledger' AND tablename IN
                ('trades','trade_instruments','trade_revisions','crude_trade_revisions'));
        """)
    )
    required_ledger = {
        "trading_ledger.trades",
        "trading_ledger.trade_instruments",
        "trading_ledger.trade_revisions",
        "trading_ledger.crude_trade_revisions",
    }
    assert required_ledger.issubset(preserved_tables), required_ledger.difference(
        preserved_tables
    )

    def snapshot_all(*, before_upgrade: bool) -> dict[str, str]:
        snapshots = {}
        for table in preserved_tables:
            row = "to_jsonb(t)"
            if before_upgrade and table == "trading.crude_receipts":
                # Every old receipt must survive with exactly one new field, set to null.
                row += " || jsonb_build_object('late_acceptance', NULL)"
            snapshots[table] = query(
                f"SELECT coalesce(jsonb_agg({row} ORDER BY ({row})::text),'[]'::jsonb)::text "
                f"FROM {table} t WHERE catalog_id='{catalog}';"
            )
        return snapshots

    before_rows = snapshot_all(before_upgrade=True)
    for table in (
        "trading_ledger.trades",
        "trading_ledger.crude_trade_revisions",
        "trading.crude_parcel_commands",
        "trading.crude_receipts",
    ):
        assert before_rows[table] != "[]", f"Missing upgrade fixture rows in {table}"
    parcel_op_id = query(
        "SELECT operation_id::text FROM trading.crude_parcel_commands "
        f"WHERE(catalog_id,parcel_id,command_kind)=('{catalog}','{parcel_id}','allocate') "
        "ORDER BY operation_id LIMIT 1;"
    )
    assert parcel_op_id

    # Apply EVERY migration after 0491 through HEAD (0492, 0522, 0532, 0536, 0537, ...).
    migrations_dir = Path(__file__).resolve().parents[1] / "db/migrations"
    post_0491 = sorted(
        path
        for path in migrations_dir.glob("*.sql")
        if int(path.name.split("_", 1)[0]) > 491
    )
    applied_prefixes = {path.name.split("_", 1)[0] for path in post_0491}
    for required in ("0492", "0522", "0532", "0536", "0537"):
        assert required in applied_prefixes, (required, applied_prefixes)
    for migration in post_0491:
        query(migration.read_text())

    assert query("SELECT count(*) FROM trading.crude_releases;") == "0"
    after_rows = snapshot_all(before_upgrade=False)
    for table, expected_json in before_rows.items():
        assert after_rows[table] == expected_json, (
            f"0491-to-HEAD upgrade mutated {table}"
        )

    # Every accounting.* table and enrollment/dispatch participation table must have zero invented rows.
    accounting_tables: list[str] = json.loads(
        query(
            "SELECT coalesce(jsonb_agg(schemaname||'.'||tablename ORDER BY schemaname,tablename),'[]'::jsonb)::text "
            "FROM pg_tables WHERE schemaname='accounting' "
            "OR (schemaname='trading' AND tablename IN('crude_parcel_cost_enrollments','crude_parcel_cost_dispatches'));"
        )
    )
    assert "accounting.crude_cost_determinations" in accounting_tables
    assert "accounting.crude_freight_revisions" in accounting_tables
    for zero_table in accounting_tables:
        assert query(f"SELECT count(*) FROM {zero_table};") == "0", zero_table

    # Boot HEAD preview API and verify exact command replay, unenrolled parcel read,
    # current fixed balances, and exact historical knowledge-view replay at the 0491 cutoff!
    with owned_preview_api(query, manifest, dotnet, with_fake_provider=False) as (
        url,
        _,
        _,
    ):
        client = PreviewClient(url)
        client.bootstrap()
        client.call("profile", {"profile": "trader"})
        ws = client.call("workspace")
        n_frame = example_frame(client, day + "T08:00:00Z", ws)

        # Predecessor command recovery/replay on HEAD returns identical first outcomes across fixed, indexed and D533!
        assert (
            client.call(
                "crude/operations/status",
                {"operationId": fixed_replay_req["operationId"]},
            )
            == fixed_replay_out
        )
        assert (
            client.call("crude/indexed/payment", indexed_replay_req)
            == indexed_replay_out
        )

        # Upgraded D533 parcel reads cleanly at HEAD with zero auto-enrollment and retains command status!
        parcel_head = client.call(
            "crude/parcels/read",
            {
                "context": {
                    "effectiveOn": day,
                    "knowledgeMode": "current",
                    "retained": None,
                    "convention": "facility_business_date_end_utc_v1",
                },
                "parcelId": parcel_id,
            },
        )
        assert parcel_head["costStructure"]["enrolled"] is False
        parcel_status = client.call(
            "crude/parcels/status",
            {"ownerId": parcel_head["ownerId"], "operationId": parcel_op_id},
        )
        assert parcel_status["found"] is True, parcel_status
        assert parcel_status["outcome"]["allocationPlanId"] == plan_id, parcel_status

        # Current-knowledge fixed crude balances at HEAD reflect the post-reversal/reissue state exactly.
        cur_fixed = client.call(
            "crude/operations/read",
            {
                "context": {
                    "snapshotId": n_frame["id"],
                    "convention": "physical_crude_fixed_volume_v1",
                    "knowledgeMode": "current",
                },
                "tradeId": fixed_buy,
            },
        )
        assert cur_fixed["balances"]["dispatchedQuantity"] == "4000", cur_fixed[
            "balances"
        ]
        assert cur_fixed["balances"]["ownedInventoryQuantity"] == "6000", cur_fixed[
            "balances"
        ]
        assert cur_fixed["balances"]["cash"][0]["paid"] == "0", cur_fixed["balances"]
        assert cur_fixed["balances"]["cash"][0]["outstanding"] == "-700000", cur_fixed[
            "balances"
        ]

        # Historical knowledge-view replay at the older 0491 cutoff preserves exact pre-reversal fixed cash
        # (-500,000 paid, -200,000 outstanding) AND pre-payment indexed cash (0 paid, -75,000 outstanding)!
        retained_ctx = client.call(
            "date-schedules/context",
            {"effectiveOn": day, "knownAt": early_known_at, "mode": "at"},
        )["context"]
        old_fixed = client.call(
            "crude/operations/read",
            {
                "context": {
                    "snapshotId": n_frame["id"],
                    "convention": "physical_crude_fixed_volume_v1",
                    "knowledgeMode": "retained",
                    "contextId": retained_ctx["contextId"],
                },
                "tradeId": fixed_buy,
            },
        )
        assert old_fixed["balances"]["cash"][0]["paid"] == "-500000", old_fixed[
            "balances"
        ]
        assert old_fixed["balances"]["cash"][0]["outstanding"] == "-200000", old_fixed[
            "balances"
        ]
        hist_header = client.call(
            "market/context",
            {
                "effectiveOn": day,
                "knownAt": early_known_at,
                "mode": "at",
                "selection": "latest_correction",
            },
        )["context"]
        try:
            old_indexed = client.call(
                "crude/indexed/read",
                {
                    "context": {
                        "convention": "facility_business_date_end_utc_v1",
                        "effectiveOn": day,
                        "knowledgeMode": "retained",
                        "retained": hist_header,
                    },
                    "tradeId": indexed_trade,
                },
            )
            assert old_indexed["cash"]["paid"] == "0"
            assert old_indexed["cash"]["payable"] == "-75000"
            assert old_indexed["state"]["cashPayments"] == [], old_indexed["state"]
        finally:
            client.call("market/current", {})
        cur_indexed = client.call(
            "crude/indexed/read",
            {
                "context": {
                    "convention": "facility_business_date_end_utc_v1",
                    "effectiveOn": day,
                    "knowledgeMode": "current",
                    "retained": None,
                },
                "tradeId": indexed_trade,
            },
        )
        assert cur_indexed["cash"]["paid"] == "-60000"
        assert cur_indexed["cash"]["payable"] == "-15000"
        assert len(cur_indexed["state"]["cashPayments"]) == 1, cur_indexed["state"]
        assert cur_indexed["state"]["cashPayments"][0]["amount"] == "-60000"

    print(
        f"PASS F6 full populated 0491-to-HEAD ({len(post_0491)} migrations) upgrade: "
        "exact D533 fulfillments, fixed crude, indexed crude, command replay and older knowledge views preserved with zero auto-enrollment",
        flush=True,
    )
