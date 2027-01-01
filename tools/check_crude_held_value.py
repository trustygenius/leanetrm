"""A started crude trade keeps its value as its barrels move from the contract into store and out to a sale."""

from __future__ import annotations

import json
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


RECEIPT = {
    "titleTransferred": True,
    "disposition": "owned_inventory",
    "saleTradeId": None,
    "saleRevision": None,
}
SALE = {"profile": "physical_crude_sale_cash_v1"}


class Desk:
    """One trader's crude book: book trades, record what happened to the barrels, read what they are worth."""

    def __init__(self, url: str, booked: dict) -> None:
        """Sign in as a trader and take the terms of an existing trade into another book."""
        self.c = PreviewClient(url)
        self.c.bootstrap()
        self.c.call("profile", {"profile": "trader"})
        workspace = self.c.call("workspace")
        entry = {
            "snapshotId": initial_frame(workspace, "2020-12-18")["id"],
            "convention": "physical_crude_fixed_volume_v1",
            "knowledgeMode": "current",
        }
        self.frame, self.later = (
            next(
                f["id"]
                for f in workspace["frames"]
                if f["id"] in workspace["initialFrameIds"] and f["at"].startswith(at)
            )
            for at in ("2021-01-15T08:00", "2021-01-31T08:00")
        )
        self.terms = self.c.call(
            "crude/editor", {"context": entry, "tradeId": booked["tradeId"]}
        )["terms"]
        books = self.c.call("crude/catalog", entry)["books"]
        self.book = next(b["id"] for b in books if b["id"] != self.terms["bookId"])
        self.keys = 0

    def trade(self, quantity: str, price: str, **changes: object) -> str:
        """Book a fixed-price purchase, or whatever its changed terms make of it."""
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

    def sell(self, quantity: str, price: str, **changes: object) -> str:
        """Book a fixed-price sale of the same grade at the same tank."""
        sale = {"direction": "deliver", "considerationDirection": "receive"}
        return self.trade(quantity, price, **(sale | changes))

    def row(self, trade: str, retained: dict | None = None) -> dict:
        """Read one trade's row in the Blotter."""
        report = self.blotter(retained)
        return next(r for r in report["holdings"] if r["tradeId"] == trade)

    def read(self, trade: str) -> dict:
        """Read what has been recorded against one trade."""
        return self.c.call(
            "crude/operations/read", {"context": self.now(), "tradeId": trade}
        )

    def attempt(self, kind: str, trade: str, **facts: object) -> dict:
        """Prepare one operating fact, in the order it is called."""
        self.keys += 1
        body = {
            "context": self.now(),
            "tradeId": trade,
            "expectedRevision": 1,
            "expectedVersion": self.read(trade)["version"],
            "operationId": str(uuid4()),
            "businessKey": f"held-value-{self.keys}",
            "profile": "physical_crude_receipt_cash_v1",
            "effectiveAt": f"2021-01-05T{12 + self.keys // 60}:{self.keys % 60:02d}:00Z",
            "evidence": "Synthetic certified custody and cash evidence",
            **facts,
        }
        if kind == "invoice/issue":
            preview = self.c.call("crude/operations/invoice/preview", body)
            body["previewHash"] = preview["previewHash"]
        return body

    def record(self, kind: str, trade: str, **facts: object) -> str:
        """Record one operating fact and return its id."""
        body = self.attempt(kind, trade, **facts)
        return self.c.call("crude/operations/" + kind, body)["eventId"]

    def receive(self, trade: str, quantity: str, **late: object) -> str:
        """Take certified barrels into store."""
        return self.record("receipt", trade, **RECEIPT, quantity=quantity, **late)

    def release(self, trade: str, key: str, quantity: str, **changes: object) -> dict:
        """Prepare the end of an obligation for barrels that never moved."""
        return {
            "context": self.now(),
            "tradeId": trade,
            "expectedRevision": 1,
            "expectedVersion": self.read(trade)["version"],
            "operationId": str(uuid4()),
            "businessKey": key,
            "profile": "physical_crude_receipt_cash_v1",
            "effectiveAt": "2021-01-12T09:00:00Z",
            "evidence": "Synthetic signed release, no compensation either way",
            "quantity": quantity,
            "policy": "crude_release_without_compensation_v1",
            **changes,
        }

    def pay(
        self, trade: str, amount: str, *, sale: bool = False, **source: str
    ) -> None:
        """Invoice one certified quantity in full and settle it."""
        profile = SALE if sale else {}
        invoice = self.record(
            "invoice/issue",
            trade,
            component="consideration",
            decimalPlaces=2,
            roundingPolicy="crude_cumulative_receipt_cash_v1",
            **source,
            **profile,
        )
        self.record(
            "payment",
            trade,
            invoiceId=invoice,
            amount=amount,
            direction="receive" if sale else "pay",
            **profile,
        )

    def inventory(self, frame: str | None = None, book: str | None = None) -> dict:
        """Read the barrels one book has in store and the price that values them."""
        books = [book or self.book]
        report = self.c.call(
            "crude/inventory/read",
            {"context": self.now(frame), "bookIds": books, "portfolioIds": []},
        )
        (place,) = report["places"]
        return {**report, "place": place}

    def now(self, frame: str | None = None) -> dict:
        """Return the working view of one close."""
        return {
            "snapshotId": frame or self.frame,
            "convention": "physical_crude_fixed_volume_v1",
            "knowledgeMode": "current",
        }

    def choice(
        self, month: str, at: str, frame: str | None = None, book: str | None = None
    ) -> dict:
        """Name one published month for everything in store, replacing whatever the desk knows now."""
        place = self.inventory(frame, book)["place"]
        option = next(o for o in place["options"] if o["deliveryFrom"] == month)
        return {
            "context": self.now(frame),
            "operationId": str(uuid4()),
            "bookId": place["place"]["book"],
            "deliveryCatalogId": place["place"]["deliveryCatalog"],
            "gradeCode": place["place"]["grade"],
            "facilityCode": place["place"]["facility"],
            "custodyPointCode": place["place"]["custodyPoint"],
            "definitionRevisionId": option["definitionRevisionId"],
            "assignmentCode": option["assignmentCode"],
            "contractId": option["contractId"],
            "effectiveAt": at,
            "expectedPreviousId": place["price"] and place["price"]["id"],
            "expectedQuantity": place["quantity"],
            "evidence": "Synthetic valuation committee choice",
        }

    def blotter(
        self,
        retained: dict | None = None,
        frame: str | None = None,
        book: str | None = None,
    ) -> dict:
        """Read a book now, at a later close, or exactly as an earlier read knew it."""
        context = {
            "snapshotId": frame or self.frame,
            "convention": "trading_workspace_v1",
            "knowledgeMode": "retained" if retained else "current",
        }
        if retained:
            self.c.select_inputs(retained)
            context["contextId"] = retained["contextId"]
        view = {
            "mode": "pivot",
            "bookIds": [book or self.book],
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

    def held(
        trade: str = purchase, retained: dict | None = None, frame: str | None = None
    ) -> dict:
        report = desk.blotter(retained, frame)
        (row,) = [r for r in report["holdings"] if r["tradeId"] == trade]
        return {
            **parts(row),
            "total": row["unavailableReason"] or Fraction(row["presentValue"]),
        }

    before = desk.blotter()["context"]
    assert held() == {"undelivered": 10000, "total": 10000}
    first = desk.receive(purchase, "4000")
    # Nobody has said what a barrel in store is worth, so the trade has no value rather than a wrong one.
    assert held() == {
        "undelivered": 6000,
        "accepted_cash": -316000,
        "in_store": "crude_stock_price_missing",
        "total": "crude_stock_price_missing",
    }
    unpriced = desk.blotter()["context"]
    name_first_price(desk)
    assert held() == {
        "undelivered": 6000,
        "accepted_cash": -316000,
        "in_store": 320000,
        "total": 10000,
    }
    # Each earlier view keeps what it knew.
    assert held(retained=before) == {"undelivered": 10000, "total": 10000}
    assert held(retained=unpriced)["in_store"] == "crude_stock_price_missing"
    second = desk.receive(purchase, "6000")
    assert held() == {"accepted_cash": -790000, "in_store": 800000, "total": 10000}
    desk.pay(purchase, "316000", receiptId=first)
    desk.pay(purchase, "474000", receiptId=second)
    assert held() == {"accepted_cash": 0, "in_store": 800000, "total": 800000}
    print("PASS crude held value: barrels in store follow receipts", flush=True)
    sale = desk.sell("3000", "81.5")
    assert held(sale)["total"] == 4500 and held()["total"] == 800000
    reserved = desk.record(
        "allocation",
        purchase,
        receiptId=first,
        quantity="3000",
        saleTradeId=sale,
        saleRevision=1,
    )
    # Reserved barrels are still ours until their title passes.
    assert held()["in_store"] == 800000 and held(sale)["total"] == 4500
    dispatched = desk.record(
        "dispatch",
        purchase,
        receiptId=first,
        allocationId=reserved,
        quantity="3000",
        titleTransferred=True,
    )
    assert held()["in_store"] == 560000
    assert held(sale) == {"accepted_cash": 244500, "total": 244500}
    check_risk(desk, purchase, sale, run_worker)
    desk.pay(sale, "244500", sale=True, dispatchId=dispatched)
    assert held(sale) == {"accepted_cash": 0, "total": 0} and held()["total"] == 560000
    print("PASS crude held value: a sale takes its barrels out of store", flush=True)
    change_price(desk)
    assert held()["in_store"] == 564200
    # The February price stops trading on 20 January. After that it values nothing until somebody names another.
    assert held(frame=desk.later)["in_store"] == "crude_stock_price_expired"
    replace_expired_price(desk)
    assert held(frame=desk.later)["in_store"] == 560000
    assert held()["in_store"] == 564200
    print("PASS crude held value: a price expires and never rolls", flush=True)
    check_ended_window(desk, run_worker)
    check_release(desk, run_worker)
    check_late_receipt(desk)
    # Another book holds the same grade at the same tank, and nobody has named its price.
    direct = Direct(query, manifest)
    book = direct.another_book(desk.book)
    elsewhere = check_unpriced_risk(desk, book, run_worker)
    check_another_definition(desk, direct, book, elsewhere, run_worker)


def refuse_price(desk: Desk, choice: dict, code: str, status: int = 422) -> None:
    """Refuse one choice for the same reason when it is previewed and when it is recorded."""
    for path in ("crude/inventory/price/preview", "crude/inventory/price"):
        answer = desk.c.call(path, choice, expected=status)
        assert answer["code"] == code, (path, answer)


def name_first_price(desk: Desk) -> None:
    """Only someone who runs valuations names the price, once, and a retry changes nothing."""
    inventory = desk.inventory()
    (lot,) = inventory["lots"]
    assert (lot["quantity"], lot["value"], lot["unavailableReason"]) == (
        "4000",
        None,
        "crude_stock_price_missing",
    )
    assert inventory["canChoosePrice"] is False and inventory["place"]["price"] is None
    choice = desk.choice("2021-01-01", "2021-01-15T08:00:00Z")
    desk.c.call("crude/inventory/price", choice, expected=403)
    desk.c.call("profile", {"profile": "risk"})
    assert desk.inventory()["canChoosePrice"] is True
    preview = desk.c.call("crude/inventory/price/preview", choice)
    assert (preview["quantity"], Fraction(preview["value"])) == ("4000", 320000)
    assert preview["previousPriceId"] is None and preview["priceBasisChange"] is None
    # A price starts no later than the close it was measured at, on a real date, for the barrels the person saw.
    late = {**choice, "effectiveAt": "2021-01-15T09:00:00Z"}
    refuse_price(desk, late, "crude_stock_price_start")
    never = {**choice, "effectiveAt": "2021-02-30T09:00:00Z"}
    refuse_price(desk, never, "crude_stock_price_input")
    fewer = {**choice, "expectedQuantity": "3999"}
    refuse_price(desk, fewer, "crude_stock_price_moved", 409)
    refuse_price(desk, {**choice, "expectedQuantity": "4,000"}, "numeric_format")
    saved = desk.c.call("crude/inventory/price", choice)
    assert (saved["revision"], saved["unchanged"]) == (1, False)
    assert desk.c.call("crude/inventory/price", choice) == saved
    status = {"operationId": choice["operationId"]}
    assert desk.c.call("crude/inventory/price/status", status) == saved
    again = {
        **choice,
        "operationId": str(uuid4()),
        "expectedPreviousId": saved["priceId"],
    }
    assert desk.c.call("crude/inventory/price", again) == {
        **saved,
        "operationId": again["operationId"],
        "unchanged": True,
    }
    changed = {**choice, "evidence": "Synthetic second thoughts"}
    desk.c.call("crude/inventory/price", changed, expected=409)
    # A corrected reason is kept as its own revision. It changes no value.
    corrected = {**again, "operationId": str(uuid4()), "evidence": "Synthetic minutes"}
    corrected = desk.c.call("crude/inventory/price", corrected)
    assert (corrected["revision"], corrected["unchanged"]) == (2, False)
    # Another person's choice in between is never overwritten unseen.
    february = desk.choice("2021-02-01", "2021-01-15T08:00:00Z")
    stale = {**february, "expectedPreviousId": None}
    desk.c.call("crude/inventory/price", stale, expected=409)
    unpublished = {**february, "contractId": str(uuid4())}
    desk.c.call("crude/inventory/price", unpublished, expected=422)
    desk.c.call("profile", {"profile": "trader"})
    (lot,) = desk.inventory()["lots"]
    assert (Fraction(lot["unitValue"]), Fraction(lot["value"])) == (80, 320000)
    assert lot["priceExpiresSoon"] is False


def change_price(desk: Desk) -> None:
    """The change of price basis is measured apart from any price move: 7,000 barrels at 0.60 more."""
    desk.c.call("profile", {"profile": "risk"})
    choice = desk.choice("2021-02-01", "2021-01-15T08:00:00Z")
    preview = desk.c.call("crude/inventory/price/preview", choice)
    assert Fraction(preview["previousValue"]) == 560000
    assert Fraction(preview["value"]) == 564200
    assert Fraction(preview["priceBasisChange"]) == 4200
    desk.c.call("crude/inventory/price", choice)
    place = desk.inventory()["place"]
    assert [
        (h["deliveryFrom"], h["quantity"], h["priceBasisChange"], h["evidence"])
        for h in place["history"]
    ] == [
        ("2021-02-01", "7000", "4200", "Synthetic valuation committee choice"),
        ("2021-01-01", "4000", "0", "Synthetic minutes"),
        ("2021-01-01", "4000", None, "Synthetic valuation committee choice"),
    ]
    assert {h["measuredAt"] for h in place["history"]} == {
        place["price"]["effectiveAt"]
    }
    earlier = {**desk.choice("2021-01-01", "2021-01-14T08:00:00Z")}
    refuse_price(desk, earlier, "crude_stock_price_backdated")
    assert place["price"]["expiresSoon"] is True and place["price"]["expired"] is False
    desk.c.call("profile", {"profile": "trader"})


def replace_expired_price(desk: Desk) -> None:
    """An expired price is not offered again, and what it was worth is not invented for the change."""
    place = desk.inventory(desk.later)["place"]
    assert place["price"]["expired"] is True and place["value"] is None
    assert [o["deliveryFrom"] for o in place["options"]] == ["2021-01-01"]
    desk.c.call("profile", {"profile": "risk"})
    choice = desk.choice("2021-01-01", "2021-01-31T08:00:00Z", desk.later)
    preview = desk.c.call("crude/inventory/price/preview", choice)
    assert preview["previousReason"] == "crude_stock_price_expired"
    assert preview["priceBasisChange"] is None and Fraction(preview["value"]) == 560000
    desk.c.call("crude/inventory/price", choice)
    # The earlier close does not show that choice, so the refusal says that a later one exists, not to reload.
    behind = desk.choice("2021-01-01", "2021-01-15T08:00:00Z")
    refused = desk.c.call("crude/inventory/price", behind, expected=422)
    assert refused["code"] == "crude_stock_price_backdated", refused
    desk.c.call("profile", {"profile": "trader"})


def risk_scope(
    desk: Desk, trades: list[str], book: str | None = None
) -> tuple[dict, dict]:
    """Return the risk catalog for these trades and a run that bumps each month's price by a dollar."""
    scope = {
        "context": {
            "snapshotId": desk.frame,
            "convention": "trading_workspace_v1",
            "knowledgeMode": "current",
        },
        "bookIds": [desk.book, book or desk.terms["bookId"]],
        "portfolioIds": [],
        "tradeIds": trades,
    }
    setup = desk.c.call("portfolio/risk/setup", scope)
    offered = next(
        c
        for c in setup["pricingPolicies"]
        if c["id"] == setup["selectedPricingPolicyId"]
    )
    # Without a choice that names the barrels in store, risk refuses instead of leaving them out.
    refused = desk.c.call("portfolio/risk/catalog", scope, expected=422)
    assert refused["code"] == "crude_owned_policy", refused
    scope["pricingPolicy"] = offered["pricingPolicy"]
    catalog = desk.c.call("portfolio/risk/catalog", scope)
    desk.c.select_inputs(catalog["context"])
    return catalog, {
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
                "factor": f["factor"],
                "size": "1",
                "convention": catalog["bumpConvention"],
            }
            for f in catalog["factors"]
        ],
    }


