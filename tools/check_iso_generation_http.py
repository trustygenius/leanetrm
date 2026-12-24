"""Synthetic PJM position and recorded-fact checks in an isolated PostgreSQL 19 preview."""

from __future__ import annotations

import argparse
import hashlib
from datetime import UTC, datetime, timedelta
from pathlib import Path
from typing import TYPE_CHECKING, Any
from uuid import uuid4

from benchmark_ppa_http import HttpFixture, terms
from check_iso_virtuals import TRADES_VIEW
from check_reference_editing import main as cluster
from crude_parcel_cost_f6_qualification import owned_preview_api
from interval_curve_fixture import HOLIDAYS
from interval_curve_fixture import prepare as curves
from ppa_bookings_fixture import prepare as bookings
from ppa_fixture import prepare as assets
from preview_client import PreviewClient, initial_frame
from preview_fixture import (
    CURRENCY,
    R,
    catalogue_fixture,
    fixture,
    trade_booking,
    trading_fixture,
)
from rate_curve_fixture import discount_default

if TYPE_CHECKING:
    from collections.abc import Callable

BOOK = "d1000000-0000-0000-0000-000000000001"
DAY = "2026-11-01"
START = "2026-11-01T04:00:00Z"
ROOT = "iso/generation/"


def synthetic(root: Path) -> tuple[str, str, str, dict[str, Any]]:
    """Use one exact reference revision for topology, interval definitions and assets."""
    ref, market, grants, manifest = bookings(*assets(*curves(*fixture(root))))
    market = market.replace(
        "UPDATE ref_data.revisions SET",
        f"""INSERT INTO ref_data.iso_markets VALUES
        ({R},'pjm','Synthetic PJM','synthetic_eastern','usd','test_power_quantity',
         'test_capacity_quantity','{HOLIDAYS}',60,5,NULL,'hourly_integrated_rt_lmp',
         'energy_congestion_loss',1,'congestion_component',true,'pro_rata_monthly','rpm',0.01);
        UPDATE ref_data.revisions SET""",
        1,
    )
    manifest["identityIssuer"] = "https://preview.invalid"
    return ref, market, grants, manifest


