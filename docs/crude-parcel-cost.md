# Crude parcel landed costs and late freight corrections

Status: F0 design selections approved on 2026-12-05, extending merged D533 through
shared back office and accounting close. **F1 (managed parcel-cost numerical oracle)
and F2 (migration `0492`, shared accounting-book coverage, four-eyes policy publication,
cost enrollment, native structural constraints and dispatch/void participation) are
implemented and locally qualified on branch `crude-parcel-cost-f1-f2` (pending review
and merge; not deployed).** F3–F11 (cost adoption/statements, freight revision
persistence, shared UI and accounting close), live-book activation and production
qualification remain unimplemented. The
[implementation plan](crude-parcel-plan.md) records the selected synthetic profile
and executable qualification gates. PR #511 merged the F0 design from #499, and
PR #514 merged its five review corrections. PR #492 integrated the earlier #493 draft.

The requested next increment adds landed costs and late freight corrections to
one existing crude parcel, allocating costs between dispatched sales and remaining
owned stock. PR #490 merged D533's parcel identity, measurement, allocations and
native fulfillment as migration 0485; PR #485 is closed as superseded. Reuse
[that implemented contract](crude-parcels-and-measurement.md) and its native
receipt/title/reservation/dispatch/invoice relationships. Do not introduce another
parcel master, quantity pool or physical ledger. Broader
[parcel/cargo requirements](parcel-cargo-accounting.md) remain intended scope.

## Selected first profile

The [decision record](decisions.md) and completed F0 select this bounded consumer
and shared cross-asset delivery. These are explicit first-build contracts, not
live application defaults. Runtime operations require an exact published profile
and accounting book policy; implementation qualification is still outstanding.

| Choice | Selected first supported behavior |
| --- | --- |
| Purchase and receipt | One fixed-price purchase under the existing receipt/cash contract; one fully received, title-confirmed owned lot; physical receipt with consideration paid (direction -1), positive unit price, unit quote multiplier and no optional handling membership. Partial receipts and indexed acquisition costing need separate acceptance gates. |
| Cost enrollment | One existing D533 parcel with one whole fulfilled supply receipt in owned-inventory disposition, enrolled before its first dispatch. One exact legal entity and accounting-book coverage revision admitting one trading book, grade, native receipt point and exact 60°F standard-barrel specification. Pin the existing parcel, fulfillment and receipt; create only the cost scope. Parent/child split parcels, multiple supply receipts and `onward_delivery` receipts are outside this first cost profile; onward delivery creates no owned lot. |
| Sales | Explicit allocations to compatible fixed-price sales in the same explicitly admitted trading book; new cost-scope guards supplement existing native capacity checks. Reservations retain title; confirmed dispatch removes owned quantity. No automatic sale or lot selection. |
| Cost scope | One goods-only acquisition component sourced from exact receipt/terms before invoice or the matching native invoice, plus a pinned set of separately borne, incurred inbound freight claim lines. Require evidence that freight is not already included in the acquisition amount or another cost component. Multiple freight lines are allowed; other charges and ambiguous/all-in coverage refuse. |
| Cost method | Specific receipt/parcel identification; allocate each admitted cost component by certified standard volume to dispatched quantities and remaining owned stock. No weighted-average pool across parcels, FIFO, LIFO or value/mass allocation. |
| Currency and arithmetic | One explicitly selected exact currency version, initially the USD synthetic consumer; currency-minor-unit cumulative rounding, ties to even, with rational intermediate arithmetic. No FX or browser arithmetic. |
| Freight lifecycle | Explicit estimated or actual nonnegative total per stable freight claim line; an actual or corrected amount replaces that line's earlier total. A decrease can create negative cost adjustments. Evidence and classification are mandatory. |
| Correction timing | Forward-effective operational cost adjustments on an explicitly selected UTC operating business date; service coverage stays separate. Earlier cost statements remain immutable. Backdated cost-effectiveness, fiscal-period posting and restatement require further policies. |
| Reporting | A retained parcel cost statement with exact input manifest and source heads; allocations, dispatched cost, remaining stock cost and adjustment bridge. This is neither a pricing close nor an accounting-period close. |
| Accounting and cash | This allocator produces operational costs; the same increment qualifies the [shared accounting consumer](accounting-close.md) for accrued liabilities, invoice matching, AP/AR, COGS, journals and close. Explicit book policy controls recognition. Costs alone create no payment, duplicate commercial claim or automatic posting. |

