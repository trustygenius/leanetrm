#!/usr/bin/env python3
"""Installed operator: admit verified releases from GitHub or a staged delivery; never execute downloaded scripts."""
import argparse
import fcntl
import hashlib
import ipaddress
import json
import os
from pathlib import Path
import re
import selectors
import stat
import subprocess
import tempfile
import time
import urllib.error
import urllib.parse
import urllib.request
from collections.abc import Callable
from typing import Any

from release_bundle import COMMIT, REPOSITORY, SHA256, ReleaseError, inspect_image, require, require_baseline, sha256, unpack

PROCESS_ENV = {'PATH': '/usr/local/bin:/usr/sbin:/usr/bin:/sbin:/bin', 'LANG': 'C.UTF-8', 'XDG_CACHE_HOME': '/var/cache/openetrm-deploy'}
BUNDLE_NAME = 'openetrm-release.tar.gz'
ATTESTATION_NAME = BUNDLE_NAME + '.sigstore.json'
# The record the staged delivery account writes last (tools/receive_staged_release.py).
STAGED_HEAD = 'head.json'
# The most bytes of a compressed bundle that the updater downloads; the packager
# imports it and refuses a larger bundle. An installation keeps the bound it was
# installed with, so a raise must be installed everywhere before a larger bundle
# is published.
MAXIMUM_BUNDLE_BYTES = 768 * 1024**2


def admitted_run(run, repository, branch, workflow, commit):
    return (run.get('event') == 'push' and run.get('head_branch') == branch
            and run.get('head_sha') == commit and run.get('status') == 'completed'
            and run.get('conclusion') == 'success' and run.get('path') == '.github/workflows/' + workflow
            and run.get('repository', {}).get('full_name') == repository
            and type(run.get('id')) is int and type(run.get('run_attempt')) is int)


def next_action(state, commit):
    require(state.get('phase', 'idle') not in {'switching', 'checking', 'blocked'}, 'operator recovery required after interrupted deployment')
    if state.get('activeCommit') == commit:
        return 'current'
    if commit in state.get('quarantined', []):
        return 'quarantined'
    return 'discover'


def attestation_command(gh, artifact, attestation, repository, branch, workflow, commit):
    return [gh, 'attestation', 'verify', str(artifact), '--bundle', str(attestation),
            '--repo', repository, '--signer-workflow', repository + '/.github/workflows/' + workflow,
            '--source-ref', 'refs/heads/' + branch, '--source-digest', commit,
            '--deny-self-hosted-runners', '--format', 'json']


# The header of a pg_dump script. Its random restrict key and the lines that name the server and
# pg_dump versions are not schema; the same text inside the dumped schema is (D463).
SCHEMA_DUMP_HEADER = re.compile(
    rb"--\n-- PostgreSQL database dump\n--\n\n\\restrict (?P<key>[^\n]+)\n\n"
    rb"-- Dumped from database version [^\n]+\n-- Dumped by pg_dump version [^\n]+\n"
)
MAXIMUM_SCHEMA_HEADER = 4096
# An installed deployer keeps its bounds on the database's schema dump until an operator replaces
# it by hand (docs/hosted-pilot.md). The dump is read as a stream and never held, so the bound on
# its bytes leaves room for years of migrations instead of following the present schema (D539).
MAXIMUM_SCHEMA_DUMP = 1024**3
SCHEMA_DUMP_SECONDS = 60


class SchemaDump:
    """A `pg_dump` script taken in consecutive parts and never held whole.

    The script must have the form `pg_dump` writes (D463): a header of at most
    `MAXIMUM_SCHEMA_HEADER` bytes, the schema, and the header's restrict key closing
    the script. Only the schema is hashed.
    """

    def __init__(self) -> None:
        """Start before the first part."""
        self.schema = hashlib.sha256()
        # The header until it is complete, then the bytes that may yet close the script.
        self.pending = b""
        # The newline that ends the schema and the lines after it, once the key is known.
        self.closing = b""

    def update(self, part: bytes) -> None:
        """Take the next part of the script.

        Args:
            part: The bytes that follow those already taken.
        """
        self.pending += part
        start = 0
        if not self.closing:
            header = SCHEMA_DUMP_HEADER.match(self.pending[:MAXIMUM_SCHEMA_HEADER])
            if not header:
                # Not yet the header, or never: no more than a header's bound is held.
                self.pending = self.pending[:MAXIMUM_SCHEMA_HEADER]
                return
            start = header.end()
            self.closing = b"\n\\unrestrict " + header["key"] + b"\n\n"
        end = max(start, len(self.pending) - len(self.closing))
        self.schema.update(memoryview(self.pending)[start:end])
        self.pending = self.pending[end:]

    def fingerprint(self) -> str:
        """Return the SHA-256 of the schema, once the whole script has been taken.

        Raises:
            ReleaseError: The script does not have the form `pg_dump` writes.
        """
        closed = self.closing and self.pending == self.closing
        require(closed, "unrecognized schema dump")
        schema = self.schema.copy()
        schema.update(b"\n")
        return schema.hexdigest()


def schema_fingerprint(data: bytes) -> str:
    """Return the fingerprint (D463) of the schema in a whole `pg_dump` script.

    Args:
        data: The complete output of `pg_dump --schema-only`.

    Raises:
        ReleaseError: The script does not have the form `pg_dump` writes.
    """
    dump = SchemaDump()
    dump.update(data)
    return dump.fingerprint()


