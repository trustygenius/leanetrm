import test from 'node:test';
import assert from 'node:assert/strict';
import {browserAvailable,browserTestTimeout,withBrowserPage} from './browser-page.mjs';

const browser={skip:!browserAvailable,timeout:browserTestTimeout};
// As in the header, the FX table sits in a panel that may be closed.
const page=body=>withBrowserPage('<div id="currency"></div><details id="panel"><summary>As of details</summary><div id="table"></div></details>',body);
const desk='40000000-0000-4000-8000-000000000001',month='40000000-0000-4000-8000-000000000002';
// Two FX tables, the first with two revisions, as an FX workspace read lists them, each with its standing in the view (D647).
const setup=`(async()=>{window.calls=[];window.failRead=null;window.view={snapshotId:'close 1',knownAt:null};window.changes=0;
 window.workspace={referenceRevision:{catalogId:'c',revisionId:'r'},currencies:[{code:'eur',displayCode:'EUR',name:'Euro'},{code:'usd',displayCode:'USD',name:'US Dollar'}],
  fxTables:[{tableId:'${desk}',revision:1,name:'Desk FX',standing:'superseded'},{tableId:'${desk}',revision:2,name:'Desk FX EOD',standing:'in_force'},
   {tableId:'${month}',revision:1,name:'Month-end rates',standing:'in_force'}],
  policies:{numerical:'n',currentPv:'p'},reportingDefault:null};
 window.api=async(path,body)=>{calls.push(path);if(body)window.lastBody=body;if(path==='fx/tables/paths')return {pathsByCurrency:[]};if(failRead)throw Object.assign(Error('unavailable'),{status:failRead});return structuredClone(workspace);};
 const module=await import('/reporting-context.js');Object.assign(window,module);
 window.header=setupHeaderReporting({currency:document.querySelector('#currency'),table:document.querySelector('#table')},
  {api,view:()=>window.view,changed:()=>{window.changes++;}});
 window.control=label=>[...document.querySelectorAll('label')].find(e=>e.firstChild.textContent===label)?.querySelector('select');
 window.field=label=>[...document.querySelectorAll('label')].find(e=>e.firstChild.textContent===label);
 window.options=label=>[...control(label).options].map(o=>o.textContent);
 window.pick=(label,value)=>{const c=control(label);c.value=value;c.dispatchEvent(new Event('change'));};
 window.note=()=>document.querySelector('#table .field-help').textContent;})()`;

test('the header starts on the saved default, names tables without revisions and reads the view it shows',browser,()=>page(async evaluate=>{
 await evaluate(setup);
 await evaluate(`workspace.reportingDefault={currency:'eur',tableId:'${desk}',revision:2,unavailable:null};view={snapshotId:'close 2',knownAt:'2026-01-02T10:00:00Z'};header.load(true)`);
 assert.deepEqual(await evaluate('calls'),['fx/workspace?snapshotId=close+2&knowledgeMode=at&knownAt=2026-01-02T10%3A00%3A00Z']);
 assert.deepEqual(await evaluate("options('Reporting currency')"),['Native currencies','EUR','USD']);
 assert.equal(await evaluate("control('Reporting currency').value"),'eur');
 assert.deepEqual(await evaluate("options('FX table')"),['Choose an FX table…','Desk FX EOD','Month-end rates']);
 assert.equal(await evaluate("control('FX table').value"),desk);
 assert.deepEqual(await evaluate('header.current()'),{state:'read',choice:{currency:'eur',tableId:desk},chosen:false,gap:''});
 assert.match(await evaluate('note()'),/Starts on your default reporting currency and FX table/);
 assert.doesNotMatch(await evaluate('document.body.textContent'),/40000000|Rev \d/);
}));

