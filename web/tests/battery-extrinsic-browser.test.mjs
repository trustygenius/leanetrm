import test from 'node:test';
import assert from 'node:assert/strict';
import {browserAvailable,browserTestTimeout,withBrowserPage} from './browser-page.mjs';

const settings={skip:!browserAvailable,timeout:browserTestTimeout};
const page='<meta name="viewport" content="width=device-width,initial-scale=1"><link rel="stylesheet" href="/app.css"><main id="details"></main>';

const tradeUuid='44444444-2222-4333-8444-555555555555';
const bindingUuid='55555555-2222-4333-8444-555555555555';
const policyUuid='bbbbbbbb-cccc-4ddd-8eee-ffffffffffff';
const ctxUuid='dddddddd-eeee-4fff-8111-222222222222';

const sideGroups=[{
 instrumentId:bindingUuid,
 bindingId:bindingUuid,
 label:'Operating right',
 sides:[{
  slot:0,
  sideId:'66666666-2222-4333-8444-555555555555',
  label:'Power discharge',
  roleLabel:'Power output',
  directionLabel:'Long (+1)',
  overviewSections:[{label:'Pricing',values:[{label:'Curve',value:'Local power · all-in prices'}]}],
 }],
}];

const models=[
 {model:'battery_supplied_plan_v1',kind:'supplied_plan',dayCount:null,numericalPolicy:null},
 {model:'battery_1f_ou_lattice_dp_v1',kind:'extrinsic',dayCount:'act_365_fixed_instant_v1',numericalPolicy:'battery_1f_ou_lattice_dp_exact_v1'},
 {model:'battery_2f_lsmc_v1',kind:'extrinsic',dayCount:'act_365_fixed_instant_v1',numericalPolicy:'battery_2f_lsmc_antithetic_v1'},
 {model:'battery_rolling_intrinsic_spread_v1',kind:'extrinsic',dayCount:'act_365_fixed_instant_v1',numericalPolicy:'battery_rolling_intrinsic_spread_exact_v1'},
];

const readResponse={
 tradeId:tradeUuid,
 bindingId:bindingUuid,
 instrumentId:bindingUuid,
 revision:1,
 resourceKind:'battery',
 sideGroups,
 retainedSource:{snapshotId:'cut',contextId:ctxUuid,asOf:'2020-12-15T16:00:00Z',businessDate:'2020-12-15',knownAt:'2020-12-15T16:00:00Z'},
 context:{contextId:ctxUuid,effectiveOn:'2020-12-15',knownAt:'2020-12-15T16:00:00Z'},
 asOf:'2020-12-15T16:00:00Z',
 valuationPolicy:null,
 extrinsicValuation:null,
 extrinsicRefusal:null,
 extrinsicModels:models,
};

const facilitySummary={
 maxChargeMw:'10',
 maxDischargeMw:'10',
 minSocMwh:'0',
 maxSocMwh:'20',
 openingSocMwh:'10',
 openingThroughputMwh:'0',
 terminalMinSocMwh:'10',
 terminalMaxSocMwh:'10',
 chargeEfficiency:'0.95',
 dischargeEfficiency:'0.95',
 throughputPolicy:'grid_charge_plus_discharge',
 maximumThroughputMwh:'40',
 intervalMinutes:60,
 dischargeCurve:'local_power_all_in',
 chargeCurve:'local_power_all_in',
 variableCostPerMwh:'0.5',
};

