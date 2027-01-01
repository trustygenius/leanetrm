# Issue reports

A signed-in person—or, when explicitly enabled, an authorized assistant—can
submit a report about the software either to the workspace's local PostgreSQL
database or to the installation's one configured public issue tracker, with
retained status and issue links (D467, D568). This document records what is
implemented, its contracts and what remains.

"Ticket" already means the deal ticket in this application, so the feature is
named for what it creates: an issue report.

## Implemented

| Part | State |
| --- | --- |
| Workspace policy: `disabled`, `review_required` or `automatic`, with explicit `destination` (`local_database` or `public_repository`) and a daily limit per person | Implemented (migrations 0414, 0534) |
| Local workspace storage in PostgreSQL (`stored_locally`), working without an external tracker connection | Implemented (D568) |
| Retained requests with replay, conflict and a shared daily bound across human and assistant submissions | Implemented |
| One admitted dispatch per attempt; uncertain outcomes; lookup, resend and abandon | Implemented |
| GitHub App adapter: scoped token, create issue, find issue by marker | Implemented |
| HTTP operations for people and workspace administrators (including reviewed local-to-public publication) | Implemented |
| Assistant drafting a report for the person's review and authorization (`propose_page_action`) | Implemented |
| Opt-in `submit_issue_report` agent tool for automatic assistant submission with local-only provenance | Implemented (D568) |
| Browser screens: policy form, workspace administrator reports table with row details and publish controls, and Report an issue dialog | Implemented |
| Shared browser acceptance and feature-video flow (`tests/browser/issue-reports-flow.mjs`) | Implemented (D568) |
| Hosted installation wiring for the external tracker connection | Not implemented |

Local checks use a loopback synthetic tracker and disposable databases. No real
tracker has been called and no hosted installation is qualified.

## What it does not do

Creating an issue does not assign anyone, promise a fix, open a pull request,
merge code or deploy anything. Those remain the repository's ordinary workflow.

## Policy

An administrator holding `ManageIssueReporting` saves an explicit policy
revision for the workspace.

| Mode | Destination | Behavior |
| --- | --- | --- |
| absent | — | Nothing can be submitted. No mode or destination is assumed |
| `disabled` | `null` | Nothing can be submitted (`dailyLimit` is `null`) |
| `review_required` | `local_database` or `public_repository` | A person submits text they have read; assistants can draft reports for human authorization. `dailyLimit` (1 to 50) bounds each person's requests in any 24 hours |
| `automatic` | `local_database` or `public_repository` | People can submit, and assistants holding the opt-in `submit_issue_report` tool and a covering user grant can submit directly to the chosen destination under the same `dailyLimit` (1 to 50 per person in any 24 hours) |

Revisions are immutable and numbered. A save names the version it expects.
Saving the facts already in force records the request and creates no revision.
The same request identity returns its first result; with different content it
conflicts.

## Tracker connection

The external tracker connection is private installation configuration, not
workspace data. Under `local_database`, reporting works without it. Under
`public_repository` (and when an administrator publishes a local report to the
public repository), the API reads the file named by
`OPENETRM_ISSUE_TRACKER_CONFIG`; without it those operations answer
`issue_tracker_unconfigured`. Every member is required:

| Member | Meaning |
| --- | --- |
| `repository` | The one `owner/name` reports go to |
| `appId` | The GitHub App's client ID or app ID |
| `installationId` | The app's installation that can reach the repository |
| `privateKeyFile` | Absolute path of the app's RSA private key in PEM form, readable by its owner only |
| `apiVersion` | The dated REST API version to request |
| `connectSeconds` | 1 to 10 |
| `responseSeconds` | 5 to 60; bounds one whole exchange, token included |
| `maximumResponseBytes` | 2,097,152 to 16,777,216; one page of a listing must fit |

The API does not start with a file that is incomplete, a key that is not a
private RSA key, or a key file others can read.

