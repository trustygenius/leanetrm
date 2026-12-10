# Shared scenario calculation benchmark

This original synthetic benchmark qualifies managed calculation, not database or
service throughput. Reproduce it with the pinned SDK:

```sh
dotnet run --project tests/OpenEtrm.MarketData.Checks -c Release -- --risk-benchmark /tmp/openetrm-risk-benchmark.json
```

Observation on 2026-10-19: .NET 10.0.13, macOS 26.6.2, Arm64, 14 logical
processors, Release, sequential single-threaded calculation on an unisolated local
host. One warm-up precedes five samples; each run has fresh valuation caches.
No cross-run price cache is measured. Values below include base evaluation.

All workloads have **50,000 holdings**. Factors are independently shocked with
explicit absolute up/down pairs; 433 scenarios means one base plus 216 pairs,
not 433 simultaneous-factor combinations.

| Workload | Unique unit instruments | Factors / scenarios | Median | Allocations | Unit valuations | Quantity applications |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Repeated, holding detail | 1 | 1 / 3 | 283.22 ms | 359.39 MiB | 3 | 150,000 |
| Shared fan-out, holding detail | 128 | 3 / 7 | 271.75 ms | 382.77 MiB | 388 | 151,564 |
| Distinct, holding detail | 5,000 | 1 / 3 | 618.26 ms | 452.04 MiB | 15,000 | 150,000 |
| 1-month basis, book totals | 9 | 9 / 19 | 0.97 ms | 1.65 MiB | 53 | 212 |
| 24-month basis, book totals | 216 | 216 / 433 | 150.85 ms | 242.98 MiB | 1,272 | 5,088 |
| Futures, book totals | 1 | 1 / 3 | 136.85 ms | 187.14 MiB | 3 | 12 |

Allocations are median current-thread total bytes allocated during a run, not
retained memory or peak resident memory. The generated private JSON records the
sample range, environment, work counters, preparation costs and reference timings.
Database reads, authorization, retained context resolution, serialization,
concurrent requests and browser work are excluded. Booking database bounds are
unchanged; this does not demonstrate a 50,000-booking hosted service.

The first three workloads have base-plus-basis DAGs with 3, 257 and 10,001 nodes,
and 2, 129 and 5,001 primitive inputs. They include portfolio preparation and
comparison of every holding/book against a separately prepared independent
full-repricing reference inside timing. Reference calculations use independent
synthetic snapshots, full curve builds and a direct formula per holding. The
repeated and shared-fan-out workloads use two books. Distinct means 5,000 unique
instruments, each held repeatedly; it does not mean 50,000 unique instruments.
Simple references can be as fast as the general path; fewer unit calls alone do
not establish a universal latency improvement.

The futures workload includes retained input/lifecycle validation, lot
normalization and book preparation. It uses one shared 40-unit fixed-total future
across four books; exactly three instrument valuations and twelve net quantity
applications cover base/up/down. Validation does not compute separate holding
P&L. An independent signed-lot/mark oracle validates results outside timing.

## Multilevel basis workload

Synthetic monthly OTC recipes use public market-location names; they are not a
claim that these exact inter-hub differentials are exchange-listed products or
that these observations are real prices. Every edge is an independent explicit
basis input in matching currency, quantity, delivery period and profile:

```text
Henry Hub
  + (Houston Ship Channel - Henry Hub)       -> Houston Ship Channel
  + (Waha - Houston Ship Channel)            -> Waha
  + (SoCal Border - Waha)                    -> SoCal Border
  + (SoCal Citygate - SoCal Border)          -> SoCal Citygate

ERCOT North RT peak
  + (Houston Hub RT peak - North RT peak)    -> Houston Hub RT peak
  + (Houston Zone RT peak - Houston Hub)     -> Houston Zone RT peak

Independent Waha all-in mark                -> its own factor only
```

