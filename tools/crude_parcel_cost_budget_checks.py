"""Independent maximum-work and one-over probes for native cost allocation."""

import json
from collections.abc import Callable
from time import monotonic
from uuid import UUID


def run_checks(query: Callable[[str], str]) -> None:
    """Evaluate real allocation cells at each count boundary without truncation."""

    def source(components: int, dispatches: int) -> dict[str, object]:
        """Build unit-cost fixtures with independently known destination totals."""
        quantity = dispatches + 1
        return {
            "receiptQuantity": str(quantity),
            "reservedQuantity": "0",
            "freightCoverage": "no_freight" if components == 1 else "selected_claims",
            "components": [
                {
                    "componentId": str(UUID(int=1 + i)),
                    "revisionId": str(UUID(int=1 + i)),
                    "kind": "acquisition" if i == 0 else "freight",
                    "state": "actual",
                    "amount": str(quantity),
                }
                for i in range(components)
            ],
            "dispatches": [
                {
                    "dispatchId": str(UUID(int=1000 + i)),
                    "saleTradeId": str(UUID(int=50000)),
                    "saleRevision": 1,
                    "ordinal": i + 1,
                    "quantity": "1",
                }
                for i in range(dispatches)
            ],
        }

    def calculate(components: int, dispatches: int) -> dict:
        """Run the native independent oracle under a bounded statement deadline."""
        encoded = json.dumps(source(components, dispatches))
        return json.loads(
            query(
                "SET statement_timeout='10s';SELECT accounting.crude_cost_result('"
                + encoded
                + "'::jsonb)::text;"
            )
        )

    for components, dispatches in ((100, 999), (1, 10000), (101, 0)):
        started = monotonic()
        result = calculate(components, dispatches)
        assert result["complete"] and result["total"] == str(
            components * (dispatches + 1)
        )
        assert result["remainingCost"] == str(components)
        assert (
            len(result["components"]) == components
            and len(result["dispatches"]) == dispatches
        )
        assert all(row["cost"] == str(components) for row in result["dispatches"])
        assert all(
            row["remainingCost"] == "1" and row["dispatchCosts"] == ["1"] * dispatches
            for row in result["components"]
        )
        print(
            f"PASS native cost allocation: {components} components, {dispatches} dispatches, {components * (dispatches + 1)} cells in {monotonic() - started:.3f}s",
            flush=True,
        )
    for components, dispatches in ((100, 1000), (1, 10001), (102, 0)):
        try:
            calculate(components, dispatches)
        except RuntimeError as error:
            assert "crude_cost_budget" in str(error), str(error)
        else:
            raise AssertionError(
                "Native allocation accepted work beyond its declared budget"
            )