The app needs the Issues permission on that repository and nothing else. For
each exchange the adapter signs a short-lived assertion, obtains an installation
token limited to `issues: write` on the one repository, uses it and discards it.
Neither the key nor a token enters a response, a log, the browser or model
context. Nobody chooses a repository per request: the model, the person and the
workspace administrator cannot redirect a report.

`OPENETRM_ISSUE_TRACKER_CHECK_ENDPOINT` redirects the adapter to a loopback
origin for owned checks, under the same rule as the provider check endpoint. A
deployment whose serving API names it is refused.

## Operations

Each report is returned with its destination, repository (when applicable),
local provenance summary (`submittedBy`, `agentName`, `agentVersion`,
`sourcePage`), state, attempt, issue number and link, error code and
`decisions` (or `adminDecisions` on workspace administrator views): what may
still be decided, as the server sees it. `marker` is never returned on any
view.

All HTTP routes below require a signed-in human acting for themselves. An
agent's delegated context is refused on every human and administrator route.

| Route | Permission | Result |
| --- | --- | --- |
| `GET /api/settings/issue-reports` | `ManageIssueReporting` | Configured repository, current policy and its last 20 revisions |
| `POST /api/settings/issue-reports` | `ManageIssueReporting` | Saves a policy revision (`mode`, `destination`, `dailyLimit`) |
| `GET /api/settings/issue-reports/reports` | `ManageIssueReporting` | Paged workspace-wide reports (`limit` 1–100, `offset` ≥ 0), backend state totals, full descriptions, local provenance and `adminDecisions` |
| `POST /api/settings/issue-reports/publish` | `ManageIssueReporting` | Admits and dispatches a `stored_locally` (or previously `failed`) local report to the configured public repository, stripping all local provenance |
| `POST /api/settings/issue-reports/reconcile` | `ManageIssueReporting` | Looks for an unconfirmed workspace report in the tracker |
| `POST /api/settings/issue-reports/resolve` | `ManageIssueReporting` | `resend` or `abandon` an unsettled workspace report |
| `GET /api/issue-reports` | `SubmitIssueReports` | Configured repository, current mode and destination, and the person's latest 25 reports |
| `POST /api/issue-reports` | `SubmitIssueReports` | Retains a local report (`stored_locally`) or retains and sends a public report |
| `POST /api/issue-reports/reconcile` | `SubmitIssueReports`, owner of the report | Looks for an unconfirmed public report in the tracker |
| `POST /api/issue-reports/resolve` | owner of the report; `resend` also needs `SubmitIssueReports` | `resend` or `abandon` a public report that is not settled |

The six human role templates hold `SubmitIssueReports`. Access administrator
holds `ManageIssueReporting`. Migration `0534` grants `SubmitIssueReports` to
`agent_reader` solely so an opt-in agent version enabling `submit_issue_report`
can receive an explicit user grant covering `SubmitIssueReports`;
`ManageIssueReporting` stays administrator-only and human/administrator routes
still refuse delegated contexts.

A report has a `kind` (`bug`, `request` or `question`), a single-line `title` of
at most 120 characters and a `body` of at most 4,000. Each must contain a
visible character. Control characters and characters that reorder or break a
line invisibly are refused; a body may hold tabs and line breaks. When posted to
the public repository, the issue's title is the report's title and its body is
`Kind: <kind>`, the report's body and a hidden marker line, with nothing else
added.

## The assistant

The assistant reaches issue reports in two distinct ways:

| Path | Effect | Gates |
| --- | --- | --- |
| `issue-reports_v1` (via `read_page_operation` under `issue_reports`) | Reads the person's own reports, current mode and destination | `UseAssistantWorkspace` + `SubmitIssueReports` |
| `issue-reports_command_v1` (via `propose_page_action` under `issue_reports`) | Drafts a report for human review and authorization; sends nothing on its own | `UseAssistantWorkspace` + `SubmitIssueReports` + separate human authorization |
| `submit_issue_report` (`issue_reports.submit_v1`, D568) | Submits a report directly to the workspace policy's destination | Agent version explicitly enables `submit_issue_report` + explicit user grant covering that exact version and `SubmitIssueReports` + D549 page settings allow it + workspace policy is `automatic` |

