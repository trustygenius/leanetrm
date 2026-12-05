# Crude parcel delivery through shared back office and financial close

Status: plan for review and finalization, 2026-12-05, based on master `928a899c`.
D533 parcel identity, measurement and native fulfillment are merged through
PR #490 (migration 0485); PR #485 is closed as superseded. No cost phase below is
implemented or qualified by this document. Implementation starts after F0 is
resolved. The [cost contract](crude-parcel-cost.md) and
[shared accounting-close contract](accounting-close.md) define the delivery.
User-approved direction includes consolidated human workflows and shared backend
contracts across asset classes and markets; crude is the first accounting consumer.

## Outcome

An operator can enroll one existing received D533 parcel for costing, inspect its confirmed title,
allocate it to two sales, distinguish reserved from available remaining stock,
adopt supported acquisition/freight costs, dispatch under existing native rules,
retain a parcel cost statement and apply a late freight correction without
rewriting quantity, issued cash documents or the earlier statement.

The initial landed-cost coverage is explicit goods-only acquisition plus separately
borne inbound freight, with evidence of non-overlap.
The deliverable extends through evidenced accruals, invoice matching, AP/AR,
recognition, journals, reconciliation, inventory measurement and controlled
financial close for the admitted book. A complete shipping system, bank execution,
entity-wide financial statements and post-delivery PV are outside this qualification.
Shared Settlements components and product adapters serve this workflow; no crude-only
back-office application, document store or journal engine is created.

## F0 — Finalize the contract before implementation

The policy direction and scope through financial close are agreed. D533 remains
the implemented physical baseline; all cost and accounting phases below are
unimplemented. F0 instantiates explicit qualified contracts from the accepted
direction, resolves the remaining choices below and records evidence in the
decision record. It does not ask again whether to include accounting. Live policy
publication, permission grants and repository publication remain separate actions.

| Remaining finalization | Selected direction and required resolution |
| --- | --- |
| First consumer bounds | Retain the proposed unsplit full fixed-price receipt before dispatch, one grade/60°F basis and exact currency; confirm these restrictions and eligible specific identification against the accounting book. No hidden FIFO/average policy for commingled inventory. |
| Book and opening boundary | Select entity, US-GAAP applicability, functional currency, calendar/timezone, account mappings and accounting-start cutoff. Use a fresh synthetic book with evidenced opening cash/equity and no previously accounted native activity for first qualification. Live historical onboarding needs a separate reconciled opening/source-consumption contract. |
| Sources and signs | Admit evidenced receipt/native terms before invoice and separately incurred freight estimates; match the eventual invoice to the same cost occurrence. Validate receive/pay direction and signed I <= 0, with C = -I; explicit zero differs from missing evidence. First acquisition mismatch is an exception, not an unselected price correction. |
| Recognition | Qualify control/title/receipt and control/title/dispatch coincidence and unconditional receivable rights for this bounded profile. Specify exact recognition and period populations; reject unsupported divergence while retaining physical facts. |
| Capitalization and completeness | Review included goods/inbound freight and evidence of non-overlap. Record unsupported charges as exceptions until a supported disposition exists. Select the inventory identification method and accepted rounding oracle; no omitted fees in a complete-close claim. |
| Fiscal corrections and measurement | Pin applicable ASC 330/270/606/250/855 treatment, account mapping, error/estimate/subsequent-event classification workflow, statement-issuance state, materiality assessment and fiscal timezone. Qualify annual and interim basis layers, recovery caps and positive/negative freight/write-down cases independently, including reductions beyond carrying value or an explicit accounting exception that blocks close. No generic arrival-date or UTC-period default. |
| Authority and operations | Define explicit operational/cost/matching/posting/close/reopen/payment role mappings and separation of policy approval. Retain complete-scope authorization and replay. Opted-in cost dispatch still requires its cost-operation right, not journal-posting authority; missing data may be incomplete, missing rights refuses. |
| Supported transitions and limits | Confirm cost-source coverage changes, unsupported acquisition corrections, native paid-document rules, fresh-book bounds, proposed 100 freight claims/10,000 revisions and complete manifest budgets. Typed exceptions cannot override missing support. |
| Shared delivery dependencies | Reconcile current P46/P47 statement/document/cash adapters and future received matching once; select the shared integration points and prove unlike-source semantics. No duplicate source registry or per-commodity UI/backend fork. |
| Human/assistant acceptance | Approve concrete consolidated list/detail/review and book-close prototypes in the existing Settlements workspace, embedded finance details from physical workspaces, plain factual copy, accessibility and typed command/recovery parity. No marketing copy or duplicate screens. |
| Close authority and external boundary | Define exact admitted book coverage, close/reopen/issuance authority and reconciliation rules. Internal subledger close is required. External GL export requires a named consumer and acknowledged reconciliation before claiming external completion; it is not an invented adapter prerequisite. |