def atomic_json(path, value):
    atomic_bytes(path, (json.dumps(value, sort_keys=True, indent=2) + '\n').encode())


def atomic_bytes(path, data):
    path = Path(path)
    with tempfile.NamedTemporaryFile(dir=path.parent, prefix='.' + path.name, delete=False) as output:
        temporary = Path(output.name)
        try:
            os.fchmod(output.fileno(), 0o600)
            output.write(data); output.flush(); os.fsync(output.fileno())
            os.replace(temporary, path)
            descriptor = os.open(path.parent, os.O_DIRECTORY)
            try:
                os.fsync(descriptor)
            finally:
                os.close(descriptor)
        finally:
            temporary.unlink(missing_ok=True)


def command(args, *, timeout=120):
    result = subprocess.run(args, env=PROCESS_ENV, stdout=subprocess.PIPE, stderr=subprocess.PIPE, timeout=timeout)
    if result.returncode:
        raise InfrastructureError('operator command failed: ' + Path(args[0]).name)
    require(len(result.stdout) <= 32 * 1024 * 1024, 'operator output limit exceeded')
    return result.stdout


def stream_command(
    args: list[str], receive: Callable[[bytes], object], *, timeout: float, maximum: int
) -> None:
    """Run an operator command and hand over its output in parts, never held whole.

    The command is stopped once its output passes `maximum` bytes, once `timeout`
    seconds have passed, or once `receive` raises.

    Args:
        args: The command and its arguments.
        receive: Takes each part of the output, in order.
        timeout: The seconds within which the command must end.
        maximum: The most bytes of output that the command may write.

    Raises:
        ReleaseError: The output passes `maximum` bytes.
        InfrastructureError: The command failed.
        subprocess.TimeoutExpired: The command did not end within `timeout` seconds.
    """
    deadline = time.monotonic() + timeout
    with subprocess.Popen(
        args,
        env=PROCESS_ENV,
        stdout=subprocess.PIPE,
        stderr=subprocess.DEVNULL,
        bufsize=0,
    ) as process:
        try:
            output, size = process.stdout, 0
            assert output is not None  # The pipe requested above.
            with selectors.DefaultSelector() as readable:
                readable.register(output, selectors.EVENT_READ)
                while True:
                    remaining = deadline - time.monotonic()
                    if remaining <= 0 or not readable.select(remaining):
                        raise subprocess.TimeoutExpired(args, timeout)
                    part = output.read(1024 * 1024)
                    if not part:
                        break
                    size += len(part)
                    require(size <= maximum, "operator output limit exceeded")
                    receive(part)
            status = process.wait(max(0, deadline - time.monotonic()))
        finally:
            process.kill()
    if status:
        raise InfrastructureError("operator command failed: " + Path(args[0]).name)


def database_schema_fingerprint(container: str) -> str:
    """Return the fingerprint (D463) of the schema that a database container dumps.

    The dump is read as a stream, within `MAXIMUM_SCHEMA_DUMP` bytes and
    `SCHEMA_DUMP_SECONDS` seconds. A stopped `docker exec` leaves its `pg_dump`
    running, so `pg_dump` itself waits at most half that time for its table locks.

    Args:
        container: The installation's database container.

    Raises:
        ReleaseError: The dump passes its bound on bytes, or the dump command succeeded
            and its output does not have the form `pg_dump` writes.
        InfrastructureError: The dump command failed.
        subprocess.TimeoutExpired: The dump did not end within its bound on time.
    """
    dump = SchemaDump()
    script = (
        "IFS= read -r PGPASSWORD < /run/secrets/database-owner; export PGPASSWORD; "
        "exec pg_dump -h 127.0.0.1 -U openetrm_owner -d openetrm --schema-only "
        f"--lock-wait-timeout={SCHEMA_DUMP_SECONDS // 2}s"
    )
    stream_command(
        ["docker", "exec", container, "sh", "-c", script],
        dump.update,
        timeout=SCHEMA_DUMP_SECONDS,
        maximum=MAXIMUM_SCHEMA_DUMP,
    )
    return dump.fingerprint()


class InfrastructureError(RuntimeError):
    pass


class HostResourceMismatch(InfrastructureError):
    """The host records a candidate under other limits than the validated rendered ones: the host's doing, not the release's."""


class DeferredDeployment(ReleaseError):
    pass


def require_source(settings: dict[str, Any]) -> None:
    """Refuse settings that do not state a supported release source (D581)."""
    source = settings.get("source")
    require(
        source in {"github", "staged"}
        and isinstance(settings.get("repository"), str)
        and REPOSITORY.fullmatch(settings["repository"]),
        "unsupported release source",
    )
    if source == "github":
        require(
            settings["branch"] == "master" and settings["workflow"] == "ci.yml",
            "unsupported release source",
        )
        require(
            sha256(settings["gh"]) == settings["ghSha256"],
            "installed attestation verifier changed",
        )
    else:
        info = os.lstat(settings["stagedInbox"])
        require(
            stat.S_ISDIR(info.st_mode) and not info.st_mode & 0o022,
            "staged inbox must be a directory only its delivery account writes",
        )


def open_staged(path: Path, message: str) -> int:
    """Open a file the delivery account wrote, refusing anything but a regular file.

    The account owns the inbox, so a name may be a link, a FIFO or a device; the
    open neither follows a link nor waits on a FIFO.
    """
    descriptor = os.open(path, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK)
    if not stat.S_ISREG(os.fstat(descriptor).st_mode):
        os.close(descriptor)
        raise ReleaseError(message)
    return descriptor


