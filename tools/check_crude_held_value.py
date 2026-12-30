"""A started crude trade keeps its value as its barrels move from the contract into store and out to a sale."""

from __future__ import annotations

from collections.abc import Callable
from fractions import Fraction
from uuid import uuid4

from preview_client import PreviewClient, initial_frame

NO_FEE = {
    "handlingFee": None,
    "handlingFeeDirection": None,
    "handlingFeePaymentAt": None,
    "feeCalendarPolicy": None,
}


class Desk:
    """One trader's crude book: book trades, record what happened to the barrels, read what they are worth."""

    def __init__(self, url: str, booked: dict) -> None:
        self.c = PreviewClient(url)
        self.c.bootstrap()
        self.c.call("profile", {"profile": "trader"})
        workspace = self.c.call("workspace")
        entry = {
            "snapshotId": initial_frame(workspace, "2020-12-18")["id"],
            "convention": "physical_crude_fixed_volume_v1",
            "knowledgeMode": "current",
        }
        self.frame = next(
            f["id"]
            for f in workspace["frames"]
            if f["id"] in workspace["initialFrameIds"]
            and f["at"].startswith("2021-01-15T08:00")
        )
        self.terms = self.c.call(
            "crude/editor", {"context": entry, "tradeId": booked["tradeId"]}
        )["terms"]
        books = self.c.call("crude/catalog", entry)["books"]
        self.book = next(b["id"] for b in books if b["id"] != self.terms["bookId"])
        self.keys = 0

    def trade(self, quantity: str, price: str, **changes: object) -> str:
        return self.c.call(
            "crude/book",
            {
                **self.terms,
                **NO_FEE,
                "operationId": str(uuid4()),
                "bookId": self.book,
                "quantity": quantity,
                "fixedPrice": price,
                "deliveryFrom": "2021-01-04T00:00:00Z",
                **changes,
            },
        )["tradeId"]

    def sell(self, quantity: str, price: str) -> str:
        return self.trade(
            quantity, price, direction="deliver", considerationDirection="receive"
        )

    def read(self, trade: str) -> dict:
        context = {
            "snapshotId": self.frame,
            "convention": "physical_crude_fixed_volume_v1",
            "knowledgeMode": "current",
        }
        return self.c.call(
            "crude/operations/read", {"context": context, "tradeId": trade}
        )

    def record(self, kind: str, trade: str, *, sale: bool = False, **facts: object) -> str:
        """Record one operating fact, in the order it is called, and return its id."""
        self.keys += 1
        body = {
            "context": {
                "snapshotId": self.frame,
                "convention": "physical_crude_fixed_volume_v1",
                "knowledgeMode": "current",
            },
            "tradeId": trade,
            "expectedRevision": 1,
            "expectedVersion": self.read(trade)["version"],
            "operationId": str(uuid4()),
            "businessKey": f"held-value-{self.keys}",
            "profile": "physical_crude_sale_cash_v1"
            if sale
            else "physical_crude_receipt_cash_v1",
            "effectiveAt": f"2021-01-05T12:{self.keys:02d}:00Z",
            "evidence": "Synthetic certified custody and cash evidence",
            **facts,
        }
        if kind == "invoice/issue":
            preview = self.c.call("crude/operations/invoice/preview", body)
            body["previewHash"] = preview["previewHash"]
        return self.c.call("crude/operations/" + kind, body)["eventId"]

    def receive(self, trade: str, quantity: str) -> str:
        return self.record(
            "receipt",
            trade,
            quantity=quantity,
            titleTransferred=True,
            disposition="owned_inventory",
            saleTradeId=None,
            saleRevision=None,
        )

    def pay(self, trade: str, amount: str, *, sale: bool = False, **source: str) -> None:
        """Invoice one certified quantity in full and settle it."""
        invoice = self.record(
            "invoice/issue",
            trade,
            sale=sale,
            component="consideration",
            decimalPlaces=2,
            roundingPolicy="crude_cumulative_receipt_cash_v1",
            **source,
        )
        self.record(
            "payment",
            trade,
            sale=sale,
            invoiceId=invoice,
            amount=amount,
            direction="receive" if sale else "pay",
        )

    def blotter(self, retained: str | None = None) -> dict:
        context = {
            "snapshotId": self.frame,
            "convention": "trading_workspace_v1",
            "knowledgeMode": "retained" if retained else "current",
        }
        if retained:
            context["contextId"] = retained
        view = {
            "mode": "pivot",
            "bookIds": [self.book],
            "portfolioIds": [],
            "groupBy": ["instrumentType"],
            "measures": ["presentValue"],
            "pivotConvention": "trading_blotter_totals_v1",
        }
        return self.c.call("trading/blotter", {"context": context, "view": view})


