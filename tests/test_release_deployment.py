"""Synthetic release inputs; no Docker daemon, accounts or live deployment."""
import contextlib
import gzip
import hashlib
import io
import json
import os
from pathlib import Path
import subprocess
import sys
import tarfile
import tempfile
import time
import tracemalloc
import unittest
from collections.abc import Generator

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / 'tools'))
import release_bundle as bundle
import deploy_release as deploy
import receive_staged_release

COMMIT = 'a' * 40
REPOSITORY = 'sample/pilot'


def digest(data):
    return hashlib.sha256(data).hexdigest()


def applied(memory, cpus, pids):
    """The limits as Docker records them in a container's HostConfig."""
    return {'Memory': int(memory), 'NanoCpus': round(float(cpus) * 10 ** 9), 'PidsLimit': int(pids)}


def archive(path, entries):
    with tarfile.open(path, 'w:gz', format=tarfile.USTAR_FORMAT) as output:
        for name, value in entries:
            item = tarfile.TarInfo(name)
            if isinstance(value, bytes):
                item.size = len(value)
                output.addfile(item, io.BytesIO(value))
            else:
                item.type = tarfile.SYMTYPE
                item.linkname = value
                output.addfile(item)


def release_entries(
    migration_count: int = 1, members: dict[str, bytes] | None = None
) -> list[tuple[str, bytes]]:
    """Build a synthetic release: its manifest, then every member it names.

    Args:
        migration_count: The number of synthetic migrations.
        members: Members to add or replace, by archive name.
    """
    files = {
        "compose.yaml": b"name: synthetic\n",
        "LICENSE": b"Synthetic fixture\n",
        "image.tar": b"owned synthetic image",
        "bootstrap.sql": b"SELECT 1;\n",
    }
    for number in range(1, migration_count + 1):
        files[f"migrations/{number:04d}_baseline.sql"] = b"BEGIN; COMMIT;\n"
    files.update(members or {})
    manifest = {
        "version": 1,
        "repository": REPOSITORY,
        "commit": COMMIT,
        "runId": 17,
        "runAttempt": 1,
        "imageTag": "openetrm-release:" + COMMIT,
        "imageConfigSha256": "b" * 64,
        "files": {name: digest(data) for name, data in files.items()},
    }
    return [("release.json", json.dumps(manifest).encode()), *files.items()]


def schema_dump(
    schema: bytes, key: bytes = b"alpha", version: bytes = b"19.0 (Synthetic 19.0-1)"
) -> bytes:
    """Build a synthetic `pg_dump` script around a schema.

    Args:
        schema: The dumped schema, which ends its own last line.
        key: The dump's restrict key.
        version: The server and `pg_dump` version that the header names.
    """
    return (
        b"--\n-- PostgreSQL database dump\n--\n\n\\restrict " + key + b"\n\n"
        b"-- Dumped from database version " + version + b"\n"
        b"-- Dumped by pg_dump version "
        + version
        + b"\n"
        + schema
        + b"\\unrestrict "
        + key
        + b"\n\n"
    )


class BundleChecks(unittest.TestCase):
    def setUp(self):
        self.directory = tempfile.TemporaryDirectory()
        self.root = Path(self.directory.name)
        self.artifact = self.root / 'release.tar.gz'
        self.destination = self.root / 'unpacked'

    def tearDown(self):
        self.directory.cleanup()

    def unpack(self, entries):
        archive(self.artifact, entries)
        return bundle.unpack(self.artifact, self.destination, REPOSITORY, COMMIT, 17, 1)

    def test_complete_bundle_retains_exact_commit_and_bytes(self):
        manifest = self.unpack(release_entries())
        self.assertEqual(manifest['commit'], COMMIT)
        self.assertEqual((self.destination / 'image.tar').read_bytes(), b'owned synthetic image')

    def test_bundle_with_current_migration_inventory_is_admitted(self) -> None:
        # Every migration under its own name and bytes, so that one a reader would
        # refuse fails here before a release carries it.
        inventory = Path(__file__).resolve().parents[1] / "db/migrations"
        migrations = {
            "migrations/" + path.name: path.read_bytes()
            for path in inventory.glob("*.sql")
        }
        entries = release_entries(migration_count=0, members=migrations)
        manifest = self.unpack(entries)
        self.assertEqual(len(manifest["files"]), len(migrations) + 4)
        for name, value in entries:
            self.assertEqual((self.destination / name).read_bytes(), value)

    def test_the_release_that_carries_migration_0508_is_admitted(self) -> None:
        # Its 508 migrations and five other members are one file more than a reader
        # bounded at 512 files admits.
        entries = release_entries(migration_count=508)
        self.assertEqual(len(entries), 513)
        self.unpack(entries)
        self.assertEqual(
            sum(path.is_file() for path in self.destination.rglob("*")), 513
        )

    def test_8192_regular_files_are_admitted(self) -> None:
        entries = release_entries(migration_count=8187)
        self.assertEqual(len(entries), 8192)
        self.unpack(entries)
        self.assertEqual(
            sum(path.is_file() for path in self.destination.rglob("*")), 8192
        )

    def test_8193rd_regular_file_is_refused_before_its_body_is_written(self) -> None:
        entries = release_entries(migration_count=8188)
        self.assertEqual(len(entries), 8193)
        with self.assertRaisesRegex(bundle.ReleaseError, "expansion limit"):
            self.unpack(entries)
        self.assertFalse((self.destination / entries[-1][0]).exists())
        self.assertEqual(
            sum(path.is_file() for path in self.destination.rglob("*")), 8192
        )

    def test_rejects_traversal_links_duplicates_and_unlisted_files(self):
        for extra in [('../escape', b'x'), ('/escape', b'x'), ('image.tar', b'x'),
                      ('credentials.json', b'x'), ('link', '/etc/passwd')]:
            with self.subTest(extra=extra[0]), tempfile.TemporaryDirectory() as temp:
                artifact = Path(temp) / 'input.tar.gz'
                archive(artifact, [*release_entries(), extra])
                with self.assertRaises(bundle.ReleaseError):
                    bundle.unpack(artifact, Path(temp) / 'out', REPOSITORY, COMMIT, 17, 1)
                self.assertFalse((Path(temp) / 'escape').exists())

    def test_rejects_changed_content(self):
        entries = [(name, b'changed' if name == 'image.tar' else value) for name, value in release_entries()]
        with self.assertRaisesRegex(bundle.ReleaseError, 'hash'):
            self.unpack(entries)

    def test_rejects_wrong_source_and_run(self):
        for field, value in [('repository', 'other/pilot'), ('commit', 'c' * 40), ('runId', 18), ('runAttempt', 2)]:
            with self.subTest(field=field), tempfile.TemporaryDirectory() as temp:
                entries = release_entries()
                manifest = json.loads(entries[0][1]); manifest[field] = value
                entries[0] = ('release.json', json.dumps(manifest).encode())
                artifact = Path(temp) / 'input.tar.gz'; archive(artifact, entries)
                with self.assertRaises(bundle.ReleaseError):
                    bundle.unpack(artifact, Path(temp) / 'out', REPOSITORY, COMMIT, 17, 1)

    def test_new_or_modified_migration_requires_operator(self):
        manifest = self.unpack(release_entries())
        baseline = [{'name': '0001_baseline.sql', 'sha256': digest(b'BEGIN; COMMIT;\n')}]
        bundle.require_baseline(manifest, baseline, digest(b'name: synthetic\n'))
        for modified in [[], [{'name': '0001_baseline.sql', 'sha256': '0' * 64}]]:
            with self.assertRaisesRegex(bundle.ReleaseError, 'migration'):
                bundle.require_baseline(manifest, modified, digest(b'name: synthetic\n'))
        with self.assertRaisesRegex(bundle.ReleaseError, 'configuration'):
            bundle.require_baseline(manifest, baseline, '0' * 64)

    def test_expansion_is_bounded_before_writing_large_entry(self):
        archive(self.artifact, [('image.tar', b'x' * 4096)])
        with self.assertRaisesRegex(bundle.ReleaseError, 'limit'):
            bundle.unpack(self.artifact, self.destination, REPOSITORY, COMMIT, 17, 1, maximum_bytes=1024)
        self.assertFalse((self.destination / 'image.tar').exists())

    def test_members_within_their_own_bounds_are_refused_past_the_bound_on_their_total(
        self,
    ) -> None:
        entries = release_entries(migration_count=3)
        archive(self.artifact, entries)
        expansion = sum(len(data) + 512 for _, data in entries)
        source = REPOSITORY, COMMIT, 17, 1
        bundle.unpack(
            self.artifact, self.root / "within", *source, maximum_bytes=expansion
        )
        with self.assertRaisesRegex(bundle.ReleaseError, "expansion limit"):
            bundle.unpack(
                self.artifact, self.destination, *source, maximum_bytes=expansion - 1
            )
        self.assertFalse((self.destination / entries[-1][0]).exists())

    def test_an_expansion_past_2_gib_is_refused_from_its_header(self) -> None:
        # A header without its body: the reader decides before it reads one. At the
        # bound it goes on to the missing body; one byte past it, it stops.
        for size, refusal in [
            (2 * 1024**3 - 512, "truncated"),
            (2 * 1024**3 - 511, "expansion limit"),
        ]:
            with self.subTest(size=size), tempfile.TemporaryDirectory() as temp:
                image = tarfile.TarInfo("image.tar")
                image.size = size
                artifact, out = Path(temp) / "input.tar.gz", Path(temp) / "out"
                artifact.write_bytes(gzip.compress(image.tobuf(tarfile.USTAR_FORMAT)))
                with self.assertRaisesRegex(bundle.ReleaseError, refusal):
                    bundle.unpack(artifact, out, REPOSITORY, COMMIT, 17, 1)

    def test_only_the_image_may_exceed_one_mebibyte(self) -> None:
        oversized = b" " * (1024 * 1024 + 1)
        self.unpack(release_entries(members={"image.tar": oversized}))
        refused = {
            name: release_entries(members={name: oversized})
            for name in ["compose.yaml", "migrations/0001_baseline.sql"]
        }
        # Trailing spaces leave the manifest valid, so only its size is wrong.
        (_, manifest), *members = release_entries()
        padded = manifest.ljust(len(oversized))
        refused["release.json"] = [("release.json", padded), *members]
        for name, entries in refused.items():
            with self.subTest(name=name), tempfile.TemporaryDirectory() as temp:
                artifact, out = Path(temp) / "input.tar.gz", Path(temp) / "out"
                archive(artifact, entries)
                with self.assertRaisesRegex(bundle.ReleaseError, "expansion limit"):
                    bundle.unpack(artifact, out, REPOSITORY, COMMIT, 17, 1)
                self.assertFalse((out / name).exists())

    def test_docker_archive_rejects_foreign_tags_and_privileged_runtime(self):
        config = {'architecture': 'amd64', 'os': 'linux', 'config': {
            'User': '1654:1654', 'Entrypoint': ['dotnet', '/opt/openetrm/api/OpenEtrm.Api.dll', '--hosted-pilot'],
            'Labels': {'org.opencontainers.image.revision': COMMIT,
                       'org.opencontainers.image.source': 'https://github.com/' + REPOSITORY}}}
        image = self.root / 'image.tar'
        def write(tags):
            raw = json.dumps(config).encode(); name = digest(raw) + '.json'
            with tarfile.open(image, 'w', format=tarfile.USTAR_FORMAT) as output:
                for filename, data in [(name, raw), ('manifest.json', json.dumps([{'Config': name, 'RepoTags': tags, 'Layers': []}]).encode())]:
                    item = tarfile.TarInfo(filename); item.size = len(data); output.addfile(item, io.BytesIO(data))
            return digest(raw)
        tag = 'openetrm-release:' + COMMIT
        expected = write([tag])
        bundle.inspect_image(image, tag, expected, REPOSITORY, COMMIT)
        write([tag, 'unrelated:latest'])
        with self.assertRaises(bundle.ReleaseError):
            bundle.inspect_image(image, tag, expected, REPOSITORY, COMMIT)
        config['config']['User'] = '0'; expected = write([tag])
        with self.assertRaises(bundle.ReleaseError):
            bundle.inspect_image(image, tag, expected, REPOSITORY, COMMIT)


