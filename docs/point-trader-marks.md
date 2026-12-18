# Direct point market values

Status: locally qualified native, populated-upgrade, managed and actual
HTTP/browser consumers on the combined facility, certificate and financial Transport
baseline. D417 completed the subsequent Side alignment; see
[instrument contracts](instrument-contracts.md) and the dated
[release baseline](hosted-pilot.md#verified-release-baseline) for deployment evidence.
Publishing a market value does not adopt it into a trade.

The current consumer records a genuine final TraderMark for one exact source,
series and value instant through the ordinary market-data permissions. Discovery
requires ReadMarketData; preview and publication additionally require
ImportObservations. Neither trade, gas-operation nor inventory authority is
needed. Missing values remain absent, and zero or a negative value is explicit.

## Exact inputs and publication

The installed policy is `manual_final_direct_point_trader_mark_v1`. Select its
exact sealed market definition, reference catalog/revision, direct outright
curve/member/series, source, quote and microsecond value time. Select business
date and knowledge independently. Generic fact authoring permits an expired
contract; financial consumers enforce their own selected-instant eligibility.
Optional exact quote/live filters are discovery restrictions, never trade
adoption or authority.

The selected point displays its backend currency, quantity-unit symbol and exact
quote multiplier. Preview, publication and retained status disclose the same
immutable quote facts. The UI neither converts the amount nor infers a financial
interpretation from those labels.

Setup works before any observation or successful curve evaluation exists. It
returns a complete searched page with current predecessor identities and explicit
unavailable reasons. Competing streams, preliminary predecessors and hidden
corrections refuse. No current date, row order or substitute value resolves an
ambiguous point.

The backend normalizes signed plain exact decimals and publication evidence.
Event/revision control identities use length-prefixed exact UTF-8 fields; they
exclude value, actor, evidence and curve aliases. Imported event/revision
identities remain opaque. Typed foreign keys, native point checks and deferred
receipt/observation seals authenticate the actual published fact and its real
knowledge-event order and publication transaction. A commit-certified knowledge
time becomes available through the existing later certificate operation; the
producer never invents one before commit.

Preview invokes the real native producer under rollback. Original market-read
and import authority bounds survive waits and preview rollback. Commit admission
rechecks the exact source, current permissions and original deadlines. Runtime
workers receive no publisher operation or raw command-journal access.

## Idempotency and recovery

An operation ID returns its first exact outcome; a changed request with that ID
refuses. A genuine final predecessor with the requested canonical value is an
acknowledgement of that predecessor, even if a later correction is now current.
It publishes no observation or event, never moves the head backwards and does
not reserve its prospective successor token. A later different value may still
use that token. Comparing only the explicitly selected predecessor also preserves
a real A20 to B21 to C20 correction sequence.

Only actual observations reserve revision identities. Deferred seals independently
refuse a changed receipt that attempts to publish its predecessor's equal value.
Accepted outcomes identify the actual observation revision and predecessor;
prospective tokens remain request control data.

Actor-bound status needs read authority, not import authority, and serializes
behind publication before returning absence. Recovery retains the original
source/context without refreshing heads or recreating an unavailable input
frame. Uncertain requests stay retained for status or an unchanged authorized
retry. A reviewed local dismissal after checked absence cancels no server work.

## Explicit use of published inputs

An optional original snapshot fingerprint describes the complete retained input
matrix, with independent reference versions, rates, frozen observations and
roots. Its absence cannot prevent publication. It grants no market authority.
Business success remains visible if optional input reconstruction is unavailable.

Record and status return only an offer to use edited inputs. The explicit inputs
operation authenticates the accepted receipt, original session frame/fingerprint
and every independent source. It adds or replaces only the accepted exact point.
Frozen targets, ambiguous selected points, conflicting roots and unavailable
independent sources refuse without changing other inputs.

Only a committed read installs the stable edited frame. Repeated installation
requires equal complete input content. The edited working frame clears prior
knowledge/close claims while retaining the original business date, value time
and all unaffected inputs. UI application requires an explicit action and a
second actor/header/source check. Financial mark adoption remains a separate
reviewed operation under its own current certified context.

## Forward-curve file import (D595)

Status: implemented on the branch as a managed HTTP contract. Parsing has its own
checks, and `tools/check_point_trader_marks_browser.py` reviews, refuses, records,
retries and corrects a file of one point over HTTP against PostgreSQL 19. A page
control, files of many points and their timing remain to be done.

A file publishes many points of one exact source at the selected business
instant, through the producer above. Review and record use
`POST /api/market-values/import/review` and `/import/record` with the same body:

| Member | Meaning |
| --- | --- |
| `operationId` | The import's request identity. |
| `ownerId` | The owner returned by `market-values/setup`. |
| `context` | Certified context, value instant and business date. Every row is published at this instant. |
| `source` | The exact definition revision, reference catalog and revision. |
| `text` | The file, comma separated, or rows pasted from a spreadsheet (tab separated). |
| `evidence` | Where the values come from, applied to every row, 1 to 2,000 characters. |

Format `forward_curve_marks_csv_v1`. The first line is exactly
`curve,delivery_from,delivery_to,value`. Each row names a directly marked curve
by its code, the contract's delivery period as `YYYY-MM-DD` dates exactly as the
point's label shows it, and a signed plain decimal of at most 18 places. A
byte-order mark, CRLF line endings and trailing blank lines are accepted. A file
holds 1 to 1,000 rows and its request at most 256 KiB. A synthetic sample is in
[forward-curve-import.csv](examples/forward-curve-import.csv).

Nothing is inferred. A missing value is an error, never a withdrawal. Quoted
cells, thousands separators, exponents, other date formats, a blank row inside
the file and a repeated curve and period are refused. Each row must match
exactly one point under the source, live at the value instant
(`live_at_value_time_v1`): no match, several matches, an expired contract, a
competing or non-final current value and a value not known at the cutoff are
reported against that row.

Every row is checked, and the reply lists every problem as
`{row, column, code, message}`, where row is the file line (the header is line 1,
and row 0 is the file as a whole). Review runs each row through the producer
under rollback and states its effect: `publish`, `acknowledge` an equal current
value, or `already_recorded` by this import. Record publishes all rows in one
transaction, or, when any row is refused, nothing; the reply then carries
`recorded: false` and the errors.

Each row's operation is derived from the import operation, the curve and the
delivery period. Retrying an import returns each row's first outcome. Sending a
different value for a point under the same import operation is refused with
`curve_import_conflict`; a new import publishes it as an ordinary correction.
An import never offers the edited-inputs view or adopts a value into a trade.
Recording holds the point setup lock until it commits, so other point
publications wait for a large file.

## UI and qualification

The ordinary pane is reachable from an exact curve source even when curve
calculation fails or no frame exists. Policy, point and signed value begin
unselected; times use the selected display zone and shared clock resolver.
Search/paging, review and retained-request controls preserve actor/context fences.
The browser performs no price normalization, expiry policy or identity derivation.

Native checks cover genuine first publication, correction and acknowledgements,
imported lineage, forged counterpart rejection, exact temporal cuts and read-only
recovery. Original read/import absence and deadlines survive real scope and
publication waits despite active successor grants. Final admission independently
rejects a later correction after eager validation, permits unrelated points and
authentic old acknowledgements, and serializes equal or conflicting first writes.
Eight literal identity vectors cover exact UTF-8, opaque whitespace, distinct
Unicode normalization and fixed-six microsecond instants.

Managed checks cover exact decimal/closed-command behavior, receipt tampering and
complete multi-source input preservation. The 21 actual browser checks cover a
market-only editor, first value, corrections, equality acknowledgement, preview
rollback, lost-response status, unavailable optional frames, explicit edited
inputs, read-only actor isolation, quote disclosure, local time and phone layout.
Native postconditions retain three changed observations and one acknowledgement
for the correction sequence, with no automatic financial adoption or trading
publication. Separate explicit Transport adoption values the genuine 20 and
independent fee of −12.50 as 7.50.

The populated upgrade preserves imported observations, exact reference and
financial rows, existing valued sources, and unrelated helper ownership,
privileges and settings. Protected observation-helper drift and unexplained
reserved revision identities refuse installation. These disposable synthetic
results do not authorize schema activation or production deployment.
