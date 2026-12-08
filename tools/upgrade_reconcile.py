"""Compare pre- and post-upgrade snapshots into intended, rounding, and unexplained lists."""

import json
import re
from collections.abc import Mapping, Sequence
from dataclasses import asdict, dataclass
from fractions import Fraction
from pathlib import Path
from typing import Any

VALID_CATEGORIES = frozenset(
    ("curve", "position", "valuation", "pnl", "risk", "risk_display")
)
ALLOWED_SCOPE_KEYS_BY_CATEGORY: dict[str, frozenset[str]] = {
    "curve": frozenset(("closeSession", "curve", "pointKey", "currency")),
    "position": frozenset(
        (
            "closeSession",
            "book",
            "bookId",
            "tradeId",
            "bindingId",
            "instrumentType",
            "currency",
        )
    ),
    "valuation": frozenset(
        (
            "closeSession",
            "book",
            "bookId",
            "tradeId",
            "bindingId",
            "instrumentType",
            "currency",
        )
    ),
    "pnl": frozenset(
        (
            "pnlScope",
            "entryKind",
            "book",
            "bookId",
            "tradeId",
            "bindingId",
            "instrumentType",
            "currency",
        )
    ),
    "risk": frozenset(
        (
            "entryKind",
            "factor",
            "measure",
            "book",
            "bookId",
            "tradeId",
            "bindingId",
            "instrumentType",
            "currency",
        )
    ),
    "risk_display": frozenset(
        (
            "entryKind",
            "factor",
            "measure",
            "book",
            "bookId",
            "tradeId",
            "bindingId",
            "instrumentType",
            "currency",
        )
    ),
}
STRUCTURAL_ONLY_SCOPE_KEYS = frozenset(("closeSession", "entryKind", "pnlScope"))
CHANGE_ID_RE = re.compile(r"[a-z0-9][a-z0-9._-]*\Z")
DECISION_RE = re.compile(r"D[1-9][0-9]*\Z")
RELEASE_RE = re.compile(
    r"(?:unreleased|(?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*))\Z"
)
METRIC_RE = re.compile(r"[A-Za-z][A-Za-z0-9_]*\Z")

# Documented calculation tolerances from the repository's own contracts.
# Exact-rational calculations (valuations, positions, P&L, exact_rational_portfolio_repricing_v1
# risk, curve marks) have tolerance 0 and never enter the rounding list.
RATE_DISCOUNT_TOLERANCE = Fraction(1, 10**18)
RISK_DISPLAY_TOLERANCE = Fraction(1, 10**12)


@dataclass(frozen=True)
class IntendedChange:
    """One advance declaration of an intentional calculation change."""

    id: str
    decision: str
    release: str
    category: str
    metric: str
    scope: Mapping[str, str]
    reason: str

    def matches(self, category: str, metric: str, scope: Mapping[str, str]) -> bool:
        """Return whether this declaration covers a given difference."""
        if self.category != category or self.metric != metric:
            return False
        return all(scope.get(key) == value for key, value in self.scope.items())


@dataclass(frozen=True)
class Difference:
    """One observed difference between pre-upgrade and post-upgrade results."""

    classification: str
    category: str
    metric: str
    key: str
    before: str | None
    after: str | None
    delta: str | None
    policy: str
    tolerance: str | None = None
    decision: str | None = None
    intended_id: str | None = None
    reason: str | None = None


