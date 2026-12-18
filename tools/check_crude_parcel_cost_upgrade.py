"""Upgrade populated D533 parcel, attested API MPMS 11.1 measurement and split history from 0491 to HEAD without automatic cost enrollment."""

from __future__ import annotations

import argparse
import json
import os
from collections.abc import Callable
from pathlib import Path
from typing import Any
from uuid import uuid4

from check_crude_parcels import fixture
from check_reference_editing import main as native_main
from check_workspace_clock import runtime_session
from crude_fixture import REVISION
from preview_fixture import catalogue_fixture, trade_booking, trading_fixture

Query = Callable[[str], str]


def run_checks(query: Query, manifest: dict[str, object], pg_bin: Path) -> None:
    """Write genuine 0491 predecessor commands (including attested MPMS 11.1 and split) and compare every retained row through HEAD."""
    catalog, tenant, workspace = (
        str(manifest[key]) for key in ("catalogId", "tenantId", "workspaceId")
    )
    previous = query(
        f"SELECT id FROM market_data.catalogue_publications WHERE catalog_id='{catalog}' ORDER BY publication_order DESC LIMIT 1;"
    )
    query(
        catalogue_fixture(
            manifest,
            "https://preview.invalid",
            role_revisions={"crude": REVISION},
            expected_head=previous or None,
            request_id=str(uuid4()),
        )
    )
    query(trading_fixture(catalog))
    point = json.loads(
        query(
            "SELECT to_jsonb(p)::text FROM ref_data.crude_delivery_points p "
            f"WHERE catalog_id='{manifest['referenceCatalogId']}' AND revision_id='{manifest['referenceRevisionId']}' "
            "ORDER BY commodity_code,grade_code,facility_code,custody_point_code LIMIT 1;"
        )
    )
    parties = trade_booking()

    def record(
        command: dict[str, object],
        computed: dict[str, object] | None = None,
        *,
        effective_at: str = "2021-01-15T07:00:00Z",
    ) -> dict[str, object]:
        token = query(
            "SET SESSION AUTHORIZATION preview_authenticator;"
            "SELECT security.issue_context('https://preview.invalid','trader','human_interactive',"
            f"'{tenant}','{workspace}',NULL,'preview_runtime',60);"
        )
        body = json.dumps(command).replace("'", "''")
        result = "NULL" if computed is None else "'" + json.dumps(computed) + "'::jsonb"
        return json.loads(
            query(
                "SET SESSION AUTHORIZATION preview_runtime;BEGIN;"
                f"SELECT security.use_context('{token}');"
                f"SELECT security.record_crude_parcel_command('{catalog}','{uuid4()}','{command['kind']}',"
                f"'{body}'::jsonb,{result},'{effective_at}',"
                f"security.resolve_operation_context('{catalog}','2021-01-15',NULL))::text;COMMIT;"
            )
        )

    def read_parcel(parcel_id: str, known_at: str | None) -> dict[str, Any]:
        known_arg = "NULL" if known_at is None else f"'{known_at}'::timestamptz"
        token1 = query(
            "SET SESSION AUTHORIZATION preview_authenticator;"
            "SELECT security.issue_context('https://preview.invalid','trader','human_interactive',"
            f"'{tenant}','{workspace}',NULL,'preview_runtime',60);"
        )
        ctx = query(
            "SET SESSION AUTHORIZATION preview_runtime;BEGIN;"
            f"SELECT security.use_context('{token1}');"
            f"SELECT security.resolve_operation_context('{catalog}','2021-01-15',{known_arg});COMMIT;"
        )
        token2 = query(
            "SET SESSION AUTHORIZATION preview_authenticator;"
            "SELECT security.issue_context('https://preview.invalid','trader','human_interactive',"
            f"'{tenant}','{workspace}',NULL,'preview_runtime',60);"
        )
        return json.loads(
            query(
                "SET SESSION AUTHORIZATION preview_runtime;BEGIN;"
                f"SELECT security.use_context('{token2}');"
                f"SELECT security.use_market_context('{catalog}','{ctx}');"
                f"SELECT security.use_trading_context('{catalog}','2021-01-15T23:59:59Z');"
                f"SELECT security.read_crude_parcel('{catalog}','{parcel_id}')::text;COMMIT;"
            )
        )

    created = record(
        {
            "kind": "create",
            "parcelKey": "SYNTHETIC-COST-UPGRADE",
            "transportMode": "pipeline",
            "legalEntityId": parties["legalEntityId"],
            "legalEntityRevision": parties["legalEntityRevision"],
            "deliveryReferenceCatalogId": point["catalog_id"],
            "deliveryReferenceRevisionId": point["revision_id"],
            "commodityCode": point["commodity_code"],
            "gradeCode": point["grade_code"],
            "originFacilityCode": point["facility_code"],
            "originCustodyPointCode": point["custody_point_code"],
            "destinationFacilityCode": point["facility_code"],
            "destinationCustodyPointCode": point["custody_point_code"],
            "stage": "planned",
            "liftingFrom": "2021-01-15T00:00:00Z",
            "liftingTo": "2021-01-15T23:00:00Z",
            "quantity": "100",
            "carrierReference": "SYNTHETIC-BATCH",
            "discrepancyTolerancePercent": None,
            "evidence": "Synthetic populated predecessor",
        }
    )
    created_outcome = created["outcome"]
    assert isinstance(created_outcome, dict)
    parcel = str(created_outcome["parcelId"])
    cert_meas = record(
        {
            "kind": "measure",
            "parcelId": parcel,
            "expectedStateVersion": created_outcome["stateVersion"],
            "role": "load_shore",
            "ticketKey": "SYNTHETIC-TICKET",
            "expectedPreviousMeasurementId": None,
            "observedAt": "2021-01-15T06:00:00Z",
            "method": "direct_certified_nsv_v1",
            "netStandardVolume": "99",
            "grossStandardVolume": "100",
            "bswPercent": "1",
            "obqRobVolume": None,
            "evidence": "Synthetic certified standard volume",
        },
        {
            "density60": None,
            "api60": None,
            "ctl": None,
            "cpl": None,
            "vcf": None,
            "grossStandardVolume": "100",
            "netStandardVolume": "99",
        },
        effective_at="2021-01-15T07:01:00Z",
    )
    cert_outcome = cert_meas["outcome"]
    assert isinstance(cert_outcome, dict)

    # Capture an explicit earlier knowledge cutoff AFTER cert_meas and BEFORE attested API MPMS 11.1 measurement & split.
    cert_token = query(
        "SET SESSION AUTHORIZATION preview_authenticator;"
        "SELECT security.issue_context('https://preview.invalid','trader','human_interactive',"
        f"'{tenant}','{workspace}',NULL,'preview_runtime',60);"
    )
    early_known_at = query(
        "SET SESSION AUTHORIZATION preview_runtime;BEGIN;"
        f"SELECT security.use_context('{cert_token}');"
        "SELECT to_char(c.known_at AT TIME ZONE 'UTC','YYYY-MM-DD\"T\"HH24:MI:SS.US\"Z\"') "
        f"FROM security.resolve_read_cut('{catalog}','2021-01-15',NULL,false) c;COMMIT;"
    )
    assert early_known_at.endswith("Z"), early_known_at
    early_snapshot_before = read_parcel(parcel, early_known_at)
    assert len(early_snapshot_before["measurements"]) == 1, early_snapshot_before
    assert early_snapshot_before["splits"] == [], early_snapshot_before
    assert query(
        f"SELECT clock_timestamp() > '{early_known_at}'::timestamptz;"
    ) == "t" or query(
        f"SELECT pg_sleep(0.01), clock_timestamp() > '{early_known_at}'::timestamptz;"
    ).endswith("|t")

    # Record an authenticated API MPMS 11.1 measurement via the two-connection issuer custody protocol.
    environment = {k: v for k, v in os.environ.items() if not k.startswith("PG")}
    environment.update(
        PGHOST=query("SHOW unix_socket_directories;"),
        PGPORT=query("SHOW port;"),
        PGDATABASE=query("SELECT current_database();"),
        PGUSER="preview_owner",
        PGTZ="UTC",
    )
    psql = [str(pg_bin / "psql"), "-X", "-qAt", "-v", "ON_ERROR_STOP=1"]
    mpms_body = {
        "kind": "measure",
        "parcelId": parcel,
        "expectedStateVersion": int(
            query(f"SELECT trading.crude_parcel_state_version('{catalog}','{parcel}');")
        ),
        "role": "in_tank_gauge",
        "ticketKey": "SYNTHETIC-MPMS-0491",
        "expectedPreviousMeasurementId": None,
        "observedAt": "2021-01-15T06:30:00Z",
        "method": "api_mpms_11_1_2004_ad2_v1",
        "commodityGroup": "crude_oil",
        "grossObservedVolume": "100",
        "observedTemperature": "85",
        "temperatureScale": "fahrenheit",
        "gaugePressurePsi": "0",
        "densityBasis": "api_60f",
        "densityInput": "35",
        "glassHydrometerCorrection": False,
        "bswPercent": "0",
        "meterFactor": "1",
        "vcfDecimalPlaces": 5,
        "volumeDecimalPlaces": 2,
        "obqRobVolume": None,
        "evidence": "Synthetic attested API MPMS 11.1 predecessor",
    }
    mpms_computed = {
        "density60": "849.013598",
        "api60": "35",
        "ctl": "0.98812593",
        "cpl": "1",
        "vcf": "0.98813",
        "grossStandardVolume": "98.81",
        "netStandardVolume": "98.81",
    }
    mpms_op = str(uuid4())
    mpms_at = "2021-01-15T07:02:00Z"
    mpms_body_sql = "'" + json.dumps(mpms_body).replace("'", "''") + "'::jsonb"
    mpms_comp_sql = "'" + json.dumps(mpms_computed).replace("'", "''") + "'::jsonb"
    with runtime_session(psql, environment) as runtime:
        tok = query(
            "SET SESSION AUTHORIZATION preview_authenticator;"
            f"SELECT security.issue_context('https://preview.invalid','trader','human_interactive',"
            f"'{tenant}','{workspace}',NULL,'preview_runtime',60);"
        )
        info = runtime(
            f"BEGIN;SELECT security.use_context('{tok}');"
            f"SELECT pg_backend_pid(),pg_current_xact_id(),security.resolve_operation_context('{catalog}','2021-01-15',NULL);"
        )
        pid_s, xid_s, ctx_id = info.split("|")
        proof = query(
            "SET SESSION AUTHORIZATION preview_authenticator;"
            f"SELECT security.attest_crude_parcel_measurement({int(pid_s)},'{int(xid_s)}'::xid8,"
            f"'{catalog}','{ctx_id}','{mpms_op}',{mpms_body_sql},{mpms_comp_sql},'{mpms_at}'::timestamptz);"
        )
        mpms_res = json.loads(
            runtime(
                f"SELECT security.record_crude_parcel_command('{catalog}','{mpms_op}','measure',"
                f"{mpms_body_sql},{mpms_comp_sql},'{mpms_at}','{ctx_id}','{proof}')::text;"
            )
        )
        runtime("SELECT security.finish_operation_read();COMMIT;")
    assert mpms_res["outcome"]["changed"] is True

    # Record a governing selection and a split at 0491.
    cur_parcel = read_parcel(parcel, None)
    gov_list = cur_parcel["governingSelections"]
    assert isinstance(gov_list, list) and gov_list
    prev_gov_rev = int(gov_list[-1]["revision"])
    record(
        {
            "kind": "governing",
            "parcelId": parcel,
            "expectedStateVersion": int(
                query(
                    f"SELECT trading.crude_parcel_state_version('{catalog}','{parcel}');"
                )
            ),
            "expectedGoverningRevision": prev_gov_rev,
            "supplyBasisKind": "measurement_ticket",
            "supplyMeasurementId": str(cert_outcome["measurementId"]),
            "dispositionBasisKind": "planned_schedule",
            "dispositionMeasurementId": None,
            "evidence": "Synthetic 0491 governing selection",
        },
        effective_at="2021-01-15T07:03:00Z",
    )
    record(
        {
            "kind": "split",
            "parcelId": parcel,
            "expectedStateVersion": int(
                query(
                    f"SELECT trading.crude_parcel_state_version('{catalog}','{parcel}');"
                )
            ),
            "childParcelKey": "SYNTHETIC-COST-UPGRADE-DAUGHTER",
            "childTransportMode": "pipeline",
            "childOriginFacilityCode": point["facility_code"],
            "childOriginCustodyPointCode": point["custody_point_code"],
            "childDestinationFacilityCode": point["facility_code"],
            "childDestinationCustodyPointCode": point["custody_point_code"],
            "childLiftingFrom": "2021-01-15T00:00:00Z",
            "childLiftingTo": "2021-01-15T23:00:00Z",
            "quantity": "40",
            "carrierReference": "SYNTHETIC-BATCH-CHILD",
            "discrepancyTolerancePercent": None,
            "evidence": "Synthetic 0491 parcel split",
        },
        effective_at="2021-01-15T07:04:00Z",
    )

    tables = (
        "crude_parcels",
        "crude_parcel_stages",
        "crude_parcel_splits",
        "crude_parcel_governing_selections",
        "crude_parcel_measurements",
        "crude_parcel_commands",
        "knowledge_receipts",
    )
    snapshots = {
        table: query(
            f"SELECT coalesce(jsonb_agg(to_jsonb(t) ORDER BY to_jsonb(t)::text),'[]'::jsonb)::text FROM trading.{table} t;"
        )
        for table in tables
    }

    migrations_dir = Path(__file__).resolve().parents[1] / "db/migrations"
    post_0491 = sorted(
        path
        for path in migrations_dir.glob("*.sql")
        if int(path.name.split("_", 1)[0]) > 491
    )
    applied_names = {p.name for p in post_0491}
    for required in (
        "0492_crude_parcel_cost_scopes.sql",
        "0522_crude_parcel_cost_sources.sql",
        "0532_crude_parcel_freight_corrections.sql",
        "0536_crude_parcel_cost_workspace.sql",
        "0537_crude_parcels_assistant_page.sql",
    ):
        assert required in applied_names, (required, sorted(applied_names))
    for migration in post_0491:
        query(migration.read_text())

    for table, retained in snapshots.items():
        assert (
            query(
                f"SELECT coalesce(jsonb_agg(to_jsonb(t) ORDER BY to_jsonb(t)::text),'[]'::jsonb)::text FROM trading.{table} t;"
            )
            == retained
        ), f"Migration chain mutated trading.{table}"

    for zero_table in (
        "trading.crude_parcel_cost_enrollments",
        "accounting.books",
        "accounting.book_coverage_revisions",
        "accounting.crude_acquisition_evidence",
        "accounting.crude_freight_coverage",
        "accounting.crude_cost_determinations",
        "accounting.crude_cost_statements",
        "accounting.crude_freight_adjustments",
    ):
        assert query(f"SELECT count(*) FROM {zero_table};") == "0", zero_table

    # Verify exact older knowledge-view replay AND current state replay after upgrading to HEAD.
    early_after = read_parcel(parcel, early_known_at)
    assert {k: v for k, v in early_after.items() if k != "authorityUntil"} == {
        k: v for k, v in early_snapshot_before.items() if k != "authorityUntil"
    }, (early_after, early_snapshot_before)
    latest_after = read_parcel(parcel, None)
    assert len(latest_after["measurements"]) == 2
    assert len(latest_after["splits"]) == 1
    print(
        f"PASS populated D533 0491-to-HEAD ({len(post_0491)} migrations) upgrade: "
        "exact parcels, attested API MPMS 11.1 measurement, governing selection, split, knowledge receipts and older cutoff replay; zero auto-enrollment",
        flush=True,
    )


def main() -> None:
    """Run the 0491-to-HEAD populated D533 upgrade qualification in disposable PostgreSQL."""
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--pg-bin", type=Path, required=True)
    args = parser.parse_args()
    pg_bin = args.pg_bin.resolve()
    native_main(
        checks=lambda query, manifest: run_checks(query, manifest, pg_bin),
        fixture_factory=fixture,
        arguments=["--pg-bin", str(pg_bin)],
        through_migration="0491",
    )


if __name__ == "__main__":
    main()
