"""End-to-end HTTP + risk-worker checks for D512 Increment 2 (D514):
- Product volatility surface bindings (/api/vol-surface-bindings/*) governed without ReadTrades,
- Explicit opt-in vol_surface_bound_v1 keeping option_implied_volatility_held_v1 as default,
- Exact refusals: vol_surface_binding_missing, vol_surface_missing, vol_surface_solver_policy, vol_surface_stale, option_policy,
- Bit-for-bit parity of base PV and sticky-strike shocked risk (up/down P&L, delta, gamma) with CalibrationTreePrices == 0,
- Exact worker replay pinning (risk.job_vol_surfaces + risk.read_job_vol_surfaces) immune to later binding changes and refits."""
import json
from collections.abc import Callable, Generator
from contextlib import contextmanager
from datetime import datetime
from decimal import Decimal
from uuid import uuid4
from preview_client import PreviewClient
from check_futures_option_lifecycle import side_lots
from preview_fixture import futures_brokers

OPTION = 'futures_option_premium_v1'
TRADING = 'trading_workspace_v1'
MODEL = 'smile_quadratic_log_moneyness_v1'
CRR = 'american_futures_option_crr_v1'
LEISEN_REIMER = 'american_futures_option_leisen_reimer_v1'
SENSITIVITY_POLICY = 'option_sensitivities_layers_v1'
UTC = {'code': 'UTC', 'kind': 'fixed_offset', 'fixedOffsetSeconds': 0, 'ianaZone': None, 'tzdbVersion': None}
SENSITIVITIES = {
    'policy': SENSITIVITY_POLICY,
    'bump': {'ticks': 1, 'priceSteps': 2, 'absoluteTolerance': '0.000001',
             'deltaRelativeTolerance': '0.15', 'gammaRelativeTolerance': '0.1'},
    'volatilityBump': '0.01',
    'clock': UTC,
}
DAY = '2026-10-16'
FALLBACK_SERIES = 'nymex_on_20261201_c2.00'
SOLVED_ON_SERIES = 'nymex_on_20261201_c3.25'
SOLVED_LO_SERIES = 'nymex_lo_20270101_p58.00'
PAYMENT_DATE = '2026-10-19'
TIMEOUT = 300
# The catalog-keyed tables security.vol_surface_inputs_revised joins to find later revisions.
SURFACE_INPUT_TABLES = (
    "market_data.observations",
    "market_data.knowledge_events",
    "trading.vol_surface_inputs",
)


@contextmanager
def statistics_predating_catalog(
    query: Callable[[str], str], catalog: str, tables: tuple[str, ...]
) -> Generator[None]:
    """Recreate the planner statistics ANALYZE left before the catalog's rows existed.

    A table with other catalogs' rows gets their row count, their share of its
    pages and their catalog_id frequencies, so this catalog is absent from its
    statistics; its other columns keep their current statistics. A table holding
    only this catalog's rows reads as never analyzed. Autovacuum is held off on
    the tables meanwhile; afterwards each is analyzed and its option restored.
    """
    names = "ARRAY[" + ",".join(f"'{t}'" for t in tables) + "]::regclass[]"
    options = json.loads(
        query(
            "SELECT json_object_agg(c.oid::regclass,(SELECT o FROM unnest(c.reloptions)o WHERE o LIKE 'autovacuum_enabled=%')) "
            f"FROM pg_class c WHERE c.oid=ANY({names});"
        )
    )
    # Setting the option waits for maintenance running on these tables, and
    # autovacuum reads it again before each table it starts.
    query(
        "BEGIN;"
        + "".join(f"ALTER TABLE {t} SET(autovacuum_enabled=false);" for t in tables)
        + "COMMIT;"
    )
    try:
        listed = {}
        for table in tables:
            schema, name = table.split(".")
            others = json.loads(
                query(
                    "SELECT coalesce(json_agg(json_build_array(catalog_id,n) ORDER BY n DESC,catalog_id),'[]') "
                    f"FROM(SELECT catalog_id,count(*) n FROM {table} WHERE catalog_id<>'{catalog}' GROUP BY catalog_id)f;"
                )
            )
            listed[table] = sorted(c for c, _ in others) or None
            if not others:
                query(
                    f"SELECT pg_clear_relation_stats('{schema}','{name}');"
                    f"SELECT pg_clear_attribute_stats('{schema}','{name}',attname::text,false) FROM pg_attribute "
                    f"WHERE attrelid='{table}'::regclass AND attnum>0 AND NOT attisdropped;"
                )
                continue
            rows = sum(n for _, n in others)
            values = "{" + ",".join(c for c, _ in others) + "}"
            frequencies = "{" + ",".join(str(n / rows) for _, n in others) + "}"
            # The restore functions answer false, with a warning, for input they cannot apply.
            restored = query(
                f"""SELECT pg_restore_relation_stats('schemaname','{schema}','relname','{name}','reltuples',{rows}::real,
                 'relpages',greatest(1,round(pg_relation_size('{table}')::numeric/current_setting('block_size')::integer
                  *{rows}/(SELECT count(*) FROM {table})))::integer);
                SELECT pg_clear_attribute_stats('{schema}','{name}','catalog_id',false);
                SELECT pg_restore_attribute_stats('schemaname','{schema}','relname','{name}','attname','catalog_id',
                 'inherited',false,'null_frac',0::real,'avg_width',16,'n_distinct',{len(others)}::real,
                 'most_common_vals','{values}'::text,'most_common_freqs','{frequencies}'::real[]);"""
            )
            assert restored.split() == ["t", "t"], (table, restored)
        state = f"""SELECT json_object_agg(c.oid::regclass,json_build_object('tuples',c.reltuples,'pages',c.relpages,
              'catalogs',(SELECT array_agg(v ORDER BY v) FROM unnest(s.most_common_vals::text::uuid[])v),
              'frequencies',s.most_common_freqs))
            FROM pg_class c JOIN pg_namespace n ON n.oid=c.relnamespace LEFT JOIN pg_stats s
             ON(s.schemaname,s.tablename,s.attname,s.inherited)=(n.nspname,c.relname,'catalog_id',false)
            WHERE c.oid=ANY({names});"""
        recreated = json.loads(query(state))
        assert {t: v["catalogs"] for t, v in recreated.items()} == listed, (
            recreated,
            listed,
        )
        assert all(
            v["tuples"] == -1 for t, v in recreated.items() if listed[t] is None
        ), recreated
        yield
        assert json.loads(query(state)) == recreated, (
            "Planner statistics changed during the read"
        )
    finally:
        try:
            query("".join(f"ANALYZE {t};" for t in tables))
        finally:
            query(
                "BEGIN;"
                + "".join(
                    f"ALTER TABLE {t} "
                    + (f"SET({o});" if o else "RESET(autovacuum_enabled);")
                    for t, o in options.items()
                )
                + "COMMIT;"
            )


