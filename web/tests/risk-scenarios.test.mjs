import test from 'node:test';
import assert from 'node:assert/strict';

test('configured volatility is a backend selection and explicit overrides retain their exact size',async()=>{
 const {selectedVolSurfaceBump}=await import('../dist/risk-scenarios.js');
 const target={target:{definitionRevisionId:'definition',product:{code:'synthetic'}},shockDefault:{basis:'absolute',amount:'0.07'}};
 const conventions={absolute:'absolute_v1',relative:'relative_v1'};
 assert.deepEqual(selectedVolSurfaceBump(target,'absolute','',conventions),{target:target.target,basis:'absolute',size:'',convention:'absolute_v1',settings:{version:'configured_volatility_risk_v1',selection:'configured'}});
 assert.equal(selectedVolSurfaceBump(target,'absolute','0.023',conventions).settings.selection,'override');
 assert.equal(selectedVolSurfaceBump(target,'absolute','0.023',conventions).size,'0.023');
 assert.equal(selectedVolSurfaceBump(target,'absolute','',conventions).size,'','reset must not copy the offered amount');
});

test('scenario controls transport the exact offered coordinate and explicit decimal size',async()=>{
 const {scenarioShift}=await import('../dist/risk-scenarios.js');
 const offered={id:'computed-a',label:'Synthetic output',coordinate:'computed_output',kind:'points',unit:'USD/unit',factor:{coordinate:'computed_output',target:{kind:'points',curve:{revision:{catalogId:'catalog',revisionId:'revision'},code:'saved'},points:['point-a']}}};
 const before=structuredClone(offered),shift=scenarioShift(offered,'-0.700000000000000001','selected-convention');
 assert.deepEqual(shift,{factor:offered.factor,size:'-0.700000000000000001',convention:'selected-convention'});
 shift.factor.target.points.push('other');assert.deepEqual(offered,before);
});
test('delivery bucket transport preserves the server containment policy and requires explicit bounds',async()=>{
 const {scenarioShift}=await import('../dist/risk-scenarios.js');
 const offered={id:'bucket',label:'Synthetic delivery bucket',coordinate:'market_quote',kind:'delivery_bucket',unit:'USD/unit',factor:{coordinate:'market_quote',target:{kind:'delivery_bucket',curve:{code:'synthetic'},from:null,to:null,convention:'selected-containment-policy'}}};
 assert.throws(()=>scenarioShift(offered,'1','selected-convention',{from:'',to:''}),/delivery/);
 assert.deepEqual(scenarioShift(offered,'1','selected-convention',{from:'2027-01-01',to:'2027-04-01'}).factor.target,{...offered.factor.target,from:'2027-01-01',to:'2027-04-01'});
 assert.equal(offered.factor.target.from,null);
});
test('rejected scenario admission releases only a first attempt and never erases an uncertain original job',async()=>{
 const {knownRiskRejection}=await import('../dist/risk-scenarios.js');
 const {PendingCommand}=await import('../dist/pending-command.js');
 const pending=new PendingCommand(knownRiskRejection);
 pending.begin('portfolio/risk/jobs',{request:{bumps:[]}});
 pending.failed('scenario_bucket',pending.sending());
 assert.equal(pending.command,undefined);
 pending.begin('portfolio/risk/jobs',{request:{bumps:[]}});
 const original=pending.command;
 pending.failed(undefined,pending.sending());
 pending.failed('scenario_target',pending.sending());
 assert.equal(pending.command,original);
 assert.equal(pending.command.uncertain,true);
});
test('typed joint refusals are definite first-attempt refusals while an uncertain write retains its identity',async()=>{
 const {knownRiskRejection}=await import('../dist/risk-scenarios.js');
 const {PendingCommand}=await import('../dist/pending-command.js');
 for(const code of ['risk_parametric_policy','risk_parametric_scope','risk_parametric_delta','risk_parametric_capacity','risk_history_capture','risk_history_manifest','risk_joint_contract','risk_joint_input','risk_scenario_capacity','risk_size','risk_job_run']){
  const p=new PendingCommand(knownRiskRejection);p.begin('portfolio/risk/jobs',{request:{joint:{}}});p.failed(code,p.sending());assert.equal(p.command,undefined,code);
  p.begin('portfolio/risk/jobs',{request:{joint:{}}});const original=p.command;p.failed(undefined,p.sending());p.failed(code,p.sending());assert.equal(p.command,original,code);
 }
});

