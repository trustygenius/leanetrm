"""The option volatility dynamics choice on /api/v1 and saved risk runs (D522).

A gas exercise right at a location whose volatility is the at-the-money volatility of
a fitted listed option surface is a holding whose risk applies the choice under every
pricing policy, the fixed one of saved definition runs included. In the primary
workspace, where /api/v1 is served:

- /api/v1/risk/calculate and /api/v1/risk/jobs refuse an omitted choice with
  vol_dynamics and admit a stated one, whose result names it;
- a saved definition's run queues parts that each state the definition's choice, and
  its completed parts name it.
"""

from __future__ import annotations

import json
from datetime import timedelta
from typing import TYPE_CHECKING, Any
from uuid import uuid4

from check_programmatic_api import ApiClient, utc_iso
from check_vol_surface_valuation_api import MODEL, OPTION, SENSITIVITIES, TRADING
from gas_option_surface_fixture import CLOSE, CURVE, POINT, PRODUCT
from preview_client import PreviewClient, initial_frame
from preview_fixture import trade_booking
from seed_vol_surface_definitions import bind_product, publish_definition
from synthetic_side_calendars import side_calendar_policy

if TYPE_CHECKING:
    from collections.abc import Callable, Mapping

DAY = CLOSE[:10]
# The primary workspace's identity issuer, which its manifest does not record.
ISSUER = "https://preview.invalid"
STRIKE = "sticky_strike_v1"
MONEYNESS = "sticky_moneyness_model_v1"
CHOICES = [STRIKE, MONEYNESS]
TIMEOUT = 300
# A fit at a recorded close counts a calendar day on the close's own clock, so it
# names none.
FIT_SENSITIVITIES = {**SENSITIVITIES, "clock": None, "volatilityBumpBasis": "absolute"}


def check(name: str, condition: bool, detail: object = None) -> None:
    """Assert one named check and report it."""
    assert condition, f"{name}: {detail}"
    print("PASS " + name, flush=True)


def choices(catalog: Mapping[str, Any]) -> list[str]:
    """The volatility dynamics a risk catalog offers for its holdings."""
    return [choice["id"] for choice in catalog["volatilityDynamicsChoices"]]


def drain(
    query: Callable[[str], str], jobs: list[str], run_worker: Callable[[], None]
) -> None:
    """Run the risk worker until none of the jobs is queued or running."""
    ids = ",".join(f"'{job}'" for job in jobs)
    for _ in range(30):
        pending = query(
            f"SELECT count(*) FROM risk.jobs WHERE id IN({ids}) "
            "AND state IN('queued','running');"
        )
        if pending == "0":
            return
        run_worker()
    raise AssertionError(f"Risk jobs {ids} did not finish")


def fit_surface(
    query: Callable[[str], str],
    manifest: Mapping[str, Any],
    trader: PreviewClient,
    frame: Mapping[str, Any],
    run_worker: Callable[[], None],
) -> None:
    """Publish and bind the options' surface definition, then fit it at the close."""
    workspace_manifest = {**manifest, "identityIssuer": ISSUER}
    definition = publish_definition(
        query,
        workspace_manifest,
        PRODUCT,
        f"{PRODUCT}_default",
        "Synthetic gas option surface",
        exercise_style="european",
        transport_wing_rule="model_continuation_v1",
    )
    bind_product(
        query, workspace_manifest, PRODUCT, definition["id"], definition["version"]
    )
    # Fitting needs PublishMarketData, which no installed role grants a trader.
    tenant, workspace = manifest["tenantId"], manifest["workspaceId"]
    trader_id = query(
        "SELECT principal_id FROM security.workspace_memberships WHERE"
        f"(tenant_id,workspace_id,login_handle)=('{tenant}','{workspace}','trader');"
    )
    role = str(uuid4())
    query(
        f"INSERT INTO security.roles(id,code,name) VALUES('{role}',"
        "'synthetic_gas_fitter','Synthetic gas surface fitter');"
        f"INSERT INTO security.role_permissions VALUES('{role}','PublishMarketData');"
        f"INSERT INTO security.role_grants VALUES('{uuid4()}','{trader_id}','{role}',"
        f"'{tenant}','{workspace}',clock_timestamp(),'9999-12-31',false);"
    )
    surface = {"id": definition["id"], "version": definition["version"]}
    trader.call(
        "vol-surfaces/fit",
        {
            "requestId": str(uuid4()),
            "snapshotId": frame["id"],
            "product": PRODUCT,
            "model": MODEL,
            "surfaceDefinition": surface,
            "sensitivities": FIT_SENSITIVITIES,
        },
        timeout=TIMEOUT,
    )
    run_worker()
    context = {"snapshotId": frame["id"], "knowledgeMode": "current"}
    fitted = trader.call(
        "vol-surfaces/read",
        {
            "context": {**context, "convention": OPTION},
            "product": PRODUCT,
            "model": MODEL,
            "axis": "log_moneyness_v1",
            "points": ["0"],
            "surfaceDefinition": surface,
        },
        timeout=TIMEOUT,
    )
    check(
        "the synthetic gas options fit a surface at the close",
        fitted["state"] == "fitted" and fitted["revision"]["inputsRevised"] is False,
        fitted.get("state"),
    )


