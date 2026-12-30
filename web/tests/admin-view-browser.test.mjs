import test from 'node:test';
import assert from 'node:assert/strict';
import {contrast} from './theme-tokens.mjs';
import {readFile} from 'node:fs/promises';
import {browserAvailable,browserTestTimeout,withBrowserPage} from './browser-page.mjs';

const html=await readFile(new URL('../src/index.html',import.meta.url),'utf8');
const page=html.match(/<section id="admin-page" hidden>[\s\S]*?<\/section>/)?.[0].replace(' hidden','');
assert.ok(page,'The browser check uses the application’s Accounts markup.');
const options={skip:!browserAvailable,timeout:browserTestTimeout};
const member={id:'synthetic-member',login:'synthetic_person',name:'Synthetic person',kind:'human',enabled:true,version:3,roles:['reserved_access']};
const directory={members:[member],roles:[
 {code:'reader',name:'Reader',permissions:['ReadMarketData'],assignable:true},
 {code:'reserved_access',name:'Reserved access',permissions:null,assignable:true},
 {code:'empty_access',name:'Empty access',permissions:[],assignable:true},
 {code:'agent_only',name:'Agent only',permissions:['ReadTrades'],assignable:false},
],conflicts:[],accountConflicts:[],reasonNeedsAnother:null,
 audit:[{operationId:'synthetic-operation',at:'2026-01-02T12:00:00Z',actor:'Synthetic administrator',action:'create',conflictReason:null,before:null,after:member}],
 kinds:[{code:'human',name:'Person',creatable:true},{code:'agent',name:'Agent',creatable:false}],canCreate:true};

async function setup(evaluate,reply=directory){
 await evaluate(`(async()=>{
  const {setupAdministration}=await import('/admin-view.js');
  window.reply=${JSON.stringify(reply)};window.requests=[];window.deniedPath='';window.action=Promise.resolve();
  window.view=setupAdministration(work=>window.action=work(),async(path,body)=>{
   requests.push({path,body});
   if(path===deniedPath)throw Object.assign(Error('Access ended.'),{code:'access_denied'});
   if(path==='admin')return window.deliveredDirectory=structuredClone(reply);
   if(path==='admin/agent-access?person=synthetic-member')return window.report;
   if(path==='assistant/grants/workspace')return {current:[],history:[],vendors:[]};
   if(path==='admin/update'){if(window.refusal)throw Object.assign(Error('Refused.'),{code:refusal});return reply.members[0];}
   if(path==='admin/reviews')return {reviews:window.reviews??[]};
   if(path==='admin/reviews/record')return window.recorded={id:body.operationId,at:'2026-01-03T12:00:00Z',reviewer:'Synthetic administrator',reviewerLogin:'synthetic_admin',
    note:body.note,accounts:body.members.length,members:body.members};
   if(path==='admin/tokens')return {allowedScopes:['ReadMarketData','ReadTrades','RunScenario'],maxLifetimeDays:366,tokens:[],audit:[]};
   throw Error('Unexpected synthetic API request.');
  },()=>false,()=>'UTC',()=>'synthetic-administrator',async()=>{},{available:()=>true});
  await view.load();
 })()`);
}
test('Agent access shows saved permission decisions, preserves edits and clears on denial or a late reply',options,()=>withBrowserPage('<link rel="stylesheet" href="/app.css">'+page,async evaluate=>{
 await setup(evaluate);
 const open="document.querySelector('#admin-members [data-agent-access]').click();action";
 await evaluate(`document.querySelector('#admin-name').value='Unsaved';
 window.report={person:'Synthetic person',login:'synthetic_person',checkedAt:'2026-01-03T12:00:00Z',agents:[
 {agent:'Market guide',version:4,canAsk:false,blockers:['grant'],allowedRoles:['Trader'],matchedRoles:['Trader'],
 tools:[{code:'read_trades',permissions:['ReadMarketData','ReadTrades'],allowed:false}],
 permissions:[{permission:'ReadTrades',personRoles:['Trader','Risk analyst'],agentRoles:['Agent reader'],delegated:false,allowed:false}]}]}`);
 await evaluate(open);
 assert.match(await evaluate("document.querySelector('#admin-agent-access-title').textContent"),/Synthetic person.*synthetic_person/);
 assert.match(await evaluate("document.querySelector('#admin-agent-access').innerText"),/Market guide.*Blocked.*grant/i);
 await evaluate("document.querySelector('#admin-agent-access tbody tr').click()");
 assert.match(await evaluate("document.querySelector('#admin-agent-tools tbody').innerText"),/Read trades.*Blocked/);
 assert.match(await evaluate("document.querySelector('#admin-agent-permissions tbody').innerText"),/Read Trades.*Blocked.*Trader, Risk analyst.*Agent reader/);
 for(const skin of ['daybreak','energy','foundry'])for(const tone of ['light','dark']){
  const state=await evaluate(`(()=>{
   Object.assign(document.documentElement.dataset,{skin:'${skin}',tone:'${tone}'});
   const table=document.querySelector('#admin-agent-permissions'),style=getComputedStyle(table);
   return [document.activeElement.id,document.querySelector('#admin-name').value,table.offsetWidth,
    ...['--text','--surface'].map(token=>style.getPropertyValue(token).trim())];
  })()`);
  assert.deepEqual(state.slice(0,2),['admin-agent-detail-title','Unsaved']);
  assert.ok(state[2]>0&&contrast(state[3],state[4])>=4.5,skin+' '+tone);
 }
 await evaluate("window.savedReport=report;report=new Promise(resolve=>window.deliver=resolve);void 0");
 await evaluate(open.replace(';action',';view.reset();deliver(savedReport);action'));
 assert.equal(await evaluate("document.querySelector('#admin-agent-access-card').hidden"),true);
 assert.equal(await evaluate("document.querySelector('#admin-agent-permissions').textContent"),'');
 await evaluate("report=savedReport;view.load()");await evaluate(open);
 await evaluate("deniedPath='admin/agent-access?person=synthetic-member'");
 assert.equal(await evaluate(open+".then(()=>null,e=>e.code)"),'access_denied');
 await assertCleared(evaluate);
 assert.equal(await evaluate("document.querySelector('#admin-agent-access').textContent"),'');
 assert.equal(await evaluate('requests.some(r=>r.body)'),false);
}));

