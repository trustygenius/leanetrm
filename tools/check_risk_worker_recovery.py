"""Exercise worker polling failures against an owned stock PostgreSQL cluster."""

import argparse
import json
import os
import re
import shlex
import shutil
import signal
import socket
import subprocess
import tempfile
import threading
import time
from collections.abc import Callable
from contextlib import suppress
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
GATE = 73649102


class PollProbe:
    """Own a synthetic queue, its PostgreSQL server and worker processes."""

    def __init__(self, directory: Path, pg_bin: Path, dotnet: Path) -> None:
        """Retain explicit paths without starting any process."""
        self.directory = directory
        self.pg_bin = pg_bin
        self.dotnet = dotnet
        self.environment = {
            k: v for k, v in os.environ.items() if not k.startswith("PG")
        }
        self.workers: list[tuple[subprocess.Popen[str], Path]] = []
        self.gates: list[subprocess.Popen[str]] = []
        self.psql = [
            str(pg_bin / "psql"),
            "-X",
            "-qAt",
            "-v",
            "ON_ERROR_STOP=1",
            "-h",
            str(directory),
            "-p",
            "55439",
            "-U",
            "preview_owner",
            "postgres",
        ]

    def query(self, sql: str) -> str:
        """Execute fixture-owner SQL only on this probe's private socket."""
        result = subprocess.run(
            self.psql,
            input=sql,
            text=True,
            capture_output=True,
            check=True,
            timeout=15,
            env=self.environment,
            cwd=ROOT,
        )
        return result.stdout.strip()

    def wait(
        self, condition: Callable[[], bool], label: str, timeout: float = 8
    ) -> None:
        """Wait within a fixed bound for an independently observed outcome."""
        deadline = time.monotonic() + timeout
        while not condition():
            if time.monotonic() >= deadline:
                raise AssertionError(label)
            time.sleep(0.03)

    def worker(
        self,
        mode: str = "serve",
        *,
        managed: bool = False,
        command_timeout: int = 1,
        socket_directory: Path | None = None,
    ) -> tuple[subprocess.Popen[str], Path]:
        """Start the actual worker entry point using explicit synthetic settings."""
        number = len(self.workers)
        connection = self.directory / f"worker-{number}.connection"
        connection.write_text(
            f"Host={socket_directory or self.directory};Port=55439;Database=postgres;"
            "Username=synthetic_poll_worker;SSL Mode=Disable;GSS Encryption Mode=Disable;"
            f"Timeout=1;Command Timeout={command_timeout};Maximum Pool Size=1;"
            f"Application Name=synthetic_poll_{number}"
        )
        connection.chmod(0o600)
        config = self.directory / f"worker-{number}.json"
        config.write_text(
            json.dumps(
                {
                    "connectionFile": str(connection),
                    "leaseSeconds": 15,
                    "pollSeconds": 1,
                    "timeoutSeconds": 5,
                }
            )
        )
        config.chmod(0o600)
        environment = {
            k: v
            for k, v in self.environment.items()
            if k not in ("OPENETRM_TASK_ID", "OPENETRM_NODE_ID", "OPENETRM_TASK_SLOT")
        }
        environment["OPENETRM_RISK_WORKER_CONFIG"] = str(config)
        if managed:
            environment.update(
                OPENETRM_TASK_ID="synthetic-task",
                OPENETRM_NODE_ID="synthetic-node",
                OPENETRM_TASK_SLOT="1",
            )
        log = self.directory / f"worker-{number}.log"
        with log.open("w") as output:
            process = subprocess.Popen(
                [
                    str(self.dotnet),
                    str(ROOT / "src/OpenEtrm.Api/bin/Debug/net10.0/OpenEtrm.Api.dll"),
                    "--risk-worker",
                    mode,
                ],
                cwd=ROOT,
                env=environment,
                stdout=output,
                stderr=subprocess.STDOUT,
                text=True,
            )
        self.workers.append((process, log))
        return process, log

    def hold_gate(self) -> None:
        """Hold the queue's admission barrier in a separately owned connection."""
        process = subprocess.Popen(
            self.psql,
            stdin=subprocess.PIPE,
            stdout=subprocess.DEVNULL,
            stderr=subprocess.DEVNULL,
            text=True,
            env=self.environment,
            cwd=ROOT,
        )
        assert process.stdin is not None
        process.stdin.write(
            "SET application_name='synthetic_poll_gate';BEGIN;"
            f"SELECT pg_advisory_xact_lock({GATE});SELECT pg_sleep(30);ROLLBACK;"
        )
        process.stdin.close()
        self.gates.append(process)
        self.wait(
            lambda: (
                self.query(
                    "SELECT EXISTS(SELECT FROM pg_stat_activity WHERE "
                    "application_name='synthetic_poll_gate' AND wait_event='PgSleep')"
                )
                == "t"
            ),
            "The owned admission gate did not become ready",
        )

    def release_gate(self) -> None:
        """Release only the blocker owned by this private cluster."""
        self.query(
            "SELECT pg_terminate_backend(pid) FROM pg_stat_activity "
            "WHERE application_name='synthetic_poll_gate'"
        )
        for process in self.gates:
            process.wait(timeout=5)
        self.gates.clear()

    def wait_for_blocked_claim(self) -> None:
        """Observe a pre-commit SELECT rather than race a visible commit reply."""
        self.wait(
            lambda: (
                self.query(
                    "SELECT EXISTS(SELECT FROM pg_stat_activity WHERE "
                    "usename='synthetic_poll_worker' AND wait_event='advisory')"
                )
                == "t"
            ),
            "The worker did not enter the blocked claim",
        )

    def stop(self, process: subprocess.Popen[str]) -> int:
        """Request cooperative worker shutdown and return its actual exit code."""
        if process.poll() is None:
            process.send_signal(signal.SIGTERM)
        return process.wait(timeout=6)

    def close(self) -> None:
        """Confirm that all owned worker processes stopped before server teardown."""
        self.release_gate()
        for process, _ in self.workers:
            if process.poll() is None:
                try:
                    self.stop(process)
                except subprocess.TimeoutExpired:
                    process.kill()
                    process.wait(timeout=5)


