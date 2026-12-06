# FTR-Scale Calculation and Storage Architecture (Proposal P48)

> **Status:** Proposed design (`P48`), **not merged and not qualified for production**.
> No database migration or native runtime dependency is activated by this document.
> Following Phase 0 measurements on local branch `perf/phase0-quick-wins`, the owner
> selected **optimized `.NET 10` behind the P48D SoA boundary** for Phase 1/2 first
> (keeping a lean Rust kernel as a drop-in Phase 2 option if multi-GB GC pauses or
> cross-arch CORE-MATH bit-identity become binding), starting with **P48C inverted
> CSR risk dispatch**.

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

> **Branch status:** The managed `Int128` exact fast path (§2.1) and opt-in
> `deterministic_binary64_v1` risk/option primitives and `RiskEngine.CalculateBinary64`
> entry point (§2.2) are **implemented on branch `perf/p48a-int128-binary64`** (pending
> review and merge; not deployed or qualified). Persisted database/API job-receipt wiring for
> `deterministic_binary64_v1`, first-class FTR `Side` definitions, binomial-tree `binary64`
> solvers, and arm64 cross-architecture CI verification remain planned.

### 2.1 Exact Contractual Mode (`Int128` Fast Path inside `ExactDecimal` & `SignedRatio`)

- Keeps exact decimal/rational semantics (`exact_rational_portfolio_repricing_v1` /
  `exact_rational_half_even_18_v1`) as the default for contractual settlement, invoicing,
  payment rounding and accelerator verification.
- **Implemented on `perf/p48a-int128-binary64`:**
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
- **Implemented on `perf/p48a-int128-binary64`:**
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
    refuses unsupported policies or instruments (e.g., American lattice options) with
    `MarketDataException("unsupported_numerical_policy", ...)` — never silently falling back.
- **Remaining P48A work (not yet implemented):** API/database persistence of
  `DeterministicBinary64Receipt` on queued risk jobs, binomial-tree `deterministic_binary64_v1`
  models, and cross-architecture arm64 CI verification.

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
- **Optional edge analytics tier (deferred until needed):** Keep PostgreSQL as the sole database for forward FTR closes (2 years of 480k-pt daily closes fits in < 1 GiB LZ4). If multi-year 5-minute/hourly nodal LMP backtesting or multi-million-row risk-cube exploration later outgrows PG, add an immutable Arrow/Parquet read-only tier fed by **Polars** (ISO scrape ETL/TOU shaping into slabs) and queried by **DuckDB** or **Polars** strictly over PG-authorized manifests.

---

## 4. Proposal P48C — Sparse CSR Inverted Risk Dispatch, FTR Instruments and Low-Rank Factor MC

### 4.1 Inverted CSR Risk Index (`CurveNode -> AffectedUnits -> AffectedBooks`, then `Side`-Level Extensions)

OpenETRM's `DependencyPlan` + `GraphSession` already uses compressed sparse row (CSR)
forward/reverse adjacency arrays to evaluate sparse curve shocks in $O(\text{affected curve nodes})$.
Before P48C, `ConnectedPortfolioRisk` / `ValuationPortfolio.PV` iterated all $U$ unit
contracts and scopes on every scenario ($O(F \times U)$).

- **Slice 1A — Implemented on PR branch `perf/phase0-quick-wins` (pending review and merge; not deployed or qualified):**
  - `GraphSession.TryCollectAffectedNodesSince` exposes exact affected graph nodes per overlay (`stackalloc` sparse capture for `<= 64` nodes; zero-overhead `MemoPage` bitmask scan above 64).
  - `PortfolioRiskIndex` compiles immutable 2-level inverted CSR arrays once per `PortfolioRiskCalculation`:
    1. `curveNode -> affectedUnitScopeIds` (covering declared `Dependencies` plus sticky-moneyness `VolatilityInput.Transport.Underlying`, alongside direct/surface volatility and time-dependent scope maps).
    2. `unitScopeId -> affectedBookNetHoldings` (mapping changed units directly into canonical `BookCurrencyValue` totals and `UnassessedDays` deltas in `PVSparseBooks`, while sparse-indexed `PV` preserves full `RiskDetail.Holdings` parity).
  - `PreparedValuationEnvironment.RequireChildInputs` validates only newly shifted volatilities and sticky-moneyness-affected underlyings on same-clock child bumps; `CurveModel.Materialize` uses a cached `CurveMaterializationPlan` (`ConditionalWeakTable`) to rebuild only affected evaluations.
  - On any factor shock $f$, the engine walks the affected graph nodes, deduplicates candidate scopes via an integer epoch counter (`ScopeFilterScratch`) in ascending order, evaluates only genuinely affected scopes through the exact generic black-box repricer, and accumulates incremental book P&L directly.
- **Remaining proposed P48C dispatch extensions (not yet implemented):**
  - Explicit Side-level CSR (`curveNode -> affectedSideIds -> affectedUnitScopeIds`) to complement D516 `SideValuationContexts` sharing.
  - Qualified skipping of intra-hub/intra-zone spreads whose sink and source moved identically (`netShift == 0`) so hub-level parallel shocks avoid redundant spread repricing while preserving 100% generic black-box equivalence.