async function matrix(evaluate){
 return evaluate(`({headers:[...document.querySelectorAll('#admin-role-permissions thead tr:first-child th')].map(n=>n.textContent),
  rows:[...document.querySelectorAll('#admin-role-permissions tbody tr')].map(r=>[...r.cells].map(c=>c.textContent))})`);
}
async function assertCleared(evaluate){
 assert.deepEqual(await evaluate(`({formHidden:document.querySelector('#admin-form').hidden,newHidden:document.querySelector('#admin-new').hidden,
  details:['admin-members','admin-audit','admin-roles','admin-role-permissions','admin-grants','admin-grant-history'].map(id=>document.getElementById(id).textContent),
  grantsHidden:['admin-grants-card','admin-grant-history-card','admin-tokens-card'].map(id=>document.getElementById(id).hidden)})`),
 {formHidden:true,newHidden:true,details:['','','','','',''],grantsHidden:[true,true,true]});
}

test('Accounts renders native empty role permissions without inventing grants or changing account roles',options,()=>withBrowserPage(page,async evaluate=>{
 await setup(evaluate);
 assert.deepEqual(await matrix(evaluate),{headers:['Permission','Reader','Reserved access','Empty access'],rows:[['Read Market Data','Granted','','']]});
 assert.deepEqual(await evaluate("[...document.querySelectorAll('#admin-roles input')].map(n=>n.value)"),['reader','reserved_access','empty_access']);
 assert.match(await evaluate("document.querySelector('#admin-members tbody').textContent"),/Synthetic personPersonActiveReserved accessEdit/);
 assert.match(await evaluate("document.querySelector('#admin-audit tbody').textContent"),/Account created/);
 assert.equal(await evaluate("document.querySelector('#admin-grants-card').hidden"),false);
 assert.deepEqual(await evaluate('deliveredDirectory'),directory,'Rendering does not mutate the delivered native reply.');
 await evaluate("document.querySelector('#admin-members tbody button').click()");
 assert.deepEqual(await evaluate("[...document.querySelectorAll('#admin-roles input:checked')].map(n=>n.value)"),['reserved_access']);
 await evaluate("document.querySelector('#admin-name').value='Synthetic renamed person';document.querySelector('#admin-form').requestSubmit();action");
 const writes=(await evaluate('requests')).filter(r=>r.body);
 assert.equal(writes.length,1);
 const {operationId,...body}=writes[0].body;
 assert.match(operationId,/^[0-9a-f-]{36}$/);
 assert.equal(writes[0].path,'admin/update');
 assert.deepEqual(body,{id:member.id,expectedVersion:3,name:'Synthetic renamed person',enabled:true,roles:['reserved_access']});
}));