def run_checks(url, query, manifest, *, run_worker):
    def sign_in(profile):
        base = PreviewClient(url); base.bootstrap()
        client = PreviewClient(url, 'exchange'); client.opener = base.opener; client.bootstrap()
        client.call('profile', {'profile': profile})
        return client

    def check(name, condition, actual=None):
        assert condition, f'{name}: {actual}'
        print('PASS ' + name, flush=True)

    catalog, tenant, workspace = (manifest[k] for k in ('catalogId', 'tenantId', 'workspaceId'))
    ref_catalog, ref_revision = manifest['referenceCatalogId'], manifest['referenceRevisionId']
    product_on = {'referenceCatalogId': ref_catalog, 'referenceRevisionId': ref_revision, 'code': 'nymex_on'}
    product_lo = {'referenceCatalogId': ref_catalog, 'referenceRevisionId': ref_revision, 'code': 'nymex_lo'}

    # Grant trader PublishMarketData (synthetic fitter) so /api/vol-surfaces/fit works cleanly.
    trader_id = query(f"SELECT principal_id FROM security.workspace_memberships WHERE(tenant_id,workspace_id,login_handle)=('{tenant}','{workspace}','trader');")
    fitter_role, fitter_grant = str(uuid4()), str(uuid4())
    query(f"INSERT INTO security.roles(id,code,name) VALUES('{fitter_role}','synthetic_val_fitter','Synthetic valuation fitter') ON CONFLICT DO NOTHING;"
          f"INSERT INTO security.role_permissions VALUES('{fitter_role}','PublishMarketData') ON CONFLICT DO NOTHING;"
          f"INSERT INTO security.role_grants VALUES('{fitter_grant}','{trader_id}','{fitter_role}','{tenant}','{workspace}',clock_timestamp(),'9999-12-31',false);")

    # 1. Binding API governance without ReadTrades (viewer reads, editor refused write, approver writes).
    viewer = sign_in('viewer')
    v_frame = next(f for f in viewer.call('workspace')['frames'] if f['at'].startswith(DAY))
    v_setup = viewer.call('vol-surface-bindings/setup', {'snapshotId': v_frame['id'], 'products': [product_on, product_lo]})
    check('viewer without ReadTrades reads unbound product bindings with canEdit=false',
          v_setup['canEdit'] is False and len(v_setup['states']) == 2
          and all(s['status'] == 'unbound' and s['selected'] is None and s['headRevision'] == 0 for s in v_setup['states']),
          v_setup)

    defs_catalog = viewer.call('vol-surface-definitions')
    published_by_code = {d['code']: d for d in defs_catalog['definitions'] if d['state'] == 'published'}
    def_on = published_by_code['nymex_on_default']
    def_lo = published_by_code['nymex_lo_default']

    editor = sign_in('editor')
    e_frame = next(f for f in editor.call('workspace')['frames'] if f['at'].startswith(DAY))
    e_setup = editor.call('vol-surface-bindings/setup', {'snapshotId': e_frame['id'], 'products': [product_on]})
    e_denied = editor.call('vol-surface-bindings/record', {
        'context': e_setup['context'], 'asOf': e_setup['asOf'],
        'command': {'requestId': str(uuid4()), 'product': product_on, 'expectedRevision': 0,
                    'definition': {'id': def_on['id'], 'version': def_on['version']},
                    'effectiveAt': None, 'reason': 'Editor attempt'},
    }, expected=403)
    check('editor without SealMarketDefinitions is refused vol-surface-bindings/record',
          e_setup['canEdit'] is False and e_denied['code'] == 'vol_surface_binding_denied', (e_setup, e_denied))

    approver = sign_in('approver')
    a_frame = next(f for f in approver.call('workspace')['frames'] if f['at'].startswith(DAY))
    a_setup = approver.call('vol-surface-bindings/setup', {'snapshotId': a_frame['id'], 'products': [product_on, product_lo]})
    # Confirm approver holds no ReadTrades permission.
    approver_has_trades = query(
        f"SELECT EXISTS(SELECT 1 FROM security.role_grants g JOIN security.role_permissions rp ON rp.role_id=g.role_id "
        f"JOIN security.workspace_memberships m ON(m.tenant_id,m.workspace_id,m.principal_id)=(g.tenant_id,g.workspace_id,g.principal_id) "
        f"WHERE(m.tenant_id,m.workspace_id,m.login_handle)=('{tenant}','{workspace}','approver') AND NOT g.revoked AND rp.permission='ReadTrades');")
    cross_prod = approver.call('vol-surface-bindings/record', {
        'context': a_setup['context'], 'asOf': a_setup['asOf'],
        'command': {'requestId': str(uuid4()), 'product': product_on, 'expectedRevision': 0,
                    'definition': {'id': def_lo['id'], 'version': def_lo['version']},
                    'effectiveAt': None, 'reason': 'Wrong product'},
    }, expected=403)
    check('approver without ReadTrades sees canEdit=true and cross-product binding is refused',
          approver_has_trades == 'f' and a_setup['canEdit'] is True and cross_prod['code'] == 'vol_surface_binding_source',
          (approver_has_trades, a_setup['canEdit'], cross_prod))

    req_b1 = str(uuid4())
    cmd_b1 = {'requestId': req_b1, 'product': product_on, 'expectedRevision': 0,
              'definition': {'id': def_on['id'], 'version': def_on['version']},
              'effectiveAt': None, 'reason': 'Initial NYMEX ON valuation surface binding'}
    b1 = approver.call('vol-surface-bindings/record', {'context': a_setup['context'], 'asOf': a_setup['asOf'], 'command': cmd_b1})
    b1_replay = approver.call('vol-surface-bindings/record', {'context': a_setup['context'], 'asOf': a_setup['asOf'], 'command': cmd_b1})
    b1_conflict = approver.call('vol-surface-bindings/record', {
        'context': a_setup['context'], 'asOf': a_setup['asOf'],
        'command': {**cmd_b1, 'reason': 'Conflicting payload'},
    }, expected=409)
    b1_status = approver.call('vol-surface-bindings/status', {'requestId': req_b1})
    b_missing_status = approver.call('vol-surface-bindings/status', {'requestId': str(uuid4())})
    a_after = approver.call('vol-surface-bindings/setup', {'snapshotId': a_frame['id'], 'products': [product_on, product_lo]})
    hist_on = approver.call('vol-surface-bindings/history', {
        'context': a_after['context'], 'asOf': a_after['asOf'], 'product': product_on, 'offset': 0, 'limit': 25,
    })
    check('approver records nymex_on binding with D238 replay, conflict, status and history',
          b1['revision'] == 1 and b1['changed'] is True and b1_replay == b1
          and b1_conflict['code'] == 'vol_surface_binding_request_conflict'
          and b1_status['state'] == 'recorded' and b_missing_status['state'] == 'not_recorded'
          and len(hist_on['revisions']) == 1 and hist_on['revisions'][0]['id'] == b1['id']
          and a_after['states'][0]['status'] == 'bound' and a_after['states'][1]['status'] == 'unbound',
          (b1, b1_conflict, b1_status, hist_on))

    # 2. Book synthetic ON (solved + at_intrinsic) into Book 0 and unbound LO into Book 1.
    trader = sign_in('trader')
    t_frames = trader.call('workspace')['frames']
    first_frame = next(f for f in t_frames if f['at'].startswith('2026-10-13T16'))
    val_frame = next(f for f in t_frames if f['at'].startswith(DAY))
    booking_ctx = {'snapshotId': first_frame['id'], 'knowledgeMode': 'current'}
    current_ctx = {'snapshotId': val_frame['id'], 'knowledgeMode': 'current'}
    opt_catalog = trader.call('options/catalog', {**current_ctx, 'convention': OPTION})
    by_series = {o['series']: o for o in opt_catalog['options']}
    on_solved = by_series[SOLVED_ON_SERIES]
    on_deep = by_series[FALLBACK_SERIES]
    lo_solved = by_series[SOLVED_LO_SERIES]
    book_on = opt_catalog['books'][0]['id']
    book_lo = opt_catalog['books'][-1]['id']
    assert book_on != book_lo, 'Expected at least two books in exchange fixture'
    parties = {
        'legalEntityId': opt_catalog['legalEntities'][0]['id'],
        'legalEntityRevision': opt_catalog['legalEntities'][0]['revision'],
        'counterpartyId': opt_catalog['counterparties'][0]['id'],
        'counterpartyRevision': opt_catalog['counterparties'][0]['revision'],
    }

    def book_option(opt, lots, premium, book_id):
        return trader.call('options/book', {
            'operationId': str(uuid4()), **booking_ctx, 'convention': OPTION, 'bookId': book_id,
            'series': opt['series'], 'definitionRevisionId': opt['definitionRevisionId'],
            **side_lots(lots), 'premium': premium, 'premiumPaymentDate': PAYMENT_DATE,
            'premiumStyle': 'premium_paid_up_front', **parties, **futures_brokers(parties),
        })

    book_option(on_solved, '2', '0.150', book_on)
    book_option(on_deep, '1', '1.000', book_on)
    book_option(lo_solved, '-1', '1.25', book_lo)

    def refresh_risk_client():
        rc = sign_in('risk')
        rf = next(f for f in rc.call('workspace')['frames'] if f['at'].startswith(DAY))
        blotter_on = rc.call('trading/blotter', {
            'context': {'snapshotId': rf['id'], 'knowledgeMode': 'current', 'convention': TRADING},
            'view': {'mode': 'trades', 'bookIds': [book_on], 'portfolioIds': [], 'groupBy': [], 'measures': [], 'pivotConvention': None},
        }, timeout=TIMEOUT)
        retained = {'snapshotId': rf['id'], 'convention': TRADING, 'knowledgeMode': 'retained', 'contextId': blotter_on['context']['contextId']}
        rc.select_inputs(blotter_on['context'])
        return rc, rf, retained

    risk, r_frame, retained = refresh_risk_client()
    risk_setup = risk.call('portfolio/risk/setup', {'context': retained, 'bookIds': [book_on], 'portfolioIds': []})
    policy_by_id = {p['id']: p['pricingPolicy'] for p in risk_setup['pricingPolicies']}
    check('ordinary Risk setup defaults to base (option_implied_volatility_held_v1) and offers explicit surface-bound-v1',
          risk_setup['selectedPricingPolicyId'] == 'base'
          and policy_by_id['base']['futuresOptions']['scenarioPolicy'] == 'option_implied_volatility_held_v1'
          and policy_by_id['surface-bound-v1']['futuresOptions']['scenarioPolicy'] == 'vol_surface_bound_v1',
          risk_setup)

    base_policy = policy_by_id['base']
    surface_policy = policy_by_id['surface-bound-v1']

    # Unbound LO book fails with vol_surface_binding_missing (NOT excluded!).
    refused_unbound = risk.call('portfolio/risk/catalog', {
        'context': retained, 'bookIds': [book_lo], 'portfolioIds': [], 'pricingPolicy': surface_policy,
    }, expected=422, timeout=TIMEOUT)
    check('unbound option product under vol_surface_bound_v1 fails vol_surface_binding_missing',
          refused_unbound['code'] == 'vol_surface_binding_missing', refused_unbound)

    # Bound ON book before any surface fit fails with vol_surface_missing!
    refused_missing = risk.call('portfolio/risk/catalog', {
        'context': retained, 'bookIds': [book_on], 'portfolioIds': [], 'pricingPolicy': surface_policy,
    }, expected=422, timeout=TIMEOUT)
    check('bound option product with no fitted surface fails vol_surface_missing',
          refused_missing['code'] == 'vol_surface_missing', refused_missing)

    # Lifecycle / economic projection refuses vol_surface_bound_v1 with option_policy.
    econ_setup = risk.call('portfolio/risk/economic/setup', {'context': retained, 'bookIds': [book_on], 'portfolioIds': []})
    econ_pricing = econ_setup['pricing'][0]['policy']
    econ_surface_pricing = {**econ_pricing, 'futuresOptions': {**econ_pricing['futuresOptions'], 'scenarioPolicy': 'vol_surface_bound_v1'}}
    econ_session = econ_setup['sessions'][0] if econ_setup['sessions'] else {'session': 'synthetic_session', 'sessionVersion': 1}
    econ_refused = risk.call('portfolio/risk/economic/sources', {
        'scope': {'context': retained, 'bookIds': [book_on], 'portfolioIds': []},
        'pricingPolicy': econ_surface_pricing,
        'projection': {
            'implementation': 'native_portfolio_economic_lifecycle_v2',
            'session': econ_session.get('session') or econ_session.get('code') or 'synthetic_session',
            'sessionVersion': econ_session.get('sessionVersion') or econ_session.get('version') or 1,
            'horizonPolicy': 'source_known_effective_session_schedule_v1',
            'rateTimingPolicy': 'linear_utc_day_discount_ratio_v1',
            'eventMarketPolicy': 'selected_contract_projection_curves_v1',
            'gasOwned': [],
            'cashAccumulationSelections': [],
            'policy': {
                'implementation': 'economic_lifecycle_projection_v1',
                'pricePath': 'shock_then_hold_native_quotes_v1',
                'cashDisposition': 'project_scheduled_cash_paid_at_due_v1',
                'cashAccumulation': 'nominal_currency_cash_v1',
                'numericalPolicy': 'exact_residual_plus_horizon_cash_less_opening_v1',
                'nonPriceInputs': 'captured_rates_and_volatility_held_v1',
                'inputExpiry': 'declared_curve_expiry_policy_v1',
                'physicalDelivery': 'retain_generated_delivery_until_observed_performance_v1',
            },
        },
    }, expected=422, timeout=TIMEOUT)
    check('economic lifecycle projection refuses vol_surface_bound_v1 with option_policy',
          econ_refused['code'] == 'option_policy', econ_refused)

    # 3. Record relative 0.05 default shock revision on nymex_on_default v1 and fit it via /api/vol-surfaces/fit + worker.
    on_shock_setup = editor.call(
        "vol-surface-shock-defaults/setup",
        {
            "snapshotId": e_frame["id"],
            "owners": [
                {
                    "catalogId": catalog,
                    "definitionId": def_on["id"],
                    "version": def_on["version"],
                }
            ],
        },
    )
    on_rel_rec = editor.call('vol-surface-shock-defaults/record', {
        'context': on_shock_setup['context'], 'asOf': on_shock_setup['asOf'],
        'command': {
            'requestId': str(uuid4()),
            'owner': {'catalogId': catalog, 'definitionId': def_on['id'], 'version': def_on['version']},
            'expectedRevision': 1,
            'default': {'basis': 'relative', 'amount': '0.05'},
            'effectiveAt': None,
            'reason': 'Relative 5% default shock for D516 check',
        },
    })
    check('curve editor records relative 0.05 default volatility shock revision',
          on_rel_rec['revision'] == 2 and on_rel_rec['default'] == {'basis': 'relative', 'amount': '0.05'},
          on_rel_rec)

    fit_job_1 = trader.call('vol-surfaces/fit', {
        'requestId': str(uuid4()), 'snapshotId': val_frame['id'], 'product': 'nymex_on', 'model': MODEL,
        'surfaceDefinition': {'id': def_on['id'], 'version': def_on['version']},
        'sensitivities': {**SENSITIVITIES, 'volatilityBump': '0.05', 'volatilityBumpBasis': 'relative'},
    }, timeout=TIMEOUT)
    run_worker()
    # The read must answer while the market data statistics list other catalogs'
    # values but not this one's: after a bulk load into analyzed tables until
    # autovacuum analyzes them again, or for a small new catalog in a large table.
    with statistics_predating_catalog(query, catalog, SURFACE_INPUT_TABLES):
        fitted_1 = trader.call(
            "vol-surfaces/read",
            {
                "context": {**current_ctx, "convention": OPTION},
                "product": "nymex_on",
                "model": MODEL,
                "axis": "log_moneyness_v1",
                "points": ["0"],
                "surfaceDefinition": {"id": def_on["id"], "version": def_on["version"]},
            },
            timeout=TIMEOUT,
        )
    check(
        "surface read answers while planner statistics predate the catalog market data",
        fitted_1["state"] == "fitted",
        fitted_1["state"],
    )
    s1_rev = fitted_1['revision']['id']
    s1_solved_series = next(s for s in fitted_1['surface']['series'] if s['series']['code'] == SOLVED_ON_SERIES)
    check('nymex_on_default v1 fits cleanly in risk worker with relative basis and dual vega + relativeVega',
          fitted_1['state'] == 'fitted' and fitted_1['revision']['inputsRevised'] is False and s1_rev
          and fitted_1['shockDefault']['basis'] == 'relative'
          and fitted_1['shockDefault']['amount'] == '0.05'
          and fitted_1['surface']['sensitivities']['volatilityBumpBasis'] == 'relative'
          and s1_solved_series['analytics']['vega']['value'] is not None
          and s1_solved_series['analytics']['relativeVega']['value'] is not None
          and Decimal(s1_solved_series['analytics']['vega']['value']) != Decimal(s1_solved_series['analytics']['relativeVega']['value']),
          (fitted_1.get('revision'), fitted_1.get('shockDefault'), s1_solved_series.get('analytics')))

    # Refresh risk client so context cutoff knows the fitted surface S1.
    risk, r_frame, retained = refresh_risk_client()
    base_cat = risk.call('portfolio/risk/catalog', {'context': retained, 'bookIds': [book_on], 'portfolioIds': [], 'pricingPolicy': base_policy}, timeout=TIMEOUT)
    surf_cat = risk.call('portfolio/risk/catalog', {'context': retained, 'bookIds': [book_on], 'portfolioIds': [], 'pricingPolicy': surface_policy}, timeout=TIMEOUT)
    ng_factor = next(f for f in base_cat['factors'] if f['curves'] == ['nymex_ng'] and f['deliveryFrom'] == '2026-12-01')

    def risk_req(pricing: dict) -> dict:
        body = {
            "context": retained,
            "bookIds": [book_on],
            "portfolioIds": [],
            "bumps": [
                {
                    "factor": ng_factor["factor"],
                    "size": "0.50",
                    "convention": base_cat["bumpConvention"],
                }
            ],
            "convention": base_cat["convention"],
            "numericalPolicy": base_cat["numericalPolicy"],
            "pricingPolicy": pricing,
            "stress": [],
            "detail": "holdings",
        }
        # Surface-bound pricing values the options from their bound surface, so a request states the dynamics.
        if pricing["futuresOptions"]["scenarioPolicy"] == "vol_surface_bound_v1":
            body["volatilityDynamics"] = "sticky_strike_v1"
        return body

    # Solver policy mismatch (Leisen-Reimer against CRR surface) fails vol_surface_solver_policy.
    lr_policy = {**surface_policy, 'futuresOptions': {**surface_policy['futuresOptions'], 'numericalPolicy': LEISEN_REIMER}}
    refused_solver = risk.call('portfolio/risk', risk_req(lr_policy), expected=422, timeout=TIMEOUT)
    check('Leisen-Reimer valuation policy against CRR bound surface fails vol_surface_solver_policy',
          refused_solver['code'] == 'vol_surface_solver_policy', refused_solver)

    # 4. BIT-FOR-BIT PARITY: interactive vol_surface_bound_v1 vs option_implied_volatility_held_v1.
    held_report = risk.call('portfolio/risk', risk_req(base_policy), timeout=TIMEOUT)
    surf_report = risk.call('portfolio/risk', risk_req(surface_policy), timeout=TIMEOUT)

    def risk_values(report):
        return [
            {
                'factorId': f['factor']['id'],
                'totals': [(t['measure'], t['bookId'], t['values']) for t in f['totals']],
                'positions': [(p['tradeId'], p['bindingId'], p['measure'], p.get('calibrationMode'), p['values']) for p in f['positions']],
            }
            for f in report['factors']
        ]

    check('interactive vol_surface_bound_v1 matches option_implied_volatility_held_v1 BIT-FOR-BIT with zero calibration solves',
          risk_values(surf_report) == risk_values(held_report)
          and surf_report['scenarioPolicy'] == 'vol_surface_bound_v1'
          and held_report['scenarioPolicy'] == 'option_implied_volatility_held_v1'
          and surf_report['optionWork']['calibrationTreePrices'] == 0
          and held_report['optionWork']['calibrationTreePrices'] > 0
          and surf_report['optionWork']['scenarioTreePrices'] == held_report['optionWork']['scenarioTreePrices']
          and surf_report['fallbackPositions'] == held_report['fallbackPositions']
          and all(r.get('surface') == {'bindingId': b1['id'], 'definitionId': def_on['id'],
                                       'definitionVersion': def_on['version'], 'surfaceRevisionId': s1_rev}
                  for r in surf_report['optionCalibrations']),
          (surf_report['optionWork'], held_report['optionWork'], surf_report['optionCalibrations']))

    # 5. QUEUED WORKER PINNING: submit vol_surface_bound_v1 job pinning b1 + S1, THEN switch binding to alt def & fit S2 BEFORE worker runs!
    queued_job = risk.call('portfolio/risk/jobs', {'requestId': str(uuid4()), 'request': risk_req(surface_policy)}, timeout=TIMEOUT)

    # Publish alternate definition on nymex_on, switch binding rev 2 -> alt, fit alt surface S2.
    alt_save = editor.call('vol-surface-definitions/save', {
        'requestId': str(uuid4()),
        'definition': {'code': 'nymex_on_alt_val', 'name': 'NYMEX ON Alternate Valuation Surface',
                       'product': product_on, 'model': MODEL, 'solverPolicy': CRR},
    })
    alt_pub = approver.call('vol-surface-definitions/publish', {
        'requestId': str(uuid4()), 'id': alt_save['id'], 'version': alt_save['version'],
        'generation': alt_save['generation'], 'shockDefault': {'basis': 'absolute', 'amount': '0.02'},
    })
    a_now = approver.call('vol-surface-bindings/setup', {'snapshotId': a_frame['id'], 'products': [product_on]})
    b2 = approver.call('vol-surface-bindings/record', {
        'context': a_now['context'], 'asOf': a_now['asOf'],
        'command': {'requestId': str(uuid4()), 'product': product_on, 'expectedRevision': 1,
                    'definition': {'id': alt_pub['id'], 'version': alt_pub['version']},
                    'effectiveAt': val_frame['at'], 'reason': 'Post-submit binding switch'},
    })
    assert b2['revision'] == 2

    # Run worker for the already-queued portfolio risk job first (queue is FIFO), then check its pinned replay!
    run_worker()
    done = risk.call('portfolio/risk/jobs/' + queued_job['id'])
    check('queued vol_surface_bound_v1 worker job replays exact pinned binding rev 1 & S1 bit-for-bit even after binding switched to rev 2',
          done['state'] == 'completed'
          and risk_values(done['result']) == risk_values(held_report)
          and done['result']['optionWork']['calibrationTreePrices'] == 0
          and done['result']['scenarioPolicy'] == 'vol_surface_bound_v1'
          and all(r.get('surface') == {'bindingId': b1['id'], 'definitionId': def_on['id'],
                                       'definitionVersion': def_on['version'], 'surfaceRevisionId': s1_rev}
                  for r in done['result']['optionCalibrations']),
          (done.get('state'), done.get('error'), done.get('result', {}).get('optionCalibrations') if done.get('result') else None))

    # 5b. D512 Increment 4 (D516): portfolio volatility surface shocks, volatility stress, worker replay, and relative default shock.
    check('surface-bound catalog exposes volSurfaceTargets with active default shock while base catalog returns empty',
          base_cat['volSurfaceTargets'] == []
          and len(surf_cat['volSurfaceTargets']) == 1
          and surf_cat['volSurfaceTargets'][0]['productCode'] == 'nymex_on'
          and surf_cat['volSurfaceTargets'][0]['activeSeriesCount'] == 1
          and surf_cat['volSurfaceTargets'][0]['shockDefault']['basis'] == 'relative'
          and surf_cat['volSurfaceTargets'][0]['shockDefault']['amount'] == '0.05',
          (base_cat['volSurfaceTargets'], surf_cat['volSurfaceTargets']))

    vol_target = surf_cat['volSurfaceTargets'][0]['target']
    vol_bumps = [
        {'target': vol_target, 'basis': 'absolute', 'size': '0.01', 'convention': surf_cat['volatilityBumpConventions']['absolute']},
        {'target': vol_target, 'basis': 'relative', 'size': '0.05', 'convention': surf_cat['volatilityBumpConventions']['relative']},
    ]
    vol_stress = [
        {'target': vol_target, 'size': '0.10', 'convention': surf_cat['volatilityStressConventions']['relative']},
    ]

    refused_vol_policy = risk.call('portfolio/risk', {
        'context': retained, 'bookIds': [book_on], 'portfolioIds': [],
        'bumps': [], 'volatilityBumps': vol_bumps,
        'convention': base_cat['convention'], 'numericalPolicy': base_cat['numericalPolicy'],
        'pricingPolicy': base_policy, 'stress': [], 'detail': 'holdings',
    }, expected=422, timeout=TIMEOUT)
    refused_stress_policy = risk.call('portfolio/risk', {
        'context': retained, 'bookIds': [book_on], 'portfolioIds': [],
        'bumps': [{'factor': ng_factor['factor'], 'size': '0.50', 'convention': base_cat['bumpConvention']}],
        'volatilityStress': vol_stress,
        'convention': base_cat['convention'], 'numericalPolicy': base_cat['numericalPolicy'],
        'pricingPolicy': base_policy, 'stress': [], 'detail': 'holdings',
    }, expected=422, timeout=TIMEOUT)
    check('volatilityBumps and volatilityStress are refused under option_implied_volatility_held_v1 with vol_surface_shock_policy',
          refused_vol_policy['code'] == 'vol_surface_shock_policy'
          and refused_stress_policy['code'] == 'vol_surface_shock_policy',
          (refused_vol_policy, refused_stress_policy))

    vol_only_req = {
        "context": retained,
        "bookIds": [book_on],
        "portfolioIds": [],
        "bumps": [],
        "volatilityBumps": vol_bumps,
        "convention": surf_cat["convention"],
        "numericalPolicy": surf_cat["numericalPolicy"],
        "pricingPolicy": surface_policy,
        "volatilityDynamics": "sticky_strike_v1",
        "stress": [],
        "detail": "holdings",
    }
    vol_only = risk.call('portfolio/risk', vol_only_req, timeout=TIMEOUT)
    configured_vol_req = {
        **vol_only_req,
        "volatilityBumps": [
            {
                **vol_bumps[1],
                "size": "",
                "settings": {
                    "version": "configured_volatility_risk_v1",
                    "selection": "configured",
                },
            }
        ],
    }
    configured_vol = risk.call("portfolio/risk", configured_vol_req, timeout=TIMEOUT)
    settings = configured_vol["volatilitySettings"]["factors"]
    assert len(settings) == 1 and settings[0]["surfaceSource"]["id"] == on_rel_rec["id"]
    assert (
        settings[0]["bump"]["size"] == "0.05" and len(settings[0]["inputIds"]) == 1
    ), settings
    assert configured_vol["volatilityFactors"] == [
        next(v for v in vol_only["volatilityFactors"] if v["basis"] == "relative")
    ]
    explicit_vol = {
        **configured_vol_req,
        "volatilityBumps": [
            {
                **vol_bumps[0],
                "size": "0.010",
                "settings": {
                    "version": "configured_volatility_risk_v1",
                    "selection": "override",
                },
            }
        ],
    }
    overridden_vol = risk.call("portfolio/risk", explicit_vol, timeout=TIMEOUT)
    assert overridden_vol["volatilitySettings"]["factors"][0]["surfaceSource"] is None
    assert overridden_vol["volatilityFactors"] == [
        next(v for v in vol_only["volatilityFactors"] if v["basis"] == "absolute")
    ]
    explicit_job = risk.call(
        "portfolio/risk/jobs",
        {"requestId": str(uuid4()), "request": explicit_vol},
        timeout=TIMEOUT,
    )
    run_worker()
    explicit_replay = risk.call(
        f"portfolio/risk/jobs/{explicit_job['id']}", timeout=TIMEOUT
    )
    assert explicit_replay["state"] == "completed", explicit_replay
    assert (
        explicit_replay["result"]["volatilitySettings"]
        == overridden_vol["volatilitySettings"]
    )
    configured_job = risk.call(
        "portfolio/risk/jobs",
        {"requestId": str(uuid4()), "request": configured_vol_req},
        timeout=TIMEOUT,
    )

    def revise_volatility(amount: str, effective: str | None = None) -> dict:
        owner = {
            "catalogId": catalog,
            "definitionId": def_on["id"],
            "version": def_on["version"],
        }
        setup = editor.call(
            "vol-surface-shock-defaults/setup",
            {"snapshotId": e_frame["id"], "owners": [owner]},
        )
        return editor.call(
            "vol-surface-shock-defaults/record",
            {
                "context": setup["context"],
                "asOf": setup["asOf"],
                "command": {
                    "requestId": str(uuid4()),
                    "owner": owner,
                    "expectedRevision": setup["states"][0]["headRevision"],
                    "default": {"basis": "relative", "amount": amount},
                    "effectiveAt": effective,
                    "reason": "Synthetic volatility worker pinning",
                },
            },
        )

    revised_volatility = revise_volatility("0.06")
    run_worker()
    replayed_vol = risk.call(
        f"portfolio/risk/jobs/{configured_job['id']}", timeout=TIMEOUT
    )
    assert replayed_vol["state"] == "completed", replayed_vol
    assert (
        replayed_vol["result"]["volatilitySettings"]
        == configured_vol["volatilitySettings"]
    )
    assert (
        replayed_vol["result"]["volatilityFactors"]
        == configured_vol["volatilityFactors"]
    )
    assert (
        replayed_vol["result"]["volatilitySettings"]["factors"][0]["surfaceSource"][
            "id"
        ]
        != revised_volatility["id"]
    )
    revise_volatility("0.05", min(f["at"] for f in manifest["frames"]))
    print('PASS configured volatility: exact source policy, normalized explicit override, shared-input deduplication and worker replay after settings edits',flush=True)
    abs_vf = next(v for v in vol_only['volatilityFactors'] if v['basis'] == 'absolute')
    rel_vf = next(v for v in vol_only['volatilityFactors'] if v['basis'] == 'relative')
    abs_tot = abs_vf['totals'][0]['values']
    rel_tot = rel_vf['totals'][0]['values']
    solved_pos_abs = next(p for p in abs_vf['positions'] if p.get('calibrationMode') == 'solved')
    fallback_pos_abs = next(p for p in abs_vf['positions'] if p.get('calibrationMode') != 'solved')
    check('interactive vol-only run produces separate absolute vega and relativeVega with zero calibration solves and zero fallback exposure',
          vol_only['factors'] == []
          and len(vol_only['volatilityFactors']) == 2
          and vol_only['optionWork']['calibrationTreePrices'] == 0
          and abs_vf['measure'] == 'vega' and abs_tot['vegaUnit'] == 'USD / vol pt' and 'relativeVega' not in abs_tot
          and rel_vf['measure'] == 'relativeVega' and rel_tot['relativeVegaUnit'] == 'USD / 1% vol' and 'vega' not in rel_tot
          and Decimal(abs_tot['display']['vega']) > 0 and Decimal(rel_tot['display']['relativeVega']) > 0
          and Decimal(solved_pos_abs['values']['display']['vega']) == Decimal(abs_tot['display']['vega'])
          and Decimal(fallback_pos_abs['values']['display']['vega']) == 0,
          (abs_tot, rel_tot, vol_only['optionWork']))

    mixed_stressed_req = {
        "context": retained,
        "bookIds": [book_on],
        "portfolioIds": [],
        "bumps": [
            {
                "factor": ng_factor["factor"],
                "size": "0.50",
                "convention": surf_cat["bumpConvention"],
            }
        ],
        "volatilityBumps": vol_bumps,
        "volatilityStress": vol_stress,
        "convention": surf_cat["convention"],
        "numericalPolicy": surf_cat["numericalPolicy"],
        "pricingPolicy": surface_policy,
        "volatilityDynamics": "sticky_strike_v1",
        "stress": [],
        "detail": "holdings",
    }
    mixed_stressed = risk.call('portfolio/risk', mixed_stressed_req, timeout=TIMEOUT)
    stressed_base = Decimal(mixed_stressed['volatilityFactors'][0]['totals'][0]['values']['display']['base'])
    unstressed_base = Decimal(abs_tot['display']['base'])
    bad_rel_stress = risk.call('portfolio/risk', {
        **vol_only_req,
        'volatilityStress': [{'target': vol_target, 'size': '-1', 'convention': surf_cat['volatilityStressConventions']['relative']}],
    }, expected=422, timeout=TIMEOUT)
    bad_abs_stress = risk.call('portfolio/risk', {
        **vol_only_req,
        'volatilityStress': [{'target': vol_target, 'size': '-0.99', 'convention': surf_cat['volatilityStressConventions']['absolute']}],
    }, expected=422, timeout=TIMEOUT)
    check('mixed curve+vol+relative volatilityStress raises long option base PV and refuses invalid vol shifts',
          len(mixed_stressed['factors']) == 1 and len(mixed_stressed['volatilityFactors']) == 2
          and mixed_stressed['scenario']['depth'] == 1 and mixed_stressed['scenario']['isBase'] is False
          and len(mixed_stressed['scenario']['volatilityStress']) == 1
          and stressed_base > unstressed_base
          and bad_rel_stress['code'] == 'risk_stress'
          and bad_abs_stress['code'] == 'scenario_volatility',
          (stressed_base, unstressed_base, mixed_stressed['scenario'], bad_rel_stress, bad_abs_stress))

    # M4: Joint named scenario validates direct volatility shifts against parent volatilityStress-adjusted volatility.
    v_in = surf_cat['volatilityInputs'][0]
    base_sigma = Decimal(v_in['value']).quantize(Decimal('0.01'))

    def joint_parent_req(parent_shift: str, child_shift: str) -> dict:
        return {
            "context": retained,
            "bookIds": [book_on],
            "portfolioIds": [],
            "bumps": [],
            "stress": [],
            "volatilityStress": [
                {
                    "target": vol_target,
                    "size": parent_shift,
                    "convention": surf_cat["volatilityStressConventions"]["absolute"],
                }
            ],
            "convention": surf_cat["convention"],
            "numericalPolicy": surf_cat["numericalPolicy"],
            "pricingPolicy": surface_policy,
            "volatilityDynamics": "sticky_strike_v1",
            "detail": "books",
            "joint": {
                "convention": "portfolio_joint_risk_v1",
                "scenarios": {
                    "id": "parent_vol_check",
                    "version": "v1",
                    "convention": "independent_joint_absolute_curve_scenarios_v1",
                    "scenarios": [
                        {
                            "id": "s1",
                            "label": "Child shift under parent volStress",
                            "shifts": [],
                            "volatility": [
                                {
                                    "inputId": v_in["id"],
                                    "size": child_shift,
                                    "convention": surf_cat[
                                        "volatilityStressConventions"
                                    ]["absolute"],
                                }
                            ],
                        }
                    ],
                },
                "derivatives": None,
            },
        }

    joint_ok = risk.call('portfolio/risk', joint_parent_req('0.20', str(-(base_sigma + Decimal('0.05')))), timeout=TIMEOUT)
    joint_bad = risk.call('portfolio/risk', joint_parent_req('-0.20', str(-(base_sigma - Decimal('0.10')))), expected=422, timeout=TIMEOUT)
    check('joint named scenario validates direct volatility shifts on top of parent volatilityStress',
          joint_ok['joint']['kind'] == 'scenarios' and len(joint_ok['joint']['samples']) == 1
          and joint_bad['code'] == 'scenario_volatility',
          (joint_ok.get('joint', {}).get('kind'), joint_bad))

    # Queue mixed + volStress job on bound def_on v1, verify summary shocks=3 (M6), replay in worker, verify bit-for-bit equality!
    queued_vol_job = risk.call('portfolio/risk/jobs', {'requestId': str(uuid4()), 'request': mixed_stressed_req}, timeout=TIMEOUT)
    run_worker()
    done_vol = risk.call('portfolio/risk/jobs/' + queued_vol_job['id'])
    check('queued mixed curve+vol+volatilityStress job reports shocks=3 and replays bit-for-bit in risk worker with zero calibration solves',
          queued_vol_job['shocks'] == 3 and done_vol['shocks'] == 3
          and done_vol['state'] == 'completed'
          and done_vol['result']['volatilityFactors'] == mixed_stressed['volatilityFactors']
          and done_vol['result']['factors'] == mixed_stressed['factors']
          and done_vol['result']['optionWork']['calibrationTreePrices'] == 0,
          (queued_vol_job.get('shocks'), done_vol.get('state'), done_vol.get('error')))

    # 6. Check options/positions and options/strategy/analyze emit separate relativeVega cleanly while def_on v1 is the sole fitted surface.
    pos_read = trader.call('options/positions', {'context': {**current_ctx, 'convention': OPTION}, 'model': MODEL}, timeout=TIMEOUT)
    on_group = next(g for g in pos_read['groups'] if g['product'] == 'nymex_on')
    on_solved_row = next(r for r in on_group['rows'] if r['series'] == SOLVED_ON_SERIES)
    check('options/positions emits separate relativeVega on solved rows and group subtotals',
          on_solved_row['vega']['amount'] is not None
          and on_solved_row['relativeVega']['amount'] is not None
          and Decimal(on_solved_row['vega']['amount']) != Decimal(on_solved_row['relativeVega']['amount'])
          and 'relativeVega' in on_group['subtotal'],
          (on_solved_row, on_group['subtotal']))

    curve_owner = {
        "kind": "native_curve",
        "curve": {
            "revision": {
                "catalogId": catalog,
                "revisionId": on_solved["definitionRevisionId"],
            },
            "code": "nymex_ng",
        },
    }
    price_setup = editor.call(
        "curve-shock-defaults/setup",
        {"snapshotId": e_frame["id"], "owners": [curve_owner]},
    )
    editor.call(
        "curve-shock-defaults/record",
        {
            "context": price_setup["context"],
            "asOf": price_setup["asOf"],
            "command": {
                "requestId": str(uuid4()),
                "owner": curve_owner,
                "expectedRevision": price_setup["states"][0]["headRevision"],
                "default": {
                    "basis": "model_price_steps",
                    "amount": None,
                    "ticks": 1,
                    "priceSteps": 2,
                },
                "effectiveAt": None,
                "reason": "Synthetic configured strategy risk",
            },
        },
    )
    strat_setup = trader.call('options/strategy/setup', {
        'context': {**current_ctx, 'convention': OPTION}, 'product': 'nymex_on', 'model': MODEL,
        'expiryAt': s1_solved_series['series']['expiryAt'], 'definitionRevisionId': on_solved['definitionRevisionId'],
    }, timeout=TIMEOUT)
    strat_analyze = trader.call('options/strategy/analyze', {
        'context': {**current_ctx, 'convention': OPTION}, 'product': 'nymex_on',
        'expiryAt': s1_solved_series['series']['expiryAt'], 'definitionRevisionId': on_solved['definitionRevisionId'],
        'legs': [{'series': SOLVED_ON_SERIES, 'side': 'buy', 'lots': 1, 'entryPrice': s1_solved_series['series']['settlement']}],
        'prices': strat_setup['offered']['prices'], 'instants': strat_setup['offered']['selectedInstants'],
        'volatilityShiftPoints': '0',
        'valuation': strat_setup['offered']['valuation'],
        'sensitivities': strat_setup['offered']['sensitivities'],
        'volatilityOwner':strat_setup['offered']['volatilityOwner'],
        'expiryRule': strat_setup['offered']['expiryRule'],
    }, timeout=TIMEOUT)
    check('options/strategy/analyze echoes relative basis and returns separate strategy.vega and strategy.relativeVega',
          strat_setup['offered']['sensitivities']['volatilityBumpBasis'] == 'relative'
          and strat_analyze['strategy']['vega']['amount'] is not None
          and strat_analyze['strategy']['relativeVega']['amount'] is not None
          and Decimal(strat_analyze['strategy']['vega']['amount']) != Decimal(strat_analyze['strategy']['relativeVega']['amount']),
          (strat_setup['offered']['sensitivities'], strat_analyze['strategy']))

    # 6b. D512 Increment 3 (D522): sticky_moneyness_model_v1 sensitivity, joint, worker replay, wing-rule refusals, and P&L option volatility attribution.
    import check_vol_surface_sticky_moneyness_api
    latest_binding_rev = check_vol_surface_sticky_moneyness_api.run_checks(
        risk=risk, trader=trader, editor=editor, approver=approver,
        refresh_risk_client=refresh_risk_client, run_worker=run_worker,
        product_on=product_on, def_on=def_on, alt_pub=alt_pub, book_on=book_on,
        base_policy=base_policy, surface_policy=surface_policy,
        base_cat=base_cat, surf_cat=surf_cat, ng_factor=ng_factor,
        retained=retained, val_frame=val_frame, t_frames=t_frames, a_frame=a_frame,
        sensitivities=SENSITIVITIES, query=query,
    )

    # 6c. D512 Increment 5 (D528): per-slice parallel and model-parameter (a, b, c) vegas, b-stress + sticky-moneyness, refusals, and worker replay.
    import check_vol_surface_model_slice_vegas_api
    risk_ms, r_frame_ms, retained_ms = refresh_risk_client()
    surf_cat_ms = risk_ms.call('portfolio/risk/catalog', {
        'context': retained_ms, 'bookIds': [book_on], 'portfolioIds': [], 'pricingPolicy': surface_policy,
    }, timeout=TIMEOUT)
    ng_factor_ms = next(f for f in surf_cat_ms['factors'] if f['curves'] == ['nymex_ng'] and f['deliveryFrom'] == '2026-12-01')
    check_vol_surface_model_slice_vegas_api.run_checks(
        risk=risk_ms, run_worker=run_worker, book_on=book_on,
        surface_policy=surface_policy, surf_cat=surf_cat_ms,
        ng_factor=ng_factor_ms, retained=retained_ms,
    )

    # 6d. D512 Increment 8A (D537): curve volatility shock defaults, curve-to-surface ATM bindings, Joint Vanna/Volga,
    #     Joint surfaceVolatility scenarios, and worker replay.
    import check_curve_vol_term_structures_api

    check_curve_vol_term_structures_api.run_checks(
        viewer=viewer,
        editor=editor,
        approver=approver,
        risk=risk_ms,
        refresh_risk_client=refresh_risk_client,
        run_worker=run_worker,
        manifest=manifest,
        product_on=product_on,
        book_on=book_on,
        surface_policy=surface_policy,
        val_frame=val_frame,
        v_frame=v_frame,
        e_frame=e_frame,
        a_frame=a_frame,
    )

    # 7. Observation revision -> vol_surface_stale refusal on interactive valuation.
    # Step 6b already restored nymex_on_default at val_frame['at']; verify D238 same-fact no-op and revise one of S1's pinned observations.
    a_now2 = approver.call('vol-surface-bindings/setup', {'snapshotId': a_frame['id'], 'products': [product_on]})
    b3 = approver.call('vol-surface-bindings/record', {
        'context': a_now2['context'], 'asOf': a_now2['asOf'],
        'command': {'requestId': str(uuid4()), 'product': product_on, 'expectedRevision': latest_binding_rev,
                    'definition': {'id': def_on['id'], 'version': def_on['version']},
                    'effectiveAt': val_frame['at'], 'reason': 'Restore default binding for staleness check'},
    })
    assert b3['revision'] == latest_binding_rev
    one_input = query(f"SELECT observation_id FROM trading.vol_surface_inputs WHERE(catalog_id,revision_id)=('{catalog}','{s1_rev}') ORDER BY observation_id LIMIT 1;")
    query(f"INSERT INTO market_data.observations "
          f"SELECT (jsonb_populate_record(NULL::market_data.observations,to_jsonb(o)||jsonb_build_object("
          f"'id',gen_random_uuid(),'source_revision_id',o.source_revision_id||'_rev2','received_at',clock_timestamp(),'value',o.value+0.001))).* "
          f"FROM market_data.observations o WHERE(o.catalog_id,o.id)=('{catalog}','{one_input}');")
    risk2, r_frame2, retained2 = refresh_risk_client()
    refused_stale = risk2.call('portfolio/risk/catalog', {
        'context': retained2, 'bookIds': [book_on], 'portfolioIds': [], 'pricingPolicy': surface_policy,
    }, expected=422, timeout=TIMEOUT)
    check('revised surface input observation refuses vol_surface_bound_v1 with vol_surface_stale',
          refused_stale['code'] == 'vol_surface_stale', refused_stale)

    print('All volatility surface valuation, shock, sticky-moneyness, and model/slice vega HTTP + worker checks passed.', flush=True)
