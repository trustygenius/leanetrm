import test from 'node:test';
import assert from 'node:assert/strict';
import {readFileSync} from 'node:fs';
import {browserAvailable,browserTestTimeout,withBrowserPage} from './browser-page.mjs';
const fixture=JSON.parse(readFileSync(new URL('./fixtures/desk.json',import.meta.url),'utf8'));

test('a completed optional curve cell retains its row identity for later visible refresh demand',{skip:!browserAvailable,timeout:browserTestTimeout},()=>withBrowserPage('<div id="host"></div>',async evaluate=>{
 const result=await evaluate(`(async()=>{const {deskCells}=await import('/desk-view.js'),{positionRows}=await import('/desk-model.js'),{setCurveNames}=await import('/market-view.js');const fixture=${JSON.stringify(fixture)};setCurveNames(fixture.curveNames);const rows=positionRows([fixture.holdings[0]]),cell=deskCells(rows,new Map([[rows[0].commodity,'#123456']]),{},()=> 'Synthetic unavailable shape',['curve'])(0,0);return {row:cell.dataset.shapeRow,shape:!!cell.querySelector('svg.sparkline')};})()`);
 assert.deepEqual(result,{row:'0',shape:true});
}));

test('equal schedules materialize after an authorized context change and retain their nodes on an unchanged repaint',{skip:!browserAvailable,timeout:browserTestTimeout},()=>withBrowserPage('<div id="host"><div id="head"></div><div id="tabs"></div><div id="body"><div id="view"></div></div></div>',async evaluate=>{
 const result=await evaluate(`(async()=>{
  const {setupPositionPanel}=await import('/position-panel.js'),{positionRows}=await import('/desk-model.js'),{setCurveNames}=await import('/market-view.js');
  const fixture=${JSON.stringify(fixture)};setCurveNames(fixture.curveNames);const holding=fixture.holdings[0],row=positionRows([holding])[0],pending=[];
  const formats=Object.fromEntries(['money','quantity','price','mark','markMinusPrice'].map(k=>[k,v=>v]));let context='first',draws=0;
  const input={holding,row,formats,color:'#123456',risk:{state:'none'}},read={view:()=>({terms:[],history:[],scheduleKey:'equal-authorized-content',schedules:host=>{draws++;host.textContent='Payment schedule';return()=>{};}})};
  const panel=setupPositionPanel({element:part=>document.querySelector('#'+part),form(){},reveal(){},focusForm(){}},{zone:()=> 'UTC',busy:()=>false,canAmend:()=>false,curveListed:()=>false,context:()=>context,read:()=>new Promise(resolve=>pending.push(resolve)),amendment:{shown:()=>false,open(){},close:async()=>{}},onDenied(){throw Error('Unexpected denial');}});
  const tick=()=>new Promise(resolve=>setTimeout(resolve,0));panel.show(input,'schedules');pending.shift()(read);await tick();
  context='second';panel.update(input);pending.shift()(read);await tick();const retained=document.querySelector('.position-side-schedules');panel.update(input);
  return {text:document.querySelector('#view').textContent,draws,retained:retained===document.querySelector('.position-side-schedules')};
 })()`);
 assert.deepEqual(result,{text:'Payment schedule',draws:2,retained:true});
}));

