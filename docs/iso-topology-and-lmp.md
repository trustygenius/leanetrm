# ISO market topology, versioned pricing nodes, multi-component LMPs and auction clearing prices

Status: merged on `master` (PR #531, D548, migration `0505_iso_topology_and_lmp_components.sql`; deployment qualification remains separate). See [the phased FTR and ISO products design](superpowers/specs/2026-12-05-ftr-and-iso-products-design.md) for the broader seven-slice architecture, [ISO FTR / CRR / TCR / TCC obligations](iso-ftr-obligations.md) for Slice 2, and [ISO FTR / CRR options, ARRs, auction bid staging, and ISO credit assessment](iso-ftr-options-arrs-credit.md) for Slice 3.

This document defines the implemented Slice 1 contract for North American ISO/RTO market definitions, versioned pricing-node (pnode / settlement point) registries, exact-rational node remappings, multi-component LMP interval storage and signed path-spread evaluation, and unit-basis-aware ISO auction clearing price normalization.

## 1. Boundary and relationship to existing power foundations

Existing single-price power capture (`power_data.prices`, `PowerImportProtocol.Pjm`, `PowerImportProtocol.Ercot`) and physical/PPA hourly valuation ([power-curve-composition.md](power-curve-composition.md)) remain unchanged.

Slice 1 adds an ISO market-data and topology layer across all seven major North American ISOs (**PJM, ERCOT, MISO, CAISO, NYISO, ISO-NE, SPP**), with executable PJM, ERCOT, MISO, CAISO and NYISO verification cases:

- **Sealed ISO market contracts (`ref_data.iso_markets`)**: exact-version reference rows inside sealed `ref_data` revisions binding each ISO to its currency, exact SI energy and power quantity specifications (enforced by trigger `require_iso_market_dimensions`), market clock rule (`ref_data.clock_rules`, supporting both DST-observing `iana` clocks and MISO's non-DST `fixed_offset` EST `-18000` with published `ref_data.clock_captures`), holiday calendar (`ref_data.calendars`), DA/RT/FMM interval cadences (`60`, `15`, or `5` minutes), virtual RT settlement basis, LMP structure (`energy_congestion_loss` vs. `single_spp`), explicit congestion payoff sign (`+1` for PJM/ERCOT/MISO/CAISO/ISO-NE/SPP; `-1` for NYISO's `LBMP = Energy - Congestion + Loss`), explicit LMP identity tolerance (`lmp_sum_tolerance`), FTR settlement measure (`congestion_component` vs. `settlement_point_price`), option eligibility (`ftr_supports_options`), auction billing style, and capacity market kind.
- **Explicit ISO TOU classes (`market_data.iso_market_tou_classes`)**: pairs an exact published `market_data.tou_product_versions` foreign key with one of five explicit selection modes (`all_hours`, `on_peak`, `off_peak`, `weekend_on_peak`, `night_off_peak`) so every North American ISO peak/off-peak partition compiles deterministically over the ISO's pinned published clock and holiday calendar—including ERCOT's three-way disjoint partition (`PeakWD`, `PeakWE`, `OffPeak`) and CAISO's WECC 6x16 peak.
- **Bitemporal network models and pricing nodes (`market_data.iso_network_models`, `market_data.iso_pricing_nodes`)**: immutable, versioned node registries decoupled from `ref_data` catalog revisions so monthly/annual ISO network model updates can be recorded without sealing a new global reference catalog. Nodes carry explicit external ISO identifiers, node kinds (`hub`, `zone`, `interface`, `aggregate`, `generator`, `load`, `bus`, `resource_node`, `trading_hub`), ERCOT settlement-point type codes (`HU`, `SH`, `AH`, `LZ`, `LZ_DC`, `RN`, `PCCRN`, `LCCRN`, `PUN`, required strictly for `ercot` and forbidden on non-ERCOT markets), parent-zone links within the same network model, effective date bounds within the parent network model window, and server-side paged search.
- **Exact-rational node remapping (`market_data.iso_node_remaps`)**: immutable predecessor-to-successor remap groups keyed by `(from_node_id, effective_date)` with strictly positive integer ratios (`weight_numerator / weight_denominator`, `weight_numerator <= weight_denominator`, reduced by exact GCD before canonical hashing and storage). Both the database write boundary (`market_data.iso_record_node_remap_group`) and managed resolver (`IsoNodeRemapResolver`) enforce exact weight conservation ($\sum w_i = 1$), DAG acyclicity, and a maximum chain depth of `32` (`in_depth + out_depth <= 32`).
- **Optional location binding (`market_data.iso_node_location_links`)**: binds an ISO pricing node to an exact sealed `ref_data.locations` key without duplicating geography or inferring string matches.
- **Multi-component LMP interval storage (`power_data.component_sources`, `power_data.component_batches`, `power_data.component_prices`)**: parallel to `power_data.prices`, storing explicit typed measures (`total_lmp`, `energy_component`, `congestion_component`, `loss_component`, `settlement_point_price`, `ancillary_clearing_price`) with explicit `provider_revision` (never defaulted). Every `energy_congestion_loss` batch verifies $|P_{\text{total}} - (P_{\text{energy}} + s \cdot P_{\text{congestion}} + P_{\text{loss}})| \le \varepsilon$ atomically across all four components for each interval, along with explicit UTC offsets and whole-cell cadence alignment, before committing. Every source validates its market (`DA`/`RT`), interval cadence (`60`, `15`, or `5` minutes), and `series_role` (`da_hourly_lmp`, `rt_physical_interval_lmp`, `rt_virtual_hourly_lmp`, `rt_fmm_lmp`) against the sealed ISO contract.
- **ISO auction definitions and clearing prices (`market_data.iso_auctions`, `market_data.iso_auction_clearing_prices`)**: immutable auction definitions (allowing clearing-price imports only for `cleared` or `finalized` auctions) and clearing prices with mandatory `price_unit_basis` (`per_mw_hour`, `per_mw_period`, `per_mw_calendar_day`) and explicit `currency_code`. Option clearing prices are refused when the sealed ISO market contract declares `ftr_supports_options = false` (MISO, CAISO, NYISO, ISO-NE, SPP).

## 2. Managed domain contracts (`OpenEtrm.MarketData.Iso`)

All calculations execute in the managed backend with zero silent defaults:

- **`IsoMarketContract`**: validates sealed ISO contract cross-field invariants (e.g., `single_spp` requires `congestion_payoff_sign = +1` and `settlement_point_price`; `energy_congestion_loss` requires `congestion_component`; NYISO uses `congestion_payoff_sign = -1`). Compiles half-open UTC DA (`60m`) and RT physical (`5m`/`15m`/`60m`) interval grids over the ISO's published `PowerClock` (loaded in the API via `PublishedClocks.Read` from sealed `ref_data.clock_captures`, never host timezone substitution), counts eligible TOU hours across `[from, to)` against pinned `ref_data.calendar_days` closures (chunked cleanly across multi-year spans), and builds five-mode TOU membership masks (`BuildTouMask`).
- **`IsoPricingTopology` / `IsoNodeRemapResolver`**: classifies ERCOT hub/load-zone (`HU`, `SH`, `AH`, `LZ`, `LZ_DC`) vs. resource-node (`RN`, `PCCRN`, `LCCRN`, `PUN`) settlement points and resolves single- and multi-hop remaps in memoized $O(V + E)$ `ExactRatio` arithmetic over operating dates (`DateOnly`) while verifying conservation to `1`, rejecting cycles, and enforcing `MaxChainDepth = 32`.
- **`IsoLmpValidator` / `IsoLmpEvaluator`**: enforces UTC whole-minute/cadence alignment, unit multiplier `1`, and the 4-component LMP identity with explicit ISO sign and tolerance; computes signed congestion/SPP path spreads $s \cdot (P_{\text{sink}} - P_{\text{source}})$; aggregates complete 5-minute (`12` intervals) or 15-minute (`4` intervals) subhourly intervals into exact hourly arithmetic means using clock-compiled operating hours (preserving repeated DST fall-back hours and refusing incomplete hours); and evaluates paired multi-interval spread series with exact summary statistics.
- **`IsoAuctionMarkNormalizer`**: normalizes auction clearing prices to exact `ExactUnitPrice` hourly rates ($\text{USD/MWh}$) strictly according to the record's retained `price_unit_basis`:
  - `per_mw_hour`: $\text{HourlyRate} = \text{ACP}$ directly (e.g., ERCOT Nodal Protocols §7.7.1).
  - `per_mw_period`: $\text{HourlyRate} = \text{ACP} / H_{\text{TOU, period}}$ using the exact eligible TOU hour count $H_{\text{TOU, period}}$ over `[delivery_from, delivery_to)` on the ISO's published clock and holiday calendar.
  - `per_mw_calendar_day`: $\text{HourlyRate} = (\text{ACP} \times D_{\text{period}}) / H_{\text{TOU, period}}$.
  - Obligation path clearing rate is $s \cdot (\text{HourlyRate}_{\text{sink}} - \text{HourlyRate}_{\text{source}})$ (refusing raw subtraction across mixed unit bases); remaining-period value multiplies the normalized hourly rate by exact remaining eligible hours from `asOfOperatingDate` through `deliveryTo` and explicit external MW quantity.

## 3. Database security, temporal cutoffs (D375) and idempotency (D238)

Migration `db/migrations/0505_iso_topology_and_lmp_components.sql` enforces the full OpenETRM persistence boundary:

- `ref_data.iso_markets` is owned by `openetrm_security_owner`, participates in sealed `ref_data` revisions (`guard_definition`, `security.reference_display_tables()` updated dynamically to include `'iso_markets'` after `'incoterms_rules'`; display-editor editable fields remain unchanged at `[]`), grants `SELECT` to `openetrm_runtime`, `openetrm_risk_worker`, and `openetrm_security_owner`, and mirrors every `SELECT` RLS policy from `ref_data.clock_rules` so durable risk worker reference reads stay admitted.
- All 11 operational tables (`iso_market_tou_classes`, `iso_network_models`, `iso_pricing_nodes`, `iso_node_remaps`, `iso_node_location_links`, `iso_auctions`, `iso_auction_clearing_prices`, `iso_topology_requests`, `power_data.component_sources`, `power_data.component_batches`, `power_data.component_prices`) are owned by `openetrm_security_owner`, enable and force row-level security (`ENABLE` + `FORCE ROW LEVEL SECURITY`) with a `private_storage` deny-direct-read policy, and attach `immutable_record` triggers (`market_data.guard_knowledge_receipt()`).
- All 12 public reader/writer entry points (`market_data.iso_read_topology`, `iso_read_component_prices`, `iso_read_auction_clearing_prices`, `iso_save_tou_class`, `iso_save_network_model`, `iso_save_pricing_nodes`, `iso_record_node_remap_group`, `iso_save_node_location_link`, `iso_save_auction`, `iso_record_auction_clearing_prices`, and `power_data.iso_save_component_source`, `iso_record_component_lmp_batch`) are `SECURITY DEFINER`, owned by `openetrm_security_owner`, pinned with `SET search_path = pg_catalog` and `SET TimeZone = 'UTC'`, and grant `EXECUTE` exclusively to `openetrm_runtime`. The internal visibility helper `market_data.iso_topology_visible(catalog, ordinal, is_pinned, pinned_through, pinned_known_at)` is also `SECURITY DEFINER` with `search_path = pg_catalog` and `TimeZone = 'UTC'`, and is strictly owner-only (`EXECUTE` revoked from both `PUBLIC` and `openetrm_runtime`).
- **Authority & reference fencing**: reads and calculations require `ReadMarketData` plus `security.reference_access(..., 'ReadMarketData')` and `security.reference_version_visible(...)` on every returned reference pin, and `iso_read_topology` exposes only sealed `ref_data.iso_markets` revisions; topology/definition writes require `WriteMarketDefinitions`; LMP and auction clearing-price imports require `ImportObservations`. All write endpoints refuse historical contexts (`iso_historical`).
- **D375 commit-certified visibility**: every read filters facts by `market_data.iso_topology_visible(catalog, ordinal, is_pinned, pinned_through, pinned_known_at)`, preventing post-cutoff revisions, remaps, LMPs, or clearing prices from leaking into earlier historical views.
- **D238 idempotency**: every write carries a caller-supplied `request_id` recorded in `market_data.iso_topology_requests` with the canonical payload SHA-256 hash and first outcome (checked upfront before target lookups so altered or invalid replays on a committed `request_id` return `409 Conflict` `iso_request_conflict`). Retrying the same `(request_id, operation, payload)` returns the first outcome without writing duplicate rows or phantom publications. Re-recording an identical natural-key fact under a new `request_id` is a no-op returning the existing record (`component_batches` scopes `request_id` uniqueness per `(catalog_id, actor_id, request_id)`).

## 4. Authenticated HTTP API and retained-file intake

All request payloads disallow unmapped JSON members (`JsonUnmappedMemberHandling.Disallow`) and all `GET` routes enforce closed query-parameter allowlists (rejecting unknown or repeated parameters with `422`). Uploaded CSV/JSON files are bounded to 1 MB (`1,048,576` bytes) UTF-8 (`IsoIntakeParsers`), hashed with SHA-256 for provenance (and verified against `documentSha256` if also supplied), and parsed under closed column/key allowlists with duplicate-key, extra-root-property, offset-less timestamp, and cadence-alignment rejection. Both `Program.cs` and `deploy/nginx.conf.template` configure a 4 MB request-body limit on `/api/iso/lmp/import`, `/api/iso/auctions/clearing-prices/import`, `/api/iso/nodes/save` (and their `/examples/exchange/` counterparts).

| Method & Path | Permission | Purpose |
| --- | --- | --- |
| `GET /api/iso/topology` | `ReadMarketData` | Read sealed ISO markets, TOU classes, network models, paged pricing nodes (`snapshotId`, `referenceCatalogId`, `referenceRevisionId`, `iso`, `modelId`, `nodeKind`, `search`, `limit`, `offset`), remaps, location links, component sources and auctions at current or historical cutoff |
| `POST /api/iso/tou-classes/save` | `WriteMarketDefinitions` | Register an ISO TOU class binding a published `tou_product_versions` entry and explicit selection mode |
| `POST /api/iso/network-models/save` | `WriteMarketDefinitions` | Register an immutable ISO network model version |
| `POST /api/iso/nodes/save` | `WriteMarketDefinitions` | Batch-register 1–500 versioned pricing nodes under a network model (4 MB request body bound) |
| `POST /api/iso/remaps/record` | `WriteMarketDefinitions` | Record an exact-rational predecessor-to-successor remap group (reduced weights summing to `1`, DAG cycle & depth `<= 32` guard) |
| `POST /api/iso/remaps/resolve` | `ReadMarketData` | Verify node existence in the ISO under active D375 visibility and resolve multi-hop active successor node weights on a stated operating date |
| `POST /api/iso/location-links/save` | `WriteMarketDefinitions` | Bind an ISO pricing node to an exact sealed `ref_data.locations` key |
| `POST /api/iso/lmp/sources/save` | `WriteMarketDefinitions` | Register a multi-component LMP source for a node, market (`DA`/`RT`), series role (`da_hourly_lmp`, `rt_physical_interval_lmp`, `rt_virtual_hourly_lmp`, `rt_fmm_lmp`), and validated interval cadence |
| `POST /api/iso/lmp/import` | `ImportObservations` | Import a retained CSV or JSON multi-component LMP file (or structured rows with explicit SHA-256) with atomic 4-component / SPP validation and D238 idempotency (4 MB request body bound) |
| `GET /api/iso/lmp/prices` | `ReadMarketData` | Read visible component LMP observations over an explicit UTC window (`snapshotId`, `sourceId`, `fromUtc`, `toUtc`, `limit`, `offset`) |
| `POST /api/iso/lmp/spread` | `ReadMarketData` | Compute signed path spreads (with optional subhourly 5m/15m-to-hourly aggregation) from same-market/same-role backend LMP series (bounded to 5,000 intervals with explicit `iso_lmp_window_limit` refusal) |
| `POST /api/iso/auctions/save` | `WriteMarketDefinitions` | Register an ISO auction definition (delivery span, auction kind, clearing knowledge instant, status) |
| `POST /api/iso/auctions/clearing-prices/import` | `ImportObservations` | Import a retained CSV or JSON auction clearing price file (or structured rows with explicit SHA-256) for a `cleared` or `finalized` auction, with optional `networkModelId` disambiguation (4 MB request body bound) |
| `GET /api/iso/auctions/clearing-prices` | `ReadMarketData` | Read visible auction clearing prices for an auction (`snapshotId`, `auctionId`, `touClass`, `rightType`, `limit`, `offset`) |
| `POST /api/iso/auctions/normalize` | `ReadMarketData` | Compute unit-basis-aware MTA normalized hourly rate, full-period value and remaining-period value using targeted node/path lookup, explicit MW quantity, and the ISO's published clock and holiday calendar |

### Retained file formats

- **Component LMP CSV / JSON**: closed column/field set of `starts_at_utc`, `ends_at_utc`, `provider_revision` plus either `(total_lmp, energy_component, congestion_component, loss_component)` for `energy_congestion_loss` markets or `settlement_point_price` for `single_spp` markets. JSON accepts an array of row objects or `{"rows": [...]}` with snake_case field names. Unknown columns/fields, extra root keys, duplicate JSON keys, missing UTC offsets, and misaligned intervals are refused.
- **Auction clearing price CSV / JSON**: closed column/field set of `tou_class_code`, `right_type`, `clearing_price`, `price_unit_basis`, `currency_code` plus `node_code` for `obligation` nodal clearing prices or `source_node_code`, `sink_node_code` for `option` path clearing prices. When a `node_code` appears across multiple network models in the same ISO, the caller must supply `networkModelId` to disambiguate.

Opt-in managed feed protocols `PowerImportProtocol.PjmComponents` (`60m` DA, `60m` RT, `5m` RT) and `PowerImportProtocol.ErcotSppComponents` (`60m` DA, `15m` RT SPP, requiring an explicit positive `providerRevision`) are available in `OpenEtrm.Api` without altering existing single-price `Pjm` or `Ercot` import methods.

## 4a. Scheduled component collection (D581)

Status: implemented on branch `claude/iso-component-collection` (migration
`0546_iso_component_collection.sql`); pending review, merge and deployment.

The managed `--collect-power` collector ([hosted-pilot.md](hosted-pilot.md#delivery-prices-and-scheduling))
also fills `power_data.component_prices` for component sources that an operator
links to one of its jobs in `power_data.component_job_sources`. A linked source
shares the job's attempt, trailing operating-day window, provider credentials and
request pacing and timeout, and its intervals publish only when the attempt
succeeds: a failed component fetch or refusal fails the whole attempt, delivery
prices included.

- **Feeds.** PJM `da_hrl_lmps` / `rt_hrl_lmps` at 60 minutes request
  `total_lmp`, `system_energy_price`, `congestion_price` and `marginal_loss_price`
  with `version_nbr` for the source node's `external_node_id` (the PJM pnode id).
  ERCOT `np4-190-cd/dam_stlmnt_pnt_prices` at 60 minutes and
  `np6-905-cd/spp_node_zone_hub` at 15 minutes give settlement point prices only:
  ERCOT publishes no energy/congestion/loss decomposition, and its CRRs settle on
  settlement point prices (`single_spp`). Any other provider, dataset, market or
  cadence is refused when the source is read.
- **Contract.** Each source carries its sealed `ref_data.iso_markets` row and the
  published clock capture of its clock. PJM rows must satisfy the contract's
  component identity within `lmp_sum_tolerance` before anything is sent, and the
  database checks it again. Every operating-day interval of the attempt window is
  required (`collection_coverage`).
- **Revisions (D238).** A PJM measure whose `version_nbr` is already recorded at
  the same value is skipped; the same `version_nbr` with another value is refused
  (`iso_lmp_revision_conflict`), and so is a `version_nbr` older than the latest
  recorded one. ERCOT carries no provider revision: an unchanged settlement point
  price is skipped and a changed one is recorded as the next revision for that
  interval. An operator file imported later for the same ERCOT source must
  therefore name a revision above the latest collected one. A batch exists only when something changed, with
  provenance `OfficialIsoApi`, the collector's service principal as actor and the
  SHA-256 digest of the rows it was sent.
- **Authority.** `power_data.component_source_config(uuid)` and
  `power_data.finish_component_attempt(uuid,jsonb,jsonb)` are `SECURITY DEFINER`
  and executable only by `openetrm_collector`. The second records the components
  through the owner-only `power_data.record_components(uuid,jsonb)` and then
  finishes the attempt through `power_data.finish_attempt` in one statement, so
  components never publish for an attempt that fails or is left running. Both
  admit only the worker's own running attempt (job generation, security epoch and
  backend fences), require
  `ReadMarketData` and `ImportObservations` for the collector principal and
  reference scope over the source's ISO reference catalog, and re-check the job's
  delivery-price sources before returning.

Linking a source is an operator step, done as the security owner after the
source exists (it is registered through `POST /api/iso/lmp/sources/save`):

```sql
INSERT INTO power_data.component_job_sources(job_id,catalog_id,component_source_id)
VALUES('<job id>','<catalog id>','<component source id>');
```

The job must keep at least one delivery-price source of the same provider; a job
of component sources alone is not supported. Links, like a job's delivery-price
sources, are immutable: a link whose source loses its reference scope fails the
job until it is disabled and replaced by a new job.

## 5. Presentation UI

Two presentation-only screens expose Slice 1 through shared filterable tables (`web/src/data-grid.ts`), plain domain labels (`web/src/display-labels.ts`), user-timezone timestamp rendering (`web/src/user-time-display.ts`, `web/src/user-time.ts`, live-refreshed in place without clearing open forms), D238 pending `requestId` retry recovery, 1 MB pre-read file-size guards, and collapsible `Audit & technical details` disclosures for UUIDs, technical codes, and SHA-256 hashes:

- **Reference Data → Locations & delivery → ISO markets & nodes** (`iso-markets`): read-only sealed ISO market contract table and detail panel, TOU class bindings table, operational network models table and registration form, server-paged pricing node directory and detail panel, recorded node remaps table with interactive backend successor-weight resolver, and node-to-location links table.
- **Markets → ISO LMPs & auctions** (`iso-auctions`): component LMP sources table, interval observation viewer with latest-batch audit disclosure, retained CSV/JSON LMP file upload form, backend signed path-spread calculator, ISO auctions table and registration form, clearing prices table, retained CSV/JSON clearing-price file upload form (with optional network model selector), and backend MTA hourly-rate/remaining-period normalizer (with explicit MW quantity and option right hidden on obligation-only ISOs).

Select an LMP source to see its market, node and session. For longer series
the interval controls request up to 200 rows at a time at the selected close.
Table search and column filters apply within that window. **From date (UTC)**
starts a new window at midnight UTC, inclusive. Clear the date and apply to
return to the full series. Windows beyond the server's 100,000 row offset
limit require a later start date. Displayed timestamps use the user's zone.

Dependent choices on both pages follow earlier selections. On **ISO markets & nodes**, the pricing-node filter's network model list holds only the chosen ISO market's models, choosing a model selects its market, and the market, model and node-kind choices apply as soon as they change (search applies on submit). Because the backend scopes TOU classes, network models and remaps to the `iso` filter, the summary tiles and every tab then show that market only; a note under the tiles says so while the filter is set. Network model registration starts at the filtered market. On **ISO LMPs & auctions**, award staging offers the chosen auction's network models; bid portfolio and ARR forms disable an account, auction, node or TOU class choice that has nothing for the chosen market and say why; and the MTA normalizer treats a single node and a source→sink path as exclusive and requires a TOU class and a complete node choice before it calls the backend. `tests/browser/iso-markets-ui-flow.mjs` registers two network models through the page and exercises the filter cascade and summary tiles; it runs in the ISO FTR browser suite (`--iso-ftr-check --browser-check`) and is recorded as the `iso-markets-ui` feature video. Save and import confirmations on both pages stay visible after the page reloads.

Both pages are classified as unsupported by the AI assistant (`PageReports.NotSupported`: `iso_markets`, `iso_auctions`) and carry no client-side pricing, TOU or normalization math.

## 6. Explicit remaining limitations (Slices 4–7)

- Slice 1 establishes topology, node remaps, multi-component LMPs, signed path spreads, and MTA clearing-price normalization (D548, PR #531). Slice 2 FTR/CRR/TCR/TCC obligation booking, valuation, risk, award intake, and participant-account funding (D561, migration `0527_iso_ftr_obligations.sql`, see [iso-ftr-obligations.md](iso-ftr-obligations.md)) and Slice 3 FTR/CRR options (Bachelier model, option MTA, ERCOT Hub/LZ vs. §7.9.1.2 RN derating), LSE ARRs with atomic self-schedule conversion, bid staging and ISO credit (D567, migration `0533_iso_ftr_options_arrs_bids_credit.sql`, see [iso-ftr-options-arrs-credit.md](iso-ftr-options-arrs-credit.md)) are merged on `master` (PR #554; deployment qualification remains separate). Daily operating-day virtual and convergence bids (INC/DEC, PJM UTC, ERCOT DAM PTP) are merged on `master` in Slice 4 (PR #560, D574, migration `0538_iso_virtuals_and_utc.sql`; deployment qualification remains separate; see [iso-virtuals-and-utc.md](iso-virtuals-and-utc.md)). ISO settlement statements/charge codes/disputes (Slice 5), capacity or ancillary-service trading (Slice 6), and DA/RT physical energy scheduling and IBTs (Slice 7) remain unimplemented.
- Authoring forms for TOU class binding, batch pricing node registration, node remap recording, location linking, and component LMP source registration are currently exposed via the authenticated HTTP API endpoints and remain follow-up UI work.
- Component LMPs are collected on schedule only for PJM and ERCOT feeds linked to a collection job (section 4a); other ISOs and auction clearing prices are imported from retained files (`OperatorRetainedFile`).
- AI assistant read/write tools for `iso_markets` and `iso_auctions` remain future work.
