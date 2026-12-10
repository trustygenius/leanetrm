import test from 'node:test';
import assert from 'node:assert/strict';
import {browserAvailable,browserTestTimeout,withBrowserPage} from './browser-page.mjs';

const settings={skip:!browserAvailable,timeout:browserTestTimeout};
const page='<meta name="viewport" content="width=device-width,initial-scale=1"><link rel="stylesheet" href="/app.css"><main id="details"></main>';

const tradeUuid='11111111-2222-4333-8444-555555555555';
const policyUuid='aaaaaaaa-bbbb-4ccc-8ddd-eeeeeeeeeeee';

const readResponse={
 position:{tradeId:tradeUuid,bindingId:'binding-ext',instrumentType:'gas_storage',measureLabel:'Storage plan PV',unavailableReason:null},
 terms:{unit:'MMBtu',currency:'USD',commodity:'Natural gas',injection_curve_code:'local_gas',withdrawal_curve_code:'local_gas',minimum_inventory:'0',maximum_inventory:'100000',
  injection_fuel:'0.01',withdrawal_fuel:'0',ratchet_basis:'gas_day_opening_inventory_band_v1',flow_policy:'single_direction_per_gas_day_v1',fuel_basis:'in_kind_fuel_at_storage_point_v1',
  opening_inventory:'29000',terminal_minimum:'0',terminal_maximum:'100000',injection_charge:'0.02',withdrawal_charge:'0.03',monthly_capacity_charge:'0.005',
  term_from:'2041-01-01',term_to:'2041-03-01',clock_code:'UTC',day_start_minute:0,payment_rule:{days:20}},
 ratchets:[{lower:'0',upper:'100000',maximum_daily_injection:'2000',maximum_daily_withdrawal:'2000'}],
 days:[{gas_day:'2041-01-01'},{gas_day:'2041-02-01'}],
 plan:null,path:null,planRefusal:null,
 planSearches:['gas_storage_inventory_range_search_v2'],
 valuationPolicy:null,
 extrinsicValuation:null,
 extrinsicRefusal:null,
 extrinsicModels:[
  {model:'gas_storage_plan_v1',kind:'plan',dayCount:null,numericalPolicy:null},
  {model:'gas_storage_1f_trinomial_dp_v1',kind:'extrinsic',dayCount:'act_365_fixed_instant_v1',numericalPolicy:'gas_storage_1f_trinomial_dp_exact_v1'},
  {model:'gas_storage_2f_lsmc_v1',kind:'extrinsic',dayCount:'act_365_fixed_instant_v1',numericalPolicy:'gas_storage_2f_lsmc_antithetic_v1'},
  {model:'gas_storage_rolling_intrinsic_cso_v1',kind:'extrinsic',dayCount:'act_365_fixed_instant_v1',numericalPolicy:'gas_storage_cso_lattice_decimal_v1'},
 ],
};

