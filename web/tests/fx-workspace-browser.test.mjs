import test from 'node:test';
import assert from 'node:assert/strict';
import {browserAvailable,browserTestTimeout,withBrowserPage} from './browser-page.mjs';

async function waitFor(evaluate,expr,timeoutMs=10000){
 const until=Date.now()+timeoutMs;
 while(Date.now()<until){
  if(await evaluate(expr))return;
  await new Promise(r=>setTimeout(r,25));
 }
 throw Error(`Timed out waiting for: ${expr}`);
}

const refRev={catalogId:'10000000-0000-4000-8000-000000000001',revisionId:'10000000-0000-4000-8000-000000000002'};
const defRev={catalogId:'20000000-0000-4000-8000-000000000001',revisionId:'20000000-0000-4000-8000-000000000002'};

const fxWorkspaceFixture=()=>({
 context:{effectiveOn:'2026-11-05',knownAt:'2026-11-05T18:00:00Z',knowledgeMode:'current',contextId:'30000000-0000-4000-8000-000000000001'},
 referenceRevision:refRev,
 definitionRevision:defRev,
 currencies:[
  {code:'usd',displayCode:'USD',name:'US Dollar',minorUnits:2,reference:{code:'usd',revision:refRev}},
  {code:'eur',displayCode:'EUR',name:'Euro',minorUnits:2,reference:{code:'eur',revision:refRev}},
  {code:'cad',displayCode:'CAD',name:'Canadian Dollar',minorUnits:2,reference:{code:'cad',revision:refRev}},
  {code:'gbp',displayCode:'GBP',name:'Pound Sterling',minorUnits:2,reference:{code:'gbp',revision:refRev}},
 ],
 quantities:[
  {code:'gas_gj',commodity:'natural_gas',unitCode:'gj',unitSymbol:'GJ',dimension:'energy',name:'Gigajoule'},
  {code:'gas_mmbtu',commodity:'natural_gas',unitCode:'mmbtu',unitSymbol:'MMBtu',dimension:'energy',name:'MMBtu'},
 ],
 rateCurves:[
  {definitionRevisionId:defRev.revisionId,code:'usd_ois',currencyCode:'usd',currencyLabel:'USD',interpolationPolicy:'log_discount_geometric_root_to_even_18_v1'},
  {definitionRevisionId:defRev.revisionId,code:'eur_ois',currencyCode:'eur',currencyLabel:'EUR',interpolationPolicy:'log_discount_geometric_root_to_even_18_v1'},
 ],
 fxTables:[{
  tableId:'40000000-0000-4000-8000-000000000001',
  id:'40000000-0000-4000-8000-000000000011',
  code:'desk_fx_eod',
  name:'Desk FX EOD',
  revision:1,
  previousId:null,
  referenceCatalogId:refRev.catalogId,
  referenceRevisionId:refRev.revisionId,
  spotDate:'2026-11-05',
  interpolationPolicy:'fx_table_linear_days_v1',
  extrapolationPolicy:'none',
  effectiveAt:'2026-11-05T16:00:00Z',
  knownAt:'2026-11-05T16:05:00Z',
  reason:'Synthetic EOD FX table',
  entries:[
   {baseCurrency:'eur',quoteCurrency:'usd',valueDate:'2026-11-05',rate:'1.1',isSpot:true},
   {baseCurrency:'usd',quoteCurrency:'cad',valueDate:'2026-11-05',rate:'1.38',isSpot:true},
   {baseCurrency:'gbp',quoteCurrency:'usd',valueDate:'2026-11-05',rate:'1.25',isSpot:true},
  ],
 }],
 fxCurves:[{
  definitionRevisionId:defRev.revisionId,code:'eur_usd_cip',referenceCatalogId:refRev.catalogId,referenceRevisionId:refRev.revisionId,
  baseCurrency:'eur',quoteCurrency:'usd',spotSeriesId:'50000000-0000-4000-8000-000000000001',sourceCode:'synthetic_fx',
  sourceClockCode:'london_fx',
  baseRateCurveCode:'eur_ois',quoteRateCurveCode:'usd_ois',spotLag:2,anchorTime:'16:00:00',releaseTime:'16:05:00',settlementTime:'16:00:00',
  fixings:[{observationId:'60000000-0000-4000-8000-000000000001',firstObservationId:'60000000-0000-4000-8000-000000000001',correctsObservationId:null,anchorAt:'2026-11-05T16:00:00Z',publishedAt:'2026-11-05T16:05:00Z',knownAt:'2026-11-05T16:05:01Z',value:'1.1',sourceEventId:'wmr-2026-11-05',sourceRevisionId:'1'}],
 }],
 currencyDiscountDefaults:[{
  id:'70000000-0000-4000-8000-000000000001',definitionRevisionId:defRev.revisionId,referenceCatalogId:refRev.catalogId,referenceRevisionId:refRev.revisionId,
  currencyCode:'usd',curveCode:'usd_ois',effectiveAt:'2026-11-05T00:00:00Z',knownAt:'2026-11-05T00:01:00Z',publicationOrder:1,active:true,status:'active',
 }],
 policies:{
  numerical:'fx_reporting_exact_rational_4096_v1',currentPv:'fx_declared_current_pv_v1',
  interpolation:[{id:'fx_table_linear_days_v1',label:'Linear calendar-day interpolation'},{id:'fx_table_exact_pillar_only_v1',label:'Exact pillar dates only'},{id:'fx_table_spot_only_v1',label:'Spot rate only'}],
  extrapolation:[{id:'none',label:'Refuse dates outside pillars (no extrapolation)'},{id:'flat_nearest_pillar_v1',label:'Flat nearest pillar'}],
  bumpConventions:[{id:'fx_bump_absolute_v1',label:'Absolute rate bump (symmetric central)'}],
 },
 permissions:{canWriteTables:true,canImportFixings:true,canSealDefaults:true},
});