test('without a default the header reports in native currencies and asks for a table once a currency is chosen',browser,()=>page(async evaluate=>{
 await evaluate(setup);await evaluate('header.load(true)');
 assert.equal(await evaluate("control('Reporting currency').value"),'');
 assert.equal(await evaluate("field('FX table').hidden"),true);
 assert.deepEqual(await evaluate('header.current()'),{state:'read',choice:null,chosen:false,gap:''});
 await evaluate("pick('Reporting currency','usd')");
 assert.equal(await evaluate("field('FX table').hidden"),false);
 assert.equal(await evaluate("document.querySelector('#panel').open"),true,'the panel holding the FX table opens to ask for one');
 assert.equal(await evaluate("control('FX table').value"),'','no table is picked for the person');
 assert.deepEqual(await evaluate('header.current().choice'),{currency:'usd',tableId:''},'a currency without a table is stated as such, never as native');
 await evaluate(`pick('FX table','${month}')`);
 assert.deepEqual(await evaluate('header.current()'),{state:'read',choice:{currency:'usd',tableId:month},chosen:true,gap:''});
 assert.equal(await evaluate('changes'),2,'each change is announced');
}));

test('a choice stays across views until reload, is named where a view does not list it, and Use my default returns to the default',browser,()=>page(async evaluate=>{
 await evaluate(setup);
 await evaluate(`workspace.reportingDefault={currency:'eur',tableId:'${desk}',revision:2,unavailable:null};header.load(true)`);
 await evaluate("pick('Reporting currency','usd')");
 assert.equal(await evaluate("document.querySelector('#panel').open"),false,'with a table already chosen the panel stays as it was');
 await evaluate(`pick('FX table','${month}')`);
 await evaluate(`workspace.fxTables=workspace.fxTables.filter(t=>t.tableId!=='${month}');view={snapshotId:'close 3',knownAt:null};header.load(true)`);
 assert.equal(await evaluate("control('FX table').value"),month);
 assert.equal(await evaluate("control('FX table').selectedOptions[0].textContent"),'Month-end rates · no revision in force in this view','the chosen table is named');
 await evaluate(`workspace.currencies=workspace.currencies.filter(c=>c.code!=='usd');view={snapshotId:'close 4',knownAt:null};header.load(true)`);
 assert.equal(await evaluate("control('Reporting currency').selectedOptions[0].textContent"),'USD · not defined in this view','the chosen currency is named');
 assert.equal(await evaluate("control('FX table').selectedOptions[0].textContent"),'Month-end rates · no revision in force in this view','and stays named in a later view');
 // A choice made in the header stands where the header cannot read its own view: only the default it starts on is unknown.
 await evaluate("failRead=503;view={snapshotId:'close 5',knownAt:null};header.load(true)");
 assert.deepEqual(await evaluate('header.current()'),{state:'unknown',choice:{currency:'usd',tableId:month},chosen:true,gap:''});
 assert.deepEqual(await evaluate("headerPlan(header.current())"),{currency:'usd',tableId:month});
 await evaluate("failRead=null;header.load(true)");
 assert.deepEqual(await evaluate('header.current().choice'),{currency:'usd',tableId:month});
 const restore=await evaluate("[...document.querySelectorAll('#table button')].find(b=>b.textContent==='Use my default').hidden");
 assert.equal(restore,false);
 await evaluate("[...document.querySelectorAll('#table button')].find(b=>b.textContent==='Use my default').click()");
 assert.deepEqual(await evaluate('header.current()'),{state:'read',choice:{currency:'eur',tableId:desk},chosen:false,gap:''});
}));

