"""The packager hands publication only a bundle that an installation admits.

Synthetic images and inventories; no Docker daemon, accounts or live deployment.
"""

import contextlib
import hashlib
import io
import json
import os
import re
import sys
import tarfile
import tempfile
import unittest
from pathlib import Path
from typing import TextIO
from unittest.mock import patch

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / "tools"))
import deploy_release as deploy
import package_release as packager
import release_bundle as bundle

COMMIT = "a" * 40
REPOSITORY = "sample/pilot"
RUN_ID, RUN_ATTEMPT = 17, 1
SOURCE = REPOSITORY, COMMIT, RUN_ID, RUN_ATTEMPT
MEBIBYTE = 1024 * 1024
BASELINE = {"0001_baseline.sql": b"BEGIN; COMMIT;\n"}


def write_image(path: Path, revision: str = COMMIT) -> None:
    """Write the archive `docker save` would for a synthetic image of `revision`."""
    config = {
        "architecture": "amd64",
        "os": "linux",
        "config": {
            "User": "1654:1654",
            "Entrypoint": bundle.ENTRYPOINT,
            "Labels": {
                "org.opencontainers.image.revision": revision,
                "org.opencontainers.image.source": "https://github.com/" + REPOSITORY,
            },
        },
    }
    raw = json.dumps(config).encode()
    name = hashlib.sha256(raw).hexdigest() + ".json"
    records = [{"Config": name, "RepoTags": ["openetrm-release:" + COMMIT]}]
    with tarfile.open(path, "w", format=tarfile.USTAR_FORMAT) as output:
        for member, data in [(name, raw), ("manifest.json", json.dumps(records))]:
            data = data if isinstance(data, bytes) else data.encode()
            item = tarfile.TarInfo(member)
            item.size = len(data)
            output.addfile(item, io.BytesIO(data))


def write_repository(root: Path, migrations: dict[str, bytes]) -> Path:
    """Write the files the packager takes from a repository; return its root."""
    files = {
        "deploy/compose.yaml": b"name: synthetic\n",
        "LICENSE": b"Synthetic fixture\n",
        "db/bootstrap.sql": b"SELECT 1;\n",
        **{"db/migrations/" + name: data for name, data in migrations.items()},
    }
    for name, data in files.items():
        (root / name).parent.mkdir(parents=True, exist_ok=True)
        (root / name).write_bytes(data)
    return root


def pack(directory: Path, path: Path) -> None:
    """Pack a directory's files as a release bundle, as a test's own archive."""
    with tarfile.open(path, "w:gz", format=tarfile.USTAR_FORMAT) as output:
        for member in sorted(directory.rglob("*")):
            if member.is_file():
                output.add(member, str(member.relative_to(directory)))


