"""Populated 0444-to-0445 cash-out upgrade in an owned disposable database (D497)."""

import argparse
import json
import os
import subprocess
import tempfile
from pathlib import Path
from uuid import uuid4

from assistant_context import migration_body
from check_booked_side_programs import capture_context, runtime_query
from check_reference_editing import main
from preview_fixture import (
    CURRENCY,
    catalogue_fixture,
    trade_booking,
    trading_fixture,
)
from preview_fixture import fixture as baseline
from synthetic_side_calendars import side_calendar_policy

ROOT = Path(__file__).resolve().parents[1]


def fixture(root):
    from gas_pricing_fixture import add_fixture
    reference, market, access, manifest = add_fixture(*baseline(root, fixing_frames=True), imbalance_days=True)
    return reference, market, access + '\n' + trading_fixture(manifest['catalogId']), manifest


def checks(query, manifest, dotnet):
    catalog = manifest['catalogId']
    query(f"SELECT security.initialize_operating_policies('{manifest['tenantId']}','{manifest['workspaceId']}');")
    query(catalogue_fixture(manifest, 'https://preview.invalid'))
    # The native harness owns this cluster; derive its actual socket directory, never attach another server.
    socket = query("SELECT current_setting('unix_socket_directories');")
    port = query("SELECT current_setting('port');")
    book_id = query(
        f"SELECT id FROM trading.books WHERE catalog_id='{catalog}' ORDER BY name LIMIT 1;"
    )
    calendar = {
        "revision": {
            "catalogId": manifest["referenceCatalogId"],
            "revisionId": manifest["referenceRevisionId"],
        },
        "code": "test_utc_every_day",
    }
    body = {
        "snapshotId": "00000000-0000-0000-0000-000000000000",
        "convention": "physical_gas_fixed_quantity_v4",
        "knowledgeMode": "current",
        **trade_booking(),
        "operationId": str(uuid4()),
        "bookId": book_id,
        "definitionRevisionId": manifest["revisionId"],
        "gasSetupId": None,
        "discounting": False,
        "profile": "indexed_gas_composition_v1",
        "physicalSides": [
            {
                "code": "gas",
                "pipeline": "test_pipeline_a",
                "zone": "synthetic_gas_zone_a",
                "deliveryPoint": "synthetic_quantity_point",
                "product": "test_gas",
                "direction": "receive",
                "deliveryFrom": "2021-01-01",
                "deliveryTo": "2021-01-05",
                "quantityBasis": "per_operating_day",
                "quantity": "10000",
                "link": None,
                "calendarPolicy": side_calendar_policy(
                    calendar, delivery=True, observation=False, payment=False
                ),
            }
        ],
        "cashSides": [],
        "imbalanceCashouts": [
            {
                "code": "balance",
                "profile": "daily_index_cashout_v1",
                "side": "gas",
                "index": "synthetic_entry_daily",
                "spreadOwedToUs": "0",
                "spreadOwedByUs": "0",
                "paymentDay": 15,
                "statementPolicy": "final_statement_balance_v1",
                "statementBasis": "daily_imbalance_v1",
                "accountNetting": "net_accounts_v1",
                "calendarPolicy": side_calendar_policy(
                    calendar, delivery=True, observation=True, payment=True
                ),
            }
        ],
    }
    preview_root = Path(socket)
    with tempfile.TemporaryDirectory(
        prefix="oetrm-cashout-upgrade-", dir="/tmp"
    ) as directory:
        owned = Path(directory)
        (preview_root / ".openetrm-preview").write_text(str(uuid4()))
        (preview_root / "manifest.json").write_text(json.dumps(manifest))
        target = owned / "cashout-book.json"
        target.write_text(json.dumps(body))
        env = {
            k: v
            for k, v in os.environ.items()
            if not k.startswith(("PG", "OPENETRM_PREVIEW_", "ASPNETCORE_"))
        }
        env.update(
            OPENETRM_PREVIEW_RUNTIME=f"Host={socket};Port={port};Database=postgres;Username=preview_runtime;SSL Mode=Disable;Timeout=5;Command Timeout=30;Maximum Pool Size=8",
            OPENETRM_PREVIEW_AUTHENTICATOR=f"Host={socket};Port={port};Database=postgres;Username=preview_authenticator;SSL Mode=Disable;Timeout=5;Command Timeout=5;Maximum Pool Size=8",
        )
        check_dll = (
            ROOT / "tests/OpenEtrm.Api.Checks/bin/Debug/net10.0/OpenEtrm.Api.Checks.dll"
        )
        # Book an unstarted term against the predecessor 0444 schema directly via the
        # managed booking fixture without requiring post-0444 HTTP close-header discovery.
        booked_run = subprocess.run(
            [
                str(dotnet),
                str(check_dll),
                "--gas-manifest-native-book",
                str(preview_root),
                str(target),
                "2020-12-18T16:00:00Z",
            ],
            cwd=ROOT,
            env=env,
            text=True,
            capture_output=True,
            timeout=75,
            check=False,
        )
        if booked_run.returncode:
            raise RuntimeError(booked_run.stderr or booked_run.stdout)
        booked = json.loads(booked_run.stdout.strip().splitlines()[-1])
    trade, binding = booked["tradeId"], booked["instrumentId"]
    # Advance the ordinary knowledge-receipt frontier after the committed booking, as an operating read does.
    # Capturing its explicit business date does not bind the subsequent write to a historical read-only view.
    capture_context(query, manifest, '2021-01-05')
    legacy = dict(operationId=str(uuid4()), tradeId=trade, expectedRevision=1, sourceSlot=0, month='2021-01-01',
        paidAt='2021-01-05T01:00:00Z', currency=CURRENCY, amount='200',
        toUs=[dict(occurrence=0, amount='300')], byUs=[dict(occurrence=1, amount='-100')])
    assert 'bindingId' not in legacy

    def settle(value):
        wire = json.dumps(value).replace("'", "''")
        return json.loads(runtime_query(query, manifest,
            f"SELECT security.record_gas_cash_settlement('{catalog}','{wire}'::jsonb,'2021-01-05T08:00:00Z');"))

    accepted = settle(legacy)
    assert settle(legacy) == accepted
    print('PASS predecessor 0444 accepts and reconciles the original single-binding cash-out settlement request', flush=True)
    assert query(f"SELECT count(*) FROM trading.gas_revision_bindings WHERE(catalog_id,trade_id,revision,instrument_id)=('{catalog}','{trade}',1,'{binding}');") == '1'
    assert query(f"SELECT amount::text FROM trading.gas_cash_settlements WHERE id='{accepted['settlementId']}';") == '200'
    assert query(f"SELECT sum(amount)::text FROM trading.gas_cash_payments WHERE id IN('{accepted['toUsPaymentId']}','{accepted['byUsPaymentId']}');") == '200'

    tables = json.loads(query("SELECT jsonb_agg(n.nspname||'.'||c.relname ORDER BY n.nspname,c.relname) FROM pg_class c JOIN pg_namespace n ON n.oid=c.relnamespace "
        "WHERE n.nspname IN('trading','settlement_data') AND c.relkind='r' AND EXISTS(SELECT 1 FROM pg_attribute a WHERE a.attrelid=c.oid AND a.attname='catalog_id' AND NOT a.attisdropped);"))

    def facts():
        return query('SELECT jsonb_object_agg(name,digest) FROM(' + ' UNION ALL '.join(
            f"SELECT '{table}'::text name,md5(coalesce(jsonb_agg(to_jsonb(t) ORDER BY to_jsonb(t)::text),'[]')::text) digest FROM {table} t WHERE catalog_id='{catalog}'"
            for table in tables) + ')s;')

    migration = ROOT / 'db/migrations/0445_gas_cashout_bindings.sql'
    signatures = ['security.gas_running_amendment_refusal(uuid,uuid,integer,uuid,timestamp with time zone,date)',
        'security.require_gas_cashout_binding(uuid,uuid,uuid)', 'security.read_gas_valuation_balances(uuid,uuid,uuid)',
        'trading.require_gas_running_terms(uuid,uuid,integer,uuid,date)', 'security.record_gas_cash_settlement(uuid,jsonb,timestamp with time zone)']

    def metadata():
        return query("SELECT jsonb_agg(to_jsonb(p)-'prosrc' ORDER BY p.oid) FROM pg_proc p WHERE p.oid=ANY(ARRAY[" +
            ','.join(f"'{signature}'::regprocedure::oid" for signature in signatures) + ']);')

    def sequences():
        return query("SELECT coalesce(jsonb_agg(to_jsonb(s) ORDER BY schemaname,sequencename),'[]') FROM pg_sequences s WHERE schemaname IN('trading','settlement_data');")

    def table_authority():
        return query("SELECT jsonb_agg(jsonb_build_array(oid,relowner,relacl,relrowsecurity,relforcerowsecurity) ORDER BY oid) FROM pg_class WHERE oid=ANY(ARRAY[" +
            ','.join(f"'{table}'::regclass::oid" for table in tables) + ']);')

    before, before_metadata, before_sequences, before_authority = facts(), metadata(), sequences(), table_authority()
    for signature in signatures:
        change = f"DO $$DECLARE d text=pg_get_functiondef('{signature}'::regprocedure);BEGIN EXECUTE replace(d,'AS $function$','AS $function$ /* synthetic source drift */ ');END$$;"
        try:
            query('BEGIN;' + change + migration_body(migration.read_text()) + 'ROLLBACK;')
        except RuntimeError as error:
            assert 'gas_cashout_binding_upgrade: unexpected ' + signature in str(error), error
        else:
            raise AssertionError('Cash-out upgrade accepted predecessor source drift: ' + signature)
    constraint = query("SELECT conname FROM pg_constraint WHERE conrelid='trading.gas_cash_settlements'::regclass AND contype='f' AND confrelid='trading.gas_trade_revisions'::regclass;")
    assert constraint and '"' not in constraint
    try:
        query(f'BEGIN;ALTER TABLE trading.gas_cash_settlements DROP CONSTRAINT "{constraint}";' + migration_body(migration.read_text()) + 'ROLLBACK;')
    except RuntimeError as error:
        assert 'gas_cashout_binding_upgrade: unexpected settlement keys' in str(error), error
    else:
        raise AssertionError('Cash-out upgrade accepted a missing predecessor settlement foreign key')
    query('BEGIN;SET LOCAL search_path=security,trading,public;' + migration_body(migration.read_text()) + 'ROLLBACK;')
    assert facts() == before
    query(migration.read_text())
    assert facts() == before, 'Upgrade changed preexisting facts, ownership or command outcomes'
    assert metadata() == before_metadata, 'Upgrade changed function OIDs, ownership, privileges or execution metadata'
    assert table_authority() == before_authority, 'Upgrade changed table ownership, privileges or row security'
    assert sequences() == before_sequences, 'Upgrade changed persistent sequence state'
    assert query("SELECT convalidated AND confrelid='trading.gas_revision_bindings'::regclass FROM pg_constraint WHERE conrelid='trading.gas_cash_settlements'::regclass AND conname='gas_cash_settlements_binding';") == 't'
    assert settle(legacy) == accepted, 'A pre-upgrade single-binding retry did not return its first outcome'
    assert facts() == before, 'Legacy retry created or revised financial facts'
    assert sequences() == before_sequences
    print('PASS populated 0444 to 0445 preserves cash-out Side schedules, accepted directional payments, settlement and request receipt; new binding FK validates old data; exact legacy retry, helper metadata, privileges, sequence state and source drift guards hold', flush=True)


if __name__ == '__main__':
    parser = argparse.ArgumentParser(add_help=False)
    parser.add_argument('--dotnet', type=Path, default=os.environ.get('DOTNET', 'dotnet'))
    args, remaining = parser.parse_known_args()
    main(checks=lambda query, manifest: checks(query, manifest, args.dotnet), fixture_factory=fixture,
        through_migration='0444', arguments=remaining)