test('historical SQL admission refusals clear only a definitely rejected first command',async()=>{
 const {knownRiskRejection}=await import('../dist/risk-scenarios.js');const {PendingCommand}=await import('../dist/pending-command.js');
 for(const code of ['risk_historical_input','risk_statistical_history']){
  const fresh=new PendingCommand(knownRiskRejection);fresh.begin('portfolio/risk/jobs',{request:{historical:{}}});fresh.failed(code,fresh.sending());assert.equal(fresh.command,undefined,code);
  const retry=new PendingCommand(knownRiskRejection);retry.begin('portfolio/risk/jobs',{request:{historical:{}}});retry.failed('transport',retry.sending());retry.failed(code,retry.sending());assert.ok(retry.command,code);
 }
});

test('Monte Carlo preparation refusals release fresh submissions and preserve previously uncertain requests',async()=>{
 const {knownRiskRejection}=await import('../dist/risk-scenarios.js'),{PendingCommand}=await import('../dist/pending-command.js');
 for(const code of ['risk_monte_carlo_policy','risk_monte_carlo_scope','risk_monte_carlo_history','risk_monte_carlo_capacity','risk_monte_carlo_covariance','risk_monte_carlo_numeric','risk_monte_carlo_exposures','risk_monte_carlo_input','risk_parametric_numeric','risk_result_limit']){
  const fresh=new PendingCommand(knownRiskRejection);fresh.begin('portfolio/risk/jobs',{request:{monteCarlo:{}}});fresh.failed(code,fresh.sending());assert.equal(fresh.command,undefined,code);
  const retry=new PendingCommand(knownRiskRejection);retry.begin('portfolio/risk/jobs',{request:{monteCarlo:{}}});const original=retry.command;retry.failed('transport',retry.sending());retry.failed(code,retry.sending());assert.equal(retry.command,original,code);assert.equal(retry.command.uncertain,true);
 }
});

test('volatility surface shock and stress transport requires explicit target, basis, size and convention and clones targets',async()=>{
 const {volSurfaceBump,volSurfaceShift,knownRiskRejection}=await import('../dist/risk-scenarios.js');
 const target={id:'vol:def:on',label:'Synthetic Gas Option (on)',target:{definitionRevisionId:'d1',product:{referenceCatalogId:'c1',referenceRevisionId:'r1',code:'on'}},
  surfaceRevisionId:'s1',bindingId:'b1',bindingRevision:1,productCode:'on',productName:'Synthetic Gas Option',definitionId:'def1',definitionVersion:1,definitionCode:'on_def',definitionName:'ON Def',
  model:'smile_quadratic_log_moneyness_v1',solverPolicy:'american_futures_option_crr_v1',activeSeriesCount:4,shockDefault:{id:'sd1',revision:1,basis:'relative',amount:'0.05'}};
 const bumpConventions={absolute:'parallel_vol_surface_absolute_v1',relative:'parallel_vol_surface_relative_v1'};
 const stressConventions={absolute:'annualized_volatility_parent_additive_v1',relative:'relative_annualized_volatility_parent_multiplicative_v1'};
 const abs=volSurfaceBump(target,'absolute',' 0.01 ',bumpConventions);
 assert.deepEqual(abs,{target:target.target,basis:'absolute',size:'0.01',convention:bumpConventions.absolute});
 abs.target.product.code='mutated';
 assert.equal(target.target.product.code,'on');
 assert.deepEqual(volSurfaceBump(target,'relative','0.05',bumpConventions),{target:target.target,basis:'relative',size:'0.05',convention:bumpConventions.relative});
 assert.deepEqual(volSurfaceShift(target,'relative','-0.10',stressConventions),{target:target.target,size:'-0.10',convention:stressConventions.relative});
 assert.throws(()=>volSurfaceBump(undefined,'absolute','0.01',bumpConventions),/volatility surface or curve/i);
 assert.throws(()=>volSurfaceBump(target,'','0.01',bumpConventions),/shock basis/i);
 assert.throws(()=>volSurfaceBump(target,'relative','',bumpConventions),/relative volatility bump/i);
 assert.throws(()=>volSurfaceShift(target,'','0.05',stressConventions),/stress convention/i);
 assert.equal(knownRiskRejection('vol_surface_shock_policy'),true);
 assert.equal(knownRiskRejection('scenario_volatility'),true);
});