class PackagerChecks(unittest.TestCase):
    def setUp(self) -> None:
        self.root = Path(self.enterContext(tempfile.TemporaryDirectory()))
        self.published = self.root / "published"
        self.published.mkdir()
        self.output = self.published / "openetrm-release.tar.gz"
        self.report = io.StringIO()
        self.revision = COMMIT

    def docker(self, command: list[str], *, check: bool) -> None:
        self.assertTrue(check)
        if command[:2] == ["docker", "save"]:
            write_image(Path(command[command.index("-o") + 1]), self.revision)
        elif command[:2] != ["docker", "build"]:
            self.fail("unexpected command: " + repr(command))

    def package(self, repository: Path, log: TextIO | None = None) -> None:
        """Run the packager for a repository, with a synthetic image for Docker's."""
        arguments = ["--api", "api", "--worker", "worker", "--web", "web"]
        arguments += ["--output", str(self.output)]
        arguments += ["--repository", REPOSITORY, "--commit", COMMIT]
        arguments += ["--run-id", str(RUN_ID), "--run-attempt", str(RUN_ATTEMPT)]
        with (
            patch.object(sys, "argv", ["package_release.py", *arguments]),
            # The packager takes the repository that holds its own file.
            patch.object(
                packager, "__file__", str(repository / "tools/package_release.py")
            ),
            # Docker is replaced, so nothing reads the build context.
            patch.object(packager, "prepare_context", lambda *paths: None),
            patch.object(packager.subprocess, "run", self.docker),
            contextlib.redirect_stdout(self.report if log is None else log),
        ):
            packager.main()

    def synthetic(self, migrations: dict[str, bytes]) -> Path:
        return write_repository(self.root / "repository", migrations)

    def written(self) -> str:
        """The packager's line about the bundle it wrote, before admission."""
        lines = self.report.getvalue().splitlines()
        return next(line for line in lines if "as written" in line)

    def assert_nothing_is_handed_over(self) -> None:
        self.assertEqual(os.listdir(self.published), [])
        self.assertNotIn("Release bundle: " + self.output.name, self.report.getvalue())

    def test_an_admitted_bundle_is_handed_over_alone_and_reported(self) -> None:
        self.package(self.synthetic(BASELINE))
        self.assertEqual(os.listdir(self.published), [self.output.name])
        manifest = bundle.unpack(self.output, self.root / "read", *SOURCE)
        self.assertEqual(
            set(manifest["files"]),
            {
                "LICENSE",
                "bootstrap.sql",
                "compose.yaml",
                "image.tar",
                "migrations/0001_baseline.sql",
            },
        )
        self.assertEqual(
            self.report.getvalue().splitlines()[-1],
            f"Release bundle: {self.output.name} {bundle.sha256(self.output)}",
        )

    def test_the_admitted_file_takes_the_output_name_only_once_admitted(self) -> None:
        # Read back beside its output and renamed, so that the file admitted is the
        # file handed over, and with nothing yet at the output path, so that a
        # packager stopped during the read-back leaves nothing there for publication.
        admit = packager.admit
        seen = []

        def observed(
            written: Path, repository: str, commit: str, run_id: int, attempt: int
        ) -> None:
            beside = written.is_relative_to(self.published)
            seen.append((beside, self.output.exists(), written.stat().st_ino))
            admit(written, repository, commit, run_id, attempt)

        with patch.object(packager, "admit", observed):
            self.package(self.synthetic(BASELINE))
        self.assertEqual(seen, [(True, False, self.output.stat().st_ino)])
        self.assertEqual(os.listdir(self.published), [self.output.name])

    def test_the_bundle_members_name_no_owner_or_time_of_the_build(self) -> None:
        self.package(self.synthetic(BASELINE))
        with tarfile.open(self.output) as archive:
            members = archive.getmembers()
        self.assertEqual(
            {
                (item.uid, item.gid, item.uname, item.gname, item.mtime)
                for item in members
            },
            {(0, 0, "", "", 0)},
        )

    def test_the_present_inventory_is_packaged_as_an_installation_admits_it(
        self,
    ) -> None:
        # The packager's own manifest and archive for every migration present, so
        # that a refusal fails here before a release is built.
        self.package(ROOT)
        read = self.root / "read"
        manifest = bundle.unpack(self.output, read, *SOURCE)
        present = {
            "migrations/" + path.name: path.read_bytes()
            for path in (ROOT / "db/migrations").glob("*.sql")
        }
        self.assertEqual(
            {name for name in manifest["files"] if name.startswith("migrations/")},
            set(present),
        )
        for name, data in present.items():
            self.assertEqual((read / name).read_bytes(), data)

    def test_the_bundle_is_reported_by_what_the_reader_and_updater_bound(self) -> None:
        self.package(self.synthetic(BASELINE))
        read = self.root / "read"
        bundle.unpack(self.output, read, *SOURCE)
        members = [path for path in read.rglob("*") if path.is_file()]
        largest = max(
            (path for path in members if path.name != "image.tar"),
            key=lambda path: path.stat().st_size,
        )
        expanded = sum(path.stat().st_size + 512 for path in members)
        for expected in [
            f"{len(members)} files",
            f"{largest.stat().st_size} bytes in {largest.relative_to(read)}",
            f"{expanded} bytes expanded",
            f"{self.output.stat().st_size} bytes compressed",
        ]:
            self.assertIn(expected, self.written())

    def test_the_measures_are_in_a_buffered_log_before_the_refusal(self) -> None:
        # A job's log is a pipe, which keeps what is printed until it is flushed.
        log = io.BytesIO()
        buffered = io.TextIOWrapper(log)
        repository = self.synthetic({"0001_baseline.sql": b" " * (MEBIBYTE + 1)})
        with self.assertRaises(bundle.ReleaseError):
            self.package(repository, buffered)
        self.assertIn(b"Release bundle as written", log.getvalue())

    def test_a_migration_is_admitted_at_a_mebibyte_and_refused_one_byte_above(
        self,
    ) -> None:
        self.package(self.synthetic({"0001_baseline.sql": b" " * MEBIBYTE}))
        self.assertEqual(os.listdir(self.published), [self.output.name])
        self.output.unlink()
        repository = self.synthetic({"0001_baseline.sql": b" " * (MEBIBYTE + 1)})
        self.report = io.StringIO()
        refusal = "installed updater would refuse this bundle: .*expansion limit"
        with self.assertRaisesRegex(bundle.ReleaseError, refusal):
            self.package(repository)
        self.assert_nothing_is_handed_over()
        self.assertIn(
            f"{MEBIBYTE + 1} bytes in migrations/0001_baseline.sql", self.written()
        )

    def test_a_manifest_above_a_mebibyte_as_written_is_refused(self) -> None:
        # Long names, so that the manifest passes its bound well inside the bound
        # on files and with every other member small.
        names = [f"{number:04d}_{'x' * 91}.sql" for number in range(1, 5801)]
        self.assertLess(len(names) + 5, bundle.MAXIMUM_FILES)
        repository = self.synthetic(dict.fromkeys(names, b"SELECT 1;\n"))
        with self.assertRaisesRegex(bundle.ReleaseError, "expansion limit"):
            self.package(repository)
        self.assert_nothing_is_handed_over()
        manifest = re.search(r"(\d+) bytes in release\.json", self.written())
        assert manifest is not None
        self.assertGreater(int(manifest[1]), MEBIBYTE)

    def test_a_bundle_above_the_download_bound_is_refused_for_its_size_first(
        self,
    ) -> None:
        # An updater refuses the size before it downloads the bundle, so the size is
        # the reason even for a bundle that the reader refuses too.
        repository = self.synthetic({"0001_baseline.sql": b" " * (MEBIBYTE + 1)})
        with (
            patch.object(packager, "MAXIMUM_BUNDLE_BYTES", 1),
            self.assertRaisesRegex(bundle.ReleaseError, "updater downloads"),
        ):
            self.package(repository)
        self.assert_nothing_is_handed_over()

    def test_the_download_bound_admits_its_own_size_and_refuses_one_byte_more(
        self,
    ) -> None:
        self.package(self.synthetic(BASELINE))
        size = self.output.stat().st_size
        with patch.object(packager, "MAXIMUM_BUNDLE_BYTES", size):
            packager.admit(self.output, *SOURCE)
        with (
            patch.object(packager, "MAXIMUM_BUNDLE_BYTES", size - 1),
            self.assertRaisesRegex(bundle.ReleaseError, f"{size} bytes"),
        ):
            packager.admit(self.output, *SOURCE)

    def test_a_bundle_that_names_another_run_is_refused(self) -> None:
        self.package(self.synthetic(BASELINE))
        for run in [(RUN_ID + 1, RUN_ATTEMPT), (RUN_ID, RUN_ATTEMPT + 1)]:
            with (
                self.subTest(run=run),
                self.assertRaisesRegex(bundle.ReleaseError, "run mismatch"),
            ):
                packager.admit(self.output, REPOSITORY, COMMIT, *run)

    def test_an_image_of_another_commit_is_refused_in_the_bundle_as_written(
        self,
    ) -> None:
        # The image is inspected once, on the copy that the written bundle carries.
        self.revision = "b" * 40
        refusal = "would refuse this bundle: image runtime contract mismatch"
        with self.assertRaisesRegex(bundle.ReleaseError, refusal):
            self.package(self.synthetic(BASELINE))
        self.assert_nothing_is_handed_over()
        self.assertIn("bytes compressed", self.written())

    def test_a_manifest_that_names_another_image_configuration_is_refused(
        self,
    ) -> None:
        # The reader admits the bundle; the updater's inspection of its image, with
        # the manifest's tag and digest, does not.
        self.package(self.synthetic(BASELINE))
        read = self.root / "read"
        manifest = bundle.unpack(self.output, read, *SOURCE)
        repacked = self.root / "repacked.tar.gz"
        pack(read, repacked)
        packager.admit(repacked, *SOURCE)
        manifest["imageConfigSha256"] = "b" * 64
        (read / "release.json").write_text(json.dumps(manifest))
        pack(read, repacked)
        bundle.unpack(repacked, self.root / "read-again", *SOURCE)
        with self.assertRaisesRegex(bundle.ReleaseError, "configuration digest"):
            packager.admit(repacked, *SOURCE)


