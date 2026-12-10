import test from 'node:test';
import assert from 'node:assert/strict';
import {browserAvailable,browserTestTimeout,withBrowserPage} from './browser-page.mjs';

const browser={skip:!browserAvailable,timeout:browserTestTimeout};
const page='<main id="host"></main><p id="message"></p>';
const node=(id,iso='pjm')=>({id,isoMarketCode:iso,nodeCode:id,displayName:`Synthetic ${id}`});
const strip=(stripKey,virtualKind,valuationPolicy,settlementPolicy='energy_da_rt_spread_v1')=>({
 batchId:'batch',stripKey,isoMarketCode:'pjm',isoAccountId:'account',externalAccountId:'SYNTHETIC',
 operatingDate:'2027-01-02',virtualKind,sourceNodeCode:'NODE_A',sinkNodeCode:virtualKind==='up_to_congestion'?'NODE_B':null,
 slotCount:24,totalClearedMwh:'24',settlementPolicy,valuationPolicy,bookedTradeId:null,
});
const strips=[
 strip('energy','virtual_supply','intraday_rt_forward_mark_v1'),
 strip('dart','virtual_demand','explicit_dart_spread_mark_v1'),
 strip('path','up_to_congestion','intraday_rt_forward_mark_v1','pjm_utc_congestion_only_v1'),
 strip('loss','up_to_congestion','intraday_rt_forward_mark_v1','pjm_utc_congestion_plus_loss_v1'),
];
async function fixture(evaluate,tab){
 await evaluate(`(async()=>{
  const {createIsoVirtualsTabs}=await import('/iso-virtuals-view.js');
  window.calls=[];window.busy=false;window.messages=[];
  window.topology={working:true,referenceCatalogId:'reference',referenceRevisionId:'reference-v1',
   markets:[{code:'pjm',name:'PJM',lmpStructure:'energy_congestion_loss'},{code:'miso',name:'MISO',lmpStructure:'energy_congestion_loss'}],
   nodesPage:{total:201,limit:200,offset:0,hasMore:true,rows:[${JSON.stringify(node('WRONG_FIRST_PAGE','miso'))}]}};
  window.api=async(path,body)=>{
   calls.push({path,body:body===undefined?null:structuredClone(body)});
   if(path.startsWith('iso/ftr/catalog'))return {
    definitionRevisionId:'definition',books:[{id:'book',name:'Book',portfolio:'Portfolio'}],legalEntities:[{id:'entity',revision:1,name:'Entity',code:'ENTITY'}],counterparties:[{id:'party',revision:1,name:'Party',code:'PARTY'}],
    accounts:[{id:'account',isoMarketCode:'pjm',externalAccountId:'SYNTHETIC',displayName:'Synthetic account'}],
    mappings:[{id:'mapping',isoAccountId:'account',externalAccountId:'SYNTHETIC',isoMarketCode:'pjm',bookName:'Book',counterpartyName:'Party'}],
    capabilities:{canReadTrades:true,canBookAwards:true,canStageAwards:true,canDetermineFunding:true},
    curves:['RT_A','RT_B','LOSS_A','LOSS_B','DART'].map(curveCode=>({curveCode,contracts:[{contractId:'contract-'+curveCode,deliveryFrom:'2027-01-01',deliveryTo:'2027-02-01'}]}))};
   if(path.startsWith('iso/virtuals/trades'))return {trades:[]};
   if(path.startsWith('iso/virtuals/awards/batches'))return {batches:[],strips:${JSON.stringify(strips)},rows:[]};
   if(path.startsWith('iso/topology?')){
    const q=new URLSearchParams(path.split('?')[1]),iso=q.get('iso');
    const offset=Number(q.get('offset')||0),search=q.get('search')||'';
    const rows=search?[{id:'SEARCH_NODE',isoMarketCode:iso,nodeCode:'SEARCH_NODE',displayName:'Search result'}]
     :offset?[{id:'NODE_201',isoMarketCode:iso,nodeCode:'NODE_201',displayName:'Last node'}]
     :Array.from({length:200},(_,i)=>({id:'NODE_'+i,isoMarketCode:iso,nodeCode:'NODE_'+i,displayName:'Synthetic node '+i}));
    return {...topology,nodesPage:{rows,total:search?1:201,offset,limit:200,hasMore:!search&&!offset}};
   }
   if(path==='time/inspect')return {candidates:[{instant:'2027-01-04T18:00:00Z',offset:'+00:00'}]};
   if(path==='iso/virtuals/awards/book')return {bookedCount:body.strips.length};
   throw Error('Unexpected API call '+path);
  };
  window.draw=()=>{const host=document.querySelector('#host');host.replaceChildren();view.${tab==='manual'?'renderVirtualsTab':'renderVirtualIntakeTab'}(host,topology);};
  window.view=createIsoVirtualsTabs({api,zone:()=>'UTC',snapshotId:()=>'snapshot',isDisabled:()=>busy,setBusy:v=>busy=v,setMessage:v=>{messages.push(v);document.querySelector('#message').textContent=v;},reload:async()=>{},redraw:draw,drawTable:()=>{}});
  await view.load();draw();
  window.set=(id,value)=>{const input=document.getElementById(id);input.value=value;input.dispatchEvent(new Event('change',{bubbles:true}));};
 })()`);
}
async function waitFor(evaluate,expression){
 for(let i=0;i<100;i++){if(await evaluate(expression))return;await new Promise(resolve=>setTimeout(resolve,20));}
 assert.fail('Timed out waiting for '+expression);
}

