# Project instructions

This is the standalone OpenETRM repository. Run commands with this repository as
the explicit working directory. Do not substitute a similarly named application
or attach its runtime to this preview. Local preview uses this tree's API and an
isolated, unmodified PostgreSQL database.

## Critical

You are the owner and long-term maintainer of this codebase, and its design is up to you.

Read `docs/architecture.md` and `docs/plan.md` before changing the application.
The architecture distinguishes agreed requirements from proposed implementation
choices. Update the decision record when a decision changes.

## Open-core boundary (read before any commit or push)

This repository is the public, Apache-2.0 core (D583). Anything pushed here is
published at once and for good: branches, pull requests, closed pull requests
and deleted branches included, because GitHub keeps every pull request's
commits. Design ownership above does not include deciding what is commercial;
the repository owner decides that.

- Commercial add-ons and private staging material live only in their own private
  repositories: paid performance packs and native compute kernels, premium
  assistant features, paid seed and data packs, and every file of a private
  staging forge. Never copy, cherry-pick, port, re-type or summarise their code,
  patches, migrations, documentation, benchmarks or commit messages into this
  repository, any of its branches or any public fork.
- New work in those reserved categories needs the owner's explicit approval, for
  that change, before it is written here. When unsure which side a change
  belongs to, stop and ask before committing.
- Changes flow from this repository to private ones, never back, unless the
  owner approves a specific change for the core.
- A checkout that has had a private overlay or patch applied is private from then
  on. Do not commit or push from it; start from a fresh clone.
- Never push a branch whose history came from a private forge to a GitHub remote.
- Files in private repositories carry the marker
  `SPDX-License-Identifier: LicenseRef-LeanETRM-Commercial` or
  `LEANETRM-PRIVATE-DO-NOT-PUBLISH`. Never remove or reword the marker.
- Before the first push from a clone, install the hook:
  `git config core.hooksPath tools/git-hooks`. Before every push, run
  `python3 tools/check_public_boundary.py --outgoing`. Never bypass it with
  `--no-verify`. The Public boundary workflow checks every push and pull request
  as well; if it fails, delete the branch or force-push a cleaned one at once and
  tell the owner. See [the public boundary](docs/public-boundary.md).

## Public repository

- Write original implementation and use neutral, explicitly synthetic examples.
- Include only material authorized for public distribution. Preserve dependency
  licenses and required attribution.
- Keep credentials, local configuration, operational logs and generated artifacts
  out of the repository.
- Do not publish conversation transcripts, session exports, internal reasoning or
  local review logs. Public documentation records technical contracts and verified results.
- Do not include customer/company names, competing business-product names or
  comparisons in source, documentation, fixtures or commit messages. Retain the
  exact technical identifiers and attribution required by dependencies/licenses.
- As an exception (D150), the model-provider vendor names Anthropic, OpenAI,
  Google, xAI and Meta and their public API identifiers may appear in source,
  documentation, fixtures and commit messages. Ship no real token prices.
- As an exception (D556), market-data vendors such as Bloomberg, LSEG, S&P
  Global Commodity Insights (Platts) and Argus may be named in documentation,
  the roadmap catalog and commit messages where the name tells practitioners
  which interface is meant. Their intellectual property stays out: no field,
  ticker or symbol catalogs, schemas, documentation text, data, logos or SDK code.
- As an exception (D580), a minimal set of non-competing complementary external
  operational, confirmation, scheduling and ERP systems (such as AVEVA PI System /
  OSIsoft PI, ICE eConfirm, OATI webTag, and SAP / Oracle ERP) may be named under
  the same D556 rules: neutral identification of planned interoperability
  boundaries only, no vendor logos or implied affiliation/endorsement, no
  proprietary SDKs, schemas, parameter files, copyrighted standards text or
  licensed data, and explicit trademark/copyright, non-affiliation and
  installation-licensing disclaimers.
- Public market, exchange and market-operator names are permitted. Use synthetic
  observations; external datasets require verified distribution rights.
- Inspect the complete staged diff, generated files and commit identity before
  publishing. Never publish local settings, secrets or test accounts.
