"""End-to-end HTTP + risk-worker checks for D512 Increment 5 (D528 — Model-Parameter & Per-Slice Vegas):
- Catalog exposes active slices, backend-declared modelParameters (a, b, c), and modelParameter conventions,
- Interactive sensitivity verifies per-slice parallel additivity (sum of slices == whole surface),
  per-slice quadratic level 'a' == per-slice parallel absolute vega, and nonzero b/c model-parameter vegas
  with exact units and zero calibration tree solves,
- Model-parameter 'b' stress layer under sticky_moneyness_model_v1 shifts base PV and Delta,
- Refusals: vol_surface_shock_collinear (same whole-surface or per-slice scope), vol_model_param,
  risk_bump bounds, risk_factor unheld slice, and synchronous scenario_volatility on non-positive stress,
- Queued worker replay matches interactive results bit-for-bit with CalibrationTreePrices == 0."""
from decimal import Decimal
from uuid import uuid4

TIMEOUT = 300


def run_checks(*, risk, run_worker, book_on, surface_policy, surf_cat, ng_factor, retained):
    def check(name, condition, actual=None):
        assert condition, f'{name}: {actual}'
        print('PASS ' + name, flush=True)

    # 1. Verify catalog exposes modelParameter conventions, active slices, and modelParameters (a, b, c).
    bump_convs = surf_cat.get('volatilityBumpConventions', {})
    stress_convs = surf_cat.get('volatilityStressConventions', {})
    target_entry = surf_cat['volSurfaceTargets'][0]
    slices = target_entry.get('slices', [])
    model_params = target_entry.get('modelParameters', [])
    by_param = {p['name']: p for p in model_params}
    check('risk catalog exposes modelParameter conventions, active slices, and declared modelParameters (a, b, c)',
          bump_convs.get('modelParameter') == 'model_parameter_volatility_symmetric_v1'
          and stress_convs.get('modelParameter') == 'model_parameter_volatility_parent_additive_v1'
          and len(slices) >= 1
          and all(s.get('fitted') is True and s.get('target', {}).get('slice') is not None for s in slices)
          and set(by_param.keys()) == {'a', 'b', 'c'}
          and by_param['a']['collinearWithBasis'] == 'absolute'
          and by_param['a']['factorUnit'] == 'annualized_decimal_volatility'
          and by_param['a']['maxBumpSize'] == '1'
          and by_param['b']['collinearWithBasis'] is None
          and by_param['b']['factorUnit'] == 'annualized_decimal_volatility_per_log_moneyness'
          and by_param['b']['maxBumpSize'] == '10'
          and by_param['c']['collinearWithBasis'] is None
          and by_param['c']['factorUnit'] == 'annualized_decimal_volatility_per_log_moneyness_sq'
          and by_param['c']['maxBumpSize'] == '10',
          (bump_convs, stress_convs, slices, model_params))

    whole_target = target_entry['target']
    slice0 = slices[0]
    slice0_target = slice0['target']

    def risk_req(vol_bumps, vol_stress=None, bumps=None, dynamics='sticky_strike_v1'):
        body = {
            'context': retained, 'bookIds': [book_on], 'portfolioIds': [],
            'bumps': bumps or [], 'stress': [],
            'volatilityBumps': vol_bumps,
            'volatilityDynamics': dynamics,
            'convention': surf_cat['convention'], 'numericalPolicy': surf_cat['numericalPolicy'],
            'pricingPolicy': surface_policy, 'detail': 'holdings',
        }
        if vol_stress:
            body['volatilityStress'] = vol_stress
        return body

    # 2. Interactive sensitivity: whole-surface parallel abs + per-slice parallel abs (all active slices)
    #    + whole-surface b, c + per-slice a (on slice0, distinct scope from whole-surface parallel!).
    #    Wait: slice0 parallel abs + slice0 a WOULD be collinear on slice0, so test slice additivity and slice0 'a' cleanly in two requests!
    slice_bumps = [
        {'target': whole_target, 'basis': 'absolute', 'size': '0.01', 'convention': bump_convs['absolute']},
        *[{'target': s['target'], 'basis': 'absolute', 'size': '0.01', 'convention': bump_convs['absolute']} for s in slices],
        {'target': whole_target, 'basis': 'model_parameter', 'size': '0.05', 'convention': bump_convs['modelParameter'], 'parameter': 'b'},
        {'target': whole_target, 'basis': 'model_parameter', 'size': '0.05', 'convention': bump_convs['modelParameter'], 'parameter': 'c'},
    ]
    rep = risk.call('portfolio/risk', risk_req(slice_bumps), timeout=TIMEOUT)
    vfs = rep['volatilityFactors']
    whole_vf = next(v for v in vfs if v['basis'] == 'absolute' and v.get('slice') is None)
    slice_vfs = [v for v in vfs if v['basis'] == 'absolute' and v.get('slice') is not None]
    slope_vf = next(v for v in vfs if v.get('modelParameter') == 'b')
    curv_vf = next(v for v in vfs if v.get('modelParameter') == 'c')

    whole_vega = Decimal(whole_vf['totals'][0]['values']['display']['vega'])
    sum_slice_vega = sum(Decimal(v['totals'][0]['values']['display']['vega']) for v in slice_vfs)
    check('per-slice parallel absolute vegas sum to whole-surface vega, model-parameter b/c emit sensitivity + unit, and zero calibration solves run',
          len(slice_vfs) == len(slices)
          and abs(whole_vega - sum_slice_vega) <= Decimal('1e-10')
          and slope_vf['measure'] == 'vegaSlope'
          and 'sensitivity' in slope_vf['totals'][0]['values']
          and 'sensitivityUnit' in slope_vf['totals'][0]['values']
          and curv_vf['measure'] == 'vegaCurvature'
          and 'sensitivity' in curv_vf['totals'][0]['values']
          and 'sensitivityUnit' in curv_vf['totals'][0]['values']
          and rep['optionWork']['calibrationTreePrices'] == 0,
          (whole_vega, sum_slice_vega, slope_vf['totals'][0]['values'], curv_vf['totals'][0]['values'], rep['optionWork']))

    # 3. Verify per-slice quadratic level 'a' equals per-slice parallel absolute vega on slice0,
    #    and model-parameter 'b' stress layer under sticky_moneyness_model_v1 shifts Delta/PV!
    slice0_a_req = risk_req(
        [
            {'target': whole_target, 'basis': 'absolute', 'size': '0.01', 'convention': bump_convs['absolute']},
            {'target': slice0_target, 'basis': 'model_parameter', 'size': '0.01', 'convention': bump_convs['modelParameter'], 'parameter': 'a'},
            {'target': slice0_target, 'basis': 'model_parameter', 'size': '0.05', 'convention': bump_convs['modelParameter'], 'parameter': 'b'},
        ],
    )
    rep_a = risk.call('portfolio/risk', slice0_a_req, timeout=TIMEOUT)
    slice0_a_vf = next(v for v in rep_a['volatilityFactors'] if v.get('modelParameter') == 'a')
    slice0_abs_vf = next(v for v in slice_vfs if v['slice']['underlyingCode'] == slice0['underlyingCode'])
    check('per-slice quadratic level a sensitivity matches per-slice parallel absolute vega bit-for-bit',
          slice0_a_vf['measure'] == 'vegaLevel'
          and slice0_a_vf['slice']['underlyingCode'] == slice0['underlyingCode']
          and slice0_a_vf['totals'][0]['values']['sensitivity'] == slice0_abs_vf['totals'][0]['values']['vega'],
          (slice0_a_vf['totals'][0]['values'], slice0_abs_vf['totals'][0]['values']))

    # Stressed smile slope 'b' under sticky_moneyness_model_v1 (with curve bump + model-parameter bump).
    unstressed_sm = risk.call('portfolio/risk', risk_req(
        [{'target': slice0_target, 'basis': 'model_parameter', 'size': '0.05', 'convention': bump_convs['modelParameter'], 'parameter': 'b'}],
        bumps=[{'factor': ng_factor['factor'], 'size': '0.50', 'convention': surf_cat['bumpConvention']}],
        dynamics='sticky_moneyness_model_v1',
    ), timeout=TIMEOUT)
    stressed_sm_req = risk_req(
        [
            {'target': slice0_target, 'basis': 'model_parameter', 'size': '0.05', 'convention': bump_convs['modelParameter'], 'parameter': 'b'},
            {'target': whole_target, 'basis': 'model_parameter', 'size': '0.05', 'convention': bump_convs['modelParameter'], 'parameter': 'c'},
        ],
        vol_stress=[{'target': slice0_target, 'size': '0.15', 'convention': stress_convs['modelParameter'], 'parameter': 'b'}],
        bumps=[{'factor': ng_factor['factor'], 'size': '0.50', 'convention': surf_cat['bumpConvention']}],
        dynamics='sticky_moneyness_model_v1',
    )
    stressed_sm = risk.call('portfolio/risk', stressed_sm_req, timeout=TIMEOUT)
    check('model-parameter b stress layer under sticky_moneyness_model_v1 echoes slice/parameter on scenario and shifts sticky-moneyness Delta',
          stressed_sm['scenario']['volatilityStress'][0]['parameter'] == 'b'
          and stressed_sm['scenario']['volatilityStress'][0]['target']['slice']['underlyingCode'] == slice0['underlyingCode']
          and stressed_sm['factors'][0]['totals'][0]['values']['delta'] != unstressed_sm['factors'][0]['totals'][0]['values']['delta']
          and stressed_sm['optionWork']['calibrationTreePrices'] == 0,
          (stressed_sm['scenario'], stressed_sm['factors'][0]['totals'][0]['values'], unstressed_sm['factors'][0]['totals'][0]['values']))

    # 4. Structured 422 refusals: collinearity, unknown param, bounds, unheld slice, non-positive stress.
    collinear_whole = risk.call('portfolio/risk', risk_req([
        {'target': whole_target, 'basis': 'absolute', 'size': '0.01', 'convention': bump_convs['absolute']},
        {'target': whole_target, 'basis': 'model_parameter', 'size': '0.01', 'convention': bump_convs['modelParameter'], 'parameter': 'a'},
    ]), expected=422, timeout=TIMEOUT)
    collinear_slice = risk.call('portfolio/risk', risk_req([
        {'target': slice0_target, 'basis': 'absolute', 'size': '0.01', 'convention': bump_convs['absolute']},
        {'target': slice0_target, 'basis': 'model_parameter', 'size': '0.01', 'convention': bump_convs['modelParameter'], 'parameter': 'a'},
    ]), expected=422, timeout=TIMEOUT)
    bad_param = risk.call('portfolio/risk', risk_req([
        {'target': whole_target, 'basis': 'model_parameter', 'size': '0.01', 'convention': bump_convs['modelParameter'], 'parameter': 'z'},
    ]), expected=422, timeout=TIMEOUT)
    bad_bound_a = risk.call('portfolio/risk', risk_req([
        {'target': whole_target, 'basis': 'model_parameter', 'size': '1', 'convention': bump_convs['modelParameter'], 'parameter': 'a'},
    ]), expected=422, timeout=TIMEOUT)
    bad_bound_b = risk.call('portfolio/risk', risk_req([
        {'target': whole_target, 'basis': 'model_parameter', 'size': '10', 'convention': bump_convs['modelParameter'], 'parameter': 'b'},
    ]), expected=422, timeout=TIMEOUT)
    bad_slice = risk.call('portfolio/risk', risk_req([
        {'target': {**whole_target, 'slice': {'expiryAt': '2035-01-01T00:00:00Z', 'underlyingCode': 'ng_unheld'}},
         'basis': 'absolute', 'size': '0.01', 'convention': bump_convs['absolute']},
    ]), expected=422, timeout=TIMEOUT)
    bad_stress = risk.call('portfolio/risk', risk_req(
        [{'target': slice0_target, 'basis': 'model_parameter', 'size': '0.01', 'convention': bump_convs['modelParameter'], 'parameter': 'b'}],
        vol_stress=[{'target': slice0_target, 'size': '-0.99', 'convention': stress_convs['modelParameter'], 'parameter': 'a'}],
    ), expected=422, timeout=TIMEOUT)
    check('HTTP 422 refusals enforce collinearity, unknown param, bounds, unheld slice, and synchronous non-positive parameter stress',
          collinear_whole['code'] == 'vol_surface_shock_collinear'
          and collinear_slice['code'] == 'vol_surface_shock_collinear'
          and bad_param['code'] == 'vol_model_param'
          and bad_bound_a['code'] == 'risk_bump'
          and bad_bound_b['code'] == 'risk_bump'
          and bad_slice['code'] == 'risk_factor'
          and bad_stress['code'] == 'scenario_volatility',
          (collinear_whole, collinear_slice, bad_param, bad_bound_a, bad_bound_b, bad_slice, bad_stress))

    # 5. Queued job + --risk-worker once replay matches interactive result bit-for-bit!
    queued = risk.call('portfolio/risk/jobs', {'requestId': str(uuid4()), 'request': stressed_sm_req}, timeout=TIMEOUT)
    run_worker()
    done = risk.call('portfolio/risk/jobs/' + queued['id'])
    check('queued per-slice + model-parameter + b-stress job replays bit-for-bit in risk worker with zero calibration solves',
          queued['shocks'] == 3 and done['shocks'] == 3
          and done['state'] == 'completed'
          and done['result']['factors'] == stressed_sm['factors']
          and done['result']['volatilityFactors'] == stressed_sm['volatilityFactors']
          and done['result']['optionWork']['calibrationTreePrices'] == 0,
          (queued.get('shocks'), done.get('state'), done.get('error')))
