"""Synthetic FX data for the reporting-default browser flow (D644).

The flow shows a person's default reporting currency and FX table on the real
pages, so it needs a second currency and an FX table with revisions in each
standing at the flow's date (D647): one superseded, one in force and one
effective later.
"""

from pathlib import Path
from typing import Any
from uuid import uuid4

from check_fx_workspace import prepare
from preview_client import PreviewClient
from preview_fixture import fixture as preview_fixture

# The flow finds the table by this name and expects its second revision in force.
TABLE_NAME = "Desk FX rates"


def fixture(root: Path) -> tuple[str, str, str, dict[str, Any]]:
    """Build the synthetic preview fixture with EUR, GBP and CAD beside USD."""
    reference, market, access, manifest = preview_fixture(root)
    return reference, prepare(market, manifest), access, manifest


def record_desk_table(url: str, manifest: dict[str, Any]) -> None:
    """Record three revisions of a synthetic desk FX table as the market data editor.

    The second corrects the first at the same effective time, so it is in force
    at the flow's date; the third holds the next day's rates and is effective
    later there. The table is recorded through the API before the browser
    opens: the flow is about a person's default, which starts from a table that
    already exists.
    """
    editor = PreviewClient(url)
    editor.bootstrap()
    editor.call("profile", {"profile": "editor"})
    table = {
        "code": "desk_fx_rates",
        "name": TABLE_NAME,
        "referenceCatalogId": manifest["referenceCatalogId"],
        "referenceRevisionId": manifest["referenceRevisionId"],
        "spotDate": "2020-12-18",
        "interpolationPolicy": "fx_table_linear_days_v1",
        "extrapolationPolicy": "none",
    }
    revisions = (
        ("2020-12-18T16:00:00Z", "1.20"),
        ("2020-12-18T16:00:00Z", "1.21"),
        ("2020-12-19T16:00:00Z", "1.22"),
    )
    for expected, (effective_at, eur_usd) in enumerate(revisions):
        saved = editor.call(
            "fx/tables/save",
            table
            | {
                "effectiveAt": effective_at,
                "requestId": str(uuid4()),
                "expectedRevision": expected,
                "reason": f"Synthetic desk rates, revision {expected + 1}",
                "entries": [
                    {
                        "baseCurrency": base,
                        "quoteCurrency": "usd",
                        "valueDate": "2020-12-18",
                        "rate": rate,
                        "isSpot": True,
                    }
                    for base, rate in (("eur", eur_usd), ("gbp", "1.35"))
                ],
            },
        )
        assert (saved["revision"], saved["changed"]) == (expected + 1, True), saved
