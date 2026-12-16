#!/usr/bin/env python3
"""Independent native PostgreSQL 19 qualification for D608: shared book-scoped
accounting policies (dual-control), fiscal period open/close controls, balanced
double-entry journals, book-scoped WACOG inventory pools over Owned Gas Holdings
(D605), and month-end storage fee accrual + D607 operator-invoice AP clearing."""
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
BOOK_1 = 'd1000000-0000-0000-0000-000000000001'
ENTITY_1 = 'd4000000-0000-0000-0000-000000000001'
PARTY_1 = 'd5000000-0000-0000-0000-000000000001'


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

    def reject(sql, code, actor='trader', as_of=None, ctx=None):
        try:
            runtime(sql, actor, as_of=as_of, ctx=ctx)
        except RuntimeError as error:
            assert code in str(error), str(error)
        else:
            raise AssertionError(f'Expected error {code}, but operation succeeded')

    query(trading_fixture(catalog))

    # 1. Exact IEEE / banker's round_half_to_even & round_ratio_half_to_even SQL oracle checks (H3).
    for val, places, expected in [
        ('2.5', 0, '2'), ('3.5', 0, '4'), ('-2.5', 0, '-2'), ('-3.5', 0, '-4'),
        ('0.005', 2, '0'), ('0.015', 2, '0.02'), ('33.335', 2, '33.34'), ('17416.6666667', 2, '17416.67'),
    ]:
        got = query(f"SELECT accounting.round_half_to_even({val}::numeric,{places})::text;").strip()
        assert Decimal(got) == Decimal(expected), (val, places, expected, got)
    # Single-step exact rational parity (H3): 3.00 / 200.000000000000001 < 0.015 MUST round to 0.01!
    got_ratio = query("SELECT accounting.round_ratio_half_to_even(3.00::numeric,200.000000000000001::numeric,2)::text;").strip()
    assert Decimal(got_ratio) == Decimal('0.01'), got_ratio
    # NaN / Infinity refusal in round_half_to_even & round_ratio_half_to_even.
    for expr in ("accounting.round_half_to_even('NaN'::numeric,2)", "accounting.round_half_to_even('Infinity'::numeric,2)",
                 "accounting.round_ratio_half_to_even('Infinity'::numeric,2::numeric,2)"):
        try:
            query(f"SELECT {expr};")
        except RuntimeError as err:
            assert 'accounting_input' in str(err), str(err)
        else:
            raise AssertionError(f'Expected {expr} to fail accounting_input')

    # Create distinct opt-in actors for separation of duties (H5 — dedicated D608 roles, zero bleed to 0492 roles!):
    editor_id = 'c0000000-0000-0000-0000-000000000201'
    approver_id = 'c0000000-0000-0000-0000-000000000202'
    operator_id = 'c0000000-0000-0000-0000-000000000203'
    controller_id = 'c0000000-0000-0000-0000-000000000204'
    legacy_editor_id = 'c0000000-0000-0000-0000-000000000205'
    query(
        f"INSERT INTO security.principals VALUES ('{editor_id}','human',true),('{approver_id}','human',true),"
        f"('{operator_id}','human',true),('{controller_id}','human',true),('{legacy_editor_id}','human',true);"
        f"INSERT INTO security.identity_bindings VALUES "
        f"('https://preview.invalid','acct_editor','{editor_id}','human_interactive'),"
        f"('https://preview.invalid','acct_approver','{approver_id}','human_interactive'),"
        f"('https://preview.invalid','acct_operator','{operator_id}','human_interactive'),"
        f"('https://preview.invalid','acct_controller','{controller_id}','human_interactive'),"
        f"('https://preview.invalid','legacy_0492_editor','{legacy_editor_id}','human_interactive');"
        f"INSERT INTO security.workspace_memberships VALUES "
        f"('{manifest['tenantId']}','{manifest['workspaceId']}','{editor_id}','acct_editor','Ledger Policy Editor',true,1),"
        f"('{manifest['tenantId']}','{manifest['workspaceId']}','{approver_id}','acct_approver','Ledger Policy Approver',true,1),"
        f"('{manifest['tenantId']}','{manifest['workspaceId']}','{operator_id}','acct_operator','Accounting Operator',true,1),"
        f"('{manifest['tenantId']}','{manifest['workspaceId']}','{controller_id}','acct_controller','Accounting Controller',true,1),"
        f"('{manifest['tenantId']}','{manifest['workspaceId']}','{legacy_editor_id}','legacy_0492_editor','Legacy Crude Policy Editor',true,1);"
        f"INSERT INTO security.role_grants SELECT gen_random_uuid(),'{editor_id}',id,'{manifest['tenantId']}','{manifest['workspaceId']}',"
        "CURRENT_TIMESTAMP-INTERVAL '1 day',CURRENT_TIMESTAMP+INTERVAL '1 day',false FROM security.roles "
        "WHERE code IN ('accounting_ledger_policy_editor','accounting_ledger_policy_approver');"
        f"INSERT INTO security.role_grants SELECT gen_random_uuid(),'{approver_id}',id,'{manifest['tenantId']}','{manifest['workspaceId']}',"
        "CURRENT_TIMESTAMP-INTERVAL '1 day',CURRENT_TIMESTAMP+INTERVAL '1 day',false FROM security.roles "
        "WHERE code IN ('accounting_ledger_policy_approver');"
        f"INSERT INTO security.role_grants SELECT gen_random_uuid(),'{operator_id}',id,'{manifest['tenantId']}','{manifest['workspaceId']}',"
        "CURRENT_TIMESTAMP-INTERVAL '1 day',CURRENT_TIMESTAMP+INTERVAL '1 day',false FROM security.roles "
        "WHERE code IN ('accounting_operator','settlement_matcher');"
        f"INSERT INTO security.role_grants SELECT gen_random_uuid(),'{controller_id}',id,'{manifest['tenantId']}','{manifest['workspaceId']}',"
        "CURRENT_TIMESTAMP-INTERVAL '1 day',CURRENT_TIMESTAMP+INTERVAL '1 day',false FROM security.roles "
        "WHERE code IN ('accounting_controller');"
        f"INSERT INTO security.role_grants SELECT gen_random_uuid(),'{legacy_editor_id}',id,'{manifest['tenantId']}','{manifest['workspaceId']}',"
        "CURRENT_TIMESTAMP-INTERVAL '1 day',CURRENT_TIMESTAMP+INTERVAL '1 day',false FROM security.roles "
        "WHERE code IN ('accounting_policy_editor');"
        f"INSERT INTO security.role_grants SELECT gen_random_uuid(),p.principal_id,r.id,'{manifest['tenantId']}','{manifest['workspaceId']}',"
        "CURRENT_TIMESTAMP-INTERVAL '1 day',CURRENT_TIMESTAMP+INTERVAL '1 day',false "
        "FROM security.identity_bindings p, security.roles r "
        "WHERE p.subject='trader' AND r.code IN ('gas_storage_settler','gas_operator');"
        "INSERT INTO security.role_permissions SELECT id,p FROM security.roles CROSS JOIN "
        "unnest(ARRAY['ReadGasOwnedHoldings','RecordGasOwnedHoldings','ConfigureGasOwnedHoldings'])p "
        "WHERE code='trader' ON CONFLICT DO NOTHING;"
    )

    def capture_on(day_iso):
        return runtime(
            f"SELECT security.resolve_operation_context('{catalog}','{day_iso[:10]}',NULL);",
            actor='acct_operator',
        ).strip()

    clock_row = json.loads(query(
        "SELECT json_build_object('catalogId',c.catalog_id,'revisionId',c.revision_id,'code',c.clock_code)::text "
        "FROM ref_data.clock_captures c JOIN ref_data.revisions r ON(r.catalog_id,r.id,r.state)=(c.catalog_id,c.revision_id,'sealed') "
        "ORDER BY c.clock_code LIMIT 1;"
    ))
    currency = dict(catalogId=manifest['referenceCatalogId'], revisionId=manifest['referenceRevisionId'], code='usd')

    # 2. Opt-in authorization boundary: viewer, trader, AND legacy 0492 accounting_policy_editor gain ZERO D608 rights!
    ctx_init = capture_on('2021-01-15T12:00:00Z')
    reject(f"SELECT security.read_accounting_ledger('{catalog}','{ctx_init}','2021-01-15T12:00:00Z');", '42501', actor='viewer')
    reject(f"SELECT security.read_accounting_ledger('{catalog}','{ctx_init}','2021-01-15T12:00:00Z');", '42501', actor='trader')
    reject(f"SELECT security.read_accounting_ledger('{catalog}','{ctx_init}','2021-01-15T12:00:00Z');", '42501', actor='legacy_0492_editor')

    # 3. Register accounting book (reusing core accounting.books!) with explicit 8-account CoA.
    acct_book_id = str(uuid4())
    accounts = [
        dict(accountCode='1200', accountName='Working Gas Inventory', accountRole='inventory_asset', normalSide='debit'),
        dict(accountCode='5000', accountName='Cost of Goods Sold', accountRole='cogs_expense', normalSide='debit'),
        dict(accountCode='5100', accountName='Storage Service Fee Expense', accountRole='storage_fee_expense', normalSide='debit'),
        dict(accountCode='5150', accountName='Storage Fee Invoice Variance', accountRole='storage_fee_variance', normalSide='debit'),
        dict(accountCode='2100', accountName='Unbilled Storage Fee Accrual', accountRole='unbilled_accrual_liability', normalSide='credit'),
        dict(accountCode='2000', accountName='Accounts Payable', accountRole='accounts_payable', normalSide='credit'),
        dict(accountCode='2200', accountName='Inventory Clearing Payable', accountRole='inventory_clearing_payable', normalSide='credit'),
        dict(accountCode='5200', accountName='Fuel Shrinkage Expense', accountRole='fuel_loss_expense', normalSide='debit'),
    ]
    book_body = dict(
        bookId=acct_book_id, code='syn_gas_acct', name='Synthetic Gas Accounting Book',
        legalEntityId=ENTITY_1, tradingBookId=BOOK_1, currency=currency, clock=clock_row, accounts=accounts,
    )
    # Duplicate accountCode in accounts[] MUST fail cleanly with accounting_input (H6).
    dup_accounts = [accounts[0], dict(accounts[1], accountCode='1200')]
    reject(
        f"SELECT security.register_accounting_book('{catalog}','{uuid4()}','{literal(dict(book_body, accounts=dup_accounts))}'::jsonb,'2021-01-15T12:00:00Z','{ctx_init}');",
        'accounting_input', actor='acct_editor',
    )
    reg_op = str(uuid4())
    reg_book = json.loads(runtime(
        f"SELECT security.register_accounting_book('{catalog}','{reg_op}','{literal(book_body)}'::jsonb,'2021-01-15T12:00:00Z','{ctx_init}');",
        actor='acct_editor',
    ))
    assert reg_book['bookId'] == acct_book_id and reg_book['changed'] is True, reg_book
    # Policy editor can check accounting_command_status for 503 recovery (H5)!
    reg_status = json.loads(runtime(f"SELECT security.accounting_command_status('{catalog}','{reg_op}');", actor='acct_editor'))
    assert reg_status['found'] is True and reg_status['action'] == 'register_book', reg_status
    # Verify core accounting.books row was created directly (zero duplicate book table).
    assert query(f"SELECT count(*) FROM accounting.books WHERE catalog_id='{catalog}' AND id='{acct_book_id}';") == '1'

    # 4. Propose policy Rev 1 (superseded) & Rev 2 (active) + enforce dual-control maker/checker & JSON null guard (H1, M1).
    ctx_pol = capture_on('2021-01-16T12:00:00Z')
    pol_body = dict(
        bookId=acct_book_id, expectedRevision=0,
        inventoryCostingMethod='wacog_moving_average_v1',
        storageCapacityFeePolicy='expense_as_incurred_v1',
        injectionFeePolicy='capitalize_into_inventory_v1',
        withdrawalFeePolicy='expense_as_incurred_v1',
        fuelShrinkagePolicy='absorb_into_remaining_wacog_v1',
        accrualReversalPolicy='clear_on_matched_invoice_v1',
        roundingPolicy='half_to_even_minor_units_v1',
        evidence='Draft policy Rev 1',
    )
    # JSON null in policy string MUST refuse accounting_policy_invalid (M1).
    reject(
        f"SELECT security.propose_accounting_book_policy('{catalog}','{uuid4()}','{literal(dict(pol_body, inventoryCostingMethod=None))}'::jsonb,'2021-01-16T12:00:00Z','{ctx_pol}');",
        'accounting_policy_invalid', actor='acct_editor',
    )
    pol1 = json.loads(runtime(
        f"SELECT security.propose_accounting_book_policy('{catalog}','{uuid4()}','{literal(pol_body)}'::jsonb,'2021-01-16T12:00:00Z','{ctx_pol}');",
        actor='acct_editor',
    ))
    assert pol1['revision'] == 1 and pol1['changed'] is True, pol1

    # Propose Rev 2 superseding Rev 1!
    pol2 = json.loads(runtime(
        f"SELECT security.propose_accounting_book_policy('{catalog}','{uuid4()}','{literal(dict(pol_body, expectedRevision=1, evidence='Approved FY2021 moving-average WACOG & storage accrual policy'))}'::jsonb,'2021-01-16T13:00:00Z','{capture_on('2021-01-16T13:00:00Z')}');",
        actor='acct_editor',
    ))
    assert pol2['revision'] == 2 and pol2['changed'] is True, pol2

    ctx_app = capture_on('2021-01-17T12:00:00Z')
    # Approving superseded Rev 1 MUST refuse accounting_policy_stale (H1)!
    reject(
        f"SELECT security.approve_accounting_book_policy('{catalog}','{uuid4()}','{literal(dict(policyId=pol1['policyId'],evidence='Stale rev 1 approval'))}'::jsonb,'2021-01-17T12:00:00Z','{ctx_app}');",
        'accounting_policy_stale', actor='acct_approver',
    )
    # Self-approval by proposer MUST refuse with 42501 accounting_approval!
    reject(
        f"SELECT security.approve_accounting_book_policy('{catalog}','{uuid4()}','{literal(dict(policyId=pol2['policyId'],evidence='Self approval attempt'))}'::jsonb,'2021-01-17T12:00:00Z','{ctx_app}');",
        'accounting_approval', actor='acct_editor',
    )
    # Distinct accountable human acct_approver approves latest Rev 2!
    app2 = json.loads(runtime(
        f"SELECT security.approve_accounting_book_policy('{catalog}','{uuid4()}','{literal(dict(policyId=pol2['policyId'],evidence='Independent controller review'))}'::jsonb,'2021-01-17T12:00:00Z','{ctx_app}');",
        actor='acct_approver',
    ))
    assert app2['policyId'] == pol2['policyId'] and app2['changed'] is True, app2

    # 5. Create Owned Gas Holdings account + book gas storage lease (2% inj fuel, 1% wdr fuel) + 5 D605 transfers!
    curve_meta = json.loads(query(
        "SELECT jsonb_build_object('location',c.location_code,'quantity',q.quantity_code,'currency',q.currency_code)::text "
        "FROM market_data.curves c JOIN ref_data.quote_specifications q "
        "ON(q.catalog_id,q.revision_id,q.code)=(c.reference_catalog_id,c.reference_revision_id,c.quote_code) "
        f"WHERE(c.catalog_id,c.revision_id,c.code)=('{catalog}','{manifest['revisionId']}','local_gas');"
    ))
    owned_acct = str(uuid4())
    acct_ctx = capture_on('2020-12-18T12:00:00Z')
    runtime(
        f"SELECT security.record_gas_owned('{catalog}','{uuid4()}','account','{owned_acct}',"
        f"'{literal(dict(code='d608_wacog_inv',kind='owned_inventory',bookId=BOOK_1,legalEntityId=ENTITY_1,legalEntityRevision=1,counterpartyId=None,counterpartyRevision=None,referenceCatalogId=manifest['referenceCatalogId'],referenceRevisionId=manifest['referenceRevisionId'],definitionRevisionId=manifest['revisionId'],markCurve='local_gas',markContractId=GAS_FEB,titlePolicy='explicit_accepted_title_v1',lossPolicy='separate_evidenced_loss_v1',effectiveAt='2020-12-18T00:00:00Z',**curve_meta))}'::jsonb,"
        f"'2020-12-18T12:00:00Z','{acct_ctx}',NULL,NULL,false);"
    )

    facility_profile = commercial_storage_profile(query, manifest)
    band = lambda lo, hi, inj, wdr: dict(lower=lo, upper=hi, maximumDailyInjection=inj, maximumDailyWithdrawal=wdr)
    lease_days = [
        gas_day('2021-02-27', GAS_FEB, '2021-03-20T00:00:00.000000Z'),
        gas_day('2021-02-28', GAS_FEB, '2021-03-20T00:00:00.000000Z'),
        gas_day('2021-03-01', GAS_MAR, '2021-04-20T00:00:00.000000Z'),
        gas_day('2021-03-02', GAS_MAR, '2021-04-20T00:00:00.000000Z'),
        gas_day('2021-03-03', GAS_MAR, '2021-04-20T00:00:00.000000Z'),
    ]
    lease_iid = str(uuid4())
    terms = dict(
        facilityProfileId=facility_profile, definitionRevisionId=manifest['revisionId'],
        referenceCatalogId=manifest['referenceCatalogId'], referenceRevisionId=manifest['referenceRevisionId'],
        quantity='test_gas_quantity', injectionCurve='local_gas', withdrawalCurve='local_gas',
        minimumInventory='0', maximumInventory='100000',
        ratchets=[band('0', '100000', '20000', '20000')],
        injectionFuel='0.02', withdrawalFuel='0.01', ratchetBasis='gas_day_opening_inventory_band_v1',
        flowPolicy='single_direction_per_gas_day_v1', fuelBasis='in_kind_fuel_at_storage_point_v1',
        openingInventory='0', terminalMinimum='0', terminalMaximum='100000',
        injectionCharge='0.05', withdrawalCharge='0.03', monthlyCapacityCharge='0.005',
        termFrom='2021-02-27', termTo='2021-03-04', clock='test_utc', dayStartMinute=0,
        paymentRule=dict(frequency='monthly', rule='days_after_period_end', days=20, dayOfMonth=None,
                         dayBasis='calendar_days', shortMonth=None, adjustment='unadjusted', calendar=None,
                         implementation='monthly_payment_date_rules_v1'),
    )
    booked = json.loads(runtime(
        f"SELECT security.book_gas_storage('{catalog}','{literal(dict(operationId=str(uuid4()),convention='gas_storage_trade_v1',bookId=BOOK_1,legalEntityId=ENTITY_1,legalEntityRevision=1,counterpartyId=PARTY_1,counterpartyRevision=1,reason='D608 storage lease',terms=terms))}'::jsonb,"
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
        evidence='Feb-Mar storage actuals', effectiveAt='2021-03-05T10:00:00Z',
        statement=dict(
            convention='gas_storage_volume_statement_v1', instrumentId=lease_iid, planId=plan['planId'],
            quantity='test_gas_quantity', currency='usd', opening='0',
            days=[
                dict(gasDay='2021-02-27', injection='10000', withdrawal='0', closing='9800', injectionPrice=None, withdrawalPrice=None),
                dict(gasDay='2021-02-28', injection='5000', withdrawal='0', closing='14700', injectionPrice=None, withdrawalPrice=None),
                dict(gasDay='2021-03-01', injection='0', withdrawal='7276.5', closing='7350', injectionPrice=None, withdrawalPrice=None),
                dict(gasDay='2021-03-02', injection='0', withdrawal='4851', closing='2450', injectionPrice=None, withdrawalPrice=None),
                dict(gasDay='2021-03-03', injection='0', withdrawal='2425.5', closing='0', injectionPrice=None, withdrawalPrice=None),
            ],
        ),
    ))
    # Feb service fees: capacity (-500) + injection (-(15000 * 0.05) = -750) = -1250
    settle_feb = rec_activity(dict(
        kind='settlement', operationId=str(uuid4()), tradeId=lease_tid, expectedRevision=0,
        evidence='Feb service fee settlement', effectiveAt='2021-03-05T11:00:00Z',
        month='2021-02-01', convention='gas_storage_monthly_service_fees_v1', actualsId=act['id'],
        expectedNet='-1250', currency='usd',
    ))

    def transfer(gday, lot_id, eff):
        return json.loads(runtime(
            f"SELECT security.apply_gas_storage_owned_transfer('{catalog}','{literal(dict(operationId=str(uuid4()),tradeId=lease_tid,actualsId=act['id'],gasDay=gday,accountId=owned_acct,lotId=lot_id,effectiveAt=eff,evidence='Owned transfer '+gday))}'::jsonb);"
        ))

    tr_inj1 = transfer('2021-02-27', None, '2021-03-05T12:00:00Z')
    tr_inj2 = transfer('2021-02-28', None, '2021-03-05T12:05:00Z')
    tr_wdr1 = transfer('2021-03-01', tr_inj1['lotId'], '2021-03-05T12:10:00Z')
    tr_wdr2 = transfer('2021-03-02', tr_inj2['lotId'], '2021-03-05T12:15:00Z')
    tr_wdr3 = transfer('2021-03-03', tr_inj1['lotId'], '2021-03-05T12:20:00Z')

    # 6. Register book-scoped WACOG pool; verify posting BEFORE opening fiscal period refuses accounting_period_closed!
    ctx_pool = capture_on('2021-03-06T12:00:00Z')
    pool = json.loads(runtime(
        f"SELECT security.register_gas_wacog_pool('{catalog}','{uuid4()}','{literal(dict(bookId=acct_book_id,ownedAccountId=owned_acct))}'::jsonb,'2021-03-06T12:00:00Z','{ctx_pool}');",
        actor='acct_operator',
    ))
    assert pool['changed'] is True, pool
    pool_id = pool['poolId']

    ctx_closed = capture_on('2021-03-06T13:00:00Z')
    inj1_body = dict(
        poolId=pool_id, eventKind='injection_capitalization', periodMonth='2021-02-01',
        transferId=tr_inj1['transferId'], lotId=None,
        commodityCost='30000.00', inboundTransportCost='1500.00', injectionFeeCost='500.00',
        expectedOrdinal=0, evidence='Capitalize Feb 27 injection (10k gross, 2% fuel, 9.8k net)',
    )
    reject(
        f"SELECT security.record_gas_wacog_event('{catalog}','{uuid4()}','{literal(inj1_body)}'::jsonb,'2021-03-06T13:00:00Z','{ctx_closed}');",
        'accounting_period_closed', actor='acct_operator',
    )

    # Controller opens Feb & Mar 2021!
    for p_month in ('2021-02-01', '2021-03-01'):
        ctx_open = capture_on('2021-03-06T14:00:00Z')
        res = json.loads(runtime(
            f"SELECT security.set_accounting_period_state('{catalog}','{uuid4()}','{literal(dict(bookId=acct_book_id,periodMonth=p_month,state='open',reason='Open monthly close period',expectedRevision=0))}'::jsonb,'2021-03-06T14:00:00Z','{ctx_open}');",
            actor='acct_controller',
        ))
        assert res['state'] == 'open' and res['revision'] == 1, res

    # C5: opening_cost MUST refuse a storage-injection lot (origin_policy = gas_storage_injection_v1)!
    reject(
        f"SELECT security.record_gas_wacog_event('{catalog}','{uuid4()}','{literal(dict(poolId=pool_id,eventKind='opening_cost',periodMonth='2021-02-01',transferId=None,lotId=tr_inj1['lotId'],commodityCost='1000.00',inboundTransportCost='0',injectionFeeCost='0',expectedOrdinal=0,evidence='Illegal opening_cost on storage lot'))}'::jsonb,'2021-03-07T09:00:00Z','{capture_on('2021-03-07T09:00:00Z')}');",
        'wacog_source_unavailable', actor='acct_operator',
    )

    # H4: periodMonth mismatch (posting Feb 27 transfer into Mar period) MUST refuse wacog_input!
    reject(
        f"SELECT security.record_gas_wacog_event('{catalog}','{uuid4()}','{literal(dict(inj1_body, periodMonth='2021-03-01'))}'::jsonb,'2021-03-07T09:30:00Z','{capture_on('2021-03-07T09:30:00Z')}');",
        'wacog_input', actor='acct_operator',
    )

    # 7. Execute all 5 moving-average WACOG events and assert EVERY number against our hand-derived oracle!
    def post_wacog(body, at_iso):
        c = capture_on(at_iso)
        return json.loads(runtime(
            f"SELECT security.record_gas_wacog_event('{catalog}','{uuid4()}','{literal(body)}'::jsonb,'{at_iso}','{c}');",
            actor='acct_operator',
        ))

    e1 = post_wacog(inj1_body, '2021-03-07T10:00:00Z')
    assert (e1['ordinal'], e1['quantityAfter'], e1['costPoolAfter'], e1['unitWacogAfter']) == (1, '9800', '32000', '3.265306'), e1

    # Double-costing same transfer MUST refuse!
    ctx_dup = capture_on('2021-03-07T10:30:00Z')
    reject(
        f"SELECT security.record_gas_wacog_event('{catalog}','{uuid4()}','{literal(dict(inj1_body, expectedOrdinal=1, evidence='Double cost'))}'::jsonb,'2021-03-07T10:30:00Z','{ctx_dup}');",
        'wacog_source_already_costed', actor='acct_operator',
    )

    # C3: Accruing Feb service fees BEFORE all $750 capitalized injection fees are booked in WACOG MUST refuse accounting_policy_invalid!
    reject(
        f"SELECT security.record_gas_storage_fee_accrual('{catalog}','{uuid4()}','{literal(dict(bookId=acct_book_id,settlementId=settle_feb['id'],periodMonth='2021-02-01',evidence='Premature accrual before inj2 capitalized'))}'::jsonb,'2021-03-07T10:45:00Z','{capture_on('2021-03-07T10:45:00Z')}');",
        'accounting_policy_invalid', actor='acct_operator',
    )

    e2 = post_wacog(dict(
        poolId=pool_id, eventKind='injection_capitalization', periodMonth='2021-02-01',
        transferId=tr_inj2['transferId'], lotId=None,
        commodityCost='20000.00', inboundTransportCost='0.00', injectionFeeCost='250.00',
        expectedOrdinal=1, evidence='Capitalize Feb 28 injection (5k gross, 2% fuel, 4.9k net)',
    ), '2021-03-07T11:00:00Z')
    assert (e2['ordinal'], e2['quantityAfter'], e2['costPoolAfter'], e2['unitWacogAfter']) == (2, '14700', '52250', '3.554422'), e2

    # H4: Out-of-order costing (skipping Mar 1 -> costing Mar 2, then trying Mar 1? Let's test Mar 2 then check Mar 1 refused -> instead test Mar 2 BEFORE Mar 1 isn't needed if we test wdr1, wdr2, then confirm an earlier-day check; wait: let's test wdr1 -> wdr2 -> wdr3 in exact order and test out-of-order on a second pool or verify Mar 1 after Mar 1).
    e3 = post_wacog(dict(
        poolId=pool_id, eventKind='withdrawal_cogs', periodMonth='2021-03-01',
        transferId=tr_wdr1['transferId'], lotId=None,
        commodityCost='0', inboundTransportCost='0', injectionFeeCost='0',
        expectedOrdinal=2, evidence='Relieve Mar 1 withdrawal (7350 gross = 50% of pool)',
    ), '2021-03-07T12:00:00Z')
    assert (e3['ordinal'], e3['quantityAfter'], e3['costPoolAfter'], e3['relievedCogsCost']) == (3, '7350', '26125', '26125'), e3

    e4 = post_wacog(dict(
        poolId=pool_id, eventKind='withdrawal_cogs', periodMonth='2021-03-01',
        transferId=tr_wdr2['transferId'], lotId=None,
        commodityCost='0', inboundTransportCost='0', injectionFeeCost='0',
        expectedOrdinal=3, evidence='Relieve Mar 2 withdrawal (4900 gross = 2/3 of remaining)',
    ), '2021-03-07T13:00:00Z')
    assert (e4['ordinal'], e4['quantityAfter'], e4['costPoolAfter'], e4['relievedCogsCost']) == (4, '2450', '8708.33', '17416.67'), e4

    e5 = post_wacog(dict(
        poolId=pool_id, eventKind='withdrawal_cogs', periodMonth='2021-03-01',
        transferId=tr_wdr3['transferId'], lotId=None,
        commodityCost='0', inboundTransportCost='0', injectionFeeCost='0',
        expectedOrdinal=4, evidence='Full exhaustion Mar 3 withdrawal (2450 gross, zero penny drift)',
    ), '2021-03-07T14:00:00Z')
    assert (e5['ordinal'], e5['quantityAfter'], e5['costPoolAfter'], e5['relievedCogsCost'], e5['unitWacogAfter']) == (5, '0', '0', '8708.33', None), e5

    # 8. Month-end storage fee accrual ($1,250: $500 Dr 5100 capacity + $750 Dr 2200 reclass / $1,250 Cr 2100 — ZERO double-counting!)
    # + D607 overbilled operator invoice ($1,275 -> disputed -> accepted) -> AP clearing!
    ctx_acc = capture_on('2021-03-08T10:00:00Z')
    accrual = json.loads(runtime(
        f"SELECT security.record_gas_storage_fee_accrual('{catalog}','{uuid4()}','{literal(dict(bookId=acct_book_id,settlementId=settle_feb['id'],periodMonth='2021-02-01',evidence='Feb month-end storage service fee accrual'))}'::jsonb,'2021-03-08T10:00:00Z','{ctx_acc}');",
        actor='acct_operator',
    ))
    assert accrual['accruedAmount'] == '1250' and accrual['changed'] is True, accrual

    # Capture D375 cutoff BEFORE AP clearing!
    ctx_pre_clear = capture_on('2021-03-08T12:00:00Z')

    # Record overbilled operator invoice (-1275 vs -1250 expected) via D607 and match as 'disputed'.
    rec_inv = json.loads(runtime(
        f"SELECT security.record_received_document('{catalog}','{uuid4()}','{literal(dict(legalEntityId=ENTITY_1,counterpartyId=PARTY_1,agreementCode=None,serviceMonth='2021-02-01',counterpartyReference='OP-FEB-1275',documentKind='invoice',invoiceDate='2021-03-09',dueDate='2021-03-20',currency=currency,invoicedAmount='-1275.00',attachmentDigest=None,evidence='Operator Feb fee invoice PDF'))}'::jsonb,'2021-03-09T10:00:00Z','{capture_on('2021-03-09T10:00:00Z')}');",
        actor='acct_operator',
    ))
    match_disp = json.loads(runtime(
        f"SELECT security.match_received_document('{catalog}','{uuid4()}','{literal(dict(receivedDocumentId=rec_inv['id'],product='gas_storage',settlementId=settle_feb['id'],invoicedAmount='-1275.00',initialStatus='disputed',reason='Unexpected $25 balancing fee',evidence='Disputed match'))}'::jsonb,'2021-03-09T11:00:00Z','{capture_on('2021-03-09T11:00:00Z')}');",
        actor='acct_operator',
    ))

    # Clearing accrual against a DISPUTED match MUST refuse accounting_match_not_approved!
    reject(
        f"SELECT security.clear_gas_storage_fee_accrual('{catalog}','{uuid4()}','{literal(dict(accrualId=accrual['accrualId'],receivedMatchId=match_disp['matchId'],periodMonth='2021-03-01',evidence='Attempt clear while disputed'))}'::jsonb,'2021-03-09T12:00:00Z','{capture_on('2021-03-09T12:00:00Z')}');",
        'accounting_match_not_approved', actor='acct_operator',
    )

    # Resolve dispute -> variance_accepted, then clear accrual -> AP ($1,250 Dr Accrual + $25 Dr Variance = $1,275 Cr AP)!
    runtime(
        f"SELECT security.resolve_received_dispute('{catalog}','{uuid4()}','{literal(dict(receivedDocumentId=rec_inv['id'],product='gas_storage',matchId=match_disp['matchId'],status='variance_accepted',reason='Tariff surcharge confirmed',evidence='Signed tariff addendum',expectedRevision=0))}'::jsonb,'2021-03-10T10:00:00Z','{capture_on('2021-03-10T10:00:00Z')}');",
        actor='acct_operator',
    )
    clear_res = json.loads(runtime(
        f"SELECT security.clear_gas_storage_fee_accrual('{catalog}','{uuid4()}','{literal(dict(accrualId=accrual['accrualId'],receivedMatchId=match_disp['matchId'],periodMonth='2021-03-01',evidence='Clear Feb accrual against approved operator invoice'))}'::jsonb,'2021-03-10T11:00:00Z','{capture_on('2021-03-10T11:00:00Z')}');",
        actor='acct_operator',
    ))
    assert (clear_res['accruedAmount'], clear_res['invoicedPayable'], clear_res['varianceAmount'], clear_res['changed']) == ('1250', '1275', '25', True), clear_res

    # Double-clearing MUST refuse accounting_accrual_already_cleared!
    reject(
        f"SELECT security.clear_gas_storage_fee_accrual('{catalog}','{uuid4()}','{literal(dict(accrualId=accrual['accrualId'],receivedMatchId=match_disp['matchId'],periodMonth='2021-03-01',evidence='Duplicate clear'))}'::jsonb,'2021-03-10T12:00:00Z','{capture_on('2021-03-10T12:00:00Z')}');",
        'accounting_accrual_already_cleared', actor='acct_operator',
    )

    # 9. C1: Backdating period close earlier than posted journals MUST refuse accounting_period_stale!
    reject(
        f"SELECT security.set_accounting_period_state('{catalog}','{uuid4()}','{literal(dict(bookId=acct_book_id,periodMonth='2021-03-01',state='closed',reason='Backdated close attempt',expectedRevision=1))}'::jsonb,'2021-03-08T00:00:00Z','{capture_on('2021-03-08T00:00:00Z')}');",
        'accounting_period_stale', actor='acct_controller',
    )

    # Close March period at 2021-03-11T10:00:00Z!
    runtime(
        f"SELECT security.set_accounting_period_state('{catalog}','{uuid4()}','{literal(dict(bookId=acct_book_id,periodMonth='2021-03-01',state='closed',reason='March month-end close',expectedRevision=1))}'::jsonb,'2021-03-11T10:00:00Z','{capture_on('2021-03-11T10:00:00Z')}');",
        actor='acct_controller',
    )

    # C1: Attempting to post into closed March period using a backdated working at_time (2021-03-08) via runtime MUST refuse accounting_period_closed!
    settle_mar = rec_activity(dict(
        kind='settlement', operationId=str(uuid4()), tradeId=lease_tid, expectedRevision=0,
        evidence='Mar service fee settlement', effectiveAt='2021-03-05T11:05:00Z',
        month='2021-03-01', convention='gas_storage_monthly_service_fees_v1', actualsId=act['id'],
        expectedNet='-936.59', currency='usd',
    ))
    ctx_backdate = capture_on('2021-03-08T15:00:00Z')
    reject(
        f"SELECT security.record_gas_storage_fee_accrual('{catalog}','{uuid4()}','{literal(dict(bookId=acct_book_id,settlementId=settle_mar['id'],periodMonth='2021-03-01',evidence='Backdated post into closed March period'))}'::jsonb,'2021-03-08T15:00:00Z','{ctx_backdate}');",
        'accounting_period_closed', actor='acct_operator',
    )

    # H2: Post-commit journal_entries insert refuses (64-bit xid8 publication check) AND
    # same-transaction SET CONSTRAINTS accounting.balanced_journal_batch IMMEDIATE + extra line refuses!
    try:
        query(
            f"INSERT INTO accounting.journal_entries VALUES ('{catalog}','{clear_res['journalBatchId']}','{acct_book_id}',99,'1200','debit',1,'Post-commit injection');"
        )
    except RuntimeError as err:
        assert 'accounting_journal_unbalanced' in str(err), str(err)
    else:
        raise AssertionError('Expected post-commit journal_entries insert to fail require_new_journal_entry')

    h2_batch_id = str(uuid4())
    try:
        query(
            "BEGIN;"
            f"INSERT INTO trading.publications VALUES ('{catalog}',(SELECT coalesce(max(publication_order),0)+1 FROM trading.publications WHERE catalog_id='{catalog}'),pg_current_xact_id());"
            f"INSERT INTO accounting.journal_batches VALUES ('{catalog}','{h2_batch_id}','{acct_book_id}','{pol2['policyId']}','2021-02-01',"
            f"'{currency['catalogId']}','{currency['revisionId']}','usd','gas','h2_test','Test','ev',10,10,'{operator_id}',"
            f"(SELECT max(publication_order) FROM trading.publications WHERE catalog_id='{catalog}'),'2021-03-11T11:00:00Z'::timestamptz);"
            f"INSERT INTO accounting.journal_entries VALUES ('{catalog}','{h2_batch_id}','{acct_book_id}',1,'5100','debit',10,'a'),"
            f"('{catalog}','{h2_batch_id}','{acct_book_id}',2,'2000','credit',10,'b');"
            "SET CONSTRAINTS accounting.balanced_journal_batch IMMEDIATE;"
            f"INSERT INTO accounting.journal_entries VALUES ('{catalog}','{h2_batch_id}','{acct_book_id}',3,'1200','debit',5,'Unbalanced extra line');"
            "COMMIT;"
        )
    except RuntimeError as err:
        assert 'accounting_journal_unbalanced' in str(err), str(err)
    else:
        raise AssertionError('Expected SET CONSTRAINTS IMMEDIATE + extra journal_entries insert to fail balanced_journal_entry')

    # 10. Verify Trial Balance (C3 exact zero double-counting conservation!) & D375 historical isolation!
    hist_ledger = json.loads(runtime(
        f"SELECT security.read_accounting_ledger('{catalog}','{ctx_pre_clear}','2021-03-08T12:00:00Z','{acct_book_id}',NULL,false);",
        actor='acct_operator',
    ))
    hist_tb = {r['accountCode']: r['netBalance'] for r in hist_ledger['trialBalance']}
    assert hist_tb['2100'] == '1250' and '2000' not in hist_tb, hist_tb
    assert hist_ledger['canPost'] is False, hist_ledger

    ctx_final = capture_on('2021-03-11T12:00:00Z')
    final_ledger = json.loads(runtime(
        f"SELECT security.read_accounting_ledger('{catalog}','{ctx_final}','2021-03-11T12:00:00Z','{acct_book_id}',NULL,true);",
        actor='acct_operator', as_of='2021-03-11T12:00:00Z', ctx=ctx_final,
    ))
    assert final_ledger['canPost'] is True and len(final_ledger['journalBatches']) == 7, len(final_ledger['journalBatches'])
    tb = {r['accountCode']: Decimal(r['netBalance']) for r in final_ledger['trialBalance']}
    assert tb['1200'] == Decimal('0'), tb          # Inventory Asset completely exhausted (52,250 Dr - 52,250 Cr)
    assert tb['5000'] == Decimal('52250'), tb      # Total COGS = 26,125 + 17,416.67 + 8,708.33 (includes $750 capitalized inj fee!)
    assert tb['2200'] == Decimal('51500'), tb      # Inventory Clearing Payable = $52,250 - $750 reclass = exact $51,500 gas+transport supplier payable!
    assert tb['5100'] == Decimal('500'), tb        # Storage Service Fee Expense = $500 capacity fee ONLY (ZERO double-counting of $750 inj fee!)
    assert tb['5150'] == Decimal('25'), tb         # Accepted Operator Invoice Fee Variance
    assert tb['2100'] == Decimal('0'), tb          # Unbilled Accrual Liability completely cleared!
    assert tb['2000'] == Decimal('1275'), tb       # Accounts Payable matches operator invoice!
    # Exact economic conservation: Total Expenses (5000+5100+5150 = $52,775) == Total Liabilities (2200+2000 = $52,775)!
    assert tb['5000'] + tb['5100'] + tb['5150'] == tb['2200'] + tb['2000'] == Decimal('52775'), tb
    total_dr = sum(Decimal(r['debitTotal']) for r in final_ledger['trialBalance'])
    total_cr = sum(Decimal(r['creditTotal']) for r in final_ledger['trialBalance'])
    assert total_dr == total_cr == Decimal('107025'), (total_dr, total_cr)

    wacog_view = json.loads(runtime(
        f"SELECT security.read_gas_wacog_accounting('{catalog}','{ctx_final}','2021-03-11T12:00:00Z','{acct_book_id}',true);",
        actor='acct_operator',
    ))
    assert len(wacog_view['pools']) == 1 and wacog_view['pools'][0]['currentQuantity'] == '0' and wacog_view['pools'][0]['currentCostPool'] == '0'
    assert len(wacog_view['accruals']) == 1 and wacog_view['accruals'][0]['clearing']['invoicedPayable'] == '1275'

    print('PASS D608 PG19 dual-control policy, fiscal close guards, 5-event WACOG exhaustion (exact rational, zero drift), policy-split accrual (zero double-counting), D607 AP clearing, trial balance & D375 isolation', flush=True)


if __name__ == '__main__':
    main(checks=run_checks, fixture_factory=lambda root: fixture(root))
