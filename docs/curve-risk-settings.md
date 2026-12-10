# Curve risk settings and parallel rate attribution

This increment is merged on `master` (deployment qualification remains
separate). D551 extends D502 without changing retained legacy requests or the
financial terms of existing curve versions.

## Authoring and resolution

Risk-default revisions use `WriteMarketDefinitions`, the existing curve-editing
permission. Readers need `ReadMarketData`. Publishing financial definitions and
certifying volatility bindings retain their existing publication permissions.
There is no separate risk-settings role. Revisions keep their exact typed owner,
request identity, expected predecessor, effective instant and certified knowledge
time. Private seed operations use the same authoring operations; the repository
supplies no universal asset shock sizes.

Price policies support an absolute native price amount, 1–1000 trading ticks, or
`model_price_steps` with an explicit `priceSteps` of 2 or 4 and an explicit fallback
`ticks` count. A declared model step takes precedence only when this policy is
selected. With one trading tick, sizing rounds up to whole ticks. Without one,
declared model steps remain usable; fallback tick sizing requires one exact tick.
Fixed amounts are never enlarged automatically. Insufficient model resolution,
missing policies and conflicting shared-factor policies refuse the calculation.
Custom computed outputs retain their absolute price-coordinate policy.

`priceSettings: {version: "configured_curve_risk_v1", overrides: []}` selects the
new portfolio price-sensitivity contract. Requested factors leave `size` empty;
the override list contains complete absolute `CurveBumpRequest` values. Removing
an override resets that factor to its configured policy. Resolution uses the
calculation instant and knowledge cutoff, including the selected stressed model
resolution. A shared primitive requires agreement across all applicable owners.
An override precedes configured sizing and does not edit the curve.

The receipt retains the exact factor, declared owner closure, immutable settings
revision IDs, effective and knowledge instants, selected convention, native bump,
quote tick and declared model step. Workers validate the admitted owner closure,
tick, model resolution and compiled bump against pinned source facts. Current
authority still applies. Later settings revisions do not alter admitted work.

`POST /api/portfolio/risk/batch` and `/api/portfolio/risk/jobs/batch` admit a complete
configured factor universe (within a dedicated 4 MiB request body limit, aligned in
the API and hosted gateway) before splitting it into holdings reports or jobs.
The queued operation has one request identity and commits all parts together.
Saved definitions select configured settings in new versions; earlier versions
keep `legacy_price_unit_v1` and their explicit sizes. The existing single-request
contracts remain executable without `priceSettings`.

Curve and volatility settings may include `stability: {first, second}` with
nonnegative relative tolerances for half/nominal/double checks. The settings
receipt retains them; configured price axes and P&L volatility axes apply them.
When a policy omits them, the calculation must state its relative tolerances.
Absolute tolerances remain explicit calculation settings because they depend on
result units. Stress amounts, theta clocks, mixed pairs, statistical
assumptions and PCA directions remain owned by their calculations.

An identical owner, policy and effective instant returns its original revision,
including after a later correction. It does not restore a superseded policy;
restoration requires a new effective instant. Command retries retain their first
outcome and a changed command cannot reuse its request identity.

## Consumer contracts

Native parametric finite differences and historical-risk parametric comparisons
select `configured_native_central_half_nominal_double_v1` with null
`tradingTicks` and a complete `priceSettings` selection. They keep their covariance,
distribution, history and PCA policies. Their workers replay the admitted sizes
and per-factor relative tolerances after settings edits.

Futures and swap drafts use the same native resolver. Their new UI selects
configured settings; selecting the explicit legacy one-tick policy preserves that
contract. The operating-right hedge report accepts configured factor selections,
explicit absolute overrides and reset to configuration. Its gross and net values
still come from shared scenario PV for the selected operating trade and hedges.

Options uses `option_sensitivities_configured_v1`, a null legacy `bump`,
`priceSettings` and explicit `agreement`. A fitted model's step depends on its
calibration. The read-only `options.risk.settings.v1` operation prepares one
underlying at a time through the existing bounded asynchronous read channel.
All parts use one captured context. The fit command receives those backend
receipts and that context; stale preparations must be prepared again. Admission
checks native identities, policy arithmetic and exact source revisions. Workers
independently reconstruct the complete factor universe and model resolution
before computing Greeks. The publication fence checks the reported settings
against the admitted receipts. Retries reuse the original fit command and do not
recalibrate settings. Existing explicit option and saved sweep contracts keep
their original numerical tolerances.