**Drafting for review (`propose_page_action`).** The assistant prepares the
draft and nothing is stored or sent. The person opens **Review assistant
proposal**, which states the current destination (either the workspace's local
database, the configured public repository, or that reporting is disabled),
reads the exact kind, title and body, ticks the authorization and presses
**Authorize change**. Submission then runs under the person's own sign-in,
retaining server-verified `assistant_reviewed` provenance locally in PostgreSQL
(never sent to GitHub). Authorizing the same draft again answers with its first
outcome: the draft's request identity is derived from its turn and step. A draft
does not outlive a disabled policy.

**Direct automatic submission (`submit_issue_report`).** Adding
`submit_issue_report` to an agent version in **AI settings → Agents** requires
each user to grant that exact version explicitly (`assistant.covering_grant`
never widens an earlier grant). D549 page settings can also deny
`submit_issue_report` globally or on specific pages. On a multi-panel turn
(D562) the report's page is the focused panel's page: it is recorded as
`source_page` and its setting, or else the application's, decides the
recheck. When invoked during a running turn:

- the tool input accepts only `kind`, `title` and `body` (no repository or
  destination) within the 8,192-byte tool-step bound;
- the request identity is derived deterministically from the turn ID and step
  number;
- `assistant.request_agent_issue_report` rechecks live delegated
  `SubmitIssueReports` authority, turn fencing, agent-version tool membership,
  workspace `automatic` policy and the person's shared 24-hour `dailyLimit`;
- under `local_database`, it stores the report as `stored_locally` with
  `submitted_by = 'assistant_automatic'` and local provenance (`agent_id`,
  `agent_version`, `turn_id`, `turn_step`, `source_page`);
- under `public_repository`, it atomically admits attempt 1 (`dispatching`),
  calls `GitHubIssues.Create` without local provenance, and records the factual
  tracker answer through `assistant.complete_agent_issue_report` under the turn
  worker's fencing token (falling back to an unconfirmed result advising
  reconciliation rather than retry if recording cannot reach the database);
- the step records an `issue_report_access` read-source check so revoking
  `SubmitIssueReports` hides retained answers that relied on it.

Looking a report up, resending it, giving it up, workspace policy changes and
administrator publication stay outside the assistant catalog; they remain human
controls.

Installations supply their own guidance for the assistant's tools, including
`tool:submit_issue_report`. None is installed by default.

## Screens

**Report an issue** is a button in the page header for anyone holding
`SubmitIssueReports` (whether or not an external tracker connection is
configured, so local workspace reporting is reachable immediately). It opens a
dialog with:

- the current destination notice (workspace local database, or the configured
  public repository) and a note when `automatic` mode is active;
- a kind with no preselected choice, a title and a description;
- a required confirmation that the person has read the text;
- the person's own reports, rendered with user-timezone timestamps, destination,
  assistant provenance summary when applicable, status, and issue link when
  created.

Each public-repository report offers the decisions the server lists for it:
**Look for it in the tracker**, **Send it again** and **Give it up** for an
unconfirmed report, and only the last for one that was never sent. When the
workspace has not turned reporting on (or chose `public_repository` without an
installation tracker connection), the dialog says so and offers no form. What
the person has typed stays in the form while they act on another report.

A request whose answer is lost keeps its identity in the browser session, so
**Retry original request** cannot create a second report or issue. It is
released when the server answers that it never retained the request.

**Issue reporting**, on **Users & access**, is the administrator panel for a
holder of `ManageIssueReporting`:

- the policy form: mode (`Off`, `Review required`, `Automatic`), explicit
  destination (`Local database` or `Public repository`), daily limit, guidance
  reminding administrators to also enable **Submit issue report** on intended
  agent versions in AI settings, a warning banner when combining `Automatic`
  with `Public repository`, current version and recent policy revisions;
