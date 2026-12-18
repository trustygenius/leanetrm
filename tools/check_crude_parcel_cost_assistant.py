"""Live HTTP/DB assistant E2E qualification on dated crude_parcels pages and cost operations."""

from __future__ import annotations

import json
import time
from collections.abc import Callable
from typing import Any
from uuid import uuid4

from assistant_context import Contexts
from assistant_fixture import Fixture
from fake_model_provider import FakeProvider, Trap, recording, stream, tool_use
from preview_client import PreviewClient, initial_frame

Query = Callable[[str], str]


def _operation(
    code: str, body: object = None, parameters: dict[str, str] | None = None
) -> dict[str, str]:
    """Encode an assistant page-operation tool payload."""
    return {
        "operation": code,
        "inputJson": json.dumps({"body": body, "parameters": parameters or {}}),
    }


def _panel(
    parcel_id: str | None,
    *,
    business_date: str | None = "2021-01-15",
) -> dict[str, Any]:
    """Build a dated (or deliberately undated) crude_parcels composite page report."""
    entry: dict[str, Any] = {
        "panelId": "main",
        "kind": "crude_parcels",
        "selection": {} if parcel_id is None else {"parcelId": parcel_id},
    }
    if business_date is not None:
        entry["businessDate"] = business_date
    return {"panels": [entry], "focusedPanelId": "main"}


