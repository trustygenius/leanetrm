import test from 'node:test';
import assert from 'node:assert/strict';
import {readFile} from 'node:fs/promises';
import {browserAvailable,browserTestTimeout,withBrowserPage} from './browser-page.mjs';

// Users & access and the agent editor point at each other: a permission a tool needs opens the roles that grant it, and
// an agent's account opens that agent where it is edited.
const html=await readFile(new URL('../src/index.html',import.meta.url),'utf8');
const accounts=html.match(/<section id="admin-page" hidden>[\s\S]*?<\/section>/)?.[0].replace(' hidden','');
assert.ok(accounts,'The browser check uses the application’s Accounts markup.');
const whole=html.replace('<script type="module" src="/app.js"></script>','');
const options={skip:!browserAvailable,timeout:browserTestTimeout};

const person={id:'synthetic-member',login:'synthetic_person',name:'Synthetic person',kind:'human',enabled:true,version:3,roles:['reader']};
// Agent administration signs an agent's account in under its own id. An agent account made in Users & access before agents had
// their own administration is no agent there.
const agentAccount={id:'72000000-0000-4000-8000-0000000000aa',login:'agent_720000000000400080000000000000aa',name:'Portfolio guide',kind:'agent',enabled:true,version:1,roles:['agent_only']};
const earlierAccount={id:'72000000-0000-4000-8000-0000000000ab',login:'earlier_agent',name:'Earlier agent',kind:'agent',enabled:true,version:1,roles:[]};
// Retiring an agent suspends its account for good.
const retiredAccount={id:'72000000-0000-4000-8000-0000000000ac',login:'agent_720000000000400080000000000000ac',name:'Retired guide',kind:'agent',enabled:false,version:2,roles:['agent_only']};
const accountDirectory={members:[person,agentAccount,earlierAccount,retiredAccount],roles:[
 {code:'reader',name:'Reader',permissions:['ReadMarketData'],assignable:true},
 {code:'trader',name:'Trader',permissions:['ReadMarketData','ReadTrades'],assignable:true},
 {code:'agent_only',name:'Agent only',permissions:['UseAssistantWorkspace'],assignable:false},
],conflicts:[],accountConflicts:[],reasonNeedsAnother:null,audit:[],kinds:[{code:'human',name:'Person',creatable:true},{code:'agent',name:'Agent',creatable:false}],canCreate:true};

// `editor` is the seventh argument as written in the page: how this administrator reaches the agent editor, or nothing.
async function openAccounts(evaluate,editor){
 await evaluate(`(async()=>{
  const {setupAdministration}=await import('/admin-view.js');
  window.opened=[];window.action=Promise.resolve();
  window.view=setupAdministration(work=>window.action=work(),async path=>{
   if(path==='admin')return ${JSON.stringify(accountDirectory)};
   if(path==='assistant/grants/workspace')return {current:[],history:[],vendors:[]};
   if(path==='admin/reviews')return {reviews:[]};
   if(path==='admin/tokens')return {allowedScopes:[],maxLifetimeDays:366,tokens:[],audit:[]};
   throw Error('Unexpected synthetic API request.');
  },()=>false,()=>'UTC',()=>'synthetic-administrator',async()=>{}${editor?','+editor:''});
  await view.load();
 })()`);
}
const lastCells="[...document.querySelectorAll('#admin-members tbody tr')].map(r=>[r.cells[0].textContent,r.cells[4].textContent,!!r.cells[4].querySelector('button')])";
const matrix="[...document.querySelectorAll('#admin-role-permissions tbody tr')].filter(r=>!r.hidden).map(r=>[...r.cells].map(c=>c.textContent))";