test('manual virtual booking searches and pages nodes within its selected ISO and pinned reference',browser,()=>withBrowserPage(page,async evaluate=>{
 await fixture(evaluate,'manual');
 await waitFor(evaluate,"calls.some(c=>c.path.startsWith('iso/topology?'))");
 const query=await evaluate("calls.find(c=>c.path.startsWith('iso/topology?')).path");
 const params=new URLSearchParams(query.split('?')[1]);
 assert.equal(params.get('iso'),'pjm');
 assert.equal(params.get('snapshotId'),'snapshot');
 assert.equal(params.get('referenceCatalogId'),'reference');
 assert.equal(params.get('referenceRevisionId'),'reference-v1');
 assert.equal(await evaluate("[...document.querySelector('#iso-virtual-book-source').options].some(o=>o.value==='WRONG_FIRST_PAGE')"),false);
 await evaluate("document.querySelector('#iso-virtual-node-next').click()");
 await waitFor(evaluate,"[...document.querySelector('#iso-virtual-book-source').options].some(o=>o.value==='NODE_201')");
 await evaluate("set('iso-virtual-book-source','NODE_201');document.querySelector('#iso-virtual-node-search').value='Search result';document.querySelector('#iso-virtual-node-find').click()");
 await waitFor(evaluate,"[...document.querySelector('#iso-virtual-book-source').options].some(o=>o.value==='SEARCH_NODE')");
 assert.equal(await evaluate("document.querySelector('#iso-virtual-book-source').value"),'NODE_201','searching another page preserves the selected source');
 await evaluate("set('iso-virtual-book-market','miso')");
 await waitFor(evaluate,"calls.some(c=>c.path.startsWith('iso/topology?')&&new URLSearchParams(c.path.split('?')[1]).get('iso')==='miso')");
 assert.equal(await evaluate("document.querySelector('#iso-virtual-book-source').value"),'','changing market clears the prior node choice');
}));

test('manual virtual booking offers Up-to-Congestion only for PJM',browser,()=>withBrowserPage(page,async evaluate=>{
 await fixture(evaluate,'manual');
 assert.equal(await evaluate("[...document.querySelector('#iso-virtual-book-kind').options].some(o=>o.value==='up_to_congestion')"),true);
 await evaluate("set('iso-virtual-book-market','miso')");
 assert.deepEqual(await evaluate("[...document.querySelector('#iso-virtual-book-kind').options].map(o=>o.value)"),['virtual_supply','virtual_demand']);
}));