- **Workspace issue reports**: a shared filterable table (`renderRegularTable`)
  with backend state totals, paging (`50` per page), and row-selection details
  showing verbatim title and description, submitter, source (`Direct`,
  `Assistant (reviewed)`, `Assistant (automatic)`), assistant name/version,
  originating page, timestamps in the user's time zone, collapsible **Audit &
  technical details** (keeping raw UUIDs and error codes out of primary text),
  reviewed **Publish to public repository** with an explicit public-posting
  confirmation checkbox for `stored_locally` / failed local reports, and
  administrator reconcile/resend/abandon controls for unconfirmed dispatches.

## Content and privacy boundary

A public tracker is readable by anyone. Reports intended for a public repository
should describe software problems with public or synthetic examples and omit
trades, counterparties, prices, credentials and account details. Nothing is
attached: no conversation transcript, log, credential, customer identity or
trading record.

Local provenance (`submittedBy`, `actorName`, `agentName`, `agentVersion`,
`turnId`, `turnStep`, `sourcePage`, `publishedByName`) is stored strictly in
PostgreSQL for workspace review and audit. It is never included in payloads sent
to GitHub, whether posted automatically or published later by an administrator.

Free text cannot be checked for private detail by a rule. Under
`review_required` (and administrator publication of local reports), the control
is that the person reads the verbatim text before confirming. Under `automatic`
with `public_repository`, the workspace administrator explicitly accepts direct
public posting for the agent versions on which they enable `submit_issue_report`.

## Delivery

A request moves through these states.

| State | Meaning | Settled |
| --- | --- | --- |
| `stored_locally` | Retained in the workspace PostgreSQL database only; never sent to a public tracker | yes (until an administrator chooses to publish it) |
| `pending` | Retained for public dispatch, not sent | no |
| `dispatching` | One send to the external tracker is admitted and may be in flight | no |
| `submitted` | The tracker confirmed the issue; number and link retained | yes |
| `failed` | The tracker did not create an issue; `errorCode` says why | yes (a local report whose publish failed may be published again by an administrator) |
| `uncertain` | A send may or may not have created an issue | no |
| `abandoned` | The person or administrator gave it up | yes |

1. **Request.** The request identity is scoped to the workspace and the person.
   The same identity with the same kind, title and body returns the retained
   report in its current state, also after the installation changed its
   repository. Different content under the same identity is
   `issue_report_conflict`. A new request needs an enabled policy and the person
   to be under the daily limit. It retains the policy version, destination and
   (for `public_repository`) the repository it was made for. Under
   `local_database`, it settles immediately as `stored_locally` with
   `repository = NULL` and `attempt = 0`.
2. **Admission.** For human `public_repository` requests, in its own transaction
   immediately before calling the tracker, the database rechecks the person's
   permission and current policy (`mode <> 'disabled'` and
   `destination = 'public_repository'`) and moves `pending` to `dispatching` as
   attempt 1, recording `first_dispatched_at`. For automatic assistant
   `public_repository` requests, retention, attempt-1 admission, `tool_steps`
   and `tool_read_access` (`issue_report_access`) commit atomically in one
   transaction. For administrator publication of a local report,
   `admit_issue_report_publish` checks `ManageIssueReporting` and that workspace
   reporting is not `disabled`, stamps `repository`, `published_by_id`,
   `dispatched_by_id` and a fresh `first_dispatched_at`, and moves
   `stored_locally` or `failed` to `dispatching`. A second caller is admitted
   nothing.
3. **Send.** The adapter creates the issue under its own time bound. Neither the
   caller leaving nor the request's time limit interrupts it.
