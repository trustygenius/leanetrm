# Releasing LeanETRM

LeanETRM publishes monthly versioned releases from `master` using Semantic
Versioning (`MAJOR.MINOR.PATCH`), starting at `0.1.0`.

Versioned releases are separate from continuous hosted deployment. Every
verified push to `master` continues to publish its immutable `deploy-<commit>`
tag and attested bundle unchanged ([hosted pilot operations](docs/hosted-pilot.md#automated-release-distribution)).
Installed `deploy_release.py` operators read only `releases/tags/deploy-<commit>`,
so `vX.Y.Z` tags and GitHub Releases never alter how `master` deploys.

## Conventions

- **Release tag:** annotated Git tag `vX.Y.Z` on a commit on `master` (for example, `v0.1.0`).
- **Release candidate tag:** annotated Git tag `vX.Y.Z-rc.N` on `master` (for example, `v0.1.0-rc.1`).
- **Release notes:** `docs/releases/X.Y.Z.md`, written for practitioners first (traders, schedulers, risk, settlements), with developer changes in a separate section at the bottom.
- **Frozen migrations:** once a file in `db/migrations/` is part of a final `vX.Y.Z` tag, it is permanently frozen. Any PR that edits, renames, or deletes a released migration fails the fast `Frozen released migrations` pull-request check (`tools/check_frozen_migrations.py`). Release candidate tags (`-rc.N`) do not freeze migrations.
- **Intended calculation changes:** a PR that intentionally changes a valuation, position, curve, P&L, or risk number adds a validated entry naming its decision (`D<number>`) to `docs/releases/intended-changes.json`.

## Unattended release procedure

An operator or autonomous agent cuts a release by executing the steps below in
order. Stop immediately if any check fails; never edit a released migration,
never force-push a tag, and never tune tolerances or add undocumented entries to
`docs/releases/intended-changes.json` to silence unexplained differences.

### 1. Select and verify the candidate commit on `master`

```sh
VERSION=0.1.0
TAG="v${VERSION}"
RC_TAG="${TAG}-rc.1"

git fetch origin master --tags
git checkout --detach origin/master
TARGET_SHA="$(git rev-parse HEAD)"
```

Verify all preconditions:

1. `TARGET_SHA` is on `origin/master` and its `CI` workflow run (`Stock database and browser checks`) succeeded:
   ```sh
   gh run list --workflow ci.yml --branch master --commit "$TARGET_SHA" --limit 5 \
     --json databaseId,status,conclusion,headSha
   ```
   Require `status == "completed"` and `conclusion == "success"`.
2. Migration immutability and numbering pass:
   ```sh
   python3 tools/check_frozen_migrations.py --candidate "$TARGET_SHA"
   ```
3. `docs/releases/intended-changes.json` parses and validates cleanly:
   ```sh
   python3 -m unittest tests/test_frozen_migrations.py tests/test_upgrade_reconcile.py
   ```

### 2. Tag the release candidate and run the upgrade reconciliation gate

Create and push the annotated release candidate tag:

```sh
git tag -a "$RC_TAG" "$TARGET_SHA" -m "LeanETRM ${VERSION} release candidate 1"
git push origin "$RC_TAG"
```

Pushing `v*-rc.*` triggers `.github/workflows/upgrade-reconciliation.yml`, which:
1. Seeds a disposable PostgreSQL 19 cluster at the previous `vX.Y.Z` release (or the pre-`0.1.0` `deploy-*` fallback before `v0.1.0` exists) with the standard synthetic dataset plus `regional_currency_examples_v1`.
2. Records curves, positions, valuations, P&L, and exact-rational risk at a fixed close.
3. Upgrades that database in place by applying only the new migrations (never re-seeding).
4. Records the same outputs on the candidate and sorts every difference into **Intended**, **Rounding**, and **Unexplained**.

Monitor the run until completion:

```sh
gh run list --workflow upgrade-reconciliation.yml --branch "$RC_TAG" --limit 5 \
  --json databaseId,status,conclusion,url
```

- **Stop if `unexplained > 0` or the job fails.** Investigate every unexplained difference, land any required fixes or decision-backed `docs/releases/intended-changes.json` declarations via normal pull requests on `master`, and cut `${TAG}-rc.2` on the updated `master` commit.
- Download the `upgrade-reconciliation-*` artifact (`upgrade-report.md` and `upgrade-report.json`) to copy the verified upgrade test summary into the release notes.

### 3. Prepare and merge release notes

Ensure `docs/releases/${VERSION}.md` is merged on `master` (via a DCO-signed pull request if not already present on `TARGET_SHA`), and update any `"release": "unreleased"` entries in `docs/releases/intended-changes.json` that belong to `${VERSION}` to `"release": "${VERSION}"` so they apply only to upgrades into `${VERSION}` and never mask regressions in later releases. Include in `docs/releases/${VERSION}.md`:

1. **What changed for users** — grouped by practitioner role: Traders, Schedulers, Risk and Quants, Settlements and Operations.
2. **Fixes** — user-visible bugs resolved since the prior release.
3. **Upgrade actions required** — explicit operator and user steps (backup requirement, schema window, configuration or gateway updates, open-tab reloads, job draining), reconciled with `docs/hosted-pilot.md`.
4. **Upgrade test summary** — exact previous ref, candidate commit, migrations applied in place, tested book size (trades, positions, curves), numbers compared, and the three-list counts (`intended`, `rounding`, `unexplained`).
5. **Developer changes** — separate section at the bottom summarizing schema migrations, internal refactors, CI/tooling updates, and merged PRs.

If merging the release notes advances `origin/master`, update `TARGET_SHA` to the new `origin/master` commit, verify its `CI` run succeeded, and run one final `workflow_dispatch` (or `-rc.N` tag) of `upgrade-reconciliation.yml` on `TARGET_SHA`.

### 4. Cut the final tag and publish the GitHub Release

```sh
git tag -a "$TAG" "$TARGET_SHA" -m "LeanETRM ${VERSION}"
git push origin "$TAG"

gh release create "$TAG" \
  --target "$TARGET_SHA" \
  --title "LeanETRM ${VERSION}" \
  --notes-file "docs/releases/${VERSION}.md" \
  --latest
```

Note: because continuous `deploy-<commit>` publication stays unchanged, later pushes to `master` may move GitHub's UI "Latest" badge to a `deploy-<commit>` release. Installed `deploy_release.py` operators read only `releases/tags/deploy-<commit>`, and `tools/check_frozen_migrations.py` / `tools/check_upgrade_reconciliation.py` select releases strictly from `vX.Y.Z` Git tags, never from GitHub's "Latest" flag.

### 5. Post-release verification

1. Confirm the release is published and matches `TARGET_SHA`:
   ```sh
   gh release view "$TAG" --json tagName,targetCommitish,isDraft,isPrerelease,url
   ```
2. Confirm the frozen-migration check now enforces every migration in `$TAG`:
   ```sh
   git fetch origin --tags
   python3 tools/check_frozen_migrations.py --candidate "$TARGET_SHA"
   ```
   Output must report `all <N> migrations from vX.Y.Z are unchanged`.
3. **First release (`0.1.0`) only:** after `v0.1.0` is actually tagged and published, open a follow-up PR adding a short **Releases and upgrades** section to `README.md` pointing to `RELEASING.md`, `docs/releases/`, and `docs/hosted-pilot.md`.