test('FX workspace renders human labels, backend CSV save, triangulation path choice, and dated cash separation',{skip:!browserAvailable,timeout:browserTestTimeout},()=>withBrowserPage('<div id="host"></div>',async evaluate=>{
 await evaluate(`(async()=>{
  const {setupFxWorkspace}=await import('/fx-workspace.js');
  const host=document.querySelector('#host');
  const calls=[];window.__calls=calls;
  const ws=${JSON.stringify(fxWorkspaceFixture())};
  const api=async(path,body)=>{
   calls.push({path,body});
   if(path.startsWith('fx/workspace'))return structuredClone(ws);
   if(path==='time/inspect')return{candidates:[{instant:'2026-11-05T16:00:00Z',offset:'-05:00'}]};
   if(path==='fx/tables/paths'){
    return{
     tableId:body.tableId,revision:body.revision,reportingCurrency:body.reportingCurrency,
     pathsByCurrency:(body.sourceCurrencies||[]).map(c=>({
      currencyCode:c,
      suggestedPaths:c==='eur'
       ?[{legs:[{baseCurrency:'eur',quoteCurrency:'usd',inverse:false}]}]
       :[{legs:[{baseCurrency:'gbp',quoteCurrency:'usd',inverse:false},{baseCurrency:'eur',quoteCurrency:'usd',inverse:true}]}],
     })),
    };
   }
   if(path==='fx/tables/convert'){
    if(!body.legs){
     return{status:'path_selection_required',sourceCurrency:'gbp',targetCurrency:'eur',valueDate:'2026-11-05',
      suggestedPaths:[{legs:[{baseCurrency:'gbp',quoteCurrency:'usd',inverse:false},{baseCurrency:'eur',quoteCurrency:'usd',inverse:true}]}]};
    }
    return{status:'converted',mode:'money',sourceAmount:'100',sourceCurrency:'gbp',targetAmount:'113.636363636363636364',targetCurrency:'eur',valueDate:'2026-11-05',factorDecimal:'1.136363636363636364',
     legs:[{baseCurrency:'gbp',quoteCurrency:'usd',inverse:false,rateDecimal:'1.25'},{baseCurrency:'eur',quoteCurrency:'usd',inverse:true,rateDecimal:'1.1'}]};
   }
   if(path==='fx/tables/save')return{tableId:'40000000-0000-4000-8000-000000000099',revision:1,changed:true};
   if(path==='fx/dated-cash')return{code:'desk_fx_eod',revision:1,spotDate:'2026-11-05',reportingCurrency:'usd',numericalPolicy:'fx_reporting_exact_rational_4096_v1',
    totalError:null,totalForwardNominal:'1130',totalSpotCurrent:'1100',
    items:[{id:'Cash-1',paymentDate:'2026-12-05',nativeAmount:'1000',nativeCurrency:'eur',forwardNominalAmount:'1130',spotCurrentAmount:'1100',reportingCurrency:'usd',forwardRate:'1.13',spotRate:'1.1',unavailableReason:null}]};
   return {};
  };
  const ui=setupFxWorkspace(host,{api,zone:()=>'America/New_York',busy:()=>false,act:async fn=>{await fn();},snapshotId:()=>null});
  await ui.load();
 })()`);

 await waitFor(evaluate,"document.body.textContent.includes('Desk FX EOD')");
 const text=await evaluate('document.body.textContent');
 assert.match(text,/EUR\/USD/);
 assert.match(text,/USD\/CAD/);
 assert.doesNotMatch(text,/2026-11-05T16:00:00Z/,'timestamps must render in user timezone, not raw UTC ISO');

 // Verify Curves tab renders sourceClockCode in plain domain language
 await evaluate(`document.querySelector('[data-fx-tab="curves"]').click()`);
 await waitFor(evaluate,"document.body.textContent.includes('London FX')");
 await evaluate(`document.querySelector('[data-fx-tab="tables"]').click()`);
 await waitFor(evaluate,"!!document.querySelector('[data-fx=\"convert-run\"]')");

 // Verify explicit triangulation path picker (no silent choice)
 await evaluate(`(()=>{
  document.querySelector('[data-fx="convert-src-ccy"]').value='gbp';
  document.querySelector('[data-fx="convert-dst-ccy"]').value='eur';
  document.querySelector('[data-fx="convert-value"]').value='100';
  document.querySelector('[data-fx="convert-run"]').click();
 })()`);
 await waitFor(evaluate,"document.querySelector('[data-fx=\"convert-output\"]').textContent.includes('Multiple triangulation paths')");
 await evaluate(`document.querySelector('[data-fx="convert-output"] button').click()`);
 await waitFor(evaluate,"document.querySelector('[data-fx=\"convert-output\"]').textContent.includes('113.636363636363636364 EUR')");

 // Verify CSV upload posts raw CSV text to backend
 await evaluate(`(()=>{
  const mode=document.querySelector('[data-fx="table-entry-mode"]');
  mode.value='csv';mode.dispatchEvent(new Event('change'));
  document.querySelector('[data-fx="table-code"]').value='csv_fx';
  document.querySelector('[data-fx="table-name"]').value='CSV Desk FX';
  document.querySelector('[data-fx="table-reason"]').value='Uploaded desk table';
  const eff=document.querySelector('[data-fx="table-effective"]');
  eff.value='2026-11-05T11:00:00';eff.dispatchEvent(new Event('change'));
  document.querySelector('[data-fx="table-csv"]').value='pair,value_date,rate,is_spot\\nUSD/CAD,2026-11-05,1.38,spot';
  document.querySelector('[data-fx="table-save"]').click();
 })()`);
 await waitFor(evaluate,"window.__calls.some(c=>c.path==='fx/tables/save')");
 const saveCall=await evaluate("window.__calls.find(c=>c.path==='fx/tables/save')");
 assert.equal(saveCall.body.code,'csv_fx');
 assert.match(saveCall.body.csv,/USD\/CAD/);
 assert.deepEqual(saveCall.body.entries,[]);

 // Verify Dated Cash FX tab queries backend fx/tables/paths and separates forward nominal from spot current
 await evaluate(`document.querySelector('[data-fx-tab="dated-cash"]').click()`);
 await waitFor(evaluate,"!!document.querySelector('[data-fx=\"cash-run\"]')");
 await evaluate(`(()=>{
  document.querySelector('.fx-rate-row input[inputmode="decimal"]').value='1000';
  document.querySelector('[data-fx="cash-run"]').click();
 })()`);
 await waitFor(evaluate,"document.querySelector('[data-fx=\"cash-output\"]').textContent.includes('Forward nominal total: 1130 USD')");
 const cashOut=await evaluate("document.querySelector('[data-fx=\"cash-output\"]').textContent");
 assert.match(cashOut,/Spot current total: 1100 USD/);
 const pathCall=await evaluate("window.__calls.find(c=>c.path==='fx/tables/paths')");
 assert.ok(pathCall,'Dated cash tab must query backend fx/tables/paths');
 const cashCall=await evaluate("window.__calls.find(c=>c.path==='fx/dated-cash')");
 assert.deepEqual(cashCall.body.paths[0].currency.revision,refRev);
 assert.equal(cashCall.body.paths[0].legs[0].baseCurrency,'eur');
}));

