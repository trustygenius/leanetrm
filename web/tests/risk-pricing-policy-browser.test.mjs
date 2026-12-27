import test from 'node:test';
import assert from 'node:assert/strict';
import {readFile} from 'node:fs/promises';
import {browserAvailable,browserTestTimeout,withBrowserPage} from './browser-page.mjs';

const markup=(await readFile(new URL('../src/index.html',import.meta.url),'utf8')).replace(/<script\b[^>]*>[\s\S]*?<\/script>/g,'');
const browser={skip:!browserAvailable,timeout:browserTestTimeout};
const setup=`(async()=>{
 window.calls=[];window.failures=[];window.catalogs=[];window.nativeOffered=true;
 const context={contextId:'synthetic-context',knownAt:'2026-01-01T00:00:00Z',knownThrough:1,effectiveOn:'2026-01-01'};
 window.basePolicy={implementation:'synthetic-base',gasOwned:null};
 window.nativePolicy={implementation:'synthetic-base',gasOwned:{implementation:'synthetic-native',source:'exact-owned-mark'}};
 const target={id:'synthetic-target',label:'Synthetic contract',coordinate:'market_quote',kind:'contract',unit:'USD',priceUnit:{},factor:{coordinate:'market_quote',target:{}},
  shockDefault:{status:'missing',size:null,reason:'Synthetic curve without a default shock.',sources:[]}};
 window.api=async(path,body)=>{
  calls.push({path,body});
  if(path==='portfolio/risk/setup')return{selectedPricingPolicyId:'base',pricingPolicies:[{id:'base',label:'Contractual positions',pricingPolicy:basePolicy,wholeBooksOnly:false},...(body.tradeIds===null&&nativeOffered?[{id:'native-gas-v1',label:'Contractual positions and native gas ownership',pricingPolicy:nativePolicy,wholeBooksOnly:true}]:[])]};
  if(path==='trading/directory')return{kind:'directory',asOf:'2026-01-01T00:00:00Z',context,books:[{id:'book',name:'Synthetic book',portfolio_id:'portfolio',portfolio:'Synthetic portfolio'}]};
  if(path==='portfolio/risk/scope')return{trades:[{tradeId:'trade',bookId:'book',tradeReference:'T-1',product:'physical_gas_park_loan',available:true}],selectedTrades:[],total:1,allAvailable:true,nextOffset:null,contextId:context.contextId,snapshotId:'synthetic-snapshot',maxSelectedTrades:256};
  if(path==='portfolio/risk/jobs'){
   if(!body)return[];
   throw Error('Synthetic lost submission acknowledgement');
  }
  if(path.includes('/archive?'))return{items:[],next:null};
  if(path.startsWith('fx/workspace')){if(window.holdFx)await new Promise(resolve=>{window.releaseFx=resolve;});return{referenceRevision:{catalogId:'catalog',revisionId:'ref'},context:{effectiveOn:'2026-01-01',knownAt:context.knownAt},
   currencies:[{code:'eur',displayCode:'EUR',name:'Euro'},{code:'usd',displayCode:'USD',name:'US Dollar'}],
   fxTables:[{tableId:'desk',revision:1,name:'Desk FX',standing:'superseded'},{tableId:'desk',revision:3,name:'Desk FX EOD',standing:'in_force'}],policies:{numerical:'numerical',currentPv:'value'},reportingDefault:null};}
  if(path==='fx/tables/paths')return{pathsByCurrency:[{currencyCode:'usd',suggestedPaths:[{legs:[{baseCurrency:'eur',quoteCurrency:'usd',inverse:true}]}]}]};
  if(path==='portfolio/risk/catalog'){
   catalogs.push(body);
   return{context,asOf:'2026-01-01T00:00:00Z',limits:{maxHoldingsBumps:16,maxBooksBumps:64,maxStress:4,maxParts:4},scenarioTargets:[target],heldContractTargets:[target.id],heldCurveTargets:[],heldContractsWithoutTarget:[],heldCurvesWithoutTarget:[],excludedPositions:[],bumpConvention:'synthetic',stressConvention:'synthetic',convention:'synthetic',numericalPolicy:'synthetic',pricingPolicy:body.pricingPolicy??basePolicy};
  }
  throw Error('Unexpected '+path);
 };
 window.until=async test=>{for(let i=0;i<300&&!test();i++)await new Promise(resolve=>setTimeout(resolve,10));if(!test())throw Error('Risk choice did not settle');};
 document.querySelector('#risk-page').hidden=false;
 window.risk=(await import('/risk-workspace.js')).setupRiskWorkspace({api,
  act:async work=>{try{await work();}catch(error){failures.push(error.message);}},busy:()=>false,zone:()=> 'UTC',identity:()=> 'synthetic-reader',canRun:()=>true,canRecordShockDefaults:()=>false,
  instant:value=>value,source:()=>({snapshotId:'synthetic-snapshot'}),convention:()=>null,frames:()=>[],changed(){},view(){},
  reporting:()=>window.header??{state:'read',choice:null,chosen:false,gap:''}});
 await risk.load();risk.showView('risk-scenarios');await until(()=>catalogs.length===1);risk.sync();
})()`;

