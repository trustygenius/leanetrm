#!/usr/bin/env python3
"""Independent native PostgreSQL 19 qualification for D607: shared P46 Phase E
received counterparty/operator documents, typed product matching (physical_gas
and gas_storage), zero-tolerance variance handling, disputes and D375 cutoffs."""
import json
from datetime import date, timedelta
from decimal import Decimal
from uuid import uuid4
from check_reference_editing import main
from preview_fixture import fixture, identity, trading_fixture
from storage_facility_fixture import commercial_storage_profile

BOOKED_AT = '2020-12-15T16:00:00Z'
GAS_FEB = identity('5', 8)
GAS_MAR = identity('5', 13)
ENTITY_1 = 'd4000000-0000-0000-0000-000000000001'
PARTY_1 = 'd5000000-0000-0000-0000-000000000001'
ENTITY_2 = 'd4000000-0000-0000-0000-000000000002'
PARTY_2 = 'd5000000-0000-0000-0000-000000000002'


def gas_day(day, contract_id, payment_at):
    year, month, d = map(int, day.split('-'))
    nxt = (date(year, month, d) + timedelta(days=1)).isoformat()
    return dict(
        gasDay=day,
        startsAt=f'{day}T00:00:00.000000Z',
        endsAt=f'{nxt}T00:00:00.000000Z',
        paymentAt=payment_at,
        injectionContractId=contract_id,
        withdrawalContractId=contract_id,
    )