const extrinsicResponse={
 tradeId:tradeUuid,
 model:'gas_storage_rolling_intrinsic_cso_v1',
 dayCount:'act_365_fixed_instant_v1',
 numericalPolicy:'gas_storage_cso_lattice_decimal_v1',
 measure:'gas_storage_extrinsic_present_value',
 measureLabel:'Storage extrinsic PV',
 currency:'USD',
 unit:'MMBtu',
 totalPresentValue:'18500.25',
 totalPresentValueExact:'18500.25',
 intrinsicPresentValue:'11200.00',
 intrinsicPresentValueExact:'11200',
 extrinsicValue:'7300.25',
 extrinsicValueExact:'7300.25',
 capacityChargePresentValue:'1000.00',
 operatingPresentValue:'19500.25',
 intrinsicOperatingPresentValue:'12200.00',
 volatilitySources:[{
  curve:'local_gas',
  sourceMode:'direct_curve_marks_v1',
  productCode:null,
  monthlyVolatilities:[
   {month:'2041-01',volatility:'0.45',sourceKind:'curve_term_structure_v1'},
   {month:'2041-02',volatility:'0.4',sourceKind:'curve_term_structure_v1'},
  ],
 }],
 expectedDays:[
  {gasDay:'2041-01-01',opening:'29000',closing:'30980',injection:'2000',withdrawal:'0',forwardInjectionPrice:'3.2',forwardWithdrawalPrice:'3.2',injectionVolatility:'0.45',withdrawalVolatility:'0.45'},
  {gasDay:'2041-02-01',opening:'30980',closing:'28980',injection:'0',withdrawal:'2000',forwardInjectionPrice:'3.6',forwardWithdrawalPrice:'3.6',injectionVolatility:'0.4',withdrawalVolatility:'0.4'},
 ],
 csoBasket:[{
  injectionMonth:'2041-01',withdrawalMonth:'2041-02',allocatedQuantity:'20000',injectionForward:'3.2',withdrawalForward:'3.6',
  injectionVolatility:'0.45',withdrawalVolatility:'0.4',correlation:'0.72',yearsToExpiry:'0.25',optionUnitValue:'0.765',
  intrinsicUnitValue:'0.4',timeUnitValue:'0.365',extrinsicContribution:'7300.25',
 }],
 greeks:{
  priceBumpSize:'0.01',volatilityBumpSize:'0.01',priceUnit:'USD/MMBtu',currency:'USD',
  curves:[{curve:'local_gas',bumpSize:'0.01',delta:'1250.5',gamma:'42.1',upPnl:'12.51',downPnl:'-12.50'}],
  parallelVegas:[{curve:'local_gas',month:null,underlyingCode:null,bumpSize:'0.01',vega:'910.4',upPnl:'9.11',downPnl:'-9.10'}],
  monthlyVegas:[
   {curve:'local_gas',month:'2041-01',underlyingCode:null,bumpSize:'0.01',vega:'480.2',upPnl:'4.80',downPnl:'-4.80'},
   {curve:'local_gas',month:'2041-02',underlyingCode:null,bumpSize:'0.01',vega:'430.2',upPnl:'4.30',downPnl:'-4.30'},
  ],
  refusals:[{target:'local_gas',kind:'monthly_vega',code:'vol_shock_negative',message:'Downward volatility shock reached zero.'}],
 },
 work:{gasDays:2,inventoryLevels:50,priceSteps:0,maximumPriceNodes:0,decisionStates:0,paths:0,csoPairsEvaluated:1,csoPairsAllocated:1},
};

