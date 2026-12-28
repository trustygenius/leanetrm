# LeanETRM: Open Source ETRM (Energy Trading and Risk Management)

**An open source ETRM being built for front-to-back commodity trading.**

The product scope spans **power, gas, crude, LNG and NGLs, in multiple currencies**:
trade capture, physical operations, valuation and risk, settlements, inventory
costing and financial accounting. Current implementation covers bounded parts
of that workflow. NGL operations, full parcel/cargo accounting, ISO charge
reconciliation remain planned, alongside
the accounting gaps below. See the [practitioner coverage map](docs/front-to-back-coverage.md).

The Daybreak sunrise in the sidebar links to the workspace home page.
Choose **Theme** in the workspace header for Daybreak Grid (the default),
Foundry Daybreak or Energy Grid. All three are free and each has a light and
dark mode. See the [visual system](docs/blotter-desk.md#visual-system).

LeanETRM runs on a standard, unmodified PostgreSQL database. Exact quantity and
cash arithmetic, explicit numerical policies and retained source lineage make
calculations auditable; corrections never overwrite history. Traders, schedulers,
risk, settlements and accounting teams—and their authorized AI agents—share the
same retained business facts and explicit capability boundaries.

> **Status:** an implemented baseline with a controlled hosted deployment and
> bounded verification. See the [verified release](docs/hosted-pilot.md#verified-release-baseline)
> for the deployed version and limits. Use synthetic data for local previews;
> broader workflows and installation-specific production qualification remain open.

For a worked PPA example, follow the [PPA tester guide](docs/experimental-ppa-testing.md)
for synthetic booking, graphical break-even pricing and settlement previews.

Merged on `master` (PR #531 and PR #554; deployment qualification remains
separate):
[P&L](docs/trading-pnl.md) supports original endpoint knowledge, common-cutoff
restatement, table-backed FX reporting and North American/European reporting
clocks; [D552](docs/decisions.md#d552--first-class-user-supplied-fx-tables-connected-fx-conversion-symmetric-fx-risk-and-the-fx-markets-workspace)
adds persisted user-supplied FX spot/forward tables (`0520`), explicit
money/unit-price conversion, connected `fx_convert` curves, base/up/down FX
Delta and Gamma, Blotter/P&L/Portfolio Risk reporting translation and the
**Markets → FX markets** workspace;
[D553](docs/decisions.md#d553--positive-quote-multipliers-across-regional-commodity-modules-captured-iana-dst-gas-day-clocks-and-multi-currency-display-hygiene)
admits positive sub-unit quote multipliers (such as UK NBP pence/`therm_ec`) and
captured IANA DST gas-day clocks (`0521`) across regional commodity modules;
[D563](docs/decisions.md#d563--durable-fx-risk-job-table-pinning-and-persisted-fx_convert-custom-curve-nodes)
adds durable `risk.jobs` / `risk-worker` FX table pinning and persisted
`fx_convert` custom curve nodes (`0529`);
[D564](docs/decisions.md#d564--regional-exchange-intake-quote-multipliers-exact-therms-and-dst-power-interval-import)
adds positive `quote_multiplier` exchange intake, exact `therm_ec`/`therm_us`
(refusing bare `"therm"`), regional CSV/JSON settlement parsers/proxies
(AECO/NBP/TTF/EEX) and EPEX SPOT 60m/15m 23h/24h/25h DST power interval import
(`0530`); and
[D565](docs/decisions.md#d565--cross-currency-sidedinstrument-legs-and-bookable-fx-forward-and-fx-swap-hedges)
adds cross-currency `SidedInstrument` legs (`CurrencyCashSide`), bookable
`FxForwardInstrument` and `FxSwapInstrument` hedges with D417/D516 cross-book
unit reuse, D542 `trading_ledger.fx_trade_revisions` + official view,
`MultiCurrencyDefaultDiscounting`, Blotter explicit `fxValuation`, FX-only
sensitivity risk with durable `instrument_fx_v1` worker pinning and the
presentation-only FX deal ticket / inspection UI (`0531`). Cross-currency
commodity settlement, quanto/compo/cross-currency HRCO payoffs (Phase 4A), FX
maturity cash-settlement lifecycle, full
[lifecycle/population qualification](docs/pnl-lifecycle-qualification.md) and
hosted deployment remain open.

The mandatory [instrument contract](docs/instrument-contracts.md) requires every
financial product to derive from `Instrument`. Futures and exchange-traded options
are the only Side-free products; all others must compose concrete Sides that own
their schedules and PV. Independent signed memberships and trade quantities remain
separate. Implemented composition and remaining qualification work are
recorded in [the plan](docs/plan.md).

Scoped API access (`D531`), bounded market reads (`D530`, `D560`), exchange file
intake and live `Risk → Margin` views (`D532`), crude parcels and custody
measurement (`D533`), landed-cost stages F1–F5 (`D544`, `D554`, `D566`, `D573`), ISO
topology/LMPs and FTR/CRR obligations, options, ARRs and credit (`D548`, `D561`,
`D567`), Raw SVI volatility surfaces with static-arbitrage checks (`D559`), and
timezone presentation are merged on `master`. Margin estimates retain exact
currency versions; daily VM requires explicit evidence. Computed crude
measurements require trusted service attestation at the native write boundary.
Hosted deployment qualification is tracked separately in [the plan](docs/plan.md).

## Core architecture

Four foundational contracts govern storage, pricing and risk across every desk:

1. **Bi-temporal ledger on stock PostgreSQL:** Every business fact and relationship
   retains independent effective-time (`effective_from`/`effective_to`) and
   commit-certified knowledge-time (`known_from`/`known_to`) coordinates on
   unmodified PostgreSQL with `track_commit_timestamp=on`—never overwriting
   history and never leaking later corrections or closes into earlier views
   (D22–D26, D375). See [historical context and temporal data](docs/context.md)
   and [architecture §7](docs/architecture.md#7-persistence-revisions-and-historical-replay).
2. **Connected calculation graph:** Primitive quotes, basis spreads, rolling
   contract selectors and custom curve recipes compile into one acyclic dependency
   graph (`DependencyPlan` / `GraphSession<T>`) with lazy paged memoization,
   reverse affected-closure traversal and copy-on-write frame advances. See
   [connected curve calculation](docs/connected-calculation.md) and the
   [graph kernel benchmark](docs/connected-graph-benchmark.md).
3. **Immutable scenario layers and ephemeral runtime contexts:** Financial
   contexts are constructed per authorized operation and released before commit
   (no saved context stores, D434–D435). Price, clock and volatility shocks are
   immutable sparse overlay layers (up to 64 levels deep) over admitted inputs;
   risk applies shocks once to a shared scenario and asks the portfolio to value
   through its normal `PV` contract. See [valuation context layers](docs/valuation-context-layers.md),
   [runtime context cutover](docs/ephemeral-context-cutover.md) and
   [nested scenarios](docs/risk-engine.md).
4. **Unit instruments, reusable Sides and external quantity scaling:** Every
   instrument values one normalized unit; signed quantities, books, parties and
   lifecycle state stay outside on `Trade`. Economic parameters marked with
   `[EconomicDefinition]` / `[IdentityField]` establish canonical equivalence so
   identical instruments (and shared immutable `Side`s across instruments) are
   evaluated once per affected scenario and scaled across applicable trades and
   books (D11, D145–D147, D417, D516). See
   [unit instruments and trade bindings](docs/instrument-contracts.md),
   [architecture §3.1 & §5.2](docs/architecture.md#31-definition-identity-and-versions)
   and the [shared scenario benchmark](docs/risk-benchmark.md).

## Feature inventory

Inventory checked against this source tree on **2026-12-08**, alongside the
graphical capability and roadmap matrix audited on **2026-12-08**. Implemented
capabilities are grouped below. Hosted activation is qualified separately; each
linked guide defines the supported contract and limits.

[![LeanETRM front-to-back capability and roadmap heatmap](docs/images/capability-roadmap.svg)](docs/roadmap.md)

- **GitHub zoomable breakdown (static):** [Graphical capability & roadmap map](docs/roadmap.md)
  (generated from [docs/roadmap-data.json](docs/roadmap-data.json) by `tools/render_roadmap.py`),
  with expandable tables by practitioner role and by asset class, and
  Known/Unknown Unknowns scoping gates.
- **Interactive pivot explorer:** [leanetrm.com/roadmap](https://leanetrm.com/roadmap)
  (paired site update; pivots by asset class, lifecycle stage, delivery horizon,
  Known/Unknown Unknowns and a live Desk Fit Evaluator).

### Trade capture and commercial controls

- **Trade capture:** futures, listed American and European options on futures,
  financial gas and power swaps, factor swaps, PPAs, ISO FTR/CRR/TCR/TCC
  obligations ([D561](docs/iso-ftr-obligations.md)), capability-gated ISO
  FTR/CRR options and LSE Auction Revenue Rights (ARRs)
  ([D567](docs/iso-ftr-options-arrs-credit.md)), daily operating-day ISO Virtuals &
  Convergence Bids (`INC`, `DEC`, PJM `UTC`, ERCOT `DAM PTP`;
  [D574](docs/iso-virtuals-and-utc.md), merged in PR #560), and bookable FX Forwards and
  FX Swaps (D565) with exact party references and
  retained history. **New trade** groups
  instruments by product family. From a supported
  position in the Blotter, review an amendment or run trade risk; futures and
  financial swaps also support close-out and quantity-adjustment drafts.
  General termination and novation remain open; PPA termination has its own
  supported contract. See the [Blotter workbench](docs/blotter-workbench.md)
  and [FX curves and reporting-currency P&L](docs/fx-reporting-design.md).
  Close-out creates an offsetting trade; it does not terminate the original.
  The supported futures, option, swap and PPA booking paths admit up to 100,000
  trades per workspace; the futures Blotter pivot admits up to 100,000 position
  rows (D534). Performance above 256 trades or positions remains unqualified.
- **Agreements, credit and confirmations:** versioned legal entities and
  counterparties, executed agreements with retained PDF evidence, product-specific
  credit clearance, and matched/disputed confirmations against the exact trade
  revision. Booking and economic amendments check the applicable agreement and
  clearance. Book/memo-only changes retain the earlier commercial confirmation.
  See [the commercial desk workflow](docs/gas-facility-desk.md).
- **Exchange futures:** exact product/series specifications, dated lot quantities,
  execution price provenance, long/short lots and execution P&L. Native variation
  margin, final settlement and qualified physical-delivery handoffs have explicit
  lifecycle policies. See [exchange futures](docs/exchange-futures.md) and
  [delivery and settlement](docs/lifecycle-delivery.md).
- **Execution commissions:** clearing/executing broker references, versioned fee
  schedules and determined fee cash for futures and listed futures-option
  executions. Missing coverage is explicitly unassessed. Holdings and the Blotter
  state unpaid and paid commissions by exact currency; trading P&L states
  commission payments separately from economic P&L and still refuses futures
  holdings. Net P&L, book/pivot commission totals and exercise/assignment fees
  remain outside scope. See [execution commissions](docs/execution-commissions.md).
- **Scheduled swaps:** persistent booking, amendments and inspection of up to 120
  monthly periods per side, with explicit quantities, observations, payment rules
  and discounting. Running amendments lock started months and change eligible
  future months; amendments behind settlement require separate authority. See
  [quantity contracts](docs/financial-swap-quantities.md).
- **Cross-commodity factor swaps:** two floating Sides with an explicit contractual
  quantity ratio, including heat-rate swaps. Each Side keeps its own observation
  calendar, projection, spread and payment dates. Units are converted explicitly;
  no cross-currency payment is inferred. See [factor swaps](docs/factor-swaps.md).
- **Swap settlement:** opt-in immutable determinations, corrections, same-trade
  gross/net allocations, manual cash recording, reversals and a closing-context
  P&L bridge; see [the bounded lifecycle](docs/swap-settlement.md).
- **Cross-trade swap netting:** explicit versioned
  agreements combine eligible obligations into one observed settlement, including
  partial and zero-net discharge, allocation repair and group reversal.
  **Lifecycle → Cross-trade netting** uses shared filterable, sortable tables for
  agreements, obligations and settlement history, with paging and row details.
  See the [implemented contract and workflow](docs/cross-trade-swap-netting.md).
  Deployment remains separate.
- **Futures margin:** the explicitly selected native-margin profile retains
  determinations, corrections, variation-margin cash, partial payments and remaining
  value; see [the bounded lifecycle](docs/lifecycle-delivery.md)
- **Lifecycle scheduling:** source-derived tasks run supported futures margin,
  listed-option expiry, swap determinations and supported fixed-price gas billing under explicit manual,
  review or automatic policies. Option exercise/assignment retains its generated
  futures obligation; option premiums are paid up front, not margined. See
  [lifecycle execution](docs/lifecycle-delivery.md#scheduled-execution) and
  [listed option scope](docs/futures-options.md). Indexed gas billing requires
  reviewed fixing selection. Explicit close-sweep enrollments dispatch eligible
  futures margin, option expiry and swap determinations, with occurrence outcomes
  in Jobs. Interactive previews start the lifecycle worker; hosted scheduler
  installation remains separate. See [close-driven sweeps](docs/automation.md#close-triggered-lifecycle-sweeps-d493).
  Administration → End of day (merged in PR #469)
  adds visual close/session status, missing enrollments and exception drill-downs;
  fair worker-specific polling and scoped waiting reasons address stalled jobs.
  See [end-of-day operations and setup coverage](docs/end-of-day.md).
  The D526 seed connects both synthetic markets to this workflow with
  automatic listed-gas expiry and margin, swap and daily gas billing reviews;
  see the [seed walkthrough](docs/end-of-day.md#seeded-end-of-day-walkthrough-d526).

### Gas trading, scheduling and storage

- **Physical gas:** multi-month delivery with independent fixed/indexed payment
  Sides, explicit quantity/fuel links, separate receipt/delivery locations and
  versioned delivery setup. A named monthly payment can roll the 25th forward
  on its payment calendar. [AECO / AB-NIT](docs/aeco-7a.md) includes physical
  7A price scenarios and a read-only listed option expiry check.
  Pre-delivery PV and interactive/queued risk retain
  independent physical and payment forecasts; started trades retain remaining
  value, accrued unsettled cash and payments under the selected policy. Running
  amendments preserve earlier bindings and facts, and eligible service accounts
  carry forward within their pool. Imbalance cash-out values and settles each
  binding's own days; an eligible carried account continues month-to-date. Any new
  account lacking its eligible opening balance leaves the whole mid-month opening
  month unassessed. Retained charges can be cut between payment
  rows when successor economics are unchanged. Exercise and daily quantity rights
  carry across an amendment: each binding keeps and values its own exercise groups
  and swing days with their elections; an election from the effective day onward
  refuses until its withdrawal is in force, and an exercise group the effective
  day would cut refuses. A swing month or term coupled by a per-period total or
  a changed-day count that the effective day cuts is either divided by each
  binding's stated limits for its days (with pro rata suggestions for review,
  D503) or kept as one shared budget of the right's own limits across the
  bindings, chosen explicitly, where elections draw on the shared budget and
  each binding is attributed its exact share by gas days in base, up and down
  risk (D508; converting a shared budget back to stated shares remains refused).
  Later operations and cuts
  inside charge rows also constrain amendments. See [gas contracts](docs/physical-gas-side.md) and
  [the deal ticket](docs/deal-ticket.md).
- **Gas exercise and swing rights:** physical exercise elections and automatic
  cash exercise over selected gas entries, plus bounded daily quantity elections
  with explicit daily/period limits and remaining-right valuation. Models consume
  selected volatility/correlation marks; an election does not silently nominate,
  dispatch or settle gas. See [rights and model limits](docs/physical-gas-side.md).
- **Gas billing and payments:** final daily fixed/indexed determinations from
  accepted quantities and published fixings, corrections, monthly gross bills and
  adjustment notes, plus binding-specific payment recording and allocation review.
  Shared payment occurrences show coverage across related bindings with backend
  split suggestions and allocation totals. Independent lump-sum/capacity charges
  keep their own schedules. See
  [daily billing](docs/gas-cash-billing.md), [monthly bills](docs/gas-monthly-bills.md)
  and [charge contracts](docs/physical-gas-side.md#independent-gas-charges-d450).
- **Settlement terms and counterparty statements:** an explicit settlement
  terms election per agreement (procedure, due grouping, tax treatment), and a
  monthly statement per legal entity, counterparty and agreement over issued gas
  trade bills, with receive/pay totals per due group, net only where elected, and
  each blocking trade named, in a new **Settlements → Statements** page; terms are
  recorded under Reference Data → Parties. See
  [settlement statements](docs/settlement-statements.md).
- **Counterparty documents:** gapless document series per legal entity and
  revisioned billing details per party; the statement names the next invoice or
  net statement, which a settlement officer previews and issues exactly as
  reviewed, with adjustments for later bills; a **Settlements → Documents** page
  lists and prints them. A document records the bills it covers and creates no
  payable. Remittance instructions, full credit notes and dispatch are not built.
  See [counterparty documents](docs/settlement-documents.md).
- **Document register (D607, merged, not deployed):** agreement files, agreement supporting documents, term sheets and
  trade confirmation files in one filterable list, each a revisioned record with
  exact links to its agreement, trades or confirmation and its own reader
  permission. Every stored file, the agreement upload included, first passes a
  malware scan; without an answering scanner nothing is stored. Up to 8 MB; PDF,
  and on a further pending pull request branch macro-free `.docx` and `.xlsx` for term sheets
  and supporting documents. Received invoices and copies of issued documents
  are not built. See [document register](docs/document-register.md).
- **Gas delivery desk:** before-flow, intraday and retro nominations, separate
  counterparty/pipeline acknowledgments, reviewed schedule adoption, statement
  balances and after-flow imbalance transfers. Two-location confirmations and
  pipeline outlook show retained daily quantities. Route choices respect the
  selected knowledge view and current read authority. Explicit imbalance cash-out
  terms connect eligible statement balances to valuation. External pipeline/EDI
  submission remains open. See [delivery operations](docs/gas-delivery-operations.md)
  and [daily quantities](docs/physical-gas-daily-quantities.md).
- **Owned gas and obligations:** independent titled stock, lot reservations,
  operator claims/debts, commodity-loan returns and qualified physical-future
  delivery obligations survive the source trade. Evidence-backed performance,
  cash-out and payment records remain separate. See
  [owned holdings](docs/gas-owned-holdings.md).
- **Quantity-aware gas accruals and settlement reconciliation:** explicitly
  opted-in delivery quantities feed expected cash, accrued unsettled cash and
  valuation. Final billing compares contractual, scheduled and final quantities.
  These are foundations for shadow P&L; a retained estimate matched to physical
  statements with monetary variance reconciliation remains open. WACOG and
  financial-accounting postings are also separate remaining work. See
  [gas accounting coverage](docs/accounting-policy-boundary.md#current-gas-accounting-coverage).
- **Gas services.** Park and Loan supports title transfer with a fixed fee or a fee
  on the outstanding balance. Retained-title parking tracks custody and returns.
  A Transport agreement can value a whole package of rights from a published
  mark and track its fixed fee separately. See [Park and Loan](docs/gas-park-loan.md),
  [balance fees](docs/gas-park-loan-balance-fee.md), [custody](docs/gas-park-custody.md)
  and [Transport rights](docs/gas-transport-financial.md).
- **Transport capacity and routes:** versioned entitlements and dated
  agreement/receipt/delivery/path limits, shared capacity claims, replacement and
  release of chosen plans. Retained multi-segment routes check declared fuel,
  losses, lag and conservation at supported exact-point handoffs. Delivery scopes
  link route quantities to booked obligations and reviewed nomination batches.
  See [capacity](docs/gas-transport.md), [routes](docs/gas-transport-routes.md) and
  [delivery workbench](docs/delivery-workbench.md).
- **Gas storage.** Book capacity with inventory limits, daily injection and
  withdrawal ratchets, fuel and charges. Compare a recorded plan with a
  proposal based on daily forward prices. In the [storage workbench](docs/gas-storage-contract.md#storage-workbench),
  reconcile measurements with the plan, trace facility allocations and
  review monthly service fees or bundled commodity cash. Corrections
  preserve prior postings and show the signed adjustment. The
  [storage contract](docs/gas-storage-contract.md) describes remaining-term
  valuation, extrinsic models and the link to Owned Gas Holdings. New
  transfers require the account's action policies. Superseded allocations
  require reconciliation before new settlements or transfers.
- **Storage asset operations:** versioned physical inventory bounds and ratchets,
  opening inventory evidence, chosen activities, complete-window actuals and
  explicit allocations. Assess inventory paths and rate breaches without clipping
  valid measurements. Search facility records and inspect inventory/ratchet diagrams.
  Physical asset limits remain separate from commercial storage entitlements.
  See [storage operations](docs/storage-facility-operations.md).
- **Facility quantities:** shared reported quantities, explicit trade/Side allocation plans,
  versioned operating maxima and historical views for retained gas days; see
  [the implemented scope](docs/facility-quantity-ledger.md)
- **Facility trading desk:** link storage, thermal and eligible financial trades
  to commercial facility profiles. Inspect pricing, contracted capacity and volumes
  from booked schedules through nominated, confirmed, scheduled, measured and
  allocated quantities. See [Trades and volumes](docs/gas-facility-desk.md).

### Power, renewables and certificates

- **[PJM generation](docs/iso-generation.md)** on this branch supports whole-unit
  booking and replay of hourly awards, five-minute dispatch, availability and
  metered energy. The blotter and portfolio value unpaid energy revenue at
  the settlement node. Only open deviations carry forward price risk.
  Generation settlement reconciles interval revenue by day and month, compares
  two nodes and retains each determination with its adjustments. Trading P&L
  moves determined energy revenue from value to contractual cash on the
  monthly payment date. Operator-supplied uplift and make-whole amounts
  appear separately. A thermal resource can also compare its hourly fuel
  burn and award commitments with nominated, confirmed, scheduled and
  allocated supply for each 09:00 Central gas day.
  [Saved toll delivery](docs/structured-power-trading.md#saved-thermal-toll-delivery)
  reconciles a holder's plan with generation, fuel and outage evidence at
  a chosen cutoff and shows signed changes since an earlier cutoff.
- **PPAs and capacity agreements:** fixed or indexed physical PPAs, virtual
  fixed-for-floating PPAs, basis-cash compositions and accredited-capacity
  agreements. Compose independent delivery/payment Sides, optional charges and
  certificate legs, with asset forecast/meter or flat/TOU quantities, 15/60-minute
  energy and flat, stepped or anniversary prices. Book, amend, extend eligible
  forward terms, terminate and inspect retained schedules. See the
  [PPA overview](docs/ppa-overview.md) and [PPA coverage](docs/ppa-phase-c.md).
- **PPA delivered and overdue measures:** retain future/held value, known and
  estimated overdue cash, and realised delivery value separately. Asset forecasts,
  eligible meters and contractual profiles keep their selected quantity policies.
  Complete PV is unavailable when any overdue row exists. Delivered value is a
  valuation measure, not booked accounting profit or proof of payment. See
  [PPA measures](docs/ppa-phase-c.md#valuation-measures-and-accounting-boundary).
- **PPA draft pricing and settlement preview:** solve an explicitly selected
  break-even strike without booking, inspect energy, price and cash charts, and
  retain the rounding residual and input evidence. A separate monthly gross cash
  preview uses certified meter finality; cash acceptance and payments remain open.
  See [break-even pricing](docs/ppa-break-even.md) and
  [settlement previews](docs/settlement-preview.md).
- **Physical power:** published daily/monthly product curves, curve-owned hourly
  LMP resolution, explicit DA availability replay, a held mark for real-time
  hours until their price is due, booked fixed physical Sides
  and shaped ATC quantities/prices. Saved flat curves can keep the quoted
  balance-of-month forecast or preserve a whole-month average after daily marks
  and hourly fixings. Close comparisons reconcile fixing, marks
  and captured corrections for unchanged contractual quantities. ISO statement
  charge reconciliation and resettlements remain open. See
  [support and limits](docs/power-curve-composition.md).
- **Power interval delivery value:** calculate submitted MW/MWh quantities at
  captured DA/RT interval prices with explicit clock, unit and source evidence,
  for a complete operating day or for named intervals whose prices are collected.
  The result is an unsaved calculation, not an accepted settlement or payment.
  See [interval delivery value](docs/power-preview.md#collected-interval-delivery-value).

- [Thermal dispatch and dark spread previews](docs/structured-power-trading.md#scenario-tolls-and-dark-spreads)
  value binding startup notices, ramp times and overnight restart decisions
  on a supplied price tree. Coal-fired dark spread and clean dark spread
  swaps, calls and puts support joint power, coal and carbon scenarios.
  Both previews are read-only API calculations on this branch.

- [Explicit clean spark spread](docs/structured-power-trading.md#explicit-clean-spark-spread)
  gives gross spark, carbon cost and net clean spark per electrical MWh from
  supplied power, gas and carbon allowance prices, a heat rate and an
  emissions intensity. Currency, units, delivery alignment, fuel location and
  whether the gas price includes delivery are declared, and the spread is
  never floored. On this branch it is a managed calculation without an HTTP
  route or screen.

- **Thermal tolls:** supplied-plan feasibility covers minimum/maximum output,
  ramps, startup/shutdown limits, minimum up/down times, startup notice, start
  budgets and fuel consumption. Guaranteed and modeled fuel remain separate.
  Saved thermal rights support fixed UTC and published IANA operating clocks.
  Valuation and dispatch scenarios preserve both hours when clocks go back
  and skip the missing hour when clocks go forward. Search
  exact facility versions and inspect battery/thermal/solar diagrams of saved
  operating limits; live telemetry remains separate. Merged in PR #572
  ([D577](docs/decisions.md#d577--extrinsic-thermal-power-tolling-valuation-and-policy-governance-increment-8-slice-8c);
  deployment qualification remains separate), booked thermal tolls can also adopt an
  explicit versioned stochastic valuation policy (2-factor correlated power/fuel
  lattice DP, 2-factor deterministic antithetic out-of-sample LSMC, or 1-factor
  arithmetic OU spark-spread lattice DP) consuming Slice 8A curve-volatility
  term structures and cross-curve correlations through shared
  `ConnectedScenario` Power/Fuel Delta, Gamma, Vega and Joint Risk while
  retaining the separate `thermal_toll_extrinsic_present_value` measure and an
  explicit revert back to supplied-plan valuation. See
  [operating constraints](docs/operating-facilities.md) and
  [extrinsic thermal tolling](docs/structured-power-trading.md#extrinsic-thermal-tolling-valuation-d577).
  Booked operating-right valuation is pre-delivery only; started delivery needs
  further lifecycle support.
- **Battery and solar rights:** battery plans enforce stored-energy and power
  limits, separate charge/discharge efficiencies, terminal energy and optional
  throughput budgets. Solar rights use an explicit production plan and entitlement.
  Merged in PR #573
  ([D579](docs/decisions.md#d579--extrinsic-battery-storage-optimization-cycling-degradation-and-policy-governance-increment-8-slice-8d);
  deployment qualification remains separate), booked battery operating rights can also
  adopt an explicit versioned stochastic optimization and cycling degradation
  policy (1-factor arithmetic OU lattice DP, 2-factor short/long deterministic
  antithetic out-of-sample LSMC, or rolling intrinsic + capacity-conserving
  spread option basket, with explicit `none_v1` or `linear_throughput_v1`
  cycling wear in `deduct_from_pv` or `dispatch_hurdle_only` mode) consuming
  Slice 8A curve-volatility term structures through shared `ConnectedScenario`
  Delta, Gamma, Vega and Joint Risk while retaining the separate
  `battery_extrinsic_present_value` measure and an explicit revert back to
  supplied-plan valuation. ISO ancillary reserve co-optimization (coupled to ISO
  Slice 6), non-linear cycle-life fade and measured operating performance remain
  open. See
  [operating-right trading](docs/structured-power-trading.md#extrinsic-battery-storage-optimization-d579).
- **Heat-rate call options.** Book a daily strip of calls on power against fuel
  at a contractual heat rate. Booked valuation uses both forwards and recorded
  volatility and correlation marks. Exercise determination and settlement remain
  open. See the [heat-rate call contract](docs/heat-rate-call-option.md).
- **Operating-right hedge comparison:** compare an explicit set of futures,
  swaps, heat-rate swaps, listed options or heat-rate calls against a saved
  operating right under shared price shocks. Reports show operating, hedge and
  net scenario P&L, delta and gamma. The supplied operating plan stays fixed.
  See [hedge comparisons](docs/structured-power-trading.md#financial-hedge-comparison).
- **REC forwards and inventory:** book eligible certificate forwards by class
  and vintage; record serial-range receipts, reserve/release delivery allocations,
  transfer and retire certificates with evidence and correction history. Inventory
  conserves ownership and delivery capacity. Automatic issuance, registry submission
  and inventory costing remain open. Forward valuation is pre-delivery only;
  started-delivery valuation and its cash lifecycle remain open. See
  [certificate workflows](docs/structured-power-trading.md#evidence-backed-inventory).

### Crude, LNG and delivery workspaces

- **Mixed books.** Once crude delivery or LNG loading starts, the Blotter keeps
  the trade and explains why its contractual PV is unavailable. Valued positions
  remain visible. [Portfolio risk](docs/risk-engine.md#crude-and-lng-base-valuation)
  lists exclusions in setup, immediate reports and queued results.

- **Physical crude:** fixed standard-volume booking, contractual pre-delivery PV
  and interactive/queued risk, plus bounded receipts, title transfer, inventory-lot
  allocation to sales, purchase invoices/payments, dispatch-backed sales
  invoices/collections and cash-record
  corrections. Receipts cannot exceed the booked zero-tolerance quantity; partial
  receipt/invoicing does not waive the remainder. Monthly
  assessment-indexed purchases add provisional/final receipt pricing, correction
  documents, allocated payments, refunds and reviewed same-component credits;
  see [indexed crude cash](docs/indexed-crude-cash.md). Slice 1 (D533) adds
  independent marine and landborne parcels, monotonic scheduling stages,
  parent-to-child splits, multi-role API MPMS Ch. 11.1-2004 (Ad2) / ASTM D1250
  and direct 60°F custody measurement, discrepancy reconciliation, independent
  FOB/DES governing quantity bases, and many-to-many trade and owned-inventory
  allocations with explicit whole-event native receipt/reservation fulfillment,
  retaining title, dispatch and invoicing while counting fulfilled quantities
  once, under **Scheduling → Crude → Receipts & dispatches → Parcels &
  movements**; see [crude parcels and measurement](docs/crude-parcels-and-measurement.md).
  See [the contract](docs/physical-crude.md) and [operations](docs/physical-crude-operations.md).
  Marine voyages/laytime/demurrage, pipeline apportionment/linefill, tank
  blending, COGS and cost-based realised margins remain open. F1–F5 (D544, D554,
  D566, D573; merged through PR #565) provide an exact landed-cost/correction
  calculator, explicit receipt enrollment with pending native dispatch
  participation, reviewed acquisition and incurred freight adoption, sale/stock
  allocations, invoice-void evidence repair,
  [retained operational cost statements](docs/crude-parcel-cost.md), reviewed
  replacement freight revisions with relational adjustment bridges preserving
  earlier statements, the presentation-only operational cost panel embedded
  inside **Parcels & movements** (strictly hidden from native operators without
  `ReadParcelCosts`) and operating-date `crude_parcels` assistant operations;
  F6 operational cost-phase qualification (D599, CP01–CP26, populated
  `0491`→`HEAD` upgrade preservation, live assistant E2E and CI routing) is
  implemented on branch `codex/parcel-f6-20261214`, pending integration; accruals,
  AP/AR matching, financial journals and book close remain F7–F11 work.
- **Physical LNG:** future cargo booking with separate loading/discharge terms,
  explicit discharge-energy quantity or retained mass-to-energy conversion,
  Incoterms and fixed consideration. Retained trading views and interactive/queued
  risk support contractual PV before loading starts. A separate certified-cargo
  profile records load/discharge certificates, fixed-price determinations, freight
  and handling, documents, allocated payments and corrections; legacy bookings
  retain forecast-only terms. Certified energy can exceed the unchanged booked
  forecast. In-term valuation, cargo inventory costing, boil-off/loss attribution,
  off-spec acceptance and richer logistics remain open. See
  [the cargo contracts](docs/physical-lng.md) and
  [certified cargo cash](docs/lng-certified-cash.md).
- **Physical operations:** gas and crude workflows are worked under
  **Scheduling**, which lists one desk at a time: Gas, Power, Crude or LNG.
  Gas, crude and LNG share a read-only delivery grid with native
  intervals, quantities and source status. LNG certificate and billing actions
  are available only for bookings under the certified cargo cash profile; legacy
  bookings retain forecast-only terms.
  The delivery workbench links chosen gas routes to booked delivery quantities and
  can prepare reviewed batches of manual nominations. See [physical operations](docs/physical-workspace.md),
  the [delivery grid](docs/physical-delivery-view.md) and the [workbench](docs/delivery-workbench.md).

Power, crude and LNG have different cash and valuation boundaries. The
[accounting coverage matrix](docs/accounting-policy-boundary.md#power-crude-and-lng-accounting-coverage)
distinguishes estimates, commercial payment reconciliation, missing shadow P&L
statement reconciliation and financial-accounting work for each.

### Market data, curves and reference setup

- **Curves.** In **Curves & prices**, choose a **Market** and **Run query**
  to see the whole market. Optionally narrow it by name, code or market type.
  **Show all curves** lists every authorized curve. The side list appears
  when the results span multiple commodities or types. Open a result for
  contract or interval prices. Open **Curve builder** from Reference Data to author a curve. Futures,
  gas and power forwards, basis and interest rates are built from explicitly selected prices, with a diagram showing which inputs built each
  contract's price. The custom-curve workbench supports visual/formula recipes and
  explicit weighted contract baskets, reusable published curve outputs and guided
  combinations of computed curves with matching periods and units; all keep their
  upstream graph links; the swap editor selects compatible published
  outputs for monthly or exact daily projections. Effective-version timelines
  resolve under the selected business date and knowledge cutoff. Explicit delivery
  splices and whole-interval lookups retain selected source evidence; see
  [curve evaluation](docs/curve-evaluation.md). Selecting a curve loads its
  declared dependencies. The price result and first-use catalog are read separately.
  See [curve read coverage](docs/async-reads.md).
- **Curve and publication setup:** validate, preview, save, publish and admit
  native futures, forward and interest-rate definitions; author contract pricing,
  settlement/publication rules and explicit observation-to-contract mappings.
  Published versions preserve existing consumers. See
  [curve authoring](docs/curve-authoring.md) and
  [native definitions](docs/curve-definitions.md).
- **Market charts:** contract and delivery-price histories with exact-value
  tooltips, backend-calculated simple/exponential moving averages and rolling
  ranges, plus chart drawing tools. Missing observations remain gaps. See
  [the Markets desk](docs/markets-desk.md).
- **Price and volatility marks:** publish direct point TraderMarks with review,
  predecessor checks and immutable corrections. Import a forward-curve file or pasted
  spreadsheet rows of curve, delivery period and value, with every row checked
  and the file published atomically (branch-local API; page control to come). The volatility/correlation editor
  offers monthly grids, pair matrices, term strips, TSV paste, atomic batch
  publication and history. Missing marks remain visible gaps. See
  [point marks](docs/point-trader-marks.md) and
  [curve marks](docs/curve-marks-editor.md).
- **Interval curves:** hourly and sub-hourly prices marked directly or shaped exactly
  from monthly peak and off-peak marks, delivered hours resolved to collected actuals
  under an explicit due rule, with lineage for every price, see
  [the implementation record](docs/implementation.md#interval-prices-curves-and-block-shaping)
- **Interval series:** audited per-interval values on any market clock (price shapes,
  capacity-factor forecasts, metered energy) with CSV import, corrections, a change
  log and reads at a chosen knowledge time. Shaped interval curves consume price
  shapes; PPA quantity/valuation consumes forecast and meter series; see
  [the implementation record](docs/implementation.md#audited-interval-series)
- **Multi-currency valuation, FX markets and yield curves:** supported trades can
  use separate currency-denominated forward/index inputs and their own
  yield/zero-rate curves for payment-date discounting, with synthetic working
  examples in USD, GBP (NBP), EUR (TTF/EEX/EPEX) and CAD (AECO). Curves retain
  explicit day-count, compounding, interpolation and extrapolation policies, and
  amounts, prices, risk and reports preserve exact currency and quantity units
  with currency-specific rounding. Merged on `master` (PR #531 and PR #554,
  D552–D553 and D563–D565, migrations `0520`–`0521` and `0529`–`0531`),
  persisted user-supplied FX spot/forward tables, explicit direct/triangulated
  money and unit-price conversion, persisted `fx_convert` custom curve nodes,
  durable `risk-worker` FX table pinning, symmetric FX Delta/Gamma,
  Blotter/P&L/Risk reporting translation, **Markets → FX markets**, positive
  sub-unit quote multipliers (such as UK NBP pence/`therm_ec`), captured IANA
  DST gas-day clocks, regional intake multipliers/exact therms/EPEX DST power
  import and bookable FX Forward / FX Swap hedges with cross-currency
  `SidedInstrument` legs are implemented. On branch `public/reporting-fx-default`
  (D644, migration `0575`, pending review and merge), a person can save a
  default reporting currency and FX table in their profile; the dated cash FX
  calculator starts on it and each report still sends its own selection. On
  branch `public/reporting-header` (D645, stacked on D644, pending review
  and merge) the header shows the reporting currency and FX table, starting on
  that default, and Trading P&L and Scenarios & Greeks runs convert with them;
  the trade blotter stays in native currencies, and P&L explain gives values and
  totals in the reporting currency. On branch `public/fx-table-in-force` (D647,
  migration `0576`, stacked on D646, pending review and merge), every
  calculation reads the revision of each FX table in force in its view, and the
  FX markets page states each revision's standing. On branch
  `public/fx-numerical-policy` (D648, stacked on D647, pending review and merge),
  the FX calculators require the caller's numerical policy for money and refuse
  a currency the table's reference data does not define. Cross-currency commodity settlement,
  quanto/compo/cross-currency HRCO pricing (Phase 4A) and FX maturity
  cash-settlement lifecycle remain open. See
  [currency contracts](docs/currency-and-price-units.md),
  [FX curves and reporting-currency P&L](docs/fx-reporting-design.md),
  [yield curves](docs/curve-definitions.md#interest-rate-curves-d358-d359) and
  [regional examples](docs/regional-seed.md).
- **Calendars, schedules and contract sequences:** versioned market clocks,
  holidays and TOU rules, DST-aware MW-to-energy integration, reusable published
  date schedules/mappings, rolling contract windows and explicit prompt/dated
  observation selection. Delivery, observation, publication and payment dates stay
  distinct. See [time and schedules](docs/time-and-schedules.md) and
  [schedule authoring](docs/schedules-and-contract-sequences.md).
- **Reference data workspace:** grouped categories, cross-category search,
  consolidated product details, readable versioned metadata and price-index names,
  exact delivery setup and source relationships. Economic-specification correction
  and assisted external lookup remain separate work. See
  [reference data](docs/reference-data.md) and
  [workspace scope](docs/reference-data-workspace.md).
- **Exchange connectors, persisted intake workspace and margin analytics (D519, D527, D529, D532, D543, D564):**
  unified managed interfaces, centralized contract-enforcement facades
  (`ExchangeConnectors`, `MarginAssessment`) and clean-room wire adapters for CME
  STP (FIXML), ICE Trade Capture (FIX 4.4), generic broker drop-copy, CME/ICE
  settlements, unified ISO interval power and reference capture, and CME/ICE
  clearing statement reconciliation, plus margin methodology adapters for native
  `RiskEngine` futures PV scenario scans (`NativeScenarioScanMarginAdapter`),
  legacy SPAN risk arrays, CME SPAN 2, ICE IRM 1/2, ISDA SIMM and BCBS–IOSCO
  standardized schedule—each paired with explicitly labelled synthetic loopback
  proxies (`SyntheticProxy`), an offline CLI demo (`tools/OpenEtrm.ExchangeDemo`),
  and zero proprietary SDKs or parameter files. `Markets → Exchange intake`
  (`0478_exchange_intake.sql`, D527) persists CME/ICE settlement revisions and
  clearing statements in private RLS tables with D375 temporal visibility, D238
  idempotency, explicit contract mappings, atomic reviewed promotion into native
  `market_data.observations` (with linked `corrects_id` chains) and
  clearing-statement reconciliation (synthetic proxy routes gated off in hosted
  mode). Migration `0480_exchange_stp_intake.sql` (D529) adds private RLS
  persistence for STP trade-capture executions (CME FIXML, ICE FIX 4.4, broker
  JSON), explicit external account-to-book mappings with exact party/broker
  revisions, strict role separation (`viewer`/`editor`/`risk`/`trader`) and
  reviewed atomic native futures booking via `FuturesStore.Book`. Hosted-safe
  retained-file / payload import (`OperatorRetainedFile` with 4 MiB route caps
  and drag-and-drop UI), live `InternalBooks` clearing reconciliation
  (`0484_exchange_contract_mappings_read.sql` + ECharts comparison charts), and
  the dedicated **`Risk → Margin`** workbench (`NativeScenarioScan`,
  `LocalSpanRiskArray`, `BcbsIoscoSchedule`, plus `IsoPjmFtrCredit` and
  `IsoErcotCrrCredit` under D567) operate in both hosted and local modes without
  synthetic loopback proxies (D532). Later exchange revisions of a booked stream
  are listed under **Changes after booking** (`0491_exchange_execution_amendments.sql`,
  D543) and amended revisions are applied to the booked futures trade after
  review; cancellations and busts are listed until booked trades can be
  cancelled. Under D564 (`0530`), settlement/STP intake and promotion support
  positive `quote_multiplier` values, exact `therm_ec` and `therm_us` (refusing
  bare `"therm"`), regional CSV/JSON settlement parsers and synthetic loopback
  proxies for AECO/NBP/TTF/EEX, and `POST /api/interval-series/import/regional-power`
  for EPEX SPOT 60m/15m 23h/24h/25h DST power intervals. STP booking for
  options/swaps, persisted margin calls/collateral and live exchange/clearing
  qualification remain planned. See [exchange connectors](docs/exchange-connectors.md) and
  [margin adapters](docs/margin-adapters.md).
- **ISO market topology, pricing nodes, multi-component LMPs and auction clearing marks (D548, migration `0505_iso_topology_and_lmp_components.sql`):**
  sealed 7-ISO market contracts (`ref_data.iso_markets` covering PJM, ERCOT,
  MISO, CAISO, NYISO, ISO-NE and SPP with explicit clocks including MISO
  non-DST fixed EST, 5m/15m/60m cadences, NYISO `-1` congestion sign and SI
  energy/power dimension guards), five-mode ISO TOU class bindings (including
  ERCOT's three-way `PeakWD`/`PeakWE`/`OffPeak` split), bitemporal versioned
  network models and server-paged pricing nodes, exact-rational acyclic node
  remaps ($\sum w_i = 1$), multi-component LMP interval storage parallel to
  untouched `power_data.prices` with atomic four-component identity checks and
  signed path-spread / subhourly-to-hourly aggregation, hosted-safe CSV/JSON
  retained-file import, unit-basis-aware auction clearing normalization
  (`per_mw_hour`, `per_mw_period`, `per_mw_calendar_day`), and two
  presentation-only workspaces (**Reference Data → ISO markets & nodes** and
  **Markets → ISO LMPs & auctions**). See [ISO market topology and LMPs](docs/iso-topology-and-lmp.md).
- **ISO FTR / CRR / TCR / TCC obligations (D561, migration `0527_iso_ftr_obligations.sql`):**
  D417/D516 `SidedInstrument`/`Side` obligation booking and atomic cross-book /
  cross-path Side deduplication (`IsoTransmissionRightInstrument`,
  `IsoNodeCongestionSide`, `IsoPathCongestionSide`, `IsoFtrAcquisitionSide`),
  explicit nodal-curve / path-spread / mark-to-auction valuation (with NYISO `-1`
  congestion sign and DST-safe actual fixing), generic scenario-shock risk and
  durable async risk worker parity, upfront and TOU-weighted pro-rata
  acquisition billing with atomic SQL payment conservation, reviewed CSV/JSON
  auction award intake, native participant-account operating-hour congestion
  funding computed strictly from certified DA hourly LMP actuals (plus separate
  excess congestion / annual true-up distributions), and presentation-only
  Blotter, New trade, Award intake and Account funding workflows. See
  [ISO FTR / CRR / TCR / TCC obligations](docs/iso-ftr-obligations.md).
- **ISO FTR / CRR options, ARRs, auction bid staging and ISO credit (D567, migration `0533_iso_ftr_options_arrs_bids_credit.sql`):**
  capability-gated FTR/CRR options (`IsoPathCongestionOptionSide` +
  `IsoTransmissionRightInstrument.CreateOption`, refusing options in non-option
  ISOs such as NYISO/ISO-NE/SPP), deterministic 30-digit Bachelier normal
  spread-option pricing (`BachelierSpreadCall`, `NormalDistribution.Pdf`),
  option MTA and path option marks, explicit ERCOT Hub/LZ vs. Protocols §7.9.1.2
  derated Resource-Node admission and certified hourly billing determinants,
  generic `RiskEngine` positive Gamma and durable async risk worker parity, LSE
  Auction Revenue Rights (`IsoArrInstrument`/`IsoArrSide`) with atomic
  MW-conserving self-schedule conversion into zero-cost FTR obligations
  (`POST /api/iso/ftr/arrs/convert`), immutable pre-auction bid portfolios with
  live merit-order reconciliation, clean-room `IsoPjmFtrCredit` (`pjm_ftr_credit_v1`)
  and `IsoErcotCrrCredit` (`ercot_crr_credit_v1`) `InternalEstimate`
  methodologies in **Risk → Margin**, and presentation-only **Bid portfolios**,
  **ARRs & conversions**, and **FTR options & ERCOT §7.9.1.2** workflows. See
  [ISO FTR / CRR options, ARRs, auction bid staging, and ISO credit assessment](docs/iso-ftr-options-arrs-credit.md).
- **ISO Virtuals & Convergence Bids — INC, DEC, PJM UTC & ERCOT DAM PTP (D574, merged in PR #560, migration `0538_iso_virtuals_and_utc.sql`):**
  D417/D516 two-Side `IsoVirtualInstrument` (`IsoVirtualDaAwardSide` +
  `IsoVirtualEnergySide` / `IsoVirtualPathSide`) covering single-node Virtual
  Supply (`INC`) and Virtual Demand (`DEC`) across all seven sealed ISOs,
  two-node PJM Up-to-Congestion (`UTC`) with an explicit congestion-only vs.
  congestion-plus-marginal-loss toggle, and ERCOT DAM Point-to-Point (`PTP`)
  Obligations; exact 23h/24h/25h DST and fixed-EST MISO operating-day slot
  compilation; exact rational 12×5m == 60m RT LMP equivalence (refusing
  conflicting or ambiguous RT sources), ERCOT 4×15m SPP and CAISO 4×15m FMM
  settlement; intraday RT forward and uniform `DART = DA - RT` spread-mark
  valuation with generic `RiskEngine` and durable async `--risk-worker` parity;
  bounded 1 MB / 10,000-row CSV/JSON daily award intake with atomic multi-strip
  booking; immutable SHA-256 DART settlement determination receipts; and
  presentation-only Blotter (`VIRTUAL` pill, `ISO virtual DART P&L` tile,
  23h–25h detail matrix) plus **Virtuals & UTC** and **Virtual award intake**
  tabs. Manual booking searches and pages pricing nodes within its selected
  market; manual and staged-strip booking capture explicit forward/DART curve
  bindings, and Up-to-Congestion is admitted only for PJM. ISO charge-code
  statements (Slice 5), capacity/ancillary products
  (Slice 6) and DA/RT physical schedules/IBTs (Slice 7) remain unimplemented.
  See [ISO virtuals and convergence bids](docs/iso-virtuals-and-utc.md).

### P&L, scenarios and portfolio risk

- **P&L and risk:** futures execution P&L and swap/PPA PV using pinned actuals
  and projections. [Trading P&L](docs/trading-pnl.md) compares two retained close
  contexts with attribution, table-backed FX reporting (D552) and an
  explicit Run then Save workflow; unsupported scope refuses rather than silently
  excluding holdings. Connected quote, computed-output and FX scenarios (`FxShift`,
  D552; durable `risk.job_fx_tables` pinning under D563 and FX-only sensitivity
  runs with `bumps = []` plus bookable FX Forward/Swap holdings under D565)
  calculate delta and gamma from shared scenario PV evaluations; generated-close
  jobs retain mixed futures-and-swaps reports. Interactive and queued portfolio
  risk also cover supported PPA, gas, crude, LNG, ISO FTR/option/ARR and FX
  hedge bindings; generated gas, crude and LNG closes refuse.
  A delta ladder shows each shocked contract's totals by book and measure, see
  [the delta ladder](docs/delta-ladder.md). P&L explain currently attributes price
  delta/gamma, supported volatility and mixed effects, and explicit parallel-rate
  rho, with time diagnostics. Unsupported smile, correlation, nonparallel-rate and
  rate-convexity effects remain in the residual. Listed-option price shocks hold each series' calibrated
  volatility: up/down PV does not resample the fitted smile or recalibrate to a
  shocked settlement. Explicit volatility scenarios exist only for supported
  consumers. See [attribution limits](docs/trading-pnl.md#current-explain-and-volatility-policy).
  Whole-book P&L refuses books containing independently owned gas; supported
  trade-specific reports remain available. Cross-clock Transport and custody
  comparisons also require continuations that are not yet supported. See
  [physical P&L limits](docs/trading-pnl.md#physical-gas-and-accounting-boundaries).
- **Curve shock defaults:** exact curves own dated price policies; supported
  volatility sources retain their distinct dated shock defaults. D551
  adds model-step policies, ordinary curve-edit authority, configured
  backend resolution and retained receipts, plus parallel yield rho in P&L explain.
  Deployment qualification remains separate. See
  [curve risk settings and the IR delta/FX plan](docs/curve-risk-settings.md).
- **Joint stresses and cross-gamma:** named scenarios move multiple factors
  together, with book/holding P&L and loss. Selected finite differences calculate
  delta, gamma and mixed-factor gamma at half, nominal and double steps, retaining
  agreement diagnostics. Interactive and durable runs share reports. Supported gas
  exercise-right scenarios also admit explicit volatility shifts. See
  [joint scenario risk](docs/joint-scenario-risk.md) and
  [gas exercise risk](docs/physical-gas-side.md#exercise-rights-d448).
- **VaR / expected shortfall:** guided portfolio/book/trade setup,
  visible editable defaults, automatic end-of-day history alignment, official-close
  priority with explicit approved price-type alternatives, aligned-factor coverage
  grids and correlation/covariance graphics; see [how to run VaR](docs/risk-factor-history.md#guided-var-setup-d301)
  and [the parametric model](docs/parametric-risk.md). Full-PV
  [Monte Carlo](docs/monte-carlo-risk.md) adds explicit seeded correlated Gaussian
  shocks, full PV and convergence/sampling diagnostics. Optional
  [PCA / hybrid qualification](docs/pca-hybrid-risk.md) adds loadings, residual
  diagnostics and every-path candidate comparisons with user-selected fallback
  and cost. [Hybrid Monte Carlo valuation](docs/pca-hybrid-risk.md#hybrid-monte-carlo-valuation-d311)
  separately predicts the distribution with sampled full-PV validation and visible
  approximate/observed/fallback graphics. Fallback starts off and requires explicit
  opt-in. Full-PV
  [historical simulation](docs/historical-risk.md) adds empirical loss distributions,
  signed book/trade allocations, sample PV drilldown and a matching normal comparison
- **Lifecycle-aware horizon risk:** supported historical and Monte Carlo runs
  project to the next configured close, accounting for eligible margin, expiry,
  physical/ownership transitions and cash. Explicit price-path and cash-carrying
  policies separate no-shock economic P&L from market-only change. Hypothetical
  events never write actual settlements or payments; event-aware parametric risk
  remains open. See [economic horizon risk](docs/lifecycle-delivery.md#economic-horizon)
  and [projection contracts](docs/lifecycle-projection.md).
- **Volatility fitting, surface definitions, product bindings, shocks and option analytics:**
  calibrate each listed series to its settlement; fit a quadratic log-moneyness
  smile per expiry, with fit residuals, term structure, rich/cheap heat maps and
  linked 3D views. Background fit jobs retain inputs, revisions and per-series
  delta/gamma/vega/relative-vega/theta. Under
  [D513](docs/decisions.md#d513--volatility-surface-definitions-and-dated-absolute-default-shocks)
  and
  [D514](docs/decisions.md#d514--certified-per-product-volatility-surface-bindings-and-opt-in-surface-backed-option-valuation)
  (merged on `master`, Increments 1 and 2 of
  [D512](docs/decisions.md#d512--volatility-surfaces-as-priced-market-objects)),
  **Reference Data → Curves → Surface definitions** governs versioned surface
  definitions, dated default volatility shocks and certified per-product surface
  bindings in `market_data` without requiring `ReadTrades`, D408 option analytics
  consume each definition's pinned active default shock, and portfolio Risk offers
  explicit opt-in surface-backed option valuation (`vol_surface_bound_v1` /
  `surface-bound-v1`) with pinned worker replay and bit-for-bit parity against
  default `option_implied_volatility_held_v1`. Under
  [D518](docs/decisions.md#d518--parallel-volatility-surface-shocks-relative-defaults-dual-vega-analytics-and-volatility-layered-price-steps)
  (merged on `master`, PR #461, Increment 4), surface definitions also support
  dated `relative` default shocks `(0, 0.5)` alongside `absolute`, D408 option
  fits/positions/strategies compute both `vega` and `relativeVega` from one
  parallel surface axis without doubling tree solves, and opt-in
  `vol_surface_bound_v1` portfolio Risk admits parallel `absolute` (`vega`,
  `CCY / vol pt`) and `relative` (`relativeVega`, `CCY / 1% vol`) surface shocks
  and sequential additive/multiplicative volatility stress layers with
  volatility-layered `PriceSteps` refresh.  Under
  [D521](docs/decisions.md#d521--scheduled-close-triggered-volatility-surface-fitting-sweeps)
  (merged on `master` via PR #462 / PR #466, Phase B, not yet deployed),
  **Jobs → Volatility surface close sweep** (`vol_surface_close_sweep_v1`) adds
  explicit per-session close-triggered fitting enrollments that dispatch
  standard `vol_surface_fit_v1` jobs into `risk.jobs` under minimal
  surface-fitting authority (no `AmendTrade`/`BookTrade`; no agents) while
  unconfigured sessions fit nothing. Under
  [D522](docs/decisions.md#d522--sticky-moneyness-volatility-dynamics-transport-wing-rules-dynamics-named-greeks-and-pl-option-volatility-attribution)
  (merged on `master` via PR #466, Increment 3; not yet deployed),
  surface definitions add an explicit nullable `transport_wing_rule`
  (`model_continuation_v1` or `refuse`, zero backfill), opt-in
  `vol_surface_bound_v1` portfolio Risk (sensitivity, joint
  scenarios/derivatives, interactive and queued) takes an explicit
  `volatilityDynamics` (`sticky_strike_v1` or `sticky_moneyness_model_v1`),
  stated by every request where the choice applies and starting at sticky
  strike in the Risk page and saved-definition forms (amended 2026-12-06), with
  smooth-model smile transport, curve-stress `PriceSteps` refresh and
  dynamics-named Delta/Gamma/Cross-gamma measures, and Trading P&L offers
  explicit opt-in fixed-strike versus fixed-moneyness option volatility
  attribution (`opening_central_greeks_with_volatility_v1`). Under
  [D528](docs/decisions.md#d528--model-parameter-and-per-slice-volatility-surface-vegas)
  (merged on `master`, Increment 5, migration `0479_vol_surface_slice_and_model_shocks.sql`;
  not yet deployed), opt-in `vol_surface_bound_v1` portfolio Risk adds
  per-expiry-slice parallel shocks (`target.slice`) and model-declared
  smile-parameter vegas and stress layers (`a` level, `b` slope/skew, `c`
  curvature) with collinearity refusal (`vol_surface_shock_collinear`),
  gap-expiry refusal (`vol_model_param_unfitted`), worker replay parity and
  progressive-disclosure Workbench controls. Under
  [D537](docs/decisions.md#d537--curve-volatility-term-structures-opt-in-atm-surface-bindings-hrco-unified-curve-marks-and-joint-volatility-risk-increment-8-slice-8a)
  (merged on `master`, Increment 8 Slice 8A, migration `0489_curve_volatility_term_structures.sql`),
  monthly curve volatility marks become
  first-class curve volatility term structures with dated shock defaults and
  whole-curve/monthly-bucket vegas, outright curves gain explicit opt-in ATM
  (`k = 0`) listed-surface bindings (`listed_surface_atm_v1`), heat-rate call
  Risk can explicitly select unified heat-rate curve marks while retaining the
  published pair-mark policy,
  `PortfolioVolatilityMarket` pins surface and curve-vol bindings across worker
  replay, and Joint Risk admits volatility derivative axes (Vega, Volga, Vanna,
  Cross-volga) and named `surfaceVolatility` scenarios. Under
  [D559](docs/decisions.md#d559--raw-svi-volatility-smile-model-and-explicit-static-arbitrage-check-policies-increment-6)
  (merged on `master`, Increment 6, migration `0525_vol_surface_svi_and_arbitrage.sql`),
  surface definitions also admit Gatheral Raw SVI smiles (`smile_svi_raw_v1`,
  five shockable parameters) and explicit static-arbitrage check policies
  (`report` | `refuse`: discrete strike monotonicity/butterfly, European OTM
  parity, continuous `g(k)` / Roger Lee wing checks, and same-underlying
  calendar monotonicity). The option strategy
  view combines legs on one expiry/underlying and accepts an explicit volatility
  shift. See [volatility surfaces](docs/vol-surfaces.md) and
  [listed options](docs/futures-options.md).
- **Correlation and stochastic risk modeling:** aligned historical factors feed
  explicit sample covariance/correlation estimation, parametric risk, correlated
  Gaussian Monte Carlo and PCA/loadings/residual diagnostics. Separately authored
  monthly vol/correlation marks feed supported gas-right and heat-rate-call pricing.
  A marks editor is not an automatic calibration of those pricing inputs. See
  [covariance estimation](docs/parametric-risk.md), [PCA](docs/pca-hybrid-risk.md)
  and [mark boundaries](docs/curve-marks-editor.md).
- **Risk jobs, Docker Swarm mini-grid and FTR-scale compute kernel (P48A–D):**
  queue mixed-book runs, apply nested
  stresses, inspect retained results or cancel work. A registered pool runs one or
  two workers on eligible nodes, with heartbeats, diagnostics, drain controls and
  replacement/retry. Node details explain unavailable controls; a searchable
  console shows authorized worker events and scheduled jobs offer run history.
  Node cards show owners their active risk method and admitted books, with a link
  to the retained job. Workers process complete runs; one calculation is not split
  across the grid. Queued reports above the former 30 MB limit use verified chunks
  and reconstruct complete results for inspection/export. Merged P48A–D
  accelerators add packed LZ4 `curve_grid_slabs` with monthly RANGE+BRIN
  partitioning (`0504`), opt-in `deterministic_binary64_v1` static book risk
  with persisted numerical receipts (`0524`, currently compiling financial swaps,
  listed futures options and heat-rate calls alongside default exact-rational
  repricing) and `SealedCurveModelCache`, Side-level sparse CSR dispatch with
  intra-hub spread cancellation skipping, `LowRankFactorMonteCarlo`, and the
  `.NET 10` SoA curve DAG and FTR compute kernel (`FtrSoaEngine`; further
  ultra-scale persistence wiring, distributed sharding and native kernels are
  outside this repository's plan beyond baseline exact-rational risk). Specific multi-minute, two-node synthetic workloads are qualified;
  general capacity remains unqualified.
  See [risk execution](docs/risk-engine.md),
  [FTR-scale architecture](docs/ftr-scale-architecture-design.md),
  [measured grid workloads](docs/managed-risk-pool.md#target-grid-workload-evidence-2026-11-30)
  and [adding a worker node](docs/managed-risk-pool.md#adding-a-worker-node).

### Workbench, history and access

- **Blotter** opens on **Find trades** with **Active** selected. This includes
  future starts and uses contract expiry or, where none is recorded, the end
  of delivery at the selected close. Choose **Expired**, clear the stage for
  all trades, or combine stages with **Original** or **Amended**.
  Select portfolios, books,
  indexes, instrument types and commodities in searchable multi-select lists.
  Only indexes used by readable trades in the selected books appear. Search
  within the results or explicitly show all trades. A named view can reopen
  automatically in this browser. Close Summary, Details or Charts with × and
  use **Restore layout** to recover the default panes. Unfiltered trade views
  preview booked positions while valuation runs, with bounded pricing memory
  and bounded parallel PPA, gas and swap calculations. A PPA
  booking gives the page back once saved, its booked row pending until its
  values arrive (D517). Opening a
  new future reads its current catalog without repricing the portfolio. PPA frame
  choices and discount receipts avoid repeating dense market inputs. The
  [automated journey benchmark](docs/hosted-journey-benchmark.md) measures fresh
  sign-in, complete grid paint, curve rendering and booking-form readiness;
  [synthetic results](docs/verification.md#futures-entry-bounded-blotter-pricing-and-ppa-responses-d495)
  do not establish hosted latency or concurrent-user capacity. Filters, pivots, saved views,
  charts, exports, docked trade details,
  pop-out, maximize/restore for every pane, shared portfolio/book selectors, personal
  sidebar pins and backend-prepared close-out drafts. Side schedule tables show
  every Side across months, with filters and calculation detail. Physical delivery,
  Gas outlook and PPA details also expose cross-month tables and backend pivots
  over all authorized records, including unread pages. Saved schedule pivot views,
  charts and drill-through remain open. Inspection exposes
  pricing, source/calculation detail and native lifecycle state
  for swaps, PPAs, gas, crude and LNG; unsupported values retain explicit reasons.
  See [the workbench](docs/blotter-workbench.md) and
  [Side inspection limits](docs/side-schedules.md#implementer-contract-d353)
- **Dashboard (D569):** clickable market-data and trade tables, delivery
  schedules, selected power tools and news/status sections alongside curve
  levels/history and saved risk ladders. Drag, resize, dock and group widgets;
  the assistant can propose new widgets from the catalog. External headlines
  need a connected source. See [implemented widgets and limits](docs/market-dashboard.md).
- **Perspectives (D545 Phase 1; D562 Phase 2A):** account-owned
  sidebar curation strictly within one workspace (built-in permission-filtered
  desk presets `All`, `Power & ISO` including ISO LMPs & auctions, `Gas`,
  `Crude`, `LNG`, and `Risk & Settlements` including FX markets, plus personal
  sidebar groupings, pinned Blotter views, landing views and review-and-confirm
  AI assistant proposals), backed by panel-scoped assistant prompt governance
  (`assistant.prompt_panel_scopes`, 18,000-character combined open-panel prompt
  budget) and canonical composite `page_report` (`turns_v24`, `panelId` tool
  targeting); see
  [desk perspectives design](docs/superpowers/specs/2026-12-06-desk-perspectives-and-skins-design.md)
- **History:** browse supported market and trade history at explicit business and
  knowledge times; trading-history cutover boundaries refuse earlier trade contexts.
  Close-based views use the latest close in force for the selected session and
  business day, including in historical views. Each signed-in tab keeps its
  **As of** selection. **Working data** keeps the market date and convention
  and resolves the close in force now. **Back** restores the previous cutoff and chosen close.
  Saved calculations retain their original inputs. See [historical context](docs/context.md)
  and [regional closes](docs/regional-closes.md).
- **Close details** show which revision was in force at the applied knowledge
  cutoff and when it was recorded. Expand the close convention for the exact
  recording time and earlier revisions visible at that cutoff.
- **Live corrections:** push updates through the shared header context, with visible refresh/stale status; [policy and limits](docs/live-calculation.md)
- **Asynchronous reads:** selected curve, trading, Risk and option-strategy reads complete
  independently through correlated SSE responses, with per-view progress and
  cancellation. Commands and durable jobs retain their existing contracts;
  see [coverage and limits](docs/async-reads.md)
- **Access control:** roles enforced by PostgreSQL row-level security, with people
  and AI agents as separate principals. Agent actions require an explicit delegation.
  In **Users & access**, administrators who also manage agents can check
  [effective permissions](docs/ai-assistant.md#checking-agent-access) for a
  person across published versions, including the roles and consent behind each result.
- **Programmatic API (v1, D531):**
  admin-issued, SHA-256-hashed, expiring, revocable scoped bearer tokens for
  `human` and `service` principals (live scope-and-role intersection; no write
  or admin scopes), cookie-isolated stateless `/api/v1/*` endpoints for context
  resolution, market closes, curve evaluation/shapes/history, trading
  directory/positions/blotter/trade reads, portfolio risk and durable risk jobs,
  plus a live OpenAPI 3.1.0 schema at `GET /api/v1/schema` and a dedicated
  **Administration → Users & access** token management and OpenAPI contract
  console backed by `GET /api/admin/tokens/schema`; see
  [programmatic API (v1)](docs/programmatic-api.md)

### Assistants and administration

- **Page assistant:** bounded delegated reads, human-approved business proposals,
  page guidance, selection questions and presentation walkthroughs, plus recorded
  conversations, provider configuration and usage accounting. You can allow it
  to search your own chat history in Personal Settings. Walkthroughs use
  supported native controls and stop at unsaved edits. They can fill an unsaved
  futures, swap or futures option ticket from terms you state (option tickets:
  D535); booking stays with you. On P&L explain the assistant can use the bounded
  saved-report summary or read the full report through an outline and named parts
  (D536). Deployment qualification remains separate. See
  [workspace operations](docs/assistant-workspace.md) and
  [walkthrough limits](docs/assistant-walkthroughs.md)
- **Agent curve drafts:** authorized agents can read curve ingredients, prepare a
  pinned preview and propose a bounded custom-curve draft. Saving uses the ordinary
  authorized operation after explicit human approval; publishing remains a person’s action
- **Assistant configuration:** versioned agents, explicit consent/delegation,
  installation-owned application/page/tool prompts, provider capability and
  pricing configuration, provider tests and usage accounting. Installed adapters
  cover OpenAI, Anthropic, Google, xAI and Meta under their admitted model contracts.
  No real token prices ship. See [provider adapters](docs/provider-adapters.md)
  and [assistant configuration](docs/assistant-workspace.md#configuration).
- **Issue reporting:** signed-in users submit reports under an explicit
  administrator policy choosing `local_database` (workspace PostgreSQL storage,
  working without an external tracker) or `public_repository` (the
  installation's one configured GitHub repository), in `review_required` or
  `automatic` mode. Assistants can draft reports for human authorization, and
  opt-in agent versions with explicit user consent can submit directly under
  automatic policy with local-only provenance; workspace administrators review
  all reports and can publish local reports to the public repository.
  See [issue reports](docs/issue-reports.md).
- **Jobs and infrastructure:** create and amend bounded scheduled jobs, inspect
  runs and retained outcomes, pause/resume/cancel/run again, manage collection
  schedules, and drain approved workers. Registered container jobs use approved
  execution profiles; retries and uncertain outcomes retain their original
  identities. See [jobs and infrastructure](docs/automation.md).
- **Private pilot mode:** invited user accounts and scheduled PJM and ERCOT day-ahead
  and real-time price collection; see [private pilot operations](docs/hosted-pilot.md)
- **Operating settings and profiles:** versioned assistant/access policies under
  separate administration permissions, account-owned display preferences, explicit
  process/connection budgets, and server-supplied risk/request limits. Timestamp
  displays and manual instant entry use the profile timezone, including knowledge
  cutoffs, trade tickets and physical views. Repeated local hours require an
  explicit offset choice, while contractual dates and market clocks
  retain their own meaning. See [time and schedules](docs/time-and-schedules.md).
  Gas, crude
  and LNG execute retained instrument schedules under their exact commodity contracts;
  see [implemented consumers and remaining work](docs/operational-limits.md)
- **Core and product module boundaries (D570 Stage 0):** `docs/module-ownership.json`
  and `tools/check_module_boundaries.py` enforce `OpenEtrm.Shared` isolation,
  SQL migration module headers and ownership direction after `0534`, and
  non-rising coupling baselines across `lng`, `crude`, `power` and `gas` ahead
  of Stages 1–6 module isolation.

## In progress

Development status as of **2026-12-08**; these workstreams are separate from the
implemented inventory above and do not establish deployed capabilities.

- **Storage extrinsic modeling (Slice 8B):** Slice 8B commercial gas storage extrinsic
  valuation (`gas_storage_1f_trinomial_dp_v1`, `gas_storage_2f_lsmc_v1`, and
  `gas_storage_rolling_intrinsic_cso_v1` consuming Slice 8A curve-volatility
  term structures through shared `ConnectedScenario` Delta, Gamma, Vega and
  Joint Risk) is merged on `master` in PR #564
  ([D576](docs/decisions.md#d576--extrinsic-commercial-gas-storage-valuation-and-policy-governance-increment-8-slice-8b);
  deployment qualification remains separate); multi-curve/smile-surface storage
  extensions remain open. See the [model scope](docs/gas-storage-contract.md#extrinsic-valuation-d576)
  and [remaining-term valuation](docs/gas-storage-contract.md#started-term-valuation-and-in-term-plans-d602).
- **Heat-rate/toll & battery extrinsic modeling (Slices 8C–8D):** Slice 8C
  extrinsic thermal power tolling (`thermal_toll_2f_lattice_dp_v1`,
  `thermal_toll_2f_lsmc_v1`, and `thermal_toll_1f_spark_lattice_dp_v1`
  consuming Slice 8A curve-volatility term structures and cross-curve
  correlations through shared `ConnectedScenario` Power/Fuel Delta, Gamma, Vega
  and Joint Risk) is merged on `master` in PR #572
  ([D577](docs/decisions.md#d577--extrinsic-thermal-power-tolling-valuation-and-policy-governance-increment-8-slice-8c)),
  and Slice 8D extrinsic battery storage optimization
  (`battery_1f_ou_lattice_dp_v1`, `battery_2f_lsmc_v1`, and
  `battery_rolling_intrinsic_spread_v1` with explicit cycling degradation and
  interactive Workbench visuals across Battery, Thermal, Gas Storage, and
  Operating Facilities) is merged on `master` in PR #573
  ([D579](docs/decisions.md#d579--extrinsic-battery-storage-optimization-cycling-degradation-and-policy-governance-increment-8-slice-8d);
  deployment qualification remains separate for both); ISO ancillary reserve
  co-optimization (coupled to ISO Slice 6) and started-term metered
  thermal/battery dispatch lifecycles remain open. Existing daily heat-rate
  calls remain their separate European spread-call strip product. See
  [extrinsic thermal tolling](docs/structured-power-trading.md#extrinsic-thermal-tolling-valuation-d577),
  [extrinsic battery storage](docs/structured-power-trading.md#extrinsic-battery-storage-optimization-d579),
  [heat-rate scope](docs/heat-rate-call-option.md#extrinsic-modeling-scope)
  and [operating rights](docs/operating-facilities.md).

## What's not built yet

**ISO power products:** Slice 1 ISO market topology, versioned pricing nodes,
exact-rational node remaps, multi-component LMP validation/spreads and
unit-basis-aware auction clearing marks ([D548](docs/iso-topology-and-lmp.md)),
Slice 2 FTR/CRR/TCR/TCC obligation booking, valuation, generic scenario risk,
acquisition billing, award intake and participant-account operating-hour
funding ([D561](docs/iso-ftr-obligations.md)), and Slice 3 FTR/CRR options
(Bachelier spread-option engine, option MTA, ERCOT Hub/LZ vs. §7.9.1.2 RN
derating), LSE ARRs with atomic self-schedule conversion, pre-auction bid
staging with merit-order reconciliation and clean-room PJM/ERCOT credit
assessment in **Risk → Margin** ([D567](docs/iso-ftr-options-arrs-credit.md))
are merged on `master` (deployment qualification remains separate).
Slice 4 daily operating-day ISO virtuals and convergence bids (`INC`, `DEC`,
PJM `UTC`, ERCOT `DAM PTP`) with 23h/24h/25h DST + fixed-EST MISO compilation,
12×5m == 60m RT LMP equivalence, ERCOT 4×15m SPP, CAISO 4×15m FMM, generic
`RiskEngine` & worker parity, bounded 1 MB CSV/JSON award intake, and immutable
DART determinations is merged on `master` in PR #560 (D574, migration `0538`;
deployment qualification remains separate; see
[ISO virtuals and convergence bids](docs/iso-virtuals-and-utc.md)). ISO charge-code
settlement reconciliation (Slice 5), capacity/ancillary products (Slice 6) and
DA/RT physical schedules/IBTs (Slice 7) remain outside current product coverage.
Virtual PPAs are a separate, supported contract type. Transmission scheduling
is explicitly TBD in the [Scheduling roadmap](docs/scheduling-roadmap.md).
The implementation records do not establish performance as the sole remaining
FTR blocker.

**ISO settlement charges are planned front-to-back scope.** Energy/deviation,
ancillary-service, uplift/make-whole, transmission/congestion, capacity/performance
and administrative lines need market-specific charge codes and billing determinants.
The proposed [ISO settlement modules](docs/iso-settlement-charges.md) cover statement
versions, estimates, resettlements, disputes, payment reconciliation and accounting
handoffs. Importing an official amount, independently calculating it and matching
cash are separate capabilities; none is established by an LMP feed alone.

**Crude parcel and LNG cargo accounting:** receipt lots and certified cash,
Slice 1 independent crude/liquids parcels, splits, API MPMS 11.1 custody
measurement and many-to-many trade allocations
([D533](docs/crude-parcels-and-measurement.md)), and landed-cost stages F1–F5
(cost calculator, accounting-book enrollment, reviewed acquisition/freight
adoption, immutable operational cost statements, late freight replacement
bridges, embedded **Parcels & movements** operational cost UI and operating-date
`crude_parcels` assistant parity;
[D544, D554, D566, D573](docs/crude-parcel-cost.md), merged through PR #565)
are merged on `master`; F6 operational cost-phase qualification (D599, CP01–CP26,
populated `0491`→`HEAD` upgrade preservation, live assistant E2E and CI routing)
is implemented on branch `codex/parcel-f6-20261214`, pending integration.
Parcel combinations, full in-transit/terminal inventory, pipeline apportionment
and linefill, tank blending, accruals/AP/AR/journals/COGS/close and consolidated
cross-asset settlement/close UI (F7–F11), voyage/charter charges,
laytime/demurrage, LNG heel/boil-off and LNG cargo landed-cost/inventory
allocation remain open. See
[parcel and cargo accounting](docs/parcel-cargo-accounting.md) and the
[crude parcel delivery plan](docs/crude-parcel-plan.md).

**NGLs:** no qualified NGL booking, operating or settlement workflow is implemented.
The publication placeholder is non-executable. Y-grade and purity-product trading,
component accounting, processing/fractionation, residue gas/fuel/shrinkage,
processor statements and inventory costs are intended scope requiring their own
contracts and independent examples; see [NGL coverage](docs/parcel-cargo-accounting.md#ngls-component-and-processing-accounting).

**FX-linked products and fuller P&L attribution:** currency-specific yield curves,
user-supplied FX spot/forward tables, explicit direct/triangulated conversion,
persisted `fx_convert` custom curve nodes, reporting-currency translation,
symmetric FX Delta/Gamma, durable `risk-worker` FX table pinning and bookable
FX Forward and FX Swap hedges are merged on `master`
([D552](docs/decisions.md#d552--first-class-user-supplied-fx-tables-connected-fx-conversion-symmetric-fx-risk-and-the-fx-markets-workspace),
[D563](docs/decisions.md#d563--durable-fx-risk-job-table-pinning-and-persisted-fx_convert-custom-curve-nodes),
[D565](docs/decisions.md#d565--cross-currency-sidedinstrument-legs-and-bookable-fx-forward-and-fx-swap-hedges)).
Cross-currency commodity settlement, quanto/compo/cross-currency HRCO products
(Phase 4A), FX maturity cash-settlement lifecycle and observed forward/basis
calibration remain open.
A CAD-linked index payable in USD needs explicit FX terms; a currency label alone
selects no payoff. Governed volatility surface
definitions, dated default shocks driving D408 option analytics
([D513](docs/decisions.md#d513--volatility-surface-definitions-and-dated-absolute-default-shocks)),
certified per-product surface bindings with explicit opt-in surface-backed
option valuation (`vol_surface_bound_v1` / `surface-bound-v1`,
[D514](docs/decisions.md#d514--certified-per-product-volatility-surface-bindings-and-opt-in-surface-backed-option-valuation)),
parallel `absolute`/`relative` surface volatility shocks, `relative` defaults
and dual `vega`/`relativeVega` analytics
([D518](docs/decisions.md#d518--parallel-volatility-surface-shocks-relative-defaults-dual-vega-analytics-and-volatility-layered-price-steps)),
scheduled close-triggered fitting
([D521](docs/decisions.md#d521--scheduled-close-triggered-volatility-surface-fitting-sweeps)),
smooth-model sticky-moneyness dynamics and opt-in fixed-strike / fixed-moneyness
option volatility P&L attribution
([D522](docs/decisions.md#d522--sticky-moneyness-volatility-dynamics-transport-wing-rules-dynamics-named-greeks-and-pl-option-volatility-attribution)),
per-slice parallel shocks and model-parameter (`a`, `b`, `c`) vegas and stress
layers ([D528](docs/decisions.md#d528--model-parameter-and-per-slice-volatility-surface-vegas)),
first-class curve volatility term structures, opt-in ATM (`k = 0`) curve-to-surface
bindings, HRCO unified curve marks and Joint Risk volatility axes /
`surfaceVolatility` scenarios (Increment 8 Slice 8A,
[D537](docs/decisions.md#d537--curve-volatility-term-structures-opt-in-atm-surface-bindings-hrco-unified-curve-marks-and-joint-volatility-risk-increment-8-slice-8a)),
and Gatheral Raw SVI smiles (`smile_svi_raw_v1`) with explicit `report` | `refuse`
static-arbitrage checks (Increment 6,
[D559](docs/decisions.md#d559--raw-svi-volatility-smile-model-and-explicit-static-arbitrage-check-policies-increment-6))
are merged on `master` (hosted deployment qualification remains separate).
Off-anchor / OTC volatility surface coordinates (explicit
strike interpolation, strike extrapolation, strictly same-underlying time
interpolation, shared time-bracketed scenario risk and
`POST /api/vol-surfaces/coordinate` inspection/pricing) (Increment 7) are
merged on `master` in PR #563
([D575](docs/decisions.md#d575--off-anchor--otc-volatility-surface-coordinates-increment-7);
deployment qualification remains separate). Extrinsic commercial gas storage
valuation (`gas_storage_1f_trinomial_dp_v1`, `gas_storage_2f_lsmc_v1`,
`gas_storage_rolling_intrinsic_cso_v1`, shared `ConnectedScenario` risk and
`gas_storage_extrinsic_present_value` measure) (Increment 8 Slice 8B) is
merged on `master` in PR #564
([D576](docs/decisions.md#d576--extrinsic-commercial-gas-storage-valuation-and-policy-governance-increment-8-slice-8b);
deployment qualification remains separate). Extrinsic thermal power tolling
valuation (`thermal_toll_2f_lattice_dp_v1`, `thermal_toll_2f_lsmc_v1`,
`thermal_toll_1f_spark_lattice_dp_v1`, shared `ConnectedScenario` risk and
`thermal_toll_extrinsic_present_value` measure) (Increment 8 Slice 8C) is
merged on `master` in PR #572
([D577](docs/decisions.md#d577--extrinsic-thermal-power-tolling-valuation-and-policy-governance-increment-8-slice-8c);
deployment qualification remains separate). Extrinsic battery storage optimization
(`battery_1f_ou_lattice_dp_v1`, `battery_2f_lsmc_v1`,
`battery_rolling_intrinsic_spread_v1`, explicit cycling degradation policy,
shared `ConnectedScenario` risk and `battery_extrinsic_present_value` measure)
(Increment 8 Slice 8D) is merged on `master` in PR #573
([D579](docs/decisions.md#d579--extrinsic-battery-storage-optimization-cycling-degradation-and-policy-governance-increment-8-slice-8d);
deployment qualification remains separate). ISO ancillary reserve co-optimization
for batteries, and fuller vomma, skew-slope, correlation and non-parallel rate
effects in P&L explain remain planned increments in
[D512](docs/decisions.md#d512--volatility-surfaces-as-priced-market-objects).
See [currency scope](docs/currency-and-price-units.md),
[FX curves and reporting-currency P&L](docs/fx-reporting-design.md),
[volatility surfaces](docs/vol-surfaces.md) and
[P&L scope](docs/trading-pnl.md#current-explain-and-volatility-policy).

**Cross-margining, collateral and certified official IM remain planned in
separate bilateral and cleared phases.**
Swap payment netting is implemented; it creates no margin assessment, margin
call or collateral account. Clean-room `MarginAssessment` adapters, synthetic
loopback proxies and the live **`Risk → Margin`** workbench (`NativeScenarioScan`,
`LocalSpanRiskArray`, `BcbsIoscoSchedule`, `IsoPjmFtrCredit`, `IsoErcotCrrCredit`)
produce explicitly labelled `InternalEstimate` results alongside clearing-statement
reconciliation (D519, D527, D532, D567). Persisted bilateral CSA agreements, thresholds/MTAs,
broker add-ons, operational margin calls, cash/security collateral custody and
collateral reconciliation are not implemented. See the
[design](docs/cross-trade-netting-margin-design.md),
[phased plan](docs/cross-trade-netting-margin-plan.md) and
[margin adapters](docs/margin-adapters.md). Internal stress
estimates, external calculations, clearing statements and customer calls retain
separate identities; an IM result is not proof of collateral movement.

**Inventory costing and financial accounting:** WACOG means **weighted
average cost of gas**. Owned-gas quantity lots exist, but WACOG cost pools,
withdrawal/COGS allocation and cost-based realized margins do not. Crude F1–F5
(merged through PR #565, with F6 cost-phase qualification D599 on branch
`codex/parcel-f6-20261214`, pending integration) delivers operational parcel
landed-cost allocation, late freight revision bridges, embedded workspace UI and
operating-date assistant parity, while accrual accounting journals, AP/AR
matching, COGS recognition, accounting-period close (F7–F11), financial
statements and qualified US GAAP/FASB or hedge-accounting policies are not
implemented. Full shadow P&L
reconciliation against anticipated and received physical statements remains open,
including monetary differences caused by settled quantities differing from
booked notionals. See [accounting scope](docs/accounting-policy-boundary.md#current-gas-accounting-coverage).
Power, crude and LNG also lack qualified financial-accounting postings; their
implemented valuation measures and commercial cash workflows have the separate
[commodity boundaries](docs/accounting-policy-boundary.md#power-crude-and-lng-accounting-coverage).

Open product work includes heat-rate call exercise and settlement, valuation of
started storage rights from measured inventory, and dispatch and metered performance for
structured power rights. Broader futures settlement, inventory costing,
post-delivery crude valuation and PPA cash acceptance and payment also remain open.
External pipeline connectivity, operator storage-statement reconciliation, broader
crude movement/blending and LNG terminal/voyage/laytime workflows remain in the
[Scheduling roadmap](docs/scheduling-roadmap.md).
Other gaps include EVT and operating backtests, broader agent credential
management, broader workload and installation qualification, and general swap/PPA
portfolio execution from compact retained programs. See the
[delivery plan](docs/plan.md). If you want to help with any of these, start with
[CONTRIBUTING.md](CONTRIBUTING.md).

## Commercial support

LeanETRM is free under Apache 2.0 and will stay that way. If you want help
putting it to work, three things are available from the author.

**Pilot.** We run LeanETRM beside your current system, on your own trades, for
a fixed scope and a fixed fee. Typical scope is one desk and one commodity
through a month-end. You get a written comparison of valuations, positions and
P&L against your system of record, and a list of what would have to be built
before production.

**Implementation.** Product coverage for your book, integrations with your
market data, scheduling and accounting systems, data migration, and the controls
and sign-on your security team requires.

**Support.** Ongoing fixes, upgrades and new products under an annual agreement.

The hosted release evidence does not qualify your book or integrations. A pilot
establishes what your installation would still need before production.

Contact: Joe Isaac, [joe@trustygenius.com](mailto:joe@trustygenius.com) or
[LinkedIn](https://www.linkedin.com/in/jmisaac).

## Quickstart

You need the .NET SDK pinned in `global.json`, Node with npm (version in
`.node-version`), Python 3.12+ with assertions enabled and PostgreSQL 19.
CI runs on Ubuntu 24.04.

```sh
git clone https://github.com/zerodrift/leanetrm.git
cd leanetrm
python3 tools/run_preview.py --pg-bin /path/to/postgresql/bin --dotnet /path/to/dotnet
```

Open the `http://127.0.0.1:PORT` address it prints. You start as a read-only demo
user. Use **Curves & prices** and the header's close-session/date controls to
inspect the synthetic market. To book trades or correct prices, switch demo users
under **Profile → Preview access**; **New trade** opens the product booking workflows.

The preview builds the app, creates its own throwaway PostgreSQL cluster seeded with
synthetic data, and deletes it when you stop it with Ctrl+C. It never connects to an
existing database.

With Docker instead of local toolchains, the [preview container](docs/preview-container.md)
runs the same launcher; publish it on host loopback port 8080 exactly as shown:

```sh
docker build -f deploy/preview.Dockerfile -t leanetrm-preview .
docker run --rm -it -p 127.0.0.1:8080:8081 leanetrm-preview
```

To develop in VS Code with the toolchains and PostgreSQL in a container, use the
[development container](docs/dev-container.md).

Add `--with-regional-seed` for [regional currency examples](docs/regional-seed.md):
NYC and UK closes plus working USD, GBP (NBP), EUR (TTF/EEX/EPEX) and CAD (AECO)
curves, swaps, independent discount curves and synthetic user-supplied FX tables.
The preset uses explicitly synthetic 2020 history and preserves the original USD
examples.

For swap payment netting, follow the [workspace walkthrough](docs/cross-trade-swap-netting.md#workspace-walkthrough).
It requires explicit netting-role grants, an agreement, recorded swap determinations
and a financial snapshot covering settlement time. Standard sample trades are not
automatically enrolled or ready to net.

## Docs

- [Default public page and checks](site/README.md)
- [Frontend widget-to-backend operation map and verification](docs/frontend-wiring.md)

**Practitioner coverage**

- [Graphical capability and roadmap map](docs/roadmap.md) (generated from [roadmap-data.json](docs/roadmap-data.json))
- [Front-to-back workflow and commodity coverage](docs/front-to-back-coverage.md)
- [Crude parcel, LNG cargo and NGL accounting](docs/parcel-cargo-accounting.md), [parcel landed costs](docs/crude-parcel-cost.md) and [parcel delivery plan](docs/crude-parcel-plan.md)
- [ISO market topology, pricing nodes, multi-component LMPs and auction clearing marks](docs/iso-topology-and-lmp.md)
- [ISO FTR / CRR / TCR / TCC obligations](docs/iso-ftr-obligations.md)
- [ISO FTR / CRR options, ARRs, auction bid staging, and ISO credit assessment](docs/iso-ftr-options-arrs-credit.md)
- [ISO virtuals and convergence bids (INC / DEC / PJM UTC / ERCOT DAM PTP)](docs/iso-virtuals-and-utc.md)
- [ISO/RTO settlement charges and reconciliation](docs/iso-settlement-charges.md)
- [Accounting coverage and policy boundary](docs/accounting-policy-boundary.md) and [shared accounting close](docs/accounting-close.md)
- [Netting, margin methodologies and collateral design](docs/cross-trade-netting-margin-design.md)
- [Multi-currency valuation, FX tables, hedges and remaining accounting scope](docs/currency-and-price-units.md)
- [FX curves, user-supplied tables, hedges and reporting-currency P&L](docs/fx-reporting-design.md)
- [Regional currency examples (USD, GBP/NBP, EUR/TTF/EEX/EPEX, CAD/AECO)](docs/regional-seed.md)

**Design**

- [Architecture and domain contracts](docs/architecture.md)
- [Delivery plan and acceptance criteria](docs/plan.md)
- [Decisions, proposals and unresolved choices](docs/decisions.md)
- [Historical context and temporal data](docs/context.md)
- [Connected curve calculation, booked projections and scenarios](docs/connected-calculation.md)
- [Valuation context and scenario layers](docs/valuation-context-layers.md)
- [Runtime context cutover (ephemeral contexts)](docs/ephemeral-context-cutover.md)
- [Unit instruments, reusable Sides and trade bindings](docs/instrument-contracts.md)
- [FTR-scale risk and storage architecture (P48)](docs/ftr-scale-architecture-design.md)
- [Events and lifecycle](docs/lifecycle.md)
- [Market model proposal and key linkages](docs/market-model.md)

**Implementation**

- [Current implementation and verification](docs/implementation.md)
- [Asynchronous workbench reads: coverage, protocol and limits](docs/async-reads.md)
- [Blotter workbench](docs/blotter-workbench.md)
- [Description-driven deal ticket (physical gas) and FX hedge ticket](docs/deal-ticket.md)
- [Scheduled financial swaps](docs/financial-swap-quantities.md)
- [Financial swap settlement and P&L](docs/swap-settlement.md)
- [Cross-trade swap payment netting and shared-table workflow](docs/cross-trade-swap-netting.md)
- [PPA and heat-rate portfolio consumers](docs/demo-instruments.md)
- [Heat-rate call options](docs/heat-rate-call-option.md) and [commercial gas storage](docs/gas-storage-contract.md)
- [Structured power operating rights, hedges and REC inventory](docs/structured-power-trading.md)
- [Physical gas booking and quantities](docs/physical-gas-side.md) and [Transport rights](docs/gas-transport-financial.md)
- [Physical crude booking](docs/physical-crude.md), [delivery-to-cash operations](docs/physical-crude-operations.md) and [parcels, scheduling & API MPMS 11.1 measurement](docs/crude-parcels-and-measurement.md)
- [Physical LNG cargo booking and valuation](docs/physical-lng.md)
- [Native curve definition authoring and publication](docs/curve-definitions.md) and [custom curves](docs/custom-curves.md)
- [Audited interval series and regional DST power import](docs/interval-data.md)
- [Market dashboard and saved risk runs](docs/market-dashboard.md)
- [Booked executable schedule storage and remaining cutover](docs/booked-side-programs.md)
- [Business scenarios, settlement gaps and shared scenarios](docs/business-scenarios.md)
- [Market-data contracts](docs/market-data.md)
- [Exchange connectors, regional settlement intake and DST power import](docs/exchange-connectors.md)
- [Reference data and futures](docs/reference-data.md)
- [CME/ICE futures example](docs/exchange-futures.md)
- [Listed American and European options on futures](docs/futures-options.md)
- [Volatility surfaces](docs/vol-surfaces.md)
- [Time, delivery calendars and TOU](docs/time-and-schedules.md)
- [Schedules and contract sequences](docs/schedules-and-contract-sequences.md)
- [Physical power curves, hourly settlement and current limits](docs/power-curve-composition.md)
- [Booked peak and shaped ATC close comparisons](docs/power-booked-roll.md)
- [Power example and its limits](docs/power-preview.md)
- [Risk calculation benchmark](docs/risk-benchmark.md)
- [Large dependency-graph benchmark](docs/connected-graph-benchmark.md)
- [Curve risk settings, parallel rate attribution and FX risk](docs/curve-risk-settings.md)
- [Nested market scenarios and durable risk jobs](docs/risk-engine.md) and [Risk workspace](docs/risk-workspace.md)
- [Native one-session parametric VaR/ES](docs/parametric-risk.md)
- [Full-PV historical simulation VaR/ES](docs/historical-risk.md)
- [Full-PV Monte Carlo VaR/ES](docs/monte-carlo-risk.md)
- [PCA diagnostics and hybrid qualification](docs/pca-hybrid-risk.md)
- [Identity, agent login kinds and authorization](docs/security.md)
- [Reference schema and disposable verification](db/README.md)

**Operations**

- [Physical operations workspace](docs/physical-workspace.md) and [common delivery view](docs/physical-delivery-view.md)
- [Manual gas delivery operations](docs/gas-delivery-operations.md)
- [Final daily gas cash determinations and corrections](docs/gas-cash-billing.md)
- [Shared facility quantities, physical Side allocations and operating limits](docs/facility-quantity-ledger.md)
- [Regional close sessions and historical-view policy](docs/regional-closes.md)
- [Workspace assistant operations and human approval](docs/assistant-workspace.md)
- [Ask view: full-screen assistant](docs/ask-view.md) (implemented, off by default)
- [Assistant digests and presentation walkthroughs](docs/assistant-walkthroughs.md)
- [Connected-curve cutover prerequisites](docs/connected-calculation.md#adopting-the-schema-cutover)
- [Jobs, workers and infrastructure](docs/automation.md) and [managed risk worker pools](docs/managed-risk-pool.md)
- [Private pilot operations](docs/hosted-pilot.md)
- [Operating policies, user preferences and process configuration](docs/operational-limits.md)
- [Local verification and CI](docs/verification.md) and [CI impact selection](docs/ci-impact.md)

The documents distinguish implemented contracts, dated verification and proposed
work. Historical plans and benchmark environments are not current setup instructions.
The [hosted release baseline](docs/hosted-pilot.md#verified-release-baseline) records
what was verified on leanetrm.com; committed features can be newer than that release.

## Development

LeanETRM is built to be maintained primarily by AI, with human customization and
contributions welcome. Explicit contracts, schema invariants and thorough behavior
tests are the durable assets. We prioritize correct behavior, speed and exhaustive
verification ahead of stylistic polish; internal code is meant to be improved or
replaced, not treated as precious. Unit tests with independently derived
expectations, backed by integration and end-to-end checks, let stronger models
refactor or rewrite internals over time without breaking documented behavior.

Read the [project instructions](AGENTS.md), [architecture](docs/architecture.md) and
[delivery plan](docs/plan.md) before changing the application.

- `python3 tools/check_standalone.py` checks dependency boundaries.
- Add `--check` to the preview command to run the HTTP integration checks, then clean up.
- `npm test --prefix web` runs presentation checks, including isolated browser-control
  checks when `CHROME_BIN` names an installed browser. The complete verification
  command passes its explicit `--browser` selection to these checks.
- [Local verification and CI](docs/verification.md) has the complete check command
  and hosted-runner boundaries.
- [Feature evidence](docs/feature-evidence.md) covers short UI recordings, shared
  acceptance flows and local PR follow-up.

## Contributing

Small fixes are welcome. Sign off contribution commits with `git commit -s`
under the [Developer Certificate of Origin](https://developercertificate.org/).
See [the contribution guide](CONTRIBUTING.md); designated core contributors also
sign the [Core Contributor Agreement](CLA.md).

[GOVERNANCE.md](GOVERNANCE.md) explains how decisions are made, and
[MAINTAINERS.md](MAINTAINERS.md) lists individuals with commit access. Everyone
taking part follows the [Code of Conduct](CODE_OF_CONDUCT.md). Report
security vulnerabilities privately under the [security policy](SECURITY.md).

## License

Copyright (c) 2026 Trusty Genius LLC.

Licensed under the [Apache License, Version 2.0](LICENSE); see [NOTICE](NOTICE)
for required attribution notices.

LeanETRM is software, not trading, financial, legal or accounting advice. As
sections 7 and 8 of the license state, it is provided "as is", without
warranties, and the copyright holder and contributors are not liable for how it
is used. You remain responsible for your own trading decisions, valuations,
reports, and anything you submit to an exchange, ISO, regulator or
counterparty, including drafts an assistant prepares for your approval. Paid
services are governed by their own written agreement.

The local frontend uses pinned public presentation dependencies for its trading
grid and analytical charts. The build serves their assets locally and includes
required license notices under `web/dist/vendor`. Business calculations remain
in the managed backend; see [implemented capabilities](docs/implementation.md).

All third-party company, product, exchange, clearinghouse, market-data vendor,
market-operator, standards-body, protocol and methodology names referenced in
this repository are trademarks, registered trademarks or copyrights of their
respective owners and are used strictly for descriptive identification of public
markets, open standards and planned interoperability scope (D556, D580).
LeanETRM is not affiliated with, sponsored by, certified by or endorsed by any
of those organizations, ships no third-party software, logos, copyrighted
standards text or licensed data, and live integration requires the
installation's own agreements, licenses and credentials. See
[third-party disclaimers](docs/front-to-back-coverage.md#third-party-trademarks-copyrights-and-disclaimers).
