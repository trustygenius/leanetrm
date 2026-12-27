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
 working:true,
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
  standing:'in_force',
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
  fixingPolicy:'fx_scheduled_final_mid_v1',
  fixings:[{observationId:'60000000-0000-4000-8000-000000000001',firstObservationId:'60000000-0000-4000-8000-000000000001',correctsObservationId:null,anchorAt:'2026-11-05T16:00:00Z',publishedAt:'2026-11-05T16:05:00Z',knownAt:'2026-11-05T16:05:01Z',value:'1.1',sourceEventId:'eur-usd-2026-11-05',sourceRevisionId:'1'}],
 },{
  definitionRevisionId:'10000000-0000-4000-8000-0000000000a2',code:'eur_usd_cip',referenceCatalogId:refRev.catalogId,referenceRevisionId:refRev.revisionId,
  baseCurrency:'eur',quoteCurrency:'usd',spotSeriesId:'50000000-0000-4000-8000-000000000002',sourceCode:'synthetic_fx',
  sourceClockCode:'london_fx',
  baseRateCurveCode:'eur_ois',quoteRateCurveCode:'usd_ois',spotLag:2,anchorTime:'16:00:00',releaseTime:'16:05:00',settlementTime:'16:00:00',
  fixingPolicy:'fx_scheduled_final_mid_v2',fixings:[],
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
    if(body.price)return{status:'converted',mode:'price',sourcePrice:body.price,sourceCurrency:body.sourceCurrency,sourceQuantity:body.sourceQuantity,sourceMultiplier:body.sourceMultiplier,
     targetPrice:'0.033',targetCurrency:body.targetCurrency,targetQuantity:body.targetQuantity,targetMultiplier:body.targetMultiplier,valueDate:'2026-11-05',factorDecimal:'1.25',legs:[]};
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
  window.__refusals=[];
  const ui=setupFxWorkspace(host,{api,zone:()=>'America/New_York',busy:()=>false,act:async fn=>{try{await fn();}catch(error){window.__refusals.push(error.message);}},snapshotId:()=>null});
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
 // Two revisions of one curve differ only in how cash selects its fixing, and the grid says which is which in plain words.
 const cashFixing=await evaluate(`[...(document.querySelector('select[aria-label="Filter Cash fixing"]')?.options??[])].map(o=>o.textContent)`);
 assert.deepEqual(cashFixing.slice(1).sort(),['Fixing of the latest anchor','Latest released fixing'],'the FX curves grid states how cash selects its fixing');
 assert.doesNotMatch(await evaluate('document.body.textContent'),/fx_scheduled_final_mid|Fx scheduled final mid/);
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
 const moneyCalls=await evaluate("window.__calls.filter(c=>c.path==='fx/tables/convert').map(c=>c.body.numericalPolicy)");
 assert.deepEqual(moneyCalls,['fx_reporting_exact_rational_4096_v1','fx_reporting_exact_rational_4096_v1'],'Every money conversion must send the numerical policy the workspace read states');

 // A unit price sends the multipliers exactly as entered (a blank is never sent as 1) and shows both price units.
 await evaluate(`(()=>{
  const mode=document.querySelector('[data-fx="convert-mode"]');
  mode.value='price';mode.dispatchEvent(new Event('change'));
  document.querySelector('[data-fx="convert-src-qty"]').value='gas_gj';
  document.querySelector('[data-fx="convert-src-mult"]').value='0.01';
  document.querySelector('[data-fx="convert-dst-qty"]').value='gas_mmbtu';
  document.querySelector('[data-fx="convert-value"]').value='2.5';
  document.querySelector('[data-fx="convert-run"]').click();
 })()`);
 await waitFor(evaluate,"window.__calls.some(c=>c.path==='fx/tables/convert'&&c.body.price)");
 const priceCall=await evaluate("window.__calls.find(c=>c.path==='fx/tables/convert'&&c.body.price)");
 assert.equal(priceCall.body.sourceMultiplier,'0.01');
 assert.equal(priceCall.body.targetMultiplier,'');
 assert.ok(!('numericalPolicy' in priceCall.body),'A unit price conversion is exact and must send no numerical policy');
 await waitFor(evaluate,"document.querySelector('[data-fx=\"convert-output\"]').textContent.includes('0.033')");
 const priceText=await evaluate("document.querySelector('[data-fx=\"convert-output\"]').textContent");
 assert.match(priceText,/2\.5 GBP\/GJ × 0\.01 → 0\.033 EUR\/MMBtu/);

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
 // Nothing is preselected for a person with no saved default: a projection without both choices is refused in words.
 assert.deepEqual(await evaluate(`['cash-table','cash-rep-ccy'].map(name=>document.querySelector('[data-fx="'+name+'"]').selectedOptions[0].textContent)`),['Choose an FX table…','Choose a reporting currency…']);
 assert.equal(await evaluate(`document.querySelector('[data-fx="cash-default"]').hidden`),true);
 assert.equal(await evaluate(`(async()=>{document.querySelector('.fx-rate-row input[inputmode="decimal"]').value='1000';
  document.querySelector('[data-fx="cash-run"]').click();await new Promise(r=>setTimeout(r,50));return window.__refusals.at(-1);})()`),'Choose an FX table and a reporting currency first.');
 assert.equal(await evaluate("window.__calls.some(c=>c.path==='fx/dated-cash')"),false);
 await evaluate(`(()=>{
  const pick=(name,value)=>{const control=document.querySelector('[data-fx="'+name+'"]');control.value=value;control.dispatchEvent(new Event('change'));};
  pick('cash-table','40000000-0000-4000-8000-000000000001:1');pick('cash-rep-ccy','usd');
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
 assert.equal(cashCall.body.numericalPolicy,'fx_reporting_exact_rational_4096_v1','Dated cash must send the numerical policy the workspace read states');
}));

test('FX table rate rows name every control and save the tenor type chosen',{skip:!browserAvailable,timeout:browserTestTimeout},()=>withBrowserPage('<div id="host"></div>',async evaluate=>{
 const result=await evaluate(`(async()=>{
  const {setupFxWorkspace}=await import('/fx-workspace.js');
  const host=document.querySelector('#host');
  const ws=${JSON.stringify(fxWorkspaceFixture())};
  let saved;
  const api=async(path,body)=>{
   if(path.startsWith('fx/workspace'))return structuredClone(ws);
   if(path==='time/inspect')return{candidates:[{instant:'2026-11-05T16:00:00Z',offset:'-05:00'}]};
   if(path==='fx/tables/save'){saved=body;return{tableId:'40000000-0000-4000-8000-000000000099',revision:1,changed:true};}
   return {};
  };
  const ui=setupFxWorkspace(host,{api,zone:()=>'America/New_York',busy:()=>false,act:async fn=>{await fn();},snapshotId:()=>null});
  await ui.load();
  const row=host.querySelector('.fx-rate-row');
  const labels=[...row.querySelectorAll('label')];
  const control=caption=>labels.find(label=>label.firstChild.textContent===caption).querySelector('input,select');
  control('Base currency').value='eur';
  control('Quote currency').value='usd';
  control('Value date').value='2026-12-07';
  control('Rate').value='1.1050';
  control('Tenor type').value='forward';
  host.querySelector('[data-fx="table-code"]').value='desk_fx_forward';
  host.querySelector('[data-fx="table-name"]').value='Desk FX forward';
  host.querySelector('[data-fx="table-reason"]').value='Forward pillar';
  const eff=host.querySelector('[data-fx="table-effective"]');
  eff.value='2026-11-05T11:00:00';eff.dispatchEvent(new Event('change'));
  host.querySelector('[data-fx="table-save"]').click();
  for(let i=0;i<200&&!saved;i++)await new Promise(r=>setTimeout(r,10));
  return{captions:labels.map(label=>label.firstChild.textContent),entries:saved?.entries};
 })()`);
 assert.deepEqual(result.captions,['Base currency','Quote currency','Value date','Rate','Tenor type']);
 assert.deepEqual(result.entries,[{baseCurrency:'eur',quoteCurrency:'usd',valueDate:'2026-12-07',rate:'1.1050',isSpot:false}]);
}));

// A phone's width, less the page's margins.
const phonePage='<link rel="stylesheet" href="/vendor/tabulator.css"><link rel="stylesheet" href="/app.css"><div id="host" style="width:360px"></div>';

test('Every FX tab fits a phone-width page, its wide tables scrolling within themselves',{skip:!browserAvailable,timeout:browserTestTimeout},()=>withBrowserPage(phonePage,async evaluate=>{
 const wider=await evaluate(`(async()=>{
  const {setupFxWorkspace}=await import('/fx-workspace.js');
  const host=document.querySelector('#host');
  const ws=${JSON.stringify(fxWorkspaceFixture())};
  const api=async(path,body)=>{
   if(path.startsWith('fx/workspace'))return structuredClone(ws);
   if(path==='fx/tables/paths')return{pathsByCurrency:body.sourceCurrencies.map(c=>({currencyCode:c,suggestedPaths:[{legs:[{baseCurrency:'eur',quoteCurrency:'usd',inverse:false}]}]}))};
   if(path==='fx/dated-cash')return{code:'desk_fx_eod',revision:1,spotDate:'2026-11-05',reportingCurrency:'usd',numericalPolicy:'fx_reporting_exact_rational_4096_v1',
    totalError:null,totalForwardNominal:'1130',totalSpotCurrent:'1100',
    items:[{id:'Cash-1',paymentDate:'2026-12-05',nativeAmount:'1000',nativeCurrency:'eur',forwardNominalAmount:'1130',spotCurrentAmount:'1100',reportingCurrency:'usd',forwardRate:'1.13',spotRate:'1.1',unavailableReason:null}]};
   return {};
  };
  const ui=setupFxWorkspace(host,{api,zone:()=>'America/New_York',busy:()=>false,act:async fn=>{await fn();},snapshotId:()=>null});
  await ui.load();
  const until=async ready=>{for(let i=0;i<300&&!ready();i++)await new Promise(r=>setTimeout(r,10));};
  // Each of the count grids on screen has drawn its header.
  const drawn=count=>until(()=>{const grids=[...host.querySelectorAll('.standard-data-grid')];return grids.length===count&&grids.every(g=>g.querySelector('.tabulator-col'));});
  // A page that fits shows nothing past its width; a table wider than the page scrolls within itself.
  const wider=[],fits=name=>{if(host.scrollWidth>host.clientWidth+1)wider.push(name);};
  for(const [tab,grids] of [['tables',2],['curves',2],['defaults',1]]){
   host.querySelector('[data-fx-tab="'+tab+'"]').click();await drawn(grids);fits(tab);
  }
  host.querySelector('[data-fx-tab="dated-cash"]').click();
  await until(()=>host.querySelector('[data-fx="cash-run"]'));
  host.querySelector('.fx-rate-row input[inputmode="decimal"]').value='1000';
  host.querySelector('[data-fx="cash-run"]').click();
  await drawn(1);fits('dated-cash');
  return wider;
 })()`);
 assert.deepEqual(wider,[],'Tabs wider than a phone page');
}));

test('FX workspace offers each write form only when the workspace read states its permission',{skip:!browserAvailable,timeout:browserTestTimeout},()=>withBrowserPage('<div id="host"></div>',async evaluate=>{
 const offered=await evaluate(`(async()=>{
  const {setupFxWorkspace}=await import('/fx-workspace.js');
  const host=document.querySelector('#host');
  const forms={canWriteTables:['tables','table-save'],canImportFixings:['curves','fixing-save'],canSealDefaults:['defaults','default-save']};
  const offered={};
  for(const stated of ['none',...Object.keys(forms)]){
   const ws=${JSON.stringify(fxWorkspaceFixture())};
   for(const flag of Object.keys(forms))ws.permissions[flag]=flag===stated;
   const ui=setupFxWorkspace(host,{api:async path=>path.startsWith('fx/workspace')?ws:{},zone:()=>'America/New_York',busy:()=>false,act:async fn=>{await fn();},snapshotId:()=>null});
   await ui.load();
   offered[stated]=Object.keys(forms).filter(flag=>{
    const [tab,save]=forms[flag];
    host.querySelector('[data-fx-tab="'+tab+'"]').click();
    return !!host.querySelector('[data-fx="'+save+'"]');
   });
  }
  return offered;
 })()`);
 assert.deepEqual(offered,{none:[],canWriteTables:['canWriteTables'],canImportFixings:['canImportFixings'],canSealDefaults:['canSealDefaults']});
}));

test('FX workspace says a historical view is read-only, and asks for a market date the read refused for lack of one',{skip:!browserAvailable,timeout:browserTestTimeout},()=>withBrowserPage('<div id="host"></div>',async evaluate=>{
 const shown=await evaluate(`(async()=>{
  const {setupFxWorkspace}=await import('/fx-workspace.js');
  const host=document.querySelector('#host');
  const open=answer=>setupFxWorkspace(host,{api:async path=>{if(!path.startsWith('fx/workspace'))return {};if(answer instanceof Error)throw answer;return answer;},
   zone:()=>'America/New_York',busy:()=>false,act:async fn=>{await fn();},snapshotId:()=>null});
  const notes=()=>[...host.querySelectorAll('.fx-note')].map(p=>p.textContent);
  const shown={};
  for(const [name,working] of [['working',true],['historical',false]]){
   const ws=${JSON.stringify(fxWorkspaceFixture())};
   ws.working=working;
   if(!working)for(const flag of Object.keys(ws.permissions))ws.permissions[flag]=false;
   await open(ws).load();
   shown[name]={notes:notes(),tables:+!!host.querySelector('.exchange-intake-table')};
  }
  const refusal=code=>Object.assign(Error('refused'),{status:422,code});
  await open(refusal('fx_market_date')).load();
  shown.undated={notes:notes(),tables:+!!host.querySelector('.exchange-intake-table')};
  try{await open(refusal('catalogue_missing')).load();shown.otherRefusal='shown on the page';}
  catch(error){shown.otherRefusal=error.code;}
  return shown;
 })()`);
 assert.deepEqual(shown.working,{notes:[],tables:1});
 assert.deepEqual(shown.historical,{notes:['This view is read-only. Return to working data to record FX tables, fixings or currency discount defaults.'],tables:1});
 assert.deepEqual(shown.undated,{notes:['Choose a market close in the header to read FX markets.'],tables:0});
 assert.equal(shown.otherRefusal,'catalogue_missing');
}));

test('FX workspace grids show each of their columns and name each row by its record',{skip:!browserAvailable,timeout:browserTestTimeout},()=>withBrowserPage('<div id="host"></div>',async evaluate=>{
 await evaluate(`(async()=>{
  const {setupFxWorkspace}=await import('/fx-workspace.js');
  const ws=${JSON.stringify(fxWorkspaceFixture())};
  window.__fxUi=setupFxWorkspace(document.querySelector('#host'),{api:async path=>path.startsWith('fx/workspace')?ws:{},zone:()=>'America/New_York',busy:()=>false,act:async fn=>{await fn();},snapshotId:()=>null});
  await window.__fxUi.load();
 })()`);
 const grids=`Object.fromEntries([...document.querySelectorAll('#host [id^="column-filters-"]')].map(filters=>[filters.id.slice(15),{
  columns:[...filters.parentElement.querySelectorAll('.tabulator-col-title')].map(title=>title.textContent),
  rows:[...filters.parentElement.querySelectorAll('.tabulator-row')].map(row=>row.dataset.rowKey)}]))`;
 const shown={};
 for(const [tab,expected] of [['tables',['fx-tables-grid','fx-table-rates-grid']],['curves',['fx-curves-grid','fx-fixings-grid']],['defaults',['fx-discount-defaults-grid']]]){
  await evaluate(`document.querySelector('[data-fx-tab="${tab}"]').click()`);
  await waitFor(evaluate,`${JSON.stringify(expected)}.every(key=>!!document.querySelector('#column-filters-'+key)?.parentElement.querySelector('.tabulator-row'))`);
  Object.assign(shown,await evaluate(grids));
 }
 assert.deepEqual(shown,{
  'fx-tables-grid':{columns:['Table','Revision','Standing','Spot date','Pairs','Pillars','Interpolation','Extrapolation','Effective time'],rows:['40000000-0000-4000-8000-000000000001:1']},
  'fx-table-rates-grid':{columns:['Pair','Value date','Rate','Tenor type'],rows:['eur:usd:2026-11-05','usd:cad:2026-11-05','gbp:usd:2026-11-05']},
  'fx-curves-grid':{columns:['Curve','Pair','Base rate curve','Quote rate curve','Spot lag','Source','Anchor / Release','Cash fixing','Latest fixing'],rows:[defRev.revisionId+':eur_usd_cip','10000000-0000-4000-8000-0000000000a2:eur_usd_cip']},
  'fx-fixings-grid':{columns:['Anchor time','Published time','Known time','Value','Source event','Revision'],rows:['60000000-0000-4000-8000-000000000001']},
  'fx-discount-defaults-grid':{columns:['Currency','Discount rate curve','Effective time','Known time','Status'],rows:['70000000-0000-4000-8000-000000000001']},
 });
}));

test('FX dated cash shows every projected item, including items given the same name',{skip:!browserAvailable,timeout:browserTestTimeout},()=>withBrowserPage('<div id="host"></div>',async evaluate=>{
 await evaluate(`(async()=>{
  const {setupFxWorkspace}=await import('/fx-workspace.js');
  const ws=${JSON.stringify(fxWorkspaceFixture())};
  const item=(nativeAmount,forwardNominalAmount,spotCurrentAmount)=>({id:'Cash-1',paymentDate:'2026-12-05',nativeAmount,nativeCurrency:'eur',forwardNominalAmount,spotCurrentAmount,reportingCurrency:'usd',forwardRate:'1.13',spotRate:'1.1',unavailableReason:null});
  const api=async(path,body)=>{
   if(path.startsWith('fx/workspace'))return ws;
   if(path==='fx/tables/paths')return{pathsByCurrency:body.sourceCurrencies.map(c=>({currencyCode:c,suggestedPaths:[{legs:[{baseCurrency:'eur',quoteCurrency:'usd',inverse:false}]}]}))};
   if(path==='fx/dated-cash')return{code:'desk_fx_eod',revision:1,spotDate:'2026-11-05',reportingCurrency:'usd',numericalPolicy:'fx_reporting_exact_rational_4096_v1',
    totalError:null,totalForwardNominal:'2260',totalSpotCurrent:'2200',items:[item('1000','1130','1100'),item('1000','1130','1100')]};
   return {};
  };
  const ui=setupFxWorkspace(document.querySelector('#host'),{api,zone:()=>'America/New_York',busy:()=>false,act:async fn=>{await fn();},snapshotId:()=>null});
  await ui.load();
  document.querySelector('[data-fx-tab="dated-cash"]').click();
  // With no saved default the calculator starts on nothing and asks for both.
  for(const [name,value] of [['cash-table',ws.fxTables[0].tableId+':'+ws.fxTables[0].revision],['cash-rep-ccy','usd']]){
   const select=document.querySelector('[data-fx="'+name+'"]');select.value=value;select.dispatchEvent(new Event('change'));
  }
  document.querySelector('.fx-rate-row input[inputmode="decimal"]').value='1000';
  document.querySelector('[data-fx="cash-run"]').click();
 })()`);
 await waitFor(evaluate,"document.querySelector('[data-fx=\"cash-output\"]').textContent.includes('Forward nominal total: 2260 USD')");
 await waitFor(evaluate,"!!document.querySelector('#column-filters-fx-dated-cash-grid')?.parentElement.querySelector('.tabulator-row')");
 const shown=await evaluate(`(()=>{
  const grid=document.querySelector('#column-filters-fx-dated-cash-grid').parentElement;
  return{columns:[...grid.querySelectorAll('.tabulator-col-title')].map(title=>title.textContent),
   items:[...grid.querySelectorAll('.tabulator-row')].map(row=>row.querySelector('.tabulator-cell').textContent)};
 })()`);
 assert.deepEqual(shown,{columns:['Item','Payment date','Native amount','Forward FX rate','Forward nominal','Spot FX rate','Spot current','Status'],items:['Cash-1','Cash-1']});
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
   opening:{at:'2026-11-04T16:00:00Z',context:{knownAt:'2026-11-04T18:00:00Z'}},
   closing:{at:'2026-11-05T16:00:00Z',context:{knownAt:'2026-11-05T18:00:00Z'}},
   time:{mode:'one_calendar_day_model_decay_v1',status:'unavailable',totals:null,partitions:[]},
   policies:{coverage:'Greeks',timeModes:[{id:'one_calendar_day_model_decay_v1',label:'One-day decay'}]},
   factors:[],totals:[],positions:[],
   reportingCurrency:{
    currency:usd,currencyLabel:'USD',numericalPolicy:'fx_reporting_leaf_half_even_18_v1',totalError:null,
    total:{openingValue:m('1000',usd),closingValue:m('1150',usd),valueMovement:m('150',usd),cash:m('25',usd),priorCash:m('0',usd),transfers:m('0',usd),economicPnl:m('175',usd)},
    commissions:{amount:m('-3.75',usd),errorCode:null,detail:null},
    policy:'fx_gross_pnl_translation_v2',
    openingFxCorrection:{amount:m('2',usd),errorCode:null,detail:null},
    unconvertedPriorFlows:[{position:{tradeId:'t1',bindingId:'bi1',bookId:'b1'},allocationId:'a1',kind:'non_earning_transfer',effectiveAt:'2025-10-01T12:00:00Z',
     amount:m('25',eur),nativeCurrencyLabel:'EUR',code:'fx_bundle_missing',detail:'The scheduled FX close is missing at this knowledge cutoff.'},
     {position:{tradeId:'t1',bindingId:'bi1',bookId:'b1'},allocationId:'a2',kind:'commission',effectiveAt:'2025-10-02T12:00:00Z',
     amount:m('-5',eur),nativeCurrencyLabel:'EUR',code:'fx_bundle_missing',detail:'The scheduled FX close is missing at this knowledge cutoff.'}],
    commissionBridge:{policy:'fx_commission_unpaid_paid_bridge_v2',currency:usd,currencyLabel:'USD',openingComplete:true,closingComplete:true,rows:[{bookId:'b1',nativeCurrency:eur,nativeCurrencyLabel:'EUR',errorCode:null,detail:null,
     values:{openingUnpaid:m('-110',usd),openingFxCorrection:m('-1.2',usd),priorCorrections:m('5.25',usd),priorFxRemeasurement:m('0.25',usd),priorKnowledgeAdjustment:m('4.3',usd),restatedOpeningUnpaid:m('-105.7',usd),
      periodDeterminations:m('-10.5',usd),periodReversals:m('3.3',usd),periodPayments:m('-46',usd),fxRemeasurement:m('-8.000000000000000001',usd),quantizationAdjustment:m('0.000000000000000001',usd),closingUnpaid:m('-74.9',usd)},
     paidErrorCode:'fx_rate_missing',paidDetail:'A required exact currency conversion is unavailable at this effective instant and knowledge cutoff.',paid:null}]},
    positions:[{position:{tradeId:'t1',bindingId:'bi1',bookId:'b1'},values:{openingValue:m('1000',usd),closingValue:m('1150',usd),valueMovement:m('150',usd),cash:m('25',usd),priorCash:m('0',usd),transfers:m('0',usd),economicPnl:m('175',usd)},errorCode:null,detail:null,
     commissions:{amount:m('-3.75',usd),errorCode:null,detail:null},openingFxCorrection:{amount:m('2',usd),errorCode:null,detail:null}}],
    diagnostics:['2026-11-04T18:00:00Z','2026-11-05T18:00:00Z'].map(knownAt=>({query:{currency:eur,at:'2025-10-01T12:00:00Z',knownAt,use:3},
     code:'fx_bundle_missing',detail:'The scheduled FX close is missing at this knowledge cutoff.'})),
    rates:[[1,'2026-11-05T16:00:00Z'],[2,'2026-11-05T09:00:00Z'],[3,'2026-11-05T10:00:00Z'],[4,'2026-11-05T16:00:00Z']].map(([use,at])=>({query:{currency:eur,at,knownAt:'2026-11-05T18:00:00Z',use},
     queryCurrencyLabel:'EUR',numerator:'11',denominator:'10',legs:[{kind:'fx_curve',inverse:false}]})),
   }
  },{instant:s=>'shown '+s.slice(0,13),currency:0,chooseCurrency:()=>{}});
  const reported=host.querySelector('.pnl-reporting-fx');
  const rowsUnder=heading=>{const title=[...reported.querySelectorAll('h4')].find(h=>h.textContent.startsWith(heading));
   let next=title?.nextElementSibling;while(next&&!next.matches('.table-wrap'))next=next.nextElementSibling;
   return next?[...next.querySelectorAll('tr')].map(r=>[...r.children].map(c=>c.textContent)):null;};
  const cards=part=>[...part.querySelectorAll('.pnl-metrics > div')].map(c=>c.textContent);
  const rows=wrap=>[...wrap.querySelectorAll('tr')].map(r=>[...r.children].map(c=>c.textContent));
  const fees={restated:rowsUnder('Unpaid fees at the opening'),period:rowsUnder('Unpaid fees over the period'),paid:rowsUnder('Paid fees'),
   earlier:rowsUnder('Earlier cash with no FX rate'),positions:rowsUnder('Translated positions'),unread:rowsUnder('FX rates that could not be read'),cards:cards(reported),
   applied:rows(reported.querySelector('details .table-wrap')).map(r=>r[1])};
  // A holding with no closing rate: no consolidated total, and the opening FX rate correction cannot be stated either.
  const frame={id:'r2',version:'trading_pnl_report_v2',scope:{books:[{id:'b1',name:'European Gas'}],tradeSelection:'All trades'},
   opening:{at:'2026-11-04T16:00:00Z',context:{knownAt:'2026-11-04T18:00:00Z'}},closing:{at:'2026-11-05T16:00:00Z',context:{knownAt:'2026-11-05T18:00:00Z'}},
   time:{mode:'one_calendar_day_model_decay_v1',status:'unavailable',totals:null,partitions:[]},
   policies:{coverage:'Greeks',timeModes:[{id:'one_calendar_day_model_decay_v1',label:'One-day decay'}]},factors:[],totals:[],positions:[]};
  const missing={code:'fx_rate_missing',detail:'A required exact currency conversion is unavailable at this effective instant and knowledge cutoff.'};
  const mixed={code:'fx_value_timing',detail:'The native endpoint value discounts its payments on no single stated timing basis.'};
  const none={amount:m('0',usd),errorCode:null,detail:null};
  const partialHost=document.createElement('div');
  drawReport(partialHost,{...frame,reportingCurrency:{currency:usd,currencyLabel:'USD',numericalPolicy:'fx_reporting_leaf_half_even_18_v1',policy:'fx_gross_pnl_translation_v2',
   totalError:'fx_pnl_incomplete',total:null,commissions:{amount:null,errorCode:'fx_fees_incomplete',detail:'One or more commission payment translations are unavailable.'},
   openingFxCorrection:{amount:null,errorCode:'fx_opening_correction_incomplete',detail:'One or more opening FX corrections are unavailable.'},unconvertedPriorFlows:[],commissionBridge:null,
   positions:[{position:{tradeId:'t1',bindingId:'bi1',bookId:'b1'},values:null,errorCode:missing.code,detail:missing.detail,commissions:{amount:null,errorCode:missing.code,detail:missing.detail},
    openingFxCorrection:{amount:null,errorCode:missing.code,detail:missing.detail}},
    {position:{tradeId:'t2',bindingId:'bi2',bookId:'b1'},values:null,errorCode:mixed.code,detail:mixed.detail,commissions:none,openingFxCorrection:{amount:null,errorCode:mixed.code,detail:mixed.detail}}],
   diagnostics:[{query:{currency:eur,at:'2026-11-05T16:00:00Z',knownAt:'2026-11-05T18:00:00Z',use:1},code:'fx_bundle_missing',detail:'The scheduled FX close is missing at this knowledge cutoff.'},
    {query:{currency:eur,at:'2026-10-30T16:00:00Z',knownAt:'2026-10-30T18:00:00Z',use:1},code:'fx_table_reference',detail:'The FX table revision in force at this instant under this knowledge cutoff uses a different currency reference revision.'}],rates:[]}},
   {instant:s=>'shown '+s.slice(0,13),currency:0,chooseCurrency:()=>{}});
  const partialPart=partialHost.querySelector('.pnl-reporting-fx');
  const partial={text:partialPart.textContent,cards:cards(partialPart),tables:[...partialPart.querySelectorAll('.table-wrap')].map(rows)};
  // Nothing corrected: the line is stated as zero and the page does not draw it.
  const settledHost=document.createElement('div');
  drawReport(settledHost,{...frame,reportingCurrency:{currency:usd,currencyLabel:'USD',numericalPolicy:'fx_reporting_leaf_half_even_18_v1',policy:'fx_gross_pnl_translation_v2',totalError:null,
   total:{openingValue:m('1000',usd),closingValue:m('1150',usd),valueMovement:m('150',usd),cash:m('25',usd),priorCash:m('0',usd),transfers:m('0',usd),economicPnl:m('175',usd)},
   commissions:none,openingFxCorrection:none,unconvertedPriorFlows:[],commissionBridge:null,
   positions:[{position:{tradeId:'t1',bindingId:'bi1',bookId:'b1'},values:{openingValue:m('1000',usd),closingValue:m('1150',usd),valueMovement:m('150',usd),cash:m('25',usd),priorCash:m('0',usd),transfers:m('0',usd),economicPnl:m('175',usd)},
    errorCode:null,detail:null,commissions:none,openingFxCorrection:none}],diagnostics:[],rates:[]}},{instant:s=>s,currency:0,chooseCurrency:()=>{}});
  const settled=settledHost.querySelector('.pnl-reporting-fx').textContent;
  // An earlier commission payment no cutoff can read is listed, and no commission was paid in the period: the figure it rests on is
  // zero, and it is drawn all the same.
  const restingHost=document.createElement('div');
  drawReport(restingHost,{...frame,reportingCurrency:{currency:usd,currencyLabel:'USD',numericalPolicy:'fx_reporting_leaf_half_even_18_v1',policy:'fx_gross_pnl_translation_v2',totalError:null,
   total:{openingValue:m('1000',usd),closingValue:m('1150',usd),valueMovement:m('150',usd),cash:m('25',usd),priorCash:m('0',usd),transfers:m('0',usd),economicPnl:m('175',usd)},
   commissions:none,openingFxCorrection:none,commissionBridge:null,
   unconvertedPriorFlows:[{position:{tradeId:'t1',bindingId:'bi1',bookId:'b1'},allocationId:'a2',kind:'commission',effectiveAt:'2025-10-02T12:00:00Z',
    amount:m('-5',eur),nativeCurrencyLabel:'EUR',code:'fx_bundle_missing',detail:'The scheduled FX close is missing at this knowledge cutoff.'}],
   positions:[{position:{tradeId:'t1',bindingId:'bi1',bookId:'b1'},values:{openingValue:m('1000',usd),closingValue:m('1150',usd),valueMovement:m('150',usd),cash:m('25',usd),priorCash:m('0',usd),transfers:m('0',usd),economicPnl:m('175',usd)},
    errorCode:null,detail:null,commissions:none,openingFxCorrection:none}],diagnostics:[],rates:[]}},{instant:s=>s,currency:0,chooseCurrency:()=>{}});
  const restingPart=restingHost.querySelector('.pnl-reporting-fx');
  const resting={cards:cards(restingPart),positions:rows(restingPart.querySelector('.table-wrap'))};
  // A report saved under the earlier fee method keeps its figures; the page does not lay them out as the current bridge.
  const earlierHost=document.createElement('div');
  drawReport(earlierHost,{
   id:'r0',version:'trading_pnl_report_v2',scope:{books:[{id:'b1',name:'European Gas'}],tradeSelection:'All trades'},
   opening:{at:'2026-11-04T16:00:00Z',context:{knownAt:'2026-11-05T18:00:00Z'}},closing:{at:'2026-11-05T16:00:00Z',context:{knownAt:'2026-11-05T18:00:00Z'}},
   time:{mode:'one_calendar_day_model_decay_v1',status:'unavailable',totals:null,partitions:[]},
   policies:{coverage:'Greeks',timeModes:[{id:'one_calendar_day_model_decay_v1',label:'One-day decay'}]},factors:[],totals:[],positions:[],
   reportingCurrency:{currency:usd,currencyLabel:'USD',numericalPolicy:'fx_reporting_leaf_half_even_18_v1',totalError:null,
    total:{openingValue:m('1000',usd),closingValue:m('1150',usd),valueMovement:m('150',usd),cash:m('25',usd),priorCash:m('0',usd),transfers:m('0',usd),economicPnl:m('175',usd)},
    commissions:{amount:m('0',usd),errorCode:null,detail:null},
    commissionBridge:{policy:'fx_commission_unpaid_paid_bridge_v1',currency:usd,currencyLabel:'USD',openingComplete:true,closingComplete:true,rows:[{bookId:'b1',nativeCurrency:eur,nativeCurrencyLabel:'EUR',errorCode:null,detail:null,
     values:{openingUnpaid:m('110',usd),restatedOpeningUnpaid:m('110',usd),priorKnowledgeAdjustment:m('0',usd),periodDeterminations:m('0',usd),periodReversals:m('0',usd),periodPayments:m('0',usd),fxRemeasurement:m('5',usd),closingUnpaid:m('115',usd),openingPaid:m('0',usd),restatedOpeningPaid:m('0',usd),closingPaid:m('0',usd)}}]},
    positions:[],diagnostics:[],rates:[]}
  },{instant:s=>s,currency:0,chooseCurrency:()=>{}});
  const earlier={text:earlierHost.textContent,tables:earlierHost.querySelectorAll('.pnl-reporting-fx table').length};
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
   ok:t.includes('Reporting currency consolidation (USD)')&&t.includes('Reporting currency risk (USD)')&&t.includes('Desk FX EOD')&&t.includes('USD/CAD')&&t.includes('761.5'),
   rawCodeLeaked:t.includes('desk_fx_eod'),fees,earlier,partial,settled,resting,reported:reported.textContent,
  };
 })()`);
 assert.equal(res.ok,true);
 assert.equal(res.rawCodeLeaked,false,'raw snake_case tableCode must not leak into visible Risk report text');
 // Every line of the fee bridge is laid out, so each table reads across to its own closing figure.
 assert.deepEqual(res.fees.restated,[['Book','Native currency','Opening unpaid','Opening FX rate correction','Earlier fee and payment corrections','FX movement on those corrections','Opening unpaid as now known','Status'],
  ['European Gas','EUR','-110','-1.2','5.25','0.25','-105.7','Translated']]);
 assert.deepEqual(res.fees.period,[['Book','Native currency','Opening unpaid as now known','Fees determined','Fees reversed','Fees paid','FX movement on the unpaid balance','Rounding','Closing unpaid','Status'],
  ['European Gas','EUR','-105.7','-10.5','3.3','-46','-8.000000000000000001','0.000000000000000001','-74.9','Translated']]);
 assert.equal(res.fees.paid.length,2);assert.equal(res.fees.paid[1].at(-1),'No FX rate is available for this currency and date at this knowledge cutoff.');
 // The corrected opening rate is stated as part of the consolidated figure, for the total and for its holding.
 assert.ok(res.fees.cards.some(card=>card.startsWith('Included: opening FX rates corrected since the opening (USD)')&&card.endsWith('2')),JSON.stringify(res.fees.cards));
 assert.equal(res.fees.positions[0].includes('Opening FX rate correction'),true);
 // Commission payments are drawn beside P&L, for the report and for each holding, so a listed commission payment has its figure.
 assert.ok(res.fees.cards.some(card=>card.startsWith('Commission payments, not in P&L (USD)')&&card.endsWith('3.75')),JSON.stringify(res.fees.cards));
 assert.deepEqual(res.fees.positions[0].slice(5,7),['Economic P&L','Commissions']);assert.match(res.fees.positions[1][6],/3\.75$/);
 // A table has no close, so the reason does not speak of one.
 const noClose='The selected FX source is not available for this date at this knowledge cutoff.';
 assert.deepEqual(res.fees.earlier,[['Book','Type','Effective','Amount','Native currency','Why no rate was read'],
  ['European Gas','Non-earning transfer','shown 2025-10-01T12','25','EUR',noClose],['European Gas','Commission payment','shown 2025-10-02T12','-5','EUR',noClose]]);
 assert.match(res.reported,/add no prior cash adjustment to the consolidated figures and no correction to the commission payments/);
 // Each rate that could not be read is named by currency, use and the two dates it was asked for, with a plain reason.
 assert.deepEqual(res.fees.unread,[['Currency','Rate used for','Date','Knowledge cutoff','Reason'],
  ['EUR','Non-earning transfer','shown 2025-10-01T12','shown 2026-11-04T18',noClose],['EUR','Non-earning transfer','shown 2025-10-01T12','shown 2026-11-05T18',noClose]]);
 // A rate at a report date converts a holding's value or an unpaid fee balance. A value discounted by calendar date has its own.
 assert.deepEqual(res.fees.applied,['Use','Value or unpaid fees at a report date','Cash or fee payment','Non-earning transfer','Value discounted by calendar date, at a report date']);
 // Without a total the correction and the commission payments still have their place. An unavailable correction is not
 // described as one that happened: no rate may have changed at all.
 assert.match(res.partial.text,/Consolidated total unavailable: at least one position could not be translated\./);
 assert.deepEqual(res.partial.cards,['Opening FX rate correction (USD)Unavailable','Commission payments, not in P&L (USD)Unavailable']);
 // The sentence names what cannot be stated, not why: the holding's own status gives the reason, which need not be a rate.
 assert.match(res.partial.text,/a change in opening FX rates between the two knowledge cutoffs would explain cannot be stated/);
 assert.doesNotMatch(res.partial.text,/corrected|Whether opening FX rates changed/);
 assert.equal(res.partial.tables[0][1].at(-1),'No FX rate is available for this currency and date at this knowledge cutoff.');
 // A holding whose payments are discounted on more than one timing, or on none it states, is withheld with a plain reason.
 assert.equal(res.partial.tables[0][2].at(-1),'The payments of this holding are not all discounted on one stated time basis, so no single FX rate applies to its value.');
 assert.deepEqual(res.partial.tables[1][1],['EUR','Value or unpaid fees at a report date','shown 2026-11-05T16','shown 2026-11-05T18',noClose]);
 // An earlier revision in force on other reference data gives no rate for the report's currencies, and says so plainly.
 assert.deepEqual(res.partial.tables[1][2],['EUR','Value or unpaid fees at a report date','shown 2026-10-30T16','shown 2026-10-30T18',
  'The FX table revision in force at this date and knowledge cutoff defines its currencies in other reference data than the reporting currency.']);
 assert.doesNotMatch(res.settled,/FX rate correction|corrected|Commission/);
 // A listed commission payment has its figure beside it even when that figure is zero.
 assert.ok(res.resting.cards.some(card=>card.startsWith('Commission payments, not in P&L (USD)')),JSON.stringify(res.resting.cards));
 assert.equal(res.resting.positions[0].includes('Commissions'),true,JSON.stringify(res.resting.positions[0]));
 // No reason code, policy name or backend message reaches the page, spelled as stored or with its underscores removed.
 for(const text of[res.reported,res.partial.text,res.settled])
  for(const raw of['non_earning_transfer','fx_bundle_missing','Fx bundle missing','fx_rate_missing','Fx rate missing','fx_value_timing','Fx value timing','no single stated timing basis','fx_pnl_incomplete','fx_opening_correction_incomplete','fx_fees_incomplete',
   'fx_gross_pnl_translation_v2','fx_commission_unpaid_paid_bridge_v2','scheduled FX close is missing','exact currency conversion','effective instant','fx_table_reference','currency reference revision'])
   assert.equal(text.includes(raw),false,`${raw} must not appear in the visible report`);
 assert.equal(res.earlier.tables,0);
 assert.match(res.earlier.text,/fee balances in this saved report were translated by an earlier method and are not shown/);
 // A saved report keeps the figures it stored. One translated under an earlier policy says so; a current one does not.
 assert.match(res.earlier.text,/The consolidated figures in this saved report were translated by an earlier method\. Run the report again to translate them by the current one\./);
 for(const text of[res.reported,res.partial.text,res.settled])assert.doesNotMatch(text,/earlier method/);
}));