def book_right(
    trader: PreviewClient, frame: Mapping[str, Any]
) -> tuple[Mapping[str, Any], str, str]:
    """Book daily physical calls on February gas at the location against a fixed price.

    Returns the booked trade, its market definition revision and its book.
    """
    context = {
        "snapshotId": frame["id"],
        "convention": "physical_gas_fixed_quantity_v4",
        "knowledgeMode": "current",
    }
    catalog = trader.call("gas/catalog", context)
    point = next(p for p in catalog["locations"] if p["deliveryPoint"] == POINT)
    calendar = next(
        c["reference"]
        for c in catalog["sideCalendars"]
        if c["code"] == "test_utc_every_day"
    )
    physical = {
        "code": "gas",
        **{key: point[key] for key in ("pipeline", "zone", "deliveryPoint", "product")},
        "direction": "receive",
        "deliveryFrom": "2021-02-16",
        "deliveryTo": "2021-02-19",
        "quantityBasis": "per_operating_day",
        "quantity": "10000",
        "link": None,
        "calendarPolicy": side_calendar_policy(
            calendar, delivery=True, observation=False, payment=False
        ),
    }
    fixed = {
        "code": "fixed",
        "role": "consideration",
        "direction": "pay",
        "source": "gas",
        "stage": "delivery",
        "share": "1",
        "price": "3",
        "paymentAt": "2021-03-10T00:00:00Z",
        "tariffCode": None,
        "calendarPolicy": side_calendar_policy(
            calendar, delivery=True, observation=False, payment=True
        ),
    }
    right = {
        "entries": ["gas", "fixed"],
        "period": "delivery_day",
        "holder": "us",
        "settlement": "physical",
        "leadHours": 8,
    }
    book = catalog["books"][0]["id"]
    saved = trader.call(
        "gas/composition/book",
        {
            **context,
            **trade_booking(),
            "operationId": str(uuid4()),
            "bookId": book,
            "definitionRevisionId": point["definitionRevisionId"],
            "gasSetupId": catalog["gasSetupId"],
            "discounting": False,
            "profile": "fixed_gas_composition_v1",
            "physicalSides": [physical],
            "cashSides": [fixed],
            "exerciseRights": [right],
        },
    )
    return saved, point["definitionRevisionId"], book


