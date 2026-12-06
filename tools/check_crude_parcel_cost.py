"""Qualify F2 crude parcel cost enrollment, shared book coverage and native participation in disposable PG19."""

from __future__ import annotations

import argparse
import hashlib
import json
import os
import secrets
import shutil
import socket
import subprocess
import time
from collections.abc import Callable
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path
from urllib.request import urlopen
from uuid import uuid4

from check_reference_editing import main as native_main
from check_trade_ledger import structure_checks as trade_ledger_structure_checks
from crude_fixture import REVISION as CRUDE_REVISION
from crude_fixture import prepare as prepare_crude
from owned_lifecycle_browser import api_artifact
from owned_process import stop_owned_groups
from preview_client import PreviewClient, initial_frame
from preview_fixture import catalogue_fixture, trade_booking, trading_fixture
from preview_fixture import fixture as preview_fixture
from synthetic_side_calendars import side_calendar_policy

ROOT = Path(__file__).resolve().parents[1]
QueryFn = Callable[[str], str]
Manifest = dict[str, object]


def fixture(root: Path) -> tuple[str, str, str, Manifest]:
    """Build the synthetic preview fixture with crude market definitions enabled."""
    reference, market, access, manifest = preview_fixture(root, fixing_frames=True)
    reference, market, manifest = prepare_crude(reference, market, manifest)
    manifest["inputMarkets"] = [manifest.pop("crudeMarket")]
    manifest["identityIssuer"] = "https://preview.invalid"
    return reference, market, access, manifest


def before(query: QueryFn, migration: Path) -> None:
    """Verify migration 0492 rejects drifted definitions, owners, ACLs and settings."""
    if migration.name != "0492_crude_parcel_cost_enrollment.sql":
        return
    from check_fact_anchor_upgrade import run_checks as guard_checks

    guard_checks(
        query,
        migration,
        number="0492",
        guard="crude_parcel_cost_upgrade",
        signatures=(
            "security.read_crude_lifecycle(uuid,uuid)",
            "security.read_crude_parcel(uuid,uuid)",
            "security.record_crude_lifecycle(uuid,text,jsonb,timestamp with time zone,uuid)",
            "security.record_crude_parcel_command(uuid,uuid,text,jsonb,jsonb,timestamp with time zone,uuid,uuid)",
            "trading.crude_parcel_fact(text,jsonb,timestamp with time zone)",
        ),
        preserve_identity=True,
    )


def refuses(action: Callable[[], object], expected: str) -> None:
    """Assert that a database call fails with the expected error code."""
    try:
        action()
    except RuntimeError as error:
        assert expected in str(error), str(error)
    else:
        raise AssertionError("Expected refusal: " + expected)


def policy_digest(
    policy_code: str,
    version: int,
    accounting_book_id: str,
    coverage_revision: int,
    ref_cat: str,
    ref_rev: str,
    currency: str,
    quantity: str,
    rounding: str,
    places: int,
    max_claims: int,
    max_revs: int,
) -> str:
    """Compute canonical SHA-256 proposal digest matching SQL and C#."""
    canonical = "|".join(
        [
            policy_code,
            str(version),
            accounting_book_id.lower(),
            str(coverage_revision),
            ref_cat.lower(),
            ref_rev.lower(),
            currency,
            quantity,
            rounding,
            str(places),
            str(max_claims),
            str(max_revs),
        ]
    )
    return hashlib.sha256(canonical.encode("utf-8")).hexdigest()


def start_api(
    query: QueryFn, manifest: Manifest, dotnet: Path, api_bin: Path | None
) -> tuple[str, list[subprocess.Popen[bytes]]]:
    """Start this tree's API process against the owned disposable PostgreSQL socket."""
    api_source = api_artifact(
        ROOT / "src/OpenEtrm.Api/bin/Debug/net10.0" if api_bin is None else api_bin
    )
    root = Path(query("SHOW unix_socket_directories;")).resolve()
    run_id = str(uuid4())
    (root / ".openetrm-preview").write_text(run_id)
    (root / "manifest.json").write_text(json.dumps(manifest))
    (root / "manifest.json").chmod(0o600)
    shutil.copyfile(
        ROOT / "deploy/process-limits.example.json", root / "process-limits.json"
    )
    web_dir = root / "web"
    web_dir.mkdir(exist_ok=True)
    (web_dir / "index.html").write_text("<!doctype html><title>test</title>")
    shutil.copytree(api_source, root / "api", dirs_exist_ok=True)
    env = {
        k: v
        for k, v in os.environ.items()
        if not k.startswith(("PG", "OPENETRM_", "ASPNETCORE_", "DOTNET_"))
    }
    env.update(OPENETRM_PREVIEW_ROOT=str(root), OPENETRM_PREVIEW_WEB=str(web_dir))
    for var, name in (
        ("OPENETRM_PREVIEW_CREDENTIAL_KEY", "credential.key"),
        ("OPENETRM_PREVIEW_CREDENTIAL_RETRY_KEY", "credential-retry.key"),
    ):
        path = root / name
        path.write_bytes(secrets.token_bytes(32))
        path.chmod(0o600)
        env[var] = str(path)

    def conn(login: str) -> str:
        return (
            f"Host={root};Port=55439;Database=postgres;Username={login};"
            "SSL Mode=Disable;Timeout=5;Command Timeout=5;Maximum Pool Size=4"
        )

    env.update(
        OPENETRM_PREVIEW_RUNTIME=conn("preview_runtime"),
        OPENETRM_PREVIEW_AUTHENTICATOR=conn("preview_authenticator"),
    )
    with socket.socket() as sock:
        sock.bind(("127.0.0.1", 0))
        port = sock.getsockname()[1]
    env["OPENETRM_PREVIEW_PORT"] = str(port)
    url = f"http://127.0.0.1:{port}"
    children: list[subprocess.Popen[bytes]] = []
    api_log = (root / "api.log").open("wb")
    api = subprocess.Popen(
        [str(dotnet), str(root / "api/OpenEtrm.Api.dll"), "--local-preview"],
        cwd=ROOT,
        env=env,
        stdout=api_log,
        stderr=subprocess.STDOUT,
        start_new_session=True,
    )
    children.append(api)
    deadline = time.monotonic() + 25
    while True:
        if api.poll() is not None:
            api_log.close()
            raise RuntimeError((root / "api.log").read_text())
        try:
            with urlopen(url + "/api/health", timeout=0.5) as resp:
                health = json.load(resp)
            assert health["runId"] == run_id
            break
        except OSError:
            if time.monotonic() > deadline:
                api_log.close()
                stop_owned_groups(children)
                raise RuntimeError(
                    "The owned API did not start.\n" + (root / "api.log").read_text()
                ) from None
            time.sleep(0.1)
    api_log.close()
    return url, children


def seed_roles(query: QueryFn) -> dict[str, str]:
    """Create explicit synthetic F2 roles without touching stock roles."""
    ids = {
        "role_policy": str(uuid4()),
        "role_cost_write": str(uuid4()),
        "role_cost_read": str(uuid4()),
        "role_cost_no_trade": str(uuid4()),
    }
    sql = f"""
    INSERT INTO security.roles VALUES
     ('{ids["role_policy"]}','synth_policy_admin','Synthetic Policy Admin'),
     ('{ids["role_cost_write"]}','synth_cost_controller','Synthetic Cost Controller'),
     ('{ids["role_cost_read"]}','synth_cost_reader','Synthetic Cost Reader'),
     ('{ids["role_cost_no_trade"]}','synth_cost_no_trade','Synthetic Cost Reader Without Trade Access');
    INSERT INTO security.role_permissions VALUES
     ('{ids["role_policy"]}','ReadMarketData'),
     ('{ids["role_policy"]}','ReadTrades'),
     ('{ids["role_policy"]}','ManageAccountingPolicies'),
     ('{ids["role_policy"]}','CreateDelegations'),
     ('{ids["role_cost_write"]}','ReadMarketData'),
     ('{ids["role_cost_write"]}','ReadTrades'),
     ('{ids["role_cost_write"]}','ReadParcelCosts'),
     ('{ids["role_cost_write"]}','RecordParcelCosts'),
     ('{ids["role_cost_read"]}','ReadMarketData'),
     ('{ids["role_cost_read"]}','ReadTrades'),
     ('{ids["role_cost_read"]}','ReadParcelCosts'),
     ('{ids["role_cost_no_trade"]}','ReadMarketData'),
     ('{ids["role_cost_no_trade"]}','ReadParcelCosts');
    """
    query(sql)
    return ids


def seed_ac28_principals(
    query: QueryFn,
    manifest: Manifest,
    preparer_id: str,
    approver_id: str,
    role_policy_id: str,
) -> dict[str, str]:
    """Provision synthetic agents, delegations and a service principal for full AC28 separation checks."""
    tenant = str(manifest["tenantId"])
    workspace = str(manifest["workspaceId"])
    issuer = str(manifest["identityIssuer"])
    ids = {
        "preparer_agent_id": str(uuid4()),
        "preparer_agent_2_id": str(uuid4()),
        "approver_agent_id": str(uuid4()),
        "policy_service_id": str(uuid4()),
        "service_agent_id": str(uuid4()),
        "delegation_u1_a1": str(uuid4()),
        "delegation_u2_reused_a1": str(uuid4()),
        "delegation_u1_a2": str(uuid4()),
        "delegation_u2_a": str(uuid4()),
        "delegation_u2_revoked": str(uuid4()),
        "delegation_svc": str(uuid4()),
    }
    agent_role = "a0000000-0000-0000-0000-000000000008"
    query(
        f"""
        INSERT INTO security.role_permissions VALUES
         ('{agent_role}','ReadMarketData'),
         ('{agent_role}','ReadTrades'),
         ('{agent_role}','ManageAccountingPolicies')
         ON CONFLICT DO NOTHING;
        INSERT INTO security.principals VALUES
         ('{ids["preparer_agent_id"]}','agent',true),
         ('{ids["preparer_agent_2_id"]}','agent',true),
         ('{ids["approver_agent_id"]}','agent',true),
         ('{ids["policy_service_id"]}','service',true),
         ('{ids["service_agent_id"]}','agent',true);
        INSERT INTO security.identity_bindings VALUES
         ('{issuer}','preparer_agent','{ids["preparer_agent_id"]}','agent_credential'),
         ('{issuer}','preparer_agent_2','{ids["preparer_agent_2_id"]}','agent_credential'),
         ('{issuer}','approver_agent','{ids["approver_agent_id"]}','agent_credential'),
         ('{issuer}','policy_service','{ids["policy_service_id"]}','service_credential'),
         ('{issuer}','service_agent','{ids["service_agent_id"]}','agent_credential');
        INSERT INTO security.workspace_memberships VALUES
         ('{tenant}','{workspace}','{ids["preparer_agent_id"]}','preparer_agent','Synthetic Preparer Agent 1',true,1),
         ('{tenant}','{workspace}','{ids["preparer_agent_2_id"]}','preparer_agent_2','Synthetic Preparer Agent 2',true,1),
         ('{tenant}','{workspace}','{ids["approver_agent_id"]}','approver_agent','Synthetic Approver Agent',true,1),
         ('{tenant}','{workspace}','{ids["policy_service_id"]}','policy_service','Synthetic Policy Service',true,1),
         ('{tenant}','{workspace}','{ids["service_agent_id"]}','service_agent','Synthetic Service-Delegated Agent',true,1);
        INSERT INTO security.role_grants VALUES
         ('{uuid4()}','{ids["preparer_agent_id"]}','{agent_role}','{tenant}','{workspace}','2020-01-01T00:00:00Z','2099-01-01T00:00:00Z',false),
         ('{uuid4()}','{ids["preparer_agent_2_id"]}','{agent_role}','{tenant}','{workspace}','2020-01-01T00:00:00Z','2099-01-01T00:00:00Z',false),
         ('{uuid4()}','{ids["approver_agent_id"]}','{agent_role}','{tenant}','{workspace}','2020-01-01T00:00:00Z','2099-01-01T00:00:00Z',false),
         ('{uuid4()}','{ids["policy_service_id"]}','{role_policy_id}','{tenant}','{workspace}','2020-01-01T00:00:00Z','2099-01-01T00:00:00Z',false),
         ('{uuid4()}','{ids["service_agent_id"]}','{agent_role}','{tenant}','{workspace}','2020-01-01T00:00:00Z','2099-01-01T00:00:00Z',false);
        INSERT INTO security.agent_delegations VALUES
         ('{ids["delegation_u1_a1"]}','{ids["preparer_agent_id"]}','{preparer_id}','{tenant}','{workspace}','2020-01-01T00:00:00Z','2099-01-01T00:00:00Z',false),
         ('{ids["delegation_u2_reused_a1"]}','{ids["preparer_agent_id"]}','{approver_id}','{tenant}','{workspace}','2020-01-01T00:00:00Z','2099-01-01T00:00:00Z',false),
         ('{ids["delegation_u1_a2"]}','{ids["preparer_agent_2_id"]}','{preparer_id}','{tenant}','{workspace}','2020-01-01T00:00:00Z','2099-01-01T00:00:00Z',false),
         ('{ids["delegation_u2_a"]}','{ids["approver_agent_id"]}','{approver_id}','{tenant}','{workspace}','2020-01-01T00:00:00Z','2099-01-01T00:00:00Z',false),
         ('{ids["delegation_u2_revoked"]}','{ids["approver_agent_id"]}','{approver_id}','{tenant}','{workspace}','2020-01-01T00:00:00Z','2099-01-01T00:00:00Z',true),
         ('{ids["delegation_svc"]}','{ids["service_agent_id"]}','{ids["policy_service_id"]}','{tenant}','{workspace}','2020-01-01T00:00:00Z','2099-01-01T00:00:00Z',false);
        INSERT INTO security.delegation_permissions
        SELECT d.id,p.code
        FROM (VALUES
         ('{ids["delegation_u1_a1"]}'::uuid),
         ('{ids["delegation_u2_reused_a1"]}'::uuid),
         ('{ids["delegation_u1_a2"]}'::uuid),
         ('{ids["delegation_u2_a"]}'::uuid),
         ('{ids["delegation_u2_revoked"]}'::uuid),
         ('{ids["delegation_svc"]}'::uuid)
        ) AS d(id)
        CROSS JOIN (VALUES ('ReadMarketData'),('ReadTrades'),('ManageAccountingPolicies')) AS p(code);
        """
    )
    return ids