Routine names/refactoring can be resolved during implementation. Missing financial
semantics or book inputs cannot be delegated to an implicit developer default.

## Implementation sequence

Each phase starts with a meaningful failing behavior check and ends with its
listed acceptance evidence. Unit expectations come from the independent cases
below, not a second call to the same allocator. Keep UI/API/agent behavior on the
same authorized native operations.

### F1 — Establish the D533 reuse boundary and independent cost oracle

- Trace D533 parcel/plan/fulfillment and native receipt, reservation, dispatch,
  invoice (including signed cash-to-cost normalization), correction and replay
  paths through the managed domain, API store and
  database functions. Preserve the shared physical-operation/publication fences
  and the authenticated measurement-result boundary.
- Preserve D533 parcel/measurement/fulfillment and fixed/indexed/sale-cash baselines
  before extraction. No native behavior is inferred from a proposed class name.
- Add the narrow managed parcel-cost contracts using project-owned quantity,
  currency and exact arithmetic. Test one component and multiple component
  totals independently of persistence or HTTP.
- Implement explicit cost completeness, cumulative allocation and predecessor
  differences. No generic ledger, formula interpreter or new commodity switch.

Exit: the quantity/cost examples and rounding cases pass; no source is inferred
from a mark, price average, payment amount or hidden current context.

### F2 — Attach a cost scope to an existing parcel and fulfillment

- Reuse the existing parcel ID and exact fulfillment/receipt relationships. Add
  only cost enrollment, policy pins and cost-sequence relationships; no second
  parcel master. Enforce unique parcel and stable receipt-lineage enrollment.
- Require one whole fulfilled owned receipt and compatible governing quantities.
  Adopt existing reservations explicitly through D533 before enrollment; refuse
  preexisting dispatches, unlinked reservations, split parcels or multiple supply
  receipts in this profile.
- Keep native receipt/title/reservation/dispatch writers authoritative. An
  opted-in dispatch appends its exact native-event-linked cost sequence atomically,
  including the sale fulfillment and an explicit incomplete-cost state if needed.
- Guard every native dispatch entry path and receipt correction path for an
  enrolled parcel; new cost operations cannot be bypassed through the old API.
  Guard policy/book/source-scope changes, new parcel splits or invalidating
  governing quantities, plan replacement and unsupported freight-coverage changes
  as well. Retain D533's fulfilled-source restrictions; observations that are not
  adopted as governing quantity remain evidence and do not remeasure cost Q.
- Preserve the sale's shared capacity across other purchases. Scope parcel
  contribution reports honestly if a sale also receives other sources.
- Support valid dispatch with missing cost as incomplete, not zero.

Exit: native quantity conservation and title remain correct with and without
cost enrollment. Existing physical parcel IDs, rows and command outcomes are unchanged.

### F3 — Adopt acquisition and freight and retain statements

- Implement reviewed adoption of evidenced receipt/native fixed terms or the
  matching active acquisition invoice, incurred freight claim lines or the
  no-freight election, and the explicitly published profile. Confirming invoice
  evidence replaces the source for one acquisition component, never adds it again.
- Use typed source FKs and exact currency/coverage. Reject source duplication,
  overlapping acquisition/freight coverage, excluded fees, stale source heads and
  acquisition-invoice voids that would
  invalidate accepted cost. Payment reversals alone do not erase invoice cost.
- Accept cost source membership, allocations, result manifest and request receipt
  atomically. A recorded active freight revision cannot be left without its
  corresponding cost outcome; missing other components retain incomplete status.
