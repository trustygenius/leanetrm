import test from 'node:test';
import assert from 'node:assert/strict';
import {browserAvailable,browserTestTimeout,withBrowserPage} from './browser-page.mjs';

const catalogFixture={
 convention:'contract_lot_execution_pnl_v2',
 valuationAtUtc:'2020-12-18T16:00:00.000000Z',
 knowledgeCutoffUtc:'2020-12-18T16:00:00.000000Z',
 working:true,
 totalFuturesPositions:3,
 valuedFuturesPositions:2,
 unvaluedFuturesPositions:1,
 books:[
  {id:'book-a',name:'Book A',portfolioId:'pf-1',portfolioName:'Gas Desk',futuresCount:2},
  {id:'book-b',name:'Book B',portfolioId:'pf-1',portfolioName:'Gas Desk',futuresCount:1}
 ],
 portfolios:[
  {id:'pf-1',name:'Gas Desk',bookCount:2,futuresCount:3}
 ],
 methodologies:[
  {id:'NativeScenarioScan',label:'Futures Scenario Scan (PV)',methodFamily:'InternalScenarioScan',methodVersion:'native_scenario_scan_v1',resultKind:'InternalEstimate',requiresExternalEntitlement:false,summary:'Reprices booked futures positions under explicit up and down parallel price shocks.'},
  {id:'LocalSpanRiskArray',label:'16-Scenario SPAN Risk Array (Clean-Room)',methodFamily:'CmeSpanLegacy',methodVersion:'span_clean_room_v1',resultKind:'InternalEstimate',requiresExternalEntitlement:false,summary:'Evaluates booked futures through a clean-room 16-scenario SPAN risk array.'},
  {id:'BcbsIoscoSchedule',label:'BCBS-IOSCO Standardized Schedule (NGR)',methodFamily:'BilateralStandardizedSchedule',methodVersion:'bcbs_iosco_schedule_v1',resultKind:'InternalEstimate',requiresExternalEntitlement:false,summary:'Computes directional Gross Initial Margin and Net-to-Gross adjusted Net Initial Margin from exact booked contract notionals.'}
 ]
};

