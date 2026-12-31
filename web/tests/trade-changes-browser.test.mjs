import test from 'node:test';
import assert from 'node:assert/strict';
import {browserAvailable,browserTestTimeout,withBrowserPage} from './browser-page.mjs';
import {approvedRequest,termLabel,termValue} from '../dist/trade-changes.js';
import {PendingCommand} from '../dist/pending-command.js';
import {bookingNote} from '../dist/ticket-preview.js';
import {knownTradeRejection,releasesRetained} from '../dist/trade-requests.js';
import {pageAvailable} from '../dist/navigation-groups.js';

const book='d1000000-0000-0000-0000-000000000001',other='d1000000-0000-0000-0000-000000000002',unknown='d1000000-0000-0000-0000-000000000009';
const proposal={operationId:'a0000000-0000-0000-0000-000000000001',tradeId:'t',tradeReference:'TR-1000007',product:'futures',baseRevision:1,effectiveAt:'2020-12-18T16:00:00.000000Z',
 reason:'Synthetic correction',changes:{values:[{path:['executionPrice'],from:'3',to:'3.05'},{path:['bookId'],from:book,to:other}],others:0,replacesEarlier:false},names:{[book]:'Synthetic book 1',[other]:'Synthetic book 2'},
 proposedBy:'Synthetic trader',proposedAt:'2021-01-04T15:00:00.000000Z',expiresAt:'2021-01-07T15:00:00.000000Z',state:'waiting',mine:false,decidedBy:null,decidedAt:null,note:null,command:null};
const command={path:'futures/amend',body:{operationId:proposal.operationId,snapshotId:'this-session',lots:'1'}};
const directory=(changes={},of={})=>({canApprove:true,canAmend:false,policy:{secondPerson:1,freeHours:0},proposals:[{...proposal,...changes}],...of});
const settle=()=>new Promise(r=>setTimeout(r,50));
const page='<link rel="stylesheet" href="/app.css"><main id="host"></main>';
const mount=read=>`(async()=>{const {setupTradeChanges}=await import('/trade-changes.js');window.calls=[];window.failure=undefined;
 window.view=setupTradeChanges(document.querySelector('#host'),{busy:()=>false,zone:()=>'America/New_York',
  act:async work=>{try{await work();}catch(error){window.failure=error.message;}},
  api:async(path,body)=>{calls.push({path,body:structuredClone(body)});return structuredClone(${JSON.stringify(read)});}});await view.load();})()`;
const open="document.querySelector('[data-trade-change]').click()";
const press=action=>`document.querySelector('[data-trade-changes="${action}"]').click()`;
const visible=action=>`!!document.querySelector('[data-trade-changes="${action}"]')`;

test('a term and its value are shown in words, with the names and the time zone of the reader',()=>{
 assert.equal(termLabel(['executionPrice']),'Execution Price');
 assert.equal(termLabel(['counterpartyId']),'Counterparty');
 for(const start of ['boundaryAt','effectiveDay'])assert.equal(termLabel([start]),'New terms from');
 assert.equal(termLabel(['counterpartyRevision']),'Counterparty record version');
 assert.equal(termLabel(['booking','legs','0','quantity']),'Booking · Legs · 1 · Quantity');
 const time=value=>`at ${value}`;
 assert.equal(termValue(book,{[book]:'Synthetic book 1'},time),'Synthetic book 1');
 assert.equal(termValue(unknown,{[unknown]:null},time),'A record without a name here');
 assert.equal(termValue('2020-12-18T16:00:00Z',{},time),'at 2020-12-18T16:00:00Z');
 assert.equal(termValue('3.050',{},time),'3.050');
 assert.equal(termValue(false,{},time),'No');
 assert.equal(termValue(undefined,{},time),'None');
 assert.equal(termValue('RT',{},time,'market'),'Real-time');
 assert.equal(termValue('DA',{},time,'market'),'Day-ahead');
 assert.equal(termValue('RT',{},time,'code'),'RT');
});

test('an approved request is sent as the backend returns it, and not at all without an open close',()=>{
 assert.deepEqual(approvedRequest(command),command.body);
 const gas={path:'tickets/amend',body:{operationId:'x',context:{snapshotId:'this-session',knowledgeMode:'current'}}};
 assert.deepEqual(approvedRequest(gas),gas.body);
 for(const closed of [{...command.body,snapshotId:null},{...gas.body,context:{...gas.body.context,snapshotId:null}}])
  assert.throws(()=>approvedRequest({path:'futures/amend',body:closed}),/not open here/);
});

test('a refusal for approval finishes the request it answers, also on a retry',()=>{
 for(const code of ['trade_change_needs_approval','trade_change_sent']){
  assert.equal(knownTradeRejection(code),true);
  for(const path of ['futures/amend','swaps/amend'])for(const retrying of [false,true])assert.equal(releasesRetained(path,code,retrying),true);
 }
 assert.equal(releasesRetained('futures/amend','futures_input',true),false);
});

test('a change that was sent for approval is no longer an unconfirmed request, whichever form sent it',()=>{
 for(const retrying of [false,true]){
  const pending=new PendingCommand(()=>false);pending.begin('tickets/amend',{tradeId:'one'});
  if(retrying){pending.sending();pending.failed('response_unknown');assert.ok(pending.command);}
  const uncertain=pending.sending();pending.failed('trade_change_sent',uncertain);
  assert.equal(pending.command,undefined);
 }
});

