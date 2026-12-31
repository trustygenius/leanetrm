"""Behavior checks for upgrade reconciliation, three-list sorting, and ref selection."""

import json
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / "tools"))

import check_upgrade_reconciliation as harness
import upgrade_reconcile as rec


def _base_snapshot() -> dict[str, object]:
    return {
        "ref": "v0.1.0",
        "commit": "a" * 40,
        "migrationCount": 524,
        "lastMigration": "0524_binary64_risk_receipts_and_policy.sql",
        "bookSize": {
            "books": 3,
            "trades": 35,
            "positions": 35,
            "distinctCurves": 19,
            "curveObjects": 20,
            "byBook": {
                "Book A": 4,
                "Book B": 28,
                "Synthetic regional currencies": 3,
            },
            "byInstrumentType": {
                "future": 8,
                "financial_swap": 27,
            },
            "byCurrency": {"usd": 32, "gbp": 1, "eur": 1, "cad": 1},
        },
        "closes": {
            "primary": {
                "session": "nyc_close",
                "businessDate": "2020-12-18",
                "at": "2020-12-18T21:00:00+00:00",
            },
            "opening": {
                "session": "nyc_close",
                "businessDate": "2020-12-17",
                "at": "2020-12-17T21:00:00+00:00",
            },
            "regional": {
                "session": "uk_close",
                "businessDate": "2020-12-18",
                "at": "2020-12-18T16:30:00+00:00",
            },
        },
        "curves": [
            {
                "closeSession": "nyc_close",
                "curve": "future",
                "pointKey": "2021-01-01",
                "currency": "usd",
                "policy": "exact",
                "metrics": {"mark": "3.05"},
            },
            {
                "closeSession": "uk_close",
                "curve": "gbp_interest_rates",
                "pointKey": "2021-02-03",
                "currency": "gbp",
                "policy": "rate_curve_lattice30_to_even_18_v1",
                "metrics": {
                    "mark": "0.030",
                    "discountFactor": "0.996151533390074181",
                },
            },
        ],
        "positions": [
            {
                "closeSession": "nyc_close",
                "tradeId": "t-1",
                "bindingId": "b-1",
                "book": "Book A",
                "bookId": "book-a",
                "instrumentType": "future",
                "currency": "usd",
                "positionMetrics": {"quantity": "2", "lots": "2"},
                "valuationMetrics": {
                    "presentValue": None,
                    "executionPnl": "2.0",
                    "mark": "3.05",
                    "fixedPrice": None,
                    "executionPrice": "2.95",
                    "markMinusPrice": "0.1",
                },
            }
        ],
        "pnl": [
            {
                "pnlScope": "regional_currencies_book",
                "entryKind": "total",
                "book": "Synthetic regional currencies",
                "bookId": "book-reg",
                "tradeId": None,
                "bindingId": None,
                "instrumentType": None,
                "currency": "gbp",
                "metrics": {
                    "openingValue": "99.61",
                    "closingValue": "99.62",
                    "cash": "0",
                    "transfers": "0",
                    "economicPnl": "0.01",
                    "residual": "0.01",
                },
            }
        ],
        "risk": [
            {
                "entryKind": "position",
                "numericalPolicy": "exact_rational_portfolio_repricing_v1",
                "displayPolicy": "risk_decimal_display_v1",
                "factor": "daily_gas|2021-01-01",
                "book": "Book B",
                "bookId": "book-b",
                "tradeId": "t-2",
                "bindingId": "b-2",
                "instrumentType": "financial_swap",
                "measure": "swap_present_value",
                "currency": "usd",
                "metrics": {
                    "base": "100",
                    "up": "3110/31",
                    "down": "3090/31",
                    "upPnl": "10/31",
                    "downPnl": "-10/31",
                    "delta": "100/31",
                    "gamma": "0",
                },
                "displayMetrics": {
                    "base": "100",
                    "up": "100.322580645161",
                    "down": "99.677419354839",
                    "upPnl": "0.322580645161",
                    "downPnl": "-0.322580645161",
                    "delta": "3.225806451613",
                    "gamma": "0",
                },
            }
        ],
    }


