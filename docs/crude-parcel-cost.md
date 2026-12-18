# Crude parcel landed costs and late freight corrections

Status: F0 selections and review corrections are merged through PR #514.
F1–F2 merged in PR #518 (D544, migration `0492`): a pure exact cost
oracle, accepted accounting-book coverage, explicit enrollment and native dispatch
participation. F3 merged in PR #531 (D554, migration `0522`; deployment
qualification remains separate): source adoption,
native invoice-void participation, equal-total acquisition evidence repair and
retained operational cost statements. F4 late freight revisions and adjustment
bridges (D566, migration `0532`) merged in PR #554 (deployment qualification
remains separate); F5 shared workspace components and assistant parity (D573,
migrations `0536`–`0537`) merged in PR #565 (deployment qualification remains
separate); F6 operational cost-phase qualification (D599, CP01–CP26, populated
`0491`→`HEAD` upgrade preservation, live `crude_parcels` assistant E2E and CI
routing) is implemented on branch `codex/parcel-f6-20261214`, pending integration;
F7–F11 remain planned.
No live-book activation, installed financial
recognition policy, journals or production accounting qualification is claimed.
The [implementation plan](crude-parcel-plan.md) retains the selected synthetic
financial profile and its remaining qualification gates.

## F1–F2 implementation boundary (D544)

`CrudeParcelCosts` evaluates an explicitly selected complete quantity/component
manifest using project-owned `Quantity`, `Money` and `ExactMoney`. It allocates each
component by cumulative dispatch quantity, rounds ties to even in the explicitly
selected currency minor units, and differences consecutive cumulative allocations.
Reservations retain owned-stock cost. Corrections evaluate the exact predecessor
and replacement on the same quantity manifest before subtraction. Missing amounts
or unselected freight coverage produce an incomplete result with no aggregate
cost; known component allocations remain available. An evidenced zero is distinct
from missing. `Complete` describes the supplied manifest: F3 native admission
proves that it contains every pinned source/claim before accepting a determination.
No market-price lookup, source selection, persistence or posting occurs here.

The versioned `crude_parcel_cost_v1` calculation budget is 100 freight components
plus one acquisition, 10,000 dispatches and 100,000 component × (dispatch + stock)
allocation cells. Scalar quantities and amounts retain the shared exact-number
bounds. Full F2 participation reads refuse more than 10,000 visible dispatches or
4 MiB of canonical dispatch JSON; they never truncate the scope. These financial
limits do not enter native dispatch admission. The F3 and F4 boundaries below add
retained history and wire limits; F6 extends CP26 coverage and F11 will cover shared close.

Migration `0492_crude_parcel_cost_scopes.sql` introduces common `accounting.books`
and immutable `accounting.book_coverage_revisions` for this current consumer.
Coverage revision 1 pins one exact entity, trading book, USD currency revision,
standard-barrel quantity specification and the cost algorithm. Separate proposal,
acceptance and withdrawal records preserve authenticated actors, accountable humans,
delegations and publication/effective times. Reference sealing is not approval.
F7 extends these same book identities with account maps, opening and period/financial
recognition policy; the cost algorithm approval does not supply those contracts.

One existing D533 parcel enrolls one whole, unsplit, fixed-consideration owned
receipt before its first recorded dispatch. Enrollment pins the exact supply
fulfillment and receipt root, native purchase revision/book and accepted coverage.
All existing reservations must be explicitly fulfilled in its current D533 plan.
Native reservation and parcel mutation guards preserve that scope, including
unfulfilled replacement-plan lines; unsupported book/quantity/split changes refuse.
Native dispatch appends one participation row per native dispatch ID and a distinct
ordinal for each partial dispatch, plus internal book population generation. No
cost is adopted and financial status remains pending. Native writers retain their
original authority and outcomes; withdrawal of financial policy or finance access
does not block dispatch. Retried/no-op native commands append nothing.

