# FTRs and North American ISO/RTO Products — Phased Architecture and Delivery Design

Date: 2026-12-05

Status: **Design approved and merged in PR #500.** Slice 1 (**D548**, migration `0505_iso_topology_and_lmp_components.sql`, PR #523; see [docs/iso-topology-and-lmp.md](../../iso-topology-and-lmp.md)), Slice 2 (**D561**, migration `0527_iso_ftr_obligations.sql`, PR #542; see [docs/iso-ftr-obligations.md](../../iso-ftr-obligations.md)), and Slice 3 (**D567**, migration `0533_iso_ftr_options_arrs_bids_credit.sql`, PR #548; see [docs/iso-ftr-options-arrs-credit.md](../../iso-ftr-options-arrs-credit.md)) are **merged on `master`** (deployment qualification remains separate). Slice 4 (**D574**, migration `0538_iso_virtuals_and_utc.sql`) is implemented locally on branch `iso-slice-4-virtuals-and-utc` (pending review, merge and deployment; see [docs/iso-virtuals-and-utc.md](../../iso-virtuals-and-utc.md)). Slices 5–7 remain proposed and unimplemented. This document does not claim qualification for unimplemented slices.

## 1. Purpose, Scope, and Relationship to Existing Foundations

OpenETRM already provides core power-market building blocks: DST-safe native half-open UTC interval grids with `iana` and `fixed_offset` clocks (`PowerClock`, `PowerHours`), weekday/holiday `TimeOfUse` bitmaps, bounded PJM/ERCOT captured price feeds (`PowerPriceClient`, `PowerImportProtocol`, `power_data`), forward-to-actual interval pricing (`IntervalPriceResolver`), physical and virtual PPAs (`PpaInstrument`), thermal/battery/solar operating rights (`OperatingFacilities`), deterministic high-precision normal distribution primitives (`NormalDistribution` on `LatticeDecimal`), hosted-safe retained-file intake (`ExchangeIntake`, D527/D529/D532), mandatory `Instrument`/`Side` composition (D417), and unit/Side economic equivalence and cross-book reuse (D516).

