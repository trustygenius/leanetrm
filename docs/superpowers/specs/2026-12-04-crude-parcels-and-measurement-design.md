# Crude and Liquids Physical Parcels, Scheduling, Custody Measurement, and Trade Allocations (D532)

Date: 2026-12-04

Decision: D532

Migration: `0484_crude_parcels_and_measurement.sql`

Status: Implemented locally on branch `crude-parcels-and-measurement` (see [crude-parcels-and-measurement.md](../../crude-parcels-and-measurement.md) for the owning technical contract and [verification.md](../../verification.md) for local qualification); pending review and merge, not deployed.

## 1. Purpose and Scope

Existing OpenETRM crude operations (`D134`, `D136`, `D473`) record accepted receipts, reservations, dispatches, and cash invoices attached directly to a single booked crude purchase trade (`trading.crude_operational_events`). That single-trade model cannot represent physical crude and liquids logistics where one physical movement (a marine cargo, inland barge tow, pipeline batch, railcar block, truck load, or in-terminal tank transfer):

- has its own operational identity independent of any individual financial or physical trade;
- progresses through immutable scheduling stages (`planned` -> `nominated` -> `scheduled` -> `in_transit` -> `actualized`, or explicit `cancelled`);
- can be split into daughter parcels with conserved parent/child volume lineage;
- carries multiple custody measurement tickets across load, transit, and discharge (`load_shore`, `load_vessel`, `discharge_vessel`, `discharge_shore`, `in_tank_gauge`), converted from observed temperature, pressure, and density/API to 60°F standard volume via API MPMS Chapter 11.1-2004 (Addendum 2, 2019) / ASTM D1250 or recorded as externally certified 60°F NSV;
- preserves ship-vs-shore and load-vs-discharge transit variances explicitly without overwriting earlier measurements or silently guessing which figure governs settlement;
- allocates supply (many-to-many purchases) and disposition (many-to-many sales plus explicit owned inventory) while conserving both parcel capacity and combined trade contract capacity across parcels and legacy crude receipts/allocations.

### In Scope (Slice 1)
1. Independent physical parcel identity across six transport modes: `marine_vessel`, `inland_barge`, `pipeline`, `rail`, `truck`, `tank_transfer`.
2. Immutable stage revisions with explicit UTC lifting/delivery windows, planned/scheduled volume, carrier/voyage/batch reference, optional explicit discrepancy tolerance, and evidence.
3. Explicit parent-to-child parcel splits preserving immutable parent history and deducting split-out quantity from parent net allocatable capacity.
4. Managed petroleum measurement kernel (`PetroleumMeasurement`) supporting two explicit versioned methods:
   - `direct_certified_nsv_v1`: externally certified 60°F standard volume.
   - `api_mpms_11_1_2004_ad2_v1`: API MPMS Ch. 11.1-2004 (Addendum 1, 2007; Addendum 2, 2019) / ASTM D1250 temperature/pressure volume correction (`CTL`, `CPL`, `CTPL`/VCF, `GSV`, `NSV`) for `crude_oil`, `refined_products`, and `lubricating_oils`, including observed density/API iterative inversion and explicit glass hydrometer correction (`HYC`).
5. Multi-role custody measurements (`load_shore`, `load_vessel`, `discharge_vessel`, `discharge_shore`, `in_tank_gauge`), immutable ticket revisions, and managed load/discharge & ship/shore discrepancy calculation.
6. Explicit versioned governing quantity basis selection for `supply` and `disposition` independently (`planned_schedule` or an exact pinned measurement ticket revision), with explicit staleness detection when a governing ticket is later revised.
7. Complete-replacement many-to-many trade and owned-inventory allocation plans with exact FKs to `trading.crude_trade_revisions` and combined trade-capacity conservation spanning both `trading.crude_parcel_allocations` and legacy `trading.crude_receipts` / `trading.crude_inventory_allocations`.
8. `CrudeParcelDeliveryBehavior` (`DeliveryBehavior<CrudeParcelDeliveryInput>`, profile `crude_parcel_movement_v1`) exposing interval lifting windows (`DeliveryIntervalGeometry`), discrete custody transfers (`DeliveryTransferGeometry`), measures, and constraint states.
9. Additive migration `0484_crude_parcels_and_measurement.sql`, API endpoints `/api/crude/parcels/*`, and the `Parcels & movements` tab under `Scheduling -> Crude` (`facilities-crude`) using shared `renderDataGrid` tables.

