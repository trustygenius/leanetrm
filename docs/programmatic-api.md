# Programmatic API (v1)

> **Status:** Merged on master in PR #484 (deployment qualification is separate). Migration `0483_programmatic_api_tokens.sql`, the `/api/admin/tokens*` administration endpoints, the `/api/v1/*` stateless read/risk surface and the OpenAPI 3.1 schema contract are verified locally against PostgreSQL 19 in both disposable preview and hosted HTTPS modes.

## 1. Purpose and design boundary

The v1 programmatic API exposes OpenETRM's existing managed market, trading and portfolio risk operations to external scripts, notebooks and services without browser cookies, `PreviewSession` state or CSRF tokens.

Every programmatic request:

- authenticates with an admin-issued scoped bearer token (`Authorization: Bearer oet_<64 lowercase hex>`);
- binds a fresh, short-lived PostgreSQL `security.request_contexts` capability per transaction through the isolated `openetrm_authenticator` login;
- executes on `openetrm_runtime` under forced Row-Level Security (RLS) and the **live intersection** of the token's explicit v1 scopes and the principal's current role grants;
- resolves explicit temporal and knowledge coordinates (`current`, `at`, or `end_of_day`) per request with zero in-memory session state and zero silent defaults.

No separate calculation engine or client-side business logic is introduced. Exact decimal values (`ExactDecimal`), UTC microsecond instants, D375 close-in-force knowledge cutoffs and D238 request idempotency are enforced by the same managed backend and PostgreSQL rules that back the workbench.

## 2. Authentication, token custody and lifecycle

### 2.1 Principals and login kinds

Administrators holding both `ManageIdentities` and `ManageAccess` can issue tokens for enabled **`human`** (`human_interactive`) and **`service`** (`service_credential`) members of the workspace who have a single exact `security.identity_bindings` record under the workspace's `identityIssuer`. Agent principals (`agent`) are refused (`422 api_token_principal`); agents continue to use delegated assistant grants.

In hosted mode, `POST /api/admin/create` continues to refuse `kind: "human"` (`403`, requiring a private invitation) while permitting administrators to create non-administrative `kind: "service"` principals bound to the installation's `identityIssuer`. Because hosted service accounts cannot interactively sign into `/auth/login`, hosted `POST /api/admin/create` and `POST /api/admin/update` refuse assigning the `access_administrator` role to `service` principals (`422 admin_input`).

### 2.2 Storage, hashing and database isolation

Migration `0483_programmatic_api_tokens.sql` adds two private tables owned by `openetrm_security_owner` with `ENABLE ROW LEVEL SECURITY` and `FORCE ROW LEVEL SECURITY` and zero direct grants to `openetrm_runtime`, `openetrm_authenticator` or `PUBLIC`:

- `security.api_tokens`: stores only `token_prefix` (`oet_<8 hex>`) and `token_digest` (64-character lowercase SHA-256 hex digest of the ASCII bearer token), bound via foreign keys to `security.workspaces`, `security.workspace_memberships` and `security.identity_bindings(issuer, subject)`. Token names and revocation reasons require plain text without control characters. A `guard_control_change` trigger serializes changes on `security.epoch`.
- `security.api_token_audit`: append-only, immutable audit log (`issued`, `revoked`, `disabled`) guarded by `market_data.guard_knowledge_receipt()` against `UPDATE` and `DELETE`.

The raw secret (`oet_` + 32 cryptographically random bytes encoded as 64 lowercase hex characters) is returned **exactly once** on the initial non-replayed creation response. It is never stored, logged, or echoed on idempotent replays or directory listings.

### 2.3 Scopes, live permission intersection and risk job fencing

V1 tokens accept 1 to 3 distinct scopes matching the exact permissions actively consumed by `/api/v1/*`:

`ReadMarketData`, `ReadTrades`, `RunScenario`.

