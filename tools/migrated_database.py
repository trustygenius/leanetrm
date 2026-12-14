"""One migrated database per verification run, copied by each check that needs it.

Released migrations are frozen, so every check that migrates an empty cluster
from scratch reaches the same database. When `OPENETRM_CHECK_DATABASE_CACHE`
names a directory, `prepare_migrated_database.py` migrates once into it and
stores the stopped data folder. `check_reference_editing.main` then copies that
folder instead of migrating. A copy of a stopped folder keeps everything the
migrations made, cluster roles included.

A migration step check (`before_migration`) inspects a migration as it applies,
so it cannot run on a finished database. The stored folder lists the steps that
ran while it was built; a check whose step is listed copies the folder, and any
other check that has a step migrates from scratch as before.
"""

import fcntl
import hashlib
import json
import os
import shutil
import subprocess
import sys
from collections.abc import Generator
from contextlib import contextmanager
from pathlib import Path
from types import FunctionType

CACHE = "OPENETRM_CHECK_DATABASE_CACHE"
STEPS = "steps.json"


def step_name(step: FunctionType) -> str:
    """Name a migration step check by its module and function; a script run directly is named by its file."""
    module = step.__module__
    if module == "__main__":
        module = Path(sys.argv[0]).stem
    return f"{module}.{step.__qualname__}"


def inputs_digest(root: Path, binaries: Path) -> str:
    """Identify what the migrated database is made from: the server, the schema and the code that migrates it."""
    digest = hashlib.sha256()
    version = subprocess.run(
        [str(binaries / "postgres"), "--version"],
        capture_output=True,
        text=True,
        check=True,
    ).stdout
    digest.update(version.encode())
    sources = [
        root / "db/bootstrap.sql",
        root / "tools/check_reference_editing.py",
        *sorted((root / "db/migrations").glob("*.sql")),
    ]
    for source in sources:
        digest.update(source.relative_to(root).as_posix().encode() + b"\0")
        digest.update(hashlib.sha256(source.read_bytes()).digest())
    return digest.hexdigest()


class MigratedDatabase:
    """The stored data folder of one database migrated from scratch, in a run's cache directory."""

    def __init__(self, cache: Path, root: Path, binaries: Path) -> None:
        """Locate the database built from this checkout and server within `cache`."""
        self.cache = cache
        self.folder = cache / inputs_digest(root, binaries)

    @classmethod
    def for_run(cls, root: Path, binaries: Path) -> "MigratedDatabase | None":
        """The run's migrated database when the runner names a cache directory, otherwise None."""
        cache = os.environ.get(CACHE)
        return None if not cache else cls(Path(cache), root, binaries)

    def steps(self) -> list[str] | None:
        """The migration step checks that ran while the database was built, or None when it is not built."""
        stored = self.folder / STEPS
        return json.loads(stored.read_text()) if stored.is_file() else None

    def covers(self, step: object) -> bool:
        """Whether a check with migration step check `step` (or None) can copy this database."""
        steps = self.steps()
        if steps is None:
            return False
        # Only a named function can be matched to a step that ran while the database was built.
        return step is None or (
            isinstance(step, FunctionType) and step_name(step) in steps
        )

    def copy_to(self, data: Path) -> None:
        """Copy the stopped data folder to `data`, which must not exist."""
        shutil.copytree(self.folder / "data", data, symlinks=True)

    @contextmanager
    def locked(self) -> Generator[None]:
        """Hold the cache directory exclusively, so concurrent lanes build the database once."""
        self.cache.mkdir(parents=True, exist_ok=True)
        with (self.cache / ".lock").open("w") as handle:
            fcntl.flock(handle, fcntl.LOCK_EX)
            yield

    def store(self, data: Path, steps: list[str]) -> None:
        """Store a stopped data folder migrated with `steps`; call while locked."""
        staging = self.cache / f".building-{os.getpid()}"
        shutil.copytree(data, staging / "data", symlinks=True)
        (staging / STEPS).write_text(json.dumps(steps))
        staging.rename(self.folder)
