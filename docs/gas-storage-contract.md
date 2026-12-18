# Commercial gas storage contract (D432, D433, D576, D600, D601, D604, D605, D606)

## Scope and status

Deterministic commercial gas storage booking, supplied plans and exact intrinsic
plan search (D432, D433) are merged on `master`. **Extrinsic commercial gas
storage valuation and per-contract valuation-policy governance** (Increment 8,
Slice 8B, [D576](decisions.md#d576--extrinsic-commercial-gas-storage-valuation-and-policy-governance-increment-8-slice-8b),
migration `0540_gas_storage_extrinsic_valuation.sql`) are **merged on `master`
in PR #564** (deployment qualification remains separate).

**Recorded operator actuals and monthly settlements** ([D600](decisions.md#d600--measured-commercial-gas-storage-and-reviewed-monthly-settlement),
migration `0550`), **service-fee volumetric lease statements and Workbench
activity UI** ([D601](decisions.md#d601--service-fee-volumetric-gas-storage-statements-and-workbench-activity-ui),
migration `0551`), **started-term valuation with daily rolling
re-optimization** ([D606](decisions.md#d606--started-term-commercial-gas-storage-valuation-rolling-re-optimization-and-d603-capacity-handoff),
migration `0552`), **facility allocations** (D604, migration `0553`) and
**working-gas transfers** (D605, migration `0554`) are implemented in this
change. Deployment is pending.

Open **New trade → Structured → Gas storage** to book a contract. In its
Blotter detail:

- **Propose plan** searches deterministic plans at the selected forward prices;
  **Record as plan** saves the chosen plan as the plan in force (`Storage plan PV`).
- **Extrinsic valuation and stochastic models** evaluates any of three explicit
  versioned stochastic models (`gas_storage_1f_trinomial_dp_v1`,
  `gas_storage_2f_lsmc_v1`, `gas_storage_rolling_intrinsic_cso_v1`) with a
  valuation summary (Total PV, Intrinsic PV, Extrinsic option value, Operating
  PV before capacity charge, Intrinsic operating PV, Capacity charge PV) and a
  value breakdown chart, deterministic repricing Greeks with a charted monthly
  bucket vega ladder, CSO replicating basket with a chart of each leg's
  extrinsic contribution (when selected), and the expected daily inventory and
  flow schedule. Each new evaluation is shown with the previous result
  (recorded or interactive) beside it, value by value. **Record valuation policy** persists an explicit
  policy revision (or reverts explicitly to `gas_storage_plan_v1`) with zero
  silent default, switching the contract's portfolio valuation and Risk measure
  to `gas_storage_extrinsic_present_value` (`Storage extrinsic PV`).

A [statement preview](#statement-preview) compares supplied measurements with
a booked plan and calculates monthly cash for either volumetric lease statements
(`gas_storage_volume_statement_v1`) or bundled statements
(`gas_storage_all_in_statement_v1`). [Recorded actuals and settlement](#recorded-actuals-and-settlement)
retain the operator's statement and separately approved monthly obligations in
both API and Workbench UI. [Started-term valuation and in-term plans](#started-term-valuation-and-in-term-plans-d602)
value remaining forward days from reconciled actual inventory across deterministic
and stochastic models and support daily rolling re-optimization. On this branch,
[physical facility allocations and statement adoption](#physical-facility-allocations-and-statement-adoption-d604)
(D604, migration `0553`) and the
[working-gas title bridge to Owned Gas Holdings](#working-gas-title-bridge-to-owned-gas-holdings-d605)
(D605, migration `0554`) connect commercial storage operations to physical
facility activity and independent working-gas title. P46 invoices, WACOG GL
accounting, in-place `gas_storage_injection_v1` lot quantity reconciliation,
correlation shocks and hosted production deployment remain open. See
[extrinsic valuation](#extrinsic-valuation-d576), [verification](#verification)
and [remaining work](#remaining-work).

## Contract and facility

A storage contract is a commercial right in someone's storage: a contracted
inventory range, daily injection and withdrawal limits that depend on how full
the contract is, fuel retained in kind and charges. It is separate from the
[physical facility](storage-facility-operations.md), whose own rules, activity
and capacity are not multiplied by the contracts held in it. A contract's
opening inventory, limits and plan are its own.

`GasStorageEntitlement` states:

| Term | Meaning |
| --- | --- |
| `Quantity` | The one quantity every amount is in |
| `MinimumInventory`, `MaximumInventory` | The contracted inventory range |
| `Ratchets` | Bands that cover the range exactly, each with a maximum daily injection and withdrawal |
| `InjectionFuel`, `WithdrawalFuel` | Fractions in [0, 1) retained in kind; zero is stated, not assumed |
| `RatchetBasis` | `gas_day_opening_inventory_band_v1` |
| `FlowPolicy` | `single_direction_per_gas_day_v1` |
| `FuelBasis` | `in_kind_fuel_at_storage_point_v1` |

A gas day's limits are those of the band its opening inventory is in, for the
whole day, even when the day's flow carries inventory into another band. Bands
are half-open from below; a full contract is in its last band. This is the
commercial daily-ratchet law. It differs from the facility's physical law, which
tests a continuous flow against every band it crosses.

Injection and withdrawal are measured at the storage point: gas delivered to the
contract and gas delivered from it. With injection fuel `f`, inventory rises by
`Injection × (1 − f)`. With withdrawal fuel `g`, a delivered withdrawal takes
`Withdrawal / (1 − g)` from inventory. Daily limits apply to the quantities at
the point.

## Supplied plan

`GasStoragePlans.Evaluate` (`gas_storage_supplied_plan_v1`) takes the
entitlement, the opening inventory at the first gas day's start, a terminal
inventory range and one row per gas day with its injection and withdrawal. Gas
days are supplied with their exact bounds and operating date; they are whole
(23, 24 or 25 hours), ordered and contiguous. The operation steps inventory
exactly, day by day, and refuses a plan that:

- flows both ways on one gas day (`gas_storage_direction`);
- exceeds the opening band's daily limit (`gas_storage_ratchet`);
- leaves the contracted inventory range (`gas_storage_inventory`);
- ends outside the stated terminal range (`gas_storage_terminal`).

It returns each day's band, opening and closing inventory and fuel, and the
totals. It performs no pricing, optimization or data selection and assigns no
title or cash.

## Statement preview

`POST /gas-storage/reconcile` is a read-only calculation. Use the same
financial `context` and `tradeId` as the contract read. The selected business
time and knowledge cutoff determine the visible contract and plan. Supply a
`statement` with these fields.

| Field | Meaning |
| --- | --- |
| `convention` | `gas_storage_volume_statement_v1` (service-fee-only volumetric lease statement; daily prices must be `null`) or `gas_storage_all_in_statement_v1` (bundled commodity + fees statement) |
| `instrumentId`, `planId` | Exact instrument and plan in force |
| `quantity`, `currency` | Contract quantity and currency codes |
| `opening` | Reported opening inventory at the first day |
| `days` | One row per completed gas day, in order from the start of the term, through the statement cutoff |

Each day supplies `gasDay`, `injection`, `withdrawal`, `closing`,
`injectionPrice` and `withdrawalPrice`. Use ISO dates and exact decimal strings.
Use explicit zeroes for idle flows. Supply null for idle prices or an unknown
active price. Prices are all-in at the storage point in the contract quote.
There is no additional locational adjustment, forecast substitution or
conversion. These inputs describe a comparison supplied by the caller. They
are never treated as facts known at the historical cutoff.

The first opening variance is reported opening less contracted opening. Each
later day opens at the previous reported close. The daily balance applies
the same in-kind injection and withdrawal fuel law as the plan. Closing
variance is reported less calculated. Plan variance is reported less planned.
Both stay visible alongside simultaneous flow, ratchet, inventory and terminal
exceptions. An opening outside the entitlement has no applicable band.

Each payment period shows signed injection and withdrawal charges on point
volumes and the contracted monthly capacity charge once. For
`gas_storage_volume_statement_v1` (D601), `commodity` is exact zero (`0`), `net`
equals total service charges, and any supplied commodity price is refused with
`gas_storage_statement` rather than silently discarded. For
`gas_storage_all_in_statement_v1` (D600), commodity cash is withdrawal proceeds
less injection cost and an unpriced active flow leaves the month's commodity and
net amounts null. An incomplete month shows activity through the last supplied
day with `complete=false`. Completion refers only to coverage of the contract
days in the month. Payment dates come from the booked rule. Amounts include exact
undiscounted strings alongside backend-formatted money display fields via
`DealAmountFormats`. No measurement, settlement, accounting entry, revised plan
or valuation is written.

## Storage workbench

In the **Blotter**, open a booked commercial storage contract and select
**Contract → Actuals & settlement → Open activity**. The panel opens on demand.
Its initial statement and obligations use the selected close and knowledge
cutoff. Completed days use actual flows. Missing or inconsistent measurements
leave the contract visible for review. On the final gas day the locked plan
leaves only the monthly capacity charge in forward value. That charge leaves
forward value at the end of the day.

1. In **Statement**, choose **Enter actuals** or **Correct or extend statement**.
   Select the basis on the first statement. A volumetric lease includes service
   fees only. A bundled statement also includes commodity cash. Revisions keep
   the original basis. Select the last completed gas day and enter opening
   inventory, injection, withdrawal and reported closing inventory. Include
   zeroes for idle quantities. Bundled rows also have injection and withdrawal
   prices. Leave idle or unknown prices blank. Paste three or five tab-separated
   columns into Injection, or include matching gas dates as the first column.
   To use linked physical flows, choose **Load facility allocations** before
   editing. Verify the reported closes. Changing a flow removes its allocation
   link from the submitted day.
2. Select **Preview balances**. Inspect the opening and closing variances
   and open a daily row for fuel, prices and the calculated close. Review
   the monthly charge breakdown. Edits to measurements invalidate the preview.
   Give the source or reason and select **Record actuals**. Valid operating
   exceptions stay visible even when they block posting.
3. In **Settlement**, select a month to inspect commodity cash, capacity and
   flow charges, the payment date and any net in force. A blocked month shows
   the reason. To post, enter evidence and confirm the signed net for that
   statement and month. After a correction, **Review required** keeps the
   prior obligation in view until **Post revision** confirms the new amount.
   The receipt shows the signed change. This step records no transfer of funds.
4. In **History**, open a statement or posting and choose **View source statement**.
   Older pages retain the same cutoff. **Back to current statement** returns
   to the latest statement at that cutoff. **Refresh** in the working view
   reads fresh activity. After a write, the open panel pauses automatic
   Blotter updates so you can review the receipt. Choose **Close activity**
   to resume them. Historical views and secondary windows are read-only.

If a response is lost, choose **Check receipt** or **Retry original request**.
The open detail keeps the command through tab changes. Keep it open until the
outcome is known. Unsubmitted drafts and unresolved requests do not persist
across a page reload.

## Recorded actuals and settlement

D600 adds two explicit writes. Both take the working financial `context`,
`tradeId`, a new `operationId`, nonblank `evidence` (up to 1,024 characters)
and `expectedRevision`. Use zero for a first revision. The selected business
instant supplies the effective time. Activity requires current `ReadMarketData`,
`ReadTrades` and `ReadGasOperations` access. The write permissions are separate.
Assign `gas_storage_settler` explicitly. It holds those three reads and the
standard trade-reader permissions `ReadPhysical`, `ReadRecInventory` and
`ReadGasOwnedHoldings`. Its only write is `PostGasStorageSettlements`.

1. **Record actuals.** Send the [preview statement](#statement-preview) to
   `POST /gas-storage/actuals` with the current statement revision. Supply
   the entire measured series from the first gas day, including idle days.
   Only completed days are eligible. Correct by replacing the series without
   shortening it or moving its effective time backwards. Each revision binds
   the exact plan in force and retains the daily measurements and all-in prices.
   Later plan corrections leave that comparison intact.
2. **Review.** Call `POST /gas-storage/activity` with `context` and `tradeId`.
   The response includes the selected actuals, reconciliation, `currentRevision`,
   latest visible settlement per month and up to 50 history entries, newest
   first. Use `actualsId` to inspect a prior statement. Pass
   `nextBeforePublication` as `beforePublication` for the next history page.
   Use the same retained `contextId` across pages. Selecting an older statement
   leaves the obligations at the requested knowledge cutoff in view. The response
   identifies the active `planId` and the ordered `completedGasDays`. The
   `canRecord` and `canPost` flags describe current authority. They grant
   no permission to write under a retained context.
   Each entry in `reviews` identifies its month, expected posting revision,
   previous net and readiness. A month can be `ready`, `posted`, due for
   `review`, `blocked` with a reason, or `historical` for an older statement.
   Posting repeats admission and authority checks.
3. **Post one month.** Send `actualsId`, `month` (first calendar day of the
   delivery month), `convention` (`gas_storage_monthly_service_fees_v1` paired
   1-to-1 with `gas_storage_volume_statement_v1`, or `gas_storage_monthly_exact_v1`
   paired 1-to-1 with `gas_storage_all_in_statement_v1`), `currency` and
   `expectedNet` to `POST /gas-storage/settle`. Here `expectedRevision` refers to
   that month's posting. Statement and settlement conventions are locked
   contract-wide across all revisions and delivery months
   (`gas_storage_settlement_convention`). Confirm the exact signed amount as a
   decimal or fraction. Positive means receivable, negative payable. The booked
   payment date, commodity amount (`0` for service-fee leases) and three charges
   are retained without rounding. The current statement must cover every contract
   day that month, price every active flow in it (bundled convention only) and
   reconcile the opening and all balances and operating constraints through month
   end. A difference from the plan alone is allowed.

New actuals flag prior postings with `requiresReview`. Until reviewed, the
original net remains in force. A new posting stores the revised `net` and the
signed `change` from the previous net, including zero for a reconfirmation.
For example, correcting a payable from 500 to 510 records a change of −10.
Sum the changes or use the latest net. Summing every version's net double counts
the obligation.

Retry an identical command with its original ID to recover its first outcome.
A different command under that ID conflicts. Repeating the same fact under a
new ID returns `changed=false` and leaves the head intact. After an uncertain
response, use `POST /gas-storage/activity/status` with `operationId` in working
data. The actor still needs permission for that operation. Historical reads
honor both effective time and publication knowledge. Historical writes and
future effective times are rejected.

These are commercial obligations. Facility movements, counterparty invoices, bank
transfers and accounting ledger entries remain separate. In the Workbench, booked
contract Details include the presentation-only **Actuals & settlement** panel (`web/src/gas-storage-activity.ts`) for statement paste
preview, immutable actuals recording, reviewed monthly settlement posting,
`requiresReview` warnings, paged history and `PendingCommand` remount recovery.

## Started-term valuation and in-term plans (D606)

Once a booked storage contract begins (`valuationAt >= days[0].starts_at`),
`GasStorageInTerm.Slice` slices the remaining term cleanly instead of blocking
with `gas_storage_started`:

1. **Completed gas days (`ends_at <= valuationAt`)** must be covered by a
   breach-free D600 actuals head visible under the certified D375 knowledge
   cutoff (`security.read_gas_storage_actuals_heads`, granted to
   `openetrm_runtime` and `openetrm_risk_worker`, returning volumetric fields
   only). Missing actuals refuse with `gas_storage_actuals_missing`; any opening,
   balance, fuel, direction, ratchet, capacity, terminal or trailing future-day
   exception refuses with `gas_storage_actuals_breach`.
2. **In-progress gas day (`starts_at <= valuationAt < ends_at`)** is locked from
   the active plan revision using exact rational fuel movement
   (`GasStoragePlans.Movement`). Missing plans refuse with `gas_storage_plan`;
   inadmissible flows from actual closing inventory refuse with
   `gas_storage_in_term_plan_breach`.
3. **Uncompleted payment months (D603)** keep fixed monthly capacity charges in
   remaining forward PV until every gas day in that month completes and becomes
   settleable in D600, eliminating month-end valuation gaps and double-counting.
   Posted monthly settlements remain separate from forward PV.
4. **Strictly forward gas days (`starts_at > valuationAt`)** value through both
   `GasStorageInstrument` (`Storage plan PV`) and `GasStorageExtrinsicInstrument`
   (`Storage extrinsic PV` across 1F DP, 2F LSMC and Rolling Intrinsic + CSO,
   with `GasStorageInTerm.ProjectPolicyForRemainingTerm` projecting validated
   full-term `explicit_matrix_v1` correlation pairs onto the remaining delivery
   months' principal submatrix).

Migration `0552_gas_storage_in_term_valuation_and_plans.sql` adds nullable
`actual_revision` on `trading.gas_storage_plans` (referencing
`trading.gas_storage_actuals`) and extends `security.record_gas_storage_plan`
with explicit convention `gas_storage_in_term_plan_v1` (carrying `actualsId` and
enforcing verbatim immutability of completed gas days, while pre-term
`gas_storage_plan_v1` continues refusing started terms with
`gas_storage_started`). `POST /gas-storage/proposal` and `POST /gas-storage/propose`
re-optimize strictly forward gas days from reconciled inventory and return the
full stitched path (actuals + locked in-progress day + optimal forward days) with
remaining forward PV. The Workbench Details draw an Actual/Forward divider line
on the path chart and pass `convention: 'gas_storage_in_term_plan_v1'` +
`actualsId` automatically when recording an in-term proposal. In
`PortfolioValuation`, started-term lifecycle statuses (`gas_storage_matured`,
`gas_storage_actuals_missing`, `gas_storage_actuals_breach`,
`gas_storage_in_term_plan_breach`) are admitted as D220 `ExcludedPosition`s so
matured or pending-actuals storage contracts do not block portfolio valuation or
risk for active trades in the same book. Native futures margin still requires
all futures and cash. Replay verifies the exact trade, reference, binding,
book and lifecycle reason at the same cutoff. An active stochastic valuation
can solve a fresh forward path even if the recorded future path is infeasible.
CSO checks the complete correlation matrix before retaining the forward months.

Direct unsliced `GasStorageInstrument` /
`GasStorageExtrinsicInstrument` and unsaved `/gas-storage/preview` drafts still
enforce `gas_storage_started`.

## Proposed plan (D433)

`GasStoragePlanProposals.Propose` (`gas_storage_inventory_lattice_search_v1`)
finds the plan worth most under stated prices. Its inputs are the entitlement,
opening inventory and terminal range of a supplied plan, plus:

- for each gas day, what one unit delivered into the contract costs and what
  one unit delivered out of it earns. The caller states both, with whatever
  forward, charge and discounting it selected. The search resolves no price;
- an inventory step.

The search considers plans that move inventory in whole steps from the opening
inventory, inside the contracted range, and maximizes

```text
Σ Withdrawal × WithdrawalValue − Injection × InjectionCost
```

by exact backward induction over those inventory levels, under the same daily
ratchet, direction, fuel and terminal rules as a supplied plan. Arithmetic is
exact integers; nothing is rounded or iterated to a tolerance. Among plans of
equal value each day takes the smaller flow, then the lower inventory, so the
same inputs always give the same plan.

The result is the optimum of that lattice, not of every real plan: a finer step
can find more value, and a plan that would stop between two levels is not
considered. The step is an explicit input and is returned with the proposal.
With fuel in kind, the step must make the delivered quantities exact decimals
(a step of 990 with 1% injection fuel is 1,000 delivered in); otherwise the
search refuses with `gas_storage_step`. It refuses a problem beyond 4,001
levels or 20 million day-level-move combinations (`gas_storage_work`), and one
with no lattice plan that meets the terminal range (`gas_storage_infeasible`).

The proposed plan is passed through `GasStoragePlans.Evaluate` before it is
returned, so a proposal is always a plan the contract admits. It is a
proposal: valuing or booking it is the same step as for a plan the desk wrote.
This is intrinsic value against one set of prices. There is no rolling
re-optimization, price model or option value above intrinsic.

## Valuation

`GasStorageInstrument` is a `SidedInstrument`. `Compose` first admits the plan
through `GasStoragePlans.Evaluate`, so a plan the ratchets, capacity, fuel or
terminal range refuse never becomes an instrument. The plan's daily quantities
are then literal terms of five ordinary operating Sides, which own every
schedule, price and payment:

| Side | Sign | Quantity | Price |
| --- | --- | --- | --- |
| Floating | +1 | each gas day's withdrawal | that day's withdrawal curve contract |
| Floating | -1 | each gas day's injection | that day's injection curve contract |
| Fixed | -1 | each gas day's injection | injection charge |
| Fixed | -1 | each gas day's withdrawal | withdrawal charge |
| Fixed | -1 | contracted capacity, once per payment month | monthly capacity charge |

The instrument adds no pricing of its own. The value is the intrinsic value of
the plan in force against the forward curve, net of charges, and risk is the
ordinary base/up/down repricing of those Sides under shared scenarios. A
different plan is a different valued schedule and identity; the contract's
retained terms do not change. Inventory left at the end of the plan carries no
value, and opening inventory has no cost. After the first gas day begins, the booked
contract uses the [remaining term](#started-term-valuation-and-in-term-plans-d602).
Monthly postings remain separate from forward valuation.

`OperatingRightInstrument` with the two storage output kinds remains available
for a plan supplied as typed quantities; the booked path uses the literal
composition so the standard engine values it with no separate quantity input.

## Booking and plans

Migration `0370_gas_storage_contracts.sql` retains a booked contract in
`trading.gas_storage_contracts` (inventory range, fuel, policies, opening and
terminal inventory, charges, term, gas-day clock and start minute, with
exact-version references to the definition, both curves, the quote, the clock
and the payment rule), `gas_storage_ratchets` (the bands in order),
`gas_storage_days` (one row per gas day with its exact bounds, payment instant
and the curve member each flow is priced at) and `gas_storage_trade_revisions`.
A held contract is one exclusive right: it has no quantity to scale it.

`security.book_gas_storage` takes the closed `gas_storage_trade_v1` command and
the expanded gas days. It requires booking authority, the selected policy
versions, a coherent range with opening and terminal inventory inside it, bands
that cover the range exactly, fuel fractions below one, nonnegative charges, two
outright curves under one quote in the contract's quantity, and gas days that
are the whole term in order, contiguous, ahead of the booking instant, paid
once per month and each on the one contract delivering it. A retried command
returns its first outcome; the same contract, book and parties under a new
command are the same fact.

The plan is revisable and separate from the contract. `trading.gas_storage_plans`
holds one revision chain per contract. `security.record_gas_storage_plan` takes
the closed `gas_storage_plan_v1` command: one row per gas day in order, one
direction a day, the expected head revision, and its source (entered by the
desk, or the lattice search with its step). From migration 0372, a new command
with the same flows, source, inventory step and effective instant returns the
original plan revision, even after a correction. A distinct plan requires the
current expected revision. Its effective instant must be at least as recent as
the current plan’s. After the first gas day begins, use the in-term plan convention.
Reads return the latest plan revision known and effective under the selected
knowledge context, or none. The database retains
exact, complete, one-way flows; admission under the ratchets is the managed
operation's, applied before a plan is recorded and again whenever it is valued.

## Managed operations

| Route | Authority | Behavior |
| --- | --- | --- |
| `POST /gas-storage/catalog` | `ReadTrades` | What the ticket chooses from: outright curves with positive-multiplier quote, quantity and units, fixed-offset and captured IANA DST gas-day clocks (D553), the supported payment rule and policy versions, and the booking directory. |
| `POST /gas-storage/book` | `BookTrade` | Validates the entitlement, quote, charges and payment rule, expands the gas days on the gas-day clock with their payment instants and delivering contracts, and calls the native booking. |
| `POST /gas-storage/plan` | `BookTrade` | Admits the plan through the contract's entitlement, then records it. A plan the ratchets refuse records nothing. |
| `POST /gas-storage/propose` | `ReadTrades` | Runs the lattice search at the selected snapshot's forwards: injection cost is the forward plus the injection charge, withdrawal value the forward less the withdrawal charge, undiscounted. Returns the plan's path and objective. It records nothing. |
| `POST /gas-storage/get` | `ReadTrades` | The contract as the blotter lists it, with its ratchets, gas days and, when a plan is in force, that plan's day-by-day inventory path; valued, or with the reason it is not. |
| `POST /gas-storage/status` | `ReadTrades` | The outcome of a booking or plan command. |
| `POST /gas-storage/reconcile` | `ReadTrades` | Preview a statement against the visible plan. |
| `POST /gas-storage/actuals` | `RecordGasOperations` | Retain a statement revision. |
| `POST /gas-storage/activity` | `ReadGasOperations` | Read reported quantities, reconciliation, monthly obligations and history. |
| `POST /gas-storage/settle` | `PostGasStorageSettlements` | Post or revise one reviewed delivery month. |
| `POST /gas-storage/activity/status` | Original write permission | Recover the actor's activity receipt. |

A booked contract is an ordinary position under instrument type `gas_storage`
and measure `gas_storage_plan_present_value`: it is in position facts, the
single-position read, the risk trade directory, portfolio valuation and the
blotter. The Blotter shows each contract's value or the reason it cannot be
valued. [Started contracts](#started-term-valuation-and-in-term-plans-d602)
use the remaining term. Missing or breached actuals, an inadmissible locked
flow and maturity are explicit portfolio exclusions. The payment rule is the monthly calendar-day
unadjusted rule the operating Sides support. Cash is valued undiscounted, stated
in the valuation setup.

### Ticket and Details

In **New trade → Structured → Gas storage**, selecting a facility profile shows
the injection and withdrawal pricing points, curves and location adjustments.
The storage entitlement shows the facility inventory range alongside the
negotiated capacity and opening inventory. These three panels stack in a narrow
ticket. The profile supplies initial limits and ratchets. Each editable band
gives its upper inventory and both daily flow limits, with the last band ending
at contracted capacity. The chart follows the entered limits and marks opening
and terminal inventory. The trader enters fuel and charges, including any
explicit zeros. The backend validates the booked terms.

A booked contract's Details draw the ratchets and, when a plan is in force, its
inventory through the term against capacity and the band edges with each day's
flow beneath. Propose plan runs the search for a stated inventory step and shows
the planned contract value, the search objective with its basis in words
(forward prices net of commodity charges, undiscounted), the proposed path, a
chart of the injection cost and withdrawal value each gas day was searched at
and, when a plan is in force, the proposed closing inventory drawn against the
recorded plan's over the contracted range and ratchet bands. One paged grid
lists each gas day's prices, proposed flows and closing inventory and, when a
plan is in force, the recorded plan's flows and closing inventory beside them;
selecting a day opens its exact proposed path fields. Record as plan records
the proposal as the next plan revision with a reason.

An extrinsic result draws the expected closing inventory under the model against
the recorded plan in force (when there is one) over the contracted range and the
ratchet bands taken from the contract's terms, and charts the expected daily
injection above zero and withdrawal below it. The paged daily grid lists
expected opening, injection, withdrawal and closing inventory with each day's
forward prices and volatilities. The backend returns no monthly totals of the
expected schedule, so none is shown. All figures, labels and charts are the
backend's values; the page computes no total, difference or roll-up. A plan written by the desk is recorded through the
API. The ticket and both drawings report their own assistant page identity
(`blotter_new_gas_storage`, migration `0371_gas_storage_entry_page.sql`).

## Extrinsic valuation (D576)

Merged on `master` in PR #564 (deployment qualification remains separate),
commercial gas storage supports opt-in stochastic extrinsic
valuation with **zero silent model or parameter default**. Existing and newly
booked contracts carry zero backfilled valuation-policy rows and remain valued
by their deterministic plan in force (`gas_storage_plan_present_value`,
`Storage plan PV`) until an authorized user records an explicit stochastic
valuation policy.

### Selectable versioned models

| Model identifier | Numerical policy | Required explicit parameters |
| --- | --- | --- |
| `gas_storage_1f_trinomial_dp_v1` | `gas_storage_1f_trinomial_dp_exact_v1` | `inventoryStep`, `meanReversionRate` ($\alpha \in [0, 50]$). 1-factor Clewlow–Strickland / Hull–White OU trinomial lattice DP with high-$\alpha$ sub-stepping ($\alpha\Delta t_{\text{sub}} \le 0.02$), $\pm 10\sigma$ reflecting outer boundary, $O(1)$-per-day martingale-normalized forward matching, exact zero-vol collapse, and strict refusal (`gas_storage_extrinsic_policy`) when distinct injection/withdrawal curves have cross-curve correlation $\rho < 1$. |
| `gas_storage_2f_lsmc_v1` | `gas_storage_2f_lsmc_antithetic_v1` | `inventoryStep`, `meanReversionRate`, `shortFactorWeight`, `longFactorWeight`, `shortLongCorrelation`, even `pathCount` (`64..16384`), JS-safe integer `seed` (`±9,007,199,254,740,991`), `basisOrder` (`1 \| 2`). 2-factor Schwartz–Smith seeded antithetic Boogert–de Jong LSMC with active-factor basis pruning, rank-revealing column-pivoted Householder QR, cross-curve correlation support, and independent out-of-sample forward evaluation. |
| `gas_storage_rolling_intrinsic_cso_v1` | `gas_storage_cso_lattice_decimal_v1` | `inventoryStep`, `spreadOptionModel` (`kirk_lognormal_v1 \| bachelier_normal_v1`), `correlationPolicy` (`exponential_decay_v1` with `correlationDecayRate` and `pairCorrelations: null`, or `explicit_matrix_v1` with Cholesky-verified PSD `pairCorrelations` and `correlationDecayRate: null`), `basketPairingPolicy` (`monthly_greedy_capacity_v1`). Combines exact deterministic intrinsic PV with a monthly capacity- and single-direction-day-budget-conserving calendar spread option basket respecting the continuous forward/backward physical inventory envelope and per-leg exact discounting. |
| `gas_storage_plan_v1` | — (`parameters: null`) | Explicit reversion back to deterministic plan-in-force valuation. |

### Instrument composition, volatility market & risk integration

`GasStorageExtrinsicInstrument` composes two concrete `ValueSide`s under D417:

- `+1` `GasStorageExtrinsicSide`: stochastic operating cash flows net of in-kind
  fuel and injection/withdrawal charges.
- `-1` `GasStorageCapacityChargeSide`: monthly contracted capacity charges under
  `ValueTimingKind.UtcPaymentDay` and `PricingInputs.Discounts`.

Volatilities are resolved exclusively through Slice 8A
`PortfolioVolatilityMarket` (`direct_curve_marks_v1` monthly curve marks in
`trading.volatility_marks`, or certified `listed_surface_atm_v1` ATM $k=0$
surface bindings in `trading.curve_vol_surface_bindings`) plus cross-curve
correlations (`trading.correlation_marks`), and enter the pricer strictly
through `PricingInputs.Volatility`. Economic parameters carry
`[EconomicDefinition]` / `[IdentityField]` while volatility/correlation bindings
sit in `PricingBindingIdentity`. Active extrinsic contracts report distinct
measure `gas_storage_extrinsic_present_value` (`Storage extrinsic PV`) across
Blotter rows, KPI tiles, charts, `/trading/position`, `/gas-storage/get` and
Portfolio Risk — never commingled with `Storage plan PV` — and participate
directly in `RiskEngine` curve Delta/Gamma, whole-curve and monthly-bucket
Vegas, Joint Vanna/Volga, and `RiskWorker` queued replay with pinned
`curveVolSurfaceBindings`.

### Valuation-policy persistence & endpoints (`0540_gas_storage_extrinsic_valuation.sql`)

Migration `0540_gas_storage_extrinsic_valuation.sql` (`-- module: gas`) creates
closed, RLS-enforced, owner-immutable append-only tables
`trading.gas_storage_valuation_policies` and
`trading.gas_storage_valuation_policy_requests`, with five `SECURITY DEFINER`
functions (`record_gas_storage_valuation_policy`,
`gas_storage_valuation_policy_replay`, `gas_storage_valuation_policy_status`,
`gas_storage_valuation_policy_history`, and
`read_gas_storage_valuation_policies` granted to both `openetrm_runtime` and
`openetrm_risk_worker`). Policy recording enforces `BookTrade` authority,
`expectedRevision` optimistic concurrency, monotonic `effective_at`, started-term
refusal (`gas_storage_started`), and head-only D238 same-fact idempotency so
`A -> B -> A` reversion at the same snapshot appends a new revision cleanly.

| Route | Authority | Behavior |
| --- | --- | --- |
| `POST /gas-storage/extrinsic` | `ReadTrades` | Evaluates one of the three stochastic models per request without mutating state (the Details show each result beside the previous one), returning value decomposition, volatility sources, optional deterministic repricing Greeks & monthly vega ladder (with per-target refusal isolation), CSO replicating basket, expected daily inventory/flow profile, and solver work counters. |
| `POST /gas-storage/valuation-policy` | `BookTrade` | Persists an explicit valuation-policy revision (stochastic model or `gas_storage_plan_v1` reversion) with D238 idempotency and `503 gas_storage_outcome_unknown` recovery tagging. |
| `POST /gas-storage/valuation-policy/history` | `ReadTrades` | Returns paged D375-visible valuation-policy revisions (`offset`, `limit`, `hasMore`). |
| `POST /gas-storage/valuation-policy/status` | `ReadTrades` | Returns the recorded first outcome for a policy `operationId`. |

In the Workbench, opening any booked commercial gas storage contract displays
the presentation-only **Extrinsic valuation and stochastic models** panel
(upgraded under D579 with the shared facility constraint ribbon, additive PV
waterfall, click- and keyboard-accessible crosshair inspection HUD on the
expected inventory/flow chart, and side-by-side session model comparison board).

## Physical facility allocations and statement adoption (D604)

On this branch (migration
`0553_gas_storage_facility_allocations.sql`), shared physical storage facility
movements (`trading.storage_facility_activities`) can be explicitly allocated
across commercial storage contracts linked to that physical facility via
`desk.facility_trades` and `desk.facility_profiles`:

- **Exact multi-contract conservation (`GasStorageFacilityAllocation`):** each
  allocation plan pins an exact physical activity revision and enforces
  `SUM(allocated) <= measured`, matching quantity unit and reference revision,
  and strict gas-day window containment (`d.starts_at <= a.from_at AND
  a.through_at <= d.ends_at`). Downward corrections to a physical activity never
  clip prior allocations; pool reads surface `exceedsMeasured = true` and
  `reconciliationRequired = true` honestly as facts.
- **Own-trade read isolation:** `POST /gas-storage/facility-allocations/trade`
  (`security.read_trade_storage_facility_allocations`) requires only
  `ReadGasOperations` + `ReadTrades` + `ReadMarketData` (not
  `ReadFacilityQuantities`) and returns only that contract's own slices plus an
  optional completed-day statement draft — never pool totals, unallocated cavern
  capacity or other counterparties' allocations.
- **Statement adoption provenance:** `POST /gas-storage/actuals` accepts
  optional `facilityAllocationPlanIds` per statement day, verifying current
  non-superseded allocation plans and physical activities and exact sum equality
  against reported flows, and records provenance in
  `trading.gas_storage_actual_facility_sources`. Manual statements without
  facility links remain unchanged. In the Workbench, **Load facility allocations**
  populates the draft editor with exact backend provenance and clears provenance
  automatically if rows are edited manually.
- **Corrections.** A superseded allocation, activity or underlying measurement
  requires reconciliation from the first affected day. New title transfers
  through that day or later and new postings for that month or later require
  an updated statement. Earlier postings, accepted transfers, exact retries
  and historical views retain their original evidence.

| Route | Authority | Behavior |
| --- | --- | --- |
| `POST /gas-storage/facility-allocations/read` | `ReadFacilityQuantities` | D375-visible facility pool view with `measured`, `allocated`, `unallocated`, `exceedsMeasured`, `reconciliationRequired` and per-contract slices. |
| `POST /gas-storage/facility-allocations/record` | `RecordFacilityQuantities` | D238-idempotent allocation plan write enforcing link, unit, gas-day containment and `SUM(allocated) <= measured`. |
| `POST /gas-storage/facility-allocations/status` | `ReadFacilityQuantities` and `RecordFacilityQuantities` | Recovers the recorded first outcome for an allocation `operationId`. |
| `POST /gas-storage/facility-allocations/trade` | `ReadGasOperations` | Own-trade isolated slice projection and completed-day volumetric statement draft. |

## Working-gas title bridge to Owned Gas Holdings (D605)

On this branch (migration
`0554_gas_storage_owned_holdings_bridge.sql`), reconciled completed storage
actuals can explicitly transfer working-gas title into and out of compatible
`owned_inventory` [Owned Gas Holdings](gas-owned-holdings.md) accounts matching
the contract's book, legal entity, quantity unit, currency and reference
revision:

- **Execution.** Each new transfer pins the current account policy binding for
  `gas.owned.receive_title` or `gas.owned.dispatch` and, for positive fuel,
  `gas.owned.loss`. Apply checks the bindings at the effective instant against
  the certified context and rejects stale or automatic policies. Preview
  checks physical quantities and stock. Apply authorizes the movement.
- **Injections:** create `title_receipt` evidence + an immutable `owned_stock`
  lot (`origin_policy = 'gas_storage_injection_v1'`) for exact net working gas
  (`closing - opening`) plus separate `physical_loss` evidence for in-kind
  injection fuel (`injection - net`). Lots survive past lease maturity and are
  immediately visible in `security.read_gas_owned_holdings`.
- **Withdrawals:** consume an explicitly selected compatible lot using exact
  zero-division fuel algebra (`gross = opening - closing`, `delivered =
  withdrawal` as `'delivery'`, and `fuel = gross - withdrawal` as separate
  `physical_loss` `'loss'` consumption), refusing any draw exceeding unreserved
  lot stock (`gas_storage_owned_stock_capacity`, never negative stock).
- **Reconciliation without silent rewrite:** each gas day transfers at most once
  (`PRIMARY KEY(catalog_id, instrument_id, ordinal)`). Normal daily statement
  progression adding new gas days leaves unchanged earlier transfers clear; if a
  later operator statement revision alters a transferred day's flow or shifts
  its opening/closing balance, `reconciliationRequired = true` flags only the
  affected days. Stale facility sources also flag transfers from the affected
  day onward. Title, evidence and linked quantities remain immutable. The net
  injection lot already reflects fuel, so using that evidence for another loss
  is rejected. Offsetting movements require independent evidence.

| Route | Authority | Behavior |
| --- | --- | --- |
| `POST /gas-storage/owned-holdings/read` | `ReadGasOwnedHoldings` | D375-visible working-gas transfers, compatible owned-inventory accounts/lots and per-day eligibility. |
| `POST /gas-storage/owned-holdings/preview` | `ReadGasOwnedHoldings` | Dry-run verification of exact gross/net/fuel quantities and withdrawal lot capacity before posting. |
| `POST /gas-storage/owned-holdings/apply` | `RecordGasOwnedHoldings` | D238-idempotent working-gas title creation (injection) or lot consumption (withdrawal). |
| `POST /gas-storage/owned-holdings/status` | `ReadGasOwnedHoldings` and `RecordGasOwnedHoldings` | Recovers the recorded first outcome for a transfer `operationId`. |

## Verification

- The `gas-browser` group runs `tools/check_gas_storage_activity_browser.py`.
  It opens a booked contract, records three gas days, posts the monthly cash,
  corrects a price and inspects both obligations. The
  [feature recording](feature-evidence.md) shares those browser actions.
- `web/tests/gas-storage-activity-browser.test.mjs` checks view identity,
  retained reads, preview invalidation and recovery after an uncertain request.

- `dotnet run --project tests/OpenEtrm.Api.Checks -- --gas-storage-draft` checks
  the statement arithmetic and settlement refusals.
- `python3 tools/check_gas_storage_contract_storage.py --pg-bin <PostgreSQL 19 bin>`
  exercises native recording, access, corrections, replay, historical visibility
  and plan selection after a late revision.

`dotnet run --project tests/OpenEtrm.MarketData.Checks -- --gas-storage` runs
nineteen checks on supplied plans and deterministic proposals (historical
baseline on `master`).

### Facility allocations and working gas

- `dotnet run --project tests/OpenEtrm.MarketData.Checks -- --gas-storage-facility-alloc`
  verifies D604 multi-contract physical conservation, downward correction breach
  assessment without clipping, multi-window completed-day statement drafting,
  no-fabrication of trailing unallocated days, simultaneous-flow refusal, and
  non-terminating rational closing preservation without silent rounding.
- `dotnet run --project tests/OpenEtrm.MarketData.Checks -- --gas-storage-owned-bridge`
  verifies D605 zero-division injection/withdrawal fuel decomposition, breach
  prefix gating, idle-day refusal, and withdrawal lot capacity guards.
- `python3 tools/check_gas_storage_contract_storage.py --pg-bin <PostgreSQL 19 bin>`
  verifies migrations `0370`..`0554` on native PostgreSQL 19 (D600, D601, D606 plus
  D604 facility allocations/own-trade isolation/statement adoption and D605
  working-gas title lots, zero-division withdrawal fuel loss, post-maturity
  survival in `security.read_gas_owned_holdings`, policy bindings, immutable
  fuel evidence, stale allocation refusal and negative-stock refusal).
  Add `--dotnet <dotnet executable>` after building `OpenEtrm.Api.Checks`
  in Debug to check mixed storage and native futures holdings, including
  rejection of changed or duplicate exclusions at replay.
- `python3 tools/check_gas_owned_holdings.py --pg-bin <PostgreSQL 19 bin>` and
  `python3 tools/check_storage_facility.py --pg-bin <PostgreSQL 19 bin>`
  verify zero regression to existing Owned Gas Holdings and Storage Facility
  Operations workflows.

### Valuation and settlement

- `dotnet run --project tests/OpenEtrm.MarketData.Checks -- --gas-storage-in-term`
  verifies pre-term passthrough, fail-closed `gas_storage_actuals_missing`,
  `gas_storage_actuals_breach`, `gas_storage_in_term_plan_breach`, Day 0 locking,
  exact rational mid-day withdrawal fuel math, BalMo-to-prompt mid-term bit-for-bit
  parity against fresh remaining-term contracts across deterministic PV, range
  search, 1F DP, 2F LSMC and Rolling Intrinsic + CSO, D603 Feb 28 -> Mar 1
  month-boundary capacity charge handoff, final-day `HasForwardDays` vs `Matured`
  distinction, trailing future-actuals / non-contiguous grid refusal, and CSO
  `explicit_matrix_v1` principal-submatrix projection.
- `dotnet run --project tests/OpenEtrm.MarketData.Checks -- --gas-storage` and
  `--gas-storage-extrinsic` verify all deterministic plan/proposal and extrinsic
  stochastic invariants.
- `dotnet run --project tests/OpenEtrm.Api.Checks -- --gas-storage-draft` and
  `--gas-storage-extrinsic` verify D600/D601 volumetric service-fee vs bundled
  reconciliation, `DealAmountFormats` money display, D606 `ValidateInTermPlan`
  and refusal wording, and closed extrinsic policy parsing.
- `python3 tools/check_gas_storage_contract_storage.py --pg-bin <PostgreSQL 19 bin>`
  verifies migrations `0370`..`0552` on native PostgreSQL 19: D600 actuals and
  bundled settlement, D601 volumetric statements, fee-only monthly settlement,
  volume PPA deltas and contract-wide convention locks, and D606
  `read_gas_storage_actuals_heads` D375 cutoff isolation, worker ACLs,
  `gas_storage_in_term_plan_v1` recording, completed-day immutability and
  maturity guards.
- `python3 tools/check_gas_storage_extrinsic.py --pg-bin <PostgreSQL 19 bin>`
  verifies migration `0540` RLS, immutability, ACLs, zero backfilled rows, all 4
  policy modes, head-only D238 idempotency, `A -> B -> A` reversion, D375
  historical isolation, and paged history.
- `python3 tools/check_module_boundaries.py` verifies module ownership across all
  touched migrations, C# files and frontend modules.
- `npm --prefix web run build` and `node --test` on
  `web/tests/gas-storage-activity.test.mjs`, `gas-storage-extrinsic.test.mjs`,
  `gas-storage-insight.test.mjs`, `gas-storage-ticket.test.mjs`, and
  `valuation-status.test.mjs`, plus headless Chrome browser tests
  `web/tests/gas-storage-activity-browser.test.mjs`,
  `gas-storage-view-browser.test.mjs`, and
  `gas-storage-extrinsic-browser.test.mjs` verify statement paste
  parsing, in-place reconciliation preview, actuals recording unlock + host
  refresh, uncertain actuals recovery across remounts, settlement receipt recovery, D606 status wording,
  and all pre-existing extrinsic/proposal browser flows.

## Remaining work

1. A manual plan editor in the Workbench (including curing an inadmissible
   in-progress gas day without using the API directly), and an automated browser
   check of the booking ticket.
2. Value or return terms for inventory held at the end of the plan, and a cost
   for opening inventory.
3. Retained currency-default discount curve wiring in booked storage portfolio
   valuation (the domain `GasStorageExtrinsicInstrument` and
   `GasStorageCapacityChargeSide` already consume `PricingInputs.Discounts`;
   booked portfolio execution currently passes explicit undiscounted setup).
4. Phase 4: P46 counterparty statements / received-invoice matching, payment
   execution, and F5–F11 WACOG inventory costing and GL accounting close.
5. Started-term valuation-policy governance revisions (policy changes currently
   remain pre-term only), a dedicated HTTP risk-run integration check over a
   started-term booked gas storage contract, and explicit correlation-matrix
   shock axes in `RiskEngine` for CSO and cross-curve storage risk, each with
   its own decision.
6. Interpolated or percentage ratchets, cash fuel, simultaneous nominations,
   overrun charges, written (sold) storage capacity, base/cushion gas PP&E and
   contract amendment.
