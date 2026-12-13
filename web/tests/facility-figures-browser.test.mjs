import assert from 'node:assert/strict';
import test from 'node:test';
import {browserAvailable,browserTestTimeout,withBrowserPage} from './browser-page.mjs';

const browser={skip:!browserAvailable,timeout:browserTestTimeout};
const profile=`{id:'river',name:'River storage',kind:'storage',quantity:'MMBtu',inputLocation:'Inlet',inputCurve:'Gas index',inputAdjustment:'0',
 outputLocation:'Outlet',outputCurve:'Gas index',outputAdjustment:'0',
 hourlyRatchets:[{lower:'0',upper:'500',injectionPerHour:'10',withdrawalPerHour:'9'},{lower:'500',upper:'1000',injectionPerHour:'6',withdrawalPerHour:'12'}],
 ratchets:[{lower:'0',upper:'1000',maximumDailyInjection:'150',maximumDailyWithdrawal:'130'}]}`;

test('the facility desk draws ratchets and meter days with exact values kept beside them',browser,()=>withBrowserPage('<main></main>',async evaluate=>{
 const result=await evaluate(`(async()=>{
  const {setupFacilityTrades}=await import('/facility-trades.js'),root=document.querySelector('main');
  const widget=setupFacilityTrades(root,{context:()=>({effectiveOn:'2021-01-15'}),busy:()=>false,zone:()=>'UTC',permission:()=>false,act:fn=>fn(),tradeInspection:()=>null,openTrade:async()=>{},
   api:async path=>path==='desk/facilities'?{profiles:[${profile}],working:true}:{totals:[{stage:'Measured inject',unit:'MMBtu',numerator:'190',denominator:'1'}],trades:[],
    meters:[{day:'2021-01-01',point:'Inlet',unit:'MMBtu',measured:'100',allocated:'60',unallocated:'40',currentSource:true},
     {day:'2021-01-02',point:'Inlet',unit:'MMBtu',measured:'90',allocated:'92',unallocated:'-2',currentSource:false}]}});
  await widget.load();
  return {ratchetCharts:root.querySelectorAll('svg.storage-chart').length,bandValues:[...root.querySelectorAll('details')].filter(d=>d.querySelector('summary')?.textContent==='Band values').map(d=>d.textContent),
   meterChart:!!root.querySelector('svg.facility-figure'),over:root.querySelectorAll('svg.facility-figure [data-segment=over]').length,unallocated:root.querySelectorAll('svg.facility-figure [data-segment=unallocated]').length,
   legend:root.querySelector('.facility-figure-legend')?.textContent,tips:[...root.querySelectorAll('svg.facility-figure title')].map(t=>t.textContent)};
 })()`);
 assert.equal(result.ratchetCharts,2,'Physical and commercial ratchets are both drawn');
 assert.equal(result.bandValues.length,2);assert.match(result.bandValues[0],/500/);assert.match(result.bandValues[1],/150/);
 assert.equal(result.meterChart,true);assert.equal(result.unallocated,1);assert.equal(result.over,1,'The corrected report with a larger allocation is marked as over-allocated');
 assert.match(result.legend,/Allocated above the report/);
 assert.match(result.tips[1],/Reported 90 MMBtu/);assert.match(result.tips[1],/Allocated 92 MMBtu/);assert.match(result.tips[1],/Unallocated -2 MMBtu/);assert.match(result.tips[1],/Earlier meter revision/);
}));