def staged_delivery(inbox: str | Path) -> dict[str, Any] | None:
    """The newest staged delivery record, or None while nothing has been delivered."""
    try:
        descriptor = open_staged(
            Path(inbox) / STAGED_HEAD, "invalid staged delivery record"
        )
    except FileNotFoundError:
        return None
    except OSError as error:
        raise ReleaseError("invalid staged delivery record") from error
    with os.fdopen(descriptor, "rb") as source:
        raw = source.read(4097)
    try:
        record = json.loads(raw) if len(raw) <= 4096 else None
    except (ValueError, UnicodeError):
        record = None
    require(
        isinstance(record, dict)
        and set(record) == {"commit", "sha256", "runId"}
        and type(record["runId"]) is int
        and record["runId"] > 0
        and isinstance(record["commit"], str)
        and COMMIT.fullmatch(record["commit"])
        and isinstance(record["sha256"], str)
        and SHA256.fullmatch(record["sha256"]),
        "invalid staged delivery record",
    )
    return record


def copy_staged(source: Path, target: Path, expected: str) -> None:
    """Copy a delivered bundle, bounded, and require the digest its delivery recorded."""
    try:
        descriptor = open_staged(source, "staged bundle is not a regular file")
    except FileNotFoundError as error:
        raise DeferredDeployment("staged delivery replaced") from error
    digest, total = hashlib.sha256(), 0
    with os.fdopen(descriptor, "rb") as bundle, Path(target).open("xb") as output:
        while part := bundle.read(1024 * 1024):
            total += len(part)
            require(total <= MAXIMUM_BUNDLE_BYTES, "download size limit exceeded")
            digest.update(part)
            output.write(part)
    require(digest.hexdigest() == expected, 'staged bundle digest mismatch')


class SafeRedirect(urllib.request.HTTPRedirectHandler):
    def redirect_request(self, request, response, code, message, headers, new_url):
        parsed = urllib.parse.urlsplit(new_url)
        require(parsed.scheme == 'https' and parsed.hostname in {
            'github.com', 'api.github.com', 'release-assets.githubusercontent.com',
            'objects.githubusercontent.com', 'releases.githubusercontent.com'}, 'unexpected download redirect')
        return super().redirect_request(request, response, code, message, headers, new_url)


def download(url, target, maximum):
    opener = urllib.request.build_opener(SafeRedirect())
    request = urllib.request.Request(url, headers={'User-Agent': 'OpenETRM-deployment', 'Accept': 'application/vnd.github+json'})
    with opener.open(request, timeout=60) as response, Path(target).open('xb') as output:
        length = response.headers.get('Content-Length')
        require(length is None or int(length) <= maximum, 'download size limit exceeded')
        total = 0
        while part := response.read(1024 * 1024):
            total += len(part)
            require(total <= maximum, 'download size limit exceeded')
            output.write(part)


def api(repository, suffix):
    with tempfile.TemporaryDirectory(prefix='openetrm-api-') as temporary:
        target = Path(temporary) / 'response'
        download('https://api.github.com/repos/' + repository + '/' + suffix, target, 4 * 1024 * 1024)
        return json.loads(target.read_bytes())


def inspect_container(name):
    return json.loads(command(['docker', 'inspect', name]))[0]


def environment(path):
    values = {}
    for line in Path(path).read_text().splitlines():
        if not line or line.startswith('#'):
            continue
        key, value = line.split('=', 1)
        require(key not in values and re.fullmatch(r'[A-Z_]+', key), 'invalid deployment environment')
        require(not any(char in value for char in '\n\r\x00\'"$`'), 'quoted or executable deployment environment is unsupported')
        values[key] = value
    require(set(values) == {'STATE_ROOT', 'PRIVATE_ROOT', 'API_IMAGE', 'GATEWAY_ADDRESS', 'GATEWAY_PORT', 'DEPLOYMENT_PROJECT', 'DATABASE_CONTAINER', 'API_CONTAINER'}, 'unexpected deployment environment fields')
    return values


def require_environment(values, settings):
    expected = {'STATE_ROOT': settings['applicationStateRoot'], 'PRIVATE_ROOT': settings['privateRoot'],
                'API_CONTAINER': settings['apiContainer'], 'DATABASE_CONTAINER': settings['databaseContainer'],
                'DEPLOYMENT_PROJECT': settings['project'], 'GATEWAY_ADDRESS': settings['gatewayAddress'],
                'GATEWAY_PORT': str(settings['gatewayPort'])}
    require(all(values.get(key) == value for key, value in expected.items()), 'deployment environment drift requires operator review')


def require_rendered(rendered, settings):
    services = rendered['services']; api_service = services['api']
    require(rendered['name'] == settings['project'] and api_service['container_name'] == settings['apiContainer']
            and services['database']['container_name'] == settings['databaseContainer'], 'rendered deployment names mismatch')
    ports = api_service.get('ports', [])
    require(len(ports) == 1 and ports[0]['host_ip'] == settings['gatewayAddress']
            and str(ports[0]['published']) == str(settings['gatewayPort']) and ports[0]['target'] == 8080
            and ports[0]['protocol'] == 'tcp', 'rendered gateway binding mismatch')
    require(set(api_service['networks']) == {'database', 'web_ingress'}
            and rendered['networks']['database']['internal'] and not services['database'].get('ports')
            and not services['collector'].get('ports') and set(services['collector']['networks']) == {'database', 'collection_egress'},
            'rendered network boundary mismatch')
    for name in ['api', 'collector']:
        require(services[name]['read_only'] and set(services[name]['cap_drop']) == {'ALL'}
                and services[name]['tmpfs'] == ['/tmp:size=64m,mode=1777']
                and 'no-new-privileges:true' in services[name]['security_opt'], 'rendered process boundary mismatch')
    mounts = {(item['source'], item['target'], item.get('read_only', False)) for item in api_service['volumes']}
    require(mounts == {(settings['privateRoot'] + '/application', '/run/private', True),
                       (settings['applicationStateRoot'] + '/application', '/var/lib/openetrm', False)}, 'rendered private mounts mismatch')