test('FX workspace reset() discards stale in-flight loads and preserves requestId across 503 retries',{skip:!browserAvailable,timeout:browserTestTimeout},()=>withBrowserPage('<div id="host"></div>',async evaluate=>{
 const result=await evaluate(`(async()=>{
  const {setupFxWorkspace}=await import('/fx-workspace.js');
  const host=document.querySelector('#host');
  const ws=${JSON.stringify(fxWorkspaceFixture())};
  let releaseFirstLoad=null;
  let saveAttempts=0;
  const saveIds=[];
  const api=async(path,body)=>{
   if(path.startsWith('fx/workspace')){
    if(!releaseFirstLoad){
     return await new Promise(res=>{releaseFirstLoad=()=>res(structuredClone(ws));});
    }
    return structuredClone(ws);
   }
   if(path==='time/inspect')return{candidates:[{instant:'2026-11-05T16:00:00Z',offset:'-05:00'}]};
   if(path==='fx/tables/save'){
    saveAttempts++;
    saveIds.push(body.requestId);
    if(saveAttempts===1){
     const err=Object.assign(Error('Transient server outcome unknown'),{status:503,code:'fx_outcome_unknown'});
     throw err;
    }
    return{tableId:'40000000-0000-4000-8000-000000000099',revision:1,changed:true};
   }
   return {};
  };
  const ui=setupFxWorkspace(host,{api,zone:()=>'America/New_York',busy:()=>false,act:async fn=>{try{await fn();}catch{}},snapshotId:()=>null});
  const pendingLoad=ui.load();
  ui.reset();
  releaseFirstLoad();
  await pendingLoad;
  const staleRendered=host.textContent.includes('Desk FX EOD');
  await ui.load();
  document.querySelector('[data-fx-tab="curves"]').click();
  ui.reset();
  await ui.load();
  const tabAfterReset=!!document.querySelector('[data-fx="table-save"]');
  const mode=document.querySelector('[data-fx="table-entry-mode"]');
  mode.value='csv';mode.dispatchEvent(new Event('change'));
  document.querySelector('[data-fx="table-code"]').value='retry_fx';
  document.querySelector('[data-fx="table-name"]').value='Retry Desk FX';
  document.querySelector('[data-fx="table-reason"]').value='Retry idempotency check';
  const eff=document.querySelector('[data-fx="table-effective"]');
  eff.value='2026-11-05T11:00:00';eff.dispatchEvent(new Event('change'));
  document.querySelector('[data-fx="table-csv"]').value='pair,value_date,rate,is_spot\\nUSD/CAD,2026-11-05,1.38,spot';
  document.querySelector('[data-fx="table-save"]').click();
  await new Promise(r=>setTimeout(r,50));
  document.querySelector('[data-fx="table-save"]').click();
  await new Promise(r=>setTimeout(r,80));
  return{staleRendered,tabAfterReset,saveAttempts,sameRequestId:saveIds.length===2&&saveIds[0]===saveIds[1]};
 })()`);
 assert.equal(result.staleRendered,false,'reset() must discard stale in-flight workspace loads');
 assert.equal(result.tabAfterReset,true,'reset() must return activeTab to tables');
 assert.equal(result.saveAttempts,2);
 assert.equal(result.sameRequestId,true,'503 fx_outcome_unknown retry must reuse the exact same D238 requestId');
}));

