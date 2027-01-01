"""Qualify the complete interactive PPA preview: it starts as a person starts it, and its demo defaults are recorded."""

import subprocess
from collections import Counter
from collections.abc import Callable, Sequence
from datetime import UTC, datetime

from preview_client import PreviewClient, example_frame

TICK = {"basis": "trading_ticks", "amount": None, "ticks": 1}


def startup_checks(
    url: str,
    manifest: dict,
    schedulers: Sequence[subprocess.Popen],
    query: Callable[[str], str],
) -> None:
    """Read the started preview as its risk reader does, then the capacity price that its end-of-day close holds."""
    client = PreviewClient(url)
    client.bootstrap()
    client.call("profile", {"profile": "risk"})
    at = datetime.fromisoformat(manifest["example"]["at"])
    frame = example_frame(client, at.astimezone(UTC).isoformat())
    assert datetime.fromisoformat(frame["at"]) == at, frame["at"]
    close = frame.get("close")
    assert close, "The example must be a recorded close."
    assert close["businessDate"] == at.date().isoformat(), close
    assert close["replacedBy"] is None, close
    context = {
        "snapshotId": frame["id"],
        "convention": "trading_workspace_v1",
        "knowledgeMode": "current",
    }
    scope = {"context": context, "bookIds": [], "portfolioIds": []}

    listed = client.call("trading/positions", {**scope, "offset": 0, "limit": 64})
    kinds = Counter(row["instrumentType"] for row in listed["positions"])
    assert kinds["ppa"] == 5, kinds
    assert kinds["future"] == 8, kinds
    assert kinds["financial_swap"] == 16, kinds

    catalog = client.call("portfolio/risk/catalog", scope)
    stated = {
        source["owner"]["curve"]["code"]: source["default"]
        for target in catalog["scenarioTargets"]
        for source in target["shockDefault"]["sources"]
    }
    assert stated, "The demo books hold no curve with a default shock."
    assert all(default == TICK for default in stated.values()), stated

    recorded, pinned = query(
        "WITH fixing AS(SELECT catalog_id,id,source_event_id FROM market_data.observations WHERE role='index_fixing' AND series_id="
        "(SELECT series_id FROM market_data.observations WHERE source_event_id='capacity_index_fixing')) "
        "SELECT (SELECT string_agg(source_event_id,',') FROM fixing),(SELECT string_agg(f.source_event_id,',') FROM fixing f "
        "JOIN market_data.market_close_pins p ON(p.catalog_id,p.observation_id)=(f.catalog_id,f.id) "
        f"WHERE(p.catalog_id,p.close_id)=('{manifest['catalogId']}','{manifest['eodDemo']['closeId']}'));"
    ).split("|")
    assert recorded == "capacity_index_fixing", (
        f"Expected one published capacity fixing, recorded {recorded!r}."
    )
    assert pinned == "capacity_index_fixing", f"The end-of-day close pins {pinned!r}."
    assert schedulers, "The interactive preview runs its lifecycle scheduler."
    assert all(process.poll() is None for process in schedulers), "A scheduler stopped."
    print(
        f"PASS interactive PPA startup: five PPAs in the mixed book, a one-tick default shock for each of the "
        f"{len(stated)} curves held at the example's recorded close, one published capacity index fixing, and a running scheduler",
        flush=True,
    )
