#!/usr/bin/env python3
"""Receive a staged release bundle on the deployment host (D581).

This is the forced command of the staging delivery account, which owns only the
inbox. The sender runs `deliver <commit> <sha256>` with the bundle on standard
input. The bundle is kept only when its bytes have that digest. The delivery
record `head.json` then names it and earlier bundles are removed. The installed
updater admits the delivered head under its own release checks
(docs/staged-release.md#deploying-from-the-staging-stage).
"""

import argparse
import fcntl
import hashlib
import json
import os
import re
import sys
from pathlib import Path
from typing import BinaryIO

# The updater's own download bound (deploy_release.MAXIMUM_BUNDLE_BYTES). This
# file is installed apart from the root-private updater, so it states the bound.
MAXIMUM_BUNDLE_BYTES = 768 * 1024**2
HEAD = "head.json"
COMMAND = re.compile(r"deliver ([0-9a-f]{40}) ([0-9a-f]{64})")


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


def receive(
    inbox: Path, command: str, source: BinaryIO, *, maximum: int = MAXIMUM_BUNDLE_BYTES
) -> str:
    """Keep the bundle on `source` as the delivered head and return its commit."""
    match = COMMAND.fullmatch(command)
    if not match:
        raise DeliveryError("Usage: deliver <commit> <sha256>")
    commit, expected = match.groups()
    incoming = inbox / f".incoming-{os.getpid()}"
    record = inbox / f".{HEAD}-{os.getpid()}"
    try:
        if _write_new(incoming, source, maximum) != expected:
            raise DeliveryError("The bundle does not have the stated digest.")
        with (inbox / ".lock").open("a") as lock:
            fcntl.flock(lock, fcntl.LOCK_EX)
            os.replace(incoming, inbox / f"{commit}.tar.gz")
            record.write_text(json.dumps({"commit": commit, "sha256": expected}) + "\n")
            os.replace(record, inbox / HEAD)
            for path in inbox.glob("*.tar.gz"):
                if path.name != f"{commit}.tar.gz":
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
    except (DeliveryError, OSError) as error:
        print(f"STAGED_RELEASE_REFUSED {error}", file=sys.stderr)
        return 1
    print(f"STAGED_RELEASE_RECEIVED {commit}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
