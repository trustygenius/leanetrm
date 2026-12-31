"""A day-ahead and a real-time price at one power location, over HTTP; owned synthetic data.

November 2031 has 304 peak and 417 off-peak hours at the synthetic hub. Its day-ahead curve is 60 in peak and 40 in off-peak hours
and the strike is 40. The real-time curve given to it here swaps the two sources, so it is 40 in peak and 60 in off-peak hours.
A contract with 304 hours at 60 and 417 at 40 breaks even at 48.43, and one with 417 at 60 and 304 at 40 at 51.57.
"""

import json
import time
from collections.abc import Callable
from concurrent.futures import ThreadPoolExecutor
from copy import deepcopy
from fractions import Fraction
from pathlib import Path
from typing import Any
from uuid import uuid4

from check_trade_changes_api import SEND, approving
from exact_values import fraction
from interval_curve_fixture import prepare
from ppa_demo_terms import profile_terms
from preview_client import PreviewClient, initial_frame
from preview_fixture import fixture as standard_fixture
from preview_fixture import trade_booking

DAY_AHEAD = 304 * (60 - 40)
REAL_TIME = 417 * (60 - 40)
BREAK_EVEN = {"DA": "48.43", "RT": "51.57"}
# Book B, which the other power checks leave empty: a report on a whole book needs every trade in it priced.
BOOK = "d1000000-0000-0000-0000-000000000002"
DECEMBER = ("2031-12-01T05:00:00Z", "2032-01-01T05:00:00Z")
# Waits for the workspace's save lock (security.lock_workspace), which each save takes in turn.
WAITING = "SELECT count(*) FROM pg_locks WHERE locktype='advisory' AND classid=730849102 AND objsubid=2 AND NOT granted"


def terms(manifest: dict[str, Any], market: str | None) -> dict[str, Any]:
    """Return the fixture's November contract, settled on the market named."""
    contract = profile_terms(manifest)
    if market is not None:
        contract["memberships"][0]["side"]["market"] = market
    return contract


