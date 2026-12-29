# Crude and liquids physical parcels, scheduling, and custody measurement

Status: merged on `master` (PR #490, D533, migration `0485_crude_parcels_and_measurement.sql`). Deployment qualification is separate.

This document defines the implemented Slice 1 contract for independent physical crude and liquids parcels across marine and landborne transport modes, API MPMS Ch. 11.1-2004 (Addendum 2, 2019) / ASTM D1250 and direct-certified 60°F custody measurements, explicit load/discharge discrepancy tracking, parcel splitting, and many-to-many trade and owned-inventory allocations.

## 1. Boundary and relationship to existing crude workflows

Existing per-trade crude lifecycle workflows ([physical crude booking](physical-crude.md), [delivery-to-cash operations](physical-crude-operations.md), and [indexed crude cash](indexed-crude-cash.md)) retain their authoritative receipt lots, title acceptance, dispatches, and cash ledgers. Optional fixed-price receipt and reservation fulfillment links are described below.

Slice 1 adds an independent physical movement layer under **Scheduling → Crude → Receipts & dispatches → Parcels & movements** (`facilities-crude`, second tab `crude-parcels`, profile `crude_parcel_movement_v1`):

- **Physical parcel identity** (`trading.crude_parcels`): exists independently of any single trade and supports six explicit transport modes (`marine_vessel`, `inland_barge`, `pipeline`, `rail`, `truck`, `tank_transfer`), one owner legal entity revision, one exact `ref_data.crude_grades` 60°F standard-volume specification, and explicit `origin` and `destination` foreign keys to `ref_data.crude_delivery_points` (equal for single-terminal / in-tank transfers, or distinct for point-to-point movements).
- **Scheduling stages** (`trading.crude_parcel_stages`): immutable monotonic stage revisions (`planned` → `nominated` → `scheduled` → `in_transit` → `actualized`, or explicit terminal `cancelled` only when active splits and allocations are zero). Each stage records an explicit UTC lifting/delivery interval (`lifting_from < lifting_to`), positive planned standard volume, carrier/voyage/batch reference, optional explicit `discrepancy_tolerance_percent`, and operational evidence.
- **Parcel splits** (`trading.crude_parcel_splits`): carves a positive volume out of an active parent parcel into an independent child parcel carrying `parent_parcel_id` and `parent_split_id`. Parent historical stage and measurement records remain immutable; split-out volume is deducted from the parent's net allocatable supply and disposition capacity (`net_capacity = governing_quantity - total_split_out`). The child's initial stage is its immutable carved entitlement: later planned or governing quantities cannot exceed the exact parent split. An overage measurement can be recorded as evidence, but cannot be adopted as governing capacity without a separately supported reconciliation policy.
- **Multi-role custody measurements** (`trading.crude_parcel_measurements`): immutable revision chains per `(parcel_id, role, ticket_key)` across five custody roles (`load_shore`, `load_vessel`, `discharge_vessel`, `discharge_shore`, `in_tank_gauge`), using either `direct_certified_nsv_v1` or `api_mpms_11_1_2004_ad2_v1`.
- **Explicit governing quantity bases** (`trading.crude_parcel_governing_selections`): pins `supply` and `disposition` independently to either `planned_schedule` or an exact measurement ticket revision. Recording a new measurement never silently switches a governing basis; superseding a pinned ticket revision raises an explicit stale-governing alert (`supplyGoverningStale` / `dispositionGoverningStale`) until explicitly updated.
- **Many-to-many trade and owned-inventory allocations** (`trading.crude_parcel_allocation_plans`, `trading.crude_parcel_allocations`): complete-replacement allocation plans connecting a parcel's `origin` or `destination` custody side to one or more compatible booked crude purchases (`supply`), booked crude sales (`sale`), and/or explicit `owned_inventory` balances while conserving both parcel net capacity and combined trade contract capacity across all parcels and legacy `trading.crude_receipts` / `trading.crude_inventory_allocations`.
- **Reusable delivery behavior** (`CrudeParcelDeliveryBehavior` in `OpenEtrm.MarketData.Physical`): projects the parcel's lifting window as `DeliveryIntervalGeometry`, active load/discharge custody measurement tickets as discrete `DeliveryTransferGeometry` events, and `in_tank_gauge` tickets distinctly as stock measure `in_tank_gauge_total`, keeping interval schedules, discrete transfers, and stock balances distinct.
- **Visual custody & allocation desk** (`web/src/crude-parcels-visuals.ts`, mounted inside `web/src/crude-parcels-view.ts`): presentation-only stage progression rail, clickable parent/child split lineage strip, supply and disposition capacity/allocation stacked bars scaled from exact backend balances, grouped ECharts GOV/GSV/NSV custody volume comparison across active measurement tickets, and humanized discrepancy cards with zero client-side volume, balance or discrepancy arithmetic.

### Native receipt and sales fulfillment

`trading.crude_parcel_fulfillments` relates an exact `(plan_id, ordinal)` to a
native physical event and its source receipt through foreign keys. It is
append-only evidence, not a second title, inventory or cash ledger.

- **Parcel first:** the existing fixed-price receipt or inventory-reservation
  command accepts optional `parcelAllocations: [{planId, ordinal}]` (one or two
  distinct lines). The native operation and fulfillment commit atomically.
  Receipt acceptance still requires explicit transferred title. A receipt can
  fulfill its purchase line and, for onward delivery, its sale line. An owned-lot
  reservation fulfills a sale line; it does not transfer title.
- **Receipt first:** each parcel allocation line may select an exact
  `nativeEventId`. Supply lines adopt a current receipt; sale lines adopt a
  native owned-lot reservation or onward-delivery receipt. An owned-inventory
  balance line cannot adopt a native event. The parcel's supply fulfillment must
  identify the receipt underlying any fulfilled sale line.
- The first consumer requires the whole native event quantity to equal the
  whole parcel line quantity, with the same trade revision and compatible owner,
  grade, quantity specification and custody point. Partial fulfillment, splitting
  one receipt among parcels, and moving a fulfilled source to another parcel are
  unsupported. Every replacement plan must retain all historically fulfilled
  event/role links, with the same source receipt, trade revision and quantity.
- Combined trade use is active parcel allocations plus native quantities minus
  explicitly fulfilled overlap, counted once per role. Unlinked quantities
  continue to consume independent capacity. Unfulfilled plans may be released;
  a parcel with native fulfillment cannot release its plan. Fulfilled quantities
  therefore remain within the active plan's stage, governing and split limits.
- An adopted receipt cannot be corrected in place.
  A further qualified correction workflow is required; no automatic unlinking or
  reinterpretation is inferred. Invoicing and dispatch use the native commands.
- The existing receipt/reservation form offers authorized parcel lines. The
  parcel allocation form offers authorized existing native receipts/reservations
  and shows fulfillment status. Choices and overlap follow effective time and
  certified knowledge cutoff; link creation advances parcel state/version and
  refuses stale or backdated changes. Preview checks receipt lineage after all
  proposed links are present. Commit admission rechecks authority and lineage
  under the shared physical-operation lock.

For example, a 10,000-barrel purchase allocated to a parcel can accept its linked
10,000-barrel receipt and issue its native invoice without claiming 20,000 barrels.
A linked 4,000-barrel sale reservation retains title until native dispatch; after
dispatch, 6,000 barrels remain owned. Neither fulfillment nor invoicing creates a
second stock movement or establishes accounting capitalization.

## 2. Petroleum measurement methods (`OpenEtrm.MarketData.Crude.PetroleumMeasurement`)

No measurement parameter is silently defaulted. Missing, ambiguous, or out-of-range inputs raise a structured `petroleum_measurement_input` refusal (`HTTP 422`).

### `direct_certified_nsv_v1`
Records externally certified 60°F standard volume (`netStandardVolume > 0`, optional `grossStandardVolume` (`null` when uncertified; required `>= netStandardVolume` when `bswPercent > 0`, with exact BSW/GSV consistency check when both are provided), optional `bswPercent` in `[0, 100)`, optional `obqRobVolume >= 0`). No VCF is fabricated. When BS&W is supplied, GSV is required and
`NSV × 100 = GSV × (100 - BS&W)` must hold exactly. Managed validation uses
integer cross multiplication and the native SQL boundary uses exact numeric
arithmetic. This method selects no rounding tolerance; inconsistent certified
inputs are refused without modifying their stated values.

### `api_mpms_11_1_2004_ad2_v1`
Implements API MPMS Chapter 11.1-2004 (Addendum 1, 2007; Addendum 2, 2019) / ASTM D1250 observed-to-60°F standard volume correction:

- **Commodity groups and base 60°F density bands (kg/m³)**:
  - `crude_oil`: $[610.6, 1163.5]$ ($K_0=341.0957, K_1=0, K_2=0$)
  - `refined_products`: $[610.6, 1163.5]$ across Gasolines/Naphthas ($< 770.3520$), Transition Zone ($[770.3520, 787.5195)$), Jet/Kerosene ($[787.5195, 838.3127)$), and Fuel Oils/Diesels ($\ge 838.3127$)
  - `lubricating_oils`: $[800.9, 1163.5]$ ($K_0=0, K_1=0.34878, K_2=0$)
- **Explicit domain bounds**: exact decimal checks on observed temperature $[-58, 302]^\circ\text{F}$ ($[-50, 150]^\circ\text{C}$, ITS-90 to IPTS-68 shifted), gauge pressure $[0, 1500]\text{ psig}$ (`0` must be supplied explicitly for atmospheric tanks/vessels), BS&W $[0, 100)\%$, meter factor $[0.5, 1.5]$, VCF precision `4..8` decimal places (standard `5`, ties to even), volume precision `0..6` decimal places (ties to even).
- **Density inputs**: `api_60f`, `density_60f_kg_m3`, `relative_density_60f`, `observed_api`, or `observed_density_kg_m3`. Observed density/API inputs run per-band bracketed Newton-Raphson + bisection §11.1.6.2 inversion to 60°F (ensuring exact convergence across all six density bands including the Refined Products transition zone) with optional explicit glass hydrometer correction (`HYC`; rejected unless atmospheric `gaugePressurePsi = 0` and an observed density/API input).
- **OBQ / ROB evidence**: `grossObservedVolume` is the gross observed transferred cargo volume (already net of free water and OBQ/ROB); optional `obqRobVolume` is retained as separate auditable vessel evidence and never subtracted a second time.
- **Exact rational volume rounding**: `GSV = round(GOV * meterFactor * roundedVcf, volumeDecimalPlaces, ToEven)` and `NSV = round(GSV * (1 - bswPercent / 100), volumeDecimalPlaces, ToEven)` are computed in exact integer arithmetic (`BigInteger` / `IntegerRounding.RoundQuotient`).

## 3. Custody discrepancies and tolerance policy

`CrudeParcelLedger.Assess` computes four standard liquids custody comparisons from active ticket role totals:

1. `load_ship_vs_shore`: `load_vessel - load_shore`
2. `voyage_vessel_loss_gain`: `discharge_vessel - load_vessel`
3. `discharge_ship_vs_shore`: `discharge_shore - discharge_vessel`
4. `load_to_discharge_shore`: `discharge_shore - load_shore`

When either side is absent, the comparison state is `unassessed` (`missing_measurement_evidence`). When both sides exist and differ:
- If the parcel stage declares an explicit `discrepancyTolerancePercent`, state is `within_limit` when exact rational $|\Delta| \cdot 100 \le \text{tolerance} \cdot \text{baseline}$ (`BigInteger` cross-multiplication, avoiding 4-dp rounding bias) and `breached` otherwise. `CrudeParcelDeliveryBehavior` reports discrepancy constraints in uniform `%` units with exact rational residual (falling back from 4 dp to 6 dp or `<0%` on sub-4-dp breaches).
- If no tolerance is declared, state remains `unassessed` (`observed_variance_no_tolerance_policy`) while reporting exact signed volume and percentage deltas; no default threshold is invented.

## 4. API, authorization, bitemporal, and idempotency contracts

Endpoints under `/api/crude/parcels/`:

- `POST /api/crude/parcels/directory` (`ReadTrades` + `ReadMarketData`): filterable (literal `strpos` `search`, `transportMode`, `stage`) and paged (`page`, `pageSize <= 200`) parcel directory plus creation choices.
- `POST /api/crude/parcels/read` (`ReadTrades` + `ReadMarketData`): parcel detail, managed balances, discrepancies, `DeliveryBehavior` assessment, immutable histories, and compatible trade choices with `otherAllocatedQuantity` (omitting unauthorized unallocated terminal candidates while failing closed on unauthorized pinned trades).
- `POST /api/crude/parcels/preview` & `POST /api/crude/parcels/record` (`ReadTrades` + `ReadMarketData` + `AmendTrade`): closed-schema two-step write workflow (`create`, `stage`, `split`, `measure`, `governing`, `allocate`, `release`) using `OperationalBusinessContext` (`facility_business_date_end_utc_v1`). Preview runs inside a rolled-back `SAVEPOINT` and returns live backend API MPMS 11.1 VCF/GSV/NSV and post-change managed verification without persisting rows.
- `POST /api/crude/parcels/status` (`ReadTrades` + `ReadMarketData`): actor-private operation lookup returning `{found: false}` for both unknown IDs and other actors' IDs (zero cross-actor existence oracle) while re-checking parcel delivery-reference and linked-trade reference/setup access for owned commands.

Security and data integrity guarantees:
- API MPMS computed results require an authenticator-issued proof bound to the
  runtime backend PID, full transaction ID, catalog, context, operation, input
  body, computed result and effective instant. The trusted managed service
  calculates the result; direct runtime SQL cannot supply its own coherent but
  fabricated factors. The native command consumes the exact proof and still
  enforces arithmetic, authority, temporal and idempotency guards. Runtime and
  worker roles cannot issue or inspect proofs. UTC canonicalization makes the
  effective instant independent of connection timezone. Preview rolls proof
  consumption back with its savepoint; each issuance has a fresh identity.
  Major-version upgrade preparation classifies only the pending proof's exact
  transaction binding as ephemeral while retaining all proof rows in its full
  data-preservation witness. Unknown transaction columns remain refused.
- All nine `trading.crude_parcel*` tables are owned by `openetrm_security_owner` with `FORCE ROW LEVEL SECURITY` (`owner_access` only, zero direct runtime table access) and `guard_knowledge_receipt()` immutability triggers blocking `UPDATE` and `DELETE`.
- `security.read_crude_parcel(catalog, parcel)` exposes only the two-argument committed-facts read; `trading.read_crude_parcel_snapshot` is private (`REVOKE ALL FROM PUBLIC`).
- Writes isolate temporary context binding inside rolled-back `PZ343` subtransactions so `security.current_write_context()` stays `TRUE` through commit admission, serialize on the workspace's publication lock (D649), recheck authority before/after locking and at transaction commit (`authority_until`), verify forward-effective monotonicity (`observedAt <= effectiveAt`, cross-entity effective-time ordering), enforce closed JSON key schemas plus SQL-level measurement integrity fences, and enforce D238 idempotency (exact retry returns first outcome with `changed: false`; conflicting `operationId` returns `409`; identical semantic `fact` with a new `operationId` returns the existing visible historical fact with `changed: false`, even after correction, release or cancellation; it never reactivates that fact).
- Bidirectional triggers on `trading.crude_receipts` and `trading.crude_inventory_allocations` enforce combined trade-capacity conservation and refuse backdated legacy inserts whenever a parcel referencing the trade holds a later allocation plan or release.
- Historical views filter every parcel, stage, split, measurement, governing selection, allocation plan, competing trade allocation, and `hasFutureHeads` check by exact `(context_id, known_at, trading_as_of)` (D375, never leaking post-cutoff writes) and refuse writes (`historical_read_only`).
- The `crude_parcels` page identity is registered in `assistant.prompt_panel_scopes` (D562, migration `0528`, replacing `assistant.is_prompt_page(text)`) and, with D573 (`0537_crude_parcels_assistant_page.sql`, merged on `master` in PR #565), is a supported non-navigable operating-date workspace page in `PageReports` (`businessDate` + optional `parcelId`, refusing undated or close/frame-mixed turns). Assistant operations expose native parcel directory/detail reads and, only when `ReadParcelCosts` and the matching cost-write permissions are held, cost-scope reads, previews and user-confirmed command proposals.

## Next increment: landed costs through shared accounting close

The [cost contract](crude-parcel-cost.md) and [implementation plan](crude-parcel-plan.md)
attach costs to this existing parcel, receipt and fulfillment lineage. The accepted
direction includes evidenced acquisition/incurred-freight accruals, sale/stock
allocation and late corrections, followed by the [shared back-office and accounting
consumer](accounting-close.md) through controlled financial close. Reservations
retain stock cost; accounting recognition needs its own evidence. Shared finance
components and typed operations serve all asset classes; no separate crude
invoice/journal/close application. F0 selects the synthetic book/profile and
source-visibility/void-repair contracts; live-book activation remains separate.
D533 is the merged physical baseline; F1–F5 operational landed-cost phases (D544,
D554, D566, D573; migrations `0492`, `0522`, `0532`, `0536`–`0537`, merged through
PR #565; deployment qualification remains separate) are merged on `master`, F6
operational cost-phase qualification (D599, CP01–CP26, populated `0491`→`HEAD`
upgrade preservation, live `crude_parcels` assistant E2E and CI routing) is
implemented on branch `codex/parcel-f6-20261214` (pending integration), while F7–F11
(accruals, AP/AR, journals, COGS, inventory measurement and financial close)
remain unimplemented.

## 5. Remaining limitations (follow-on slices)

- Marine charterparties, port-call statements of facts (SOF), notice of readiness (NOR), laytime, and demurrage claims.
- Pipeline carrier cycle calendars, apportionment/proration, linefill ownership, and tariff tolls.
- Financial accounting close for parcel landed costs (accruals, AP/AR matching, COGS withdrawals, and financial ledger postings; operational landed-cost enrollment, adoption, statements, late freight adjustment bridges and shared workspace/assistant parity F1–F5 are merged under D544, D554, D566 and D573, with F6 qualification D599 on branch `codex/parcel-f6-20261214` pending integration).
- Multi-grade physical blending, tank commingling, and quality-bank differential adjustments.
- Partial native-event fulfillment, cross-parcel receipt splitting/reassignment, release or retargeting of fulfilled sources, and correction of adopted receipts.
- Automatic generation of cash invoices from parcel allocations (cash continues through native trade cash contracts).

## Cost-scope integration (D544, D554, D566 and D573 merged; D599 pending integration)

The [F1–F2 cost scope](crude-parcel-cost.md#f1f2-implementation-boundary-d544)
reuses this parcel, plan and native fulfillment. It creates no second physical
receipt or balance. Opted-in whole receipts expose retained structural constraints
inside the existing detail; native partial dispatches append pending financial
participation under native authority. Unenrolled parcels retain this document's
existing behavior. D554 (merged in PR #531) adds reviewed cost adoption, retained
statements and typed acquisition invoice/void participation; D566 (merged on
`master` in PR #554, migration `0532`) adds reviewed replacement freight revisions
and relational adjustment bridges without changing earlier statements or native
dispatch rules. D573 (merged in PR #565, migrations `0536`–`0537`) embeds the
presentation-only operational cost panel inside **Parcels & movements** for
callers holding `ReadParcelCosts` (keeping native operators without
`ReadParcelCosts` free of cost UI and `/cost-scope/` calls) and enables
operating-date `crude_parcels` assistant operations. D599 on branch
`codex/parcel-f6-20261214` (pending integration) completes F6 operational cost-phase
qualification across CP01–CP26, populated `0491`→`HEAD` upgrade preservation,
live `crude_parcels` assistant E2E and CI routing. Accounting journals and
financial close remain F7–F11 work. Financial policy approval and
withdrawal cannot change native outcomes.