const baseIntervals=[
 {start:'2021-01-10T00:00:00Z',end:'2021-01-10T01:00:00Z',operatingDate:'2021-01-10',hourBeginning:0,minute:0,availableFraction:'1',expectedChargeMw:'8.5',expectedDischargeMw:'0',expectedChargeMwh:'8.5',expectedDischargeMwh:'0',expectedOpeningSocMwh:'10',expectedClosingSocMwh:'18.08',expectedThroughputMwh:'8.5',expectedDegradationCost:'42.50',forwardDischargePrice:'22.50',forwardChargePrice:'22.50',dischargeVolatility:'0.65',chargeVolatility:'0.65',chargeDischargeCorrelation:'1'},
 {start:'2021-01-10T01:00:00Z',end:'2021-01-10T02:00:00Z',operatingDate:'2021-01-10',hourBeginning:1,minute:0,availableFraction:'1',expectedChargeMw:'0',expectedDischargeMw:'7.68',expectedChargeMwh:'0',expectedDischargeMwh:'7.68',expectedOpeningSocMwh:'18.08',expectedClosingSocMwh:'10',expectedThroughputMwh:'16.18',expectedDegradationCost:'38.40',forwardDischargePrice:'48.20',forwardChargePrice:'48.20',dischargeVolatility:'0.65',chargeVolatility:'0.65',chargeDischargeCorrelation:'1'},
];

const ouResponse={
 tradeId:tradeUuid,
 model:'battery_1f_ou_lattice_dp_v1',
 dayCount:'act_365_fixed_instant_v1',
 numericalPolicy:'battery_1f_ou_lattice_dp_exact_v1',
 measure:'battery_extrinsic_present_value',
 measureLabel:'Battery extrinsic PV',
 currency:'USD',
 dischargeUnit:'USD/MWh',
 chargeUnit:'USD/MWh',
 degradation:{mode:'linear_throughput_v1',costPerMwh:'5',basis:'grid_charge_plus_discharge',valuationMode:'deduct_from_pv'},
 facilitySummary,
 totalPresentValue:'612.40',
 totalPresentValueExact:'612.4',
 intrinsicPresentValue:'210.00',
 intrinsicPresentValueExact:'210',
 extrinsicValue:'402.40',
 extrinsicValueExact:'402.4',
 suppliedPlanPresentValue:'-100.00',
 suppliedPlanPresentValueExact:'-100',
 accessFeePresentValue:'-100.00',
 accessFeePresentValueExact:'-100',
 operatingPresentValue:'712.40',
 operatingPresentValueExact:'712.4',
 intrinsicOperatingPresentValue:'310.00',
 intrinsicOperatingPresentValueExact:'310',
 suppliedOperatingPresentValue:'0',
 suppliedOperatingPresentValueExact:'0',
 expectedDegradationCost:'80.90',
 expectedDegradationCostExact:'80.9',
 intrinsicDegradationCost:'40.00',
 intrinsicDegradationCostExact:'40',
 expectedTotalChargeMwh:'8.5',
 expectedTotalDischargeMwh:'7.68',
 expectedTotalThroughputMwh:'16.18',
 expectedFullCycleEquivalents:'0.404',
 expectedClosingSocMwh:'10',
 volatilitySources:[
  {role:'energy',curve:'local_power_all_in',sourceMode:'direct_curve_marks_v1',productCode:null,monthlyVolatilities:[{month:'2021-01',volatility:'0.65',sourceKind:'curve_term_structure_v1'}]},
 ],
 correlationSources:[],
 expectedIntervals:baseIntervals,
 spreadBasket:[],
 greeks:{
  priceBumpSize:'0.5',volatilityBumpSize:'0.01',dischargeUnit:'USD/MWh',chargeUnit:'USD/MWh',currency:'USD',
  curves:[{role:'energy',curve:'local_power_all_in',priceUnit:'USD/MWh',bumpSize:'0.5',delta:'-0.82',gamma:'4.10',upPnl:'0.10',downPnl:'0.92'}],
  parallelVegas:[{curve:'local_power_all_in',month:null,underlyingCode:null,bumpSize:'0.01',vega:'540.2',upPnl:'5.40',downPnl:'-5.40'}],
  monthlyVegas:[{curve:'local_power_all_in',month:'2021-01',underlyingCode:null,bumpSize:'0.01',vega:'540.2',upPnl:'5.40',downPnl:'-5.40'}],
  refusals:[],
 },
 work:{intervals:2,socLevels:11,throughputLevels:5,peakPhysicalStates:22,totalPhysicalStates:44,latticeEpochs:2,leadQuadratureNodes:64,maxMarketNodesPerEpoch:3,totalEvaluatedStates:1280,pathCount:0,basisOrder:0,spreadBasketLegs:0},
};

