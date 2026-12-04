# Python package implementation plan

Status: proposed for discussion, 2026-12-04. Delivery plan for the
[Python package design](python-package-design.md). No phase below is completed or
qualified by this document. The package belongs in this repository; all three
workflows are in scope: service access, local instrument construction and offline
portfolio replay. The sequence and first product family remain reviewable.

## Delivery strategy

Deliver one complete vertical slice across all three workflows before broadening
product coverage. Proposed first release: exact typed service reads/calculation,
local construction and offline replay of a bounded pre-delivery monthly financial
gas-swap portfolio. The first release does not claim all-product replay, hosted
authentication without its gate, service writes or general Python pricing plugins.

Use TDD for each implementation step: first add a failing behavior check with
independently derived expectations, then make the smallest correct change and
refactor while checks remain green. Every phase updates its owning documentation
and current status. Use isolated synthetic resources and stock PostgreSQL for
service integration. Do not operate on existing applications or market datasets.

| Phase | Depends on | Concrete deliverable |
| --- | --- | --- |
| A: contract and scope | Review decisions | Named first product/operations, exact bundle and result contracts, auth/export decisions, acceptance fixtures |
| B: local engine and Python models | A | Local construction, prepared calculation and batched scenarios without service/database |
| C: service client | A; B for parity | Supported authentication, explicit contexts, paged reads, selected server calculation and retained results |
| D: export and replay | B and C | Authorized complete export, offline reproduction and immutable derived scenarios |
| E: package qualification | B, C and D | Supported installation matrix, compatibility checks, documentation and release evidence |
| F: extensions | Qualified first release | Explicitly selected product, lifecycle, command and scale increments |

Early prototypes may use a synthetic loopback service. That does not satisfy the
hosted client gate or qualify a public release. No duration or performance target
is committed before the contract and bridge prototypes establish the work.

## Phase A: agree the contracts and first consumer

1. Resolve design questions R1-R9 or record a bounded deferral that does not leave
   a claimed workflow ambiguous. Record adopted architectural choices in
   [decisions](decisions.md); retain alternatives and the evidence behind them.
2. Inventory exact existing operations and managed calculation entry points for
   the first consumer. Separate source selection/authorization from pure
   reconstruction and calculation. Trace calendars, units, discounting, fixings,
   bindings and lifecycle state through that complete path.
3. Specify closed versioned request/result and bundle schemas. Include exact
   value encoding, occurrence identity, temporal coordinates, integrity and
   provenance states, structured errors, limits and required capabilities.
   Specify the supported ordinary-history and scenario modes explicitly.
4. Select the programmatic identity flow, current-authority checks and proposed
   export permission/audit policy. Identify any backend changes and migration
   consumers. Avoid a new permission store or generic artifact database.
5. Author the independent examples below as synthetic fixtures and public
   contract expectations. Name supported input fields and explicit exclusions.
   Add refusal cases before implementing the corresponding adapters.

Gate: a reviewer can determine whether a request is supported, which inputs it
needs, what authority is required and what exact result or refusal is expected.
No schema relies on implicit latest data, inferred financial defaults or a
runtime-specific serialized object graph.

## Phase B: local construction and calculation

Implement the minimum managed admission/serialization boundary for the selected
swap terms, whole-term Sides, memberships, holdings, definitions and markets.
Reuse the existing schedule and PV contracts. Extract pure application code only
where necessary and cover existing consumers before moving it. The local host
must not import the web application or require a database connection.

Implement the proposed managed child-process bridge, or the explicitly adopted
alternative from R2, with a version/capability handshake. For the process bridge,
cover preparation, batch valuation/scenarios, handle release, shutdown, bounded
frames, safe errors and cancellation semantics. Keep prepared inputs immutable
and scope handles to one process. Treat payloads as data, never executable types.

Build a minimal installable Python package with typed models and explicit local
engine configuration. Local constructors and a file loader feed the same managed
admission. Preserve exact decimals/rationals, units, source identities and errors.
Python must not implement a parallel schedule, discount or risk calculation.
Do not require optional table/chart packages for core use.

Gate: an installed package constructs and values the selected synthetic portfolio
with no service, database or network. Independent PV/schedule/quantity cases pass.
Missing policies, incompatible references, floats in exact financial fields,
malformed payloads, unsupported contracts and engine mismatches refuse. Test host
death, truncated frames, stale handles, two independent local sessions and
explicit shutdown without leaked child processes. Check scenario siblings and
base inputs remain unchanged.

## Phase C: service access

Implement the selected programmatic authentication flow and bind it to native
principal/workspace authorization. Keep loopback preview support separate. Test
expiry, revocation and account/workspace isolation before broadening endpoints.
Do not treat existing browser-cookie support as proof of unattended access.