Unconsumed scopes (`ReadJobs`, `ReadTradeParties`, `RunDealRisk`, `RunValuation`, `ReadGasOwnedHoldings`, `ReadGasOperations`, etc.) and all write, booking, amendment, import and administrative permissions (`BookTrade`, `AmendTrade`, `ImportObservations`, `ManageAccess`, `ManageIdentities`, etc.) are rejected at the API layer, table `CHECK` constraint, `security.issue_api_token`, `security.has_permission(text)` and `security.authority_until(text)`.

At issuance, the target principal must currently hold every requested scope (`422 api_token_scope_unavailable` otherwise). At every request, `security.has_permission(text)` evaluates the live intersection:

$$\text{effective}(t, p, \text{now}) = \text{principal\_has\_permission}(p, \text{now}) \land (p \in t.\text{scopes}) \land (p \in \text{V1AllowedScopes}) \land (t.\text{revoked\_at} \text{ is null}) \land (t.\text{expires\_at} > \text{now})$$

`security.authority_until(text)` enforces the same scope intersection, returning `'-infinity'` for any out-of-scope permission and clamping in-scope authority deadlines to `least(base_until, token.expires_at)`.

Durable risk jobs submitted via `/api/v1/risk/jobs` record `risk.jobs.api_token_id` (mutually exclusive with `delegation_id`). `risk.authorized(risk.jobs)` and `risk.bind(uuid, uuid)` fence queued and running token-submitted jobs against token revocation, expiry and principal/membership disabling, and attach `api_token_id` to worker `security.request_contexts`. `risk.owner(uuid)` and `risk.list(uuid, text)` enforce `security.has_permission('ReadGasOwnedHoldings')` and `security.has_permission('ReadGasOperations')`, so browser-submitted gas-holdings or gas-operations risk jobs are never visible, readable or cancellable through API tokens.

Shrinking a principal's role grants narrows active tokens immediately. Revoking a token or disabling either the principal (`security.principals.enabled = false`) or its workspace membership (`security.workspace_memberships.enabled = false`, via automatic revocation triggers recording `principal_disabled` or `membership_disabled` in `security.api_token_audit`) invalidates the token immediately (`401 api_token_invalid`).

### 2.4 Cookie isolation, CSRF and rate limiting

- `/api/v1/*` **never** accepts browser session cookies (`openetrm_preview`, `__Host-openetrm_account`, `__Host-openetrm_workspace`). In hosted mode, `/api/v1` bearer middleware runs before cookie authentication and skips `UseAuthentication()` on `/api/v1/*`, so cookies sent to `/api/v1/*` never touch `security.hosted_session_info` or emit `Set-Cookie`. A valid browser cookie without a valid `Authorization: Bearer` header receives `401 api_token_required` with `WWW-Authenticate: Bearer realm="OpenETRM"`.
- Non-`/api/v1/*` routes (including `/api/admin/tokens*` and all write/booking endpoints) **never** accept bearer tokens. Database administration functions also enforce `c.api_token_id IS NULL`.
- `/api/v1/*` skips browser CSRF validation and mandatory `Origin` headers (since cookies are never authenticated there), while rejecting any supplied mismatched `Origin` or invalid `Host`/scheme with JSON `403 origin_denied` and setting `Cache-Control: no-store`.
- In hosted mode, failed bearer authentication attempts are bounded by a fail-closed sliding-window limiter (`limits.signInAttemptsPerMinute` per minute) with IPv6 `/64` prefix normalization, a bounded 4096-key overflow bucket and a global ceiling (`signInAttemptsPerMinute * 64`), returning `429 rate_limited` before hitting the database once exceeded.

## 3. Administration routes (browser session + CSRF only)

