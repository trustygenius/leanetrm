"""Independent PostgreSQL 19 native checks for extrinsic gas storage valuation policies (0540 / D576)."""

from __future__ import annotations

import json
import sys
from collections.abc import Callable
from copy import deepcopy
from pathlib import Path
from uuid import uuid4

ROOT = Path(__file__).resolve().parents[1]
if str(ROOT / "tools") not in sys.path:
    sys.path.insert(0, str(ROOT / "tools"))

from check_reference_editing import main
from check_workspace_as_of import read_trading_workspace
from preview_fixture import identity, trade_booking, trading_fixture
from storage_facility_fixture import commercial_storage_profile

BOOKED_AT = "2020-12-15T16:00:00Z"
T1 = "2020-12-15T17:00:00Z"
T2 = "2020-12-15T18:00:00Z"
T3 = "2020-12-15T19:00:00Z"
T4 = "2020-12-15T20:00:00Z"
T5 = "2020-12-15T21:00:00Z"
GAS = identity("5", 8)


def _gas_day(day: int) -> dict[str, str]:
    return {
        "gasDay": f"2021-02-0{day}",
        "startsAt": f"2021-02-0{day}T00:00:00.000000Z",
        "endsAt": f"2021-02-0{day + 1}T00:00:00.000000Z",
        "paymentAt": "2021-03-20T00:00:00.000000Z",
        "injectionContractId": GAS,
        "withdrawalContractId": GAS,
    }


def _literal(value: object) -> str:
    return json.dumps(value).replace("'", "''")