test('extrinsic storage panel starts with no silent default, renders real work counters, verbatim audit UUIDs, Greek refusals, and records policy',settings,()=>withBrowserPage(page,async evaluate=>{
 await evaluate(`(async()=>{
  const {readGasStorageView}=await import('/gas-storage-view.js');
  const {setCurveNames}=await import('/market-view.js');
  setCurveNames([{code:'local_gas',name:'Local Gas Hub'}]);
  window.sent=[];window.recordedCount=0;
  const view=await readGasStorageView(async(path,body)=>{
   sent.push({path,body});
   if(path==='gas-storage/get')return ${JSON.stringify(readResponse)};
   if(path==='gas-storage/extrinsic')return ${JSON.stringify(extrinsicResponse)};
   if(path==='gas-storage/valuation-policy')return {operationId:body.operationId,tradeId:body.tradeId,policyId:${JSON.stringify(policyUuid)},revision:1,model:body.model,changed:true};
   throw Error('Unexpected path: '+path);
  },{snapshotId:'cut'},{instrumentType:'gas_storage',tradeId:${JSON.stringify(tradeUuid)},bindingId:'binding-ext',tradeReference:'STOR-10',instrumentReference:'INST-10',book:'Gas Desk',revision:'1',executedAt:'2040-11-01T00:00:00Z',booking:{}},
  {working:{snapshotId:'cut'},recorded:()=>{window.recordedCount++;}});
  view.view('UTC').termsContent(document.getElementById('details'));
 })()`);

 // Zero silent default on initial mount and plain no-default phrasing.
 assert.equal(await evaluate("document.getElementById('storage-extrinsic-model').value"),'');
 assert.equal(await evaluate("document.getElementById('storage-extrinsic-evaluate').disabled"),true);
 const initText=await evaluate("document.getElementById('storage-extrinsic-panel').textContent");
 assert.ok(initText.includes('no stochastic policy recorded'));
 assert.ok(!initText.includes('default until'));

 // Select Rolling Intrinsic + CSO and evaluate with explicit parameters.
 await evaluate(`(()=>{
  const set=(id,val)=>{const c=document.getElementById(id);c.value=val;c.dispatchEvent(new Event('input',{bubbles:true}));c.dispatchEvent(new Event('change',{bubbles:true}));};
  set('storage-extrinsic-model','gas_storage_rolling_intrinsic_cso_v1');
  set('storage-extrinsic-step','495');
  set('storage-extrinsic-spread','kirk_lognormal_v1');
  set('storage-extrinsic-corr-policy','exponential_decay_v1');
  set('storage-extrinsic-decay','1.5');
  set('storage-extrinsic-basket','monthly_greedy_capacity_v1');
  document.getElementById('storage-extrinsic-evaluate').click();
 })()`);
 await evaluate('new Promise(r=>setTimeout(r,150))');

 const evalCall=await evaluate("sent.find(r=>r.path==='gas-storage/extrinsic')");
 assert.equal(evalCall.body.model,'gas_storage_rolling_intrinsic_cso_v1');
 assert.equal(evalCall.body.includeGreeks,true);
 assert.equal(evalCall.body.parameters.inventoryStep,'495');

 const text=await evaluate("document.getElementById('storage-extrinsic-panel').textContent");
 assert.ok(text.includes('18500.25 USD'));
 assert.ok(text.includes('7300.25 USD'));
 assert.ok(text.includes('Local Gas Hub'));
 assert.ok(!text.includes('undefined'),`Unexpected undefined in panel text: ${text}`);
 assert.ok(text.includes('Calendar spread option replicating basket'));
 assert.ok(text.includes('Price sensitivities and monthly vega ladder'));
 assert.ok(text.includes('Some sensitivity bumps were refused by the market boundary'));
 assert.ok(text.includes('Downward volatility shock reached zero.'));

 const auditText=await evaluate("document.querySelector('.storage-extrinsic-audit').textContent");
 assert.ok(auditText.includes('2 days · 50 inventory levels · 1/1 CSO pairs allocated'),`Unexpected solver work: ${auditText}`);
 assert.ok(auditText.includes('Actual/365 Fixed (exact instants)'));
 assert.ok(auditText.includes('Exact calendar spread option basket'));
 // Raw UUID must stay verbatim inside Audit & technical details (never replaced with 'internal record').
 assert.ok(auditText.includes(tradeUuid),`Expected verbatim trade UUID in audit details: ${auditText}`);

 // Record valuation policy with explicit reason.
 await evaluate(`(()=>{
  const r=document.getElementById('storage-extrinsic-reason');
  r.value='Adopt CSO model for Q1 storage valuation';
  r.dispatchEvent(new Event('input',{bubbles:true}));
  document.getElementById('storage-extrinsic-record').click();
 })()`);
 await evaluate('new Promise(r=>setTimeout(r,100))');

 const recCall=await evaluate("sent.find(r=>r.path==='gas-storage/valuation-policy')");
 assert.equal(recCall.body.model,'gas_storage_rolling_intrinsic_cso_v1');
 assert.equal(recCall.body.expectedRevision,0);
 assert.equal(recCall.body.reason,'Adopt CSO model for Q1 storage valuation');
 assert.equal(await evaluate('window.recordedCount'),1);
}));

