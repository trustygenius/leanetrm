# Crude parcel delivery through shared back office and financial close

Status: plan for review and finalization, 2026-12-05, reviewed against master `e9b97075`.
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
| Enrollment visibility | Qualify the minimal structural enrollment and coverage constraints visible to native operators before they affect admission. This grants no cost, adoption, approval or period visibility. With identical native inputs and disclosed constraints, hidden financial state cannot change admission, status or replay. |
| Acquisition-invoice voiding | Select and qualify the void/adoption contract described in the cost design. Specify authorized visibility of any structural restriction, native admission and replay behavior, source/close invalidation, and serialization against financial adoption. Native operators require no added finance rights; hidden financial state cannot determine an observable native outcome. No implementation default is selected. |
| First consumer bounds | Retain the proposed unsplit full fixed-price receipt before dispatch, one grade/60°F basis and exact currency; confirm these restrictions and eligible specific identification against the accounting book. Explicitly exclude `onward_delivery`, which has no owned lot. No hidden FIFO/average policy for commingled inventory. |
| Book and opening boundary | Select exact entity, accounting-book coverage revision and enumerated trading-book IDs (first profile exactly one), US-GAAP applicability, functional currency, calendar/timezone, account mappings and accounting-start cutoff. Qualify coverage changes and trade-book move guards. Use a fresh synthetic book with evidenced opening cash/equity and no previously accounted native activity for first qualification. Live historical onboarding needs a separate reconciled opening/source-consumption contract. |
| Sources and signs | Admit evidenced receipt/native terms before invoice and separately incurred freight estimates; match the eventual invoice to the same cost occurrence. Validate native slot 1, receive/pay terms, positive price and unit multiplier; SQL amount is a nonnegative magnitude with direction -1, so I = amount × direction <= 0 and C = -I. Managed signed cash is not multiplied again. A rounded native zero differs from missing evidence or a zero-price contract. First acquisition mismatch is an exception, not an unselected price correction. |
| Recognition | Qualify control/title/receipt and control/title/dispatch coincidence and unconditional receivable rights for this bounded profile. Specify exact recognition and period populations and unbilled-to-billed AR reclassification on invoice recognition. Qualify the proposed fresh-sale/all-contributions-integral minor-unit restriction across every source purchase; fractional cumulative cash needs a later rounding policy. Reject unsupported financial divergence while retaining native facts. |
| Capitalization and completeness | Review included goods/inbound freight and evidence of non-overlap. Record unsupported charges as exceptions until a supported disposition exists. Select the inventory identification method and accepted rounding oracle; no omitted fees in a complete-close claim. |
| Fiscal corrections and measurement | Pin applicable ASC 330/270/606/250/855 treatment, account mapping, error/estimate/subsequent-event classification workflow, statement-issuance state, materiality assessment and fiscal timezone. Qualify annual and interim basis layers, recovery caps and positive/negative freight/write-down cases independently, including reductions beyond carrying value or an explicit accounting exception that blocks close. No generic arrival-date or UTC-period default. |
| Authority and operations | Define explicit operational/cost/matching/posting/close/reopen/payment role mappings and separation of policy approval. Retain complete-scope authorization and replay. Schedulers keep native rights; system-derived participation needs no finance approval and leaks no financial state. Financial admissions require full financial authority. Closed periods or withdrawn finance rights/policy leave native facts with pending recognition and invalidate close previews. |
| Supported transitions and limits | Confirm cost-source coverage changes, unsupported acquisition corrections, native paid-document rules, fresh-book bounds, proposed 100 freight claims/10,000 revisions and complete manifest budgets. Typed exceptions cannot override missing support. |
| Shared delivery dependencies | Deliver the required, currently unimplemented P46 C/P47 shared adapter contracts in F7 and P46 C/D/E open-item/cash/received-matching slices in F8. Pin freight vendors to exact `trading.counterparties` revisions with service-vendor role; no fabricated agreement. Preserve receipt/dispatch/claim-line grain independently of gas monthly statements. No duplicate source registry or per-commodity UI/backend fork. |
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
  cost enrollment, policy pins and cost-sequence relationships; no second parcel
  master. Introduce shared accounting-book coverage identity/revisions here for
  this named consumer; F7 extends that same identity. Pin the exact native trade
  revisions/book IDs and enforce unique parcel and receipt-lineage enrollment.