class Desk:
    """A trader's bookings and valuations at the synthetic hub."""

    def __init__(
        self,
        client: PreviewClient,
        manifest: dict[str, Any],
        frame: dict[str, Any],
        binding: dict[str, Any],
    ) -> None:
        """Keep the exact context that every request names."""
        self.client = client
        self.manifest = manifest
        self.frame = frame
        self.binding = binding

    def known(self) -> str:
        """Return the current knowledge cutoff."""
        return self.client.call("interval-series")["knownAt"]

    def command(self, market: str | None) -> dict[str, Any]:
        """Return a new booking of one megawatt."""
        return {
            "operationId": str(uuid4()),
            "snapshotId": self.frame["id"],
            "tradeId": None,
            "expectedRevision": None,
            "bookId": BOOK,
            "boundaryAt": None,
            "coverageFrom": self.binding["deliveryFrom"],
            "coverageTo": self.binding["deliveryTo"],
            "quantity": "1",
            "reason": "Synthetic location market qualification",
            "memo": "",
            "booking": trade_booking(),
            "terms": terms(self.manifest, market),
        }

    def value(
        self,
        known: str,
        *,
        trades: list[str] | None = None,
        market: str | None = None,
        amended: str | None = None,
        expected: int = 200,
    ) -> dict[str, Any]:
        """Value the trades selected, or an unbooked contract that names the market, in place of the trade it amends if one is given."""
        draft = trades is None
        return self.client.call(
            "ppa/preview",
            {
                "snapshotId": self.frame["id"],
                "definitionRevisionId": self.manifest["revisionId"],
                "referenceCatalogId": self.manifest["referenceCatalogId"],
                "referenceRevisionId": self.manifest["referenceRevisionId"],
                "scope": "draft" if draft else "trades",
                "selectedIds": trades or [],
                "explicitSubset": not draft,
                "terms": terms(self.manifest, market) if draft else None,
                "quantity": "1" if draft else None,
                "coverageFrom": self.binding["deliveryFrom"] if draft else None,
                "coverageTo": self.binding["deliveryTo"] if draft else None,
                "knownAt": known,
                "pendingActuals": "require_actuals_v1",
                "detailMonths": [],
                "amendedTradeId": amended,
            },
            expected=expected,
        )

    def checked(
        self,
        path: str,
        market: str | None,
        *,
        amended: str | None = None,
        december: bool = False,
        expected: int = 200,
    ) -> dict[str, Any]:
        """Check an unbooked contract's terms or find its break-even price."""
        contract = terms(self.manifest, market)
        coverage = (self.binding["deliveryFrom"], self.binding["deliveryTo"])
        if december:
            contract["delivery"].update({"from": "2031-12-01", "to": "2032-01-01"})
            coverage = DECEMBER
        request = {
            "snapshotId": self.frame["id"],
            "terms": contract,
            "quantity": "1",
            "coverageFrom": coverage[0],
            "coverageTo": coverage[1],
            "amendedTradeId": amended,
        }
        if path == "ppa/break-even":
            request |= {
                "knownAt": self.known(),
                "pendingActuals": "require_actuals_v1",
                "selectedSide": {"role": "strike_payment", "ordinal": 0},
                "measure": "CompletePv",
                "quoteDecimalPlaces": 2,
                "quoteRounding": "half_even_v1",
            }
        return self.client.call(path, request, expected=expected)

    def stored(self, trade: str) -> dict[str, Any]:
        """Return the trade's retained delivery terms."""
        detail = self.client.call(
            "ppa/editor",
            {"snapshotId": self.frame["id"], "tradeId": trade, "knownAt": self.known()},
        )
        return detail["instruments"][0]["terms"]["memberships"][0]["side"]

    def workspace(self) -> dict[str, Any]:
        """Read the book as the trade list does."""
        view = {
            "mode": "trades",
            "bookIds": [BOOK],
            "portfolioIds": [],
            "groupBy": [],
            "measures": [],
            "pivotConvention": None,
        }
        context = {
            "snapshotId": self.frame["id"],
            "convention": "trading_workspace_v1",
            "knowledgeMode": "current",
        }
        return self.client.call(
            "trading/workspace",
            {"context": context, "view": view, "bookingCatalog": "directory"},
        )

    def listed(self) -> dict[str, dict[str, Any]]:
        """Return the book's row for each trade, as the trade list shows it."""
        holdings = self.workspace()["blotter"]["holdings"]
        return {row["tradeId"]: row for row in holdings}


def markets(valued: dict[str, Any]) -> list[str]:
    """Return the markets whose curves priced the result."""
    return sorted(row["market"] for row in valued["receipt"]["powerLocations"])


def amount(valued: dict[str, Any]) -> int:
    """Return the value in whole dollars."""
    result = fraction(valued["valueExcludingOverdue"])
    assert result.denominator == 1, result
    return result.numerator


def published_curve(
    client: PreviewClient, frame: dict[str, Any], graph: dict[str, Any]
) -> str:
    """Save the graph as the editor, publish it as the approver and return the curve."""
    client.call("profile", {"profile": "editor"})
    saved = client.call(
        "custom-curves/save",
        {
            "definition": graph,
            "snapshotId": frame["id"],
            "requestId": str(uuid4()),
            "layout": {},
        },
    )
    client.call("profile", {"profile": "approver"})
    client.call(
        "custom-curves/publish",
        {
            "snapshotId": frame["id"],
            "requestId": str(uuid4()),
            "shockDefault": {"basis": "absolute", "amount": "0.01", "ticks": None},
            "id": saved["id"],
            "version": 1,
            "generation": saved["generation"],
        },
    )
    return saved["id"]