def risk_values(desk: Desk, run: dict, run_worker: Callable[[], object]) -> dict:
    """Run risk now and through the queue, require the same answer, and return each part's base value and total delta."""
    live = desk.c.call("portfolio/risk", run)
    job = desk.c.call(
        "portfolio/risk/jobs", {"requestId": str(uuid4()), "request": run}
    )
    run_worker()
    replay = desk.c.call("portfolio/risk/jobs/" + job["id"])
    assert replay["state"] == "completed", replay.get("errorCode")
    assert replay["result"]["factors"] == live["factors"]
    assert replay["result"]["excludedPositions"] == live["excludedPositions"]
    base, delta = {}, {}
    for factor in live["factors"]:
        for p in factor["positions"]:
            part = p["tradeId"], p["instrumentType"]
            base[part] = Fraction(p["values"]["base"])
            delta[part] = delta.get(part, 0) + Fraction(p["values"]["delta"])
    return {part: (value, delta[part]) for part, value in base.items()}


def check_risk(
    desk: Desk, purchase: str, sale: str, run_worker: Callable[[], object]
) -> None:
    """Barrels in store move with the price; cash fixed by delivery does not."""
    desk.c.call("profile", {"profile": "risk"})
    catalog, run = risk_scope(desk, [purchase, sale])
    assert catalog["excludedPositions"] == []
    assert catalog["pricingPolicy"]["crudeOwned"]["implementation"] == (
        "crude_owned_mark_to_market_v1"
    )
    assert risk_values(desk, run, run_worker) == {
        (purchase, "crude_accepted_cash"): (0, 0),
        (purchase, "crude_in_store"): (560000, 7000),
        (sale, "crude_accepted_cash"): (244500, 0),
    }
    # A policy that says nothing about barrels in store never values them silently.
    silent = {k: v for k, v in run["pricingPolicy"].items() if k != "crudeOwned"}
    desk.c.call("portfolio/risk", {**run, "pricingPolicy": silent}, expected=422)
    desk.c.call("profile", {"profile": "trader"})
    print("PASS crude held value: risk holds the barrels in store", flush=True)


