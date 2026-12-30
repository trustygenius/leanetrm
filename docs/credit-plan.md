# Counterparty credit delivery and acceptance

**Planned under [D653](decisions.md#d653--shared-settlements-before-credit-and-financial-close).**
Start with [shared settlements](shared-settlements-plan.md).
The first credit deliverable is a statement a credit officer can reconcile
for one legal entity and its bilateral swap counterparties. The officer
should be able to explain the amount used, what changed, which limit binds
and which evidence is missing. A later increment uses that statement at
trade entry.

The [credit design](counterparty-credit.md) describes the proposed rules.
Today the [bilateral desk](gas-facility-desk.md#set-up-a-bilateral-desk)
checks product clearance. The [margin workbench](margin-adapters.md)
offers estimates for particular methods. Neither calculates portfolio
headroom. No C1–C5 gate below is implemented or qualified. The examples
specify synthetic tests only. No production limit or risk policy follows
from the delivery order.

## What to build first

| Milestone | Dependency | Evidence the next consumer may rely on |
| --- | --- | --- |
| Cash across products | [P47 S0 and S1](plan.md#settlements-view-d507) | Reconciled cash and applications by exact currency for the selected broker and swap sources. S0 records selections and review before implementation. |
| Open balances | P46 C on the same reads | Independent reconciliation of the covered swaps from obligation to open item, including past-due amounts, reversals and zero-net discharge. Include items with no movement in the date range. |
| C1 and C2 | Those first two milestones, a selected population and approved test terms | A complete, explainable current assessment for fixed-for-floating bilateral swaps. Compare it with the native ledgers without blocking trades. |
| First physical extension | P47 S2 and P46 C on qualified gas sources, plus proof of residual valuation | Trace delivered claims across billing and cash. Leave other products explicitly outside the scope. |
| C3 | Qualified C2 population and every admission path under control | An enforced decision for that population only. Reconcile the first deployment against its read-only predecessor. |
| C4 | Current exposure and independently qualified rights or protection | Explain gross and unsecured amounts separately. Requalify C3 for interacting offsets before enforcing a secured limit. |
| C5 | Named decisions, complete supported lifecycle and reproducible inputs | Separate evidence for each model, horizon and use. A current exposure report alone cannot qualify future exposure. |

The [front-to-back order](plan.md#shared-settlements-first) schedules
[F7 and F8](crude-parcel-plan.md) before binding credit checks and financial
close before advanced credit work. Credit does not need a posted journal to
recognize a claim. Accounting does not need a credit approval to recognize
an incurred liability. A swap-only release has no dependency on a gas or crude
posting engine. Each new consumer keeps its own completeness test.

## Selections before implementation

Record choices in the owning contract with independent examples before
coding the affected increment. A reviewed synthetic profile can qualify a
workflow. Activation for a real population requires its own explicit terms,
approval and evidence. Missing or conflicting selections block the affected
operation.

| When | Decision to record | First proposed exercise |
| --- | --- | --- |
| Before C1 | Risk owner, parties, covered books and products, hierarchy, review authority and interval boundaries | One entity, two trading books, two obligors under one parent. Each party has one monetary line plus the common parent constraint. |
| Before C2 | Native valuation and settlement partition, freshness clock, day and session, exact currency, rounding, comparison, aging and breach rules | One USD revision. Positive undetermined value per trade, positive open face by contribution, no inter-trade offsets, currency conversion or mitigation. The due day is current in the aging example. |
| Before physical admission | Which delivery sources, degree of finality, evidence of invoice coverage, allocation to due dates and remaining value | A fixed-price gas sale with complete final determinations. Keep days awaiting determination incomplete until separately qualified. |
| Before C3 | Enforcement perimeter, decision disclosure, reservation lifecycle, threshold behavior, exception authority and escalation | Require full evidence access, a single-use reservation with explicit expiry and a final atomic check. Any required control that the profile cannot measure prevents activation. |
| Before C4 | Scope and currency of each eligible offset, legal review, custody, valuation and allocation | Compare two expressly eligible replacements with the gross case, then test settled USD support with no haircut under an explicit example election. |
| Before C5 | Business use, market, credit and collateral models, qualification dataset, numerical error policy and validators | Start with a small discrete distribution that can be evaluated independently. Require separate evidence for any larger model. |

## C1 · Credit administration

1. Map existing legal entity, party, agreement and book revisions to a
   declared population. Reconcile all agreements and surviving claims to
   that map. Provide a queue for unmatched identities, expired reviews and
   unresolved parents. A parent roll-up creates no right of set-off.
2. Add dated reviews and proposed line revisions. Show the prior and proposed
   amount, scope, basis, effective period, reason and evidence side by side.
   Require a different authorized person to approve. Show the approver
   the exact effect of a hierarchy move on both populations.
3. Read the history at two knowledge cutoffs. Preserve earlier assignments
   through renames, changes, expiry and withdrawal. Keep existing clearance
   decisions intact. Do not generate monetary lines from them.

**Exit.** A reviewer can reconstruct the authority, scope and terms of every
active line and identify missing coverage. C1 shows approved terms only.
No amount is labelled available until C2 proves usage.

## C2 · Current exposure and breach monitoring

Start with both legal-entity books, including matured swaps with unpaid
balances. Independently enumerate all relevant trades and outstanding items.
Classify each native contribution exactly once, then reconcile signed
remaining PV before applying any positive-part rule. Preserve the distinction
between a determination due later and a receipt applied today. Prove the
[swap lifecycle](swap-settlement.md) and [payment-netting](cross-trade-swap-netting.md)
examples against the native reads.

Give the officer three views of the same retained assessment.

| View | Question | Required drill-down |
| --- | --- | --- |
| Limit utilization | Where is capacity tight or unknown? | Party, parent, limit basis and currency, exposure, reservations when applicable, signed headroom, as-of time and coverage |
| Change since review | Why did the figure move? | New activity, valuation changes, transitions to determined cash, applications, corrections and membership changes. Identify unexplained differences. |
| Exceptions | Who owns the next action? | Missing evidence, breach history, unresolved amount, responsible reviewer, due time, acknowledgement, disposition and supporting assessment |

An officer can investigate a gap without seeing an invented zero. A complete
recalculation can close a breach. Unavailable input cannot. Repeating an
assessment under the same identity creates no duplicate case or notification.
Treat the visible exception queue as the first delivery. External notifications
need an explicit recipient, delivery authority and retry policy.

**Exit.** Every figure reconciles to exact sources. A denied, unpriced,
unmapped or stale required member prevents use of the result as available
credit. A later gas increment passes the separate physical cases before
joining a limit. Reconcile the expanded population again.

## C3 · Pre-trade control

Begin with a read-only preview. The comparison must include a whole proposed
trade or amendment, its predecessor and every affected party and group.
Show current and prospective usage, the binding constraint and the reason for
any refusal to an authorized reviewer. Label the measure as current exposure.
An at-market swap can consume zero on that measure while carrying substantial
future risk. No institution should infer coverage of a required potential
exposure or tenor limit from this preview.

Then put the reviewed decision at the native write boundary. Include imported,
interactive and delegated commands. A scheduled execution must have explicit
authority and a current decision. Exercise competing admissions from separate
sessions against different books sharing the parent. Test a lost response
after commit and a crash before commit. Verify the native trade, consumed
reservation, exception and result agree after recovery.

**Exit.** Every covered admission consumes capacity at most once. Read-only
previews, rejected proposals and expired approvals cannot create trades.
Clearance, agreement and source checks still apply. A control failure leaves
the trade unbooked. Native settlements and corrections remain recordable even
when they increase a breach.

## C4 · Credit support and netting

Qualify one type of protection at a time with the
[margin and collateral workflow](cross-trade-netting-margin-plan.md).
First prove exactly which trades can be offset on default. Next reconcile
settled collateral movements and encumbrances. Add guarantees and letters of
credit only with evidence of coverage, available capacity, competing uses and
issuer concentration. Record cash received on a draw through its owning
ledger, then reconcile any change in covered claims and residual protection.

**Exit.** From either a claim or an item of support a reviewer can identify
each allocation, its term, remaining capacity and effect on every affected
line. A change to one shared item invalidates all dependent decisions. A gross
control continues to apply alongside any unsecured control.

## C5 · Future exposure and valuation adjustments

Introduce concentration and scenario reports for a stated decision first.
For potential future exposure, retain the path-level valuation, lifecycle
events, netting sets, protection and observations at each selected horizon.
For a credit valuation adjustment require an independent example with explicit
default probabilities, recovery, discounting and dependence. Reconcile each
time interval and the total separately. A limit policy incorporating a new
measure requires a new approval and admission tests.

**Exit.** Repeated runs with pinned inputs reproduce the approved result
under its declared numerical policy. Document model limits, data quality,
independent validation and permissible uses. None of these reports changes a
booked trade, margin call, journal or line by itself.

## Acceptance cases

These are expected outcomes for future tests. They have yet to run against
an implementation.
Cases are independent. Unless a row changes the inputs, the synthetic cases
use the selections above, exact USD amounts, no other positions or security,
a complete authorized read and an approved comparison at full precision.
An over-limit action needs an explicit exception. The first tests should
exercise the business operations used by the desk, with expected values
derived independently of the implementation.

### Administration and coverage

| Case | Exercise | Expected result |
| --- | --- | --- |
| CR01 | Upgrade a populated book with approved, held and expired product clearances. | All earlier outcomes and references survive. No new monetary line exists. Coverage gaps prevent enforcement. |
| CR02 | Propose raising an approved limit from 100 to 130. Try a second login of the proposer, delegation back to the proposer, stale delegation, unknown identity and a service alone. Repeat for exception approval. | Refuse every attempt. Keep 100 in force. Require independent proof of a distinct authorized person approving the unchanged terms before activating either workflow. |
| CR03 | A limit of 100 ends exactly when a successor of 70 takes effect. A subsequent suspension covers the assessment instant. | Read 100 before the boundary and 70 at it before suspension. Once the suspension is effective and known, neither line supplies capacity. |
| CR04 | Move A from G to H effective 1 June, recorded 4 June, carrying 25 of unpaid claims under an explicit current-group attribution rule. | At 2 June business time the 3 June cutoff places 25 in G. The 5 June cutoff places 25 in H. Count it once in each view. Keep the original decision. |
| CR05 | Overlap two parents, form a cycle, omit a required review or supply two conflicting currency references. | Refuse each invalid selection separately. No guessed parent, rating or fallback currency. |
| CR06 | A zero line has 5 in use. Remove the line in a separate fixture. | First show an excess of 5 with no utilization percentage. In the second case show missing terms and withhold headroom. |

### Current exposure and reconciliation

| Case | Exercise | Expected result |
| --- | --- | --- |
| CR07 | Two trades have undetermined values +55 and −35. The same pair also has a payment-netting agreement. | Signed PV is 20. Gross market charge remains 55. The agreement creates no exposure offset. |
| CR08 | An undetermined pair contributes 30. Determinations +120 and −80 have factor 0.95. | Remaining signed PV is 68 including 38 determined PV. Usage is 150. Retain the 80 payable separately. |
| CR09 | Undetermined value 120 and an 80 receivable. A 30 receipt effective at 15:00 becomes known at 17:00 on the same day, all times UTC. | For 16:00 business time, usage at the 16:30 cutoff is 200 and at the 17:30 cutoff is 170. The original result remains reproducible. |
| CR10 | Apply the repaired payment in the [shared example](shared-settlements-plan.md#one-movement-two-swap-obligations). No remaining market value. | Cash charge moves 420 → 0 → 40 → 420. External receipts net of reversals move 0 → 120 → 120 → 0. |
| CR11 | Discharge +40 and −40 on two qualifying trades with zero external cash. Reverse the whole group. | Exposure falls by 40 then returns. No external transfer occurs in either direction. |
| CR12 | A matured swap has an unpaid +90 and a distinct −10 correction. No application has been accepted. | Under this gross policy usage stays 90. Retain the −10 separately at its own due instant. Maturity removes neither item. |
| CR13 | A uses 3.6m of 5m and B uses 2.9m of 4m. Parent limit is 7m. Preview another 0.6m for A. | A has 0.8m left after the proposal. Group usage would be 7.1m, an excess of 0.1m. |
| CR14 | Remove a required price, exceed its approved age, leave a swap pair half determined or omit the second book. | Each case withholds complete usage and headroom. A partial settlement subtotal cannot supply the missing figure. |
| CR15 | A fully determined gas occurrence totals 100. Issue the bill and covering invoice, apply 70, then accept a −6 change on that occurrence. | Usage is 100 before and after issue, 30 after cash and 24 after correction. Posting a journal adds nothing. Require evidence to split the residual by due date. |
| CR16 | Withhold one of two gas days worth 60 and 40. Later publish the second determination. | Show 60 as partial with no full headroom, then 100 once all other required inputs are complete. No estimate remains in the determined population. |
| CR17 | Invoice 1.1m of delivered claims. Receive 0.4m, dispute 0.05m and later replace the receipt with 0.3m. | Issuing changes classification only. The dispute flags part of the 0.7m open. The known replacement leaves 0.8m. Earlier cutoffs retain 0.7m. |
| CR18 | Reprice a positive exposure from 95 to 105 against 100. Acknowledge twice, raise the line to 102, lose a mark, recover at 98 and later reach 105. | The same episode remains open through acknowledgement, the increase and missing evidence. Close only on a complete reassessment at 98. The last excess of 3 starts a new episode. |

### Admission and recovery

| Case | Exercise | Expected result |
| --- | --- | --- |
| CR19 | Two books simultaneously request 40 each against 60 of shared headroom. | At most one reservation succeeds. With one accepted, 20 remains. Booking replaces that reservation with usage, leaving 20. |
| CR20 | Amend a 45 position to 70 with 15 of surviving cash. Race another edit of the same predecessor. | Usage moves 60 → 85. Reserve only 25. At most one successor consumes that decision. A reduction releases nothing before commit. |
| CR21 | Commit at the exact reservation expiry, then retry cancellation and expiry processing. | Refuse consumption. Unused capacity becomes available once. A delayed retry cannot release a different reservation. |
| CR22 | Insert a previously absent trade or group member between review and execution. Repeat with a new mark, withdrawal or expiry without a row change. | Invalidate each affected review, even if two changes offset numerically. Require a new assessment under current authority. |
| CR23 | With usage 95 and limit 100, authorize an excess of 5 for one exact proposal raising usage to 105. Race two reservations with different request IDs against that exception. Also try a different ticket and a revised amount of 106. | One reservation at most can hold the exception. Only the reviewed action can consume it once. Retain the breach of 5. A hold or missing agreement still blocks admission. |
| CR24 | Present the same over-limit action through the ticket, import, delegated operation and any admitted scheduled path. | Same economic refusal under equal authority and evidence. No alternate writer skips admission. Deny unauthorized routes before releasing details. |
| CR25 | Interrupt before commit, lose the response after a successful retry, retry again, then reuse the request with changed terms. | First attempt leaves no partial booking. Subsequent authorized identical retries return one receipt. Changed reuse fails. One trade and one consumption exist. |
| CR26 | A reversal pushes an already booked population over limit. Then preview a reduction that would leave it over. | Preserve the reversal and trade. Open a case. Under the selected rule the still-breaching proposal needs review. |
| CR27 | Revoke a required source right between pages, before commit, during a job and before replay. | Deny each affected action including saved results. Reveal no hidden counts or differences. Neither a partial total nor an earlier entitlement authorizes a booking. |

### Protection and advanced measures

| Case | Exercise | Expected result |
| --- | --- | --- |
| CR28 | Two replacements +90 and −60 qualify for one default close-out set. Then place them in different eligible sets. | The charge is 30 together and 90 apart. An expired legal review blocks the measure that needs it. |
| CR29 | Cover 5.1m gross with 1.5m eligible cash against a 5m unsecured line. Preview +1.8m with the same security. | Current 3.6m, available 1.4m, proposed 5.4m, excess 0.4m. With only a pending call, current usage is 5.1m. |
| CR30 | An eligible security valued at 100 has a 20% haircut. Allocate 50 to A and request another 40 for B. | Capacity is 80. Only 30 remains. Reject the 40 instruction rather than silently resizing it. A return or revaluation triggers reassessment. |
| CR31 | A letter of credit capped at 100 has a settled draw of 30. A guarantee on another claim expires at the review instant. | At most 70 remains drawable. Reconcile the paid claim and draw once. No new protection from the expired guarantee. Preserve issuer history. |
| CR32 | Two proposed trades compete for the same 80 of support and each relies on 60. | The two independent previews cannot authorize 120. Require a joint reassessment or exclusive use before admission. |
| CR33 | At one horizon the four equally weighted unsecured outcomes are 0, 10, 40 and 90. | Mean 35. The smallest value reaching cumulative probability 75% is 40. A missing path blocks this profile. |
| CR34 | Two equally weighted paths give signed trade pairs (+100, −80) and (−40, +60) within one eligible set. | Each path has 20 exposure. The mean and the 75% quantile are 20. Combining separate trade quantiles gives the wrong result. |
| CR35 | Select a one-period unilateral model with fixed exposure at default 100, independent default probability 2%, recovery 40%, present-value factor 0.95 and no other payments. | Expected discounted loss is 1.14. Keep this standalone result out of the trade PV, journal and approved limit. |
| CR36 | Replay a pinned assessment after a model revision, later close and payment correction. Then request a current run. | Replay preserves the original inputs and results under current access. The new run has its own evidence. Neither replay nor restatement emits a duplicate live breach. |

## Evidence to release a phase

- Start each change with the relevant failing examples above. Add independent
  domain checks and exercise actual native operations through an isolated
  database, HTTP and the authorized desk and assistant entry points. Test
  the same business and knowledge coordinates on every path.
- For writes, include a duplicate business fact under a new request ID,
  changed reuse of an old request, competing transactions and rollback.
  Inspect both the durable facts and the visible receipt. Race grants and
  withdrawals with publication. Use deterministic barriers for race checks.
- Rehearse upgrade and restart on populated synthetic history. Reconcile
  coverage, original decisions, open items, balances and prior settlements.
  Refuse activation if an old route can still change the covered population
  outside its controls. Document recovery without silently relaxing enforcement.
- Test filter, paging, drill-down, export and return to the original scope.
  Display actual instants in the user's zone, preserve contractual dates and
  test a repeated hour. Include keyboard use, accessibility, all themes, a
  lost connection and stale evidence. Record the user workflow when built.
- Publish the assessed workload and bounds with counts of parties, groups,
  books, unique contracts, revisions, open items, scenarios, actual valuation
  work, concurrent requests, elapsed time, memory and environment. A timed-out
  read cannot issue a decision.
- Obtain independent review of numerical results, source completeness, current
  authority, knowledge time and concurrency. Record actual results and
  remaining exclusions in the owning guide. Keep qualification for one
  population separate from installation approval or wider product coverage.