The full-receipt restriction makes the acquisition invoice's coverage exactly the
parcel's quantity. Existing partial-receipt and indexed-cash consumers keep their
contracts; this new cost profile must refuse enrollment outside its own scope.
An existing parcel can be enrolled before the acquisition invoice is available.
Its cost assessment becomes complete only after an eligible acquisition source
is adopted: evidenced full receipt/native fixed terms or the exact invoice.
Missing both remains incomplete. A forecast alone is not an incurred cost.
Enrollment does not create or actualize a physical parcel.

Explicitly declare the freight coverage: selected claim lines or an evidenced
no-freight election. Absence of a freight record is not a zero-cost conclusion.
Reports must say that their landed-cost scope is acquisition plus selected
freight, and distinguish estimates from actuals. They must not imply that all
port, tax, storage, financing or other costs have been captured.
The initial adoption pins that claim set or the no-freight election. Later
amount/status revisions may replace selected claims; adding/removing claims or
switching from no-freight requires a separately qualified coverage-change
operation. An explicitly evidenced zero estimate for a selected claim is not
the same as omitting that claim.

Pin the cost policy to the enrolled parcel. A later published policy does not
re-cost it automatically. Policy changes, owning-book moves and source-scope
changes require a qualified transition; the first profile refuses those changes
when they would invalidate its retained scope. Policy withdrawal blocks new
financial admissions without rewriting old statements or restoring past authority.
Native physical facts retain their own authority and append pending financial participation as specified below.

## Ownership and reuse

D533 already supplies the parcel operating identity. Its new cost scope is not a
financial Instrument, a replacement Trade or a second quantity-bearing binding.

| Responsibility | Authoritative source or proposed addition |
| --- | --- |
| Economic terms and PV | Existing physical/consideration Sides, signed Instrument memberships and external Trade quantity. Cost records never change their prices, schedules, dependencies or inherited PV contracts. |
| Receipt and inward title | Existing accepted receipt and owned-inventory disposition. Retain exact source revision and stable receipt lineage. Cost enrollment does not receive the crude again. |
| Sale reservation and outward title | Existing inventory allocation, sale-capacity admission and dispatch facts. Link them; do not copy them into another writable physical ledger. |
| Parcel and fulfillment | Existing `trading.crude_parcels`, allocation plans/lines and `trading.crude_parcel_fulfillments`. Cost enrollment references their exact source relationships and the stable native receipt lineage. One active cost scope per parcel and per receipt lineage prevents duplicate costing across source revisions or repeated enrollment. |
| Acquisition cost | One stable receipt acquisition occurrence. Exact accepted receipt/fixed terms support an uninvoiced amount; the matching native invoice later confirms the same cost. Retain coverage, currency, sign, source amount and numerical policy. Payment state is separate. |
| Freight claim line | Proposed stable business identity, exact versioned `trading.counterparties` supplier reference, parcel, service coverage, evidence, estimate/actual status and immutable total-amount revisions. It records a cost claim, not a separately priced freight instrument or payable. |
| Cost policy and determinations | Proposed published profile/version, exact source membership, immutable dispatched-cost assignments and linked corrections. No mutable per-unit cost cached on the receipt. |
| Retained cost statement | Proposed immutable input/result receipt over an explicit operating context, policy, complete source manifest and engine/numerical version. |

Use [CrudeInventoryCash](../src/OpenEtrm.MarketData/Crude/CrudeInventoryCash.cs),
[CrudeReceiptCash](../src/OpenEtrm.MarketData/Crude/CrudeReceiptCash.cs) and
[CrudeCashLedger](../src/OpenEtrm.MarketData/Crude/CrudeCashLedger.cs) where their
complete semantics agree. The invoice allocator is evidence for cumulative
rounding, not automatically the parcel-cost algorithm. Keep the D533
measurement attestation boundary intact; cost enrollment does not bypass it or
make a custody measurement a second accepted receipt.

Keep the new cost rules in the owning managed crude domain. Reuse
[ExactMoney](../src/OpenEtrm.MarketData/ExactMoney.cs) and the shared exact-number
and rounding primitives. Only proven domain-neutral mechanisms belong in
OpenEtrm.Shared. No financial-library dependency or general formula language is
needed for this consumer.

