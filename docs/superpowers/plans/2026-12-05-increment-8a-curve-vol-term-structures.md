# Increment 8A Implementation Plan: Curve Volatility Term Structures & Shared Volatility Risk Layer

> Historical proposal: the immediate HRCO mark migration and route retirement below
> were superseded during integration. D537 now preserves the published pair-mark
> policy and routes and makes curve marks an explicit Risk selection. The new
> migration is 0489; these dated plans are not release qualification.

**Branch:** `vol-surface-curve-vol-term-structures`
**Decision:** D537
**Migration:** `db/migrations/0488_curve_volatility_term_structures.sql`
**Spec:** `docs/superpowers/specs/2026-12-05-increment-8-curve-vol-and-extrinsic-design.md`
**Stop Gate:** Complete and verify Slice 8A in full, then stop for review before starting 8B (extrinsic gas storage) or 8C (extrinsic thermal tolling).

---

## Task 1 — Domain Layer (`OpenEtrm.MarketData`) + TDD Checks

1. **Write failing behavior tests first** in `tests/OpenEtrm.MarketData.Checks/VolSurfaceCurveTermStructureChecks.cs` (wired into `Program.cs` under `--curve-vol-term-structures` and default run):
   - Whole-curve and per-month bucket (`BucketMonth`) parallel absolute & relative vegas on HRCO (`HeatRateCallMarks.CurveMarksLogReturn`), Gas Exercise (`RetainedGasInstrument`), and Gas Swing (`RetainedGasInstrument`) with exact unit reuse (unaffected months/instruments skipped) and exact rational additivity ($\sum_m \text{Vega}_m = \text{Vega}_{\text{curve}}$).
   - Shared-scenario exact net portfolio vega combining a listed futures option and an ATM ($k = 0$) surface-bound HRCO / Gas Exercise / Gas Swing under whole-surface, per-slice, relative, and quadratic model-parameter `a` shocks—plus exact zero sensitivity of ATM-bound structured trades to `b` and `c`.
   - Mixed book under `sticky_moneyness_model_v1`: surface-bound listed option + direct curve-vol HRCO/Gas Swing + ATM surface-bound HRCO evaluates cleanly without `vol_dynamics_policy`, while an unbound `option_implied_volatility_held_v1` listed option (`SourceKind == null`, `Transport == null`) still refuses with `vol_dynamics_policy`.
   - Strict refusals: unheld `(SurfaceId, BucketMonth)` -> `risk_dependency`, unfitted ATM slice -> `vol_surface_atm_unfitted`, missing ATM slice -> `vol_surface_slice_missing`, non-positive ATM vol -> `vol_surface_atm_nonpositive`, `BucketMonth` combined with `Slice` or `ModelParameter` -> `scenario_volatility` / `risk_bump`.
   - `ConnectedScenario.Id` continuity: existing pre-0488 listed-option scenarios and direct volatility-input scenarios keep byte-identical hashes.
   - Joint finite-difference **Vanna** (price × vol mixed derivative) and **Volga** (vol diagonal second derivative) with half/nominal/double convergence on both listed surfaces and curve-vol term structures.
2. **Implement smallest clean domain changes:**
   - `src/OpenEtrm.MarketData/Trading/VolatilityInput.cs` (`BucketMonth`, `SourceKind` constants + validation).
   - `src/OpenEtrm.MarketData/Options/VolSurfaceTransport.cs` (`SurfaceCoordinateKind`, `AtmForward` handling in `RequireModelParameter`, `ModelParameterDelta`, `RequireStickyMoneyness`, `SmileSlide`, `TransportVolatility`).
   - `src/OpenEtrm.MarketData/Options/CurveVolatilityTermStructures.cs` (`CurveVolShockOwner`, `TargetId`, `AtmVolatilityInputId`, `ResolveAtmVolatility`, source-mode & rule constants).
   - `src/OpenEtrm.MarketData/Calculation/ConnectedScenarios.cs` (`VolatilityShift.BucketMonth`, digest continuity, bucket matching, per-source `sticky_moneyness_model_v1` scoping).
   - `src/OpenEtrm.MarketData/Trading/PreparedValuationEnvironment.cs` & `src/OpenEtrm.MarketData/Calculation/ConnectedValuation.cs` (`ShiftedVolatilityBuckets` validation).
   - `src/OpenEtrm.MarketData/Risk/ConnectedPortfolioRisk.cs` (`ConnectedVolatilityBump.BucketMonth`, validation, shift construction).
   - `src/OpenEtrm.MarketData/Risk/SensitivityInputs.cs` (`ParallelVolatilitySensitivityInput.BucketMonth`).
   - `src/OpenEtrm.MarketData/Power/Structured/HeatRateCallOption.cs` (`HeatRateCallMarks.CurveMarksLogReturn`).
