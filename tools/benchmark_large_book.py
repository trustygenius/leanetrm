"""One book of up to 10,000 mixed trades: booking, the trade list and risk, in an owned preview.

Workload: two thirds are futures on one of the example's contracts, two ninths are one-month financial swaps that each have
their own fixed price, and one ninth are three-month heat-rate swaps that each have their own spread. Every booking
copies a request the standard example makes and goes through the ordinary booking API. CLIENTS clients grow the book.
The last bookings before each size are made by one client, so its times hold no waiting for another client.

At each size, one unmeasured pass, then SAMPLES of each read by one client:
- the trade list as one page, and as the stream the screen uses (time to its first rows and to its last frame)
- risk on one factor, summed by book and in full position detail
- risk on as many factors as one request admits, summed by book. The daily close values a book by the same code over the
  factors of its own definition; the close's job, which also publishes the result, is not measured
Each read values the whole book again, and its time includes the client's decoding of the answer. A read the application
refuses, such as one that reaches its time limit, is reported as refused with its time and never as a measurement. An
answer that omits a trade, leaves one unvalued or differs from another read fails the run.
"""

import json
import math
import statistics
import threading
import time
from collections.abc import Callable, Sequence
from copy import deepcopy
from datetime import UTC, datetime
from decimal import Decimal
from itertools import pairwise
from pathlib import Path
from typing import Any
from uuid import uuid4

from benchmark_interval_series import environment
from benchmark_ppa_http import ProcessRssSampler, api_artifacts
from check_blotter_stream import STREAM, rows
from check_blotter_valuation_status import risk_request
from preview_client import PreviewClient, initial_frame
from seed_demo_instruments import heat_rate_commands
from seed_preview_positions import BOOKS, seed_positions
from seed_preview_swaps import seed_swaps

SIZES = (1_000, 5_000, 10_000)
SAMPLES = 5
CLIENTS = 4
# Bookings of each kind that one client makes before each size is measured.
SOLO = 10
# A client signs in again after this long, because the preview ends a session after 30 minutes.
SESSION_SECONDS = 600
BOOK = BOOKS[1]
CLOSE = "2020-12-18"
KINDS = ("future", "monthlySwap", "threeMonthSwap")
# The first days of the months a heat-rate swap covers, and of the month after them.
MONTHS = ("2021-01-01", "2021-02-01", "2021-03-01", "2021-04-01")
CLIENT_TIMEOUT = 90
# The largest body the application admits on the risk route.
REQUEST_BYTES = 32 * 1024


class RecordingClient(PreviewClient):
    """Keep the booking requests the example's own seeds make."""

    def __init__(self, url: str) -> None:
        """Start with no recorded booking."""
        super().__init__(url)
        self.booked: list[tuple[str, dict[str, Any]]] = []

    def call(self, path: str, body: Any = None, *args: Any, **kwargs: Any) -> Any:
        """Record a booking request, then send it."""
        if path in ("futures/book", "swaps/book"):
            self.booked.append((path, deepcopy(body)))
        return super().call(path, body, *args, **kwargs)


def templates(
    url: str, run_id: str, owned_root: Path
) -> dict[str, list[dict[str, Any]]]:
    """Seed the standard example's futures and swaps and return its booking requests by kind."""
    client = RecordingClient(url)
    seed_positions(url, run_id, owned_root, client=client)
    seed_swaps(url, run_id, owned_root, client=client)
    return {
        "future": [
            body
            for path, body in client.booked
            if path == "futures/book" and body["bookId"] == BOOK
        ],
        "monthlySwap": [
            body
            for path, body in client.booked
            if path == "swaps/book" and body["quantity"] == "1000000"
        ],
        "threeMonthSwap": [three_months(body) for body in heat_rate_commands(client)],
    }


def three_months(body: dict[str, Any]) -> dict[str, Any]:
    """The same swap with a period in each of the three months, on both sides."""
    body = deepcopy(body)
    for side in ("first", "second"):
        (month,) = body["scheduled"][side]["periods"]
        body["scheduled"][side]["periods"] = [
            {
                **month,
                "floating": {
                    **month["floating"],
                    "deliveryFrom": start,
                    "deliveryTo": end,
                },
            }
            for start, end in pairwise(MONTHS)
        ]
    return body