This increment consumes existing owned-receipt allocations, not a new shared
facility measurement. Do not mirror them into the facility ledger merely to
attach a parcel name. A later independent facility flow spanning trades must
qualify a consumer of the existing
[facility quantity ledger](facility-quantity-ledger.md), preserving its exact
source/target and immutable receipt contracts. Follow the
[physical extension guide](physical-lifecycle-extension-guide.md) and
[delivery workbench](delivery-workbench.md).

## Enrollment over the merged parcel contract

The first cost scope must identify exactly one fulfilled D533 supply line and
its native title-confirmed receipt. Its fixed cost quantity Q is that receipt's
certified quantity, equal to the whole purchase and parcel scope. Require zero
parent/child splits and compatible supply/disposition governing quantities equal
to Q. A planned sale allocation or an `owned_inventory` plan line is not proof of
a native reservation, physical dispatch or stock balance.

D533 parcels pin legal entity/revision, not a trading book. Native allocations
currently compare legal entity/revision and can link trades in different books.
The proposed accounting book has explicit versioned coverage over one exact legal
entity and an enumerated set of `trading.books` IDs; this first cost profile
requires exactly one trading book. F2 adds that shared coverage identity and its
pins before journal implementation. Enrollment pins the coverage revision and
purchase/sale `trading.crude_trade_revisions` with their exact `book_id` values.
Validate every existing reservation and every subsequent reservation, dispatch
and parcel-plan mutation against that coverage. Same legal entity alone is
insufficient; do not describe these new guards as existing D533 behavior.
Coverage changes that invalidate an enrollment refuse at their mutating operation.
Native crude trade revisions are already immutable revision 1 under 0151; F2
pins exact `(trade_id, revision, book_id)` at the database boundary and preserves
that refusal. It introduces no speculative trade-book-move operation. Any later
supported move needs its own explicit coverage/history transition. Never infer a
book from the parcel label or resolve a retained source through its latest trade.

The selected structural view exposes only source-authorized enrollment identity,
receipt/quantity/trading-book constraints and available mutations with plain
reasons. It lives in the existing source detail and the same typed agent read;
there is no extra enrollment screen or finance permission for native operators.
It grants no access to accounting-book metadata, costs, adoption, approvals,
financial heads or period state. Its structural revision changes only when a
disclosed constraint changes, never on financial activity. Enrollment admission
pins this disclosed view before its constraints affect native operations.
Identical native inputs and disclosed constraints must produce equivalent
admission, status and replay despite changes to hidden financial state. Native
source authority still governs every disclosed identity; enrollment grants no
access to a previously unreadable trade, book or receipt.

Before enrollment, explicitly adopt any existing native reservations into the
same parcel's sale lines using D533's whole-event fulfillment operation. Enrollment
refuses preexisting dispatches, unlinked reservations and incompatible sources;
it does not infer links or backfill an allocation order. After enrollment, all
reservations/dispatches consuming that receipt must retain the compatible parcel
sale fulfillment, native sale capacity and cost-sequence relationship. Replacing
a parcel allocation plan must preserve every historical fulfillment and the
cost scope; a new plan ID does not create a new pool or erase costs.
D533's unique `(plan, allocation_role, custody_side, trade_id, trade_revision)`
sale line and one fulfillment per line (0485) admit one native reservation for
each enrolled sale trade/revision/custody side. A second unlinked reservation is
unsupported, including after compatible plan replacement. Multiple partial
dispatches against the linked reservation remain supported; do not weaken native
line uniqueness or invent a reservation-merging operation.

New custody observations remain recordable facts. They do not change Q, acquisition
coverage or retained cost. A new split, changed cost-bearing receipt, new supply
receipt, cancellation, or quantity/owner/book change that would invalidate the
cost scope requires a later explicit transition and refuses in this profile.
Unenrolled parcels retain D533's supported splitting and governing behavior.
Scheduling/evidence updates that preserve scope remain native; their relevant
head changes invalidate pending cost previews without rewriting accepted costs.

## Quantity and title invariants

For the selected business time and knowledge cutoff, let Q be the accepted
parcel quantity, D the sum of its title-confirmed dispatches, and R its remaining
undispatched reservations:

- Owned remaining quantity = Q - D.
- Available quantity = Q - D - R.
- Reserved-but-undispatched quantity remains owned stock and carries cost.
- A sale allocation consumes reservation capacity, not physical quantity or cost
  of dispatched stock. Dispatch consumes its native reservation exactly once.