class UpgradeReconcileTests(unittest.TestCase):
    def test_identical_rational_and_equivalent_decimal_values_pass(self) -> None:
        before = _base_snapshot()
        after = json.loads(json.dumps(before))
        after["positions"][0]["valuationMetrics"]["executionPnl"] = "2.0000"
        after["risk"][0]["metrics"]["delta"] = "200/62"
        report = rec.reconcile(
            before, after, intended_changes=[], migrations_applied=["0525_next.sql"]
        )
        self.assertTrue(report.ok)
        self.assertEqual(len(report.intended), 0)
        self.assertEqual(len(report.rounding), 0)
        self.assertEqual(len(report.unexplained), 0)
        self.assertGreater(report.total_compared, 20)

    def test_exact_calculations_reject_even_tiny_unexplained_drift(self) -> None:
        before = _base_snapshot()
        after = json.loads(json.dumps(before))
        after["positions"][0]["valuationMetrics"]["executionPnl"] = (
            "2.000000000000000001"
        )
        after["risk"][0]["metrics"]["base"] = "100.000000000001"
        after["pnl"][0]["metrics"]["economicPnl"] = "0.010000000000000001"
        report = rec.reconcile(
            before, after, intended_changes=[], migrations_applied=[]
        )
        self.assertFalse(report.ok)
        self.assertEqual(len(report.rounding), 0)
        self.assertEqual(len(report.unexplained), 3)

    def test_documented_rate_and_display_tolerances_sort_into_rounding(self) -> None:
        before = _base_snapshot()
        after = json.loads(json.dumps(before))
        # Within 1e-18 for rate_curve_lattice30_to_even_18_v1 discountFactor.
        after["curves"][1]["metrics"]["discountFactor"] = "0.996151533390074182"
        # Within 1e-12 for risk_decimal_display_v1 display string.
        after["risk"][0]["displayMetrics"]["delta"] = "3.225806451614"
        report = rec.reconcile(
            before, after, intended_changes=[], migrations_applied=[]
        )
        self.assertTrue(report.ok)
        self.assertEqual(len(report.rounding), 2)
        self.assertEqual(len(report.unexplained), 0)

        # Exceeding 1e-18 (2e-18) must be unexplained.
        after["curves"][1]["metrics"]["discountFactor"] = "0.996151533390074183"
        exceeded = rec.reconcile(
            before, after, intended_changes=[], migrations_applied=[]
        )
        self.assertFalse(exceeded.ok)
        self.assertEqual(len(exceeded.rounding), 1)
        self.assertEqual(len(exceeded.unexplained), 1)

    def test_intended_change_matches_decision_and_passes_without_hiding_others(
        self,
    ) -> None:
        before = _base_snapshot()
        after = json.loads(json.dumps(before))
        after["ref"] = "v0.2.0"
        after["positions"][0]["valuationMetrics"]["executionPnl"] = "2.5"
        declared = [
            rec.IntendedChange(
                id="d999-futures-pnl",
                decision="D999",
                release="0.2.0",
                category="valuation",
                metric="executionPnl",
                scope={"book": "Book A", "instrumentType": "future"},
                reason="Synthetic decision changing futures execution P&L.",
            )
        ]
        report = rec.reconcile(
            before, after, intended_changes=declared, migrations_applied=[]
        )
        self.assertTrue(report.ok)
        self.assertEqual(len(report.intended), 1)
        self.assertEqual(report.intended[0].decision, "D999")
        self.assertEqual(len(report.unexplained), 0)

        # Unrelated change on another metric must still fail as unexplained.
        after["positions"][0]["positionMetrics"]["quantity"] = "3"
        mixed = rec.reconcile(
            before, after, intended_changes=declared, migrations_applied=[]
        )
        self.assertFalse(mixed.ok)
        self.assertEqual(len(mixed.intended), 1)
        self.assertEqual(len(mixed.unexplained), 1)

    def test_missing_or_added_record_is_unexplained_unless_declared(self) -> None:
        before = _base_snapshot()
        after = json.loads(json.dumps(before))
        after["positions"] = []
        report = rec.reconcile(
            before, after, intended_changes=[], migrations_applied=[]
        )
        self.assertFalse(report.ok)
        metrics = {item.metric for item in report.unexplained}
        self.assertIn("record_presence", metrics)
        self.assertIn("category_coverage", metrics)

    def test_null_to_null_metrics_are_not_counted_while_null_transitions_fail(
        self,
    ) -> None:
        before = _base_snapshot()
        after = json.loads(json.dumps(before))
        report = rec.reconcile(
            before, after, intended_changes=[], migrations_applied=[]
        )
        # Fixture position has 5 valuation keys, 1 of which (presentValue) is None on both sides.
        self.assertEqual(report.counts_by_category["valuation"], 4)

        after["positions"][0]["valuationMetrics"]["presentValue"] = "1.0"
        appeared = rec.reconcile(
            before, after, intended_changes=[], migrations_applied=[]
        )
        self.assertFalse(appeared.ok)
        self.assertEqual(appeared.counts_by_category["valuation"], 5)
        self.assertEqual(len(appeared.unexplained), 1)
        self.assertEqual(appeared.unexplained[0].metric, "presentValue")

    def test_stale_release_intended_change_does_not_mask_later_regression(self) -> None:
        before = _base_snapshot()
        before["ref"] = "v0.1.0"
        after = json.loads(json.dumps(before))
        after["ref"] = "v0.2.0"
        after["positions"][0]["valuationMetrics"]["executionPnl"] = "2.5"
        stale = [
            rec.IntendedChange(
                id="d900-old-010-change",
                decision="D900",
                release="0.1.0",
                category="valuation",
                metric="executionPnl",
                scope={"book": "Book A", "instrumentType": "future"},
                reason="Already shipped in 0.1.0.",
            )
        ]
        report = rec.reconcile(
            before, after, intended_changes=stale, migrations_applied=[]
        )
        self.assertFalse(report.ok)
        self.assertEqual(len(report.intended), 0)
        self.assertEqual(len(report.unexplained), 1)

        # Future-release declaration (0.3.0) must not match v0.1.0 -> v0.2.0.
        future = [
            rec.IntendedChange(
                id="d902-future-030",
                decision="D902",
                release="0.3.0",
                category="valuation",
                metric="executionPnl",
                scope={"book": "Book A", "instrumentType": "future"},
                reason="Planned for 0.3.0, not 0.2.0.",
            )
        ]
        future_report = rec.reconcile(
            before, after, intended_changes=future, migrations_applied=[]
        )
        self.assertFalse(future_report.ok)
        self.assertEqual(len(future_report.intended), 0)

        # Unreleased declaration applies on HEAD or release candidate v0.2.0-rc.1.
        after["ref"] = "v0.2.0-rc.1"
        current = [
            rec.IntendedChange(
                id="d901-unreleased-change",
                decision="D901",
                release="unreleased",
                category="valuation",
                metric="executionPnl",
                scope={"book": "Book A", "instrumentType": "future"},
                reason="Planned for the next release after 0.1.0.",
            )
        ]
        ok_report = rec.reconcile(
            before, after, intended_changes=current, migrations_applied=[]
        )
        self.assertTrue(ok_report.ok)
        self.assertEqual(len(ok_report.intended), 1)

    def test_policy_switch_and_metadata_mutation_fail_without_self_granted_tolerance(
        self,
    ) -> None:
        before = json.loads(json.dumps(_base_snapshot()))
        after = json.loads(json.dumps(before))
        # Candidate tries to switch an exact curve policy to the rate-curve rounding policy
        # and introduce a 1e-18 drift on discountFactor; must fail as unexplained (not rounding!).
        before["curves"][0]["metrics"]["discountFactor"] = "0.990000000000000000"
        after["curves"][0]["policy"] = "rate_curve_lattice30_to_even_18_v1"
        after["curves"][0]["metrics"]["discountFactor"] = "0.990000000000000001"
        policy_report = rec.reconcile(
            before, after, intended_changes=[], migrations_applied=[]
        )
        self.assertFalse(policy_report.ok)
        self.assertEqual(len(policy_report.rounding), 0)
        unexplained_metrics = {item.metric for item in policy_report.unexplained}
        self.assertIn("policy", unexplained_metrics)
        self.assertIn("discountFactor", unexplained_metrics)

        # Mutating non-key economic metadata (currency or bookId) with identical numbers must fail.
        meta_after = json.loads(json.dumps(_base_snapshot()))
        meta_after["positions"][0]["currency"] = "gbp"
        meta_after["positions"][0]["bookId"] = "book-other"
        meta_report = rec.reconcile(
            _base_snapshot(), meta_after, intended_changes=[], migrations_applied=[]
        )
        self.assertFalse(meta_report.ok)
        meta_metrics = {item.metric for item in meta_report.unexplained}
        self.assertIn("currency", meta_metrics)
        self.assertIn("bookId", meta_metrics)

    def test_empty_category_fails_coverage_and_zero_division_does_not_crash(
        self,
    ) -> None:
        before = _base_snapshot()
        before["curves"] = []
        after = json.loads(json.dumps(before))
        empty_report = rec.reconcile(
            before, after, intended_changes=[], migrations_applied=[]
        )
        self.assertFalse(empty_report.ok)
        self.assertTrue(
            any(
                item.category == "curve" and item.metric == "category_coverage"
                for item in empty_report.unexplained
            )
        )

        # Malformed rational with zero denominator must not crash parse_exact_number.
        self.assertIsNone(rec.parse_exact_number("1/0"))

    def test_intended_changes_registry_validation(self) -> None:
        with tempfile.TemporaryDirectory(prefix="openetrm-intended-") as tmp:
            path = Path(tmp) / "intended.json"
            path.write_text(
                json.dumps(
                    {
                        "format": 1,
                        "changes": [
                            {
                                "id": "valid-1",
                                "decision": "D552",
                                "release": "0.2.0",
                                "category": "pnl",
                                "metric": "economicPnl",
                                "scope": {"currency": "gbp"},
                                "reason": "Explicit synthetic change.",
                            }
                        ],
                    }
                ),
                encoding="utf-8",
            )
            loaded = rec.load_intended_changes(path)
            self.assertEqual(len(loaded), 1)
            self.assertEqual(loaded[0].decision, "D552")

            # Reject wildcards, empty scope, placeholder/invalid decision IDs,
            # structural-only catch-all scopes, and wrong-category scope keys.
            bad_cases = [
                {"metric": "*"},
                {"scope": {}},
                {"decision": "no-decision"},
                {"decision": "DXXX"},
                {"decision": "DTBD"},
                {"scope": {"unknownKey": "x"}},
                {"scope": {"entryKind": "total"}},
                {"scope": {"pnlScope": "book_b_root_swaps_and_heat_rates"}},
                {"scope": {"curve": "base_forward"}},
                {"category": "all"},
            ]
            for patch in bad_cases:
                entry = {
                    "id": "bad-1",
                    "decision": "D552",
                    "release": "0.2.0",
                    "category": "pnl",
                    "metric": "economicPnl",
                    "scope": {"currency": "gbp"},
                    "reason": "Test.",
                    **patch,
                }
                path.write_text(
                    json.dumps({"format": 1, "changes": [entry]}), encoding="utf-8"
                )
                with self.subTest(patch=patch), self.assertRaises(ValueError):
                    rec.load_intended_changes(path)

    def test_repository_intended_changes_file_loads_cleanly(self) -> None:
        loaded = rec.load_intended_changes(ROOT / "docs/releases/intended-changes.json")
        self.assertIsInstance(loaded, list)

    def test_markdown_report_contains_three_lists_and_book_size(self) -> None:
        before = _base_snapshot()
        after = json.loads(json.dumps(before))
        report = rec.reconcile(
            before, after, intended_changes=[], migrations_applied=["0525_next.sql"]
        )
        markdown = rec.render_markdown_report(report)
        self.assertIn("Intended changes", markdown)
        self.assertIn("Rounding differences", markdown)
        self.assertIn("Unexplained differences", markdown)
        self.assertIn("35 trades", markdown)
        self.assertIn("19 distinct curves", markdown)
        self.assertIn("0525_next.sql", markdown)

    def test_previous_ref_resolution_prefers_semver_and_falls_back_pre_010(
        self,
    ) -> None:
        with tempfile.TemporaryDirectory(prefix="openetrm-refs-") as tmp:
            repo = Path(tmp) / "repo"
            repo.mkdir()
            for cmd in (
                ("init", "-b", "master"),
                ("config", "user.name", "Synthetic Maintainer"),
                ("config", "user.email", "maintainer@synthetic.invalid"),
                ("config", "commit.gpgsign", "false"),
            ):
                subprocess.check_call(
                    ["git", *cmd], cwd=repo, stdout=subprocess.DEVNULL
                )
            (repo / "db/migrations").mkdir(parents=True)
            (repo / "db/migrations/0001_a.sql").write_text("SELECT 1;\n")
            subprocess.check_call(
                ["git", "add", "-A"], cwd=repo, stdout=subprocess.DEVNULL
            )
            subprocess.check_call(
                ["git", "commit", "-m", "m1"], cwd=repo, stdout=subprocess.DEVNULL
            )
            c1 = subprocess.check_output(
                ["git", "rev-parse", "HEAD"], cwd=repo, text=True
            ).strip()
            subprocess.check_call(["git", "tag", "deploy-" + c1], cwd=repo)

            (repo / "db/migrations/0002_b.sql").write_text("SELECT 2;\n")
            subprocess.check_call(
                ["git", "add", "-A"], cwd=repo, stdout=subprocess.DEVNULL
            )
            subprocess.check_call(
                ["git", "commit", "-m", "m2"], cwd=repo, stdout=subprocess.DEVNULL
            )
            c2 = subprocess.check_output(
                ["git", "rev-parse", "HEAD"], cwd=repo, text=True
            ).strip()
            subprocess.check_call(["git", "tag", "deploy-" + c2], cwd=repo)

            # Before v0.1.0 exists, fallback picks deploy-<c1> (strictly fewer migrations).
            ref, kind = harness.resolve_previous_ref(repo, "HEAD")
            self.assertEqual(ref, "deploy-" + c1)
            self.assertEqual(kind, "pre-0.1.0-deploy-fallback")

            # Once v0.1.0 exists, it picks v0.1.0 and ignores v0.2.0-rc.1.
            subprocess.check_call(
                ["git", "tag", "-a", "v0.1.0", "-m", "Release 0.1.0", c1], cwd=repo
            )
            subprocess.check_call(
                ["git", "tag", "-a", "v0.2.0-rc.1", "-m", "RC 1", c2], cwd=repo
            )
            ref2, kind2 = harness.resolve_previous_ref(repo, "HEAD")
            self.assertEqual(ref2, "v0.1.0")
            self.assertEqual(kind2, "semver-release")

    def test_seeding_imports_the_previous_release_modules(self) -> None:
        with tempfile.TemporaryDirectory() as raw:
            previous = Path(raw)
            (previous / "tools").mkdir()
            for module in ("preview_fixture", "factor_history_fixture"):
                (previous / "tools" / f"{module}.py").write_text(
                    "raise SystemExit('previous ' + __name__)\n", encoding="utf-8"
                )
            for phase, first in (
                ("db", "factor_history_fixture"),
                ("trades", "preview_fixture"),
            ):
                command = [sys.executable, str(Path(harness.__file__).resolve())]
                command += ["--seed-phase", phase, "--prev-root", raw]
                command += ["--cluster-dir", raw, "--pg-port", "1", "--psql", "psql"]
                result = subprocess.run(
                    command,
                    cwd=previous,
                    capture_output=True,
                    text=True,
                    check=False,
                    timeout=60,
                )
                with self.subTest(phase=phase):
                    self.assertEqual(result.stderr.strip(), "previous " + first)

    def test_upgrade_workflow_runs_nightly_and_on_rc_never_on_prs(self) -> None:
        workflow = (
            ROOT / ".github" / "workflows" / "upgrade-reconciliation.yml"
        ).read_text(encoding="utf-8")
        self.assertIn("schedule:", workflow)
        self.assertIn("v*-rc.*", workflow)
        self.assertIn("workflow_dispatch:", workflow)
        self.assertNotIn("pull_request", workflow)
        self.assertIn("tools/check_upgrade_reconciliation.py", workflow)
        self.assertIn("GITHUB_STEP_SUMMARY", workflow)


if __name__ == "__main__":
    unittest.main()