test('per-slice and model-parameter volatility shocks enforce fitted slices, collinearity and Increment 5 refusals',async()=>{
 const {volSurfaceBump,volSurfaceShift,volSurfaceShockConflict,knownRiskRejection}=await import('../dist/risk-scenarios.js');
 const baseRef={definitionRevisionId:'d1',product:{referenceCatalogId:'c1',referenceRevisionId:'r1',code:'on'}};
 const fittedSlice={id:'s_fit',expiryAt:'2026-11-24T19:30:00Z',underlyingCode:'ng_z26',label:'ng_z26 · 2026-11-24',status:'fitted',fitted:true,activeSeriesCount:3,
  parameters:{a:'0.4',b:'-0.2',c:'0.3'},target:{...baseRef,slice:{expiryAt:'2026-11-24T19:30:00Z',underlyingCode:'ng_z26'}}};
 const gapSlice={id:'s_gap',expiryAt:'2026-12-24T19:30:00Z',underlyingCode:'ng_f27',label:'ng_f27 · 2026-12-24',status:'vol_fit_insufficient_strikes',fitted:false,activeSeriesCount:1,
  parameters:null,target:{...baseRef,slice:{expiryAt:'2026-12-24T19:30:00Z',underlyingCode:'ng_f27'}}};
 const modelParameters=[
  {name:'a',label:'Level (a)',measure:'vegaLevel',measureLabel:'Level vega (a)',factorUnit:'annualized_decimal_volatility',unitLabelSuffix:'vol pt',perUnit:'0.01',maxBumpSize:'1',collinearWithBasis:'absolute'},
  {name:'b',label:'Slope (b)',measure:'vegaSlope',measureLabel:'Slope vega (b)',factorUnit:'annualized_decimal_volatility_per_log_moneyness',unitLabelSuffix:'0.01 slope',perUnit:'0.01',maxBumpSize:'10',collinearWithBasis:null},
  {name:'c',label:'Curvature (c)',measure:'vegaCurvature',measureLabel:'Curvature vega (c)',factorUnit:'annualized_decimal_volatility_per_log_moneyness_sq',unitLabelSuffix:'0.01 curvature',perUnit:'0.01',maxBumpSize:'10',collinearWithBasis:null},
 ];
 const target={id:'vol:def:on',label:'Synthetic Gas Option (on)',target:baseRef,surfaceRevisionId:'s1',bindingId:'b1',bindingRevision:1,productCode:'on',productName:'Synthetic Gas Option',
  definitionId:'def1',definitionVersion:1,definitionCode:'on_def',definitionName:'ON Def',model:'smile_quadratic_log_moneyness_v1',solverPolicy:'american_futures_option_crr_v1',
  activeSeriesCount:4,allActiveSlicesFitted:false,slices:[fittedSlice,gapSlice],modelParameters,shockDefault:{id:'sd1',revision:1,basis:'absolute',amount:'0.01'}};
 const bumpConvs={absolute:'absolute_annualized_volatility_symmetric_v1',relative:'relative_annualized_volatility_symmetric_v1',modelParameter:'model_parameter_volatility_symmetric_v1'};
 const stressConvs={absolute:'absolute_annualized_volatility_parent_additive_v1',relative:'relative_annualized_volatility_parent_multiplicative_v1',modelParameter:'model_parameter_volatility_parent_additive_v1'};

 const slicePar=volSurfaceBump(target,'absolute','0.01',bumpConvs,'s_gap');
 assert.deepEqual(slicePar,{target:gapSlice.target,basis:'absolute',size:'0.01',convention:bumpConvs.absolute});
 const sliceB=volSurfaceBump(target,'param:b','0.05',bumpConvs,'s_fit');
 assert.deepEqual(sliceB,{target:fittedSlice.target,basis:'model_parameter',size:'0.05',convention:bumpConvs.modelParameter,parameter:'b'});
 const stressC=volSurfaceShift(target,'param:c','-0.1',stressConvs,'s_fit');
 assert.deepEqual(stressC,{target:fittedSlice.target,size:'-0.1',convention:stressConvs.modelParameter,parameter:'c'});

 // Unfitted slice or surface with an unfitted active slice refuses model-parameter bumps & stress.
 assert.throws(()=>volSurfaceBump(target,'param:b','0.05',bumpConvs,'s_gap'),/fitted expiry slice/i);
 assert.throws(()=>volSurfaceShift(target,'param:b','0.05',stressConvs,'s_gap'),/fitted expiry slice/i);
 assert.throws(()=>volSurfaceBump(target,'param:b','0.05',bumpConvs),/every active expiry slice to be fitted/i);

 // Collinearity: [absolute, quadratic a] on same scope refused; generic relative collinearity refused; [absolute, b] and distinct scopes allowed.
 const existing=[{surfaceId:'vol:def:on',sliceId:'s_fit',basis:'absolute',collinearWithBasis:null}];
 assert.match(volSurfaceShockConflict(existing,{surfaceId:'vol:def:on',sliceId:'s_fit',basis:'model_parameter',parameter:'a',collinearWithBasis:'absolute'})??'',/collinear/i);
 assert.match(volSurfaceShockConflict([{surfaceId:'vol:def:on',sliceId:'s_fit',basis:'relative',collinearWithBasis:null}],{surfaceId:'vol:def:on',sliceId:'s_fit',basis:'model_parameter',parameter:'scale',collinearWithBasis:'relative'})??'',/collinear/i);
 assert.equal(volSurfaceShockConflict(existing,{surfaceId:'vol:def:on',sliceId:'s_fit',basis:'model_parameter',parameter:'b',collinearWithBasis:null}),null);
 assert.equal(volSurfaceShockConflict(existing,{surfaceId:'vol:def:on',sliceId:'',basis:'model_parameter',parameter:'a',collinearWithBasis:'absolute'}),null);
 for(const code of ['vol_surface_shock_collinear','vol_model_param','vol_model_param_unfitted'])
  assert.equal(knownRiskRejection(code),true,code);
});

