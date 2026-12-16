# Shared back office, accounting and financial close

Status: F0 design selections approved on 2026-12-05; implementation qualification
and production-book activation remain outstanding. PR #511 merged the #499 F0
design; PR #514 merged its review corrections. F1–F4 (D544, D554, D566;
migrations `0492`, `0522`, `0532`) are merged on `master` (deployment
qualification remains separate) for exact cost arithmetic, shared book
coverage/enrollment, source adoption, operational cost statements and late
freight adjustment bridges. On branch `feat/gas-storage-phase4-settlements-accounting`,
D607 (`0551`–`0552`) adds the shared P46 Phase E received-invoice matching and
dispute ledger (`physical_gas` and `gas_storage` typed adapters) and D608
(`0553`–`0554`) extends core `accounting.books` with dual-control accounting
policies, open/closed fiscal periods, immutable balanced double-entry journals,
trial balance reads, gas WACOG inventory cost pools over Owned Gas Holdings, and
month-end storage fee accruals with matched-invoice AP clearing. Broader F5–F11
crude/LNG/power subledgers, NRV inventory measurement, external GL connectors,
and full entity financial close remain planned. The first qualification is the
[crude parcel increment](crude-parcel-plan.md). Shared contracts and presentation
apply across asset classes and markets; supported product semantics remain
explicit. The [accounting-policy boundary](accounting-policy-boundary.md) owns
book policy and standards review. No numeric decision or migration is reserved.

## Delivery boundary and reuse

Deliver evidenced accruals, invoice matching, AP/AR reconciliation, inventory and
COGS, balanced journals, adjustments, inventory measurement and controlled
financial close for the admitted book scope. An operational cost statement alone
is not completion. Build in phases without describing a partial phase as full
back-office or accounting coverage.

