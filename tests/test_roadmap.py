"""Integrity and drift checks for the graphical capability and roadmap catalog."""

from __future__ import annotations

import json
import sys
import unittest
from pathlib import Path
from typing import Any

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / "tools"))

import render_roadmap


def synthetic_catalog() -> dict[str, Any]:
    """Return a minimal valid catalog: one scope, one stage, two capabilities."""
    return {
        "schemaVersion": "1",
        "sourceAuditDate": "2026-12-07",
        "statusNote": "Synthetic catalog.",
        "statuses": [
            {"id": status, "label": status, "short": status, "description": status}
            for status in render_roadmap.VALID_STATUSES
        ],
        "backbone": [],
        "assets": [
            {
                "id": "common",
                "name": "Common Core",
                "short": "Common Core",
                "tag": "Spans All Desks",
                "summary": "Shared capabilities.",
            }
        ],
        "stages": [
            {
                "id": "settlement",
                "num": "05",
                "name": "Settlements & Billing",
                "short": "Settlements",
                "desc": "Fixings, invoices and cash.",
            }
        ],
        "capabilities": [
            {
                "id": "c-invoices",
                "asset": "common",
                "stage": "settlement",
                "status": "built",
                "title": "Printable Invoices",
                "built": "Numbered invoices from accepted determinations.",
                "gap": "Full credit notes remain upcoming.",
                "doc": "docs/plan.md",
            },
            {
                "id": "c-margin-calls",
                "asset": "common",
                "stage": "settlement",
                "status": "planned",
                "title": "Margin Calls & Collateral",
                "built": "Margin analytics exist.",
                "gap": "Operational margin calls and collateral custody.",
                "doc": "docs/plan.md",
            },
        ],
        "unknownUnknowns": [],
        "architecturalDefenses": [],
        "deskPresets": [],
        "practitionerViews": [
            {
                "id": "operations",
                "label": "Settlements & operations",
                "needs": "Invoice, net, collect and pay; answer margin calls.",
                "ids": ["c-margin-calls", "c-invoices"],
            }
        ],
    }