const rollingResponse={
 ...ouResponse,
 model:'battery_rolling_intrinsic_spread_v1',
 numericalPolicy:'battery_rolling_intrinsic_spread_exact_v1',
 totalPresentValue:'588.10',
 totalPresentValueExact:'588.1',
 extrinsicValue:'378.10',
 extrinsicValueExact:'378.1',
 spreadBasket:[{
  chargeIntervalIndex:0,chargeStart:'2021-01-10T00:00:00Z',
  dischargeIntervalIndex:1,dischargeStart:'2021-01-10T01:00:00Z',
  isReverseCycle:false,internalEnergyMwh:'8.08',gridChargeMwh:'8.5',gridDischargeMwh:'7.68',
  forwardDischargePrice:'48.20',forwardChargePrice:'22.50',effectiveStrike:'9.50',
  pairCorrelation:'0.92',yearsToExercise:'0.071',intrinsicUnitValue:'12.50',
  optionUnitValue:'18.40',extrinsicUnitValue:'5.90',extrinsicContribution:'47.67',
 }],
 work:{...ouResponse.work,latticeEpochs:0,leadQuadratureNodes:0,maxMarketNodesPerEpoch:0,totalEvaluatedStates:0,spreadBasketLegs:1},
};

const holding={
 instrumentType:'operating_right',
 tradeId:tradeUuid,
 bindingId:bindingUuid,
 tradeReference:'OP-BATT-1',
 instrumentReference:'BESS-10MW-20MWh',
 book:'Power Desk',
 revision:'1',
 executedAt:'2020-12-15T16:00:00Z',
 unavailableReason:null,
 booking:{},
};

