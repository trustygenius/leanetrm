"""Qualify F5 workspace SQL contract, authorization, temporal cutoffs and F4-to-F5 upgrade."""

from __future__ import annotations

import json
from collections.abc import Callable
from pathlib import Path
from typing import Any

Query = Callable[[str], str]


def _verify_function_hardening(query: Query) -> None:
    """Confirm 0536 security.read_crude_cost_workspace ownership, search_path and grants."""
    meta = json.loads(
        query("""
        SELECT jsonb_build_object(
         'secdef', p.prosecdef,
         'owner', pg_get_userbyid(p.proowner),
         'config', coalesce(to_jsonb(p.proconfig), '[]'::jsonb),
         'publicExec', has_function_privilege('public', p.oid, 'EXECUTE'),
         'runtimeExec', has_function_privilege('openetrm_runtime', p.oid, 'EXECUTE')
        )::text
        FROM pg_proc p
        WHERE p.oid = 'security.read_crude_cost_workspace(uuid,uuid)'::regprocedure;
        """)
    )
    assert meta["secdef"] is True, meta
    assert meta["owner"] == "openetrm_security_owner", meta
    assert "search_path=pg_catalog" in meta["config"], meta
    assert meta["publicExec"] is False, meta
    assert meta["runtimeExec"] is True, meta


def _call_as(
    query: Query,
    manifest: dict[str, object],
    subject: str,
    sql: str,
) -> str:
    """Issue a disposable runtime context for subject and execute sql inside one transaction."""
    tenant, workspace = str(manifest["tenantId"]), str(manifest["workspaceId"])
    token = query(
        "SET SESSION AUTHORIZATION preview_authenticator;"
        f"SELECT security.issue_context('https://preview.invalid','{subject}','human_interactive',"
        f"'{tenant}','{workspace}',NULL,'preview_runtime',60);"
    )
    return query(
        "SET SESSION AUTHORIZATION preview_runtime;BEGIN;"
        f"SELECT security.use_context('{token}');{sql};COMMIT;"
    )


def _read_workspace(
    query: Query,
    manifest: dict[str, object],
    subject: str,
    parcel: str | None,
    *,
    day: str = "2021-01-15",
    at: str = "2021-01-15T23:59:59Z",
    known_at: str | None = None,
) -> dict[str, Any]:
    """Read security.read_crude_cost_workspace at an explicit operating day and knowledge cutoff."""
    catalog = str(manifest["catalogId"])
    known_arg = "NULL" if known_at is None else f"'{known_at}'"
    parcel_arg = "NULL" if parcel is None else f"'{parcel}'"
    ctx = _call_as(
        query,
        manifest,
        subject,
        f"SELECT security.resolve_operation_context('{catalog}','{day}',{known_arg})",
    )
    return json.loads(
        _call_as(
            query,
            manifest,
            subject,
            f"SELECT security.use_market_context('{catalog}','{ctx}');"
            f"SELECT security.use_trading_context('{catalog}','{at}');"
            f"SELECT security.read_crude_cost_workspace('{catalog}',{parcel_arg})::text",
        )
    )