// The saved default as the FX workspace read states it: resolved by the backend to the revision of its table in force in this view.
const datedCashStart=reportingDefault=>`(async()=>{
 const {setupFxWorkspace}=await import('/fx-workspace.js');
 const ws=${JSON.stringify({...fxWorkspaceFixture(),reportingDefault})};
 ws.fxTables.unshift({...ws.fxTables[0],id:'40000000-0000-4000-8000-000000000012',revision:2,previousId:ws.fxTables[0].id});ws.fxTables[1].standing='superseded';
 const ui=setupFxWorkspace(document.querySelector('#host'),{api:async path=>path.startsWith('fx/workspace')?structuredClone(ws):{},zone:()=>'UTC',busy:()=>false,act:async fn=>{await fn();},snapshotId:()=>null});
 await ui.load();document.querySelector('[data-fx-tab="dated-cash"]').click();
 const shown=name=>document.querySelector('[data-fx="'+name+'"]').selectedOptions[0].textContent,note=document.querySelector('[data-fx="cash-default"]');
 const state=()=>({table:shown('cash-table'),currency:shown('cash-rep-ccy'),note:note.hidden?'':note.textContent});
 const start=state(),currency=document.querySelector('[data-fx="cash-rep-ccy"]');
 currency.value=[...currency.options].find(option=>option.value&&option.value!==currency.value).value;currency.dispatchEvent(new Event('change'));
 return {...start,chosen:state()};
})()`;