- The sum of dispatched and remaining owned quantity equals Q. All quantities
  use the same exact specification; no inferred temperature or density conversion.
- Native purchase/receipt and cross-purchase sale capacity checks remain
  authoritative. Cost enrollment cannot create fresh sale capacity.

A parcel statement lists its contribution to each sale. If a sale also consumes
another parcel or uncosted receipt, this statement is not that sale's complete
cost or margin. Any future whole-sale report must admit the complete source
manifest or report that it is incomplete, rather than omit unreadable sources.

The first profile does not change physical correction rules: allocation release,
dispatch reversal, returns, loss/overdelivery policies and correction of a receipt
already consumed downstream remain unsupported. This profile enrolls a fulfilled
D533 receipt, whose correction is already refused by the native physical contract,
independently of financial adoption. Acquisition-invoice voiding remains permitted
under existing native authority, active-payment and invoice-order restrictions.
Cost enrollment adds no void prohibition or finance-right requirement. A new void
atomically records typed source participation and advances the book population
witness; affected current cost completeness and financial previews become pending.
The native outcome exposes only authorized commercial state, never whether finance
adopted the invoice or closed a period. Preserve historical source, cost and journal
receipts; do not silently fall back to receipt-based evidence. The bounded repair
below is selected; monetary or scope-changing acquisition correction remains excluded.

### Acquisition evidence repair after a native void

F3 qualifies a reviewed repair of the same stable acquisition occurrence. It can
select an active replacement invoice or deliberately re-adopt still-valid accepted
receipt/fixed-term evidence. Retain exact purchase/trade revision, receipt lineage,
consideration slot, owning scope/parties, quantity, currency, direction, price and
numerical basis, and the identical acquisition total. Link the superseded evidence,
void and replacement/adoption. Changed document identity is new evidence, not a
new acquisition component, withdrawal or inventory receipt.

Receipt re-adoption is available only with no active acquisition invoice and no
unresolved matching discrepancy. If an equal active replacement exists, explicitly
adopt that invoice; do not select receipt evidence around it. A replacement with
different coverage or amount is an exception, never a reason to choose receipt
evidence and ignore the conflict.
The repair approves no changed goods cost. Existing incurred freight remains
separately governed; changing invoice evidence cannot double cost or revive a
superseded freight version.

Void, adoption, repair and concurrent native reissue serialize under shared
source/publication fences. If adoption commits first, a later valid void leaves
its financial consequences pending. If void commits first, new adoption of that
voided invoice refuses. Repair fences the complete current evidence and quantity
manifest; a concurrent conflicting invoice or native movement makes its finance
preview stale, even when the new invoice has the same amount. The native command
never depends on hidden finance. If repair wins and a later native void follows,
that accepted repair remains historical while current completeness becomes pending.
Each command is idempotent; replay returns its first authorized outcome without
reopening old source heads. Fresh repair knowledge/effective time follows the
financial admission
boundary and never backdates the void or rewrites an earlier statement.

