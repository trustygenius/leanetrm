# Security policy

## Reporting a vulnerability

Please do not report security vulnerabilities in public issues, pull requests or
discussions.

Report them privately through GitHub:
[Report a vulnerability](https://github.com/zerodrift/leanetrm/security/advisories/new).
If you cannot use GitHub, email
[joe@trustygenius.com](mailto:joe@trustygenius.com) with "LeanETRM security" in
the subject.

Include what you can of the following:

- the affected component, version or commit;
- steps to reproduce, or a proof of concept that uses synthetic data only;
- the impact you expect, such as data disclosure, privilege escalation or
  incorrect financial results.

Never include real trading, customer or credential data in a report.

## What to expect

These are best-effort targets, not guarantees.

- We aim to acknowledge a report within 3 business days.
- We aim to give an initial assessment within 10 business days, including whether we
  accept the report and how severe we judge it.
- We work with you on a fix and a disclosure date. We aim to release a fix within
  90 days of the report, sooner for severe issues.
- We credit reporters in the advisory unless they ask us not to.

## Supported versions

LeanETRM has not yet published versioned releases. Fixes are made on the
`master` branch and in the current [verified hosted release](docs/hosted-pilot.md#verified-release-baseline).
Once versioned releases begin, this section will list which receive security
fixes.

## Scope

This policy covers the code in this repository. Installations that other people
operate are their responsibility, though we want to hear about any issue in
LeanETRM that affects them. The project's
[identity and authorization design](docs/security.md) describes the security
boundaries the code is meant to enforce.
