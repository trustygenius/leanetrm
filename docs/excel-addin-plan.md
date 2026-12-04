# Excel add-in implementation plan

Status: proposed for discussion, 2026-12-04. This plan implements the proposed
[Excel add-in design](excel-addin-design.md). Windows, Mac, Excel on the web,
new prices and corrections, curves, portfolio PV and risk are required scope.
The phases below are not implemented or qualified by this documentation.

## Delivery approach

Build one vertical slice at a time through existing native business operations.
Start each new behavior or bug fix with an independently derived failing check,
then implement and refactor with the checks green. Office mocks supplement
actual-host qualification; they cannot prove embedded sign-in, workbook
lifecycle, streaming or coauthoring behavior.

| Phase | Deliverable | Depends on | Completion gate |
| --- | --- | --- | --- |
| 0 | Selected first-release contracts and executable host proof | Discussion decisions | All three hosts can authenticate and receive a synthetic stream under the intended security boundary |
| 1 | Backend new-observation selection and operation ownership | Phase 0 financial choices | Correct temporal selection, bounded lifetime and authority under bursts and reconnects |
| 2 | Market-data workbook slice | Phase 0 host proof and Phase 1 | Authorized price/curve functions with context, exact evidence and visible freshness |
| 3 | Portfolio PV and bounded live risk | Phases 1 and 2, selected risk/holdings policies | Excel/web parity, coherent complete reports and stable work under sustained updates |
| 4 | Retained jobs, sharing and release qualification | Phase 3 | Actual-host recovery, workload evidence, reviewed packaging and operational documentation |

Market functions are an intermediate milestone. They do not complete the
requested portfolio PV/risk scope. A corrections-only proof is useful for early
transport testing but does not satisfy the new-price requirement.

## Phase 0 Resolve contracts and prove the host boundary

Resolve the design's discussion table into named versioned contracts. Confirm
the financial read-only boundary, live risk measures, source/clock/holdings
policies, stale numeric behavior and workbook-sharing mode. Keep unresolved
financial choices non-executable; do not fill them with runtime defaults.

Create a minimal `excel/` package with a task pane, one streaming custom function,
shared runtime, manifest and synthetic local test server. Select the minimum
supported Office builds using feature requirements. Compare manifest packaging
only against the required hosts and deployment route; no marketplace submission
is part of the implementation proof.

Prove dedicated add-in hosting and sign-in without weakening existing browser
cookies, CSP or stream admission. Specify credential issuance, handoff binding,
expiry, renewal and revocation, then test blocked third-party cookies and real
dialog behavior. Compare authenticated fetch streaming with a bounded alternative
only if the host evidence requires it.

Acceptance:

- Windows, Mac and web return a synthetic streamed value, an array, a structured
  refusal and a freshness transition using the chosen runtime and transport.
- Sign-in cancellation, expired credentials, logout, revoked authority and
  invalid handoff origins/replays fail without disclosing business results.
- Closing/reopening the pane, opening two workbooks and deleting/replacing a
  streaming formula preserve correct invocation ownership and bounded resources.
- A selected coauthor policy either works with two authorized accounts or
  visibly refuses live coauthoring. No credential is stored in the document.

Produce a support matrix with exact tested client builds and host environments.
Record the selected contracts in the decision record. This gate selects a
specific integration design; a mock counter by itself does not pass it.

## Phase 1 Admit live prices and own calculation inputs

Extend the backend with a separate live policy for new observations and
corrections. Preserve the corrections-only policy unchanged. Reuse native
publication history, observation corrections, certified cutoffs, input selection
and current-authority checks. Do not introduce a parallel feed store, arbitrary
SQL reader, persisted generic context or Excel-specific pricing path.

Implement observation eligibility and explicit source precedence, clock and
freshness triggers, holdings/lifecycle treatment and exact definition selection.
A clock-driven refresh must work on a quiet feed. Business-date changes, expiry,
fixing and other lifecycle boundaries follow the selected supported policy or
produce the specified refusal/pause.

Separate stable subscription identity from market generations and operation
request IDs. An admitted calculation owns its input coordinates/evidence until
its bounded lifetime ends, without keeping a transaction open. Four subsequent
market generations must not evict it. Reuse typed read execution and publication
checks; add new consumer admission rather than altering browser owner semantics.

Acceptance:

- Independently specified observation cases in the design pass, including
  delayed arrival, corrections to older/current observations, equal-value new
  evidence, duplicate no-ops, future observations, withdrawals and source ties.
- Earlier knowledge views and retained jobs never acquire later corrections.
  Ordinary contexts reject observations beyond valuation time.
- A quiet feed crosses freshness/clock deadlines correctly. DST repetition,
  intraday expiry and business-day boundaries have explicit expected results.
- An operation spans more than four incoming generations and still completes
  with its admitted inputs; its output is marked behind the latest generation.
- Replaced selections, revoked/regranted permissions and changed account scope
  prevent stale owners from publishing. Hidden-book activity does not leak via
  unauthorized notification identifiers or observable result heads.
- Bursts keep one running and one newest pending calculation per admitted group,
  with account-wide bounds, deadlines and cancellation fences intact.
- Reconnect and server restart reconcile committed state. Ephemeral IDs
  deduplicate within their advertised lifetime; expired/lost process state gives
  an explicit unknown/expired outcome and requires a newly admitted read.
  Conflicting reuse refuses. Native durable job/command retries preserve their
  persisted first outcomes. Test expiry and restart separately from reconnect.

## Phase 2 Deliver prices and curves in workbooks

Add paged task-pane discovery through shared table contracts, exact selection
references, formula insertion and bounded curve/report ranges. Implement the
subscription manager, reference-counted invocation disposal, reconnect epochs,
response correlation and explicit states from the design.

Persist selection intent and supported historical coordinates, not transient
sessions or credentials. Reopening/copying a workbook reauthorizes and resolves
that intent. Reject unsupported versions or unavailable historical coordinates
with a clear refusal; do not bind silently to current data.

Acceptance:

- Repeated formulas use bounded shared work; changing one formula and receiving
  its delayed `onCanceled` cannot terminate a replacement or another subscriber.
- Scalar and array results retain units, observation/valuation/knowledge times,
  generation and freshness. Exact text survives values beyond Excel precision.
- Errors, missing prices and stale inputs never become zero. Numeric behavior
  follows the explicitly selected staleness contract even with the pane hidden.
- Blocked spills, protected ranges and user edits produce clear failures without
  overwriting neighboring work. Text resembling a formula remains text.
- Interrupt after each worksheet write with ordinary dependent formulas present.
  A multi-write mechanism must prevent consumption of mixed generations; a
  status-only implementation fails this gate. Otherwise use bounded complete
  spills and refuse or explicitly page oversized live reports.
- Automatic/manual calculation, save/reopen, host suspension, offline recovery
  and pane closure pass on all three supported hosts. Test opening a saved
  workbook without loading the add-in and with manual calculation: immutable
  Last validated at metadata must identify saved evidence, with no promise that
  inactive code can clear cells or update status. The active runtime marks its
  output unvalidated until reauthorization and reconciliation complete.
- Two workbook instances and copied documents remain isolated. Large requests
  are paged or explicitly refused rather than silently truncated.

## Phase 3 Deliver portfolio PV and selected live risk

Add authorized scope discovery and workbook projections of existing position,
PV and risk reads. The backend supplies totals by currency and valuation
measure. Preserve unsupported-product and missing-input refusals; no workbook
sum repairs an incomplete portfolio result.

Run selected base/up/down scenarios through the existing Instrument/Side PV
boundary. Admit automatic risk under explicit factor/scenario/work budgets and
the selected holdings policy. Distinguish ordinary ephemeral calculation from
an explicit request to retain a job. Keep original manifests stable while live
selection advances.

Acceptance:

- Independently derived synthetic PV and finite-difference expectations pass;
  web and Excel also agree for the same exact inputs. Transport parity alone is
  insufficient evidence of financial correctness.
- Cover a linear future/swap, a nonlinear supported option, an all-in mark with
  no inferred upstream exposure, repeated economic instruments, separate trade
  bindings and at least two currencies with no implicit conversion/netting.
- Clock changes, a trade amendment and a recorded lifecycle/payment correction
  invalidate the right work under the selected policy. Reuse preserves complete
  noncurve dependencies and current authority across books.
- A slow risk calculation under a continuous feed completes as an older coherent
  report and schedules the newest pending generation. It neither starves nor
  labels an older report Live. Capacity remains occupied until work actually ends.