test('battery extrinsic panel starts blank, renders facility ribbon, value waterfall, dual-track crosshair HUD, session model comparison, spread basket, Greeks and records policy',settings,()=>withBrowserPage(page,async evaluate=>{
 await evaluate(`(async()=>{
  const {readRetainedSideTrade}=await import('/retained-side-trade-view.js');
  const {attachReadReferences,readReferences}=await import('/read-references.js');
  const {setCurveNames}=await import('/market-view.js');
  setCurveNames([{code:'local_power_all_in',name:'Local power · all-in prices'}]);
  window.sent=[];window.recordedCount=0;window.extrinsicRefs=null;
  const retainedContext=attachReadReferences(
   {snapshotId:'cut',knowledgeMode:'retained',contextId:${JSON.stringify(ctxUuid)}},
   {[${JSON.stringify(ctxUuid)}]:'battery-proof-456'},
  );
  const view=await readRetainedSideTrade(async(path,body)=>{
   sent.push({path,body});
   if(path==='physical/power-trades/battery/extrinsic'){
    window.extrinsicRefs=readReferences(body);
    return body.model==='battery_rolling_intrinsic_spread_v1'?${JSON.stringify(rollingResponse)}:${JSON.stringify(ouResponse)};
   }
   if(path==='physical/power-trades/get')return ${JSON.stringify(readResponse)};
   if(path==='physical/power-trades/battery/valuation-policy')return {operationId:body.operationId,tradeId:body.tradeId,policyId:${JSON.stringify(policyUuid)},revision:1,model:body.model,changed:true};
   throw Error('Unexpected path: '+path);
  },retainedContext,${JSON.stringify(holding)},
  {working:{snapshotId:'cut',knowledgeMode:'current'},recorded:()=>{window.recordedCount++;}});
  view.view('UTC').termsContent(document.getElementById('details'));
 })()`);

 // 1. Zero silent default on initial mount.
 assert.equal(await evaluate("document.getElementById('battery-extrinsic-model').value"),'');
 assert.equal(await evaluate("document.getElementById('battery-extrinsic-evaluate').disabled"),true);
 assert.ok((await evaluate("document.getElementById('battery-extrinsic-panel').textContent")).includes('no stochastic policy recorded'));

 // 2. Evaluate 1F Arithmetic OU Lattice DP with explicit linear cycling degradation.
 await evaluate(`(()=>{
  const set=(id,val)=>{const c=document.getElementById(id);c.value=val;c.dispatchEvent(new Event('input',{bubbles:true}));c.dispatchEvent(new Event('change',{bubbles:true}));};
  set('battery-extrinsic-model','battery_1f_ou_lattice_dp_v1');
  set('battery-extrinsic-alpha','3.5');
  set('battery-extrinsic-soc-levels','11');
  set('battery-extrinsic-throughput-levels','5');
  set('battery-extrinsic-deg-mode','linear_throughput_v1');
  set('battery-extrinsic-deg-cost','5');
  set('battery-extrinsic-deg-basis','grid_charge_plus_discharge');
  set('battery-extrinsic-deg-valuation','deduct_from_pv');
  document.getElementById('battery-extrinsic-evaluate').click();
 })()`);
 await evaluate('new Promise(r=>setTimeout(r,150))');

 const evalCall=await evaluate("sent.find(r=>r.path==='physical/power-trades/battery/extrinsic')");
 assert.equal(evalCall.body.model,'battery_1f_ou_lattice_dp_v1');
 assert.equal(evalCall.body.parameters.degradation.mode,'linear_throughput_v1');
 assert.deepEqual(await evaluate('window.extrinsicRefs'),{[ctxUuid]:'battery-proof-456'});

 // Verify facility spec ribbon, strictly 3-segment additive value waterfall + wear footnote, dual-track SVG, and click/keyboard-pin HUD.
 assert.equal(await evaluate("document.querySelectorAll('.extrinsic-spec-chip').length>=6"),true);
 assert.equal(await evaluate("document.querySelectorAll('.extrinsic-waterfall-seg').length"),3);
 const wearNote=await evaluate("document.querySelector('.extrinsic-waterfall-footnote')?.textContent||''");
 assert.ok(wearNote.includes('80.90 USD'),`Expected cycling wear footnote: ${wearNote}`);
 assert.equal(await evaluate("!!document.querySelector('.battery-dispatch-svg .battery-chart-charge-bar')"),true);
 assert.equal(await evaluate("!!document.querySelector('.battery-dispatch-svg .battery-chart-discharge-bar')"),true);

 // Keyboard-pin the first interval hit rect via focus + Enter to inspect HUD.
 await evaluate(`(()=>{
  const hit=document.querySelectorAll('.battery-dispatch-svg .extrinsic-crosshair-hit')[0];
  hit.focus();
  hit.dispatchEvent(new KeyboardEvent('keydown',{key:'Enter',bubbles:true}));
 })()`);
 const hudText=await evaluate("document.querySelector('.battery-dispatch-chart .extrinsic-hud').textContent");
 assert.ok(hudText.includes('Pinned'),`Expected pinned HUD badge: ${hudText}`);
 assert.ok(hudText.includes('8.5 MW'),`Expected exact charge MW in HUD: ${hudText}`);
 assert.ok(hudText.includes('10 → 18.08 MWh'),`Expected exact SoC transition in HUD: ${hudText}`);

 // 3. Evaluate Rolling Intrinsic + Spread Basket and verify Session Model Comparison board!
 await evaluate(`(()=>{
  const set=(id,val)=>{const c=document.getElementById(id);c.value=val;c.dispatchEvent(new Event('input',{bubbles:true}));c.dispatchEvent(new Event('change',{bubbles:true}));};
  set('battery-extrinsic-model','battery_rolling_intrinsic_spread_v1');
  set('battery-extrinsic-spread-model','bachelier_normal_v1');
  set('battery-extrinsic-decay','0.08');
  set('battery-extrinsic-pairing','intraday_greedy_envelope_v1');
  document.getElementById('battery-extrinsic-evaluate').click();
 })()`);
 await evaluate('new Promise(r=>setTimeout(r,150))');

 assert.equal(await evaluate("document.querySelectorAll('.extrinsic-compare-card').length"),2);
 const rollingPanelText=await evaluate("document.getElementById('battery-extrinsic-panel').innerText");
 assert.ok(rollingPanelText.includes('Spread option replicating basket'));
 assert.ok(rollingPanelText.includes('588.10 USD'));
 assert.ok(!rollingPanelText.includes('battery_rolling_intrinsic_spread_v1'),'raw wire model code must stay inside collapsed Audit');
 assert.ok(!rollingPanelText.includes(tradeUuid),'raw UUID must stay inside collapsed Audit');

 // Click Inspect on the first comparison card to reload 1F OU view instantly!
 await evaluate("document.querySelectorAll('.extrinsic-compare-card .extrinsic-compare-load')[0].click()");
 assert.ok((await evaluate("document.querySelector('.storage-extrinsic-banner').textContent")).includes('1-Factor arithmetic OU lattice DP'));
 assert.ok((await evaluate("document.querySelector('.extrinsic-waterfall-total').textContent")).includes('612.40 USD'));

 // Check horizontal containment.
 const overflow=await evaluate("(()=>{const d=document.getElementById('details'),p=document.getElementById('battery-extrinsic-panel');return {hostW:d.clientWidth,panelW:p.getBoundingClientRect().width,panelScrollW:p.scrollWidth};})()");
 assert.ok(overflow.panelW<=overflow.hostW+2,`panelW ${overflow.panelW} > hostW ${overflow.hostW}`);
 assert.ok(overflow.panelScrollW<=overflow.hostW+2,`panelScrollW ${overflow.panelScrollW} > hostW ${overflow.hostW}`);

 // 4. Record valuation policy.
 await evaluate(`(()=>{
  const r=document.getElementById('battery-extrinsic-reason');
  r.value='Adopt Rolling Intrinsic + Spread Basket with cycling wear';
  r.dispatchEvent(new Event('input',{bubbles:true}));
  document.getElementById('battery-extrinsic-record').click();
 })()`);
 await evaluate('new Promise(r=>setTimeout(r,100))');
 assert.equal(await evaluate('window.recordedCount'),1);
}));

