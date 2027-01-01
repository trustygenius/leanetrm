# Custom curve recipes

The local Curve builder page authors versioned graphs and previews their
computed values. Published versions are immutable. Visual editing and the formula
representation use the same managed validation and execution operation.
Exact source curves, published custom outputs, calendars and published
schedule versions are retained as foreign keys. Layout coordinates have no
financial meaning.

```mermaid
flowchart LR
    Source[Exact source curve] --> Select[Contract selection]
    Select --> Sample[Sample prices]
    Dates[Date sequence] --> Sample
    Sample --> Mean[Mean across dates or contracts]
    Mean --> Output[Curve output and lineage]
```

Sources may already have the supported multi-level basis dependencies. The
recipe retrieves only its selected contracts and declares their live primitive
factors. It does not infer dependencies from quoted price levels. Published
outputs supply explicitly pinned projections to existing monthly and daily indexed swaps
through the trade editor, API and shared portfolio/risk path (D183, D186). Ordinary
curves, basis relationships and custom recipes use the same connected evaluator.
The implementation does not add theoretical options or historical VaR/covariance.

A **Published custom curve** operation reuses the complete output panel of an
explicitly selected published version (D187). Choose its exact version/output and
`all_output_points_v1`, then connect it to a mean, a curve combination or curve output. The panel keeps
its positions, observation dates, delivery metadata and native-input lineage.
Its values remain graph references: a quote or computed-output shock on an
ancestor flows through every dependent curve. There is no replacement price
buffer or invented futures contract.

The typed `publishedSource` formula argument contains `catalogId`, `curveId`,
`version` and `outputNode`. Migration 0082 retains these as a normalized exact
output-node foreign key. All ancestors resolve under the same header/job context,
including its effective date, knowledge cutoff and current authority. A new
upstream version never changes an existing pin. Exact-version graphs may refer
to an older version of the same logical curve; cycles reject. Preparation permits
at most 32 published-source edges per path and 256 exact recipe versions, sharing
common ancestors within the operation.

This operation imports the parent's output under that context. It does not
resample it at a separately supplied date window. Contract selectors and weighted
contract mappings consume native curves. The `weighted_panels` contract below
combines computed panels. The `lookup` operator evaluates explicit target dates
with shared asset lookup policies; see [curve evaluation](curve-evaluation.md).

**Combine published curves** is a guided entry point (D193). Choose each exact
published ingredient/version, its decimal weight, signed sum or normalized mean,
and exact delivery-period matching. Choices start blank. Build constructs the
ordinary backend graph and explains it in plain words; Preview, Save and Publish
use the existing operations. Ingredient edits clear old prices and block these
actions until Build or Discard. Replacing a saved graph retains its identity and
optimistic generation. The guided form supports 1–30 ingredients within the
32-node authoring limit. Advanced graphs also combine native sampled panels,
historical means and earlier combinations.

`weighted_panels` connects named panel ports and typed `panelWeights` rows
(`sourcePort`, `weight`). `signed_sum_v1` adds signed weighted values;
`normalized_weighted_mean_v1` requires nonnegative weights and a positive sum.
`exact_delivery_intervals_v1` requires identical complete half-open delivery sets,
one cell per interval and identical price units. Position/order never aligns
curves. Missing/extra periods, repeated raw historical dates and incompatible
units reject; no point is silently dropped and no currency conversion occurs.
Different explicit historical averaging windows may combine under the same
resolved context. The resulting formula retains connected parent references;
shocking a primitive quote or a parent output propagates to the child, while a
child-output offset holds its upstream inputs constant.