### Explicitly Out of Scope (Follow-On Slices)
- Marine charterparty voyages, NOR/SOF laytime statements, and demurrage claims.
- Pipeline carrier cycle calendars, proration/apportionment, linefill, and carrier tariff tolls.
- Parcel landed-cost / COGS accounting, freight claim accrual, and inventory financial valuation.
- Multi-grade physical blending / quality-bank adjustments (each parcel has one exact `ref_data.crude_grades` identity).
- Automatic generation of cash invoices or modification of existing `trading.crude_operational_events` receipts/dispatches.
- Assistant read/write tool execution (`crude_parcels` is prompt-page admitted only and explicitly `Unsupported` in `PageReports`).

## 2. Explicit Policy & No-Silent-Defaults Contract

- **Measurement method**: Every custody ticket must declare `direct_certified_nsv_v1` or `api_mpms_11_1_2004_ad2_v1`. No implicit conversion or fallback.
- **API MPMS 11.1 inputs**: `commodityGroup`, `grossObservedVolume` (`> 0`), `observedTemperature`, `temperatureScale` (`fahrenheit` or `celsius`), `gaugePressurePsi` (`[0, 1500]`), `densityBasis` (`api_60f`, `density_60f_kg_m3`, `relative_density_60f`, `observed_api`, `observed_density_kg_m3`), `densityInput`, `glassHydrometerCorrection` (`bool`), `bswPercent` (`[0, 100)`), `meterFactor` (`[0.5, 1.5]`), `vcfDecimalPlaces` (`4..8`, standard `5`), and `volumeDecimalPlaces` (`0..6`) are all required explicitly. `0` psig, `0` BS&W, and `1` meter factor must be supplied explicitly—never defaulted.
- **OBQ / ROB evidence**: `grossObservedVolume` is the gross observed cargo volume transferred (already net of free water and OBQ/ROB). Optional `obqRobVolume` (`>= 0`) records documented vessel OBQ (at load) or ROB (at discharge) as separate auditable evidence and is never subtracted a second time.
- **Governing basis**: A parcel starts with explicit `planned_schedule` governing basis for both `supply` and `disposition`. Recording a measurement never silently switches governing quantity. The operator explicitly selects `planned_schedule` or an exact measurement revision `(role, ticket_key, measurement_id)` for `supply` and `disposition` independently. If that measurement ticket is later revised, the governing basis remains pinned to its original revision and `CrudeParcelLedger.Assess` reports a `breached` staleness constraint until explicitly updated.
- **Discrepancy tolerance**: Optional explicit `discrepancyTolerancePercent` (`>= 0`, `<= 100`) on the parcel stage. When omitted, nonzero variances are reported with exact volume/percentage delta and constraint state `unassessed` (basis `observed_variance_no_tolerance_policy`), never judged against a hidden threshold.
- **Custody point matching**: Every parcel fixes an exact `origin` and `destination` FK to `ref_data.crude_delivery_points` (they may be identical for single-terminal / in-tank transfers). Every allocation explicitly declares `custodySide` (`origin` or `destination`), and trade allocations must match the trade's exact `legal_entity_id`, `legal_entity_revision`, `(delivery_catalog_id, delivery_revision_id, commodity_code, grade_code)`, and the selected custody side's `(facility_code, custody_point_code)`.
- **Rounding**: API MPMS 11.1 VCF (`CTPL = CTL * CPL`) is rounded to `vcfDecimalPlaces` with `MidpointRounding.ToEven`. `GSV = round(GOV * meterFactor * roundedVcf, volumeDecimalPlaces, ToEven)` and `NSV = round(GSV * (1 - bswPercent / 100), volumeDecimalPlaces, ToEven)` using exact decimal arithmetic (`ExactDecimal` / `decimal`) for deterministic rounding boundaries.

## 3. API MPMS Ch. 11.1-2004 (Addendum 2, 2019) Mathematical Specification

Water density at 60°F: $\rho_{w,60} = 999.016\text{ kg/m}^3$. Standard shift constant: $\delta_{60} = 0.01374979547$, shifted base temperature $t_{60}^* = 60.0068749^\circ\text{F}$.

