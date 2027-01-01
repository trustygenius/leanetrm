"""Qualify the interactive custom-curve preview: its three built-in recipes price at the example close, and a curve that freezes an expired future samples its one final settlement."""

from collections.abc import Callable
from copy import deepcopy
from decimal import Decimal

from preview_client import PreviewClient, example_frame

CLOSE = "2020-12-18T16:00:00+00:00"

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


def frozen_settlement(
    client: PreviewClient,
    manifest: dict,
    query: Callable[[str], str],
    prompt: dict,
    snapshot: str,
) -> None:
    """Sample the frozen curves before the example close, then read what the end-of-day setup recorded for their future."""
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
            {"definition": definition, "snapshotId": snapshot},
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


def startup_checks(url: str, manifest: dict, query: Callable[[str], str]) -> None:
    """Preview each built-in recipe as a reader of the started preview does, and sample the frozen curves."""
    client = PreviewClient(url)
    client.bootstrap()
    client.call("profile", {"profile": "viewer"})
    frame = example_frame(client, CLOSE)
    templates = {row["code"]: row for row in client.call("custom-curves")["templates"]}

    def prices(code: str) -> list[Decimal]:
        preview = client.call(
            "custom-curves/preview",
            {"definition": templates[code]["definition"], "snapshotId": frame["id"]},
        )
        return [Decimal(row[1]) for row in preview["rows"]]

    # The recorded panels rise 0.001 a day and 0.025 a monthly contract. The prompt
    # is 3.08 on the 18th; the twenty closes before it centre on 7 and 8 December,
    # 10.5 days earlier. A generated history price would move these averages.
    assert prices("ng_prompt") == [Decimal("3.08")]
    assert prices("ng_balmo") == [Decimal("3.6175")]
    assert prices("ng_average") == [
        Decimal("3.0695") + position * Decimal("0.025") for position in range(12)
    ]

    # The recipes read the monthly panel; the daily and spread panels hold the same dates.
    repeated = query(
        "SELECT count(*) FROM market_data.observations h WHERE h.source_event_id LIKE 'close/%' "
        "AND EXISTS(SELECT 1 FROM market_data.observations o WHERE o.id<>h.id "
        "AND (o.catalog_id,o.definition_revision_id,o.series_id,o.source_code,o.role,o.observed_at)="
        "(h.catalog_id,h.definition_revision_id,h.series_id,h.source_code,h.role,h.observed_at));"
    )
    assert repeated == "0", f"{repeated} history prices repeat a recorded price."
    frozen_settlement(
        client, manifest, query, templates["ng_prompt"]["definition"], frame["id"]
    )
    print(
        "PASS interactive custom-curve startup: the prompt, balance-of-month and twenty-day average recipes price "
        "from the recorded panels at the example close, no generated history price repeats a recorded one, and the curves "
        "over the expired future sample its one final settlement, which the end-of-day close pins",
        flush=True,
    )
