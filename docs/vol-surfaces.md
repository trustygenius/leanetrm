# Volatility surfaces

Merged on `master` (D551 authoring extension; deployment qualification remains
separate): absolute defaults may be
entered as `basis: "volatility_points"` (for example, `amount: "1"`). The managed
backend converts this to canonical `absolute` annualized volatility `0.01` before
the ordinary versioned write; the retained default displays both representations.
Existing absolute-decimal and relative-fraction contracts retain their meanings.
Volatility defaults may also retain relative first/second stability tolerances.

## Fitting and valuation capability boundary

Implemented fitting calibrates listed series to their settlements and fits one
quadratic log-moneyness or Gatheral Raw SVI smile per expiry, with residual diagnostics, term/3D views,
background fit jobs and stored per-series Greeks. Default booked-option PV
continues to use each series' own calibration (`option_implied_volatility_held_v1`);
under
[D514](decisions.md#d514--certified-per-product-volatility-surface-bindings-and-opt-in-surface-backed-option-valuation)
(merged on `master`), portfolio Risk also offers explicit opt-in surface-backed
valuation (`vol_surface_bound_v1` / `surface-bound-v1`) through certified
per-product surface bindings, matching `option_implied_volatility_held_v1`
bit-for-bit on base PV and sticky-strike shocks without recalibrating option
trees. Under
[D518](decisions.md#d518--parallel-volatility-surface-shocks-relative-defaults-dual-vega-analytics-and-volatility-layered-price-steps)
(merged on `master`, PR #461, Increment 4), surface definitions also support dated
`relative` default shocks `(0, 0.5)`, D408 option analytics compute both `vega`
and `relativeVega` from one parallel surface axis, and `vol_surface_bound_v1`
portfolio Risk admits parallel `absolute`/`relative` surface shocks (`vega` and
`relativeVega`) and sequential additive/multiplicative volatility stress layers.
Under
[D521](decisions.md#d521--scheduled-close-triggered-volatility-surface-fitting-sweeps)
(merged on `master` via PR #462 / PR #466, Phase B, not yet deployed),
**Jobs → Volatility surface close sweep** (`vol_surface_close_sweep_v1`) adds
explicit per-session recurring enrollments that dispatch standard
`vol_surface_fit_v1` jobs into `risk.jobs` whenever a close in force is recorded
or superseded by a replacement close, while unconfigured sessions fit nothing.
Under
[D522](decisions.md#d522--sticky-moneyness-volatility-dynamics-transport-wing-rules-dynamics-named-greeks-and-pl-option-volatility-attribution)
(merged on `master` via PR #466, Increment 3; not yet deployed),
surface definitions gain an explicit nullable `transport_wing_rule`
(`model_continuation_v1` or `refuse`, zero backfill on pre-0473 rows), and
opt-in `vol_surface_bound_v1` portfolio Risk (sensitivity, joint
scenarios/derivatives, interactive and queued) and Trading P&L admit explicit
`volatilityDynamics` (`sticky_strike_v1` or `sticky_moneyness_model_v1`),
transporting each solved anchor volatility along the bound slice's smooth fitted
model `σ̂` (`σ′ = σ_base + σ̂(k′) − σ̂(k)`, scaled by `(1 + h)` under combined
relative volatility shifts) in exact `SignedRatio` while keeping
`FuturesOptionInstrument` surface-unaware, reporting dynamics-named Delta, Gamma
and Cross-gamma, and offering opt-in fixed-strike versus fixed-moneyness option
volatility P&L attribution (`opening_central_greeks_with_volatility_v1`).
Under
[D528](decisions.md#d528--model-parameter-and-per-slice-volatility-surface-vegas)
(merged on `master`, Increment 5, migration `0479_vol_surface_slice_and_model_shocks.sql`;
not yet deployed), opt-in `vol_surface_bound_v1` portfolio Risk adds optional
per-expiry-slice targeting (`target.slice`) for parallel shocks and
model-declared smile-parameter vegas and stress layers (`a` level, `b` slope/skew,
`c` curvature) with exact residual-preserving transport, collinearity refusal
(`vol_surface_shock_collinear`), gap-expiry refusal (`vol_model_param_unfitted`),
worker-fenced SQL replay parity, and Workbench slice/parameter controls plus
term-structure vega ladder grouping.
Under
[D537](decisions.md#d537--curve-volatility-term-structures-opt-in-atm-surface-bindings-hrco-unified-curve-marks-and-joint-volatility-risk-increment-8-slice-8a)
(merged on `master`, Increment 8 Slice 8A, migration `0489_curve_volatility_term_structures.sql`;
not yet deployed), monthly curve volatility marks become
first-class curve volatility term-structure objects with dated shock defaults,
outright curves gain explicit opt-in ATM (`k = 0`) bindings to certified listed
option surfaces (`listed_surface_atm_v1`), heat-rate call Risk can explicitly
select unified curve marks while the published pair-mark policy is retained, `PortfolioVolatilityMarket`
lifts surface/curve-vol pinning portfolio-wide across worker replay, and Joint
Risk admits volatility derivative axes (Vega, Volga, Vanna, Cross-volga) and
named `surfaceVolatility` scenarios.
Under
[D559](decisions.md#d559--raw-svi-volatility-smile-model-and-explicit-static-arbitrage-check-policies-increment-6)
(merged on `master`, PR #554, Increment 6, migration
`0525_vol_surface_svi_and_arbitrage.sql`; deployment qualification remains
separate), surface definitions and fitting additionally
support the Gatheral Raw SVI volatility smile (`smile_svi_raw_v1`, pure
`LatticeDecimal` calibration with five shockable parameters `a`, `b`, `rho`,
`m`, `sigma`) and explicit nullable `arbitrage_policy` (`report` or `refuse`,
required on Raw SVI, zero backfill on pre-0525 quadratic definitions), running
discrete strike monotonicity/butterfly, European OTM parity and continuous
`g(k)` / Roger Lee wing checks (never on American CRR), and strictly
same-underlying calendar monotonicity checks enforced across fitting, SQL
admission, pricing reads, worker replay and Workbench UI. On branch
`vol-surface-otc-coordinates`
([D575](decisions.md#d575--off-anchor--otc-volatility-surface-coordinates-increment-7),
Increment 7, migration `0539_vol_surface_otc_coordinates.sql`; pending review,
merge and deployment), surface definitions additionally support explicit
nullable off-anchor strike interpolation (`none`, `total_variance_linear_v1`,
`residual_cubic_spline_v1`), strike extrapolation (`refuse`, `flat_variance_v1`,
`model_continuation_v1`) and strictly same-underlying time interpolation
(`none`, `total_variance_linear_v1`) policies requiring
`arbitrage_policy = 'refuse'` (zero backfill on pre-0539 rows), pure 30-place
`LatticeDecimal` coordinate resolution (`VolSurfaceCoordinates`), shared
time-bracketed `ConnectedScenario` / `VolSurfaceTransport` / `SensitivityInputs`
risk, authorized `POST /api/vol-surfaces/coordinate` inspection and synthetic
OTC option pricing, and presentation-only Workbench controls.

A price shock under `option_implied_volatility_held_v1` or `vol_surface_bound_v1`
with `sticky_strike_v1` keeps the anchor volatility. Under
`vol_surface_bound_v1` with `sticky_moneyness_model_v1` (D522, merged on
`master`), a futures price shock shifts each solved anchor by `σ̂(k′) − σ̂(k)`
along the slice's fitted smile while refusing gap expiries
(`vol_dynamics_unfitted`), missing wing rules (`vol_dynamics_wing_rule_missing`),
wing breaches (`vol_dynamics_wing_refused`) and non-positive continuation
(`vol_dynamics_nonpositive`). An explicit Options strategy volatility shift is a
different operation. Extrinsic commercial gas storage (Slice 8B, D576, on
branch `gas-storage-extrinsic-8b`) and extrinsic thermal power tolling (Slice
8C, D577, on branch `power-tolling-extrinsic-8c`) are implemented on feature
branches pending review, merge and deployment; battery stochastic dispatch
optimization remains planned work. See
[scenario policy](futures-options.md) and
[P&L explain](trading-pnl.md#current-explain-and-volatility-policy).

A request states the volatility dynamics exactly where the choice applies: the
books value something from a bound volatility surface (listed options under
`vol_surface_bound_v1`, or curves bound to a surface's ATM volatility) and any
listed options they hold are priced from bound surfaces too. The risk catalog
offers `volatilityDynamicsChoices` exactly there, and the Risk page's **Option
volatility dynamics** selector starts at Sticky strike (v1), shown and
changeable ([D522](decisions.md#d522--sticky-moneyness-volatility-dynamics-transport-wing-rules-dynamics-named-greeks-and-pl-option-volatility-attribution),
amended 2026-12-06). On every request path (interactive, queued, `/api/v1` and
assistant) an omitted choice is refused with `vol_dynamics` and is never read as
sticky strike, and a saved risk definition save always states one. Close-book
risk automation states none: it refuses surface-bound option pricing, so its
only surface use is ATM-bound curves, where the choice changes no value.
Elsewhere a stated choice is refused with `vol_dynamics_policy`, and a
sensitivity or joint result states no `volatilityDynamics` or dynamics-named
measures. The parametric, historical and Monte Carlo methods take no choice and
refuse a stated one, with `vol_dynamics_policy` on the shared risk request and
as an unknown member on their own requests: sticky strike is a fixed term of
theirs, and their results name `sticky_strike_v1` and the sticky-strike measures
wherever the choice would apply to the books. The assistant's parametric and
historical summaries and its historical scenario read name `sticky_strike_v1`
there too. The economic method takes none and
refuses `vol_surface_bound_v1`. Where a book's only surface use is ATM-bound
curves, both choices give the same values, because an ATM-forward volatility
keeps its value under either; sticky moneyness also requires the bound
definition's transport wing rule and fitted slices. A saved risk run definition
stores the choice (migration 0503) and states it on a run only where it applies
to the books at that run's context. Trading P&L's option volatility attribution,
which takes `vol_surface_bound_v1`, states it whatever the books hold. The
price-only attribution takes none and refuses a stated one
(`vol_dynamics_policy` under held implied volatility pricing, `pnl_context`
under `vol_surface_bound_v1`). It values options under sticky strike, a fixed
term of it, and wherever the choice would apply to its opening holdings its
report names `sticky_strike_v1` and the sticky-strike measures, with no vega.

Status: Increments 1 and 2 are merged on `master` (not yet deployed); Increment 4
is merged on `master` (PR #461, D518); Phase B scheduled close-triggered fitting
(D521) and Increment 3 sticky moneyness (D522) are merged on `master` (PR #462 /
PR #466; not yet deployed); Increment 5 model-parameter and per-slice vegas (D528,
migration `0479_vol_surface_slice_and_model_shocks.sql`) is merged on `master`
(not yet deployed); Increment 8 Slice 8A (D537, migration
`0489_curve_volatility_term_structures.sql`) is merged on `master` (not yet
deployed); Increment 6 Raw SVI and static-arbitrage policies (D559, migration
`0525_vol_surface_svi_and_arbitrage.sql`) is merged on `master` (PR #554;
deployment qualification remains separate); Increment 7 off-anchor / OTC
coordinates (D575, migration `0539_vol_surface_otc_coordinates.sql`) is
implemented on branch `vol-surface-otc-coordinates` (pending review, merge and
deployment), verified as recorded in
[D575 verification](verification.md#off-anchor--otc-volatility-surface-coordinates-d575),
[D559 verification](verification.md#raw-svi-smile-model-and-static-arbitrage-policies-d559),
[D537 verification](verification.md#curve-volatility-term-structures-opt-in-atm-surface-bindings-and-joint-volatility-risk-d537),
[D528 verification](verification.md#model-parameter-and-per-slice-volatility-surface-vegas-d528),
[D522 verification](verification.md#sticky-moneyness-volatility-dynamics-and-pl-option-volatility-attribution-d522-local),
[D521 verification](verification.md#scheduled-close-triggered-volatility-surface-sweeps-d521-local),
[D518 verification](verification.md#parallel-volatility-surface-shocks-and-relative-defaults-d518-local),
[D514 verification](verification.md#certified-product-surface-bindings-and-opt-in-surface-backed-option-valuation-d514),
[D513 verification](verification.md#volatility-surface-definitions-and-dated-absolute-default-shocks-d513)
and [D304 verification](verification.md#volatility-surfaces-d304). This is not a
production activation record. The base decision is [D304](decisions.md); D356 keys
each surface to its close and adds the surface library;
[D513](decisions.md#d513--volatility-surface-definitions-and-dated-absolute-default-shocks)
(merged on `master`, Increment 1 of
[D512](decisions.md#d512--volatility-surfaces-as-priced-market-objects)) adds
versioned surface definitions, dated default volatility shocks and D408
default-shock consumption;
[D514](decisions.md#d514--certified-per-product-volatility-surface-bindings-and-opt-in-surface-backed-option-valuation)
(merged on `master`, Increment 2 of
[D512](decisions.md#d512--volatility-surfaces-as-priced-market-objects)) adds
certified per-product surface bindings, opt-in `vol_surface_bound_v1` option
valuation and immutable worker-fenced surface pinning on retained risk jobs;
[D518](decisions.md#d518--parallel-volatility-surface-shocks-relative-defaults-dual-vega-analytics-and-volatility-layered-price-steps)
(merged on `master`, PR #461, Increment 4 of D512) adds `relative` default shocks, dual
`vega`/`relativeVega` analytics, parallel portfolio surface shocks/stress and
volatility-layered `PriceSteps` refresh;
[D521](decisions.md#d521--scheduled-close-triggered-volatility-surface-fitting-sweeps)
(merged on `master` via PR #462 / PR #466, Phase B of D512) adds
scheduled close-triggered fitting sweeps (`vol_surface_close_sweep_v1`);
[D522](decisions.md#d522--sticky-moneyness-volatility-dynamics-transport-wing-rules-dynamics-named-greeks-and-pl-option-volatility-attribution)
(merged on `master` via PR #466, Increment 3 of D512) adds explicit
`transport_wing_rule`, smooth-model `sticky_moneyness_model_v1` dynamics,
dynamics-named Greeks and opt-in option volatility P&L attribution;
[D528](decisions.md#d528--model-parameter-and-per-slice-volatility-surface-vegas)
(merged on `master`, Increment 5 of D512) adds per-slice parallel shocks and
model-parameter (`a`, `b`, `c`) vegas and stress layers;
[D537](decisions.md#d537--curve-volatility-term-structures-opt-in-atm-surface-bindings-hrco-unified-curve-marks-and-joint-volatility-risk-increment-8-slice-8a)
(merged on `master`, Increment 8
Slice 8A of D512) adds curve volatility term structures, opt-in ATM (`k = 0`)
curve-to-surface bindings, HRCO unified curve marks, lifted portfolio-wide
surface pinning, and Joint Risk volatility axes & `surfaceVolatility` scenarios;
[D559](decisions.md#d559--raw-svi-volatility-smile-model-and-explicit-static-arbitrage-check-policies-increment-6)
(merged on `master`, PR #554, Increment 6 of D512) adds
Gatheral Raw SVI (`smile_svi_raw_v1`), five shockable SVI parameters and
explicit `report` | `refuse` static-arbitrage enforcement;
[D575](decisions.md#d575--off-anchor--otc-volatility-surface-coordinates-increment-7)
(implemented on branch `vol-surface-otc-coordinates`, Increment 7 of D512) adds
explicit off-anchor strike interpolation, strike extrapolation, strictly
same-underlying time interpolation, shared time-bracketed scenario risk and
`POST /api/vol-surfaces/coordinate` inspection/pricing.

A volatility surface shows, for one listed futures option product at one close, the
implied volatility of every series, a fitted smile per expiry, and how far
each series sits from that smile (its rich/cheap). Under default Risk and close
policies each option series is still calibrated to its own settlement and held
under `option_implied_volatility_held_v1`, as described in
[futures options](futures-options.md#valuation). Opting into
`vol_surface_bound_v1` (`surface-bound-v1`) on portfolio Risk reads each listed
series' anchor volatility or intrinsic-fallback status from the product's bound
fitted surface revision instead.

## Surface definitions, dated default shocks and product bindings (D513 / D514 / D518 / D522 / D559 / D575)

**Surface definitions** live under **Reference Data → Curves → Surface definitions**
(`market_data.vol_surface_definitions`, `vol_surface_definition_versions`,
`vol_surface_shock_defaults`, migration `0465_vol_surface_definitions.sql`;
`market_data.vol_surface_bindings`, `vol_surface_binding_commands`, migration
`0466_vol_surface_bindings.sql`; relative default shocks and portfolio surface
shock admission, migration `0470_vol_surface_shocks.sql`; explicit nullable
`transport_wing_rule` and sticky-moneyness admission, migration
`0473_vol_surface_sticky_moneyness.sql`; Raw SVI and nullable `arbitrage_policy`,
migration `0525_vol_surface_svi_and_arbitrage.sql`; off-anchor coordinate
policies, migration `0539_vol_surface_otc_coordinates.sql`). They govern the model,
solver policy, optional sticky-moneyness transport wing rule
(`model_continuation_v1` or `refuse`, nullable with zero backfill on pre-0473
rows), static-arbitrage check policy (`report` or `refuse`, required on
`smile_svi_raw_v1` and required as `refuse` whenever off-anchor strike or time
interpolation is enabled, nullable with zero backfill on pre-0525 quadratic
rows), optional off-anchor coordinate policies (`strike_interpolation_policy`,
`strike_extrapolation_policy`, `time_interpolation_policy`, nullable with zero
backfill on pre-0539 rows), default volatility shock (`absolute` `(0, 1)` or
`relative` `(0, 0.5)`, exact half-divisible) and certified per-product valuation
surface binding independently of trade visibility:

- **Permissions (no `ReadTrades`).** Reading published definitions, shock
  defaults and product bindings requires `ReadMarketData` (drafts are visible to
  `WriteMarketDefinitions` and `SealMarketDefinitions`). Saving definition drafts
  requires `WriteMarketDefinitions`. Publishing a definition version with its
  required initial `absolute` or `relative` default shock and recording certified
  product binding revisions require `SealMarketDefinitions`. D551 uses
  `WriteMarketDefinitions` for dated shock-default revisions, including recovery.
- **Immutable versions, mutable dated shock defaults.** Each definition version
  pins one exact `futures_option_products` row, one supported vol model
  (`smile_quadratic_log_moneyness_v1` or `smile_svi_raw_v1`), the solver policy
  matching the product's exercise style (`american_futures_option_crr_v1` for
  American, `european_futures_option_black76_v1` for European), an optional
  explicit `transport_wing_rule` (`model_continuation_v1` or `refuse`; when
  `NULL`, sticky-strike valuation still runs while `sticky_moneyness_model_v1`
  refuses with `vol_dynamics_wing_rule_missing`), an explicit nullable
  `arbitrage_policy` (`report` or `refuse`; required on `smile_svi_raw_v1`
  where omission refuses with `vol_arbitrage_policy_required`, optional on
  quadratic definitions with zero synthetic backfill on pre-0525 rows), and
  optional off-anchor coordinate policies (`strike_interpolation_policy` in
  `none` | `total_variance_linear_v1` | `residual_cubic_spline_v1`,
  `strike_extrapolation_policy` in `refuse` | `flat_variance_v1` |
  `model_continuation_v1` required when strike interpolation is active and
  forbidden otherwise, and `time_interpolation_policy` in `none` |
  `total_variance_linear_v1` requiring an explicit strike interpolation policy
  and `arbitrage_policy = 'refuse'`; zero backfill on pre-0539 rows).
  Publishing requires an explicit positive, half-divisible `absolute` or
  `relative` default volatility shock (at most 18 fractional digits,
  canonicalized). Subsequent shock changes append dated revisions (`effectiveAt`,
  `reason`, D238 request-id idempotency, D375 knowledge cutoffs) without minting
  a new definition version.
- **Certified per-product valuation bindings (D514).** Each listed option product
  can be bound to one published `(definition_id, definition_version)` of the same
  product through dated immutable revisions (`effectiveAt`, `reason`, D238
  request-id replay/conflict and head-based same-fact idempotency, D375 knowledge
  cutoffs). Unbound products receive no default binding and are refused
  (`vol_surface_binding_missing`) when a caller opts into `vol_surface_bound_v1`.
  Retained portfolio risk jobs pin exact `(binding_id, definition_id, definition_version, surface_revision_id)`
  rows in `risk.job_vol_surfaces` at admission and read only those pinned
  revisions in `openetrm_risk_worker` via `risk.read_job_vol_surfaces(job_id, token)`.
- **Endpoints.** `GET /api/vol-surface-definitions`,
  `POST /api/vol-surface-definitions/save`, `POST /api/vol-surface-definitions/publish`,
  `POST /api/vol-surface-shock-defaults/{setup,read,history,record,status}`,
  `POST /api/vol-surface-bindings/{setup,read,history,record,status}`, and
  `POST /api/vol-surfaces/coordinate` (requires `ReadMarketData` + `ReadTrades`).
- **Shared tables and readable labels.** The definition library, each published
  definition's shock revision history, the **Product bindings** table and each
  product's binding revision history render in the shared filterable table
  (`data-grid.ts`) with readable model, solver-policy, transport-wing-rule,
  arbitrage-policy and volatility-point labels rather than raw implementation
  identifiers.
- **Populated upgrade continuity.** Migrations `0465_vol_surface_definitions.sql`,
  `0466_vol_surface_bindings.sql`, `0470_vol_surface_shocks.sql`,
  `0473_vol_surface_sticky_moneyness.sql` and
  `0525_vol_surface_svi_and_arbitrage.sql` fabricate no synthetic definitions,
  defaults, wing rules, arbitrage policies or bindings and add zero new `xid8`
  columns. Pre-0465 stored revisions remain immutable legacy history labeled
  explicitly as legacy on read, pre-0473 definitions keep
  `transport_wing_rule = NULL`, and pre-0525 quadratic definitions keep
  `arbitrage_policy = NULL` with byte-identical D238 save replay digests;
  preview seeding publishes explicit synthetic demo definitions separately.

## The page

**Vol surfaces** is a page in the Markets group of the sidebar. It is listed for a
person holding `ReadMarketData` and `ReadTrades`. It reads at the close (or working
snapshot) and knowledge context selected in the shared header, and has:

- a header naming that close by its session and business day, for example
  *Houston EOD · Fri, Oct 16, 2026*, or a working snapshot by its instant, with the
  vol model shown read-only and a link to **Surface definitions**;
- a shelf of product cards, one per `futures_option_products` row of the reference
  data in force at the context, each saying **Calibrated here** (with its fitted
  expiries and series), **Latest ·** the newest close it is calibrated at, or **Not
  calibrated yet**. Products calibrated here come first. A search box narrows the
  cards through the catalog's own search, and **More products** reads the next page.
  Nothing is chosen for the person;
- a **Term structure** card: the fitted volatility at the money by expiry, drawn
  from each fit's stored level and broken where an expiry is not fitted, over a
  card per expiry with its level, slope, fit points and residual, or why it is
  not fitted. A point or a card brings that expiry's smile into view;
- an explicit **Surface definition** selector listing the product's published
  definitions with their active default volatility shock at the selected close
  (nothing is selected silently); calibrating without choosing one refuses locally
  and submits nothing. When multiple calibrated definitions (including legacy)
  exist at the same close and no definition is selected, the read returns explicit
  `definitionRequired` (`ambiguous: true`) and prompts for a selection;
- where a fit is offered at a working snapshot, a **One day counted on** choice
  of clock with nothing chosen for the person; calibrating without one asks for it;
- in the selected series' readout, **Open chain**, which opens the series' row
  on [Options](futures-options.md#reads-and-entry-points);
- for the chosen product, its calibration state (naming the definition version,
  pinned default shock revision, legacy status where applicable, or revised-input
  / updated-default notices) with *Recalibrate* where allowed, and **Calibrated at**:
  a chip per close the product has a surface at, newest first (disambiguated by
  definition or *Legacy* whenever multiple surfaces share a close);
- a legend for rich/cheap.

A surface belongs to the close it was fitted at, so the page never shows another
close's surface in place of the selected one. When the selected close has none, a
panel says so and offers *Calibrate at* that close to a person who may fit, and
*Open* the newest close this product is calibrated at. Opening a close, from that
panel or from a chip, asks first (D361): switching chooses it in the header's As of
control, so every page reads it, and a recorded close can instead open in a separate
window on the same product, leaving this one where it is. A close of another session is not switched to
for the person (D334): the page names the session to choose in the header. A
replaced close is history, and a historical view offers only its own business day;
the page says so rather than moving.

A fitted surface is drawn three ways, linked so that hovering or focusing a series
in one view highlights it in the others and in a shared readout (series, right,
strike, log-moneyness, market, fitted and rich/cheap). Where the series has
analytics, the readout adds its vega and relative vega at six significant
figures; the selected series' readout on Options shows its value and Greeks the
same way. The backend's exact decimal text is unchanged, and the chain's grid
keeps four significant figures:

- **Heat map.** Rows are expiries, columns are the backend's strike axis, and each
  strike's cell is split into call and put. Cells are coloured on a diverging
  rich/cheap scale centred on zero. A cell with no rich/cheap states its reason; a
  strike with no listed series at an expiry is drawn as not listed, which is a
  different state from a data gap. Arrow keys move between listed cells.
- **3D surface.** Project-owned canvas code with no 3D library. Each fitted expiry's
  grid is a row of the mesh, coloured by volatility level; the straight panels
  between expiries are a visual join, not a fit, and the legend says so. Market
  volatilities sit on stalks from the smile, coloured rich or cheap. Drag or the
  arrow keys rotate the view, and a reset returns it to the default angle.
  A rich/cheap of exactly zero is shown as "On the smile", in a neutral colour, in
  every view.
- **Smiles.** One chart per expiry: the fitted grid as a line, the market
  volatilities as points shaped by right, and rich/cheap as bars. Each header states
  the RMS and largest absolute residual and the number of fit points.

The page maps values to pixels, colours and text only. It does not fit,
interpolate, compute moneyness or compute rich/cheap. Wire values are decimal
fractions as the solver returns them (0.012 is 1.2 volatility points) and are
serialized as exact decimal text; the page shows them in volatility points to two
decimals, rounding half to even.

An option trade's Details in the Blotter and the option ticket, once a series is
chosen, link to **Volatility surface**. The link opens the page on that option's
product through the same page change as the sidebar: it reads at the applied
context, and unsaved ticket entries are asked about first. The Blotter's own window
and a trade's own window offer no link, since the page lives in the main window.

## The vol model

The vol model is an explicit input of every fit and read. The response echoes it,
every stored revision records it, and an unknown model is refused with
`vol_model_unknown`; nothing selects a model implicitly. The contract
(`IVolModel` in `OpenEtrm.MarketData`) has an identifier, a fit of one expiry's
points, shockable model parameters and an evaluation of fitted parameters. Two models ship: `smile_quadratic_log_moneyness_v1` and `smile_svi_raw_v1` (D559).

- **Coordinate.** k = ln(K / F), with F the expiry's underlying futures settlement
  from the same snapshot. Different expiries may have different underlyings.
- **Quadratic smile (`smile_quadratic_log_moneyness_v1`).**
  σ̂(k) = a + b·k + c·k², fitted per expiry by ordinary least squares with equal
  weights. The 3×3 normal equations are solved by Gaussian elimination with
  partial pivoting in `LatticeDecimal` (30 fractional digits, half-even, with
  the project's own `ln` and `sqrt`). No numerical library is used.
- **Raw SVI smile (`smile_svi_raw_v1`, D559).** Total implied variance
  `w(k) = a + b·(ρ·(k − m) + sqrt((k − m)² + σ²))` with
  `σ̂(k) = sqrt(w(k) / T)` in `LatticeDecimal`, subject to `b ≥ 0`, `|ρ| < 1`,
  `σ > 0`, `a + b·σ·sqrt(1 − ρ²) > 0`, and `T > 0`. Fitted deterministically
  per expiry via the Zeliade/Gatheral quasi-explicit inner solve over a fixed
  `(m, σ)` grid (including flat-smile `b = 0` and linearized boundary
  candidates) followed by bounded Gauss–Newton refinement weighted in
  volatility space. Every fitted slice retains `atTheMoneyVolatility` (`σ̂(0)`).
- **Fit points.** Each strike contributes at most one point: the out-of-the-money
  right's solved volatility (the put below F, the call at or above F). An
  in-the-money series is never substituted for an out-of-the-money one that did not
  solve.
- **Minimum data.** An expiry needs at least five distinct fitted strikes, with at
  least one below F and one at or above it (and strictly positive `yearFraction`
  for Raw SVI). Otherwise, or when its underlying has no settlement, the expiry
  is `vol_fit_insufficient_strikes` and has no fitted smile.
- **Positivity.** A smile that is zero or below at any fitted strike, or at its
  vertex when the vertex lies inside the fitted range (or whose minimum total
  variance `a + b·σ·sqrt(1 − ρ²) ≤ 0` on Raw SVI), makes the expiry
  `vol_fit_nonpositive`.
- **Quality.** A fitted expiry reports its parameters, point count, RMS residual and
  largest absolute residual.
- **Grid.** The response gives σ̂ at each strike from the lowest to the highest
  fitted strike in steps of the product's `strike_interval`, ending on the highest
  fitted strike. Nothing is extrapolated beyond the outermost fitted strikes, and
  there is no interpolation in time.

A gap expiry keeps its series and their market volatilities; the page shows it as a
labelled gap.

An expiry whose every series is at or past its expiry is `option_expired`, whatever
its underlying settlement. Its series stay listed, but its strikes are not on the
strike axis, and the page leaves it out of the heat map, the 3D surface and the
smiles, naming it once as expired. Months that have lapsed therefore never widen
the axis or add rows.

## Server-defined surface coordinates (D423)

The 3D mesh consumes a separate projection of the retained fit. No coordinate is
computed from current prices, current time or a series' market volatility.
`POST /api/vol-surfaces/axes` takes the same context, product, model and optional
exact definition selection as the surface read. It returns the available axis
policies and their named presets, with `initialAxis` explicitly offered as
`log_moneyness_v1`. The page displays that selection and its preset points before
sending them explicitly in a surface read. The metadata operation calculates no
surface nodes. Each fitted read returns the same policies in `surface.projection`.

| Axis id | Coordinate | Named preset |
| --- | --- | --- |
| `strike_v1` | Absolute underlying strike, in the underlying futures product's exact quote unit | Listed strikes: the retained union of live listed strikes |
| `log_moneyness_v1` | k = ln(K/F) | −0.10 to +0.10 by 0.01, including both ends |
| `quick_delta_v1` | Call quick delta N(−k / (σ̂(k)√T)) | 10P, 25P, ATM, 25C, 10C: 0.90, 0.75, 0.50, 0.25, 0.10, in strike order |

Put quick delta is call quick delta minus one. ATM is at the money forward:
call quick delta 0.50 and k = 0. This is a display coordinate, distinct from the
American option model's finite-difference delta stored in series analytics.
Every label and unit, including custom point labels, is supplied by the server.

Every live expiry retains `yearFraction`: the exact
`AmericanFuturesOptionModel.YearFraction` under the fit's option policy at its
valuation instant. It also retains the existing `daysToExpiry`. The depth axis
uses that year fraction, in years; height is fitted annualized volatility. The
server supplies all three axes' labels, units and tick values/labels.

`points` is a required array of exact decimal strings, between 1 and 501 entries.
A missing or empty list, nondecimal or nonstring value, duplicate numeric value
(including `0.5` and `0.50`), nonpositive strike, or delta outside (0,1) raises
`vol_axis_points`. An unknown or missing axis raises `vol_axis_unknown` when
points are otherwise valid. Points are ordered by strike: ascending for strike
and k, descending for call quick delta. The server declares quick delta
`reversed` so strike order runs left to right. Their canonical value is their point id.

For each explicit point, each fitted expiry supplies `nodes`: `pointId`,
`axisValue`, `label`, `logMoneyness`, implied `strike`, `fitted`, `covered` and a
structured `reason` (`code`, `message`) when uncovered. A node outside the fitted
range has no fitted volatility; its k and implied strike remain available where
the numerical range permits them. No expiry without a fit gets a mesh row. The
renderer joins consecutive point ids only when all four corners are covered and
the expiry rows are neighbours. It never joins across an uncovered point or a
gap expiry. Each listed series also carries `axisValue`, evaluated with the
fitted smile at its own k, so a market-volatility stalk stands at the surface's
coordinate. A listed series outside the fitted range has no stalk coordinate.

For a target call quick delta, put z = N⁻¹(Δq). With quadratic
σ̂(k) = A + Bk + Ck², solve:

```text
(z√T C) k² + (1 + z√T B) k + z√T A = 0
```

The selected root is continuous with −z√T A/(1 + z√T B) as C tends to zero.
A rationalized evaluation avoids cancellation. A vanished linear denominator
has no finite branch and does not select the other root. For `smile_svi_raw_v1`
and other non-quadratic smiles, Quick Delta scans a deterministic probe grid
within the inclusive fitted range `[k_min, k_max]` (64 uniform subintervals plus
fitted grid strikes and SVI `m`/vertex landmarks), bisects sign-change brackets
in `LatticeDecimal` to the `10⁻²⁰` delta residual tolerance, and reports
`vol_axis_ambiguous_root` rather than silently selecting a root if a
non-monotonic wing produces multiple roots. In all models, the result must
reproduce its target delta within the stated tolerance and must lie inside the
retained fit grid's inclusive bounds. Extrapolation is prohibited.

`vol_surface_axes_decimal_v1` uses the project's 30-place, half-even
`LatticeDecimal` arithmetic and a delta residual tolerance of 10⁻²⁰.
`normal_decimal_taylor_bisection_v1` evaluates the normal integral by a
project-owned Taylor series with 90 fractional digits and rounds once to 30;
its inverse bisects the wide integral to a 30-place root. Normal tails beyond
12 standard deviations round to zero/one (omitted probability below 2×10⁻³³).
The retained plot inputs and returned projection identify both implementations.
Independent reference, symmetry, inverse-grid, tail and branch checks accompany
them; no external numerical dependency is added.

| Code | Meaning |
| --- | --- |
| `vol_axis_inputs_missing` | A stored fit lacks its own year fraction, forward, fitted range, unit or supported policy/implementation pin; current data is never substituted |
| `vol_axis_outside_fit` | This point lies outside an expiry's inclusive fitted range |
| `vol_axis_no_real_root` | The smile has no real quick-delta root inside the fitted range on the selected branch |
| `vol_axis_ambiguous_root` | Multiple distinct quick-delta roots exist inside the fitted range for a non-monotonic smile |
| `vol_axis_root_range` | That root exceeds the supported decimal range |
| `vol_axis_nonpositive_volatility` | The fitted volatility is not positive at the selected root |
| `vol_axis_invalid_root` | The selected root fails the quick-delta residual tolerance |

Coverage codes are per-node gaps, visible on hover and keyboard focus, rather
than a request failure. Missing retained inputs are a structured request error.
Older revisions remain immutable. Metadata discovery exposes an explicit refit
recovery state; migration `0360_vol_surface_axis_inputs.sql` compares refits
within the same retained plot-input policy so a new-policy fit records a new
revision without weakening same-policy determinism or request-id replay.

The sample retains every original strike and all 564 original settlements,
pinned by an independent digest regression. Six additional wing strikes per
expiry use `synthetic_flat_wings_v1`: the existing Black-76 premium generator
and clearing rounding with flatter, explicitly synthetic wing volatilities.
The original high-curvature synthetic smile has no 10-delta roots at several
expiries, so extending it unchanged cannot establish coverage. Added wings
change the fitted smiles and rich/cheap, but no old settlement. The inventory
of affected consumers is recorded in [fixture impact](vol-surface-fixture-impact.md).

## Market volatilities and rich/cheap

Each listed series is calibrated by the same calibration option valuation uses, under
the stated option policy and so by the model of the product's exercise style:
`american_futures_option_crr_v1` for an American product and
`european_futures_option_black76_v1` for a European one (D449). It reads the frame's
`daily_settlement` option and underlying observations and the currency's
payment-discount selection. A series'
outcome is `solved`, `at_intrinsic` (the intrinsic fallback, so no volatility) or the
calibration's error code, such as `option_settlement_missing` or `option_expired`.
Every listed series of the product is shown, a series at or past its expiry with
`option_expired`. Only solved series have a market volatility.

**Rich/cheap is market minus fit**, for every solved series of a fitted expiry, both
rights: its market volatility minus σ̂ at its strike. An in-the-money series'
rich/cheap therefore shows how far it sits from the out-of-the-money smile. A
positive value is rich and a negative one cheap.

The exchange example's settlements come from a synthetic smile in log-moneyness and
time to expiry, with fixed synthetic offsets on eight out-of-the-money series so that
both products show rich and cheap points. Each product lists five expiries of thirteen
strikes, each as a call and a put: 130 series for LO, and 131 for ON, which also keeps
its existing deep in-the-money call that settles at intrinsic. None of these values
is a market level.

## Option analytics

D408. The fit also values every calibrated series and stores, per unit of quote,
its `value` and four sensitivities: `delta` per 1.00 of the underlying futures
price, `gamma` per 1.00 squared, `vega` per volatility point and `theta` for one
calendar day, later minus earlier. Each is `{value, missing}`: an exact decimal,
or the code of why there is none. `priceBump` is the nominal futures bump used.

- **Route.** Each expiry's solved series are one-contract holdings in one
  prepared portfolio, valued by ordinary instrument PV under the shared layers
  through the common finite-difference sampler. Price, volatility and clock are
  sampled separately, so a refused sample leaves only its own measures missing.
- **Selection.** A fit states `{policy, bump, volatilityBump,
  volatilityBumpBasis, clock}`: policy `option_sensitivities_layers_v1`; `bump`
  as a trading P&L report states its factor bump (`ticks`, `priceSteps`,
  `absoluteTolerance`, `deltaRelativeTolerance`, `gammaRelativeTolerance`);
  `volatilityBump` and `volatilityBumpBasis` (`absolute` or `relative`) matching
  the selected published surface definition's active default shock revision at
  the frame's valuation instant and captured context (D513, D518); and `clock`,
  null at a recorded close and one of the offered clock rules at a working
  snapshot. When an explicit published surface definition is selected, the read
  returns `sensitivities.offered`, `clocks` and `clockRequired` for the page to
  send back; nothing is filled in.
- **What the surface states.** `sensitivities` on the surface echoes the
  selection with `clockSource` (`close_convention` or `request`), `clockZone`
  and `dayTo`, the instant theta's day runs to, and `surfaceDefinition` /
  `shockDefault` identify the pinned definition version and shock-default
  revision. Each series also has `inTheMoney`, and each expiry
  `atTheMoneyStrike` (the listed strike nearest the underlying settlement, the
  higher of two equally near) and `daysToExpiry` (the model's own year fraction
  as days).
- **Missing codes.** `option_at_intrinsic`, `sensitivity_unstable`,
  `option_sensitivity_clock`, `valuation_time_coverage`, or the code a refused
  sample raised. A series that did not calibrate has no analytics. A pinned
  clock the worker cannot count a day on selects no day: the surface is still
  fitted and its thetas are missing.
- **Inputs.** The discount-curve points the one-day roll read are recorded with
  the fit's other observations, so a revision of one flags the stored surface.
- **Work.** A solved series costs about 17 tree prices beyond its calibration:
  a base value, six samples on each of the price and volatility axes (half,
  whole and double bumps), a base for each of the three sampled requests and
  the day's sample. The expiries are valued in parallel.
- **Identity.** A refit is compared with the latest revision of the same
  location, surface definition version, shock-default revision and stated
  selection (migrations `0341_vol_surface_sensitivities.sql` and
  `0465_vol_surface_definitions.sql`). Recording a new dated shock default and
  recalibrating records a new revision rather than `vol_surface_nondeterministic`.

These are the option model's own figures for the [Options page](futures-options.md#reads-and-entry-points).
They enter no Risk, VaR or P&L report.

## Stored revisions

A surface is stored as an immutable, bitemporal revision (migration
`0186_vol_surfaces.sql`; extended by `0465_vol_surface_definitions.sql`):

- **Business key.** The exact product version (reference catalog, reference revision
  and code, by foreign key), the settlement business date, the vol model, and
  (for post-0465 revisions) the exact published `(surface_definition_id,
  surface_definition_version)`. Pre-0465 revisions retain null definition and
  shock-default columns as immutable legacy history.
- **Location (D356, migration `0212_vol_surface_closes.sql`).** The recorded close the
  surface was fitted at (`close_id`, by foreign key to `market_data.market_closes`,
  which names its session and business day), or none for a working snapshot, and the
  valuation instant. A frame id is session-scoped (each sign-in sees a close under
  its own alias), so it is kept only as provenance and never locates a surface. A
  recorded close must be a close at the revision's valuation instant that pins every
  input of the revision. Working snapshots of one instant can pin different
  observations, so a read or fit-job status also takes the frame's pins: a revision
  is the frame's only when every input is one of them.
- **Business time.** The settlement business date (`effective_on`). For visibility
  it is the start of that UTC date, the date convention of trading contexts.
- **Knowledge time.** The trading publication protocol: each new revision takes the
  next `trading.publications` order, and its knowledge time is that publication's
  commit, certified into `trading.knowledge_receipts` by a later context capture.
  Reads use `security.trading_visible(catalog_id, publication_order, effective_at)`.
  No separate clock or client-supplied time is used, and a revision just recorded
  states no `knownFrom` until a capture certifies it.
- **Contents.** The resolved frame identity, the frame's valuation instant
  (`valuation_at`), the exact observation revisions the calibration consumed
  (`trading.vol_surface_inputs`), the pinned published surface definition version
  and shock-default revision (`surface_definition_id`, `surface_definition_version`,
  `shock_default_id`, all non-null on post-0465 fits), the solver policy, the
  surface as JSON and a digest. The solver policy is the one of the product's
  exercise style: the table admits the two ids, and the recording accepts for a
  product only its own (migration 0398). The `market_data.guard_knowledge_receipt()`
  trigger refuses updates and deletes.
  - The pinned observations are every observation the calibration read: each
    series' option settlement, its underlying futures settlement, and the
    discount-curve points behind each series' discount factor to expiry.
  - The valuation instant is an input because time to expiry runs from it.
  - The digest (`content_sha256`) is the worker's SHA-256 of its canonical
    serialization of the surface. The content is stored as `jsonb`, so the digest
    is not a digest of the stored or returned bytes. Recording compares it, with
    the content, to decide whether a refit reproduced the stored surface.

Recording follows D238:

- A request identity returns its first outcome; the same identity with different
  contents is refused with `vol_surface_input`.
- The inputs of a revision are its valuation instant, its pinned observations and
  its pinned surface definition and shock-default revision. If the key's latest
  revision at the same close (or working snapshot) and valuation instant has the
  same inputs, sensitivity selection, retained plot-input policy and content, it
  is returned and nothing new is stored. The same inputs under those same policies
  with different content are refused with `vol_surface_nondeterministic`. An
  explicit new plot-input policy or a newer shock-default revision records a new
  revision while preserving the old one.
- Different inputs, for example after a settlement or a discount-curve point is
  revised, or a fit at another valuation instant, record a new revision with its
  own knowledge time. Earlier revisions stay readable at earlier
  cutoffs.

A read returns the latest revision of the key at the context's close (or working
snapshot) and valuation instant, whose inputs the frame pins, visible at the bound
context, ordered by publication order, never by row order. When `surfaceDefinition`
is omitted and more than one distinct definition identity (including legacy) exists
at that location, the database raises `vol_surface_definition_ambiguous` rather
than choosing arbitrarily. It never falls back to another date, another session's
close, the close a newer one replaced, another instant of the day or another model.
It also states whether any pinned observation, settlement or discount-curve point,
has a newer revision known at that context (`inputsRevised`); the read never refits.

`inputsRevised` comes from `security.vol_surface_inputs_revised`. A newer revision
is another observation of the same source fact (definition revision, series,
source, source event, role and observation instant) with a later knowledge event,
visible at the bound context exactly as the context's market reads are.

Since migration `0544` the function runs under a generic plan and finds the later
revisions of the pinned observations before it asks for knowledge visibility,
once for each. Before it, the statement was planned for its literal catalog. When
the planner statistics of `market_data.observations` and
`market_data.knowledge_events` had been gathered before that catalog's rows were
loaded, each table was estimated at one row and the joins ran as nested
catalog-wide scans: the read of the example's 138-input surface outlasted the
15 s request limit and returned `503 request_cancelled`. Autoanalyze removes that
state once it has run on the loaded tables; the read no longer depends on it.
See [verification](verification.md#stored-surface-revised-input-read--2026-12-16).

## Fit jobs

A fit is a background job of kind `vol_surface_fit_v1` on the retained risk-job
queue (`risk.jobs`), next to portfolio risk, under the same lease, attempt,
cancellation and security-generation rules (migrations `0187_vol_surface_jobs.sql`
and `0465_vol_surface_definitions.sql`). There is no separate queue, service or
cache.

- **`POST /api/vol-surfaces/fit`** takes `{requestId, snapshotId, product, model,
  surfaceDefinition, sensitivities}` and returns `{jobId, state}`.
  `surfaceDefinition` (`{id, version}`) is required and must name a published
  definition version visible at the captured context whose product, model and
  solver policy match. `sensitivities` states the
  [option analytics](#option-analytics) selection in full, with `volatilityBump`
  and `volatilityBumpBasis` matching the active shock-default revision
  unconditionally (refused with
  `vol_surface_shock_default_mismatch`, `option_sensitivity_policy` or
  `request_format` when absent, mismatched or unsupported). Admission runs only
  over working data, at the context captured for the working frame; the submit
  operation itself refuses a context not captured from current knowledge with
  `historical_read_only`. It holds a share lock on the catalog's knowledge clock,
  so a later certification waits for the submit to commit rather than superseding
  its context first. Admission pins the frame, the exact product version, the
  business date, the model, the solver policy, the exact published surface
  definition version, the active shock-default revision, the engine version and
  the actor.
- The same request identity returns its first job (D238): `risk.vol_surface_fit_replay`
  and `risk.submit_vol_surface_fit` resolve exact retries before checking current
  active-shock freshness, so an unconfirmed submission retried after a newer shock
  revision still returns its original job, while a conflicting payload returns
  `409 risk_job_conflict` and a fresh submission using a superseded shock refuses
  with `vol_surface_shock_default_stale`. A queued or running job of the same
  person for the same key and pinned frame is returned instead of a second one.
  Native admission rechecks all three required authorities before returning,
  including after an advisory-lock wait. An expired token refuses with
  `risk_job_denied` and records no reuse alias (migration `0188`).
- A risk worker claims the job, rechecks the actor's authority and verifies the
  pinned definition version and shock-default revision through the attempt-fenced
  `risk.read_vol_surface_fit_definition`, reads the pinned inputs, fits, and
  records the revision in the transaction that completes the job. Both the worker
  fenced reader and completion verify the attempt's lease, current actor authority
  and security generation, and completion unconditionally verifies that the
  recorded surface's `volatilityBump` matches the pinned shock default. A lost
  lease or lost authority records nothing. A worker build claims only jobs
  admitted under its own engine version.
- A fit that fails records nothing and finishes the job `failed` with its code.
  Deterministic refusals at completion (`vol_surface_nondeterministic`,
  `vol_surface_input` and others) fail the job rather than being retried.
- The completed job records its measures: series, solved series and elapsed
  milliseconds. No runtime budget is enforced.
- The Risk page's job list reads portfolio risk jobs by their convention, so fit jobs
  do not appear there.

On `master`, a fit can be requested from the page or through the same operation.
Scheduled close-triggered fitting is also merged via PR #466
([D521](#scheduled-close-triggered-fitting-d521)); it runs only for explicitly
enrolled sessions and definitions.

## Reading

**`POST /api/vol-surfaces/read`** takes `{context, product, model, axis, points}`
and optionally `surfaceDefinition: {id, version}`, where `context` is the trading
read context the option operations use (`snapshotId`, convention
`futures_option_premium_v1`, `knowledgeMode` and, for a historical view,
`contextId`). It returns `snapshotId`, `model`, `solverPolicy`, `state` (`fitted`,
`notFitted` or `definitionRequired`), `ambiguous`, `legacy`, `surfaceDefinition`,
`shockDefault`, `definitions` (published definitions for the product with their
active shock defaults at the context), `selectedDefinition`, the `revision`
(`id`, `knownFrom`, `actor`, `inputsRevised`), the caller's newest fit `job` for
the key (`id`, `state`, `errorCode`), `canFit`, `sensitivities` (`offered` when a
published definition with an active shock default is selected) and the `surface`.
The business date is always the context's own; the database refuses any other date
with `vol_surface_context`. When `surfaceDefinition` is omitted and more than one
definition identity exists at the close, `VolSurfaceStore.Read` and `Axes` probe
inside a PostgreSQL `SAVEPOINT` and return `state: "definitionRequired"`,
`ambiguous: true` (`surface: null`, `job: null`) with `definitions` populated;
option chain/strategy callers (`VolSurfaceStore.Surface`) propagate HTTP 422
`vol_surface_definition_ambiguous`. The close and instant are those of the
context's frame. A replaced close stays readable as history and reads its own
surface; the header never offers it, and a fit there is new work, refused with
`close_replaced` (D334).

**`POST /api/vol-surfaces/library`** takes `{context, model, offset}` and,
optionally, `product` and `surfaceDefinition: {id, version}`. It lists, newest
business date first, the latest revision of each product (and definition identity)
at each close (or working snapshot) and instant on or before the context's
business date and known at its cutoff: `revision`, `product`, `productName`,
`closeId`, `businessDate`, `valuationAt`, `knownFrom`, `close` (`session`,
`businessDate`, `inForce`, or null for a working snapshot), `here`, `legacy`,
`surfaceDefinition`, `shockDefault`, and `expiries`, `fittedExpiries` and `series`
counts. `here` marks the surface a read at the context's own close, instant and
pins returns; those rows come first, so a page shows them whatever the library's
size. A surface whose close the reader cannot see is left out. Pages hold 48
surfaces; `hasMore` says whether more follow. It also returns `canFit`. The page
reads it whole for the cards, and per product (filtered by the selected definition
when one is chosen) for the chips.

## Permissions

| Operation | Needs |
| --- | --- |
| Read published surface definitions, shock defaults and product bindings, and **Surface definitions** | `ReadMarketData` (no `ReadTrades`) |
| Read draft surface definitions | `ReadMarketData` plus `WriteMarketDefinitions` or `SealMarketDefinitions` (no `ReadTrades`) |
| Save a surface definition draft | `WriteMarketDefinitions` (no `ReadTrades`) |
| Publish a surface definition (with initial default shock) and record certified product binding revisions | `SealMarketDefinitions` (no `ReadTrades`, current human write context) |
| Record dated shock-default revisions and recover commands (D551) | `WriteMarketDefinitions` (no `ReadTrades`, current human write context) |
| Read a stored surface, and **Vol surfaces** | `ReadMarketData` and `ReadTrades` |
| Submit a fit job | `PublishMarketData`, `ReadTrades` and `ReadMarketData`, in the current workspace |
| Run and record a fit (worker, as the job's actor) | the same three, rechecked under live attempt lease before the fit and at completion |
| Read pinned surfaces for a retained `vol_surface_bound_v1` risk job (worker) | live attempt lease plus current `RunScenario`, `ReadMarketData` and `ReadTrades` for the job's actor (via `risk.read_job_vol_surfaces`, zero direct table grants) |

Reading stored surfaces needs `ReadTrades` because revisions ride the trading
visibility protocol. Fitting needs `ReadTrades` because the currency's discount
default is read through a trading read. A historical context is refused with
`historical_read_only`. Autonomous agent principals are refused at admission,
and agents cannot execute fits, enroll close sweeps or record product bindings;
under [D550](decisions.md#d550--vol-surfaces-surface-definitions-and-options-are-open-to-the-assistant),
the workspace assistant can read **Vol surfaces** and **Surface definitions**
and propose fits or draft definitions for explicit human approval (subject to
installation D549 page settings).

## States and errors

The page states:

- **No option products** at the context, **no product matches** a search, or
  **choose an option product**.
- **Reading the surface…**
- **Multiple surfaces calibrated at** the close (`definitionRequired`), prompting
  the person to choose an explicit published surface definition above.
- **Not calibrated at** the close, with *Calibrate at* that close for a person who
  may fit in the current workspace, and *Open* the newest close the product is
  calibrated at. Others see that calibrating needs Publish market data and Read
  trades; a historical view says to calibrate in the current workspace.
- **Calibrating at** the close, queued or running, checking back every 1.5 seconds
  while the page is shown. A hidden page sends no reads and reads at once when shown
  again. When the job finishes, the product's chips and the cards are read again.
  In a current view, a newly completed job gets one fresh surface read before the
  final result is shown: completion can follow the preceding read's knowledge
  cutoff. This stays within the selected product and context; historical cutoffs
  remain pinned, and a fresh read that still has no surface stays not calibrated.
- **Calibrated at** the close, with its definition version, default shock revision
  and knowledge time, plus **Legacy surface (pre-definition)** where applicable,
  **Active default shock updated** when a newer shock revision exists, or
  **Inputs revised after this fit** with *Recalibrate*. A failed or cancelled last
  job is shown with its code.
- **Each gap expiry** names its reason, and each cell without rich/cheap names its
  series' outcome.
- **A structured error**, for example a product that the context's reference data
  does not list, which is named rather than replaced by another product or by none.

A calibration request whose outcome is unknown keeps its request identity, and
*Retry the calibration request* sends the same request; no fresh calibration is
offered meanwhile.

Request-level codes:

| Code | Meaning |
| --- | --- |
| `vol_model_unknown` | The model is not a supported vol model |
| `vol_surface_definition` | Invalid surface definition code, name, version, model, `transportWingRule`, `arbitragePolicy` or exercise-style/solver-policy pairing |
| `vol_arbitrage_policy_required` | A `smile_svi_raw_v1` surface definition omitted its required explicit `arbitragePolicy` (`report` or `refuse`) |
| `vol_surface_arbitrage_refused` | Under `arbitragePolicy = 'refuse'`, a fit detected one or more static-arbitrage violations, or a pricing/worker read encountered a surface without a verified clean `refuse` arbitrage receipt (`status = 'clean'`, `violationCount = 0`, `violations = []`) |
| `vol_surface_definition_required` | A fit or selection omitted or malformed the required published surface definition identity |
| `vol_surface_definition_source` | The referenced surface definition version is unknown, unpublished (draft) or not visible at the context |
| `vol_surface_definition_mismatch` | The selected surface definition does not match the product, model or solver policy |
| `vol_surface_definition_ambiguous` | Multiple distinct surface definition identities (including legacy) exist at the close and `surfaceDefinition` was omitted |
| `vol_surface_shock_default` | Invalid volatility shock default basis, precision, positivity, half-step divisibility or revision time |
| `vol_surface_shock_default_required` | Publishing a surface definition or fitting without an active default volatility shock |
| `vol_surface_shock_default_mismatch` | The fit's `sensitivities.volatilityBump` or `volatilityBumpBasis` does not match the definition's active default shock |
| `vol_surface_shock_default_stale` | A fresh fit referenced a superseded shock-default revision or a shock revision expected a stale head |
| `vol_surface_binding_missing` | Opt-in `vol_surface_bound_v1` valuation encountered a listed option product with no active certified surface binding at `(context, valuationAt)` |
| `vol_surface_missing` | A bound option product has no fitted surface revision for its bound definition at the close |
| `vol_surface_solver_policy` | The option valuation numerical policy does not match the bound surface's `solverPolicy` (for example Leisen-Reimer against a CRR surface) |
| `vol_surface_stale` | The bound surface's inputs were revised after fitting, its observation pins or valuation instant drifted, a series is missing/duplicated, or its underlying futures, settlement or discount factor drifted |
| `vol_surface_binding_source` / `vol_surface_binding_stale` / `vol_surface_binding_time` / `vol_surface_binding_request_conflict` | Product binding target is unpublished or cross-product, `expectedRevision` is stale, `effectiveAt` violates monotonicity, or a `requestId` was reused with conflicting content |
| `vol_dynamics` | A request names no option volatility dynamics where the choice applies, trading P&L's option volatility attribution names none, or a saved risk definition save names none; or a request names one other than `sticky_strike_v1` or `sticky_moneyness_model_v1` |
| `vol_dynamics_policy` | Option volatility dynamics stated where the choice does not apply (no bound surface in the books, listed options at held volatilities, or a `parametric`, `historical`, `monteCarlo` or `economic` method), or in trading P&L without `vol_surface_bound_v1`; trading P&L's option volatility attribution over an option volatility not taken from a bound surface |
| `vol_dynamics_wing_rule_missing` | `sticky_moneyness_model_v1` encountered a bound surface definition with `transport_wing_rule IS NULL` |
| `vol_dynamics_unfitted` | `sticky_moneyness_model_v1` encountered a held solved anchor on an unfitted/gap expiry (`status != 'fitted'`) — refused even at base PV |
| `vol_dynamics_wing_refused` | Under `transport_wing_rule = 'refuse'`, a futures move placed a held option strike outside the fitted log-moneyness range `[k_min, k_max]` |
| `vol_dynamics_nonpositive` | Under `transport_wing_rule = 'model_continuation_v1'`, smile evaluation or transported volatility `σ_base + σ̂(k′) − σ̂(k)` was non-positive |
| `vol_surface_shock_collinear` | A parallel surface shock and a model parameter collinear with that basis (such as quadratic level `a` with parallel `absolute`) were requested together on the same `(surface, slice)` scope |
| `vol_model_param` | A model-parameter volatility bump or stress named a parameter not declared by the bound surface's vol model |
| `vol_model_param_unfitted` | A model-parameter volatility bump or stress targeted an unfitted/gap expiry slice (or a whole surface holding a solved option on an unfitted expiry) |
| `vol_surface_product` | The product is not an option product of this market, or not readable |
| `vol_surface_context` | The context states no business date or was not captured, the read's date is not the context's, or it names no valuation instant |
| `vol_surface_no_settlements` | The frame has no settlement of any live listed series of the product |
| `option_expired` | Every listed series of the product is at or past its expiry |
| `discount_coverage` | No live listed series' expiry is covered by the discount curve |
| `vol_surface_input` | A malformed request, request identity reuse with other contents, an inconsistent fit input, or a surface that states no sensitivity selection or contradicts its pinned shock default |
| `option_sensitivity_policy` | The fit states no supported sensitivity selection, names no volatility bump basis, names a clock at a recorded close, or names none or an unoffered one at a working snapshot |
| `vol_surface_nondeterministic` | A refit at the same valuation instant, definition, shock default and pinned observations produced different content |
| `historical_read_only` | A fit was requested from a historical context, or at a context not captured from current knowledge |
| `discount_curve_missing` | The currency has no discount default |

Per-expiry codes are `option_expired`, `vol_fit_insufficient_strikes` and `vol_fit_nonpositive`.

## Measured runtime

Fitting is dominated by calibration: each series runs the full pinned tree solve.
The first build measured 11.7 s for one product with 30 series in a Debug build,
which missed a 5 s synchronous budget, so fits became jobs. With the example's 70
and 71 series per product, a Debug `--vol-surface-fit` check took 24.7 to 31.2 s per
product across runs. A fit job took 18.3 to 22.6 s end to end in the preview, and
the fit inside the risk worker took 15.9 to 20.9 s across runs. These are local
observations, not a performance qualification; see
[verification](verification.md#volatility-surfaces-d304).

## Scheduled close-triggered fitting (D521)

Merged on `master` via PR #462 / PR #466 (not yet
deployed), **Jobs → Volatility surface close sweep** enrolls one close
session, a business-day window (`[from, to)`, at most 366 days), an explicit
list of 1–64 published exact-version surface definitions
(`market_data.vol_surface_definition_versions`), explicit D408 sensitivity
settings (`option_sensitivities_layers_v1` plus bump ticks, price steps and
tolerances), page/dispatch limits (`1..8`), and a polling interval (`60..3600`
seconds). Nothing is preselected or defaulted.

- **Unconfigured sessions fit nothing.** Only sessions named by an active
  `vol_surface_close_sweep_v1` enrollment within its business-day window are
  swept.
- **Minimal authority and no agent access.** Requires `RunJobs`,
  `ReadMarketData`, `ReadTrades` and `PublishMarketData` on both the enrolling
  human owner and the executing service principal—never `AmendTrade` or
  `BookTrade`. Both `kind = 'agent'` and delegated contexts are refused at
  choices, enrollment, execution and report reads. Statement-level write guards
  block non-fit `PublishMarketData` writes inside sweep run contexts, and
  `risk.authorized(risk.jobs)` keeps queued child fits bound to live human
  enrollment owner authority and non-cancelled sweep state.
- **Replacement closes refit through `risk.jobs`.** Each waiting close in force
  with `publication_order > swept_order` dispatches standard
  `vol_surface_fit_v1` jobs into `risk.jobs` (executed by the existing
  `openetrm_risk_worker`), using each definition's active dated default shock at
  the close instant (`vol_surface_shock_default_required` is recorded as a
  per-target refusal without blocking sibling targets). Superseding a close
  with a replacement close mints a higher `publication_order` in force and
  triggers fresh refits. See
  [close-triggered volatility surface sweeps](automation.md#close-triggered-volatility-surface-sweeps-d521).

## Model-parameter and per-slice volatility vegas (D528)

Merged through PR #478 at `144db4a4` (Increment 5 of D512,
migration `0479_vol_surface_slice_and_model_shocks.sql`; not yet deployed), opt-in `vol_surface_bound_v1` portfolio Risk supports
per-expiry-slice parallel shocks and model-declared smile-parameter vegas and
stress layers:

- **Per-slice scope (`target.slice`).** Each volatility bump or stress target
  optionally names `slice: { expiryAt, underlyingCode }` (canonicalized to UTC
  and matching an active held slice on the pinned bound surface). Omitting
  `slice` targets the whole surface and keeps pre-0479 request/scenario digests
  byte-identical. `BookValuation.PV` skips unaffected slices, and per-slice
  parallel absolute vegas sum to whole-surface parallel absolute vega.
- **Model-declared shockable parameters (`IVolModel.Parameters`).** The catalog
  exposes `modelParameters`, active `slices`, `allActiveSlicesFitted`, and
  `modelParameter` bump/stress conventions (`model_parameter_volatility_symmetric_v1`
  and `model_parameter_volatility_parent_additive_v1`). For
  `smile_quadratic_log_moneyness_v1` (`σ̂(k) = a + b·k + c·k²`):
  - `a` (**Level (a)**): `vegaLevel`, `annualized_decimal_volatility`
    (`CCY / vol pt`), bump strictly inside `(0, 1)`, `collinearWithBasis: "absolute"`,
    domain `a' > 0`.
  - `b` (**Slope (b)**): `vegaSlope`,
    `annualized_decimal_volatility_per_log_moneyness` (`CCY / 0.01 slope`), bump
    strictly inside `(0, 10)`.
  - `c` (**Curvature (c)**): `vegaCurvature`,
    `annualized_decimal_volatility_per_log_moneyness_sq` (`CCY / 0.01 curvature`),
    bump strictly inside `(0, 10)`.
  Surface default shocks (`VolSurfaceShockDefault`) size only whole-surface and
  per-slice parallel (`absolute`/`relative`) shocks, never model-parameter bumps.
- **Residual-preserving transport and layer folding.** Each anchor shifts by
  `Δσ̂(k_eval) = σ̂(k_eval; p') − σ̂(k_eval; p)` in exact `SignedRatio`: at
  `k_0 = ln(K/F_0)` under `sticky_strike_v1` and at `k' = ln(K/F')` under
  `sticky_moneyness_model_v1` (telescoping cleanly to
  `σ' = σ_base + σ̂(k'; p') − σ̂(k_0; p_0)` so futures shifts slide along the
  stressed smile `p'`). At-the-money options (`k = 0`) are invariant to `b` and
  `c` under sticky strike. `ParentAdditive` parallel stress layers advance
  `runningParams.A` so stacked parallel + model-parameter stresses validate
  against the true stressed smile, and `RiskEngine.WithLayer` refreshes
  `DeclaredPriceSteps` under model-parameter stress layers.
- **Collinearity and gap-expiry enforcement.** Combining parallel `absolute`
  with quadratic level `a` on the same `(surface, slice)` scope is refused with
  `vol_surface_shock_collinear` across domain, API, SQL admission
  (`risk.retain_vol_surfaces`), worker replay (`risk.read_job_vol_surfaces`),
  and UI; distinct scopes (such as whole-surface parallel plus slice-1 `a`) or
  parallel `relative` plus `a` are permitted. Model-parameter shocks hitting an
  unfitted/gap expiry are refused (`vol_model_param_unfitted`), while per-slice
  parallel shocks on a gap expiry and per-slice model-parameter shocks on fitted
  sibling slices remain allowed.

## Raw SVI volatility smile model and static-arbitrage checks (D559)

Merged on `master` (PR #554, Increment 6 of D512,
migration `0525_vol_surface_svi_and_arbitrage.sql`; deployment qualification
remains separate):

- **Gatheral Raw SVI (`smile_svi_raw_v1`).** Each fitted expiry stores total
  implied variance `w(k) = a + b · (ρ · (k − m) + sqrt((k − m)² + σ²))` with
  `σ̂(k) = sqrt(w(k) / T)` and explicit `atTheMoneyVolatility` (`σ̂(0)`), fitted
  and evaluated purely in 30-place `LatticeDecimal`. Raw SVI declares five
  shockable model parameters (`IVolModel.Parameters`):
  - `a` (**Total variance level (a)**): `vegaSviA`, `total_variance`
    (`CCY / 0.01 total var`), bump in `(0, 1)`, no false collinearity with
    parallel `absolute` annualized volatility bumps.
  - `b` (**Wing slope (b)**): `vegaSviB`, `total_variance_per_log_moneyness`
    (`CCY / 0.01 slope`), bump in `(0, 2)`, domain `b' ≥ 0`.
  - `rho` (**Skew rotation (rho)**): `vegaSviRho`, `dimensionless_skew_rotation`
    (`CCY / 0.01 rho`), bump in `(0, 1)`, domain `|ρ'| < 1`.
  - `m` (**Horizontal shift (m)**): `vegaSviM`, `log_moneyness`
    (`CCY / 0.01 log-moneyness`), bump in `(0, 5)`.
  - `sigma` (**Smoothness (sigma)**): `vegaSviSigma`, `log_moneyness`
    (`CCY / 0.01 smoothness`), bump in `(0, 5)`, domain `σ' > 0`.
  Every shifted parameter vector must satisfy the minimum total variance domain
  `a' + b' · σ' · sqrt(1 − ρ'²) > 0`.
- **Static-arbitrage check policies (`report` | `refuse`).** `smile_svi_raw_v1`
  surface definitions require an explicit `arbitragePolicy` (`report` or
  `refuse`; omission refuses with `vol_arbitrage_policy_required`), while
  quadratic definitions leave `arbitragePolicy` optional (`NULL` on pre-0525
  definitions with zero backfill):
  - *Discrete listed strikes (American and European):* call/put monotonicity
    (`discrete_call_monotonicity`, `discrete_put_monotonicity`) and non-uniform
    butterfly convexity (`discrete_call_butterfly`, `discrete_put_butterfly`).
  - *European OTM call-strip parity (European Black-76 only, never American CRR):*
    straddling monotonicity (`discrete_european_otm_monotonicity`) and butterfly
    convexity (`discrete_european_otm_butterfly`).
  - *Continuous smooth smile (European smooth models only, skipped on American CRR):*
    Gatheral butterfly density `g(k) ≥ 0` over the deterministic log-moneyness
    grid (`continuous_butterfly_density`) and Raw SVI Roger Lee asymptotic wing
    bound `b · (1 + |ρ|) ≤ 2` (`continuous_svi_wing_bound`).
  - *Same-underlying calendar monotonicity:* discrete (`discrete_calendar`) and
    continuous total variance `w(k, T₂) ≥ w(k, T₁)` (`continuous_calendar`)
    checked strictly across expiries sharing one exact underlying futures
    contract (`underlyingCode`), spanning intermediate gap expiries and missing
    intermediate strikes. Distinct delivery-month underlyings are never compared
    so seasonal volatility structure is preserved.
- **Persistence and pricing/worker enforcement.** Under `refuse`, any detected
  violation fails the fit with `vol_surface_arbitrage_refused` and records no
  surface revision. SQL persistence (`trading.record_vol_surface_revision`,
  `risk.finish_vol_surface_fit`) and every bound pricing and worker path
  (`security.read_bound_vol_surface`, `VolSurfaceBindingStore.ResolveBoundSurface`,
  `FuturesOptionPricing.PrepareFromSurface`,
  `CurveVolatilityTermStructures.ResolveAtmVolatility`,
  `risk.retain_vol_surfaces`, `risk.read_job_vol_surfaces`) independently verify
  that a `refuse`-policy surface carries `policy = 'refuse'`, `status = 'clean'`,
  numeric `violationCount = 0`, and an empty `violations` array `[]`.

## Off-anchor / OTC volatility surface coordinates (D575)

Implemented on branch `vol-surface-otc-coordinates` (Increment 7 of D512,
migration `0539_vol_surface_otc_coordinates.sql`; pending review, merge and
deployment):

- **Explicit nullable policies (zero backfill on pre-0539 rows).** Surface
  definitions optionally declare:
  - `strikeInterpolationPolicy`: `none` (exact solved OTM anchors only),
    `total_variance_linear_v1` (linear total implied variance
    $w(k) = \sigma^2 T$ in log-moneyness $k = \ln(K / F)$), or
    `residual_cubic_spline_v1` ($C^2$ natural cubic spline over OTM anchor
    volatility residuals $R_i = \sigma_i - \hat\sigma(k_i)$ added to the fitted
    smooth smile $\hat\sigma(k)$, solved via Thomas algorithm in 30-place
    `LatticeDecimal`).
  - `strikeExtrapolationPolicy`: `refuse` (refuse strikes outside
    $[K_{\min}, K_{\max}]$), `flat_variance_v1` (constant edge total variance),
    or `model_continuation_v1` ($C^0$-continuous wing continuation along the
    fitted smooth model preserving Raw SVI Roger Lee bounds). Required whenever
    strike interpolation is active (`vol_strike_extrapolation_required`);
    forbidden whenever strike interpolation is `none` or `NULL`.
  - `timeInterpolationPolicy`: `none` (exact listed expiries only) or
    `total_variance_linear_v1` (linear total-variance interpolation strictly
    between two live bracketing slices $T_1 < T < T_2$ sharing one exact
    underlying futures contract `underlyingCode`). Requires an explicit
    `strikeInterpolationPolicy` so every published definition is resolvable.
  - **Arbitrage guardrail:** enabling off-anchor strike or time interpolation
    requires `arbitragePolicy = 'refuse'` across domain, API, SQL RPC and
    NULL-safe table `CHECK` constraints.
- **Strict OTM anchors and same-underlying bracketing (`VolSurfaceCoordinates`).**
  OTM anchor extraction selects Put for $K < F$ and Call for $K \ge F$ (zero
  ATM Call/Put averaging, zero ITM substitution) and reproduces exact OTM
  anchors identically. Policy prerequisites ($\ge 2$ anchors for linear total
  variance; fitted smile and $\ge 3$ anchors for $C^2$ residual spline) and
  surface integrity (`InputsRevised == false`, `ModelId` match, `YearFraction`
  match against `ValuationAt` and `act_365_fixed_instant_v1`) are verified
  before out-of-range dispatch. Time interpolation never crosses distinct
  delivery-month underlyings, refuses time extrapolation
  (`vol_surface_time_extrapolation_refused`), and enforces
  $w(k, T_2) \ge w(k, T_1)$ (`vol_surface_calendar_arbitrage`).
- **Shared scenario transport and cross-slice risk.**
  `VolSurfaceCoordinates.CreateVolatilityInput` attaches
  `SurfaceCoordinateKind.OffAnchor` and `SurfaceTimeBracketTransport` to a
  standard `VolatilityInput` (`surface_off_anchor_v1`). `ConnectedScenario`,
  `VolSurfaceTransport` and `SensitivityInputs` support smooth sticky-moneyness
  transport (with Base PV wing checks under `transport_wing_rule = refuse`),
  slice-additive parallel (`absolute`/`relative`) and model-parameter (all 5
  Raw SVI and 3 quadratic) shocks, cross-slice mixed derivatives across
  disjoint bracketing slices, and time-bracketed P&L `VolatilityMovement`.
- **Authorized HTTP read and Workbench inspector (`POST /api/vol-surfaces/coordinate`).**
  Requires `ReadMarketData` + `ReadTrades` with certified business/knowledge
  cutoffs. Resolves coordinates strictly under the stored definition's policies
  and optionally prices a synthetic OTC Call or Put using snapshot
  `CurrencyDefaultDiscounting`, the underlying futures `outright_tick_size`,
  explicit `sticky_strike_v1` or `sticky_moneyness_model_v1` dynamics, the
  retained `shockDefault`, Euler/parallel-consistent whole-surface and
  bracketing-slice vegas, and `calibrationTreePrices = 0`. In **Vol surfaces**,
  the **Off-anchor / OTC coordinate** card uses `zonedField`,
  `displayExactInstant`, live `refreshUserTimes` timezone refresh and
  `referenceName` labels with zero raw wire enums or browser math.

## Availability to structured and extrinsic instruments (tolling, storage, HRCO, gas rights)

All volatility surfaces, curve volatility marks and smile models enter valuation
through the same instrument-unaware boundary (D512 Principle 1): an `Instrument`
or `Side` declares `VolatilityInput` entries on its `UnitPricingContract` and
reads scenario-resolved volatilities through `PricingInputs.Volatility(Guid)`.
`BookValuation.PV`, `ConnectedScenario`, `SurfaceSliceKey`, `IVolModel` and
`VolatilityShift` contain zero listed-option branches.

### Current capability across products

| Product | Current valuation mode | Volatility source today | Surface / curve-vol wiring status |
| --- | --- | --- | --- |
| **Listed futures options** (`FuturesOptionInstrument`) | Extrinsic American CRR / European Black-76 | `option_implied_volatility_held_v1` (default) or opt-in `vol_surface_bound_v1` | Wired end-to-end on `master`: certified bindings, parallel/per-slice/model-parameter vegas, sticky moneyness, P&L vol attribution, Joint Vanna/Volga (D513–D537), plus Raw SVI & static-arbitrage policies (D559, PR #554), plus off-anchor / OTC coordinates & `POST /api/vol-surfaces/coordinate` on `vol-surface-otc-coordinates` (D575) |
| **Heat-rate call options** (D431, `HeatRateCallSchedule` / `KirkSpreadCall`) | Extrinsic daily European spark-spread calls | Published pair-specific spread marks; portfolio Risk can explicitly select unified monthly curve marks or opted-in `listed_surface_atm_v1` | Merged on `master` (D537): curve-vol whole-curve & monthly-bucket vegas, opt-in ATM surface binding (including Raw SVI surfaces under D559), Joint Vanna/Volga/Cross-volga |
| **Gas exercise & swing rights** (D448 / D457, `HolderChoice` / `gas_swing_one_factor_lognormal_v1`) | Extrinsic Black-76/Kirk & 1-factor trinomial lattice (zero mean reversion) | Monthly `trading.volatility_marks` (`CurveMarkStore`, or opt-in `listed_surface_atm_v1` ATM `k = 0`) | Merged on `master` (D537): curve-vol whole-curve & monthly-bucket vegas, opt-in ATM surface binding (including Raw SVI surfaces under D559), Joint Vanna/Volga |
| **Commercial gas storage** (D432 / D433 / D576, `GasStorageInstrument`, `GasStorageExtrinsicInstrument`) | Supplied plan, deterministic intrinsic lattice search (`gas_storage_inventory_range_search_v2`), or explicit per-contract stochastic extrinsic policy (`gas_storage_1f_trinomial_dp_v1`, `gas_storage_2f_lsmc_v1`, `gas_storage_rolling_intrinsic_cso_v1`) | Monthly `trading.volatility_marks` (`direct_curve_marks_v1`) or opt-in `listed_surface_atm_v1` ATM `k = 0` via `PortfolioVolatilityMarket` | Implemented on branch `gas-storage-extrinsic-8b` (D576, pending review, merge and deployment): curve-vol whole-curve & monthly-bucket vegas, opt-in ATM surface binding, Joint Vanna/Volga, separate `gas_storage_extrinsic_present_value` measure |
| **Power tolling & batteries** (D412 / D417 / D577 / D579, `ThermalToll`, `ThermalTollExtrinsicInstrument`, `BatteryOperatingPlans`, `BatteryExtrinsicInstrument`) | Supplied plan or explicit per-contract stochastic extrinsic policy — thermal tolling (`thermal_toll_2f_lattice_dp_v1`, `thermal_toll_2f_lsmc_v1`, `thermal_toll_1f_spark_lattice_dp_v1`, `thermal_toll_supplied_plan_v1`) and batteries (`battery_1f_ou_lattice_dp_v1`, `battery_2f_lsmc_v1`, `battery_rolling_intrinsic_spread_v1`, `battery_supplied_plan_v1`, with explicit cycling degradation) | Monthly `trading.volatility_marks` (`direct_curve_marks_v1`) or opt-in `listed_surface_atm_v1` ATM `k = 0` plus `trading.correlation_marks` (thermal power/fuel and distinct battery charge/discharge curves) via `PortfolioVolatilityMarket` | Thermal tolling implemented on branch `power-tolling-extrinsic-8c` (D577) and battery storage implemented on branch `battery-storage-extrinsic-8d` (D579) (both pending review, merge and deployment): curve-vol whole-curve & monthly-bucket vegas, opt-in ATM surface binding, Joint Vanna/Volga, separate `thermal_toll_extrinsic_present_value` and `battery_extrinsic_present_value` measures |

### How volatility surfaces and curve volatility models become available to power tolling, batteries and gas storage

Because Increment 5 (D528), Increment 8 Slice 8A (D537), Increment 6 (D559),
Increment 7 (D575), Increment 8 Slice 8B (D576), Increment 8 Slice 8C (D577)
and Increment 8 Slice 8D (D579)
keep `SurfaceSliceKey`, `CurveVolatilityTermStructures`, `IVolModel`,
`VolatilityShift` and `ConnectedScenario` instrument-agnostic, any structured
extrinsic `Side` (HRCO, gas rights/swing on `master`, extrinsic commercial gas
storage on branch `gas-storage-extrinsic-8b`, extrinsic thermal power tolling
on branch `power-tolling-extrinsic-8c`, and extrinsic battery storage on branch
`battery-storage-extrinsic-8d`) whose `VolatilityInput` binds
to either a curve volatility term structure, an ATM-bound listed option surface,
or an off-anchor OTC surface coordinate automatically reprices alongside
listed-option hedges inside one shared `ConnectedScenario`—producing exact net
portfolio parallel, monthly-bucket, per-slice, smile-parameter, and Joint
Vanna/Volga/Cross-volga sensitivities without any commodity-specific risk engine
branch.

Status of D512 increments beyond Increment 5 (with zero silent inference from listed chains):

1. **Increment 6 — Raw SVI and static-arbitrage checks (`report` vs `refuse`)
   (merged on `master`, PR #554,
   [D559](decisions.md#d559--raw-svi-volatility-smile-model-and-explicit-static-arbitrage-check-policies-increment-6),
   migration `0525_vol_surface_svi_and_arbitrage.sql`; deployment qualification
   remains separate):** adds Gatheral Raw SVI (`smile_svi_raw_v1`, five shockable
   parameters), discrete call/put monotonicity and butterfly checks across
   listed strikes, European OTM parity and continuous Gatheral density
   `g(k) ≥ 0` / Roger Lee wing checks (European only), and strictly
   same-underlying calendar monotonicity enforced under `refuse` across fit,
   persistence, pricing reads and worker replay.
2. **Increment 7 — Off-anchor / OTC coordinates (implemented on branch
   `vol-surface-otc-coordinates`,
   [D575](decisions.md#d575--off-anchor--otc-volatility-surface-coordinates-increment-7),
   migration `0539_vol_surface_otc_coordinates.sql`; pending review, merge and
   deployment):** adds explicit off-anchor strike interpolation (`none`,
   `total_variance_linear_v1`, `residual_cubic_spline_v1`), strike extrapolation
   (`refuse`, `flat_variance_v1`, `model_continuation_v1`), strictly
   same-underlying time interpolation (`none`, `total_variance_linear_v1`)
   requiring `arbitrage_policy = 'refuse'`, shared time-bracketed scenario
   transport and slice-additive / cross-slice risk, authorized
   `POST /api/vol-surfaces/coordinate` inspection and synthetic OTC valuation,
   and presentation-only Workbench controls.
3. **Increment 8 Slice 8A (merged on `master`,
   [D537](decisions.md#d537--curve-volatility-term-structures-opt-in-atm-surface-bindings-hrco-unified-curve-marks-and-joint-volatility-risk-increment-8-slice-8a),
   migration `0489_curve_volatility_term_structures.sql`; not yet deployed):**
   - Promotes `trading.volatility_marks` into first-class curve volatility
     term-structure market objects (`CurveVolatilityTermStructures.TargetId`)
     with dated default shocks (`market_data.curve_vol_shock_defaults`),
     whole-curve and `YYYY-MM` monthly-bucket vegas and stresses, and migrates
     explicit unified curve marks for HRCO Risk while retaining the legacy
     pair-mark policy and `/spread-marks/*` routes.
   - Lifts bound-surface and curve-vol binding resolution into
     `PortfolioVolatilityMarket` so books without listed options resolve
     certified ATM (`k = 0`) surface bindings and pin them atomically in
     `risk.job_vol_surfaces` and `risk.job_curve_vol_bindings` for worker
     replay.
   - Adds explicit opt-in curve-to-surface ATM (`k = 0`) bindings
     (`market_data.curve_vol_surface_bindings`, `direct_curve_marks_v1`
     versus `listed_surface_atm_v1` with `atm_forward_k0_v1` and
     `exact_delivery_month_v1`), single-owner shock routing
     (`curve_vol_surface_bound_target`), and `SurfaceCoordinateKind.AtmForward`
     (`SmileSlide == 0` under `sticky_moneyness_model_v1`; `transport_wing_rule`
     applies under `sticky_moneyness_model_v1`, while base valuation and
     `sticky_strike_v1` evaluate the fitted slice model at `k = 0`).
   - Exposes volatility derivative axes (`Vega`, `Relative vega`, `Volga`,
     `Vanna`, `Cross-volga`) and named `surfaceVolatility` scenarios in
     `PortfolioJointRisk` and the Workbench UI.
   - Keeps **cross-commodity correlation** (`ρ_power,fuel`), **inter-month
     forward-curve correlation** (`ρ_t1,t2`), and **intertemporal dynamics**
     (mean reversion `α`, Samuelson decay) as separate explicit typed inputs—never
     inferred from single-expiry option smiles.
4. **Increment 8 Slice 8B — Extrinsic Commercial Gas Storage (implemented on
   branch `gas-storage-extrinsic-8b`,
   [D576](decisions.md#d576--extrinsic-commercial-gas-storage-valuation-and-policy-governance-increment-8-slice-8b),
   migration `0540_gas_storage_extrinsic_valuation.sql`; pending review, merge
   and deployment).** `GasStorageExtrinsicInstrument` composes concrete
   `GasStorageExtrinsicSide` and `GasStorageCapacityChargeSide` within D417,
   consuming `PricingInputs.Volatility` (direct monthly curve marks and
   certified ATM `k = 0` listed-surface bindings via `PortfolioVolatilityMarket`),
   explicit cross-curve correlations, and three explicit selectable stochastic
   models with zero silent default: `gas_storage_1f_trinomial_dp_v1`,
   `gas_storage_2f_lsmc_v1`, and `gas_storage_rolling_intrinsic_cso_v1` (plus
   explicit reversion to `gas_storage_plan_v1`). See
   [commercial gas storage](gas-storage-contract.md#extrinsic-valuation-d576).
5. **Increment 8 Slice 8C — Extrinsic Thermal Power Tolling (implemented on
   branch `power-tolling-extrinsic-8c`,
   [D577](decisions.md#d577--extrinsic-thermal-power-tolling-valuation-and-policy-governance-increment-8-slice-8c),
   migration `0542_thermal_tolling_extrinsic_valuation.sql`; pending review,
   merge and deployment).** `ThermalTollExtrinsicInstrument` composes concrete
   `ThermalTollExtrinsicSide` and optional `ThermalTollAccessFeeSide` within
   D417 (preserving non-double-counting of power, fuel and fee Sides in
   [structured power §3](structured-power-products.md#3-contract-facility-and-operation)),
   consuming `PricingInputs.Volatility` (direct monthly curve marks and
   certified ATM `k = 0` listed-surface bindings via `PortfolioVolatilityMarket`),
   explicit power/fuel correlations, and three explicit selectable stochastic
   models with zero silent default: `thermal_toll_2f_lattice_dp_v1`,
   `thermal_toll_2f_lsmc_v1`, and `thermal_toll_1f_spark_lattice_dp_v1` (plus
   explicit reversion to `thermal_toll_supplied_plan_v1`). See
   [extrinsic thermal tolling](structured-power-trading.md#extrinsic-thermal-tolling-valuation-d577).
6. **Increment 8 Slice 8D — Extrinsic Battery Storage Optimization (implemented
   on branch `battery-storage-extrinsic-8d`,
   [D579](decisions.md#d579--extrinsic-battery-storage-optimization-cycling-degradation-and-policy-governance-increment-8-slice-8d),
   migration `0543_battery_extrinsic_valuation.sql`; pending review, merge and
   deployment).** `BatteryExtrinsicInstrument` composes concrete
   `BatteryExtrinsicSide` and optional `BatteryAccessFeeSide` within D417,
   consuming `PricingInputs.Volatility` (direct monthly curve marks and
   certified ATM `k = 0` listed-surface bindings via `PortfolioVolatilityMarket`),
   optional charge/discharge cross-curve correlations, explicit cycling
   degradation policies (`none_v1` | `linear_throughput_v1` with
   `deduct_from_pv` or `dispatch_hurdle_only`), and three explicit selectable
   stochastic models with zero silent default: `battery_1f_ou_lattice_dp_v1`,
   `battery_2f_lsmc_v1`, and `battery_rolling_intrinsic_spread_v1` (plus
   explicit reversion to `battery_supplied_plan_v1`). See
   [extrinsic battery storage](structured-power-trading.md#extrinsic-battery-storage-optimization-d579).

## Remaining work

The approved roadmap for promoting surfaces to priced market objects is recorded
in [D512](decisions.md#d512--volatility-surfaces-as-priced-market-objects),
its [design specification](superpowers/specs/2026-12-01-vol-surface-market-objects-design.md),
the [Increment 1 plan](superpowers/plans/2026-12-01-vol-surface-definitions.md),
the [Increment 2 plan](superpowers/plans/2026-12-02-vol-surface-valuation.md),
the [Increment 4 plan](superpowers/plans/2026-12-03-vol-surface-shocks.md),
the [Phase B close-sweep plan](superpowers/plans/2026-12-03-vol-surface-close-sweep.md),
the [Increment 3 sticky-moneyness plan](superpowers/plans/2026-12-03-vol-surface-sticky-moneyness.md),
the [Increment 5 model/slice vega plan](superpowers/plans/2026-12-04-vol-surface-model-slice-vegas.md),
the [Increment 8 design](superpowers/specs/2026-12-05-increment-8-curve-vol-and-extrinsic-design.md),
and the [Increment 8A plan](superpowers/plans/2026-12-05-increment-8a-curve-vol-term-structures.md).
**Increment 1** (D513), **Increment 2** (D514), **Increment 4** (D518),
**Phase B close sweeps** (D521), **Increment 3 sticky moneyness** (D522),
**Increment 5 model-parameter and per-slice vegas** (D528),
**Increment 6 Raw SVI and static-arbitrage policies** (D559, migration
`0525_vol_surface_svi_and_arbitrage.sql`, PR #554), and
**Increment 8 Slice 8A** (curve volatility term structures, opt-in ATM `k = 0`
surface bindings, HRCO unified curve marks, lifted portfolio-wide pinning, and
Joint Risk volatility axes & `surfaceVolatility` scenarios,
[D537](decisions.md#d537--curve-volatility-term-structures-opt-in-atm-surface-bindings-hrco-unified-curve-marks-and-joint-volatility-risk-increment-8-slice-8a),
migration `0489_curve_volatility_term_structures.sql`) are **merged on
`master`** (deployment qualification remains separate). **Increment 7** (off-anchor /
OTC strike and strictly same-underlying time interpolation, shared
time-bracketed scenario risk and `POST /api/vol-surfaces/coordinate`,
[D575](decisions.md#d575--off-anchor--otc-volatility-surface-coordinates-increment-7),
migration `0539_vol_surface_otc_coordinates.sql`) is **implemented on branch
`vol-surface-otc-coordinates`**, **Increment 8 Slice 8B** (extrinsic
commercial gas storage valuation and policy governance,
[D576](decisions.md#d576--extrinsic-commercial-gas-storage-valuation-and-policy-governance-increment-8-slice-8b),
migration `0540_gas_storage_extrinsic_valuation.sql`) is **implemented on branch
`gas-storage-extrinsic-8b`**, **Increment 8 Slice 8C** (extrinsic thermal
power tolling valuation and policy governance,
[D577](decisions.md#d577--extrinsic-thermal-power-tolling-valuation-and-policy-governance-increment-8-slice-8c),
migration `0542_thermal_tolling_extrinsic_valuation.sql`) is **implemented on
branch `power-tolling-extrinsic-8c`**, and **Increment 8 Slice 8D** (extrinsic
battery storage optimization, cycling degradation, and policy governance,
[D579](decisions.md#d579--extrinsic-battery-storage-optimization-cycling-degradation-and-policy-governance-increment-8-slice-8d),
migration `0543_battery_extrinsic_valuation.sql`) is **implemented on branch
`battery-storage-extrinsic-8d`** (all four pending review, merge and
deployment). Default Risk, close automation and lifecycle projections continue
to use `option_implied_volatility_held_v1`; bookable OTC option instruments
consuming `VolSurfaceCoordinates` directly on trade booking and ISO ancillary
reserve co-optimization for batteries remain planned work:

- **Broader volatility risk and P&L attribution (remaining).** Volatility-history
  VaR, correlation shocks, higher-order vomma / skew-slope P&L attribution, and
  closed-option closing volatility capture remain open.
- **Default adoption of surface-backed valuation (planned, after D521 installation qualification
  and hosted scheduler provisioning).** Switching books and close reports from
  `option_implied_volatility_held_v1` to `vol_surface_bound_v1` by default
  awaits hosted scheduler installation and explicit cutover qualification.
- **Reusing a surface at another close.** Not supported: carrying a smile to another
  day or session needs an explicit sticky-strike or sticky-moneyness policy and
  time decay, and rich/cheap against another day's smile measures the market's move,
  not mispricing.
- **Bookable OTC option trades, battery stochastic dispatch and heavier vol
  models (planned)**, as detailed in
  [structured and extrinsic integration](#availability-to-structured-and-extrinsic-instruments-tolling-storage-hrco-gas-rights):
  first-class bookable OTC option trades consuming `VolSurfaceCoordinates`,
  battery stochastic dispatch optimization, and later SABR, local or stochastic
  volatility.
- **Agent write restrictions.** Under [D550](decisions.md#d550--vol-surfaces-surface-definitions-and-options-are-open-to-the-assistant),
  the assistant can read **Vol surfaces** and **Surface definitions** and propose
  fits or draft definitions for explicit human approval (subject to installation
  D549 page settings); autonomous agent fit execution, publishing definitions,
  enrolling close sweeps and recording product bindings remain blocked.
- **Revised-input reads elsewhere.** `security.read_bound_vol_surface` and
  `risk.retain_vol_surfaces` answer the same question with their own statements,
  which migration `0544` does not change. Both already find sibling revisions in
  materialized steps; neither has been measured under planner statistics that
  predate a catalog's rows.
- **Settlement ingestion.** Exchange settlement file intake and reviewed
  promotion exist in **Markets → Exchange intake** (D527/D532/D564), while the
  seeded example's option settlements remain synthetic rows and live licensed
  feed polling remains separate installation work.