test('battery policy retry preserves operationId, timezone refreshes live, and Operating Facilities mounts battery extrinsic panel',settings,()=>withBrowserPage(page,async evaluate=>{
 const activeRead={
  ...readResponse,
  valuationPolicy:{policyId:policyUuid,revision:1,model:'battery_1f_ou_lattice_dp_v1',parameters:{meanReversionRate:'3.5',socLevels:11,throughputLevels:5,degradation:{mode:'linear_throughput_v1',costPerMwh:'5',basis:'grid_charge_plus_discharge',valuationMode:'deduct_from_pv'}},reason:'Desk BESS policy rev 1',effectiveAt:'2020-12-15T15:00:00Z',publicationOrder:1},
  extrinsicValuation:ouResponse,
 };
 await evaluate(`(async()=>{
  const {readRetainedSideTrade}=await import('/retained-side-trade-view.js');
  const {refreshUserTimes}=await import('/user-time-display.js');
  window.refreshUserTimes=refreshUserTimes;
  window.sent=[];window.recordedCount=0;window.attempt=0;
  window.detail=await readRetainedSideTrade(async(path,body)=>{
   sent.push({path,body});
   if(path==='physical/power-trades/get')return ${JSON.stringify(activeRead)};
   if(path==='physical/power-trades/battery/valuation-policy/history'){
    return {tradeId:${JSON.stringify(tradeUuid)},instrumentId:${JSON.stringify(bindingUuid)},revisions:[{policyId:${JSON.stringify(policyUuid)},revision:1,model:'battery_1f_ou_lattice_dp_v1',parameters:{meanReversionRate:'3.5',socLevels:11,throughputLevels:5,degradation:{mode:'none_v1'}},reason:'Desk BESS policy rev 1',effectiveAt:'2020-12-15T15:00:00Z',publicationOrder:1}],hasMore:false};
   }
   if(path==='physical/power-trades/battery/valuation-policy'){
    window.attempt++;
    if(window.attempt===1){const err=Error('Outcome unknown');err.code='battery_outcome_unknown';throw err;}
    return {operationId:body.operationId,tradeId:body.tradeId,policyId:${JSON.stringify(policyUuid)},revision:2,model:body.model,changed:true};
   }
   throw Error('Unexpected path: '+path);
  },{snapshotId:'cut',knowledgeMode:'retained',contextId:${JSON.stringify(ctxUuid)}},${JSON.stringify(holding)},
  {working:{snapshotId:'cut',knowledgeMode:'current'},recorded:()=>{window.recordedCount++;}});
  window.disposeFirst=window.detail.view('UTC').termsContent(document.getElementById('details'));
 })()`);
 await evaluate('new Promise(r=>setTimeout(r,120))');

 const histUtc=await evaluate("document.querySelector('#battery-extrinsic-history').textContent");
 assert.ok(histUtc.includes('3:00 PM UTC'),`Expected UTC history instant: ${histUtc}`);
 await evaluate("window.refreshUserTimes(document,'America/New_York')");
 await evaluate('new Promise(r=>setTimeout(r,100))');
 const histNy=await evaluate("document.querySelector('#battery-extrinsic-history').textContent");
 assert.ok(histNy.includes('10:00 AM EST'),`Expected EST history instant after refreshUserTimes: ${histNy}`);

 // Trigger uncertain outcome -> remount -> verify same operationId reused!
 await evaluate(`(()=>{
  const r=document.getElementById('battery-extrinsic-reason');
  r.value='Update alpha to 4.0';
  r.dispatchEvent(new Event('input',{bubbles:true}));
  document.getElementById('battery-extrinsic-record').click();
 })()`);
 await evaluate('new Promise(r=>setTimeout(r,100))');
 assert.equal(await evaluate("window.detail.unsaved()"),true);
 const firstOp=await evaluate("sent.filter(r=>r.path==='physical/power-trades/battery/valuation-policy')[0].body.operationId");
 await evaluate("(()=>{window.disposeFirst();window.detail.view('UTC').termsContent(document.getElementById('details'));})()");
 await evaluate('new Promise(r=>setTimeout(r,80))');
 assert.equal(await evaluate("document.getElementById('battery-extrinsic-record').textContent"),'Retry original policy change');
 await evaluate("document.getElementById('battery-extrinsic-record').click()");
 await evaluate('new Promise(r=>setTimeout(r,100))');
 const calls=await evaluate("sent.filter(r=>r.path==='physical/power-trades/battery/valuation-policy')");
 assert.equal(calls.length,2);
 assert.equal(calls[1].body.operationId,firstOp);
 assert.equal(await evaluate("window.detail.unsaved()"),false);
 assert.equal(await evaluate('window.recordedCount'),1);
}));