4. **Outcome.** The answer is recorded for that attempt. Recording an outcome is
   a fact about a request already sent, so it checks neither the policy nor
   submission permission: personal completion still needs the person's session,
   workspace completion requires `ManageIssueReporting` or the administrator who
   admitted that single in-flight dispatch or lookup (`dispatched_by_id`,
   cleared immediately on completion), and automatic assistant completion is
   fenced by the turn worker's fencing token. If recording cannot complete, the
   report stays in flight and becomes `uncertain` after two minutes, so lookup
   can find its issue. A `submitted` outcome is accepted only with the retained
   repository's own page for that issue number.

The daily limit counts every request of the last 24 hours (human, reviewed
assistant and automatic assistant, across both destinations) except one
abandoned before it was ever sent. Failed reports count.

A local transaction cannot commit an issue in the tracker, so three cases stay
uncertain: a response lost after the request left, a server error, and a process
that stopped between admission and outcome. A dispatch admitted more than two
minutes ago with no outcome is treated as uncertain; the adapter's whole
exchange is bounded to at most 60 seconds.

An uncertain report is never sent again by itself, and it never returns to
`pending` or `stored_locally`.

- **Reconcile** looks in the tracker for the report's marker. It is admitted at
  most once a minute for each report. Found: the report becomes `submitted`.
  Otherwise the answer says whether the listing was `absent` (read to its end
  without the marker) or `incomplete`. Absence alone does not prove that
  creation failed.
- **Resend** is an explicit decision (by the report owner on public reports, or
  by an administrator on any unconfirmed report). It is admitted in one step, as
  the next attempt; a refusal leaves the report uncertain. It is refused with
  `issue_report_wait` until two minutes after the previous attempt was admitted,
  when that exchange can no longer be completing. The new attempt looks for the
  marker first and creates only when the listing is complete without it.
- **Abandon** settles a `pending` or `uncertain` report without sending.

Both decisions name the attempt they follow. Repeating one after it took effect
changes nothing and answers with the report as it now is.

### The lookup

The marker is published in the issue, so anyone can copy it once the issue
exists. The report's issue is therefore the oldest marked issue created since
five minutes before `coalesce(first_dispatched_at, requested_at)`—anchoring
locally stored reports to their first actual publish attempt rather than when
they were originally saved locally. A later copy is newer, and an older issue
edited to carry the marker was created too early.

The adapter lists the repository's issues and pull requests by creation time,
newest first, twenty to a page. The listing is complete at the first one created
before that moment, or at a short page. After fifteen pages without reaching
either it is `incomplete`, and so is any page that cannot be read exactly or
exceeds the byte bound. A marked issue counts only when the listing was
complete.

### Reading the tracker's answer

On a first attempt:

| Answer to the create request | Outcome |
| --- | --- |
| 201 with a positive number and the configured repository's own `https://github.com/<repository>/issues/<number>` link | `submitted` |
| 201 that cannot be read as that, any other 2xx, any 5xx, no answer in time, a response lost after sending, anything unexpected | `uncertain`, `outcome_unknown` |
| 429 | `failed`, `tracker_rate_limited` |
| Any other 3xx or 4xx | `failed`, `tracker_refused` |
| The connection was never made | `failed`, `tracker_unavailable` |
| The token was refused | `failed`, `tracker_authentication`; no create request is sent |
| The report was retained for another repository than the one now configured | `failed`, `tracker_repository_changed`; nothing is sent |

A later attempt follows one that may have created the issue. It can settle as
`failed` only after a complete listing without the marker and then a create
request the tracker provably did not carry out. If it cannot obtain a token,
cannot read the listing, or the configured repository changed, the report stays
`uncertain`.

Revoking a permission, revoking an agent grant, or disabling/switching the
policy stops reports that were not yet admitted. It cannot retract a request
already sent or remove an issue already created.

## Known limits

- The person's or administrator's HTTP session is held for the length of a
  tracker exchange, so their other requests wait while a report is being sent or
  looked up.
- An assistant's draft or automatic report is written by a model that may have
  read the installation's data in the same conversation. Under `review_required`
  and local-to-public publication, the control is human review of verbatim text;
  under `automatic` + `public_repository`, nothing checks free text for private
  detail before posting.
