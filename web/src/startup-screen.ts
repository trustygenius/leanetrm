import {publicText} from './market-view.js';

export type StartupStepId='modules'|'session'|'preferences'|'market'|'context'|'workspace';
export type StartupStepState='pending'|'active'|'done'|'failed';
export type StartupState='loading'|'ready'|'failed';

export type StartupStepSnapshot={
  readonly id:StartupStepId;
  readonly label:string;
  readonly state:StartupStepState;
  readonly detail:string|null;
  readonly durationMs:number|null;
};

export type StartupSnapshot={
  readonly state:StartupState;
  readonly percent:number;
  readonly status:string;
  readonly error:string|null;
  readonly elapsedMs:number;
  readonly steps:readonly StartupStepSnapshot[];
};

type MutableStep={
  id:StartupStepId;
  label:string;
  state:StartupStepState;
  detail:string|null;
  startedAt:number|null;
  durationMs:number|null;
};

const pageTitles:Record<string,string>={
  'futures':'Blotter',
  'new-trade':'New trade',
  'market':'Curves & prices',
  'dashboard':'Dashboard',
  'admin':'Users & access',
  'ai':'AI',
  'risk':'Risk',
  'risk-pnl':'P&L explain',
  'risk-scenarios':'Scenarios & Greeks',
  'risk-var':'VaR / ES',
  'risk-runs':'Run history',
  'margin':'Margin',
  'options':'Options',
  'lifecycle':'Lifecycle',
  'physical-power':'Operating facilities',
  'physical-operations':'Trade deliveries',
  'facilities':'Storage & allocations',
  'facilities-position':'Gas day position',
  'facilities-transport':'Nominations & transport',
  'facilities-crude':'Receipts & dispatches',
  'rec-inventory':'REC inventory',
  'settlement-statements':'Statements',
  'settlement-documents':'Documents',
  'fx-markets':'FX markets',
  'delivery':'Delivery prices',
  'interval-series':'Interval data',
  'interval-curves':'Hourly / sub-hourly prices',
  'exchange-intake':'Exchange intake',
  'iso-markets':'ISO markets & nodes',
  'iso-auctions':'ISO LMPs & auctions',
  'curve-marks':'Volatility & correlation',
  'vol-surfaces':'Vol surfaces',
  'custom-curves':'Curve builder',
  'curve-definitions':'Curve definitions',
  'vol-surface-definitions':'Surface definitions',
  'reference':'Reference data',
  'schedules':'Schedules',
  'configuration':'Contract pricing',
  'parties':'Entities & counterparties',
  'document-register':'Document register',
  'trade-changes':'Trade changes',
  'end-of-day':'End of day',
  'jobs':'Jobs',
  'power':'Power TOUs',
  'gas-setup':'Delivery setup',
  'crude-setup':'Delivery setup',
  'gas':'Physical gas bookings',
  'crude':'Physical crude bookings',
  'no-access':'Workspace access',
};

// A product module registers the names of its own pages instead of listing them above.
export function registerPageNames(names:Readonly<Record<string,string>>):void{
  for(const pageId of Object.keys(names))if(Object.hasOwn(pageTitles,pageId))throw Error(`The page already has a name: ${pageId}.`);
  Object.assign(pageTitles,names);
}

export function startupPageName(pageId:string):string{
  return pageTitles[pageId]??'Workspace';
}

// The browser tab's title for an open page. A page with no name here shows the product name alone.
export function pageDocumentTitle(pageId:string):string{
  return Object.hasOwn(pageTitles,pageId)?`${pageTitles[pageId]} · LeanETRM`:'LeanETRM';
}

export function formatStartupDuration(milliseconds:number):string{
  const bounded=Math.max(0,milliseconds);
  if(bounded<1000)return `${Math.round(bounded)} ms`;
  return `${(bounded/1000).toFixed(1)} s`;
}

export function formatStartupElapsed(milliseconds:number):string{
  return `${(Math.max(0,milliseconds)/1000).toFixed(1)} s`;
}