@dataclass(frozen=True)
class ReconciliationReport:
    """Complete three-list reconciliation between two upgrade snapshots."""

    previous_ref: str
    previous_commit: str
    candidate_ref: str
    candidate_commit: str
    baseline_kind: str
    migrations_applied: tuple[str, ...]
    book_size: Mapping[str, Any]
    closes: Mapping[str, Any]
    total_compared: int
    counts_by_category: Mapping[str, int]
    intended: tuple[Difference, ...]
    rounding: tuple[Difference, ...]
    unexplained: tuple[Difference, ...]

    @property
    def ok(self) -> bool:
        """Pass iff there are zero unexplained differences."""
        return len(self.unexplained) == 0

    def to_dict(self) -> dict[str, Any]:
        """Serialize this report to a JSON-compatible dictionary."""
        return {
            "ok": self.ok,
            "previousRef": self.previous_ref,
            "previousCommit": self.previous_commit,
            "candidateRef": self.candidate_ref,
            "candidateCommit": self.candidate_commit,
            "baselineKind": self.baseline_kind,
            "migrationsApplied": list(self.migrations_applied),
            "bookSize": dict(self.book_size),
            "closes": dict(self.closes),
            "totalCompared": self.total_compared,
            "countsByCategory": dict(self.counts_by_category),
            "summary": {
                "intended": len(self.intended),
                "rounding": len(self.rounding),
                "unexplained": len(self.unexplained),
            },
            "intended": [asdict(item) for item in self.intended],
            "rounding": [asdict(item) for item in self.rounding],
            "unexplained": [asdict(item) for item in self.unexplained],
        }


def parse_exact_number(value: str | None) -> Fraction | None:
    """Parse an exact decimal or rational wire value into a Fraction, or None."""
    if value is None:
        return None
    text = value.strip()
    if not text:
        return None
    lowered = text.lower()
    if lowered in ("nan", "inf", "+inf", "-inf", "infinity", "+infinity", "-infinity"):
        return None
    try:
        return Fraction(text)
    except (ValueError, ZeroDivisionError):
        return None


def documented_tolerance(category: str, metric: str, policy: str) -> Fraction:
    """Return the documented numerical tolerance for one calculation metric.

    Args:
        category: Result category (curve, position, valuation, pnl, risk, risk_display).
        metric: Metric field name.
        policy: Explicit calculation or display policy reported by the backend.

    Returns:
        Zero for exact-rational calculations, or the exact documented rounding
        quantum for rounded policies.
    """
    if (
        category == "curve"
        and metric == "discountFactor"
        and policy == "rate_curve_lattice30_to_even_18_v1"
    ):
        return RATE_DISCOUNT_TOLERANCE
    if category == "risk_display" and policy == "risk_decimal_display_v1":
        return RISK_DISPLAY_TOLERANCE
    return Fraction(0)


def _format_fraction(value: Fraction) -> str:
    if value.denominator == 1:
        return str(value.numerator)
    return f"{value.numerator}/{value.denominator}"


def _format_tolerance(tolerance: Fraction) -> str:
    if tolerance == 0:
        return "0 (exact)"
    if tolerance == RATE_DISCOUNT_TOLERANCE:
        return "1e-18 (rate_curve_lattice30_to_even_18_v1)"
    if tolerance == RISK_DISPLAY_TOLERANCE:
        return "1e-12 (risk_decimal_display_v1)"
    return _format_fraction(tolerance)