- Base/up/down, report rows, totals and metadata belong to one admitted context.
  Reordered, duplicate, missing or truncated chunks cannot install partial totals.
- Selected scope changes and authorization loss invalidate the affected output.
  A denied position cannot disappear into a smaller successful portfolio.

## Phase 4 Qualify retained work and distribution

Expose explicit retained-job submission, progress, cancellation and exact result
retrieval using native idempotency and authority. Reuse the existing manifest and
chunk protocol for large retained reports; no new unlimited response path is
needed. Resume uncertain submissions by their original IDs and outcomes.

Complete the selected workbook-sharing behavior, upgrade/version compatibility,
HTTPS hosting, manifest validation, installation and removal instructions.
Prefer a controlled pilot distribution before broader release. Public publishing,
production deployment and external feed onboarding are separate authorized
operations, not side effects of this plan.

Acceptance:

- A disconnect after job admission cannot submit a second job. A later live
  update leaves the retained run unchanged. Chunks match its complete manifest.
- Revocation during queued/running work blocks new result disclosure. API
  restart, rolling release and unsupported protocol versions fail explicitly
  or recover through a documented compatible path.
- Coauthoring, document copying and opening under another account follow the
  agreed export/refresh policy. Already copied values are not claimed retractable.
- Workbook closure and expired clients release bounded server resources;
  cleanup requires neither a final browser callback nor indefinite polling.
- Actual-host checks and independent adversarial review resolve authorization,
  temporal, async, numerical and release-boundary findings before publication.

## Performance qualification

Treat one second from native market publication to Excel display as a candidate
market-data target for discussion, not an existing guarantee. Specify its
percentile, load and host conditions before adopting it. PV and risk get separate
budgets after the supported financial workload is measured; never infer them
from a price-stream benchmark.

Proposed starting workloads, subject to the selected operational limits:

| Workload | Synthetic contents | What it tests |
| --- | --- | --- |
| Market workbook | 1,000 formula cells referencing 200 distinct price points; two 24-point curves; steady and burst publications | Deduplication, array updates and commit-to-display latency |
| Portfolio workbook | 1,000 trade bindings, 100 distinct economic instruments, 20 selected factors and 41 base/up/down scenarios | Financial preparation, actual evaluated work, totals and live scheduling |
| Concurrency and recovery | 1, 5 and 20 workbook instances, including several under one account; slow readers, disconnects and restarts | Aggregate admission, fairness, bounded queues and recovery |

Run each admitted workload cold and warm, with both duplicate instruments and
distinct contracts, linear and nonlinear supported products, equal-value
revisions and clock-only changes. If a workload exceeds configured limits, record
the explicit admission refusal rather than bypassing limits for a benchmark.

Record host/Office build, OS, hardware, API/worker/database versions, network,
cells, unique subscriptions, curves, instruments, Side/binding counts, factor and
scenario counts, actual evaluated/reused work, update rate and payload sizes.
Measure capture/queue/compute/delivery/render time separately, p50/p95/p99 latency,
maximum displayed age, coalesced generations, CPU, peak memory and connections.
Distinguish upstream provider delay from latency after native publication.

## Proposed code and documentation ownership

| Location | Responsibility |
| --- | --- |
| `excel/` | Manifest, task pane, custom functions, workbook state and presentation tests |
| `src/OpenEtrm.Api/` | Add-in identity/admission, typed projections, live orchestration and publication fences |
| Existing market/trading/risk modules | Financial selection and calculation contracts; extend only for the selected consumer |
| `src/OpenEtrm.Shared/` | Proven host-independent shared behavior, only where an existing second consumer justifies it |
| Existing managed/native/browser test suites plus Excel host checks | Independent numerical cases, publication/authority integration and actual-host behavior |

Update this design/plan, `README.md`, `docs/plan.md`, `docs/architecture.md` and
selected decisions as phases land. Update the owning live/context, security,
async-read, risk, numerical and deployment guides with their actual changes.
Keep proposed, implemented, merged, deployed and qualified status distinct.
Verification records contain only executed checks; public documentation contains
contracts and results, not private review logs or conversation transcripts.

The first releasable vertical slice is a user signing in on each supported host,
selecting a synthetic curve and small portfolio, receiving new prices and
corrections with coherent PV/risk, pinning a result, and recovering from a dropped
connection. Its evidence establishes the basis for expanding workload and scope.
