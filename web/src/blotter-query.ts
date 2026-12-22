// The query and the results use the same authorized book and portfolio pickers.
// Only a saved view's opaque version is a browser preference. The account owns
// its criteria, so a deleted or changed view cannot select a different scope.
export function setupBlotterQuery(options:{key:()=>string;run:(text:string)=>void;start:()=>void}){
  const get=(id:string)=>document.getElementById(id)!;
  const workspace=get('blotter-workspace'),panel=get('blotter-query');
  const fields=workspace.querySelector<HTMLElement>('.table-scope-fields')!,home=fields.parentElement!;
  const text=get('blotter-query-text') as HTMLInputElement,run=get('blotter-query-run') as HTMLButtonElement;
  const startup=get('blotter-startup') as HTMLInputElement;
  const saved=get('blotter-saved') as HTMLSelectElement;
  workspace.querySelector('.table-workspace')!.append(panel);
  let state:'initial'|'query'|'results'='initial';

  const key=()=>'leanetrm.blotter.open.v1:'+options.key();
  function opens(version?:string){
    try{return !!version&&localStorage.getItem(key())===version;}catch{return false;}
  }
  function label(){
    run.textContent=text.value.trim()||fields.querySelector('option:checked')?'Run query':'Show all trades';
  }
  function hide(){
    if(!panel.hidden){
      panel.hidden=true;workspace.removeAttribute('data-query');home.prepend(fields);
    }
  }
  run.onclick=()=>{if(!panel.hidden&&!run.disabled)options.run(text.value.trim());};
  text.onkeydown=event=>{if(event.key==='Enter'&&!event.isComposing){event.preventDefault();run.click();}};
  text.oninput=label;fields.addEventListener('change',label);
  get('blotter-new-query').onclick=options.start;
  return {
    initial:()=>state==='initial',
    active:()=>state==='query',
    reset(){hide();state='initial';text.value='';startup.checked=false;},
    start(){state='query';text.value='';},
    show(){
      state='query';
      get('blotter-query-scope').append(fields);
      workspace.setAttribute('data-query','');panel.hidden=false;
      if(saved.options[0])saved.options[0].text='Choose a saved view';
      label();
    },
    results(){state='results';hide();},
    sync(busy:boolean,ready:boolean){
      if(panel.hidden)return;
      get('blotter-query-retry').hidden=ready||busy;
      run.disabled=text.disabled=busy||!ready;
      label();
    },
    opens,
    selected(version?:string){startup.checked=opens(version);},
    saving:()=>startup.checked,
    saved(automatic:boolean,previous:string|undefined,version:string){
      try{
        if(automatic)localStorage.setItem(key(),version);
        else if(opens(previous))localStorage.removeItem(key());
        return true;
      }catch{return false;}
    },
    deleted(version?:string){
      if(opens(version))try{localStorage.removeItem(key());}catch{/* An unavailable version opens nothing. */}
    },
  };
}
