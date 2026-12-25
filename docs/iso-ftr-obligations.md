# ISO FTR / CRR / TCR / TCC obligations

Status: merged on `master` (PR #554, D561, migration `0527_iso_ftr_obligations.sql`; deployment qualification remains separate). Builds on merged Slice 1 ISO market topology, versioned pricing nodes, multi-component LMPs and auction clearing prices ([iso-topology-and-lmp.md](iso-topology-and-lmp.md), D548, PR #531). See [the phased FTR and ISO products design](superpowers/specs/2026-12-05-ftr-and-iso-products-design.md) for the seven-slice architecture.

This document defines the implemented Slice 2 contract for front-to-back North American ISO/RTO transmission congestion obligation trading (**PJM FTR**, **ERCOT CRR**, **MISO FTR**, **CAISO CRR**, **NYISO TCC**, **ISO-NE FTR**, **SPP TCR**): D417/D516 `SidedInstrument`/`Side` modeling and cross-book/cross-path reuse, nodal/path-spread/mark-to-auction valuation, generic scenario-shock risk, upfront and pro-rata acquisition billing with payment liquidation, reviewed CSV/JSON auction award intake, and native participant-account operating-hour congestion funding.

## 1. Boundary and relationship to Slice 1 and the trade ledger

- Slice 1 (`ref_data.iso_markets`, `market_data.iso_market_tou_classes`, `iso_network_models`, `iso_pricing_nodes`, `iso_node_remaps`, `iso_auctions`, `iso_auction_clearing_prices`, `power_data.component_sources`, `power_data.component_prices`) remains untouched as the shared ISO topology, DA LMP and auction mark foundation.
- The D542 official trade-ledger boundary (`trading_ledger.trades` `official` FK, `trading.trade_revisions`, `trading.publications`) remains untouched. Slice 2 persists ISO FTR obligation terms, instruments, sides, memberships and trade revisions in dedicated immutable, RLS-enforced tables linked to `trading.trades` and `trading.trade_revisions`.
- Primary FTR/CRR/TCR/TCC obligations, zero-cost ARR self-schedules (`arr_self_schedule_zero_cost`), and secondary bilateral transfers (`secondary_transfer`) are distinct trade acquisition kinds with explicit quantity, billing and funding boundaries.

## 2. Managed domain contracts (`OpenEtrm.MarketData.Iso.Ftr`)

Every financial contract derives from `SidedInstrument` (D417), declares its economic identity via `[EconomicDefinition]` / `[IdentityField]` (D516), deduplicates via `InstrumentIdentityMap.Retain` / `Intern`, and carries zero silent defaults:

- **`IsoTransmissionRightInstrument` (`SidedInstrument`)**:
  - **Nodal decomposition (`nodal_congestion_curve_v1` and `mark_to_auction_nodal_v1`)**: composes three explicit signed memberships:
    1. `sink_congestion` (`IsoNodeCongestionSide`, coefficient `+s`, where $s \in \{+1, -1\}$ is the sealed `IsoMarketContract.CongestionPayoffSign`—`+1` for PJM/ERCOT/MISO/CAISO/ISO-NE/SPP and `-1` for NYISO);
    2. `source_congestion` (`IsoNodeCongestionSide`, coefficient `-s`);
    3. `acquisition_cost` (`IsoFtrAcquisitionSide`, coefficient `-1`).
    Multiple paths touching a shared node (for example `A → C`, `B → C`, `C → D` in the same ISO, TOU grid, delivery term and policy) share a single `IsoNodeCongestionSide` instance evaluated once per scenario in `RiskEngine`.
  - **Path-spread decomposition (`path_spread_curve_v1`)**: composes two signed memberships (`path_congestion` `IsoPathCongestionSide` with coefficient `+1`, and `acquisition_cost` `IsoFtrAcquisitionSide` with coefficient `-1`). Declares strictly its explicit corridor spread curve and **zero** nodal dependencies.
  - **Trade-term validation (`ValidateTradeTerms`)**:
    - `primary_auction`: requires `mwQuantity > 0`, refuses `secondary_bilateral_v1` billing, forbids `entitlementSettlementBasis` and `pinnedEntitlementTradeId`.
    - `arr_self_schedule_zero_cost`: requires `mwQuantity > 0`, `acquisitionPrice == 0`, refuses `secondary_bilateral_v1` billing, forbids `entitlementSettlementBasis` and `pinnedEntitlementTradeId`.
    - `secondary_transfer`: permits positive or negative non-zero `mwQuantity`, requires explicit `entitlementSettlementBasis` (`gross_target_allocation_v1` or `iso_funded_passthrough_v1`), and requires `pinnedEntitlementTradeId` strictly when `iso_funded_passthrough_v1` is selected.
  - **Breakdown evaluation (`EvaluateBreakdown`)**: returns exact `TargetAllocationPv`, `AcquisitionCostPv`, `NetPresentValue`, `TotalHours`, conservative `SettledHours` (minimum across constituent congestion sides) and `UnsettledHours`.
- **`IsoNodeCongestionSide` & `IsoPathCongestionSide` (`Side`)**:
  - Compile the exact half-open UTC eligible hour grid from `IsoFtrTouGridTerm` (structural value equality over clock fingerprint, interval cadence, weekly non-holiday/holiday masks and explicit holiday dates) and the ISO's published `PowerClock` (preserving 23-hour spring-forward and 25-hour fall-back DST days).
  - Resolve settled vs. unsettled hours under the explicit `IsoFtrActualRuleTerm`:
    - `pjm_da_normal_release_replay_v1`: an operating day's DA hours become due at D-1 13:30 in the market clock (PJM Manual 11 normal DA posting).
    - `interval_actual_due_v1`: an operating hour becomes due at its UTC end instant.
  - Refuse duplicate actuals for the same interval (`iso_ftr_actual`) and refuse missing past-due actuals (`interval_actual_missing`). Fully fixed past periods declare zero forward curve dependencies in `DependenciesAt`.
  - Under `mark_to_auction_nodal_v1`, unsettled hours price from the latest visible nodal clearing mark normalized via `IsoAuctionMarkNormalizer` (`per_mw_hour`, `per_mw_period`, `per_mw_calendar_day`) without requiring a forward curve; ties on `(clearingKnownAt, roundNumber)` refuse with `iso_ftr_mta_ambiguous`, and missing MTA marks refuse with `iso_ftr_mta_missing`.
  - A recorded close lists only the definition revisions it pins series or curve members from. An ISO definition revision whose transmission rights all value by `mark_to_auction_nodal_v1` defines neither, so no close lists it. At a recorded close such holdings read their revision at the close's instant under the selected context's knowledge cutoff, without pins or a close attestation (D602): a mark cleared after the close was captured but before that cutoff values them, so the same close can value them differently under later knowledge. A revision that defines series or curve members, or does not apply on the close's day, and is absent from the close still refuses with `market_inputs_missing`. Background risk jobs still refuse such holdings at a close.
- **`IsoFtrAcquisitionSide` (`Side`)**:
  - Retains immutable `BillingSchedulePolicy`, `PriceUnitBasis`, `TotalPerMwPrice`, explicit contract `DeliveryFrom`/`DeliveryTo` (`[IdentityField]`), and exact rational `Installments` summing to `1`:
    - `upfront_auction_invoice_v1`: single installment (`1/1`) at the explicit upfront payment instant (including before delivery start).
    - `pro_rata_monthly_installment_v1`: calendar-month installments weighted by exact eligible TOU hours per month, due at explicit `paymentLagDays` (`0..90`).
    - `pro_rata_daily_installment_v1`: operating-day installments weighted by exact eligible TOU hours per day (skipping zero-hour weekends/holidays and preserving 23h/25h DST weights), due at explicit `paymentLagDays` (`0..90`).
    - `secondary_bilateral_v1`: single bilateral installment (`1/1`) at the explicit settlement instant (permitted only on `secondary_transfer`).
  - Integrates with `PaymentSideState` / `CashflowBindingValuation`: recording exact payment allocations settles the installment's cashflow so paid upfront invoices drop `AcquisitionCostPv` to `0` and leave liquidation `NetPresentValue == TargetAllocationPv`.
- **Participant-account operating-hour funding (`IsoFtrFundingSettlement.cs`)**:
  - `IsoFtrAccountHourSettlement.Calculate`: aggregates active primary positions (`primary_auction` and `arr_self_schedule_zero_cost`, excluding `secondary_transfer`) on one `(isoAccountId, hourStartUtc)` into exact `GrossPositiveTargets`, `GrossNegativeTargets`, and `NetTarget`. Applies the hourly funding ratio $r \in [0, 1]$ strictly when $\text{NetTarget} > 0$:
    $$\text{Funded} = r \cdot \text{NetTarget}, \quad \text{Shortfall} = \text{Funded} - \text{NetTarget}$$
    When $\text{NetTarget} \le 0$ (net counterflow account-hour), $\text{Funded} = \text{NetTarget}$ and $\text{Shortfall} = 0$ (100% billed, matching PJM Manual 28 §8.4.3 / ISO revenue adequacy).
  - `IsoFtrFundingAttribution.AttributeShortfall`: optional trade-level attribution (`pro_rata_positive_targets_v1`) allocates the account-hour shortfall proportionally across positive-target trades with exact conservation ($\sum \text{AttributedShortfall} = \text{Shortfall}$) and zero shortfall on counterflow trades.
  - `IsoFtrPeriodFundingSummary.Summarize`: combines hourly determinations with separate period excess allocations (`monthly_excess_allocation`, `annual_surplus_true_up`, `crr_balancing_account_distribution`) without mutating historical hourly targets or shortfalls.
  - `IsoFtrSecondaryEntitlementSettlement.CalculateHour`: separates sold secondary entitlements under `gross_target_allocation_v1` vs. `iso_funded_passthrough_v1` from primary reversed-path ownership.
- **Generic scenario risk (`RiskEngine`)**:
  - `IsoFtrBlotter` and `IsoFtrPortfolio` supply `SidedInstrument` trades into `PortfolioRiskPreview` and the durable async risk worker (`--risk-worker`). Risk shocks curves generically on immutable scenario layers without ISO-specific shock paths; NYISO `-1` congestion sign inverts sink/source Delta automatically; `Gamma = 0` for linear obligations; cross-book holdings share one `Instrument` (`UnitPricerCalls == 1`) and cross-path holdings share one nodal `Side` per unique node (`UniqueSideCalculations`).

## 3. Database persistence, security, D238 and D375

Migration `db/migrations/0527_iso_ftr_obligations.sql` upgrades directly from `0526` with zero conversion of pre-existing business data:

- **15 immutable operational tables**: `settlement_data.iso_accounts`, `trading.iso_ftr_account_book_mappings`, `trading.iso_ftr_sides`, `trading.iso_ftr_instruments`, `trading.iso_ftr_memberships`, `trading.iso_ftr_trade_revisions`, `trading.iso_ftr_award_intake_batches`, `trading.iso_ftr_award_intake_rows`, `trading.iso_ftr_award_bookings`, `settlement_data.iso_ftr_hourly_funding_factors`, `settlement_data.iso_ftr_account_hour_determinations`, `settlement_data.iso_ftr_trade_target_determinations`, `settlement_data.iso_ftr_period_excess_allocations`, `settlement_data.iso_ftr_payments`, and `trading.iso_ftr_requests`.
- Every table is owned by `openetrm_security_owner`, enforces `ENABLE` + `FORCE ROW LEVEL SECURITY` with `owner_access` and deny-direct-read `private_storage` policies, and attaches `immutable_record` (`market_data.guard_knowledge_receipt()`).
- **20 `SECURITY DEFINER` / helper functions** (all owned by `openetrm_security_owner`, `SET search_path = pg_catalog`, `SET TimeZone = 'UTC'`):
  - **14 runtime-only RPCs** (`EXECUTE` granted exclusively to `openetrm_runtime`, explicitly revoked from `PUBLIC` and `openetrm_risk_worker`): `iso_ftr_check_request`, `iso_ftr_record_batch_receipt`, `iso_ftr_save_account`, `iso_ftr_save_account_mapping`, `iso_ftr_book_obligation`, `iso_ftr_stage_award_batch`, `iso_ftr_link_award_booking`, `iso_ftr_record_funding_factors`, `iso_ftr_record_account_hour_determination`, `iso_ftr_record_excess_allocation`, `iso_ftr_record_payment`, `iso_ftr_read_accounts_and_mappings`, `iso_ftr_read_award_batches`, `iso_ftr_read_funding`.
  - **3 risk-worker-admitted read RPCs** (`EXECUTE` granted to `openetrm_runtime` and `openetrm_risk_worker`): `iso_ftr_position_scope`, `read_iso_ftr_positions`, `read_iso_ftr_node_evidence`.
  - **3 owner-only internal helpers** (`EXECUTE` revoked from `PUBLIC`, `openetrm_runtime`, and `openetrm_risk_worker`): `iso_ftr_scope`, `iso_ftr_visible`, `iso_ftr_gcd`.
- **Atomic SQL invariants**:
  - `iso_ftr_book_obligation` validates sealed `definition_revision_id`, curve/contract membership in `market_data.curve_members`, canonical SHA-256 `side_hash`/`instrument_hash` deduplication under an advisory transaction lock, and `secondary_bilateral_v1` prohibition on primary/ARR trades.
  - `iso_ftr_record_payment` atomically validates installment ordinal bounds (`iso_ftr_payment_ordinal`), exact arbitrary-precision rational installment cashflow ($\text{coeff} \times Q_{\text{MW}} \times P_{\text{inst}} \times \frac{n_{\text{alloc}}}{d_{\text{alloc}}}$), non-zero sign direction (`iso_ftr_payment_direction`), and cumulative conservation ($|\text{cum}| \le |\text{contractual}|$, `iso_ftr_payment_conservation`), preventing overpayment and zero-cost ARR payments.
  - `iso_ftr_record_account_hour_determination` verifies account/market/currency, funding factor identity, per-trade `(trade_id, binding_id, iso_account_id, source_node_id, sink_node_id, mw_quantity)` parity, and natural-key uniqueness (`iso_ftr_acct_hour_det_uk`) with D238 no-op or `409 iso_ftr_funding_conflict`.
  - `read_iso_ftr_node_evidence` refuses ambiguous multiple DA hourly LMP sources for the same node (`iso_ftr_da_source_ambiguous`): trading reads return only the positions on that node as **Not valued**, credit estimates leave them out and list them in `excludedPositions`, and risk and funding refuse the request; it keeps `knownFrom` nullable for uncertified facts without fabricating timestamps, and breaks equal-time MTA auction ties deterministically.
- **D238 idempotency**: every write stores its canonical command-envelope SHA-256 hash and first outcome in `trading.iso_ftr_requests`, including a parent `book_staged_awards` receipt wrapping multi-row award bookings so exact retries replay atomically and subset/modified retries on the same `request_id` return `409`.
- **D375 temporal & effective-date isolation**: pinned historical views fail closed on cross-catalog mismatch (`security.iso_ftr_visible`), require an explicit effective-date `as_of` on `iso_ftr_position_scope` (`knowledge_coverage`), hide future-effective trades on `GET /api/iso/ftr/trades/{tradeId}` (`404`), hide post-cutoff records, and refuse writes (`422 iso_ftr_historical`).
- **Role / capability isolation**: `ReadMarketData`-only `viewer` receives `403` on `/api/iso/ftr/catalog`; market-data `editor` (`ImportObservations` / `WriteMarketDefinitions` without `ReadTrades`) receives `200` on `/api/iso/ftr/catalog` with `legalEntity*` masked to `null`, empty books/mappings/parties/primary trades, and explicit `capabilities` flags.
- **Assistant pages**: `blotter_new_ftr` and `blotter_iso_ftr` were registered in `assistant.prompt_pages` by migration `0527` (migrated to `assistant.prompt_panel_scopes` by D562 / migration `0528`) and are classified in `PageReports.NotSupported` (no AI assistant tools or write permissions granted).

## 4. Authenticated HTTP API and retained award intake

All request DTOs reject unmapped JSON members (`JsonUnmappedMemberHandling.Disallow`) and all `GET` endpoints enforce closed query-parameter allowlists (`422` on unknown or repeated parameters). No silent defaults are applied: booking requires explicit `definitionRevisionId`, `actualRuleVersion`, `paymentLagDays` (`0..90`, for pro-rata or default MTA periods), and `upfrontPaymentAtUtc` (for upfront/secondary billing). Funding determination computes payoffs strictly from certified DA hourly LMP actuals in `power_data.component_prices`—caller payoff overrides are disallowed. `Program.cs` and `deploy/nginx.conf.template` enforce a 4 MiB body limit on `/api/iso/ftr/awards/import`, `/api/iso/ftr/awards/book`, `/api/iso/ftr/funding-factors/record` (and their `/examples/exchange/` counterparts).

| Method & Path | Permission | Purpose |
| --- | --- | --- |
| `GET /api/iso/ftr/catalog` | `ReadMarketData` (+ scoped SQL check) | Read visible ISO accounts, explicit `capabilities`, and (when `ReadTrades` is granted) account-book mappings, books, parties, curves, auctions and `primaryEntitlementTrades` |
| `POST /api/iso/ftr/accounts/save` | `WriteMarketDefinitions` | Register an immutable ISO participant account (`ftr_participant`, `virtual_trader`, `generator`, `lse`, `qse`, `scheduling_coordinator`) |
| `POST /api/iso/ftr/account-mappings/save` | `BookTrade` | Map an ISO participant account to a trading book and counterparty |
| `POST /api/iso/ftr/book` | `BookTrade` | Book a primary auction FTR/CRR/TCR/TCC obligation, zero-cost ARR self-schedule, or secondary transfer with atomic D516 Side/Instrument deduplication |
| `GET /api/iso/ftr/trades/{tradeId}` | `ReadTrades` | Read a single FTR trade's terms, recorded payments (with backend-formatted amounts), and optional `snapshotId`-bound PV breakdown (omitted when `snapshotId` is absent) |
| `POST /api/iso/ftr/awards/import` | `ImportObservations` | Stage a retained CSV or JSON auction award file (1 MB UTF-8 cap, closed 14-column schema, SHA-256 verification, trims fields, refuses `secondary_bilateral_v1`) |
| `GET /api/iso/ftr/awards` | `ReadTrades` | Read staged award batches and rows with human TOU display names and booking links |
| `POST /api/iso/ftr/awards/book` | `BookTrade` | Atomically book reviewed staged award rows under an explicit account-book mapping and parent D238 receipt |
| `POST /api/iso/ftr/funding-factors/record` | `ImportObservations` | Record immutable hourly ISO congestion funding ratios ($0 \le n/d \le 1$) with provenance SHA-256 |
| `POST /api/iso/ftr/funding/determine` | `AmendTrade` | Determine participant-account + operating-hour netted congestion funding strictly from certified DA hourly LMP actuals and the visible hourly funding factor |
| `POST /api/iso/ftr/excess-allocations/record` | `AmendTrade` | Record a separate monthly excess congestion, annual surplus true-up, or CRR balancing-account distribution |
| `POST /api/iso/ftr/payments/record` | `AmendTrade` | Record an acquisition installment payment with atomic SQL ordinal, sign-direction, and cumulative conservation enforcement |
| `GET /api/iso/ftr/funding` | `ReadTrades` | Read hourly funding factors, account-hour determinations and period excess allocations (with `isLatestRevision`), and backend-computed period funding summaries |

### Retained auction award file format

Closed 14-field CSV or JSON (`[...]` or `{"rows":[...]}`): `external_award_id`, `external_account_id`, `source_node_code`, `sink_node_code`, `tou_class_code`, `delivery_from`, `delivery_to`, `mw_quantity`, `clearing_price`, `price_unit_basis`, `billing_schedule_policy`, `valuation_policy`, `acquisition_kind`, `currency_code`. Rejects files exceeding `1,048,576` UTF-8 bytes, SHA-256 mismatches, extra/missing columns, duplicate JSON keys, `source == sink`, non-positive primary MW, non-zero ARR clearing price, and `secondary_bilateral_v1`.

## 5. Presentation UI

All pricing, TOU schedules, funding arithmetic and payment totals execute in the managed backend. TypeScript screens render via shared tables (`data-grid.ts`, `regular-table.ts`), plain domain labels (`display-labels.ts`), user-zone timestamp helpers (`user-time-display.ts`, `zonedField`), date-only contractual dates, capability-gated forms, and collapsible `Audit & technical details` disclosures:

- **Blotter & Position Directory**: lists `iso_ftr_obligation` holdings with the `FTR` badge, human market/TOU labels, exact `ISO FTR/CRR PV` summary strip tile, and a docked FTR detail pane showing `Target allocation PV`, `Acquisition cost PV`, `Net present value`, settled/unsettled hour counts, recorded payments table, and payment entry form (with signed cashflow guidance). A holding the close cannot value stays listed as **Not valued** with its reason in plain words (for example "No cleared auction mark for part of its delivery at this close"), and totals exclude it.
- **New trade → Power → ISO FTR/CRR obligation**: explicit-input ticket covering market, participant account, source/sink nodes, TOU class, valuation policy, explicit actual-fixing rule, billing schedule policy (with `secondary_bilateral_v1` restricted to secondary transfers), explicit lag/upfront payment timestamp, primary-trade selector by human `TR-...` reference for passthrough secondary transfers, and D238 retry recovery.
- **Markets → ISO LMPs & auctions**: adds **Award intake** (participant accounts, account-book mappings, CSV/JSON award staging with 1 MB UTF-8 cap, staged awards DataGrid and atomic reviewed booking) and **Account funding** (hourly funding factors with SHA-256/file provenance hashing, participant-account operating-hour funding determination and separate excess allocations with Latest/Superseded revision status, and backend-computed period summaries). Every form and data query is gated strictly by the backend `capabilities` contract so `editor` operates staging and funding-factor capture cleanly without trade or legal-entity leakage.

## 6. Explicit remaining limitations (Slices 4–7)

- Slice 2 implements **obligation** FTR/CRR/TCR/TCC trades. **FTR/CRR options** (deterministic 30-digit Bachelier spread-option model, option MTA, ERCOT Hub/LZ vs. §7.9.1.2 RN derating), **LSE ARRs** with atomic `arr.convert_to_ftr`, **pre-auction bid staging**, and **clean-room PJM/ERCOT credit assessment** are merged on `master` in **Slice 3** (PR #554, [iso-ftr-options-arrs-credit.md](iso-ftr-options-arrs-credit.md), D567, migration `0533_iso_ftr_options_arrs_bids_credit.sql`).
- **Virtuals and convergence bids** (INCs, DECs, PJM UTC, ERCOT DAM PTP) are merged on `master` in **Slice 4** (PR #560, [iso-virtuals-and-utc.md](iso-virtuals-and-utc.md), D574, migration `0538_iso_virtuals_and_utc.sql`; deployment qualification remains separate).
- **ISO settlement statements, charge-code reconciliation, resettlements and disputes** remain **Slice 5**; **capacity and ancillary services** remain **Slice 6**; **DA/RT physical energy schedules and IBTs** remain **Slice 7**.
- Secondary entitlement trades (`iso_funded_passthrough_v1` and `gross_target_allocation_v1`) validate trade terms, pin the underlying primary trade reference, and provide the domain settlement calculator (`IsoFtrSecondaryEntitlementSettlement`), while full downstream bilateral invoice generation and statement matching remain follow-up settlement scope.
- External live ISO portal scraping and AI assistant read/write tools for `blotter_new_ftr` / `blotter_iso_ftr` remain future work.
