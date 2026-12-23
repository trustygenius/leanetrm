"""Independent mixed-instrument acceptance in an owned disposable preview."""
from fractions import Fraction
from pathlib import Path
from uuid import uuid4
from preview_client import PreviewClient
from seed_demo_instruments import seed_heat_rates, seed_ppas
from seed_preview_positions import BOOKS
from seed_preview_ppa import seed_ppa


def run_checks(url, manifest, query, *, run_worker, owned_root, run_id, psql, environment):
    seed_ppa(url, manifest)
    c = PreviewClient(url)
    c.bootstrap()
    c.call('profile', {'profile': 'trader'})
    ppas = seed_ppas(c, manifest)
    assert len(ppas) == 5 and seed_ppas(c, manifest) == ppas
    frame = next(f for f in c.call('workspace')['frames'] if f['at'].startswith('2020-12-18T16:00:00'))
    context = dict(snapshotId=frame['id'], convention='trading_workspace_v1', knowledgeMode='current')
    view = dict(mode='trades', bookIds=[BOOKS[1]], portfolioIds=[], groupBy=[], measures=[], pivotConvention=None, priceNumericalPolicy=None)
    only = c.call('trading/workspace', dict(context=context, view=view, bookingCatalog='directory', summaries=[]))
    assert len(only['blotter']['holdings']) == 5 and all(r['instrumentType'] == 'ppa' for r in only['blotter']['holdings'])
    print('PASS PPA-only directory cannot take the empty futures/swap shortcut', flush=True)
    from check_blotter_read_work import run_checks as check_work
    check_work(c, context, view, query, owned_root)
    original_context = {**context, 'knowledgeMode': 'retained', 'contextId': only['catalog']['context']['contextId']}
    from seed_preview_positions import seed_positions
    from seed_preview_swaps import seed_swaps
    seed_positions(url, run_id, owned_root)
    swaps = seed_swaps(url, run_id, owned_root)
    heat = seed_heat_rates(c)
    assert len(heat) == 8 and seed_heat_rates(c) == heat
    workspace = c.call('trading/workspace', dict(context=context, view=view, bookingCatalog='directory', summaries=[]))
    rows = workspace['blotter']['holdings']
    assert len(rows) == 33 and {r['instrumentType'] for r in rows} == {'future', 'financial_swap', 'heat_rate', 'ppa'}
    print('PASS all eight heat-rate and five PPA bindings appear in the shared blotter', flush=True)
    check_trade_queries(c, context, view, {trade['tradeId'] for trade in swaps})
    from check_blotter_stream import run_checks as check_stream
    scope = {'bookIds': view['bookIds'], 'portfolioIds': []}
    before = c.call('trading/directory', {**original_context, 'tradeChoices': scope})
    assert before['tradeChoices']['instrumentTypes'] == ['ppa']
    for kind in ('future', 'financial_swap', 'heat_rate', 'ppa'):
        filtered = {**view, 'tradeFilters': {'indexes': [], 'instrumentTypes': [kind], 'commodities': []}}
        result = c.call('trading/blotter', {'context': context, 'view': filtered})
        assert {r['bindingId'] for r in result['holdings']} == {r['bindingId'] for r in rows if r['instrumentType'] == kind}
        if kind not in ('financial_swap', 'heat_rate'):
            assert result['work']['swapValuations'] == 0
    # The same booked scope at this close includes the original weekday futures.
    # A historical cutoff from before their booking must never acquire those rows.
    for selected, revision, expected in (
        (context, 'original', {r['bindingId'] for r in rows if r['instrumentType'] == 'future'}),
        (context, 'amended', set()),
        (original_context, 'original', set()),
    ):
        criteria = {'indexes': [], 'instrumentTypes': ['future'], 'commodities': [],
                    'stages': ['active'], 'revisions': [revision]}
        page = c.call('trading/positions', {**scope, 'context': selected, 'tradeFilters': criteria, 'offset': 0, 'limit': 64})
        report = c.call('trading/blotter', {'context': selected, 'view': {**view, 'tradeFilters': criteria}})
        assert {p['bindingId'] for p in page['positions']} == expected == {r['bindingId'] for r in report['holdings']}
    print('PASS active and revision criteria agree for booking facts and valued rows at both cutoffs', flush=True)
    print('PASS choices respect the retained cutoff and a type query values only its selected bindings', flush=True)
    check_stream(c, context, view, rows, original_context, query, psql, environment, Path(owned_root)/'app.log')
    from check_position_facts import run_checks as check_facts
    check_facts(c,context,view,rows,query,psql,environment,owned_root)
    from check_position_details import run_checks as check_details
    c.select_inputs(only['catalog']['context'])
    check_details(c,context,view,rows,query,original_context,owned_root)
    assert all((r['executionPnl'] if r['instrumentType'] == 'future' else r['presentValue']) is not None for r in rows)
    ppa_rows = [r for r in rows if r['instrumentType'] == 'ppa']
    assert all(r['measure'] == 'ppa_value_excluding_overdue' and r['pendingActuals'] == 'estimate_until_actual_v1' and r['overdueKnown'] == '0' for r in ppa_rows)
    context.update(knowledgeMode='retained', contextId=workspace['catalog']['context']['contextId'])
    c.call('profile', {'profile': 'risk'})
    c.select_inputs(only['catalog']['context'])
    c.select_inputs(workspace['catalog']['context'])
    earlier = c.call('portfolio/risk/catalog', dict(context=original_context, bookIds=[BOOKS[1]], portfolioIds=[]))
    assert {m['measure'] for m in earlier['measures']} == {'ppa_value_excluding_overdue'}
    print('PASS retained PPA-only context excludes later futures, swaps and heat-rate bookings', flush=True)
    catalog = c.call('portfolio/risk/catalog', dict(context=context, bookIds=[BOOKS[1]], portfolioIds=[]))
    factor = next(f for f in catalog['factors'] if 'future' in f['curves'] and f['deliveryFrom'] == '2021-01-01')
    request = dict(context=context, bookIds=[BOOKS[1]], portfolioIds=[], bumps=[dict(factor=factor['factor'], size='0.1', convention=catalog['bumpConvention'])],
                   convention=catalog['convention'], numericalPolicy=catalog['numericalPolicy'], pricingPolicy=catalog['pricingPolicy'], stress=[])
    report = c.call('portfolio/risk', request)
    positions = report['factors'][0]['positions']
    assert len(positions) == 33 and not report['excludedPositions']
    assert {p['bindingId']: Fraction(p['values']['base']) for p in positions} == {r['bindingId']: Fraction(r['executionPnl'] if r['instrumentType'] == 'future' else r['presentValue']) for r in rows}
    first = next(r for r in rows if r['tradeId'] == heat[0]['tradeId'])
    moved = next(p for p in positions if p['bindingId'] == first['bindingId'])
    assert Fraction(moved['values']['upPnl']) == -700 and Fraction(moved['values']['gamma']) == 0
    assert all(Fraction(p['values']['upPnl']) == 0 for p in positions if p['instrumentType'] == 'ppa')
    receipts = report['inputs']['ppaReceipts']
    assert report['ppaMeasures'] and len(receipts) == 1 and receipts[0]['pending'] == 'estimate_until_actual_v1'
    print('PASS shared risk values every binding, preserves PPA measures and reprices the explicit heat rate', flush=True)
    from check_ppa_risk_custody import run_checks as custody
    custody(c, query, manifest, request, ppas[0]['tradeId'])
    from check_trade_risk import selected_scope
    selected_scope(c,request,ppas[0]['tradeId'],report,run_worker=run_worker)
    selected_scope(c,request,heat[0]['tradeId'],report,run_worker=run_worker)
    job = c.call('portfolio/risk/jobs', dict(requestId=str(uuid4()), request=request))
    run_worker()
    completed = c.call('portfolio/risk/jobs/' + job['id'])
    assert completed['state'] == 'completed', completed
    assert completed['result']['factors'] == report['factors']
    print('PASS retained worker reproduces the mixed report with identical factors and exact values', flush=True)