There are nine held unit swaps, nine primitive quotes and fifteen dependency
nodes per maturity. All instruments are real fixed/floating `FinancialSwapInstrument`
instances with external physical quantities and explicit undiscounted payments;
pricing delegates to their side PV implementations. Gas uses MMBtu and power MWh.
A separate independent signed quote-incidence oracle checks every book PV,
up/down P&L, delta and zero gamma outside timing; smaller correctness checks also
verify every holding, upstream hedge cancellation and all-in independence.

The 24-month case holds 216 unique instruments **in all four books**, giving 864
book/instrument quantity groups. Its 50,000 quantities are aggregated once during
plan preparation. Of 50,000 holding references, 49,784 are additional references to
shared instruments. Of 93,528 possible unit/scenario valuations, 1,272 execute and
92,256 reuse unaffected base values. There are 5,088 net quantity applications,
1,704 curve-node evaluations and 154,176 curve-node reuses. These are computation
counts, not exposure allocations inferred from dependencies.

The 24-month plan preparation median is 28.90 ms,
with 45.74 MiB allocated. It is measured separately
from the 150.85 ms scenario run. The one-month case prepares 36
book/instrument groups in 32.59 ms. Position/model/schedule construction
is excluded; preparation here means compiling existing validated instrument and
holding objects into the book valuation projection. Adding phase medians is not
an end-to-end latency measurement.

The core report exposes actual unit calls, reused unit/scenario values, repeated
instrument references, unique Side calculations and quantity applications. Detailed
reports intentionally retain holding rows and their arithmetic; book-only mode
avoids that matrix. Exact quantities/cash remain unrounded until the selected
output boundary. Cancellation and independent adversarial review cover the common
valuation path.

## Unit-instrument and cross-instrument Side reuse workloads (D516, local)

Observation on 2026-12-02 on branch `d516/unit-instrument-reuse`: .NET 10.0.13
(SDK 10.0.402), Ubuntu 24.04.5 LTS, X64, 2 logical processors, Release,
sequential single-threaded calculation on an isolated container host. One
warm-up precedes five samples; each run starts with empty valuation caches.
All workloads hold **50,000 bindings** across 4 books.

| Workload | Unique unit instruments | Factors / scenarios | Median | Allocations | Unit valuations | Unique Side calls | Quantity applications |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| Multi-strike shared-floating swaps, book totals | 504 (24 shared `FloatingSide`s) | 24 / 49 | 1,439.58 ms | 849.60 MiB | 1,512 | 1,584 (vs 3,024 without Side sharing) | 6,048 |
| Repeated heat-rate call strips (20 exercise days), book totals | 4 | 2 / 5 | 288.76 ms | 122.45 MiB | 20 (vs 250,000 without instrument reuse) | 20 | 80 |

- **Multi-strike shared-floating swaps (`multi_strike_shared_floating_swaps`):**
  24 monthly Henry Hub `FloatingSide`s paired with 21 distinct fixed strikes per
  month (`2.00` to `3.00` in `0.05` steps) = 504 unique `FinancialSwapInstrument`s
  across 4 books (2,016 book/instrument groups). Plan preparation median is
  `186.16 ms` (`60.73 MiB`). Of 24,696 unit/scenario candidates, 1,512 execute
  and 23,184 reuse unaffected base values. Cross-instrument immutable `Side`
  sharing (D516) reduces total `Side` evaluations from **3,024** to **1,584**
  and cuts `FloatingSide` evaluations from **1,512** to **72** (a **21×**
  reduction). Validated outside timing against an independent closed-form Henry
  Hub minus strike book PV and delta oracle.
- **Repeated heat-rate call strips (`heat_rate_call_repeated_strips`):**
  4 unique 20-day daily Kirk spread-call strips (distinct heat rates and strikes,
  explicitly discounted at `0.99`) held across 50,000 signed trades in 4 books
  (16 book/instrument groups), shocked on power and fuel curves (2 factors, 5
  scenarios) under `exact_rational_portfolio_repricing_v1`. Plan preparation
  median is `201.94 ms` (`59.24 MiB`). Unit instrument reuse reduces Kirk strip
  valuations from **250,000** to **20** (49,996 repeated instrument references).
  Validated outside timing against an independent 20-day Kirk spread-call book
  oracle for base, power up/down and fuel up/down shocks.