### 4.2 FTR Instrument & Side Compositions + Optional Qualified Accelerators

- **FTR Obligation:** Composed as a two-Side `Instrument` (`+1 × FloatingSide(Sink)` and `-1 × FloatingSide(Source)`) over the nodal curve grid, with trade holding quantity in MW/MWh applied once externally.
  - *Optional Accelerator ([`architecture.md §5.3`](architecture.md)):* A qualified **Sparse Linear Incidence Map** collapses all linear FTR Obligations into net discounted quantity $w \in \mathbb{R}^{N \cdot T}$ per `(book, node, tenor)`, computing exact deltas via $J_{\text{curve}}^T w$ and collapsing linear obligations in Monte Carlo to one factor dot product per path. CI validates bit/tolerance agreement against generic black-box repricing on every release.
- **FTR Option:** Concrete nonlinear spread `Side` over `(SinkCurve, SourceCurve, SpreadVol)` priced via Bachelier (normal spread model, supporting negative nodal LMP spreads) or Kirk under `deterministic_binary64_v1`.
  - *Future Optional Accelerator:* Reverse-mode Adjoint Algorithmic Differentiation (AAD) for portfolios dominated by nonlinear options across tens of thousands of factors.

### 4.3 Low-Rank Factor + Idiosyncratic Monte Carlo (Lifting the 128-Factor Cap)

Dense covariance over $F = 480{,}000$ curve points requires 1.84 TiB and $O(F^3)$ Cholesky —
infeasible in any runtime. P48C introduces an explicit factor-model risk specification:

$$\Delta \text{LMP} = B \, z + \varepsilon, \qquad B \in \mathbb{R}^{F \times K} \;\; (K \approx 16\text{--}100 \text{ PCA / hub / binding-constraint factors})$$

- Linear obligations project once onto $K$ factors ($w_{\text{lin}}^T B$), evaluating each path in $O(K)$.
- Nonlinear FTR options precompute spread loadings $L_j = B_{\text{sink}(j)} - B_{\text{src}(j)}$ and evaluate blocks of 8 paths simultaneously via SIMD FMA (`opt_loadings [N_opt × K] × Z [K × P]`).
- Replace hardcoded ceilings (`MaxHoldingsBumps = 16`, `MaxBooksBumps = 4096`, `MaximumFactors = 128`, `MaxJointResultValues = 250000`, `ConnectedCalculationCache(16, 250000)`) with explicit versioned operating limits (P42) and streaming/paged binary or Arrow report artifacts so `/workspace/navigation`, `PortfolioRiskPreview.Catalog` and risk grids never ship unpaged 480k-row JSON payloads to the browser.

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

### Runtime Evaluation Gate (Owner Selection After Phase 0 Measurement)

| Candidate | Status | Strengths | Tradeoffs | Decision Trigger |
| --- | --- | --- | --- | --- |
| **Optimized `.NET 10`** (`Span<T>`, `Vector256`/`512`, `Int128`, `Parallel.For`, unmanaged arenas) | **Selected for Phase 1/2** | Single language/build/debugger; zero FFI marshaling; within ~1.3–1.8× of Rust/C++ on pure compute | Managed GC pause risk on multi-GB heaps; requires custom CORE-MATH port for cross-arch bit-identical transcendentals; weaker BLAS/GPU ecosystem | Primary Phase 1/2 implementation behind the P48D SoA boundary |
| **Lean Rust Kernel** (`openetrm-calc-core`, `cdylib` P/Invoke or Arrow Flight stateless worker) | **Preserved Phase 2 option** | Zero GC pauses at any RAM size; memory-safe; native `rayon`, `core-math`, `faer`/OpenBLAS, zero-copy Arrow; clean GPU (`wgpu`/CUDA) path | Second toolchain & ABI versioning; must keep heavy crates (like `polars`) outside the pricing DLL | Drop in behind the same P48D boundary if multi-GB zero-GC tail latency, cross-arch CORE-MATH bit-reproducibility or distributed Arrow workers become binding |
| **C++20 Kernel** (Clang/OpenMP/BLAS-LAPACK/CUDA/Enzyme) | Not selected | Highest ceiling with optimized BLAS/LAPACK, CUDA and Enzyme LLVM AAD | Manual memory-safety burden and heavier cross-platform dependency management | Revisit only if custom CUDA kernels or Enzyme AAD become primary requirements |

*(Java/JVM is explicitly rejected: no memory-layout advantage over `.NET 10` value types today and high migration cost.)*

---

## 6. Staged Delivery Plan and Acceptance Gates