As recorded in [power-curve-composition.md](../../power-curve-composition.md#iso-product-boundary), [front-to-back-coverage.md](../../front-to-back-coverage.md), and [iso-settlement-charges.md](../../iso-settlement-charges.md), organized ISO/RTO trading products were outside implemented power scope when this specification was written. This specification defines an end-to-end, seven-slice architecture covering all seven North American ISO/RTO product families across all seven major North American ISOs (**PJM, ERCOT, MISO, CAISO, NYISO, ISO-NE, SPP**), anchored first by executable **PJM** and **ERCOT** acceptance suites:

1. **ISO Market Topology, Versioned Pnode Registry, and Multi-Component LMPs / Auction Clearing Prices** (Slice 1 — **merged on `master`, PR #523, D548, migration `0505`; deployment qualification remains separate**)
2. **FTRs / CRRs / TCRs / TCCs — Obligations** (Slice 2 — **merged on `master`, PR #542, D561, migration `0527`; deployment qualification remains separate**)
3. **FTR / CRR Options, Auction Revenue Rights (ARRs), Bid Staging, and ISO Credit Assessment** (Slice 3 — **merged on `master`, PR #548, D567, migration `0533`; deployment qualification remains separate**)
4. **Virtuals and Convergence Bids (INCs, DECs, PJM Up-to-Congestion, ERCOT DAM PTP)** (Slice 4 — **implemented locally on branch `iso-slice-4-virtuals-and-utc`, D574, migration `0538`, pending review/merge**)
5. **ISO Settlement Statements, Charge-Code Reconciliation, Resettlements, and Disputes** (Slice 5, realizing [iso-settlement-charges.md](../../iso-settlement-charges.md))
6. **ISO Capacity (RPM / ICAP / FCM / PRA / RA) and Ancillary Services** (Slice 6)
7. **DA/RT Physical Energy Schedules, Internal Bilateral Transactions (IBTs), and Real-Time Imbalance** (Slice 7)

### Non-Negotiable Architectural Principles

Every slice upholds OpenETRM's existing domain contracts without exception:

- **No universal ISO switch and no silent defaults:** Market clock, LMP decomposition formula, congestion sign convention, interval cadence, rights eligibility, auction billing schedule, valuation policy, option volatility/correlation source, funding-ratio assumption, and settlement finality belong to explicit, versioned market or contract records. Missing, ambiguous, or market-disallowed settings refuse with structured errors.
- **Mandatory `Instrument`/`Side` composition (D417) and unit/Side reuse (D516):** Every ISO financial product derives from `SidedInstrument` and composes concrete `Side` subclasses marked with `[EconomicDefinition]` and `[IdentityField]`, deduplicated atomically on booking with separate per-trade `binding_id`s and validated via `InstrumentIdentityMap.Retain`.
- **Black-box valuation and generic scenario risk:** `Instrument` and `Side` instances resolve declared market inputs from the supplied scenario context. Risk applies generic market shocks to immutable scenario layers, invokes standard PV contracts, and buckets resulting PV differences by shocked factor/tenor—never assigning exposure outside repricing or adding ISO-specific shock hacks.
- **Strict dependency honesty:** An all-in or path-spread mark carries no inferred nodal exposure; nodal curves carry explicit node dependencies; option spread volatility never silently infers correlation.
- **Bi-temporal, idempotent, RLS-enforced persistence:** Unmodified PostgreSQL (`track_commit_timestamp=on`), commit-certified D375 `known_at` receipts, D238 first-outcome `request_id` idempotency, immutable fact tables (`market_data.guard_knowledge_receipt()`), `ENABLE`/`FORCE ROW LEVEL SECURITY`, and `SECURITY DEFINER` `security.*` functions owned by `openetrm_security_owner`.
- **Presentation-only TypeScript UI:** All pricing, schedules, TOU filtering, Bachelier math, funding proration, settlement reconciliation, and totals execute in the managed backend. All user-facing UI elements use shared filterable tables (`data-grid.ts`, `regular-table.ts`), plain domain labels (`display-labels.ts`), user-zone timestamp rendering (`user-time-display.ts`, `zonedInput`/`zonedField`), date-only contractual operating/payment days (`UtcPaymentDay`), and collapsible "Audit & technical details" disclosures for UUIDs and hashes.

---

## 2. Explicit 7-ISO Market Contract Matrix

ISO rules differ in economically decisive ways (notably MISO's non-DST fixed EST clock, NYISO's inverted congestion sign convention, native 5-minute vs. 15-minute real-time balancing settlement cadences, ERCOT's SPP-based CRR settlement and Resource-Node option derating rules, CAISO's WECC 6x16 peak definition, and obligation-only rules in NYISO/ISO-NE/SPP). Each ISO is therefore represented as an explicit, versioned market contract rather than a shared template with overrides.

| ISO/RTO | Market Clock (`ref_data.clock_rules`) | Currency | DA / RT Native Settlement Cadence & Virtual RT Basis | LMP Formula & Congestion Payoff Sign | Congestion Right Name & Settlement Basis | Standard Rights TOU Classes | Obligation / Option Support | Auction Cost Billing Style & Typical Price Unit Basis | Virtual / Convergence Products | Capacity Market Contract | Key Ancillary Services |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| **PJM** | `iana`: `America/New_York` (EPT, DST) | USD | DA: 60 min; RT physical: **5 min**; flat-MW virtuals: hourly integrated RT LMP | `LMP = Energy + Congestion + Loss` (`+1`) | **FTR** — DA `congestion_component`: `+(Sink - Source)` | `24H`, `OnPeak` (5x16 HE 08–23 ex-NERC), `OffPeak` | Obligation & Option | Pro-rata monthly/daily installments; auction marks explicitly typed (`per_mw_period` / `per_mw_calendar_day` / `per_mw_hour`) | `INC`, `DEC`, `UTC` (Up-to-Congestion; explicit versioned marginal-loss rule) | **RPM** (BRA & Incremental Auctions, UCAP MW-day, Jun–May delivery year) | Regulation (`RegA`/`RegD`), Synchronized, Primary/Non-Sync, Secondary Reserve |
| **ERCOT** | `iana`: `America/Chicago` (CPT, DST) | USD | DA: 60 min; RT physical: **15 min** SPP; flat-MW virtuals: hourly mean of 4x15m RT SPPs | Single nodal/hub/LZ **SPP** (`+1`, no congestion/loss split for CRRs) | **CRR** (PTP Obligation; Hub/LZ PTP Option; RN PTP Option gated by §7.9.1.2 derating/hedge value; Option w/ Refund refused) — DA `settlement_point_price`: `+(Sink - Source)` | `PeakWD` (5x16 HE 07–22), `PeakWE` (2x16 Sat–Sun + NERC), `OffPeak`, `7x24` | Obligation & bounded Option (Hub/LZ `ercot_crr_option_hub_lz_v1`; RN `ercot_rn_ptp_option_derated_v1`) | Upfront invoice prior to operating period; auction marks in **`per_mw_hour`** (§7.7.1) | `VirtualOffer`, `VirtualBid` (DA 60m SPP vs hourly mean of 4x15m RT SPPs), `DAM_PTP` Obligation | Explicit `not_applicable` (energy-only market; capacity booking refused) | Reg-Up, Reg-Down, RRS, ECRS, Non-Spin |
| **MISO** | `fixed_offset`: `-18000` (EST year-round, **no DST**) | USD | DA: 60 min; RT physical: **5 min**; flat-MW virtuals: hourly integrated RT LMP | `LMP = Energy + Congestion + Loss` (`+1`) | **FTR** — DA `congestion_component`: `+(Sink - Source)` | `OnPeak` (5x16 HE 07–22 EST ex-NERC), `OffPeak` | Obligation (Option gated by effective tariff version) | Pro-rata over delivery period; explicit `price_unit_basis` | `VirtualSupply` (INC), `VirtualDemand` (DEC) | **PRA** (seasonal ZRC MW-day) | Regulation, Spinning, Supplemental, Short-Term Reserve, Ramp |
| **CAISO** | `iana`: `America/Los_Angeles` (PPT, DST) | USD | DA: 60 min; RT physical: **15 min (FMM)** & **5 min (RTD)**; convergence: FMM 15m/hourly | `LMP = Energy + Congestion + Loss` (`+1`) | **CRR** — DA `congestion_component`: `+(Sink - Source)` | `OnPeak` (WECC 6x16 Mon–Sat HE 07–22 ex-NERC), `OffPeak` | Obligation & Option | Per effective CAISO BPM auction invoice rule; explicit `price_unit_basis` | `ConvergenceSupply`, `ConvergenceDemand` (DA hourly vs FMM RT) | **RA** (monthly NQC MW) | Reg-Up, Reg-Down, Spinning, Non-Spinning Reserve |
| **NYISO** | `iana`: `America/New_York` (EPT, DST) | USD | DA: 60 min; RT physical: **5 min** RTD; flat-MW virtuals: hourly integrated RT LBMP | **`LBMP = Energy - Congestion + Loss` (`-1` sign convention!)** | **TCC** — DA `congestion_component`: `-(Sink - Source) = +(Source - Sink)` | `24H` (all hours) | **Obligation only** (Options refused) | Upfront / multi-year installment per NYISO tariff; explicit `price_unit_basis` | `VirtualSupply`, `VirtualLoad` (zonal DA vs RT LBMP) | **ICAP** (Strip, Monthly, Spot UCAP MW-month, Summer/Winter) | Regulation, 10-Min Spin, 10-Min Non-Sync, 30-Min Reserve |
| **ISO-NE** | `iana`: `America/New_York` (EPT, DST) | USD | DA: 60 min; RT physical: **5 min**; flat-MW virtuals: hourly integrated RT LMP | `LMP = Energy + Congestion + Loss` (`+1`) | **FTR** — DA `congestion_component`: `+(Sink - Source)` | `OnPeak` (5x16 HE 08–23 ex-NERC), `OffPeak` | **Obligation only** (Options refused) | Pro-rata monthly billing; explicit `price_unit_basis` | `INC`, `DEC` | **FCM** (CSO MW-month) | Regulation, TMSR, TMNSR, TMOR |
| **SPP** | `iana`: `America/Chicago` (CPT, DST) | USD | DA: 60 min; RT physical: **5 min**; flat-MW virtuals: hourly integrated RT LMP | `LMP = Energy + Congestion + Loss` (`+1`) | **TCR** — DA `congestion_component`: `+(Sink - Source)` | `OnPeak` (5x16 HE 07–22 ex-NERC), `OffPeak` | **Obligation only** (Options refused) | Upfront / seasonal auction settlement; explicit `price_unit_basis` | `VirtualOffer`, `VirtualBid` | Bilateral / seasonal RA (`centralized_auction = false`) | Reg-Up, Reg-Down, Spinning, Supplemental, Ramp Up/Down |

**Initial executable anchor:** **PJM** and **ERCOT** provide the first end-to-end executable contracts, fixtures, and independent numerical oracles across Slices 1–7 because together they exercise every structural axis: decomposed DA congestion vs. DA SPP settlement, 5-minute (PJM) vs. 15-minute (ERCOT) native RT physical settlement cadences, period-total vs. hourly-rate (`per_mw_hour`) auction clearing prices, pro-rata vs. upfront auction billing, Obligation and bounded Option rights (including ERCOT §7.9.1.2 Resource-Node derating admission), UTC vs. DAM PTP path virtuals, and centralized capacity (PJM RPM) vs. explicit energy-only refusal (ERCOT). MISO, CAISO, NYISO, ISO-NE, and SPP contracts share the same typed schema and rule engine and are unlocked incrementally with independent synthetic acceptance tests (including MISO zero-DST fixed-EST and NYISO `-1` congestion sign proofs).

---

## 3. Core Architectural Decisions (Owner-Aligned 2026-12-05)

### Decision 1 — Hybrid ISO Market and Versioned Pricing Node Registry

- **ISO Market Contracts in `ref_data`:** Stable market-level definitions (`ref_data.iso_markets`, `ref_data.iso_market_rule_versions`) live inside sealed `ref_data` revisions with exact foreign keys to `ref_data.clock_rules`, `ref_data.currencies`, `ref_data.quantity_specifications`, and `ref_data.calendars`.
- **Pnodes / Settlement Points in a Bitemporal ISO Node Registry:** Real ISOs publish thousands to tens of thousands of pricing nodes (`Pnode`, `CPNode`, `Settlement Point`, `Hub`, `Zone`, `Interface`, `Aggregate`, `Resource Node`) and add, retire, or remap nodes with every monthly/annual FTR or network model update. Storing nodes directly in `ref_data.locations` would require sealing a full `ref_data` catalog revision for every monthly ISO network model update. Instead, `market_data.iso_network_models` and `market_data.iso_pricing_nodes` maintain an immutable, bitemporal registry keyed by `(catalog_id, iso_market_code, network_model_version, node_id)` with explicit effective date bounds, `node_kind`, external ISO identifier (e.g., PJM numeric `pnode_id`, ERCOT `settlementPoint` + `settlementPointType`, NYISO `PTID`), and explicit predecessor/successor remapping rows (`market_data.iso_node_remaps`).
- **Optional Link to `ref_data.locations`:** Major hubs and zones that also trade on bilateral or exchange forward curves bind cleanly via an explicit exact-version link table (`market_data.iso_node_location_links`) so power forward curves, PPAs, and ISO products reference the same physical hub without duplicating geography or inventing ad-hoc string matching.

### Decision 2 — Explicit Multi-Component LMP and ISO Clearing-Price Measures

- Existing `power_data.prices` stores one scalar price (`total_lmp` for PJM; `settlementPointPrice` for ERCOT) and remains unchanged for backward compatibility with existing PPA consumers.
- Slice 1 introduces explicit typed measure storage for ISO interval components (`total_lmp`, `energy_component`, `congestion_component`, `marginal_loss_component`, `settlement_point_price`, `ancillary_clearing_price`) and ISO auction clearing prices (`ftr_nodal_clearing_price`, `ftr_option_path_clearing_price`, `capacity_clearing_price`).
- Each ISO market rule binds the exact measure required by each product. An FTR in PJM reads only DA `congestion_component`; an ERCOT CRR reads only DA `settlement_point_price`. Total LMP is never substituted for congestion, and missing component observations refuse explicitly.
- Where an ISO reports all four LMP components (`total_lmp`, `energy`, `congestion`, `loss`), ingestion verifies the ISO's explicit identity within the ISO's published decimal tolerance (`|total - (energy + sign * congestion + loss)| <= tolerance`) and refuses inconsistent payloads rather than silently repairing them.

### Decision 3 — `Instrument`/`Side` Composition and Reversed-Path vs. Sold-Entitlement Semantics (Option A)

Following D417, D516, and the established `Basis cash` pattern in [ppa-phase-c.md](../../ppa-phase-c.md#L30), FTRs compose explicit concrete `Side` subclasses representing **contractual gross Target Allocation and Acquisition Cost**, without embedding participant-account funding proration inside reusable unit Sides:

1. **Standard FTR / CRR / TCR / TCC Obligation (Nodal Forward Curves & Nodal Mark-to-Auction):**
   `IsoTransmissionRightInstrument : SidedInstrument` composes three ordered `SideMembership` entries (with `UnitQuantity = 1 MW`, `SupportsQuantityScaling = true`):
   - `+1` `IsoNodeCongestionSide(IsoMarket, SinkNode, SettlementMeasure, TouProduct, Term, ValuationPolicy)`
   - `-1` `IsoNodeCongestionSide(IsoMarket, SourceNode, SettlementMeasure, TouProduct, Term, ValuationPolicy)`
   - `-1` `FixedSide(AcquisitionPrice, IsoBillingSchedule)` (zero-cost ARR self-scheduled conversions retain an explicit zero-price `FixedSide` under `acquisition_kind = 'arr_self_schedule_zero_cost'` so acquisition-cost accounting is always uniform and unambiguous).
   - **Why this is structurally optimal:**
     - **True D516 cross-path nodal Side reuse:** Every FTR Obligation touching `Node X` (as either sink or source) for the same `(IsoMarket, TouProduct, Term, ValuationPolicy)` references the exact same immutable `IsoNodeCongestionSide(X)` and evaluates `Node X` **once per scenario** in OpenETRM's scenario-local Side cache. Across $P$ paths spanning $N$ unique nodes ($P \gg N$), standard valuation evaluates $O(N)$ floating Sides rather than $O(P)$.
     - **Pure participant-independent unit linearity:** Because official ISO congestion funding is evaluated at native `(ParticipantAccount, OperatingHour)` scope after netting all of a participant's paths (Decision 5), keeping funding out of unit `Side`s guarantees that `IsoTransmissionRightInstrument` PV is strictly linear in MW and safely shared across books and participant accounts under D516.
     - **Exact match to ISO auction economics:** In every North American ISO Simultaneous Feasibility Test (SFT) auction, FTR Obligation clearing prices decompose strictly linearly into nodal shadow prices: $\text{ACP}_{\text{Obligation}}(A \to B) = \text{Sign}_{\text{ISO}} \cdot (\text{ACP}_B - \text{ACP}_A)$. Nodal Sides therefore consume both Nodal Forward Curves and Nodal Mark-to-Auction (MTA) clearing prices identically.
     - **Native nodal risk:** Shocking `Node X` flows directly through standard `Side.PV` to every path touching `Node X` with exact signed sensitivity (`+MW` when sink, `-MW` when source).
     - **Note on NYISO sign convention:** The ISO market's `congestion_payoff_sign` (`+1` for PJM/ERCOT/MISO/CAISO/ISO-NE/SPP; `-1` for NYISO) is an explicit `[IdentityField]` on `IsoNodeCongestionSide`, ensuring NYISO's `-(Sink - Source)` cannot be mis-signed.

2. **Explicit Path-Only Spread Obligation (Direct Path Marks Without Nodal Curves):**
   When a desk explicitly quotes a direct corridor forward curve on `(Source -> Sink)` with no nodal curves, OpenETRM's explicit-dependency rule forbids fabricating nodal exposures. Such contracts use:
   - `+1` `IsoPathCongestionSide(IsoMarket, SourceNode, SinkNode, SettlementMeasure, TouProduct, Term, PathValuationPolicy)`
   - `-1` `FixedSide(AcquisitionPrice, IsoBillingSchedule)`

3. **FTR / CRR Option:**
   Hourly optionality $\sum_{h \in \text{TOU}} \max\bigl(0, \text{Sign}_{\text{ISO}} \cdot (P_{\text{Sink}}(h) - P_{\text{Source}}(h))\bigr)$ is strictly nonlinear and cannot be split into independent Sink and Source Sides; likewise ISO FTR Option auction clearing prices are path-specific. An FTR Option therefore always composes:
   - `+1` `IsoPathCongestionOptionSide(IsoMarket, SourceNode, SinkNode, SettlementMeasure, TouProduct, Term, OptionValuationPolicy, OptionSettlementPolicy)`
   - `-1` `FixedSide(AcquisitionPrice, IsoBillingSchedule)`

4. **Explicit Separation of Reversed-Path Ownership from Sold Entitlements:**
   Negative external quantity on `(A -> B)` MUST NOT represent primary ISO ownership of the reversed path `(B -> A)`. Under asymmetric participant-hour funding or option payoffs, reversing a path and selling an original entitlement produce different contractual cash flows:
   - **Primary ISO Ownership (`acquisition_kind IN ('primary_auction', 'arr_self_schedule_zero_cost')`):** Enforces strictly positive `mw_quantity > 0`. Counterflow ownership in the opposite direction is ALWAYS booked as `+MW` on the explicitly reversed path `(Source = B, Sink = A)` (`+IsoNodeCongestionSide(A)`, `-IsoNodeCongestionSide(B)`). For example, when `(A -> B)` has a `+100` unit hourly target and hourly funding is `85%`, holding `+1 MW` of `(B -> A)` carries a `-100` hourly target billed in full (`-100`).
   - **Secondary Bilateral Transfers (`acquisition_kind = 'secondary_transfer'`):** May carry `+MW` (purchase) or `-MW` (sale/short of the `(A -> B)` entitlement) and MUST declare an explicit `entitlement_settlement_basis`:
     - `gross_target_allocation_v1`: settles to signed $Q \cdot \text{Target}(A \to B)$ (strictly linear in $Q$: `+1 MW` buyer receives `+100`, `-1 MW` seller pays `-100`, preserving pure D516 quantity scaling on gross target).
     - `iso_funded_passthrough_v1`: secondary bilateral transfer passing through the realized ISO account-hour funded receipt attributable to a pinned original `(A -> B)` entitlement (so for an un-offset `+100` hourly target funded at `85%` to `+85`, selling `-1 MW` transfers `-85`—explicitly distinct from owning `+1 MW` of reversed path `(B -> A)` at `-100`). Pass-through contracts reconcile their realized funding adjustment via the pinned participant-account settlement chain rather than scaling a reversed-path unit.
   - **Option Direction vs. Sign:** On FTR/CRR Options, `+1 MW` on `(B -> A)` is a **long reverse option** paying $\max(0, \text{Sign}_{\text{ISO}}(P_A - P_B))$, whereas `-1 MW` on `(A -> B)` is a **short bilateral option** paying $-\max(0, \text{Sign}_{\text{ISO}}(P_B - P_A))$ (permitted only on `secondary_transfer`, strictly refused on `primary_auction`).

5. **Acquisition Cost via `FixedSide`:**
   Modeling the auction clearing cost (or secondary bilateral purchase/sale price) as a concrete `FixedSide` with an explicit ISO billing schedule (`upfront_auction_invoice_v1` for ERCOT/NYISO/SPP; `pro_rata_monthly_installment_v1` or `pro_rata_daily_installment_v1` for PJM/MISO/ISO-NE/CAISO; `secondary_bilateral_v1` for bilateral transfers) achieves two things simultaneously:
   - Paid vs. unpaid acquisition cost works natively through existing `SidePaymentState` and `TradingPnlAccounting` (an upfront ERCOT CRR invoice marked paid drops unpaid `FixedSide` PV to zero, leaving pure remaining liquidation PV while preserving full P&L history).
   - Two trades holding the same path acquired in different auctions (e.g., Annual vs. Monthly BoPP) at different clearing prices have distinct `FixedSide`s while still sharing the exact same floating `IsoNodeCongestionSide` / `IsoPathCongestionOptionSide` instances via D516.

### Decision 4 — Explicit Valuation Policies, MTA Unit Normalization, and Deterministic Bachelier Spread-Option Model

Every FTR/CRR valuation context binds an explicit versioned valuation policy (never defaulted):

- **Explicit MTA `price_unit_basis` Normalization (Consumed by Both `mark_to_auction_nodal_v1` and `mark_to_auction_option_v1`):**
  ISO auction clearing prices are NOT universally quoted as period totals (notably ERCOT Nodal Protocols §7.7.1 quotes CRR auction clearing prices in **USD per MW per hour**, whereas PJM/MISO/NYISO/ISO-NE/SPP publish period-total or daily-rate clearing prices). Every auction clearing record therefore retains a mandatory closed `price_unit_basis`, and MTA policies convert to an exact hourly rate ($\text{USD/MWh}$) strictly according to that retained unit basis (refusing missing, unknown, or mismatched bases):
  - `per_mw_hour` (e.g., ERCOT CRR auctions): already an hourly rate; $\text{HourlyRate} = \text{ACP}$ directly (no division by period hours). For example, a `2 USD/MW-hour` mark over `100` eligible `PeakWD` hours for `1 MW` values at $2 \times 100 = 200\text{ USD}$ (and over `40` remaining unsettled hours at $2 \times 40 = 80\text{ USD}$).
  - `per_mw_period` (e.g., period-total USD/MW for `[delivery_from, delivery_to)` and a specific TOU class): $\text{HourlyRate} = \text{ACP} / H_{\text{TOU, period}}$, dividing strictly by the exact native DST count of **eligible TOU hours** $H_{\text{TOU, period}}$ in that auction period (never total calendar hours). For example, a `3,520 USD/MW-month` `OnPeak` mark over `352` eligible `OnPeak` hours gives $\text{HourlyRate} = 10\text{ USD/MWh}$, and `160` remaining unsettled `OnPeak` hours value at $1,600\text{ USD}$.
  - `per_mw_calendar_day` (where an ISO/auction publishes USD/MW-day for a stated class and delivery span of $D_{\text{period}}$ calendar days): $\text{HourlyRate} = (\text{ACP} \times D_{\text{period}}) / H_{\text{TOU, period}}$, validated against the exact pinned calendar and TOU grid.

- **Obligation Valuation Policies:**
  - `nodal_congestion_curve_v1`: Live intervals read each node's forward congestion curve (or DA SPP curve in ERCOT); released/ended DA intervals settle to exact captured DA actuals under the ISO's explicit `IntervalActualRule` (e.g., PJM DA normal release replay `pjm_da_normal_release_replay_v1` or captured-at-valuation).
  - `mark_to_auction_nodal_v1`: Unsettled future hours mark to the latest certified ISO nodal auction clearing price ($\text{ACP}_{\text{node}}$) visible at `known_at` covering the matching `(ISO, Node, TOU Class, Period)`, normalized to $\text{HourlyRate}$ strictly via its retained `price_unit_basis` above, while released/ended DA hours settle to captured DA actuals. If an auction period is partially elapsed, only remaining unsettled hours receive the MTA rate.
  - `path_spread_curve_v1`: Live intervals read an explicit path-spread forward curve for `(Source -> Sink, Class, Period)`; ended DA hours settle to captured nodal DA spread actuals.

- **Option Valuation & Actuals Settlement Policies (Slice 3):**
  - `mark_to_auction_option_v1`: Unsettled future hours mark to the latest certified path-specific ISO FTR/CRR Option auction clearing price $\text{ACP}_{\text{opt}}(A \to B)$, normalized to $\text{HourlyRate}$ strictly via its retained `price_unit_basis` (`per_mw_hour` vs. `per_mw_period` / `per_mw_calendar_day`); ended DA hours settle under the contract's explicit `OptionSettlementPolicy`.
  - `path_option_mark_v1`: Unsettled future hours read an explicit desk path-option forward curve; ended DA hours settle under the contract's explicit `OptionSettlementPolicy`.
  - `bachelier_hourly_spread_option_v1`: Exact closed-form **Bachelier (normal) call at strike $K = 0$** evaluated per unsettled delivery hour $h$ (or per identically-parameterized block when forward spread and normal vol are constant across hours in a block, producing bit-identical results):
    - Let $S_h = \text{Sign}_{\text{ISO}} \cdot (F_{\text{sink}, h} - F_{\text{source}, h})$ be the signed forward congestion spread for hour $h$ (which may be negative, zero, or positive—making lognormal Black-76/Kirk invalid).
    - Let $\tau_h > 0$ be the time from `valuation_at` to the interval's DA clearing/fixing instant under the explicitly pinned day-count convention (`actual_365_fixed_instant_v1`).
    - Let $\sigma_h > 0$ be the annualized normal spread volatility ($\text{USD/MWh}/\sqrt{\text{yr}}$) supplied by one of two explicit volatility-source policies:
      - `path_normal_spread_vol_v1`: directly supplied path spread normal volatility $\sigma_h = \sigma_{\text{path}, h}$;
      - `nodal_normal_vol_with_correlation_v1`: explicitly supplied nodal normal volatilities $(\sigma_{\text{sink}, h}, \sigma_{\text{source}, h})$ and explicit correlation $\rho_h \in [-1, 1]$, giving $\sigma_h = \sqrt{\sigma_{\text{sink}, h}^2 + \sigma_{\text{source}, h}^2 - 2 \rho_h \sigma_{\text{sink}, h} \sigma_{\text{source}, h}}$ (refusing if $\sigma_h = 0$ unless `zero_vol_intrinsic_v1` is explicitly selected, and never silently assuming $\rho = 0$).
    - For $\nu_h = \sigma_h \sqrt{\tau_h} > 0$ and $d_h = S_h / \nu_h$:
      $$C_0(S_h, \sigma_h, \tau_h) = S_h \cdot \Phi(d_h) + \nu_h \cdot \phi(d_h)$$
    - Computed deterministically on project-owned `LatticeDecimal` (30 fractional digits, 90-digit internal normal guard precision to prevent deep-OTM cancellation for $d_h \ll 0$, clamping exact analytic non-negativity, and `HalfEven18` currency rounding at payment aggregation) using `NormalDistribution.Cdf` (`normal_decimal_taylor_bisection_v1`) and a companion deterministic `NormalDistribution.Pdf` using the existing 90-digit `NormalDensity` constant and `Exp` series.
    - Ended/released DA hours settle strictly under the contract's pinned `OptionSettlementPolicy` with zero model volatility dependency:
      - `standard_da_spread_option_v1` (PJM FTR Options; CAISO CRR Options where applicable) and `ercot_crr_option_hub_lz_v1` (ERCOT PTP Options sinking at a Hub or Load Zone only): exact $\max(0, \text{Sign}_{\text{ISO}}(A_{\text{sink}}(h) - A_{\text{source}}(h)))$.
      - `ercot_rn_ptp_option_derated_v1` (ERCOT Nodal Protocols §7.9.1.2 for PTP Options sinking at a Resource Node): consumes explicit path/hour `DeratingAmount` and `HedgeValue` billing determinants (Slice 3/5) and computes $\max(\text{Target} - \text{DeratingAmount}, \min(\text{Target}, \text{HedgeValue}))$; refuses settlement if determinants are absent. ERCOT Resource-Node options are explicitly refused under `ercot_crr_option_hub_lz_v1`.
    - Option Greeks ($\Delta_{\text{sink}} = +\text{Sign}_{\text{ISO}} \Phi(d_h)$, $\Delta_{\text{source}} = -\text{Sign}_{\text{ISO}} \Phi(d_h)$, $\Gamma$, $\mathcal{V}$) emerge automatically from OpenETRM's standard base/up/down scenario repricing.

### Decision 5 — Participant-Hour Official Funding Scope and Separate Excess Allocations

ISO congestion revenue adequacy operates at **participant-account and operating-hour scope**, NOT independently per path and NOT after monthly netting (see PJM Manual 28 §8.4.3):

1. **Contractual Hourly Target Allocations (Reusable Sides):**
   For each eligible hour $h$, each FTR trade $i$ produces its exact contractual target allocation $\text{Target}_{i, h} = Q_i \cdot \text{Payoff}_h$ on its reusable `Side`s, independent of other holdings in the account.
2. **Native Participant-Account Hourly Netting and Congestion Funding (`settlement_data`):**
   Official ISO congestion funding aggregates all active primary ISO FTR target allocations belonging to participant account $a$ in each operating hour $h$ **first**:
   $$\text{NetTarget}_{a, h} = \sum_{i \in \text{Account}(a)} \text{Target}_{i, h}$$
   Given the ISO's certified hourly congestion funding ratio $r_h \in [0, 1]$ for hour $h$:
   - If $\text{NetTarget}_{a, h} > 0$: $\text{Funded}_{a, h} = r_h \cdot \text{NetTarget}_{a, h}$ and $\text{Shortfall}_{a, h} = (r_h - 1) \cdot \text{NetTarget}_{a, h} \le 0$.
   - If $\text{NetTarget}_{a, h} \le 0$: $\text{Funded}_{a, h} = \text{NetTarget}_{a, h}$ and $\text{Shortfall}_{a, h} = 0$ (net counterflow account-hours are billed at 100%).
   - **Worked invariance checks (both required as independent acceptance tests):**
     - *Offsetting paths in the same hour:* One participant holding two FTRs in hour $h$ with targets `+100` and `-80` at `85%` hourly funding has $\text{NetTarget}_{a, h} = +20$ and $\text{Funded}_{a, h} = 0.85 \times 20 = 17$ (NOT per-path $85 - 80 = 5$).
     - *Alternating-sign hours in the same month:* One participant holding a path with target `+100` in hour 1 and `-80` in hour 2 at `85%` hourly funding settles to $0.85 \times 100 + (-80) = 85 - 80 = 5$ (NOT monthly-netted $0.85 \times 20 = 17$).
3. **Monthly Excess Congestion and Annual Surplus Reallocations (Separate Subsequent Steps):**
   Monthly excess congestion allocations (PJM Manual 28 §8.4.3), annual/planning-year surplus reallocations, and ERCOT CRR Balancing Account distributions are recorded as separate immutable account-period settlement records (`monthly_excess_allocation`, `annual_surplus_true_up`, `crr_balancing_account_distribution`) linked to the covered period, never mutating hourly targets or hourly shortfalls.
4. **Optional Explicit Attribution and Account-Scoped Forward Funding Overlay:**
   Individual FTR `Instrument.PV` always values **100% contractual gross Target Allocation** (minus `FixedSide` Acquisition Cost) so unit valuation and D516 reuse remain exact and participant-independent. If desk/trade reporting requires allocating realized account-hour shortfall back to books/trades, or projecting expected future funding shortfalls, that runs as an explicit, versioned **participant-account-scoped** attribution or valuation-overlay step while preserving the native `(ParticipantAccount, OperatingHour)` owner.

### Decision 6 — Operating-Day Grouped Virtuals (INC / DEC / UTC / DAM PTP)

Virtual transactions clear daily in the Day-Ahead market and liquidate automatically in Real-Time within 24 hours, often generating hundreds or thousands of hourly cleared blocks per day:

- One `IsoVirtualInstrument : SidedInstrument` represents a participant account's cleared award strip for a single `(IsoMarket, OperatingDate, Node/Path, VirtualKind)`, holding an immutable array of hourly cleared slots over that operating date's exact native DST hours (23, 24, or 25 hours—a single-hour award is simply a 1-slot schedule).
- Each hourly slot carries exact `HourStartUtc`, `HourEndUtc`, `ClearedMw > 0`, and `ClearedDaPrice` (or `ClearedDaSpread` for path virtuals). Because the trade represents one cleared award package with per-hour MW variation, `UnitQuantity = 1` package (`SupportsWholePosition = false`, `SupportsFixedUnitBinding = true` when hourly MWs vary; `SupportsQuantityScaling = true` for uniform-MW virtual strips).
- Grouping by `(OperatingDate, Node/Path, VirtualKind)` keeps blotter, risk, and PostgreSQL compact (24x fewer trade headers per day) while preserving full hourly price/quantity fidelity and DST repeated-hour identity.

### Decision 7 — Strict Separation of Trade Payoffs from Account-Level ISO Settlement Charges

Consistent with [iso-settlement-charges.md](../../iso-settlement-charges.md):

- Individual trades (FTRs, ARRs, Virtuals, Capacity, Ancillary Services, DA/RT Physical Schedules) own their contractual payoffs and schedules.
- Account-, resource-, or system-wide ISO charges (operating reserves/uplift, make-whole allocations, market administration, congestion shortfall allocations, capacity deficiency penalties) are **never** forced onto fabricated trades. They live natively on `settlement_data.iso_accounts` and `settlement_data.iso_statement_lines` (Slice 5), reconciled against trade-level shadow calculators where independently computable and transparently labelled `imported_official_only` or `unmapped` where operator-allocated.

---

## 4. Phased Delivery Slices

### Slice 1 — ISO Market Topology, Versioned Pnode Registry, and Multi-Component LMP / Auction Clearing Prices

**Goal:** Establish the multi-ISO reference/market-data foundation so every downstream product has exact ISO rules, versioned pricing nodes, multi-component DA/RT prices (including native 5-minute and 15-minute RT settlement cadences), and unit-typed certified auction clearing prices.

#### Relational Schema (Proposed Additive Migration `NNNN_iso_topology_and_lmp_components.sql`)
- `ref_data.iso_markets(catalog_id, revision_id, code, name, clock_code, currency_code, energy_quantity_code, power_quantity_code, holiday_calendar_code, da_settlement_minutes, rt_physical_settlement_minutes, rt_virtual_settlement_basis, lmp_structure, congestion_payoff_sign, ftr_settlement_measure, ftr_supports_options, ftr_billing_style, capacity_market_kind, ...)` — exact FKs to `ref_data.revisions`, `clock_rules`, `currencies`, `quantity_specifications`, `calendars`; CHECK constraints enforce valid `congestion_payoff_sign IN (1, -1)`, `lmp_structure IN ('energy_congestion_loss', 'single_spp')`, `da_settlement_minutes IN (15, 60)`, `rt_physical_settlement_minutes IN (5, 15, 60)`, and `rt_virtual_settlement_basis IN ('hourly_integrated_rt_lmp', 'hourly_mean_15m_spp', 'hourly_mean_15m_fmm_lmp')` (with optional `rt_fmm_minutes` for CAISO).
- `ref_data.iso_market_tou_classes(catalog_id, revision_id, iso_market_code, class_code, name, tou_product_code, applicable_families)` — maps ISO class names (e.g., PJM `24H`/`OnPeak`/`OffPeak`, ERCOT `PeakWD`/`PeakWE`/`OffPeak`/`7x24`, CAISO `OnPeak`/`OffPeak`, NYISO `24H`) to exact `market_data.tou_products` / `TimeOfUse` grids.
- `market_data.iso_network_models(catalog_id, id, iso_reference_catalog_id, iso_reference_revision_id, iso_market_code, model_code, effective_from, effective_to, source_code, actor_id, publication_order)` — immutable versioned ISO network/FTR models.
- `market_data.iso_pricing_nodes(catalog_id, id, network_model_id, iso_market_code, external_node_id, node_code, display_name, node_kind, settlement_point_type, parent_zone_node_id, active_from, active_to, publication_order)` — `node_kind IN ('hub','zone','interface','aggregate','generator','load','bus','resource_node','trading_hub')`.
- `market_data.iso_node_remaps(catalog_id, id, iso_market_code, from_node_id, to_node_id, weight_numerator, weight_denominator, effective_at, reason_code, publication_order)` — explicit node retirement/split/merge lineage (conserving positive rational weights).
- `market_data.iso_node_location_links(catalog_id, id, node_id, reference_catalog_id, reference_revision_id, location_code, publication_order)` — optional exact-version binding between an ISO hub/zone node and `ref_data.locations`.
- `power_data.component_sources` & `power_data.component_prices(batch_id, source_id, starts_at, ends_at, measure_code, price, provider_revision)` — additive multi-component interval capture alongside existing `power_data.prices`, carrying explicit `cadence_minutes IN (5, 15, 60)`, `series_role IN ('da_hourly', 'rt_native_settlement', 'rt_hourly_integrated')`, and `measure_code IN ('total_lmp','energy_component','congestion_component','marginal_loss_component','settlement_point_price','ancillary_clearing_price')`, with exact ISO component-sum validation (`|total - (energy + sign * congestion + loss)| <= tolerance`).
- `market_data.iso_auctions(catalog_id, id, iso_market_code, auction_kind, auction_code, round_number, delivery_from, delivery_to, clearing_known_at, status, publication_order)` and `market_data.iso_auction_clearing_prices(catalog_id, id, auction_id, tou_class_code, right_type, node_id, source_node_id, sink_node_id, clearing_price, price_unit_basis, currency_code, document_sha256, publication_order)` — CHECK enforces `right_type = 'obligation'` has `node_id IS NOT NULL` (nodal shadow price), `right_type = 'option'` has `(source_node_id, sink_node_id)` non-null (path-specific option clearing price), and `price_unit_basis IN ('per_mw_hour', 'per_mw_period', 'per_mw_calendar_day')`. Hosted-safe `OperatorRetainedFile` import plus `OfficialIsoApi` connector support (reusing D527/D532 provenance and RLS patterns).

#### Managed Domain & Connectors
- `OpenEtrm.MarketData.Iso`: `IsoMarketContract`, `IsoNetworkModel`, `IsoPricingNode`, `IsoLmpComponents`, `IsoAuctionDefinition`, `IsoAuctionClearingPrice`.
- Extend `PowerImportProtocol` and `PowerPriceClient` with opt-in multi-component feeds: PJM 60-minute DA (`da_hrl_lmps`), PJM native 5-minute RT (`rt_fivemin_hrl_lmps` / 5-minute settlement series) and hourly-integrated RT (`rt_hrl_lmps`) parsing `total_lmp`, `system_energy_price`, `congestion_price`, and `marginal_loss_price`; ERCOT 60-minute DA and 15-minute RT SPPs; plus hosted-safe file intake for synthetic/operator ISO price and auction clearing files. Existing `power_data.prices` single-scalar PJM/ERCOT jobs remain completely unaffected.

#### UI & API
- `GET/POST /api/iso/markets`, `/api/iso/network-models`, `/api/iso/nodes`, `/api/iso/lmp-components`, `/api/iso/auctions/clearing-prices` (read under `ReadMarketData`; write under `WriteMarketDefinitions`/`SealMarketDefinitions` or `ImportObservations`).
- Presentation-only shared-table views under **Reference Data → Power & ISO Markets** (ISO contracts & node registry) and **Markets → ISO LMPs & Nodes** (multi-component LMP viewer, server-paged Pnode/nodal mark search, and hosted-safe clearing-price file importer).

#### Acceptance Gate (Slice 1)
- Independent unit & DB checks: all 7 ISO market rules seeded synthetically and validated; MISO fixed-EST (`-18000`) produces exact 24 hours on spring-forward and fall-back dates; PJM/ERCOT produce 23/25 hours on DST transitions; PJM native 5-minute RT grid produces 276/288/300 intervals on 23/24/25-hour days; NYISO `-1` congestion sign identity verified; PJM 4-component LMP sum mismatch refuses atomically; nodal vs. option auction clearing price and `price_unit_basis` constraints (`per_mw_hour` vs. `per_mw_period` vs. `per_mw_calendar_day`) enforced; D238 replay and D375 historical cutoff visibility proven.

---

### Slice 2 — FTRs / CRRs / TCRs / TCCs — Obligations (Core Front-to-Back)

**Goal:** Full front-to-back lifecycle for linear transmission congestion obligations (PJM FTR, ERCOT CRR, MISO FTR, CAISO CRR, NYISO TCC, ISO-NE FTR, SPP TCR) with D417/D516 compliance, nodal Side reuse, unit-normalized MTA and forward-curve valuation, deterministic scenario risk, native participant-hour funding settlement plus separate monthly excess allocations, explicit reversed-path vs. sold-entitlement semantics, bulk auction award intake, and secondary transfers.

#### Managed Domain (`OpenEtrm.MarketData.Iso.Ftr`)
- `[EconomicDefinition("iso_node_congestion_side_v1")] public sealed record IsoNodeCongestionSide : Side`:
  - `[IdentityField]` properties: `IsoMarketKey`, `NodeId`, `SettlementMeasure`, `CongestionPayoffSign`, `TouProductKey`, `DeliveryFrom`, `DeliveryTo`, `IntervalMinutes`, `Currency`, `UnitQuantity` (`1 MW`), `PaymentRule`, `ValuationPolicy` (`nodal_congestion_curve_v1` | `mark_to_auction_nodal_v1`).
  - Generates exact native interval schedule via `PowerHours.Compile` + `TimeOfUse` over `[DeliveryFrom, DeliveryTo)`.
  - `DependenciesAt(snapshot)` declares only the exact node's forward congestion/SPP curve (or nodal MTA factor) for unsettled intervals; fully fixed past months declare zero live curve dependencies.
  - `PV(SideValuationContext)` resolves each hour via `IntervalPricing.Resolve` (actual captured DA component for released/ended hours; forward curve or `price_unit_basis`-normalized nodal MTA hourly rate for live hours), applies discounting and `SidePaymentState`.
- `[EconomicDefinition("iso_path_congestion_side_v1")] public sealed record IsoPathCongestionSide : Side`:
  - Used strictly for `path_spread_curve_v1` obligations marked directly by a corridor spread curve (`SourceNodeId`, `SinkNodeId`, zero nodal curve dependency).
- `[EconomicDefinition("iso_ftr_obligation_v1")] public sealed record IsoTransmissionRightInstrument : SidedInstrument`:
  - Composes `[+1 IsoNodeCongestionSide(Sink), -1 IsoNodeCongestionSide(Source), -1 FixedSide(AcquisitionCost)]` (nodal / MTA) OR `[+1 IsoPathCongestionSide(Source->Sink), -1 FixedSide(AcquisitionCost)]` (direct path spread). Always values **100% contractual gross Target Allocation** minus Acquisition Cost (zero per-path funding distortion inside unit PV).
  - Validates `SourceNode != SinkNode`, same ISO/clock/currency/TOU/term, ISO market rule admission, and exact D516 invariants (`SupportsQuantityScaling = true`, `InstrumentIdentityMap.Retain`).
  - **Path Direction vs. Entitlement Sign:**
    - `primary_auction` and `arr_self_schedule_zero_cost` strictly require `mw_quantity > 0`; counterflow ownership in the opposite direction is always booked as `+MW` on the explicitly reversed path `(Source = B, Sink = A)`.
    - `secondary_transfer` permits signed `mw_quantity != 0` (`+MW` buyer, `-MW` seller of the `(A -> B)` entitlement) with mandatory explicit `entitlement_settlement_basis IN ('gross_target_allocation_v1', 'iso_funded_passthrough_v1')` (Decision 3.4).
- **Native Participant-Hour Funding & Separate Excess Allocation Settlement:**
  - `IsoFtrAccountHourSettlement`: aggregates every active primary FTR target allocation for one `(iso_account_id, hour_start_utc)` into `NetTarget = sum(Target(i, h))`, applies the certified hourly funding ratio $r_h \in [0, 1]$ strictly to `NetTarget > 0` (billing `NetTarget <= 0` at 100%), and persists exact hourly `GrossPositiveTargets`, `GrossNegativeTargets`, `NetTarget`, `FundedAmount`, and `FundingShortfall`.
  - `IsoFtrPeriodExcessAllocation`: records separate subsequent period-level steps (`monthly_excess_allocation`, `annual_surplus_true_up`, `crr_balancing_account_distribution`) linked to the covered period without mutating hourly targets or hourly shortfalls.
  - Optional explicit trade/book attribution policy (`IsoFtrFundingAttributionPolicy`) and account-scoped forward funding overlay preserve the native `(ParticipantAccount, OperatingHour)` owner without modifying contractual `Instrument.PV`.
  - Supports both **Auction Awards** (`primary_auction`, staged bulk CSV/JSON import with explicit account-to-book mapping modeled after D529 STP intake and reviewed atomic booking) and **Secondary Bilateral Transfers** (`secondary_transfer`, with counterparty, legal agreement, `entitlement_settlement_basis`, and explicit payment terms).

#### Relational Schema (Proposed Additive Migration `NNNN_iso_ftr_obligations.sql`)
- `settlement_data.iso_accounts` (introduced here so Slice 2 FTR trades and participant-hour funding bind exact participant ISO accounts, reused by Slices 3–7): participant legal entity, ISO market, external market-participant/sub-account ID, account role (`ftr_participant`, `virtual_trader`, `generator`, `lse`, `qse`, `scheduling_coordinator`), effective dates.
- `trading.iso_ftr_sides` (deduplicated atomically by canonical `economic_digest` + full exact equality under lock), `trading.iso_ftr_instruments` (deduplicated atomically under D516), `trading.iso_ftr_memberships`, `trading.iso_ftr_trade_revisions` (per-trade `binding_id`, `mw_quantity`, `acquisition_kind`, `entitlement_settlement_basis`, `iso_account_id`, optional `auction_id`, `external_award_id`, `pinned_entitlement_trade_id` for `iso_funded_passthrough_v1`, book, legal entity, counterparty/ISO clearing entity; CHECK enforces `acquisition_kind NOT IN ('primary_auction','arr_self_schedule_zero_cost') OR mw_quantity > 0`).
- `trading.iso_ftr_award_intake_batches` & `trading.iso_ftr_award_intake_rows` (private RLS staging for bulk auction award import + reviewed booking receipts).
- `settlement_data.iso_ftr_hourly_funding_factors` (certified ISO hourly congestion funding ratios keyed by `(iso_market_code, hour_start_utc, revision)`) and `settlement_data.iso_ftr_period_excess_allocations` (separate monthly excess congestion, annual surplus true-up, and ERCOT CRR Balancing Account distributions by `(iso_account_id, period_from, period_to, allocation_kind, revision)`).
- `settlement_data.iso_ftr_account_hour_determinations`, `settlement_data.iso_ftr_trade_target_determinations`, and `settlement_data.iso_ftr_payments` (preserving native account-hour funded cash, trade-level contractual targets, pass-through bilateral cash, and auction-cost installment payments separately).

#### UI & API
- Dedicated **`Trading → ISO Power → FTRs & Auctions`** workbench (multi-view workspace following the `Risk` / `Facilities` pattern) using shared filterable tables (`renderDataGrid`):
  - **Auctions:** browse ISO auction rounds, nodal and path clearing prices (`per_mw_hour` / `per_mw_period` / `per_mw_calendar_day`), round-over-round clearing comparisons, and hosted-safe **Award intake** bulk staging with preview and reviewed atomic booking.
  - **FTRs / CRRs:** path portfolio filtered by ISO market, planning year/period, auction round, TOU class, and source/sink node, with server-side paging and drill-down into schedules and valuation policy.
  - **Account Funding:** native `(ParticipantAccount, OperatingHour)` netted target allocations, certified hourly funding ratios, shortfalls, and separate monthly/annual excess allocations (owned at participant-account scope rather than inside a single-trade Blotter drawer).
- `New trade → Power → FTR / CRR` guided booking ticket for manual single-path entry and secondary bilateral transfers (with explicit `entitlement_settlement_basis`), plus link tile to `FTRs & Auctions` for bulk auction award intake.
- **Blotter & Position inspection drawer:** booked FTR/CRR holdings appear alongside all other assets in the shared Blotter (with server-side paging/filtering for large nodal books), with the position drawer showing path summary, valuation policy, remaining/settled hours, contractual `TargetAllocationPv`, `AcquisitionCostPv`, `NetPresentValue`, and monthly/hourly schedule drill-down.
- **`Risk` workspace** automatically picks up nodal congestion factors and path spread factors through standard `ValuationPortfolio` base/up/down repricing—zero product-specific risk engine branches.

#### Acceptance Gate (Slice 2)
- Independent numerical oracles for:
  - **PJM participant-hour funding & separate monthly excess (PJM Manual 28 §8.4.3):**
    - *Offsetting paths in the same hour:* One participant account holding `+100` and `-80` in hour $h$ at `85%` hourly funding settles to `0.85 * 20 = 17` (NOT `85 - 80 = 5`).
    - *Alternating-sign hours in the same month:* One participant account with `+100` in hour 1 and `-80` in hour 2 at `85%` hourly funding settles to `85 - 80 = 5` (NOT `0.85 * 20 = 17`), followed by a separate monthly excess congestion allocation step and annual surplus true-up.
  - **Reversed path vs. sold entitlement regressions (both directions & both quantity signs):**
    - Primary `+1 MW` on `(A -> B)` (`+100` target, `+85` funded when un-offset at `85%`);
    - Primary `+1 MW` on reversed path `(B -> A)` (`-100` target, `-100` billed in full);
    - Secondary `-1 MW` on `(A -> B)` under `gross_target_allocation_v1` (`-100`, proving exact linear scaling);
    - Secondary `-1 MW` on `(A -> B)` under `iso_funded_passthrough_v1` (`-85`, distinct from reversed path `(B -> A)`'s `-100`);
    - Refusal of negative `mw_quantity` on `primary_auction`.
  - **MTA `price_unit_basis` oracles (`mark_to_auction_nodal_v1`):**
    - **ERCOT hourly-rate (`per_mw_hour`):** `2 USD/MW-hour` over `100` eligible `PeakWD` hours for `1 MW` = `200 USD` (`40` remaining unsettled hours = `80 USD`).
    - **PJM period-total/TOU (`per_mw_period`):** `3,520 USD/MW-month` over `352` eligible `OnPeak` hours = `10 USD/MWh` (`160` remaining unsettled `OnPeak` hours = `1,600 USD`), proving division by eligible TOU hours rather than all calendar hours.
    - Refusal on missing or mismatched `price_unit_basis`.
  - **PJM full-month DST & DA replay** (23-hour spring-forward and 25-hour fall-back days, `OnPeak` vs. `24H`, pro-rata monthly auction cost billing, partial-month DA fixing via `pjm_da_normal_release_replay_v1`), **ERCOT CRR Obligation** (`PeakWD` vs. `PeakWE`, upfront paid auction invoice clearing unpaid `FixedSide` PV), and **NYISO TCC** (`congestion_payoff_sign = -1`).
- **Mandatory D516 cross-book & cross-path reuse proof:**
  - Two books holding identical `(PJM, NodeA->NodeB, OnPeak, Term, AcquisitionPrice)` produce same `instrument_id`, distinct `binding_id`s, `UnitValuations == 1` per scenario.
  - Three paths `A->C`, `B->C`, `C->D` across books reuse the single `IsoNodeCongestionSide(C)` once per scenario and produce exact signed nodal deltas on `Node C` (`+MW_AC + MW_BC - MW_CD`).
- Bulk award import idempotency (D238), historical cutoff replay (D375), and book authorization isolation.

---

### Slice 3 — FTR / CRR Options, ARRs, Auction Bid Staging, and ISO Credit Assessment

**Goal:** Complete the congestion-rights lifecycle with bounded FTR/CRR Options (including explicit ERCOT §7.9.1.2 Resource-Node derating admission), Auction Revenue Rights (ARRs) with self-schedule conversion into FTRs, pre-auction bid portfolio staging, and market-specific ISO credit/collateral analytics.

#### Managed Domain
- **FTR / CRR Options (`IsoPathCongestionOptionSide`):**
  - `[EconomicDefinition("iso_path_congestion_option_side_v1")]` composed into `IsoTransmissionRightInstrument` with `-1 FixedSide(AcquisitionCost)`.
  - **Explicit Market & Settlement-Policy Admission Bounds:**
    - Enforces `iso_market.ftr_supports_options = true` (explicitly refuses NYISO TCC, ISO-NE FTR, SPP TCR).
    - **PJM / CAISO Options (`standard_da_spread_option_v1`):** Ended/released DA hours settle to $\max(0, \text{Sign}_{\text{ISO}}(A_{\text{sink}}(h) - A_{\text{source}}(h)))$.
    - **ERCOT Hub / Load Zone PTP Options (`ercot_crr_option_hub_lz_v1`):** Admitted strictly when `SinkNode.settlement_point_type IN ('HU', 'SH', 'AH', 'LZ', 'LZ_DC')`; ended DA hours settle to $\max(0, A_{\text{sink}}(h) - A_{\text{source}}(h))$. Attempting to book an ERCOT PTP Option sinking at a Resource Node (`RN`, `PCCRN`, `LCCRN`, `PUN`) under `ercot_crr_option_hub_lz_v1` refuses atomically with `ercot_resource_node_option_derating_unsupported`.
    - **ERCOT Resource-Node PTP Options (`ercot_rn_ptp_option_derated_v1`, ERCOT Nodal Protocols §7.9.1.2):** Explicitly bound when `SinkNode` is a Resource Node. Requires certified path/hour ERCOT billing determinants (`DeratingAmount >= 0`, `HedgeValue >= 0`) from `settlement_data.iso_billing_determinants` and computes exact §7.9.1.2 receipt for positive $\text{Target} = Q \cdot \max(0, A_{\text{sink}}(h) - A_{\text{source}}(h))$:
      $$\text{HolderReceipt} = \max\bigl(\text{Target} - \text{DeratingAmount},\; \min(\text{Target},\; \text{HedgeValue})\bigr)$$
      retaining `Target`, `DeratingAmount`, `HedgeValue`, `DeratingAdjustment = HolderReceipt - Target`, and `HolderReceipt` separately, and refusing settlement when determinants are missing (never silently falling back to unadjusted `Target`).
    - **ERCOT PTP Option with Refund:** Explicitly refused (`ercot_ptp_option_with_refund_unsupported`) until a dedicated tariff-versioned policy is specified and qualified.
  - **Option Valuation Models:**
    - `BachelierSpreadCall` (`bachelier_hourly_spread_option_v1`) on project-owned `LatticeDecimal` (`NormalDistribution.Cdf` + deterministic `NormalDistribution.Pdf` with 90-digit guard digits for deep-OTM stability), supporting `path_normal_spread_vol_v1` and `nodal_normal_vol_with_correlation_v1` (explicit correlation $\rho \in [-1, 1]$).
    - `mark_to_auction_option_v1` (consuming retained `price_unit_basis`: `per_mw_hour` directly for ERCOT; `per_mw_period / H_tou_period` for period-total auctions) and `path_option_mark_v1`.
  - **Option Direction vs. Sign:** `primary_auction` requires `mw_quantity > 0`; `+1 MW` on `(B -> A)` is a long reverse option ($\max(0, \text{Sign}(P_A - P_B))$), strictly distinct from `-1 MW` short bilateral option ($-\max(0, \text{Sign}(P_B - P_A))$) on `(A -> B)`, which is permitted only on `secondary_transfer`.
- **Auction Revenue Rights (`IsoArrInstrument`, `IsoArrSide`):**
  - Represents LSE-allocated ARR entitlements `(IsoMarket, SourceNode, SinkNode, TouClass, DeliveryYear/Period, Stage)` settling to the linked ISO FTR auction clearing price normalized by `price_unit_basis` (distributed across the delivery period per ISO schedule).
  - Explicit **Self-Schedule Conversion** command (`arr.convert_to_ftr`): converts a declared MW portion (`0 < ConvertedMw <= UnconvertedArrMw`) into a linked `IsoTransmissionRightInstrument` (Obligation, `mw_quantity = +ConvertedMw`, `acquisition_kind = 'arr_self_schedule_zero_cost'`) with conserved MW lineage, reducing net cash-settled ARR MW atomically.
- **Pre-Auction Bid Staging & Award Reconciliation:**
  - `trading.iso_auction_bid_portfolios` & `trading.iso_auction_bids` (immutable revisions of submitted price/MW bid blocks per auction round, reconciled against imported Slice 2 award batches to show cleared MW, rejected bids, clearing margin, and credit headroom).
- **ISO FTR Credit & Collateral Assessment (`IIsoCreditMethodology`):**
  - Following the explicit adapter pattern of [margin-adapters.md](../../margin-adapters.md) (`InternalEstimate` provenance, zero silent defaults), implements bounded clean-room calculators for:
    - `pjm_ftr_credit_v1`: per-path historical/MTA exposure plus explicit undiversified / minimum per-MWh floor (`$0.10/MWh` or versioned tariff parameter, passed explicitly from the pinned rule version—never hardcoded silently).
    - `ercot_crr_credit_v1`: forward auction exposure and negative-value obligation credit buffer using explicit certified parameters.

#### UI & API
- Extends **`Trading → ISO Power → FTRs & Auctions`** with:
  - **Bid Portfolios & Reconciliation:** stage pre-auction price/MW bid blocks per round and reconcile against imported Slice 2 award batches (cleared MW, rejected bids, clearing margin, and credit headroom).
  - **ARRs & Conversions:** view LSE-allocated ARRs by delivery year/stage and invoke reviewed `arr.convert_to_ftr` self-schedule conversions with conserved MW lineage.
  - **FTR / CRR Options:** inspect option holdings, explicit option settlement policy (`standard_da_spread_option_v1`, `ercot_crr_option_hub_lz_v1`, `ercot_rn_ptp_option_derated_v1`), and Bachelier/MTA valuation inputs.
- Extends **`Risk → Margin`** with an **ISO FTR Credit** methodology tab (`pjm_ftr_credit_v1`, `ercot_crr_credit_v1`, `InternalEstimate` provenance).

#### Acceptance Gate (Slice 3)
- Independent numerical verification of `BachelierSpreadCall` against high-precision quadrature across negative, zero, and positive forward spreads ($S \in \{-50, -5, 0, +5, +50\}$ USD/MWh, including deep-OTM non-negativity check), finite-difference Delta/Gamma/Vega checks, and exact convergence to $\max(0, S)$ as $\nu \to 0^+$.
- **ERCOT Option Admission & §7.9.1.2 Settlement Oracles:**
  - Refusal of ERCOT Resource-Node PTP Option under `ercot_crr_option_hub_lz_v1` and refusal of ERCOT `PTP Option with Refund`.
  - Hub/Load Zone ERCOT PTP Option succeeds under `ercot_crr_option_hub_lz_v1`.
  - Under `ercot_rn_ptp_option_derated_v1`: `Target = 100, Derating = 30, HedgeValue = 80` ⇒ `HolderReceipt = max(70, min(100, 80)) = 80`; `HedgeValue = 50` ⇒ `70`; `HedgeValue = 120` ⇒ `100`; missing determinants ⇒ explicit refusal.
- **Option MTA `price_unit_basis` Oracles (`mark_to_auction_option_v1`):** ERCOT `per_mw_hour` (`2 USD/MW-hr × 100 PeakWD hrs = 200 USD`) and PJM `per_mw_period` (`3,520 USD/MW-month / 352 OnPeak hrs × 160 remaining hrs = 1,600 USD`).
- **Option Direction vs. Sign Regressions:** `+1 MW` on `(B -> A)` vs. `-1 MW` secondary short on `(A -> B)`, plus refusal of negative `mw_quantity` on `primary_auction`.
- Market-rule refusal tests confirming NYISO/ISO-NE/SPP reject FTR Option bookings.
- ARR allocation -> partial self-schedule conversion -> FTR Obligation creation conservation proof (`CashArrMw + ConvertedFtrMw == AllocatedArrMw`, rejecting over-conversion).
- Bid-to-award reconciliation and ISO credit estimate reproducibility at historical cutoffs.

---

### Slice 4 — Virtuals and Convergence Bids (INCs, DECs, PJM UTC, ERCOT DAM PTP)

**Goal:** Capture, value (during the live DA-to-RT window), risk-manage, and settle daily virtual supply/demand and path convergence awards across ISOs while keeping flat-hourly virtual RT settlement distinct from native subhourly physical RT settlement.

#### Managed Domain (`OpenEtrm.MarketData.Iso.Virtuals`)
- `[EconomicDefinition("iso_virtual_energy_side_v1")] public sealed record IsoVirtualEnergySide : Side`:
  - Covers `INC` / `VirtualSupply` (direction `+1`: receives `DA_Price - RT_Price`) and `DEC` / `VirtualDemand` (direction `-1`: receives `RT_Price - DA_Price`).
  - Immutable hourly award schedule for one `(IsoMarket, OperatingDate, NodeId)` over the operating day's exact 23/24/25 native DST hours (`HourStartUtc`, `HourEndUtc`, `ClearedMw`, `ClearedDaPrice`), where `ClearedMw` is strictly constant across every subhourly interval within each cleared hour.
  - **Settlement rule by ISO virtual RT basis (distinct from native physical RT cadence):**
    - **5-minute native RT ISOs (PJM, MISO, NYISO, ISO-NE, SPP):** Because cleared virtual MW is constant across all twelve 5-minute intervals within each hour, hourly integrated RT LMP (the exact equal-weighted mean of the twelve 5-minute RT LMPs, e.g., PJM `rt_hrl_lmps` or exact aggregation from `rt_native_settlement`) preserves exact virtual payoff. Subhourly-varying schedules are explicitly refused on hourly-integrated RT sources.
    - **15-minute RT settlement ISOs (ERCOT RT SPP, CAISO FMM):** Explicit duration-weighted hourly mean of the four 15-minute RT SPPs/FMM LMPs (`IntervalPricing.Aggregate(..., IntervalAggregation.Hour)`), refusing incomplete 15-minute sets.
- `[EconomicDefinition("iso_virtual_path_side_v1")] public sealed record IsoVirtualPathSide : Side`:
  - Covers **PJM Up-to-Congestion (`UTC`)**: hourly payoff `MW * [(RT_MCC_sink - RT_MCC_source) - (DA_MCC_sink - DA_MCC_source)]` plus optional explicitly versioned marginal-loss component per effective PJM tariff (`pjm_utc_congestion_only_v1` vs. `pjm_utc_congestion_plus_loss_v1`).
  - Covers **ERCOT DAM PTP Obligation (`DAM_PTP`)**: hourly payoff `MW * [(RT_SPP_avg_sink - RT_SPP_avg_source) - (DA_SPP_sink - DA_SPP_source)]`.
- `IsoVirtualInstrument : SidedInstrument`: composes the virtual payoff Side (and explicit cleared-award `FixedSide` for the locked DA leg where separated from RT floating exposure so DA clearing vs. RT settlement cash flows remain inspectable).
- **Live Window Valuation & Risk:** Between DA clearing publication and RT delivery completion, unsettled hours value against explicit RT forward/intraday marks (or explicitly marked DART spread curves), exposing exact live MW delta to RT LMP/SPP; once RT hours end and actuals arrive, settled hours lock to realized DART P&L.
- **Bulk Daily Intake:** Staged CSV/JSON DA cleared-award importer grouping hourly rows into operating-day instruments atomically with D238 idempotency.

#### Relational Schema (Proposed Additive Migration `NNNN_iso_virtuals.sql`)
- `trading.iso_virtual_instruments`, `trading.iso_virtual_hourly_slots`, `trading.iso_virtual_trades`, `trading.iso_virtual_award_intake_batches`, `settlement_data.iso_virtual_determinations`.

#### UI & API
- Dedicated **`Trading → ISO Power → Virtuals`** workbench using shared filterable tables (`renderDataGrid`):
  - **Operating-Day Matrix:** inspect cleared DA awards (`INC`, `DEC`, `UTC`, `DAM_PTP`) across the exact 23/24/25 native DST hours alongside live RT forward/intraday marks and realized RT LMP/SPP settlements, with server-computed hourly and operating-day DART P&L.
  - **Daily Award Intake:** hosted-safe CSV/JSON DA cleared-award importer grouping hourly rows into operating-day strips with preview, account-to-book mapping, and D238 idempotent booking.
- Booked operating-day virtual strips remain visible in the cross-asset **Blotter** and flow natively into **`Risk`** intraday RT exposure repricing.

#### Acceptance Gate (Slice 4)
- Independent hourly oracles for PJM INC, DEC, and UTC (including 23/25-hour DST operating days, exact equivalence between equal-weighted 12x5-minute RT LMP aggregation and hourly-integrated RT LMP for flat virtual MW, and explicit marginal-loss policy toggle) and ERCOT Virtual Offer/Bid and DAM PTP (proving exact 4x15-minute RT SPP aggregation and refusal on missing 15-minute intervals).
- Intraday live DA-to-RT risk repricing check and complete DART P&L bridge (expected vs. realized).

---

### Slice 5 — ISO Settlement Statements, Charge-Code Reconciliation, Resettlements, and Disputes

**Goal:** Deliver the modular ISO settlement statement and charge-code reconciliation engine scoped in [iso-settlement-charges.md](../../iso-settlement-charges.md), wired directly to Slices 2–4 (reusing `settlement_data.iso_accounts` from Slice 2) and ready for Slices 6–7.

#### Relational Schema (Proposed Additive Migration `NNNN_iso_settlement_statements.sql`)
- Reuses `settlement_data.iso_accounts` (introduced in Slice 2) for participant account ownership and effective dates.
- `settlement_data.iso_charge_definitions`: exact versioned charge-code catalog per `(iso_market_code, charge_code, rule_version)` recording category (`energy_deviation`, `congestion_ftr`, `ancillary`, `uplift_make_whole`, `capacity`, `administration`), sign convention (`payable_negative` | `credit_positive`), currency, rounding policy, applicable runs (`initial`, `S5`, `S55`, `S180`, `final`, `true_up`), and calculation coverage (`independent_calculator` | `determinant_recalc` | `imported_official_only`).
- `settlement_data.iso_statement_batches` & `settlement_data.iso_statements`: source artifact SHA-256, statement ID, operating period, statement run type, revision number, `predecessor_statement_id`, explicit `revision_semantics IN ('replacement_total', 'incremental_delta')`, publication/knowledge time, invoice due date.
- `settlement_data.iso_statement_lines`: immutable official imported lines retaining native scope (`account`, `resource`, `pnode`, `path`, `ftr_award`), signed official amount, quantity/price determinants, and explicit `unmapped` preservation for unknown charge codes.
- `settlement_data.iso_billing_determinants`: private participant determinants (schedules, awards, meters, hourly FTR funding ratios, monthly excess allocations, ERCOT §7.9.1.2 Resource-Node option `DeratingAmount` / `HedgeValue` determinants, and ISO-published allocation factors) kept strictly separate from public `power_data` prices.
- `settlement_data.iso_reconciliation_runs` & `settlement_data.iso_reconciliation_variances`: matches shadow estimates from Slices 2–4 (PJM participant-hour FTR target allocation, hourly funding shortfall, and monthly excess charge codes; ERCOT CRR auction, Hub/LZ option, and §7.9.1.2 derated Resource-Node option charge codes; INC/DEC/UTC/DAM-PTP DA/RT energy & congestion codes) against imported official lines, decomposing variances explicitly into `quantity`, `price`, `funding_proration`, `option_derating`, `allocation_factor`, `rule_version`, `timing`, and `rounding`, while marking imported-only charges (e.g., PJM Operating Reserve / uplift, ERCOT RNU) explicitly as `imported_official_only` (never falsely claiming independent verification).
- `settlement_data.iso_disputes`: linked to exact statement line revision, dispute category, claimed delta, filing deadline, supporting evidence digest, and independent resolution state (`open`, `submitted`, `accepted`, `rejected`, `withdrawn`)—kept strictly independent of payment/invoice acceptance states.
- `settlement_data.iso_commercial_obligations` & `settlement_data.iso_payments`: reviewed acceptance of supported obligations, conserved replacement-total vs. incremental-delta net cash calculation (proving zero double-counting across resettlements), and payment allocations.

#### UI & API
- `Settlements → ISO Statements` workspace using shared filterable tables (`renderDataGrid`): statement register, run/resettlement chain comparison, line-level shadow vs. official reconciliation table, explicit coverage badges (`Independently calculated`, `Determinant recalculated`, `Official import only`, `Unmapped charge`), dispute drawer, and reviewed obligation acceptance.

#### Acceptance Gate (Slice 5)
- End-to-end synthetic PJM and ERCOT statement packs containing:
  - Independently calculated participant-hour FTR + monthly excess + ERCOT §7.9.1.2 derated Resource-Node option + Virtual charge lines alongside an imported-only uplift/admin allocation charge and an unknown charge code.
  - Replacement-total resettlement (`S+55` replacing `S+5`) AND incremental-delta resettlement (`S+180` billing only the delta), proving exact cash conservation and zero double-counting.
  - Mismatched LMP revision / funding-ratio / option-derating variance decomposition, stale review invalidation when new actuals or statements arrive, independent dispute vs. payment states, duplicate import idempotency (D238), and historical cutoff reproduction (D375).

---

### Slice 6 — ISO Capacity and Ancillary Services

**Goal:** Add first-class trading, valuation, risk, and settlement support for ISO capacity obligations/awards and ancillary service awards.

#### ISO Capacity (`OpenEtrm.MarketData.Iso.Capacity`)
- `[EconomicDefinition("iso_capacity_side_v1")] public sealed record IsoCapacitySide : Side` and `IsoCapacityInstrument : SidedInstrument`:
  - Supports explicit market-specific capacity contracts pinned to `ref_data.iso_markets`:
    - **PJM RPM:** BRA & Incremental Auctions, UCAP MW-day over June 1–May 31 delivery year (exact calendar day counts including leap days), Locational Deliverability Area (LDA) pricing node.
    - **NYISO ICAP:** Strip, Monthly, and Spot auctions, UCAP MW-month, Summer (May–Oct) and Winter (Nov–Apr) capability periods, NYCA/Locality zones.
    - **ISO-NE FCM:** Capacity Supply Obligation (CSO) MW-month by capacity zone.
    - **MISO PRA:** Seasonal Zonal Resource Credit (ZRC) MW-day by Local Resource Zone (LRZ).
    - **CAISO RA:** Monthly Net Qualifying Capacity (NQC) MW bilateral/central agreements.
    - **ERCOT:** Explicitly refused (`capacity_market_not_applicable`)—never silently defaulted.
  - Composes `+1 IsoCapacitySide` (floating/clearing price or accredited delivery value) and `-1 FixedSide` (auction clearing award price or bilateral contract strike), supporting D516 unit reuse across books and standard scenario delta to capacity clearing price curves.
  - Performance incentives/penalties (e.g., PJM Capacity Performance bonus/non-performance charges) reconcile through Slice 5 ISO settlement statements linked by resource/account rather than mutating fixed capacity terms.

#### Ancillary Services (`OpenEtrm.MarketData.Iso.Ancillary`)
- `[EconomicDefinition("iso_ancillary_service_side_v1")] public sealed record IsoAncillaryServiceSide : Side` and `IsoAncillaryServiceInstrument : SidedInstrument`:
  - Explicit service-type catalog per ISO (`reg_up`, `reg_down`, `reg_a`, `reg_d`, `spin_reserve`, `non_spin_reserve`, `ercot_rrs`, `ercot_ecrs`, `supplemental_reserve`, `ramp_up`, `ramp_down`), market timeframe (`DA` | `RT`), reserve zone/node, native interval grid (60m / 15m / 5m), awarded MW, clearing price (`ancillary_clearing_price`), and optional explicit mileage/performance factor series (required for PJM RegD/RegA performance-adjusted settlement; refused if omitted when required by the service rule).
  - Optional explicit foreign-key link to an owned `OperatingFacilities` asset (thermal generator or battery) for co-optimized revenue attribution without conflating ancillary service awards with energy delivery schedules.

#### Relational Schema, UI & Acceptance Gate (Slice 6)
- Proposed additive migration `NNNN_iso_capacity_and_ancillary.sql` (`trading.iso_capacity_*`, `trading.iso_ancillary_*`, `settlement_data.iso_capacity_determinations`, `settlement_data.iso_ancillary_determinations`).
- Dedicated **`Trading → ISO Power → Capacity & Ancillary`** view (delivery-year RPM/ICAP/FCM/PRA obligations and DA/RT ancillary awards with explicit links to `Operating facilities`), alongside `New trade → Power` entry tickets and cross-asset Blotter/Risk visibility.
- Independent numerical checks for PJM RPM leap-year MW-day totals, NYISO ICAP MW-month, ERCOT capacity refusal, PJM RegD capacity+mileage+performance score settlement, ERCOT ECRS/RRS DA clearing vs. Slice 5 statement reconciliation, and D516 cross-book unit reuse.

---

### Slice 7 — DA/RT Physical Energy Schedules, IBTs, and Real-Time Imbalance

**Goal:** Connect organized ISO physical energy operations (generator DA awards, load bids, Internal Bilateral Transactions, external interchanges, and metered RT deviations at native subhourly settlement cadence) to OpenETRM's existing physical power/PPA and operating-facility workflows and Slice 5 settlement reconciliation.

#### Managed Domain (`OpenEtrm.MarketData.Iso.Physical`)
- `IsoEnergyScheduleInstrument : SidedInstrument` composing:
  - `IsoDayAheadAwardSide`: cleared DA energy schedule (`DA_Award_MW * DA_LMP` on native hourly grid).
  - `IsoRealTimeImbalanceSide`: real-time deviation settlement paired at the ISO's **native physical RT settlement cadence** (`rt_physical_settlement_minutes`: **5-minute** in PJM, MISO, NYISO, ISO-NE, SPP, and CAISO RTD; **15-minute** in ERCOT and CAISO FMM), evaluating $\sum_{k} (\text{Metered\_MWh}_k - \text{DA\_Award\_MWh}_k) \cdot \text{RT\_Price}_k$ using `rt_native_settlement` prices (`power_data.component_prices`) and matching subhourly metered quantities (consuming existing `IntervalQuantities` / meter finality contracts from [meter-finality.md](../../meter-finality.md)). Hourly-integrated RT prices (`rt_hourly_integrated`) are explicitly refused for subhourly-varying physical imbalance unless an explicit hourly-meter tariff exemption is pinned.
- **Internal Bilateral Transactions (IBTs) and External Interchanges:** Explicit hub/node transfer schedules between participant ISO accounts (`source_account`, `sink_account`, `da_or_rt_market`, explicit schedule MW), tracked distinctly from bilateral physical PPAs so neither energy volumes nor cash settlements are double-counted.
- **Link to `OperatingFacilities` and `PpaInstrument`:** Resource-level DA awards and RT meters reference an existing facility/PPA resource ID explicitly (shared quantity observation, independent financial settlement owner per D417 and `docs/physical-lifecycle-design.md`).
- **End-to-End Shadow Settlement Closure:** Feeds DA energy, native 5-minute / 15-minute RT imbalance, and IBT determinants directly into Slice 5's ISO settlement reconciliation engine, closing the full front-to-back ISO power desk loop across all seven product families.

#### Relational Schema, UI & Acceptance Gate (Slice 7)
- Proposed additive migration `NNNN_iso_physical_schedules_and_imbalance.sql`.
- Dedicated **`Scheduling → Power → ISO Schedules & Dispatch`** entry alongside `REC inventory`, managing resource DA awards, IBTs, and 5-minute / 15-minute metered RT deviations linked to `Operating facilities` and `PPAs`.
- **PJM varying-output 5-minute RT settlement oracle:** Zero DA award, `2 MW` metered output at `100 USD/MWh` across the first six 5-minute intervals (`1 MWh`) and `0 MW` at `-100 USD/MWh` across the last six 5-minute intervals (`0 MWh`) ⇒ native 5-minute balancing settlement = `+100 USD` (explicitly proving hourly-averaged `1 MWh × 0 USD/MWh = 0 USD` is rejected and never computed).
- Independent synthetic cases for a PJM thermal/battery resource (hourly DA schedule + native 5-minute RT deviation + RegD ancillary award + participant-hour funded FTR hedge + RPM capacity obligation reconciled on a single multi-line PJM settlement statement with S+5 and S+55 resettlements) and an ERCOT resource (hourly DA award vs. 15-minute metered RT imbalance + CRR + ECRS + DAM PTP reconciled on an ERCOT settlement statement).

---

## 5. Security, Governance, UI, and Operational Contracts

### Authorization and Database Controls
- Every new table in `ref_data`, `market_data`, `power_data`, `trading`, and `settlement_data` is owned by `openetrm_security_owner`, enforces `ENABLE ROW LEVEL SECURITY` and `FORCE ROW LEVEL SECURITY`, carries `BEFORE UPDATE OR DELETE` immutability triggers (`market_data.guard_knowledge_receipt()`) on fact/revision tables, and exposes runtime access solely through `SECURITY DEFINER` `security.*` functions validated against `security.has_permission(...)`.
- Permission mapping reuses existing granular permissions without widening any role:
  - ISO market contracts & reference rules: `ReadMarketData` / `WriteReferenceData` / `SealReferenceData`.
  - Network models, Pnodes, LMP components, auction clearing prices, staged award/statement import: `ReadMarketData` / `WriteMarketDefinitions` / `ImportObservations`.
  - FTR, ARR, Virtual, Capacity, Ancillary, and Energy Schedule reads/booking: `ReadTrades` / `BookTrade` / `AmendTrade` (scoped by book & workspace).
  - Valuation & Risk runs: `ReadMarketData` + `ReadTrades` + `RunScenario`.
  - ISO settlement statements, reconciliation, disputes, and obligation acceptance (Slice 5): `ReadSettlementStatements` for reads, with explicit write/review permissions matching the D515/D523 counterparty statements authorization model.

### Presentation-Only GUI Navigation
ISO products span both the **shared cross-asset backbone** (`Blotter`, `New trade`, `Risk`, `Reference Data`) and **dedicated Power / ISO workbenches** whose working units are auction rounds, participant accounts, operating-day matrices, and ISO charge-code statements. Under [desk perspectives and skins](2026-12-06-desk-perspectives-and-skins-design.md), these registered views are curated together in the built-in **`Power & ISO`** perspective and can be composed into user- or assistant-proposed skins without crowding non-power desks:

- **Trading → ISO Power** (dedicated multi-view workbench, added slice by slice):
  - **`FTRs & Auctions`** (Slices 2–3): auction clearing explorer, pre-auction bid portfolios and bid-vs-award reconciliation, hosted-safe award intake, FTR/CRR obligation and option path book, ARR allocations and self-schedule conversions, and participant-account hourly congestion funding + monthly/annual excess allocations.
  - **`Virtuals`** (Slice 4): operating-day 23/24/25-hour DA-vs-RT matrix (`INC`, `DEC`, `UTC`, `DAM_PTP`), intraday live DART P&L, and bulk daily award intake.
  - **`Capacity & Ancillary`** (Slice 6): delivery-year RPM/ICAP/FCM/PRA obligations and DA/RT ancillary awards linked to `Operating facilities`.
- **Trading → New trade → Power:** `FTR / CRR`, `ARR`, `ISO Virtual`, `ISO Capacity`, `Ancillary Service`, `ISO Energy Schedule` (manual single-contract tickets plus link tiles to bulk intake workbenches; each added only in the slice that implements its backend contract—never shipping placeholder/inert forms).
- **Trading → Blotter:** cross-asset portfolio view across all booked ISO trades alongside swaps, futures, PPAs, gas, crude, and LNG, using server-side paging/filtering for high-cardinality FTR/Virtual books.
- **Markets → ISO LMPs & Nodes** (Slice 1): multi-component LMP browser (`Total`, `Energy`, `Congestion`, `Loss` at 5m/15m/60m cadences), server-paged Pnode/nodal mark search (distinct from the forward-curve card board), and hosted-safe clearing-price file importer.
- **Scheduling → Power:** `ISO Schedules & Dispatch` (Slice 7: DA awards, IBTs, 5m/15m metered RT deviations) alongside existing `REC inventory`.
- **Risk:** native integration into existing `Risk`, `P&L`, `Scenarios`, and `VaR` views (plus `ISO FTR Credit` methodology tab under `Risk → Margin` in Slice 3).
- **Settlements → ISO Statements** (Slice 5): statement register, charge-code reconciliation, S+5/S+55/S+180 resettlement chains, disputes, and commercial cash acceptance (kept distinct from bilateral counterparty `Statements`).
- **Reference Data → Power & ISO Markets** (Slice 1): ISO market contracts, TOU class bindings, versioned network models, Pnodes, and node remaps.
- Every view follows OpenETRM UI rules: shared filterable tables (`renderDataGrid`), server-computed totals/summaries, strictly factual and operational copy devoid of marketing slogans or filler, plain domain language (`display-labels.ts`), user-timezone timestamp formatting (`user-time-display.ts`, `zonedInput`/`zonedField`), date-only `UtcPaymentDay` for operating/payment days, and `<details>` "Audit & technical details" blocks for UUIDs, SHA-256 digests, and rule/model versions.

---

## 6. Explicit Boundaries and Non-Goals

To keep each slice focused, auditable, and free of speculative frameworks:

- **No redistributed third-party ISO data or credentials:** All public fixtures, tests, and demos use explicitly synthetic observations, network models, clearing prices, and statements. Connecting live ISO portals/APIs requires operator-supplied credentials and data-usage rights.
- **No DC-OPF / Simultaneous Feasibility Test (SFT) power-flow solver or automated ISO portal bid submission:** Pre-auction bid staging and award reconciliation manage commercial records and credit estimates; transmission power-flow optimization and external ISO portal execution remain outside the core ETRM scope.
- **No silent financial-accounting journal engine:** Slice 5 produces reconciled commercial obligations, payments, and variance evidence compatible with [accounting-policy-boundary.md](../../accounting-policy-boundary.md); GL posting periods, GAAP/IFRS recognition, and hedge accounting remain separate consumers.
- **No speculative plugin framework:** Every ISO market contract, valuation policy, option model, credit rule, and charge calculator is a typed, versioned, statically checked managed implementation added only when its slice has an executable consumer and independent tests.

---

## 7. Slice-by-Slice Verification and Review Matrix

Every slice must pass all of the following before merge:

1. **TDD & Independent Oracles:** Failing behavior tests written first; independent closed-form arithmetic oracles (separate from production valuation/reconciliation algorithms) covering normal days, 23/25-hour DST days, MISO fixed-EST days, NYISO `-1` sign, PJM native 5-minute varying-output RT imbalance, ERCOT 15-minute aggregation, MTA `price_unit_basis` normalization (`per_mw_hour` vs. `per_mw_period`), participant-hour FTR funding netting (offsetting paths + alternating-sign hours + separate monthly excess step), reversed-path vs. sold-entitlement semantics, ERCOT §7.9.1.2 Resource-Node option admission/derating, Bachelier spread-option quadrature/Greeks, and resettlement conservation.
2. **D417 & D516 Conformance Gates:** Reflection/composition checks verifying `SidedInstrument`/`Side` inheritance, `[EconomicDefinition]`/`[IdentityField]` completeness, atomic booking deduplication, separate `binding_id`s, `InstrumentIdentityMap.Retain`, and cross-book/cross-path `UnitValuations == 1` & shared nodal `Side` reuse proofs.
3. **Database Upgrade, RLS & Temporal Replay Checks:** Fresh migration plus upgrade-from-previous-schema verification, RLS isolation across books/workspaces/roles, D238 retry idempotency, and D375 historical `known_at` cutoff reproduction.
4. **Full End-to-End UI & API Verification:** Browser verification against the isolated preview database confirming plain domain labels, shared filterable tables, user-timezone displays, no browser financial arithmetic, and end-to-end workflows.
5. **Independent Adversarial Review:** Mandatory adversarial review covering authorization, temporal cutoffs, numerical precision, scenario reuse, and resettlement/conservation boundaries before publication, plus synchronized updates to `README.md`, `docs/architecture.md`, `docs/decisions.md`, `docs/plan.md`, `docs/front-to-back-coverage.md`, `docs/power-curve-composition.md`, `docs/iso-settlement-charges.md`, and `docs/verification.md`.