def check_http(url: str, query: Callable[[str], str], manifest: dict[str, Any]) -> None:
    """Book a resource, reject double claims and check the unpriced blotter."""
    ppa_fixture = HttpFixture(url, manifest, None)
    editor, trader = ppa_fixture.editor, ppa_fixture.client
    frame = initial_frame(trader.call("workspace"), "2020-12-18")["id"]
    # The booked PPA shares the blotter. Give it its own shape and forecast.
    ppa_fixture.load(60, "2031-11-01", "2031-12-01")
    market = {
        "isoReferenceCatalogId": manifest["referenceCatalogId"],
        "isoReferenceRevisionId": manifest["referenceRevisionId"],
        "isoMarketCode": "pjm",
    }
    network = editor.call(
        "iso/network-models/save",
        {
            **market,
            "requestId": str(uuid4()),
            "modelCode": "GEN_NETWORK",
            "effectiveFrom": "2020-01-01",
            "sourceCode": "fixture",
        },
    )
    editor.call(
        "iso/nodes/save",
        {
            "requestId": str(uuid4()),
            "networkModelId": network["id"],
            "nodes": [
                {
                    "nodeCode": "GEN_NODE",
                    "externalNodeId": "G1",
                    "displayName": "Synthetic generator",
                    "nodeKind": "generator",
                    "activeFrom": "2020-01-01",
                }
            ],
        },
    )
    node = query(
        "SELECT id FROM market_data.iso_pricing_nodes WHERE node_code='GEN_NODE';"
    )
    parties = trade_booking()
    account = editor.call(
        "iso/ftr/accounts/save",
        {
            **market,
            "requestId": str(uuid4()),
            "legalEntityId": parties["legalEntityId"],
            "legalEntityRevision": parties["legalEntityRevision"],
            "externalAccountId": "GEN_01",
            "displayName": "Synthetic generator",
            "accountRole": "generator",
            "effectiveFrom": "2020-01-01",
        },
    )

    def series(kind: str, minutes: int) -> str:
        return editor.call(
            "interval-series/define",
            {
                "requestId": str(uuid4()),
                "kind": kind,
                "code": "unit_" + kind,
                "name": "Generator " + kind,
                "clock": "synthetic_eastern",
                "intervalMinutes": minutes,
                "specification": "test_power_quantity"
                if kind == "metered_energy"
                else "test_capacity_quantity",
            },
        )["seriesId"]

    book = {
        **market,
        **parties,
        "requestId": str(uuid4()),
        "snapshotId": frame,
        "definitionRevisionId": manifest["revisionId"],
        "nodeId": node,
        "bookId": BOOK,
        "isoAccountId": account["accountId"],
        "resource": "test_hub_a",
        "operatorResource": "UNIT_1",
        "tradeDate": "2020-12-18",
        "deliveryFrom": "2026-11-01",
        "deliveryTo": "2027-03-16",
        "quantity": "1",
        "settlementPolicy": "iso_energy_two_settlement_v1",
        "measure": "total_lmp",
        "payment": {
            "frequency": "monthly",
            "rule": "days_after_period_end",
            "days": 3,
            "dayOfMonth": None,
            "dayBasis": "calendar_days",
            "shortMonth": None,
            "adjustment": "unadjusted",
            "calendar": None,
            "implementation": "monthly_payment_date_rules_v1",
        },
        "actualRule": {
            "version": "interval_actual_due_v1",
            "anchor": "interval_end",
            "offsetMinutes": 0,
        },
        "awardProfile": "da_award_flat_within_interval_v1",
        "meterGrid": "native_interval_meter_v1",
        "deadline": {"version": "meter_due_v1", "offsetMinutes": 60},
        "meterRange": "net_output_nonnegative_v1",
        "pendingRule": "gap_until_actual_v1",
        "expectedOutput": "instruction_else_award_capped_by_available_v1",
        "contractRule": "none",
        "mark": None,
        "awardSeries": series("da_award_power", 60),
        "instructionSeries": series("rt_dispatch_power", 5),
        "availableSeries": series("available_power", 5),
        "meterSeries": series("metered_energy", 5),
    }

    def ppa(at_unit: bool, status: int) -> None:
        agreement = terms(manifest, five=False)
        if at_unit:
            agreement["normalizationAssets"] = ["test_asset_a"]
            physical = agreement["memberships"][0]["side"]
            physical["location"] = "test_hub_a"
            physical["quantity"].update(sources=["test_asset_a_60"], stage="delivered")
        result = trader.call(
            "ppa/book",
            {
                "operationId": str(uuid4()),
                "snapshotId": frame,
                "tradeId": None,
                "expectedRevision": None,
                "bookId": BOOK,
                "boundaryAt": None,
                "coverageFrom": "2031-11-02T04:00:00Z",
                "coverageTo": "2031-11-03T05:00:00Z",
                "quantity": "80",
                "reason": "Synthetic booking",
                "memo": "",
                "booking": parties,
                "terms": agreement,
            },
            expected=status,
        )
        if status == 422:
            assert result["code"] == "iso_generation_ppa"

    ppa(False, 200)
    conflict = trader.call(
        ROOT + "book", {**book, "resource": "test_ppa_long_node_60"}, expected=422
    )
    assert conflict["code"] == "iso_generation_ppa", conflict
    for invalid in (
        {"quantity": "0.5"},
        {"isoMarketCode": "ercot"},
        {"mark": "local_gas", "contractRule": "operating_day_contract_v1"},
        {"instructionSeries": book["availableSeries"]},
        {"awardSeries": book["meterSeries"]},
    ):
        trader.call(ROOT + "book", {**book, **invalid}, expected=422)
    position = trader.call(ROOT + "book", book)
    assert trader.call(ROOT + "book", book) == position
    ppa(True, 422)
    trader.call(ROOT + "book", {**book, "requestId": str(uuid4())}, expected=409)
    trade = position["tradeId"]
    ws = trader.call(
        "trading/workspace",
        {
            "context": {
                "snapshotId": frame,
                "convention": "trading_workspace_v1",
                "knowledgeMode": "current",
            },
            "view": TRADES_VIEW,
            "summaries": [],
            "bookingCatalog": "directory",
        },
    )
    (row,) = [h for h in ws["blotter"]["holdings"] if h["tradeId"] == trade]
    assert (
        row["presentValue"] is None
        and row["unavailableReason"] == "iso_generation_unpriced"
    )
    check_facts(editor, trader, trade, query, manifest["workspaceId"])