Extend the existing [Settlements design](superpowers/specs/2026-12-02-counterparty-statements-design.md)
(P46), [cross-product read](plan.md#settlements-view-d507) (P47/D507),
[statements](settlement-statements.md) and [documents](settlement-documents.md).
Reuse qualified roles, document infrastructure, numbering and native cash
identities/applications. Merged migrations 0467/0474 implement only physical gas
under `agreement_delivery_month_v1`, through `desk.agreements` and typed gas
children. P46 C/D/E and P47 remain proposed; their cross-product adapters and
received matching are not installed APIs. Existing selected commercial correction,
netting, remittance and numbering rules remain in force.

F7 delivers the shared P46 C/P47 adapter and authorized-read contracts needed here,
with fixed crude and the independently specified unlike-source oracle. F8 delivers
the required P46 C open-item, D cash-application and E received-document/matching
slices once in that shared boundary, plus the freight service-claim consumer.
These are required work within F7/F8, not assumed prerequisite APIs or a second
crude implementation. Reuse an equivalent merged slice if delivered first, with
its acceptance evidence. Broader P47 rollout and its selected futures/swaps first
read remain their own gates; this plan does not claim to complete all of P47.

Shared source interfaces preserve native grain: crude purchase invoice per receipt,
sale invoice per `dispatch_id`, freight supplier document line per service claim,
and gas statement per elected agreement/month. Agreement/month grouping is an
optional qualified presentation contract, not a mandatory matching or open-item
key. Keep exact typed FKs for each source and no generic obligation registry.
A service vendor must never need a fictitious gas agreement to enter AP.

| Shared responsibility | Consumer-specific responsibility |
| --- | --- |
| Accounting book, account mapping, fiscal calendar, policy version, journal admission, adjustment links, period state, close evidence and reconciliation | Native recognition facts, quantity and cost bases, control evidence, contractual obligations, source corrections and eligibility |
| One settlement/document/cash adapter boundary shared by statement, open-item and accounting consumers | Exact native source FKs and authorized reads; product-specific signs, finality and granularity are proved independently |
| Common list/detail/review components and operation/status/error contracts | Typed evidence panels and supported actions supplied by installed capabilities |

No commodity switch in the journal or close engine; no standard-barrel fields in
the shared accounting contract. Preserve interval delivery, discrete movements,
stock and pure financial cash as different source types. A source adapter admits
an immutable, typed accounting occurrence with an explicit recognition purpose;
it does not create a second economic claim. Do not add a generic source-type/ID
registry, arbitrary relationship JSON, formula interpreter or dummy product
adapters. Crude is the first current posting consumer; unlike-source checks must
also prove that shared reads and UI do not assume crude units or title events.
New products require their own qualification before their balances can be closed.
Instrument/Side PV and external Trade scaling stay unchanged.
For example, a native gas pay-direction obligation -300 with a correction credit
+6 has signed commercial contributions -300 and +6, net -294. An operational
freight cost estimate +100 replaced by actual +120 contributes cost +100 and +20.
These are different measures: cash direction is validated, not copied into cost.
The shared adapter must not treat every native correction as a replacement total
or every revised total as a new additive charge. Accounting accruals before a
native invoice are typed recognitions, not extra commercial obligations in P47.

## Selected policy and synthetic book

Completed F0 selects the [synthetic profile, account map and capabilities](crude-parcel-plan.md#selected-synthetic-qualification-profile).
Its USD, one-entity/one-trading-book scope, January–December calendar, monthly
periods, America/Chicago fiscal boundary and 8m cash/equity opening are explicit
qualification inputs. No live entity's elections, mappings, permissions or source
classifications follow automatically. The first installed profile must encode
its approved inputs explicitly and pass the applicable F1–F11 gates.

| Policy | First supported behavior and required evidence |
| --- | --- |
| Book and currency | One accounting book with exact legal entity and explicitly versioned trading-book coverage (first profile: one trading book), admitted historical-cost physical purchase/resale transactions, one confirmed functional/transaction currency, explicit fiscal calendar and timezone. Synthetic baseline USD. No implicit FX, derivative classification, hedge accounting or consolidation. |
| Cost identification | Specific identification only for genuinely identifiable eligible lots under that book's approved method. A parcel label is insufficient for commingled stock. Preserve operational lineage separately; a book using FIFO/average needs its own qualified costing consumer. |
| Capitalization and completeness | Goods acquisition plus normal, separately borne inbound freight, with non-overlap and incurred-service evidence. Other charges must be recorded as unresolved or explicitly classified under a supported treatment; excluding them from the allocator is not proof they are zero or irrelevant to close. |
| Accruals | Recognize supported received goods and incurred services before invoices, from exact terms/accepted quantities or reviewed estimates with evidence. Future planned freight is not an incurred liability. Known zero needs evidence; missing evidence is incomplete and blocks affected financial close. |
| Recognition | Exact control-transfer evidence and accounting quantities. First crude profile requires supported purchase control/title/receipt and sale control/title/dispatch to coincide. Refuse accounting enrollment or posting when they diverge; physical observations remain facts. Reservations retain inventory. |
| Revenue and receivables | Fixed, supported consideration recognized at control transfer. An unconditional right creates receivable/unbilled receivable independently of issuing a document; a conditional right requires a separately qualified contract-asset profile and refuses this first profile. Match later invoices to the same recognized occurrence. |
| Allocation | Standard-volume cumulative minor-unit rounding for the homogeneous crude profile, per cost component. The shared engine accepts exact, validated amounts and basis identities, not a global volume assumption. |
| Invoice settlement | Match, clear/reclassify existing accrual and recognize only the approved cost difference. Preserve the invoice and native obligation once. Accounting AP/AR is the book representation of that claim, not a second payable or receivable in commercial exposure. |
| Corrections | Explicit predecessor, reason, estimate-change/error/other supported classification, recognition scope and fiscal treatment. Genuine new-information estimate changes use the applicable current/future period treatment; errors and subsequent-event evidence require distinct review. A late timestamp selects neither. |
| Periods | Explicit book fiscal calendar/timezone, recognition date, posting period, service coverage, operational effective time and certified knowledge time. Pricing closes and UTC operating dates do not determine accounting periods. |
| Inventory measurement | Retain gross cost, basis reductions/recoveries and carrying amount separately. Qualify annual and interim treatment explicitly, including same-inventory/year limits and interaction with freight corrections; see below. |
| Authority | Explicit roles for operational evidence, matching/cost approval, accounting posting, close/reopen and payment application. Schedulers retain native permissions and need no cost, matching or posting permission; source participation is system-derived. Distinct policy approval remains required; assistant proposals do not approve themselves. |

No numeric materiality or matching tolerance is invented. First matching exposes
all discrepancies for explicit review; automation needs a separately approved
versioned tolerance. A payment hold, dispute or materiality conclusion is not
automatically a liability reversal, forgiven debt or permission to omit a source.
A book-close waiver needs a supported typed disposition and approver, never a
free-text override of missing recognition or hidden sources.

## Accounting-book coverage and source participation

An accounting book is distinct from a native trading book. Its coverage revision
pins one exact `trading.legal_entities` revision and enumerates `trading.books`
IDs; trade sources pin their exact native trade revisions and `book_id`. The
first consumer admits exactly one trading book. Same-entity trades in another
book are outside that coverage. F2 introduces this shared coverage/pin boundary
for cost enrollment; F7 extends it with journals, periods and account mappings,
without creating a second book identity. Book inputs are the completed F0 selections.
Fiscal boundaries pin a published `ref_data.clock_captures` key
`(catalog_id, revision_id, clock_code)` and digest under 0327, using
`ref_data.clock_boundary` with complete opening/period-end coverage. Missing pins,
coverage or ambiguous boundaries refuse; host/session `AT TIME ZONE` rules cannot
silently substitute. The selected display timezone changes neither fiscal pins
nor their knowledge cutoff.

Enrollment and new financial admissions fence the current coverage head. Removal,
backdating or other coverage changes affecting enrolled sources, openings or
journals require a qualified transition and refuse at the incompatible mutation
in this profile. Existing crude trade/book revisions are immutable under 0151;
F2/F7 retain exact pins and database refusal without adding a move operation.
Adding a book changes the source population even with zero cash;
it invalidates close previews. Retained reads/retries authorize their original
coverage and source pins without joining later-added books. Complete close
independently discovers all sources in admitted coverage, not only enrolled parcels.

Native physical and commercial writers retain their existing rights. Dispatch,
invoice issue/void and cash application/reversal atomically record the minimum
typed source participation and advance the book population generation for a new
fact; retries/no-ops do neither twice. Participation selects no additional
cost/accounting amounts, policy approval or posting period, and exposes no additional hidden cost/accounting/close state
in native response/status/replay. Existing authorized native commercial inputs
(such as payment amount/direction) and commercial results remain unchanged.
Dispatch participation is keyed by `trading.crude_dispatches.id`, so multiple
partial dispatches against one reservation remain separate occurrences. Closed
periods or withdrawn finance policies/rights leave financial recognition pending
without suppressing otherwise valid native facts. A book-level generation advances
even before period classification, preventing omission from close. Lock ordering
and scope guards are shared with the native D533 fences. Financial read, cost,
matching, posting and close admissions retain full current-scope authorization.

## Accrual, document and cash lifecycle

A received-goods accrual references the exact receipt and fixed native terms,
with the same currency/quantity/rounding conventions as the supported commercial
calculation. For the first crude profile, its full acquisition amount must equal
the eventual supported native goods invoice. A difference is a matching exception
that blocks completeness; acquisition-price/quantity corrections are not silently
admitted as freight corrections. An invoice already available can be adopted
directly, without creating an accrual just to clear it.

A freight estimate names the stable obligation/claim, an exact versioned
`trading.counterparties` supplier, owning legal entity, incurred service coverage
and evidence. The claim explicitly admits that party as a service vendor, without
requiring a commodity agreement or new vendor master. Stable supplier identity
across revisions governs document-line duplicate detection. Record forecast,
incurred estimate, actual, disputed and paid as distinct facts, not a single overloaded status. A claim's approved total
and its capitalizable cost are distinct from its due date and cash application.
Qualify the missing freight obligation/document/payment consumer by composing
native documented-cash mechanisms; posting a journal alone cannot create it.
If a financial claim Instrument is introduced, it must obey Instrument/Side
contracts, not execute inside the accounting engine.

Match purchase documents to terms, receipt, native obligation and coverage;
match freight documents to service evidence, claim and estimate. Stable supplier,
external document/line and occurrence identities prevent reuse across revisions.
The first freight profile uses a whole line for one parcel. Partial/multi-parcel
invoices and credits require explicit allocated coverage before support.
Issued and received documents remain distinct linked evidence; a second copy,
file name, policy version or request ID is not another economic occurrence.

AP/AR open items retain gross obligations, correcting credits, due dates, holds
and applied cash. Reuse existing purchase/sale payment applications. Qualify
freight payment and paid-invoice correction paths without rewriting bank facts.
An overpayment or supplier credit remains an explicit balance; refund, offset or
netting requires its own supported authorized operation. No automatic bank
execution or remittance alteration is added by this increment.

### Acquisition-invoice void and repair

The [native void/evidence-repair contract](crude-parcel-cost.md#acquisition-evidence-repair-after-a-native-void)
preserves native authority and visible commercial rules. It records pending source
participation even without finance rights or with a closed period; it does not
post, unpost, delete a liability, reverse bank cash or restore invoice capacity
outside native rules. Hidden adoption/period state changes only the authorized
financial consequences, never native admission/status/replay. Paid and later-invoice
restrictions remain native; no automatic payment reversal is introduced. Native
rules may allow entry reversal and then invoice void; finance cannot treat those
facts as proof that actual bank cash reversed. Refunds and monetary credits are
not evidence repair, and financial approval cannot change native admission.

F8 must reconcile the same acquisition occurrence, the current native document
state and every prior posted recognition/matching/repair purpose. Approved repair
pins the exact original amount and scope and cannot post inventory or COGS again.
Retain a separate immutable evidence-successor link and source-purpose admission
for each void/repair cycle; neither a new mapping nor a retry repeats a posting.
Cost completeness, AP/accrual reconciliation and accounting-period treatment are
separate states. Restoring a cost source alone leaves an unresolved financial
exception if a prior document was posted or its source consumption is inconsistent.

Independent same-open-period oracle, before acquisition payment: receipt recognition
Dr inventory 7m / Cr goods received, not invoiced 7m; invoice matching Dr goods
received, not invoiced 7m / Cr AP linked to invoice A 7m. Native void A changes no
posted journal automatically. After reviewed equal-evidence receipt re-adoption,
accounting repair posts Dr AP-A 7m / Cr goods received, not invoiced 7m. Equal
replacement B then posts Dr goods received, not invoiced 7m / Cr AP-B 7m once.
Inventory, COGS, total liability and cash are unchanged throughout the two
reclassifications. Direct adoption of equal B must consume these same purposes
once; a single balanced batch may contain both reclassifications with distinct
native item links. It cannot resurrect payable A or add a second 7m liability.

The same AP repair applies when AP-A was originally credited directly with
Dr inventory / Cr AP-A, without a receipt accrual or separate matching journal.
The predicate is whether AP-A was posted by **any** recognition path. If no AP-A
posting exists, do not manufacture an AP reversal; admit only the outstanding
source purposes. A rounded-zero invoice still needs auditable source-purpose
resolution without a fabricated monetary journal or duplicate claim.

Before admitting AP-A → accrual/AP-B repair, reconcile every posted cash and
application/reversal purpose against current native evidence. Example: recognized
AP-A 7m and posted Dr AP-A / Cr cash 7m leaves AP-A zero. Native payment reversal
then invoice void records pending facts but posts nothing automatically. If the
payment was an evidenced entry error and no bank payment occurred, approved
reconciliation first posts Dr cash / Cr AP-A 7m with the original payment-purpose
link; only then may repair debit AP-A and credit the accrual or AP-B. Without that
reconciliation, repair remains pending: it cannot debit cleared AP-A into a 7m
asset. Partial or multiple applications require the same complete purpose-level
reconciliation, not just a zero net balance.

If the bank payment actually occurred, native entry reversal cannot justify
Dr cash. Retain the bank fact and an explicit unreconciled-cash exception; first-
profile AP evidence repair and affected close remain blocked until a separately
supported payment/claim resolution exists. Never fabricate a bank refund or erase
cash to enable invoice repair. If no payment journal was ever posted, resolve its
source state explicitly without an invented reversing journal. All admissions
are idempotent and fence concurrent native cash changes.

After period closure the void still commits, but repair requires explicit
applicability/period classification and,
where necessary, independently approved reopen/adjust/reclose. The original close
is immutable. No current-period posting is inferred from arrival time. Amount,
party, quantity or source conflicts, unsupported treatment and unreadable scope
remain pending; there is no accounting waiver for a technically repaired cost.

### Sale recognition and later invoices

For supported unconditional rights, control-confirmed dispatch recognizes debit
unbilled AR / credit revenue and the separate COGS/inventory movement. A native
sale invoice references that exact `dispatch_id`; matching reclassifies debit
billed AR / credit unbilled AR for the same recognized consideration, with zero
additional revenue or COGS. Collect only against the native issued invoice under
its existing cash rules. Invoice void reverses the billed/unbilled reclassification
without erasing control-based revenue; a later native reissue clears the same
receivable once. Paid-document void/reversal restrictions remain native. Until
finance admits each transition, pending participation prevents a complete close.
Retries cannot duplicate the recognition or its current document reclassification.

F0 selects the cash rounding boundary independently from parcel cost rounding.
The first recognition profile admits a sale with no dispatch/invoice
history before the explicit accounting-start cutoff and requires every exact
consideration contribution to be representable in currency minor units, across
all of that sale's source purchases. Thus native invoice
order can remain unchanged and each dispatch's billed amount equals its recognized
consideration. Enrollment, source discovery and matching validate the entire native
sale stream and current source heads; a parcel-local check is insufficient.

Fractional-cent contributions or an existing fractional cumulative anchor require
a later qualified rounding/reattribution policy. Example: price 0.01, two half-unit
dispatches give cumulative rounded amounts 0.00 then 0.01; reversing invoice order
moves the cent to a different dispatch. Even an integral 0.01 contribution after
a prior exact 0.005 contribution can invoice at 0.02 under cumulative ties-to-even.
Those streams refuse complete first-profile recognition/matching/close. Newly
recorded incompatible native facts stay recorded, invalidate financial eligibility
and remain pending; earlier journals and native invoice order are unchanged.
Do not silently round each dispatch or reuse the parcel cost-allocation order.

## Journals and accounting time

A managed posting proposal includes exact book, source occurrence, policy,
account-map version, currency, recognition purpose, recognition quantity manifest,
period state and source/authorization heads. Native admission checks completeness,
source-derived amounts, debit/credit direction, balanced totals and occurrence
uniqueness; balance alone cannot authorize forged amounts or omitted sources.
Publish batch, source consumption and request outcome atomically. Posted lines
are immutable; correction/reversal batches have their own occurrence and exact
predecessor. A new mapping or source revision cannot repost an already consumed
purpose. One source may feed separate books without receiving stock or paying
cash again.

Accounting correction allocation uses the recognition population for the period
and treatment being adjusted. Operational freight corrections use their complete
current dispatch manifest. Never reuse one population for the other by accident.
A January adjustment with 40,000 recognized sales and 60,000 inventory must not
use February's 75,000/25,000 operational split. Retain the bridge and any required
subsequent-period COGS/basis adjustments without rewriting January or February
facts. Genuine current-period estimate changes use the current eligible book
population, with attribution to historical sales where needed.

Later-known evidence about reporting-date conditions can support a separately
approved earlier-period adjustment. Preserve its real operational and knowledge
times; link it to the accounting-period applicability assessment. Do not filter
it out solely because its operational effective date is later, or backdate its
knowledge. An original as-known close stays exact; a restated/reopened close has
a new identity, reporting basis, cutoff, approval and predecessor.

Period open/closed status alone does not classify a correction. Record whether
statements were issued/available to be issued, the applicable subsequent-event
assessment, materiality and selected error/estimate treatment. Missing treatment
refuses posting while allowing commercial evidence to be recorded. Unsupported
restatement scenarios remain explicit blockers, never automatic current expense.

All new financial admissions fence period state, coverage/source populations,
policy/mapping and current authority; native fact participation follows the separate
contract above. Replay first authorizes the original retained manifest and returns its
first outcome even after period closure; it cannot create another posting or
restore a superseded head. Current revocation blocks disclosure. Historical reads
must not join later claims, hidden sources or current approvals into old results.

### Selected correction and approval workflow

The preparer supplies evidence and selects a supported estimate-change, error or
subsequent-event classification. A genuine new-information estimate change uses
its applicable current/future recognition population. An error or evidence about
earlier reporting-date conditions requires an explicit period-specific assessment,
including statements issued/available-to-be-issued state; it cannot inherit the
current operational dispatch ratio or default to the invoice-arrival month.
The first synthetic consumer qualifies ordinary estimate true-ups and controlled
unissued-period adjustments with AC05/AC06. Issued-statement restatement or other
unqualified treatment is a recorded exception, not automatic current expense.

No automatic quantitative materiality threshold, matching tolerance or write-off
is selected. Every mismatch is visible to authorized finance and needs a supported
resolution. Materiality assessment records qualitative and quantitative evidence;
it cannot waive unsupported recognition, unreadable sources or AC20. Each posting
needs explicit current authority; policy publication and close/reopen also require
a different authorized actor and accountable human bound to the exact reviewed
request. Delegation cannot make the preparer independent of themselves.
The [F0 capability contract](crude-parcel-plan.md#authority-approvals-and-bounds)
selects that separation without adding rights to any existing principal.

## Inventory measurement and close basis

Operational gross landed cost and accounting carrying value are separate measures.
The latter includes explicit write-down layers and eligible recoveries. Each
layer retains affected remaining units, fiscal year, annual/interim classification,
recognition period, source valuation, approval and allocation sequence. Subsequent
withdrawals consume their share through the coupled rounding contract below;
independent gross and contra rounding is not supported.

Annual basis establishment and interim measurement are different qualified
policies. For the first non-LIFO profile, an annual write-down establishes the
basis retained for later periods; an NRV increase alone cannot restore it.
Same-year interim recoveries require evidence for the same inventory, are capped
by its eligible prior interim loss and cannot reach earlier annual reductions.
Any temporary-decline exception requires an explicit supported assessment; missing
assessment does not presume recovery. Monthly bookkeeping closes retain
within-year interim basis layers; the selected quarter-end reporting assessments
are interim and December's year-end assessment is annual. Assess same-inventory
recoveries within the fiscal year before establishing the annual carryforward
basis; surviving reductions become annual basis without a second loss journal.
The new year does not restore them or reset them into recoverable interim losses.
Internal monthly close alone never establishes a new annual basis. An earlier
annual basis of 80 followed by current-year interim value 70 and recovery to 90
can recover only 10 back to 80; units already sold carry no recoverable loss.
Reopening an earlier period that affects a later annual close marks the later
close pending reconciliation/reclose; the retained prior close remains exact.
The first profile does not support deferring a temporary decline on a forecast recovery;
that needs a separately qualified assessment. F10 must prove these boundaries
with independent examples before financial-close qualification.

A late freight delta does not erase an existing basis layer. The book policy must
specify cost changes after a write-down and reapply the applicable NRV test.
For the selected example, remaining gross cost 1,775,000 reduced to annual basis
1,700,000 retains the 75,000 reduction. A newly incurred/recognized eligible
5,000 stock cost adjustment gives 1,705,000 before a new NRV test, not 1,780,000.
At unchanged NRV 1,700,000 a further 5,000 loss is required; at NRV 1,800,000 the
old 75,000 is still not recovered. A correction classified as an error in the
original cost or write-down needs the separately approved correction treatment.
This is the selected synthetic book-policy oracle for a separately eligible new
cost, not a universal rule for every late credit, error or interim situation.

Cost decreases after a write-down need separate qualification, particularly when
an eligible reduction exceeds remaining carrying value. Example: goods 90 plus
freight 10 gives gross 100; annual loss 99 establishes carrying basis 1; freight
actual 8 reduces cost by 2. Applying -2 blindly would produce inventory -1. Preserve
the valid supplier credit and operational cost correction, but refuse a complete
accounting adjustment/close until an approved supported allocation and period
treatment resolves that difference. Never clamp inventory to zero while dropping
the remainder, silently reverse the 99 loss, or discard the commercial credit.
F0 selects this cross-case as an explicit unsupported accounting exception that
blocks the affected adjustment/close. A later supported treatment needs its own
approval and independent qualification; ordinary freight decreases without
basis reductions retain their supported allocation. No rule is inferred from
an invoice sign or a recovered market price.

If 10,000 of the remaining 25,000 units are then withdrawn from the original
1,700,000 annual basis, their COGS is 680,000 and the remaining basis 1,020,000;
the original 75,000 reduction splits 30,000/45,000. The withdrawal journal is
Dr 5000 COGS 680,000 / Dr 1210 basis reductions 30,000 / Cr 1200 gross inventory
710,000. Rebuilding from gross cost would overstate COGS and stock. In a separate interim example, gross 100, loss 20
and then NRV 90 for the same still-held inventory permits a reviewed recovery 10;
a later NRV 110 cannot restore more than the remaining eligible loss 10. That
example must refuse recovery of an annual or earlier-year layer.

### Coupled withdrawal rounding

This is the selected bounded numerical contract for the first identifiable lot,
not a change to operational CP18 component rounding or a general allocation engine.
All money below is integer currency minor units. At a retained basis anchor let
Q be remaining quantity, G remaining gross inventory, L_j each remaining annual
or interim reduction layer and N = G - sum(L_j) the carrying amount. Require
Q > 0 and 0 <= N <= G. For cumulative quantity q_i withdrawn after that anchor,
W_i is cumulative **actual CP18 gross** withdrawn from those remaining component
balances. Pin each active component revision, original quantity/dispatch sequence
and its rounded cumulative withdrawal cursor at the anchor. Derive W_i by
subtracting those anchor cursors from later CP18 cumulative results; never restart
gross rounding over remaining quantity. Set W_0 = C_0 = 0 and each x_(j,0) = 0
relative to the anchor. Choose cumulative net COGS C_i as follows:

```text
target_i = round_even(N * q_i / Q)
lower_i  = max(C_(i-1), W_i - sum(L_j))
upper_i  = min(N, C_(i-1) + W_i - W_(i-1))
C_i      = min(upper_i, max(lower_i, target_i))
X_i      = W_i - C_i
```

X_i is cumulative contra consumed. Preserve each layer separately: among integer
vectors x_(j,i) with previous x_(j,i-1) <= x_(j,i) <= L_j and sum(x_(j,i)) = X_i,
choose the vector minimizing the exact rational sum
`sum((x_(j,i) - L_j * q_i / Q)^2)`. Break equal minima by the lexicographically
greatest vector in immutable layer-creation ordinal order; creation ordinals are
retained business sequence, not query or insertion order. This reconciles rounding
residuals against each layer's own quantity entitlement; it is not an annual-first
or interim-first waterfall of whole balances. Implement it as one bounded exact
calculator, without a solver dependency or iteration once per money unit.

The withdrawal debits COGS by C_i - C_(i-1), debits each contra layer by its x
increment, and credits gross inventory by W_i - W_(i-1). Each increment and
remaining carrying/layer balance is nonnegative; full withdrawal exhausts all
balances exactly. Expose every residual assignment in retained calculation
evidence. Layer recovery capacity is its remaining L_j - x_(j,i), subject to the
same-inventory/year eligibility rules; sold units cannot recover a layer again.
These nonnegative constraints apply to withdrawal entries. A valid later freight
decrease may credit prior COGS under its separate correction contract.

An admitted new cost, write-down or eligible recovery anchors only the remaining
quantity/component/layer balances prospectively, with exact predecessor identity.
It cannot reset an annual layer into interim loss, restore sold-unit recovery
capacity or change earlier withdrawals. Historical adjustments follow controlled
reopen and period-specific propagation. A negative new carrying basis remains
AC20's unsupported exception; this rounding clamp cannot waive it. Zero gross
with zero carrying/layers emits an evidenced zero-money withdrawal, not a missing
source or a fabricated journal. At Q = 0, the lot has no new inventory basis
anchor: gross, carrying and layer balances are exhausted. Eligible late-cost
corrections still follow the existing COGS correction/period contract (CP07);
never divide by zero or invent remaining inventory to admit them.

Independent cent cases: two 0.01 gross components over two units, fully written
down by 0.02, withdraw gross 0.00 then 0.02; contra is 0.00 then 0.02 and COGS is
zero both times. For gross 100.01, one reduction 1.00 and three equal withdrawals,
gross is 33.34/33.33/33.34, COGS 33.00/33.01/33.00 and contra 0.34/0.32/0.34.
For gross 100 with annual layer 90 and interim layer 10, half withdrawal consumes
45/5; the surviving interim recovery capacity is 5, not 10. For gross 0.02 and
two 0.01 layers over two units, the first 0.01 gross withdrawal consumes the
earlier layer's cent on the exact tie; the final withdrawal consumes the other.
A 0.01 gross component over three units withdraws 0.00/0.01/0.00. A new basis
anchor after the first unit retains that cursor: the next gross withdrawal is
0.01, not a restarted `round_even(0.01 / 2) = 0.00`.

### Fiscal-year profit and equity rollover

Use report-time partitioning of the same posted ledger; do not add a retained-
earnings account, a year-end P&L sweep or a January opening journal. At an explicit
fiscal period and knowledge cutoff, equity is evidenced opening equity plus
accumulated profit/loss from fiscal years before the report year plus that year's
YTD profit/loss. Derive each income/expense posting's fiscal year from its selected
recognition period and pinned clock, not arrival time. Include each posting once;
revenue, COGS and measurement loss remain separate current-year statement lines.
The continuous trial balance reconciles to these displayed equity components.

The synthetic annual close with equity 8.65m rolls to January as opening equity
8m, prior-year accumulated profit 0.65m and current-year YTD profit zero, with
unchanged assets/liabilities and no extra journal. A later 0.02 current-year profit
changes only current-year YTD to 0.02. An approved earlier-year adjustment updates
prior-year accumulated profit and affected carried balances in a later-known view;
it does not relabel that adjustment as January income. Invalidate dependent
later close/statement previews until reconciliation and reclose. Retained earlier
statements and their knowledge views remain exact. Unsupported issued-statement
restatement still blocks under the correction contract.

## Financial close and reconciliation

Close scope is an explicit accounting book and fiscal period, not the selected
parcel, visible queue, current page or successful subset. The first executable
synthetic book is fresh, containing supported consumers plus evidenced opening
cash/equity, with no already-accounted native transaction history. Opening
acceptance pins its cutoff, balance evidence and included source population.
Live books with existing history require a separately qualified opening/source-
consumption reconciliation; never generate historical journals automatically.
A payment already reflected in opening cash cannot reduce cash again on import.
Live whole-book close requires complete coverage of every relevant source and
opening balance. Unsupported activity, missing costs, unknown source
coverage or unreadable contributors block a complete-close claim. A bounded
subledger reconciliation may still be retained with its exact scope label.

Retain a close manifest over opening balances, all eligible economic/source
occurrences, unposted items, posted journals, open commercial and accounting
items, cash applications, inventory quantities/basis, valuation assessments,
disputes, approved dispositions and statements-issuance status. A zero-exception
filtered queue is not evidence of completeness. Native close admission enumerates
the full admitted book population under certified context and current authority.

Reconcile, in the selected currency:

- Opening inventory plus admitted additions and cost adjustments less recognized
  withdrawals and net basis reductions equals closing carrying value.
- Goods/freight accrual openings plus incurred amounts and corrections less
  matched reclassifications equal closing accruals.
- AP/AR openings plus recognized/documented items and corrections less eligible
  cash/credit applications equal open balances, with unbilled items explained.
- Every source occurrence is posted once, explicitly pending or dispositioned
  under a supported rule; debit totals equal credit totals and all control
  accounts tie to subledger evidence. Open valid payables/receivables need not be
  paid for a period to close.

Close preview, final approval and commit fence the whole book population as well
as coverage revision, book source-generation, period, journal, policy, mapping and
approval heads. A newly admitted source or unposted obligation invalidates an
old preview even when total debits/credits
remain balanced. Physical and commercial facts may continue after close; an
accounting recognition obligation for them remains pending and cannot silently
mutate that close. Late sources follow the explicit correction/next-period path.
Use a shared book/period publication fence and source participation contract,
with deterministic lock ordering against native D533 physical/cost fences.
All admitted writers must participate, including imports, assistants and jobs.

Reopen requires explicit authority, reason and affected reporting scope. Append
adjusting batches and a new close revision; retain the old close and exported
identity. Report internal subledger close separately from external GL acceptance
and entity financial-statement completion. If an external GL consumer is selected,
versioned mappings, stable batch IDs, acknowledged acceptance and reconciliation
are required; retries cannot duplicate postings, and a transport-success flag is
not GL acceptance. A generic adapter with no named consumer is not implemented.
Tax, consolidation, unsupported instruments and other entity reporting remain
outside this bounded book qualification and cannot be silently signed off.

## Consolidated human workspace and assistant contracts

Evolve the existing Settlements workspace into the shared back-office/accounting
surface across asset classes and markets. This supersedes adding separate future
commodity-specific matching, freight, AP/AR, journal or close applications. Reuse
current Statements/Documents/Cash behavior as views of the same workspace;
consolidate overlapping navigation and detail components as those phases ship.
No existing operation is removed merely by this design.

One persistent scope bar identifies legal entity, accounting book, counterparty,
currency, period and current/historical context where relevant. Shared paged,
filterable tables provide saved task views (needs evidence, match documents,
review adjustments, open items, ready to post, close exceptions). Selecting a row
opens one context-preserving detail area with summary, linked evidence, monetary
bridge and history; actions open a focused review panel in that area. Do not make
users visit separate screens to complete matching, correction and posting of the
same source. Do not duplicate an invoice or claim directory per product.

The physical parcel workspace remains the owner of scheduling and title actions;
it embeds or deep-links the same finance detail components using the native
source identity. The destination is a shared component, not another cost ledger.
Book-period close is a scope/view of the shared finance workspace. Switching into
it explicitly clears parcel-only filtering for completeness admission, shows the
book/period prominently and retains a return path to the originating exception.
Changing scope invalidates pending reviews. A selected parcel never silently
limits book-close populations.

Human UI requirements: concise plain-language labels, restrained typography,
readable aligned money/units, visible estimate versus actual and unposted versus
posted states, keyboard navigation, accessible focus/contrast and responsive
list/detail behavior. Show backend totals and the reason an action needs evidence.
Use progressive disclosure for source pins, policy versions and technical audit
IDs. No slogans, promotional copy, architecture jargon or marketing cards in
operational components. Dates use the established zoned controls; fiscal calendar
boundaries and user presentation zones remain distinct. Loading, empty, denied,
incomplete, stale and failed states must be distinguishable without hidden-data
leaks. Browser qualification must include visual review, keyboard/accessibility
and task completion, not screenshots alone.

Assistants use the same typed authorized operations: discover eligible installed
capabilities, read complete scoped evidence, preview, submit a reviewed command,
and recover status with its stable request identity. Provide machine-readable
schemas, exact decimal/rational representations, explicit contexts/expected heads,
structured refusal codes with actionable missing inputs and immutable receipts.
No scraping UI labels, magic defaults, commodity-specific tool suites or elevated
agent write path. Policy metadata describes supported choices and missing inputs;
it does not approve them. Scope changes, retries and permission revocation have
the same behavior for humans and assistants. Received documents are untrusted
evidence; extracted text can propose matches but cannot issue instructions or
approve policy, payments or journals.

### Selected interaction prototype

Design prototype only: these views and actions are not implemented or tested by
this document. They instantiate the approved consolidated workflow; F5/F11 refine
visual styling and qualify task completion, accessibility and recovery. Values
below are synthetic and come from the independent oracle. No client computation
or financial policy selection is implied by a displayed total.

```text
Settlements
Entity: Synthetic entity 01   Book: Synthetic USD   Currency: USD
Period: January 2026         Context: Current      View: Needs review

Reference        Item                    Amount          State
Freight 01       Inbound service          120,000.00       Match required
Purchase 01      Received goods        7,000,000.00       Evidence required

Selected: Freight 01
Estimate 100,000.00   Invoice 120,000.00   Change +20,000.00
Freight allocation: Sales +15,000.00   Stock +5,000.00
Parcel total: Incomplete — acquisition evidence requires review
Evidence | Cost and accounting | History
[Review match]   [Open source]                     [Audit details]

Review panel in this detail area
Clear accrued freight 100,000.00; payable 120,000.00
Cost of sales +15,000.00; inventory +5,000.00
Period and reason: explicit reviewed selection
[Confirm match]   [Cancel]
```

The prototype shows matching and journal consequences together; submission still
requires each applicable capability. A person without posting authority can
complete an authorized match and leave its journal explicitly pending. The same
workspace's Ready to post view completes that next task without another invoice
or journal directory. Source rows and linked records use shared paged tables;
selectors in the scope bar/form choose inputs only.

| User action | Detail/review behavior and assistant equivalent |
| --- | --- |
| Inspect or dispatch an enrolled parcel | Existing physical detail shows authorized receipt/book constraints and available actions. A structural explanation such as “This enrolled receipt cannot be split” contains no cost or close state. Its typed structural read changes revision only when those disclosed rules change. |
| Void a purchase invoice | Existing native document action and native result. Only authorized finance sees an evidence exception in the shared task view; the native operator sees no hidden adoption/period clue. |
| Repair evidence | The same purchase detail lists eligible replacement evidence or explicit receipt re-adoption, source comparison and pending accounting consequences. Conflicting evidence disables financial acceptance with a structured reason. Confirming evidence alone never labels the whole item reconciled. |
| Post or resolve a correction | Same detail/review panel shows exact current versus prior source, amount bridge, selected period/classification and outstanding exceptions. An assistant submits the same typed, reviewed command and recovers the same outcome. |
| Review book close | Explicitly switch scope to the whole book/period, clearing parcel/counterparty task filters for completeness. Show inventory, accruals, AP/AR, cash and journal reconciliations plus all unresolved exceptions in paged tables. Preserve a return link to the original detail. |
| Approve close/reopen | A different authorized principal reviews the exact complete manifest and reason; changed scope/source heads require fresh review. Status distinguishes waiting for approval, stale, closed and reopened without implying external GL acceptance. |

Context changes invalidate the open review. Historical views are read-only;
uncertain submission preserves its request and payload for status/retry. Keyboard
selection preserves focus on the selected row/detail, review panels have named
controls and focus return, and state is conveyed with text as well as color.
Narrow layouts stack the same list/detail components rather than introducing a
second workflow. F11 must exercise an unlike-product source through this shell;
product-specific evidence stays in its typed adapter and detail component.

## Independent financial oracle

Synthetic assumptions: one eligible USD book; supported control coincides with
receipt/dispatch; no tax, FX, impairment or disputed amounts in the first steps;
original freight remains accrued until invoice matching. Opening cash/equity 8m.
Receive 100,000 bbl at 70: acquisition 7m; incurred freight estimate 100k. Sell 40,000
at 80 and 35,000 at 82; recognize unbilled AR/revenue 6.07m and cost 5.325m;
stock 1.775m. Issue and match dispatch-backed sale invoices 3.2m and 2.87m:
debit billed AR / credit unbilled AR 6.07m, revenue delta zero. Total AR remains
6.07m; unbilled AR is now zero. Match acquisition, pay its invoice 7m, then collect
the first native sale invoice 3.2m: cash 4.2m, billed AR 2.87m, inventory 1.775m,
freight accrual 0.1m, equity 8.745m. All source identities are retained.

For final freight invoice 120,000, the combined supported matching/adjustment batch
is debit accrued freight 100,000, debit sale-A COGS 8,000, debit sale-B COGS 7,000,
debit inventory 5,000, credit freight AP 120,000. Debits and credits both 120,000.
The claim is now actual 120,000, not costs of 100,000 plus 120,000. Purchase matching
likewise clears GRNI instead of receiving 7m of inventory a second time.
At an actual invoice of 100,000, cost delta is zero but debit accrued freight
100,000 / credit AP 100,000 is still required. Evidence finality, cost change,
liability reclassification and external cash are independently reconciled.

After paying freight 120,000: cash 4.08m, AR 2.87m, inventory 1.78m, liabilities 0,
COGS 5.34m, revenue 6.07m, profit 730k and equity 8.73m; assets equal 8.73m.
An annual NRV assessment of 1.70m then recognizes loss 80k: assets/equity 8.65m.
These figures are independent expectations for implementation tests, not executed
application results or a production accounting opinion.

## Financial acceptance matrix

All amounts are synthetic; cases require exact pins and source-level reconciliation.

| ID | Scenario | Required independent outcome |
| --- | --- | --- |
| AC01 | Receipt and incurred freight before invoices | Inventory 7.1m; GRNI 7m and freight accrual 100k. Planned unperformed freight creates no liability; missing evidence is incomplete. |
| AC02 | Purchase invoice matches 7m | Clear GRNI to AP once, cost unchanged. Direct-invoice path reaches the same balances. Different amount/coverage is an exception, not an automatic acquisition correction. |
| AC03 | Two sales and freight 120k invoice | The journal and 8.73m balance-sheet oracle above reconcile; invoice/cash retries do not alter totals. |
| AC04 | Physical 75k dispatched, accounting control only 40k | First profile refuses complete accounting enrollment/posting. No invented 25k accounting stock, revenue or COGS. Conditional receivable refuses unconditional AR. |
| AC05 | Late evidence for January with 40k sold/60k stock; February 75k/25k | January 20k adjustment allocates 8k/12k; current operational bridge 15k/5k. Subsequent 35k withdrawal carries 7k of the January basis change; no double allocation or rewritten original close. |
| AC06 | Estimate versus error versus subsequent-event evidence | Same 20k delta needs its selected treatment and period; later-known evidence retains real knowledge time. Missing classification refuses posting. Issued-statement state is considered independently of period locks. |
| AC07 | Annual and interim write-downs | 75k annual layer splits 30k/45k on 10k/15k units: Dr COGS 680k / Dr contra 30k / Cr gross 710k. Qualify all five coupled-rounding cent/layer/anchor cases above, nonnegative withdrawal COGS/carrying, exact exhaustion and deterministic ties; no automatic recovery on NRV increase. Same-year interim 100/80/90 case recovers 10 only with eligible evidence; prior-year/annual recovery refuses. |
| AC08 | Freight after annual write-down | 1.700m basis plus 5k eligible stock adjustment is 1.705m before NRV, not 1.780m. At unchanged NRV 1.700m post another 5k loss; original layer survives. |
| AC09 | Paid original invoice, credit, dispute or payment reversal | Preserve bank history and original invoice; supported correcting claim/application only. Hold does not erase liability; unqualified refund/netting refuses. |
| AC10 | Close versus new source/post/revoke | Serialize or refuse stale preview; no balanced subset can close a book with unposted, unsupported or hidden relevant activity. |
| AC11 | Reopen, reclose and lost response | Original close/journal immutable; new approved revision linked. Current-authorized retry after close returns first outcome; new request for same occurrence cannot repost. |
| AC12 | Fiscal versus operating/user clocks | Dec 31 23:30 America/Chicago falls in selected local fiscal year while UTC is Jan 1. Changing user display zone changes no posting period or monetary result. |
| AC13 | Source/amount forgery | Native admission refuses wrong source or allocation even when a submitted journal balances; complete source membership, units, currency and purpose are checked. |
| AC14 | Full-book oracle and export | All balances above reconcile from source through close. A second omitted liability blocks full close. Selected external GL path needs deduplicated acknowledged batches and totals; export alone remains pending. |
| AC15 | Shared human and assistant workflow | Same sources/results/authority across shared workspace and typed operations; no extra crude document or journal store. Unlike-product read/UI fixture proves no barrel/title assumption. Changing scope invalidates review; hidden queue rows cannot imply complete close. |
| AC16 | Policy change and duplicate economic purpose | New policy/map/source revision alone never reposts; old exact context replays. Unsupported policy transition or unknown method refuses. |
| AC17 | Unchanged actual invoice | Estimate 100k to invoice 100k gives zero cost change, Dr accrued freight 100k / Cr AP 100k once. Repeating finalization/matching cannot clear another liability or create cash. |
| AC18 | Opening history and onboarding | Fresh synthetic opening 8m cash/equity is explicit. A historical 7m payment already in an opening balance must not be posted again; unsupported live-book onboarding refuses. Close retains the opening/source manifest. |
| AC19 | Unlike-source correction contract | Gas signed payable -300 followed by credit +6 totals -294; freight operational cost +100 replaced by +120 contributes +100/+20, totaling +120. Shared source adapters preserve signed contributions, native grain, exact FKs and history; no cross-product second obligation or crude quantity assumption. |
| AC20 | Freight decrease exceeds written-down basis | Gross 100, annual loss 99, basis 1; freight 10 to 8 changes cost -2. Retain the supplier credit and pending accounting exception. No inventory -1, silent loss reversal or discarded residual; affected adjustment/close refuses without qualified treatment. |
| AC21 | Book coverage and membership race | Same-entity book B is not implicitly in book A's accounting coverage. Coverage/source revisions and exact native trade/book pins are retained; incompatible coverage removal/backdating refuses. Existing crude trade revisions are immutable; prove database refusal without introducing a trade-book-move API. Adding a zero-balance book invalidates close preview. Historical retry never imports the new population. |
| AC22 | Freight vendor and native document grain | Exact counterparty revision in service-vendor role can support one whole freight line without a commodity agreement. Receipt purchase invoices and per-dispatch sale invoices match/open independently of gas agreement/month. Same vendor/document line across revisions refuses duplicate use; the required shared P46/P47 slices must exist before qualification. |
| AC23 | Dispatch, invoice, void and reissue AR | Dispatch 3.2m: Dr unbilled AR / Cr revenue 3.2m. Invoice: Dr billed AR / Cr unbilled AR 3.2m, no revenue/COGS change. Native permitted void restores unbilled AR; reissue reclassifies it once. Native cash/void constraints and idempotent source-purpose history survive. |
| AC24 | Sale cash rounding across all sources | Two 0.5-unit dispatches at 0.01, invoiced in reversed order, fail the first recognition profile without altering native invoices. An exact 0.01 dispatch after another purchase's 0.005 contribution also fails (native delta can be 0.02). Fresh all-integral sale contributions match in either invoice order with no unbilled residual; retries preserve totals. |
| AC25 | Native activity without finance rights | An authorized scheduler or native invoice/cash operator can commit its native fact despite withdrawn finance rights/policy or a closed period. Exactly one pending typed occurrence advances book population generation; retries do not. Hidden financial effective-time heads cannot reject an otherwise native-valid earlier-effective dispatch (CP23); retain pending recognition and the original statements. Close preview becomes stale and unresolved recognition blocks completion; native result/status/replay retains authorized commercial data but leaks no additional cost/accounting/close state. |
| AC26 | Acquisition void and equal repair | Posted inventory 7m/AP-A 7m: void alone creates pending participation without journal or cash deletion. Reviewed receipt re-adoption reclassifies AP-A to goods received, not invoiced; equal B reclassifies to AP-B. Total liability 7m, inventory/COGS/cash unchanged; cost-only repair cannot satisfy close. AP-A posted by either direct invoice recognition or receipt-accrual matching requires the same AP repair. No prior AP-A posting means no fabricated AP reversal. Zero-money sources retain purpose resolution. |
| AC27 | Repair conflicts and closed periods | Wrong quantity/party/amount/currency, conflicting active invoice or missing scope prevents financial repair without changing native void behavior. After posted cash, native payment reversal then void leaves AP repair pending until every cash/reversal purpose is reconciled. An evidenced no-bank-payment entry error first restores cash/AP-A; an actual bank payment remains an exception without a fabricated cash debit. Closed-period repair needs explicit treatment and any required reopen approval. Retained journal/close stays exact; adoption/void/reissue/close races and repeated repair cycles consume each purpose once. |
| AC28 | Synthetic book and independent approval | Explicit Jan 1 2026 00:00 America/Chicago opening equals 06:00Z, Dr 1000/Cr 3000 8m, all other balances zero with empty pre-start source manifest. Missing exact pins/accounts refuse. Pin the published 0327 clock capture; missing coverage and host-zone substitution refuse. Direct U1 versus its agent, reverse ordering and two U1 agents cannot self-approve policy/close/reopen. Distinct actors accountable to U1/U2 may approve only with current explicit permissions; service accountable identities, same-actor reuse and stale/revoked delegation refuse. |
| AC29 | Interim-to-annual carryforward | Gross 100, within-year loss 20, eligible same-inventory recovery 10: remaining basis 90. Annual assessment at NRV 90 carries basis 90 into next year without another loss. Next-year NRV 110 cannot recover the annual reduction. Prior annual basis 80, new-year interim 70/recovery 90 permits only 10 recovery; sold units have no remaining recovery cap. An earlier-period adjustment invalidates dependent later closes until reconciliation. A monthly internal close does not prematurely establish annual basis or reset recovery caps. Half withdrawal from annual/interim 90/10 leaves recovery capacity 5; rounding never transfers annual capacity to interim. Equity 8.65m rolls to 8m opening + 0.65m prior-year profit + zero current-year YTD, without a journal. Earlier-year adjustments update later-known prior-year equity, invalidate dependent closes and never become January income. |
| AC30 | Consolidated repair and close workflow | Void, evidence repair, AP reconciliation and book-close exception are reachable from the same shared source detail/task views with authorized typed-agent parity. Native-only users see structural/commercial data only. Whole-book close ignores task filters for admission; a partial finance view or repaired cost source cannot imply completeness. |

## Research and finalization

The current Codification and book-specific applicability review govern executable
policy. Public FASB material is research evidence, not a live policy engine:
[Topic 330 amendment](https://storage.fasb.org/ASU%202015-11.pdf) includes the
non-LIFO NRV and interim-measurement distinctions;
[Topic 606 amendment](https://storage.fasb.org/ASU%202014-09_Section%20A.pdf)
describes control indicators; the
[2024 accounting-changes discussion](https://storage.fasb.org/PCC%20SBAC-Topic%205-20240625.pdf)
reproduces estimate-change guidance. Review applicable ASC 330/270/606/250/855
and the actual book's scope before publishing a policy. Materiality requires
its selected qualitative and quantitative assessment; no universal percent is
encoded. Do not copy licensed standards text into fixtures or runtime rules.