`splice` selects complete intervals from its `before` panel over `[from, cutover)`
and `after` panel over `[cutover, to)`. Specify all three YYYY-MM-DD dates and
`implementation: whole_delivery_intervals_v1`. Start, cutover and exclusive end
must be strictly ordered. Selected intervals must cover each range exactly once
and retain identical currency, quantity and quote multiplier. Gaps, overlaps,
repeated periods and intervals crossing a boundary reject. Source points outside
their selected ranges are explicitly excluded. The operator neither changes
prices nor shapes monthly intervals into days; a downstream `lookup` supplies
an explicit daily-query policy when needed. The operator is available through
the same visual/formula graph and save/publication operations (migration 0200).

Demand planning retains full source shapes and exact publication authority even
when a consumer needs only one branch. Empty observation demand produces no
price points. Flat, bounded parent-definition receipts retain the exact declared
source closure without fabricating prices; published manifest commitments and
semantic recipe identities remain independent of consumer demand.

Preparation bounds cumulative native samples and combination sample references
at 50,000 per recipe; shared formula traversal visits each formula once. Repeated
parent branches retain their declared sample-reference counts and either fit
that bound or fail explicitly before allocating another expanded provenance
array. This is a boundedness guard, not a production throughput qualification.

Agents can use `custom_curves.catalog_v1` and `custom_curves.prepare_v1` under
`ReadMarketData`. They call the editor's shared backend catalog and preview and
must supply the exact engine, formula and financial choices. Preparation saves
nothing. A server-issued proposal points to a successful preparation step owned
by that turn's user. **Review proposed curve** revalidates the original pin and
current source access, then opens an unpriced draft under the current header,
showing its origin dates. It never installs old prices under that header or
switches it implicitly. Ordinary Preview prices under the selected header; Save
and Publish retain their existing human authoring permissions. The assistant's
Curve builder page report describes saved ingredients, not unsaved graph edits.
These tools do not run portfolio risk or interpret dependency counts as exposure.

The three starting recipes are:

| Recipe | Definition |
| --- | --- |
| `ng_prompt` | Position one among the retained nonexpired monthly contracts. At the exact recorded last-trading cutoff, the expired contract leaves the sequence. |
| `ng_balmo` | Arithmetic mean of one daily forward for every delivery date from the context date through current month-end, inclusive. All daily forwards are priced at the same context instant. This is distinct from a separately quoted BALMO mark. |
| `ng_average` | A mean across an explicitly selected history window for each of positions 1–12, preserving twelve output points. The starting example uses twenty prior calendar dates, excludes the context date and says so in the editor. Business-day windows require an exact calendar. |

Historical selection has two explicit meanings: resolve each relative position at
each sampling instant, or resolve today's dated contract once and sample that
same contract's history. Price retrieval never promotes a later contract when a
required mark is missing. Every selected date and contract is required; duplicate
or missing observations fail rather than changing an average's denominator.

Date windows use context, inclusive remaining-month dates, prior calendar dates,
prior business dates or an exact published schedule and occurrence range. Schedule
bindings remain references rather than copied dates. Sampling uses the exact UTC
time of day of the selected snapshot. Current inputs retain the selected snapshot's
exact observation pins; historical samples use the latest final correction visible
at the selected knowledge cutoff. These policies are explicit graph fields. The
current implementation reads history within one exact definition bundle's
applicability. Cross-revision continuous histories require a later contract.
Explicit `freeze_final_future` source edges can consume an expired future's final
settlement. Historical sampling requires a single unambiguous final event at or
after its expiry and no later than the sampling instant, with visible corrections
resolved within that event. Multiple final events reject. At the current context,
the final fixing must already be pinned in the selected snapshot.

Past samples are frozen observations. Current projected samples declare their
primitive quote factors. Scenario execution supplies changed typed input samples
and reevaluates the graph; the recipe does not fetch replacement prices inside a
calculation. Exact rational means retain the quote currency, quantity and
multiplier. Only display formatting rounds the result. Receipts include input
observations, sampling instants, actual dated contracts, output dates and live
factor declarations. Business date labels are dates; displayed instants follow
the user's time zone.

Formula mode represents those same nodes and typed edges, for example:

```text
source = source(curve="ng_monthly")
selection = select(mode="positions", first="1", count="1", binding="each_sample", source=@source)
dates = dates(mode="context", sampling="context_utc_time", corrections="exact_context_frame_history_latest_visible")
prices = sample(selection=@selection, dates=@dates)
output = output(values=@prices)
```

Parameters are quoted strings; `@name` refers to another node. This language
cannot execute scripts or SQL text. Backend formatting and compilation allow
switching between the visual graph and its formula.

A `weighted_contracts` node connects multiple named source ports to explicit
contract members. Each row names its output position, source port, exact contract
ID and dimensionless weight. The source catalog supplies the eligible member
identities and delivery labels; the browser edits and transports rows without
resolving contracts or applying weights. `signed_sum_v1` preserves signed weights;
`normalized_weighted_mean_v1` requires nonnegative weights and a positive sum.
Every source port must be used, and duplicate output/port/contract rows reject.
The resulting selection feeds the ordinary sample node, so historical sampling
and current quote connections keep the same policies as other recipes.

Formula mode carries these same rows in a typed `contractWeights` array. The
managed backend alone compiles and formats formulas, validates mappings and
performs arithmetic. Saved rows retain exact source-node, source-curve/member and
version foreign keys under migration 0080.

D186 removes the SQL panel executor and its UI/API alternative. The sole recipe
engine is `custom_curve_recipe_v2`; unsupported old engines and SQL nodes reject.
Migration 0080 refuses a database containing saved recipes. An existing installation
must explicitly reset/rebook its earlier recipes before adopting this schema
baseline; the migration does not rewrite immutable saved or booked history.
The [cutover checklist](connected-calculation.md#adopting-the-schema-cutover)
covers retained jobs as well as recipes and explains the installation prerequisites.

Save requires current authoring permission, an exact session snapshot and an
optimistic generation. Publish requires separate publishing permission. Published
versions and their normalized graph relationships are immutable. Request replay
retains one exact command per current actor; uncertain network outcomes can retry
the original command. Full-content retry responses retain exact definition-bundle
and curve-version foreign keys and require current read access to both.
Historical views cannot author or publish, and current authority is rechecked
for source definitions and schedule/calendar references.

## Default price shock (D502)

A custom curve version is published with its default price shock:
`shockDefault` on `POST /api/custom-curves/publish`, an exact positive absolute
`amount` in its output's price unit. Its output has no trading tick, so a default
in ticks is refused (`curve_shock_default`), and publishing without one is refused
with `curve_shock_default_required`; a deferred database constraint refuses any
publication that records none. The assistant's publish operation is the same
command and states the default too. **Details** shows the field on a draft,
pre-filled from the previous published version's default in force at the selected
close for the person to review, or empty; a published version shows its revisions
and records the next one with publishing authority. The
[risk engine](risk-engine.md#curve-shock-defaults-d502) describes revisions and
the risk catalog's use of defaults.

The As of control is a market-close calendar. Available days are qualified by the
managed backend for the selected curve, or the complete custom graph including
its history window. A date with incomplete inputs cannot be selected. Calendar
days and close times display in the user's time zone; selecting one retains the
same exact UTC snapshot and its financial business date. Multiple closes or
corrected snapshot versions on one displayed day require an explicit choice.
The calendar does not choose a substitute date or alter the separate effective
date and knowledge-cutoff controls.


## Contract observation terms (D391)

A `contract_observations` node (implementation `contract_observation_terms_v1`)
states a contract price as averaged observations of contract positions. Its one
`source` port takes a native curve's retained contract universe. For each target
month from `targetFrom` (the first day of a month) through `targetCount` months
it returns one cell: the sum of its groups. A group is the normalized weighted
mean of its terms, so weights `2` and `1` give exactly 2/3 and 1/3. A term is
the mean over its observation days of one position, less the mean of its
`lessPosition` over the same days when one is stated.

Each node has 1 to 16 typed `observationTerms` rows: `ordinal` (contiguous from
0), `group`, positive exact `weight` text, `position` (1–120), `lessPosition`
(explicitly `null`, or another position) and `period`:

| Period | Observation days |
| --- | --- |
| `calendar_month_of_delivery_v1` | The target month's days. |
| `trade_month_of_delivery_contract_v1` | The days on which the target's delivery contract is position 1 at that day's sampling instant, from the prior contract's expiry date through the delivery contract's expiry date. |

`days` is `calendar_days_v1` or `business_days_v1`; business days also require
an exact `calendar`, which is pinned like a business-day date sequence's. The
node also states `roll=contract_expiry_roll_v1`, `sampling=context_utc_time` and
`corrections=exact_context_frame_history_latest_visible`. Every setting is
required. Explicit roll boundaries are not supported by this operator.

Positions resolve at each day's sampling instant: the day at the selected
context's UTC time of day. On a last trading day sampled at or after the
recorded expiry, the next contract is already position 1, so that day belongs to
the next contract's trade month; no day is priced on two contracts. Days before
the context date read their retained historical samples and are frozen. The
context day is frozen too: it reads the context frame's own observation of its
selected contract at the valuation instant, as the swap observation path fixes
an observation at that instant, and a frame without that observation (or with
only an earlier mark) refuses with `recipe_input`. Only later days read the live
context sample of the contract selected for that day and move with that
contract's quote; a later day may live-project the same contract the context
day froze. Nothing is carried or estimated: a past observation day without its
sample refuses with `recipe_input`, and an average is never taken over fewer
days. A preparation reads at most 366 past observation days across its
observation nodes, one historical frame each, and refuses more with
`custom_curve_definition`; the context day and later days read the context
frame and are not counted. Every
observation day is sampled at one UTC time of day, so a window that crosses a
daylight-saving change of a local-time close is not modelled. The existing
refusal of historical `sample` nodes that read after the context date is
unchanged.

The node itself feeds only a curve combination (`weighted_panels`, for example
to add a differential) or the output; other consumers refuse with
`recipe_definition`. A consumer reading the published output through
`published_source` may still average, look up or splice its cells. A source
node carrying contract price terms that feeds this node is not refused when
saved; its context-day observation refuses with `recipe_input`, and so does a
composite (`Add` or `ScaleAdd`) source curve, which derives its prices from other
curves and has no settlement or mark of its own to freeze. Managed checks cover
both; each has its own message. Such a curve's kind is `observation_formula`. Formula mode carries the
rows in a typed `observationTerms=[...]` argument. The terms enter graph
equality and formula text; the terms and the resolved windows enter the
canonical declaration and its manifest. Refusals number terms from 1, as the
editor labels its rows, while the stored and sent `ordinal` is 0-based. Each
term refusal is `recipe_definition` and names the term and member, for example
`Observation term 2 position: …` for a blank (`null`) position of the term with
ordinal 1; a group whose weights cannot be summed below 10^24 refuses when saved,
naming its terms the same way, and a window with no observation day refuses with
`recipe_input` naming the term (`Term 1 has no observation day for 2027-01.`).
A `position` or `lessPosition` present as anything but a whole number or `null`
(text such as `2e`, a fraction such as `1.5`, a whole number beyond the 32-bit
range, a boolean or an object) refuses
with `recipe_definition` and `An observation term position must be a whole
number from 1 to 120.` while the body is read, on preview, save and every other route that
reads a definition; that message cannot name the term. An absent member is a
malformed request (`400 request_format`). Stored and written positions are
numbers or `null`. Other refusals are structured: a
trade-month target without one delivery contract or without a prior contract, a
position beyond the universe, a calendar that does not cover a window or an
empty window refuse with `recipe_input`; a missing or mismatched calendar pin
refuses with `recipe_reference`.

Migration 0252 retains the terms in `custom_curve_observation_terms` and
revalidates them at publication. Every owned preview's migration loop qualifies
it against drifted predecessors; `--contract-observation-curve-check` also
qualifies it once against a populated prior schema, the base preview fixture
loaded in one transaction. The synthetic crude fixture and its HTTP check
run with `--contract-observation-curve-check`; adding `--browser-check` runs
the Curve builder suite. The only consumer is that synthetic formula curve; no
trade or Side consumes these outputs yet.

A published curve that reads contract observation terms, itself or through a
`published_source` at any depth, is not a trade projection until a consumer is
qualified. Projection choices never offer it, and projection admission refuses
it with `custom_projection` (`A curve that reads contract observation terms has
no qualified trade projection.`) before any output shape is compared: the
published-projection qualification used by gas compositions, and swap
observation options, preview, booking, amendment, draft pricing, draft risk and
scheduled pricing, which read the projection from their own terms and refuse it
first. When a curve's newest published version reads these terms, its older
ordinary versions stay choices, but none is marked as the version in force under
the context. Curve preview, save, publication, `published_source` consumption,
`market/dates` and market preparation are unchanged.

Gas setup publication does not check for such a curve: a setup can name one as
a point's pricing curve. Every valuation through that setup, from ticket preview
and booking to the Blotter, is then refused with `custom_projection`, and the
ticket's forecast choice does not offer it.

A gas point's forecast curve must cover only the days whose prices a valuation
still reads from it (D366, amended 2026-12-10). A curve that selects contract
positions under the context rolls forward as contracts expire. Once a held
trade's gas days have ended and their payments no longer need a forecast, the
curve may roll past them, or run out of live contracts, and the trade still
values. A day that still reads the forecast and falls outside its outputs
refuses with `custom_projection`.

The gas ticket's forecast choice follows the same rule for its physical side: a
curve is offered, and a point's configured curve accepted, when it covers every
gas day of the term not yet ended at the context, in the quote's price unit.
Ended days are not checked, so a started trade's retained curve is still offered
after it rolls past them. The ticket qualifies an indexed payment's forecast
choice over the same undelivered days; it does not read each day's payment
fixing. An ended day whose fixing is not yet published in the context is
therefore qualified only when the preview or booking values the payment, which
refuses with `custom_projection` if the curve no longer covers it, and an
undelivered day whose fixing is already published is still required. A curve
that no longer publishes any output under the context, for example a front
position with no live contract left, is not a published projection choice and
is not offered. An administrator's in-term load of a composition with exercise
or quantity rights books without a valuation and still qualifies every day.


## Published outputs in booked projections

`SwapFloatingInput.CustomProjection` is optional and has no inferred value. It
names `catalogId`, `curveId`, `version`, `outputNode`, `position`,
`implementation=published_custom_curve_projection_v1`. Monthly reset selection
uses `selection=single_output_position_v1` with an explicit nonnegative position.
Daily reset selection uses `selection=exact_delivery_interval_v1` with an explicit
null position. It maps each unresolved reset to exactly one computed output with
the same half-open delivery interval, independently of output order or sample
date. Missing or ambiguous matches reject. Both modes require the contractual
index's exact quote unit and the same source catalog and market revision;
cross-revision histories and inferred interpolation remain unsupported.
The position field is required in both modes; omission does not mean null.

The published recipe supplies only the unresolved projected price. The existing
index/fixing qualification, frozen actuals, independent payments, direction and
external quantity rules still govern the swap. Exact rational projected prices
reach scheduled cash and PV without an intermediate decimal rounding step.
Daily consumers select graph roots by delivery interval before loading forecasts.
The full symbolic recipe retains its delivery metadata and original output
indices; only demanded eligible samples compile. Demands for shared exact
ancestors coalesce before historical loading, so overlapping consumers share one
sample identity. Already-fixed resets keep their actuals and the period's full
averaging denominator, without preparing their expired forecasts.
Swap observation options qualify a custom projection the same way: only the
observations whose fixing is not yet due at the context must fall inside its
published outputs, with the contractual quote unit (D366, amended 2026-12-10).
A curve that selects contract positions under the context may roll past the
fixed observations. When every fixing is due the projection prices nothing:
options still require the reference to be a visible published version under
the context, with outputs in the contractual unit and, for a single-position
mapping, that position, but compare no delivery coverage. A curve with no
published output left under the context, such as a front position with no live
contract, is then refused, as it is not a projection choice either.
Legacy floating-side identities retain their prior canonical encoding; the
custom-bound variant names its complete descriptor in version 5.

The trade editor requires an explicit price-source choice: the ordinary index
projection or a compatible published custom output offered by the authorized
backend catalog. Each offered output includes its exact descriptor and supported
sampling terms. The browser passes that descriptor unchanged through draft
Price/Risk, booking and amendments. A retained choice that is unavailable in the
selected context remains visibly unavailable; it cannot silently become ordinary
pricing. Changing terms or the header context clears stale calculation results.

The saved graph connects to the shared valuation provider. Historical sample
observations remain frozen, and current primitive quote shocks propagate through
the graph into each affected swap and book. A durable job retains exact version,
output and sample-observation relationships under its certified context; a worker
reconstructs those pins and verifies the admitted manifest. Changing the working
UI context cannot change a queued calculation. Current authorization still
controls reading, execution and publication.

Overlapping versions may require different exact historical sample frames.
Retention preserves the existing source/date/contract evidence and adds a
representative only for an otherwise missing frame, carrying all its exact
selections. It does not merge observation sets or change snapshot/graph identities;
previously covered receipts retain their original form.

## Effective version timelines

**Effective versions** loads the selected logical curve's retained activation
timeline. An authorized publisher supplies up to 64 disjoint half-open effective
date intervals, each naming an exact published version/output, and a reason.
**Publish complete timeline** uses `complete_effective_timeline_v1`, an expected
revision and a stable request ID. Each revision replaces the complete timeline
for later committed knowledge. Omitted dates are inactive; an empty timeline
deactivates all dates. Saved versions remain independently available.
Every request and interval field is required, including the explicit zero
expected revision for a first publication; omitted dates never become minimum dates.

**Preview effective version** first selects the latest plan committed by the
header's certified knowledge cutoff, then the interval covering its effective
date. Missing coverage or unavailable targets fail without falling back to an
older plan. The existing evaluator checks exact source revisions and all normal
pricing inputs. This operation selects a definition; activation alone does not
certify that every date in its interval has price coverage.

The response retains the plan revision, certified publication time, selected
interval and exact recipe. Ordinary **Preview** explicitly returns to the exact
version. Entering Live with an effective preview follows activation corrections;
entering with an exact preview preserves its selected version. Booked trades and
queued jobs always keep their exact admitted references. Timeline edits clear
calculated output and must be published or reloaded before effective preview.
Uncertain writes retain their original request for reconciliation.

Interactive preparation reads visible observation history for the selected source
revision before sampling. Source topology is compiled without pricing it; shared
connected nodes evaluate on demand. `SourceCompilations` and `DeclaredSourceNodes`
report preparation separately from evaluated graph work. The current portfolio
materializer still performs and counts its futures build pass. Historical query
pushdown and end-to-end financial workload qualification remain work; the integer
graph benchmark does not qualify this loading path.

Use an isolated synthetic preview with the additional monthly/daily panels:

```sh
python3 tools/run_preview.py --pg-bin /path/to/postgres/bin --dotnet /path/to/dotnet --with-custom-curves
```

The additional panel is original synthetic data, without exchange-listing claims.
The normal preview remains unchanged unless this flag is selected. The 17 December
frame leaves out the published final settlement of the December 2020 future, so
`ng_fixed_bridge` and `ng_fixed_location` have no price there. With
`--with-regional-seed` the frame is complete; see the
[regional examples](regional-seed.md).

The panel has a price on every calendar day from 18 November to 31 December 2020. Without
`--with-regional-seed`, `ng_average` therefore returns values at the closes from 8 to 31
December, which have twenty earlier days, and refuses with `missing_observation` at
earlier ones. With it, the monthly panel also has its prices at the regional cutoffs, and
the recipe returns values at the December regional closes.

The preview also [generates weekday closes](risk-factor-history.md) for 2020 up to 14
December. It keeps the panel's price where there is one and generates only the others, so
each contract has one price at a close.

The December 2020 future settled at 3.25 on 28 November, which is its only final
settlement. The [end-of-day setup](end-of-day.md#seeded-end-of-day-walkthrough-d526)
supplies one only to an expired future that has none. Earlier days of a recipe read the
recorded settlement, not the pins of their own closes. Without `--with-regional-seed`,
`ng_fixed_bridge` and `ng_fixed_location` can therefore be sampled on 17 December too, from
the 18 December close. With it, each December regional close prices them on its own day and
refuses earlier days with `missing_observation`, because their panels have 16:00 UTC prices
only.

Verification uses `--custom-curves-check --browser-check --browser /path/to/chrome`; the same
check is included in `tools/check_all.py`.

That check's fixture has no generated price history and no end-of-day setup.
`--custom-curves-startup-check` starts the interactive preview above, which has both,
previews the three starting recipes at the 18 December 2020 close, samples
`ng_fixed_bridge` and `ng_fixed_location` on the five days before it and exits. It runs
alone: other named checks, `--check` and `--with-regional-seed` are refused. The `risk`
group of `tools/check_all.py` runs it, with the other checks of the generated history.

The booked projection and retained worker check uses `--connected-portfolio-check`.
Managed targeted checks include `--connected-recipes`, `--custom-projection` and
`--connected-portfolios` in MarketData.Checks, plus the Rates swap checks. These
commands describe executable verification gates; they are not deployment claims.

An exact recipe schedule reference retains its published version after a symbolic
successor is published. The reader checks that version's own effective interval,
certified publication order/transaction and knowledge time, and current calendar
access; it does not substitute the active schedule's dates or extend the old
version's effective coverage. The active schedule library keeps its separate
bitemporal selection. Recipe evidence retains the original publication receipt.

The combination checks cover independent historical panels, exact interval/unit
matching, explicit signed and normalized weights, partial daily demand, repeated
ancestors and bounded provenance expansion. The booked integration check uses an
independent rational-price oracle for a two-parent curve, verifies each parent
and child output sensitivity, nests stresses without changing the base, and
compares retained-worker factors and input evidence with the interactive result.
Browser checks exercise blank required choices, backend composition and preview,
saved identity preservation, weight removal, stale-result clearing and narrow
layouts. Assistant checks cover explicit review, unpriced reopening, owner/source
authorization and the original historical pin. These synthetic checks establish
the supported contracts; they do not qualify financial throughput or Swarm
failure recovery.

## Raw component history

The History tab and **View component history** inspector action sample a relative
contract selection, an exact weighted-contract mapping, or its sample step through
the backend under `raw_component_history_v1` (D262). The view does not edit or save
the graph. It removes downstream averaging only from the temporary inspection.
Choose the component, prior calendar or publication-business dates, count and
whether to include the context date; business dates also require a calendar.

An `each_sample` selection resolves the canonical traded contract separately at
each sampling instant. Prices remain raw: roll jumps are neither smoothed nor
back-adjusted. A `context` binding retains its selected contract across dates.
The chart uses observation time, and the table and tooltips identify actual
dated contracts. Exact weighted mappings retain their declared weights.

Sampling uses the selected close's UTC time. Historical corrections are the latest
visible at the selected knowledge cutoff; the context close retains its exact
snapshot pins. Every required observation must exist, and all samples must fall
within the selected exact definition revision's coverage. Missing prices do not
promote the next contract or trigger interpolation. Saved identity and references
are validated before inspection. The browser renders server-returned prices and charts.

This view does not replay arbitrary aggregated outputs, daily-delivery panels or
published recipe outputs across historical contexts. Cross-revision continuous
histories and adjusted roll series remain separate work.


## Component labels

Graph cards and the inspector show an icon and a written label for the backend's
output type: Curve, Contract selection, Date sequence, Price panel or Curve output.
An individual exact member in a source or mapping has a separate Dated contract
icon and label. Source cards also show the catalog's curve kind in words, alongside
the existing kind badge (including Interest rate when supplied by the catalog).
These labels distinguish object shape from financial kind; they do not infer an
asset class from a name or introduce rate-curve operators that the backend does
not support. Browser code only presents the supplied types.


## Binding mixed delivery grids

A published output with disjoint compatible delivery intervals can be selected
using `containing_delivery_interval_v1`. Each query must fit wholly within one
source interval; gaps, overlaps and crossed boundaries reject. A monthly output
may serve many daily queries while remaining one graph coordinate and native
factor. There is no inferred interpolation or separate daily wrapper definition.

Financial reset schedules and the future-delivery physical gas ticket qualify
choices under the same exact authorized context. Native index/fixing metadata
remains contractual; the forecast source is a separately retained exact published
reference. Stored `curve_price_lookup` rows carry the policy and query bounds.
Common preparation discovers these sources from schedule price terms, including
retained program lookups, and loads only their demanded closure. Normal
instrument PV and immutable shared scenarios determine risk.


## Curve risk settings integration (D551)

See [curve risk settings](curve-risk-settings.md) for the versioned configured
price contract, model-step sizing, existing curve-edit authority, retained worker
receipts and compatibility rules. Publication and deployment are separate steps.
The [delivery status](plan.md#curve-owned-shock-defaults-d502) distinguishes
merged capabilities from remaining consumer work.

## FX conversion nodes (`fx_convert`, D552 / D563)

Connected FX price conversion (`ConnectedFxConvert`, D552 merged on `master`, PR #531)
and database-persisted `fx_convert` custom curve nodes (D563 merged on `master`,
PR #554, migration
[0529_fx_risk_jobs_and_custom_curve_nodes.sql](../db/migrations/0529_fx_risk_jobs_and_custom_curve_nodes.sql))
convert a price panel explicitly into a target currency and optional target
quantity unit (`consistent_exact_unit_ratios_v1`) without severing upstream
commodity or FX graph dependencies:

- **Persisted schema and SQL guards (`0529`):** `market_data.custom_curve_nodes.kind`
  admits `'fx_convert'`. Trigger `fx_convert_publication`
  (`market_data.guard_fx_convert_publication()`) validates at publication that
  the target currency exists in the sealed reference revision, the explicit
  `fxSource` table code and conversion parameters are well-formed, and
  same-currency conversions supply no cross-currency FX legs (keeping sync/async
  unit resolution aligned in `market_data.recipe_price_units()`).
- **Connected shock propagation and worker pinning:** A commodity quote shock
  propagates through the `fx_convert` node into the converted output; an
  `FxShift` on the declared FX table pair propagates into the converted output
  while keeping commodity quotes fixed. Durable `risk.jobs` pin every
  D375-visible FX table referenced by a recipe's `fx_convert` nodes under
  `custom_curve_fx_v1` in `risk.job_fx_tables`. Since D647 (pending review and
  merge) each pinned revision must be in force at the job's valuation instant:
  an `fxSource` given as a code reads the revision in force, and one given as
  `code@revision` is refused with `fx_table_revision` unless it names that
  revision. See
  [FX curves and reporting-currency P&L](fx-reporting-design.md).