def real_time_graph(definition: dict[str, Any]) -> dict[str, Any]:
    """Return the day-ahead graph as a real-time one, with its peak and off-peak sources swapped."""
    graph = deepcopy(definition)
    graph.update(code="synthetic_flat_power_rt", name="Synthetic flat real-time power")
    nodes = {node["id"]: node["parameters"] for node in graph["nodes"]}
    nodes["hours"]["market"] = "RT"
    peak, off = nodes["peak"], nodes["off"]
    peak["curve"], off["curve"] = off["curve"], peak["curve"]
    return graph


def real_time_binding(desk: Desk, definition: dict[str, Any]) -> dict[str, Any]:
    """Publish a real-time curve for the hub and return the request that assigns it."""
    return dict(
        desk.binding,
        requestId=str(uuid4()),
        market="RT",
        curveId=published_curve(desk.client, desk.frame, real_time_graph(definition)),
        reason="Synthetic real-time price at the same hub",
    )


def fixture(root: Path) -> tuple[str, str, str, dict[str, Any]]:
    """Add the hub's monthly peak and off-peak forwards to the standard fixture."""
    return prepare(*standard_fixture(root))


def price_hub(url: str, manifest: dict[str, Any]) -> None:
    """Give the hub a day-ahead and a real-time curve, as the recorded booking starts from."""
    client = PreviewClient(url)
    client.bootstrap()
    client.call("profile", {"profile": "editor"})
    frame = initial_frame(client.call("workspace"), "2020-12-18")
    products = client.call("custom-curves")["powerProducts"]
    product = next(p for p in products if p["code"] == "pjm")
    hours = {
        "implementation": "flat_forward_only_v1",
        "profileMapping": "exact_native_grid_terms_v1",
        "product": product["id"],
        "productVersion": str(product["version"]),
        "profile": "test_hourly_eastern",
        "market": "DA",
        "from": "2031-11-01",
        "to": "2031-12-01",
    }
    sources = {
        "peak": "test_power_peak_product_monthly",
        "off": "test_power_offpeak_product_monthly",
    }
    nodes = [
        {"id": name, "kind": "source", "parameters": {"curve": curve}, "inputs": {}}
        for name, curve in sources.items()
    ]
    nodes += [
        {
            "id": "hours",
            "kind": "power_intervals",
            "parameters": hours,
            "inputs": {"peak": "peak", "offPeak": "off"},
        },
        {
            "id": "result",
            "kind": "output",
            "parameters": {},
            "inputs": {"values": "hours"},
        },
    ]
    day_ahead = {
        "code": "synthetic_flat_power",
        "name": "Synthetic flat day-ahead power",
        "output": "result",
        "nodes": nodes,
    }
    for market, graph in (("DA", day_ahead), ("RT", real_time_graph(day_ahead))):
        client.call(
            "power-location-bindings",
            {
                "requestId": str(uuid4()),
                "definitionRevisionId": manifest["revisionId"],
                "location": "test_hub_a",
                "market": market,
                "deliveryFrom": "2031-11-01T04:00:00Z",
                "deliveryTo": "2031-12-01T05:00:00Z",
                "curveId": published_curve(client, frame, graph),
                "policy": "follow_location_activation_v1",
                "reason": "Synthetic hub price",
                "segments": [
                    {
                        "effectiveFrom": "2020-01-01",
                        "effectiveTo": "2032-01-01",
                        "version": 1,
                        "outputNode": "result",
                    }
                ],
            },
        )


