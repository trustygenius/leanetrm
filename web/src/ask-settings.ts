// Administration › AI › Prompts: whether this workspace offers Ask, and the questions it suggests there (docs/ask-view.md, D641).
import {displayInstant} from './market-view.js';
import {PendingCommand} from './pending-command.js';
type Api=<T>(path:string,body?:unknown)=>Promise<T>;
type Version={version:number;enabled:boolean;suggestedQuestions:string[];recordedAt:string;recordedBy:string};
type Record={expectedVersion:number;enabled:boolean;suggestedQuestions:string[]};
const path='settings/ai/ask-view/save';
/** The questions a person typed, one on each line. The server bounds them. */
export const questionLines=(text:string)=>text.split('\n').map(line=>line.trim()).filter(line=>line!=='');
function isRecord(value:unknown):value is Record{
  const body=value as Partial<Record>|null;
  return !!body&&typeof body==='object'&&Object.keys(body).sort().join()==='enabled,expectedVersion,suggestedQuestions'&&Number.isSafeInteger(body.expectedVersion)
    &&typeof body.enabled==='boolean'&&Array.isArray(body.suggestedQuestions)&&body.suggestedQuestions.every(question=>typeof question==='string');
}
export function setupAskSettings(options:{api:Api;act:(work:()=>Promise<void>)=>Promise<void>;busy:()=>boolean;identity:()=>string;zone:()=>string;onAskChanged?:()=>void}){
  const get=<T extends HTMLElement=HTMLElement>(id:string)=>document.getElementById(id) as T;
  const enabled=get<HTMLInputElement>('ask-setting-enabled'),questions=get<HTMLTextAreaElement>('ask-setting-questions');
  const pending=new PendingCommand(code=>!!code&&['access_denied','request_format','ask_view_input','ask_view_conflict','ask_view_version_conflict'].includes(code));
  // `current` is undefined until it is read, and null where nothing was ever saved.
  // `overtaken` is that another editor saved while this edit was open.
  let current:Version|null|undefined,generation=0,dirty=false,overtaken=false;
  const storage=()=>`openetrm.assistant.ask-setting.${options.identity()}`;
  function store(){try{if(pending.command)sessionStorage.setItem(storage(),JSON.stringify(pending.command));else sessionStorage.removeItem(storage());}catch{/* This visit retains its request in memory. */}}
  function restore(){
    try{
      const saved=JSON.parse(sessionStorage.getItem(storage())??'null');
      if(saved?.path===path&&typeof saved.operationId==='string'&&isRecord(saved.body))pending.command={operationId:saved.operationId,path,body:saved.body,uncertain:true};
    }catch{/* An unreadable local receipt grants no authority. */}
  }
  const command=()=>pending.command?.body as Record|undefined;
  function describe(){
    get('ask-setting-version').textContent=command()?`Unconfirmed save based on version ${command()!.expectedVersion}. Retry sends these exact settings with the original request identity.`
      :current===undefined?'':current===null?'Ask is not enabled in this workspace, and no setting is saved.'
      :`Version ${current.version}, saved by ${current.recordedBy} at ${displayInstant(current.recordedAt,options.zone())}.`;
  }
  function fill(){
    const shown=command()??current;
    enabled.checked=shown?.enabled??false;questions.value=(shown?.suggestedQuestions??[]).join('\n');dirty=overtaken=false;describe();sync();
  }
  function sync(){
    const held=options.busy()||!!pending.command||current===undefined;
    enabled.disabled=questions.disabled=held;get<HTMLButtonElement>('ask-setting-save').disabled=held||!dirty;
    get('ask-setting-retry').hidden=!pending.command;
    const discard=get('ask-setting-discard');discard.hidden=!pending.command&&!overtaken;discard.textContent=pending.command?'Discard saved request':'Discard my changes';
  }
  async function load(){
    if(!pending.command)restore();
    const started=++generation,identity=options.identity(),read=await options.api<{current:Version|null}>('settings/ai/ask-view');
    if(started!==generation||identity!==options.identity())return;
    current=read.current;fill();
  }
  // Another editor saved first. The edit stays as typed over what is saved now, so only a further Save replaces that.
  async function rebase(identity:string){
    const started=generation,read=await options.api<{current:Version|null}>('settings/ai/ask-view');
    if(started!==generation||identity!==options.identity())return;
    current=read.current;overtaken=true;describe();sync();
    get('ask-setting-status').textContent='The version above was saved while you were editing. Your changes are still here: Save replaces that version, and Discard my changes shows it.';
  }
  async function send(){
    const request=pending.command,identity=options.identity();if(!request)return;
    const uncertain=pending.sending();store();
    try{await options.api(request.path,{...request.body,operationId:request.operationId});}
    catch(error){
      const code=(error as {code?:string}).code;
      if(identity===options.identity()){pending.failed(code,uncertain);store();describe();}
      sync();
      if(code==='ask_view_version_conflict'&&!pending.command)await rebase(identity);
      throw error;
    }
    if(identity!==options.identity())return;
    pending.clear();store();dirty=false;get('ask-setting-status').textContent='Ask settings saved.';options.onAskChanged?.();await load();
  }
  const edited=()=>{dirty=true;get('ask-setting-status').textContent='';sync();};
  enabled.onchange=edited;questions.oninput=edited;
  get<HTMLFormElement>('ask-setting-form').onsubmit=event=>{event.preventDefault();void options.act(async()=>{
    if(pending.command||!current&&current!==null)return;
    pending.begin(path,{expectedVersion:current?.version??0,enabled:enabled.checked,suggestedQuestions:questionLines(questions.value)});store();await send();
  });};
  get('ask-setting-retry').onclick=()=>void options.act(send);
  get('ask-setting-discard').onclick=()=>{if(options.busy())return;pending.clear();store();get('ask-setting-status').textContent='';fill();};
  return {load,sync,refresh:describe,unconfirmed:()=>dirty||!!pending.command,
    reset(){generation++;current=undefined;pending.clear();get('ask-setting-status').textContent='';fill();}};
}
