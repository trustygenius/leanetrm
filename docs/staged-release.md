# Staged release checks

D581 adds a staging forge in front of the public repository. A pull request on
the staging forge runs only the check groups its authoring model declares
necessary, plus a fixed floor. Once merged there, the change is pushed to the
public repository, whose CI keeps the complete gate
([CI impact selection](ci-impact.md)). The demonstration installation is to be
deployed from the staging stage. This is an experiment in release speed. The
declared set is a judgment, not a proof of coverage.

## Why

On the public repository a master push takes the complete gate of twenty groups.
In the successful master runs of 6–9 December 2026 the longest single group took
about 48 minutes, yet runs took from 52 minutes to just over four hours from
start to publication. Most of that was jobs waiting for a runner: in one run a
29-minute `gas` job started 178 minutes after the run began. A staged pull
request that runs a few groups avoids most of that queue.

## The declaration

The description of a staged pull request carries exactly one section:

```markdown
## Release checks

Declared by: claude-opus-5-5
Groups: frontend, trading
Reason: Adds a column to the trade blotter; no schema, pricing or settlement change.
```

- `Declared by` names the model that wrote the change and chose the groups. It
  must be one of the identifiers in `FRONTIER_MODELS` in
  [`tools/release_checks.py`](../tools/release_checks.py), which the repository
  owner maintains. The name is stated, not authenticated: the staging forge is
  private, and only its maintainers open and merge pull requests there.
- `Groups` lists check groups of [`tools/check_all.py`](../tools/check_all.py),
  each once, or is exactly `none` (the floor alone) or `all`.
- `Reason` says why those groups cover the change.

Each of the three lines appears once and nothing else appears in the section.
A missing, repeated or malformed declaration, an unlisted model or an unknown
group fails the selection with `RELEASE_CHECKS_REFUSED` and the reason. It is
never replaced by a default selection. Editing the description runs the
selection again.

## The floor

Whatever is declared, a staged pull request also:

- runs the `repository` group, which takes a few minutes and holds the
  repository-wide contract tests, these declaration tests and decision-number
  uniqueness among them;
- builds the API, worker and web outputs that a release packages;
- runs the `database` group when the change touches `db/`. Pull requests merge
  without being brought up to date with their target, so two of them can claim
  the same migration number, and only applying the migrations shows it.

A pull request that changes the selection itself (`.gitea/`,
`tools/release_checks.py`, `tools/check_all.py`, `tools/ci_impact.py` or
`tests/test_release_checks.py`) runs every group. The selection runs from the
pull request's own files, so this rule binds a change that leaves it alone or
edits it honestly; review and the protected target branch remain the control
over who merges.

Changed paths are what the pull request head changes since it left its target
branch. A checkout other than the reported head, or revisions that are missing,
refuses the selection.

## Choosing the groups

Declare the groups whose behavior the change can alter, judged from what the
code does, not from its paths alone. The public repository's conservative path
map ([CI impact selection](ci-impact.md)) is a useful upper bound: declaring
fewer groups than it selects is the point of the experiment, and the reason
should say why the dropped groups cannot be affected. Declare `all` for changes
to shared runtime, pricing, scheduling, settlement or authorization code whose
consumers are not clear.

## Workflow

[`.gitea/workflows/staged-release.yml`](../.gitea/workflows/staged-release.yml)
runs on pull requests to `master` on the staging forge:

1. `select` runs the declaration tests and emits the groups.
2. `build` builds the release outputs.
3. `verification` runs each selected group with `tools/check_all.py`, and the
   deployment configuration check with the `repository` group, as the public CI
   does.
4. `checks` passes only when all three succeed. Make it the required check.

Jobs run on the runner label `openetrm-staged`. Its job image provides the
pinned toolchain instead of downloading it: the .NET SDK of `global.json`, the
Node version of `.node-version`, PostgreSQL 19 at the version of
`tools/ci/postgresql.lock.json` under `/usr/lib/postgresql/19/bin`, Python 3.12
or later, Git, Google Chrome, `tzdata` and `libicu74`, and a non-root user,
because PostgreSQL refuses to run as root. `select` compares those versions with
the pins and refuses a differing image. Unlike the public CI, the PostgreSQL
packages are not verified against the lock's package hashes; the image is built
and trusted by the forge's operator. Jobs reach the forge and the public package
registries over the network.

