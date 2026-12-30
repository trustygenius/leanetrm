"""Changes that wait for a second person (D654), through the running application, as each signed-in person."""

from collections.abc import Callable, Generator
from contextlib import contextmanager
from typing import Any
from uuid import uuid4

from check_role_conflicts import Accounts, SignedIn
from preview_client import PreviewClient, initial_frame
from preview_fixture import futures_brokers, trade_booking
from synthetic_side_calendars import all_dates_policy

SEND = {"X-OpenETRM-Trade-Change": "send-for-approval"}


def passed(text: str) -> None:
    """Say what a check showed."""
    print("PASS trade changes, application: " + text, flush=True)


def opened(url: str, profile: str) -> PreviewClient:
    """Return a new session signed in as this profile."""
    client = PreviewClient(url)
    client.bootstrap()
    client.call("profile", {"profile": profile})
    return client


class Approvals:
    """An access administrator who sets the rule, and the person who approves under it."""

    def __init__(self, url: str) -> None:
        """Create the approver's account."""
        self.url = url
        session = opened(url, "admin")
        self.administrator = SignedIn(session, "admin")
        login = "change_approver_" + uuid4().hex[:8]
        Accounts(self.administrator).create(login, ["trade_change_approver"])
        self.approver = SignedIn(session, login)

    def policy(self) -> dict[str, Any]:
        """Return the rule in force."""
        directory = self.administrator.call("settings/operating-policies")
        return next(
            p["current"] for p in directory["policies"] if p["kind"] == "trade_changes"
        )

    def rule(self, second_person: int, free_hours: int = 0) -> None:
        """Save the rule."""
        request = {
            "operationId": str(uuid4()),
            "kind": "trade_changes",
            "expectedVersion": self.policy()["version"],
            "values": {"secondPerson": second_person, "freeHours": free_hours},
        }
        self.administrator.call("settings/operating-policies", request)

    def listed(self, client: Any, operation: str) -> dict[str, Any]:
        """Return one proposal as this person's page lists it."""
        proposals = client.call("trade-changes")["proposals"]
        return next(p for p in proposals if p["operationId"] == operation)

    def decide(
        self, client: Any, operation: str, decision: str, note: str = "", **options: Any
    ) -> dict[str, Any]:
        """Decide a proposal as this person."""
        request = {"operationId": operation, "decision": decision, "note": note}
        return client.call("trade-changes/decide", request, **options)

    def carry(
        self,
        trader: PreviewClient,
        path: str,
        body: dict[str, Any],
        versions: Callable[[], int],
    ) -> dict[str, Any]:
        """Take one change from its refusal to its one saved version, sending the approved request from another session."""
        operation = body.get("operationId") or body["requestId"]
        before = versions()
        refused = trader.call(path, body, expected=409)
        assert refused["code"] == "trade_change_needs_approval", refused
        sent = trader.call(path, body, headers=SEND, expected=202)
        assert sent["operationId"] == operation and sent["changes"]["values"], sent
        assert trader.call(path, body, headers=SEND, expected=202) == sent
        assert versions() == before
        own = self.decide(trader, operation, "approved", expected=403)
        assert own["code"] == "access_denied", own
        waiting = self.listed(self.approver, operation)
        assert (waiting["state"], waiting["mine"], waiting["command"]) == (
            "waiting",
            False,
            None,
        ), waiting
        self.decide(self.approver, operation, "approved")
        # The trader comes back in a new session, where the same market close has another identity. The request names it.
        again = opened(self.url, "trader")
        command = self.listed(again, operation)["command"]
        request = command["body"]
        assert command == {"path": path, "body": request}, command
        saved = again.call(path, request)
        outcome = {k: v for k, v in saved.items() if k != "replayed"}
        # Sending a saved request for approval returns its outcome too, and asks nobody.
        for headers in ({}, SEND):
            repeated = again.call(path, request, headers=headers)
            assert {k: v for k, v in repeated.items() if k != "replayed"} == outcome
        assert versions() == before + 1
        assert self.listed(self.approver, operation)["state"] == "saved"
        return saved


