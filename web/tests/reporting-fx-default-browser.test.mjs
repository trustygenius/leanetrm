import test from 'node:test';
import assert from 'node:assert/strict';
import {browserAvailable,browserTestTimeout,withBrowserPage} from './browser-page.mjs';

const browser={skip:!browserAvailable,timeout:browserTestTimeout};
const page=body=>withBrowserPage('<div id="host"></div>',body);
const desk='40000000-0000-4000-8000-000000000001',month='40000000-0000-4000-8000-000000000002';
// Two FX tables, the first with two revisions, as an FX workspace read lists them: newest revision first.
const setup=`(async()=>{window.calls=[];window.failRead=false;window.snapshot='close 1';
 window.workspace={currencies:[{code:'eur',displayCode:'EUR',name:'Euro'},{code:'usd',displayCode:'USD',name:'US Dollar'}],
  fxTables:[{tableId:'${desk}',revision:2,name:'Desk FX EOD'},{tableId:'${desk}',revision:1,name:'Desk FX'},{tableId:'${month}',revision:1,name:'Month-end rates'}],reportingDefault:null};
 window.api=async(path,body)=>{calls.push({path,body});
  if(path.startsWith('fx/workspace')){if(failRead)throw Error('unavailable');return structuredClone(workspace);}
  if(path==='fx/reporting-default')return window.answer?answer(body):{default:body.currency===null?null:{currency:body.currency,tableId:body.tableId}};
  throw Error(path);};
 const {setupReportingDefaultFields,reportingDefaultStart,reportingDefaultNote}=await import('/reporting-fx-default.js');
 Object.assign(window,{reportingDefaultStart,reportingDefaultNote});
 window.fields=setupReportingDefaultFields(document.querySelector('#host'),{api,snapshotId:()=>window.snapshot});
 window.control=label=>[...document.querySelectorAll('#host label')].find(e=>e.firstChild.textContent===label)?.querySelector('select');
 window.field=label=>[...document.querySelectorAll('#host label')].find(e=>e.firstChild.textContent===label);
 window.options=label=>[...control(label).options].map(o=>o.textContent);
 window.pick=(label,value)=>{const c=control(label);c.value=value;c.dispatchEvent(new Event('change'));};
 window.saves=()=>calls.filter(c=>c.path==='fx/reporting-default').map(({body:{currency,tableId}})=>({currency,tableId}));
 window.requests=()=>calls.filter(c=>c.path==='fx/reporting-default').map(c=>c.body.requestId);
 window.outcome=async work=>{try{await work();return 'saved';}catch(error){return error.message;}};})()`;

test('the profile lists each currency and each FX table once by its newest name, and starts on no default',browser,()=>page(async evaluate=>{
 await evaluate(setup);await evaluate('fields.load(true)');
 assert.deepEqual(await evaluate("options('Default reporting currency')"),['No default','EUR · Euro','USD · US Dollar']);
 assert.equal(await evaluate("control('Default reporting currency').value"),'');
 assert.equal(await evaluate("field('Default FX table').hidden"),true,'a table is asked for only once a currency is chosen');
 await evaluate("pick('Default reporting currency','usd')");
 assert.equal(await evaluate("field('Default FX table').hidden"),false);
 assert.deepEqual(await evaluate("options('Default FX table')"),['Choose an FX table…','Desk FX EOD','Month-end rates']);
 assert.doesNotMatch(await evaluate("document.querySelector('#host').textContent"),/40000000|Rev \d/,'the default names a table, not a revision or an identifier');
}));

test('saving sends the currency and the table, and saving again without a change sends nothing',browser,()=>page(async evaluate=>{
 await evaluate(setup);await evaluate('fields.load(true)');
 await evaluate(`pick('Default reporting currency','usd');pick('Default FX table','${month}')`);
 assert.equal(await evaluate('outcome(()=>fields.save())'),'saved');
 assert.deepEqual(await evaluate('saves()'),[{currency:'usd',tableId:month}]);
 assert.equal(await evaluate('outcome(()=>fields.save())'),'saved');
 assert.equal(await evaluate('saves().length'),1,'an unchanged default is not saved again');
}));