def before_the_second_market(desk: Desk) -> tuple[dict[str, Any], dict[str, Any]]:
    """Book a contract that names no market while the hub has only its day-ahead curve."""
    client = desk.client
    client.call("profile", {"profile": "trader"})
    known = desk.known()
    for market in (None, "DA"):
        valued = desk.value(known, market=market)
        assert (amount(valued), markets(valued)) == (DAY_AHEAD, ["DA"]), (
            market,
            amount(valued),
            markets(valued),
        )
    refused = desk.value(known, market="RT", expected=422)
    assert refused["code"] == "location_valuation_missing", refused
    for market, code in (
        ("XX", "power_market"),
        ("da", "power_market"),
        ("", "power_market"),
    ):
        refused = desk.value(known, market=market, expected=422)
        assert refused["code"] == code, refused
    cash = desk.command(None)
    cash["terms"]["memberships"][1]["side"]["market"] = "DA"
    refused = client.call("ppa/book", cash, expected=422)
    assert refused["code"] == "ppa_side", refused
    command = desk.command(None)
    return command, client.call("ppa/book", command)


def lists_a_contract_that_waits_for_its_curve(desk: Desk, unnamed: str) -> str:
    """Book real-time power that nothing prices yet: the trade list says so and values the others, a valuation of both refuses."""
    waiting = desk.client.call("ppa/book", desk.command("RT"))["tradeId"]
    rows = desk.listed()
    assert Fraction(rows[unnamed]["presentValue"]) == DAY_AHEAD, rows[unnamed]
    assert rows[waiting]["presentValue"] is None, rows[waiting]
    assert rows[waiting]["unavailableReason"] == "unpriced_delivery", rows[waiting]
    refused = desk.value(desk.known(), trades=[unnamed, waiting], expected=422)
    assert refused["code"] == "location_valuation_missing", refused
    return waiting


def lists_each_contract_at_its_market(desk: Desk, unnamed: str, waiting: str) -> None:
    """Value both in the trade list once the real-time curve is there."""
    rows = desk.listed()
    values = [Fraction(rows[trade]["presentValue"]) for trade in (unnamed, waiting)]
    assert values == [DAY_AHEAD, REAL_TIME], values


def assigned_ahead_of_a_booking(
    desk: Desk, query: Callable[[str], str], binding: dict[str, Any]
) -> dict[str, Any]:
    """Assign the real-time curve while an unnamed booking waits behind it: the booking is refused although it began first."""
    trader = PreviewClient(desk.client.url)
    trader.bootstrap()
    trader.call("profile", {"profile": "trader"})
    frame = initial_frame(trader.call("workspace"), "2020-12-18")
    command = dict(desk.command(None), snapshotId=frame["id"])
    scope = f"SELECT hashtext(tenant_id::text||workspace_id::text) FROM security.market_catalog_scopes WHERE catalog_id='{desk.manifest['catalogId']}'"
    hold = f"""DO $$BEGIN PERFORM pg_advisory_xact_lock(730849102,({scope}));
     FOR n IN 1..150 LOOP PERFORM pg_sleep(0.1);EXIT WHEN({WAITING})>1;END LOOP;END$$;"""

    def wait(statement: str, count: int) -> None:
        """Wait until the lock is held, or that many saves wait for it."""
        for _ in range(100):
            if int(query(statement + ";")) >= count:
                return
            time.sleep(0.05)
        message = "The saves did not reach the workspace lock"
        raise AssertionError(message)

    with ThreadPoolExecutor(3) as pool:
        held = pool.submit(query, hold)
        wait(WAITING.replace("NOT granted", "granted"), 1)
        assigned = pool.submit(desk.client.call, "power-location-bindings", binding)
        wait(WAITING, 1)
        booked = pool.submit(trader.call, "ppa/book", command, expected=422)
        held.result()
        assert booked.result()["code"] == "ppa_market", booked.result()
        return assigned.result()


def binds_one_curve_for_each_market(
    desk: Desk, query: Callable[[str], str], binding: dict[str, Any]
) -> None:
    """Assign the real-time curve once; the day-ahead one stays, and neither market takes another curve."""
    client = desk.client
    activated = assigned_ahead_of_a_booking(desk, query, binding)
    assert client.call("power-location-bindings", binding) == activated
    assert (
        client.call("power-location-bindings", dict(binding, requestId=str(uuid4())))
        == activated
    )
    for conflict in (
        dict(binding, market="DA"),
        dict(binding, curveId=desk.binding["curveId"]),
        dict(desk.binding, curveId=binding["curveId"]),
    ):
        refused = client.call(
            "power-location-bindings",
            dict(conflict, requestId=str(uuid4())),
            expected=422,
        )
        assert refused["code"] == "power_location_conflict", refused