def booking(
    requests: dict[str, list[dict[str, Any]]], kind: str, number: int
) -> tuple[str, dict[str, Any]]:
    """The path and body that book trade `number`, a trade of this kind with economic terms of its own."""
    body = deepcopy(requests[kind][number % len(requests[kind])])
    body |= {"operationId": str(uuid4()), "bookId": BOOK}
    own = Decimal(number + 1) / 1000
    if kind == "future":
        body["lots"] = str(1 + number % 7)
        return "futures/book", body
    if kind == "monthlySwap":
        body["fixed"]["price"] = str(Decimal(body["fixed"]["price"]) + own)
    else:
        for month in body["scheduled"]["first"]["periods"]:
            month["floating"]["spread"] = str(own)
    return "swaps/book", body


def kind_of(number: int) -> str:
    """Two futures in three trades; every third swap covers three months."""
    return "future" if number % 3 else "monthlySwap" if number % 9 else "threeMonthSwap"


def session(url: str, profile: str) -> PreviewClient:
    """A client signed in under the profile."""
    client = PreviewClient(url)
    client.bootstrap()
    client.call("profile", {"profile": profile})
    return client


def summary(values: Sequence[float]) -> dict[str, float]:
    """The count, median, 95th percentile and slowest of some times in milliseconds."""
    ordered = sorted(values)
    return {
        "count": len(ordered),
        "p50Ms": statistics.median(ordered),
        "p95Ms": ordered[math.ceil(len(ordered) * 0.95) - 1],
        "maximumMs": ordered[-1],
    }


class Growth:
    """Books trades into one book and keeps how long each took."""

    def __init__(self, url: str, requests: dict[str, list[dict[str, Any]]]) -> None:
        """Count trades from the first one this run books."""
        self.url, self.requests, self.next = url, requests, 0
        self.lock = threading.Lock()

    def book(
        self,
        numbers: Callable[[], tuple[int, str] | None],
        times: dict[str, list[float]],
    ) -> None:
        """Book the trades one client is handed until there are none left."""
        client, signed_in = session(self.url, "trader"), time.monotonic()
        while (selected := numbers()) is not None:
            if time.monotonic() - signed_in > SESSION_SECONDS:
                client, signed_in = session(self.url, "trader"), time.monotonic()
            number, kind = selected
            path, body = booking(self.requests, kind, number)
            started = time.perf_counter()
            client.call(path, body, timeout=CLIENT_TIMEOUT)
            elapsed = (time.perf_counter() - started) * 1000
            with self.lock:
                times[kind].append(elapsed)

    def together(self, count: int) -> dict[str, Any]:
        """Book `count` trades of the mix with CLIENTS clients at once."""
        times: dict[str, list[float]] = {kind: [] for kind in KINDS}
        failures: list[BaseException] = []
        last = self.next + count

        def numbers() -> tuple[int, str] | None:
            with self.lock:
                if failures or self.next >= last:
                    return None
                number, self.next = self.next, self.next + 1
                return number, kind_of(number)

        def work() -> None:
            try:
                self.book(numbers, times)
            except BaseException as error:  # noqa: BLE001 - raised again by the thread that started this one
                failures.append(error)

        started = time.perf_counter()
        clients = [
            threading.Thread(target=work, name=f"booking-{n}") for n in range(CLIENTS)
        ]
        for client in clients:
            client.start()
        for client in clients:
            client.join()
        if failures:
            raise failures[0]
        elapsed = time.perf_counter() - started
        return {
            "clients": CLIENTS,
            "trades": count,
            "tradesPerSecond": count / elapsed,
            "byKind": {
                kind: summary(values) for kind, values in times.items() if values
            },
        }

    def alone(self) -> dict[str, Any]:
        """Book SOLO trades of each kind with one client."""
        times: dict[str, list[float]] = {kind: [] for kind in KINDS}
        planned = iter(
            [(self.next + n, KINDS[n % len(KINDS)]) for n in range(SOLO * len(KINDS))]
        )
        self.book(lambda: next(planned, None), times)
        self.next += SOLO * len(KINDS)
        return {
            "clients": 1,
            "byKind": {kind: summary(values) for kind, values in times.items()},
        }


class Refused(Exception):
    """The application refused a read or did not answer it in time."""


def answered(read: Callable[[], Any]) -> Any:
    """What a client call returns, or Refused; a client raises AssertionError for any status but success."""
    try:
        return read()
    except (AssertionError, OSError) as error:
        raise Refused(str(error)[-400:]) from error