- Require one whole fulfilled owned receipt and compatible governing quantities.
  Adopt existing reservations explicitly through D533 before enrollment; refuse
  preexisting dispatches, unlinked reservations, split parcels, multiple supply
  receipts or `onward_delivery` in this profile. New guards require the selected
  trading book for purchase and every sale; native same-entity checks alone do not.
- Keep native receipt/title/reservation/dispatch writers authoritative. An
  opted-in dispatch appends system-derived participation keyed by native
  `trading.crude_dispatches.id`, with a distinct ordinal for each partial dispatch.
  Retain native authorization; participation selects no approved costs or fiscal
  period. Advance the internal book population generation and leave finance admission pending;
  native result/status/replay contains no hidden financial metadata.
- Guard every native reservation/dispatch, plan mutation and receipt correction
  path for enrolled scope. Fence accounting coverage revisions and native trade-book
  moves; unsupported invalidation refuses at the mutation, not a later report.
  Guard policy/book/source-scope changes, new parcel splits or invalidating
  governing quantities, plan replacement and unsupported freight-coverage changes
  as well. Retain D533's fulfilled-source restrictions; observations that are not
  adopted as governing quantity remain evidence and do not remeasure cost Q.
- Preserve the sale's shared capacity across other purchases. Scope parcel
  contribution reports honestly if a sale also receives other sources.
- Support otherwise valid native dispatch despite missing costs or withdrawn
  financial rights/policy or a closed period; financial state remains pending,
  never successful zero. Retry/no-op preserves the original ordinal/generation.

Exit: native quantity conservation and title remain correct with and without
cost enrollment. Existing physical parcel IDs, rows and command outcomes are unchanged.

### F3 — Adopt acquisition and freight and retain statements

- Implement reviewed adoption of evidenced receipt/native fixed terms or the
  matching active acquisition invoice, incurred freight claim lines or the
  no-freight election, and the explicitly published profile. Confirming invoice
  evidence replaces the source for one acquisition component, never adds it again.
- Use typed source FKs and exact currency/coverage. Reject source duplication,
  overlapping acquisition/freight coverage, excluded fees and stale source heads.
  Implement acquisition-invoice voiding only under the F0-selected contract,
  preserving native paid-document restrictions and explicit financial completeness.
  Payment reversals alone do not erase invoice cost.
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

Exit: CP01–CP23 are evidenced, cost review findings resolved and documentation
reconciled. F6 completes the operational cost phase only; F7–F11 remain required.
Local qualification does not imply merge, deployment, activation or publication.

### F7 — Shared book, journal and accrual foundations

- Extend F2 accounting-book coverage with policy/period/account-map boundaries,
  a fresh synthetic opening manifest and explicit source participation. Do not invent prior journal
  history from old invoices/payments or auto-enroll existing books.
- Implement the common managed/native journal admission for openings and accruals:
  exact source-purpose uniqueness, balanced/source-derived amounts, period/policy
  pins, current authority and atomic request receipts. F9 extends its recognition
  cases; it does not create another journal engine.
- Deliver the required P46 C/P47 shared typed adapter and authorized-read contracts
  here (currently unimplemented), preserving native source grain without requiring
  gas agreement/month. Distinguish accounting accruals from commercial obligations;
  prove crude and unlike-source correction semantics without claiming the latter's
  journal support or completion of broader P47 rollout. Reuse equivalent merged
  work if it arrives first; never build a second adapter for the same source.
- Extend atomic native source participation to invoice issue/void and payment/
  reversal paths, preserving authorized commercial inputs/results and hiding
  additional cost/accounting/close state. Fence complete book coverage/source
  population even before period classification.
