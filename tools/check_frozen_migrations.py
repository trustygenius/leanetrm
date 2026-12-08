"""Verify that no database migration included in a released version has changed."""

import argparse
import hashlib
import re
import subprocess
import sys
from dataclasses import dataclass
from pathlib import Path

MIGRATIONS_DIR = "db/migrations"
MIGRATION_NAME = re.compile(r"[0-9]{4}_[a-z0-9_]+\.sql\Z")
SEMVER_RELEASE_TAG = re.compile(
    r"v(?P<major>0|[1-9][0-9]*)\.(?P<minor>0|[1-9][0-9]*)\.(?P<patch>0|[1-9][0-9]*)\Z"
)
REGULAR_FILE_MODE = "100644"


@dataclass(frozen=True)
class TreeEntry:
    """One migration file recorded in a Git tree or working tree."""

    mode: str
    blob_id: str | None
    sha256: str | None


@dataclass(frozen=True)
class CheckResult:
    """Outcome of checking frozen released migrations."""

    release_tag: str | None
    checked_released_count: int
    total_migrations: int
    errors: tuple[str, ...]

    @property
    def ok(self) -> bool:
        """Whether every migration check passed."""
        return not self.errors


def _git_bytes(root: Path, *args: str) -> bytes:
    return subprocess.check_output(["git", *args], cwd=root, stderr=subprocess.PIPE)


def _git_text(root: Path, *args: str) -> str:
    return _git_bytes(root, *args).decode("utf-8")


def parse_semver_tag(tag: str) -> tuple[int, int, int] | None:
    """Return the `(major, minor, patch)` tuple for a final `vX.Y.Z` tag, else None."""
    match = SEMVER_RELEASE_TAG.fullmatch(tag)
    if match is None:
        return None
    return (
        int(match.group("major")),
        int(match.group("minor")),
        int(match.group("patch")),
    )


def list_release_tags(root: Path) -> list[str]:
    """Return all final `vX.Y.Z` release tags sorted ascending by SemVer."""
    raw = _git_text(root, "tag", "--list")
    parsed: list[tuple[tuple[int, int, int], str]] = []
    for line in raw.splitlines():
        tag = line.strip()
        version = parse_semver_tag(tag)
        if version is not None:
            parsed.append((version, tag))
    parsed.sort(key=lambda item: item[0])
    return [tag for _, tag in parsed]


def latest_release_tag(root: Path) -> str | None:
    """Return the highest `vX.Y.Z` release tag in the repository, or None."""
    tags = list_release_tags(root)
    return tags[-1] if tags else None


def _resolve_tree_oid(root: Path, ref: str) -> str:
    return _git_text(
        root, "rev-parse", "--verify", "--end-of-options", f"{ref}^{{tree}}"
    ).strip()


def _is_shallow_repo(root: Path) -> bool:
    return _git_text(root, "rev-parse", "--is-shallow-repository").strip() == "true"


def _tree_migrations(root: Path, ref: str) -> tuple[dict[str, TreeEntry], list[str]]:
    tree_oid = _resolve_tree_oid(root, ref)
    dir_raw = _git_bytes(root, "ls-tree", "-z", tree_oid, "--", MIGRATIONS_DIR)
    dir_records = [record for record in dir_raw.split(b"\0") if record]
    if len(dir_records) != 1:
        return {}, [f"{MIGRATIONS_DIR}: directory is missing at {ref!r}."]
    header, _, path_bytes = dir_records[0].partition(b"\t")
    dir_mode, dir_type, _dir_oid = header.decode("ascii").split(" ")
    dir_path = path_bytes.decode("utf-8", errors="replace")
    if dir_path != MIGRATIONS_DIR or dir_mode != "040000" or dir_type != "tree":
        return {}, [
            (
                f"{MIGRATIONS_DIR}: must be a directory (mode 040000 tree), "
                f"found {dir_mode} {dir_type} at {ref!r}."
            )
        ]

    raw = _git_bytes(root, "ls-tree", "-r", "-z", tree_oid, "--", MIGRATIONS_DIR)
    entries: dict[str, TreeEntry] = {}
    errors: list[str] = []
    for record in raw.split(b"\0"):
        if not record:
            continue
        header, _, path_bytes = record.partition(b"\t")
        mode, _obj_type, blob_id = header.decode("ascii").split(" ")
        try:
            path = path_bytes.decode("utf-8")
        except UnicodeDecodeError:
            errors.append(
                f"{MIGRATIONS_DIR}: non-UTF-8 path found in tree at {ref!r}: {path_bytes!r}."
            )
            continue
        if not path.startswith(MIGRATIONS_DIR + "/"):
            errors.append(
                f"{MIGRATIONS_DIR}: unexpected tree entry {path!r} (mode {mode}) at {ref!r}."
            )
            continue
        relative = path.removeprefix(MIGRATIONS_DIR + "/")
        entries[relative] = TreeEntry(mode=mode, blob_id=blob_id, sha256=None)
    return entries, errors