def sampled(read: Callable[[], dict[str, float]]) -> dict[str, Any]:
    """One unmeasured read, then SAMPLES; a refused read ends the samples and is reported instead."""
    samples: dict[str, list[float]] = {}
    for number in range(SAMPLES + 1):
        started = time.perf_counter()
        try:
            measured = read()
        except Refused as refusal:
            return {
                "refusedAfterMs": (time.perf_counter() - started) * 1000,
                "refusal": str(refusal),
            }
        if number:
            for name, value in measured.items():
                samples.setdefault(name, []).append(value)
    return {
        "samples": samples,
        "p50": {name: statistics.median(values) for name, values in samples.items()},
    }


def trade_list_request(context: dict[str, Any]) -> dict[str, Any]:
    """The request of the screen's trade list for the book."""
    view = {
        "mode": "trades",
        "bookIds": [BOOK],
        "portfolioIds": [],
        "groupBy": [],
        "measures": [],
        "pivotConvention": None,
        "priceNumericalPolicy": None,
    }
    return {
        "context": context,
        "view": view,
        "bookingCatalog": "directory",
        "summaries": [],
    }


def trade_list(
    client: PreviewClient, context: dict[str, Any], trades: int
) -> dict[str, Any]:
    """The book's trade list as one page and as a stream, with the same rows in both."""
    body = trade_list_request(context)
    facts: dict[str, Any] = {}
    held: list[dict[str, Any]] = []

    def require(positions: list[dict[str, Any]]) -> None:
        """Every trade once, every position valued, and the same rows from every read."""
        if not held:
            listed = {row["tradeId"] for row in positions}
            assert len(listed) == trades, (
                f"The trade list holds {len(listed)} of {trades} trades."
            )
            unvalued = [
                row["unavailableReason"]
                for row in positions
                if row["unavailableReason"] is not None
            ]
            assert not unvalued, (
                f"{len(unvalued)} positions have no value: {unvalued[0]}"
            )
            held.extend(positions)
        assert positions == held, (
            "Every read of the trade list must hold the same rows."
        )

    def stream() -> dict[str, float]:
        started = time.perf_counter()
        first: list[float] = []

        def frames() -> list[dict[str, Any]]:
            received = []
            for frame in client.stream(STREAM, body, timeout=CLIENT_TIMEOUT):
                if not first and frame["type"] == "rows":
                    first.append((time.perf_counter() - started) * 1000)
                received.append(frame)
            assert received[-1]["type"] == "complete", received[-1]
            return received

        received = answered(frames)
        elapsed = (time.perf_counter() - started) * 1000
        require(rows(received))
        return {"firstRowsMs": first[0], "completeMs": elapsed}

    def page() -> dict[str, float]:
        started = time.perf_counter()
        blotter = answered(
            lambda: client.call("trading/workspace", body, timeout=CLIENT_TIMEOUT)
        )["blotter"]
        elapsed = (time.perf_counter() - started) * 1000
        require(blotter["holdings"])
        facts["work"] = {
            "futuresEvaluatedContracts": blotter["evaluatedContracts"],
            **blotter["work"],
        }
        return {"completeMs": elapsed}

    result = {"stream": sampled(stream), "page": sampled(page), **facts}
    contracts: dict[str, set[str]] = {}
    for row in held:
        contracts.setdefault(row["instrumentType"], set()).add(row["contractId"])
    return {
        "uniqueContracts": {kind: len(ids) for kind, ids in sorted(contracts.items())},
        **result,
    }


