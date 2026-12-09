#!/usr/bin/env python3
"""Render and verify the GitHub SVG heatmap and Markdown roadmap from JSON."""

from __future__ import annotations

import argparse
import json
import re
import sys
from collections import Counter
from pathlib import Path
from typing import Any
from xml.sax.saxutils import escape

ROOT = Path(__file__).resolve().parents[1]
CATALOG_PATH = ROOT / "docs" / "roadmap-data.json"
SVG_PATH = ROOT / "docs" / "images" / "capability-roadmap.svg"
MARKDOWN_PATH = ROOT / "docs" / "roadmap.md"

VALID_STATUSES = ("built", "active", "planned", "unknown")
STATUS_COLORS = {
    "built": ("#3dd68c", "#0f3324", "#246b49"),
    "active": ("#ffb267", "#382510", "#7d5324"),
    "planned": ("#7eb2ff", "#132645", "#2d528a"),
    "unknown": ("#c09cff", "#281b45", "#5a3d96"),
}
STATUS_BADGE_TEXT = {
    "built": "Built Today",
    "active": "In Flight",
    "planned": "Upcoming",
    "unknown": "Known Unknown",
}
UPCOMING_FUNNEL_LABELS = {
    "g-acc-1": "WACOG",
    "c-set-3": "IM",
    "c-prc-5": "OTC Vol",
    "p-set-2": "ISO Charges",
    "g-phy-3": "EDI",
    "c-prc-9": "Yield Curves",
    "p-cap-5": "ISO Capacity",
    "p-phy-2": "ISO Sched",
    "r-phy-3": "Shipping",
    "l-phy-2": "LNG Ops",
    "c-acc-2": "FX Acct",
    "c-prc-6": "Dashboard",
    "c-prc-11": "Data Feeds",
    "p-acc-1": "REC Cost",
    "l-acc-1": "LNG Cost",
}


def load_catalog(path: Path) -> dict[str, Any]:
    """Load the canonical roadmap JSON catalog from disk.

    Args:
        path: Absolute or repository-relative path to `roadmap-data.json`.

    Returns:
        Parsed roadmap catalog dictionary.
    """
    return json.loads(path.read_text(encoding="utf-8"))


def validate_catalog(data: dict[str, Any], repo_root: Path) -> list[str]:
    """Validate catalog structure, matrix completeness and repository links.

    Args:
        data: Parsed roadmap catalog dictionary.
        repo_root: Repository root used to check referenced documentation paths.

    Returns:
        List of human-readable validation error strings; empty when valid.
    """
    errors: list[str] = []
    asset_ids = [asset["id"] for asset in data.get("assets", [])]
    stage_ids = [stage["id"] for stage in data.get("stages", [])]
    if len(asset_ids) != len(set(asset_ids)):
        errors.append("Duplicate asset IDs in roadmap-data.json.")
    if len(stage_ids) != len(set(stage_ids)):
        errors.append("Duplicate stage IDs in roadmap-data.json.")

    for entry in data.get("backbone", []):
        doc_path = entry.get("doc", "")
        if not (repo_root / doc_path).is_file():
            errors.append(f"Missing backbone doc path: {doc_path}")

    seen_ids: set[str] = set()
    cell_counts: Counter[tuple[str, str]] = Counter()
    for item in data.get("capabilities", []):
        item_id = item.get("id", "")
        if not item_id or item_id in seen_ids:
            errors.append(f"Missing or duplicate capability ID: {item_id!r}")
        seen_ids.add(item_id)
        asset = item.get("asset", "")
        stage = item.get("stage", "")
        status = item.get("status", "")
        if asset not in asset_ids:
            errors.append(f"{item_id}: unknown asset {asset!r}")
        if stage not in stage_ids:
            errors.append(f"{item_id}: unknown stage {stage!r}")
        if status not in VALID_STATUSES:
            errors.append(f"{item_id}: invalid status {status!r}")
        if status == "unknown" and not item.get("unknownCategory"):
            errors.append(f"{item_id}: Known Unknown entry requires unknownCategory")
        doc_path = item.get("doc", "")
        if not (repo_root / doc_path).is_file():
            errors.append(f"{item_id}: missing doc path {doc_path}")
        cell_counts[(asset, stage)] += 1

    for asset_id in asset_ids:
        for stage_id in stage_ids:
            if cell_counts[(asset_id, stage_id)] == 0:
                errors.append(f"Empty matrix cell: ({asset_id}, {stage_id})")

    for preset in data.get("deskPresets", []):
        for ref_id in preset.get("ids", []):
            if ref_id not in seen_ids:
                errors.append(
                    f"Preset {preset.get('id')!r} references unknown ID {ref_id!r}"
                )

    for view in data.get("practitionerViews", []):
        if not view.get("ids"):
            errors.append(f"Practitioner view {view.get('id')!r} lists no capabilities")
        for ref_id in view.get("ids", []):
            if ref_id not in seen_ids:
                errors.append(
                    f"Practitioner view {view.get('id')!r} references unknown ID "
                    f"{ref_id!r}"
                )

    return errors