- Preserve copyright and required license notices.
- Keep architecture drafts and implementation changes local until the user
  explicitly approves publication. Do not push unapproved changes.

## Architecture

- TypeScript is presentation only. Keep pricing, schedules, TOU evaluation,
  settlement aggregation, units and other business rules in the managed backend.
- Present records read from the database in the shared filterable tables
  (`web/src/data-grid.ts`, `web/src/regular-table.ts`), with paging for large
  sets, not in a drop-down picked one at a time or as lines of joined text.
  Selecting a row opens its details, with charts or summary figures where they
  help. Drop-downs choose input values in forms. Totals and summaries come from
  the backend.
- Render every actual UTC instant in the user's selected display time zone via
  the shared helpers (`web/src/user-time-display.ts`, `web/src/market-view.ts`,
  `web/src/evidence-display.ts`) and refresh them live when the profile time
  zone changes (`refreshUserTimes` and view `.refresh()` hooks). Never display
  raw ISO `...Z` strings, hardcode `'UTC'` on user-zone timestamps or mislabel
  a user-zone timestamp as `UTC`. Pure contractual calendar, operating and
  payment dates (`UtcPaymentDay` / `YYYY-MM-DD`, `web/src/payment-date.ts`)
  remain date-only without timezone conversion; printed counterparty legal
  documents and machine CSV interchange keep their explicit documented UTC
  format.
- Never force users to type raw UTC ISO-8601 strings in GUI forms. Server-
  stamped audit and "known when" timestamps (`known_from`, `recorded_at`,
  `booked_at`) and provider-supplied feed timestamps are read-only in the GUI.
  Historical replay "Knowledge cutoff" / "As known on" query filters stay behind
  an explicit "Current knowledge" vs "Historical cutoff" choice on screens that
  support current working reads. Editable operational and effective instants
  must use `zonedInput` / `zonedField` (`web/src/user-time.ts`) in the user's
  selected time zone with a dynamic `<span data-user-time-zone>` label and
  DST-safe backend resolution (`POST /api/time/inspect`), never silent
  browser-clock prefills; an explicit "Use current time" button may populate
  the local clock only when clicked.
- The GUI is built for humans, not developers or raw wire inspection. Every
  visible heading, field label, column header, badge, status, reason, dropdown
  option, tooltip, empty state and error message must use plain domain language
  — never raw `snake_case` or `PascalCase` wire enums, uncapitalized
  `.replaceAll('_', ' ')`, raw permission identifiers, internal class/method
  names, internal decision numbers (`D238`, `D359`), API paths or storage
  jargon (`MiB`, `Write head`). Use explicit domain label maps (`web/src/display-labels.ts`)
  and shared helpers (`web/src/market-view.ts`: `friendly()`, `displayName()`,
  `referenceName()`, `clockLabel()`, `publicText()`) while retaining exact wire
  values on option values and API payloads. Show human references (trade
  reference, contract/series label, book/party name, statement number) in
  primary columns and headings, and place raw UUIDs, SHA-256 digests and
  adapter/software versions inside a collapsible "Audit & technical details"
  disclosure (`<details>`).
- This is a practitioner's platform (never call it a "system") and its UI
  components in the public repository must be completely devoid of marketing
  speak, slogans, promotional taglines, or decorative hero filler. Keep every
  heading, subtitle, card header, button and status line strictly factual and
  operational.

- Use TDD for new behavior and bug fixes: write a meaningful failing behavior
  check first, implement the smallest correct change, then refactor with checks
  green. Keep tests independent of the implementation's algorithm.
- Follow DRY and favor simple, elegant code: clear names, small responsibilities
  and explicit contracts. Share proven common code in `src/OpenEtrm.Shared`;
  do not create speculative frameworks or a miscellaneous dumping ground.