test('a gas ticket says that its change was sent, not that it was refused',()=>{
 const sent=Object.assign(Error('Sent for approval.'),{code:'trade_change_sent'});
 for(const kept of [false,true])assert.equal(bookingNote(sent,kept),'Sent for approval.');
 assert.equal(bookingNote(Error('Too late.'),false),'Booking refused: Too late.');
 assert.equal(bookingNote(Error('No answer.'),true),'The booking is not confirmed: No answer.');
});

test('the page is listed for those who change trades and those who approve it',()=>{
 const reads=['ReadMarketData','ReadTrades','ReadTradeParties'];
 assert.equal(pageAvailable('trade-changes',reads),false);
 assert.equal(pageAvailable('trade-changes',[...reads,'AmendTrade']),true);
 assert.equal(pageAvailable('trade-changes',[...reads,'ApproveTradeChanges']),true);
 assert.equal(pageAvailable('trade-changes',['ReadMarketData','ReadTrades','ApproveTradeChanges']),false);
});

test('an approver reads what changes and approves it, and a rejection needs a reason',{skip:!browserAvailable,timeout:browserTestTimeout},()=>withBrowserPage(page,async evaluate=>{
 await evaluate(mount(directory()));await evaluate(open);
 const shown=await evaluate("document.querySelector('[data-trade-changes=detail]').textContent");
 for(const text of ['TR-1000007','Synthetic trader','Synthetic correction','Execution Price','3.05','Synthetic book 1','Synthetic book 2'])assert.ok(shown.includes(text),text);
 for(const raw of [book,'waiting','T15:00'])assert.ok(!shown.includes(raw),raw);
 // The facts are laid out by the shared style, and its name is no text of the page.
 assert.equal(await evaluate("document.querySelector('.audit-details-facts').firstElementChild.textContent"),'State');
 assert.doesNotMatch(shown,/audit-details/);
 // 15:00 UTC is 10:00 in New York in January.
 assert.match(shown,/10:00/);
 await evaluate(press('reject'));await settle();
 assert.match(await evaluate('failure'),/Say why/);assert.equal(await evaluate('calls.length'),1);
 await evaluate(press('approve'));await settle();
 assert.deepEqual(await evaluate('calls[1]'),{path:'trade-changes/decide',body:{operationId:proposal.operationId,decision:'approved',note:''}});
 assert.match(await evaluate("document.querySelector('[data-trade-changes=message]').textContent"),/Synthetic trader can now apply/);
}));

test('the sender can withdraw a waiting change but not approve it, and applies an approved one',{skip:!browserAvailable,timeout:browserTestTimeout},()=>withBrowserPage(page,async evaluate=>{
 await evaluate(mount(directory({mine:true})));await evaluate(open);
 assert.deepEqual([await evaluate(visible('approve')),await evaluate(visible('reject')),await evaluate(visible('withdraw')),await evaluate(visible('apply'))],[false,false,true,false]);
 await evaluate(mount(directory({mine:true,state:'approved',decidedBy:'Synthetic approver',decidedAt:'2021-01-04T16:00:00.000000Z',command})));await evaluate(open);
 assert.deepEqual([await evaluate(visible('withdraw')),await evaluate(visible('apply'))],[false,true]);
 await evaluate(press('apply'));await settle();
 assert.deepEqual(await evaluate('calls[1]'),{path:'futures/amend',body:{...command.body,snapshotId:'this-session'}});
}));

test('somebody who may not approve is offered nothing, and values that are not listed are counted',{skip:!browserAvailable,timeout:browserTestTimeout},()=>withBrowserPage(page,async evaluate=>{
 await evaluate(mount(directory({changes:{...proposal.changes,others:4}},{canApprove:false})));await evaluate(open);
 assert.deepEqual([await evaluate(visible('approve')),await evaluate(visible('withdraw'))],[false,false]);
 assert.match(await evaluate("document.querySelector('[data-trade-changes=detail]').textContent"),/4 more values change and are not listed/);
}));

test('an approver is told when a change also replaces terms from before the last one',{skip:!browserAvailable,timeout:browserTestTimeout},()=>withBrowserPage(page,async evaluate=>{
 for(const replacesEarlier of [false,true]){
  await evaluate(mount(directory({changes:{...proposal.changes,replacesEarlier}})));await evaluate(open);
  assert.equal((await evaluate("document.querySelector('[data-trade-changes=detail]').textContent")).includes('This change starts before the last one'),replacesEarlier);
 }
}));

test('a refused change is sent for approval only when the person says so',{skip:!browserAvailable,timeout:browserTestTimeout},()=>withBrowserPage(page,async evaluate=>{
 const ask=(code,answer,status)=>evaluate(`(async()=>{const {askForApproval}=await import('/trade-changes.js');let asked=0,sent;window.confirm=()=>{asked++;return ${answer};};
  try{const r=await askForApproval(Object.assign(Error('refused'),{code:'${code}'}),async headers=>{sent=headers;return new Response('{}',{status:${status}});});return {asked,sent,status:r.status};}
  catch(error){return {asked,sent,code:error.code};}})()`);
 const header={'X-OpenETRM-Trade-Change':'send-for-approval'};
 assert.deepEqual(await ask('futures_input',true,202),{asked:0,code:'futures_input'});
 assert.deepEqual(await ask('trade_change_needs_approval',false,202),{asked:1,code:'trade_change_needs_approval'});
 assert.deepEqual(await ask('trade_change_needs_approval',true,202),{asked:1,sent:header,code:'trade_change_sent'});
 // The policy was turned off in between: the change was saved.
 assert.deepEqual(await ask('trade_change_needs_approval',true,200),{asked:1,sent:header,status:200});
}));