def run_checks(query, manifest):
    catalog = manifest['catalogId']
    literal = lambda v: json.dumps(v).replace("'", "''")

    def runtime(sql, actor='trader', as_of=None, ctx=None):
        token = query(
            "SET SESSION AUTHORIZATION preview_authenticator;SELECT security.issue_context("
            f"'https://preview.invalid','{actor}','human_interactive','{manifest['tenantId']}','{manifest['workspaceId']}',NULL,'preview_runtime',120);"
        )
        prefix = f"\\set VERBOSITY verbose\nBEGIN;SET LOCAL SESSION AUTHORIZATION preview_runtime;SELECT security.use_context('{token}');"
        if ctx is not None:
            prefix += f"SELECT security.use_market_context('{catalog}','{ctx}');SELECT security.use_trading_context('{catalog}','{as_of}');"
        return query(prefix + sql + 'COMMIT;')

    def reject(sql, code, actor='trader'):
        try:
            runtime(sql, actor)
        except RuntimeError as error:
            assert code in str(error), str(error)
        else:
            raise AssertionError(f'Expected error {code}, but operation succeeded')

    query(trading_fixture(catalog))

    # Create opt-in test principals:
    # - p46_reader: settlement_officer only (may read received docs, MUST NOT record/match/dispute)
    # - p46_matcher: settlement_matcher (may read, record, match, resolve disputes)
    reader_id = 'c0000000-0000-0000-0000-000000000101'
    matcher_id = 'c0000000-0000-0000-0000-000000000102'
    query(
        f"INSERT INTO security.principals VALUES ('{reader_id}','human',true),('{matcher_id}','human',true);"
        f"INSERT INTO security.identity_bindings VALUES "
        f"('https://preview.invalid','p46_reader','{reader_id}','human_interactive'),"
        f"('https://preview.invalid','p46_matcher','{matcher_id}','human_interactive');"
        f"INSERT INTO security.workspace_memberships VALUES "
        f"('{manifest['tenantId']}','{manifest['workspaceId']}','{reader_id}','p46_reader','Settlement Reader',true,1),"
        f"('{manifest['tenantId']}','{manifest['workspaceId']}','{matcher_id}','p46_matcher','Settlement Matcher',true,1);"
        f"INSERT INTO security.role_grants SELECT gen_random_uuid(),'{reader_id}',id,'{manifest['tenantId']}','{manifest['workspaceId']}',"
        "CURRENT_TIMESTAMP-INTERVAL '1 day',CURRENT_TIMESTAMP+INTERVAL '1 day',false FROM security.roles "
        "WHERE code IN ('settlement_officer');"
        f"INSERT INTO security.role_grants SELECT gen_random_uuid(),'{matcher_id}',id,'{manifest['tenantId']}','{manifest['workspaceId']}',"
        "CURRENT_TIMESTAMP-INTERVAL '1 day',CURRENT_TIMESTAMP+INTERVAL '1 day',false FROM security.roles "
        "WHERE code IN ('settlement_matcher');"
        f"INSERT INTO security.role_grants SELECT gen_random_uuid(),p.principal_id,r.id,'{manifest['tenantId']}','{manifest['workspaceId']}',"
        "CURRENT_TIMESTAMP-INTERVAL '1 day',CURRENT_TIMESTAMP+INTERVAL '1 day',false "
        "FROM security.identity_bindings p, security.roles r "
        "WHERE p.subject='trader' AND r.code IN ('gas_storage_settler','gas_operator');"
    )

    def capture_on(day_iso):
        return runtime(
            f"SELECT security.resolve_operation_context('{catalog}','{day_iso[:10]}',NULL);",
            actor='p46_matcher',
        ).strip()

    # 1. pg_upgrade safety: zero reg* OID column types on received_document_match_adapters.
    assert query(
        "SELECT count(*) FROM pg_attribute a JOIN pg_type t ON t.oid=a.atttypid "
        "WHERE a.attrelid='settlement_data.received_document_match_adapters'::regclass AND a.attnum>0 AND t.typname LIKE 'reg%';"
    ) == '0'

    # 2. Book a 2-month commercial gas storage service-fee lease (Feb & Mar 2021) and post both months' settlements.
    facility_profile = commercial_storage_profile(query, manifest)
    band = lambda lo, hi, inj, wdr: dict(lower=lo, upper=hi, maximumDailyInjection=inj, maximumDailyWithdrawal=wdr)
    lease_days = [
        gas_day('2021-02-27', GAS_FEB, '2021-03-20T00:00:00.000000Z'),
        gas_day('2021-02-28', GAS_FEB, '2021-03-20T00:00:00.000000Z'),
        gas_day('2021-03-01', GAS_MAR, '2021-04-20T00:00:00.000000Z'),
        gas_day('2021-03-02', GAS_MAR, '2021-04-20T00:00:00.000000Z'),
    ]
    lease_iid = str(uuid4())
    terms = dict(
        facilityProfileId=facility_profile, definitionRevisionId=manifest['revisionId'],
        referenceCatalogId=manifest['referenceCatalogId'], referenceRevisionId=manifest['referenceRevisionId'],
        quantity='test_gas_quantity', injectionCurve='local_gas', withdrawalCurve='local_gas',
        minimumInventory='0', maximumInventory='100000',
        ratchets=[band('0', '30000', '2000', '500'), band('30000', '70000', '1500', '1000'), band('70000', '100000', '1000', '1500')],
        injectionFuel='0.01', withdrawalFuel='0', ratchetBasis='gas_day_opening_inventory_band_v1',
        flowPolicy='single_direction_per_gas_day_v1', fuelBasis='in_kind_fuel_at_storage_point_v1',
        openingInventory='28000', terminalMinimum='0', terminalMaximum='100000',
        injectionCharge='0.02', withdrawalCharge='0.03', monthlyCapacityCharge='0.005',
        termFrom='2021-02-27', termTo='2021-03-03', clock='test_utc', dayStartMinute=0,
        paymentRule=dict(frequency='monthly', rule='days_after_period_end', days=20, dayOfMonth=None,
                         dayBasis='calendar_days', shortMonth=None, adjustment='unadjusted', calendar=None,
                         implementation='monthly_payment_date_rules_v1'),
    )
    booked = json.loads(runtime(
        f"SELECT security.book_gas_storage('{catalog}','{literal(dict(operationId=str(uuid4()),convention='gas_storage_trade_v1',bookId='d1000000-0000-0000-0000-000000000001',legalEntityId=ENTITY_1,legalEntityRevision=1,counterpartyId=PARTY_1,counterpartyRevision=1,reason='D607 storage lease',terms=terms))}'::jsonb,"
        f"'{literal(dict(instrumentId=lease_iid,days=lease_days))}'::jsonb,'{BOOKED_AT}');"
    ))
    lease_tid = booked['tradeId']
    plan = json.loads(runtime(
        f"SELECT security.record_gas_storage_plan('{catalog}','{literal(dict(operationId=str(uuid4()),convention='gas_storage_plan_v1',tradeId=lease_tid,expectedRevision=0,reason='Plan',source=dict(kind='supplied',inventoryStep=None),days=[dict(gasDay=d['gasDay'],injection='0',withdrawal='0') for d in lease_days]))}'::jsonb,'{BOOKED_AT}');"
    ))
    def rec_activity(payload):
        return json.loads(runtime(f"SELECT security.record_gas_storage_activity('{catalog}','{literal(payload)}'::jsonb);"))

    act = rec_activity(dict(
        kind='actuals', operationId=str(uuid4()), tradeId=lease_tid, expectedRevision=0,
        evidence='Feb-Mar volumetric statement', effectiveAt='2021-04-01T10:00:00Z',
        statement=dict(
            convention='gas_storage_volume_statement_v1', instrumentId=lease_iid, planId=plan['planId'],
            quantity='test_gas_quantity', currency='usd', opening='28000',
            days=[
                dict(gasDay='2021-02-27', injection='1000', withdrawal='0', closing='28990', injectionPrice=None, withdrawalPrice=None),
                dict(gasDay='2021-02-28', injection='0', withdrawal='0', closing='28990', injectionPrice=None, withdrawalPrice=None),
                dict(gasDay='2021-03-01', injection='0', withdrawal='500', closing='28490', injectionPrice=None, withdrawalPrice=None),
                dict(gasDay='2021-03-02', injection='0', withdrawal='0', closing='28490', injectionPrice=None, withdrawalPrice=None),
            ],
        ),
    ))
    # Feb fees: -500 capacity - 20 injection = -520
    settle_feb = rec_activity(dict(
        kind='settlement', operationId=str(uuid4()), tradeId=lease_tid, expectedRevision=0,
        evidence='Post Feb fees', effectiveAt='2021-04-01T11:00:00Z',
        month='2021-02-01', convention='gas_storage_monthly_service_fees_v1', actualsId=act['id'],
        expectedNet='-520', currency='usd',
    ))
    # Mar fees: -500 capacity - 15 withdrawal = -515
    settle_mar = rec_activity(dict(
        kind='settlement', operationId=str(uuid4()), tradeId=lease_tid, expectedRevision=0,
        evidence='Post Mar fees', effectiveAt='2021-04-01T11:30:00Z',
        month='2021-03-01', convention='gas_storage_monthly_service_fees_v1', actualsId=act['id'],
        expectedNet='-515', currency='usd',
    ))

    # Capture historical cutoff BEFORE any received document is recorded.
    ctx_before = capture_on('2021-04-02T12:00:00Z')
    currency = dict(catalogId=manifest['referenceCatalogId'], revisionId=manifest['referenceRevisionId'], code='usd')

    # 3. Opt-in authorization boundary checks.
    reject(f"SELECT security.read_received_documents('{catalog}','{ctx_before}','2021-04-02T12:00:00Z');", '42501', actor='viewer')
    reader_empty = json.loads(runtime(f"SELECT security.read_received_documents('{catalog}','{ctx_before}','2021-04-02T12:00:00Z');", actor='p46_reader'))
    assert reader_empty['documents'] == [] and reader_empty['canRecord'] is False and reader_empty['canResolveDisputes'] is False, reader_empty
    assert reader_empty['products'] == ['physical_gas', 'gas_storage'], reader_empty['products']

    over_inv_body = dict(
        legalEntityId=ENTITY_1, counterpartyId=PARTY_1,
        agreementCode=None,  # Service vendor invoice WITHOUT an agreement!
        serviceMonth='2021-02-01',
        counterpartyReference='OP-INV-2021-02-OVER',
        documentKind='invoice',
        invoiceDate='2021-04-05', dueDate='2021-04-20',
        currency=currency, invoicedAmount='-545.00',
        attachmentDigest='a' * 64,
        evidence='Received operator Feb fee invoice PDF',
    )
    # settlement_officer CANNOT write received documents; viewer CANNOT write either.
    reject(f"SELECT security.record_received_document('{catalog}','{uuid4()}','{literal(over_inv_body)}'::jsonb,'2021-04-05T12:00:00Z','{ctx_before}');", '42501', actor='p46_reader')
    reject(f"SELECT security.record_received_document('{catalog}','{uuid4()}','{literal(over_inv_body)}'::jsonb,'2021-04-05T12:00:00Z','{ctx_before}');", '42501', actor='viewer')

    # 4. Record overbilled operator invoice WITHOUT an agreement + D238 idempotency & duplicate rejection.
    op_rec = str(uuid4())
    ctx_rec = capture_on('2021-04-05T12:00:00Z')
    rec1 = json.loads(runtime(
        f"SELECT security.record_received_document('{catalog}','{op_rec}','{literal(over_inv_body)}'::jsonb,'2021-04-05T12:00:00Z','{ctx_rec}');",
        actor='p46_matcher',
    ))
    assert rec1['changed'] is True and rec1['counterpartyReference'] == 'OP-INV-2021-02-OVER', rec1
    # Exact retry with same operationId returns original outcome.
    rec1_retry = json.loads(runtime(
        f"SELECT security.record_received_document('{catalog}','{op_rec}','{literal(over_inv_body)}'::jsonb,'2021-04-05T12:00:00Z','{ctx_rec}');",
        actor='p46_matcher',
    ))
    assert rec1_retry == rec1, (rec1_retry, rec1)
    # Conflicting body under same operationId refuses.
    bad_retry = dict(over_inv_body, invoicedAmount='-520.00')
    reject(f"SELECT security.record_received_document('{catalog}','{op_rec}','{literal(bad_retry)}'::jsonb,'2021-04-05T12:00:00Z','{ctx_rec}');",
           'received_document_request_conflict', actor='p46_matcher')
    # Same exact business fact with a NEW operationId is a D238 no-op (changed=False).
    rec1_noop = json.loads(runtime(
        f"SELECT security.record_received_document('{catalog}','{uuid4()}','{literal(over_inv_body)}'::jsonb,'2021-04-05T12:00:00Z','{ctx_rec}');",
        actor='p46_matcher',
    ))
    assert rec1_noop['id'] == rec1['id'] and rec1_noop['changed'] is False, rec1_noop
    # Same counterpartyReference with DIFFERENT amount refuses received_document_duplicate.
    reject(f"SELECT security.record_received_document('{catalog}','{uuid4()}','{literal(bad_retry)}'::jsonb,'2021-04-05T12:00:00Z','{ctx_rec}');",
           'received_document_duplicate', actor='p46_matcher')

    # Command status recovery check.
    st = json.loads(runtime(f"SELECT security.received_document_command_status('{catalog}','{op_rec}');", actor='p46_matcher'))
    assert st['found'] is True and st['action'] == 'record' and st['outcome']['id'] == rec1['id'], st

    # 5. Zero-tolerance matching & dispute rejection releasing native settlement.
    ctx_match = capture_on('2021-04-06T12:00:00Z')
    # Non-zero variance (-545 vs -520 => -25) MUST NOT be marked 'matched'!
    reject(f"SELECT security.match_received_document('{catalog}','{uuid4()}','{literal(dict(receivedDocumentId=rec1['id'],product='gas_storage',settlementId=settle_feb['id'],invoicedAmount='-545.00',initialStatus='matched',reason=None,evidence='Attempt silent match'))}'::jsonb,'2021-04-06T12:00:00Z','{ctx_match}');",
           'received_match_variance_review_required', actor='p46_matcher')
    # Disputed without reason refuses.
    reject(f"SELECT security.match_received_document('{catalog}','{uuid4()}','{literal(dict(receivedDocumentId=rec1['id'],product='gas_storage',settlementId=settle_feb['id'],invoicedAmount='-545.00',initialStatus='disputed',reason='   ',evidence='Missing reason'))}'::jsonb,'2021-04-06T12:00:00Z','{ctx_match}');",
           'received_match_reason_required', actor='p46_matcher')
    # Wrong service month (Mar settlement on Feb invoice) refuses.
    reject(f"SELECT security.match_received_document('{catalog}','{uuid4()}','{literal(dict(receivedDocumentId=rec1['id'],product='gas_storage',settlementId=settle_mar['id'],invoicedAmount='-515.00',initialStatus='matched',reason=None,evidence='Wrong month'))}'::jsonb,'2021-04-06T12:00:00Z','{ctx_match}');",
           'received_match_scope_mismatch', actor='p46_matcher')

    # Match Feb settlement with explicit dispute (-25 variance).
    match_over = json.loads(runtime(
        f"SELECT security.match_received_document('{catalog}','{uuid4()}','{literal(dict(receivedDocumentId=rec1['id'],product='gas_storage',settlementId=settle_feb['id'],invoicedAmount='-545.00',initialStatus='disputed',reason='Uncontracted $25 compression fee',evidence='Reviewed operator PDF'))}'::jsonb,'2021-04-06T12:00:00Z','{ctx_match}');",
        actor='p46_matcher',
    ))
    assert match_over['expectedAmount'] == '-520' and match_over['variance'] == '-25' and match_over['initialStatus'] == 'disputed', match_over

    # Native gas_storage_settlements row is 100% untouched (exact Decimal check)!
    assert Decimal(query(f"SELECT net FROM trading.gas_storage_settlements WHERE id='{settle_feb['id']}';")) == Decimal('-520')
    assert Decimal(query(f"SELECT adjustment FROM trading.gas_storage_settlements WHERE id='{settle_feb['id']}';")) == Decimal('-520')

    # H5: Direct table insert of orphan dispute with non-existent match_id fails table-level trigger.
    try:
        query(
            f"INSERT INTO settlement_data.received_document_disputes VALUES ("
            f"'{catalog}','{uuid4()}','{rec1['id']}','gas_storage','{uuid4()}',1,NULL,'disputed','Orphan','Evidence',"
            f"'{matcher_id}',(SELECT max(publication_order) FROM trading.publications WHERE catalog_id='{catalog}'),'2021-04-06T12:00:00Z',decode('00','hex'));"
        )
    except RuntimeError as err:
        assert 'received_dispute_match_unavailable' in str(err), str(err)
    else:
        raise AssertionError('Expected orphan dispute insert to fail guard_received_dispute')

    # M1: Relative date 'today', bad UUID, and >18-scale overflow refuse cleanly.
    reject(f"SELECT security.record_received_document('{catalog}','{uuid4()}','{literal(dict(over_inv_body, invoiceDate='today'))}'::jsonb,'2021-04-08T12:00:00Z','{ctx_match}');",
           'received_document_input', actor='p46_matcher')
    reject(f"SELECT security.record_received_document('{catalog}','{uuid4()}','{literal(dict(over_inv_body, legalEntityId='not-a-uuid'))}'::jsonb,'2021-04-08T12:00:00Z','{ctx_match}');",
           'received_document_input', actor='p46_matcher')
    reject(f"SELECT security.record_received_document('{catalog}','{uuid4()}','{literal(dict(over_inv_body, counterpartyReference='OP-PREC', invoicedAmount='-1.0000000000000000001'))}'::jsonb,'2021-04-08T12:00:00Z','{ctx_match}');",
           'settlement_amount_precision', actor='p46_matcher')

    # M3: Mismatched/nonexistent context on read refuses received_document_context.
    reject(f"SELECT security.read_received_documents('{catalog}','{uuid4()}','2021-04-06T12:00:00Z');",
           'received_document_context', actor='p46_reader')

    # Record a second replacement Feb invoice (-520.00) and prove active claim exclusivity blocks double-matching!
    exact_inv_body = dict(over_inv_body, counterpartyReference='OP-INV-2021-02-EXACT', invoicedAmount='-520.00', invoiceDate='2021-04-08', evidence='Corrected operator invoice PDF')
    ctx_rep = capture_on('2021-04-08T12:00:00Z')
    rec2 = json.loads(runtime(
        f"SELECT security.record_received_document('{catalog}','{uuid4()}','{literal(exact_inv_body)}'::jsonb,'2021-04-08T12:00:00Z','{ctx_rep}');",
        actor='p46_matcher',
    ))
    ctx_rep2 = capture_on('2021-04-08T12:30:00Z')
    reject(f"SELECT security.match_received_document('{catalog}','{uuid4()}','{literal(dict(receivedDocumentId=rec2['id'],product='gas_storage',settlementId=settle_feb['id'],invoicedAmount='-520.00',initialStatus='matched',reason=None,evidence='Duplicate claim attempt'))}'::jsonb,'2021-04-08T12:30:00Z','{ctx_rep2}');",
           'received_match_already_claimed', actor='p46_matcher')

    # Resolve dispute on overbilled invoice -> resolved_rejected (releases the Feb settlement claim!).
    ctx_rej = capture_on('2021-04-09T12:00:00Z')
    disp_rej = json.loads(runtime(
        f"SELECT security.resolve_received_dispute('{catalog}','{uuid4()}','{literal(dict(receivedDocumentId=rec1['id'],product='gas_storage',matchId=match_over['matchId'],status='resolved_rejected',reason='Operator confirmed error and issued replacement invoice',evidence='Operator credit email',expectedRevision=0))}'::jsonb,'2021-04-09T12:00:00Z','{ctx_rej}');",
        actor='p46_matcher',
    ))
    assert disp_rej['revision'] == 1 and disp_rej['status'] == 'resolved_rejected' and disp_rej['changed'] is True, disp_rej

    # H1: Backdated double-claim at Apr 8 (AFTER Apr 6 match, BEFORE Apr 9 rejection) MUST STILL REFUSE!
    ctx_apr8_post = capture_on('2021-04-08T13:00:00Z')
    reject(f"SELECT security.match_received_document('{catalog}','{uuid4()}','{literal(dict(receivedDocumentId=rec2['id'],product='gas_storage',settlementId=settle_feb['id'],invoicedAmount='-520.00',initialStatus='matched',reason=None,evidence='Backdated double-claim attempt'))}'::jsonb,'2021-04-08T13:00:00Z','{ctx_apr8_post}');",
           'received_match_already_claimed', actor='p46_matcher')

    # Terminal status cannot transition again (with fresh context); stale context or stale expectedRevision refuses.
    ctx_post_rej = capture_on('2021-04-09T13:00:00Z')
    reject(f"SELECT security.resolve_received_dispute('{catalog}','{uuid4()}','{literal(dict(receivedDocumentId=rec1['id'],product='gas_storage',matchId=match_over['matchId'],status='disputed',reason='StaleCtx',evidence='Note',expectedRevision=1))}'::jsonb,'2021-04-09T13:00:00Z','{ctx_rej}');",
           'received_dispute_stale', actor='p46_matcher')
    reject(f"SELECT security.resolve_received_dispute('{catalog}','{uuid4()}','{literal(dict(receivedDocumentId=rec1['id'],product='gas_storage',matchId=match_over['matchId'],status='disputed',reason='Reopen',evidence='Note',expectedRevision=1))}'::jsonb,'2021-04-09T13:00:00Z','{ctx_post_rej}');",
           'received_dispute_terminal', actor='p46_matcher')
    reject(f"SELECT security.resolve_received_dispute('{catalog}','{uuid4()}','{literal(dict(receivedDocumentId=rec1['id'],product='gas_storage',matchId=match_over['matchId'],status='disputed',reason='Stale',evidence='Note',expectedRevision=0))}'::jsonb,'2021-04-09T13:00:00Z','{ctx_post_rej}');",
           'received_dispute_stale', actor='p46_matcher')

    # Now replacement invoice rec2 cleanly claims settle_feb with exact zero variance!
    ctx_exact = capture_on('2021-04-09T14:00:00Z')
    match_exact = json.loads(runtime(
        f"SELECT security.match_received_document('{catalog}','{uuid4()}','{literal(dict(receivedDocumentId=rec2['id'],product='gas_storage',settlementId=settle_feb['id'],invoicedAmount='-520.00',initialStatus='matched',reason=None,evidence='Exact match to reissued PDF'))}'::jsonb,'2021-04-09T14:00:00Z','{ctx_exact}');",
        actor='p46_matcher',
    ))
    assert match_exact['variance'] == '0' and match_exact['initialStatus'] == 'matched', match_exact

    # 6. March invoice: disputed -> resolved variance_accepted, plus D375 temporal knowledge cutoff!
    mar_inv_body = dict(
        legalEntityId=ENTITY_1, counterpartyId=PARTY_1,
        agreementCode='entity_1_party_1', serviceMonth='2021-03-01',
        counterpartyReference='OP-INV-2021-03-VAR', documentKind='invoice',
        invoiceDate='2021-04-10', dueDate='2021-04-20',
        currency=currency, invoicedAmount='-525.00',
        attachmentDigest=None, evidence='Mar operator invoice PDF (+$10 metering surcharge)',
    )
    ctx_mar1 = capture_on('2021-04-10T12:00:00Z')
    rec_mar = json.loads(runtime(
        f"SELECT security.record_received_document('{catalog}','{uuid4()}','{literal(mar_inv_body)}'::jsonb,'2021-04-10T12:00:00Z','{ctx_mar1}');",
        actor='p46_matcher',
    ))
    ctx_mar_match = capture_on('2021-04-10T13:00:00Z')
    match_mar = json.loads(runtime(
        f"SELECT security.match_received_document('{catalog}','{uuid4()}','{literal(dict(receivedDocumentId=rec_mar['id'],product='gas_storage',settlementId=settle_mar['id'],invoicedAmount='-525.00',initialStatus='disputed',reason='Unexpected $10 metering surcharge',evidence='Initial dispute'))}'::jsonb,'2021-04-10T13:00:00Z','{ctx_mar_match}');",
        actor='p46_matcher',
    ))
    # Capture D375 cutoff right AFTER dispute is opened, BEFORE acceptance!
    ctx_mid_dispute = capture_on('2021-04-10T14:00:00Z')

    # Accept variance on Apr 12.
    ctx_mar2 = capture_on('2021-04-12T12:00:00Z')
    disp_acc = json.loads(runtime(
        f"SELECT security.resolve_received_dispute('{catalog}','{uuid4()}','{literal(dict(receivedDocumentId=rec_mar['id'],product='gas_storage',matchId=match_mar['matchId'],status='variance_accepted',reason='Tariff metering fee verified against FERC filing',evidence='FERC tariff sheet 12',expectedRevision=0))}'::jsonb,'2021-04-12T12:00:00Z','{ctx_mar2}');",
        actor='p46_matcher',
    ))
    assert disp_acc['status'] == 'variance_accepted' and disp_acc['revision'] == 1, disp_acc

    # Verify D375 historical isolation!
    hist_before = json.loads(runtime(f"SELECT security.read_received_documents('{catalog}','{ctx_before}','2021-04-02T12:00:00Z');", actor='p46_reader'))
    assert hist_before['documents'] == [], hist_before

    hist_mid = json.loads(runtime(f"SELECT security.read_received_documents('{catalog}','{ctx_mid_dispute}','2021-04-10T14:00:00Z',NULL,NULL,'2021-03-01');", actor='p46_reader'))
    assert len(hist_mid['documents']) == 1, hist_mid
    assert hist_mid['documents'][0]['state'] == 'disputed' and hist_mid['documents'][0]['matches'][0]['currentStatus'] == 'disputed', hist_mid['documents'][0]
    assert hist_mid['documents'][0]['matches'][0]['disputes'] == [], hist_mid['documents'][0]['matches'][0]

    # Current view on Apr 12 sees all 3 documents with exact reconciled states & totals!
    # C2: verify explicit working_context flag works under bound read context as well.
    ctx_final = capture_on('2021-04-12T15:00:00Z')
    cur_matcher_working = json.loads(runtime(
        f"SELECT security.read_received_documents('{catalog}','{ctx_final}','2021-04-12T15:00:00Z',NULL,NULL,NULL,true);",
        actor='p46_matcher', as_of='2021-04-12T15:00:00Z', ctx=ctx_final))
    assert cur_matcher_working['canRecord'] is True and cur_matcher_working['canResolveDisputes'] is True, cur_matcher_working
    cur_matcher_hist = json.loads(runtime(
        f"SELECT security.read_received_documents('{catalog}','{ctx_final}','2021-04-12T15:00:00Z',NULL,NULL,NULL,false);",
        actor='p46_matcher', as_of='2021-04-12T15:00:00Z', ctx=ctx_final))
    assert cur_matcher_hist['canRecord'] is False and cur_matcher_hist['canResolveDisputes'] is False, cur_matcher_hist

    # H2: Historical command_status before op_rec returns found=false (anti-oracle).
    st_hist = json.loads(runtime(
        f"SELECT security.received_document_command_status('{catalog}','{op_rec}');",
        actor='p46_matcher', as_of='2021-04-02T12:00:00Z', ctx=ctx_before))
    assert st_hist == {'found': False}, st_hist

    cur = json.loads(runtime(f"SELECT security.read_received_documents('{catalog}','{ctx_final}','2021-04-12T15:00:00Z');", actor='p46_reader'))
    by_ref = {d['counterpartyReference']: d for d in cur['documents']}
    assert by_ref['OP-INV-2021-02-OVER']['state'] == 'unmatched'
    assert by_ref['OP-INV-2021-02-OVER']['totals'] == {'matchedInvoiced': '0', 'expected': '0', 'variance': '0', 'unallocated': '-545'}
    assert by_ref['OP-INV-2021-02-EXACT']['state'] == 'matched'
    assert by_ref['OP-INV-2021-02-EXACT']['totals'] == {'matchedInvoiced': '-520', 'expected': '-520', 'variance': '0', 'unallocated': '0'}
    assert by_ref['OP-INV-2021-03-VAR']['state'] == 'variance_accepted'
    assert by_ref['OP-INV-2021-03-VAR']['totals'] == {'matchedInvoiced': '-525', 'expected': '-515', 'variance': '-10', 'unallocated': '0'}

    # 7. Party mismatch refusal (wrong legal entity / counterparty on received invoice).
    other_inv = dict(
        legalEntityId=ENTITY_2, counterpartyId=PARTY_2, agreementCode=None, serviceMonth='2021-02-01',
        counterpartyReference='OTHER-INV-001', documentKind='invoice', invoiceDate='2021-04-12', dueDate='2021-04-20',
        currency=currency, invoicedAmount='-520.00', attachmentDigest=None, evidence='Wrong party test',
    )
    rec_other = json.loads(runtime(
        f"SELECT security.record_received_document('{catalog}','{uuid4()}','{literal(other_inv)}'::jsonb,'2021-04-12T16:00:00Z','{ctx_final}');",
        actor='p46_matcher',
    ))
    ctx_other = capture_on('2021-04-12T16:30:00Z')
    reject(f"SELECT security.match_received_document('{catalog}','{uuid4()}','{literal(dict(receivedDocumentId=rec_other['id'],product='gas_storage',settlementId=settle_feb['id'],invoicedAmount='-520.00',initialStatus='matched',reason=None,evidence='Cross party attempt'))}'::jsonb,'2021-04-12T16:30:00Z','{ctx_other}');",
           'received_match_party_mismatch', actor='p46_matcher')

    print('PASS D607 PG19 received invoice matching, disputes, rejection release, opt-in authority & D375 isolation', flush=True)


if __name__ == '__main__':
    main(checks=run_checks, fixture_factory=lambda root: fixture(root))