3. **Verify:** Run `--curve-vol-term-structures`, `--vol-surface-model-slice-vegas`, `--vol-surface-sticky-moneyness`, `--spread-options`, `--gas-exercise`, `--gas-swing`, and default `OpenEtrm.MarketData.Checks`.

---

## Task 2 — Database Migration (`0488_curve_volatility_term_structures.sql`) + PG19 SQL Checks

1. **Extract exact pre-0488 function hashes/attributes/ACLs/proconfig** on PostgreSQL 19 for:
   - `risk.axis_commands_pre_economic_lifecycle(jsonb)`
   - `risk.retain_vol_surfaces()`
   - `risk.read_job_vol_surfaces(uuid,uuid)`
2. **Write `db/migrations/0488_curve_volatility_term_structures.sql`:**
   - Exact upgrade guard block verifying all 3 replaced functions.
   - `market_data.curve_vol_shock_defaults` + `market_data.curve_vol_shock_default_commands` + RLS + immutability triggers + `security.*` RPCs (`ReadMarketData` / `SealMarketDefinitions`, zero `ReadTrades`, D238 replay/idempotency/conflict, D375 commit-certified visibility).
   - `market_data.curve_vol_surface_bindings` + `market_data.curve_vol_surface_binding_commands` + RLS + immutability triggers + `security.*` RPCs (`direct_curve_marks_v1` vs `listed_surface_atm_v1`, outright unit-multiplier curve & currency parity checks).
   - `risk.job_curve_vol_bindings` + `risk.read_job_curve_vol_bindings(uuid,uuid)`.
   - Updated `risk.axis_commands_pre_economic_lifecycle(jsonb)`, `risk.retain_vol_surfaces()`, `risk.read_job_vol_surfaces(uuid,uuid)`.
3. **Write PG19 SQL check suite** `tools/check_curve_vol_term_structures.py` (wired into `tools/check_all.py` and `tests/test_check_all.py`):
   - Authority boundaries (`ReadMarketData` without `ReadTrades`, `SealMarketDefinitions` required to write, agents/workers denied, direct table reads denied).
   - D238 idempotency, conflict `409`, staleness, temporal effective-at monotonicity, D375 knowledge cutoff isolation for both `curve_vol_shock_defaults` and `curve_vol_surface_bindings`.
   - `risk.submit_portfolio` + worker replay pinning for `curve_vol` shocks, `listed_surface_atm_v1` bindings with zero held listed options, joint `volatilityBump` axes & `surfaceVolatility` scenarios, and all refusal paths.
4. **Verify:** Run `check_curve_vol_term_structures.py`, `check_vol_surface_model_slice_vegas.py`, `check_vol_surface_bindings.py`, `check_vol_surface_shocks.py`, `check_vol_surface_sticky_moneyness.py`, `check_curve_marks.py`, `check_spread_mark_storage.py`, `check_heat_rate_call_storage.py`, and `unittest tests/test_check_all.py`.

---

## Task 3 — API, Shared Volatility Layer, HRCO Migration & Risk Worker (`OpenEtrm.Api`) + Checks

1. **Governance Stores & Routes:**
   - `src/OpenEtrm.Api/CurveVolShockDefaultStore.cs` (`/api/curve-vol-shock-defaults/*`).
   - `src/OpenEtrm.Api/CurveVolSurfaceBindingStore.cs` (`/api/curve-vol-surface-bindings/*`).
   - Wire routes and error refusal mappings in `src/OpenEtrm.Api/Program.cs` and `src/OpenEtrm.Api/RiskJobs.cs`.
