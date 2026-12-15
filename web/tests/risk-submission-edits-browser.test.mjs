import test from 'node:test';
import assert from 'node:assert/strict';
import {readFile} from 'node:fs/promises';
import {browserAvailable,browserTestTimeout,withBrowserPage} from './browser-page.mjs';
const markup=(await readFile(new URL('../src/index.html',import.meta.url),'utf8')).replace(/<script\b[^>]*>[\s\S]*?<\/script>/g,'');

const openEditor=`(async()=>{
  const scope={context:{snapshotId:'synthetic-snapshot',contextId:'synthetic-context'},bookIds:[],portfolioIds:[]};
  const target={id:'synthetic-target',label:'Synthetic contract',coordinate:'market_quote',kind:'contract',unit:'USD',priceUnit:{},factor:{coordinate:'market_quote',target:{}},
  shockDefault:{status:'missing',size:null,reason:'Synthetic curve without a default shock.',sources:[]}};
  const catalog={context:{contextId:'synthetic-context',effectiveOn:'2026-01-01',knownThrough:1},asOf:'2026-01-01T00:00:00Z',
   limits:{maxHoldingsBumps:16,maxBooksBumps:64,maxStress:4,maxParts:4},scenarioTargets:[target],heldContractTargets:[target.id],heldCurveTargets:[],
   heldContractsWithoutTarget:[],heldCurvesWithoutTarget:[],excludedPositions:[],bumpConvention:'synthetic',stressConvention:'synthetic',convention:'synthetic',numericalPolicy:'synthetic',pricingPolicy:{}};
  window.pending=[];window.failures=[];window.cleared=0;window.actions=0;window.risk=(await import('/risk-view.js')).setupRisk({api:async path=>path==='portfolio/risk/catalog'?catalog:path==='portfolio/risk/jobs'?[]:new Promise((resolve,reject)=>pending.push({resolve,reject})),
   act:async work=>{actions++;await work();},failed:error=>failures.push(error.message),failureCleared:()=>cleared++,busy:()=>false,zone:()=> 'UTC',profile:()=> 'synthetic-reader',canRun:()=>true,canRecordShockDefaults:()=>false,scope:()=>scope,onDenied(){},onChange(){}});
  document.querySelector('#risk-report').hidden=false;document.body.append(document.querySelector('#risk-report'));
  await risk.open();document.querySelector('input[name=risk-choice][value=held]').click();
  for(let n=0;n<100&&!document.querySelector('#risk-defaults .openable-row');n++)await new Promise(r=>setTimeout(r,10));
  document.querySelector('#risk-defaults .openable-row').dispatchEvent(new KeyboardEvent('keydown',{key:'Enter',bubbles:true}));
  const size=document.querySelector('#risk-factor-override');size.focus();size.select();
 })()`;

const openBatch=openEditor
 .replaceAll('synthetic-context','11111111-1111-1111-1111-111111111111')
 .replace("effectiveOn:'2026-01-01',knownThrough:1","effectiveOn:'2026-01-01',knownAt:'2026-01-01T00:00:00Z',knownThrough:1")
 .replace("scenarioTargets:[target],heldContractTargets:[target.id]",
  "scenarioTargets:Array.from({length:17},(_,i)=>({...target,id:'target-'+i,label:'Synthetic '+i})),heldContractTargets:Array.from({length:17},(_,i)=>'target-'+i)")
 .replace("status:'missing',size:null","status:'configured',size:'0.1'")
 .replace("api:async path=>","api:async (path,body)=>")
 .replace("path==='portfolio/risk/jobs'?[]:","path==='portfolio/risk/jobs'?[]:path!=='portfolio/risk/jobs/batch'&&path.startsWith('portfolio/risk/jobs/')?jobs.find(j=>path.endsWith('/'+j.id)):")
 .replace("pending.push({resolve,reject})","pending.push({resolve,reject,path,body})")
 .replace("act:async work=>{actions++;await work();}","act:async work=>{actions++;try{await work();}catch(error){failures.push(error.message);}}");