| Method & Path | Required permissions | Purpose |
| --- | --- | --- |
| `GET /api/admin/tokens` | `ManageIdentities`, `ManageAccess` | List up to 512 latest workspace tokens (metadata/prefix only, never secrets), allowed scopes, max lifetime (366 days) and the latest 100 audit entries. |
| `GET /api/admin/tokens/schema` | `ManageIdentities`, `ManageAccess` | Return the live OpenAPI 3.1.0 contract document (`ProgrammaticSchema.Build()`, identical to `GET /api/v1/schema`) for browser-session inspection inside **Administration → Users & access** without requiring an active bearer token. |
| `POST /api/admin/tokens` | `ManageIdentities`, `ManageAccess` | Issue a scoped token (`operationId`, `principalId`, plain-text `name` without control chars, `scopes`, explicit UTC `expiresAt` within 366 days). D238 idempotent: exact replay returns `{ token: null, replayed: true, record }`; changed payload with same `operationId` returns `409 api_token_conflict`. |
| `POST /api/admin/tokens/{id}/revoke` | `ManageIdentities`, `ManageAccess` | Revoke a token immediately (`operationId`, plain-text `reason` without control chars). D238 idempotent (`409 api_token_conflict` on changed payload; `404 api_token_not_found` if absent). |

## 4. Stateless temporal context and close resolution

Every read endpoint under `/api/v1/*` requires an explicit non-null `context` object:

- `{"mode": "current"}` — evaluates against current certified knowledge (for trading/risk reads, captures current knowledge in a short first transaction so the D420 publication advisory lock is released before heavy valuation). No historical fields may accompany `current`.
- `{"mode": "at", "effectiveOn": "YYYY-MM-DD", "knownAt": "YYYY-MM-DDTHH:MM:SS.ffffffZ", "knownThrough": <optional int>, "restoreKey": <optional 64-hex>}` — pins exact commit-certified knowledge at `knownAt` (D375).
- `{"mode": "end_of_day", "effectiveOn": "YYYY-MM-DD", "timeZone": "<IANA zone>", "knownThrough": <optional int>, "restoreKey": <optional 64-hex>}` — resolves end-of-day in the named IANA time zone.

Callers needing coherent multi-page reads, repeatable cross-endpoint analysis or durable risk job submission first call `POST /api/v1/contexts/resolve` (which requires explicit `effectiveOn` in all modes) and reuse the returned `effectiveOn`, `knownAt`, `knownThrough` and `restoreKey` in `mode: "at"`. Durable risk jobs (`POST /api/v1/risk/jobs`) strictly require `mode: "at"` so D238 retries stay deterministic even on an in-progress business day where `end_of_day` would shift with new publications. Because context IDs are deterministic hashes of `(catalog, effectiveOn, knownAt)`, resolved contexts remain valid across server restarts and concurrent requests on the same token never interfere.

Recorded closes follow D375: under any context cutoff, `POST /api/v1/closes` and `POST /api/v1/curves/history` consider only in-force recorded closes known at that cutoff (replaced closes are excluded and inspected via `POST /api/v1/closes/history`), and every read taking `closeId` enforces `SelectedClose.RequireInForce` (`422 close_replaced` if replaced at that cutoff).

## 5. Programmatic endpoint reference (`/api/v1/*`)

The live, machine-readable OpenAPI 3.1.0 contract (including `x-required-permissions`, `x-contracts` and `additionalProperties: false` request schemas) is served at `GET /api/v1/schema`.