@contextmanager
def approving(url: str) -> Generator[Approvals]:
    """Require a second person for as long as the checks inside run."""
    approvals = Approvals(url)
    approvals.rule(1)
    try:
        yield approvals
    finally:
        approvals.rule(0)


def monthly(days: int) -> dict[str, Any]:
    """Return a payment so many days after each month."""
    return {
        "frequency": "monthly",
        "rule": "days_after_period_end",
        "days": days,
        "dayOfMonth": None,
        "dayBasis": "calendar_days",
        "shortMonth": None,
        "adjustment": "unadjusted",
        "calendar": None,
        "implementation": "monthly_payment_date_rules_v1",
    }


def swap_terms(book: str, index: dict[str, Any]) -> dict[str, Any]:
    """Return a one-month swap on this index of the catalog, fixed against floating."""
    month = {
        "currency": index["currencyCode"],
        "deliveryFrom": "2021-01-01",
        "deliveryTo": "2021-02-01",
    }
    return {
        **trade_booking(),
        "bookId": book,
        "definitionRevisionId": index["definitionRevisionId"],
        "commodity": index["commodity"],
        "quantity": "100",
        "fixedCoefficient": "-1",
        "discounting": False,
        "fixed": {
            **month,
            "calendarPolicy": all_dates_policy(observation=False),
            "price": "3",
            "paymentSchedule": monthly(18),
        },
        "floating": {
            **month,
            "calendarPolicy": all_dates_policy(observation=True),
            "curve": index["curve"],
            "index": index["index"],
            "paymentSchedule": monthly(18),
            "resetFrequency": "monthly",
            "averagingMethod": "none",
            "spread": "0",
            "settlement": {
                "mode": "curve_target",
                "index": None,
                "projectionPolicy": None,
            },
        },
    }


def run_checks(url: str, query: Callable[[str], str]) -> None:
    """Change a futures trade and a swap with the rule off, then on."""
    trader = opened(url, "trader")
    frame = initial_frame(trader.call("workspace"), "2020-12-18")
    context = {
        "snapshotId": frame["id"],
        "convention": "contract_lot_execution_pnl_v2",
        "knowledgeMode": "current",
    }
    catalog = trader.call("futures/catalog", context)
    contract = next(
        k for k in catalog["contracts"] if k["deliveryFrom"] == "2021-01-01"
    )
    book = catalog["books"][0]["id"]
    booking = {
        **context,
        **trade_booking(),
        **futures_brokers(trade_booking()),
        "bookId": book,
        "curve": contract["curve"],
        "contractId": contract["id"],
        "definitionRevisionId": contract["definitionRevisionId"],
        "lots": "1",
        "executionPrice": "2.9",
    }

    def booked() -> str:
        request = {**booking, "operationId": str(uuid4())}
        return trader.call("futures/book", request)["tradeId"]

    def change(trade: str, **terms: object) -> dict[str, Any]:
        return {
            **booking,
            "operationId": str(uuid4()),
            "tradeId": trade,
            "expectedRevision": 1,
            "effectiveAt": frame["at"],
            "reason": "Synthetic correction",
            "amendmentConvention": "unprocessed_futures_booking_amendment_v1",
            "lots": "2",
            **terms,
        }

    def versions(table: str, trade: str) -> Callable[[], int]:
        return lambda: int(
            query(f"SELECT count(*) FROM trading.{table} WHERE trade_id='{trade}';")
        )

    approvals = Approvals(url)
    assert approvals.policy()["values"] == {"secondPerson": 0, "freeHours": 0}
    trade = booked()
    assert trader.call("futures/amend", change(trade))["revision"] == 2
    # Asked for approval while nobody has to give it, the change is saved.
    asked = change(trade, expectedRevision=2, lots="3")
    assert trader.call("futures/amend", asked, headers=SEND)["revision"] == 3
    assert not trader.call("trade-changes")["proposals"]
    passed("off until an access administrator turns it on, as it is in a new workspace")

    turn_on = {
        "operationId": str(uuid4()),
        "kind": "trade_changes",
        "expectedVersion": approvals.policy()["version"],
        "values": {"secondPerson": 1, "freeHours": 0},
    }
    for client in (trader, approvals.approver):
        client.call("settings/operating-policies", turn_on, expected=403)
    approvals.rule(1)
    passed("a trader and an approver cannot change the rule")

    trade = booked()
    saved = approvals.carry(
        trader,
        "futures/amend",
        change(trade),
        versions("trade_revisions", trade),
    )
    assert saved["revision"] == 2
    passed(
        "a futures change waits, is approved, and is saved once from another session"
    )

    trade = booked()
    memo = change(trade, lots="1", memo="Synthetic memo")
    assert trader.call("futures/amend", memo)["revision"] == 2
    passed("a memo needs nobody")

    refusals(approvals, trader, change, booked)

    swap_context = {**context, "convention": "independent_side_financial_swap_v2"}
    indices = trader.call("swaps/catalog", swap_context)["indices"]
    index = next(i for i in indices if i["curve"] == "base_forward")
    terms = {**swap_terms(book, index), **swap_context}
    swap = trader.call("swaps/book", {**terms, "operationId": str(uuid4())})["tradeId"]
    larger = {
        **terms,
        "operationId": str(uuid4()),
        "tradeId": swap,
        "expectedRevision": 1,
        "effectiveAt": frame["at"],
        "reason": "Synthetic correction",
        "quantity": "200",
    }
    approvals.carry(
        trader, "swaps/amend", larger, versions("swap_trade_revisions", swap)
    )
    listed = approvals.listed(approvals.approver, larger["operationId"])
    assert listed["changes"] == {
        "values": [{"path": ["quantity"], "from": "100", "to": "200"}],
        "others": 0,
        "replacesEarlier": False,
    }, listed["changes"]
    passed("a swap change waits too, and the approver reads the one value that changes")
    agreements(
        approvals,
        trader,
        query,
        {**larger, "effectiveAt": frame["at"]},
        versions("swap_trade_revisions", swap),
    )
    approvals.rule(0)


