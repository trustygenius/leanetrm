# Excel add-in design

Status: proposed for discussion, 2026-12-04. The required scope is Excel on
Windows, Mac and the web, with live new prices and corrections feeding market
prices, curves, portfolio PV and risk. No Excel client, new live selection policy
or automatic risk service is implemented by this proposal. Delivery is described
in the [implementation plan](excel-addin-plan.md).

## Requirements and proposed first release

The add-in is another presentation client of the authorized business operations.
Instrument and Side PV, market selection, schedules, units, aggregation and risk
remain in the managed backend. The same exact inputs and policies must produce
the same financial results in Excel and the web application.

The confirmed requirements are the three Excel platforms, new market
observations as well as corrections, and prices, curves, portfolio PV and risk.
The following first-release boundaries are proposals for discussion:

| Capability | Proposed first release |
| --- | --- |
| Market data | Individual prices and bounded curve ranges from admitted native publications, with sources, units and observation times |
| Portfolio | Authorized positions, PV and backend totals by currency and valuation measure |
| Live risk | Explicitly selected factor/tenor delta, diagonal gamma and scenario P&L, with bounded automatic recalculation |
| Larger risk | Explicit submission of existing retained jobs; progress and completed results returned to Excel |
| Context | Explicit live, paused and pinned historical selections, with exact financial coordinates and freshness |
| Interaction | Task pane for discovery and selection; worksheet functions and report ranges for results |
| Business writes | Read-only financial access; no booking, amendment, mark publication, payment or settlement command |