- Same-host reference measurements for the earlier workloads on this 2-processor
  X64 container (`2026-12-02`, Release): repeated `2,241.85 ms` (`609.31 MiB`),
  shared fan-out `4,468.55 ms` (`1,191.06 MiB`), distinct `4,091.45 ms`
  (`1,048.25 MiB`), 1-month basis `470.81 ms` (`226.99 MiB`), 24-month basis
  `10,824.64 ms` (`6,062.57 MiB`), futures `747.91 ms` (`239.33 MiB`).

## Phase 0 and P48C Slice 1A managed optimizations (merged via PR #531; historical 2026-12-05 measurement)

Observation on 2026-12-05 on PR branch `perf/phase0-quick-wins` (subsequently
merged on `master` via PR #531; not deployed): .NET 10.0.15 (host SDK `10.0.115`
vs. pinned `10.0.402`), Ubuntu 24.04.5 LTS, X64, 2 logical processors, Release,
sequential single-threaded uncontended runs. Protocol, workload counts,
`optimizedWork` counters and independent oracle validations are identical to the
`2026-12-02` reference above.
P48C Slice 1A adds sparse affected-node capture in `GraphSession`, 2-level
inverted CSR `curveNode -> scopes -> bookHoldings` dispatch (`PortfolioRiskIndex`,
`PVSparseBooks`, sparse-indexed `Holdings` `PV`), incremental `RequireChildInputs`
and sparse `CurveModel.Materialize`, preserving 100% generic black-box repricing
and exact rational outputs.

| Workload | Baseline (`2026-12-02` ref) | After Phase 0 | After P48C Slice 1A | Speedup vs. ref | Allocations (Ref -> P48C) |
| --- | ---: | ---: | ---: | ---: | ---: |
| Repeated, holding detail (1 / 3) | 2,241.85 ms | 1,252.71 ms | 1,099.13 ms | 2.04× | 609.31 -> 318.05 MiB (1.92×) |
| Shared fan-out, holding detail (3 / 7) | 4,468.55 ms | 2,015.76 ms | 1,993.10 ms | 2.24× | 1,191.06 -> 556.22 MiB (2.14×) |
| Distinct, holding detail (1 / 3) | 4,091.45 ms | 2,852.39 ms | 2,561.05 ms | 1.60× | 1,048.25 -> 683.03 MiB (1.53×) |
| 1-month basis, book totals (9 / 19) | 470.81 ms | 20.80 ms | 20.20 ms | 23.31× | 226.99 -> 3.49 MiB (65.01×) |
| 24-month basis, book totals (216 / 433) | 10,824.64 ms | 1,049.73 ms | 284.17 ms | 38.09× | 6,062.57 -> 84.38 MiB (71.85×) |
| Futures, book totals (1 / 3) | 747.91 ms | 636.81 ms | 573.05 ms | 1.31× | 239.33 -> 198.89 MiB (1.20×) |
| Multi-strike shared-floating swaps (24 / 49) | 1,439.58 ms | 98.95 ms | 61.71 ms | 23.33× | 849.60 -> 22.45 MiB (37.84×) |
| Repeated heat-rate call strips (2 / 5) | 288.76 ms | 199.92 ms | 174.73 ms | 1.65× | 122.45 -> 62.23 MiB (1.97×) |

All eight workloads report identical `optimizedWork` counters (unit valuations,
reused values, unique Side calls, curve evaluations and quantity applications)
and pass their independent oracle validations. Plan preparation medians on the
same host after P48C Slice 1A: 1-month basis `158.8 ms` (`59.7 MiB`), 24-month
basis `160.6 ms` (`59.8 MiB`), multi-strike shared swaps `195.3 ms` (`60.9 MiB`),
heat-rate call strips `156.7 ms` (`59.4 MiB`).