def agreements(
    approvals: Approvals,
    trader: PreviewClient,
    query: Callable[[str], str],
    saved: dict[str, Any],
    versions: Callable[[], int],
) -> None:
    """Moving a trade to another agreement is a change, whatever the request itself says."""
    late = {
        **saved,
        "operationId": str(uuid4()),
        "expectedRevision": 2,
        "quantity": "300",
    }
    trader.call("swaps/amend", late, headers=SEND, expected=202)
    approvals.decide(approvals.approver, late["operationId"], "approved")
    first = trade_booking()
    other = query(
        "INSERT INTO desk.agreements SELECT catalog_id,gen_random_uuid(),'approval_swap_master',1,legal_entity_id,legal_entity_revision,"
        "counterparty_id,counterparty_revision,'Synthetic approval master',agreement_type,ARRAY['financial_swap'],clock_timestamp(),NULL,"
        "'executed',procedure,provisions,filename,digest,actor_id,publication_order,sha256(convert_to('approval_swap_master','UTF8'))"
        " FROM desk.agreements WHERE 'financial_swap'=ANY(products) AND revision=1"
        f" AND (legal_entity_id,counterparty_id)=('{first['legalEntityId']}','{first['counterpartyId']}') LIMIT 1 RETURNING id;"
    ).strip()
    moved = {
        **saved,
        "operationId": str(uuid4()),
        "expectedRevision": 2,
        "memo": "Synthetic memo",
    }

    def choose(operation: str) -> None:
        trader.call("desk/choose", {"operationId": operation, "agreementId": other})

    # Chosen after the approval, the other agreement is not what was approved.
    choose(late["operationId"])
    refused = trader.call("swaps/amend", late, expected=409)
    assert refused["code"] == "trade_change_needs_approval", refused
    choose(moved["operationId"])
    approvals.carry(trader, "swaps/amend", moved, versions)
    listed = approvals.listed(approvals.approver, moved["operationId"])
    changes = {v["path"][0]: v["to"] for v in listed["changes"]["values"]}
    assert changes == {"agreementId": other, "memo": "Synthetic memo"}, listed
    assert listed["names"][other] == "Synthetic approval master", listed["names"]

    # A revision of the agreement is another record of the same name, so the approver reads its number.
    revise = (
        "INSERT INTO desk.agreements SELECT catalog_id,gen_random_uuid(),code,{number},legal_entity_id,legal_entity_revision,counterparty_id,"
        "counterparty_revision,name,agreement_type,products,clock_timestamp(),NULL,'{status}',procedure,provisions,filename,digest,actor_id,"
        "publication_order,sha256(convert_to('approval_swap_master {note}','UTF8')) FROM desk.agreements"
    )
    other = query(
        f"{revise.format(number=2, status='executed', note='revised')} WHERE id='{other}' RETURNING id;"
    ).strip()
    larger = {
        **moved,
        "operationId": str(uuid4()),
        "expectedRevision": 3,
        "quantity": "300",
    }
    choose(larger["operationId"])
    approvals.carry(trader, "swaps/amend", larger, versions)
    listed = approvals.listed(approvals.approver, larger["operationId"])
    changes = {v["path"][0]: v["to"] for v in listed["changes"]["values"]}
    assert changes == {
        "agreementId": other,
        "agreementRevision": "2",
        "quantity": "300",
    }, listed
    query(
        f"{revise.format(number=3, status='terminated', note='ended')} WHERE id='{other}';"
    )
    passed("a trade moves to another agreement only with approval, a memo or not")