def _truncate(text: str, limit: int) -> str:
    """Truncate a label cleanly for fixed-width SVG cells.

    Args:
        text: Input string.
        limit: Maximum character length including ellipsis.

    Returns:
        Original text or cleanly ellipsized prefix.
    """
    if len(text) <= limit:
        return text
    return text[: limit - 1].rstrip() + "…"


def _upcoming_item_label(
    item: dict[str, Any],
    assets_by_id: dict[str, dict[str, Any]],
    all_planned_assets: set[str],
) -> str:
    """Derive a concise funnel label for a single upcoming (`planned`) item.

    Args:
        item: Capability dictionary with `status == "planned"`.
        assets_by_id: Asset metadata keyed by asset ID.
        all_planned_assets: Asset IDs whose capabilities are all `planned`.

    Returns:
        Short display tag suitable for the discovery pipeline box.
    """
    asset_id = item.get("asset", "")
    if asset_id in all_planned_assets and asset_id in assets_by_id:
        return str(assets_by_id[asset_id].get("short", asset_id))
    item_id = item.get("id", "")
    if item_id in UPCOMING_FUNNEL_LABELS:
        return UPCOMING_FUNNEL_LABELS[item_id]
    title = str(item.get("title", "")).strip()
    lead = re.split(r"[,:&(—/]|\s+from\s+", title, maxsplit=1)[0].strip()
    words = lead.split()
    if (
        len(words) >= 2
        and words[0].isupper()
        and len(words[0]) >= 3
        and words[0] not in {"ISO", "OTC", "LNG", "REC"}
    ):
        return words[0]
    if len(words) >= 2 and len(f"{words[0]} {words[1]}") <= 14:
        return f"{words[0]} {words[1]}"
    return _truncate(lead or title, 14)


def _upcoming_funnel_caption(data: dict[str, Any], limit: int = 26) -> str:
    """Build the Upcoming Roadmap funnel subtitle strictly from `planned` items.

    Args:
        data: Parsed roadmap catalog dictionary.
        limit: Maximum character length for the fixed-width SVG funnel box.

    Returns:
        Comma-separated summary of currently upcoming capabilities, or
        `"0 upcoming areas"` when none are `planned`.
    """
    capabilities = data.get("capabilities", [])
    planned = [item for item in capabilities if item.get("status") == "planned"]
    if not planned:
        return "0 upcoming areas"

    assets_by_id = {asset["id"]: asset for asset in data.get("assets", [])}
    upcoming_only_assets: set[str] = set()
    for asset_id in assets_by_id:
        asset_caps = [item for item in capabilities if item.get("asset") == asset_id]
        if any(item.get("status") == "planned" for item in asset_caps) and not any(
            item.get("status") in {"built", "active"} for item in asset_caps
        ):
            upcoming_only_assets.add(asset_id)

    planned_by_id = {item["id"]: item for item in planned}
    ordered_items: list[dict[str, Any]] = []
    seen_ids: set[str] = set()
    for preferred_id in UPCOMING_FUNNEL_LABELS:
        if preferred_id in planned_by_id:
            ordered_items.append(planned_by_id[preferred_id])
            seen_ids.add(preferred_id)
            if len(ordered_items) == 1:
                for asset_id in assets_by_id:
                    if asset_id in upcoming_only_assets:
                        for item in planned:
                            if (
                                item.get("asset") == asset_id
                                and item["id"] not in seen_ids
                            ):
                                ordered_items.append(item)
                                seen_ids.add(item["id"])
                                break
    for item in planned:
        if item["id"] not in seen_ids:
            ordered_items.append(item)
            seen_ids.add(item["id"])

    labels: list[str] = []
    for item in ordered_items:
        label = _upcoming_item_label(item, assets_by_id, upcoming_only_assets)
        if label and label not in labels:
            labels.append(label)

    chosen: list[str] = []
    for label in labels:
        candidate = ", ".join([*chosen, label])
        if len(candidate) <= limit:
            chosen.append(label)
    if chosen:
        return ", ".join(chosen)
    return _truncate(labels[0], limit)