test('staged virtual strips submit separate explicit RT, DART and path/loss curve bindings',browser,()=>withBrowserPage(page,async evaluate=>{
 await fixture(evaluate,'intake');
 for(const key of ['energy','dart','path','loss'])await evaluate(`document.querySelector('[data-strip-key="${key}"]').click()`);
 assert.equal(await evaluate("document.querySelectorAll('[data-virtual-strip-curves]').length"),4);
 await evaluate(`(()=>{
  const choose=(strip,role,curve)=>{const input=document.querySelector('[data-virtual-strip-curves="'+strip+'"] [data-virtual-curve="'+role+'"]');input.value=curve+'|contract-'+curve;input.dispatchEvent(new Event('change',{bubbles:true}));};
  choose('energy','rtNodeCurve','RT_A');choose('dart','dartSpreadCurve','DART');
  choose('path','rtSourceCurve','RT_A');choose('path','rtSinkCurve','RT_B');
  choose('loss','rtSourceCurve','RT_B');choose('loss','rtSinkCurve','RT_A');choose('loss','rtSourceLossCurve','LOSS_B');choose('loss','rtSinkLossCurve','LOSS_A');
  set('iso-virtual-intake-trade-date','2027-01-01');set('iso-virtual-intake-payment-at','2027-01-04T18:00');
  document.querySelector('#iso-virtual-intake-book-btn').click();
 })()`);
 await waitFor(evaluate,"calls.some(c=>c.path==='iso/virtuals/awards/book')");
 const selections=await evaluate("calls.find(c=>c.path==='iso/virtuals/awards/book').body.strips");
 const curve=code=>({curveCode:code,contractId:'contract-'+code});
 assert.deepEqual(selections.map(s=>[s.stripKey,s.curves]),[
  ['energy',{rtNodeCurve:curve('RT_A')}],['dart',{dartSpreadCurve:curve('DART')}],
  ['path',{rtSourceCurve:curve('RT_A'),rtSinkCurve:curve('RT_B')}],
  ['loss',{rtSourceCurve:curve('RT_B'),rtSinkCurve:curve('RT_A'),rtSourceLossCurve:curve('LOSS_B'),rtSinkLossCurve:curve('LOSS_A')}],
 ]);
}));

test('staged curve choices require an explicit omission and refuse incomplete path pairs',browser,()=>withBrowserPage(page,async evaluate=>{
 await fixture(evaluate,'intake');
 await evaluate("document.querySelector('[data-strip-key=path]').click();set('iso-virtual-intake-trade-date','2027-01-01');set('iso-virtual-intake-payment-at','2027-01-04T18:00');document.querySelector('#iso-virtual-intake-book-btn').click()");
 await waitFor(evaluate,"!busy");
 assert.equal(await evaluate("calls.some(c=>c.path==='iso/virtuals/awards/book')"),false,'an untouched curve choice cannot silently omit all marks');
 await evaluate("const source=document.querySelector('[data-virtual-strip-curves=path] [data-virtual-curve=rtSourceCurve]');source.value='RT_A|contract-RT_A';source.dispatchEvent(new Event('change',{bubbles:true}));document.querySelector('#iso-virtual-intake-book-btn').click()");
 await waitFor(evaluate,"!busy");
 assert.equal(await evaluate("calls.some(c=>c.path==='iso/virtuals/awards/book')"),false,'a partial path cannot be booked');
 await evaluate("for(const input of document.querySelectorAll('[data-virtual-strip-curves=path] select')){input.value='none';input.dispatchEvent(new Event('change',{bubbles:true}));}document.querySelector('#iso-virtual-intake-book-btn').click()");
 await waitFor(evaluate,"calls.some(c=>c.path==='iso/virtuals/awards/book')");
 assert.equal(await evaluate("calls.find(c=>c.path==='iso/virtuals/awards/book').body.strips[0].curves"),null);
}));
