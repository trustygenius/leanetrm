"""Qualify crude/liquids parcels, API MPMS 11.1 measurement, and trade allocations in disposable PG19."""

from __future__ import annotations

import argparse
import json
import os
from collections.abc import Callable
from pathlib import Path
from uuid import uuid4

from check_reference_editing import main as native_main
from crude_fixture import REVISION as CRUDE_REVISION
from crude_fixture import prepare as prepare_crude
from owned_lifecycle_browser import build_assets
from owned_lifecycle_browser import run as run_browser
from preview_fixture import catalogue_fixture, trade_booking, trading_fixture
from preview_fixture import fixture as preview_fixture
from synthetic_side_calendars import side_calendar_policy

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
    """Verify migration 0484 rejects drifted prompt-page and native writer contracts."""
    if migration.name != "0484_crude_parcels_and_measurement.sql":
        return
    from check_fact_anchor_upgrade import run_checks as guard_checks

    guard_checks(
        query,
        migration,
        number="0484",
        guard="crude_parcel_upgrade",
        signatures=(
            "assistant.is_prompt_page(text)",
            "security.record_crude_lifecycle(uuid,text,jsonb,timestamptz,uuid)",
        ),
    )


def refuses(action: Callable[[], object], expected: str) -> None:
    """Assert that a database or RPC operation fails with the expected error code."""
    try:
        action()
    except RuntimeError as error:
        assert expected in str(error), str(error)
    else:
        raise AssertionError("Expected refusal: " + expected)


def check_certified_measurement(
    query: QueryFn, catalog: str, token: str, parcel: str, resolve_ctx: str
) -> None:
    """Refuse numerically inconsistent certified tickets through the native SQL RPC."""
    version = int(
        query(f"SELECT trading.crude_parcel_state_version('{catalog}','{parcel}');")
    )
    command = {
        "kind": "measure",
        "parcelId": parcel,
        "expectedStateVersion": version,
        "role": "in_tank_gauge",
        "ticketKey": "SYNTHETIC-BSW-CONTRADICTION",
        "expectedPreviousMeasurementId": None,
        "observedAt": "2021-01-15T12:00:00Z",
        "method": "direct_certified_nsv_v1",
        "netStandardVolume": "90000",
        "grossStandardVolume": "100000",
        "bswPercent": "0.1",
        "obqRobVolume": None,
        "evidence": "Synthetic inconsistent certificate",
    }
    computed = {
        "density60": None,
        "api60": None,
        "ctl": None,
        "cpl": None,
        "vcf": None,
        "grossStandardVolume": "100000",
        "netStandardVolume": "90000",
    }
    refuses(
        lambda: query(
            f"SET SESSION AUTHORIZATION preview_runtime;BEGIN;SELECT security.use_context('{token}');"
            f"SELECT security.record_crude_parcel_command('{catalog}','{uuid4()}','measure',"
            f"'{json.dumps(command)}'::jsonb,'{json.dumps(computed)}'::jsonb,"
            f"'2021-01-15T12:00:00Z',{resolve_ctx});COMMIT;"
        ),
        "crude_parcel_measurement",
    )