- Validate exact source totals, complete manifest and cumulative allocation
  equations at native admission. Exercise forged but total-conserving computed
  payloads through direct SQL; browser/API hashes must not authorize cost values.
- First adoption after a valid uncosted dispatch records initial known cost on
  its existing sequence, not a correction from zero or another withdrawal.
- Retain statement source versions, quantity manifest, policy, engine, rounding,
  effective time and certified knowledge cutoff. Separate read-only preview
  from accepted facts and durable statement creation.

Exit: the operator can retain statement S1 from the design's two-sale example;
all component totals reconcile exactly and estimate/actual status is visible.

### F4 — Apply and explain late freight

- Replace the same claim total with an explicit predecessor and documentary cause.
- Recompute predecessor and replacement costs against one complete current
  dispatch manifest. Persist linked dispatch/stock adjustments, not overwritten
  original assignments or a second additive freight charge.
- Serialize correction against dispatch, source reuse, policy/source heads and
  current authorization. A stale preview fails even if changed sources have
  identical amounts.
- Preserve original request recovery, semantic no-op behavior and old statements.
  Test a reduction and zero-amount finalization, not only an increase.
- Keep service coverage, correction-effective time, invoice dates and knowledge
  time distinct. Decline unsupported backdating and fiscal posting.

Exit: S1 remains exact; a newer statement explains +8,000/+7,000/+5,000 from the
20,000 freight increase, without a new receipt, payment or acquisition invoice.

### F5 — Deliver costs through shared workspace components

- Use the shared filterable paged parcel table; row selection opens quantity,
  title, sales allocations, costs, corrections and retained statements.
- Reuse the delivery workbench/native operation shell and existing source tables;
  do not build a parallel inventory screen with its own arithmetic.
- Present received/dispatched/reserved/available/owned quantities independently.
  Show landed-cost coverage, estimates, actuals and incomplete reasons. Embed/link
  the same shared finance detail and review components
  from existing Parcels & movements; matching and journals belong to the common
  Settlements workspace, not a new crude directory. Display user-zone instants
  with explicit DST-safe inputs, date-only
  operating dates, human references and separate audit details.
- Exercise enrollment, allocation, dispatch, cost adoption, S1, correction and
  corrected readback in the native browser with contractual PV unavailable.
- Invalidate stale reviews on context/source changes; retain uncertain command
  payloads for retry/status after lost responses and reload. Historical views
  remain read-only.
- Bind any exposed agent operation to the same typed native command and existing
  authorization workflow; adding page context grants no cost-policy authority.

Exit: the complete flow is usable through the application, with backend totals
and no quantity/cost duplication after retries.

### F6 — Qualify the cost phase and preserve the integration boundary

- Use a disposable unmodified PostgreSQL database and original synthetic fixtures.
- Additive migration after the merged baseline must preserve D533 parcels,
  authenticated measurements and fulfillments, plus fixed/indexed receipts,
  allocations, dispatches, invoices, corrections, commands and older knowledge
  views. Do not rewrite migration 0485, auto-enroll parcels or invent earlier cost
  evidence. Select the next migration identity against the integration target.
- Exercise direct SQL/native/HTTP invariants, full source authorization,
  concurrent writers, exact bounds and partial failures/rollback.
- Run relevant managed, API, frontend and native browser checks, including
  existing parcel/measurement/fulfillment, fixed/indexed crude and delivery
  workbench baselines. Add cost qualification to the existing CI routing tests.
- Obtain independent adversarial review for numerical, temporal and authorization
  behavior, source reuse, upgrade integrity and any release-boundary changes.
- Update actual capability/limitations and verification evidence in the owning
  guides, README, architecture, decisions and delivery plan.

Exit: CP01–CP21 are evidenced, cost review findings resolved and documentation
reconciled. F6 completes the operational cost phase only; F7–F11 remain required.
Local qualification does not imply merge, deployment, activation or publication.

### F7 — Shared book, journal and accrual foundations

- Implement the book/policy/period/account-map boundaries with a fresh synthetic
  opening manifest and explicit source participation. Do not invent prior journal
  history from old invoices/payments or auto-enroll existing books.
