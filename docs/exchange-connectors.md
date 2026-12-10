# Exchange, market-data and clearing connectors

Status:
- Managed domain interfaces (`OpenEtrm.MarketData.Connectors`), clean-room wire
  adapters (`OpenEtrm.Api.Connectors`), explicitly synthetic loopback proxies
  and managed verification checks are **merged on master in PR #468** (D519).
- Persisted PostgreSQL staging for settlements and clearing statements
  (`db/migrations/0478_exchange_intake.sql`), explicit contract mappings,
  reviewed atomic promotion into native `market_data.observations` (with linked
  `corrects_id` chains), clearing-statement reconciliation endpoints and the
  `Markets → Exchange intake` shared-table workspace are **merged on master in
  PR #471** (D527).
- Persisted PostgreSQL trade-capture (STP) staging, external account-to-book
  mappings and reviewed atomic native futures booking
  (`db/migrations/0480_exchange_stp_intake.sql`, `ExchangeStpStore`,
  **Executions (STP)** and **Account mappings** tabs in `Markets → Exchange
  intake`) are **merged on master in PR #477** (D529).
- Reviewed application of later exchange revisions to an already-booked trade
  (`db/migrations/0491_exchange_execution_amendments.sql`, **Changes after
  booking**) is **merged on master in PR #513** (D543).
- Hosted-safe retained-file / payload import (`OperatorRetainedFile` across
  settlements, clearing statements, CME FIXML, ICE FIX 4.4 and Broker JSON with
  4 MiB Kestrel/Nginx request body limits and drag-and-drop UI) and live
  internal-book clearing reconciliation (`Mode = "InternalBooks"`,
  `db/migrations/0484_exchange_contract_mappings_read.sql`, dual ECharts
  comparison charts) are **merged on master in PR #488** (D532).