test('a default the view cannot offer starts nothing and says why where it shows; a failed read leaves the currency unknown',browser,()=>page(async evaluate=>{
 await evaluate(setup);
 await evaluate(`workspace.reportingDefault={currency:'eur',tableId:'${month}',revision:null,unavailable:'table'};header.load(true)`);
 assert.deepEqual(await evaluate('header.current()'),{state:'read',choice:null,chosen:false,gap:'your default FX table has no revision in force in this view'});
 assert.equal(await evaluate("control('Reporting currency').selectedOptions[0].textContent"),'Native currencies · default unavailable','the visible field says the default is not in use');
 assert.match(await evaluate('note()'),/Your default FX table has no revision in force in this view, so nothing is preselected/);
 assert.equal(await evaluate("headerPlan(header.current())"),null,'pages report in native currencies and name the gap');
 await evaluate('failRead=503;header.load(true,true)');
 assert.deepEqual(await evaluate('header.current()'),{state:'unknown',choice:null,chosen:false,gap:''});
 assert.match(await evaluate('note()'),/FX tables could not be read/);
 assert.match(await evaluate("headerPlan(header.current())"),/your default reporting currency is not known/,'an unknown default is not native currencies');
 assert.equal(await evaluate("control('Reporting currency').selectedOptions[0].textContent"),'Default not known','the field does not show a currency it does not know');
 assert.equal(await evaluate("field('FX table').hidden"),true);
 // Only a refusal of access is an answer; another failure, whatever its status, leaves the default unknown.
 await evaluate('failRead=404;header.load(true)');
 assert.equal(await evaluate('header.current().state'),'unknown','a view whose read did not succeed is read again');
 await evaluate('failRead=403;header.load(true)');
 assert.deepEqual(await evaluate('header.current()'),{state:'refused',choice:null,chosen:false,gap:''});
 assert.equal(await evaluate("control('Reporting currency').value"),'');
 assert.equal(await evaluate("control('Reporting currency').disabled"),true,'with the FX tables refused there is nothing to choose');
 await evaluate('failRead=null;header.load(true).then(()=>header.load(true))');
 assert.equal(await evaluate('calls.length'),5,'a view already read is not read again');
 assert.equal(await evaluate("control('Reporting currency').disabled"),false);
 await evaluate('header.load(false)');
 assert.deepEqual(await evaluate('header.current()'),{state:'refused',choice:null,chosen:false,gap:''},'without market data the header reports in native currencies');
}));

test('a refusal ends a choice made in the header, and an explicit native choice stands where the header cannot read',browser,()=>page(async evaluate=>{
 await evaluate(setup);await evaluate('header.load(true)');
 await evaluate(`pick('Reporting currency','eur');pick('FX table','${desk}')`);
 await evaluate("failRead=403;view={snapshotId:'close 2',knownAt:null};header.load(true)");
 assert.deepEqual(await evaluate('header.current()'),{state:'refused',choice:null,chosen:false,gap:''});
 await evaluate("failRead=503;view={snapshotId:'close 3',knownAt:null};header.load(true)");
 await evaluate("pick('Reporting currency','')");
 assert.deepEqual(await evaluate('header.current()'),{state:'unknown',choice:null,chosen:true,gap:''},'native currencies can be chosen where the default is not known');
 assert.equal(await evaluate("options('Reporting currency').includes('Default not known')"),false);
 await evaluate("failRead=null;header.load(true)");
 await evaluate("failRead=503;view={snapshotId:'close 4',knownAt:null};header.load(true)");
 assert.deepEqual(await evaluate('header.current()'),{state:'unknown',choice:null,chosen:true,gap:''});
 assert.equal(await evaluate("headerPlan(header.current())"),null,'native currencies chosen in the header need no read');
}));

test('a default saved elsewhere is read again where the view is unchanged',browser,()=>page(async evaluate=>{
 await evaluate(setup);
 await evaluate(`workspace.reportingDefault={currency:'eur',tableId:'${desk}',revision:2,unavailable:null};header.load(true)`);
 await evaluate(`workspace.reportingDefault={currency:'usd',tableId:'${month}',revision:1,unavailable:null};header.defaultChanged();header.load(true)`);
 assert.deepEqual(await evaluate('header.current().choice'),{currency:'usd',tableId:month});
 assert.equal(await evaluate('calls.length'),2);
}));

