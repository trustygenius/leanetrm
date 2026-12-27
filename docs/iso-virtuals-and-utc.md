# ISO Virtuals & Convergence Bids (INC / DEC / PJM UTC / ERCOT DAM PTP)

Status: merged on `master` in PR #560 (D574, migration `0538_iso_virtuals_and_utc.sql`; deployment qualification remains separate). Builds on merged Slice 1 ISO market topology, versioned pricing nodes, multi-component LMPs and auction clearing prices ([iso-topology-and-lmp.md](iso-topology-and-lmp.md), D548, merged in PR #523), merged Slice 2 ISO FTR/CRR/TCR/TCC obligations ([iso-ftr-obligations.md](iso-ftr-obligations.md), D561, merged in PR #542), and merged Slice 3 ISO FTR/CRR options, ARRs, auction bid staging and ISO credit ([iso-ftr-options-arrs-credit.md](iso-ftr-options-arrs-credit.md), D567, merged in PR #548). See [the phased FTR and ISO products design](superpowers/specs/2026-12-05-ftr-and-iso-products-design.md) for the seven-slice architecture.

This document defines the implemented Slice 4 contract for North American ISO/RTO **daily cleared operating-day virtual and convergence strips**: single-node **Virtual Supply (INC)** and **Virtual Demand (DEC)** across all seven ISOs (PJM, ERCOT, MISO, CAISO, NYISO, ISO-NE, SPP), two-node **PJM Up-to-Congestion (UTC)** with an explicit congestion-only vs. congestion-plus-marginal-loss settlement toggle, and **ERCOT DAM Point-to-Point (PTP) Obligation** strips settling against 4×15-minute Real-Time Settlement Point Prices (SPP).

## 1. Boundary and relationship to Slices 1–3 and the trade ledger

- Slice 1 (`ref_data.iso_markets`, `market_data.iso_pricing_nodes`, `power_data.component_sources`, `power_data.component_batches`, `power_data.component_prices`), Slice 2 (`settlement_data.iso_accounts`, `trading.iso_ftr_account_book_mappings`, `security.iso_ftr_scope`, `security.iso_ftr_visible`), and Slice 3 remain untouched as shared topology, RT LMP/SPP/FMM actuals, and participant-account foundations.
- The D542 official trade-ledger boundary (`trading_ledger.trades` `official` FK, `trading.trade_revisions`, `trading.publications`) remains untouched. Slice 4 persists virtual instruments, Sides, memberships, operating-day hourly slots, trade revisions, daily cleared award staging batches/rows/bookings, immutable DART settlement determination receipts, and D238 command receipts in 10 dedicated immutable, `FORCE ROW LEVEL SECURITY` tables owned by `openetrm_security_owner`.
- Migration `0538_iso_virtuals_and_utc.sql` declares `-- module: power` under the D570 Stage 0 module boundary rules (`docs/module-ownership.json`) and references `core` and `power` objects only.
- Virtual strips represent **financial cleared day-ahead vs. real-time arbitrage** (`INC`, `DEC`, `UTC`, `ERCOT DAM PTP`). They do not generate physical plant/facility delivery flows or mutate physical scheduling ledgers.

## 2. Managed domain contracts (`OpenEtrm.MarketData.Iso.Virtuals`)

Every virtual instrument derives from `SidedInstrument` (D417), marks economic identity fields with `[EconomicDefinition]` / `[IdentityField]` (D516), deduplicates atomically via `InstrumentIdentityMap.Retain` / `Intern`, and applies trade `quantityScale` externally once:

### 2.1 Operating-day DST compilation and exact hourly slots (`IsoVirtualHourlySlot`)