def check_release(desk: Desk, run_worker: Callable[[], object]) -> None:
    """A documented short close ends the obligation for the missing barrels and completes the rest."""
    path = "crude/operations/release"
    short = desk.trade("10000", "79", deliveryTo="2021-01-10T00:00:00Z")
    desk.receive(short, "9990")
    unresolved = desk.blotter()["context"]
    row = desk.row(short)
    assert (row["incomplete"], Fraction(row["presentValue"])) == (True, 15984)
    # More barrels than are open, and a release before the window opened, are refused.
    desk.c.call(path, desk.release(short, "short", "11"), expected=422)
    early = desk.release(short, "short", "10", effectiveAt="2021-01-03T00:00:00Z")
    desk.c.call(path, early, expected=422)
    # Only a plain decimal and a real date are read. Nothing else is guessed at.
    for quantity in ("1,000", "abc", "", "0x10", "1_000", "1e3", "-1", " 5"):
        desk.c.call(path, desk.release(short, "short", quantity), expected=422)
    never = desk.release(short, "short", "10", effectiveAt="2021-02-30T09:00:00Z")
    desk.c.call(path, never, expected=422)
    body = desk.release(short, "short", "10")
    released = desk.c.call(path, body)
    assert desk.c.call(path, body) == released and released["unchanged"] is False
    status = {"operationId": body["operationId"]}
    assert desk.c.call("crude/operations/status", status) == released
    repeated = desk.c.call(path, desk.release(short, "short", "10.0"))
    assert repeated["unchanged"] and repeated["eventId"] == released["eventId"]
    # The subtotal stays: a release changes what is complete, not what the accepted barrels are worth.
    row = desk.row(short)
    assert (row["incomplete"], Fraction(row["presentValue"])) == (False, 15984)
    assert (row["held"]["released"], row["held"]["undelivered"]) == ("10", "0")
    assert "undelivered" not in parts(row)
    assert desk.row(short, unresolved)["incomplete"] is True
    balances = desk.read(short)["balances"]
    assert (balances["releasedQuantity"], balances["remainingQuantity"]) == ("10", "0")
    # The released barrels cannot also arrive, until the release itself is corrected away.
    late = {
        "effectiveAt": "2021-01-12T10:00:00Z",
        "lateAcceptance": "Synthetic late acceptance",
    }
    refused = desk.attempt("receipt", short, **RECEIPT, quantity="10", **late)
    desk.c.call("crude/operations/receipt", refused, expected=422)
    desk.c.call(path, desk.release(short, "short", "0"))
    assert desk.row(short)["incomplete"] is True
    desk.receive(short, "10", **late)
    row = desk.row(short)
    assert (row["incomplete"], Fraction(row["presentValue"])) == (False, 16000)
    # A sale that was never dispatched is released the same way.
    sale = desk.sell("100", "81.5", deliveryTo="2021-01-10T00:00:00Z")
    assert desk.row(sale)["unavailableReason"] == "crude_delivery_unresolved"
    desk.c.call(path, desk.release(sale, "short", "100", **SALE))
    row = desk.row(sale)
    assert (row["incomplete"], Fraction(row["presentValue"])) == (False, 0)
    assert parts(row) == {}
    # Terms that a receipt refuses are refused here too, because no later read could make sense of them.
    for terms in ({"fixedPrice": "0"}, {"considerationDirection": "pay"}):
        odd = desk.sell("100", "81.5", deliveryTo="2021-01-10T00:00:00Z", **terms)
        refused = desk.release(sale, "short", "100", **SALE)
        refused |= {"tradeId": odd, "expectedVersion": 0}
        refused = desk.c.call(path, refused, expected=422)
        assert refused["code"] == "crude_lifecycle_profile", refused
        assert desk.row(odd)["unavailableReason"] == "crude_delivery_unresolved"
    # Risk still accepts the released sale, although it adds nothing to the run.
    desk.c.call("profile", {"profile": "risk"})
    _, run = risk_scope(desk, [sale, short])
    assert risk_values(desk, run, run_worker) == {
        (short, "crude_accepted_cash"): (-790000, 0),
        (short, "crude_in_store"): (806000, 10000),
    }
    desk.c.call("profile", {"profile": "trader"})
    print("PASS crude held value: a release completes a short delivery", flush=True)