const evaluateFixture=(methodology='NativeScenarioScan')=>({
 methodology,
 adapterId:methodology==='NativeScenarioScan'?'native_futures_pv_scenario_scan':methodology==='LocalSpanRiskArray'?'span_clean_room_local':'bilateral_standardized_schedule',
 methodFamily:methodology==='NativeScenarioScan'?'InternalScenarioScan':methodology==='LocalSpanRiskArray'?'CmeSpanLegacy':'BilateralStandardizedSchedule',
 methodVersion:methodology==='NativeScenarioScan'?'native_scenario_scan_v1':methodology==='LocalSpanRiskArray'?'span_clean_room_v1':'bcbs_iosco_schedule_v1',
 softwareVersion:'openetrm_margin_1.0',
 parameterSetVersion:'native_scan_shock_0.10',
 resultKind:'InternalEstimate',
 isOfficialClearingStatement:false,
 grossPositionMargined:false,
 valuationAtUtc:'2020-12-18T16:00:00.000000Z',
 knowledgeCutoffUtc:'2020-12-18T16:00:00.000000Z',
 provenanceNotice:'Internal analytical estimate computed from your booked futures positions. Not an official exchange or clearing-house margin call.',
 currencySummaries:[
  {
   currencyCode:'usd',currencyDisplayCode:'USD',
   portfolioInitialMargin:'19650.00',maintenanceMargin:methodology==='BcbsIoscoSchedule'?null:'17685.00',
   standaloneImSum:'24000.00',nettingBenefit:'4350.00',
   portfolioBasePv:methodology==='BcbsIoscoSchedule'?null:'0',portfolioDownPv:methodology==='BcbsIoscoSchedule'?null:'-19650.00',portfolioUpPv:methodology==='BcbsIoscoSchedule'?null:'19650.00',
   totalExecutionPnl:'2500.00',worstScenario:methodology==='BcbsIoscoSchedule'?'Schedule_Posted':'DownShock',
   contractCount:2,tradePositionCount:2,
   inputSha256:'a'.repeat(64),outputSha256:'b'.repeat(64)
  },
  {
   currencyCode:'eur',currencyDisplayCode:'EUR',
   portfolioInitialMargin:'5000.00',maintenanceMargin:null,
   standaloneImSum:'5000.00',nettingBenefit:'0',
   portfolioBasePv:methodology==='BcbsIoscoSchedule'?null:'0',portfolioDownPv:methodology==='BcbsIoscoSchedule'?null:'-5000.00',portfolioUpPv:methodology==='BcbsIoscoSchedule'?null:'5000.00',
   totalExecutionPnl:'120.00',worstScenario:methodology==='BcbsIoscoSchedule'?'Schedule_Posted':'UpShock',
   contractCount:1,tradePositionCount:1,
   inputSha256:'c'.repeat(64),outputSha256:'d'.repeat(64)
  }
 ],
 contracts:[
  {
   contractKey:'NYMEX/NG/test_gas_202101/2021-01/future',exchangeCode:'NYMEX',productCode:'NG',futuresSeriesCode:'test_gas_202101',
   commodityCode:'natural_gas',curveCode:'future',maturityPeriod:'2021-01',currencyCode:'usd',currencyDisplayCode:'USD',
   bookNames:'Book A',longLots:'10',shortLots:'4',netLots:'6',markPrice:'3.275',shockSize:methodology==='BcbsIoscoSchedule'?'0.15':'0.3275',
   basePv:methodology==='BcbsIoscoSchedule'?null:'0',downShockPv:methodology==='BcbsIoscoSchedule'?null:'-19650.00',upShockPv:methodology==='BcbsIoscoSchedule'?null:'19650.00',
   standaloneIm:'19650.00',portfolioContribution:'19650.00',
   executionPnl:'2500.00',grossNotional:'196500.00',positionCount:1
  },
  {
   contractKey:'NYMEX/NG/test_gas_202102/2021-02/future',exchangeCode:'NYMEX',productCode:'NG',futuresSeriesCode:'test_gas_202102',
   commodityCode:'natural_gas',curveCode:'future',maturityPeriod:'2021-02',currencyCode:'usd',currencyDisplayCode:'USD',
   bookNames:'Book B',longLots:'0',shortLots:'2',netLots:'-2',markPrice:'2.175',shockSize:methodology==='BcbsIoscoSchedule'?'0.15':'0.2175',
   basePv:methodology==='BcbsIoscoSchedule'?null:'0',downShockPv:methodology==='BcbsIoscoSchedule'?null:'4350.00',upShockPv:methodology==='BcbsIoscoSchedule'?null:'-4350.00',
   standaloneIm:'4350.00',portfolioContribution:'-4350.00',
   executionPnl:'0',grossNotional:'43500.00',positionCount:1
  },
  {
   contractKey:'EEX/DE_BASE/de_base_202101/2021-01/eu_power',exchangeCode:'EEX',productCode:'DE_BASE',futuresSeriesCode:'de_base_202101',
   commodityCode:'power',curveCode:'eu_power',maturityPeriod:'2021-01',currencyCode:'eur',currencyDisplayCode:'EUR',
   bookNames:'Book B',longLots:'0',shortLots:'1',netLots:'-1',markPrice:'50.00',shockSize:methodology==='BcbsIoscoSchedule'?'0.15':'5.00',
   basePv:methodology==='BcbsIoscoSchedule'?null:'0',downShockPv:methodology==='BcbsIoscoSchedule'?null:'5000.00',upShockPv:methodology==='BcbsIoscoSchedule'?null:'-5000.00',
   standaloneIm:'5000.00',portfolioContribution:'5000.00',
   executionPnl:'120.00',grossNotional:'50000.00',positionCount:1
  }
 ],
 components:[
  {currencyCode:'usd',currencyDisplayCode:'USD',component:'InitialMargin',groupCode:'PORTFOLIO',amount:'19650.00',explanation:'Worst parallel scenario loss across visible USD futures.'},
  {currencyCode:'usd',currencyDisplayCode:'USD',component:'MaintenanceMargin',groupCode:'PORTFOLIO',amount:'17685.00',explanation:'Explicit 0.90 maintenance ratio applied to Initial Margin.'},
  {currencyCode:'eur',currencyDisplayCode:'EUR',component:'InitialMargin',groupCode:'PORTFOLIO',amount:'5000.00',explanation:'Worst parallel scenario loss across visible EUR futures.'}
 ],
 excludedPositions:[
  {tradeId:'11111111-2222-3333-4444-555555555555',bindingId:'b-excluded-1',tradeReference:'FUT-2020-001',bookName:'Book B',exchangeCode:'NYMEX',productCode:'NG',futuresSeriesCode:'test_gas_202103',curveCode:'future',signedLots:'3',reason:'missing_direct_observation'}
 ]
});