- Each strip pins one `OperatingDate` (`DateOnly`) and 1–25 exact UTC hourly slots (`HourStartUtc`, `HourEndUtc`, `HourBeginning`, `DstOccurrence`, `ClearedMw > 0`, `ClearedDaPrice`, optional `ClearedDaSourcePrice` / `ClearedDaSinkPrice`).
- Slots are validated strictly against the sealed ISO market's `PowerClock` via `IsoMarketContract.CompileDayAheadIntervals(opDate, opDate.AddDays(1), clock, TimeOfUse.All(60), [])`:
  - **Spring-forward DST** (e.g., PJM/NYISO/ISO-NE/ERCOT/CAISO/SPP `2020-03-08`): **23 hours** (missing local hour refused if supplied).
  - **Standard operating day**: **24 hours**.
  - **Fall-back DST** (e.g., PJM `2020-11-01`): **25 hours**, distinguishing both occurrences of local hour `HB 01` via `DstOccurrence = 1` and `DstOccurrence = 2`.
  - **Fixed-offset EST ISOs** (e.g., MISO `iso_miso_est` fixed UTC-05:00): **24 hours** even on North American spring-forward (`2020-03-08`) and fall-back (`2020-11-01`) dates.

### 2.2 Explicit product, settlement, RT source and valuation policies (`IsoVirtualPolicies`)

Zero silent defaults are allowed; every policy must align with the sealed `IsoMarketContract` (`IsoVirtualPolicies.ValidateContractAlignment`):

- **Product kinds (`IsoVirtualKind`):**
  - `virtual_supply` (INC): single-node virtual supply (`SinkNodeId` forbidden). Earns cleared DA price and pays floating RT price:
    $$\text{DART P\&L}_{\text{INC}} = \sum_{h} Q_h \cdot \left(P^{\text{DA}}_h - P^{\text{RT}}_h\right)$$
  - `virtual_demand` (DEC): single-node virtual demand (`SinkNodeId` forbidden). Pays cleared DA price and earns floating RT price:
    $$\text{DART P\&L}_{\text{DEC}} = \sum_{h} Q_h \cdot \left(P^{\text{RT}}_h - P^{\text{DA}}_h\right)$$
  - `up_to_congestion` (PJM UTC): two-node path (`SourceNodeId != SinkNodeId`), allowed only when the sealed ISO market is PJM (`pjm`); every other ISO is refused even when its LMP has separate energy, congestion and loss components. Pays cleared DA spread and receives signed RT spread:
    $$\text{DART P\&L}_{\text{UTC}} = \sum_{h} Q_h \cdot \left(S^{\text{RT}}_h - S^{\text{DA}}_h\right)$$
  - `dam_ptp_obligation` (ERCOT DAM PTP Obligation): two-node path (`SourceNodeId != SinkNodeId`), allowed only on ERCOT `single_spp` (`ercot_dam_ptp_spp_v1`). Pays cleared DA SPP spread and receives RT 4×15m SPP spread:
    $$\text{DART P\&L}_{\text{PTP}} = \sum_{h} Q_h \cdot \left(\left(\text{SPP}^{\text{RT}}_{\text{sink},h} - \text{SPP}^{\text{RT}}_{\text{source},h}\right) - S^{\text{DA}}_h\right)$$
- **Settlement policies (`IsoVirtualSettlementPolicy`):**
  - `energy_da_rt_spread_v1`: single-node INC/DEC against total RT LMP (or RT SPP on ERCOT).
  - `pjm_utc_congestion_only_v1`: two-node UTC settling on signed congestion spread $s \cdot (C_{\text{sink}} - C_{\text{source}})$ only; marginal-loss curves are explicitly refused.
  - `pjm_utc_congestion_plus_loss_v1`: two-node UTC settling on signed congestion plus marginal loss $s \cdot (C_{\text{sink}} - C_{\text{source}}) + (L_{\text{sink}} - L_{\text{source}})$.
  - `ercot_dam_ptp_spp_v1`: ERCOT DAM PTP Obligation settling on $\text{SPP}_{\text{sink}} - \text{SPP}_{\text{source}}$.