class Offered(Exception):
    """Ends a synthetic poll once the updater starts to download the bundle."""


class DownloadBoundChecks(unittest.TestCase):
    """The updater and the packager bound a bundle at 768 MiB compressed.

    An installation keeps the bound of the updater installed on it, so a change to
    the number has to reach every installation before a larger bundle is published.
    """

    def poll(self, size: int) -> tuple[list[int], Exception]:
        """Poll once for a published bundle of `size` bytes.

        Returns:
            The bounds under which the updater started to download the bundle, and
            what ended the poll.
        """
        root = Path(self.enterContext(tempfile.TemporaryDirectory()))
        run = {
            "id": RUN_ID,
            "run_attempt": RUN_ATTEMPT,
            "event": "push",
            "head_branch": "master",
            "head_sha": COMMIT,
            "status": "completed",
            "conclusion": "success",
            "path": ".github/workflows/ci.yml",
            "repository": {"full_name": REPOSITORY},
        }
        address = f"https://github.com/{REPOSITORY}/releases/download/deploy-{COMMIT}/"
        sizes = {deploy.BUNDLE_NAME: size, deploy.ATTESTATION_NAME: 1}
        release = {
            "draft": False,
            "prerelease": False,
            "tag_name": "deploy-" + COMMIT,
            "assets": [
                {"name": name, "size": size, "browser_download_url": address + name}
                for name, size in sizes.items()
            ],
        }
        downloads = []

        def api(repository: str, suffix: str) -> dict:
            self.assertEqual(repository, REPOSITORY)
            for prefix, response in [
                ("commits/", {"sha": COMMIT}),
                ("releases/tags/", release),
                ("actions/workflows/", {"workflow_runs": [run]}),
            ]:
                if suffix.startswith(prefix):
                    return response
            self.fail("unexpected API read: " + suffix)

        def download(url: str, target: Path, maximum: int) -> None:
            # Only the bundle's download ends the poll, in whichever order the
            # updater takes its assets.
            if Path(target).name == deploy.BUNDLE_NAME:
                downloads.append(maximum)
                raise Offered

        def command(args: list[str], *, timeout: int = 120) -> bytes:
            self.fail("unexpected operator command: " + repr(args))

        settings = {
            "stateDirectory": str(root),
            "environmentFile": str(root / "compose.env"),
            "composeFile": str(root / "compose.yaml"),
            "source": "github",
            "repository": REPOSITORY,
            "branch": "master",
            "workflow": "ci.yml",
        }
        with (
            patch.object(deploy, "api", api),
            patch.object(deploy, "download", download),
            patch.object(deploy, "command", command),
            self.assertRaises((Offered, deploy.ReleaseError)) as stopped,
        ):
            deploy.Deployment(settings).run()
        return downloads, stopped.exception

    def test_the_updater_downloads_a_bundle_of_768_mebibytes(self) -> None:
        downloads, stopped = self.poll(768 * MEBIBYTE)
        self.assertIsInstance(stopped, Offered)
        self.assertEqual(downloads, [768 * MEBIBYTE])

    def test_the_updater_refuses_a_bundle_one_byte_above_768_mebibytes(self) -> None:
        downloads, stopped = self.poll(768 * MEBIBYTE + 1)
        self.assertEqual(downloads, [])
        self.assertIsInstance(stopped, deploy.ReleaseError)
        self.assertEqual(str(stopped), "unexpected release asset")

    def test_the_packager_refuses_a_bundle_one_byte_above_768_mebibytes(self) -> None:
        # A sparse file, refused for its size before a byte of it is read.
        path = Path(self.enterContext(tempfile.TemporaryDirectory())) / "bundle"
        with path.open("wb") as output:
            output.truncate(768 * MEBIBYTE + 1)
        refusal = f"the bundle is {768 * MEBIBYTE + 1} bytes compressed"
        with self.assertRaisesRegex(bundle.ReleaseError, refusal):
            packager.admit(path, *SOURCE)


if __name__ == "__main__":
    unittest.main()