def _verify_assistant_page_hardening(query: Query) -> None:
    """Confirm 0537 patched assistant helpers retain owner, ACLs and crude_parcels rules."""
    rows = json.loads(
        query("""
        SELECT jsonb_agg(jsonb_build_object(
         'signature', p.oid::regprocedure::text,
         'owner', pg_get_userbyid(p.proowner),
         'acl', (SELECT array_agg(x::text ORDER BY x::text COLLATE "C")
                 FROM unnest(coalesce(p.proacl, acldefault('f', p.proowner))) x),
         'hasCrudeParcels', position('crude_parcels' IN pg_get_functiondef(p.oid)) > 0,
         'hasResolveClause', position('p ? ''businessDate'' OR p->>''kind'' IN(''facility_quantities'',''crude_parcels'')' IN pg_get_functiondef(p.oid)) > 0
        ) ORDER BY p.oid::regprocedure::text)::text
        FROM pg_proc p
        WHERE p.oid IN(
         'assistant.composite_page_report_valid(jsonb)'::regprocedure,
         'assistant.pin_installation_instructions()'::regprocedure,
         'assistant.resolve_turn_context(uuid,bytea,date,jsonb)'::regprocedure,
         'assistant.pin_turn(uuid,bytea,date,jsonb)'::regprocedure
        );
        """)
    )
    assert len(rows) == 4, rows
    expected_acls = {
        "assistant.composite_page_report_valid(jsonb)": [
            "openetrm_security_owner=X/openetrm_security_owner"
        ],
        "assistant.pin_installation_instructions()": [
            "openetrm_security_owner=X/openetrm_security_owner"
        ],
        "assistant.resolve_turn_context(uuid,bytea,date,jsonb)": [
            "openetrm_runtime=X/openetrm_security_owner",
            "openetrm_security_owner=X/openetrm_security_owner",
        ],
        "assistant.pin_turn(uuid,bytea,date,jsonb)": [
            "openetrm_runtime=X/openetrm_security_owner",
            "openetrm_security_owner=X/openetrm_security_owner",
        ],
    }
    for row in rows:
        sig = row["signature"]
        assert row["owner"] == "openetrm_security_owner", row
        assert row["acl"] == expected_acls[sig], row
        assert row["hasCrudeParcels"] is True, row
        if sig in (
            "assistant.pin_installation_instructions()",
            "assistant.resolve_turn_context(uuid,bytea,date,jsonb)",
        ):
            assert row["hasResolveClause"] is True, row


