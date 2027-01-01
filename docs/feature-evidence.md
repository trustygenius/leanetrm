# Feature videos and local PR follow-up

## Scope and status

This repository implements short recordings of real frontend business workflows
(D558, merged on `master`). The first scenario (`party-revision`) creates a
synthetic legal entity, saves a later name revision, and refreshes its retained
history. It shares the same actions and assertions as the party acceptance suite.
This is developer/reviewer evidence; no application screen or business operation
is added.

For each new or materially changed GUI workflow, link a 30–90 second recording
under the PR description's **Feature evidence** heading, or start a line there
with `Not applicable:` and the reason. The
[Feature evidence check](#feature-evidence-check) enforces this for changes under
`web/src/`. One recording can cover a coherent
set of related changes. Backend-only changes, refactoring and changes with no
visible behavior need test evidence, not a manufactured UI demo. Apply this
across asset classes and markets. Do not make another application screen to
serve a recording.

Keep recordings factual: initial state, ordinary user actions, saved result and
where useful a refresh or retained history. Use neutral synthetic data, readable
pauses and plain captions. No promotional copy, customer data, credentials,
generated footage or edited-in outcomes. Video supplements behavioral checks;
it does not prove accounting correctness, authorization, performance or release
qualification by itself.

The `agent-access` flow compares a risk analyst with a trader who also holds
a gas operating permission and has granted consent. The operating-role
acceptance checks and the recorder share `tests/browser/agent-access-flow.mjs`.
The recording uses installed roles and a synthetic provider configuration.
It makes no model calls.

The `assistant-answer` flow shows a person's first question to the page
assistant: the consent, the answer with its steps, the page it opens, Back, and
the usage line. A loopback fake provider returns answers the flow scripts, so
the recording shows how the panel behaves and says nothing about how a real
model answers. The assistant panel's acceptance suite and the recorder share
`tests/browser/assistant-answer-flow.mjs`.

The `ask-view` flow enables Ask in the AI settings, signs in as a trader who
already allows one synthetic agent, asks a suggested question, follows the answer's
target with **Open in Traditional**, and reloads to show that the choice of view is
kept. The same loopback provider answers. The Ask view's acceptance suite and the
recorder share `tests/browser/ask-view-flow.mjs`.

The `appearance` flow opens a synthetic dashboard, switches among the three
themes, changes light and dark modes and reloads to verify the stored choice.
It shares `tests/browser/appearance-flow.mjs` with the dashboard acceptance suite.

The `gas-storage-activity` flow opens a synthetic booked storage contract
after three operating days. The operator records a statement, confirms the
monthly obligation, corrects one price and reviews the signed adjustment.
`tools/check_gas_storage_activity_browser.py` and the recorder share the
fixture and `tests/browser/gas-storage-activity-flow.mjs`. Only this disposable
fixture grants its trader the separate recording and posting permissions.

The `blotter-query` recorder uses the standard preview's synthetic closes
and futures and swap bookings in its disposable database. The recording starts
on **Find trades** with no position read. It selects multiple traded indexes,
then narrows to gas swaps. It clears Active, combines Expired with Amended
and returns to Active. It limits a new query to one book, an instrument
type and a trade reference, saves it as the opening view, and reloads. It closes Summary
and Charts, then restores the layout without repeating the position read.
It also opens Curves & prices, searches for power and requests all curves.
The recorder and the Blotter browser checks share
`tests/browser/blotter-query-flow.mjs`.

The dashboard workspace flow (`dashboard-widgets`) reuses
`tests/browser/dashboard-widgets-flow.mjs` from its acceptance checks. It adds
market, trade, delivery, selected power and status widgets, moves/resizes a card,
creates a dock split, resizes its divider and reloads the saved arrangement. The
recording shows the standard fixture's empty trade scope explicitly; the native
dashboard check also covers seeded trade-row inspection and narrow layouts. Both
select the fixture's example market date before opening dashboard widgets.

The workspace issue reporting flow (`issue-reports`, D568) reuses
`tests/browser/issue-reports-flow.mjs` and `tests/browser/record-issue-reports.mjs`.
It configures the workspace issue-reporting policy, submits a local issue report
through the Report an issue dialog and inspects the retained report in the
administrator table.

The `crude-store` flow starts from a synthetic purchase of 1,000 bbl of which 700
arrived. The Blotter says why it has no value, a risk analyst chooses the published
price of the barrels in store, the trade shows 7,000 USD marked incomplete, and a trader
records the release of the missing 300. The physical crude acceptance suite and the
recorder share `tests/browser/crude-store-flow.mjs`.

The crude parcel operational landed-cost flow (`crude-parcel-costs`, D573 merged
in PR #565, extended in F6 D599 in PR #600) reuses
`tests/browser/crude-parcel-costs-flow.mjs` from
`tests/browser/crude-parcel-costs-ui.mjs` and
`tests/browser/record-crude-parcel-costs.mjs`. It exercises book-coverage
proposal and independent human approval, parcel cost enrollment, reserved vs.
available stock (`100,000 / 75,000 / 25,000 bbl`) with full `7,100,000 USD`
stock retention before dispatch (CP01), native dispatches bridged via
`record_determination` (CP15), acquisition and inbound freight adoption,
Statement 1 retention, late freight actualization with dropped-reply reload
recovery through a historical view and **Working data**, Statement 2 and
Statement 1 immutability, live display time-zone
switching, read-only historical cutoff replay, and native operator visibility
separation without `ReadParcelCosts`.

The conflicting roles flow (`role-conflicts`, D651) reuses
`tests/browser/role-conflicts-flow.mjs` from `tests/browser/administration.mjs` and
`tests/browser/record-role-conflicts.mjs`. In Users & access it gives a new account the
trader role, adds the market data editor role, reads what one person could then do,
is held back without a reason, records one, finds the account in the list of accounts
with conflicting roles, and takes the role away again. It then makes that account an
administrator and shows that the administrator signed in is not asked for a reason for
their own account, and that saving it without one is refused (D652).

The trade changes flow (`trade-changes`, D654) reuses
`tests/browser/trade-changes-flow.mjs` from `tests/browser/run.mjs` with
`--trade-changes` and from `tests/browser/record-trade-changes.mjs`. In Users & access
it gives a new account the approver role and turns the rule on. A trader books a
future, which needs no approval, changes its lots and sends the change; the trade stays
as it was and the trader cannot approve it. The approver reads the lots now and after the
change and approves it, the trader applies it once, and the rule is turned off.

The ISO virtuals flow (`iso-virtuals`, D574) reuses
`tests/browser/iso-virtuals-flow.mjs` from `tests/browser/iso-virtuals.mjs` and
`tests/browser/record-iso-virtuals.mjs`. For this flow the recorder seeds the
ISO FTR fixture's sealed synthetic ISO market contracts and, once the API is
running, the booking part of the ISO virtuals acceptance checks (`tools/check_iso_virtuals.py`, `bookings_only`) that
register nodes, accounts and actuals and book the positions shown. The recording
loads 23- and 24-hour operating days from each market clock, books a 25-hour
PJM fall-back virtual supply strip with its DART determination, stages a
cleared virtual demand award file and books it atomically.

The ISO markets & nodes flow (`iso-markets-ui`) reuses
`tests/browser/iso-markets-ui-flow.mjs` and `tests/browser/record-iso-markets-ui.mjs`.
The recorder adds the ISO FTR fixture's sealed synthetic ISO market contracts
(`prepare_iso_ftr_fixture`) for this flow as well. The flow registers a PJM and an
ERCOT network model through the page, then shows the pricing-node filter's
network model choices following the chosen ISO market.

The power location market flow (`power-location-market`, D655) reuses
`tests/browser/power-location-market-flow.mjs` from the browser suite and
`tests/browser/record-power-location-market.mjs`. Before it starts, the recorder gives
one synthetic hub a day-ahead and a real-time curve. In **New PPA** the flow values
80 MW with no market chosen, then with none stated, and is refused both times, values the same terms day-ahead at 0 and
real-time at 40,000, books the real-time one and shows its market in the booked terms.

The FX markets flow (`fx-markets`) reuses `tests/browser/fx-markets-flow.mjs`
from the FX workspace acceptance check (`tools/run_preview.py
--fx-workspace-check --browser-check`) and `tests/browser/record-fx-markets.mjs`.
For this flow the recorder adds that check's synthetic FX definitions
(`fixture` in `tools/check_fx_workspace.py`) to the standard fixture, among
them the EUR/USD covered interest parity curve a fixing is recorded against.
With no market close chosen it shows the page asking for one (D646). As
the viewer, the editor and the approver it then selects the 18 December 2020
snapshot, opens **Markets → FX markets**, checks the CIP curve table's columns,
opens the EUR/USD curve's fixings and shows which of Record or revise FX table, Record fixing release and Set currency
discount default each is offered, with exactly one tab drawn as selected. It
then applies a historical view as the editor, shows the page saying it is
read-only with no FX table form, and returns to working data. It submits no
form. The acceptance suite then opens each tab at desktop, tablet
and phone widths; the recording does not, because its video has one fixed size.

The default reporting currency flow (`reporting-default`, D644, D645, D647) reuses
`tests/browser/reporting-default-flow.mjs` from the FX workspace check
(`tools/run_preview.py --fx-workspace-check --browser-check`) and
`tests/browser/record-reporting-default.mjs`. The standard fixture has one
currency, so for this flow the recorder adds the FX workspace check's synthetic
currencies and, once the API is running, records a desk FX table with three
revisions through the API (at the flow's date one superseded, one in force and
one effective later) as the market data editor
(`tools/reporting_default_fixture.py`). As the risk analyst the flow opens
Trading P&L with the header on native currencies, saves a default reporting
currency and FX table in the profile, and shows the header move to it and the
form convert with the table's revision in force at the date without leaving
the page. It
shows the FX table under As of details, chooses native currencies in the header
over the default, returns with "Use my default", changes the Risk scope and
back, checks that VaR / ES offers no reporting currency, opens the dated cash
FX calculator on the same default and checks that the page displays it and
offers only the revision in force, reads the FX tables list for each revision's
standing and the converter for the revision in force, reloads the page, and
clears the default. It runs no report: the
translated figures are covered by the checks, not by this recording.

## Record a flow

Use the same stock PostgreSQL 19, pinned .NET and Node versions, and installed
Chromium-compatible browser as the verification runner. PostgreSQL needs the
schema's LZ4 support. FFmpeg and ffprobe are additional **recording-only** tools;
FFmpeg must include the H.264 encoder and MP4 timed-text support. Their observed
versions are recorded; byte-identical video across platforms is not promised.

```sh
python3 tools/record_feature_video.py --flow party-revision \
  --pg-bin /path/to/postgresql/19/bin \
  --dotnet /path/to/dotnet \
  --browser /path/to/chrome \
  --ffmpeg /path/to/ffmpeg --ffprobe /path/to/ffprobe \
  --output .local/feature-videos/party-revision
```

Use a new output directory for each run. The command installs locked frontend
dependencies, builds this checkout's API/worker/frontend, migrates a newly owned
database, and launches an owned browser against its loopback API. It accepts no
arbitrary application URL or existing database. Each .NET build may take ten
minutes, and each package restore, the dependency install and the frontend
build two minutes, before the recording fails. Hosted runners built the API
checks in 60 to 119 seconds in December 2026 ([verification](verification.md)).

`--flow NAME` selects `tests/browser/record-NAME.mjs`; the recorder refuses any
other name and lists the flows it has. Add a flow by moving the acceptance
suite's actions and assertions into `tests/browser/NAME-flow.mjs` and using them
from both the suite and a new `record-NAME.mjs`, as the party revision flow
does. Do not create a separate imitation of the application. NAME is lowercase
words joined by hyphens; flow selection fails on a misnamed `record-*.mjs`
script rather than skip it.

Most flows run against the standard synthetic trading and catalogue fixtures
(`tools/preview_fixture.py`), with the background worker off and a 180-second
browser limit; `crude-parcel-costs` prepares the shared disposable crude parcel
and financial cost fixture (`tools/crude_parcel_cost_fixture.py`,
`tools/check_crude_parcels.py`) with a 240-second browser limit; `crude-store` uses the
same parties and calendars with a market whose January price is still to be published; and
`reporting-default` adds the FX workspace check's currencies and a desk FX
table.

A flow named in `ASSISTANT_FLOWS` (`tools/record_feature_video.py`) shows
assistant answers. The recorder starts the fake provider the assistant checks
use (`tools/fake_model_provider.py`), points the owned API at it and gives the
flow its control address. The API's proxy settings name a listener that must
never be reached. The recording fails if the API makes a model call the flow did
not script, leaves a scripted answer unused, or sends a request to that
listener. Other flows get no fake provider, so they must not ask the assistant
a question.

Another flow that needs specialized data, the worker or more time extends the
recorder first, in its own reviewed change.

PostgreSQL refuses to run as root. In a container that runs commands as root,
use an unprivileged user namespace for recording and checks to preserve file
ownership.
`unshare --user --map-user=1000 --map-group=1000 -- python3 tools/record_feature_video.py ...`.

The browser samples the actual 1440×1000 viewport about five times per second.
The encoder preserves elapsed capture time, including API waits and reading
pauses; it does not speed up operations.

A flow may reload or leave its page while it is recorded, as `dashboard-widgets`
and `crude-parcel-costs` do. The browser has no picture of a document it is
replacing: a capture that meets the replacement is refused or left without an
answer. The recorder hears the page's navigation from the browser
(`Page.frameNavigated` for the main frame), leaves that sample out and takes the
next one from the new document, so the last view before the reload stays on
screen for that moment. A capture can fail just before its navigation is
announced, so a failed capture waits up to five seconds for the announcement. A
capture that fails with no navigation of the page behind it still fails the
recording, and the opening and closing views are sampled until the page gives
one. `tests/browser/feature-video.test.mjs` checks this with scripted browser
answers and by reloading a synthetic page under the recorder in the browser
`CHROME_BIN` names; that check is skipped where no browser is found.
`tools/check_all.py` runs the file in its repository group and each recording
job runs it first, each with the browser it was given.

Output contains:

- `feature.mp4`: H.264 video with an English caption track. Turn on captions in
  the player if it does not select the default track.
- `captions.vtt` and `transcript.txt`: portable captions and readable steps.
- `saved-result.jpg`: the final captured view.
- `manifest.json`: scenario, tested commit, source digest, dirty status, observed
  tool versions, duration, viewport and SHA-256 hashes of the media files.

No completed bundle is published if the business assertions, capture, encoding,
media verification or process cleanup fail, or source changes during recording.
Unconfirmed process shutdown retains the owned database and capture directory
for recovery under the existing harness rules. Dirty-tree recordings are local
drafts; use a clean committed checkout for PR evidence. Generated files stay in
ignored `.local/` or outside the repository, never in Git.

## CI artifacts and review

The supplemental **Feature video** workflow runs when a pull request changes the
GUI under `web/src/`, a flow (`tests/browser/record-*.mjs`,
`tests/browser/*-flow.mjs`), the recorder or a harness file it calls directly
(`tests/browser/owned-browser.mjs`, `tools/check_reference_editing.py`,
`tools/fake_model_provider.py`, `tools/owned_lifecycle_browser.py`,
`tools/preview_fixture.py`). Its first job selects from the tested merge's diff
each flow whose recording script or shared flow changed, and every flow when
`web/src/`, the recorder, its harness or its workflow changed or the diff cannot
be read. No map says which flows show a given GUI file, so a GUI change records
them all; each flow is one more job beside CI, so consolidate related actions in
existing flows. Changes to the application behind the GUI are checked by CI and
are not re-recorded. Manual dispatch records every flow, and a dispatched run on
the pull request's branch counts as its recording. Each flow records in its own
job, which uploads only a completed bundle, plus the same video as one unzipped
file, `FLOW-SHA-ATTEMPT.mp4`, so reviewers need not unpack a zip. Both are
retained for 30 days. On a PR, checkout records the tested merge commit; match
the manifest commit to that run's SHA, not just the PR head. Link the run and
tested revision in the PR. Refresh evidence after behavior changes; do not
present an older clip as evidence for a newer implementation. Expired artifacts
can be regenerated.

Recording is not added to branch protection and is not a new required aggregate
CI gate. Existing correctness checks remain required. Coverage grows with the
flows that changes add; reuse acceptance flows and consolidate related user
actions in one clip.

## Feature evidence check

The **Feature evidence** workflow reads the pull request description in seconds
while the pull request is open: when it is opened, pushed, reopened or marked
ready, and when its description or target branch is edited. Correcting the
description does not repeat CI. The check applies when the pull request's own
changes, the tested merge compared with its target, touch anything under
`web/src/`, whatever the target branch, or when that diff cannot be read.

It reads the text under each `Feature evidence` heading, up to the next heading
of the same or higher level. Headings are `#` headings, indented by at most
three spaces; underlined headings are not recognized. HTML comments are
ignored, and an unclosed comment hides the rest of the description, as GitHub
shows it. Fenced code blocks are ignored too, so a sample description in one is
not evidence. The Documentation check (D578) reads its own heading the same
way. That text must contain one of:

- A line that begins `Not applicable:` and gives the reason. A list marker,
  quote marker, task box or bold around the label is fine.
- A link to a Feature video run that GitHub confirms
  (`https://github.com/OWNER/REPO/actions/runs/ID`). The run must be a
  completed, successful run of `.github/workflows/feature-video.yml` in this
  repository, on the pull request's head branch and head repository, that still
  keeps an unexpired `.mp4` video. An earlier recording of the same branch
  counts, so the link need not change with each push; refresh it when the
  recorded behavior changes.

Otherwise the job fails with an annotation naming both forms and any linked runs
it could not confirm. On a new GUI pull request the check fails until the
recording finishes and its run is linked; the edit reruns it in seconds. When
GitHub cannot answer, the job fails and asks for a rerun. The check confirms
that a recording of the branch exists, not that it shows this particular
change; reviewers still match the manifest's commit with the run. It becomes a
required status check only when a maintainer adds it to branch protection.

## Local PR follow-up

Keep one writer in a local checkout for each branch. Hosted CI can run while
work continues on a different branch. Leave the branch under review unchanged
until you know which revision each result covers.

1. Confirm the repository, PR state, source branch, head SHA and target.
   Read checks for that head, submitted reviews, inline threads and conversation
   comments. Compare the tested merge with its parents when verifying a clip.
   Distinguish queued or skipped jobs and startup failures from test failures.
   For a merged PR, start follow-up on a fresh branch from the current target
   and report its checks separately.
2. Reproduce valid findings on disposable synthetic resources. For a behavior
   change, write a failing regression first. Update the owning docs, run the
   affected checks, obtain the independent review required by `AGENTS.md`
   and refresh any clip whose behavior changed.
3. Inspect the diff and sign off verified changes with `git commit -s`. For
   local-only work, report the branch, checks and open issues to the requester
   and stop.
4. For an authorized update to an open PR, recheck the remote head and stop
   if it moved. Use a non-force push to the approved repository and branch.
   Check the new revision and report unfinished runs explicitly. Obtain
   authorization before posting a summary, merging or deploying.

## CI latency follow-up

Keep the twenty existing verification groups and stable aggregate gate. Their
dependency caches and concurrent jobs already run on hosted Linux. Recent gas
work moved the full swing preview into `gas-browser` after a 90-minute gas job
timeout; the dated evidence remains in [verification](verification.md).

Measure completed job and step times, queue delay, repeated fixture/build work,
cache misses and failure causes before another optimization. Split independently
owned long scenarios only with evidence and tests preserving every required
check. Keep mutable databases out of caches and preserve the test-selection
rules.