test('an agent’s account offers Edit, which opens that agent where agents are edited',options,()=>withBrowserPage(accounts,async evaluate=>{
 await openAccounts(evaluate,'{available:()=>true,open:name=>opened.push(name)}');
 assert.deepEqual(await evaluate(lastCells),[['Synthetic person','Edit',true],['Portfolio guide','Edit',true],['Earlier agent','Managed as an agent',false],['Retired guide','Open',true]]);
 const action=name=>`[...document.querySelectorAll('#admin-members tbody tr')].find(r=>r.cells[0].textContent===${JSON.stringify(name)}).cells[4].querySelector('button')`;
 assert.deepEqual(await evaluate(`[${action('Portfolio guide')}.title,${action('Retired guide')}.title]`),['Edit this agent in AI settings','Open this retired agent in AI settings'],
  'A retired agent is shown where agents are edited, and is no longer edited.');
 await evaluate(`${action('Portfolio guide')}.click()`);await evaluate(`${action('Retired guide')}.click()`);
 assert.deepEqual(await evaluate('opened'),['Portfolio guide','Retired guide']);
 assert.equal(await evaluate("document.querySelector('#admin-form-title').textContent"),'Create account','An agent’s account is not edited in the Accounts form.');
}));

test('an agent’s account is only named as managed for an administrator who does not edit agents',options,()=>withBrowserPage(accounts,async evaluate=>{
 await openAccounts(evaluate,'{available:()=>false,open:name=>opened.push(name)}');
 assert.deepEqual(await evaluate(lastCells),[['Synthetic person','Edit',true],['Portfolio guide','Managed as an agent',false],['Earlier agent','Managed as an agent',false],['Retired guide','Managed as an agent',false]]);
 await openAccounts(evaluate);
 assert.deepEqual(await evaluate(lastCells),[['Synthetic person','Edit',true],['Portfolio guide','Managed as an agent',false],['Earlier agent','Managed as an agent',false],['Retired guide','Managed as an agent',false]]);
}));

test('opening a permission shows the roles that grant it, and says so when no assignable role does',options,()=>withBrowserPage(accounts,async evaluate=>{
 await openAccounts(evaluate);
 assert.equal((await evaluate(matrix)).length,2);
 await evaluate("view.showPermission('ReadTrades')");
 assert.deepEqual(await evaluate(matrix),[['Read Trades','','Granted']]);
 assert.equal(await evaluate("document.querySelector('#admin-role-permissions-note').hidden"),true);
 assert.equal(await evaluate("document.querySelector('#admin-role-permissions [aria-label=\"Filter Permission\"]').selectedOptions[0].textContent"),'Read Trades',
  'The filter is the table’s own, so it is shown and cleared there.');
 await evaluate("document.querySelector('#admin-role-permissions .table-filter-clear').click()");
 assert.equal((await evaluate(matrix)).length,2);
 await evaluate("view.showPermission('UseAssistantWorkspace')");
 assert.equal((await evaluate(matrix)).length,2,'A permission with no row filters nothing.');
 assert.deepEqual(await evaluate("(n=>[n.hidden,n.textContent])(document.querySelector('#admin-role-permissions-note'))"),
  [false,'No assignable role grants Use Assistant Workspace.']);
 await evaluate("view.showPermission('ReadMarketData')");
 assert.deepEqual(await evaluate(matrix),[['Read Market Data','Granted','Granted']]);
 assert.equal(await evaluate("document.querySelector('#admin-role-permissions-note').hidden"),true);
}));

const agents=[
 {id:'72000000-0000-4000-8000-000000000010',name:'Portfolio guide',version:1,state:'active',publishedVersion:null,newest:null,published:null},
 {id:'72000000-0000-4000-8000-000000000011',name:'Blank agent',version:1,state:'active',publishedVersion:null,newest:null,published:null}];
const agentDirectory={vendors:[{code:'anthropic',name:'Anthropic'}],roles:[{code:'trader',name:'Trader',permissions:['ReadMarketData','ReadTrades','UseAgents']}],
 operatingRoles:[{code:'none',name:'No additional operating role',permissions:[]}],
 tools:[{code:'read_current_page',permissions:[]},{code:'read_trades',permissions:['ReadMarketData','ReadTrades']}],
 models:[{id:'72000000-0000-4000-8000-000000000001',version:1,vendor:'anthropic',identifier:'synthetic-model',displayName:'Synthetic model',outputLimit:8192,reasoningEfforts:['low']}],
 bounds:{instructions:6000,grantDays:90},agents,audit:[]};