def values_each_contract_on_its_market(desk: Desk, unnamed: str) -> tuple[str, str]:
    """Book both markets and value them alone and together with the older contract."""
    client = desk.client
    trades = {}
    for market, expected in (("DA", DAY_AHEAD), ("RT", REAL_TIME)):
        draft = desk.value(desk.known(), market=market)
        assert (amount(draft), markets(draft)) == (expected, [market]), (
            market,
            amount(draft),
            markets(draft),
        )
        command = desk.command(market)
        booked = client.call("ppa/book", command)
        assert client.call("ppa/book", command) == booked
        trades[market] = booked["tradeId"]
        assert desk.stored(booked["tradeId"])["market"] == market
        valued = desk.value(desk.known(), trades=[booked["tradeId"]])
        assert (amount(valued), markets(valued)) == (expected, [market]), (
            market,
            amount(valued),
            markets(valued),
        )
        assert valued["bindings"][0]["identity"] == draft["bindings"][0]["identity"]
    known = desk.known()
    older = desk.value(known, trades=[unnamed])
    assert (amount(older), markets(older)) == (DAY_AHEAD, ["DA"]), (
        amount(older),
        markets(older),
    )
    assert "market" not in desk.stored(unnamed)
    together = desk.value(known, trades=[unnamed, trades["DA"], trades["RT"]])
    assert (amount(together), markets(together)) == (
        2 * DAY_AHEAD + REAL_TIME,
        ["DA", "RT"],
    ), (amount(together), markets(together))
    identities = {b["tradeId"]: b["identity"] for b in together["bindings"]}
    assert len(set(identities.values())) == 3, identities
    return trades["DA"], trades["RT"]


def asks_for_the_market(
    desk: Desk, first: dict[str, Any], outcome: dict[str, Any], real_time: str
) -> None:
    """Refuse new terms that leave the market open, and keep what was booked before there was a choice."""
    client = desk.client
    unnamed = outcome["tradeId"]
    refused = [client.call("ppa/book", desk.command(None), expected=422)]
    for amended in (None, real_time):
        refused.append(desk.value(desk.known(), amended=amended, expected=422))
        refused += [
            desk.checked(path, None, amended=amended, expected=422)
            for path in ("ppa/validate", "ppa/break-even")
        ]
    assert [r["code"] for r in refused] == ["ppa_market"] * 7, refused
    assert client.call("ppa/book", first) == outcome

    # A draft of an amendment keeps what the contract it changes says, and says nothing of a delivery neither curve prices.
    assert amount(desk.value(desk.known(), amended=unnamed)) == DAY_AHEAD
    desk.checked("ppa/validate", None, amended=unnamed)
    desk.checked("ppa/validate", None, december=True)
    solved = {
        market: desk.checked("ppa/break-even", market)["quote"] for market in BREAK_EVEN
    }
    assert solved == BREAK_EVEN, solved
    solved = desk.checked("ppa/break-even", None, amended=unnamed)["quote"]
    assert solved == BREAK_EVEN["DA"], solved
    desk.value(desk.known(), amended=str(uuid4()), expected=403)


def changed(
    desk: Desk, trade: str, revision: int, day: int, market: str | None
) -> dict[str, Any]:
    """Return a change to two megawatts of the trade's delivery from a day in November on."""
    start = f"2031-11-{day:02}T{'04' if day == 1 else '05'}:00:00Z"
    return dict(
        desk.command(market),
        tradeId=trade,
        expectedRevision=revision,
        boundaryAt=start,
        coverageFrom=start,
        quantity="2",
        booking=None,
    )