def refusals(
    approvals: Approvals,
    trader: PreviewClient,
    change: Callable[..., dict[str, Any]],
    booked: Callable[[], str],
) -> None:
    """Refuse what the rule does not allow, and a header that asks for something else."""
    first = change(booked())
    operation = first["operationId"]
    trader.call("futures/amend", first, headers=SEND, expected=202)
    trader.call("trade-changes/decide", {"operationId": operation}, expected=400)
    empty = approvals.decide(
        approvals.approver, operation, "rejected", " ", expected=422
    )
    assert empty["code"] == "trade_change_decision_input", empty
    approvals.decide(approvals.approver, operation, "rejected", "Wrong lots")
    late = approvals.decide(approvals.approver, operation, "approved", expected=409)
    assert late["code"] == "trade_change_decided", late
    assert approvals.listed(trader, operation)["note"] == "Wrong lots"
    refused = trader.call("futures/amend", first, expected=409)
    assert refused["code"] == "trade_change_needs_approval", refused
    decided = trader.call("futures/amend", first, headers=SEND, expected=409)
    assert decided["code"] == "trade_change_decided", decided

    second = change(booked())
    trader.call("futures/amend", second, headers=SEND, expected=202)
    approvals.decide(trader, second["operationId"], "withdrawn")
    approvals.decide(
        approvals.approver, second["operationId"], "approved", expected=409
    )

    third = change(booked())
    trader.call("futures/amend", third, headers=SEND, expected=202)
    approvals.decide(approvals.approver, third["operationId"], "approved")
    for other in ({"lots": "5"}, {"executionPrice": "2.95"}, {"reason": "Another"}):
        refused = trader.call("futures/amend", {**third, **other}, expected=409)
        assert refused["code"] == "trade_change_needs_approval", refused
    passed("rejected, withdrawn and altered changes are refused")

    invalid = change(booked(), lots="0.5")
    wrong = trader.call("futures/amend", invalid, headers=SEND, expected=422)
    assert wrong["code"].startswith("futures_"), wrong
    for path, body, header in (
        ("futures/amend", third, {"X-OpenETRM-Trade-Change": "skip"}),
        ("futures/amend-preview", third, SEND),
    ):
        answer = trader.call(path, body, headers=header, expected=422)
        assert answer["code"] == "trade_change_input", answer
    for name in ("viewer", "risk"):
        opened(approvals.url, name).call("trade-changes", expected=403)
    passed("the list is closed to others, and the header does nothing else")