def check_trade_queries(client, context, view, swaps):
    def choices(book):
        scope = {'bookIds': [book], 'portfolioIds': []}
        response = client.call('trading/directory', {**context, 'tradeChoices': scope})
        assert 'holdings' not in response and 'positions' not in response
        return response['tradeChoices']

    a, b = (choices(book) for book in BOOKS)
    assert a['instrumentTypes'] == ['future'] and 'financial_swap' in b['instrumentTypes'], (a, b)
    assert {'test_power', 'test_gas'} <= {c['code'] for c in b['commodities']}
    indexes = [i['code'] for i in b['indexes']]
    assert len(set(indexes)) == len(indexes) >= 2, b
    assert any(code not in {i['code'] for i in a['indexes']} for code in indexes)

    def matches_for(codes, commodities):
        filters = {'indexes': codes, 'instrumentTypes': ['financial_swap'], 'commodities': commodities}
        scoped = {**view, 'bookIds': [BOOKS[1]], 'tradeFilters': filters}
        report = client.call('trading/blotter', {'context': context, 'view': scoped})
        page = client.call('trading/positions', {'context': context, 'bookIds': [BOOKS[1]], 'portfolioIds': [],
                                                'tradeFilters': filters, 'offset': 0, 'limit': 64})
        matches = {r['tradeId'] for r in report['holdings']}
        assert page['total'] == len(matches) == report['work']['swapTrades']
        assert matches == {r['tradeId'] for r in page['positions']}
        return matches

    power = matches_for(indexes, ['test_power'])
    gas = matches_for(indexes, ['test_gas'])
    assert len(power) == len(gas) == 8 and power | gas == swaps, (power, gas, swaps)
    assert not matches_for(['unused_index'], [])
    assert set().union(*(matches_for([code], []) for code in indexes)) == swaps
    print('PASS traded indexes, instrument types and commodities select identical booked and valued trades', flush=True)