### Local synthetic nodal FTR spread scaling measurement (external harness)

On the same 2-processor X64 Linux host (.NET 10.0.15, Release, sequential
single-threaded uncontended), an external local scratch harness exercises
`RiskEngine.CalculateExact` (`RiskDetail.Books`, exact rational policy) over
synthetic Hub + Nodal Basis → LMP DAGs with monthly Sink − Source
`FinancialSwapInstrument` FTR spreads held across 4 books (each bump runs an
explicit symmetric up/down pair = 2 scenarios plus 1 base scenario):

| Nodal grid & portfolio | Graph nodes / edges | Unique spreads / holdings | Real nodal bumps (scenarios) | Total risk run (incl. base) | Incremental per bump | Evaluated work (`unitCalls` / `sideCalls`) | Compile + Prepare (`ConnectedCurves` + `Prepare`) |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| 50 nodes × 12m (600 LMP pts) | 962 / 950 | 492 / 500 | 475 (951) | 1,192.1 ms | 1.88 ms / 0.31 MiB | 2,416 / 3,343 | 116.2 ms + 95.4 ms |
| 100 nodes × 12m (1,200 LMP pts) | 1,948 / 1,936 | 997 / 1,000 | 968 (1,937) | 1,251.2 ms | 1.06 ms / 0.31 MiB | 4,933 / 6,838 | 191.9 ms + 166.9 ms |
| 250 nodes × 12m (3,000 LMP pts) | 4,848 / 4,836 | 2,497 / 2,500 | 2,000 (4,001) | 2,433.4 ms | 0.96 ms / 0.31 MiB | 10,779 / 14,707 | 521.3 ms + 388.2 ms |

Incremental cost per nodal bump remains flat (~`0.96 ms` and `0.31 MiB` per
up/down bump pair, ~`4.1` unit valuations per bump pair on average) as unique
spread contracts scale 5× from 492 to 2,497, because P48C Slice 1A dispatches
only affected scopes rather than scanning the portfolio. Base PV (`301.1 ms` /
`223.5 ms` / `505.1 ms`), graph compilation and exact-rational arithmetic
dominate the remaining time; this local harness is not a checked-in CI benchmark
or a 20,000-curve production qualification.

## P48C Side-level CSR, qualified cancellation skipping and Low-Rank Factor Monte Carlo (merged on `master` via PR #537)

Observation on 2026-12-07 on PR branch `perf/p48c-side-csr-lowrank-mc` (merged on
`master` via PR #537; deployment qualification remains separate): `.NET 10.0.15` (host
SDK `10.0.115` via external scratch `global.json`; repository `global.json` stays
pinned at `10.0.402`), Ubuntu 24.04.5 LTS, X64 (`Intel Xeon @ 2.30 GHz`, AVX2+FMA),
2 logical processors, Release, uncontended runs after Tier-1 warm-up. Reproduce via:

```sh
dotnet run --project tests/OpenEtrm.MarketData.Checks -c Release -- --p48c-bench
```