def check_late_receipt(desk: Desk) -> None:
    """Barrels that arrive after the window need an agreement to accept them, and then count in full."""
    late = desk.trade("10000", "79", deliveryTo="2021-01-10T00:00:00Z")
    desk.receive(late, "9990")
    after = {"effectiveAt": "2021-01-11T09:00:00Z"}
    unnamed = desk.attempt("receipt", late, **RECEIPT, quantity="10", **after)
    desk.c.call("crude/operations/receipt", unnamed, expected=422)
    # Inside the window the agreement is meaningless, so it is refused rather than kept.
    named = {"lateAcceptance": "Synthetic late acceptance"}
    timely = desk.attempt("receipt", late, **RECEIPT, quantity="10", **named)
    desk.c.call("crude/operations/receipt", timely, expected=422)
    desk.receive(late, "10", **after, **named)
    row = desk.row(late)
    assert parts(row) == {"accepted_cash": -790000, "in_store": 806000}
    assert (row["incomplete"], Fraction(row["presentValue"])) == (False, 16000)
    over = desk.release(late, "short", "1")
    desk.c.call("crude/operations/release", over, expected=422)
    print("PASS crude held value: a late receipt counts in full", flush=True)


def check_unpriced_risk(desk: Desk, book: str, run_worker: Callable[[], object]) -> str:
    """Without a price for its barrels a trade leaves the run whole: its cash alone would look like a loss."""
    elsewhere = desk.trade("2000", "79", bookId=book)
    desk.receive(elsewhere, "500")
    open_trade = desk.trade("1000", "79")
    desk.c.call("profile", {"profile": "risk"})
    catalog, run = risk_scope(desk, [elsewhere, open_trade], book)
    left_out = {
        (e["tradeId"], e["instrumentType"], e["reason"])
        for e in catalog["excludedPositions"]
    }
    assert left_out == {
        (elsewhere, part, "crude_stock_price_missing")
        for part in ("crude_in_store", "crude_accepted_cash", "physical_crude")
    }, left_out
    assert risk_values(desk, run, run_worker) == {
        (open_trade, "physical_crude"): (1000, 1000)
    }
    desk.c.call("profile", {"profile": "trader"})
    print("PASS crude held value: risk names trades without a price", flush=True)
    return elsewhere