def _verify_crude_parcels_assistant_turns(
    query: Query, manifest: dict[str, object], parcel: str
) -> None:
    """Verify 0537 admits dated crude_parcels reports and refuses undated or close/frame-mixed reports."""
    _verify_assistant_page_hardening(query)
    dated_report = json.dumps(
        {
            "panels": [
                {
                    "panelId": "main",
                    "kind": "crude_parcels",
                    "selection": {"parcelId": parcel},
                    "businessDate": "2021-01-15",
                }
            ],
            "focusedPanelId": "main",
        }
    )
    undated_report = json.dumps(
        {
            "panels": [
                {
                    "panelId": "main",
                    "kind": "crude_parcels",
                    "selection": {"parcelId": parcel},
                }
            ],
            "focusedPanelId": "main",
        }
    )
    bad_date_report = json.dumps(
        {
            "panels": [
                {
                    "panelId": "main",
                    "kind": "crude_parcels",
                    "selection": {},
                    "businessDate": "2021-02-30",
                }
            ],
            "focusedPanelId": "main",
        }
    )
    mixed_date_report = json.dumps(
        {
            "panels": [
                {
                    "panelId": "p1",
                    "kind": "crude_parcels",
                    "selection": {},
                    "businessDate": "2021-01-15",
                },
                {
                    "panelId": "p2",
                    "kind": "physical_operations",
                    "selection": {},
                    "businessDate": "2021-01-16",
                },
            ],
            "focusedPanelId": "p1",
        }
    )
    valid_checks = json.loads(
        query(f"""
        SELECT jsonb_build_object(
         'dated', assistant.composite_page_report_valid('{dated_report}'::jsonb),
         'badDate', assistant.composite_page_report_valid('{bad_date_report}'::jsonb),
         'mixedDate', assistant.composite_page_report_valid('{mixed_date_report}'::jsonb)
        )::text;
        """)
    )
    assert valid_checks == {"dated": True, "badDate": False, "mixedDate": False}, (
        valid_checks
    )

    catalog, tenant, workspace = (
        str(manifest["catalogId"]),
        str(manifest["tenantId"]),
        str(manifest["workspaceId"]),
    )
    token_ctx = query(
        "SET SESSION AUTHORIZATION preview_authenticator;"
        "SELECT security.issue_context('https://preview.invalid','trader','human_interactive',"
        f"'{tenant}','{workspace}',NULL,'preview_runtime',60);"
    )
    owner_id = query(
        "SELECT principal_id::text FROM security.identity_bindings "
        "WHERE issuer='https://preview.invalid' AND subject='trader' LIMIT 1;"
    )
    # Exercise real pin_installation_instructions trigger + pin_turn + resolve_turn_context
    # in one rolled-back transaction so no synthetic assistant rows persist.
    turn_probe = json.loads(
        query(f"""
        BEGIN;
        DO $$
        DECLARE
         w_gen bigint;
         tok bytea := decode('0102030405060708090a0b0c0d0e0f10','hex');
         tok_hex text := encode(sha256(decode('0102030405060708090a0b0c0d0e0f10','hex')),'hex');
         t_dated uuid := '91000000-0000-4000-8000-000000000001';
         t_undated uuid := '91000000-0000-4000-8000-000000000002';
         t_framed uuid := '91000000-0000-4000-8000-000000000003';
         conv_id uuid := '92000000-0000-4000-8000-000000000001';
         ag_id uuid := '93000000-0000-4000-8000-000000000001';
         del_id uuid := '94000000-0000-4000-8000-000000000001';
         refused_frame_trigger boolean := false;
        BEGIN
         PERFORM pg_advisory_lock(730849160);
         UPDATE assistant.worker_generation
         SET generation = generation + 1, worker_pid = pg_backend_pid(), started_at = clock_timestamp()
         WHERE id;
         SELECT generation INTO w_gen FROM assistant.worker_generation WHERE id;
         PERFORM set_config('app.crude_parcels_probe', '{{}}', true);

         -- Disable FK triggers inside this rolled-back probe while keeping pin_turn_instructions active
         -- so we test the real 0537 trigger refusal when frame_id is combined with crude_parcels.
         ALTER TABLE assistant.turns DISABLE TRIGGER ALL;
         ALTER TABLE assistant.turns ENABLE TRIGGER pin_turn_instructions;
         BEGIN
          INSERT INTO assistant.turns(
           id,conversation_id,tenant_id,workspace_id,owner_id,operation_id,agent_id,delegation_id,catalog_id,
           ordinal,agent_version,draft,question,page_report,knowledge_mode,frame_id,included_turns,runtime_set,
           state,answer,incomplete,generation,token_digest,session_digest,profile,session_ends_at,asked_at
          ) VALUES(
           t_framed,conv_id,'{tenant}','{workspace}','{owner_id}','95000000-0000-4000-8000-000000000003',
           ag_id,del_id,'{catalog}',1,1,false,'Synthetic frame check','{undated_report}'::jsonb,'current',
           '96000000-0000-4000-8000-000000000001','{{}}','turns_v24','queued','',false,w_gen,tok_hex,
           repeat('c',64),'Trader',clock_timestamp()+interval '10 minutes',clock_timestamp()
          );
         EXCEPTION WHEN OTHERS THEN
          IF SQLERRM LIKE '%turn_input%' THEN refused_frame_trigger := true; ELSE RAISE; END IF;
         END;

         -- Insert dated, undated and framed turns under replica role, then test pin_turn and resolve_turn_context as preview_runtime.
         SET LOCAL session_replication_role = replica;
         INSERT INTO assistant.turns(
          id,conversation_id,tenant_id,workspace_id,owner_id,operation_id,agent_id,delegation_id,catalog_id,
          ordinal,agent_version,draft,question,page_report,knowledge_mode,frame_id,included_turns,runtime_set,
          state,answer,incomplete,generation,token_digest,session_digest,profile,session_ends_at,asked_at
         ) VALUES
         (
          t_dated,conv_id,'{tenant}','{workspace}','{owner_id}','95000000-0000-4000-8000-000000000001',
          ag_id,del_id,'{catalog}',1,1,false,'Synthetic dated crude parcels turn','{dated_report}'::jsonb,'current',
          NULL,'{{}}','turns_v24','queued','',false,w_gen,tok_hex,repeat('c',64),'Trader',
          clock_timestamp()+interval '10 minutes',clock_timestamp()
         ),
         (
          t_undated,conv_id,'{tenant}','{workspace}','{owner_id}','95000000-0000-4000-8000-000000000002',
          ag_id,del_id,'{catalog}',2,1,false,'Synthetic undated crude parcels turn','{undated_report}'::jsonb,'current',
          NULL,'{{}}','turns_v24','queued','',false,w_gen,tok_hex,repeat('c',64),'Trader',
          clock_timestamp()+interval '10 minutes',clock_timestamp()
         ),
         (
          t_framed,conv_id,'{tenant}','{workspace}','{owner_id}','95000000-0000-4000-8000-000000000004',
          ag_id,del_id,'{catalog}',3,1,false,'Synthetic framed crude parcels turn','{dated_report}'::jsonb,'current',
          '96000000-0000-4000-8000-000000000001','{{}}','turns_v24','queued','',false,w_gen,tok_hex,repeat('c',64),'Trader',
          clock_timestamp()+interval '10 minutes',clock_timestamp()
         );
         INSERT INTO assistant.turn_operating_pins(turn_id,tenant_id,workspace_id,kind,revision_id)
         SELECT t_dated,tenant_id,workspace_id,kind,revision_id
         FROM security.operating_policy_versions
         WHERE (tenant_id,workspace_id)=('{tenant}','{workspace}') AND kind='assistant'
         ORDER BY revision_id DESC LIMIT 1;
         SET LOCAL session_replication_role = origin;
         ALTER TABLE assistant.turns ENABLE TRIGGER USER;
         PERFORM set_config('app.crude_parcels_frame_trigger', refused_frame_trigger::text, true);
        END$$;

        SET LOCAL SESSION AUTHORIZATION preview_runtime;
        DO $$
        DECLARE
         tok bytea := decode('0102030405060708090a0b0c0d0e0f10','hex');
         t_dated uuid := '91000000-0000-4000-8000-000000000001';
         t_undated uuid := '91000000-0000-4000-8000-000000000002';
         t_framed uuid := '91000000-0000-4000-8000-000000000003';
         pinned jsonb;
         refused_undated boolean := false;
         refused_close_pin boolean := false;
         refused_frame_pin boolean := false;
         refused_wrong_date boolean := false;
         dated_admitted boolean := false;
        BEGIN
         PERFORM security.use_context('{token_ctx}');

         -- Undated crude_parcels must be refused by pin_turn.
         BEGIN
          PERFORM assistant.pin_turn(t_undated, tok, '2021-01-15'::date, NULL);
         EXCEPTION WHEN OTHERS THEN
          IF SQLERRM LIKE '%turn_input%' THEN refused_undated := true; ELSE RAISE; END IF;
         END;

         -- Framed dated crude_parcels must be refused by pin_turn.
         BEGIN
          PERFORM assistant.pin_turn(t_framed, tok, '2021-01-15'::date, NULL);
         EXCEPTION WHEN OTHERS THEN
          IF SQLERRM LIKE '%turn_input%' THEN refused_frame_pin := true; ELSE RAISE; END IF;
         END;

         -- Dated crude_parcels with closeId pin must be refused by pin_turn.
         BEGIN
          PERFORM assistant.pin_turn(t_dated, tok, '2021-01-15'::date, '{{"closeId":"97000000-0000-4000-8000-000000000001"}}'::jsonb);
         EXCEPTION WHEN OTHERS THEN
          IF SQLERRM LIKE '%turn_input%' THEN refused_close_pin := true; ELSE RAISE; END IF;
         END;

         -- Dated crude_parcels with mismatched effective_date must be refused by pin_turn.
         BEGIN
          PERFORM assistant.pin_turn(t_dated, tok, '2021-01-16'::date, NULL);
         EXCEPTION WHEN OTHERS THEN
          IF SQLERRM LIKE '%turn_input%' THEN refused_wrong_date := true; ELSE RAISE; END IF;
         END;

         -- Valid dated crude_parcels passes all 0537 checks and pins cleanly.
         pinned := assistant.pin_turn(t_dated, tok, '2021-01-15'::date, NULL);
         dated_admitted := (pinned->'turn'->'context'->>'contextId') IS NOT NULL;

         PERFORM set_config('app.crude_parcels_probe', jsonb_build_object(
          'refusedFrameTrigger', current_setting('app.crude_parcels_frame_trigger')::boolean,
          'refusedFramePin', refused_frame_pin,
          'refusedUndated', refused_undated,
          'refusedClosePin', refused_close_pin,
          'refusedWrongDate', refused_wrong_date,
          'datedAdmitted', dated_admitted
         )::text, true);
        END$$;
        SELECT current_setting('app.crude_parcels_probe');
        ROLLBACK;
        """)
    )
    assert turn_probe == {
        "refusedFrameTrigger": True,
        "refusedFramePin": True,
        "refusedUndated": True,
        "refusedClosePin": True,
        "refusedWrongDate": True,
        "datedAdmitted": True,
    }, turn_probe