An unchanged cost total may be reallocated over a newer dispatch manifest using
the existing sequence. Separate movement/previously pending coverage from a
zero economic cost-evidence delta; do not compare incompatible quantity manifests.
A qualified rounded-zero acquisition has an explicit zero-money source-resolution
receipt on repair; it is not missing evidence or an excuse to omit its participation.
Successful cost evidence repair does not imply successful accounting repair.
[AP/accrual reconciliation](accounting-close.md#acquisition-invoice-void-and-repair)
is required before affected financial close; native physical dispatch continues.
That reconciliation covers AP created by either direct invoice recognition or
receipt-accrual matching. A native payment reversal followed by invoice void can
be commercially valid; posted cash/reversal purposes must be resolved before AP
evidence repair. Native entry reversal is not proof that actual bank cash reversed.

## Cost admission and allocation

Adopt one acquisition component covering the whole receipt. Before invoicing,
use exact accepted receipt and fixed native terms under their retained quantity,
currency and rounding contract. When the native invoice exists, explicitly match
and replace the evidence for the same acquisition occurrence; do not add its
value to the already accrued cost. First-profile matching requires equal total
and coverage. A discrepancy is an exception pending a separately qualified
acquisition-correction policy, not a freight correction. Direct invoice adoption
is also supported. Never use a market mark, cash paid, a re-rounded invoice or
missing evidence as zero acquisition cost.

Normalize the native representation before applying the signed cash-to-cost
rule. Managed `CrudeCashLedger.AllocateInvoice` returns signed cash, while
`trading.crude_invoices` stores a nonnegative `amount` magnitude and a separate
`direction`. For SQL evidence, retain both and derive I = amount × direction;
then require I <= 0 and set acquisition cost C = -I. Do not require the raw SQL
amount to be nonpositive, use `abs()`, or multiply an already signed managed
amount by direction again. Example: native amount 7,000,000 and direction -1
produce I = -7,000,000 and C = +7,000,000 in the exact source currency.

Admission validates the exact receipt/purchase/instrument linkage, active invoice,
full coverage and consideration `slot = 1`; purchase trade direction
must be +1, instrument consideration direction and invoice direction both -1,
fixed unit price positive, and unit quote multiplier exactly one. Require the
native amount to be nonnegative and equal its retained cumulative rounded
calculation. Apply equivalent direction and terms checks to pre-invoice evidence.
A valid zero invoice comes from minor-unit rounding of positive-price native
terms, not an admitted zero-price contract. It gives known zero cost after the
same checks. Missing invoice and qualified receipt-based evidence is incomplete.
Sale/handling invoices, negative raw magnitude, inconsistent direction/coverage
or a fabricated zero refuse cost admission without changing commercial facts.

Each freight line has a stable identity independent of estimate/invoice number:
catalog, supplier, parcel and explicit claim key. The supplier is an exact
`trading.counterparties` revision, with the owning legal entity and an explicitly
admitted service-vendor role on the claim. It need not have a commodity trading
agreement; no synthetic gas agreement or duplicate vendor master is created.
Retain evidence document/line
references, service coverage, amount currency and predecessor. Actual invoice
evidence may replace an estimate for that same claim. Enforce unique use of an
actual supplier document line in this first whole-line, single-parcel profile;
reusing it under another claim key or parcel cannot double cost. The uniqueness
key follows the stable supplier and external document/line identity across
reference and document revisions, not a new supplier-version UUID or filename.
Shared invoice lines split across parcels require a later explicit contract.
The first cost profile requires incurred-service evidence for estimated as well
as actual freight. Unperformed forecast freight remains a forecast outside
recognized cost/accrual. Accounting accruals are not inserted as duplicate native
commercial obligations; invoice recognition/reclassification has its own purpose.

A cost source's scope and classification must explicitly admit it under the
published profile. The first profile accepts nonnegative totals; a new negative
total, tax/FX treatment, disputed demurrage or another unsupported fee refuses.
A non-capitalizable or ambiguous cost must not be silently included or dropped.
The acquisition coverage declaration and freight service scope must prove that
these are separate amounts borne by the owner. Do not infer non-overlap from
Incoterms, transport mode, an invoice label or a price level. Outbound selling
freight, handling, demurrage, financing and taxes are outside this first profile.
Recording supplier evidence does not assert that it is a valid GAAP inventory cost.

Admitted component totals must be exactly representable in the selected currency's
minor units. Preserve the source invoice amount; reject extra precision rather
than rounding an externally stated total again. Fractions arise during allocation,
not from an implicit remeasurement of the source claim.

For each admitted component total C, Q is the fixed parcel quantity. Dispatches
have a retained cost-allocation sequence assigned atomically by the native
operation, keyed uniquely by `trading.crude_dispatches.id`. Two partial dispatches
against one reservation have distinct IDs and ordinals; the reservation ID is
not a withdrawal identity. Let S_i be cumulative dispatched quantity through sequence i,
with S_0 = 0, and round() the selected currency-minor-unit ties-to-even operation:

- Cumulative dispatched component cost at i = round(C × S_i / Q).
- Cost assigned to dispatch i = round(C × S_i / Q) - round(C × S_(i-1) / Q).
- Remaining component cost = C - round(C × S_n / Q).
- Sum dispatch costs and remaining cost separately for every component, then add
  compatible currency amounts. Never round a displayed unit cost and multiply
  it back into quantities.

These gross component amounts remain authoritative when inventory has basis
reductions. Accounting withdrawals couple net COGS and each contra layer to that
same gross withdrawal under the [basis rounding contract](accounting-close.md#coupled-withdrawal-rounding).
Independently rounding a contra layer and subtracting it from CP18 gross can
produce negative COGS and an implicit write-up; it is not an admitted algorithm.

Retain exact fractions until the named rounding boundary. This sequence is an
explicit business allocation order, not a query's row/insertion order and not a
method for selecting revisions. Preserve it across corrections and paged reads.
The first profile enrolls before any dispatch, so it needs no inferred ordering
or synthetic backfill for legacy dispatches. Once enrolled, every native dispatch
path must append its system-derived participation record atomically, or roll back
the transaction. This record carries dispatch ID, receipt/parcel lineage, exact
quantity, ordinal and coverage/source-generation pins, not approved amounts or a
posting period. Legacy unenrolled dispatches retain their behavior.

A missing cost source or finance approval must not erase a valid physical fact.
The native dispatch retains its ordinal and pending cost/recognition participation;
it cannot publish a successful zero-cost determination. A new dispatch invalidates
current cost previews even when all component amounts are already known. An
authorized cost admission derives its costs from that same sequence; until then,
current statements disclose incomplete/pending coverage to authorized finance
readers. Retained earlier statements stay exact. Later explicit adoption covers
that sequence once and records when the cost became effective/known. It does not
backdate the physical event or duplicate withdrawal. Initial adoption supplies
previously unknown costs; it is not a monetary adjustment from
an assumed zero. Retained incomplete statements remain incomplete. A bridge
labels initial cost coverage separately from revisions of known amounts.

Native dispatch ordering uses its supported native/structural movement timeline
and immutable dispatch-ID append order, never a hidden cost, policy or period head.
A later-known dispatch can have an effective time earlier than a financial head
while remaining valid against the native movement timeline. Append participation,
invalidate current finance previews and await an authorized prospective cost/
recognition admission and bridge. Do not insert it into an earlier retained
sequence or rewrite earlier statements. For example, a Jan 5 dispatch following
a Jan 2 native movement must not be refused because finance accepted a Jan 10
freight revision; varying a native effective date must not reveal financial heads.
Financial enrollment, adoption and correction retain their own nondecreasing
financial effective-time boundary, accounting treatment and full source checks.
Unenrolled operations keep their existing effective-time contract.

## Late freight correction contract

A revision names its exact predecessor and replaces that claim line's total,
not an incremental extra charge. Retain both values, source documents, reason,
estimate/actual classification, business-effective instant and certified knowledge
publication. Finalizing an estimate at the same amount still changes source/status
identity; a stale review must detect that change even when the numeric delta is zero.
A claim can begin as estimated or actual; estimates may be revised or finalized,
and actual totals may be corrected as actuals. Returning an actual claim to
estimated status is outside this profile. Correction evidence states a replacement
total; a standalone negative credit-note amount is not a replacement cost total.

At correction acceptance, resolve the complete current parcel quantity/dispatch
manifest. Compute old and replacement component allocations against that same
manifest and retained sequence. The adjustment for each dispatch or remaining
stock is replacement allocation minus predecessor allocation. Do not subtract a
prior statement whose quantity manifest differs: that mixes movement and cost
effects. Earlier original assignments remain immutable; linked adjustment facts
explain the current cumulative result.

New dispatches consume remaining cost under the currently admitted component
versions. A later correction adjusts all then-dispatched quantities and remaining
stock exactly once. Supplier evidence and commercial invoices are not overwritten,
and no extra freight expense is added on top of both the estimate and replacement.

The correction's explicit effective instant must be on its selected operating
business date, no earlier than its claim predecessor or the last accepted parcel
cost/movement head it affects, and not in the future at admission. Earlier service
coverage remains metadata. Concurrent dispatch/correction operations reuse D533's shared physical-operation
and publication fences for the parcel, cost scope and native capacity heads; a stale proposal refuses and must
be reviewed again. A future backdated effective-cost profile needs separate
examples and must not be smuggled in through service dates.
"Forward-effective" here means nondecreasing against affected accepted fact
heads under the explicit operating-date policy. It does not equate business time
with knowledge time or promise identical later-known views of an earlier date.
Original as-known statements remain exact because they retain their cutoff and
inputs. The operating date uses the UTC-day boundary; the user's zone is presentation.
Cost reads/writes carry their own certified operating context and do not select
a financial close merely to obtain a cost source.

This is an operational adjustment at the selected effective time, not an election
to post a prior-period error or expense in any fiscal period. A retained parcel
statement remains reproducible under its original cutoff; a newer statement
links the correction and explains the difference. Existing market closes and
financial results are unchanged. The
[shared accounting contract](accounting-close.md) qualifies fiscal period,
recognition, capitalization, error/estimate and journal treatment in this same
delivery plan, under the [policy boundary](accounting-policy-boundary.md). Its
period-specific recognition manifest may differ from this current operational
dispatch manifest; retain an explicit bridge instead of reusing current ratios.

## Persistence, authority and operations

The responsibilities above are proposed logical records, not preselected table
or endpoint names. Implement only those consumed by the first workflow, with
normalized exact-version foreign keys, source uniqueness, stable capacity keys,
explicit predecessors and bounded immutable manifests. Use the existing database
write functions/publication receipts and operation status pattern; no parallel
event store or general-purpose ledger framework.

All joins carry business/effective time and a resolved knowledge cutoff, including
policy, owner/book, receipt, allocation, dispatch, invoice and freight revisions.
Select heads by the supported effective/knowledge rules, never UUID, row order,
invoice issue date or a current-only join. Source issue/service dates do not
override knowledge time. Retained statements pin their exact versions and do not
reselect a newer head during replay.

The proposed operation set is: enroll/read/list parcel cost scopes; select the admitted
profile; adopt receipt-based acquisition evidence or its invoice and freight
coverage; record/revise freight;
preview/accept a complete cost determination; retain/read a cost statement; and
recover the original command outcome. Integrate dispatch through existing native
operations. These cost commands do not themselves post journals or pay freight.
The shared accounting phases qualify typed source-purpose posting and native
cash application through the common authorized contracts, never a free-form
generic journal payload or a second crude payment ledger.
Freight recording/revision and cost adoption are reviewed atomic acceptances:
the source head and its component allocations/adjustments become visible together.
Do not expose an active replacement total while retaining successful old-cost
assignments as if they used that replacement. Missing other components keeps
the overall assessment incomplete.

Full-parcel financial totals and cost writes require current access to the
purchase, admitted trading book, every contributing sale and cost source, plus
the appropriate financial operation right. Deny before returning hidden totals,
residuals, source identities or financial head changes.

Native reservation/dispatch commands retain their existing `AmendTrade` and
source-authority requirements. Enrollment does not require a scheduler to gain
cost approval, matching or posting rights. Structural enrollment/coverage guards
and system-derived participation run within the native transaction; callers
cannot supply financial amounts, approve policy or select a posting period.
Native responses, status and replay expose only the authorized physical outcome,
never hidden costs, financial head tokens, source existence or close blockers.
No service-account or assistant elevation is inferred.

Withdrawal of a financial profile or finance rights, or closure of a fiscal
period, blocks the affected new financial admissions, not an otherwise valid
native dispatch. Commit its pending participation and advance the internal book
source-population generation even if no accounting period can yet be selected.
This invalidates close previews; authorized finance must resolve the obligation
before a later complete close. Structural violations of the enrolled quantity,
source or trading-book boundary still refuse. Retries and semantic no-ops return
the same native ID/ordinal and do not advance the generation again.

Directory filtering and pagination must not turn an incomplete authorized subset
into a complete parcel statement. Revocation applies to historical reads, export
and command recovery as well as current writes. Retained reads/retries authorize
their original manifest; future claims, sales or plans must not be joined into
that manifest or leak their existence through a stale-head check.

Resolve request replay under current authority before revalidating a stale
proposal: the identical request returns its first committed outcome. Recording
the same business key/value/effective time with another request is a no-op;
different content requires the supported successor relationship. An original
replay never reactivates a superseded cost revision.

At admission, fence complete source heads, expected parcel/cost versions, native
sale capacity, source reuse and current authority together. Persist accepted
facts, component allocations/adjustments and the command receipt atomically.
Native admission independently validates the exact component totals, complete
manifest, cumulative minor-unit equations and predecessor differences from the
authorized source rows; a supplied preview hash or computed JSON is not authority.
Direct SQL must refuse forged allocation cents, changed source pins and missing
sales even when the caller submits a numerically conserving total.
Changing profile, context, source identity or amount invalidates the preview.
An uncertain response retains its original operation ID and canonical payload.

Use closed typed commands and the same authorized business operations for browser,
API and agents. A financial model or assistant cannot approve a missing policy
or derive it from a research citation. Authority mapping is an explicit
implementation-plan gate; no new role is granted automatically.

## Operating presentation

The existing Parcels & movements workspace retains native scheduling/title and
quantity actions. Cost details use the shared components of the
[consolidated finance workspace](accounting-close.md#consolidated-human-workspace-and-assistant-contracts),
embedded or linked by the same source identity. Matching, corrections, posting
and close are common workflows across asset classes and markets, not new crude
screens. One context-preserving list/detail/review flow shows costs, documents,
variances and history; technical pins stay in audit details. Backend totals,
shared filterable paged tables, explicit historical context, accessible controls
and plain factual copy are mandatory. No marketing language or duplicate record
directories. Cost operations remain usable without post-delivery PV.

## Independent synthetic acceptance baseline

All amounts below are invented. Select the proposed profile explicitly; they
are not imported prices, universal tolerances or accounting-policy defaults.

| Step | Expected quantity and cost |
| --- | --- |
| Receive and adopt | Receive/title 100,000 standard barrels, adopt native purchase invoice amount 7,000,000 USD × direction -1 as signed cash -7,000,000 and acquisition cost +7,000,000 and 100,000 USD estimated freight. Owned/available = 100,000; admitted cost = 7,100,000. |
| Reserve two sales | Reserve 40,000 and 35,000. Owned = 100,000, reserved = 75,000, available = 25,000. Remaining inventory cost is still 7,100,000; dispatched cost is zero. |
| First dispatch | Dispatch 40,000 with outward title confirmation. Owned = 60,000, reserved = 35,000, available = 25,000. Dispatched cost = 2,840,000; remaining cost = 4,260,000. |
| Second dispatch | Dispatch 35,000. Owned/available = 25,000, reserved = zero. Sale contributions cost 2,840,000 and 2,485,000; remaining cost = 1,775,000. Retain statement S1. |
| Late freight | Actual freight replaces 100,000 with 120,000 at a later effective date. Cost adjustments are +8,000 to the first sale, +7,000 to the second and +5,000 to stock. New costs are 2,848,000; 2,492,000; 1,780,000, summing to 7,120,000. S1 is unchanged. |
| Further withdrawal | Dispatch the remaining 25,000 under the revised costs. Its cost is 1,780,000; remaining quantity/cost are zero. No earlier cost is assigned twice. |

The plan also requires freight reductions, zero-value source changes, missing
costs, exact rounding, races, old-context reads, authority and populated-upgrade
examples. Cost assigned at dispatch is the profile's operational cost measure,
not an assertion that every dispatch satisfies GAAP revenue/COGS recognition.

## Subsequent consumers

Indexed/provisional acquisition-cost corrections, partial-receipt cost adoption,
legacy dispatched-parcel cost enrollment, multi-parcel pooling, cost transfer
through D533 splits or combinations, blending,
quality changes, physical returns and separately timed title are later contracts.
So are other charges, currencies/FX, taxes, freight pricing, demurrage, complete
voyage accounts, LNG/NGL and whole-book realized margin.

The first cost statement feeds the [shared accounting and financial-close phases](accounting-close.md)
in this delivery plan. Those phases remain unimplemented; this allocator does
not itself post journals or qualify whole-book accounting.

## Accounting research and activation boundary

Source review, 2026-12-05: the [FASB standards overview](https://www.fasb.org/standards)
identifies the Codification as authoritative and distinguishes it from ASUs.
The approved synthetic profile selects explicit cost inclusion/measurement and
estimate/error boundaries. Each real book still requires current ASC applicability
review before activation. Executable qualification uses the shared book contracts;
none is inferred from this operational allocator. No standards text is copied into
runtime policy. The [FASB-hosted discussion of accounting changes](https://storage.fasb.org/PCC%20SBAC-Topic%205-20240625.pdf)
is supporting research, not an adopted policy or a substitute for current
Codification review. A late invoice's arrival date alone is insufficient to
classify a correction or choose a fiscal period.

The [accounting-policy design](accounting-policy-boundary.md) continues to own
capitalization/expense eligibility, revenue and COGS recognition, valuation
write-downs, fiscal periods, journals and accounting-close/restatement controls.
The [shared close design](accounting-close.md) and parcel delivery plan now include
those bounded consumers. Market closes, existing commercial cash identities and
Instrument/Side PV remain independent.
