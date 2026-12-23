import {closeOn} from './gas-ticket.mjs';

const q=JSON.stringify;

async function postJson(evaluate,path,body){
 const result=await evaluate(`(async()=>{
  const boot=await(await window.workspaceFetch('/api/bootstrap?includeFrames=false')).json();
  const response=await window.workspaceFetch('/api/'+${q(path)},{
   method:'POST',
   credentials:'same-origin',
   headers:{'Content-Type':'application/json','X-Preview-CSRF':boot.csrfToken},
   body:JSON.stringify(${q(body)})
  });
  const text=await response.text();
  if(!response.ok)throw Error(${q(path)}+' failed ('+response.status+'): '+text.slice(0,400));
  return text?JSON.parse(text):null;
 })()`);
 return result;
}

/**
 * Prepare a synthetic commercial gas storage contract with monthly curve volatility marks
 * through ordinary authorized APIs (operator -> editor -> trader), then open the Blotter
 * on the 2020-12-15 close with UTC display time.
 */
export async function openGasStorageExtrinsic(browser,options={}){
 return openStorageContract(browser,options,'extrinsic');
}

export async function openStorageContract(browser,{width=1440,height=1000},workflow){
 const {command,evaluate,wait,click,set,submit,persona,idle,url}=browser;
 await command('Runtime.enable');
 await command('Page.enable');
 await command('Emulation.setDeviceMetricsOverride',{width,height,deviceScaleFactor:1,mobile:false});
 await command('Page.navigate',{url:url+'/'});
 await wait("document.body?.dataset.startupState==='ready'&&"+idle,30000);

 // 1. Operator defines the synthetic physical storage facility and commercial storage profile.
 await persona('operator');
 await click('#profile-open');
 await set('#zone','UTC');
 await submit('#preferences-form');

 const nav=await evaluate(`(async()=>{
  const r=await window.workspaceFetch('/api/workspace/navigation');
  if(!r.ok)throw Error('navigation failed: '+r.status);
  return r.json();
 })()`);
 const definitionRevisionId=typeof nav.definitionRevision==='string'?nav.definitionRevision:nav.definitionRevision.revisionId;
 const frame=nav.frames.find(f=>(!Array.isArray(nav.initialFrameIds)||nav.initialFrameIds.includes(f.id))&&(f.businessDate==='2020-12-15'||String(f.name).includes('2020-12-15')));
 if(!frame)throw Error('Expected synthetic 2020-12-15 close frame in workspace navigation.');
 const snapshotId=frame.id;

 const opCtx={
  effectiveOn:'2020-12-01',
  knowledgeMode:'current',
  retained:null,
  convention:'facility_business_date_end_utc_v1',
 };
 const dir=await postJson(evaluate,'facilities/operations/directory',{context:opCtx});
 const facilityField=dir.configuration.define.fields.find(f=>f.name==='facility');
 const facilityChoice=facilityField.choices.find(c=>c.value.facilityCode==='synthetic_gas_point_d');
 if(!facilityChoice)throw Error('Expected synthetic_gas_point_d facility choice.');
 const portsField=dir.configuration.define.fields.find(f=>f.name==='ports');
 const connField=portsField.fields.find(f=>f.name==='connection');
 const connChoice=connField.choices.find(c=>c.value.point==='synthetic_gas_point_d');
 if(!connChoice)throw Error('Expected synthetic_gas_point_d port connection choice.');

 const defineOpId=await evaluate('crypto.randomUUID()');
 const defineReq={
  context:opCtx,
  ownerId:dir.ownerId,
  operationId:defineOpId,
  effectiveAt:'2020-12-01T00:00:00Z',
  command:{
   kind:'define',
   facilityId:null,
   expectedStateVersion:0,
   expectedPreviousId:null,
   referenceCatalogId:facilityChoice.value.referenceCatalogId,
   referenceRevisionId:facilityChoice.value.referenceRevisionId,
   facilityCode:facilityChoice.value.facilityCode,
   commodity:facilityChoice.value.commodity,
   quantity:'test_gas_quantity',
   clock:'test_utc',
   minimum:'0',
   maximum:'2000000000',
   implementation:'storage_total_physical_step_ratchets_v1',
   inventoryBasis:'total_physical_inventory_v1',
   rateBasis:'native_quantity_per_elapsed_hour_v1',
   simultaneousFlow:'separate_injection_withdrawal_v1',
   lossTreatment:'no_loss_v1',
   ports:[
    {pipeline:connChoice.value.pipeline,zone:connChoice.value.zone,point:connChoice.value.point,product:connChoice.value.product,direction:'inject',contractDirection:1},
    {pipeline:connChoice.value.pipeline,zone:connChoice.value.zone,point:connChoice.value.point,product:connChoice.value.product,direction:'withdraw',contractDirection:-1},
   ],
   ratchets:[{lower:'0',upper:'2000000000',injectionPerHour:'100',withdrawalPerHour:'100'}],
   evidence:'Synthetic hourly operating limits for extrinsic storage flow',
  },
 };
 const previewed=await postJson(evaluate,'facilities/operations/preview',defineReq);
 const recordedFacility=await postJson(evaluate,'facilities/operations/record',defineReq);
 const injectPort=previewed.command.ports.find(p=>p.direction==='inject');
 const withdrawPort=previewed.command.ports.find(p=>p.direction==='withdraw');

 const profile=await postJson(evaluate,'desk/facility-profile',{
  operationId:await evaluate('crypto.randomUUID()'),
  record:{
   kind:'storage',
   name:'Synthetic storage facility',
   code:'synthetic_extrinsic_storage',
   expectedRevision:0,
   definitionRevisionId,
   storageVersionId:recordedFacility.outcome.versionId,
   injectionPortId:injectPort.portId,
   withdrawalPortId:withdrawPort.portId,
   effectiveAt:'2020-12-01T00:00:00Z',
   ratchets:[{lower:'0',upper:'2000000000',maximumDailyInjection:'2000',maximumDailyWithdrawal:'1500'}],
  },
 });

 // 2. Editor records monthly curve volatility marks for local_gas (2021-01, 2021-02 and 2021-03).
 const storageContext={snapshotId,convention:'gas_storage_trade_v1',knowledgeMode:'current',contextId:null};
 if(workflow==='extrinsic'){
 await persona('editor');
 await postJson(evaluate,'volatility-marks/record',{
  context:storageContext,
  operationId:await evaluate('crypto.randomUUID()'),
  definitionRevisionId,
  curve:'local_gas',
  reason:'Synthetic Q1 2021 regional gas curve volatilities for extrinsic storage',
  marks:[
   {month:'2021-01',expectedRevision:0,volatility:'0.48'},
   {month:'2021-02',expectedRevision:0,volatility:'0.45'},
   {month:'2021-03',expectedRevision:0,volatility:'0.42'},
  ],
 });

 }
 // 3. Trader books the synthetic commercial gas storage contract and opens Blotter.
 await persona('trader');
 await click('#profile-open');
 await set('#zone','UTC');
 await submit('#preferences-form');

 const booked=await postJson(evaluate,'gas-storage/book',{
  context:storageContext,
  operationId:await evaluate('crypto.randomUUID()'),
  bookId:'d1000000-0000-0000-0000-000000000001',
  legalEntityId:'d4000000-0000-0000-0000-000000000001',
  legalEntityRevision:1,
  counterpartyId:'d5000000-0000-0000-0000-000000000001',
  counterpartyRevision:1,
  reason:'Synthetic Q1 commercial gas storage contract',
  terms:{
   facilityProfileId:profile.id,
   definitionRevisionId,
   referenceCatalogId:facilityChoice.value.referenceCatalogId,
   referenceRevisionId:facilityChoice.value.referenceRevisionId,
   quantity:'test_gas_quantity',
   injectionCurve:'local_gas',
   withdrawalCurve:'local_gas',
   minimumInventory:'0',
   maximumInventory:'100000',
   ratchets:[
    {lower:'0',upper:'30000',maximumDailyInjection:'2000',maximumDailyWithdrawal:'500'},
    {lower:'30000',upper:'70000',maximumDailyInjection:'1500',maximumDailyWithdrawal:'1000'},
    {lower:'70000',upper:'100000',maximumDailyInjection:'1000',maximumDailyWithdrawal:'1500'},
   ],
   injectionFuel:'0.01',
   withdrawalFuel:'0',
   ratchetBasis:'gas_day_opening_inventory_band_v1',
   flowPolicy:'single_direction_per_gas_day_v1',
   fuelBasis:'in_kind_fuel_at_storage_point_v1',
   openingInventory:'50000',
   terminalMinimum:'50000',
   terminalMaximum:'50000',
   injectionCharge:'0.01',
   withdrawalCharge:'0.01',
   monthlyCapacityCharge:'0.005',
   termFrom:'2021-01-01',
   termTo:workflow==='activity'?'2021-01-04':'2021-04-01',
   clock:'test_utc',
   dayStartMinute:0,
   paymentRule:{
    frequency:'monthly',
    rule:'days_after_period_end',
    days:20,
    dayOfMonth:null,
    dayBasis:'calendar_days',
    shortMonth:null,
    adjustment:'unadjusted',
    calendar:null,
    implementation:'monthly_payment_date_rules_v1',
   },
  },
 });

 let selected={id:frame.id,session:frame.close?.session??null};
 if(workflow==='activity'){
  await postJson(evaluate,'gas-storage/plan',{
   context:storageContext,operationId:await evaluate('crypto.randomUUID()'),tradeId:booked.tradeId,expectedRevision:0,
   reason:'Synthetic storage schedule',source:{kind:'supplied',inventoryStep:null},
   days:['01','02','03'].map(s=>({gasDay:'2021-01-'+s,injection:'0',withdrawal:'0'})),
  });
  selected=await closeOn(evaluate,'2021-01-15');
  const held=await postJson(evaluate,'gas-storage/get',{
   context:{...storageContext,snapshotId:selected.id},tradeId:booked.tradeId,
  });
  if(held.position.unavailableReason!=='gas_storage_actuals_missing'||held.position.presentValue!=null)
   throw Error('Expected a visible contract with missing completed-day actuals, got '+held.position.unavailableReason);
 }
 await click('#nav-futures',30000);
 const session=selected.session;
 if(session){await set('#close-session',session);await wait(idle,30000);}
 await set('#snapshot',selected.id);
 await wait(idle,30000);
 if(workflow==='activity'){
  // The operator enters actuals on January 15 for delivery that ended January 4.
  await click('#blotter-stages-picker>summary');
  await click('#blotter-stages-picker input[value=active]');
  await click('#blotter-stages-picker input[value=expired]');
  await click('#blotter-stages-picker>summary');
 }
 await click('#blotter-query-run',30000);
 const rowKey=`${booked.tradeId}:${booked.instrumentId}`;
 await wait(`!!document.querySelector('#desk-positions [data-row-key=${q(rowKey)}]')&&${idle}`,30000);
 return {tradeId:booked.tradeId,instrumentId:booked.instrumentId,rowKey,
  readContract:()=>postJson(evaluate,'gas-storage/get',{context:{...storageContext,snapshotId:selected.id},tradeId:booked.tradeId})};
}

