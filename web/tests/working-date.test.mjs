import test from 'node:test';
import assert from 'node:assert/strict';
import vm from 'node:vm';
import {readFile} from 'node:fs/promises';
import {transform} from 'esbuild';
import {newestClose} from '../dist/latest-close.js';
import {uniqueClose,closesOnDate} from '../dist/market-calendar.js';

const source=await readFile(new URL('../src/app.ts',import.meta.url),'utf8');
const functions=source.match(/^async function (?:returnToWorking|selectWorkspaceClose|openWorkingDay)\([^\n]*\{[^]*?^\}/gm);
assert.equal(functions.length,3);
const place=source.match(/^function currentPlace\([^]*?^\}/m)[0];
const back=source.slice(source.indexOf("$('back-view-context').onclick="),source.indexOf('async function restoreCutoff'));
const {code}=await transform([...functions,place,back].join('\n'),{loader:'ts',target:'es2022'});

const date='2026-12-10',latest='2026-12-18',session='evening';
const close=(id,day)=>({id,businessDate:day,close:{session,businessDate:day},at:day+'T21:00:00Z'});
async function working({ids=['revision-2'],historical=true,frame='revision-1',withdrawn=false,retry=false,refuse=false,snapshotId,backToEmpty=false}={}){
 const previous={context:historical?{effectiveOn:date}:null,session,frame};
 const snapshot={value:frame},convention={value:session},loaded=[],asked=[],days=[];
 const current=[...ids.map(id=>close(id,date)),close('newest',latest)];
 if(snapshotId)current.push({id:snapshotId,businessDate:date});
 const button={};
 const ctx={page:'futures',$:()=>button,leaving:action=>action(),closeSessionNames:new Map([[session,'Evening']]),loadContextPage:async()=>{},closeSession:session,navigation:{frames:frame?[snapshotId?{id:frame,businessDate:date}:close(frame,date)]:[]},
  viewHistory:[],renderWorkspaceMode(){},usesBusinessDate:()=>false,
  pendingWorkingTarget:undefined,api(){},currentInputs:async target=>{ctx.pendingWorkingTarget=target;previous.context=null;snapshot.value='';ctx.navigation={frames:current};},
  loadCloseSessions:async()=>{if(withdrawn)ctx.closeSession=null;},renderFrames(){},select:id=>id==='snapshot'?snapshot:convention,closeChanged(){},historicalContext:()=>previous.context,marketCalendar:{selectedChanged(){}},
  workspaceDates:session=>({session,maximumDates:1}),prefs:{timeZone:'America/Chicago'},
  readMarketDates:async request=>{
   assert.equal(request.session,session);
   if(refuse)throw Error('calendar unavailable');
   const dates=[date,latest].map(date=>({date,frames:current.filter(f=>f.businessDate===date)})).filter(d=>d.frames.length);
   return {maxDate:latest,dates:request.maximumDates?dates.slice(-request.maximumDates):dates};
  },
  newestClose,uniqueClose,closesOnDate,workspaceCloses:undefined,
  initializeContext:async()=>days.push(current.find(f=>f.id===snapshot.value)?.businessDate),
  dateEditor:{initialize:async day=>days.push(day)},directory:()=>ctx.navigation,
  appModules:{loadCurrentInputsPage:async()=>false},loadSelectedClose:async()=>loaded.push(snapshot.value),
  askWorkspaceClose:day=>asked.push(day),notice(){},displayDate:d=>d};
 vm.runInNewContext(code,ctx);
 if(refuse)await assert.rejects(ctx.returnToWorking(),/calendar unavailable/);
 else await ctx.returnToWorking();
 if(backToEmpty){
  ctx.viewHistory.push(ctx.currentPlace());
  previous.context={effectiveOn:latest};ctx.pendingWorkingTarget=undefined;days.length=0;
  await button.onclick();
 }
 if(retry){
  previous.context=null;refuse=false;
  current.push(close('retry',date));
  await ctx.returnToWorking();
 }
 return {loaded,asked,day:days.at(-1),id:snapshot.value};
}

test('Working data resolves the current revision of the selected session day even with a later close',async()=>{
 assert.deepEqual(await working(),{loaded:['revision-2'],asked:[],day:date,id:'revision-2'});
});
test('a historical date without a close can acquire one at current knowledge',async()=>{
 assert.equal((await working({frame:''})).id,'revision-2');
});
test('discarding a cutoff edit in working mode preserves the selected close day',async()=>{
 assert.equal((await working({historical:false})).id,'revision-2');
});
test('missing, ambiguous or withdrawn closes cannot switch the market day or price it',async()=>{
 for(const options of [{ids:[]},{ids:['a','b']},{withdrawn:true}]){
  const {loaded,day,id,asked}=await working(options);
  assert.deepEqual({loaded,day,id},{loaded:[],day:date,id:''});
  if(options.ids?.length===2)assert.deepEqual(asked,[date]);
 }
});

test('retrying Working data after an empty or failed calendar keeps the same day',async()=>{
 for(const refuse of [true,false]){
  assert.equal((await working({ids:[],retry:true,refuse})).id,'retry');
 }
});
test('an unrecorded working snapshot stays separate from a recorded close on its day',async()=>{
 assert.equal((await working({frame:'scratch',snapshotId:'scratch',historical:false})).id,'scratch');
 assert.equal((await working({frame:'scratch',snapshotId:'unrelated',historical:false})).id,'');
});

test('Back restores an unpriced working date without selecting another close',async()=>{
 assert.deepEqual(await working({ids:[],backToEmpty:true}),{id:'',day:date,loaded:[],asked:[]});
});