def load_intended_changes(path: Path) -> list[IntendedChange]:
    """Load and strictly validate the intended calculation changes registry.

    Args:
        path: Path to `docs/releases/intended-changes.json`.

    Returns:
        Validated list of `IntendedChange` declarations.

    Raises:
        ValueError: The file does not match the required strict schema.
    """
    raw = json.loads(path.read_text(encoding="utf-8"))
    if not isinstance(raw, dict) or set(raw.keys()) != {"format", "changes"}:
        raise ValueError(
            "Intended changes file must be a JSON object with exact keys 'format' and 'changes'."
        )
    if raw["format"] != 1 or not isinstance(raw["changes"], list):
        raise ValueError(
            "Intended changes file requires format == 1 and a 'changes' list."
        )

    required_keys = {
        "id",
        "decision",
        "release",
        "category",
        "metric",
        "scope",
        "reason",
    }
    seen_ids: set[str] = set()
    loaded: list[IntendedChange] = []
    for index, entry in enumerate(raw["changes"]):
        if not isinstance(entry, dict) or set(entry.keys()) != required_keys:
            raise ValueError(
                f"Entry #{index} must have exact keys {sorted(required_keys)}."
            )
        change_id = entry["id"]
        decision = entry["decision"]
        release = entry["release"]
        category = entry["category"]
        metric = entry["metric"]
        scope = entry["scope"]
        reason = entry["reason"]

        if not isinstance(change_id, str) or CHANGE_ID_RE.fullmatch(change_id) is None:
            raise ValueError(f"Entry #{index} has invalid id: {change_id!r}")
        if change_id in seen_ids:
            raise ValueError(f"Duplicate intended-change id: {change_id!r}")
        seen_ids.add(change_id)

        if not isinstance(decision, str) or DECISION_RE.fullmatch(decision) is None:
            raise ValueError(
                f"Entry {change_id!r} must name an assigned decision (D<number>), "
                f"got {decision!r}."
            )
        if not isinstance(release, str) or RELEASE_RE.fullmatch(release) is None:
            raise ValueError(f"Entry {change_id!r} has invalid release: {release!r}")
        if not isinstance(category, str) or category not in VALID_CATEGORIES:
            raise ValueError(f"Entry {change_id!r} has invalid category: {category!r}")
        if not isinstance(metric, str) or METRIC_RE.fullmatch(metric) is None:
            raise ValueError(
                f"Entry {change_id!r} must name an exact metric without wildcards: {metric!r}"
            )
        if not isinstance(scope, dict) or not scope:
            raise ValueError(
                f"Entry {change_id!r} must declare a non-empty scope mapping."
            )
        allowed_keys = ALLOWED_SCOPE_KEYS_BY_CATEGORY[category]
        validated_scope: dict[str, str] = {}
        for key, value in scope.items():
            if key not in allowed_keys:
                raise ValueError(
                    f"Entry {change_id!r} uses unsupported scope key {key!r} "
                    f"for category {category!r}."
                )
            if not isinstance(value, str) or not value.strip() or "*" in value:
                raise ValueError(
                    f"Entry {change_id!r} scope[{key!r}] must be a non-empty exact string."
                )
            validated_scope[key] = value
        if not (set(validated_scope) - STRUCTURAL_ONLY_SCOPE_KEYS):
            raise ValueError(
                f"Entry {change_id!r} scope must narrow by at least one economic or "
                "entity identifier (not only closeSession, entryKind, or pnlScope)."
            )
        if not isinstance(reason, str) or not reason.strip():
            raise ValueError(f"Entry {change_id!r} must include a non-empty reason.")

        loaded.append(
            IntendedChange(
                id=change_id,
                decision=decision,
                release=release,
                category=category,
                metric=metric,
                scope=validated_scope,
                reason=reason.strip(),
            )
        )
    return loaded


def _classify(
    *,
    category: str,
    metric: str,
    key: str,
    scope: Mapping[str, str],
    before_raw: str | None,
    after_raw: str | None,
    policy: str,
    intended_changes: Sequence[IntendedChange],
) -> Difference | None:
    if before_raw is None and after_raw is None:
        return None
    before_num = parse_exact_number(before_raw)
    after_num = parse_exact_number(after_raw)
    if before_num is not None and after_num is not None:
        if before_num == after_num:
            return None
        diff_value = after_num - before_num
        delta_text = _format_fraction(diff_value)
    else:
        if before_raw == after_raw:
            return None
        diff_value = None
        delta_text = None

    for declaration in intended_changes:
        if declaration.matches(category, metric, scope):
            return Difference(
                classification="intended",
                category=category,
                metric=metric,
                key=key,
                before=before_raw,
                after=after_raw,
                delta=delta_text,
                policy=policy,
                decision=declaration.decision,
                intended_id=declaration.id,
                reason=declaration.reason,
            )

    tolerance = documented_tolerance(category, metric, policy)
    if diff_value is not None and tolerance > 0 and abs(diff_value) <= tolerance:
        return Difference(
            classification="rounding",
            category=category,
            metric=metric,
            key=key,
            before=before_raw,
            after=after_raw,
            delta=delta_text,
            policy=policy,
            tolerance=_format_tolerance(tolerance),
        )

    return Difference(
        classification="unexplained",
        category=category,
        metric=metric,
        key=key,
        before=before_raw,
        after=after_raw,
        delta=delta_text,
        policy=policy,
        tolerance=_format_tolerance(tolerance),
    )


