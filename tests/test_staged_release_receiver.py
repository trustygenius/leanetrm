"""Staged release delivery into the host's inbox (D581)."""

import hashlib
import io
import json
import os
import sys
import tempfile
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / "tools"))
import deploy_release
from receive_staged_release import MAXIMUM_BUNDLE_BYTES, DeliveryError, receive

COMMIT, LATER = "a" * 40, "b" * 40


def command(commit: str, data: bytes) -> str:
    return f"deliver {commit} {hashlib.sha256(data).hexdigest()}"


class ReceiverTests(unittest.TestCase):
    def setUp(self) -> None:
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        self.inbox = Path(directory.name)

    def listing(self) -> list[str]:
        return sorted(path.name for path in self.inbox.iterdir())

    def test_a_bundle_with_its_stated_digest_becomes_the_delivered_head(self) -> None:
        data = b"synthetic bundle"
        self.assertEqual(
            receive(self.inbox, command(COMMIT, data), io.BytesIO(data)), COMMIT
        )
        self.assertEqual((self.inbox / f"{COMMIT}.tar.gz").read_bytes(), data)
        record = json.loads((self.inbox / "head.json").read_text())
        self.assertEqual(
            record, {"commit": COMMIT, "sha256": hashlib.sha256(data).hexdigest()}
        )

    def test_a_later_delivery_replaces_the_head_and_removes_earlier_bundles(
        self,
    ) -> None:
        receive(self.inbox, command(COMMIT, b"first"), io.BytesIO(b"first"))
        receive(self.inbox, command(LATER, b"second"), io.BytesIO(b"second"))
        self.assertEqual(self.listing(), [".lock", f"{LATER}.tar.gz", "head.json"])
        self.assertEqual(
            json.loads((self.inbox / "head.json").read_text())["commit"], LATER
        )

    def test_bytes_that_differ_from_the_stated_digest_leave_the_inbox_unchanged(
        self,
    ) -> None:
        receive(self.inbox, command(COMMIT, b"first"), io.BytesIO(b"first"))
        before = {path.name: path.read_bytes() for path in self.inbox.iterdir()}
        with self.assertRaises(DeliveryError):
            receive(self.inbox, command(LATER, b"stated"), io.BytesIO(b"altered"))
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
        digest = hashlib.sha256(data).hexdigest()
        for value in (
            "",
            "sh",
            f"deliver {COMMIT}",
            f"deliver {COMMIT.upper()} {digest}",
            f"deliver {COMMIT} {digest} extra",
            f"deliver ../{COMMIT[3:]} {digest}",
            f"deliver {COMMIT} {digest}\n",
        ):
            with self.subTest(value), self.assertRaises(DeliveryError):
                receive(self.inbox, value, io.BytesIO(data))
        self.assertEqual(self.listing(), [])

    def test_a_link_in_place_of_the_bundle_is_replaced_not_followed(self) -> None:
        outside = self.inbox.parent / f"outside-{os.getpid()}"
        outside.write_bytes(b"unrelated")
        self.addCleanup(outside.unlink)
        (self.inbox / f"{COMMIT}.tar.gz").symlink_to(outside)
        receive(self.inbox, command(COMMIT, b"bundle"), io.BytesIO(b"bundle"))
        self.assertEqual(outside.read_bytes(), b"unrelated")
        self.assertFalse((self.inbox / f"{COMMIT}.tar.gz").is_symlink())

    def test_the_delivery_bound_is_the_updaters_download_bound(self) -> None:
        self.assertEqual(MAXIMUM_BUNDLE_BYTES, deploy_release.MAXIMUM_BUNDLE_BYTES)


if __name__ == "__main__":
    unittest.main()