test('Reporting currency P&L and Risk FX Delta/Gamma render alongside native figures with human tableName',{skip:!browserAvailable,timeout:browserTestTimeout},()=>withBrowserPage('<div id="host"></div>',async evaluate=>{
 const res=await evaluate(`(async()=>{
  const {drawReport}=await import('/pnl-report.js');
  const {renderReportingCurrencyRisk}=await import('/risk-report.js');
  const host=document.querySelector('#host');
  const usd={code:'usd',revision:${JSON.stringify(refRev)}};
  const eur={code:'eur',revision:${JSON.stringify(refRev)}};
  const m=(amount,currency)=>({amount,currency});
  drawReport(host,{
   id:'r1',version:'trading_pnl_report_v2',scope:{books:[{id:'b1',name:'European Gas'}],tradeSelection:'All trades'},
   opening:{at:'2026-11-04T16:00:00Z',context:{knownAt:'2026-11-05T18:00:00Z'}},
   closing:{at:'2026-11-05T16:00:00Z',context:{knownAt:'2026-11-05T18:00:00Z'}},
   time:{mode:'one_calendar_day_model_decay_v1',status:'unavailable',totals:null,partitions:[]},
   policies:{coverage:'Greeks',timeModes:[{id:'one_calendar_day_model_decay_v1',label:'One-day decay'}]},
   factors:[],totals:[],positions:[],
   reportingCurrency:{
    currency:usd,currencyLabel:'USD',numericalPolicy:'fx_reporting_exact_rational_4096_v1',totalError:null,
    total:{openingValue:m('1000',usd),closingValue:m('1150',usd),valueMovement:m('150',usd),cash:m('25',usd),priorCash:m('0',usd),transfers:m('0',usd),economicPnl:m('175',usd)},
    commissions:{amount:null,errorCode:null,detail:null},
    commissionBridge:{policy:'fx_commission_v1',currency:usd,currencyLabel:'USD',openingComplete:true,closingComplete:true,rows:[{bookId:'b1',nativeCurrency:eur,nativeCurrencyLabel:'EUR',errorCode:null,detail:null,
     values:{openingUnpaid:m('110',usd),restatedOpeningUnpaid:m('110',usd),priorKnowledgeAdjustment:m('0',usd),periodDeterminations:m('0',usd),periodReversals:m('0',usd),periodPayments:m('0',usd),fxRemeasurement:m('5',usd),closingUnpaid:m('115',usd),openingPaid:m('0',usd),restatedOpeningPaid:m('0',usd),closingPaid:m('0',usd)}}]},
    positions:[{position:{tradeId:'t1',bindingId:'bi1',bookId:'b1'},values:{openingValue:m('1000',usd),closingValue:m('1150',usd),valueMovement:m('150',usd),cash:m('25',usd),priorCash:m('0',usd),transfers:m('0',usd),economicPnl:m('175',usd)},errorCode:null,detail:null}],
    diagnostics:[],rates:[{query:{currency:eur,currencyLabel:'EUR',at:'2026-11-05T16:00:00Z',knownAt:'2026-11-05T18:00:00Z',use:'Endpoint'},numerator:'11',denominator:'10',legs:[{kind:'fx_table',inverse:false,revision:1,baseCurrency:eur,baseCurrencyLabel:'EUR',quoteCurrency:usd,quoteCurrencyLabel:'USD'}]}],
   }
  },{instant:s=>s,currency:0,chooseCurrency:()=>{}});
  const riskSec=renderReportingCurrencyRisk({
   currency:usd,currencyLabel:'USD',tableId:'t1',tableRevision:1,tableCode:'desk_fx_eod',tableName:'Desk FX EOD',numericalPolicy:'fx_reporting_exact_rational_4096_v1',
   measures:[{measure:'swap_pv',measureLabel:'Present value',portfolioTotal:'1824.63768115942',portfolioTotalDisplay:'1,824.64',portfolioUnavailableReason:null,
    books:[{bookId:'b1',book:'European Gas',total:'1824.63768115942',display:'1,824.64',unavailableReason:null}],
    fxSensitivities:[{baseCurrency:'usd',quoteCurrency:'cad',pair:'USD/CAD',bump:'0.01',convention:'fx_bump_absolute_v1',
     portfolio:{base:'1824.64',up:'1819.42',down:'1829.93',upPnl:'-5.22',downPnl:'5.29',delta:'-525.5',gamma:'761.5',
      display:{base:'1,824.64',up:'1,819.42',down:'1,829.93',upPnl:'-5.22',downPnl:'5.29',delta:'-525.5',gamma:'761.5'}},
     books:[],unavailableReason:null}]}]
  });
  host.append(riskSec);
  const t=host.textContent;
  return {
   ok:t.includes('Reporting currency consolidation (USD)')&&t.includes('Commission FX remeasurement bridge (USD)')&&t.includes('Reporting currency risk (USD)')&&t.includes('Desk FX EOD')&&t.includes('USD/CAD')&&t.includes('761.5'),
   rawCodeLeaked:t.includes('desk_fx_eod'),
  };
 })()`);
 assert.equal(res.ok,true);
 assert.equal(res.rawCodeLeaked,false,'raw snake_case tableCode must not leak into visible Risk report text');
}));

