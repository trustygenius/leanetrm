import {displayName,friendly} from './market-view.js';
import {PendingCommand} from './pending-command.js';
type Api=<T>(path:string,body?:unknown)=>Promise<T>;
type Choice='allow'|'deny';
export type Settings={page?:Choice;reads?:Choice;proposals?:Choice;tools?:Record<string,Choice>;operations?:Record<string,Choice>};
type Version={scope:string;version:number;settings:Settings;recorded_at:string};
type Operation={id:string;page:string;effect:'read'|'proposal'};
type Directory={tools:string[];scopes:{id:string;name:string;operations:Operation[]}[];configuration:{settings:Version[]}};
const choices:[string,string][]=[['','Inherit'],['allow','Allow'],['deny','Deny']];
// A readable name for an operation, from its identity: the words of its path, without its version. The identity stays the value saved.
export function operationLabel(id:string){
  const words=id.replace(/(_command)?_v\d+$/,'').split(/[.\-_]+/).filter(Boolean).map(w=>w==='id'?'by id':w).join(' ');
  return words.charAt(0).toUpperCase()+words.slice(1);
}
const scopeChoices:[keyof Settings,string][]=[['page','Open this page'],['reads','Reads and previews'],['proposals','Proposals for approval']];

// A scope's settings as saved: only the choices made, an inherited one left out.
export function settingsRequest(scope:string,expectedVersion:number,settings:Settings){
  if(!scope||!Number.isSafeInteger(expectedVersion)||expectedVersion<0)throw Error('Choose the application or a page and reload its current settings version.');
  const kept:Settings={};
  for(const [key] of scopeChoices){const value=settings[key];if(value==='allow'||value==='deny')(kept as Record<string,unknown>)[key]=value;}
  for(const group of ['tools','operations'] as const){
    const entries=Object.entries(settings[group]??{}).filter(([,value])=>value==='allow'||value==='deny');
    if(entries.length)kept[group]=Object.fromEntries(entries) as Record<string,Choice>;
  }
  return {scope,expectedVersion,settings:kept};
}