def run_checks(query: Callable[..., str], manifest: dict[str, object]) -> None:
    """Exercise migration 0540 tables, RLS, immutability, D238 idempotency, D375 visibility and worker reads."""
    catalog = str(manifest["catalogId"])
    tenant = str(manifest["tenantId"])
    workspace = str(manifest["workspaceId"])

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

    def record_policy(body: dict[str, object], effective: str = T1) -> str:
        return (
            f"SELECT security.record_gas_storage_valuation_policy("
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
            f"SELECT security.read_gas_storage_valuation_policies('{catalog}',{arr})::text;"
        )
        return json.loads(raw.splitlines()[-1])

    query(trading_fixture(catalog))

    # 1. Closed tables, owner, RLS, immutability, and ACL verification.
    for table in (
        "gas_storage_valuation_policies",
        "gas_storage_valuation_policy_requests",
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
        "WHERE n.nspname='security' AND p.proname LIKE '%gas_storage_valuation_polic%' "
        "ORDER BY p.proname;"
    )
    rows = [line.split("|") for line in acls.splitlines() if line.strip()]
    assert len(rows) == 5, rows
    by_name = {r[0]: r for r in rows}
    for name, row in by_name.items():
        assert (
            row[1] == "openetrm_security_owner"
            and row[2] == "t"
            and "search_path=pg_catalog" in row[3]
        ), (name, row)
        if name == "read_gas_storage_valuation_policies":
            assert "openetrm_risk_worker=X/openetrm_security_owner" in row[4], row
            assert "openetrm_runtime=X/openetrm_security_owner" in row[4], row
        else:
            assert "openetrm_runtime=X/openetrm_security_owner" in row[4], row
            assert "openetrm_risk_worker" not in row[4], row
    print(
        "PASS 0540 storage: closed tables, RLS, security_owner, and exact runtime/worker ACLs verified",
        flush=True,
    )

    # 2. Book one synthetic commercial gas storage contract (no backfilled valuation policy!).
    band = lambda lo, hi, inj, wdr: {
        "lower": lo,
        "upper": hi,
        "maximumDailyInjection": inj,
        "maximumDailyWithdrawal": wdr,
    }
    terms = {
        "facilityProfileId": commercial_storage_profile(query, manifest),
        "definitionRevisionId": manifest["revisionId"],
        "referenceCatalogId": manifest["referenceCatalogId"],
        "referenceRevisionId": manifest["referenceRevisionId"],
        "quantity": "test_gas_quantity",
        "injectionCurve": "local_gas",
        "withdrawalCurve": "local_gas",
        "minimumInventory": "0",
        "maximumInventory": "100000",
        "ratchets": [
            band("0", "30000", "2000", "500"),
            band("30000", "70000", "1500", "1000"),
            band("70000", "100000", "1000", "1500"),
        ],
        "injectionFuel": "0.01",
        "withdrawalFuel": "0",
        "ratchetBasis": "gas_day_opening_inventory_band_v1",
        "flowPolicy": "single_direction_per_gas_day_v1",
        "fuelBasis": "in_kind_fuel_at_storage_point_v1",
        "openingInventory": "29000",
        "terminalMinimum": "0",
        "terminalMaximum": "100000",
        "injectionCharge": "0.02",
        "withdrawalCharge": "0.03",
        "monthlyCapacityCharge": "0.005",
        "termFrom": "2021-02-01",
        "termTo": "2021-02-04",
        "clock": "test_utc",
        "dayStartMinute": 0,
        "paymentRule": {
            "frequency": "monthly",
            "rule": "days_after_period_end",
            "days": 20,
            "dayOfMonth": None,
            "dayBasis": "calendar_days",
            "shortMonth": None,
            "adjustment": "unadjusted",
            "calendar": None,
            "implementation": "monthly_payment_date_rules_v1",
        },
    }
    book_body = {
        "operationId": str(uuid4()),
        "convention": "gas_storage_trade_v1",
        "bookId": "d1000000-0000-0000-0000-000000000001",
        **trade_booking(),
        "reason": "Synthetic extrinsic storage contract",
        "terms": terms,
    }
    prepared = {
        "instrumentId": str(uuid4()),
        "days": [_gas_day(1), _gas_day(2), _gas_day(3)],
    }
    booked = json.loads(
        runtime(
            f"SELECT security.book_gas_storage('{catalog}','{_literal(book_body)}'::jsonb,"
            f"'{_literal(prepared)}'::jsonb,'{BOOKED_AT}');"
        )
    )
    trade_id = booked["tradeId"]
    instrument_id = booked["instrumentId"]

    # Zero backfilled rows on newly booked contract!
    assert query("SELECT count(*) FROM trading.gas_storage_valuation_policies;") == "0"
    assert read_policies([instrument_id], as_of=BOOKED_AT) == []
    print(
        "PASS 0540 storage: existing/booked contracts carry zero fabricated default valuation policies",
        flush=True,
    )

    # 3. Validation refusals & authority checks (nothing written on refusal!).
    dp_cmd = {
        "operationId": str(uuid4()),
        "convention": "gas_storage_valuation_policy_v1",
        "tradeId": trade_id,
        "expectedRevision": 0,
        "reason": "Adopt 1F trinomial DP",
        "model": "gas_storage_1f_trinomial_dp_v1",
        "parameters": {"inventoryStep": "495", "meanReversionRate": "2.5"},
    }
    reject(record_policy(dp_cmd), "42501", actor="viewer")

    for bad_mut, expected_err in [
        (lambda b: b.update(convention="wrong_v1"), "gas_storage_input"),
        (lambda b: b.update(extra="x"), "gas_storage_input"),
        (lambda b: b.update(reason="  "), "gas_storage_input"),
        (lambda b: b.update(model="unknown_model_v1"), "gas_storage_extrinsic_policy"),
        (
            lambda b: b.update(model="gas_storage_plan_v1"),
            "gas_storage_extrinsic_policy",
        ),
        (
            lambda b: b["parameters"].update(meanReversionRate="-0.1"),
            "gas_storage_extrinsic_policy",
        ),
        (
            lambda b: b["parameters"].update(meanReversionRate="51"),
            "gas_storage_extrinsic_policy",
        ),
        (
            lambda b: b["parameters"].update(inventoryStep="0"),
            "gas_storage_extrinsic_policy",
        ),
        (lambda b: b["parameters"].update(extra="1"), "gas_storage_extrinsic_policy"),
        (
            lambda b: b.update(
                model="gas_storage_2f_lsmc_v1",
                parameters={
                    "inventoryStep": "495",
                    "meanReversionRate": "2.0",
                    "shortFactorWeight": "0",
                    "longFactorWeight": "0",
                    "shortLongCorrelation": "0",
                    "pathCount": 256,
                    "seed": 1,
                    "basisOrder": 2,
                },
            ),
            "gas_storage_extrinsic_policy",
        ),
        (
            lambda b: b.update(
                model="gas_storage_2f_lsmc_v1",
                parameters={
                    "inventoryStep": "495",
                    "meanReversionRate": "2.0",
                    "shortFactorWeight": "1",
                    "longFactorWeight": "1",
                    "shortLongCorrelation": "-1",
                    "pathCount": 256,
                    "seed": 1,
                    "basisOrder": 2,
                },
            ),
            "gas_storage_extrinsic_policy",
        ),
        (
            lambda b: b.update(
                model="gas_storage_2f_lsmc_v1",
                parameters={
                    "inventoryStep": "495",
                    "meanReversionRate": "2.0",
                    "shortFactorWeight": "0.7",
                    "longFactorWeight": "0.3",
                    "shortLongCorrelation": "0.4",
                    "pathCount": 255,
                    "seed": 1,
                    "basisOrder": 2,
                },
            ),
            "gas_storage_extrinsic_policy",
        ),
        (
            lambda b: b.update(
                model="gas_storage_2f_lsmc_v1",
                parameters={
                    "inventoryStep": "495",
                    "meanReversionRate": "2.0",
                    "shortFactorWeight": "0.7",
                    "longFactorWeight": "0.3",
                    "shortLongCorrelation": "0.4",
                    "pathCount": 256,
                    "seed": 9007199254740992,
                    "basisOrder": 2,
                },
            ),
            "gas_storage_extrinsic_policy",
        ),
        (
            lambda b: b.update(
                model="gas_storage_rolling_intrinsic_cso_v1",
                parameters={
                    "inventoryStep": "495",
                    "spreadOptionModel": "kirk_lognormal_v1",
                    "correlationPolicy": "explicit_matrix_v1",
                    "correlationDecayRate": None,
                    "pairCorrelations": [
                        {
                            "firstMonth": "2021-03",
                            "secondMonth": "2021-02",
                            "correlation": "0.5",
                        }
                    ],
                    "basketPairingPolicy": "monthly_greedy_capacity_v1",
                },
            ),
            "gas_storage_extrinsic_correlation",
        ),
    ]:
        bad = deepcopy(dp_cmd)
        bad["operationId"] = str(uuid4())
        bad_mut(bad)
        reject(record_policy(bad), expected_err)

    # Malformed UUID in replay function refuses cleanly with gas_storage_input (never raw 22P02).
    reject(
        f"SELECT security.gas_storage_valuation_policy_replay('{catalog}','{{\"operationId\":\"not-a-uuid\"}}'::jsonb);",
        "gas_storage_input",
    )

    # Started term refusal
    reject(
        record_policy(dp_cmd, effective="2021-02-01T00:00:00Z"), "gas_storage_started"
    )
    assert query("SELECT count(*) FROM trading.gas_storage_valuation_policies;") == "0"
    print(
        "PASS 0540 storage: malformed policies, invalid parameters, started term and viewer writes refuse cleanly",
        flush=True,
    )

    # 4. Record rev 1 (1F DP), verify D238 replay, conflict, status, same-head no-op, and capture knowledge context at rev 1!
    r1 = json.loads(runtime(record_policy(dp_cmd, T1)))
    assert (r1["changed"], r1["revision"], r1["model"]) == (
        True,
        1,
        "gas_storage_1f_trinomial_dp_v1",
    ), r1
    assert json.loads(runtime(record_policy(dp_cmd, T1))) == r1
    assert (
        json.loads(
            runtime(
                f"SELECT security.gas_storage_valuation_policy_status('{catalog}','{dp_cmd['operationId']}');"
            )
        )
        == r1
    )
    assert (
        json.loads(
            runtime(
                f"SELECT security.gas_storage_valuation_policy_replay('{catalog}','{_literal(dp_cmd)}'::jsonb);"
            )
        )
        == r1
    )
    conflict = deepcopy(dp_cmd)
    conflict["reason"] = "Different reason same op"
    reject(record_policy(conflict, T1), "gas_storage_request_conflict")

    # D238 same-head idempotency (even with non-normalized trailing decimal zero "495.0" -> "495"!):
    same_head = {
        **dp_cmd,
        "operationId": str(uuid4()),
        "expectedRevision": 1,
        "parameters": {"inventoryStep": "495.0", "meanReversionRate": "2.50"},
    }
    r_same_head = json.loads(runtime(record_policy(same_head, T1)))
    assert (
        r_same_head["changed"],
        r_same_head["revision"],
        r_same_head["policyId"],
    ) == (
        False,
        1,
        r1["policyId"],
    ), r_same_head

    ctx_rev1 = runtime(
        f"SELECT security.resolve_operation_context('{catalog}','2020-12-15',NULL);"
    )

    # 5. Record rev 2 (2F LSMC), rev 3 (CSO exponential decay), rev 4 (CSO explicit matrix), rev 5 (A->B->A reversion back to 1F DP at same T4!), rev 6 (plan reversion).
    lsmc_cmd = {
        "operationId": str(uuid4()),
        "convention": "gas_storage_valuation_policy_v1",
        "tradeId": trade_id,
        "expectedRevision": 1,
        "reason": "Switch to 2F LSMC",
        "model": "gas_storage_2f_lsmc_v1",
        "parameters": {
            "inventoryStep": "495.00",
            "meanReversionRate": "2.00",
            "shortFactorWeight": "0.70",
            "longFactorWeight": "0.30",
            "shortLongCorrelation": "0.40",
            "pathCount": 512,
            "seed": 42,
            "basisOrder": 2,
        },
    }
    # Stale expectedRevision refuses
    reject(
        record_policy(
            {**lsmc_cmd, "operationId": str(uuid4()), "expectedRevision": 0}, T2
        ),
        "gas_storage_policy_stale",
    )
    # Backwards effective time refuses
    reject(
        record_policy({**lsmc_cmd, "operationId": str(uuid4())}, BOOKED_AT),
        "gas_storage_policy_time",
    )

    r2 = json.loads(runtime(record_policy(lsmc_cmd, T2)))
    assert (r2["changed"], r2["revision"], r2["model"]) == (
        True,
        2,
        "gas_storage_2f_lsmc_v1",
    ), r2

    cso_exp_cmd = {
        "operationId": str(uuid4()),
        "convention": "gas_storage_valuation_policy_v1",
        "tradeId": trade_id,
        "expectedRevision": 2,
        "reason": "Switch to CSO exponential decay",
        "model": "gas_storage_rolling_intrinsic_cso_v1",
        "parameters": {
            "inventoryStep": "495",
            "spreadOptionModel": "kirk_lognormal_v1",
            "correlationPolicy": "exponential_decay_v1",
            "correlationDecayRate": "1.50",
            "pairCorrelations": None,
            "basketPairingPolicy": "monthly_greedy_capacity_v1",
        },
    }
    r3 = json.loads(runtime(record_policy(cso_exp_cmd, T3)))
    assert (r3["changed"], r3["revision"], r3["model"]) == (
        True,
        3,
        "gas_storage_rolling_intrinsic_cso_v1",
    ), r3

    cso_mat_cmd = {
        "operationId": str(uuid4()),
        "convention": "gas_storage_valuation_policy_v1",
        "tradeId": trade_id,
        "expectedRevision": 3,
        "reason": "Switch to CSO explicit matrix",
        "model": "gas_storage_rolling_intrinsic_cso_v1",
        "parameters": {
            "inventoryStep": "495",
            "spreadOptionModel": "bachelier_normal_v1",
            "correlationPolicy": "explicit_matrix_v1",
            "correlationDecayRate": None,
            "pairCorrelations": [
                {
                    "firstMonth": "2021-02",
                    "secondMonth": "2021-03",
                    "correlation": "0.650",
                }
            ],
            "basketPairingPolicy": "monthly_greedy_capacity_v1",
        },
    }
    r4 = json.loads(runtime(record_policy(cso_mat_cmd, T4)))
    assert (r4["changed"], r4["revision"]) == (True, 4), r4

    # A -> B -> A policy reversion at the SAME effective time T4 MUST advance to rev 5 (never collide with rev 1),
    # and a stale expectedRevision matching an earlier revision must refuse with gas_storage_policy_stale!
    reject(
        record_policy(
            {**dp_cmd, "operationId": str(uuid4()), "expectedRevision": 1}, T4
        ),
        "gas_storage_policy_stale",
    )
    revert_to_dp = {
        **dp_cmd,
        "operationId": str(uuid4()),
        "expectedRevision": 4,
        "reason": "Revert back to 1F trinomial DP at same snapshot",
        "parameters": {"inventoryStep": "495.0", "meanReversionRate": "2.50"},
    }
    r5 = json.loads(runtime(record_policy(revert_to_dp, T4)))
    assert (r5["changed"], r5["revision"], r5["model"]) == (
        True,
        5,
        "gas_storage_1f_trinomial_dp_v1",
    ) and r5["policyId"] != r1["policyId"], r5

    plan_revert = {
        "operationId": str(uuid4()),
        "convention": "gas_storage_valuation_policy_v1",
        "tradeId": trade_id,
        "expectedRevision": 5,
        "reason": "Explicit revert to deterministic plan valuation",
        "model": "gas_storage_plan_v1",
        "parameters": None,
    }
    r6 = json.loads(runtime(record_policy(plan_revert, T5)))
    assert (r6["changed"], r6["revision"], r6["model"]) == (
        True,
        6,
        "gas_storage_plan_v1",
    ), r6
    print(
        "PASS 0540 storage: all 4 policy modes, D238 same-head idempotency, A->B->A reversion and optimistic locking verified",
        flush=True,
    )

    # 6. D375 commit-certified historical visibility & paged history!
    at_rev1 = read_policies([instrument_id], context_id=ctx_rev1, as_of=T1)
    assert (
        len(at_rev1) == 1
        and at_rev1[0]["revision"] == 1
        and at_rev1[0]["model"] == "gas_storage_1f_trinomial_dp_v1"
    ), at_rev1
    at_latest = read_policies([instrument_id], as_of=T5)
    assert (
        len(at_latest) == 1
        and at_latest[0]["revision"] == 6
        and at_latest[0]["model"] == "gas_storage_plan_v1"
        and at_latest[0]["parameters"] is None
    ), at_latest
    unretained = read_trading_workspace(
        query,
        runtime,
        catalog,
        T5,
        f"SELECT security.read_gas_storage_valuation_policies('{catalog}',ARRAY['{instrument_id}']::uuid[]);",
    )
    assert unretained == at_latest, (unretained, at_latest)

    ctx_latest = runtime(
        f"SELECT security.resolve_operation_context('{catalog}','{T5[:10]}',NULL);"
    )
    page1 = json.loads(
        runtime(
            f"SELECT security.use_market_context('{catalog}','{ctx_latest}');"
            f"SELECT security.use_trading_context('{catalog}','{T5}');"
            f"SELECT security.gas_storage_valuation_policy_history('{catalog}','{trade_id}',0,3)::text;"
        ).splitlines()[-1]
    )
    assert [r["revision"] for r in page1["revisions"]] == [6, 5, 4] and page1[
        "hasMore"
    ] is True, page1
    page2 = json.loads(
        runtime(
            f"SELECT security.use_market_context('{catalog}','{ctx_latest}');"
            f"SELECT security.use_trading_context('{catalog}','{T5}');"
            f"SELECT security.gas_storage_valuation_policy_history('{catalog}','{trade_id}',3,3)::text;"
        ).splitlines()[-1]
    )
    assert [r["revision"] for r in page2["revisions"]] == [3, 2, 1] and page2[
        "hasMore"
    ] is False, page2
    print(
        "PASS 0540 storage: D375 historical knowledge isolation and paged revision history verified",
        flush=True,
    )

    # 7. Immutability trigger rejects direct UPDATE/DELETE even for owner!
    for stmt in (
        "UPDATE trading.gas_storage_valuation_policies SET reason='tampered';",
        "DELETE FROM trading.gas_storage_valuation_policies;",
        "UPDATE trading.gas_storage_valuation_policy_requests SET outcome='{}'::jsonb;",
        "DELETE FROM trading.gas_storage_valuation_policy_requests;",
    ):
        try:
            query(
                f"BEGIN;SET LOCAL SESSION AUTHORIZATION openetrm_security_owner;{stmt}ROLLBACK;"
            )
        except RuntimeError as error:
            assert (
                "immutable" in str(error).lower()
                or "cannot" in str(error).lower()
                or "guard" in str(error).lower()
            ), str(error)
        else:
            raise AssertionError(f"Expected immutability trigger refusal for: {stmt}")
    print(
        "PASS 0540 storage: immutability triggers block UPDATE/DELETE on policy and request tables",
        flush=True,
    )


if __name__ == "__main__":
    main(run_checks)