export function createStartupTracker(options:{now?:()=>number}={}){
  const now=options.now??(()=>performance.now());
  let state:StartupState='loading';
  let status='Loading application modules…';
  let error:string|null=null;
  let percent=0;
  let marketConfigured=false;
  let finishedAt:number|null=null;
  const steps:MutableStep[]=[
    {id:'modules',label:'Application modules',state:'active',detail:null,startedAt:0,durationMs:null},
    {id:'session',label:'Session and permissions',state:'pending',detail:null,startedAt:null,durationMs:null},
    {id:'preferences',label:'Display preferences and navigation',state:'pending',detail:null,startedAt:null,durationMs:null},
    {id:'workspace',label:'Initial workspace view',state:'pending',detail:null,startedAt:null,durationMs:null},
  ];

  const find=(id:StartupStepId)=>steps.find(step=>step.id===id);
  const recompute=(subProgress=0.2)=>{
    if(state==='ready'){percent=100;return;}
    const effectiveTotal=marketConfigured?steps.length:Math.max(steps.length,6);
    const done=steps.filter(step=>step.state==='done').length;
    const hasActive=steps.some(step=>step.state==='active');
    const share=hasActive?Math.min(0.85,Math.max(0,subProgress)):0;
    const next=Math.min(97,Math.round(((done+share)/effectiveTotal)*100));
    percent=Math.max(percent,next);
  };

  function begin(initialStatus='Verifying session and workspace permissions…'){
    if(state!=='loading')return;
    const t=Math.max(0,now());
    const modules=find('modules');
    if(modules&&modules.state!=='done'){
      modules.state='done';
      modules.durationMs=Math.round(t);
    }
    const session=find('session');
    if(session){
      session.state='active';
      session.startedAt=t;
    }
    status=initialStatus;
    recompute(0.1);
  }

  function configureMarket(enabled:boolean){
    if(state!=='loading'||marketConfigured)return;
    marketConfigured=true;
    if(enabled&&!find('market')){
      const insertAt=steps.findIndex(step=>step.id==='workspace');
      const marketSteps:MutableStep[]=[
        {id:'market',label:'Market directory and close conventions',state:'pending',detail:null,startedAt:null,durationMs:null},
        {id:'context',label:'Market close and knowledge context',state:'pending',detail:null,startedAt:null,durationMs:null},
      ];
      steps.splice(insertAt>=0?insertAt:steps.length,0,...marketSteps);
    }
    recompute(0.2);
  }

  function startStep(id:StartupStepId,nextStatus:string,stepOptions?:{label?:string;detail?:string|null;subProgress?:number}){
    if(state!=='loading')return;
    const target=find(id);
    if(!target)return;
    const t=Math.max(0,now());
    for(const existing of steps){
      if(existing.id!==id&&existing.state==='active'){
        existing.state='done';
        existing.durationMs=existing.startedAt===null?0:Math.max(0,Math.round(t-existing.startedAt));
      }
    }
    if(stepOptions?.label)target.label=stepOptions.label;
    if(stepOptions?.detail!==undefined)target.detail=stepOptions.detail;
    target.state='active';
    target.startedAt=t;
    target.durationMs=null;
    status=nextStatus;
    recompute(stepOptions?.subProgress??0.2);
  }

  function finishStep(id:StartupStepId,detail?:string|null){
    if(state!=='loading')return;
    const target=find(id);
    if(!target||target.state==='done')return;
    const t=Math.max(0,now());
    target.state='done';
    if(detail!==undefined)target.detail=detail;
    target.durationMs=target.startedAt===null?0:Math.max(0,Math.round(t-target.startedAt));
    recompute(0);
  }

  function updateStatus(nextStatus:string,stepOptions?:{detail?:string|null;subProgress?:number}){
    if(state!=='loading')return;
    status=nextStatus;
    const active=steps.find(step=>step.state==='active');
    if(active&&stepOptions?.detail!==undefined)active.detail=stepOptions.detail;
    recompute(stepOptions?.subProgress??0.5);
  }

  function complete(finalStatus='Workspace ready.'){
    if(state!=='loading')return;
    const t=Math.max(0,now());
    for(const step of steps){
      if(step.state==='active'){
        step.state='done';
        step.durationMs=step.startedAt===null?0:Math.max(0,Math.round(t-step.startedAt));
      }else if(step.state==='pending'){
        step.state='done';
        step.durationMs=0;
      }
    }
    status=finalStatus;
    percent=100;
    state='ready';
    finishedAt=t;
  }

  function fail(message:string){
    if(state!=='loading')return;
    const t=Math.max(0,now());
    const failed=steps.find(step=>step.state==='active')??steps.find(step=>step.state==='pending');
    if(failed){
      failed.state='failed';
      failed.durationMs=failed.startedAt===null?0:Math.max(0,Math.round(t-failed.startedAt));
    }
    error=message;
    status=message;
    state='failed';
    finishedAt=t;
  }

  function elapsedMs():number{
    return Math.max(0,finishedAt??now());
  }

  function snapshot():StartupSnapshot{
    return {
      state,
      percent,
      status,
      error,
      elapsedMs:elapsedMs(),
      steps:steps.map(({id,label,state:stepState,detail,durationMs})=>({id,label,state:stepState,detail,durationMs})),
    };
  }

  return {begin,configureMarket,startStep,finishStep,updateStatus,complete,fail,elapsedMs,snapshot};
}