for(const protectedWidget of [false,true])test(protectedWidget?'a pending operational widget survives a context replacement until its command releases it':'an unchanged read-only section keeps its node while a newer context is read',{skip:!browserAvailable,timeout:browserTestTimeout},()=>withBrowserPage('<div id="host"><div id="head"></div><div id="tabs"></div><div id="body"><div id="view"></div></div></div>',async evaluate=>{
 const result=await evaluate(`(async()=>{
  const {setupPositionPanel}=await import('/position-panel.js'),{positionRows}=await import('/desk-model.js'),{setCurveNames}=await import('/market-view.js');
  const fixture=${JSON.stringify(fixture)};setCurveNames(fixture.curveNames);const holding=fixture.holdings[0],row=positionRows([holding])[0],requests=[];
  const formats=Object.fromEntries(['money','quantity','price','mark','markMinusPrice'].map(k=>[k,v=>v]));let context='first',blocked=${protectedWidget};
  const input={holding,row,formats,color:'#123456',risk:{state:'none'}},native=at=>({updatesBlocked:()=>blocked,view:()=>({terms:[{title:'Retained terms',rows:[['Trade','Synthetic contract']]}],history:[],actions:[{id:'manage',label:'Manage',run(){}}],...(${protectedWidget}?{termsContent:host=>{const entry=document.createElement('input');entry.id='operational';entry.value=at;host.append(entry);return()=>entry.remove();}}:{})})});
  const panel=setupPositionPanel({element:part=>document.querySelector('#'+part),form(){},reveal(){},focusForm(){}},{zone:()=> 'UTC',busy:()=>false,canAmend:()=>false,curveListed:()=>false,context:()=>context,read:()=>new Promise(resolve=>requests.push({at:context,resolve:()=>resolve(native(context))})),amendment:{shown:()=>false,open(){},close:async()=>{}},onDenied(){throw Error('Unexpected denial');}});
  const tick=()=>new Promise(resolve=>setTimeout(resolve,0));panel.show(input,'terms');requests[0].resolve();await tick();
  const section=document.querySelector('#view .side-panel-section'),entry=document.querySelector('#operational');if(entry)entry.value='Keep this entered note';
  context='second';panel.update(input);await tick();
  const during={same:section===document.querySelector('#view .side-panel-section'),retained:!entry||entry===document.querySelector('#operational')&&entry.value==='Keep this entered note',reads:requests.length,refreshing:document.querySelector('#view').textContent.includes('Refreshing position details')};
  if(${protectedWidget}){blocked=false;panel.update(input);await tick();}
  requests[1]?.resolve();await tick();
  return {during,reads:requests.map(r=>r.at),same:section===document.querySelector('#view .side-panel-section'),refreshing:document.querySelector('#view').textContent.includes('Refreshing position details'),widget:document.querySelector('#operational')?.value??null};
 })()`);
 assert.deepEqual(result.during,{same:true,retained:true,reads:protectedWidget?1:2,refreshing:!protectedWidget});
 assert.deepEqual(result.reads,['first','second']);
 assert.equal(result.same,true);assert.equal(result.refreshing,false);
 assert.equal(result.widget,protectedWidget?'second':null);
}));

test('operational schedule edits keep their widget until the shared leave guard allows a tab change',{skip:!browserAvailable,timeout:browserTestTimeout},()=>withBrowserPage('<div id="host"><div id="head"></div><div id="tabs"></div><div id="body"><div id="view"></div></div></div>',async evaluate=>{
 const result=await evaluate(`(async()=>{
  const {setupPositionPanel}=await import('/position-panel.js'),{positionRows}=await import('/desk-model.js'),{setCurveNames}=await import('/market-view.js');
  const fixture=${JSON.stringify(fixture)};setCurveNames(fixture.curveNames);const holding=fixture.holdings[0],row=positionRows([holding])[0];let answer,asks=0,destroyed=0;
  const read={unsaved:()=>true,updatesBlocked:()=>true,view:()=>({terms:[],history:[],schedules:host=>{host.textContent='Synthetic edited schedule';return()=>destroyed++;}})};
  const panel=setupPositionPanel({element:part=>document.querySelector('#'+part),form(){},reveal(){},focusForm(){}},{zone:()=> 'UTC',busy:()=>false,leave:()=>{asks++;return new Promise(r=>answer=r);},canAmend:()=>false,curveListed:()=>false,context:()=> 'same',read:async()=>read,amendment:{shown:()=>false,open(){},close:async()=>{}},onDenied(){}});
  const formats=Object.fromEntries(['money','quantity','price','mark','markMinusPrice'].map(k=>[k,v=>v])),tick=()=>new Promise(r=>setTimeout(r,0));
  panel.show({holding,row,formats,color:'#123456',risk:{state:'none'}},'schedules');await tick();const widget=document.querySelector('.position-side-schedules');
  document.querySelector('#tabs-terms').click();const held=widget===document.querySelector('.position-side-schedules')&&document.querySelector('#tabs-schedules').getAttribute('aria-selected')==='true';
  answer(false);await tick();const kept=widget===document.querySelector('.position-side-schedules');document.querySelector('#tabs-terms').click();answer(true);await tick();
  return {asks,held,kept,destroyed,selected:document.querySelector('#tabs-terms').getAttribute('aria-selected')};
 })()`);
 assert.deepEqual(result,{asks:2,held:true,kept:true,destroyed:1,selected:'true'});

}));

