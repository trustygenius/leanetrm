# A common core with product modules

Status: approved by the owner on 2026-12-07 ([D570](../../decisions.md#d570--core-and-product-modules-one-host-contract-one-schema-and-stage-0-boundary-guards)).
Stage 0 (decision record, checked-in ownership map `docs/module-ownership.json`,
and repository guard `tools/check_module_boundaries.py` /
`tests/test_module_boundaries.py`) is merged on `master` (PR #543 / #554), and
Stage 1 (Power pilot) is merged on `master` (PR #557; deployment qualification
remains separate). Stages 2–6 remain pending and unimplemented.

## Intent

The application is one build in which every commodity is present. Shared code
lists each product by name: adding a product means editing the route file, the
Blotter, valuation, risk, the schedule store and several shared database
functions. A change to one commodity can therefore touch code that every
installation runs, and an installation that trades only gas still runs crude
and LNG code.

The application becomes a common core with product modules. The core does not
name a product. A module holds one commodity's products, with their screens,
migrations, checks and documents. A host lists the modules it is built with, and
an installation says which of them it runs. A new commodity, or a product
someone needs for themselves, is added as a module rather than by editing the
core.

This is a change of structure. It keeps one repository, one version and one
release. It changes no calculation, no stored record and no wire format.

## What the code shows

Historical pre-Stage-0 estimates measured at commit `32580dea` (before ISO
topology/LMP, crude parcel cost scopes/sources and Desk Perspectives landed):

| Observation (`32580dea`, historical estimate) | Figure |
| --- | --- |
| Backend source by owner | shared 66%, gas 19%, power 10%, crude 3%, LNG 1% |
| Shared backend files that name a product-specific type | 123 of 675 |
| Of those, files that name three or four commodities | 15 |
| Shared files that mention LNG by type name or by product code as text | 27 backend and 19 web; 14 backend by type name alone |
| Route registrations in `Program.cs` | 504 of 608; 18 other files register their own |
| Product readers the shared Blotter calls in sequence | 12, with nearly identical arguments |
| Product families for which `PortfolioValuation.cs` repeats one block | 6 |
| Foreign keys between tables of different commodities | 0 of about 2,600 |
| Foreign keys from a shared table to a product table | about 40 |
| Shared web files that import a product file | 19; `app.ts` imports 17 |
| Check scripts under `tools/` by owner | shared 351, gas 126, power 30, crude 10, LNG 8 |

Stage 0 replaces those estimates with an exact repository check recorded in
`docs/module-ownership.json` (first measured at `master` `f14545c`, migration
`0523`, and re-measured with the work integrated through migration `0534`,
enforced by `tools/check_module_boundaries.py` and
`tests/test_module_boundaries.py`):

| Module | Shared backend files | Shared web files | Cross-module backend refs | Cross-module web refs | SQL tables | SQL functions | Shared SQL function exceptions |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| `lng` | 25 | 13 | 5 | 0 | 34 | 21 | 3 |
| `crude` | 29 | 16 | 5 | 0 | 89 | 118 | 6 |
| `power` | 94 | 20 | 1 | 0 | 167 | 204 | 34 |
| `gas` | 83 | 27 | 7 | 0 | 333 | 576 | 88 |

Core SQL owns 649 live tables, 1,388 live functions and 188 policies, with 63
frozen shared-table column/FK exceptions and 106 distinct core SQL functions
referencing module objects or product codes. `OpenEtrm.Shared` has 0 violations.
Commodity reference codes used as market or reference data (`crude`, `gas`,
`lng`, `power`, etc.) are listed explicitly under `coreCommodityReferenceCodes`
and are not counted as module product codes.

Three findings follow.

1. **Products already share one shape.** Each family has a Blotter reader, a
   position reader and a valuation loader with the same responsibilities. The
   shared code calls them one after another by name.
2. **The database already points the right way.** Product tables reference
   shared tables and never each other. The exceptions are concentrated in the
   retained side schedule tables, described under [Database](#database).
3. **Shared SQL also lists products.** `trading.instrument_side_schedules`
   carries one nullable column for each of six product families, and
   `trading.side_schedule_bindings` carries seven product columns. Migrations
   `0152` (crude) and `0177` (LNG) each edit the bodies of the same twelve
   shared schedule functions.

Merge history gives the limit of what structure alone can change. Of 355 changes
landed on `master` that changed the backend, the web client or the schema, 216
touched no product-named file, 104 were mainly about one commodity, and 5 stayed
inside that commodity's files. 217 carried a migration. Most change is in shared
code, so modules will not by themselves make releases rare. They make the reach
of a change visible and bounded. How an installation takes a release without a
person's work is a separate design, the
[release rehearsal](2026-12-05-release-rehearsal-design.md).

## Terms

- **Core.** What every installation runs: market data, curves, the Instrument
  and Side contracts, schedules, valuation, risk, futures, futures options,
  swaps, lifecycle, settlement, administration and the assistant.
- **Shared physical layer.** The part of the core that several commodities use:
  delivery schedules and behaviors, the facility quantity ledger, operating
  Sides, interval series and physical lifecycle projection.
- **Product family.** One bookable kind of trade with its own Sides and stores,
  such as physical gas, park and loan, gas storage, a PPA, a REC forward,
  physical crude or an LNG cargo. The family is the unit of the contract below.
- **Module.** A named set of product families with their setup screens,
  migrations, checks and documents. The module is the unit of ownership and of
  activation. The first modules are Gas, Power, Crude and LNG.
- **Desk.** How Scheduling presents a module to its users (D461). Each desk is
  one module.
- **Host.** The program that lists the modules it is built with and starts the
  server.

## Goals

1. No shared file, shared table or shared database function names a product.
2. A product family joins every shared read and operation by supplying a fixed
   set of contributions, not by editing shared code.
3. An installation names the modules it runs. A module that is not active has no
   route, screen, tool or scheduled work.
4. A module cannot depend on another module. The build enforces it.
5. A change confined to one module can be shown to be confined, by the files
   and database objects it touches.
6. Behavior, stored data and wire formats are unchanged through every stage.

## Non-goals

- Modules with their own version numbers or release schedules.
- Loading code into a running server, or discovering modules by scanning a
  directory.
- A separate repository or service for any module.
- Moving or renaming existing tables, or rewriting existing migrations.
- Per-module database schemas that differ between installations.
- New product capability. No product gains or loses a feature.
- Licensing, metering or per-module pricing.

## Anti-goals

- A module is switched off and its booked trades drop out of the Blotter, P&L
  or risk.
- A product reaches shared code through a second path that bypasses the
  contract, such as a type test left in a shared reader.
- A missing contribution is read as an empty result.
- A general plug-in framework is built before the first module needs it.
- The order in which modules are listed changes a financial result.
- Module membership is decided in TypeScript.

## Constraints

- The valuation boundary is unchanged. Instruments and Sides implement the
  inherited PV contract; risk applies shared shocks and reprices. A module adds
  Sides and stores. It adds no valuation or risk engine.
- D417 and D516 apply to every family as they do now.
- Interface and agent entry points keep using the same authorized business
  operations. A module contributes operations; it does not own a separate path.
- Shared workspaces stay single workspaces. The Blotter, Risk, Lifecycle,
  Settlements and Scheduling take rows and sources from modules. A module does
  not bring its own back-office screens.
- No silent defaults. A family states each contribution as supplied or not
  supported. A shared read that meets held positions of a family that does not
  support it refuses with a structured error naming the family.
- A contract entry is added only for a current consumer. The contract below
  lists what today's products already supply and nothing else.
- Historical reads, knowledge cutoffs (D375) and idempotent writes (D238) are
  unchanged.
- The domain half of a module keeps the existing rule: no dependency on web
  frameworks, persistence libraries or model-provider types.

## Approaches

**A. Keep the structure and add a check.** A repository check stops shared code
naming more products. Cheap, and it stops the coupling growing. Every new
product still edits the same shared files and nothing can be switched off.

**B. Core and modules in one release (recommended).** Shared code reaches
products through one contract. Modules are compiled into the host and activated
by an installation setting. One version, one image, one schema.

**C. Independently released modules.** Each module has its own version and is
installed separately. This needs a core interface that holds across releases
and a schema that differs by installation. The core changes in most merges
today, so every module would be re-released with every core release, and each
combination of versions would need its own qualification.

**D. Separate services or repositories.** Splits the single ledger and the
shared scenario engine across processes. Nothing in the measurements calls for
it, and P01 keeps a modular monolith.

Approach A is stage 0 of approach B. Approaches C and D are rejected.

## Design

### Layers

| Layer | May depend on |
| --- | --- |
| `OpenEtrm.Shared` | nothing in the application |
| Core, including the shared physical layer | `OpenEtrm.Shared` |
| A module | the core |
| The host | the core and the modules it is built with |

A module has a domain half and an application half, as the core has
`OpenEtrm.MarketData` and `OpenEtrm.Api`. The rule is checked by a repository
check from stage 0, and by project references if the projects are split at
stage 6.

A mechanism that more than one commodity uses belongs to the shared physical
layer, under a neutral name. Examples seen today: the base `Side` contract
returns a type named for PPAs, gas storage uses the operating Side terms that
the power operating right also uses, and crude parcel commands use text helpers
named for gas.

### The product-family contract

Each row is one contribution. The last column is where products are listed by
hand today, and so where the contribution replaces a list.

| Contribution | The family supplies | Listed by hand today in |
| --- | --- | --- |
| Operations | its booking, read and setup routes, each with its permission | `Program.cs` |
| Blotter rows | its rows for a book and portfolio scope at a read frame | `TradingBlotter.cs`, `TradingBlotter.Position.cs`, `BlotterRun.cs` |
| Positions | its held positions with their type and measure | `TradeReads.Position.cs`, `TradePositionFacts.cs`, `PortfolioRiskPreview.cs`, `PhysicalSchedulePivot.cs`, `RetainedInstrumentSidePresentation.cs`, `BookedScheduleSources.cs`, `RiskTradeScope.cs` |
| Valuation loading | the prepared portfolios that valuation, risk and P&L evaluate | `PortfolioValuation.cs`, `PortfolioRiskPreview*.cs`, `TradingPnlReport.cs` |
| Retained schedules | the instrument and Side types it stores, their schedule compilation and identity rules, and the reference kinds and lifecycle names its schedule programs use | `RetainedScheduleStore.cs`, `ScheduleDefinitionCompiler.cs`, `ScheduleDefinition.cs`, `ScheduleTopology.cs`, `ScheduleMarketPrices.cs`, `ScheduleProgramDemand.cs`, `DefinitionIdentity.cs`, `BookedSideProgram.cs`, `PaymentSchedules.cs`, `Instruments.cs` |
| Lifecycle | its lifecycle actions and scheduled work | `LifecycleOperations.cs`, `LifecycleScheduleProcessor.cs`, `LifecyclePortfolioProjection*.cs` |
| Delivery | its `DeliveryBehavior<TInputs>` adapters, an extension point that exists | `DeliveryWorkbenchStore.cs` |
| Settlement sources | the documents and cash it feeds to the shared Settlements workspace | `SettlementStatementStore.cs` |
| Setup | its reference and delivery setup editors | `PhysicalMarketSelection.cs`, `DeliverySetupDefaults.cs` |
| Assistant | the pages it can report and the tools it offers | `AssistantOperations.cs`, `AgentTools*.cs`, `PageReports.cs`, `ToolResults.cs` |
| Example data | its synthetic seed | `PreviewDatabase.cs` |

Rules of the contract:

- The core defines one small interface for each contribution. A family
  implements those it supports. A module returns its families.
- The host builds one registry at startup from its modules in their declared
  order. Shared code asks the registry for the active families that supply a
  contribution. It never tests for a product type.
- A product code written as text follows the same rule as a type name. The
  family supplies its codes; shared code does not compare against them. A
  commodity code used as market or reference data is core and is not a module
  reference.
- Results are keyed by family code, never by position in the registry. Changing
  the order of modules changes no result.
- Domain rules that differ by Side type become members of the Side or of its
  family, in place of a type switch in a shared compiler.
- Each family keeps its present behavior and its present refusals. The carve-out
  moves code; it does not unify what products return. A common Blotter row model
  is a separate later decision.
- The core's own products (futures, futures options and swaps) may register
  through the same contract. Nothing requires it.

### Modules and the host

A module declares its code and display name, its families, the database objects
it owns, its web entry, its checks and its documents. The host names its modules
in source. An installation setting then names the active ones.

### Activation

This is the installation setting of the
[product scope design](2026-11-27-product-scope-and-desks-design.md), carried
out by registration.

- The setting is required. An absent list, an unknown code or a duplicate
  refuses startup. An empty list is valid and means the core alone.
- An active module registers its contributions. An inactive module registers
  none. A request to an inactive module's routes receives a structured refusal
  that names the module, for every caller.
- An inactive module still answers one question at startup: whether it holds
  booked trades. If it does, startup refuses and names the module and the count.
  An inactive module therefore has no positions, and no shared read hides one.
- Financial instruments on any commodity are core and stay available whatever is
  active.
- The server reports the active modules with the account's permissions. The
  browser lists pages from that report and decides nothing else.
- Every check runs with every module active.

### Database

- **One schema for every installation.** Every first-party migration applies
  everywhere, in one ordered chain, as now. An inactive module's tables exist
  and are empty. There is one schema fingerprint to qualify, the deployment
  contract of D135 is unchanged, and activating a module later needs no schema
  work.
- **Ownership is recorded.** Every table, function and policy belongs to the
  core or to one module, in a checked-in map. A new migration states its owner.
  A check enforces the direction: a module's migration creates and changes only
  its own objects and references only the core and itself; a core migration
  references no module object.
- **No new product columns on shared tables.** A new family links from its own
  table to the shared row. The shared row carries the family code, and the
  family's link table references the row together with that code, so each row
  has exactly one owner without the shared table naming it.
- **No new product branches in shared functions.** A family's own function calls
  the shared primitives. The shared function does not branch on the family.
- **Existing exceptions stay.** The product columns and function branches that
  exist are listed in the ownership map as known exceptions. Removing them is a
  data migration that needs its own qualification and is not proposed here.

The neutral interface of the retained schedule store, which a new family would
call in place of the twelve functions edited today, is not designed here. It is
required before the first family that is not already in those functions. Carving
out the four existing modules does not need it.

### Web client

- Product files move into one folder per module. Shared files import a module
  only through its single entry, which registers its pages, dedicated domain
  workbenches, New trade products, ticket forms, position renderers, built-in
  perspective entries and labels.
- The lists of product codes in shared files become registrations: navigation
  (`navigation-groups.ts`), New trade (`new-trade.ts`, `product-tickets.ts`,
  `side-panel.ts`), the Blotter desk (`desk-model.ts`) and the assistant's pages
  (`assistant-pages.ts`).
- Dedicated commodity/domain workbenches registered by active modules (such as
  Power ISO `FTRs & Auctions`, `Virtuals`, `Operating facilities` or Crude
  `Parcels & movements`) are curated in the sidebar through
  [desk perspectives and skins](2026-12-06-desk-perspectives-and-skins-design.md),
  while shared cross-asset workspaces (Blotter, Risk, bilateral Settlements and
  Accounting close) stay single workspaces.
- The shell (`app.ts`, `index.html`) assembles pages from the registered
  modules. The build already assembles marked regions of `index.html`; module
  markup and styles become fragments that it assembles in the same way.
- One bundle holds every first-party module. Loading a module's code on demand
  is not proposed.
- TypeScript remains presentation only.

### Checks, CI and releases

- A module owns its check scripts, browser scenarios, fixtures and CI groups.
- The selection of D405 is unchanged: any managed runtime change selects every
  group.
- If the projects are split at stage 6, the build enforces that the core
  cannot reference a module. A change inside one module can then select the
  repository checks, that module's groups and the shared groups that run with
  every module active. That would amend D405, with its own qualification.
- A release stays one version and one image with every first-party module, and
  this design does not change the updater. Whether a release changes anything
  an installation holds is measured on that installation's own data by the
  [release rehearsal](2026-12-05-release-rehearsal-design.md). The release does
  not declare it.

### Modules from outside this repository

Not delivered. The contract must not require a module to live in this
repository, so that someone can later build a host from the core and their own
module. Publishing the core as packages, and the support that implies, is a
later decision.

## Delivery order

Each stage keeps behavior the same and passes the existing checks unchanged.

0. **Record and guard.** The decision record, the ownership map and a repository
   check. The check counts shared backend and web files that name a module type
   or compare against a module's product code, references between modules, and
   product columns and branches in shared SQL. Commodity codes that are market
   or reference data are listed explicitly and not counted. No count may rise.
1. **LNG, the pilot.** Introduce only the contributions LNG needs and move its
   files under a module folder in the existing projects.
2. **Crude.** The second consumer adds the delivery contribution and its own
   setup and identity rules. It goes before the landed-cost implementation
   recorded in [architecture.md](../../architecture.md), so that work lands in
   the module.
3. **Activation.** The installation setting, the startup rules and navigation.
4. **Power.** REC forward, heat-rate call option, operating right, then PPA.
   Shared interval and operating mechanisms move to the shared physical layer as
   they are met.
5. **Gas.** Storage, park and loan, custody, transport, then physical gas.
6. **Projects and outside modules.** Only when someone needs a module from
   outside this repository. Split the core, each module and the host into
   projects, and amend D405. Until then the repository check holds the
   boundary.

### The LNG pilot

LNG is the smallest module and has had no change since 2026-11-30.

| It owns | Count |
| --- | --- |
| Backend files | 14 |
| Web files | 7 |
| Migrations | 8, which stay in the chain |
| Check scripts and fixtures | 9 |
| Browser scenarios | 2 |
| Documents | 2 |

Twenty-seven shared backend files mention LNG by type name or by product code.
Grouped by the contribution that replaces the mention:

| Contribution | Shared backend files |
| --- | --- |
| Operations | `Program.cs` |
| Blotter rows | `TradingBlotter.cs`, `TradingBlotter.Position.cs`, `BlotterRun.cs` |
| Positions | `TradeReads.Position.cs`, `TradePositionFacts.cs`, `PhysicalSchedulePivot.cs`, `RetainedInstrumentSidePresentation.cs`, `BookedScheduleSources.cs`, `RiskTradeScope.cs` |
| Valuation loading | `PortfolioValuation.cs`, `PortfolioRiskPreview.cs` |
| Retained schedules | `RetainedScheduleStore.cs`, `ScheduleDefinitionCompiler.cs`, `ScheduleDefinition.cs`, `ScheduleTopology.cs`, `ScheduleMarketPrices.cs`, `ScheduleProgramDemand.cs`, `BookedSideProgram.cs`, `PaymentSchedules.cs`, `Instruments.cs` |
| Setup | `PhysicalMarketSelection.cs` |
| Assistant | `AssistantOperations.cs`, `AgentTools.cs`, `PageReports.cs`, `ToolResults.cs` |
| Example data | `PreviewDatabase.cs` |

The pilot therefore introduces eight of the eleven contributions. Lifecycle,
delivery and settlement sources wait for a module that uses them.

Nineteen shared web files mention LNG: `app.ts`, `index.html`, `app.css`,
`physical-operations.ts`, `physical-operations-grid.ts`, `trade-requests.ts`,
`pending-command.ts`, `desk-model.ts`, `assistant-pages.ts`, `new-trade.ts`,
`product-tickets.ts`, `side-panel.ts`, `navigation-groups.ts`,
`position-window.ts`, `futures-view.ts`, `valuation-status.ts`,
`market-view.ts`, `scheduling-roadmap.ts` and `trading-instrument-types.ts`. A
few of these mentions are commodity labels for market data, which are core and
stay.

One helper that the LNG cash store takes from the crude lifecycle store moves to
the shared physical layer.

The pilot is done when the stage 0 check reports no LNG type name and no LNG
product code in a shared backend or web file, every existing LNG check and the
full gate pass unchanged, and the Blotter, valuation and risk responses for the
LNG example are identical before and after.

## Verification

- Failing behavior checks first, per `AGENTS.md`. For each stage the failing
  check is the stage 0 count for that module, required to be zero.
- Extraction keeps the old behavior as the oracle: responses recorded before the
  move are compared with responses after it, for Blotter, positions, valuation,
  risk and lifecycle. Two callers of the same new code agreeing is not evidence.
- The existing checks for the module and the full gate pass without edits to
  their expectations.
- The registry is checked for order independence: reversing the module order
  gives identical financial results.
- Activation: an absent list, an unknown code and a duplicate each refuse; an
  empty list starts; an inactive module's route refuses for the interface and
  for the assistant; an inactive module that holds a trade refuses startup.
- The benchmarks in [risk-benchmark.md](../../risk-benchmark.md) are run before
  and after each stage that touches valuation or risk loading.
- Independent adversarial review of each stage that touches valuation loading,
  scenario reuse, authorization or the release boundary.

## Documentation and plan

On approval:

- `docs/decisions.md`: the next decision id. It supersedes the non-goal of
  separate assemblies in the product scope design.
- `docs/architecture.md`: section 2 gains the layers, the contract and the
  dependency rule; section 12 refers to it.
- `docs/plan.md`: the delivery order and its status.
- `docs/physical-lifecycle-extension-guide.md`: extending a product means
  supplying contributions, with the list of them.
- `docs/hosted-pilot.md`: at stage 3. `docs/ci-impact.md`: if the projects are
  split at stage 6.
- `README.md`: when activation exists, since it changes what an installation
  configures.

## Risks

- This is a large refactor of working, qualified code. Until activation an
  installation sees no difference.
- Product Blotter rows have their own types. The contract carries them
  unchanged, so the web client keeps a renderer for each family.
- Valuation and risk loading are on the measured path. Registration adds a
  lookup per family and no work per position, which the benchmarks must confirm.
- Feature work continues in the same shared files. Each family moves in its own
  change, sequenced with work in flight on that commodity.
- The retained schedule store has no neutral interface yet. A new family cannot
  be added cleanly until it does.
- The size of stages 4 and 5 is not known. Type names overstate what gas and
  power own, and they miss product codes written as text: the exact scan for LNG
  found 27 shared backend files where type names found 14. Stage 0 gives the
  exact figure for every module before those stages are sized.

## Decided by the owner

- A redesign toward a common core with add-on modules is in scope now.
- RECs are part of the Power module (decided for desks on 2026-11-27).
- Financial instruments on crude and LNG are core and always available (decided
  on 2026-11-27).
- **Direction (2026-12-07, D570).** Approach B: one contract, modules compiled
  into the host, one version, one release.
- **The with-trades rule (2026-12-07, D570).** Two states only (active or
  inactive): an inactive module registers no readers and refuses startup if it
  holds booked trades.
- **One schema for every installation (2026-12-07, D570).** All first-party
  migrations stay in one ordered chain with explicit ownership recorded in
  `docs/module-ownership.json` and `-- module:` headers on migrations after
  `0534`.
- **Order (updated 2026-12-07, D570).** Owner directed pivoting Stage 1 from
  LNG to **Power** first so the registry and Power module boundaries are in
  place ahead of remaining ISO slices: Stage 0 guard (merged on `master` in
  PR #543 / #554) -> Stage 1 Power pilot (merged on `master` in PR #557,
  covering all 10 Power families including ISO FTR obligations/options/ARRs and
  ISO virtuals) -> Stage 2 LNG -> Stage 3 Crude (before remaining F6–F11
  landed-cost work; F1–F5 already landed in migrations `0492`, `0522`, `0532`,
  `0536` and `0537`) -> Stage 4 Activation -> Stage 5 Gas -> Stage 6
  separate projects only when an outside-repo module is needed.
- **ISO topology, LMPs, auctions and FTR/ARR (2026-12-07, D570).** Owned by the Power
  module (matching Desk Perspectives' `Power & ISO` grouping and `0505`/`0527`/`0533`).

## Choices made on the owner's behalf

The words "module" and "product family"; four modules matching the four desks;
composition at build time; no code loaded at run time; one version; wire formats
kept through the carve-out; existing product columns and function branches left
in place.

## Left to the builder

The names of the interfaces, the registry and the folders; how a family's
existing static readers are adapted to the interfaces; how an inactive module's
routes are refused; the installation setting's key and launcher option, shared
with the product scope design. (The Stage 0 ownership map and check are merged
in `docs/module-ownership.json`, `tools/check_module_boundaries.py` and
`tests/test_module_boundaries.py`; the Stage 1 Core registries and Power module
extraction are merged on `master` in PR #557
in `src/OpenEtrm.Api/Modules/`, `src/OpenEtrm.Api/Power/`,
`src/OpenEtrm.MarketData/HostMarketDataModules.cs`,
`web/src/product-modules.ts`, `web/src/host-*.ts`, and
`web/src/modules/power/`.)