class Direct:
    """The database as the API's own login reaches it, for what the API's choices would never offer."""

    def __init__(self, query: Callable[[str], str], manifest: dict) -> None:
        """Keep the workspace that a session has to name."""
        self.query, self.catalog = query, manifest["catalogId"]
        self.scope = manifest["tenantId"], manifest["workspaceId"]

    def another_book(self, source: str) -> str:
        """Add an empty book beside an existing one."""
        book = str(uuid4())
        self.query(
            f"INSERT INTO trading.books SELECT catalog_id,'{book}',portfolio_id,'Synthetic unpriced crude',publication_order,effective_at "
            f"FROM trading.books WHERE(catalog_id,id)=('{self.catalog}','{source}');"
        )
        return book

    def name_price(self, body: dict, known: str | None = None) -> dict:
        """Record a choice measured at the first close, as this moment or an earlier one knew it."""
        tenant, workspace = self.scope
        token = self.query(
            "SET SESSION AUTHORIZATION preview_authenticator;SELECT security.issue_context("
            f"'https://preview.invalid','risk','human_interactive','{tenant}','{workspace}',NULL,'preview_runtime',60);"
        )
        cutoff = f"'{known}'" if known else "NULL"
        return json.loads(
            self.query(
                "BEGIN;SET LOCAL SESSION AUTHORIZATION preview_runtime;"
                f"DO $$BEGIN PERFORM security.use_context('{token}');END$$;"
                f"SELECT security.record_crude_stock_price('{self.catalog}','{json.dumps(body)}'::jsonb,'2021-01-15T08:00:00Z',"
                f"security.resolve_operation_context('{self.catalog}','2021-01-15',{cutoff}),{body['expectedQuantity']},NULL);COMMIT;"
            )
        )

    def refuse_price(self, body: dict, code: str, known: str | None = None) -> None:
        """Expect the database itself to refuse a choice."""
        try:
            self.name_price(body, known)
        except RuntimeError as error:
            assert code in str(error), str(error)
        else:
            raise AssertionError("Expected refusal: " + code)

    def ending_definition(self, source: str) -> str:
        """Publish the same prices again under newer reference data, for 2 to 19 January only."""
        definition, reference = str(uuid4()), str(uuid4())
        self.query(
            f"""BEGIN;SET LOCAL session_replication_role=replica;
DO $$DECLARE t record;names text;chosen text;old market_data.revisions;BEGIN
 SELECT * INTO STRICT old FROM market_data.revisions WHERE(catalog_id,id)=('{self.catalog}','{source}');
 FOR t IN SELECT v.schema,v.name FROM(VALUES('ref_data','revisions'),('ref_data','dimensions'),('ref_data','units'),('ref_data','unit_conversions'),
  ('ref_data','quantity_specifications'),('ref_data','quote_specifications'),('market_data','revisions'),('market_data','contracts'),('market_data','series'),
  ('market_data','curves'),('market_data','curve_members'),('market_data','crude_valuation_assignments')) v(schema,name) LOOP
  SELECT string_agg(quote_ident(a.attname),',' ORDER BY a.attnum),string_agg(CASE
   WHEN a.attname='reference_revision_id' OR t.schema='ref_data' AND a.attname=CASE t.name WHEN 'revisions' THEN 'id' ELSE 'revision_id' END THEN quote_literal('{reference}')||'::uuid'
   WHEN a.attname=CASE t.name WHEN 'revisions' THEN 'id' ELSE 'revision_id' END THEN quote_literal('{definition}')||'::uuid'
   WHEN a.attname='revision_key' THEN quote_literal('synthetic_newer_reference')
   WHEN t.schema='market_data' AND a.attname='state' THEN quote_literal('draft') ELSE quote_ident(a.attname) END,',' ORDER BY a.attnum) INTO names,chosen
   FROM pg_attribute a WHERE a.attrelid=format('%I.%I',t.schema,t.name)::regclass AND a.attnum>0 AND NOT a.attisdropped AND a.attgenerated='';
  EXECUTE format('INSERT INTO %I.%I(%s) SELECT %s FROM %1$I.%2$I WHERE catalog_id=%5$L AND %6$I=%7$L',t.schema,t.name,names,chosen,
   CASE t.schema WHEN 'ref_data' THEN old.reference_catalog_id ELSE old.catalog_id END,CASE t.name WHEN 'revisions' THEN 'id' ELSE 'revision_id' END,
   CASE t.schema WHEN 'ref_data' THEN old.reference_revision_id ELSE old.id END);
 END LOOP;
 -- The newer reference data also knows how many smaller units one barrel holds, which changes nothing about a barrel.
 INSERT INTO ref_data.unit_conversions(catalog_id,revision_id,from_unit_code,to_unit_code,dimension_code,factor_numerator,factor_denominator)
  SELECT DISTINCT q.catalog_id,q.revision_id,q.unit_code,'synthetic_small_unit',q.dimension_code,42,1 FROM ref_data.quantity_specifications q
  JOIN ref_data.quote_specifications p ON(p.catalog_id,p.revision_id,p.quantity_code)=(q.catalog_id,q.revision_id,q.code)
  JOIN market_data.curves v ON(v.reference_catalog_id,v.reference_revision_id,v.quote_code)=(p.catalog_id,p.revision_id,p.code) WHERE v.revision_id='{definition}';
 INSERT INTO market_data.revision_periods VALUES('{self.catalog}','{definition}','2021-01-02','2021-01-20');
END$$;SET LOCAL session_replication_role=origin;
UPDATE market_data.revisions SET state='sealed' WHERE(catalog_id,id)=('{self.catalog}','{definition}');COMMIT;"""
        )
        return definition