test('a saved default is shown, a currency without a table is refused, and No default clears it',browser,()=>page(async evaluate=>{
 await evaluate(setup);
 await evaluate(`workspace.reportingDefault={currency:'eur',tableId:'${desk}',revision:2,unavailable:null};fields.load(true)`);
 assert.equal(await evaluate("control('Default reporting currency').value"),'eur');
 assert.equal(await evaluate("control('Default FX table').value"),desk);
 await evaluate("pick('Default FX table','')");
 assert.equal(await evaluate('outcome(()=>fields.save())'),'Choose a default FX table, or choose No default.');
 assert.equal(await evaluate('saves().length'),0);
 await evaluate("pick('Default reporting currency','')");
 assert.equal(await evaluate('outcome(()=>fields.save())'),'saved');
 assert.deepEqual(await evaluate('saves()'),[{currency:null,tableId:null}]);
}));

test('a saved default this view cannot offer is named as unavailable and stays saved until another is chosen',browser,()=>page(async evaluate=>{
 await evaluate(setup);
 await evaluate(`workspace.reportingDefault={currency:'usd',tableId:'40000000-0000-4000-8000-000000000009',revision:null,unavailable:'table'};fields.load(true)`);
 assert.deepEqual(await evaluate("options('Default FX table')"),['Choose an FX table…','Desk FX EOD','Month-end rates','Saved table unavailable · choose another']);
 assert.equal(await evaluate("control('Default FX table').selectedOptions[0].textContent"),'Saved table unavailable · choose another');
 assert.equal(await evaluate('outcome(()=>fields.save())'),'saved');
 assert.equal(await evaluate('saves().length'),0,'opening and saving the profile leaves an unavailable default as it was');
}));

test('a save the server did not confirm is reported and can be sent again',browser,()=>page(async evaluate=>{
 await evaluate(setup);await evaluate('fields.load(true)');
 await evaluate(`pick('Default reporting currency','usd');pick('Default FX table','${desk}');window.answer=()=>({default:null})`);
 assert.equal(await evaluate('outcome(()=>fields.save())'),'The default reporting currency was not confirmed. Retry Save preferences.');
 // A failure that does not say the choice was refused leaves it unknown whether it was saved: the same words, and the same retry.
 for(const failure of ["Error('connection lost')","Object.assign(Error('The FX operation outcome is unknown.'),{status:503})"]){
  await evaluate(`window.answer=()=>{throw ${failure};}`);
  assert.equal(await evaluate('outcome(()=>fields.save())'),'The default reporting currency was not confirmed. Retry Save preferences.');
 }
 // A refusal is the backend's own sentence.
 await evaluate("window.answer=()=>{throw Object.assign(Error('The chosen default FX table is not available to you. Choose a listed FX table.'),{status:422,code:'fx_reporting_default_table'});}");
 assert.equal(await evaluate('outcome(()=>fields.save())'),'The chosen default FX table is not available to you. Choose a listed FX table.');
 await evaluate('window.answer=undefined');
 assert.equal(await evaluate('outcome(()=>fields.save())'),'saved');
 assert.equal(await evaluate('saves().length'),5);
}));

test('a save whose reply was lost leaves the saved default unknown, so a later choice is sent even when it matches the earlier default',browser,()=>page(async evaluate=>{
 const lost="window.answer=()=>{throw Object.assign(Error('The FX operation outcome is unknown.'),{status:503});}";
 await evaluate(setup);await evaluate('fields.load(true)');
 await evaluate(`pick('Default reporting currency','usd');pick('Default FX table','${desk}');${lost}`);
 assert.equal(await evaluate('outcome(()=>fields.save())'),'The default reporting currency was not confirmed. Retry Save preferences.');
 // The server may have saved USD: clearing is sent rather than taken for the default as it was read.
 await evaluate("window.answer=undefined;pick('Default reporting currency','')");
 assert.equal(await evaluate('outcome(()=>fields.save())'),'saved');
 assert.deepEqual(await evaluate('saves()'),[{currency:'usd',tableId:desk},{currency:null,tableId:null}]);
 // A saved default, a lost save of another, and a return to the saved one: the return is sent too.
 await evaluate(`pick('Default reporting currency','eur');pick('Default FX table','${month}')`);await evaluate('fields.save()');
 await evaluate(`pick('Default reporting currency','usd');pick('Default FX table','${desk}');${lost}`);await evaluate('outcome(()=>fields.save())');
 await evaluate(`window.answer=undefined;pick('Default reporting currency','eur');pick('Default FX table','${month}')`);
 assert.equal(await evaluate('outcome(()=>fields.save())'),'saved');
 assert.deepEqual((await evaluate('saves()')).at(-1),{currency:'eur',tableId:month});
 assert.equal(await evaluate('saves().length'),5);
 assert.equal(await evaluate('outcome(()=>fields.save())'),'saved');
 assert.equal(await evaluate('saves().length'),5,'once confirmed, an unchanged default is not sent again');
}));