- For physical delivery and cash extensions, read `docs/physical-lifecycle-design.md`
  and `docs/physical-lifecycle-extension-guide.md`. Reuse Instrument/Side and
  booked physical delivery/lifecycle behavior through explicit composition. Keep
  economic Side terms immutable and give each booked physical membership its own
  DeliverySchedule; share behavior rather than assuming shared physical Side
  instances. When a supported facility flow spans trades, use a shared facility
  quantity ledger with schedule/constraint views and explicit allocations to
  their owned Side schedules. Financial hedges do not create physical flows;
  valid measured breaches remain facts. Other independent operational-resource
  scopes need their own supported consumer. Those documents
  distinguish proposed object names from implemented APIs and do not select
  missing financial policies or authorize unused commodity frameworks. Read
  `docs/facility-quantity-ledger.md` for the implemented relational operations;
  reuse its exact source/target relationships and immutable receipts rather than
  introducing a parallel persistence or event framework.
  Read `docs/delivery-workbench.md` when adding an operating delivery consumer.
  Reuse the typed behavior and shared UI contracts; keep interval flows,
  discrete transfers and stock balances distinct. New molecules or movement
  methods require explicit supported policies and independent examples, not
  another commodity switch or inferred measurement/conversion defaults.
- Only check in work the author would be proud to say they wrote. Review the
  result for correctness, readability and restraint; remove temporary scaffolding,
  dead code and needless duplication. Passing tests alone is not that review.

- Add a table, configuration value or dependency only with a named current
  consumer or a concrete executable baseline use case. A seed row or viewer alone
  does not establish use. Keep future extensions in the plan until justified.
- One current implementation, explicit upgrade paths and preserved business
  meaning (D541). Keep one current application implementation. A change that
  replaces something removes the superseded implementation, in the same change
  by default or in a release it names. Add no permanent compatibility switches,
  aliases, duplicate workflows or speculative support for old interfaces; a
  transition's dual path is temporary and names the release that removes it. An
  earlier version of a versioned financial contract, or a retained earlier
  implementation, stays only when D541 lists it as a supported version, with its
  own checks and a consumer, retained result or recorded fact that needs it.
  Unlisted ones that predate D541 stay on the plan's list until a change of
  their own removes, records or lists them; a change that finds another adds it
  to that list. A breaking change, including one that changes what the
  application makes of stored data, ships its transition: a migration or
  one-time upgrade tool (not conversion in ordinary application execution), its
  prerequisites, affected interfaces, supported starting releases with any
  required intermediate stop, and recovery requirements, recorded in the
  decisions record and the pilot operations guide. A transition that affects stored business data also gets an
  upgrade check on a disposable database populated with synthetic trades and
  history, reconciling positions, cash and valuations against independently
  established expectations. A release that does not support its transition says
  so explicitly, with why and what an installation does instead. Convert stored
  data where the old contract establishes the answer, preserving economic terms,
  identities, effective times, knowledge history and retained results; a
  conversion changes representation, not value, and adds no revision. Otherwise
  refuse, naming what is in the way and how to resolve it. Never invent terms,
  and never require a fictional amendment or rebook for a storage-format change.
  Commands as received, accepted business events, first-outcome receipts
  (D238), audit records and retained results are evidence: they are never
  converted, and once a conversion writes the current terms, code stops deriving
  current terms from the earlier records. Saved presentation state is reset or
  refused, not translated. Business history is data, not legacy: facts,
  revisions and versioned reference data are never removed as superseded, and a
  transition never silently discards facts. Remove a table, value, dependency or
  code path when its last consumer goes. Applied migrations stay the schema
  record.
- Keep the current units, day-count and compounding implementation small and
  project-owned. Add broader conventions only for a supported consumer with
  independent numerical tests. Persist the selected convention and implementation
  version; no blanket financial-library dependency or imported master catalog.

- NEVER ASSUME user intent. NEVER SILENTLY GO TO DEFAULTS. Financial behavior,
  mark interpretation, dependencies and fallback policies must be explicit in
  the selected versioned contract/context; missing, ambiguous or conflicting
  behavior raises a structured error. UI, imports and agents obey the same rule.
- All-in marks have no inferred upstream curve exposure. Spread marks consume
  only explicitly declared dependencies. Never infer a spread from an outright
  mark, switch pricing modes or allocate exposure from mark levels/correlation.
- Risk results come from deterministic base/up/down PV evaluations under shared
  factor scenarios. Identical pinned inputs, models and numerical policy give
  identical outputs; dependencies identify affected work, not exposure amounts.
