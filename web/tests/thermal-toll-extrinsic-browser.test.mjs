import test from 'node:test';
import assert from 'node:assert/strict';
import {browserAvailable,browserTestTimeout,withBrowserPage} from './browser-page.mjs';

const settings={skip:!browserAvailable,timeout:browserTestTimeout};
const page='<meta name="viewport" content="width=device-width,initial-scale=1"><link rel="stylesheet" href="/app.css"><main id="details"></main>';

const tradeUuid='11111111-2222-4333-8444-555555555555';
const bindingUuid='22222222-2222-4333-8444-555555555555';
const policyUuid='aaaaaaaa-bbbb-4ccc-8ddd-eeeeeeeeeeee';
const ctxUuid='cccccccc-dddd-4eee-8fff-111111111111';

const sideGroups=[{
 instrumentId:bindingUuid,
 bindingId:bindingUuid,
 label:'Operating right',
 sides:[{
  slot:0,
  sideId:'33333333-2222-4333-8444-555555555555',
  label:'Power output',
  roleLabel:'Power output',
  directionLabel:'Long (+1)',
  overviewSections:[{label:'Pricing',values:[{label:'Curve',value:'Local power · all-in prices'}]}],
 }],
}];

const readResponse={
 tradeId:tradeUuid,
 bindingId:bindingUuid,
 instrumentId:bindingUuid,
 revision:1,
 resourceKind:'thermal',
 sideGroups,
 retainedSource:{snapshotId:'cut',contextId:ctxUuid,asOf:'2020-12-15T16:00:00Z',businessDate:'2020-12-15',knownAt:'2020-12-15T16:00:00Z'},
 context:{contextId:ctxUuid,effectiveOn:'2020-12-15',knownAt:'2020-12-15T16:00:00Z'},
 asOf:'2020-12-15T16:00:00Z',
 valuationPolicy:null,
 extrinsicValuation:null,
 extrinsicRefusal:null,
 extrinsicModels:[
  {model:'thermal_toll_supplied_plan_v1',kind:'supplied_plan',dayCount:null,numericalPolicy:null},
  {model:'thermal_toll_2f_lattice_dp_v1',kind:'extrinsic',dayCount:'act_365_fixed_instant_v1',numericalPolicy:'thermal_toll_2f_lattice_dp_exact_v1'},
  {model:'thermal_toll_2f_lsmc_v1',kind:'extrinsic',dayCount:'act_365_fixed_instant_v1',numericalPolicy:'thermal_toll_2f_lsmc_antithetic_v1'},
  {model:'thermal_toll_1f_spark_lattice_dp_v1',kind:'extrinsic',dayCount:'act_365_fixed_instant_v1',numericalPolicy:'thermal_toll_1f_spark_lattice_dp_exact_v1'},
 ],
};