test('Accounts keeps empty assignable roles visible when no role grants a permission',options,()=>withBrowserPage(page,async evaluate=>{
 await setup(evaluate,{...directory,roles:directory.roles.filter(r=>r.code!=='reader')});
 assert.deepEqual(await matrix(evaluate),{headers:['Permission','Reserved access','Empty access'],rows:[]});
 assert.equal(await evaluate("document.querySelector('#admin-role-permissions .table-filter-empty').textContent"),'No details to show.');
 assert.equal(await evaluate("document.querySelector('#admin-form').hidden"),false);
 assert.deepEqual(await evaluate("[...document.querySelectorAll('#admin-roles input')].map(n=>n.value)"),['reserved_access','empty_access']);
}));

test('Accounts rejects missing or malformed permission lists and clears previously displayed access',options,()=>withBrowserPage(page,async evaluate=>{
 for(const [roleIndex,permissions] of [[0,undefined],[0,'ReadMarketData'],[0,{}],[0,[null]],[0,[42]],[3,{}]]){
  await setup(evaluate,{...directory,roles:directory.roles.map(r=>({...r,permissions:r.permissions===null?[]:r.permissions}))});
  await evaluate(permissions===undefined?`delete reply.roles[${roleIndex}].permissions`:`reply.roles[${roleIndex}].permissions=${JSON.stringify(permissions)}`);
  assert.equal(await evaluate("view.load().then(()=>null,error=>error.message)"),'The account directory is inconsistent. Refresh accounts.');
  await assertCleared(evaluate);
  await evaluate("document.querySelector('#admin-form').dispatchEvent(new Event('submit',{cancelable:true}));action.catch(()=>{})");
  assert.equal((await evaluate('requests')).filter(r=>r.body).length,0);
 }
}));

test('Accounts removes empty-role details when either directory, workspace-grant, review or token access is denied',options,()=>withBrowserPage(page,async evaluate=>{
 for(const path of ['admin','assistant/grants/workspace','admin/reviews','admin/tokens']){
  await setup(evaluate);
  await evaluate(`deniedPath=${JSON.stringify(path)}`);
  assert.equal(await evaluate("view.load().then(()=>null,error=>error.code)"),'access_denied');
  await assertCleared(evaluate);
  assert.equal((await evaluate('requests')).filter(r=>r.body).length,0);
 }
}));

test('An access review confirms exactly the accounts read, and shows what it confirmed',options,()=>withBrowserPage(page,async evaluate=>{
 await setup(evaluate);
 await evaluate("document.querySelector('#admin-review-note').value=' Quarterly review ';document.querySelector('#admin-review-form').requestSubmit();action");
 const writes=(await evaluate('requests')).filter(r=>r.body);
 assert.equal(writes.length,1);assert.equal(writes[0].path,'admin/reviews/record');
 const {operationId,...body}=writes[0].body;
 assert.match(operationId,/^[0-9a-f-]{36}$/);
 assert.deepEqual(body,{note:'Quarterly review',members:directory.members});
 assert.equal(await evaluate("document.querySelector('#admin-review-pending').hidden"),true);
 assert.match(await evaluate("document.querySelector('#admin-review-detail tbody').textContent"),/Synthetic personsynthetic_personPersonActiveReserved access/);
 assert.equal(await evaluate("document.querySelector('#admin-review-export').hidden"),false);
}));

