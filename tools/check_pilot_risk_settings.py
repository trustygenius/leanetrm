"""Configured generated-close settings survive a publication/report interruption."""

import json
import subprocess
import time
from collections.abc import Callable, Sequence
from copy import deepcopy
from pathlib import Path
from uuid import uuid4

from owned_process import stop_owned_group
from preview_client import PreviewClient


def run_checks(
    url: str,
    owner: PreviewClient,
    body: dict,
    query: Callable[[str], str],
    psql: Sequence[str],
    environment: dict[str, str],
    worker_command: Sequence[str],
    worker_environment: dict[str, str],
    repository: Path,
) -> None:
    """Replay pinned close settings after a worker interruption and later policy edit."""
    editor = PreviewClient(url)
    editor.bootstrap()
    editor.call("profile", {"profile": "editor"})
    anchor = body["definition"]["priorCloseId"]
    owners = json.loads(
        query(f"""SELECT jsonb_agg(jsonb_build_object('kind','native_curve','curve',
      jsonb_build_object('revision',jsonb_build_object('catalogId',c.catalog_id,'revisionId',c.revision_id),'code',c.code)))
      FROM market_data.curves c JOIN market_data.market_closes a ON(a.catalog_id,a.definition_revision_id)=(c.catalog_id,c.revision_id)
      WHERE a.id='{anchor}';""")
    )
    editor.call(
        "curve-shock-defaults/record-first",
        {
            "requestId": str(uuid4()),
            "snapshotId": anchor,
            "owners": owners,
            "ticks": 2,
            "reason": "Synthetic generated-close sizing",
            "record": True,
        },
    )
    request = deepcopy(body)
    request["schedule"].update(
        requestId=str(uuid4()), name="Synthetic configured close risk"
    )
    request["definition"]["valuationPolicy"].update(
        bumpBasis="curve_default", bumpTicks=None
    )
    job = owner.call("jobs/pilot-close/create", request)
    assert owner.call("jobs/pilot-close/create", request) == job
    query(
        f"UPDATE automation.jobs SET next_due_at='2020-12-22T16:00:00Z' WHERE id='{job['id']}';"
    )
    locker = subprocess.Popen(
        psql,
        env=environment,
        stdin=subprocess.PIPE,
        stdout=subprocess.PIPE,
        stderr=subprocess.PIPE,
        text=True,
    )
    assert locker.stdin is not None and locker.stdout is not None
    process = None
    try:
        locker.stdin.write(
            "BEGIN;LOCK TABLE automation.pilot_report_totals IN ACCESS EXCLUSIVE MODE;\n\\echo LOCKED\n"
        )
        locker.stdin.flush()
        while locker.stdout.readline().strip() != "LOCKED":
            assert locker.poll() is None
        process = subprocess.Popen(
            worker_command,
            cwd=repository,
            env=worker_environment,
            stdout=subprocess.PIPE,
            stderr=subprocess.PIPE,
            text=True,
            start_new_session=True,
        )
        run = None
        for _ in range(600):
            value = query(
                f"SELECT id FROM automation.runs WHERE job_id='{job['id']}' AND EXISTS(SELECT 1 FROM market_data.market_closes WHERE run_id=runs.id);"
            )
            if value:
                run = value
                break
            if process.poll() is not None:
                output, errors = process.communicate()
                raise AssertionError(
                    "Configured close failed before publication: " + output + errors
                )
            time.sleep(0.05)
        assert run, "The configured generated close did not publish"
        receipts = json.loads(
            query(
                f"SELECT receipts FROM automation.pilot_risk_settings WHERE run_id='{run}';"
            )
        )
        assert (
            receipts
            and query(
                f"SELECT count(*) FROM automation.pilot_risk_setting_sources WHERE run_id='{run}';"
            )
            != "0"
        )
        stop_owned_group(process)
        for _ in range(100):
            if (
                query(
                    "SELECT count(*) FROM pg_stat_activity WHERE application_name='synthetic-pilot-worker';"
                )
                == "0"
            ):
                break
            time.sleep(0.03)
        changed_owner = receipts[0]["owners"][0]
        setup = editor.call(
            "curve-shock-defaults/setup",
            {"snapshotId": anchor, "owners": [changed_owner]},
        )
        editor.call(
            "curve-shock-defaults/record",
            {
                "context": setup["context"],
                "asOf": setup["asOf"],
                "command": {
                    "requestId": str(uuid4()),
                    "owner": changed_owner,
                    "expectedRevision": setup["states"][0]["headRevision"],
                    "default": {"basis": "absolute", "amount": "0.75", "ticks": None},
                    "effectiveAt": "2020-12-22T16:00:00Z",
                    "reason": "Synthetic edit after admission",
                },
            },
        )
    finally:
        if process is not None and process.poll() is None:
            stop_owned_group(process)
        locker.stdin.write("ROLLBACK;\n\\q\n")
        locker.stdin.flush()
        _, errors = locker.communicate(timeout=10)
        assert locker.returncode == 0, errors
    for _ in range(100):
        if (
            query(
                "SELECT count(*) FROM pg_stat_activity WHERE application_name='synthetic-pilot-worker';"
            )
            == "0"
        ):
            break
        time.sleep(0.03)
    query(
        f"UPDATE automation.runs SET lease_until=clock_timestamp()-interval '1 second' WHERE id='{run}';"
    )
    finished = subprocess.run(
        worker_command,
        cwd=repository,
        env=worker_environment,
        capture_output=True,
        text=True,
        timeout=90,
        check=False,
    )
    assert finished.returncode == 0, finished.stdout + finished.stderr
    state = query(
        f"SELECT state||':'||coalesce(error_code,'') FROM automation.runs WHERE id='{run}';"
    )
    assert state == "succeeded:", state
    report = owner.call("jobs/pilot-close/results?runId=" + run)
    assert report["priceSettings"] == receipts
    sizes = {r["quoteInput"]["series"]["id"]: r["size"] for r in receipts}
    assert all(
        sizes[r["factor"]["input"]["series"]["id"]] == r["factor"]["bumpSize"]
        for r in report["risk"]
    )
    assert (
        query(f"SELECT count(*) FROM market_data.market_closes WHERE run_id='{run}';")
        == "1"
    )
    print(
        "PASS configured pilot close: typed settings receipts, edit after mark publication, killed worker, pinned report replay and authorized provenance",
        flush=True,
    )
