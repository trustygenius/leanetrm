#!/usr/bin/env python3
"""Independent native gas storage contract booking, plan revision and position-read checks."""
import json
import re
from collections.abc import Callable
from copy import deepcopy
from typing import Any
from uuid import uuid4

from check_reference_editing import main
from check_workspace_as_of import read_trading_workspace
from preview_fixture import fixture, identity, trade_booking, trading_fixture
from storage_facility_fixture import commercial_storage_profile

BOOKED_AT,LATER='2020-12-15T16:00:00Z','2020-12-16T16:00:00Z'
# February 2021 on the synthetic curves: the third contract of a month is local gas.
GAS=identity('5',8)


def gas_day(day):
    return dict(gasDay=f'2021-02-0{day}',startsAt=f'2021-02-0{day}T00:00:00.000000Z',endsAt=f'2021-02-0{day+1}T00:00:00.000000Z',
        paymentAt='2021-03-20T00:00:00.000000Z',injectionContractId=GAS,withdrawalContractId=GAS)


def run_checks(
    query: Callable[[str], str], manifest: dict, dotnet: str | None = None
) -> None:
    """Exercise synthetic bookings, ledger events and optionally managed valuation."""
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
    body: dict[str, Any] = dict(
        operationId=str(uuid4()),
        convention="gas_storage_trade_v1",
        bookId="d1000000-0000-0000-0000-000000000001",
        **trade_booking(),
        reason="Synthetic storage contract",
        terms=terms,
    )
    prepared: dict[str, Any] = {
        "instrumentId": str(uuid4()),
        "days": [gas_day(1), gas_day(2), gas_day(3)],
    }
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
    plan: dict[str, Any] = {
        "operationId": str(uuid4()),
        "convention": "gas_storage_plan_v1",
        "tradeId": first["tradeId"],
        "expectedRevision": 0,
        "reason": "Synthetic desk plan",
        "source": {"kind": "supplied", "inventoryStep": None},
        "days": [flow(1, "2000", "0"), flow(2, "1500", "0"), flow(3, "0", "1000")],
    }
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
    same: dict[str, Any] = dict(
        deepcopy(plan), operationId=str(uuid4()), expectedRevision=7
    )
    same["days"][0].update(injection="2000.0")
    assert json.loads(runtime(record(same)))=={**recorded,'operationId':same['operationId'],'changed':False}
    revised=dict(deepcopy(plan),operationId=str(uuid4()),expectedRevision=1,source=dict(kind='gas_storage_inventory_lattice_search_v1',inventoryStep='990'),
        days=[flow(1,'1000','0'),flow(2,'0','0'),flow(3,'0','990')])
    reject(record(dict(revised,expectedRevision=0)),'gas_storage_plan_stale')
    reject(record(revised,'2020-12-14T16:00:00Z'),'42501')
    second_plan=json.loads(runtime(record(revised,LATER)))
    assert second_plan['changed'] is True and second_plan['revision']==2,second_plan
    old_fact: dict[str, Any] = dict(
        deepcopy(plan), operationId=str(uuid4()), expectedRevision=2
    )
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

    correction: dict[str, Any] = dict(
        deepcopy(plan), operationId=str(uuid4()), expectedRevision=2
    )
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
    ) == (
        "PostGasStorageSettlements,ReadGasOperations,ReadGasOwnedHoldings,"
        "ReadMarketData,ReadPhysical,ReadRecInventory,ReadTrades"
    )
    assert query(
        "SELECT count(*) FROM security.role_grants g JOIN security.roles r ON r.id=g.role_id "
        "WHERE r.code='gas_storage_settler';"
    ) == "0", "Installing storage settlement must not assign the role to a principal."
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
    lease_body: dict[str, Any] = dict(
        deepcopy(body),
        operationId=str(uuid4()),
        reason="Synthetic service-fee storage contract",
    )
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
    future = "9999-01-01T00:00:00Z"
    reject(activity(dict(lease_cmd("actuals", statement=lease_stmt), effectiveAt=future)), "gas_storage_input")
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
    reject(activity(dict(lease_settle_cmd, effectiveAt=future)), "gas_storage_input")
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

    # D606: In-term actuals-head reads (D375 cutoff isolation + worker ACLs) and explicit in-term plan revisions.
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

    in_term_body: dict[str, Any] = dict(
        deepcopy(body),
        operationId=str(uuid4()),
        reason="Synthetic in-term D606 contract",
    )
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
    it_in_term_plan = lambda days_list, expected_rev, actuals_id, eff: {
        "operationId": str(uuid4()),
        "convention": "gas_storage_in_term_plan_v1",
        "tradeId": it_tid,
        "expectedRevision": expected_rev,
        "reason": "In-term rolling re-optimization",
        "source": {
            "kind": "gas_storage_inventory_range_search_v2",
            "inventoryStep": "500",
        },
        "days": days_list,
        "actualsId": actuals_id,
    }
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
    it_act1 = json.loads(
        runtime(
            activity(
                {
                    "kind": "actuals",
                    "operationId": str(uuid4()),
                    "tradeId": it_tid,
                    "expectedRevision": 0,
                    "evidence": "Day 1 operator actuals",
                    "effectiveAt": day1_at,
                    "statement": it_act1_stmt,
                }
            )
        )
    )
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
    # - missing actualsId refuses; unknown actualsId refuses; altering completed Day 1 refuses.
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
    it_act2 = json.loads(
        runtime(
            activity(
                {
                    "kind": "actuals",
                    "operationId": str(uuid4()),
                    "tradeId": it_tid,
                    "expectedRevision": 1,
                    "evidence": "Breached balance statement",
                    "effectiveAt": "2021-02-02T13:00:00Z",
                    "statement": bad_act2_stmt,
                }
            )
        )
    )
    reject(record(it_in_term_plan(it_plan3_days, 3, it_act2["id"], "2021-02-02T13:00:00Z"), "2021-02-02T13:00:00Z"), "gas_storage_actuals_breach")
    reject(record(it_in_term_plan([flow(1, "1500", "0"), flow(2, "0", "0"), flow(3, "0", "300")], 3, it_act1["id"], "2021-02-02T13:00:00Z"), "2021-02-02T13:00:00Z"), "gas_storage_actuals_stale")

    # Post-maturity refuses in-term plan with gas_storage_matured.
    reject(record(it_in_term_plan(it_plan3_days, 3, it_act1["id"], "2021-02-04T00:00:00Z"), "2021-02-04T00:00:00Z"), "gas_storage_matured")
    print("PASS D606 native actuals-head D375 reads, worker ACLs, in-term plan revisions, completed-day immutability and maturity guards", flush=True)

    # D604: Physical storage facility activity allocations, multi-contract conservation, own-trade isolation, and statement provenance.
    for table in (
        "gas_storage_facility_allocation_plans",
        "gas_storage_facility_allocations",
        "gas_storage_facility_allocation_requests",
        "gas_storage_actual_facility_sources",
    ):
        reject(f"SELECT count(*) FROM trading.{table};", "permission denied")

    d604_acls = query(
        "SELECT p.proname||'|'||pg_get_userbyid(p.proowner)||'|'||p.prosecdef||'|'||"
        "coalesce(array_to_string(p.proconfig,','),'')||'|'||coalesce(array_to_string(p.proacl,','),'') "
        "FROM pg_proc p JOIN pg_namespace n ON n.oid=p.pronamespace "
        "WHERE n.nspname='security' AND p.proname IN("
        "'record_gas_storage_facility_allocations','read_gas_storage_facility_allocations',"
        "'gas_storage_facility_allocation_status','read_trade_storage_facility_allocations') "
        "ORDER BY p.proname;"
    )
    d604_acl_rows = {r.split("|")[0]: r.split("|") for r in d604_acls.splitlines() if r.strip()}
    assert len(d604_acl_rows) == 4, d604_acl_rows
    for fn, row in d604_acl_rows.items():
        assert row[1] == "openetrm_security_owner" and row[2] in ("t", "true") and "search_path=pg_catalog" in row[3], (fn, row)
        assert "openetrm_runtime=X/openetrm_security_owner" in row[4] and "openetrm_risk_worker" not in row[4], (fn, row)

    # Provision RecordFacilityQuantities on trader and a gas_storage_settler actor (NO ReadFacilityQuantities!).
    query(
        "INSERT INTO security.role_permissions SELECT id,'RecordFacilityQuantities' "
        "FROM security.roles WHERE code='trader' ON CONFLICT DO NOTHING;"
    )
    settler_pid = str(uuid4())
    query(
        f"INSERT INTO security.principals VALUES ('{settler_pid}','human',true);"
        f"INSERT INTO security.identity_bindings VALUES ('https://preview.invalid','settler','{settler_pid}','human_interactive');"
        f"INSERT INTO security.workspace_memberships VALUES ('{manifest['tenantId']}','{manifest['workspaceId']}','{settler_pid}','settler','Synthetic settler',true,1);"
        f"INSERT INTO security.role_grants SELECT gen_random_uuid(),'{settler_pid}',id,'{manifest['tenantId']}','{manifest['workspaceId']}',"
        "CURRENT_TIMESTAMP-INTERVAL '1 day',CURRENT_TIMESTAMP+INTERVAL '1 day',false FROM security.roles WHERE code='gas_storage_settler';"
    )

    # Fetch the shared physical facility, version, and injection port backing commercial_storage_profile.
    fac_meta = json.loads(query(
        "SELECT jsonb_build_object('facilityId',v.facility_id,'versionId',v.id,'injectPortId',p.injection_port,'withdrawPortId',p.withdrawal_port) "
        "FROM desk.facility_profiles p JOIN trading.storage_facility_versions v ON(v.catalog_id,v.id)=(p.catalog_id,p.storage_version) "
        f"WHERE p.catalog_id='{catalog}' AND p.code='contract_regression' ORDER BY p.revision DESC LIMIT 1;"
    ))
    fac_id = fac_meta["facilityId"]
    fac_ver_id = fac_meta["versionId"]
    fac_inj_port = fac_meta["injectPortId"]

    # Create a second independent physical storage facility & profile to test unlinked-facility refusal.
    other_fac_id, other_ip, other_op = str(uuid4()), str(uuid4()), str(uuid4())
    # Use a distinct facility_code from ref_data.commodity_locations (point_a) for facility 2.
    other_loc = json.loads(query(
        "SELECT to_jsonb(p) FROM ref_data.gas_delivery_conventions p "
        f"WHERE(p.catalog_id,p.revision_id)=('{manifest['referenceCatalogId']}','{manifest['referenceRevisionId']}') "
        "AND p.point_code='synthetic_gas_point_a' LIMIT 1;"
    ))
    other_ctx = capture_on("2020-12-01")
    other_phys = {
        "kind": "define",
        "facilityId": other_fac_id,
        "expectedStateVersion": 0,
        "expectedPreviousId": None,
        "referenceCatalogId": other_loc["catalog_id"],
        "referenceRevisionId": other_loc["revision_id"],
        "facilityCode": other_loc["point_code"],
        "commodity": other_loc["product_code"],
        "quantity": "test_gas_quantity",
        "clock": "test_utc",
        "minimum": "0",
        "maximum": "2000000000",
        "implementation": "storage_total_physical_step_ratchets_v1",
        "inventoryBasis": "total_physical_inventory_v1",
        "rateBasis": "native_quantity_per_elapsed_hour_v1",
        "simultaneousFlow": "separate_injection_withdrawal_v1",
        "lossTreatment": "no_loss_v1",
        "ports": [
            {
                "portId": other_ip,
                "pipeline": other_loc["pipeline_code"],
                "zone": other_loc["zone_code"],
                "point": other_loc["point_code"],
                "product": other_loc["product_code"],
                "direction": "inject",
                "contractDirection": 1,
            },
            {
                "portId": other_op,
                "pipeline": other_loc["pipeline_code"],
                "zone": other_loc["zone_code"],
                "point": other_loc["point_code"],
                "product": other_loc["product_code"],
                "direction": "withdraw",
                "contractDirection": -1,
            },
        ],
        "ratchets": [
            {
                "lower": "0",
                "upper": "2000000000",
                "injectionPerHour": "100",
                "withdrawalPerHour": "100",
            }
        ],
        "evidence": "Second synthetic cavern for D604 isolation check",
    }
    other_ver = json.loads(runtime(
        f"SELECT security.record_storage_facility('{catalog}','{uuid4()}','{literal(other_phys)}'::jsonb,'2020-12-01',NULL,'{other_ctx}');"
    ))["versionId"]
    other_prof = json.loads(
        runtime(
            f"SELECT desk.save_profile('{catalog}','{uuid4()}','{literal({'kind': 'storage', 'name': 'Second cavern', 'code': 'second_cavern', 'expectedRevision': 0, 'definitionRevisionId': manifest['revisionId'], 'storageVersionId': other_ver, 'injectionPortId': other_ip, 'withdrawalPortId': other_op, 'effectiveAt': '2020-12-01T00:00:00Z', 'ratchets': [{'lower': '0', 'upper': '2000000000', 'maximumDailyInjection': '2000', 'maximumDailyWithdrawal': '1500'}]})}'::jsonb);"
        )
    )["id"]

    # Book 2 contracts on fac_id (fac_trade_a, fac_trade_b) and 1 contract on other_fac_id (other_trade).
    def book_with_plan(
        opening_inv: str, profile_id: str | None = None, label: str = "D604 contract"
    ) -> tuple[str, str, str]:
        b: dict[str, Any] = dict(deepcopy(body), operationId=str(uuid4()), reason=label)
        b["terms"]["openingInventory"] = opening_inv
        if profile_id is not None:
            b["terms"]["facilityProfileId"] = profile_id
        p = dict(deepcopy(prepared), instrumentId=str(uuid4()))
        res = json.loads(runtime(book(b, p)))
        assert res["changed"], res
        pl_cmd = dict(deepcopy(plan), operationId=str(uuid4()), tradeId=res["tradeId"], expectedRevision=0,
            days=[flow(1, "1800", "0"), flow(2, "0", "0"), flow(3, "0", "500")])
        pl = json.loads(runtime(record(pl_cmd)))
        return res["tradeId"], res["instrumentId"], pl["planId"]

    fac_trade_a, fac_inst_a, fac_plan_a = book_with_plan("26000", label="D604 Contract A")
    fac_trade_b, fac_inst_b, fac_plan_b = book_with_plan("25000", label="D604 Contract B")
    # For other_trade, note synthetic_gas_point_a uses local_gas too or check its assignment curve:
    other_assign_curve = query(
        f"SELECT curve_code FROM market_data.gas_valuation_assignments "
        f"WHERE catalog_id='{catalog}' AND revision_id='{manifest['revisionId']}' "
        f"AND point_code='synthetic_gas_point_a' AND setup_id IS NOT DISTINCT FROM security.current_gas_setup('{catalog}','{manifest['revisionId']}') LIMIT 1;"
    ).strip()
    other_body: dict[str, Any] = dict(
        deepcopy(body), operationId=str(uuid4()), reason="D604 Other Cavern Contract"
    )
    other_body["terms"].update(facilityProfileId=other_prof, openingInventory="24000",
        injectionCurve=other_assign_curve, withdrawalCurve=other_assign_curve)
    other_contract_id = query(
        f"SELECT contract_id FROM market_data.curve_members cm JOIN market_data.contracts c "
        f"ON(c.catalog_id,c.revision_id,c.id)=(cm.catalog_id,cm.revision_id,cm.contract_id) "
        f"WHERE(cm.catalog_id,cm.revision_id,cm.curve_code)=('{catalog}','{manifest['revisionId']}','{other_assign_curve}') "
        f"AND c.delivery_from<='2021-02-01' AND c.delivery_to>'2021-02-03' LIMIT 1;"
    ).strip()
    other_prepared = {
        "instrumentId": str(uuid4()),
        "days": [
            dict(
                gas_day(d),
                injectionContractId=other_contract_id,
                withdrawalContractId=other_contract_id,
            )
            for d in (1, 2, 3)
        ],
    }
    other_trade = json.loads(runtime(book(other_body, other_prepared)))["tradeId"]

    # Record two physical storage facility injection movements on 2021-02-01 (act1=2500, act2=500).
    fac_ctx = capture_on("2021-02-01")
    fac_state_ver = int(json.loads(runtime(
        f"SELECT security.use_market_context('{catalog}','{fac_ctx}');"
        f"SELECT security.use_trading_context('{catalog}','2021-02-01T12:00:00Z');"
        f"SELECT security.read_storage_facility('{catalog}','{fac_id}')::text;"
    ))["stateVersion"])
    act1_body = {
        "kind": "activity",
        "facilityId": fac_id,
        "expectedStateVersion": fac_state_ver,
        "businessKey": "d604-inj-am",
        "expectedPreviousId": None,
        "versionId": fac_ver_id,
        "portId": fac_inj_port,
        "from_": "2021-02-01T02:00:00Z",
        "through": "2021-02-01T10:00:00Z",
        "direction": "inject",
        "quantity": "2500",
        "sourceRevisionId": None,
        "evidence": "Morning cavern injection",
    }
    act1_body["from"] = act1_body.pop("from_")
    act1 = json.loads(runtime(
        f"SELECT security.record_storage_facility('{catalog}','{uuid4()}','{literal(act1_body)}'::jsonb,'2021-02-01T12:00:00Z',NULL,'{fac_ctx}');"
    ))
    fac_ctx2 = capture_on("2021-02-01")
    fac_state_ver2 = int(json.loads(runtime(
        f"SELECT security.use_market_context('{catalog}','{fac_ctx2}');"
        f"SELECT security.use_trading_context('{catalog}','2021-02-01T19:00:00Z');"
        f"SELECT security.read_storage_facility('{catalog}','{fac_id}')::text;"
    ))["stateVersion"])
    act2_body = dict(
        kind="activity", facilityId=fac_id, expectedStateVersion=fac_state_ver2,
        businessKey="d604-inj-pm", expectedPreviousId=None, versionId=fac_ver_id, portId=fac_inj_port,
        **{"from": "2021-02-01T14:00:00Z"}, through="2021-02-01T18:00:00Z",
        direction="inject", quantity="500", sourceRevisionId=None, evidence="Afternoon cavern injection",
    )
    act2 = json.loads(runtime(
        f"SELECT security.record_storage_facility('{catalog}','{uuid4()}','{literal(act2_body)}'::jsonb,'2021-02-01T19:00:00Z',NULL,'{fac_ctx2}');"
    ))

    alloc_record = lambda b: f"SELECT security.record_gas_storage_facility_allocations('{catalog}','{literal(b)}'::jsonb);"
    alloc_cmd = lambda act_id, allocs, expected=0, eff="2021-02-02T01:00:00Z": {
        "operationId": str(uuid4()),
        "facilityId": fac_id,
        "activityId": act_id,
        "expectedRevision": expected,
        "effectiveAt": eff,
        "evidence": "Cavern meter split",
        "allocations": allocs,
    }

    # Authority and validation refusals.
    snap_before_alloc = capture_on("2021-02-02")
    reject(
        alloc_record(
            alloc_cmd(
                act1["revisionId"],
                [{"tradeId": fac_trade_a, "gasDay": "2021-02-01", "quantity": "1500"}],
            )
        ),
        "42501",
        "viewer",
    )
    reject(
        alloc_record(
            alloc_cmd(
                act1["revisionId"],
                [{"tradeId": fac_trade_a, "gasDay": "2021-02-01", "quantity": "1500"}],
            )
        ),
        "42501",
        "settler",
    )
    # Conservation violation: 1600 + 1000 = 2600 > 2500 measured.
    reject(
        alloc_record(
            alloc_cmd(
                act1["revisionId"],
                [
                    {
                        "tradeId": fac_trade_a,
                        "gasDay": "2021-02-01",
                        "quantity": "1600",
                    },
                    {
                        "tradeId": fac_trade_b,
                        "gasDay": "2021-02-01",
                        "quantity": "1000",
                    },
                ],
            )
        ),
        "gas_storage_facility_conservation",
    )
    # Unlinked/other-facility contract refused.
    reject(
        alloc_record(
            alloc_cmd(
                act1["revisionId"],
                [
                    {"tradeId": other_trade, "gasDay": "2021-02-01", "quantity": "500"},
                ],
            )
        ),
        "gas_storage_facility_link",
    )
    # Out-of-window gas day refused (act1 is on 2021-02-01, not 2021-02-02).
    reject(
        alloc_record(
            alloc_cmd(
                act1["revisionId"],
                [
                    {"tradeId": fac_trade_a, "gasDay": "2021-02-02", "quantity": "500"},
                ],
            )
        ),
        "gas_storage_facility_window",
    )
    # Zero / duplicate refused.
    reject(
        alloc_record(
            alloc_cmd(
                act1["revisionId"],
                [
                    {"tradeId": fac_trade_a, "gasDay": "2021-02-01", "quantity": "0"},
                ],
            )
        ),
        "gas_storage_input",
    )
    reject(
        alloc_record(
            alloc_cmd(
                act1["revisionId"],
                [
                    {"tradeId": fac_trade_a, "gasDay": "2021-02-01", "quantity": "500"},
                    {"tradeId": fac_trade_a, "gasDay": "2021-02-01", "quantity": "200"},
                ],
            )
        ),
        "gas_storage_input",
    )
    # Future effectiveAt beyond clock_timestamp() is refused cleanly.
    reject(
        alloc_record(
            alloc_cmd(
                act1["revisionId"],
                [
                    {
                        "tradeId": fac_trade_a,
                        "gasDay": "2021-02-01",
                        "quantity": "1500",
                    },
                ],
                eff="2099-01-01T00:00:00Z",
            )
        ),
        "gas_storage_input",
    )
    # Historical write context refused.
    reject(
        f"SELECT security.use_market_context('{catalog}','{snap_before_alloc}');"
        f"SELECT security.use_trading_context('{catalog}','2021-02-02T01:00:00Z');"
        + alloc_record(
            alloc_cmd(
                act1["revisionId"],
                [{"tradeId": fac_trade_a, "gasDay": "2021-02-01", "quantity": "1500"}],
            )
        ),
        "historical_read_only",
    )

    # Record valid multi-contract allocation on act1 (1500 + 800 = 2300 <= 2500, 200 unallocated) + D238 replay & same-fact.
    plan1_cmd = alloc_cmd(
        act1["revisionId"],
        [
            {"tradeId": fac_trade_a, "gasDay": "2021-02-01", "quantity": "1500"},
            {"tradeId": fac_trade_b, "gasDay": "2021-02-01", "quantity": "800"},
        ],
    )
    plan1_res = json.loads(runtime(alloc_record(plan1_cmd)))
    assert plan1_res["changed"] is True and plan1_res["revision"] == 1 and plan1_res["measured"] == "2500"
    assert plan1_res["allocated"] == "2300" and plan1_res["unallocated"] == "200", plan1_res
    assert json.loads(runtime(alloc_record(plan1_cmd))) == plan1_res
    reject(alloc_record(dict(plan1_cmd, evidence="Altered evidence")), "gas_storage_request_conflict")
    same_fact_cmd: dict[str, Any] = dict(
        deepcopy(plan1_cmd), operationId=str(uuid4()), expectedRevision=9
    )
    same_fact_cmd["allocations"][0]["quantity"] = "1500.00"
    same_fact_res = json.loads(runtime(alloc_record(same_fact_cmd)))
    assert same_fact_res == {**plan1_res, "operationId": same_fact_cmd["operationId"], "changed": False}, same_fact_res

    # Record second window allocation on act2 (300 to fac_trade_a).
    plan2_res = json.loads(
        runtime(
            alloc_record(
                alloc_cmd(
                    act2["revisionId"],
                    [
                        {
                            "tradeId": fac_trade_a,
                            "gasDay": "2021-02-01",
                            "quantity": "300",
                        },
                    ],
                )
            )
        )
    )
    assert plan2_res["changed"] is True and plan2_res["allocated"] == "300" and plan2_res["unallocated"] == "200"

    # D375 cutoff isolation + own-trade isolation (settler has NO ReadFacilityQuantities!).
    snap_after_alloc = capture_on("2021-02-02")
    read_fac_alloc = lambda snap, actor="trader": json.loads(runtime(
        f"SELECT security.use_market_context('{catalog}','{snap}');"
        f"SELECT security.use_trading_context('{catalog}','2021-02-02T01:00:00Z');"
        f"SELECT security.read_gas_storage_facility_allocations('{catalog}','{fac_id}',NULL);",
        actor,
    ))
    read_trade_alloc = lambda snap, tid, actor="trader": json.loads(runtime(
        f"SELECT security.use_market_context('{catalog}','{snap}');"
        f"SELECT security.use_trading_context('{catalog}','2021-02-02T01:00:00Z');"
        f"SELECT security.read_trade_storage_facility_allocations('{catalog}','{tid}');",
        actor,
    ))
    before_view = read_fac_alloc(snap_before_alloc)
    assert all(a["planId"] is None and a["allocated"] == "0" for a in before_view["activities"]), before_view
    assert read_trade_alloc(snap_before_alloc, fac_trade_a)["allocations"] == []

    after_view = read_fac_alloc(snap_after_alloc)
    (am_view,) = (
        a for a in after_view["activities"] if a["activityBusinessKey"] == "d604-inj-am"
    )
    assert (am_view["measured"], am_view["allocated"], am_view["unallocated"], am_view["exceedsMeasured"], am_view["reconciliationRequired"]) == (
        "2500", "2300", "200", False, False
    ), am_view

    # Own-trade isolation: settler CANNOT read facility pool, CAN read own trade slices with ZERO pool/counterparty leak.
    reject(
        f"SELECT security.use_market_context('{catalog}','{snap_after_alloc}');"
        f"SELECT security.use_trading_context('{catalog}','2021-02-02T01:00:00Z');"
        f"SELECT security.read_gas_storage_facility_allocations('{catalog}','{fac_id}',NULL);",
        "42501",
        "settler",
    )
    settler_trade_a = read_trade_alloc(snap_after_alloc, fac_trade_a, "settler")
    assert settler_trade_a["linked"] is True and len(settler_trade_a["allocations"]) == 2, settler_trade_a
    serialized_settler = json.dumps(settler_trade_a)
    assert fac_trade_b not in serialized_settler and "measured" not in serialized_settler and "unallocated" not in serialized_settler, settler_trade_a
    assert [a["quantity"] for a in settler_trade_a["allocations"]] == ["1500", "300"]

    # Statement adoption with exact facilityAllocationPlanIds provenance.
    adopt_stmt = lambda inj, pids, closing="27782": {
        "convention": "gas_storage_volume_statement_v1",
        "instrumentId": fac_inst_a,
        "planId": fac_plan_a,
        "quantity": "test_gas_quantity",
        "currency": statement["currency"],
        "opening": "26000",
        "days": [
            {
                "gasDay": "2021-02-01",
                "injection": inj,
                "withdrawal": "0",
                "closing": closing,
                "injectionPrice": None,
                "withdrawalPrice": None,
                "facilityAllocationPlanIds": pids,
            }
        ],
    }
    adopt_cmd = lambda stmt, expected=0, eff="2021-02-02T02:00:00Z": {
        "kind": "actuals",
        "operationId": str(uuid4()),
        "tradeId": fac_trade_a,
        "expectedRevision": expected,
        "evidence": "Adopted from facility allocations",
        "effectiveAt": eff,
        "statement": stmt,
    }
    # Tampered quantity (1799 != 1500 + 300) refused.
    reject(activity(adopt_cmd(adopt_stmt("1799", [plan1_res["planId"], plan2_res["planId"]]))), "gas_storage_facility_adoption")
    # Unknown plan ID refused.
    reject(activity(adopt_cmd(adopt_stmt("1800", [str(uuid4())]))), "gas_storage_facility_adoption")
    # Duplicate plan ID refused.
    reject(activity(adopt_cmd(adopt_stmt("1500", [plan1_res["planId"], plan1_res["planId"]]))), "gas_storage_input")

    # Valid adoption with unsorted plan IDs records provenance canonically sorted and replays D238 same-fact.
    adopted_act = json.loads(runtime(activity(adopt_cmd(adopt_stmt("1800", [plan2_res["planId"], plan1_res["planId"]])))))
    assert adopted_act["changed"] is True and adopted_act["revision"] == 1
    assert json.loads(runtime(activity(adopt_cmd(adopt_stmt("1800", [plan1_res["planId"], plan2_res["planId"]]), expected=9))))["changed"] is False
    # Same quantities WITHOUT facility provenance is a distinct fact (requires expectedRevision=1, not same-fact no-op!).
    manual_same_qty: dict[str, Any] = adopt_stmt("1800", None)
    del manual_same_qty["days"][0]["facilityAllocationPlanIds"]
    reject(activity(adopt_cmd(manual_same_qty, expected=0)), "gas_storage_actuals_stale")

    snap_adopted = capture_on("2021-02-02")
    act_view_a = json.loads(runtime(
        f"SELECT security.use_market_context('{catalog}','{snap_adopted}');"
        f"SELECT security.use_trading_context('{catalog}','2021-02-02T02:00:00Z');"
        f"SELECT security.read_gas_storage_activity('{catalog}','{fac_trade_a}',NULL,NULL);"
    ))
    assert act_view_a["actuals"]["statement"]["days"][0]["facilityAllocationPlanIds"] == sorted([plan1_res["planId"], plan2_res["planId"]])
    assert len(act_view_a["actuals"]["facilitySources"]) == 2
    assert all(not src["reconciliationRequired"] for src in act_view_a["actuals"]["facilitySources"])

    # Downward physical activity correction (2500 -> 2000 < 2300 already allocated):
    # NEVER clips allocations; surfaces exceedsMeasured=True + reconciliationRequired=True everywhere and blocks stale adoption.
    fac_ctx3 = capture_on("2021-02-02")
    fac_state_ver3 = int(json.loads(runtime(
        f"SELECT security.use_market_context('{catalog}','{fac_ctx3}');"
        f"SELECT security.use_trading_context('{catalog}','2021-02-02T03:00:00Z');"
        f"SELECT security.read_storage_facility('{catalog}','{fac_id}')::text;"
    ))["stateVersion"])
    act1_rev2_body = dict(
        act1_body, expectedStateVersion=fac_state_ver3, expectedPreviousId=act1["revisionId"],
        quantity="2000", evidence="Meter correction downward to 2000",
    )
    act1_rev2 = json.loads(runtime(
        f"SELECT security.record_storage_facility('{catalog}','{uuid4()}','{literal(act1_rev2_body)}'::jsonb,'2021-02-02T03:00:00Z',NULL,'{fac_ctx3}');"
    ))
    snap_corrected_act = capture_on("2021-02-02")
    cor_fac_view = json.loads(runtime(
        f"SELECT security.use_market_context('{catalog}','{snap_corrected_act}');"
        f"SELECT security.use_trading_context('{catalog}','2021-02-02T03:00:00Z');"
        f"SELECT security.read_gas_storage_facility_allocations('{catalog}','{fac_id}','d604-inj-am');"
    ))["activities"][0]
    assert (cor_fac_view["measured"], cor_fac_view["allocated"], cor_fac_view["unallocated"], cor_fac_view["exceedsMeasured"], cor_fac_view["reconciliationRequired"]) == (
        "2000", "2300", "-300", True, True
    ), cor_fac_view

    # Own-trade view and activity view both flag reconciliationRequired without exposing pool numbers.
    cor_trade_a = json.loads(runtime(
        f"SELECT security.use_market_context('{catalog}','{snap_corrected_act}');"
        f"SELECT security.use_trading_context('{catalog}','2021-02-02T03:00:00Z');"
        f"SELECT security.read_trade_storage_facility_allocations('{catalog}','{fac_trade_a}');",
        "settler",
    ))
    assert any(a["activityBusinessKey"] == "d604-inj-am" and a["reconciliationRequired"] for a in cor_trade_a["allocations"])
    # A random identifier can contain either pool figure, so search everything else.
    disclosed = re.sub(
        r"\b[0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12}\b", "", json.dumps(cor_trade_a)
    )
    assert "2000" not in disclosed and "-300" not in disclosed, disclosed
    cor_act_view = json.loads(runtime(
        f"SELECT security.use_market_context('{catalog}','{snap_corrected_act}');"
        f"SELECT security.use_trading_context('{catalog}','2021-02-02T03:00:00Z');"
        f"SELECT security.read_gas_storage_activity('{catalog}','{fac_trade_a}',NULL,NULL);"
    ))
    assert any(src["activityBusinessKey"] == "d604-inj-am" and src["reconciliationRequired"] for src in cor_act_view["actuals"]["facilitySources"])

    # Attempting to adopt stale plan1 (pointing at superseded act1 rev 1) into a NEW actuals revision refuses.
    reject(
        activity(adopt_cmd(adopt_stmt("1800", [plan1_res["planId"], plan2_res["planId"]], closing="27781"), expected=1, eff="2021-02-02T04:00:00Z")),
        "gas_storage_facility_reconciliation_required",
    )

    # Revising allocation plan against act1_rev2 (1200 + 700 = 1900 <= 2000) clears breach & reconciliation flags.
    # Allocating against superseded act1 rev 1 refuses with gas_storage_facility_activity_stale.
    reject(
        alloc_record(
            alloc_cmd(
                act1["revisionId"],
                [
                    {
                        "tradeId": fac_trade_a,
                        "gasDay": "2021-02-01",
                        "quantity": "1200",
                    },
                ],
                expected=1,
                eff="2021-02-02T04:00:00Z",
            )
        ),
        "gas_storage_facility_activity_stale",
    )
    plan1_rev2 = json.loads(
        runtime(
            alloc_record(
                alloc_cmd(
                    act1_rev2["revisionId"],
                    [
                        {
                            "tradeId": fac_trade_a,
                            "gasDay": "2021-02-01",
                            "quantity": "1200",
                        },
                        {
                            "tradeId": fac_trade_b,
                            "gasDay": "2021-02-01",
                            "quantity": "700",
                        },
                    ],
                    expected=1,
                    eff="2021-02-02T04:00:00Z",
                )
            )
        )
    )
    assert plan1_rev2["revision"] == 2 and plan1_rev2["measured"] == "2000" and plan1_rev2["allocated"] == "1900" and plan1_rev2["unallocated"] == "100"
    # Attempting to adopt superseded plan1 rev 1 refuses with gas_storage_facility_adoption.
    reject(
        activity(adopt_cmd(adopt_stmt("1500", [plan1_res["planId"]], closing="27485"), expected=1, eff="2021-02-02T05:00:00Z")),
        "gas_storage_facility_adoption",
    )
    # Adopting revised plan1_rev2 + plan2 (1200 + 300 = 1500 -> closing 27485) succeeds cleanly.
    adopted_rev2 = json.loads(runtime(activity(adopt_cmd(adopt_stmt("1500", [plan1_rev2["planId"], plan2_res["planId"]], closing="27485"), expected=1, eff="2021-02-02T05:00:00Z"))))
    assert adopted_rev2["changed"] is True and adopted_rev2["revision"] == 2
    print("PASS D604 native physical storage facility allocations, multi-contract conservation, own-trade isolation, reconciliation alerts and statement provenance", flush=True)


    # D605: Commercial gas storage working-gas title bridge to Owned Gas Holdings.
    for table in ("gas_storage_owned_transfers", "gas_storage_owned_transfer_requests"):
        reject(f"SELECT count(*) FROM trading.{table};", "permission denied")

    d605_acls = query(
        "SELECT p.proname||'|'||pg_get_userbyid(p.proowner)||'|'||p.prosecdef||'|'||"
        "coalesce(array_to_string(p.proconfig,','),'')||'|'||coalesce(array_to_string(p.proacl,','),'') "
        "FROM pg_proc p JOIN pg_namespace n ON n.oid=p.pronamespace "
        "WHERE n.nspname='security' AND p.proname IN("
        "'apply_gas_storage_owned_transfer','read_gas_storage_owned_transfers','gas_storage_owned_transfer_status') "
        "ORDER BY p.proname;"
    )
    d605_acl_rows = {r.split("|")[0]: r.split("|") for r in d605_acls.splitlines() if r.strip()}
    assert len(d605_acl_rows) == 3, d605_acl_rows
    for fn, row in d605_acl_rows.items():
        assert row[1] == "openetrm_security_owner" and row[2] in ("t", "true") and "search_path=pg_catalog" in row[3], (fn, row)
        assert "openetrm_runtime=X/openetrm_security_owner" in row[4] and "openetrm_risk_worker" not in row[4], (fn, row)

    # Only the trader fixture gains owned-gas write and setup permissions.
    query(
        "INSERT INTO security.role_permissions SELECT id,p FROM security.roles CROSS JOIN "
        "unnest(ARRAY['ReadGasOwnedHoldings','RecordGasOwnedHoldings','ConfigureGasOwnedHoldings'])p "
        "WHERE code='trader' ON CONFLICT DO NOTHING;"
    )

    # Create a compatible owned_inventory account, an incompatible operator_balance account, and a second-book account.
    ow_book = body["bookId"]
    other_book = "d1000000-0000-0000-0000-000000000002"
    ow_curve_meta = json.loads(query(
        "SELECT jsonb_build_object('location',c.location_code,'quantity',q.quantity_code,'currency',q.currency_code)::text "
        "FROM market_data.curves c JOIN ref_data.quote_specifications q "
        "ON(q.catalog_id,q.revision_id,q.code)=(c.reference_catalog_id,c.reference_revision_id,c.quote_code) "
        f"WHERE(c.catalog_id,c.revision_id,c.code)=('{catalog}','{manifest['revisionId']}','local_gas');"
    ))
    ow_entity = trade_booking()["legalEntityId"]
    ow_party = trade_booking()["counterpartyId"]

    def create_owned_account(code: str, kind: str, acct_book: str) -> str:
        acct_id = str(uuid4())
        acct_ctx = capture_on("2020-12-18")
        acct_body = dict(
            code=code, kind=kind, bookId=acct_book,
            legalEntityId=ow_entity, legalEntityRevision=1,
            counterpartyId=ow_party if kind == "operator_balance" else None,
            counterpartyRevision=1 if kind == "operator_balance" else None,
            referenceCatalogId=manifest["referenceCatalogId"], referenceRevisionId=manifest["referenceRevisionId"],
            definitionRevisionId=manifest["revisionId"], markCurve="local_gas", markContractId=GAS,
            titlePolicy="explicit_accepted_title_v1", lossPolicy="separate_evidenced_loss_v1",
            effectiveAt="2020-12-18T00:00:00Z", **ow_curve_meta,
        )
        runtime(
            f"SELECT security.record_gas_owned('{catalog}','{uuid4()}','account','{acct_id}',"
            f"'{literal(acct_body)}'::jsonb,'2020-12-18T12:00:00Z','{acct_ctx}',NULL,NULL,false);"
        )
        return acct_id

    working_gas_acct = create_owned_account("d605_working_gas_inv", "owned_inventory", ow_book)
    op_balance_acct = create_owned_account("d605_operator_bal", "operator_balance", ow_book)
    other_book_acct = create_owned_account("d605_other_book_inv", "owned_inventory", other_book)

    # Bind reserve and release policies on working_gas_acct so we can test reservation-blocked withdrawal capacity.
    def bind_owned_policy(acct_id: str, action_code: str) -> str:
        pol_id = str(uuid4())
        query(
            f"BEGIN;INSERT INTO trading.publications SELECT '{catalog}',coalesce(max(publication_order),0)+1,pg_current_xact_id() FROM trading.publications WHERE catalog_id='{catalog}';"
            "INSERT INTO lifecycle.action_policies(catalog_id,id,revision,action,mode,from_at,until_at,implementation,actor_id,publication_order) "
            f"SELECT '{catalog}','{pol_id}',1,'{action_code}','manual','2020-01-01','2025-01-01','explicit_lifecycle_action_policy_v1',"
            f"(SELECT principal_id FROM security.identity_bindings WHERE subject='trader'),max(publication_order) "
            f"FROM trading.publications WHERE catalog_id='{catalog}';COMMIT;"
        )
        bind_ctx = capture_on("2020-12-18")
        runtime(
            f"SELECT security.record_gas_owned('{catalog}','{uuid4()}','bind_policy','{acct_id}',"
            f"'{literal({'action': action_code, 'policyId': pol_id, 'policyRevision': 1, 'effectiveAt': '2020-12-18T00:00:00Z'})}'::jsonb,"
            f"'2020-12-18T12:00:00Z','{bind_ctx}',NULL,NULL,false);"
        )
        return pol_id

    reserve_pol = bind_owned_policy(working_gas_acct, "gas.owned.reserve")
    release_pol = bind_owned_policy(working_gas_acct, "gas.owned.release")

    # Book a fresh commercial storage contract in Band 2 [30000,70000) (max inj 1500, max wdr 1000)
    # with BOTH 1% injection fuel AND 1% withdrawal fuel.
    ow_body: dict[str, Any] = dict(
        deepcopy(body),
        operationId=str(uuid4()),
        reason="D605 Working-Gas Title Contract",
    )
    ow_body["terms"].update(openingInventory="31000", injectionFuel="0.01", withdrawalFuel="0.01")
    ow_prepared = dict(deepcopy(prepared), instrumentId=str(uuid4()))
    ow_booked = json.loads(runtime(book(ow_body, ow_prepared)))
    assert ow_booked["changed"], ow_booked
    ow_tid, ow_iid = ow_booked["tradeId"], ow_booked["instrumentId"]
    ow_plan = json.loads(runtime(record(dict(
        deepcopy(plan), operationId=str(uuid4()), tradeId=ow_tid, expectedRevision=0,
        days=[flow(1, "1500", "0"), flow(2, "0", "0"), flow(3, "0", "990")],
    ))))

    # Record reconciled volumetric statement Rev 1:
    # Day 0: inject 1500 (1% inj fuel -> net 1485, fuel 15) -> closing 32485
    # Day 1: idle 0/0 -> closing 32485
    # Day 2: withdraw 990 (1% wdr fuel -> gross draw 1000, net 990, fuel 10) -> closing 31485
    ow_stmt1 = {
        "convention": "gas_storage_volume_statement_v1",
        "instrumentId": ow_iid,
        "planId": ow_plan["planId"],
        "quantity": "test_gas_quantity",
        "currency": statement["currency"],
        "opening": "31000",
        "days": [
            {"gasDay": "2021-02-01", "injection": "1500", "withdrawal": "0", "closing": "32485", "injectionPrice": None, "withdrawalPrice": None},
            {"gasDay": "2021-02-02", "injection": "0", "withdrawal": "0", "closing": "32485", "injectionPrice": None, "withdrawalPrice": None},
            {"gasDay": "2021-02-03", "injection": "0", "withdrawal": "990", "closing": "31485", "injectionPrice": None, "withdrawalPrice": None},
        ],
    }
    ow_act1 = json.loads(
        runtime(
            activity(
                {
                    "kind": "actuals",
                    "operationId": str(uuid4()),
                    "tradeId": ow_tid,
                    "expectedRevision": 0,
                    "evidence": "D605 reconciled volumetric statement",
                    "effectiveAt": "2021-02-04T00:00:00Z",
                    "statement": ow_stmt1,
                }
            )
        )
    )
    assert ow_act1["changed"] and ow_act1["revision"] == 1

    def apply_owned(b: dict, context: str | None = None) -> str:
        source = context or capture_on(min(b["effectiveAt"][:10], "2021-02-04"))
        return f"SELECT security.apply_gas_storage_owned_transfer('{catalog}','{literal(b)}'::jsonb,'{source}');"

    ow_cmd = (
        lambda gday, acct_id=working_gas_acct, lot_id=None, act_id=ow_act1["id"], eff="2021-02-04T01:00:00Z", ev="Storage working-gas transfer": {
            "operationId": str(uuid4()),
            "tradeId": ow_tid,
            "actualsId": act_id,
            "gasDay": gday,
            "accountId": acct_id,
            "lotId": lot_id,
            "effectiveAt": eff,
            "evidence": ev,
        }
    )
    read_owned_bridge = lambda snap, as_of="2021-02-04T01:00:00Z", actor="trader": json.loads(runtime(
        f"SELECT security.use_market_context('{catalog}','{snap}');"
        f"SELECT security.use_trading_context('{catalog}','{as_of}');"
        f"SELECT security.read_gas_storage_owned_transfers('{catalog}','{ow_tid}');",
        actor,
    ))
    read_owned_holdings = lambda snap, as_of="2021-02-05T12:00:00Z": json.loads(runtime(
        f"SELECT security.use_market_context('{catalog}','{snap}');"
        f"SELECT security.use_trading_context('{catalog}','{as_of}');"
        f"SELECT security.read_gas_owned_holdings('{catalog}','{snap}','{as_of}',ARRAY['{ow_book}']::uuid[]);"
    ))

    snap_before_ow = capture_on("2021-02-04")
    before_bridge = read_owned_bridge(snap_before_ow)
    assert [a["accountId"] for a in before_bridge["compatibleAccounts"]] == [working_gas_acct], before_bridge
    assert before_bridge["transfers"] == []

    # Authority & validation refusals.
    reject(apply_owned(ow_cmd("2021-02-01")), "42501", "viewer")
    reject(apply_owned(ow_cmd("2021-02-01")), "42501", "settler")
    assert read_owned_bridge(snap_before_ow, actor="settler") == before_bridge
    # Isolate the owned-gas read from the settler's other trade and gas permissions.
    settler_role = "(SELECT id FROM security.roles WHERE code='gas_storage_settler')"
    query(f"DELETE FROM security.role_permissions WHERE role_id={settler_role} AND permission='ReadGasOwnedHoldings';")
    try:
        reject(
            f"SELECT security.use_market_context('{catalog}','{snap_before_ow}');"
            f"SELECT security.use_trading_context('{catalog}','2021-02-04T01:00:00Z');"
            f"SELECT security.read_gas_storage_owned_transfers('{catalog}','{ow_tid}');",
            "gas_storage_denied", "settler",
        )
    finally:
        query(f"INSERT INTO security.role_permissions VALUES({settler_role},'ReadGasOwnedHoldings');")
    reject(apply_owned(ow_cmd("2021-02-02")), "gas_storage_owned_idle_day")
    reject(apply_owned(ow_cmd("2021-02-01", lot_id=str(uuid4()))), "gas_storage_input")
    reject(apply_owned(ow_cmd("2021-02-01", acct_id=op_balance_acct)), "gas_storage_owned_account")
    reject(apply_owned(ow_cmd("2021-02-01", acct_id=other_book_acct)), "gas_storage_owned_account")
    reject(apply_owned(ow_cmd("2021-02-01", eff="2099-01-01T00:00:00Z")), "gas_storage_input")
    reject(
        f"SELECT security.use_market_context('{catalog}','{snap_before_ow}');"
        f"SELECT security.use_trading_context('{catalog}','2021-02-04T01:00:00Z');"
        + apply_owned(ow_cmd("2021-02-01")),
        "historical_read_only",
    )

    # Apply Day 0 injection (1500 gross -> 1485 net working-gas lot + 15 physical_loss fuel evidence) + D238 checks.
    inj_cmd: dict[str, Any] = ow_cmd("2021-02-01", eff="2021-02-04T01:00:00Z")

    # Both the title and the in-kind fuel action must be authorized on this account.
    # A binding on a different account cannot stand in for either action.
    bind_owned_policy(other_book_acct, "gas.owned.receive_title")
    bind_owned_policy(other_book_acct, "gas.owned.loss")
    reject(apply_owned(inj_cmd), "gas_storage_owned_policy")
    title_policy = bind_owned_policy(working_gas_acct, "gas.owned.receive_title")
    reject(apply_owned(inj_cmd), "gas_storage_owned_policy")
    fuel_policy = bind_owned_policy(working_gas_acct, "gas.owned.loss")

    def retained_storage_bindings(transfer_id: str) -> list:
        return json.loads(
            query(
                "SELECT jsonb_build_array(t.primary_action,t.primary_binding_revision,p.policy_id,"
                "t.fuel_action,t.fuel_binding_revision,f.policy_id) "
                "FROM trading.gas_storage_owned_transfers t "
                "JOIN trading.gas_owned_action_bindings p "
                "ON (p.catalog_id,p.account_id,p.action,p.revision)="
                "(t.catalog_id,t.account_id,t.primary_action,t.primary_binding_revision) "
                "JOIN trading.gas_owned_action_bindings f "
                "ON (f.catalog_id,f.account_id,f.action,f.revision)="
                "(t.catalog_id,t.account_id,t.fuel_action,t.fuel_binding_revision) "
                f"WHERE (t.catalog_id,t.id)=('{catalog}','{transfer_id}');"
            )
        )

    reject(apply_owned(inj_cmd, snap_before_ow), "gas_storage_owned_policy")
    # The Feb 3 operating date is still in force at 01:00 UTC on Feb 4.
    # An unbound writer must admit that exact business date on its own connection.
    overnight = capture_on("2021-02-03")
    reject(apply_owned(inj_cmd, overnight), "gas_owned_context")
    if dotnet is not None:
        from check_gas_storage_risk import check_storage_title

        check_storage_title(query, manifest, inj_cmd, overnight, dotnet)
    admitted = (
        f"SELECT security.admit_trading_business_source('{catalog}','{overnight}',"
        f"'{inj_cmd['effectiveAt']}','2021-02-03');"
    )
    inj_res = json.loads(
        runtime(admitted + apply_owned(inj_cmd, overnight)).splitlines()[-1]
    )
    assert inj_res["changed"] is True and inj_res["direction"] == "injection", inj_res
    assert (inj_res["grossQuantity"], inj_res["netQuantity"], inj_res["fuelQuantity"]) == ("1500", "1485", "15"), inj_res
    assert inj_res["lotId"] and inj_res["primaryEvidenceId"] and inj_res["fuelEvidenceId"]
    assert json.loads(runtime(apply_owned(inj_cmd))) == inj_res
    reject(apply_owned(dict(inj_cmd, evidence="Altered evidence")), "gas_storage_request_conflict")
    dup_inj = dict(inj_cmd, operationId=str(uuid4()))
    assert json.loads(runtime(apply_owned(dup_inj))) == {**inj_res, "operationId": dup_inj["operationId"], "changed": False}
    reject(apply_owned(ow_cmd("2021-02-01", eff="2021-02-04T01:30:00Z")), "gas_storage_owned_already_transferred")

    first_binding = [
        "gas.owned.receive_title",
        1,
        title_policy,
        "gas.owned.loss",
        1,
        fuel_policy,
    ]
    assert retained_storage_bindings(inj_res["transferId"]) == first_binding

    # The injected lot already excludes these 15 units. Their evidence cannot
    # support an additional loss against the net lot or a manual revision.
    def owned_command(
        action: str, payload: dict, instant: str, policy: str | None = None
    ) -> str:
        snap = capture_on(instant[:10])
        policy_sql = f"'{policy}',1" if policy else "NULL,NULL"
        return (
            f"SELECT security.record_gas_owned('{catalog}','{uuid4()}','{action}','{working_gas_acct}',"
            f"'{literal(payload)}'::jsonb,'{instant}','{snap}',{policy_sql},false);"
        )

    double_loss = {
        "lotId": inj_res["lotId"],
        "evidenceId": inj_res["fuelEvidenceId"],
        "quantity": "15",
        "reservationId": None,
        "effectiveAt": inj_cmd["effectiveAt"],
    }
    reject(
        owned_command("loss", double_loss, inj_cmd["effectiveAt"], fuel_policy),
        "gas_storage_owned_evidence",
    )

    def refuse_storage_evidence_revision(
        receipt: dict, evidence_field: str, instant: str
    ) -> None:
        source = json.loads(
            query(
                "SELECT jsonb_build_object('sourceKey',source_key,'kind',kind) FROM trading.gas_owned_evidence "
                f"WHERE (catalog_id,id)=('{catalog}','{receipt[evidence_field]}');"
            )
        )
        revision = dict(
            source,
            expectedRevision=1,
            quantity="1",
            occurredAt=instant,
            evidence="Synthetic direct correction of storage evidence",
        )
        reject(
            owned_command("evidence", revision, instant), "gas_storage_owned_evidence"
        )

    for evidence_field in ("primaryEvidenceId", "fuelEvidenceId"):
        refuse_storage_evidence_revision(
            inj_res, evidence_field, inj_cmd["effectiveAt"]
        )
    print(
        "PASS storage injection fuel cannot be consumed twice or revised separately",
        flush=True,
    )

    # Verify working-gas lot is live in security.read_gas_owned_holdings AFTER lease maturity (2021-02-05 > 2021-02-04).
    snap_after_inj = capture_on("2021-02-05")
    holdings_after_inj = read_owned_holdings(snap_after_inj, "2021-02-05T12:00:00Z")
    inj_lot_pos = [p for p in holdings_after_inj["positions"] if p["id"] == inj_res["lotId"]]
    assert len(inj_lot_pos) == 1, holdings_after_inj
    assert (inj_lot_pos[0]["origin_policy"], inj_lot_pos[0]["quantity"], inj_lot_pos[0]["remaining_quantity"]) == (
        "gas_storage_injection_v1", "1485", "1485"
    ), inj_lot_pos[0]
    assert inj_lot_pos[0]["source_reference"].startswith(f"gas_storage:{ow_iid}:d0:") and inj_lot_pos[0]["source_reference"].endswith(":inj"), inj_lot_pos[0]

    # A receipt and a loss policy do not authorize delivery. Rebinding loss
    # affects future operations only, including the withdrawal below.
    withdrawal: dict[str, Any] = ow_cmd(
        "2021-02-03", lot_id=inj_res["lotId"], eff="2021-02-04T02:00:00Z"
    )
    reject(apply_owned(withdrawal), "gas_storage_owned_policy")
    dispatch_policy = bind_owned_policy(working_gas_acct, "gas.owned.dispatch")
    new_fuel_policy = bind_owned_policy(working_gas_acct, "gas.owned.loss")
    assert json.loads(runtime(apply_owned(inj_cmd))) == inj_res
    assert retained_storage_bindings(inj_res["transferId"]) == first_binding

    # Withdrawal refusals: missing lotId refused; insufficient unreserved lot capacity refused (NEVER negative stock!).
    reject(apply_owned(ow_cmd("2021-02-03", lot_id=None, eff="2021-02-04T02:00:00Z")), "gas_storage_owned_lot")
    res_ctx = capture_on("2021-02-04")
    reservation = json.loads(
        runtime(
            f"SELECT security.record_gas_owned('{catalog}','{uuid4()}','reserve','{working_gas_acct}',"
            f"'{literal({'lotId': inj_res['lotId'], 'businessKey': 'd605-hold', 'quantity': '500', 'effectiveAt': '2021-02-04T01:30:00Z'})}'::jsonb,"
            f"'2021-02-04T01:30:00Z','{res_ctx}','{reserve_pol}',1,false);"
        )
    )
    # Only 985 unreserved remains (< 1000 gross withdrawal draw) -> MUST REFUSE.
    reject(apply_owned(ow_cmd("2021-02-03", lot_id=inj_res["lotId"], eff="2021-02-04T02:00:00Z")), "gas_storage_owned_stock_capacity")
    rel_ctx = capture_on("2021-02-04")
    runtime(
        f"SELECT security.record_gas_owned('{catalog}','{uuid4()}','release','{working_gas_acct}',"
        f"'{literal({'reservationId': reservation['id'], 'effectiveAt': '2021-02-04T01:45:00Z'})}'::jsonb,"
        f"'2021-02-04T01:45:00Z','{rel_ctx}','{release_pol}',1,false);"
    )

    # Apply Day 2 withdrawal consuming inj_res['lotId']: 990 delivery + 10 physical_loss == 1000 gross draw -> 485 remaining.
    wdr_res = json.loads(runtime(apply_owned(ow_cmd("2021-02-03", lot_id=inj_res["lotId"], eff="2021-02-04T02:00:00Z"))))
    assert wdr_res["changed"] is True and wdr_res["direction"] == "withdrawal", wdr_res
    assert (wdr_res["grossQuantity"], wdr_res["netQuantity"], wdr_res["fuelQuantity"]) == ("1000", "990", "10"), wdr_res
    assert wdr_res["deliveryConsumptionId"] and wdr_res["fuelConsumptionId"]

    assert retained_storage_bindings(wdr_res["transferId"]) == [
        "gas.owned.dispatch",
        1,
        dispatch_policy,
        "gas.owned.loss",
        2,
        new_fuel_policy,
    ]
    for evidence_field in ("primaryEvidenceId", "fuelEvidenceId"):
        refuse_storage_evidence_revision(
            wdr_res, evidence_field, withdrawal["effectiveAt"]
        )
    print(
        "PASS storage title, dispatch and fuel require exact account bindings and preserve prior authority",
        flush=True,
    )

    snap_after_wdr = capture_on("2021-02-05")
    snap_after_wdr_d4 = capture_on("2021-02-04")
    holdings_after_wdr = read_owned_holdings(snap_after_wdr, "2021-02-05T12:00:00Z")
    (wdr_lot_pos,) = (
        p for p in holdings_after_wdr["positions"] if p["id"] == inj_res["lotId"]
    )
    assert wdr_lot_pos["remaining_quantity"] == "485", wdr_lot_pos

    # Actuals correction Rev 2 flags reconciliationRequired=True on existing transfers WITHOUT mutating Owned Gas Holdings.
    ow_stmt2 = dict(ow_stmt1, days=[
        {"gasDay": "2021-02-01", "injection": "1500", "withdrawal": "0", "closing": "32485", "injectionPrice": None, "withdrawalPrice": None},
        {"gasDay": "2021-02-02", "injection": "100", "withdrawal": "0", "closing": "32584", "injectionPrice": None, "withdrawalPrice": None},
        {"gasDay": "2021-02-03", "injection": "0", "withdrawal": "990", "closing": "31584", "injectionPrice": None, "withdrawalPrice": None},
    ])
    ow_act2 = json.loads(
        runtime(
            activity(
                {
                    "kind": "actuals",
                    "operationId": str(uuid4()),
                    "tradeId": ow_tid,
                    "expectedRevision": 1,
                    "evidence": "D605 corrected statement rev 2",
                    "effectiveAt": "2021-02-04T03:00:00Z",
                    "statement": ow_stmt2,
                }
            )
        )
    )
    assert ow_act2["revision"] == 2
    snap_after_rev2 = capture_on("2021-02-05")
    rev2_bridge = read_owned_bridge(snap_after_rev2, "2021-02-05T12:00:00Z")
    # Per-day delta check (H3): Day 0 was untouched by Rev 2 (reconciliationRequired=False),
    # while Day 2's opening/closing balance shifted due to Day 1's correction (reconciliationRequired=True).
    assert len(rev2_bridge["transfers"]) == 2, rev2_bridge
    by_day = {t["gasDay"]: t["reconciliationRequired"] for t in rev2_bridge["transfers"]}
    assert by_day == {"2021-02-01": False, "2021-02-03": True}, by_day
    assert read_owned_holdings(snap_after_rev2, "2021-02-05T12:00:00Z")["positions"][0]["remaining_quantity"] == "485"
    # D375 historical snapshot before Rev 2 still sees reconciliationRequired=False.
    assert all(not t["reconciliationRequired"] for t in read_owned_bridge(snap_after_wdr_d4, "2021-02-04T02:00:00Z")["transfers"])
    # Breached actuals on a separate contract refuse transfer with gas_storage_actuals_breach.
    reject(
        apply_owned(
            {
                "operationId": str(uuid4()),
                "tradeId": it_tid,
                "actualsId": it_act2["id"],
                "gasDay": "2021-02-01",
                "accountId": working_gas_acct,
                "lotId": None,
                "effectiveAt": "2021-02-02T14:00:00Z",
                "evidence": "Breached transfer attempt",
            }
        ),
        "gas_storage_actuals_breach",
    )

    # The same commercial statement stays at the head while its adopted
    # physical allocation changes. Only a new current statement can post.
    def complete_allocations(injected: str, plan_ids: list[str], closing: str) -> dict:
        data: dict[str, Any] = adopt_stmt(injected, plan_ids, closing=closing)
        for day in (2, 3):
            data["days"].append(
                dict(
                    flow(day, "0", "0"),
                    closing=closing,
                    injectionPrice=None,
                    withdrawalPrice=None,
                )
            )
        return data

    def allocation_review(snap: str) -> dict:
        return json.loads(
            runtime(
                f"SELECT security.use_market_context('{catalog}','{snap}');"
                f"SELECT security.use_trading_context('{catalog}','2021-02-04T07:00:00Z');"
                f"SELECT security.read_gas_storage_activity('{catalog}','{fac_trade_a}',NULL,NULL);",
                "settler",
            )
        )

    full_cmd = adopt_cmd(
        complete_allocations(
            "1500", [plan1_rev2["planId"], plan2_res["planId"]], "27485"
        ),
        expected=2,
        eff="2021-02-04T04:00:00Z",
    )
    full = json.loads(runtime(activity(full_cmd)))
    assert full["revision"] == 3
    before_move = capture_on("2021-02-04")
    old_review = allocation_review(before_move)
    assert old_review["actuals"]["id"] == full["id"]
    assert len(old_review["actuals"]["facilitySources"]) == 2
    assert not any(
        s["reconciliationRequired"] for s in old_review["actuals"]["facilitySources"]
    )

    # Reassign the morning allocation to B, keeping the same physical activity.
    moved = json.loads(
        runtime(
            alloc_record(
                alloc_cmd(
                    act1_rev2["revisionId"],
                    [
                        {
                            "tradeId": fac_trade_b,
                            "gasDay": "2021-02-01",
                            "quantity": "1900",
                        },
                    ],
                    expected=2,
                    eff="2021-02-04T05:00:00Z",
                )
            )
        )
    )
    assert moved["revision"] == 3 and moved["allocated"] == "1900"
    alert = allocation_review(capture_on("2021-02-04"))
    assert alert["actuals"]["id"] == full["id"]
    assert {
        s["activityBusinessKey"]
        for s in alert["actuals"]["facilitySources"]
        if s["reconciliationRequired"]
    } == {"d604-inj-am"}
    assert allocation_review(before_move) == old_review
    assert json.loads(runtime(activity(full_cmd))) == full
    stale_title = dict(
        ow_cmd("2021-02-01", act_id=full["id"], eff="2021-02-04T06:00:00Z"),
        tradeId=fac_trade_a,
    )
    stale_fee = dict(
        lease_settle_cmd,
        operationId=str(uuid4()),
        tradeId=fac_trade_a,
        actualsId=full["id"],
        effectiveAt="2021-02-04T06:00:00Z",
        expectedNet="-530",
    )
    reject(apply_owned(stale_title), "gas_storage_actuals_stale")
    reject(activity(stale_fee), "gas_storage_actuals_stale", "settler")

    # A now holds only the afternoon 300. Net title is 297 and fees are 500 + 6.
    revised = json.loads(
        runtime(
            activity(
                adopt_cmd(
                    complete_allocations("300", [plan2_res["planId"]], "26297"),
                    expected=3,
                    eff="2021-02-04T06:00:00Z",
                )
            )
        )
    )
    assert revised["revision"] == 4
    title_a = dict(stale_title, operationId=str(uuid4()), actualsId=revised["id"])
    fee_a = dict(
        stale_fee, operationId=str(uuid4()), actualsId=revised["id"], expectedNet="-506"
    )
    title_outcome = json.loads(runtime(apply_owned(title_a)))
    fee_outcome = json.loads(runtime(activity(fee_a), "settler"))
    assert title_outcome["changed"] and title_outcome["netQuantity"] == "297"
    assert fee_outcome["revision"] == 1 and fee_outcome["change"] == "-506"

    # B adopts the reassigned morning allocation. A meter correction alone
    # must invalidate that slice even before an allocation plan is revised.
    data_b = complete_allocations("1900", [moved["planId"]], "26881")
    data_b.update(instrumentId=fac_inst_b, planId=fac_plan_b, opening="25000")
    full_b = json.loads(
        runtime(
            activity(
                dict(
                    adopt_cmd(data_b, eff="2021-02-04T06:00:00Z"),
                    tradeId=fac_trade_b,
                )
            )
        )
    )
    meter_cut = capture_on("2021-02-04")
    meter_version = json.loads(
        runtime(
            f"SELECT security.use_market_context('{catalog}','{meter_cut}');"
            f"SELECT security.use_trading_context('{catalog}','2021-02-04T06:30:00Z');"
            f"SELECT security.read_storage_facility('{catalog}','{fac_id}')::text;"
        )
    )["stateVersion"]
    lower_meter = dict(
        act1_body,
        expectedStateVersion=int(meter_version),
        expectedPreviousId=act1_rev2["revisionId"],
        quantity="1800",
        evidence="Revised morning reading",
    )
    runtime(
        f"SELECT security.record_storage_facility('{catalog}','{uuid4()}','{literal(lower_meter)}'::jsonb,"
        f"'2021-02-04T06:30:00Z',NULL,'{meter_cut}');"
    )
    title_b = dict(
        stale_title,
        operationId=str(uuid4()),
        tradeId=fac_trade_b,
        actualsId=full_b["id"],
        effectiveAt="2021-02-04T07:00:00Z",
    )
    fee_b = dict(
        stale_fee,
        operationId=str(uuid4()),
        tradeId=fac_trade_b,
        actualsId=full_b["id"],
        expectedNet="-538",
        effectiveAt="2021-02-04T07:00:00Z",
    )
    reject(apply_owned(title_b), "gas_storage_actuals_stale")
    reject(activity(fee_b), "gas_storage_actuals_stale", "settler")
    # Superseding A's afternoon allocation cannot rewrite its posted results.
    runtime(
        alloc_record(
            alloc_cmd(act2["revisionId"], [], expected=1, eff="2021-02-04T07:00:00Z")
        )
    )
    assert json.loads(runtime(apply_owned(title_a))) == title_outcome
    assert json.loads(runtime(activity(fee_a), "settler")) == fee_outcome
    assert allocation_review(before_move) == old_review
    print(
        "PASS current allocation provenance required for title and settlement after reallocation and meter correction",
        flush=True,
    )

    print("PASS D605 native working-gas title bridge to Owned Gas Holdings, zero-division fuel loss, post-maturity survival, negative-stock guard and reconciliation alerts", flush=True)

    if dotnet is not None:
        from check_gas_storage_risk import check_storage_risk

        check_storage_risk(query, manifest, first, precise, dotnet)


if __name__=='__main__':
    from argparse import ArgumentParser

    parser = ArgumentParser(add_help=False)
    parser.add_argument("--dotnet")
    options, remaining = parser.parse_known_args()
    main(
        checks=lambda query, manifest: run_checks(query, manifest, options.dotnet),
        fixture_factory=fixture,
        arguments=remaining,
    )