test('a configured batch submits its complete factor universe once and a known refusal releases recovery',
 {skip:!browserAvailable,timeout:browserTestTimeout},()=>withBrowserPage(markup,async evaluate=>{
 await evaluate(openBatch);
 await evaluate("document.querySelector('#risk-form').requestSubmit(document.querySelector('#risk-queue'));new Promise(r=>setTimeout(r,20))");
 assert.deepEqual(await evaluate("[pending[0].path,pending[0].body.request.bumps.length,pending[0].body.request.priceSettings,risk.unconfirmed()]"),
  ['portfolio/risk/jobs/batch',17,{version:'configured_curve_risk_v1',overrides:[]},true]);
 await evaluate("pending[0].reject(Object.assign(Error('Configure the last factor'),{code:'risk_settings_missing'}));new Promise(r=>setTimeout(r,30))");
 assert.deepEqual(await evaluate("[risk.unconfirmed(),document.querySelector('#risk-job-retry').hidden,failures]"),[false,true,['Configure the last factor']]);
 await evaluate("document.querySelector('#risk-form').requestSubmit(document.querySelector('#risk-queue'));new Promise(r=>setTimeout(r,20))");
 assert.equal(await evaluate("pending.length"),2,'a refused batch must not block a new submission');
 assert.notEqual(await evaluate("pending[1].body.requestId"),await evaluate("pending[0].body.requestId"));
}));

test('configured batch recovery preserves known parts in a partially reconciled handoff',
 {skip:!browserAvailable,timeout:browserTestTimeout},()=>withBrowserPage(markup,async evaluate=>{
 await evaluate(openBatch);
 await evaluate("document.querySelector('#risk-form').requestSubmit(document.querySelector('#risk-queue'));pending[0].reject(Error('Synthetic lost response'));new Promise(r=>setTimeout(r,30))");
 assert.equal(await evaluate("risk.unconfirmed()"),true);
 await evaluate(`(async()=>{
  window.given=risk.handOff();window.parentId=given.id;
  (await import('/read-references.js')).attachReadReferences(given.context,{'11111111-1111-1111-1111-111111111111':'synthetic-proof'});
  window.jobs=given.parts.map((p,i)=>({id:'job-'+i,state:'queued',kind:'sensitivities',run:{id:given.id,part:i+1,parts:2},context:given.context,asOf:given.asOf}));
  given.parts[0].job=jobs[0];given.parts[0].command=null;
  risk.handedOff();risk.adopt(given);await risk.open();
  document.querySelector('#risk-job-retry').click();await new Promise(r=>setTimeout(r,20));
  const request=pending.findLast(p=>p.path==='portfolio/risk/jobs/batch');window.retried=request.body;request.resolve({jobs,admission:'synthetic-admission'});
  await new Promise(r=>setTimeout(r,30));
 })()`);
 assert.deepEqual(await evaluate("[retried.requestId===parentId,risk.unconfirmed(),risk.current().parts.map(p=>p.job.id),failures]"),
  [true,false,['job-0','job-1'],['Synthetic lost response']]);
}));

test('submitting a focused shock size consumes its edits even when every read is refused',{skip:!browserAvailable,timeout:browserTestTimeout},()=>withBrowserPage(markup,async(evaluate,command)=>{
 await evaluate(openEditor);
 await command('Input.insertText',{text:'0.09'});
 assert.equal(await evaluate('risk.edited()'),true);
 await evaluate("document.querySelector('#risk-form').requestSubmit();pending[0].reject(Error('Synthetic refused read'));new Promise(resolve=>setTimeout(resolve,30))");
 await evaluate("document.querySelector('#risk-factor-override').blur()");
 assert.equal(await evaluate('risk.edited()'),false,'a later native change event must not restore edits already submitted');
 assert.deepEqual(await evaluate('failures'),['Synthetic refused read'],'read refusals must still reach the owning page error display');
 assert.equal(await evaluate('cleared'),1,'a new explicit read clears the previous page error');
 assert.equal(await evaluate('actions'),0,'read error reporting must not acquire application-wide busy state');
 await evaluate("document.querySelector('#risk-form').requestSubmit();const parent=document.createElement('section');document.body.append(parent);parent.append(document.querySelector('#risk-report'));parent.hidden=true;pending[1].reject(Error('A refusal from the previous page'));new Promise(resolve=>setTimeout(resolve,30))");
 assert.deepEqual(await evaluate('failures'),['Synthetic refused read'],'a view left while its read settles must not paint its refusal over another page');
}));