def run_checks(
    query: Query, manifest: dict[str, object], report: dict[str, object]
) -> None:
    """Verify F5 workspace read hardening, authorization, human labels, temporal cutoffs and 0537 assistant turns."""
    _verify_function_hardening(query)
    parcel = str(report["parcel"])

    # 1. Native operator without ReadParcelCosts (editor) is refused directly by SQL.
    try:
        _read_workspace(query, manifest, "editor", parcel)
    except RuntimeError as error:
        assert "crude_cost_denied" in str(error), str(error)
    else:
        raise AssertionError("editor without ReadParcelCosts accessed cost workspace")

    # 2. Authorized caller reads catalog-scoped capabilities, coverages, choices and enrolled parcel with human references.
    dir_view = _read_workspace(query, manifest, "trader", None)
    assert dir_view["parcel"] is None
    assert dir_view["capabilities"] == {
        "proposeBook": True,
        "approveBook": True,
        "enroll": True,
        "recordCosts": True,
    }, dir_view["capabilities"]
    assert len(dir_view["coverages"]) >= 1
    assert dir_view["coverages"][0]["legalEntityName"]
    assert dir_view["coverages"][0]["tradingBookName"]
    assert dir_view["coverages"][0]["currencyDisplayCode"] == "USD"
    assert dir_view["coverages"][0]["proposerName"]
    assert len(dir_view["choices"]["legalEntities"]) >= 1
    assert len(dir_view["choices"]["tradingBooks"]) >= 1
    assert len(dir_view["choices"]["currencies"]) >= 1
    assert len(dir_view["choices"]["quantitySpecifications"]) >= 1
    assert len(dir_view["choices"]["suppliers"]) >= 1

    parcel_view = _read_workspace(query, manifest, "trader", parcel)
    pv = parcel_view["parcel"]
    assert pv["enrolled"] is True
    assert pv["receiptQuantity"] == "100000"
    assert pv["dispatchedQuantity"] == "75000"
    assert pv["purchaseTradeReference"].startswith("TR-")
    assert len(pv["dispatches"]) == 2
    assert all(d["saleTradeReference"].startswith("TR-") for d in pv["dispatches"])
    assert "determinations" not in pv, (
        "Unbounded determinations array must stay removed"
    )
    assert isinstance(pv["determinationCount"], int) and pv["determinationCount"] >= 1
    assert pv["statementsTotal"] == len(pv["statements"]) >= 1
    assert pv["statementsHasMore"] is False
    assert pv["freightAdjustmentsTotal"] == len(pv["freightAdjustments"])
    assert pv["freightAdjustmentsHasMore"] is False
    assert len(pv["claimSuppliers"]) >= 1

    # 3. Historical cutoff before freight adoption hides future claimSuppliers and adjustments.
    enrolled_known = query(
        "SELECT to_char(k.known_from AT TIME ZONE 'UTC','YYYY-MM-DD\"T\"HH24:MI:SS.US\"Z\"') "
        "FROM trading.crude_parcel_cost_enrollments e "
        "JOIN trading.knowledge_receipts k ON(k.catalog_id,k.publication_order)=(e.catalog_id,e.publication_order) "
        f"WHERE e.parcel_id='{parcel}';"
    )
    hist_view = _read_workspace(
        query,
        manifest,
        "trader",
        parcel,
        at="2021-01-15T07:05:00Z",
        known_at=enrolled_known,
    )
    hpv = hist_view["parcel"]
    assert hpv["enrolled"] is True
    assert hpv["claimSuppliers"] == [], "Future freight suppliers leaked across cutoff"
    assert hpv["freightAdjustments"] == [], "Future adjustments leaked across cutoff"
    assert hpv["statements"] == [], "Future statements leaked across cutoff"
    assert hpv["dispatches"] == [], "Future dispatches leaked across cutoff"

    # 4. Verify 0537 assistant turns admission & pinning for dated crude_parcels.
    _verify_crude_parcels_assistant_turns(query, manifest, parcel)
    print(
        "PASS F5 SQL workspace and 0537 assistant turns: SECURITY DEFINER hardening, ReadParcelCosts gate, bounded payloads, human references, temporal cutoff isolation and crude_parcels turn pinning",
        flush=True,
    )