def check_another_definition(
    desk: Desk,
    direct: Direct,
    book: str,
    elsewhere: str,
    run_worker: Callable[[], object],
) -> None:
    """A price from a definition that the close does not hold, and that later ends, costs only its own barrels their value."""
    choice = desk.choice("2021-01-01", "2021-01-15T08:00:00Z", book=book)
    choice["definitionRevisionId"] = direct.ending_definition(
        choice["definitionRevisionId"]
    )
    early = {**choice, "effectiveAt": "2021-01-01T08:00:00Z"}
    direct.refuse_price(early, "crude_stock_price_start")
    # A receipt recorded after the barrels were counted refuses the choice.
    known = direct.query("SELECT clock_timestamp();")
    desk.receive(elsewhere, "100")
    direct.refuse_price(choice, "crude_stock_price_moved", known)
    choice["expectedQuantity"] = desk.inventory(book=book)["place"]["quantity"]
    assert direct.name_price(choice)["revision"] == 1
    place = desk.inventory(book=book)["place"]
    assert (place["value"], place["unavailableReason"]) == (
        None,
        "crude_stock_price_unmarked",
    ), place
    assert place["price"]["expiryAt"].startswith("2021-01-20T00:00:00")
    rows = {r["tradeId"]: r for r in desk.blotter(book=book)["holdings"]}
    assert parts(rows[elsewhere])["in_store"] == "crude_stock_price_unmarked"
    open_trade = desk.trade("1000", "79")
    desk.c.call("profile", {"profile": "risk"})
    catalog, run = risk_scope(desk, [elsewhere, open_trade], book)
    assert {e["reason"] for e in catalog["excludedPositions"]} == {
        "crude_stock_price_unmarked"
    }
    assert risk_values(desk, run, run_worker) == {
        (open_trade, "physical_crude"): (1000, 1000)
    }
    # Once the definition has ended the choice reads as expired, and the next one can be made.
    place = desk.inventory(desk.later, book)["place"]
    assert place["price"]["expired"] is True
    assert place["unavailableReason"] == "crude_stock_price_expired"
    following = desk.choice("2021-01-01", "2021-01-31T08:00:00Z", desk.later, book)
    assert desk.c.call("crude/inventory/price", following)["revision"] == 2
    assert desk.inventory(desk.later, book)["place"]["value"] is not None
    desk.c.call("profile", {"profile": "trader"})
    print("PASS crude held value: an ended definition never blocks a book", flush=True)