- Implement the common managed/native journal admission for openings and accruals:
  exact source-purpose uniqueness, balanced/source-derived amounts, period/policy
  pins, current authority and atomic request receipts. F9 extends its recognition
  cases; it does not create another journal engine.
- Reuse P46/P47 typed adapters; distinguish uninvoiced accounting accruals from
  commercial obligations. Prove native delta versus replacement-total semantics
  on crude and an unlike existing source without claiming its journal support.
- Qualify full receipt acquisition and incurred freight recognition before invoice,
  sign normalization, unsupported-source exceptions and exact recognition quantities.
- Preserve Instrument/Side and current-source authority boundaries.

Exit: AC01 and opening/adapter cases pass through common native journal admission;
no independent accrual journal store. Recognition/correction cases continue in F9.

### F8 — Invoice matching, open items and cash reconciliation

- Deliver the required P46 received-document and matching capabilities once in
  the shared workspace, retaining existing issued-document correction rules.
- Match purchase and freight sources with stable duplicate guards. Clear/reclassify
  accruals on invoice recognition, including zero cost-difference actualization.
- Reuse existing purchase/sale cash applications; qualify the supported freight
  obligation/document/payment consumer. Paid corrections retain original bank
  evidence and explicit credit balances; unsupported refund/netting refuses.
- Reconcile AP/AR, GRNI, freight accruals, unbilled unconditional receivables,
  disputes, holds and all matching exceptions. No implicit tolerance/write-off.

Exit: AC02/09/17 and matching/retry cases pass, with no duplicate claim, cost or
cash. The complete AC03 sales-and-cost journal oracle is finalized in F9.

### F9 — Revenue, cost recognition and period corrections

- Extend the F7 common managed/native journal contract with exact source-purpose
  uniqueness, account mappings, policy/period pins and atomic request receipts.
- Qualify revenue/COGS/control coincidence and unconditional AR; separate document
  issue from recognition and payment. No control evidence means no successful
  accounting recognition through a dispatch-only shortcut.
- Require explicit estimate/error/subsequent-event treatment and period manifest.
  Retain current operational versus earlier-period allocation bridges, adjusting
  journals and later-period basis propagation without rewriting old results.
- Enforce close/state/current-authority fences on every posting path; after-close
  replay returns the existing result without attempting a new posting.

Exit: full journal oracle, period-population cases and native forged-payload
refusals pass. A balanced batch alone is not a complete accounting result.

### F10 — Inventory measurement, reconciliation and financial close

- Qualify annual/interim write-down layers, eligible recoveries, basis allocation
  on withdrawal and freight changes after measurement under the selected policy.
- Implement complete book/period discovery, opening/source/journal/control-account
  reconciliation, missing-source/unsupported-charge exceptions and issued-statement
  assessment. Enforce whole-population fences against source arrival and posting.
- Retain immutable close manifests, controlled reopen/adjust/reclose and historical
  reporting. A filtered queue or one parcel cannot establish full-book completion.
- Qualify the admitted synthetic book through AC14's balance-sheet oracle. State
  internal close and external GL/entity reporting status independently. Deliver a
  GL adapter only for a named consumer with acknowledged idempotent reconciliation.

Exit: AC05–AC14/18/20 pass with annual/interim, late-evidence and concurrent-close
examples. Unhandled activity blocks whole-book close rather than being omitted.

### F11 — Consolidated cross-asset workflow and final qualification

- Evolve existing Settlements into shared scoped task views with one list/detail/
  review flow. Reuse Statements/Documents/Cash records and components; no dedicated
  crude matching, freight-AP, journal or close application. Physical workspaces
  embed/link the same finance details. Book-close scope is explicit and complete.
- Run the full receipt/accrual → match → sales → freight true-up → payment → NRV →
  close → reopen/reclose flow in the browser, plus agent/API parity and recovery.
- Qualify keyboard/focus/contrast/responsive behavior, evidence readability and
  review clarity. Use factual operational copy; remove marketing and unnecessary
  implementation language. Check an unlike-product fixture through the shared UI.
- Run appropriate managed, native SQL/API, populated additive upgrade and browser
  checks; add real CI routing only when those checks exist. Review numerical,
  accounting, temporal, authorization, async and release boundaries independently.
