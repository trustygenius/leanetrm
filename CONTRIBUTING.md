# Contributing to LeanETRM

Contributions are welcome, including small bug fixes and documentation updates.
The Project and ordinary contributions are licensed under the
[Apache License, Version 2.0](LICENSE).

Everyone taking part follows the [Code of Conduct](CODE_OF_CONDUCT.md). Report
security vulnerabilities privately as described in [SECURITY.md](SECURITY.md),
not in public issues.

## Project stewardship

Trusty Genius LLC, the Maintainer named in the [Core Contributor Agreement](CLA.md),
stewards the Project, and Joe Isaac ([@zerodrift](https://github.com/zerodrift))
leads it. [GOVERNANCE.md](GOVERNANCE.md) describes how decisions are made, and
[MAINTAINERS.md](MAINTAINERS.md) lists individuals with commit access.

## Sign off your contributions

Every contributor must certify the [Developer Certificate of Origin, version 1.1](https://developercertificate.org/)
(DCO) by adding a `Signed-off-by` line to each contribution commit. Git can add it
using your configured name and email:

```sh
git commit -s
```

The sign-off certifies that you have the right to submit the work under its
stated open source license. Read the DCO before signing. It is a certification,
not a cryptographic commit signature. Your sign-off name and email become part
of the public commit history.

For an existing commit that you authored and are entitled to sign off:

```sh
git commit --amend --no-edit -s
```

If a pull request contains several commits, each needs the appropriate sign-offs.
Coordinate with any collaborators before rewriting a shared branch; do not add
another person's certification on their behalf.

Casual contributors do not need to sign a separate CLA. Reporting a bug, asking
a question or joining a discussion does not require a DCO sign-off.

## Documentation is part of every PR

Review documentation impact for every change. Update the relevant Markdown files
in the same PR; documentation is part of completion, not a follow-up task.

- Update [README.md](README.md) for changed capabilities or user-visible scope.
- Update the owning feature contracts and user/operations guides in `docs/`,
  including examples, navigation, supported behavior and limitations.
- Update [the plan](docs/plan.md) when work completes or remaining scope changes,
  and [decisions](docs/decisions.md) when a decision changes. Record only checks
  actually performed in the relevant verification record.
- Check related documents for stale or contradictory claims. Keep dated
  verification as historical evidence; distinguish branch implementation,
  merged capability, deployed releases and proposed work. Reconcile pending-PR
  descriptions when their work is integrated.

List the updated documents and material limitations in the PR description. If the
change has no documentation impact, explain why; an unrelated Markdown edit is
not a substitute. Reviewers verify this with the code before merge. The
[PR template](.github/pull_request_template.md) includes the required review.

The Documentation check reads the description of a PR that changes `src/`,
`db/`, `web/src/`, `deploy/` or `tools/`. Under its `Documentation` heading, list
the repository paths of the Markdown files the PR updates, such as
`docs/plan.md`; each must be changed by the PR. If none needs to change, start a
line with `Not applicable:` and the reason. State remaining limitations under
`Remaining work`, or say none. The check confirms this form only; reviewers
judge the content.

## Core contributors

The Maintainer designates core contributors in writing before granting commit
access or assigning ongoing responsibility for a module. Before beginning that
role, an individual must also sign the
[Core Contributor Agreement, version 1.2](CLA.md). It preserves contributor
copyright and grants additional rights, including commercial and proprietary
relicensing. DCO sign-offs remain required for core contributors.

Request the signing process directly from the Maintainer. Keep signed agreements
and employer permissions out of public issues, pull requests and repository files.

## Rights and third-party material

All contributors, including people submitting small fixes, must have permission
to contribute their work. If an employer or client owns relevant rights, resolve
that authorization before submitting. Do not submit confidential information or
trade secrets. A sign-off or individual agreement cannot grant rights you do not
hold.

Submit third-party material separately, identify its source, author and license,
and preserve applicable notices. The Maintainer reviews it under its existing
license; signing the core agreement does not change those terms.

## Development

LeanETRM is built to be maintained primarily by AI, with human customization and
cleanup welcome. Keep contracts explicit and pair changes with thorough behavior
tests using independently derived expectations—the specification and verification
suite are what make future refactoring and model-driven rewrites safe.

The repository keeps one current implementation, and the project is responsible
for shipping the upgrade path. A change removes what it replaces and ships the
transition an installation needs: a migration or one-time upgrade tool that
converts stored data where the old contract establishes the answer and otherwise
refuses with a way to resolve it, checked on a disposable database populated with
synthetic data. A release that does not support its transition says so
explicitly. Do not add permanent compatibility switches, duplicate workflows or
speculative support for old interfaces
([D541](docs/decisions.md#d541--one-current-implementation-explicit-upgrade-paths-and-preserved-business-meaning)).

Read the [project instructions](AGENTS.md), [architecture](docs/architecture.md)
and [delivery plan](docs/plan.md). Start new behavior and bug fixes with a
meaningful failing behavior check, and run the relevant
[verification checks](docs/verification.md).

For new or materially changed frontend business workflows, link a short
synthetic recording under the PR's Feature evidence heading, or start a line
there with `Not applicable:` and the reason; the Feature evidence check enforces
this for changes under `web/src/` and confirms a linked run with GitHub. Reuse
the acceptance flow and combine related actions in one recording. The
[feature evidence guide](docs/feature-evidence.md) describes how to add and
record a flow, artifact provenance, what the check accepts and a bounded remote
PR follow-up handoff.

For a small, concrete operating contribution, start with the
[Scheduling workflow roadmap](docs/scheduling-roadmap.md). It distinguishes
working features (including Slice 1 crude parcels) from TBD areas such as
pipeline cycle calendars/apportionment, tank blending and marine shipping.
Bring a synthetic example and scope one workflow at a time.

Maintainers can follow the [DCO and agreement setup instructions](docs/contributing-setup.md)
to configure signing checks and retain core agreement records.
