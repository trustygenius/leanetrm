# Counterparty credit

**Proposed design.** A credit officer needs to explain how much a trading
partner owes, how much an open position would cost to replace, which limits
apply, and what would change if the desk booked a trade now. The
[delivery plan](credit-plan.md) describes when each answer becomes available.
[Shared settlements](shared-settlements-plan.md) comes first. No monetary
limit, model, new permission or booking rule takes effect through this design.
All amounts, profiles and decisions below are synthetic acceptance examples.

## Existing controls and the first consumer

The [bilateral desk](gas-facility-desk.md#set-up-a-bilateral-desk) retains
agreements and product clearances for a legal entity and counterparty.
Booking and commercial amendments check the applicable agreement and credit
decision. A hold or expiry blocks admission. D440 preserves the earlier
admission for a qualifying book or memo change. These decisions and their
history survive. An approval carries no implied credit amount.

The proposed first consumer is a credit officer reviewing **current** exposure
on bilateral fixed-for-floating financial swaps across the trading books of
one legal entity. The officer can trace an increase to a new position, a
revaluation, a determination or a failed collection. The desk can later
preview a proposed change against exactly this population. A fully cleared
position, a broker balance and a bilateral trade can involve different obligors.
A common cash screen does not make them eligible for the same line.

| Stage | Question the desk can ask | Required evidence |
| --- | --- | --- |
| C1 | Which limits govern this party today? | Approved line terms, group memberships, review dates and authority |
| C2 | How much is used, and why did it change? | Complete trade population, lifecycle values, open items, prior assessment and coverage |
| C3 | Can this booking proceed now? | Before and after assessments, concurrent commitments, binding limits, clearance and any exception |
| C4 | Which offsets and security can reduce this measure? | Reviewed eligibility, specific membership, settled balances, encumbrances and remaining capacity |
| C5 | How might exposure evolve? | A qualified horizon, market and default models, future cash and collateral conventions, independent numerical evidence |

The [margin workbench](margin-adapters.md) assesses specific margin methods.
It remains separate from a counterparty limit. Exchange assessments, bid
constraints, futures variation margin, a counterparty's rating and an issued
net statement each answer different questions. None supplies credit headroom.

## C1 · Ownership, limits and review

### What a limit covers

Keep the legal entity taking risk distinct from the party owing performance,
its parent group, a guarantor and a settlement intermediary. Reference the
existing exact party revisions and executed agreement evidence. A name, shared
address, matching hierarchy label or common parent cannot authorize an offset.
Retain identity across a rename. A change of obligor requires evidence of the
contractual transition and its effect on outstanding items. Refuse ambiguous
ownership. A new counterparty on the latest trade revision cannot acquire old
claims by implication.

Proposed records have a named consumer at each stage. Each relationship below
uses typed, exact-version foreign keys within the catalog. Human references
and evidence digests help identify a record but cannot establish a relationship.

| Record | Information retained with the revision |
| --- | --- |
| Credit population | Risk-owning entity, parties, trading books, covered products and purposes, applicable agreements, explicit exclusions, activation period and coverage proof |
| Group membership | Member and parent identities, roll-up purpose, effective interval, review and evidence. Groups aggregate risk without transferring debt or creating guarantees |
| Review | Party or group, internal grade or sourced rating, scale and source version, evidence date, reviewer, review due date, withdrawal and effect of expiry |
| Limit | Stable line, owner, subject, leaf or aggregate scope, control purpose, exact currency revision, amount, measure and policy versions, effective interval, status and approval |
| Exposure policy | Product-specific valuation and cash partition, timing, staleness, numerical and rounding policy, aggregation units, allowed mitigants, coverage rules and action at each threshold |
| Decision | Proposed terms, predecessor, reason, proposer, independent reviewer, authority and effective and recorded times. Retain refusals and withdrawals |
| Assessment | C2 population and input revisions, per-source contributions, all applicable lines, totals, exceptions, calculation version, business time and knowledge cutoff |
| Admission | C3 reviewed action, before and after evidence, reservation or exception consumed, outcome and exact resulting trade revision when accepted |

Use the implementation's existing publication and knowledge contracts. Make
a change a new revision. A draft never displaces an approved revision. A
withdrawal, suspension, expiry or hold cannot resurrect an older approval.
Select the applicable revision under an explicit effective and knowledge
rule before testing eligibility. Conflicting selections refuse. A backdated
decision can change a later restatement without rewriting an earlier result.

The first proposed profile assigns each party to one leaf and one parent in
a single hierarchy, with no overlapping parent memberships or cycles. Apply
a half-open effective interval, including its start and excluding its end.
Require a reviewed, dated move between groups with complete coverage on both
sides of the change. Include surviving balances in the new assessment under
the selected attribution rule. Retain the former assessment. A group change
also invalidates affected pending previews. Multiple parents, ownership
percentages and split limits need separate rules.

For a party line, include every covered book and agreement of that party. For
a group line, include every member, even one with only overdue cash or unused
capacity. Discover the population from authorized business records independently
of the rows the user selected. Include amendments, matured trades with surviving
cash and any pending commitments. Test absence of a new member as well as the
continued presence of existing ones. A label such as “all counterparties” needs
an actual completeness check.

### Decisions on limits

A credit analyst proposes the scope, amount, review terms and evidence.
An authorized second person approves the exact revision or returns it with
a reason. A change of amount, rating dependency, membership, measure or
expiry needs a new review. A rating is evidence. A limit formula driven by
ratings would require a separately approved mapping, handling of withdrawals
and missing or conflicting ratings, and replacement rules. The first profile
uses explicitly approved amounts and no rating-derived calculation.

A zero amount is a real constraint. A missing required line, unresolved
membership, expired required review, inactive approval or unknown currency
prevents affirmative admission. Show available evidence and reasons to an
authorized officer even when headroom cannot be stated. Do not imply an
unlimited line. A party clearance can still bar a trade with available credit.

For a simple example, party A uses USD 3.6m of 5m and party B uses USD 2.9m
of 4m. Both roll to a single USD 7m line. Group usage is 6.5m. A's own spare
capacity is 1.4m, but a further 0.6m at A takes the group 0.1m over its line.
The group and party rows count the same positions for different tests. Never
sum the rows. Only present a single binding headroom when a unit of the proposed
change consumes one unit of each compatible limit. Evaluate unlike controls
separately.

## C2 · Measuring current exposure

### First proposed calculation profile

The example selects one exact USD revision, an explicit valuation context,
one legal entity and all of its books in a defined bilateral swap population.
Admit matching fixed and floating periods with an exact pairing and a retained
binding. Require a complete, eligible set of input marks, fixings and discount
factors under the chosen close and freshness policies. Both sides of each pair
must still be valued or both must have completed the transition to accepted
determinations. Refuse a mixed pair, missing period, unsupported amendment or
unvalued source for a complete result. Record the cause.

The example uses the following deliberate choices.

* **Unsettled market value.** Use signed remaining PV of undetermined periods
  combined within a single trade. Take the positive part once per trade.
  Do not offset trades. A negative value remains visible alongside the charge.
* **Determined obligations.** Use positive outstanding contractual face at
  the native discharge grain, including amounts due later. For swaps the
  grain is the determination contribution. Retain payable balances separately.
  A separate negative correction cannot extinguish an original receivable
  until the native ledger records an eligible application. Show the correction
  and its own due instant.
* **Offsets and protection.** Select gross treatment across trades, no
  credit for collateral or guarantees and no currency conversion. The policy
  describes an unmitigated measure. It never assumes missing evidence proves
  zero collateral under a secured policy.
* **Precision.** Preserve native monetary rounding. For the example retain
  exact supported decimal values through comparison, without rounding a
  positive PV down to displayed cents. No tolerance. Equality with a limit
  is full use. A further positive increment breaches it. A display format
  cannot decide eligibility.

For each swap use the inherited Instrument and Side PV path and the selected
[settlement-aware valuation](swap-settlement.md). Retain the exact evidence
that separates determined and undetermined occurrences. Quantity and direction
have already been applied. Use the signed reconciliation below at the same
business instant, cutoff, currency, discount and numerical policy.

```text
remaining PV = undetermined PV + outstanding determined PV
market charge = sum over trades of max(undetermined PV, 0)
cash charge = sum over native contributions of max(outstanding face, 0)
current exposure = market charge + cash charge
headroom before reservations = approved limit − current exposure
```

The signed identity must hold before taking positive parts. If the native
valuation cannot prove the split, return incomplete. Never subtract nominal
cash from discounted PV or floor the entire trade before reconciling it.
The market charge measures replacement under this specific policy. It is
neither the face of every future payment nor an amount inferred from a
notional, a sensitivity, a booking price or a hedge.

### Trace one obligation through its life

A synthetic trade has an undetermined future pair worth +30. Another pair
already has accepted contributions of +120 and −80. Both are future dated
with an illustrative discount factor of 0.95. The native remaining PV is
30 + 114 − 76 = 68. The determined portion is +38. The credit report shows
30 of market exposure, 120 of receivables, 80 payable and **150 used**.
The 38 has already been removed from market exposure. Neither the signed
face of 40 nor remaining PV of 68 is a substitute for the gross charge.

At the common due instant the determined amounts carry at face. Assume
an independently valued future pair still worth 30 at each observation.
Consider the following successive accepted facts.

| Event | Open receipt | Open payable magnitude | Market charge | Used |
| --- | ---: | ---: | ---: | ---: |
| Original determinations | 120 | 80 | 30 | 150 |
| Receipt of 50 allocated to the positive contribution | 70 | 80 | 30 | 100 |
| Reversal restoring that exact allocation | 120 | 80 | 30 | 150 |
| Eligible recorded net settlement of +40 discharging +120 and −80 | 0 | 0 | 30 | 30 |
| Reversal of that settlement and both applications | 120 | 80 | 30 | 150 |

The discounted reconciliation applies before the due instant. All payments
meet their native eligibility terms. A payment agreement or
a proposed net amount alone changes none of the open balances.

With a [cross-trade payment](cross-trade-swap-netting.md) discharging +90
and −60 on two other trades, external cash is +30. The gross cash charge
falls by 90. The payment header moves cash once. Gross applications explain
the reductions. A zero-net discharge can reduce exposure without moving cash.
An allocation repair can move exposure between claims without changing bank
cash. A corrected payment, a reversal and an actual refund each follow the
native source's distinct rules.

### Open items, documents and physical delivery

Use the [settlement read and open items](plan.md#settlements-view-d507)
at the same cutoff. Each product proves its own overlap between valuation,
determined obligations, documents and paid amounts. Keep the economic owner
and the native identity even where a document is later replaced or a book
changes. The following categories explain the included amount.

| Category | Treatment and evidence |
| --- | --- |
| Undetermined | Covered once in the eligible valuation. An undetermined item has no determined amount, even when a forecast exists |
| Determined and outstanding | Native balance after accepted applications and reversals. A document may identify billed and unbilled portions only where the source proves that split |
| Overdue or disputed | A subset or flag on the same outstanding amount. Use the elected aging rule and native due time. The example retains disputed amounts in full |
| Paid or otherwise discharged | Remove only the covered amount at the effective time of the accepted application. A remittance instruction, an unallocated receipt and a payment promise release no line |
| Posted in accounting | A separate view of the same claim. An accrual, journal or transfer from unbilled to billed receivables adds no commercial exposure |

Swaps need no invoice to be outstanding. Where a source lacks document
coverage, report documentation as unavailable. Do not classify that absence
as an unbilled physical delivery. When a superseding payment revision exists,
select the revision known at the cutoff before testing its paid instant.
For a reversing ledger retain both events. Never recalculate open balances
from rendered statement totals.

The first proposed physical extension admits a fixed-price gas sale with
final daily determinations under the [gas billing contract](gas-cash-billing.md).
Each day follows its governing revision, binding, slot and native payment
occurrence. Reconcile all days and corrections of the occurrence with its
applications. Distinguish the [monthly bill](gas-monthly-bills.md) from the
[issued counterparty document](settlement-documents.md). Require explicit
evidence for the portion covered by each document. A payment against a mixed
occurrence cannot be attributed to an invoice by arbitrary ordering. Refuse
an unsupported split, and withhold a measure that requires it.

For example, one fully determined, unpaid occurrence of USD 1,100,000 has
no issued counterparty invoice. Issuing one covering the whole amount moves
1,100,000 from unbilled to billed. Exposure is unchanged. An allocated
receipt of 400,000 leaves 700,000. A customer challenge against 50,000 flags
part of that 700,000. Passing the due date ages the balance. Neither event
changes the charge. A later revision replacing the receipt with
300,000 leaves 800,000 once visible under the native payment rules.

A metered day awaiting determination needs its own qualified valuation,
quantity, price and finality policy. It must leave that valuation exactly
once as it enters the determination population. Partial occurrence balances
remain visible as partial. Without complete coverage of both the delivered
and residual contract for that trade, withhold the full exposure and any
dependent admission. Support for swaps does not enroll gas, crude, LNG,
power or any cleared account. A later commodity must prove the partition
through its own product module under the [extension guide](physical-lifecycle-extension-guide.md).

### Monitoring and explanation

Record per limit the exposure, amount reserved, available amount, excess
and state. Keep negative headroom visible. Calculate utilization only for
a strictly positive limit. Show a zero line and its excess in money. Do not
divide by zero. A threshold can be informational, require review or prohibit
an action only under its explicit rule. A breach resulting from a mark,
payment reversal, expired protection, reduced limit or group transfer is a
fact. It cannot invalidate a valid historical booking or suppress an incoming
market or settlement fact.

Compare two retained assessments at their own coordinates. Identify new and
exited members, changes in market values, transfers to determinations, cash
applications, corrections, policy or hierarchy changes and later-known
evidence. For a signed value of 100 crossing to −20 the change in its positive
charge is −100. A 120 movement in signed PV is a different measure. Attribute
nonlinear changes only under a declared ordering and compare recomputed totals
after every step. Expose unexplained differences. Do not force a balancing
allocation or describe movement between incompatible policies as market P&L.

A new excess opens a case against the exact limit and offending assessment.
Link subsequent observations, acknowledgements, owner, review deadline,
approved actions and closure evidence. A continuing breach updates the same
episode. A new breach after resolution gets its own identity. An acknowledgement
does not restore capacity. Close only against a fresh, complete assessment
that shows no excess under the terms then in force. Increasing a limit from
100 to 102 still leaves an excess of 3 on usage of 105.
Missing or stale inputs leave the case open with a coverage warning.
A restatement must identify the earlier
assessment it revises and must not replay old alerts as new live incidents.

## C3 · Admission, reservations and exceptions

### From a ticket to a booked trade

1. **Preview.** Resolve the ticket, revision to replace if any, current
   agreements, individual clearance and the complete affected credit scopes.
   Value the existing population and a hypothetical population containing the
   proposed change under the same immutable market and calculation context.
   A preview consumes no limit.
2. **Compare.** Substitute a replacement revision once. Keep obligations
   that survive the change. Re-evaluate all affected limits, including both
   sides of a move. Pin the exact proposal, membership, policy, authority
   and source heads, and the next eligibility boundary. A new reference,
   quote, correction or additional member can invalidate a review even when
   the proposed amount appears unchanged.
3. **Reserve if elected.** The synthetic admission profile requires a
   short-lived reservation before booking. Bind it to one request, proposal,
   applicant, scope and explicit server expiry. Serialize competing reservations
   and bookings on the same affected scopes. Revalidate the population,
   authority, decision, clock and capacity on every applicable line under
   that protection. Claim any approved exception exclusively for this
   reservation and commit all holds and the receipt together or none.
   Reserve only increases. A hypothetical reduction releases nothing
   until booked. At most one outstanding replacement may claim a given trade
   predecessor. An alternative without reservations would need its own
   atomic check and booking contract.
4. **Book.** Under a common serialization boundary revalidate the exact
   current authorities, inputs, time window and available capacity. Remove
   only the proposal's own reservation from the comparison. Require the
   reviewed payload and its still-valid decision. Consume the reservation
   and any single-use exception atomically with the native booking, evidence
   and first outcome. A failed transaction cannot spend the line or leave a
   booked trade without its credit decision.
5. **Resolve.** Return the exact booking receipt on a permitted retry.
   Cancellation or expiry releases only the unapplied reservation once.
   Withhold stale reservations from consumption. Keep their capacity charged
   until explicitly released, replaced atomically or expired. A cancelled
   or expired reservation ends the linked exception in the example profile.
   Another request cannot reclaim it. A lost response
   is reconciled by request identity before a fresh attempt.

For each affected line let B and A be exposure before and after the proposed
action, L the approved amount, and R the sum of other live reservations
for this line. Use the same rule for each parent and applicable sublimit.

```text
increment = A − B
new reservation = max(increment, 0)
available for this action = L − B − R
post-booking headroom = L − A − R
```

The first profile requires nonnegative post-booking headroom on every line
unless a valid exception expressly permits a measured excess. A reduction
that still leaves a breach therefore needs review. No blanket permission for
a transaction labelled risk reducing. A proposed trade can have zero current
exposure and material future risk. Label that boundary on every decision.
A required tenor, notional or future-risk control missing from the assessment
blocks its use for admission.

**Race example.** With USD 60 free, two concurrent traders both preview a
USD 40 increase. Only one reservation can succeed. The second sees 20 free
and needs 20 more. On booking the winner, used rises by 40 and reserved
falls by 40. Available stays 20. On expiry without booking, available returns
to 60 assuming no other changes. A stale preview never reserves or books
by itself.

**Amendment example.** An existing contribution of 45 becomes 70, with 15
of separately surviving receivables. The two assessments are 60 and 85.
Reserve 25. A second attempt against the same predecessor cannot spend the
same replacement twice. If the amendment instead reduces the contribution
to 20, the released 25 is available only after commit.

The additive reservation example requires independent increments. It
excludes interacting offsets and shared protection that could change when
two proposals compose. Such a profile needs a joint hypothetical evaluation
or explicitly exclusive scope before admission. An estimate of incremental
use can never replace the full check at commit.

### Consistency and overrides

All writers that can alter the assessment must participate in invalidation.
Serialize conflicting admissions across books, parent lines, pending
reservations and credit populations. Protect the population itself against
new members. Checking timestamps on existing rows cannot detect an inserted
trade. Use the native publication and authorization fences, a canonical lock
order shared with native operations and version checks on each dependency.
Finalize once under those fences. A change between preview and commit
requires a fresh assessment. A clock crossing an expiry, activation, due or
market freshness boundary also invalidates an affected decision without a
row change. At exact reservation expiry the right to book has ended.

Decisions cannot bypass the booked product's own guards. D440 still governs
carried commercial admissions. A memo-only change cannot create a fresh
reservation. Moving a trade among books must preserve scope completeness.
If a proposed enrollment would give an unguarded writer power to change
a monetary limit population, withhold activation until that path is covered.
A late settlement or meter correction remains admissible under native rules
and may trigger a new breach. A trade change cannot disguise itself as a
correction to a source fact.

An officer can request a single-use exception identifying the exact proposed
trade, affected limits, maximum excess on each, rationale, evidence, expiry
and escalation authority. A distinct authorized reviewer must approve the
same payload. The decision authorizes only the specified excess. It cannot
repair incomplete coverage, waive a hold or expired clearance, reinstate an
agreement, authorize an unsupported product, or confer data access. A
different group excess needs its own decision. Usage and any breach remain
visible after booking. A durable increase in capacity requires a new line
revision. Declined, expired, superseded and consumed exceptions retain history.

## C4 · Netting and credit protection

[Margin and collateral](cross-trade-netting-margin-design.md) owns margin
sets, call calculations, disputes and settled transfers. Credit consumes the
resulting evidence under its own approved policy. Reuse the same reviewed
movements. A second ledger of collateral or margin calls would permit a
single receipt to be recognized twice.

### Eligibility before arithmetic

Record distinct eligibility for payment netting, collateral exposure netting
and default close-out netting. For each supported credit offset require the
exact legal parties and capacities, assessed agreement and amendments,
covered transactions and obligations, currencies, applicable circumstances,
dated legal review, exclusions, expiry and review authority. Evidence
supports a decision within its stated scope. Software cannot infer an
enforceability decision from terms or counterparties. Missing required
evidence blocks that measure. No silent switch to a different policy.

For a separately qualified example where a single eligible credit set covers
signed replacements +90 and −60, the positive aggregate is 30. Under the
gross rule it is 90. A payment-netting agreement by itself leaves it 90.
If identical trades belong to distinct sets the payable in one cannot
reduce the positive in the other. Prove complete, disjoint membership at
each offset step. A position may be visible in several risk reports but
cannot be deducted twice within one measure.

| Form of protection | Required evidence before any reduction |
| --- | --- |
| Cash collateral | Agreement, direction, eligible balance by currency and custody account, settled applications, valuation date, restrictions, haircut and allocation |
| Securities | Title or eligible rights, quantity, custody, accepted price, FX, valuation clock, haircut, issuer concentration and encumbrances |
| Letter of credit | Verified issuer, beneficiary, covered obligations, terms, currency, remaining draw capacity, expiry and latest presentation time |
| Guarantee | Guarantor, scope, seniority, residual cap, effective dates, assessment, claim terms and linked guarantor concentration |

A requested call, disputed transfer or promised guarantee cannot reduce an
exposure as settled cash. Segregated initial margin, posted collateral and
collateral held require distinct treatment. A posted balance can itself give
rise to an exposure. Exclude unsupported cases until that treatment is
specified. Protect the capacity of shared security across recipients and
agreements. Record each allocation, release, return, expiry, draw or reduction
against the predecessor. A realized draw must reconcile the new cash and
any release of the protection it consumed.

### Extended synthetic case

The following example depends on separately qualified physical delivery and
collateral. All amounts are USD. An exact agreement covers the named claims,
without cross-trade offsets. Settled, unrestricted USD cash held for those
claims is valued at par with an explicit zero haircut. It is allocated once
to this one party, capped at eligible positive exposure. There are no other
reservations, guarantees, posted balances or uses of that cash.

| Exposure component | Amount |
| --- | ---: |
| Positive replacement of still-open periods | 3,200,000 |
| Delivered, determined and unbilled | 1,100,000 |
| Separate outstanding invoiced receivables | 800,000 |
| Gross exposure | 5,100,000 |
| Eligible protection applied | 1,500,000 |
| Unsecured exposure | 3,600,000 |
| Approved unsecured limit | 5,000,000 |
| Available | 1,400,000 |

A proposed additional positive replacement of 1,800,000 increases unsecured
exposure to 5,400,000. With protection unchanged the excess is **400,000**.
If the 1,500,000 were only a pending call, usage before the trade would
already exceed the limit by 100,000. If a separate gross line applies,
test 5,100,000 and 6,900,000 against that line. An unsecured limit cannot
stand in for it.

## C5 · Future exposure and concentration

Start with a reproducible profile of current exposure by group, obligor,
product, maturity, currency and protection provider. Use each dimension as
an alternate view of the same measure. A guarantee can move concentration to
its issuer even when unsecured exposure to the original obligor falls.
Report wrong-way or correlated exposure only under a qualified model.

For potential future exposure define the exact horizon grid, scenario set,
probabilities, calibration, model and implementation versions, random source
and reproducibility policy, quantile convention, lifecycle progression,
payment timing, collateral lag, margin period and treatment of default.
Reprice through the existing scenario and product contracts. Track each
path's remaining value, surviving cash and settled collateral. Apply eligible
netting and protection within a path before calculating distribution measures.
Incomplete paths invalidate the requested statistic unless a separately
qualified policy explicitly addresses them. Keep stress losses and potential
future exposure distinct.

For example, four equal-weight unsecured outcomes of 0, 10, 40 and 90 at
one horizon have a mean of 35. With the smallest value whose cumulative
probability reaches 75%, the quantile is 40. This checks the convention
only. An exposure quantile is not a credit valuation adjustment. That
adjustment needs an independently qualified default and recovery model,
discounting, joint dependence, timing and integration over expected exposure.
It must never silently change the instrument's PV, credit line or accounting
entries. Require separate approval before using a model for binding decisions.

## Evidence, access and operation across all stages

### Scope and time

Resolve business time and the certified knowledge cutoff once. Carry both
through membership, current and historical trade bindings, native applications,
market and fixing selection, limits, eligibility assessments and each page of
detail. D375 selects the close known in force for the requested session and
day. Record the source-specific valid time, money date and receipt time.
A correction to an earlier date is absent before its knowledge receipt.
Use current authority throughout. A later restatement and an original retained
decision need distinct identities. Historical views cannot authorize a booking.

For example, a uniquely eligible USD 80 determination is due and unpaid at
an assessment time of 16:00. An application of 30 effective at 15:00 becomes
known at 17:00. For that same business time, the figure is 80 at a 16:30
knowledge cutoff and 50 at 17:30. With independently valued undetermined
replacement of 120, usage changes from 200 to 170. This is a later-known
application. The earlier admission retains its own evidence.

Persist the context, selection and numerical policies, complete membership,
typed source references, amounts, omissions, decisions and authorized
provenance required to reconstruct an assessment. Retain exact per-currency
totals. Do not translate to a user's display currency. Wider coverage needs
its own pinned FX source, quote and conversion path, timing, treatment of
weekends and stale rates, rounding order and allocation reconciliation.
Matching currency codes alone cannot resolve different reference revisions.

### Authority and failures

Separate permission to read exposure, read underlying sources, maintain
reviews, propose or approve limits, book trades, adjudicate exceptions,
manage protection and export evidence. Existing clearance authority grants
none of these new operations implicitly. Preserve the recorded role-conflict
controls of D651 and D652. These checks distinguish accounts. A reason
recorded for holding conflicting roles cannot satisfy a second-person
approval. Before enabling C1 approval or C3 exceptions, qualify an identity
policy that resolves the proposer and reviewer, including delegations, to
distinct accountable people. Require current evidence at execution.
Refuse unresolved identity, another login of the same person, a service
acting alone or an expired delegation.

The first profile requires complete source authority to see a numeric limit
calculation. Withheld records must not leak through partial totals, counts,
drill-downs or differences between two narrowed reads. A restricted trader
needs a separately authorized decision-only operation before a service may
evaluate a wider population on the trader's behalf. Define the permissible
result, policy against repeated probing and review channel first. Without
that authorization, refuse. Never calculate headroom from just visible rows.

| Condition | Proposed response |
| --- | --- |
| Missing policy, incompatible terms or ambiguous obligor | Identify the missing selection to the authorized resolver. Withhold the affected measure |
| Unpriced trade, incomplete cash, missing evidence or stale source | Mark coverage incomplete, show authorized exceptions and prevent a binding decision |
| No access, revoked authority or incomplete delegation | Refuse without leaking protected details. Recheck on reads, pages, exports, execution and replay |
| Changed evidence, population or expiry during review | Reject the stale review, retain the earlier evidence and require a new preview |
| Complete assessment over limit | Show the excess to the authorized reviewer. Use the approved escalation path and retain the decision |
| Timeout, cancellation or exceeded work bound | Report unavailability. Never publish a truncated aggregate or substitute a previous result as current |

For writes, follow D238. Bind operation identity to the authenticated actor,
normalized request and scope. Return the same first outcome to an authorized
retry. Refuse changed reuse. Repeating an identical business fact with a new
request returns its existing record. Distinct commitments require distinct
business identities even if amounts coincide. Changed terms, applications
and evidence retain their own predecessor, effective time, reason and
certified knowledge. Protect commit and result publication against revocation.
A background run rechecks authority and input validity before publication.

### Work at the desk

Use a shared filterable table of limits and exposures with paged exceptions,
stable scope, currency, effective time, cutoff and freshness. Selecting a
limit shows member contributions, position and invoice evidence, reservations,
protected amounts, excess and the bridge to the previous result. Keep
negative headroom and incomplete coverage visible. Narrowing the list must
never narrow an admission. Drill through to the native trade or Settlements
for corrections. A credit officer cannot mark an invoice paid from this view.

Show a trader the approved level of detail on the ticket before submission.
An exception queue preserves the requested action and exact evidence for a
reviewer. Show the outcome after reconnection without repeating the effect.
The managed backend owns totals, eligibility and action availability.
Interactive, import, job and authorized assistant paths use the same operations.
An assistant may propose a change under explicit delegation. It cannot act
as the independent reviewer. Retained proposals need fresh authority on
approval and execution.

### Rollout boundary

Reconcile the current line population, native cash and retained valuations
on a populated synthetic upgrade before enabling monetary admission. Preserve
historical decisions, unassigned legacy parties and existing clearances
without inventing limits. Require explicit resolution of uncovered trades,
missing evidence, unguarded mutation paths and incompatible group membership.
Keep a read-only comparison phase distinct from enforcement. Disabling an
enforced policy must never silently return a covered booking to clearance-only
admission. Transition, recovery, role grants, capacity and independent review
are delivery gates in the [credit plan](credit-plan.md).