test('unconfirmed extrinsic policy command survives panel remount and history supports Load more and live timezone refresh',settings,()=>withBrowserPage(page,async evaluate=>{
 const activeRead={
  ...readResponse,
  valuationPolicy:{policyId:policyUuid,revision:2,model:'gas_storage_1f_trinomial_dp_v1',parameters:{inventoryStep:'495',meanReversionRate:'1.5'},reason:'Desk model rev 2',effectiveAt:'2040-12-01T15:00:00Z',publicationOrder:2},
  extrinsicValuation:{...extrinsicResponse,model:'gas_storage_1f_trinomial_dp_v1',numericalPolicy:'gas_storage_1f_trinomial_dp_exact_v1',csoBasket:[],work:{gasDays:2,inventoryLevels:50,priceSteps:10,maximumPriceNodes:19,decisionStates:450,paths:0,csoPairsEvaluated:0,csoPairsAllocated:0}},
 };
 await evaluate(`(async()=>{
  const {readGasStorageView}=await import('/gas-storage-view.js');
  const {refreshUserTimes}=await import('/user-time-display.js');
  window.refreshUserTimes=refreshUserTimes;
  window.sent=[];window.recordedCount=0;window.policyAttempt=0;
  window.detail=await readGasStorageView(async(path,body)=>{
   sent.push({path,body});
   if(path==='gas-storage/get')return ${JSON.stringify(activeRead)};
   if(path==='gas-storage/valuation-policy/history'){
    if(body.offset===0)return {tradeId:${JSON.stringify(tradeUuid)},instrumentId:'i1',revisions:[{policyId:${JSON.stringify(policyUuid)},revision:2,model:'gas_storage_1f_trinomial_dp_v1',parameters:{inventoryStep:'495',meanReversionRate:'1.5'},reason:'Desk model rev 2',effectiveAt:'2040-12-01T15:00:00Z',publicationOrder:2}],hasMore:true};
    return {tradeId:${JSON.stringify(tradeUuid)},instrumentId:'i1',revisions:[{policyId:'99999999-bbbb-4ccc-8ddd-eeeeeeeeeeee',revision:1,model:'gas_storage_plan_v1',parameters:null,reason:'Initial rev 1',effectiveAt:'2040-11-15T10:00:00Z',publicationOrder:1}],hasMore:false};
   }
   if(path==='gas-storage/valuation-policy'){
    window.policyAttempt++;
    if(window.policyAttempt===1){const err=Error('Outcome unknown');err.code='gas_storage_outcome_unknown';throw err;}
    return {operationId:body.operationId,tradeId:body.tradeId,policyId:${JSON.stringify(policyUuid)},revision:3,model:body.model,changed:true};
   }
   throw Error('Unexpected path: '+path);
  },{snapshotId:'cut'},{instrumentType:'gas_storage',tradeId:${JSON.stringify(tradeUuid)},bindingId:'binding-ext',tradeReference:'STOR-10',instrumentReference:'INST-10',book:'Gas Desk',revision:'1',executedAt:'2040-11-01T00:00:00Z',booking:{}},
  {working:{snapshotId:'cut'},recorded:()=>{window.recordedCount++;}});
  window.disposeFirst=window.detail.view('UTC').termsContent(document.getElementById('details'));
 })()`);
 await evaluate('new Promise(r=>setTimeout(r,120))');

 // Active policy ID appears verbatim in Audit & technical details.
 const auditText=await evaluate("document.querySelector('.storage-extrinsic-audit').textContent");
 assert.ok(auditText.includes(policyUuid),`Expected verbatim policy UUID: ${auditText}`);

 // Pagination: click Load more revisions to fetch page 2.
 assert.equal(await evaluate("!!document.getElementById('storage-extrinsic-history-more')"),true);
 await evaluate("document.getElementById('storage-extrinsic-history-more').click()");
 await evaluate('new Promise(r=>setTimeout(r,120))');
 assert.equal(await evaluate("!!document.getElementById('storage-extrinsic-history-more')"),false);
 const histTextUtc=await evaluate("document.querySelector('.storage-extrinsic-history').textContent");
 assert.ok(histTextUtc.includes('Desk model rev 2'));
 assert.ok(histTextUtc.includes('Initial rev 1'));
 assert.ok(histTextUtc.includes('3:00 PM UTC'),`Expected UTC time in history: ${histTextUtc}`);

 // Live display-timezone refresh updates policy history timestamps without remounting.
 await evaluate("window.refreshUserTimes(document,'America/New_York')");
 await evaluate('new Promise(r=>setTimeout(r,80))');
 const histTextNy=await evaluate("document.querySelector('.storage-extrinsic-history').textContent");
 assert.ok(histTextNy.includes('10:00 AM EST')&&histTextNy.includes('5:00 AM EST'),`Expected America/New_York time after refreshUserTimes: ${histTextNy}`);

 // Submit a policy change that fails with gas_storage_outcome_unknown (uncertain outcome).
 await evaluate(`(()=>{
  const r=document.getElementById('storage-extrinsic-reason');
  r.value='Update alpha to 2.2';
  r.dispatchEvent(new Event('input',{bubbles:true}));
  const a=document.getElementById('storage-extrinsic-alpha');
  a.value='2.2';
  a.dispatchEvent(new Event('input',{bubbles:true}));
  document.getElementById('storage-extrinsic-record').click();
 })()`);
 await evaluate('new Promise(r=>setTimeout(r,100))');

 assert.equal(await evaluate("window.detail.updatesBlocked()"),true);
 assert.equal(await evaluate("window.detail.unsaved()"),true);
 const firstOpId=await evaluate("sent.filter(r=>r.path==='gas-storage/valuation-policy')[0].body.operationId");

 // Simulate tab switch / remount via dispose + view().termsContent().
 await evaluate(`(()=>{
  window.disposeFirst();
  window.disposeSecond=window.detail.view('America/New_York').termsContent(document.getElementById('details'));
 })()`);
 await evaluate('new Promise(r=>setTimeout(r,100))');

 // Pending command must survive remount: inputs locked, Retry label shown, unsaved still true.
 assert.equal(await evaluate("window.detail.unsaved()"),true);
 assert.equal(await evaluate("document.getElementById('storage-extrinsic-record').textContent"),'Retry original policy change');
 assert.equal(await evaluate("document.getElementById('storage-extrinsic-model').disabled"),true);
 assert.equal(await evaluate("document.getElementById('storage-extrinsic-alpha').value"),'2.2');

 // Retry must reuse exact original operationId and confirm cleanly.
 await evaluate("document.getElementById('storage-extrinsic-record').click()");
 await evaluate('new Promise(r=>setTimeout(r,100))');
 const secondOpId=await evaluate("sent.filter(r=>r.path==='gas-storage/valuation-policy')[1].body.operationId");
 assert.equal(secondOpId,firstOpId);
 assert.equal(await evaluate("window.detail.unsaved()"),false);
 assert.equal(await evaluate("window.recordedCount"),1);
}));

