import test from 'node:test';
import assert from 'node:assert/strict';
import {readFile} from 'node:fs/promises';
import {browserAvailable,withBrowserPage,browserTestTimeout} from './browser-page.mjs';

const page=(await readFile(new URL('../src/index.html',import.meta.url),'utf8')).replace(/<script\b[^>]*>[\s\S]*?<\/script>/gi,'');
test('the selector shows only the applied close recording and explains unavailable prices',{skip:!browserAvailable,timeout:browserTestTimeout},async()=>{
 await withBrowserPage(page,async(evaluate,command)=>{
  await evaluate(`(async()=>{
   const {setupCloseDetails}=await import('/close-details.js');
   const byId=id=>document.getElementById(id);
   byId('context-toolbar').hidden=false;
   window.requests=[];
   const view=setupCloseDetails((body,signal)=>new Promise((resolve,reject)=>requests.push({body,signal,resolve,reject})));
   window.day='2026-12-10';
   window.frame={id:'snapshot',originCloseId:'original',businessDate:day,at:'2026-12-10T19:30:00Z',close:{session:'central',businessDate:day,sessionVersion:7,replacedBy:null}};
   window.nav={frames:[frame],context:{effectiveOn:day,contextId:'earlier',knownAt:'2026-12-11T05:59:00Z'}};
   window.working={frames:[{...frame,id:'current',originCloseId:'replacement'}],context:null};
   window.original={id:'original',name:'First close',recordedAt:'2026-12-10T21:34:59.407447+00:00',recordedBy:'Synthetic Recorder'};
   window.correction={id:'replacement',name:'Revised prices',recordedAt:'2026-12-21T03:32:18.546123+00:00',recordedBy:'Synthetic Recorder'};
   window.reply=(inForce,revision,replaced=[])=>({session:'central',businessDate:day,inForce,revision,replaced});
   window.sync=(owner,id='snapshot',zone='America/Chicago',session='central')=>view.sync(owner,id,session,zone);
   window.labels=()=>['close-revision','close-recording','close-history-list'].map(id=>byId(id).textContent);
   view.sync(nav,'snapshot','central','America/Chicago',true);
   sync(working,'current');
   sync(nav);
  })()`);
  assert.deepEqual(await evaluate('requests.map(r=>r.body)'),Array(2).fill({session:'central',businessDate:'2026-12-10'}));
  await evaluate('requests[1].resolve(reply(original,1))');
  await evaluate('requests[0].resolve(reply(correction,2,[original]))');
  const retained=await evaluate('labels()');
  assert.match(retained[0],/Revision 1.*Recorded Dec 10, 2026, 3:34 PM/);
  assert.match(retained[1],/15:34:59\.407447.*America\/Chicago/);
  assert.doesNotMatch(retained.join(' '),/Revised prices|Dec 20|Revision 2/);
  assert.equal(retained[2],'');
  await evaluate("sync(nav,'snapshot','Asia/Tokyo')");
  assert.match(await evaluate('labels()[0]'),/Dec 11, 2026, 6:34 AM/);
  assert.equal(await evaluate('requests.length'),2);
  await evaluate("sync(working,'current');requests[2].resolve(reply(correction,2,[original]))");
  const current=await evaluate('labels()');
  assert.match(current[0],/Revision 2.*Recorded Dec 20, 2026, 9:32 PM/);
  assert.match(current[1],/Revised prices/);
  assert.match(current[2],/First close.*Synthetic Recorder/);
  await evaluate("document.querySelector('#as-of-context').open=true;document.querySelector('#date-context-view').value='2026-12-10T23:59'");
  for(const skin of ['daybreak','foundry','energy'])for(const tone of ['light','dark']){
   await command('Emulation.setDeviceMetricsOverride',{width:tone==='dark'?390:1366,height:900,deviceScaleFactor:1,mobile:false});
   assert.equal(await evaluate(`(()=>{
    Object.assign(document.documentElement.dataset,{skin:'${skin}',tone:'${tone}'});
    const summary=document.querySelector('#as-of-context>summary');summary.focus();
    const label=document.querySelector('#close-revision'),details=document.querySelector('#close-recording');
    return document.activeElement===summary&&label.checkVisibility()&&details.checkVisibility()&&
     [label,details].every(el=>el.scrollWidth<=el.clientWidth+1&&el.getBoundingClientRect().right<=innerWidth)&&
     document.querySelector('#date-context-view').value==='2026-12-10T23:59';
   })()`),true,skin+' '+tone);
  }
  await evaluate("window.empty={...nav,frames:[]};sync(empty,'')");
  assert.equal(await evaluate(`(()=>{
   const label=document.querySelector('#close-revision'),observer=new MutationObserver(()=>{});
   observer.observe(label,{childList:true});sync(empty,'');
   const unchanged=!observer.takeRecords().length;observer.disconnect();return unchanged;
  })()`),true,'an unchanged missing-close warning is not repeatedly announced');
  const absent=await evaluate('labels()');
  assert.match(absent[0],/No close.*cutoff/i);
  assert.match(absent[1],/valuation.*unavailable/i);
  assert.doesNotMatch(absent.join(' '),/First close|Revised prices|Revision 2/);
  await evaluate("sync({...nav,frames:[],frameCatalog:{hasMoreDurableCloses:true}},'')");
  assert.match(await evaluate('labels()[0]'),/recent closes/i);
  await evaluate("sync(nav,'')");
  assert.match(await evaluate('labels()[0]'),/Choose a close/i);
  await evaluate("sync({...nav,frames:[{id:'edited',close:null}]},'edited')");
  assert.deepEqual(await evaluate('labels()'),['','','']);
  await evaluate("sync({...working,context:{effectiveOn:day,contextId:'later',knownAt:'2026-12-22T05:59:00Z'}},'current');requests.at(-1).resolve(reply(correction,2,[original]))");
  assert.match(await evaluate('labels()[2]'),/First close/);
  assert.doesNotMatch(await evaluate('labels()[2]'),/Synthetic Recorder/);
  await evaluate("sync(nav);requests.at(-1).resolve(reply(correction,2,[original]))");
  assert.match(await evaluate('labels()[0]'),/unavailable/i);
  assert.doesNotMatch(await evaluate("labels().join(' ')"),/Revised prices|First close/);
  await evaluate("sync(working,'current');requests.at(-1).reject(Error('read failed'))");
  assert.match(await evaluate('labels()[0]'),/unavailable/i);
  await evaluate("sync(nav);sync(undefined);requests.at(-1).resolve(reply(original,1))");
  assert.deepEqual(await evaluate('labels()'),['','','']);
 });
});