def run_checks(
    url: str,
    query: Query,
    manifest: dict[str, object],
    fake: FakeProvider,
    proxy_trap: Trap | None,
    report: dict[str, Any],
) -> None:
    """Qualify live HTTP/DB assistant discovery, reads, previews, proposals, approvals and refusals on crude_parcels."""
    day = "2021-01-15"
    parcel = str(report["parcel"])
    det_id = str(report["determinationId"])
    stmt_id = str(report["statementId"])
    business = {
        "effectiveOn": day,
        "knowledgeMode": "current",
        "retained": None,
        "convention": "facility_business_date_end_utc_v1",
    }

    def client(profile: str) -> PreviewClient:
        c = PreviewClient(url)
        c.bootstrap()
        c.call("profile", {"profile": profile})
        return c

    admin = client("admin")
    trader = client("trader")
    editor = client("editor")
    risk = client("risk")

    stamp = uuid4().hex[:8]
    contexts = Contexts(query, manifest)
    fixture = Fixture(
        admin, query, manifest, contexts.administrator, stamp, "crude parcel costs"
    )
    fixture.qualify()
    identifier = "synthetic-crude-costs-" + stamp
    model = fixture.model(identifier)
    agent = fixture.publish(
        fixture.save(
            fixture.create("crude parcel costs"),
            model,
            tools=[
                "read_workspace_page",
                "discover_page_operations",
                "read_page_operation",
                "propose_page_action",
                "navigate",
            ],
            roles=["trader", "risk_analyst", "market_data_editor"],
        )
    )
    for actor in (trader, editor, risk):
        actor.call(
            "assistant/grants/grant",
            {"operationId": str(uuid4()), "agentId": agent["id"], "version": 1},
        )

    trader_owner = str(
        trader.call("crude/parcels/directory", {"context": business})["ownerId"]
    )
    risk_owner = str(
        risk.call("crude/parcels/directory", {"context": business})["ownerId"]
    )

    def last_results(handler: Any) -> list[dict[str, Any]]:
        return [
            json.loads(part["content"])
            for part in json.loads(handler.body)["messages"][-1]["content"]
            if part["type"] == "tool_result"
        ]

    def ask(
        caller: PreviewClient,
        steps: list[Any],
        *,
        page_report: dict[str, Any] | None = None,
        knowledge: dict[str, Any] | None = None,
        refused: str | None = None,
    ) -> tuple[dict[str, Any], list[dict[str, Any]]]:
        start = len(fake.received)
        for index, step in enumerate(steps):

            def reply(handler: Any, n: int = index, current_step: Any = step) -> None:
                rows = [] if n == 0 else last_results(handler)
                tool, data = (
                    current_step(rows) if callable(current_step) else current_step
                )
                stream(tool_use(identifier, [(str(n), tool, data)]))(handler)

            fake.respond(reply)
        if refused is None:
            fake.respond(
                stream(
                    recording(identifier, text="Synthetic reviewed parcel cost result.")
                )
            )
        turn = caller.call(
            "assistant/turns/ask",
            {
                "operationId": str(uuid4()),
                "conversationId": None,
                "agentId": agent["id"],
                "version": 1,
                "question": "Inspect the selected crude parcel and prepare any reviewed cost action.",
                "pageReport": page_report or _panel(parcel),
                "knowledge": knowledge
                or {"mode": "current", "contextId": None, "frameId": None},
            },
        )["turn"]
        deadline = time.monotonic() + 40
        while turn["state"] not in ("completed", "failed", "cancelled", "interrupted"):
            assert time.monotonic() < deadline, turn
            time.sleep(0.05)
            turn = caller.call(
                f"assistant/conversations/{turn['conversationId']}?after=0"
            )["turns"][0]
        assert not fake.script, (
            f"Unconsumed fake responses left in queue: {len(fake.script)}"
        )
        if refused is not None:
            assert turn["state"] == "failed", turn
            assert turn["outcome"] == refused, turn
            assert turn["hidden"] == refused, turn
            assert turn["answer"] == "", turn
            return turn, []
        assert turn["state"] == "completed", turn
        calls = [json.loads(r["body"]) for r in fake.received[start:]]
        results = [
            json.loads(part["content"])
            for call in calls[1:]
            for part in call["messages"][-1]["content"]
            if part["type"] == "tool_result"
        ]
        return turn, results

    # 1. Undated and framed crude_parcels page reports are refused at turn submission with structured codes.
    undated_err = trader.call(
        "assistant/turns/ask",
        {
            "operationId": str(uuid4()),
            "conversationId": None,
            "agentId": agent["id"],
            "version": 1,
            "question": "Undated crude parcels refusal check.",
            "pageReport": _panel(parcel, business_date=None),
            "knowledge": {"mode": "current", "contextId": None, "frameId": None},
        },
        expected=(400, 422),
    )
    assert undated_err.get("code"), undated_err
    frame_id = initial_frame(trader.call("workspace"), "2020-12-18")["id"]
    framed_err = trader.call(
        "assistant/turns/ask",
        {
            "operationId": str(uuid4()),
            "conversationId": None,
            "agentId": agent["id"],
            "version": 1,
            "question": "Framed crude parcels refusal check.",
            "pageReport": _panel(parcel),
            "knowledge": {"mode": "current", "contextId": None, "frameId": frame_id},
        },
        expected=(400, 422),
    )
    assert framed_err.get("code"), framed_err

    # 2. Authorized trader: read_workspace_page, discover, workspace/assessment/statement/preview reads,
    # wrong-date refusal, navigate refusal, and reviewed retain_statement proposal + authorize + retry!
    captured_cert: list[dict[str, Any]] = []
    retain_op_id = str(uuid4())
    retain_request = {
        "context": business,
        "ownerId": trader_owner,
        "operationId": retain_op_id,
        "effectiveAt": "2021-01-15T07:59:30Z",
        "command": {
            "kind": "retain_statement",
            "parcelId": parcel,
            "determinationId": det_id,
            "evidence": "Synthetic assistant reviewed retained statement",
        },
    }

    def read_cost_ws(rows: list[dict[str, Any]]) -> tuple[str, dict[str, str]]:
        cert = rows[0]["context"]
        captured_cert.append(cert)
        return "read_page_operation", _operation(
            "crude.parcels.cost-scope.workspace_v1",
            {
                "context": {**business, "knowledgeMode": "retained", "retained": cert},
                "parcelId": parcel,
            },
        )

    def read_cost_assessment(_rows: list[dict[str, Any]]) -> tuple[str, dict[str, str]]:
        cert = captured_cert[0]
        return "read_page_operation", _operation(
            "crude.parcels.cost-scope.assessment_v1",
            {
                "context": {**business, "knowledgeMode": "retained", "retained": cert},
                "parcelId": parcel,
            },
        )

    def read_cost_statement(_rows: list[dict[str, Any]]) -> tuple[str, dict[str, str]]:
        cert = captured_cert[0]
        return "read_page_operation", _operation(
            "crude.parcels.cost-scope.statement_v1",
            {
                "context": {**business, "knowledgeMode": "retained", "retained": cert},
                "parcelId": parcel,
                "statementId": stmt_id,
            },
        )

    def preview_retain(_rows: list[dict[str, Any]]) -> tuple[str, dict[str, str]]:
        return "read_page_operation", _operation(
            "crude.parcels.cost-scope.preview_v1",
            retain_request,
        )

    def wrong_date_ws(_rows: list[dict[str, Any]]) -> tuple[str, dict[str, str]]:
        cert = captured_cert[0]
        return "read_page_operation", _operation(
            "crude.parcels.cost-scope.workspace_v1",
            {
                "context": {
                    "effectiveOn": "2021-01-16",
                    "knowledgeMode": "retained",
                    "retained": cert,
                    "convention": "facility_business_date_end_utc_v1",
                },
                "parcelId": parcel,
            },
        )

    ws_before = trader.call(
        "crude/parcels/cost-scope/workspace",
        {"context": business, "parcelId": parcel},
    )
    stmts_before = int(ws_before["parcel"]["statementsTotal"])

    turn, results = ask(
        trader,
        [
            ("read_workspace_page", {"page": "crude_parcels"}),
            read_cost_ws,
            read_cost_assessment,
            read_cost_statement,
            preview_retain,
            wrong_date_ws,
            ("navigate", {"page": "gas_setup", "target": None}),
            (
                "discover_page_operations",
                {"page": "crude_parcels", "panelId": None, "operation": None},
            ),
        ],
    )
    assert turn["context"]["frameId"] is None, turn
    assert "target" not in results[0], results[0]
    assert results[0]["directory"]["operation"] == "crude.parcels.read_v1"
    assert results[0]["directory"]["data"]["parcel"]["id"] == parcel
    assert results[1]["data"]["parcel"]["enrolled"] is True
    assert results[1]["data"]["parcel"]["receiptQuantity"] == "100000"
    assert results[2]["data"]["accepted"]["assessment"]["total"] == "7100000"
    assert results[2]["data"]["accepted"]["assessment"]["remainingCost"] == "1775000"
    assert results[3]["data"]["assessment"]["total"] == "7100000"
    assert results[4]["data"]["assessment"]["total"] == "7100000", results[4]
    assert results[5]["code"] == "operation_context_mismatch", results[5]
    assert results[6]["code"] == "page_selection_unavailable", results[6]
    trader_ops = {op["id"] for op in results[7]["operations"]}
    for required_op in (
        "crude.parcels.read_v1",
        "crude.parcels.record_v1",
        "crude.parcels.cost-scope.workspace_v1",
        "crude.parcels.cost-scope.assessment_v1",
        "crude.parcels.cost-scope.statement_v1",
        "crude.parcels.cost-scope.preview_v1",
        "crude.parcels.cost-scope.record_v1",
    ):
        assert required_op in trader_ops, (required_op, trader_ops)

    # Propose retain_statement, verify read-only before approval, review, authorize, and replay!
    prop_turn, prop_results = ask(
        trader,
        [
            (
                "propose_page_action",
                _operation("crude.parcels.cost-scope.record_v1", retain_request),
            )
        ],
    )
    assert prop_results[0]["status"] == "awaiting_user_approval", prop_results[0]
    assert (
        trader.call(
            "crude/parcels/cost-scope/workspace",
            {"context": business, "parcelId": parcel},
        )["parcel"]["statementsTotal"]
        == stmts_before
    ), "Proposal mutated retained statements before human approval"
    ref = {"turnId": prop_turn["id"], "step": 1}
    review = trader.call("assistant/actions/review", ref)
    assert review["operation"] == "crude.parcels.cost-scope.record_v1", review
    assert (
        trader.call(
            "crude/parcels/cost-scope/workspace",
            {"context": business, "parcelId": parcel},
        )["parcel"]["statementsTotal"]
        == stmts_before
    ), "Review mutated retained statements before human approval"
    authorized = trader.call("assistant/actions/authorize", ref)
    assert authorized["kind"] == "retain_statement"
    assert authorized["statementId"]
    assert trader.call("assistant/actions/authorize", ref) == authorized, (
        "Authorizing the same proposal twice did not return first outcome"
    )
    ws_after = trader.call(
        "crude/parcels/cost-scope/workspace",
        {"context": business, "parcelId": parcel},
    )
    assert int(ws_after["parcel"]["statementsTotal"]) == stmts_before + 1

    # 3. Historical retained knowledge view preserves earlier statement count and refuses preview/proposal.
    trader.call(
        f"assistant/turns/{turn['id']}/view", {"selection": "latest_correction"}
    )
    try:
        hist_cert = captured_cert[0]
        _, hist_results = ask(
            trader,
            [
                (
                    "read_page_operation",
                    _operation(
                        "crude.parcels.cost-scope.workspace_v1",
                        {
                            "context": {
                                **business,
                                "knowledgeMode": "retained",
                                "retained": hist_cert,
                            },
                            "parcelId": parcel,
                        },
                    ),
                ),
                (
                    "read_page_operation",
                    _operation(
                        "crude.parcels.cost-scope.preview_v1",
                        {**retain_request, "operationId": str(uuid4())},
                    ),
                ),
                (
                    "propose_page_action",
                    _operation(
                        "crude.parcels.cost-scope.record_v1",
                        {**retain_request, "operationId": str(uuid4())},
                    ),
                ),
            ],
            knowledge={
                "mode": "retained",
                "contextId": turn["context"]["contextId"],
                "frameId": None,
            },
        )
        assert int(hist_results[0]["data"]["parcel"]["statementsTotal"]) == stmts_before
        assert hist_results[1]["code"] == "historical_read_only", hist_results[1]
        assert hist_results[2]["code"] in (
            "power_historical",
            "historical_read_only",
        ), hist_results[2]
    finally:
        trader.call("market/current", {})

    # 4. Native operator `editor` (NO ReadParcelCosts): sees native parcel only, zero cost-scope discovery,
    # and direct cost-scope reads and action proposals fail closed with access_changed without leaking financial figures.
    _, ed_results = ask(
        editor,
        [
            ("read_workspace_page", {"page": "crude_parcels"}),
            (
                "discover_page_operations",
                {"page": "crude_parcels", "panelId": None, "operation": None},
            ),
        ],
    )
    assert ed_results[0]["directory"]["data"]["parcel"]["id"] == parcel
    ed_ops = {op["id"] for op in ed_results[1]["operations"]}
    assert "crude.parcels.read_v1" in ed_ops
    assert not any("cost-scope" in op for op in ed_ops), ed_ops

    def editor_cost_ws(rows: list[dict[str, Any]]) -> tuple[str, dict[str, str]]:
        cert = rows[0]["context"]
        return "read_page_operation", _operation(
            "crude.parcels.cost-scope.workspace_v1",
            {
                "context": {**business, "knowledgeMode": "retained", "retained": cert},
                "parcelId": parcel,
            },
        )

    def editor_cost_ass(rows: list[dict[str, Any]]) -> tuple[str, dict[str, str]]:
        cert = rows[0]["context"]
        return "read_page_operation", _operation(
            "crude.parcels.cost-scope.assessment_v1",
            {
                "context": {**business, "knowledgeMode": "retained", "retained": cert},
                "parcelId": parcel,
            },
        )

    ed_retain = {
        "context": business,
        "ownerId": risk_owner,
        "operationId": str(uuid4()),
        "effectiveAt": "2021-01-15T07:59:32Z",
        "command": {
            "kind": "retain_statement",
            "parcelId": parcel,
            "determinationId": det_id,
            "evidence": "Native editor without ReadParcelCosts refusal",
        },
    }
    ed_ws_denied, _ = ask(
        editor,
        [("read_workspace_page", {"page": "crude_parcels"}), editor_cost_ws],
        refused="access_changed",
    )
    ed_ass_denied, _ = ask(
        editor,
        [("read_workspace_page", {"page": "crude_parcels"}), editor_cost_ass],
        refused="access_changed",
    )
    _, ed_prop_results = ask(
        editor,
        [
            ("read_workspace_page", {"page": "crude_parcels"}),
            (
                "propose_page_action",
                _operation("crude.parcels.cost-scope.record_v1", ed_retain),
            ),
        ],
    )
    assert (
        ed_prop_results[1].get("status") != "awaiting_user_approval"
        and ed_prop_results[1]["code"] == "access_denied"
    ), ed_prop_results[1]
    assert "7100000" not in json.dumps(ed_ws_denied)
    assert "7100000" not in json.dumps(ed_ass_denied)
    assert "7100000" not in json.dumps(ed_prop_results)

    # 5. Cost reader `risk` (has ReadParcelCosts, NO RecordParcelCosts): reads workspace & assessment,
    # and RecordParcelCosts preview & proposal fail closed with access_denied!
    risk_retain = {
        "context": business,
        "ownerId": risk_owner,
        "operationId": str(uuid4()),
        "effectiveAt": "2021-01-15T07:59:35Z",
        "command": {
            "kind": "retain_statement",
            "parcelId": parcel,
            "determinationId": det_id,
            "evidence": "Risk reader without RecordParcelCosts refusal",
        },
    }

    risk_cert: list[dict[str, Any]] = []

    def risk_read_ws(rows: list[dict[str, Any]]) -> tuple[str, dict[str, str]]:
        cert = rows[0]["context"]
        risk_cert.clear()
        risk_cert.append(cert)
        return "read_page_operation", _operation(
            "crude.parcels.cost-scope.workspace_v1",
            {
                "context": {**business, "knowledgeMode": "retained", "retained": cert},
                "parcelId": parcel,
            },
        )

    def risk_read_ass(_rows: list[dict[str, Any]]) -> tuple[str, dict[str, str]]:
        cert = risk_cert[0]
        return "read_page_operation", _operation(
            "crude.parcels.cost-scope.assessment_v1",
            {
                "context": {**business, "knowledgeMode": "retained", "retained": cert},
                "parcelId": parcel,
            },
        )

    def risk_preview_retain(_rows: list[dict[str, Any]]) -> tuple[str, dict[str, str]]:
        return "read_page_operation", _operation(
            "crude.parcels.cost-scope.preview_v1",
            risk_retain,
        )

    _, risk_results = ask(
        risk,
        [
            ("read_workspace_page", {"page": "crude_parcels"}),
            risk_read_ws,
            risk_read_ass,
            risk_preview_retain,
            (
                "propose_page_action",
                _operation("crude.parcels.cost-scope.record_v1", risk_retain),
            ),
        ],
    )
    assert risk_results[1]["data"]["parcel"]["enrolled"] is True
    assert risk_results[1]["data"]["capabilities"]["recordCosts"] is False
    assert risk_results[2]["data"]["accepted"]["assessment"]["total"] == "7100000", (
        risk_results[2]
    )
    assert (
        "data" not in risk_results[3] and risk_results[3]["code"] == "access_denied"
    ), risk_results[3]
    assert (
        risk_results[4].get("status") != "awaiting_user_approval"
        and risk_results[4]["code"] == "access_denied"
    ), risk_results[4]

    # 6. Reviewed page prompt on crude_parcels & zero proxy leakage.
    prompt_saved = admin.call(
        "settings/ai/page-prompts/save",
        {
            "operationId": str(uuid4()),
            "page": "crude_parcels",
            "expectedVersion": 0,
            "instructions": "Synthetic reviewed crude parcels and cost guidance. Report missing inputs and never fabricate costs.",
        },
    )
    assert prompt_saved["version"] == 1, prompt_saved
    if proxy_trap is not None:
        assert proxy_trap.connections == 0, (
            f"Unexpected proxy connections: {proxy_trap.connections}"
        )

    print(
        "PASS F6 live crude_parcels assistant E2E: dated turns, undated/framed refusals, "
        "cost-scope discovery/reads/previews, approved retain_statement + retry, historical read-only, "
        "editor non-disclosure and RecordParcelCosts refusal",
        flush=True,
    )