class LostCommitReply:
    """Forward PostgreSQL traffic while withholding one real COMMIT response."""

    def __init__(self, probe: PollProbe) -> None:
        """Create a private socket proxy for one owned worker connection."""
        self.directory = probe.directory / f"proxy-{len(probe.workers)}"
        self.directory.mkdir(mode=0o700)
        self.backend = str(probe.directory / ".s.PGSQL.55439")
        self.committing = threading.Event()
        self.stopping = threading.Event()
        self.lock = threading.Lock()
        self.connections: list[socket.socket] = []
        self.threads: list[threading.Thread] = []
        self.listener = socket.socket(socket.AF_UNIX, socket.SOCK_STREAM)
        self.listener.bind(str(self.directory / ".s.PGSQL.55439"))
        self.listener.listen()
        self.listener.settimeout(0.1)
        self.acceptor = threading.Thread(target=self._accept, daemon=True)
        self.acceptor.start()

    def _accept(self) -> None:
        """Accept only connections made to the probe's unique local socket."""
        while not self.stopping.is_set():
            try:
                client, _ = self.listener.accept()
            except TimeoutError:
                continue
            except OSError:
                return
            thread = threading.Thread(target=self._forward, args=(client,), daemon=True)
            self.threads.append(thread)
            thread.start()

    def _forward(self, client: socket.socket) -> None:
        """Drop the first commit acknowledgement after its command reaches PostgreSQL."""
        backend = socket.socket(socket.AF_UNIX, socket.SOCK_STREAM)
        backend.connect(self.backend)
        client.settimeout(0.1)
        backend.settimeout(0.1)
        with self.lock:
            self.connections.extend((client, backend))
        drop = threading.Event()

        def send() -> None:
            """Relay client bytes and identify the commit's outcome boundary."""
            trailing = b""
            try:
                while not self.stopping.is_set():
                    try:
                        data = client.recv(65536)
                    except TimeoutError:
                        continue
                    if not data:
                        break
                    observed = trailing + data
                    trailing = observed[-16:]
                    if re.search(rb"\bCOMMIT\b", observed):
                        with self.lock:
                            if not self.committing.is_set():
                                drop.set()
                                self.committing.set()
                    backend.sendall(data)
            except OSError:
                pass
            finally:
                with suppress(OSError):
                    backend.shutdown(socket.SHUT_WR)

        sender = threading.Thread(target=send, daemon=True)
        sender.start()
        try:
            while not self.stopping.is_set():
                try:
                    data = backend.recv(65536)
                except TimeoutError:
                    continue
                if not data:
                    break
                if not drop.is_set():
                    client.sendall(data)
        except OSError:
            pass
        finally:
            for connection in (client, backend):
                with suppress(OSError):
                    connection.shutdown(socket.SHUT_RDWR)
                connection.close()
            sender.join(timeout=2)
            assert not sender.is_alive(), "Owned proxy sender did not stop"

    def close(self) -> None:
        """Confirm every owned proxy thread stops before its files are removed."""
        self.stopping.set()
        self.listener.close()
        with self.lock:
            for connection in self.connections:
                with suppress(OSError):
                    connection.shutdown(socket.SHUT_RDWR)
        self.acceptor.join(timeout=2)
        assert not self.acceptor.is_alive(), "Owned proxy listener did not stop"
        for thread in self.threads:
            thread.join(timeout=2)
            assert not thread.is_alive(), "Owned PostgreSQL proxy did not stop"