def _blob_sha256(root: Path, blob_id: str) -> str:
    content = _git_bytes(root, "cat-file", "blob", blob_id)
    return hashlib.sha256(content).hexdigest()


def _worktree_migrations(root: Path) -> tuple[dict[str, TreeEntry], list[str]]:
    directory = root / MIGRATIONS_DIR
    if directory.is_symlink():
        return {}, [f"{MIGRATIONS_DIR}: must be a real directory, not a symlink."]
    if not directory.is_dir():
        return {}, [f"{MIGRATIONS_DIR}: directory is missing from the working tree."]
    entries: dict[str, TreeEntry] = {}
    for path in sorted(directory.rglob("*")):
        if path.is_dir() and not path.is_symlink():
            continue
        relative = path.relative_to(directory).as_posix()
        if path.is_symlink():
            entries[relative] = TreeEntry(mode="120000", blob_id=None, sha256=None)
            continue
        mode = "100755" if (path.stat().st_mode & 0o111) else REGULAR_FILE_MODE
        digest = hashlib.sha256(path.read_bytes()).hexdigest()
        entries[relative] = TreeEntry(mode=mode, blob_id=None, sha256=digest)
    return entries, []


def _validate_inventory(entries: dict[str, TreeEntry]) -> list[str]:
    errors: list[str] = []
    numbered: list[tuple[int, str]] = []
    for name, entry in sorted(entries.items()):
        if entry.mode != REGULAR_FILE_MODE:
            errors.append(
                f"{MIGRATIONS_DIR}/{name}: must be a regular non-executable file "
                f"(mode {REGULAR_FILE_MODE}), found mode {entry.mode}."
            )
        if "/" in name or MIGRATION_NAME.fullmatch(name) is None:
            errors.append(
                f"{MIGRATIONS_DIR}/{name}: invalid migration filename "
                "(expected NNNN_lowercase_name.sql)."
            )
            continue
        numbered.append((int(name[:4]), name))
    if not numbered:
        errors.append(
            f"{MIGRATIONS_DIR}: must contain at least one numbered SQL migration."
        )
        return errors
    expected_numbers = list(range(1, len(numbered) + 1))
    actual_numbers = [number for number, _ in numbered]
    if actual_numbers != expected_numbers:
        errors.append(
            f"{MIGRATIONS_DIR}: migration numbers must be contiguous from 0001 "
            f"to {len(numbered):04d}; found gaps or duplicates."
        )
    return errors