def bind_location(
    approver: PreviewClient,
    manifest: Mapping[str, Any],
    frame: Mapping[str, Any],
    revision: str,
) -> None:
    """Bind the location's volatility to the at-the-money volatility of the options."""
    owner = {
        "catalogId": manifest["catalogId"],
        "definitionRevisionId": revision,
        "curveCode": CURVE,
    }
    setup = approver.call(
        "curve-vol-surface-bindings/setup",
        {"snapshotId": frame["id"], "owners": [owner]},
    )
    recorded = approver.call(
        "curve-vol-surface-bindings/record",
        {
            "context": setup["context"],
            "asOf": setup["asOf"],
            "command": {
                "requestId": str(uuid4()),
                "owner": owner,
                "expectedRevision": 0,
                "sourceMode": "listed_surface_atm_v1",
                "product": {
                    "referenceCatalogId": manifest["referenceCatalogId"],
                    "referenceRevisionId": manifest["referenceRevisionId"],
                    "code": PRODUCT,
                },
                "coordinateRule": "atm_forward_k0_v1",
                "sliceMatchingRule": "exact_delivery_month_v1",
                "effectiveAt": None,
                "reason": "Synthetic location volatility from the gas option surface",
            },
        },
    )
    check(
        "the location's volatility is bound to the options' at-the-money volatility",
        recorded["revision"] == 1,
        recorded,
    )


def check_api(
    url: str,
    query: Callable[[str], str],
    admin: PreviewClient,
    trade: str,
    run_worker: Callable[[], None],
) -> None:
    """Refuse an omitted choice on /api/v1 over the right, and name a stated one."""
    member = admin.call(
        "admin/create",
        {
            "operationId": str(uuid4()),
            "login": "svc_dynamics",
            "name": "Synthetic dynamics service",
            "kind": "service",
            "roles": ["trader", "risk_analyst"],
        },
    )
    issued = admin.call(
        "admin/tokens",
        {
            "operationId": str(uuid4()),
            "principalId": member["id"],
            "name": "Synthetic dynamics token",
            "scopes": ["ReadMarketData", "ReadTrades", "RunScenario"],
            "expiresAt": utc_iso(timedelta(days=1)),
        },
    )
    api = ApiClient(url, issued["token"])
    closes, _ = api.call(
        "/api/v1/closes", {"context": {"mode": "current"}, "limit": 128}
    )
    close = next(c["closeId"] for c in closes["closes"] if c["businessDate"] == DAY)
    resolved, _ = api.call(
        "/api/v1/contexts/resolve", {"mode": "current", "effectiveOn": DAY}
    )
    context = {
        "mode": "at",
        **{
            key: resolved["context"][key]
            for key in ("effectiveOn", "knownAt", "knownThrough")
        },
        "restoreKey": resolved["restoreKey"],
    }
    scope = {
        "context": context,
        "closeId": close,
        "bookIds": [],
        "portfolioIds": [],
        "tradeIds": [trade],
    }
    catalog, _ = api.call("/api/v1/risk/catalog", scope, timeout=TIMEOUT)
    bump = {
        "factor": catalog["scenarioTargets"][0]["factor"],
        "size": "0.1",
        "convention": catalog["bumpConvention"],
    }
    body = {
        **scope,
        "bumps": [bump],
        **{
            key: catalog[key]
            for key in ("convention", "numericalPolicy", "pricingPolicy")
        },
        "detail": "books",
    }
    calculated, _ = api.call(
        "/api/v1/risk/calculate", body, expected=422, timeout=TIMEOUT
    )
    queued, _ = api.call(
        "/api/v1/risk/jobs",
        {"requestId": str(uuid4()), **body},
        expected=422,
        timeout=TIMEOUT,
    )
    check(
        "/api/v1 risk calculations and jobs refuse an omitted choice over the right",
        choices(catalog) == CHOICES
        and calculated["code"] == queued["code"] == "vol_dynamics",
        (choices(catalog), calculated, queued),
    )
    calculated, _ = api.call(
        "/api/v1/risk/calculate",
        {**body, "volatilityDynamics": MONEYNESS},
        timeout=TIMEOUT,
    )
    job, _ = api.call(
        "/api/v1/risk/jobs",
        {"requestId": str(uuid4()), **body, "volatilityDynamics": STRIKE},
        timeout=TIMEOUT,
    )
    drain(query, [job["id"]], run_worker)
    read, _ = api.call(f"/api/v1/risk/jobs/{job['id']}")
    check(
        "both admit a stated choice, and each result names the one stated",
        calculated["volatilityDynamics"] == MONEYNESS
        and read["state"] == "completed"
        and read["result"]["volatilityDynamics"] == STRIKE,
        (calculated.get("volatilityDynamics"), read.get("state"), read.get("result")),
    )


