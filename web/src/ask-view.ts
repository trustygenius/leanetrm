// The Ask view (docs/ask-view.md, D641): the assistant panel over the whole workspace. This holds what the installation
// enabled, the control that switches between Ask and Traditional, and what opens after sign-in. The panel draws itself.
import type {AssistantView} from './preferences.js';
type Api=<T>(path:string,body?:unknown)=>Promise<T>;
export type AskSetting={enabled:boolean;suggestedQuestions:string[]};
type Panel={ready:()=>Promise<void>;usable:()=>boolean;full:()=>boolean;started:()=>boolean;expand:()=>void;shrink:()=>void;compose:(question:string,suggested:string[])=>void;composing:()=>boolean};
export type AskOptions={api:Api;panel:Panel;uses:()=>boolean;pageAvailable:()=>boolean;choice:()=>AssistantView|undefined;choose:(view:AssistantView)=>void;notice:(text:string)=>void};
const unreadable='The Ask settings could not be read. Reload the page to use Ask.';
const pageUnread='The assistant cannot read this page. Open another page to use Ask.';

/** The installation's setting exactly as the server states it; anything else is not read as one. */
export function askSetting(value:unknown):AskSetting{
  const read=value as AskSetting|null;
  if(typeof read?.enabled!=='boolean'||!Array.isArray(read.suggestedQuestions)||read.suggestedQuestions.some(q=>typeof q!=='string'))throw Error(unreadable);
  return {enabled:read.enabled,suggestedQuestions:[...read.suggestedQuestions]};
}
export function setupAskView(options:AskOptions){
  const get=<T extends HTMLElement=HTMLElement>(id:string)=>document.getElementById(id) as T;
  const control=get<HTMLButtonElement>('ask-switch'),sheetControl=get<HTMLButtonElement>('assistant-traditional'),questions=get('assistant-suggestions'),reason=get('ask-switch-reason');
  let setting:AskSetting|undefined,reading=Promise.resolve(),generation=0,identity=0;
  const offered=()=>!!setting?.enabled&&options.panel.usable();
  function sync(){
    const full=options.panel.full(),blocked=!full&&!options.pageAvailable();
    control.hidden=!full&&!offered();control.textContent=full?'Traditional':'Ask';
    // The control stays reachable where Ask is not, so that it can say why.
    control.setAttribute('aria-disabled',String(blocked));reason.textContent=blocked?pageUnread:'';control.title=reason.textContent;
    if(blocked)control.setAttribute('aria-describedby',reason.id);else control.removeAttribute('aria-describedby');
    questions.hidden=!full||options.panel.started()||!setting?.suggestedQuestions.length;
    for(const button of questions.querySelectorAll('button'))button.disabled=options.panel.composing();
  }
  function suggest(){
    questions.replaceChildren(...(setting?.suggestedQuestions??[]).map(question=>{
      const item=document.createElement('li'),button=document.createElement('button');
      button.type='button';button.className='secondary';button.textContent=question;button.onclick=()=>options.panel.compose(question,setting?.suggestedQuestions??[]);
      item.append(button);return item;
    }));
  }
  async function read(){
    const started=++generation;
    try{
      const next=askSetting(await options.api('assistant/ask-view'));
      if(started!==generation)return;
      setting=next;
    }catch(error){
      if(started!==generation)return;
      setting=undefined;
      if((error as {code?:string}).code!=='access_denied')options.notice(unreadable);
    }
    suggest();sync();
  }
  function traditional(){options.panel.shrink();control.focus();options.choose('traditional');}
  control.onclick=()=>{
    if(options.panel.full())traditional();
    else if(!options.pageAvailable())options.notice(pageUnread);
    else{options.panel.expand();options.choose('ask');}
  };
  sheetControl.onclick=traditional;
  // Uncovers a page that something other than Ask opened, such as the Blotter's own window, or that asks the person a question.
  function leave(){if(options.panel.full())options.panel.shrink();}
  document.addEventListener('pagequestion',leave);
  return {sync,leave,
    /** Forgets the last identity's setting and reads this one's. */
    reset(){identity++;generation++;setting=undefined;suggest();sync();reading=options.uses()?read():Promise.resolve();},
    /** Reads the setting again once an editor saved it. */
    refresh(){if(options.uses())void read();},
    /**
     * Opens Ask at sign-in where it is enabled, unless an address named a page (`linked`) or the person chose Traditional. The
     * opening waits only for what decides that, because the workspace takes no action until it ends.
     */
    async open(linked:boolean){
      if(linked||options.choice()==='traditional')return;
      const started=identity;
      await reading;if(started!==identity||!setting?.enabled)return;
      await options.panel.ready();if(started!==identity)return;
      if(offered()&&options.pageAvailable())options.panel.expand();
    }};
}