Read-only business access still requires Excel document permission to insert
formulas and results. Custom functions require `ReadWriteDocument` in the add-in
only manifest or `Document.ReadWrite.User` in the unified manifest. This permission
does not grant backend business authority. See [custom functions](https://learn.microsoft.com/en-us/office/dev/add-ins/excel/custom-functions-overview).

Provider onboarding, entitled external feed acquisition, automatic dated-contract
rollover, financial writeback and additional pricing models are separate scope.
Streaming a native observation neither establishes a provider connection nor
grants redistribution rights. Existing product limitations remain applicable.

## Existing foundation and integration gaps

| Existing component | Reuse | Work required |
| --- | --- | --- |
| [Live contexts](live-calculation.md) and `LiveContexts` | Committed publication notifications, certified context construction, current authority and reconnect reconciliation | New observations, advancing clocks and explicit holdings/lifecycle selection |
| [Asynchronous reads](async-reads.md) | Typed business operations, captured inputs, response bounds and authorization before publication | Add-in admission and operation ownership independent of later live generations |
| [Blotter](blotter-workbench.md) | Position reads, native PV and complete-result validation | Bounded workbook projections and report installation |
| [Risk engine](risk-engine.md) | Shared market shocks, native repricing and retained jobs | Automatic scheduling of a selected bounded risk specification |
| [Runtime contexts](ephemeral-context-cutover.md) | Operation-owned coordinates and consumer-owned retained inputs | Workbook serialization and reacquisition without a saved context store |
| Hosted sign-in and `EventStreamAdmission` | Native identity, scopes, expiry and revocation fences | Dedicated embedded-client authentication and transport admission |

The implemented `selected_facts_latest_committed_corrections_v1` policy follows
corrections to selected observations. It fixes observation cutoff, valuation
date/time, sources and contracts. It must retain that meaning. The new live policy
is a separate versioned contract, with its name and financial choices agreed
before implementation.

Existing asynchronous channels are tied to the page's exact context and live
selection. The live session also retains only four recent frames. Reusing those
lifetimes unchanged would let new ticks invalidate or evict a slow calculation.
The proposal therefore reuses the business read definitions and authority checks,
but introduces bounded operation ownership for the Excel consumer. It does not
relax the existing browser channel's ownership contract.

## Excel client architecture

Use Office.js, a task pane, ribbon commands and streaming custom functions in a
shared runtime. The runtime owns sign-in state, workbook selection, subscription
deduplication, response validation and presentation. It contains no financial
selection or calculation rules. Microsoft documents [shared runtimes](https://learn.microsoft.com/en-us/office/dev/add-ins/excel/configure-your-add-in-to-use-a-shared-runtime),
[streaming functions](https://learn.microsoft.com/en-us/office/dev/add-ins/excel/custom-functions-web-reqs)
and [streaming arrays](https://learn.microsoft.com/en-us/office/dev/add-ins/excel/custom-functions-dynamic-arrays).

```mermaid
flowchart LR
    Publications[Committed native publications] --> Admission[Authorized live selection]
    Clock[Selected clock and freshness triggers] --> Admission
    Admission --> Operations[Existing managed pricing and risk]
    Operations --> Delivery[Bounded result delivery]
    Delivery --> Runtime[Excel shared runtime]
    Runtime --> Cells[Functions and report ranges]
    Runtime --> Pane[Task pane]
```

Keep the client in a proposed `excel/` package with its own manifest and build.
Extract only proven, host-independent presentation and transport code from the
web client. Reuse the shared filterable table contracts for task-pane catalogs
and record discovery, with paging for large sets and row details. Worksheet
reports use native Excel ranges or tables. Server operations supply totals;
the add-in does not reconstruct official totals from displayed pages.

Start with the add-in only XML manifest as a packaging candidate and qualify
minimum Office builds through requirement sets. Supported Windows, Mac and web
builds must pass actual-host tests; support for a task pane alone is insufficient.
Manifest choice is revisitable after the platform proof. See [custom-function
requirements](https://learn.microsoft.com/en-us/javascript/api/requirement-sets/excel/custom-functions-requirement-sets)
and [shared-runtime requirements](https://learn.microsoft.com/en-us/javascript/api/requirement-sets/common/shared-runtime-requirement-sets).

### Workbook interface

Illustrative function names, not an API commitment:

```excel
=ETRM.PRICE(PriceReference, Context)
=ETRM.CURVE(CurveReference, Context)
=ETRM.PORTFOLIO(PortfolioReference, Context)
=ETRM.RISK(PortfolioReference, RiskSpecification, Context)
```

The task pane inserts typed references and a versioned selection descriptor.
Custom functions publish through `setResult`; they do not write other cells or
create retained jobs during recalculation. Task-pane/ribbon commands insert and
format outputs and explicitly submit retained work. See the [custom-function
Excel API restrictions](https://learn.microsoft.com/en-us/office/dev/add-ins/excel/call-excel-apis-from-custom-function).

Names are display labels; backend requests use exact identities and explicit
policies. `Context` denotes selection coordinates, not a persistent generic
context record, bearer credential or database lookup handle. Persist non-secret
selection intent and supported exact historical coordinates in the workbook.
On reopen, authenticate again and resolve them through ordinary admission. Never
substitute the current environment when a saved selection is unavailable.

Propose one active live selection per workbook for the first release. Multiple
pinned historical report blocks can coexist. Independent workbook instances own
independent transient session/view identities; duplicating a workbook cannot
duplicate a live session credential. Additional independent live selections in
one workbook require a separately bounded consumer.

Each report includes units/currencies, observation time or range, valuation time,
certified knowledge cutoff, generation, calculation completion time and status.
The task pane explains source coverage and refusals. Large position lists use
explicit server paging or a bounded report range; no result silently truncates
and presents its subtotal as a complete portfolio total.

## Live market and financial context

Live means following newly eligible observations and their committed corrections
under a selected policy. It does not mean using the most recently inserted row.
The policy must state every coordinate below; incomplete selections refuse.

| Coordinate | Required contract |
| --- | --- |
| Series and source | Exact series, contract, role and source relationships; explicit precedence if more than one source is supported |
| Observation selection | Eligible observation time at or before the selected market cutoff, then the correction revision visible at the certified knowledge cutoff |
| Freshness | Explicit allowed age, missing/stale-input treatment and any supported cross-source timing bounds |
| Financial time | Business/effective time, valuation instant, market cutoff, clock/time-zone convention and lifecycle-boundary behavior |
| Holdings | Explicitly pinned holdings or following eligible trade revisions; exact scope and current authority in either case |
| Definitions | Exact references, curve recipe versions and units, or a separately supported effective-version selection policy |
| Calculation | Valuation measure, model versions, numerical policy, risk factors/shocks and scenario policy |

For discussion, the first live profile should keep dated contracts and curve
definitions fixed, advance the valuation and market clocks within one explicitly
selected business day, and pause at its boundary. Holdings could follow eligible
trade/lifecycle facts under the same certified cutoff. This is a proposed profile,
not a selected default. Moving valuation time can cross expiry, fixing, delivery
or payment boundaries within the day; those transitions need their native policy
and supported consumer or must refuse. A due date is not a payment fact. A pinned
holdings mode must likewise prove compatible lifecycle semantics rather than
freeze a position while silently changing its economic state.

The [temporal contract](context.md) prevents ordinary market observations later
than valuation time. A new observation cannot be admitted merely by increasing
the market cutoff while leaving valuation time behind. Genuine counterfactual
source/clock combinations remain governed by [valuation layers](valuation-context-layers.md).

### Observation and revision examples

All values below are synthetic prices in the same explicitly selected unit.

| Event | Expected selection |
| --- | --- |
| Observation at 10:00 is 50; eligible observation at 10:01 is 51 | Select 51 when both are visible and the market cutoff permits 10:01 |
| A correction arriving later changes the 10:00 price to 49 | Keep the 10:01 observation selected; correct the 10:00 historical view only at a cutoff that includes its correction |
| A correction to the selected 10:01 price changes it to 52 | Select 52 in the next admitted live generation; earlier pinned results retain 51 |
| An identical fact is retried | D238 returns the original outcome; no additional revision or business update |
| A distinct selected source revision has the same numeric value | Carry the new evidence and invalidate its consumers as required by native contracts |
| A future-dated observation exceeds the selected valuation/market cutoff | Exclude it; do not advance time implicitly to make it eligible |
| The newest eligible input is withdrawn or fails the selected freshness rule | Follow the explicitly selected refusal/coverage contract; do not fall back to an older quote or another provider implicitly |

Late arrival, source ties and corrections retain native business keys and revision
relationships. A complete frame may contain different observation times; one
knowledge cutoff does not assert simultaneous source sampling. Surface the age
and coverage of its inputs and enforce the selected admissibility rules.

Clock and freshness triggers must work without a publication notification. A
quiet feed can become stale, and time-sensitive PV can change without a quote
change. A bounded server timer reconsiders the selected policy; it does not
invent observations or lifecycle facts. Current authority is also rechecked on
its own bounded schedule.

## Calculation ownership and bounded updates

Distinguish the workbook's authenticated identity, subscription/selection epoch,
market generation, operation request ID and Excel invocation ID. A selection
change replaces its epoch. New market generations do not replace the epoch or
alter a running operation's inputs.

Each admitted calculation owns exact input coordinates/evidence until it
completes, times out or is cancelled. Transaction-scoped bindings are released
before commit; operation ownership is not an open database transaction or a new
saved context table. Existing retained jobs keep their own manifests. Recheck
current authority and captured source evidence before every result publication.

For each bounded calculation group, keep one operation running and only the
newest pending generation. An update does not repeatedly cancel a useful running
calculation. A completed older generation may be shown as Updating while newer
work waits; never label it current. Displayed generations advance monotonically
within their selection epoch. Reject results from a replaced selection,
sign-in, account or workbook instance. Define maximum input age and deadlines so
this rule cannot display arbitrarily old work as usable.

Deduplicate identical requests within the same authorized scope and context.
Keep admission, queue, bytes, instruments, factors, scenarios, connections and
per-user budgets explicit and server-enforced. Multiple workbooks must not bypass
an account's aggregate limits. Cancellation remains cooperative and retains its
capacity slot until execution stops or non-admission is confirmed. Ephemeral
read/subscription IDs deduplicate within an advertised bounded lifetime;
conflicting reuse refuses. After expiry or process restart, return an explicit
unknown/expired outcome and require fresh read admission with a new identity.
Do not claim recovery of a lost ephemeral result or add a generic durable result
store. Native durable job/command retries retain their persisted first outcomes.

Use a bounded subscription manager rather than a network connection per cell.
Prefer an authenticated fetch-based SSE adapter plus typed HTTP submissions if
the platform proof succeeds. A small fixed set of context and result streams is
acceptable; do not require consolidation of existing protocols. `EventSource`
cannot attach an arbitrary authorization header. WebSocket transport is an
alternative only if a demonstrated requirement justifies it. Neither transport
provides financial admission or durable business delivery by itself.

Notifications are wakeups; authorized committed state is authoritative. Reconnect
reconciles a complete current selection, detects gaps and starts a new connection
epoch without letting late responses win. Do not promise every intermediate
tick to Excel. Preserve every accepted business revision in native history while
coalescing display work. Retained job retries preserve the original request and
inputs; reconnect must not create duplicate jobs.

## Portfolio and risk behavior

PV invokes existing Instrument/Side contracts and applies external trade quantity
once. Reuse follows the existing exact identity, dependency and lifecycle fences;
equal prices alone do not authorize cached PV reuse. A changed clock, fixing,
trade binding, discount input or payment state can require new work.

Live risk selects a bounded factor/tenor and scenario specification explicitly.
Base/up/down use one captured generation and the existing generic market-shock
path. All-in marks do not acquire inferred upstream exposure. Selected bump
sizes, model conventions and failure behavior remain identical to ordinary risk.
Missing factors or refused holdings cannot silently reduce portfolio scope.

Automatic recalculation is proposed for bounded delta/gamma and scenario P&L.
Historical, Monte Carlo and other larger workloads use explicit retained jobs
initially. Their progress and result delivery can be live, but their inputs stay
pinned. Live scheduling must not change a retained run or save a durable job on
every worksheet recalculation. Users explicitly request retained work.

Price, PV and risk need not complete at the same cadence. Each output identifies
its own context and age. A report block that combines them waits for matched
inputs and complete results. Backend totals are available only for the backend's
complete declared scope. Progress messages and partial transport chunks are not
financial results.

## Workbook consistency and numerical presentation

A streaming report function returns one complete two-dimensional result including
its metadata, or a task-pane report writer installs a validated bounded result.
Do not claim whole-workbook transactional updates: independent functions and
dependent Excel formulas can recalculate at different times. Keep context and
status inside each financial report block rather than relying only on a separate
status formula that might belong to another generation.

Bound workbook output separately from HTTP results. Excel on the web has a 5 MB
RichAPI request/response limit; a permitted backend response may still be too
large for one worksheet write. Use bounded complete streaming spills for live
numeric reports. A task-pane writer may publish across multiple writes only
through a qualified staging/gating mechanism that prevents ordinary dependent
formulas from consuming a mixture of generations. An Updating label alone does
not provide that guarantee. Without such a mechanism, refuse an oversized live
block or expose explicit context-labelled pages, never incomplete portfolio
totals. Do not claim atomic multi-write installation. See [Office resource limits](https://learn.microsoft.com/en-us/office/dev/add-ins/concepts/resource-limits-and-performance-optimization).

Handle blocked spills, changing range sizes, user edits, protected sheets,
formula deletion and manual calculation mode explicitly. A spill collision never
authorizes clearing neighboring cells. Preserve user-authored formulas outside
the add-in's owned output. Show partial/failed presentation as unavailable or
Updating until completion is validated.

Numeric worksheet values are an explicitly approximate presentation of canonical
backend decimal strings. Preserve exact text and units in a companion output or
the report, with a chosen conversion/rounding policy. Excel has [15-digit number
precision](https://support.microsoft.com/en-us/excel/excel-specifications-and-limits).
Do not silently lose identifiers, decimal precision or UTC/offset information.
Official financial totals continue to come from the backend. Format untrusted
labels as text so they cannot become workbook formulas.

Proposed states are Connecting, Live, Updating, Paused, Stale and Unavailable.
Retained last-success values must visibly carry their age. Numeric functions
need an explicit staleness contract, including when they return `#N/A` instead
of a usable number; this is a discussion decision, not a default to cached data.
Permission denial clears the affected active output and prevents new disclosure.
Previously exported or copied workbook data cannot be retracted.

Reference-count subscriptions by invocation identity. `onCanceled` may arrive
after a replacement invocation has started; it must not unsubscribe the new
owner. Closing the task pane alone need not stop shared-runtime functions.
Workbook closure, host suspension, sleep and lost connectivity must release or
expire leases. When the runtime starts on reopen, it starts unauthenticated and
marks its outputs unvalidated until reauthorization and reconciliation complete.
If the add-in is disabled, blocked or not loaded, it cannot alter saved cells.
Persist worksheet metadata as Last validated at with immutable observation and
completion timestamps; never store an unqualified claim that a saved value is
currently Live. Only an active authenticated runtime can establish current Live
status. Opening without the add-in remains a view of last-saved evidence.

## Authentication and workbook sharing

Provide a dedicated add-in shell and admission boundary. The existing hosted
application uses Strict cookies and `frame-ancestors 'none'`; its event streams
require same-origin page admission. Keep those browser protections intact.
Scope embedding, script/connect policies and permitted origins to the add-in
assets and operations rather than weakening the whole application.

The proposed authentication candidate is a same-origin Office dialog sign-in
followed by a short-lived, revocable add-in credential exchanged into runtime
memory. Bind any handoff to the initiating client and use a one-time code, exact
origin validation and replay protection. Backend identity and scopes come from
validated credentials, never workbook fields. Specify renewal, expiry, logout,
revocation and concurrent-account behavior before implementing the flow.
Microsoft identity federation is a separate choice; Office sign-in alone does
not grant an application account or book access.

A dialog solves the sign-in window boundary, not third-party cookie restrictions
on subsequent API calls. Prove the chosen credential and streaming flow with
third-party cookies blocked on all three hosts. Never place credentials in
formulas, workbook settings, query strings or exported reports. See [dialog
authentication](https://learn.microsoft.com/en-us/office/dev/add-ins/develop/auth-with-office-dialog-api)
and [third-party cookie restrictions](https://learn.microsoft.com/en-us/office/dev/add-ins/develop/itp-and-third-party-cookies).

Treat writing values into a workbook as data export. Coauthoring shares function
results; per-user backend authorization does not make individual cells private.
Each refreshing user needs current native authority, while workbook recipients
can retain previously exported values. An explicit policy must decide whether
live coauthoring is supported and, if so, who owns refresh of each shared block.
Propose one authorized refresh owner per block, or refuse live coauthoring until
that ownership can be qualified. Do not allow different users to race results
from different holdings scopes into the same report. Workbook copies need
revalidation of selection and sharing policy, not transferred backend authority.

## Discussion decisions

| Decision | Proposal or unresolved choice | Required before |
| --- | --- | --- |
| Initial client baseline | Qualify supported Windows/Mac/web builds with custom functions and shared runtime; choose manifest after host proof | Distributing a pilot |
| Business write boundary | First release reads business data and calculations; retained job submission is an explicit action | Client contract |
| New live selection policy | Named sources, observation eligibility, freshness, correction visibility and withdrawal rules | Live backend implementation |
| Clock and lifecycle | Same selected business day with advancing clock and explicit boundary pause is a candidate; define intraday transitions | Live PV/risk implementation |
| Holdings | Following eligible trade/lifecycle revisions or explicit pinned scope; no implicit hybrid | Portfolio live implementation |
| Live risk scope | Named measures, factor sets, shock sizes and server workload budgets | Automatic risk implementation |
| Stale worksheet numbers | Error versus visibly retained last-success value, and maximum age; separately state export behavior | Formula contract |
| Authentication | Dialog handoff and revocable runtime credential candidate; validate renewal and transport | Add-in admission |
| Coauthoring | One refresh owner per report or explicit refusal of live coauthoring | Shared-workbook support |
| Performance | Candidate one-second market-display target after native commit; PV/risk budgets require workload qualification | Service-level claims |

These choices do not amend existing financial decisions by implication. Record
selected contracts in `docs/decisions.md` when agreed, with corresponding tests
and owning-guide updates as implementation lands.