- The assistant's review cannot be the target of a walkthrough step.
- Only the latest attempt's admission time and code are retained for a report.
  There is no per-attempt history.
- A repository in which more than 300 issues and pull requests were created
  after a report's first dispatch cannot complete that report's lookup, and
  neither can one where a page of twenty exceeds the byte bound. Anyone who can
  post to a public tracker can cause either. The report stays uncertain and can
  be abandoned.
- A resend waits two minutes, but the tracker itself may complete or list an
  earlier request later than that. The lookup before a resend narrows this
  window; it does not close it.
- A tracker that answers 403 or 429 because of its own rate limits settles a
  first attempt as `failed`, which counts toward the person's daily limit.
- GitHub.com only; other hosts are not supported.
- Hosted installation wiring for `OPENETRM_ISSUE_TRACKER_CONFIG` remains
  unimplemented.

## Verification

Run from the repository root with stock PostgreSQL 19 and the pinned .NET SDK.

| Check | Covers |
| --- | --- |
| `tools/check_issue_reports.py --pg-bin …` | D541 pre-0534 upgrade conversion and unmodified command receipts, policy revisions with destination and automatic mode, authority, content rules, request replay and conflict, single admission, local storage and workspace admin publish/reconcile/resend/abandon lifecycle, outcomes and link rules, stale dispatch, wait before resend, bounded lookups, daily bound, recheck at dispatch, immutable revisions, no direct table or helper access |
| `dotnet run --project tests/OpenEtrm.Api.Checks -- --issue-tracker` | Key and settings admission, adapter requests, signed assertion, token scope, exact issue text, answer classification on first and later attempts, and lookup ordering, bounds and refusals |
| `tools/run_preview.py … --issue-report-check` | Policy, personal, local-database and workspace administrator HTTP routes against a loopback synthetic tracker, including lost answers, reconciliation and reviewed local-to-public publication |
| `tools/run_preview.py … --check --assistant-check` | Schema forced row security, runtime-executable operation set, `submit_issue_report` agent tool catalog and grant coverage, and delegated-agent refusal on human/admin issue-report routes |
| `tools/run_preview.py … --check --assistant-workspace-check` | Discovery of `issue-reports_v1`/`issue-reports_command_v1`, destination-aware Review, local and public drafted authorization, opt-in `submit_issue_report` gating (agent version, covering grant, D549 page settings, workspace policy, daily bound), automatic local and public submission with zero provenance in GitHub, uncertain automatic reconciliation, and admin publication |
| `tests/browser/issue-reports-flow.mjs` (via `--issue-report-check --browser-check` and `tests/browser/record-issue-reports.mjs`) | End-to-end UI flow: enabling automatic local-database policy, submitting a bug without an external tracker, inspecting the workspace table and row details, and keeping raw technical IDs inside Audit & technical details |
| `web/tests/issue-reports.test.mjs`, `web/tests/agent-grants.test.mjs`, `web/tests/agent-settings.test.mjs`, `web/tests/assistant-pages.test.mjs` | Policy form validation, personal and admin decisions, report statuses, local/public availability, destination review notices, tool labels and grant summaries |

`tools/run_preview.py … --with-issue-tracker` starts an interactive preview
connected to the synthetic tracker, to try the screens by hand.

All use synthetic data and disposable resources. Historical D467 baseline
results are recorded in [verification](verification.md#issue-reports-d467).

Not covered by a check: concurrent requests racing on the same report and the
24-hour roll-off of the daily limit. The synthetic tracker does not filter a
listing by time; the adapter check asserts the exact query instead.

The synthetic tracker ends the connection after each answer and says so in the
answer (`Connection: close`, checked by `tests/test_fake_http_servers.py`).
Without that, the API sends its next request on the connection that is closing,
and a request lost there is `uncertain`, as it must be: the API cannot know
whether it arrived.
