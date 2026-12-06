"""Populated pre-settings upgrade, using only the preview's owned synthetic database."""

import json
from collections.abc import Callable, Sequence
from pathlib import Path
from uuid import uuid4

from preview_client import PreviewClient, initial_frame


def run_checks(
    url: str,
    query: Callable[[str], str],
    manifest: dict,
    migrations: Sequence[Path],
    run_worker: Callable[[], None],
) -> None:
    """Preserve legacy request identity, retained results and saved sizes across upgrade."""
    risk = PreviewClient(url)
    risk.bootstrap()
    risk.call("profile", {"profile": "risk"})
    frame = initial_frame(risk.call("workspace"), "2020-12-18")
    context = {
        "snapshotId": frame["id"],
        "convention": "trading_workspace_v1",
        "knowledgeMode": "current",
    }
    catalog = risk.call(
        "portfolio/risk/catalog",
        {"context": context, "bookIds": [], "portfolioIds": []},
    )
    context = {
        **context,
        "knowledgeMode": "retained",
        "contextId": catalog["context"]["contextId"],
    }
    factor = catalog["factors"][0]
    request = {
        "context": context,
        "bookIds": [],
        "portfolioIds": [],
        "detail": "books",
        "convention": catalog["convention"],
        "numericalPolicy": catalog["numericalPolicy"],
        "pricingPolicy": catalog["pricingPolicy"],
        "bumps": [
            {
                "factor": factor["factor"],
                "size": "0.1",
                "convention": catalog["bumpConvention"],
            }
        ],
        "stress": [],
    }
    expected = risk.call("portfolio/risk", request)
    first = {"requestId": str(uuid4()), "request": request}
    completed = risk.call("portfolio/risk/jobs", first)
    run_worker()
    completed = risk.call("portfolio/risk/jobs/" + completed["id"])
    assert completed["state"] == "completed", completed
    pending_command = {"requestId": str(uuid4()), "request": request}
    pending = risk.call("portfolio/risk/jobs", pending_command)
    assert pending["state"] == "queued"

    # A real pre-0494 definition has no sizing-policy column. Insert its immutable
    # fixture rows under the disposable database owner, then read/run through HTTP.
    definition = str(uuid4())
    cat = manifest["catalogId"]
    tenant = manifest["tenantId"]
    workspace = manifest["workspaceId"]
    actor = query(
        f"SELECT principal_id FROM security.workspace_memberships WHERE tenant_id='{tenant}' AND workspace_id='{workspace}' AND login_handle='risk';"
    )
    query(f"""INSERT INTO risk.run_definitions VALUES('{cat}','{definition}','{tenant}','{workspace}','{actor}');
        INSERT INTO risk.run_definition_versions VALUES('{cat}','{definition}',1,'Synthetic legacy sizes','held_contracts',clock_timestamp());""")
    for book in catalog["books"]:
        query(
            f"INSERT INTO risk.run_definition_books VALUES('{cat}','{definition}',1,'{book['bookId']}');"
        )
    units = {
        json.dumps(t["priceUnit"], sort_keys=True): t["priceUnit"]
        for t in catalog["scenarioTargets"]
    }
    for u in units.values():
        rev = u["currency"]["revision"]
        query(f"""INSERT INTO risk.run_definition_sizes VALUES('{cat}','{definition}',1,'{rev["catalogId"]}','{rev["revisionId"]}',
            '{u["currency"]["code"]}','{u["quantity"]["code"]}',{u["multiplier"]},0.1);""")

    def snapshot() -> dict[str, list[dict]]:
        tables = [
            "risk.jobs",
            "risk.run_definitions",
            "risk.run_definition_versions",
            "risk.run_definition_books",
            "risk.run_definition_sizes",
            "risk.run_definition_requests",
            "automation.jobs",
            "automation.runs",
            "automation.pilot_reports",
            "automation.close_risk_profiles",
            "automation.close_risk_factors",
        ]
        return {
            table: json.loads(
                query(
                    "SELECT coalesce(jsonb_agg(v ORDER BY v::text),'[]')::text FROM "
                    "(SELECT to_jsonb(t)-'sizing_policy' v FROM " + table + " t) q;"
                )
            )
            for table in tables
        }

    before = snapshot()
    for migration in migrations:
        query(migration.read_text())
    assert snapshot() == before, (
        "The upgrade rewrote retained financial or command facts"
    )
    assert risk.call("portfolio/risk/jobs/" + completed["id"]) == completed
    assert risk.call("portfolio/risk/jobs", first)["id"] == completed["id"]
    assert risk.call("portfolio/risk/jobs", pending_command)["id"] == pending["id"]
    run_worker()
    replay = risk.call("portfolio/risk/jobs/" + pending["id"])
    assert replay["state"] == "completed", replay
    assert replay["result"]["factors"] == expected["factors"]
    assert replay["result"]["inputs"] == expected["inputs"]
    assert not replay["result"].get("priceSettings") and not replay["result"].get(
        "volatilitySettings"
    )
    saved = next(
        d for d in risk.call("risk/definitions") if d["definitionId"] == definition
    )
    assert saved["sizingPolicy"] == "legacy_price_unit_v1" and all(
        s["size"] == "0.1" for s in saved["sizes"]
    )
    run = risk.call(
        f"risk/definitions/{definition}/run",
        {"requestId": str(uuid4()), "version": 1, "context": context},
    )
    for part in run["jobs"]:
        stored = json.loads(
            query(f"SELECT request::text FROM risk.jobs WHERE id='{part['jobId']}';")
        )
        assert not stored.get("priceSettings") and all(
            b["size"] == "0.1" for b in stored["bumps"]
        )
    print(
        "PASS populated 0492–0502 upgrade: completed reports and retries unchanged, pre-upgrade queued job replays, saved definitions retain explicit sizes",
        flush=True,
    )