test('the dated-cash calculator starts on a saved default and says so, and says why a default it cannot offer is not preselected',{skip:!browserAvailable,timeout:browserTestTimeout},()=>withBrowserPage('<div id="host"></div>',async evaluate=>{
 const tableId='40000000-0000-4000-8000-000000000001';
 const started=await evaluate(datedCashStart({currency:'eur',tableId,revision:2,unavailable:null}));
 assert.equal(started.table,'Desk FX EOD (Rev 2)');assert.equal(started.currency,'EUR · Euro');
 assert.match(started.note,/^Starts on your default reporting currency and FX table\./);
 assert.notEqual(started.chosen.currency,'EUR · Euro');assert.equal(started.chosen.table,'Desk FX EOD (Rev 2)');
 assert.equal(started.chosen.note,'','a currency chosen on the page is no longer described as the default');
 const unknown=await evaluate(datedCashStart({currency:'eur',tableId:'40000000-0000-4000-8000-000000000009',revision:null,unavailable:'table'}));
 assert.equal(unknown.table,'Choose an FX table…');assert.equal(unknown.currency,'Choose a reporting currency…');
 assert.match(unknown.note,/^Your default FX table has no revision in force in this view, so nothing is preselected\./);
 assert.equal(unknown.chosen.note,unknown.note,'why the default is not offered stays while the person chooses');
 const undefinedCurrency=await evaluate(datedCashStart({currency:'jpy',tableId,revision:2,unavailable:'currency'}));
 assert.equal(undefinedCurrency.table,'Choose an FX table…','a default whose currency is not defined preselects neither field');
 assert.match(undefinedCurrency.note,/^Your default reporting currency is not defined in this view, so nothing is preselected\./);
 const none=await evaluate(datedCashStart(null));
 assert.deepEqual({table:none.table,currency:none.currency,note:none.note},{table:'Choose an FX table…',currency:'Choose a reporting currency…',note:''});
}));