export type StartupScreenController=ReturnType<typeof setupStartupScreen>;

export function setupStartupScreen(options:{
  root?:HTMLElement;
  body?:HTMLElement;
  now?:()=>number;
  reload?:()=>void;
  intervalMs?:number;
}={}){
  const root=options.root??document.getElementById('startup-screen');
  const body=options.body??document.body;
  const now=options.now??(()=>performance.now());
  const reload=options.reload??(()=>location.reload());
  const intervalMs=options.intervalMs??100;
  const tracker=createStartupTracker({now});
  let timer:ReturnType<typeof setInterval>|undefined;
  let dismissed=false;

  const byId=(id:string)=>root?.querySelector<HTMLElement>('#'+id)??document.getElementById(id);
  const titleEl=byId('startup-title');
  const statusEl=byId('startup-status');
  const percentEl=byId('startup-percent');
  const progressEl=byId('startup-progress');
  const fillEl=byId('startup-progress-fill');
  const elapsedEl=byId('startup-elapsed');
  const logEl=byId('startup-log');
  const noteEl=byId('startup-note');
  const errorEl=byId('startup-error');
  const actionsEl=byId('startup-actions');
  const reloadBtn=byId('startup-reload') as HTMLButtonElement|null;
  const spinnerEl=root?.querySelector<HTMLElement>('.startup-spinner')??null;

  if(reloadBtn)reloadBtn.onclick=()=>reload();

  function stopTimer(){
    if(timer!==undefined){clearInterval(timer);timer=undefined;}
  }

  function renderElapsed(){
    if(elapsedEl)elapsedEl.textContent=formatStartupElapsed(tracker.elapsedMs());
  }

  function render(){
    if(!root||dismissed)return;
    const snap=tracker.snapshot();
    body.dataset.startupState=snap.state;
    root.dataset.state=snap.state;
    if(snap.state==='ready'){
      stopTimer();
      root.hidden=true;
      return;
    }
    if(snap.state==='failed'){
      const errorBanner=document.getElementById('error');
      if(errorBanner?.parentElement&&root.previousElementSibling!==errorBanner)errorBanner.after(root);
    }else if(root.parentElement!==body){
      body.prepend(root);
    }
    root.hidden=false;
    if(titleEl)titleEl.textContent=snap.state==='failed'?'Workspace startup failed':'Preparing workspace';
    if(statusEl)statusEl.textContent=publicText(snap.state==='failed'?'Startup could not complete.':snap.status);
    if(percentEl)percentEl.textContent=`${snap.percent}%`;
    if(progressEl){
      progressEl.dataset.mode='determinate';
      progressEl.setAttribute('aria-valuenow',String(snap.percent));
      progressEl.setAttribute('aria-valuetext',`${snap.percent}% · ${publicText(snap.status)}`);
    }
    if(fillEl)fillEl.style.setProperty('--startup-progress',`${snap.percent}%`);
    if(spinnerEl)spinnerEl.dataset.state=snap.state;
    const bannerError=document.getElementById('error');
    const duplicateError=snap.state==='failed'&&Boolean(bannerError&&!bannerError.hidden&&bannerError.textContent?.trim()===publicText(snap.error??'').trim());
    if(noteEl){
      noteEl.hidden=false;
      noteEl.textContent=snap.state==='failed'?'Reload to retry initialization, or inspect your profile and permissions.':'Authorizing session and loading current workspace context.';
    }
    if(errorEl){
      errorEl.hidden=snap.state!=='failed'||duplicateError;
      errorEl.textContent=snap.error&&!duplicateError?publicText(snap.error):'';
    }
    if(actionsEl)actionsEl.hidden=snap.state!=='failed';
    if(reloadBtn)reloadBtn.disabled=false;
    renderElapsed();
    if(logEl){
      const fragment=document.createDocumentFragment();
      for(const step of snap.steps){
        const item=document.createElement('li');
        item.className='startup-log-entry';
        item.dataset.step=step.id;
        item.dataset.state=step.state;

        const indicator=document.createElement('span');
        indicator.className=step.state==='active'?'startup-step-indicator startup-step-spinner':'startup-step-indicator';
        indicator.setAttribute('aria-hidden','true');
        if(step.state==='done')indicator.textContent='✓';
        else if(step.state==='failed')indicator.textContent='✕';
        else if(step.state==='pending')indicator.textContent='·';

        const copy=document.createElement('span');
        copy.className='startup-step-copy';
        const label=document.createElement('span');
        label.className='startup-step-label';
        label.textContent=publicText(step.label);
        copy.append(label);
        if(step.detail){
          const detail=document.createElement('span');
          detail.className='startup-step-detail';
          detail.textContent=publicText(step.detail);
          copy.append(detail);
        }

        const timing=document.createElement('span');
        timing.className='startup-step-time';
        if(step.state==='active')timing.textContent='In progress';
        else if(step.state==='done'&&step.durationMs!==null)timing.textContent=formatStartupDuration(step.durationMs);
        else if(step.state==='failed')timing.textContent=step.durationMs!==null?`Failed · ${formatStartupDuration(step.durationMs)}`:'Failed';
        else timing.textContent='Queued';

        item.append(indicator,copy,timing);
        fragment.append(item);
      }
      logEl.replaceChildren(fragment);
      logEl.scrollTop=logEl.scrollHeight;
    }
  }

  return {
    begin(initialStatus?:string){
      if(!root)return;
      dismissed=false;
      tracker.begin(initialStatus);
      render();
      stopTimer();
      if(intervalMs>0)timer=setInterval(renderElapsed,intervalMs);
    },
    configureMarket(enabled:boolean){
      tracker.configureMarket(enabled);
      render();
    },
    startStep(id:StartupStepId,nextStatus:string,stepOptions?:{label?:string;detail?:string|null;subProgress?:number}){
      tracker.startStep(id,nextStatus,stepOptions);
      render();
    },
    finishStep(id:StartupStepId,detail?:string|null){
      tracker.finishStep(id,detail);
      render();
    },
    updateStatus(nextStatus:string,stepOptions?:{detail?:string|null;subProgress?:number}){
      tracker.updateStatus(nextStatus,stepOptions);
      render();
    },
    complete(finalStatus?:string){
      tracker.complete(finalStatus);
      stopTimer();
      render();
    },
    fail(message:string){
      tracker.fail(message);
      stopTimer();
      render();
    },
    dismiss(){
      dismissed=true;
      stopTimer();
      if(root)root.hidden=true;
      if(body.dataset.startupState==='failed'||body.dataset.startupState==='loading')body.dataset.startupState='ready';
    },
    stop(){
      stopTimer();
    },
    active:()=>!dismissed&&tracker.snapshot().state==='loading',
    state:()=>tracker.snapshot().state,
  };
}