def parts(row: dict) -> dict[str, Fraction | str]:
    """Return each part's value, or the reason it has none."""
    return {
        p["part"]: p["unavailableReason"] or Fraction(p["presentValue"])
        for p in row["held"]["parts"]
    }


def run_checks(
    url: str,
    query: Callable[[str], str],
    manifest: dict,
    booked: dict,
    run_worker: Callable[[], object],
) -> None:
    """Follow one purchase and its sale from the first receipt to the last payment."""
    desk = Desk(url, booked)
    purchase = desk.trade("10000", "79")

    def held(trade: str = purchase, retained: str | None = None) -> dict:
        report = desk.blotter(retained)
        (row,) = [r for r in report["holdings"] if r["tradeId"] == trade]
        assert row["quantity"] == ("10000" if trade == purchase else "3000")
        return row

    before = desk.blotter()
    assert parts(held()) == {"undelivered": 10000}
    first = desk.receive(purchase, "4000")
    row = held()
    assert (row["held"]["accepted"], row["held"]["undelivered"]) == ("4000", "6000")
    assert parts(row)["undelivered"] == 6000
    assert parts(row)["accepted_cash"] == -316000
    # The earlier knowledge still shows every barrel on the contract.
    assert parts(held(retained=before["context"]["contextId"])) == {
        "undelivered": 10000
    }
    second = desk.receive(purchase, "6000")
    assert "undelivered" not in parts(held())
    assert parts(held())["accepted_cash"] == -790000
    desk.pay(purchase, "316000", receiptId=first)
    desk.pay(purchase, "474000", receiptId=second)
    assert parts(held())["accepted_cash"] == 0
    print("PASS crude held value: contract and unpaid cash follow receipts", flush=True)
    check_ended_window(desk, run_worker)


def check_ended_window(desk: Desk, run_worker: Callable[[], object]) -> None:
    """Ten barrels never arrived: the accepted barrels keep their value and the missing ones are named."""
    ended = desk.trade("10000", "79", deliveryTo="2021-01-10T00:00:00Z")
    desk.receive(ended, "9990")
    report = desk.blotter()
    (row,) = [r for r in report["holdings"] if r["tradeId"] == ended]
    assert parts(row) == {
        "undelivered": "crude_delivery_unresolved",
        "accepted_cash": -789210,
    }
    assert row["held"]["undelivered"] == "10" and row["unavailableReason"] is None
    assert row["incomplete"] is True and Fraction(row["presentValue"]) == -789210
    (group,) = report["groups"]
    assert group["incomplete"] is True, group
    # Risk runs the parts that have a value and says which one it left out.
    open_trade = desk.trade("1000", "79")
    desk.c.call("profile", {"profile": "risk"})
    scope = {
        "context": {
            "snapshotId": desk.frame,
            "convention": "trading_workspace_v1",
            "knowledgeMode": "current",
        },
        "bookIds": [desk.book],
        "portfolioIds": [],
        "tradeIds": [ended, open_trade],
    }
    catalog = desk.c.call("portfolio/risk/catalog", scope)
    (excluded,) = catalog["excludedPositions"]
    assert (excluded["tradeId"], excluded["instrumentType"], excluded["reason"]) == (
        ended,
        "physical_crude",
        "crude_delivery_unresolved",
    )
    desk.c.select_inputs(catalog["context"])
    run = {
        **scope,
        "context": {
            **scope["context"],
            "knowledgeMode": "retained",
            "contextId": catalog["context"]["contextId"],
        },
        "pricingPolicy": catalog["pricingPolicy"],
        "numericalPolicy": catalog["numericalPolicy"],
        "convention": catalog["convention"],
        "stress": [],
        "bumps": [
            {
                "factor": catalog["factors"][0]["factor"],
                "size": "1",
                "convention": catalog["bumpConvention"],
            }
        ],
    }
    live = desk.c.call("portfolio/risk", run)
    assert live["excludedPositions"] == catalog["excludedPositions"]
    (factor,) = live["factors"]
    values = {
        (p["tradeId"], p["instrumentType"]): (
            Fraction(p["values"]["base"]),
            Fraction(p["values"]["delta"]),
        )
        for p in factor["positions"]
    }
    # Unpaid fixed cash is worth its face value and no longer moves with the price.
    assert values == {
        (ended, "crude_accepted_cash"): (-789210, 0),
        (open_trade, "physical_crude"): (1000, 1000),
    }, values
    job = desk.c.call(
        "portfolio/risk/jobs", {"requestId": str(uuid4()), "request": run}
    )
    run_worker()
    replay = desk.c.call("portfolio/risk/jobs/" + job["id"])
    assert replay["state"] == "completed", replay.get("errorCode")
    assert replay["result"]["factors"] == live["factors"]
    assert replay["result"]["excludedPositions"] == catalog["excludedPositions"]
    desk.c.call("profile", {"profile": "trader"})
    print("PASS crude held value: an ended window keeps what was accepted", flush=True)
