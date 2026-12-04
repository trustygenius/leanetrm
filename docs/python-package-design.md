# Python package design

Status: proposed for discussion, 2026-12-04. This document and the
[implementation plan](python-package-plan.md) describe work that is not yet
implemented or qualified. Package, module, method and protocol names below are
provisional. Repository placement and the three intended workflows are selected;
the runtime bridge, authentication protocol, export provenance and release matrix
remain review decisions. There is no package release or deployment implied here.

## Purpose and scope

Develop the Python package in this repository, with an independently versioned
distribution. Support all three workflows in the initial design:

| Workflow | User supplies | Result |
| --- | --- | --- |
| Service access | An explicit service, authenticated identity, scope and financial context | Authorized reads, server calculations and retained reports; commands in a later bounded increment |
| Local instrument construction | Supported instrument terms, exact definitions, market inputs, lifecycle state and policies | Schedules, valuation and scenarios without an application service or database |
| Offline portfolio replay | A complete, authorized calculation export and compatible local engine | Reproduction of the exported base calculation and explicitly derived scenarios |

The first executable slice should exercise all three workflows for one product
family. Broader service coverage does not automatically qualify local replay for
the same products. Local construction must work without ever connecting to a
service; exported data must replay after the service is unavailable.

Python supplies a usable interface, transport, data models and analysis adapters.
The managed code continues to own financial validation, schedule generation,
units, pricing, scenario application, aggregation and rounding. The package must
preserve [Instrument/Side composition](instrument-contracts.md), shared immutable
scenarios and the inherited PV boundary. Local execution reuses that engine.

```mermaid
flowchart LR
    Python[Python package] -->|explicit service mode| Service[Authorized service operations]
    Python -->|explicit local mode| Host[Local managed host]
    Service -->|authorized export| Bundle[Portable calculation bundle]
    Authored[Locally constructed inputs] --> Host
    Bundle --> Host
    Service --> Engine[Shared managed Instrument and Side implementation]
    Host --> Engine
```

The shared engine box denotes common implementation code, not a shared runtime
process. Local execution requires no connection to the service.