def _counts(items: list[dict[str, Any]]) -> dict[str, int]:
    """Count items across the four roadmap statuses.

    Args:
        items: Sequence of capability dictionaries.

    Returns:
        Mapping of status key (`built`, `active`, `planned`, `unknown`, `total`)
        to counts.
    """
    counts = {status: 0 for status in VALID_STATUSES}
    for item in items:
        counts[item["status"]] += 1
    counts["total"] = len(items)
    return counts


def _svg_segmented_bar(
    x: float,
    y: float,
    width: float,
    height: float,
    counts: dict[str, int],
) -> list[str]:
    """Emit SVG rectangles for a proportional four-tier horizontal maturity bar.

    Args:
        x: Left x-coordinate.
        y: Top y-coordinate.
        width: Total bar width in pixels.
        height: Bar height in pixels.
        counts: Status count mapping from `_counts`.

    Returns:
        List of SVG element strings.
    """
    total = counts["total"]
    parts = [
        (
            f'<rect x="{x:.1f}" y="{y:.1f}" width="{width:.1f}" '
            f'height="{height:.1f}" rx="3.5" fill="#182238" />'
        )
    ]
    if total == 0:
        return parts
    cursor = x
    for status in VALID_STATUSES:
        n = counts[status]
        if n <= 0:
            continue
        seg_w = (n / total) * width
        fill = STATUS_COLORS[status][0]
        parts.append(
            f'<rect x="{cursor:.1f}" y="{y:.1f}" width="{max(seg_w - 0.8, 1.5):.1f}" '
            f'height="{height:.1f}" rx="2.5" fill="{fill}" />'
        )
        cursor += seg_w
    return parts


