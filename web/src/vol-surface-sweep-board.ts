import {displayInstant,displayName,friendly} from './market-view.js';
import {setupVolSurfaceSweepReport} from './vol-surface-sweep-report.js';

type Api=<T>(path:string,body?:unknown)=>Promise<T>;

export type CoverageExpiry={
 expiryAt:string;
 status:string;
 points:number;
 rmsResidual:string|null;
 maxAbsResidual:string|null;
};

type JobSummary={
 id:string;
 name:string;
 operation:string;
 state:string;
 dueAt?:string;
 runs?:{startedAt?:string}[];
};

type JobsPage={
 jobs?:JobSummary[];
 total?:number;
 page?:number;
};

const el=<K extends keyof HTMLElementTagNameMap>(tag:K,text?:string,css?:string)=>{
 const n=document.createElement(tag);
 if(text!==undefined)n.textContent=text;
 if(css)n.className=css;
 return n;
};

const statusReasonLabels:Readonly<Record<string,string>>={
 fitted:'Fitted',
 vol_fit_insufficient_strikes:'Too few solved strikes',
 vol_fit_nonpositive:'Non-positive fitted smile',
 option_expired:'Expired',
};

const statusLabel=(status:string)=>Object.hasOwn(statusReasonLabels,status)?statusReasonLabels[status]:friendly(status);

const MAX_JOB_PAGES=10;

/**
 * Presentation-only fit coverage strip + on-demand close sweep inspector
 * embedded in Markets -> Vol surfaces. Never triggers background polling or
 * extra API calls until the practitioner explicitly clicks "Check close sweeps".
 */
