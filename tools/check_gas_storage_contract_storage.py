#!/usr/bin/env python3
"""Independent native gas storage contract booking, plan revision and position-read checks."""
from copy import deepcopy
from uuid import uuid4
from storage_facility_fixture import commercial_storage_profile
import json
from check_reference_editing import main
from check_workspace_as_of import read_trading_workspace
from preview_fixture import fixture,identity,trading_fixture,trade_booking

BOOKED_AT,LATER='2020-12-15T16:00:00Z','2020-12-16T16:00:00Z'
# February 2021 on the synthetic curves: the third contract of a month is local gas.
GAS=identity('5',8)


def gas_day(day):
    return dict(gasDay=f'2021-02-0{day}',startsAt=f'2021-02-0{day}T00:00:00.000000Z',endsAt=f'2021-02-0{day+1}T00:00:00.000000Z',
        paymentAt='2021-03-20T00:00:00.000000Z',injectionContractId=GAS,withdrawalContractId=GAS)


def run_checks(query,manifest):
    catalog=manifest['catalogId']
    def runtime(sql,actor='trader'):
        token=query("SET SESSION AUTHORIZATION preview_authenticator;SELECT security.issue_context("
            f"'https://preview.invalid','{actor}','human_interactive','{manifest['tenantId']}','{manifest['workspaceId']}',NULL,'preview_runtime',120);")
        return query('\\set VERBOSITY verbose\nBEGIN;SET LOCAL SESSION AUTHORIZATION preview_runtime;'+f"SELECT security.use_context('{token}');"+sql+'COMMIT;')
    def reject(sql,code,actor='trader'):
        try:runtime(sql,actor)
        except RuntimeError as error:
            assert code in str(error),str(error)
        else:raise AssertionError('Accepted an invalid native gas storage operation: expected '+code)
    literal=lambda value:json.dumps(value).replace("'","''")
    def book(body,prepared):
        return f"SELECT security.book_gas_storage('{catalog}','{literal(body)}'::jsonb,'{literal(prepared)}'::jsonb,'{BOOKED_AT}');"
    record=lambda body,at=BOOKED_AT:f"SELECT security.record_gas_storage_plan('{catalog}','{literal(body)}'::jsonb,'{at}');"
    counts=lambda:query("SELECT concat_ws('/',(SELECT count(*) FROM trading.trades),(SELECT count(*) FROM trading.gas_storage_contracts),(SELECT count(*) FROM trading.gas_storage_ratchets),"
        "(SELECT count(*) FROM trading.gas_storage_days),(SELECT count(*) FROM trading.gas_storage_plans),(SELECT count(*) FROM trading.gas_storage_plan_days),"
        "(SELECT count(*) FROM trading.gas_storage_requests));")

    reject(f"SELECT security.gas_storage_request_status('{catalog}','{uuid4()}');",'42501','viewer')
    query(trading_fixture(catalog))
    assert (
        query(
            "SELECT assistant.is_prompt_scope('blotter_new_gas_storage')"
            " AND assistant.is_prompt_scope('blotter_new_heat_rate_call');"
        )
        == "t"
    )
    assert runtime(f"SELECT security.gas_storage_request_status('{catalog}','{uuid4()}');") in ('','null')
    for table in ('gas_storage_contracts','gas_storage_ratchets','gas_storage_days','gas_storage_plans'):
        reject(f'SELECT count(*) FROM trading.{table};','permission denied')
    print('PASS gas storage storage: receipts need trade authority and the retained tables are closed to the runtime role',flush=True)

    band=lambda lower,upper,injection,withdrawal:dict(lower=lower,upper=upper,maximumDailyInjection=injection,maximumDailyWithdrawal=withdrawal)
    terms=dict(facilityProfileId=commercial_storage_profile(query,manifest),definitionRevisionId=manifest['revisionId'],referenceCatalogId=manifest['referenceCatalogId'],referenceRevisionId=manifest['referenceRevisionId'],
        quantity='test_gas_quantity',injectionCurve='local_gas',withdrawalCurve='local_gas',minimumInventory='0',maximumInventory='100000',
        ratchets=[band('0','30000','2000','500'),band('30000','70000','1500','1000'),band('70000','100000','1000','1500')],
        injectionFuel='0.01',withdrawalFuel='0',ratchetBasis='gas_day_opening_inventory_band_v1',flowPolicy='single_direction_per_gas_day_v1',
        fuelBasis='in_kind_fuel_at_storage_point_v1',openingInventory='29000',terminalMinimum='0',terminalMaximum='100000',
        injectionCharge='0.02',withdrawalCharge='0.03',monthlyCapacityCharge='0.005',termFrom='2021-02-01',termTo='2021-02-04',clock='test_utc',dayStartMinute=0,
        paymentRule=dict(frequency='monthly',rule='days_after_period_end',days=20,dayOfMonth=None,dayBasis='calendar_days',shortMonth=None,
            adjustment='unadjusted',calendar=None,implementation='monthly_payment_date_rules_v1'))
    body=dict(operationId=str(uuid4()),convention='gas_storage_trade_v1',bookId='d1000000-0000-0000-0000-000000000001',**trade_booking(),
        reason='Synthetic storage contract',terms=terms)
    prepared=dict(instrumentId=str(uuid4()),days=[gas_day(1),gas_day(2),gas_day(3)])
    before=counts()
    def refuse(code,change,target='body'):
        changed_body,changed_prepared=deepcopy(body),deepcopy(prepared)
        change(changed_body if target=='body' else changed_prepared)
        reject(book(changed_body,changed_prepared),code)
        assert counts()==before,'A refused booking left facts behind: '+code
    refuse('gas_storage_input',lambda b:b.update(defaultPlan='idle'))
    refuse('gas_storage_input',lambda b:b.update(convention='another_trade_v1'))
    refuse('gas_storage_input',lambda b:b['terms'].update(maximumInventory=100000))
    refuse('gas_storage_input',lambda b:b['terms'].pop('withdrawalFuel'))
    refuse('gas_storage_input',lambda b:b['terms'].update(ratchets=[]))
    refuse('gas_storage_input',lambda b:b['terms']['ratchets'][0].update(interpolation='linear'))
    refuse('gas_storage_input',lambda b:b['terms'].update(dayStartMinute=1440))
    refuse('gas_storage_input',lambda b:b['terms'].update(injectionCharge='1e3'))
    refuse('gas_storage_input',lambda b:b['terms'].update(openingInventory='29000.1234567890123456789'))
    refuse('gas_storage_input',lambda b:b.update(reason=' '))
    print('PASS gas storage storage: an open, mistyped or incomplete command creates nothing',flush=True)
    refuse('gas_storage_policy',lambda b:b['terms'].update(ratchetBasis='interpolated_v1'))
    refuse('gas_storage_policy',lambda b:b['terms'].update(flowPolicy='netted_v1'))
    refuse('gas_storage_policy',lambda b:b['terms'].update(fuelBasis='cash_fuel_v1'))
    refuse('gas_storage_terms',lambda b:b['terms'].update(openingInventory='100001'))
    refuse('gas_storage_terms',lambda b:b['terms'].update(terminalMinimum='5',terminalMaximum='4'))
    refuse('gas_storage_terms',lambda b:b['terms'].update(injectionFuel='1'))
    refuse('gas_storage_terms',lambda b:b['terms'].update(withdrawalCharge='-0.01'))
    refuse('gas_storage_terms',lambda b:b['terms'].update(termTo='2021-02-05'))
    refuse('gas_storage_terms',lambda b:b['terms'].update(withdrawalCurve='local_power'))
    refuse('gas_storage_terms',lambda b:b['terms'].update(injectionCurve='gas_basis',withdrawalCurve='gas_basis'))
    refuse('gas_storage_terms',lambda b:b['terms'].update(quantity='test_power_quantity'))
    refuse('gas_storage_terms',lambda b:b['terms'].update(clock='absent_clock'))
    refuse('gas_storage_ratchets',lambda b:b['terms']['ratchets'].pop(1))
    refuse('gas_storage_ratchets',lambda b:b['terms']['ratchets'].pop(2))
    refuse('gas_storage_ratchets',lambda b:b['terms']['ratchets'][0].update(lower='1000'))
    refuse('gas_storage_ratchets',lambda b:b['terms']['ratchets'][1].update(maximumDailyInjection='-1'))
    refuse('42501',lambda b:b['terms'].update(definitionRevisionId=str(uuid4())))
    print('PASS gas storage storage: unselected policies, incoherent capacity, uncovered ratchet bands and unknown reference terms refuse',flush=True)
    refuse('gas_storage_input',lambda p:p['days'][0].update(defaultPrice='0'),'prepared')
    refuse('gas_storage_day',lambda p:p['days'].reverse(),'prepared')
    refuse('gas_storage_day',lambda p:p['days'][1].update(startsAt='2021-02-02T10:00:00.000000Z',endsAt='2021-02-03T10:00:00.000000Z'),'prepared')
    refuse('gas_storage_day',lambda p:p['days'][2].update(endsAt='2021-02-04T12:00:00.000000Z'),'prepared')
    refuse('gas_storage_day',lambda p:p['days'][1].update(paymentAt='2021-03-21T00:00:00.000000Z'),'prepared')
    refuse('gas_storage_day',lambda p:p['days'][2].update(paymentAt='2021-02-03T00:00:00.000000Z'),'prepared')
    refuse('gas_storage_contract',lambda p:p['days'][0].update(injectionContractId=identity('5',13)),'prepared')
    refuse('gas_storage_contract',lambda p:p['days'][2].update(withdrawalContractId=identity('5',10)),'prepared')
    started=deepcopy(body);started['terms'].update(termFrom='2020-12-15',termTo='2020-12-16')
    reject(book(started,dict(prepared,days=[dict(gas_day(1),gasDay='2020-12-15',startsAt='2020-12-15T00:00:00.000000Z',endsAt='2020-12-16T00:00:00.000000Z')])),'gas_storage_day')
    print('PASS gas storage storage: gas days must be the whole term in order, contiguous, ahead of booking, paid once per month and on the delivering contracts',flush=True)

    reject(book(body,prepared),'42501','viewer')
    assert counts()==before
    first=json.loads(runtime(book(body,prepared)))
    assert first['changed'] is True and first['revision']==1 and first['instrumentId']==prepared['instrumentId'] and first['operationId']==body['operationId'],first
    booked=counts()
    assert json.loads(runtime(book(body,prepared)))==first and counts()==booked
    assert json.loads(runtime(f"SELECT security.gas_storage_request_status('{catalog}','{body['operationId']}');"))==first
    assert json.loads(runtime(f"SELECT security.gas_storage_request_replay('{catalog}','{literal(body)}'::jsonb);"))==first
    changed=deepcopy(body);changed['terms']['maximumInventory']='90000'
    reject(book(changed,prepared),'gas_storage_request_conflict')
    again=deepcopy(body);again.update(operationId=str(uuid4()),reason='Entered twice');again['terms'].update(injectionFuel='0.010',maximumInventory='100000.0')
    second=json.loads(runtime(book(again,dict(prepared,instrumentId=str(uuid4())))))
    assert second=={**first,'operationId':again['operationId'],'changed':False},second
    assert query('SELECT count(*) FROM trading.gas_storage_trade_revisions;')=='1'
    # A long exact amount is retained digit for digit, in the typed column as in the canonical terms.
    exact=deepcopy(body);exact.update(operationId=str(uuid4()));exact['terms'].update(maximumInventory='1234567890.123456789',terminalMaximum='1234567890.123456789')
    exact['terms']['ratchets'][2].update(upper='1234567890.123456789')
    precise=json.loads(runtime(book(exact,dict(prepared,instrumentId=str(uuid4())))))
    assert precise['changed'] is True and query(f"SELECT maximum_inventory::text FROM trading.gas_storage_contracts WHERE instrument_id='{precise['instrumentId']}';")=='1234567890.123456789'
    print('PASS gas storage storage: one booking retains the contract, a retried command returns its first outcome and the same fact is not booked twice',flush=True)

    flow=lambda day,injection,withdrawal:dict(gasDay=f'2021-02-0{day}',injection=injection,withdrawal=withdrawal)
    plan=dict(operationId=str(uuid4()),convention='gas_storage_plan_v1',tradeId=first['tradeId'],expectedRevision=0,reason='Synthetic desk plan',
        source=dict(kind='supplied',inventoryStep=None),days=[flow(1,'2000','0'),flow(2,'1500','0'),flow(3,'0','1000')])
    held=counts()
    def refuse_plan(code,change):
        changed_plan=deepcopy(plan);change(changed_plan)
        reject(record(changed_plan),code)
        assert counts()==held,'A refused plan left facts behind: '+code
    reject(record(plan),'42501','viewer')
    refuse_plan('gas_storage_input',lambda p:p.update(assumedIdle=True))
    refuse_plan('gas_storage_input',lambda p:p['days'][0].update(injection=2000))
    refuse_plan('gas_storage_input',lambda p:p['source'].update(kind='another_search_v1'))
    refuse_plan('gas_storage_input',lambda p:p['source'].update(inventoryStep='500'))
    refuse_plan('gas_storage_input',lambda p:p['source'].update(kind='gas_storage_inventory_lattice_search_v1'))
    refuse_plan('gas_storage_plan',lambda p:p['days'].pop())
    refuse_plan('gas_storage_plan',lambda p:p['days'].reverse())
    refuse_plan('gas_storage_plan',lambda p:p['days'][0].update(withdrawal='1'))
    refuse_plan('gas_storage_plan',lambda p:p['days'][1].update(injection='-1'))
    refuse_plan('gas_storage_plan_stale',lambda p:p.update(expectedRevision=1))
    refuse_plan('42501',lambda p:p.update(tradeId=str(uuid4())))
    recorded=json.loads(runtime(record(plan)))
    assert recorded['changed'] is True and recorded['revision']==1 and recorded['tradeId']==first['tradeId'],recorded
    assert json.loads(runtime(record(plan)))==recorded
    same=dict(deepcopy(plan),operationId=str(uuid4()),expectedRevision=7);same['days'][0].update(injection='2000.0')
    assert json.loads(runtime(record(same)))=={**recorded,'operationId':same['operationId'],'changed':False}
    revised=dict(deepcopy(plan),operationId=str(uuid4()),expectedRevision=1,source=dict(kind='gas_storage_inventory_lattice_search_v1',inventoryStep='990'),
        days=[flow(1,'1000','0'),flow(2,'0','0'),flow(3,'0','990')])
    reject(record(dict(revised,expectedRevision=0)),'gas_storage_plan_stale')
    reject(record(revised,'2020-12-14T16:00:00Z'),'42501')
    second_plan=json.loads(runtime(record(revised,LATER)))
    assert second_plan['changed'] is True and second_plan['revision']==2,second_plan
    old_fact=dict(deepcopy(plan),operationId=str(uuid4()),expectedRevision=2)
    assert json.loads(runtime(record(old_fact)))=={**recorded,'operationId':old_fact['operationId'],'changed':False}
    distinct=deepcopy(old_fact);distinct.update(operationId=str(uuid4()))
    distinct['days'][0]['injection']='1999'
    reject(record(distinct),'gas_storage_plan_time')
    # Once the first gas day has begun, its flows are measured: no plan is recorded over them.
    reject(record(dict(deepcopy(plan),operationId=str(uuid4()),expectedRevision=2),'2021-02-01T00:00:00Z'),'gas_storage_started')
    assert query('SELECT count(*) FROM trading.gas_storage_plans;')=='2' and query('SELECT count(*) FROM trading.gas_storage_plan_days;')=='6'
    print('PASS gas storage storage: a plan covers every gas day one way, replays its outcome, is not recorded twice and revises only from its expected head, never before it',flush=True)

    for statement in ("UPDATE trading.gas_storage_ratchets SET maximum_daily_injection=1e9","DELETE FROM trading.gas_storage_plan_days",
                      "UPDATE trading.gas_storage_contracts SET maximum_inventory=1e12","UPDATE trading.gas_storage_plans SET flows='[]'"):
        try:query(statement+';')
        except RuntimeError:pass
        else:raise AssertionError('A retained gas storage fact was rewritten: '+statement)
    def read(day,trades='NULL',actor='trader'):
        context=runtime(f"SELECT security.resolve_operation_context('{catalog}','{day}',NULL);")
        return json.loads(runtime(f"SELECT security.use_market_context('{catalog}','{context}');SELECT security.use_trading_context('{catalog}','{day}T23:59:59.999999Z');"
            f"SELECT security.read_gas_storage_positions('{catalog}',ARRAY[]::uuid[],ARRAY[]::uuid[],{trades});",actor))
    one=read('2020-12-15',f"ARRAY['{first['tradeId']}']::uuid[]")
    assert len(one)==1
    head,retained,bands,days,in_force=one[0]['head'],one[0]['terms'],one[0]['ratchets'],one[0]['days'],one[0]['plan']
    assert(head['quantity'],head['book_id'],head['reason'],head['instrument_id'],head['legal_entity'],head['counterparty'])==\
        ('1',body['bookId'],'Synthetic storage contract',prepared['instrumentId'],'Synthetic entity 1','Synthetic party 1'),head
    assert(retained['quantity_code'],retained['quote_code'],retained['currency_code'],retained['minimum_inventory'],retained['maximum_inventory'],retained['injection_fuel'],
        retained['withdrawal_fuel'],retained['opening_inventory'],retained['terminal_minimum'],retained['terminal_maximum'],retained['injection_charge'],
        retained['withdrawal_charge'],retained['monthly_capacity_charge'],retained['term_from'],retained['term_to'],retained['clock_code'],retained['day_start_minute'],
        retained['payment_rule']['days'],retained['projection_curves'])==\
        ('test_gas_quantity','test_gas_outright','usd','0','100000','0.01','0','29000','0','100000','0.02','0.03','0.005','2021-02-01','2021-02-04','test_utc',0,20,['local_gas']),retained
    assert bands==[dict(lower=lower,upper=upper,maximum_daily_injection=injection,maximum_daily_withdrawal=withdrawal) for lower,upper,injection,withdrawal in
        (('0','30000','2000','500'),('30000','70000','1500','1000'),('70000','100000','1000','1500'))],bands
    assert[(row['ordinal'],row['gas_day'],row['injection_contract_id'],row['withdrawal_contract_id']) for row in days]==[(n,f'2021-02-0{n+1}',GAS,GAS) for n in range(3)],days
    assert days[0]['starts_at'].startswith('2021-02-01T00:00:00') and days[2]['ends_at'].startswith('2021-02-04T00:00:00') and days[1]['payment_at'].startswith('2021-03-20T00:00:00'),days
    assert(in_force['revision'],in_force['source'],in_force['inventory_step'],in_force['flows'])==(1,'supplied',None,[['2000','0'],['1500','0'],['0','1000']]),in_force
    later=read('2020-12-16')[0]['plan']
    assert(later['revision'],later['source'],later['inventory_step'],later['flows'])==(2,'gas_storage_inventory_lattice_search_v1','990',[['1000','0'],['0','0'],['0','990']]),later
    try:runtime(f"SELECT security.read_gas_storage_positions('{catalog}',ARRAY[]::uuid[],ARRAY[]::uuid[],NULL);")
    except RuntimeError as error:assert 'knowledge_coverage' in str(error),str(error)
    else:raise AssertionError('Read gas storage positions without a selected knowledge context')
    assert read('2020-12-14')==[]
    selected_trade=f"SELECT security.read_gas_storage_positions('{catalog}',ARRAY[]::uuid[],ARRAY[]::uuid[],ARRAY['{first['tradeId']}']::uuid[]);"
    for day in ('2020-12-14','2020-12-15','2020-12-16'):
        expected=read(day,f"ARRAY['{first['tradeId']}']::uuid[]")
        assert read_trading_workspace(query,runtime,catalog,day+'T23:59:59.999999Z',selected_trade)==expected
    print('PASS gas storage storage: positions return the contract, ratchets, gas days and the plan in force under the selected context, and nothing before the booking instant',flush=True)

    correction=dict(deepcopy(plan),operationId=str(uuid4()),expectedRevision=2)
    correction['days'][0]['injection']='1900'
    assert json.loads(runtime(record(correction,LATER)))['revision']==3
    repeated=dict(deepcopy(revised),operationId=str(uuid4()),expectedRevision=3)
    receipt=json.loads(runtime(record(repeated,LATER)))
    assert receipt=={**second_plan,'operationId':repeated['operationId'],'changed':False},receipt
    assert json.loads(runtime(record(repeated,LATER)))==receipt
    assert query('SELECT count(*) FROM trading.gas_storage_plans;')=='3'
    active=read('2020-12-16')[0]['plan']
    assert active['revision']==3 and active['flows'][0]==['1900','0']
    print('PASS gas storage storage: re-recording a superseded plan returns its original revision and preserves the active plan',flush=True)

    # The storage statement has its own commercial balance. A capacity claim,
    # inventory plan or forecast cannot stand in for the reported quantities.
    query(
        "INSERT INTO security.role_permissions SELECT id,p FROM security.roles CROSS JOIN "
        "unnest(ARRAY['ReadGasOperations','RecordGasOperations'])p WHERE code='trader' ON CONFLICT DO NOTHING;"
    )
    assert query(
        "SELECT string_agg(permission, ',' ORDER BY permission) FROM security.role_permissions "
        "WHERE role_id=(SELECT id FROM security.roles WHERE code='gas_storage_settler');"
    ) == "PostGasStorageSettlements,ReadGasOperations,ReadMarketData,ReadTrades"
    trade = first["tradeId"]
    at = "2021-02-04T00:00:00Z"

    def activity(body: dict[str, object]) -> str:
        return f"SELECT security.record_gas_storage_activity('{catalog}','{literal(body)}'::jsonb);"

    def command(kind: str, **values: object) -> dict[str, object]:
        return dict(
            kind=kind,
            operationId=str(uuid4()),
            tradeId=trade,
            expectedRevision=0,
            evidence="Synthetic operator record",
            effectiveAt=at,
            **values,
        )

    def capture() -> str:
        return runtime(
            f"SELECT security.resolve_operation_context('{catalog}','2021-02-04',NULL);"
        )

    def ledger(context: str) -> dict:
        return json.loads(
            runtime(
                f"SELECT security.use_market_context('{catalog}','{context}');"
                f"SELECT security.use_trading_context('{catalog}','{at}');"
                f"SELECT security.read_gas_storage_activity('{catalog}','{trade}',NULL,NULL);"
            )
        )

    rows = [
        {
            "gasDay": "2021-02-01",
            "injection": "1000",
            "withdrawal": "0",
            "closing": "29990",
            "injectionPrice": "3",
            "withdrawalPrice": None,
        },
        {
            "gasDay": "2021-02-02",
            "injection": "0",
            "withdrawal": "500",
            "closing": "29490",
            "injectionPrice": None,
            "withdrawalPrice": "4",
        },
        {
            "gasDay": "2021-02-03",
            "injection": "0",
            "withdrawal": "0",
            "closing": "29490",
            "injectionPrice": None,
            "withdrawalPrice": None,
        },
    ]
    statement = {
        "convention": "gas_storage_all_in_statement_v1",
        "instrumentId": first["instrumentId"],
        "planId": active["plan_id"],
        "quantity": "test_gas_quantity",
        "currency": one[0]["terms"]["currency_code"],
        "opening": "29000",
        "days": rows,
    }
    original = command("actuals", statement=statement)
    empty_cut = capture()
    assert ledger(empty_cut)["actuals"] is None
    reject(activity(original), "42501", "viewer")
    reject(
        activity(dict(original, effectiveAt="2021-02-03T23:59:59Z")),
        "gas_storage_statement",
    )
    reject(
        activity(dict(original, statement=dict(statement, planId=str(uuid4())))),
        "gas_storage_actuals_stale",
    )
    reject(
        activity(dict(original, statement=dict(statement, days=rows[::-1]))),
        "gas_storage_statement",
    )
    reject(
        activity(
            dict(
                original,
                statement=dict(statement, days=[dict(rows[0], injection=1000)]),
            )
        ),
        "gas_storage_input",
    )
    reject(activity(dict(original, unexpected=True)), "gas_storage_input")
    accepted = json.loads(runtime(activity(original)))
    assert (
        accepted["changed"]
        and accepted["revision"] == 1
        and ledger(empty_cut)["actuals"] is None
    )
    assert json.loads(runtime(activity(original))) == accepted
    before_repeat = capture()
    duplicate = command("actuals", statement=dict(statement, opening="29000.00"))
    assert not json.loads(runtime(activity(duplicate)))["changed"]
    assert (
        runtime(
            f"SELECT security.use_market_context('{catalog}','{before_repeat}');"
            f"SELECT security.use_trading_context('{catalog}','{at}');"
            f"SELECT security.gas_storage_activity_status('{catalog}','{duplicate['operationId']}',NULL) IS NULL;"
        )
        == "t"
    )
    reject(
        activity(dict(original, evidence="different")), "gas_storage_request_conflict"
    )
    settle = command(
        "settlement",
        actualsId=accepted["id"],
        month="2021-02-01",
        currency=statement["currency"],
        convention="gas_storage_monthly_exact_v1",
        expectedNet="-1535",
    )
    reject(activity(settle), "42501")
    query(
        "INSERT INTO security.role_permissions SELECT id,'PostGasStorageSettlements' FROM security.roles WHERE code='trader';"
    )
    reject(activity(dict(settle, expectedNet="-1500")), "gas_storage_settlement_value")
    posted = json.loads(runtime(activity(settle)))
    assert posted["net"] == posted["change"] == "-1535" and posted["revision"] == 1
    assert json.loads(runtime(activity(settle))) == posted
    old = capture()
    assert ledger(old)["actuals"]["id"] == accepted["id"]
    correction = command(
        "actuals",
        statement=dict(
            statement, days=[dict(rows[0], injectionPrice="3.01"), *rows[1:]]
        ),
    )
    reject(activity(correction), "gas_storage_actuals_stale")
    corrected = json.loads(runtime(activity(dict(correction, expectedRevision=1))))
    assert ledger(capture())["settlements"][0]["requiresReview"]
    assert not ledger(old)["settlements"][0]["requiresReview"]
    adjustment = dict(
        settle, actualsId=corrected["id"], expectedNet="-1545", operationId=str(uuid4())
    )
    reject(activity(adjustment), "gas_storage_settlement_stale")
    revised = json.loads(runtime(activity(dict(adjustment, expectedRevision=1))))
    assert (
        revised["net"] == "-1545"
        and revised["change"] == "-10"
        and revised["revision"] == 2
    )
    assert not json.loads(runtime(activity(dict(settle, operationId=str(uuid4())))))[
        "changed"
    ]
    reject(
        activity(dict(settle, month="2021-02-02", operationId=str(uuid4()))),
        "gas_storage_input",
    )
    reject(
        activity(dict(settle, expectedNet="-1545", operationId=str(uuid4()))),
        "gas_storage_settlement_value",
    )
    assert ledger(old)["settlements"][0]["net"] == "-1535"
    assert ledger(capture())["settlements"][0]["net"] == "-1545"
    assert json.loads(runtime(activity(settle))) == posted
    assert not json.loads(
        runtime(activity(dict(original, operationId=str(uuid4()), expectedRevision=2)))
    )["changed"]
    assert ledger(capture())["actuals"]["id"] == corrected["id"]
    # A later publication may correct a pre-term plan. The comparison
    # must still use the plan against which the statement was captured.
    new_plan = dict(
        deepcopy(plan),
        operationId=str(uuid4()),
        expectedRevision=3,
        days=[flow(1, "1800", "0"), flow(2, "1500", "0"), flow(3, "0", "1000")],
    )
    assert json.loads(runtime(record(new_plan, LATER)))["revision"] == 4
    pinned = ledger(capture())["actuals"]["plan"]
    assert pinned["plan_id"] == active["plan_id"] and pinned["flows"] == active["flows"]
    assert not json.loads(runtime(activity(dict(original, operationId=str(uuid4())))))[
        "changed"
    ]
    for table in (
        "gas_storage_actuals",
        "gas_storage_actual_days",
        "gas_storage_settlements",
        "gas_storage_activity_requests",
    ):
        reject(f"SELECT count(*) FROM trading.{table};", "permission denied")
    print(
        "PASS storage actuals native, exact balances and cash corrections, idempotency, permissions and retained knowledge",
        flush=True,
    )

    # D601: Leased service-fee volumetric statement (no commodity prices) and monthly service-fee settlement.
    lease_body = dict(deepcopy(body), operationId=str(uuid4()), reason="Synthetic FSS lease storage contract")
    lease_body["terms"]["openingInventory"] = "28000"
    lease_prepared = dict(deepcopy(prepared), instrumentId=str(uuid4()))
    lease = json.loads(runtime(book(lease_body, lease_prepared)))
    assert lease["changed"] and lease["tradeId"] != first["tradeId"]
    lease_trade = lease["tradeId"]
    lease_plan_cmd = dict(
        deepcopy(plan),
        operationId=str(uuid4()),
        tradeId=lease_trade,
        expectedRevision=0,
    )
    lease_plan = json.loads(runtime(record(lease_plan_cmd)))
    lease_rows = [
        {"gasDay": "2021-02-01", "injection": "1000", "withdrawal": "0", "closing": "28990", "injectionPrice": None, "withdrawalPrice": None},
        {"gasDay": "2021-02-02", "injection": "0", "withdrawal": "500", "closing": "28490", "injectionPrice": None, "withdrawalPrice": None},
        {"gasDay": "2021-02-03", "injection": "0", "withdrawal": "0", "closing": "28490", "injectionPrice": None, "withdrawalPrice": None},
    ]
    lease_stmt = {
        "convention": "gas_storage_volume_statement_v1",
        "instrumentId": lease["instrumentId"],
        "planId": lease_plan["planId"],
        "quantity": "test_gas_quantity",
        "currency": statement["currency"],
        "opening": "28000",
        "days": lease_rows,
    }
    lease_cmd = lambda kind, expectedRevision=0, **kw: dict(
        kind=kind, operationId=str(uuid4()), tradeId=lease_trade,
        expectedRevision=expectedRevision, evidence="Synthetic operator volumetric statement", effectiveAt=at, **kw,
    )
    # Volumetric statements refuse commodity prices rather than silently discarding them.
    reject(
        activity(lease_cmd("actuals", statement=dict(lease_stmt, days=[dict(lease_rows[0], injectionPrice="3"), *lease_rows[1:]]))),
        "gas_storage_statement",
    )
    lease_act = json.loads(runtime(activity(lease_cmd("actuals", statement=lease_stmt))))
    assert lease_act["changed"] and lease_act["revision"] == 1
    # Fees: capacity = -100000*0.005 = -500, inj = -1000*0.02 = -20, wdr = -500*0.03 = -15 => net = -535 (commodity = 0).
    reject(
        activity(lease_cmd("settlement", actualsId=lease_act["id"], month="2021-02-01",
            currency=statement["currency"], convention="gas_storage_monthly_exact_v1", expectedNet="-535")),
        "gas_storage_settlement_convention",
    )
    reject(
        activity(lease_cmd("settlement", actualsId=lease_act["id"], month="2021-02-01",
            currency=statement["currency"], convention="gas_storage_monthly_service_fees_v1", expectedNet="-1535")),
        "gas_storage_settlement_value",
    )
    lease_settle_cmd = lease_cmd("settlement", actualsId=lease_act["id"], month="2021-02-01",
        currency=statement["currency"], convention="gas_storage_monthly_service_fees_v1", expectedNet="-535")
    lease_posted = json.loads(runtime(activity(lease_settle_cmd)))
    assert lease_posted["net"] == "-535" and lease_posted["change"] == "-535" and lease_posted["revision"] == 1
    assert json.loads(runtime(activity(lease_settle_cmd))) == lease_posted
    lease_snap = capture()
    lease_view = json.loads(runtime(
        f"SELECT security.use_market_context('{catalog}','{lease_snap}');"
        f"SELECT security.use_trading_context('{catalog}','{at}');"
        f"SELECT security.read_gas_storage_activity('{catalog}','{lease_trade}',NULL,NULL);"
    ))
    assert lease_view["settlements"][0]["commodity"] == "0" and lease_view["settlements"][0]["net"] == "-535"
    assert lease_view["settlements"][0]["convention"] == "gas_storage_monthly_service_fees_v1"
    # Volume correction on day 2: 500 -> 400 withdrawal (inside Band 1 max 500; closing 28590), wdr fee -12 => net -532, change +3.
    lease_corr_rows = [
        lease_rows[0],
        {"gasDay": "2021-02-02", "injection": "0", "withdrawal": "400", "closing": "28590", "injectionPrice": None, "withdrawalPrice": None},
        {"gasDay": "2021-02-03", "injection": "0", "withdrawal": "0", "closing": "28590", "injectionPrice": None, "withdrawalPrice": None},
    ]
    lease_act2 = json.loads(runtime(activity(lease_cmd("actuals", expectedRevision=1, statement=dict(lease_stmt, days=lease_corr_rows)))))
    assert lease_act2["changed"] and lease_act2["revision"] == 2
    # Contract-wide convention lock: cannot switch actuals from volumetric to bundled across revisions.
    reject(
        activity(lease_cmd("actuals", expectedRevision=2, statement=dict(lease_stmt,
            convention="gas_storage_all_in_statement_v1",
            days=[dict(lease_corr_rows[0], injectionPrice="3"), dict(lease_corr_rows[1], withdrawalPrice="4"), lease_corr_rows[2]]))),
        "gas_storage_settlement_convention",
    )
    # Cannot switch conventions across settlement revisions.
    reject(
        activity(lease_cmd("settlement", expectedRevision=1, actualsId=lease_act2["id"], month="2021-02-01",
            currency=statement["currency"], convention="gas_storage_monthly_exact_v1", expectedNet="-532")),
        "gas_storage_settlement_convention",
    )
    lease_adj = json.loads(runtime(activity(lease_cmd("settlement", expectedRevision=1, actualsId=lease_act2["id"], month="2021-02-01",
        currency=statement["currency"], convention="gas_storage_monthly_service_fees_v1", expectedNet="-532"))))
    assert lease_adj["net"] == "-532" and lease_adj["change"] == "3" and lease_adj["revision"] == 2
    # Bundled trade cannot settle under service-fee convention.
    reject(
        activity(dict(command("settlement", actualsId=corrected["id"], month="2021-02-01",
            currency=statement["currency"], convention="gas_storage_monthly_service_fees_v1", expectedNet="-535"), expectedRevision=2)),
        "gas_storage_settlement_convention",
    )
    print("PASS D601 native volumetric service-fee statements, fee-only monthly settlement, volume PPA deltas and convention locks", flush=True)

    # D602: In-term actuals-head reads (D375 cutoff isolation + worker ACLs) and explicit in-term plan revisions.
    acls = query(
        "SELECT p.proname||'|'||pg_get_userbyid(p.proowner)||'|'||p.prosecdef||'|'||"
        "coalesce(array_to_string(p.proconfig,','),'')||'|'||coalesce(array_to_string(p.proacl,','),'') "
        "FROM pg_proc p JOIN pg_namespace n ON n.oid=p.pronamespace "
        "WHERE n.nspname='security' AND p.proname IN('read_gas_storage_actuals_heads','record_gas_storage_plan') "
        "ORDER BY p.proname;"
    )
    acl_rows = {r.split("|")[0]: r.split("|") for r in acls.splitlines() if r.strip()}
    assert len(acl_rows) == 2, acl_rows
    heads_acl = acl_rows["read_gas_storage_actuals_heads"]
    assert heads_acl[1] == "openetrm_security_owner" and heads_acl[2] in ("t", "true") and "search_path=pg_catalog" in heads_acl[3], heads_acl
    assert "openetrm_risk_worker=X/openetrm_security_owner" in heads_acl[4] and "openetrm_runtime=X/openetrm_security_owner" in heads_acl[4], heads_acl
    plan_acl = acl_rows["record_gas_storage_plan"]
    assert plan_acl[1] == "openetrm_security_owner" and plan_acl[2] in ("t", "true") and "search_path=pg_catalog" in plan_acl[3], plan_acl
    assert "openetrm_runtime=X/openetrm_security_owner" in plan_acl[4] and "openetrm_risk_worker" not in plan_acl[4], plan_acl

    in_term_body = dict(deepcopy(body), operationId=str(uuid4()), reason="Synthetic in-term D602 contract")
    in_term_body["terms"]["openingInventory"] = "27000"
    in_term_prepared = dict(deepcopy(prepared), instrumentId=str(uuid4()))
    it_trade = json.loads(runtime(book(in_term_body, in_term_prepared)))
    assert it_trade["changed"] and it_trade["tradeId"] not in (first["tradeId"], lease_trade)
    it_tid, it_iid = it_trade["tradeId"], it_trade["instrumentId"]
    it_plan1_cmd = dict(deepcopy(plan), operationId=str(uuid4()), tradeId=it_tid, expectedRevision=0,
        days=[flow(1, "1000", "0"), flow(2, "0", "0"), flow(3, "0", "500")])
    it_plan1 = json.loads(runtime(record(it_plan1_cmd)))
    assert it_plan1["revision"] == 1

    # Pre-term rejects gas_storage_in_term_plan_v1 explicitly.
    it_in_term_plan = lambda days_list, expected_rev, actuals_id, eff: dict(
        operationId=str(uuid4()), convention="gas_storage_in_term_plan_v1", tradeId=it_tid,
        expectedRevision=expected_rev, reason="In-term rolling re-optimization",
        source=dict(kind="gas_storage_inventory_range_search_v2", inventoryStep="500"),
        days=days_list, actualsId=actuals_id,
    )
    reject(record(it_in_term_plan(it_plan1_cmd["days"], 1, None, LATER), LATER), "gas_storage_input")

    # Day 0 in progress (2021-02-01T12:00:00Z, completed_count=0): pre-term convention still refuses;
    # in-term convention rejects non-null actualsId, succeeds with actualsId=None.
    day0_at = "2021-02-01T12:00:00Z"
    reject(record(dict(deepcopy(it_plan1_cmd), operationId=str(uuid4()), expectedRevision=1), day0_at), "gas_storage_started")
    reject(record(it_in_term_plan(it_plan1_cmd["days"], 1, str(uuid4()), day0_at), day0_at), "gas_storage_actuals_stale")
    it_plan2_days = [flow(1, "1000", "0"), flow(2, "500", "0"), flow(3, "0", "500")]
    it_plan2 = json.loads(runtime(record(it_in_term_plan(it_plan2_days, 1, None, day0_at), day0_at)))
    assert it_plan2["changed"] is True and it_plan2["revision"] == 2 and it_plan2["actualRevision"] is None, it_plan2

    # Capture knowledge snapshot BEFORE recording Day 1 actuals (D375 isolation check).
    capture_on = lambda day: runtime(f"SELECT security.resolve_operation_context('{catalog}','{day}',NULL);")
    snap_before_act = capture_on("2021-02-02")
    day1_at = "2021-02-02T12:00:00Z"
    it_act1_stmt = {
        "convention": "gas_storage_volume_statement_v1",
        "instrumentId": it_iid,
        "planId": it_plan2["planId"],
        "quantity": "test_gas_quantity",
        "currency": statement["currency"],
        "opening": "27000",
        "days": [
            {"gasDay": "2021-02-01", "injection": "1500", "withdrawal": "0", "closing": "28485", "injectionPrice": None, "withdrawalPrice": None},
        ],
    }
    it_act1 = json.loads(runtime(activity(dict(
        kind="actuals", operationId=str(uuid4()), tradeId=it_tid, expectedRevision=0,
        evidence="Day 1 operator actuals", effectiveAt=day1_at, statement=it_act1_stmt,
    ))))
    assert it_act1["changed"] is True and it_act1["revision"] == 1
    snap_after_act = capture_on("2021-02-02")

    # D375: snap_before_act MUST NOT see Day 1 actuals; snap_after_act at day1_at sees Rev 1 cleanly.
    read_heads = lambda snap, as_of: json.loads(runtime(
        f"SELECT security.use_market_context('{catalog}','{snap}');"
        f"SELECT security.use_trading_context('{catalog}','{as_of}');"
        f"SELECT security.read_gas_storage_actuals_heads('{catalog}',ARRAY['{it_iid}']::uuid[]);"
    ))
    assert read_heads(snap_before_act, day1_at) == []
    assert read_heads(snap_after_act, "2021-02-02T11:59:59Z") == []
    heads_after = read_heads(snap_after_act, day1_at)
    assert len(heads_after) == 1 and heads_after[0]["actualsId"] == it_act1["id"] and heads_after[0]["revision"] == 1
    assert heads_after[0]["opening"] == "27000" and heads_after[0]["days"] == [
        {"ordinal": 0, "gasDay": "2021-02-01", "injection": "1500", "withdrawal": "0", "closing": "28485"}
    ], heads_after

    # Day 1 completed, Day 2 in progress (day1_at):
    # - missing actualsId refuses; unknown actualsId refuses; altering completed Day 1 refuses!
    it_plan3_days = [flow(1, "1500", "0"), flow(2, "0", "0"), flow(3, "0", "400")]
    reject(record(it_in_term_plan(it_plan3_days, 2, None, day1_at), day1_at), "gas_storage_actuals_missing")
    reject(record(it_in_term_plan(it_plan3_days, 2, str(uuid4()), day1_at), day1_at), "gas_storage_actuals_stale")
    altered_day1 = [flow(1, "1000", "0"), flow(2, "0", "0"), flow(3, "0", "400")]
    reject(record(it_in_term_plan(altered_day1, 2, it_act1["id"], day1_at), day1_at), "gas_storage_in_term_plan_breach")

    # Valid in-term plan rev 3 pinning Actuals Rev 1 succeeds, replays idempotently, and appears in read_gas_storage_positions.
    it_plan3_cmd = it_in_term_plan(it_plan3_days, 2, it_act1["id"], day1_at)
    it_plan3 = json.loads(runtime(record(it_plan3_cmd, day1_at)))
    assert it_plan3["changed"] is True and it_plan3["revision"] == 3 and it_plan3["actualRevision"] == 1, it_plan3
    assert json.loads(runtime(record(it_plan3_cmd, day1_at))) == it_plan3
    dup_plan3 = dict(deepcopy(it_plan3_cmd), operationId=str(uuid4()), expectedRevision=99)
    assert json.loads(runtime(record(dup_plan3, day1_at))) == {**it_plan3, "operationId": dup_plan3["operationId"], "changed": False}
    snap_plan3 = capture_on("2021-02-02")
    pos_plan3 = json.loads(runtime(
        f"SELECT security.use_market_context('{catalog}','{snap_plan3}');"
        f"SELECT security.use_trading_context('{catalog}','{day1_at}');"
        f"SELECT security.read_gas_storage_positions('{catalog}',ARRAY[]::uuid[],ARRAY[]::uuid[],ARRAY['{it_tid}']::uuid[]);"
    ))[0]["plan"]
    assert pos_plan3["revision"] == 3 and pos_plan3["actual_revision"] == 1, pos_plan3

    # Breached actuals rev 2 refuses in-term plan with gas_storage_actuals_breach; superseded rev 1 refuses with stale.
    bad_act2_stmt = dict(it_act1_stmt, planId=it_plan3["planId"], days=[
        {"gasDay": "2021-02-01", "injection": "1500", "withdrawal": "0", "closing": "28999", "injectionPrice": None, "withdrawalPrice": None},
    ])
    it_act2 = json.loads(runtime(activity(dict(
        kind="actuals", operationId=str(uuid4()), tradeId=it_tid, expectedRevision=1,
        evidence="Breached balance statement", effectiveAt="2021-02-02T13:00:00Z", statement=bad_act2_stmt,
    ))))
    reject(record(it_in_term_plan(it_plan3_days, 3, it_act2["id"], "2021-02-02T13:00:00Z"), "2021-02-02T13:00:00Z"), "gas_storage_actuals_breach")
    reject(record(it_in_term_plan([flow(1, "1500", "0"), flow(2, "0", "0"), flow(3, "0", "300")], 3, it_act1["id"], "2021-02-02T13:00:00Z"), "2021-02-02T13:00:00Z"), "gas_storage_actuals_stale")

    # Post-maturity refuses in-term plan with gas_storage_matured.
    reject(record(it_in_term_plan(it_plan3_days, 3, it_act1["id"], "2021-02-04T00:00:00Z"), "2021-02-04T00:00:00Z"), "gas_storage_matured")
    print("PASS D602 native actuals-head D375 reads, worker ACLs, in-term plan revisions, completed-day immutability and maturity guards", flush=True)


if __name__=='__main__':
    main(checks=run_checks,fixture_factory=lambda root:fixture(root))