class AdmissionChecks(unittest.TestCase):
    def test_only_successful_push_of_exact_master_is_admitted(self):
        run = {'id': 17, 'run_attempt': 1, 'event': 'push', 'head_branch': 'master', 'head_sha': COMMIT,
               'status': 'completed', 'conclusion': 'success', 'path': '.github/workflows/ci.yml',
               'repository': {'full_name': REPOSITORY}}
        self.assertTrue(deploy.admitted_run(run, REPOSITORY, 'master', 'ci.yml', COMMIT))
        for key, value in [('event', 'pull_request'), ('head_branch', 'feature'), ('head_sha', 'b' * 40),
                           ('conclusion', 'failure'), ('status', 'in_progress'), ('path', '.github/workflows/other.yml')]:
            with self.subTest(key=key):
                self.assertFalse(deploy.admitted_run({**run, key: value}, REPOSITORY, 'master', 'ci.yml', COMMIT))

    def test_the_release_source_is_stated_and_a_staged_inbox_is_its_accounts_alone(self):
        with tempfile.TemporaryDirectory() as temporary:
            inbox = Path(temporary) / 'inbox'
            inbox.mkdir(mode=0o750)
            deploy.require_source({'source': 'staged', 'repository': REPOSITORY, 'stagedInbox': str(inbox)})
            for settings in ({'repository': REPOSITORY}, {'source': 'gitea', 'repository': REPOSITORY},
                             {'source': 'staged', 'repository': 'not a repository', 'stagedInbox': str(inbox)}):
                with self.subTest(settings), self.assertRaisesRegex(deploy.ReleaseError, 'unsupported release source'):
                    deploy.require_source(settings)
            inbox.chmod(0o770)
            with self.assertRaisesRegex(deploy.ReleaseError, 'staged inbox'):
                deploy.require_source({'source': 'staged', 'repository': REPOSITORY, 'stagedInbox': str(inbox)})
            link = Path(temporary) / 'link'
            inbox.chmod(0o750)
            link.symlink_to(inbox)
            with self.assertRaisesRegex(deploy.ReleaseError, 'staged inbox'):
                deploy.require_source({'source': 'staged', 'repository': REPOSITORY, 'stagedInbox': str(link)})

    def test_failed_candidate_is_quarantined_and_interrupted_switch_blocks(self):
        self.assertEqual(deploy.next_action({'activeCommit': COMMIT}, COMMIT), 'current')
        self.assertEqual(deploy.next_action({'quarantined': [COMMIT]}, COMMIT), 'quarantined')
        for phase in ['switching', 'checking', 'blocked']:
            with self.subTest(phase=phase), self.assertRaisesRegex(bundle.ReleaseError, 'recovery'):
                deploy.next_action({'phase': phase}, COMMIT)
        self.assertEqual(deploy.next_action({'phase': 'idle'}, COMMIT), 'discover')

    def test_attestation_verification_binds_workflow_ref_source_and_hosted_runner(self):
        command = deploy.attestation_command('/usr/bin/gh', Path('/tmp/owned'), Path('/tmp/bundle'),
                                             REPOSITORY, 'master', 'ci.yml', COMMIT)
        for expected in ['--bundle', '--repo', '--signer-workflow', '--source-ref', '--source-digest', '--deny-self-hosted-runners']:
            self.assertIn(expected, command)
        self.assertEqual(command[command.index('--source-ref') + 1], 'refs/heads/master')
        self.assertEqual(command[command.index('--source-digest') + 1], COMMIT)

    def test_a_failure_journals_only_its_classification(self):
        # Provider and database output, cookies and private configuration stay out of the journal.
        for error in [deploy.InfrastructureError('private detail'), deploy.ReleaseError('private detail'), OSError('private detail')]:
            with self.subTest(error=type(error).__name__):
                self.assertEqual(deploy.failure_line(error), 'DEPLOYMENT_FAILED ' + type(error).__name__)

    def test_schema_fingerprint_ignores_only_the_dump_restrict_key_and_header_versions(self):
        def dump(key, version, body=b'CREATE TABLE t(id int);\n'):
            return (b'--\n-- PostgreSQL database dump\n--\n\n\\restrict ' + key + b'\n\n'
                    b'-- Dumped from database version ' + version + b'\n'
                    b'-- Dumped by pg_dump version ' + version + b'\n\n' + body
                    + b'\n--\n-- PostgreSQL database dump complete\n--\n\n\\unrestrict ' + key + b'\n\n')
        fingerprint = deploy.schema_fingerprint
        first = dump(b'alpha', b'18.6 (Synthetic 18.6-1)')
        self.assertEqual(fingerprint(first), fingerprint(dump(b'beta', b'18.7 (Synthetic 18.7-2)')))
        self.assertNotEqual(fingerprint(first), fingerprint(first.replace(b'int', b'text')))
        # After the header the same lines are schema content, here inside a function's string literal.
        for line in (b'-- Dumped from database version 1', b'-- Dumped by pg_dump version 1',
                     b'\\restrict 1', b'\\unrestrict 1',
                     b'-- Dumped from database version 1\n-- Dumped by pg_dump version 1'):
            with self.subTest(line=line):
                literal = b"CREATE FUNCTION f() RETURNS text LANGUAGE sql AS $$SELECT '\n" + line + b"\n'$$;\n"
                self.assertNotEqual(fingerprint(dump(b'alpha', b'18.6', literal)),
                                    fingerprint(dump(b'alpha', b'18.6', literal.replace(b'1', b'2'))))

    def test_schema_fingerprint_refuses_a_dump_it_does_not_recognize(self):
        valid = (b'--\n-- PostgreSQL database dump\n--\n\n\\restrict alpha\n\n'
                 b'-- Dumped from database version 18.6\n-- Dumped by pg_dump version 18.6\n\n'
                 b'CREATE TABLE t(id int);\n\n--\n-- PostgreSQL database dump complete\n--\n\n\\unrestrict alpha\n\n')
        deploy.schema_fingerprint(valid)
        for name, data in {
                'empty': b'', 'text before the header': b'\n' + valid,
                'no server version': valid.replace(b'-- Dumped from database version 18.6\n', b''),
                'no pg_dump version': valid.replace(b'-- Dumped by pg_dump version 18.6\n', b''),
                'no restrict key': valid.replace(b'\\restrict alpha\n\n', b''),
                'another closing key': valid.replace(b'\\unrestrict alpha', b'\\unrestrict beta'),
                'text after the end': valid + b'CREATE TABLE u(id int);\n',
                'carriage returns': valid.replace(b'\n', b'\r\n')}.items():
            with self.subTest(name), self.assertRaises(deploy.ReleaseError):
                deploy.schema_fingerprint(data)