| Workload | Grid / contracts / scenarios | Threads / SIMD kernel | Median (min–max, 3 samples) | Phase breakdown (last sample) | Allocations / RSS | Evaluated work & parity |
| --- | --- | --- | ---: | --- | ---: | --- |
| Low-Rank MC — Linear FTR obligations (`low_rank_factor_mc_binary64_v1`) | 480,000 curve pts (20k nodes × 24m), $K=32$, 48,000 spreads across 4 books, 10,000 paths | 2T / `avx2_fma_2x4_v1` | **98.71 ms** (92.58–119.21 ms) | pre `70.87 ms`, sim `14.47 ms`, red `7.23 ms` | 8.16 MiB / 189.5 MiB RSS | 86,875 active pts; `activeOptIdioNodes=0`; complete-pivoted $B \times B$ Cholesky idio; `VaR95=12761.15`, `ES95=16005.75` |
| Low-Rank MC — Mixed 50k FTR spreads (hub/zone options, `activeOptIdioNodes=0`) | 480,000 curve pts, $K=32$, 48,000 obligations + 1,500 Bachelier + 500 Kirk across 4 books, 10,000 paths | 2T / `avx2_fma_2x4_v1` | **642.01 ms** (619.84–689.87 ms) | pre `41.25 ms`, sim `564.05 ms`, red `14.51 ms` | 9.03 MiB / 189.5 MiB RSS | 20,000,000 live nonlinear option-path evals; `activeOptIdioNodes=0`; `1T == 2T` bit-identical (`VaR95=17730.30`, `ES95=22711.10`) |
| Low-Rank MC — Mixed 50k FTR spreads (hub/zone options, single-threaded reference) | Same 480,000 curve pts, $K=32$, 50,000 spreads, `activeOptIdioNodes=0`, 10,000 paths | 1T / `avx2_fma_2x4_v1` | **1,178.50 ms** (1,168.66–1,236.38 ms) | pre `44.33 ms`, sim `1,127.97 ms`, red `6.18 ms` | 9.03 MiB / 189.5 MiB RSS | 1.84× 2T speedup; bit-for-bit identical to 2T |
| Low-Rank MC — Mixed 50k FTR spreads (nodal-idiosyncratic options, `activeOptIdioNodes=1,000`) | 480,000 curve pts, $K=32$, 48,000 obligations + 1,500 Bachelier (375 nodal-idio) + 500 Kirk (125 nodal-idio) across 4 books, 10,000 paths | 2T / `avx2_fma_2x4_v1` | **1,283.20 ms** (1,277.99–1,479.06 ms) | pre `33.07 ms`, sim `1,236.84 ms`, red `8.06 ms` | 9.67 MiB / 189.5 MiB RSS | 20,000,000 live option-path evals + 10,000,000 shared counter-RNG nodal idio draws (`activeOptIdioNodes=1,000`); `1T == 2T` bit-identical (`VaR95=17299.88`, `ES95=22302.97`) |
| Side-level CSR + Qualified Intra-Hub Cancellation Skipping (`exact_rational_portfolio_repricing_v1`) | 100 nodes × 6m, 600 shared `FloatingSide`s, 600 intra-hub FTR spreads across 4 books, 6 per-month hub bumps (13 scenarios) | 1T (exact rational) | **378.66 ms** vs. 1,199.51 ms off (**3.17×** faster) | Exact rational `Books` mode | — | `unitCalls`: 1,800 → **600** (`1,200` skipped cancellations, `1,100` `IndexedSideHits`); bit-for-bit exact rational parity |

Setup of the synthetic 480k × $K=32$ factor model and 50,000 spread descriptors took
`294.63 ms` outside timed `LowRankFactorMonteCarlo.Run` execution. All option evaluations
use pure IEEE-754 bit-identical `DeterministicBinary64.BachelierOptionPrice8` /
`KirkSpreadCallPrice8` and `DeterministicCounterRng` (`philox4x32_10_polar_ieee754_v1`)
with zero platform `libm` calls and thread-local worker scratch reuse.

## P48D `.NET 10` SoA curve DAG & FTR compute kernel (merged on `master` via PR #536)

Observation on 2026-12-06 on PR branch `perf/p48d-soa-ftr-kernel` (merged on
`master` via PR #536; deployment qualification remains separate; see
[ftr-scale-architecture-design.md](ftr-scale-architecture-design.md)): `.NET
10.0.15` (host SDK `10.0.115` vs. pinned `10.0.402`), Ubuntu 24.04.5 LTS, X64, 2
logical processors, Release, uncontended run. Reproduce with:

```sh
dotnet run --project tests/OpenEtrm.MarketData.Checks -c Release -- --p48d-bench
```