test('the facility desk asks for a profile when several exist and explains empty volumes and links',browser,()=>withBrowserPage('<main></main>',async evaluate=>{
 const result=await evaluate(`(async()=>{
  const {setupFacilityTrades}=await import('/facility-trades.js'),root=document.querySelector('main'),reports=[];
  const second={...${profile},id:'lake',name:'Lake storage'};
  const widget=setupFacilityTrades(root,{context:()=>({effectiveOn:'2021-01-15'}),busy:()=>false,zone:()=>'UTC',permission:()=>true,act:fn=>fn(),tradeInspection:()=>null,openTrade:async()=>{},
   api:async(path,body)=>path==='desk/facilities'?{profiles:[${profile},second],working:true}:(reports.push(body.profileId),{totals:[],meters:[],trades:[]})});
  await widget.load();const choose=root.innerText,before=[...reports];
  const picker=root.querySelector('select');picker.value='lake';picker.dispatchEvent(new Event('change'));
  for(let i=0;i<100&&!reports.length;i++)await new Promise(r=>setTimeout(r,10));
  for(let i=0;i<100&&!/No trades are linked/.test(root.innerText);i++)await new Promise(r=>setTimeout(r,10));
  return {choose,before,reports,empty:root.innerText};
 })()`);
 assert.match(result.choose,/Choose a facility profile to read/);assert.deepEqual(result.before,[],'No profile is read before one is chosen');
 assert.deepEqual(result.reports,['lake']);
 assert.match(result.empty,/No facility quantities are reported/);assert.match(result.empty,/No trades are linked/);assert.match(result.empty,/Link a trade to this facility/);
}));

test('a trade’s facility track summarizes each Side by day and keeps the exact values',browser,()=>withBrowserPage('<main></main>',async evaluate=>{
 const result=await evaluate(`(async()=>{
  const {facilityAllocationTrack}=await import('/facility-allocation-track.js');
  const track=facilityAllocationTrack([
   {obligationId:'a',sideCode:'receipt',day:'2021-01-01',quantity:'60',unit:'MMBtu',state:'planned',finalQuantity:'60',finalState:'final'},
   {obligationId:'b',sideCode:'receipt',day:'2021-01-02',quantity:null,unit:'MMBtu',state:'no_current_allocation',finalQuantity:null,finalState:'missing'}]);
  document.querySelector('main').append(track);
  return {text:track.textContent,bars:track.querySelectorAll('svg [data-segment=planned]').length,finals:track.querySelectorAll('svg [data-segment=final]').length,rows:track.querySelectorAll('tbody tr').length};
 })()`);
 assert.match(result.text,/Physical Side receipt/);assert.match(result.text,/1 day planned/);assert.match(result.text,/1 accepted as final/);assert.match(result.text,/1 removed from plan/);
 assert.equal(result.bars,1);assert.equal(result.finals,1);assert.equal(result.rows,2);
 assert.match(result.text,/Removed from plan/);assert.doesNotMatch(result.text,/no_current_allocation/);
}));

test('a facility overview lists breached intervals in words and explains a missing path and missing ratchets',browser,()=>withBrowserPage('<main></main>',async evaluate=>{
 const result=await evaluate(`(async()=>{
  const {drawFacilityInsight}=await import('/facility-insight.js'),host=document.querySelector('main');
  const summary={unit:'MMBtu',closing:'990',headroom:'10',fillPercent:'99.0',assessment:'breached',breaches:1,plan:'none',source:'exact',measuredThrough:'2032-03-14T08:00:00Z',reason:null};
  const interval=(from,through,breach)=>({from,through,opening:'900',closing:'990',injectionPerHour:'30',withdrawalPerHour:'0',breach});
  drawFacilityInsight(host,summary,{quantity:'MMBtu',ratchets:{rulesRevision:2,bands:[]},plan:null,measured:{from:'2032-03-14T05:00:00Z',through:'2032-03-14T08:00:00Z',rulesRevision:2,minimum:'0',maximum:'1000',edges:[],
   intervals:[interval('2032-03-14T05:00:00Z','2032-03-14T06:00:00Z',null),interval('2032-03-14T06:00:00Z','2032-03-14T08:00:00Z','Injection above the ratchet limit')]}},'UTC');
  const breached=host.querySelector('.facility-breaches')?.textContent;
  drawFacilityInsight(host,{...summary,closing:null,headroom:null,fillPercent:null,assessment:'unassessed',breaches:0,measuredThrough:null,reason:'No opening evidence'},{quantity:'MMBtu',ratchets:{rulesRevision:1,bands:[]},plan:null,measured:null},'UTC');
  return {breached,empty:host.textContent};
 })()`);
 assert.match(result.breached,/Injection above the ratchet limit/);assert.doesNotMatch(result.breached,/Z/);
 assert.match(result.empty,/No inventory path is drawn because no measured activity or chosen plan is recorded/);
 assert.match(result.empty,/No ratchet bands are defined in rule revision 1/);
}));