test('curve volatility term-structure targets support whole-curve and monthly-bucket shocks, clone refs, refuse model parameters and recognize 8A refusals',async()=>{
 const {volSurfaceBump,volSurfaceShift,isCurveVolTarget,knownRiskRejection}=await import('../dist/risk-scenarios.js');
 const baseRef={definitionRevisionId:'d1',kind:'curve_vol',curve:'local_power'};
 const feb={id:'2026-02',month:'2026-02',label:'Feb 2026',activeInputCount:3,target:{...baseRef,bucketMonth:'2026-02'}};
 const mar={id:'2026-03',month:'2026-03',label:'Mar 2026',activeInputCount:2,target:{...baseRef,bucketMonth:'2026-03'}};
 const curveTarget={
  id:'curve_vol:c1:d1:local_power',kind:'curve_vol',label:'Local Power (local_power) — curve volatility',
  definitionRevisionId:'d1',curveCode:'local_power',curveName:'Local Power',surfaceRevisionId:'cv1',
  target:baseRef,activeInputCount:5,buckets:[feb,mar],
  shockDefault:{id:'csd1',revision:2,basis:'absolute',amount:'0.02'},
 };
 const bumpConvs={absolute:'vol_surface_parallel_absolute_v1',relative:'vol_surface_parallel_relative_v1',modelParameter:'vol_surface_model_parameter_v1'};
 const stressConvs={absolute:'vol_surface_parallel_absolute_stress_v1',relative:'vol_surface_parallel_relative_stress_v1',modelParameter:'vol_surface_model_parameter_stress_v1'};
 assert.equal(isCurveVolTarget(curveTarget),true);
 const whole=volSurfaceBump(curveTarget,'absolute','0.02',bumpConvs);
 assert.deepEqual(whole,{target:baseRef,basis:'absolute',size:'0.02',convention:bumpConvs.absolute});
 whole.target.curve='mutated';
 assert.equal(curveTarget.target.curve,'local_power');
 const bucketed=volSurfaceBump(curveTarget,'relative','0.05',bumpConvs,'2026-02');
 assert.deepEqual(bucketed,{target:feb.target,basis:'relative',size:'0.05',convention:bumpConvs.relative});
 const stressBucket=volSurfaceShift(curveTarget,'absolute','-0.03',stressConvs,'2026-03');
 assert.deepEqual(stressBucket,{target:mar.target,size:'-0.03',convention:stressConvs.absolute});
 assert.throws(()=>volSurfaceBump(curveTarget,'absolute','0.01',bumpConvs,'2026-04'),/monthly volatility bucket/i);
 assert.throws(()=>volSurfaceBump(curveTarget,'param:b','0.05',bumpConvs),/shock basis|model parameter/i);
 for(const code of ['curve_vol_surface_bound_target','curve_vol_surface_binding_missing','curve_vol_surface_binding_stale','vol_surface_slice_missing','vol_surface_slice_ambiguous','vol_surface_atm_unfitted','vol_surface_atm_nonpositive'])
  assert.equal(knownRiskRejection(code),true,code);
});