def checks(probe: PollProbe) -> None:
    """Prove recovery, cancellation and refusal using real database observations."""
    for managed in (False, True):
        probe.query("UPDATE public.poll_probe SET receipts=0,mode='idle'")
        probe.hold_gate()
        process, log = probe.worker(managed=managed)
        probe.wait(
            lambda: process.poll() is not None or "RISK_CLAIM_RETRY" in log.read_text(),
            "The worker neither reported a bounded retry nor exited after its claim timeout",
        )
        assert process.poll() is None, (
            "A claim timeout terminated the worker:\n" + log.read_text()
        )
        assert probe.query("SELECT receipts FROM public.poll_probe") == "0", (
            "A timed-out claim committed"
        )
        probe.release_gate()
        probe.wait(
            lambda: probe.query("SELECT receipts>0 FROM public.poll_probe") == "t",
            "The same worker did not resume polling after the barrier was released",
        )
        probe.hold_gate()
        probe.wait_for_blocked_claim()
        assert probe.stop(process) == 0, log.read_text()
        probe.release_gate()
        print(
            f"PASS {'managed' if managed else 'standalone'} claim timeout rolls back and polling recovers",
            flush=True,
        )

    probe.hold_gate()
    process, log = probe.worker(command_timeout=5)
    probe.wait_for_blocked_claim()
    assert probe.stop(process) == 0, log.read_text()
    probe.release_gate()
    print("PASS SIGTERM stops a blocked claim cleanly", flush=True)

    probe.hold_gate()
    process, log = probe.worker("once")
    assert process.wait(timeout=8) != 0, "A timed-out one-shot poll reported success"
    assert "RISK_CLAIM_RETRY" not in log.read_text(), "A one-shot poll was retried"
    probe.release_gate()
    print("PASS one-shot claim failure remains a failure", flush=True)

    probe.query("UPDATE public.poll_probe SET mode='denied'")
    process, log = probe.worker()
    assert process.wait(timeout=8) != 0, "A permission failure was hidden"
    assert "RISK_CLAIM_RETRY" not in log.read_text(), "A permission failure was retried"
    print("PASS claim permission errors are fatal rather than retried", flush=True)

    for managed in (False, True):
        probe.query("UPDATE public.poll_probe SET mode='receipt',receipts=0,finished=0")
        process, log = probe.worker("once", managed=managed)
        assert process.wait(timeout=8) == 0, log.read_text()
        assert (
            probe.query("SELECT receipts=1 AND finished=1 FROM public.poll_probe")
            == "t"
        )
        assert "RISK_JOB " in log.read_text() and " failed" in log.read_text()
        print(
            f"PASS {'managed' if managed else 'standalone'} acknowledged claim releases the sole pooled connection before execution refusal",
            flush=True,
        )

    for stop_after_commit in (False, True):
        probe.query("UPDATE public.poll_probe SET mode='receipt',receipts=0,finished=0")
        proxy = LostCommitReply(probe)
        try:
            process, log = probe.worker(managed=True, socket_directory=proxy.directory)
            probe.wait(
                lambda: (
                    proxy.committing.is_set()
                    and probe.query("SELECT receipts=1 FROM public.poll_probe") == "t"
                ),
                "The owned proxy did not observe an actually committed managed claim",
            )
            if stop_after_commit:
                process.send_signal(signal.SIGTERM)
            assert process.wait(timeout=8) != 0, (
                "An unconfirmed claim commit reported success"
            )
            output = log.read_text()
            assert "RISK_CLAIM_COMMIT_UNCERTAIN" in output, output
            assert "RISK_CLAIM_RETRY" not in output and "RISK_JOB " not in output, (
                output
            )
            assert probe.query("SELECT receipts FROM public.poll_probe") == "1"
            assert probe.query("SELECT finished FROM public.poll_probe") == "0"
        finally:
            proxy.close()
        print(
            "PASS committed claim with lost reply exits without retry or publication"
            + (", including SIGTERM during COMMIT" if stop_after_commit else ""),
            flush=True,
        )