def render_svg(data: dict[str, Any]) -> str:
    """Render the self-contained graphical capability heatmap and discovery SVG.

    Args:
        data: Validated roadmap catalog dictionary.

    Returns:
        UTF-8 SVG markup string.
    """
    assets = data["assets"]
    stages = data["stages"]
    capabilities = data["capabilities"]
    totals = _counts(capabilities)
    audit_date = escape(data["sourceAuditDate"])

    width = 1254
    left_col_w = 210
    stage_w = 158
    col_gap = 8
    grid_x = 24
    header_y = 114
    row_h = 80
    row_gap = 8
    rows_top = header_y + 34
    grid_bottom = rows_top + len(assets) * (row_h + row_gap)
    funnel_y = grid_bottom + 20
    height = funnel_y + 136

    lines: list[str] = [
        (
            f'<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 {width} {height}" '
            f'width="{width}" height="{height}" role="img" '
            'aria-label="LeanETRM front-to-back capability and roadmap heatmap across '
            'Common Core, Natural Gas, Power, Crude Oil, LNG and NGLs">'
        ),
        "  <defs>",
        '    <linearGradient id="accent" x1="0%" y1="0%" x2="100%" y2="0%">',
        '      <stop offset="0%" stop-color="#8bb6ff" />',
        '      <stop offset="100%" stop-color="#ffb267" />',
        "    </linearGradient>",
        "  </defs>",
        (
            f'  <rect x="1" y="1" width="{width - 2}" height="{height - 2}" rx="14" '
            'fill="#090e1c" stroke="#22304f" stroke-width="1.5" />'
        ),
        '  <g font-family="system-ui, -apple-system, Segoe UI, sans-serif">',
        '    <rect x="24" y="20" width="44" height="4" rx="2" fill="url(#accent)" />',
        (
            '    <text x="24" y="48" font-size="21" font-weight="700" fill="#f3f5fa">'
            "LeanETRM · Front-to-Back Capability &amp; Roadmap Matrix</text>"
        ),
        (
            '    <text x="24" y="70" font-size="13" fill="#9aa3b9">'
            f"Common Core + 5 Asset Classes × 6 Lifecycle Stages · Audited Source Tree ({audit_date})"
            " · Hosted release qualification is separate</text>"
        ),
    ]

    # Top-right 4-tier legend pills flush with column 6 right edge (x=1230).
    legend_items = [
        ("built", f"Built Today ({totals['built']})", 142),
        ("active", f"In Flight ({totals['active']})", 128),
        ("planned", f"Upcoming ({totals['planned']})", 136),
        ("unknown", f"Known Unknowns ({totals['unknown']})", 172),
    ]
    pill_x = 1230 - (sum(w for _, _, w in legend_items) + 8 * (len(legend_items) - 1))
    for status, label, pill_w in legend_items:
        fg, bg, border = STATUS_COLORS[status]
        lines.append(
            f'    <rect x="{pill_x}" y="26" width="{pill_w}" height="28" rx="8" '
            f'fill="{bg}" stroke="{border}" stroke-width="1" />'
        )
        lines.append(f'    <circle cx="{pill_x + 14}" cy="40" r="4" fill="{fg}" />')
        lines.append(
            f'    <text x="{pill_x + 25}" y="44" font-size="12" font-weight="600" '
            f'fill="{fg}">{escape(label)}</text>'
        )
        pill_x += pill_w + 8

    # Column headers.
    lines.append(
        f'    <text x="{grid_x + 10}" y="{header_y + 20}" font-size="12" '
        'font-weight="700" fill="#8bb6ff">ASSET CLASS / SCOPE</text>'
    )
    for col_idx, stage in enumerate(stages):
        cx = grid_x + left_col_w + col_gap + col_idx * (stage_w + col_gap)
        lines.append(
            f'    <rect x="{cx}" y="{header_y - 2}" width="{stage_w}" height="30" '
            'rx="6" fill="#11192e" stroke="#1e2b47" stroke-width="1" />'
        )
        lines.append(
            f'    <text x="{cx + 10}" y="{header_y + 17}" font-size="12" '
            f'font-weight="700" fill="#f3f5fa">{escape(stage["num"])} '
            f"{escape(stage['short'])}</text>"
        )

    # Matrix rows.
    for row_idx, asset in enumerate(assets):
        ry = rows_top + row_idx * (row_h + row_gap)
        is_common = asset["id"] == "common"
        row_fill = "#121c33" if is_common else "#0e1526"
        row_stroke = "#324975" if is_common else "#1d2945"
        asset_items = [c for c in capabilities if c["asset"] == asset["id"]]
        asset_counts = _counts(asset_items)

        # Row header card.
        lines.append(
            f'    <rect x="{grid_x}" y="{ry}" width="{left_col_w}" height="{row_h}" '
            f'rx="8" fill="{row_fill}" stroke="{row_stroke}" stroke-width="1" />'
        )
        lines.append(
            f'    <text x="{grid_x + 12}" y="{ry + 22}" font-size="14" '
            f'font-weight="700" fill="#f3f5fa">{escape(asset["name"])}</text>'
        )
        lines.append(
            f'    <text x="{grid_x + 12}" y="{ry + 39}" font-size="12" '
            f'fill="#9aa3b9">{escape(_truncate(asset["tag"], 27))}</text>'
        )
        lines.extend(
            "    " + el
            for el in _svg_segmented_bar(
                grid_x + 12, ry + 48, left_col_w - 24, 6.5, asset_counts
            )
        )
        summary_txt = (
            f"{asset_counts['built']} built · {asset_counts['active']} flight · "
            f"{asset_counts['planned']} next"
        )
        if asset_counts["unknown"]:
            summary_txt += f" · {asset_counts['unknown']} gate"
        lines.append(
            f'    <text x="{grid_x + 12}" y="{ry + 70}" font-size="12" '
            f'fill="#9aa3b9">{escape(_truncate(summary_txt, 30))}</text>'
        )

        # Stage cells.
        for col_idx, stage in enumerate(stages):
            cx = grid_x + left_col_w + col_gap + col_idx * (stage_w + col_gap)
            cell_items = [
                c
                for c in capabilities
                if c["asset"] == asset["id"] and c["stage"] == stage["id"]
            ]
            cc = _counts(cell_items)
            lines.append(
                f'    <rect x="{cx}" y="{ry}" width="{stage_w}" height="{row_h}" '
                f'rx="8" fill="{row_fill}" stroke="{row_stroke}" stroke-width="1" />'
            )
            lines.append(
                f'    <text x="{cx + 10}" y="{ry + 20}" font-size="12" '
                f'font-weight="700" fill="#f3f5fa">'
                f"{cc['built']}/{cc['total']} built</text>"
            )

            # Status tag on top right of cell.
            if cc["active"] > 0:
                tag_st, tag_lbl = "active", f"{cc['active']} flight"
            elif cc["unknown"] > 0:
                tag_st, tag_lbl = "unknown", f"+{cc['unknown']} gate"
            elif cc["built"] == cc["total"] and cc["total"] > 0:
                tag_st, tag_lbl = "built", "Built"
            else:
                tag_st, tag_lbl = "planned", f"{cc['planned']} next"
            fg, bg, border = STATUS_COLORS[tag_st]
            tag_w = 56
            lines.append(
                f'    <rect x="{cx + stage_w - tag_w - 8}" y="{ry + 7}" '
                f'width="{tag_w}" height="18" rx="4" fill="{bg}" '
                f'stroke="{border}" stroke-width="1" />'
            )
            lines.append(
                f'    <text x="{cx + stage_w - tag_w / 2 - 8:.1f}" y="{ry + 20}" '
                f'text-anchor="middle" font-size="12" font-weight="600" '
                f'fill="{fg}">{escape(tag_lbl)}</text>'
            )

            lines.extend(
                "    " + el
                for el in _svg_segmented_bar(cx + 10, ry + 30, stage_w - 20, 6.5, cc)
            )

            first = cell_items[0]
            first_fg = STATUS_COLORS[first["status"]][0]
            lines.append(
                f'    <circle cx="{cx + 14}" cy="{ry + 50}" r="3" fill="{first_fg}" />'
            )
            lines.append(
                f'    <text x="{cx + 22}" y="{ry + 54}" font-size="12" '
                f'fill="#d9e0f0">{escape(_truncate(first["title"], 19))}</text>'
            )
            if len(cell_items) > 1:
                extra = f"+{len(cell_items) - 1} more area" + (
                    "s" if len(cell_items) > 2 else ""
                )
                lines.append(
                    f'    <text x="{cx + 22}" y="{ry + 71}" font-size="12" '
                    f'fill="#8bb6ff">{escape(extra)}</text>'
                )

    # Bottom Discovery Funnel Strip.
    lines.append(
        f'    <rect x="{grid_x}" y="{funnel_y}" width="{width - 48}" height="114" '
        'rx="10" fill="#0d1426" stroke="#22304f" stroke-width="1" />'
    )
    lines.append(
        f'    <text x="{grid_x + 14}" y="{funnel_y + 24}" font-size="13" '
        'font-weight="700" fill="#f3f5fa">'
        "How Uncertainty Becomes Verified Code · Discovery Pipeline</text>"
    )
    funnel_steps = [
        (
            "Unknown Unknowns",
            "Bespoke deals, new rules",
            "Structured refusal + pilot",
            "#9aa3b9",
            "#141b2d",
            "#3c4866",
            True,
        ),
        (
            "Known Unknowns",
            "GAAP/IFRS, EDI, ERP, scale",
            "Firm policy / pilot gate",
            "#c09cff",
            "#22183a",
            "#5a3d96",
            False,
        ),
        (
            "Upcoming Roadmap",
            _upcoming_funnel_caption(data),
            "Written contract & oracle",
            "#7eb2ff",
            "#11223e",
            "#2d528a",
            False,
        ),
        (
            "In Flight",
            "Close F4-11, 8B/8C, CSR",
            "TDD + adversarial review",
            "#ffb267",
            "#31210f",
            "#7d5324",
            False,
        ),
        (
            "Built Today",
            f"{totals['built']} audited areas",
            "Stock Postgres 19 ready",
            "#3dd68c",
            "#0f2d20",
            "#246b49",
            False,
        ),
    ]
    box_w = 216
    box_gap = 24.5
    bx = float(grid_x + 14)
    by = funnel_y + 36
    for idx, (title, sub1, sub2, fg, bg, border, dashed) in enumerate(funnel_steps):
        dash_attr = ' stroke-dasharray="5 4"' if dashed else ""
        lines.append(
            f'    <rect x="{bx:.1f}" y="{by}" width="{box_w}" height="66" rx="8" '
            f'fill="{bg}" stroke="{border}" stroke-width="1.2"{dash_attr} />'
        )
        lines.append(
            f'    <text x="{bx + 12:.1f}" y="{by + 20}" font-size="12" '
            f'font-weight="700" fill="{fg}">{escape(title)}</text>'
        )
        lines.append(
            f'    <text x="{bx + 12:.1f}" y="{by + 39}" font-size="12" '
            f'fill="#d9e0f0">{escape(sub1)}</text>'
        )
        lines.append(
            f'    <text x="{bx + 12:.1f}" y="{by + 56}" font-size="12" '
            f'fill="#9aa3b9">{escape(sub2)}</text>'
        )
        if idx < len(funnel_steps) - 1:
            ax1 = bx + box_w + 4
            ax2 = bx + box_w + box_gap - 6
            ay = by + 33
            lines.append(
                f'    <line x1="{ax1:.1f}" y1="{ay}" x2="{ax2:.1f}" y2="{ay}" '
                'stroke="#7c869e" stroke-width="1.5" />'
            )
            lines.append(
                f'    <polygon points="{ax2:.1f},{ay - 4} {ax2 + 6:.1f},{ay} {ax2:.1f},{ay + 4}" '
                'fill="#7c869e" />'
            )
        bx += box_w + box_gap

    lines.append("  </g>")
    lines.append("</svg>")
    return "\n".join(lines) + "\n"


