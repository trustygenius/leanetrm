"""One started physical trade must not hide the rest of the selected book.

A started crude trade keeps its value: without receipts all of it is still to be delivered. A started LNG cargo has none yet.
"""

from __future__ import annotations

import json
from collections.abc import Callable
from fractions import Fraction
from uuid import uuid4

from check_blotter_stream import equals_workspace, grammar, pivot
from preview_client import PreviewClient, initial_frame
from preview_fixture import futures_brokers, trade_booking


def run_checks(
    url: str,
    query: Callable[[str], str],
    manifest: dict,
    receipt: dict,
    product: str,
    run_worker: Callable[[], object],
) -> None:
    """Check the Blotter, risk and a queued replay before and after one trade starts."""
    c = PreviewClient(url)
    c.bootstrap()
    c.call("profile", {"profile": "trader"})
    workspace = c.call("workspace")
    frames = {
        f["at"][:16]: f["id"]
        for f in workspace["frames"]
        if f["id"] in workspace["initialFrameIds"]
    }
    terms = json.loads(
        query(
            f"SELECT request FROM trading.trades WHERE (catalog_id,id)=('{manifest['catalogId']}','{receipt['tradeId']}');"
        )
    )
    terms["snapshotId"] = initial_frame(workspace, "2020-12-18")["id"]
    entry = {k: terms[k] for k in ("snapshotId", "convention", "knowledgeMode")}
    catalog = c.call("crude/catalog" if product == "crude" else "lng/references", entry)
    book = next(b["id"] for b in catalog["books"] if b["id"] != terms["bookId"])
    terms.update(bookId=book, quantity="100")
    if product == "crude":
        terms.update(
            fixedPrice="79",
            handlingFee=None,
            handlingFeeDirection=None,
            handlingFeePaymentAt=None,
            feeCalendarPolicy=None,
        )
    else:
        terms.update(
            quantityCode="synthetic_lng_energy",
            quantityUnit="mmbtu_it",
            conversionCode=None,
            dischargeFrom="2021-01-27T00:00:00Z",
            dischargeTo="2021-01-28T18:00:00Z",
            paymentAt="2021-01-29T00:00:00Z",
        )

    def buy(day: int, quantity: int) -> dict:
        start = f"2021-01-{day}T08:00:00Z"
        dates = (
            {"deliveryFrom": start}
            if product == "crude"
            else {"loadFrom": start, "loadTo": f"2021-01-{day}T23:00:00Z"}
        )
        return c.call(
            product + "/book",
            {**terms, **dates, "operationId": str(uuid4()), "quantity": str(quantity)},
        )

    future_context = {**entry, "convention": "contract_lot_execution_pnl_v2"}
    contract = next(
        f
        for f in c.call("futures/catalog", future_context)["contracts"]
        if f["curve"] == "future" and f["deliveryFrom"] == "2021-03-01"
    )
    future = c.call(
        "futures/book",
        {
            **future_context,
            **trade_booking(),
            **futures_brokers(trade_booking()),
            "operationId": str(uuid4()),
            "bookId": book,
            "curve": "future",
            "contractId": contract["id"],
            "definitionRevisionId": contract["definitionRevisionId"],
            "lots": "1",
            "executionPrice": contract["mark"],
        },
    )
    first = buy(15, 100)
    later = buy(20, 60)
    last = buy(21, 150)
    view = {
        "mode": "trades",
        "bookIds": [book],
        "portfolioIds": [],
        "groupBy": [],
        "measures": [],
        "pivotConvention": None,
    }
    keeps_value = product == "crude"
    reason = None if keeps_value else product + "_delivery_lifecycle"
    for instant, started in [
        ("2021-01-01T08:00", False),
        ("2021-01-15T08:00", True),
        ("2021-01-15T09:00", True),
    ]:
        context = {
            "snapshotId": frames[instant],
            "convention": "trading_workspace_v1",
            "knowledgeMode": "current",
        }
        result = c.call("trading/blotter", {"context": context, "view": view})
        raw_ids = [row["tradeId"] for row in result["holdings"]]
        assert len(raw_ids) == len(set(raw_ids))
        assert all(
            raw_ids.count(t["tradeId"]) == 1 for t in (first, later, last, future)
        )
        held = {row["tradeId"]: row for row in result["holdings"]}
        assert held[future["tradeId"]]["unavailableReason"] is None
        missing = product == "crude" and instant.endswith("09:00")
        # A required fixing is checked before the delivery program runs. If both
        # fail, the first actual refusal must be identical across the three reads.
        first_reason = (
            "index_fixing_missing" if missing else reason if started else None
        )
        for trade, value, failure in [
            (first, 100, first_reason),
            (later, 60, "index_fixing_missing" if missing else None),
            (last, 150, "index_fixing_missing" if missing else None),
        ]:
            row = held[trade["tradeId"]]
            assert (
                row["bindingId"] == trade["instrumentId"]
                and Fraction(row["quantity"]) == value
            )
            assert row["unavailableReason"] == failure, (
                instant,
                value,
                row["unavailableReason"],
            )
            if failure:
                assert row["presentValue"] is None
            else:
                assert Fraction(row["presentValue"]) == value
            if keeps_value and started and trade == first:
                assert row["incomplete"] is False and row["held"] == {
                    "accepted": "0",
                    "released": "0",
                    "undelivered": "100",
                    "parts": [
                        {
                            "part": "undelivered",
                            "quantity": "100",
                            "presentValue": None if failure else "100",
                            "unavailableReason": failure,
                        }
                    ],
                }, row["held"]
            else:
                assert "held" not in row
        assert result["unvaluedPositions"] == sum(
            r["unavailableReason"] is not None for r in held.values()
        )
        pinned = dict(
            context, knowledgeMode="retained", contextId=result["context"]["contextId"]
        )
        if started and not missing:
            paged = []
            for offset in range(len(held)):
                facts = c.call(
                    "trading/positions",
                    {
                        "context": pinned,
                        "bookIds": [book],
                        "portfolioIds": [],
                        "offset": offset,
                        "limit": 1,
                    },
                )
                (fact,) = facts["positions"]
                assert facts["total"] == len(held)
                paged.append((fact["tradeId"], fact["bindingId"]))
            assert sorted(paged) == sorted(
                (row["tradeId"], row["bindingId"]) for row in result["holdings"]
            )
            detail = c.call(
                "trading/position",
                {
                    "context": pinned,
                    "tradeId": first["tradeId"],
                    "bindingId": first["instrumentId"],
                    "revision": 1,
                    "instrumentType": "physical_" + product,
                },
            )
            assert detail["holding"]["unavailableReason"] == reason
            assert detail["holding"]["presentValue"] == ("100" if keeps_value else None)
        request = {
            "context": pinned,
            "view": view,
            "bookingCatalog": "directory",
            "summaries": [],
        }
        page = c.call("trading/workspace", request)
        frames_out = list(c.stream("trading/workspace/stream", request))
        grammar(frames_out)
        equals_workspace(frames_out, page)
        assert page["blotter"]["holdings"] == result["holdings"]
        groups = c.call(
            "trading/blotter",
            {"context": pinned, "view": pivot(view, "instrumentType")},
        )["groups"]
        (physical,) = [
            g for g in groups if g["instrumentType"] == "physical_" + product
        ]
        assert physical["unvaluedPositions"] == result["unvaluedPositions"]
        if missing:
            assert physical["presentValue"] is None
        else:
            # An earlier check left one more crude trade in this book. It keeps its value too.
            others = sum(
                Fraction(row["presentValue"])
                for row in held.values()
                if row["instrumentType"] == "physical_" + product
                and row["unavailableReason"] is None
                and row["tradeId"]
                not in {first["tradeId"], later["tradeId"], last["tradeId"]}
            )
            assert Fraction(physical["presentValue"]) - others == (
                210 if started and not keeps_value else 310
            ), physical
        if not started:
            continue

        c.call("profile", {"profile": "risk"})
        c.select_inputs(result["context"])
        # A selected book can have only refused holdings on the supplemental
        # market while still holding a healthy future on the primary market.
        only_future_valued = missing or product == "lng" and instant.endswith("09:00")
        trades = (
            [first, future]
            if only_future_valued and not missing
            else [first, later, last, future]
        )
        scope = {
            "context": pinned,
            "bookIds": [book],
            "portfolioIds": [],
            "tradeIds": [t["tradeId"] for t in trades],
        }
        only_first = dict(scope, tradeIds=[first["tradeId"]])
        if first_reason:
            assert (
                c.call("portfolio/risk/catalog", only_first, expected=422)["code"]
                == "risk_position"
            )
        else:
            alone = c.call("portfolio/risk/catalog", only_first)
            assert not alone["excludedPositions"]
        if not missing:
            healthy = dict(scope, tradeIds=[later["tradeId"], last["tradeId"]])
            assert not c.call("portfolio/risk/catalog", healthy)["excludedPositions"]
        catalog = c.call("portfolio/risk/catalog", scope)
        expected = [
            (
                t["tradeId"],
                t["instrumentId"],
                book,
                held[t["tradeId"]]["tradeReference"],
                "physical_" + product,
                first_reason if t == first else "index_fixing_missing",
            )
            for t in (
                [first, later, last] if missing else [first] if first_reason else []
            )
        ]
        assert sorted(
            (
                e["tradeId"],
                e["bindingId"],
                e["bookId"],
                e["tradeReference"],
                e["instrumentType"],
                e["reason"],
            )
            for e in catalog["excludedPositions"]
        ) == sorted(expected)
        if only_future_valued:
            assert not any(
                "synthetic_" + product + "_forward" in f["curves"]
                for f in catalog["factors"]
            )
        curve = "future" if only_future_valued else "synthetic_" + product + "_forward"
        factor = next(f for f in catalog["factors"] if curve in f["curves"])
        bump = {
            "factor": factor["factor"],
            "size": "1",
            "convention": catalog["bumpConvention"],
        }
        run = {
            **scope,
            "convention": catalog["convention"],
            "numericalPolicy": catalog["numericalPolicy"],
            "pricingPolicy": catalog["pricingPolicy"],
            "stress": [],
            "bumps": [bump],
        }
        if first_reason:
            no_values = {**run, **only_first}
            assert (
                c.call("portfolio/risk", no_values, expected=422)["code"]
                == "risk_position"
            )
            assert (
                c.call(
                    "portfolio/risk/jobs",
                    {"requestId": str(uuid4()), "request": no_values},
                    expected=422,
                )["code"]
                == "risk_position"
            )
        report = c.call("portfolio/risk", run)
        assert report["excludedPositions"] == catalog["excludedPositions"]
        values = {p["tradeId"]: p["values"] for p in report["factors"][0]["positions"]}
        assert len(values) == len(report["factors"][0]["positions"])
        assert set(values) == set(scope["tradeIds"]) - {e[0] for e in expected}
        if not only_future_valued:
            valued = [(later, 60), (last, 150)]
            for trade, amount in valued + ([] if first_reason else [(first, 100)]):
                assert [
                    Fraction(values[trade["tradeId"]][k])
                    for k in ("base", "up", "down")
                ] == [amount, amount * 2, 0]
            # Both physical quotes are bounded by +/-1000. A bad shock on an
            # otherwise healthy holding must never create a new base exclusion.
            outside = {**run, "bumps": [{**bump, "size": "2000"}]}
            assert (
                c.call("portfolio/risk", outside, expected=422)["code"]
                == "price_domain"
            )
            failed = c.call(
                "portfolio/risk/jobs", {"requestId": str(uuid4()), "request": outside}
            )
            run_worker()
            failure = c.call("portfolio/risk/jobs/" + failed["id"])
            assert (
                failure["state"] == "failed"
                and failure["errorCode"] == "price_domain"
                and failure["result"] is None
            )
            print(
                "PASS",
                product,
                "invalid shock rejected live and queued without a partial result",
                flush=True,
            )
        command = {"requestId": str(uuid4()), "request": run}
        job = c.call("portfolio/risk/jobs", command)
        assert c.call("portfolio/risk/jobs", command)["id"] == job["id"]
        run_worker()
        done = c.call("portfolio/risk/jobs/" + job["id"])
        assert done["state"] == "completed", done.get("errorCode")
        assert done["result"]["excludedPositions"] == report["excludedPositions"]
        assert done["result"]["factors"] == report["factors"]
        c.call("profile", {"profile": "trader"})
    print(
        "PASS",
        product,
        "started trade, mixed Blotter, pivot, stream, risk and queued replay",
        flush=True,
    )