def _str_or_none(value: Any) -> str | None:
    if value is None:
        return None
    return str(value)


def _scope_from(record: Mapping[str, Any], keys: Sequence[str]) -> dict[str, str]:
    result: dict[str, str] = {}
    for key in keys:
        value = record.get(key)
        if value is not None and str(value) != "":
            result[key] = str(value)
    return result


def _index_records(
    records: Sequence[Mapping[str, Any]], key_fields: Sequence[str]
) -> dict[tuple[str, ...], Mapping[str, Any]]:
    indexed: dict[tuple[str, ...], Mapping[str, Any]] = {}
    for record in records:
        key_tuple = tuple(
            "" if record.get(field) is None else str(record.get(field))
            for field in key_fields
        )
        if key_tuple in indexed:
            raise ValueError(
                f"Duplicate snapshot key {key_tuple!r} for fields {key_fields}."
            )
        indexed[key_tuple] = record
    return indexed


SEMVER_TEXT_RE = re.compile(r"v?(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\Z")


def _parse_semver(value: str) -> tuple[int, int, int] | None:
    match = SEMVER_TEXT_RE.fullmatch(value.strip())
    if match is None:
        return None
    return (int(match.group(1)), int(match.group(2)), int(match.group(3)))


def _active_intended_changes(
    intended_changes: Sequence[IntendedChange],
    previous_ref: str,
    candidate_ref: str,
) -> list[IntendedChange]:
    """Keep declarations that apply to the `(previous_ref, candidate_ref]` upgrade window."""
    prev_semver = _parse_semver(previous_ref)
    cand_semver = _parse_semver(candidate_ref)
    active: list[IntendedChange] = []
    for entry in intended_changes:
        if entry.release == "unreleased":
            if cand_semver is None:
                active.append(entry)
            continue
        release_semver = _parse_semver(entry.release)
        if release_semver is None:
            continue
        if prev_semver is not None and release_semver <= prev_semver:
            continue
        if cand_semver is not None and release_semver > cand_semver:
            continue
        active.append(entry)
    return active


