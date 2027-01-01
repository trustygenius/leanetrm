"""Qualify the interactive custom curve preview: a curve that freezes an expired future samples its one final settlement."""

from collections.abc import Callable
from copy import deepcopy

from preview_client import PreviewClient, example_frame

# The December 2020 future settled at 3.25 on 28 November. The bridge adds a spread that rises by 0.1 a day from 0.2 on
# 13 December, and the location adds 0.2 to the bridge.
SAMPLED = {
    "ng_fixed_bridge": {
        "2020-12-13": "3.45",
        "2020-12-14": "3.55",
        "2020-12-15": "3.65",
        "2020-12-16": "3.75",
        "2020-12-17": "3.85",
    },
    "ng_fixed_location": {
        "2020-12-13": "3.65",
        "2020-12-14": "3.75",
        "2020-12-15": "3.85",
        "2020-12-16": "3.95",
        "2020-12-17": "4.05",
    },
}


def startup_checks(url: str, manifest: dict, query: Callable[[str], str]) -> None:
    """Sample the frozen curves before the example close, then read what the end-of-day setup recorded for their future."""
    client = PreviewClient(url)
    client.bootstrap()
    client.call("profile", {"profile": "viewer"})
    frame = example_frame(client, "2020-12-18T16:00:00Z")
    templates = client.call("custom-curves")["templates"]
    prompt = next(t for t in templates if t["code"] == "ng_prompt")["definition"]
    for curve, expected in SAMPLED.items():
        definition = deepcopy(prompt)
        nodes = {node["id"]: node["parameters"] for node in definition["nodes"]}
        nodes["source"]["curve"] = curve
        nodes["dates"].update(
            mode="prior_calendar",
            count=str(len(expected)),
            includeContext="false",
            corrections="exact_context_frame_history_latest_visible",
        )
        rows = client.call(
            "custom-curves/preview",
            {"definition": definition, "snapshotId": frame["id"]},
        )["rows"]
        assert len(rows) == len(expected), (curve, rows)
        assert {row[4]: row[1] for row in rows} == expected, (curve, rows)

    repeated = query(
        "SELECT coalesce(string_agg(series_id::text,','),'') FROM(SELECT series_id FROM market_data.observations "
        "WHERE role='final_contract_settlement' GROUP BY catalog_id,series_id HAVING count(*)>1)s;"
    )
    assert not repeated, f"A contract settles once, but these series do not: {repeated}"
    pinned = query(
        "SELECT string_agg(o.source_event_id,',') FROM market_data.market_close_pins p "
        "JOIN market_data.observations o ON(o.catalog_id,o.id)=(p.catalog_id,p.observation_id) "
        f"WHERE(p.catalog_id,p.close_id)=('{manifest['catalogId']}','{manifest['eodDemo']['closeId']}') "
        "AND o.role='final_contract_settlement' AND o.series_id=(SELECT series_id FROM market_data.observations "
        "WHERE source_event_id='custom_frozen_final');"
    )
    assert pinned == "custom_frozen_final", f"The end-of-day close pins {pinned!r}."
    print(
        "PASS interactive custom curve startup: five sampled days of each curve over the expired future, one final "
        "settlement per contract, and the recorded one in the end-of-day close",
        flush=True,
    )