The existing parcel detail includes a source-authorized structural projection:
receipt, quantity, trading book, constraints and an immutable constraint revision.
A known enrollment also constrains edits of earlier operating dates; its effective
instant and `activeAtRead` distinguish that retained edit constraint from financial
enrollment active at the selected business time. A cutoff before enrollment sees
none. Future-known constraints require current access to their pinned native sources.
Approval, withdrawal and later costs never change this constraint revision. The UI
shows these facts within the existing detail; it adds no finance screen.

The session API under `/api/crude/parcels/cost-scope/` provides `coverage`, `read`,
`preview`, `record` and `status`. Closed commands are `propose_book`, `accept_book`,
`withdraw_book` and `enroll`; callers never supply actor/delegator identities.
An approver reads the exact proposal through `coverage` before accepting it.
`ReadParcelCosts` is required with the explicit operation capability
`ProposeAccountingPolicy`, `ApproveAccountingPolicy` or `EnrollParcelCosts`.
No existing role receives these permissions automatically. Unassigned human
role templates separate `parcel_cost_operator`, `accounting_policy_editor` and
`accounting_policy_approver`. These human trade-reader roles also hold
`ReadPhysical`, `ReadRecInventory` and `ReadGasOwnedHoldings`, following D444/D460
so a mixed-asset book remains readable. They gain no physical or inventory setup,
recording or booking capability. The unassigned, agent-only `parcel_cost_agent` role
supports host-managed delegation; it grants no native amendment, booking or access
administration. Delegators require their own explicit `CreateDelegations` grant.
It is not added to the in-product assistant operating-role/tool registry. Policy approval requires
both different actors and different enabled accountable humans; explicit one-hop
agents are supported, services and shared-human self-approval are refused.
Recovery checks current authority against the original plan and delegation and
returns the immutable first outcome, with UTC-canonical effective instants.

These are session API operations, not new `/api/v1` bearer-token or in-product
assistant tools. Consolidated financial UI and equivalent assistant operations
remain F5/F11 work. The 2021 native lifecycle fixture supplements F1's independent
100,000-barrel numerical oracle; the complete selected 2026 opening/financial-close
fixture remains a later accounting qualification, not an inferred fiscal default.

The requested next increment adds landed costs and late freight corrections to
one existing crude parcel, allocating costs between dispatched sales and remaining
owned stock. PR #490 merged D533's parcel identity, measurement, allocations and
native fulfillment as migration 0485; PR #485 is closed as superseded. Reuse
[that implemented contract](crude-parcels-and-measurement.md) and its native
receipt/title/reservation/dispatch/invoice relationships. Do not introduce another
parcel master, quantity pool or physical ledger. Broader
[parcel/cargo requirements](parcel-cargo-accounting.md) remain intended scope.

## F3 source adoption and statements (D554)