def api_resources(rendered):
    """The rendered API's explicit memory, processor and process limits, as Docker records them in a container's HostConfig."""
    memory, processors, processes = (str(rendered['services']['api'].get(name)) for name in ['mem_limit', 'cpus', 'pids_limit'])
    require(re.fullmatch(r'[1-9][0-9]*', memory) and re.fullmatch(r'[0-9]+(?:\.[0-9]+)?', processors) and float(processors) > 0
            and re.fullmatch(r'[1-9][0-9]*', processes), 'rendered API resource limits are not explicit')
    return {'Memory': int(memory), 'NanoCpus': round(float(processors) * 10 ** 9), 'PidsLimit': int(processes)}


def resource_flags(resources):
    return ['--memory', str(resources['Memory']), '--cpus', f"{resources['NanoCpus'] / 10 ** 9:g}", '--pids-limit', str(resources['PidsLimit'])]


def resource_differences(actual, resources):
    """The limits a container runs under that differ from the rendered API's: memory and processes exactly, processors to
    a thousandth, since Compose computes NanoCPUs in single precision."""
    host = actual['HostConfig']
    def differs(name):
        value = host.get(name)
        if name == 'NanoCpus':
            return type(value) is not int or abs(value - resources[name]) > 10 ** 6
        return value != resources[name]
    return ', '.join(f'{name} {host.get(name)} (rendered {resources[name]})' for name in resources if differs(name))


def require_resources(actual, resources):
    """A promoted or recovered API runs under the rendered API's limits."""
    differences = resource_differences(actual, resources)
    require(not differences, 'container resource limits differ from the rendered API: ' + differences)


def failure_line(error):
    """A failed run's journal line: only its classification, so provider and database output, cookies and private
    configuration stay private. A host limits mismatch adds the differing limits, which are the installation's own."""
    line = 'DEPLOYMENT_FAILED ' + type(error).__name__
    return line + ': ' + str(error) if isinstance(error, HostResourceMismatch) else line


def require_actual(actual, settings, image):
    # Only owned checks name a check endpoint (docs/ai-assistant.md §5.2, docs/issue-reports.md); a serving API never does.
    require(not any(value.startswith(('OPENETRM_PROVIDER_CHECK_ENDPOINT=', 'OPENETRM_ISSUE_TRACKER_CHECK_ENDPOINT='))
                    for value in actual['Config'].get('Env') or []), 'the serving API names a check endpoint')
    require(actual['Image'] == image and actual['State']['Running'] and actual['Config']['User'] == '1654:1654'
            and actual['HostConfig']['ReadonlyRootfs'], 'serving image/process mismatch')
    require(actual['HostConfig']['PortBindings'] == {'8080/tcp': [{'HostIp': settings['gatewayAddress'], 'HostPort': str(settings['gatewayPort'])}]}
            and set(actual['NetworkSettings']['Networks']) == {settings['databaseNetwork'], settings['ingressNetwork']}, 'serving network/binding mismatch')
    mounts = {(item['Source'], item['Destination'], item['RW']) for item in actual['Mounts'] if item['Type'] == 'bind'}
    require(mounts == {(settings['privateRoot'] + '/application', '/run/private', False),
                       (settings['applicationStateRoot'] + '/application', '/var/lib/openetrm', True)}, 'serving private mounts mismatch')


def fence_rules(table, chain, hook):
    """A live nftables chain's rules, with counters cleared, once its hook line matches."""
    live = command(['nft', 'list', 'chain', 'inet', table, chain]).decode()
    require(hook in live, 'live ' + table + ' fence priority mismatch')
    rules = []
    for line in live.splitlines():
        line = line.strip()
        if line in {'table inet ' + table + ' {', 'chain ' + chain + ' {', '}', hook}:
            continue
        if line:
            rules.append(re.sub(r'counter packets [0-9]+ bytes [0-9]+', 'counter', line))
    return rules


def egress_fence(settings):
    """The page assistant's egress fence (docs/hosted-pilot.md): its persisted file unchanged, its recorded rules live, and the
    bridge they name still the ingress network's, which a recreated network changes. None records an installation without one."""
    guard = settings['egressGuard']
    if guard is None:
        return
    require(sha256(guard['file']) == guard['sha256'], 'persisted egress fence changed')
    network = json.loads(command(['docker', 'network', 'inspect', settings['ingressNetwork']]))[0]
    bridge = (network.get('Options') or {}).get('com.docker.network.bridge.name') or 'br-' + network['Id'][:12]
    require(guard['bridge'] == bridge, 'egress fence names another bridge than the ingress network')
    require(fence_rules('openetrm_egress', 'api_egress', 'type filter hook forward priority -200; policy accept;') == guard['rules'],
            'live egress fence changed')


def write_environment(path, values):
    atomic_bytes(Path(path), ''.join(key + '=' + value + '\n' for key, value in values.items()).encode())