test('Operating Facilities mounts prefixed battery extrinsic panel, disables switching on unconfirmed policy save, and Gas Storage renders waterfall, crosshair HUD without legacy hover rects',settings,()=>withBrowserPage(page,async evaluate=>{
 // 1. Verify Operating Facilities saved-trade inspector mounts prefixed battery extrinsic panel, disables switching on unconfirmed command, and cleans up on reset.
 await evaluate(`(async()=>{
  const {setupStructuredPowerTrades}=await import('/structured-power-trades-view.js');
  const host=document.getElementById('details');
  let last=Promise.resolve();
  const widget=setupStructuredPowerTrades(host,{
   zone:()=>'UTC',
   api:async(path,body)=>{
    if(path==='physical/power-trades/catalog')return {snapshotId:'s',contextId:${JSON.stringify(ctxUuid)},books:[{id:'b',name:'Power Desk'}],legalEntities:[{id:'e',revision:1,name:'Entity'}],counterparties:[{id:'p',revision:1,name:'Party'}],convention:'supplied_operating_right_trade_v1',canBook:true};
    if(path==='physical/power-trades/directory')return {trades:[{tradeId:${JSON.stringify(tradeUuid)},tradeReference:'OP-BATT-1',facilityName:'Synthetic BESS',resourceKind:'battery',revision:1,book:'Power Desk',facilityVersion:1,effectiveAt:'2020-12-15T16:00:00Z'}],total:1,nextOffset:null};
    if(path==='physical/power-trades/get')return {
     tradeId:${JSON.stringify(tradeUuid)},revision:1,instrumentId:${JSON.stringify(bindingUuid)},bindingId:${JSON.stringify(bindingUuid)},
     bookId:'b',facilityId:'f',facilityVersion:1,effectiveAt:'2020-12-15T16:00:00Z',
     tradeReference:'OP-BATT-1',resourceKind:'battery',facilityCode:'test_facility_a',facilityName:'Synthetic BESS',book:'Power Desk',
     terms:{},sides:[{slot:0,name:'power_discharge',coefficient:'1',scheduleId:'sched'}],
     sideGroups:${JSON.stringify(sideGroups)},
     valuationPolicy:null,extrinsicValuation:${JSON.stringify(ouResponse)},extrinsicRefusal:null,extrinsicModels:${JSON.stringify(models)},
    };
    if(path==='physical/power-trades/battery/valuation-policy'){
     const err=Error('Outcome unknown');err.code='battery_outcome_unknown';throw err;
    }
    throw Error('Unexpected path: '+path);
   },
   act:work=>last=(async()=>{await work();})(),
   busy:()=>false,
   source:()=>({snapshotId:'s',contextKey:'working'}),
   extrinsicContext:()=>({readContext:{snapshotId:'s',convention:'trading_workspace_v1',knowledgeMode:'current'},workingContext:{snapshotId:'s',convention:'trading_workspace_v1',knowledgeMode:'current'}}),
   identity:()=>'trader',
   plan:()=>({}),
   changed:()=>{},
  });
  await widget.load();
  const selByLabel=title=>[...host.querySelectorAll('label')].find(l=>l.firstChild.textContent===title).querySelector('select');
  const filterSel=selByLabel('Saved operating trade book');
  filterSel.value='b';
  filterSel.dispatchEvent(new Event('change',{bubbles:true}));
  await last;
  const directory=host.querySelector('.operating-trade-directory');
  let row;
  for(let i=0;i<100&&!(row=directory.querySelector('.tabulator-row[data-row-key="${tradeUuid}"]'));i++)await new Promise(r=>setTimeout(r,20));
  if(!row)throw Error('The booked battery was not listed.');
  window.opFacRowLabel=row.textContent;
  row.click();await new Promise(r=>setTimeout(r,0));await last;
  window.opFacHasPrefixedPanel=!!host.querySelector('#opfac-battery-extrinsic-panel');
  window.opFacHasBarePanel=!!host.querySelector('#battery-extrinsic-panel');
  window.opFacHasWaterfall=!!host.querySelector('#opfac-battery-extrinsic-panel .extrinsic-waterfall');
  window.opFacHasRecordBtn=!!host.querySelector('#opfac-battery-extrinsic-record');
  // Trigger an unconfirmed policy save so Operating Facilities disables trade/book switching while pending.
  const set=(id,val)=>{const c=document.getElementById(id);c.value=val;c.dispatchEvent(new Event('input',{bubbles:true}));c.dispatchEvent(new Event('change',{bubbles:true}));};
  set('opfac-battery-extrinsic-model','battery_1f_ou_lattice_dp_v1');
  set('opfac-battery-extrinsic-alpha','3.5');
  set('opfac-battery-extrinsic-soc-levels','11');
  set('opfac-battery-extrinsic-throughput-levels','5');
  set('opfac-battery-extrinsic-deg-mode','none_v1');
  set('opfac-battery-extrinsic-reason','Test pending lock');
  document.getElementById('opfac-battery-extrinsic-record').click();
  await new Promise(r=>setTimeout(r,100));
  window.opFacPending=widget.unconfirmed();
  window.opFacTradeDisabled=directory.inert;
  window.opFacFilterDisabled=filterSel.disabled;
  widget.reset();
  window.opFacCleared=!host.querySelector('#opfac-battery-extrinsic-panel');
 })()`);
 assert.ok((await evaluate('window.opFacRowLabel')).includes('Battery storage'));
 assert.equal(await evaluate('window.opFacHasPrefixedPanel'),true);
 assert.equal(await evaluate('window.opFacHasBarePanel'),false);
 assert.equal(await evaluate('window.opFacHasWaterfall'),true);
 assert.equal(await evaluate('window.opFacHasRecordBtn'),true);
 assert.equal(await evaluate('window.opFacPending'),true);
 assert.equal(await evaluate('window.opFacTradeDisabled'),true);
 assert.equal(await evaluate('window.opFacFilterDisabled'),true);
 assert.equal(await evaluate('window.opFacCleared'),true);

 // 2. Verify Gas Storage extrinsic panel renders waterfall, spec ribbon, click-to-pin HUD without legacy transparent hover rects, and session comparison board.
 await evaluate(`(async()=>{
  const {mountGasStorageExtrinsic}=await import('/gas-storage-extrinsic.js');
  const host=document.getElementById('details');
  host.replaceChildren();
  const storageView={
   tradeId:${JSON.stringify(tradeUuid)},model:'gas_storage_1f_trinomial_dp_v1',dayCount:'actual_365_fixed_v1',
   numericalPolicy:'gas_storage_1f_trinomial_dp_exact_v1',measure:'gas_storage_extrinsic_present_value',
   measureLabel:'Gas storage extrinsic PV',currency:'USD',unit:'MMBtu',
   totalPresentValue:'18500.00',totalPresentValueExact:'18500',intrinsicPresentValue:'12000.00',intrinsicPresentValueExact:'12000',
   extrinsicValue:'6500.00',extrinsicValueExact:'6500',capacityChargePresentValue:'-2500.00',
   operatingPresentValue:'21000.00',intrinsicOperatingPresentValue:'14500.00',
   volatilitySources:[],csoBasket:[],greeks:null,
   expectedDays:[
    {gasDay:'2021-01-01',opening:'10000',closing:'14000',injection:'4000',withdrawal:'0',forwardInjectionPrice:'2.80',forwardWithdrawalPrice:'2.80',injectionVolatility:'0.45',withdrawalVolatility:'0.45'},
    {gasDay:'2021-01-02',opening:'14000',closing:'9000',injection:'0',withdrawal:'5000',forwardInjectionPrice:'3.60',forwardWithdrawalPrice:'3.60',injectionVolatility:'0.45',withdrawalVolatility:'0.45'},
   ],
   work:{gasDays:2,inventoryLevels:9,priceSteps:2,maximumPriceNodes:5,decisionStates:18,paths:0,csoPairsEvaluated:0,csoPairsAllocated:0},
  };
  mountGasStorageExtrinsic(host,{
   api:async()=>({tradeId:${JSON.stringify(tradeUuid)},instrumentId:${JSON.stringify(bindingUuid)},revisions:[],hasMore:false}),
   readContext:{snapshotId:'s',knowledgeMode:'current'},
   workingContext:null,
   tradeId:${JSON.stringify(tradeUuid)},
   unit:'MMBtu',currency:'USD',zone:'UTC',
   drawing:{minimum:'0',maximum:'50000',edges:['25000'],unit:'MMBtu',per:'day'},
   bands:[],planPath:null,
   days:[{gas_day:'2021-01-01'},{gas_day:'2021-01-02'}],
   activePolicy:null,
   activeValuation:storageView,
   activeRefusal:null,
   models:[],
   onRecorded:()=>{},
  });
  host.querySelector('.storage-day-inspection summary').click();
  host.querySelectorAll('.storage-extrinsic-chart .extrinsic-crosshair-hit')[0]?.dispatchEvent(new MouseEvent('click',{bubbles:true}));
 })()`);
 assert.equal(await evaluate("!!document.querySelector('#storage-extrinsic-panel .extrinsic-waterfall')"),true);
 assert.equal(await evaluate("!!document.querySelector('#storage-extrinsic-panel .extrinsic-compare-board')"),true);
 assert.equal(await evaluate(`document.querySelectorAll('#storage-extrinsic-panel svg rect[fill="transparent"]:not(.extrinsic-crosshair-hit)').length`),0);
 const gasHud=await evaluate("document.querySelector('#storage-extrinsic-panel .extrinsic-hud').textContent");
 assert.ok(gasHud.includes('Pinned')&&gasHud.includes('2021-01-01')&&gasHud.includes('4000 MMBtu'),`Unexpected gas HUD: ${gasHud}`);
}));
