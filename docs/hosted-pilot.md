# Private pilot operations

The hosted mode serves the same business operations as the isolated local preview,
with authenticated human subjects instead of selectable preview personas. It is a
bounded hosted installation with release-specific qualification. This does not
qualify every workflow, installation or workload, or implement a complete
futures lifecycle. During early development its data is disposable
([D541](decisions.md#d541--one-current-implementation-explicit-upgrade-paths-and-preserved-business-meaning)):
a release that declares its transition unsupported may reset and reseed it.

## Verified release baseline

On 2026-11-28, the production installation was verified at release
[`ecac5a38fd48c01bb938a12a22a060e366400a0e`](https://github.com/trustygenius/leanetrm/releases/tag/deploy-ecac5a38fd48c01bb938a12a22a060e366400a0e),
with stock PostgreSQL 19.0 and all 416 migrations through
`0416_postgresql19_continuity.sql`. The API, risk worker and scheduler use the
same release image. Its [full CI run](https://github.com/trustygenius/leanetrm/actions/runs/46183298382)
passed all twenty verification groups and the aggregate release gate. The
controlled 18.7-to-19.0 upgrade verified retained data and commit-time continuity,
deployment recovery and authenticated/public route behavior; the previous cluster
and a verified backup were retained. See the [upgrade contract](postgresql-upgrade.md)
for the required evidence and admission rules.

This is a dated deployment observation, not a claim that production follows every
master commit automatically. At the 2026-11-28 documentation audit, committed master
`132ba27006d6f2d9a64cc0f0b0a0bda6ec1375df` additionally contained D470 running gas
amendments and D471 billing across bindings, with migrations
`0417_gas_revision_bindings.sql` and `0418_gas_billing_bindings.sql`; those were
not installed in this production baseline. Issue-report operations are present
in the release, but its external tracker connection was not configured. The automatic deployment
timer was inactive at verification. Other installations must verify their own
release, migrations and enabled configuration.

## Release and initialization

Build the locked managed API and browser assets from the reviewed tree. Package
only published assemblies and built web assets. `deploy/Dockerfile` uses a pinned
public .NET runtime image; `deploy/compose.yaml` uses a pinned stock PostgreSQL
image with checksums, SCRAM credentials, UTC and commit timestamp tracking enabled.
The database and collector publish no host ports. The API publishes one listener
bound only to an explicitly supplied private gateway address. Its host ingress
filter admits only the configured gateway peer before Docker forwarding; the
collector uses a separate outbound network. No Swarm scheduling state is required.

Prepare a fresh installation with `tools/provision_hosted.py`, supplying the exact
HTTPS origin, installation UUID, qualified container tzdb release and a new private
output directory. To publish the supplied UTC, PJM and ERCOT clocks, also supply
`--clock-from` and exclusive `--clock-to` dates, the qualified `--dotnet` runtime
and `--api` assembly. The managed renderer verifies the named source release and
captures that explicit coverage before the reference revision is sealed. Without
that selection, the initial units-only revision contains no clocks. A collection
installation requires clock publication. An optional private collection contract supplies exact source
memberships, units, clocks, request rates and explicit job switches. No sources,
credentials or real prices are included in the public repository. The prepared
SQL refuses an existing tenant/catalog and creates no trades or observations.
Inspect the prepared seed before applying migrations and seed to the new database.
Keep the single-use owner invitation private; it expires after 24 hours. Its claimant
chooses their login, display name and password. A GET does not consume an invitation.

Provision distinct non-owner runtime/authenticator logins and a collector login
that belongs only to `openetrm_collector`. Connection strings, the installation
certificate for encrypting data-protection keys, provider credentials and manifests
live outside web assets and source control. Mount private files read-only; the API
may write only its retained state directory. Preserve installation identity and
protection keys across releases. User disablement and credential changes revoke
sessions; re-enabling an account does not restore its old cookies. Account creation
and password-reset invitations are initially operator-provisioned; hosted persona
switching and the preview account-create operation are disabled.

For installations that do not use GSSAPI, state `GSS Encryption Mode=Disable`
explicitly in each private Npgsql connection file. Keep its selected `SSL Mode`,
certificate, login, credentials and connection budgets unchanged. Npgsql 10
otherwise probes for GSSAPI by default and can print a missing
`libgssapi_krb5.so.2` message before falling back. Its
[documented configuration](https://www.npgsql.org/doc/security.html#gss-session-encryption-gss-api)
avoids that probe without adding an unused Kerberos package. Do not overwrite an
installation's explicit GSSAPI policy. Existing files need an operator change
with their ownership, private permissions and rollback copy preserved; running
data sources adopt the change on their next process start.

Run owned synthetic HTTP/browser checks and the full verification runner before
release. On the deployment host, run `python3 tools/check_deployment.py` to validate
the rendered Compose mounts and network boundaries without starting containers. Review the rendered gateway configuration, exact private upstream, image
identity, database role ownership and exact trusted proxy network. Test nginx syntax
before a graceful reload. The gateway overwrites forwarding headers; only the
explicit trusted proxy network may supply them. Proxy-network membership is not an
authenticated application identity. Route an exact hostname and maintain a valid
certificate plus a renewal reload hook. Do not expose the synthetic persona mode.

### Regional closes (D334, migration 0202)

Migration 0376 instead requires the complete
[runtime-context reset and reseed](ephemeral-context-cutover.md#operator-reset-and-reseed).
The older regional-close cleanup below is not a substitute for that cutover.

Migration 0202 refuses to run while any market close or pilot close profile
exists: existing closes are retired, not mapped. Before the release, stop the
deploy timer, clear the pilot's market closes and every record that refers to
them (pins, members, receipts, close-risk and pilot profiles, runs and reports),
apply the migration, then reseed: publish the deployment's close sessions, grant
each recorder their sessions, record the seeded closes through the new rules and
record each person's session choice.

### Removed compatibility entry points

Under D541, routes, request forms and database
functions kept for earlier clients, and configuration versions kept for existing
installations, are removed. Each removal below breaks an integration that still
uses what it removes. None adds a required stop: its migration applies in
sequence after the earlier ones once its named prerequisite holds. After the
migration, the installed API and workers serve on the upgraded schema until the
release's own images replace them (see [Automated release
distribution](#automated-release-distribution)). An entry names the earlier
releases whose images still call what it drops or no longer lets them call;
those calls fail in that interval. What was recorded through a removed entry
point stays as recorded. Checking out an earlier release tag does not restore a
dropped function or a revoked right; to return to an earlier release, restore
the backup taken before the upgrade.

- **Direct futures-option events (migration 0493).** `POST /api/options/exercise`,
  `options/assignment`, `options/instruction` and `options/expiry`, which only
  refused, are removed. Migration 0493 drops `security.record_futures_option_event`
  and `security.process_futures_option_expiry`, which have had no runtime grant
  since migration 0262, and `options/status` reports booking operations only.
  Record exercise, assignment, instructions and expiry as Lifecycle actions.
  Prerequisite: none.
- **Direct swap settlement writes.** `POST /api/swaps/settlement/determine`,
  `swaps/settlement/payment` and `swaps/settlement/net`, which only refused, are
  removed; `swaps/settlement/status` remains. Record determinations, payments and
  net settlements as Lifecycle actions. No migration. Prerequisite: none.
- **Per-question history choice and `turns_v22` (migration 0494).** An ask
  carrying `searchHistory` is refused as malformed and writes nothing. The
  migration drops the `assistant.ask_turn` overload that accepted the field, and
  turns run only under `turns_v23`. An API from a release that carries migration
  0340 but not 0365 asks under `turns_v22`; one that carries 0365 but not 0375
  sends every ask, and one that carries 0375 but not 0494 an ask carrying the
  field, through the dropped overload. Those asks fail while such an API serves
  on the upgraded schema. Prerequisite: no `turns_v22` turn is queued, running
  or cancelling. The migration refuses until then; starting the installed
  release once and stopping it ends such turns as interrupted.
- **Single-page assistant prompts, flat `page_report` and `turns_v23` (migration 0528, D562).**
  Asks require the canonical composite `pageReport`
  (`{"panels":[...],"focusedPanelId":"..."}`, 1–6 panels, ≤ 12,288 bytes in
  PostgreSQL `jsonb::text` form) and run only under `turns_v24`. Legacy flat
  `{"page","selection"}` reports are refused with `page_report_invalid` (HTTP
  422), and docks whose open mounted panels' combined prompt lengths exceed
  18,000 characters are refused atomically with `panel_prompt_budget_exceeded`
  (HTTP 409). Tool inputs require explicit `panelId` (`string | null`) on
  `read_current_page`, `read_page_digest` and `discover_page_operations`.
  Migration `0528` backfills `assistant.turn_prompt_pins` into
  `assistant.turn_instruction_pins`, installs `assistant.prompt_panel_scopes`
  and `pg_dump`-safe `scope_check` triggers, and drops
  `assistant.turn_prompt_pins`, `assistant.is_prompt_page(text)`,
  `assistant.pin_page_prompt()`, `assistant.start_turn_with_page_prompt(uuid,bytea)`
  and `assistant.start_turn_without_page_settings(uuid,bytea)`. Finished
  `turns_v22` and `turns_v23` turns, prompt/setting versions and command
  receipts stay as recorded without conversion. Any API or worker from a release
  carrying `turns_v23` (before `0528`) will fail asks and `start_turn` while
  serving on the upgraded schema; deploy matching `turns_v24` API, worker and
  browser assets together. Prerequisite: no non-`turns_v24` turn is `queued`,
  `running` or `cancel_requested`. The migration refuses with SQLSTATE `55000`
  until then; starting the installed release once and stopping it ends
  unfinished earlier-runtime turns as `interrupted`. Recovery: take a verified
  backup before applying `0528`; returning to an earlier release requires
  restoring that pre-upgrade backup.
- **Agent-version save without an operating role (migration 0495).**
  `POST /api/settings/ai/agents/save` and the original
  `assistant.save_agent_version` signature are removed. Save through
  `POST /api/settings/ai/agents/save-operating-role`, naming the operating role;
  `none` saves what the removed route saved. The assistant no longer proposes an
  agent-version save, and authorizing such a proposal recorded before the upgrade
  is refused as unavailable. An API from a release that carries migration 0121
  but not 0495 saves an agent version without an operating role through the
  dropped signature, so that save fails while such an API serves on the upgraded
  schema. Prerequisite: none; authorize first any pending proposal to save an
  agent version that should still apply.
- **Futures commands without execution brokers (migration 0496).** A futures
  booking or amendment, or a futures-option booking, that names no clearing
  broker is refused with `execution_brokers`, a retry included. The migration
  drops the signatures that replayed commands accepted before brokers were
  required, and their admission check. Revisions recorded without brokers stay
  as recorded. An API from a release before the one that first carries migration
  0496 sends a futures command naming no clearing broker, as every command did
  before D494, to the dropped signatures; that command fails while such an API
  serves on the upgraded schema. Prerequisite: none. A command first sent before
  brokers were required no longer returns its first outcome on retry: without
  brokers it is refused, and with them it conflicts with its receipt. Its sender
  reads that outcome with `futures/status` or `options/status`.
- **Risk job list without a convention filter (migration 0497).** The migration
  drops the one-argument `risk.list`, kept beside the filtered list since
  migration 0074; every job list names its convention filter, NULL for all
  conventions. An API from a release that carries migration 0073 but not 0080
  lists futures risk jobs (`GET /api/futures/risk/jobs`) through it, so that
  list fails while such an API serves on the upgraded schema. No API since the
  release that first carries migration 0080 calls it. Prerequisite: none.
- **Worker claims that name no operations (migration 0498).** The migration
  drops the two `automation.claim_next` signatures that named no operation
  list: the readiness-only claim and the claim taking a pilot flag. Every claim
  names the operations its worker supports. A worker from a release that
  carries migration 0035 but not 0094 claims through them, so its claims fail
  while it runs on the upgraded schema. No worker since the release that first
  carries migration 0094 calls them. Prerequisite: none.
- **Tool steps recorded without the walkthrough check (migration 0500).** The
  migration revokes the application's right to call the nine-argument
  `assistant.record_tool_step` directly. Every tool step is recorded through the
  ten-argument entry point, which checks a walkthrough's presentation plan and
  runs the nine-argument recorder with its owner's rights; recorded steps are
  unchanged. An API from a release that carries migration 0086 but not 0195
  calls the nine-argument function directly to record its tool steps, so those
  steps fail while such an API serves on the upgraded schema. No API since the
  release that first carries migration 0195 calls it. Prerequisite: none.
- **Blotter reads that name no booking catalog.** `POST /api/trading/workspace`,
  `trading/workspace/stream`, the asynchronous `trading.workspace.v1` read and the
  page assistant's `trading.workspace_v1` operation refuse a request that names no
  `bookingCatalog`, or names it null, with `blotter_view`, as they refuse an
  unknown catalog; the asynchronous read refuses it when it is submitted. The
  assistant's operation contract lists the catalog as required, with its two
  values. Name `priced_contracts` for the priced booking catalog that an omitted
  one returned, or `directory` for the booking directory alone. No migration. A
  page served by one of the eight releases from
  `deploy-5089a428a56a18d39b7e1cf90a9258b4936bbfb6` to
  `deploy-4e42ed9b220c6165fb235ada3121826f83836ae5` reads the Blotter without
  naming a catalog; if such a page is still open when the upgraded API starts,
  its Blotter reads are refused until it is reloaded. Every later page names one.
  Prerequisite: none.
- **Process limits version 1.** The API refuses to start when `host.json`
  selects `bounded_process_limits_v1`, which named no recipe preview budget, or
  names no `previewRecipeSampleReferences`. Select `bounded_process_limits_v2`
  and name `previewRecipeSampleReferences`; naming the engine policy's maximum,
  50,000 sample references, keeps the allowance version 1 applied, under a new
  `PROCESS_LIMITS` digest. No migration, and the gateway needs no change, since
  no time limit changes. Prerequisite: `host.json` selects version 2 when the
  head's candidate starts. A candidate that finds version 1 exits during startup,
  and the deployer quarantines that head while the earlier image keeps serving.
  Change the file with `openetrm-deployment.timer` stopped and no poll running,
  as step 1 of [Hosted capacity](#hosted-capacity-d458) stops it, and start the
  timer again only once the site serves under the new file and its recorded
  hash: a poll that finds the file changed before its hash is recorded
  quarantines the head it found.
  - Every release from `deploy-440a45451b2556872d2c3b1043d18f21a6d7c011` on
    accepts version 2. Under one of them, install the changed file as step 4.2
    of Hosted capacity installs changed limits, with that step's check and way
    back: install `host.json`, record `hostConfigurationSha256` and restart the
    API.
  - The 91 releases from `deploy-ac688dd8e6c3df7d88f7dd53c1a90d05cd29593b` to
    `deploy-7f202f1effe6ff95cc03cff8a483d21bf98d27c2` accept only version 1.
    Under one of them the host configuration changes last, as for the [page
    assistant](#page-assistant)'s key files. First bring the recorded baseline up
    to the head's release, its schema window included, as "Will the updater
    deploy this head?" under Hosted capacity describes. Then, once the earlier
    API has started for the last time, install the version 2 `host.json`, record
    its hash and deploy the head at once with one poll, as Hosted capacity step 3
    does. Keep the version 1 file and its hash: if the earlier API restarts
    before the head serves, or to return to the earlier image, restore both
    first.
  - Earlier releases name no process limits. Their upgrade goes through the
    [operating configuration transition](#operating-configuration-transition-d302),
    whose target `host.json` states version 2 limits.
- **Surface fits that name no volatility bump basis.**
  `POST /api/vol-surfaces/fit` refuses a sensitivity selection that names no
  `volatilityBumpBasis`, or names it null, with `option_sensitivity_policy`, as
  an options strategy analysis already does; it no longer reads the omission as
  `absolute`. Name the basis of the surface definition's active default shock, as
  the page's offered selection does. No migration. A page served by a release
  before `deploy-1baf34831ac9eb30183fb621b0401ead8233e5b0` sends no basis; if such
  a page is still open when the upgraded API starts, its fits are refused until it
  is reloaded, and a fit it kept unconfirmed is refused when retried. Every later
  page names one. Fits admitted and surfaces stored without a basis are unchanged
  and are still read as computed under the absolute basis. Prerequisite: none.
- **Preference saves in an earlier form (migration 0502).**
  `POST /api/settings/preferences` refuses, with `user_preferences_input`, a save
  that names no `contractDisplay` or no `assistantSearchHistory`, or that collapses
  a group the sidebar no longer has (`operations`, `settings` or `admin`). A save
  may now collapse every current sidebar group; Risk, Scheduling, Settlements,
  Reference Data and Administration were refused before. A page served by a
  release before `deploy-36f17562276ad9efe2ab757226995ba01894b48c` saves
  preferences without the history search choice, so its saves are refused once
  the migration applies, until the page is reloaded from a later release. A save
  first sent before the upgrade replays its first outcome when retried, and
  recorded versions are unchanged. A page now reads a saved profile only in the
  current form: it starts a profile saved in an earlier form from new
  preferences, says so, and saves nothing until a time zone is chosen and saved
  in Profile. Prerequisite: none.
- **Risk requests and saved risk definitions that omit the option volatility
  dynamics (migration 0503).** Where the risk catalog offers
  `volatilityDynamicsChoices`, `POST /api/portfolio/risk`,
  `portfolio/risk/jobs`, `/api/v1/risk/calculate` and `/api/v1/risk/jobs` refuse
  a sensitivity or joint request that names no `volatilityDynamics` with
  `vol_dynamics`, instead of valuing it under sticky strike; elsewhere they
  refuse a stated one with `vol_dynamics_policy`. Parametric, historical and
  Monte Carlo requests still take none: their results name `sticky_strike_v1`
  wherever the choice would apply, and results whose books hold listed options
  at held volatilities beside ATM-bound curves no longer name it, in any method;
  values are unchanged. Under `vol_surface_bound_v1`,
  `POST /api/portfolio/pnl/run` refuses the option volatility attribution without
  `volatilityDynamics` with `vol_dynamics` instead of `pnl_context`. The
  price-only attribution still runs without it under either pricing, and its
  report now names `sticky_strike_v1` and the sticky-strike measures wherever
  the choice would apply to its opening holdings, including books whose only
  surface use is ATM-bound curves under held implied volatility pricing, with
  unchanged values.
  `POST /api/risk/definitions` refuses a save that names none; a save first sent
  before the upgrade returns its first outcome when retried. The migration
  records `sticky_strike_v1` on every saved definition version, which is how
  their runs were valued, and keeps their names, presets, books, sizes and save
  outcomes as recorded. The Risk page and the saved-definition form start the
  choice at Sticky strike (v1). An API from a release that carries migration
  0140 but not 0503 records a definition version without the choice, which the
  upgraded schema refuses, so its saves fail while it serves on the upgraded
  schema, and a page it served saves definitions without the choice, so those
  saves are refused until the page is reloaded from a later release. Risk jobs
  are unchanged: each keeps the engine fingerprint that admitted it, so only
  workers of the release that queued it run it. Prerequisite: let the portfolio
  risk jobs the installed release queued finish before the cutover, as the
  [coordinated cutover](#optional-retained-risk-workers) drains admitted work.
  A job still queued after it stays queued until it is cancelled; queue it
  again from this release.
- **Persisted `deterministic_binary64_v1` risk receipts and numerical policy
  (migration 0524, merged PR #538).**
  Migration `0524_binary64_risk_receipts_and_policy.sql` is an additive schema
  transition on `risk.jobs` guarded by `p48a_receipt_upgrade` across its five
  predecessor risk helpers (`risk.guard_inputs`, `risk.submit`,
  `risk.finish_inline_report`, `risk.summary_inline_report`, `risk.read`) using
  locale-independent `C`-collation ACL comparisons.
  Pre-existing `risk.jobs` rows receive `numerical_policy =
  'exact_rational_portfolio_repricing_v1'` and `binary64_receipt = NULL` without
  rewriting any retained result, request, or receipt; `numerical_policy` is
  immutable after admission and `binary64_receipt` is write-once on completion.
  Exact-rational portfolio repricing remains the default on
  `/api/portfolio/risk/catalog`, while `deterministic_binary64_v1` is explicit
  opt-in only for static curve-bump `books` runs over supported instruments and
  refuses unsupported modes or instruments with `unsupported_numerical_policy`.
  Prerequisite: none (no required intermediate stop). An installed API or worker
  from before migration 0524 continues running exact-rational jobs on the
  upgraded schema until cutover; queued jobs retain their engine fingerprint, so
  only matching-release workers claim `deterministic_binary64_v1` runs. To return
  to an earlier release after applying migration 0524, restore the pre-upgrade
  backup. The hosted gateway template (`deploy/nginx.conf.template`) adds
  matching `6m` (`6144 KiB`) and `12m` (`12288 KiB`) body limits and JSON `413`
  responses for `POST /api/market-data/curve-grids` and
  `POST /api/market-data/curve-grid-slabs`; re-render the gateway configuration
  when deploying curve-grid write routes.
- **Dated cash FX requests that select no supported numerical policy (D648,
  pending on branch `public/fx-numerical-policy`).**
  `POST /api/fx/dated-cash` requires `numericalPolicy`: a request that leaves it
  out or names it null is refused as malformed (`request_format`, HTTP 400), and
  before projecting anything a request that names any other policy than
  `fx_reporting_leaf_half_even_18_v1`, blank included, is refused with
  `fx_numeric_policy` (HTTP 422). It no longer projects a request that names
  none under that policy. A request that names an unsupported policy was
  answered with HTTP 200, each translated item unavailable, or in full when no
  item needed translating; it is now refused. Name the policy the FX workspace
  read states (`policies.numerical`), as the **Markets → FX markets** page does.
  No migration and nothing stored: dated cash is a read. Every version of the
  page names the policy, so no open page is refused. Prerequisite: none.
- **FX money conversions that select no supported numerical policy (D648,
  pending on branch `public/fx-numerical-policy`).**
  Before reading anything, `POST /api/fx/tables/convert` refuses with
  `fx_numeric_policy` (HTTP 422) a money conversion (`amount`) that names no
  `numericalPolicy`, names it null or blank, or names any other policy than
  `fx_reporting_leaf_half_even_18_v1`; a value that is not a string is refused
  as malformed (`request_format`, HTTP 400). It no longer translates money under
  that policy unnamed, and a converted result now states `numericalPolicy`. A
  unit price conversion (`price`) is exact and takes no policy; one that names a
  policy is refused with `fx_convert_input`. Name the policy the FX workspace
  read states (`policies.numerical`) on money conversions only, as the
  **Markets → FX markets** page now does. The API and page ship in the same
  release image. A page loaded before the upgrade names no policy: if it is
  still open when the upgraded API starts, its money conversions are refused
  until it is reloaded, and its price conversions continue. After a return to
  an earlier release, a page loaded from this one sends a field the earlier API
  does not accept, so its money conversions are refused as malformed until it is
  reloaded. No migration and nothing stored: conversion is a read.
  Prerequisite: none.
- **FX calculator currencies not defined in the table's reference data (D648,
  pending on branch `public/fx-numerical-policy`).** `POST /api/fx/tables/convert`,
  `POST /api/fx/tables/paths` and `POST /api/fx/dated-cash` refuse with
  `fx_currency` (HTTP 422) any currency code, leg or path currency the selected
  table revision's reference revision does not define, by exact code. An
  undefined code converted to itself used to return the amount at a rate of one,
  one undefined side was answered as having no path, and a dated cash item in an
  undefined code was reported as unavailable. Send codes the selected table's
  reference revision defines; the page offers the FX workspace read's
  currencies, which are those codes for a table on the workspace's reference
  revision. No migration and nothing stored. Prerequisite:
  none.

### ISO FTR / CRR / TCR / TCC obligations (D561, migration 0527)

Migration [0527_iso_ftr_obligations.sql](../db/migrations/0527_iso_ftr_obligations.sql)
adds Slice 2 ISO FTR/CRR/TCR/TCC obligation persistence and applies directly
after `0526_bounded_trading_visibility_and_lifecycle_auth.sql` with no intermediate stop and zero
conversion or rewrite of existing trades, positions, market data, closes or
retained results. Prerequisites: schema through `0526`, a verified pre-upgrade
backup, and matching API, risk-worker and browser release artifacts (the
migration registers `blotter_new_ftr` and `blotter_iso_ftr` in
`assistant.is_prompt_page(text)`, subsequently carried into
`assistant.prompt_panel_scopes` by migration `0528`).

- **Affected interfaces:** adds 15 `openetrm_security_owner` append-only tables
  with `FORCE ROW LEVEL SECURITY` (`private_storage`), 14 runtime-only
  `SECURITY DEFINER` RPCs (revoked from `PUBLIC` and `openetrm_risk_worker`), 3
  risk-worker-admitted read RPCs (`iso_ftr_position_scope`,
  `read_iso_ftr_positions`, `read_iso_ftr_node_evidence`), 3 owner-only internal
  helpers, `/api/iso/ftr/*` HTTP routes, and Blotter / New trade / Award intake
  / Account funding presentation views.
- **Gateway body limits:** re-render `deploy/nginx.conf.template` via
  `tools/gateway_configuration.py`, validate with `nginx -t`, install and reload
  nginx so `/api/iso/ftr/awards/import`, `/api/iso/ftr/awards/book` and
  `/api/iso/ftr/funding-factors/record` (plus their `/examples/exchange/`
  counterparts) accept up to 4 MiB alongside Slice 1's 4 MiB ISO import routes
  (`/api/iso/lmp/import`, `/api/iso/auctions/clearing-prices/import`,
  `/api/iso/nodes/save`). An earlier rendered gateway refuses bodies over 32 KiB
  with nginx's own 413.
- **Upgrade rehearsal and recovery:** `python3 tools/check_iso_ftr.py --pg-bin
  <PG_BIN>` verifies a populated `0526 -> 0527` upgrade, all 15 RLS-enforced
  tables, the 14/3/3 RPC privilege split and untouched D542 trade-ledger
  invariants on a disposable PostgreSQL cluster; `tools/run_preview.py
  --iso-ftr-check --browser-check` exercises live API, generic `RiskEngine`
  async worker parity, funding from certified DA LMPs, D375 historical cutoffs
  and Chrome UI flows. Returning to a pre-0527 release requires restoring the
  backup taken before the upgrade.

### ISO FTR / CRR options, ARRs, bid staging and ISO credit (D567, migration 0533, merged PR #548)

Migration [0533_iso_ftr_options_arrs_bids_credit.sql](../db/migrations/0533_iso_ftr_options_arrs_bids_credit.sql)
adds Slice 3 persistence and applies directly after `0532_crude_parcel_freight_corrections.sql`
with no intermediate stop and zero conversion or rewrite of existing trades,
positions, market data, closes or retained results. Prerequisites: schema
through `0532`, a verified pre-upgrade backup, and matching API, risk-worker and
browser release artifacts.

- **Affected interfaces:** adds 12 `openetrm_security_owner` append-only tables
  with `FORCE ROW LEVEL SECURITY` (`private_storage`), 8 runtime-only
  `SECURITY DEFINER` RPCs (revoked from `PUBLIC` and `openetrm_risk_worker`), 6
  risk-worker-admitted read RPCs (`iso_ftr_option_position_scope`,
  `read_iso_ftr_option_positions`, `read_iso_ftr_option_evidence`,
  `iso_arr_position_scope`, `read_iso_arr_positions`,
  `read_iso_arr_clearing_evidence`), `/api/iso/ftr/{options,arrs,bids,credit}/*`
  routes, `IsoPjmFtrCredit` / `IsoErcotCrrCredit` in `Risk → Margin`, and
  Blotter / New trade / Bid portfolios / ARRs & conversions / FTR options &
  ERCOT §7.9.1.2 presentation views.
- **Gateway body limits:** re-render `deploy/nginx.conf.template` via
  `tools/gateway_configuration.py`, validate with `nginx -t`, install and reload
  nginx so `/api/iso/ftr/bids/save` and
  `/api/iso/ftr/options/determinants/record` accept up to 4 MiB alongside the
  Slice 1–2 ISO intake routes. An earlier rendered gateway refuses payloads over
  32 KiB with HTTP 413.
- **Upgrade rehearsal and recovery:** `python3 tools/check_iso_ftr_slice3.py
  --pg-bin <PG_BIN>` verifies a populated `0532 -> 0533` upgrade, all 12
  RLS-enforced tables, the 8/6 RPC privilege split and untouched D542
  trade-ledger invariants on a disposable PostgreSQL cluster;
  `tools/run_preview.py --iso-ftr-slice3-check --browser-check` exercises live
  API, Bachelier positive Gamma & durable worker parity, ERCOT §7.9.1.2 RN
  derating, atomic ARR self-schedule conversion & D375 replay, merit-order bid
  reconciliation, `Risk → Margin` ISO credit estimates and Chrome UI flows.
  Returning to a pre-0533 release requires restoring the backup taken before the
  upgrade.

### Issue report policy saves and local workspace storage (D568, migration 0534)

`POST /api/settings/issue-reports` now
requires `destination` (`null` when `mode` is `disabled`; `local_database` or
`public_repository` when `mode` is `review_required` or `automatic`) and
replaces the four-argument `assistant.save_issue_report_policy` signature
with its five-argument signature. `assistant.request_issue_report` replaces
its five-argument signature with its seven-argument signature carrying
server-verified assistant review provenance. Migration `0534` converts
existing `review_required` rows in `assistant.issue_report_policy_versions`
to `destination = 'public_repository'` without adding a revision, preserves
pre-0534 `assistant.issue_report_policy_commands` receipts unmodified as
received evidence (retrying a pre-0534 policy save request ID now refuses
without a destination or conflicts with the original receipt if given one;
read current policy via `GET /api/settings/issue-reports`), and records
`destination = 'public_repository'` and `submitted_by = 'human'` on existing
`assistant.issue_reports` rows while keeping every report's identity, text,
state, attempts and links unchanged. An API from a release carrying migration
`0414` but not `0534` calls the dropped signatures, so issue-report policy
saves and new submissions fail while such an API serves on the upgraded
schema, and a browser page served before this release sends no `destination`
until reloaded. Prerequisite: none; restore the pre-upgrade backup to return
to an earlier release.

### ISO Virtuals & Convergence Bids (D574, migration 0538)

Migration [0538_iso_virtuals_and_utc.sql](../db/migrations/0538_iso_virtuals_and_utc.sql)
(`-- module: power`) adds Slice 4 daily operating-day ISO virtual and
convergence bid persistence and applies directly after
`0537_crude_parcels_assistant_page.sql` with no intermediate stop
and zero conversion or rewrite of existing trades, positions, market data,
closes or retained results. Prerequisites: schema through `0537`, a verified
pre-upgrade backup, and matching API, risk-worker and browser release
artifacts.

- **Affected interfaces:** adds 10 `openetrm_security_owner` append-only tables
  with `FORCE ROW LEVEL SECURITY` (`private_storage`), 8 runtime-only
  `SECURITY DEFINER` RPCs (revoked from `PUBLIC` and `openetrm_risk_worker`), 3
  risk-worker-admitted read RPCs (`iso_virtual_position_scope`,
  `read_iso_virtual_positions`, `read_iso_virtual_evidence`),
  `/api/iso/virtuals/*` routes, and Blotter (`VIRTUAL` pill, `ISO virtual DART
  P&L` tile, docked 23h–25h matrix) plus **Virtuals & UTC** and **Virtual award
  intake** presentation tabs.
- **Gateway body limits:** re-render `deploy/nginx.conf.template` via
  `tools/gateway_configuration.py`, validate with `nginx -t`, install and reload
  nginx so `/api/iso/virtuals/awards/import` and `/api/iso/virtuals/awards/book`
  (plus their `/examples/exchange/` counterparts) accept up to 4 MiB alongside
  the Slice 1–3 ISO intake routes. An earlier rendered gateway refuses payloads
  over 32 KiB with HTTP 413.
- **Upgrade rehearsal and recovery:** `python3 tools/check_iso_virtuals.py
  --pg-bin <PG_BIN>` verifies a populated `0537 -> 0538` upgrade, all 10
  RLS-enforced tables, the 8/3 RPC privilege split and untouched D542
  trade-ledger invariants on a disposable PostgreSQL cluster;
  `tools/run_preview.py --iso-virtuals-check --browser-check` exercises live
  API, 23h/24h/25h DST + fixed-EST MISO, 12×5m == 60m RT LMP equivalence &
  conflict refusal, ERCOT 4×15m SPP, CAISO 4×15m FMM, PJM UTC congestion vs.
  +loss generic `RiskEngine` & durable worker parity, uniform `DART = DA - RT`
  cancellation, CSV/JSON intake, immutable DART determinations, D375 cutoff
  isolation and Chrome UI flows. Returning to a pre-0538 release requires
  restoring the backup taken before the upgrade.

### Remittance instructions on counterparty documents (D603, migrations 0547–0548)

Migrations [0547_settlement_remittance_instructions.sql](../db/migrations/0547_settlement_remittance_instructions.sql)
(`-- module: core`) and [0548_gas_document_remittance.sql](../db/migrations/0548_gas_document_remittance.sql)
(`-- module: gas`) apply together, directly after
`0546_iso_component_collection.sql`, with no intermediate stop, and convert no
stored data. Prerequisites: a verified
pre-upgrade backup and matching API and browser release artifacts.

- **Breaking change for issuing.** From this release, issuing a counterparty
  document is refused with `settlement_remittance_required` until the legal entity
  has approved remittance instructions in force for the document's currency.
  Before issuing again, grant the opt-in `remittance_administrator` role to two
  people in Users & access; one proposes the instructions under Reference Data →
  Parties → Remittance instructions and the other approves them. The role is
  granted to no one by the migration, and agents and scheduled runs cannot propose
  or approve.
- **Documents already issued** keep `counterparty_document_layout_v1`, their digest
  and no instructions. They are retained evidence, read and printed exactly as
  issued, with `remittance` null in the document read. New documents are
  `counterparty_document_layout_v2`.
- **Affected interfaces:** adds `/api/desk/remittance-instructions`,
  `/api/desk/remittance-instructions/decision` and
  `/api/desk/remittance-instructions/read`, the `remittance` member of the
  document preview and read models, and the permission `ManageRemittanceDetails`.
  `settlement_data.counterparty_document_digest` gains a remittance argument and
  its layout v1 signature is removed. An API from an earlier release calls the
  removed signature, so issuing fails while it serves on the upgraded schema.
- **Recovery:** returning to an earlier release requires restoring the backup taken
  before the upgrade.

### Document register and the scan gate (D607, migration 0555; merged, not yet released)

This change is implemented on its pull request branch and is not merged or released. When it is,
an installation deploys the malware scanner before it upgrades: from that
release every upload to the content store, the agreement PDF included, is
refused until the scanner answers. See the
[document register](document-register.md#upgrade).

- **Prerequisite:** the `scanner` service and its two networks from
  `deploy/compose.yaml`, with `documentScanner` set to `scanner:3310` in the
  hosted configuration. The scanner fetches its own signature updates and needs
  that outbound route or a mirror. It has no other route, no credentials and no
  access to the database.
- **Capacity:** allow the scanner up to 3 GiB of memory beside the API and the
  database; it used about 1.04 GiB at rest in one measurement.
- **Gateway body limits:** re-render `deploy/nginx.conf.template` for the
  12 MiB limit of `/api/documents/file`.
- **Affected interfaces:** `POST /api/desk/agreement` (scan gate),
  `POST /api/desk/directory` (`has_file` for every reader; a filename only for
  `ReadAgreementDocuments`; no digest), `POST /api/desk/document` (removed;
  use `POST /api/documents/download`), and the role catalogue
  (`contracts_officer` and `trade_confirmations` gain permissions; the opt-in
  **Term sheets** role is added).
- **Stored data:** unchanged. Agreement files stored earlier show "Not
  scanned" until first downloaded.
- **Not yet stated:** supported starting releases and recovery steps, and the
  scanner service has not been run through the release tooling.

### Translated P&L result shape (D608)

Implemented and merged. No migration, no stored business-data change and no required stop.

- **Affected interface.** The `reportingCurrency` part of a Trading P&L result
  (`POST /api/portfolio/pnl/run`, and the same result when saved) within report
  format `trading_pnl_report_v2`. It adds `policy`, `openingFxCorrection` on the
  result and on each holding, `commissions` on each holding,
  `unconvertedPriorFlows` and `sourceState` on each diagnostic. Each fee-bridge row
  states the `fx_commission_unpaid_paid_bridge_v2` lines, with paid balances in
  a separate `paid` part that has its own `paidErrorCode` and `paidDetail`. An
  integration reading the earlier fee-bridge members `openingPaid`,
  `restatedOpeningPaid` or `closingPaid` must read the new shape.
- **Saved reports.** A saved report is a retained result and is not converted.
  One saved before this release keeps its stored figures and still opens. Where
  it holds fee balances under the earlier bridge, the page states that they were
  translated by an earlier method and does not lay them out; run the report again
  for the current lines. Its other figures show as saved.
- **Behavior.** A restated report no longer needs FX rates for cash older than
  its opening. An as-known report lists earlier cash for which neither cutoff
  could read a rate from the same source, instead of withholding the holding.
  A report whose fee rounding line exceeds what rounding can produce is refused
  with `fx_commission_bridge`; report that as a defect. The page names each rate
  the report could not read by currency, use, date and knowledge cutoff with a
  plain reason, opens results that hold applied rates, and shows translated
  commission payments beside P&L for the result and for each holding.
- **Recovery.** Nothing beyond the ordinary release backup; the change writes no
  business data.

### Real-time held marks and stated delivery settlement coverage (D638, D639, migration 0559)

Implemented on branch `fix/power-daily-peak-window`, pending review and merge.
No stored business-data change and no required stop.

- **Migration.** `0559_power_held_mark_settlement.sql` extends the power
  publication guards and the actual-only prefix guard. It verifies the digest of
  each function it replaces and stops, changing nothing, if one differs. Drain
  preview admission before applying it, as for other schema changes.
- **Affected interface.** `POST /api/power/settlement` requires `coverage`:
  `complete_operating_day_v1` for the earlier behavior, or
  `collected_intervals_v1` to settle only the intervals the request names. A
  request without it is refused. The response adds a `coverage` part.
- **Curve outputs.** Published outputs keep their settlement policy. The
  curve editor offers the held-mark policy with its required minutes. An output
  whose TOU product has peak hours other than 07:00 to 23:00 now delivers its
  daily sections on the product's own hours (D638); review such an output's
  daily marks after the release.
- **Valuation.** An output on the held-mark policy needs
  `estimate_until_actual_v1` to value an hour that is awaiting its price;
  `require_actuals_v1` refuses, as it does for any pending actual.
- **Recovery.** Nothing beyond the ordinary release backup; the change writes no
  business data.

### Startup notice, generation series and facility activity (D577, D610, migrations 0569–0571)

Migration `0569` is merged on `master`. Migrations `0570` and `0571` are
implemented on a branch, pending review and merge. No stored business-data
change and no required stop. They add no starting-release requirement to the
migrations before them.

- **Changed valuations.** From the release that first carries `0569`, the three
  stochastic thermal toll models commit each start one startup lead ahead. The
  present value and sensitivities of a toll with a startup lead and an active
  stochastic policy change with the same trade, prices and model name. In the
  synthetic examples measured, the present value fell by between 0.04% and
  0.47%. Tolls without a lead kept exactly the same value, and tolls on the
  supplied plan are not affected. Compare the two releases on one snapshot
  before explaining P&L across the upgrade.
- **Tolls that stop pricing.** A toll with an active stochastic policy can stop
  pricing after the upgrade. The Blotter shows it without a value. Portfolio
  Risk refuses the whole scope that holds it, and a close calculation accepts
  no exclusion, so change its policy before the next run. There are two cases:
  - `thermal_toll_extrinsic_terms`: its startup lead is not a whole number of
    dispatch intervals. Record `thermal_toll_supplied_plan_v1`.
  - `thermal_toll_extrinsic_work`: a short lead puts its horizon beyond the
    lattice work limit. Record `thermal_toll_2f_lsmc_v1`. The
    [measured limits](structured-power-trading.md#extrinsic-thermal-tolling-valuation-d577)
    help to find these tolls before the upgrade.

  Nothing converts a policy automatically, because the model is the user's
  choice.
- **Generation booking.** `POST /api/iso/generation/book` refuses a series that
  already holds readings with 409 `iso_generation_series_conflict`. An
  integration that imports first must book first and then use the generation
  record route. Existing positions keep their series and readings.
- **Queued risk.** Migration `0570` lets the risk worker read generation
  accounting. Between `0565` and `0570`, a queued run on a scope that holds a
  generation position fails. Queue those runs again after the upgrade.
- **Facility activity.** Migration `0571` counts the planned output and fuel of
  a local-clock toll by its own operating day. Reports read earlier for such a
  toll cut the day at UTC midnight. Run them again. Rights on fixed UTC are
  unchanged.
- **Recovery.** Nothing beyond the ordinary release backup; the change writes no
  business data.

### Ask view (D641, migration 0572)

No stored business-data change and no required stop.

- **Migration.** `0572_ask_view.sql` adds two empty tables and three functions, and
  admits one optional member in saved preferences. It verifies the helpers it relies
  on and stops, changing nothing, if one differs.
- **Behavior.** Nothing changes for a person until a holder of `ManageAssistantPrompts`
  enables Ask in Administration › AI › Prompts. From then on, people who may use an
  agent see the assistant over the whole workspace after they sign in, until they
  choose **Traditional**, which their account keeps. Every question is a provider call
  that costs money. The spending limit on the provider account is the only cumulative
  limit, so set it before enabling Ask for many accounts. Turning it off again takes
  effect at each person's next sign-in or reload.
- **Recovery.** Nothing beyond the ordinary release backup.

### Scheduled FX cash fixing at the anchor (D642, migration 0573)

Implemented and merged.

- **Migration.** `0573_fx_cash_fixing_at_anchor.sql` replaces the check on
  `market_data.fx_curves.fixing_policy` so that it admits
  `fx_scheduled_final_mid_v2` beside `fx_scheduled_final_mid_v1`. It rewrites no
  row. It supports any starting release that has migration 0462, with no
  intermediate stop. It refuses to run, changing nothing, if the existing check
  is not the one migration 0462 created; restore that constraint first. It
  waits up to five seconds for running FX operations and for the table, and
  fails without changing anything if they do not finish; run it again.
- **Existing definitions.** Every FX curve definition keeps the policy it was
  recorded with. Nothing is converted, and a sealed definition is immutable, so
  it cannot be edited to the new policy. The migration writes no row, so saved
  reports and their FX evidence are untouched.
- **Adopting the anchor policy.** Record the FX curve definition with
  `fx_scheduled_final_mid_v2` in a new definition revision and seal it. This is
  a business decision: from an anchor until its bundle is published, cash then
  converts with that anchor's bundle instead of the previous one, and cash
  before a late publication converts once the bundle is known instead of having
  no rate. No interface authors FX curve definitions under either policy today,
  so an installation writes the definition row itself, as before.
- **Adoption starts a separate FX history.** Fixings and the bundles a close
  retains belong to the definition revision they were recorded under. After
  adoption, closes captured earlier have no bundle under the new revision, and a
  source fixing already recorded under the earlier revision cannot be recorded
  again under the new one. A report whose opening close predates adoption and
  whose closing close follows it has no consolidated total under either
  revision, because the amounts at one endpoint have no rate; reports wholly before or wholly after it are unaffected. Choose the
  adoption date with that in mind, for example a period boundary, and keep
  selecting the earlier revision for reports of earlier periods. Nothing in
  the repository carries an FX history from one definition revision to another.
- **Interfaces.** No wire contract changes. `security.read_fx_curves` already
  states each definition's fixing policy. The FX workspace's curve list shows it
  in a "Cash fixing" column, as "Latest released fixing" or "Fixing of the
  latest anchor". A P&L report does not state the policy; read it from the FX
  workspace for the definition revision the report names.
- **Recovery.** Nothing beyond the ordinary release backup. Returning to a
  release before 0573 with a definition recorded under version 2 requires
  restoring the backup taken before the upgrade, since earlier releases refuse
  that policy.
- **Verification.** `tools/check_fx_cash_fixing_upgrade.py` on a disposable
  database: a sealed synthetic definition under version 1 is unchanged by the
  migration and immutable; the table's other constraints are unchanged and the
  replaced one is exactly the stated one; a new definition revision names either
  policy and seals; an authorized reader is told each revision's policy; any
  other value, and a locally changed constraint, are refused. The check holds no
  saved report.

### Endpoint FX rate on the discount timing of the value (D643)

Implemented on branch `public/fx-date-basis-rate`, stacked on the change above
and pending review and merge. No migration, no stored business-data change and
no required stop. Any starting release is supported.

- **Affected interface.** The `reportingCurrency` part of a Trading P&L result
  (`POST /api/portfolio/pnl/run`, and the same result when saved) within report
  format `trading_pnl_report_v2`. `policy` reads `fx_gross_pnl_translation_v2`.
  The `use` of an applied or unread rate may be 4, the rate at a report instant
  for a value discounted by UTC date. A holding may state `fx_value_timing`.
- **Behavior under a scheduled bundle.** A holding whose remaining payments are
  discounted by UTC date converts at each endpoint with the dated rate of the
  same bundle, so its translated figures differ from the earlier release by the
  difference between the two rates. A holding with payments on both timings, or
  on one its discount factors do not state, is unavailable and withholds the
  consolidated total; native figures are unchanged. A current present value
  already in the reporting currency reads no rate and is stated as before.
- **Holdings that lose their translation under a scheduled bundle.** A funded
  futures option with margin still due, cash-settled or physically delivered:
  its expiry is discounted by UTC date and its margin dues from the valuation
  instant. A holding discounted by a supplied scalar factor. Timed cash valued
  on an undiscounted provider. Each was translated with the rate measured from
  the instant before this release. In a foreign currency each now shows as
  unavailable with its reason, and a scope that holds one has no consolidated
  translated total. There is no setting that restores the earlier figure. To
  report a consolidated total, select a scope without those holdings, or an
  observed FX table, which reads no discount timing.
- **Behavior under an observed table.** Unchanged, except the next point.
- **FX forwards and FX swaps booked undiscounted.** They no longer declare a
  current present value and are not translated, under either source. Their
  native figures are unchanged.
- **Saved reports.** A saved report is a retained result and is not converted.
  One saved before this release keeps its stored figures and still opens; the
  page states that it was translated by an earlier method. Run the report again
  for the current translation.
- **Recovery.** Nothing beyond the ordinary release backup; the change writes no
  business data.

### FX reads name their market date (D646)

Pending review and merge on branch `public/fx-market-context`. No migration, no
stored data change and no required stop: the release's API image carries the
change, and FX data recorded earlier stays as recorded. An FX read without a
market date (`effectiveOn`, `snapshotId` for the workspace read, or a selected
market context) answers `422 fx_market_date` instead of reading the server's UTC
date; state the date. `GET /api/fx/workspace` also returns `working`. The refusal
of FX writes and current-knowledge reads in a historical or live view is
unchanged. An earlier API image keeps the earlier behaviour; returning to it
needs no database step.

### A person's default reporting currency and FX table (D644, migration 0575)

Implemented on branch `public/reporting-fx-default`, pending review and merge. No stored business-data change and no required
stop. Any starting release is supported.

- **Migration.** `0575_reporting_fx_default.sql` adds
  `presentation.reporting_fx_choices`, the immutable request receipts
  `presentation.reporting_fx_choice_requests` and the functions
  `security.reporting_fx_choice` and `security.choose_reporting_fx`. It rewrites
  no row. It takes the write epoch and the shared advisory lock, with a
  five-second lock timeout.
- **Affected interfaces.** `GET /api/fx/workspace` gains `reportingDefault`.
  `POST /api/fx/reporting-default` is new, needs `ReadMarketData` and takes a
  `requestId`; a retried request receives its first outcome (D238). No request
  changes meaning: a report request that names no reporting selection is still a
  native-currency request, whatever the caller has saved.
- **Behavior.** A person saves the default in their profile. Trading P&L and the
  dated cash FX calculator start on it, with the newest revision of the table
  known in the view, and say so. The dated cash FX calculator no longer
  preselects an FX table and currency for a person with no default: it asks
  for both, and the table chosen in the FX table list does not choose it.
  Saving the default is not refused in a historical or live view.
- **Saved state.** No saved profile, layout or report is reset or converted. The
  default is one row per person and catalog, kept apart from the preference
  profile.
- **Agents.** An agent acting under a delegation has no default and cannot save
  one; it states the selection of each report it asks for.
- **Recovery.** Nothing beyond the ordinary release backup. Restoring a backup
  from before the migration loses the saved defaults and their request receipts
  only; each person saves theirs again.

### The FX table revision in force (D647, migration 0576)

Implemented on branch `public/fx-table-in-force`, stacked on D646 and pending
review and merge. No stored business-data change and no required
stop. Any starting release is supported.

- **Migration.** `0576_fx_table_in_force.sql` replaces
  `security.read_fx_tables(catalog, context)` with
  `security.read_fx_tables(catalog, context, as_of)`, adds
  `security.fx_table_standings` and replaces the body of the job admission
  trigger function `risk.retain_fx_tables()`. It rewrites no row. It refuses to
  run, with `fx_table_in_force_upgrade`, if either replaced function's
  definition, owner, privileges or settings differ from those migrations `0520`
  and `0531` installed. It takes the write epoch and the shared advisory lock,
  with a five-second lock timeout.
- **Affected interfaces.** `GET /api/fx/workspace` states each table revision's
  `standing` (`in_force`, `superseded`, `effective_later`). `POST
  /api/fx/tables/convert`, `/api/fx/tables/paths` and `/api/fx/dated-cash` take
  an optional `snapshotId` and read in the page's view, as the workspace read
  does. Every FX table selection in a request (the FX
  calculators, FX trade preview and valuation, blotter `reportingFx` and
  `fxValuation`, Portfolio Risk and queued risk jobs, Trading P&L and custom
  curve `fx_convert` sources) must name the revision in force in the request's
  view; any other is refused with `fx_table_revision` and a message naming the
  revision in force. A request that named a later or superseded revision was
  accepted before.
- **Behavior.** **Markets → FX markets** lists each table revision with its
  standing, and the forms offer only the revision in force. The header offers
  only tables with a revision in force in its view, and each page converts with
  that revision of the chosen table. Trading P&L reads
  each rate from the revision in force at the rate's own instant and cutoff, so
  a revision recorded with a later effective instant no longer converts earlier
  amounts.
- **Selections that name the newest revision.** Forms, saved page state and
  agents that name the newest revision of a table are refused where an earlier
  revision is in force. To list the tables whose newest revision is not the one
  in force now, as the database owner (a view valued at an earlier snapshot can
  find others):

  ```sql
  SELECT t.code, t.revision AS newest, t.effective_at
  FROM market_data.fx_tables t
  WHERE t.revision = (SELECT max(x.revision) FROM market_data.fx_tables x
                      WHERE (x.catalog_id, x.table_id) = (t.catalog_id, t.table_id))
    AND (t.effective_at > now()
         OR EXISTS (SELECT 1 FROM market_data.fx_tables y
                    WHERE (y.catalog_id, y.table_id) = (t.catalog_id, t.table_id)
                      AND y.effective_at > t.effective_at AND y.effective_at <= now()))
  ORDER BY t.code;
  ```

- **Queued and retained work.** Jobs queued before the upgrade keep their pins
  and replay unchanged: the trigger runs only when a job is queued. A retry of
  such a job's submission with the same request identity is refused with
  `fx_table_revision` if the job names a revision not in force at its
  valuation instant, because submission checks the request before it looks up
  the identity; read the job by its own identity instead. Saved reports,
  receipts and retained results are not converted and replay the revisions they
  name.
- **Custom curves.** A curve whose `fx_convert` node names `code@revision` is
  refused once a later revision of that table is in force at its valuation
  instant; it is not rewritten. Its author publishes a version naming the
  revision in force, or the code alone, which reads the revision in force. To
  list such nodes before the upgrade, as the database owner:

  ```sql
  SELECT c.code, n.version, n.node_id, n.parameters->>'fxSource' AS fx_source
  FROM market_data.custom_curve_nodes n
  JOIN market_data.custom_curves c ON (c.catalog_id, c.id) = (n.catalog_id, n.curve_id)
  WHERE n.kind = 'fx_convert' AND strpos(n.parameters->>'fxSource', '@') > 0
  ORDER BY c.code, n.version, n.node_id;
  ```

- **Agents.** An agent states the revision of each FX table it uses, as before,
  and receives the same refusal for one not in force.
- **Recovery.** Nothing beyond the ordinary release backup. Restoring a backup
  from before the migration returns the earlier rule; nothing recorded after the
  upgrade depends on the new functions except jobs queued after it, which
  replay from their pins.

### A save holds up its own workspace only (D649, migration 0577)

Merged on `master` in PR #677.
No stored business-data change. Any starting release is supported, with no
intermediate stop.

- **Migration.** `0577_workspace_save_lock.sql` adds `security.lock_workspace`
  and rewrites the installed text of the routines that took the publication lock
  (`730849102`), the TOU publication lock (`730849104`) or the volatility surface
  lock (`730849154`). It changes no row, owner, grant or setting. It takes the
  write epoch and the database-wide publication lock, with a five-second lock
  timeout, and refuses to commit (`workspace_save_lock_upgrade`) if a routine
  still takes one of those numbers with a plain `pg_advisory_xact_lock` call.
- **Prerequisite.** Stop the earlier API, apply the migration, then start this
  release's API, which calls the new function. Do not run the two side by side.
- **Affected interfaces.** None: no request, response or stored value changes.
- **Behavior.** A save, or a read that resolves current knowledge, waits only
  for others of its workspace.
- **Operators' scripts.** `SELECT pg_advisory_xact_lock(730849102)` still stops
  every save, and now waits for the open saves of every workspace; saves that
  start meanwhile queue behind it, so set a lock timeout. Take it first: after a
  save or a read of current knowledge in the same transaction it can deadlock.
  Call `security.lock_workspace(730849102, catalog)` there instead. In `pg_locks`, a
  workspace's lock is the `ExclusiveLock` with `classid=730849102` and
  `objsubid=2`; each holder also has a `ShareLock` with `objid=730849102` and
  `objsubid=1`.
- **Recovery.** Returning to an earlier release requires restoring the backup
  taken before the upgrade. If the earlier API is left serving on the migrated
  database, as when a release is quarantined after its migrations, its saves stay
  in order, but booking a swap with a retained schedule can deadlock with another
  save or a read of current knowledge. PostgreSQL cancels one of the two with
  `40P01`; that one stores nothing and can be repeated.

### A close-out or adjustment is not drafted from terms that change later (D650, migration 0578)

Merged on `master` in PR #679. No stored data changes. Any starting release is
supported, with no intermediate stop.

- **Migration.** `0578_later_position_change.sql` adds the read function
  `security.later_position_change` and changes nothing that exists. It takes the
  write epoch and the database-wide publication lock, with a five-second lock
  timeout.
- **Prerequisite.** Apply the migration before starting this release's API, which
  calls the function: without it, that API drafts nothing. The previous release
  (migration 0577) runs unchanged on the migrated database.
- **Affected interfaces.** `POST /api/trading/close-out-draft` and
  `POST /api/trading/position-adjustment-draft` refuse, with their existing code
  `close_out`, a future or swap known to change after the selected close, and a
  swap known to have a period first settled after it. They drafted it before. This
  refusal also has a field `changedAt`, the time of the latest such change.
- **Recovery.** Nothing beyond the ordinary release backup.

### Roles that defeat a check need a recorded reason (D651, migration 0579)

Merged on `master` in PR #681. Any starting release is
supported, with no intermediate stop.

- **Migration.** `0579_conflicting_roles.sql` adds `security.duty_conflicts`, with
  seven rows, and the empty `security.duty_exceptions`. It rewrites the installed
  `security.apply_administration` and `security.administration_directory`, and refuses
  to run if the text, owner, settings or privileges of either differ from release
  0578. No account, role or grant changes. It takes the write epoch and the
  database-wide publication lock, with a five-second lock timeout.
- **After the upgrade.** An account that already holds conflicting roles keeps them.
  The owner account that `tools/provision_hosted.py` creates holds six roles, among
  them **Trader** with both market data roles and **Access administrator**, so it is
  listed under **Accounts with conflicting roles** with no reason recorded. Record one
  in Users & access, or move roles to another account.
- **Prerequisite.** Apply the migration before starting this release's API: its
  Users & access page needs the two lists the migration adds to the directory. The
  previous release (migration 0578) runs on the migrated database, but has no field
  for a reason. A save that needs one stores nothing, and that release answers that
  the outcome cannot be confirmed (503). Its page then holds the request until it is
  retried, which fails the same way, or discarded.
- **Affected interfaces.** `POST /api/admin/create` and `POST /api/admin/update` take
  an optional `conflictReason`: one line of up to 500 characters with at least one
  letter or a digit 0–9. They refuse with `conflicting_roles` (422) when a reason is
  needed, with `conflict_reason_input` (422) when it cannot be recorded as written, and
  with `conflict_reason_unused` (422) when the roles do not conflict. `GET /api/admin`
  also returns `conflicts` and `accountConflicts`, and `conflictReason` on each listed
  change. A script that creates an account with conflicting roles must send a reason.
- **Recovery.** Nothing beyond the ordinary release backup.

### Another administrator records an administrator's own reason (D652, migration 0580)

Merged on `master` in PR #682. It needs migration 0579 and no other stop.

- **Migration.** `0580_own_conflict_reason.sql` replaces
  `security.settle_duty_exceptions`, `security.account_conflicts` and
  `security.administration_directory`, and refuses to run if the text, owner, settings
  or privileges of any differ from 0579. No account, role, grant or reason changes. It
  takes the write epoch and the database-wide publication lock, with a five-second
  lock timeout.
- **After the upgrade.** Where only the owner administers access, the owner records the
  reason for the owner account, and the list says it is their own. Where someone else
  does too, and has accepted their invitation, that person has to record it. Until then
  the owner can.
- **Prerequisite.** Apply the migration before starting this release's API: its Users &
  access page reads two fields the migration adds. An API of 0579 runs on the migrated
  database, but does not know the new refusal and answers it as an outcome that cannot
  be confirmed (503); nothing is stored.
- **Affected interfaces.** `POST /api/admin/update` refuses with `own_conflict_reason`
  (422) where an administrator's own account needs a reason, or is given one, and
  another administrator can record it. `GET /api/admin` also returns
  `reasonNeedsAnother`, the caller's own account id while another administrator exists
  and otherwise null, and `own` on each entry of `accountConflicts`.
- **Recovery.** Nothing beyond the ordinary release backup.

### A second person approves changes to booked trades (D654, migrations 0581 to 0583)

Merged on `master` in PR #685. It needs migration 0580 and no other stop.

- **Migrations.** `0581_trade_change_approval.sql` adds three tables, the permission
  `ApproveTradeChanges`, the role **Trade change approver** and a deferred constraint
  on the versions of futures and swaps. It rewrites the four operating policy
  functions and refuses to run if the text or owner of any differs from the one it was
  written against. `0582_power_purchase_change_approval.sql` and
  `0583_gas_change_approval.sql` add the same constraint to power purchases and gas
  trades. No trade, account or grant changes. Apply all three together: until 0583 is
  in, the rule would not cover gas.
- **After the upgrade.** The rule is off. To use it, give another person the role
  first, then turn it on under Users & access ([guide](trade-changes.md)).
- **Prerequisite.** Apply the migrations before starting this release's API, which
  reads the new functions. An earlier API runs on the migrated database while the rule
  is off. With it on, that API reports a change that needs approval as a failure, and
  nothing is stored.
- **Affected interfaces.** `GET /api/settings/operating-policies` returns the policy
  `trade_changes` to an access administrator. New: `GET /api/trade-changes`,
  `POST /api/trade-changes/decide` and the request header `X-OpenETRM-Trade-Change` on
  the routes that change a trade, which then refuse with `trade_change_needs_approval`
  (409).
- **Recovery.** Nothing beyond the ordinary release backup.

### A power location has a day-ahead and a real-time price (D655, migration 0584)

Merged on `master` in PR #687. It needs migration 0583 and no other stop.

- **Migration.** `0584_power_location_markets.sql` lets a location have one curve per
  market. It adds a marker to each location's curve, which every existing one gets, and
  an empty market to stored PPA terms. It replaces `security.publish_power_location`
  and `security.read_power_locations`, rewrites one expression in
  `security.ppa_side_document` and three in `security.retain_ppa_terms`, and refuses to
  run if the text, owner, settings or privileges of any differ from 0583. It takes the
  write epoch and the database-wide publication lock, with a five-second lock timeout.
- **Stored data.** No contract, curve, activation, request or outcome changes. A booked
  contract keeps its identity, its terms as returned and its value. Nothing converts it
  to name a market: which one was meant is not recorded, and an amendment can state it.
- **After the upgrade.** Values change only for a contract that is amended to name the
  other market. Assigning the second curve to a location changes no booked value, but
  from then on new terms for a delivery both curves price must name a market. A script
  that values, checks or books such terms without one is refused.
- **Prerequisite.** Stop the API and workers, apply the migration and start this
  release's API, workers and browser files together. This release's API needs the
  functions the migration changes. An API of 0583 has no market in its contract terms:
  it must not run once a contract names one or a location has two curves.
- **Affected interfaces.** A PPA's `energy` Side takes an optional `market`, `DA` or
  `RT`, in `POST /api/ppa/*` terms, and returns it only where it is stated. New refusals
  are `ppa_market` (choose the market), `power_market` (not one of the two) and
  `ppa_side` (a market on another kind of Side). `ppa/validate`, `ppa/break-even` and a
  draft in `ppa/preview` take an optional `amendedTradeId`, the trade the terms would
  amend. The PPA form's options also return `powerLocationMarkets`. The trade list shows
  a contract at a location with no price as `unpriced_delivery` instead of refusing the
  whole read.
- **Recovery.** Before the first contract names a market or a location gets a second
  curve, nothing beyond the ordinary release backup. After it, go back only by restoring
  the backup taken before the upgrade.

### Large books of swaps (D656 and D657, migrations 0585 and 0586)

On branch `claude/elegant-gates-rjnjea`, not merged. It needs migration 0584 and no other
stop.

- **Migrations.** `0585_request_permissions.sql` adds three columns to
  `security.request_contexts` and changes `security.use_context` and
  `security.has_permission`. `0586_large_swap_books.sql` adds five indexes, the reads that
  cover several trades and a view, changes the reads of one trade to use them, and
  replaces the row rules of five commission and option tables with the same rules asked
  once. It also declares `security.staged_economic_side` `STABLE`. Both refuse to run if
  the text, owner, settings or privileges of a function they build on differ from 0584.
  Both take the write epoch and the database-wide publication lock, with a five-second
  lock timeout. Building the indexes holds that lock for as long as it takes to read the
  swap tables.
- **Stored data.** No trade, schedule, settlement, account or grant changes.
- **Prerequisite.** Stop the API and workers, apply both migrations and start this
  release's API and workers. This release's API needs functions 0586 adds. An API of 0584
  can run on the migrated database, because the reads it calls keep their signatures.
- **Affected interfaces.** The same requests return the same answers, with one exception: a
  streamed trade list that meets a swap it may not read ends with that swap's own reason
  instead of a general error.
- **After the upgrade.** Qualify the installation with its own trades: see the
  [large-book benchmark](large-book-benchmark.md).

### Started crude trades keep their value (D658, migrations 0587 to 0589)

Built on branch `feat/crude-value-after-delivery`, not merged. It needs migration 0586 and
no other stop.

- **Migrations.** `0587_crude_undelivered_barrels.sql` adds `trading.crude_releases` and the
  empty column `trading.crude_receipts.late_acceptance`, and extends the installed receipt
  and parcel plan writers and readers in place. `0588_crude_held_value.sql` adds the read of what a started
  trade holds. `0589_crude_stock_prices.sql` adds `trading.crude_stock_prices` and
  `trading.crude_stock_price_commands`, both empty, and registers the **Barrels in store**
  page. 0587 refuses to run where the text it extends is not the installed one. No trade,
  receipt, invoice or payment changes.
- **After the upgrade.** Trades already booked need no rebooking and no new entry: their
  value comes from the receipts and payments already recorded. Rows that were not valued
  because delivery had started get a value again, so book totals change. Three groups wait
  for a person:
  - barrels in store need a price, chosen under **Scheduling → Crude → Barrels in store**
    by someone who holds `RunValuation`;
  - barrels missing after their delivery window need a release or a late receipt. A
    fixed-price trade booked through a delivery setup can take neither, so its missing
    barrels stay without a value;
  - a trade whose deliveries were never recorded looks undelivered. Record its receipts.
- **Prerequisite.** Apply the migrations before starting this release's API. Finish queued
  risk runs first, or submit them again: a run that was queued with a started crude trade
  among its exclusions no longer matches what the worker calculates. It fails with
  `crude_owned_policy` when the trade has barrels in store, and with `risk_contract`
  otherwise.
- **Affected interfaces.** The Blotter row of a started crude trade gains `held` and
  `incomplete`. `portfolio/risk/setup` offers policies ending in `-crude-in-store-v1` where
  the selection has barrels in store, and a risk request that leaves the policy out is
  refused with `crude_owned_policy`. The measure's label is **Crude PV**; its code
  `crude_contractual_present_value` does not change. New routes: `crude/operations/release`,
  and `crude/inventory/read`, `price/preview`, `price` and `price/status`. Receipts take an
  optional `lateAcceptance`. `crude/inventory/price` and its preview require the
  `expectedQuantity` that was reviewed.
- **Recovery.** Nothing beyond the ordinary release backup.

## Page assistant

The page assistant runs under `--hosted-pilot` ([ai-assistant.md](ai-assistant.md) §11,
D192). Its release adds migration 0087, so it ships in an operator schema window (D135),
which also makes these installation changes:

1. **Credential key files.** As root on the host, run
   `python3 tools/provision_hosted.py --credential-keys <PRIVATE_ROOT>/application --owner 1654:1654`.
   It writes `credential.key` and `credential-retry.key`, 32 random bytes each, mode
   0600 and owned by the account the API runs as. Each appears only once complete, it
   refuses either that exists, and it shows no key. A new installation's provisioning
   output already holds both. Back them up with the installation's other private
   files: losing them means entering every vendor key again.
2. **Connection limit.** The API's pools hold at most 46 database connections, so
   `deploy/compose.yaml` allows the database 80. Install it, record its hash
   (`composeSha256`) and recreate the database container once.
3. **Egress.** Let the API container open outbound TCP 443 and DNS, and nothing else.
   With nftables, a forward chain on the bridge Docker created for the project's
   `web_ingress` network does it. The bridge is named `br-` and the first 12 characters
   of the network's id:

   ```nft
   table inet openetrm_egress {
     chain api_egress {
       type filter hook forward priority -200; policy accept;
       iifname "<bridge>" oifname != "<bridge>" ct state established,related counter accept
       iifname "<bridge>" oifname != "<bridge>" meta l4proto { tcp, udp } th dport 53 counter accept
       iifname "<bridge>" oifname != "<bridge>" tcp dport 443 counter accept
       iifname "<bridge>" oifname != "<bridge>" counter drop
     }
   }
   ```

   Persist it like the ingress fence. Record it in the deployment settings as
   `egressGuard`: its file and that file's hash, the bridge, and its rules as
   `nft list chain inet openetrm_egress api_egress` prints them, counters cleared. Every
   deployment then refuses to proceed if the file or a live rule changed, or if the
   network was recreated with another bridge.
   Confirm from a disposable container on that network that HTTPS to the vendor's
   endpoint connects while another port does not.
4. **Host configuration, last.** The previous image refuses a `host.json` naming the key
   files, so add `"credentialKeyFile": "/run/private/credential.key"` and
   `"credentialRetryKeyFile": "/run/private/credential-retry.key"` only after the
   previous API has started for the last time, just before the head deploys. Record the
   reviewed hash (`hostConfigurationSha256`).
   - The new image refuses to start without the two fields and names them.
   - Keep the previous `host.json` and its hash: rolling back to the previous image means
     restoring both first.

One serving API process holds the agent worker. A deploy's disposable candidate refuses
agent work while it does, and replacing the serving process interrupts its unfinished
turns at the next start. The gateway needs no change: it already passes event streams
through unbuffered, with a read timeout above the stream's heartbeat.

Before anyone else gets the launcher, the installation's owner qualifies a vendor live,
entering their own key in Administration › AI so that no one else handles it:
- records the vendor's terms and attests;
- adds the model with its capabilities and the price they enter, and runs Test;
- asks a scripted question from the panel that reads and navigates.

Anything the live API sends that the adapter refuses is fixed under a recorded check
first. Conversations are kept until an installation needs a retention policy (O11).

## Public homepage and workspace routing

The repository's default public page is the buildless content in [site](../site/README.md);
an installation may install its own page, stylesheet and icon in its place (D385).
Its three deployable files are separate from the authenticated application's
browser assets. The gateway template `deploy/nginx.conf.template` requires seven
explicit substitutions: `PUBLIC_HOST`, `CERTIFICATE_CHAIN`, `CERTIFICATE_KEY`,
`UPSTREAM_ADDRESS`, `UPSTREAM_PORT`, `LANDING_ROOT` and `LANDING_HEADERS`.
`LANDING_ROOT` names the installed public directory and
`LANDING_HEADERS` names the installed `site/headers.inc`. Render these inputs
through `tools/gateway_configuration.py` with the selected host limits. It also
writes the derived size/deadline placeholders and preserves nginx's own `$request_uri`, `$uri`,
`$request_filename`, `$document_root`, `$is_args`, `$args`, `$remote_addr` and `$openetrm_backend` variables. Keep rendered configuration,
certificate keys and installation addresses outside source control.

D478 gives the initial Blotter stream, including the exchange-prefixed route,
its own gateway read timeout: the API's 60-second workbench read budget plus
the selected response grace. Ordinary routes retain their existing timeout.
Before releasing D478's API and browser assets together, render the gateway
from the installation's selected limits, validate it with the target nginx,
install it and reload nginx. The previous rendered file is the rollback.
The image updater does not install gateway configuration; an image-only or
browser-only maintenance update cannot qualify this longer first-load path.

Only `/`, `/robots.txt`, optional `/sitemap.xml`, optional single-slug subpages
under `pages/<slug>.html`, `/_landing/site.css`, `/_landing/favicon.svg`, the
bounded images folder `/_landing/images/` and optional installation-owned static
scripts under `/_landing/scripts/` (`scripts/<slug>.js`, `D555`, enabled only
when opted in via `LANDING_HEADERS`) serve public files, with GET/HEAD and
restrictive public-content headers (D382, D388, D520, D555; the default public
policy serves no JavaScript).
`/robots.txt` (`text/plain`) and `/sitemap.xml` (`application/xml`) are served
as regular files from `LANDING_ROOT` with five-minute public caching and answer
404 when absent. Optional public subpages under `pages/<slug>.html` use one
lowercase segment (`[a-z0-9][a-z0-9-]*`), answer `text/html; charset=utf-8` with
`Cache-Control: no-store`, refuse symlinks and answer 404 silently when absent.
An image name is one lowercase segment with a listed extension, and only a
regular file is served: folders answer 404 and symbolic links inside the folder
403. Other methods are refused with 403 whatever the name. Images, subpages and
sitemaps are operator content installed under `LANDING_ROOT`; they are not in
the repository. A request for an absent image or subpage writes nothing to the
gateway's log, and image error answers carry the same five-minute public cache
period as successful ones, so install an image before the page names it. Unknown
paths under `/_landing/` and unknown top-level paths return 404 without reaching
the application.

The gateway serves no films. A page shows a film as a poster image from the
images folder that links to the film on an outside video host; the page plays
nothing itself (D388). `/app` proxies to the application's existing root,
preserving the raw query; `/app/` redirects to `/app`. Successful login's
upstream `Location: /` becomes `/app` only on the exact `/auth/login` endpoint.
Failed login and other upstream redirects retain their original destinations.
Only the explicit workspace assets (`web/build.mjs` outputs and `/vendor/`),
authentication endpoints (`/auth`, `/auth/`) and API routes (`/api`, `/api/`,
`/examples/`) proxy to the upstream, with account checks, overwritten trusted
forwarding headers and `X-Robots-Tag: noindex, nofollow`. The hosted sign-in
HTML also includes `<meta name="robots" content="noindex, nofollow">`, and the
API returns 404 for unknown unauthenticated paths rather than redirecting them
to `/auth`. No application authentication or business operation moves into the
public page.
API routes keep the API's request body limits: 12 MiB for `/api/desk/agreement`
and `/api/market-data/curve-grid-slabs` (plus `/examples/exchange/`
counterparts), 8 MiB for `/api/interval-series/revise`, 6 MiB for
`/api/market-data/curve-grids` (plus `/examples/exchange/` counterparts), 4 MiB
for `/api/gas/swing/record`, batch portfolio risk
(`/api/portfolio/risk/(?:jobs/)?batch`), exchange intake imports
(`/api/exchange-intake/import/*`), regional DST power interval import
(`/api/interval-series/import/regional-power`), and ISO topology/LMP/FTR/Virtuals batch
routes (`/api/iso/lmp/import`, `/api/iso/auctions/clearing-prices/import`,
`/api/iso/nodes/save`, `/api/iso/ftr/awards/import`, `/api/iso/ftr/awards/book`,
`/api/iso/ftr/funding-factors/record`, `/api/iso/ftr/bids/save`,
`/api/iso/ftr/options/determinants/record`, `/api/iso/virtuals/awards/import`,
`/api/iso/virtuals/awards/book`, plus their `/examples/exchange/`
counterparts), 256 KiB for `/api/crude/parcels/cost-scope/(?:preview|record)`,
and 32 KiB otherwise. The gateway answers a larger API body with 413 and the
API's structured `request_too_large` (or `swing_payload`) code and message, so a
page can tell that nothing was written. Every other route keeps the 32 KiB limit
and nginx's own answer. The gateway buffers larger bodies (up to 12 MiB on
agreements and curve-grid slabs, 8 MiB on interval revisions, 6 MiB on curve
grids, 4 MiB on batch/exchange/ISO imports) before the
application authenticates the request, so anonymous uploads of those sizes reach
nginx's client body temporary files; allow for them there.

Run the isolated gateway qualification explicitly with an installed stock nginx
that supports TLS and HTTP/2, plus OpenSSL:

```sh
python3 tools/check_public_routes.py --nginx /path/to/nginx
```

It starts only an owned temporary nginx process and a synthetic loopback
application, creates disposable certificates, and checks public routes, private
routes, queries, redirects, proxy headers and API body limits. Its requests use
HTTP/1.1, so it does not exercise HTTP/2. It does not connect to an existing
application or deployment. Standard unit discovery checks source content and
placeholder rendering without requiring nginx; passing those checks alone does not
qualify gateway routing. The owned check does not establish real hosted
authentication, account isolation, certificate renewal or production readiness.

Install the reviewed public files and header include read-only, review the exact
rendered template, and qualify nginx syntax plus real hosted authentication before
an explicitly authorized activation. Automatic application-image distribution
retains its existing strict release envelope and does not install or activate
the public site or gateway configuration. A gateway rendered from an earlier template
refuses every body over 32 KiB with nginx's own 413, so it needs this review and
activation before the revise route accepts larger bodies and pages can read the refusal.

## Delivery prices and scheduling

Supported feeds are PJM `da_hrl_lmps` / `rt_hrl_lmps` at 60 minutes and ERCOT
`np4-190-cd/dam_stlmnt_pnt_prices` at 60 minutes /
`np6-905-cd/spp_node_zone_hub` at 15 minutes. ERCOT RT values are settlement-point
prices, not raw SCED LMP; energy-weighted load-zone records are excluded explicitly.
Prices remain typed exact USD/MWh values, including zero and negative prices.
HTTP gzip, zlib-wrapped deflate and Brotli pages are decoded with separate 16 MB
encoded and decoded limits; unsupported stacked encodings are rejected.
Response schemas, pagination, node identity, native intervals, complete coverage
and repeated-hour flags are validated before publication. A failed source prevents
the entire job batch from succeeding. Secrets and response bodies are not logged.

The collector cannot author its market calendar. Prepare its exact-version UTC
operating-day boundaries using the managed API executable's
`--render-power-days REQUEST.json OUTPUT.sql` mode, with an explicit supported date
range and exact `clockCodes` in the selected reference revision. The generated
SQL calls the operator-only idempotent publisher; boundaries and fingerprints
come from that revision's published clock capture. Prepare the capture with
`--render-clock-captures` under its explicitly named source release and coverage
before sealing the reference. Apply reviewed SQL as operator. Missing coverage
or a mismatched retained day blocks collection; it never invents 24 hours.
A changed clock contract requires a new reference revision and calendar publication.

The managed `--collect-power scheduled` command takes private configuration through
`OPENETRM_COLLECTION_CONFIG`. The supplied systemd timer wakes it at 08:00 UTC;
per-job `schedule_enabled` remains authoritative. With both switches paused, the
timer performs no provider calls. `--collect-power now PJM` or `now ERCOT` is an
explicit operator run and does not enable a schedule. Trailing-day offsets and UTC
schedule semantics are retained in each job. The baseline attempts each scheduled
job at most once per UTC date; there is no automatic failure retry or missed-day
backfill. An operator may explicitly run again. A session advisory lock prevents
overlap; lost workers cannot publish through another connection. Interrupted
attempts are reconciled on the next admitted run. Current service/reference scopes,
job generation and authorization generation fence publication, including revoke
and restore. Provider request slots persist across worker invocations.

A job can also fill ISO component LMP sources that an operator links to it in
`power_data.component_job_sources`: PJM total, energy, congestion and loss
components and ERCOT settlement point prices, recorded in the same transaction as
the job's delivery prices. The job keeps at least one delivery-price source. See
[ISO component collection](iso-topology-and-lmp.md#4a-scheduled-component-collection-d581).

The Delivery prices screen exposes current source configuration, paused/scheduled
state, recent outcomes and explicit operating-date history queries. Interval times
use the human's display zone. History formatting preserves each exact observed
price instead of imposing a fixed decimal count. Delivery-day bounds use the
source's declared interval and exact reference clock; source units, currency,
commodity and location come from exact-version reference joins.
Each history read retains an exact knowledge cutoff
and certified context. Full historical workspace reference admission is not yet
supported for this separate workflow; a bound historical workspace context is
rejected. Imported delivery prices are not automatically forward marks or valuation
fixings. Future fixing consumers must explicitly bind their source and cutoff.

Real-data usage and redistribution rights remain installation responsibilities;
observations and private feed mappings must never enter public fixtures or exports.
Operational backup/restore, account invitation administration, wider monitoring,
provider outages and longer-run recovery still require operator qualification.

## Blotter browser maintenance (D455)

The Blotter chart identity repair may be backported to an installed release
without adopting intervening schema changes. This is a bounded, operator-only
exception to D135 for that presentation repair, not a general maintenance branch
or an automatic updater capability. The repaired source must also be reviewed
and merged into the protected branch.

Before promotion, verify the original release attestation and its image digest,
and require successful full CI on the exact published backport commit. Build
clean and repaired browser assets with the same pinned Node runtime and locked
dependencies. The clean output must match the installed assets byte for byte;
the repaired delta may contain only the desk module, affected entry bundles and
their HTML cache hashes. Retain dependency notices unchanged.

Derive one immutable image from that verified base. Compare its complete
filesystem, file modes and container configuration with the base: only the
reviewed browser files and explicit provenance labels may differ. Record source,
base image, toolchain, asset and resulting image hashes in a private receipt.
The resulting image is operator-qualified and **not GitHub-attested**; preserve
the base attestation separately and do not manufacture an automated release run.
Independent adversarial review must cover the artifact and promotion procedure.

Qualification uses disposable resources. Do not attach a test candidate to the
production database: startup can alter runtime coordination state. Promotion
holds the installed operation lock, rechecks its schema, private configuration,
binding and ingress baselines, pauses new work and drains active operations.
Switch the API, risk worker and scheduled workers to the same immutable image,
then verify readiness before restoring admissions. Preserve the previous image
and configuration with explicit recovery instructions; interruption requires
operator reconciliation. No schema or business-data migration is authorized.

Keep the automatic updater stopped. Its receipts must distinguish this manual
update from attested releases, and a later compatible release requires explicit
baseline and serving-image reconciliation before the updater is restarted.

## Physical directory maintenance (D456)

The Physical Operations directory selection repair may be backported onto the
installed D455 image. Require its corresponding protected-branch merge, full CI
on the exact published backport, and independent review before promotion. This
is a separate, bounded backend exception; it does not widen D455's browser scope.

Verify the original release attestation, installed D455 filesystem proof and
operator receipt chain. With the pinned SDK and locked dependencies, reproduce
the original API assembly and PDB bytes, including their source and build-path
metadata. Build the corrected assembly with the exact backport source identity.
The only executable filesystem changes may be `OpenEtrm.Api.dll` and its matching
`OpenEtrm.Api.pdb` in both the API and worker directories. The worker references
the API project; leaving its assembly unchanged would split the deployed code.
Compare all other files and container configuration with the installed image,
including the preceding browser repair, dependency notices, dependency manifests
and runtime configuration. Only `org.opencontainers.image.revision`,
`io.openetrm.maintenance.base`, `io.openetrm.maintenance.contract` and
`io.openetrm.maintenance.provenance` image labels may change. Retain the build
commands, toolchain hashes and complete comparison in private operator evidence.

Qualify the corrected application with disposable synthetic resources. Retain
its separate operator provenance and apply the D455 operation lock, baseline,
ingress, drain, complete worker cohort and recovery requirements. No candidate
runs against the production database before the guarded promotion. The previous
image and manual receipt remain available; the automatic updater stays stopped
until a compatible attested release is explicitly reconciled.

## Automated release distribution

The publisher job runs after successful CI for a push to the protected `master`
branch, only when `RELEASE_PUBLICATION_ENABLED` is explicitly enabled. The
`hosted-release` GitHub environment restricts publishing to that branch. It builds
the API/browser/worker image with pinned public dependencies and preserves the project,
Npgsql and browser dependency notices. A data-only GitHub Release contains the
Docker save archive, exact migration hashes and Compose evidence. The complete
bundle has a GitHub build-provenance attestation; private configuration, credentials,
account keys, installation SQL and observations never enter it.

Monthly semantic version releases (`vX.Y.Z`, starting at `0.1.0`; see
[RELEASING.md](../RELEASING.md)) are separate milestones cut from `master` with
user-facing release notes under `docs/releases/` and nightly/RC in-place upgrade
reconciliation. They do not change how `master` deploys: installed
`deploy_release.py` operators read only `releases/tags/deploy-<commit>`. Once a
migration under `db/migrations/` ships in a final `vX.Y.Z` tag, it is frozen and
guarded on pull requests by `tools/check_frozen_migrations.py`.

When its timer is enabled, the installed root-owned operator polls public GitHub
endpoints every five minutes.
It needs no GitHub token, inbound webhook or Actions runner on the application host.
It admits only the current branch head with a successful push CI attempt, and
verifies the attestation's repository, workflow, source ref, exact commit and run
attempt using a separately installed, digest-pinned GitHub CLI. Source head is
checked again immediately before promotion. The installed operator and Compose
are never replaced by a downloaded release.

The release envelope permits at most 8,192 regular files (D538): its manifest,
image, Compose file, bootstrap SQL and license, and up to 8,187 migrations. The
expanded release is at most 2 GiB in all, each member counted with 512 bytes of
header. The image has no smaller bound of its own; every other member, the
manifest included, is at most 1 MiB. Byte, path, type and hash checks apply
independently; the inventory bound does not authorize schema changes.

The packager reads back each bundle it writes before the publisher job attests
or publishes it (D540). It applies what an installed updater applies to the
bundle alone: the updater's 768 MiB bound on the compressed bundle, the reader
above with the run that built the bundle, and the updater's inspection of the
image under the manifest's tag and configuration digest. The packager takes the
768 MiB bound from the updater, `MAXIMUM_BUNDLE_BYTES` in
`tools/deploy_release.py`, so the two apply one number. A refused bundle is
removed and the job fails, so that head has no release: installations print
`DEPLOYMENT_WAITING_FOR_RELEASE`, keep the image they serve and quarantine
nothing. Above the refusal, the job's log has a line that begins
`Release bundle as written`, with the bundle's file count, its largest member
besides the image, its expansion with headers and its compressed size, to
compare with the bounds here. The packager uses the reader of the commit it
publishes, so an installation with an earlier reader can still refuse a bundle
that the packager admits, as described next. The attestation, the run's
outcome, an installation's baseline and Docker's load of the image are checked
only on an installation.

An installed release reader keeps the bound it was installed with, because a
release never replaces the installed updater. A reader from a commit before D538
refuses a release above 512 regular files, and one from before that bound
(2026-11-13) already refuses every current release. The release that carries
migration `0508` holds at least 513 files and is the first that a 512-file
reader refuses. A refusal ends the poll with `DEPLOYMENT_FAILED ReleaseError`,
the same line as a baseline or schema mismatch, and later polls print
`DEPLOYMENT_QUARANTINED`. The reader is the cause when the check below prints
`512` and the head holds 508 or more migrations.

Install the D538 reader by hand on each installation before the poll that is to
deploy a head with migration `0508` or later, at the end of the operator window
that brings its baseline there. Installing it sooner is harmless. A running
timer does not bring that moment forward: a head whose migrations differ from
the baseline is quarantined under either reader. If that poll runs with a
512-file reader, the head is quarantined after the schema upgrade, and the
earlier image keeps serving on the upgraded schema until a newer head with the
same migrations is published.

Stop `openetrm-deployment.timer` and check that no poll is running, as in step 1
of [Hosted capacity](#hosted-capacity-d458). Copy `tools/release_bundle.py` from
a `master` commit that contains D538 over
`/opt/openetrm/operations/release_bundle.py`, keeping its owner and mode. D538
does not change `deploy_release.py`, and every deployer since 2026-10-18 uses
the reader the same way, so leave it as installed unless the commit also
contains D539 (below). Against the 512-file reader the
installed file changes only in `MAXIMUM_FILES` and its comment, so it admits
every release that reader admits. Run this check as a user who can read the
directory. It must print `8192`. `512`, `256` or an `AttributeError` means an
earlier reader is still installed:

```sh
python3 -B -c 'import sys; sys.path.insert(0, sys.argv[1]); import release_bundle; print(release_bundle.MAXIMUM_FILES)' /opt/openetrm/operations
```

An installed deployer likewise keeps its bounds on the database's schema dump.
A deployer from a commit before D539 reads the whole dump and refuses one above
32 MiB (33,554,432 bytes), which quarantines every head the installation tries
with the same lines as a schema mismatch. The dump changes only in a schema
window, so install the D539 deployer by hand on each installation by the end of
the window whose migrations take its dump past 32 MiB, before the poll that
follows it. Installing it sooner is harmless, and the visit that installs the
D538 reader can install both files. At 489 migrations the dump is 11,158,763
bytes and has grown by 22,907 to 26,034 bytes a migration, so it passes 32 MiB
near migration 1,350 to 1,470. To see an installation's dump size and time, run
the recording command below under `time`, with `wc -c` in place of its `python3`
stage.

With the timer stopped and no poll running, as above, copy
`tools/deploy_release.py` and `tools/release_bundle.py` from a `master` commit
that contains D538 and D539 over the files in `/opt/openetrm/operations`,
keeping their owner and mode. A deployer from D463 (2026-11-27) or later
computes the same schema fingerprint and reads the same settings, so nothing
else changes: with the new file installed, the recording command below prints
the recorded `schemaSha256`. An older deployer also needs the steps of the
changes it skips: recording `schemaSha256` again (D463, below) and, if it
predates them, [Hosted capacity](#hosted-capacity-d458) (2026-11-26) and the
`egressGuard` setting of the [page assistant](#page-assistant) (2026-10-22;
`null` without that fence). This check must print `1073741824`. An
`AttributeError` means an earlier deployer is still installed:

```sh
python3 -B -c 'import sys; sys.path.insert(0, sys.argv[1]); import deploy_release; print(deploy_release.MAXIMUM_SCHEMA_DUMP)' /opt/openetrm/operations
```

Start the timer again only if it was running before you stopped it.

The current deployment contract permits application-image updates only. Exact
migration inventory, actual database schema fingerprint, database identity, host
configuration, interpolated private binding and live pre-DNAT fence must match the
operator's reviewed baseline. New migrations or changed infrastructure stop for
operator qualification; the updater never reruns installation seeds or changes
collector job switches. The collector and updater share an operation lock.
The schema fingerprint is the SHA-256 of the schema inside the database's
`pg_dump --schema-only` output: everything after the header and before the
closing `\unrestrict` line. The opening banner, the random `\restrict` key and
the two header lines that name the server and `pg_dump` versions are left out
(D463). A dump in any other form is refused, and so is one above 1 GiB or with
a header above 4,096 bytes; each refusal quarantines the head the updater
tries. The updater reads the dump as it arrives and holds only its header and
closing line. A dump that does not end within 60 seconds, or whose command
fails, is retried after the backoff (D539). `pg_dump` waits at most 30 seconds
for its table locks and then fails in the same way. A `schemaSha256` recorded
by a deployer from before D463 (2026-11-27) matches nothing under this one.
With the timer stopped, record it again when installing this deployer.
`DATABASE_CONTAINER` is the value in `/etc/openetrm/compose.env`, and the last
argument is the directory that holds the deployer, which the invoking user must
be able to read:

```sh
sudo docker exec "$DATABASE_CONTAINER" sh -c 'IFS= read -r PGPASSWORD < /run/secrets/database-owner; export PGPASSWORD; exec pg_dump -h 127.0.0.1 -U openetrm_owner -d openetrm --schema-only' \
  | python3 -c 'import sys; sys.path.insert(0, sys.argv[1]); from deploy_release import schema_fingerprint; print(schema_fingerprint(sys.stdin.buffer.read()))' /opt/openetrm/operations
```

Until it is recorded, a poll quarantines the head it tries and `--recover`
refuses.
The connected-curve migrations 0080/0081 also require the
[cutover prerequisites](connected-calculation.md#adopting-the-schema-cutover);
their empty-record guards are not an automatic data conversion or reset.

A head whose release carries migrations missing from that baseline fails the check
on every attempt, so the operator quarantines it on the first poll that finds its
release and never retries it. To deploy such a head, stop `openetrm-deployment.timer`
before its release is published, then qualify and apply the schema upgrade and
promote the reviewed baseline while the timer is stopped. The operator also requires
current public readiness, so restart the timer only once the current application is
serving again; its next poll then admits that head. A head quarantined before its
schema upgrade can deploy only through a newer head with the same migrations.

### Deterministic relation grants (0519)

Migration 0519 reissues the existing plain grants on the sixteen official trade
views and `market_data.fx_curves` in role-name order. Ownership and privileges remain
identical; non-owner grant options, non-owner grantors, PUBLIC grants or column
ACLs in that scope raise `relation_grant_order_unsupported` before the correction.
Resolve such an installation explicitly before its schema window.

Run `tools/check_relation_grant_order.py` on disposable PostgreSQL to verify
unchanged relation/column permissions, atomic refusal and identical complete
schema fingerprints across synthetic role identities. Rehearse the whole pending
migration inventory and retain the migrated schema dump before comparing its
fingerprint. A mismatch leaves new writers stopped and triggers recovery using
the verified final backup. A retry after reopening writes needs a new backup of
the current database and distinct evidence paths. Retain the prior failed attempt
and verify capacity for another copy; preserve the established free-space reserve.

### Retained gas risk schema release

Migration 0165 enrolls the fixed contractual gas profiles in the common portfolio
risk path. It adds read-only worker policies with the runtime history and current
authority predicates plus an active-lease fence, and makes the held-position
inventory refuse incomplete source metadata. It changes no booked economics or
financial records.

Qualify this migration against an isolated restored backup before the schema
window, checking the complete original row sets and the resulting schema
fingerprint. Keep the updater stopped while the release inventory differs from
the installed baseline. During cutover, fence public mutations, drain and stop
the API and background writers, and retain a verified final backup before applying
the exact qualified migration. Promote the migration inventory and schema
fingerprint together only after the installed result matches the rehearsal.

The API, retained-risk worker and scheduled calculation workers must use the
same attested release image. Validate the candidate before switching, verify
worker replacement and public readiness, then reopen writes and restore the
updater. Preserve the quarantine list; a head already quarantined for the missing
migration requires a newer verified release rather than an edited deployment
receipt. Existing retained jobs keep their admitted engine fingerprints and
must not be rewritten to match a new binary.

### FX tables and regional foundations schema release (0520–0521, D552–D553)

Migrations `0520_fx_tables_and_discount_defaults.sql` and
`0521_regional_multipliers_dst_and_power_currencies.sql` upgrade directly from
migration `0519` with no intermediate stop and no stored business-data
conversion. Migration `0520` adds six private `openetrm_security_owner` tables
(forced RLS, immutability triggers, zero new `xid8` columns) and six `SECURITY
DEFINER` FX/discount-default RPCs. Migration `0521` installs four `ref_data`
gas-clock helpers backed by `ref_data.clock_captures` and deterministically
updates existing admission functions to admit captured IANA DST gas-day clocks
and positive (`> 0`) quote multipliers. Existing booked trades, `fixed_offset`
schedules, `multiplier = 1` curves, currency discount defaults and retained
results remain untouched and bit-identical. Rehearse against an isolated
restored backup (or verify via `tools/check_fx_and_regional_upgrade.py`), stop
the updater, drain and stop API/workers, retain a verified final backup, apply
`0520` and `0521`, promote the matching API/UI release image and schema
fingerprint together, and reopen writes. If an installation must revert before
accepting post-upgrade writes, restore the pre-upgrade backup rather than
editing schema rows in place.

### Durable FX risk jobs, regional exchange multipliers and FX hedges schema release (0529–0531, D563–D565)

Migrations `0529_fx_risk_jobs_and_custom_curve_nodes.sql`,
`0530_regional_exchange_intake_multipliers.sql` and
`0531_fx_instruments_and_cross_currency_sides.sql` upgrade directly from
migration `0528` with no intermediate stop and no stored business-data rewrite
or rebooking. All three migrations pin predecessor function/constraint SHA-256
identities before patching and refuse atomically on schema drift:
- Migration `0529` (D563) admits `fx_convert` custom curve nodes with SQL
  publication and unit guards, adds private immutable `risk.job_fx_tables`
  (forced RLS, `openetrm_security_owner`), adds deferred trigger
  `risk.retain_fx_tables()`, adds lease-fenced `risk.read_job_fx_tables()` for
  `openetrm_risk_worker`, and updates `risk.guard_run()` for multipart FX
  consistency. Pre-`0529` `risk.jobs` rows remain valid and replay unchanged.
- Migration `0530` (D564) adds `quote_multiplier ref_data.exact_number NOT NULL
  DEFAULT 1 CHECK (quote_multiplier > 0)` to staged exchange settlement and STP
  execution revision tables, preserves D238 `fact_hash` compatibility for
  existing `quote_multiplier = 1` rows, refuses bare `"therm"`, and enforces
  exact multiplier parity during native promotion. The accompanying Nginx
  template (`deploy/nginx.conf.template`) sets `client_max_body_size 4m` on
  `/api/interval-series/import/regional-power`.
- Migration `0531` (D565) adds immutable `trading.fx_instruments` (D516
  canonical cross-book deduplication), private D542 ledger table
  `trading_ledger.fx_trade_revisions` + `security_invoker=true` official view
  `trading.fx_trade_revisions`, `trading.fx_booking_requests`, seven narrow
  `SECURITY DEFINER` FX trade RPCs, and extends `risk.job_fx_tables` with
  `'instrument_fx_v1'` and `risk.retain_axes()` for FX-only sensitivity runs.
  It also registers the FX entry and FX trade panels (`blotter_new_fx`,
  `blotter_fx_trade`) in `assistant.prompt_panel_scopes` (D562).

Rehearse against an isolated restored backup (or verify via
`tools/check_fx_and_regional_upgrade.py` and `tools/check_trade_ledger.py`),
stop the updater, drain and stop API and workers, retain a verified final
backup, apply `0529`–`0531`, promote the matching API/worker/UI release image
and Nginx configuration together, and reopen writes. To revert before accepting
post-upgrade writes, restore the pre-upgrade backup rather than editing schema
rows in place.

### Crude parcel late freight corrections schema release (0532, D566)

Migration `0532_crude_parcel_freight_corrections.sql` upgrades directly from
migration `0531` (with `0522` already applied) with no intermediate stop and no
stored business-data conversion. It guards all ten replaced `0522` helper and
security functions by exact signature, body digest, volatility, defaults,
argument names and locale-independent `COLLATE "C"` ACLs before extending
`accounting.crude_freight_revisions` with nullable revision metadata (`cause`,
`reason`, `document_date`) and linear chain constraints, adding immutable
FORCE-RLS tables `accounting.crude_freight_adjustments` and
`accounting.crude_freight_adjustment_allocations` (zero `openetrm_runtime`
table grants), and adding the `crude_cost_fact_catalog` index. Existing F3
revision-1 freight rows, determinations, retained statements, native rows,
receipts and dispatch ordinals remain untouched with no invented revision-1
metadata and no automatic role grants. Rehearse against an isolated restored
backup (or verify via `tools/check_crude_parcel_costs.py --upgrade`), stop the
updater, drain and stop API/workers, retain a verified final backup, apply
`0532`, promote the matching API release image and schema fingerprint together,
and reopen writes. If an installation must revert before accepting post-upgrade
writes, restore the pre-upgrade backup rather than editing schema rows in place.

### Crude parcel cost workspace and assistant page admission (0536–0537, D573)

Migrations `0536_crude_parcel_cost_workspace.sql` (`-- module: crude`) and
`0537_crude_parcels_assistant_page.sql` (`-- module: core`) upgrade directly
from migration `0535` (with `0528` and `0532` already applied) with no
intermediate stop, no stored business-data conversion and no automatic role
grants.

- **Affected interfaces:** `0536` adds `SECURITY DEFINER`
  `security.read_crude_cost_workspace(uuid, uuid)` (`openetrm_security_owner`,
  `search_path=pg_catalog`, `TimeZone='UTC'`, revoked from `PUBLIC`, granted to
  `openetrm_runtime`) backing `POST /api/crude/parcels/cost-scope/workspace`;
  `0537` guards the exact SHA-256 body digest, owner and locale-independent
  `COLLATE "C"` ACLs of `0528`'s `assistant.composite_page_report_valid`,
  `assistant.pin_installation_instructions`, `assistant.resolve_turn_context`
  and `assistant.pin_turn` before admitting operating-date `crude_parcels`
  composite page reports (`businessDate` + optional `parcelId`, preserving
  close/frame exclusions).
- **Data preservation:** existing native parcels, receipts, dispatches,
  coverages, determinations, retained statements, freight adjustments and
  assistant turns/prompts/settings remain completely untouched.
- **Upgrade rehearsal and recovery:** rehearse against an isolated restored
  backup (or verify via `tools/check_crude_parcel_costs.py --upgrade`, which
  exercises both populated F2→F3→F4→F5 `0536` table-equality checks and
  `0535`→`0536`+`0537` helper-guard and `crude_parcels` turn-pinning checks).
  Stop the updater, drain and stop API and workers, retain a verified final
  backup, apply `0536` and `0537`, promote the matching API, worker and browser
  assets together (since the new frontend consumes
  `/api/crude/parcels/cost-scope/workspace` and emits `crude_parcels`
  operating-date page reports), and reopen writes. To revert before accepting
  post-upgrade writes, restore the pre-upgrade backup rather than editing schema
  objects in place.

### FX fixing corrections schema release (0574, D552)

Migration `0574_fx_fixing_corrections.sql` (`-- module: core`) upgrades directly
from migration `0573` with no intermediate stop and no stored business-data
conversion. It replaces `security.record_fx_fixing(uuid, jsonb)`, which backs
`POST /api/fx/fixings/record`, so that a correction of an FX fixing can be
recorded: the `0520` function refused every correction as an ambiguous column
reference. Before replacing it, the migration refuses unless the installed
function is exactly the one `0520` installed (body digest, language, owner,
`SECURITY DEFINER`, volatility, parallel safety, strictness, configuration,
argument names and locale-independent `COLLATE "C"` ACLs). Its inputs,
outcomes, stored commands, replay and authorization are unchanged; existing
fixings, releases and commands are untouched. If the guard refuses, the
installation has a changed function: restore it from the `0520` definition or
investigate the change before applying `0574`. Apply it with the matching API
release image; to revert before accepting post-upgrade writes, restore the
pre-upgrade backup rather than editing schema objects in place.

Verification: `tools/check_fx_fixing_correction_upgrade.py` on a disposable
database records a synthetic fixing release before the migration and confirms
that the earlier function refuses its correction. After the migration the
release's observation, release row and command receipt are unchanged, column
for column, and the function keeps its owner, grants and settings. The retried
first request returns its first outcome, the correction is recorded as a new
revision of the same release, and recording the same correction under another
request returns it unchanged. A second correction back to the original value is
a third revision; a read at each revision's knowledge cutoff lists exactly that
revision and the earlier ones, with the original release unchanged; and a person
who may not import observations is refused. A locally changed function is
refused. The FX workspace check runs the migration's guard step on
`0574_fx_fixing_corrections.sql` by name and fails if it never reaches that file.

Before promotion, a disposable candidate uses the same private configuration and
database with a separate explicit loopback proxy admission. Anonymous sign-in and
protected-API checks perform no booking or account claim. A failed candidate leaves
the serving image unchanged and is quarantined. Temporary download/infrastructure
failures retry with bounded backoff. Only recorded, verified release images are
eligible for scoped cleanup: active and previous images remain, in-use images are
preserved, and blocked retention prevents further image accumulation. A recorded
image that Docker no longer lists counts as already removed and only its record is
dropped; an image Docker lists but cannot inspect still blocks. No broad Docker
prune is used.

Host egress policy must allow Docker's root-owned loopback proxy to reach TCP 8080
on the installation's ingress bridge. Scope any required host-only allowance to
that exact bridge, destination subnet, owner and port. Retire temporary allowances
for disposable qualification networks with those owned resources.

Environment changes and deployment phases are written atomically. Interruption
or failure around promotion blocks further automatic switches. No automatic
application or database rollback is attempted after financial writes could have
occurred. After diagnosing the actual serving image and health, an operator can
explicitly reconcile it with:

```sh
sudo python3 /opt/openetrm/operations/deploy_release.py \
  --config /etc/openetrm/deployment-operator.json --recover
```

Recovery reuses promotion's serving-container and environment checks before
recording success. A changed user, gateway binding, network, private mount or
installation setting leaves the interrupted deployment unreconciled. Recording the
new image as active also requires that the API runs under the installed Compose
file's resource limits (D458); reconciling back to the previous image does not,
since that container may run under earlier ones.

Inspect the private state receipt and systemd journal to distinguish waiting for
CI, deferred collection, quarantine, retry backoff and operator recovery. Private
operator settings and schema/ingress baselines are installation artifacts, not
repository fixtures. Qualify the real attestation verifier and the full Docker /
stock PostgreSQL deployment path on disposable synthetic resources before enabling
the polling timer. A workflow file alone does not prove an end-to-end release.


## Optional retained-risk workers

For a coordinated cutover, fence public admissions and pause job producers,
then drain admitted work and stop the scheduler, pool controller and all risk
workers while the security epoch remains available. Acquire the exclusive epoch
only for the final admission/write barrier after those consumers have stopped.
Holding that epoch while awaiting worker shutdown can block a claim behind the
operator until its command timeout. Do not address that ordering by increasing
the worker's query budget. Preserve exact lease and retained-input fences when
stopping or replacing a worker; see [claim recovery](risk-engine.md#worker-claim-recovery).

The [risk-worker contract](risk-engine.md) and
[Swarm template](../deploy/risk-workers.swarm.yaml) add independently replicated
workers for retained interactive portfolio requests. Provision each dedicated login,
service scope, external secrets and private network explicitly after the schema
release. Workers require the API's exact managed engine fingerprint. The existing
Compose baseline, automation controller and generated-close adapters retain their
separate responsibilities. No live deployment or multi-node capacity qualification
is established by this template.


## Operating configuration transition (D302)

Migrations 0181–0183 require an operator-qualified schema window; automatic
updates must remain stopped at the migration/configuration gate. No existing
installation or private configuration is modified by these sources.

1. Preserve the exact current image, `host.json`, protected connection files,
   rendered gateway and their hashes. Qualify the target with isolated synthetic
   resources before selecting operating values. Review every field of
   `deploy/process-limits.example.json`; it is an executable synthetic baseline,
   not an instruction to overwrite an installation's policy.
2. State all selected process values in the required `limits` section of the
   target's private `host.json`. State `Timeout`, `Command Timeout` and
   `Maximum Pool Size` explicitly in each protected connection file. The API
   accepts connect ≤5 s, command ≤30 s and pool ≤8; worker files accept ≤5 s,
   ≤5 s and ≤2 respectively. Process values must stay within the qualified bounds.
3. Apply the reviewed schema and target binary together. Existing workspaces get
   explicit carried-forward operating baselines; fresh provisioning calls
   `security.initialize_operating_policies` before issuing its invitation.
   Missing policy refuses. A new API process fences/interrupts its predecessor's
   work through the existing worker-generation contract. D302 introduced
   `turns_v12` admission; subsequent reviewed migrations advance the required
   runtime to [the current workspace contract](assistant-workspace.md),
   `turns_v24` (migration 0528, D562). A retried request in its current form replays its first
   outcome; one kept in a form a later release removed is refused.
4. Render a private gateway file using the same target `host.json` and a private
   JSON file containing the seven operator placeholders:
   `python3 tools/gateway_configuration.py --host /private/host.json --values /private/gateway-values.json --output /private/nginx.candidate.conf`.
   Validate with the target nginx before installation. The renderer derives body
   bytes, refusal messages and a read timeout above the extended API deadline,
   with a fixed 20-second minimum for the existing stream heartbeat protocol.
   Review the installed configuration hash and deployment baseline explicitly.
5. Rollback is a paired image/configuration transition. Earlier binaries reject
   the new `limits` member, and the earlier invitation claim/reset and assistant
   admission contracts are intentionally closed by these migrations. Restore
   that image's exact host configuration before restarting it; do not claim full
   recovery from an authentication-page smoke test. Authenticated financial reads
   and required account workflows must be separately qualified for the selected
   prior image/schema, or keep the target stopped until a compatible repair.

`tools/check_release_docker.py` requires `--previous-process-limits absent|named`
in addition to the existing prior credential-key contract. It preserves the prior
host file and tests restoring that file with the prior image. That rollback smoke
checks authentication-page availability and anonymous denial only; it does not
qualify prior-image account claims/resets, assistant use or financial reads. The
attested prior-image Docker run remains a release prerequisite for this increment.

## Hosted capacity (D458)

D458 raises the API container's memory limit in `deploy/compose.yaml` above a
demo dataset's measured peak, and the ceilings of the request time limits. The
demo's whole load peaked at 2,231 MiB resident in the API, against its
3,072 MiB container. Its risk worker peaked at 1,003 MiB, measured with the
runtime's own settings on six processors. The hosted demo's risk worker runs
under a host-level unit outside this repository, with 1 GB of memory and one
processor, so that peak is at its limit; raising it is an operator step on the
host, and D458 sets no figure for it. The change is infrastructure: nothing takes
effect until the operator applies it, in this order. Each step names the check
its safety depends on and the way back.

Before starting:

- **Will the updater deploy this head?** A poll deploys a head only when its
  release's migration inventory and Compose hash equal the installed baseline
  (`migrations`, `composeSha256`), the installed Compose file and `host.json` match
  their recorded hashes and the database's schema fingerprint matches. Any other
  head fails a check and is quarantined on the first poll that finds its release.
  An installation whose schema is behind the release, such as one serving a D455
  or D456 maintenance image, goes through its schema window first, as for the
  [retained gas risk schema release](#retained-gas-risk-schema-release). These
  steps do not replace it.
- **Host memory.** While a candidate runs beside the serving API, the host needs
  memory for twice the API's limit plus the database's and the collector's, and
  the risk worker's unit as the operator sets it.
- **Command timeouts.** Compare `Command Timeout` in the API's runtime and
  authenticator connection files with the limits to be selected. Sign-out waits
  behind a slow request, and a shorter command timeout answers it with an error.

1. **Stop `openetrm-deployment.timer`** before the release carrying D458 is
   published, and keep it stopped until step 5. Then check that no poll is running
   (`systemctl is-active openetrm-deployment.service` shows `inactive`, not
   `activating`) and that the deployer's state receipt (`state.json`) shows a
   phase other than `switching`, `checking` or `blocked`. Recover such a switch
   with `--recover` before step 2: a poll refuses with "operator recovery
   required" while one is open, and once the new Compose file is installed,
   recovering that earlier target is held to its limits. A leftover `preparing`
   or `preflight` phase, from an interrupted candidate, needs nothing: `--recover`
   refuses it, and step 3's poll removes that candidate before anything else. Do
   not run a poll to clear it, since a poll before step 2 quarantines the
   published D458 head. Way back: start the timer again.
2. **Install the operator files from that release's commit:** `deploy/compose.yaml`
   (as `/etc/openetrm/release-compose.yaml`, the file the service units name),
   and `tools/deploy_release.py` together with `tools/release_bundle.py`, which it
   imports (in `/opt/openetrm/operations`). An older `release_bundle.py` can refuse
   a newer release, and an older deployer starts its candidate with 1 GiB whatever
   the Compose file says. Check: from a checkout of the same commit,
   `python3 tools/check_deployment.py --compose /etc/openetrm/release-compose.yaml`
   passes; it renders the installed file and requires the API's explicit memory,
   processor and process limits. Record the new
   `composeSha256`. The serving API is unchanged by this step. Way back: reinstall
   the previous three files and record the previous hash.
3. **Deploy the image with the timer still stopped:** run one poll with
   `sudo systemctl start openetrm-deployment.service`, leaving the time limits in
   `host.json` unchanged; earlier images refuse an ordinary limit above 15 s or an
   extended limit above 20 s, so the limits wait for step 4. The head refuses
   process limits version 1: if `host.json` still selects it, select version 2
   before this poll, as [Removed compatibility entry
   points](#removed-compatibility-entry-points) describes. A journal ending
   `DEPLOYMENT_SUCCEEDED <commit>` means the candidate ran under the new Compose
   limits and promotion recreated the API under them, both checked by the
   deployer. Any other ending leaves the earlier image serving, or, after a
   switch, `blocked` for the recovery above.
   - A candidate the host records under other limits than the rendered ones is
     the host's doing, not the release's. The deployer removes it and backs off
     without quarantining the head, and the journal shows the differing limits,
     for example `DEPLOYMENT_FAILED HostResourceMismatch: the host records the
     candidate under other limits than the rendered API: PidsLimit None
     (rendered 128)` from a daemon that dropped the process limit. Check what the
     daemon applies: `docker create
     --network none` any local image with the rendered `--memory`, `--cpus` and
     `--pids-limit`, read `docker inspect --format '{{.HostConfig.Memory}}
     {{.HostConfig.NanoCpus}} {{.HostConfig.PidsLimit}}'`, then `docker rm` it. A
     poll before `retryAfter` in `state.json` prints only `DEPLOYMENT_BACKOFF`; the
     wait starts at 2 minutes and doubles up to 1 hour. Each retry downloads the
     release again (up to 768 MiB) and loads and saves its image, so while the
     timer runs, a mismatch that persists costs that once an hour until the host
     is fixed.
   - A switch blocked because the promoted API runs under other limits is resolved
     by recreating the API under the installed Compose file,
     `sudo docker compose --env-file /etc/openetrm/compose.env -f /etc/openetrm/release-compose.yaml up -d --no-deps --force-recreate api`,
     confirming that `docker inspect --format '{{.HostConfig.Memory}} {{.HostConfig.NanoCpus}} {{.HostConfig.PidsLimit}}' <API container>`
     shows the rendered limits, and only then running `--recover`, which refuses
     the new image while they differ. If the recreated API still runs under other
     limits, return to the previous image with the D302 paired rollback and run
     `--recover`: it records the previous image as active and quarantines the
     head.

   Check before step 4: the deployer's state receipt (`state.json`) names this
   commit as `activeCommit`, and
   `docker inspect --format '{{index .Config.Labels "org.opencontainers.image.revision"}}' <API container>`
   prints a commit that contains D458 (`git merge-base --is-ancestor <D458 commit> <printed commit>`).
   Way back: there is no automatic rollback. To return to the earlier image, use
   the D302 paired rollback: its `host.json` is still in place, unless this step
   replaced a version 1 file; restore that file and its hash first. To return to
   the earlier memory limit as well, reinstall the previous Compose file, record
   its hash and recreate the API with
   `sudo docker compose --env-file /etc/openetrm/compose.env -f /etc/openetrm/release-compose.yaml up -d --no-deps api`.
   Keep the timer stopped until the new Compose file is installed again: every
   later release carries it, so against the previous hash each would be
   quarantined.
4. **Select the longer limits, gateway first:**
   1. Write the target `host.json` with the new `limits` (at most 29 s ordinary and
      35 s extended). From it, render the gateway with `tools/gateway_configuration.py`,
      validate the result with the target nginx (`nginx -t`), install it and reload
      nginx. Its read timeout becomes the extended limit plus the response grace,
      40 s at 35 s and 5 s, which also covers the limits still running. The way back
      is the previous rendered file, reloaded.
   2. Only then install that `host.json`, record `hostConfigurationSha256` and
      restart the API (`docker restart <API container>`). A gateway still rendered
      from the earlier limits would cut requests longer than its read timeout (25 s
      at 20 s and 5 s) with a bare 504. Check: the container keeps running with a
      steady restart count (`docker inspect --format '{{.State.Running}} {{.RestartCount}}'`),
      its log has no "Supply limits" refusal, and the public site answers. Way back:
      restore the previous `host.json` and its hash and restart the API. The new
      gateway can stay, since its read timeout covers the earlier limits.
5. **Start `openetrm-deployment.timer` again** only once step 4's hash is
   recorded and the site serves.

Risk history reads, risk job submissions and a whole-firm Blotter read at a close
stay slow on the demo dataset on two processors; the longer limits only stop them
being cancelled at 15 s. Their speed is an open performance item.

## Historical database patch qualification (PostgreSQL 18.6 to 18.7)

The following records the earlier 18.6-to-18.7 patch procedure and its checks.
Current `deploy/compose.yaml` and the CI dependency lock select stock 19.0.
An existing 18 cluster must follow the [major-upgrade contract](postgresql-upgrade.md);
recreating its container with the current image is not an upgrade procedure.

The earlier Compose file pinned the stock `postgres:18.7-bookworm` image by its
index digest in place of 18.6, alongside the then-current
[dependency lock](ci-dependencies.md). That change was infrastructure. A release
carrying it has a Compose hash that differs from an installed 18.6 baseline, so
the updater quarantines that head unless `openetrm-deployment.timer` is stopped
before the release is published and the Compose file and its `composeSha256` are
installed as in steps 1 and 2 of [Hosted capacity](#hosted-capacity-d458). The
updater switches only the API with `--no-deps`, and a database restart during a
switch blocks further automatic switches. A serving database therefore stays on
18.6 until its container is recreated from the installed file. Once that file
is installed, a `docker compose up` that names `api` without `--no-deps`, or
names no service, recreates the database on 18.7. Run none outside the window.

Moving between 18 patch releases needs no dump and restore. A disposable check
initialized the 18.6 image with this file's database settings, wrote synthetic
rows, stopped the server cleanly and started the 18.7 image on the same data
directory. The system identifier, data checksums, commit timestamp tracking and
UTC setting were unchanged, the rows read back identically, `pg_checksums`
reported no bad block, and both images report collation version 2.36. A second
check did the same after applying `db/bootstrap.sql` and all 411 migrations: the
18.7 server started without error and reported the same index inventory.

The 18.7 release notes ask for a `REINDEX` of btree indexes on `bpchar` columns
declared without a length, of `pg_trgm` GiST indexes, and of GIN indexes
suspected of earlier damage. The migrated schema has only btree indexes, no
`bpchar` column and no extension other than `plpgsql`, so its definition
requires none. They also name TOAST indexes damaged by an earlier `REINDEX
CONCURRENTLY`. That depends on what was run on the installation, not on the
schema; nothing in this repository runs it. The notes say incremental backups
taken before the update should not be trusted; an installation that uses them
takes a new full backup afterwards.

Whether the recorded `schemaSha256` survives the change depends on the
installed deployer. The schema dump's header names the server and `pg_dump`
versions, and on the migrated disposable database those two lines were the only
difference between the images besides the random key. A deployer from before
D463 hashes them. Once the database is on 18.7 its recorded fingerprint no
longer matches, and each head the updater tries fails its schema check and is
quarantined until the fingerprint is recorded again. The journal names only the
error class, so this reads the same as real schema drift. The D463 deployer
leaves the two lines out, so the fingerprint it records is the same under both
images.

The installation's own window is not qualified here. As for a schema window,
stop the API and background writers and retain a verified backup before
recreating the database container. Before restoring the updater, confirm the
server version, the unchanged system identifier and public readiness, and
compare the schema dump with the one taken before the change. Record
`schemaSha256` again unless the D463 deployer and a fingerprint it produced are
already installed. An installation using the optional worker database transport
also confirms that its `DATABASE_ADDRESS` still reaches the recreated container.
