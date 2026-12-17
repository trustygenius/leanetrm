# Market dashboard

Status: the expanded widget catalog, pointer controls, docking and assistant
widget commands (D569) are merged on `master` (deployment qualification is separate).
Phase 1 was implemented in the local mainline preview. The adversarial review
AGENTS.md requires was done once for the whole phase; its findings are fixed
here, and a focused re-review of the changed temporal paths (the context the
Positions widget reads in, and tied runs) found two more labelling defects, also fixed. The decisions are D265 (layout), D266 (risk run definitions) and D267
(run receipts and knowledge) in [decisions.md](decisions.md). The design is
[the dashboard specification](superpowers/specs/2026-10-30-market-dashboard-design.md);
phases 2 to 4 and the other follow-ups are under [Remaining work](#remaining-work)
and in [plan.md](plan.md).

## Widget workspace (D569)

The catalog offers eight widget types with consistent headers, compact controls,
explicit empty states and independent errors. Existing saved level, history and
risk widgets keep their configuration and placement.

| Widget | Content and interaction |
| --- | --- |
| Market data | A paged, filterable authorized curve list. Select a row to read its contracts at the selected close; select a contract to open Curves & prices. Rates remain outside this curve-shapes consumer. |
| Trades | Paged booked positions across all readable books, without valuation. Select a row for its book, market, quantity and revision. Open Blotter opens the workspace. Positions are booked bindings, not aggregated trade counts. |
| Delivery schedule | An explicit Gas, Crude or LNG desk. Select a physical trade for backend-owned delivery rows and independent quantity tracks. Gas uses its native operational projection; crude/LNG use the shared delivery view. No quantity writes, conversions, netting or power-flow policy are added. |
| Power tools | User-selected links to existing price, interval, TOU, PPA, operating-facility and REC workspaces. Current permissions govern availability. |
| News & status | User-selected market-close, workspace-context and external-headline sections. System information comes from the selected header context. External headlines explicitly say no source is connected; no scraper or invented headline is supplied. |
| Latest levels | The existing 1–12-curve front-price watchlist. |
| Price chart | The existing exact-contract price history. |
| Positions by month | The existing saved risk-definition ladder. |

Tables filter their displayed page. Trade pagination pins the first response's
certified knowledge and total; details use the same reference and transport proof.
A changed page or mismatched delivery identity refuses. Loading another page
clears details; disposal suppresses late replies. Widget timestamps follow profile-zone changes without rereading facts, including
later delivery pages. Widgets store no financial values. Power links and status can explain an unavailable market context without
requiring a price read.

**Board:** drag a header to move on the twelve-column grid and its lower-right
corner to resize. A snapped preview is shown; release saves once, while Escape
or pointer cancellation discards the gesture. Arrange buttons remain available
for keyboard use; arrow keys on a resize handle resize it. Narrow layouts stack
cards and disable pointer placement. Moving or enlarging a card pushes obstructed
cards downward while preserving their dimensions. Docked divides the available
space without overlapping panes.

**Docked:** drag a tab or grip to a pane edge to split, or its centre to group tabs.
Click a tab to show it. Drag dividers or use their arrow keys to resize. The tab
context menu also moves it between groups or to a new split. Collapse and maximize
reuse the shared dock. Up to five split levels and ratios from 15% to 85% are saved.
A narrow view groups all tabs temporarily, preserving the wide arrangement.
Board boxes and Morning sections survive arrangement changes.

Historical or unapplied contexts cannot save changes. Docked tabs can still be
inspected without saving. Conflicts offer Reload; uncertain saves offer Retry save
with the original request id.

## Assistant-created widgets

The dashboard renders a closed, versioned widget definition. The assistant can
discover the `dashboard` page, read `dashboard.catalog_v1` and
`dashboard.layout_v1`, then propose `dashboard.widgets.put_v1` through the existing
page-action approval flow. Native `POST /api/dashboard/widgets/put` takes
`requestId`, `expectedVersion` and one complete widget (`id`, `kind`, `config`,
`board`, `morning`). It adds or replaces that id while preserving other widgets
and dock groups. A new widget joins the first saved dock group.

Both widget commands and full-layout saves use the account-scoped transaction
lock, expected-version check and immutable request outcome. Repeating a put after
later edits returns its first outcome without rewriting the layout.
`GET /api/dashboard/catalog` describes configurations, bounds and placement.
Native handlers use the existing authorized owner identity; assistant changes
require current-context admission and the person's approval. An applied action
refreshes the page when it holds no unsaved operation. Presentation reads acquire
no financial defaults; widget bodies use the page's authorized context.
Layout discovery is not evidence of currently displayed financial values.

This increment creates instances of registered widget types on demand. It does
not run model-authored HTML, JavaScript, SQL or arbitrary URLs, or implement
arbitrary report queries, custom columns, new renderers or website collection.
One widget fits the existing bounded assistant request format; full-layout
proposals remain subject to that smaller tool-input bound.

## Original phase 1 behavior

This section records the original baseline; D569 above extends its arrangements,
catalog and controls. The temporal and financial contracts remain in force.

A **Dashboard** entry heads a new Overview navigation group for accounts with
`ReadMarketData`. The page reads at the session's market date and context, like
the other market pages, and adds a Board / Morning switch.

- **Layout (D265).** One layout per account, stored server-side by
  `GET/POST /api/dashboard/layout` (migration 0139), so it follows the account
  between browsers. Every save carries a request id and the expected version: a
  retry returns its first outcome, a reused id with another layout is
  `dashboard_request_conflict`, and a stale version is
  `dashboard_layout_conflict`, which the page shows with a Reload button. A
  layout names curves, contracts and definitions only; it holds no price, date
  or figure.
- **Arrangements.** Board is a twelve-column grid placed from each widget's
  stored box; Morning shows the four fixed sections (Weather & events,
  Inventories, Prices & positions, Might have missed), empty ones included.
  Switching saves the arrangement and keeps every widget. On the Board each
  widget's Arrange control moves it a column or row (left, up, down, right) and
  sizes it a step (narrower, wider, shorter, taller), within the twelve columns
  and the stored bounds; these are keyboard-operable buttons, keep the focus
  across the save; D569 adds pointer movement and resizing. In Morning a widget can be moved to
  another section; any widget can be removed.
- **Reads.** A widget is read once it is on screen. Latest levels and Price chart
  widgets on screen together share their curve-shapes read, at most 64 curves to a
  read. A layout edit (arranging, moving, adding or removing) keeps every unchanged
  widget as drawn and reads only a new one; after a new close, context, live
  correction or Reload every widget is drawn again and read once it is on screen.
  The Add widget form reads a chart's contracts, or Positions' definitions and books,
  only while it is open.
- **Add widget.** Latest levels takes 1 to 12 curves from the context's
  navigation (interest-rate curves are not offered, since the curve-shapes read
  does not state them). Price chart takes one curve and one of the contracts
  the close's curve shape states. Positions by month takes an existing risk run
  definition or saves a new one.
- **Latest levels.** A tile per configured
  curve in configured order with the backend's front contract, price, unit and
  sparkline. A curve the read does not return, or does not price, is a refusal
  tile with the reason; the other tiles still show.
- **Price chart.** The contract's `/history` under the explicitly named
  `exact_snapshot_pins_v1` policy, drawn with the shared time chart. A history
  conflict or a contract absent at the close is a refusal.
- **Positions by month (D266, D267).** The delta ladder (D230) of the
  definition's latest completed run, read in the page's own context: current
  knowledge in working data, or the selected historical context. The read
  names the definition, so the widget makes one request per draw. A newer
  completed run beyond the selected close, and a newer run that did not
  complete, are stated, also when no run is shown ("No completed run at or
  before this close" when a newer one exists). A run valued at an earlier close
  than the selected one says "Valued at an earlier close". Completed runs tied
  at one valuation time are listed in the order they were created, each as
  "Run N of M · version V · known <time to the second>"; the person picks one
  with Show this run, which is then labelled "Chosen run" (and "valued at an
  earlier close" when it is) until the next read, and nothing about the choice
  is stored. **Run now** captures the page's context, queues the definition
  there and follows its parts, less often as time passes, for at most three
  minutes; it reads the widget again once every part has finished, or else says
  the run is still running and to Reload. A retry after a lost reply resends the
  same request id. Leaving the page releases every widget and stops following. A new definition is built from
  the readable books, a preset (Shock every held contract or Parallel shift), the
  option volatility dynamics its runs use where the choice applies (starting at
  Sticky strike (v1), shown and changeable) and a shock size for each exact
  price unit the risk catalog states for what the preset shocks; no size is
  prefilled.
- **Freshness.** Each widget's footer states source, observation time and state
  from backend fields: Latest, Newer available (also for an earlier selected
  close), Valued at an earlier close or Chosen run (Positions) or Historical in
  a past context. Latest levels adds "Intraday not configured". When the page
  later finds a newer close (on focus or opening a page), the Latest levels and
  Price chart footers say Newer available without reading again; a footer is
  re-stated only for the close and context its figures were read at. Changing
  the close or context clears the widgets before the dashboard is read again,
  so a read that fails leaves no earlier figures under the new label.
- **Place.** Reading the dashboard again keeps the page at the widget a person is
  looking at, on Board and in Morning. The space of the cleared widgets stays,
  empty, until the saved layout is read, and each widget then keeps the height it
  had until what it reads is shown or refused, or another arrangement is chosen. A
  widget also keeps its height while a changed context waits to be applied. Docked
  draws its saved arrangement again: a tab chosen while the layout could not be
  saved (a past or unapplied context, a narrow window, a layout conflict or an
  unconfirmed save) is not kept.
- **Historical context.** In a past or unapplied context the page is read only:
  every edit control and Run now is unavailable. A context applied with no close
  chosen refuses each widget with "Choose a market date above."; choosing a close
  reads the widgets at it, as does changing the close or applying a context. In
  working data the page's live-correction refresh (D188) reads them again. The web
  checks call that refresh; no browser check follows a live correction to it.
- **Isolation.** Each widget renders inside its own error boundary; one widget's
  refusal never hides the others.

The browser holds no business rule: fronts, prices, freshness states, the
choice of run and the ladder's figures come from the backend. Bars in the ladder
are a visual scale of the backend's amounts.

## Verification

### Place kept when read again — 2026-12-15

The context header's browser suite had stopped in five of seven runs on `master`
(`9c14fc42`). After a failed Apply it presses Working data and waits for the
figures of a Latest levels widget. In the stopped runs the page was idle and the
widget still said "Scroll to load this widget."

The Dashboard clears its widgets, reads its saved layout and draws them again.
When the browser drew a frame before the layout arrived, the page without
widgets was too short for the place it was scrolled to and went to its top. The
widget was then drawn 7 pixels below the 413-pixel window, and a widget reads its
figures only once it is on screen. The suite's own steps, repeated 80 times in
one session before and after the change, show that the frame alone decided it:

| A frame was drawn before the layout arrived | Before: read / left unread | After: read / left unread |
| --- | --- | --- |
| Yes | 0 / 60 | 76 / 0 |
| No | 20 / 0 | 4 / 0 |

Holding the cleared widgets' space is enough for that suite, which has one widget.
In Morning, and on a Board narrow enough to stack its cards, a card is as tall as
what it shows and shorter while it waits, so the page would still move to other
widgets. Each card therefore also keeps its height: while a changed context waits to
be applied, and from being drawn again until what it reads is shown or refused.

In the running application, with nine widgets of five kinds, a widget was followed
frame by frame through 32 re-reads: Reload, another close, Apply on a changed
context, Working data from that context and Back to it. Eight each were on a grid
Board and in Morning in a 1,440-pixel window, on a stacked Board in a 756-pixel one
and in Morning in a 390-pixel one. The code before the change moved the widget every
time, by up to 4,152 pixels, and left it unread in 28. With the change it stayed
within one pixel throughout, and only the widgets on screen were read.

Seven checks in `web/tests/dashboard-view-browser.test.mjs` fail without the change:

- Three follow a widget on a grid Board, on a stacked Board and in Morning through a
  read of the whole Dashboard, the redraw that a live correction uses, and a changed
  context that is then applied.
- One requires each kind of widget that waits for a reply to keep its height until
  the last reply it needs is there, and to give it back then.
- One requires a widget to keep its height while a changed context waits to be
  applied, also when an earlier reply arrives meanwhile, to say why only once, and to
  give the height back when it is refused.
- One requires a Positions widget that a person reloads meanwhile to keep its height
  until the newest read is shown.
- One requires the space to be given back when the layout is read, when that read
  fails and when the page is left, and to stay held when an older read settles first.

Two more guard the change's own side effects: a widget withdrawn for a changed
context starts no read when it comes on screen and is drawn again by the next
render, and a widget still to be read keeps no height in another arrangement,
whether chosen here or saved elsewhere. The change was broken in twenty-six ways, one
at a time, and each made at least one of the nine fail.

Results with the change:

- The unmodified suite passed 20 times in a row, 107 checks each, at load averages
  between 43 and 242. The series before it stopped at its tenth run: the preview
  server was not ready within the 20 seconds allowed, so no browser step had run.
- The web suite passed (3,014 checks), as did the Dashboard's browser suite (116)
  and the standard browser run (2,988). A first standard run stopped at the
  120-second limit of a managed check while other work loaded the machine.
- The Dashboard's web checks passed in 60 of 60 repeats.

Not covered: the suite's Apply is refused when it reads the dates of its context,
because 17 December 2020 precedes the disposable database's certified knowledge,
so the `503` it prepares for the request after that is never used. Other browsers
were not checked.

Environment: macOS 27.2.1 (arm64, 14 cores), .NET SDK 10.0.402, Node 24.22.3,
stock PostgreSQL 19.0 and Chrome for Testing 158.0.8127.88; the web suite used
Google Chrome 159.0.8154.59. All data was synthetic and every database disposable.

### Widget workspace — 2026-12-07

Verified locally with stock PostgreSQL 19.0 (LZ4 enabled), .NET SDK 10.0.402, Node 24.22.3
and headless Chrome 158 on macOS, using owned disposable resources and synthetic
data. This is local verification, not deployment or production qualification.

- Managed build: no warnings or errors. `--dashboard-layout` validates registered
  configurations, legacy layouts, board bounds and exact dock identities.
  `--assistant-workspace` covers discovery, current-only presentation reads and
  mandatory approval of commands without implicit financial context.
- 13 HTTP checks cover owner isolation, strict validation, full-layout replay,
  add/replace, stale versions, replay after later edits, cross-operation request
  conflicts and preserving saved dock groups.
- 11 native browser checks cover the new catalog, clickable curve/trade rows,
  permission-aware power choices, honest empty news/delivery states, Escape
  cancellation, pointer movement/resizing, docking, keyboard divider resizing,
  reload persistence and narrow grouping. Desktop and narrow screenshots were
  inspected. The owned preview database was removed after the checks.
- 145 focused web checks pass on the current PR base. They cover pinned trade
  paging and delivery identity, collision placement, dock persistence, assistant
  page admission, uncertain-save retries, late responses after account reset,
  read-only tab inspection and profile-zone changes across existing delivery
  cells, later pages and subsequent selections. Shared workspace layout and
  commercial-desk checks also pass.
- The initial development checkout's broad run exercised 2,500 checks. The
  dashboard adapter/menu regressions were corrected. Its two commercial-desk
  fixture failures were already fixed on the PR's newer base and pass here.
  The entire web suite has not been repeated on this PR base.
- The modified Python check passes pinned ruff and ty. The changed blocks in
  the large preview runner have no ruff or ty diagnostics; unrelated existing
  diagnostics remain outside this change.

Independent adversarial review covered authorization, native context retention,
late responses and save recovery. Regression checks cover the corrected stale
save after account reset and delivery time-zone refresh. This run did not repeat
the legacy risk-worker browser suite or qualify external headline collection, additional delivery policies or
concurrent production workloads.

`tests/browser/dashboard-widgets-flow.mjs` supplies both the native browser
checks and `record-dashboard-widgets.mjs`. The recording uses the common empty
trade fixture; the native preview additionally seeds eight positions and checks
row inspection. Both exercise the same catalog, movement, resizing and docking
steps. The native suite also checks narrow-screen grouping. The PR links the
Feature video run and its tested revision when the recording completes.

After building the API and web assets, the isolated dashboard integration entry
point is (the three paths name installed tool executables/directories):

```sh
python3.13 tools/run_preview.py --check --dashboard-check --browser-check --no-build \
  --pg-bin "$PG_BIN" --dotnet "$DOTNET" --browser "$CHROME_BIN"
```

### Original phase 1 — 2026-10-30

Run on 2026-10-30 against newly owned local previews with stock PostgreSQL
16.14, .NET 10.0.402, Node 24.22.0 and headless Chrome 156 on macOS 26.6.2
arm64.

- HTTP checks in the standard `--check`: 8 dashboard-layout checks
  (`tools/check_dashboard_layout.py`) and 9 risk run definition checks.
- HTTP checks in `--check --risk-jobs-check`: the Run now checks (parts of at
  most sixteen shocks, retries, missing sizes, lost book access, catalog price
  units) and the latest-run checks: the cutoff, a run valued at an earlier close
  (`earlier_close`), newer, queued, a cancelled part, a definition whose only run
  failed (`none` naming it), a tie listing each run's version and its known time
  equal to its latest receipt, a tied run chosen explicitly (`chosen`) and any
  other run id refused (`risk_run_choice`), and lost access.
- Managed check: a definition's shocks split in order into parts of at most a
  holdings request's shocks, refused as `risk_definition_targets` over the
  part limit.
- Web unit tests for the layout edits and Board steps, the curves of one shared
  read, the freshness footer, Latest levels (including a curve the navigation
  does not name) and the Positions model (page context, ties, chosen and
  earlier-close runs, a finished run).
- `tests/browser/dashboard.mjs`, 32 checks in the standard browser suites, in
  the risk suite's browser after its checks, as the Risk Analyst. It adds one
  widget of each kind; switches Board → Morning → Board without reading any
  curve again; reloads, finds the saved layout and sees one curve-shapes read for
  the page; presses Run now and waits, with no Reload, until the widget shows
  the owned risk worker's run as the latest; moves a widget down and narrows it
  with the Enter key on its Arrange buttons, keeps the focus there, redraws
  nothing and finds the box after a reload; saves through the API a layout
  naming `no_such_curve`, which the catalog lacks, and sees the backend's reason
  in that tile and the chart's refusal while every other widget renders; opens
  the page on the close before the newest (the calendar reply ends a date early,
  as in the market-dates check) and sees both close footers turn to Newer
  available when a focus finds the newest close, with no read; at that earlier
  close in working data sees the newer completed run stated, runs there and sees
  "Newer available", runs again, finds the two tied runs listed with distinct
  text and labels, and chooses one, shown as "Chosen run"; selects the newest
  close while the dashboard's layout read is made to fail and finds no earlier
  figures left under the new close, then reloads; applies a past effective date and
  checks the read-only page; and checks the page fits 390 pixels.

Driving the page found three defects, each fixed with a check: a close
change whose layout read failed left the earlier close's figures under the new
close's footer (seen failing before the fix); a configured curve the
navigation does not name left its Latest levels widget reading forever; and
re-stating the close footers threw while no close was chosen, which left the
page busy after a past context was applied.

The full verification (`tools/check_all.py`) passed apart from one run of the
live-calculation browser, which stopped at the Blotter side panel's "keyboard
focus on a button of the panel's head" and passed when run again; the remaining
steps then passed. The standard browser run stays within the preview's 64
sessions: the dashboard checks open none of their own.

### Page benchmark

`tools/benchmark_pages.py` seeds the Risk Analyst's dashboard and measures
opening it, as it measures the other pages. Workload: the benchmark's standard
synthetic fixture (12,420 observations, 92 contracts, 12 curves, 24 trades of
which 16 swaps, 10,264 reference rows) and a saved Board layout of three
widgets, one of each kind: Latest levels of the 10 non-rate curves the
navigation lists, a Price chart of `local_power`'s front contract, and Positions
by month of one definition (2 books, Shock every held contract, 2 price units,
65 held contract targets). The definition states Sticky strike (v1) as its
option volatility dynamics, as every save does (D522). It has 1 completed run of
5 parts, made by Run now at the 2020-12-18 close and run by an owned risk worker
before measurement; no scenario is evaluated on open. A widget starts its reads
once it is on screen, so the layout places all three on the benchmark's
1440 × 1050 screen: the levels across the top, the chart and the positions side
by side below. The Dashboard is ready when its level tiles, chart canvas and
ladder rows are drawn with no widget refusal.

On 2026-12-09, five samples with 40 ms browser latency, 10 MiB/s down and
5 MiB/s up, on macOS 27.2.1 arm64, .NET 10.0.402, stock PostgreSQL 19.0 and
Chrome for Testing 158.0.8127.88, from the working tree of
`claude/page-benchmark-setup` over `master` `ac0313fa`, measured the Dashboard
at p50 420 ms, p95 487 ms and maximum 487 ms. Opening it read the layout, the
definition's latest run, the curve shapes and the chart's history. Every other
page stayed under the budget (the slowest, Admin, at a p95 of 450 ms; curve
pricing p95 192 ms), but initial readiness took 1,471 ms, over it. API resident
memory was 735,792 KiB at the reporting instant, not a peak. The full record is
in [verification](verification.md#page-benchmark-setup-repaired-claudepage-benchmark-setup-pr-branch).
Since 2026-12-14 the benchmark opens the workspace from an emptied browser five
times rather than once, and initial readiness is
[within the budget](verification.md#startup-within-the-page-target-d428-claudestartup-readiness-branch).

Earlier, on 2026-10-30, with the three widgets stacked down the board before
widgets waited to be on screen: five samples with the same throttling, on macOS
26.6.2 arm64, .NET 10.0.402, stock PostgreSQL 16.14 and Chrome 156.0.8078.74,
from that branch's working tree:

| Dashboard | p50 | p95 | Maximum |
|---|---|---|---|
| Before (each widget read on its own) | 1,065 ms | 1,090 ms | 1,090 ms |
| After | 754 ms | 847 ms | 847 ms |

Opening the page then made, in sequence on the session: the layout, one
curve-shapes read for the ten configured curves (the chart's among them), the latest run (which names
the definition, about 100 to 130 ms to headers), the market calendar and the
chart's `history` (the slowest, 516 to 639 ms to headers). Before, it also read
the definitions, the trading directory (470 ms, to retain a context) and two
more curve-shapes reads, one of them the closed Add widget form's. Every other
page stayed under the budget in the same run (the Blotter at a p95 of 553 ms;
initial readiness 927 ms; curve pricing p95 168 ms). API resident memory was
796,480 KiB at the reporting instant, not a peak. Single client and synthetic
data only; no concurrency or production claim.

## Remaining work

- **Phase 2:** provider connections, observation and event storage, the Data
  providers setup screen and synthetic providers; the Weather vs normal, Weather
  events, Inventory, Outages and News widgets, with cadence-based lateness.
- **Phase 3:** intraday prices on Latest levels, from the live-price source
  shared with the Blotter work.
- **Phase 4:** agent alerts and pinned chart cards on the dashboard, then
  watches once scheduled agent tasks exist.
- Lateness of an expected close against its business calendar (planned with
  provider cadence in phase 2); closes show only Latest, Newer available or
  Historical.
- Running a saved definition from the Blotter, which keeps its own risk report.
- Arbitrary custom widget renderers, report queries and widget-specific assistant
  financial evidence beyond native authorized readers.
- Publication-lock contention from definition runs is unmeasured
  ([verification.md](verification.md)).