1. **Phase 0 (PR branch `perf/phase0-quick-wins`, pending review and merge):** Fixed localized algorithmic/allocation regressions in the existing C# engine (`BookValuation` `Books`-mode scan, `MarketSnapshot.HasCoherentSelections` caching, `ExactMoney.Subtract`/`SignedRatio` fast paths, `ExactRepricing.Measure`, `CurveModel.QuoteFactors`/`WithShifts` and `ConnectedCurveExport.VariableSources()` indexing, `FixedSide`/`FloatingSide.GenerateSchedule` caching, `SidePaymentCash` $O(R^2)$ reset loop, `PortfolioRiskPreview.PresentSensitivity` $O(F^2)$ indexing). See [`docs/risk-benchmark.md`](risk-benchmark.md) for verified host, workload, counter and memory tables.
2. **Phase 1 (P48C inverted CSR → P48B storage → P48A numerical modes & FTR sides):**
   - **Slice 1A — P48C Inverted CSR Risk Dispatch (implemented on PR branch `perf/phase0-quick-wins`, pending review and merge; not deployed or qualified):** Exposed sparse affected graph nodes from `GraphSession`, compiled 2-level inverted CSR `curveNode → scopes → bookHoldings` (`PortfolioRiskIndex`, `PVSparseBooks`, sparse-indexed `Holdings` `PV`), sparse `CurveModel.Materialize`, and incremental `RequireChildInputs` in `.NET 10`, preserving 100% generic black-box repricing and exact rational outputs. See [`docs/risk-benchmark.md`](risk-benchmark.md) and [`docs/verification.md`](verification.md) for verified checks and measurements.
   - **Slice 1A-ext — Curves, Graph Overlays & Parallel Bump Dispatch (implemented on PR branch `perf/curves-graph-opt`, pending review and merge; not deployed or qualified):** Replaced anonymous-object/JSON-tree SHA-256 hashing (`ConnectedCurvePlan.ManifestId`, `ConnectedScenario.Id`, `ConnectedIdentity`) with byte-identical streaming `Utf8JsonWriter` + `IncrementalHash` (`StreamingSha256Json`); added compact inline sparse `GraphSession<T>` overlays (`<= 64` affected nodes with zero `MemoPage`/`Dictionary` allocation, mid-BFS promotion at 65, single-node `WithOffset`, and inline `stackalloc Frame[8]` DFS stack); cached immutable `TargetIndex` and `ConnectedInputEvidence` on `ConnectedCurvePlan` (`Volatile.Read` acquire fences) and eliminated redundant compile/prepare/evaluate allocations (`ExactUnitPrice.ToExactDecimal`/`RequireQuoteExact`, empty-`sourceSnapshots` fast path, `ConnectedMarket` cleanup); and added deterministic parallel multi-bump execution in `RiskEngine.CalculateExact` (`totalBumps >= 8 && Environment.ProcessorCount > 1`, non-interval portfolios) with per-worker `ScopeFilterScratch`, pre-allocated output slots, deterministic index-order work reduction, and lowest-index first-exception propagation. See [`docs/verification.md`](verification.md) for executed checks; uncontended Release benchmark runs remain pending integration.
   - **Slice 1B — P48B PostgreSQL Storage & Hydration:** Ship `curve_grid_slabs` + partitioned/BRIN `power_data.prices` & `interval_series_values`, statement-level triggers, and typed binary reads.
   - **Slice 1C — P48A Numerical Modes & FTR Sides:** Managed `Int128` exact fast path (`ExactDecimal`, `SignedRatio`, `IntegerRounding`, `ExactMoney`/`ExactUnitPrice`/`ExactQuantity`) and explicit opt-in `deterministic_binary64_v1` primitives + `RiskEngine.CalculateBinary64` are **implemented on branch `perf/p48a-int128-binary64`** (pending review and merge; not deployed or qualified). Persisted risk-job receipt wiring, first-class FTR Obligation / FTR Option `Side` definitions, and arm64 cross-arch CI verification remain planned.
3. **Phase 2 (P48D + Distributed Scale-Out):** Complete `.NET 10` SoA compute kernel behind P48D (or drop in Rust Arrow workers if Phase 1 GC/CORE-MATH gates trigger), low-rank factor Monte Carlo, distributed single-run factor/path sharding, and server-side paged/searchable UI tables for 20k+ curves.
4. **Phase 3 (Targeted Accelerators):** Reverse-mode AAD for heavy nonlinear books, optional GPU backend for 100k+ path MC / storage DP, and Polars/DuckDB edge pipelines if multi-year sub-hourly LMP backtesting requires it.

### Mandatory Verification Gates (Before Promoting Any P48 Slice to a D-Record)

- **Independent oracle checks:** Every FTR Obligation/Option PV, delta, gamma, cancellation, and VaR/ES output verified against an independent closed-form / exact-rational reference outside timing.
- **Determinism checks:** Identical outputs across 1, 2, 8 and 32 threads, permuted input orderings, and (for `deterministic_binary64_v1`) x86_64 vs. arm64.
- **Temporal & authority checks:** Backdated slab corrections never enter earlier knowledge cutoffs; D282 RLS enforces current permissions on historical slab reads; duplicate slab writes are idempotent no-ops (D238).
- **Published workload benchmark:** Report unique contracts, curve points, scenarios, evaluated work counters, resident memory and host specs (never trade count alone).