// `roles` is the option as written in the page: how this administrator reaches the roles that grant a permission, or nothing.
async function openAgents(evaluate,roles){
 await evaluate(`(async()=>{
  const {setupAgentSettings}=await import('/agent-settings.js');
  document.querySelector('#ai-page').hidden=false;document.querySelector('#ai-agents').hidden=false;window.opened=[];
  window.agentSettings=setupAgentSettings({api:async path=>{
    if(path==='settings/ai/agents')return ${JSON.stringify(agentDirectory)};
    throw Error('Unexpected synthetic API request.');
   },act:async work=>{await work();},busy:()=>false,zone:()=>'UTC',identity:()=>'synthetic-agent-admin'${roles?',permissionRoles:'+roles:''}});
  await agentSettings.load();
 })()`);
}
const tool="[...document.querySelectorAll('#ai-agent-tools label')].find(l=>l.querySelector('input').value==='read_trades')";
const toolText=`${tool}.textContent.replace(/\\s+/g,' ').trim()`;

test('each permission a tool needs opens the roles that grant it',options,()=>withBrowserPage(whole,async evaluate=>{
 await openAgents(evaluate,'{available:()=>true,open:permission=>opened.push(permission)}');
 await evaluate("agentSettings.open('Portfolio guide')");
 assert.equal(await evaluate("document.querySelector('#ai-agent-title').textContent"),'Portfolio guide');
 assert.match(await evaluate(toolText),/Needs Read Market Data, Read Trades$/);
 assert.deepEqual(await evaluate(`[...${tool}.querySelectorAll('button')].map(b=>[b.textContent,b.title])`),
  [['Read Market Data','Show the roles that grant Read Market Data'],['Read Trades','Show the roles that grant Read Trades']]);
 const before=await evaluate(`${tool}.querySelector('input').checked`);
 await evaluate(`${tool}.querySelectorAll('button')[1].click()`);
 assert.deepEqual(await evaluate('opened'),['ReadTrades']);
 assert.equal(await evaluate(`${tool}.querySelector('input').checked`),before,'Opening a permission does not switch its tool on or off.');
 assert.equal(await evaluate("[...document.querySelectorAll('#ai-agent-tools label')].find(l=>l.querySelector('input').value==='read_current_page').querySelectorAll('button').length"),0);
}));

test('a tool’s permissions are text for an administrator who cannot open Users & access',options,()=>withBrowserPage(whole,async evaluate=>{
 await openAgents(evaluate,'{available:()=>false,open:permission=>opened.push(permission)}');
 await evaluate("agentSettings.open('Portfolio guide')");
 assert.match(await evaluate(toolText),/Needs Read Market Data, Read Trades$/);
 assert.equal(await evaluate(`${tool}.querySelectorAll('button').length`),0);
 await openAgents(evaluate);
 await evaluate("agentSettings.open('Blank agent')");
 assert.equal(await evaluate("document.querySelector('#ai-agent-title').textContent"),'Blank agent');
 assert.equal(await evaluate(`${tool}.querySelectorAll('button').length`),0);
}));

test('opening the agent that is already open keeps what is being entered in its card',options,()=>withBrowserPage(whole,async evaluate=>{
 await openAgents(evaluate);
 await evaluate("agentSettings.open('Portfolio guide')");
 await evaluate("document.querySelector('#ai-agent-instructions').value='Synthetic unsaved instructions.'");
 await evaluate("agentSettings.open('Portfolio guide')");
 assert.equal(await evaluate("document.querySelector('#ai-agent-instructions').value"),'Synthetic unsaved instructions.',
  'Following an account’s Edit back to the agent being edited does not start its form afresh.');
 await evaluate("agentSettings.open('Blank agent')");
 assert.deepEqual(await evaluate("[document.querySelector('#ai-agent-title').textContent,document.querySelector('#ai-agent-instructions').value]"),['Blank agent',''],
  'Another agent starts its own form, as choosing it in the table does.');
}));

test('opening an agent that is not listed is refused instead of opening another',options,()=>withBrowserPage(whole,async evaluate=>{
 await openAgents(evaluate);
 await evaluate("agentSettings.open('Portfolio guide')");
 assert.equal(await evaluate("(()=>{try{agentSettings.open('portfolio guide');return 'opened';}catch(error){return error.message;}})()"),
  'The agent “portfolio guide” is not listed. Refresh agents.');
 assert.equal(await evaluate("document.querySelector('#ai-agent-title').textContent"),'Portfolio guide');
}));