1. **Temperature scale conversion (ITS-90 -> IPTS-68)**:
   - Convert Celsius to Fahrenheit if needed: $t_{90,\text{F}} = t_{90,\text{C}} \times 1.8 + 32$; validate $t_{90,\text{F}} \in [-58, 302]^\circ\text{F}$.
   - $T_{90,\text{C}} = (t_{90,\text{F}} - 32) \times 5/9$, $\tau = T_{90,\text{C}} / 630$.
   - $\Delta t_{\text{C}} = \sum_{i=1}^{8} a_i \tau^i$ with $a = [-0.148759, -0.267408, 1.080760, 1.269056, -4.089591, -1.871251, 7.438081, -3.536296]$.
   - $t^* = t_{90,\text{F}} - 1.8 \cdot \Delta t_{\text{C}}$.
2. **Commodity group coefficients $(K_0, K_1, K_2)$ and valid $\rho_{60}$ (kg/m³)**:
   - `crude_oil`: $(341.0957, 0, 0)$, $\rho_{60} \in [610.6, 1163.5]$.
   - `refined_products` ($\rho_{60} \in [610.6, 1163.5]$):
     - $[610.6, 770.3520)$: $(192.4571, 0.2438, 0)$ (Gasolines / Naphthas)
     - $[770.3520, 787.5195)$: $(1489.0670, 0, -0.00186840)$ (Transition Zone)
     - $[787.5195, 838.3127)$: $(330.3010, 0, 0)$ (Jet / Kerosene)
     - $[838.3127, 1163.5]$: $(103.8720, 0.2701, 0)$ (Fuel Oils / Diesels)
   - `lubricating_oils`: $(0, 0.34878, 0)$, $\rho_{60} \in [800.9, 1163.5]$.
3. **Shifted base density $\rho^*$ and thermal expansion $\alpha_{60}$**:
   - $A = \frac{\delta_{60}}{2}((K_0/\rho_{60} + K_1)/\rho_{60} + K_2)$
   - $B = (2 K_0 + K_1 \rho_{60}) / (K_0 + (K_1 + K_2 \rho_{60})\rho_{60})$
   - $\rho^* = \rho_{60} \cdot (1 + (\exp(A(1 + 0.8 A)) - 1) / (1 + A(1 + 1.6 A) B))$
   - $\alpha_{60} = (K_0/\rho^* + K_1)/\rho^* + K_2$
4. **CTL, CPL, CTPL**:
   - $\Delta t = t^* - 60.0068749$
   - $\text{CTL} = \exp(-\alpha_{60} \Delta t (1 + 0.8 \alpha_{60}(\Delta t + \delta_{60})))$
   - $F_p = \exp(-1.99470 + 0.00013427 t^* + (793920 + 2326 t^*) / (\rho^*)^2)$
   - $\text{CPL} = 1 / (1 - 10^{-5} F_p P)$ (refuse if denominator $\le 0$)
   - $\text{CTPL} = \text{CTL} \times \text{CPL}$