- **RT source policies (`IsoVirtualRtSourcePolicy`):** pinned against `IsoMarketContract.RtVirtualSettlementBasis`:
  - `hourly_integrated_rt_lmp_v1` (PJM, MISO, NYISO, ISO-NE, SPP): accepts hourly-integrated RT LMP (`rt_virtual_hourly_lmp`, 60m, `market = 'RT'`) OR exact 12×5-minute arithmetic mean (`rt_physical_interval_lmp`, 5m, `market = 'RT'`) aggregated via `IsoLmpEvaluator.AggregateSubhourlyToHourlyMean` in exact rational arithmetic. When both 60m and 12×5m observations exist for the same settled hour, they MUST agree exactly; any discrepancy refuses valuation with `iso_virtual_rt_source_conflict`, and multiple visible sources for the same `(node_id, series_role, interval_minutes)` refuse with `iso_virtual_rt_source_ambiguous` rather than silently selecting one.
  - `hourly_mean_15m_spp_v1` (ERCOT): requires all 4 aligned 15-minute `rt_physical_interval_lmp` (`market = 'RT'`) SPP intervals per settled hour. Any incomplete hour (e.g., 3×15m) refuses with `iso_lmp_incomplete_hour`.
  - `hourly_mean_15m_fmm_lmp_v1` (CAISO): requires all 4 aligned 15-minute `rt_fmm_lmp` (`market = 'FMM'`) intervals per settled hour.
- **Valuation policies for unsettled / intraday hours (`IsoVirtualValuationPolicy`):**
  - `intraday_rt_forward_mark_v1`: prices unsettled hours (`HourEndUtc > snapshot.ValuationAt`) using explicit RT forward curves (`rtNodeCurve` for INC/DEC; `rtSinkCurve` & `rtSourceCurve` for paths; optional `rtSinkLossCurve` & `rtSourceLossCurve` strictly under `pjm_utc_congestion_plus_loss_v1`), enforcing curve `PriceUnit` equality against the sealed ISO market energy unit (`iso_virtual_curve_unit`).
  - `explicit_dart_spread_mark_v1`: prices unsettled hours directly from an explicit `dartSpreadCurve` obeying the uniform side-independent market convention $\text{DART} = \text{DA} - \text{RT}$ ($P^{\text{RT}} = P^{\text{DA}} - \text{DART}$ for INC/DEC and $S^{\text{RT}} = S^{\text{DA}} - \text{DART}$ for UTC/PTP) so offsetting `INC` + `DEC` strips cancel identically to `0` PV and `0` Delta. Outright RT node curves are refused (`iso_virtual_curve`), and generic scenario shocks on outright RT curves never leak exposure onto a DART-spread-marked strip.

### 2.3 Two-Side composition & D516 reuse (`IsoVirtualInstrument`)

`IsoVirtualInstrument` composes two independent immutable `Side` subclasses:

- **Slot 0 — `IsoVirtualDaAwardSide` (`da_award`):** immutable cleared day-ahead cashflows (`+1` for `virtual_supply` / INC; `-1` for `virtual_demand` / DEC, `up_to_congestion`, and `dam_ptp_obligation`), zero market-curve dependencies.
- **Slot 1 — `IsoVirtualEnergySide` (`rt_energy`) or `IsoVirtualPathSide` (`rt_path`):** floating real-time / intraday mark leg (`-1` for `virtual_supply` / INC; `+1` for DEC, UTC, and DAM PTP), declaring only the curves actually needed by unsettled hours under the selected valuation and settlement policy. Settled actual-hour evidence flows through `PricingBindingIdentity` (`IsoVirtualActualBinding`), keeping `Side` economic identity purely contractual.
- Identical operating-day economic strips booked across multiple books or accounts reuse the exact `IsoVirtualInstrument` and `Side` records atomically by canonical SHA-256 identity with distinct per-trade `binding_id`s and external `quantityScale`.
- `IsoVirtualSettlementCalculator.BuildDetermination` builds an immutable exact-rational DART settlement receipt (`DaClearedCash`, `RtSettledCash`, `RealizedDartPnl`, `UnrealizedDartPnl`, `NetDartPnl`, settled/unsettled hour counts, `TotalClearedMwh`) with a deterministic 64-hex SHA-256 `InputSha256`. Hourly breakdown rows (`daCash`, `rtCash`, `dartPnl`) carry the instrument Side signs so `sum(daCash) == daClearedCash`, `sum(rtCash) == rtFloatingValue`, and `daCash + rtCash == dartPnl` on every operating hour.

### 2.4 Daily cleared virtual award intake (`IsoVirtualAwardIntake`)