Expose a small supported service surface: resolve exact references/context, read
curve inputs and position pages, calculate the selected supported scope, and read
retained job/report results. Document actual route/schema versions and limits.
Preserve read-reference metadata and immutable context through every dependent
request. Keep discovery separate from authorization and semantic validation.

Add typed service errors, bounded deadlines, explicit pagination and per-operation
retry behavior. Job admission must preserve its request identity across uncertain
responses. A client wait timeout reports that work may still be running; explicit
cancellation reports the actual server state. Do not require the browser's SSE
page protocol for a basic client. Select async Python support only for a named
consumer with independently tested cancellation and concurrency.

Gate: Python and existing service consumers produce the same exact financial
projection under the same admitted inputs and policies. Disposable HTTP checks
cover denied reads, revocation before publication, expired credentials, origin
handling, redirect credential isolation, structured/non-JSON failures, historical
cutoffs and concurrent contexts. Prove coherent paging where promised and make
complete portfolio calculation independent of fetched page size. Check no
credential or full sensitive payload enters errors/logs.

## Phase D: complete export and offline portfolio replay

Implement a named native export operation for an explicit supported portfolio.
Capture the complete required instrument/reference/market/lifecycle closure under
one coherent selection. Authorize all disclosed sources and recheck at artifact
publication. Define export audit, retention and origin verification according to
R4 and R8. Add persistence only for the selected receipt/operation consumer and
reuse existing durable execution if the selected workload requires it.

Export immutable canonical bundle content with an exact manifest, scope,
engine/policy requirements and optional reference result. Preserve source-qualified
identities, repeated membership occurrences and paid/state evidence. Refuse an
unsupported selected member or incomplete closure as a whole; permit a smaller
portfolio only through explicit user selection. Transfer/load artifacts atomically.

Load the artifact through the same local admission used by Python construction.
Disable network access in replay tests and stop the disposable source service
after export. Reproduce the base and then create explicit scenario children.
Changing a term or input creates derived provenance and never changes the base
or preserves an unmodified-export claim.

Gate: service, direct managed execution, locally constructed inputs and exported
replay agree with independent oracles for the selected economics. Exporting twice
at the same resolved inputs yields the same semantic calculation content even
if delivery/audit metadata differs. Later corrections and close replacements do
not change an older bundle. Missing, partial, oversized, incompatible, corrupted
or origin-unverified artifacts have the documented refusal/provenance behavior.
Race scope/source changes and revocation against export publication. Check an
export cannot leak a dependency denied to its caller.

## Phase E: packaging and release qualification

Choose the Python versions, operating systems, architectures and runtime delivery
matrix before publishing support claims. Qualify the service-only install without
a local runtime, and the local install in each selected platform environment.
If bundling a self-contained managed host, pin and inventory its runtime and
dependencies and establish security-update ownership. Runtime delivery must be
explicit; first calculation must not silently download executables or packages.

Define independent package/API/bundle/engine versions, a compatibility matrix and
deprecation policy. Exercise golden bundles across every claimed supported
combination, reject incompatible versions and preserve old result interpretation.
Any conversion/migration is explicit and retains its original inputs/provenance.
Do not claim cross-version equivalence solely because files deserialize.

Ship three executable synthetic examples: a service read/calculation, a locally
constructed instrument and an exported portfolio replay with a scenario. Document
installation, credentials, exact values, context selection, supported products,
errors, limits, compatibility and local-result authority. Optional DataFrame
examples preserve exact values and label intentional approximations.

Measure startup, preparation, serialization, warm batch execution and peak memory
for a specified workload. Record unique contracts, Side schedules/rows, holdings,
curve nodes, factors/scenarios, evaluated/reused work and environment. A large
trade count alone is not a performance claim. Use measurements to choose tested
limits and revisit R2; do not add a cache or alternate engine speculatively.

Gate: clean wheel/source installation and examples pass on the selected matrix;
all three workflows are usable under the stated bounded contract. Complete
independent adversarial review of authorization/export, temporal behavior,
numerical parity, scenario reuse, process/job failure and packaging/release
boundaries. Resolve findings before publication. Inspect distribution contents,
licenses, staged changes and commit identity; omit credentials, local artifacts
and private review logs. Package publication and deployment remain explicit
authorized actions separate from implementing or documenting the design.

## Phase F: separately qualified extensions

