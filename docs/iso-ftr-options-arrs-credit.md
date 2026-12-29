# ISO FTR / CRR options, ARRs, auction bid staging, and ISO credit assessment

Status: merged on `master` (PR #554, D567, migration `0533_iso_ftr_options_arrs_bids_credit.sql`; deployment qualification remains separate). Builds on merged Slice 1 ISO market topology, versioned pricing nodes, multi-component LMPs and auction clearing prices ([iso-topology-and-lmp.md](iso-topology-and-lmp.md), D548, PR #531) and merged Slice 2 ISO FTR/CRR/TCR/TCC obligations ([iso-ftr-obligations.md](iso-ftr-obligations.md), D561, PR #554). See [the phased FTR and ISO products design](superpowers/specs/2026-12-05-ftr-and-iso-products-design.md) for the seven-slice architecture.

This document defines the implemented Slice 3 contract for North American ISO/RTO **FTR/CRR options** (capability-gated strictly to ISOs whose sealed market contract enables options—PJM, ERCOT, and any configured option-enabled ISO; explicitly refused in NYISO, ISO-NE, MISO, CAISO, and SPP when `ftr_supports_options = false`), **LSE Auction Revenue Rights (ARRs)** with atomic self-schedule conversion into zero-cost FTR obligations (`arr.convert_to_ftr`), **pre-auction bid portfolio staging** with live merit-order reconciliation against staged auction awards, and **clean-room ISO credit assessments** (`IsoPjmFtrCredit` / `pjm_ftr_credit_v1` and `IsoErcotCrrCredit` / `ercot_crr_credit_v1`) wired through the hosted-safe **Risk → Margin** workbench and `/api/iso/ftr/credit/evaluate`.

## 1. Boundary and relationship to Slices 1–2 and the trade ledger

- Slice 1 (`ref_data.iso_markets`, `market_data.iso_pricing_nodes`, `iso_auctions`, `iso_auction_clearing_prices`, `power_data.component_prices`) and Slice 2 (`settlement_data.iso_accounts`, `trading.iso_ftr_*`, `trading.iso_ftr_award_intake_*`) remain untouched as shared ISO topology, DA LMP, clearing mark, participant account, and FTR obligation foundations.
- The D542 official trade-ledger boundary (`trading_ledger.trades` `official` FK, `trading.trade_revisions`, `trading.publications`) remains untouched. Slice 3 persists option instruments/sides/memberships/trade revisions, certified ERCOT §7.9.1.2 billing determinants, ARR instruments/sides/allocations/conversions, and pre-auction bid portfolios in 12 dedicated immutable, `FORCE ROW LEVEL SECURITY` tables.
- ARR self-schedule conversions (`POST /api/iso/ftr/arrs/convert`) link each conversion atomically to a real Slice 2 zero-cost FTR obligation (`acquisition_kind = 'arr_self_schedule_zero_cost'`, `acquisition_price = 0`) matching the ARR's exact path, TOU class, delivery window, participant account, and book while conserving MW ($\text{converted} + \text{remaining} = \text{allocated}$). Converted MW never double-counts in Blotter PV or portfolio risk.
- ISO credit calculators (`pjm_ftr_credit_v1`, `ercot_crr_credit_v1`) carry `MarginResultKind.InternalEstimate` and `isOfficialClearingStatement = false`. They compute deterministic internal analytical estimates from explicitly supplied tariff parameters and booked positions without substituting official ISO collateral calls or mutating trade state.

## 2. Managed domain contracts (`OpenEtrm.MarketData.Iso.Ftr`)

Every financial instrument derives from `SidedInstrument` (D417), marks economic identity parameters with `[EconomicDefinition]` / `[IdentityField]` (D516), deduplicates atomically via `InstrumentIdentityMap.Retain` / `Intern`, and applies trade quantity externally once:

### 2.1 Deterministic Bachelier normal spread-call pricing (`BachelierSpreadCall`, `NormalDistribution`, `LatticeDecimal`)

- Transmission congestion spreads $\Delta = s \cdot (F_{\text{sink}} - F_{\text{source}})$ routinely take negative or zero values, making log-normal Black-76 undefined. Slice 3 prices hourly spread options using the exact **Bachelier (normal) call model** in 30-digit fixed-point `LatticeDecimal` (`NormalDistribution.Pdf` with 90-digit guard precision and `LatticeDecimal.BachelierCallUnitPrice`):
  $$C_{\text{Bachelier}}(S, K=0, \nu) = \begin{cases} \max(S, 0), & \nu = 0 \\ S \cdot \Phi\!\left(\frac{S}{\nu}\right) + \nu \cdot \phi\!\left(\frac{S}{\nu}\right), & \nu > 0 \end{cases}$$
  where $S$ is the signed expected hourly spread, $\nu = \sigma_{\text{spread}} \sqrt{T} \ge 0$, and for nodal normal volatility inputs:
  $$\sigma_{\text{spread}} = \sqrt{\sigma_{\text{sink}}^2 + \sigma_{\text{source}}^2 - 2\rho\,\sigma_{\text{sink}}\sigma_{\text{source}}}, \quad \rho \in [-1, 1]$$
- Exact `LatticeDecimal.FromRatio(SignedRatio)` converts arbitrary-precision rational forwards to 30-digit fixed-point without IEEE-754 intermediate loss. Deep out-of-the-money evaluation remains strictly non-negative, smooth, and matches an independent composite Simpson's numerical quadrature oracle within $10^{-10}$.

### 2.2 FTR / CRR options (`IsoPathCongestionOptionSide` & `IsoTransmissionRightInstrument.CreateOption`)

- **ISO capability gating:** refuses booking whenever `IsoMarketContract.FtrSupportsOptions == false` (`iso_ftr_options_unsupported`), blocking NYISO, ISO-NE, MISO, CAISO, and SPP option booking in both domain and SQL.
- **Explicit option settlement policies (`IsoFtrOptionSettlementPolicy`):**
  - `standard_da_spread_option_v1`: standard DA non-negative spread option $\max(0, s \cdot (\text{DA}_{\text{sink}} - \text{DA}_{\text{source}}))$ for non-ERCOT option-enabled ISOs (e.g., PJM).
  - `ercot_crr_option_hub_lz_v1`: ERCOT Hub / Load Zone PTP Option. Enforces `sinkSettlementPointType` $\in \{\text{HU}, \text{LZ}, \text{SH}, \text{AH}\}$ (`ercot_option_settlement_point`); refuses Resource-Node sinks.
  - `ercot_rn_ptp_option_derated_v1`: ERCOT Protocols §7.9.1.2 Resource-Node PTP Option. Enforces `sinkSettlementPointType` $\in \{\text{RN}, \text{PCCRN}, \text{LCCRN}, \text{PUN}\}$ (`ercot_rn_option_settlement_point`). For due/settled operating hours, requires certified hourly billing determinants (`DeratingAmountPerMw` and `HedgeValuePerMw`) in `settlement_data.iso_billing_determinants` and refuses with `ercot_rn_option_determinants_missing` rather than silently substituting un-derated SPP spreads. Reports `DeratingAdjustment` explicitly alongside `TargetAllocationPv`, `AcquisitionCostPv`, and `NetPresentValue`.
  - **ERCOT Option with Refund (`option_with_refund`)**: explicitly refused (`ercot_option_refund_unsupported`).
- **Explicit option valuation policies (`IsoFtrOptionValuationPolicy`):**
  - `bachelier_hourly_spread_option_v1`: prices unsettled hours using `BachelierSpreadCall` with explicit `VolatilityInputMode` (`path_normal_spread_vol_v1` with path curve + normal spread vol, or `nodal_normal_vol_with_correlation_v1` with source/sink forward curves + nodal normal vols + correlation $\rho \in [-1, 1]$). Repriced generically in `RiskEngine` and `--risk-worker` with strictly positive Gamma for long options and negative Gamma for short secondary options.
  - `mark_to_auction_option_v1`: prices unsettled hours from the latest D375-visible cleared `right_type = 'option'` path mark normalized via `IsoAuctionMarkNormalizer` (`per_mw_hour`, `per_mw_period`, `per_mw_calendar_day`).
  - `path_option_mark_v1`: prices unsettled hours directly from an explicit non-negative path option forward mark curve (no volatility parameters required).
- **Composition & trade validation:** `IsoTransmissionRightInstrument.CreateOption` composes `path_congestion_option` (`IsoPathCongestionOptionSide`, `+1`) and `acquisition_cost` (`IsoFtrAcquisitionSide`, `-1`). `primary_auction` requires strictly positive MW; `secondary_transfer` permits positive or negative MW with explicit `entitlementSettlementBasis`; `arr_self_schedule_zero_cost` is refused for options.

### 2.3 LSE Auction Revenue Rights (`IsoArrSide`, `IsoArrInstrument`, `IsoArrConversion`)

- `IsoArrInstrument` (`SidedInstrument`) composes a single `arr_revenue` `IsoArrSide` (`+1`) pinning the ISO market, `(sourceNodeId, sinkNodeId)`, TOU grid, allocation `StageCode` (e.g. `Stage 1A`, `Stage 1B`, `Stage 2`), and `LinkedAuctionId`.
- Values remaining unconverted cash ARR MW from the linked FTR auction's D375-visible obligation clearing prices (nodal sink minus source signed by `CongestionPayoffSign`, or path obligation mark) normalized across exact eligible TOU hours.
- `IsoArrConversion.ValidateAndPlan` enforces exact MW conservation: $0 < Q_{\text{convert}} \le Q_{\text{allocated}} - Q_{\text{converted}}$ (`iso_arr_over_conversion` on overflow). Fully converted ARRs (`RemainingCashArrMw == 0`) value to exact `0` so Blotter and portfolio PV never double-count alongside the linked zero-cost FTR obligations.

### 2.4 Pre-auction bid staging & merit-order reconciliation (`IsoAuctionBidReconciler`)

- Reconciles an immutable pre-auction bid portfolio revision (1–500 bid blocks with explicit `bidPricePerMw`, `priceUnitBasis`, `rightKind`, `bidMw`, `estimatedCreditRequired`, and optional `creditLimit`) against staged Slice 2 auction awards for the same `(isoAccountId, auctionId)` in merit order (highest bid price first, deterministic tie-break on bid ordinal):
  - Classifies each bid line as `ClearedFull`, `ClearedPartial`, or `Rejected`, computing exact `ClearedMw`, `RejectedMw`, `ClearingPricePerMw`, and `ClearingMarginPerMw = BidPricePerMw - ClearingPricePerMw`.
  - Surfaces awards without matching bid blocks as `UnmatchedAward` lines and computes exact `TotalBidMw`, `TotalClearedMw`, `TotalRejectedMw`, `TotalUnmatchedAwardMw`, `TotalEstimatedCreditRequired`, and `CreditHeadroom = CreditLimit - TotalEstimatedCreditRequired`.

### 2.5 Clean-room ISO FTR / CRR credit methodologies (`IsoFtrCreditMethodologies.cs`)

- **`PjmFtrCreditMethodology` (`MarginMethodFamily.IsoPjmFtrCredit`, version `pjm_ftr_credit_v1`):**
  - Requires explicit pinned `ParameterSetVersion`, `MinimumPerMwhFloor` ($\ge 0$), and `UndiversifiedAdderPerMwh` ($\ge 0$) — zero silent tariff defaults (`iso_credit_parameters`).
  - Evaluates booked PJM FTR obligations and options in scope (explicitly listing non-PJM positions in `excludedPositions`), computing path exposure (historical/MTA/mark-to-market adverse move plus unpaid acquisition obligations), per-MWh minimum floor, undiversified adder, and credit headroom against optional `PostedCreditLimit`.
- **`ErcotCrrCreditMethodology` (`MarginMethodFamily.IsoErcotCrrCredit`, version `ercot_crr_credit_v1`):**
  - Requires explicit pinned `ParameterSetVersion`, `ForwardAuctionExposureMultiplier` ($\ge 0$), `NegativeObligationBufferMultiplier` ($\ge 1$), and `MinimumPerMwhFloor` ($\ge 0$).
  - Applies the negative-value buffer strictly to negative-value CRR **obligations** (zero negative-value buffer on long CRR **options**), combining forward auction exposure, floor, and unpaid acquisition cost with deterministic SHA-256 input/output audit digests.
- Both methodologies list a position the close cannot value in `excludedPositions` with its reason; the requirement and headroom then leave out its exposure. A position in scope on a node with two visible day-ahead sources refuses the whole assessment with `422 iso_ftr_da_source_ambiguous` instead, because the conflict must be resolved and an exclusion would understate the requirement.
- Both methodologies return `MarginResultKind.InternalEstimate` and `IsOfficialClearingStatement = false`.

## 3. Database persistence, security, D238 and D375

Migration `db/migrations/0533_iso_ftr_options_arrs_bids_credit.sql` upgrades directly from `0532` with zero conversion of pre-existing business data:

- **12 immutable operational tables**: `trading.iso_ftr_option_sides`, `trading.iso_ftr_option_instruments`, `trading.iso_ftr_option_memberships`, `trading.iso_ftr_option_trade_revisions`, `settlement_data.iso_billing_determinants`, `trading.iso_arr_sides`, `trading.iso_arr_instruments`, `trading.iso_arr_allocations`, `trading.iso_arr_conversions`, `trading.iso_auction_bid_portfolios`, `trading.iso_auction_bids`, and `trading.iso_slice3_requests`.
- Every table is owned by `openetrm_security_owner`, enforces `ENABLE` + `FORCE ROW LEVEL SECURITY` with `owner_access` and deny-direct-read `private_storage` policies, and attaches `immutable_record` (`market_data.guard_knowledge_receipt()`).
- **14 `SECURITY DEFINER` functions** (all owned by `openetrm_security_owner`, `SET search_path = pg_catalog`, `SET TimeZone = 'UTC'`):
  - **8 runtime-only RPCs** (`EXECUTE` granted exclusively to `openetrm_runtime`, explicitly revoked from `PUBLIC` and `openetrm_risk_worker`): `iso_slice3_check_request`, `iso_ftr_book_option`, `iso_ftr_record_billing_determinants`, `iso_arr_allocate`, `iso_arr_convert_to_ftr`, `iso_ftr_save_bid_portfolio`, `iso_ftr_read_bid_portfolios`, `iso_ftr_read_billing_determinants`.
  - **6 risk-worker-admitted read RPCs** (`EXECUTE` granted to `openetrm_runtime` and `openetrm_risk_worker`): `iso_ftr_option_position_scope`, `read_iso_ftr_option_positions`, `read_iso_ftr_option_evidence`, `iso_arr_position_scope`, `read_iso_arr_positions`, `read_iso_arr_clearing_evidence`.
- **Atomic SQL invariants:**
  - `iso_ftr_book_option` enforces `m.ftr_supports_options = true`, verifies ERCOT sink `settlement_point_type` directly from `market_data.iso_pricing_nodes`, checks the 100k workspace trade ceiling (`FROM trading.trades t WHERE t.catalog_id = catalog`), and deduplicates canonical SHA-256 sides and instruments under `pg_advisory_xact_lock`.
  - `iso_arr_convert_to_ftr` acquires the transaction advisory lock, re-sums existing `trading.iso_arr_conversions` for the ARR trade, refuses over-conversion (`iso_arr_over_conversion`), atomically creates the linked Slice 2 zero-cost FTR obligation via `iso_ftr_book_obligation` with matching path/TOU/window/account/book, and records the conversion lineage row in the same transaction.
  - `iso_ftr_record_billing_determinants` requires `iso_market_code = 'ercot'`, `determinant_kind = 'ercot_rn_ptp_option_derating_v1'`, exact 1-hour intervals, non-negative `derating_amount_per_mw` and `hedge_value_per_mw`, RN/PCCRN/LCCRN/PUN sink node type, 64-char SHA-256 provenance digest, and natural-key D238 no-op or `409 iso_ftr_determinant_conflict`.
  - `iso_ftr_save_bid_portfolio` rejects option bids in non-option ISOs (`iso_ftr_options_unsupported`), validates positive MW and non-negative estimated credit, and enforces D238 idempotency and natural-key conflict (`409 iso_ftr_bid_conflict`).
- **D375 temporal & effective-date isolation:** option/ARR position scopes, evidence readers, ARR conversion history, bid portfolios, and billing determinants all filter by `security.iso_ftr_visible` and explicit `as_of` effective timestamps; historical reads see pre-conversion ARR MW cleanly and historical writes refuse.

## 4. Authenticated HTTP API

All request DTOs reject unmapped JSON members (`JsonUnmappedMemberHandling.Disallow`) and all `GET` endpoints enforce closed query-parameter allowlists (`422` on unknown/duplicate parameters). `Program.cs` and `deploy/nginx.conf.template` enforce a 4 MiB body limit on `/api/iso/ftr/bids/save` and `/api/iso/ftr/options/determinants/record`.

| Method & Path | Permission | Purpose |
| --- | --- | --- |
| `POST /api/iso/ftr/options/book` | `BookTrade` | Book an FTR/CRR option (Bachelier, MTA, or path mark; standard DA, ERCOT Hub/LZ, or ERCOT §7.9.1.2 RN derated) with D238 idempotency and D516 deduplication |
| `GET /api/iso/ftr/options/trades/{tradeId}` | `ReadTrades` | Read an FTR/CRR option's terms, sink settlement point type, and optional `snapshotId`-bound PV + derating breakdown |
| `POST /api/iso/ftr/options/determinants/record` | `ImportObservations` | Record 1–5,000 certified ERCOT §7.9.1.2 hourly `DeratingAmount` & `HedgeValue` billing determinants with SHA-256 provenance |
| `GET /api/iso/ftr/options/determinants` | `ReadTrades` | Read D375-visible certified ERCOT §7.9.1.2 billing determinants |
| `POST /api/iso/ftr/arrs/allocate` | `BookTrade` | Allocate an LSE Auction Revenue Right (ARR) pinned to a linked FTR auction and allocation stage |
| `GET /api/iso/ftr/arrs` | `ReadTrades` | Read D375-visible ARR allocations, remaining cash ARR MW, self-schedule conversions, and optional `snapshotId`-bound PV |
| `POST /api/iso/ftr/arrs/convert` | `BookTrade` | Atomically convert remaining cash ARR MW into a linked zero-cost Slice 2 FTR obligation with MW conservation |
| `POST /api/iso/ftr/bids/save` | `BookTrade` | Stage an immutable pre-auction bid portfolio revision (1–500 bid blocks) with optional credit limit |
| `GET /api/iso/ftr/bids` | `ReadTrades` | Read staged pre-auction bid portfolios with live backend merit-order reconciliation against staged awards |
| `POST /api/iso/ftr/credit/evaluate` | `ReadMarketData + ReadTrades + RunScenario` | Evaluate `IsoPjmFtrCredit` (`pjm_ftr_credit_v1`) or `IsoErcotCrrCredit` (`ercot_crr_credit_v1`) directly (also exposed through `POST /api/margin/evaluate` & `POST /api/margin/catalog`) |

## 5. Presentation UI

TypeScript remains presentation-only with plain domain labels (`display-labels.ts`), user-zone timestamps (`user-time-display.ts`, `zonedField`), and collapsible `Audit & technical details`:

- **Blotter & Position Directory**: lists `iso_ftr_option` (`FTR OPT` pill, `ISO FTR/CRR option PV` strip tile) and `iso_arr` (`ARR` pill, `ISO ARR PV` strip tile) alongside obligations, with docked detail panels showing option settlement/valuation/volatility policies, ERCOT sink SP type and §7.9.1.2 derating adjustment, and ARR allocated/converted/remaining MW plus self-schedule conversion tables. An option or ARR the close cannot value stays listed as **Not valued** with its reason in plain words, and totals exclude it.
- **New trade → Power → ISO FTR/CRR**: adds a capability-gated **Right kind** selector (`Obligation` vs. `Option`) that disables `Option` with a factual explanation for obligation-only ISOs (NYISO, ISO-NE, MISO, CAISO, SPP), displays ERCOT settlement-point tags on pricing nodes, exposes option settlement/valuation/volatility controls, and retains actor-scoped D238 recovery (`iso/ftr/options/book`).
- **Markets → ISO LMPs & auctions**: adds **Bid portfolios** (pre-auction staging + live merit-order reconciliation), **ARRs & conversions** (LSE ARR allocation, conversion history, and atomic self-schedule conversion form), and **FTR options & ERCOT §7.9.1.2** (certified determinants table gated on `ReadTrades`, intake form gated on `ImportObservations` so `editor` can record determinants without trade leakage).
- **Risk → Margin**: adds **ISO PJM FTR Credit (Clean-Room)** and **ISO ERCOT CRR Credit (Clean-Room)** to the methodology chooser with explicit tariff-parameter inputs, zero silent defaults, `INTERNAL ESTIMATE` banner, multi-currency summary cards, component/contract/excluded grids, and deterministic SHA-256 audit disclosures.

## 6. Explicit remaining limitations (Slices 5–7)

- **Virtuals and convergence bids** (INCs, DECs, PJM UTC, ERCOT DAM PTP) are merged on `master` in **Slice 4** (PR #560, [iso-virtuals-and-utc.md](iso-virtuals-and-utc.md), D574, migration `0538_iso_virtuals_and_utc.sql`; deployment qualification remains separate).
- **ISO settlement statements, charge-code reconciliation, resettlements and disputes** remain **Slice 5**.
- **Capacity markets** (PJM RPM, NYISO ICAP, ISO-NE FCM, MISO PRA, CAISO RA) and **ancillary services** remain **Slice 6**.
- **DA/RT physical energy schedules, IBTs and transmission scheduling** remain **Slice 7**.
- ERCOT **Option with Refund** (`option_with_refund`) is explicitly refused until a dedicated refund-cap protocol contract is scoped and verified.
- ISO credit calculators (`pjm_ftr_credit_v1`, `ercot_crr_credit_v1`) are internal analytical estimates (`MarginResultKind.InternalEstimate`), not official ISO collateral statements, and do not submit collateral postings or persist historical credit runs yet.
- FTR option payment liquidation schedules (`iso_ftr_payments`) remain scoped to obligations; option acquisition settlement recording and external live ISO portal bid/award upload remain future work.

At a recorded close, holdings whose sealed ISO definition revision defines no series and no curve members, and so is never listed by a close, are read at the close's instant under the selected context's knowledge cutoff without pins (D602); background risk jobs still refuse them. See [ISO FTR obligations](iso-ftr-obligations.md).
