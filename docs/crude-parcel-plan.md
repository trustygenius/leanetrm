# Crude parcel delivery through shared back office and financial close

Status: F0 selections and review corrections merged through PR #514; F1–F2 merged
in PR #518 (D544, migration 0492); F3 merged in PR #531 (D554, migration 0522;
deployment qualification remains separate).
F4 late freight revisions and adjustment bridges (D566, migration `0532`) merged
in PR #554 (deployment qualification remains separate); F5 shared workspace
components and assistant parity (D573, migrations `0536`–`0537`) merged in PR
#565 (deployment qualification remains separate); F6 operational cost-phase
qualification (D599, CP01–CP26, populated `0491`→`HEAD` upgrade preservation,
live `crude_parcels` assistant E2E and CI routing) is implemented on branch
`codex/parcel-f6-20261214`, pending integration; F7–F11 remain planned.
PR #511 merged the F0 design from PR #499; both #499 and the earlier #493 are
closed as superseded. PR #514 resolved the five #499 review gaps.
PR #492 integrated the design from #493; D533 physical identity, measurement and
fulfillment were merged through PR #490 (migration 0485). PR #485 is superseded.
The F1–F6 implementation and qualification boundaries and explicit limits are in
the [cost contract](crude-parcel-cost.md#f1f2-implementation-boundary-d544). This plan does not
publish a runtime policy, grant access or approve a production accounting book.
The [cost contract](crude-parcel-cost.md) and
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

Completed as a design decision for the first synthetic qualification book on
2026-12-05. The selected contracts below supersede the earlier unresolved F0
choices in PRs #493/#492. F1–F11 supply executable evidence; live-book onboarding,
current standards applicability review, permission grants and runtime policy
activation remain separate gates. No unselected financial behavior may become
a developer default. Shared backend and human/assistant contracts apply across
asset classes and markets; this parcel is their first accounting consumer.

| Decision | Selected first-build contract |
| --- | --- |
| Enrollment visibility | Source-authorized operators see enrollment, receipt/quantity/trading-book constraints and allowed actions with reasons. The structural revision changes only with disclosed constraints. Cost amounts, adoption, approval, financial heads and periods stay private; identical native inputs and visible constraints give equivalent admission/status/replay. |
| Acquisition-invoice voiding | Permit native void under existing authority, payment and invoice-order rules. Atomically record participation and invalidate affected current finance completeness. Qualify explicit same-occurrence, equal-total evidence repair plus required AP/accrual reconciliation. No automatic receipt fallback, monetary correction or hidden-state-dependent native refusal. |
| First consumer bounds | One unsplit full fixed-price owned receipt enrolled before dispatch; one grade and exact 60°F standard-barrel basis. Multiple sales and partial dispatches are supported. Exclude `onward_delivery`, multiple receipts, commingling, indexed acquisition, returns and cost transfers through splits. |
| Book and opening boundary | The explicit synthetic profile below selects one exact entity/accounting book/trading book, USD, fiscal calendar/zone, account mapping and opening. Preserve exact coverage and trade revisions. Scope changes invalidating enrollment or accounted history refuse pending a later transition. Live historical onboarding is excluded. |
| Sources and signs | Accepted receipt/native terms or the matching invoice supports goods cost; evidenced incurred services support freight estimates. SQL amount is nonnegative magnitude: I = amount × direction, C = -I; managed signed cash is not signed twice. Validate slot 1, exact source, receive/pay direction, positive price and quote multiplier one. Qualified rounded zero differs from missing evidence. |
| Recognition | Purchase control/title/receipt and sale control/title/dispatch coincide under explicit evidence; unconditional rights create unbilled AR. A dispatch-backed invoice reclassifies to billed AR without new revenue. No sale dispatch/invoice history before accounting start; every sale contribution across all purchases is exactly representable in currency minor units. Fractional-cent streams remain pending financial exceptions, without blocking native facts. |
| Capitalization and completeness | Specific identification for eligible identifiable lots; goods plus normal separately borne incurred inbound freight with non-overlap. Per-component cumulative minor-unit ties-to-even allocation; reservations retain stock cost. Other charges stay visible unresolved exceptions. No automatic matching tolerance, write-off, omitted fee or commingled FIFO/average assumption. |
| Fiscal corrections and measurement | Explicit estimate/error/subsequent-event classification and selected recognition population/period. Genuine estimate changes affect applicable current/future periods; earlier-period treatment requires controlled adjustment/reopen. Retain annual basis and eligible same-inventory/year interim layers. AC20 is an explicit unsupported accounting exception that blocks affected close. No arrival-date, materiality-percent or automatic current-expense rule. |
| Authority and operations | Use the capability separation below; independent approval for policy publication and close/reopen. Native schedulers/document/cash operators retain native authority; system-derived participation approves no finance. Financial admissions require complete current scope. Withdrawn finance rights/policy and closed periods leave recognition pending without suppressing native facts. |
| Supported transitions and limits | Freight estimates may be revised, actualized and corrected with nonnegative replacement totals, including decreases and unchanged actualization. Pin initial claim coverage/no-freight election; unsupported claim-set, scope or monetary acquisition changes refuse. Select 100 lifetime distinct freight claims and 10,000 accepted freight revisions total per parcel, with the counting and technical-budget rules below. |
| Shared delivery dependencies | F7 delivers required P46 C/P47 shared adapter/read contracts; F8 delivers required P46 C/D/E open-item/cash/received-matching slices once. Reuse equivalent merged work if available. Service vendors use exact counterparty revisions with explicit role and no commodity agreement; retain receipt/dispatch/claim-line grain. |
| Human/assistant acceptance | Adopt the shared list/detail/review and book-close interaction prototype in the close contract. Physical views embed/link the same finance detail. Plain factual copy, accessible interactions, backend totals, complete scope, typed operations and first-outcome recovery are required. Visual refinement and live browser checks are F5/F11 work. |
| Close and external boundary | Reconciled internal book close is required. Valid unpaid AP/AR may remain; unresolved recognition, unreadable or unsupported activity blocks completeness. Immutable close/reopen/reclose needs independent approval. External GL integration awaits a named destination and acknowledged reconciliation; bank execution and entity-wide reporting are excluded. |

### Selected synthetic qualification profile

These are original test-fixture inputs, not installed seed rows or defaults for
real books. F1/F2 materialize a complete fixture manifest with exact IDs/revisions;
labels below never replace typed reference FKs. A missing or ambiguous pin refuses.

| Input | Explicit value |
| --- | --- |
| Legal entity | `SYNTH-ENTITY-01`, revision 1 |
| Accounting book / coverage | `SYNTH-ACCOUNTING-USD`, coverage revision 1, containing only `SYNTH-TRADING-01` under that exact legal entity |
| Financial profile / account map | `synthetic_physical_historical_cost_v1` / `synthetic_usd_accounts_v1`; proposed contract identities, not implemented API names |
| Currency and quantity | Exact pinned USD revision with two minor-unit places; exact native 60°F standard-barrel specification, grade, location and USD/barrel quote with multiplier 1 |
| Accounting start / fiscal zone | January 1, 2026 00:00:00 America/Chicago, equivalent to 2026-01-01T06:00:00Z; no pre-start native transaction or prior accounting consumption |
| Periods | Exact published `ref_data.clock_captures` key and digest for America/Chicago, covering opening and every period boundary (0327); no host/session timezone fallback. January–December fiscal year; half-open monthly periods from local midnight at month start to next month start; monthly bookkeeping closes; explicit quarterly interim and December annual reporting assessments. Operating cost dates keep their UTC-day policy; user display zone selects neither accounting period nor source cutoff. |
| Opening | Dr cash 8,000,000 USD / Cr opening equity 8,000,000 USD; all other opening balances zero with an explicitly empty pre-start source manifest |
| Native acquisition/sales | 100,000 standard barrels at 70 USD/barrel; two sales of 40,000 at 80 and 35,000 at 82, native consideration only; the full financial oracle remains in the close contract |
| Freight | One separately borne incurred inbound claim estimated at 100,000 USD, actualized at 120,000 USD; synthetic supplier exact counterparty revision with service-vendor role |
| Framework boundary | Eligible historical-cost physical purchase/resale under the selected ASC 330/270/606/250/855 examples; no derivative/hedge/FX/tax/consolidation treatment inferred |

| Synthetic account | Role and normal balance |
| --- | --- |
| 1000 Cash | Asset, debit; exact recorded native cash once |
| 1100 Billed receivables | Asset, debit; native invoice identity retained |
| 1110 Unbilled receivables | Asset, debit; unconditional recognized sale occurrence |
| 1200 Inventory gross cost | Asset, debit; admitted acquisition/freight and withdrawals |
| 1210 Inventory basis reductions | Contra-asset, credit; retained annual/interim layers and eligible recovery/withdrawal allocation |
| 2000 Payables | Liability, credit; native goods/freight invoice identities remain distinct subledger items |
| 2010 Goods received, not invoiced | Liability, credit; acquisition occurrence before supported invoice matching |
| 2020 Accrued freight | Liability, credit; incurred service claim before matching |
| 3000 Opening equity | Equity, credit; evidenced synthetic opening only |
| 4000 Revenue | Income, credit; supported control recognition |
| 5000 Cost of sales | Expense, debit; recognized withdrawals including allocated basis adjustments |
| 5100 Inventory measurement loss | Expense, debit; eligible interim recovery credits the same account with retained layer references |

Account numbers are fixture codes, not a universal chart. No suspense, generic
freight variance or automatic write-off account is selected. Statements retain
profit separately from opening equity. Select report-time fiscal-year partitioning:
prior-year accumulated profit and current-year YTD profit are separate equity
components, derived once from the same posted income/expense journals at the
selected cutoff. No retained-earnings account or year-end closing journal is
introduced. Reopening an earlier year invalidates dependent current statements
and closes; retained statements remain exact. See the
[fiscal rollover contract](accounting-close.md#fiscal-year-profit-and-equity-rollover).
Account/policy revisions cannot repost an already consumed source purpose.

### Authority, approvals and bounds

Names below identify capabilities to implement, not existing permission strings
or automatic user grants. Map them to explicit native permissions in the owning
phase, preserve native source authorization, and prove the separation with
synthetic principals. A broad existing trading permission grants no new finance
approval; assistants use the same principal and reviewed command boundary.

| Capability | Selected responsibility |
| --- | --- |
| Native operations | Existing scheduler/document/cash permissions and structural-source view; no new cost/posting authority needed to record native facts |
| Finance preparation and cost/matching approval | Enroll costs; adopt/revise sources; propose and accept evidence repair/matching under complete authorized finance scope |
| Accounting posting | Accept source-derived journal batches under current book/period/policy authority; cannot approve its own policy publication or close/reopen request |
| Treasury application | Existing authorized cash observation/application/reversal; no bank execution, automatic refund or remittance change |
| Policy and close control | A different currently authorized principal approves policy publication and close/reopen from the request's preparer; approval is bound to exact scope, policy/source heads and request digest |

For policy publication and close/reopen, retain both the authenticated actor and
the accountable human for preparation and approval. Resolve the latter through
the exact authenticated delegation (`coalesce(delegator_id, actor_id)`, as in
0096), never a caller-supplied identity. Require currently enabled human
accountable principals, distinct preparer/approver actor IDs **and** distinct
accountable human IDs. A service principal, missing/invalid delegation or agent
delegation chain cannot supply that human identity. This applies from F2/F3
policy publication, not only F10 close.

Delegated agents may prepare or approve through the same reviewed write boundary
only with explicit permission/delegation for that operation and a qualifying
independent human. U1 versus U1's agent, the reverse order, and two agents of U1
all refuse self-approval. Distinct agents accountable to U1/U2 may pass; reusing
one actor on both sides still refuses. A user holding both roles cannot bypass
this separation. Revalidate actor, human, delegation and scope at approval and
commit; current recovery authority may refuse disclosure without changing the
first outcome. Scope/head changes invalidate approval. Native command replay
returns its original native outcome without consulting hidden financial approval
state; these controls grant no new native permission.

The claim limit counts lifetime accepted distinct freight claim identities per
parcel, including zero-valued claims. The revision limit counts all accepted
immutable freight revisions across those claims, including each initial estimate
or actual and unchanged-money actualization. Retries, equivalent-fact no-ops and
rollbacks consume neither limit. Claim deletion/rekeying cannot reset capacity;
coverage addition/removal is unsupported. Limits change only through a separately
reviewed supported transition; reaching a limit does not erase history.

These counts do not bound dispatch × component work, evidence-repair histories,
book discovery or serialized statements. Before each consuming phase is qualified,
select explicit finite count/work/byte budgets in its versioned contract, test
canonical complete-manifest sizing at the maximum and one beyond, and refuse an
oversized financial result without truncating it. Engineering budget values and
benchmarks are implementation gates, not missing financial policy choices. A
finance budget cannot reject an otherwise valid native dispatch/void: its bounded
source participation still commits and financial completeness stays pending.

F0 is complete as a design selection. F1–F2 merged in PR #518, F3 merged in
PR #531, F4 late freight revisions and adjustment bridges merged in PR #554
(D566, migration `0532`; deployment qualification remains separate), and F5
shared workspace components and operating-date `crude_parcels` assistant parity
merged in PR #565 (D573, migrations `0536`–`0537`; deployment qualification
remains separate). Branch `codex/parcel-f6-20261214` implements F6 operational
cost-phase qualification (D599), pending integration. Full financial
qualification continues through F7–F11.
Runtime qualification, production-book applicability/onboarding and activation
remain mandatory and are not implied by this approval or a merged design PR.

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
- Deliver the minimal structural view and its constraint-only revision under
  native source authority. Test disclosed constraint changes separately from
  hidden finance changes; no cost read is required for native eligibility.
- Guard every native reservation/dispatch, plan mutation and receipt correction
  path for enrolled scope. Fence accounting coverage revisions and native trade-book
  relationships; unsupported invalidation refuses at the mutation, not a later
  report. Native crude revisions are immutable revision 1 (0151): pin exact
  `(trade_id, revision, book_id)` and refuse incompatible coverage changes at the
  database boundary. Do not add a trade-book-move mutation solely to test refusal.
- Preserve D533's unique sale line and whole-event fulfillment (0485): one native
  reservation per enrolled sale trade/revision/custody side. A second unlinked
  reservation refuses; multiple partial dispatches of the linked reservation stay
  supported. Plan replacement cannot erase fulfillment or reset that cardinality.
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

Merged in PR #531; deployment qualification remains separate (D554, migration
`0522_crude_parcel_cost_sources.sql`). The
[source-adoption contract](crude-parcel-cost.md#f3-source-adoption-and-statements-d554)
documents commands, authority, immutable statements and bounded scope. Native and
HTTP regression checks accompany the implementation; this is not financial-close
qualification or delivery of the F5 human workspace.

- Implement reviewed adoption of evidenced receipt/native fixed terms or the
  matching active acquisition invoice, incurred freight claim lines or the
  no-freight election, and the explicitly published profile. Confirming invoice
  evidence replaces the source for one acquisition component, never adds it again.
- Use typed source FKs and exact currency/coverage. Reject source duplication,
  overlapping acquisition/freight coverage, excluded fees and stale source heads.
  Implement permitted native acquisition-invoice void with atomic pending
  participation and invalidation, preserving native payment/order restrictions.
  Qualify explicit equal-total, same-occurrence evidence repair, including
  receipt re-adoption only without an active acquisition invoice or unresolved
  discrepancy, and concurrent reissue/void of the replacement.
  F8 adds AP/accrual reconciliation; a cost repair cannot claim book completeness.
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

Merged on `master` in PR #554; deployment qualification remains separate (D566,
migration `0532_crude_parcel_freight_corrections.sql`). The
[late-freight contract](crude-parcel-cost.md#f4-late-freight-revisions-and-adjustment-bridges-d566)
documents `revise_freight`, relational adjustment bridges, statement history,
lifetime multi-claim revision limits and wire bounds. This is not financial-close
qualification.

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

Merged on `master` in PR #565 (D573, migrations
`0536_crude_parcel_cost_workspace.sql` and
`0537_crude_parcels_assistant_page.sql`; deployment qualification remains
separate). The
[F5 workspace contract](crude-parcel-cost.md#f5-shared-workspace-components-and-assistant-parity-d573)
documents `/api/crude/parcels/cost-scope/workspace`, the embedded presentation-only
cost panel inside **Parcels & movements**, reload recovery, `ReadParcelCosts`
visibility separation, operating-date `crude_parcels` assistant parity and the
`crude-parcel-costs` feature-evidence recording flow. This is not financial-close
qualification; F7–F11 remain planned.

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

Implemented on branch `codex/parcel-f6-20261214`, pending integration (D599; no new
database migrations). The
[F6 qualification summary](crude-parcel-cost.md#f6-operational-cost-phase-qualification-d599)
and [verification record](verification.md) document the executed CP01–CP26 SQL/
HTTP/concurrency/UI/assistant checks, populated `0491`→`HEAD` upgrade
preservation, existing baseline regression runs, independent adversarial review
resolutions and CI routing.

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

Exit: CP01–CP26 are evidenced, cost review findings resolved and documentation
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
- Reconcile F3 acquisition void/evidence repair with original posted purposes:
  exact AP-A → goods received, not invoiced → AP-B transitions from either direct
  invoice recognition or receipt-accrual matching, with no new goods
  cost, liability or cash. Retain explicit pending state until all applicable cost,
  source-consumption and journal/period obligations are resolved. Qualify absent
  prior AP posting, repeated void/reissue and conflicting-source cases. Resolve every
  prior posted cash/application/reversal purpose before AP evidence repair; an
  actual bank payment cannot disappear through a native entry reversal.
- Reuse existing purchase/sale cash applications; qualify the supported freight
  obligation/document/payment consumer. Paid corrections retain original bank
  evidence and explicit credit balances; unsupported refund/netting refuses.
- Reconcile AP/AR, GRNI, freight accruals, unbilled unconditional receivables,
  disputes, holds and all matching exceptions. No implicit tolerance/write-off.
  F9 qualifies the linked sale recognition and invoice/void/reissue AR bridge;
  F8 alone does not establish revenue recognition.

Exit: AC02/09/17/22/26/27 and matching/retry cases pass, with no duplicate claim, cost or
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
- Qualify coupled gross/contra/COGS withdrawal rounding and per-layer recovery
  caps with AC07's cent-level cases. Pin the exact 0327 clock capture for period
  boundaries; qualify missing coverage and DST/year boundaries without host rules.
- Derive prior-year accumulated profit and current-year YTD profit by fiscal-year
  partition, without closing journals; qualify dependent rollover after reopen.
- Retain immutable close manifests, controlled reopen/adjust/reclose and historical
  reporting. A filtered queue or one parcel cannot establish full-book completion.
- Qualify the admitted synthetic book through AC14's balance-sheet oracle. State
  internal close and external GL/entity reporting status independently. Deliver a
  GL adapter only for a named consumer with acknowledged idempotent reconciliation.

Exit: AC05–AC14/18/20/21/28/29 pass with annual/interim, late-evidence and concurrent-close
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

Exit: CP01–CP26 and AC01–AC30 pass, independent findings resolved, one shared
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
| CP10 | Source corrections and reuse | A fulfilled D533 receipt remains non-correctable under the native physical contract regardless of financial adoption. For acquisition-invoice voiding, hold native inputs and disclosed structural enrollment constant while varying hidden adoption, approval and period state: native admission, status and replay must not disclose those differences. Verify the selected permitted-void participation and explicit equal-evidence repair path, including void-versus-adoption races, unchanged native permissions and paid-document rules, preserved history, and no duplicate participation or implicit cost-source fallback. Duplicate parcel/receipt enrollment and actual freight-line reuse cannot create another cost pool, including through a new supplier/document revision. Policy/book/claim-set changes and actual-to-estimate regression refuse. Payment reversal does not remove acquisition cost; legacy independent corrections still work. |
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
| CP22 | Same entity, different trading books | Native unenrolled same-entity book-A purchase/book-B sale keeps existing behavior. Cost enrollment with that reservation refuses; after valid enrollment a cross-book reservation, incompatible plan or coverage revision refuses at its mutation. Existing crude trade revision/book is immutable; direct mutation refuses without adding a new move API. Exact coverage and trade revisions are retained. Hold native inputs and disclosed structural constraints constant while varying hidden financial state; admission, status and replay must not disclose it. |
| CP23 | Partial dispatch and scheduler separation | An `AmendTrade` scheduler without cost/matching/posting rights records two partial dispatches against one reservation. Distinct native dispatch IDs yield exactly two ordinals/pending occurrences, including after finance withdrawal. A native-valid Jan 5 dispatch after Jan 2 movement remains admissible despite a hidden Jan 10 cost head; prospective finance admission bridges the new participation without rewriting old statements. Retry adds neither ordinal nor generation; finance later allocates each once. Native results disclose no cost totals, financial heads or blockers. A second reservation for that enrolled sale/revision/custody side refuses under the unique D533 line/fulfillment contract, including after plan replacement. |
| CP24 | Structural visibility and revision | Native operators see only source-authorized enrollment/receipt/book constraints and reasons. Cost/adoption/approval/period changes leave the structural revision and native admission/status/replay unchanged; visible constraint changes advance it and invalidate stale structural proposals. No extra directory or finance right is required. |
| CP25 | Equal acquisition evidence repair | Void adopted 7m invoice A under native rules; current affected cost becomes pending, old statements stay exact. Explicit valid equal B or receipt re-adoption repairs the same occurrence without another cost. Conflicting active invoice, source/amount/direction mismatch or hidden-source omission refuses finance repair. Void/adoption/reissue and replacement-void races serialize, including equal new invoices; replay never reactivates a subsequently voided source. Rounded-zero acquisition repair retains its evidence outcome without invented cost. |
| CP26 | Claim/revision and complete-result budgets | Accept 100 lifetime claims and 10,000 total freight revisions (initial and unchanged actualization included); next accepted claim/revision refuses. Retry/no-op/rollback does not consume capacity. Financial manifest/work/byte limits refuse the whole result; otherwise-valid native dispatch/void still commits bounded pending participation. |

The [financial acceptance matrix](accounting-close.md#financial-acceptance-matrix)
adds AC01–AC30 for shared back office, accounting and close. CP01–CP26 are
qualified for the operational cost phase on branch `codex/parcel-f6-20261214`
(D599, pending integration; see [verification](verification.md)); AC01–AC30
remain future F7–F11 implementation evidence gates, not claims of executed
application checks. Note on CP24: `0485`'s `trading.crude_parcel_state_version`
intentionally excludes `trading.crude_parcel_cost_enrollments` to preserve
`sourceVersion` across upgrades (D541), while enrollment advances
`costStructure.constraintRevision` (`null` → `enrollmentId`) and `0492`
triggers refuse incompatible pre-enrollment proposals (`422
crude_cost_structure`).

## Existing verification and implementation touchpoints

Use the existing test orchestration rather than inventing flags claimed to exist.

- [D533 parcel contract](crude-parcels-and-measurement.md),
  [parcel domain checks](../tests/OpenEtrm.MarketData.Checks/CrudeParcelChecks.cs),
  [parcel API checks](../tests/OpenEtrm.Api.Checks/CrudeParcelApiChecks.cs),
  [native/browser qualifier](../tools/check_crude_parcels.py),
  [fulfillment browser flow](../tests/browser/crude-parcel-fulfillment.mjs) and
  [merged migration 0485](../db/migrations/0485_crude_parcels_and_measurement.sql).
- [F1–F6 cost contract](crude-parcel-cost.md),
  [cost domain checks](../tests/OpenEtrm.MarketData.Checks/CrudeParcelCostChecks.cs),
  [cost API checks](../tests/OpenEtrm.Api.Checks/CrudeParcelCostApiChecks.cs),
  [cost suite & upgrade qualifier](../tools/check_crude_parcel_costs.py),
  [F6 live CP09–CP26 & assistant qualifier](../tools/check_crude_parcel_cost_f6.py),
  [F6 SQL/HTTP/concurrency suite](../tools/crude_parcel_cost_f6_qualification.py),
  [F6 populated 0491→HEAD upgrade checker](../tools/crude_parcel_cost_f6_upgrade.py),
  [F6 live assistant E2E checker](../tools/check_crude_parcel_cost_assistant.py),
  [shared UI acceptance & recording flow](../tests/browser/crude-parcel-costs-flow.mjs)
  and merged migrations `0492`, `0522`, `0532`, `0536` and `0537`.
- [Crude inventory domain checks](../tests/OpenEtrm.MarketData.Checks/CrudeInventorySalesChecks.cs)
  and [receipt cash checks](../tests/OpenEtrm.MarketData.Checks/CrudeReceiptCashChecks.cs).
- [Crude lifecycle API checks](../tests/OpenEtrm.Api.Checks/CrudeLifecycleChecks.cs),
  [native lifecycle checks](../tools/check_crude_lifecycle.py) and
  [inventory sales browser checks](../tests/browser/crude-inventory-sales.mjs).
- [Crude lifecycle store](../src/OpenEtrm.Api/CrudeLifecycleStore.cs),
  [receipt schema](../db/migrations/0154_crude_receipt_cash.sql) and
  [inventory-sales schema](../db/migrations/0157_crude_inventory_sales.sql).
- [Delivery workbench contract](delivery-workbench.md),
  [check registry](../tools/check_all.py) and
  [CI impact routing tests](../tests/test_ci_impact.py). Existing preview
  selectors include `--crude-lifecycle-check` and `--indexed-crude-check`, with
  the documented native browser options; `tools/check_all.py` runs both
  `tools/check_crude_parcel_costs.py` (including `--upgrade`) and
  `tools/check_crude_parcel_cost_f6.py` in the `physical` CI group while
  preserving existing `--crude-parcels` checks.

## Definition of completion

All CP01–CP26 and AC01–AC30 cases and declared exclusions are independently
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
