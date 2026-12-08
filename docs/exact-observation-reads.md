# Exact observation reads

D336 addresses native swap entry timing out while reading an already selected
frame. Its exact-id query still invokes the observation policy's complete
visibility set, enumerating unrelated history. The same path serves human and
assistant reads; increasing timeouts would retain that unnecessary work.

Keep one server visibility algorithm. The existing bulk visibility function
delegates to an internal core with no requested scope. The exact reader supplies
an explicit catalog, revision and pin array; its candidate rows are bounded by
those ids before knowledge-receipt and close joins. The newest close for the
bound session and day is selected before eligibility filters. Its visibility
checks the entire close once, including pins outside the requested array.

The definer point reader preserves ordinary SELECT privilege, the complete
SELECT-policy contract, current market authority, per-row authority deadlines,
and the risk worker's live claim. Unknown policy/RLS changes refuse. Final checks
refuse expiry or lost authority instead of returning a partial successful read.
Duplicates, empty arrays and native row order retain their existing meaning;
mixed-null inputs cannot select bulk data. No endpoint, tool/event shape, agent
grant, business operation or numerical policy changes. No table is added.

Qualification covers native managed reads with broad enumeration forbidden,
ordered equivalence to actual RLS in working and retained contexts, per-session
post-cutoff close pins, newest-close precedence, complete-close validity,
permission/policy/role changes, expiry and unchanged bulk/correction reads.
Independent adversarial review is required for these authorization and temporal
boundaries. Public fixtures and results are synthetic; production observations
and GUI evidence remain outside the repository.

## Selected fact history and calendar frames (D354)

The point reader's final physical fetch also stays parameterized by each exact
authorized identity. A guarded `LATERAL` lookup prevents the opaque visibility
set's row estimate from choosing a scan of unrelated observation history. The
same ordering, row clock and final authority/policy/worker checks remain in place.

The context-alias consumer also needs corrections of the selected facts. Migration
0211 adds `security.read_observation_facts`: private, indexed candidate lookup
follows the requested catalog, revision and five-part fact key. One materialized
call to the existing exact reader authorizes all candidates. Only facts with an
original requested anchor in that same authorized set can return their siblings.
An invisible raw anchor never grants access to another visible revision. No
second visibility algorithm or historical-permission lookup is introduced.

Migration 0223 also keeps each requested anchor lookup parameterized in the
history wrapper and both exact-input branches of the visibility core. A large
close must not make those joins switch to scans of unrelated history. The
2,605-anchor regression checks tuple work under custom and generic plans;
adding another 2,605 unrelated facts leaves the measured work at 7,855 in both
cases. This qualifies bounded work for that synthetic request, not a hosted
latency guarantee. Installation refuses changed helper definitions, owners,
ACLs or configurations; the visibility predicates and publication checks stay
in the retained functions.

Migration 0225 also drives close-pin, knowledge-event and knowledge-receipt matching
from each admitted candidate through their existing exact indexes, and deduplicates
requested IDs once for the visible anchor gate. It retains the complete-close check
and the single authorized sibling set. Both functions pin `jit=off`, because a large
request's custom plan is otherwise JIT-eligible and first-use loading of LLVM on a
cold host can consume the read's deadline. The owned batch regression compares complete ordered rows to ordinary RLS
for 32,768 distinct pins, corrections and duplicate requests under custom and
generic plans, within a five-second statement deadline. This is a synthetic
correctness and scaling check, not a hosted latency qualification.
The publication-pricing calendar check exercises the same exact-reader path under
a certified historical context, including the final publication series.

The existing reader checks its complete policy/SELECT contract, current
authority, retained context, newest close and worker claim before publication.
The history wrapper also retains its original authority deadline; a later grant
cannot extend an in-flight read. Candidate construction and final-authorized
anchors share one data statement. Nested volatile functions are not claimed to
freeze their own snapshots; concurrent-close and correction checks qualify the
boundary explicitly.

Calendar frame reads use the exact reader for each requested frame. Optional
series selection filters the returned display samples after complete-pin
visibility is counted, so a hidden pin outside the displayed series still makes
the frame incomplete. Frames remain ordered, and the unfiltered path continues
to deliver one frame payload at a time. Bulk correction-history and window
consumers retain their separate reads; neither a general latency claim nor a
financial calculation change follows from this increment.

Each exact-frame batch captures one native authority deadline before its data
statement. A subquery barrier evaluates the frame payload before comparing the
database clock with that original deadline; an expired payload is refused before
it can be yielded. A pre-existing later-starting grant can authorize a fresh
batch, but cannot extend this one. This does not claim that nested volatile
functions share one latest-close snapshot.

## Scoped observation-window reads (D530)

Migration `0481_observation_window_reads.sql` adds
`security.read_observation_windows(catalog uuid, definition_revision uuid, windows jsonb, explicit_pins uuid[])`
and `PreviewDatabase.ReadObservationWindows` for callers that need observations
within bounded `(series_id, source_code, role, observed_from, observed_to)`
windows plus optional explicit pins (futures margin sources, custom-curve window
reads, contract observation samples and calendar window checks). Previously,
those callers queried `market_data.observations` directly and invoked
`security.visible_observations()`, enumerating the catalog's entire visible
observation history.

