# Physical crude delivery and cash

D533 adds optional parcel fulfillment to fixed-price receipt
and inventory-reservation commands. Exact plan-line links preserve the native
receipt/title/dispatch/invoice flow while counting fulfilled quantities once.
Whole-event adoption is supported. Linked receipts cannot be corrected, fulfilled
plans cannot be released, and replacements must retain their fulfilled sources.
Unlinked native workflows retain their existing rules.
See [parcel fulfillment](crude-parcels-and-measurement.md#native-receipt-and-sales-fulfillment).

Status: locally implemented with the bounded qualification recorded below.
Production activation remains a separate release gate.

Broader [parcel/lifting and landed-cost accounting](parcel-cargo-accounting.md#crude-parcel-accounting-through-realised-margin)
is planned front-to-back scope. The receipt-owned lots below are its existing
foundation, not a parcel, voyage or cost-of-sales engine.

Monthly assessment purchases use the separate
[`crude_indexed_receipt_cash_v1` contract](indexed-crude-cash.md). That profile
retains receipt-specific price determinations, issued documents, payments and
reviewed credit applications, and supports exact maintained delivery mappings.
The fixed-price profiles described below retain their original behavior.

The [next parcel cost design](crude-parcel-cost.md) and
[implementation plan](crude-parcel-plan.md) reuse these native receipts,
reservations, title dispatches and cash through D533 fulfillment. The accepted
scope extends acquisition/incurred-freight costs and late adjustments through
[shared back office and financial close](accounting-close.md). Native quantity,
commercial cash and accounting recognition remain independently traceable.
No cost/accounting behavior is implemented by this plan; UI and backend contracts
must be shared across asset classes, not another crude-specific application.

## Quantity, inventory cost and P&L boundary

Crude has implemented commercial cash reconciliation: fixed purchase/sale
payments name invoices, and the indexed purchase profile has documented
obligations, explicit payment allocations and credits. This is broader than a
cash preview, but it is not a general ledger or a statement-matched shadow P&L.

Accepted receipts cannot exceed the booked zero-tolerance quantity. In the fixed
profile, partial receipts/invoices allocate the original contractual obligation;
they do not replace it with a smaller actual-volume settlement or release the
undelivered remainder. Indexed price corrections retain their exact accepted
receipt coverage. The undelivered remainder ends only with a recorded
[release](#barrels-that-never-arrive). Other changes outside those boundaries require
another supported contract, not an inferred tolerance or waiver.

Owned lots, reservations and dispatches conserve physical quantities. They do
not calculate weighted-average inventory cost, acquisition-cost allocation,
COGS or cost-based realised margin. The [value of a started
trade](#value-of-a-started-trade) reads them, but it is a market value for managing the
book and posts nothing. See [commodity accounting coverage](accounting-policy-boundary.md#power-crude-and-lng-accounting-coverage).

## Selected contract

The first operational profile, `physical_crude_receipt_cash_v1`, applies to an
existing fixed-price purchase: receive crude, pay positive fixed consideration,
and retain any independently signed nonnegative handling-fee membership. This
first profile requires the exact quote multiplier to equal one; other quote
multipliers refuse explicitly. It accepts an
externally certified standard-volume quantity at the booked 60°F basis, grade
and custody point. The operator supplies a business key, an effective UTC instant,
evidence and explicit confirmation of title transfer at acceptance. The profile
requires that acceptance instant to fall within the contractual delivery window, or a
[late receipt](#barrels-that-never-arrive) to name the agreement that allows it.
It does not calculate observed-to-standard volume corrections or certify a
measurement from a typed quantity.

Each receipt explicitly selects one of two treatments:

- **Owned inventory:** the accepted quantity is owned by the booked legal entity
  at the retained custody point.
- **Onward delivery:** the accepted quantity is reserved against an exact booked
  sale revision with compatible owner, grade, quantity specification and custody
  point. It remains owned until a separate dispatch confirms outward title
  transfer. Dispatch cannot exceed the receipt or sale capacity.

Receipt, title confirmation, invoice issuance and payment are distinct recorded
facts. This profile supports coincident receipt/title acquisition only; selecting
it is an explicit operational agreement, not an interpretation of the trade's
physical direction. Separately timed title acquisition requires a further
contract. Inventory here is a quantity ledger, without inventory cost valuation,
tank capacity, transport scheduling or general-ledger postings.

The separation is consistent with the independent title, quantity evidence,
delivery documentation and billing provisions in these
[published crude sales terms](https://www.spr.doe.gov/reports/SSPs/PART625.html).
Those terms illustrate contract-specific choices; they are not imported as
universal rules or application defaults.

## Contractual cash allocation

An invoice selects one accepted receipt revision and one retained cash
membership: consideration or handling fee. The fixed contractual price, quote
multiplier, exact currency and payment date come from that booked membership.
Independent pay/receive memberships never net implicitly. Partial invoicing
allocates the original contractual obligation; it neither replaces booked
quantity with actual quantity nor waives the unreceived or uninvoiced remainder.

The selected numerical implementation is
`crude_cumulative_receipt_cash_v1`. Each component has a retained invoice ordinal
and predecessor. Its new invoice amount is the rounded cumulative exact amount
less the preceding cumulative rounded amount, using the exact currency's minor
units and the explicitly selected shared ties-to-even rounding policy. This
preserves the full contractual rounded amount when all quantities are invoiced.
The invoice retains exact allocation, rounded amount and rounding effect; later
facts cannot silently revise an issued invoice.

Payments are explicit signed cash records against one invoice, with their own
business key, effective instant and evidence. Partial payments leave an open
invoice balance; an invoice is not proof of payment. Overpayments, incompatible
currencies and conflicting payment direction refuse. Physical completion,
uninvoiced contractual cash and open invoice cash remain separate balances.

## Persistence and read context

Every operation retains an exact trade revision, authorized actor, certified
context, effective instant and knowledge publication. Core trade, receipt,
invoice and reference relationships use exact foreign keys. Reads resolve
facts under the selected business time and knowledge cutoff, with current
permissions. No historical query substitutes today's operational state.

A retried command returns its first outcome. Re-recording an identical business
fact with a new request identity returns the existing fact. A changed receipt
before downstream allocation creates a revision; referenced receipts cannot be
silently rewritten.

## Cash-record corrections

The explicitly selected `crude_record_correction_v1` policy supports full payment
record reversals and invoice record voids. These correct recorded facts; they do
not initiate a bank transaction, prove that money was returned, or create a
refund obligation. Each correction retains its exact target, evidence, actor,
effective time, accepted event version and certified knowledge publication.
Original invoice and payment rows remain immutable and visible in the audit view.

A payment reversal removes the entire selected payment record from the active
invoice balance. Partial reversal amounts and inferred balancing payments are
unsupported. An invoice can be voided only after every active payment against it
has been reversed, and only when it is the latest active invoice for its cash
component. Unwind later component invoices first. The restriction preserves
previously issued amounts under cumulative rounding.

Reissued invoices append a new immutable component ordinal and point to the
latest active predecessor. They never reuse a historical ordinal or revise a
prior invoice's amount. A changed payment or invoice under the same business key
can be recorded after its predecessor is reversed or voided; an exact
`corrects_id` retains that revision relationship. Replaying an identical original
fact returns that original record, even if it is now inactive, rather than
reactivating it. A second correction targeting an already reversed record refuses.

Once all invoice dependencies of a receipt are voided, the receipt may be
corrected if it has no dispatch and still meets the supported delivery-window
and effective-time rules. The existing monotonic operational timeline remains:
this increment does not introduce backdated receipt corrections, dispatch/title
reversals, actual bank refunds or inventory returns. Historical contexts before
the correction continue to show the original active balances.

## Value of a started trade

From the start of the delivery window the Blotter and risk hold a crude trade as parts
(D658). The recorded facts say how many barrels are in each, and every barrel counts once:

- **Barrels still to be delivered** are the booked quantity less accepted and released
  barrels, valued with the booked contract.
- **Unpaid cash on accepted barrels** is the booked consideration and fee on accepted
  barrels, less recorded payments. An invoice fixes the due amount and its rounding. A void
  or a payment reversal opens it again.
- **Barrels in store** are accepted barrels less dispatched ones. Reserved barrels stay in
  store until they are dispatched. The cash on the sale belongs to the sale.

For a purchase of 1,000 bbl at 70 with 700 received, unpaid, and a chosen price of 80, the
store is worth 56,000 and the unpaid cash −49,000. While the other 300 are neither received
nor released after the window, the trade shows 7,000 and is marked incomplete.

### The price of barrels in store

**Scheduling → Crude → Barrels in store** lists the barrels of each book, grade and tank
with their price. The price is one published contract of a curve that is assigned to that
grade and custody point. Someone who holds `RunValuation` chooses it, with the time it
applies from and a reason. That time is no later than the selected close and no earlier than
the first day of the published definition. The preview states the value at the current and
at the new price, and the change that the new price alone causes. That change is measured at
the selected close and kept with the choice, with the time and the barrels it was measured
for. A place with no published price that is still trading says so and offers nothing.

A place without a price has no value, and so has the trade's row. The page warns 14 days
before the price expires, which is when its contract does, or when its definition ends if
that is sooner. After that the barrels have no value until somebody chooses again. Nothing
rolls to another month by itself. A close that carries no mark for the chosen price leaves
only these barrels, and their trades, without a value.

A repeated request returns its first outcome. The same choice under a new request changes
nothing; with a corrected reason it is a new revision. A choice based on a price that
somebody else has replaced is refused with `crude_stock_price_conflict`, and one reviewed
for barrels that have moved since with `crude_stock_price_moved`. The page then reads the
barrels again and keeps what was entered. Earlier views keep the price known at their
cutoff.

### Barrels that never arrive

When the window ends with barrels missing, a person records what became of them:

- **Release.** Both sides end the obligation for a stated number of barrels, without
  compensation (`crude_release_without_compensation_v1`). It applies to purchases and sales
  and can be recorded during the window. A new quantity under the same business reference
  replaces the earlier one, and zero withdraws it. Released barrels cannot be received.
  Received barrels, and barrels that a parcel plan still has to move, cannot be released.
- **Late receipt.** A receipt at or after the end of the window states the agreement to
  accept the barrels late. The field is refused for a receipt inside the window.

A release is an operational fact. It creates no invoice, claim or accounting entry. A
release with compensation and a late dispatch to a sale are not supported.

Upgrading a database that predates releases preserves every receipt and leaves
`late_acceptance` null. The upgrade records no releases, even when the delivery
window has ended with barrels outstanding.

## Qualification gates

- Partial receipts preserve contractual remainder; neither treatment defaults.
- Owned and reserved quantities reconcile to receipts less actual dispatches.
- Exact-sale allocation cannot exceed sale capacity, including multiple purchases.
- Separate consideration and fee invoices retain independent signs and original
  due dates; fractional allocations reconcile under cumulative rounding.
- Partial payments, full payment and overdue balances have independent oracles.
- Replays and identical business facts create no duplicate economics; receipt
  corrections preserve history and refuse once dependent records exist.
- Historical effective time and knowledge cutoff exclude later facts; revoked
  authority and incompatible exact references fail closed.
- The native UI uses the same authorized operations and actor-bound recovery as
  other callers. It performs no quantity or financial calculations in TypeScript.


## Verification

The managed receipt/cash checks use independent quantity and cash oracles,
including a 400-barrel partial receipt against 1,000 contracted barrels,
independently signed consideration/fee components, partial payment, overdue cash,
exclusive delivery boundaries and half-cent cumulative allocations. Exact
original/invoiced/uninvoiced cash remains distinct from rounded payable cash.
The full managed core and API schedule suites pass; independent numerical,
authorization, temporal and UI recovery review found no unresolved material issue.

`python3 tools/run_preview.py --pg-bin <pg-bin> --dotnet <dotnet> --crude-lifecycle-check`
uses an owned stock PostgreSQL database. It qualifies 400 barrels of owned
inventory and 600 barrels reserved against an exact onward sale, dispatches of
250 and 350 barrels, consideration invoices of 28,000 and 42,000, independently
receivable handling fees of 40 and 60, and partial then full payment. The checks
exercise exact command replay, equivalent-value business-key replay, receipt
corrections, historical knowledge, cross-purchase sale capacity, source visibility
and revoked authority. Original retained contractual PV stays unchanged before
delivery. From the start of delivery the trade is valued [as its
parts](#value-of-a-started-trade).

The same runner with `--browser-check --browser <browser-executable>` passes
27 browser checks. Coverage includes opening operations beyond the first page of
authorized position facts under one exact retained context when contractual PV
is unavailable, explicit receipt choices, recovery after
a lost acceptance response and reload, invoice review invalidation on refresh,
partial payment, ledger readback and actual panel visibility after accepted
operations. The frontend suite passes 1,047 tests, including rejection of inconsistent
fact pages and preservation of exact intraday delivery boundaries.
The CI trading partition includes the complete crude lifecycle and browser checks.
All checks selected by `tools/check_all.py --group trading` pass with the pinned
managed and Node runtimes and disposable stock PostgreSQL. This includes the
existing swap, gas, mixed PPA/heat-rate, retained-program, factor-unit, index-fixing,
close-out and observation-schedule workflows.

The correction increment additionally qualifies full payment reversal, changed
business-key replacement with an exact correction link, ordered invoice voids,
reissue with a new ordinal, receipt correction after cash dependencies are inactive,
and unchanged balances in an older certified context. The native oracle preserves
70,000 of original consideration after receipt correction to 999 barrels: 27,930
is actively invoiced and 42,070 remains uninvoiced. Physical dispatch remains 600
barrels; cash-record corrections do not alter title or movement facts.

A separate half-cent native case invoices two 0.5-barrel receipts at 0.01 per
barrel. Its component amounts are 0 and 0.01; voiding and reissuing the second
retains the zero-valued predecessor and the 0.01 cumulative total. Raw PostgreSQL
rounding results must fit the exact-number storage contract without caller-side
normalization. Browser checks cover lost reversal-response recovery, restored
signed open balances, invoice void/reissue, visible retained audit rows and
rendered panel visibility. The historical business-match guard is tested against
a rolled-back counterfactual that removes only its temporal predicate.

These checks do not qualify separate title-acquisition timing, observed-volume
conversion, actual bank refunds, dispatch reversals, inventory costing, transport/cargo,
automated accounting closes or production activation. Operations are bounded to
10,000 accepted event revisions per purchase or sale. A sale revision admits at
most 10,000 dispatch sources across all purchases; the next dispatch refuses
before it can make that sale unreadable. No throughput claim follows from this
functional fixture.

## Owned inventory to sales cash

The locally implemented increment extends the quantity ledger with explicit allocation
of an owned receipt lot to an exact compatible sale revision. The operator
selects the lot, sale and quantity. No allocation policy, lot order or title
transfer is inferred. Allocation reduces available inventory but retains owned
quantity; a separately confirmed dispatch transfers title and reduces both
owned and reserved quantities. Multiple lots may serve one sale, and one lot
may serve multiple sales within its capacity. Legacy onward reservations and
new inventory allocations share the same sale-capacity boundary.

The `physical_crude_sale_cash_v1` profile requires a fixed-price physical sale
with positive receivable consideration and unit quote multiplier. Optional
handling fees retain their independently selected signs. Sales invoices select
an exact certified dispatch and cash component, using the sale's booked price,
currency and due date. Purchase invoices remain backed by receipts and retain
the purchase's terms. The same managed cash ledger and persisted invoice,
payment, reversal and void machinery serve both profiles. Cumulative rounding
runs across all dispatches for each sale component, including dispatches from
different purchase lots. Full dispatch invoicing does not infer collection.

Exact foreign keys connect allocations to purchase receipts and sale revisions,
and connect sales invoices to their dispatch and sale revision. Existing onward
dispatches receive additive relationship rows without changing their original
facts or knowledge publications. New allocation and dispatch commands serialize
lot and sale capacity checks with publication. Reads resolve contributing
purchase facts under the sale's selected effective/knowledge context and current
authority; an unreadable source cannot become a partial successful balance.

Allocation is immutable in this increment. A receipt with an allocation cannot
be corrected; allocation release, dispatch reversal and physical returns require
further explicit contracts. No controls for these operations are exposed.
Inventory costing, realized P&L, post-delivery PV and accounting closes remain
outside this quantity-and-cash workflow.

Qualification passes the managed core and API suites, 1,050 frontend tests and
45 native browser checks. Independent review found no unresolved material issue.
Its acceptance cases include
1,000 received barrels, 600 explicitly allocated, dispatches of 250 and 350,
sales invoices of 20,000 and 28,000 at 80 per barrel, partial and full collection,
and 400 remaining available barrels. Purchase cash must remain unchanged.
Additional gates cover multiple lots/sales, shared capacity with legacy onward
receipts, exact source mismatches, half-cent cumulative rounding, ordered
corrections, replay, historical selection, source authority and browser recovery.

The native suite additionally qualifies competing allocations from independent
clients against one sale, old-context refusal when another purchase has reserved
capacity, exact 10,000/10,001 dispatch-source boundaries, closed optional-source
validation, and invisible source refusal. The browser follows the entire owned
lot to collection, including lost allocation-response recovery, explicit title
reconfirmation and survival of the operations panel when contractual valuation
is unavailable. All quantity and cash figures come from the managed backend.

A populated upgrade qualification from migration 0155 to the inventory-sales
schema uses the previous application and schema to record receipts, dispatches,
invoices, payments and corrections
before applying the additive migration. Every original operational row and
command remains unchanged; original certified historical balances are preserved,
and exact relationships are added for already recorded onward dispatches.
