"""Heat-rate call option over HTTP: managed booking, shared spread marks and the valued position."""
import json
from collections.abc import Callable, Mapping
from copy import deepcopy
from fractions import Fraction
from uuid import uuid4

from check_booked_side_programs import runtime_query
from preview_client import PreviewClient, initial_frame
from preview_fixture import trade_booking
from storage_facility_fixture import literal


def run_checks(client, query, manifest, *, run_worker: Callable[[], object] | None = None):
    client.call('market/current', {})
    client.call('profile', {'profile': 'trader'})
    frame = initial_frame(client.call('workspace'), '2020-12-15')['id']
    context = dict(snapshotId=frame, convention='heat_rate_call_trade_v1', knowledgeMode='current', contextId=None)
    terms = dict(definitionRevisionId=manifest['revisionId'], referenceCatalogId=manifest['referenceCatalogId'],
        referenceRevisionId=manifest['referenceRevisionId'], quantity='50', capacityQuantity='test_power_megawatt',
        powerCurve='local_power', fuelCurve='local_gas', heatRate='7.5', strike='3',
        exerciseStyle='daily_automatic_cash_exercise_v1', model='spread_call_kirk_lognormal_v1', dayCount='act_365_fixed_instant_v1',
        deliveryFrom='2021-02-01', deliveryTo='2021-02-04', clock='test_utc', intervalMinutes=60,
        hours=dict(membership='all', touProduct=None, touVersion=None, calendar='test_business'),
        exerciseRule=dict(implementation='business_day_lead_local_cutoff_v1', leadBusinessDays=1, localCutoff='15:00', calendar='test_business'),
        paymentRule=dict(frequency='monthly', rule='days_after_period_end', days=10, dayOfMonth=None, dayBasis='calendar_days',
            shortMonth=None, adjustment='unadjusted', calendar=None, implementation='monthly_payment_date_rules_v1'))
    command = dict(context=context, operationId=str(uuid4()), bookId='d1000000-0000-0000-0000-000000000001', **trade_booking(),
        reason='Synthetic toll option', terms=terms)
    # The ticket's choices offer every term the booking below states, and nothing is offered to an account that may not book.
    choices = client.call('heat-rate-calls/catalog', context, timeout=60)
    curves = {curve['code']: curve for curve in choices['curves']}
    power, fuel = curves[terms['powerCurve']], curves[terms['fuelCurve']]
    assert power['commodity'] != fuel['commodity'] and power['currency'] == fuel['currency'] and (power['quantityUnit'], power['priceUnit']) == ('MWh', 'USD/MWh'), (power, fuel)
    assert dict(code=terms['capacityQuantity'], commodity=power['commodity'], unit='MW') in choices['capacityQuantities'], choices['capacityQuantities']
    assert (choices['definitionRevisionId'], choices['referenceCatalogId'], choices['referenceRevisionId']) == \
        (terms['definitionRevisionId'], terms['referenceCatalogId'], terms['referenceRevisionId']), choices
    assert terms['clock'] in choices['clocks'] and terms['hours']['calendar'] in choices['calendars'] and terms['intervalMinutes'] in choices['intervalMinutes'], choices
    assert choices['policies'] == dict(exerciseStyles=[terms['exerciseStyle']], models=[terms['model']], dayCounts=[terms['dayCount']],
        exerciseRules=[terms['exerciseRule']['implementation']]), choices['policies']
    assert choices['paymentOptions']['implementation'] == terms['paymentRule']['implementation'] and choices['memberships'] == ['all', 'peak', 'off'], choices
    assert choices['canBook'] is True and command['bookId'] in [book['id'] for book in choices['books']] and choices['legalEntities'] and choices['counterparties'], choices
    client.call('profile', {'profile': 'viewer'})
    client.call('heat-rate-calls/catalog', context, expected=403, timeout=60)
    client.call('profile', {'profile': 'trader'})
    print('PASS heat-rate call HTTP: the ticket is offered exactly the terms a booking states, and booking only to an account that may book', flush=True)
    before = int(query('SELECT count(*) FROM trading.trades;'))
    for change, status in [(lambda t: t.update(model='another_model_v1'), 422), (lambda t: t.update(heatRate='0'), 422),
                           (lambda t: t.update(fuelCurve='local_power'), 422), (lambda t: t.update(deliveryTo='2021-02-01'), 422),
                           (lambda t: t['exerciseRule'].update(localCutoff='3pm'), 422), (lambda t: t.update(deliveryTo='2022-02-01'), 422)]:
        refused = deepcopy(command); change(refused['terms'])
        client.call('heat-rate-calls/book', refused, expected=status, timeout=60)
    client.call('profile', {'profile': 'viewer'})
    client.call('heat-rate-calls/book', command, expected=403, timeout=60)
    client.call('profile', {'profile': 'trader'})
    assert int(query('SELECT count(*) FROM trading.trades;')) == before
    saved = client.call('heat-rate-calls/book', command, timeout=60)
    assert saved['changed'] and saved['revision'] == 1 and saved.get('bindingId') and saved['bindingId'] != saved['instrumentId'], saved
    assert client.call('heat-rate-calls/book', command, timeout=60) == saved
    assert client.call('heat-rate-calls/status', dict(operationId=command['operationId'])) == saved
    duplicate = deepcopy(command); duplicate['operationId'] = str(uuid4())
    repeated = client.call('heat-rate-calls/book', duplicate, timeout=60)
    assert not repeated['changed'] and repeated['tradeId'] == saved['tradeId'] and repeated['bindingId'] == saved['bindingId'], repeated
    changed = deepcopy(command); changed['terms']['strike'] = '4'
    client.call('heat-rate-calls/book', changed, expected=409, timeout=60)
    assert int(query('SELECT count(*) FROM trading.trades;')) == before + 1
    selected = dict(context=context, tradeId=saved['tradeId'])
    held = client.call('heat-rate-calls/get', selected, timeout=60)
    position, exercises = held['position'], held['exercises']
    curve_names = json.loads(query(f"SELECT jsonb_object_agg(code,name)::text FROM market_data.curves WHERE catalog_id='{manifest['catalogId']}' AND revision_id='{position['definitionRevisionId']}' AND code IN('local_power','local_gas');"))
    assert position['marketLabel'] == f"{curve_names['local_power']} vs {curve_names['local_gas']} · heat rate 7.5", position['marketLabel']
    assert position['marketKey'] == 'local_power/local_gas' and position['heatRate'] == '7.5'
    assert (position['instrumentType'], position['quantity'], position['unit'], position['heatRate'], position['strike'], position['direction']) == \
        ('heat_rate_call', '50', 'MW', '7.5', '3', 'buy'), position
    assert [(row['delivery_day'], row['energy_per_unit']) for row in exercises] == [(f'2021-02-0{day}', '24') for day in (1, 2, 3)], exercises
    assert exercises[0]['exercise_at'].startswith('2021-01-29T15:00:00') and exercises[1]['exercise_at'].startswith('2021-02-01T15:00:00'), exercises
    assert all(row['payment_at'].startswith('2021-03-10T00:00:00') for row in exercises), exercises
    assert position['presentValue'] is None and position['unavailableReason'] == 'heat_rate_call_marks', position
    print('PASS heat-rate call HTTP: the managed schedule books once, replays its outcome and lists an unmarked option as unpriced', flush=True)

    # The existing heat-rate contract continues to use its exact pair-specific marks.
    mark = lambda expected, power, fuel, rho: dict(month='2021-02', expectedRevision=expected, longVolatility=power, shortVolatility=fuel, correlation=rho)
    marks = dict(context=context, operationId=str(uuid4()), definitionRevisionId=manifest['revisionId'], longCurve='local_power', shortCurve='local_gas',
        reason='Synthetic desk marks', marks=[mark(0, '0.6', '0.45', '0.8')])
    client.call('spread-marks/record', marks, expected=403, timeout=60)
    client.call('profile', {'profile': 'editor'})
    invalid = deepcopy(marks); invalid['marks'][0]['correlation'] = '1.5'
    client.call('spread-marks/record', invalid, expected=422, timeout=60)
    recorded = client.call('spread-marks/record', marks, timeout=60)
    assert [(m['month'], m['revision'], m['changed']) for m in recorded['marks']] == [('2021-02', 1, True)], recorded
    assert client.call('spread-marks/record', marks, timeout=60) == recorded
    stale = dict(marks, operationId=str(uuid4()), marks=[mark(0, '0.9', '0.45', '0.8')])
    client.call('spread-marks/record', stale, expected=409, timeout=60)
    client.call('profile', {'profile': 'trader'})
    read = client.call('spread-marks/read', dict(context=context, definitionRevisionId=manifest['revisionId'], longCurve='local_power',
        shortCurve='local_gas', months=['2021-02', '2021-03']), timeout=60)['marks']
    assert [(m['month'], int(m['revision']), m['longVolatility'], m['shortVolatility'], m['correlation']) for m in read] == [('2021-02', 1, '0.6', '0.45', '0.8')], read
    valued = client.call('heat-rate-calls/get', selected, timeout=60)['position']
    assert valued['unavailableReason'] is None and Fraction(valued['presentValue']) > 0, valued
    legacy_value=valued["presentValue"]
    legacy_scope=dict(context=dict(snapshotId=frame, convention='trading_workspace_v1', knowledgeMode='current'), bookIds=[command['bookId']], portfolioIds=[])
    client.call('profile', {'profile': 'risk'})
    legacy_cut=client.call('portfolio/risk/catalog', legacy_scope, timeout=60)['context']['contextId']
    setup_without_curve_marks=client.call('portfolio/risk/setup',legacy_scope,timeout=60)
    selected_curve_policy=next(c['pricingPolicy'] for c in setup_without_curve_marks['pricingPolicies'] if c['id']=='curve-heat-rate-v1')
    missing=client.call('portfolio/risk/catalog',{**legacy_scope,'pricingPolicy':selected_curve_policy},expected=422,timeout=60)
    assert missing['code']=='heat_rate_call_marks', missing
    client.call('profile', {'profile': 'trader'})
    retained_legacy={**context, 'knowledgeMode':'retained', 'contextId':legacy_cut}

    def vol_mark(curve: str, expected: int, vol: str) -> dict[str, object]:
        return {
            "context": context,
            "operationId": str(uuid4()),
            "definitionRevisionId": manifest["revisionId"],
            "curve": curve,
            "reason": "Synthetic desk vol marks",
            "marks": [
                {"month": "2021-02", "expectedRevision": expected, "volatility": vol}
            ],
        }

    def corr_mark(expected: int, rho: str) -> dict[str, object]:
        return {
            "context": context,
            "operationId": str(uuid4()),
            "definitionRevisionId": manifest["revisionId"],
            "firstCurve": "local_power",
            "secondCurve": "local_gas",
            "reason": "Synthetic desk correlation marks",
            "marks": [
                {"month": "2021-02", "expectedRevision": expected, "correlation": rho}
            ],
        }

    power_vol = vol_mark("local_power", 0, "0.6")
    fuel_vol = vol_mark("local_gas", 0, "0.45")
    pair_corr = corr_mark(0, "0.8")
    client.call("volatility-marks/record", power_vol, expected=403, timeout=60)
    client.call("correlation-marks/record", pair_corr, expected=403, timeout=60)
    client.call("profile", {"profile": "editor"})
    invalid_corr = corr_mark(0, "1.5")
    client.call("correlation-marks/record", invalid_corr, expected=422, timeout=60)
    recorded_power = client.call("volatility-marks/record", power_vol, timeout=60)
    assert [
        (m["month"], m["revision"], m["changed"]) for m in recorded_power["marks"]
    ] == [("2021-02", 1, True)], recorded_power
    assert (
        client.call("volatility-marks/record", power_vol, timeout=60) == recorded_power
    )
    stale_power = {
        **power_vol,
        "operationId": str(uuid4()),
        "marks": [{"month": "2021-02", "expectedRevision": 0, "volatility": "0.9"}],
    }
    client.call("volatility-marks/record", stale_power, expected=409, timeout=60)
    recorded_fuel = client.call("volatility-marks/record", fuel_vol, timeout=60)
    assert [
        (m["month"], m["revision"], m["changed"]) for m in recorded_fuel["marks"]
    ] == [("2021-02", 1, True)], recorded_fuel
    recorded_corr = client.call("correlation-marks/record", pair_corr, timeout=60)
    assert [
        (m["month"], m["revision"], m["changed"]) for m in recorded_corr["marks"]
    ] == [("2021-02", 1, True)], recorded_corr
    client.call("profile", {"profile": "trader"})
    read = client.call(
        "curve-marks/read",
        {
            "context": context,
            "definitionRevisionId": manifest["revisionId"],
            "curves": ["local_power", "local_gas"],
            "months": ["2021-02", "2021-03"],
        },
        timeout=60,
    )
    vol_by_curve = {
        (m["curve"], m["month"]): (int(m["revision"]), m["volatility"])
        for m in read["volatilities"]
    }
    assert vol_by_curve == {
        ("local_power", "2021-02"): (1, "0.6"),
        ("local_gas", "2021-02"): (1, "0.45"),
    }, read
    assert [
        (m["month"], int(m["revision"]), m["correlation"]) for m in read["correlations"]
    ] == [("2021-02", 1, "0.8")], read
    valued = client.call("heat-rate-calls/get", selected, timeout=60)["position"]
    assert valued["unavailableReason"] is None and valued["presentValue"] == legacy_value, valued
    client.select_inputs(client.observed_inputs[legacy_cut])
    historic=client.call('heat-rate-calls/get', {'context':retained_legacy,'tradeId':saved['tradeId']}, timeout=60)['position']
    assert historic['presentValue']==legacy_value, historic
    client.call("profile", {"profile": "editor"})
    raised_power = vol_mark("local_power", 1, "0.75")
    assert (
        client.call("volatility-marks/record", raised_power, timeout=60)["marks"][0][
            "revision"
        ]
        == 2
    )
    repeated_power = vol_mark("local_power", 2, "0.6")
    receipt = client.call("volatility-marks/record", repeated_power, timeout=60)
    assert receipt["marks"] == [{**recorded_power["marks"][0], "changed": False}], (
        receipt
    )
    client.call('profile', {'profile': 'trader'})
    unchanged=client.call('heat-rate-calls/get', selected, timeout=60)['position']
    assert unchanged['presentValue']==legacy_value, unchanged
    client.call('profile', {'profile': 'editor'})
    raised_legacy=dict(marks, operationId=str(uuid4()), marks=[mark(1,'0.9','0.45','0.8')])
    assert client.call('spread-marks/record', raised_legacy, timeout=60)['marks'][0]['revision']==2
    repeated_legacy=dict(marks, operationId=str(uuid4()), marks=[mark(2,'0.6','0.45','0.8')])
    assert client.call('spread-marks/record', repeated_legacy, timeout=60)['marks']==[{**recorded['marks'][0], 'changed':False}]
    client.call('profile', {'profile': 'trader'})
    revalued = client.call('heat-rate-calls/get', selected, timeout=60)['position']
    assert Fraction(revalued['presentValue']) > Fraction(valued['presentValue']), (valued['presentValue'], revalued['presentValue'])
    client.select_inputs(client.observed_inputs[legacy_cut])
    historic=client.call('heat-rate-calls/get', {'context':retained_legacy,'tradeId':saved['tradeId']}, timeout=60)['position']
    assert historic['presentValue']==legacy_value, historic
    sold = deepcopy(command); sold['operationId'] = str(uuid4()); sold['terms']['quantity'] = '-50'
    written = client.call('heat-rate-calls/book', sold, timeout=60)
    assert written['changed'] and written['tradeId'] != saved['tradeId'] and written['instrumentId'] == saved['instrumentId'] and written['bindingId'] != saved['bindingId'], (saved, written)
    book_b = 'd1000000-0000-0000-0000-000000000002'
    cross_book_cmd = deepcopy(command); cross_book_cmd.update(operationId=str(uuid4()), bookId=book_b); cross_book_cmd['terms']['quantity'] = '25'
    cross_book = client.call('heat-rate-calls/book', cross_book_cmd, timeout=60)
    assert cross_book['changed'] and cross_book['instrumentId'] == saved['instrumentId'] and cross_book['bindingId'] not in (saved['bindingId'], written['bindingId']), cross_book
    short = client.call('heat-rate-calls/get', dict(context=context, tradeId=written['tradeId']), timeout=60)['position']
    assert short['direction'] == 'sell' and Fraction(short['presentValue']) == -Fraction(revalued['presentValue']), short
    workspace = dict(snapshotId=frame, convention='trading_workspace_v1', knowledgeMode='current')
    facts = client.call('trading/positions', dict(context=workspace, bookIds=[command['bookId'], book_b], portfolioIds=[], offset=0, limit=64), timeout=60)['positions']
    listed = {p['tradeId']: (p['instrumentType'], p['bookedQuantity'], p['bindingId']) for p in facts}
    assert listed[saved['tradeId']] == ('heat_rate_call', '50', saved['bindingId']), listed
    assert listed[written['tradeId']] == ('heat_rate_call', '-50', written['bindingId']), listed
    assert listed[cross_book['tradeId']] == ('heat_rate_call', '25', cross_book['bindingId']), listed
    holding = client.call('trading/position', dict(context=workspace, tradeId=saved['tradeId'], bindingId=saved['bindingId'], revision=1,
        instrumentType='heat_rate_call'), timeout=60)['holding']
    assert holding['presentValue'] == revalued['presentValue'] and holding['fixedPrice'] == '3' and holding['unavailableReason'] is None, holding
    assert holding['instrumentId'] == saved['instrumentId'] and holding['bindingId'] == saved['bindingId'], holding
    blotter_all = client.call('trading/blotter', dict(context=workspace, view=dict(mode='trades', bookIds=[command['bookId'], book_b], portfolioIds=[], groupBy=[], measures=[], pivotConvention=None)), timeout=60)['holdings']
    hrc_blotter = {h['tradeId']: h for h in blotter_all if h['instrumentType'] == 'heat_rate_call'}
    assert Fraction(hrc_blotter[saved['tradeId']]['presentValue']) == Fraction(revalued['presentValue']), hrc_blotter
    assert Fraction(hrc_blotter[written['tradeId']]['presentValue']) == -Fraction(revalued['presentValue']), hrc_blotter
    assert Fraction(hrc_blotter[cross_book['tradeId']]['presentValue']) * 2 == Fraction(revalued['presentValue']), hrc_blotter
    # Cross-book portfolio risk over all three trades evaluates the shared unit strip once per scenario (D516).
    client.call('profile', {'profile': 'risk'})
    risk_scope = dict(context=workspace, bookIds=[command['bookId'], book_b], portfolioIds=[],
        tradeIds=[saved['tradeId'], written['tradeId'], cross_book['tradeId']])
    risk_catalog = client.call('portfolio/risk/catalog', risk_scope, timeout=60)
    assert len(risk_catalog['factors']) >= 1, risk_catalog
    risk_request = dict(**risk_scope, detail='holdings', convention=risk_catalog['convention'],
        numericalPolicy=risk_catalog['numericalPolicy'], pricingPolicy=risk_catalog['pricingPolicy'], stress=[],
        bumps=[dict(factor=risk_catalog['factors'][0]['factor'], size='0.1', convention=risk_catalog['bumpConvention'])])
    risk_request['context'] = dict(workspace, knowledgeMode='retained', contextId=risk_catalog['context']['contextId'])
    report = client.call('portfolio/risk', risk_request, timeout=60)
    assert report['heldInstruments'] == 1, report['heldInstruments']
    assert report['work']['unitPricerCalls'] == 3 and report['work']['repeatedInstrumentReferences'] == 2, report['work']
    totals_by_book = {t['bookId']: t['values'] for t in report['factors'][0]['totals']}
    assert Fraction(totals_by_book[command['bookId']]['base']) == 0 and Fraction(totals_by_book[command['bookId']]['delta']) == 0, totals_by_book
    assert Fraction(totals_by_book[book_b]['base']) * 2 == Fraction(revalued['presentValue']), (totals_by_book[book_b], revalued['presentValue'])
    if run_worker is not None:
        legacy_submission={'requestId':str(uuid4()),'request':risk_request}
        legacy_job=client.call('portfolio/risk/jobs',legacy_submission,timeout=60)
        malformed=deepcopy(legacy_submission);malformed['request']['pricingPolicy']['heatRateCalls']=None
        refused=client.call('portfolio/risk/jobs',malformed,expected=422,timeout=60)
        assert refused['code']=='portfolio_policy', refused
        run_worker()
        legacy_done=client.call(f"portfolio/risk/jobs/{legacy_job['id']}",timeout=60)
        assert legacy_done['state']=='completed',legacy_done
        assert legacy_done['result']['factors']==report['factors'], (legacy_done['result']['factors'],report['factors'])
    # Explicit direct binding is a retained input even without volatility shocks.
    client.call('profile', {'profile':'approver'})
    owner={'catalogId':manifest['catalogId'],'definitionRevisionId':manifest['revisionId'],'curveCode':'local_power'}
    binding_setup=client.call('curve-vol-surface-bindings/setup',{'snapshotId':frame,'owners':[owner]},timeout=60)
    binding=client.call('curve-vol-surface-bindings/record',{'context':binding_setup['context'],'asOf':binding_setup['asOf'],
        'command':{'requestId':str(uuid4()),'owner':owner,'expectedRevision':0,'sourceMode':'direct_curve_marks_v1',
            'product':None,'coordinateRule':None,'sliceMatchingRule':None,'effectiveAt':None,'reason':'Synthetic explicit direct source'}},timeout=60)
    assert binding['changed'] and binding['sourceMode']=='direct_curve_marks_v1', binding
    client.call('profile', {'profile':'risk'})
    # The new unified curve source is selected explicitly, never inferred from mark availability.
    setup=client.call('portfolio/risk/setup',risk_scope,timeout=60)
    unified=next(c['pricingPolicy'] for c in setup['pricingPolicies'] if c['id']=='curve-heat-rate-v1')
    unified_scope={**risk_scope,'pricingPolicy':unified}
    unified_catalog=client.call('portfolio/risk/catalog',unified_scope,timeout=60)
    cv_targets={t['curveCode']:t for t in unified_catalog.get('curveVolTargets',[])}
    assert {'local_power','local_gas'} <= set(cv_targets), cv_targets
    risk_request={**risk_request,'pricingPolicy':unified,'context':dict(workspace,knowledgeMode='retained',contextId=unified_catalog['context']['contextId'])}
    risk_catalog=unified_catalog
    unified_report=client.call('portfolio/risk',risk_request,timeout=60)
    unified_totals={t['bookId']:t['values'] for t in unified_report['factors'][0]['totals']}
    assert Fraction(unified_totals[book_b]['base']) < Fraction(totals_by_book[book_b]['base']), (unified_totals,totals_by_book)
    if run_worker is not None:
        correct=client.call('portfolio/risk/jobs',{'requestId':str(uuid4()),'request':risk_request},timeout=60)
        run_worker()
        correct_done=client.call(f"portfolio/risk/jobs/{correct['id']}",timeout=60)
        assert correct_done['state']=='completed',correct_done
        catalog,tenant,workspace_id=(manifest[k] for k in ('catalogId','tenantId','workspaceId'))
        token=query(f"SET SESSION AUTHORIZATION preview_authenticator;SELECT security.issue_context('https://preview.invalid','risk','human_interactive','{tenant}','{workspace_id}',NULL,'preview_runtime',60);")
        # Read the synthetic fixture as the test owner; the runtime role may submit
        # a job but is deliberately not granted direct access to risk.jobs.
        retained=json.loads(query(f"SELECT json_build_object('context',context_id,'revision',revision_id,'valuationAt',valuation_at,'businessOn',input_business_on,'knownAt',input_known_at,'request',request,'frame',frame)::text FROM risk.jobs WHERE id='{correct['id']}';"))
        assert any(pin['curveCode']=='local_power' and pin['bindingId']==binding['id']
            for pin in retained['frame']['curveVolSurfaceBindings']), retained['frame']['curveVolSurfaceBindings']
        retained['frame'].pop('curveVolSurfaceBindings')
        retained['frame'].pop('volSurfaceBindings',None)
        def sql_json(value):
            return "'" + json.dumps(value, separators=(',', ':')).replace("'", "''") + "'::jsonb"
        bad_id=str(uuid4())
        submitted=query(f"SET SESSION AUTHORIZATION preview_runtime;BEGIN;SELECT security.use_context('{token}');"
            f"SELECT security.resolve_operation_context('{catalog}','{retained['businessOn']}','{retained['knownAt']}');"
            f"SELECT security.use_market_context('{catalog}','{retained['context']}'),security.use_trading_context('{catalog}','{retained['valuationAt']}');"
            f"SELECT risk.submit('{catalog}','{bad_id}','{retained['context']}','{retained['revision']}','{retained['valuationAt']}',{sql_json(retained['request'])},{sql_json(retained['frame'])})::text;COMMIT;")
        malformed=json.loads(submitted.splitlines()[-1]);malformed_id=malformed['jobId']
        run_worker()
        refused_job=client.call(f'portfolio/risk/jobs/{malformed_id}',timeout=60)
        assert refused_job['state']=='failed' and refused_job['error']['code']=='risk_job_input' and refused_job.get('result') is None,refused_job
        print('PASS heat-rate worker refuses a native price-risk job that omits its required retained binding',flush=True)
    vol_request = {
        **risk_request,
        "bumps": [],
        "volatilityBumps": [
            {
                "target": cv_targets["local_power"]["target"],
                "basis": "absolute",
                "size": "0.01",
                "convention": risk_catalog["volatilityBumpConventions"]["absolute"],
            },
            {
                "target": cv_targets["local_power"]["buckets"][0]["target"],
                "basis": "absolute",
                "size": "0.01",
                "convention": risk_catalog["volatilityBumpConventions"]["absolute"],
            },
            {
                "target": cv_targets["local_gas"]["target"],
                "basis": "absolute",
                "size": "0.01",
                "convention": risk_catalog["volatilityBumpConventions"]["absolute"],
            },
        ],
    }
    vol_report = client.call("portfolio/risk", vol_request, timeout=60)
    settings_editor = PreviewClient(client.url)
    settings_editor.bootstrap()
    settings_editor.call("profile", {"profile": "editor"})
    configured_sources = []
    for curve in ("local_power", "local_gas"):
        source_owner = {
            "catalogId": manifest["catalogId"],
            "definitionRevisionId": terms["definitionRevisionId"],
            "curveCode": curve,
        }
        opened = settings_editor.call(
            "curve-vol-shock-defaults/setup",
            {"snapshotId": frame, "owners": [source_owner]},
        )
        source = settings_editor.call(
            "curve-vol-shock-defaults/record",
            {
                "context": opened["context"],
                "asOf": opened["asOf"],
                "command": {
                    "requestId": str(uuid4()),
                    "owner": source_owner,
                    "expectedRevision": opened["states"][0]["headRevision"],
                    "default": {"basis": "absolute", "amount": "0.01"},
                    "effectiveAt": None,
                    "reason": "Synthetic curve-volatility risk settings",
                },
            },
        )
        configured_sources.append(source["id"])
    refreshed = client.call(
        "portfolio/risk/catalog",
        {**risk_scope, "context": workspace, "pricingPolicy": unified},
        timeout=60,
    )
    configured_vol = {
        **vol_request,
        "context": dict(
            workspace,
            knowledgeMode="retained",
            contextId=refreshed["context"]["contextId"],
        ),
        "volatilityBumps": [
            {
                **b,
                "size": "",
                "settings": {
                    "version": "configured_volatility_risk_v1",
                    "selection": "configured",
                },
            }
            for b in vol_request["volatilityBumps"]
        ],
    }
    configured_report = client.call("portfolio/risk", configured_vol, timeout=60)
    assert configured_report["volatilityFactors"] == vol_report["volatilityFactors"]
    assert all(
        r["curveSource"]["id"] in configured_sources
        and r["surfaceSource"] is None
        and len(r["inputIds"]) == len(set(r["inputIds"]))
        for r in configured_report["volatilitySettings"]["factors"]
    )
    if run_worker is not None:
        queued = client.call(
            "portfolio/risk/jobs",
            {"requestId": str(uuid4()), "request": configured_vol},
            timeout=60,
        )
        run_worker()
        replayed = client.call(f"portfolio/risk/jobs/{queued['id']}", timeout=60)
        assert replayed["state"] == "completed", replayed
        assert (
            replayed["result"]["volatilityFactors"]
            == configured_report["volatilityFactors"]
        )
        assert (
            replayed["result"]["volatilitySettings"]
            == configured_report["volatilitySettings"]
        )
    print('PASS configured power/fuel volatility families: exact independent sources, monthly and parallel targets, deduplicated inputs and worker replay',flush=True)
    power_whole_vf = next(
        vf
        for vf in vol_report["volatilityFactors"]
        if vf["curveCode"] == "local_power" and vf.get("bucketMonth") is None
    )
    power_feb_vf = next(
        vf
        for vf in vol_report["volatilityFactors"]
        if vf["curveCode"] == "local_power" and vf.get("bucketMonth") == "2021-02"
    )
    gas_whole_vf = next(
        vf
        for vf in vol_report["volatilityFactors"]
        if vf["curveCode"] == "local_gas" and vf.get("bucketMonth") is None
    )
    power_vega_b = Fraction(
        next(
            t["values"]["vega"]
            for t in power_whole_vf["totals"]
            if t["bookId"] == book_b
        )
    )
    power_feb_vega_b = Fraction(
        next(
            t["values"]["vega"] for t in power_feb_vf["totals"] if t["bookId"] == book_b
        )
    )
    fuel_vega_b = Fraction(
        next(
            t["values"]["vega"] for t in gas_whole_vf["totals"] if t["bookId"] == book_b
        )
    )
    assert power_vega_b > 0 and power_vega_b == power_feb_vega_b and fuel_vega_b != 0, (
        power_vega_b,
        power_feb_vega_b,
        fuel_vega_b,
    )
    joint_caps = risk_catalog["joint"]
    tol = {"absolute": "100", "relative": "0.5"}
    hrc_vanna = client.call(
        "portfolio/risk",
        {
            **risk_request,
            "bumps": [],
            "joint": {
                "convention": joint_caps["convention"],
                "scenarios": None,
                "derivatives": {
                    "convention": joint_caps["derivativeConvention"],
                    "axes": [
                        {
                            "id": "px",
                            "bump": {
                                "factor": risk_catalog["factors"][0]["factor"],
                                "size": "0.5",
                                "convention": joint_caps["bumpConvention"],
                            },
                            "deltaTolerance": tol,
                            "gammaTolerance": tol,
                        },
                        {
                            "id": "pwr_vol",
                            "volatilityBump": {
                                "target": cv_targets["local_power"]["target"],
                                "basis": "absolute",
                                "size": "0.01",
                                "convention": joint_caps["volatilityBumpConventions"][
                                    "absolute"
                                ],
                            },
                            "deltaTolerance": tol,
                            "gammaTolerance": tol,
                        },
                    ],
                    "mixed": [
                        {
                            "id": "hrc_vanna",
                            "firstAxis": "px",
                            "secondAxis": "pwr_vol",
                            "tolerance": tol,
                        }
                    ],
                },
            },
        },
        timeout=60,
    )
    hrc_vanna_d = next(
        d for d in hrc_vanna["joint"]["derivatives"] if d["id"] == "hrc_vanna"
    )
    assert (
        hrc_vanna_d["measure"] == "vanna" and hrc_vanna_d["measureLabel"] == "Vanna"
    ), hrc_vanna_d
    if run_worker is not None:
        queued_vol = client.call(
            "portfolio/risk/jobs",
            {"requestId": str(uuid4()), "request": vol_request},
            timeout=60,
        )
        run_worker()
        replayed_vol = client.call(
            f"portfolio/risk/jobs/{queued_vol['id']}", timeout=60
        )
        assert (
            replayed_vol["state"] == "completed"
            and replayed_vol["result"]["volatilityFactors"]
            == vol_report["volatilityFactors"]
        ), (replayed_vol.get("state"), replayed_vol.get("error"))
    client.call('profile', {'profile': 'trader'})
    print(
        "PASS heat-rate call HTTP: legacy and explicit curve marks remain distinct; historical reads, risk replay, bucket vegas and Joint Vanna preserve their selected sources",
        flush=True,
    )
    # February power starts before the first February gas day. One daily exercise
    # cannot select two different monthly gas contracts without a contractual lag.
    mode = "gas_day_0900_central_v1"
    assert mode in choices["fuelDateModes"]

    def gas_ticket(
        change: Mapping[str, object], start: str = "2021-02-01"
    ) -> dict[str, object]:
        base = terms["exerciseRule"]
        assert isinstance(base, dict)
        updated = dict(terms, deliveryFrom=start, exerciseRule={**base, **change})
        return dict(command, operationId=str(uuid4()), terms=updated)

    ambiguous = gas_ticket({"fuelDateMode": mode})
    refused = client.call("heat-rate-calls/book", ambiguous, expected=422, timeout=60)
    assert refused["code"] == "heat_rate_call_schedule", refused
    # HTTP binding and managed schedule preparation both precede native admission.
    # Reuse the saved exercises as a positive control for the database checks.
    prepared = {
        "instrumentId": str(uuid4()),
        "exercises": [
            {
                "deliveryDay": row["delivery_day"],
                "exerciseAt": row["exercise_at"],
                "paymentAt": row["payment_at"],
                "energyPerUnit": row["energy_per_unit"],
                "powerContractId": row["power_contract_id"],
                "fuelContractId": row["fuel_contract_id"],
            }
            for row in exercises
        ],
    }

    def native_booking(ticket: dict[str, object]) -> str:
        body = dict(ticket, convention=context["convention"], operationId=str(uuid4()))
        del body["context"]
        return runtime_query(
            query,
            manifest,
            f"SELECT security.book_heat_rate_call('{manifest['catalogId']}',"
            f"{literal(body)},{literal(prepared)},'2020-12-15T16:00:00Z');",
            commit=False,
        )

    control = json.loads(native_booking(gas_ticket({})))
    assert not control["changed"] and control["tradeId"] == saved["tradeId"], control

    def native_refusal(ticket: dict[str, object], code: str) -> None:
        try:
            native_booking(ticket)
        except RuntimeError as error:
            assert code in str(error).split(), error
        else:
            raise AssertionError(f"Native heat-rate call booking expected {code}")

    # The original schedule has February gas throughout. It cannot settle the
    # split block by assumption or satisfy an explicit prior-day index.
    native_refusal(ambiguous, "heat_rate_call_contract")
    flow = gas_ticket({"fuelDateMode": mode, "gasIndexLagDays": 1})
    native_refusal(flow, "heat_rate_call_contract")
    for change, status, code in (
        ({"gasIndexLagDays": 1}, 422, "heat_rate_call_terms"),
        ({"fuelDateMode": "unknown"}, 422, "heat_rate_call_terms"),
        ({"fuelDateMode": mode, "gasIndexLagDays": -1}, 422, "heat_rate_call_schedule"),
        ({"fuelDateMode": mode, "gasIndexLagDays": 0.5}, 400, "request_format"),
    ):
        # Avoid a second reason for a schedule refusal at the month boundary.
        invalid = gas_ticket(change, "2021-02-02")
        refused = client.call(
            "heat-rate-calls/book", invalid, expected=status, timeout=60
        )
        assert refused["code"] == code, (change, refused)
        native_refusal(gas_ticket(change), "heat_rate_call_input")
    print(
        "PASS HR-14 HTTP and native booking refuse invalid gas index modes and lags",
        flush=True,
    )
    prior = client.call("heat-rate-calls/book", flow, timeout=60)
    assert prior["instrumentId"] != saved["instrumentId"]
    assert client.call("heat-rate-calls/book", flow, timeout=60) == prior
    reopened = client.call(
        "heat-rate-calls/get",
        {"context": context, "tradeId": prior["tradeId"]},
        timeout=60,
    )
    assert reopened["fuelDateMode"] == mode and reopened["gasIndexLagDays"] == 1
    dated = reopened["exercises"]
    january = query(f"""SELECT k.id FROM market_data.contracts k JOIN market_data.curve_members m
        ON (m.catalog_id,m.revision_id,m.contract_id)=(k.catalog_id,k.revision_id,k.id)
        WHERE k.catalog_id='{manifest["catalogId"]}' AND k.revision_id='{manifest["revisionId"]}'
        AND m.curve_code='local_gas' AND k.delivery_from='2021-01-01'""")
    assert january and dated == [
        dict(exercises[0], fuel_contract_id=january),
        *exercises[1:],
    ], dated
    flow = gas_ticket({"fuelDateMode": mode, "gasIndexLagDays": 0})
    zero = client.call("heat-rate-calls/book", flow, timeout=60)
    assert zero["instrumentId"] not in (prior["instrumentId"], saved["instrumentId"])
    direct = client.call(
        "heat-rate-calls/get",
        {"context": context, "tradeId": zero["tradeId"]},
        timeout=60,
    )
    assert direct["gasIndexLagDays"] == 0 and direct["exercises"] == exercises
    flow = gas_ticket({"fuelDateMode": mode}, "2021-02-02")
    same = client.call("heat-rate-calls/book", flow, timeout=60)
    inferred = client.call(
        "heat-rate-calls/get",
        {"context": context, "tradeId": same["tradeId"]},
        timeout=60,
    )
    assert inferred["fuelDateMode"] == mode and inferred.get("gasIndexLagDays") is None
    assert inferred["exercises"] == [
        dict(row, ordinal=i) for i, row in enumerate(exercises[1:])
    ]
    print(
        "PASS HR-14 HTTP booking and read retain January fuel for February power with a one-day lag and refuse an ambiguous daily index",
        flush=True,
    )
    return dict(bought=saved['tradeId'], written=written['tradeId'], crossBook=cross_book['tradeId'])
