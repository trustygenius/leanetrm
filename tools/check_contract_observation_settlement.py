"""Financial cash for retained dated observations; not futures margining."""
from collections.abc import Callable
from copy import deepcopy
from fractions import Fraction
from typing import Any
from uuid import uuid4

from lifecycle_swap_client import SYNTHETIC_SWAP_REVIEW, LifecycleSwapClient
from preview_client import PreviewClient
from preview_fixture import CAT, identity


def run(
    c: PreviewClient | LifecycleSwapClient,
    context: dict[str, Any],
    body: dict[str, Any],
    query: Callable[[str], str],
) -> dict[str, Any]:
    """Dated-observation cash: finality, source evidence, gross determination, retry, payment, correction, stale refusal and replay."""
    if not isinstance(c, LifecycleSwapClient):
        c = LifecycleSwapClient(c, **SYNTHETIC_SWAP_REVIEW)
    frames = c.call("workspace")["frames"]

    def at(prefix: str) -> dict[str, Any]:
        return {
            **context,
            "snapshotId": next(f["id"] for f in frames if f["at"].startswith(prefix)),
        }

    close = at("2021-02-01T08:00:00")
    partial = at("2021-01-15T08:00:00")
    clone = deepcopy(body)
    clone["operationId"] = str(uuid4())
    booked = c.call("swaps/book", clone)
    trade = booked["tradeId"]
    currency = c.call(
        "swaps/editor", {"context": close, "tradeId": trade, "revision": None}
    )["valuation"]["currency"]

    def preview(selected: dict[str, Any], slot: int = 1) -> dict[str, Any]:
        return {
            "context": selected,
            "tradeId": trade,
            "expectedRevision": 1,
            "membershipOrdinal": slot,
            "paymentOrdinal": 0,
            "currency": currency,
            "decimalPlaces": 2,
            "roundingPolicy": "currency_minor_units_to_even_v1",
        }

    def command(
        p: dict[str, Any], value: dict[str, Any], version: int, due: str | None = None
    ) -> dict[str, Any]:
        return {
            "preview": p,
            "operationId": str(uuid4()),
            "expectedVersion": version,
            "previewHash": value["previewHash"],
            "duePolicy": "swap_due_nominal_v1",
            "recognitionPolicy": "swap_completed_period_trading_pnl_v1",
            "correctionPolicy": "swap_explicit_correction_due_v1",
            "correctionDueAt": due,
        }

    def inspect(selected: dict[str, Any]) -> dict[str, Any]:
        return c.call(
            "swaps/settlement/inspect",
            {
                "context": selected,
                "tradeId": trade,
                "revision": None,
                "duePolicy": "swap_due_nominal_v1",
                "recognitionPolicy": "swap_completed_period_trading_pnl_v1",
            },
        )

    # Before all contractual anchors are due the same source cannot determine cash.
    early = c.call("swaps/settlement/preview", preview(partial), expected=422)
    assert early["code"] == "settlement_not_final"
    p = preview(close)
    value = c.call("swaps/settlement/preview", p)
    assert Fraction(value["calculation"]["amount"]) == 816, value
    prices = value["calculation"]["prices"]
    assert len(prices) == 31 and all(
        x["contractObservation"] is not None and len(x["lineage"]) == 1 for x in prices
    )
    assert prices[0]["contractObservation"]["contract"]["key"]["id"] == identity("5", 6)
    request = command(p, value, 0)
    accepted = c.act("swap.determine", request)
    assert accepted["total"] == "816"
    assert c.act("swap.determine", request) == accepted
    assert (
        query(
            f"SELECT count(*) FROM settlement_data.swap_determinations WHERE trade_id='{trade}';"
        ).strip()
        == "1"
    )
    # Zero fixed cash is still a separate gross occurrence and completion source.
    fixed_p = preview(close, 0)
    fixed = c.call("swaps/settlement/preview", fixed_p)
    c.act("swap.determine", command(fixed_p, fixed, 1))
    payment = {
        "context": close,
        "tradeId": trade,
        "operationId": str(uuid4()),
        "expectedRevision": 1,
        "expectedVersion": 2,
        "determinationId": accepted["determinationId"],
        "amount": "816",
        "currency": currency,
        "effectiveAt": "2021-02-01T08:00:00Z",
        "reference": "Synthetic dated-observation payment",
        "reversesId": None,
    }
    paid_result = c.act("swap.payment", payment)
    assert c.act("swap.payment", payment) == paid_result
    paid = inspect(close)
    assert (
        paid["valuation"]["remainingValue"] == "0"
        and paid["valuation"]["netCash"] == "816"
    )
    assert paid["valuation"]["realized"] == "816"
    pinned = {
        **close,
        "knowledgeMode": "retained",
        "contextId": paid["context"]["contextId"],
    }
    stale = c.call("swaps/settlement/preview", p)
    correction = str(uuid4())
    query(f"""INSERT INTO market_data.observations(catalog_id,id,definition_revision_id,series_id,
        reference_catalog_id,reference_revision_id,source_code,source_event_id,source_revision_id,
        role,publication_state,observed_at,received_at,value,corrects_id)
        SELECT catalog_id,'{correction}',definition_revision_id,series_id,reference_catalog_id,
        reference_revision_id,source_code,source_event_id,'{correction}',role,publication_state,
        observed_at,clock_timestamp(),value+1,id FROM market_data.observations
        WHERE catalog_id='{CAT}' AND id='{identity("7", 8700003)}';""")
    assert inspect(close)["valuation"]["remainingValue"] == "0", (
        "Published correction must not rewrite determined cash"
    )
    stale_result = c.act(
        "swap.determine", command(p, stale, 3, "2021-02-02T00:00:00Z"), expected=409
    )
    assert stale_result["code"] == "settlement_stale_preview"
    revised = c.call("swaps/settlement/preview", p)
    assert (
        revised["calculation"]["contractHash"] == value["calculation"]["contractHash"]
    )
    assert revised["calculation"]["inputHash"] != value["calculation"]["inputHash"]
    assert revised["previousTotal"] == "816" and revised["proposedContribution"] == "1"
    c.act("swap.determine", command(p, revised, 3), expected=422)
    adjustment = command(p, revised, 3, "2021-02-02T00:00:00Z")
    corrected = c.act("swap.determine", adjustment)
    assert corrected["total"] == "817" and corrected["adjustment"] == "1"
    assert c.act("swap.determine", adjustment) == corrected
    replay = inspect(pinned)
    assert (
        replay["valuation"] == paid["valuation"]
        and replay["settlement"] == paid["settlement"]
    )
    # Inspect Side schedules on the settled dated-observation trade produced by the real SettlementValue writer
    # at both current (post-correction, 817 / paid 816 / PV 1) and earlier retained (pre-correction, 816 / paid 816 / PV 0) cutoffs.
    def check_dated_schedule(
        selected: dict[str, Any],
        *,
        expected_amount: int,
        expected_paid: int,
        expected_outstanding: int,
        expected_pv: int,
        expected_cash: str,
        expected_day3_price: int,
        expected_day3_obs_id: str,
        expected_ordinals: list[int],
    ) -> None:
        pos = {
            "context": {**selected, "convention": "trading_workspace_v1"},
            "tradeId": booked["tradeId"],
            "bindingId": booked["bindingId"],
            "revision": booked["revision"],
            "instrumentType": "financial_swap",
        }
        directory = c.call(
            "trading/side-schedules",
            {"position": pos, "sideSlot": None, "contribution": None, "offset": 0, "limit": 128},
        )
        assert len(directory["sides"]) == 2, directory
        pos["context"] = {**pos["context"], "knowledgeMode": "retained", "contextId": directory["contextId"]}
        fixed_page = c.call(
            "trading/side-schedules",
            {"position": pos, "sideSlot": 0, "contribution": None, "offset": 0, "limit": 128, "totals": True},
        )["page"]
        assert len(fixed_page["rows"]) == 1, fixed_page
        f_row = fixed_page["rows"][0]
        assert f_row["lifecycle"]["unavailableReason"] is None and f_row["lifecycle"]["cash"] == "NoAmountDue", f_row
        assert [Fraction(f_row[k]) for k in ("quantity", "price", "amount", "paid", "outstanding", "presentValue")] == [
            Fraction(-31), Fraction(0), Fraction(0), Fraction(0), Fraction(0), Fraction(0)
        ], f_row
        float_page = c.call(
            "trading/side-schedules",
            {"position": pos, "sideSlot": 1, "contribution": None, "offset": 0, "limit": 128, "totals": True},
        )["page"]
        assert len(float_page["rows"]) == 1, float_page
        row = float_page["rows"][0]
        assert row["lifecycle"]["unavailableReason"] is None, row
        assert row["lifecycle"]["cash"] == expected_cash, row
        assert row["price"] is None and row["priceStates"] == ["Actual"], row
        assert [Fraction(row[k]) for k in ("quantity", "amount", "paid", "outstanding", "presentValue")] == [
            Fraction(31), Fraction(expected_amount), Fraction(expected_paid), Fraction(expected_outstanding), Fraction(expected_pv)
        ], row
        assert Fraction(float_page["totals"]["presentValue"]) == Fraction(expected_pv), float_page["totals"]
        detail = c.call(
            "trading/side-schedules",
            {"position": pos, "sideSlot": 1, "contribution": row["key"], "offset": 0, "limit": 128},
        )["page"]
        assert detail["valueBasis"] == "unit_side_v1" and len(detail["rows"]) == detail["total"], detail
        by_key = {step["key"]: step for step in detail["rows"]}
        scale = Fraction(detail["tradeQuantityScale"])
        for idx in range(31):
            reset = by_key[f"reset:{idx}"]
            assert reset["operation"] == "price_lookup" and reset["priceStates"] == ["Actual"], reset
            assert len(reset["lineage"]) == 1, reset
            assert any(b.get("market", {}).get("curve", {}).get("code") == "future" for b in reset["bindings"]), reset
        day3 = by_key["reset:2"]
        assert Fraction(day3["value"]) == Fraction(expected_day3_price), day3
        assert day3["lineage"][0]["id"] == expected_day3_obs_id, day3
        assert Fraction(by_key["amount"]["value"]) * scale == Fraction(expected_amount), by_key["amount"]
        assert Fraction(by_key["paid"]["value"]) * scale == Fraction(expected_paid), by_key["paid"]
        assert Fraction(by_key["outstanding"]["value"]) * scale == Fraction(expected_outstanding), by_key["outstanding"]
        assert Fraction(by_key["pv"]["value"]) * scale == Fraction(expected_pv), by_key["pv"]
        if len(expected_ordinals) > 1:
            assert Fraction(by_key["rounded_total"]["value"]) * scale == Fraction(expected_amount), by_key["rounded_total"]
            assert by_key["determination:1"]["inputs"] == [], by_key["determination:1"]
            assert [(i["port"], i["key"]) for i in by_key["determination:2"]["inputs"]] == [
                ("rounded_total", "rounded_total"), ("prior_determination", "determination:1")
            ], by_key["determination:2"]
            assert [(i["port"], i["key"]) for i in by_key["pv"]["inputs"]] == [
                ("contribution_pv", f"pv:{o}") for o in expected_ordinals
            ], by_key["pv"]
            assert sum(Fraction(by_key[f"pv:{o}"]["value"]) for o in expected_ordinals) == Fraction(by_key["pv"]["value"]), by_key

    current_lifecycle = inspect(close)
    assert current_lifecycle["valuation"]["remainingValue"] == "1", current_lifecycle["valuation"]
    check_dated_schedule(
        close,
        expected_amount=817,
        expected_paid=816,
        expected_outstanding=1,
        expected_pv=1,
        expected_cash="PartPaid",
        expected_day3_price=14,
        expected_day3_obs_id=correction,
        expected_ordinals=[1, 2],
    )
    check_dated_schedule(
        pinned,
        expected_amount=816,
        expected_paid=816,
        expected_outstanding=0,
        expected_pv=0,
        expected_cash="Paid",
        expected_day3_price=13,
        expected_day3_obs_id=identity("7", 8700003),
        expected_ordinals=[1],
    )
    assert (
        query(
            f"SELECT count(*) FROM settlement_data.swap_occurrences WHERE trade_id='{trade}' AND membership_ordinal=1;"
        ).strip()
        == "1"
    )
    # Final carry is an explicit different price source; earlier daily samples
    # keep their prices and each of the last four observations carries final 50.
    paid_trade = trade
    carry = deepcopy(body)
    carry["operationId"] = str(uuid4())
    source = carry["scheduled"]["second"]["periods"][0]["floating"]
    source["curve"] = "future_carry"
    source["contractObservations"]["expiryPolicy"] = "carry_final_settlement"
    source["contractObservations"]["selection"] = {
        "mode": "exact",
        "contract": prices[0]["contractObservation"]["contract"]["key"],
        "promptOffset": None,
        "roll": None,
        "boundaries": None,
    }
    trade = c.call("swaps/book", carry)["tradeId"]
    carry_p = preview(close)
    carry_value = c.call("swaps/settlement/preview", carry_p)
    assert Fraction(carry_value["calculation"]["amount"]) == 859
    carry_prices = carry_value["calculation"]["prices"]
    assert len({x["lineage"][0]["id"] for x in carry_prices[-4:]}) == 1
    carry_request = command(carry_p, carry_value, 0)
    carry_result = c.act("swap.determine", carry_request)
    assert (
        carry_result["total"] == "859"
        and c.act("swap.determine", carry_request) == carry_result
    )
    print(
        "PASS dated-observation cash: finality, exact source evidence, gross determination, retry, payment, correction, stale refusal and retained replay"
    )
    return {
        "paidTradeId": paid_trade,
        "carryTradeId": trade,
        "paidContext": pinned,
        "currentContext": close,
        "correctedBase": "1",
        "carryBase": "859",
    }


def check_unavailable_redetermination(c, settlement):
    """Posted cash survives missing revised prices; a new determination does not."""
    c.call('profile', {'profile': 'trader'})
    try:
        for trade, expected in ((settlement['paidTradeId'], settlement['correctedBase']),
                                (settlement['carryTradeId'], settlement['carryBase'])):
            selected = settlement['currentContext']
            held = c.call('swaps/settlement/inspect', dict(context=selected, tradeId=trade, revision=None,
                duePolicy='swap_due_nominal_v1', recognitionPolicy='swap_completed_period_trading_pnl_v1'))
            assert held['valuation']['remainingValue'] == expected, held
            missing = c.call('swaps/settlement/preview', dict(context=selected, tradeId=trade,
                expectedRevision=1, membershipOrdinal=1, paymentOrdinal=0, currency=held['currency'],
                decimalPlaces=2, roundingPolicy='currency_minor_units_to_even_v1'), expected=422)
            assert missing['code'] == 'missing_observation', missing
    finally:
        c.call('profile', {'profile': 'risk'})