def reconcile(
    before: Mapping[str, Any],
    after: Mapping[str, Any],
    *,
    intended_changes: Sequence[IntendedChange],
    migrations_applied: Sequence[str],
    baseline_kind: str = "explicit",
) -> ReconciliationReport:
    """Compare two upgrade snapshots and sort every difference into three lists.

    Args:
        before: Pre-upgrade snapshot dictionary captured on the previous release.
        after: Post-upgrade snapshot dictionary captured on the candidate version.
        intended_changes: Validated advance declarations from `docs/releases/`.
        migrations_applied: Ordered list of new migration filenames applied in place.
        baseline_kind: How the previous release reference was selected.

    Returns:
        A `ReconciliationReport` with `intended`, `rounding`, and `unexplained` lists.
    """
    active_intended = _active_intended_changes(
        intended_changes, str(before.get("ref", "")), str(after.get("ref", ""))
    )
    intended: list[Difference] = []
    rounding: list[Difference] = []
    unexplained: list[Difference] = []
    counts_by_category: dict[str, int] = {
        "curve": 0,
        "position": 0,
        "valuation": 0,
        "pnl": 0,
        "risk": 0,
        "risk_display": 0,
    }

    def record_diff(diff: Difference | None) -> None:
        if diff is None:
            return
        if diff.classification == "intended":
            intended.append(diff)
        elif diff.classification == "rounding":
            rounding.append(diff)
        else:
            unexplained.append(diff)

    def compare_section(
        *,
        section_name: str,
        key_fields: Sequence[str],
        scope_fields: Sequence[str],
        metadata_fields: Sequence[str],
        metric_groups: Sequence[tuple[str, str, str]],
    ) -> None:
        before_map = _index_records(before.get(section_name, ()), key_fields)
        after_map = _index_records(after.get(section_name, ()), key_fields)
        all_keys = sorted(set(before_map) | set(after_map))
        for key_tuple in all_keys:
            key = "|".join(key_tuple)
            left = before_map.get(key_tuple)
            right = after_map.get(key_tuple)
            if left is None or right is None:
                sample = left if left is not None else right
                assert sample is not None
                primary_category = metric_groups[0][0]
                counts_by_category[primary_category] += 1
                record_diff(
                    _classify(
                        category=primary_category,
                        metric="record_presence",
                        key=key,
                        scope=_scope_from(sample, scope_fields),
                        before_raw="present" if left is not None else "missing",
                        after_raw="present" if right is not None else "missing",
                        policy="exact",
                        intended_changes=active_intended,
                    )
                )
                continue
            scope = _scope_from(right, scope_fields)
            primary_category = metric_groups[0][0]
            for meta_field in metadata_fields:
                left_meta = _str_or_none(left.get(meta_field))
                right_meta = _str_or_none(right.get(meta_field))
                if left_meta != right_meta:
                    record_diff(
                        _classify(
                            category=primary_category,
                            metric=meta_field,
                            key=key,
                            scope=scope,
                            before_raw=left_meta,
                            after_raw=right_meta,
                            policy="exact",
                            intended_changes=active_intended,
                        )
                    )
            for category, metrics_field, policy_field in metric_groups:
                left_metrics = left.get(metrics_field) or {}
                right_metrics = right.get(metrics_field) or {}
                left_policy = str(left.get(policy_field) or "exact")
                right_policy = str(right.get(policy_field) or "exact")
                if left_policy != right_policy:
                    record_diff(
                        _classify(
                            category=category,
                            metric=policy_field,
                            key=key,
                            scope=scope,
                            before_raw=left_policy,
                            after_raw=right_policy,
                            policy="exact",
                            intended_changes=active_intended,
                        )
                    )
                    effective_policy = f"{left_policy} -> {right_policy}"
                else:
                    effective_policy = right_policy
                for metric in sorted(set(left_metrics) | set(right_metrics)):
                    before_raw = _str_or_none(left_metrics.get(metric))
                    after_raw = _str_or_none(right_metrics.get(metric))
                    if before_raw is None and after_raw is None:
                        continue
                    counts_by_category[category] += 1
                    record_diff(
                        _classify(
                            category=category,
                            metric=metric,
                            key=key,
                            scope=scope,
                            before_raw=before_raw,
                            after_raw=after_raw,
                            policy=effective_policy,
                            intended_changes=active_intended,
                        )
                    )

    compare_section(
        section_name="curves",
        key_fields=("closeSession", "curve", "pointKey"),
        scope_fields=("closeSession", "curve", "pointKey", "currency"),
        metadata_fields=("currency",),
        metric_groups=(("curve", "metrics", "policy"),),
    )
    compare_section(
        section_name="positions",
        key_fields=("closeSession", "tradeId", "bindingId"),
        scope_fields=(
            "closeSession",
            "tradeId",
            "bindingId",
            "book",
            "bookId",
            "instrumentType",
            "currency",
        ),
        metadata_fields=("currency", "bookId", "instrumentType"),
        metric_groups=(
            ("position", "positionMetrics", "policy"),
            ("valuation", "valuationMetrics", "policy"),
        ),
    )
    compare_section(
        section_name="pnl",
        key_fields=("pnlScope", "entryKind", "currency", "tradeId", "bindingId"),
        scope_fields=(
            "pnlScope",
            "entryKind",
            "book",
            "bookId",
            "tradeId",
            "bindingId",
            "instrumentType",
            "currency",
        ),
        metadata_fields=("bookId", "instrumentType"),
        metric_groups=(("pnl", "metrics", "policy"),),
    )
    compare_section(
        section_name="risk",
        key_fields=(
            "entryKind",
            "factor",
            "measure",
            "bookId",
            "tradeId",
            "bindingId",
            "currency",
        ),
        scope_fields=(
            "entryKind",
            "factor",
            "measure",
            "book",
            "bookId",
            "tradeId",
            "bindingId",
            "instrumentType",
            "currency",
        ),
        metadata_fields=("instrumentType",),
        metric_groups=(
            ("risk", "metrics", "numericalPolicy"),
            ("risk_display", "displayMetrics", "displayPolicy"),
        ),
    )

    for category, count in counts_by_category.items():
        if count == 0:
            unexplained.append(
                Difference(
                    classification="unexplained",
                    category=category,
                    metric="category_coverage",
                    key=category,
                    before="0 compared",
                    after="0 compared",
                    delta=None,
                    policy="exact",
                    tolerance="0 (exact)",
                    reason=(
                        f"Category {category!r} recorded zero metrics; "
                        "refusing silent empty reconciliation."
                    ),
                )
            )

    total_compared = sum(counts_by_category.values())
    return ReconciliationReport(
        previous_ref=str(before.get("ref", "")),
        previous_commit=str(before.get("commit", "")),
        candidate_ref=str(after.get("ref", "")),
        candidate_commit=str(after.get("commit", "")),
        baseline_kind=baseline_kind,
        migrations_applied=tuple(migrations_applied),
        book_size=dict(after.get("bookSize") or before.get("bookSize") or {}),
        closes=dict(after.get("closes") or before.get("closes") or {}),
        total_compared=total_compared,
        counts_by_category=counts_by_category,
        intended=tuple(intended),
        rounding=tuple(rounding),
        unexplained=tuple(unexplained),
    )


