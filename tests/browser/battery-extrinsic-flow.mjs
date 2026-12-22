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
 * Prepare a synthetic 24-hour 10 MW / 20 MWh grid-scale battery storage right with
 * monthly power volatility marks through ordinary authorized APIs (editor -> trader),
 * then open the Blotter on the 2020-12-15 close with UTC display time.
 */
export async function openBatteryExtrinsic(browser,{width=1440,height=1000}={}){
 const {command,evaluate,wait,click,set,submit,persona,idle,url}=browser;
 await command('Runtime.enable');
 await command('Page.enable');
 await command('Emulation.setDeviceMetricsOverride',{width,height,deviceScaleFactor:1,mobile:false});
 await command('Page.navigate',{url:url+'/'});
 await wait("document.querySelectorAll('.curve-button').length>0&&"+idle,30000);

 // 1. Editor saves synthetic 10 MW / 20 MWh battery facility and records power volatility marks.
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
 const rightQty=facCatalog.rightQuantities.find(row=>row.code==='test_resource_right_quantity');
 const janPowerContract=facCatalog.priceContracts.find(row=>row.curveCode==='local_power_all_in'&&row.deliveryFrom==='2021-01-01')?.contractId;
 if(!powerQuote||!rightQty||!janPowerContract)
  throw Error('Expected synthetic Jan 2021 power curve contract in operating facility catalog.');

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
    kind:'battery',
    facilityCode:'test_facility_a',
    clockCode:'test_utc',
    intervalMinutes:60,
    powerQuantityCode:'test_power_megawatt',
    energyQuantityCode:'test_power_quantity',
    fuelQuantityCode:null,
    battery:{
     maximumChargeMw:'10',
     maximumDischargeMw:'10',
     minimumStoredMwh:'0',
     maximumStoredMwh:'20',
     chargeEfficiency:'0.95',
     dischargeEfficiency:'0.95',
     meterBoundary:'grid_side_ac',
     lossPolicy:'zero_auxiliary_and_self_discharge',
     capacityPolicy:'fixed',
     simultaneousPolicy:'prohibited',
     chargingOrigin:'grid',
     throughputPolicy:'grid_charge_plus_discharge',
     maximumThroughputMwh:'40',
    },
    thermal:null,
    solar:null,
    implementation:'structured_power_facility_v1',
   },
  },
 });

 const workspaceCtx={snapshotId,convention:'trading_workspace_v1',knowledgeMode:'current',contextId:null};
 await postJson(evaluate,'volatility-marks/record',{
  context:workspaceCtx,
  operationId:await evaluate('crypto.randomUUID()'),
  definitionRevisionId,
  curve:'local_power_all_in',
  reason:'Synthetic Jan 2021 power volatility mark for battery extrinsic valuation',
  marks:[{month:'2021-01',expectedRevision:0,volatility:'0.65'}],
 });

 // 2. Trader books the 24h floating-power battery right and opens Blotter.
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
  reason:'Synthetic 24h 10 MW / 20 MWh grid-scale battery storage right',
  convention:tradeCatalog.convention,
  plan:{
   snapshotId,
   facilityId,
   facilityVersion:1,
   grid:{operatingDate:'2021-01-10',firstInterval:1},
   batteryState:{
    at:'2021-01-10T00:00:00Z',
    storedMwh:'10',
    cumulativeGridThroughputMwh:'0',
    terminalMinimumMwh:'5',
    terminalMaximumMwh:'15',
   },
   batteryDispatch:Array.from({length:24},()=>({
    chargeMw:'0',
    dischargeMw:'0',
    availablePowerFraction:'1',
   })),
   thermalState:null,
   thermalDispatch:[],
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
    chargingPrice:{
     mode:'selected_contract_flat_v1',
     quoteCode:powerQuote.code,
     fixedPrice:null,
     curveCode:'local_power_all_in',
     contractId:janPowerContract,
    },
    fuelPrice:null,
    fuelQuantityBasis:null,
    accessQuoteCode:rightQuote?rightQuote.code:null,
    accessPrice:rightQuote?'100':null,
    accessFeeBasis:rightQuote?'preview_horizon_once_v1':null,
    variablePrice:'0.5',
    variableQuantityBasis:'grid_charge_plus_discharge',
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
export async function runBatteryExtrinsicFlow(browser,{tradeId,rowKey},step=async()=>{}){
 const {evaluate,wait,click,set,check,idle}=browser;
 const rowSelector=`#desk-positions [data-row-key=${q(rowKey)}]`;

 await check(
  'booked battery storage right starts on static supplied-plan valuation without a fabricated stochastic policy',
  `(()=>{const r=document.querySelector(${q(rowSelector)});return !!r&&r.innerText.includes('RIGHT')&&!r.innerText.includes('Battery extrinsic PV');})()`,
  `document.querySelector(${q(rowSelector)})?.innerText`,
 );
 await step('Booked synthetic 10 MW / 20 MWh battery storage right on the Blotter on its static supplied-plan baseline.','#desk-positions');

 await evaluate(`document.querySelector(${q(rowSelector+' .desk-reference')})?.click()||document.querySelector(${q(rowSelector)}).click()`);
 await wait(`!document.querySelector('#position-details').hidden&&!!document.querySelector('#battery-extrinsic-panel')&&${idle}`,30000);
 await click('#blotter-dock [data-maximize=details]',30000);
 await check(
  'extrinsic battery panel starts blank with no silent stochastic model default',
  "document.querySelector('#battery-extrinsic-model').value===''&&document.querySelector('#battery-extrinsic-evaluate').disabled&&document.querySelector('#battery-extrinsic-panel').innerText.includes('no stochastic policy recorded')",
  "({model:document.querySelector('#battery-extrinsic-model')?.value,disabled:document.querySelector('#battery-extrinsic-evaluate')?.disabled})",
 );
 await step('Open Details: no stochastic model or degradation policy is assumed until explicitly selected.','#battery-extrinsic-panel');

 // 1. Evaluate 1-Factor Arithmetic OU Lattice DP with linear cycling wear (deduct_from_pv).
 await set('#battery-extrinsic-model','battery_1f_ou_lattice_dp_v1');
 await set('#battery-extrinsic-alpha','3.5');
 await set('#battery-extrinsic-soc-levels','9');
 await set('#battery-extrinsic-throughput-levels','5');
 await set('#battery-extrinsic-deg-mode','linear_throughput_v1');
 await set('#battery-extrinsic-deg-cost','5.0');
 await set('#battery-extrinsic-deg-basis','grid_charge_plus_discharge');
 await set('#battery-extrinsic-deg-valuation','deduct_from_pv');
 await step('Configure 1-Factor arithmetic OU lattice DP with explicit SoC/throughput grids and linear cycling wear cost.','#battery-extrinsic-panel .storage-extrinsic-form');

 await click('#battery-extrinsic-evaluate',30000);
 await wait(`!document.querySelector('#battery-extrinsic-evaluate').disabled&&!document.querySelector('#battery-extrinsic-status').textContent.includes('Evaluating')&&${idle}`,60000);
 await check(
  '1F arithmetic OU lattice DP renders facility ribbon, value waterfall, KPIs, dual-track SoC/dispatch SVG, and Power Greeks',
  "(()=>{const t=document.querySelector('#battery-extrinsic-panel').innerText,lo=t.toLowerCase();return !!document.querySelector('.extrinsic-spec-ribbon')&&!!document.querySelector('.extrinsic-waterfall')&&!!document.querySelector('.battery-dispatch-svg .battery-chart-soc-line')&&document.querySelector('#battery-extrinsic-status').textContent===''&&lo.includes('total battery pv')&&lo.includes('extrinsic option value')&&t.includes('Power price sensitivities and monthly vega ladder')&&!t.includes('battery_1f_ou_lattice_dp_v1');})()",
  "({status:document.querySelector('#battery-extrinsic-status')?.textContent,text:document.querySelector('#battery-extrinsic-panel')?.innerText?.slice(0,700)})",
 );
 await step('1-Factor arithmetic OU lattice DP displays facility constraints, interactive PV waterfall and cycling wear decomposition.','.extrinsic-waterfall');

 // Pin an interval on the dual-track SVG crosshair to show the live inspection HUD.
 await evaluate("document.querySelectorAll('.battery-dispatch-svg .extrinsic-crosshair-hit')[6]?.dispatchEvent(new MouseEvent('click',{bubbles:true}))");
 await check(
  'clicking the dual-track battery chart pins the live inspection HUD with interval SoC, dispatch MW and cycling wear',
  "(()=>{const h=document.querySelector('.battery-dispatch-chart .extrinsic-hud');return !!h&&h.textContent.includes('Pinned')&&h.textContent.includes('MWh');})()",
  "document.querySelector('.battery-dispatch-chart .extrinsic-hud')?.textContent",
 );
 await step('Dual-track SoC, forward power price and charge/discharge dispatch chart with click-to-pin interval inspection HUD.','heading:Expected state of charge');

 // 2. Evaluate Rolling Intrinsic + Spread Option Basket side-by-side to populate the Session Model Comparison board!
 await set('#battery-extrinsic-model','battery_rolling_intrinsic_spread_v1');
 await set('#battery-extrinsic-spread-model','bachelier_normal_v1');
 await set('#battery-extrinsic-decay','0.08');
 await set('#battery-extrinsic-pairing','intraday_greedy_envelope_v1');
 await click('#battery-extrinsic-evaluate',30000);
 await wait(`!document.querySelector('#battery-extrinsic-evaluate').disabled&&!document.querySelector('#battery-extrinsic-status').textContent.includes('Evaluating')&&${idle}`,60000);
 await check(
  'Rolling Intrinsic + Spread Option Basket evaluates side-by-side, populates session comparison board and replicating spread basket',
  "(()=>{const cards=document.querySelectorAll('.extrinsic-compare-card').length,t=document.querySelector('#battery-extrinsic-panel').innerText;return cards===2&&document.querySelector('#battery-extrinsic-status').textContent===''&&t.includes('Spread option replicating basket')&&t.includes('Rolling intrinsic + spread option basket')&&!t.includes('battery_rolling_intrinsic_spread_v1');})()",
  "({cards:document.querySelectorAll('.extrinsic-compare-card').length,status:document.querySelector('#battery-extrinsic-status')?.textContent})",
 );
 await step('Session model comparison board compares 1-Factor OU Lattice DP and Rolling Intrinsic + Spread Basket side by side.','.extrinsic-compare-board');
 await step('Rolling Intrinsic exposes the capacity-conserving spread option replicating basket and deterministic Power Greeks.','heading:Spread option replicating basket');

 // 3. Record 1-Factor arithmetic OU lattice DP as active valuation policy Revision 1.
 await set('#battery-extrinsic-model','battery_1f_ou_lattice_dp_v1');
 await set('#battery-extrinsic-alpha','3.5');
 await set('#battery-extrinsic-soc-levels','9');
 await set('#battery-extrinsic-throughput-levels','5');
 await set('#battery-extrinsic-deg-mode','linear_throughput_v1');
 await set('#battery-extrinsic-deg-cost','5.0');
 await set('#battery-extrinsic-deg-basis','grid_charge_plus_discharge');
 await set('#battery-extrinsic-deg-valuation','deduct_from_pv');
 await set('#battery-extrinsic-reason','Adopt 1F arithmetic OU lattice DP with 5.00/MWh cycling wear');
 await click('#battery-extrinsic-record',30000);
 await wait(`document.querySelector('.storage-extrinsic-active')?.innerText.includes('Revision 1')&&document.querySelector('#battery-extrinsic-history')?.innerText.includes('Adopt 1F arithmetic OU lattice DP')&&${idle}`,60000);
 await check(
  'recording battery policy updates Revision 1, populates history and keeps raw UUIDs collapsed',
  `(()=>{const p=document.querySelector('#battery-extrinsic-panel');return p.innerText.includes('Revision 1')&&document.querySelector('#battery-extrinsic-history').innerText.includes('Adopt 1F arithmetic OU lattice DP')&&!p.innerText.includes(${q(tradeId)});})()`,
  "({active:document.querySelector('.storage-extrinsic-active')?.innerText,history:document.querySelector('#battery-extrinsic-history')?.innerText})",
 );
 await step('Record valuation policy Revision 1: history preserves model, cycling wear terms, display-zone instant and reason.','heading:Valuation policy history');

 // 4. Expand Audit & technical details disclosure.
 await evaluate("document.querySelector('.storage-extrinsic-audit').open=true");
 await check(
  'Audit and technical details disclose exact rationals, solver work and verbatim trade and policy IDs',
  `(()=>{const t=document.querySelector('.storage-extrinsic-audit').innerText;return t.includes(${q(tradeId)})&&t.includes('battery_1f_ou_lattice_dp_v1')&&t.includes('Exact extrinsic PV')&&t.includes('24 intervals');})()`,
  "document.querySelector('.storage-extrinsic-audit')?.innerText",
 );
 await step('Audit and technical details disclose exact rationals, solver work counters and immutable identifiers.','.storage-extrinsic-audit');

 // 5. Restore Blotter layout and verify live Battery extrinsic PV on the saved contract row and Summary strip.
 await click('#blotter-dock [data-maximize=details]',30000);
 await wait(`document.querySelector(${q(rowSelector)})?.innerText.includes('Battery extrinsic PV')&&${idle}`,30000);
 await check(
  'Blotter refreshes to live Battery extrinsic PV isolated from supplied-plan and thermal tolling measures',
  `(()=>{const r=document.querySelector(${q(rowSelector)}),b=document.querySelector('#blotter-dock')?.innerText||'';return !!r&&r.innerText.includes('Extrinsic model')&&r.innerText.includes('Battery extrinsic PV')&&b.includes('Battery extrinsic PV');})()`,
  `({row:document.querySelector(${q(rowSelector)})?.innerText,summary:document.querySelector('#blotter-dock')?.innerText?.slice(0,400)})`,
 );
 await step('The Blotter refreshes to show live Battery extrinsic PV isolated on its own valuation measure.','#desk-positions');
}
