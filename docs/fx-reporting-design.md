# FX curves and reporting-currency P&L

Status: selected design, 2026-11-30; user-supplied FX tables, connected FX
conversion, reporting translation and symmetric FX risk
([D552](decisions.md#d552--first-class-user-supplied-fx-tables-connected-fx-conversion-symmetric-fx-risk-and-the-fx-markets-workspace),
migration `0520_fx_tables_and_discount_defaults.sql`), durable `risk.jobs` FX
table pinning and persisted `fx_convert` custom curve nodes
([D563](decisions.md#d563--durable-fx-risk-job-table-pinning-and-persisted-fx_convert-custom-curve-nodes),
migration `0529`), and cross-currency `SidedInstrument` FX Forward / FX Swap
hedges ([D565](decisions.md#d565--cross-currency-sidedinstrument-legs-and-bookable-fx-forward-and-fx-swap-hedges),
migration `0531`) are **merged on `master`** (PR #531 and PR #554; deployment
qualification remains separate).
[D509](decisions.md#d509--initial-fx-development-scope) records the initial
scope; [D511](decisions.md#d511--fx-first-delivery-contracts) selects the CIP
curve and P&L contracts; and
[D510](decisions.md#d510--original-and-restated-native-pl-contexts) covers
independent endpoint cutoffs.
[D608](decisions.md#d608--translated-pl-across-knowledge-cutoffs-measured-fee-lines-cash-recognized-at-both-endpoints-and-corrected-opening-rates)
(implemented and merged) measures every line of the translated fee bridge, reads no rate for cash
that cancels between the two endpoints, and states a corrected opening rate
within gross P&L.
[D644](decisions.md#d644--a-persons-default-reporting-currency-and-fx-table)
(implemented on branch `public/reporting-fx-default`, pending review and merge)
lets a person save a default reporting currency and FX table that their forms
start on; see [a person's default reporting selection](#a-persons-default-reporting-selection).
[D645](decisions.md#d645--the-reporting-currency-in-the-header) (implemented on
branch `public/reporting-header`, pending review and merge) moves the
choice into the header, where Trading P&L and Scenarios & Greeks read it; see
[the reporting currency in the header](#the-reporting-currency-in-the-header).
[D647](decisions.md#d647--the-fx-table-revision-in-force-in-the-view)
(implemented on branch `public/fx-table-in-force`, pending review and merge)
has every calculation read the revision of each FX table in force in its view;
see [the FX table revision in force](#the-fx-table-revision-in-force).

Implemented (merged on `master` via PR #531 and PR #554):
- Managed same-anchor CIP FX curves, scheduled fixing selection, exact-date
  settlement, explicit direct/inverse/two-leg paths, reporting P&L over
  complete native points (including translated commission/fee P&L via
  `FxCommissionPnl`) and recorded dated-cash conversion.
- Immutable user-supplied FX spot/forward tables (`FxObservedTable`, migration
  `0520_fx_tables_and_discount_defaults.sql`) with explicit interpolation
  (`fx_table_linear_days_v1`, `fx_table_exact_pillar_only_v1`,
  `fx_table_spot_only_v1`) and extrapolation (`none`, `flat_nearest_pillar_v1`)
  policies, CSV parsing in the managed backend, explicit triangulation path
  discovery/prompts, unit-price + multiplier conversion (`ExactUnitPrice`),
  D238 command receipts and D375 commit-certified knowledge cutoffs.
- Connected calculation graph `ConnectedFxConvert` / persisted `fx_convert`
  custom-curve nodes (`0529`, D563), immutable `GraphSession<T>.WithOverlay(...)`
  and `FxShift` scenarios preserving pre-FX curve digests.
- Durable `risk.jobs` and `risk-worker` FX table pinning (`0529` / `0531`,
  `risk.job_fx_tables` supporting `reporting_fx_v1`, `custom_curve_fx_v1` and
  `instrument_fx_v1` with lease-fenced `risk.read_job_fx_tables`, D375 cutoff
  enforcement and bit-for-bit interactive/worker parity).
- Bookable cross-currency `FxForwardInstrument` (2 `CurrencyCashSide`s) and
  `FxSwapInstrument` (4 `CurrencyCashSide`s) hedges (`0531`, D565) with
  D417/D516 canonical cross-book unit reuse, D542 `trading_ledger.fx_trade_revisions`
  + official view `trading.fx_trade_revisions`, `MultiCurrencyDefaultDiscounting`
  (independent Base and Quote Rate Rho), explicit `fx_two_curve_spot_pv_v1` /
  `fx_observed_forward_pv_v1` policies, `/api/fx/trades/*`, Blotter `fxValuation`
  integration (failing closed with `fx_table_not_selected` when omitted),
  FX-only sensitivity runs (`bumps = []`), native `fxRisk` reporting and the
  presentation-only FX deal ticket / inspection UI (`web/src/fx-trade-view.ts`).
- Live API and UI integration: `/api/fx/*` endpoints (`workspace`,
  `tables/save`, `tables/convert`, `tables/paths`, `fixings/record`,
  `currency-discount-defaults`, `dated-cash`, `reporting-default`, `trades/*`), **Markets → FX
  markets** workspace (`web/src/fx-workspace.ts`), Blotter `reportingFx` and
  `fxValuation`, Trading P&L table-backed `fx` selection, and Portfolio Risk
  `reportingFx` + `fxValuation` + `fxBumps` (`FxPortfolioRisk` base/up/down
  repricing producing exact FX Delta and non-zero inverse-pair FX Gamma).
  Fixing corrections and the workspace tables' columns are corrected
  (implemented and merged); see
  [write forms and fixing corrections](#fx-markets-workspace-write-forms-and-fixing-corrections).

Remaining open: population replay, database/report adapter for `FxDatedCash`,
cross-currency correlation marks / `CorrelationShift`, Black-76 quanto/compo and
cross-currency HRCO payoffs (Phase 4A), FX maturity cash-settlement lifecycle
(`fx_delivery_due`), and hosted deployment qualification.

Known gaps in reporting-currency P&L, recorded with D608:
- **One instant, two rates.** Under `fx_scheduled_final_mid_v1` a holding valued
  at an endpoint converts with the bundle anchored at that instant, while cash
  effective at the same instant converts with the latest bundle released by
  then, which is the previous anchor's until the release time. Cash received
  exactly at the closing instant therefore translates at a different rate than
  the same amount still held. `fx_scheduled_final_mid_v2` (D642, implemented and
  merged) converts cash
  with the bundle of the latest scheduled anchor at or before the cash instant,
  so one instant has one rate. A definition that still names version 1 keeps the
  gap. No interface in the repository authors an FX curve definition under
  either policy; see [fixing selection](#fixing-selection-and-carry).
- **Date-discounted values.** Swaps and FX forwards and swaps discount by UTC
  date, with a factor of one on the close's date, while the endpoint rate of
  D511 is measured from the close instant. D643 (implemented on branch
  `public/fx-date-basis-rate`, pending review and merge) converts each endpoint
  value under a scheduled bundle with the rate on that value's own
  [discount timing](#discount-timing-of-an-endpoint-value). A holding with
  payments on both timings, or on one its factors do not state, is unavailable
  unless it is already in the reporting currency; a funded futures option with
  margin still due is one.
  The Blotter's reporting-currency columns make the same check for each row
  whose own valuation declares a current present value: FX forwards, FX swaps
  and financial, scheduled and cross-commodity swaps booked with discounting,
  however a swap is valued, and futures options with their premium cash. Such
  a row states its `discountTiming`, and each listed reporting rate its `use`.
  A row that states no timing converts with the rate measured from the instant
  and does not read the declared value basis: undiscounted products and futures
  execution P&L.
- **As-known history.** An as-known run reads a rate under both cutoffs for every
  unchanged earlier flow, within the 4,096-query limit of one report.
- **Database-backed checks.** The FX workspace check runs Trading P&L with a
  table-backed FX selection against a database: one and two cutoffs, an opening
  cutoff before the table and a table with no opening-day rate. The Trading P&L
  page selects only that kind of source. Reads from scheduled CIP bundles are
  reachable through the API only. The same check records a synthetic EUR/USD
  fixing and a close retaining it, and reads Saturday and Sunday cash at one
  cutoff, in either order, from that Friday bundle in the store
  (`FxScheduledReceiptChecks`, merged in pull request #657): each receipt states the business day of its
  own payment and replays, and both share the Friday close. It then reads the
  Blotter in EUR from that bundle over HTTP: a USD swap discounted by UTC date
  converts with the dated rate, and an undiscounted swap, FX forwards and an FX
  swap and futures execution P&L with the instant rate. No check runs a
  Trading P&L report from a scheduled bundle, or the translated fee bridge over
  recorded commissions, against a database, and none produces a listed earlier
  flow; the source-state rule and the listing are covered by domain and API
  checks only.

## FX markets workspace: write forms and fixing corrections

`GET /api/fx/workspace` states, under `permissions`, which of the three write
forms **Markets → FX markets** offers the person reading it:

| Flag | Form | Permission | Endpoint that enforces it |
| --- | --- | --- | --- |
| `canWriteTables` | Record or revise FX table | `WriteMarketDefinitions` | `POST /api/fx/tables/save` |
| `canImportFixings` | Record fixing release, on a selected CIP curve | `ImportObservations` | `POST /api/fx/fixings/record` |
| `canSealDefaults` | Set currency discount default | `SealMarketDefinitions` | `POST /api/fx/currency-discount-defaults` |

A flag is true only in a working read: the session has no selected market
context or live pin, the read asks for current knowledge, and the person holds
the permission. The flags only choose what is drawn. Each endpoint requires its
own permission, answers `403` to a caller without it, and answers
`historical_read_only` to a session that views a selected market context.

Implemented and merged (see
[verification](verification.md#fx-fixing-corrections-and-the-fx-markets-page-publicfx-fixing-corrections)):
recording a fixing on a synthetic CIP curve found two defects, both corrected:

- `security.record_fx_fixing` (0520) refused every correction of a fixing,
  because the variable holding the corrected observation is named like a column
  of `market_data.observations`, which PL/pgSQL reports as an ambiguous column
  reference. Migration 0574 renames the variable and changes nothing else. A
  correction keeps the source event, curve, anchor and original publication
  time of the fixing it corrects, names it in `correctsObservationId` with a
  new `sourceRevisionId`, and is a new revision of the same release
  (`firstObservationId`), visible only from its own knowledge time.
- Each of the page's tables (FX tables and their rates, CIP curves, fixings,
  discount defaults and dated cash) passed its rows' identities where the
  shared table takes its column identities, so it drew one column per row: a
  single curve showed only its name, two fixings only their anchor and
  published times. The tables now name their columns, and their rows by the
  record each shows. Dated cash rows stay keyed by position: their item names
  are typed by the person and need not differ.

Remaining:

- The fixing form is drawn for a selected CIP curve, and only the FX workspace
  check's fixture (`tools/check_fx_workspace.py`, which the `fx-markets`
  recording also uses) defines one: the synthetic EUR/USD curve `fx_eur_usd`.
  The ordinary preview defines none, so there it offers the fixing form to
  nobody.
- The browser acceptance flow shows which forms each person is offered, the
  CIP curve table's columns, the prompt for a market close and the editor's
  read-only historical view. It submits none: saving and the refusals are
  checked over HTTP, and the other tables' columns and the forms' saves by the
  page's own test against a supplied workspace read.

### The selected market context and the market date

D646, implemented on branch `public/fx-market-context` (pending review and
merge). The FX endpoints follow the rules every other market page follows:
historical requests keep their selected context and stay read-only, and no read
takes its market date from the clock.

| Request | Working data | Session viewing a selected market context |
| --- | --- | --- |
| `POST /api/fx/tables/save`, `/fixings/record`, `/currency-discount-defaults` | As before | `403` without the endpoint's permission; with it, `422 historical_read_only`. Nothing is recorded. |
| `GET /api/fx/workspace` with no `knownAt` or `knowledgeMode` | Current knowledge at the snapshot's business day, or at `effectiveOn`; `422 fx_market_date` with neither | The selected context, retained as selected, at its own date or an earlier `effectiveOn`; `working` is false and no write is offered |
| `GET /api/fx/workspace` stating a knowledge view | That view; `422 fx_market_date` when neither `effectiveOn` nor `snapshotId` gives its date | Current knowledge is `422 historical_read_only`; a cutoff later than the selected context's, or a later date, is `422 temporal_context`; an earlier cutoff is read under the selected context's bound |
| `POST /api/fx/tables/convert`, `/tables/paths`, `/dated-cash` | As stated; `422 fx_market_date` without `effectiveOn` | As for the workspace read |

The page sends the header's snapshot and no knowledge view, so it reads the
context the header selected. Where the read states `working: false` it shows
**This view is read-only. Return to working data to record FX tables,
fixings or currency discount defaults.** above the tabs and offers no form. With
no market close chosen in working data it shows **Choose a market close in the
header to read FX markets.** in place of the workspace rather than an error.

## The FX table revision in force

Implemented on branch `public/fx-table-in-force` (D647, migration `0576`),
pending review and merge.

A view is one bi-temporal slice: the instant it values at and a knowledge
cutoff. Each FX table revision has an effective instant and a knowledge time,
and a calculation reads, for each table, the revision in force in its view:

| Term | Rule |
|---|---|
| Valuation instant | The instant of the view's market snapshot, never later than its knowledge cutoff; the knowledge cutoff where the view names no snapshot. |
| Visible | Known by the cutoff, on sealed reference data the person may read that is in effect on the view's effective date. Only visible revisions are ranked. |
| In force | Of the visible revisions, the one with the latest effective instant at or before the valuation instant; of two with the same effective instant, the higher revision. |
| Superseded | Visible, effective at or before the valuation instant, and replaced by the revision in force. |
| Effective later | Visible and effective after the valuation instant. |

`GET /api/fx/workspace` states each listed revision's `standing`, and the FX
markets page shows it. The forms offer only the revision in force; the header
offers only tables with a revision in force, and Trading P&L and a Scenarios &
Greeks run resolve its choice to the revision in force in their own view and
suggest its paths there, at its snapshot (D645). A request
names its revision, and every route refuses one that is not in force with
`fx_table_revision`, naming the revision that is; a table with no revision in
force is refused the same way. Nothing is substituted. The calculators read
in the page's view, its historical context or live snapshot and its market
snapshot, as the workspace read does, and keep the market date and selected
context rules above (D646). A custom curve
`fxSource` given as a code reads the revision in force, and one given as
`code@revision` must name it. A queued risk job is admitted only if each
pinned revision is in force at the job's valuation instant.

Trading P&L reads each rate from its own slice. The request names the revision
in force in the closing view, and the server refuses any other, or a table with
no revision in force there, with `fx_table_revision`, and a table the closing
cutoff does not know with `fx_bundle_missing`; each rate reads the revision of that table in
force at the rate's own instant under its own cutoff, and the result's rates
name the revision each one read. A correction known by the closing cutoff and
effective at or before the opening instant appears on the
[opening FX correction](#a-corrected-opening-rate) line. Where no revision is
in force for a rate, or the one in force is recorded on other reference data
than the reporting currency's, the rate is missing and the figures resting on
it are withheld; the revision the request names must be on the reporting
currency's reference data. Retained evidence holds the table as read, without
its standing, so a retained result replays the revision it names.

Remaining: the blotter and the FX trade ticket name a revision through the API
only. See [D647](decisions.md#d647--the-fx-table-revision-in-force-in-the-view)
for the other limits.

## A person's default reporting selection

Implemented on branch `public/reporting-fx-default` (D644, migration `0575`),
pending review and merge.

A reporting currency is an input of a request, with the FX table revision that
converts to it. The application holds no reporting currency of its own, for an
installation, a workspace or a book, and no calculation falls back to one. A
request that names no reporting selection is a native-currency request.

A person may save one default reporting currency and one default FX table for a
market catalog. It decides what a form starts on:

| Step | Rule |
|---|---|
| Save | Profile, "Default reporting currency" and "Default FX table", or `POST /api/fx/reporting-default` with `{requestId, currency, tableId}`; `currency` and `tableId` both `null` clears it. A retried request receives its first outcome and saves nothing; its identity cannot name another choice (`409`). After a save whose outcome is unknown the profile sends any next choice, including a clear. The person needs `ReadMarketData`. The table must have a revision known now that the person can read, and that revision's reference data must define the currency. |
| Offer | `GET /api/fx/workspace` states `reportingDefault` for its date and knowledge cutoff: `{currency, tableId, revision, unavailable}`, or `null` when none is saved. `revision` is the revision of the table in force in that read's view (D647). |
| Start | A form that offers a reporting selection starts on the offered currency and that exact revision, and says that it is the person's default. The header's reporting currency (D645) and the dated cash FX calculator do. |
| Send | The form sends the currency and table revision it shows. The default itself is never sent and never read by a report. |
| Not offered | `unavailable` is `"table"` when the read has no revision of the table in force, at that cutoff or for that person, and `"currency"` when it does not list the currency. The form preselects nothing and says which. Nothing is substituted. |
| Not read | A form whose FX tables could not be read does not know the reporting currency. It says so, and reads them again before it sends a report rather than send one in native currencies. FX tables refused to the person mean native currencies, and the form says so. Of several reads of a form, only the newest is shown. |

The default names the table and not a revision, so it follows the table: a
historical view is offered the revision in force in it, and a new revision is
offered once it is known and in force. The exact revision a report used is in
its request and its result, as for a selection made by hand.

The default is one person's presentation state. Saving the choice already saved
changes nothing, a different choice replaces the earlier one, and no history of
it is kept. It is stored apart from the preference profile, as the default close
convention is, with a foreign key to the FX table's identity. An agent acting
under a delegation is its own principal: it has no default and cannot save one.

The trade blotter stays in native currencies (D645); its request still takes a
reporting selection through the API.

Remaining: the default holds no triangulation paths; Trading P&L takes the single suggested
path for each currency and refuses a table that offers more than one. Trading
P&L lists FX tables for its current date as known at the Risk scope's knowledge
cutoff; it reads them again when that date changes, and (D646) at the cutoff
the run sends when one is typed on the form.

## The reporting currency in the header

Implemented on branch `public/reporting-header` (D645), pending review
and merge. No migration.

The header shows "Reporting currency" beside As of and "FX table" under As of
details, on the Risk views whose next run converts with them: P&L explain and
Scenarios & Greeks. It is market context for this window, like the close: it
is not stored and no calculation reads it.

| Step | Rule |
|---|---|
| Start | The header reads the FX workspace at its own close and knowledge cutoff, again on each entry to Risk, and starts on the person's default as offered there (D644). Without a default it starts on "Native currencies"; with one the view cannot offer it reads "Native currencies · default unavailable", and the pages say why. |
| Choose | A choice made in the header stands until "Use my default", a reload or another person signing in. Saving a different default, from any page, moves the fields the person has not chosen. A chosen currency or table the header's view does not list stays selected under its own name, as not in this view. Choosing a currency with no table opens As of details to ask for one. |
| Resolve | The header names a table, not a revision. Each page resolves it in its own view to the revision of that table in force there (D647), and the header offers only tables with one: Trading P&L at its current date as known at the cutoff its run sends (D646), a Scenarios & Greeks run at the Risk scope's close and cutoff, read in the same step as the run's form. |
| Send | The page sends the currency, that exact revision and the single suggested path for each currency, as `reportingFx`. A currency with several paths is refused. |
| Cannot use | No table chosen, a currency not defined in the page's view, or a table not known there: the page names the reason and refuses to run. Nothing is substituted, including native currencies. |
| Not read | FX tables the header could not read leave its default unknown: a choice made in the header stands, and without one the field reads "Default not known", "Read the FX tables again" reads them again, and runs that would convert stop until a currency or Native currencies is chosen there. Only a refusal of access (HTTP 403) means FX tables refused to the person: native currencies, and the pages say so. |
| Clear | A switch to another person (from the moment it is sent), a new read of the person's permissions, a refusal of the FX tables (`403`) or a loss of market data access returns both header fields and the profile's default fields to their placeholders at once: nothing read earlier stays in the page, even disabled, and a read or save still on its way for the earlier person changes nothing. |

Joint runs (named scenarios, derivatives), VaR / ES and economic runs are not
converted; the backend refuses a reporting selection on them. A joint run is
sent native and its setup line says so where a currency is chosen. The header
does not offer a currency on VaR / ES, or on Reports and Run history, where each
retained run names its own. The dated cash FX calculator keeps its own reporting
currency field: it is that calculator's input.

The trade blotter, its risk editor included, stays in native currencies: it is
for checking trades, and a book's value in the reporting currency is P&L
explain's, which converts each holding's values and lists the rates it applied.

Remaining: the header choice does not survive a reload.

## Value basis and first consumers

Translation must consume a declared measure, valuation instant and funding
context. A factor of one does not identify the measure: genuine PV can have a
unit factor under a selected zero-rate policy.

| Native result | Selected treatment |
| --- | --- |
| Remaining PV at valuation instant t | Convert with the valuation-effective rate on the value's own discount timing, X(t) or X_d(t) ([discount timing](#discount-timing-of-an-endpoint-value)), retaining the native PV and its contract |
| Deterministic nominal cash N payable at exact T > t | Report forward-converted future cash N × F(t,T), clearly labelled with T; PV is N × F(t,T) × D_Q(t,T) under an explicitly selected compatible funding context |
| Due or overdue unpaid cash, T <= t | Reuse the native due/unpaid valuation policy and convert its current remaining PV with X(t); the existing nominal policy gives N × X(t) |
| Generic undiscounted model value, stochastic payoff aggregate, execution P&L or horizon value | No automatic conversion into remaining PV; translated P&L is unavailable until that measure has a qualified conversion contract |

An undiscounted swap, LNG value, option model or lifecycle projection cannot be
made eligible by guessing a cash date. In particular, multiplying a stochastic
foreign payoff estimate by a forward is not a general cross-currency model.
Native diagnostic values remain available under their original meanings.

The managed dated-cash consumer reads **existing recorded currency-cash
memberships**: premiums, determined commissions and finalized settlement
obligations. It displays owned remaining nominal cash and its forward-converted
amount at each future due date, with optional explicitly selected PV. Due unpaid
amounts retain their original due dates and native remaining-value policy; do not
construct a backward forward, move the due date or treat due as paid. Actual paid
amounts are excluded. It consumes the existing Instrument/Side current PV,
preserves native ownership/quantity, and checks numerical funding compatibility
with its selected currency curve. Fully paid cash requires no FX input.
Commissions remain outside gross P&L. This is the executable component consumer
of longer-dated forwards; its database/report adapter remains open.
Future cash from different dates is not summed and labelled present value.

Existing currency-specific rates and Side cash schedules supply the calculation.
The converted reporting projection never changes native economic terms or
discounting. Forward/PV equality requires matching funding conventions.

### Discount timing of an endpoint value

A remaining PV is a value at its valuation instant under one of two timing laws.
Exact-instant discounting (`linear_utc_day_discount_ratio_v1`) measures each
factor from the valuation instant. Dated discounting measures whole UTC days from
the valuation date, so its factor is one for the whole of that date. X(t) is built
from exact-instant factors. Converting a dated value with it mixes the two laws:
a covered receivable sold at the bundle's own dated forward, worth nothing in
either currency, would translate to an amount that is not zero.

Under a scheduled bundle, translated Trading P&L (`fx_gross_pnl_translation_v2`,
D643) converts each endpoint value on the timing its own valuation used. The
timing is read from the discount factors resolved by the exact prepared source
that valued the holding, never from the instrument type:

| Remaining payments of the holding | Endpoint rate |
| --- | --- |
| All discounted from the valuation instant | X(t) |
| All discounted by UTC date | X_d(t), the [dated anchor rate](#forward-and-immediate-conversion) of the same bundle |
| None left to discount: each is due on the valuation date, or the value holds no discounted payment | X(t), as for due unpaid cash |
| Some on each timing | Unavailable, `fx_value_timing` |
| A factor that states no timing: a supplied scalar, a declared payment carried at its face amount inside a value declared present, or payment inputs the engine cannot establish | Unavailable, `fx_value_timing` |
| Any of the above, when the value is already in the reporting currency | No rate is read; stated at face |

- Both rates come from one bundle: the same fixing, pinned rates and
  conventions. The endpoint rule is the same for both: the bundle anchored at the
  endpoint instant, under the endpoint's own knowledge cutoff.
- A holding's opening FX correction is measured on the timing its opening value
  carries, as the opening rate of that timing under the two cutoffs.
- A funded futures option with margin still due has payments on both timings:
  its expiry is discounted by UTC date and its margin dues from the valuation
  instant. In a foreign currency it is unavailable under a scheduled bundle,
  cash-settled or physically delivered, and so is the consolidated total of a
  scope holding one.
- A dated holding whose last payments fall due on the valuation date has no dated
  factor that day and converts with X(t) at that endpoint, as due unpaid cash
  does. The same due amount inside a holding with a later dated payment converts
  with X_d(t), because a holding converts as one value. The two rates differ by
  the interest differential over the part of a day between the anchor time and
  the settlement time.
- The timing is read from the payment inputs a valuation declares. An amount
  carried at face with no declared input is not seen: a funded physical future
  under nominal carrying converts on the timing of its margin due.
- An unavailable holding withholds the consolidated total (`fx_pnl_incomplete`)
  and leaves native figures unchanged.
- An observed table states one rate for a date and no discount timing. Under a
  table every declared current PV converts at the table's rate for the endpoint
  date, as before.
- A value that is not a declared current PV stays unavailable with
  `fx_value_basis` under either source. An FX forward or FX swap booked
  undiscounted declares none, like an undiscounted swap.

## Fixing and curve bundle

Select `fx_same_anchor_bundle_v1`. A bundle contains the ordered exact pair
B/Q (rate in Q per B), mid spot S, source trade date, spot value date s,
**one valuation-effective anchor a**, and exact base/quote discount definitions
and their input receipts. Spot belongs to a; both curves are evaluated at a,
with all underlying observations eligible at or before a. Curve definitions
retain their own day count, compounding, interpolation and numerical policies.

The profile explicitly names the source and regional close session that produces
these complete bundles, including its release schedule and clock. First delivery
seeds a spot observation and both currency curve contexts at every supported
bundle anchor. A raw external fixing is incomplete; neither “latest close” nor
a different session supplies its curves. Older curve valuations require a future
explicit rebasing contract, not automatic reuse. Older pillar observations can
still be valid inputs to a curve explicitly evaluated at a.

Keep observation/valuation anchor a, its scheduled release r, original source
publication p, platform knowledge time and conversion instant u distinct. For
cash require `r <= p <= u` under `fx_scheduled_final_mid_v1`, and `a <= u` with
`r <= p` under `fx_scheduled_final_mid_v2`: a bundle published before its
scheduled release is not the scheduled fixing under either policy. All selected
revisions, and the curve inputs of the selected bundle, must be visible at the
report's cutoff.
A correction can revise evidence for the original anchor, not introduce market
observations after it into frozen carry.

## Fixing selection and carry

Endpoint valuation consumes the exact bundle retained by its selected close,
under either cash fixing policy. Each FX curve definition names the policy that
selects the bundle for cash, and a sealed definition keeps the one it was sealed
with. Under both, the schedule decides which bundle is expected: a missing
expected bundle cannot be skipped in favour of an older one, and corrections
resolve under the knowledge cutoff without replacing source dates.

- `fx_scheduled_final_mid_v2` (D642): cash consumes the bundle of the latest
  **scheduled anchor** at or before payment time u, with a final revision
  visible at the selected cutoff. The payment time no longer limits what can be
  read, as it does not for an endpoint: the bundle may have been published
  after u, and the knowledge cutoff decides. Cash at an anchor instant converts
  at the rate a holding valued at that instant converts at.
- `fx_scheduled_final_mid_v1`: cash consumes the latest scheduled bundle whose
  **release** was due by u, and its original publication must also be at or
  before u. Between an anchor and its release, cash converts with the previous
  bundle; cash between a scheduled release and a late publication has no rate.

For a profile that anchors daily at 16:00 and releases at 16:05, a 10:00 payment
uses the prior day's bundle and a 16:10 payment that day's, under both policies.
A 16:02 payment uses that day's bundle under version 2 and the prior day's under
version 1. The two policies differ only from an anchor until its bundle is
published. An unavailable expected bundle makes the translation unavailable. The
cash profile is explicitly selected, not inferred from either endpoint's region.

The schedule walks back from the local day of u to the latest publication day
whose deciding time, the release under version 1 and the anchor under version 2,
is at or before u. A day it passes over is read at that deciding time alone, so
a clock change that makes the day's other time ambiguous or non-existent does
not stop the walk. The selected day must state both times unambiguously.

The FX workspace lists each curve definition revision with its cash fixing in
plain words, "Latest released fixing" for version 1 and "Fixing of the latest
anchor" for version 2. A P&L report names the definition revision it read, not
the policy.

Version 1 is a supported earlier version
([D541](decisions.md#supported-earlier-versions)): sealed definitions recorded
under it, and results saved from them, keep reading as they were recorded.
Changing a definition's policy is a new definition revision, never a migration.
No interface in the repository authors an FX curve definition, under either
policy: an installation writes the definition into a draft definition revision
itself, as it did before this policy, and no database check reads a scheduled
bundle for a rate.

Select `fx_scheduled_gap_frozen_curves_v1`: carry only through a gap allowed
by that publication schedule, up to **168 elapsed hours from a** under either
fixing policy. The proposed
synthetic fixture includes a longest five-day publication gap; two extra days
provide a protective age ceiling, never permission to skip a due release.
Publication and settlement calendars remain separate. A longer closure requires
another explicit policy version.

Every translation after a, including same-day cash after publication, consumes
the bundle's spot and both curves covering u and s. This cost is intentional:
using raw S as immediate cash would mix spot-value-date money with endpoint PV.
Carried values are derived and retain age, reason and original receipts. Close
capture must explicitly retain any carry; report reads cannot repair missing
close inputs. Actual payment dates are never shifted by FX calendars.

## Forward and immediate conversion

For positive discount factors from the bundle at a:

```text
F(a,T) = S(a,s) × [D_B(a,T)/D_B(a,s)] / [D_Q(a,T)/D_Q(a,s)]
X(a)   = S(a,s) × D_Q(a,s)/D_B(a,s)
X_carried(u) = F(a,u)
X(a) × D_B(a,T) = F(a,T) × D_Q(a,T)
X_d(a) = S(a,s) × Dd_Q(a,s)/Dd_B(a,s)
X_d(a) × Dd_B(a,T) = F_d(a,T) × Dd_Q(a,T)
```

D(a,T) measures time from the anchor instant. Dd(a,T) is the same curve's factor
for the whole UTC days from the anchor's date to the date of T, one on the
anchor's own date, and F_d is the forward built from those factors. X_d is the
dated anchor rate, for a value discounted by UTC date
([discount timing](#discount-timing-of-an-endpoint-value)). For EUR at 5% and USD
at 3%, simple Act/365, spot 1.1 settling in two days, an anchor at 16:00 UTC and
settlement at 22:00 UTC, EUR 1,000,000 converts to USD 1,100,135.57 with X and
USD 1,100,120.53 with X_d.

A current bundle has a=t. The same retained factors supply every route; dates
outside either curve's coverage are unavailable. Zero-basis covered interest
parity is a selected synthetic construction, not a prediction of future spot;
[the BIS describes the parity and basis distinction](https://www.bis.org/publications/cip-fx-swaps-cross-currency-swaps-and-factors-move-basis).
Nonzero basis and observed-forward calibration remain later consumers.

## Settlement calendars and exact currencies

Select pair-specific, versioned source trade-date/value-date rules:
EUR/USD and GBP/USD T+2; USD/CAD T+1. Their settlement-centre calendars are
respectively TARGET/New York, London/New York and Toronto/New York.
These synthetic profiles require qualification; they are not universal market rules.
Each additional populated currency needs its own supported profile.

The initial synthetic T+2 profiles require two eligible foreign-currency days
after trade date, excluding weekends; the final date must also be USD eligible.
The CAD profile requires one CAD-eligible day and a USD-eligible final date.
Thus an intervening USD-only holiday can differ from a holiday on the value
date. Source trade dates are explicit; source day-roll/cutoff rules, DST,
calendar versions and coverage are validated. The first source-date rule uses
the captured source clock's local anchor date with no next-day roll, and an
explicit settlement clock/time resolves the exact spot instant. An unrelated
trade date or a shifted time on the right value date is refused. Production calendars need separate
qualification. First delivery queries exact maturities; it does not generate
standard tenors or adjust existing contractual cash dates.

Use an explicitly selected direct, inverse or triangulated path. Normalize legs
with different spot dates to a common value date before multiplication.
No cross-reference-revision currency mapping exists: refuse it in first delivery,
even when codes match. Same-exact-currency conversion is one. A pair definition
contains two exact currency references; any permitted reference revisions are
explicit in that definition, never matched by code.

## Numerical policy

Select `fx_reporting_leaf_half_even_18_v1`:

- Consume discount factors from their retained rate policy, currently
  `rate_curve_lattice30_to_even_18_v1`; they have already rounded to 18 places.
  Keep X and F as reduced exact ratios of those factors. Do not round the FX rate
  for display and then reuse it in calculation.
- Apply native signed quantity once. Translate each full owned holding/binding
  or cash allocation, then round that monetary leaf **once to 18 decimal places,
  ties to even**. Retain native exact amounts and exact leaf calculation evidence.
  A requested PV uses the unrounded future conversion, not a rounded nominal row.
- Aggregate the resulting scaled integers exactly; never round worker subtotals.
  Stable native leaf identities must be identical across partitions. A correction
  subtracts separately rounded original/revised leaves, not a separately rounded
  correction amount. Display/currency-minor-unit rounding does not feed results.
- Limit reduced per-operation rational numerators/denominators to 4096 bits,
  cancelling before multiplication. Two bounded operands need at most 8192-bit
  product/denominator scratch and 8193-bit addition scratch; reduce and check the
  result after each operation. Check before multiplying a leaf by 10^18 for
  quantization. Admit each aggregate only if the sum of absolute scaled leaf
  values fits 4096 bits; this bounds all intermediate totals independently of
  ordering or partitioning, even when positive and negative leaves cancel.
  The implemented P&L consumer retains original converted leaves through final
  aggregation; its API does not accept worker subtotals as replacement leaves.
- Range failure makes the affected reporting aggregate unavailable, not rounded
  more coarsely. Native results are unaffected. No unbounded portfolio-wide sum
  of rational values or rational rounding errors is required.

A dated cash request and a money conversion name this policy; nothing selects
it for the caller. `POST /api/fx/dated-cash` refuses a request that leaves
`numericalPolicy` out or names it null as malformed (`request_format`), and,
before projecting anything, one that names another policy with
`fx_numeric_policy`. `POST /api/fx/tables/convert` refuses a money conversion
that names no policy or another one with `fx_numeric_policy`, before reading
anything, and states the policy on its result. A unit price conversion is exact
and takes no policy; naming one is refused with `fx_convert_input`. Every
currency the converter, path suggestion and dated cash name, including legs and
path currencies, must be defined, by exact code, in the reference revision of
the table revision they read; any other is refused with `fx_currency` before a
same-currency or path shortcut is taken, and a same-currency amount in a defined
currency converts at one with no pair (D648, on branch
`public/fx-numerical-policy`, pending review and merge).

The translation quantization bound is 0.5 × 10^-18 per rounding operation,
counting both endpoint/version evaluations; a matched difference can contribute
10^-18. This does not bound the rate engine's own approximation error.
Fee bridges retain independently computed local event/subinterval quantization
adjustments, summed as integers. Lifecycle conservation checks also distinguish
bounded leaf-quantization differences from economic movement when an event
splits or merges holdings. Compute such explanations locally without changing
the gross-P&L identity; neither bridge may use an unexplained residual or rebuild
an unbounded exact aggregate merely to calculate roundoff.

## Completeness and failure boundary

Run native accounting and reporting conversion as distinct result sections.
If native accounting is complete but any required FX/basis/date input is missing,
retain native totals, list affected holdings/allocations, and mark the **requested
reporting-currency total unavailable**. Available converted rows are explicitly
partial; do not display their subtotal as the full result. A new source/target
currency combination is a coverage gap, not zero.

Missing FX for one source currency need not hide other native currency totals.
Commission payment translation has its own completeness status: missing fee FX
does not suppress otherwise complete gross reporting P&L. The opening FX
correction and the paid fee balances likewise have their own status. A rate that
no leaf reads is not a missing input: cash recognized unchanged at both endpoints
under one conversion reads none, and an unchanged earlier flow that neither
cutoff can convert from one retained source is listed instead of withholding its
holding ([cash recognized at both endpoints](#cash-recognized-at-both-endpoints)).
Native accounting failures keep their existing refusal behavior. Authorization,
malformed context and integrity failures do not produce financial partial results.
Unavailable optional Greeks affect explanation only, not a complete actual P&L.

## P&L, revisions and fees

Use original endpoint PVs and event-effective cash conversions
(`fx_gross_pnl_translation_v2`, stated on each result; D608, D643). Each endpoint
PV converts on its own
[discount timing](#discount-timing-of-an-endpoint-value):

```text
gross P&L = closing value - opening value + period economic cash
          + prior-cash knowledge adjustments - non-earning transfers
```

Keep native allocation revision/amount/knowledge time separate from FX bundle
revisions. Do not feed translated copies into native `AccountingFlow` or invent
payment revisions when historical FX changes. An unchanged EUR +100 receipt
corrected from 1.10 to 1.12 USD/EUR has native adjustment zero and reporting
prior-cash adjustment USD +2.

### Cash recognized at both endpoints

Each endpoint recognizes its own flows under its own cutoff, so a flow effective
on or before the opening enters twice: subtracted as the opening knew it and
added as the closing knows it. The translation pairs the two by native allocation
identity. A pair with the same amount and effective instant that reads the same
conversion is the same leaf added and subtracted; it is left out and no rate is
read for it. This is an identity, not a policy.

- A restated run has one cutoff, so every flow recognized at the opening is such
  a pair. It reads rates only for the endpoints and for cash after the opening.
  Cash from before FX coverage does not make a restated holding unavailable.
- An as-known run converts an unchanged earlier flow under both cutoffs, which is
  how a corrected rate becomes a prior-cash adjustment. Where neither cutoff can
  read the rate, for the same stated reason and from the same retained source,
  the two unknown rates are one rate and the adjustment is nothing. The flow is
  then listed (`unconvertedPriorFlows`) with the reason, since that was not
  established by converting it.
- For a scheduled bundle the source is established only by a failure the close
  itself settles: no close in force for the leg's fixing day, a close that does
  not match the selected session version and anchor, a close that does not retain
  the selected definition, or a close that does not pin the final fixing. It is
  the same source when both cutoffs meet that failure on the same fixing day with
  the same close in force there, or none at both, on the last leg of the path,
  after reading the same closes for every earlier leg. A leg that fails before
  the last leaves the later legs unread, and they may differ between the
  cutoffs, so no source is established. For a table selection it is the same
  source when both cutoffs resolve to the same revision of the table in force
  at the flow's instant, or both to none (D647). The source
  state each unread rate resolved to is retained with the result's diagnostics.
- A listed flow stands beside the figure that rests on it: a cash flow or
  transfer beside its holding's stated values, a commission payment beside its
  holding's stated commission payments. The result states commission payments
  for each holding as well as in total.
- Anything less stays unavailable: a source that differs between the cutoffs, a
  failure that depends on something else a cutoff resolves (the currency discount
  mapping, the FX profile, release or receipt evidence), a different reason, a
  rate under only one cutoff, or a revised amount or effective instant, which is
  two different leaves.
- A flow is listed only beside the figure it explains. Where the holding's
  translated values or the fee line are themselves unavailable, nothing is listed
  for them.

Commission payments and non-earning transfers are paired the same way within
their own lines.

### A corrected opening rate

An as-known report keeps the opening value at the rate the opening cutoff knew; a
later correction of that rate does not rewrite it. Period cash converts under
closing knowledge, so the correction still reaches gross P&L, through cash
settled after the opening or through the closing value. The report states that
part as `openingFxCorrection`: the opening holdings at the opening rate under the
closing cutoff, less the same holdings at the rate under the opening cutoff, as
two separately rounded leaves. It is a part of gross P&L, never an addition to
it, is nothing in a restated run, and is unavailable alone when the corrected
opening rate cannot be read. Where the native figures are the same under both
cutoffs, this line and the knowledge adjustments on earlier cash and transfers
are the whole difference between an as-known and a restated run of the same
period.
Historical cash corrections appear separately because the native accounting
contract compares accumulated cash facts across cutoffs. This asymmetry is
intentional.

### Fees

Commission balances remain nominal and separate. Native signed unpaid U=A-P,
where A is recognized determinations/reversals and P is payments. The fee
balance bridge (`fx_commission_unpaid_paid_bridge_v2`, D608) is calculated under
closing knowledge and has no residual line:

```text
restated opening unpaid = opening unpaid + opening FX correction
                        + prior corrections + prior FX movement
closing unpaid = restated opening unpaid + determinations + reversals
               - payments + FX movement + rounding
```

- **Opening FX correction** is the opening-knowledge balance at the opening rate
  under the closing cutoff, less the same balance at the rate the opening cutoff
  knew.
- **Prior corrections** are fees and payments effective on or before the opening
  whose recognition differs between the cutoffs, each at the rate of its own
  effective instant. **Prior FX movement** carries those corrections from their
  own rates to the opening rate. The three lines sum to the prior-knowledge
  adjustment and each is calculated from native amounts and selected rates.
- **Determinations, reversals and payments** after the opening each enter at the
  rate of their own effective instant.
- **FX movement** is measured on the native balance outstanding between
  consecutive events: that balance is one leaf, moved from one boundary's rate to
  the next, from the opening endpoint rate through each event's rate to the
  closing endpoint rate. A zero balance reads no rate.
- **Rounding** is the quantization adjustment: at each boundary, the difference
  between rounding the outstanding balance once and rounding its parts one by
  one. It is bounded by half a unit of the last place for each converted amount
  it is made of.

Every line is measured from native balances and selected rates, and the lines
add to the closing balance by construction; none is the difference of the
others. The balance at each boundary is converted once, and that one amount
enters both the FX movement and the rounding, so a wrong boundary amount shows
in the rounding line. The report holds the rounding line to its bound. An amount beyond it is
not rounding, and the report stops (`fx_commission_bridge`) rather than state it
as rounding or as FX. Paid balances are levels at each payment's own rate and
therefore need a rate for every payment made:
`restated opening paid = opening paid + FX correction + corrections`. The paid
side has its own availability and does not withhold the unpaid bridge.
This restated-opening bridge explains a balance; it is not the gross-P&L identity.
Prior corrections must not also be added a second time as event flows.

Paid trade cash stops carrying trade FX exposure; subsequent bank-balance FX
requires its own owner/consumer. Contractual fee Sides retain their economics:
D496 separates commissions, not every charge named a fee.

## Risk contracts and remaining integration

Native Instrument/Side PV remains authoritative. Shared managed reporting
valuation adds declared conversion dependencies and revalues through the same
base/up/down scenario boundary. Risk must not multiply completed native risk by
base FX or infer exposure from nominal amounts.

With EUR/GBP derived through USD, primitive exposure is on EUR/USD and GBP/USD.
A cross-pair display can group those contributions but must not invent a third
independent factor. Quote direction is part of factor identity: a relative shock
to EUR/USD is not the same relative shock to its reciprocal.

Configured native price and volatility shock settings are implemented under
D551; see [curve risk settings](curve-risk-settings.md). FX scenarios retain their
own explicit versioned contracts. Conversion factor identity, units, defaults
and overrides remain pinned with each run.

## Independent acceptance examples

All values below are synthetic. Numeric cases use explicitly supplied factors;
calendar cases are independent of real holiday schedules.

| Case | Inputs and expected result |
| --- | --- |
| Same-day parity and dated cash | S=1.10, EUR DF=.98, USD DF=.95: F=539/475. EUR 100 due at T becomes USD 2156/19 future cash, rounded once if reported; USD PV is 107.80. Future cash and PV cannot share a measure label |
| Deferred spot | Spot-date EUR/USD factors .99/.98, T factors .90/.80, S=1.10: F=1.225, X=49/45; EUR 100 due at T has USD PV 98 |
| Published-then-carried cash | a=2026-11-20 16:00Z, p=16:05Z, u=2026-11-22 12:00Z, s=2026-11-24 00:00Z; S=1.10; base D(u)/D(s)=.999/.998, quote=.997/.996. X_carried=2736261/2487515; EUR +100 translates to USD 109.999778895805653433 after the selected leaf rounding |
| Value-basis refusal | A true PV with unit discount remains eligible; an undated undiscounted option/model total is unavailable, not assigned an inferred T |
| Overdue cash and actual payment | EUR +100 due yesterday remains unpaid: at X=1.10 its current value is USD 110. Hold X fixed; payment today replaces that remaining value with USD +110 economic cash, giving zero gross P&L. No backward forward, shifted due date or inferred payment |
| Market/FX | EUR PV 100 unchanged, X 1.10→1.20: USD P&L 10. EUR PV 100→105 instead: USD 16, including the .50 interaction |
| Fees | EUR unpaid -100 at X=1.10; pay -40 at 1.15; close at 1.20: USD opening -110, payment -46, FX movement -8 (the -100 balance from 1.10 to 1.15 is -5, the -60 balance from 1.15 to 1.20 is -3), rounding 0, closing -72. Correct payment to -45 in a later view: payment -51.75, FX movement -7.75, closing -66 |
| Fee rounding | Three EUR -1 fees unpaid at an opening X=1/3, closing at X=2/3: each fee rounds on its own, so restated opening is USD -0.999999999999999999 and closing -2.000000000000000001; FX movement on the EUR -3 balance is exactly -1 and rounding is -0.000000000000000002. No line is a difference of the others |
| Earlier fee payment corrected | EUR -100 fee with -40 paid at 1.05 before an opening at 1.10; the payment is later corrected to -45. Opening unpaid USD -66; prior corrections +5.25 at the payment's own rate and prior FX movement +0.25 to the opening rate, summing to the +5.50 prior-knowledge adjustment; restated opening -60.50. Paid: opening -42, corrections -5.25, restated opening -47.25. Closing at 1.20: FX movement -5.50, closing unpaid -66 |
| Cash from before FX coverage | EUR 100 held, opening X=1.10, closing 1.20, with a receipt, a commission payment and a transfer 400 days earlier and no rate for those days. Restated: only the two endpoint rates are read and P&L is USD 10. As known, neither cutoff reading a rate from the same source: P&L USD 10, no adjustment, three flows listed. A close published between the cutoffs, an unestablished source, a different reason or a rate under one cutoff only: the holding is unavailable. An estimated native value: no translated row, and only the commission payment behind the stated fee line is listed |
| Rows and lines | EUR 100 at 1.10 to EUR 130 at 1.20 with a EUR 10 receipt at 1.15, a EUR 25 transfer at 1.30 and a EUR -3 commission payment at 1.25, beside GBP 50 at 1.50 to 1.60: EUR holding movement USD 46, period cash 11.50, transfers 32.50, P&L 25, commission payments -3.75; GBP holding P&L 5; total P&L 30. Without the GBP closing rate: that holding and the total are unavailable, the EUR holding and the commission line are unchanged |
| Fee before and after the opening | A first EUR -100 fee charged in the period at 1.15, closing 1.20: no opening rate is read; determinations USD -115, FX movement -5, closing -120. A EUR -10 fee effective before the opening and first known after the opening cutoff, alone: opening 0, prior corrections -10.50, prior FX movement -0.50, restated opening -11. A EUR -40 payment recorded before the opening at 1.05 and later corrected to a period date at 1.15, against a EUR -100 fee: opening unpaid -66, prior corrections -42, prior FX movement -2, restated opening -110, period payments -46, FX movement -8, closing -72; paid opening -42, corrections +42, restated opening 0, closing -46 |
| Corrected opening rate | EUR 100 held at an opening rate of 1.10, corrected to 1.12 after the opening cutoff, and received two hours later. As known: native P&L 0, USD period cash 112, gross P&L 2, opening FX correction 2. Still held at a closing rate of 1.20 instead: gross P&L 10, of which opening FX correction 2. Restated: opening 112, P&L 0, correction 0 |
| Cash at the closing instant | Anchor 16:00, release 16:05. EUR 100 held at one publication day's close of 1.10 (USD 110). At the next publication day's close of 1.20 it is either still held (USD 120) or received at that instant. Still held: P&L USD 10. Received, under `fx_scheduled_final_mid_v2`: the receipt converts with the later bundle, P&L USD 10. Received, under `fx_scheduled_final_mid_v1`: it converts with the earlier bundle at 1.10, P&L USD 0. At 16:02 version 2 selects the later bundle and version 1 the earlier; one microsecond before 16:00 both select the earlier; from 16:05 both select the later. A bundle published late at 16:20 converts 16:00 and 16:10 cash under version 2 once known and leaves 16:10 cash without a rate under version 1. A bundle published at 16:01, before its scheduled release, is refused under both. A cutoff before the bundle is known has no rate under version 2, and the earlier bundle is not substituted; a cutoff that knows the fixing but not its curve inputs is refused. |
| Missing input | Missing Friday bundle prevents Sunday conversion despite a valid Thursday bundle. Native totals survive; requested translated total is unavailable with affected identities |
| Age | Scheduled-gap inputs admit exactly 168 elapsed hours, reject one instant beyond, and never skip an expected release |
| Synthetic USD-only holiday | Trade Fri 2026-11-20; weekends closed, Mon 23 USD closed only: EUR/USD spot Tue 24. Instead close USD Tue 24 only: spot Wed 25 |
| Synthetic local holiday/T+1 | Same trade, EUR closed Mon 23: EUR/USD spot Wed 25. With no weekday closures USD/CAD spot Mon 23; with USD Mon closed, Tue 24 |
| Numerical population | Many distinct fixing denominators: bounded leaf evaluation and exact integer totals; reordered/partitioned rows reproduce values. Test signed ties, corrections, local fee roundoff, range bounds and operation-count error bounds |

These are acceptance cases, not evidence of executed application FX checks. The
[lifecycle qualification plan](pnl-lifecycle-qualification.md) owns population
coverage and native reconciliation. Implementation and verification status are
recorded there separately from policy selection.