The function validates all inputs strictly (rejecting NULLs, malformed JSONB
keys/types, non-1D arrays, NULL pins, unordered/non-finite timestamps and more
than 16,384 windows with `22023`), merges overlapping or touching intervals per
`(series_id, source_code, role)`, finds candidate observation IDs via
parameterized `LATERAL` lookups on `market_data.observations_history`, and
authorizes and returns the resulting rows solely through
`security.read_observation_pins`. No second visibility policy is introduced.
The wrapper captures an initial `security.authority_until('ReadMarketData')`
deadline before reading and re-verifies `clock_timestamp() < until_at` and
`security.read_observation_pins` before returning, preventing a prepublished
later-starting grant from extending an in-flight read.

## Bounded close visibility and header-only discovery (D530)

Migration `0482_bounded_close_visibility.sql` addresses historical close
discovery and batch visibility scaling on multi-month catalogs:

- Adds four covering indexes (`market_close_pins_visibility`,
  `observations_visibility`, `knowledge_events_visibility` and
  `market_knowledge_receipts_visibility`).
- Decomposes the historical pin predicates in `security.market_close_visible`
  and deduplicates `(observation_id, definition_revision_id)` pairs in
  owner-only `security.market_close_batch_visible` strictly over the requested
  closes so unrelated catalog `knowledge_events` and `observations` are never
  scanned.
- Captures the initial `until_at` deadline in `security.read_market_close_parts`,
  calls `market_close_batch_visible` before reading payload rows, and runs
  owner-only `security.market_close_batch_authority` after payload assembly
  rather than repeating the full pin scan twice.
- Adds `security.read_market_close_headers(catalog, expected_context, max_count)`
  (guarded by `has_table_privilege`, owner-only `exact_market_closes_policy()`,
  and exact `pg_get_functiondef` SHA-256 scalar pinning) so navigation,
  summary catalog and context-switch endpoints discover close headers without
  materializing pin matrices. `security.close_session_is_listed` is evaluated
  only on sessions with at least one proven-visible candidate close, and hidden
  top candidates, unlisted sessions or scalar drift fall back to exact
  short-circuiting scalar RLS.
- In `OpenEtrm.Api`, summary discovery (`GET /workspace/navigation`,
  `GET /workspace/catalog?frameDetail=summary`, `POST /market/context`,
  `POST /market/current`, `POST /profile`) constructs header-only `InputFrame`s
  marked `RequiresPartsHydration = true` while preserving identical historical
  session alias IDs. Any consumer that requires pins or source matrices hydrates
  the single selected close on demand (and `PreviewData.Snapshot`,
  `InputFrame.SelectRevision`, `InputFrame.SelectSwapMarketRevision` and
  `MarketInputSelection.RootSource` fail closed on unhydrated frames). Full
  `/workspace`, `/workspace/catalog` and calendar reads continue to materialize
  close parts as before.

## Curves-load batching, certification and operation finalization (D577)

Migration `0541_curves_load_performance.sql` (`-- module: core`, implemented
and locally verified on branch `perf/curves-load-optimization`; merge and
deployment qualification remain separate) extends the bounded read paths above
without altering any RLS policy, D375 knowledge cutoff, D238 idempotency rule
or D426 limited-calendar denial boundary:

- **Set-based publication certification.**
  `security.certify_market_publications(uuid)` groups distinct pending
  `publication_xid`s once, validates `checked_commit_time` monotonicity in
  earliest `event_order` sequence (handling both non-interleaved and interleaved
  transactions), and writes `market_data.market_knowledge_receipts` in one
  primary-key-ordered bulk `INSERT`.
- **Pure-read finalization.**
  `security.finish_operation_read()` (`SET jit=off`) checks transaction-scoped
  `pg_locks` for `pg_backend_pid()` and the `security.request_contexts`
  `pg_constraint` allowlist. When no advisory lock and no non-`request_contexts`
  deferrable-constraint relation lock stronger than `AccessShareLock` (or
  `RowShareLock` on a table with no `condeferrable` constraints) is held, it
  enforces `cross_net_commit_authority` and `swing_replay_authority`, clears
  `operation_read_sources` if present, and sets `read_sources_released` without
  invoking `SET CONSTRAINTS ALL IMMEDIATE`. Write transactions and any drifted
  `check_operation_seals()` digest fall back to the full seal path (clearing
  read sources after `check_operation_seals()`).
- **Deduplicated current-mode catalogue batches.**
  Owner-only `security.read_current_catalogues_batch(uuid, date[])` and
  `security.read_request_catalogues(uuid, date[])` deduplicate
  `require_catalogue_sources` and `catalogue_json` across dates resolving to
  the same winning publication in current mode, falling back to scalar
  `security.read_request_catalogue` on exact SHA-256 helper drift.
- **Bounded close summary readers.**
  `security.read_market_close_replaced_counts(uuid, text)` and
  `security.read_market_close_header_checks(uuid, uuid[])` reuse 0482's
  `market_close_batch_visible`, `market_close_batch_authority` and
  `exact_market_closes_policy()`, preserving exact RLS behavior (including
  unlisted close sessions) and exact SHA-256 scalar-drift fallback.
- **Additional exact-reader consumers.**
  `PreviewDatabase.ReadFrameObservations(FactHistory)` routes through
  `security.read_observation_pins` and `security.read_observation_facts` under
  an explicit initial `authority_until` deadline guard, and
  `MarketBundle.RequireObservationPins` routes through
  `security.read_observation_pins`, removing the remaining curves-load full
  `market_data.observations` enumerations.

See [D577](decisions.md#d577--curves-load-sql-and-api-latency-optimizations-branch-perfcurves-load-optimization)
and [verification](verification.md#curves-load-performance-optimizations-d577-perfcurves-load-optimization-branch).
