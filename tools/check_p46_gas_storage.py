#!/usr/bin/env python3
"""Independent native PostgreSQL 19 qualification for D606: gas_storage P46
settlement terms, counterparty statements, numbered documents and conservation."""
import base64
import json
from copy import deepcopy
from uuid import uuid4
from check_reference_editing import main
from preview_fixture import blank_agreement_pdf, fixture, identity, trade_booking, trading_fixture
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
    from datetime import date, timedelta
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
            prefix += f"SELECT security.set_read_context('{catalog}','{ctx}','{as_of}');"
        return query(prefix + sql + 'COMMIT;')

    def reject(sql, code, actor='trader'):
        try:
            runtime(sql, actor)
        except RuntimeError as error:
            assert code in str(error), str(error)
        else:
            raise AssertionError(f'Expected error {code}, but operation succeeded')

    query(trading_fixture(catalog))

    # Create a dedicated settlement_officer + contracts_officer + settlement_administrator + gas_storage_settler
    # test actor (plus verify viewer stays denied).
    officer = 'c0000000-0000-0000-0000-000000000091'
    query(
        f"INSERT INTO security.principals VALUES ('{officer}','human',true);"
        f"INSERT INTO security.identity_bindings VALUES ('https://preview.invalid','p46_officer','{officer}','human_interactive');"
        f"INSERT INTO security.workspace_memberships VALUES ('{manifest['tenantId']}','{manifest['workspaceId']}','{officer}','p46_officer','Synthetic P46 Officer',true,1);"
        f"INSERT INTO security.role_grants SELECT gen_random_uuid(),'{officer}',id,'{manifest['tenantId']}','{manifest['workspaceId']}',"
        "CURRENT_TIMESTAMP-INTERVAL '1 day',CURRENT_TIMESTAMP+INTERVAL '1 day',false FROM security.roles "
        "WHERE code IN ('contracts_officer','settlement_officer','settlement_administrator','gas_storage_settler','gas_operator');"
        f"INSERT INTO security.role_grants SELECT gen_random_uuid(),p.principal_id,r.id,'{manifest['tenantId']}','{manifest['workspaceId']}',"
        "CURRENT_TIMESTAMP-INTERVAL '1 day',CURRENT_TIMESTAMP+INTERVAL '1 day',false "
        "FROM security.identity_bindings p, security.roles r "
        "WHERE p.subject='trader' AND r.code IN ('gas_storage_settler','gas_operator','settlement_officer');"
    )

    def capture_on(day_iso):
        return runtime(
            f"SELECT security.resolve_operation_context('{catalog}','{day_iso[:10]}',NULL);",
            actor='p46_officer',
        ).strip()

    # 0. C1 pg_upgrade safety: zero reg* OID column types on settlement_data.statement_products!
    assert query(
        "SELECT count(*) FROM pg_attribute a JOIN pg_type t ON t.oid=a.atttypid "
        "WHERE a.attrelid='settlement_data.statement_products'::regclass AND a.attnum>0 AND t.typname LIKE 'reg%';"
    ) == '0'

    # 1. Directory & multi-product terms validation
    directory = json.loads(runtime(f"SELECT desk.settlement_terms_directory('{catalog}');", actor='p46_officer'))
    assert directory['products'] == ['physical_gas', 'gas_storage'], directory['products']
    assert directory['productLabels'] == {'physical_gas': 'Physical gas', 'gas_storage': 'Gas storage'}, directory['productLabels']
    ag_e1p1 = next(a for a in directory['agreements'] if a['code'] == 'entity_1_party_1')
    ag_e2p2 = next(a for a in directory['agreements'] if a['code'] == 'entity_2_party_2')
    ag_e2p1 = next(a for a in directory['agreements'] if a['code'] == 'entity_2_party_1')
    assert directory['agreementProducts'][ag_e1p1['id']] == ['physical_gas', 'gas_storage'], directory['agreementProducts']

    # Record a physical_gas-only agreement between entity_1 and party_2 to prove agreement subset enforcement.
    phys_only_rec = dict(
        kind='agreement', code='phys_only_ag', name='Physical gas only', agreementType='framework',
        products=['physical_gas'], legalEntityId=ENTITY_1, legalEntityRevision=1,
        counterpartyId=PARTY_2, counterpartyRevision=1, effectiveAt='2020-01-01T00:00:00Z', validTo=None,
        status='executed', procedure='written', provisions='', filename='blank.pdf',
        pdf=base64.b64encode(blank_agreement_pdf()).decode('ascii'), expectedRevision=0,
    )
    phys_only_ag = json.loads(runtime(f"SELECT desk.record('{catalog}','{uuid4()}','{literal(phys_only_rec)}'::jsonb);", actor='p46_officer'))
    dir2 = json.loads(runtime(f"SELECT desk.settlement_terms_directory('{catalog}');", actor='p46_officer'))
    assert dir2['agreementProducts'][phys_only_ag['id']] == ['physical_gas'], dir2['agreementProducts']

    def save_terms(agreement_id, products, procedure='net_we_issue_v1', effective_month='2021-02-01', expected=0):
        body = dict(
            agreementId=agreement_id, effectiveMonth=effective_month, procedure=procedure,
            scopePolicy='agreement_delivery_month_v1', products=products,
            dueGrouping='due_instant_v1', clock=None, taxTreatment='no_tax_lines_v1', expectedRevision=expected,
        )
        return f"SELECT desk.save_settlement_terms('{catalog}','{uuid4()}','{literal(body)}'::jsonb);"

    reject(save_terms(ag_e1p1['id'], []), 'settlement_terms_product', actor='p46_officer')
    reject(save_terms(ag_e1p1['id'], ['gas_storage', 'gas_storage']), 'settlement_terms_product', actor='p46_officer')
    reject(save_terms(ag_e1p1['id'], ['financial_swap']), 'settlement_terms_product', actor='p46_officer')
    reject(save_terms(phys_only_ag['id'], ['gas_storage']), 'settlement_terms_agreement', actor='p46_officer')
    reject(save_terms(phys_only_ag['id'], ['physical_gas', 'gas_storage']), 'settlement_terms_agreement', actor='p46_officer')

    # M2: Agreement narrowing rev 1 (physical_gas + gas_storage) -> rev 2 (physical_gas only) must NOT deadlock historical storage terms!
    narrow_rev1 = dict(
        kind='agreement', code='hist_narrow_ag', name='Historical narrow test', agreementType='framework',
        products=['physical_gas', 'gas_storage'], legalEntityId=ENTITY_1, legalEntityRevision=1,
        counterpartyId=PARTY_2, counterpartyRevision=1, effectiveAt='2020-01-01T00:00:00Z', validTo=None,
        status='executed', procedure='written', provisions='', filename='blank.pdf',
        pdf=base64.b64encode(blank_agreement_pdf()).decode('ascii'), expectedRevision=0,
    )
    runtime(f"SELECT desk.record('{catalog}','{uuid4()}','{literal(narrow_rev1)}'::jsonb);", actor='p46_officer')
    narrow_rev2 = dict(narrow_rev1, products=['physical_gas'], effectiveAt='2020-06-01T00:00:00Z', expectedRevision=1)
    narrow_ag2 = json.loads(runtime(f"SELECT desk.record('{catalog}','{uuid4()}','{literal(narrow_rev2)}'::jsonb);", actor='p46_officer'))
    dir_narrow = json.loads(runtime(f"SELECT desk.settlement_terms_directory('{catalog}');", actor='p46_officer'))
    assert dir_narrow['agreementProducts'][narrow_ag2['id']] == ['physical_gas', 'gas_storage'], dir_narrow['agreementProducts']
    saved_narrow = json.loads(runtime(save_terms(narrow_ag2['id'], ['physical_gas', 'gas_storage']), actor='p46_officer'))
    assert saved_narrow['revision'] == 1
    print('PASS D606 settlement terms: pg_upgrade text registry, multi-product directory, agreement subset & historical narrowing union', flush=True)

    # Set up clock, document series, and billing details for both entities and counterparties.
    clock_row = json.loads(query(
        "SELECT json_build_object('catalogId',c.catalog_id,'revisionId',c.revision_id,'code',c.clock_code)::text "
        "FROM ref_data.clock_captures c JOIN ref_data.revisions r ON(r.catalog_id,r.id,r.state)=(c.catalog_id,c.revision_id,'sealed') "
        "ORDER BY c.clock_code LIMIT 1;"
    ))
    series_e1 = json.loads(runtime(
        f"SELECT desk.save_document_series('{catalog}','{uuid4()}','{literal(dict(code='syn_stg_e1',legalEntityId=ENTITY_1,prefix='STG-',width=6,firstNumber=1,clock=clock_row))}'::jsonb);",
        actor='p46_officer',
    ))
    series_e2 = json.loads(runtime(
        f"SELECT desk.save_document_series('{catalog}','{uuid4()}','{literal(dict(code='syn_stg_e2',legalEntityId=ENTITY_2,prefix='E2-',width=6,firstNumber=1,clock=clock_row))}'::jsonb);",
        actor='p46_officer',
    ))
    for kind, pid in [('legal_entity', ENTITY_1), ('legal_entity', ENTITY_2), ('counterparty', PARTY_1), ('counterparty', PARTY_2)]:
        runtime(
            f"SELECT desk.save_billing_details('{catalog}','{uuid4()}','{literal(dict(partyKind=kind,partyId=pid,effectiveAt='2020-01-01T00:00:00Z',addressLines=['1 Synthetic Way','Example City'],countryCode='US',invoiceContact='Settlements Desk',taxRegistration=None,expectedRevision=0))}'::jsonb);",
            actor='p46_officer',
        )

    # Book a 2-month commercial gas storage lease (2021-02-27..2021-03-03 -> Feb 2 days + Mar 2 days) on entity_1_party_1.
    facility_profile = commercial_storage_profile(query, manifest)
    band = lambda lo, hi, inj, wdr: dict(lower=lo, upper=hi, maximumDailyInjection=inj, maximumDailyWithdrawal=wdr)

    def book_storage(entity_id, party_id, opening_inv, days_list, term_from, term_to):
        iid = str(uuid4())
        terms = dict(
            facilityProfileId=facility_profile, definitionRevisionId=manifest['revisionId'],
            referenceCatalogId=manifest['referenceCatalogId'], referenceRevisionId=manifest['referenceRevisionId'],
            quantity='test_gas_quantity', injectionCurve='local_gas', withdrawalCurve='local_gas',
            minimumInventory='0', maximumInventory='100000',
            ratchets=[band('0', '30000', '2000', '500'), band('30000', '70000', '1500', '1000'), band('70000', '100000', '1000', '1500')],
            injectionFuel='0.01', withdrawalFuel='0', ratchetBasis='gas_day_opening_inventory_band_v1',
            flowPolicy='single_direction_per_gas_day_v1', fuelBasis='in_kind_fuel_at_storage_point_v1',
            openingInventory=opening_inv, terminalMinimum='0', terminalMaximum='100000',
            injectionCharge='0.02', withdrawalCharge='0.03', monthlyCapacityCharge='0.005',
            termFrom=term_from, termTo=term_to, clock='test_utc', dayStartMinute=0,
            paymentRule=dict(frequency='monthly', rule='days_after_period_end', days=20, dayOfMonth=None,
                             dayBasis='calendar_days', shortMonth=None, adjustment='unadjusted', calendar=None,
                             implementation='monthly_payment_date_rules_v1'),
        )
        body = dict(
            operationId=str(uuid4()), convention='gas_storage_trade_v1',
            bookId='d1000000-0000-0000-0000-000000000001',
            legalEntityId=entity_id, legalEntityRevision=1, counterpartyId=party_id, counterpartyRevision=1,
            reason='Synthetic D606 storage contract', terms=terms,
        )
        prepared = dict(instrumentId=iid, days=days_list)
        booked = json.loads(runtime(f"SELECT security.book_gas_storage('{catalog}','{literal(body)}'::jsonb,'{literal(prepared)}'::jsonb,'{BOOKED_AT}');"))
        plan_flows = [dict(gasDay=d['gasDay'], injection='0', withdrawal='0') for d in days_list]
        plan_body = dict(
            operationId=str(uuid4()), convention='gas_storage_plan_v1', tradeId=booked['tradeId'],
            expectedRevision=0, reason='Synthetic desk plan',
            source=dict(kind='supplied', inventoryStep=None), days=plan_flows,
        )
        plan = json.loads(runtime(f"SELECT security.record_gas_storage_plan('{catalog}','{literal(plan_body)}'::jsonb,'{BOOKED_AT}');"))
        return booked['tradeId'], iid, plan['planId']

    lease_days = [
        gas_day('2021-02-27', GAS_FEB, '2021-03-20T00:00:00.000000Z'),
        gas_day('2021-02-28', GAS_FEB, '2021-03-20T00:00:00.000000Z'),
        gas_day('2021-03-01', GAS_MAR, '2021-04-20T00:00:00.000000Z'),
        gas_day('2021-03-02', GAS_MAR, '2021-04-20T00:00:00.000000Z'),
    ]
    lease_tid, lease_iid, lease_plan = book_storage(ENTITY_1, PARTY_1, '28000', lease_days, '2021-02-27', '2021-03-03')

    # Fail-closed check: terms covering ONLY physical_gas refuse active gas_storage trade!
    runtime(save_terms(ag_e1p1['id'], ['physical_gas'], 'net_we_issue_v1', '2021-02-01', 0), actor='p46_officer')
    currency = dict(catalogId=manifest['referenceCatalogId'], revisionId=manifest['referenceRevisionId'], code='usd')

    def preview_req(entity_id, party_id, ag_code, series_id, month='2021-02-01'):
        return dict(
            context=dict(knowledgeMode='current', contextId=None),
            month=month, legalEntityId=entity_id, counterpartyId=party_id,
            agreementCode=ag_code, currency=currency, seriesId=series_id,
        )

    ctx0 = capture_on('2021-03-01T12:00:00Z')
    # Viewer unauthorized -> 42501
    reject(f"SELECT security.read_settlement_gas_storage_trades('{catalog}','{ctx0}','2021-03-01T12:00:00Z','2021-02-01','{ENTITY_1}','{PARTY_1}');", '42501', actor='viewer')
    # Active gas_storage trade under physical_gas-only terms -> settlement_terms_required!
    reject(f"SELECT security.preview_counterparty_document('{catalog}','{ctx0}','2021-03-01T12:00:00Z','{literal(preview_req(ENTITY_1, PARTY_1, 'entity_1_party_1', series_e1['id']))}'::jsonb);",
           'settlement_terms_required', actor='p46_officer')

    # Update terms rev 2 to elect ['gas_storage'] under net_we_issue_v1.
    runtime(save_terms(ag_e1p1['id'], ['gas_storage'], 'net_we_issue_v1', '2021-02-01', 1), actor='p46_officer')
    ctx1 = capture_on('2021-03-01T12:00:00Z')
    # Before monthly settlement is posted -> incomplete -> settlement_statement_incomplete!
    read_inc = json.loads(runtime(f"SELECT security.read_settlement_gas_storage_trades('{catalog}','{ctx1}','2021-03-01T12:00:00Z','2021-02-01','{ENTITY_1}','{PARTY_1}');", actor='p46_officer'))
    assert len(read_inc['trades']) == 1 and read_inc['trades'][0]['state'] == 'incomplete', read_inc
    reject(f"SELECT security.preview_counterparty_document('{catalog}','{ctx1}','2021-03-01T12:00:00Z','{literal(preview_req(ENTITY_1, PARTY_1, 'entity_1_party_1', series_e1['id']))}'::jsonb);",
           'settlement_statement_incomplete', actor='p46_officer')

    # Record Feb service-fee actuals (1000 inj on Feb 27 -> closing 28990; fee = -20 - 500 = -520) and post Feb settlement rev 1.
    def rec_activity(payload):
        return json.loads(runtime(f"SELECT security.record_gas_storage_activity('{catalog}','{literal(payload)}'::jsonb);"))

    act1 = rec_activity(dict(
        kind='actuals', operationId=str(uuid4()), tradeId=lease_tid, expectedRevision=0,
        evidence='Feb operator statement rev 1', effectiveAt='2021-03-01T10:00:00Z',
        statement=dict(
            convention='gas_storage_volume_statement_v1', instrumentId=lease_iid, planId=lease_plan,
            quantity='test_gas_quantity', currency='usd', opening='28000',
            days=[
                dict(gasDay='2021-02-27', injection='1000', withdrawal='0', closing='28990', injectionPrice=None, withdrawalPrice=None),
                dict(gasDay='2021-02-28', injection='0', withdrawal='0', closing='28990', injectionPrice=None, withdrawalPrice=None),
            ],
        ),
    ))
    settle1 = rec_activity(dict(
        kind='settlement', operationId=str(uuid4()), tradeId=lease_tid, expectedRevision=0,
        evidence='Post Feb service fees rev 1', effectiveAt='2021-03-01T11:00:00Z',
        month='2021-02-01', convention='gas_storage_monthly_service_fees_v1', actualsId=act1['id'],
        expectedNet='-520', currency='usd',
    ))
    assert settle1['net'] == '-520' and settle1['change'] == '-520', settle1

    ctx2 = capture_on('2021-03-01T12:00:00Z')
    read_issued = json.loads(runtime(f"SELECT security.read_settlement_gas_storage_trades('{catalog}','{ctx2}','2021-03-01T12:00:00Z','2021-02-01','{ENTITY_1}','{PARTY_1}');", actor='p46_officer'))
    assert read_issued['trades'][0]['state'] == 'issued' and read_issued['trades'][0]['settlements'][0]['direction'] == -1, read_issued

    # Preview and issue STG-000001 (net_statement, Pay -520, Net -520).
    p_req1 = preview_req(ENTITY_1, PARTY_1, 'entity_1_party_1', series_e1['id'])
    draft1 = json.loads(runtime(f"SELECT security.preview_counterparty_document('{catalog}','{ctx2}','2021-03-01T12:00:00Z','{literal(p_req1)}'::jsonb);", actor='p46_officer'))
    assert draft1['nextNumber'] == 'STG-000001' and draft1['model']['label'] == 'net_statement', draft1
    assert draft1['model']['totals'] == {'receive': '0', 'pay': '-520', 'net': '-520'}, draft1['model']['totals']
    assert draft1['model']['lines'][0]['product'] == 'gas_storage' and draft1['model']['lines'][0]['sourceLabel'] == 'Storage settlement', draft1['model']['lines']

    op1 = str(uuid4())
    issue_body1 = dict(
        preview=p_req1, operationId=op1, previewHash='a' * 64, contentDigest=draft1['digest'],
        expectedPreviousId=None, evidence='Reviewed Feb storage service-fee statement',
    )
    issued1 = json.loads(runtime(f"SELECT security.issue_counterparty_document('{catalog}','{literal(issue_body1)}'::jsonb,'2021-03-01T12:00:00Z','{ctx2}');", actor='p46_officer'))
    assert issued1['number'] == 'STG-000001' and issued1['ordinal'] == 1, issued1
    # Replay idempotency returns exact first outcome; altered evidence conflicts.
    assert json.loads(runtime(f"SELECT security.issue_counterparty_document('{catalog}','{literal(issue_body1)}'::jsonb,'2021-03-01T12:00:00Z','{ctx2}');", actor='p46_officer')) == issued1
    reject(f"SELECT security.issue_counterparty_document('{catalog}','{literal(dict(issue_body1, evidence='Changed'))}'::jsonb,'2021-03-01T12:00:00Z','{ctx2}');",
           'settlement_document_conflict', actor='p46_officer')
    # Typed child tables populated; gas_bills table untouched!
    assert query("SELECT (SELECT count(*) FROM settlement_data.counterparty_document_gas_storage_settlements)||','||(SELECT count(*) FROM settlement_data.counterparty_document_gas_bills);") == '1,0'
    ctx_after_doc1 = capture_on('2021-03-01T12:00:00Z')
    print('PASS D606 service-fee lease: incomplete block, net_statement issuance STG-000001, replay idempotency and typed child tables', flush=True)

    # 2. Normal cumulative March progression MUST NOT false-flag Feb as adjustment_ready!
    act2 = rec_activity(dict(
        kind='actuals', operationId=str(uuid4()), tradeId=lease_tid, expectedRevision=1,
        evidence='March actuals added (Feb unchanged)', effectiveAt='2021-03-03T10:00:00Z',
        statement=dict(
            convention='gas_storage_volume_statement_v1', instrumentId=lease_iid, planId=lease_plan,
            quantity='test_gas_quantity', currency='usd', opening='28000',
            days=[
                dict(gasDay='2021-02-27', injection='1000', withdrawal='0', closing='28990', injectionPrice=None, withdrawalPrice=None),
                dict(gasDay='2021-02-28', injection='0', withdrawal='0', closing='28990', injectionPrice=None, withdrawalPrice=None),
                dict(gasDay='2021-03-01', injection='0', withdrawal='0', closing='28990', injectionPrice=None, withdrawalPrice=None),
                dict(gasDay='2021-03-02', injection='0', withdrawal='0', closing='28990', injectionPrice=None, withdrawalPrice=None),
            ],
        ),
    ))
    assert act2['revision'] == 2
    ctx3 = capture_on('2021-03-03T12:00:00Z')
    read_after_mar = json.loads(runtime(f"SELECT security.read_settlement_gas_storage_trades('{catalog}','{ctx3}','2021-03-03T12:00:00Z','2021-02-01','{ENTITY_1}','{PARTY_1}');", actor='p46_officer'))
    assert read_after_mar['trades'][0]['state'] == 'issued', read_after_mar

    # Revising Feb 27 actuals from 1000 -> 500 DOES flag Feb as adjustment_ready!
    act3 = rec_activity(dict(
        kind='actuals', operationId=str(uuid4()), tradeId=lease_tid, expectedRevision=2,
        evidence='Feb 27 revised downward to 500', effectiveAt='2021-03-04T10:00:00Z',
        statement=dict(
            convention='gas_storage_volume_statement_v1', instrumentId=lease_iid, planId=lease_plan,
            quantity='test_gas_quantity', currency='usd', opening='28000',
            days=[
                dict(gasDay='2021-02-27', injection='500', withdrawal='0', closing='28495', injectionPrice=None, withdrawalPrice=None),
                dict(gasDay='2021-02-28', injection='0', withdrawal='0', closing='28495', injectionPrice=None, withdrawalPrice=None),
                dict(gasDay='2021-03-01', injection='0', withdrawal='0', closing='28495', injectionPrice=None, withdrawalPrice=None),
                dict(gasDay='2021-03-02', injection='0', withdrawal='0', closing='28495', injectionPrice=None, withdrawalPrice=None),
            ],
        ),
    ))
    ctx4 = capture_on('2021-03-04T12:00:00Z')
    read_rev = json.loads(runtime(f"SELECT security.read_settlement_gas_storage_trades('{catalog}','{ctx4}','2021-03-04T12:00:00Z','2021-02-01','{ENTITY_1}','{PARTY_1}');", actor='p46_officer'))
    assert read_rev['trades'][0]['state'] == 'adjustment_ready', read_rev

    # Post Feb settlement rev 2: net = -10 - 500 = -510, adjustment = +10 (stays Pay direction -1!).
    settle2 = rec_activity(dict(
        kind='settlement', operationId=str(uuid4()), tradeId=lease_tid, expectedRevision=1,
        evidence='Post Feb service fees rev 2 PPA', effectiveAt='2021-03-04T11:00:00Z',
        month='2021-02-01', convention='gas_storage_monthly_service_fees_v1', actualsId=act3['id'],
        expectedNet='-510', currency='usd',
    ))
    assert settle2['net'] == '-510' and settle2['change'] == '10', settle2
    ctx5 = capture_on('2021-03-04T12:00:00Z')
    draft2 = json.loads(runtime(f"SELECT security.preview_counterparty_document('{catalog}','{ctx5}','2021-03-04T12:00:00Z','{literal(p_req1)}'::jsonb);", actor='p46_officer'))
    assert draft2['nextNumber'] == 'STG-000002' and draft2['model']['ordinal'] == 2 and draft2['model']['previousId'] == issued1['documentId'], draft2
    assert draft2['model']['totals'] == {'receive': '0', 'pay': '10', 'net': '10'}, draft2['model']['totals']
    assert draft2['model']['lines'][0]['sourceLabel'] == 'Storage adjustment 1', draft2['model']['lines']
    issue_body2 = dict(
        preview=p_req1, operationId=str(uuid4()), previewHash='b' * 64, contentDigest=draft2['digest'],
        expectedPreviousId=issued1['documentId'], evidence='Reviewed Feb storage PPA adjustment',
    )
    issued2 = json.loads(runtime(f"SELECT security.issue_counterparty_document('{catalog}','{literal(issue_body2)}'::jsonb,'2021-03-04T12:00:00Z','{ctx5}');", actor='p46_officer'))
    assert issued2['number'] == 'STG-000002' and issued2['ordinal'] == 2, issued2

    # D375 historical isolation: reading documents at ctx_after_doc1 (before rev 2 / doc 2 existed) sees ONLY STG-000001!
    ctx_after_doc2 = capture_on('2021-03-04T12:00:00Z')
    hist_docs = json.loads(runtime(f"SELECT security.read_counterparty_documents('{catalog}','{ctx_after_doc1}','2021-03-01T12:00:00Z','2021-02-01','{ENTITY_1}','{PARTY_1}');", actor='p46_officer'))
    assert [d['number'] for d in hist_docs['documents']] == ['STG-000001'] and hist_docs['later'] == [], hist_docs
    cur_docs = json.loads(runtime(f"SELECT security.read_counterparty_documents('{catalog}','{ctx_after_doc2}','2021-03-04T12:00:00Z','2021-02-01','{ENTITY_1}','{PARTY_1}');", actor='p46_officer'))
    assert [d['number'] for d in cur_docs['documents']] == ['STG-000001', 'STG-000002'], cur_docs
    # Each issued document returns ONLY its own lines (no cross-document line leakage!).
    assert [len(d['lines']) for d in cur_docs['documents']] == [1, 1], cur_docs['documents']
    assert [d['lines'][0]['amount'] for d in cur_docs['documents']] == ['-520', '10'], cur_docs['documents']
    print('PASS D606 cumulative progression (zero false adjustments), PPA adjustment STG-000002 and D375 historical isolation', flush=True)

    # 3. Bundled net-positive withdrawal month -> Gross Invoice (+4470) then Credit Note (-994)!
    bundled_days = [
        gas_day('2021-02-01', GAS_FEB, '2021-03-20T00:00:00.000000Z'),
        gas_day('2021-02-02', GAS_FEB, '2021-03-20T00:00:00.000000Z'),
    ]
    bun_tid, bun_iid, bun_plan = book_storage(ENTITY_2, PARTY_2, '35000', bundled_days, '2021-02-01', '2021-02-03')
    runtime(save_terms(ag_e2p2['id'], ['gas_storage'], 'gross_each_payee_invoices_v1', '2021-02-01', 0), actor='p46_officer')

    bun_act1 = rec_activity(dict(
        kind='actuals', operationId=str(uuid4()), tradeId=bun_tid, expectedRevision=0,
        evidence='Bundled Feb withdrawal 1000 @ 5.00', effectiveAt='2021-03-01T10:00:00Z',
        statement=dict(
            convention='gas_storage_all_in_statement_v1', instrumentId=bun_iid, planId=bun_plan,
            quantity='test_gas_quantity', currency='usd', opening='35000',
            days=[
                dict(gasDay='2021-02-01', injection='0', withdrawal='1000', closing='34000', injectionPrice=None, withdrawalPrice='5'),
                dict(gasDay='2021-02-02', injection='0', withdrawal='0', closing='34000', injectionPrice=None, withdrawalPrice=None),
            ],
        ),
    ))
    # Net = +5000 (withdrawal) - 30 (withdrawal charge) - 500 (capacity) = +4470 -> Receive (+1)
    bun_s1 = rec_activity(dict(
        kind='settlement', operationId=str(uuid4()), tradeId=bun_tid, expectedRevision=0,
        evidence='Post bundled Feb rev 1', effectiveAt='2021-03-01T11:00:00Z',
        month='2021-02-01', convention='gas_storage_monthly_exact_v1', actualsId=bun_act1['id'],
        expectedNet='4470', currency='usd',
    ))
    ctx6 = capture_on('2021-03-01T12:00:00Z')
    p_bun = preview_req(ENTITY_2, PARTY_2, 'entity_2_party_2', series_e2['id'])
    bun_draft1 = json.loads(runtime(f"SELECT security.preview_counterparty_document('{catalog}','{ctx6}','2021-03-01T12:00:00Z','{literal(p_bun)}'::jsonb);", actor='p46_officer'))
    assert (bun_draft1['nextNumber'], bun_draft1['model']['kind'], bun_draft1['model']['label'], bun_draft1['model']['totals']) == (
        'E2-000001', 'invoice', 'invoice', {'receive': '4470', 'pay': '0', 'net': None}
    ), bun_draft1
    bun_doc1 = json.loads(runtime(
        f"SELECT security.issue_counterparty_document('{catalog}','{literal(dict(preview=p_bun, operationId=str(uuid4()), previewHash='c'*64, contentDigest=bun_draft1['digest'], expectedPreviousId=None, evidence='Reviewed bundled invoice'))}'::jsonb,'2021-03-01T12:00:00Z','{ctx6}');",
        actor='p46_officer',
    ))
    assert bun_doc1['number'] == 'E2-000001' and bun_doc1['label'] == 'invoice', bun_doc1

    # Revise withdrawal downward 1000 -> 800 @ 5.00: net = +4000 - 24 - 500 = +3476, adjustment = -994 (stays Receive +1 -> credit_note!)
    bun_act2 = rec_activity(dict(
        kind='actuals', operationId=str(uuid4()), tradeId=bun_tid, expectedRevision=1,
        evidence='Bundled Feb withdrawal revised to 800', effectiveAt='2021-03-05T10:00:00Z',
        statement=dict(
            convention='gas_storage_all_in_statement_v1', instrumentId=bun_iid, planId=bun_plan,
            quantity='test_gas_quantity', currency='usd', opening='35000',
            days=[
                dict(gasDay='2021-02-01', injection='0', withdrawal='800', closing='34200', injectionPrice=None, withdrawalPrice='5'),
                dict(gasDay='2021-02-02', injection='0', withdrawal='0', closing='34200', injectionPrice=None, withdrawalPrice=None),
            ],
        ),
    ))
    bun_s2 = rec_activity(dict(
        kind='settlement', operationId=str(uuid4()), tradeId=bun_tid, expectedRevision=1,
        evidence='Post bundled Feb rev 2', effectiveAt='2021-03-05T11:00:00Z',
        month='2021-02-01', convention='gas_storage_monthly_exact_v1', actualsId=bun_act2['id'],
        expectedNet='3476', currency='usd',
    ))
    assert bun_s2['change'] == '-994', bun_s2
    ctx7 = capture_on('2021-03-05T12:00:00Z')
    bun_draft2 = json.loads(runtime(f"SELECT security.preview_counterparty_document('{catalog}','{ctx7}','2021-03-05T12:00:00Z','{literal(p_bun)}'::jsonb);", actor='p46_officer'))
    assert (bun_draft2['nextNumber'], bun_draft2['model']['kind'], bun_draft2['model']['label'], bun_draft2['model']['totals']) == (
        'E2-000002', 'invoice', 'credit_note', {'receive': '-994', 'pay': '0', 'net': None}
    ), bun_draft2
    bun_doc2 = json.loads(runtime(
        f"SELECT security.issue_counterparty_document('{catalog}','{literal(dict(preview=p_bun, operationId=str(uuid4()), previewHash='d'*64, contentDigest=bun_draft2['digest'], expectedPreviousId=bun_doc1['documentId'], evidence='Reviewed bundled credit note'))}'::jsonb,'2021-03-05T12:00:00Z','{ctx7}');",
        actor='p46_officer',
    ))
    assert bun_doc2['number'] == 'E2-000002' and bun_doc2['label'] == 'credit_note', bun_doc2
    print('PASS D606 bundled storage: gross invoice E2-000001 (+4470) and credit note E2-000002 (-994)', flush=True)

    # 4. Deferred conservation trigger tamper check: tampered line amount MUST fail with settlement_document_integrity!
    # Also verify gross_each_payee_invoices_v1 on Pay-only service fee lease refuses settlement_document_empty.
    lease2_days = [gas_day('2021-02-01', GAS_FEB, '2021-03-20T00:00:00.000000Z')]
    l2_tid, l2_iid, l2_plan = book_storage(ENTITY_2, PARTY_1, '28000', lease2_days, '2021-02-01', '2021-02-02')
    runtime(save_terms(ag_e2p1['id'], ['gas_storage'], 'gross_each_payee_invoices_v1', '2021-02-01', 0), actor='p46_officer')
    l2_act = rec_activity(dict(
        kind='actuals', operationId=str(uuid4()), tradeId=l2_tid, expectedRevision=0,
        evidence='Pay-only lease actuals', effectiveAt='2021-03-01T10:00:00Z',
        statement=dict(
            convention='gas_storage_volume_statement_v1', instrumentId=l2_iid, planId=l2_plan,
            quantity='test_gas_quantity', currency='usd', opening='28000',
            days=[dict(gasDay='2021-02-01', injection='0', withdrawal='0', closing='28000', injectionPrice=None, withdrawalPrice=None)],
        ),
    ))
    l2_s = rec_activity(dict(
        kind='settlement', operationId=str(uuid4()), tradeId=l2_tid, expectedRevision=0,
        evidence='Post Pay-only capacity fee -500', effectiveAt='2021-03-01T11:00:00Z',
        month='2021-02-01', convention='gas_storage_monthly_service_fees_v1', actualsId=l2_act['id'],
        expectedNet='-500', currency='usd',
    ))
    ctx8 = capture_on('2021-03-01T12:00:00Z')
    p_l2 = preview_req(ENTITY_2, PARTY_1, 'entity_2_party_1', series_e2['id'])
    reject(f"SELECT security.preview_counterparty_document('{catalog}','{ctx8}','2021-03-01T12:00:00Z','{literal(p_l2)}'::jsonb);",
           'settlement_document_empty', actor='p46_officer')

    # Direct tampered SQL insert (forged amount -499 instead of -500) must be rejected by conserved_counterparty_document!
    try:
        query(f"""
        BEGIN;
        SET LOCAL ROLE openetrm_security_owner;
        WITH t AS (SELECT id FROM desk.settlement_terms WHERE catalog_id='{catalog}' AND agreement_code='entity_1_party_1' ORDER BY revision DESC LIMIT 1),
             ed AS (SELECT id FROM desk.legal_entity_billing_details WHERE catalog_id='{catalog}' AND party_id='{ENTITY_1}' LIMIT 1),
             pd AS (SELECT id FROM desk.counterparty_billing_details WHERE catalog_id='{catalog}' AND party_id='{PARTY_1}' LIMIT 1),
             ag AS (SELECT id FROM desk.agreements WHERE catalog_id='{catalog}' AND code='entity_1_party_1' ORDER BY revision DESC LIMIT 1),
             doc AS (
              INSERT INTO settlement_data.counterparty_documents VALUES(
               '{catalog}','{uuid4()}','entity_1_party_1',(SELECT id FROM ag),'2021-02-01',
               '{manifest['referenceCatalogId']}','{manifest['referenceRevisionId']}','usd','net_statement',3,'{issued2['documentId']}',
               (SELECT id FROM t),'{series_e1['id']}','{ENTITY_1}',1,'{PARTY_1}',1,(SELECT id FROM ed),(SELECT id FROM pd),
               99,'STG-000099','2021-03-05','net_statement',0,-499,-499,false,'counterparty_document_layout_v1',
               repeat('0',64),'Tampered','{officer}',(SELECT max(publication_order) FROM trading.publications WHERE catalog_id='{catalog}'),'2021-03-05T12:00:00Z'
              ) RETURNING id
             ),
             due AS (INSERT INTO settlement_data.counterparty_document_due_rows SELECT '{catalog}',id,'2021-03-20T00:00:00.0000000Z',0,-499,-499 FROM doc),
             cov AS (INSERT INTO settlement_data.counterparty_document_gas_storage_settlements SELECT '{catalog}',id,'{l2_s['id']}',-1 FROM doc)
        INSERT INTO settlement_data.counterparty_document_gas_storage_lines SELECT '{catalog}',id,'{l2_s['id']}',-1,'2021-03-20T00:00:00Z','2021-03-20T00:00:00.0000000Z',-499 FROM doc;
        COMMIT;
        """)
    except RuntimeError as error:
        assert 'settlement_document_integrity' in str(error), str(error)
    else:
        raise AssertionError('Tampered counterparty_document_gas_storage_lines commit was not rejected!')

    # C2: Post-commit child-row insert into a committed document MUST be blocked by require_new_document_child!
    for bad_sql in (
        f"INSERT INTO settlement_data.counterparty_document_due_rows VALUES ('{catalog}','{issued1['documentId']}','2099-01-01',0,0,0);",
        f"INSERT INTO settlement_data.counterparty_document_gas_storage_settlements VALUES ('{catalog}','{issued1['documentId']}','{l2_s['id']}',-1);",
    ):
        try:
            query(f"BEGIN;SET LOCAL ROLE openetrm_security_owner;{bad_sql}COMMIT;")
        except RuntimeError as error:
            assert 'settlement_document_integrity' in str(error), str(error)
        else:
            raise AssertionError('Post-commit child-row tamper was not rejected: ' + bad_sql)

    # M4: Changing terms.products after issue on entity_1_party_1 triggers settlement_terms_changed_after_issue.
    runtime(save_terms(ag_e1p1['id'], ['physical_gas', 'gas_storage'], 'net_we_issue_v1', '2021-02-01', 2), actor='p46_officer')
    ctx_changed = capture_on('2021-03-04T12:00:00Z')
    reject(f"SELECT security.preview_counterparty_document('{catalog}','{ctx_changed}','2021-03-04T12:00:00Z','{literal(p_req1)}'::jsonb);",
           'settlement_terms_changed_after_issue', actor='p46_officer')
    # Restating original election restores normal preview behavior (empty because all lines documented).
    runtime(save_terms(ag_e1p1['id'], ['gas_storage'], 'net_we_issue_v1', '2021-02-01', 3), actor='p46_officer')
    ctx_restored = capture_on('2021-03-04T12:00:00Z')
    reject(f"SELECT security.preview_counterparty_document('{catalog}','{ctx_restored}','2021-03-04T12:00:00Z','{literal(p_req1)}'::jsonb);",
           'settlement_document_empty', actor='p46_officer')

    # M1: Prior-month bundled price-only revision must NOT false-flag a subsequent settled month as adjustment_ready,
    # AND due_date_in_zone_v1 local date grouping works cleanly for gas_storage!
    m1_days = [
        gas_day('2021-02-28', GAS_FEB, '2021-03-20T00:00:00.000000Z'),
        gas_day('2021-03-01', GAS_MAR, '2021-04-20T00:00:00.000000Z'),
    ]
    m1_tid, m1_iid, m1_plan = book_storage(ENTITY_1, PARTY_1, '35000', m1_days, '2021-02-28', '2021-03-02')
    m1_a1 = rec_activity(dict(
        kind='actuals', operationId=str(uuid4()), tradeId=m1_tid, expectedRevision=0,
        evidence='2-month bundled rev 1', effectiveAt='2021-04-02T10:00:00Z',
        statement=dict(
            convention='gas_storage_all_in_statement_v1', instrumentId=m1_iid, planId=m1_plan,
            quantity='test_gas_quantity', currency='usd', opening='35000',
            days=[
                dict(gasDay='2021-02-28', injection='0', withdrawal='1000', closing='34000', injectionPrice=None, withdrawalPrice='5'),
                dict(gasDay='2021-03-01', injection='0', withdrawal='500', closing='33500', injectionPrice=None, withdrawalPrice='4'),
            ],
        ),
    ))
    rec_activity(dict(
        kind='settlement', operationId=str(uuid4()), tradeId=m1_tid, expectedRevision=0,
        evidence='Post Feb bundled', effectiveAt='2021-04-02T11:00:00Z',
        month='2021-02-01', convention='gas_storage_monthly_exact_v1', actualsId=m1_a1['id'],
        expectedNet='4470', currency='usd',
    ))
    # Mar net = +2000 - 15 - 500 = +1485
    rec_activity(dict(
        kind='settlement', operationId=str(uuid4()), tradeId=m1_tid, expectedRevision=0,
        evidence='Post Mar bundled', effectiveAt='2021-04-02T11:30:00Z',
        month='2021-03-01', convention='gas_storage_monthly_exact_v1', actualsId=m1_a1['id'],
        expectedNet='1485', currency='usd',
    ))
    # Revise ONLY Feb withdrawal_price 5 -> 6 (volumes & closing inventory unchanged!).
    rec_activity(dict(
        kind='actuals', operationId=str(uuid4()), tradeId=m1_tid, expectedRevision=1,
        evidence='Revise Feb price only', effectiveAt='2021-04-03T10:00:00Z',
        statement=dict(
            convention='gas_storage_all_in_statement_v1', instrumentId=m1_iid, planId=m1_plan,
            quantity='test_gas_quantity', currency='usd', opening='35000',
            days=[
                dict(gasDay='2021-02-28', injection='0', withdrawal='1000', closing='34000', injectionPrice=None, withdrawalPrice='6'),
                dict(gasDay='2021-03-01', injection='0', withdrawal='500', closing='33500', injectionPrice=None, withdrawalPrice='4'),
            ],
        ),
    ))
    ctx_m1 = capture_on('2021-04-03T12:00:00Z')
    feb_m1 = [t for t in json.loads(runtime(f"SELECT security.read_settlement_gas_storage_trades('{catalog}','{ctx_m1}','2021-04-03T12:00:00Z','2021-02-01','{ENTITY_1}','{PARTY_1}');", actor='p46_officer'))['trades'] if t['trade_id'] == m1_tid][0]
    mar_m1 = [t for t in json.loads(runtime(f"SELECT security.read_settlement_gas_storage_trades('{catalog}','{ctx_m1}','2021-04-03T12:00:00Z','2021-03-01','{ENTITY_1}','{PARTY_1}');", actor='p46_officer'))['trades'] if t['trade_id'] == m1_tid][0]
    assert feb_m1['state'] == 'adjustment_ready' and mar_m1['state'] == 'issued', (feb_m1['state'], mar_m1['state'])

    # Test due_date_in_zone_v1 local date grouping for March 2021!
    zoned_terms = dict(
        agreementId=ag_e1p1['id'], effectiveMonth='2021-03-01', procedure='net_we_issue_v1',
        scopePolicy='agreement_delivery_month_v1', products=['gas_storage'],
        dueGrouping='due_date_in_zone_v1', clock=clock_row, taxTreatment='no_tax_lines_v1', expectedRevision=4,
    )
    runtime(f"SELECT desk.save_settlement_terms('{catalog}','{uuid4()}','{literal(zoned_terms)}'::jsonb);", actor='p46_officer')
    # Also post March settlement for lease_tid so March 2021 is complete for entity_1_party_1!
    rec_activity(dict(
        kind='settlement', operationId=str(uuid4()), tradeId=lease_tid, expectedRevision=0,
        evidence='Post Mar lease capacity fee', effectiveAt='2021-04-03T11:00:00Z',
        month='2021-03-01', convention='gas_storage_monthly_service_fees_v1', actualsId=act3['id'],
        expectedNet='-500', currency='usd',
    ))
    ctx_mar = capture_on('2021-04-03T12:00:00Z')
    p_mar = preview_req(ENTITY_1, PARTY_1, 'entity_1_party_1', series_e1['id'], month='2021-03-01')
    mar_draft = json.loads(runtime(f"SELECT security.preview_counterparty_document('{catalog}','{ctx_mar}','2021-04-03T12:00:00Z','{literal(p_mar)}'::jsonb);", actor='p46_officer'))
    # Receive 1485 + Pay -500 = Net 985, grouped by local date YYYY-MM-DD!
    assert mar_draft['model']['totals'] == {'receive': '1485', 'pay': '-500', 'net': '985'}, mar_draft['model']['totals']
    assert len(mar_draft['model']['dueRows']) == 1 and len(mar_draft['model']['dueRows'][0]['dueGroup']) == 10, mar_draft['model']['dueRows']

    # H1: >18-decimal-place gas_storage settlement is isolated per-trade as settlement_amount_precision (no month-wide crash or HTTP 500)!
    prec_iid = str(uuid4())
    prec_days = [gas_day('2021-02-01', GAS_FEB, '2021-03-20T00:00:00.000000Z')]
    prec_terms = dict(
        facilityProfileId=facility_profile, definitionRevisionId=manifest['revisionId'],
        referenceCatalogId=manifest['referenceCatalogId'], referenceRevisionId=manifest['referenceRevisionId'],
        quantity='test_gas_quantity', injectionCurve='local_gas', withdrawalCurve='local_gas',
        minimumInventory='0', maximumInventory='100000',
        ratchets=[band('0', '100000', '2000', '500')],
        injectionFuel='0', withdrawalFuel='0', ratchetBasis='gas_day_opening_inventory_band_v1',
        flowPolicy='single_direction_per_gas_day_v1', fuelBasis='in_kind_fuel_at_storage_point_v1',
        openingInventory='1000', terminalMinimum='0', terminalMaximum='100000',
        injectionCharge='0.0000000001', withdrawalCharge='0', monthlyCapacityCharge='0',
        termFrom='2021-02-01', termTo='2021-02-02', clock='test_utc', dayStartMinute=0,
        paymentRule=dict(frequency='monthly', rule='days_after_period_end', days=20, dayOfMonth=None,
                         dayBasis='calendar_days', shortMonth=None, adjustment='unadjusted', calendar=None,
                         implementation='monthly_payment_date_rules_v1'),
    )
    prec_body = dict(
        operationId=str(uuid4()), convention='gas_storage_trade_v1',
        bookId='d1000000-0000-0000-0000-000000000001',
        legalEntityId=ENTITY_2, legalEntityRevision=1, counterpartyId=PARTY_1, counterpartyRevision=1,
        reason='H1 precision test', terms=prec_terms,
    )
    prec_booked = json.loads(runtime(f"SELECT security.book_gas_storage('{catalog}','{literal(prec_body)}'::jsonb,'{literal(dict(instrumentId=prec_iid,days=prec_days))}'::jsonb,'{BOOKED_AT}');"))
    prec_plan = json.loads(runtime(f"SELECT security.record_gas_storage_plan('{catalog}','{literal(dict(operationId=str(uuid4()),convention='gas_storage_plan_v1',tradeId=prec_booked['tradeId'],expectedRevision=0,reason='plan',source=dict(kind='supplied',inventoryStep=None),days=[dict(gasDay='2021-02-01',injection='0',withdrawal='0')]))}'::jsonb,'{BOOKED_AT}');"))
    prec_act = rec_activity(dict(
        kind='actuals', operationId=str(uuid4()), tradeId=prec_booked['tradeId'], expectedRevision=0,
        evidence='Scale-20 fee', effectiveAt='2021-03-01T10:00:00Z',
        statement=dict(
            convention='gas_storage_volume_statement_v1', instrumentId=prec_iid, planId=prec_plan['planId'],
            quantity='test_gas_quantity', currency='usd', opening='1000',
            days=[dict(gasDay='2021-02-01', injection='0.0000000001', withdrawal='0', closing='1000.0000000001', injectionPrice=None, withdrawalPrice=None)],
        ),
    ))
    rec_activity(dict(
        kind='settlement', operationId=str(uuid4()), tradeId=prec_booked['tradeId'], expectedRevision=0,
        evidence='Post scale-20 fee', effectiveAt='2021-03-01T11:00:00Z',
        month='2021-02-01', convention='gas_storage_monthly_service_fees_v1', actualsId=prec_act['id'],
        expectedNet='-0.00000000000000000001', currency='usd',
    ))
    ctx_prec = capture_on('2021-03-01T12:00:00Z')
    prec_read = [t for t in json.loads(runtime(f"SELECT security.read_settlement_gas_storage_trades('{catalog}','{ctx_prec}','2021-03-01T12:00:00Z','2021-02-01','{ENTITY_2}','{PARTY_1}');", actor='p46_officer'))['trades'] if t['trade_id'] == prec_booked['tradeId']][0]
    assert prec_read['state'] == 'refused' and prec_read['refusal'] == 'settlement_amount_precision' and prec_read['settlements'] == [], prec_read
    reject(f"SELECT security.preview_counterparty_document('{catalog}','{ctx_prec}','2021-03-01T12:00:00Z','{literal(p_l2)}'::jsonb);",
           'settlement_amount_precision', actor='p46_officer')

    print('PASS D606 conservation/post-commit child guards, due_date_in_zone_v1, M1 price isolation, products change guard and H1 precision isolation', flush=True)


if __name__ == '__main__':
    main(checks=run_checks, fixture_factory=lambda root: fixture(root))