test('a view resolves a choice to the revision of its table in force there, or says why it cannot (D647)',browser,()=>page(async evaluate=>{
 await evaluate(setup);
 await evaluate(`workspace.fxTables.push({tableId:'${desk}',revision:3,name:'Desk FX next day',standing:'effective_later'})`);
 assert.deepEqual(await evaluate(`resolveReporting({currency:'eur',tableId:'${desk}'},workspace)`),
  {currency:'eur',currencyLabel:'EUR',tableId:desk,revision:2,tableName:'Desk FX EOD'});
 assert.equal(await evaluate('resolveReporting(null,workspace)'),null);
 assert.equal(await evaluate(`resolveReporting({currency:'eur',tableId:''},workspace)`),'no FX table is chosen in the header');
 assert.equal(await evaluate(`resolveReporting({currency:'gbp',tableId:'${desk}'},workspace)`),'the reporting currency is not defined in this view');
 assert.equal(await evaluate(`resolveReporting({currency:'eur',tableId:'${month}'},{...workspace,fxTables:[]})`),'the FX table is not known in this view');
 assert.equal(await evaluate(`resolveReporting({currency:'eur',tableId:'${month}'},{...workspace,fxTables:[{tableId:'${month}',revision:1,name:'Month-end rates',standing:'effective_later'}]})`),
  'the FX table has no revision in force in this view');
}));

test('the header offers only tables with a revision in force, and a selection suggests paths in the view it was read in',browser,()=>page(async evaluate=>{
 await evaluate(setup);
 await evaluate(`workspace.fxTables=workspace.fxTables.map(t=>t.tableId==='${month}'?{...t,standing:'effective_later'}:t);header.load(true)`);
 assert.deepEqual(await evaluate("options('FX table')"),['Choose an FX table…','Desk FX EOD']);
 await evaluate(`(async()=>{const view=await readFxView(api,'close 4','2026-01-02T10:00:00Z');
  await reportingSelection(api,view,resolveReporting({currency:'eur',tableId:'${desk}'},view),'2026-01-02T10:00:00Z');})()`);
 assert.deepEqual(await evaluate('lastBody'),{tableId:desk,revision:2,reportingCurrency:'eur',snapshotId:'close 4',knownAt:'2026-01-02T10:00:00Z',knowledgeMode:'at'});
}));

test('a kept choice keeps its own name however it was chosen, and a failed read can be read again here',browser,()=>page(async evaluate=>{
 await evaluate(setup);
 await evaluate(`workspace.reportingDefault={currency:'eur',tableId:'${desk}',revision:2,unavailable:null};header.load(true)`);
 // Only the table is changed: the currency it started on is still named where a later view does not define it.
 await evaluate(`pick('FX table','${month}')`);
 await evaluate(`workspace.currencies=workspace.currencies.filter(c=>c.code!=='eur');workspace.fxTables=workspace.fxTables.filter(t=>t.tableId!=='${month}');view={snapshotId:'close 2',knownAt:null};header.load(true)`);
 assert.equal(await evaluate("control('Reporting currency').selectedOptions[0].textContent"),'EUR · not defined in this view');
 assert.equal(await evaluate("control('FX table').selectedOptions[0].textContent"),'Month-end rates · no revision in force in this view');
 // Choosing again around a kept option does not stack its words.
 await evaluate("pick('Reporting currency','eur');view={snapshotId:'close 3',knownAt:null};header.load(true)");
 assert.equal(await evaluate("control('FX table').selectedOptions[0].textContent"),'Month-end rates · no revision in force in this view');
 assert.equal(await evaluate("control('Reporting currency').selectedOptions[0].textContent"),'EUR · not defined in this view');
 const again="[...document.querySelectorAll('#table button')].find(b=>b.textContent==='Read the FX tables again')";
 assert.equal(await evaluate(`${again}.hidden`),true);
 await evaluate("failRead=503;view={snapshotId:'close 4',knownAt:null};header.load(true)");
 assert.equal(await evaluate(`${again}.hidden`),false,'a read that failed can be read again where it is shown');
 await evaluate(`failRead=null;changes=0;${again}.click();new Promise(r=>setTimeout(r,50))`);
 assert.equal(await evaluate('header.current().state'),'read');
 assert.equal(await evaluate('changes'),1,'the pages are told');
}));

// Another person, or a person without access, must see nothing of what the header read before: no table name or
// identifier in the page, in a disabled option or in the choice a page would send.
const other='40000000-0000-4000-8000-000000000003';
const holdReads=`window.held=[];window.holding=false;const answer=api;window.api=async path=>{if(!holding)return answer(path);
 return new Promise((resolve,reject)=>held.push({path,resolve:()=>answer(path).then(resolve,reject)}));};
 window.header=setupHeaderReporting({currency:document.querySelector('#currency'),table:document.querySelector('#table')},
  {api:(...a)=>window.api(...a),view:()=>window.view,changed:()=>{window.changes++;}});`;