test('Risk explicitly selects an opaque native pricing policy and retains it in an uncertain original submission',browser,()=>withBrowserPage(markup,async evaluate=>{
 await evaluate(setup);
 assert.deepEqual(await evaluate("[...document.querySelector('#risk-workspace-pricing-policy').options].filter(option=>option.value).map(option=>[option.value,option.textContent])"),[['base','Contractual positions'],['native-gas-v1','Contractual positions and native gas ownership']]);
 assert.deepEqual(await evaluate('catalogs[0].pricingPolicy'),await evaluate('basePolicy'));
 await evaluate("(async()=>{document.querySelector('#risk-workspace-results').textContent='Synthetic previous result';const policy=document.querySelector('#risk-workspace-pricing-policy');policy.value='native-gas-v1';policy.dispatchEvent(new Event('change',{bubbles:true}));await until(()=>catalogs.length===2);})()");
 assert.deepEqual(await evaluate('catalogs[1].pricingPolicy'),await evaluate('nativePolicy'));
 assert.equal(await evaluate("document.querySelector('#risk-workspace-results').textContent.includes('Synthetic previous result')"),false);
 await evaluate("(async()=>{document.querySelector('#workspace-risk-report input[name=risk-choice][value=held]').click();await until(()=>document.querySelector('#workspace-risk-defaults .openable-row'));document.querySelector('#workspace-risk-defaults .openable-row').dispatchEvent(new KeyboardEvent('keydown',{key:'Enter',bubbles:true}));const size=document.querySelector('#workspace-risk-factor-override');size.value='0.1';size.dispatchEvent(new Event('input',{bubbles:true}));document.querySelector('#workspace-risk-form').requestSubmit(document.querySelector('#workspace-risk-queue'));await until(()=>!!sessionStorage.getItem('openetrm.risk.workspace.submission.synthetic-reader'));})()");
 const retained=await evaluate("JSON.parse(sessionStorage.getItem('openetrm.risk.workspace.submission.synthetic-reader'))");
 assert.deepEqual(retained.parts[0].request.pricingPolicy,await evaluate('nativePolicy'));
 assert.deepEqual(retained.parts[0].command.body.request.pricingPolicy,await evaluate('nativePolicy'));
 await evaluate('risk.sync()');
 assert.equal(await evaluate("document.querySelector('#risk-workspace-pricing-policy').disabled"),true,'an uncertain submission keeps its exact policy until recovered');
}));

test('a chosen pricing policy survives refresh only while its complete backend choice remains available',browser,()=>withBrowserPage(markup,async evaluate=>{
 await evaluate(setup);
 await evaluate("(async()=>{const policy=document.querySelector('#risk-workspace-pricing-policy');policy.value='native-gas-v1';policy.dispatchEvent(new Event('change',{bubbles:true}));await until(()=>catalogs.length===2);await risk.load();risk.showView('risk-scenarios');await until(()=>catalogs.length===3);})()");
 assert.equal(await evaluate("document.querySelector('#risk-workspace-pricing-policy').value"),'native-gas-v1');
 assert.deepEqual(await evaluate('catalogs.at(-1).pricingPolicy'),await evaluate('nativePolicy'));
 await evaluate('nativeOffered=false;risk.load()');
 await evaluate('risk.sync()');
 assert.equal(await evaluate("document.querySelector('#risk-workspace-pricing-policy').value"),'');
 assert.equal(await evaluate("document.querySelector('#risk-jobs-new').disabled"),true);
 assert.match(await evaluate("document.querySelector('#risk-workspace-pricing-help').textContent"),/unavailable.*choose/i);
 assert.equal(await evaluate('catalogs.length'),3,'removing an offered policy cannot silently read a base-policy catalog');
}));