def http_checks(origin, *, port=None, certificate=None):
    for route, expected in [('/auth', '200'), ('/api/bootstrap', '401')]:
        args = ['curl', '--max-time', '10', '--silent', '--show-error', '--dump-header', '-', '--output', '/dev/null']
        if certificate is not None:
            args += ['--cacert', str(certificate)]
        if port is not None:
            authority = urllib.parse.urlsplit(origin).netloc
            args += ['--header', 'Host: ' + authority, '--header', 'X-Forwarded-Proto: https']
            url = 'http://127.0.0.1:' + str(port) + route
        else:
            url = origin + route
        headers = command([*args, url], timeout=15).decode().lower()
        require(re.search(r'^http/[^ ]+ ' + expected + r'\b', headers, re.MULTILINE)
                and 'no-store' in headers and 'referrer-policy: same-origin' in headers, 'application HTTP readiness failed')
        if route == '/auth':
            require('secure;' in headers and 'httponly' in headers, 'secure sign-in cookie missing')


class Deployment:
    def __init__(self, settings):
        self.settings = settings
        self.state_root = Path(settings['stateDirectory'])
        self.state_path = self.state_root / 'state.json'
        self.state = json.loads(self.state_path.read_text()) if self.state_path.exists() else {'phase': 'idle', 'quarantined': []}
        self.compose = ['docker', 'compose', '--env-file', settings['environmentFile'], '-f', settings['composeFile']]
        self.candidate_id = None
        self.candidate_file = self.state_root / 'candidate-host.json'

    def save(self, phase, **values):
        self.state.update(values, phase=phase)
        atomic_json(self.state_path, self.state)

    def baseline(self) -> dict:
        """Return the installation's initialization record once it matches the baseline.

        Raises:
            ReleaseError: The installed files, fences, database identity or schema
                differ from the operator's recorded baseline.
        """
        s = self.settings
        require(
            sha256(s["composeFile"]) == s["composeSha256"],
            "installed Compose changed; operator review required",
        )
        host_file = Path(s["privateRoot"]) / "application/host.json"
        require(
            sha256(host_file) == s["hostConfigurationSha256"],
            "host configuration changed; operator review required",
        )
        require(
            json.loads(host_file.read_text())["publicOrigin"] == s["publicOrigin"],
            "host origin mismatch",
        )
        guard = s["ingressGuard"]
        if guard is None:
            require(
                ipaddress.ip_address(s["gatewayAddress"]).is_loopback,
                "non-loopback gateway requires an ingress fence",
            )
        else:
            require(
                sha256(guard["file"]) == guard["sha256"],
                "persistent ingress fence changed",
            )
            require(
                fence_rules(
                    "openetrm_ingress",
                    "public_ingress",
                    "type filter hook prerouting priority -200; policy accept;",
                )
                == guard["rules"],
                "live ingress fence changed",
            )
        egress_fence(s)
        baseline = json.loads(Path(s["initializationFile"]).read_text())
        require(baseline["phase"] == "completed", "initialization is incomplete")
        sql = "SELECT system_identifier FROM pg_control_system(); SHOW track_commit_timestamp; SHOW timezone;"
        private_sql = 'IFS= read -r PGPASSWORD < /run/secrets/database-owner; export PGPASSWORD; exec psql -X -h 127.0.0.1 -U openetrm_owner -d openetrm -qAt -v ON_ERROR_STOP=1 -c "$1"'
        info = (
            command(
                [
                    "docker",
                    "exec",
                    s["databaseContainer"],
                    "sh",
                    "-c",
                    private_sql,
                    "operator",
                    sql,
                ]
            )
            .decode()
            .splitlines()
        )
        require(
            info == [baseline["database"]["systemIdentifier"], "on", "UTC"],
            "database identity or numerical context changed",
        )
        require(
            database_schema_fingerprint(s["databaseContainer"]) == s["schemaSha256"],
            "database schema drift requires operator review",
        )
        return baseline

    def clean_candidate(self):
        if self.candidate_id:
            require(re.fullmatch(r'[a-f0-9]{64}', self.candidate_id), 'candidate requires an exact container ID')
            present = command(['docker', 'ps', '-aq', '--no-trunc', '--filter', 'id=' + self.candidate_id]).decode().split()
            require(present in [[], [self.candidate_id]], 'candidate identity mismatch')
            if present:
                actual = inspect_container(self.candidate_id)
                require(actual['Config']['Labels'].get('io.openetrm.deployment-candidate') == self.state.get('targetCommit'), 'foreign candidate container')
                command(['docker', 'rm', '-f', self.candidate_id])
            self.candidate_id = None
            self.save(self.state.get('phase', 'idle'), candidateId=None)
        self.candidate_file.unlink(missing_ok=True)

    def candidate(self, image, values, origin, resources):
        s = self.settings
        gateway = json.loads(command(['docker', 'network', 'inspect', s['ingressNetwork']]))[0]['IPAM']['Config'][0]['Gateway']
        host = json.loads((Path(values['PRIVATE_ROOT']) / 'application/host.json').read_text())
        host['trustedProxyNetwork'] = gateway + '/32'
        atomic_json(self.candidate_file, host)
        os.chown(self.candidate_file, 1654, 1654)
        args = ['docker', 'create', '--name', s['apiContainer'] + '-candidate', '--label',
                'io.openetrm.deployment-candidate=' + self.state['targetCommit'], '--read-only', '--cap-drop', 'ALL',
                '--security-opt', 'no-new-privileges:true', *resource_flags(resources),
                '--network', 'name=' + s['ingressNetwork'] + ',gw-priority=1', '--network', s['databaseNetwork'],
                '--publish', '127.0.0.1:' + str(s['candidatePort']) + ':8080', '--tmpfs', '/tmp:size=64m,mode=1777',
                '--volume', values['PRIVATE_ROOT'] + '/application:/run/private:ro',
                '--volume', values['STATE_ROOT'] + '/application:/var/lib/openetrm',
                '--volume', str(self.candidate_file) + ':/run/private/host.json:ro',
                '--env', 'OPENETRM_HOSTED_CONFIG=/run/private/host.json', image]
        self.candidate_id = command(args).decode().strip()
        require(re.fullmatch(r'[a-f0-9]{64}', self.candidate_id), 'invalid created candidate identity')
        self.save('preflight', candidateId=self.candidate_id)
        # The rendered limits are already valid, so a candidate recorded under others points at the host, not the release:
        # back off rather than quarantine the head.
        if differences := resource_differences(inspect_container(self.candidate_id), resources):
            raise HostResourceMismatch('the host records the candidate under other limits than the rendered API: ' + differences)
        command(['docker', 'start', self.candidate_id])
        for attempt in range(15):
            try:
                http_checks(origin, port=s['candidatePort'])
                return
            except (ReleaseError, InfrastructureError):
                require(inspect_container(self.candidate_id)['State']['Running'], 'candidate exited during startup')
                if attempt == 14:
                    raise
                time.sleep(2)

    def prune_images(self):
        keep = {self.state.get('activeImage'), self.state.get('previousImageId')}
        remaining = []
        for item in self.state.get('ownedImages', []):
            if item['image'] in keep:
                remaining.append(item)
                continue
            actual = json.loads(command(['docker', 'image', 'inspect', item['image']]))[0]
            labels = actual['Config'].get('Labels', {})
            require(actual['Id'] == item['image'] and labels.get('org.opencontainers.image.revision') == item['commit']
                    and labels.get('org.opencontainers.image.source') == 'https://github.com/' + self.settings['repository'],
                    'image retention ownership mismatch')
            if command(['docker', 'ps', '-aq', '--no-trunc', '--filter', 'ancestor=' + item['image']]).strip():
                remaining.append(item)
                continue
            command(['docker', 'image', 'rm', '--no-prune', item['image']])
        self.save(self.state.get('phase', 'idle'), ownedImages=remaining)

    def source_head(self) -> str | None:
        """The commit the release source offers now, or None while it offers none."""
        s = self.settings
        if s["source"] == "staged":
            record = staged_delivery(s["stagedInbox"])
            return record["commit"] if record else None
        commit = api(s["repository"], "commits/" + s["branch"])["sha"]
        require(COMMIT.fullmatch(commit), "invalid branch head")
        return commit

    def github_release(self, commit: str) -> dict[str, Any] | None:
        """The commit's release assets once its master push run succeeded, or None while waiting."""
        s = self.settings
        try:
            release = api(s["repository"], "releases/tags/deploy-" + commit)
        except urllib.error.HTTPError as error:
            if error.code == 404:
                print("DEPLOYMENT_WAITING_FOR_RELEASE")
                return None
            raise
        require(
            not release["draft"]
            and not release["prerelease"]
            and release["tag_name"] == "deploy-" + commit,
            "release is not deployable",
        )
        runs = api(
            s["repository"],
            "actions/workflows/"
            + s["workflow"]
            + "/runs?"
            + urllib.parse.urlencode(
                {
                    "branch": s["branch"],
                    "event": "push",
                    "head_sha": commit,
                    "status": "completed",
                    "per_page": 20,
                }
            ),
        )["workflow_runs"]
        runs = [
            run
            for run in runs
            if admitted_run(run, s["repository"], s["branch"], s["workflow"], commit)
        ]
        if not runs:
            print("DEPLOYMENT_WAITING_FOR_SUCCESSFUL_CI")
            return None
        assets = {asset["name"]: asset for asset in release["assets"]}
        require(
            len(assets) == len(release["assets"])
            and set(assets) == {BUNDLE_NAME, ATTESTATION_NAME},
            "release assets mismatch",
        )
        run = max(runs, key=lambda value: (value["id"], value["run_attempt"]))
        self.save(
            "preparing",
            targetCommit=commit,
            runId=run["id"],
            runAttempt=run["run_attempt"],
        )
        return assets

    def github_bundle(
        self, commit: str, assets: dict[str, Any], directory: Path, extracted: Path
    ) -> tuple[dict[str, Any], dict[str, Any]]:
        """Download the release, verify its attestation and successful run, and unpack it."""
        s = self.settings
        for name, maximum in [
            (BUNDLE_NAME, MAXIMUM_BUNDLE_BYTES),
            (ATTESTATION_NAME, 4 * 1024**2),
        ]:
            asset = assets[name]
            url = asset["browser_download_url"]
            require(
                url
                == "https://github.com/"
                + s["repository"]
                + "/releases/download/deploy-"
                + commit
                + "/"
                + name
                and 0 < asset["size"] <= maximum,
                "unexpected release asset",
            )
            download(url, directory / name, maximum)
        verified = json.loads(
            command(
                attestation_command(
                    s["gh"],
                    directory / BUNDLE_NAME,
                    directory / ATTESTATION_NAME,
                    s["repository"],
                    s["branch"],
                    s["workflow"],
                    commit,
                ),
                timeout=180,
            )
        )
        manifest = unpack(
            directory / BUNDLE_NAME, extracted, s["repository"], commit, None, None
        )
        run = api(
            s["repository"],
            "actions/runs/"
            + str(manifest["runId"])
            + "/attempts/"
            + str(manifest["runAttempt"]),
        )
        require(
            admitted_run(run, s["repository"], s["branch"], s["workflow"], commit)
            and run["id"] == manifest["runId"]
            and run["run_attempt"] == manifest["runAttempt"],
            "release CI attempt is not successful",
        )
        expected_invocation = (
            "https://github.com/"
            + s["repository"]
            + "/actions/runs/"
            + str(run["id"])
            + "/attempts/"
            + str(run["run_attempt"])
        )
        require(
            any(
                item["verificationResult"]["statement"]["predicate"]["runDetails"][
                    "metadata"
                ]["invocationId"]
                == expected_invocation
                for item in verified
            ),
            "attestation invocation mismatch",
        )
        return manifest, run

    def staged_bundle(
        self, commit: str, directory: Path, extracted: Path
    ) -> dict[str, Any]:
        """Copy the delivered bundle, require its recorded digest and unpack it."""
        s = self.settings
        record = staged_delivery(s["stagedInbox"])
        if record is None or record["commit"] != commit:
            raise DeferredDeployment("staged delivery replaced")
        # Bundles are kept under their digest, so a later delivery never
        # replaces the bytes of the one being read.
        copy_staged(
            Path(s["stagedInbox"]) / (record["sha256"] + ".tar.gz"),
            directory / BUNDLE_NAME,
            record["sha256"],
        )
        return unpack(
            directory / BUNDLE_NAME,
            extracted,
            s["repository"],
            commit,
            record["runId"],
            None,
        )

    def run(self) -> None:
        """Deploy the source's newest release once it passes every release check."""
        s = self.settings
        # An interrupted preflight cannot have changed the serving image. Its owned candidate is disposable.
        if self.state.get('phase') in {'preparing', 'preflight'}:
            owned = command(['docker', 'ps', '-aq', '--no-trunc', '--filter', 'name=^/' + s['apiContainer'] + '-candidate$']).decode().split()
            require(len(owned) <= 1, 'candidate inventory mismatch')
            if owned:
                self.candidate_id = owned[0]
                self.clean_candidate()
            self.candidate_file.unlink(missing_ok=True)
        commit = self.source_head()
        if commit is None:
            print('DEPLOYMENT_WAITING_FOR_RELEASE')
            return
        action = next_action(self.state, commit)
        if self.state.get('targetCommit') == commit and time.time() < self.state.get('retryAfter', 0):
            print('DEPLOYMENT_BACKOFF'); return
        if action != 'discover':
            print('DEPLOYMENT_' + action.upper())
            return
        if s['source'] == 'github':
            assets = self.github_release(commit)
            if assets is None:
                return
        else:
            self.save('preparing', targetCommit=commit)
        try:
            with tempfile.TemporaryDirectory(prefix='candidate-', dir=self.state_root) as temporary:
                directory = Path(temporary)
                extracted = directory / 'release'
                if s['source'] == 'github':
                    manifest, run = self.github_bundle(commit, assets, directory, extracted)
                else:
                    manifest = self.staged_bundle(commit, directory, extracted)
                    run = {'id': manifest['runId'], 'run_attempt': manifest['runAttempt']}
                self.save('preparing', runId=run['id'], runAttempt=run['run_attempt'])
                baseline = self.baseline()
                require_baseline(manifest, baseline['migrations'], s['composeSha256'])
                values = environment(s['environmentFile'])
                require_environment(values, s)
                rendered = json.loads(command([*self.compose, '--profile', 'collection', 'config', '--format', 'json']))
                require_rendered(rendered, s)
                resources = api_resources(rendered)
                before = {name: inspect_container(name) for name in [s['apiContainer'], s['databaseContainer']]}
                require_actual(before[s['apiContainer']], s, before[s['apiContainer']]['Image'])
                collectors = command(['docker', 'ps', '-q', '--filter', 'label=com.docker.compose.project=' + values['DEPLOYMENT_PROJECT'], '--filter', 'label=com.docker.compose.service=collector']).strip()
                if collectors:
                    raise DeferredDeployment('collection is active')
                try:
                    http_checks(s['publicOrigin'], certificate=s.get('tlsCertificate'))
                except ReleaseError as error:
                    raise InfrastructureError('current public readiness unavailable') from error
                self.prune_images()
                if len(self.state.get('ownedImages', [])) >= 3:
                    raise InfrastructureError('owned image retention is blocked')
                inspect_image(extracted / 'image.tar', manifest['imageTag'], manifest['imageConfigSha256'], s['repository'], commit)
                command(['docker', 'load', '--input', str(extracted / 'image.tar')], timeout=180)
                loaded = json.loads(command(['docker', 'image', 'inspect', manifest['imageTag']]))[0]
                image = loaded['Id']; require(re.fullmatch(r'sha256:[a-f0-9]{64}', image), 'invalid loaded image identity')
                # Bind the immutable daemon image ID to the configuration digest in the attested save archive.
                command(['docker', 'save', '-o', str(directory / 'loaded-image.tar'), manifest['imageTag']], timeout=180)
                inspect_image(directory / 'loaded-image.tar', manifest['imageTag'], manifest['imageConfigSha256'], s['repository'], commit)
                require(json.loads(command(['docker', 'image', 'inspect', manifest['imageTag']]))[0]['Id'] == image, 'loaded image tag changed')
                owned = [item for item in self.state.get('ownedImages', []) if item['image'] != image]
                self.save('preparing', ownedImages=[*owned, {'commit': commit, 'image': image}])
                self.candidate(image, values, s['publicOrigin'], resources)
                try:
                    superseded = self.source_head() != commit
                except ReleaseError:
                    superseded = True
                if superseded:
                    self.save('idle'); self.clean_candidate(); print('DEPLOYMENT_SUPERSEDED'); return
                self.baseline()
                self.save('switching', previousImage=values['API_IMAGE'], previousImageId=before[s['apiContainer']]['Image'], previousCommit=self.state.get('activeCommit'), targetImage=image)
                self.clean_candidate()
                values['API_IMAGE'] = image
                write_environment(s['environmentFile'], values)
                command([*self.compose, 'up', '-d', '--no-deps', '--pull', 'never', 'api'], timeout=90)
                self.save('checking')
                for attempt in range(15):
                    try:
                        actual = inspect_container(s['apiContainer'])
                        require_actual(actual, s, image)
                        require_resources(actual, resources)
                        http_checks(s['publicOrigin'], certificate=s.get('tlsCertificate'))
                        break
                    except (ReleaseError, InfrastructureError):
                        if attempt == 14:
                            raise
                        time.sleep(2)
                after = inspect_container(s['databaseContainer']); previous = before[s['databaseContainer']]
                require(after['Id'] == previous['Id'] and after['State']['StartedAt'] == previous['State']['StartedAt'], 'database restarted unexpectedly')
                self.save('idle', activeCommit=commit, activeImage=image, activeRunId=run['id'], activeSource=s['source'], candidateId=None, retryAfter=0, failureCount=0)
                try:
                    self.prune_images()
                except (ReleaseError, InfrastructureError):
                    print('DEPLOYMENT_RETENTION_DEFERRED')
                print('DEPLOYMENT_SUCCEEDED ' + commit)
        except DeferredDeployment:
            self.clean_candidate(); self.save('idle'); print('DEPLOYMENT_DEFERRED'); return
        except (InfrastructureError, urllib.error.URLError, TimeoutError, subprocess.SubprocessError):
            blocked = self.state.get('phase') in {'switching', 'checking'}
            count = min(self.state.get('failureCount', 0) + 1, 7)
            self.save('blocked' if blocked else 'idle', failureCount=count, retryAfter=time.time() + min(3600, 60 * 2 ** count))
            self.clean_candidate()
            raise
        except Exception:
            blocked = self.state.get('phase') in {'switching', 'checking'}
            self.save('blocked' if blocked else 'idle', quarantined=list(dict.fromkeys([*self.state.get('quarantined', []), commit]))[-32:])
            self.clean_candidate()
            raise

    def recover(self):
        require(self.state.get('phase') in {'blocked', 'switching', 'checking'}, 'there is no interrupted switch to recover')
        self.baseline()
        if self.state.get('candidateId'):
            self.candidate_id = self.state['candidateId']; self.clean_candidate()
        actual = inspect_container(self.settings['apiContainer'])
        require_actual(actual, self.settings, actual['Image'])
        values = environment(self.settings['environmentFile'])
        require_environment(values, self.settings)
        http_checks(self.settings['publicOrigin'], certificate=self.settings.get('tlsCertificate'))
        if actual['Image'] == self.state['targetImage']:
            require(values['API_IMAGE'] == self.state['targetImage'], 'serving image and environment disagree')
            # Recording the new image as active needs promotion's limits check too; the previous image may run under earlier ones.
            rendered = json.loads(command([*self.compose, '--profile', 'collection', 'config', '--format', 'json']))
            require_rendered(rendered, self.settings)
            require_resources(actual, api_resources(rendered))
            self.save('idle', activeCommit=self.state['targetCommit'], activeImage=self.state['targetImage'], retryAfter=0)
        elif actual['Image'] == self.state['previousImageId']:
            values['API_IMAGE'] = self.state['previousImage']
            write_environment(self.settings['environmentFile'], values)
            self.save('idle', activeCommit=self.state['previousCommit'], activeImage=self.state['previousImageId'],
                      quarantined=list(dict.fromkeys([*self.state.get('quarantined', []), self.state['targetCommit']])), retryAfter=0)
        else:
            raise ReleaseError('unexpected serving image; manual reconciliation required')
        print('DEPLOYMENT_RECOVERED')


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--config', type=Path, required=True)
    parser.add_argument('--recover', action='store_true', help='Explicitly reconcile a diagnosed interrupted switch; does not roll back financial data.')
    args = parser.parse_args()
    require(os.geteuid() == 0, 'installed deployment requires the operator account')
    settings = json.loads(args.config.read_text())
    require_source(settings)
    require(args.config.stat().st_uid == 0 and args.config.stat().st_mode & 0o077 == 0, 'operator settings must be root-private')
    root = Path(settings['stateDirectory'])
    require(root.is_dir() and root.stat().st_uid == 0 and root.stat().st_mode & 0o077 == 0, 'operator state must be root-private')
    with (root / 'operation.lock').open('a') as lock:
        try:
            fcntl.flock(lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
        except BlockingIOError:
            print('DEPLOYMENT_BUSY'); return
        deployment = Deployment(settings)
        deployment.recover() if args.recover else deployment.run()


if __name__ == '__main__':
    try:
        main()
    except Exception as error:
        print(failure_line(error))
        raise SystemExit(1)
