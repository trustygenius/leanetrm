"""Qualify the interactive custom-curve preview: its three built-in recipes price at the example close."""

from collections.abc import Callable
from decimal import Decimal

from preview_client import PreviewClient, example_frame

CLOSE = "2020-12-18T16:00:00+00:00"


def startup_checks(url: str, query: Callable[[str], str]) -> None:
    """Preview each built-in recipe as a reader of the started preview does."""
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
    print(
        "PASS interactive custom-curve startup: the prompt, balance-of-month and twenty-day average recipes price "
        "from the recorded panels at the example close, and no generated history price repeats a recorded one",
        flush=True,
    )