def risk(client: PreviewClient, context: dict[str, Any], trades: int) -> dict[str, Any]:
    """The book's risk choices, one factor by book and by position, and many factors by book."""
    scope = {"context": context, "bookIds": [BOOK], "portfolioIds": []}
    choices: dict[str, Any] = {}

    def catalog() -> dict[str, float]:
        started = time.perf_counter()
        choices.update(
            answered(
                lambda: client.call(
                    "portfolio/risk/catalog", scope, timeout=CLIENT_TIMEOUT
                )
            )
        )
        return {"completeMs": (time.perf_counter() - started) * 1000}

    result: dict[str, Any] = {"choices": sampled(catalog)}
    if "factors" not in choices:
        return result
    factors = [factor["factor"] for factor in choices["factors"]]
    one = risk_request(choices, context, factors[0], [BOOK])

    def request(count: int, detail: str) -> bytes:
        bumps = [{**one["bumps"][0], "factor": factor} for factor in factors[:count]]
        return json.dumps(
            {**one, "bumps": bumps, "detail": detail}, separators=(",", ":")
        ).encode()

    admitted = max(
        n
        for n in range(1, len(factors) + 1)
        if len(request(n, "books")) <= REQUEST_BYTES
    )
    for name, count, detail in (
        ("oneFactorByBook", 1, "books"),
        ("oneFactorByPosition", 1, "holdings"),
        ("manyFactorsByBook", admitted, "books"),
    ):
        work: dict[str, Any] = {}
        body = request(count, detail)

        def run(
            body: bytes = body, count: int = count, work: dict[str, Any] = work
        ) -> dict[str, float]:
            started = time.perf_counter()
            answer = answered(
                lambda: client.call("portfolio/risk", body, timeout=CLIENT_TIMEOUT)
            )
            elapsed = (time.perf_counter() - started) * 1000
            valued = answer["work"]["positionCount"]
            assert not answer["excludedPositions"] and valued == trades, (
                f"Risk values {valued} of {trades} trades."
            )
            assert len(answer["factors"]) == count, (
                "The run must report every factor it was asked for."
            )
            work.update(answer["work"])
            return {"completeMs": elapsed}

        result[name] = {"factors": count, **sampled(run), "work": work}
    return result


def line(size: dict[str, Any]) -> str:
    """One size's medians on one line."""

    def shown(part: dict[str, Any], name: str = "completeMs") -> str:
        return f"{part['p50'][name] / 1000:.1f} s" if "p50" in part else "refused"

    listed, valued = size["tradeList"], size["risk"]
    alone = " / ".join(
        f"{size['booking']['alone']['byKind'][kind]['p50Ms']:.0f}" for kind in KINDS
    )
    parts = [
        f"{size['trades']} trades: booking {alone} ms",
        f"trade list {shown(listed['page'])}, first rows {shown(listed['stream'], 'firstRowsMs')}",
        f"streamed {shown(listed['stream'])}",
        *(f"{name} {shown(valued[name])}" for name in valued),
        f"API memory {size['apiRss']['sampledPeakResidentBytes'] / 2**20:.0f} MiB",
    ]
    return "; ".join(parts)


def run_benchmark(
    url: str,
    query: Callable[[str], str],
    *,
    dotnet: Path,
    api_pid: int,
    run_id: str,
    owned_root: Path,
    output: Path,
    sizes: Sequence[int] = SIZES,
) -> dict[str, Any]:
    """Grow one book through the sizes, measure each and write the report, which is complete after every size."""
    growth = Growth(url, templates(url, run_id, owned_root))
    reader = session(url, "trader")
    frame = initial_frame(reader.call("workspace"), CLOSE)
    context = {
        "snapshotId": frame["id"],
        "convention": "trading_workspace_v1",
        "knowledgeMode": "current",
    }
    example = reader.call("trading/workspace", trade_list_request(context))["blotter"][
        "holdings"
    ]
    held = len({row["tradeId"] for row in example})
    report: dict[str, Any] = {
        "startedAtUtc": datetime.now(UTC).isoformat(),
        "workload": {
            "protocol": (__doc__ or "").strip(),
            "books": 1,
            "samples": SAMPLES,
            "close": frame["at"],
            "mix": "6 futures : 2 one-month swaps : 1 three-month swap",
            "clientTimeoutSeconds": CLIENT_TIMEOUT,
        },
        "environment": {
            **environment(query, dotnet, build="Release"),
            "apiArtifacts": api_artifacts(api_pid),
        },
        "sizes": [],
    }
    for trades in sizes:
        together = growth.together(trades - held - SOLO * len(KINDS))
        alone = growth.alone()
        held = trades
        reader, analyst = session(url, "trader"), session(url, "risk")
        with ProcessRssSampler(api_pid) as memory:
            listed = trade_list(reader, context, trades)
            valued = risk(analyst, context, trades)
        size = {
            "trades": trades,
            "booking": {"together": together, "alone": alone},
            "tradeList": listed,
            "risk": valued,
            "apiRss": memory.report(),
            "databaseBytes": int(query("SELECT pg_database_size(current_database())")),
        }
        report["sizes"].append(size)
        output.write_text(json.dumps(report, indent=2))
        print("LARGE_BOOK " + line(size), flush=True)
    return report
