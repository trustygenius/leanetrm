import test from 'node:test';
import assert from 'node:assert/strict';
import {browserAvailable,browserTestTimeout,withBrowserPage} from './browser-page.mjs';

test('option details open the policy-bound lifecycle workspace and offer no event writes or request checks',{skip:!browserAvailable,timeout:browserTestTimeout},()=>withBrowserPage('<div id="host"></div>',async evaluate=>{
 const result=await evaluate(`(async()=>{
  const {readOptionView}=await import('/futures-option-view.js');const sent=[];let opened=0;
  const allowed={allowed:true,reason:null},h={tradeId:'synthetic-trade',component:'option',tradeReference:'TR-1',instrumentReference:'IN-1',book:'Synthetic book',revision:'1',executedAt:'2026-11-02T15:00:00Z',booking:{tradeDate:'2026-11-02'},currency:'USD',actions:{exercise:allowed,assignment:allowed,instruction:allowed}};
  const read=await readOptionView(async(path)=>{sent.push(path);return {tradeId:h.tradeId,lots:'2',openLots:'2',events:[],commissions:[]};},{snapshotId:'synthetic-frame'},h,{surface:null,busy:()=>false,lifecycle(){opened++;}});
  read.view('America/Chicago').termsContent(document.querySelector('#host'));
  document.querySelector('#option-open-lifecycle')?.click();
  return {opened,sent,legacy:!!document.querySelector('#option-exercise,#option-assign,#option-abandon,#option-instruct-exercise,#option-lifecycle-status,#option-lifecycle-dismiss'),text:document.querySelector('#host').textContent};
 })()`);
 assert.equal(result.opened,1);assert.equal(result.legacy,false);assert.deepEqual(result.sent,['options/holding']);assert.match(result.text,/saved action policies/i);
}));

test('Open Lifecycle is off while the page is busy and follows the page after, as it would be refused then without a word',{skip:!browserAvailable,timeout:browserTestTimeout},()=>withBrowserPage('<div id="host"></div>',async evaluate=>{
 const result=await evaluate(`(async()=>{
  const {readOptionView}=await import('/futures-option-view.js');let busy=true,opened=0;
  const allowed={allowed:true,reason:null},h={tradeId:'synthetic-trade',component:'option',tradeReference:'TR-1',instrumentReference:'IN-1',book:'Synthetic book',revision:'1',executedAt:'2026-11-02T15:00:00Z',booking:{tradeDate:'2026-11-02'},currency:'USD',actions:{exercise:allowed,assignment:allowed,instruction:allowed}};
  const read=await readOptionView(async()=>({tradeId:h.tradeId,lots:'2',openLots:'2',events:[],commissions:[]}),{snapshotId:'synthetic-frame'},h,{surface:null,busy:()=>busy,lifecycle(){opened++;}});
  // The page's own rule for its controls: those a view does not keep itself are off while the page is busy.
  const follow=()=>{for(const control of document.querySelectorAll('button'))if(!control.closest('[data-own-controls]'))control.disabled=busy;};
  const button=()=>document.querySelector('#option-open-lifecycle'),press=()=>{button().click();return {off:button().disabled,opened};};
  read.view('America/Chicago').termsContent(document.querySelector('#host'));
  const drawnBusy=press();busy=false;follow();const idle=press();busy=true;follow();
  return {drawnBusy,idle,busyAgain:press()};
 })()`);
 assert.deepEqual(result,{drawnBusy:{off:true,opened:0},idle:{off:false,opened:1},busyAgain:{off:true,opened:1}});
}));