def main() -> None:
    """Run disposable PostgreSQL 19 upgrade, SQL RLS/immutability, HTTP, and browser checks."""
    parser = argparse.ArgumentParser(description=__doc__)
    for name in ["pg-bin", "dotnet", "browser"]:
        parser.add_argument("--" + name, type=Path, required=True)
    parser.add_argument("--no-build", action="store_true")
    parser.add_argument("--api-bin", type=Path)
    args = parser.parse_args()
    for executable in [args.pg_bin / "psql", args.dotnet, args.browser]:
        if not executable.is_file():
            parser.error("An installed executable is required: " + str(executable))
    if args.api_bin is not None and not args.no_build:
        parser.error("--api-bin requires --no-build")
    os.environ["DOTNET"] = str(args.dotnet.resolve())
    if not args.no_build:
        build_assets(args.dotnet.resolve())
    children: list[object] = []

    def checks(query: QueryFn, manifest: Manifest) -> None:
        catalog = str(manifest["catalogId"])
        previous = query(
            f"SELECT id FROM market_data.catalogue_publications WHERE catalog_id='{catalog}' "
            "ORDER BY publication_order DESC LIMIT 1;"
        )
        query(
            catalogue_fixture(
                manifest,
                str(manifest["identityIssuer"]),
                role_revisions={"crude": CRUDE_REVISION},
                expected_head=previous or None,
                request_id=str(uuid4()),
            )
        )
        query(trading_fixture(catalog))
        book_id = query(
            f"SELECT id FROM trading.books WHERE catalog_id='{catalog}' ORDER BY id LIMIT 1;"
        )
        assert book_id, "Expected synthetic trading book"
        calendar = {
            "revision": {
                "catalogId": manifest["referenceCatalogId"],
                "revisionId": manifest["referenceRevisionId"],
            },
            "code": "test_utc_every_day",
        }
        root = Path(query("SHOW unix_socket_directories;")).resolve()
        report_path = root / "crude-parcels-result.json"
        packet = {
            "day": "2021-01-15",
            "effectiveAt": "2021-01-15T07:00:00Z",
            "bookId": book_id,
            "parties": trade_booking(),
            "physicalCalendar": side_calendar_policy(
                calendar, delivery=True, observation=False, payment=False
            ),
            "cashCalendar": side_calendar_policy(
                calendar, delivery=True, observation=False, payment=True
            ),
            "reportPath": str(report_path),
        }
        run_browser(
            query,
            manifest,
            args.dotnet.resolve(),
            args.browser.resolve(),
            children,
            packet,
            "tests/browser/crude-parcels.mjs",
            worker_enabled=False,
            timeout=600,
            api_bin=args.api_bin,
            artifacts=["crude-parcels-desktop.png", "crude-parcels-mobile.png"],
        )
        report = json.loads(report_path.read_text())

        # Verify persisted rows and immutability / RLS boundaries directly in PostgreSQL 19.
        assert (
            query(
                f"SELECT count(*) FROM trading.crude_parcels WHERE catalog_id='{catalog}';"
            )
            == "5"
        )
        assert (
            query(
                f"SELECT count(*) FROM trading.crude_parcel_measurements WHERE catalog_id='{catalog}' "
                f"AND parcel_id='{report['parcelId']}';"
            )
            == "7"
        )
        assert (
            query(
                "SELECT trim_scale(computed_vcf)::text || '|' || trim_scale(net_standard_volume)::text "
                f"FROM trading.crude_parcel_measurements WHERE catalog_id='{catalog}' AND id='{report['loadShoreId']}';"
            )
            == "0.98866|9873.71"
        )
        assert (
            query(
                f"SELECT count(*) FROM trading.crude_parcel_splits WHERE catalog_id='{catalog}' "
                f"AND parent_parcel_id='{report['parcelId']}' AND child_parcel_id='{report['childParcelId']}';"
            )
            == "1"
        )

        # Runtime role has zero direct table access (RLS + no direct table grants).
        for table in [
            "crude_parcels",
            "crude_parcel_stages",
            "crude_parcel_splits",
            "crude_parcel_measurements",
            "crude_parcel_governing_selections",
            "crude_parcel_allocation_plans",
            "crude_parcel_allocations",
            "crude_parcel_commands",
            "crude_parcel_fulfillments",
        ]:
            refuses(
                lambda t=table: query(
                    f"SET SESSION AUTHORIZATION preview_runtime; SELECT count(*) FROM trading.{t};"
                ),
                "permission denied",
            )

        # Immutability triggers block UPDATE and DELETE even for owner.
        refuses(
            lambda: query(
                f"UPDATE trading.crude_parcels SET parcel_key='MUTATED' WHERE id='{report['parcelId']}';"
            ),
            "immutable",
        )
        refuses(
            lambda: query(
                f"DELETE FROM trading.crude_parcel_measurements WHERE id='{report['loadShoreId']}';"
            ),
            "immutable",
        )

        # Fulfillment links are immutable facts, including after a replacement plan.
        for mutation in (
            "UPDATE trading.crude_parcel_fulfillments SET ordinal=ordinal",
            "DELETE FROM trading.crude_parcel_fulfillments",
        ):
            refuses(lambda sql=mutation: query(sql + ";"), "immutable")

        # Explicit native link selections are a set; JSON array order is not a new fact.
        first, second = str(uuid4()), str(uuid4())
        assert (
            query(
                "SELECT trading.crude_operational_fact(jsonb_build_object('parcelAllocations', "
                f'\'[{{"planId":"{first}","ordinal":1}},{{"planId":"{second}","ordinal":2}}]\'::jsonb)) = '
                "trading.crude_operational_fact(jsonb_build_object('parcelAllocations', "
                f'\'[{{"planId":"{second}","ordinal":2}},{{"planId":"{first}","ordinal":1}}]\'::jsonb));'
            )
            == "t"
        )

        # C1: read_crude_parcel exposes only 2-arg form (no include_current_xact) and trading snapshot helper is private.
        assert (
            query(
                "SELECT count(*) FROM pg_proc p JOIN pg_namespace n ON n.oid=p.pronamespace "
                "WHERE n.nspname='security' AND p.proname='read_crude_parcel' AND p.pronargs=3;"
            )
            == "0"
        )
        refuses(
            lambda: query(
                "SET SESSION AUTHORIZATION preview_runtime; "
                f"SELECT trading.read_crude_parcel_snapshot('{catalog}','{report['parcelId']}',true);"
            ),
            "permission denied",
        )

        # C3: direct SQL runtime calls with forged computed NSV, extra JSON keys, empty allocate lines, or out-of-range precision are refused.
        tenant, workspace = str(manifest["tenantId"]), str(manifest["workspaceId"])
        trader_tok = query(
            "SET SESSION AUTHORIZATION preview_authenticator;"
            f"SELECT security.issue_context('https://preview.invalid','trader','human_interactive','{tenant}','{workspace}',NULL,'preview_runtime',60);"
        )
        resolve_ctx = (
            f"security.resolve_operation_context('{catalog}','2021-01-15',NULL)"
        )
        refuses(
            lambda: query(
                f"SET SESSION AUTHORIZATION preview_runtime;BEGIN;SELECT security.use_context('{trader_tok}');"
                f"SELECT security.record_crude_parcel_command('{catalog}','{uuid4()}','allocate',"
                f'\'{{"kind":"allocate","parcelId":"{report["parcelId"]}","expectedStateVersion":1,'
                f'"expectedAllocationPlanId":null,"lines":[],"evidence":"Empty lines"}}\'::jsonb,'
                f"NULL,'2021-01-15T12:00:00Z',{resolve_ctx});COMMIT;"
            ),
            "crude_parcel_allocation",
        )
        refuses(
            lambda: query(
                f"SET SESSION AUTHORIZATION preview_runtime;BEGIN;SELECT security.use_context('{trader_tok}');"
                f"SELECT security.record_crude_parcel_command('{catalog}','{uuid4()}','release',"
                f'\'{{"kind":"release","parcelId":"{report["parcelId"]}","expectedStateVersion":1,'
                f'"expectedAllocationPlanId":"{uuid4()}","evidence":"Extra","spoofed":true}}\'::jsonb,'
                f"NULL,'2021-01-15T12:00:00Z',{resolve_ctx});COMMIT;"
            ),
            "crude_parcel_input",
        )
        # Explicit bounds check rejects out-of-range decimal precision before power(10, -dp) can overflow.
        cur_state_ver = query(
            f"SELECT trading.crude_parcel_state_version('{catalog}','{report['parcelId']}');"
        )
        refuses(
            lambda: query(
                f"SET SESSION AUTHORIZATION preview_runtime;BEGIN;SELECT security.use_context('{trader_tok}');"
                f"SELECT security.record_crude_parcel_command('{catalog}','{uuid4()}','measure',"
                f'\'{{"kind":"measure","parcelId":"{report["parcelId"]}","expectedStateVersion":{cur_state_ver},'
                f'"role":"load_shore","ticketKey":"OVERFLOW-01","expectedPreviousMeasurementId":null,'
                f'"observedAt":"2021-01-15T09:00:00Z","method":"api_mpms_11_1_2004_ad2_v1",'
                f'"commodityGroup":"crude_oil","grossObservedVolume":"1000","observedTemperature":"85",'
                f'"temperatureScale":"fahrenheit","gaugePressurePsi":"0","densityBasis":"api_60f",'
                f'"densityInput":"35","glassHydrometerCorrection":false,"bswPercent":"0.25",'
                f'"meterFactor":"1","vcfDecimalPlaces":-100000,"volumeDecimalPlaces":2,'
                f'"obqRobVolume":null,"evidence":"Bounds check before power()"}}\'::jsonb,'
                f'\'{{"density60":"849.45","api60":"35","ctl":"0.988","cpl":"1","vcf":"0.988",'
                f'"grossStandardVolume":"988","netStandardVolume":"985.53"}}\'::jsonb,'
                f"'2021-01-15T09:00:00Z',{resolve_ctx});COMMIT;"
            ),
            "crude_parcel_measurement",
        )

        check_certified_measurement(
            query, catalog, trader_tok, str(report["parcelId"]), resolve_ctx
        )

        # Revoking trader grants causes SQL authority check to refuse immediately.
        principal = query(
            "SELECT principal_id FROM security.identity_bindings WHERE issuer='https://preview.invalid' AND subject='trader';"
        )
        grants = query(
            "SELECT string_agg(quote_literal(id::text),',') FROM security.role_grants "
            f"WHERE principal_id='{principal}' AND NOT revoked;"
        )
        try:
            query(
                f"UPDATE security.role_grants SET revoked=true WHERE id::text IN({grants});"
            )
            token = query(
                "SET SESSION AUTHORIZATION preview_authenticator;"
                f"SELECT security.issue_context('https://preview.invalid','trader','human_interactive','{tenant}','{workspace}',NULL,'preview_runtime',60);"
            )
            refuses(
                lambda: query(
                    f"SET SESSION AUTHORIZATION preview_runtime;BEGIN;SELECT security.use_context('{token}');"
                    f"SELECT security.crude_parcel_authority('{catalog}',true);COMMIT;"
                ),
                "crude_parcel_denied",
            )
        finally:
            query(
                f"UPDATE security.role_grants SET revoked=false WHERE id::text IN({grants});"
            )

        print(
            "PASS crude parcels PG19 upgrade + RLS + immutability + HTTP/UI qualification (PM01-PM16)",
            flush=True,
        )

    native_main(
        checks=checks,
        before_migration=before,
        fixture_factory=fixture,
        arguments=["--pg-bin", str(args.pg_bin.resolve())],
        cleanup_ready=lambda: not children,
    )


if __name__ == "__main__":
    main()