class SchemaDumpChecks(unittest.TestCase):
    """The schema fingerprint (D463) of a dump that arrives in parts (D539)."""

    # After the header its lines are schema, and so are the closing lines before the end.
    SCHEMA = (
        b"\nCREATE TABLE t(id int);\n\\unrestrict alpha\n\n"
        b"-- Dumped by pg_dump version 1\n"
        b"\n--\n-- PostgreSQL database dump complete\n--\n\n"
    )

    @staticmethod
    def fingerprint(dump: bytes, size: int) -> str:
        """Fingerprint a dump handed over in parts of `size` bytes."""
        reader = deploy.SchemaDump()
        for start in range(0, len(dump), size):
            reader.update(dump[start : start + size])
        return reader.fingerprint()

    def test_the_fingerprint_is_the_schemas_sha256_however_the_dump_is_divided(
        self,
    ) -> None:
        for schema in [self.SCHEMA, b"\n"]:
            dump = schema_dump(schema)
            self.assertEqual(deploy.schema_fingerprint(dump), digest(schema))
            for size in [1, 2, 3, 7, 16, 17, 18, 64, len(dump) - 1, len(dump)]:
                with self.subTest(schema=schema, size=size):
                    self.assertEqual(self.fingerprint(dump, size), digest(schema))
            for split in range(1, len(dump)):
                reader = deploy.SchemaDump()
                reader.update(dump[:split])
                reader.update(dump[split:])
                self.assertEqual(reader.fingerprint(), digest(schema), split)

    def test_a_dump_in_another_form_is_refused_however_it_is_divided(self) -> None:
        valid = schema_dump(b"\nCREATE TABLE t(id int);\n")
        closing = b"\\unrestrict alpha\n\n"
        versions = [
            b"-- Dumped from database version 19.0 (Synthetic 19.0-1)\n",
            b"-- Dumped by pg_dump version 19.0 (Synthetic 19.0-1)\n",
        ]
        refused = {
            "empty": b"",
            "text before the header": b"\n" + valid,
            "no server version": valid.replace(versions[0], b""),
            "no pg_dump version": valid.replace(versions[1], b""),
            "no restrict key": valid.replace(b"\\restrict alpha\n\n", b""),
            "an empty restrict key": schema_dump(b"\n", key=b""),
            "another closing key": valid.replace(closing, b"\\unrestrict beta\n\n"),
            "text after the end": valid + b"CREATE TABLE u(id int);\n",
            "carriage returns": valid.replace(b"\n", b"\r\n"),
            "no closing lines": valid[: -len(closing)],
            "the header alone": schema_dump(b"")[: -len(closing)],
            "no schema": schema_dump(b""),
            "a closing key that does not begin a line": schema_dump(b"\nSELECT 1;"),
            "one blank line short at the end": valid[:-1],
            "cut inside the header": valid[:40],
        }
        for name, dump in refused.items():
            for size in [1, 5, max(len(dump), 1)]:
                with (
                    self.subTest(name, size=size),
                    self.assertRaises(deploy.ReleaseError),
                ):
                    self.fingerprint(dump, size)

    def test_a_header_past_4096_bytes_is_refused_however_the_dump_is_divided(
        self,
    ) -> None:
        schema = b"\nCREATE TABLE t(id int);\n"
        fixed = len(schema_dump(b"", key=b"")) - len(b"\\unrestrict \n\n")
        within, past = (
            schema_dump(schema, key=b"k" * (header - fixed)) for header in [4096, 4097]
        )
        for size in [1, 4096, 4097, len(past)]:
            with self.subTest(size=size):
                self.assertEqual(self.fingerprint(within, size), digest(schema))
                with self.assertRaises(deploy.ReleaseError):
                    self.fingerprint(past, size)


class ApiResourceChecks(unittest.TestCase):
    complete = {'mem_limit': '2684354560', 'cpus': 2, 'pids_limit': 128}

    @staticmethod
    def resources(**api):
        return deploy.api_resources({'services': {'api': api}})

    def test_positive_whole_limits_are_the_containers_limits(self):
        self.assertEqual(self.resources(**self.complete), applied('2684354560', 2, 128))
        self.assertEqual(self.resources(mem_limit=2684354560, cpus=1.5, pids_limit=96), applied(2684354560, 1.5, 96))

    def test_absent_zero_negative_unit_and_boolean_limits_are_refused(self):
        for name, value in [('mem_limit', '0'), ('mem_limit', -1), ('mem_limit', '3g'), ('mem_limit', True),
                            ('cpus', 0), ('cpus', '0.0'), ('cpus', -2), ('cpus', True),
                            ('pids_limit', 0), ('pids_limit', -1), ('pids_limit', True)]:
            with self.subTest(**{name: value}), self.assertRaisesRegex(deploy.ReleaseError, 'resource limits'):
                self.resources(**{**self.complete, name: value})
        # A limit stated only for Swarm placement is not the Compose container's limit.
        with self.assertRaisesRegex(deploy.ReleaseError, 'resource limits'):
            self.resources(cpus=2, pids_limit=128, deploy={'resources': {'limits': {'memory': '2684354560'}}})

    def test_processors_match_within_a_thousandth_and_memory_and_processes_exactly(self):
        expected = applied(2684354560, 4.3, 128)
        def recorded(**host):
            deploy.require_resources({'HostConfig': {**expected, **host}}, expected)
        recorded(NanoCpus=4300000256)  # Compose computes NanoCPUs in single precision.
        for host in [{'NanoCpus': 4302000000}, {'Memory': 2684354561}, {'PidsLimit': 127}, {'PidsLimit': None}]:
            with self.subTest(**host), self.assertRaisesRegex(deploy.ReleaseError, 'resource limits'):
                recorded(**host)


# Exercise the real orchestration with synthetic API/daemon responses. No live services.
from unittest.mock import patch
import shutil
import urllib.error

# The deployer's own, for the checks that stub them elsewhere.
COMMAND, BASELINE = deploy.command, deploy.Deployment.baseline