export function setupPageSettings(options:{api:Api;act:(work:()=>Promise<void>)=>Promise<void>;busy:()=>boolean;identity:()=>string}){
  const get=<T extends HTMLElement=HTMLElement>(id:string)=>document.getElementById(id) as T;
  const scope=get<HTMLSelectElement>('ai-setting-scope'),table=get('ai-setting-table');
  const pending=new PendingCommand(code=>!!code&&['access_denied','request_format','page_setting_input','page_setting_conflict','page_setting_version_conflict'].includes(code));
  let directory:Directory|undefined,version=0,generation=0,dirty=false,current:Settings={};
  const storage=()=>`openetrm.assistant.page-setting.${options.identity()}`;
  function store(){try{if(pending.command)sessionStorage.setItem(storage(),JSON.stringify(pending.command));else sessionStorage.removeItem(storage());}catch{/* This visit retains its request in memory. */}}
  function restore(){
    try{
      const saved=JSON.parse(sessionStorage.getItem(storage())??'null');
      if(saved?.path!=='settings/ai/page-settings/save'||typeof saved.operationId!=='string'||!saved.body||
        typeof saved.body.scope!=='string'||!Number.isSafeInteger(saved.body.expectedVersion)||typeof saved.body.settings!=='object')return;
      pending.command={operationId:saved.operationId,path:saved.path,body:settingsRequest(saved.body.scope,saved.body.expectedVersion,saved.body.settings),uncertain:true};
    }catch{/* An unreadable local receipt grants no authority. */}
  }
  function picker(value:string|undefined,change:(value:string)=>void,label:string){
    const select=document.createElement('select');select.setAttribute('aria-label',label);
    select.append(...choices.map(([v,text])=>new Option(text,v)));select.value=value??'';
    select.onchange=()=>{change(select.value);dirty=true;sync();};return select;
  }
  function set(group:'tools'|'operations',id:string,value:string){
    const entries={...(current[group]??{})};
    if(value==='allow'||value==='deny')entries[id]=value;else delete entries[id];
    current={...current,[group]:entries};
  }
  function render(){
    const chosen=directory?.scopes.find(s=>s.id===scope.value);
    if(!directory||!chosen){table.replaceChildren();return;}
    const rows:HTMLElement[]=[];
    const row=(kind:string,name:string,control:HTMLElement)=>{
      const tr=document.createElement('tr');const a=document.createElement('td'),b=document.createElement('td'),c=document.createElement('td');
      a.textContent=kind;b.textContent=name;c.append(control);tr.append(a,b,c);rows.push(tr);
    };
    for(const [key,label] of scopeChoices)row('Setting',label,picker(current[key] as string|undefined,value=>{
      const next={...current} as Record<string,unknown>;if(value)next[key]=value;else delete next[key];current=next as Settings;},label));
    for(const tool of directory.tools)row('Tool',friendly(tool),picker(current.tools?.[tool],value=>set('tools',tool,value),friendly(tool)));
    for(const operation of chosen.operations)row(operation.effect==='proposal'?'Proposal':'Read',operationLabel(operation.id),
      picker(current.operations?.[operation.id],value=>set('operations',operation.id,value),operationLabel(operation.id)));
    const head=document.createElement('thead');head.innerHTML='<tr><th>Kind</th><th>Name</th><th>Choice</th></tr>';
    const body=document.createElement('tbody');body.append(...rows);
    const element=document.createElement('table');element.append(head,body);table.replaceChildren(element);
  }
  function select(){
    const latest=directory?.configuration.settings.filter(v=>v.scope===scope.value).sort((a,b)=>b.version-a.version)[0];
    version=latest?.version??0;current=structuredClone(latest?.settings??{});dirty=false;
    get('ai-setting-version').textContent=latest?`Version ${version}. New questions use this version; earlier questions keep the settings they were asked under.`
      :'No settings for this scope. Everything inherits: a page from All pages, and All pages allows what permissions and the agent allow.';
    render();sync();
  }
  function sync(){
    const busy=options.busy()||!!pending.command;
    scope.disabled=busy;for(const control of table.querySelectorAll('select'))(control as HTMLSelectElement).disabled=busy||!directory;
    get<HTMLButtonElement>('ai-setting-save').disabled=busy||!directory||!dirty;
    get('ai-setting-retry').hidden=!pending.command;
    get('ai-setting-discard').hidden=!pending.command;
  }
  async function load(){
    if(!pending.command)restore();
    const started=++generation,identity=options.identity(),chosen=scope.value;
    const next=await options.api<Directory>('settings/ai/page-settings');
    if(started!==generation||identity!==options.identity())return;
    directory=next;
    scope.replaceChildren(...next.scopes.map(s=>new Option(s.id==='application'?s.name:displayName(s.name),s.id)));
    if(next.scopes.some(s=>s.id===chosen))scope.value=chosen;
    select();
    if(pending.command){
      const saved=pending.command.body;
      scope.value=String(saved.scope);current=structuredClone(saved.settings as Settings);version=Number(saved.expectedVersion);render();
      get('ai-setting-version').textContent=`Unconfirmed save based on version ${version}. Retry sends these exact settings with the original request identity.`;
      sync();
    }
  }
  async function send(){
    const command=pending.command,identity=options.identity();if(!command)return;
    const uncertain=pending.sending();store();
    try{await options.api(command.path,{...command.body,operationId:command.operationId});}
    catch(error){if(identity===options.identity()){pending.failed((error as {code?:string}).code,uncertain);store();}sync();throw error;}
    if(identity!==options.identity())return;
    pending.clear();store();dirty=false;get('ai-setting-status').textContent='Settings saved.';sync();await load();
  }
  scope.onchange=select;
  get<HTMLFormElement>('ai-setting-form').onsubmit=event=>{event.preventDefault();void options.act(async()=>{
    if(pending.command)return;
    pending.begin('settings/ai/page-settings/save',settingsRequest(scope.value,version,current));store();await send();
  });};
  get('ai-setting-retry').onclick=()=>void options.act(send);
  get('ai-setting-discard').onclick=()=>{if(options.busy())return;pending.clear();store();select();};
  return {load,sync,unconfirmed:()=>dirty||!!pending.command,reset(){generation++;directory=undefined;pending.clear();scope.replaceChildren();table.replaceChildren();current={};dirty=false;sync();}};
}
