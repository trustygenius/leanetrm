# Risk results workspace

D289 delivers the first report-workspace increment over the existing shared
market-factor and instrument-PV calculation path. It adds no statistical engine,
financial policy, permission, storage table or migration.

D365 makes Risk a sidebar section with one entry per function: **Reports**,
**P&L explain**, **Scenarios & Greeks**, **VaR / ES** and **Run history** (plus
the dedicated **Margin** analytics workbench added in D532/D567 for booked
futures margin and clean-room ISO PJM FTR / ERCOT CRR credit estimates). The
five portfolio-risk entries are views of one page, so moving between them
neither reloads nor discards anything and asks no leave question. The
assistant's page report names the view shown and, on Reports only, the retained
report open there; Looking at reads "Risk ·" and the view, and Back reopens it
(D392). A compact bar states the portfolio, book and trade scope for all five
and opens the controls below on demand. A finished run or an opened report
shows Reports; a submission awaiting confirmation shows Scenarios & Greeks.
Worker nodes are managed from Administration › Jobs.

Risk owns its book/portfolio selection and run editor. The header selects the
market close and financial context. Empty book and portfolio selections explicitly
mean all readable books; selecting both uses the same intersection as the Blotter.
An unavailable scope cannot silently become an all-books run. Missing market
selection prevents new calculations while retained reports remain independently
readable under current authority.

D292 adds **Portfolio → Book → Trades** selection. A portfolio groups books;
a book holds trades. The trade list follows the chosen parents and retained
context, grouped by book with trade reference and product labels. Choose
**All trades in these books** or **Choose individual trades** (up to 256).
The list shows 100 trades per page and keeps selections across pages.
Before submitting a report, check the selected trade reference or count
in the setup panel. An individual
selection includes every held instrument binding of each trade, including an
option's separate premium. Empty individual selection disables Run; it never
means all trades. Changing a parent clears the individual choices and requires
a new choice. Unreadable identities are shown unavailable, rather than omitted
or replaced with invented trade references. Where identity itself is unauthorized,
the directory withholds it and marks the whole-book scope unavailable; authorized
individual choices remain usable.

The editor is the same component used in the Blotter. It offers the existing
held-contract, parallel-curve and custom up/down shocks, with explicit sizes and
optional nested stresses. D295 adds named joint scenarios and selected Greeks
with explicit mixed pairs and half/nominal/double agreement tolerances. All sizes
and tolerances require an explicit choice. Parent stresses remain visible for
custom and joint modes. It retains the backend catalog's conventions, numerical
policy and complete captured context. The owning source is revalidated before
every submission. A market/context replacement invalidates the catalog.

A held-contract, parallel-curve or custom shock is refused with `risk_bump` when
it is smaller than two price steps that a holding in scope declares for a price
it moves (D395). The report reads each delta and gamma from one up and one down
move, and a [tree-priced option](futures-options.md) bends once per price step,
so a smaller move reads the tree's grid. The refusal names the target and the
smallest shock that is taken; the size is never changed for the person. Nested
stresses are not differenced and take any size. Where one moves a price that
declares a step, the shock must span two steps at the stressed price.

## Reports and graphics

Risk opens a recent completed run matching the chosen scope and market close
when one is available. Candidate selection requires every unique part, matching
scope/context and completed state. The retained report's exact snapshot is checked
before automatic selection, and so is the backend's statement, on each job it
reads in full, that the run was valued under the pricing policy the risk catalog
states: a run requested under another policy is opened from Reports and runs,
never as the scope's current report (D396). An older or unrelated report is never
substituted as a current calculation. The directory is bounded; it is not a complete archive.
Matching includes the exact trade subset. A retained subset never becomes a
whole-book report; its caption states its captured selection independently of
the current filters. Multipart display and export also require matching subsets.