The Options review table uses inspection reads at one captured cutoff to show
configured, missing and conflicting native-factor settings before a fit. Its
absolute overrides transport exact backend target identities; reset removes an
override. Fit admission resolves the complete selection again. Strategy analysis
uses the exact volatility-definition owner offered by setup and retains its
source policy separately from native price settings.

Portfolio volatility bumps can select `settings: {version:
"configured_volatility_risk_v1", selection: "configured"}` with an empty size,
or `selection: "override"` with a complete explicit amount and convention.
The backend resolves the exact curve-volatility or published surface-definition
policy at the run's business and knowledge coordinates. The receipt retains the
source revision and distinct declared volatility input identities. Joint Greeks
also apply configured relative tolerances; absolute tolerances remain explicit.
Workers replay these receipts and numeric scenarios. Risk and Blotter show the
effective amounts and provenance in a filterable receipt table. Absolute vega
remains currency per one volatility point, irrespective of bump size. Existing
relative-volatility and model-parameter contracts retain their stated conventions.
Disposable PostgreSQL qualification covers configured listed and curve-volatility
sources, explicit overrides, edits after admission, joint stability and worker replay.

New existing-close jobs retain configured price receipts alongside their exact
numeric factor pins at admission. The worker validates both; publication requires
the same receipts, and retained reports expose them. Jobs admitted before this
contract retain their original numeric-only behavior. The disposable existing-close
suite passed, including edits after admission, exact retry, and worker/report replay.

## Local qualification

The managed checks cover independent price/volatility and simple-discount rate
oracles, one-volatility-point and one-basis-point normalization, quantity scaling,
shared-input reuse, missing/conflicting settings, fixed/model-step bounds and
invalid samples. The dated-cash due/paid rho regression passed after a failing
behavior check exposed its empty-discount declaration being rejected.

Disposable PostgreSQL checks cover curve and volatility authoring, configured
Risk/Blotter and P&L, multipart admission, native statistical differences, futures
and swap drafts, operating hedges, Options receipt preparation/command recovery,
generated-close interruption/recovery and existing-close execution. Populated
upgrade profiles beginning before `0508_curve_risk_settings.sql` preserve
completed reports, queued request identity, worker replay and legacy saved sizes.
A separate existing-close profile beginning before
`0517_existing_close_risk_settings.sql` survives upgrade and executes under its
original numeric contract. Dated verification records retain the migration labels
of the tested revision.

Options qualification passed numerical, strategy, admission, lease, close and
source-isolation cases. Its final authoring section exposed a fixture using an
editor to publish a definition; after correcting that fixture, the same section
passed independently with dated default revisions, historical reads, command
recovery and revoked-fitter refusal. Default edits use curve-edit authority;
definition publication retains its separate approval requirement. Seed-helper
checks also verify curve-edit authority and deduplicated explicit defaults.

The complete browser run passed 2,856 of 2,857 checks on its first attempt; one
browser failed to start, and all three cases in that affected test group passed
on retry. Twenty focused Options checks passed after adding the inspection and
override editor. Independent adversarial reviews covered temporal resolution,
numerics, authorization and retained execution; identified issues were corrected.
Pinned Ruff and ty checks pass for changed Python definitions and their affected
call sites; existing diagnostics outside that scope remain. New Python files
pass full lint and format checks. Scoped formatting preserves executable syntax,
and all twelve seed-helper unit checks pass.
These are local checks, not evidence of deployment or hosted Swarm qualification.

## P&L explain

P&L supports `held_primitive_prices_configured_central_v1`, with `priceSettings`
and an explicit `agreement` object. It resolves price bumps at the opening
endpoint and retains the resulting receipts. Legacy selected-tick/model-step
requests retain their original meaning.

The optional `rates` contract selects only
`parallel_annual_zero_rate_additive_v1`. It explicitly states a positive numerical
bump in `basisPoints`, an absolute rho tolerance in currency per basis point and
a relative tolerance. No rate shock size is inferred. The attribution policy is
`opening_central_greeks_with_parallel_rates_v1`, or
`opening_central_greeks_with_volatility_and_parallel_rates_v1` when volatility is
also selected.

Rate samples are immutable market scenarios. Every annual zero-rate tenor of an
exact declared yield curve receives the same additive decimal shift. The curve
retains its day count, compounding, interpolation and extrapolation. Original
observations remain unchanged. Instruments and Sides calculate ordinary PV from
the supplied scenario; dependencies select affected work and assign no exposure.
Booked swaps declare their outstanding settlement payment keys, including
correction instants and excluding settled/due balances. Unsupported incomplete
payment declarations are refused, never interpreted as zero rho.
Dated and timed cash payments with a complete empty discount declaration retain
zero rate exposure when due or fully paid. If a closing endpoint consumes no
rate inputs, the rate movement remains unavailable and residual rather than
being inferred from unrelated observations elsewhere in the snapshot.