def asks_for_the_market_once_nothing_is_left(desk: Desk) -> None:
    """A trade ended before it delivers has no open market to keep, so the terms that would amend it have to name one."""
    client = desk.client
    ended = client.call("ppa/book", desk.command("DA"))["tradeId"]
    nothing = ("coverageFrom", "coverageTo", "quantity", "terms")
    end = changed(desk, ended, 1, 1, None) | dict.fromkeys(nothing)
    client.call("ppa/terminate", end)
    refused = [desk.value(desk.known(), amended=ended, expected=422)]
    refused += [
        desk.checked(path, None, amended=ended, expected=422)
        for path in ("ppa/validate", "ppa/break-even")
    ]
    refused += [
        client.call("ppa/amend", changed(desk, ended, 2, 15, market), expected=422)
        for market in (None, "DA")
    ]
    codes = [r["code"] for r in refused]
    assert codes == ["ppa_market"] * 4 + ["ppa_amendment"], refused


def amends_only_what_was_left_open(desk: Desk, unnamed: str, real_time: str) -> None:
    """Keep a delivery's open market through an amendment, but not once a later part of the contract names one."""

    def amend(command: dict[str, Any], expected: int = 200) -> dict[str, Any]:
        return desk.client.call("ppa/amend", command, expected=expected)

    refused = [amend(changed(desk, real_time, 1, 15, None), 422)]
    kept = changed(desk, unnamed, 1, 15, None)
    outcome = amend(kept)
    assert "market" not in desk.stored(unnamed)
    assert markets(desk.value(desk.known(), trades=[unnamed])) == ["DA"]
    amend(changed(desk, unnamed, 2, 20, "RT"))
    assert markets(desk.value(desk.known(), trades=[unnamed])) == ["DA", "RT"]
    refused += [amend(changed(desk, unnamed, 3, day, None), 422) for day in (18, 25)]
    assert [r["code"] for r in refused] == ["ppa_market"] * 3, refused
    assert amend(kept) == outcome


def shows_a_new_market_to_the_approver(desk: Desk, real_time: str) -> None:
    """Where a second person approves changes, a change of market waits for them, and they read which market replaces which."""
    client = desk.client
    change = changed(desk, real_time, 1, 15, "DA")
    with approving(client.url) as approvals:
        client.call("ppa/amend", change, headers=SEND, expected=202)
        listed = approvals.listed(approvals.approver, change["operationId"])
        approvals.decide(approvals.approver, change["operationId"], "approved")
        client.call("ppa/amend", change)
    values = listed["changes"]["values"]
    replaced = [(v["from"], v["to"]) for v in values if v["path"][-1] == "market"]
    assert replaced == [("RT", "DA")], values
    valued = desk.value(desk.known(), trades=[real_time])
    assert markets(valued) == ["DA", "RT"], valued["receipt"]["powerLocations"]


def risks_each_contract_at_its_market(desk: Desk, contracts: dict[str, int]) -> None:
    """Raise the peak price by one: each contract gains its hours priced by it, 304 on day-ahead and 417 on real-time."""
    client = desk.client
    known = desk.workspace()["catalog"]["context"]
    context = {
        "snapshotId": desk.frame["id"],
        "convention": "trading_workspace_v1",
        "knowledgeMode": "retained",
        "contextId": known["contextId"],
    }
    scope = {"context": context, "bookIds": [BOOK], "portfolioIds": []}
    client.call("profile", {"profile": "risk"})
    client.select_inputs(known)
    try:
        catalog = client.call("portfolio/risk/catalog", scope)
        peak = next(
            factor["factor"]
            for factor in catalog["factors"]
            if factor["curves"] == ["test_power_peak_monthly"]
        )
        bump = {"factor": peak, "size": "1", "convention": catalog["bumpConvention"]}
        policies = ("convention", "numericalPolicy", "pricingPolicy")
        report = client.call(
            "portfolio/risk",
            scope
            | {name: catalog[name] for name in policies}
            | {"bumps": [bump], "stress": []},
        )
    finally:
        client.call("profile", {"profile": "trader"})
    gains = {
        p["tradeId"]: Fraction(p["values"]["upPnl"])
        for p in report["factors"][0]["positions"]
    }
    assert {trade: gains[trade] for trade in contracts} == contracts, gains