// Two roles that conflict, and one account that already holds both without a reason.
const deskHolder={...member,roles:['desk','pricer']},conflict={code:'trade_price',description:'book trades and enter the prices that value them',permissions:['BookTrade','ImportObservations']};
const conflicted={...directory,members:[deskHolder],conflicts:[conflict],accountConflicts:[{id:member.id,conflict:'trade_price',reason:null,by:null,own:false,at:null}],
 roles:[{code:'desk',name:'Desk',permissions:['BookTrade','ReadMarketData'],assignable:true},{code:'pricer',name:'Pricer',permissions:['ImportObservations'],assignable:true},
  {code:'reader',name:'Reader',permissions:['ReadMarketData'],assignable:true}]};
const fields=evaluate=>evaluate(`({shown:!document.querySelector('#admin-conflict-fields').hidden,warning:document.querySelector('#admin-conflict-warning').textContent,
 help:document.querySelector('#admin-conflict-help').textContent,required:document.querySelector('#admin-conflict-reason').required,asked:document.querySelector('#admin-conflict-reason').getClientRects().length>0,value:document.querySelector('#admin-conflict-reason').value})`);
const choose=(evaluate,code)=>evaluate(`document.querySelector('#admin-roles input[value=${code}]').click()`);

test('Accounts lists every account with conflicting roles, and hides the list when there is none',options,()=>withBrowserPage(page,async evaluate=>{
 await setup(evaluate,conflicted);
 assert.equal(await evaluate("document.querySelector('#admin-conflicts-card').hidden"),false);
 const row=()=>evaluate("[...document.querySelectorAll('#admin-conflicts tbody tr')].map(r=>[...r.cells].map(c=>c.textContent))");
 assert.deepEqual(await row(),[['Synthetic person','Active','book trades and enter the prices that value them','No reason recorded','','']]);
 await setup(evaluate,{...conflicted,members:[{...deskHolder,enabled:false}],accountConflicts:[{...conflicted.accountConflicts[0],reason:'Two-person desk.',by:'Synthetic administrator',own:false,at:'2026-01-02T12:00:00Z'}],
  audit:[{...directory.audit[0],conflictReason:'Two-person desk.'}]});
 const [[,access,,reason,by,at]]=await row();
 assert.deepEqual([access,reason,by],['Suspended','Two-person desk.','Synthetic administrator']);assert.match(at,/2026/);
 assert.match(await evaluate("document.querySelector('#admin-audit tbody').textContent"),/Account created · Reason for conflicting roles: Two-person desk\./);
 await setup(evaluate);
 assert.equal(await evaluate("document.querySelector('#admin-conflicts-card').hidden"),true);
}));