const extrinsicResponse={
 tradeId:tradeUuid,
 model:'thermal_toll_2f_lattice_dp_v1',
 dayCount:'act_365_fixed_instant_v1',
 numericalPolicy:'thermal_toll_2f_lattice_dp_exact_v1',
 measure:'thermal_toll_extrinsic_present_value',
 measureLabel:'Thermal toll extrinsic PV',
 currency:'USD',
 powerUnit:'USD/MWh',
 fuelUnit:'USD/MMBtu',
 fuelQuantityBasis:'guaranteed',
 heatRate:'8.5',
 variableCostPerMwh:'0.5',
 totalPresentValue:'4250.50',
 totalPresentValueExact:'4250.5',
 intrinsicPresentValue:'620.00',
 intrinsicPresentValueExact:'620',
 extrinsicValue:'3630.50',
 extrinsicValueExact:'3630.5',
 suppliedPlanPresentValue:'-250.00',
 suppliedPlanPresentValueExact:'-250',
 accessFeePresentValue:'-250.00',
 operatingPresentValue:'4500.50',
 intrinsicOperatingPresentValue:'870.00',
 expectedTotalEnergyMwh:'1240.5',
 expectedTotalFuel:'10720.25',
 expectedTotalStarts:'1.12',
 volatilitySources:[
  {curve:'local_power_all_in',sourceMode:'direct_curve_marks_v1',productCode:null,monthlyVolatilities:[{month:'2021-01',volatility:'0.55',sourceKind:'curve_term_structure_v1'}]},
  {curve:'local_gas',sourceMode:'direct_curve_marks_v1',productCode:null,monthlyVolatilities:[{month:'2021-01',volatility:'0.4',sourceKind:'curve_term_structure_v1'}]},
 ],
 correlationSources:[
  {firstCurve:'local_gas',secondCurve:'local_power_all_in',month:'2021-01',correlation:'0.35'},
 ],
 expectedIntervals:[
  {start:'2021-01-10T00:00:00Z',end:'2021-01-10T01:00:00Z',operatingDate:'2021-01-10',hourBeginning:0,minute:0,expectedOutputMw:'0',expectedEnergyMwh:'0',expectedFuel:'0',expectedOnlineProbability:'0',expectedStartProbability:'0',availableMw:'100',forwardPowerPrice:'28.95',forwardFuelPrice:'3.27',forwardSparkSpread:'0.655',powerVolatility:'0.55',fuelVolatility:'0.4',powerFuelCorrelation:'0.35'},
  {start:'2021-01-10T01:00:00Z',end:'2021-01-10T02:00:00Z',operatingDate:'2021-01-10',hourBeginning:1,minute:0,expectedOutputMw:'55.2',expectedEnergyMwh:'55.2',expectedFuel:'480.4',expectedOnlineProbability:'0.78',expectedStartProbability:'0.78',availableMw:'100',forwardPowerPrice:'28.95',forwardFuelPrice:'3.27',forwardSparkSpread:'0.655',powerVolatility:'0.55',fuelVolatility:'0.4',powerFuelCorrelation:'0.35'},
 ],
 greeks:{
  powerBumpSize:'0.5',fuelBumpSize:'0.05',volatilityBumpSize:'0.01',powerUnit:'USD/MWh',fuelUnit:'USD/MMBtu',currency:'USD',
  curves:[
   {role:'power',curve:'local_power_all_in',priceUnit:'USD/MWh',bumpSize:'0.5',delta:'1180.25',gamma:'110.4',upPnl:'603.9',downPnl:'-576.3'},
   {role:'fuel',curve:'local_gas',priceUnit:'USD/MMBtu',bumpSize:'0.05',delta:'-9850.5',gamma:'9200.1',upPnl:'-481.0',downPnl:'504.0'},
  ],
  parallelVegas:[
   {curve:'local_power_all_in',month:null,underlyingCode:null,bumpSize:'0.01',vega:'5400.2',upPnl:'54.0',downPnl:'-54.0'},
   {curve:'local_gas',month:null,underlyingCode:null,bumpSize:'0.01',vega:'3900.8',upPnl:'39.0',downPnl:'-39.0'},
  ],
  monthlyVegas:[
   {curve:'local_power_all_in',month:'2021-01',underlyingCode:null,bumpSize:'0.01',vega:'5400.2',upPnl:'54.0',downPnl:'-54.0'},
   {curve:'local_gas',month:'2021-01',underlyingCode:null,bumpSize:'0.01',vega:'3900.8',upPnl:'39.0',downPnl:'-39.0'},
  ],
  refusals:[{target:'local_power_all_in',kind:'monthly_vega',code:'vol_shock_negative',message:'Downward volatility shock reached zero.'}],
 },
 work:{intervals:2,dispatchLevels:5,peakPhysicalStates:16,totalPhysicalStates:32,latticeEpochs:2,leadQuadratureNodes:64,maxMarketNodesPerEpoch:19,totalEvaluatedStates:608,pathCount:0,basisOrder:0},
};

const holding={
 instrumentType:'operating_right',
 tradeId:tradeUuid,
 bindingId:bindingUuid,
 tradeReference:'OP-THERM-1',
 instrumentReference:'CCGT-100',
 book:'Power Desk',
 revision:'1',
 executedAt:'2020-12-15T16:00:00Z',
 unavailableReason:null,
 booking:{},
};

