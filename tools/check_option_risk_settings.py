"""Configured option admission and worker replay in an owned synthetic exchange."""

import json
from collections.abc import Callable
from copy import deepcopy
from uuid import uuid4

from check_async_workbench_http import Stream
from preview_client import PreviewClient


def run_checks(
    url: str,
    query: Callable[[str], str],
    manifest: dict,
    *,
    run_worker: Callable[[], None],
) -> None:
    """Verify exact configured settings through preparation, admission and worker replay."""

    def client(profile: str) -> PreviewClient:
        base = PreviewClient(url)
        base.bootstrap()
        c = PreviewClient(url, "exchange")
        c.opener = base.opener
        c.jar = base.jar
        c.bootstrap()
        c.call("profile", {"profile": profile})
        return c

    catalog, tenant, workspace = (
        manifest[k] for k in ("catalogId", "tenantId", "workspaceId")
    )
    role = str(uuid4())
    query(
        f"INSERT INTO security.roles VALUES('{role}','synthetic_configured_fitter','Synthetic configured fitter');"
        f"INSERT INTO security.role_permissions VALUES('{role}','PublishMarketData');"
        f"INSERT INTO security.role_grants SELECT gen_random_uuid(),principal_id,'{role}','{tenant}','{workspace}',clock_timestamp(),'9999-12-31',false "
        f"FROM security.workspace_memberships WHERE(tenant_id,workspace_id,login_handle)=('{tenant}','{workspace}','trader');"
    )
    fitter = client("trader")
    editor = client("editor")

    def frame(c: PreviewClient) -> dict:
        return next(
            f
            for f in c.call("workspace")["frames"]
            if f["at"].startswith("2026-10-16") and not f.get("close")
        )

    selected = frame(fitter)
    editing = frame(editor)
    definition = next(
        d
        for d in fitter.call("vol-surface-definitions")["definitions"]
        if d["code"] == "nymex_on_default" and d["state"] == "published"
    )
    owner = {
        "kind": "native_curve",
        "curve": {
            "revision": {"catalogId": catalog, "revisionId": manifest["revisionId"]},
            "code": "nymex_ng",
        },
    }
    sensitivities = {
        "policy": "option_sensitivities_configured_v1",
        "bump": None,
        "priceSettings": {"version": "configured_curve_risk_v1", "overrides": []},
        "agreement": {
            "absoluteTolerance": "0.000001",
            "deltaRelativeTolerance": "0.15",
            "gammaRelativeTolerance": "0.1",
        },
        "volatilityBump": "0.01",
        "volatilityBumpBasis": "absolute",
        "clock": {
            "code": "UTC",
            "kind": "fixed_offset",
            "fixedOffsetSeconds": 0,
            "ianaZone": None,
            "tzdbVersion": None,
        },
    }
    request = {
        "requestId": str(uuid4()),
        "snapshotId": selected["id"],
        "product": "nymex_on",
        "model": definition["model"],
        "surfaceDefinition": {"id": definition["id"], "version": definition["version"]},
        "sensitivities": sensitivities,
    }
    assert (
        fitter.call("vol-surfaces/fit", request, expected=422, timeout=300)["code"]
        == "option_risk_settings_required"
    )

    def prepare(
        expected: str | None = None,
        inspect: bool = False,
        selection: dict | None = None,
    ) -> dict | None:
        body = {
            "context": {
                "snapshotId": selected["id"],
                "convention": "futures_option_premium_v1",
                "knowledgeMode": "current",
            },
            "product": "nymex_on",
            "definitionRevisionId": manifest["revisionId"],
            "priceSettings": selection or sensitivities["priceSettings"],
            "inspect": inspect,
        }
        directory = fitter.call("vol-surfaces/risk-settings", body)
        body["context"].update(
            knowledgeMode="retained", contextId=directory["context"]["contextId"]
        )
        channel = fitter.call("async-reads/channels", {"clientId": str(uuid4())})[
            "channelId"
        ]
        stream = Stream(fitter, channel)
        receipts = []
        offers = []
        try:
            assert stream.event("ready") is not None
            for underlying in directory["groups"]:
                fitter.call(
                    "async-reads",
                    {
                        "channelId": channel,
                        "requestId": str(uuid4()),
                        "operation": "options.risk.settings.v1",
                        "body": {**body, "underlying": underlying},
                    },
                    expected=202,
                )
                reply = stream.event("response")
                if expected:
                    assert (
                        reply["state"] == "failed"
                        and reply["error"]["code"] == expected
                    ), reply
                    return
                assert reply["state"] == "completed", reply
                fitter.read_references.update(reply.get("readReferences") or {})
                receipts.extend(reply["result"]["receipts"])
                offers.extend(reply["result"].get("offers", []))
        finally:
            stream.close()
        return (
            {"offers": offers, "preparedContext": directory["context"]}
            if inspect
            else {"resolvedPrices": receipts, "preparedContext": directory["context"]}
        )

    prepare("risk_settings_missing")
    inspected = prepare(inspect=True)
    assert inspected is not None
    assert inspected["offers"] and all(
        o["shockDefault"]["status"] == "missing" for o in inspected["offers"]
    )
    override_selection = {
        **sensitivities["priceSettings"],
        "overrides": [
            {
                "factor": o["factor"],
                "size": "1",
                "convention": "absolute_curve_coordinate_symmetric_v1",
            }
            for o in inspected["offers"]
        ],
    }
    explicit = prepare(selection=override_selection)
    assert explicit is not None
    assert all(
        r["selection"] == "override" and r["size"] == "1" and not r["sources"]
        for r in explicit["resolvedPrices"]
    )

    def configure(steps: int) -> dict:
        setup = editor.call(
            "curve-shock-defaults/setup",
            {"snapshotId": editing["id"], "owners": [owner]},
        )
        state = setup["states"][0]
        return editor.call(
            "curve-shock-defaults/record",
            {
                "context": setup["context"],
                "asOf": setup["asOf"],
                "command": {
                    "requestId": str(uuid4()),
                    "owner": owner,
                    "expectedRevision": state["headRevision"],
                    "default": {
                        "basis": "model_price_steps",
                        "amount": None,
                        "ticks": 1,
                        "priceSteps": steps,
                        "stability": {"first": "0.15", "second": "0.1"},
                    },
                    "effectiveAt": None,
                    "reason": "Synthetic configured option price policy",
                },
            },
        )

    original = configure(2)
    prepared = prepare()
    assert prepared is not None
    request.update(prepared)
    admitted = fitter.call("vol-surfaces/fit", request, timeout=300)
    record = json.loads(
        query(f"SELECT request::text FROM risk.jobs WHERE id='{admitted['jobId']}';")
    )
    receipts = record["sensitivities"]["resolvedPrices"]
    assert receipts and all(
        r["selection"] == "configured" and r["sources"][0]["id"] == original["id"]
        for r in receipts
    )
    assert int(
        query(
            f"SELECT count(*) FROM risk.job_option_price_factors WHERE job_id='{admitted['jobId']}';"
        )
    ) == len(receipts)
    # A runtime caller cannot attach a different public command to an admitted
    # job (including a job submitted through the native SQL contract).
    for altered in ("product", "sensitivities"):
        alias = str(uuid4())
        forged = deepcopy(request)
        forged["requestId"] = alias
        if altered == "product":
            forged["product"] = "synthetic_different_product"
        else:
            assert isinstance(forged["sensitivities"], dict)
            assert isinstance(forged["sensitivities"]["agreement"], dict)
            forged["sensitivities"]["agreement"]["absoluteTolerance"] = "123"
        token = query(
            "SET SESSION AUTHORIZATION preview_authenticator; SELECT security.issue_context("
            f"'{manifest['identityIssuer']}','trader','human_interactive','{tenant}','{workspace}',NULL,'preview_runtime',60);"
        )
        sql_command = json.dumps(forged).replace("'", "''")
        outcome = query(
            f"BEGIN;INSERT INTO risk.vol_surface_fit_requests SELECT tenant_id,workspace_id,actor_id,'{alias}',id "
            f"FROM risk.jobs WHERE id='{admitted['jobId']}';SET SESSION AUTHORIZATION preview_runtime;"
            f"SELECT security.use_context('{token}');DO $check$ BEGIN "
            f"PERFORM risk.remember_option_fit_command('{catalog}','{alias}','{sql_command}'::jsonb,'{admitted['jobId']}');"
            "PERFORM set_config('check.outcome','accepted',true);EXCEPTION WHEN SQLSTATE 'P0001' THEN "
            "PERFORM set_config('check.outcome',SQLERRM,true);END $check$;SELECT current_setting('check.outcome');ROLLBACK;"
        ).splitlines()[-1]
        assert outcome == "risk_job_conflict", (altered, outcome)
    configure(4)
    assert (
        fitter.call("vol-surfaces/fit", request, timeout=300)["jobId"]
        == admitted["jobId"]
    )
    run_worker()
    outcome = json.loads(
        query(
            f"SELECT json_build_object('state',state,'error',error_code)::text FROM risk.jobs WHERE id='{admitted['jobId']}';"
        )
    )
    assert outcome["state"] == "completed", outcome
    read = fitter.call(
        "vol-surfaces/read",
        {
            "context": {
                "snapshotId": selected["id"],
                "convention": "futures_option_premium_v1",
                "knowledgeMode": "current",
            },
            "product": "nymex_on",
            "model": definition["model"],
            "axis": "log_moneyness_v1",
            "points": ["0"],
            "surfaceDefinition": request["surfaceDefinition"],
        },
        timeout=300,
    )
    stated = read["surface"]["sensitivities"]
    assert stated["ticks"] is None and stated["priceSteps"] is None
    assert [r["size"] for r in stated["priceSettings"]] == [r["size"] for r in receipts]
    assert all(r["sources"][0]["id"] == original["id"] for r in stated["priceSettings"])
    actual = [
        s["analytics"]["priceBump"]
        for s in read["surface"]["series"]
        if s.get("analytics") and s["analytics"]["priceBump"] is not None
    ]
    assert actual and set(actual) <= {r["size"] for r in receipts}
    print(
        "PASS configured Options: missing settings refuse; exact native sources and amounts survive edits, command retry and fenced worker replay",
        flush=True,
    )