def install_baseline(settings: dict, dump_script: str) -> str:
    """Complete operator settings for the real `Deployment.baseline()`.

    Writes the installation files that the baseline hashes, a synthetic `nft` that
    prints the recorded ingress fence, and a synthetic `docker` that answers the
    baseline's two reads of the database container.

    Args:
        settings: Operator settings that name `stateDirectory`, `composeFile`,
            `privateRoot`, `publicOrigin` and `databaseContainer`.
        dump_script: Shell that writes the schema dump and sets the dump's status.

    Returns:
        The PATH on which the operator finds the synthetic executables.
    """
    root = Path(settings["stateDirectory"])
    Path(settings["composeFile"]).write_bytes(b"name: synthetic\n")
    host = Path(settings["privateRoot"]) / "application/host.json"
    host.parent.mkdir(parents=True, exist_ok=True)
    origin = {"publicOrigin": settings["publicOrigin"]}
    host.write_text(json.dumps({**origin, "trustedProxyNetwork": "192.0.2.1/32"}))
    fence = root / "ingress.nft"
    fence.write_text("synthetic persisted fence\n")
    initialization = root / "initialization.json"
    migration = {"name": "0001_baseline.sql", "sha256": digest(b"BEGIN; COMMIT;\n")}
    identity = "7000000000000000001"
    initialization.write_text(
        json.dumps(
            {
                "phase": "completed",
                "database": {"systemIdentifier": identity},
                "migrations": [migration],
            }
        )
    )
    database = "exec " + settings["databaseContainer"] + " "
    executables = {
        "nft": "printf '%s\\n' 'table inet openetrm_ingress {' 'chain public_ingress {'"
        " 'type filter hook prerouting priority -200; policy accept;'"
        " 'tcp dport 443 counter packets 3 bytes 180 accept' '}' '}'\n",
        "docker": 'case "$1 $2 $5" in\n'
        f'"{database}"*pg_dump*) {dump_script} ;;\n'
        f"\"{database}\"*psql*) printf '%s\\n' {identity} on UTC ;;\n"
        "*) exit 64 ;;\n"
        "esac\n",
    }
    binaries = root / "bin"
    binaries.mkdir(exist_ok=True)
    for name, script in executables.items():
        (binaries / name).write_text("#!/bin/sh\n" + script)
        (binaries / name).chmod(0o755)
    settings.update(
        composeSha256=digest(b"name: synthetic\n"),
        hostConfigurationSha256=digest(host.read_bytes()),
        initializationFile=str(initialization),
        ingressGuard={
            "file": str(fence),
            "sha256": digest(fence.read_bytes()),
            "rules": ["tcp dport 443 counter accept"],
        },
        egressGuard=None,
    )
    return f"{binaries}:/usr/bin:/bin"