The shared report widget appears in Risk and in the Blotter's **Full risk report
and graphics** section. The Blotter opens a newly calculated report once
above the panes for the active read. The control stays available when
Summary is closed. Reviewing an older job does not trigger automatic opening.
The widget presents backend delta, diagonal gamma and up/down
P&L as sensitivity ladders or heatmaps, with accessible exact report data and
factor-to-position/side-binding drill-through. A report that values options
states in its heading the option valuation policy its run selected, in plain
labels: pricing method, volatility source, calibration fallback and option
prices, with the volatility dynamics where the report states them. One that
values options without stating that policy in full says it is not recorded. Units, valuation measures,
currencies and market-factor/computed-output coordinates remain separate.
Independent shocks overlap and have no browser-computed portfolio total.

Graphics show at most 64 factors and 16 book series at once. Tables page at
100 rows. These are labeled display windows over the retained report, not changes
to its financial scope or coverage. Selecting a metric, native unit or window
does not run a new financial calculation. Plot coordinates are approximate;
tooltips and tables preserve backend exact and display strings.

A sensitivity report with curve shocks also carries a **Pivot** of the value on
screen (D587). **Pivot rows** and **Pivot columns** each choose one of Curve,
Delivery period, Book, Measure and Shocked factor; the dimension on one axis is
disabled on the other, and **Swap rows and columns** exchanges the two. The
pivot arranges every moved book total of every curve
factor of the report, not only the 64-factor display window, and reads nothing
the report does not state:

- A curve is the factor's curve code. It is named when every factor of that
  curve gives the same name and is shown by its code otherwise; two curves of
  one name carry their codes.
- A delivery period is the factor's contract dates, or a delivery bucket's own
  dates, worded as the report words a period. A whole-curve shock is **Whole
  curve**, a selection of points without one contract's dates is **Selected
  curve points**, and a factor of any other shape is **Delivery period not
  stated**. No factor is placed in a period it does not state.
- Books and measures are told apart by their identities, not their names.

Nothing is added. A cell that several values fall in lists them, each with the
factor, book or measure that tells it from the others, and each with its unit
when the pivot's values do not share one. There is no total row, column or
cell. A dash marks a cell where no shock moves a listed book measure. At most
36 columns are drawn and 12 values listed in one cell; each limit is stated
where it applies and is a display window, like the graphics' own. One dimension
on both axes, a report whose shocks move no book measure, a delivery date that
cannot be read, or a factor naming no single curve gives its reason in place of
the table. The choice of dimensions stays while the widget shows one report
after another and is not saved. Volatility and FX shocks, joint and statistical
reports, and running or unavailable runs have no pivot.

Coverage appears beside the report: excluded positions and reasons, missing or
failed parts, running/cancellation states, and unavailable results. Missing
exclusion evidence or inconsistent context, snapshot, scenario or factor identity
refuses display. A missing scope prevents a complete-coverage claim. An absent
part never becomes a zero result. Work counters and worker configuration notes
live in expandable diagnostics.

D295 uses the same widget for named scenario loss/P&L ladders and book heatmaps,
and selected delta/gamma/cross-gamma graphics. Exact tables retain all three step
estimates, native sensitivity units, requested tolerances and backend agreement.
Selected scenario/pair detail shows the underlying trade/instrument bindings.
Each joint run is one complete report; missing sample or binding receipts refuse
display. Native measures and currencies remain separate.

## Retention and recovery

**Run now** is an interactive result for the current visit. **Queue as job** uses
the existing durable, idempotent operation and worker. Queuing does not provision
a worker. Every part's request identity is allocated and retained before the first
POST. Unknown submissions survive a reload in actor/workspace-scoped session
storage; only pending requests and job metadata are kept there, not report bodies.
Storage failures keep the in-memory request and show an explicit warning to keep
the page open and reconcile it. They do not claim successful reload recovery.

Recovery reauthorizes and rereads known jobs, reconciles unknown request IDs, and
can resume unsent parts through the same original run/ordinal identities. A retry
does not create a second run or replace an unconfirmed identity. Explicitly giving
up setup edits does not discard unconfirmed writes. Account/context generation
checks prevent delayed responses from populating a different view.