def check_facts(
    editor: PreviewClient,
    trader: PreviewClient,
    trade: str,
    query: Callable[[str], str],
    workspace: str,
) -> None:
    """Check corrections, first outcomes and explicit native quantities."""

    def cutoff() -> str:
        return trader.call("interval-series")["knownAt"]

    def read(at: str | None = None) -> list[dict[str, Any]]:
        return trader.call(
            ROOT + "read",
            {"tradeId": trade, "operatingDate": DAY, "knownAt": at or cutoff()},
        )["intervals"]

    def command(kind: str, **fields: Any) -> dict[str, Any]:
        return {
            "requestId": str(uuid4()),
            "tradeId": trade,
            "operatingDate": DAY,
            "kind": kind,
            "reason": "Synthetic operating record",
            **fields,
        }

    def record(data: dict[str, Any], expected: int = 200) -> dict[str, Any]:
        return trader.call(ROOT + "record", data, expected=expected)

    def interval(kind: str, value: str | None) -> dict[str, Any]:
        return command(kind, intervals=[{"start": START, "value": value}])

    # RT-12. A missing award is distinct from an explicitly uncleared day.
    empty = cutoff()
    rows = read(empty)
    assert len(rows) == 300 and all(r["awardMw"] is None for r in rows)
    zero = command("award", notCleared=True)
    # The editor can import, the trader can amend. Neither alone can record.
    editor.call(ROOT + "record", zero, expected=403)
    record(zero, 403)
    query(f"""INSERT INTO security.role_grants
        SELECT gen_random_uuid(), t.principal_id, e.role_id, t.tenant_id, t.workspace_id,
               CURRENT_TIMESTAMP-interval '1 day', CURRENT_TIMESTAMP+interval '1 day', false
        FROM security.workspace_memberships t JOIN security.workspace_memberships u USING(tenant_id,workspace_id)
        JOIN security.role_grants e ON e.principal_id=u.principal_id
        WHERE t.workspace_id='{workspace}' AND t.login_handle='trader' AND u.login_handle='editor';""")
    trader.bootstrap()
    assert trader.call("interval-series")["canRevise"]
    assert record(zero)["intervals"] == 25
    assert (
        record({**zero, "requestId": str(uuid4()), "operatingDate": "2027-03-14"})[
            "intervals"
        ]
        == 23
    )
    assert all(r["awardMw"] == "0" for r in read())
    assert read(empty)[0]["awardMw"] is None

    # E2E-04 step 6. A repeat document leaves a receipt even if no value changed.
    first = datetime(2026, 11, 1, 4, tzinfo=UTC)
    csv = "start,occurrence,mw\n" + "".join(
        f"{(first + timedelta(hours=i)).isoformat()},{2 if i == 2 else 1},{480 if i == 0 else 0}\n"
        for i in range(25)
    )
    file = command("award", document=csv, operatorReference="CLEAR1")
    saved = record(file)
    assert saved["intervals"] == 1
    noop = {**file, "requestId": str(uuid4())}
    unchanged = record(noop)
    assert unchanged["intervals"] == 0 and saved["revision"] == unchanged["revision"]
    digest = hashlib.sha256(csv.encode("utf-8")).hexdigest()
    assert unchanged["documentSha256"] == saved["documentSha256"] == digest
    assert digest in query(
        f"SELECT reason FROM market_data.interval_series_revisions WHERE request_id='{file['requestId']}';"
    )
    assert (
        query(
            f"SELECT count(*) FROM trading.iso_generation_requests WHERE request_id='{noop['requestId']}' AND operator_reference='CLEAR1';"
        )
        == "1"
    )
    record({**file, "operatorReference": "another"}, 409)

    # RT-14, RT-11, E2E-04 steps 9 and 11. Instruction, output and outage are independent.
    record(interval("instruction", "420"))
    meter = interval("meter", "30")
    initial = record(meter)
    before = cutoff()
    row = read(before)[0]
    assert (
        row["awardMw"],
        row["instructionMw"],
        row["meterMwh"],
        row["expectedMw"],
        row["instructedMinusMeteredMwh"],
    ) == ("480", "420", "30", "420", "5")
    record(interval("available", "0"))
    record(interval("meter", "35"))
    assert record(meter) == initial
    assert read(before)[0] == row
    now = read()[0]
    assert now["expectedMw"] == "0" and now["meterMwh"] == "35"
    record(command("meter", intervals=[{"start": START}]), 422)
    record(command("meter", intervals=[]), 422)
    record(command("meter", intervals=[{"start": START, "value": "1"}] * 2), 422)
    assert read()[0] == now
    withdrawal = record(interval("meter", None))
    withdrawn = read()[0]
    assert (
        withdrawn["meterMwh"] is None and withdrawn["instructedMinusMeteredMwh"] is None
    )
    assert withdrawn["sources"]["meter"]["withdrawn"] is True
    assert withdrawn["sources"]["meter"]["revision"] == withdrawal["revision"]
    assert read(before)[0] == row
    record(interval("meter", "-1"), 422)
    record(interval("instruction", "-1"), 422)
    record(
        command("award", intervals=[{"start": "2026-11-01T04:05:00Z", "value": "1"}]),
        422,
    )
    record(interval("award", "400"))
    assert (
        record(noop) == unchanged
        and record(file) == saved
        and read()[0]["awardMw"] == "400"
    )
    print(
        "PASS PJM generation booking, location exclusions, RT-11, RT-12, RT-14 and E2E-04 generation facts"
    )


def main() -> None:
    """Launch the test against a fresh preview database."""
    parser = argparse.ArgumentParser()
    parser.add_argument("--pg-bin", required=True)
    parser.add_argument("--dotnet", type=Path, required=True)
    args = parser.parse_args()

    def exercise(query: Callable[[str], str], manifest: dict[str, Any]) -> None:
        catalog = manifest["catalogId"]
        # The synthetic market has one definition revision. Pin the PPA's
        # discount default in the same publication as the book directory.
        default = discount_default(
            catalog,
            str(uuid4()),
            manifest["revisionId"],
            R,
            CURRENCY,
            "interest_rates",
            1,
            "2020-01-01 00:00:00+00",
        )
        query(trading_fixture(catalog).removesuffix("COMMIT;") + default + "\nCOMMIT;")
        query(catalogue_fixture(manifest, manifest["identityIssuer"]))
        with owned_preview_api(query, manifest, args.dotnet) as (url, _, _):
            check_http(url, query, manifest)

    cluster(
        checks=exercise, fixture_factory=synthetic, arguments=["--pg-bin", args.pg_bin]
    )


if __name__ == "__main__":
    main()
