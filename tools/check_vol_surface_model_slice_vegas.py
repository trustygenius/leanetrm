#!/usr/bin/env python3
"""Native PostgreSQL 19 qualification for D512 Increment 5 (D528): per-slice volatility shocks
(target.slice) and model-parameter volatility bumps/stresses (a, b, c), fitted-slice enforcement,
model-parameter bounds & unknown-parameter refusal, model-aware collinearity refusal, ISO-8601
timestamp normalization, and worker-fenced risk.read_job_vol_surfaces replay."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import shlex
import shutil
import subprocess
import sys
import tempfile
from uuid import uuid4

SOURCE = Path(__file__).resolve().parents[1]
MODEL = 'smile_quadratic_log_moneyness_v1'
CRR = 'american_futures_option_crr_v1'
MIGRATION = '0479_vol_surface_slice_and_model_shocks.sql'

parser = argparse.ArgumentParser(description='Qualify 0479 volatility surface model-parameter and per-slice shocks migration.')
parser.add_argument('--pg-bin', type=Path, required=True)
PG = parser.parse_args().pg_bin.resolve()
sys.path.insert(0, str(SOURCE / 'tools'))
from preview_fixture import fixture as baseline
from exchange_fixture import fixture as exchange
from native_read_transport import NativeReadTransport
from seed_fixture_market import load_market
from check_risk_jobs_db import provision_worker

env = {k: v for k, v in os.environ.items() if not k.startswith('PG')}
env['PGTZ'] = 'UTC'
owned = Path(tempfile.mkdtemp(prefix='openetrm-vol-model-slice-', dir='/tmp')).resolve()
data = owned / 'data'
marker = str(uuid4())
(owned / '.check-owned').write_text(marker)
port = '55478'
psql = [str(PG / 'psql'), '-X', '-h', str(owned), '-p', port, '-U', 'preview_owner', '-d', 'postgres', '-qAt', '-v', 'ON_ERROR_STOP=1']
transport = None


def query(sql, checked=True):
    r = subprocess.run(psql, input=transport.prepare(sql) if transport else sql, text=True, capture_output=True, env=env, timeout=60, cwd=SOURCE)
    if checked and r.returncode:
        raise RuntimeError(r.stderr)
    if transport and r.returncode == 0:
        r.stdout = transport.receive(r.stdout)
    return r.stdout.strip() if checked else r


def literal(value):
    return "'" + str(value).replace("'", "''") + "'"


def jlit(value):
    return literal(json.dumps(value)) + '::jsonb'


def digest(surface):
    return hashlib.sha256(json.dumps(surface, sort_keys=True).encode()).hexdigest()


def check(name, condition, actual=None):
    assert condition, f'{name}: {actual}'
    print('PASS ' + name, flush=True)


def rejection(body, code=None, state='P0001'):
    guard = '' if code is None else f"IF SQLERRM<>{literal(code)} THEN RAISE;END IF;"
    return f"DO $$ BEGIN {body};RAISE EXCEPTION 'Expected rejection';EXCEPTION WHEN SQLSTATE '{state}' THEN {guard}END $$;"


startup_attempted = False
try:
    subprocess.run([str(PG / 'initdb'), '-D', str(data), '--auth-local=trust', '--auth-host=reject', '--encoding=UTF8', '--locale=C',
                    '--no-instructions', '--username=preview_owner'], check=True, capture_output=True, env=env, cwd=SOURCE)
    startup_attempted = True
    subprocess.run([str(PG / 'pg_ctl'), '-D', str(data), '-w', '-t', '15', '-l', str(owned / 'postgres.log'), '-o',
                    shlex.join(['-k', str(owned), '-h', '', '-p', port, '-c', 'track_commit_timestamp=on']), 'start'],
                   check=True, capture_output=True, env=env, cwd=SOURCE)
    assert Path(query('SHOW data_directory;')).resolve() == data

    # Apply pre-0479 migrations first, then 0479 (and any later migrations) to verify exact pre-0479 SHA guard!
    all_migrations = sorted((SOURCE / 'db/migrations').glob('[0-9][0-9][0-9][0-9]_*.sql'))
    mig_0479 = next((p for p in all_migrations if p.name == MIGRATION), None)
    assert mig_0479 is not None, f'Missing migration {MIGRATION}'
    pre_migs = [p for p in all_migrations if p.name < MIGRATION]
    post_migs = [p for p in all_migrations if p.name >= MIGRATION]
    query((SOURCE / 'db/bootstrap.sql').read_text() + '\n' + '\n'.join(p.read_text() for p in pre_migs))
    query('\n'.join(p.read_text() for p in post_migs))
    check('0479_vol_surface_slice_and_model_shocks.sql applies cleanly over 0001..0478 with exact pre-0479 guards', True)

    # Verify ownership, SECURITY DEFINER, ACL, and config preserved on all 3 functions.
    meta = query(
        "SELECT oid::regprocedure::text||'|'||proowner::regrole::text||'|'||prosecdef::text||'|'||proacl::text||'|'||coalesce(array_to_string(proconfig,','),'') "
        "FROM pg_proc WHERE oid IN("
        "'risk.axis_commands_pre_economic_lifecycle(jsonb)'::regprocedure,"
        "'risk.retain_vol_surfaces()'::regprocedure,"
        "'risk.read_job_vol_surfaces(uuid,uuid)'::regprocedure) ORDER BY 1;")
    expected_meta = '\n'.join([
        'risk.axis_commands_pre_economic_lifecycle(jsonb)|openetrm_security_owner|false|{openetrm_security_owner=X/openetrm_security_owner}|search_path=pg_catalog',
        'risk.read_job_vol_surfaces(uuid,uuid)|openetrm_security_owner|true|{openetrm_security_owner=X/openetrm_security_owner,openetrm_risk_worker=X/openetrm_security_owner}|search_path=pg_catalog,TimeZone=UTC',
        'risk.retain_vol_surfaces()|openetrm_security_owner|true|{openetrm_security_owner=X/openetrm_security_owner}|search_path=pg_catalog,TimeZone=UTC',
    ])
    check('function ownership, SECURITY DEFINER, ACL, and config preserved after 0479', meta == expected_meta, meta)

    transport = NativeReadTransport()
    reference, market, security, baseline_manifest = baseline(SOURCE)
    query(reference)
    security = load_market(query, market, security, baseline_manifest)
    if security.strip():
        query(security)
    reference, market, security, trading, manifest = exchange(SOURCE)
    query(reference)
    security = load_market(query, market, security, manifest)
    if security.strip():
        query(security)
    query(trading)

    catalog, tenant, workspace = (manifest[k] for k in ('catalogId', 'tenantId', 'workspaceId'))
    issuer = manifest['identityIssuer']
    ref_catalog, ref_revision = manifest['referenceCatalogId'], manifest['referenceRevisionId']
    rev_id = manifest['revisionId']
    frame_spec = next(f for f in manifest['frames'] if f['at'].startswith('2026-10-16'))
    frame_at = frame_spec['at']
    day = frame_at[:10]
    product_on = {'referenceCatalogId': ref_catalog, 'referenceRevisionId': ref_revision, 'code': 'nymex_on'}
    obs_rows = [row.split('|') for row in query(
        f"SELECT id||'|'||series_id FROM market_data.observations "
        f"WHERE(catalog_id,definition_revision_id,observed_at)=('{catalog}','{rev_id}','{frame_at}') ORDER BY id LIMIT 2;").splitlines()]
    pins = [obs_rows[0][0], obs_rows[1][0]]
    all_pins = list(dict.fromkeys(list(frame_spec['observationIds']) + pins))
    book_id = query(f"SELECT id FROM trading.books WHERE catalog_id='{catalog}' ORDER BY id LIMIT 1;")
    trader_id = query(f"SELECT principal_id FROM security.identity_bindings WHERE issuer='{issuer}' AND subject='trader';")

    worker_login = 'preview_risk_worker'
    provision_worker(query, manifest, worker_login)
    fitter_role, fitter_grant = str(uuid4()), str(uuid4())
    query(f"INSERT INTO security.roles VALUES('{fitter_role}','synthetic_vol_ms_fitter','Synthetic vol model-slice fitter');"
          f"INSERT INTO security.role_permissions VALUES('{fitter_role}','PublishMarketData');"
          f"INSERT INTO security.role_grants VALUES('{fitter_grant}','{trader_id}','{fitter_role}','{tenant}','{workspace}',clock_timestamp(),'9999-12-31',false);")

    def as_user(subject, sql, end='COMMIT'):
        token = query(f"SET SESSION AUTHORIZATION preview_authenticator;SELECT security.issue_context("
                      f"'{issuer}','{subject}','human_interactive','{tenant}','{workspace}',NULL,'preview_runtime',60);")
        return query(f"SET SESSION AUTHORIZATION preview_runtime;BEGIN;SELECT security.use_context('{token}');{sql}{end};")

    def as_worker(sql):
        return query(f"SET SESSION AUTHORIZATION {worker_login};BEGIN;{sql}COMMIT;")

    def capture(subject='approver'):
        return as_user(subject, f"SELECT security.resolve_operation_context('{catalog}','{day}',NULL);")

    def bound(ctx):
        return f"SELECT security.use_market_context('{catalog}','{ctx}');SELECT security.use_trading_context('{catalog}','{frame_at}');"

    # Publish definition with model_continuation_v1 wing rule, fit a 3-expiry surface (2 fitted + 1 gap), and bind it.
    saved = json.loads(as_user('editor', f"SELECT security.save_vol_surface_definition('{catalog}',"
        f"{jlit({'requestId': str(uuid4()), 'definition': {'code': 'on_ms_v1', 'name': 'ON Model Slice', 'product': product_on, 'model': MODEL, 'solverPolicy': CRR, 'transportWingRule': 'model_continuation_v1'}, 'id': None, 'version': None, 'generation': None, 'expectedState': None})})::text;"))
    pub = json.loads(as_user('approver', f"SELECT security.publish_vol_surface_definition('{catalog}',"
        f"{jlit({'requestId': str(uuid4()), 'id': saved['id'], 'version': saved['version'], 'generation': saved['generation'], 'shockDefault': {'basis': 'absolute', 'amount': '0.01'}})})::text;"))
    def_id, def_ver, shock_id = saved['id'], saved['version'], pub['shockDefault']['id']

    slice_fit1 = {'expiryAt': '2026-11-24T19:30:00Z', 'underlyingCode': 'ng_z26'}
    slice_fit1_offset = {'expiryAt': '2026-11-24T19:30:00+00:00', 'underlyingCode': 'ng_z26'}
    slice_fit2 = {'expiryAt': '2026-12-24T19:30:00Z', 'underlyingCode': 'ng_f27'}
    slice_unheld = {'expiryAt': '2027-01-26T19:30:00Z', 'underlyingCode': 'ng_g27'}
    slice_gap = {'expiryAt': '2027-02-24T19:30:00Z', 'underlyingCode': 'ng_h27'}
    slice_unknown = {'expiryAt': '2027-03-25T19:30:00Z', 'underlyingCode': 'ng_j27'}

    expiries = [
        {'expiryAt': slice_fit1['expiryAt'], 'underlyingCode': slice_fit1['underlyingCode'], 'futures': '3.2', 'status': 'fitted',
         'parameters': {'a': '0.4', 'b': '-0.2', 'c': '0.3'}, 'points': 5, 'rmsResidual': '0', 'maxAbsResidual': '0', 'grid': [], 'atTheMoneyStrike': '3.25'},
        {'expiryAt': slice_fit2['expiryAt'], 'underlyingCode': slice_fit2['underlyingCode'], 'futures': '3.4', 'status': 'fitted',
         'parameters': {'a': '0.38', 'b': '-0.15', 'c': '0.25'}, 'points': 5, 'rmsResidual': '0', 'maxAbsResidual': '0', 'grid': [], 'atTheMoneyStrike': '3.4'},
        {'expiryAt': slice_unheld['expiryAt'], 'underlyingCode': slice_unheld['underlyingCode'], 'futures': '3.5', 'status': 'fitted',
         'parameters': {'a': '0.36', 'b': '-0.1', 'c': '0.2'}, 'points': 5, 'rmsResidual': '0', 'maxAbsResidual': '0', 'grid': [], 'atTheMoneyStrike': '3.5'},
        {'expiryAt': slice_gap['expiryAt'], 'underlyingCode': slice_gap['underlyingCode'], 'futures': '3.6', 'status': 'vol_fit_insufficient_strikes',
         'parameters': None, 'points': 0, 'rmsResidual': None, 'maxAbsResidual': None, 'grid': [], 'atTheMoneyStrike': '3.6'},
    ]
    series = [
        {'series': {'code': 'on_fit1_call', 'right': 'call', 'strike': '3.25', 'expiryAt': slice_fit1['expiryAt'],
                    'underlyingCode': slice_fit1['underlyingCode'], 'settlement': '0.1', 'outcome': 'solved', 'marketVolatility': '0.4'},
         'logMoneyness': '0.0155', 'fitted': '0.4', 'richCheap': '0', 'fitPoint': True, 'inTheMoney': False},
        {'series': {'code': 'on_fit2_call', 'right': 'call', 'strike': '3.5', 'expiryAt': slice_fit2['expiryAt'],
                    'underlyingCode': slice_fit2['underlyingCode'], 'settlement': '0.12', 'outcome': 'solved', 'marketVolatility': '0.38'},
         'logMoneyness': '0.029', 'fitted': '0.38', 'richCheap': '0', 'fitPoint': True, 'inTheMoney': False},
        {'series': {'code': 'on_unheld_call', 'right': 'call', 'strike': '3.5', 'expiryAt': slice_unheld['expiryAt'],
                    'underlyingCode': slice_unheld['underlyingCode'], 'settlement': '0.13', 'outcome': 'solved', 'marketVolatility': '0.36'},
         'logMoneyness': '0', 'fitted': '0.36', 'richCheap': '0', 'fitPoint': True, 'inTheMoney': False},
        {'series': {'code': 'on_gap_call', 'right': 'call', 'strike': '3.6', 'expiryAt': slice_gap['expiryAt'],
                    'underlyingCode': slice_gap['underlyingCode'], 'settlement': '0.14', 'outcome': 'solved', 'marketVolatility': '0.35'},
         'logMoneyness': '0', 'fitted': None, 'richCheap': None, 'fitPoint': False, 'inTheMoney': False},
    ]

    ctx_t = capture('trader')
    fit_frame = {'id': str(uuid4()), 'name': 'Synthetic ms fit frame', 'contextId': ctx_t, 'at': frame_at, 'businessDate': day,
                 'sourceInputs': None, 'resolvesLatestCorrection': False,
                 'source': {'definitionRevisionId': rev_id, 'referenceCatalogId': ref_catalog, 'referenceRevisionId': ref_revision},
                 'observationIds': all_pins, 'curveContracts': frame_spec['curveContracts'], 'frozenObservationIds': []}
    fit_req = {
        'convention': 'vol_surface_fit_v1', 'engineVersion': 'engine_v1', 'product': product_on,
        'businessDate': day, 'model': MODEL, 'solverPolicy': CRR,
        'futuresConvention': 'contract_lot_execution_pnl_v2',
        'sensitivities': {'policy': 'option_sensitivities_layers_v1', 'volatilityBump': '0.01', 'volatilityBumpBasis': 'absolute'},
        'surfaceDefinition': {'id': def_id, 'version': def_ver},
        'shockDefault': {'id': shock_id, 'revision': 1, 'basis': 'absolute', 'amount': '0.01'},
    }
    as_user('trader', bound(ctx_t) + f"SELECT risk.submit_vol_surface_fit('{catalog}','{uuid4()}','{ctx_t}','{rev_id}','{frame_at}'::timestamptz,{jlit(fit_req)},{jlit(fit_frame)})::text;")
    claimed_fit = json.loads(as_worker("SELECT risk.claim(60,'engine_v1')::text;"))
    surf_doc = {
        'modelId': MODEL, 'strikeAxis': ['3.25', '3.5', '3.6'],
        'sensitivities': {'policy': 'option_sensitivities_layers_v1', 'volatilityBump': '0.01', 'volatilityBumpBasis': 'absolute'},
        'surfaceDefinition': {'id': def_id, 'version': def_ver, 'code': 'on_ms_v1', 'name': 'ON Model Slice'},
        'shockDefault': {'revisionId': shock_id, 'revision': 1, 'basis': 'absolute', 'amount': '0.01'},
        'expiries': expiries, 'series': series,
    }
    pins_arr = 'ARRAY[' + ','.join(literal(p) for p in pins) + ']::uuid[]'
    done = as_worker(f"SELECT risk.finish_vol_surface_fit('{claimed_fit['jobId']}','{claimed_fit['leaseToken']}',{pins_arr},{jlit(surf_doc)},{literal(digest(surf_doc))},{jlit({'series': 4, 'solves': 4, 'elapsedMs': 1, 'analyticsTreePrices': 0, 'analyticsMs': 1})});")
    assert done == 'completed', done
    surf_id = query(f"SELECT id FROM trading.vol_surface_revisions WHERE(catalog_id,surface_definition_id,surface_definition_version)=('{catalog}','{def_id}',{def_ver}) ORDER BY publication_order DESC LIMIT 1;")

    ctx_b = capture('approver')
    bind = json.loads(as_user('approver', f"SELECT security.record_vol_surface_binding('{catalog}','{ctx_b}','{frame_at}'::timestamptz,"
        f"{jlit({'requestId': str(uuid4()), 'product': product_on, 'expectedRevision': 0, 'definition': {'id': def_id, 'version': def_ver}, 'effectiveAt': None, 'reason': 'Bind ms v1'})})::text;"))
    ctx_r = capture('risk')

    connected_market = [{'revisionId': rev_id, 'manifestId': 'c' * 64, 'sourceExecutionConvention': 'contract_lot_execution_pnl_v2', 'recipes': [], 'samples': []}]
    def base_policy(scenario_policy='vol_surface_bound_v1'):
        return {
            'curveNumericalPolicy': 'exact_18_fractional_abs_lt_1e24_v1',
            'riskNumericalPolicy': 'exact_rational_portfolio_repricing_v1',
            'futuresConvention': 'contract_lot_execution_pnl_v2',
            'swapConvention': 'independent_side_financial_swap_v2',
            'rateNumericalPolicy': 'rate_curve_lattice30_to_even_18_v1',
            'discountInterpolationPolicy': 'log_discount_geometric_root_to_even_18_v1',
            'bumpConvention': 'absolute_quote_v1', 'bumpBasis': 'trading_tick', 'bumpTicks': 1,
            'futuresOptions': {'numericalPolicy': CRR, 'scenarioPolicy': scenario_policy,
                               'observationRole': 'daily_settlement', 'calibrationFallback': 'option_settlement_at_intrinsic_v1'},
        }

    def cal_for(code, fut='3.2', vol='0.4'):
        return {'instrumentId': str(uuid4()), 'series': {'revision': {'catalogId': ref_catalog, 'revisionId': ref_revision}, 'code': code},
                'numericalPolicy': CRR, 'scenarioPolicy': 'vol_surface_bound_v1', 'baseFutures': fut, 'settlement': '0.1',
                'discountToExpiry': '1', 'mode': 'solved', 'volatility': vol,
                'surface': {'bindingId': bind['id'], 'definitionId': def_id, 'definitionVersion': def_ver, 'surfaceRevisionId': surf_id}}

    cals_fitted = [cal_for('on_fit1_call', '3.2', '0.4'), cal_for('on_fit2_call', '3.4', '0.38')]
    cals_with_gap = cals_fitted + [cal_for('on_gap_call', '3.6', '0.35')]

    def target(sl=None):
        t = {'definitionRevisionId': rev_id, 'product': product_on}
        if sl is not None:
            t['slice'] = sl
        return t

    def bump_parallel(basis='absolute', size='0.01', sl=None):
        conv = 'absolute_annualized_volatility_symmetric_v1' if basis == 'absolute' else 'relative_annualized_volatility_symmetric_v1'
        return {'target': target(sl), 'basis': basis, 'size': size, 'convention': conv}

    def bump_param(param, size='0.01', sl=None):
        return {'target': target(sl), 'basis': 'model_parameter', 'size': size, 'convention': 'model_parameter_volatility_symmetric_v1', 'parameter': param}

    def stress_parallel(basis='absolute', size='0.02', sl=None):
        conv = 'absolute_annualized_volatility_parent_additive_v1' if basis == 'absolute' else 'relative_annualized_volatility_parent_multiplicative_v1'
        return {'target': target(sl), 'size': size, 'convention': conv}

    def stress_param(param, size='0.05', sl=None):
        return {'target': target(sl), 'size': size, 'convention': 'model_parameter_volatility_parent_additive_v1', 'parameter': param}

    def build_job(vol_bumps, vol_stress=None, option_cals=None, scenario_policy='vol_surface_bound_v1', req_extra=None):
        frame_id = str(uuid4())
        req = {
            'context': {'knowledgeMode': 'retained', 'contextId': ctx_r, 'snapshotId': frame_id, 'convention': 'trading_workspace_v1'},
            'bookIds': [book_id], 'portfolioIds': [], 'bumps': [], 'stress': [],
            'volatilityBumps': vol_bumps,
            'convention': 'portfolio_instrument_repricing_v1',
            'numericalPolicy': 'exact_rational_portfolio_repricing_v1',
            'pricingPolicy': base_policy(scenario_policy),
            'detail': 'holdings', 'engineVersion': 'engine_v1',
            **(req_extra or {}),
        }
        if vol_stress is not None:
            req['volatilityStress'] = vol_stress
        frame = {
            'id': frame_id, 'name': 'Synthetic ms job frame', 'contextId': ctx_r, 'at': frame_at, 'businessDate': day,
            'sourceInputs': None, 'resolvesLatestCorrection': False,
            'source': {'definitionRevisionId': rev_id, 'referenceCatalogId': ref_catalog, 'referenceRevisionId': ref_revision},
            'observationIds': all_pins, 'curveContracts': frame_spec['curveContracts'], 'frozenObservationIds': [],
            'supplementalMarkets': {}, 'swapMarketSelections': {}, 'connectedMarkets': connected_market,
            'scenarioAxes': [], 'excludedPositions': [], 'optionCalibrations': cals_fitted if option_cals is None else option_cals,
            'ppaReadContexts': [], 'scope': {'bookIds': [book_id], 'portfolioIds': []},
        }
        if scenario_policy == 'vol_surface_bound_v1':
            frame['volSurfaceBindings'] = [{
                'definitionRevisionId': rev_id, 'product': product_on, 'bindingId': bind['id'], 'bindingRevision': bind['revision'],
                'definitionId': def_id, 'definitionVersion': def_ver, 'surfaceRevisionId': surf_id,
                'model': MODEL, 'solverPolicy': CRR,
            }]
        return req, frame

    def submit(req, frame, expect_error=None):
        stmt = f"risk.submit('{catalog}','{uuid4()}','{ctx_r}','{rev_id}','{frame_at}'::timestamptz,{jlit(req)},{jlit(frame)})"
        if expect_error is None:
            return json.loads(as_user('risk', bound(ctx_r) + f"SELECT {stmt}::text;"))
        as_user('risk', bound(ctx_r) + rejection(f"PERFORM {stmt}", expect_error), end='ROLLBACK')
        return None

    # 1. Pre-0479 parallel absolute/relative still admit cleanly.
    req, frm = build_job([bump_parallel('absolute', '0.01'), bump_parallel('relative', '0.05')], [stress_parallel('absolute', '0.02')])
    j_pre = submit(req, frm)
    check('pre-0479 whole-surface parallel bumps and stress still admit identically', j_pre['shocks'] == 2, j_pre)

    # 2. Per-slice parallel bumps + whole-surface parallel + per-slice stress (including +00:00 ISO-8601 offset) admit cleanly!
    req, frm = build_job(
        [bump_parallel('absolute', '0.01'), bump_parallel('absolute', '0.01', slice_fit1_offset), bump_parallel('relative', '0.05', slice_fit2)],
        [stress_parallel('absolute', '0.02', slice_fit1_offset)],
    )
    j_slice = submit(req, frm)
    check('per-slice parallel bumps (with +00:00 offset) and whole-surface parallel coexist cleanly', j_slice['shocks'] == 3, j_slice)

    # 3. Duplicate per-slice bump differing only in ISO-8601 Z vs +00:00 refused with risk_axis_input!
    req, frm = build_job([bump_parallel('absolute', '0.01', slice_fit1), bump_parallel('absolute', '0.02', slice_fit1_offset)])
    submit(req, frm, expect_error='risk_axis_input')
    check('duplicate per-slice bumps differing only in Z vs +00:00 refused with risk_axis_input', True)

    # 4. Malformed target.slice refused with risk_axis_input (including out-of-range TZ offsets +25:00/+99:99/+00:60 and 7-digit sub-microsecond fractions); unknown or unheld slice refused with risk_job_input.
    for bad_slice in [
        {'expiryAt': slice_fit1['expiryAt']},
        {'expiryAt': slice_fit1['expiryAt'], 'underlyingCode': 'ng_z26', 'extra': 1},
        {'expiryAt': 'not-a-timestamp', 'underlyingCode': 'ng_z26'},
        {'expiryAt': '2026-02-30T19:30:00Z', 'underlyingCode': 'ng_z26'},
        {'expiryAt': '2026-11-24T19:30:00+25:00', 'underlyingCode': 'ng_z26'},
        {'expiryAt': '2026-11-24T19:30:00+99:99', 'underlyingCode': 'ng_z26'},
        {'expiryAt': '2026-11-24T19:30:00+00:60', 'underlyingCode': 'ng_z26'},
        {'expiryAt': '2026-11-24T19:30:00.1234567Z', 'underlyingCode': 'ng_z26'},
        {'expiryAt': '2026-11-24', 'underlyingCode': 'ng_z26'},
        {'expiryAt': slice_fit1['expiryAt'], 'underlyingCode': ''},
        {'expiryAt': slice_fit1['expiryAt'], 'underlyingCode': ' ng_z26 '},
        'ng_z26',
    ]:
        req, frm = build_job([bump_parallel('absolute', '0.01', bad_slice)])
        submit(req, frm, expect_error='risk_axis_input')
    check('malformed target.slice shapes, out-of-range timezone offsets, and sub-microsecond fractions refused deterministically with risk_axis_input', True)

    for bad_held_slice in [slice_unknown, slice_unheld]:
        req, frm = build_job([bump_parallel('absolute', '0.01', bad_held_slice)])
        submit(req, frm, expect_error='risk_job_input')
        req_s, frm_s = build_job([bump_parallel('absolute', '0.01')], [stress_parallel('absolute', '0.02', bad_held_slice)])
        submit(req_s, frm_s, expect_error='risk_job_input')
    check('unknown slice and unheld surface slice refused with risk_job_input on bumps and stress', True)

    # 5. Model-parameter bumps & stress (a, b, c) admit on whole-surface and per-slice; valid non-collinear mixes pass!
    req, frm = build_job(
        [bump_parallel('absolute', '0.01'), bump_param('b', '0.05'), bump_param('c', '0.1'),
         bump_param('a', '0.01', slice_fit1), bump_param('b', '1.5', slice_fit2), bump_param('c', '9.99', slice_fit2)],
        [stress_param('b', '-0.1', slice_fit1), stress_param('c', '0.2')],
        req_extra={'volatilityDynamics': 'sticky_moneyness_model_v1'},
    )
    j_mod = submit(req, frm)
    check('non-collinear [parallel abs, b, c] + per-slice [a, b, c] + parameter stress admit cleanly', j_mod['shocks'] == 6, j_mod)

    # [parallel relative, param a] on same scope AND [a, b, c] on same scope BOTH pass!
    req, frm = build_job([bump_parallel('relative', '0.05'), bump_param('a', '0.01'), bump_param('b', '0.01'), bump_param('c', '0.01')])
    j_rel_a = submit(req, frm)
    check('[parallel relative, a, b, c] on same scope admits cleanly', j_rel_a['shocks'] == 4, j_rel_a)

    # [slice-1 parallel abs, slice-2 param a] passes (distinct scopes)!
    req, frm = build_job([bump_parallel('absolute', '0.01', slice_fit1), bump_param('a', '0.01', slice_fit2)])
    j_diff_scope = submit(req, frm)
    check('[slice-1 parallel abs, slice-2 param a] admits cleanly across distinct scopes', j_diff_scope['shocks'] == 2, j_diff_scope)

    # 6. Model-aware collinearity: [parallel abs, param a] on SAME scope refused with vol_surface_shock_collinear!
    req, frm = build_job([bump_parallel('absolute', '0.01'), bump_param('a', '0.01')])
    submit(req, frm, expect_error='vol_surface_shock_collinear')
    req, frm = build_job([bump_parallel('absolute', '0.01', slice_fit1), bump_param('a', '0.01', slice_fit1_offset)])
    submit(req, frm, expect_error='vol_surface_shock_collinear')
    check('collinear [parallel abs, quadratic a] on same whole-surface or same slice (Z vs +00:00) refused with vol_surface_shock_collinear', True)

    # 7. Parameter validation & bounds: unknown param -> vol_model_param; out-of-range size / missing param / param on parallel -> risk_axis_input.
    req, frm = build_job([bump_param('z', '0.01')])
    submit(req, frm, expect_error='vol_model_param')
    req, frm = build_job([bump_parallel('absolute', '0.01')], [stress_param('rho', '0.05')])
    submit(req, frm, expect_error='vol_model_param')
    check('unknown model parameter refused with vol_model_param on bumps and stress', True)

    # Bounds: a >= 1 refused; b >= 10 refused; c >= 10 refused.
    for p_name, bad_sz in [('a', '1'), ('a', '1.5'), ('b', '10'), ('c', '10.5')]:
        req, frm = build_job([bump_param(p_name, bad_sz)])
        submit(req, frm, expect_error='risk_axis_input')
    # Missing/null parameter on model_parameter bump/stress; parameter set on parallel bump/stress; duplicate param bump.
    bad_param_cases = [
        ([{'target': target(), 'basis': 'model_parameter', 'size': '0.01', 'convention': 'model_parameter_volatility_symmetric_v1'}], None),
        ([{**bump_parallel('absolute', '0.01'), 'parameter': 'a'}], None),
        ([bump_parallel('absolute', '0.01')], [{'target': target(), 'size': '0.02', 'convention': 'model_parameter_volatility_parent_additive_v1'}]),
        ([bump_parallel('absolute', '0.01')], [{**stress_parallel('absolute', '0.02'), 'parameter': 'b'}]),
        ([bump_param('b', '0.01'), bump_param('b', '0.02')], None),
    ]
    for vb, vs in bad_param_cases:
        req, frm = build_job(vb, vs)
        submit(req, frm, expect_error='risk_axis_input')
    check('parameter bounds (a<1, b/c<10), missing/unexpected parameter, and duplicates refused with risk_axis_input', True)

    # 8. Gap expiry rules: model-parameter on gap slice or whole-surface with held gap option -> vol_model_param_unfitted;
    #    per-slice parallel on gap slice AND per-slice model-parameter on fitted sibling slice -> ALLOWED!
    req, frm = build_job([bump_param('b', '0.01', slice_gap)], option_cals=cals_with_gap)
    submit(req, frm, expect_error='vol_model_param_unfitted')
    req, frm = build_job([bump_parallel('absolute', '0.01')], [stress_param('c', '0.05', slice_gap)], option_cals=cals_with_gap)
    submit(req, frm, expect_error='vol_model_param_unfitted')
    req, frm = build_job([bump_param('b', '0.01')], option_cals=cals_with_gap)
    submit(req, frm, expect_error='vol_model_param_unfitted')
    req, frm = build_job([bump_parallel('absolute', '0.01')], [stress_param('b', '0.05')], option_cals=cals_with_gap)
    submit(req, frm, expect_error='vol_model_param_unfitted')
    check('model-parameter bumps and stress hitting gap expiry refused with vol_model_param_unfitted', True)

    req, frm = build_job([bump_parallel('absolute', '0.01', slice_gap), bump_param('b', '0.01', slice_fit1)], option_cals=cals_with_gap)
    j_mixed_gap = submit(req, frm)
    check('per-slice parallel on gap expiry + per-slice model-parameter on fitted sibling slice admit cleanly', j_mixed_gap['shocks'] == 2, j_mixed_gap)

    # 9. Policy guard outside vol_surface_bound_v1 -> vol_surface_shock_policy.
    req_held, frm_held = build_job([bump_param('b', '0.01')], scenario_policy='option_implied_volatility_held_v1')
    submit(req_held, frm_held, expect_error='vol_surface_shock_policy')
    check('model-parameter volatility bumps outside vol_surface_bound_v1 refused with vol_surface_shock_policy', True)

    # 10. Worker replay: claim all submitted jobs and verify risk.read_job_vol_surfaces succeeds cleanly for every one!
    replayed = 0
    while True:
        claimed_raw = as_worker("SELECT coalesce(risk.claim(60,'engine_v1')::text,'');")
        if not claimed_raw:
            break
        claimed = json.loads(claimed_raw)
        surfaces = json.loads(as_worker(f"SELECT risk.read_job_vol_surfaces('{claimed['jobId']}','{claimed['leaseToken']}')::text;"))
        assert len(surfaces) == 1 and surfaces[0]['surfaceRevisionId'] == surf_id, surfaces
        as_worker(f"SELECT risk.finish('{claimed['jobId']}','{claimed['leaseToken']}',NULL,'cancelled');")
        replayed += 1
    check('worker risk.read_job_vol_surfaces replays every admitted pre-0479, per-slice, and model-parameter job cleanly', replayed == 6, replayed)

    # 11. Adversarial worker-replay tampering regressions (F1, F2): submit one clean job, claim it, and verify
    #     tampered request/frame rows in risk.jobs are refused deterministically inside risk.read_job_vol_surfaces!
    req_t, frm_t = build_job([bump_parallel('absolute', '0.01', slice_fit1)])
    j_tamper = submit(req_t, frm_t)
    tid = j_tamper['jobId']
    claimed_t = json.loads(as_worker("SELECT risk.claim(60,'engine_v1')::text;"))
    assert claimed_t['jobId'] == tid, (claimed_t, j_tamper)
    tamper_cases = [
        # Mismatched (basis, convention) attempting to bypass collinearity check on worker replay
        (
            f"UPDATE risk.jobs SET request=jsonb_set(request,'{{volatilityBumps}}',{jlit([bump_parallel('absolute', '0.01'), {'target': target(), 'basis': 'absolute', 'size': '0.01', 'convention': 'model_parameter_volatility_symmetric_v1', 'parameter': 'a'}])}) WHERE id='{tid}';",
            'risk_axis_input',
        ),
        # Duplicate bumps differing only in Z vs +00:00 on worker replay
        (
            f"UPDATE risk.jobs SET request=jsonb_set(request,'{{volatilityBumps}}',{jlit([bump_parallel('absolute', '0.01', slice_fit1), bump_parallel('absolute', '0.02', slice_fit1_offset)])}) WHERE id='{tid}';",
            'risk_axis_input',
        ),
        # Bogus relative stress <= -1 on worker replay
        (
            f"UPDATE risk.jobs SET request=jsonb_set(request,'{{volatilityStress}}',{jlit([{'target': target(), 'size': '-1', 'convention': 'relative_annualized_volatility_parent_multiplicative_v1'}])}) WHERE id='{tid}';",
            'risk_axis_input',
        ),
        # Out-of-range timezone offset +25:00 on worker replay (must not leak raw Postgres 22009)
        (
            f"UPDATE risk.jobs SET request=jsonb_set(request,'{{volatilityBumps}}',{jlit([bump_parallel('absolute', '0.01', {'expiryAt': '2026-11-24T19:30:00+25:00', 'underlyingCode': 'ng_z26'})])}) WHERE id='{tid}';",
            'risk_axis_input',
        ),
        # Empty job_vol_surfaces with non-empty optionCalibrations on worker replay
        (
            f"DELETE FROM risk.job_vol_surfaces WHERE job_id='{tid}';",
            'risk_job_input',
        ),
    ]
    for tamper_sql, expected_err in tamper_cases:
        query(f"""
        BEGIN;
        SET LOCAL session_replication_role = replica;
        {tamper_sql}
        SET LOCAL session_replication_role = origin;
        SET LOCAL SESSION AUTHORIZATION {worker_login};
        {rejection(f"PERFORM risk.read_job_vol_surfaces('{tid}','{claimed_t['leaseToken']}')", expected_err)}
        ROLLBACK;
        """)
    as_worker(f"SELECT risk.finish('{claimed_t['jobId']}','{claimed_t['leaseToken']}',NULL,'cancelled');")
    check('tampered risk.jobs rows (mismatched convention, duplicate Z/+00:00, bad stress, +25:00 TZ, empty job_vol_surfaces) refused deterministically on worker replay', True)

    print('All 0479 model-parameter and per-slice volatility shock DB checks passed.', flush=True)
finally:
    if startup_attempted:
        subprocess.run([str(PG / 'pg_ctl'), '-D', str(data), '-m', 'immediate', 'stop'], capture_output=True, env=env)
    if (owned / '.check-owned').exists() and (owned / '.check-owned').read_text() == marker:
        shutil.rmtree(owned, ignore_errors=True)