test('changing pricing policy rereads the active static VaR catalog with that same opaque choice',browser,()=>withBrowserPage(markup,async evaluate=>{
 await evaluate(setup);
 await evaluate("(async()=>{document.querySelector('#risk-workspace-editor').open=false;risk.showView('risk-var');await until(()=>catalogs.length===2);const policy=document.querySelector('#risk-workspace-pricing-policy');policy.value='native-gas-v1';policy.dispatchEvent(new Event('change',{bubbles:true}));await until(()=>catalogs.length===3);})()");
 assert.deepEqual(await evaluate('catalogs.at(-1).pricingPolicy'),await evaluate('nativePolicy'));
}));

test('a whole-book native ownership policy never widens an individual trade selection',browser,()=>withBrowserPage(markup,async evaluate=>{
 await evaluate(setup);
 await evaluate("(async()=>{const policy=document.querySelector('#risk-workspace-pricing-policy');policy.value='native-gas-v1';policy.dispatchEvent(new Event('change',{bubbles:true}));await until(()=>catalogs.length===2);const mode=document.querySelector('#risk-workspace-trade-mode');mode.value='selected';mode.dispatchEvent(new Event('change',{bubbles:true}));await until(()=>document.querySelector('#risk-workspace-pricing-help').textContent.includes('whole books'));risk.sync();})()");
 const before=await evaluate('catalogs.length');
 assert.equal(await evaluate('catalogs.length'),before,'an incompatible policy cannot read a widened catalog');
 assert.equal(await evaluate("document.querySelector('#risk-workspace-trade-mode').value"),'selected');
 assert.equal(await evaluate("document.querySelector('#risk-jobs-new').disabled"),true);
 assert.match(await evaluate("document.querySelector('#risk-workspace-pricing-help').textContent"),/whole books/i);
 await evaluate("(async()=>{const trades=document.querySelector('#risk-workspace-trades');trades.options[0].selected=true;trades.dispatchEvent(new Event('change',{bubbles:true}));await until(()=>calls.filter(call=>call.path==='portfolio/risk/setup').length===3);await new Promise(resolve=>setTimeout(resolve,20));const policy=document.querySelector('#risk-workspace-pricing-policy');policy.value='base';policy.dispatchEvent(new Event('change',{bubbles:true}));await until(()=>catalogs.length===3);})()");
 assert.deepEqual(await evaluate('catalogs.at(-1).tradeIds'),['trade']);
 assert.deepEqual(await evaluate('catalogs.at(-1).pricingPolicy'),await evaluate('basePolicy'));
}));

// The submission of the held-contract run, as the first test makes it.
const queueHeld="(async()=>{document.querySelector('#workspace-risk-report input[name=risk-choice][value=held]').click();await until(()=>document.querySelector('#workspace-risk-defaults .openable-row'));"+
 "document.querySelector('#workspace-risk-defaults .openable-row').dispatchEvent(new KeyboardEvent('keydown',{key:'Enter',bubbles:true}));const size=document.querySelector('#workspace-risk-factor-override');size.value='0.1';"+
 "size.dispatchEvent(new Event('input',{bubbles:true}));document.querySelector('#workspace-risk-form').requestSubmit(document.querySelector('#workspace-risk-queue'));"+
 "await until(()=>!!sessionStorage.getItem('openetrm.risk.workspace.submission.synthetic-reader')||failures.length);})()";
const retainedRequest="JSON.parse(sessionStorage.getItem('openetrm.risk.workspace.submission.synthetic-reader'))?.parts[0].request";

test('a sensitivity run sends the header\'s reporting currency at the table revision in force in the Risk scope\'s view, with paths suggested there',browser,()=>withBrowserPage(markup,async evaluate=>{
 await evaluate(setup);
 await evaluate("header={state:'read',choice:{currency:'eur',tableId:'desk'},chosen:false,gap:''}");
 await evaluate(queueHeld);
 assert.deepEqual(await evaluate(`${retainedRequest}.reportingFx`),{currency:{code:'eur',revision:{catalogId:'catalog',revisionId:'ref'}},numericalPolicy:'numerical',valuePolicy:'value',paths:[],
  table:{tableId:'desk',revision:3,paths:[{currency:{code:'usd',revision:{catalogId:'catalog',revisionId:'ref'}},legs:[{baseCurrency:'eur',quoteCurrency:'usd',inverse:true}]}]}});
 assert.equal(await evaluate("calls.find(c=>c.path.startsWith('fx/workspace')).path"),'fx/workspace?snapshotId=synthetic-snapshot&knowledgeMode=at&knownAt=2026-01-01T00%3A00%3A00Z');
 assert.equal(await evaluate("calls.find(c=>c.path==='fx/tables/paths').body.snapshotId"),'synthetic-snapshot');
}));