def _markdown_table(headers: Sequence[str], rows: Sequence[Sequence[str]]) -> str:
    def cell(value: str) -> str:
        return value.replace("|", "\\|").replace("\n", " ")

    lines = [
        "| " + " | ".join(headers) + " |",
        "| " + " | ".join("---" for _ in headers) + " |",
    ]
    for row in rows:
        lines.append("| " + " | ".join(cell(item) for item in row) + " |")
    return "\n".join(lines)


def render_markdown_report(
    report: ReconciliationReport, *, max_rows_per_list: int = 200
) -> str:
    """Render a human-readable Markdown upgrade reconciliation report."""
    status = (
        "PASS (0 unexplained differences)"
        if report.ok
        else f"FAIL ({len(report.unexplained)} unexplained difference(s))"
    )
    size = report.book_size
    trades = size.get("trades", 0)
    positions = size.get("positions", 0)
    distinct_curves = size.get("distinctCurves", 0)
    curve_objects = size.get("curveObjects", distinct_curves)
    books = size.get("books", 0)

    if report.migrations_applied:
        mig_summary = (
            f"{len(report.migrations_applied)} applied in place "
            f"(`{report.migrations_applied[0]}` .. `{report.migrations_applied[-1]}`)"
        )
    else:
        mig_summary = "0 new migrations applied"

    lines: list[str] = [
        "# Upgrade Reconciliation Report",
        "",
        f"- **Outcome:** {status}",
        f"- **Previous release:** `{report.previous_ref}` (`{report.previous_commit[:12]}`) [{report.baseline_kind}]",
        f"- **Candidate:** `{report.candidate_ref}` (`{report.candidate_commit[:12]}`)",
        f"- **Migrations applied in place (no re-seed):** {mig_summary}",
        f"- **Numbers compared:** {report.total_compared:,} "
        + "("
        + ", ".join(
            f"{name}: {count:,}" for name, count in report.counts_by_category.items()
        )
        + ")",
        (
            f"- **Three-list counts:** Intended: **{len(report.intended)}** · "
            f"Rounding: **{len(report.rounding)}** · "
            f"Unexplained: **{len(report.unexplained)}**"
        ),
        "",
        "## Tested book size",
        "",
        (
            f"The seeded database holds **{trades} trades**, **{positions} positions**, "
            f"**{books} books**, and **{distinct_curves} distinct curves** "
            f"({curve_objects} revision-scoped curve objects) from the standard synthetic "
            "seed plus the regional currency seed (`regional_currency_examples_v1`)."
        ),
        "",
    ]

    by_book = size.get("byBook") or {}
    by_type = size.get("byInstrumentType") or {}
    by_currency = size.get("byCurrency") or {}
    if by_book or by_type or by_currency:
        lines.append(
            "- **By book:** "
            + ", ".join(f"{name}: {count}" for name, count in sorted(by_book.items()))
        )
        lines.append(
            "- **By instrument type:** "
            + ", ".join(f"{name}: {count}" for name, count in sorted(by_type.items()))
        )
        lines.append(
            "- **By currency:** "
            + ", ".join(
                f"{name.upper()}: {count}"
                for name, count in sorted(by_currency.items())
            )
        )
        lines.append("")

    lines.extend(
        [
            (
                f"This book is intentionally small ({trades} trades across futures, "
                "monthly/daily financial swaps, heat-rate swaps, and GBP/EUR/CAD "
                "discounted swaps). "
                "It exercises schema continuity, multi-currency discounting, connected curves, "
                "Blotter valuation, P&L, and exact-rational risk, but does not cover listed "
                "options, physical gas/crude/LNG, PPAs, or large-portfolio scale. "
                "To test a larger synthetic book without slowing everyday checks, add a "
                "deterministic bulk generator (seeded from a fixed PRNG seed through the "
                "existing booking APIs across multi-month strips, multiple books, exchange "
                "options, PPAs, and physical gas/crude trades—for example 500–2,000 trades "
                "over 50+ curves) behind an opt-in `--book-profile large` flag for nightly runs."
            ),
            "",
        ]
    )

    def render_list(
        heading: str, items: Sequence[Difference], headers: Sequence[str], fmt: Any
    ) -> None:
        lines.append(f"## {heading} ({len(items)})")
        lines.append("")
        if not items:
            lines.append("None.")
            lines.append("")
            return
        shown = items[:max_rows_per_list]
        lines.append(_markdown_table(headers, [fmt(item) for item in shown]))
        if len(items) > max_rows_per_list:
            lines.append("")
            lines.append(
                f"_Showing first {max_rows_per_list} of {len(items)} entries; "
                "see the JSON report artifact for the complete list._"
            )
        lines.append("")

    render_list(
        "Intended changes",
        report.intended,
        (
            "Decision",
            "ID",
            "Category",
            "Metric",
            "Key",
            "Before",
            "After",
            "Delta",
            "Reason",
        ),
        lambda d: (
            d.decision or "",
            d.intended_id or "",
            d.category,
            d.metric,
            d.key,
            d.before or "null",
            d.after or "null",
            d.delta or "-",
            d.reason or "",
        ),
    )
    render_list(
        "Rounding differences",
        report.rounding,
        (
            "Category",
            "Metric",
            "Policy",
            "Tolerance",
            "Key",
            "Before",
            "After",
            "Delta",
        ),
        lambda d: (
            d.category,
            d.metric,
            d.policy,
            d.tolerance or "",
            d.key,
            d.before or "null",
            d.after or "null",
            d.delta or "-",
        ),
    )
    render_list(
        "Unexplained differences",
        report.unexplained,
        (
            "Category",
            "Metric",
            "Policy",
            "Tolerance",
            "Key",
            "Before",
            "After",
            "Delta",
        ),
        lambda d: (
            d.category,
            d.metric,
            d.policy,
            d.tolerance or "",
            d.key,
            d.before or "null",
            d.after or "null",
            d.delta or "-",
        ),
    )
    return "\n".join(lines)
