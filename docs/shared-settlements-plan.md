# Shared settlements first

**Delivery priority · proposed work.** Give a settlements officer two
answers from the same records. What cash moved during a period? What does
each party still owe at a particular instant? The first answer feeds the
Cash view across products. The second feeds Accounts for one legal entity
and counterparty, including items due outside the selected cash period.

Today [gas statements](settlement-statements.md) and
[issued documents](settlement-documents.md) group existing bills. Individual
ledgers already record payments, including
[swap payment netting](cross-trade-swap-netting.md). The shared read, aging,
document matching and shared application workflow below remain proposed.
Existing native recording and correction operations stay available under
their own permissions.

## Delivery order and release gates

[P47](plan.md#settlements-view-d507) owns the cross-product Cash read under
D507. [P46](superpowers/specs/2026-12-02-counterparty-statements-design.md)
owns Accounts, documents and cash application. Qualify each increment
against native records before widening its scope.

| Order | Deliverable | Evidence needed to proceed |
| --- | --- | --- |
| 1 · P47 S0 | Confirm D507 choices or interim controls, inventory every source and agree one typed read contract with P46 C. | Review the line mappings, authority, bounds and two unlike examples before coding. Record the contract in `docs/settlements.md` and resolve outstanding decisions explicitly. |
| 2 · P47 S1 | Show futures variation margin, listed-option premiums and commissions alongside financial swaps, including same-trade and cross-trade applications. | Pass ST01–ST12 in P47, tie totals to both sources, review authorization and both time axes independently, and publish the read workload and limits. |
| 3 · P46 C | Reuse S1 reads for open items by direction with explicit aging. Qualify bilateral swaps first for credit. | Reconcile the full declared swap population through partial payment, correction, repair and reversal. Prove each item enters exposure at most once and missing items block a complete result. |
| 4 · P47 S2 and P46 C | Add physical gas billing, binding by binding. Distinguish delivered amounts awaiting determination, determined amounts awaiting documents and documented open amounts. | Prove the gas handoff below before admitting physical claims to credit. Add each further source independently. |
| 5 · F7 and F8 | Reuse these contracts for fixed crude, then freight, document matching and cash application under P46 C/D/E. | Pass the [accounting gates](crude-parcel-plan.md) with unlike sources, acceptance of documents and native cash reconciled through corrections. |

The first three steps enable work on bounded bilateral
[credit exposure](counterparty-credit.md) under the [credit plan](credit-plan.md).
Physical coverage requires its own qualification. Neither a complete roll-out
of P47 S2 nor financial close is a prerequisite for the first swap consumer.
F7 and F8 still own the missing slices for their sources. Reuse any already
qualified equivalent, including its checks. The first accounting book
does not establish coverage for every settlement source.

At S0 revisit the migration 0457 inventory against the current schema.
In particular, inspect [storage postings](gas-storage-contract.md#recorded-actuals-and-settlement)
and [generation receipts](iso-generation.md#generation-settlement) for their
actual correction and finality rules. A posted monthly amount or an interval
receipt alone proves no external cash movement. Decide explicitly whether
S1 admits custody and transport financial cash from the same storage layer
as premiums. List omitted families even when they share storage with an
admitted source.

## What the shared read must preserve

Each product contributes through its own authorized operations. The managed
backend composes the results. Keep exact native references and revisions
through every drill-down. P47 adds no obligation registry, cash table,
new role or parallel document store.

| Measure | Counting rule |
| --- | --- |
| Determined | Sum accepted signed contributions, including corrections. Keep provisional and final evidence distinct. Grouping bills or statements add nothing. For fixed crude the native invoice itself supplies the obligation and its void removes it. |
| External cash | Count each observed movement once. For net payments count the header and show any correcting reversal separately with its sign. An actual refund needs its own evidence. For superseding payments resolve one revision per native payment identity. Show cash in and out separately. |
| Applied | Attribute signed amounts to the claims they discharge. For a movement they sum to its amount. For a non-cash discharge they sum to zero. Use this measure when filtering by trade or book and label it explicitly. |
| Open | Use the native outstanding balance or reconcile determined less signed applications at the source's discharge level. Retain overpayments, disputes and unresolved amounts. A money-date filter on movements cannot discard the opening balance. |

Positive amounts flow to the booking legal entity, negative amounts from it.
Keep booked direction alongside signed contributions. A positive correction
can reduce a payable. Group by exact currency revision and direction, preserving
native rounding. Show a net only under an explicit applicable election.
Settlement netting grants no credit offset. Link to economic P&L separately.

For a bilateral determination use the parties on its source trade revision.
Use the enrolled party pair for cross-trade payments, the clearing broker
for variation margin and premiums, and the respective executing or clearing
broker for commissions. Unknown parties remain unknown. Show the obligation's
due date or instant, the movement's paid instant, business effectiveness and
publication knowledge separately. Keep pure calendar dates date-only.

Retain one resolved business time, knowledge cutoff, policy selection and
query across keyset pages. Select the latest payment revision known at the
cutoff **before** applying the paid-time filter. Preserve append-only reversals
as separate movements. A current correction cannot change an earlier knowledge
view. Recheck current workspace membership, settlement read permission and
required native reader rights on every page, detail and export. Refuse access
when authority is insufficient. Historical contexts are read-only.

Report coverage for the requested scope, including unsupported families,
missing party or amount evidence and unassessed commissions. Label partial
totals. Above the declared workload bound, refuse the read. Compute totals
across all matching records on the server. A filtered page, a partial result
or an inaccessible contributor cannot establish an available credit amount
or a complete book reconciliation.

## Independent synthetic checks

Use a single exact USD revision in the examples below. These are expected
results for future tests. They select no live terms or conventions.

### One movement, two swap obligations

Two enrolled trades owe −300 and +420 at the same due instant. Record a
+120 receipt under their explicit payment-netting agreement. Later repair
the applications without changing cash, then reverse the repaired recording.

| Event | Movement | Change applied to A / B | Open A / B after event |
| --- | ---: | ---: | ---: |
| Before receipt | 0 | 0 / 0 | −300 / +420 |
| Record | +120 | −300 / +420 | 0 / 0 |
| Repair | 0 | +40 / −40 | −40 / +40 |
| Reverse | −120 | +260 / −380 | −300 / +420 |

Immediately after repair the counterparty view shows +120 received once.
A filter on B shows +380 applied. Neither the payment's native child rows
nor the repair adds a receipt. After reversal the recorded +120 and its
correcting −120 net to zero. This correction gives no evidence of a bank
refund. A query restricted to the reversal day still recovers both original
open items. Repeat with a zero-net discharge of −40 and +40 and verify two
applications with no change in external cash.

### A revised receipt moves to a later date

A +200 variation-margin claim against a clearing broker has a recorded +100
allocation paid on 10 January. A later publication replaces that allocation
with +120 paid on 12 January. Both publications are known by 15 January.

| Business view | Knowledge | Counted receipt | Open |
| --- | --- | ---: | ---: |
| End of 11 January | After first publication, before correction | 100 | 100 |
| End of 11 January | 15 January | 0 | 200 |
| End of 12 January | 15 January | 120 | 80 |

No view counts 220. The original allocation remains inspectable. A missing
commission assessment alongside it contributes a coverage gap with no amount.

### Aging and the handoff from delivery

For a synthetic aging test explicitly select calendar days in the contractual
clock, due day current, then 1–30 and 31–60 days overdue. An unpaid +90 due
1 January with +30 applied on 10 January contributes +60 to the first overdue
bucket on 31 January and +60 to the second on 1 February. A separate −20
payable stays separate. Require the selected policy, exact due evidence and
clock before assigning a bucket. No time zone comes from the viewer.

For gas, map each final daily contribution through its binding, payment slot
and gas day to the native payment occurrence. Two fully determined days of
+60 and +40 in one complete occurrence leave +100 open before a bill.
Issuing the [monthly bill](gas-monthly-bills.md) and counterparty invoice
still leaves +100. A +70 application leaves +30. A later −6 contribution
for the first day leaves +24 on that occurrence. Retain its own due instant
and adjustment evidence. If the occurrence has several due dates, require
explicit allocation evidence before aging the residual by date.

Repeat with day two undetermined. Show only +60 determined and mark coverage
partial. A selected credit policy may eventually admit a separate evidenced
estimate for day two, with explicit replacement at determination. Never insert
that estimate into determined cash. A second binding using the same slot
must retain its own occurrence.

## From review to correction

Use the existing Settlements workspace with shared paged tables. Let the
officer filter for missing evidence, overdue items, mismatches, disputes
or unapplied amounts where supported. Selecting a row opens the source,
due terms, applications, revisions and permitted actions without losing
scope. Manual and assistant entry points share the same backend checks.

- **P46 D.** For each supported document, preview explicit allocations and
  commit the complete group atomically against current source revisions.
  Identify external cash by source, reference and observed instant. Replays
  return the first result. Repeated facts under fresh requests add nothing.
  Reject conflicting reuse, stale previews, broken conservation and partial
  group reversals. On-account cash and allocation priorities require explicit
  policies.
- **P46 E.** Reuse the [document register](document-register.md) for received
  evidence when its invoice links are qualified. Compare expected and received
  amounts per line and direction. A mismatch remains visible until reviewed.
  Record disposition, reason and evidence. A dispute changes no determination.
  Corrections go through the source ledger. P47 S3 follows a working manual
  path and separate approval of document input to a provider.
- **F7/F8.** Match each fixed crude purchase by receipt, sale by dispatch and
  freight supplier line by service claim. A second copy of an invoice cannot
  create a second liability. Trace recognition, AP/AR and settlement to the
  same occurrence through [matching and repair](accounting-close.md).
  An internal journal cannot settle an invoice.

Keep remittance approval, document replacement, payment recording and posting
distinct. Broader product invoicing, broker matching under P47 S4, bank
dispatch, tax and financial close retain separate qualification gates.