def check_definition_run(
    query: Callable[[str], str],
    risk: PreviewClient,
    frame: Mapping[str, Any],
    book: str,
    run_worker: Callable[[], None],
) -> None:
    """Run a saved definition over the right's book and read the choice in its parts."""
    current = {
        "snapshotId": frame["id"],
        "convention": TRADING,
        "knowledgeMode": "current",
    }
    held = risk.call(
        "portfolio/risk/catalog",
        {"context": current, "bookIds": [book], "portfolioIds": []},
        timeout=TIMEOUT,
    )
    retained = {
        **current,
        "knowledgeMode": "retained",
        "contextId": held["context"]["contextId"],
    }
    units = {
        json.dumps(f["priceUnit"], sort_keys=True): f["priceUnit"]
        for f in held["factors"] + held["availableFactors"]
    }
    saved = risk.call(
        "risk/definitions",
        {
            "requestId": str(uuid4()),
            "definitionId": None,
            "expectedVersion": None,
            "name": "Surface-bound location shift",
            "bookIds": [book],
            "preset": "held_curves",
            "sizes": [{"unit": unit, "size": "0.1"} for unit in units.values()],
            "volatilityDynamics": MONEYNESS,
        },
    )
    ran = risk.call(
        f"risk/definitions/{saved['definitionId']}/run",
        {"requestId": str(uuid4()), "version": saved["version"], "context": retained},
        timeout=TIMEOUT,
    )
    jobs = [job["jobId"] for job in ran["jobs"]]
    ids = ",".join(f"'{job}'" for job in jobs)
    stated = query(
        "SELECT string_agg(DISTINCT coalesce(request->>'volatilityDynamics','none'),',') "
        f"FROM risk.jobs WHERE id IN({ids});"
    )
    check(
        "a saved definition's run over the right's book queues parts that each state "
        "the definition's choice",
        choices(held) == CHOICES and len(jobs) > 0 and stated == MONEYNESS,
        (choices(held), stated),
    )
    drain(query, jobs, run_worker)
    latest = risk.call(
        f"risk/definitions/{saved['definitionId']}/latest",
        {"context": current},
        timeout=TIMEOUT,
    )
    parts = latest["run"]["parts"] if latest["state"] == "latest" else []
    check(
        "the run's completed parts name the choice",
        latest["state"] == "latest"
        and latest["run"]["runId"] == ran["runId"]
        and len(parts) == len(jobs)
        and all(
            part["state"] == "completed"
            and part["result"]["volatilityDynamics"] == MONEYNESS
            for part in parts
        ),
        latest,
    )


def run_checks(
    url: str,
    query: Callable[[str], str],
    manifest: Mapping[str, Any],
    run_worker: Callable[[], None],
) -> None:
    """Value a gas exercise right from a fitted surface; check the choice where it applies."""

    def session(profile: str) -> PreviewClient:
        client = PreviewClient(url)
        client.bootstrap()
        client.call("profile", {"profile": profile})
        return client

    trader = session("trader")
    frame = initial_frame(trader.call("workspace"), DAY)
    fit_surface(query, manifest, trader, frame, run_worker)
    saved, revision, book = book_right(trader, frame)
    bind_location(session("approver"), manifest, frame, revision)
    risk = session("risk")
    current = {
        "snapshotId": frame["id"],
        "convention": TRADING,
        "knowledgeMode": "current",
    }
    catalog = risk.call(
        "portfolio/risk/catalog",
        {
            "context": current,
            "bookIds": [],
            "portfolioIds": [],
            "tradeIds": [saved["tradeId"]],
        },
        timeout=TIMEOUT,
    )
    check(
        "the right is valued from the bound surface, so its risk offers the choice",
        not catalog["excludedPositions"] and choices(catalog) == CHOICES,
        (catalog["excludedPositions"], choices(catalog)),
    )
    check_api(url, query, session("admin"), saved["tradeId"], run_worker)
    check_definition_run(query, risk, frame, book, run_worker)