| Extension | Required evidence before claiming support |
| --- | --- |
| Futures | Execution basis, native variation-margin state, paid cash and outstanding exposure; a forward-only formula is insufficient |
| Listed options | Exact model/calibration/numerical policy, expiry/exercise state, source capture and independently derived numerical cases |
| Started swaps and physical products | Applicable fixings, determinations, payments, delivery/coverage and remaining-value measures through existing concrete Side contracts |
| Broader scenarios and statistical risk | Exact admitted factors, calibration/history, numerical/randomness policy, full native repricing and independent distribution/error expectations |
| Booking, amendment and fact imports | Native approvals, request and fact idempotency, stale-review refusal, status recovery and current authority |
| Async Python, large exports and larger batches | Named workload, bounded memory/work, cancellation, reconnection/recovery and authority checks at final publication |
| Additional tabular/plotting libraries | Named analysis consumer, preserved exact values/metadata and explicit approximation boundaries |

Do not expose unsupported local instruments through a generic escape hatch.
Read-only service visibility and local calculation eligibility stay distinct.

## Independent acceptance examples

### Numerical baseline

Use invented USD/MMBtu prices and exact synthetic reference versions. The chosen
swap receives floating and pays fixed. Total external quantity is 2,000 MMBtu,
allocated equally to two explicitly dated monthly periods; each period therefore
has 1,000 MMBtu. Fix every calendar, observation, payment, projection, discount and
rounding convention in the fixture. Valuation is before delivery with no accrued
or paid cash. The factors below are explicit discount inputs to the supported
policy, not an implied rate/day-count convention.

| Period | Fixed | Floating projection | Discount factor | Signed cash | PV |
| --- | --- | --- | --- | --- | --- |
| First | 3.00 | 3.25 | 0.98 | 250 | 245 |
| Second | 3.00 | 3.50 | 0.96 | 500 | 480 |
| Total | | | | 750 | 725 |

Independently expected results:

- Shift only the first primitive projected price by +0.10: PV 823; by -0.10:
  PV 627. Symmetric delta is 980 in the explicitly retained derivative units;
  gamma is zero.
- Shift both projected prices by +0.10: PV 919; by -0.10: PV 531. Shared scenarios
  must produce these amounts without per-trade market edits.
- Add a second holding of the same instrument with external quantity -800 MMBtu:
  its PV is -290 and combined PV is 435. Preserve two position identities while
  reusing eligible unit calculations; do not apply quantity twice.
- Add a distinct one-period fixture whose projected price is the exact uniform
  mean of 3, 3 and 4, fixed price 3, quantity 3 and discount factor 1. PV is
  exactly 1, even though the intermediate price is 10/3. No decimal truncation
  may enter the exact calculation or exported replay.

These examples must be materialized through valid native contracts. They do not
authorize an artificial test-only pricing implementation. Include nonzero discount
effects, signs, allocation and exact rational checks as independent expectations;
matching the server output alone is not the oracle.

### Temporal and provenance cases

- Export at an explicit business date/certified knowledge cutoff; record a later
  correction to a projected price and a later replacement close. The old export
  and its replay retain the original inputs and PV. An explicitly later context
  sees the appropriate revision, with independently calculated expected values.
- Request two contexts concurrently and reverse response order. Neither result
  adopts the other's sources, knowledge cutoff or current notebook selection.
- Change one exported term or source. Require a changed digest and derived/local
  provenance; origin verification cannot certify the original content signature.
- Supply two sources sharing a local identifier but differing in exact source
  identity. Resolve them independently or refuse the unsupported source mix.
- Remove a calendar, fixing, discount input or required native state. Refuse
  missing closure; do not reach back to the service or substitute current data.

### Completeness, authority and failure cases

- Select more holdings than one page and include a repeated economic instrument.
  Export every selected occurrence once. An unsupported member rejects the
  complete selected export without disclosing unauthorized details.
- Revoke a book or required source grant after admission and before publication.
  No complete bundle or report is published through stale authority.
- Disconnect during transfer; the partial artifact cannot load. Corrupt a number,
  membership sign, reference or schema version; deterministic validation refuses
  it. Hash consistency alone cannot establish issuer authenticity.
- Kill the local host during a batch, cancel a wait and restart a new session.
  No stale handle or partial batch becomes a successful complete result, and
  there is no implicit remote fallback.
- Lose a server job-admission response. Recover with the original request ID;
  do not create a second job. For later business writes, add lost-response,
  changed-payload, fresh-ID duplicate-fact and permission-loss recovery checks.
- Execute offline on a clean machine with the selected runtime and networking
  disabled. No hidden dependency on an application session, database, cache,
  credentials or runtime package download is permitted.

## Documentation and review handoff

Each implementation PR updates this plan's actual phase status, the owning
contract, [README](../README.md), [architecture](architecture.md) and decisions when
their meaning changes. Add measured checks to verification records only after
running them. Preserve the distinction between a local branch implementation,
merged code, released package and enabled installation.

Review the proposal using design questions R1-R9 and the acceptance examples above.
Feedback should identify the affected contract, a failure/example and the proposed
change or test. No phase is accepted merely because another document links to it.