test('Empty FX tables render explicit selector placeholders, fail closed on convert, and gate write forms on permissions',{skip:!browserAvailable,timeout:browserTestTimeout},()=>withBrowserPage('<div id="host"></div>',async evaluate=>{
 const res=await evaluate(`(async()=>{
  const {setupFxWorkspace}=await import('/fx-workspace.js');
  const host=document.querySelector('#host');
  const emptyWriter={...${JSON.stringify(fxWorkspaceFixture())},fxTables:[],fxCurves:[],currencyDiscountDefaults:[],
   permissions:{canWriteTables:true,canImportFixings:true,canSealDefaults:false}};
  const emptyReader={...emptyWriter,permissions:{canWriteTables:false,canImportFixings:false,canSealDefaults:false}};
  let current=emptyWriter;
  let lastError='';
  const ui=setupFxWorkspace(host,{
   api:async path=>path.startsWith('fx/workspace')?structuredClone(current):{},
   zone:()=>'America/New_York',
   busy:()=>false,
   act:async fn=>{try{await fn();}catch(e){lastError=String(e?.message??e);}},
   snapshotId:()=>null,
  });
  await ui.load();
  const convSel=document.querySelector('[data-fx="convert-table"]');
  const writerHasEditor=!!document.querySelector('[data-fx="table-save"]');
  const emptyMsg=document.body.textContent.includes('No FX tables recorded in this knowledge view.');
  const convOptions=[...convSel.options].map(o=>({text:o.textContent,value:o.value}));
  document.querySelector('[data-fx="convert-run"]').click();
  await new Promise(r=>setTimeout(r,30));
  const convertError=lastError;
  document.querySelector('[data-fx-tab="dated-cash"]').click();
  const cashSel=document.querySelector('[data-fx="cash-table"]');
  const cashOptions=[...cashSel.options].map(o=>({text:o.textContent,value:o.value}));

  current=emptyReader;
  ui.reset();
  await ui.load();
  const readerHasEditor=!!document.querySelector('[data-fx="table-save"]');

  // Verify cash-table honors selectedTableKey (desk_fx_alt is latest[0] by code sort, index 1 in fxTables),
  // and reloading to a subset without reset() reconciles stale selectedTableKey.
  const twoTables={...${JSON.stringify(fxWorkspaceFixture())},fxTables:[
   ${JSON.stringify(fxWorkspaceFixture().fxTables[0])},
   {...${JSON.stringify(fxWorkspaceFixture().fxTables[0])},tableId:'40000000-0000-4000-8000-000000000002',id:'40000000-0000-4000-8000-000000000022',code:'desk_fx_alt',name:'Desk FX Alt',revision:2},
  ]};
  current=twoTables;
  await ui.load();
  const secondKey='40000000-0000-4000-8000-000000000002:2';
  document.querySelector('[data-fx-tab="dated-cash"]').click();
  const cashSelected=document.querySelector('[data-fx="cash-table"]').value;
  document.querySelector('[data-fx-tab="tables"]').click();
  // Reload directly to a response that no longer contains secondKey (without calling reset()).
  current=${JSON.stringify(fxWorkspaceFixture())};
  await ui.load();
  const reconciledHasDetail=document.body.textContent.includes('Desk FX EOD · Revision 1');
  const reconciledConvValue=document.querySelector('[data-fx="convert-table"]').value;
  return{emptyMsg,writerHasEditor,readerHasEditor,convOptions,cashOptions,convertError,cashSelected,secondKey,reconciledHasDetail,reconciledConvValue};
 })()`);
 assert.equal(res.emptyMsg,true);
 assert.equal(res.writerHasEditor,true,'authorized writers must see the FX table authoring form even when no FX tables exist yet');
 assert.equal(res.readerHasEditor,false,'read-only actors must not see the FX table authoring form');
 assert.deepEqual(res.convOptions,[{text:'No FX tables available',value:''}]);
 assert.deepEqual(res.cashOptions,[{text:'No FX tables available',value:''}]);
 assert.equal(res.convertError,'Select an FX table first.');
 assert.equal(res.cashSelected,res.secondKey,'dated-cash FX table selector must preserve selectedTableKey');
 assert.equal(res.reconciledHasDetail,true,'reloading without reset() must reconcile stale selectedTableKey to available table');
 assert.equal(res.reconciledConvValue,'40000000-0000-4000-8000-000000000001:1');
}));