test('a position without Side schedules has no Side schedules tab, and the tab kept from another position gives way to Terms',{skip:!browserAvailable,timeout:browserTestTimeout},()=>withBrowserPage('<div id="host"><div id="head"></div><div id="tabs"></div><div id="body"><div id="view"></div></div></div>',async evaluate=>{
 const result=await evaluate(`(async()=>{
  const {setupPositionPanel}=await import('/position-panel.js'),{positionRows}=await import('/desk-model.js'),{setCurveNames}=await import('/market-view.js');
  const fixture=${JSON.stringify(fixture)};setCurveNames(fixture.curveNames);
  const formats=Object.fromEntries(['money','quantity','price','mark','markMinusPrice'].map(k=>[k,v=>v]));
  const input=holding=>({holding,row:positionRows([holding])[0],formats,color:'#123456',risk:{state:'none'}}),swap=fixture.holdings[0],future=fixture.holdings[1];
  const read={view:()=>({terms:[],history:[],schedules:host=>{host.textContent='Payment schedule';return()=>{};}})};
  const panel=setupPositionPanel({element:part=>document.querySelector('#'+part),form(){},reveal(){},focusForm(){}},{zone:()=> 'UTC',busy:()=>false,canAmend:()=>false,curveListed:()=>false,context:()=> 'same',read:async()=>read,amendment:{shown:()=>false,open(){},close:async()=>{}},onDenied(){throw Error('Unexpected denial');}});
  const tick=()=>new Promise(resolve=>setTimeout(resolve,0)),tabs=()=>[...document.querySelectorAll('#tabs [role=tab]')].map(t=>t.textContent+(t.getAttribute('aria-selected')==='true'?'*':''));
  panel.show(input(swap),'schedules');await tick();const withSides=tabs();
  panel.show(input(future));await tick();const without=tabs();
  let refused='';try{panel.show(input(future),'schedules');}catch(error){refused=error.message;}
  panel.show(input(swap));await tick();const back=tabs();
  return {types:[swap.instrumentType,future.instrumentType],withSides,without,refused,back};
 })()`);
 assert.deepEqual(result,{types:['financial_swap','future'],withSides:['Terms','Side schedules*','Risk','History'],without:['Terms*','Risk','History'],refused:'Choose an available position tab.',
  back:['Terms','Side schedules*','Risk','History']},'the tab a trader chose comes back on the next position that has it');
}));

test('updating a position with a changed deal amountFormat reloads Terms instead of keeping stale formatting',{skip:!browserAvailable,timeout:browserTestTimeout},()=>withBrowserPage('<div id="host"><div id="head"></div><div id="tabs"></div><div id="body"><div id="view"></div></div></div>',async evaluate=>{
 const result=await evaluate(`(async()=>{
  const {setupPositionPanel}=await import('/position-panel.js'),{positionRows}=await import('/desk-model.js'),{setCurveNames}=await import('/market-view.js');
  const fixture=${JSON.stringify(fixture)};setCurveNames(fixture.curveNames);
  const base=fixture.holdings[0],reads=[];
  const makeInput=(money)=>{
   const holding={...base,amountFormat:{money,price:4,quantity:3,factor:6}};
   const formats=Object.fromEntries(['money','quantity','price','mark','markMinusPrice'].map(k=>[k,v=>k==='money'?'dp'+money+':'+v:v]));
   return {holding,row:positionRows([holding])[0],formats,color:'#123456',risk:{state:'none'}};
  };
  const panel=setupPositionPanel({element:part=>document.querySelector('#'+part),form(){},reveal(){},focusForm(){}},{
   zone:()=>'UTC',busy:()=>false,canAmend:()=>false,curveListed:()=>false,context:()=>'same',
   read:async(h,formats)=>{reads.push(h.amountFormat.money);return {amend:{allowed:false,reason:'read-only'},view:()=>({terms:[{title:'Settlement lifecycle',rows:[['Remaining contractual value',formats.money('1/3')+' USD']]}],history:[]})};},
   amendment:{shown:()=>false,open(){},close:async()=>{}},onDenied(){throw Error('Unexpected denial');},
  });
  const tick=()=>new Promise(r=>setTimeout(r,0));
  panel.show(makeInput(3),'terms');await tick();
  const initial=document.querySelector('#view').textContent;
  panel.update(makeInput(3));await tick();
  const afterSame=reads.length;
  panel.update(makeInput(2));await tick();
  const updated=document.querySelector('#view').textContent;
  return {reads,afterSame,initial,updated};
 })()`);
 assert.deepEqual(result.reads,[3,2]);
 assert.equal(result.afterSame,1);
 assert.ok(result.initial.includes('dp3:1/3 USD'));
 assert.ok(result.updated.includes('dp2:1/3 USD'));
}));