- Qualify full receipt acquisition and incurred freight recognition before invoice,
  sign normalization, unsupported-source exceptions and exact recognition quantities.
- Preserve Instrument/Side and current-source authority boundaries.

Exit: AC01 and opening/adapter cases pass through common native journal admission;
no independent accrual journal store. Recognition/correction cases continue in F9.

### F8 — Invoice matching, open items and cash reconciliation

- Deliver required P46 C open-item, D cash-application and E received-document/
  matching slices once over F7 shared adapters. These are work in F8, not installed
  gas APIs. Preserve existing issued-document correction rules and native grain.
- Admit exact counterparty revisions as service vendors with owning legal entity
  and claim role; no commodity agreement or duplicate vendor/obligation master.
- Match purchase and freight sources with stable duplicate guards. Clear/reclassify
  accruals on invoice recognition, including zero cost-difference actualization.
- Reuse existing purchase/sale cash applications; qualify the supported freight
  obligation/document/payment consumer. Paid corrections retain original bank
  evidence and explicit credit balances; unsupported refund/netting refuses.
- Reconcile AP/AR, GRNI, freight accruals, unbilled unconditional receivables,
  disputes, holds and all matching exceptions. No implicit tolerance/write-off.
  F9 qualifies the linked sale recognition and invoice/void/reissue AR bridge;
  F8 alone does not establish revenue recognition.

Exit: AC02/09/17/22 and matching/retry cases pass, with no duplicate claim, cost or
cash. The complete AC03 sales-and-cost journal oracle is finalized in F9.

### F9 — Revenue, cost recognition and period corrections

- Extend the F7 common managed/native journal contract with exact source-purpose
  uniqueness, account mappings, policy/period pins and atomic request receipts.
- Qualify revenue/COGS/control coincidence and unconditional AR; separate document
  issue from recognition and payment. Dispatch recognizes unbilled AR; matching
  its native dispatch-backed invoice reclassifies to billed AR with zero new
  revenue/COGS. Qualify void/reissue without losing the receivable or bypassing
  native cash restrictions. No control evidence means no successful recognition.
- Qualify cash rounding across the full sale stream, including other purchases,
  using the proposed cutoff and exact-minor-unit eligibility contract for every
  contribution. Reordered fractional dispatch invoices and mixed-source half-cent predecessors
  remain native facts but block affected financial completeness; never change
  native invoice order or silently reuse parcel cost rounding.
- Require explicit estimate/error/subsequent-event treatment and period manifest.
  Retain current operational versus earlier-period allocation bridges, adjusting
  journals and later-period basis propagation without rewriting old results.
- Enforce close/state/current-authority fences on every posting path; after-close
  replay returns the existing result without attempting a new posting.

Exit: full journal oracle, AC23–AC25, period-population cases and native forged-payload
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

Exit: AC05–AC14/18/20/21 pass with annual/interim, late-evidence and concurrent-close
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

