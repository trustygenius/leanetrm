# FTR-Scale Calculation and Storage Architecture (Proposal P48)

> **Status:** Phase 0, P48C Slice 1A (`perf/phase0-quick-wins`), Slice 1A-ext
> (`perf/curves-graph-opt`), managed P48A and its `deterministic_binary64_v1` entry point,
> and Slice 1B storage (migration
> [`0504_curve_grid_slabs_and_partitioning.sql`](../db/migrations/0504_curve_grid_slabs_and_partitioning.sql))
> are **merged on `master` via PR #531**, the `.NET 10` P48D SoA curve DAG & FTR
> compute kernel (`CurveTopologyCodec`, `CurveDagSoa`, `MarketSlabView`, `PortfolioSoa`,
> `FtrSoaEngine`) is **merged on `master` via PR #536**, and **P48C Side-level CSR,
> qualified intra-hub cancellation skipping, and opt-in Low-Rank Factor + Idiosyncratic
> Monte Carlo (`low_rank_factor_mc_binary64_v1`)** are **merged on `master` via PR #537**.
> End-to-end P48A/P48B API & PostgreSQL wiring — migration
> [`0524_binary64_risk_receipts_and_policy.sql`](../db/migrations/0524_binary64_risk_receipts_and_policy.sql),
> persisted `DeterministicBinary64Receipt` & opt-in API/worker `numericalPolicy`,
> [`SealedCurveModelCache.cs`](../src/OpenEtrm.Api/SealedCurveModelCache.cs), and
> [`CurveGridSlabRoutes.cs`](../src/OpenEtrm.Api/CurveGridSlabRoutes.cs) — is **merged on
> `master` via PR #538**; deployment qualification remains separate. Exact-rational FTR obligation
> `Instrument`/`Side` compositions (`IsoTransmissionRightInstrument`,
> `IsoNodeCongestionSide`, `IsoPathCongestionSide`, `IsoFtrAcquisitionSide`) and generic
> `RiskEngine` repricing are **merged on `master`** in Slice 2
> ([iso-ftr-obligations.md](iso-ftr-obligations.md), D561, PR #554), and FTR
> option (`IsoPathCongestionOptionSide` / Bachelier / ERCOT §7.9.1.2) and ARR (`IsoArrInstrument`,
> `IsoArrSide`) compositions are **merged on `master`** in Slice 3
> ([iso-ftr-options-arrs-credit.md](iso-ftr-options-arrs-credit.md), D567, PR #554),
> and daily operating-day ISO Virtuals & UTC (`IsoVirtualInstrument`,
> `IsoVirtualDaAwardSide`, `IsoVirtualEnergySide`, `IsoVirtualPathSide`) are
> implemented locally on branch `iso-slice-4-virtuals-and-utc` (Slice 4,
> [iso-virtuals-and-utc.md](iso-virtuals-and-utc.md), D574).
> Persisted low-rank MC job receipts,
> API/worker wiring to load persisted slabs and booked FTR trades into `FtrSoaEngine`, distributed sharding,
> and arm64 cross-architecture CI remain planned.
> Following Phase 0 measurements, the owner selected **optimized `.NET 10` behind the P48D
> SoA boundary** for Phase 1/2 first (keeping a lean Rust kernel as a drop-in Phase 2 option
> if multi-GB GC pauses or cross-arch CORE-MATH bit-identity become binding).

---

## 1. Problem Statement and Target FTR Workload Envelope

Financial Transmission Rights (FTRs) in ISO power markets (e.g., PJM, MISO, ERCOT, SPP,
NYISO, ISO-NE, CAISO) introduce a curve and trade cardinality that exceeds OpenETRM's
current row-per-point relational storage and exact-rational sequential risk loop by several
orders of magnitude:

| Dimension | Current Bounded Demo / Risk Ceilings | Target FTR Baseline Envelope |
| --- | --- | --- |
| Pricing curves / nodes | ~10–500 curves | **20,000–50,000 nodal curves** (Hub → Zone → PNode DAG) |
| Tenors per curve | 12–24 months | **12–60 monthly tenors** (240k–3M curve points per close) |
| Trade structure | Swaps, futures, options (`MaxBooksBumps = 4096`) | **50,000+ arbitrary `(Source, Sink)` spreads** (obligations & options, ~150k–300k monthly legs) |
| Risk factor ladder | `MaxHoldingsBumps = 16`, `MaxBooksBumps = 4096` | **Full nodal + hub + zone ladder** (up to 480,000+ factors) |
| Correlated Monte Carlo | `MaximumFactors = 128`, exact rational $LDL^T$ | **10,000–100,000 paths** across 480,000 points via low-rank factor model ($K = 16\text{--}100$) |
| Target compute latency (20k nodes × 24m, 50k spreads) | Unable to complete (hours / OOM) | Base PV **< 50 ms**; full 480k-factor ladder **< 500 ms**; 10k-path MC **< 1 s** (multi-core) |

All proposed extensions below preserve OpenETRM's non-negotiable architectural invariants
([`architecture.md`](architecture.md)):

- **No silent defaults:** missing marks, ambiguous calendars/units or missing policies raise structured errors.
- **Bi-temporal truth:** business/effective time and certified commit-time knowledge cutoffs govern every read; later revisions never leak into earlier cutoffs.
- **Current authority & idempotency:** current RLS permissions apply to historical reads; every write is idempotent by business key / request id (D238).
- **Valuation boundary:** every financial instrument derives from `Instrument` and composes concrete `Side`s (except leaf futures/listed futures options); risk applies generic shocks to shared immutable scenarios and validates any optional accelerator against the generic black-box repricing path ([`architecture.md §5.3`](architecture.md)).

---

## 2. Proposal P48A — Versioned Numerical Modes (`Int128` Exact Path + `deterministic_binary64_v1`)

[`architecture.md §6`](architecture.md) states that binary floating-point values may be used
only as calculation intermediates under an explicit, versioned, persisted numerical mode with
a deterministic parallel reduction policy, and must never silently replace financial decimal
arithmetic.

> **Implementation status:** The managed `Int128` exact fast path (§2.1) and opt-in
> `deterministic_binary64_v1` risk/option primitives and `RiskEngine.CalculateBinary64`
> entry point (§2.2) are **merged on `master` via PR #531**, and bit-identical pure-IEEE-754
> AVX2 4-lane/8-lane `BachelierOptionPrice4/8` and `KirkSpreadCallPrice4/8` kernels extend
> `DeterministicBinary64` with zero `libm` calls (**merged on `master` via PR #537**).
> End-to-end PostgreSQL & API/worker receipt wiring (migration
> `0524_binary64_risk_receipts_and_policy.sql`, opt-in `numericalPolicy` on
> `/api/portfolio/risk*`, `RiskWorker` persistence of `binary64_receipt`, and dated
> `RetainedSchedule` swap support in `FinancialSwaps.CompileBinary64`) is **merged on
> `master` via PR #538**; deployment qualification remains separate. Exact-rational
> persisted FTR obligation `Side` definitions are **merged on `master`** in Slice 2
> ([iso-ftr-obligations.md](iso-ftr-obligations.md), D561, PR #554), and FTR
> option/ARR `Side` definitions are **merged on `master`** in Slice 3
> ([iso-ftr-options-arrs-credit.md](iso-ftr-options-arrs-credit.md), D567, PR #554),
> and ISO Virtual & UTC `Side` definitions (`IsoVirtualDaAwardSide`,
> `IsoVirtualEnergySide`, `IsoVirtualPathSide`) are implemented locally on
> branch `iso-slice-4-virtuals-and-utc` (Slice 4,
> [iso-virtuals-and-utc.md](iso-virtuals-and-utc.md), D574).
> Compiling persisted FTR trades into `RiskEngine.CalculateBinary64`, binomial-tree
> `binary64` solvers, and arm64 cross-architecture CI verification remain planned.

### 2.1 Exact Contractual Mode (`Int128` Fast Path inside `ExactDecimal` & `SignedRatio`)

- Keeps exact decimal/rational semantics (`exact_rational_portfolio_repricing_v1` /
  `exact_rational_half_even_18_v1`) as the default for contractual settlement, invoicing,
  payment rounding and accelerator verification.
- **Merged on `master` (PR #531):**
  - `ExactDecimal` stores an inline `Int128` scaled integer (`|scaled| <= Int128.MaxValue`,
    covering $\pm 1.7014 \times 10^{20}$ at 18 fractional digits with 0 bytes heap allocation)
    plus `BigInteger? overflow` (null whenever inline), promoting transparently up to $10^{24}$
    and demoting back canonically whenever results fit in `Int128`. Exact 256-bit `Mul256`
    multiply-divide, GCD-cancelled `DivideExact` / `/`, `stackalloc char[64]` `TryFormat` /
    `ToString`, zero-allocation `Parse` / `TryParse`, and canonical `Equals` / `GetHashCode`
    preserve 100% bit-for-bit parity with `BigInteger`.
  - `SignedRatio` and `IntegerRounding.RoundQuotient(Int128, ...)` adopt the same inline
    `Int128` fast path (binary Stein GCD, `TryScaleToInt128`), wired cleanly through
    `ExactMoney`, `ExactUnitPrice`, `ExactQuantity`, `ExactNumberText`,
    `ExactDecimalJsonConverter` and `ConnectedCurveExport.DecimalConverter`.
  - Preserves exact wire serialization (canonical decimal/rational strings) and existing
    rounding conventions (`CashRoundingConvention`).

### 2.2 Explicit Risk & Option Mode (`deterministic_binary64_v1`, opt-in)

- Must be explicitly requested (`DeterministicBinary64.PolicyId = "deterministic_binary64_v1"`)
  and recorded on the run receipt (`DeterministicBinary64Receipt`) alongside reduction policy
  (`canonical_pairwise_tree_v1`), transcendental policy (`ieee754_pure_chebyshev_laplace_v1`),
  cancellation threshold and parallelism degree; never silently defaulted.
- **Merged on `master` (PR #531):**
  - **Exact boundary conversion:** `DeterministicBinary64.FromExact` and `FromRatio` perform
    exact 0.5-ULP IEEE-754 conversion strictly at kernel entry, refusing `NaN`/`Infinity` and
    out-of-range rationals with structured `MarketDataException("numeric_overflow", ...)`.
  - **Pure IEEE-754 transcendentals & option kernels:** Clean-room `Exp` ($\le 1$ ULP),
    `Log` ($\le 1$ ULP), split-exponent `NormalPdf` ($< 5 \times 10^{-16}$ rel) and
    `NormalCdf` (exact-affine Chebyshev Clenshaw on $[0, 1]$, $[1, 2]$, $[2, 4]$ and $[4, 8]$
    plus Laplace continued fraction on $[8, 38.5]$, $< 5 \times 10^{-16}$ max abs error and
    strictly bit-adjacent monotone across all branch boundaries) use only IEEE-754 `+`, `-`,
    `*`, `/`, `sqrt` with zero `libm`/`erfc` calls; `BachelierOptionPrice` (signed/negative
    spreads, intrinsic limit, cancellation-free deep-OTM tails), `Black76Price`, and
    `KirkSpreadCallPrice` are verified against 30-digit `LatticeDecimal` / exact-rational
    oracles.
  - **Deterministic parallel reduction:** `CanonicalSum` / `CanonicalSumParallel` implement
    fixed canonical-index binary-counter tree reduction over power-of-2 blocks (1024),
    guaranteed bit-for-bit identical across 1, 2, 4 and 8 threads and permuted input orderings.
  - **Finite-difference cancellation guard & opt-in risk entry point:**
    `FiniteDifferenceCheck` reports `FiniteDifferenceDiagnostic` (`Delta`, `Gamma`,
    `DeltaDigitsLost`, `GammaDigitsLost`, `RelativeStepDigitsLost`, `CancellationWarning`,
    `WarningReason`). `RiskEngine.CalculateBinary64` evaluates supported `FinancialSwapInstrument`
    (fixed/floating and basis/FTR spread obligations), European closed-form `FuturesOptionInstrument`,
    and `HeatRateCallInstrument` over the shared `ConnectedScenario` graph, and explicitly
    refuses unsupported policies or instruments (e.g., American lattice options, futures) with
    `MarketDataException("unsupported_numerical_policy", ...)` — never silently falling back.
- **Merged on `master` via PR #538 (deployment qualification remains separate):**
  - **Persisted receipt & policy schema (migration `0524_binary64_risk_receipts_and_policy.sql`):**
    Adds `numerical_policy` and `binary64_receipt` columns on `risk.jobs` with locale-independent
    (`COLLATE "C"`) D541 predecessor helper guards (`p48a_receipt_upgrade` across all 5 guarded helpers),
    non-destructive backfill of existing exact-rational rows without rewriting retained
    results, strict CHECK invariants on the exact 6-key receipt contract, immutable
    `numerical_policy` + write-once `binary64_receipt` in `risk.guard_inputs()`, explicit
    mode/policy admission in `risk.submit`, atomic receipt persistence in
    `risk.finish_inline_report`, and summary exposure in `risk.summary_inline_report`.
  - **Opt-in HTTP API & `RiskWorker` wiring (`Binary64RiskSupport.cs`, `PortfolioRiskPreview.cs`, `RiskJobs.cs`, `RiskWorker.cs`, `PortfolioRiskBatch.cs`, `FinancialSwaps.cs`):**
    `POST /api/portfolio/risk/catalog` keeps `exact_rational_portfolio_repricing_v1` as the
    default policy while advertising `deterministic_binary64_v1` as an explicit opt-in choice;
    `POST /api/portfolio/risk` and queued `POST /api/portfolio/risk/jobs` + `RiskWorker`
    admit `deterministic_binary64_v1` for static curve-bump `books` runs over supported
    instruments (validated compile-only via `RiskEngine.ValidateBinary64` at admission without
    evaluating scenarios, including booked dated `FinancialSwapInstrument` sides with validated
    `RetainedSchedule` and exact `BigInteger` weight ratios), persist `Binary64ReceiptPayload`
    atomically (including chunked report summaries, with `underStatedPricingPolicy = false` and
    `statedPricingPolicyId = null` so binary64 reports are never conflated with exact-rational
    stated-policy reports), enforce D238 replay / HTTP 409 conflict across differing policies,
    and refuse multipart holdings batches, unsupported modes, omitted/unknown policies, or
    unsupported instruments with HTTP 422 `unsupported_numerical_policy` without silent fallback.
- **Remaining P48A work (not yet implemented):** Compiling persisted Slice 2/3 FTR `Side`s
  into `RiskEngine.CalculateBinary64`, binomial-tree `deterministic_binary64_v1` models, and
  cross-architecture arm64 CI verification.

---

## 3. Proposal P48B — Packed Curve-Grid Slabs and Partitioned/BRIN Interval Storage

Row-per-point storage (`market_data.observations`) works well for sparse OTC curves and
individual exchange settlements, where foreign keys pin individual observation rows. At
20,000–50,000 nodal power curves × 24–60 tenors, storing 480,000–3,000,000 individual rows
per close creates three structural bottlenecks on PostgreSQL:

1. **Row & index amplification:** ~400 bytes/row (~190 MiB per 480k-pt close, ~48 GiB/year at 1 close/day) vs. 8 bytes/point (**3.84 MiB raw / ~1.4 MiB LZ4**, ~50× smaller).
2. **D282 set-based RLS materialization:** [`0158_set_based_read_visibility.sql`](../db/migrations/0158_set_based_read_visibility.sql) replaces per-row RLS with `security.visible_observations()`, which materializes every visible `(catalog_id, revision_id, observation_id)` tuple in scope — untenable at 240M+ nodal observation rows.
3. **Partitioning key conflict on `observations`:** `market_data.observations` has global `PRIMARY KEY (catalog_id, id)`, `UNIQUE (catalog_id, source_code, source_event_id, source_revision_id)` and 9+ incoming FKs without a time column, preventing clean RANGE partitioning by `observed_at`.

Extending D258's packed-block insight ([`side-block-experiment.md`](side-block-experiment.md)) to
high-cardinality curve grids keeps **100% of the system of record inside unmodified stock
PostgreSQL 18/19**:

### 3.1 Proposed PostgreSQL Tables (`market_data.curve_grids` & `market_data.curve_grid_slabs`)

1. **`market_data.curve_grids` (immutable per sealed definition revision):**
   - Key: `(catalog_id, definition_revision_id, grid_id)` with `UNIQUE (catalog_id, definition_revision_id, code)`.
   - Pins exact `reference_catalog_id`, `reference_revision_id`, `quote_code`, `node_count`, `tenor_count`, `layout_sha256` (32 bytes) and packed `topology_payload bytea` (`ftr_topology_v1`: ordered node identifiers, parent DAG indices for Hub → Zone → PNode, and monthly tenor start/end dates).
2. **`market_data.curve_grid_slabs` (`PARTITION BY RANGE (business_date)`):**
   - Key: `PRIMARY KEY (catalog_id, business_date, slab_id)`.
   - Idempotency key (D238): `UNIQUE (catalog_id, business_date, grid_id, source_code, source_event_id, source_revision_id)`.
   - Publication ordering: `UNIQUE (catalog_id, business_date, publication_order)` with `publication_xid xid8`, `observed_at`, `received_at`, optional `corrects_slab_id`, `payload_format` (`ftr_slab_i64e6_v1`), `payload_sha256` and `payload bytea` with `COMPRESSION lz4`.
   - Indexes: `BRIN (business_date, publication_order) WITH (pages_per_range = 16)` for multi-month history/PCA scans + local per-partition B-tree `(catalog_id, grid_id, business_date, role, publication_order DESC)` for point close lookups.
3. **`market_data.curve_grid_slab_knowledge_receipts`:**
   - Mirrors [`0067_interval_series.sql`](../db/migrations/0067_interval_series.sql): `(catalog_id, business_date, publication_order, publication_xid, known_from)` certified via `security.checked_commit_time(publication_xid)`.
4. **Set-based RLS (D282 pattern):**
   - `catalog_id IN (SELECT security.market_catalogs('ReadMarketData')) AND clock_timestamp() < (SELECT security.authority_until('ReadMarketData'))`.
   - Historical cutoff joins operate over hundreds of slab headers (1 row per close) instead of hundreds of millions of point rows.

### 3.2 Binary Slab Payload Format (`ftr_slab_i64e6_v1`)

| Offset | Size | Field |
| --- | --- | --- |
| `0` | 64 bytes | 64-byte aligned header: `magic[8] = "OETRMG01"`, `flags (u32)`, `node_count (u32)`, `tenor_count (u32)`, `scale_exp (i32 = -6)`, `grid_hash[32]`, `reserved[8]` |
| `64` | `ceil(N*T/8)` B | Explicit validity bitmask (60 KiB for 480k points): `1` = quoted, `0` = explicitly absent (raises structured missing-input error if referenced; never defaults to zero) |
| `64 + M` | `N * T * 8` B | Contiguous row-major `[node * tenor_count + tenor]` exact scaled `int64` values ($10^{-6}$ currency/MWh; 3.84 MiB raw, ~1.4 MiB LZ4) |

### 3.3 Partitioning + BRIN for Row-Based Time-Series Tables & Hydration Cleanup

- **`power_data.prices` & `market_data.interval_series_values`:** Both tables already carry `starts_at` in their primary keys and append monotonically in time. Convert both to monthly `PARTITION BY RANGE (starts_at)` with per-partition B-tree `(source_id, starts_at)` (or `(catalog_id, series_id, starts_at, revision)`) for single-node lookups plus `BRIN (starts_at) WITH (pages_per_range = 32)` for bulk all-node window scans and fast partition archival.
- **Write triggers:** In [`0002_market_data.sql`](../db/migrations/0002_market_data.sql), `guard_definition` updates `market_data.revisions.generation` on every inserted definition row (creating dead MVCC tuples in bulk loads), while `guard_observation` runs per-row validation lookups against `revisions`, `series`, `quote_specifications`/`value_specifications` and `observations`. Replacing those `BEFORE INSERT ... FOR EACH ROW` triggers with `AFTER INSERT ... FOR EACH STATEMENT` transition-table triggers (`REFERENCING NEW TABLE`) or set-based batch checks updates `revisions.generation` once per statement and validates bulk inserts set-wise.
- **Typed binary reads:** Replace `SELECT row_to_json(t)::text` + [`ReferenceJson.cs`](../src/OpenEtrm.Api/Presentation/ReferenceJson.cs) triple-JSON parsing on hot market/portfolio paths with binary `NpgsqlDataReader` / `COPY TO STDOUT (FORMAT BINARY)` and cache immutable sealed `CurveModel` revisions in memory by `(catalog_id, revision_id, generation)`.
  - *Slice 1B status (**merged on `master` via PR #531**; deployment qualification remains separate):* Migration [`0504_curve_grid_slabs_and_partitioning.sql`](../db/migrations/0504_curve_grid_slabs_and_partitioning.sql) ships `market_data.curve_grids`, RANGE-partitioned LZ4-compressed `market_data.curve_grid_slabs` (`BRIN (business_date, publication_order) WITH (pages_per_range = 16)` + local B-tree lookup), unpartitioned catalog-global `market_data.curve_grid_slab_publications` journal, `market_data.curve_grid_slab_knowledge_receipts` wired into `security.certify_knowledge(uuid)` with full timeline/origin/monotonicity/current-xact guards, D282 set-based RLS + `risk_worker_service` / `risk.require_worker_attempt()` fences + `vol_surface_close_sweep_v1` write-scope triggers, `READ COMMITTED` D238 idempotent `define_curve_grid`/`publish_curve_grid_slab` (full binary header/LE-dimension/trailing-mask verification + preliminary-after-final refusal), D375 `read_curve_grid_slab` & `read_curve_grid_slab_headers` (enforcing `visible_market_revisions()` and bounded 3,660-day range), installation-operator-only (`automation.operator('ManageInfrastructure')`) bounded `ensure_curve_grid_slab_partitions`, D541 populated-database monthly `PARTITION BY RANGE (starts_at)` + `BRIN (starts_at) WITH (pages_per_range = 32)` upgrades for `power_data.prices` and `market_data.interval_series_values` (routing extreme/Dec-9999 rows to `*_p_default`; operators pre-provision active months ahead of ingestion since stock PG 19 does not offer `SPLIT PARTITION`), statement-level transition-table triggers for `market_data.guard_definition`, `market_data.guard_observation`, and `z_record_market_observation`, and D469 PG18→19 continuity updates (`LOCK TABLE` on `relkind IN ('r','p')` and `xid8` inventory classification). Managed [`CurveGridSlabCodec.cs`](../src/OpenEtrm.MarketData/CurveGridSlabCodec.cs) implements `ftr_slab_i64e6_v1` with immutable `EncodedCurveGridSlab.Payload`, expected-dimension checks, explicit `missing_grid_mark` refusal, and exact `ExactDecimal` parity; [`CurveGridSlabStore.cs`](../src/OpenEtrm.Api/CurveGridSlabStore.cs) and `PreviewDatabase.ReadObservationRows` (`ReadObservationPins`, `ReadObservationFacts`, `ReadObservationWindows`, `FactHistory` with `CommandBehavior.SequentialAccess`) use typed binary `NpgsqlDataReader` without `row_to_json`.
  - Predecessor ACL and trigger-identity inventories use explicit `C` collation,
    so installation locale cannot change their exact upgrade comparisons. The
    disposable storage checks use `en_US.UTF-8` to cover Linux locale ordering.
  - *P48B API & sealed-cache follow-on (**merged on `master` via PR #538**; deployment qualification remains separate):* [`SealedCurveModelCache.cs`](../src/OpenEtrm.Api/SealedCurveModelCache.cs) provides a bounded thread-safe O(1) LRU cache for immutable sealed `CurveModel` revisions keyed by mandatory `(catalogId, definitionRevisionId, generation, referenceCatalogId, referenceRevisionId)` wired into `PreviewDatabase.Read` / `PreviewData` and shared across `RiskWorker` jobs (strictly post-RLS and complete-revision only; draft/partial reads never enter or read the cache). [`CurveGridSlabRoutes.cs`](../src/OpenEtrm.Api/CurveGridSlabRoutes.cs) (with matching 6 MiB / 12 MiB `POST` limits and `413` handlers in `deploy/nginx.conf.template`) exposes `POST/GET /api/market-data/curve-grids`, `POST /api/market-data/curve-grid-slabs`, `GET /api/market-data/curve-grid-slabs/headers`, and `GET /api/market-data/curve-grid-slabs/{slabId}?businessDate=YYYY-MM-DD` (backed by metadata-first single-payload-fetch `CurveGridSlabStore.ReadSlabById` and zero-array-allocation `CurveGridSlabCodec.InspectSummary`) enforcing session auth, D282 RLS, D238 idempotency/409 conflicts, D375 commit-certified cutoffs & working-mode `use_market_context` revision visibility, pre-allocation Base64 bounds, SHA-256 verification, historical-view write refusal, and strictly bounded paged/sliced reads (`MaxHeaderPageLimit = 200`, `MaxSliceNodes = 256`, `MaxSlicePoints = 4096`) with no unpaged point dump. `PreviewDatabase.ReadFrameObservations` still uses PostgreSQL `to_jsonb` and `COPY TO STDOUT (FORMAT BINARY)` streaming remains proposed.
- **Optional edge analytics tier (deferred until needed):** Keep PostgreSQL as the sole database for forward FTR closes (2 years of 480k-pt daily closes fits in < 1 GiB LZ4). If multi-year 5-minute/hourly nodal LMP backtesting or multi-million-row risk-cube exploration later outgrows PG, add an immutable Arrow/Parquet read-only tier fed by **Polars** (ISO scrape ETL/TOU shaping into slabs) and queried by **DuckDB** or **Polars** strictly over PG-authorized manifests.

---

## 4. Proposal P48C — Sparse CSR Inverted Risk Dispatch, FTR Instruments and Low-Rank Factor MC

### 4.1 Inverted CSR Risk Index (`CurveNode -> AffectedUnits -> AffectedBooks`, then `Side`-Level Extensions)

OpenETRM's `DependencyPlan` + `GraphSession` already uses compressed sparse row (CSR)
forward/reverse adjacency arrays to evaluate sparse curve shocks in $O(\text{affected curve nodes})$.
Before P48C, `ConnectedPortfolioRisk` / `ValuationPortfolio.PV` iterated all $U$ unit
contracts and scopes on every scenario ($O(F \times U)$).

- **Slice 1A — Merged on `master` via PR #531 (deployment qualification remains separate):**
  - `GraphSession.TryCollectAffectedNodesSince` exposes exact affected graph nodes per overlay (`stackalloc` sparse capture for `<= 64` nodes; zero-overhead `MemoPage` bitmask scan above 64).
  - `PortfolioRiskIndex` compiles immutable inverted CSR arrays once per `PortfolioRiskCalculation` mapping changed curve nodes to affected unit scopes and canonical `BookCurrencyValue` totals / `UnassessedDays` deltas (`PVSparseBooks` and sparse-indexed `Holdings` `PV`).
  - `PreparedValuationEnvironment.RequireChildInputs` validates only newly shifted volatilities and sticky-moneyness-affected underlyings on same-clock child bumps; `CurveModel.Materialize` uses a cached `CurveMaterializationPlan` (`ConditionalWeakTable`) to rebuild only affected evaluations.
- **Side-Level CSR & Qualified Intra-Hub Cancellation Skipping — Merged on `master` via PR #537 (deployment qualification remains separate):**
  - `PortfolioRiskIndex` upgrades to a 3-level inverted CSR (`curveNode -> unique immutable Side -> unitScope -> bookNetHoldings`) alongside a residual `curveNode -> directUnitScope` CSR preserving leaf `FuturesContract` / `FuturesOptionInstrument` and instrument-level input dispatch, exposing `IndexedSideHits` and `SkippedCancellations` on `ConnectedRiskWork` / `ConnectedScenarioWork`.
  - Compile-time linear spread qualification (`TryQualifyLinearSpreadCancellation`) strictly admits only proven opposite-coefficient two-`FloatingSide` `FinancialSwapInstrument` / `ScheduledFinancialSwap` scopes with matching exact currency, quantity, unit multiplier, payment dates, allocations, weights, cached `BaseSideContexts` discount factors (zero extra `ISideDiscounting.Resolve` calls), and captured immutable base price ratios (zero extra `baseMarket.Price` calls or `GraphSession` lock contention on depth ≥ 1 layered base scenarios), refusing any scaled child (`ScaleAdd`), asymmetric `QuantityRatio`, differing discounts, volatility, or nonlinear instrument.
  - At bump time, `TrySkipCancelledScope` applies an $O(\text{pairs})$ `NodeEpoch` pre-filter (zero extra `Price` / `ReusedReads` calls on single-leg basis bumps) and verifies exact rational `curLeft.Ratio - pair.BaseLeftRatio == curRight.Ratio - pair.BaseRightRatio` while executing full curve evaluation and quote-bounds validation on affected legs, preserving bit-for-bit exact rational parity in both `Books` and `Holdings` modes across sequential and parallel runs.

### 4.2 FTR Instrument & Side Compositions + Optional Qualified Accelerators

- **FTR Obligation:** Persisted exact-rational FTR/CRR/TCR/TCC obligations (`IsoTransmissionRightInstrument` composing `IsoNodeCongestionSide` / `IsoPathCongestionSide` and `IsoFtrAcquisitionSide`) are **merged on `master`** in Slice 2 ([iso-ftr-obligations.md](iso-ftr-obligations.md), D561, PR #554), evaluating generically in `RiskEngine`.
  - *Optional Accelerator ([`architecture.md §5.3`](architecture.md)):* A qualified **Sparse Linear Incidence Map** collapses all linear FTR Obligations into net discounted quantity $w \in \mathbb{R}^{N \cdot T}$ per `(book, node, tenor)`, computing exact deltas via $J_{\text{curve}}^T w$ and collapsing linear obligations in Monte Carlo to one factor dot product per path. Implemented for the SoA kernel (`FtrSoaEngine.CalculateLinearAcceleratedLadder` / `VerifyAcceleratorAgainstBlackBox`, merged on `master` via PR #536); wiring persisted Slice 2 FTR trades and slabs into `FtrSoaEngine` and Monte Carlo projection remains planned.
- **FTR Option:** Persisted exact-rational FTR/CRR options (`IsoPathCongestionOptionSide` + `IsoTransmissionRightInstrument.CreateOption`, 30-digit Bachelier normal spread-call model, ERCOT Hub/LZ vs. §7.9.1.2 RN derating) and ARRs (`IsoArrInstrument`, `IsoArrSide`) are **merged on `master`** in Slice 3 ([iso-ftr-options-arrs-credit.md](iso-ftr-options-arrs-credit.md), D567, PR #554). Supported as `FtrLegKind.BachelierSpreadOption` and `FtrLegKind.KirkSpreadOption` in the SoA kernel (PR #536); wiring persisted Slice 3 FTR option trades into `FtrSoaEngine` / `deterministic_binary64_v1` remains planned.
  - *Future Optional Accelerator:* Reverse-mode Adjoint Algorithmic Differentiation (AAD) for portfolios dominated by nonlinear options across tens of thousands of factors.

### 4.3 Low-Rank Factor + Idiosyncratic Monte Carlo (Lifting the 128-Factor Cap)

Dense covariance over $F = 480{,}000$ curve points requires 1.84 TiB and $O(F^3)$ Cholesky —
infeasible in any runtime. P48C introduces an explicit factor-model risk specification:

$$\Delta \text{LMP} = \mu + B \, z + \sigma_{\text{idio}} \odot \varepsilon, \qquad B \in \mathbb{R}^{F \times K} \;\; (K \in [1, 100] \text{ PCA / hub / binding-constraint factors})$$

- **Merged on `master` via PR #537 (deployment qualification remains separate):**
  - [`DeterministicCounterRng.cs`](../src/OpenEtrm.MarketData/Risk/DeterministicCounterRng.cs): stateless Philox-4x32-10 counter-based RNG (`philox4x32_10_polar_ieee754_v1`) with pure IEEE-754 Marsaglia polar normal variates using `DeterministicBinary64.Log` and hardware `Math.Sqrt` (zero platform `libm` calls).
  - [`LowRankFactorMonteCarlo.cs`](../src/OpenEtrm.MarketData/Risk/LowRankFactorMonteCarlo.cs): explicit opt-in `LowRankFactorMonteCarlo.PolicyId = "low_rank_factor_mc_binary64_v1"` lifting the 128-factor cap to $F \le 4{,}000{,}000$ curve points and $K \in [1, 100]$ factors (refusing missing/wrong policies, negative vols, ambiguous drift modes, unsupported Kirk puts/negative signs, and non-positive simulated Kirk leg prices without silent clamping).
  - Linear obligations aggregate canonically to sparse per-book weights $w_{b,p}$, project once onto $K$ factors ($a_b = w_b^T B$) with compact worker-local canonical banks, and compute exact multi-book idiosyncratic covariance via complete-pivoted $B \times B$ PSD Cholesky on $C_{a,b} = \sum_p (w_{a,p} \sigma_{\text{idio},p})(w_{b,p} \sigma_{\text{idio},p})$ with per-entry $\sqrt{C_{ii}}\sqrt{C_{jj}}$ reconstruction verification (preserving exact cross-book idiosyncratic cancellation and multi-scale residual variance, while sharing exact counter-addressed nodal draws $\varepsilon_{q,p}$ with canonical pairwise accumulation on nodes touched by nonlinear options).
  - Nonlinear FTR options (Bachelier calls/puts on signed/negative spreads and Kirk spread calls) precompute spread loadings $L_j = \text{sign}_j (B_{\text{sink}(j)} - B_{\text{src}(j)})$ and evaluate 8-path blocks via exact IEEE-754 SIMD FMA (`Vector512` / `Vector256` / ARM64 `AdvSimd` / scalar `Math.FusedMultiplyAdd`) paired with bit-identical pure-IEEE-754 AVX2 8-lane `DeterministicBinary64.BachelierOptionPrice8` / `KirkSpreadCallPrice8` (with full parameter validation and lowest-lane fault precedence), thread-local worker scratch reuse, SoA canonical pairwise tree reduction, and scale-safe sample `StdDev`, guaranteeing bit-for-bit identity across 1, 2, 4 and 8 threads (`1T == 2T == 4T == 8T`) and Euler component VaR/ES reconciliation.
- **Remaining P48C / API scaling work (planned):** Replace API/UI hardcoded ceilings (`MaxHoldingsBumps = 16`, `MaxBooksBumps = 4096`, `MaxJointResultValues = 250000`, `ConnectedCalculationCache(16, 250000)`) with explicit versioned operating limits (P42), compile persisted Slice 2/3 FTR trades into `FtrSoaEngine` / `deterministic_binary64_v1`, wire persisted job receipts for `low_rank_factor_mc_binary64_v1`, and add streaming/paged binary or Arrow report artifacts so browser views never ship unpaged 480k-row JSON payloads.

---

## 5. Proposal P48D — Runtime-Agnostic Compute-Kernel Boundary (`.NET 10` First; Rust Option Preserved)

To keep the option open between pure optimized `.NET 10`, a lean **Rust** native kernel, or
a **C++20** native kernel without coupling business rules to a runtime choice, P48D defines a
narrow, stateless, Structure-of-Arrays (SoA) execution contract:

```text
Inputs (immutable flat buffers / Arrow IPC or pinned spans):
  - CurveDagSoA:      parent_idx[N*T], op_code[N*T], rev_child_offsets[], rev_children[]
  - MarketSlab:       quotes_i64e6[N*T], validity_bits[], discount_factors[T], vols[]
  - PortfolioSoA:     leg_sink[L], leg_src[L], leg_book[L], leg_scale[L], leg_kind[L],
                      pt_leg_offsets[], pt_legs[]
  - RunSpec:          numerical_policy_id, shock_list[] | mc_factor_loadings[N*T*K] + seed
Outputs (deterministic flat arrays, fixed canonical ordering):
  - BookBasePV[B]
  - FactorDelta[F], FactorGamma[F] (or sparse non-zero CSR by book)
  - PathPnL[P], VaR/ES partition receipts
  - WorkCounters (curve_evals, side_evals, unit_evals, skipped_cancellations)
```

### `.NET 10` SoA Compute Kernel Implementation (P48D, merged on `master` via PR #536)

> **Status:** Merged on `master` via PR #536 (deployment qualification remains separate).

The managed `.NET 10` P48D kernel in `src/OpenEtrm.MarketData/Risk/Soa/` implements the
stateless SoA execution boundary directly over P48B's [`CurveGridSlab`](../src/OpenEtrm.MarketData/CurveGridSlabCodec.cs)
and P48A's explicit [`DeterministicBinary64`](../src/OpenEtrm.MarketData/DeterministicBinary64.cs)
(`deterministic_binary64_v1`) primitives:

- **[`CurveTopologyCodec.cs`](../src/OpenEtrm.MarketData/Risk/Soa/CurveTopologyCodec.cs) (`ftr_topology_v1`, magic `OETRMT01`):** Deterministic binary encoder/decoder for single-parent curve-grid DAGs (`DirectQuote`, `AddSpread`, `MultiplyScale` with explicit non-zero `ScaleI64E6`) and strictly ordered non-overlapping half-open tenors. Computes `LayoutSha256` identically to `CurveGridSlabCodec.ComputeGridLayoutHash`, enforces iterative Kahn topological sorting (refusing cycles, duplicate codes, invalid UTF-8/NUL, reserved bytes, trailing bytes, or bad hashes), and binds slabs cryptographically to topologies.
- **[`CurveDagSoa.cs`](../src/OpenEtrm.MarketData/Risk/Soa/CurveDagSoa.cs):** Immutable flat SoA curve DAG over `PointCount = NodeCount * TenorCount` with topological ordering, `PointTopoRank`, and reverse-child CSR (`RevChildOffsets`, `RevChildren`). `EvaluateForward` evaluates `CurveGridSlab` rows with zero heap allocations and propagates absent ancestor marks as cleared validity bits + `NaN` (never defaulting to zero); `CollectAffectedPoints` propagates single-factor shocks in zero-allocation BFS topological order using per-worker `CurveDagShockScratch`.
- **[`MarketSlabView.cs`](../src/OpenEtrm.MarketData/Risk/Soa/MarketSlabView.cs):** Bridges a verified `CurveGridSlab`, `CurveDagSoa`, explicit strictly-positive per-tenor `DiscountFactors`, and optional validated Bachelier (`SpreadVols`, `Taus`, `Strikes`, `OptionRights`) and Kirk (`KirkLongVols`, `KirkShortVols`, `KirkCorrelations`) parameter arrays. Dereferencing any absent point or descendant of an absent point throws `MarketDataException("missing_grid_mark", ...)`.
- **[`PortfolioSoa.cs`](../src/OpenEtrm.MarketData/Risk/Soa/PortfolioSoa.cs):** Compiles `FtrLegSpec` entries (`LinearObligation`, `BachelierSpreadOption`, `KirkSpreadOption`, explicit `+1`/`-1` sign supporting PJM `+1` and NYISO `-1`, explicit same-tenor enforcement) into permutation-invariant canonical `(BookId, LegId)` SoA arrays with deduplicated inverted CSR indices (`PointLegOffsets`/`PointLegs` and `OptionPointLegOffsets`/`OptionPointLegs`) and precomputed `BaseSideEvalCount`.
- **[`FtrSoaEngine.cs`](../src/OpenEtrm.MarketData/Risk/Soa/FtrSoaEngine.cs):**
  - Requires explicit `DeterministicBinary64.PolicyId` (`deterministic_binary64_v1`) and emits a `DeterministicBinary64Receipt` plus `SoaWorkCounters` (`CurveEvals`, `SideEvals`, `UnitEvals`, `SkippedCancellations`); refuses any other or empty policy with `unsupported_numerical_policy`.
  - `EvaluateBase`: chunked parallel base PV with canonical pairwise tree book reduction (`canonical_pairwise_tree_v1`), zero-allocation deterministic lowest-index parallel exception propagation, and `1T == 2T == 4T == 8T` bit-identity.
  - `CalculateBlackBoxLadder`: generic black-box sparse CSR finite-difference ladder with qualified intra-hub/intra-zone zero-net-shift (`dSink - dSrc == 0`) cancellation skipping for shift-invariant linear obligations and Bachelier spread options (never skipping lognormal Kirk options or `MultiplyScale` non-unity spreads), proven bit-for-bit identical between `enableCancellationSkipping: true` and `false`.
  - `CalculateLinearAcceleratedLadder` / `CalculateFullLinearAcceleratedLadder`: qualified Sparse Linear Incidence + reverse-topological DAG adjoint ($J_{\text{curve}}^T w$) accelerator for linear obligations combined with exact black-box sparse CSR repricing for nonlinear option legs, compact sparse CSR output (`FactorEntryOffsets`, `EntryBookIndices`, `EntryDeltas`, `EntryGammas`), and built-in `VerifyAcceleratorAgainstBlackBox` parity verifier.
- **Verified Release benchmark (`--p48d-bench` on 2-vCPU X64 `.NET 10.0.15`):** On 20,000 nodal curves × 24 monthly tenors (480,000 curve points) + 50,000 FTR spreads (40,000 linear obligations + 10,000 Bachelier options across 10 books), Base PV ran in **6.93 ms** (2T) / **9.96 ms** (1T) against the `< 50 ms` target, and the full 480,000-factor accelerated sensitivity ladder ran in **151.29 ms** (2T) / **180.31 ms** (1T) against the `< 500 ms` target (`processWorkingSet = 190.80 MiB`); see [`docs/risk-benchmark.md`](risk-benchmark.md) and [`docs/verification.md`](verification.md).
- **Remaining P48D / Phase 2 work (not yet implemented):** Persisted job receipts for low-rank factor Monte Carlo (`mc_factor_loadings` + `PathPnL` + VaR/ES; standalone managed `LowRankFactorMonteCarlo` merged in PR #537), API/worker wiring to load persisted `curve_grids` / `curve_grid_slabs` and booked Slice 2/3 FTR trades into `FtrSoaEngine`, distributed single-run factor/path sharding, server-side paged/searchable 20k+ curve UI tables, arm64 cross-architecture CI verification, and optional drop-in Rust native kernel if multi-GB GC tail latency or CORE-MATH gates trigger.

### Runtime Evaluation Gate (Owner Selection After Phase 0 Measurement)

| Candidate | Status | Strengths | Tradeoffs | Decision Trigger |
| --- | --- | --- | --- | --- |
| **Optimized `.NET 10`** (`Span<T>`, `Vector256`/`512`, `Int128`, `Parallel.For`, unmanaged arenas) | **Selected for Phase 1/2** (P48D SoA kernel merged on `master` via PR #536) | Single language/build/debugger; zero FFI marshaling; within ~1.3–1.8× of Rust/C++ on pure compute | Managed GC pause risk on multi-GB heaps; requires custom CORE-MATH port for cross-arch bit-identical transcendentals; weaker BLAS/GPU ecosystem | Primary Phase 1/2 implementation behind the P48D SoA boundary |
| **Lean Rust Kernel** (`openetrm-calc-core`, `cdylib` P/Invoke or Arrow Flight stateless worker) | **Preserved Phase 2 option** | Zero GC pauses at any RAM size; memory-safe; native `rayon`, `core-math`, `faer`/OpenBLAS, zero-copy Arrow; clean GPU (`wgpu`/CUDA) path | Second toolchain & ABI versioning; must keep heavy crates (like `polars`) outside the pricing DLL | Drop in behind the same P48D boundary if multi-GB zero-GC tail latency, cross-arch CORE-MATH bit-reproducibility or distributed Arrow workers become binding |
| **C++20 Kernel** (Clang/OpenMP/BLAS-LAPACK/CUDA/Enzyme) | Not selected | Highest ceiling with optimized BLAS/LAPACK, CUDA and Enzyme LLVM AAD | Manual memory-safety burden and heavier cross-platform dependency management | Revisit only if custom CUDA kernels or Enzyme AAD become primary requirements |

*(Java/JVM is explicitly rejected: no memory-layout advantage over `.NET 10` value types today and high migration cost.)*

---

## 6. Staged Delivery Plan and Acceptance Gates

1. **Phase 0 (merged on `master` via PR #531; deployment qualification remains separate):** Fixed localized algorithmic/allocation regressions in the existing C# engine (`BookValuation` `Books`-mode scan, `MarketSnapshot.HasCoherentSelections` caching, `ExactMoney.Subtract`/`SignedRatio` fast paths, `ExactRepricing.Measure`, `CurveModel.QuoteFactors`/`WithShifts` and `ConnectedCurveExport.VariableSources()` indexing, `FixedSide`/`FloatingSide.GenerateSchedule` caching, `SidePaymentCash` $O(R^2)$ reset loop, `PortfolioRiskPreview.PresentSensitivity` $O(F^2)$ indexing). See [`docs/risk-benchmark.md`](risk-benchmark.md) for verified host, workload, counter and memory tables.
2. **Phase 1 (P48C inverted CSR → P48B storage → P48A numerical modes — merged on `master` via PRs #531, #537 and #538; deployment qualification remains separate):**
   - **Slice 1A — P48C Inverted CSR Risk Dispatch (merged on `master` via PR #531):** Exposed sparse affected graph nodes from `GraphSession`, compiled 2-level inverted CSR `curveNode → scopes → bookHoldings` (`PortfolioRiskIndex`, `PVSparseBooks`, sparse-indexed `Holdings` `PV`), sparse `CurveModel.Materialize`, and incremental `RequireChildInputs` in `.NET 10`, preserving 100% generic black-box repricing and exact rational outputs. See [`docs/risk-benchmark.md`](risk-benchmark.md) and [`docs/verification.md`](verification.md) for verified checks and measurements.
   - **Slice 1A-ext — Curves, Graph Overlays & Parallel Bump Dispatch (merged on `master` via PR #531):** Replaced anonymous-object/JSON-tree SHA-256 hashing (`ConnectedCurvePlan.ManifestId`, `ConnectedScenario.Id`, `ConnectedIdentity`) with byte-identical streaming `Utf8JsonWriter` + `IncrementalHash` (`StreamingSha256Json`); added compact inline sparse `GraphSession<T>` overlays (`<= 64` affected nodes with zero `MemoPage`/`Dictionary` allocation, mid-BFS promotion at 65, single-node `WithOffset`, and inline `stackalloc Frame[8]` DFS stack); cached immutable `TargetIndex` and `ConnectedInputEvidence` on `ConnectedCurvePlan` (`Volatile.Read` acquire fences) and eliminated redundant compile/prepare/evaluate allocations (`ExactUnitPrice.ToExactDecimal`/`RequireQuoteExact`, empty-`sourceSnapshots` fast path, `ConnectedMarket` cleanup); and added deterministic parallel multi-bump execution in `RiskEngine.CalculateExact` (`totalBumps >= 8 && Environment.ProcessorCount > 1`, non-interval portfolios) with per-worker `ScopeFilterScratch`, pre-allocated output slots, deterministic index-order work reduction, and lowest-index first-exception propagation. See [`docs/verification.md`](verification.md) for executed checks.
   - **Slice 1B — P48B PostgreSQL Storage & Hydration (merged on `master` via PR #531 and PR #538):** Migration `0504_curve_grid_slabs_and_partitioning.sql` (`curve_grids`, RANGE-partitioned LZ4 `curve_grid_slabs` + `curve_grid_slab_knowledge_receipts`, D541 populated monthly RANGE+BRIN upgrades on `power_data.prices` & `market_data.interval_series_values`, locale-independent `C`-collation upgrade inventories, statement-level `guard_definition`/`guard_observation` triggers), `CurveGridSlabCodec` (`ftr_slab_i64e6_v1`), typed binary `CurveGridSlabStore`, typed binary `PreviewDatabase.ReadObservationRows`, disposable PG19 suite `tools/check_curve_grid_slabs.py`, `SealedCurveModelCache` wired into `PreviewDatabase.Read` / `PreviewData` and `RiskWorker`, plus typed bounded HTTP `CurveGridSlabRoutes` with matching `deploy/nginx.conf.template` body limits. See [`docs/verification.md`](verification.md) for verified checks.
   - **Slice 1C — P48A Managed Numerical Modes (merged on `master` via PR #531 and PR #538):** Managed `Int128` exact fast path (`ExactDecimal`, `SignedRatio`, `IntegerRounding`, `ExactMoney`/`ExactUnitPrice`/`ExactQuantity`), explicit opt-in `deterministic_binary64_v1` primitives + `RiskEngine.CalculateBinary64`, migration `0524_binary64_risk_receipts_and_policy.sql`, persisted `DeterministicBinary64Receipt` & opt-in `numericalPolicy` across `/api/portfolio/risk*` and `RiskWorker`, compile-only `RiskEngine.ValidateBinary64`, dated `RetainedSchedule` swap compilation, and disposable PG19 suite `tools/check_binary64_receipts_and_slabs.py`. Exact-rational persisted FTR Obligation / Option / ARR `Side` definitions subsequently merged in Slices 2–3 (D561/D567, PR #554); compiling persisted FTR trades into `RiskEngine.CalculateBinary64` / `FtrSoaEngine`, binomial-tree `binary64` solvers, and arm64 cross-arch CI verification remain planned.
   - **Slice 1D — P48C Side-Level CSR, Cancellation Skipping & Low-Rank Factor MC (merged on `master` via PR #537; deployment qualification remains separate):** Upgraded `PortfolioRiskIndex` to 3-level Side-level CSR (`curveNode → Side → unitScope → bookNetHoldings`) + leaf residual CSR and qualified zero-net-shift intra-hub cancellation skipping (`NodeEpoch` pre-filter, cached `BaseSideContexts` discounts and base price ratios, exact curve-bounds preservation); implemented `DeterministicCounterRng` (`philox4x32_10_polar_ieee754_v1`) and opt-in `LowRankFactorMonteCarlo` (`low_rank_factor_mc_binary64_v1`, $K \in [1, 100]$, $F \le 4\text{M}$, complete-pivoted $B \times B$ multi-book PSD idiosyncratic Cholesky, 8-path SIMD FMA + bit-identical AVX2 `BachelierOptionPrice8`/`KirkSpreadCallPrice8`, worker-local scratch reuse, scale-safe `StdDev`, and SoA canonical tree reduction). See [`docs/risk-benchmark.md`](risk-benchmark.md) and [`docs/verification.md`](verification.md) for verified checks and `--p48c-bench` measurements.
3. **Phase 2 (P48D + Distributed Scale-Out):** The `.NET 10` SoA Curve DAG & FTR compute kernel (`CurveTopologyCodec`, `CurveDagSoa`, `MarketSlabView`, `PortfolioSoa`, `FtrSoaEngine` with black-box sparse CSR ladder, intra-hub cancellation skipping, and qualified Sparse Linear Incidence $J^T w$ accelerator) is **merged on `master` via PR #536**, and exact-rational persisted FTR Obligation / Option / ARR `Side`s are **merged on `master` via PR #554** (D561/D567; deployment qualification remains separate). Remaining Phase 2 items: API/worker persistence wiring for `low_rank_factor_mc_binary64_v1` and loading persisted slabs and booked FTR trades into `FtrSoaEngine`, distributed single-run factor/path sharding, server-side paged/searchable UI tables for 20k+ curves, and optional Rust native workers if multi-GB GC/CORE-MATH gates trigger.
4. **Phase 3 (Targeted Accelerators):** Reverse-mode AAD for heavy nonlinear books, optional GPU backend for 100k+ path MC / storage DP, and Polars/DuckDB edge pipelines if multi-year sub-hourly LMP backtesting requires it.

### Mandatory Verification Gates (Before Promoting Any P48 Slice to a D-Record)

- **Independent oracle checks:** Every FTR Obligation/Option PV, delta, gamma, cancellation, and VaR/ES output verified against an independent closed-form / exact-rational reference outside timing.
- **Determinism checks:** Identical outputs across 1, 2, 8 and 32 threads, permuted input orderings, and (for `deterministic_binary64_v1`) x86_64 vs. arm64.
- **Temporal & authority checks:** Backdated slab corrections never enter earlier knowledge cutoffs; D282 RLS enforces current permissions on historical slab reads; duplicate slab writes are idempotent no-ops (D238).
- **Published workload benchmark:** Report unique contracts, curve points, scenarios, evaluated work counters, resident memory and host specs (never trade count alone).
