"""Later exchange revisions of an already-booked execution stream (D543).

Stages synthetic CME FIXML revisions for its own account, books the first
revision through the reviewed booking, and then checks how later revisions
are reported and applied: an amendment is applied to the booked futures trade
through the native amendment in one transaction; a revision that changes no
booked term is acknowledged without a new trade revision; a revision that
changes a term the trade cannot take, or that cancels or busts the execution,
is refused and stays reported as needing attention.
"""

import time
from collections.abc import Callable
from uuid import uuid4

from check_trade_changes_api import approving
from preview_client import PreviewClient, initial_frame

ACCOUNT = "ACCT-AMD-01"
FIRM = "FCM-01"
TRADE_DATE = "2020-11-18"


def _fixml(execution: str, revision: int, kind: str, **terms: str) -> str:
    """Return one synthetic CME FIXML trade-capture report."""
    transaction = {"New": "0", "Amended": "2", "Cancelled": "1"}[kind]
    original = f' OrigExecID="{execution}"' if revision > 1 else ""
    trade_date = terms.get("trade_date", TRADE_DATE)
    return (
        '<FIXML><Batch Complete="true">'
        f'<TrdCaptRpt ExecID="{execution}" Rev="{revision}"{original} TransTyp="{transaction}" '
        f'TrdDt="{trade_date}" TxnTm="{TRADE_DATE}T{terms.get("time", "14:15:00")}Z" '
        f'LastQty="{terms.get("lots", "6")}" LastPx="{terms.get("price", "3.250")}" '
        'Ccy="USD" PxUOM="MMBtu" ClrHouse="CME_CLEARING">'
        f'<Instrmt Sym="SYN_NG" ID="SYN_NG_{terms.get("month", "202101")}" Exch="NYMEX" '
        f'SecTyp="FUT" MMY="{terms.get("month", "202101")}" />'
        f'<RptSide Side="1" Acct="{ACCOUNT}" PosEfct="O"><Pty ID="{FIRM}" R="4" /></RptSide>'
        "</TrdCaptRpt></Batch></FIXML>"
    )


def _client(url: str, profile: str) -> tuple[PreviewClient, str]:
    client = PreviewClient(url)
    client.bootstrap()
    client.call("profile", {"profile": profile})
    return client, initial_frame(client.call("workspace"), "2020-12-18")["id"]