Exit: CP01–CP23 and AC01–AC25 pass, independent findings resolved, one shared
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
| CP10 | Source corrections and reuse | A fulfilled D533 receipt remains non-correctable under the native physical contract regardless of financial adoption. For acquisition-invoice voiding, hold native inputs and disclosed structural enrollment constant while varying hidden adoption, approval and period state: native admission, status and replay must not disclose those differences. Verify the F0-selected restriction or permitted-void participation path, including void-versus-adoption races, unchanged native permissions and paid-document rules, preserved history, and no duplicate participation or implicit cost-source fallback. Duplicate parcel/receipt enrollment and actual freight-line reuse cannot create another cost pool, including through a new supplier/document revision. Policy/book/claim-set changes and actual-to-estimate regression refuse. Payment reversal does not remove acquisition cost; legacy independent corrections still work. |
| CP11 | Temporal and retained evidence | S1 replays exact inputs/results under its cutoff. Later service evidence, claims, plans or sales cannot enter that manifest or leak through current-head selection. An explicitly later-known view retains its own context; unsupported effective backdating refuses. Unavailable exact replay is explicit. |
| CP12 | Native capacity and concurrency | Competing allocations/dispatches preserve native receipt and sale bounds. Dispatch-versus-cost-correction races admit a serialized current result or reject stale review, never mixed old/new manifests. |
| CP13 | Retry and atomicity | Lost-response retry returns the first outcome. Equivalent fact/new request is a no-op; changed value is a linked revision. Rolled-back transactions publish no partial charge, allocation or command receipt. |
| CP14 | Authority and privacy | Hidden purchase/sale/source or revoked access refuses financial totals, cost writes, financial recovery and export without revealing residuals or head metadata. Native physical authority is separate (CP23). Paging never weakens full financial admission. |
| CP15 | Native UI | Shared tables show the entire two-sale flow, reserved versus owned stock and estimate/actual cost, including reload recovery and read-only historical inspection. No dependency on successful post-delivery PV. |
| CP16 | Upgrade and bounds | Existing D533 identity/measurement/fulfillment and fixed/indexed histories remain exact. No automatic cost enrollment. Accepted limit and next-item rejection are tested; directory truncation never truncates cost scope. |
| CP17 | Acquisition/freight overlap | Freight already embedded in purchase cost, duplicated between claims, or lacking evidence of separate owner liability refuses cost adoption. Transport mode, Incoterms or an invoice label cannot resolve missing coverage. |
| CP18 | Component and direct-SQL integrity | Two 0.01 components over two equal withdrawals allocate combined 0.00 then 0.02, not 0.01 each. Tampering one dispatch's cents while preserving the grand total, omitting a sale, or substituting a source refuses atomically at the native boundary. |
| CP19 | Cost scope versus parcel changes | A split/multiple-receipt parcel or `onward_delivery` receipt refuses first-profile enrollment; onward delivery creates no owned stock. After enrollment, scope-invalidating splits, receipt/governing quantity changes and plan replacements refuse; compatible replacement preserves cost lineage and measured overages remain evidence. Unenrolled D533 workflows still work. |
| CP20 | Native invoice representation to cost | SQL magnitude 7,000,000 × direction -1 yields signed I = -7,000,000 and C = +7,000,000; managed signed cash gives the same result without another sign multiplication. Direct SQL checks slot 1, exact receipt/trade linkage, purchase +1, consideration -1, positive price, unit quote multiplier exactly one and nonnegative magnitude. Valid positive-price rounded zero is known zero; missing evidence, zero-price terms, wrong slot/sale/direction or fabricated amount refuse. |
| CP21 | Acquisition before invoice and incurred freight | Evidenced full receipt/native terms supplies 7m once; matching invoice confirms the same component, cost delta 0. Missing both sources stays incomplete. Unperformed freight estimate cannot become incurred cost. Acquisition mismatch remains an exception. |
| CP22 | Same entity, different trading books | Native unenrolled same-entity book-A purchase/book-B sale keeps existing behavior. Cost enrollment with that reservation refuses; after valid enrollment a cross-book reservation, plan change or trade-book move refuses at its native mutation. Exact coverage and trade revisions are retained. Hold native inputs and disclosed structural constraints constant while varying hidden financial state; admission, status and replay must not disclose it. |
| CP23 | Partial dispatch and scheduler separation | An `AmendTrade` scheduler without cost/matching/posting rights records two partial dispatches against one reservation. Distinct native dispatch IDs yield exactly two ordinals/pending occurrences, including after finance withdrawal. A native-valid Jan 5 dispatch after Jan 2 movement remains admissible despite a hidden Jan 10 cost head; prospective finance admission bridges the new participation without rewriting old statements. Retry adds neither ordinal nor generation; finance later allocates each once. Native results disclose no cost totals, financial heads or blockers. |

The [financial acceptance matrix](accounting-close.md#financial-acceptance-matrix)
adds AC01–AC25 for shared back office, accounting and close. All cases are future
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

All CP01–CP23 and AC01–AC25 cases and declared exclusions are independently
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