test('a header in native currencies sends no reporting currency',browser,()=>withBrowserPage(markup,async evaluate=>{
 await evaluate(setup);
 await evaluate(queueHeld);
 assert.equal(await evaluate(`'reportingFx' in ${retainedRequest}`),false);
 assert.equal(await evaluate("calls.some(c=>c.path.startsWith('fx/'))"),false);
}));

test('a header choice the Risk scope cannot use is refused before anything is sent',browser,()=>withBrowserPage(markup,async evaluate=>{
 await evaluate(setup);
 await evaluate("header={state:'read',choice:{currency:'eur',tableId:'month-end'},chosen:true,gap:''}");
 await evaluate(queueHeld);
 assert.deepEqual(await evaluate('failures'),['The header\'s reporting currency cannot be used for this run: the FX table is not known in this view.']);
 assert.equal(await evaluate("sessionStorage.getItem('openetrm.risk.workspace.submission.synthetic-reader')"),null);
 assert.equal(await evaluate("calls.some(c=>c.path==='portfolio/risk/jobs'&&c.body)"),false);
}));

test('a run pressed again while the reporting currency is resolved is not sent twice',browser,()=>withBrowserPage(markup,async evaluate=>{
 await evaluate(setup);
 await evaluate("header={state:'read',choice:{currency:'eur',tableId:'desk'},chosen:false,gap:''};holdFx=true");
 await evaluate("(async()=>{document.querySelector('#workspace-risk-report input[name=risk-choice][value=held]').click();await until(()=>document.querySelector('#workspace-risk-defaults .openable-row'));"+
  "document.querySelector('#workspace-risk-defaults .openable-row').dispatchEvent(new KeyboardEvent('keydown',{key:'Enter',bubbles:true}));const size=document.querySelector('#workspace-risk-factor-override');size.value='0.1';"+
  "size.dispatchEvent(new Event('input',{bubbles:true}));const form=document.querySelector('#workspace-risk-form'),queue=document.querySelector('#workspace-risk-queue');"+
  "form.requestSubmit(queue);await until(()=>!!window.releaseFx);form.requestSubmit(queue);})()");
 assert.equal(await evaluate("document.querySelector('#workspace-risk-queue').disabled"),true,'the run cannot be pressed again while it is prepared');
 assert.equal(await evaluate("document.querySelector('#workspace-risk-progress').textContent"),'Resolving the reporting currency…');
 assert.equal(await evaluate("document.querySelector('#workspace-risk-job-history').disabled"),true,'nor another job opened over it');
 await evaluate("releaseFx();until(()=>!!sessionStorage.getItem('openetrm.risk.workspace.submission.synthetic-reader')||failures.length)");
 assert.equal(await evaluate("calls.filter(c=>c.path.startsWith('fx/workspace')).length"),1);
 assert.equal(await evaluate("calls.filter(c=>c.path==='portfolio/risk/jobs'&&c.body).length"),1);
}));

test('a header whose default is unknown stops a run until a currency or native is chosen there',browser,()=>withBrowserPage(markup,async evaluate=>{
 await evaluate(setup);
 await evaluate("header={state:'unknown',choice:null,chosen:false,gap:''}");
 await evaluate(queueHeld);
 assert.deepEqual(await evaluate('failures'),['The reporting currency is not known: the FX tables of the header could not be read, so your default reporting currency is not known. Choose a reporting currency, or Native currencies, in the header.']);
 assert.equal(await evaluate("calls.some(c=>c.path==='portfolio/risk/jobs'&&c.body)"),false);
 await evaluate("failures.length=0;header={state:'unknown',choice:null,chosen:true,gap:''}");
 await evaluate(queueHeld);
 // The synthetic jobs route never confirms a submission; the run itself was made, in native currencies.
 assert.deepEqual(await evaluate('failures'),['Synthetic lost submission acknowledgement']);
 assert.equal(await evaluate(`'reportingFx' in ${retainedRequest}`),false);
}));

test('a default the header cannot offer runs in native currencies and the run says why',browser,()=>withBrowserPage(markup,async evaluate=>{
 await evaluate(setup);
 await evaluate("header={state:'read',choice:null,chosen:false,gap:'your default FX table has no revision in force in this view'}");
 await evaluate(queueHeld);
 assert.equal(await evaluate(`'reportingFx' in ${retainedRequest}`),false);
 assert.match(await evaluate("sessionStorage.getItem('openetrm.risk.workspace.submission.synthetic-reader')"),/native currencies: your default FX table has no revision in force in this view/);
}));