def check_repository(
    root: Path,
    *,
    release_tag: str | None = None,
    candidate_ref: str = "HEAD",
    check_worktree: bool = False,
    allow_shallow: bool = False,
) -> CheckResult:
    """Check migration hygiene and immutability against a release tag.

    Args:
        root: Path to the Git repository checkout.
        release_tag: Explicit release tag or ref to compare against. When None,
            automatically selects the latest `vX.Y.Z` tag.
        candidate_ref: Candidate commit/tree to inspect when `check_worktree` is False.
        check_worktree: Inspect the working tree on disk instead of `candidate_ref`.
        allow_shallow: Permit running without release tags in a shallow clone.

    Returns:
        A `CheckResult` detailing any frozen-migration or naming violations.
    """
    errors: list[str] = []
    if check_worktree:
        candidate, candidate_errors = _worktree_migrations(root)
    else:
        try:
            candidate, candidate_errors = _tree_migrations(root, candidate_ref)
        except subprocess.CalledProcessError as exc:
            return CheckResult(
                release_tag=release_tag,
                checked_released_count=0,
                total_migrations=0,
                errors=(
                    (
                        f"Could not read {MIGRATIONS_DIR} from candidate {candidate_ref!r}: "
                        f"{exc.stderr.decode('utf-8', errors='replace').strip()}"
                    ),
                ),
            )
    errors.extend(candidate_errors)
    if not candidate_errors:
        errors.extend(_validate_inventory(candidate))

    auto_selected = release_tag is None
    selected_tag = release_tag if release_tag is not None else latest_release_tag(root)
    if selected_tag is None:
        if not allow_shallow and _is_shallow_repo(root):
            errors.append(
                "Repository is a shallow clone and no vX.Y.Z release tag is present; "
                "fetch full history and tags (git fetch --unshallow --tags) or pass --allow-shallow."
            )
        return CheckResult(
            release_tag=None,
            checked_released_count=0,
            total_migrations=len(candidate),
            errors=tuple(errors),
        )

    tag_ref = f"refs/tags/{selected_tag}" if auto_selected else selected_tag
    try:
        released, released_errors = _tree_migrations(root, tag_ref)
    except subprocess.CalledProcessError as exc:
        errors.append(
            f"Could not read {MIGRATIONS_DIR} from tag {selected_tag!r}: "
            f"{exc.stderr.decode('utf-8', errors='replace').strip()}"
        )
        return CheckResult(
            release_tag=selected_tag,
            checked_released_count=0,
            total_migrations=len(candidate),
            errors=tuple(errors),
        )
    if released_errors:
        errors.extend(released_errors)
        return CheckResult(
            release_tag=selected_tag,
            checked_released_count=0,
            total_migrations=len(candidate),
            errors=tuple(errors),
        )

    for name, released_entry in sorted(released.items()):
        current_entry = candidate.get(name)
        if current_entry is None:
            errors.append(
                f"{MIGRATIONS_DIR}/{name}: included in release {selected_tag} "
                "and cannot be deleted or renamed."
            )
            continue
        if current_entry.mode != released_entry.mode:
            errors.append(
                f"{MIGRATIONS_DIR}/{name}: file mode changed since release "
                f"{selected_tag} ({released_entry.mode} -> {current_entry.mode})."
            )
            continue
        if check_worktree:
            assert released_entry.blob_id is not None
            released_hash = _blob_sha256(root, released_entry.blob_id)
            if current_entry.sha256 != released_hash:
                errors.append(
                    f"{MIGRATIONS_DIR}/{name}: content modified after release "
                    f"{selected_tag}; released migrations are frozen. Add a new "
                    "migration instead."
                )
        elif current_entry.blob_id != released_entry.blob_id:
            errors.append(
                f"{MIGRATIONS_DIR}/{name}: content modified after release "
                f"{selected_tag}; released migrations are frozen. Add a new "
                "migration instead."
            )

    return CheckResult(
        release_tag=selected_tag,
        checked_released_count=len(released),
        total_migrations=len(candidate),
        errors=tuple(errors),
    )


def main(argv: list[str] | None = None) -> int:
    """CLI entry point for the frozen released migrations check."""
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument(
        "--root",
        type=Path,
        default=Path(__file__).resolve().parents[1],
        help="Repository checkout root.",
    )
    parser.add_argument(
        "--tag",
        default=None,
        help="Explicit release tag to check against (defaults to latest vX.Y.Z tag).",
    )
    parser.add_argument(
        "--candidate",
        default="HEAD",
        help="Candidate Git ref to check (default: HEAD).",
    )
    parser.add_argument(
        "--worktree",
        action="store_true",
        help="Inspect the working tree on disk instead of a committed Git ref.",
    )
    parser.add_argument(
        "--allow-shallow",
        action="store_true",
        help="Allow running without vX.Y.Z tags in a shallow repository clone.",
    )
    args = parser.parse_args(argv)
    result = check_repository(
        args.root.resolve(),
        release_tag=args.tag,
        candidate_ref=args.candidate,
        check_worktree=args.worktree,
        allow_shallow=args.allow_shallow,
    )
    if not result.ok:
        for error in result.errors:
            print(f"::error title=Frozen released migrations::{error}", flush=True)
        return 1
    if result.release_tag is None:
        print(
            f"PASS frozen migrations: no vX.Y.Z release tag exists yet; "
            f"verified {result.total_migrations} contiguous migration files.",
            flush=True,
        )
    else:
        print(
            f"PASS frozen migrations: all {result.checked_released_count} migrations "
            f"from {result.release_tag} are unchanged "
            f"({result.total_migrations} total contiguous migrations).",
            flush=True,
        )
    return 0


if __name__ == "__main__":
    sys.exit(main())