| Method & Path | Required v1 scopes | Description |
| --- | --- | --- |
| `GET /api/v1/whoami` | *(any valid token)* | Returns workspace identity, token metadata, principal info and live `effectivePermissions`. |
| `GET /api/v1/schema` | *(any valid token)* | Returns the OpenAPI 3.1.0 contract JSON for `/api/v1/*`. |
| `POST /api/v1/contexts/resolve` | `ReadMarketData` | Resolves deterministic temporal/knowledge coordinates (`context`, `coverageFrom`, `certifiedThrough`, `restoreKey`). |
| `POST /api/v1/closes` | `ReadMarketData` | Lists in-force durable recorded closes under `context` with explicit `limit` (1–128). |
| `POST /api/v1/closes/history` | `ReadMarketData` | Reads `inForce`, `replaced` and `revision` for the requested session and day under `context`. Revision starts at 1, counts only visible recordings and is null without a close in force. Historical entries have `recordedBy: null` because display names reflect current membership. |
| `POST /api/v1/market/navigation` | `ReadMarketData` | Reads visible curves, definitions and display metadata under `context` and optional `closeId`. |
| `POST /api/v1/curves/evaluate` | `ReadMarketData` | Evaluates a commodity or rate curve at `closeId` and `context` (optional `includeSources`, `contractDisplay`, `sourceScope`, `definitionScope`). |
| `POST /api/v1/curves/shapes` | `ReadMarketData` | Reads contract price shapes for 1–64 distinct curves at `closeId` and `context`. |
| `POST /api/v1/curves/history` | `ReadMarketData` | Reads contract or rate-tenor history across visible in-force closes under an explicit `revisionPolicy` (`exact_snapshot_pins_v1` or `as_known_at_cutoff_v1`). |
| `POST /api/v1/trading/directory` | `ReadMarketData`, `ReadTrades` | Reads visible books, portfolios and trade parties at `closeId` and `context`. |
| `POST /api/v1/trading/positions` | `ReadMarketData`, `ReadTrades` | Reads paged retained booking facts (`bookIds`, `portfolioIds`, explicit `offset >= 0`, `limit` 1–64). |
| `POST /api/v1/trading/blotter` | `ReadMarketData`, `ReadTrades` | Evaluates the trading blotter (`view`, including optional [trade filters](blotter-workbench.md#scope-and-personal-sidebar-views) with optional `stages` and `revisions` arrays) with exact pricing and measures. |
| `POST /api/v1/trading/swaps/read` | `ReadMarketData`, `ReadTrades` | Reads swap state, valuation and visible revision history (`tradeId`, optional `revision`). |
| `POST /api/v1/trading/futures/read` | `ReadMarketData`, `ReadTrades` | Reads futures state, valuation and visible revision history (`tradeId`, optional `revision`). |
| `POST /api/v1/risk/catalog` | `ReadMarketData`, `ReadTrades`, `RunScenario` | Returns available risk factors, scenario targets, pricing policies and limits for a portfolio scope. |
| `POST /api/v1/risk/calculate` | `ReadMarketData`, `ReadTrades`, `RunScenario` | Runs synchronous deterministic portfolio risk under explicit shocks and pricing policy. |
| `POST /api/v1/risk/jobs` | `ReadMarketData`, `ReadTrades`, `RunScenario` | Submits an idempotent durable portfolio risk job (`requestId`, explicit pinned historical `at` context; rejects `current` and `end_of_day` with `422 risk_job_context`). |
| `GET /api/v1/risk/jobs` | `ReadMarketData`, `ReadTrades`, `RunScenario` | Returns a JSON array of retained portfolio risk job summaries owned by the authenticated principal (excluding gas-holdings/gas-operations jobs). |
| `GET /api/v1/risk/jobs/{id}` | `ReadMarketData`, `ReadTrades`, `RunScenario` | Reads status, metadata and result or artifact manifest for an owned risk job. |
| `GET /api/v1/risk/jobs/{id}/result/{digest}/{index}` | `ReadMarketData`, `ReadTrades`, `RunScenario` | Reads an indexed chunk of a retained risk report artifact. |
| `POST /api/v1/risk/jobs/{id}/cancel` | `ReadMarketData`, `ReadTrades`, `RunScenario` | Requests cancellation of an owned risk job. |

Where `risk/catalog` returns `volatilityDynamicsChoices`, a sensitivity or joint
request to `risk/calculate` or `risk/jobs` must state `volatilityDynamics`
(`sticky_strike_v1` or `sticky_moneyness_model_v1`); an omitted choice is
refused with `422 vol_dynamics`, never read as sticky strike. Where the catalog
offers none, and with parametric, historical, Monte Carlo or economic methods, a
stated choice is refused with `422 vol_dynamics_policy`. Sticky strike is a fixed
term of the parametric, historical and Monte Carlo methods: their results name
`sticky_strike_v1` and the sticky-strike measures wherever the choice would
apply. The schema leaves the field optional because the requirement depends on
the books and the method (D522, amended 2026-12-06).

## 6. Wire contracts and error responses

- **Numbers:** Financial values are exact base-10 decimal strings (`ExactDecimal`).
- **Timestamps:** Explicit UTC ISO-8601 instants ending in `Z` or `+00:00` with at most microsecond precision.
- **Strict JSON:** All request DTOs disallow unmapped properties (`[JsonUnmappedMemberHandling(Disallow)]`) and duplicate property names (`400 request_format`), and explicitly reject JSON `null` on required objects (`422`) or required arrays (`400`/`422`).
- **Structured errors:** Every handled failure returns JSON `{ "code": "...", "message": "..." }` (unmatched routes or unsupported HTTP methods return standard HTTP `404` / `405`):
  - `400` (`request_format`) — malformed JSON, missing required property or unmapped field.
  - `401` (`api_token_required`, `api_token_invalid`) — missing, malformed, expired, revoked or disabled bearer token (`WWW-Authenticate: Bearer realm="OpenETRM"`).
  - `403` (`access_denied`, `origin_denied`) — missing scope/role permission, resource RLS denial or mismatched `Origin`/host/scheme.
  - `404` (`api_token_not_found`) — unknown token ID on revocation.
  - `409` (`api_token_conflict`, `risk_job_conflict`) — idempotent command ID reused with different inputs.
  - `422` (`api_token_*`, `temporal_context`, `knowledge_coverage`, `risk_job_context`, `close_replaced`, `api_input`, `risk_input`, `blotter_view`, etc.) — explicit contract, policy or temporal refusal.
  - `429` (`rate_limited`) — hosted failed-bearer rate limit exceeded.
  - `503` (`api_token_outcome_unknown`, `risk_job_outcome_unknown`) — indeterminate transport/timeout outcome; retry with the exact original `operationId`/`requestId`.

## 7. Non-goals and remaining limitations

- **Read and risk scope only in v1:** Trade booking, trade amendments, market/reference authoring, fact imports and administration mutations are deliberately excluded from `/api/v1/*`.
- **Admin UI (merged on `master`):** **Administration → Users & access** (`web/src/api-tokens-view.ts`, wired into `web/src/admin-view.ts`) provides token issuance for enabled `human` and `service` accounts with explicit scope checkboxes, DST-safe `zonedInput` expiry, D238 retry/discard, one-time secret reveal before refreshing the directory (retained if that refresh fails, wiped on dismiss, leave, denial, clear or reset), filterable token and audit grids with collapsed audit details, inline revocation, and an on-demand OpenAPI 3.1 contract explorer backed by `GET /api/admin/tokens/schema` (generating `$OPENETRM_TOKEN` curl templates without embedding issued secrets).
- **Audit consolidation:** `security.api_token_audit` is exposed through `GET /api/admin/tokens` and is not yet unioned into the `security.access_audit` CSV export (D504).
- **External IdP / workload federation:** OIDC/OAuth client-credentials exchange, external enterprise SSO federation, mTLS client certificates and per-token IP allowlists are outside this repository's plan; built-in accounts, roles and scoped bearer tokens cover core authentication.
- **Scope:** `/api/v1/*` and `/api/admin/tokens*` are mounted on the primary baseline/hosted workspace (`/api`), not on the `/examples/exchange/api` demonstration prefix (where the admin token card hides cleanly on `404`).

## 8. Rate-limit verification

Controlled-clock managed checks pin the failed-bearer threshold and the decay
of the previous minute's bucket. The hosted HTTPS check sends a bounded short
burst of invalid tokens and requires an actual `429 rate_limited`, with every
unthrottled request still refused as `401 api_token_invalid`. It does not count
an earlier cookie-isolation probe as a full failure after minute rollover.
The burst must finish before half the time needed to decay one failure; an
absent limiter, an accepted token or a burst too slow to qualify is a failure.
