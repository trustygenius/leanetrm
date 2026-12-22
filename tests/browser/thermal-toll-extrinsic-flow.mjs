import {openPositions} from './blotter-query.mjs';
const q=JSON.stringify;

async function postJson(evaluate,path,body){
 return evaluate(`(async()=>{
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
}

/**
 * Prepare a synthetic 24-hour floating-power + floating-fuel combined-cycle thermal tolling
 * right with monthly power/gas curve volatility marks and cross-curve correlation through
 * ordinary authorized APIs (editor -> trader), then open the Blotter on the 2020-12-15 close
 * with UTC display time.
 */
export async function openThermalTollExtrinsic(browser,{width=1440,height=1000}={}){
 const {command,evaluate,wait,click,set,submit,persona,idle,url}=browser;
 await command('Runtime.enable');
 await command('Page.enable');
 await command('Emulation.setDeviceMetricsOverride',{width,height,deviceScaleFactor:1,mobile:false});
 await command('Page.navigate',{url:url+'/'});
 await wait("document.querySelectorAll('.curve-button').length>0&&"+idle,30000);

 // 1. Editor saves the synthetic combined-cycle thermal facility and records volatility + correlation marks.
 await persona('editor');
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
 const closeSession=frame.close?.session??null;

 const facCatalog=await postJson(evaluate,'physical/power-facilities/catalog',{snapshotId});
 const powerQuote=facCatalog.quotes.find(row=>row.code==='test_power_outright');
 const gasQuote=facCatalog.quotes.find(row=>row.code==='test_gas_outright');
 const rightQty=facCatalog.rightQuantities.find(row=>row.code==='test_resource_right_quantity');
 const janPowerContract=facCatalog.priceContracts.find(row=>row.curveCode==='local_power_all_in'&&row.deliveryFrom==='2021-01-01')?.contractId;
 const janGasContract=facCatalog.priceContracts.find(row=>row.curveCode==='local_gas'&&row.deliveryFrom==='2021-01-01')?.contractId;
 if(!powerQuote||!gasQuote||!rightQty||!janPowerContract||!janGasContract)
  throw Error('Expected synthetic Jan 2021 power and gas curve contracts in operating facility catalog.');

 const facilityId=await evaluate('crypto.randomUUID()');
 await postJson(evaluate,'physical/power-facilities/save',{
  snapshotId,
  requestId:await evaluate('crypto.randomUUID()'),
  expectedVersion:0,
  facility:{
   id:facilityId,
   version:1,
   effectiveFrom:'2020-01-01T00:00:00Z',
   effectiveTo:'2022-01-01T00:00:00Z',
   terms:{
    ...facCatalog.pins,
    kind:'thermal',
    facilityCode:'test_facility_a',
    clockCode:'test_utc',
    intervalMinutes:60,
    powerQuantityCode:'test_power_megawatt',
    energyQuantityCode:'test_power_quantity',
    fuelQuantityCode:'test_gas_quantity',
    battery:null,
    thermal:{
     minimumOutputMw:'40',
     maximumOutputMw:'100',
     rampUpMwPerHour:'60',
     rampDownMwPerHour:'60',
     startupMaximumOutputMw:'60',
     shutdownMaximumOutputMw:'60',
     minimumUpMinutes:120,
     minimumDownMinutes:120,
     startupLeadMinutes:60,
     maximumStarts:3,
     consumptionHeatRate:'8.5',
     consumptionNoLoadFuelPerHour:'10',
     consumptionStartupFuel:'40',
    },
    solar:null,
    implementation:'structured_power_facility_v1',
   },
  },
 });

 const workspaceCtx={snapshotId,convention:'trading_workspace_v1',knowledgeMode:'current',contextId:null};
 for(const [curve,volatility] of [['local_power_all_in','0.55'],['local_gas','0.40']]){
  await postJson(evaluate,'volatility-marks/record',{
   context:workspaceCtx,
   operationId:await evaluate('crypto.randomUUID()'),
   definitionRevisionId,
   curve,
   reason:`Synthetic Jan 2021 volatility mark on ${curve}`,
   marks:[{month:'2021-01',expectedRevision:0,volatility}],
  });
 }
 await postJson(evaluate,'correlation-marks/record',{
  context:workspaceCtx,
  operationId:await evaluate('crypto.randomUUID()'),
  definitionRevisionId,
  firstCurve:'local_gas',
  secondCurve:'local_power_all_in',
  reason:'Synthetic Jan 2021 power-fuel correlation mark',
  marks:[{month:'2021-01',expectedRevision:0,correlation:'0.35'}],
 });

 // 2. Trader books the 24h floating-power + floating-fuel thermal tolling right and opens Blotter.
 await persona('trader');
 await click('#profile-open');
 await set('#zone','UTC');
 await submit('#preferences-form');

 const tradeCatalog=await postJson(evaluate,'physical/power-trades/catalog',{snapshotId});
 const rightQuote=facCatalog.quotes.find(row=>row.quantityCode===rightQty.code&&row.currencyCode===powerQuote.currencyCode);
 const booked=await postJson(evaluate,'physical/power-trades/book',{
  operationId:await evaluate('crypto.randomUUID()'),
  tradeId:null,
  expectedRevision:0,
  bookId:'d1000000-0000-0000-0000-000000000001',
  legalEntityId:'d4000000-0000-0000-0000-000000000001',
  legalEntityRevision:1,
  counterpartyId:'d5000000-0000-0000-0000-000000000001',
  counterpartyRevision:1,
  reason:'Synthetic 24h combined-cycle thermal power tolling right',
  convention:tradeCatalog.convention,
  plan:{
   snapshotId,
   facilityId,
   facilityVersion:1,
   grid:{operatingDate:'2021-01-10',firstInterval:1},
   batteryState:null,
   batteryDispatch:[],
   thermalState:{
    at:'2021-01-10T00:00:00Z',
    commitment:'offline',
    elapsedMinutes:180,
    previousOutputMw:'0',
    startsUsed:0,
    guaranteedHeatRate:'8.5',
    guaranteedNoLoadFuelPerHour:'10',
    guaranteedStartupFuel:'40',
    terminalPolicy:'require_minimum_times_satisfied',
    numericalPolicy:'thermal_exact_elapsed_quantity_v1',
   },
   thermalDispatch:Array.from({length:24},()=>({
    commitment:'offline',
    outputMw:'0',
    availableMw:'100',
    startupInstructionAt:null,
   })),
   solarRight:null,
   solarDispatch:[],
   valuation:{
    perspective:'resource_right_holder_v1',
    measure:'remaining_operating_value_v1',
    currencyCode:powerQuote.currencyCode,
    rightQuantityCode:rightQty.code,
    discounting:false,
    paymentRule:{
     frequency:'monthly',
     rule:'days_after_period_end',
     days:20,
     dayOfMonth:null,
     dayBasis:'calendar_days',
     shortMonth:null,
     adjustment:'unadjusted',
     calendar:null,
     implementation:facCatalog.paymentImplementation,
    },
    energyPrice:{
     mode:'selected_contract_flat_v1',
     quoteCode:powerQuote.code,
     fixedPrice:null,
     curveCode:'local_power_all_in',
     contractId:janPowerContract,
    },
    chargingPrice:null,
    fuelPrice:{
     mode:'selected_contract_flat_v1',
     quoteCode:gasQuote.code,
     fixedPrice:null,
     curveCode:'local_gas',
     contractId:janGasContract,
    },
    fuelQuantityBasis:'guaranteed',
    accessQuoteCode:rightQuote?rightQuote.code:null,
    accessPrice:rightQuote?'250':null,
    accessFeeBasis:rightQuote?'preview_horizon_once_v1':null,
    variablePrice:'0.5',
    variableQuantityBasis:'energy_output',
    startupQuoteCode:null,
    startupPrice:null,
    startupFeeBasis:null,
   },
  },
 });

 await openPositions(click,wait,30000);
 if(closeSession){await set('#close-session',closeSession);await wait(idle,30000);}
 await set('#snapshot',snapshotId);
 await wait(idle,30000);
 const rowKey=`${booked.tradeId}:${booked.bindingId}`;
 await wait(`!!document.querySelector('#desk-positions [data-row-key=${q(rowKey)}]')&&${idle}`,30000);
 return {tradeId:booked.tradeId,bindingId:booked.bindingId,rowKey};
}

// Shared by the acceptance flow and the feature video recording.
export async function runThermalTollExtrinsicFlow(browser,{tradeId,rowKey},step=async()=>{}){
 const {evaluate,wait,click,set,check,idle}=browser;
 const rowSelector=`#desk-positions [data-row-key=${q(rowKey)}]`;

 await check(
  'booked thermal tolling right starts on static supplied-plan valuation without a fabricated stochastic policy',
  `(()=>{const r=document.querySelector(${q(rowSelector)});return !!r&&r.innerText.includes('RIGHT')&&!r.innerText.includes('Extrinsic PV');})()`,
  `document.querySelector(${q(rowSelector)})?.innerText`,
 );
 await step('Booked synthetic combined-cycle thermal power tolling right on the Blotter on its static supplied-plan baseline.','#desk-positions');

 await evaluate(`document.querySelector(${q(rowSelector+' .desk-reference')})?.click()||document.querySelector(${q(rowSelector)}).click()`);
 await wait(`!document.querySelector('#position-details').hidden&&!!document.querySelector('#thermal-toll-extrinsic-panel')&&${idle}`,30000);
 await click('#blotter-dock [data-maximize=details]',30000);
 await check(
  'extrinsic thermal tolling panel starts blank with no silent stochastic model default',
  "document.querySelector('#thermal-toll-extrinsic-model').value===''&&document.querySelector('#thermal-toll-extrinsic-evaluate').disabled&&document.querySelector('#thermal-toll-extrinsic-panel').innerText.includes('no stochastic policy recorded')",
  "({model:document.querySelector('#thermal-toll-extrinsic-model')?.value,disabled:document.querySelector('#thermal-toll-extrinsic-evaluate')?.disabled,text:document.querySelector('#thermal-toll-extrinsic-panel')?.innerText?.slice(0,250)})",
 );
 await step('Open Details: no stochastic model is assumed by default until explicitly selected.','#thermal-toll-extrinsic-panel');

 // 1. Evaluate 2-Factor correlated lattice DP with Power/Fuel Greeks, monthly Vegas and hourly dispatch chart.
 await set('#thermal-toll-extrinsic-model','thermal_toll_2f_lattice_dp_v1');
 await set('#thermal-toll-extrinsic-power-alpha','2.5');
 await set('#thermal-toll-extrinsic-fuel-alpha','1.25');
 await set('#thermal-toll-extrinsic-levels','5');
 await step('Select 2-Factor correlated lattice DP with explicit power and fuel mean reversion and 5 discrete dispatch levels.','#thermal-toll-extrinsic-panel .storage-extrinsic-form');

 await click('#thermal-toll-extrinsic-evaluate',30000);
 await wait(`!document.querySelector('#thermal-toll-extrinsic-evaluate').disabled&&!document.querySelector('#thermal-toll-extrinsic-status').textContent.includes('Evaluating')&&${idle}`,60000);
 await check(
  '2F correlated lattice DP renders decomposition KPIs, volatility and correlation sources, Power/Fuel Greeks and expected hourly dispatch chart',
  "(()=>{const t=document.querySelector('#thermal-toll-extrinsic-panel').innerText,lo=t.toLowerCase();return !!document.querySelector('.storage-extrinsic-kpis')&&t.includes('Power and fuel price sensitivities and monthly vega ladder')&&t.includes('Power–fuel correlation marks')&&document.querySelector('#thermal-toll-extrinsic-status').textContent===''&&lo.includes('total thermal toll pv')&&lo.includes('intrinsic optimal pv')&&lo.includes('extrinsic option value')&&t.includes('Local power · all-in prices')&&t.includes('Regional gas forwards')&&!t.includes('thermal_toll_2f_lattice_dp_v1')&&!!document.querySelector('.thermal-dispatch-svg rect');})()",
  "({status:document.querySelector('#thermal-toll-extrinsic-status')?.textContent,kpis:!!document.querySelector('.storage-extrinsic-kpis'),text:document.querySelector('#thermal-toll-extrinsic-panel')?.innerText?.slice(0,800)})",
 );
 await step('2-Factor correlated lattice DP decomposes Total, Intrinsic Optimal and Extrinsic option PV over unit commitment and ramps.','.storage-extrinsic-banner');
 await step('Deterministic market repricing delivers Power and Fuel Delta, Gamma, parallel Vega and monthly bucket Vegas.','heading:Power and fuel price sensitivities');
 await step('Expected hourly dispatch and online commitment probability chart visualizes stochastic plant operation.','heading:Expected hourly dispatch');

 // 2. Switch to 1-Factor spark-spread lattice DP for side-by-side comparison.
 await set('#thermal-toll-extrinsic-model','thermal_toll_1f_spark_lattice_dp_v1');
 await set('#thermal-toll-extrinsic-spark-alpha','2.0');
 await set('#thermal-toll-extrinsic-levels','5');
 await click('#thermal-toll-extrinsic-evaluate',30000);
 await wait(`!document.querySelector('#thermal-toll-extrinsic-evaluate').disabled&&!document.querySelector('#thermal-toll-extrinsic-status').textContent.includes('Evaluating')&&${idle}`,60000);
 await check(
  '1F spark-spread lattice DP evaluates side-by-side with plain domain labels',
  "(()=>{const t=document.querySelector('#thermal-toll-extrinsic-panel').innerText;return document.querySelector('#thermal-toll-extrinsic-status').textContent===''&&t.includes('1-Factor spark-spread lattice DP')&&!t.includes('thermal_toll_1f_spark_lattice_dp_v1');})()",
  "({status:document.querySelector('#thermal-toll-extrinsic-status')?.textContent,text:document.querySelector('#thermal-toll-extrinsic-panel')?.innerText?.slice(0,500)})",
 );
 await step('1-Factor spark-spread arithmetic OU lattice DP provides a side-by-side check that handles negative spark spreads natively.','.storage-extrinsic-banner');

 // 3. Select 2-Factor correlated lattice DP and record valuation policy Revision 1.
 await set('#thermal-toll-extrinsic-model','thermal_toll_2f_lattice_dp_v1');
 await set('#thermal-toll-extrinsic-power-alpha','2.5');
 await set('#thermal-toll-extrinsic-fuel-alpha','1.25');
 await set('#thermal-toll-extrinsic-levels','5');
 await set('#thermal-toll-extrinsic-reason','Adopt 2F correlated lattice DP for winter CCGT thermal toll');
 await click('#thermal-toll-extrinsic-record',30000);
 await wait(`document.querySelector('.storage-extrinsic-active')?.innerText.includes('Revision 1')&&document.querySelector('#thermal-toll-extrinsic-history')?.innerText.includes('Adopt 2F correlated lattice DP for winter CCGT thermal toll')&&${idle}`,60000);
 await check(
  'recording policy updates Revision 1, populates history and hides raw UUIDs when collapsed',
  `(()=>{const p=document.querySelector('#thermal-toll-extrinsic-panel');return p.innerText.includes('Revision 1')&&document.querySelector('#thermal-toll-extrinsic-history').innerText.includes('Adopt 2F correlated lattice DP for winter CCGT thermal toll')&&!p.innerText.includes(${q(tradeId)});})()`,
  "({active:document.querySelector('.storage-extrinsic-active')?.innerText,history:document.querySelector('#thermal-toll-extrinsic-history')?.innerText})",
 );
 await step('Record valuation policy Revision 1: policy history retains the model, user-timezone timestamp and reason.','heading:Valuation policy history');

 // 4. Expand Audit & technical details disclosure to verify verbatim identifiers and solver work.
 await evaluate("document.querySelector('.storage-extrinsic-audit').open=true");
 await check(
  'Audit and technical details disclose exact rationals, solver work and verbatim trade and policy IDs',
  `(()=>{const t=document.querySelector('.storage-extrinsic-audit').innerText;return t.includes(${q(tradeId)})&&t.includes('thermal_toll_2f_lattice_dp_v1')&&t.includes('Exact extrinsic PV')&&t.includes('24 intervals');})()`,
  "document.querySelector('.storage-extrinsic-audit')?.innerText",
 );
 await step('Audit and technical details disclose exact rationals, solver work and immutable trade and policy IDs.','.storage-extrinsic-audit');

 // 5. Restore Blotter layout and verify live Thermal toll extrinsic PV on the saved contract row.
 await click('#blotter-dock [data-maximize=details]',30000);
 await wait(`document.querySelector(${q(rowSelector)})?.innerText.includes('Extrinsic PV')&&${idle}`,30000);
 await check(
  'Blotter refreshes to live Thermal toll extrinsic PV after recording valuation policy',
  `(()=>{const r=document.querySelector(${q(rowSelector)});return !!r&&r.innerText.includes('Extrinsic model')&&r.innerText.includes('Extrinsic PV');})()`,
  `document.querySelector(${q(rowSelector)})?.innerText`,
 );
 await step('The Blotter refreshes to show live Thermal toll extrinsic PV for the saved contract policy.','#desk-positions');
}