test('the valuation summary, its charts and the previous result stay visible when a new evaluation is shown',settings,()=>withBrowserPage(page,async evaluate=>{
 const held=[
  {gasDay:'2041-01-01',injection:'1000',withdrawal:'0',opening:'29000',closing:'29990',band:0,injectionFuel:'10',withdrawalFuel:'0',openingExact:'29000',closingExact:'29990',maximumDailyInjection:'2000',maximumDailyWithdrawal:'2000'},
  {gasDay:'2041-02-01',injection:'0',withdrawal:'990',opening:'29990',closing:'29000',band:0,injectionFuel:'0',withdrawalFuel:'0',openingExact:'29990',closingExact:'29000',maximumDailyInjection:'2000',maximumDailyWithdrawal:'2000'}];
 const activeRead={
  ...readResponse,plan:{revision:1,source:'supplied',inventory_step:null,effective_at:'2040-11-01T00:00:00Z'},path:held,
  valuationPolicy:{policyId:policyUuid,revision:1,model:'gas_storage_1f_trinomial_dp_v1',parameters:{inventoryStep:'495',meanReversionRate:'1.5'},reason:'Desk model',effectiveAt:'2040-12-01T15:00:00Z',publicationOrder:1},
  extrinsicValuation:{...extrinsicResponse,model:'gas_storage_1f_trinomial_dp_v1',totalPresentValue:'17000.00',extrinsicValue:'5800.00',csoBasket:[]},
 };
 await evaluate(`(async()=>{
  const {readGasStorageView}=await import('/gas-storage-view.js');
  const {setCurveNames}=await import('/market-view.js');
  setCurveNames([{code:'local_gas',name:'Local Gas Hub'}]);
  const view=await readGasStorageView(async(path)=>{
   if(path==='gas-storage/get')return ${JSON.stringify(activeRead)};
   if(path==='gas-storage/extrinsic')return ${JSON.stringify(extrinsicResponse)};
   if(path==='gas-storage/valuation-policy/history')return {tradeId:${JSON.stringify(tradeUuid)},instrumentId:'i1',revisions:[],hasMore:false};
   throw Error('Unexpected path: '+path);
  },{snapshotId:'cut'},{instrumentType:'gas_storage',tradeId:${JSON.stringify(tradeUuid)},bindingId:'binding-ext',tradeReference:'STOR-10',instrumentReference:'INST-10',book:'Gas Desk',revision:'1',executedAt:'2040-11-01T00:00:00Z',booking:{}},
  {working:{snapshotId:'cut'},recorded:()=>{}});
  view.view('UTC').termsContent(document.getElementById('details'));
 })()`);
 await evaluate('new Promise(r=>setTimeout(r,100))');
 const summary=await evaluate("document.querySelector('.storage-value-summary').innerText");
 for(const figure of ['17000.00 USD','11200.00 USD','5800.00 USD','19500.25 USD','12200.00 USD','1000.00 USD'])assert.ok(summary.includes(figure),figure);
 assert.match(summary,/Operating PV before capacity charge/i);assert.match(summary,/Intrinsic operating PV/i);assert.match(summary,/Value breakdown/);
 assert.equal(await evaluate("!!document.querySelector('.storage-value-summary canvas')"),true);
 const expected=await evaluate("[...document.querySelectorAll('.storage-extrinsic-results .chart-toolbar strong')].map(n=>n.textContent)");
 assert.ok(expected.includes('Expected inventory against the plan in force'),expected.join());
 assert.ok(expected.includes('Expected daily flows'));assert.ok(expected.includes('Monthly vega ladder'));
 assert.equal(await evaluate("!!document.querySelector('.storage-extrinsic-compare')"),false);

 await evaluate(`(()=>{
  const set=(id,val)=>{const c=document.getElementById(id);c.value=val;c.dispatchEvent(new Event('input',{bubbles:true}));c.dispatchEvent(new Event('change',{bubbles:true}));};
  set('storage-extrinsic-model','gas_storage_rolling_intrinsic_cso_v1');set('storage-extrinsic-step','495');set('storage-extrinsic-spread','kirk_lognormal_v1');
  set('storage-extrinsic-corr-policy','exponential_decay_v1');set('storage-extrinsic-decay','1.5');set('storage-extrinsic-basket','monthly_greedy_capacity_v1');
  document.getElementById('storage-extrinsic-evaluate').click();
 })()`);
 await evaluate('new Promise(r=>setTimeout(r,150))');
 const compared=await evaluate("document.querySelector('.storage-extrinsic-compare').innerText");
 assert.match(compared,/Recorded valuation · 1-Factor mean-reverting trinomial lattice/);
 assert.match(compared,/Interactive evaluation · Rolling intrinsic \+ calendar spread option basket/);
 assert.ok(compared.includes('17000.00')&&compared.includes('18500.25'),compared);
 const charts=await evaluate("[...document.querySelectorAll('.storage-extrinsic-results .chart-toolbar strong')].map(n=>n.textContent)");
 assert.ok(charts.includes('Extrinsic value by calendar spread leg'),charts.join());
}));