def run_upgrade_checks(
    query: Query, manifest: dict[str, object], report: dict[str, object]
) -> None:
    """Apply additive 0536 onto populated F4 state and verify zero row mutation and exact workspace reads."""
    migration = (
        Path(__file__).resolve().parents[1]
        / "db/migrations/0536_crude_parcel_cost_workspace.sql"
    )
    tables = json.loads(
        query("""
        SELECT jsonb_agg(quote_ident(schemaname)||'.'||quote_ident(tablename))::text
        FROM pg_tables
        WHERE (schemaname='trading' AND (tablename LIKE 'crude_%' OR tablename IN('publications','knowledge_receipts')))
           OR schemaname='accounting'
           OR (schemaname='security' AND tablename IN('role_grants','role_permissions','agent_delegations'));
        """)
    )

    def snapshot(table: str) -> str:
        return query(
            f"SELECT coalesce(jsonb_agg(to_jsonb(t) ORDER BY to_jsonb(t)::text),'[]')::text FROM {table} t;"
        )

    before = {table: snapshot(table) for table in tables}

    # Apply purely additive F5 workspace migration 0536 on top of populated F4 data.
    query(migration.read_text())

    for table, expected in before.items():
        assert snapshot(table) == expected, f"0536 mutated rows in {table}"

    _verify_function_hardening(query)
    parcel = str(report["parcel"])
    view = _read_workspace(query, manifest, "trader", parcel)
    pv = view["parcel"]
    assert pv["enrolled"] is True
    assert pv["receiptQuantity"] == "100000"
    assert pv["dispatchedQuantity"] == "75000"
    assert "determinations" not in pv
    assert pv["statementsTotal"] == 2 and pv["statementsHasMore"] is False
    assert len(pv["statements"]) == 2
    assert pv["statements"][0]["total"] == "7120000"
    assert pv["statements"][1]["total"] == "7100000"
    assert (
        pv["freightAdjustmentsTotal"] == 2 and pv["freightAdjustmentsHasMore"] is False
    )
    assert len(pv["freightAdjustments"]) == 2
    assert pv["freightAdjustments"][0]["total"] == "20000"
    assert pv["freightAdjustments"][1]["total"] == "-10000"
    print(
        "PASS populated F4-to-F5 upgrade: additive 0536 preserves all tables untouched and serves exact populated statements and adjustment bridges",
        flush=True,
    )


def run_0535_to_0537_upgrade_checks(query: Query, manifest: dict[str, object]) -> None:
    """Apply additive 0536 and 0537 onto a 0535 release database and verify SHA-256 helper guards and crude_parcels turns."""
    repo = Path(__file__).resolve().parents[1]
    query((repo / "db/migrations/0536_crude_parcel_cost_workspace.sql").read_text())
    query((repo / "db/migrations/0537_crude_parcels_assistant_page.sql").read_text())
    _verify_function_hardening(query)
    _verify_crude_parcels_assistant_turns(
        query, manifest, "90000000-0000-4000-8000-000000000001"
    )
    print(
        "PASS 0535-to-0537 upgrade: 0536 workspace read and 0537 SHA-256-guarded crude_parcels assistant helpers apply cleanly",
        flush=True,
    )
