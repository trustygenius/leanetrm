#!/usr/bin/env python3
"""Receive a staged release bundle on the deployment host (D581).

This is the forced command of the staging delivery account, which owns only the
inbox. The sender runs `deliver <commit> <sha256> <run id>` with the bundle on
standard input. The bundle is kept, under its digest, only when its bytes have
that digest and its run is not earlier than the delivered head's, so a re-run
of an earlier workflow cannot roll the host back. The delivery record
`head.json` then names it and earlier bundles are removed. The installed updater
admits the delivered head under its own release checks
(docs/staged-release.md#deploying-from-the-staging-stage).
"""

import argparse
import fcntl
import hashlib
import json
import os
import re
import sys
import time
from pathlib import Path
from typing import BinaryIO

# The updater's own download bound (deploy_release.MAXIMUM_BUNDLE_BYTES). This
# file is installed apart from the root-private updater, so it states the bound.
MAXIMUM_BUNDLE_BYTES = 768 * 1024**2
HEAD = "head.json"
COMMAND = re.compile(r"deliver ([0-9a-f]{40}) ([0-9a-f]{64}) ([1-9][0-9]{0,17})")
# A delivery still being written after this long was interrupted.
STALE_SECONDS = 3600


class DeliveryError(ValueError):
    """The delivery is refused and leaves the inbox as it was."""


def _write_new(path: Path, source: BinaryIO, maximum: int) -> str:
    digest, total = hashlib.sha256(), 0
    descriptor = os.open(
        path, os.O_WRONLY | os.O_CREAT | os.O_EXCL | os.O_NOFOLLOW, 0o600
    )
    with os.fdopen(descriptor, "wb") as output:
        while part := source.read(1024 * 1024):
            total += len(part)
            if total > maximum:
                raise DeliveryError("The bundle exceeds the delivery bound.")
            digest.update(part)
            output.write(part)
        output.flush()
        os.fsync(output.fileno())
    if total == 0:
        raise DeliveryError("The bundle is empty.")
    return digest.hexdigest()


def _head_run(inbox: Path) -> int:
    try:
        return json.loads((inbox / HEAD).read_text())["runId"]
    except FileNotFoundError:
        return 0


def receive(
    inbox: Path, command: str, source: BinaryIO, *, maximum: int = MAXIMUM_BUNDLE_BYTES
) -> str:
    """Keep the bundle on `source` as the delivered head and return its commit."""
    match = COMMAND.fullmatch(command)
    if not match:
        raise DeliveryError("Usage: deliver <commit> <sha256> <run id>")
    commit, expected, run = match[1], match[2], int(match[3])
    incoming = inbox / f".incoming-{os.getpid()}"
    record = inbox / f".{HEAD}-{os.getpid()}"
    try:
        if _write_new(incoming, source, maximum) != expected:
            raise DeliveryError("The bundle does not have the stated digest.")
        with (inbox / ".lock").open("a") as lock:
            fcntl.flock(lock, fcntl.LOCK_EX)
            if run < _head_run(inbox):
                raise DeliveryError("An earlier run cannot replace the delivered head.")
            os.replace(incoming, inbox / f"{expected}.tar.gz")
            with record.open("x") as output:
                output.write(
                    json.dumps({"commit": commit, "sha256": expected, "runId": run})
                    + "\n"
                )
                output.flush()
                os.fsync(output.fileno())
            os.replace(record, inbox / HEAD)
            for path in inbox.glob("*.tar.gz"):
                if path.name != f"{expected}.tar.gz":
                    path.unlink()
            for path in inbox.glob(".incoming-*"):
                if (
                    path != incoming
                    and path.lstat().st_mtime < time.time() - STALE_SECONDS
                ):
                    path.unlink()
    finally:
        incoming.unlink(missing_ok=True)
        record.unlink(missing_ok=True)
    return commit


def main() -> int:
    """Receive the bundle that the forced SSH command was given."""
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--inbox", type=Path, required=True)
    arguments = parser.parse_args()
    os.umask(0o077)
    try:
        commit = receive(
            arguments.inbox,
            os.environ.get("SSH_ORIGINAL_COMMAND", ""),
            sys.stdin.buffer,
        )
    except (DeliveryError, OSError, ValueError, KeyError, TypeError) as error:
        print(f"STAGED_RELEASE_REFUSED {error}", file=sys.stderr)
        return 1
    print(f"STAGED_RELEASE_RECEIVED {commit}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