- Reconcile architecture, plan, owning guides, README scope and actual verification
  evidence before authorized publication. Do not claim production accounting or
  whole-enterprise close from a synthetic first-book qualification.

Exit: CP01–CP21 and AC01–AC20 pass, independent findings resolved, one shared
human/assistant workflow completes the admitted book close, and all limitations
are visible. No implementation is qualified by this planning review alone.

## Acceptance matrix

| ID | Scenario | Independent expected behavior |
| --- | --- | --- |
| CP01 | Full receipt and two reservations | 100,000 owned; 75,000 reserved; 25,000 available; 7,100,000 remains stock cost until dispatch. |
| CP02 | 40,000 then 35,000 dispatched | Costs 2,840,000 and 2,485,000; stock 25,000 at 1,775,000. Outward title and quantity change only through native dispatch. |
| CP03 | Freight 100,000 to 120,000 | Linked cost deltas +8,000/+7,000/+5,000; total new cost 7,120,000. Earlier S1 and invoices unchanged. |
| CP04 | Freight 120,000 to 110,000 | Deltas -4,000/-3,500/-2,500 at the same quantity manifest; new total 7,110,000. No inferred bank refund or negative physical movement. |
| CP05 | Finalize estimate at unchanged amount | New source/status revision and receipt; monetary delta zero; old-source preview is stale and historical estimate remains visible. |
| CP06 | Dispatch between statements/correction | Dispatch 40,000, then 35,000 before freight changes. The correction compares old/new costs at 75,000 dispatched, not the earlier 40,000 statement. A later final 25,000 withdrawal costs 1,780,000 after the 120,000 freight version. |
| CP07 | All stock or all dispatched | Before dispatch the entire correction belongs to stock. With the parcel fully dispatched, it belongs to retained dispatches; stock quantity/cost are zero. |
| CP08 | Cents and exact ratios | For a 0.01 component over two equal units, withdrawals cost 0.00 then 0.01 under ties to even. Over three one-unit withdrawals, 0.01 allocates 0.00/0.01/0.00; revising total to 0.02 gives 0.01/0.00/0.01, so deltas can have mixed signs. No floating-point tolerance. |
| CP09 | Unknown and excluded costs | Missing acquisition/freight coverage is incomplete. A valid dispatch retains its sequence; later first adoption records initial cost, not a delta from assumed zero. The earlier incomplete statement is unchanged. Typed no-freight differs from missing freight. Wrong currency, partial coverage, unsupported charges or negative cost-component total refuse. |
| CP10 | Source corrections and reuse | Receipt or acquisition invoice cannot be revised/voided through a bypass after adoption. Duplicate parcel/receipt enrollment and actual freight-line reuse cannot create another cost pool, including through a new supplier/document revision. Policy/book/claim-set changes and actual-to-estimate regression refuse. Payment reversal does not remove acquisition cost; legacy independent corrections still work. |
| CP11 | Temporal and retained evidence | S1 replays exact inputs/results under its cutoff. Later service evidence, claims, plans or sales cannot enter that manifest or leak through current-head selection. An explicitly later-known view retains its own context; unsupported effective backdating refuses. Unavailable exact replay is explicit. |
| CP12 | Native capacity and concurrency | Competing allocations/dispatches preserve native receipt and sale bounds. Dispatch-versus-cost-correction races admit a serialized current result or reject stale review, never mixed old/new manifests. |
| CP13 | Retry and atomicity | Lost-response retry returns the first outcome. Equivalent fact/new request is a no-op; changed value is a linked revision. Rolled-back transactions publish no partial charge, allocation or command receipt. |
| CP14 | Authority and privacy | Hidden purchase/sale/source or revoked access refuses complete totals, writes, recovery and export without revealing residuals or head metadata. Paging never weakens full admission. |
| CP15 | Native UI | Shared tables show the entire two-sale flow, reserved versus owned stock and estimate/actual cost, including reload recovery and read-only historical inspection. No dependency on successful post-delivery PV. |
| CP16 | Upgrade and bounds | Existing D533 identity/measurement/fulfillment and fixed/indexed histories remain exact. No automatic cost enrollment. Accepted limit and next-item rejection are tested; directory truncation never truncates cost scope. |
| CP17 | Acquisition/freight overlap | Freight already embedded in purchase cost, duplicated between claims, or lacking evidence of separate owner liability refuses cost adoption. Transport mode, Incoterms or an invoice label cannot resolve missing coverage. |
| CP18 | Component and direct-SQL integrity | Two 0.01 components over two equal withdrawals allocate combined 0.00 then 0.02, not 0.01 each. Tampering one dispatch's cents while preserving the grand total, omitting a sale, or substituting a source refuses atomically at the native boundary. |
| CP19 | Cost scope versus parcel changes | A split/multiple-receipt parcel refuses first-profile enrollment. After enrollment, scope-invalidating splits, receipt/governing quantity changes and plan replacements refuse; compatible replacement preserves cost lineage and measured overages remain evidence. Unenrolled D533 workflows still work. |
| CP20 | Native signed invoice to cost | Physical receive/pay-direction invoice -7,000,000 produces acquisition cost +7,000,000 while retaining signed cash. A valid issued zero invoice produces known zero; missing invoice and receipt-based evidence does not. Received consideration, wrong component or contradictory positive cash refuses instead of using abs(). |
| CP21 | Acquisition before invoice and incurred freight | Evidenced full receipt/native terms supplies 7m once; matching invoice confirms the same component, cost delta 0. Missing both sources stays incomplete. Unperformed freight estimate cannot become incurred cost. Acquisition mismatch remains an exception. |