test('a retried save carries the request identity of the save it retries, and another choice a new one',browser,()=>page(async evaluate=>{
 await evaluate(setup);await evaluate('fields.load(true)');
 await evaluate(`pick('Default reporting currency','usd');pick('Default FX table','${desk}');window.answer=()=>{throw Error('connection lost');}`);
 await evaluate('outcome(()=>fields.save())');await evaluate('outcome(()=>fields.save())');
 await evaluate(`pick('Default FX table','${month}')`);await evaluate('outcome(()=>fields.save())');
 await evaluate(`window.answer=undefined;pick('Default FX table','${desk}')`);await evaluate('outcome(()=>fields.save())');
 const [first,retry,other,back]=await evaluate('requests()');
 assert.match(first,/^[0-9a-f]{8}-[0-9a-f]{4}-4[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$/);
 assert.equal(retry,first,'the same choice sent again is the same request');
 assert.notEqual(other,first,'another choice is another request');
 // Another choice was sent since: replaying the first request's outcome could report a default the server no longer holds.
 assert.ok(back!==first&&back!==other,'returning to an earlier choice after another is a new request');
 // A refusal says the choice was not saved, so the next save of it is a new request; so is any save after a confirmed one.
 await evaluate(`pick('Default reporting currency','eur');window.answer=()=>{throw Object.assign(Error('refused'),{status:422,code:'fx_reporting_default_currency'});}`);
 await evaluate('outcome(()=>fields.save())');await evaluate('window.answer=undefined');await evaluate('outcome(()=>fields.save())');
 const [refused,afterRefusal]=(await evaluate('requests()')).slice(4);
 assert.notEqual(afterRefusal,refused);
 assert.equal(new Set(await evaluate('requests()')).size,5);
}));

test('a save that lands after the profile was read again leaves the default unknown, so the next save is sent',browser,()=>page(async evaluate=>{
 await evaluate(setup);await evaluate('fields.load(true)');
 await evaluate(`pick('Default reporting currency','usd');pick('Default FX table','${desk}');window.answer=body=>new Promise(r=>{window.release=()=>r({default:{currency:body.currency,tableId:body.tableId}});})`);
 await evaluate('window.saving=outcome(()=>fields.save());0');
 // The profile is read again before the save is answered, and still shows no default.
 await evaluate('fields.load(true)');await evaluate('release()');
 assert.equal(await evaluate('saving'),'The profile was read again while the default reporting currency was being saved. Retry Save preferences.');
 assert.equal(await evaluate("control('Default reporting currency').value"),'');
 await evaluate('window.answer=undefined');
 assert.equal(await evaluate('outcome(()=>fields.save())'),'saved');
 assert.deepEqual(await evaluate('saves()'),[{currency:'usd',tableId:desk},{currency:null,tableId:null}],'the clear is sent, since the server may hold the save that landed');
}));

test('a change of person or a loss of access leaves none of the earlier person\'s choices in the profile, and a save in flight confirms nothing for the next',browser,()=>page(async evaluate=>{
 const leaked=`(()=>{const html=document.querySelector('#host').innerHTML;return ['Desk FX','Month-end','${desk}','${month}'].filter(t=>html.includes(t));})()`;
 await evaluate(setup);
 await evaluate(`workspace.reportingDefault={currency:'eur',tableId:'${desk}',revision:2,unavailable:null};fields.load(true)`);
 await evaluate('fields.load(false)');
 assert.deepEqual(await evaluate(leaked),[],'a person without market data access is shown nothing of the default read before');
 await evaluate('fields.load(true)');
 await evaluate(`pick('Default FX table','${month}');window.answer=body=>new Promise(r=>{window.release=()=>r({default:{currency:body.currency,tableId:body.tableId}});})`);
 await evaluate('window.saving=outcome(()=>fields.save());0');
 await evaluate('fields.forget()');
 assert.deepEqual(await evaluate(leaked),[]);
 assert.deepEqual(await evaluate("options('Default reporting currency')"),['No default']);
 await evaluate('fields.load(true)');
 await evaluate('release()');
 assert.notEqual(await evaluate('saving'),'saved','the earlier person\'s save is not reported as the next person\'s');
 assert.equal(await evaluate('fields.save()'),false,'the earlier person\'s save does not make the next person\'s read default unknown, so an unchanged default is not sent again');
}));

test('without market data access, or when the FX tables cannot be read, the fields say so and nothing is saved',browser,()=>page(async evaluate=>{
 await evaluate(setup);await evaluate('fields.load(false)');
 assert.equal(await evaluate("document.querySelector('#host').hidden"),true);
 assert.equal(await evaluate("calls.length"),0,'nothing is read for a person who cannot read market data');
 await evaluate('window.failRead=true;fields.load(true)');
 assert.equal(await evaluate("document.querySelector('#host').hidden"),false);
 assert.match(await evaluate("document.querySelector('#host').textContent"),/FX tables could not be read, so the default cannot be changed here\./);
 assert.deepEqual(await evaluate("options('Default reporting currency')"),['No default'],'nothing can be chosen');
 assert.equal(await evaluate('outcome(()=>fields.save())'),'saved');
 assert.equal(await evaluate('saves().length'),0);
}));

test('the profile reads the FX tables of the date the header shows, and with no date chosen says to choose one',browser,()=>page(async evaluate=>{
 await evaluate(setup);await evaluate('fields.load(true)');
 assert.deepEqual(await evaluate("calls.map(c=>c.path)"),['fx/workspace?snapshotId=close%201']);
 await evaluate('window.snapshot=null;window.calls=[];fields.load(true)');
 assert.deepEqual(await evaluate('calls'),[],'FX tables are listed for a date, so none are read without one');
 assert.match(await evaluate("document.querySelector('#host').textContent"),/Choose a date in the header to see or change your default reporting currency\./);
 assert.deepEqual(await evaluate("options('Default reporting currency')"),['No default'],'nothing can be chosen');
 assert.equal(await evaluate('outcome(()=>fields.save())'),'saved');
 assert.equal(await evaluate('saves().length'),0);
}));

test('the two fields can be addressed by what they hold',browser,()=>page(async evaluate=>{
 await evaluate(setup);await evaluate('fields.load(true)');
 assert.deepEqual(await evaluate("[...document.querySelectorAll('#host [data-reporting-default]')].map(n=>n.dataset.reportingDefault+':'+n.tagName)"),['currency:SELECT','table:SELECT']);
}));

test('a form starts on an offered default and says so, and says why one cannot be offered',browser,()=>page(async evaluate=>{
 await evaluate(setup);
 assert.equal(await evaluate('reportingDefaultStart(null)'),null);
 assert.equal(await evaluate("reportingDefaultNote(null,false)"),'');
 assert.deepEqual(await evaluate(`reportingDefaultStart({currency:'eur',tableId:'${desk}',revision:2,unavailable:null})`),{currency:'eur',table:`${desk}:2`});
 assert.match(await evaluate(`reportingDefaultNote({currency:'eur',tableId:'${desk}',revision:2,unavailable:null},true)`),/^Starts on your default reporting currency and FX table\./);
 assert.equal(await evaluate(`reportingDefaultNote({currency:'eur',tableId:'${desk}',revision:2,unavailable:null},false)`),'','a choice made on the page is not described as the default');
 for(const [unavailable,reason] of [['table',/^Your default FX table has no revision in force in this view, so nothing is preselected\./],['currency',/^Your default reporting currency is not defined in this view, so nothing is preselected\./]]){
  const offered=`{currency:'eur',tableId:'${desk}',revision:${unavailable==='table'?'null':'2'},unavailable:'${unavailable}'}`;
  assert.equal(await evaluate(`reportingDefaultStart(${offered})`),null);
  assert.match(await evaluate(`reportingDefaultNote(${offered},false)`),reason);
 }
}));