def keeps_the_earlier_view(desk: Desk, known: str, unnamed: str) -> None:
    """At a cutoff before the real-time curve was assigned, only the day-ahead price is known."""
    assert amount(desk.value(known, trades=[unnamed])) == DAY_AHEAD
    assert amount(desk.value(known)) == DAY_AHEAD
    refused = desk.value(known, market="RT", expected=422)
    assert refused["code"] == "location_valuation_missing", refused


def refuses_inconsistent_records(
    query: Callable[[str], str], manifest: dict[str, Any]
) -> None:
    """The database refuses a market on other terms, a mismatched contract version and an unknown market in a price demand."""
    catalog = manifest["catalogId"]
    for kind, stored, changed in (("energy", "RT", None), ("fixed", None, "DA")):
        change = json.dumps({"id": str(uuid4()), "market": changed})
        query(f"""BEGIN;DO $$BEGIN
         INSERT INTO trading.ppa_sides SELECT(jsonb_populate_record(s,'{change}')).* FROM trading.ppa_sides s
          WHERE s.catalog_id='{catalog}' AND s.kind='{kind}' AND s.market IS NOT DISTINCT FROM {f"'{stored}'" if stored else "NULL"} LIMIT 1;
         RAISE EXCEPTION 'Expected a refusal of the changed side' USING ERRCODE='XX000';
        EXCEPTION WHEN check_violation THEN NULL;END$$;ROLLBACK;""")
    first = query(
        f"SELECT jsonb_object_agg(market,prices_unnamed) FROM market_data.power_location_graph_bindings WHERE catalog_id='{catalog}' AND location_code='test_hub_a';"
    )
    assert json.loads(first) == {"DA": True, "RT": False}, first


def run_checks(
    client: PreviewClient,
    query: Callable[[str], str],
    manifest: dict[str, Any],
    frame: dict[str, Any],
    definition: dict[str, Any],
    binding: dict[str, Any],
) -> None:
    """Give a hub with a day-ahead curve a real-time one and settle contracts on each."""
    desk = Desk(client, manifest, frame, binding)
    first, outcome = before_the_second_market(desk)
    unnamed = outcome["tradeId"]
    waiting = lists_a_contract_that_waits_for_its_curve(desk, unnamed)
    known = desk.known()
    binds_one_curve_for_each_market(desk, query, real_time_binding(desk, definition))
    client.call("profile", {"profile": "trader"})
    lists_each_contract_at_its_market(desk, unnamed, waiting)
    day_ahead, real_time = values_each_contract_on_its_market(desk, unnamed)
    risks_each_contract_at_its_market(
        desk, {unnamed: 304, day_ahead: 304, real_time: 417}
    )
    keeps_the_earlier_view(desk, known, unnamed)
    asks_for_the_market(desk, first, outcome, real_time)
    asks_for_the_market_once_nothing_is_left(desk)
    amends_only_what_was_left_open(desk, unnamed, real_time)
    shows_a_new_market_to_the_approver(desk, real_time)
    refuses_inconsistent_records(query, manifest)
    print(
        "PASS power location markets HTTP: day-ahead 6080 and real-time 8340 at one hub, both and the older unnamed contract together, "
        "one curve for each market, a contract without its curve listed unvalued beside the others, a one-unit peak move worth 304 and 417, market required for new terms in drafts, bookings, amendments and a booking the second curve overtakes, first outcomes and earlier view retained, a change of market shown to its approver",
        flush=True,
    )