def main() -> None:
    """Allocate and remove only this invocation's PostgreSQL and worker resources."""
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--pg-bin", type=Path, required=True)
    parser.add_argument("--dotnet", type=Path, required=True)
    parser.add_argument("--no-build", action="store_true")
    args = parser.parse_args()
    pg_bin, dotnet = args.pg_bin.resolve(), args.dotnet.resolve()
    if not args.no_build:
        for command in (
            [
                str(dotnet),
                "restore",
                "src/OpenEtrm.Api/OpenEtrm.Api.csproj",
                "--locked-mode",
            ],
            [
                str(dotnet),
                "build",
                "src/OpenEtrm.Api/OpenEtrm.Api.csproj",
                "--no-restore",
            ],
        ):
            subprocess.run(command, cwd=ROOT, check=True, timeout=180)
    directory = Path(tempfile.mkdtemp(prefix="oetrm-poll-", dir="/tmp")).resolve()
    probe = PollProbe(directory, pg_bin, dotnet)
    started = False
    try:
        subprocess.run(
            [
                str(pg_bin / "initdb"),
                "-D",
                str(directory / "data"),
                "--auth-local=trust",
                "--auth-host=reject",
                "--locale=C",
                "--encoding=UTF8",
                "--username=preview_owner",
            ],
            cwd=ROOT,
            env=probe.environment,
            check=True,
            capture_output=True,
            timeout=30,
        )
        started = True
        subprocess.run(
            [
                str(pg_bin / "pg_ctl"),
                "-D",
                str(directory / "data"),
                "-l",
                str(directory / "postgres.log"),
                "-w",
                "-o",
                shlex.join(
                    [
                        "-k",
                        str(directory),
                        "-h",
                        "",
                        "-p",
                        "55439",
                        "-c",
                        "timezone=UTC",
                    ]
                ),
                "start",
            ],
            cwd=ROOT,
            env=probe.environment,
            check=True,
            capture_output=True,
            timeout=30,
        )
        probe.query(f"""
            CREATE ROLE synthetic_poll_worker LOGIN;
            CREATE SCHEMA risk;
            CREATE TABLE public.poll_probe(receipts integer NOT NULL,mode text NOT NULL,finished integer NOT NULL DEFAULT 0);
            INSERT INTO public.poll_probe VALUES(0,'idle');
            CREATE FUNCTION risk.claim(integer,text) RETURNS jsonb LANGUAGE plpgsql SECURITY DEFINER
            SET search_path=pg_catalog AS $$ BEGIN
              IF (SELECT mode FROM public.poll_probe)='denied' THEN
                RAISE EXCEPTION 'synthetic_permission_denied' USING ERRCODE='42501';
              END IF;
              IF (SELECT mode='receipt' AND receipts>0 FROM public.poll_probe) THEN RETURN NULL; END IF;
              UPDATE public.poll_probe SET receipts=receipts+1;
              PERFORM pg_advisory_xact_lock({GATE});
              IF (SELECT mode FROM public.poll_probe)='receipt' THEN
                RETURN jsonb_build_object('id','11111111-1111-4111-8111-111111111111',
                  'jobId','11111111-1111-4111-8111-111111111111',
                  'leaseToken','22222222-2222-4222-8222-222222222222','attempt',1,
                  'request',jsonb_build_object('engineVersion','synthetic_refused_engine'));
              END IF;
              RETURN NULL;
            END $$;
            CREATE FUNCTION risk.pool_claim(integer,text,text,text,integer,integer) RETURNS jsonb
            LANGUAGE sql AS $$ SELECT risk.claim($1,$2) $$;
            CREATE FUNCTION risk.finish(uuid,uuid,jsonb,text) RETURNS text LANGUAGE plpgsql SECURITY DEFINER
            SET search_path=pg_catalog AS $$ BEGIN
              IF $3 IS NOT NULL OR $4 IS DISTINCT FROM 'risk_engine_version' THEN
                RAISE EXCEPTION 'The synthetic probe expects an explicit unsupported-engine refusal';
              END IF;
              UPDATE public.poll_probe SET finished=finished+1;
              RETURN 'failed';
            END $$;
            CREATE FUNCTION risk.pool_app_result(text,uuid,integer) RETURNS text
            LANGUAGE sql AS $$ SELECT 'synthetic completion recorded'::text $$;
            GRANT USAGE ON SCHEMA risk TO synthetic_poll_worker;
        """)
        checks(probe)
    finally:
        if started:
            try:
                probe.close()
            finally:
                stopped = subprocess.run(
                    [
                        str(pg_bin / "pg_ctl"),
                        "-D",
                        str(directory / "data"),
                        "-w",
                        "-m",
                        "fast",
                        "stop",
                    ],
                    cwd=ROOT,
                    env=probe.environment,
                    capture_output=True,
                    timeout=30,
                    check=False,
                )
                if stopped.returncode and (directory / "data/postmaster.pid").exists():
                    raise RuntimeError(
                        f"Owned server shutdown unconfirmed; retained {directory}"
                    )
        shutil.rmtree(directory)


if __name__ == "__main__":
    main()