const leaked=`(()=>{const html=document.body.innerHTML;return ['Desk FX','Month-end','${desk}','${month}'].filter(t=>html.includes(t));})()`;
const placeholders=async evaluate=>{
 assert.deepEqual(await evaluate("options('Reporting currency').filter(t=>t!=='Default not known')"),['Native currencies']);
 assert.deepEqual(await evaluate("options('FX table')"),['Choose an FX table…']);
 assert.deepEqual(await evaluate(leaked),[]);
};
const chooseAsA=`workspace.reportingDefault={currency:'eur',tableId:'${desk}',revision:2,unavailable:null};await header.load(true);pick('Reporting currency','usd');pick('FX table','${month}')`;

test('a change of person clears the earlier person\'s tables and choice at once, and a failed read for the next reveals none of them',browser,()=>page(async evaluate=>{
 await evaluate(setup);await evaluate(`(async()=>{${chooseAsA}})()`);
 assert.equal(await evaluate("control('FX table').value"),month);
 await evaluate('header.forget()');
 await placeholders(evaluate);
 assert.equal(await evaluate('header.current().choice'),null);
 // The next person's read fails: the field asks, and choosing a currency offers nothing the earlier person was offered.
 await evaluate("failRead=503;header.load(true)");
 assert.equal(await evaluate('header.current().state'),'unknown');
 await evaluate("pick('Reporting currency','usd')");
 assert.equal(await evaluate("control('Reporting currency').value"),'','a currency the next person was never offered cannot be chosen');
 await placeholders(evaluate);
 assert.equal(await evaluate('header.current().choice'),null);
 // The next person's own tables, once read.
 await evaluate(`failRead=null;workspace.fxTables=[{tableId:'${other}',revision:1,name:'Other desk rates',standing:'in_force'}];workspace.reportingDefault=null;header.load(true,true)`);
 assert.deepEqual(await evaluate("options('FX table')"),['Choose an FX table…','Other desk rates']);
 assert.deepEqual(await evaluate(leaked),[]);
}));

test('a refusal or a loss of access replaces both fields with placeholders, and a missing view shows none of the earlier tables',browser,()=>page(async evaluate=>{
 await evaluate(setup);await evaluate(`(async()=>{${chooseAsA}})()`);
 await evaluate("failRead=403;header.load(true,true)");
 assert.equal(await evaluate('header.current().state'),'refused');
 await placeholders(evaluate);
 await evaluate(`failRead=null;(async()=>{${chooseAsA}})()`);
 assert.equal(await evaluate("control('FX table').value"),month);
 await evaluate('header.load(false)');
 await placeholders(evaluate);
 assert.equal(await evaluate('header.current().choice'),null);
 await evaluate(`(async()=>{${chooseAsA}})()`);
 await evaluate('header.forget();view=null;header.load(true)');
 assert.equal(await evaluate('header.current().state'),'unread');
 await placeholders(evaluate);
}));

test('the earlier person\'s read that arrives after a change of person changes nothing',browser,()=>page(async evaluate=>{
 await evaluate(setup);await evaluate(holdReads);
 await evaluate(`workspace.reportingDefault={currency:'eur',tableId:'${desk}',revision:2,unavailable:null};holding=true;void header.load(true);0`);
 await evaluate('header.forget()');
 await evaluate(`holding=false;workspace.fxTables=[{tableId:'${other}',revision:1,name:'Other desk rates',standing:'in_force'}];workspace.reportingDefault=null;header.load(true)`);
 await evaluate(`workspace.fxTables=[{tableId:'${desk}',revision:2,name:'Desk FX EOD',standing:'in_force'}];held[0].resolve();new Promise(r=>setTimeout(r,50))`);
 assert.deepEqual(await evaluate("options('FX table')"),['Choose an FX table…','Other desk rates']);
 assert.equal(await evaluate("control('Reporting currency').value"),'');
 assert.deepEqual(await evaluate(leaked),[]);
}));