export function setupVolSurfaceSweepBoard(o:{
 api:Api;
 zone:()=>string;
 identity?:()=>string;
 openJobs?:()=>void;
 expiryLabel:(expiry:{expiryAt:string})=>string;
 formatRms:(value:string)=>string;
}){
 const section=el('section',undefined,'vol-card vol-coverage-board');
 section.dataset.volCoverage='board';

 const header=el('div',undefined,'vol-card-head');
 const titleWrap=el('div');
 titleWrap.append(el('h3','Fit coverage & close sweeps'),el('p','Expiry fit status for the loaded surface revision and on-demand close sweep reports.','field-help'));
 const actions=el('div',undefined,'actions');
 const loadSweepsBtn=el('button','Check close sweeps','secondary');loadSweepsBtn.type='button';loadSweepsBtn.dataset.volSweeps='load';
 actions.append(loadSweepsBtn);
 if(o.openJobs){
  const openJobsBtn=el('button','Configure sweeps in Jobs','secondary');openJobsBtn.type='button';openJobsBtn.dataset.volSweeps='open-jobs';
  openJobsBtn.onclick=()=>o.openJobs!();
  actions.append(openJobsBtn);
 }
 header.append(titleWrap,actions);

 const coverageSummary=el('div',undefined,'vol-coverage-summary');
 coverageSummary.dataset.volCoverage='summary';
 const expiryPills=el('div',undefined,'vol-coverage-pills');
 expiryPills.dataset.volCoverage='pills';

 const sweepsPanel=el('div',undefined,'vol-sweeps-panel');
 sweepsPanel.dataset.volSweeps='panel';
 sweepsPanel.hidden=true;
 const sweepsStatus=el('p',undefined,'field-help');sweepsStatus.setAttribute('role','status');
 const sweepPicker=el('div',undefined,'vol-sweep-picker');
 const sweepReportHost=el('div',undefined,'vol-sweep-report-host');sweepReportHost.hidden=true;
 sweepsPanel.append(sweepsStatus,sweepPicker,sweepReportHost);

 section.append(header,coverageSummary,expiryPills,sweepsPanel);

 let generation=0,selectionSeq=0,selectedSweepId='',truncatedJobs=false;
 let loadedSweeps:JobSummary[]=[];
 let lastCoverage:{expiries:CoverageExpiry[];expiredCount:number;fitPoints:number}|undefined;

 // Pass busy:()=>false so regular-table filter inputs inside the rendered sweep report
 // remain interactive immediately after report.load() completes.
 const report=setupVolSurfaceSweepReport(sweepReportHost,{
  api:o.api,
  busy:()=>false,
  identity:()=>'vol-surfaces:'+(o.identity?o.identity():'workspace'),
  instant:at=>displayInstant(at,o.zone()),
 });

 function drawCoverage(){
  coverageSummary.replaceChildren();
  expiryPills.replaceChildren();
  if(!lastCoverage){
   coverageSummary.append(el('p','Select a calibrated surface revision to inspect per-expiry fit coverage.','field-help'));
   return;
  }
  const {expiries,expiredCount,fitPoints}=lastCoverage;
  const fitted=expiries.filter(e=>e.status==='fitted');
  const unfitted=expiries.filter(e=>e.status!=='fitted');

  const addTile=(label:string,value:string,sub:string,tone?:'good'|'warn')=>{
   const card=el('div',undefined,'vol-coverage-tile'+(tone?' tone-'+tone:''));
   card.append(el('span',label,'margin-kpi-label'),el('strong',value,'vol-coverage-value'),el('small',sub,'margin-kpi-sub'));
   coverageSummary.append(card);
  };
  addTile('Fitted expiries',`${fitted.length} fitted`,`of ${expiries.length} live ${expiries.length===1?'expiry':'expiries'}`,fitted.length>0?'good':undefined);
  addTile('Unfitted expiries',`${unfitted.length} unfitted`,unfitted.length?'Inspect expiry reasons below':'Every live expiry fitted',unfitted.length?'warn':undefined);
  addTile('Fit points',String(fitPoints),'Solved option series used in fitted expiries');
  if(expiredCount)addTile('Expired omitted',String(expiredCount),'Not included in live fit');

  for(const e of expiries){
   const pill=el('span',undefined,`vol-coverage-pill ${e.status==='fitted'?'is-fitted':'is-unfitted'}`);
   const name=o.expiryLabel({expiryAt:e.expiryAt});
   const detail=e.status==='fitted'
    ?`${name} · Fitted (${e.points} pts${e.rmsResidual?` · RMS ${o.formatRms(e.rmsResidual)} vol pts`:''})`
    :`${name} · ${statusLabel(e.status)}`;
   pill.textContent=detail;
   expiryPills.append(pill);
  }
 }

 function sweepTimestamp(job:JobSummary):string|null{
  const lastRun=job.runs?.[0]?.startedAt;
  if(lastRun)return `Last run ${displayInstant(lastRun,o.zone())}`;
  if(job.dueAt)return `Next due ${displayInstant(job.dueAt,o.zone())}`;
  return null;
 }

 function summaryMessage():string{
  if(!loadedSweeps.length){
   return truncatedJobs
    ?'No volatility surface close sweep jobs appeared in the first job pages. Open Jobs to inspect all schedules.'
    :'No volatility surface close sweep jobs are enrolled in this workspace.';
  }
  const base=`${loadedSweeps.length} volatility surface close sweep ${loadedSweeps.length===1?'job':'jobs'} enrolled. Select a job to inspect its latest scan and fit dispatches.`;
  return truncatedJobs?`${base} Additional job pages exist in Jobs.`:base;
 }

 async function openSweep(id:string,ticket:number){
  const pick=++selectionSeq;
  sweepsStatus.textContent=summaryMessage();
  try{
   await report.load(id);
  }catch(err){
   if(ticket===generation&&pick===selectionSeq){
    sweepsStatus.textContent=err instanceof Error?err.message:String(err);
   }
  }
 }

 function drawButtons(){
  sweepPicker.replaceChildren(...loadedSweeps.map(s=>{
   const ts=sweepTimestamp(s);
   const btn=el('button',`${displayName(s.name)} · ${friendly(s.state)}${ts?` · ${ts}`:''}`,'secondary vol-sweep-chip');
   btn.type='button';
   btn.setAttribute('aria-pressed',String(s.id===selectedSweepId));
   btn.onclick=()=>{
    selectedSweepId=s.id;
    drawButtons();
    void openSweep(s.id,generation);
   };
   return btn;
  }));
 }

 async function loadSweeps(){
  const ticket=++generation;
  selectionSeq++;
  loadSweepsBtn.disabled=true;
  sweepsPanel.hidden=false;
  sweepsStatus.textContent='Loading close sweep jobs…';
  loadedSweeps=[];
  truncatedJobs=false;
  sweepPicker.replaceChildren();
  report.reset();
  try{
   const seen=new Map<string,JobSummary>();
   let page=0,seenTotal=0,totalJobs=0;
   while(page<MAX_JOB_PAGES){
    const path=page===0?'jobs':`jobs?page=${page}&collectionPage=0`;
    const res=await o.api<JobsPage>(path);
    if(ticket!==generation)return;
    const jobs=res?.jobs??[];
    totalJobs=typeof res?.total==='number'?res.total:jobs.length;
    seenTotal+=jobs.length;
    for(const j of jobs){
     if(j.operation==='vol_surface_close_sweep_v1'&&!seen.has(j.id))seen.set(j.id,j);
    }
    if(!jobs.length||seenTotal>=totalJobs)break;
    page++;
   }
   truncatedJobs=seenTotal<totalJobs;
   loadedSweeps=[...seen.values()];
   sweepsStatus.textContent=summaryMessage();
   if(!loadedSweeps.length)return;
   if(!loadedSweeps.some(s=>s.id===selectedSweepId))selectedSweepId=loadedSweeps[0].id;
   drawButtons();
   await openSweep(selectedSweepId,ticket);
  }catch(error){
   if(ticket!==generation)return;
   const code=(error as {code?:string}).code;
   sweepsStatus.textContent=code==='access_denied'
    ?'Close sweep schedules require job-read permission.'
    :(error instanceof Error?error.message:String(error));
  }finally{
   if(ticket===generation)loadSweepsBtn.disabled=false;
  }
 }

 loadSweepsBtn.onclick=()=>void loadSweeps();
 drawCoverage();

 return {
  element:section,
  updateCoverage(expiries:CoverageExpiry[],expiredCount:number,fitPoints:number){
   lastCoverage={expiries,expiredCount,fitPoints};
   drawCoverage();
  },
  clearCoverage(){
   lastCoverage=undefined;
   drawCoverage();
  },
  refresh(){
   drawCoverage();
   if(loadedSweeps.length)drawButtons();
   report.refresh();
  },
  reset(){
   generation++;selectionSeq++;selectedSweepId='';loadedSweeps=[];truncatedJobs=false;lastCoverage=undefined;
   loadSweepsBtn.disabled=false;
   sweepsPanel.hidden=true;sweepsStatus.textContent='';sweepPicker.replaceChildren();
   report.reset();
   drawCoverage();
  },
 };
}