The package is distinct from the proposed
[assistant Python sandbox](assistant-tools-design.md#browser-and-python-contracts).
That workstream has its own artifact, network, credential and execution policies.
Providing a developer package grants no additional capability to an assistant
runtime.

## Existing implementation and gaps

These are source-level observations, not package or platform qualification:

| Existing component | Reuse | Work still required |
| --- | --- | --- |
| [MarketData project](../src/OpenEtrm.MarketData/OpenEtrm.MarketData.csproj), Shared and Rates | Managed calculation libraries without a direct database package dependency | Identify the complete executable input boundary for the selected product; qualify standalone operation |
| [ConnectedValuation](../src/OpenEtrm.MarketData/Calculation/ConnectedValuation.cs) and [valuation layers](valuation-context-layers.md) | Pinned inputs, exact source evidence, immutable scenarios and native Instrument/Side PV | A supported portable representation and reconstruction path |
| [PortfolioValuation](../src/OpenEtrm.Api/PortfolioValuation.cs) | Existing source preparation and portfolio calculation | Separate the required pure preparation/calculation pieces from database and application admission; its current `Prepared` object is not a public file format |
| [PreviewClient](../tools/preview_client.py) | Examples of cookie/CSRF handling, exact read-reference transport and explicit context selection | It is a synthetic loopback test client, not a hosted SDK or public authentication contract |
| [HostedAuthentication](../src/OpenEtrm.Api/HostedAuthentication.cs) | Current account identity and revocation behavior | Supported programmatic authentication and unattended identity policy |
| [AssistantOperations](../src/OpenEtrm.Api/AssistantOperations.cs) | Classified ordinary operations and request metadata | Complete supported request/response schemas and external compatibility policy; assistant discovery is not a public SDK specification |
| [Risk jobs](risk-engine.md#user-and-job-operations) and [asynchronous reads](async-reads.md) | Authorized calculation, retained reports and existing failure semantics | SDK consumers qualified for those protocols; page SSE channels are not durable job delivery |

The project targets .NET 10. The root `pyproject.toml` configures development
lint/type-check tools with `tool.uv.package = false`; it is not a distributable
SDK. No Python distribution, complete public SDK schema, or general portable
portfolio bundle was identified in this review. Existing report exports and
retained worker inputs are evidence to reuse; they do not establish that a report
contains everything needed to recalculate it offline.

## Repository and release ownership

Proposed placement:

```text
python/
  pyproject.toml
  src/leanetrm/
    client/             service operations and transport
    local/              local engine lifecycle and calculations
    models/             explicit requests, references, bundles and results
    analysis/           optional tabular and plotting adapters
  tests/
  examples/
src/OpenEtrm.CalculationHost/   local managed process adapter
docs/python-package-design.md
docs/python-package-plan.md
```

These directories are a proposal, not an instruction to create empty scaffolding.
Add modules and dependencies with their first executable consumer. The package
name and distribution availability need checking before release.

Keep financial behavior in existing managed owners. If a pure application-layer
component must move, give it a concrete consumer and independently checked
contract; do not create a second pricing engine or generic plugin framework.

Co-location permits one reviewed change to update the managed contract, SDK,
schemas and cross-language tests. The Python distribution, server API contract,
bundle format and engine build have separate identities and a tested compatibility
matrix. Repository co-location does not force one version number or simultaneous
deployment. A future repository split is possible once these boundaries stabilize.

## Service access

### Operations and authentication

The initial service surface should cover exact reference/curve discovery, bounded
position reads, the selected valuation/risk workflow and retained report reads.
Expose clear typed methods with documented operation semantics. Use the existing
authorized business operations, including their current-authority checks, bounds
and financial-context rules. An external adapter may normalize transport but must
not implement new financial rules or bypass native admission.

Select a programmatic authentication contract before claiming hosted support.
Evaluate a scoped, expiring, revocable credential for unattended scripts and a
deliberate interactive account flow for notebooks. The credential mechanism,
issuance, rotation and storage remain open decisions; this document does not
select an identity provider or introduce API keys by implication. Identity must
resolve to existing principal/workspace authorization, not a second permission
system. Test revocation at admission and result publication.

Preview authentication stays explicitly isolated. Do not scrape the browser login
form, borrow browser cookies, expose database credentials or treat a preview
profile selector as a hosted login mechanism. Never send credentials to another
origin through redirects or automatic failover. Service transport uses TLS except
for an explicitly selected loopback synthetic preview.

### Context, reads and results

A client explicitly resolves a requested financial context through the server.
Carry the returned business/effective coordinates, certified knowledge cutoff,
source identities and read-reference evidence through dependent requests. An ID
alone is neither the complete context nor an authorization capability. Preserve
the [historical contract](context.md) and exact close selection at that cutoff.

Bind a calculation to an immutable resolved selection. A convenience method must
not silently choose the latest close or reuse whichever context another notebook
cell selected most recently. Separate immutable context objects prevent concurrent
calculations from sharing mutable financial selection. Changing identity clears
identity-bound transport evidence; retained data is not reusable authority.
Audit existing session-bound routes: qualify explicit per-request context or
isolated SDK sessions before promising concurrent contexts. A Python wrapper
alone cannot remove mutable context from an existing server session.

Page iterators retain an explicit selection and documented ordering/continuation.
If existing pagination cannot provide a coherent multi-page view, disclose that
limit and qualify a supported operation before promising snapshot iteration.
A position page is not a complete portfolio. Server aggregates and whole-scope
calculations must not be reconstructed from the currently downloaded page.

Return structured errors preserving operation, code and safe correlation metadata.
Distinguish transport failures, expired authentication, denied access, incomplete
inputs, unsupported contracts and calculation failures. No failure becomes a zero
PV, empty successful portfolio, changed model or partial successful report.

Start with ordinary HTTP and the existing durable job protocol where needed.
A synchronous Python method does not imply a synchronous server calculation.
Job handles distinguish admission, running, terminal result, cancellation request
and confirmed cancellation. Stopping a local wait does not cancel server work.
Async Python wrappers and page response-channel support require their own named
consumers and tests; neither is required merely to use the package in a notebook.

### Commands and uncertain outcomes

Service writes are a later increment, including booking, amendment and importing
facts. A calculation preview never books a trade. Preserve the original scoped
request ID and exact payload across uncertain responses; reconcile through the
operation's authorized status contract before another mutation. A denied retry
does not prove that an earlier attempt had no effect. No generic automatic POST
retry is allowed: some POSTs are reads, some admit jobs and some mutate business
facts. Each method needs a declared retry/recovery contract.

Native D238 fact idempotency remains necessary even when a client supplies a new
request ID. Existing endpoint gaps must be fixed before exposing the affected
write through the SDK. Credentials and local result objects cannot replace a
required approval or publication operation.

## Local construction and managed execution

### Python-facing models

Provide explicit builders for the supported concrete instrument terms, Side
memberships, holdings, reference definitions and market inputs. The first family
is proposed to be a monthly financial gas swap with fixed and floating Sides.
Its exact eligible terms and lifecycle state are bounded in the implementation
plan. No generic instrument constructor promises support for every domain type.

Python validates transport shape and helps assemble requests; managed admission
remains authoritative for economic validity. A local reference catalogue has
explicit identities and versions and is marked locally authored. It cannot
impersonate a service-certified catalogue or publication history. Examples supply
named synthetic policies in full; constructors do not conceal financial defaults.
The local admission adapter validates those inputs without issuing a server
certificate. Do not weaken hosted source-evidence checks to accept locally
invented certification or permissions.

Retain immutable whole-term Side parameters and exact membership signs. Apply
the external typed holding quantity once. Schedule generation, payment dates,
projection/fixing selection, discounting, quantity scaling and rounding execute in
the existing managed owners. Risk applies declared changes to a shared scenario
and calls Instrument/Side PV; dependency edges never allocate exposure amounts.

Keep source-selection time separate from hypothetical valuation-clock layers.
An ordinary historical request cannot be implemented by relabeling newer inputs
with an earlier date. A scenario does not create new fixings, payments, exercise
events or certified history. Broader clock/lifecycle changes require the existing
qualified policies, as described in [valuation layers](valuation-context-layers.md).

### Runtime bridge

Recommended first bridge: a persistent child process running a small managed
calculation host over framed, versioned standard-input/output messages. Python
starts it explicitly, prepares a bundle, submits bounded batches and closes it.
Prepared handles are process-local references to immutable inputs and cannot
stand in for durable bundles. A process restart invalidates handles visibly.

The host references the required managed libraries and has no database or service
credential requirement. Do not load the API application as the local engine.
Extract only necessary pure code from application preparation, preserving server
authorization and temporal source selection at their current boundary.

Specify protocol version, engine identity/capabilities, request correlation,
exact value encoding, size/work limits, cancellation and terminal errors. Reserve
standard output for protocol frames; diagnostics go to redacted standard error.
Launch a selected executable with an argument vector, not a shell command built
from bundle content. Treat all bundles as untrusted structured data: no pickle,
arbitrary CLR type activation, callbacks, plugins, scripts or path/URL resolution
from payloads. Any supported retained schedule programs use only the existing
closed, validated operators and bounded native interpreter. A child process is
not a security sandbox.

Prepare once and calculate many instruments/scenarios in batches. Measure startup,
serialization and memory separately from numerical work. Cancellation is
cooperative; distinguish stopping a wait from confirmed completion or termination.
A host crash produces a structured failure. Do not silently restart a calculation,
change engine versions or fall back to the service.

| Alternative | Potential benefit | Cost or question to resolve |
| --- | --- | --- |
| Managed child process, recommended | Explicit portable boundary; isolated runtime lifecycle; batched work | Serialization and process cost; platform packaging |
| Python.NET/CoreCLR in process | Direct managed object access and fewer message copies | Runtime initialization, Python/.NET type conversion, process-wide lifecycle and compatibility |
| Native AOT library/interface | Potential compact native delivery and lower call overhead | Separate ABI, build matrix and AOT compatibility work; requires measurements |
| Separate Python pricing implementation | Python-only execution | Duplicates financial rules and qualification; conflicts with the shared-engine direction |

Python.NET documents [CoreCLR loading](https://pythonnet.github.io/pythonnet/python.html).
.NET supports [framework-dependent and self-contained deployment](https://learn.microsoft.com/en-us/dotnet/core/deploying/).
These are available mechanisms, not proof that this repository works through
either bridge. Prototype with the pinned development runtime; select and qualify
end-user packaging before release. Self-contained artifacts would need separate
platform builds, runtime updates and dependency/license inventory. Service-only
installation should not require the local runtime.

## Portable calculation bundles and offline replay

### One input contract, distinct provenance

Both local construction and service export produce the same bounded calculation
input contract, with distinct provenance. Proposed bundle sections are:

| Section | Required content |
| --- | --- |
| Format and capabilities | Schema version, engine/model identities, required product/features and numerical policy versions |
| Scope | Complete selected holdings/bindings, typed quantities, membership signs, supported valuation measure and explicit exclusions if the selected operation permits them |
| Reference definitions | Exact identities/versions, unit and currency specifications, calendars and rules used by the selected calculation |
| Instruments | Concrete whole-term Side terms or supported retained programs/schedules, signed memberships and exact pricing bindings |
| Markets | Complete transitive curve graph, exact observations, fixings, discount inputs, calibration inputs/results as required, and source manifests |
| Lifecycle | Required paid, settled, margin, exercise or delivery state for each supported consumer; explicit absence only where valid |
| Time | Business/effective time, resolved knowledge coordinates, market cutoff, valuation clock and selected scenario-layer policies |
| Provenance and integrity | Local authorship or recorded export origin, scope/source receipts, canonical content digest and parent bundle identities for derived work |
| Reference result | Optional base result with exact values and compatible engine identity; evidence for comparison, never a replacement for calculation inputs |

The precise wire schema is implementation work. Prefer closed typed records with
exact internal references over arbitrary JSON relationships or serialization of
runtime object graphs. Preserve repeated memberships and shared input identity;
equal labels, amounts or object names do not permit merging economic objects.
No new catalogue, table or event framework is authorized by the file format.

Finite decimals cross boundaries as canonical text. Preserve exact rational
amounts as explicit numerator/denominator values where required; converting a
nonterminating amount to `Decimal` is not automatically lossless. Typed money,
quantity and price values retain their reference versions and policy metadata.
Reject binary float inputs for exact financial fields. Optional table/chart
adapters require explicit approximation and retain exact original values; they
must not supply official totals or financial rounding in Python.

Define canonical ordering, number syntax and hashing over semantic content before
creating digests. Preserve contractually meaningful order and membership occurrence
identity. Never hash platform-specific object serialization. A digest detects
content changes; it does not prove who issued the bundle or grant authority.

### Export admission

A proposed export operation resolves one complete selected portfolio and its
dependency closure through existing native source admission. It must check
current access to every disclosed trade, book, definition, source and required
observation, including dependencies absent from the ordinary display result.
Select the export capability and audit/retention policy before enabling it.
Market-data distribution rights are a separate deployment prerequisite; possessing
read authority alone does not establish redistribution rights.

Capture one immutable, coherent source selection, retaining every source's own
business and knowledge coordinates where the existing contract permits multiple
sources. Recheck current authority at publication. A later close or correction
cannot enter an earlier export. Reuse existing preparation/worker receipt behavior
where its contract fits; do not invent historical knowledge for missing inputs.

The first export is all-or-error for its explicitly selected supported holdings.
Reject unsupported members, incomplete sources and exceeded bounds rather than
silently dropping them. Do not export only the first page or apply a display
filter as an implicit scope. A user may explicitly select a smaller supported
scope and receive a different manifest. Large export jobs, if needed, use the
existing durable execution boundary and require a separate bounded consumer.
Export requests that retain audit/receipt state use the existing scoped request
identity and first-outcome recovery contract. Retries cannot mint duplicate
business effects or silently select a newer source context.

No database backup, raw SQL interface, account credential, permission cache or
unrelated attachment belongs in a bundle. Transfer a completed, validated artifact
atomically; a partial download must never load as a smaller successful portfolio.
Define byte, object, dependency-depth, decompression and evaluated-work limits.

### Replay and derived work

Offline loading validates format/capabilities, complete reference closure,
integrity, temporal consistency and supported economic state before calculation.
It performs no implicit network calls, database reads or package downloads.
Missing data or a mismatched engine/policy fails explicitly. An old engine may be
selected explicitly for an old bundle, subject to the supported release policy;
installing a new package does not silently migrate financial interpretation.

Reproduction means evaluating unchanged inputs under the matching engine and
policies. Compare exact rational/decimal financial results and meaningful lineage,
excluding transport timing and other nondeterministic diagnostics. A newer engine
is a separately identified comparison, not automatic reproduction. Approximate
models require their named numerical policy and independently selected tolerances.

Scenario edits create immutable derived bundles or scenario records with parent
identity and explicit changed inputs. Preserve the exported base. A user-authored
curve or instrument amendment must not retain a claim of being the unmodified
service export. Scope and financial measure stay visible on every result.

Offline execution cannot recheck current service permissions or revoke already
delivered data. Its results are local analyses, not authorized bookings, official
closes or newly published service reports. Returning an artifact to the service
requires a separately supported operation with fresh authority, full validation
and native calculation/publication rules; an offline result is not trusted proof.

Authenticating export origin is a review decision: a detached signed manifest can
support offline verification; an authenticated online receipt lookup can verify
the retained digest while connected. Unsigned offline metadata must be labelled
as an unverified origin claim. A signature, if selected, proves issuer/content
only, not current authorization, financial correctness or continuing data rights.
Its key ownership, rotation and historical verification require explicit design.

## First consumer and acceptance boundary

Proposed first family: pre-delivery monthly fixed/floating financial gas swaps
under one exact synthetic catalogue and currency, with explicit schedules,
projection bindings, discount inputs and native numerical policies. Support both
signed individual holdings and a bounded portfolio of those holdings. The first
scenario family uses explicit absolute primitive-price shifts and shared native
repricing. Add broader product, lifecycle, clock, statistical or factor support
only with independently derived examples.

This is a proposal to review, not a silent choice of live trading terms. The
[plan](python-package-plan.md#independent-acceptance-examples) specifies numerical,
temporal, failure and authorization gates. Initial success requires local
construction, service calculation and exported replay of the same supported
economics. Merely importing a module or matching two copies of one algorithm is
insufficient evidence.

Futures need retained variation-margin and outstanding-exposure state. Listed
options need their explicit model/calibration and exercise state. Started physical
trades need supported delivery/cash state. None becomes locally supported merely
because the server can show its position row. Statistical risk, user-defined
pricers, live market ingestion, service writes and automatic local/remote routing
are outside the proposed first release.

## Review questions

| ID | Question | Current recommendation and decision gate |
| --- | --- | --- |
| R1 | Is the first gas-swap family useful enough, or should another existing family lead? | Keep one bounded family across all three workflows; select before schema implementation |
| R2 | Child process or Python.NET for the initial local bridge? | Prototype the child process; assess installation, batching, lifecycle and measured cost before fixing the bridge |
| R3 | How should notebooks and unattended scripts authenticate? | Reuse native identity/grants through an explicit programmatic flow; security review before hosted SDK access |
| R4 | Must offline users authenticate export origin without reconnecting? | Choose signed manifests or documented online verification and unverified offline origin; settle before export release |
| R5 | Which operating systems, architectures and Python versions are supported? | Qualify a finite named matrix and installation method; no unsupported-platform fallback |
| R6 | What is the compatibility and deprecation window? | Separate package, API, bundle and engine versions; reject incompatible financial contracts and retain golden bundles |
| R7 | Should request/response models be generated? | Keep a small managed-owned contract and conformance fixtures; add generation only if it reduces drift without hiding semantics |
| R8 | What data may leave an installation, and how is export audited? | Complete native authority plus explicit data rights, capability and retention decisions before enabling export |
| R9 | Which batch sizes and limits are appropriate? | Measure one specified workload, including input preparation and memory; select tested bounds before release |

Reviewers should identify a concrete affected workflow, counterexample or missing
contract and propose an acceptance check. Record adopted decisions and rejected
alternatives with their technical reasons. Keep status proposed until decisions
are accepted; implementation, merge, release and deployment each need their own
evidence.