test('the report says what it holds of a run, and inputs that change under one still being calculated give its setup back to run again',{skip:!browserAvailable,timeout:browserTestTimeout},()=>withBrowserPage(markup,async(evaluate,command)=>{
 const settled='new Promise(resolve=>setTimeout(resolve,30))',run=`document.querySelector('#risk-form').requestSubmit();${settled}`;
 await evaluate(openEditor);
 assert.equal(await evaluate('risk.runState()'),null,'a setup not run yet holds no run');
 await command('Input.insertText',{text:'0.09'});await evaluate(run);
 assert.deepEqual(await evaluate('[pending.length,risk.runState(),risk.current()===undefined,risk.edited()]'),[1,'making',true,false]);
 await evaluate(`risk.inputsChanged(true);risk.open().then(()=>${settled})`);
 assert.deepEqual(await evaluate("[risk.runState(),risk.edited(),document.querySelector('input[name=risk-choice]:checked')?.value,document.querySelector('#risk-carried').hidden]"),[null,true,'held',false]);
 await evaluate(`pending[0].reject(Error('The stopped run answered late'));${settled}`);
 assert.deepEqual(await evaluate("[failures,risk.runState(),document.querySelector('#risk-progress').textContent]"),[[],null,''],'the stopped run\'s answer is no longer anyone\'s');
 await evaluate(run);
 assert.deepEqual(await evaluate('[pending.length,risk.runState()]'),[2,'making'],'the setup given back can be run as it stands');
 await evaluate(`risk.reset();${settled}`);
 assert.equal(await evaluate('risk.runState()'),null,'a report started afresh holds none');
}));

for(const mode of ['immediate','polled']){
 test(`the ${mode} risk result admits legacy work and rejects a partial work receipt before rendering`,{skip:!browserAvailable,timeout:browserTestTimeout},()=>withBrowserPage(markup,async evaluate=>{
  await evaluate(openEditor);
  await evaluate(`(async()=>{
   const context={contextId:'synthetic-context',knownAt:'2026-01-01T00:00:00Z',knownThrough:1,effectiveOn:'2026-01-01'};
   const report={context,snapshotId:'synthetic-snapshot',scenario:{isBase:true,depth:0},factors:[],excludedPositions:[],projectionPolicies:[],heldInstruments:1,connectedScenarios:[],
    work:{positionCount:1,uniqueValuations:1,scenarioCount:3,preparationScenarioCount:0,unitPricerCalls:3,rebuiltCurveNodes:0,reusedCurveNodes:0,repeatedInstrumentReferences:0,quantityApplications:3}};
   const job={id:'synthetic-job',state:'running',kind:'sensitivities',run:null,context,asOf:context.knownAt};
   window.rejections=[];window.addEventListener('unhandledrejection',event=>{rejections.push(event.reason.message);event.preventDefault();});
   window.finish=async extra=>{
    const before=pending.length,polled=${JSON.stringify(mode)}==='polled';
    if(polled)await risk.reviewJob(job.id,job);
    else{
     const size=document.querySelector('#risk-factor-override');size.value='0.1';size.dispatchEvent(new Event('input',{bubbles:true}));
     document.querySelector('#risk-form').requestSubmit();
    }
    const deadline=performance.now()+5000;
    while(pending.length===before){if(performance.now()>deadline)throw Error('The risk result was never requested.');await new Promise(resolve=>setTimeout(resolve,10));}
    const result={...report,work:{...report.work,...extra}};
    pending[before].resolve(polled?{...job,state:'completed',result}:result);
    await new Promise(resolve=>setTimeout(resolve,0));
   };
  })()`);
  await evaluate('finish({})');
  assert.equal(await evaluate('risk.current().parts[0].report.work.unitPricerCalls'),3);
  assert.equal(await evaluate("[...document.querySelectorAll('#risk-work dl>div')].find(d=>d.querySelector('dt').textContent==='Pricer calls')?.querySelector('dd').textContent"),'3');
  await evaluate(mode==='polled'?'finish({totalUnitPricerCalls:4})':'finish({preparationUnitPricerCalls:1})');
  if(mode==='immediate'){
   assert.deepEqual(await evaluate('failures'),['The risk work receipt has incomplete pricer call counts.']);
   assert.equal(await evaluate('risk.current()===undefined'),true,'a rejected single-part calculation leaves no current report');
  }else{
   assert.deepEqual(await evaluate('risk.current().parts.map(p=>[p.job.state,!!p.report,p.failure])'),
    [['completed',false,'The risk work receipt has incomplete pricer call counts.']]);
   assert.deepEqual(await evaluate('rejections'),[],'a rejected result must settle the poll normally');
  }
 }));
}
