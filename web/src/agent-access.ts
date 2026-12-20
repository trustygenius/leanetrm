import {renderRegularTable} from './regular-table.js';
import {displayInstant,displayName,friendly,publicText} from './market-view.js';
import {toolName} from './agent-settings.js';

type PermissionCheck={permission:string;allowed:boolean;personRoles:string[];agentRoles:string[];delegated:boolean};
type ToolCheck={code:string;allowed:boolean;permissions:string[]};
type VersionCheck={agent:string;version:number;canAsk:boolean;blockers:string[];missing:string[];
  allowedRoles:string[];matchedRoles:string[];permissions:PermissionCheck[];tools:ToolCheck[]};
type Report={person:string;login:string;checkedAt:string;agents:VersionCheck[]};
type Api=<T>(path:string)=>Promise<T>;

const names=(roles:string[])=>roles.map(name=>displayName(name)).join(', ')||'None';
const decision=(allowed:boolean)=>allowed?'Allowed':'Blocked';
const reasons:Record<string,string>={
  person_disabled:'Person suspended',agent_disabled:'Agent suspended',use_agents:'Cannot use agents',
  delegate:'Cannot delegate',role:'No eligible role',grant:'No current grant covers this version',
  changed:'Access changed during the check. Refresh the report.'
};
function why(version:VersionCheck){
  return version.blockers.map(code=>code==='person_permission'?
    `Person lacks ${version.missing.map(friendly).join(', ')}`:reasons[code]??'Refresh the report.').join(' · ')||'Required permissions and grant in place';
}
const label=(version:VersionCheck)=>`${version.agent} · version ${version.version}`;

// Display the server's decisions for one saved account. Unsaved role edits never enter a check.
export function setupAgentAccess(api:Api,busy:()=>boolean,zone:()=>string,profile:()=>string,onDenied:()=>void){
  const get=(id:string)=>document.getElementById('admin-agent-'+id)!;
  let report:Report|undefined,selected:VersionCheck|undefined,generation=0,scope='';

  function clear(){
    generation++;report=undefined;selected=undefined;
    get('access-card').hidden=true;get('details').hidden=true;
    for(const id of ['access-title','checked','access','detail-title','tools','permissions'])get(id).replaceChildren();
  }
  function details(version:VersionCheck){
    selected=version;
    get('detail-title').textContent=publicText(label(version));
    const detailScope=scope+' '+label(version);
    renderRegularTable(get('tools'),'admin-agent-tools',detailScope,['Enabled tool','Access','Required permissions'],
      version.tools.map(t=>[toolName(t.code),decision(t.allowed),t.permissions.map(friendly).join(', ')||'None']),[],busy);
    renderRegularTable(get('permissions'),'admin-agent-permissions',detailScope,
      ['Permission','Access','Person’s roles','Agent’s roles','In covering grant'],
      version.permissions.map(p=>[friendly(p.permission),decision(p.allowed),names(p.personRoles),names(p.agentRoles),p.delegated?'Yes':'No']),[],busy);
    get('details').hidden=false;
  }
  function render(){
    if(!report)return;
    const shown=report;
    get('access-title').textContent=publicText(`Agent access for ${shown.person} (${shown.login})`);
    get('checked').textContent=`Saved roles checked ${displayInstant(shown.checkedAt,zone())}.`;
    renderRegularTable(get('access'),'admin-agent-access',scope,
      ['Published agent','Request permissions','Reason','Matching roles','Eligible roles'],
      shown.agents.map(a=>[label(a),decision(a.canAsk),why(a),names(a.matchedRoles),names(a.allowedRoles)]),[],busy,{
        onRowActivate:index=>{details(shown.agents[index]);get('detail-title').focus();}
      });
    get('access-card').hidden=false;
    if(selected)details(selected);
  }
  async function load(id:string){
    clear();
    const request=generation,owner=profile();
    const current=()=>request===generation&&profile()===owner;
    try{
      const answer=await api<Report>('admin/agent-access?person='+encodeURIComponent(id));
      if(!current())return;
      scope=owner+' '+id;report=answer;render();get('access-title').focus();
    }catch(error){
      if(!current())return;
      clear();
      if((error as {code?:string}).code==='access_denied')onDenied();
      throw error;
    }
  }
  return {load,clear,render};
}