class RoadmapCatalogTests(unittest.TestCase):
    def test_catalog_validates_against_repository_docs_and_matrix_completeness(
        self,
    ) -> None:
        data = render_roadmap.load_catalog(ROOT / "docs" / "roadmap-data.json")
        errors = render_roadmap.validate_catalog(data, ROOT)
        self.assertEqual(errors, [], "\n".join(errors))

    def test_generated_svg_and_markdown_match_canonical_catalog(self) -> None:
        drift = render_roadmap.check_outputs(ROOT)
        self.assertEqual(
            drift,
            [],
            "Generated roadmap files drifted from docs/roadmap-data.json; run "
            "`python3 tools/render_roadmap.py`:\n" + "\n".join(drift),
        )

    def test_svg_renders_valid_xml_with_accessible_minimum_font_size(self) -> None:
        import xml.etree.ElementTree as ET

        svg = (ROOT / "docs" / "images" / "capability-roadmap.svg").read_text(
            encoding="utf-8"
        )
        root = ET.fromstring(svg)
        width = float(root.attrib["width"])
        height = float(root.attrib["height"])
        for elem in root.iter():
            tag = elem.tag.rsplit("}", 1)[-1]
            if tag == "rect":
                x = float(elem.attrib["x"])
                y = float(elem.attrib["y"])
                w = float(elem.attrib["width"])
                h = float(elem.attrib["height"])
                self.assertGreaterEqual(x, 0.0)
                self.assertGreaterEqual(y, 0.0)
                self.assertLessEqual(x + w, width + 0.1)
                self.assertLessEqual(y + h, height + 0.1)
            elif tag == "text" and "font-size" in elem.attrib:
                self.assertGreaterEqual(float(elem.attrib["font-size"]), 12.0)
        for token in (
            "Built Today",
            "In Flight",
            "Upcoming",
            "Known Unknowns",
            "Unknown Unknowns",
            "Common Core",
            "Natural Gas",
            "Power &amp; Renewables",
            "Crude Oil",
            "LNG",
            "NGLs",
        ):
            self.assertIn(token, svg)

    def test_validate_catalog_catches_missing_doc_and_unknown_preset_id(self) -> None:
        data = json.loads(
            (ROOT / "docs" / "roadmap-data.json").read_text(encoding="utf-8")
        )
        data["capabilities"][0]["doc"] = "docs/does-not-exist.md"
        data["deskPresets"][0]["ids"].append("missing-id")
        errors = render_roadmap.validate_catalog(data, ROOT)
        self.assertTrue(
            any("docs/does-not-exist.md" in e for e in errors),
            errors,
        )
        self.assertTrue(
            any("missing-id" in e for e in errors),
            errors,
        )

    def test_upcoming_funnel_caption_derives_from_planned_items_only(self) -> None:
        import xml.etree.ElementTree as ET

        def upcoming_box_caption(svg_text: str) -> str:
            texts = [
                (elem.text or "")
                for elem in ET.fromstring(svg_text).iter()
                if elem.tag.rsplit("}", 1)[-1] == "text"
            ]
            idx = texts.index("Upcoming Roadmap")
            return texts[idx + 1]

        repo_data = render_roadmap.load_catalog(ROOT / "docs" / "roadmap-data.json")
        repo_caption = upcoming_box_caption(render_roadmap.render_svg(repo_data))
        self.assertNotIn("FTR", repo_caption)
        self.assertNotIn("Virtual", repo_caption)
        self.assertLessEqual(len(repo_caption), 26)

        synth = synthetic_catalog()
        synth_caption = upcoming_box_caption(render_roadmap.render_svg(synth))
        self.assertIn("Margin Calls", synth_caption)
        self.assertNotIn("FTR", synth_caption)
        self.assertNotIn("WACOG", synth_caption)

        synth["capabilities"][1]["status"] = "built"
        empty_caption = upcoming_box_caption(render_roadmap.render_svg(synth))
        self.assertNotIn("Margin Calls", empty_caption)
        self.assertEqual(empty_caption, "0 upcoming areas")


class PractitionerViewTests(unittest.TestCase):
    def test_a_role_lists_its_capabilities_in_its_own_order(self) -> None:
        page = render_roadmap.render_markdown(synthetic_catalog())
        self.assertIn("## By practitioner role", page)
        self.assertIn(
            "<summary><strong>Settlements & operations</strong> — Invoice, net, "
            "collect and pay; answer margin calls. (1 Built · 0 In Flight · "
            "1 Upcoming · 0 Known Unknowns)</summary>",
            page,
        )
        margin_row = (
            "| **Upcoming** | Margin Calls & Collateral | Common Core "
            "| Operational margin calls and collateral custody. "
            "| [docs/plan.md](plan.md) |"
        )
        invoice_row = (
            "| **Built Today** | Printable Invoices | Common Core "
            "| Full credit notes remain upcoming. | [docs/plan.md](plan.md) |"
        )
        self.assertIn(margin_row, page)
        self.assertIn(invoice_row, page)
        self.assertLess(page.index(margin_row), page.index(invoice_row))
        self.assertLess(
            page.index("## By practitioner role"),
            page.index("## Zoom by asset class"),
        )

    def test_a_role_must_name_known_capabilities(self) -> None:
        self.assertEqual(render_roadmap.validate_catalog(synthetic_catalog(), ROOT), [])
        for ids, expected in (
            (["c-invoices", "retired-capability"], "retired-capability"),
            ([], "lists no capabilities"),
        ):
            with self.subTest(ids=ids):
                data = synthetic_catalog()
                data["practitionerViews"][0]["ids"] = ids
                errors = render_roadmap.validate_catalog(data, ROOT)
                self.assertTrue(any(expected in e for e in errors), errors)


if __name__ == "__main__":
    unittest.main()
