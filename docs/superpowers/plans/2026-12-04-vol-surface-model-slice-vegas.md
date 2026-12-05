# D512 Increment 5: Model-Parameter and Per-Slice Volatility Vegas Implementation Plan

**Status:** Implemented on PR branch `vol-surface-model-slice-vegas` (fast-forwarded cleanly onto `origin/master` `9105563`, migration `0479_vol_surface_slice_and_model_shocks.sql`; not yet merged or deployed).
**Decision:** [D528](../../decisions.md#d528--model-parameter-and-per-slice-volatility-surface-vegas).
**Design spec:** [2026-12-01-vol-surface-market-objects-design.md](../specs/2026-12-01-vol-surface-market-objects-design.md) (§ Increments 5 to 8).

## Goal

Implement D512 Increment 5 ("Model-parameter and per-slice vegas") over the existing `vol_surface_bound_v1` valuation, scenario, worker, and Workbench stack while keeping `FuturesOptionInstrument` completely surface-unaware (Principle 1) and keeping the domain contracts instrument-agnostic for future structured extrinsic consumers (tolling, storage, heat-rate call options, gas exercise/swing in Increment 8):

1. **Slice Identity & Model-Declared Shockable Parameters (`OpenEtrm.MarketData`):**
   - Add `SurfaceSliceKey(DateTimeOffset ExpiryAt, string UnderlyingCode)` on `SurfaceSliceTransport`, populated in `FuturesOptionPricing.PrepareFromSurface` (zero edits to `FuturesOptionInstrument`).
   - Declare shockable parameters on `IVolModel` via `VolModelParameterSpec` (`Name`, `Label`, `Measure`, `MeasureLabel`, `FactorUnit`, `UnitLabelSuffix`, `PerUnit`, `MaxBumpSize`, `CollinearWithBasis`) and `ShiftParameter(SmileParameters, string, LatticeDecimal)`.
   - For `smile_quadratic_log_moneyness_v1` ($\hat{\sigma}(k) = a + b k + c k^2$):
     - `a` (level): `vegaLevel`, `ScenarioFactorUnit.AnnualizedVolatility`, `PerUnit = 0.01`, `MaxBumpSize = 1`, `CollinearWithBasis = "absolute"`, domain $a' > 0$.
     - `b` (slope/skew): `vegaSlope`, `ScenarioFactorUnit.VolatilitySlope`, `PerUnit = 0.01`, `MaxBumpSize = 10`, `CollinearWithBasis = null`.
     - `c` (curvature): `vegaCurvature`, `ScenarioFactorUnit.VolatilityCurvature`, `PerUnit = 0.01`, `MaxBumpSize = 10`, `CollinearWithBasis = null`.
   - Under a parameter shift $\Delta p$, each anchor shifts by $\Delta \hat{\sigma}(k_{\text{eval}}) = \hat{\sigma}(k_{\text{eval}}; p') - \hat{\sigma}(k_{\text{eval}}; p)$ in exact `SignedRatio` (preserving base anchor residuals):
     - Under `sticky_strike_v1`: $k_{\text{eval}} = k_0 = \ln(K / F_0)$.
     - Under `sticky_moneyness_model_v1`: $k_{\text{eval}} = k' = \ln(K / F')$, telescoping cleanly to $\sigma' = \sigma_{\text{base}} + \hat{\sigma}(k'; p') - \hat{\sigma}(k_0; p_0)$ so futures bumps slide along the stressed smile $p'$.
   - Refuse unfitted/gap expiries targeted by model-parameter shifts (`vol_model_param_unfitted`), non-positive smile/anchor results (`scenario_volatility`), unknown parameters (`vol_model_param`), and non-held slices (`risk_dependency`).
   - Enforce exact collinearity refusal (`vol_surface_shock_collinear`) whenever parallel `absolute` and a parameter with `CollinearWithBasis == "absolute"` (quadratic `a`) are both requested on the same `(Surface, Slice)` scope.
   - Keep `Scenario.Id` hashes byte-identical for all pre-0479 shifts by omitting null `Slice` and `ModelParameter`.
   - Keep `VolSurfaceShockDefault` strictly `absolute` / `relative` (sizing whole-surface and per-slice parallel shocks only, never model-parameter shocks).

2. **Database Migration (`db/migrations/0479_vol_surface_slice_and_model_shocks.sql`):**
   - Zero new tables or columns; guard exact pre-0479 SHA-256 digests and attributes for `risk.axis_commands_pre_economic_lifecycle(jsonb)`, `risk.retain_vol_surfaces()`, and `risk.read_job_vol_surfaces(uuid, uuid)`.
   - Admit optional `target.slice` (`{expiryAt, underlyingCode}`) and optional `parameter` (`a | b | c`, `basis = 'model_parameter'`, `model_parameter_volatility_symmetric_v1` / `model_parameter_volatility_parent_additive_v1`).
   - Enforce exact pinned-slice membership, fitted expiry status (`vol_model_param_unfitted`), valid model parameter (`vol_model_param`), and model-aware collinearity (`vol_surface_shock_collinear`) at both submission (`retain_vol_surfaces`) and worker replay (`read_job_vol_surfaces`).

3. **API & Worker (`OpenEtrm.Api`):**
   - Retain `BoundVolSurface` per pin on `FuturesOptionMarkets` (zero extra DB reads).
   - Expose per-surface active `slices` and backend-declared `modelParameters` in `POST /api/portfolio/risk/catalog`, plus `modelParameter` bump/stress conventions.
   - Support per-slice parallel (`absolute`/`relative`) and whole-surface/per-slice model-parameter (`a`, `b`, `c`) bumps and stress layers across interactive `POST /api/portfolio/risk`, queued `POST /api/portfolio/risk/jobs`, `--risk-worker once`, and `PortfolioRiskPreview.PriceSteps` / `ValidateStressLayers` / `PortfolioJointRisk`.
   - Emit backwards-compatible `vega`/`relativeVega` for parallel shocks and `sensitivity`/`sensitivityUnit`/`measure`/`measureLabel`/`slice`/`modelParameter`/`modelParameterLabel` for model-parameter and per-slice shocks.

4. **Workbench UI (`web/`):**
   - **Vol surfaces:** display `Curvature (c)` alongside `Level (a)` and `Slope (b)` on fitted expiry cards.
   - **Risk setup:** progressive-disclosure **Scope / Expiry slice** selector and backend-driven shock mode selector (parallel absolute, parallel relative, model parameters), keeping **Use active default** strictly for parallel absolute/relative and blank-initial controls with zero silent defaults.
   - **Risk report:** add `Scope` column and readable shock kind labels, group charts strictly by `(measure, currencyReference, unit, basis, modelParameter)` so per-slice vegas render as a term-structure vega ladder while `b` and `c` stay in their own unit-typed panels.

5. **Verification, Independent Adversarial Review & Docs:**
   - TDD domain checks (`OpenEtrm.MarketData.Checks --vol-surface-model-slice-vegas`), API checks (`OpenEtrm.Api.Checks --vol-surface-model-slice-vegas`), PG19 SQL suite (`tools/check_vol_surface_model_slice_vegas.py`), live Release HTTP + `--risk-worker once` integration checks (`tools/check_vol_surface_model_slice_vegas_api.py`), Node unit + Playwright browser checks, independent adversarial review, and full owning-doc updates (including reconciling PR #462/PR #466 merged status and documenting the structured-extrinsic volatility boundary for toll & storage).

## TDD Task Breakdown

- **Task 1:** Failing domain checks (`VolSurfaceModelSliceChecks.cs`) → implement `VolModel.cs`, `VolSurfaceTransport.cs`, `FuturesOptions.cs` (`PrepareFromSurface`), `PreparedValuationEnvironment.cs`, `ConnectedScenarios.cs`, `ConnectedValuation.cs`, `SensitivityInputs.cs`, `ConnectedPortfolioRisk.cs`, `PortfolioRiskCalculation.cs` → green.
- **Task 2:** Compute exact pre-0479 function digests on PG19 → author `0479_vol_surface_slice_and_model_shocks.sql` + `tools/check_vol_surface_model_slice_vegas.py` (wired into `tools/check_all.py` & `tests/test_check_all.py`) → PG19 green + full SQL regressions.
- **Task 3:** Failing API checks (`VolSurfaceModelSliceApiChecks.cs`) → implement `FuturesOptionPortfolio.cs`, `PortfolioValuation.cs`, `PortfolioRiskPreview.cs`, `PortfolioRiskPreview.PriceSteps.cs`, `PortfolioJointRisk.cs`, `VolSurfaceBindingStore.cs` → green + live HTTP/worker end-to-end verification.
- **Task 4:** Workbench UI (`index.html`, `risk-scenarios.ts`, `risk-view.ts`, `risk-report.ts`, `risk-results.ts`, `risk-results-view.ts`, `vol-surface-view.ts`) + Node & Playwright browser tests → green.
- **Task 5:** Independent adversarial review (`research` subagent, all 10 findings resolved & regression-tested) → update all owning docs (`README.md`, `docs/decisions.md` (`D528`), `docs/vol-surfaces.md`, `docs/futures-options.md`, `docs/risk-engine.md`, `docs/valuation-context-layers.md`, `docs/frontend-wiring.md`, `docs/joint-scenario-risk.md`, `docs/architecture.md`, `docs/plan.md`, `docs/verification.md`, spec) → final verification & PR.