test('Choosing conflicting roles says what one person could do and asks for a reason, which is sent once',options,()=>withBrowserPage('<link rel="stylesheet" href="/app.css">'+page,async evaluate=>{
 await setup(evaluate,conflicted);
 assert.deepEqual(await fields(evaluate),{shown:false,warning:'',help:await evaluate("document.querySelector('#admin-conflict-help').textContent"),required:false,asked:false,value:''});
 await choose(evaluate,'desk');await choose(evaluate,'reader');
 assert.equal((await fields(evaluate)).shown,false);
 await choose(evaluate,'pricer');
 const asked=await fields(evaluate);
 assert.equal(asked.shown,true);assert.equal(asked.required,true);assert.equal(asked.asked,true);
 assert.equal(asked.warning,'With these roles one person could book trades and enter the prices that value them.');
 for(const skin of ['daybreak','energy','foundry'])for(const tone of ['light','dark']){
  const [color,surface,width]=await evaluate(`(()=>{Object.assign(document.documentElement.dataset,{skin:'${skin}',tone:'${tone}'});const n=document.querySelector('#admin-conflict-warning'),style=getComputedStyle(n);
   return [style.getPropertyValue('--warn').trim(),style.getPropertyValue('--warn-soft').trim(),n.offsetWidth];})()`);
  assert.ok(width>0&&contrast(color,surface)>=4.5,skin+' '+tone);
 }
 await evaluate("document.querySelector('#admin-name').value='Synthetic desk';document.querySelector('#admin-login').value='synthetic_desk';document.querySelector('#admin-kind').value='human';document.querySelector('#admin-form').requestSubmit();action");
 assert.equal((await evaluate('requests')).filter(r=>r.body).length,0,'The form is not sent without the reason.');
 await evaluate("(n=>{n.value='   ';n.dispatchEvent(new Event('input',{bubbles:true}));})(document.querySelector('#admin-conflict-reason'));document.querySelector('#admin-form').requestSubmit();action");
 assert.equal((await evaluate('requests')).filter(r=>r.body).length,0,'Spaces are not a reason.');
 await choose(evaluate,'pricer');
 assert.equal((await fields(evaluate)).shown,false,'Giving up the role withdraws the question.');
 await choose(evaluate,'pricer');
 await evaluate("reply.members[0]={...reply.members[0]};(n=>{n.value='  Two-person desk.  ';n.dispatchEvent(new Event('input',{bubbles:true}));})(document.querySelector('#admin-conflict-reason'));document.querySelector('#admin-form').requestSubmit();action.catch(()=>{})");
 const writes=(await evaluate('requests')).filter(r=>r.body);
 assert.equal(writes.length,1);assert.equal(writes[0].path,'admin/create');
 assert.equal(writes[0].body.conflictReason,'Two-person desk.');assert.deepEqual(writes[0].body.roles,['desk','pricer','reader']);
}));

test('An administrator is not asked for the reason for their own account while another administrator can record it',options,()=>withBrowserPage(page,async evaluate=>{
 await setup(evaluate,{...conflicted,reasonNeedsAnother:member.id});
 await evaluate("document.querySelector('#admin-members tbody button').click()");
 const own=await fields(evaluate);
 assert.deepEqual([own.shown,own.asked,own.required],[true,false,false]);
 assert.equal(own.warning,'With these roles one person could book trades and enter the prices that value them.');
 assert.equal(own.help,'Another administrator has to record the reason for your own account.');
 // The server's answer is shown, and no reason is sent.
 await evaluate("document.querySelector('#admin-form').requestSubmit();action.catch(()=>{})");
 const [write]=(await evaluate('requests')).filter(r=>r.body);
 assert.equal(write.path,'admin/update');assert.equal('conflictReason' in write.body,false);
 const recorded={...conflicted.accountConflicts[0],reason:'Two-person desk.',by:'Synthetic administrator',own:false,at:'2026-01-02T12:00:00Z'};
 await setup(evaluate,{...conflicted,reasonNeedsAnother:member.id,accountConflicts:[recorded]});
 await evaluate("document.querySelector('#admin-members tbody button').click()");
 assert.equal((await fields(evaluate)).help,'Recorded: Two-person desk. Another administrator can replace it.');
 // Any other account is asked as before.
 await setup(evaluate,{...conflicted,reasonNeedsAnother:'00000000-0000-0000-0000-0000000000ff'});
 await evaluate("document.querySelector('#admin-members tbody button').click()");
 assert.deepEqual([(await fields(evaluate)).asked,(await fields(evaluate)).required],[true,true]);
}));