- Regional exchange intake positive `quote_multiplier` staging and promotion,
  exact `therm_ec`/`therm_us` enforcement (refusing bare `"therm"`), bounded
  clean-room CSV/JSON regional settlement adapters/proxies (AECO, UK NBP, TTF,
  EEX) and `POST /api/interval-series/import/regional-power` (EPEX SPOT 60m/15m
  23h/24h/25h captured-IANA DST power interval import, 4 MiB body limit) are
  **merged on master in PR #554**
  ([D564](decisions.md#d564--regional-exchange-intake-quote-multipliers-exact-therms-and-dst-power-interval-import),
  migration `0530_regional_exchange_intake_multipliers.sql`; deployment
  qualification remains separate).
- Reviewed STP booking for futures options and cleared swaps, persistent FIX
  sessions, scheduled connector polling jobs, live exchange sandbox
  qualification and hosted deployment remain **planned** work.

## Licensing and clean-room boundary

LeanETRM is published under the Apache-2.0 license. That source license grants
**no exchange API access, market-data redistribution rights, clearing-house
connectivity or vendor methodology license**.

- **Zero proprietary artifacts:** this repository ships no proprietary exchange
  SDKs, binaries, restricted XSD/FIX data dictionaries, copyrighted parameter
  files, real settlement histories or credentials.
- **Public-convention clean-room adapters:** wire parsers implement clean-room
  handling of public protocol concepts (FIXML 5.0 SP2 `TrdCaptRpt`, FIX 4.4
  `35=AE` framing with `BodyLength`/`CheckSum` verification, bounded HTTPS/JSON
  intake) alongside wrappers over existing reference and ISO power collectors.
- **Explicit synthetic loopback proxies:** each connector family ships with an
  in-process synthetic `HttpMessageHandler` proxy (`Synthetic*ProxyHandler`)
  containing only neutral, explicitly synthetic examples. Synthetic proxies
  require explicit opt-in (`AllowSyntheticLoopback: true`), restrict endpoints
  to loopback hosts (`127.0.0.1` / `localhost`), emit
  `X-OpenEtrm-Synthetic-Proxy: true` and stamp
  `ConnectorProvenanceKind.SyntheticProxy`. Official-mode adapters refuse any
  response carrying `X-OpenEtrm-Synthetic-Proxy` rather than accepting a proxy
  as an official exchange feed. In hosted mode (`hosted-pilot`), all synthetic
  exchange intake and synthetic margin-proxy API routes are disabled
  (`403 exchange_synthetic_forbidden`) and hidden from the UI.
- **Non-affiliation:** references to CME, NYMEX, ICE, IFED, IFEU, CME Clearing,
  ICE Clear, PJM and ERCOT identify public markets and venues only; no
  affiliation, endorsement or certification is implied.

## Unified connector interfaces

All provider-agnostic contracts live in `src/OpenEtrm.MarketData/Connectors/` so
domain code stays isolated from HTTP, XML, FIX or provider-specific DTOs:

| Interface | Domain responsibility | Implemented adapters (`src/OpenEtrm.Api/Connectors/`) | Synthetic loopback proxy |
| --- | --- | --- | --- |
| `IExchangeTradeCaptureConnector` | Execution / STP trade capture intake (`TradeCaptureQuery` -> `TradeCaptureBatch`) | `CmeStpTradeCaptureAdapter` (FIXML `TrdCaptRpt`), `IceTradeCaptureAdapter` (FIX 4.4 `35=AE`), `BrokerDropCopyTradeCaptureAdapter` (`openetrm_trade_capture_v1` JSON for arbitrary venues/FCMs) | `SyntheticCmeStpProxyHandler`, `SyntheticIceTradeCaptureProxyHandler`, `SyntheticBrokerDropCopyProxyHandler` |
| `IMarketSettlementConnector` | Daily settlement, final contract settlement and index-fixing intake (`SettlementPriceQuery` -> `SettlementPriceBatch`) | `CmeSettlementPriceAdapter`, `IceSettlementPriceAdapter`, `RegionalSettlementPriceAdapter` (AECO, UK NBP, TTF, EEX; D564) | `SyntheticCmeSettlementProxyHandler`, `SyntheticIceSettlementProxyHandler`, `SyntheticRegionalSettlementProxyHandler` |
| `IIntervalPriceConnector` | Sub-hourly / hourly ISO/RTO power price intake (`IntervalPriceQuery` -> `IntervalPriceBatch`) | `IsoPowerIntervalConnector` (wraps existing [`PowerPriceClient`](../src/OpenEtrm.Api/PowerPriceClient.cs) for PJM & ERCOT and future ISOs) | Loopback `HttpMessageHandler` in checks |
| `IReferenceDataConnector` | Unqualified venue product/contract reference intake (`ReferenceCaptureRequest` -> `ReferenceCaptureResult`) | `CmeReferenceDataConnector` (wraps [`CmeReferenceCapture`](../src/OpenEtrm.Api/CmeReferenceCapture.cs)), `IceReferenceDataConnector` (wraps [`IceReferenceCapture`](../src/OpenEtrm.Api/IceReferenceCapture.cs)) | Existing CME/ICE offline capture fixtures |
| `IClearingStatementConnector` | EOD clearing-house / FCM position, VM and IM statement intake (`ClearingStatementQuery` -> `ClearingStatementBatch`) | `CmeClearingStatementAdapter`, `IceClearingStatementAdapter` | `SyntheticCmeClearingStatementProxyHandler`, `SyntheticIceClearingStatementProxyHandler` |

## Shared safety, provenance and D238 idempotency contracts

Every connector intake follows the same fail-closed guarantees, enforced centrally
by [`ExchangeConnectors`](../src/OpenEtrm.MarketData/Connectors/ExchangeConnectors.cs)
for both built-in adapters and future installation-owned plugins:

1. **Exact provenance receipts (`ConnectorBatchReceipt`):** every batch records
   `ConnectorId`, `ProviderCode`, `ProvenanceKind` (`OfficialExchangeApi`,
   `OperatorRetainedFile`, `SyntheticProxy`), explicit `RequestId`, strict UTC
   `StartedAtUtc` / `CompletedAtUtc` (`>= 1970-01-01T00:00:00Z`, microsecond
   precision), canonical `InputSha256` / `OutputSha256`, retained raw
   `ConnectorEvidenceDocument` SHA-256 digests and `TradingEnabled = false`.
   Raw intake never activates products, books trades or publishes market closes
   by itself.
2. **D238 execution idempotency (`TradeCaptureReconciler.Classify`):**
   - Exact same `(ProviderCode, ExchangeCode, ExecutionId, RevisionNumber)` with
     identical canonical `EconomicPayloadSha256` -> `IdempotentDuplicate` (no-op).
   - Same `(ProviderCode, ExchangeCode, ExecutionId, RevisionNumber)` with a
     different economic payload -> structured refusal `connector_execution_conflict`.
   - Higher `RevisionNumber` (across prior known records or within the same
     batch) -> `RevisionUpdate`.
   - Earlier `RevisionNumber` behind a higher known or earlier in-batch revision
     -> `connector_execution_conflict`.
3. **Date-only vs UTC instant fidelity:** `CapturedTradeExecution.ExecutedAtUtc`
   and `ExternalClearingStatement.AsOfUtc` parse strictly via `TradingInstant.Parse`
   (requiring explicit `Z` or `+00:00`, never date-only or host-local strings).
   `CapturedSettlementPrice.ObservedAtUtc` remains `null` when an exchange feed
   reports only a business date; connectors never invent a midnight UTC instant.
4. **Scope & immutability enforcement:** domain query/record types are getter-only
   immutable records (preventing partial `with`-expression invariant bypasses).
   Adapters and `ExchangeConnectors` reject returned executions, settlements or
   statements whose provider, exchange, account, clearing house, clearing firm,
   product list, business date or UTC window disagrees with the caller's explicit
   query, and never silently default missing revision numbers or price units.
5. **Transport and parser hardening (`ConnectorHttpGuard`):**
   - Official endpoints require non-loopback HTTPS without embedded URL
     credentials (blocking `localhost`, `*.localhost`, IPv4-mapped IPv6
     loopback, `0.0.0.0`, and `::`, and re-validating final URIs across any
     HTTP redirect); `ExchangeApiConnectionSettings.ToString()` hides secrets
     and credentials reject colons in `ClientId` or control characters.
   - Only complete HTTP `200 OK` responses are accepted; HTTP 401/403/429/204/206/5xx,
     network errors, mid-stream interruptions and client timeouts map to
     `connector_authentication`, `connector_entitlement`,
     `connector_rate_limit` and `connector_unavailable` without leaking raw
     provider error bodies.
   - Official mode refuses `X-OpenEtrm-Synthetic-Proxy` in response, content or
     trailing headers (including wrapped `PowerPriceClient` and
     `CmeReferenceCapture` paths).
   - JSON responses reject duplicate object properties, validate nested array
     element object kinds and obey explicit byte and record limits.
   - XML (FIXML) parsing disables DTD processing and external resolvers
     (`DtdProcessing.Prohibit`, `XmlResolver = null`), rejects unrecognized or
     mixed `<FIXML>`/`<Batch>` elements (such as ack/error elements), requires
     an explicit `Complete="true"|"false"` attribute, rejects multiple
     `<Batch>`/`<Instrmt>`/`<RptSide>` elements and rejects duplicate party roles.
   - FIX 4.4 parsing verifies exact `8=FIX.4.4`, canonical positive `9=BodyLength`,
     third-field `35=AE`, canonical positive tag numbers without leading zeros,
     explicit clearing house tag `9002` (never silently defaulted), and mod-256
     `10=CheckSum` over wire bytes, rejecting empty bodies, duplicate tags and
     unsupported pagination cursors.
   - `ExchangeConnectors.FetchIntervalsAsync` and `IntervalPriceBatch` enforce
     provider parity, exact `IntervalMinutes` duration, `PowerClock` operating-day
     window containment and non-overlapping UTC intervals; `CaptureReferenceAsync`
     verifies provider and requested product scope.
6. **Clearing statement reconciliation (`ClearingStatementReconciler.Reconcile`):**
   verifies exact clearing house, clearing firm, account, segregation class
   (`ClearingAccountClass`) and business date before comparing positions
   (`Matched`, `QuantityMismatch`, `PriceMismatch`, `VariationMarginMismatch`,
   `MissingInStatement`, `MissingInBook`) and margin components per
   `(Component, Currency)`. Missing coverage yields `CoverageIncomplete` rather
   than inventing zero; mismatches never silently substitute an internal estimate
   for an external statement.

## Persisted exchange intake, native promotion and workspace (D527, merged PR #471)

Migration [`0478_exchange_intake.sql`](../db/migrations/0478_exchange_intake.sql),
[`ExchangeIntakeStore`](../src/OpenEtrm.Api/ExchangeIntakeStore.cs),
[`ExchangeIntakeRoutes`](../src/OpenEtrm.Api/ExchangeIntakeRoutes.cs) and
[`web/src/exchange-intake.ts`](../web/src/exchange-intake.ts) provide an
end-to-end persisted settlement and clearing-statement staging workflow inside
the `Markets → Exchange intake` workspace:

- **Immutable private relational storage:** six append-only tables in
  `market_data` (`exchange_contract_mappings`, `exchange_intake_batches`,
  `exchange_settlement_revisions`, `exchange_settlement_promotions`,
  `exchange_clearing_statements`, `exchange_intake_requests`) are protected by
  `ROW LEVEL SECURITY` (`private_storage` denying direct runtime `SELECT`) and
  immutability triggers refusing `UPDATE` and `DELETE`.
- **Authority and temporal isolation (D375):** reads require `ReadMarketData`;
  all writes require `ImportObservations` in an editable working context
  (historical contexts return `422 exchange_intake_historical`). Every new row
  allocates a `trading.publications` ordinal so historical knowledge cutoffs
  (`security.operation_trading` + `security.operation_knowledge` +
  `trading.knowledge_receipts`) expose only records certified at or before the
  selected cutoff. Cross-workspace catalog isolation prevents separate
  workspaces from seeing each other's staged intake.
- **D238 command and natural-key idempotency:** write routes decouple retries
  from ephemeral page snapshots (`snapshotId = null` on write pin) and return
  `503 exchange_intake_outcome_unknown` on transport interruption or
  cancellation. Replaying an unchanged `requestId` returns the exact first
  outcome; conflicting payloads for the same `requestId` fail (`409
  exchange_request_conflict`); re-importing unchanged facts under a new
  `requestId` returns existing IDs without inserting phantom batch or
  `trading.publications` rows; revision `N > 1` requires predecessor `N - 1`
  (`409`).
- **Explicit contract mappings and atomic native observation promotion:**
  operators map an external contract key (`providerCode`, `exchangeCode`,
  `productCode`, `contractCode`, `maturityPeriod`, `instrumentKind`, plus
  `optionRight` and `strikePrice` for `FuturesOption`) to a sealed native
  `(definitionRevisionId, seriesId)` and reference `sourceCode` with optimistic
  concurrency (`expectedRevision`). Promoting a staged settlement requires an
  explicit non-future UTC cut instant within 1 day of `businessDate` (matching
  any provider-supplied `observedAtUtc`), verifies quote currency, exact
  `quote_multiplier` parity and quote unit compatibility (`422
  exchange_promote_unit` on mismatch, enforcing exact `therm_ec`/`therm_us`
  units while refusing bare `"therm"`, D564,
  `0530_regional_exchange_intake_multipliers.sql`), and writes atomically into
  native `market_data.observations`
  (invoking native `guard_observation()` clearing-increment and bounds checks).
  Promoting revision `N > 1` requires revision `N - 1` to be promoted first and
  links `corrects_id` on the same series, source and observed UTC instant.
- **Clearing-statement reconciliation API:**
  `POST /api/exchange-intake/clearing-statements/reconcile` reads a single
  visible statement (`read_exchange_clearing_statement`) and runs
  `ClearingStatementReconciler.Reconcile` in `ExplicitInputs` mode or local-only
  `SyntheticMarginProxy` mode (CME SPAN 2 / ICE IRM 2 synthetic proxies).
  `SyntheticMarginProxy` requires either explicit `bookPositions` or explicit
  `useStatementPositionsForMarginProxy: true` (surfacing
  `positionBasis: "StatementReportedPositionsOnly"` in both API and UI),
  enforces USD currency and bounded inputs, and binds the D375 margin cutoff to
  `pin.Context.KnownAt` when pinned. Clearing margin reconciliation charts
  partition strictly by currency (D553).
- **Shared-table workspace (`Markets → Exchange intake`):** uses the shared
  `renderDataGrid` component across **Settlements**, **Contract mappings**,
  role-gated **Executions (STP)** and **Account mappings** (D529), **Clearing
  statements** and **Intake batches**, keeping revision deltas (`SignedRatio` /
  `HalfEven18`), totals, validation and reconciliation in the managed backend
  while passing raw numeric values alongside formatted `displayRows` for clean
  numeric sorting and filtering.

## Persisted trade-capture STP intake, account mappings and reviewed futures booking (D529, merged PR #477)

Migration [`0480_exchange_stp_intake.sql`](../db/migrations/0480_exchange_stp_intake.sql),
[`ExchangeStpStore`](../src/OpenEtrm.Api/ExchangeStpStore.cs),
[`ExchangeIntakeRoutes`](../src/OpenEtrm.Api/ExchangeIntakeRoutes.cs) and
[`web/src/exchange-intake.ts`](../web/src/exchange-intake.ts) extend the
workspace with persisted STP trade capture, explicit external account-to-book
mappings and reviewed atomic booking into the native futures ledger:

- **Immutable private STP tables:** three additional append-only tables in
  `market_data` (`exchange_account_mappings`, `exchange_execution_revisions`,
  `exchange_execution_bookings`) protected by `ROW LEVEL SECURITY`
  (`private_storage`) and immutability triggers, accessed only via `SECURITY
  DEFINER` functions owned by `openetrm_security_owner`.
- **Strict role privacy:** `ReadMarketData`-only viewers see zero STP
  executions, zero `trade_executions` batches, zero account mappings and no
  booking directory; `ImportObservations` editors without `ReadTrades` see
  staged STP executions only (never account mappings, booking receipts or
  booking directory); `ReadTrades` users without `BookTrade` inspect STP
  executions, account mappings and booking receipts read-only; `BookTrade`
  users save/revise external account mappings and execute reviewed booking in
  working mode only.
- **Explicit external account-to-book mappings:** bind `(providerCode,
  exchangeCode, clearingHouseCode, clearingFirmCode, accountCode)` to an
  internal `bookId` and exact-version legal entity, counterparty, clearing
  broker and optional executing broker with optimistic concurrency
  (`expectedRevision`). Superseded mapping revisions are excluded from
  `matchingAccountMappingIds` and refused on booking (`409
  exchange_account_mapping_stale`). `read_exchange_stp` filters books,
  portfolios, legal entities and counterparties by both D375 commit-certified
  knowledge and `effective_at <= as_of`.
- **Reviewed atomic native futures booking:** `ExchangeStpStore.BookExecution`
  runs `prepare_exchange_execution_booking`, native `FuturesStore.Book`
  (`security.book_futures_with_brokers` + `CommissionDeterminations.Determine`),
  and `complete_exchange_execution_booking` in a single PostgreSQL transaction.
  Refuses non-`Future` kinds (`422 exchange_stp_unsupported_kind`),
  `Cancelled`/`Bust` executions (`422 exchange_stp_cancelled`), superseded
  revisions (`409 exchange_execution_superseded`), already-booked streams
  (`409 exchange_execution_already_booked`), cross-endpoint `requestId` reuse
  (`409 exchange_request_conflict`), currency/unit/multiplier mismatches
  (enforcing exact `quote_multiplier` parity and refusing bare `"therm"`, D564)
  and native off-tick prices (`422 futures_execution`) with zero partial rows.
  `complete_exchange_execution_booking` verifies `trade_revision = 1`,
  `event_kind = 'booked'`, exact memo/party/broker parity and
  `trading.publications.publication_xid = pg_current_xact_id()`, sharing the
  native trade's `publication_order` for atomic D375 historical visibility.
  D238 replay runs before frame pinning so retries with identical
  whitespace-normalized memos succeed across rotated `snapshotId` values.

## Later exchange revisions of a booked execution stream (D543)

An exchange may send a later revision of an execution after its stream was
booked. `db/migrations/0491_exchange_execution_amendments.sql` reports such a
revision and lets a person apply it to the booked trade:

- **Changes after booking.** For readers of trades, the Executions read marks
  the latest visible revision of a booked stream that is newer than the
  revision booked or last applied: `followUp` is `Amendment` for a new or
  amended revision and `Cancellation` for a cancelled or busted one. The
  summary's `followUpCount` counts them, and the Executions tab lists them in a
  **Changes after booking** table. The marks follow the selected knowledge
  cutoff like the bookings they compare with.
- **Applying an amendment.** `POST /api/exchange-intake/executions/amend` with
  `AmendTrade` (working data only) takes the revision, an explicit account
  mapping, the booked futures contract and a reason. `ExchangeStpStore.AmendExecution`
  runs `prepare_exchange_execution_amendment`, the native `FuturesStore.Amend`
  (with commission determination) and `complete_exchange_execution_amendment`
  in one transaction, effective at the working As of instant. The trade keeps
  its contract, execution instant and trade date; the exchange's transaction
  time of the correction is not applied. The trade must still be the version
  the booking or the latest receipt recorded (`409
  exchange_amend_trade_changed`), so a manual amendment is never reverted.
- **No change.** When the revision's lots, price, book, parties, brokers,
  position effect, contract and any typed memo equal the trade's latest
  version, no native amendment runs and the receipt records `unchanged` with
  its own publication.
- **Refusals.** A cancelled or busted revision (`422 exchange_stp_cancelled`;
  cancelling a booked trade is trade statuses step 2), a revision that moves
  the trade date or changes the instrument, product, contract or month (`422
  exchange_stp_amend_unsupported`), a different target contract (`422
  exchange_amend_contract`), an unbooked stream (`409
  exchange_execution_not_booked`), the booked revision itself (`409
  exchange_execution_already_booked`), a revision already applied (`409
  exchange_execution_already_amended`), a superseded revision and every native
  amendment refusal leave the trade and receipts unchanged and the revision
  listed.
- **Receipts.** `market_data.exchange_execution_amendments` is private and
  immutable like the booking receipts. It references the trade revision and
  the trade's record class (`official`, D542), so it can only name an official
  trade. Retries replay the first outcome under D238; a request id reused with
  different terms is refused (`409 exchange_request_conflict`).

## Hosted-safe retained-file import and live internal-book clearing reconciliation (D532)

Unlike `/api/exchange-intake/synthetic/*` and `SyntheticMarginProxy` (which
remain disabled in `hosted-pilot` mode), D532 adds hosted-safe intake and live
reconciliation paths available in **both hosted and local preview** modes:

- **Operator retained-file / payload import (`OperatorRetainedFile`):**
  `POST /api/exchange-intake/import/settlements`,
  `POST /api/exchange-intake/import/clearing-statements` and
  `POST /api/exchange-intake/import/executions` (`CmeFixml`, `IceFix44`,
  `BrokerDropCopyJson`) accept retained files from either the `Markets →
  Exchange intake` drag-and-drop / raw-payload importer panel or private HTTP
  seeders. Kestrel (`Program.cs`) and Nginx (`deploy/nginx.conf.template`) allow
  up to `4 MiB` JSON request bodies on those three endpoints while
  `ConnectorHttpGuard.ValidateRetainedDocument` enforces `<= 1 MiB` strict UTF-8
  bytes, safe ASCII filenames without traversal, SHA-256 evidence digesting,
  complete (non-paginated) batches, DB-aligned code/date/revision/line-count
  bounds, working-mode `ImportObservations` authority and D238 replay /
  no-phantom-batch deduplication.
- **Live internal-book clearing reconciliation (`Mode = "InternalBooks"`):**
  `POST /api/exchange-intake/clearing-statements/reconcile` in `InternalBooks`
  mode requires `ReadTrades` (plus `RunScenario` when an explicit
  `ScenarioShockFraction` is supplied), extracts live valued internal futures
  positions via `FuturesStore.ReadValuedPositions` (resolving exact
  `SettlementSource.ObservationSeries.Id`), maps contracts via unbounded
  D375-visible latest contract mappings
  ([`0484_exchange_contract_mappings_read.sql`](../db/migrations/0484_exchange_contract_mappings_read.sql):
  `market_data.read_latest_exchange_contract_mappings`) or verbatim native
  coordinates, refuses conflicting currencies, mark prices or overlapping
  requirements, never defaults Variation Margin currency, tracks direct-scan
  exclusions in `unvaluedBookPositions`, and renders dual ECharts comparison
  charts (`Stated vs Assessed Margin` and `Statement vs Book Lots`) above the
  reconciliation grids.

Latest mapping selection resolves each external coordinate's latest visible
revision before filtering by native series. Retargeting a mapping therefore
removes it from the former series in current views while preserving the former
revision at an earlier cutoff. More than one distinct matching external contract
is refused with `exchange_reconcile_mapping`; repeated provider aliases for one
external coordinate do not make it ambiguous.

Internal-book reconciliation compares position quantities and marks. Execution
P&L is not daily variation margin. Without settlement-day evidence or an explicit
assessed VM input, position VM remains absent and VM coverage is incomplete.
An explicitly supplied aggregate VM stays aggregate; it is not allocated to
positions. The current UI submits positions only. Native settlement-day VM
reconstruction remains an integration gap. Positions sharing a display currency
must use the same exact currency reference and revision, including aliases that
normalize to the same ISO code; otherwise `margin_currency_reference` is raised.

### API routes (D527, D529, D532)

| Method & route | Required authority | Purpose |
| --- | --- | --- |
| `GET /api/exchange-intake?snapshotId=…` | `ReadMarketData` (+ optional `ImportObservations` / `ReadTrades` / `BookTrade`) | Read visible summary counts, contract mappings, batches, staged settlements (with backend revision deltas and promotion receipts), clearing statements, sealed native series/source choices, and role-gated STP executions, external account mappings and booking directory |
| `POST /api/exchange-intake/mappings/save` | `ImportObservations` (working) | Save/revise an explicit exchange-contract-to-native-series mapping (`expectedRevision` optimistic concurrency) |
| `POST /api/exchange-intake/import/settlements` | `ImportObservations` (working, hosted & local) | Stage an operator-retained settlement JSON document under `OperatorRetainedFile` provenance (up to 1 MiB UTF-8 / 4 MiB HTTP JSON wrapper) |
| `POST /api/exchange-intake/synthetic/settlements` | `ImportObservations` (working, local preview only) | Import synthetic CME or ICE settlement batches (Rev 1 or Rev 2 correction) via the loopback proxy adapters (`403` in hosted mode) |
| `POST /api/exchange-intake/settlements/promote` | `ImportObservations` (working) | Atomically promote a staged settlement revision into native `market_data.observations` (and linked `corrects_id` chain for Rev `N > 1`) |
| `POST /api/exchange-intake/import/clearing-statements` | `ImportObservations` (working, hosted & local) | Stage an operator-retained clearing-statement JSON document under `OperatorRetainedFile` provenance |
| `POST /api/exchange-intake/synthetic/clearing-statements` | `ImportObservations` (working, local preview only) | Import synthetic CME or ICE clearing statements via the loopback proxy adapters (`403` in hosted mode) |
| `POST /api/exchange-intake/clearing-statements/reconcile` | `ReadMarketData` (`ExplicitInputs` / local `SyntheticMarginProxy`); `ReadTrades` (+ `RunScenario` if shocked) for `InternalBooks` | Reconcile a visible clearing statement using `ExplicitInputs`, live `InternalBooks` (hosted & local), or local-only `SyntheticMarginProxy` |
| `POST /api/exchange-intake/import/executions` | `ImportObservations` (working, hosted & local) | Stage an operator-retained CME FIXML, ICE FIX 4.4 (`35=AE`) or Broker JSON drop-copy execution file under `OperatorRetainedFile` provenance |
| `POST /api/exchange-intake/synthetic/executions` | `ImportObservations` (working, local preview only) | Import synthetic CME FIXML, ICE FIX 4.4 or Broker JSON drop-copy STP execution batches via the loopback proxy adapters (`403` in hosted mode) |
| `POST /api/exchange-intake/account-mappings/save` | `BookTrade` (working) | Save/revise an explicit external account-to-book mapping with exact-version legal entity, counterparty and broker revisions (`expectedRevision` optimistic concurrency) |
| `POST /api/exchange-intake/executions/book` | `BookTrade` (working) | Atomically book the latest active staged STP `Future` execution into native `trading.trades` / `trading.execution_brokers` via `FuturesStore.Book` |
| `POST /api/exchange-intake/executions/amend` | `AmendTrade` (working) | Apply a later revision of a booked stream to its trade through `FuturesStore.Amend`, or record that it changes nothing (D543) |
| `POST /api/interval-series/import/regional-power` | `ImportObservations` (working, hosted & local) | Import operator-retained EPEX SPOT 60m/15m CSV/JSON power intervals validated against captured IANA 23h/24h/25h DST clocks (up to 4 MiB body, exact Baseload/Peakload summaries; D564) |

## Integrating an additional exchange, broker or ISO

- **New execution venue or FCM:** implement `IExchangeTradeCaptureConnector` (or
  configure `BrokerDropCopyTradeCaptureAdapter` if a bridge emits
  `openetrm_trade_capture_v1` JSON), validate exact scope and UTC timestamps,
  pass batches through `TradeCaptureReconciler.Classify`, and persist via
  `record_exchange_execution_batch`.
- **New settlement feed:** implement `IMarketSettlementConnector`, map exact
  `ObservationRole` and `PublicationState`, preserve `null` for date-only feeds,
  and keep `TradingEnabled = false` until reviewed promotion through
  `promote_exchange_settlement`.
- **New ISO/RTO power market:** implement `IIntervalPriceConnector` reusing
  `PowerClock`, `PriceUnit` and complete DST-aware operating-day interval checks.
- **New clearing house:** implement `IClearingStatementConnector` and reconcile
  explicitly with `ClearingStatementReconciler.Reconcile`.

## Remaining work (not implemented by D519 / D527 / D529 / D532 / D543 / D564)

- Reviewed STP booking workflows for `FuturesOption` and `ClearedSwap`
  executions. Later revisions of a booked stream are applied by D543 except
  cancellations and busts, which wait for a ledger cancel event (trade
  statuses step 2), and revisions that move the trade date.
- Persisted bilateral/cleared margin calls, collateral inventory/custody and
  scheduled connector polling jobs.
- Persistent FIX session management (logon/heartbeat/sequence-gap resend) for
  streaming ICE/CME sessions beyond HTTP batch/file intake.
- Live qualification against licensed CME/ICE/FCM sandboxes with private
  installation credentials and verified data entitlements.