- **Curve grid:** **20,000 nodal curves** (`100` DirectQuote Hubs → `400`
  AddSpread Zones → `19,500` AddSpread PNodes) × **24 monthly tenors** =
  **480,000 curve points** packed in `ftr_topology_v1` (`578,616 B`) and
  `ftr_slab_i64e6_v1` (`3,900,064 B`).
- **Portfolio:** **50,000 unique FTR spread legs** (**40,000 linear
  obligations** + **10,000 Bachelier normal spread calls**) across **10 books**,
  40% intra-hub / 60% cross-hub, mixed `+1` / `-1` sign convention, under
  explicit `deterministic_binary64_v1` (`canonical_pairwise_tree_v1`,
  `ieee754_pure_chebyshev_laplace_v1`, bump size `0.05`).
- **Warm-up and sampling:** Full warm-up of Base PV, 64-factor Black-Box Ladder
  and Full 480k-factor Accelerated Ladder precedes timed samples (`Base PV`:
  median of 5; `Full 480k-factor Accelerated Ladder` and `1,000-factor Black-Box
  Ladder`: median of 3). Oracle verification runs outside timing.

| Stage / Kernel Operation | Factors / Scenarios | 1T Median | 2T Median | Evaluated Work & Output Counters |
| --- | --- | ---: | ---: | --- |
| Topology `ftr_topology_v1` (`578,616 B`) | 20,000 nodes × 24m | 37.96 ms encode / 25.92 ms decode+SHA-256 | — | Kahn topo sort + SHA-256 verification |
| Slab `ftr_slab_i64e6_v1` (`3,900,064 B`) | 480,000 points | 24.99 ms encode / 16.17 ms decode+SHA-256 | — | 64 B header + 60 KiB mask + `i64e6` values |
| Compile & forward DAG eval (`CurveDagSoa` + `MarketSlabView` + `PortfolioSoa`) | 480,000 pts, 50,000 legs | 27.23 ms + 47.63 ms + 158.08 ms | — | Forward DAG eval + canonical `(BookId, LegId)` CSR |
| **Base PV** (`FtrSoaEngine.EvaluateBase`) | 1 base scenario | **9.96 ms** | **6.93 ms** | `UnitEvals = 50,000`, `SideEvals = 90,000` (target `< 50 ms`) |
| **Full 480k-factor Accelerated Ladder** (`CalculateFullLinearAcceleratedLadder`) | **480,000 factors** (linear $J^T w$ adjoint + exact black-box option CSR) | **180.31 ms** | **151.29 ms** | `NNZ = 146,701`, `CurveEvals = 1,037,653`, `UnitEvals = 149,756`, `SkippedCancellations = 5,061` (target `< 500 ms`) |
| **1,000-factor Generic Black-Box Ladder** (`100` Hubs + `200` Zones + `700` PNodes) | 1,000 factors / 2,001 scenarios | — | **8.83 ms** (`skip=true`) vs **11.86 ms** (`skip=false`) | `UnitEvals = 59,054` (`SkippedCancellations = 954`) vs `60,962`; bit-for-bit identical |

- **Independent verification outside timing:** `VerifyAcceleratorAgainstBlackBox`
  on 10 sampled Hub/Zone/PNode factors × 10 books (**100 `(factor, book)`
  pairs**) passed with `maxBaseDiff = 0.00E+000` (bit-identical),
  `maxRelDelta = 1.20E-010`, and `maxRelGamma = 2.57E-008`. The 1,000-factor
  `skip=true` and `skip=false` black-box ladders matched bit-for-bit across all
  entries.
- **Memory (across the entire 20k×24m benchmark process):** `heapDelta = 56.34
  MiB`, `totalAllocAcrossAllRuns = 291.49 MiB` (cumulative across all 10 Base PV
  runs, 6 full 480k-factor accelerated ladder runs and 6 1,000-factor black-box
  runs), `processWorkingSet = 190.80 MiB`.

These managed benchmarks do not measure database throughput, authorization,
retained-context resolution, serialization, rate/volatility shock grids,
futures variation margin, settlement PV, persisted low-rank Monte Carlo jobs or
production capacity.