The [financial acceptance matrix](accounting-close.md#financial-acceptance-matrix)
adds AC01–AC20 for shared back office, accounting and close. All cases are future
implementation evidence gates, not claims of executed application checks.

## Existing verification and implementation touchpoints

Use the existing test orchestration rather than inventing flags claimed to exist.
The following are existing anchors, not claims that new cost checks have run:

- [D533 parcel contract](crude-parcels-and-measurement.md),
  [parcel domain checks](../tests/OpenEtrm.MarketData.Checks/CrudeParcelChecks.cs),
  [parcel API checks](../tests/OpenEtrm.Api.Checks/CrudeParcelApiChecks.cs),
  [native/browser qualifier](../tools/check_crude_parcels.py),
  [fulfillment browser flow](../tests/browser/crude-parcel-fulfillment.mjs) and
  [merged migration 0485](../db/migrations/0485_crude_parcels_and_measurement.sql).

- [Crude inventory domain checks](../tests/OpenEtrm.MarketData.Checks/CrudeInventorySalesChecks.cs)
  and [receipt cash checks](../tests/OpenEtrm.MarketData.Checks/CrudeReceiptCashChecks.cs).
- [Crude lifecycle API checks](../tests/OpenEtrm.Api.Checks/CrudeLifecycleChecks.cs),
  [native lifecycle checks](../tools/check_crude_lifecycle.py) and
  [inventory sales browser checks](../tests/browser/crude-inventory-sales.mjs).
- [Crude lifecycle store](../src/OpenEtrm.Api/CrudeLifecycleStore.cs),
  [receipt schema](../db/migrations/0154_crude_receipt_cash.sql) and
  [inventory-sales schema](../db/migrations/0157_crude_inventory_sales.sql).
- [Delivery workbench contract](delivery-workbench.md) and
  [check registry](../tools/check_all.py). Existing preview selectors include
  --crude-lifecycle-check and --indexed-crude-check, with the documented native
  browser options. Add the new cost checks to the appropriate registry during
  implementation; preserve existing `--crude-parcels` checks.

## Definition of completion

All CP01–CP21 and AC01–AC20 cases and declared exclusions are independently
checked. The admitted book reaches reconciled financial close through the shared
workspace and the same assistant operations; source, cost, journal and close
history remain exact. Existing native consumers survive. No commodity-specific
back-office fork, duplicate source store or speculative framework remains.
Verification records state actual executed workloads and results only.

The broader [parcel/LNG/NGL scope](parcel-cargo-accounting.md), full shipping
fees/demurrage, cost methods across pooled parcels, indexed acquisition true-ups,
other accounting product adapters, tax/consolidation, external GL connectors
without a named consumer and complete entity financial statements remain outside
this first qualified book scope. Shared accounting through its bounded financial
close is required delivery, not a later unspecified increment.