5. **Observed density/API inversion (§11.1.6.2)**:
   - Convert observed °API to observed density: $\rho_{\text{obs}} = 999.016 \times 141.5 / (131.5 + \text{API}_{\text{obs}})$.
   - If `glassHydrometerCorrection` is `true`, multiply $\rho_{\text{obs}}$ by $\text{HYC} = 1 - 0.00001278(t_{90,\text{F}} - 60) - 0.0000000062(t_{90,\text{F}} - 60)^2$.
   - Solve the observed-density equation using bracketed Newton-Raphson with a bisection safeguard separately in each smooth density band, as specified in the owning [measurement contract](../../crude-parcels-and-measurement.md#api_mpms_11_1_2004_ad2_v1). This replaces the initial fixed-point proposal and preserves the refined-products transition-band and breakpoint checks.

## 4. Relational Schema (`0484_crude_parcels_and_measurement.sql`)

All tables live in `trading`, are owned by `openetrm_security_owner`, enforce `ENABLE ROW LEVEL SECURITY` + `FORCE ROW LEVEL SECURITY` (runtime `SELECT` policy restricted to `owner_access` only; runtime interacts solely via `SECURITY DEFINER` `security.*` functions), and carry `BEFORE UPDATE OR DELETE` `market_data.guard_knowledge_receipt()` immutability triggers:

1. `trading.crude_parcels`: Immutable logical parcel identity (`catalog_id, id, parcel_key, parent_parcel_id, parent_split_id, transport_mode, legal_entity_id, legal_entity_revision, delivery_reference_catalog_id, delivery_reference_revision_id, commodity_code, grade_code, quantity_code, origin_facility_code, origin_custody_point_code, destination_facility_code, destination_custody_point_code, source_context_id, actor_id, publication_order, effective_at`).
2. `trading.crude_parcel_stages`: Immutable stage revisions (`catalog_id, id, parcel_id, revision, previous_id, stage, lifting_from, lifting_to, quantity, carrier_reference, discrepancy_tolerance_percent, evidence, source_context_id, actor_id, publication_order, effective_at`).
   - Allowed stage transitions (forward or same-stage revision, no backward regression; `cancelled` terminal): `planned(1) <= nominated(2) <= scheduled(3) <= in_transit(4) <= actualized(5)`, or any non-cancelled stage -> `cancelled(6)` only when active splits and allocations are zero.
3. `trading.crude_parcel_splits`: Immutable split deductions (`catalog_id, id, parent_parcel_id, parent_stage_id, child_parcel_id, quantity, evidence, source_context_id, actor_id, publication_order, effective_at`).
4. `trading.crude_parcel_measurements`: Immutable custody tickets per `(catalog_id, parcel_id, role, ticket_key)` with revision chain (`revision, previous_id`), full measurement inputs, computed `density_60, api_60, ctl, cpl, vcf, gross_standard_volume, net_standard_volume`, `obq_rob_volume`, `observed_at`, `evidence`, temporal columns.
5. `trading.crude_parcel_governing_selections`: Immutable versioned governing quantity selections (`catalog_id, id, parcel_id, revision, previous_id, supply_basis_kind, supply_measurement_id, disposition_basis_kind, disposition_measurement_id, evidence, ...`).
6. `trading.crude_parcel_allocation_plans` & `trading.crude_parcel_allocations`: Immutable complete-replacement allocation plans (`revision, previous_id, kind in ('allocate','release')`) and rows (`allocation_role in ('supply','sale','owned_inventory')`, `custody_side in ('origin','destination')`, `trade_id, trade_revision, instrument_id` required for `supply`/`sale` and null for `owned_inventory`, `quantity > 0`).
7. `trading.crude_parcel_commands`: Private actor-scoped idempotent command receipt table (`catalog_id, operation_id, actor_id, parcel_id, command_kind, request, fact, outcome, authority_until`).

### Authorization, Context, and Idempotency
- **Authority**:
  - Read: `ReadMarketData` + `ReadTrades` (and `reference_access(delivery_reference_catalog_id, 'ReadMarketData')` on every parcel's delivery catalog).
  - Write (`create`, `stage`, `split`, `measure`, `governing`, `allocate`, `release`): `ReadMarketData` + `ReadTrades` + `AmendTrade` + `current_write_context()`, rechecked before and after `pg_advisory_xact_lock(730849102)` and at commit via `ICommitAdmission` (`authority_until`).
  - Trade visibility: Reading or allocating to any trade enforces `security.require_crude_lifecycle` / trade visibility & knowledge-cutoff coverage for every linked trade and every other parcel or legacy receipt competing for that trade's capacity.
- **Temporal**:
  - Uses `OperationalBusinessContext` (`facility_business_date_end_utc_v1`).
  - Historical views are strictly read-only and filter every parcel, stage, split, measurement, governing selection, and allocation plan by `publication_order <= known_through AND known_from <= known_at AND effective_at <= trading_as_of`.
  - Forward-effective rule: new events on a parcel cannot carry `effective_at` earlier than the latest existing event on that parcel or earlier than the parcel's creation / linked trade effective time.
- **Idempotency (D238)**:
  - Retrying the same `(actor_id, operation_id)` with identical canonical request returns the original outcome with `changed: false` (`acknowledgement: true`); a conflicting payload or different actor raises `409 crude_parcel_conflict` (`403` on status read by another actor).
  - Submitting a new `operation_id` with identical canonical business `fact` on the same parcel is a semantic no-op returning the existing revision with `changed: false`.

## 5. Independent Acceptance Matrix (`PM01–PM16`)

| Case | Scenario | Independent Expectation |
| --- | --- | --- |
| `PM01` | API MPMS 11.1 crude oil 35 °API @ 85 °F, 0 psig, GOV 10,000 bbl, MF 1, BS&W 0% | `rho60 = 849.013598 kg/m³`, `CTL = 0.98812593`, `CPL = 1.0`, `VCF(5dp) = 0.98813`, `GSV = NSV = 9,881.30 bbl` |
| `PM02` | API MPMS 11.1 crude oil 35 °API @ 85 °F, 100 psig, GOV 10,000 bbl, MF 1.0012, BS&W 0.25% | `CPL = 1.00054497`, `CTPL = 0.98866443`, `VCF(5dp) = 0.98866`, `GSV = 9,898.46 bbl`, `NSV = 9,873.71 bbl` |
| `PM03` | API MPMS 11.1 60 °F identity & Celsius equivalence (`15.55555556 °C` == `60 °F`) | `CTL = 1.00000000`, `VCF = 1.00000` |
| `PM04` | API MPMS 11.1 refined products across all 4 density bands (gasoline, transition, jet, diesel) + lubricating oil | Distinct band `K0/K1/K2` match independent Python reference to `< 1e-7` |
| `PM05` | API MPMS 11.1 observed API/density inversion with and without glass hydrometer correction (`HYC`) | Round-trip recovers exact base `rho60` within `1e-9 kg/m³`; `HYC` matches `1 - 1.278e-5*dt - 6.2e-9*dt²` |
| `PM06` | API MPMS 11.1 boundary & missing-input refusals (`T < -58°F`, `T > 302°F`, `P < 0`, `P > 1500`, out-of-band density, `BS&W >= 100`, `HYC=true` on base-60°F input) | Structured `petroleum_measurement_input` refusal; zero silent defaults |
| `PM07` | Direct certified NSV method (`direct_certified_nsv_v1`) | Stores exact certified NSV verbatim; rejects inconsistent `GSV < NSV` or missing NSV |
| `PM08` | Multi-mode parcel creation & stage progression (`marine_vessel`, `pipeline`, `inland_barge`, `rail`, `truck`, `tank_transfer`) | Forward/same-stage revisions preserve immutable prior stages; backward regression refused |
| `PM09` | Multi-role custody tickets & discrepancy calculation (`load_shore` 100,000; `load_vessel` 100,180; `discharge_vessel` 100,050; `discharge_shore` 99,720) | Load ship/shore `+180 (+0.18%)`, voyage vessel `-130 (-0.1298%)`, discharge ship/shore `-330 (-0.3298%)`, load-to-discharge shore `-280 (-0.28%)`; explicit tolerance check vs `unassessed` when omitted |
| `PM10` | Governing basis pinning & staleness detection | Recording a measurement does not auto-switch governing basis; revising a pinned ticket flags `breached` stale governing constraint until explicitly updated |
| `PM11` | Independent FOB supply & DES disposition governing bases (100,000 bbl purchase on `load_shore`, 40,000 + 35,000 sales + 24,720 owned stock on `discharge_shore` = 99,720) | Both sides conserve against their exact pinned bases; commercial basis variance `-280` surfaced explicitly |
| `PM12` | Parcel split lineage & conservation (100,000 bbl parent -> carve 40,000 bbl child) | Parent retains original measurement/stage history with net capacity `60,000`; child gets `40,000`; total conserved `100,000`; over-split or split violating existing allocations refused |
| `PM13` | Combined trade capacity conservation (parcel allocations + legacy `crude_receipts` / `crude_inventory_allocations`) | Sum across all parcels and legacy receipts/allocations cannot exceed trade contract quantity |
| `PM14` | `CrudeParcelDeliveryBehavior` (`crude_parcel_movement_v1`) | Lifting window emitted as `DeliveryIntervalGeometry`; custody measurements emitted as `DeliveryTransferGeometry`; measures and constraints complete |
| `PM15` | Authorization, cross-actor privacy, idempotency, concurrency, and historical read-only cutoffs | `viewer`/`risk` read-only (`403` on writes); revoked `AmendTrade` fails before commit; retry returns identical outcome; conflicting request ID returns `409`; historical cutoff hides later revisions and blocks writes |
| `PM16` | Upgrade `0483` -> `0484` & browser UI qualification | Existing crude trades/receipts/dispatches unaffected; Chrome walkthrough of `Parcels & movements` grid, detail, API MPMS 11.1 live preview, discrepancy view, allocations, reload recovery, and historical mode passes cleanly |

Implementation clarification (PR #485): native receipts and sales reservations
fulfill exact parcel plan lines through immutable event/source-receipt foreign
keys, using the bounded whole-event rules in the
[owning contract](../../crude-parcels-and-measurement.md#native-receipt-and-sales-fulfillment).
Fulfilled sources must remain in replacement plans and cannot be released.
Preview and commit both check native receipt lineage.
A split child cannot increase its original carved entitlement through a stage
or governing revision. Direct-certified tickets require exact NSV/GSV/BS&W
consistency. Semantic reimports return visible historical facts without changing
the current head; only a different fact/effective time creates another revision.
