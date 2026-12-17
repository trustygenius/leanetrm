# Increment 8 Design: Curve Volatility Term Structures & Shared Volatility Risk Layer (8A), plus Extrinsic Gas Storage (8B) and Thermal Tolling (8C) Roadmap

> Historical proposal: the immediate HRCO mark migration and route retirement below
> were superseded during integration. D537 now preserves the published pair-mark
> policy and routes and makes curve marks an explicit Risk selection. The new
> migration is 0489; these dated plans are not release qualification.
> D551 subsequently assigns shock-default edits to `WriteMarketDefinitions`;
> binding certification retains `SealMarketDefinitions`. See the current
> [risk settings contract](../../curve-risk-settings.md).

**Status:** Slice 8A (D537), Slice 8B (D576, PR #564), Slice 8C (D577, PR #572) and Slice 8D (D579, PR #573) are merged on `master` (deployment qualification remains separate).
**Date:** 2026-12-05
**Parent architecture:** D512 (`docs/superpowers/specs/2026-12-01-vol-surface-market-objects-design.md`), D513 (`0465`), D514 (`0466`), D518 (`0470`), D522 (`0473`), D528 (`0479`).

---

## 1. Motivation & Delivery Staging

Through Increment 5 (`D528`), listed futures options value and shock against fitted, versioned, bound volatility surfaces with per-slice and model-parameter (`a`, `b`, `c`) sensitivities and sticky-moneyness transport. Meanwhile, structured instruments (heat-rate call options, gas exercise rights, gas swing contracts, and future extrinsic gas storage and thermal generation tolling) rely on monthly curve volatilities and correlations with two architectural gaps:

1. **Fragmented mark storage and risk plumbing:** Heat-rate call options (`HeatRateCallPortfolio`) read isolated `trading.spread_marks` (`spread_marks_log_return_held_v1`), whereas gas exercise and gas swing (`CurveMarkStore`) read unified `trading.volatility_marks` + `trading.correlation_marks` (`curve_marks_log_return_held_v1`, editable in **Markets → Volatility & correlation**). Neither produces first-class curve volatility term-structure risk targets, dated curve-vol shock defaults, monthly bucket vega ladders, or shared-scenario net vega against listed-option surfaces.
2. **Unexposed cross-derivative volatility axes:** `RiskEngine.CalculateFiniteDifferences` already supports arbitrary `SensitivityInput` axes (including `ParallelVolatilitySensitivityInput` and `ModelParameterVolatilitySensitivityInput`), but `PortfolioJointRisk` / `PortfolioJointCalculation` / `risk.axis_commands_pre_economic_lifecycle` and the Joint Risk UI only expose curve-price axes—blocking portfolio Vanna ($\partial^2 V / \partial F \partial \sigma$) and Volga ($\partial^2 V / \partial \sigma^2$).

To keep each delivery reviewable and verifiable, Increment 8 is staged into three slices:

- **Slice 8A (this branch):** Curve volatility term structures, dated curve-vol shock defaults, explicit opt-in ATM ($k = 0$) curve-to-listed-surface bindings, immediate migration of HRCOs onto unified curve marks, lifted portfolio-wide surface pinning and worker replay, joint Vanna/Volga and named surface/curve-vol scenarios, and presentation-only workbench UI. **Execution stops after 8A for review before starting 8B/8C.**
- **Slice 8B (roadmap, deferred):** Extrinsic gas storage valuation offering three explicit versioned stochastic models selectable per valuation policy/contract.
- **Slice 8C (roadmap, deferred):** Extrinsic thermal generation tolling offering three explicit versioned stochastic commitment models selectable per valuation policy/contract.

---

## 2. Slice 8A Design: Curve Volatility Term Structures & Shared Volatility Risk Layer

### 2.1 Non-Negotiable Principles

- **Principle 1 (`PricingInputs.Volatility` boundary):** `HeatRateCallSide`, `RetainedExerciseValuation`, `RetainedSwingQuantityValuation`, and `FuturesOptionInstrument` remain completely unaware of whether a volatility came from `trading.volatility_marks` or from an ATM ($k = 0$) listed-option surface. Pricers read only `PricingInputs.Volatility(Guid)` / `SideValuationContext.ExerciseVolatility`; `ConnectedScenario.ApplyVolatility` applies shocks generically and `BookValuation.PV` skips unaffected unit calculations automatically.
- **Zero silent defaults or fallbacks:**
  - Unbound curves read direct `trading.volatility_marks` (`direct_curve_marks_v1`); no listed-option surface is ever inferred from a curve code or commodity name.
  - A curve with an active certified `listed_surface_atm_v1` binding resolves monthly ATM ($k = 0$) volatility exclusively from its bound listed-option product's certified `vol_surface_bindings` and fresh fitted `trading.vol_surface_revisions`. Missing product binding (`vol_surface_binding_missing`), missing/stale fitted surface (`vol_surface_missing` / `vol_surface_stale`), missing or ambiguous delivery-month expiry slice (`vol_surface_slice_missing` / `vol_surface_slice_ambiguous`), unfitted gap slice (`vol_surface_atm_unfitted`), or non-positive ATM volatility (`vol_surface_atm_nonpositive`) refuse explicitly—never falling back to `trading.volatility_marks` or a neighboring expiry.
  - Curves without a recorded dated `curve_vol_shock_defaults` revision have no active shock default; Risk requires an explicit shock basis and size.
- **Scenario identity and pre-0488 continuity:** All new optional fields (`BucketMonth`, `SourceKind`, `Kind`, `Curve`, `VolatilityBump`, `SurfaceVolatility`) serialize with `WhenWritingNull` / `WhenWritingDefault` and are omitted from `ConnectedScenario.Id` digests when absent, preserving byte-identical hashes and payloads for all pre-0488 scenarios and risk jobs.
- **D238 & D375 governance:** Every new write path (`curve_vol_shock_defaults`, `curve_vol_surface_bindings`) enforces D238 request-id replay, same-fact idempotency, conflict `409`, immutable tables with `FORCE ROW LEVEL SECURITY` and `guard_knowledge_receipt()`, D375 commit-certified visibility via `trading.publications` / `trading.knowledge_receipts` (zero new `xid8` columns), and `ReadMarketData` / `SealMarketDefinitions` authority without requiring `ReadTrades`.

### 2.2 Domain Layer (`OpenEtrm.MarketData`)

1. **`VolatilityInput` (`Trading/VolatilityInput.cs`):**
   - Optional `DateOnly? BucketMonth` (`Day == 1`, `1901-01-01 <= month < 2200-01-01`; omitted from JSON when null).
   - Optional `string? SourceKind` (omitted from JSON when null):
     - `null`: legacy / listed-option series (preserves exact existing `vol_dynamics_policy` enforcement when `Transport == null`).
     - `"curve_term_structure_v1"` (`VolatilityInput.CurveTermStructureSource`): direct monthly curve mark from `trading.volatility_marks`, with `SurfaceId = CurveVolatilityTermStructures.TargetId(curve)` and `BucketMonth = month`.
     - `"surface_atm_forward_v1"` (`VolatilityInput.SurfaceAtmForwardSource`): explicit ATM ($k = 0$) coordinate from a fitted listed-option surface, with `SurfaceId = boundSurface.Source.SurfaceRevisionId`, `BucketMonth = month`, and `Transport` carrying `CoordinateKind = SurfaceCoordinateKind.AtmForward` and `Slice = sliceKey`.
2. **`SurfaceCoordinateKind` & `VolSurfaceTransport` (`Options/VolSurfaceTransport.cs`):**
   - `SurfaceCoordinateKind { ListedAnchor = 0, AtmForward = 1 }` on `SurfaceSliceTransport` (defaults to `ListedAnchor`).
   - For `AtmForward`:
     - `RequireModelParameter` requires a fitted slice (`ExpiryStatus == "fitted"` and `Parameters != null`) without requiring a single option strike/base futures.
     - `ModelParameterDelta` evaluates $\hat\sigma(0; p') - \hat\sigma(0; p)$ at exact $k = 0$: for `smile_quadratic_log_moneyness_v1`, level `a` produces exact $\Delta a$, while slope `b` and curvature `c` produce exact `0`.
     - `RequireStickyMoneyness` validates fitted slice, explicit wing rule (`model_continuation_v1` or `refuse`), and under `refuse` verifies $0 \in [k_{\min}, k_{\max}]$; `SmileSlide` returns exact `0` ($k' = k_0 = 0$).
3. **`CurveVolatilityTermStructures` (`Options/CurveVolatilityTermStructures.cs`):**
   - `CurveVolShockOwner(Guid CatalogId, Guid DefinitionRevisionId, string CurveCode)`
   - `TargetId(CurveKey)` / `TargetId(Guid catalogId, Guid definitionRevisionId, string curveCode)`: deterministic `ContractIdentity.FromCanonical("curve_vol_term_structure_v1:...")`.
   - `AtmVolatilityInputId(Guid curveBindingId, Guid surfaceRevisionId, SurfaceSliceKey slice, CurveKey curve, DateOnly month)`: deterministic `OperationIdentity.For("curve_vol_surface_atm_v1", ...)`, guaranteeing every HRCO, gas exercise, and gas swing on that curve+month shares one `VolatilityInput.Id`.
   - `ResolveAtmVolatility(BoundVolSurface surface, SurfaceSliceKey slice)`: validates exact slice existence, fitted status, positive $\hat\sigma(0) = \text{model.Evaluate}(p, 0)$, computes fitted `[kMin, kMax]` from solved series on that expiry, and returns `(string Value, SurfaceSliceTransport Transport)`.
4. **Bucket-Scoped Shifts & Per-Source Dynamics (`Calculation/ConnectedScenarios.cs`, `Trading/PreparedValuationEnvironment.cs`, `Calculation/ConnectedValuation.cs`, `Risk/ConnectedPortfolioRisk.cs`, `Risk/SensitivityInputs.cs`):**
   - Optional `DateOnly? BucketMonth` on `VolatilityShift`, `ConnectedVolatilityBump`, and `ParallelVolatilitySensitivityInput`.
   - Validation: `BucketMonth` requires `ParallelSurface == true`, `Day == 1`, and is mutually exclusive with `Slice` and `ModelParameter`.
   - Matching in `ConnectedScenario.ApplyVolatility`:
     - When `shift.ParallelSurface == true`: matches `input.SurfaceId == shift.InputId` AND `(shift.Slice == null || input.Transport?.Slice == shift.Slice)` AND `(shift.BucketMonth == null || input.BucketMonth == shift.BucketMonth)`.
   - Per-source dynamics in `ConnectedScenario.ApplyVolatility`:
     - Under `sticky_moneyness_model_v1`:
       - `SourceKind == CurveTermStructureSource`: bypasses smile transport cleanly (mixed books holding sticky-moneyness listed options alongside direct curve-vol HRCO/gas swing evaluate without `vol_dynamics_policy`).
       - `Transport?.CoordinateKind == AtmForward`: runs `VolSurfaceTransport.RequireStickyMoneyness(input.Transport)` (enforcing wing rule & fitted slice) and keeps `value = input.Ratio` (exact zero smile slide at $k = 0$).
       - Legacy/listed option (`SourceKind == null`): unchanged (`Transport == null` still refuses with `vol_dynamics_policy`).
   - `PreparedValuationEnvironment.ShiftedVolatilityBuckets`: validates every shifted `(SurfaceId, BucketMonth)` exists in the declared volatility closure (`risk_dependency` refusal for unheld curve-months).
5. **HRCO Unified Marks Convention (`Power/Structured/HeatRateCallOption.cs`):**
   - `HeatRateCallMarks.CurveMarksLogReturn = ExerciseMarks.HeldLogReturn` (`"curve_marks_log_return_held_v1"`).
   - `HeatRateCallMarks.Require` accepts both `HeldLogReturn` (legacy domain tests) and `CurveMarksLogReturn` (unified curve marks).

### 2.3 Database Migration (`db/migrations/0488_curve_volatility_term_structures.sql`)

Guards exact pre-0488 `pg_get_functiondef` SHA-256 digests, owners, attributes, ACLs, and `proconfig` for every replaced function (`risk.axis_commands_pre_economic_lifecycle(jsonb)`, `risk.retain_vol_surfaces()`, `risk.read_job_vol_surfaces(uuid,uuid)`). Adds zero `xid8` columns and fabricates zero defaults or bindings.

1. **`market_data.curve_vol_shock_defaults` & `market_data.curve_vol_shock_default_commands`:**
   - Keyed by `(catalog_id, definition_revision_id, curve_code)` FK `market_data.curves(catalog_id, revision_id, code)`.
   - Outright unit-multiplier curve validation (`q.kind = 'outright' AND q.multiplier = 1`), `basis IN ('absolute','relative')`, half-divisible positive `amount` (`< 1` absolute, `< 0.5` relative), dated monotone `effective_at`, `publication_order` FK `trading.publications`.
   - RPCs: `security.curve_vol_shock_default_{authority,status}`, `security.require_curve_vol_shock_default_commit`, `security.read_curve_vol_shock_defaults`, `security.curve_vol_shock_default_history`, `security.record_curve_vol_shock_default`.
2. **`market_data.curve_vol_surface_bindings` & `market_data.curve_vol_surface_binding_commands`:**
   - Keyed by `(catalog_id, definition_revision_id, curve_code)` FK `market_data.curves`.
   - `source_mode IN ('direct_curve_marks_v1', 'listed_surface_atm_v1')`.
   - When `listed_surface_atm_v1`: requires exact `(reference_catalog_id, reference_revision_id, product_code)` FK `ref_data.futures_option_products` matching the curve's reference revision and underlying futures quote currency, plus `coordinate_rule = 'atm_forward_k0_v1'` and `slice_matching_rule = 'exact_delivery_month_v1'`.
   - When `direct_curve_marks_v1`: product and rule columns are NULL (explicit unbinding back to direct `trading.volatility_marks`).
   - RPCs: `security.curve_vol_surface_binding_{authority,status}`, `security.require_curve_vol_surface_binding_commit`, `security.read_curve_vol_surface_bindings`, `security.curve_vol_surface_binding_history`, `security.record_curve_vol_surface_binding`.
3. **Retained Risk Job Pinning & Admission (`risk.job_curve_vol_bindings`, `risk.read_job_curve_vol_bindings`, `risk.axis_commands_pre_economic_lifecycle`, `risk.retain_vol_surfaces`, `risk.read_job_vol_surfaces`):**
   - `risk.job_curve_vol_bindings` pins active certified curve bindings (`definition_revision_id, curve_code, curve_binding_id, curve_binding_revision, source_mode, reference_catalog_id, reference_revision_id, product_code`) immutably at job submission; `risk.read_job_curve_vol_bindings(job_id, token)` serves attempt-fenced worker replay.
   - `risk.axis_commands_pre_economic_lifecycle`:
     - Admits `target: { kind: "curve_vol", definitionRevisionId, curve, bucketMonth? }` on `volatilityBumps` and `volatilityStress` (`absolute`/`relative` only; refuses `model_parameter`), while preserving listed-surface targets verbatim.
     - Admits `joint.derivatives.axes[].volatilityBump` (mutually exclusive with `bump`, enforcing exact half/nominal/double bounds) and `joint.scenarios.scenarios[].surfaceVolatility` (up to `MaxShifts` combined per scenario).
   - `risk.retain_vol_surfaces()` and `risk.read_job_vol_surfaces(uuid,uuid)`:
     - Admit curve-vol shocks regardless of `futuresOptions.scenarioPolicy`.
     - Admit listed-surface pins sourced from either `futuresOptions.scenarioPolicy = 'vol_surface_bound_v1'` OR pinned `listed_surface_atm_v1` rows in `risk.job_curve_vol_bindings` (even when zero listed options are held).
     - Preserve `vol_surface_shock_policy` when a listed-surface shock targets a product with held listed options under `option_implied_volatility_held_v1` (or with no pinned surface).
     - Admit per-slice shocks on slices active via either `optionCalibrations` or fitted expiries pinned by `listed_surface_atm_v1` curve bindings, and enforce model-parameter/collinearity/freshness checks across both sensitivity and joint volatility requests.

### 2.4 API, Shared Volatility Layer & HRCO Migration (`OpenEtrm.Api`)

1. **Governance Stores & Endpoints:**
   - `CurveVolShockDefaultStore`: `POST /api/curve-vol-shock-defaults/{setup,read,history,record,status}` (`ReadMarketData` / `SealMarketDefinitions`, zero `ReadTrades`).
   - `CurveVolSurfaceBindingStore`: `POST /api/curve-vol-surface-bindings/{setup,read,history,record,status}` (`ReadMarketData` / `SealMarketDefinitions`, zero `ReadTrades`).
2. **Shared `PortfolioVolatilityMarket` Resolver:**
   - Single authorized resolver shared by `HeatRateCallPortfolio`, `GasPortfolio`, `CurveMarkStore`, and `GasCompositionStore`:
     - Reads active curve-to-surface bindings (`security.read_curve_vol_surface_bindings` interactively, or worker-fenced `workerCurveVolBindings` in `RiskWorker`).
     - For `listed_surface_atm_v1` curves: resolves the product's bound fitted surface via `VolSurfaceBindingStore.ResolveBoundSurface` (or worker-fenced `workerVolSurfaces`), matches each requested delivery month `M` uniquely against `ref_data.futures_series` (`delivery_from == M && delivery_to == M.AddMonths(1)`) on the product's `underlying_product_code`, calls `CurveVolatilityTermStructures.ResolveAtmVolatility`, and emits `VolatilityInput` with `SurfaceId = surfaceRevisionId`, `BucketMonth = M`, `SourceKind = SurfaceAtmForwardSource`, `Transport = atmTransport`.
     - For direct / unbound curves: reads `security.read_curve_marks` and emits `VolatilityInput` with `SurfaceId = CurveVolatilityTermStructures.TargetId(curve)`, `BucketMonth = M`, `SourceKind = CurveTermStructureSource`.
   - **Lifted Surface Pinning in `PortfolioValuation.Prepared`:**
     - `VolSurfaceBindings` and `BoundVolSurfaces` merge pins from BOTH `FuturesOptionMarkets` and structured `listed_surface_atm_v1` curve bindings (deduplicated by `(DefinitionRevisionId, Product)` with conflict check).
     - `CurveVolSurfaceBindings` carries all pinned curve bindings for `RiskJobs.Submit` and `RiskWorker` replay verification.
3. **HRCO Migration Off `trading.spread_marks`:**
   - `HeatRateCallPortfolio` reads power volatility, fuel volatility, and power-fuel correlation through `PortfolioVolatilityMarket` (`trading.volatility_marks` + `trading.correlation_marks` + optional certified `listed_surface_atm_v1` binding) under `HeatRateCallMarks.CurveMarksLogReturn`.
   - `/volatility-marks/record`, `/correlation-marks/record`, and `/curve-marks/read` admit both `PhysicalGasStore.Convention` and `HeatRateCallStore.Convention`.
   - Retires `/spread-marks/record` and `/spread-marks/read` HTTP routes while retaining migration `0368`'s immutable PostgreSQL tables/functions and storage checks.
4. **Portfolio Risk Catalog, Sensitivity & Joint Risk (`PortfolioRiskPreview`, `PortfolioJointRisk`, `PortfolioJointCalculation`, `RiskJobs`, `RiskWorker`):**
   - `POST /api/portfolio/risk/catalog` exposes:
     - `volSurfaceTargets`: all active bound listed surfaces (whether from listed options or ATM-bound curves, listing `boundCurves` and active slices),
     - `curveVolTargets`: all active direct curve volatility term structures with `buckets` (`yyyy-MM`), active `shockDefault`, and `target` (`{ kind: "curve_vol", definitionRevisionId, curve }`),
     - `joint.volatilityBumpConventions` and `joint.volatilityStressConventions`.
   - `POST /api/portfolio/risk` and queued jobs support whole-curve and monthly-bucket `curve_vol` bumps/stresses alongside listed-surface whole/slice/model-parameter bumps/stresses, joint `derivatives.axes[].volatilityBump` (producing Vega, Volga, Vanna, Cross-Volga with half/nominal/double stability checks), and named joint `scenarios[].surfaceVolatility` shifts.

### 2.5 Presentation-Only Workbench UI (`web/`)

- **Reference Data → Curves → Surface definitions (`vol-surface-definitions.ts`):**
  - Adds shared `renderDataGrid` sections for **Curve volatility shock defaults** and **Curve-to-surface ATM bindings**, with human-friendly curve/product/mode labels, DST-safe `zonedField` effective instants, revision history tables, zero silent defaults, and collapsible Audit & technical details for raw UUIDs.
- **Markets → Volatility & correlation (`curve-mark-view.ts`):**
  - Displays each curve's active volatility source (`Direct curve marks` vs `Listed surface ATM (k = 0)` + bound option product name) and active shock default badge/summary in the workspace inspector.
- **Risk setup & report (`risk-scenarios.ts`, `risk-view.ts`, `risk-report.ts`, `risk-results.ts`, `risk-results-view.ts`, `joint-risk.ts`, `joint-risk-editor.ts`, `joint-risk-results-view.ts`):**
  - Supports both listed volatility surfaces and curve volatility term structures (whole curve or monthly bucket, absolute/relative, "Use active default") in Risk setup, and renders monthly bucket vega ladders in Risk report.
  - Extends Joint Risk derivatives editor to add volatility axes alongside curve price axes so users can request **Vanna** and **Volga** explicitly with tolerances, and renders native units and plain-language labels (`Vanna`, `Volga`, `Vega`, `Cross-volga`) in Joint Risk results.

---

## 3. Roadmap for Slices 8B & 8C (Proposed — Deferred Pending 8A Review)

Per owner direction, when Slices 8B and 8C are implemented after Slice 8A is reviewed, each contract/valuation policy will expose **all three explicit versioned stochastic models** (zero silent model selection; users choose the exact model version explicitly):

### 3.1 Slice 8B: Extrinsic Gas Storage Valuation (Three Explicit Versioned Models)

Consumes Slice 8A's curve volatility term structures (and optional ATM $k = 0$ listed-surface bindings) plus `trading.correlation_marks` / explicit inter-month correlation policies over existing `GasStorageInstrument` / `GasStorageEntitlement` ratchets, injection/withdrawal fuel, variable fees, and terminal inventory bounds:

1. **1-Factor Mean-Reverting Trinomial Lattice DP (`gas_storage_1f_trinomial_dp_v1`):** Clewlow–Strickland / Hull–White single-factor spot/prompt lattice calibrated to the forward curve, explicit mean-reversion rate $\alpha \ge 0$, exact `GasStorageEntitlement` inventory/ratchet/fuel/terminal state transitions, exact deterministic `LatticeDecimal` PV and smooth finite-difference Greeks.
2. **2-Factor Schwartz–Smith / Multi-Factor LSMC (`gas_storage_2f_lsmc_v1`):** Seeded deterministic Monte Carlo with explicit short/long-factor volatilities, mean reversion, inter-month correlation, path count, and regression basis functions over inventory states.
3. **Rolling Intrinsic + Calendar Spread Option Basket (`gas_storage_rolling_intrinsic_cso_v1`):** Deterministic intrinsic optimization augmented with an explicit basket of calendar spread options priced via Kirk/Bachelier using explicit curve volatilities and inter-month correlation matrix.

### 3.2 Slice 8C: Extrinsic Thermal Generation Tolling (Three Explicit Versioned Models)

Consumes Slice 8A's power and fuel curve volatility term structures (or ATM $k = 0$ bound surfaces) and `trading.correlation_marks` over thermal unit commitment constraints (start cost, startup/no-load fuel, min up/down times, ramp/capacity bounds, max starts):

1. **2-Factor Correlated Power + Fuel Recombining Lattice DP (`thermal_toll_2f_lattice_dp_v1`):** Correlated power and fuel recombining lattice over unit commitment states with explicit $\rho$ and mean-reversion rates $\alpha_{\text{power}}, \alpha_{\text{fuel}} \ge 0$.
2. **2-Factor Correlated Power + Fuel LSMC (`thermal_toll_2f_lsmc_v1`):** Seeded deterministic Monte Carlo with explicit path count, regression basis, correlation $\rho$, and commitment DP over operating states.
3. **1-Factor Spark-Spread Lattice DP (`thermal_toll_1f_spark_lattice_dp_v1`):** Single-factor spark-spread recombining lattice DP over commitment states with explicit spread volatility and mean-reversion parameters.