// Shared by the acceptance flow and the feature video recording.
export async function runGasStorageExtrinsicFlow(browser,{tradeId,rowKey},step=async()=>{}){
 const {evaluate,wait,click,set,check,idle}=browser;
 const rowSelector=`#desk-positions [data-row-key=${q(rowKey)}]`;

 await check(
  'booked commercial storage starts on deterministic plan valuation without a fabricated stochastic policy',
  `(()=>{const r=document.querySelector(${q(rowSelector)});return !!r&&r.innerText.includes('STOR')&&r.innerText.includes('Held capacity')&&!r.innerText.includes('Extrinsic PV');})()`,
  `document.querySelector(${q(rowSelector)})?.innerText`,
 );
 await step('Booked synthetic commercial gas storage contract on the Blotter before selecting a stochastic model.','#desk-positions');

 await evaluate(`document.querySelector(${q(rowSelector+' .desk-reference')})?.click()||document.querySelector(${q(rowSelector)}).click()`);
 await wait(`!document.querySelector('#position-details').hidden&&!!document.querySelector('#storage-extrinsic-panel')&&${idle}`,30000);
 await click('#blotter-dock [data-maximize=details]',30000);
 await check(
  'extrinsic panel starts blank with no silent stochastic model default',
  "document.querySelector('#storage-extrinsic-model').value===''&&document.querySelector('#storage-extrinsic-evaluate').disabled&&document.querySelector('#storage-extrinsic-panel').innerText.includes('no stochastic policy recorded')",
  "({model:document.querySelector('#storage-extrinsic-model')?.value,disabled:document.querySelector('#storage-extrinsic-evaluate')?.disabled,text:document.querySelector('#storage-extrinsic-panel')?.innerText?.slice(0,250)})",
 );
 await step('Open Contract details: no stochastic model is assumed by default until explicitly selected.','#storage-extrinsic-panel');

 // Propose a plan at this close's forwards, compare it with its prices, and record it as the plan in force.
 await set('#storage-plan-search','gas_storage_inventory_range_search_v2');
 await set('#storage-plan-step','495');
 await click('#storage-propose',30000);
 await wait(`!document.querySelector('.storage-adoption').hidden&&!!document.querySelector('.storage-plan-prices canvas')&&${idle}`,45000);
 await check(
  'a proposal states its search objective and basis in plain words and shows its prices by gas day',
  "(()=>{const t=document.querySelector('.storage-adoption').innerText;return t.includes('Search objective:')&&t.includes('Forward prices net of commodity charges, undiscounted')&&!t.includes('forward_net_of')&&t.includes('Injection cost · ')&&t.includes('Withdrawal value · ')&&t.includes('Proposed closing · ');})()",
  "document.querySelector('.storage-adoption')?.innerText?.slice(0,600)",
 );
 await step('Propose plan: the search objective, the prices it was searched at, and the proposed flows by gas day.','.storage-plan-prices');
 await set('#storage-plan-reason','Synthetic Q1 plan from the 2020-12-15 forwards');
 await click('#storage-adopt',30000);
 await wait(`(()=>{const t=document.querySelector('.storage-panel')?.textContent??'';return t.includes('Plan in force · revision 1')||t.includes('Plan refused')||t.includes('not confirmed');})()&&${idle}`,45000);
 await check(
  'the recorded plan is in force and its daily path is shown',
  "document.querySelector('.storage-panel').textContent.includes('Plan in force · revision 1')",
  "[...document.querySelectorAll('.storage-panel [role=status]')].map(n=>n.textContent).join(' | ')",
 );

 // 1. Evaluate 1-Factor mean-reverting trinomial lattice with Greeks and monthly vega ladder.
 await set('#storage-extrinsic-model','gas_storage_1f_trinomial_dp_v1');
 await set('#storage-extrinsic-step','495');
 await set('#storage-extrinsic-alpha','2.5');
 await step('Select 1-Factor mean-reverting trinomial lattice with explicit inventory step and mean reversion rate.','#storage-extrinsic-panel .storage-extrinsic-form');

 await click('#storage-extrinsic-evaluate',30000);
 await wait(`!document.querySelector('#storage-extrinsic-evaluate').disabled&&!document.querySelector('#storage-extrinsic-status').textContent.includes('Evaluating')&&${idle}`,45000);
 await check(
  '1F trinomial DP renders exact decomposition cards, volatility sources, curve Delta/Gamma, monthly vegas and expected inventory chart',
  "(()=>{const t=document.querySelector('#storage-extrinsic-panel').innerText,lo=t.toLowerCase();return !!document.querySelector('.storage-extrinsic-kpis')&&t.includes('Price sensitivities and monthly vega ladder')&&document.querySelector('#storage-extrinsic-status').textContent===''&&lo.includes('total storage pv')&&lo.includes('intrinsic pv')&&lo.includes('extrinsic option value')&&t.includes('Regional gas forwards')&&t.includes('2021-01')&&t.includes('2021-02')&&!t.includes('gas_storage_1f_trinomial_dp_v1')&&lo.includes('operating pv before capacity charge')&&lo.includes('intrinsic operating pv')&&[...document.querySelectorAll('.storage-extrinsic-results .chart-toolbar strong')].some(n=>n.textContent==='Expected inventory against the plan in force')&&!!document.querySelector('.storage-value-summary canvas');})()",
  "({status:document.querySelector('#storage-extrinsic-status')?.textContent,kpis:!!document.querySelector('.storage-extrinsic-kpis'),text:document.querySelector('#storage-extrinsic-panel')?.innerText?.slice(0,800)})",
 );
 await step('1-Factor DP decomposes Total, Intrinsic and Extrinsic PV using monthly curve volatilities.','.storage-value-summary');
 await step('Expected inventory under the model is drawn against the recorded plan in force and the ratchet bands.','heading:Expected inventory');
 await step('Deterministic market repricing computes curve Delta, Gamma, parallel Vega and monthly bucket Vegas.','heading:Price sensitivities');

 // 2. Switch to Rolling intrinsic + calendar spread option basket and evaluate.
 await set('#storage-extrinsic-model','gas_storage_rolling_intrinsic_cso_v1');
 await set('#storage-extrinsic-step','495');
 await set('#storage-extrinsic-spread','kirk_lognormal_v1');
 await set('#storage-extrinsic-corr-policy','exponential_decay_v1');
 await set('#storage-extrinsic-decay','1.5');
 await set('#storage-extrinsic-basket','monthly_greedy_capacity_v1');
 await click('#storage-extrinsic-evaluate',30000);
 await wait(`!document.querySelector('#storage-extrinsic-evaluate').disabled&&!document.querySelector('#storage-extrinsic-status').textContent.includes('Evaluating')&&${idle}`,45000);
 await check(
  'rolling intrinsic CSO renders the calendar spread option replicating basket with plain domain labels',
  "(()=>{const t=document.querySelector('#storage-extrinsic-panel').innerText;return document.querySelector('#storage-extrinsic-status').textContent===''&&t.includes('Calendar spread option replicating basket')&&t.includes('2021-01')&&t.includes('2021-02')&&!t.includes('kirk_lognormal_v1')&&!t.includes('exponential_decay_v1');})()",
  "({status:document.querySelector('#storage-extrinsic-status')?.textContent,text:document.querySelector('#storage-extrinsic-panel')?.innerText?.slice(0,500)})",
 );
 await step('Rolling intrinsic plus calendar spread option basket prices the monthly replicating spread legs.','heading:Calendar spread option');
 await check(
  'the previous evaluation stays visible beside the new one',
  "(()=>{const t=document.querySelector('.storage-extrinsic-compare')?.innerText??'';return t.includes('Interactive evaluation · 1-Factor mean-reverting trinomial lattice')&&t.includes('Interactive evaluation · Rolling intrinsic + calendar spread option basket');})()",
  "document.querySelector('.storage-extrinsic-compare')?.innerText",
 );
 await step('The previous evaluation stays beside the new one, value by value.','.storage-extrinsic-compare');

 // 3. Record valuation policy Revision 1 and verify history + hidden UUIDs.
 await set('#storage-extrinsic-reason','Adopt 2021 winter gas storage extrinsic CSO valuation');
 await click('#storage-extrinsic-record',30000);
 await wait(`document.querySelector('.storage-extrinsic-active')?.innerText.includes('Revision 1')&&document.querySelector('#storage-extrinsic-history')?.innerText.includes('Adopt 2021 winter gas storage extrinsic CSO valuation')&&${idle}`,45000);
 await check(
  'recording policy updates Revision 1, populates history, and hides raw UUIDs when collapsed',
  `(()=>{const p=document.querySelector('#storage-extrinsic-panel');return p.innerText.includes('Revision 1')&&document.querySelector('#storage-extrinsic-history').innerText.includes('Adopt 2021 winter gas storage extrinsic CSO valuation')&&!p.innerText.includes(${q(tradeId)});})()`,
  "({active:document.querySelector('.storage-extrinsic-active')?.innerText,history:document.querySelector('#storage-extrinsic-history')?.innerText})",
 );
 await step('Record valuation policy Revision 1: policy history retains the model, timestamp and reason.','#storage-extrinsic-history');

 // 4. Expand Audit & technical details disclosure to verify verbatim technical identifiers.
 await evaluate("document.querySelector('.storage-extrinsic-audit').open=true");
 await check(
  'Audit and technical details disclose exact rationals, solver work and verbatim trade and policy IDs',
  `(()=>{const t=document.querySelector('.storage-extrinsic-audit').innerText;return t.includes(${q(tradeId)})&&t.includes('gas_storage_rolling_intrinsic_cso_v1')&&t.includes('Exact extrinsic PV')&&t.includes('CSO pairs allocated');})()`,
  "document.querySelector('.storage-extrinsic-audit')?.innerText",
 );
 await step('Audit and technical details disclose exact rationals, solver work and immutable trade and policy IDs.','.storage-extrinsic-audit');

 // 5. Restore Blotter layout and verify live Storage extrinsic PV on the saved contract row.
 await click('#blotter-dock [data-maximize=details]',30000);
 await wait(`document.querySelector(${q(rowSelector)})?.innerText.includes('Extrinsic PV')&&${idle}`,30000);
 await check(
  'Blotter refreshes to live Storage extrinsic PV after recording valuation policy',
  `(()=>{const r=document.querySelector(${q(rowSelector)});return !!r&&r.innerText.includes('Extrinsic model')&&r.innerText.includes('Extrinsic PV');})()`,
  `document.querySelector(${q(rowSelector)})?.innerText`,
 );
 await step('The Blotter refreshes to show live Storage extrinsic PV for the saved contract policy.','#desk-positions');
}
