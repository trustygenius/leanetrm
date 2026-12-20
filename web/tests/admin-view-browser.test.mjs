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
],audit:[{operationId:'synthetic-operation',at:'2026-01-02T12:00:00Z',actor:'Synthetic administrator',action:'create',before:null,after:member}],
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
   if(path==='admin/update')return reply.members[0];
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