def _rel_doc_link(doc_path: str) -> str:
    """Convert a repository-root `docs/...` path to a link relative to `docs/`.

    Args:
        doc_path: Path rooted at the repository root (e.g. `docs/context.md`).

    Returns:
        Path relative to `docs/roadmap.md`.
    """
    if doc_path.startswith("docs/"):
        return doc_path.removeprefix("docs/")
    return "../" + doc_path


def render_markdown(data: dict[str, Any]) -> str:
    """Render the GitHub-native graphical roadmap Markdown page.

    Args:
        data: Validated roadmap catalog dictionary.

    Returns:
        UTF-8 Markdown document string.
    """
    totals = _counts(data["capabilities"])
    stages_by_id = {stage["id"]: stage for stage in data["stages"]}
    assets_by_id = {asset["id"]: asset for asset in data["assets"]}
    capabilities_by_id = {item["id"]: item for item in data["capabilities"]}
    lines: list[str] = [
        (
            "<!-- Generated by tools/render_roadmap.py from docs/roadmap-data.json. "
            "Edit docs/roadmap-data.json and re-run tools/render_roadmap.py. -->"
        ),
        "",
        "# Graphical Capability & Roadmap Map",
        "",
        (
            f"Audited against this source tree on **{data['sourceAuditDate']}**. "
            f"{data['statusNote']}"
        ),
        "",
        (
            "> **Interactive Pivot Explorer:** For interactive pivoting by asset class, "
            "lifecycle stage, delivery horizon, Known/Unknown Unknowns and a live Desk Fit "
            "Evaluator, visit the companion explorer on [leanetrm.com/roadmap](https://leanetrm.com/roadmap). "
            "This page renders the static GitHub view from the same canonical source "
            "([roadmap-data.json](roadmap-data.json))."
        ),
        "",
        "![LeanETRM front-to-back capability and roadmap heatmap](images/capability-roadmap.svg)",
        "",
        "## Coverage at a glance",
        "",
        "| Tier | Count | Meaning |",
        "| --- | ---: | --- |",
    ]
    for status in data["statuses"]:
        sid = status["id"]
        lines.append(
            f"| **{status['label']}** | {totals[sid]} | {status['description']} |"
        )
    lines.append(
        f"| **Total tracked areas** | **{totals['total']}** | **6 scopes × 6 front-to-back stages** |"
    )

    views = data.get("practitionerViews", [])
    if views:
        lines.extend(
            [
                "",
                "## By practitioner role",
                "",
                (
                    "Each role lists the areas its daily work depends on and what "
                    "remains for each. The same areas appear by asset class further down."
                ),
                "",
            ]
        )
    for view in views:
        items = [capabilities_by_id[ref_id] for ref_id in view["ids"]]
        vc = _counts(items)
        lines.extend(
            [
                "<details>",
                (
                    f"<summary><strong>{view['label']}</strong> — {view['needs']} "
                    f"({vc['built']} Built · {vc['active']} In Flight · "
                    f"{vc['planned']} Upcoming · {vc['unknown']} Known Unknowns)"
                    "</summary>"
                ),
                "",
                "| Status | Capability | Scope | Next / Boundary | Doc |",
                "| --- | --- | --- | --- | --- |",
            ]
        )
        for item in items:
            lines.append(
                f"| **{STATUS_BADGE_TEXT[item['status']]}** | {item['title']} "
                f"| {assets_by_id[item['asset']]['short']} | {item['gap']} "
                f"| [{item['doc']}]({_rel_doc_link(item['doc'])}) |"
            )
        lines.extend(["", "</details>", ""])

    lines.extend(
        [
            "",
            "## Shared architecture backbone (applies to every desk)",
            "",
            "| Contract | What it guarantees | Owning doc |",
            "| --- | --- | --- |",
        ]
    )
    for pillar in data["backbone"]:
        doc_rel = _rel_doc_link(pillar["doc"])
        lines.append(
            f"| **{pillar['title']}** | {pillar['desc']} | [{pillar['doc']}]({doc_rel}) |"
        )

    lines.extend(
        [
            "",
            "## Zoom by asset class (expand any desk)",
            "",
            (
                "Click any asset class below to inspect what works today, what is in flight, "
                "what is upcoming, and which Known Unknowns depend on firm- or market-specific scoping."
            ),
            "",
        ]
    )

    for asset in data["assets"]:
        items = [c for c in data["capabilities"] if c["asset"] == asset["id"]]
        ac = _counts(items)
        summary = (
            f"<strong>{asset['name']}</strong> — {asset['tag']} "
            f"({ac['built']} Built · {ac['active']} In Flight · "
            f"{ac['planned']} Upcoming · {ac['unknown']} Known Unknowns)"
        )
        lines.extend(
            [
                "<details>",
                f"<summary>{summary}</summary>",
                "",
                asset["summary"],
                "",
                "| Stage | Status | Capability | Today / Foundation | Next / Boundary | Doc |",
                "| --- | --- | --- | --- | --- | --- |",
            ]
        )
        for stage in data["stages"]:
            stage_items = [c for c in items if c["stage"] == stage["id"]]
            for item in stage_items:
                st = stages_by_id[item["stage"]]
                doc_rel = _rel_doc_link(item["doc"])
                lines.append(
                    f"| {st['num']} {st['short']} | **{STATUS_BADGE_TEXT[item['status']]}** "
                    f"| {item['title']} | {item['built']} | {item['gap']} "
                    f"| [{item['doc']}]({doc_rel}) |"
                )
        lines.extend(["", "</details>", ""])

    lines.extend(
        [
            "## Known Unknowns & Unknown Unknowns",
            "",
            (
                "Enterprise ETRM deployments always encounter firm-specific policies "
                "(**Known Unknowns**) and unanticipated deal structures or rule changes "
                "(**Unknown Unknowns**). LeanETRM never silently defaults missing rules."
            ),
            "",
            "### Known Unknowns (explicit firm, market & jurisdiction gates)",
            "",
            "| Category | Scope | Gate | Foundation | Why it cannot be silently defaulted |",
            "| --- | --- | --- | --- | --- |",
        ]
    )
    for item in data["capabilities"]:
        if item["status"] != "unknown":
            continue
        asset_short = assets_by_id[item["asset"]]["short"]
        lines.append(
            f"| {item['unknownCategory']} | {asset_short} | **{item['title']}** "
            f"| {item['built']} | {item['gap']} |"
        )

    lines.extend(
        [
            "",
            "### Unknown Unknowns (uncharted reality) & architectural defenses",
            "",
            "| Uncharted category | Examples | Extension path |",
            "| --- | --- | --- |",
        ]
    )
    for ex in data["unknownUnknowns"]:
        lines.append(f"| **{ex['category']}** | {ex['examples']} | {ex['path']} |")

    lines.extend(["", "**How the architecture stays resilient:**", ""])
    for defense in data["architecturalDefenses"]:
        lines.append(f"- **{defense['num']} · {defense['title']}:** {defense['desc']}")

    lines.extend(
        [
            "",
            "## Related guides",
            "",
            "- [Front-to-back practitioner coverage](front-to-back-coverage.md)",
            "- [Delivery plan and acceptance criteria](plan.md)",
            "- [Accounting coverage and policy boundary](accounting-policy-boundary.md)",
            "- [Scheduling workflows and contribution areas](scheduling-roadmap.md)",
            "- [Hosted pilot baseline and limits](hosted-pilot.md)",
            "",
        ]
    )
    return "\n".join(lines)