Migration `0522_crude_parcel_cost_sources.sql` (merged in PR #531) adds accepted cost determinations
over the existing enrolled receipt. `adopt_acquisition` explicitly selects either
the full owned receipt's fixed goods-only terms or its exact active acquisition
invoice. The invoice replaces evidence for the same acquisition component; its
total must equal the receipt-derived amount, direction, currency and coverage.
Optional handling fees, ambiguous/all-in purchase terms and caller-valued
acquisition amounts are outside this contract.

`adopt_freight` selects incurred inbound claim lines or an evidenced `no_freight`
election. Each line pins an exact supplier revision, the explicit `service_vendor`
role, service interval, owner's separate liability, documentary line and estimate
or actual amount. A document revision does not make the same supplier/document/line
eligible for a second actual charge. Initial freight totals are admitted here;
replacing them and reporting adjustment bridges are implemented in F4 below.

The database resolves the complete authorized quantity/source manifest and checks
every cumulative allocation independently of the managed calculator. Source
membership, the determination, dispatch/stock allocations and the authenticated
request receipt commit together. Initial adoption after an uncosted dispatch uses
that dispatch's original ordinal. `record_determination` assesses later movement
explicitly; retrying an older adoption returns its first outcome. Missing acquisition
or unselected freight leaves the aggregate cost unknown, including on a retained
incomplete statement.

Native acquisition invoice issue and void append typed book participation under
native authority, including history that predates enrollment. They invalidate
affected cost evidence even when the replacement money is equal. Payment reversal
alone preserves acquisition cost. A permitted native void retains its existing
payment/order checks; it never reads financial approval or cost history to decide
whether the operator can record the native fact. An explicit equal-total evidence
repair names its predecessor. Receipt re-adoption requires no active acquisition
invoice or unresolved matching discrepancy. A later reissue or void makes the
repair stale; recovering its request never reactivates old evidence.

`retain_statement` retains an existing determination without publishing another
cost or clearing pending work. The statement pins source membership, quantities,
exact profile/currency, engine/rounding, effective time and the certified source
knowledge cutoff; accepted-source and statement publication times remain separate.
Retained reads authorize the original plan and sources at the requested cutoff
under current authority. A current transaction's later writes cannot enter an
earlier certified read. Preview writes no financial facts or command receipts.

The existing session API gains `assessment` and `statement` reads; `preview`,
`record` and `status` support the four F3 commands. Writes additionally require
`RecordParcelCosts`. New unassigned `parcel_cost_recorder` and agent-only
`parcel_cost_recorder_agent` roles opt into that capability; existing F2 role
holders receive no extra authority. No financial screen or in-product assistant
tool is added. F5/F11 will integrate these operations into the consolidated shared
workflows, with presentation-only TypeScript.

The supported F3 envelope is 100 freight claims, 10,000 dispatches, 100,000
component × (dispatch + stock) cells, 20,000 relevant native events, 10,000
acquisition evidence revisions, 20,000 determinations and 10,000 statements per
enrollment. Canonical source input is bounded to 4 MiB, command requests and whole
HTTP preview/record envelopes to 256 KiB, and complete API responses to 16 MiB.
Limits refuse without truncation or partial financial writes. Native physical and
cash facts remain admissible under their own limits when finance is pending.

This delivers operational landed costs and immutable S1 evidence. It creates no
AP/accrual open item, journal, COGS posting, payment, fiscal close or production-book
activation. F7–F10 own those separately selected contracts; an acquisition evidence
repair does not establish accounting reconciliation or book completeness.

## F4 late freight revisions and adjustment bridges (D566)

Migration `0532_crude_parcel_freight_corrections.sql` (merged on `master` in
PR #554; deployment qualification remains separate) adds reviewed replacement freight
revisions and immutable adjustment bridges over existing F3 freight claims.
Existing F3 revision-1 rows remain unchanged without invented cause, reason or
document-date values (D541); `accounting.crude_freight_revisions` gains nullable
`cause`, `reason` and `document_date` columns constrained to linear predecessor
chains (`previous_id IS DISTINCT FROM id`), plus immutable FORCE-RLS tables
`accounting.crude_freight_adjustments` and
`accounting.crude_freight_adjustment_allocations`.

The closed `revise_freight` command runs on the existing session
`/api/crude/parcels/cost-scope/preview`, `record` and `status` endpoints under
`ReadParcelCosts` + `RecordParcelCosts` and complete current source authority
(with no automatic role grants or new UI screens). Each revision names its exact
`claimId`, current `previousRevisionId`, `expectedHeadId`, `sourceVersion`, pinned
currency, nonnegative minor-unit replacement `amount`, non-empty `reason`,
document identity (`documentKey`, `documentRevision`, `lineKey`) and closed
`(cause, state)` transition:

- `estimate -> estimate`: `cause = estimate_revision`, `documentDate = null`.
- `estimate -> actual`: `cause = actualization`, exact calendar `YYYY-MM-DD` `documentDate`.
- `actual -> actual`: `cause = actual_correction`, exact calendar `YYYY-MM-DD` `documentDate`.

Actual-to-estimate regression refuses `crude_cost_predecessor`; duplicate actual
`(supplier_id, document_key, line_key)` across claims, parcels or document
revisions refuses `crude_cost_source_reuse`; non-current predecessor or moved
source/dispatch heads refuse `crude_cost_stale`; claim-set changes or `no_freight`
parcels refuse `crude_cost_coverage`; invalid dates, negative/excess-precision
amounts or unsupported backdating before the parcel cost/movement head refuse
without partial writes.

Managed `CrudeParcelCosts.ExplainFreightCorrection` / `CorrectFreight` and SQL
`accounting.crude_freight_adjustment_result` independently evaluate predecessor
and replacement totals over one complete current dispatch manifest using
cumulative currency minor-unit ties-to-even rounding and subtract predecessor from
replacement. Increases, decreases (including full reduction to zero), unchanged-
amount actualization (zero monetary delta with updated source version invalidating
stale reviews) and mixed-sign penny-rounding adjustments all commit atomically
with the new revision, determination, allocations and authenticated request receipt.
On incomplete parcels (missing acquisition), freight adjustments remain recorded
while aggregate parcel/dispatch totals stay `null`.

Retained statements (`retain_statement` / `statement`) expose both the
determination's own `freightAdjustment` (if any) and the ordered cumulative
`freightAdjustments` history through that statement's effective and knowledge
cutoff; earlier retained statements (such as S0 and S1) remain immutable.
Cross-parcel statement reads refuse `403 crude_cost_source`, commit-time source
authority is verified immediately before returning reads, and `operation_id`
conflict checks run only after authorization so unauthorized callers cannot probe
accepted request IDs.

The F4 envelope caps lifetime accepted freight revisions at 10,000 total across
all claims per enrollment (counting initial estimate/actual and unchanged-amount
actualization; retries, semantic no-ops and rollbacks consume no capacity) and
refuses any complete retained statement payload exceeding the 16 MiB wire bound
atomically before commit (`crude_cost_budget`). Native dispatch remains decoupled
from financial heads and budgets; a later-known dispatch with an earlier effective
date than a freight revision still commits its native participation and is bridged
prospectively by `record_determination`. F4 creates no AP/accrual open item,
journal, COGS posting, fiscal-period reclassification or production-book
activation.

## F5 shared workspace components and assistant parity (D573)

Migrations `0536_crude_parcel_cost_workspace.sql` (`-- module: crude`) and
`0537_crude_parcels_assistant_page.sql` (`-- module: core`), merged on `master`
in PR #565 (deployment qualification remains separate), deliver operational
landed costs inside the shared **Scheduling → Crude → Receipts & dispatches →
Parcels & movements** workspace and bind the `crude_parcels` page to the
existing assistant operation framework without adding a separate crude-only
finance application, parallel inventory screen or new automatic role grants.

- **Workspace read endpoint (`POST /api/crude/parcels/cost-scope/workspace`).**
  Backed by `SECURITY DEFINER` `security.read_crude_cost_workspace(uuid, uuid)`
  (`openetrm_security_owner`, `search_path=pg_catalog`, `TimeZone='UTC'`,
  revoked from `PUBLIC`, granted to `openetrm_runtime`). Requires
  `ReadParcelCosts`, catalog-scoped authority (`security.trading_access`) and
  exact `(context_id, known_at, trading_as_of)` cutoffs (D375). Returns
  catalog-scoped write `capabilities`, human-named accounting book coverages
  with independent human/delegated-agent `canAccept` checks, choice catalogs
  (legal entities, trading books, currencies with display codes, 60°F standard
  volume specifications, service-vendor counterparties), `enrollmentCandidate`
  matching the exact `0492` eligibility gates, human dispatch/trade references
  (`TR-...`), invoice currency display codes, `determinationCount` (omitting
  unbounded determination arrays), and bounded latest-200 retained statements
  and freight adjustment bridges with explicit totals and `hasMore` indicators.
- **Presentation-only shared UI (`web/src/crude-parcel-costs-view.ts`,
  `web/src/crude-parcel-costs-model.ts`).** Embedded directly inside
  `web/src/crude-parcels-view.ts` using `web/src/data-grid.ts`, DOM-mounted
  `zonedInput` pickers (preserving DST repeated-hour offset selection and
  explicit **Use current time**), live user-zone refresh (`displayExactInstant`,
  `displayPaymentDate`), plain domain labels and collapsible **Audit & technical
  details** disclosures for UUIDs and SHA-256 source manifest digests. Every
  editable form starts blank without silent defaults, previews against the
  managed backend before recording, invalidates stale previews on input/select/
  timezone/context/epoch changes, clears reviewed payloads on fresh known
  rejections, and retains actor-scoped uncertain write payloads in
  `PendingCommand` (`openetrm.crude.parcel.costs.request.<identity>`) for
  server-status lookup and exact-`operationId` retry across browser reloads.
  Reload recovery preserves the original working operating-date context when
  checking status or retrying after a working-date switch, while historical
  cutoff mode disables both **Check status** and **Retry same request** (since
  the session carries a retained historical context) and remains strictly
  read-only without leaking post-cutoff statements. Native operators without
  `ReadParcelCosts` never render the cost panel, issue zero `/cost-scope/`
  calls, see only structural parcel constraints, and are not trapped by hidden
  pending state if `ReadParcelCosts` is revoked.
- **Operating-date `crude_parcels` assistant parity (`0537`).**
  `PageReports`, `AssistantOperations`, `AssistantWorkspace` and
  `0537_crude_parcels_assistant_page.sql` (SHA-256/owner/COLLATE-"C"-ACL
  guarded over `0528`'s `composite_page_report_valid`,
  `pin_installation_instructions`, `resolve_turn_context` and `pin_turn`)
  admit operating-date `crude_parcels` composite page reports (`businessDate` +
  optional `parcelId`) while refusing undated or close/frame-mixed reports.
  Native parcel directory/detail reads and explicit-permission cost-scope
  reads/previews/proposals reuse the exact HTTP/SQL contracts; read-only
  `ReadParcelCosts` users are never offered `cost-scope/preview` or
  `cost-scope/record` proposals, and write proposals enforce exact per-command
  permissions (`ProposeAccountingPolicy`, `ApproveAccountingPolicy`,
  `EnrollParcelCosts`, `RecordParcelCosts`).

## F6 operational cost-phase qualification (D599)

Implemented on branch `codex/parcel-f6-20261214` (pending integration; no new
database migrations), F6 qualifies the complete F1–F5 operational landed-cost
phase across CP01–CP26 and wires it into repository CI routing without claiming
F7–F11 back-office accounting, accruals, AP/AR matching, journals, financial
close or production-book activation:

- **Full CP01–CP26 direct SQL, live HTTP, concurrency, UI and assistant
  qualification (`tools/crude_parcel_cost_f6_qualification.py`,
  `tools/check_crude_parcel_cost_f6.py`, `tools/check_crude_parcel_cost_assistant.py`,
  `tests/browser/crude-parcel-costs-flow.mjs`).** Covers CP01 pre-dispatch
  reserved-vs-available stock retention (`100,000 / 75,000 / 25,000 bbl`,
  `7,100,000 USD` owned stock) and CP15 `record_determination` in the live
  browser; CP09 partial-receipt/handling-fee/wrong-currency refusals; CP10
  zero-downstream fulfilled receipt non-correctability, duplicate enrollment,
  second freight coverage and non-disclosure equivalence across native invoice
  voiding/replay/status (`editor` without `ReadParcelCosts`); CP11 post-S1 plan
  isolation and pre-retention statement replay refusal; CP12 concurrent native
  dispatches preserving reservation bounds and contiguous ordinals; CP14
  partial-source visibility/revocation hiding and >200 statement pagination cap;
  CP17/CP18/CP19/CP20/CP21/CP22/CP23/CP25 direct SQL and live HTTP invariants
  (including managed `CrudeReceiptCash.AllocateInvoice` signed-cash parity);
  CP26 100-claim lifetime cap with exact retry, semantic no-op, failed-revision
  rollback and native dispatch/void bounded pending participation at the 20,000-
  determination ceiling; and live dated `crude_parcels` assistant E2E (dated
  turns, undated/framed refusals, approval-gated `retain_statement` + retry,
  historical cutoff read-only, native `editor` non-disclosure and `risk`
  `RecordParcelCosts` `access_denied` refusal).
- **Documented CP24 and CP10 structural boundaries (no schema rewrite).**
  - *CP24 `stateVersion` vs. `constraintRevision` boundary:* `0485`'s
    `trading.crude_parcel_state_version` intentionally excludes
    `trading.crude_parcel_cost_enrollments` so pre-existing determinations keep
    their exact `sourceVersion` manifest digest across upgrades (D541).
    Enrolling a parcel advances `costStructure.constraintRevision` (`null` →
    `enrollmentId`), and `0492` structural triggers refuse any incompatible
    pre-enrollment proposal (`422 crude_cost_structure`), while compatible
    pre-enrollment proposals remain governed by `expectedStateVersion`
    (`409 crude_parcel_stale` when outdated).
  - *CP10 supplier-revision reuse enforcement:* actual freight-line reuse
    across new supplier or document revisions is enforced directly by the
    unique partial index `crude_freight_revisions_actual_doc_key_uidx` on
    `(catalog_id, supplier_id, document_key, line_key) WHERE state = 'actual'`
    (independent of `supplier_revision` and `document_revision`).
- **Full populated `0491`→`HEAD` upgrade preservation
  (`tools/crude_parcel_cost_f6_upgrade.py`, `tools/check_crude_parcel_cost_upgrade.py`).**
  Populates a disposable PostgreSQL 19 database at migration `0491` with D533
  parcels (including attested API MPMS 11.1 measurement, governing selection,
  splits and fulfillments), fixed-price crude receipts/reservations/dispatches/
  invoices and indexed crude histories; applies every migration `0492..HEAD`;
  and verifies unchanged rows in the selected parcel, trade ledger, schedule
  and publication tables (via `pg_tables` discovery), zero automatic cost enrollment, empty `accounting.*`
  tables, intact D533 command replay and intact pre-upgrade knowledge-cutoff
  reads.
- **UI reload-recovery and historical-cutoff fixes (`web/src/crude-parcel-costs-view.ts`).**
  Preserves `savedBody.context` for working-mode status/retry recovery after
  switching operating dates, disables both **Check status** and **Retry same
  request** in historical cutoff mode (matching `OperationalBusinessContext.Select()`),
  and preserves a pending request when the operator returns to current
  knowledge. An unapplied header also locks both actions. Withdrawing
  accounting coverage closes new statement retention while existing
  statements remain readable under current authority. The browser flow
  exercises **Record cost determination** after dispatch.
- **CI routing and ownership (`tools/check_all.py`, `tests/test_check_all.py`,
  `tests/test_ci_impact.py`, `docs/module-ownership.json`).** Registers
  `tools/check_crude_parcel_cost_f6.py` in the `physical` CI group alongside
  `tools/check_crude_parcel_costs.py` and locks crude cost path routing in
  `tests/test_ci_impact.py`.

F6 completes operational cost-phase qualification only; F7–F11 shared
back-office accounting, accruals, AP/AR matching, journals, inventory
measurement and financial close remain subsequent work.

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
reasons. F2 implements it in the existing source detail; F5 (D573, PR #565)
exposes the equivalent typed agent read on the `crude_parcels` page (with F11
extending consolidated cross-asset settlement and close workflows). There is no
extra enrollment screen or finance permission for native operators.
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