2. **Shared `PortfolioVolatilityMarket` & HRCO Migration:**
   - `src/OpenEtrm.Api/PortfolioVolatilityMarket.cs`: shared resolution of curve-to-surface ATM ($k = 0$) bindings + direct `trading.volatility_marks` + `trading.correlation_marks`, with delivery-month-to-underlying-series matching and strict refusal on missing/ambiguous/unfitted slices.
   - Migrate `HeatRateCallPortfolio.cs` off `trading.spread_marks` onto `PortfolioVolatilityMarket` (`HeatRateCallMarks.CurveMarksLogReturn`).
   - Update `CurveMarkStore.cs`, `GasPortfolio.cs`, and `GasCompositionStore.cs` to resolve through `PortfolioVolatilityMarket`.
   - Lift `VolSurfaceBindings`, `BoundVolSurfaces`, and `CurveVolSurfaceBindings` out of `FuturesOptionMarkets` into `PortfolioValuation.Prepared` (and verify `TradingPnlReport.cs` compatibility).
   - Admit `HeatRateCallStore.Convention` alongside `PhysicalGasStore.Convention` on `/volatility-marks/record`, `/correlation-marks/record`, and `/curve-marks/read`; retire `/spread-marks/record` and `/spread-marks/read`.
3. **Portfolio Risk, Joint Risk & Worker Replay:**
   - Extend `VolSurfaceShockTargetRequest`, `PortfolioVolSurfaceTarget`, `PortfolioVolSurfaceBump`, `PortfolioVolSurfaceShift`, `PortfolioRiskPreview.cs`, `PortfolioRiskPreview.PriceSteps.cs`, `PortfolioRiskPreview.Joint.cs`, `PortfolioJointRisk.cs`, `PortfolioJointCalculation.cs`, `RiskJobs.cs`, and `RiskWorker.cs`.
4. **Tests:**
   - Add `tests/OpenEtrm.Api.Checks/CurveVolTermStructureApiChecks.cs` (wired into `tests/OpenEtrm.Api.Checks/Program.cs`).
   - Update `tools/check_heat_rate_call_http.py` to publish unified curve marks and verify HRCO curve-vol risk.
   - Add live HTTP + `--risk-worker once` check `tools/check_curve_vol_term_structures_api.py` (wired into `tools/check_vol_surface_valuation_api.py` or `tools/run_preview.py`).

---

## Task 4 — Presentation-Only Workbench UI (`web/`) + Tests

1. **Surface definitions (`web/src/vol-surface-definitions.ts`, `web/src/vol-surface-definitions-model.ts`):**
   - Add shared `renderDataGrid` sections for **Curve volatility defaults** and **Curve-to-surface ATM bindings** with plain domain labels, `zonedField` effective instants, revision histories, and audit disclosures.
2. **Markets → Volatility & correlation (`web/src/curve-mark-view.ts`, `web/src/curve-mark-inspector.ts`):**
   - Surface active curve volatility source (direct vs listed ATM surface + product) and active shock default in the inspector without altering mark publication contracts.
3. **Risk setup, Risk report & Joint Risk (`web/src/risk-scenarios.ts`, `web/src/risk-view.ts`, `web/src/risk-report.ts`, `web/src/risk-results.ts`, `web/src/risk-results-view.ts`, `web/src/joint-risk.ts`, `web/src/joint-risk-editor.ts`, `web/src/joint-risk-results-view.ts`, `web/src/display-labels.ts`):**
   - Support curve-vol term-structure targets (whole curve & monthly bucket, "Use active default") in Risk setup and monthly vega ladders in Risk report.
   - Expose volatility axes in Joint Risk derivatives editor (Vanna, Volga, Vega, Cross-volga) and render clean domain labels & units.
4. **Tests:** Add/update `web/tests/*.test.mjs` covering models, validation, conflict guards, joint vol axes, and rendering; run `npm --prefix web test`.

---

## Task 5 — Independent Adversarial Review, Python Lint/Type & Docs Reconciliation

1. Run independent adversarial review via `research` subagent covering authorization, temporal D375/D238 behavior, worker fencing, scenario `Id` continuity, numerical accuracy, and GUI presentation rules; fix every finding with regression tests.
2. Run `uv run --locked ruff check`, `uv run --locked ruff format --range`, and `uv run --locked ty check` on every added/modified Python file.
3. Update `docs/decisions.md` (`D537`), `docs/vol-surfaces.md`, `docs/curve-marks-editor.md`, `docs/heat-rate-call-option.md`, `docs/risk-engine.md`, `docs/joint-scenario-risk.md`, `docs/valuation-context-layers.md`, `docs/architecture.md`, `docs/plan.md`, `docs/verification.md`, and `README.md` (including reconciling Increment 5 `D528` merged status).
4. Re-run all verification suites, inspect full `git diff`, and **STOP for user review before pushing or starting 8B/8C**.