// A table in three revisions as the read states them for its view: the second in force, the first superseded and the third
// effective later. The list states each one's standing; the calculators offer only the one in force and run in the read's view.
test('the FX tables list states each revision\'s standing, and the calculators offer only the revision in force, in the view of the read',{skip:!browserAvailable,timeout:browserTestTimeout},()=>withBrowserPage('<div id="host"></div>',async evaluate=>{
 const ws=fxWorkspaceFixture(),[first]=ws.fxTables;
 ws.fxTables=[{...first,id:'40000000-0000-4000-8000-000000000013',revision:3,standing:'effective_later',effectiveAt:'2026-11-06T16:00:00Z'},
  {...first,id:'40000000-0000-4000-8000-000000000012',revision:2,standing:'in_force'},{...first,standing:'superseded'}];
 await evaluate(`(async()=>{
  const {setupFxWorkspace}=await import('/fx-workspace.js');
  const ws=${JSON.stringify(ws)};window.__calls=[];
  const api=async(path,body)=>{window.__calls.push({path,body});
   if(path.startsWith('fx/workspace'))return structuredClone(ws);
   if(path==='fx/tables/convert')return{status:'converted',mode:'money',sourceAmount:'100',sourceCurrency:'eur',targetAmount:'110',targetCurrency:'usd',valueDate:'2026-11-05',factorDecimal:'1.1',legs:[{baseCurrency:'eur',quoteCurrency:'usd',inverse:false,rateDecimal:'1.1'}]};
   return {};};
  window.ui=setupFxWorkspace(document.querySelector('#host'),{api,zone:()=>'UTC',busy:()=>false,act:async fn=>{await fn();},snapshotId:()=>'snapshot-1'});
  await window.ui.load();
 })()`);
 await waitFor(evaluate,"!!document.querySelector('[data-fx=\"convert-run\"]')");
 const standings=await evaluate(`[...(document.querySelector('select[aria-label="Filter Standing"]')?.options??[])].map(o=>o.textContent)`);
 assert.deepEqual(standings.slice(1).sort(),['Effective later','In force','Superseded']);
 const converterTables=`[...document.querySelector('[data-fx="convert-table"]').options].map(o=>o.textContent)`;
 assert.deepEqual(await evaluate(converterTables),['Choose an FX table…','Desk FX EOD (Rev 2 · spot Nov 5, 2026)']);
 await evaluate(`(()=>{
  document.querySelector('[data-fx="convert-src-ccy"]').value='eur';
  document.querySelector('[data-fx="convert-dst-ccy"]').value='usd';
  document.querySelector('[data-fx="convert-value"]').value='100';
  document.querySelector('[data-fx="convert-run"]').click();
 })()`);
 await waitFor(evaluate,"window.__calls.some(c=>c.path==='fx/tables/convert')");
 const convert=await evaluate("window.__calls.find(c=>c.path==='fx/tables/convert').body");
 assert.deepEqual([convert.revision,convert.snapshotId,convert.effectiveOn,convert.knownAt],[2,'snapshot-1','2026-11-05','2026-11-05T18:00:00Z'],'the conversion runs in the view the tables were read in');
 // Opening the superseded revision in the list leaves the converter unchosen, not on another revision or table.
 await evaluate(`[...document.querySelectorAll('#host .tabulator-row.openable-row')].find(r=>r.textContent.includes('Rev 1')).click()`);
 await waitFor(evaluate,"document.body.textContent.includes('Desk FX EOD · Revision 1')");
 assert.deepEqual(await evaluate(`(s=>[s.value,s.selectedOptions[0].textContent])(document.querySelector('[data-fx="convert-table"]'))`),['','Choose an FX table…']);
 assert.deepEqual(await evaluate(converterTables),['Choose an FX table…','Desk FX EOD (Rev 2 · spot Nov 5, 2026)']);
 await evaluate(`document.querySelector('[data-fx-tab="dated-cash"]').click()`);
 await waitFor(evaluate,"!!document.querySelector('[data-fx=\"cash-table\"]')");
 assert.deepEqual(await evaluate(`[...document.querySelector('[data-fx="cash-table"]').options].map(o=>o.textContent)`),['Choose an FX table…','Desk FX EOD (Rev 2)']);
 assert.doesNotMatch(await evaluate('document.body.textContent'),/in_force|effective_later|superseded/);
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

  // The table chosen in the list (desk_fx_alt is latest[0] by code sort, index 1 in fxTables) does not choose the
  // dated-cash table, and reloading to a subset without reset() reconciles stale selectedTableKey.
  const twoTables={...${JSON.stringify(fxWorkspaceFixture())},fxTables:[
   ${JSON.stringify(fxWorkspaceFixture().fxTables[0])},
   {...${JSON.stringify(fxWorkspaceFixture().fxTables[0])},tableId:'40000000-0000-4000-8000-000000000002',id:'40000000-0000-4000-8000-000000000022',code:'desk_fx_alt',name:'Desk FX Alt',revision:2},
  ]};
  current=twoTables;
  await ui.load();
  document.querySelector('[data-fx-tab="dated-cash"]').click();
  const cashSelected=document.querySelector('[data-fx="cash-table"]').value;
  document.querySelector('[data-fx-tab="tables"]').click();
  // Reload directly to a response that no longer contains desk_fx_alt (without calling reset()).
  current=${JSON.stringify(fxWorkspaceFixture())};
  await ui.load();
  const reconciledHasDetail=document.body.textContent.includes('Desk FX EOD · Revision 1');
  const reconciledConvValue=document.querySelector('[data-fx="convert-table"]').value;
  return{emptyMsg,writerHasEditor,readerHasEditor,convOptions,cashOptions,convertError,cashSelected,reconciledHasDetail,reconciledConvValue};
 })()`);
 assert.equal(res.emptyMsg,true);
 assert.equal(res.writerHasEditor,true,'authorized writers must see the FX table authoring form even when no FX tables exist yet');
 assert.equal(res.readerHasEditor,false,'read-only actors must not see the FX table authoring form');
 assert.deepEqual(res.convOptions,[{text:'No FX tables available',value:''}]);
 assert.deepEqual(res.cashOptions,[{text:'No FX tables available',value:''}]);
 assert.equal(res.convertError,'Select an FX table first.');
 assert.equal(res.cashSelected,'','with no saved default the dated-cash FX table starts unchosen, not on the table chosen in the list (D644)');
 assert.equal(res.reconciledHasDetail,true,'reloading without reset() must reconcile stale selectedTableKey to available table');
 assert.equal(res.reconciledConvValue,'40000000-0000-4000-8000-000000000001:1');
}));
