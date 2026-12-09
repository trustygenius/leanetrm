"""Independent PostgreSQL 19 native checks for extrinsic battery valuation policies (0542 / D579)."""

from __future__ import annotations

import json
import sys
from collections.abc import Callable, Mapping
from copy import deepcopy
from pathlib import Path
from typing import Any
from uuid import uuid4

ROOT = Path(__file__).resolve().parents[1]
if str(ROOT / "tools") not in sys.path:
    sys.path.insert(0, str(ROOT / "tools"))

from check_reference_editing import main
from preview_fixture import trade_booking, trading_fixture

BOOKED_AT = "2020-12-15T16:00:00Z"
T1 = "2020-12-15T17:00:00Z"
T2 = "2020-12-15T18:00:00Z"
T3 = "2020-12-15T19:00:00Z"
T4 = "2020-12-15T20:00:00Z"
T5 = "2020-12-15T21:00:00Z"
DELIVERY_FROM = "2021-01-10T00:00:00Z"
DELIVERY_TO = "2021-01-10T12:00:00Z"
BOOK_ID = "d1000000-0000-0000-0000-000000000001"


def _literal(value: object) -> str:
    return json.dumps(value).replace("'", "''")


def run_checks(query: Callable[..., str], manifest: dict[str, object]) -> None:
    """Exercise migration 0542 tables, RLS, immutability, degradation checks, D238, D375 and worker reads."""
    catalog = str(manifest["catalogId"])
    tenant = str(manifest["tenantId"])
    workspace = str(manifest["workspaceId"])
    rev_id = str(manifest["revisionId"])
    ref_cat = str(manifest["referenceCatalogId"])
    ref_rev = str(manifest["referenceRevisionId"])

    def runtime(sql: str, actor: str = "trader") -> str:
        token = query(
            "SET SESSION AUTHORIZATION preview_authenticator;SELECT security.issue_context("
            f"'https://preview.invalid','{actor}','human_interactive','{tenant}','{workspace}',"
            "NULL,'preview_runtime',120);"
        )
        return query(
            "\\set VERBOSITY verbose\n"
            f"BEGIN;SET LOCAL SESSION AUTHORIZATION preview_runtime;SELECT security.use_context('{token}');"
            f"{sql}COMMIT;"
        )

    def reject(sql: str, code: str, actor: str = "trader") -> None:
        try:
            runtime(sql, actor)
        except RuntimeError as error:
            assert code in str(error), str(error)
        else:
            raise AssertionError(f"Expected refusal '{code}' for SQL: {sql[:120]}")

    def record_policy(body: Mapping[str, object], effective: str = T1) -> str:
        return (
            f"SELECT security.record_battery_valuation_policy("
            f"'{catalog}','{_literal(body)}'::jsonb,'{effective}');"
        )

    def read_policies(
        instrument_ids: list[str], context_id: str | None = None, as_of: str = T5
    ) -> list[dict[str, object]]:
        ctx = context_id or runtime(
            f"SELECT security.resolve_operation_context('{catalog}','{as_of[:10]}',NULL);"
        )
        arr = "ARRAY[" + ",".join(f"'{i}'::uuid" for i in instrument_ids) + "]::uuid[]"
        raw = runtime(
            f"SELECT security.use_market_context('{catalog}','{ctx}');"
            f"SELECT security.use_trading_context('{catalog}','{as_of}');"
            f"SELECT security.read_battery_valuation_policies('{catalog}',{arr})::text;"
        )
        return json.loads(raw.splitlines()[-1])

    def policy_history(
        trade_id: str,
        offset: int = 0,
        limit: int = 25,
        as_of: str = T5,
        context_id: str | None = None,
    ) -> dict[str, object]:
        ctx = context_id or runtime(
            f"SELECT security.resolve_operation_context('{catalog}','{as_of[:10]}',NULL);"
        )
        raw = runtime(
            f"SELECT security.use_market_context('{catalog}','{ctx}');"
            f"SELECT security.use_trading_context('{catalog}','{as_of}');"
            f"SELECT security.battery_valuation_policy_history('{catalog}','{trade_id}',{offset},{limit})::text;"
        )
        return json.loads(raw.splitlines()[-1])

    query(trading_fixture(catalog))

    # 1. Closed tables, owner, RLS, immutability, and ACL verification.
    for table in (
        "battery_valuation_policies",
        "battery_valuation_policy_requests",
    ):
        reject(f"SELECT count(*) FROM trading.{table};", "permission denied")
        rls = query(
            f"SELECT c.relrowsecurity, c.relforcerowsecurity, pg_get_userbyid(c.relowner) "
            f"FROM pg_class c JOIN pg_namespace n ON n.oid=c.relnamespace "
            f"WHERE n.nspname='trading' AND c.relname='{table}';"
        )
        assert rls == "t|t|openetrm_security_owner", rls

    acls = query(
        "SELECT p.proname, pg_get_userbyid(p.proowner), p.prosecdef, "
        "coalesce(array_to_string(p.proconfig, ','), ''), "
        "(SELECT string_agg(a::text, ',' ORDER BY a::text) FROM unnest(p.proacl) a) "
        "FROM pg_proc p JOIN pg_namespace n ON n.oid=p.pronamespace "
        "WHERE n.nspname='security' AND (p.proname LIKE '%battery_valuation_polic%' OR p.proname='read_battery_facility') "
        "ORDER BY p.proname;"
    )
    rows = [line.split("|") for line in acls.splitlines() if line.strip()]
    assert len(rows) == 6, rows
    by_name = {r[0]: r for r in rows}
    worker_readable = {
        "read_battery_valuation_policies",
        "read_battery_facility",
    }
    for name, row in by_name.items():
        assert (
            row[1] == "openetrm_security_owner"
            and row[2] == "t"
            and "search_path=pg_catalog" in row[3]
        ), (name, row)
        if name in worker_readable:
            assert "openetrm_risk_worker=X/openetrm_security_owner" in row[4], row
            assert "openetrm_runtime=X/openetrm_security_owner" in row[4], row
        else:
            assert "openetrm_runtime=X/openetrm_security_owner" in row[4], row
            assert "openetrm_risk_worker" not in row[4], row
    print(
        "PASS 0542 battery: closed tables, RLS, security_owner, and exact runtime/worker ACLs verified",
        flush=True,
    )

    # 2. Save one battery facility and one thermal facility, then seed booked operating rights for both.
    battery_facility_id = str(uuid4())
    battery_terms: dict[str, object] = {
        "kind": "battery",
        "definitionCatalogId": catalog,
        "definitionRevisionId": rev_id,
        "referenceCatalogId": ref_cat,
        "referenceRevisionId": ref_rev,
        "facilityCode": "test_facility_a",
        "clockCode": "test_utc",
        "intervalMinutes": 60,
        "powerQuantityCode": "test_power_megawatt",
        "energyQuantityCode": "test_power_quantity",
        "fuelQuantityCode": None,
        "battery": {
            "maximumChargeMw": "10",
            "maximumDischargeMw": "10",
            "minimumStoredMwh": "0",
            "maximumStoredMwh": "20",
            "chargeEfficiency": "0.9",
            "dischargeEfficiency": "0.9",
            "meterBoundary": "grid_side_ac",
            "lossPolicy": "zero_auxiliary_and_self_discharge",
            "capacityPolicy": "fixed",
            "simultaneousPolicy": "prohibited",
            "chargingOrigin": "grid",
            "throughputPolicy": "uncapped",
            "maximumThroughputMwh": None,
        },
        "thermal": None,
        "solar": None,
        "implementation": "structured_power_facility_v1",
    }
    battery_facility: dict[str, object] = {
        "id": battery_facility_id,
        "version": 1,
        "effectiveFrom": "2020-01-01T00:00:00Z",
        "effectiveTo": "2022-01-01T00:00:00Z",
        "terms": battery_terms,
    }
    runtime(
        f"SELECT physical.save_power_operating_facility('{catalog}','{uuid4()}',0,'{_literal(battery_facility)}'::jsonb);",
        actor="editor",
    )

    thermal_facility_id = str(uuid4())
    thermal_terms: dict[str, object] = deepcopy(battery_terms)
    thermal_terms.update(
        kind="thermal",
        fuelQuantityCode="test_gas_quantity",
        battery=None,
        thermal={
            "minimumOutputMw": "40",
            "maximumOutputMw": "100",
            "rampUpMwPerHour": "60",
            "rampDownMwPerHour": "60",
            "startupMaximumOutputMw": "60",
            "shutdownMaximumOutputMw": "60",
            "minimumUpMinutes": 120,
            "minimumDownMinutes": 120,
            "startupLeadMinutes": 60,
            "maximumStarts": 4,
            "consumptionHeatRate": "8",
            "consumptionNoLoadFuelPerHour": "20",
            "consumptionStartupFuel": "100",
        },
    )
    thermal_facility: dict[str, object] = {
        "id": thermal_facility_id,
        "version": 1,
        "effectiveFrom": "2020-01-01T00:00:00Z",
        "effectiveTo": "2022-01-01T00:00:00Z",
        "terms": thermal_terms,
    }
    runtime(
        f"SELECT physical.save_power_operating_facility('{catalog}','{uuid4()}',0,'{_literal(thermal_facility)}'::jsonb);",
        actor="editor",
    )

    trader_actor = query(
        "SELECT principal_id FROM security.identity_bindings WHERE subject='trader';"
    )
    parties = trade_booking()

    def seed_operating_trade(
        facility_id: str, delivery_from: str, delivery_to: str
    ) -> tuple[str, str]:
        trade_id = str(uuid4())
        instrument_id = str(uuid4())
        op_id = str(uuid4())
        query(
            "BEGIN;"
            "SET LOCAL session_replication_role='replica';"
            "DO $$DECLARE pub integer; BEGIN "
            f"SELECT coalesce(max(publication_order),0)+1 INTO pub FROM trading.publications WHERE catalog_id='{catalog}';"
            f"INSERT INTO trading.publications VALUES('{catalog}',pub,pg_current_xact_id());"
            f"INSERT INTO trading.instruments(catalog_id,id,publication_order,effective_at) "
            f"VALUES('{catalog}','{instrument_id}',pub,'{BOOKED_AT}');"
            f"INSERT INTO trading.power_operating_instruments VALUES("
            f"'{catalog}','{instrument_id}','{rev_id}','{ref_cat}','{ref_rev}','{facility_id}',1,"
            f"'{delivery_from}','{delivery_to}','test_resource_right_quantity','usd','{{}}'::jsonb,pub,'{BOOKED_AT}');"
            f"INSERT INTO trading.trades(catalog_id,id,book_id,operation_id,actor_id,request,publication_order,effective_at) "
            f"VALUES('{catalog}','{trade_id}','{BOOK_ID}','{op_id}','{trader_actor}','{{}}'::jsonb,pub,'{BOOKED_AT}');"
            f"INSERT INTO trading.operating_trade_revisions VALUES("
            f"'{catalog}','{trade_id}',1,'{instrument_id}','{BOOK_ID}','{op_id}','{trader_actor}',pub,'{BOOKED_AT}',"
            f"'{parties['legalEntityId']}',{parties['legalEntityRevision']},'{parties['counterpartyId']}',{parties['counterpartyRevision']});"
            "END$$;"
            "COMMIT;"
        )
        return trade_id, instrument_id

    battery_trade, battery_inst = seed_operating_trade(
        battery_facility_id, DELIVERY_FROM, DELIVERY_TO
    )
    thermal_trade, thermal_inst = seed_operating_trade(
        thermal_facility_id, "2021-01-11T00:00:00Z", "2021-01-11T12:00:00Z"
    )
    started_trade, _started_inst = seed_operating_trade(
        battery_facility_id, "2020-12-15T16:30:00Z", "2020-12-16T04:30:00Z"
    )

    # Zero backfilled rows on booked battery right.
    assert query("SELECT count(*) FROM trading.battery_valuation_policies;") == "0"
    assert read_policies([battery_inst], as_of=BOOKED_AT) == []
    print(
        "PASS 0542 battery: booked battery rights carry zero fabricated default valuation policies",
        flush=True,
    )

    # 3. Authority, kind, lifecycle, degradation and strict parameter validation refusals.
    deg_linear: dict[str, object] = {
        "mode": "linear_throughput_v1",
        "costPerMwh": "2.50",
        "basis": "grid_charge_plus_discharge",
        "valuationMode": "deduct_from_pv",
    }
    cmd_1f: dict[str, Any] = {
        "operationId": str(uuid4()),
        "convention": "battery_valuation_policy_v1",
        "tradeId": battery_trade,
        "expectedRevision": 0,
        "reason": "Adopt 1F OU lattice DP with linear wear",
        "model": "battery_1f_ou_lattice_dp_v1",
        "parameters": {
            "meanReversionRate": "6.50",
            "socLevels": 17,
            "throughputLevels": 1,
            "degradation": deepcopy(deg_linear),
        },
    }
    reject(record_policy(cmd_1f), "42501", actor="viewer")

    thermal_cmd = deepcopy(cmd_1f)
    thermal_cmd.update(operationId=str(uuid4()), tradeId=thermal_trade)
    reject(record_policy(thermal_cmd), "battery_extrinsic_kind")

    started_cmd = deepcopy(cmd_1f)
    started_cmd.update(operationId=str(uuid4()), tradeId=started_trade)
    reject(record_policy(started_cmd, effective=T1), "operating_delivery_lifecycle")

    for mutate, expected_err in [
        (lambda b: b.update(convention="wrong_v1"), "battery_extrinsic_input"),
        (lambda b: b.update(extra="x"), "battery_extrinsic_input"),
        (lambda b: b.update(reason="   "), "battery_extrinsic_input"),
        (lambda b: b.update(model="unknown_model_v1"), "battery_extrinsic_policy"),
        (
            lambda b: b.update(model="battery_supplied_plan_v1"),
            "battery_extrinsic_policy",
        ),
        (
            lambda b: b["parameters"].update(meanReversionRate="-0.1"),
            "battery_extrinsic_policy",
        ),
        (
            lambda b: b["parameters"].update(meanReversionRate="50.1"),
            "battery_extrinsic_policy",
        ),
        (lambda b: b["parameters"].update(socLevels=4), "battery_extrinsic_policy"),
        (lambda b: b["parameters"].update(socLevels=66), "battery_extrinsic_policy"),
        (
            lambda b: b["parameters"].update(throughputLevels=18),
            "battery_extrinsic_policy",
        ),
        (
            lambda b: b["parameters"].update(degradation={"mode": "unknown"}),
            "battery_extrinsic_policy",
        ),
        (
            lambda b: b["parameters"].update(
                degradation={"mode": "none_v1", "costPerMwh": "0"}
            ),
            "battery_extrinsic_policy",
        ),
        (
            lambda b: b["parameters"]["degradation"].update(costPerMwh="-1"),
            "battery_extrinsic_policy",
        ),
        (
            lambda b: b["parameters"]["degradation"].update(basis="bad_basis"),
            "battery_extrinsic_policy",
        ),
        (
            lambda b: b["parameters"]["degradation"].update(valuationMode="bad_mode"),
            "battery_extrinsic_policy",
        ),
        (
            lambda b: b.update(
                model="battery_2f_lsmc_v1",
                parameters={
                    "shortMeanReversionRate": "1",
                    "longMeanReversionRate": "5",
                    "shortFactorWeight": "0.7",
                    "longFactorWeight": "0.3",
                    "shortLongCorrelation": "0.2",
                    "socLevels": 11,
                    "throughputLevels": 1,
                    "pathCount": 256,
                    "seed": 42,
                    "basisOrder": 2,
                    "degradation": {"mode": "none_v1"},
                },
            ),
            "battery_extrinsic_policy",
        ),
        (
            lambda b: b.update(
                model="battery_2f_lsmc_v1",
                parameters={
                    "shortMeanReversionRate": "8",
                    "longMeanReversionRate": "1",
                    "shortFactorWeight": "0.7",
                    "longFactorWeight": "0.3",
                    "shortLongCorrelation": "0.2",
                    "socLevels": 11,
                    "throughputLevels": 1,
                    "pathCount": 255,
                    "seed": 42,
                    "basisOrder": 2,
                    "degradation": {"mode": "none_v1"},
                },
            ),
            "battery_extrinsic_policy",
        ),
        (
            lambda b: b.update(
                model="battery_2f_lsmc_v1",
                parameters={
                    "shortMeanReversionRate": "8",
                    "longMeanReversionRate": "1",
                    "shortFactorWeight": "0.7",
                    "longFactorWeight": "0.3",
                    "shortLongCorrelation": "0.2",
                    "socLevels": 11,
                    "throughputLevels": 1,
                    "pathCount": 256,
                    "seed": 9007199254740992,
                    "basisOrder": 2,
                    "degradation": {"mode": "none_v1"},
                },
            ),
            "battery_extrinsic_policy",
        ),
        (
            lambda b: b.update(
                model="battery_2f_lsmc_v1",
                parameters={
                    "shortMeanReversionRate": "5",
                    "longMeanReversionRate": "5",
                    "shortFactorWeight": "1",
                    "longFactorWeight": "1",
                    "shortLongCorrelation": "-1",
                    "socLevels": 11,
                    "throughputLevels": 1,
                    "pathCount": 256,
                    "seed": 42,
                    "basisOrder": 2,
                    "degradation": {"mode": "none_v1"},
                },
            ),
            "battery_extrinsic_policy",
        ),
        (
            lambda b: b.update(
                model="battery_rolling_intrinsic_spread_v1",
                parameters={
                    "socLevels": 11,
                    "throughputLevels": 1,
                    "spreadOptionModel": "bad_spread_v1",
                    "correlationDecayRatePerHour": "0.1",
                    "basketPairingPolicy": "intraday_greedy_envelope_v1",
                    "degradation": {"mode": "none_v1"},
                },
            ),
            "battery_extrinsic_policy",
        ),
    ]:
        bad = deepcopy(cmd_1f)
        bad["operationId"] = str(uuid4())
        mutate(bad)
        reject(record_policy(bad), expected_err)

    assert query("SELECT count(*) FROM trading.battery_valuation_policies;") == "0"
    migration_sql = (
        ROOT / "db/migrations/0542_battery_extrinsic_valuation.sql"
    ).read_text(encoding="utf-8")
    assert "730849102" in migration_sql and "730849103" not in migration_sql, (
        "0542 must serialize trading.publications with advisory lock 730849102"
    )
    print(
        "PASS 0542 battery: authority, kind, lifecycle, degradation and strict parameter refusals verified",
        flush=True,
    )

    # 4. D238 lifecycle: rev 1, exact replay, status/replay RPCs, conflict, same-head no-op, stale, A->B->C->A->supplied_plan.
    r1 = json.loads(runtime(record_policy(cmd_1f, effective=T1)))
    assert (
        r1["changed"] is True
        and r1["revision"] == 1
        and r1["model"] == "battery_1f_ou_lattice_dp_v1"
    ), r1

    assert json.loads(runtime(record_policy(cmd_1f, effective=T1))) == r1
    assert (
        json.loads(
            runtime(
                f"SELECT security.battery_valuation_policy_status('{catalog}','{cmd_1f['operationId']}')::text;"
            )
        )
        == r1
    )
    assert (
        json.loads(
            runtime(
                f"SELECT security.battery_valuation_policy_replay('{catalog}','{_literal(cmd_1f)}'::jsonb,'{T1}')::text;"
            )
        )
        == r1
    )

    reject(record_policy(cmd_1f, effective=T2), "battery_request_conflict")
    reject(
        f"SELECT security.battery_valuation_policy_replay('{catalog}','{_literal(cmd_1f)}'::jsonb,'{T2}');",
        "battery_request_conflict",
    )

    conflict = deepcopy(cmd_1f)
    conflict["reason"] = "Different reason on same opId"
    reject(record_policy(conflict, effective=T1), "battery_request_conflict")
    reject(
        f"SELECT security.battery_valuation_policy_replay('{catalog}','{_literal(conflict)}'::jsonb,'{T1}');",
        "battery_request_conflict",
    )

    # Same-head no-op with normalized decimal spelling ("6.5" == "6.50" and "2.5" == "2.50").
    noop_cmd = deepcopy(cmd_1f)
    noop_cmd["operationId"] = str(uuid4())
    noop_cmd["parameters"] = {
        "meanReversionRate": "6.5",
        "socLevels": 17,
        "throughputLevels": 1,
        "degradation": {
            "mode": "linear_throughput_v1",
            "costPerMwh": "2.5",
            "basis": "grid_charge_plus_discharge",
            "valuationMode": "deduct_from_pv",
        },
    }
    r1_noop = json.loads(runtime(record_policy(noop_cmd, effective=T1)))
    assert (
        r1_noop["changed"] is False
        and r1_noop["revision"] == 1
        and r1_noop["policyId"] == r1["policyId"]
    ), r1_noop

    # Stale expectedRevision and backward effective_at refused.
    cmd_lsmc: dict[str, Any] = {
        "operationId": str(uuid4()),
        "convention": "battery_valuation_policy_v1",
        "tradeId": battery_trade,
        "expectedRevision": 0,
        "reason": "Switch to 2F short/long LSMC",
        "model": "battery_2f_lsmc_v1",
        "parameters": {
            "shortMeanReversionRate": "12.0",
            "longMeanReversionRate": "1.50",
            "shortFactorWeight": "0.70",
            "longFactorWeight": "0.30",
            "shortLongCorrelation": "0.25",
            "socLevels": 17,
            "throughputLevels": 1,
            "pathCount": 512,
            "seed": 42,
            "basisOrder": 2,
            "degradation": {"mode": "none_v1"},
        },
    }
    reject(record_policy(cmd_lsmc, effective=T2), "battery_policy_stale")

    cmd_lsmc["operationId"] = str(uuid4())
    cmd_lsmc["expectedRevision"] = 1
    reject(record_policy(cmd_lsmc, effective=BOOKED_AT), "battery_policy_time")

    r2 = json.loads(runtime(record_policy(cmd_lsmc, effective=T2)))
    assert (
        r2["changed"] is True
        and r2["revision"] == 2
        and r2["model"] == "battery_2f_lsmc_v1"
    ), r2

    # Rev 3: Rolling Intrinsic + Spread Option Basket
    cmd_roll: dict[str, Any] = {
        "operationId": str(uuid4()),
        "convention": "battery_valuation_policy_v1",
        "tradeId": battery_trade,
        "expectedRevision": 2,
        "reason": "Switch to Rolling Intrinsic spread basket",
        "model": "battery_rolling_intrinsic_spread_v1",
        "parameters": {
            "socLevels": 17,
            "throughputLevels": 1,
            "spreadOptionModel": "kirk_lognormal_v1",
            "correlationDecayRatePerHour": "0.10",
            "basketPairingPolicy": "intraday_greedy_envelope_v1",
            "degradation": {
                "mode": "linear_throughput_v1",
                "costPerMwh": "3.00",
                "basis": "discharged_energy",
                "valuationMode": "dispatch_hurdle_only",
            },
        },
    }
    r3 = json.loads(runtime(record_policy(cmd_roll, effective=T3)))
    assert (
        r3["changed"] is True
        and r3["revision"] == 3
        and r3["model"] == "battery_rolling_intrinsic_spread_v1"
    ), r3

    # Rev 4: A -> B -> C -> A reversion appends revision 4!
    cmd_back = deepcopy(cmd_1f)
    cmd_back.update(
        operationId=str(uuid4()),
        expectedRevision=3,
        reason="Return to 1F OU lattice DP",
    )
    r4 = json.loads(runtime(record_policy(cmd_back, effective=T4)))
    assert (
        r4["changed"] is True
        and r4["revision"] == 4
        and r4["model"] == "battery_1f_ou_lattice_dp_v1"
    ), r4

    # Rev 5: Explicit reversion to supplied-plan valuation.
    cmd_plan: dict[str, Any] = {
        "operationId": str(uuid4()),
        "convention": "battery_valuation_policy_v1",
        "tradeId": battery_trade,
        "expectedRevision": 4,
        "reason": "Revert to booked supplied-plan valuation",
        "model": "battery_supplied_plan_v1",
        "parameters": None,
    }
    r5 = json.loads(runtime(record_policy(cmd_plan, effective=T5)))
    assert (
        r5["changed"] is True
        and r5["revision"] == 5
        and r5["model"] == "battery_supplied_plan_v1"
    ), r5
    print(
        "PASS 0542 battery: D238 replay, conflict, same-head no-op, optimistic lock, and 5-revision lifecycle verified",
        flush=True,
    )

    # 5. D375 commit-certified historical cutoffs + paged history + immutability triggers.
    assert read_policies([battery_inst], as_of=BOOKED_AT) == []
    p_t1 = read_policies([battery_inst], as_of=T1)
    assert (
        len(p_t1) == 1
        and p_t1[0]["revision"] == 1
        and p_t1[0]["parameters"]
        == {
            "meanReversionRate": "6.5",
            "socLevels": 17,
            "throughputLevels": 1,
            "degradation": {
                "mode": "linear_throughput_v1",
                "costPerMwh": "2.5",
                "basis": "grid_charge_plus_discharge",
                "valuationMode": "deduct_from_pv",
            },
        }
    ), p_t1
    assert read_policies([battery_inst], as_of=T2)[0]["revision"] == 2
    assert read_policies([battery_inst], as_of=T3)[0]["revision"] == 3
    assert read_policies([battery_inst], as_of=T4)[0]["revision"] == 4
    p_t5 = read_policies([battery_inst], as_of=T5)
    assert (
        p_t5[0]["revision"] == 5
        and p_t5[0]["model"] == "battery_supplied_plan_v1"
        and p_t5[0]["parameters"] is None
    )

    page1 = policy_history(battery_trade, offset=0, limit=2, as_of=T5)
    page2 = policy_history(battery_trade, offset=2, limit=2, as_of=T5)
    page3 = policy_history(battery_trade, offset=4, limit=2, as_of=T5)
    revs1 = page1["revisions"]
    revs2 = page2["revisions"]
    revs3 = page3["revisions"]
    assert (
        isinstance(revs1, list) and isinstance(revs2, list) and isinstance(revs3, list)
    )
    assert [r["revision"] for r in revs1] == [5, 4] and page1["hasMore"] is True, page1
    assert [r["revision"] for r in revs2] == [3, 2] and page2["hasMore"] is True, page2
    assert [r["revision"] for r in revs3] == [1] and page3["hasMore"] is False, page3

    for stmt in (
        "UPDATE trading.battery_valuation_policies SET reason='tampered';",
        "DELETE FROM trading.battery_valuation_policies;",
        "UPDATE trading.battery_valuation_policy_requests SET outcome='{}'::jsonb;",
        "DELETE FROM trading.battery_valuation_policy_requests;",
    ):
        try:
            query(stmt)
        except RuntimeError as error:
            assert (
                "immutable" in str(error).lower() or "knowledge" in str(error).lower()
            ), str(error)
        else:
            raise AssertionError(f"Expected immutability trigger refusal for: {stmt}")

    # 6. Facility read RPC + risk-worker role admission check.
    ctx_t5 = runtime(
        f"SELECT security.resolve_operation_context('{catalog}','{T5[:10]}',NULL);"
    )
    fac_raw = runtime(
        f"SELECT security.use_market_context('{catalog}','{ctx_t5}');"
        f"SELECT security.use_trading_context('{catalog}','{T5}');"
        f"SELECT security.read_battery_facility('{catalog}','{battery_inst}')::text;"
    )
    fac_env = json.loads(fac_raw.splitlines()[-1])
    assert fac_env["hasLocation"] is True, fac_env
    assert fac_env["locationClockCode"] == "test_utc", fac_env
    assert fac_env["facility"]["id"] == battery_facility_id, fac_env
    assert fac_env["facility"]["terms"]["kind"] == "battery", fac_env

    # Non-battery instrument refused by read_battery_facility.
    reject(
        f"SELECT security.use_market_context('{catalog}','{ctx_t5}');"
        f"SELECT security.use_trading_context('{catalog}','{T5}');"
        f"SELECT security.read_battery_facility('{catalog}','{thermal_inst}')::text;",
        "operating_position_unavailable",
    )

    try:
        query(
            f"BEGIN;SET LOCAL SESSION AUTHORIZATION openetrm_risk_worker;"
            f"SELECT security.record_battery_valuation_policy('{catalog}','{{}}'::jsonb,'{T5}');COMMIT;"
        )
    except RuntimeError as error:
        assert "permission denied" in str(error), str(error)
    else:
        raise AssertionError(
            "Risk worker must never have write permission on battery valuation policies."
        )

    for worker_fn in (
        f"SELECT security.read_battery_valuation_policies('{catalog}',ARRAY['{battery_inst}'::uuid]);",
        f"SELECT security.read_battery_facility('{catalog}','{battery_inst}');",
    ):
        try:
            query(
                f"BEGIN;SET LOCAL SESSION AUTHORIZATION openetrm_risk_worker;{worker_fn}COMMIT;"
            )
        except RuntimeError as error:
            assert "operating_booking_denied" in str(error), str(error)
        else:
            raise AssertionError(
                f"Risk worker read must fail without active risk.worker_read() admission: {worker_fn}"
            )

    print(
        "PASS 0542 battery: D375 cutoffs, paged history, facility RPC, immutability triggers, and worker ACL fence verified",
        flush=True,
    )


if __name__ == "__main__":
    main(run_checks)