The public CI does not read `.gitea/`, and the staging forge reads only
`.gitea/` when it exists. Before `.gitea/` reaches the staging `master`, the
forge reads `.github/workflows/` for pushes there; those jobs ask for
`ubuntu-24.04`, which no staging runner offers, so they never run. A newer run
for the same pull request cancels an older one. The matrix is built from the
`select` job's output, which the forge must support.

## Deploying from the staging stage

[`.gitea/workflows/staged-deploy.yml`](../.gitea/workflows/staged-deploy.yml)
runs on every push to the staging `master`, which pull requests reach only
through the required "Staged release checks". It builds the release outputs,
packages them with [`tools/package_release.py`](../tools/package_release.py)
into the same bundle the public CI publishes, and delivers the bundle over SSH:

```text
deliver <commit> <sha256> <run id>
```

The deployment host runs
[`tools/receive_staged_release.py`](../tools/receive_staged_release.py) as the
forced command of a delivery account (`restrict,command="..."` in a root-owned
`authorized_keys`), which owns only the staged inbox. The receiver keeps the
bundle under its digest when its bytes have that digest and its run is not
earlier than the delivered head's, then writes `head.json` naming the commit,
digest and run and removes earlier bundles. A re-run of an earlier workflow
therefore cannot roll the host back.

The installed updater ([`tools/deploy_release.py`](../tools/deploy_release.py))
reads the inbox when its settings state `"source": "staged"` and
`"stagedInbox"`. It opens only regular files the delivery account wrote, copies
the bundle, requires the recorded digest and run, and then applies every check
the GitHub source applies: the bundle and image contracts, the recorded
migration baseline and Compose digest, candidate preflight, a newer delivery
superseding the candidate before the switch, and readiness after it. It never
applies migrations. `"source": "github"` keeps the attested public path.
Settings without `source` are refused (see
[hosted pilot operations](hosted-pilot.md#automated-release-distribution)).
Put the inbox outside `/home`; the updater's service unit protects home
directories.

Trust: whoever holds the delivery key, or can push to the staging `master`, can
deploy any code that passes those checks. The staged forge is private, and its
check and deployment jobs use the runner host's Docker socket, so its
maintainers and the authors of pull requests it runs are trusted with the
runner host and the installation. The GitHub source keeps its build-provenance attestation; the
staged source has none.

The `build`, `verification` and deployment jobs run on the same runner label in
the image built from [`.gitea/staged.Dockerfile`](../.gitea/staged.Dockerfile):
the label's image plus what the public CI runner image also provides, namely
the current stable Chrome, the `en_US.UTF-8` locale and the Docker CLI with its
Buildx and Compose plugins, and an OpenSSH client for delivery. The deployment
configuration check renders Compose; the PostgreSQL upgrade check (`recovery`)
builds and runs containers with the host's Docker daemon; and an older Chrome
opens a built-in extension page that the hosted browser fence refuses. The
runner allows the Docker socket as a job volume and gives job containers
`--cap-add=SYS_ADMIN --shm-size=2g` for Chrome's sandbox, as the development
container does, and the socket's group. Rebuild the image when Chrome or the
toolchain pins change. The workflow reads the repository variables
`STAGED_RELEASE_REPOSITORY` and `STAGED_DELIVERY_TARGET` and the secrets
`STAGED_DELIVERY_KEY` and `STAGED_DELIVERY_KNOWN_HOSTS`; none has a default.

## Status and remaining work

Implemented on this pull request: the declaration contract and its selection
tool, the staging check and deployment workflows, the delivery receiver and the
updater's staged source, with tests. The staging forge repository, its runner,
the delivery account and the updater change are installed for the
demonstration installation; see the pull request for what has run there.
Remaining:

- Gitea runs the `verification` matrix inside one job rather than one job per
  group, so groups share that job's runner slot and report as one result.
- Pushing merged staging changes to the public repository is a manual step.
- The experiment is judged by comparing each staged selection with the public
  complete gate of the same change. No result has been recorded yet.