const settle=()=>new Promise(r=>setTimeout(r,50));
const page='<link rel="stylesheet" href="/vendor/tabulator.css"><link rel="stylesheet" href="/app.css"><main id="host"></main>';
async function waitFor(evaluate,expression){for(let i=0;i<100;i++){if(await evaluate(expression))return;await settle();}throw Error('Timed out waiting for '+expression);}

test('margin workbench validates explicit parameters, evaluates all 3 methodologies, renders KPI cards, ECharts canvases, Tabulator grids, multi-currency switcher, live user-timezone timestamps, human labels, and resets cleanly',{skip:!browserAvailable,timeout:browserTestTimeout},()=>withBrowserPage(page,async evaluate=>{
 await evaluate(`(async()=>{
  const {setupMarginWorkbench}=await import('/margin-workbench.js');
  window.calls=[];window.pageErrors=[];window.zone='UTC';
  window.addEventListener('error',e=>{if(!/ResizeObserver loop/.test(e.message))pageErrors.push(e.message);});
  window.api=async(path,body)=>{
   calls.push({path,body:body===undefined?null:structuredClone(body)});
   if(path==='margin/catalog')return structuredClone(${JSON.stringify(catalogFixture)});
   if(path==='margin/evaluate'){
    const m=body.methodology;
    const fixtures={
     NativeScenarioScan:${JSON.stringify(evaluateFixture('NativeScenarioScan'))},
     LocalSpanRiskArray:${JSON.stringify(evaluateFixture('LocalSpanRiskArray'))},
     BcbsIoscoSchedule:${JSON.stringify(evaluateFixture('BcbsIoscoSchedule'))}
    };
    return structuredClone(fixtures[m]);
   }
   throw Error('Unexpected API call: '+path);
  };
  window.view=setupMarginWorkbench(document.querySelector('#host'),{
   api,
   context:()=>({snapshotId:'snap-1',convention:'contract_lot_execution_pnl_v2',knowledgeMode:'current',contextId:null}),
   zone:()=>window.zone,
   busy:()=>false
  });
  await window.view.load();
 })()`);
 await waitFor(evaluate,"!!document.querySelector('[data-margin=\"evaluate-submit\"]')");
 assert.match(await evaluate("document.querySelector('[data-margin=\"provenance\"]').textContent"),/INTERNAL ESTIMATE/);
 assert.match(await evaluate("document.querySelector('[data-margin=\"provenance\"]').textContent"),/2 valued \/ 3 total/);
 assert.match(await evaluate("document.querySelector('[data-margin=\"provenance\"]').textContent"),/Dec 18, 2020, 4:00 PM UTC/);
 assert.doesNotMatch(await evaluate("document.querySelector('[data-margin=\"provenance\"]').textContent"),/RiskEngine/);

 // Blank and leading-dot shock fractions must be refused without sending API call (zero silent defaults, exact decimal parity).
 await evaluate(`(()=>{
  const el=document.querySelector('[data-margin="param-shock"]');
  el.value='';el.dispatchEvent(new Event('input',{bubbles:true}));
  document.querySelector('[data-margin="evaluate-submit"]').click();
 })()`);
 await settle();
 assert.equal(await evaluate("calls.some(c=>c.path==='margin/evaluate')"),false);
 assert.match(await evaluate("document.querySelector('[data-margin=\"message\"]').textContent"),/positive price shock fraction/);

 await evaluate(`(()=>{
  const el=document.querySelector('[data-margin="param-shock"]');
  el.value='.10';el.dispatchEvent(new Event('input',{bubbles:true}));
  document.querySelector('[data-margin="evaluate-submit"]').click();
 })()`);
 await settle();
 assert.equal(await evaluate("calls.some(c=>c.path==='margin/evaluate')"),false);

 // Run NativeScenarioScan with explicit 0.10 shock & 0.90 maintenance ratio on Book A.
 await evaluate(`(()=>{
  const set=(sel,val)=>{const el=document.querySelector(sel);el.value=val;el.dispatchEvent(new Event('input',{bubbles:true}));el.dispatchEvent(new Event('change',{bubbles:true}));};
  set('[data-margin="scope"]','book:book-a');
  set('[data-margin="param-shock"]','0.10');
  set('[data-margin="param-maint-ratio"]','0.90');
  document.querySelector('[data-margin="evaluate-submit"]').click();
 })()`);
 await waitFor(evaluate,"!!document.querySelector('[data-margin=\"chart-scenarios\"] canvas')&&!!document.querySelector('[data-margin=\"chart-attribution\"] canvas')");
 const evalCall=await evaluate("calls.find(c=>c.path==='margin/evaluate')");
 assert.equal(evalCall.body.methodology,'NativeScenarioScan');
 assert.deepEqual(evalCall.body.bookIds,['book-a']);
 assert.equal(evalCall.body.shockFraction,'0.10');
 assert.equal(evalCall.body.maintenanceRatio,'0.90');

 // Verify KPI cards, humanized contract detail, component breakdown, excluded table (with tradeReference & plain reason), and collapsed audit details.
 assert.equal(await evaluate("document.querySelector('[data-margin-kpi=\"portfolio-im\"] strong').textContent"),'19650.00 USD');
 assert.equal(await evaluate("document.querySelector('[data-margin-kpi=\"maintenance-im\"] strong').textContent"),'17685.00 USD');
 assert.equal(await evaluate("document.querySelector('[data-margin-kpi=\"netting-benefit\"] strong').textContent"),'4350.00 USD');
 assert.match(await evaluate("document.querySelector('[data-margin=\"contract-detail\"]').textContent"),/NYMEX NG · 2021-01/);
 const compText=await evaluate("document.querySelector('[data-margin-table=\"components\"]').textContent");
 assert.match(compText,/Initial margin/);
 assert.match(compText,/Portfolio/);
 assert.doesNotMatch(compText,/InitialMargin|PORTFOLIO/);
 const exclText=await evaluate("document.querySelector('[data-margin-table=\"excluded\"]').textContent");
 assert.match(exclText,/Missing market price at this close/);
 assert.match(exclText,/FUT-2020-001/);
 assert.doesNotMatch(exclText,/missing_direct_observation|11111111-2222-3333-4444-555555555555/);
 const auditState=await evaluate("({open:document.querySelector('[data-margin=\"audit\"] details.audit-details')?.open,primary:[...document.querySelector('[data-margin=\"audit\"]').children].filter(e=>e.tagName!=='DETAILS').map(e=>e.textContent).join(' '),details:document.querySelector('[data-margin=\"audit\"] details.audit-details')?.textContent??''})");
 assert.equal(auditState.open,false);
 assert.match(auditState.primary,/Official clearing call: No/);
 assert.match(auditState.primary,/Valuation timeDec 18, 2020, 4:00 PM UTC/);
 assert.doesNotMatch(auditState.primary,/Valuation UTC|Knowledge cutoff UTC|aaaaaaaaaaaaaaaa/);
 assert.match(auditState.details,/aaaaaaaaaaaaaaaa/);

 // Profile timezone switch redraws provenance and audit timestamps cleanly into America/Chicago.
 await evaluate("window.zone='America/Chicago';window.view.refresh();");
 await waitFor(evaluate,"document.querySelector('[data-margin=\"provenance\"]').textContent.includes('10:00 AM CST')");
 assert.match(await evaluate("document.querySelector('[data-margin=\"audit\"]').textContent"),/Dec 18, 2020, 10:00 AM CST/);

 // Switch currency tab to EUR -> updates KPI card to 5000.00 EUR without mixing currencies.
 await evaluate("document.querySelectorAll('[data-margin=\"currency-tabs\"] button')[1].click()");
 await waitFor(evaluate,"document.querySelector('[data-margin-kpi=\"portfolio-im\"] strong').textContent==='5000.00 EUR'");

 // Switch to LocalSpanRiskArray & submit -> passes explicit SPAN fields.
 await evaluate(`(()=>{
  const sel=document.querySelector('[data-margin="methodology"]');
  sel.value='LocalSpanRiskArray';sel.dispatchEvent(new Event('change',{bubbles:true}));
  document.querySelector('[data-margin="evaluate-submit"]').click();
 })()`);
 await waitFor(evaluate,"calls.filter(c=>c.path==='margin/evaluate').length===2");
 const spanCall=await evaluate("calls.filter(c=>c.path==='margin/evaluate')[1]");
 assert.equal(spanCall.body.methodology,'LocalSpanRiskArray');
 assert.equal(spanCall.body.priceScanFraction,'0.10');
 assert.equal(spanCall.body.extremeMoveMultiplier,'3.0');
 assert.equal(spanCall.body.initialToMaintenanceRatio,'1.10');

 // Switch to BcbsIoscoSchedule & submit -> passes explicit direction, add-on rate, NGR and renders Gross IM / Net IM (NGR) columns (not Down PV/Up PV).
 await evaluate(`(()=>{
  const sel=document.querySelector('[data-margin="methodology"]');
  sel.value='BcbsIoscoSchedule';sel.dispatchEvent(new Event('change',{bubbles:true}));
  document.querySelector('[data-margin="evaluate-submit"]').click();
 })()`);
 await waitFor(evaluate,"calls.filter(c=>c.path==='margin/evaluate').length===3");
 const schedCall=await evaluate("calls.filter(c=>c.path==='margin/evaluate')[2]");
 assert.equal(schedCall.body.methodology,'BcbsIoscoSchedule');
 assert.equal(schedCall.body.direction,'Posted');
 assert.equal(schedCall.body.commodityAddOnRate,'0.15');
 assert.equal(schedCall.body.netToGrossRatio,'0.60');
 await waitFor(evaluate,"document.querySelector('[data-margin-table=\"contracts\"]').textContent.includes('Net IM (NGR)')");
 assert.equal(await evaluate("document.querySelector('[data-margin-table=\"contracts\"]').textContent.includes('Down PV')"),false);

 // Calling leave() disposes active charts without wiping configuration, then reset() clears all results cleanly.
 await evaluate("window.view.leave()");
 assert.equal(await evaluate("document.querySelectorAll('[data-margin=\"charts\"] canvas').length"),0);
 await evaluate("window.view.reset()");
 assert.equal(await evaluate("document.querySelector('[data-margin=\"results\"]').children.length"),0);
 assert.deepEqual(await evaluate('pageErrors'),[]);
}));