- Use an unmodified database and public, reproducible dependencies.
- Retain independent, reusable sides and explicit instrument memberships.
- Every financial instrument derives from `Instrument`. Only `FuturesContract`
  and exchange-traded `FuturesOptionInstrument` may be leaf instruments without
  Sides. Every other instrument composes one or more concrete subclasses of the
  abstract `Side`, including retained-program, cash and physical-claim instruments.
  Each Side owns its immutable whole-term parameters, schedule generation or
  exact retained schedule, declared inputs and inherited PV contract. An
  instrument combines explicit signed memberships; Trade applies its external
  typed quantity once. Fixed/floating pricing mechanics are reusable economics,
  not a substitute for concrete asset-specific Side behavior. Retained executable
  programs must execute through a concrete Side implementation, never bypass
  Side with an instrument-level program loop. A shared operating plan produces
  typed quantities/state only; it contains no peer Sides or instrument PV.
  Follow `docs/instrument-contracts.md` and its composition and unit-reuse
  acceptance gates (D417, D516): scalable instruments must mark economic
  parameters with `[EconomicDefinition]` / `[IdentityField]`, deduplicate
  atomically on booking by canonical economic identity with separate per-trade
  `binding_id`s, validate via `InstrumentIdentityMap.Retain`, and share unit and
  immutable Side calculations across books without leaking lifecycle state or
  book authority.
- Apply shocks to immutable market scenarios, never to individual trades.
- Treat pricers as black boxes with declared dependencies and explicit inputs.
- This valuation boundary is non-negotiable: Instruments and Sides resolve their
  prices from the supplied scenario context and implement their inherited PV
  contracts. Risk applies generic market shocks, invokes those contracts and
  buckets the resulting PV differences by the shocked factor/tenor. Never add
  commodity-specific shock handling or assign exposure outside that repricing.
- Quantity scaling is a declared capability, separate from market linearity.
- Futures are baseline products; preserve variation-margin state and outstanding
  exposure separately. A forward valuation alone does not implement futures.
- Core reference relationships use exact-version foreign keys, not free-text
  names or arbitrary JSON relationships. Keep public catalogs synthetic and
  placeholders non-executable; real data has separate usage/redistribution rights.
- UI and agent entry points use the same authorized business operations.
- Model/provider-specific types must not enter domain or calculation contracts.
- Numerical policy, units, model versions and snapshot identity are calculation
  inputs. Missing information must not become a successful default result.
- Historical context carries business/effective time and a resolved knowledge
  cutoff through every business read, join, calculation and agent operation.
  Never silently substitute current data or historical permissions.
  D375 supersedes the former D334 close exception: select the close known in
  force for its session and business day at the explicit cutoff. A later close
  or price must not enter an earlier knowledge view. Current authority still
  applies, and replacing a close does not rewrite retained results.
- Make every write idempotent (D238). Recording a fact that already exists
  (the same business key, value and effective time) is a no-op that returns
  the existing record, never a second row; this covers imports, scrapes,
  collection jobs, closes and retried commands. A retried command carries its
  request id and receives its first outcome. A different value for the same
  business key is a new revision with its own knowledge time, never an
  overwrite. Reads resolve revisions by knowledge time under an explicit
  policy, never by row or insertion order.

## Documentation in every pull request

- Review documentation impact in every PR. Update the relevant Markdown files in
  the same PR as a feature, bug fix, contract, workflow, API, setup or operational
  change. A README entry alone does not replace the owning feature documentation.
- Update `README.md` when capability or user-visible scope changes, the owning
  `docs/*.md` contracts and guides when behavior changes, and `docs/plan.md` when
  work completes or remaining scope changes. Update decisions when a decision
  changes, and verification records only with checks actually performed.
- Search related guides for superseded claims and fix contradictory status,
  limitations, examples and navigation. Preserve dated historical evidence as
  history, clearly distinguished from current behavior.
- Distinguish implemented on the PR branch, merged, deployed and proposed work.
  Label any referenced outstanding PR as pending; on integration reconcile that
  status and remove obsolete blockers. Do not claim qualification from a design.