def run_checks(url: str, query: Callable[[str], str], manifest: dict) -> None:
    """Check reviewed amendment of booked exchange execution streams."""
    catalog = manifest["catalogId"]
    editor, editor_snap = _client(url, "editor")
    trader, snap = _client(url, "trader")
    risk, risk_snap = _client(url, "risk")
    viewer, viewer_snap = _client(url, "viewer")

    def stage(execution: str, revision: int, kind: str, **terms: str) -> None:
        staged = editor.call(
            "exchange-intake/import/executions",
            {
                "requestId": str(uuid4()),
                "format": "CmeFixml",
                "providerCode": "CME",
                "fileName": f"{execution}-{revision}.xml",
                "rawPayload": _fixml(execution, revision, kind, **terms),
            },
        )
        assert staged["insertedCount"] == 1, staged

    def rows(
        client: PreviewClient = trader, snapshot: str | None = None
    ) -> tuple[dict, dict]:
        state = client.call(
            f"exchange-intake?snapshotId={snapshot or target['snapshotId']}"
        )
        return state, {
            (e["executionId"], e["revisionNumber"]): e
            for e in state["executions"]
            if e["executionId"].startswith("AMD-")
        }

    def trade_rows(trade: str) -> list[str]:
        return query(
            "SELECT revision||'|'||event_kind||'|'||lots::text||'|'||"
            "trim_scale(execution_price)::text FROM trading.trade_revisions "
            f"WHERE catalog_id='{catalog}' AND trade_id='{trade}' ORDER BY revision;"
        ).split()

    def receipts() -> int:
        return int(
            query(
                "SELECT count(*) FROM market_data.exchange_execution_amendments "
                f"WHERE catalog_id='{catalog}';"
            ).strip()
        )

    directory = trader.call(f"exchange-intake?snapshotId={snap}")["bookingDirectory"]
    book = next(b for b in directory["books"] if b["name"] == "Book A")
    entity = directory["legalEntities"][0]
    counterparty = directory["counterparties"][0]
    broker = directory["counterparties"][-1]
    future = next(
        c
        for c in directory["futuresContracts"]
        if c["futuresSeriesCode"] == "test_gas_202101"
    )
    mapping = trader.call(
        "exchange-intake/account-mappings/save",
        {
            "requestId": str(uuid4()),
            "snapshotId": snap,
            "expectedRevision": 0,
            "providerCode": "CME",
            "exchangeCode": "NYMEX",
            "clearingHouseCode": "CME_CLEARING",
            "clearingFirmCode": FIRM,
            "accountCode": ACCOUNT,
            "bookId": book["id"],
            "legalEntityId": entity["id"],
            "legalEntityRevision": entity["revision"],
            "counterpartyId": counterparty["id"],
            "counterpartyRevision": counterparty["revision"],
            "clearingBrokerId": broker["id"],
            "clearingBrokerRevision": broker["revision"],
            "executingBrokerId": None,
            "executingBrokerRevision": None,
        },
    )
    target = {
        "snapshotId": snap,
        "accountMappingId": mapping["id"],
        "definitionRevisionId": future["definitionRevisionId"],
        "curveCode": future["curveCode"],
        "contractId": future["contractId"],
    }

    # Book the first revision of two streams through the reviewed booking.
    stage("AMD-1", 1, "New")
    stage("AMD-2", 1, "New", lots="3")
    _, staged = rows()
    first = trader.call(
        "exchange-intake/executions/book",
        {
            **target,
            "requestId": str(uuid4()),
            "stagedExecutionId": staged[("AMD-1", 1)]["id"],
        },
    )
    second = trader.call(
        "exchange-intake/executions/book",
        {
            **target,
            "requestId": str(uuid4()),
            "stagedExecutionId": staged[("AMD-2", 1)]["id"],
        },
    )
    trade = first["tradeId"]
    assert trade_rows(trade) == ["1|booked|6|3.25"], trade_rows(trade)
    state, staged = rows()
    assert (
        staged[("AMD-1", 1)]["followUp"] is None
        and state["summary"]["followUpCount"] == 0
    )
    cutoff = trader.call(
        "market/context",
        {
            "effectiveOn": "2020-12-18",
            "mode": "current",
            "selection": "latest_correction",
        },
    )["context"]["knownAt"]
    trader.call("market/current", {})
    snap = initial_frame(trader.call("workspace"), "2020-12-18")["id"]
    target["snapshotId"] = snap
    time.sleep(0.05)

    # A later amended revision of a booked stream is reported for review.
    stage("AMD-1", 2, "Amended", lots="8", price="3.275", time="14:45:00")
    stage("AMD-3", 1, "New", lots="2")
    state, staged = rows()
    amended = staged[("AMD-1", 2)]
    assert (
        amended["followUp"] == "Amendment" and staged[("AMD-1", 1)]["followUp"] is None
    )
    assert state["summary"]["followUpCount"] == 1, state["summary"]
    _, editor_rows = rows(editor, editor_snap)
    assert all(e["followUp"] is None for e in editor_rows.values()), (
        "Followups need ReadTrades"
    )
    print(
        "PASS D543 a later revision of a booked stream is reported for review",
        flush=True,
    )
    pending = trader.call(
        "market/context",
        {
            "effectiveOn": "2020-12-18",
            "mode": "current",
            "selection": "latest_correction",
        },
    )["context"]["knownAt"]
    trader.call("market/current", {})
    snap = initial_frame(trader.call("workspace"), "2020-12-18")["id"]
    target["snapshotId"] = snap
    time.sleep(0.05)

    amend = {
        **target,
        "stagedExecutionId": amended["id"],
        "reason": "Exchange corrected",
    }
    for client, client_snap in (
        (viewer, viewer_snap),
        (editor, editor_snap),
        (risk, risk_snap),
    ):
        client.call(
            "exchange-intake/executions/amend",
            {**amend, "requestId": str(uuid4()), "snapshotId": client_snap},
            expected=403,
        )
    rebook = trader.call(
        "exchange-intake/executions/book",
        {**target, "requestId": str(uuid4()), "stagedExecutionId": amended["id"]},
        expected=409,
    )
    assert rebook["code"] == "exchange_execution_already_booked", rebook
    stale = trader.call(
        "exchange-intake/executions/amend",
        {
            **amend,
            "requestId": str(uuid4()),
            "stagedExecutionId": staged[("AMD-1", 1)]["id"],
        },
        expected=409,
    )
    assert stale["code"] == "exchange_execution_superseded", stale
    booked = trader.call(
        "exchange-intake/executions/amend",
        {
            **amend,
            "requestId": str(uuid4()),
            "stagedExecutionId": staged[("AMD-2", 1)]["id"],
        },
        expected=409,
    )
    assert booked["code"] == "exchange_execution_already_booked", booked
    unbooked = trader.call(
        "exchange-intake/executions/amend",
        {
            **amend,
            "requestId": str(uuid4()),
            "stagedExecutionId": staged[("AMD-3", 1)]["id"],
        },
        expected=409,
    )
    assert unbooked["code"] == "exchange_execution_not_booked", unbooked
    reasonless = trader.call(
        "exchange-intake/executions/amend",
        {**amend, "requestId": str(uuid4()), "reason": " "},
        expected=422,
    )
    assert reasonless["code"] == "exchange_amend_input", reasonless
    assert trade_rows(trade) == ["1|booked|6|3.25"] and receipts() == 0
    print(
        "PASS D543 refused amendments leave the trade and receipts unchanged",
        flush=True,
    )

    request = {**amend, "requestId": str(uuid4())}
    applied = trader.call("exchange-intake/executions/amend", request)
    assert applied["outcome"] == "amended" and applied["replayed"] is False, applied
    assert applied["tradeId"] == trade and applied["tradeRevision"] == 2, applied
    assert applied["signedLots"] == "8" and applied["executionPrice"] == "3.275", (
        applied
    )
    assert trade_rows(trade) == ["1|booked|6|3.25", "2|amended|8|3.275"], trade_rows(
        trade
    )
    replay = trader.call("exchange-intake/executions/amend", request)
    assert (
        replay["replayed"] is True and replay["amendmentId"] == applied["amendmentId"]
    ), replay
    conflict = trader.call(
        "exchange-intake/executions/amend",
        {**request, "reason": "Different"},
        expected=409,
    )
    assert conflict["code"] == "exchange_request_conflict", conflict
    again = trader.call(
        "exchange-intake/executions/amend",
        {**request, "requestId": str(uuid4())},
        expected=409,
    )
    assert again["code"] == "exchange_execution_already_amended", again
    state, staged = rows()
    assert (
        staged[("AMD-1", 2)]["followUp"] is None
        and state["summary"]["followUpCount"] == 0
    )
    assert staged[("AMD-1", 2)]["amendment"]["tradeRevision"] == 2
    blotter = trader.call(
        "futures/blotter",
        {
            "context": {
                "snapshotId": snap,
                "convention": manifest["futuresConvention"],
                "knowledgeMode": "current",
                "contextId": None,
            },
            "view": {
                "mode": "trades",
                "bookIds": [book["id"]],
                "portfolioIds": [],
                "groupBy": [],
                "measures": [],
                "pivotConvention": None,
            },
        },
    )
    holding = next(h for h in blotter["holdings"] if h["tradeId"] == trade)
    assert holding["lots"] == "8" and holding["executionPrice"] == "3.275", holding
    print(
        "PASS D543 an amended revision amends the booked trade once, with replay",
        flush=True,
    )

    # A revision that changes no booked term is acknowledged without a trade revision.
    stage("AMD-1", 3, "Amended", lots="8", price="3.275", time="15:05:00")
    _, staged = rows()
    unchanged = trader.call(
        "exchange-intake/executions/amend",
        {
            **amend,
            "requestId": str(uuid4()),
            "stagedExecutionId": staged[("AMD-1", 3)]["id"],
        },
    )
    assert unchanged["outcome"] == "unchanged" and unchanged["tradeRevision"] == 2, (
        unchanged
    )
    assert len(trade_rows(trade)) == 2 and receipts() == 2
    print(
        "PASS D543 a revision without a booked change is acknowledged only", flush=True
    )

    # A term the trade cannot take, a native refusal and a cancellation are refused.
    stage("AMD-1", 4, "Amended", lots="8", price="3.281", time="15:20:00")
    stage("AMD-2", 2, "Amended", lots="3", trade_date="2020-11-17")
    _, staged = rows()
    off_tick = trader.call(
        "exchange-intake/executions/amend",
        {
            **amend,
            "requestId": str(uuid4()),
            "stagedExecutionId": staged[("AMD-1", 4)]["id"],
        },
        expected=422,
    )
    assert off_tick["code"] == "futures_execution", off_tick
    moved = trader.call(
        "exchange-intake/executions/amend",
        {
            **amend,
            "requestId": str(uuid4()),
            "stagedExecutionId": staged[("AMD-2", 2)]["id"],
        },
        expected=422,
    )
    assert moved["code"] == "exchange_stp_amend_unsupported", moved
    stage("AMD-2", 3, "Cancelled", lots="3")
    state, staged = rows()
    assert staged[("AMD-2", 3)]["followUp"] == "Cancellation", staged[("AMD-2", 3)]
    assert (
        staged[("AMD-1", 4)]["followUp"] == "Amendment"
        and state["summary"]["followUpCount"] == 2
    )
    cancelled = trader.call(
        "exchange-intake/executions/amend",
        {
            **amend,
            "requestId": str(uuid4()),
            "stagedExecutionId": staged[("AMD-2", 3)]["id"],
        },
        expected=422,
    )
    assert cancelled["code"] == "exchange_stp_cancelled", cancelled
    assert len(trade_rows(trade)) == 2 and trade_rows(second["tradeId"]) == [
        "1|booked|3|3.25"
    ]
    assert receipts() == 2
    other = next(
        c
        for c in directory["futuresContracts"]
        if c["contractId"] != future["contractId"]
    )
    moved_contract = trader.call(
        "exchange-intake/executions/amend",
        {
            **amend,
            "requestId": str(uuid4()),
            "stagedExecutionId": staged[("AMD-1", 4)]["id"],
            "definitionRevisionId": other["definitionRevisionId"],
            "curveCode": other["curveCode"],
            "contractId": other["contractId"],
        },
        expected=422,
    )
    assert moved_contract["code"] == "exchange_amend_contract", moved_contract
    print(
        "PASS D543 unsupported terms, native refusals and cancellations stay reported",
        flush=True,
    )

    # A trade changed by hand after booking is not overwritten; a new month is not applied.
    stage("AMD-4", 1, "New", lots="2")
    _, staged = rows()
    fourth = trader.call(
        "exchange-intake/executions/book",
        {
            **target,
            "requestId": str(uuid4()),
            "stagedExecutionId": staged[("AMD-4", 1)]["id"],
        },
    )["tradeId"]
    frame = initial_frame(trader.call("workspace"), "2020-12-18")
    trader.call(
        "futures/amend",
        {
            "operationId": str(uuid4()),
            "snapshotId": frame["id"],
            "convention": manifest["futuresConvention"],
            "knowledgeMode": "current",
            "tradeId": fourth,
            "expectedRevision": 1,
            "bookId": next(b for b in directory["books"] if b["id"] != book["id"])[
                "id"
            ],
            "curve": future["curveCode"],
            "contractId": future["contractId"],
            "definitionRevisionId": future["definitionRevisionId"],
            "lots": "2",
            "executionPrice": "3.25",
            "effectiveAt": frame["at"],
            "reason": "Moved by hand",
            "amendmentConvention": "unprocessed_futures_booking_amendment_v1",
            "legalEntityId": entity["id"],
            "legalEntityRevision": entity["revision"],
            "counterpartyId": counterparty["id"],
            "counterpartyRevision": counterparty["revision"],
            "clearingBrokerId": broker["id"],
            "clearingBrokerRevision": broker["revision"],
            "executingBrokerId": None,
            "executingBrokerRevision": None,
            "positionEffect": "open",
        },
    )
    stage("AMD-4", 2, "Amended", lots="2", price="3.275", time="15:10:00")
    _, staged = rows()
    changed = trader.call(
        "exchange-intake/executions/amend",
        {
            **amend,
            "requestId": str(uuid4()),
            "stagedExecutionId": staged[("AMD-4", 2)]["id"],
        },
        expected=409,
    )
    assert changed["code"] == "exchange_amend_trade_changed", changed
    assert [r.split("|")[1] for r in trade_rows(fourth)] == ["booked", "amended"]
    stage("AMD-4", 3, "Amended", lots="2", month="202102", time="15:15:00")
    _, staged = rows()
    month = trader.call(
        "exchange-intake/executions/amend",
        {
            **amend,
            "requestId": str(uuid4()),
            "stagedExecutionId": staged[("AMD-4", 3)]["id"],
        },
        expected=422,
    )
    assert month["code"] == "exchange_stp_amend_unsupported", month
    assert staged[("AMD-4", 3)]["followUp"] == "Amendment" and receipts() == 2
    print(
        "PASS D543 hand changes are not overwritten and a new month is refused",
        flush=True,
    )

    # Storage is private and immutable; earlier knowledge and historical writes are refused.
    hidden = (
        query(
            "SET ROLE openetrm_runtime; SELECT count(*) FROM market_data.exchange_execution_amendments;"
            " RESET ROLE;"
        )
        .strip()
        .splitlines()[-1]
    )
    assert hidden == "0", hidden
    try:
        query("DELETE FROM market_data.exchange_execution_amendments;")
    except RuntimeError as error:
        assert "immutable" in str(error).lower(), error
    else:
        raise AssertionError("Amendment receipts must be immutable")
    trader.call(
        "market/context",
        {
            "effectiveOn": "2020-12-18",
            "knownAt": cutoff,
            "mode": "at",
            "selection": "latest_correction",
        },
    )
    history_snap = initial_frame(trader.call("workspace"), "2020-12-18")["id"]
    history, earlier = rows(trader, history_snap)
    assert sorted(earlier) == [("AMD-1", 1), ("AMD-2", 1)], sorted(earlier)
    assert history["summary"]["followUpCount"] == 0
    assert all(e["amendment"] is None for e in earlier.values())
    refused = trader.call(
        "exchange-intake/executions/amend",
        {**amend, "requestId": str(uuid4()), "snapshotId": history_snap},
        expected=422,
    )
    assert refused["code"] == "exchange_intake_historical", refused
    trader.call(
        "market/context",
        {
            "effectiveOn": "2020-12-18",
            "knownAt": pending,
            "mode": "at",
            "selection": "latest_correction",
        },
    )
    pending_snap = initial_frame(trader.call("workspace"), "2020-12-18")["id"]
    known, then = rows(trader, pending_snap)
    assert (
        then[("AMD-1", 2)]["followUp"] == "Amendment"
        and then[("AMD-1", 2)]["amendment"] is None
    )
    assert known["summary"]["followUpCount"] == 1, known["summary"]
    trader.call("market/current", {})
    print(
        "PASS D543 receipts are private, immutable and follow the knowledge cutoff",
        flush=True,
    )
    # A typed memo is a change even when the exchange terms are equal; the reason is trimmed.
    stage("AMD-1", 5, "Amended", lots="8", price="3.275", time="15:30:00")
    _, staged = rows()
    noted = trader.call(
        "exchange-intake/executions/amend",
        {
            **amend,
            "requestId": str(uuid4()),
            "stagedExecutionId": staged[("AMD-1", 5)]["id"],
            "reason": "Desk note\n",
            "memo": "Confirmed with clearing broker",
        },
    )
    assert noted["outcome"] == "amended" and noted["tradeRevision"] == 3, noted
    assert query(
        "SELECT memo||'|'||reason FROM trading.trade_revisions "
        f"WHERE catalog_id='{catalog}' AND trade_id='{trade}' AND revision=3;"
    ).strip() == ("Confirmed with clearing broker|Desk note"), trade_rows(trade)
    print("PASS D543 a typed memo is applied and the reason is trimmed", flush=True)
    # A corrected execution waits for a second person where the workspace asks for one (D654).
    stage("AMD-5", 1, "New", lots="2")
    _, staged = rows()
    fifth = trader.call(
        "exchange-intake/executions/book",
        {
            **target,
            "requestId": str(uuid4()),
            "stagedExecutionId": staged[("AMD-5", 1)]["id"],
        },
    )["tradeId"]
    stage("AMD-5", 2, "Amended", lots="4", time="15:35:00")
    _, staged = rows()
    correction = {
        **amend,
        "requestId": str(uuid4()),
        "stagedExecutionId": staged[("AMD-5", 2)]["id"],
    }
    with approving(url) as approvals:
        approvals.carry(
            trader,
            "exchange-intake/executions/amend",
            correction,
            lambda: len(trade_rows(fifth)),
        )
    assert trade_rows(fifth) == ["1|booked|2|3.25", "2|amended|4|3.25"], trade_rows(
        fifth
    )
    print(
        "PASS D654 an amended execution waits for a second person and is applied once",
        flush=True,
    )
    # Leave one applicable amendment for the browser check to apply on screen.
    stage("AMD-1", 6, "Amended", lots="8", price="3.300", time="15:40:00")