test('extrinsic thermal tolling panel starts with no silent default, renders KPIs, correlation, Power/Fuel Greeks, dispatch SVG, verbatim audit UUIDs and records policy',settings,()=>withBrowserPage(page,async evaluate=>{
 await evaluate(`(async()=>{
  const {readRetainedSideTrade}=await import('/retained-side-trade-view.js');
  const {attachReadReferences,readReferences}=await import('/read-references.js');
  const {setCurveNames}=await import('/market-view.js');
  setCurveNames([
   {code:'local_power_all_in',name:'Local power · all-in prices'},
   {code:'local_gas',name:'Regional gas forwards'},
  ]);
  window.sent=[];window.recordedCount=0;window.extrinsicRefs=null;
  const retainedContext=attachReadReferences(
   {snapshotId:'cut',knowledgeMode:'retained',contextId:${JSON.stringify(ctxUuid)}},
   {[${JSON.stringify(ctxUuid)}]:'proof-token-123'},
  );
  const view=await readRetainedSideTrade(async(path,body)=>{
   sent.push({path,body});
   if(path==='physical/power-trades/extrinsic')window.extrinsicRefs=readReferences(body);
   if(path==='physical/power-trades/get')return ${JSON.stringify(readResponse)};
   if(path==='physical/power-trades/extrinsic')return ${JSON.stringify(extrinsicResponse)};
   if(path==='physical/power-trades/valuation-policy')return {operationId:body.operationId,tradeId:body.tradeId,policyId:${JSON.stringify(policyUuid)},revision:1,model:body.model,changed:true};
   throw Error('Unexpected path: '+path);
  },retainedContext,${JSON.stringify(holding)},
  {working:{snapshotId:'cut',knowledgeMode:'current'},recorded:()=>{window.recordedCount++;}});
  view.view('UTC').termsContent(document.getElementById('details'));
 })()`);

 // Zero silent default on initial mount.
 assert.equal(await evaluate("document.getElementById('thermal-toll-extrinsic-model').value"),'');
 assert.equal(await evaluate("document.getElementById('thermal-toll-extrinsic-evaluate').disabled"),true);
 const initText=await evaluate("document.getElementById('thermal-toll-extrinsic-panel').textContent");
 assert.ok(initText.includes('no stochastic policy recorded'));

 // Select 2F correlated lattice DP and evaluate with explicit parameters.
 await evaluate(`(()=>{
  const set=(id,val)=>{const c=document.getElementById(id);c.value=val;c.dispatchEvent(new Event('input',{bubbles:true}));c.dispatchEvent(new Event('change',{bubbles:true}));};
  set('thermal-toll-extrinsic-model','thermal_toll_2f_lattice_dp_v1');
  set('thermal-toll-extrinsic-power-alpha','2.5');
  set('thermal-toll-extrinsic-fuel-alpha','1.25');
  set('thermal-toll-extrinsic-levels','5');
  document.getElementById('thermal-toll-extrinsic-evaluate').click();
 })()`);
 await evaluate('new Promise(r=>setTimeout(r,150))');

 const evalCall=await evaluate("sent.find(r=>r.path==='physical/power-trades/extrinsic')");
 assert.equal(evalCall.body.model,'thermal_toll_2f_lattice_dp_v1');
 assert.equal(evalCall.body.includeGreeks,true);
 assert.equal(evalCall.body.parameters.dispatchLevels,5);
 assert.deepEqual(await evaluate('window.extrinsicRefs'),{[ctxUuid]:'proof-token-123'});

 const text=await evaluate("document.getElementById('thermal-toll-extrinsic-panel').textContent");
 assert.ok(text.includes('4250.50 USD'));
 assert.ok(text.includes('3630.50 USD'));
 assert.ok(text.includes('Local power · all-in prices'));
 assert.ok(text.includes('Regional gas forwards'));
 assert.ok(text.includes('Power–fuel correlation marks'));
 assert.ok(text.includes('Power and fuel price sensitivities and monthly vega ladder'));
 assert.ok(text.includes('Downward volatility shock reached zero.'));
 assert.ok(await evaluate("!!document.querySelector('.thermal-dispatch-svg rect')"));
 const overflow=await evaluate("(()=>{const d=document.getElementById('details'),p=document.getElementById('thermal-toll-extrinsic-panel');return {hostW:d.clientWidth,panelW:p.getBoundingClientRect().width,panelScrollW:p.scrollWidth};})()");
 assert.ok(overflow.panelW<=overflow.hostW+2,`Expected panel width (${overflow.panelW}) to stay within container (${overflow.hostW})`);
 assert.ok(overflow.panelScrollW<=overflow.hostW+2,`Expected panel scrollWidth (${overflow.panelScrollW}) to stay contained within container (${overflow.hostW})`);

 const auditText=await evaluate("document.querySelector('.storage-extrinsic-audit').textContent");
 assert.ok(auditText.includes('2 intervals · 5 dispatch levels · 16 peak states'));
 assert.ok(auditText.includes('Actual/365 Fixed'));
 assert.ok(auditText.includes(tradeUuid));

 // Record valuation policy with explicit reason.
 await evaluate(`(()=>{
  const r=document.getElementById('thermal-toll-extrinsic-reason');
  r.value='Adopt 2F correlated lattice DP for winter thermal toll';
  r.dispatchEvent(new Event('input',{bubbles:true}));
  document.getElementById('thermal-toll-extrinsic-record').click();
 })()`);
 await evaluate('new Promise(r=>setTimeout(r,100))');

 const recCall=await evaluate("sent.find(r=>r.path==='physical/power-trades/valuation-policy')");
 assert.equal(recCall.body.model,'thermal_toll_2f_lattice_dp_v1');
 assert.equal(recCall.body.expectedRevision,0);
 assert.equal(recCall.body.reason,'Adopt 2F correlated lattice DP for winter thermal toll');
 assert.equal(await evaluate('window.recordedCount'),1);
}));