def check_outputs(repo_root: Path) -> list[str]:
    """Check whether generated SVG and Markdown files match the JSON catalog.

    Args:
        repo_root: Repository root containing `docs/roadmap-data.json`.

    Returns:
        List of drifted or missing output path descriptions; empty when current.
    """
    catalog = load_catalog(repo_root / "docs" / "roadmap-data.json")
    errors = validate_catalog(catalog, repo_root)
    if errors:
        return errors

    expected = {
        repo_root / "docs" / "images" / "capability-roadmap.svg": render_svg(catalog),
        repo_root / "docs" / "roadmap.md": render_markdown(catalog),
    }
    drift: list[str] = []
    for path, content in expected.items():
        if not path.is_file():
            drift.append(f"Missing generated file: {path.relative_to(repo_root)}")
        elif path.read_text(encoding="utf-8") != content:
            drift.append(f"Out-of-date generated file: {path.relative_to(repo_root)}")
    return drift


def main(argv: list[str] | None = None) -> int:
    """CLI entry point to render or verify roadmap outputs.

    Args:
        argv: Optional CLI argument list; defaults to `sys.argv[1:]`.

    Returns:
        Process exit code (`0` on success, `1` on validation error or drift).
    """
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument(
        "--check",
        action="store_true",
        help="Verify generated files match docs/roadmap-data.json without writing.",
    )
    args = parser.parse_args(argv)

    catalog = load_catalog(CATALOG_PATH)
    errors = validate_catalog(catalog, ROOT)
    if errors:
        for error in errors:
            print(f"ERROR: {error}", file=sys.stderr)
        return 1

    if args.check:
        drift = check_outputs(ROOT)
        if drift:
            for item in drift:
                print(f"DRIFT: {item}", file=sys.stderr)
            return 1
        print("OK: roadmap SVG and Markdown match docs/roadmap-data.json.")
        return 0

    SVG_PATH.parent.mkdir(parents=True, exist_ok=True)
    SVG_PATH.write_text(render_svg(catalog), encoding="utf-8")
    MARKDOWN_PATH.write_text(render_markdown(catalog), encoding="utf-8")
    print(f"Wrote {SVG_PATH.relative_to(ROOT)} and {MARKDOWN_PATH.relative_to(ROOT)}.")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
