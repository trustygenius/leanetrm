import {renderRegularTable,filterTableColumn} from './regular-table.js';
import {displayInstant,publicText,friendly,displayName} from './market-view.js';
import {PendingCommand as PendingAdministration} from './pending-command.js';
import {inForceRow,historyRow,type WorkspaceGrants} from './agent-grants.js';
import type {RequestCommand as AdministrativeCommand} from './pending-command.js';
import {accessChange,setupAccessLog,type Member} from './access-log.js';
import {setupAgentAccess} from './agent-access.js';
import {setupAccessReview} from './access-review.js';
import {setupApiTokens} from './api-tokens-view.js';
export {accessChange} from './access-log.js';
export {PendingCommand as PendingAdministration} from './pending-command.js';
export type {RequestCommand as AdministrativeCommand} from './pending-command.js';

type Api=<T>(path:string,body?:unknown)=>Promise<T>;
type Audit={operationId:string;at:string;actor:string;action:string;conflictReason:string|null;before:Member|null;after:Member};
// Two permissions one person should not hold together, and what holding both allows; the description completes "One person could".
type Conflict={code:string;description:string;permissions:string[]};
// own marks a reason the account's holder recorded.
type AccountConflict={id:string;conflict:string;reason:string|null;by:string|null;own:boolean;at:string|null};
// reasonNeedsAnother is the reader's own account while another administrator can record its reason.
// Every role and kind is listed so each account can be named; only assignable roles and creatable kinds are offered.
type Directory={members:Member[];roles:{code:string;name:string;permissions:string[]|null;assignable:boolean}[];conflicts:Conflict[];accountConflicts:AccountConflict[];reasonNeedsAnother:string|null;audit:Audit[];kinds:{code:string;name:string;creatable:boolean}[];canCreate?:boolean};

