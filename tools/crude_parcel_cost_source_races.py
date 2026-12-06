"""Race native acquisition evidence against F3 adoption in an owned API fixture."""

from __future__ import annotations

import argparse
import json
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path
from threading import Barrier
from typing import Any
from uuid import uuid4

from check_admin_preview import run_checks as check_administration
from preview_client import PreviewClient, example_frame


def run_checks(url: str, report: dict[str, Any]) -> None:
    """Compete independent human sessions without changing the main S1 parcel."""
    day = "2021-01-15"
    business = {
        "effectiveOn": day,
        "knowledgeMode": "current",
        "retained": None,
        "convention": "facility_business_date_end_utc_v1",
    }
    parcel = report["earlyParcel"]
    receipt = report["preEnrollmentReceipt"]
    clients = [PreviewClient(url), PreviewClient(url)]
    contexts: list[dict[str, object]] = []
    for client in clients:
        client.bootstrap()
        client.call("profile", {"profile": "trader"})
        frame = example_frame(client, day + "T08:00:00Z")
        contexts.append(
            {
                "snapshotId": frame["id"],
                "convention": "physical_crude_fixed_volume_v1",
                "knowledgeMode": "current",
            }
        )
    finance, native = clients
    detail = finance.call(
        "crude/parcels/read", {"context": business, "parcelId": parcel}
    )
    plan = next(
        row
        for row in detail["allocationPlans"]
        if row["id"] == detail["currentAllocationPlanId"]
    )
    trade = next(row["tradeId"] for row in plan["lines"] if row["role"] == "supply")
    owner = detail["ownerId"]
    minute = 32

    def instant() -> str:
        """Advance within the explicitly selected synthetic operating business day."""
        nonlocal minute
        minute += 1
        assert minute < 60
        return f"{day}T07:{minute:02}:00Z"

    def assessment() -> dict[str, Any]:
        """Read the complete current early-parcel assessment from its owning API."""
        return finance.call(
            "crude/parcels/cost-scope/assessment",
            {"context": business, "parcelId": parcel},
        )

    def native_body(at: str, fields: dict[str, object]) -> dict[str, Any]:
        """Prepare a native command from its own current revision and context."""
        state = native.call(
            "crude/operations/read", {"context": contexts[1], "tradeId": trade}
        )
        return {
            "context": contexts[1],
            "tradeId": trade,
            "expectedRevision": state["head"]["revision"],
            "expectedVersion": state["version"],
            "operationId": str(uuid4()),
            "businessKey": "SYNTHETIC-F3-RACE-" + uuid4().hex,
            "profile": state["profile"],
            "effectiveAt": at,
            "evidence": "Synthetic native acquisition race",
            **fields,
        }

    def issue_body(at: str) -> dict[str, Any]:
        """Preview an equal replacement acquisition invoice before either racer runs."""
        body = native_body(
            at,
            {
                "receiptId": receipt,
                "component": "consideration",
                "decimalPlaces": 2,
                "roundingPolicy": "crude_cumulative_receipt_cash_v1",
            },
        )
        preview = native.call("crude/operations/invoice/preview", body)
        assert preview["amount"] == "70"
        return body | {"previewHash": preview["previewHash"]}

    outcomes: list[str] = []

    def compete(
        label: str,
        at: str,
        route: str,
        source_kind: str,
        invoice_id: str | None,
        native_command: dict[str, Any],
    ) -> dict[str, Any]:
        """Race source adoption against native issue/void and verify either legal order."""
        current = assessment()
        cost_command = {
            "context": business,
            "ownerId": owner,
            "operationId": str(uuid4()),
            "effectiveAt": at,
            "command": {
                "kind": "adopt_acquisition",
                "parcelId": parcel,
                "planId": plan["id"],
                "expectedHeadId": current["headId"],
                "sourceVersion": current["sourceVersion"],
                "previousEvidenceId": current["input"]["acquisitionEvidenceId"],
                "sourceKind": source_kind,
                "invoiceId": invoice_id,
                "goodsCoverage": "goods_only_v1",
                "evidence": "Synthetic " + label,
            },
        }
        preview = finance.call("crude/parcels/cost-scope/preview", cost_command)
        assert preview["assessment"]["total"] == "70"
        assert assessment()["headId"] == current["headId"]
        start = Barrier(2)

        def cost() -> tuple[int, dict[str, Any]]:
            """Submit the reviewed financial command in its independent session."""
            start.wait(timeout=10)
            result = finance.call(
                "crude/parcels/cost-scope/record", cost_command, expected=(200, 409)
            )
            assert finance.last_status is not None
            return int(finance.last_status), result

        def physical() -> dict[str, Any]:
            """Require the native command to remain permitted without finance checks."""
            start.wait(timeout=10)
            return native.call("crude/operations/" + route, native_command)

        with ThreadPoolExecutor(max_workers=2) as pool:
            cost_future = pool.submit(cost)
            native_future = pool.submit(physical)
            status, result = cost_future.result(timeout=30)
            native_result = native_future.result(timeout=30)
        if status == 409:
            assert result["code"] == "crude_cost_stale", result
            outcomes.append("native-first")
        else:
            assert result["assessment"]["total"] == "70"
            assert result["assessment"] == preview["assessment"]
            assert (
                finance.call("crude/parcels/cost-scope/record", cost_command) == result
            )
            outcomes.append("cost-first")
        assert native.call("crude/operations/" + route, native_command) == native_result
        after = assessment()
        assert not after["current"], (
            "A native evidence change left accepted finance current"
        )
        assert not after["assessment"]["complete"]
        assert after["assessment"]["total"] is None, (
            "A stale evidence source became a successful cost"
        )
        if status == 409:
            assert after["headId"] == current["headId"], (
                "Refused adoption created a determination"
            )
            assert (
                after["input"]["acquisitionEvidenceId"]
                == current["input"]["acquisitionEvidenceId"]
            )
            status_result = finance.call(
                "crude/parcels/cost-scope/status",
                {
                    "context": business,
                    "ownerId": owner,
                    "operationId": cost_command["operationId"],
                },
            )
            assert not status_result["found"], (
                "Refused race retained a successful command receipt"
            )
        else:
            assert after["headId"] == result["determinationId"]
        return native_result

    invoice = report["preEnrollmentInvoice"]
    for cycle in range(2):
        if cycle:
            invoice = native.call(
                "crude/operations/invoice/issue", issue_body(instant())
            )["eventId"]
        at = instant()
        compete(
            f"invoice adoption versus void {cycle}",
            at,
            "invoice/void",
            "invoice",
            invoice,
            native_body(
                at,
                {"invoiceId": invoice, "reversalPolicy": "crude_record_correction_v1"},
            ),
        )
        at = instant()
        replacement = compete(
            f"receipt repair versus equal reissue {cycle}",
            at,
            "invoice/issue",
            "receipt",
            None,
            issue_body(at),
        )["eventId"]
        assert assessment()["input"]["activeInvoiceIds"] == [replacement]
        at = instant()
        compete(
            f"replacement confirmation versus void {cycle}",
            at,
            "invoice/void",
            "invoice",
            replacement,
            native_body(
                at,
                {
                    "invoiceId": replacement,
                    "reversalPolicy": "crude_record_correction_v1",
                },
            ),
        )
        assert assessment()["input"]["activeInvoiceIds"] == []
    print(
        "PASS six independent invoice/adoption, equal-reissue/repair and replacement-void races: "
        + ", ".join(outcomes),
        flush=True,
    )


def main() -> None:
    """Use only the caller's live loopback preview and synthetic fixture report."""
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("url")
    parser.add_argument("report", type=Path)
    args = parser.parse_args()
    run_checks(args.url, json.loads(args.report.read_text()))

    def check(label: str, condition: bool = True) -> None:
        """Require the installed-role HTTP contract in the same owned fixture."""
        assert condition, label

    check_administration(lambda: PreviewClient(args.url), check)
    print(
        "PASS installed role catalog and human/agent administration boundaries over HTTP",
        flush=True,
    )


if __name__ == "__main__":
    main()