- The PR description must list documentation updated and the remaining limitations.
  If no documentation changes are needed, explain why in the PR description;
  do not make a token Markdown edit to satisfy the requirement. Reviewers check
  documentation alongside code before merge.
- The Documentation check (D578) enforces the form of this for changes under
  `src/`, `db/`, `web/src/`, `deploy/` or `tools/`: under a `Documentation`
  heading, list the repository paths of the Markdown files the PR updates (each
  must be in its diff) or start a line with `Not applicable:` and the reason,
  and state the remaining limitations under `Remaining work`. It does not judge
  the documentation itself.

## Verification and review

- Use isolated disposable resources and synthetic data. Do not operate on
  existing applications or production when testing.
- Run relevant correctness and integration checks before publishing changes.
- A new or materially changed GUI workflow ships with a short synthetic
  recording (`docs/feature-evidence.md`). Move the browser acceptance flow's
  actions and assertions into `tests/browser/NAME-flow.mjs`, used by both the
  acceptance suite and a recording script `tests/browser/record-NAME.mjs`. The
  Feature video workflow records each flow a pull request adds or edits, and
  every flow when `web/src/` or the recorder changes. Under the PR's "Feature
  evidence" heading, link a Feature video run of the PR's branch and its tested
  revision, or start a line with `Not applicable:` and the reason.
  Backend-only, refactoring and invisible changes need test evidence, not a
  staged UI demo. The Feature evidence check enforces this for changes under
  `web/src/` and confirms a linked run with GitHub.
- PostgreSQL refuses to run as root. Where commands run as root, run database
  checks and recordings in an unprivileged user namespace:
  `unshare --user --map-user=1000 --map-group=1000 -- python3 tools/check_all.py ...`.
- Python adopts the ruff settings in `pyproject.toml` one definition at a time.
  When you add or change a function, method or class, leave that definition
  compliant: run `uv run --locked ruff check <file>` and fix the findings
  reported on its lines, then format it with
  `uv run --locked ruff format --range <start>-<end> <file>`. A class is in
  scope when you add it or change its own statements; changing one method puts
  only that method in scope. Fix module-level findings, such as import order,
  only for the lines you change. A new file must pass
  `uv run --locked ruff check` and `uv run --locked ruff format --check` in
  full. Leave the rest of an existing file as it is, so do not run `--fix` or an
  unranged `ruff format` on it, unless the task is the cleanup itself. Do not
  add `# noqa`, use `--unsafe-fixes` or change the configuration to silence a
  finding without a stated reason.
- A large existing dispatch or entry function is the exception to the
  definition scope. `run_checks` in `tools/check_all.py` and `main` in
  `tools/run_preview.py` change in most feature work, and bringing either into
  compliance at once rewrites thousands of lines under every open branch. In
  these, and in any existing function of more than about 100 lines, fix the
  findings on the lines you add or change and range-format only that block.
  Bringing the whole function into compliance is a cleanup task of its own.
- Type checking with ty follows the same scope. Run
  `uv run --locked ty check --output-format concise <file>` and fix the
  diagnostics reported on the lines of the definition you added or changed; a
  new file must pass in full. A changed signature or return type can break
  callers, so also check the files that use the definition and fix every
  diagnostic your change introduced there. Leave other existing diagnostics
  alone unless the task is the cleanup itself. Do not add `# ty: ignore` or
  `# type: ignore`, widen a type to `Any` or change the configuration to
  silence a diagnostic without a stated reason.
- `--locked` runs the ruff and ty versions pinned in `uv.lock` and fails if the
  lock no longer matches `pyproject.toml`, instead of rewriting it. If `uv` is
  not installed, or the pinned tools cannot be downloaded, do not substitute
  another version or skip the step silently: report that the lint and type
  checks did not run.
- Obtain independent adversarial review for changes involving authorization,
  temporal behavior, async execution, numerical correctness, scenario reuse or
  release/deployment boundaries. Resolve findings before publication.
- Benchmarks must identify workload, unique contracts, scenarios, evaluated work,
  memory and environment. Do not infer performance from trade count alone.
- Document actual capability and remaining work; a design is not evidence that a
  feature is implemented or qualified for production.