export function knownAdministrationRejection(code:string|undefined):boolean{
  return !!code&&['admin_conflict','admin_input','last_administrator','self_access_change','admin_limit','agent_managed','conflicting_roles','own_conflict_reason','conflict_reason_input','conflict_reason_unused',
    'access_denied','request_format','request_too_large','request_token','definition_rejected'].includes(code);
}
// The workspace's agent grants follow its members (docs/ai-assistant.md §7.1).
/** How an administrator who also edits agents reaches the agent editor from an agent's account. */
export type AgentEditor={available:()=>boolean;open:(name:string)=>void};
export function setupAdministration(run:(work:()=>Promise<void>)=>Promise<void>,api:Api,busy:()=>boolean,zone:()=>string,profile:()=>string,updated:()=>Promise<void>,agentEditor?:AgentEditor){
  const get=<T extends HTMLElement=HTMLElement>(id:string)=>document.getElementById(id) as T;
  const field=(id:string)=>get<HTMLInputElement|HTMLSelectElement>(id);
  const el=<K extends keyof HTMLElementTagNameMap>(tag:K,text?:string)=>{const node=document.createElement(tag);if(text!==undefined)node.textContent=publicText(text);return node;};
  let directory:Directory|undefined,selected:Member|undefined,grants:WorkspaceGrants|undefined;
  const pending=new PendingAdministration(knownAdministrationRejection);
  const storageKey=()=>`openetrm.admin.request.${profile()}`;
  const agentAccess=setupAgentAccess(api,busy,zone,profile,()=>clearDirectory());
  const accessLog=setupAccessLog(run,api,busy,zone,profile);
  const accessReview=setupAccessReview(run,api,busy,zone,profile,()=>directory?.members,{role:code=>roleName(code),kind:code=>kindName(code)},()=>clearDirectory());
  const tokensHost=document.getElementById('admin-tokens-card');
  const apiTokens=tokensHost?setupApiTokens(tokensHost,{run,api,busy,zone,profile,members:()=>directory?.members,onDenied:()=>clearDirectory()}):undefined;
  function store(){try{if(pending.command)sessionStorage.setItem(storageKey(),JSON.stringify(pending.command));else sessionStorage.removeItem(storageKey());}catch{/* In-memory retry identity is still retained for this visit. */}}
  function pendingNote(){get('admin-pending').hidden=!pending.command;}
  function clearDirectory(){
    directory=undefined;selected=undefined;grants=undefined;get<HTMLFormElement>('admin-form').reset();get('admin-form').hidden=true;
    get('admin-role-permissions-note').hidden=true;
    get('admin-new').hidden=true;
    get('admin-conflicts-card').hidden=true;get('admin-conflict-fields').hidden=true;
    for(const id of ['admin-members','admin-conflicts','admin-audit','admin-roles','admin-role-permissions','admin-grants','admin-grant-history'])get(id).replaceChildren();
    for(const id of ['admin-grants-card','admin-grant-history-card'])get(id).hidden=true;
    agentAccess.clear();accessLog.clear();accessReview.clear();apiTokens?.clear();
  }
  function fill(member?:Member){
    selected=member;get<HTMLFormElement>('admin-form').reset();
    get('admin-form').hidden=directory?.canCreate===false&&!member;
    field('admin-name').value=member?.name??'';field('admin-login').value=member?.login??'';field('admin-kind').value=member?.kind??'';
    get('admin-new-fields').hidden=!!member;get('admin-enabled-field').hidden=!member;
    get<HTMLInputElement>('admin-enabled').checked=member?.enabled??true;
    get('admin-form-title').textContent=member?'Edit account':'Create account';
    field('admin-login').required=!member;field('admin-kind').required=!member;
    for(const box of get('admin-roles').querySelectorAll<HTMLInputElement>('input'))box.checked=member?.roles.includes(box.value)??false;
    renderConflictFields();
  }
  const chosenRoles=()=>[...get('admin-roles').querySelectorAll<HTMLInputElement>('input:checked')].map(box=>box.value);
  // What the chosen roles would let one person do, from the served conflicts. The server decides; this asks for the reason
  // before it refuses. A suspended account is saved without one, and another administrator records it for the reader's own.
  function renderConflictFields(){
    const held=new Set(directory?.roles.filter(role=>chosenRoles().includes(role.code)).flatMap(role=>role.permissions??[])??[]);
    const conflicts=directory?.conflicts.filter(conflict=>conflict.permissions.every(permission=>held.has(permission)))??[];
    get('admin-conflict-fields').hidden=!conflicts.length;
    const reason=get<HTMLInputElement>('admin-conflict-reason');
    const byAnother=!!selected&&selected.id===directory?.reasonNeedsAnother;
    get('admin-conflict-entry').hidden=byAnother;
    if(!conflicts.length||byAnother)reason.value='';
    const recorded=new Map(directory?.accountConflicts.filter(c=>c.id===selected?.id&&c.reason!==null).map(c=>[c.conflict,c.reason!]));
    const unexplained=conflicts.some(conflict=>!recorded.has(conflict.code)),active=!selected||get<HTMLInputElement>('admin-enabled').checked;
    reason.required=unexplained&&active&&!byAnother;
    get('admin-conflict-warning').textContent=conflicts.length?publicText(`With these roles one person could ${conflicts.map(c=>c.description).join('; ')}.`):'';
    const inForce=[...new Set(conflicts.flatMap(c=>recorded.get(c.code)??[]))].join(' · ');
    get('admin-conflict-help').textContent=publicText((inForce?`Recorded: ${inForce} `:'')+(byAnother?unexplained?'Another administrator has to record the reason for your own account.':'Another administrator can replace it.'
      :!unexplained?'Leave this empty to keep it, or enter a new reason to replace it.'
      :'The reason is kept with your name and the time, and stays on record.'+(inForce?' It covers all of these roles and replaces the one recorded.':'')));
    checkConflictReason();
  }
  // Other administrators can come and go after the directory was read, and a refusal says whether one can record the reason.
  function correctReasonNeedsAnother(account:unknown,code:string|undefined){
    if(!directory||typeof account!=='string')return;
    if(code==='own_conflict_reason')directory.reasonNeedsAnother=account;
    else if(code==='conflicting_roles'&&account===directory.reasonNeedsAnother)directory.reasonNeedsAnother=null;
    else return;
    renderConflictFields();
  }
  // Spaces alone fill a required field but record no reason.
  function checkConflictReason(){
    const reason=get<HTMLInputElement>('admin-conflict-reason');
    reason.setCustomValidity(reason.value&&!reason.value.trim()?'Enter the reason in words, or leave it empty if none is needed.':'');
  }
  // Role labels come from the directory; an unknown granted role is an inconsistency, not a guess.
  function kindName(code:string){const kind=directory?.kinds.find(k=>k.code===code);if(!kind)throw Error('The account directory is inconsistent. Refresh accounts.');return kind.name;}
  function roleName(code:string){const role=directory?.roles.find(r=>r.code===code);if(!role)throw Error('The account directory is inconsistent. Refresh accounts.');return role.name;}
  function button(label:string,work:()=>void){const b=el('button',label);b.type='button';b.className='secondary';b.onclick=()=>{if(!busy())work();};return b;}
  // An agent's account is changed by editing its agent, so its Edit opens the agent for an administrator who edits agents.
  // Agent administration signs an agent's account in under its own id and names it after the agent, a name no other agent of
  // the workspace has and which does not change. An agent account made here before agents had their own administration is
  // no agent there, so it is only listed.
  // Retiring an agent suspends its account for good, and a retired agent is shown but no longer edited.
  function agentAction(member:Member){
    if(!agentEditor?.available()||member.login!=='agent_'+member.id.replaceAll('-',''))return 'Managed as an agent';
    const open=button(member.enabled?'Edit':'Open',()=>agentEditor.open(member.name));
    open.title=member.enabled?'Edit this agent in AI settings':'Open this retired agent in AI settings';return open;
  }
  // `wanted` is a permission opened from elsewhere, which the roles table is drawn on.
  function render(wanted?:string){
    if(!directory)return;
    get('admin-new').hidden=directory.canCreate===false;
    const kind=field('admin-kind').value,first=el('option','Choose a kind…');first.value='';
    const kinds=directory.kinds.filter(k=>k.creatable);
    get('admin-kind').replaceChildren(first,...kinds.map(k=>{const o=el('option',k.name);o.value=k.code;return o;}));field('admin-kind').value=kinds.some(k=>k.code===kind)?kind:'';
    // The native empty permission aggregate is null; it contributes no rows or grants to this comparison.
    const assignable=directory.roles.filter(role=>role.assignable).map(role=>({...role,permissions:role.permissions===null?[]:role.permissions}));
    get('admin-roles').replaceChildren(...assignable.map(role=>{
      const block=el('div'),label=el('label'),box=el('input');box.type='checkbox';box.value=role.code;box.checked=selected?.roles.includes(role.code)??false;
      label.append(box,document.createTextNode(' '+role.name));block.className='admin-role';block.append(label);return block;
    }));
    // One row per permission any assignable role grants, one column per role: roles compare side by side. A permission is
    // named in words and keeps its exact code in its title.
    const permissions=[...new Set(assignable.flatMap(role=>role.permissions))].sort((a,b)=>friendly(a).localeCompare(friendly(b)));
    if(wanted!==undefined){
      // The table's own filter shows the permission's row, so the table says what it is filtered to and clears it. A permission no
      // assignable role grants has no row: the note says so and the table stays as it was.
      const granted=permissions.includes(wanted),note=get('admin-role-permissions-note');
      if(granted)filterTableColumn('admin-role-permissions',profile(),assignable.length+1,0,friendly(wanted));
      note.hidden=granted;note.textContent=granted?'':publicText(`No assignable role grants ${friendly(wanted)}.`);
    }
    renderRegularTable(get('admin-role-permissions'),'admin-role-permissions',profile(),['Permission',...assignable.map(role=>role.name)],
      permissions.map(permission=>{const name=el('span',friendly(permission));name.title=permission;return [name,...assignable.map(role=>role.permissions.includes(permission)?'Granted':'')];}),[],busy);
    const inspect=agentEditor?.available();
    renderRegularTable(get('admin-members'),'admin-members',profile(),['Name','Kind','Workspace access','Roles','',...inspect?['']:[]],
      directory.members.map(m=>{
        const cells=[displayName(m.name),kindName(m.kind),m.enabled?'Active':'Suspended',m.roles.map(roleName).join(', ')||'No roles',
          m.kind==='agent'?agentAction(m):button('Edit',()=>fill(m))];
        if(inspect){
          if(m.kind==='human'){
            const check=button('Agent access',()=>void run(()=>agentAccess.load(m.id)));
            check.title=m.login;check.dataset.agentAccess='';check.setAttribute('aria-label',publicText(`Check agent access for ${m.name} (${m.login})`));
            cells.push(check);
          }else cells.push('');
        }
        return cells;
      }),[],busy);
    renderConflicts();
    renderRegularTable(get('admin-audit'),'admin-audit',profile(),['Saved','By','Account','Change'],directory.audit.map(a=>[displayInstant(a.at,zone()),a.actor,a.after.name,accessChange(a.before,a.after)+(a.conflictReason===null?'':` · Reason for conflicting roles: ${a.conflictReason}`)]),[],busy);
    renderGrants();
    apiTokens?.syncMembers();
    fill(selected&&directory.members.find(m=>m.id===selected?.id));pendingNote();
  }
  // Every account that could act on both sides of a check, so none is held out of sight.
  function renderConflicts(){
    const held=directory!.accountConflicts;
    get('admin-conflicts-card').hidden=!held.length;
    renderRegularTable(get('admin-conflicts'),'admin-conflicts',profile(),['Account','Access','One person could','Reason','Recorded by','Recorded'],held.map(c=>{
      const member=directory!.members.find(m=>m.id===c.id),conflict=directory!.conflicts.find(d=>d.code===c.conflict);
      if(!member||!conflict)throw Error('The account directory is inconsistent. Refresh accounts.');
      return [displayName(member.name),member.enabled?'Active':'Suspended',conflict.description,c.reason??'No reason recorded',c.by===null?'':c.own?`${c.by}, for their own account`:c.by,c.at===null?'':displayInstant(c.at,zone())];
    }),[],busy);
  }
  // Read-only: each person grants and revokes their own.
  function renderGrants(){
    if(!grants)return;const shown=grants,instant=(at:string)=>displayInstant(at,zone());
    renderRegularTable(get('admin-grants'),'admin-grants',profile(),['Person','Agent','Model','Reads','Allowed','Until'],shown.current.map(g=>inForceRow(g,shown.vendors,instant)),[],busy);
    renderRegularTable(get('admin-grant-history'),'admin-grant-history',profile(),['Recorded','Person','Agent','Model','Reads','Until','Change','By'],
      shown.history.map(r=>historyRow(r,shown.vendors,instant)),[],busy);
    for(const id of ['admin-grants-card','admin-grant-history-card'])get(id).hidden=false;
  }
  async function load(){
    // A denied reload must not leave a cached directory visible.
    const selectedId=selected?.id;clearDirectory();get('admin-pending').hidden=true;
    const read=await api<Directory>('admin');
    // Only the native null shape means an empty list. Refuse missing or malformed lists before exposing the directory.
    if(read.roles.some(role=>role.permissions!==null&&(!Array.isArray(role.permissions)||!role.permissions.every(permission=>typeof permission==='string'))))
      throw Error('The account directory is inconsistent. Refresh accounts.');
    directory=read;
    selected=directory.members.find(m=>m.id===selectedId);get('admin-form').hidden=false;
    try{const stored=sessionStorage.getItem(storageKey());pending.command=stored?{...JSON.parse(stored),uncertain:true}:undefined;}catch{pending.clear();}
    render();
    // The workspace's agent grants follow the directory; a refusal means access ended, so nothing read stays.
    try{grants=await api<WorkspaceGrants>('assistant/grants/workspace');}
    catch(error){if((error as {code?:string}).code==='access_denied')clearDirectory();throw error;}
    renderGrants();
    await accessReview.load();
    await apiTokens?.load();
  }
  async function send(command:AdministrativeCommand){
    const owner=profile(),previouslyUncertain=pending.sending();store();let member:Member;
    try{
      member=await api<Member>(command.path,{...command.body,operationId:command.operationId});
      if(owner!==profile()||pending.command!==command)return;
    }catch(error){
      if(owner!==profile()||pending.command!==command)return;
      const code=(error as {code?:string}).code;
      if(code==='access_denied')clearDirectory();
      correctReasonNeedsAnother(command.body.id,code);
      pending.failed(code,previouslyUncertain);store();pendingNote();throw error;
    }
    pending.clear();store();selected=member;await updated();await load();
  }
  get<HTMLFormElement>('admin-form').onsubmit=e=>{e.preventDefault();void run(async()=>{
    if(pending.command)throw Error('Reconcile the outstanding request before starting another account change.');
    if(!directory)throw Error('Reload accounts to verify current administrative access.');
    const roles=chosenRoles().sort(),reason=field('admin-conflict-reason').value.trim();
    const body:Record<string,unknown>=selected?{id:selected.id,expectedVersion:selected.version,name:field('admin-name').value,enabled:get<HTMLInputElement>('admin-enabled').checked,roles}:{login:field('admin-login').value,name:field('admin-name').value,kind:field('admin-kind').value,roles};
    if(reason)body.conflictReason=reason;
    const command=pending.begin(selected?'admin/update':'admin/create',body);store();pendingNote();await send(command);
  });};
  get('admin-form').addEventListener('change',event=>{
    const target=event.target as HTMLElement;
    if(target.id==='admin-enabled'||get('admin-roles').contains(target))renderConflictFields();
  });
  get('admin-conflict-reason').oninput=checkConflictReason;
  get('admin-retry').onclick=()=>void run(async()=>{if(pending.command)await send(pending.command);});
  get('admin-discard').onclick=()=>{if(busy())return;pending.clear();store();pendingNote();};
  get('admin-new').onclick=()=>{if(!busy()&&directory&&!pending.command)fill();};get('admin-refresh').onclick=()=>void run(load);
  // Opens the roles table on one permission, for a link from where that permission is needed.
  function showPermission(permission:string){render(permission);get('admin-role-permissions').closest('.card')?.scrollIntoView({block:'start'});}
  return {load,showPermission,unconfirmed:()=>!!pending.command||accessReview.unconfirmed()||!!apiTokens?.unconfirmed(),leave(){agentAccess.clear();apiTokens?.leave();},sync(){apiTokens?.sync();},reset(){clearDirectory();pending.clear();accessReview.reset();apiTokens?.reset();},refresh(){render();agentAccess.render();accessReview.refresh();apiTokens?.refresh();}};
}