Retained links use `#risk/job/<exact job ID>`, including the exchange selector in
links from a popped-out Blotter. They open that job and its listed run siblings
under their captured context. Missing siblings remain visible. A link grants no
authority and does not share another actor's private report. Header/scope
differences are labeled, and changing the embedded retained-job selection updates
the displayed address. Exports reread every part under current authority.

## Remaining work

The pivot (D587) covers curve shocks only. It names a curve from its factors'
labels because the report states a factor's curve by code and its name only
inside the label; a report that stated the curve's name and every factor's
period as fields would remove that reading. It has unit and browser-harness
tests against synthetic reports; a browser acceptance flow against a running
preview and its recording are not yet added. Saved arrangements, charts of a
pivot and export are not provided.

The [joint-scenario and selected mixed-derivative operation](joint-scenario-risk.md)
is integrated through admission, retained workers and graphical reports (D291,
D295). Migration 0172 needs a separately qualified schema release.
The [aligned factor history panel](risk-factor-history.md) (D296) prepares the
shared selected scope's exact common changes, shows coverage and rejected
intervals, graphs one dated factor and exports a reauthorized manifest. All history
choices are explicit; insufficient history is unavailable. This read/export panel
does not add a durable report archive or statistical worker.
[Parametric VaR/ES](parametric-risk.md) (D299) now uses that history with explicit
native finite differences, sample covariance and drift/confidence/tail policies.
Risk shares Gaussian density, signed book/factor contributions, in-sample linearized
losses and correlation/covariance graphics, plus a paged archive of completed statistical
reports. Unavailable scope/history or unstable deltas retain diagnostics without
risk estimates. [Hybrid Monte Carlo valuation](pca-hybrid-risk.md#hybrid-monte-carlo-valuation-d311)
adds a separately selected approximate distribution and observed full-PV panel.
EVT and rolling backtests remain subsequent increments. No production throughput is claimed.

When a statistical report has multiple native measures or currencies, the
overview lists each pair's VaR and expected shortfall separately. The selector
changes the detailed charts and allocations. The overview stays visible and
does not add across measures or currencies.

## Guided parametric setup (D301)

The primary **VaR / ES** action opens the shared selected scope with visible
editable starting settings: 99% confidence, six months, one business-day horizon,
zero drift and 60 minimum common changes. A sole business calendar is selected
automatically. **Scenarios and Greeks** opens the existing deterministic editor.

**Run VaR** prepares exact end-of-day price history automatically;
**Preview price coverage** is optional. Official daily closes are selected
initially. Permitted alternatives are ordered explicitly, remain on the pinned
source, and appear beside missing-official diagnostics in the colored factor grid.
Actual observation timestamps and changes between unlike price types remain
visible. The report offers correlation or covariance with exact native units.

Advanced controls expose drift, the minimum history and finite-difference
settings. All settings are sent and retained explicitly; API missing-field
validation, insufficient-coverage refusal and uncertain-command recovery remain
unchanged. See [the walkthrough and sampling contract](risk-factor-history.md#guided-var-setup-d301).

D305 adds [full-PV historical VaR/ES](historical-risk.md) through this same captured
scope/history/PV and retained-worker infrastructure. Guided setup selects the
method, automatically aligns history, and optionally compares the identical study
to sample-mean delta-normal. Historical reports graph empirical probabilities and
losses, expose book/trade quantile/tail allocation and drill through every sample's
factor moves and native PV bindings. The completed archive discovers statistical methods;
current authority is checked for report reads and export. Rates, time and current
option calibration remain frozen. Historical repricing does not imply hybrid
Monte Carlo valuation, EVT or an operating backtest workflow.

## Full-PV Monte Carlo (D307)

VaR setup also offers [Monte Carlo](monte-carlo-risk.md), sharing automatic EOD
history, explicit price-type priorities and the native report/archive workflow.
Visible path/seed controls and selected drift accompany full-PV loss distribution,
convergence, conditional sampling bounds, book/trade allocations, calibration
matrices and indexed path/holding drilldown. Scope-aware starting paths include
base, native result, option and PPA work. Reauthorized exports retain complete
shocks and exact PV evidence; the shared Blotter renderer keeps statistical
reports separate from factor up/down cells. Production schema rollout is separate.

## PCA / hybrid qualification (D308)

The optional [Monte Carlo analysis](pca-hybrid-risk.md) displays standardized
loadings, explained market variance, ideal residual/cross covariance and
reconstruction diagnostics. All native factor delta exposure remains, including
low-variance residuals. Actual quantized PC vectors define selected diagonal and
mixed curvature; every generated path still receives full PV. Comparison widgets
show native VaR/ES, path/tail error, whole-valuation fallback and measured reference
versus added fitting work. D309 starts **Allow full-PV fallback** unchecked.
Failed qualification stops the run unless the user selects that option; an opted-in
failed shared fitting batch falls back every valuation with its reason. The
selected policy is retained through queue/replay and report export. This mode
qualifies only the captured run and adds work; it does not enable hybrid
Monte Carlo valuation or certify future tails.


## Hybrid Monte Carlo valuation (D311)

Choose the explicit approximate method in VaR setup; review simulation and
validation path counts, components and seeds. Fallback starts unchecked. Failed
checks stop the run unless complete full-PV fallback was explicitly permitted.
The main distribution contains model estimates; the separate validation section
shows observed full PV, sample-only errors and VaR/ES, coverage, PCA/residual
matrices and work. A consented fallback is labelled full PV with its reasons.
There is no inherited binomial interval or whole-tail accuracy guarantee.
The common archive, retained reopen, Blotter and export preserve method and
consent. See [the walkthrough and exact contract](pca-hybrid-risk.md#hybrid-monte-carlo-valuation-d311).

## FX risk and reporting-currency views (D552, D563, D565)

- **Reporting-currency translation and FX shocks (D552, merged on `master`, PR #531):**
  **Scenarios & Greeks** and the Blotter risk editor accept an explicit
  reporting currency and user-supplied FX table (`reportingFx`) plus explicit
  FX rate bumps (`fxBumps`). Reports keep exact native-currency sensitivity
  tables separate while showing translated reporting-currency risk
  (`reportingCurrencyRisk`) and per-pair FX Delta/Gamma with full FX table and
  path provenance.
- **The header's reporting currency (D645, on branch `public/reporting-header`, pending review and merge):**
  a Scenarios & Greeks sensitivity run sends the header's reporting currency as
  `reportingFx`, at the revision of its FX table in force at the Risk scope's
  close and knowledge cutoff (D647, on branch `public/fx-table-in-force`,
  pending review and merge; before it, the newest revision known there), and
  refuses a choice that cannot be used there. While the currency is resolved the progress line says so and no run or
  retained job can be started or opened. Joint runs are sent native and their
  setup line says so. The header offers the currency on P&L explain and
  Scenarios & Greeks only. The Blotter's risk editor runs in native
  currencies, as the Blotter does. See
  [the reporting currency in the header](fx-reporting-design.md#the-reporting-currency-in-the-header).
- **Durable worker FX pinning and native FX hedge risk (D563, D565, merged on `master`, PR #554):**
  Queued runs pin `reportingFx`, `fx_convert` custom curve tables and
  `fxValuation` tables in `risk.job_fx_tables` (`reporting_fx_v1`,
  `custom_curve_fx_v1`, `instrument_fx_v1`), matching interactive results on
  reopen and multipart download. Scopes with FX Forward or FX Swap hedges
  require an explicit `fxValuation` table, support FX-only sensitivity runs
  (`bumps = []` with nonempty `fxBumps`), render human-friendly native FX risk
  tables (`fxRisk` in `web/src/risk-report.ts`) with exact decimal sensitivities
  and Base/Quote discounting receipts, and include `fxRisk` in multipart export
  completeness checks. See [FX curves and reporting-currency P&L](fx-reporting-design.md).