def check_ended_window(desk: Desk, run_worker: Callable[[], object]) -> None:
    """Ten barrels never arrived: the accepted barrels keep their value and the missing ones are named."""
    ended = desk.trade("10000", "79", deliveryTo="2021-01-10T00:00:00Z")
    desk.receive(ended, "9990")
    report = desk.blotter()
    (row,) = [r for r in report["holdings"] if r["tradeId"] == ended]
    assert parts(row) == {
        "undelivered": "crude_delivery_unresolved",
        "accepted_cash": -789210,
        "in_store": 805194,
    }
    assert row["held"]["undelivered"] == "10" and row["unavailableReason"] is None
    assert row["incomplete"] is True and Fraction(row["presentValue"]) == 15984
    (group,) = [g for g in report["groups"] if g["instrumentType"] == "physical_crude"]
    assert group["incomplete"] is True, group
    # Risk runs the parts that have a value and says which one it left out.
    open_trade = desk.trade("1000", "79")
    desk.c.call("profile", {"profile": "risk"})
    catalog, run = risk_scope(desk, [ended, open_trade])
    (excluded,) = catalog["excludedPositions"]
    assert (excluded["tradeId"], excluded["instrumentType"], excluded["reason"]) == (
        ended,
        "physical_crude",
        "crude_delivery_unresolved",
    )
    # Unpaid fixed cash is worth its face value and no longer moves with the price.
    assert risk_values(desk, run, run_worker) == {
        (ended, "crude_accepted_cash"): (-789210, 0),
        (ended, "crude_in_store"): (805194, 9990),
        (open_trade, "physical_crude"): (1000, 1000),
    }
    desk.c.call("profile", {"profile": "trader"})
    print("PASS crude held value: an ended window keeps what was accepted", flush=True)