Rho is signed currency per **positive one basis point**:
`(PV(+h) - PV(-h)) / (2h) * 0.0001`, regardless of numerical bump size. P&L applies
the central derivative to the evidenced annual-rate change. Half, nominal and
double-step stability checks remain in force. Invalid discount samples are not
clipped, shrunk or replaced with one-sided differences.

A rate contribution requires one common change across every exact tenor series
at the two endpoints, with the same definition and conventions. Rolling tenor
maturity dates are matched through their exact series identities. Missing,
ambiguous, replaced or nonparallel inputs produce an unavailable diagnostic and
stay in residual; no average parallel shift is invented. Rate convexity and
rate cross terms also remain residual. Retained evidence includes the endpoint
snapshots, full tenor geometry, conventions and observations.

## Interest-rate and FX delivery plan

The next interest-rate increment should expose the same parallel scenario
operation as **IR delta/rho** in Risk and Blotter, with curve-owned rate defaults
and the same retained admission contract. Specify whether each reported measure
is signed currency per +1 bp or a separately named DV01 with an explicit sign
convention. Do not silently treat those labels as interchangeable.

Discount curves and projection curves need distinct declared roles. A curve used
in both roles is one scenario input, shocked once before ordinary PV evaluation.
Projection-rate instruments need their own supported PV consumers and independent
numerical examples before admission. Yield shocks remain **parallel only**; this
increment provides no tenor selection, key-rate delta, rate convexity attribution
or inferred projection exposure.

Deliver that increment in this order:

1. Add exact yield-definition-owned defaults in positive basis points, using the
   existing curve-edit permission and the same effective/knowledge-time and
   request-recovery rules. Preserve today's explicit P&L rate requests.
2. Expose a typed parallel-rate axis in Risk/Blotter catalogs, with distinct
   declared discount/projection roles, configured/override selection and units.
   Apply the shift once per exact curve before ordinary PV; do not distribute
   exposure from dependency weights.
3. Admit the complete rate settings/input receipts with mixed price/volatility
   runs before partitioning, then replay them on the existing leased grid workers.
4. Qualify independent fixed-cash and supported floating-cash examples, signed
   quantity scaling, shared-curve deduplication, basis-point normalization,
   nonparallel refusal, historical cuts, settings edits after admission and
   current-access revocation. Publish only after adversarial review.

FX risk is delivered through the same immutable scenario/PV boundary and pinned
worker admission in separate increments:

- **Merged on `master` (PR #531, [D552](decisions.md#d552--first-class-user-supplied-fx-tables-connected-fx-conversion-symmetric-fx-risk-and-the-fx-markets-workspace), migration `0520`; deployment qualification remains separate):**
  persisted user-supplied FX spot/forward tables with exact quote orientation,
  explicit direct/inverse/triangulated paths, `ConnectedFxConvert` curve conversion,
  symmetric base/up/down FX Delta and Gamma (`FxShift`), and explicit
  reporting-currency translation across Blotter, Trading P&L and Portfolio Risk.
  An all-in FX mark retains no inferred upstream rate or spot exposure.
- **Merged on `master` (PR #554,
  [D563](decisions.md#d563--durable-fx-risk-job-table-pinning-and-persisted-fx_convert-custom-curve-nodes),
  [D565](decisions.md#d565--cross-currency-sidedinstrument-legs-and-bookable-fx-forward-and-fx-swap-hedges),
  migrations `0529` and `0531`; deployment qualification remains separate):** durable `risk.job_fx_tables` worker pinning
  (`reporting_fx_v1`, `custom_curve_fx_v1`, `instrument_fx_v1`) with lease-fenced
  `risk.read_job_fx_tables()`, persisted `fx_convert` custom curve nodes, bookable
  `FxForwardInstrument` and `FxSwapInstrument` hedges with independent Base and
  Quote currency discounting (`MultiCurrencyDefaultDiscounting`), and FX-only
  sensitivity runs (`bumps = []` with nonempty `fxBumps`).

Cross-currency correlation shocks (`CorrelationShift`) and quanto/compo or
cross-currency HRCO payoffs (Phase 4A) remain planned separate increments and
are not enabled by the current price, rate or FX contracts. See
[FX curves and reporting-currency P&L](fx-reporting-design.md).
