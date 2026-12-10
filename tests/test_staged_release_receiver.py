"""Staged release delivery into the host's inbox (D581)."""

import hashlib
import io
import json
import os
import sys
import tempfile
import time
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / "tools"))
import deploy_release
from receive_staged_release import MAXIMUM_BUNDLE_BYTES, DeliveryError, receive

COMMIT, LATER = "a" * 40, "b" * 40


def sha(data: bytes) -> str:
    return hashlib.sha256(data).hexdigest()


def command(commit: str, data: bytes, run: int = 17) -> str:
    return f"deliver {commit} {sha(data)} {run}"


class ReceiverTests(unittest.TestCase):
    def setUp(self) -> None:
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        self.inbox = Path(directory.name)

    def listing(self) -> list[str]:
        return sorted(path.name for path in self.inbox.iterdir())

    def head(self) -> dict[str, object]:
        return json.loads((self.inbox / "head.json").read_text())

    def test_a_bundle_with_its_stated_digest_becomes_the_delivered_head(self) -> None:
        data = b"synthetic bundle"
        self.assertEqual(
            receive(self.inbox, command(COMMIT, data), io.BytesIO(data)), COMMIT
        )
        self.assertEqual((self.inbox / f"{sha(data)}.tar.gz").read_bytes(), data)
        self.assertEqual(
            self.head(), {"commit": COMMIT, "sha256": sha(data), "runId": 17}
        )

    def test_a_later_run_replaces_the_head_and_removes_earlier_bundles(self) -> None:
        receive(self.inbox, command(COMMIT, b"first", 17), io.BytesIO(b"first"))
        receive(self.inbox, command(LATER, b"second", 18), io.BytesIO(b"second"))
        self.assertEqual(
            self.listing(), [".lock", f"{sha(b'second')}.tar.gz", "head.json"]
        )
        self.assertEqual(self.head()["commit"], LATER)

    def test_a_new_attempt_of_the_same_run_replaces_its_bundle(self) -> None:
        receive(self.inbox, command(COMMIT, b"first"), io.BytesIO(b"first"))
        receive(self.inbox, command(COMMIT, b"rebuilt"), io.BytesIO(b"rebuilt"))
        self.assertEqual(self.head()["sha256"], sha(b"rebuilt"))

    def test_an_earlier_run_cannot_roll_the_head_back(self) -> None:
        receive(self.inbox, command(LATER, b"second", 18), io.BytesIO(b"second"))
        before = {path.name: path.read_bytes() for path in self.inbox.iterdir()}
        with self.assertRaisesRegex(DeliveryError, "earlier run"):
            receive(self.inbox, command(COMMIT, b"first", 17), io.BytesIO(b"first"))
        self.assertEqual(
            {path.name: path.read_bytes() for path in self.inbox.iterdir()}, before
        )

    def test_bytes_that_differ_from_the_stated_digest_leave_the_inbox_unchanged(
        self,
    ) -> None:
        receive(self.inbox, command(COMMIT, b"first"), io.BytesIO(b"first"))
        before = {path.name: path.read_bytes() for path in self.inbox.iterdir()}
        with self.assertRaises(DeliveryError):
            receive(self.inbox, command(LATER, b"stated", 18), io.BytesIO(b"altered"))
        self.assertEqual(
            {path.name: path.read_bytes() for path in self.inbox.iterdir()}, before
        )

    def test_an_empty_or_oversized_bundle_is_refused(self) -> None:
        with self.assertRaises(DeliveryError):
            receive(self.inbox, command(COMMIT, b""), io.BytesIO(b""))
        with self.assertRaises(DeliveryError):
            receive(
                self.inbox, command(COMMIT, b"12345"), io.BytesIO(b"12345"), maximum=4
            )
        self.assertEqual(self.listing(), [])

    def test_only_the_delivery_command_is_accepted(self) -> None:
        data = b"synthetic bundle"
        digest = sha(data)
        for value in (
            "",
            "sh",
            f"deliver {COMMIT} {digest}",
            f"deliver {COMMIT.upper()} {digest} 17",
            f"deliver {COMMIT} {digest} 17 extra",
            f"deliver {COMMIT} {digest} 0",
            f"deliver {COMMIT} {digest} -1",
            f"deliver ../{COMMIT[3:]} {digest} 17",
            f"deliver {COMMIT} {digest} 17\n",
        ):
            with self.subTest(value), self.assertRaises(DeliveryError):
                receive(self.inbox, value, io.BytesIO(data))
        self.assertEqual(self.listing(), [])

    def test_a_link_in_place_of_the_bundle_is_replaced_not_followed(self) -> None:
        outside = self.inbox.parent / f"outside-{os.getpid()}"
        outside.write_bytes(b"unrelated")
        self.addCleanup(outside.unlink)
        (self.inbox / f"{sha(b'bundle')}.tar.gz").symlink_to(outside)
        receive(self.inbox, command(COMMIT, b"bundle"), io.BytesIO(b"bundle"))
        self.assertEqual(outside.read_bytes(), b"unrelated")
        self.assertFalse((self.inbox / f"{sha(b'bundle')}.tar.gz").is_symlink())

    def test_an_interrupted_delivery_is_removed_once_it_is_an_hour_old(self) -> None:
        stale, recent = self.inbox / ".incoming-1", self.inbox / ".incoming-2"
        stale.write_bytes(b"partial")
        recent.write_bytes(b"partial")
        hour_ago = time.time() - 3601
        os.utime(stale, (hour_ago, hour_ago))
        receive(self.inbox, command(COMMIT, b"bundle"), io.BytesIO(b"bundle"))
        self.assertFalse(stale.exists())
        self.assertTrue(recent.exists())

    def test_the_delivery_bound_is_the_updaters_download_bound(self) -> None:
        self.assertEqual(MAXIMUM_BUNDLE_BYTES, deploy_release.MAXIMUM_BUNDLE_BYTES)


if __name__ == "__main__":
    unittest.main()