def main() -> None:
    """Run F2 crude parcel cost qualification in an owned disposable PG19 cluster."""
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--pg-bin", type=Path, required=True)
    parser.add_argument("--dotnet", type=Path, required=True)
    parser.add_argument("--no-build", action="store_true")
    parser.add_argument("--api-bin", type=Path)
    args = parser.parse_args()
    if args.api_bin is not None and not args.no_build:
        parser.error("--api-bin requires --no-build")
    if not args.no_build:
        subprocess.run(
            [
                str(args.dotnet.resolve()),
                "build",
                "--no-restore",
                "src/OpenEtrm.Api/OpenEtrm.Api.csproj",
            ],
            cwd=ROOT,
            check=True,
        )

    children: list[subprocess.Popen[bytes]] = []

    def checks(query: QueryFn, manifest: Manifest) -> None:
        catalog = str(manifest["catalogId"])
        tenant = str(manifest["tenantId"])
        workspace = str(manifest["workspaceId"])
        issuer = str(manifest["identityIssuer"])
        ref_cat = str(manifest["referenceCatalogId"])
        ref_rev = str(manifest["referenceRevisionId"])

        query(
            f"SELECT security.initialize_operating_policies('{tenant}','{workspace}');"
        )
        previous = query(
            f"SELECT id FROM market_data.catalogue_publications WHERE catalog_id='{catalog}' "
            "ORDER BY publication_order DESC LIMIT 1;"
        )
        query(
            catalogue_fixture(
                manifest,
                issuer,
                role_revisions={"crude": CRUDE_REVISION},
                expected_head=previous or None,
                request_id=str(uuid4()),
            )
        )
        query(trading_fixture(catalog))

        # Add a second trading book under the same portfolio for cross-book guards (CP22).
        books = query(
            f"SELECT id FROM trading.books WHERE catalog_id='{catalog}' ORDER BY id;"
        ).splitlines()
        book_a = books[0]
        if len(books) >= 2:
            book_b = books[1]
        else:
            portfolio = query(
                f"SELECT portfolio_id FROM trading.books WHERE catalog_id='{catalog}' AND id='{book_a}';"
            )
            book_b = str(uuid4())
            pub = int(
                query(
                    f"SELECT coalesce(max(publication_order),0)+1 FROM trading.publications WHERE catalog_id='{catalog}';"
                )
            )
            query(
                f"INSERT INTO trading.publications VALUES('{catalog}',{pub},pg_current_xact_id());"
                f"INSERT INTO trading.books VALUES('{catalog}','{book_b}','{portfolio}','SYNTH-TRADING-02',{pub},'2020-01-01T00:00:00Z');"
            )

        # 0. Populated pre-0492 upgrade proof (CP16): create real D533 parcel, receipt,
        # reservation, dispatch and invoice BEFORE applying migration 0492.
        pre_url, pre_started = start_api(
            query, manifest, args.dotnet.resolve(), args.api_bin
        )
        children.extend(pre_started)
        pre_client = PreviewClient(pre_url)
        pre_client.bootstrap()
        pre_client.call("profile", {"profile": "trader"})
        pre_ws = pre_client.call("workspace")
        pre_frame_before = initial_frame(pre_ws, "2020-12-18")
        pre_frame_jan = next(
            f for f in pre_ws["frames"] if f["at"].startswith("2021-01-31T08:")
        )
        pre_ctx_book = {
            "snapshotId": pre_frame_before["id"],
            "convention": "physical_crude_fixed_volume_v1",
            "knowledgeMode": "current",
        }
        pre_ctx_ops = {
            "snapshotId": pre_frame_jan["id"],
            "convention": "physical_crude_fixed_volume_v1",
            "knowledgeMode": "current",
        }
        pre_cat = pre_client.call("crude/catalog", pre_ctx_book)
        pre_assignment = pre_cat["assignments"][0]
        pre_profile = pre_cat["profiles"][0]
        pre_cal = {
            "revision": {"catalogId": ref_cat, "revisionId": ref_rev},
            "code": "test_utc_every_day",
        }
        pre_parties = trade_booking()

        def pre_book(is_sale: bool) -> str:
            return str(
                pre_client.call(
                    "crude/book",
                    {
                        **pre_ctx_book,
                        **pre_parties,
                        "operationId": str(uuid4()),
                        "bookId": book_a,
                        "definitionRevisionId": pre_assignment["definitionRevisionId"],
                        "assignmentCode": pre_assignment["code"],
                        "profile": pre_profile["code"],
                        "quantityBasis": pre_profile["quantityBasis"],
                        "tolerance": pre_profile["tolerance"],
                        "discounting": pre_profile["discounting"],
                        "deliveryFrom": "2021-01-01T00:00:00Z",
                        "deliveryTo": "2021-02-01T00:00:00Z",
                        "paymentAt": "2021-02-01T00:00:00Z",
                        "quantity": "10000",
                        "direction": "deliver" if is_sale else "receive",
                        "considerationDirection": "receive" if is_sale else "pay",
                        "fixedPrice": "80" if is_sale else "70",
                        "handlingFee": None,
                        "handlingFeeDirection": None,
                        "handlingFeePaymentAt": None,
                        "deliveryCalendarPolicy": side_calendar_policy(
                            pre_cal, delivery=True, observation=False, payment=False
                        ),
                        "considerationCalendarPolicy": side_calendar_policy(
                            pre_cal, delivery=True, observation=False, payment=True
                        ),
                        "feeCalendarPolicy": None,
                    },
                )["tradeId"]
            )

        p_legacy = pre_book(False)
        s_legacy = pre_book(True)
        pre_parcel_ctx = {
            "effectiveOn": "2021-01-15",
            "knowledgeMode": "current",
            "retained": None,
            "convention": "facility_business_date_end_utc_v1",
        }
        pre_dir = pre_client.call(
            "crude/parcels/directory", {"context": pre_parcel_ctx}
        )
        pre_owner = str(pre_dir["ownerId"])
        pre_dp = pre_dir["choices"]["deliveryPoints"][0]
        legacy_parcel_out = pre_client.call(
            "crude/parcels/record",
            {
                "context": pre_parcel_ctx,
                "ownerId": pre_owner,
                "operationId": str(uuid4()),
                "effectiveAt": "2021-01-15T05:00:00Z",
                "command": {
                    "kind": "create",
                    "parcelKey": "PARCEL-PRE-0492",
                    "transportMode": "marine_vessel",
                    "legalEntityId": pre_parties["legalEntityId"],
                    "legalEntityRevision": pre_parties["legalEntityRevision"],
                    "deliveryReferenceCatalogId": pre_dp["deliveryReferenceCatalogId"],
                    "deliveryReferenceRevisionId": pre_dp[
                        "deliveryReferenceRevisionId"
                    ],
                    "commodityCode": pre_dp["commodityCode"],
                    "gradeCode": pre_dp["gradeCode"],
                    "originFacilityCode": pre_dp["facilityCode"],
                    "originCustodyPointCode": pre_dp["custodyPointCode"],
                    "destinationFacilityCode": pre_dp["facilityCode"],
                    "destinationCustodyPointCode": pre_dp["custodyPointCode"],
                    "stage": "scheduled",
                    "liftingFrom": "2021-01-01T00:00:00Z",
                    "liftingTo": "2021-01-10T00:00:00Z",
                    "quantity": "10000",
                    "carrierReference": "MT-LEGACY-01",
                    "discrepancyTolerancePercent": "0.25",
                    "evidence": "Pre-0492 parcel",
                },
            },
        )["outcome"]
        legacy_parcel = str(legacy_parcel_out["parcelId"])
        legacy_plan_id = str(
            pre_client.call(
                "crude/parcels/record",
                {
                    "context": pre_parcel_ctx,
                    "ownerId": pre_owner,
                    "operationId": str(uuid4()),
                    "effectiveAt": "2021-01-15T05:05:00Z",
                    "command": {
                        "kind": "allocate",
                        "parcelId": legacy_parcel,
                        "expectedStateVersion": int(legacy_parcel_out["stateVersion"]),
                        "expectedAllocationPlanId": None,
                        "lines": [
                            {
                                "role": "supply",
                                "custodySide": "origin",
                                "tradeId": p_legacy,
                                "tradeRevision": 1,
                                "quantity": "10000",
                            },
                            {
                                "role": "sale",
                                "custodySide": "destination",
                                "tradeId": s_legacy,
                                "tradeRevision": 1,
                                "quantity": "10000",
                            },
                        ],
                        "evidence": "Pre-0492 allocation plan",
                    },
                },
            )["outcome"]["allocationPlanId"]
        )
        legacy_lines = pre_client.call(
            "crude/parcels/read", {"context": pre_parcel_ctx, "parcelId": legacy_parcel}
        )["allocationPlans"][-1]["lines"]
        legacy_sup_ord = next(
            x["ordinal"] for x in legacy_lines if x["role"] == "supply"
        )
        legacy_sale_ord = next(
            x["ordinal"] for x in legacy_lines if x["role"] == "sale"
        )

        def pre_op(key: str, eff: str, **extra: object) -> dict[str, object]:
            ver = int(
                pre_client.call(
                    "crude/operations/read",
                    {"context": pre_ctx_ops, "tradeId": p_legacy},
                )["version"]
            )
            return {
                "context": pre_ctx_ops,
                "tradeId": p_legacy,
                "expectedRevision": 1,
                "expectedVersion": ver,
                "operationId": str(uuid4()),
                "businessKey": key,
                "profile": "physical_crude_receipt_cash_v1",
                "effectiveAt": eff,
                "evidence": "Pre-0492 custody event",
                **extra,
            }

        legacy_rec = str(
            pre_client.call(
                "crude/operations/receipt",
                pre_op(
                    "legacy-rec",
                    "2021-01-15T05:10:00Z",
                    quantity="10000",
                    titleTransferred=True,
                    disposition="owned_inventory",
                    saleTradeId=None,
                    saleRevision=None,
                    parcelAllocations=[
                        {"planId": legacy_plan_id, "ordinal": legacy_sup_ord}
                    ],
                ),
            )["eventId"]
        )
        legacy_alloc = str(
            pre_client.call(
                "crude/operations/allocation",
                pre_op(
                    "legacy-alloc",
                    "2021-01-15T05:15:00Z",
                    receiptId=legacy_rec,
                    quantity="10000",
                    saleTradeId=s_legacy,
                    saleRevision=1,
                    parcelAllocations=[
                        {"planId": legacy_plan_id, "ordinal": legacy_sale_ord}
                    ],
                ),
            )["eventId"]
        )
        legacy_disp = str(
            pre_client.call(
                "crude/operations/dispatch",
                pre_op(
                    "legacy-disp",
                    "2021-01-15T05:20:00Z",
                    receiptId=legacy_rec,
                    allocationId=legacy_alloc,
                    quantity="10000",
                    titleTransferred=True,
                ),
            )["eventId"]
        )
        legacy_inv_req = pre_op(
            "legacy-inv",
            "2021-01-15T05:25:00Z",
            receiptId=legacy_rec,
            component="consideration",
            decimalPlaces=2,
            roundingPolicy="crude_cumulative_receipt_cash_v1",
        )
        legacy_inv_prev = pre_client.call(
            "crude/operations/invoice/preview", legacy_inv_req
        )
        legacy_inv = str(
            pre_client.call(
                "crude/operations/invoice/issue",
                {**legacy_inv_req, "previewHash": legacy_inv_prev["previewHash"]},
            )["eventId"]
        )
        pre_upgrade_snap = pre_client.call(
            "crude/parcels/read", {"context": pre_parcel_ctx, "parcelId": legacy_parcel}
        )
        assert pre_upgrade_snap["structuralConstraints"] is None
        legacy_pre_state_ver = int(pre_upgrade_snap["stateVersion"])
        stop_owned_groups(children)
        children.clear()

        # Apply migration 0492 onto the populated database (after 45 drift/owner/ACL/setting checks).
        migration_0492 = ROOT / "db/migrations/0492_crude_parcel_cost_enrollment.sql"
        before(query, migration_0492)
        query(migration_0492.read_text())
        print(
            "PASS migration 0492 applied cleanly onto populated pre-0492 database (CP16)",
            flush=True,
        )

        # 1. D542 official trade ledger boundary must still hold cleanly after migration 0492.
        trade_ledger_structure_checks(query)
        print("PASS D542 trade-ledger structure checks hold after 0492", flush=True)

        # 2. No automatic grants to existing stock roles (AC28).
        existing_grants = query(
            "SELECT count(*) FROM security.role_permissions rp "
            "JOIN security.roles r ON r.id=rp.role_id "
            "WHERE rp.permission IN ('ReadParcelCosts','RecordParcelCosts','ManageAccountingPolicies');"
        )
        assert existing_grants == "0", f"Unexpected automatic grants: {existing_grants}"
        print("PASS zero automatic finance grants on existing roles", flush=True)

        role_ids = seed_roles(query)

        def sql_call(
            subject: str,
            sql_expr: str,
            *,
            login_kind: str = "human_interactive",
            delegation: str | None = None,
            bind_ctx: str | None = None,
            bind_as_of: str | None = None,
        ) -> str:
            del_sql = "NULL" if delegation is None else f"'{delegation}'"
            tok = query(
                "SET SESSION AUTHORIZATION preview_authenticator;"
                f"SELECT security.issue_context('{issuer}','{subject}','{login_kind}',"
                f"'{tenant}','{workspace}',{del_sql},'preview_runtime',60);"
            )
            bind_sql = ""
            if bind_ctx is not None:
                bind_sql = (
                    f"SELECT security.use_market_context('{catalog}','{bind_ctx}');"
                )
                if bind_as_of is not None:
                    bind_sql += f"SELECT security.use_trading_context('{catalog}','{bind_as_of}');"
            return query(
                f"SET SESSION AUTHORIZATION preview_runtime;BEGIN;SELECT security.use_context('{tok}');"
                f"{bind_sql}{sql_expr};COMMIT;"
            )

        def cost_cmd(
            subject: str,
            kind: str,
            body: dict[str, object],
            effective_at: str,
            *,
            op_id: str | None = None,
            login_kind: str = "human_interactive",
            delegation: str | None = None,
        ) -> dict[str, object]:
            op = op_id or str(uuid4())
            day = effective_at[:10]
            payload = json.dumps(body).replace("'", "''")
            out = sql_call(
                subject,
                f"SELECT security.record_crude_parcel_cost_command('{catalog}','{op}','{kind}',"
                f"'{payload}'::jsonb,'{effective_at}',security.resolve_operation_context('{catalog}','{day}',NULL))::text",
                login_kind=login_kind,
                delegation=delegation,
            )
            return json.loads(out)

        # Start live API to book real fixed-price purchases/sales and exercise HTTP endpoints.
        url, started = start_api(query, manifest, args.dotnet.resolve(), args.api_bin)
        children.extend(started)

        # Create explicit synthetic human accounts via /api/admin/create so live HTTP sessions
        # can switch into every finance role without touching stock profiles.
        fin_client = PreviewClient(url)
        fin_client.bootstrap()
        fin_client.call("profile", {"profile": "admin"})
        preparer_account = fin_client.call(
            "admin/create",
            {
                "operationId": str(uuid4()),
                "login": "policy_preparer",
                "name": "Synthetic Policy Preparer",
                "kind": "human",
                "roles": ["synth_policy_admin"],
            },
        )
        approver_account = fin_client.call(
            "admin/create",
            {
                "operationId": str(uuid4()),
                "login": "policy_approver",
                "name": "Synthetic Policy Approver",
                "kind": "human",
                "roles": ["synth_policy_admin"],
            },
        )
        disabled_preparer_account = fin_client.call(
            "admin/create",
            {
                "operationId": str(uuid4()),
                "login": "disabled_preparer",
                "name": "Synthetic Disabled Preparer",
                "kind": "human",
                "roles": ["synth_policy_admin"],
            },
        )
        for login, display_name, role_code in (
            ("cost_controller", "Synthetic Cost Controller", "synth_cost_controller"),
            ("cost_reader", "Synthetic Cost Reader", "synth_cost_reader"),
            (
                "restricted_cost_reader",
                "Synthetic Restricted Cost Reader",
                "synth_cost_no_trade",
            ),
        ):
            fin_client.call(
                "admin/create",
                {
                    "operationId": str(uuid4()),
                    "login": login,
                    "name": display_name,
                    "kind": "human",
                    "roles": [role_code],
                },
            )
        preparer_id = str(preparer_account["id"])
        approver_id = str(approver_account["id"])
        disabled_preparer_id = str(disabled_preparer_account["id"])
        ac28 = seed_ac28_principals(
            query, manifest, preparer_id, approver_id, role_ids["role_policy"]
        )
        delegation_id = ac28["delegation_u1_a1"]

        client = PreviewClient(url)
        client.bootstrap()
        client.call("profile", {"profile": "trader"})
        ws = client.call("workspace")
        frame_before = initial_frame(ws, "2020-12-18")
        frame_jan = next(
            f for f in ws["frames"] if f["at"].startswith("2021-01-31T08:")
        )
        ctx_book = {
            "snapshotId": frame_before["id"],
            "convention": "physical_crude_fixed_volume_v1",
            "knowledgeMode": "current",
        }
        ctx_ops = {
            "snapshotId": frame_jan["id"],
            "convention": "physical_crude_fixed_volume_v1",
            "knowledgeMode": "current",
        }
        cat_resp = client.call("crude/catalog", ctx_book)
        assignment = cat_resp["assignments"][0]
        profile = cat_resp["profiles"][0]
        cal_ref = {
            "revision": {"catalogId": ref_cat, "revisionId": ref_rev},
            "code": "test_utc_every_day",
        }
        parties = trade_booking()
        entity_id = parties["legalEntityId"]
        entity_rev = parties["legalEntityRevision"]

        def book_crude(
            book_id: str,
            qty: str,
            *,
            is_sale: bool = False,
            price: str = "70",
            handling_fee: str | None = None,
        ) -> str:
            body: dict[str, object] = {
                **ctx_book,
                **parties,
                "operationId": str(uuid4()),
                "bookId": book_id,
                "definitionRevisionId": assignment["definitionRevisionId"],
                "assignmentCode": assignment["code"],
                "profile": profile["code"],
                "quantityBasis": profile["quantityBasis"],
                "tolerance": profile["tolerance"],
                "discounting": profile["discounting"],
                "deliveryFrom": "2021-01-01T00:00:00Z",
                "deliveryTo": "2021-02-01T00:00:00Z",
                "paymentAt": "2021-02-01T00:00:00Z",
                "quantity": qty,
                "direction": "deliver" if is_sale else "receive",
                "considerationDirection": "receive" if is_sale else "pay",
                "fixedPrice": price,
                "handlingFee": handling_fee,
                "handlingFeeDirection": "receive" if handling_fee is not None else None,
                "handlingFeePaymentAt": "2021-02-05T00:00:00Z"
                if handling_fee is not None
                else None,
                "deliveryCalendarPolicy": side_calendar_policy(
                    cal_ref, delivery=True, observation=False, payment=False
                ),
                "considerationCalendarPolicy": side_calendar_policy(
                    cal_ref, delivery=True, observation=False, payment=True
                ),
                "feeCalendarPolicy": side_calendar_policy(
                    cal_ref, delivery=True, observation=False, payment=True
                )
                if handling_fee is not None
                else None,
            }
            return str(client.call("crude/book", body)["tradeId"])

        # Book trades:
        # - P_CROSS (BOOK_A) + S_CROSS (BOOK_B): unenrolled cross-book baseline (CP22)
        # - P_MAIN (BOOK_A, 100k @ 70) + S1 (BOOK_A, 40k @ 80) + S2 (BOOK_A, 35k @ 82) + SX (BOOK_B, 10k @ 80)
        # - P_FEE (BOOK_A, 10k @ 70 with handling fee): ineligible handling membership
        # - P_UNLINK (BOOK_A, 10k) + S_UNLINK (BOOK_A, 10k): unlinked reservation & preexisting dispatch checks
        # - P_ONWARD (BOOK_A, 10k) + S_ONWARD (BOOK_A, 10k): onward_delivery ineligibility check
        # - P_RACE (BOOK_A, 10k) + S_RACE (BOOK_A, 10k): concurrent enrollment vs dispatch race check
        p_cross = book_crude(book_a, "10000", is_sale=False, price="70")
        s_cross = book_crude(book_b, "10000", is_sale=True, price="80")
        p_main = book_crude(book_a, "100000", is_sale=False, price="70")
        s1 = book_crude(book_a, "40000", is_sale=True, price="80")
        s2 = book_crude(book_a, "35000", is_sale=True, price="82")
        sx_book_b = book_crude(book_b, "10000", is_sale=True, price="80")
        p_fee = book_crude(
            book_a, "10000", is_sale=False, price="70", handling_fee="0.1"
        )
        p_unlink = book_crude(book_a, "10000", is_sale=False, price="70")
        s_unlink = book_crude(book_a, "10000", is_sale=True, price="80")
        p_onward = book_crude(book_a, "10000", is_sale=False, price="70")
        s_onward = book_crude(book_a, "10000", is_sale=True, price="80")
        p_race = book_crude(book_a, "10000", is_sale=False, price="70")
        s_race = book_crude(book_a, "10000", is_sale=True, price="80")

        # Resolve exact currency & quantity codes from the booked purchase instrument.
        cur_qty = query(
            "SELECT q.currency_code || '|' || q.quantity_code || '|' || c.display_minor_units "
            "FROM trading.crude_trade_revisions tr "
            "JOIN trading.crude_instruments i USING(catalog_id,instrument_id) "
            "JOIN market_data.crude_valuation_assignments a ON (a.catalog_id,a.revision_id,a.code)=(i.catalog_id,i.definition_revision_id,i.assignment_code) "
            "JOIN market_data.curves v ON (v.catalog_id,v.revision_id,v.code)=(a.catalog_id,a.revision_id,a.curve_code) "
            "JOIN ref_data.quote_specifications q ON (q.catalog_id,q.revision_id,q.code)=(a.reference_catalog_id,a.reference_revision_id,v.quote_code) "
            "JOIN ref_data.currencies c ON (c.catalog_id,c.revision_id,c.code)=(q.catalog_id,q.revision_id,q.currency_code) "
            f"WHERE tr.catalog_id='{catalog}' AND tr.trade_id='{p_main}';"
        ).split("|")
        currency_code, quantity_code, decimal_places = (
            cur_qty[0],
            cur_qty[1],
            int(cur_qty[2]),
        )

        # Live HTTP helpers for F2 finance endpoints
        parcel_ctx = {
            "effectiveOn": "2021-01-15",
            "knowledgeMode": "current",
            "retained": None,
            "convention": "facility_business_date_end_utc_v1",
        }
        fin_owners: dict[str, str] = {}

        def fin_gov(actor_profile: str, expected: int = 200) -> dict[str, object]:
            fin_client.call("profile", {"profile": actor_profile})
            resp = fin_client.call(
                "crude/parcel-costs/governance/read",
                {"context": parcel_ctx},
                expected=expected,
            )
            assert isinstance(resp, dict)
            if expected == 200:
                fin_owners[actor_profile] = str(resp["ownerId"])
            return resp

        def fin_write(
            actor_profile: str,
            path: str,
            cmd: dict[str, object],
            eff: str,
            *,
            op_id: str | None = None,
            expected: int = 200,
        ) -> dict[str, object]:
            if actor_profile not in fin_owners:
                fin_gov(actor_profile)
            fin_client.call("profile", {"profile": actor_profile})
            resp = fin_client.call(
                path,
                {
                    "context": parcel_ctx,
                    "ownerId": fin_owners[actor_profile],
                    "operationId": op_id or str(uuid4()),
                    "effectiveAt": eff,
                    "command": cmd,
                },
                expected=expected,
            )
            assert isinstance(resp, dict)
            return resp

        def fin_outcome(resp: dict[str, object]) -> dict[str, object]:
            out = resp["outcome"]
            assert isinstance(out, dict)
            return out

        # Verify pre-0492 populated parcel, receipt, dispatch and invoice survived upgrade intact (CP16).
        post_legacy = client.call(
            "crude/parcels/read", {"context": parcel_ctx, "parcelId": legacy_parcel}
        )
        assert int(post_legacy["stateVersion"]) == legacy_pre_state_ver
        assert post_legacy["structuralConstraints"]["enrolled"] is False
        assert post_legacy["structuralConstraints"]["structuralRevision"] == 0
        post_legacy_ops = client.call(
            "crude/operations/read", {"context": ctx_ops, "tradeId": p_legacy}
        )
        assert len(post_legacy_ops["receipts"]) == 1
        assert post_legacy_ops["receipts"][0]["id"] == legacy_rec
        assert len(post_legacy_ops["dispatches"]) == 1
        assert post_legacy_ops["dispatches"][0]["id"] == legacy_disp
        assert len(post_legacy_ops["invoices"]) == 1
        assert post_legacy_ops["invoices"][0]["id"] == legacy_inv
        assert post_legacy_ops["structuralConstraints"] == []
        fin_client.call("profile", {"profile": "cost_reader"})
        legacy_fin = fin_client.call(
            "crude/parcel-costs/read",
            {"context": parcel_ctx, "parcelId": legacy_parcel},
        )["scope"]
        assert isinstance(legacy_fin, dict) and legacy_fin["enrolled"] is False
        print(
            "PASS pre-0492 D533 parcel/receipt/dispatch/invoice survived upgrade intact and unenrolled (CP16)",
            flush=True,
        )

        # 3. Native trader CANNOT call finance endpoints (HTTP 403 & SQL 42501),
        # and direct-SQL crude_parcel_cost_owner allowlists only finance permissions.
        client.call(
            "crude/parcel-costs/read",
            {"context": parcel_ctx, "parcelId": str(uuid4())},
            expected=403,
        )
        client.call(
            "crude/parcel-costs/governance/read",
            {"context": parcel_ctx},
            expected=403,
        )
        refuses(
            lambda: sql_call(
                "trader",
                f"SELECT security.crude_parcel_cost_owner('{catalog}','ReadTrades')",
            ),
            "crude_parcel_cost_denied",
        )
        refuses(
            lambda: cost_cmd(
                "trader",
                "create_accounting_book",
                {
                    "kind": "create_accounting_book",
                    "code": "denied_book",
                    "name": "Denied",
                    "legalEntityId": entity_id,
                    "legalEntityRevision": entity_rev,
                    "referenceCatalogId": ref_cat,
                    "referenceRevisionId": ref_rev,
                    "currencyCode": currency_code,
                    "tradingBookIds": [book_a],
                    "evidence": "Denied",
                },
                "2021-01-15T06:00:00Z",
            ),
            "crude_parcel_cost_denied",
        )
        # Historical knowledge mode refuses finance writes cleanly (422 historical_read_only).
        fin_gov("policy_preparer")
        fin_client.call("profile", {"profile": "policy_preparer"})
        hist_err = fin_client.call(
            "crude/parcel-costs/accounting-books/record",
            {
                "context": {**parcel_ctx, "knowledgeMode": "historical"},
                "ownerId": fin_owners["policy_preparer"],
                "operationId": str(uuid4()),
                "effectiveAt": "2021-01-15T06:00:00Z",
                "command": {
                    "kind": "create_accounting_book",
                    "code": "hist_denied_book",
                    "name": "Historical Denied",
                    "legalEntityId": entity_id,
                    "legalEntityRevision": entity_rev,
                    "referenceCatalogId": ref_cat,
                    "referenceRevisionId": ref_rev,
                    "currencyCode": currency_code,
                    "tradingBookIds": [book_a],
                    "evidence": "Historical write refused",
                },
            },
            expected=422,
        )
        assert hist_err["code"] == "historical_read_only"
        print(
            "PASS native trader, non-finance allowlist and historical_read_only refused",
            flush=True,
        )

        # 4. Shared accounting book + four-eyes policy publication over live HTTP
        # (exact retry, D238 cross-actor semantic no-op privacy, coverage-change invalidation,
        # terminal withdrawal, policy-status lookup, and delegation self-approval defense!).
        book_op = str(uuid4())
        book_cmd: dict[str, object] = {
            "kind": "create_accounting_book",
            "code": "synth_accounting_usd",
            "name": "Synthetic Accounting USD",
            "legalEntityId": entity_id,
            "legalEntityRevision": entity_rev,
            "referenceCatalogId": ref_cat,
            "referenceRevisionId": ref_rev,
            "currencyCode": currency_code,
            "tradingBookIds": [book_a],
            "evidence": "F0 synthetic accounting book over SYNTH-TRADING-01",
        }
        book_resp = fin_write(
            "policy_preparer",
            "crude/parcel-costs/accounting-books/record",
            book_cmd,
            "2021-01-15T06:00:00Z",
            op_id=book_op,
        )
        assert book_resp["acknowledgement"] is False
        book_res = book_resp["outcome"]
        assert isinstance(book_res, dict)
        acct_book_id = str(book_res["accountingBookId"])
        assert (
            book_res["coverageRevision"] == 1 and book_res["populationGeneration"] == 1
        )
        # Exact HTTP retry returns acknowledgement=True and identical accountingBookId
        book_retry = fin_write(
            "policy_preparer",
            "crude/parcel-costs/accounting-books/record",
            book_cmd,
            "2021-01-15T06:00:00Z",
            op_id=book_op,
        )
        assert book_retry["acknowledgement"] is True
        # Cross-actor D238 semantic no-op returns Actor B's OWN operationId (never Actor A's!).
        noop_book_op = str(uuid4())
        book_noop = fin_write(
            "policy_approver",
            "crude/parcel-costs/accounting-books/record",
            {
                **book_cmd,
                "name": "  Synthetic Accounting USD  ",
                "evidence": "  F0 synthetic accounting book over SYNTH-TRADING-01  ",
            },
            "2021-01-15T06:00:00Z",
            op_id=noop_book_op,
        )
        assert book_noop["acknowledgement"] is True
        book_noop_out = book_noop["outcome"]
        assert isinstance(book_noop_out, dict)
        assert book_noop_out["operationId"] == noop_book_op
        assert book_noop_out["operationId"] != book_op
        assert book_noop_out["accountingBookId"] == acct_book_id
        # Actor B cannot view Actor A's private operationId via policy-status, only their own.
        other_stat = fin_client.call(
            "crude/parcel-costs/policy-status",
            {"ownerId": fin_owners["policy_approver"], "operationId": book_op},
        )
        assert other_stat["found"] is False
        own_noop_stat = fin_client.call(
            "crude/parcel-costs/policy-status",
            {"ownerId": fin_owners["policy_approver"], "operationId": noop_book_op},
        )
        assert (
            own_noop_stat["found"] is True
            and own_noop_stat["outcome"]["operationId"] == noop_book_op
        )
        # Policy-status endpoint returns actor-private command outcome for Actor A.
        fin_client.call("profile", {"profile": "policy_preparer"})
        pstat = fin_client.call(
            "crude/parcel-costs/policy-status",
            {"ownerId": fin_owners["policy_preparer"], "operationId": book_op},
        )
        assert pstat["found"] is True and pstat["kind"] == "create_accounting_book"

        digest = policy_digest(
            "synthetic_physical_historical_cost_v1",
            1,
            acct_book_id,
            1,
            ref_cat,
            ref_rev,
            currency_code,
            quantity_code,
            "currency_minor_units_to_even_v1",
            decimal_places,
            100,
            10000,
        )
        prop_resp = fin_write(
            "policy_preparer",
            "crude/parcel-costs/policies/propose",
            {
                "kind": "propose_cost_policy",
                "policyCode": "synthetic_physical_historical_cost_v1",
                "version": 1,
                "accountingBookId": acct_book_id,
                "expectedCoverageRevision": 1,
                "referenceCatalogId": ref_cat,
                "referenceRevisionId": ref_rev,
                "currencyCode": currency_code,
                "quantityCode": quantity_code,
                "roundingPolicy": "currency_minor_units_to_even_v1",
                "decimalPlaces": decimal_places,
                "maxLifetimeClaims": 100,
                "maxAcceptedFreightRevisions": 10000,
                "evidence": "F0 synthetic parcel cost profile v1",
            },
            "2021-01-15T06:05:00Z",
        )
        prop_res = prop_resp["outcome"]
        assert isinstance(prop_res, dict)
        assert prop_res["requestDigest"] == digest
        assert prop_res["accountingBookCoverageRevision"] == 1
        policy_id = str(prop_res["policyProposalId"])

        approve_body: dict[str, object] = {
            "kind": "approve_cost_policy",
            "policyProposalId": policy_id,
            "action": "publish",
            "expectedApprovalRevision": 0,
            "expectedDigest": digest,
            "evidence": "Publish policy v1",
        }
        # Same human self-approval refused over HTTP (403)
        self_app = fin_write(
            "policy_preparer",
            "crude/parcel-costs/policies/approve",
            approve_body,
            "2021-01-15T06:10:00Z",
            expected=403,
        )
        assert self_app["code"] == "crude_parcel_cost_self_approval"
        # Delegated agent of the same human (different actor_id, same delegator_id!) ALSO refused!
        refuses(
            lambda: cost_cmd(
                "preparer_agent",
                "approve_cost_policy",
                approve_body,
                "2021-01-15T06:10:00Z",
                login_kind="agent_credential",
                delegation=delegation_id,
            ),
            "crude_parcel_cost_self_approval",
        )
        # Wrong digest refused over HTTP (409)
        bad_dig = fin_write(
            "policy_approver",
            "crude/parcel-costs/policies/approve",
            {**approve_body, "expectedDigest": "0" * 64},
            "2021-01-15T06:10:00Z",
            expected=409,
        )
        assert bad_dig["code"] == "crude_parcel_cost_stale"
        # Distinct authorized human approves publication over HTTP (200)
        pub_res = fin_write(
            "policy_approver",
            "crude/parcel-costs/policies/approve",
            approve_body,
            "2021-01-15T06:10:00Z",
        )["outcome"]
        assert isinstance(pub_res, dict)
        assert pub_res["approvalRevision"] == 1 and pub_res["state"] == "published"
        # D238 semantic no-op on approve_cost_policy for approver, while preparer STILL gets 403!
        pub_noop_op = str(uuid4())
        pub_noop = fin_write(
            "policy_approver",
            "crude/parcel-costs/policies/approve",
            approve_body,
            "2021-01-15T06:10:00Z",
            op_id=pub_noop_op,
        )
        assert (
            pub_noop["acknowledgement"] is True
            and fin_outcome(pub_noop)["operationId"] == pub_noop_op
        )
        self_noop = fin_write(
            "policy_preparer",
            "crude/parcel-costs/policies/approve",
            approve_body,
            "2021-01-15T06:10:00Z",
            expected=403,
        )
        assert self_noop["code"] == "crude_parcel_cost_self_approval"

        # Governance integrity checks on a dedicated book:
        # (a) Advancing book coverage invalidates a pending proposal (409 stale at publish time).
        # (b) Withdrawing a published policy is terminal (re-publish refuses 409 conflict).
        gov_book_id = str(
            fin_outcome(
                fin_write(
                    "policy_preparer",
                    "crude/parcel-costs/accounting-books/record",
                    {
                        "kind": "create_accounting_book",
                        "code": "synth_accounting_gov_test",
                        "name": "Synthetic Accounting Gov Test",
                        "legalEntityId": entity_id,
                        "legalEntityRevision": entity_rev,
                        "referenceCatalogId": ref_cat,
                        "referenceRevisionId": ref_rev,
                        "currencyCode": currency_code,
                        "tradingBookIds": [book_a],
                        "evidence": "Dedicated governance integrity test book",
                    },
                    "2021-01-15T06:12:00Z",
                )
            )["accountingBookId"]
        )
        stale_prop_digest = policy_digest(
            "synthetic_physical_historical_cost_v1",
            1,
            gov_book_id,
            1,
            ref_cat,
            ref_rev,
            currency_code,
            quantity_code,
            "currency_minor_units_to_even_v1",
            decimal_places,
            100,
            10000,
        )
        stale_prop_id = str(
            fin_outcome(
                fin_write(
                    "policy_preparer",
                    "crude/parcel-costs/policies/propose",
                    {
                        "kind": "propose_cost_policy",
                        "policyCode": "synthetic_physical_historical_cost_v1",
                        "version": 1,
                        "accountingBookId": gov_book_id,
                        "expectedCoverageRevision": 1,
                        "referenceCatalogId": ref_cat,
                        "referenceRevisionId": ref_rev,
                        "currencyCode": currency_code,
                        "quantityCode": quantity_code,
                        "roundingPolicy": "currency_minor_units_to_even_v1",
                        "decimalPlaces": decimal_places,
                        "maxLifetimeClaims": 100,
                        "maxAcceptedFreightRevisions": 10000,
                        "evidence": "Pending proposal pinned to coverage rev 1",
                    },
                    "2021-01-15T06:13:00Z",
                )
            )["policyProposalId"]
        )
        # No-change duplicate tradingBookIds refuses 409 conflict (cannot inflate generation).
        no_chg_cov = fin_write(
            "policy_preparer",
            "crude/parcel-costs/accounting-books/coverage/record",
            {
                "kind": "revise_book_coverage",
                "accountingBookId": gov_book_id,
                "expectedCoverageRevision": 1,
                "tradingBookIds": [book_a],
                "evidence": "Duplicate unchanged coverage",
            },
            "2021-01-15T06:14:00Z",
            expected=409,
        )
        assert no_chg_cov["code"] == "crude_parcel_cost_conflict"
        # Advance coverage to rev 2 ([book_a, book_b]); now publishing stale_prop_id refuses 409 stale!
        fin_write(
            "policy_preparer",
            "crude/parcel-costs/accounting-books/coverage/record",
            {
                "kind": "revise_book_coverage",
                "accountingBookId": gov_book_id,
                "expectedCoverageRevision": 1,
                "tradingBookIds": [book_a, book_b],
                "evidence": "Expand coverage to rev 2",
            },
            "2021-01-15T06:15:00Z",
        )
        stale_pub_err = fin_write(
            "policy_approver",
            "crude/parcel-costs/policies/approve",
            {
                "kind": "approve_cost_policy",
                "policyProposalId": stale_prop_id,
                "action": "publish",
                "expectedApprovalRevision": 0,
                "expectedDigest": stale_prop_digest,
                "evidence": "Should fail because coverage advanced to rev 2",
            },
            "2021-01-15T06:16:00Z",
            expected=409,
        )
        assert stale_pub_err["code"] == "crude_parcel_cost_stale"
        # Propose v2 at rev 2, publish, withdraw, then confirm re-publish refuses 409 conflict!
        gov_v2_digest = policy_digest(
            "synthetic_physical_historical_cost_v1",
            2,
            gov_book_id,
            2,
            ref_cat,
            ref_rev,
            currency_code,
            quantity_code,
            "currency_minor_units_to_even_v1",
            decimal_places,
            100,
            10000,
        )
        gov_v2_id = str(
            fin_outcome(
                fin_write(
                    "policy_preparer",
                    "crude/parcel-costs/policies/propose",
                    {
                        "kind": "propose_cost_policy",
                        "policyCode": "synthetic_physical_historical_cost_v1",
                        "version": 2,
                        "accountingBookId": gov_book_id,
                        "expectedCoverageRevision": 2,
                        "referenceCatalogId": ref_cat,
                        "referenceRevisionId": ref_rev,
                        "currencyCode": currency_code,
                        "quantityCode": quantity_code,
                        "roundingPolicy": "currency_minor_units_to_even_v1",
                        "decimalPlaces": decimal_places,
                        "maxLifetimeClaims": 100,
                        "maxAcceptedFreightRevisions": 10000,
                        "evidence": "Proposal v2 pinned to coverage rev 2",
                    },
                    "2021-01-15T06:17:00Z",
                )
            )["policyProposalId"]
        )
        fin_write(
            "policy_approver",
            "crude/parcel-costs/policies/approve",
            {
                "kind": "approve_cost_policy",
                "policyProposalId": gov_v2_id,
                "action": "publish",
                "expectedApprovalRevision": 0,
                "expectedDigest": gov_v2_digest,
                "evidence": "Publish v2",
            },
            "2021-01-15T06:18:00Z",
        )
        fin_write(
            "policy_approver",
            "crude/parcel-costs/policies/approve",
            {
                "kind": "approve_cost_policy",
                "policyProposalId": gov_v2_id,
                "action": "withdraw",
                "expectedApprovalRevision": 1,
                "expectedDigest": gov_v2_digest,
                "evidence": "Withdraw v2 permanently",
            },
            "2021-01-15T06:19:00Z",
        )
        repub_err = fin_write(
            "policy_approver",
            "crude/parcel-costs/policies/approve",
            {
                "kind": "approve_cost_policy",
                "policyProposalId": gov_v2_id,
                "action": "publish",
                "expectedApprovalRevision": 2,
                "expectedDigest": gov_v2_digest,
                "evidence": "Should refuse re-publishing withdrawn policy",
            },
            "2021-01-15T06:20:00Z",
            expected=409,
        )
        assert repub_err["code"] == "crude_parcel_cost_conflict"

        # (c) Full AC28 enabled accountable human separation:
        # service identities, service-delegated agents, reverse ordering (agent->U1),
        # two U1 agents, same-actor reuse under U2, revoked delegation, disabled preparer,
        # and distinct delegated agents accountable to independent enabled humans U1/U2.
        gov_v3_digest = policy_digest(
            "synthetic_physical_historical_cost_v1",
            3,
            gov_book_id,
            2,
            ref_cat,
            ref_rev,
            currency_code,
            quantity_code,
            "currency_minor_units_to_even_v1",
            decimal_places,
            100,
            10000,
        )
        v3_propose_body: dict[str, object] = {
            "kind": "propose_cost_policy",
            "policyCode": "synthetic_physical_historical_cost_v1",
            "version": 3,
            "accountingBookId": gov_book_id,
            "expectedCoverageRevision": 2,
            "referenceCatalogId": ref_cat,
            "referenceRevisionId": ref_rev,
            "currencyCode": currency_code,
            "quantityCode": quantity_code,
            "roundingPolicy": "currency_minor_units_to_even_v1",
            "decimalPlaces": decimal_places,
            "maxLifetimeClaims": 100,
            "maxAcceptedFreightRevisions": 10000,
            "requestDigest": gov_v3_digest,
            "evidence": "Proposal v3 by delegated agent for AC28 separation",
        }
        # Service principal and service-delegated agent cannot supply an accountable human.
        refuses(
            lambda: cost_cmd(
                "policy_service",
                "propose_cost_policy",
                v3_propose_body,
                "2021-01-15T06:21:00Z",
                login_kind="service_credential",
            ),
            "crude_parcel_cost_denied",
        )
        refuses(
            lambda: cost_cmd(
                "service_agent",
                "propose_cost_policy",
                v3_propose_body,
                "2021-01-15T06:21:00Z",
                login_kind="agent_credential",
                delegation=ac28["delegation_svc"],
            ),
            "crude_parcel_cost_denied",
        )
        # Delegated agent of U1 (policy_preparer) proposes v3.
        v3_prop = cost_cmd(
            "preparer_agent",
            "propose_cost_policy",
            v3_propose_body,
            "2021-01-15T06:21:00Z",
            login_kind="agent_credential",
            delegation=ac28["delegation_u1_a1"],
        )
        gov_v3_id = str(v3_prop["policyProposalId"])
        v3_approve_body: dict[str, object] = {
            "kind": "approve_cost_policy",
            "policyProposalId": gov_v3_id,
            "action": "publish",
            "expectedApprovalRevision": 0,
            "expectedDigest": gov_v3_digest,
            "evidence": "Publish v3 via independent accountable human",
        }
        # Reverse ordering: direct U1 cannot publish a proposal prepared by U1's agent (403).
        rev_order_err = fin_write(
            "policy_preparer",
            "crude/parcel-costs/policies/approve",
            v3_approve_body,
            "2021-01-15T06:22:00Z",
            expected=403,
        )
        assert rev_order_err["code"] == "crude_parcel_cost_self_approval"
        # Two distinct agents both delegated by U1 cannot self-approve.
        refuses(
            lambda: cost_cmd(
                "preparer_agent_2",
                "approve_cost_policy",
                v3_approve_body,
                "2021-01-15T06:22:00Z",
                login_kind="agent_credential",
                delegation=ac28["delegation_u1_a2"],
            ),
            "crude_parcel_cost_self_approval",
        )
        # Reusing the same agent actor even under U2's delegation still refuses self-approval.
        refuses(
            lambda: cost_cmd(
                "preparer_agent",
                "approve_cost_policy",
                v3_approve_body,
                "2021-01-15T06:22:00Z",
                login_kind="agent_credential",
                delegation=ac28["delegation_u2_reused_a1"],
            ),
            "crude_parcel_cost_self_approval",
        )
        # Service principal, service-delegated agent and revoked delegation all refuse publish.
        refuses(
            lambda: cost_cmd(
                "policy_service",
                "approve_cost_policy",
                v3_approve_body,
                "2021-01-15T06:22:00Z",
                login_kind="service_credential",
            ),
            "crude_parcel_cost_denied",
        )
        refuses(
            lambda: cost_cmd(
                "service_agent",
                "approve_cost_policy",
                v3_approve_body,
                "2021-01-15T06:22:00Z",
                login_kind="agent_credential",
                delegation=ac28["delegation_svc"],
            ),
            "crude_parcel_cost_denied",
        )
        refuses(
            lambda: cost_cmd(
                "approver_agent",
                "approve_cost_policy",
                v3_approve_body,
                "2021-01-15T06:22:00Z",
                login_kind="agent_credential",
                delegation=ac28["delegation_u2_revoked"],
            ),
            "read_source_denied",
        )
        v3_approve_payload = json.dumps(v3_approve_body).replace("'", "''")
        refuses(
            lambda: sql_call(
                "approver_agent",
                f"SELECT security.record_crude_parcel_cost_command('{catalog}','{uuid4()}','approve_cost_policy',"
                f"'{v3_approve_payload}'::jsonb,'2021-01-15T06:22:00Z','{uuid4()}')::text",
                login_kind="agent_credential",
                delegation=ac28["delegation_u2_revoked"],
            ),
            "crude_parcel_cost_denied",
        )
        # Distinct delegated agent accountable to enabled human U2 publishes v3 cleanly!
        v3_pub = cost_cmd(
            "approver_agent",
            "approve_cost_policy",
            v3_approve_body,
            "2021-01-15T06:22:00Z",
            login_kind="agent_credential",
            delegation=ac28["delegation_u2_a"],
        )
        assert v3_pub["approvalRevision"] == 1 and v3_pub["state"] == "published"
        # Service principal cannot withdraw a published policy either.
        refuses(
            lambda: cost_cmd(
                "policy_service",
                "approve_cost_policy",
                {
                    **v3_approve_body,
                    "action": "withdraw",
                    "expectedApprovalRevision": 1,
                    "evidence": "Service withdrawal must refuse",
                },
                "2021-01-15T06:23:00Z",
                login_kind="service_credential",
            ),
            "crude_parcel_cost_denied",
        )
        # Disabling the preparer human before publication prevents publishing that proposal.
        gov_v4_digest = policy_digest(
            "synthetic_physical_historical_cost_v1",
            4,
            gov_book_id,
            2,
            ref_cat,
            ref_rev,
            currency_code,
            quantity_code,
            "currency_minor_units_to_even_v1",
            decimal_places,
            100,
            10000,
        )
        v4_prop = cost_cmd(
            "disabled_preparer",
            "propose_cost_policy",
            {
                **v3_propose_body,
                "version": 4,
                "requestDigest": gov_v4_digest,
                "evidence": "Proposal v4 before preparer disablement",
            },
            "2021-01-15T06:23:00Z",
        )
        query(
            "BEGIN;"
            "UPDATE security.epoch SET generation=generation+1 WHERE id=true;"
            f"UPDATE security.principals SET enabled=false WHERE id='{disabled_preparer_id}';"
            "COMMIT;"
        )
        dis_pub_err = fin_write(
            "policy_approver",
            "crude/parcel-costs/policies/approve",
            {
                "kind": "approve_cost_policy",
                "policyProposalId": str(v4_prop["policyProposalId"]),
                "action": "publish",
                "expectedApprovalRevision": 0,
                "expectedDigest": gov_v4_digest,
                "evidence": "Publish proposal from disabled preparer must refuse",
            },
            "2021-01-15T06:24:00Z",
            expected=403,
        )
        assert dis_pub_err["code"] == "crude_parcel_cost_denied"

        gov_check = fin_gov("cost_reader")["governance"]
        assert isinstance(gov_check, dict)
        assert len(gov_check["accountingBooks"]) == 2
        main_pol = next(
            p
            for p in gov_check["policyProposals"]
            if p["policyProposalId"] == policy_id
        )
        assert (
            main_pol["state"] == "published"
            and main_pol["accountingBookCoverageRevision"] == 1
            and main_pol["preparerActorId"] == preparer_id
            and main_pol["preparerAccountableId"] == preparer_id
            and main_pol["approverActorId"] == approver_id
            and main_pol["approverAccountableId"] == approver_id
        )
        v3_pol = next(
            p
            for p in gov_check["policyProposals"]
            if p["policyProposalId"] == gov_v3_id
        )
        assert (
            v3_pol["state"] == "published"
            and v3_pol["preparerActorId"] == ac28["preparer_agent_id"]
            and v3_pol["preparerAccountableId"] == preparer_id
            and v3_pol["approverActorId"] == ac28["approver_agent_id"]
            and v3_pol["approverAccountableId"] == approver_id
        )
        print(
            "PASS live HTTP governance, D238 no-op privacy, coverage pinning, terminal withdrawal & full AC28 accountable human separation",
            flush=True,
        )

        # Helper to drive D533 parcels via HTTP as native trader
        dir_resp = client.call("crude/parcels/directory", {"context": parcel_ctx})
        owner_id = str(dir_resp["ownerId"])
        dp = dir_resp["choices"]["deliveryPoints"][0]

        def parcel_write(cmd: dict[str, object], eff: str) -> dict[str, object]:
            response = client.call(
                "crude/parcels/record",
                {
                    "context": parcel_ctx,
                    "ownerId": owner_id,
                    "operationId": str(uuid4()),
                    "effectiveAt": eff,
                    "command": cmd,
                },
            )
            outcome = response["outcome"]
            assert isinstance(outcome, dict)
            return outcome

        def create_parcel(key: str, qty: str, eff: str) -> tuple[str, int]:
            out = parcel_write(
                {
                    "kind": "create",
                    "parcelKey": key,
                    "transportMode": "marine_vessel",
                    "legalEntityId": entity_id,
                    "legalEntityRevision": entity_rev,
                    "deliveryReferenceCatalogId": dp["deliveryReferenceCatalogId"],
                    "deliveryReferenceRevisionId": dp["deliveryReferenceRevisionId"],
                    "commodityCode": dp["commodityCode"],
                    "gradeCode": dp["gradeCode"],
                    "originFacilityCode": dp["facilityCode"],
                    "originCustodyPointCode": dp["custodyPointCode"],
                    "destinationFacilityCode": dp["facilityCode"],
                    "destinationCustodyPointCode": dp["custodyPointCode"],
                    "stage": "scheduled",
                    "liftingFrom": "2021-01-01T00:00:00Z",
                    "liftingTo": "2021-01-10T00:00:00Z",
                    "quantity": qty,
                    "carrierReference": "MT-SYNTH-01",
                    "discrepancyTolerancePercent": "0.25",
                    "evidence": "Scheduled cargo",
                },
                eff,
            )
            return str(out["parcelId"]), int(str(out["stateVersion"]))

        def op_cmd(
            trade: str, key: str, eff: str, **extra: object
        ) -> dict[str, object]:
            ver = int(
                client.call(
                    "crude/operations/read", {"context": ctx_ops, "tradeId": trade}
                )["version"]
            )
            return {
                "context": ctx_ops,
                "tradeId": trade,
                "expectedRevision": 1,
                "expectedVersion": ver,
                "operationId": str(uuid4()),
                "businessKey": key,
                "profile": "physical_crude_receipt_cash_v1",
                "effectiveAt": eff,
                "evidence": "Certified custody event",
                **extra,
            }

        # 5. Unenrolled cross-book BOOK_A -> BOOK_B baseline still works; enrolling it refuses (CP22).
        cross_parcel, cross_ver = create_parcel(
            "PARCEL-CROSS-BOOK", "10000", "2021-01-15T07:00:00Z"
        )
        cross_plan = parcel_write(
            {
                "kind": "allocate",
                "parcelId": cross_parcel,
                "expectedStateVersion": cross_ver,
                "expectedAllocationPlanId": None,
                "lines": [
                    {
                        "role": "supply",
                        "custodySide": "origin",
                        "tradeId": p_cross,
                        "tradeRevision": 1,
                        "quantity": "10000",
                    },
                    {
                        "role": "sale",
                        "custodySide": "destination",
                        "tradeId": s_cross,
                        "tradeRevision": 1,
                        "quantity": "10000",
                    },
                ],
                "evidence": "Unenrolled cross-book plan",
            },
            "2021-01-15T07:05:00Z",
        )
        cross_plan_id = str(cross_plan["allocationPlanId"])
        cross_lines = client.call(
            "crude/parcels/read", {"context": parcel_ctx, "parcelId": cross_parcel}
        )["allocationPlans"][-1]["lines"]
        sup_ord = next(x["ordinal"] for x in cross_lines if x["role"] == "supply")
        sale_ord = next(x["ordinal"] for x in cross_lines if x["role"] == "sale")
        cross_rec = client.call(
            "crude/operations/receipt",
            op_cmd(
                p_cross,
                "cross-rec",
                "2021-01-15T07:10:00Z",
                quantity="10000",
                titleTransferred=True,
                disposition="owned_inventory",
                saleTradeId=None,
                saleRevision=None,
                parcelAllocations=[{"planId": cross_plan_id, "ordinal": sup_ord}],
            ),
        )["eventId"]
        client.call(
            "crude/operations/allocation",
            op_cmd(
                p_cross,
                "cross-alloc",
                "2021-01-15T07:15:00Z",
                receiptId=cross_rec,
                quantity="10000",
                saleTradeId=s_cross,
                saleRevision=1,
                parcelAllocations=[{"planId": cross_plan_id, "ordinal": sale_ord}],
            ),
        )
        cross_state_ver = int(
            client.call(
                "crude/parcels/read", {"context": parcel_ctx, "parcelId": cross_parcel}
            )["stateVersion"]
        )
        cross_err = fin_write(
            "cost_controller",
            "crude/parcel-costs/enroll",
            {
                "kind": "enroll_parcel_cost",
                "parcelId": cross_parcel,
                "expectedParcelStateVersion": cross_state_ver,
                "accountingBookId": acct_book_id,
                "expectedCoverageRevision": 1,
                "policyProposalId": policy_id,
                "expectedPolicyApprovalRevision": 1,
                "evidence": "Should refuse cross-book reservation",
            },
            "2021-01-15T07:20:00Z",
            expected=422,
        )
        assert cross_err["code"] == "crude_parcel_cost_book"
        print(
            "PASS unenrolled cross-book preserved; enrolling cross-book refused over HTTP (CP22)",
            flush=True,
        )

        # Handling-fee purchase also refuses enrollment (CP20/F0 consumer boundary).
        fee_parcel, fee_ver = create_parcel(
            "PARCEL-FEE", "10000", "2021-01-15T07:00:00Z"
        )
        fee_plan_id = str(
            parcel_write(
                {
                    "kind": "allocate",
                    "parcelId": fee_parcel,
                    "expectedStateVersion": fee_ver,
                    "expectedAllocationPlanId": None,
                    "lines": [
                        {
                            "role": "supply",
                            "custodySide": "origin",
                            "tradeId": p_fee,
                            "tradeRevision": 1,
                            "quantity": "10000",
                        },
                        {
                            "role": "owned_inventory",
                            "custodySide": "destination",
                            "tradeId": None,
                            "tradeRevision": None,
                            "quantity": "10000",
                        },
                    ],
                    "evidence": "Handling-fee parcel",
                },
                "2021-01-15T07:05:00Z",
            )["allocationPlanId"]
        )
        fee_sup_ord = next(
            x["ordinal"]
            for x in client.call(
                "crude/parcels/read", {"context": parcel_ctx, "parcelId": fee_parcel}
            )["allocationPlans"][-1]["lines"]
            if x["role"] == "supply"
        )
        client.call(
            "crude/operations/receipt",
            op_cmd(
                p_fee,
                "fee-rec",
                "2021-01-15T07:10:00Z",
                quantity="10000",
                titleTransferred=True,
                disposition="owned_inventory",
                saleTradeId=None,
                saleRevision=None,
                parcelAllocations=[{"planId": fee_plan_id, "ordinal": fee_sup_ord}],
            ),
        )
        fee_ver2 = int(
            client.call(
                "crude/parcels/read", {"context": parcel_ctx, "parcelId": fee_parcel}
            )["stateVersion"]
        )
        fee_err = fin_write(
            "cost_controller",
            "crude/parcel-costs/enroll",
            {
                "kind": "enroll_parcel_cost",
                "parcelId": fee_parcel,
                "expectedParcelStateVersion": fee_ver2,
                "accountingBookId": acct_book_id,
                "expectedCoverageRevision": 1,
                "policyProposalId": policy_id,
                "expectedPolicyApprovalRevision": 1,
                "evidence": "Should refuse handling fee",
            },
            "2021-01-15T07:20:00Z",
            expected=422,
        )
        assert fee_err["code"] == "crude_parcel_cost_ineligible"

        # Unlinked native reservation refuses enrollment; preexisting dispatch also refuses enrollment.
        ul_parcel, ul_ver = create_parcel(
            "PARCEL-UNLINK", "10000", "2021-01-15T07:00:00Z"
        )
        ul_plan_id = str(
            parcel_write(
                {
                    "kind": "allocate",
                    "parcelId": ul_parcel,
                    "expectedStateVersion": ul_ver,
                    "expectedAllocationPlanId": None,
                    "lines": [
                        {
                            "role": "supply",
                            "custodySide": "origin",
                            "tradeId": p_unlink,
                            "tradeRevision": 1,
                            "quantity": "10000",
                        },
                        {
                            "role": "owned_inventory",
                            "custodySide": "destination",
                            "tradeId": None,
                            "tradeRevision": None,
                            "quantity": "10000",
                        },
                    ],
                    "evidence": "Parcel for unlinked reservation & preexisting dispatch checks",
                },
                "2021-01-15T07:05:00Z",
            )["allocationPlanId"]
        )
        ul_lines = client.call(
            "crude/parcels/read", {"context": parcel_ctx, "parcelId": ul_parcel}
        )["allocationPlans"][-1]["lines"]
        ul_sup_ord = next(x["ordinal"] for x in ul_lines if x["role"] == "supply")
        ul_rec_id = str(
            client.call(
                "crude/operations/receipt",
                op_cmd(
                    p_unlink,
                    "ul-rec",
                    "2021-01-15T07:10:00Z",
                    quantity="10000",
                    titleTransferred=True,
                    disposition="owned_inventory",
                    saleTradeId=None,
                    saleRevision=None,
                    parcelAllocations=[{"planId": ul_plan_id, "ordinal": ul_sup_ord}],
                ),
            )["eventId"]
        )
        ul_alloc_id = str(
            client.call(
                "crude/operations/allocation",
                op_cmd(
                    p_unlink,
                    "ul-alloc-unlinked",
                    "2021-01-15T07:12:00Z",
                    receiptId=ul_rec_id,
                    quantity="10000",
                    saleTradeId=s_unlink,
                    saleRevision=1,
                ),
            )["eventId"]
        )
        ul_ver2 = int(
            client.call(
                "crude/parcels/read", {"context": parcel_ctx, "parcelId": ul_parcel}
            )["stateVersion"]
        )
        ul_err = fin_write(
            "cost_controller",
            "crude/parcel-costs/enroll",
            {
                "kind": "enroll_parcel_cost",
                "parcelId": ul_parcel,
                "expectedParcelStateVersion": ul_ver2,
                "accountingBookId": acct_book_id,
                "expectedCoverageRevision": 1,
                "policyProposalId": policy_id,
                "expectedPolicyApprovalRevision": 1,
                "evidence": "Should refuse unlinked reservation",
            },
            "2021-01-15T07:20:00Z",
            expected=422,
        )
        assert ul_err["code"] == "crude_parcel_cost_unlinked_reservation"
        # Adopt the reservation via D533 plan replacement, then record a dispatch BEFORE enrollment:
        # enrollment must refuse preexisting dispatch!
        parcel_write(
            {
                "kind": "allocate",
                "parcelId": ul_parcel,
                "expectedStateVersion": ul_ver2,
                "expectedAllocationPlanId": ul_plan_id,
                "lines": [
                    {
                        "role": "supply",
                        "custodySide": "origin",
                        "tradeId": p_unlink,
                        "tradeRevision": 1,
                        "quantity": "10000",
                        "nativeEventId": ul_rec_id,
                    },
                    {
                        "role": "sale",
                        "custodySide": "destination",
                        "tradeId": s_unlink,
                        "tradeRevision": 1,
                        "quantity": "10000",
                        "nativeEventId": ul_alloc_id,
                    },
                ],
                "evidence": "Adopt native reservation before dispatch",
            },
            "2021-01-15T07:14:00Z",
        )
        client.call(
            "crude/operations/dispatch",
            op_cmd(
                p_unlink,
                "ul-preexisting-dispatch",
                "2021-01-15T07:16:00Z",
                receiptId=ul_rec_id,
                allocationId=ul_alloc_id,
                quantity="4000",
                titleTransferred=True,
            ),
        )
        ul_ver3 = int(
            client.call(
                "crude/parcels/read", {"context": parcel_ctx, "parcelId": ul_parcel}
            )["stateVersion"]
        )
        disp_err = fin_write(
            "cost_controller",
            "crude/parcel-costs/enroll",
            {
                "kind": "enroll_parcel_cost",
                "parcelId": ul_parcel,
                "expectedParcelStateVersion": ul_ver3,
                "accountingBookId": acct_book_id,
                "expectedCoverageRevision": 1,
                "policyProposalId": policy_id,
                "expectedPolicyApprovalRevision": 1,
                "evidence": "Should refuse preexisting dispatch",
            },
            "2021-01-15T07:20:00Z",
            expected=422,
        )
        assert disp_err["code"] == "crude_parcel_cost_ineligible"

        # Split parcel and onward_delivery receipt both refuse enrollment (CP19/F0).
        sp_parcel, sp_ver = create_parcel(
            "PARCEL-SPLIT", "10000", "2021-01-15T07:00:00Z"
        )
        sp_split_out = parcel_write(
            {
                "kind": "split",
                "parcelId": sp_parcel,
                "expectedStateVersion": sp_ver,
                "childParcelKey": "PARCEL-SPLIT-CHILD",
                "childTransportMode": "marine_vessel",
                "childOriginFacilityCode": dp["facilityCode"],
                "childOriginCustodyPointCode": dp["custodyPointCode"],
                "childDestinationFacilityCode": dp["facilityCode"],
                "childDestinationCustodyPointCode": dp["custodyPointCode"],
                "childLiftingFrom": "2021-01-01T00:00:00Z",
                "childLiftingTo": "2021-01-10T00:00:00Z",
                "quantity": "4000",
                "carrierReference": "MT-SYNTH-01",
                "discrepancyTolerancePercent": None,
                "evidence": "Split before enrollment",
            },
            "2021-01-15T07:05:00Z",
        )
        sp_child = str(sp_split_out["childParcelId"])
        sp_child_ver = int(
            client.call(
                "crude/parcels/read", {"context": parcel_ctx, "parcelId": sp_child}
            )["stateVersion"]
        )
        sp_err = fin_write(
            "cost_controller",
            "crude/parcel-costs/enroll",
            {
                "kind": "enroll_parcel_cost",
                "parcelId": sp_child,
                "expectedParcelStateVersion": sp_child_ver,
                "accountingBookId": acct_book_id,
                "expectedCoverageRevision": 1,
                "policyProposalId": policy_id,
                "expectedPolicyApprovalRevision": 1,
                "evidence": "Should refuse split child parcel",
            },
            "2021-01-15T07:20:00Z",
            expected=422,
        )
        assert sp_err["code"] == "crude_parcel_cost_ineligible"

        ow_parcel, ow_ver = create_parcel(
            "PARCEL-ONWARD", "10000", "2021-01-15T07:00:00Z"
        )
        ow_plan_id = str(
            parcel_write(
                {
                    "kind": "allocate",
                    "parcelId": ow_parcel,
                    "expectedStateVersion": ow_ver,
                    "expectedAllocationPlanId": None,
                    "lines": [
                        {
                            "role": "supply",
                            "custodySide": "origin",
                            "tradeId": p_onward,
                            "tradeRevision": 1,
                            "quantity": "10000",
                        },
                        {
                            "role": "sale",
                            "custodySide": "destination",
                            "tradeId": s_onward,
                            "tradeRevision": 1,
                            "quantity": "10000",
                        },
                    ],
                    "evidence": "Onward delivery parcel",
                },
                "2021-01-15T07:05:00Z",
            )["allocationPlanId"]
        )
        ow_lines = client.call(
            "crude/parcels/read", {"context": parcel_ctx, "parcelId": ow_parcel}
        )["allocationPlans"][-1]["lines"]
        ow_sup_ord = next(x["ordinal"] for x in ow_lines if x["role"] == "supply")
        ow_sale_ord = next(x["ordinal"] for x in ow_lines if x["role"] == "sale")
        client.call(
            "crude/operations/receipt",
            op_cmd(
                p_onward,
                "ow-rec",
                "2021-01-15T07:10:00Z",
                quantity="10000",
                titleTransferred=True,
                disposition="onward_delivery",
                saleTradeId=s_onward,
                saleRevision=1,
                parcelAllocations=[
                    {"planId": ow_plan_id, "ordinal": ow_sup_ord},
                    {"planId": ow_plan_id, "ordinal": ow_sale_ord},
                ],
            ),
        )
        ow_ver2 = int(
            client.call(
                "crude/parcels/read", {"context": parcel_ctx, "parcelId": ow_parcel}
            )["stateVersion"]
        )
        ow_err = fin_write(
            "cost_controller",
            "crude/parcel-costs/enroll",
            {
                "kind": "enroll_parcel_cost",
                "parcelId": ow_parcel,
                "expectedParcelStateVersion": ow_ver2,
                "accountingBookId": acct_book_id,
                "expectedCoverageRevision": 1,
                "policyProposalId": policy_id,
                "expectedPolicyApprovalRevision": 1,
                "evidence": "Should refuse onward_delivery receipt",
            },
            "2021-01-15T07:20:00Z",
            expected=422,
        )
        assert ow_err["code"] == "crude_parcel_cost_ineligible"
        print(
            "PASS negative enrollment guards (handling fee, unlinked reservation, preexisting dispatch, split, onward_delivery)",
            flush=True,
        )

        # 6. Main F2 enrolled parcel flow (100k @ 70 in BOOK_A, initial S1 40k reservation).
        main_parcel, main_ver = create_parcel(
            "PARCEL-F2-MAIN", "100000", "2021-01-15T08:00:00Z"
        )
        # Before enrollment, structuralConstraints reports enrolled=False, structuralRevision=0.
        pre_parcel = client.call(
            "crude/parcels/read", {"context": parcel_ctx, "parcelId": main_parcel}
        )
        assert pre_parcel["structuralConstraints"]["enrolled"] is False
        assert pre_parcel["structuralConstraints"]["structuralRevision"] == 0

        plan1_id = str(
            parcel_write(
                {
                    "kind": "allocate",
                    "parcelId": main_parcel,
                    "expectedStateVersion": main_ver,
                    "expectedAllocationPlanId": None,
                    "lines": [
                        {
                            "role": "supply",
                            "custodySide": "origin",
                            "tradeId": p_main,
                            "tradeRevision": 1,
                            "quantity": "100000",
                        },
                        {
                            "role": "sale",
                            "custodySide": "destination",
                            "tradeId": s1,
                            "tradeRevision": 1,
                            "quantity": "40000",
                        },
                        {
                            "role": "owned_inventory",
                            "custodySide": "destination",
                            "tradeId": None,
                            "tradeRevision": None,
                            "quantity": "60000",
                        },
                    ],
                    "evidence": "Plan with S1 40k and 60k stock",
                },
                "2021-01-15T08:10:00Z",
            )["allocationPlanId"]
        )
        p1_lines = client.call(
            "crude/parcels/read", {"context": parcel_ctx, "parcelId": main_parcel}
        )["allocationPlans"][-1]["lines"]
        p1_sup_ord = next(x["ordinal"] for x in p1_lines if x["role"] == "supply")
        p1_sale_ord = next(x["ordinal"] for x in p1_lines if x["role"] == "sale")

        r1_id = str(
            client.call(
                "crude/operations/receipt",
                op_cmd(
                    p_main,
                    "main-rec",
                    "2021-01-15T08:20:00Z",
                    quantity="100000",
                    titleTransferred=True,
                    disposition="owned_inventory",
                    saleTradeId=None,
                    saleRevision=None,
                    parcelAllocations=[{"planId": plan1_id, "ordinal": p1_sup_ord}],
                ),
            )["eventId"]
        )
        a1_id = str(
            client.call(
                "crude/operations/allocation",
                op_cmd(
                    p_main,
                    "alloc-s1",
                    "2021-01-15T08:30:00Z",
                    receiptId=r1_id,
                    quantity="40000",
                    saleTradeId=s1,
                    saleRevision=1,
                    parcelAllocations=[{"planId": plan1_id, "ordinal": p1_sale_ord}],
                ),
            )["eventId"]
        )
        pre_enroll_ctx = sql_call(
            "cost_reader",
            f"SELECT security.resolve_operation_context('{catalog}','2021-01-15',NULL)::text",
        )

        # Issue purchase consideration invoice INV-A (7,000,000) before enrollment.
        inv_a_req = op_cmd(
            p_main,
            "inv-a",
            "2021-01-15T08:40:00Z",
            receiptId=r1_id,
            component="consideration",
            decimalPlaces=decimal_places,
            roundingPolicy="crude_cumulative_receipt_cash_v1",
        )
        inv_a_prev = client.call("crude/operations/invoice/preview", inv_a_req)
        assert inv_a_prev["amount"] == "7000000"
        inv_a_id = str(
            client.call(
                "crude/operations/invoice/issue",
                {**inv_a_req, "previewHash": inv_a_prev["previewHash"]},
            )["eventId"]
        )

        # Enroll PARCEL-F2-MAIN via cost_controller over live HTTP
        enroll_ver = int(
            client.call(
                "crude/parcels/read", {"context": parcel_ctx, "parcelId": main_parcel}
            )["stateVersion"]
        )
        enroll_op = str(uuid4())
        enroll_body: dict[str, object] = {
            "kind": "enroll_parcel_cost",
            "parcelId": main_parcel,
            "expectedParcelStateVersion": enroll_ver,
            "accountingBookId": acct_book_id,
            "expectedCoverageRevision": 1,
            "policyProposalId": policy_id,
            "expectedPolicyApprovalRevision": 1,
            "evidence": "Enroll whole 100k owned receipt before dispatch",
        }
        enroll_resp = fin_write(
            "cost_controller",
            "crude/parcel-costs/enroll",
            enroll_body,
            "2021-01-15T09:00:00Z",
            op_id=enroll_op,
        )
        assert enroll_resp["acknowledgement"] is False
        enroll_res = enroll_resp["outcome"]
        assert isinstance(enroll_res, dict)
        assert enroll_res["changed"] is True
        assert enroll_res["structuralRevision"] == 1
        assert enroll_res["populationGeneration"] == 2
        # Exact HTTP retry returns acknowledgement=True, changed=False and does not bump generation
        retry_resp = fin_write(
            "cost_controller",
            "crude/parcel-costs/enroll",
            enroll_body,
            "2021-01-15T09:00:00Z",
            op_id=enroll_op,
        )
        retry_res = retry_resp["outcome"]
        assert isinstance(retry_res, dict)
        assert (
            retry_resp["acknowledgement"] is True
            and retry_res["changed"] is False
            and retry_res["enrollmentId"] == enroll_res["enrollmentId"]
        )
        # Actor-private status endpoint returns enrollment outcome
        estat = fin_client.call(
            "crude/parcel-costs/status",
            {"ownerId": fin_owners["cost_controller"], "operationId": enroll_op},
        )
        assert estat["found"] is True and estat["kind"] == "enroll_parcel_cost"
        # Different enrollment on same parcel refuses (409)
        dup_err = fin_write(
            "cost_controller",
            "crude/parcel-costs/enroll",
            {**enroll_body, "evidence": "Duplicate attempt"},
            "2021-01-15T09:05:00Z",
            expected=409,
        )
        assert dup_err["code"] == "crude_parcel_cost_conflict"
        print(
            "PASS live HTTP parcel cost enrollment, status, exact retry and duplicate refusal (F2)",
            flush=True,
        )

        # 7. Native structural view (CP24): exposes ONLY disclosed structural constraints.
        post_parcel = client.call(
            "crude/parcels/read", {"context": parcel_ctx, "parcelId": main_parcel}
        )
        sc_view = post_parcel["structuralConstraints"]
        assert sc_view["enrolled"] is True
        assert sc_view["structuralRevision"] == 1
        assert sc_view["requiredQuantity"] == "100000"
        assert sc_view["allowedTradingBookId"] == book_a
        for forbidden in (
            "accountingBookId",
            "policyProposalId",
            "populationGeneration",
            "bookPopulationGeneration",
            "admittedCost",
        ):
            assert forbidden not in sc_view, f"Leaked hidden finance field: {forbidden}"

        post_trade = client.call(
            "crude/operations/read", {"context": ctx_ops, "tradeId": p_main}
        )
        assert len(post_trade["structuralConstraints"]) == 1
        assert post_trade["structuralConstraints"][0]["receiptId"] == r1_id
        assert post_trade["structuralConstraints"][0]["structuralRevision"] == 1
        assert "accountingBookId" not in post_trade["structuralConstraints"][0]

        # Stale expectedStructuralRevision=0 refuses (409), while 1 succeeds!
        client.call(
            "crude/parcels/record",
            {
                "context": parcel_ctx,
                "ownerId": owner_id,
                "operationId": str(uuid4()),
                "effectiveAt": "2021-01-15T09:10:00Z",
                "command": {
                    "kind": "stage",
                    "parcelId": main_parcel,
                    "expectedStateVersion": post_parcel["stateVersion"],
                    "expectedStageRevision": 1,
                    "expectedStructuralRevision": 0,
                    "stage": "in_transit",
                    "liftingFrom": "2021-01-01T00:00:00Z",
                    "liftingTo": "2021-01-10T00:00:00Z",
                    "quantity": "100000",
                    "carrierReference": "MT-SYNTH-01",
                    "discrepancyTolerancePercent": "0.25",
                    "evidence": "Stale structural rev",
                },
            },
            expected=409,
        )
        # Backdated parcel write (08:55Z: AFTER native 08:10Z plan1 head, BEFORE disclosed 09:00Z enrollment)
        # MUST refuse via crude_parcel_cost_check_structural_rev (422 crude_parcel_backdated_unsupported)!
        back_err = client.call(
            "crude/parcels/record",
            {
                "context": parcel_ctx,
                "ownerId": owner_id,
                "operationId": str(uuid4()),
                "effectiveAt": "2021-01-15T08:55:00Z",
                "command": {
                    "kind": "stage",
                    "parcelId": main_parcel,
                    "expectedStateVersion": post_parcel["stateVersion"],
                    "expectedStageRevision": 1,
                    "expectedStructuralRevision": 1,
                    "stage": "in_transit",
                    "liftingFrom": "2021-01-01T00:00:00Z",
                    "liftingTo": "2021-01-10T00:00:00Z",
                    "quantity": "100000",
                    "carrierReference": "MT-SYNTH-01",
                    "discrepancyTolerancePercent": "0.25",
                    "evidence": "Should refuse backdating before disclosed enrollment",
                },
            },
            expected=422,
        )
        assert back_err["code"] == "crude_parcel_backdated_unsupported"
        # Dispatch earlier than disclosed enrollment instant (08:50Z: AFTER native 08:40Z inv-a,
        # BEFORE disclosed 09:00Z enrollment) MUST refuse via crude_parcel_cost_lifecycle_hook (422 crude_parcel_cost_scope)!
        early_disp = client.call(
            "crude/operations/dispatch",
            op_cmd(
                p_main,
                "disp-before-enroll",
                "2021-01-15T08:50:00Z",
                receiptId=r1_id,
                allocationId=a1_id,
                quantity="1000",
                titleTransferred=True,
            ),
            expected=422,
        )
        assert early_disp["code"] == "crude_parcel_cost_scope"
        parcel_write(
            {
                "kind": "stage",
                "parcelId": main_parcel,
                "expectedStateVersion": post_parcel["stateVersion"],
                "expectedStageRevision": 1,
                "expectedStructuralRevision": 1,
                "stage": "in_transit",
                "liftingFrom": "2021-01-01T00:00:00Z",
                "liftingTo": "2021-01-10T00:00:00Z",
                "quantity": "100000",
                "carrierReference": "MT-SYNTH-01",
                "discrepancyTolerancePercent": "0.25",
                "evidence": "Valid stage preserving Q",
            },
            "2021-01-15T09:10:00Z",
        )
        print(
            "PASS structural visibility, enrollment time fence and expectedStructuralRevision enforcement (CP24)",
            flush=True,
        )

        # 8. Scope guards on enrolled parcel & native lifecycle (CP19/CP22).
        cur = client.call(
            "crude/parcels/read", {"context": parcel_ctx, "parcelId": main_parcel}
        )
        cur_ver = int(cur["stateVersion"])
        # Release allocation plan on enrolled fulfilled parcel refuses (422 crude_parcel_fulfillment).
        rel_err = client.call(
            "crude/parcels/record",
            {
                "context": parcel_ctx,
                "ownerId": owner_id,
                "operationId": str(uuid4()),
                "effectiveAt": "2021-01-15T09:15:00Z",
                "command": {
                    "kind": "release",
                    "parcelId": main_parcel,
                    "expectedStateVersion": cur_ver,
                    "expectedAllocationPlanId": plan1_id,
                    "evidence": "Should refuse releasing enrolled plan",
                },
            },
            expected=422,
        )
        assert rel_err["code"] == "crude_parcel_fulfillment"
        # Cancelling enrolled allocated parcel refuses (422 crude_parcel_stage).
        can_err = client.call(
            "crude/parcels/record",
            {
                "context": parcel_ctx,
                "ownerId": owner_id,
                "operationId": str(uuid4()),
                "effectiveAt": "2021-01-15T09:15:00Z",
                "command": {
                    "kind": "stage",
                    "parcelId": main_parcel,
                    "expectedStateVersion": cur_ver,
                    "expectedStageRevision": 2,
                    "stage": "cancelled",
                    "liftingFrom": "2021-01-01T00:00:00Z",
                    "liftingTo": "2021-01-10T00:00:00Z",
                    "quantity": "100000",
                    "carrierReference": "MT-SYNTH-01",
                    "discrepancyTolerancePercent": "0.25",
                    "evidence": "Should refuse cancelling enrolled parcel",
                },
            },
            expected=422,
        )
        assert can_err["code"] == "crude_parcel_stage"
        # Split refuses (422)
        client.call(
            "crude/parcels/record",
            {
                "context": parcel_ctx,
                "ownerId": owner_id,
                "operationId": str(uuid4()),
                "effectiveAt": "2021-01-15T09:15:00Z",
                "command": {
                    "kind": "split",
                    "parcelId": main_parcel,
                    "expectedStateVersion": cur_ver,
                    "childParcelKey": "CHILD-DENIED",
                    "childTransportMode": "marine_vessel",
                    "childOriginFacilityCode": dp["facilityCode"],
                    "childOriginCustodyPointCode": dp["custodyPointCode"],
                    "childDestinationFacilityCode": dp["facilityCode"],
                    "childDestinationCustodyPointCode": dp["custodyPointCode"],
                    "childLiftingFrom": "2021-01-01T00:00:00Z",
                    "childLiftingTo": "2021-01-10T00:00:00Z",
                    "quantity": "10000",
                    "carrierReference": "MT-SYNTH-01",
                    "discrepancyTolerancePercent": None,
                    "evidence": "Should refuse split",
                },
            },
            expected=422,
        )
        # Stage changing quantity away from Q refuses (422)
        client.call(
            "crude/parcels/record",
            {
                "context": parcel_ctx,
                "ownerId": owner_id,
                "operationId": str(uuid4()),
                "effectiveAt": "2021-01-15T09:15:00Z",
                "command": {
                    "kind": "stage",
                    "parcelId": main_parcel,
                    "expectedStateVersion": cur_ver,
                    "expectedStageRevision": 2,
                    "stage": "actualized",
                    "liftingFrom": "2021-01-01T00:00:00Z",
                    "liftingTo": "2021-01-10T00:00:00Z",
                    "quantity": "105000",
                    "carrierReference": "MT-SYNTH-01",
                    "discrepancyTolerancePercent": "0.25",
                    "evidence": "Should refuse changing Q",
                },
            },
            expected=422,
        )
        # Custody measurement observation (100,200 bbl) remains recordable without changing Q!
        meas_res = parcel_write(
            {
                "kind": "measure",
                "parcelId": main_parcel,
                "expectedStateVersion": cur_ver,
                "role": "discharge_shore",
                "ticketKey": "OUTTURN-OBS-01",
                "expectedPreviousMeasurementId": None,
                "observedAt": "2021-01-15T09:12:00Z",
                "method": "direct_certified_nsv_v1",
                "netStandardVolume": "100200",
                "grossStandardVolume": "100300",
                "bswPercent": None,
                "obqRobVolume": None,
                "evidence": "Shore outturn observation stays evidence",
            },
            "2021-01-15T09:20:00Z",
        )
        meas_id = str(meas_res["measurementId"])
        # Adopting that 100,200 measurement as governing quantity refuses because it changes Q!
        cur_ver = int(str(meas_res["stateVersion"]))
        client.call(
            "crude/parcels/record",
            {
                "context": parcel_ctx,
                "ownerId": owner_id,
                "operationId": str(uuid4()),
                "effectiveAt": "2021-01-15T09:25:00Z",
                "command": {
                    "kind": "governing",
                    "parcelId": main_parcel,
                    "expectedStateVersion": cur_ver,
                    "expectedGoverningRevision": 1,
                    "supplyBasisKind": "planned_schedule",
                    "supplyMeasurementId": None,
                    "dispositionBasisKind": "measurement_ticket",
                    "dispositionMeasurementId": meas_id,
                    "evidence": "Should refuse changing governing Q",
                },
            },
            expected=422,
        )
        # Plan replacement with cross-book sale SX (BOOK_B) refuses (422)!
        client.call(
            "crude/parcels/record",
            {
                "context": parcel_ctx,
                "ownerId": owner_id,
                "operationId": str(uuid4()),
                "effectiveAt": "2021-01-15T09:25:00Z",
                "command": {
                    "kind": "allocate",
                    "parcelId": main_parcel,
                    "expectedStateVersion": cur_ver,
                    "expectedAllocationPlanId": plan1_id,
                    "lines": [
                        {
                            "role": "supply",
                            "custodySide": "origin",
                            "tradeId": p_main,
                            "tradeRevision": 1,
                            "quantity": "100000",
                            "nativeEventId": r1_id,
                        },
                        {
                            "role": "sale",
                            "custodySide": "destination",
                            "tradeId": s1,
                            "tradeRevision": 1,
                            "quantity": "40000",
                            "nativeEventId": a1_id,
                        },
                        {
                            "role": "sale",
                            "custodySide": "destination",
                            "tradeId": sx_book_b,
                            "tradeRevision": 1,
                            "quantity": "10000",
                        },
                        {
                            "role": "owned_inventory",
                            "custodySide": "destination",
                            "tradeId": None,
                            "tradeRevision": None,
                            "quantity": "50000",
                        },
                    ],
                    "evidence": "Cross-book sale denied",
                },
            },
            expected=422,
        )
        # Native cross-book reservation and unlinked same-book reservation both refuse (422)!
        client.call(
            "crude/operations/allocation",
            op_cmd(
                p_main,
                "bad-cross-alloc",
                "2021-01-15T09:26:00Z",
                receiptId=r1_id,
                quantity="10000",
                saleTradeId=sx_book_b,
                saleRevision=1,
            ),
            expected=422,
        )
        client.call(
            "crude/operations/allocation",
            op_cmd(
                p_main,
                "bad-unlinked-s2",
                "2021-01-15T09:27:00Z",
                receiptId=r1_id,
                quantity="35000",
                saleTradeId=s2,
                saleRevision=1,
            ),
            expected=422,
        )
        # CP22: existing crude trade revision/book is immutable (0151/0490); direct book update refuses.
        refuses(
            lambda: query(
                f"UPDATE trading_ledger.crude_trade_revisions SET book_id='{book_b}' "
                f"WHERE catalog_id='{catalog}' AND trade_id='{p_main}';"
            ),
            "immutable",
        )
        # CP23: unique D533 sale line / no second reservation for enrolled S1 (before plan replacement).
        client.call(
            "crude/operations/allocation",
            op_cmd(
                p_main,
                "bad-second-s1-unlinked",
                "2021-01-15T09:27:30Z",
                receiptId=r1_id,
                quantity="5000",
                saleTradeId=s1,
                saleRevision=1,
            ),
            expected=422,
        )
        client.call(
            "crude/operations/allocation",
            op_cmd(
                p_main,
                "bad-second-s1-linked",
                "2021-01-15T09:27:45Z",
                receiptId=r1_id,
                quantity="5000",
                saleTradeId=s1,
                saleRevision=1,
                parcelAllocations=[{"planId": plan1_id, "ordinal": p1_sale_ord}],
            ),
            expected=422,
        )
        # Duplicate sale lines for the same (trade, revision, custodySide) in a replacement plan refuse (422).
        client.call(
            "crude/parcels/record",
            {
                "context": parcel_ctx,
                "ownerId": owner_id,
                "operationId": str(uuid4()),
                "effectiveAt": "2021-01-15T09:28:00Z",
                "command": {
                    "kind": "allocate",
                    "parcelId": main_parcel,
                    "expectedStateVersion": cur_ver,
                    "expectedAllocationPlanId": plan1_id,
                    "expectedStructuralRevision": 1,
                    "lines": [
                        {
                            "role": "supply",
                            "custodySide": "origin",
                            "tradeId": p_main,
                            "tradeRevision": 1,
                            "quantity": "100000",
                            "nativeEventId": r1_id,
                        },
                        {
                            "role": "sale",
                            "custodySide": "destination",
                            "tradeId": s1,
                            "tradeRevision": 1,
                            "quantity": "40000",
                            "nativeEventId": a1_id,
                        },
                        {
                            "role": "sale",
                            "custodySide": "destination",
                            "tradeId": s1,
                            "tradeRevision": 1,
                            "quantity": "10000",
                        },
                        {
                            "role": "owned_inventory",
                            "custodySide": "destination",
                            "tradeId": None,
                            "tradeRevision": None,
                            "quantity": "50000",
                        },
                    ],
                    "evidence": "Duplicate sale line for S1 must refuse",
                },
            },
            expected=422,
        )
        # Compatible plan replacement adding S2 (35k in BOOK_A) + linked native allocation SUCCEEDS!
        plan2_id = str(
            parcel_write(
                {
                    "kind": "allocate",
                    "parcelId": main_parcel,
                    "expectedStateVersion": cur_ver,
                    "expectedAllocationPlanId": plan1_id,
                    "expectedStructuralRevision": 1,
                    "lines": [
                        {
                            "role": "supply",
                            "custodySide": "origin",
                            "tradeId": p_main,
                            "tradeRevision": 1,
                            "quantity": "100000",
                            "nativeEventId": r1_id,
                        },
                        {
                            "role": "sale",
                            "custodySide": "destination",
                            "tradeId": s1,
                            "tradeRevision": 1,
                            "quantity": "40000",
                            "nativeEventId": a1_id,
                        },
                        {
                            "role": "sale",
                            "custodySide": "destination",
                            "tradeId": s2,
                            "tradeRevision": 1,
                            "quantity": "35000",
                        },
                        {
                            "role": "owned_inventory",
                            "custodySide": "destination",
                            "tradeId": None,
                            "tradeRevision": None,
                            "quantity": "25000",
                        },
                    ],
                    "evidence": "Add S2 35k same-book sale",
                },
                "2021-01-15T09:30:00Z",
            )["allocationPlanId"]
        )
        p2_lines = client.call(
            "crude/parcels/read", {"context": parcel_ctx, "parcelId": main_parcel}
        )["allocationPlans"][-1]["lines"]
        s1_p2_ord = next(
            x["ordinal"] for x in p2_lines if x["role"] == "sale" and x["tradeId"] == s1
        )
        s2_ord = next(
            x["ordinal"] for x in p2_lines if x["role"] == "sale" and x["tradeId"] == s2
        )
        # CP23 after plan replacement: a second reservation for S1 still refuses (unlinked & linked)!
        client.call(
            "crude/operations/allocation",
            op_cmd(
                p_main,
                "bad-second-s1-after-plan2-unlinked",
                "2021-01-15T09:32:00Z",
                receiptId=r1_id,
                quantity="5000",
                saleTradeId=s1,
                saleRevision=1,
            ),
            expected=422,
        )
        client.call(
            "crude/operations/allocation",
            op_cmd(
                p_main,
                "bad-second-s1-after-plan2-linked",
                "2021-01-15T09:33:00Z",
                receiptId=r1_id,
                quantity="5000",
                saleTradeId=s1,
                saleRevision=1,
                parcelAllocations=[{"planId": plan2_id, "ordinal": s1_p2_ord}],
            ),
            expected=422,
        )
        a2_id = str(
            client.call(
                "crude/operations/allocation",
                op_cmd(
                    p_main,
                    "alloc-s2",
                    "2021-01-15T09:35:00Z",
                    receiptId=r1_id,
                    quantity="35000",
                    saleTradeId=s2,
                    saleRevision=1,
                    parcelAllocations=[{"planId": plan2_id, "ordinal": s2_ord}],
                ),
            )["eventId"]
        )
        print(
            "PASS enrolled scope guards (release/cancel/split/Q/backdate), immutable trade book, unique sale reservation & compatible allocation (CP19/CP22/CP23)",
            flush=True,
        )

        # 9. Coverage lock & hidden finance isolation over live HTTP (CP22/CP24/AC21):
        # Removing BOOK_A refuses; adding BOOK_B advances populationGeneration but NOT structuralRevision!
        cov_err = fin_write(
            "policy_preparer",
            "crude/parcel-costs/accounting-books/coverage/record",
            {
                "kind": "revise_book_coverage",
                "accountingBookId": acct_book_id,
                "expectedCoverageRevision": 1,
                "tradingBookIds": [book_b],
                "evidence": "Attempt removing enrolled BOOK_A",
            },
            "2021-01-15T10:00:00Z",
            expected=422,
        )
        assert cov_err["code"] == "crude_parcel_cost_coverage_locked"
        cov2 = fin_write(
            "policy_preparer",
            "crude/parcel-costs/accounting-books/coverage/record",
            {
                "kind": "revise_book_coverage",
                "accountingBookId": acct_book_id,
                "expectedCoverageRevision": 1,
                "tradingBookIds": [book_a, book_b],
                "evidence": "Add BOOK_B to coverage",
            },
            "2021-01-15T10:05:00Z",
        )["outcome"]
        assert isinstance(cov2, dict)
        assert cov2["coverageRevision"] == 2 and cov2["populationGeneration"] == 3
        # Cross-actor D238 semantic no-op on revise_book_coverage with reversed tradingBookIds.
        cov_noop_op = str(uuid4())
        cov_noop = fin_write(
            "policy_approver",
            "crude/parcel-costs/accounting-books/coverage/record",
            {
                "kind": "revise_book_coverage",
                "accountingBookId": acct_book_id,
                "expectedCoverageRevision": 1,
                "tradingBookIds": [book_b, book_a],
                "evidence": "Add BOOK_B to coverage",
            },
            "2021-01-15T10:05:00Z",
            op_id=cov_noop_op,
        )
        assert (
            cov_noop["acknowledgement"] is True
            and fin_outcome(cov_noop)["operationId"] == cov_noop_op
            and fin_outcome(cov_noop)["coverageRevision"] == 2
        )

        # Withdraw published policy at 18:00Z (AFTER the 14:00Z native dispatches we're about to record!).
        wd = fin_write(
            "policy_approver",
            "crude/parcel-costs/policies/approve",
            {
                "kind": "approve_cost_policy",
                "policyProposalId": policy_id,
                "action": "withdraw",
                "expectedApprovalRevision": 1,
                "expectedDigest": digest,
                "evidence": "Withdraw policy to verify native dispatch & void independence",
            },
            "2021-01-15T18:00:00Z",
        )["outcome"]
        assert isinstance(wd, dict)
        assert wd["state"] == "withdrawn"
        # Native structuralRevision MUST still be 1 despite coverage rev 2 and policy withdrawal!
        still_one = client.call(
            "crude/parcels/read", {"context": parcel_ctx, "parcelId": main_parcel}
        )["structuralConstraints"]["structuralRevision"]
        assert still_one == 1, f"Hidden finance changed structuralRevision: {still_one}"
        print(
            "PASS live HTTP coverage lock, coverage no-op and hidden finance isolation (CP24/AC21)",
            flush=True,
        )

        # 10. Scheduler separation, two partial dispatches on one reservation, earlier-effective dispatch,
        # retry idempotency, and permitted native void (CP23/CP25/AC25)!
        disp1_req = op_cmd(
            p_main,
            "disp-a1-part1",
            "2021-01-15T12:00:00Z",
            receiptId=r1_id,
            allocationId=a1_id,
            quantity="15000",
            titleTransferred=True,
        )
        disp1 = client.call("crude/operations/dispatch", disp1_req)
        assert set(disp1.keys()) == {
            "operationId",
            "tradeId",
            "eventId",
            "version",
            "unchanged",
        }, f"Native dispatch leaked hidden keys: {disp1}"
        # Exact retry returns identical native outcome and adds no ordinal/generation.
        assert client.call("crude/operations/dispatch", disp1_req) == disp1

        disp2 = client.call(
            "crude/operations/dispatch",
            op_cmd(
                p_main,
                "disp-a1-part2",
                "2021-01-15T13:00:00Z",
                receiptId=r1_id,
                allocationId=a1_id,
                quantity="25000",
                titleTransferred=True,
            ),
        )
        # Earlier-effective dispatch (14:00Z < hidden 18:00Z policy withdrawal head!) MUST succeed (CP23)!
        disp3 = client.call(
            "crude/operations/dispatch",
            op_cmd(
                p_main,
                "disp-a2-full",
                "2021-01-15T14:00:00Z",
                receiptId=r1_id,
                allocationId=a2_id,
                quantity="35000",
                titleTransferred=True,
            ),
        )
        assert disp1["eventId"] != disp2["eventId"] != disp3["eventId"]

        # Permitted native acquisition-invoice void by native-only trader despite withdrawn policy (CP25)!
        void_req = op_cmd(
            p_main,
            "void-inv-a",
            "2021-01-15T14:30:00Z",
            invoiceId=inv_a_id,
            reversalPolicy="crude_record_correction_v1",
        )
        void_res = client.call("crude/operations/invoice/void", void_req)
        assert set(void_res.keys()) == {
            "operationId",
            "tradeId",
            "eventId",
            "version",
            "unchanged",
        }, f"Native void leaked hidden keys: {void_res}"
        assert client.call("crude/operations/invoice/void", void_req) == void_res

        # Reissue equal native replacement invoice INV-B (7,000,000) cleanly.
        inv_b_req = op_cmd(
            p_main,
            "inv-b",
            "2021-01-15T14:45:00Z",
            receiptId=r1_id,
            component="consideration",
            decimalPlaces=decimal_places,
            roundingPolicy="crude_cumulative_receipt_cash_v1",
        )
        inv_b_prev = client.call("crude/operations/invoice/preview", inv_b_req)
        assert inv_b_prev["amount"] == "7000000"
        inv_b_res = client.call(
            "crude/operations/invoice/issue",
            {**inv_b_req, "previewHash": inv_b_prev["previewHash"]},
        )
        assert inv_b_res["eventId"] != inv_a_id
        print(
            "PASS scheduler separation, partial dispatches, earlier-effective dispatch and permitted native void (CP23/CP25)",
            flush=True,
        )

        # 11. Authorized live HTTP finance read verifies exact ordinals 1..3, quantities, pending void,
        # bookPopulationGeneration, historical cutoff and fail-closed authority (CP14/CP23/CP25).
        fin_client.call("profile", {"profile": "cost_reader"})
        fin_http = fin_client.call(
            "crude/parcel-costs/read",
            {"context": parcel_ctx, "parcelId": main_parcel},
        )
        assert fin_http["engineVersion"] == "crude_parcel_cost_v1"
        assert fin_http["historical"] is False
        fin = fin_http["scope"]
        assert isinstance(fin, dict)
        assert fin["enrolled"] is True
        assert fin["completeness"] == "incomplete"
        assert fin["currentPolicyState"] == "withdrawn"
        assert fin["currentCoverageRevision"] == 2
        # Generation: 1(book) + 2(enroll) + 3(cov2) + 4(d1) + 5(d2) + 6(d3) + 7(void) = 7
        assert fin["bookPopulationGeneration"] == 7, fin
        assert fin["quantities"] == {
            "parcelQuantity": "100000",
            "dispatchedQuantity": "75000",
            "ownedRemainingQuantity": "25000",
            "reservedQuantity": "0",
            "availableQuantity": "25000",
        }, fin["quantities"]
        assert [
            (d["allocationOrdinal"], d["dispatchId"], d["quantity"])
            for d in fin["dispatches"]
        ] == [
            (1, disp1["eventId"], "15000"),
            (2, disp2["eventId"], "25000"),
            (3, disp3["eventId"], "35000"),
        ], fin["dispatches"]
        assert len(fin["pendingInvoiceVoids"]) == 1
        assert fin["pendingInvoiceVoids"][0]["invoiceId"] == inv_a_id

        # Historical read at pre-enrollment knowledge cutoff sees enrolled=False (D375).
        hist = json.loads(
            sql_call(
                "cost_reader",
                f"SELECT security.read_crude_parcel_cost_scope('{catalog}','{main_parcel}')::text",
                bind_ctx=pre_enroll_ctx,
                bind_as_of="2021-01-15T23:59:59.999999Z",
            )
        )
        assert hist["enrolled"] is False, (
            f"Pre-enrollment cutoff leaked enrollment: {hist}"
        )

        # Restricted reader without ReadTrades denied fail-closed over HTTP (403) and SQL (CP14).
        fin_client.call("profile", {"profile": "restricted_cost_reader"})
        fin_client.call(
            "crude/parcel-costs/read",
            {"context": parcel_ctx, "parcelId": main_parcel},
            expected=403,
        )
        fin_client.call(
            "crude/parcel-costs/governance/read",
            {"context": parcel_ctx},
            expected=403,
        )

        # Revoked reference-catalog visibility denied fail-closed with zero existence/state oracle
        # across status, policy-status, exact retries, coverage/policy writes, read (enrolled &
        # unenrolled) and already-enrolled enroll (403, NEVER 409 conflict!) (CP14 / Findings #1-#2).
        saved_ref_mode = query(
            "SELECT access_mode FROM security.reference_catalog_scopes "
            f"WHERE catalog_id='{ref_cat}' AND tenant_id='{tenant}' AND workspace_id='{workspace}';"
        )
        assert saved_ref_mode in ("owner", "read_only"), saved_ref_mode
        try:
            query(
                "DELETE FROM security.reference_catalog_scopes "
                f"WHERE catalog_id='{ref_cat}' AND tenant_id='{tenant}' AND workspace_id='{workspace}';"
            )
            fin_client.call("profile", {"profile": "policy_preparer"})
            ps_rev = fin_client.call(
                "crude/parcel-costs/policy-status",
                {"ownerId": fin_owners["policy_preparer"], "operationId": book_op},
                expected=403,
            )
            assert ps_rev["code"] == "crude_parcel_cost_denied"
            retry_book_rev = fin_write(
                "policy_preparer",
                "crude/parcel-costs/accounting-books/record",
                book_cmd,
                "2021-01-15T06:00:00Z",
                op_id=book_op,
                expected=403,
            )
            assert retry_book_rev["code"] == "crude_parcel_cost_denied"
            cov_rev_err = fin_write(
                "policy_preparer",
                "crude/parcel-costs/accounting-books/coverage/record",
                {
                    "kind": "revise_book_coverage",
                    "accountingBookId": acct_book_id,
                    "expectedCoverageRevision": 2,
                    "tradingBookIds": [book_a],
                    "evidence": "Revoked ref catalog",
                },
                "2021-01-15T10:10:00Z",
                expected=403,
            )
            assert cov_rev_err["code"] == "crude_parcel_cost_denied"
            app_rev_err = fin_write(
                "policy_approver",
                "crude/parcel-costs/policies/approve",
                {
                    "kind": "approve_cost_policy",
                    "policyProposalId": policy_id,
                    "action": "withdraw",
                    "expectedApprovalRevision": 2,
                    "expectedDigest": digest,
                    "evidence": "Revoked ref catalog",
                },
                "2021-01-15T18:05:00Z",
                expected=403,
            )
            assert app_rev_err["code"] == "crude_parcel_cost_denied"
            fin_client.call("profile", {"profile": "cost_controller"})
            st_rev = fin_client.call(
                "crude/parcel-costs/status",
                {"ownerId": fin_owners["cost_controller"], "operationId": enroll_op},
                expected=403,
            )
            assert st_rev["code"] == "crude_parcel_cost_denied"
            retry_enr_rev = fin_write(
                "cost_controller",
                "crude/parcel-costs/enroll",
                enroll_body,
                "2021-01-15T09:00:00Z",
                op_id=enroll_op,
                expected=403,
            )
            assert retry_enr_rev["code"] == "crude_parcel_cost_denied"
            # Already-enrolled parcel MUST return 403 denied (NOT 409 conflict!) when ref catalog revoked.
            oracle_enr_rev = fin_write(
                "cost_controller",
                "crude/parcel-costs/enroll",
                {**enroll_body, "evidence": "Oracle probe"},
                "2021-01-15T09:05:00Z",
                expected=403,
            )
            assert oracle_enr_rev["code"] == "crude_parcel_cost_denied"
            fin_client.call("profile", {"profile": "cost_reader"})
            for probe_parcel in (main_parcel, cross_parcel):
                rd_rev = fin_client.call(
                    "crude/parcel-costs/read",
                    {"context": parcel_ctx, "parcelId": probe_parcel},
                    expected=403,
                )
                assert rd_rev["code"] == "crude_parcel_cost_denied"
            gov_rev = fin_client.call(
                "crude/parcel-costs/governance/read",
                {"context": parcel_ctx},
                expected=403,
            )
            assert gov_rev["code"] == "crude_parcel_cost_denied"
        finally:
            query(
                "INSERT INTO security.reference_catalog_scopes VALUES "
                f"('{ref_cat}','{tenant}','{workspace}','{saved_ref_mode}');"
            )
        print(
            "PASS revoked reference-catalog visibility denied fail-closed with zero oracle across all endpoints",
            flush=True,
        )

        # Direct runtime table access & immutability triggers enforced on every new table.
        for schema, tbl in (
            ("settlement_data", "accounting_books"),
            ("settlement_data", "accounting_book_coverage_revisions"),
            ("settlement_data", "accounting_book_coverage_books"),
            ("settlement_data", "accounting_book_population_events"),
            ("settlement_data", "parcel_cost_policy_proposals"),
            ("settlement_data", "parcel_cost_policy_approvals"),
            ("trading", "crude_parcel_cost_scopes"),
            ("trading", "crude_parcel_structural_revisions"),
            ("trading", "crude_parcel_cost_dispatches"),
            ("trading", "crude_parcel_cost_void_events"),
            ("trading", "crude_parcel_cost_commands"),
        ):
            refuses(
                lambda s=schema, t=tbl: query(
                    f"SET SESSION AUTHORIZATION preview_runtime; SELECT count(*) FROM {s}.{t};"
                ),
                "permission denied",
            )
            refuses(
                lambda s=schema, t=tbl: query(f"DELETE FROM {s}.{t};"),
                "immutable",
            )
        print(
            "PASS live HTTP finance read, historical cutoff, fail-closed authority, RLS and immutability (CP14/CP16)",
            flush=True,
        )

        # 12. Negative enrollment checks (withdrawn policy, multi-book coverage, stale versions)
        # followed by concurrent enrollment vs dispatch race test: serialization lock guarantees
        # linearizable outcome (never an enrolled parcel with an uncaptured dispatch).
        race_book_res = fin_write(
            "policy_preparer",
            "crude/parcel-costs/accounting-books/record",
            {
                "kind": "create_accounting_book",
                "code": "synth_accounting_race",
                "name": "Synthetic Accounting Race USD",
                "legalEntityId": entity_id,
                "legalEntityRevision": entity_rev,
                "referenceCatalogId": ref_cat,
                "referenceRevisionId": ref_rev,
                "currencyCode": currency_code,
                "tradingBookIds": [book_a],
                "evidence": "Dedicated single-book accounting book for race test",
            },
            "2021-01-15T15:00:00Z",
        )["outcome"]
        assert isinstance(race_book_res, dict)
        race_book_id = str(race_book_res["accountingBookId"])
        race_digest = policy_digest(
            "synthetic_physical_historical_cost_v1",
            1,
            race_book_id,
            1,
            ref_cat,
            ref_rev,
            currency_code,
            quantity_code,
            "currency_minor_units_to_even_v1",
            decimal_places,
            100,
            10000,
        )
        race_prop = fin_write(
            "policy_preparer",
            "crude/parcel-costs/policies/propose",
            {
                "kind": "propose_cost_policy",
                "policyCode": "synthetic_physical_historical_cost_v1",
                "version": 1,
                "accountingBookId": race_book_id,
                "expectedCoverageRevision": 1,
                "referenceCatalogId": ref_cat,
                "referenceRevisionId": ref_rev,
                "currencyCode": currency_code,
                "quantityCode": quantity_code,
                "roundingPolicy": "currency_minor_units_to_even_v1",
                "decimalPlaces": decimal_places,
                "maxLifetimeClaims": 100,
                "maxAcceptedFreightRevisions": 10000,
                "evidence": "Race policy v1",
            },
            "2021-01-15T15:05:00Z",
        )["outcome"]
        assert isinstance(race_prop, dict)
        assert race_prop["requestDigest"] == race_digest
        race_policy_id = str(race_prop["policyProposalId"])
        fin_write(
            "policy_approver",
            "crude/parcel-costs/policies/approve",
            {
                "kind": "approve_cost_policy",
                "policyProposalId": race_policy_id,
                "action": "publish",
                "expectedApprovalRevision": 0,
                "expectedDigest": race_digest,
                "evidence": "Publish race policy",
            },
            "2021-01-15T15:10:00Z",
        )
        race_parcel, race_ver = create_parcel(
            "PARCEL-RACE", "10000", "2021-01-15T15:12:00Z"
        )
        race_plan_id = str(
            parcel_write(
                {
                    "kind": "allocate",
                    "parcelId": race_parcel,
                    "expectedStateVersion": race_ver,
                    "expectedAllocationPlanId": None,
                    "lines": [
                        {
                            "role": "supply",
                            "custodySide": "origin",
                            "tradeId": p_race,
                            "tradeRevision": 1,
                            "quantity": "10000",
                        },
                        {
                            "role": "sale",
                            "custodySide": "destination",
                            "tradeId": s_race,
                            "tradeRevision": 1,
                            "quantity": "10000",
                        },
                    ],
                    "evidence": "Race parcel plan",
                },
                "2021-01-15T15:13:00Z",
            )["allocationPlanId"]
        )
        race_lines = client.call(
            "crude/parcels/read", {"context": parcel_ctx, "parcelId": race_parcel}
        )["allocationPlans"][-1]["lines"]
        race_sup_ord = next(x["ordinal"] for x in race_lines if x["role"] == "supply")
        race_sale_ord = next(x["ordinal"] for x in race_lines if x["role"] == "sale")
        race_rec = str(
            client.call(
                "crude/operations/receipt",
                op_cmd(
                    p_race,
                    "race-rec",
                    "2021-01-15T15:14:00Z",
                    quantity="10000",
                    titleTransferred=True,
                    disposition="owned_inventory",
                    saleTradeId=None,
                    saleRevision=None,
                    parcelAllocations=[
                        {"planId": race_plan_id, "ordinal": race_sup_ord}
                    ],
                ),
            )["eventId"]
        )
        race_alloc = str(
            client.call(
                "crude/operations/allocation",
                op_cmd(
                    p_race,
                    "race-alloc",
                    "2021-01-15T15:15:00Z",
                    receiptId=race_rec,
                    quantity="10000",
                    saleTradeId=s_race,
                    saleRevision=1,
                    parcelAllocations=[
                        {"planId": race_plan_id, "ordinal": race_sale_ord}
                    ],
                ),
            )["eventId"]
        )
        race_state_ver = int(
            client.call(
                "crude/parcels/read", {"context": parcel_ctx, "parcelId": race_parcel}
            )["stateVersion"]
        )
        # Negative enrollment checks on eligible race_parcel:
        # (a) Multi-book accounting book coverage (gov_book_id rev 2 = [book_a, book_b]) refuses 422 policy!
        mb_err = fin_write(
            "cost_controller",
            "crude/parcel-costs/enroll",
            {
                "kind": "enroll_parcel_cost",
                "parcelId": race_parcel,
                "expectedParcelStateVersion": race_state_ver,
                "accountingBookId": gov_book_id,
                "expectedCoverageRevision": 2,
                "policyProposalId": gov_v2_id,
                "expectedPolicyApprovalRevision": 2,
                "evidence": "Should refuse multi-book coverage",
            },
            "2021-01-15T15:18:00Z",
            expected=422,
        )
        assert mb_err["code"] == "crude_parcel_cost_policy"
        # (b) Withdrawn policy on single-book coverage refuses 422 policy!
        wd_book_id = str(
            fin_outcome(
                fin_write(
                    "policy_preparer",
                    "crude/parcel-costs/accounting-books/record",
                    {
                        "kind": "create_accounting_book",
                        "code": "synth_accounting_wd_check",
                        "name": "Synthetic Accounting Withdrawn Check",
                        "legalEntityId": entity_id,
                        "legalEntityRevision": entity_rev,
                        "referenceCatalogId": ref_cat,
                        "referenceRevisionId": ref_rev,
                        "currencyCode": currency_code,
                        "tradingBookIds": [book_a],
                        "evidence": "Single-book withdrawn policy check",
                    },
                    "2021-01-15T15:16:00Z",
                )
            )["accountingBookId"]
        )
        wd_pol_digest = policy_digest(
            "synthetic_physical_historical_cost_v1",
            1,
            wd_book_id,
            1,
            ref_cat,
            ref_rev,
            currency_code,
            quantity_code,
            "currency_minor_units_to_even_v1",
            decimal_places,
            100,
            10000,
        )
        wd_pol_id = str(
            fin_outcome(
                fin_write(
                    "policy_preparer",
                    "crude/parcel-costs/policies/propose",
                    {
                        "kind": "propose_cost_policy",
                        "policyCode": "synthetic_physical_historical_cost_v1",
                        "version": 1,
                        "accountingBookId": wd_book_id,
                        "expectedCoverageRevision": 1,
                        "referenceCatalogId": ref_cat,
                        "referenceRevisionId": ref_rev,
                        "currencyCode": currency_code,
                        "quantityCode": quantity_code,
                        "roundingPolicy": "currency_minor_units_to_even_v1",
                        "decimalPlaces": decimal_places,
                        "maxLifetimeClaims": 100,
                        "maxAcceptedFreightRevisions": 10000,
                        "evidence": "Proposal to withdraw before enroll",
                    },
                    "2021-01-15T15:16:30Z",
                )
            )["policyProposalId"]
        )
        fin_write(
            "policy_approver",
            "crude/parcel-costs/policies/approve",
            {
                "kind": "approve_cost_policy",
                "policyProposalId": wd_pol_id,
                "action": "publish",
                "expectedApprovalRevision": 0,
                "expectedDigest": wd_pol_digest,
                "evidence": "Publish then withdraw",
            },
            "2021-01-15T15:17:00Z",
        )
        fin_write(
            "policy_approver",
            "crude/parcel-costs/policies/approve",
            {
                "kind": "approve_cost_policy",
                "policyProposalId": wd_pol_id,
                "action": "withdraw",
                "expectedApprovalRevision": 1,
                "expectedDigest": wd_pol_digest,
                "evidence": "Withdraw before enroll check",
            },
            "2021-01-15T15:17:30Z",
        )
        wd_enr_err = fin_write(
            "cost_controller",
            "crude/parcel-costs/enroll",
            {
                "kind": "enroll_parcel_cost",
                "parcelId": race_parcel,
                "expectedParcelStateVersion": race_state_ver,
                "accountingBookId": wd_book_id,
                "expectedCoverageRevision": 1,
                "policyProposalId": wd_pol_id,
                "expectedPolicyApprovalRevision": 2,
                "evidence": "Should refuse withdrawn policy",
            },
            "2021-01-15T15:18:00Z",
            expected=422,
        )
        assert wd_enr_err["code"] == "crude_parcel_cost_policy"
        # (c) Stale expectedParcelStateVersion refuses 409 stale!
        stale_enr_err = fin_write(
            "cost_controller",
            "crude/parcel-costs/enroll",
            {
                "kind": "enroll_parcel_cost",
                "parcelId": race_parcel,
                "expectedParcelStateVersion": max(race_state_ver - 1, 0),
                "accountingBookId": race_book_id,
                "expectedCoverageRevision": 1,
                "policyProposalId": race_policy_id,
                "expectedPolicyApprovalRevision": 1,
                "evidence": "Should refuse stale parcel stateVersion",
            },
            "2021-01-15T15:18:30Z",
            expected=409,
        )
        assert stale_enr_err["code"] == "crude_parcel_cost_stale"

        race_dispatch_req = op_cmd(
            p_race,
            "race-dispatch",
            "2021-01-15T15:20:00Z",
            receiptId=race_rec,
            allocationId=race_alloc,
            quantity="10000",
            titleTransferred=True,
        )
        # Capture enrollment HTTP status from fin_client (distinct from trader client) before reading.
        fin_client.call("profile", {"profile": "cost_controller"})
        race_enroll_req = {
            "context": parcel_ctx,
            "ownerId": fin_owners["cost_controller"],
            "operationId": str(uuid4()),
            "effectiveAt": "2021-01-15T15:20:00Z",
            "command": {
                "kind": "enroll_parcel_cost",
                "parcelId": race_parcel,
                "expectedParcelStateVersion": race_state_ver,
                "accountingBookId": race_book_id,
                "expectedCoverageRevision": 1,
                "policyProposalId": race_policy_id,
                "expectedPolicyApprovalRevision": 1,
                "evidence": "Concurrent race enrollment",
            },
        }
        with ThreadPoolExecutor(max_workers=2) as pool:
            f_disp = pool.submit(
                client.call, "crude/operations/dispatch", race_dispatch_req, (200,)
            )
            f_enr = pool.submit(
                fin_client.call,
                "crude/parcel-costs/enroll",
                race_enroll_req,
                (200, 422),
            )
            disp_out = f_disp.result()
            enr_out = f_enr.result()
            enr_status = fin_client.last_status
        fin_client.call("profile", {"profile": "cost_reader"})
        race_scope = fin_client.call(
            "crude/parcel-costs/read",
            {"context": parcel_ctx, "parcelId": race_parcel},
        )["scope"]
        assert isinstance(race_scope, dict)
        if enr_status == 200:
            assert race_scope["enrolled"] is True
            assert enr_out["outcome"]["changed"] is True
            assert len(race_scope["dispatches"]) == 1
            assert race_scope["dispatches"][0]["allocationOrdinal"] == 1
            assert race_scope["dispatches"][0]["dispatchId"] == disp_out["eventId"]
        else:
            assert enr_status == 422
            assert enr_out["code"] == "crude_parcel_cost_ineligible"
            assert race_scope["enrolled"] is False
        print(
            "PASS negative enrollment guards (multi-book/withdrawn/stale) and linearizable enrollment-vs-dispatch race",
            flush=True,
        )

    def run_checks_with_cleanup(query: QueryFn, manifest: Manifest) -> None:
        try:
            checks(query, manifest)
        finally:
            stop_owned_groups(children)
            children.clear()

    native_main(
        checks=run_checks_with_cleanup,
        fixture_factory=fixture,
        arguments=["--pg-bin", str(args.pg_bin.resolve())],
        cleanup_ready=lambda: not children,
        through_migration="0491",
    )


if __name__ == "__main__":
    main()
