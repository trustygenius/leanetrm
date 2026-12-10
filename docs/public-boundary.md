# Public boundary

This repository is the public, Apache-2.0 core of LeanETRM (D583). Commercial
add-ons and the files of a private staging forge are maintained in separate
private repositories. Everything pushed to this repository is public as soon as
it arrives, including branches that are later deleted and pull requests that are
closed without merging: GitHub keeps the commits of every pull request, and only
GitHub Support can remove them. The boundary therefore has to hold before a
push, not only before a merge.

## What stays out

- Commercial add-ons: paid performance packs and native compute kernels,
  premium assistant features, paid seed and data packs. New work in these
  categories needs the owner's explicit approval, change by change, before it is
  written here.
- Files used only by a private staging forge (`.gitea/`, `.forgejo/`).
- Any file carrying the commercial marker: `SPDX-License-Identifier:
  LicenseRef-LeanETRM-Commercial` or `LEANETRM-PRIVATE-DO-NOT-PUBLISH`.
- Private identifiers the owner lists outside this repository (below).

What is already in the core stays in the core; see `GOVERNANCE.md`.

## The layers

| Layer | Where | Stops |
| --- | --- | --- |
| Agent instructions | `AGENTS.md`, `CLAUDE.md`, `.github/copilot-instructions.md` | An agent starting the work here |
| `tools/git-hooks/pre-push` | Each clone, after `git config core.hooksPath tools/git-hooks` | A push to any GitHub remote, before anything is published |
| `tools/check_public_boundary.py --outgoing` | Run by hand or by an agent before a push | The same, without the hook |
| Public boundary workflow | `.github/workflows/public-boundary.yml` | Reports within minutes of any push or pull request; as a required check it blocks the merge queue |
| Markers and push locks in the private repositories | Those repositories | Private files being recognised wherever they are copied |

GitHub's server-side push rules and custom push-protection patterns are not
available for a public repository on a free plan, so nothing on GitHub's side can
refuse a push before it lands. The hook is the only layer that acts before
publication; the workflow is detection plus a merge gate.

## How the check works

`tools/check_public_boundary.py` scans each commit that a push, pull request or
queued merge would publish, not just the final tree, because a file added and
later removed is still published. For a merge commit it reads the combined diff,
so only lines that none of the parents had are judged. A commit fails when it

1. adds or changes a path under `.gitea/`, `.forgejo/` or a top-level `pro/`,
   `premium/` or `commercial/` tree;
2. adds a line carrying the commercial marker (outside the few files that
   document the rule);
3. matches one of the owner's private patterns, in a path, an added line or the
   commit message.

Private patterns are regular expressions, one per line, `#` for comments. They
are read from the `PUBLIC_BOUNDARY_DENY` environment variable (in CI, the
repository secret of the same name) and from
`~/.config/leanetrm/public-boundary-deny.txt` on a workstation (or the file named
by `PUBLIC_BOUNDARY_DENY_FILE`). They are never stored in this repository, and a
match is reported by pattern number only, because Actions logs of a public
repository are public.

The hook checks only pushes to GitHub remotes. Commits that are present only on
a private forge's remote-tracking branches still count as unpublished, so pushing
a private forge's branch to GitHub is refused when it carries private material.

## When it fails

If the hook fails, nothing was published: remove the material from the
unpublished commits and push again. If the workflow fails on a push or pull
request, the commits are already public. Delete the branch or force-push a
cleaned one at once, close the pull request, and tell the owner, who decides
whether GitHub Support should purge the pull request's commits.

## Owner setup

1. Add the repository secret `PUBLIC_BOUNDARY_DENY` with the private patterns.
2. After this workflow has run once, add **Public boundary** to the required
   status checks of the master ruleset.
3. On each workstation, run `git config core.hooksPath tools/git-hooks` in every
   clone and keep the same pattern list in
   `~/.config/leanetrm/public-boundary-deny.txt`.