test('A refusal corrects who has to record the reason for the reader’s own account, and only for that account',options,()=>withBrowserPage(page,async evaluate=>{
 const other={...deskHolder,id:'synthetic-other',name:'Synthetic other'},members=[deskHolder,other];
 const open=row=>evaluate(`document.querySelectorAll('#admin-members tbody button.secondary:not([data-agent-access])')[${row}].click()`);
 const refused=async(known,refusal)=>{
  await setup(evaluate,{...conflicted,members,reasonNeedsAnother:known});
  const own=members.findIndex(m=>m.name==='Synthetic person');
  await open(own);
  await evaluate(`window.refusal='${refusal}';(r=>{if(r.required)r.value='One-person desk.';})(document.querySelector('#admin-conflict-reason'));document.querySelector('#admin-form').requestSubmit();action.catch(()=>{})`);
  const {asked,required}=await fields(evaluate);assert.equal(asked,required);
  await open(1-own);
  return [asked,(await fields(evaluate)).asked];
 };
 assert.deepEqual(await refused(deskHolder.id,'conflicting_roles'),[true,true],'No other administrator is left, so the reader records it.');
 assert.deepEqual(await refused(null,'own_conflict_reason'),[false,true],'Another administrator has arrived.');
 assert.deepEqual(await refused(other.id,'conflicting_roles'),[true,false],'A refusal for another account says nothing about the reader’s own.');
}));

test('Accounts says when the account’s holder recorded the reason',options,()=>withBrowserPage(page,async evaluate=>{
 const recorded={...conflicted.accountConflicts[0],reason:'One-person desk.',by:'Synthetic person',own:true,at:'2026-01-02T12:00:00Z'};
 await setup(evaluate,{...conflicted,accountConflicts:[recorded]});
 const by=()=>evaluate("document.querySelector('#admin-conflicts tbody tr').cells[4].textContent");
 assert.equal(await by(),'Synthetic person, for their own account');
 await setup(evaluate,{...conflicted,accountConflicts:[{...recorded,own:false}]});
 assert.equal(await by(),'Synthetic person');
}));

test('An account that holds conflicting roles needs a reason to stay active, keeps a recorded one, and is suspended without one',options,()=>withBrowserPage(page,async evaluate=>{
 await setup(evaluate,conflicted);
 await evaluate("document.querySelector('#admin-members tbody button').click()");
 assert.equal((await fields(evaluate)).required,true);
 await evaluate("document.querySelector('#admin-enabled').click()");
 const suspended=await fields(evaluate);
 assert.deepEqual([suspended.shown,suspended.required],[true,false]);
 await evaluate("document.querySelector('#admin-form').requestSubmit();action");
 const [write]=(await evaluate('requests')).filter(r=>r.body);
 assert.equal(write.path,'admin/update');assert.equal(write.body.enabled,false);assert.equal('conflictReason' in write.body,false);
 await setup(evaluate,{...conflicted,accountConflicts:[{...conflicted.accountConflicts[0],reason:'Two-person desk.',by:'Synthetic administrator',own:false,at:'2026-01-02T12:00:00Z'}]});
 await evaluate("document.querySelector('#admin-members tbody button').click()");
 const recorded=await fields(evaluate);
 assert.deepEqual([recorded.shown,recorded.required],[true,false]);assert.match(recorded.help,/^Recorded: Two-person desk\. Leave this empty/);
 // Another conflict needs its own reason, and the form says that it replaces the one recorded.
 await setup(evaluate,{...conflicted,conflicts:[conflict,{code:'trade_access',description:'book trades and change who has access',permissions:['BookTrade','ManageAccess']}],
  roles:[...conflicted.roles,{code:'keeper',name:'Keeper',permissions:['ManageAccess'],assignable:true}],
  accountConflicts:[{...conflicted.accountConflicts[0],reason:'Two-person desk.',by:'Synthetic administrator',own:false,at:'2026-01-02T12:00:00Z'}]});
 await evaluate("document.querySelector('#admin-members tbody button').click()");await choose(evaluate,'keeper');
 const wider=await fields(evaluate);
 assert.deepEqual([wider.shown,wider.required],[true,true]);assert.match(wider.help,/^Recorded: Two-person desk\. .*replaces the one recorded\.$/);
 // A reason typed for one account is not carried to another.
 await evaluate("document.querySelector('#admin-conflict-reason').value='Typed for this account.';document.querySelector('#admin-new').click()");
 assert.deepEqual([(await fields(evaluate)).shown,(await fields(evaluate)).value],[false,'']);
}));