- Closed-schema CSV and JSON parser bounded to **1 MB (`1,048,576` bytes)** and **10,000 rows per batch** (`iso_virtual_payload_too_large` / `iso_virtual_row_limit`), requiring explicit UTC `'Z'` or numeric timezone offsets on hourly timestamps and rejecting duplicate or colliding JSON keys, including repeated top-level `rows` properties. A duplicate wrapper never silently selects one award array.
- Validates every row against the sealed ISO market clock and policies (including exact path DA spread consistency $(P^{\text{DA}}_{\text{sink}} - P^{\text{DA}}_{\text{source}}) \cdot s = S^{\text{DA}}$ when both source and sink DA prices are provided), rejects unknown columns/fields and intra-batch duplicate external award IDs, and deterministically groups rows into bounded collision-free operating-day strip keys encoding `(externalAccountId, operatingDate, virtualKind, sourceNodeCode, sinkNodeCode, settlementPolicy, rtSourcePolicy, valuationPolicy, currencyCode)`.
- When booking staged strips via `POST /api/iso/virtuals/awards/book`, `trading.iso_virtual_award_rows.strip_key` and `trading.iso_virtual_award_bookings.strip_key` retain the exact up-to-256-character strip key, while `trading.iso_virtual_trade_revisions.external_strip_id` is deterministically bounded to `<= 128` characters preserving the trailing 16-hex strip hash so realistic ISO hub/node codes never hit the 128-character trade reference check constraint.

## 3. Database persistence, security, D238 and D375

Migration [0538_iso_virtuals_and_utc.sql](../db/migrations/0538_iso_virtuals_and_utc.sql) (`-- module: power`) applies directly after `0537_crude_parcels_assistant_page.sql` with zero rewrite or conversion of pre-existing business data:

- **10 immutable operational tables** (all owned by `openetrm_security_owner`, `ENABLE` + `FORCE ROW LEVEL SECURITY` with `owner_access` and deny-direct-read `private_storage` policies, and `immutable_record` trigger):
  - `trading.iso_virtual_sides`, `trading.iso_virtual_instruments`, `trading.iso_virtual_memberships`, `trading.iso_virtual_hourly_slots`, `trading.iso_virtual_trade_revisions`,
  - `trading.iso_virtual_award_batches`, `trading.iso_virtual_award_rows`, `trading.iso_virtual_award_bookings`,
  - `settlement_data.iso_virtual_determinations`,
  - `trading.iso_virtual_requests`.
- **11 `SECURITY DEFINER` functions** (owned by `openetrm_security_owner`, `SET search_path = pg_catalog`, `SET TimeZone = 'UTC'`):
  - **8 runtime-only RPCs** (`EXECUTE` granted exclusively to `openetrm_runtime`, revoked from `PUBLIC` and `openetrm_risk_worker`): `iso_virtual_check_request`, `iso_virtual_record_batch_receipt`, `iso_virtual_book`, `iso_virtual_stage_awards`, `iso_virtual_book_staged_strip`, `iso_virtual_read_award_batches`, `iso_virtual_record_determination`, `iso_virtual_read_determinations`.
  - **3 risk-worker-admitted read RPCs** (`EXECUTE` granted to `openetrm_runtime` and `openetrm_risk_worker`): `iso_virtual_position_scope`, `read_iso_virtual_positions`, `read_iso_virtual_evidence`.
- **Atomic SQL invariants:**
  - `iso_virtual_book` enforces sealed ISO market RT basis and currency alignment, single-node vs. two-node rules, complete source/sink/loss curve-slot validation, the 100k workspace trade ceiling (`FROM trading.trades t WHERE t.catalog_id = catalog`), D238 request idempotency/409 conflict, and canonical SHA-256 Side & Instrument deduplication (H1 backdate-safe) under `pg_advisory_xact_lock`.
  - `iso_virtual_stage_awards` provides zero-phantom-batch D238 staging: replaying the same `requestId` returns the first outcome (`replayed: true`), re-staging identical rows with a new `requestId` returns `insertedRows = 0, duplicateRows = N` without inserting a duplicate batch, conflicting facts on the same `(iso_account_id, operating_date, external_award_id)` refuse with `409 iso_virtual_award_conflict`, and partial-overlap strip re-imports refuse with `409 iso_virtual_award_partial_overlap`.
  - `iso_virtual_book_staged_strip` links a staged operating-day strip 1:1 to its booked trade within the same transaction, verifying uniform strip header fields, unit `quantity_scale = 1`, and exact slot alignment while refusing already-booked strips with `409 iso_virtual_award_booked`.
  - `iso_virtual_record_determination` deduplicates identical `(trade_id, binding_id, input_sha256)` determinations (`created: false`) and refuses mismatched facts (`409 iso_virtual_determination_conflict`). `POST /api/iso/virtuals/determinations/record` isolates snapshot-bound evaluation inside a rolled-back savepoint (`TemporaryView`) so the outer write transaction maintains a clean write context (`market_context_id IS NULL`).
