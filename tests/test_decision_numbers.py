"""Each decision number in the decisions record heads exactly one decision."""

import re
import unittest
from collections import defaultdict
from pathlib import Path

DECISIONS = Path(__file__).resolve().parents[1] / "docs" / "decisions.md"
# A decision's own section opens with a second-level heading that starts with its
# number, as in "## D363 — ..." or "## D377 · ...". Subheadings such as
# "### D379 implementation checkpoint" belong to the decision above them.
DECISION_HEADING = re.compile(r"## D(\d+)\b")
PLACEHOLDER_DECISION_HEADING = re.compile(r"## D(?:[Xx?]{2,}|NNN|TBD)(?=\s|$)")


def repeated_decision_numbers(text: str) -> dict[int, list[tuple[int, str]]]:
    """Return each number that heads more than one decision.

    Args:
        text: A decisions record in Markdown.

    Returns:
        The repeated numbers, each with the line numbers and text of its headings.
    """
    headings = defaultdict(list)
    for line_number, line in enumerate(text.splitlines(), start=1):
        if match := DECISION_HEADING.match(line):
            headings[int(match[1])].append((line_number, line))
    return {number: found for number, found in headings.items() if len(found) > 1}


def placeholder_decision_headings(text: str) -> list[tuple[int, str]]:
    """Return any decision heading still carrying an unassigned placeholder ID.

    Args:
        text: A decisions record in Markdown.

    Returns:
        Line numbers and heading text for each placeholder decision heading.
    """
    found: list[tuple[int, str]] = []
    for line_number, line in enumerate(text.splitlines(), start=1):
        if PLACEHOLDER_DECISION_HEADING.match(line):
            found.append((line_number, line))
    return found


class DecisionNumberTests(unittest.TestCase):
    def test_each_decision_number_heads_one_decision(self) -> None:
        repeated = repeated_decision_numbers(DECISIONS.read_text(encoding="utf-8"))
        if repeated:
            self.fail(
                "docs/decisions.md gives one number to more than one decision. Keep "
                "the number on the decision that landed first, give the other an "
                "unused number and update its references.\n"
                + "\n".join(
                    f"  line {line_number}: {heading}"
                    for _, headings in sorted(repeated.items())
                    for line_number, heading in headings
                )
            )

    def test_no_placeholder_decision_headings_remain(self) -> None:
        placeholders = placeholder_decision_headings(
            DECISIONS.read_text(encoding="utf-8")
        )
        if placeholders:
            self.fail(
                "docs/decisions.md contains an unassigned placeholder decision "
                "heading. Assign the next unused D<number> and update references.\n"
                + "\n".join(
                    f"  line {line_number}: {heading}"
                    for line_number, heading in placeholders
                )
            )

    def test_a_number_heading_two_decisions_is_reported(self) -> None:
        record = (
            "# Decisions\n"
            "| D7 | A requirement summarized in the table | Consequence |\n"
            "## D7 — First decision\n"
            "### D7 implementation checkpoint\n"
            "Prose that cites D7.\n"
            "## D70 · Another decision\n"
            "## D7 · Second decision\n"
        )
        self.assertEqual(
            repeated_decision_numbers(record),
            {7: [(3, "## D7 — First decision"), (7, "## D7 · Second decision")]},
        )

    def test_placeholder_decision_headings_are_reported(self) -> None:
        record = (
            "# Decisions\n"
            "## Delivery status update\n"
            "## DXXX — Unassigned decision\n"
            "## D??? · Another placeholder\n"
            "## D572 — Assigned decision\n"
        )
        self.assertEqual(
            placeholder_decision_headings(record),
            [
                (3, "## DXXX — Unassigned decision"),
                (4, "## D??? · Another placeholder"),
            ],
        )


if __name__ == "__main__":
    unittest.main()