class SchemaDumpAdmissionChecks(unittest.TestCase):
    """The baseline reads the database's schema dump as a stream within bounds (D539)."""

    SCHEMA = b"\nCREATE TABLE t(id int);\n"

    def setUp(self) -> None:
        self.root = Path(self.enterContext(tempfile.TemporaryDirectory()))
        self.dump = self.root / "schema.sql"
        self.pid = self.root / "dump.pid"
        self.settings = {
            "stateDirectory": str(self.root),
            "environmentFile": "/unused",
            "composeFile": str(self.root / "compose.yaml"),
            "privateRoot": str(self.root / "private"),
            "publicOrigin": "https://synthetic.invalid",
            "databaseContainer": "synthetic-db",
            "gatewayAddress": "192.0.2.2",
            "ingressNetwork": "synthetic-ingress",
        }

    def install(self, schema: bytes, script: str = "", recorded: str = "") -> str:
        """Install a synthetic database and return the operator's PATH for it.

        Args:
            schema: The schema in the dump file, which the database dumps by default.
            script: Other shell to run as the dump command.
            recorded: A recorded fingerprint other than the schema's own.
        """
        self.dump.write_bytes(schema_dump(schema))
        self.settings["schemaSha256"] = recorded or digest(schema)
        return install_baseline(self.settings, script or f"exec cat '{self.dump}'")

    def baseline(self, script: str = "", recorded: str = "") -> dict:
        """Take the real baseline of a synthetic database, by default one that passes.

        Args:
            script: Other shell to run as the dump command.
            recorded: A recorded fingerprint other than the schema's own.
        """
        path = self.install(self.SCHEMA, script, recorded)
        with patch.dict(deploy.PROCESS_ENV, PATH=path):
            return deploy.Deployment(self.settings).baseline()

    def endless(self) -> str:
        """Return shell that writes the dump's header and then schema without end."""
        header = len(schema_dump(b"")) - len(b"\\unrestrict alpha\n\n")
        return f"head -c {header} '{self.dump}'; exec cat /dev/zero"

    def assert_stopped(self) -> None:
        """Require that the dump command which recorded its process has ended."""
        with self.assertRaises(ProcessLookupError):
            os.kill(int(self.pid.read_text()), 0)

    def test_a_matching_schema_dump_returns_the_installations_baseline(self) -> None:
        self.assertEqual(
            [item["name"] for item in self.baseline()["migrations"]],
            ["0001_baseline.sql"],
        )

    @contextlib.contextmanager
    def holding_less_than(self, limit: int) -> Generator[None, None, None]:
        """Require that the block holds less than `limit` traced bytes at once."""
        if not tracemalloc.is_tracing():
            tracemalloc.start()
            self.addCleanup(tracemalloc.stop)
        tracemalloc.reset_peak()
        before, _ = tracemalloc.get_traced_memory()
        yield
        _, peak = tracemalloc.get_traced_memory()
        self.assertLess(peak - before, limit)

    def test_the_most_an_earlier_deployer_admitted_is_not_held_in_memory(self) -> None:
        # 32 MiB, which the deployer that read the whole dump held twice over.
        size = 32 * 1024**2
        path = self.install(b"-" * (size - len(schema_dump(b"\n"))) + b"\n")
        self.assertEqual(self.dump.stat().st_size, size)
        with (
            self.holding_less_than(size // 4),
            patch.dict(deploy.PROCESS_ENV, PATH=path),
        ):
            deploy.Deployment(self.settings).baseline()

    def test_output_that_is_not_a_dump_is_refused_without_being_held_in_memory(
        self,
    ) -> None:
        size = 32 * 1024**2
        with (
            self.holding_less_than(size // 4),
            self.assertRaisesRegex(deploy.ReleaseError, "unrecognized"),
        ):
            self.baseline(f"head -c {size} /dev/zero")

    def test_errors_at_length_from_the_dump_command_do_not_stop_its_dump(self) -> None:
        # More than a pipe holds: the deployer reads the dump alone.
        self.baseline(f"head -c 1048576 /dev/zero >&2; exec cat '{self.dump}'")

    def test_the_installed_bounds_are_one_gibibyte_and_sixty_seconds(self) -> None:
        # The numbers an operator is told (docs/hosted-pilot.md); an installed deployer
        # keeps them until it is replaced by hand.
        self.assertEqual(deploy.MAXIMUM_SCHEMA_DUMP, 1024**3)
        self.assertEqual(deploy.SCHEMA_DUMP_SECONDS, 60)

    def test_a_schema_dump_is_admitted_at_its_bound_and_refused_one_byte_past_it(
        self,
    ) -> None:
        size = len(schema_dump(self.SCHEMA))
        with patch.object(deploy, "MAXIMUM_SCHEMA_DUMP", size):
            self.baseline()
        with (
            patch.object(deploy, "MAXIMUM_SCHEMA_DUMP", size - 1),
            self.assertRaisesRegex(deploy.ReleaseError, "output limit"),
        ):
            self.baseline()

    def test_a_schema_dump_without_end_is_stopped_at_its_bound(self) -> None:
        with (
            patch.object(deploy, "MAXIMUM_SCHEMA_DUMP", 1024**2),
            self.assertRaisesRegex(deploy.ReleaseError, "output limit"),
        ):
            self.baseline(f"echo $$ > '{self.pid}'; " + self.endless())
        self.assert_stopped()

    def test_a_schema_dump_past_its_time_bound_is_stopped(self) -> None:
        # Each command ends, or passes 16 GiB, well after the time bound of one second,
        # so a reader that misses the bound fails here instead of waiting without end.
        scripts = {
            "writes nothing": "exec sleep 10",
            "writes now and then": (
                "i=0; while [ $i -lt 200 ]; do printf x; sleep 0.05; i=$((i + 1)); done"
            ),
            "writes as fast as it is read": self.endless(),
            "closes its output and stays": "exec >&-; exec sleep 10",
        }
        for name, script in scripts.items():
            self.pid.unlink(missing_ok=True)
            with (
                self.subTest(name),
                patch.object(deploy, "SCHEMA_DUMP_SECONDS", 1),
                patch.object(deploy, "MAXIMUM_SCHEMA_DUMP", 2**34),
            ):
                started = time.monotonic()
                with self.assertRaises(subprocess.TimeoutExpired):
                    self.baseline(f"echo $$ > '{self.pid}'; " + script)
                self.assertLess(time.monotonic() - started, 10)
                self.assert_stopped()

    def test_output_always_waiting_to_be_read_is_stopped_at_its_time_bound(
        self,
    ) -> None:
        # A reader slower than the command finds output waiting at every read.
        started = time.monotonic()

        def receive(part: bytes) -> None:
            time.sleep(0.01)
            self.assertLess(time.monotonic() - started, 10, "still reading")

        with self.assertRaises(subprocess.TimeoutExpired):
            deploy.stream_command(
                ["sh", "-c", f"echo $$ > '{self.pid}'; exec cat /dev/zero"],
                receive,
                timeout=1,
                maximum=2**62,
            )
        self.assert_stopped()

    def test_a_failed_schema_dump_is_an_infrastructure_failure_whatever_it_wrote(
        self,
    ) -> None:
        # A failure is retried after a wait; only a refusal quarantines the head.
        scripts = {
            "nothing": "exit 1",
            "a complete dump": f"cat '{self.dump}'; exit 1",
            "part of a dump": f"head -c 120 '{self.dump}'; exit 1",
            "text that is not a dump": "echo unrecognized; exit 1",
            "more than a header of text that is not a dump": "head -c 8192 /dev/zero; exit 1",
        }
        for name, script in scripts.items():
            with self.subTest(name), self.assertRaises(deploy.InfrastructureError):
                self.baseline(script)

    def test_a_changed_or_unrecognized_schema_dump_is_refused(self) -> None:
        with self.assertRaisesRegex(deploy.ReleaseError, "schema drift"):
            self.baseline(recorded=digest(b"\nCREATE TABLE t(id text);\n"))
        scripts = {
            "no output": "exit 0",
            "a dump cut short": f"head -c 120 '{self.dump}'",
            "more than a header of text that is not a dump": "head -c 8192 /dev/zero",
        }
        for name, script in scripts.items():
            with (
                self.subTest(name),
                self.assertRaisesRegex(deploy.ReleaseError, "unrecognized"),
            ):
                self.baseline(script)


class PowerLoss(BaseException):
    pass


class EgressFenceChecks(unittest.TestCase):
    """The page assistant's egress fence (docs/hosted-pilot.md): its persisted file, its live rules and the bridge they name."""
    HOOK = 'type filter hook forward priority -200; policy accept;'
    RULES = ['iifname "br-0123456789ab" oifname != "br-0123456789ab" ct state established,related counter accept',
             'iifname "br-0123456789ab" oifname != "br-0123456789ab" tcp dport 443 counter accept',
             'iifname "br-0123456789ab" oifname != "br-0123456789ab" counter drop']

    def setUp(self):
        self.temporary = tempfile.TemporaryDirectory()
        self.addCleanup(self.temporary.cleanup)
        self.file = Path(self.temporary.name) / 'egress.nft'; self.file.write_text('synthetic persisted fence\n')
        self.network = {'Id': '0123456789ab' + 'c' * 52, 'Options': {}}
        self.live = ['table inet openetrm_egress {', 'chain api_egress {', self.HOOK,
                     *(rule.replace(' counter ', ' counter packets 3 bytes 180 ') for rule in self.RULES), '}', '}']

    def command(self, args, **kwargs):
        if args == ['nft', 'list', 'chain', 'inet', 'openetrm_egress', 'api_egress']:
            return '\n'.join(self.live).encode()
        if args == ['docker', 'network', 'inspect', 'synthetic-ingress']:
            return json.dumps([self.network]).encode()
        self.fail('unexpected command: ' + repr(args))

    def guarded(self, **changes):
        settings = {'ingressNetwork': 'synthetic-ingress', 'egressGuard': {'file': str(self.file), 'sha256': digest(self.file.read_bytes()),
                                                                          'bridge': 'br-0123456789ab', 'rules': self.RULES, **changes}}
        with patch.object(deploy, 'command', self.command):
            deploy.egress_fence(settings)

    def test_recorded_rules_live_on_the_ingress_networks_bridge_pass(self):
        self.guarded()

    def test_a_recreated_network_changed_rules_or_file_are_refused(self):
        self.network = {'Id': 'fedcba987654' + 'c' * 52, 'Options': {}}
        with self.assertRaisesRegex(deploy.ReleaseError, 'another bridge'):
            self.guarded()
        self.network = {'Id': '0123456789ab' + 'c' * 52, 'Options': {}}
        self.live[3] = self.live[3].replace('established,related', 'new')
        with self.assertRaisesRegex(deploy.ReleaseError, 'live egress fence changed'):
            self.guarded()
        with self.assertRaisesRegex(deploy.ReleaseError, 'persisted egress fence changed'):
            self.guarded(sha256='0' * 64)

    def test_a_named_bridge_is_the_networks_configured_name(self):
        self.network = {'Id': 'fedcba987654' + 'c' * 52, 'Options': {'com.docker.network.bridge.name': 'br-0123456789ab'}}
        self.guarded()

    def test_a_serving_api_naming_a_provider_check_endpoint_is_refused(self):
        actual = {'Image': 'sha256:' + 'b' * 64, 'State': {'Running': True}, 'Config': {'User': '1654:1654', 'Env': [
            'OPENETRM_HOSTED_CONFIG=/run/private/host.json', 'OPENETRM_PROVIDER_CHECK_ENDPOINT=http://127.0.0.1:9']}}
        with self.assertRaisesRegex(deploy.ReleaseError, 'check endpoint'):
            deploy.require_actual(actual, {}, actual['Image'])

    def test_a_serving_api_naming_an_issue_tracker_check_endpoint_is_refused(self):
        actual = {'Image': 'sha256:' + 'b' * 64, 'State': {'Running': True}, 'Config': {'User': '1654:1654', 'Env': [
            'OPENETRM_HOSTED_CONFIG=/run/private/host.json', 'OPENETRM_ISSUE_TRACKER_CHECK_ENDPOINT=http://127.0.0.1:9']}}
        with self.assertRaisesRegex(deploy.ReleaseError, 'check endpoint'):
            deploy.require_actual(actual, {}, actual['Image'])


class StateMachineChecks(unittest.TestCase):
    def setUp(self):
        self.temporary = tempfile.TemporaryDirectory()
        self.addCleanup(self.temporary.cleanup)
        self.root = Path(self.temporary.name)
        self.private = self.root / 'private'; (self.private / 'application').mkdir(parents=True)
        (self.private / 'application/host.json').write_text(json.dumps({'trustedProxyNetwork': '192.0.2.1/32'}))
        self.env = self.root / 'compose.env'
        self.old_image, self.new_image = 'sha256:' + 'c' * 64, 'sha256:' + 'b' * 64
        self.values = {'STATE_ROOT': str(self.root / 'state'), 'PRIVATE_ROOT': str(self.private), 'API_IMAGE': self.old_image,
                       'GATEWAY_ADDRESS': '192.0.2.2', 'GATEWAY_PORT': '18080', 'DEPLOYMENT_PROJECT': 'synthetic',
                       'DATABASE_CONTAINER': 'synthetic-db', 'API_CONTAINER': 'synthetic-api'}
        deploy.write_environment(self.env, self.values)
        self.settings = {'stateDirectory': str(self.root), 'environmentFile': str(self.env), 'composeFile': str(self.root / 'compose.yaml'),
                         'source': 'github', 'repository': REPOSITORY, 'branch': 'master', 'workflow': 'ci.yml', 'gh': '/synthetic/gh',
                         'composeSha256': digest(b'name: synthetic\n'), 'applicationStateRoot': self.values['STATE_ROOT'],
                         'privateRoot': str(self.private), 'apiContainer': 'synthetic-api', 'databaseContainer': 'synthetic-db',
                         'publicOrigin': 'https://synthetic.invalid', 'ingressNetwork': 'synthetic-ingress',
                         'databaseNetwork': 'synthetic-database', 'candidatePort': 18081, 'project': 'synthetic',
                         'gatewayAddress': '192.0.2.2', 'gatewayPort': 18080}
        deploy.atomic_json(self.root / 'state.json', {'phase': 'idle', 'activeCommit': 'd' * 40, 'activeImage': self.old_image})
        self.artifact = self.root / 'input.tar.gz'; archive(self.artifact, release_entries())
        self.run_record = {'id': 17, 'run_attempt': 1, 'event': 'push', 'head_branch': 'master', 'head_sha': COMMIT,
                           'status': 'completed', 'conclusion': 'success', 'path': '.github/workflows/ci.yml',
                           'repository': {'full_name': REPOSITORY}}
        self.candidate_exists = False; self.live_image = self.old_image; self.promotions = 0; self.created = 0
        self.head_reads = 0; self.supersede = False; self.fail_candidate = False; self.forced_head = None
        self.power_loss = None; self.busy_collector = False; self.transient_download = False
        self.api_resources = {'mem_limit': '2147483648', 'cpus': 1.5, 'pids_limit': 96}
        self.candidate_drift = {}; self.serving_drift = {}
        self.commands = []
        self.github_refused = False; self.delivery_during_preflight = None; self.head_during_preflight = None
        for name, replacement in [('command', self.command), ('api', self.api), ('download', self.download),
                                  ('http_checks', self.http), ('inspect_image', lambda *a: None)]:
            self.enterContext(patch.object(deploy, name, replacement))
        self.enterContext(patch.object(deploy.os, 'chown', lambda *a: None))
        self.enterContext(patch.object(deploy.time, 'sleep', lambda *a: None))
        self.enterContext(patch.object(deploy.Deployment, 'baseline', lambda self: {
            'migrations': [{'name': '0001_baseline.sql', 'sha256': digest(b'BEGIN; COMMIT;\n')}]}))

    def state(self):
        return json.loads((self.root / 'state.json').read_text())

    def download(self, url, target, maximum):
        if self.transient_download:
            raise urllib.error.URLError('synthetic temporary outage')
        if str(target).endswith('.sigstore.json'):
            Path(target).write_text('{}')
        else:
            shutil.copyfile(self.artifact, target)

    def api(self, repository, suffix):
        self.assertFalse(self.github_refused, 'the staged source read GitHub: ' + suffix)
        self.assertEqual(repository, REPOSITORY)
        if suffix.startswith('commits/'):
            self.head_reads += 1
            return {'sha': self.forced_head or ('e' * 40 if self.supersede and self.head_reads > 1 else COMMIT)}
        if suffix.startswith('releases/tags/'):
            return {'draft': False, 'prerelease': False, 'tag_name': 'deploy-' + COMMIT, 'assets': [
                {'name': name, 'size': 100, 'browser_download_url': 'https://github.com/' + REPOSITORY + '/releases/download/deploy-' + COMMIT + '/' + name}
                for name in [deploy.BUNDLE_NAME, deploy.ATTESTATION_NAME]]}
        if suffix.startswith('actions/workflows/'):
            return {'workflow_runs': [self.run_record]}
        if suffix == 'actions/runs/17/attempts/1':
            return self.run_record
        self.fail('unexpected API read: ' + suffix)

    def http(self, origin, *, port=None, certificate=None):
        self.assertEqual(origin, 'https://synthetic.invalid')
        if port is not None:
            self.assertEqual(port, 18081)
            self.assertEqual(deploy.environment(self.env)['API_IMAGE'], self.old_image)
            if self.fail_candidate:
                raise deploy.ReleaseError('synthetic candidate readiness failure')
            if self.delivery_during_preflight:
                self.deliver(*self.delivery_during_preflight)
            if self.head_during_preflight is not None:
                (self.inbox / 'head.json').write_bytes(self.head_during_preflight)

    def stage(self):
        """Take releases from a staged delivery inbox instead of GitHub."""
        self.inbox = self.root / 'inbox'
        self.inbox.mkdir(mode=0o755)
        github = ('branch', 'workflow', 'gh')
        self.settings = {**{key: value for key, value in self.settings.items() if key not in github},
                         'source': 'staged', 'stagedInbox': str(self.inbox)}
        self.github_refused = True

    def deliver(self, commit=COMMIT, data=None, run=17):
        data = self.artifact.read_bytes() if data is None else data
        receive_staged_release.receive(self.inbox, f'deliver {commit} {digest(data)} {run}', io.BytesIO(data))

    def command(self, args, **kwargs):
        self.commands.append(args)
        if args[:2] == ['/synthetic/gh', 'attestation']:
            return json.dumps([{'verificationResult': {'statement': {'predicate': {'runDetails': {'metadata': {
                'invocationId': 'https://github.com/' + REPOSITORY + '/actions/runs/17/attempts/1'}}}}}}]).encode()
        if args[:3] == ['docker', 'ps', '-aq']:
            if any(value.startswith('ancestor=') for value in args):
                return b''
            return (('f' * (64 if '--no-trunc' in args else 12)) if self.candidate_exists else '').encode()
        if args[:3] == ['docker', 'ps', '-q']:
            return b'owned-collector' if self.busy_collector else b''
        if args[:3] == ['docker', 'network', 'inspect']:
            return json.dumps([{'IPAM': {'Config': [{'Gateway': '192.0.2.3'}]}}]).encode()
        if args[:3] == ['docker', 'image', 'inspect']:
            return json.dumps([{'Id': self.new_image, 'Config': {'Labels': {'org.opencontainers.image.revision': COMMIT, 'org.opencontainers.image.source': 'https://github.com/' + REPOSITORY}}}]).encode()
        if args[:3] == ['docker', 'image', 'rm']:
            return b''
        if args[:2] == ['docker', 'inspect']:
            name = args[2]
            if name == 'synthetic-db':
                value = {'Id': 'owned-db', 'State': {'StartedAt': 'unchanged', 'Running': True}}
            elif name == 'synthetic-api':
                # Compose applies the rendered limits when it promotes; the earlier container ran under the earlier ones.
                limits = (applied(self.api_resources['mem_limit'], self.api_resources['cpus'], self.api_resources['pids_limit'])
                          if self.live_image == self.new_image else applied('1073741824', 2, 128))
                value = {'Image': self.live_image, 'State': {'Running': True}, 'HostConfig': {'ReadonlyRootfs': True,
                    'PortBindings': {'8080/tcp': [{'HostIp': '192.0.2.2', 'HostPort': '18080'}]}, **limits, **self.serving_drift},
                    'NetworkSettings': {'Networks': {'synthetic-database': {}, 'synthetic-ingress': {}}},
                    'Mounts': [{'Type': 'bind', 'Source': str(self.private) + '/application', 'Destination': '/run/private', 'RW': False},
                               {'Type': 'bind', 'Source': self.values['STATE_ROOT'] + '/application', 'Destination': '/var/lib/openetrm', 'RW': True}]}
            else:
                if not self.candidate_exists:
                    raise deploy.InfrastructureError('synthetic container does not exist')
                flags = self.candidate_args
                value = {'Config': {'Labels': {'io.openetrm.deployment-candidate': COMMIT}}, 'State': {'Running': True},
                         'HostConfig': {**applied(*(flags[flags.index(flag) + 1] for flag in ['--memory', '--cpus', '--pids-limit'])),
                                        **self.candidate_drift}}
            value.setdefault('Config', {'User': '1654:1654'})
            return json.dumps([value]).encode()
        if args[:2] == ['docker', 'load']:
            return b''
        if args[:2] == ['docker', 'save']:
            Path(args[args.index('-o') + 1]).write_bytes(b'synthetic exported image')
            return b''
        if args[:2] == ['docker', 'create']:
            self.assertFalse(self.candidate_exists)
            self.assertIn('127.0.0.1:18081:8080', args)
            self.candidate_exists = True; self.created += 1; self.candidate_args = args
            if self.power_loss == 'created':
                self.power_loss = None
                raise PowerLoss()
            return ('f' * 64).encode()
        if args[:2] == ['docker', 'start']:
            return b''
        if args[:2] == ['docker', 'rm']:
            self.assertEqual(args[-1], 'f' * 64)
            self.candidate_exists = False
            return b''
        if args[:2] == ['docker', 'compose']:
            if 'config' in args:
                process = {'read_only': True, 'cap_drop': ['ALL'], 'tmpfs': ['/tmp:size=64m,mode=1777'], 'security_opt': ['no-new-privileges:true']}
                return json.dumps({'name': 'synthetic', 'services': {
                    'api': {**process, **self.api_resources, 'container_name': 'synthetic-api', 'ports': [{'host_ip': '192.0.2.2', 'published': '18080', 'target': 8080, 'protocol': 'tcp'}],
                            'networks': {'database': {}, 'web_ingress': {}}, 'volumes': [
                                {'source': str(self.private) + '/application', 'target': '/run/private', 'read_only': True},
                                {'source': self.values['STATE_ROOT'] + '/application', 'target': '/var/lib/openetrm'}]},
                    'database': {'container_name': 'synthetic-db'},
                    'collector': {**process, 'networks': {'database': {}, 'collection_egress': {}}}}, 'networks': {'database': {'internal': True}}}).encode()
            if self.power_loss == 'before-switch':
                self.power_loss = None
                raise PowerLoss()
            self.promotions += 1; self.live_image = self.new_image
            if self.power_loss == 'after-switch':
                self.power_loss = None
                raise PowerLoss()
            return b''
        self.fail('unexpected command: ' + repr(args))

    def test_success_preflights_before_exact_image_promotion(self):
        deploy.Deployment(self.settings).run()
        self.assertEqual(self.promotions, 1)
        self.assertFalse(self.candidate_exists)
        self.assertEqual(self.state()['activeCommit'], COMMIT)
        self.assertEqual(deploy.environment(self.env), {**self.values, 'API_IMAGE': self.new_image})
        deploy.Deployment(self.settings).run()
        self.assertEqual(self.promotions, 1)

    def test_failed_preflight_never_changes_serving_environment_and_is_quarantined(self):
        self.fail_candidate = True
        with self.assertRaises(deploy.ReleaseError):
            deploy.Deployment(self.settings).run()
        self.assertEqual(deploy.environment(self.env), self.values)
        self.assertEqual(self.promotions, 0)
        self.assertFalse(self.candidate_exists)
        deploy.Deployment(self.settings).run()
        self.assertEqual(self.created, 1)

    def test_a_release_past_the_readers_file_bound_is_quarantined_and_not_retried(
        self,
    ) -> None:
        archive(self.artifact, release_entries(migration_count=8188))
        with self.assertRaisesRegex(deploy.ReleaseError, "expansion limit"):
            deploy.Deployment(self.settings).run()
        self.assertIn(COMMIT, self.state()["quarantined"])
        self.assertEqual(self.state()["phase"], "idle")
        self.assertEqual(deploy.environment(self.env), self.values)
        deploy.Deployment(self.settings).run()
        verify = ["/synthetic/gh", "attestation"]
        self.assertEqual(sum(args[:2] == verify for args in self.commands), 1)
        self.assertFalse(any(args[:2] == ["docker", "load"] for args in self.commands))
        self.assertEqual((self.created, self.promotions), (0, 0))

    def test_a_head_deploys_when_the_installed_schema_dump_is_one_byte_past_32_mib(
        self,
    ) -> None:
        # A deployer that held the dump in memory refused it at this size, in every
        # deployment, so that every head was quarantined on that installation.
        schema = b"-" * (32 * 1024**2 - len(schema_dump(b""))) + b"\n"
        dump = self.root / "schema.sql"
        dump.write_bytes(schema_dump(schema))
        self.assertEqual(dump.stat().st_size, 32 * 1024**2 + 1)
        self.settings["schemaSha256"] = digest(schema)
        path = install_baseline(self.settings, f"exec cat '{dump}'")
        stubbed = deploy.command

        def command(args: list, **options: object) -> bytes:
            """Ask the installation's own `nft` and database; stub the rest."""
            real = args[0] == "nft" or args[:2] == ["docker", "exec"]
            return (COMMAND if real else stubbed)(args, **options)

        with (
            patch.dict(deploy.PROCESS_ENV, PATH=path),
            patch.object(deploy, "command", command),
            patch.object(deploy.Deployment, "baseline", BASELINE),
        ):
            deploy.Deployment(self.settings).run()
        self.assertEqual(self.promotions, 1)
        self.assertEqual(self.state()["activeCommit"], COMMIT)
        self.assertNotIn(COMMIT, self.state().get("quarantined", []))

    def test_a_staged_delivery_deploys_under_the_release_checks_without_github(self):
        self.stage()
        self.deliver()
        deploy.Deployment(self.settings).run()
        self.assertEqual(self.promotions, 1)
        state = self.state()
        self.assertEqual((state['activeCommit'], state['activeRunId'], state['activeSource']), (COMMIT, 17, 'staged'))
        self.assertFalse([args for args in self.commands if 'attestation' in args])

    def test_without_a_staged_delivery_the_updater_waits(self):
        self.stage()
        output = io.StringIO()
        with contextlib.redirect_stdout(output):
            deploy.Deployment(self.settings).run()
        self.assertEqual(output.getvalue(), 'DEPLOYMENT_WAITING_FOR_RELEASE\n')
        self.assertEqual(self.promotions, 0)

    def test_a_staged_bundle_changed_after_delivery_is_quarantined(self):
        self.stage()
        self.deliver()
        [bundle] = self.inbox.glob('*.tar.gz')
        bundle.write_bytes(b'changed after delivery')
        with self.assertRaisesRegex(deploy.ReleaseError, 'staged bundle digest mismatch'):
            deploy.Deployment(self.settings).run()
        self.assertIn(COMMIT, self.state()['quarantined'])
        self.assertEqual(self.promotions, 0)

    def test_a_staged_delivery_named_for_another_commit_than_its_bundle_is_quarantined(self):
        self.stage()
        self.deliver('e' * 40)
        with self.assertRaisesRegex(deploy.ReleaseError, 'release source or run mismatch'):
            deploy.Deployment(self.settings).run()
        self.assertIn('e' * 40, self.state()['quarantined'])
        self.assertEqual(self.promotions, 0)

    def test_a_newer_staged_delivery_supersedes_the_candidate_before_the_switch(self):
        self.stage()
        self.deliver()
        self.delivery_during_preflight = ('e' * 40, b'a later bundle', 18)
        output = io.StringIO()
        with contextlib.redirect_stdout(output):
            deploy.Deployment(self.settings).run()
        self.assertIn('DEPLOYMENT_SUPERSEDED', output.getvalue())
        self.assertEqual(self.promotions, 0)
        self.assertEqual(self.state()['activeCommit'], 'd' * 40)

    def test_a_staged_delivery_whose_run_differs_from_its_bundle_is_quarantined(self):
        self.stage()
        self.deliver(run=18)
        with self.assertRaisesRegex(deploy.ReleaseError, 'release source or run mismatch'):
            deploy.Deployment(self.settings).run()
        self.assertIn(COMMIT, self.state()['quarantined'])
        self.assertEqual(self.promotions, 0)

    def test_a_delivery_record_that_is_not_a_regular_file_is_refused_without_waiting(self):
        self.stage()
        os.mkfifo(self.inbox / 'head.json')
        with self.assertRaisesRegex(deploy.ReleaseError, 'invalid staged delivery record'):
            deploy.Deployment(self.settings).run()
        self.assertEqual(self.promotions, 0)

    def test_an_unreadable_record_at_the_switch_supersedes_rather_than_quarantines(self):
        self.stage()
        self.deliver()
        self.head_during_preflight = b'not a record'
        output = io.StringIO()
        with contextlib.redirect_stdout(output):
            deploy.Deployment(self.settings).run()
        self.assertIn('DEPLOYMENT_SUPERSEDED', output.getvalue())
        self.assertNotIn(COMMIT, self.state().get('quarantined', []))
        self.assertEqual(self.promotions, 0)

    def test_transient_fetch_failure_can_retry_same_commit(self):
        self.transient_download = True
        with self.assertRaises(urllib.error.URLError):
            deploy.Deployment(self.settings).run()
        self.assertNotIn(COMMIT, self.state().get('quarantined', []))
        self.assertEqual(self.promotions, 0)
        self.transient_download = False
        with patch.object(deploy.time, 'time', return_value=self.state()['retryAfter'] + 1):
            deploy.Deployment(self.settings).run()
        self.assertEqual(self.promotions, 1)

    def test_active_collector_defers_then_same_commit_deploys(self):
        self.busy_collector = True
        deploy.Deployment(self.settings).run()
        self.assertEqual(self.promotions, 0)
        self.assertNotIn(COMMIT, self.state().get('quarantined', []))
        self.busy_collector = False
        deploy.Deployment(self.settings).run()
        self.assertEqual(self.promotions, 1)

    def test_new_head_during_preflight_preserves_current_app(self):
        self.supersede = True
        deploy.Deployment(self.settings).run()
        self.assertEqual(self.promotions, 0)
        self.assertEqual(deploy.environment(self.env), self.values)
        self.assertFalse(self.candidate_exists)

    def test_power_loss_after_create_is_cleaned_before_retry(self):
        self.power_loss = 'created'
        with self.assertRaises(PowerLoss):
            deploy.Deployment(self.settings).run()
        self.assertTrue(self.candidate_exists)
        deploy.Deployment(self.settings).run()
        self.assertEqual(self.promotions, 1)
        self.assertFalse(self.candidate_exists)

    def test_gateway_environment_drift_is_rejected_before_loading_or_creating(self):
        deploy.write_environment(self.env, {**self.values, 'GATEWAY_ADDRESS': '0.0.0.0'})
        with self.assertRaisesRegex(deploy.ReleaseError, 'environment drift'):
            deploy.Deployment(self.settings).run()
        self.assertFalse(any(args[:2] in [['docker', 'load'], ['docker', 'create']] for args in self.commands))
        self.assertEqual(self.promotions, 0)

    def test_candidate_runs_under_the_rendered_api_resource_limits(self):
        deploy.Deployment(self.settings).run()
        args = self.candidate_args
        self.assertEqual([args[args.index(flag) + 1] for flag in ['--memory', '--cpus', '--pids-limit']], ['2147483648', '1.5', '96'])

    def test_api_without_explicit_resource_limits_is_rejected_before_loading_or_creating(self):
        complete = self.api_resources
        for name in complete:
            with self.subTest(missing=name):
                # Each iteration starts from its own owned state.
                deploy.write_environment(self.env, self.values)
                deploy.atomic_json(self.root / 'state.json', {'phase': 'idle', 'activeCommit': 'd' * 40, 'activeImage': self.old_image})
                self.live_image = self.old_image; self.commands = []
                self.api_resources = {key: value for key, value in complete.items() if key != name}
                with self.assertRaisesRegex(deploy.ReleaseError, 'resource limits'):
                    deploy.Deployment(self.settings).run()
                self.assertFalse(any(args[:2] in [['docker', 'load'], ['docker', 'create']] for args in self.commands))
                self.assertEqual(self.promotions, 0)

    def test_a_candidate_the_host_records_under_other_limits_backs_off_without_quarantining_the_head(self):
        # The rendered limits were already validated, so a candidate under others points at the host, not the release.
        self.candidate_drift = {'Memory': 1073741824}
        with self.assertRaises(deploy.HostResourceMismatch) as raised:
            deploy.Deployment(self.settings).run()
        self.assertIsInstance(raised.exception, deploy.InfrastructureError)
        # The journal tells this cause from other infrastructure failures and names the differing limit.
        self.assertEqual(deploy.failure_line(raised.exception), 'DEPLOYMENT_FAILED HostResourceMismatch: the host records the '
                         'candidate under other limits than the rendered API: Memory 1073741824 (rendered 2147483648)')
        self.assertFalse(any(args[:2] == ['docker', 'start'] for args in self.commands))
        self.assertFalse(self.candidate_exists)
        self.assertEqual(self.promotions, 0)
        self.assertNotIn(COMMIT, self.state().get('quarantined', []))
        self.assertGreater(self.state()['retryAfter'], 0)

    def test_a_promoted_api_under_other_limits_blocks_for_operator_recovery(self):
        self.serving_drift = {'PidsLimit': 128}
        with self.assertRaisesRegex(deploy.ReleaseError, 'resource limits'):
            deploy.Deployment(self.settings).run()
        self.assertEqual(self.promotions, 1)
        self.assertEqual(self.state()['phase'], 'blocked')

    def test_stale_preflight_is_cleaned_even_when_head_returns_to_active_commit(self):
        self.power_loss = 'created'
        with self.assertRaises(PowerLoss):
            deploy.Deployment(self.settings).run()
        self.forced_head = 'd' * 40
        deploy.Deployment(self.settings).run()
        self.assertFalse(self.candidate_exists)
        self.assertEqual(self.created, 1)
        self.assertEqual(self.promotions, 0)

    def test_recovery_confirms_absence_after_candidate_was_deleted_before_receipt(self):
        self.power_loss = 'before-switch'
        with self.assertRaises(PowerLoss):
            deploy.Deployment(self.settings).run()
        state = self.state(); state['candidateId'] = 'f' * 64
        deploy.atomic_json(self.root / 'state.json', state)
        self.assertFalse(self.candidate_exists)
        deploy.Deployment(self.settings).recover()
        self.assertIsNone(self.state()['candidateId'])
        self.assertEqual(self.state()['phase'], 'idle')

    def test_power_loss_around_switch_requires_explicit_recovery(self):
        for phase in ['before-switch', 'after-switch']:
            with self.subTest(phase=phase):
                # Each iteration starts from its own owned state.
                deploy.write_environment(self.env, self.values)
                deploy.atomic_json(self.root / 'state.json', {'phase': 'idle', 'activeCommit': 'd' * 40})
                self.live_image = self.old_image; self.power_loss = phase
                with self.assertRaises(PowerLoss):
                    deploy.Deployment(self.settings).run()
                before = self.promotions
                with self.assertRaisesRegex(deploy.ReleaseError, 'recovery'):
                    deploy.Deployment(self.settings).run()
                self.assertEqual(self.promotions, before)
                deploy.Deployment(self.settings).recover()
                self.assertEqual(self.state()['phase'], 'idle')
                self.assertEqual(deploy.environment(self.env)['API_IMAGE'], self.live_image)

    def test_recovery_rejects_drifted_serving_boundaries(self):
        original = deploy.inspect_container
        for boundary in ['port', 'network', 'private_mount', 'user', 'resources']:
            with self.subTest(boundary=boundary):
                state = {'phase': 'checking', 'targetCommit': COMMIT, 'targetImage': self.new_image,
                         'previousImageId': self.old_image, 'previousImage': self.old_image, 'previousCommit': 'd' * 40}
                deploy.atomic_json(self.root / 'state.json', state)
                self.live_image = self.new_image
                deploy.write_environment(self.env, {**self.values, 'API_IMAGE': self.new_image})

                def drifted(name):
                    value = original(name)
                    if boundary == 'port':
                        value['HostConfig']['PortBindings']['8080/tcp'][0]['HostIp'] = '0.0.0.0'
                    elif boundary == 'network':
                        value['NetworkSettings']['Networks']['unexpected-public-network'] = {}
                    elif boundary == 'private_mount':
                        value['Mounts'][0]['RW'] = True
                    elif boundary == 'resources':
                        value['HostConfig']['PidsLimit'] = 128
                    else:
                        value['Config']['User'] = '0:0'
                    return value

                with patch.object(deploy, 'inspect_container', drifted):
                    with self.assertRaises(deploy.ReleaseError):
                        deploy.Deployment(self.settings).recover()
                self.assertEqual(self.state(), state)
                self.assertEqual(deploy.environment(self.env), {**self.values, 'API_IMAGE': self.new_image})

    def test_recovery_rejects_drifted_environment(self):
        state = {'phase': 'checking', 'targetCommit': COMMIT, 'targetImage': self.new_image,
                 'previousImageId': self.old_image, 'previousImage': self.old_image, 'previousCommit': 'd' * 40}
        deploy.atomic_json(self.root / 'state.json', state)
        self.live_image = self.new_image
        values = {**self.values, 'API_IMAGE': self.new_image, 'GATEWAY_ADDRESS': '0.0.0.0'}
        deploy.write_environment(self.env, values)
        with self.assertRaisesRegex(deploy.ReleaseError, 'environment drift'):
            deploy.Deployment(self.settings).recover()
        self.assertEqual(self.state(), state)
        self.assertEqual(deploy.environment(self.env), values)


class RetentionChecks(unittest.TestCase):
    def test_only_recorded_owned_unused_images_are_removed(self):
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            records = [{'commit': letter * 40, 'image': 'sha256:' + letter * 64} for letter in ['a', 'b', 'c', 'd']]
            deploy.atomic_json(root / 'state.json', {'phase': 'idle', 'activeImage': records[3]['image'],
                               'previousImageId': records[2]['image'], 'ownedImages': records})
            removed = []
            def command(args, **kwargs):
                if args[:3] == ['docker', 'image', 'inspect']:
                    item = next(item for item in records if item['image'] == args[3])
                    return json.dumps([{'Id': item['image'], 'Config': {'Labels': {
                        'org.opencontainers.image.revision': item['commit'],
                        'org.opencontainers.image.source': 'https://github.com/' + REPOSITORY}}}]).encode()
                if args[:3] == ['docker', 'ps', '-aq']:
                    return b'held-container' if args[-1].endswith(records[1]['image']) else b''
                self.assertEqual(args[:4], ['docker', 'image', 'rm', '--no-prune'])
                removed.append(args[4]); return b''
            settings = {'stateDirectory': temporary, 'environmentFile': '/unused', 'composeFile': '/unused', 'repository': REPOSITORY}
            with patch.object(deploy, 'command', command):
                instance = deploy.Deployment(settings); instance.prune_images()
            self.assertEqual(removed, [records[0]['image']])
            self.assertEqual(instance.state['ownedImages'], records[1:])

    def test_retention_refuses_an_image_with_foreign_ownership(self):
        with tempfile.TemporaryDirectory() as temporary:
            deploy.atomic_json(Path(temporary) / 'state.json', {'phase': 'idle', 'ownedImages': [{'commit': COMMIT, 'image': 'sha256:' + 'b' * 64}]})
            settings = {'stateDirectory': temporary, 'environmentFile': '/unused', 'composeFile': '/unused', 'repository': REPOSITORY}
            with patch.object(deploy, 'command', return_value=json.dumps([{'Id': 'sha256:' + 'b' * 64, 'Config': {'Labels': {}}}]).encode()) as invoke:
                with self.assertRaisesRegex(deploy.ReleaseError, 'ownership'):
                    deploy.Deployment(settings).prune_images()
            self.assertEqual(invoke.call_count, 1)


if __name__ == '__main__':
    unittest.main()
