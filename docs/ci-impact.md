# CI impact selection

D405 keeps the complete local gate and selects conservative groups for pull
requests. `tools/ci_impact.py` emits the selected matrix and full-gate indicator.
Every manual dispatch remains full. So does every queued merge and master push,
except where an earlier run already verified the same runtime inputs: see
[queued merges](#queued-merges), [merge queue pushes](#merge-queue-pushes) and
[verified documentation pushes](#verified-documentation-pushes). Repository
checks always run, except on a push of the exact commit the merge queue passed.
Application publication requires the selection's own admission and the existing
publication enablement/environment controls.

| PR changed paths | Selected checks in addition to repository |
| --- | --- |
| Named root Markdown documents, Markdown under `docs/`, separate `site/`, root Python tests | None |
| `specs/settlement/` | PPA, whose settlement previews import the reference model as their oracle |
| `web/tests/` | Frontend |
| Rates/Shared managed test projects | Managed |
| Explicitly mapped browser scenarios | Every declared consumer, including frontend startup consumers |
| `web/src/` | Frontend, database and all sixteen integration groups |
| Managed runtime, API/MarketData check projects, shared fixtures, SQL, dependencies, build/tooling, workflow, deployment, unknown paths/helpers | Every group |

The browser map is deliberately bounded. Update `BROWSER_GROUPS` when a scenario
gains another consumer; new scenarios and shared helpers already require the full
gate. Managed runtime feature dependencies and runtime coverage-based test
selection are not implemented. Runtime TypeScript remains presentation only.

The impact job uses full local Git history. A PR comparison runs from the first
parent of the checked-out merge result to that result, which is exactly what the
pull request changes in the tested merge (D405 as amended on 2026-12-02). The
event's reported base is not used as the comparison point: it stays at the
common ancestor once the target moves on. Target changes since that ancestor are
not selected again. They are subject to their own pull request's selection and
to the gate of their master push, which is the full gate for anything but a
[verified documentation push](#verified-documentation-pushes) or a
[push the merge queue passed](#merge-queue-pushes); a failed or
cancelled master gate is not detected again by later pull requests. Every selected check still runs against
the merge result.

The checkout must be a two-parent merge whose second parent is the reported head
and whose first parent contains the reported base, and the pull request must
target the default branch. A change of target runs no CI, so a pull request to
any other branch selects everything. A selection is exact for the merge result
it tested; whether that result is the one merged depends on the repository's
up-to-date merge requirement. Either way the master push runs the full gate
unless every change since the last verified push is documentation or the merge
queue already passed the exact pushed commit. Missing revisions, empty diffs and
unexpected events select everything. NUL-delimited paths preserve
unusual filenames; disabled rename detection includes old and new paths. Selection
failure cannot pass the stable required aggregate check.

## Queued merges

A queued merge runs every group unless one of two rules applies (D405 as amended
on 2026-12-28). Both start from every change since the last verified master
push, found as for a [documentation push](#verified-documentation-pushes). A
change queued below this one is not verified yet, so it is among those changes.

1. **Documentation only.** When all of those changes are release-neutral, only
   the repository group runs.
2. **Already passed.** Otherwise a group is not repeated when the pull request's
   own run passed it on a test merge that differs from the queued merge in
   release-neutral paths only. The repository group and every group that run did
   not pass still run. A `web/src/` change, for example, still runs the managed
   checks, which its pull request does not select.

The second rule uses the results GitHub recorded, not what the run reported
about itself. A pull request run is listed under the pull request's head, not
under the test merge it checked out, so the workflow names its selection job
after that merge. The run's title is never read: a run of an older workflow,
such as one against a stale branch, shows the pull request's own title there,
and its author could write anything in it. The selection lists the successful
runs of exactly the head that the queued merge brings in, counts a group only
when each of its jobs succeeded in the latest attempt, fetches the test merge by
its identity and compares it with the queued merge in local Git.

A pull request from a fork is never reused and keeps the full gate in the queue.
Its author controls the workflow of its earlier runs, and with it the package
caches that a later run of the same pull request restores.

The second rule does not apply when a change since the last verified push
touches `.github/`, `tools/ci_impact.py` or `tools/check_all.py`: a change to
the gate cannot vouch for itself. No verified push, no token, a refused,
cut-short or unreadable answer, an incomplete job listing, a run whose jobs do
not name exactly one merge, a test merge that cannot be fetched, another branch
or another checkout runs every group, and none of them fails the job. A fetch
unanswered for 20 seconds ends the comparison.

A group that is not repeated ran in the pull request's environment, at the time
of that run. A later change of the runner image, or a check that depends on the
date, is not seen again before the merge.

Neither rule has run in the merge queue yet. The change that adds them edits the
gate, so it runs every group itself.

## Merge queue pushes

A successful merge-group run of this workflow identifies the commit it verified.
When a subsequent master push names that exact commit, the impact job selects no
verification matrix groups and admits publication without a second master gate.
The listing is limited to successful `merge_group` runs of `ci.yml`; push
events, failures, other repositories and other workflows do not qualify. Missing,
unreadable or ambiguous listings remain conservative and run the full gate. The
merge-group run completed what its [own selection](#queued-merges) required, so
the full gate passed on the pushed commit's runtime inputs even where that run
did not repeat every group.

## Verified documentation pushes

A master push runs only the repository group when every change since the last
verified master push is release-neutral (D405 as amended on 2026-12-03): named
root Markdown documents, Markdown under `docs/`, `site/` and root Python tests.
Those paths are stated in `release_neutral`, apart from the pull-request
consumer map, so mapping another path to the repository checks does not exempt
it from the gate. No release input is under them, and the tracked tree has no
symlink or submodule that could put one there; a test keeps it so. The runtime
inputs are then those of the verified push, whose gate stands for them, so the
head is still published and the pull operator still finds a release for the
exact current head.

The last verified push is the first commit, among the thirty most recent
successful pushes of this workflow to the default branch as the API lists them,
that is in the pushed history and is not the head. An older commit listed first
only widens the comparison. The impact job has `actions: read` on every event,
but the workflow token reaches the selection step only on a master push and a
queued merge, never on a pull request. The
request follows no redirect, and each candidate is checked against local Git
history. Such a run completed the full gate or this same documentation
selection, or pushed a commit the merge queue passed, so the full gate passed on
every published head's runtime inputs.

The comparison is from that commit to the pushed head, not from the push's
`before`. A runtime push whose run was cancelled or failed therefore stays in the
comparison of every later push until a run succeeds. A runtime change that is
removed again before then leaves documentation, because the tree again equals
the verified one. Any other path, a submodule pointer, an empty comparison, no
token, a refused, cut-short or unreadable answer, no verified ancestor among the
listed pushes, another branch or another checkout selects everything, and none
of them fails the job.

The narrowed selection has not yet run on hosted runners. Its first use is the
first documentation-only merge after this change reaches `master`.

Four shared groups own repository, frontend, managed and database behavior checks.
Each integration group builds its own locked frontend assets, API checks,
MarketData checks and worker. No mutable application, database, market scenario
or previous result is shared as test evidence. Lightweight groups skip PostgreSQL
installation; other jobs preserve pinned verified package acquisition and caches.
The complete local gate retains every command in the same order.

D571 (merged on `master`) runs the checks of the database and integration jobs in up
to two concurrent lanes with `tools/check_all.py --jobs 2`. Each lane prepares
its own copy of the checkout with the same locked restores, installs and builds,
and each check still runs exactly once. `--jobs` above `1` is refused for
`--group all` (so the complete local gate keeps its single-checkout build order)
and `--group repository` (whose checks inspect `.git` metadata omitted from
lane copies). The `repository`, `frontend` and `managed` CI jobs keep one
checkout. D597 adds two concurrent frontend test workers and reuses managed
check binaries. Compatible database checks in the same job copy a
[stopped cluster](../tools/README.md#migrated-database-copies) before seeding.
The release build overlaps the web and .NET work and requires both to succeed.
The selector continues to report 20 logical groups for a full run. When
`lifecycle` is selected, the workflow receives two independently scheduled
jobs, `lifecycle-actions` and `lifecycle-delivery`, in its place. Both use
two lanes. This gives a full matrix 21 verification jobs and keeps each job
within the per-runner concurrency limit. Both must pass the aggregate gate.

Three lanes passed one hosted full run and timed out four checks in
another; with two lanes one hosted full run passed all 20 groups in 48 minutes
and a second passed 19 of 20 before `database` hit a 300 s risk-fit timeout
(since shortened on `master`). See [the verification record](verification.md#hosted-runs)
and [the tools guide](../tools/README.md#concurrent-lanes).

Gas qualification runs in three independently prepared jobs. `gas-native` owns
native, populated-upgrade and retained-worker helpers. `gas-browser` owns the
application-browser helpers, including provider-only custody, plus the complete
cash-out and swing previews with their native assertions and retained-worker
checks. `gas` owns the remaining gas preview workflows. The swing command moves
as a whole; its arguments, assertions and deadlines are unchanged. This separates
the queue that reached the 90-minute job limit without extending that limit.
The dynamic matrix and full-gate indicator still include all twenty groups;
every behavior command runs exactly once across a complete matrix, and the
complete local command order is unchanged.

Local qualification covers disposable Git histories, union/unknown path selection,
merge-result and stale-checkout handling, verified documentation pushes against a
local stand-in for the runs listing (cut-short, malformed and redirected answers
included), queued merges against the same stand-in with real test merges, CLI outputs, partition command coverage,
shared checks executing once, fresh-build prerequisites and aggregate failure states.
Workflow lint and deployment rendering are separate checks. Hosted qualification
must complete on the published commit before claiming the changed matrix passed.