- **D375 temporal & knowledge-cutoff isolation:** `iso_virtual_position_scope`, `read_iso_virtual_positions`, `read_iso_virtual_evidence` (reading `power_data.component_sources` / `component_batches` / `component_prices` filtered by `security.iso_ftr_visible`, explicit `cs.market` matching, and ambiguity checks across batched node chunks of ≤64), `iso_virtual_read_award_batches` (accepting optional `p_batch_ids` filtering with full reference/batch visibility checks), and `iso_virtual_read_determinations` strictly obey the pinned knowledge cutoff and effective time. Later RT LMP revisions (`provider_revision = 2`) never leak into earlier historical knowledge cutoffs. Determination reads bind the selected business context and require the referenced trade binding to be visible at both its business effective time and knowledge cutoff; a later cutoff cannot expose a future-effective trade's receipt in an earlier business view.

Migration [0556_iso_virtual_evidence_publications.sql](../db/migrations/0556_iso_virtual_evidence_publications.sql) (`-- module: power`) replaces `read_iso_virtual_evidence` without changing what it returns. The function first selects the candidate prices for the requested nodes, window and RT series, then asks `security.iso_ftr_visible` once for each distinct publication among those prices and their sources, instead of once per price row. Rows, order, refusals, ownership, settings and grants are unchanged. Before it, a page that values ISO virtuals made about 16 evidence reads, each testing visibility on up to about 2,600 rows from four publications. On a 4-CPU machine that took up to 1.7 s per read and about 10 s per page, which could outlast the 10 s the browser checks wait for a page ([verification](verification.md#iso-virtual-evidence-reads--2026-12-19)).

## 4. Authenticated HTTP API

All request DTOs enforce `[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]`, all `GET` routes enforce closed query-parameter allowlists (`422 iso_virtual_input`), and `Program.cs` plus `deploy/nginx.conf.template` configure a 4 MiB body limit on `/api/iso/virtuals/awards/import` and `/api/iso/virtuals/awards/book`.

| Method & Path | Permission | Purpose |
| --- | --- | --- |
| `GET /api/iso/virtuals/operating-hours` | `ReadTrades` | Compile exact 23h/24h/25h operating-day UTC slots and expected RT source policy from the sealed ISO market clock |
| `POST /api/iso/virtuals/book` | `BookTrade` | Book an operating-day virtual or UTC strip with D238 idempotency and D516 cross-book instrument deduplication |
| `GET /api/iso/virtuals/trades` | `ReadTrades` | List D375-visible booked virtual/UTC strips with optional `snapshotId`-bound DART P&L summary |
| `GET /api/iso/virtuals/trades/{tradeId}` | `ReadTrades` | Inspect a booked virtual/UTC strip's full 23h/24h/25h hourly matrix, Side breakdown, determinations, and valuation diagnostics |
| `POST /api/iso/virtuals/awards/import` | `ImportObservations` | Stage a bounded (1 MB / 10,000-row) CSV or JSON daily cleared virtual award batch |
| `GET /api/iso/virtuals/awards/batches` | `ReadTrades` | List D375-visible staged batches, grouped operating-day strips, and 1:1 booking status |
| `POST /api/iso/virtuals/awards/book` | `BookTrade` | Atomically book 1–200 selected staged strips into official virtual trades using mapped accounts/books |
| `POST /api/iso/virtuals/determinations/record` | `AmendTrade` | Evaluate and persist an immutable exact-rational DART settlement determination receipt with SHA-256 digest |
| `GET /api/iso/virtuals/determinations` | `ReadTrades` | Read D375-visible persisted DART settlement determination receipts |

## 5. Blotter, Generic Risk Engine & Presentation UI

- **Blotter & Position Directory (`iso_virtual`):** booked virtual and UTC strips display the `VIRTUAL` pill, half-open `[operatingDate, operatingDate + 1d)` delivery range, `DA cleared & RT floating` valuation note, dedicated `ISO virtual DART P&L` summary strip tile (per currency, never merged with swap PV, futures P&L, or FTR PV), per-row `unavailableReason` surfacing when RT actuals are missing/conflicting/incomplete, or when a node has several visible RT sources for the same role and interval (`iso_virtual_rt_source_ambiguous`), without failing cross-asset Blotter reads, and a docked detail pane showing plain domain labels, 23h/24h/25h hourly matrix (`HB 01 (2nd)` on fall-back DST), user-zone timestamps, **Record DART determination** button gated on `canAmendTrades` in working mode, and collapsible `Audit & technical details` with plain Side-role labels.
- **Generic `RiskEngine` & `--risk-worker` parity:** `PortfolioValuation`, `PortfolioRiskPreview`, `RiskTradeScope`, and `TradePositionFacts` load virtual portfolios via `IsoVirtualPortfolio.Prepare` with operating-day batched RT evidence reads and `InstrumentIdentityMap.Retain`. Generic market shocks produce exact intraday Delta on open hours only, exact loss-curve sensitivity toggle between `pjm_utc_congestion_only_v1` (zero loss Delta) and `pjm_utc_congestion_plus_loss_v1` (exact `+open MWh` sink loss Delta), strict dependency isolation and INC+DEC zero cancellation for `explicit_dart_spread_mark_v1`, and bit-identical durable async `--risk-worker` replay with zero ISO-specific shock code.
- **Markets → ISO LMPs & auctions:** adds two presentation-only tabs in `web/src/iso-virtuals-view.ts` (`iso-markets-model.ts` domain label maps):
  - **Virtuals & UTC**: filterable position table, operating-day detail card with 23h/24h/25h hourly matrix, live **Record DART determination** action, and manual operating-day booking form backed by `GET /api/iso/virtuals/operating-hours`, market-scoped pricing-node search and paging pinned to the selected reference and snapshot, policy-aware forward curve pickers (`rtNodeCurve` / `dartSpreadCurve` / `rtSourceCurve` & `rtSinkCurve` + optional loss curves), and `zonedField` payment-time input.
  - **Virtual award intake**: staged daily strips grid, CSV/JSON upload/paste staging form (`ImportObservations`), and account-filtered atomic multi-strip booking form (`BookTrade`) with separate explicit RT, DART or path/loss curve bindings for each selected strip. Both booking forms require a curve selection or an explicit **No curve (settled hours only)** choice; partial path/loss sets are refused. The backend still validates policies, units and pricing coverage, and refuses valuation when an unsettled hour lacks its required mark. All write controls hide cleanly for read-only `viewer` profiles.

## 6. Explicit remaining limitations (Slices 5–7)

- **ISO settlement statements, charge-code reconciliation (including virtual uplift / make-whole / BAL_INC / BAL_DEC / UTC uplift charge codes), resettlements and disputes** remain **Slice 5** ([iso-settlement-charges.md](iso-settlement-charges.md)).
- **ISO capacity markets** (PJM RPM, NYISO ICAP, ISO-NE FCM, MISO PRA, CAISO RA) and **ancillary services** remain **Slice 6**.
- **DA/RT physical energy schedules, internal bilateral transactions (IBTs) and real-time imbalance** remain **Slice 7**.
- Virtual credit/collateral adders (e.g., ISO virtual bid collateral requirements) and external live ISO portal submission remain future work beyond Slice 4.
- The other ISO readers of `0527`, `0533` and `0538` still call `security.iso_ftr_visible` on each row they consider. Migration `0556` changes only the evidence read; the others have not been measured on large books.

At a recorded close, holdings whose sealed ISO definition revision defines no series and no curve members, and so is never listed by a close, are read at the close's instant under the selected context's knowledge cutoff without pins (D602); background risk jobs still refuse them. See [ISO FTR obligations](iso-ftr-obligations.md).