test('unconfirmed thermal toll policy command survives panel remount and history + intervals refresh live on timezone change',settings,()=>withBrowserPage(page,async evaluate=>{
 const activeRead={
  ...readResponse,
  valuationPolicy:{policyId:policyUuid,revision:2,model:'thermal_toll_1f_spark_lattice_dp_v1',parameters:{meanReversionRate:'2.0',dispatchLevels:5},reason:'Desk spark model rev 2',effectiveAt:'2020-12-15T15:00:00Z',publicationOrder:2},
  extrinsicValuation:{...extrinsicResponse,model:'thermal_toll_1f_spark_lattice_dp_v1',numericalPolicy:'thermal_toll_1f_spark_lattice_dp_exact_v1'},
 };
 await evaluate(`(async()=>{
  const {readRetainedSideTrade}=await import('/retained-side-trade-view.js');
  const {refreshUserTimes}=await import('/user-time-display.js');
  window.refreshUserTimes=refreshUserTimes;
  window.sent=[];window.recordedCount=0;window.policyAttempt=0;
  window.detail=await readRetainedSideTrade(async(path,body)=>{
   sent.push({path,body});
   if(path==='physical/power-trades/get')return ${JSON.stringify(activeRead)};
   if(path==='physical/power-trades/valuation-policy/history'){
    if(body.offset===0)return {tradeId:${JSON.stringify(tradeUuid)},instrumentId:${JSON.stringify(bindingUuid)},revisions:[{policyId:${JSON.stringify(policyUuid)},revision:2,model:'thermal_toll_1f_spark_lattice_dp_v1',parameters:{meanReversionRate:'2.0',dispatchLevels:5},reason:'Desk spark model rev 2',effectiveAt:'2020-12-15T15:00:00Z',publicationOrder:2}],hasMore:true};
    return {tradeId:${JSON.stringify(tradeUuid)},instrumentId:${JSON.stringify(bindingUuid)},revisions:[{policyId:'99999999-bbbb-4ccc-8ddd-eeeeeeeeeeee',revision:1,model:'thermal_toll_supplied_plan_v1',parameters:null,reason:'Initial rev 1',effectiveAt:'2020-12-14T10:00:00Z',publicationOrder:1}],hasMore:false};
   }
   if(path==='physical/power-trades/valuation-policy'){
    window.policyAttempt++;
    if(window.policyAttempt===1){const err=Error('Outcome unknown');err.code='thermal_toll_outcome_unknown';throw err;}
    return {operationId:body.operationId,tradeId:body.tradeId,policyId:${JSON.stringify(policyUuid)},revision:3,model:body.model,changed:true};
   }
   throw Error('Unexpected path: '+path);
  },{snapshotId:'cut',knowledgeMode:'retained',contextId:${JSON.stringify(ctxUuid)}},${JSON.stringify(holding)},
  {working:{snapshotId:'cut',knowledgeMode:'current'},recorded:()=>{window.recordedCount++;}});
  window.disposeFirst=window.detail.view('UTC').termsContent(document.getElementById('details'));
 })()`);
 await evaluate('new Promise(r=>setTimeout(r,120))');

 assert.equal(await evaluate("!!document.getElementById('thermal-toll-extrinsic-history-more')"),true);
 await evaluate("document.getElementById('thermal-toll-extrinsic-history-more').click()");
 await evaluate('new Promise(r=>setTimeout(r,120))');
 assert.equal(await evaluate("!!document.getElementById('thermal-toll-extrinsic-history-more')"),false);

 const histUtc=await evaluate("document.querySelector('#thermal-toll-extrinsic-history').textContent");
 assert.ok(histUtc.includes('3:00 PM UTC'),`Expected UTC history instant: ${histUtc}`);
 await evaluate("window.refreshUserTimes(document,'America/New_York')");
 await evaluate('new Promise(r=>setTimeout(r,100))');
 const histNy=await evaluate("document.querySelector('#thermal-toll-extrinsic-history').textContent");
 assert.ok(histNy.includes('10:00 AM EST'),`Expected EST history instant after refreshUserTimes: ${histNy}`);

 // Submit policy change with uncertain outcome, remount, and retry with same operationId.
 await evaluate(`(()=>{
  const r=document.getElementById('thermal-toll-extrinsic-reason');
  r.value='Update spark mean reversion to 3.0';
  r.dispatchEvent(new Event('input',{bubbles:true}));
  const a=document.getElementById('thermal-toll-extrinsic-spark-alpha');
  a.value='3.0';
  a.dispatchEvent(new Event('input',{bubbles:true}));
  document.getElementById('thermal-toll-extrinsic-record').click();
 })()`);
 await evaluate('new Promise(r=>setTimeout(r,100))');

 assert.equal(await evaluate("window.detail.updatesBlocked()"),true);
 assert.equal(await evaluate("window.detail.unsaved()"),true);
 const firstOpId=await evaluate("sent.filter(r=>r.path==='physical/power-trades/valuation-policy')[0].body.operationId");

 // Remount and confirm retry button reuses the exact same operationId.
 await evaluate(`(()=>{
  window.disposeFirst();
  window.detail.view('UTC').termsContent(document.getElementById('details'));
 })()`);
 await evaluate('new Promise(r=>setTimeout(r,80))');
 assert.equal(await evaluate("document.getElementById('thermal-toll-extrinsic-record').textContent"),'Retry original policy change');
 await evaluate("document.getElementById('thermal-toll-extrinsic-record').click()");
 await evaluate('new Promise(r=>setTimeout(r,100))');

 const policyCalls=await evaluate("sent.filter(r=>r.path==='physical/power-trades/valuation-policy')");
 assert.equal(policyCalls.length,2);
 assert.equal(policyCalls[1].body.operationId,firstOpId);
 assert.equal(await evaluate("window.detail.unsaved()"),false);
 assert.equal(await evaluate('window.recordedCount'),1);
}));
