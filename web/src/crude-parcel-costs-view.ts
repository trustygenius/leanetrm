import {
  acquisitionSourceChoices,
  acquisitionStatusLabel,
  allowedRevisionCausesForState,
  buildAcceptBookCommand,
  buildAdoptAcquisitionCommand,
  buildAdoptFreightCommand,
  buildEnrollCommand,
  buildProposeBookCommand,
  buildRecordDeterminationCommand,
  buildRetainStatementCommand,
  buildReviseFreightCommand,
  buildWithdrawBookCommand,
  costCommandLabel,
  costComponentKindLabel,
  costComponentStateLabel,
  costProfileLabel,
  coverageStatusLabel,
  crudeParcelCostProfile,
  formatMoneyDisplay,
  formatSignedMoneyDisplay,
  freightCoverageChoices,
  freightCoverageLabel,
  freightRevisionCauseLabel,
  freightStateChoices,
  incompleteReasonLabel,
  isKnownCostRejection,
  revisionTargetStateForCause,
  type CostAssessmentBody,
  type CostAssessmentResponse,
  type CostCoverageRow,
  type CostDispatchReference,
  type CostFreightAdjustmentView,
  type CostPreviewResponse,
  type CostStatementResponse,
  type CostWorkspaceResponse,
} from './crude-parcel-costs-model.js';
import {emptyGridLayout,renderDataGrid} from './data-grid.js';
import type {DescribedOperationsOptions} from './described-operations-view.js';
import {auditDetails} from './display-labels.js';
import {displayExactInstant} from './market-view.js';
import {displayPaymentDate} from './payment-date.js';
import {PendingCommand,actorTransport,restoreTradeRequest,type RequestCommand} from './pending-command.js';
import {zonedInput} from './user-time.js';
import {userZone} from './user-time-display.js';

const STORAGE_PREFIX='openetrm.crude.parcel.costs.request.';
const el=<K extends keyof HTMLElementTagNameMap>(tag:K,text?:string)=>{const n=document.createElement(tag);if(text!==undefined)n.textContent=text;return n;};
const canonical=(v:unknown)=>JSON.stringify(v,(_k,x)=>x&&typeof x==='object'&&!Array.isArray(x)?Object.fromEntries(Object.entries(x).sort(([a],[b])=>a.localeCompare(b))):x);

function errorText(error:unknown):string{
 if(error instanceof Error)return error.message;
 if(typeof error==='object'&&error!==null&&'message' in error&&typeof (error as {message:unknown}).message==='string')return (error as {message:string}).message;
 return String(error);
}

function fieldWrap(label:string|HTMLElement,control:HTMLElement,help?:string){
 const wrap=el('div');wrap.className='field';
 const l=el('label');
 if(typeof label==='string')l.textContent=label;else l.append(label);
 if(control instanceof HTMLInputElement||control instanceof HTMLSelectElement||control instanceof HTMLTextAreaElement){
  if(!control.id)control.id='cpc-'+Math.random().toString(36).slice(2,9);
  l.htmlFor=control.id;
 }
 wrap.append(l,control);
 if(help){const p=el('p',help);p.className='field-help';wrap.append(p);}
 return wrap;
}

function zoneLabel(prefix:string,zone:string){
 const span=el('span');span.append(prefix+' (',userZone(zone),')');return span;
}

function selectControl(options:readonly (readonly [string,string])[],value?:string,blankLabel?:string){
 const s=el('select');
 if(blankLabel!==undefined)s.append(new Option(blankLabel,''));
 for(const [code,label]of options)s.append(new Option(label,code));
 if(value!==undefined)s.value=value;
 return s;
}

function textInput(value='',placeholder='',type='text'){
 const i=el('input');i.type=type;i.value=value;if(placeholder)i.placeholder=placeholder;return i;
}

export type CrudeParcelCostsOptions=DescribedOperationsOptions&{
 onRecorded?:()=>Promise<void>;
};

export function setupCrudeParcelCosts(root:HTMLElement,o:CrudeParcelCostsOptions){
 root.classList.add('crude-parcel-costs-panel');
 root.hidden=true;
 root.innerHTML=`
  <div data-crude-costs="pending" class="operations-recovery" hidden>
   <p data-crude-costs="pending-text" role="status"></p>
   <button data-crude-costs="status" type="button">Check original request status</button>
   <button data-crude-costs="retry" type="button" class="secondary">Retry original request</button>
   <button data-crude-costs="dismiss" type="button" class="secondary" disabled>Dismiss checked request</button>
  </div>
  <p data-crude-costs="message" role="status"></p>
  <section data-crude-costs="coverages"></section>
  <section data-crude-costs="parcel-section"></section>
  <div data-crude-costs="actions" class="actions" hidden></div>
  <form data-crude-costs="editor" class="card" hidden></form>
  <section data-crude-costs="preview"></section>
  <section data-crude-costs="statement-detail"></section>
 `;

 const get=<T extends HTMLElement>(name:string)=>root.querySelector<T>(`[data-crude-costs="${name}"]`)!;
 const coveragesHost=get('coverages');
 const parcelHost=get('parcel-section');
 const actionsHost=get('actions');
 const editorForm=get<HTMLFormElement>('editor');
 const previewHost=get('preview');
 const statementHost=get('statement-detail');

 const pending=new PendingCommand(isKnownCostRejection);
 const transport=actorTransport<RequestCommand>(()=>STORAGE_PREFIX+o.identity(),()=>sessionStorage);

 let actor='',generation=0,editorEpoch=0,lastContextKey='',reading=false,dirty=false,selectedParcelId='',selectedCoverageId='',selectedClaimId='',selectedAdjustmentIdx=-1,selectedStatementId='',activeEditorKind='';
 let workspace:CostWorkspaceResponse|undefined;
 let assessment:CostAssessmentResponse|undefined;
 let inspectedStatement:CostStatementResponse|undefined;
 let reviewed:{kind:string;body:Record<string,unknown>;preview:CostPreviewResponse;operationId:string}|undefined;
 let checkedAbsent:{command:RequestCommand;actor:string}|undefined;
 let buildActiveCommand:(()=>Promise<{effectiveAt:string;command:Record<string,unknown>}>)|undefined;
 let displayZone=o.zone();
 const zonedControls=new Set<ReturnType<typeof zonedInput>>();

 const canRead=()=>o.permission('ReadParcelCosts');
 const stamp=()=>{try{return o.identity()+canonical(o.context());}catch{return '';}};
 const blocked=()=>o.busy()||reading||(canRead()&&!!pending.command)||!!o.pendingElsewhere?.();
 const canDismiss=()=>!!pending.command&&checkedAbsent?.command===pending.command&&checkedAbsent.actor===o.identity();
 const working=()=>{try{const c=o.context();return c.knowledgeMode==='current'&&c.retained===null&&workspace?.historical!==true;}catch{return false;}};

 function editorAllowed(kind:string):boolean{
  if(!working()||!workspace)return false;
  switch(kind){
   case 'propose_book':return workspace.capabilities.proposeBook;
   case 'accept_book':{
    const cov=workspace.coverages.find(c=>c.coverageId===selectedCoverageId);
    return workspace.capabilities.approveBook&&!!cov?.canAccept;
   }
   case 'withdraw_book':return workspace.capabilities.approveBook;
   case 'enroll':return workspace.capabilities.enroll;
   case 'adopt_acquisition':case 'adopt_freight':case 'revise_freight':case 'record_determination':
    return workspace.capabilities.recordCosts&&!assessment?.input.withdrawalId;
   case 'retain_statement':
    return workspace.capabilities.recordCosts;
   default:return false;
  }
 }

 function retain(){transport.write(pending.command);o.changed();}
 function restore(){
  if(actor===o.identity())return;
  actor=o.identity();checkedAbsent=undefined;pending.clear();
  const saved=restoreTradeRequest(transport.read());
  if(saved?.path==='crude/parcels/cost-scope/record')pending.command={...saved,uncertain:true};
 }

 function clearEditor(){
  editorEpoch++;
  activeEditorKind='';buildActiveCommand=undefined;reviewed=undefined;dirty=false;
  zonedControls.clear();
  editorForm.hidden=true;editorForm.replaceChildren();previewHost.replaceChildren();
  o.changed();sync();
 }

 function invalidatePreview(){
  editorEpoch++;
  reviewed=undefined;dirty=true;previewHost.replaceChildren();o.changed();sync();
 }

 function confirmDiscard():boolean{
  return !dirty||confirm('Discard unsaved parcel cost edits?');
 }

 function attachZoned(input:HTMLInputElement){
  input.type='datetime-local';input.step='1';
  const ctrl=zonedInput(input,o.zone,o.api,{allowNow:true});
  zonedControls.add(ctrl);
  return ctrl;
 }

 function attachEffectivePicker(form:HTMLFormElement){
  const eff=el('input');eff.dataset.crudeCostField='effectiveAt';
  form.append(fieldWrap(zoneLabel('Effective instant',o.zone()),eff,'Must fall on the selected UTC operating business date.'));
  return attachZoned(eff);
 }

 function appendFormFooter(form:HTMLFormElement,submitLabel:string){
  const bar=el('div');bar.className='actions';
  const prevBtn=el('button',submitLabel);prevBtn.type='submit';prevBtn.dataset.crudeCosts='preview-btn';
  const cancelBtn=el('button','Cancel');cancelBtn.type='button';cancelBtn.className='secondary';
  cancelBtn.onclick=()=>clearEditor();
  bar.append(prevBtn,cancelBtn);form.append(bar);
 }

 function renderGrid(host:HTMLElement,key:string,headers:string[],rows:string[][],numeric:number[],extra?:Partial<Parameters<typeof renderDataGrid>[7]>){
  const wrap=el('div');host.append(wrap);
  renderDataGrid(wrap,key,stamp()+selectedParcelId+o.zone(),headers,rows,numeric,()=>blocked(),{
   keys:headers.map((_,i)=>'c'+i),layout:emptyGridLayout(),onLayout:()=>{},stretch:true,...extra,
  });
 }

 function sync(){
  restore();
  root.hidden=!canRead();
  if(!canRead()){
   if(activeEditorKind||dirty){
    editorEpoch++;activeEditorKind='';buildActiveCommand=undefined;reviewed=undefined;dirty=false;zonedControls.clear();
    editorForm.hidden=true;editorForm.replaceChildren();previewHost.replaceChildren();
   }
   return;
  }
  if(displayZone!==o.zone()){
   displayZone=o.zone();
   for(const ctrl of zonedControls)ctrl.refresh();
   for(const node of root.querySelectorAll<HTMLElement>('[data-user-time-zone]'))node.textContent=o.zone();
   if(reviewed){editorEpoch++;reviewed=undefined;previewHost.replaceChildren();}
  }
  const dis=blocked();
  for(const btn of coveragesHost.querySelectorAll<HTMLButtonElement>('[data-crude-cost-op]')){
   btn.disabled=dis||!editorAllowed(btn.dataset.crudeCostOp!);
  }
  for(const btn of actionsHost.querySelectorAll<HTMLButtonElement>('[data-crude-cost-op]')){
   btn.disabled=dis||!editorAllowed(btn.dataset.crudeCostOp!);
  }
  for(const ctrl of editorForm.querySelectorAll<HTMLInputElement|HTMLSelectElement|HTMLButtonElement>('input,select,button')){
   ctrl.disabled=dis||!editorAllowed(activeEditorKind);
  }
  const recBtn=previewHost.querySelector<HTMLButtonElement>('[data-crude-costs="record"]');
  if(recBtn)recBtn.disabled=dis||!reviewed||!editorAllowed(activeEditorKind);
  const pBox=get('pending');pBox.hidden=!pending.command;
  if(pending.command){
   const label=pending.command.label??'Operational cost request';
   get('pending-text').textContent=`${label} has an unconfirmed outcome. Check original request status or retry with the original request identity before starting another cost operation.`;
   const historicalLock=(()=>{try{const c=o.context();return c.knowledgeMode!=='current'||c.retained!==null||workspace?.historical===true;}catch{return false;}})();
   get<HTMLButtonElement>('status').disabled=o.busy()||reading;
   get<HTMLButtonElement>('retry').disabled=o.busy()||reading||historicalLock;
   get<HTMLButtonElement>('dismiss').disabled=o.busy()||reading||!canDismiss();
  }
 }

 function dispatchLookup():Map<string,CostDispatchReference>{
  const map=new Map<string,CostDispatchReference>();
  if(workspace?.parcel?.enrolled){
   for(const d of workspace.parcel.dispatches)map.set(d.dispatchId,d);
  }
  return map;
 }

 function supplierLookup():Map<string,string>{
  const map=new Map<string,string>();
  for(const s of workspace?.choices.suppliers??[])map.set(`${s.id}:${s.revision}`,s.name);
  if(workspace?.parcel?.enrolled){
   for(const s of workspace.parcel.claimSuppliers)map.set(`${s.supplierId}:${s.supplierRevision}`,s.name);
  }
  return map;
 }

 function drawCoverages(){
  coveragesHost.replaceChildren();
  if(!workspace)return;
  const card=el('div');card.className='card';
  const heading=el('div');heading.className='card-heading';
  heading.append(el('h3','Accounting book coverages'));
  const btns=el('div');btns.className='actions';
  if(workspace.capabilities.proposeBook){
   const proposeBtn=el('button','Propose book coverage');proposeBtn.type='button';proposeBtn.className='secondary';
   proposeBtn.dataset.crudeCostOp='propose_book';
   proposeBtn.onclick=()=>openEditor('propose_book');
   btns.append(proposeBtn);
  }
  heading.append(btns);card.append(heading);
  const help=el('p','Operational cost enrollment pins one accepted accounting book coverage for an exact legal entity, trading book, currency and 60°F standard-volume basis. Policy acceptance requires an independent accountable human approver.');
  help.className='field-help';card.append(help);
  if(workspace.coverages.length){
   const rows=workspace.coverages.map(c=>[
    c.legalEntityName,
    c.tradingBookName,
    `${c.currencyDisplayCode} (${c.currencyName})`,
    c.unitSymbol,
    costProfileLabel(c.profile),
    coverageStatusLabel(c.status),
    displayExactInstant(c.effectiveAt,o.zone()),
   ]);
   renderGrid(card,'crude-cost-coverages',
    ['Legal entity','Trading book','Currency','Unit','Profile','Status','Effective ('+o.zone()+')'],
    rows,[],{
     rowKeys:workspace.coverages.map(c=>c.coverageId),
     onRowOpen:idx=>{
      const row=workspace!.coverages[idx];if(!row)return false;
      if(row.coverageId!==selectedCoverageId&&(activeEditorKind==='accept_book'||activeEditorKind==='withdraw_book')){
       if(!confirmDiscard())return false;
       clearEditor();
      }
      selectedCoverageId=row.coverageId;drawCoverages();sync();return true;
     },
    });
  }else{
   card.append(el('p','No accounting book coverages are recorded at the selected operating date and knowledge cutoff.'));
  }

  const chosen:CostCoverageRow|undefined=workspace.coverages.find(c=>c.coverageId===selectedCoverageId)??workspace.coverages[0];
  if(chosen){
   selectedCoverageId=chosen.coverageId;
   const detailBox=el('div');detailBox.className='crude-cost-subdetail';detailBox.dataset.crudeCosts='coverage-detail';
   const dl=el('dl');dl.className='summary-grid';
   const kv=(k:string,v:string)=>{dl.append(el('dt',k),el('dd',v));};
   kv('Selected coverage',`${chosen.legalEntityName} · ${chosen.tradingBookName}`);
   kv('Status',coverageStatusLabel(chosen.status));
   kv('Currency & basis',`${chosen.currencyDisplayCode} · ${chosen.unitSymbol}`);
   kv('Proposed by',`${chosen.proposerName} · ${displayExactInstant(chosen.effectiveAt,o.zone())}`);
   if(chosen.acceptance)kv('Accepted by',`${chosen.acceptance.approverName} · ${displayExactInstant(chosen.acceptance.effectiveAt,o.zone())}`);
   if(chosen.withdrawal)kv('Withdrawn',displayExactInstant(chosen.withdrawal.effectiveAt,o.zone()));
   kv('Evidence',chosen.evidence);
   detailBox.append(dl);

   const actBar=el('div');actBar.className='actions';
   if(chosen.status==='proposed'&&workspace.capabilities.approveBook){
    const acceptBtn=el('button','Accept book coverage');acceptBtn.type='button';acceptBtn.dataset.crudeCostOp='accept_book';
    acceptBtn.onclick=()=>openEditor('accept_book');
    actBar.append(acceptBtn);
    if(!chosen.canAccept){
     const note=el('span','Independent approval requires a different enabled accountable human than the proposer.');
     note.className='field-help';actBar.append(note);
    }
   }
   if(chosen.status==='accepted'&&workspace.capabilities.approveBook){
    const withdrawBtn=el('button','Withdraw book coverage');withdrawBtn.type='button';withdrawBtn.className='secondary';withdrawBtn.dataset.crudeCostOp='withdraw_book';
    withdrawBtn.onclick=()=>openEditor('withdraw_book');
    actBar.append(withdrawBtn);
   }
   if(actBar.childElementCount)detailBox.append(actBar);

   detailBox.append(auditDetails('Audit & technical details',[
    ['Coverage ID',chosen.coverageId],
    ['Accounting book ID',chosen.accountingBookId],
    ['Trading book ID',chosen.tradingBookId],
    ['Profile identifier',chosen.profile],
    ['Proposer actor ID',chosen.proposerActorId],
    ...(chosen.acceptance?[['Approver actor ID',chosen.acceptance.actorId] as const]:[]),
   ]));
   card.append(detailBox);
  }
  coveragesHost.append(card);
 }

 function renderAdjustmentDetail(host:HTMLElement,adj:CostFreightAdjustmentView,currency:string,dispatchesById:Map<string,CostDispatchReference>){
  const box=el('div');box.className='crude-cost-subdetail';box.dataset.crudeCosts='adjustment-detail';
  const title=adj.claimKey?`Freight adjustment bridge · ${adj.claimKey}`:'Freight adjustment bridge';
  box.append(el('h5',title));
  const dl=el('dl');dl.className='summary-grid';
  const kv=(k:string,v:string)=>{dl.append(el('dt',k),el('dd',v));};
  if(adj.cause)kv('Revision cause',freightRevisionCauseLabel(adj.cause));
  if(adj.documentKey)kv('Document & line',`${adj.documentKey} rev ${adj.documentRevision??'—'} · line ${adj.lineKey??'—'}`);
  if(adj.documentDate)kv('Document date',displayPaymentDate(adj.documentDate));
  kv('Previous claim total',formatMoneyDisplay(adj.previousAmount,currency));
  kv('Replacement claim total',formatMoneyDisplay(adj.amount,currency));
  kv('Total freight change',formatSignedMoneyDisplay(adj.total,currency));
  if(adj.dispatchedDelta!==undefined)kv('Dispatched sales cost change',formatSignedMoneyDisplay(adj.dispatchedDelta,currency));
  kv('Owned stock cost change',`${formatMoneyDisplay(adj.previousRemainingCost,currency)} → ${formatMoneyDisplay(adj.remainingCost,currency)} (${formatSignedMoneyDisplay(adj.remainingCostDelta,currency)})`);
  if(adj.reason)kv('Reason',adj.reason);
  if(adj.effectiveAt)kv('Effective',displayExactInstant(adj.effectiveAt,o.zone()));
  box.append(dl);
  if(adj.dispatches?.length){
   renderGrid(box,'crude-cost-adjustment-dispatches',
    ['Ordinal','Dispatch','Sale trade','Previous cost','Replacement cost','Cost change'],
    adj.dispatches.map(d=>{
     const ref=dispatchesById.get(d.dispatchId);
     return [
      String(d.ordinal),
      ref?.businessKey??`Dispatch #${d.ordinal}`,
      ref?.saleTradeReference??`Sale rev ${d.saleRevision}`,
      formatMoneyDisplay(d.previousCost,currency),
      formatMoneyDisplay(d.cost,currency),
      formatSignedMoneyDisplay(d.delta,currency),
     ];
    }),[0,3,4,5]);
  }
  host.append(box);
 }

 function drawParcelSection(){
  parcelHost.replaceChildren();actionsHost.replaceChildren();actionsHost.hidden=true;
  if(!workspace||!selectedParcelId||!workspace.parcel)return;
  const pv=workspace.parcel;
  const card=el('div');card.className='card';
  card.append(el('h3','Operational landed costs & statements'));
  const scopeNote=el('p','Scope covers goods acquisition plus selected inbound freight only. Port charges, taxes, storage, financing and financial-accounting postings remain outside operational cost statements.');
  scopeNote.className='field-help';card.append(scopeNote);

  if(!pv.enrolled){
   const c=pv.enrollmentCandidate;
   const dl=el('dl');dl.className='summary-grid';
   dl.append(el('dt','Cost enrollment'),el('dd','Not enrolled'));
   if(c.receiptKey)dl.append(el('dt','Fulfilled owned receipt'),el('dd',`${c.receiptKey} (${c.quantity} ${c.unitSymbol??''})`));
   if(c.purchaseTradeReference)dl.append(el('dt','Purchase trade'),el('dd',c.purchaseTradeReference));
   if(c.tradingBookName)dl.append(el('dt','Trading book'),el('dd',c.tradingBookName));
   if(c.reason)dl.append(el('dt','Enrollment prerequisite'),el('dd',c.reason));
   card.append(dl);
   parcelHost.append(card);
   if(working()&&workspace.capabilities.enroll&&c.eligible&&(c.matchingCoverageIds?.length??0)>0){
    actionsHost.hidden=false;
    const enrollBtn=el('button','Enroll parcel for costing');enrollBtn.type='button';enrollBtn.dataset.crudeCostOp='enroll';
    enrollBtn.onclick=()=>openEditor('enroll');
    actionsHost.append(enrollBtn);
   }
   return;
  }

  const cur=pv.currencyDisplayCode,u=pv.unitSymbol;
  const a=assessment?.assessment,inp=assessment?.input;
  const dispatchesById=dispatchLookup(),suppliersByKey=supplierLookup();
  const dl=el('dl');dl.className='summary-grid';
  const kv=(k:string,v:string)=>{dl.append(el('dt',k),el('dd',v));};
  kv('Cost enrollment',`Enrolled · ${pv.tradingBookName} (${pv.receiptKey})`);
  kv('Purchase trade',pv.purchaseTradeReference);
  kv('Received quantity (Q)',`${pv.receiptQuantity} ${u}`);
  kv('Dispatched quantity (D)',`${pv.dispatchedQuantity} ${u}`);
  kv('Reserved (undispatched)',inp?`${inp.reservedQuantity} ${u}`:'—');
  kv('Owned remaining (Q − D)',a?`${a.ownedQuantity} ${u}`:'—');
  kv('Available remaining (Q − D − R)',a?`${a.availableQuantity} ${u}`:'—');
  if(inp&&a){
   const completeness=a.complete?(assessment!.current?'Complete · Current':'Complete · Update pending'):'Incomplete';
   kv('Landed-cost status',completeness);
   kv('Acquisition evidence',acquisitionStatusLabel(inp.acquisitionStatus));
   kv('Inbound freight coverage',freightCoverageLabel(inp.freightCoverage));
   kv('Total landed cost',a.complete?formatMoneyDisplay(a.total,cur):'Incomplete — aggregate unavailable');
   kv('Remaining owned stock cost',a.complete?formatMoneyDisplay(a.remainingCost,cur):'Incomplete');
  }
  card.append(dl);

  if(inp?.withdrawalId){
   const withdrawn=el('p','Accounting book coverage for this parcel is withdrawn. Adoption, freight revision and determination actions are closed; retaining a statement for an existing accepted determination remains available.');
   withdrawn.className='field-help';withdrawn.dataset.crudeCosts='withdrawn-coverage-note';
   card.append(withdrawn);
  }
  if(assessment&&!assessment.current){
   const notice=el('p',a?.complete?'Native movement or source evidence changed after the last accepted determination. Preview and record a fresh cost determination before retaining a new statement.':'Landed cost is incomplete until all required sources are explicitly adopted.');
   notice.className='field-help';notice.dataset.crudeCosts='pending-assessment-note';
   card.append(notice);
  }
  if(a&&!a.complete&&a.reasons.length){
   const ul=el('ul');ul.className='field-help';ul.dataset.crudeCosts='incomplete-reasons';
   for(const r of a.reasons)ul.append(el('li',incompleteReasonLabel(r)));
   card.append(ul);
  }
  if(inp){
   card.append(auditDetails('Audit & technical details',[
    ['Enrollment ID',pv.enrollmentId],
    ['Accounting book ID',pv.accountingBookId],
    ['Coverage ID',pv.coverageId],
    ['Receipt ID',pv.receiptId],
    ['Current determination head',assessment?.headId??'None recorded'],
    ['Source manifest digest (SHA-256)',assessment?.sourceVersion??inp.sourceVersion],
    ['Implementation profile',inp.implementation],
    ['Rounding policy','Cumulative minor-unit ties to even'],
   ]));
  }
  parcelHost.append(card);

  // Components & Freight Claims table
  if(inp&&a){
   const compCard=el('div');compCard.className='card';
   compCard.append(el('h4','Cost components & inbound freight claims'));
   const claimById=new Map(assessment!.freightClaims.map(c=>[c.claimId,c]));
   const allocById=new Map(a.components.map(c=>[c.componentId,c]));
   const compRows=inp.components.map(comp=>{
    const claim=claimById.get(comp.componentId);
    const alloc=allocById.get(comp.componentId);
    const ref=comp.kind==='acquisition'
     ?`${pv.receiptKey} · ${pv.purchaseTradeReference}`
     :`${claim?.claimKey??'Inbound freight'} · ${claim?suppliersByKey.get(`${claim.supplierId}:${claim.supplierRevision}`)??'Service vendor':''}`;
    const doc=comp.kind==='acquisition'
     ?acquisitionStatusLabel(inp.acquisitionStatus)
     :claim?`${claim.documentKey} rev ${claim.documentRevision} · line ${claim.lineKey}`:'—';
    const windowText=comp.kind==='acquisition'
     ?displayExactInstant(pv.enrolledAt,o.zone())
     :claim?`${displayExactInstant(claim.serviceFrom,o.zone())} – ${displayExactInstant(claim.serviceTo,o.zone())}${claim.documentDate?` · doc ${displayPaymentDate(claim.documentDate)}`:''}`:'—';
    return [
     costComponentKindLabel(comp.kind),
     ref,
     costComponentStateLabel(comp.state)+(claim?` (rev ${claim.revision})`:''),
     doc,
     windowText,
     formatMoneyDisplay(comp.amount,cur),
     formatMoneyDisplay(alloc?.remainingCost,cur),
    ];
   });
   renderGrid(compCard,'crude-cost-components',
    ['Component','Reference / Supplier','Evidence state','Document & line','Service window / date','Total amount','Remaining stock cost'],
    compRows,[5,6],{
     rowKeys:inp.components.map(c=>c.componentId),
     onRowOpen:idx=>{
      const comp=inp.components[idx];
      if(comp?.kind==='freight'){selectedClaimId=comp.componentId;drawParcelSection();sync();return true;}
      return false;
     },
    });
   parcelHost.append(compCard);

   // Dispatch cost allocations table
   const dispCard=el('div');dispCard.className='card';
   dispCard.append(el('h4','Dispatched sale cost allocations'));
   if(a.dispatches.length){
    const dispRows=a.dispatches.map(d=>{
     const ref=dispatchesById.get(d.dispatchId);
     const man=inp.dispatches.find(x=>x.dispatchId===d.dispatchId);
     return [
      String(d.ordinal),
      ref?.businessKey??`Dispatch #${d.ordinal}`,
      ref?.saleTradeReference??`Sale rev ${d.saleRevision}`,
      ref?displayExactInstant(ref.effectiveAt,o.zone()):'—',
      `${man?.quantity??ref?.quantity??'—'} ${u}`,
      d.cost!==null?formatMoneyDisplay(d.cost,cur):'Incomplete',
     ];
    });
    renderGrid(dispCard,'crude-cost-dispatches',
     ['Ordinal','Dispatch reference','Sale trade','Effective ('+o.zone()+')','Quantity','Allocated landed cost'],
     dispRows,[0,4,5]);
   }else{
    dispCard.append(el('p','No title-transferred dispatches recorded for this enrolled receipt yet.'));
   }
   parcelHost.append(dispCard);
  }

  // Freight adjustment bridge history
  if(pv.freightAdjustments.length){
   const adjCard=el('div');adjCard.className='card';
   adjCard.append(el('h4','Late freight revision & adjustment bridges'));
   if(pv.freightAdjustmentsHasMore){
    const note=el('p',`Showing the latest ${pv.freightAdjustments.length} of ${pv.freightAdjustmentsTotal} freight adjustment bridges.`);
    note.className='field-help';adjCard.append(note);
   }
   const adjRows=pv.freightAdjustments.map(adj=>[
    adj.claimKey??'Inbound freight',
    freightRevisionCauseLabel(adj.cause),
    adj.documentKey?`${adj.documentKey} rev ${adj.documentRevision??'1'} · line ${adj.lineKey??'1'}`:'—',
    adj.documentDate?displayPaymentDate(adj.documentDate):'—',
    formatMoneyDisplay(adj.previousAmount,cur),
    formatMoneyDisplay(adj.amount,cur),
    formatSignedMoneyDisplay(adj.total,cur),
    formatSignedMoneyDisplay(adj.remainingCostDelta,cur),
    adj.effectiveAt?displayExactInstant(adj.effectiveAt,o.zone()):'—',
   ]);
   renderGrid(adjCard,'crude-cost-adjustments',
    ['Claim','Cause','Document & line','Document date','Previous total','Replacement total','Total change','Stock change','Effective ('+o.zone()+')'],
    adjRows,[4,5,6,7],{
     rowKeys:pv.freightAdjustments.map((x,i)=>x.determinationId??x.adjustmentId??String(i)),
     onRowOpen:idx=>{
      selectedAdjustmentIdx=idx;drawParcelSection();sync();return true;
     },
    });
   const activeAdj=pv.freightAdjustments[selectedAdjustmentIdx>=0&&selectedAdjustmentIdx<pv.freightAdjustments.length?selectedAdjustmentIdx:pv.freightAdjustments.length-1];
   if(activeAdj){
    const detailed=assessment?.accepted?.freightAdjustment&&assessment.accepted.determinationId===activeAdj.determinationId
     ?{...activeAdj,dispatches:assessment.accepted.freightAdjustment.dispatches}
     :activeAdj;
    renderAdjustmentDetail(adjCard,detailed,cur,dispatchesById);
   }
   parcelHost.append(adjCard);
  }

  // Retained immutable statements table
  const stmtCard=el('div');stmtCard.className='card';
  stmtCard.append(el('h4','Retained immutable cost statements'));
  if(pv.statements.length){
   const totalStatements=pv.statementsTotal??pv.statements.length;
   if(pv.statementsHasMore){
    const note=el('p',`Showing the latest ${pv.statements.length} of ${totalStatements} retained cost statements.`);
    note.className='field-help';stmtCard.append(note);
   }
   const stmtRows=pv.statements.map((s,idx)=>[
    `Statement #${totalStatements-idx}`,
    `Rev ${s.determinationRevision}${s.hasFreightAdjustment?' (includes adjustment)':''}`,
    s.complete?'Complete':'Incomplete',
    s.complete?formatMoneyDisplay(s.total,cur):'Incomplete',
    s.complete?formatMoneyDisplay(s.remainingCost,cur):'Incomplete',
    displayExactInstant(s.effectiveAt,o.zone()),
    s.statementKnownAt?displayExactInstant(s.statementKnownAt,o.zone()):'—',
    s.evidence,
   ]);
   renderGrid(stmtCard,'crude-cost-statements',
    ['Statement','Determination','Status','Total landed cost','Remaining stock cost','Effective ('+o.zone()+')','Retained ('+o.zone()+')','Evidence'],
    stmtRows,[3,4],{
     rowKeys:pv.statements.map(s=>s.statementId),
     onRowOpen:idx=>{
      const row=pv.statements[idx];if(!row)return false;
      void o.act(()=>loadStatement(row.statementId));return true;
     },
    });
  }else{
   stmtCard.append(el('p','No cost statements retained for this parcel yet.'));
  }
  parcelHost.append(stmtCard);

  if(working()&&workspace.capabilities.recordCosts&&inp){
   const addOp=(kind:string,label:string,secondary=true)=>{
    const btn=el('button',label);btn.type='button';if(secondary)btn.className='secondary';btn.dataset.crudeCostOp=kind;
    btn.onclick=()=>openEditor(kind);actionsHost.append(btn);
   };
   if(!inp.withdrawalId){
    const acqLabel=inp.acquisitionStatus==='invoice_void'?'Repair acquisition evidence':inp.acquisitionStatus==='invoice_confirmation_pending'?'Confirm acquisition invoice':'Adopt acquisition cost';
    addOp('adopt_acquisition',acqLabel,false);
    if(inp.freightCoverage==='unselected')addOp('adopt_freight','Adopt inbound freight coverage',false);
    if(assessment&&assessment.freightClaims.length>0)addOp('revise_freight','Revise inbound freight claim',false);
    if(!assessment?.current||!assessment?.headId)addOp('record_determination','Record cost determination');
   }
   if(assessment?.accepted?.determinationId)addOp('retain_statement','Retain immutable statement');
   actionsHost.hidden=actionsHost.childElementCount===0;
  }
 }

 function drawStatementDetail(){
  statementHost.replaceChildren();
  if(!inspectedStatement||!workspace?.parcel?.enrolled)return;
  const s=inspectedStatement,pv=workspace.parcel,cur=pv.currencyDisplayCode,u=pv.unitSymbol;
  const summaryIdx=pv.statements.findIndex(x=>x.statementId===s.statementId);
  if(summaryIdx<0){
   selectedStatementId='';inspectedStatement=undefined;
   return;
  }
  const dispatchesById=dispatchLookup();
  const card=el('div');card.className='card';card.dataset.crudeCosts='retained-statement';
  const heading=el('div');heading.className='card-heading';
  const totalStatements=pv.statementsTotal??pv.statements.length;
  const label=`Retained statement #${totalStatements-summaryIdx}`;
  heading.append(el('h4',label));
  const closeBtn=el('button','Close statement');closeBtn.type='button';closeBtn.className='secondary';
  closeBtn.onclick=()=>{selectedStatementId='';inspectedStatement=undefined;drawStatementDetail();};
  heading.append(closeBtn);card.append(heading);

  const dl=el('dl');dl.className='summary-grid';
  const kv=(k:string,v:string)=>{dl.append(el('dt',k),el('dd',v));};
  kv('Status',s.assessment.complete?'Complete':'Incomplete');
  kv('Received / Owned / Available',`${s.input.receiptQuantity} / ${s.assessment.ownedQuantity} / ${s.assessment.availableQuantity} ${u}`);
  kv('Reserved (undispatched)',`${s.input.reservedQuantity} ${u}`);
  kv('Total landed cost',s.assessment.complete?formatMoneyDisplay(s.assessment.total,cur):'Incomplete');
  kv('Remaining owned stock cost',s.assessment.complete?formatMoneyDisplay(s.assessment.remainingCost,cur):'Incomplete');
  kv('Effective instant',displayExactInstant(s.effectiveAt,o.zone()));
  kv('Certified source cutoff',displayExactInstant(s.sourceKnownAt,o.zone()));
  if(s.acceptedKnownAt)kv('Determination accepted',displayExactInstant(s.acceptedKnownAt,o.zone()));
  if(s.statementKnownAt)kv('Statement retained',displayExactInstant(s.statementKnownAt,o.zone()));
  card.append(dl);

  if(s.assessment.dispatches.length){
   renderGrid(card,'crude-cost-statement-dispatches',
    ['Ordinal','Dispatch','Sale trade','Quantity','Allocated cost'],
    s.assessment.dispatches.map(d=>{
     const ref=dispatchesById.get(d.dispatchId);
     const man=s.input.dispatches.find(x=>x.dispatchId===d.dispatchId);
     return [String(d.ordinal),ref?.businessKey??`Dispatch #${d.ordinal}`,ref?.saleTradeReference??`Sale rev ${d.saleRevision}`,`${man?.quantity??'—'} ${u}`,d.cost!==null?formatMoneyDisplay(d.cost,cur):'Incomplete'];
    }),[0,3,4]);
  }
  if(s.freightAdjustment){
   card.append(el('h5','Statement determination freight adjustment bridge'));
   renderAdjustmentDetail(card,s.freightAdjustment,cur,dispatchesById);
  }
  const earlierAdjustments=s.freightAdjustments.filter(adj=>!s.freightAdjustment||adj.determinationId!==s.freightAdjustment.determinationId);
  if(earlierAdjustments.length){
   card.append(el('h5','Prior cumulative freight adjustment bridges on this statement'));
   for(const adj of earlierAdjustments)renderAdjustmentDetail(card,adj,cur,dispatchesById);
  }
  card.append(auditDetails('Audit & technical details',[
   ['Statement ID',s.statementId],
   ['Determination ID',s.determinationId],
   ['Source manifest digest (SHA-256)',s.input.sourceVersion],
   ['Implementation profile',s.input.implementation],
  ]));
  statementHost.append(card);
 }

 function openEditor(kind:string){
  if(!editorAllowed(kind)){
   get('message').textContent='Return to writable working data with the required cost capability to record this operation.';
   return;
  }
  if(dirty&&activeEditorKind&&activeEditorKind!==kind&&!confirm('Discard unsaved parcel cost inputs?'))return;
  clearEditor();activeEditorKind=kind;editorForm.hidden=false;

  if(kind==='propose_book'&&workspace){
   editorForm.append(el('h4','Propose accounting book coverage'));
   const effZ=attachEffectivePicker(editorForm);
   const entSel=selectControl(workspace.choices.legalEntities.map(e=>[`${e.id}|${e.revision}`,`${e.name} (rev ${e.revision})`]),'','Choose legal entity…');
   entSel.dataset.crudeCostField='legalEntity';
   const bookSel=selectControl(workspace.choices.tradingBooks.map(b=>[b.id,b.name]),'','Choose trading book…');
   bookSel.dataset.crudeCostField='tradingBook';
   const curSel=selectControl(workspace.choices.currencies.map(c=>[`${c.catalogId}|${c.revisionId}|${c.code}`,`${c.displayCode} · ${c.name} (${c.minorUnits} minor units)`]),'','Choose currency…');
   curSel.dataset.crudeCostField='currency';
   const qtySel=selectControl(workspace.choices.quantitySpecifications.map(q=>[`${q.catalogId}|${q.revisionId}|${q.code}`,`${q.unitSymbol} · ${q.label}`]),'','Choose quantity specification…');
   qtySel.dataset.crudeCostField='quantitySpec';
   const profSel=selectControl([[crudeParcelCostProfile,costProfileLabel(crudeParcelCostProfile)]],'','Choose cost allocation profile…');
   profSel.dataset.crudeCostField='profile';
   const evIn=textInput('','Accounting policy governance reference');evIn.dataset.crudeCostField='evidence';
   editorForm.append(
    fieldWrap('Legal entity',entSel),
    fieldWrap('Trading book',bookSel),
    fieldWrap('Functional currency',curSel),
    fieldWrap('60°F standard volume basis',qtySel),
    fieldWrap('Cost allocation profile',profSel),
    fieldWrap('Evidence',evIn),
   );
   const bookId=crypto.randomUUID();
   buildActiveCommand=async()=>{
    const [leId,leRev]=entSel.value.split('|');
    const [curCat,curRev,curCode]=curSel.value.split('|');
    const [qtyCat,qtyRev,qtyCode]=qtySel.value.split('|');
    if(!leId||!bookSel.value||!curCat||!qtyCat||!profSel.value)throw Error('Choose legal entity, trading book, currency, quantity basis and cost profile.');
    return {
     effectiveAt:await effZ.instant(),
     command:buildProposeBookCommand({
      bookId,legalEntityId:leId,legalEntityRevision:Number(leRev),tradingBookId:bookSel.value,
      currencyCatalogId:curCat,currencyRevisionId:curRev,currencyCode:curCode,
      quantityCatalogId:qtyCat,quantityRevisionId:qtyRev,quantityCode:qtyCode,
      profile:profSel.value,evidence:evIn.value,
     }),
    };
   };
   appendFormFooter(editorForm,'Preview book coverage proposal');
  }else if((kind==='accept_book'||kind==='withdraw_book')&&workspace){
   const cov=workspace.coverages.find(c=>c.coverageId===selectedCoverageId);
   if(!cov){clearEditor();return;}
   editorForm.append(el('h4',kind==='accept_book'?`Accept coverage · ${cov.legalEntityName} / ${cov.tradingBookName}`:`Withdraw coverage · ${cov.legalEntityName} / ${cov.tradingBookName}`));
   const effZ=attachEffectivePicker(editorForm);
   const evIn=textInput('',kind==='accept_book'?'Independent approval reference':'Withdrawal governance reason');evIn.dataset.crudeCostField='evidence';
   editorForm.append(fieldWrap('Evidence',evIn));
   buildActiveCommand=async()=>({
    effectiveAt:await effZ.instant(),
    command:kind==='accept_book'?buildAcceptBookCommand(cov.coverageId,evIn.value):buildWithdrawBookCommand(cov.coverageId,evIn.value),
   });
   appendFormFooter(editorForm,kind==='accept_book'?'Preview coverage acceptance':'Preview coverage withdrawal');
  }else if(kind==='enroll'&&workspace?.parcel&&!workspace.parcel.enrolled){
   const c=workspace.parcel.enrollmentCandidate;
   const covChoices=workspace.coverages.filter(x=>c.matchingCoverageIds?.includes(x.coverageId)).map(x=>[x.coverageId,`${x.legalEntityName} · ${x.tradingBookName} · ${x.currencyDisplayCode} (${x.unitSymbol})`] as const);
   editorForm.append(el('h4',`Enroll receipt ${c.receiptKey??''} for operational landed costs`));
   const effZ=attachEffectivePicker(editorForm);
   const covSel=selectControl(covChoices,'','Choose accepted book coverage…');covSel.dataset.crudeCostField='coverageId';
   const evIn=textInput('','Cost scope enrollment reference');evIn.dataset.crudeCostField='evidence';
   editorForm.append(fieldWrap('Accepted accounting book coverage',covSel),fieldWrap('Evidence',evIn));
   buildActiveCommand=async()=>({
    effectiveAt:await effZ.instant(),
    command:buildEnrollCommand({
     coverageId:covSel.value,parcelId:selectedParcelId,receiptId:c.receiptId!,planId:c.planId!,
     supplyOrdinal:c.supplyOrdinal!,expectedStateVersion:workspace!.parcel!.stateVersion,evidence:evIn.value,
    }),
   });
   appendFormFooter(editorForm,'Preview parcel enrollment');
  }else if(kind==='adopt_acquisition'&&workspace?.parcel?.enrolled&&assessment){
   const pv=workspace.parcel,inp=assessment.input;
   editorForm.append(el('h4',inp.acquisitionStatus==='invoice_void'?'Repair acquisition cost evidence':'Adopt acquisition cost evidence'));
   const effZ=attachEffectivePicker(editorForm);
   const srcSel=selectControl(acquisitionSourceChoices,'','Choose evidence source…');srcSel.dataset.crudeCostField='sourceKind';
   const invOpts=pv.activeInvoices.map(i=>[i.invoiceId,`${i.businessKey} · ${i.amount} ${i.currencyDisplayCode??i.currencyCode.toUpperCase()} · due ${displayPaymentDate(i.dueDate)}`] as const);
   const invSel=selectControl(invOpts,'','Choose active purchase invoice…');invSel.dataset.crudeCostField='invoiceId';
   const invWrap=fieldWrap('Active purchase invoice',invSel);
   const syncSrc=()=>{invWrap.hidden=srcSel.value!=='invoice';};
   srcSel.onchange=()=>{syncSrc();invalidatePreview();};
   syncSrc();
   const evIn=textInput('','Goods-only acquisition evidence reference');evIn.dataset.crudeCostField='evidence';
   editorForm.append(fieldWrap('Acquisition source',srcSel),invWrap,fieldWrap('Evidence',evIn));
   buildActiveCommand=async()=>({
    effectiveAt:await effZ.instant(),
    command:buildAdoptAcquisitionCommand({
     parcelId:selectedParcelId,planId:inp.planId,expectedHeadId:assessment!.headId,sourceVersion:assessment!.sourceVersion,
     previousEvidenceId:inp.acquisitionEvidenceId,sourceKind:srcSel.value,invoiceId:srcSel.value==='invoice'?invSel.value:null,
     evidence:evIn.value,
    }),
   });
   appendFormFooter(editorForm,'Preview acquisition adoption');
  }else if(kind==='adopt_freight'&&workspace?.parcel?.enrolled&&assessment){
   const inp=assessment.input;
   editorForm.append(el('h4','Adopt inbound freight coverage'));
   const effZ=attachEffectivePicker(editorForm);
   const covSel=selectControl(freightCoverageChoices,'','Choose freight coverage election…');covSel.dataset.crudeCostField='coverage';
   const claimsHost=el('div');claimsHost.dataset.crudeCosts='freight-claims-rows';
   type ClaimRowRef={
    claimId:string;wrap:HTMLElement;claimKey:HTMLInputElement;supplier:HTMLSelectElement;serviceKey:HTMLInputElement;
    serviceFrom:ReturnType<typeof zonedInput>;serviceTo:ReturnType<typeof zonedInput>;state:HTMLSelectElement;
    amount:HTMLInputElement;documentKey:HTMLInputElement;documentRevision:HTMLInputElement;lineKey:HTMLInputElement;
    liabilityEvidence:HTMLInputElement;evidence:HTMLInputElement;
   };
   const claimRefs:ClaimRowRef[]=[];
   const supplierOpts=workspace.choices.suppliers.map(s=>[`${s.id}|${s.revision}`,`${s.name} (rev ${s.revision})`] as const);
   const addClaim=()=>{
    const box=el('fieldset');box.className='card';box.dataset.crudeCosts='freight-claim-row';
    box.append(el('legend',`Inbound freight claim #${claimRefs.length+1}`));
    const claimKey=textInput('','e.g. FREIGHT-LEG-01');claimKey.dataset.crudeCostClaim='claimKey';
    const supplier=selectControl(supplierOpts,'','Choose service vendor…');supplier.dataset.crudeCostClaim='supplier';
    const serviceKey=textInput('','e.g. VOYAGE-LEG-1');serviceKey.dataset.crudeCostClaim='serviceKey';
    const fromIn=el('input');fromIn.dataset.crudeCostClaim='serviceFrom';
    const toIn=el('input');toIn.dataset.crudeCostClaim='serviceTo';
    const state=selectControl(freightStateChoices,'','Choose Estimated or Actual…');state.dataset.crudeCostClaim='state';
    const amount=textInput('','Nonnegative total in '+(workspace!.parcel!.enrolled?workspace!.parcel!.currencyDisplayCode:''));amount.dataset.crudeCostClaim='amount';
    const documentKey=textInput('','Accrual or invoice number');documentKey.dataset.crudeCostClaim='documentKey';
    const documentRevision=textInput('','e.g. 1');documentRevision.dataset.crudeCostClaim='documentRevision';
    const lineKey=textInput('','e.g. 1');lineKey.dataset.crudeCostClaim='lineKey';
    const liabilityEvidence=textInput('','Evidence that owner separately bears this inbound freight');liabilityEvidence.dataset.crudeCostClaim='liabilityEvidence';
    const evidence=textInput('','Incurred service evidence reference');evidence.dataset.crudeCostClaim='evidence';
    const rmBtn=el('button','Remove claim');rmBtn.type='button';rmBtn.className='secondary';
    rmBtn.onclick=()=>{const i=claimRefs.findIndex(r=>r.wrap===box);if(i>=0){zonedControls.delete(claimRefs[i].serviceFrom);zonedControls.delete(claimRefs[i].serviceTo);claimRefs.splice(i,1);}box.remove();invalidatePreview();};
    box.append(
     fieldWrap('Claim reference',claimKey),fieldWrap('Service vendor (counterparty)',supplier),fieldWrap('Service leg reference',serviceKey),
     fieldWrap(zoneLabel('Service start',o.zone()),fromIn),fieldWrap(zoneLabel('Service end',o.zone()),toIn),
     fieldWrap('Evidence state',state),fieldWrap('Claim total amount',amount),
     fieldWrap('Document reference',documentKey),fieldWrap('Document revision',documentRevision),fieldWrap('Line key',lineKey),
     fieldWrap('Separate owner liability evidence',liabilityEvidence),fieldWrap('Service evidence',evidence),rmBtn,
    );
    claimsHost.append(box);
    const serviceFrom=attachZoned(fromIn);
    const serviceTo=attachZoned(toIn);
    claimRefs.push({claimId:crypto.randomUUID(),wrap:box,claimKey,supplier,serviceKey,serviceFrom,serviceTo,state,amount,documentKey,documentRevision,lineKey,liabilityEvidence,evidence});
   };
   const addClaimBtn=el('button','Add freight claim line');addClaimBtn.type='button';addClaimBtn.className='secondary';addClaimBtn.dataset.crudeCosts='add-claim';
   addClaimBtn.onclick=()=>{addClaim();invalidatePreview();};
   const syncCov=()=>{
    const selected=covSel.value==='selected_claims';
    claimsHost.hidden=!selected;addClaimBtn.hidden=!selected;
    if(selected&&!claimRefs.length)addClaim();
   };
   covSel.onchange=()=>{syncCov();invalidatePreview();};
   syncCov();
   const evIn=textInput('','Reviewed inbound freight coverage evidence');evIn.dataset.crudeCostField='evidence';
   editorForm.append(fieldWrap('Freight coverage election',covSel),claimsHost,addClaimBtn,fieldWrap('Coverage evidence',evIn));
   buildActiveCommand=async()=>{
    const claims=[];
    if(covSel.value==='selected_claims'){
     for(const r of claimRefs){
      const [sid,srev]=r.supplier.value.split('|');
      if(!sid)throw Error('Choose a service vendor for every freight claim line.');
      claims.push({
       claimId:r.claimId,claimKey:r.claimKey.value,supplierId:sid,supplierRevision:Number(srev),
       serviceKey:r.serviceKey.value,serviceFrom:await r.serviceFrom.instant(),serviceTo:await r.serviceTo.instant(),
       state:r.state.value,amount:r.amount.value,documentKey:r.documentKey.value,documentRevision:r.documentRevision.value,
       lineKey:r.lineKey.value,liabilityEvidence:r.liabilityEvidence.value,evidence:r.evidence.value,
      });
     }
    }
    return {
     effectiveAt:await effZ.instant(),
     command:buildAdoptFreightCommand({
      parcelId:selectedParcelId,planId:inp.planId,expectedHeadId:assessment!.headId,sourceVersion:assessment!.sourceVersion,
      coverage:covSel.value,currencyCatalogId:inp.currency.catalogId,currencyRevisionId:inp.currency.revisionId,currencyCode:inp.currency.code,
      claims,evidence:evIn.value,
     }),
    };
   };
   appendFormFooter(editorForm,'Preview freight adoption');
  }else if(kind==='revise_freight'&&workspace?.parcel?.enrolled&&assessment&&assessment.freightClaims.length){
   const inp=assessment.input,cur=workspace.parcel.currencyDisplayCode;
   editorForm.append(el('h4','Revise inbound freight claim'));
   const effZ=attachEffectivePicker(editorForm);
   const chosenClaim=selectedClaimId?assessment.freightClaims.find(c=>c.claimId===selectedClaimId):undefined;
   const claimSel=selectControl(assessment.freightClaims.map(c=>[c.claimId,`${c.claimKey} · ${costComponentStateLabel(c.state)} ${c.amount} ${cur} (rev ${c.revision})`]),chosenClaim?.claimId??'','Choose freight claim…');
   claimSel.dataset.crudeCostField='claimId';
   const priorDocHelp=el('p');priorDocHelp.className='field-help';priorDocHelp.dataset.crudeCosts='prior-claim-doc';
   const causeSel=el('select');causeSel.dataset.crudeCostField='cause';
   const amountIn=textInput('','Nonnegative replacement total in '+cur);amountIn.dataset.crudeCostField='amount';
   const docKeyIn=textInput('','Supplier invoice or accrual number');docKeyIn.dataset.crudeCostField='documentKey';
   const docRevIn=textInput('','e.g. 2');docRevIn.dataset.crudeCostField='documentRevision';
   const lineKeyIn=textInput('','e.g. 1');lineKeyIn.dataset.crudeCostField='lineKey';
   const docDateIn=textInput('','','date');docDateIn.dataset.crudeCostField='documentDate';
   const docDateWrap=fieldWrap('Invoice / document calendar date (YYYY-MM-DD)',docDateIn,'Required for actualization or actual correction; date-only without timezone conversion.');
   const reasonIn=textInput('','Documentary reason for replacement total');reasonIn.dataset.crudeCostField='reason';
   const evIn=textInput('','Reviewed supplier invoice or estimate revision evidence');evIn.dataset.crudeCostField='evidence';

   const syncCauseOptions=()=>{
    const active=assessment!.freightClaims.find(c=>c.claimId===claimSel.value);
    const allowed=active?allowedRevisionCausesForState(active.state):[];
    const prev=causeSel.value;
    causeSel.replaceChildren(new Option('Choose revision cause…',''),...allowed.map(([code,label])=>new Option(label,code)));
    if(allowed.some(([code])=>code===prev))causeSel.value=prev;
    priorDocHelp.textContent=active
     ?`Current claim document: ${active.documentKey} rev ${active.documentRevision} · line ${active.lineKey}. Enter the replacement document reference, revision and line explicitly.`
     :'Choose a claim to inspect its current document reference and allowed revision causes.';
    syncDateVisibility();
   };
   const syncDateVisibility=()=>{
    const needsDate=causeSel.value==='actualization'||causeSel.value==='actual_correction';
    docDateWrap.hidden=!needsDate;
    if(!needsDate)docDateIn.value='';
   };
   claimSel.onchange=()=>{
    docKeyIn.value='';docRevIn.value='';lineKeyIn.value='';
    syncCauseOptions();invalidatePreview();
   };
   causeSel.onchange=()=>{syncDateVisibility();invalidatePreview();};
   syncCauseOptions();

   editorForm.append(
    fieldWrap('Freight claim to revise',claimSel),
    priorDocHelp,
    fieldWrap('Revision cause',causeSel),
    fieldWrap(`Replacement freight total (${cur})`,amountIn,'Replaces the claim total; predecessor and replacement are both evaluated on the current dispatch manifest.'),
    fieldWrap('Document reference',docKeyIn),
    fieldWrap('Document revision',docRevIn),
    fieldWrap('Line key',lineKeyIn),
    docDateWrap,
    fieldWrap('Reason',reasonIn),
    fieldWrap('Evidence',evIn),
   );
   buildActiveCommand=async()=>{
    const active=assessment!.freightClaims.find(c=>c.claimId===claimSel.value);
    if(!active)throw Error('Choose an existing freight claim to revise.');
    if(!assessment!.headId)throw Error('Record an initial cost determination before revising freight.');
    const targetState=revisionTargetStateForCause(causeSel.value);
    return {
     effectiveAt:await effZ.instant(),
     command:buildReviseFreightCommand({
      parcelId:selectedParcelId,planId:inp.planId,expectedHeadId:assessment!.headId,sourceVersion:assessment!.sourceVersion,
      claimId:active.claimId,previousRevisionId:active.revisionId,
      currencyCatalogId:inp.currency.catalogId,currencyRevisionId:inp.currency.revisionId,currencyCode:inp.currency.code,
      cause:causeSel.value,amount:amountIn.value,reason:reasonIn.value,
      documentKey:docKeyIn.value,documentRevision:docRevIn.value,lineKey:lineKeyIn.value,
      documentDate:targetState==='actual'?docDateIn.value:null,evidence:evIn.value,
     }),
    };
   };
   appendFormFooter(editorForm,'Preview freight revision & adjustment bridge');
  }else if(kind==='record_determination'&&workspace?.parcel?.enrolled&&assessment){
   const inp=assessment.input;
   editorForm.append(el('h4','Record cost determination for current movement and sources'));
   const effZ=attachEffectivePicker(editorForm);
   const evIn=textInput('','Determination review reference');evIn.dataset.crudeCostField='evidence';
   editorForm.append(fieldWrap('Evidence',evIn));
   buildActiveCommand=async()=>({
    effectiveAt:await effZ.instant(),
    command:buildRecordDeterminationCommand({
     parcelId:selectedParcelId,planId:inp.planId,expectedHeadId:assessment!.headId,sourceVersion:assessment!.sourceVersion,evidence:evIn.value,
    }),
   });
   appendFormFooter(editorForm,'Preview cost determination');
  }else if(kind==='retain_statement'&&workspace?.parcel?.enrolled&&assessment?.accepted?.determinationId){
   const detId=assessment.accepted.determinationId;
   editorForm.append(el('h4','Retain immutable operational cost statement'));
   const effZ=attachEffectivePicker(editorForm);
   const evIn=textInput('','Statement retention purpose / review reference');evIn.dataset.crudeCostField='evidence';
   editorForm.append(fieldWrap('Evidence',evIn));
   buildActiveCommand=async()=>({
    effectiveAt:await effZ.instant(),
    command:buildRetainStatementCommand({parcelId:selectedParcelId,determinationId:detId,evidence:evIn.value}),
   });
   appendFormFooter(editorForm,'Preview retained statement');
  }
  editorForm.oninput=()=>invalidatePreview();
  editorForm.onchange=()=>invalidatePreview();
  sync();
 }

 function drawAssessmentPreview(card:HTMLElement,body:CostAssessmentBody,currency:string,unit:string){
  const dl=el('dl');dl.className='summary-grid';
  dl.append(
   el('dt','Result completeness'),el('dd',body.complete?'Complete':'Incomplete'),
   el('dt','Owned / Available remaining'),el('dd',`${body.ownedQuantity} / ${body.availableQuantity} ${unit}`),
   el('dt','Total landed cost'),el('dd',body.complete?formatMoneyDisplay(body.total,currency):'Incomplete'),
   el('dt','Remaining owned stock cost'),el('dd',body.complete?formatMoneyDisplay(body.remainingCost,currency):'Incomplete'),
  );
  card.append(dl);
  if(body.dispatches.length){
   const byId=dispatchLookup();
   renderGrid(card,'crude-cost-preview-dispatches',
    ['Ordinal','Dispatch','Sale trade','Allocated cost'],
    body.dispatches.map(d=>{
     const ref=byId.get(d.dispatchId);
     return [String(d.ordinal),ref?.businessKey??`Dispatch #${d.ordinal}`,ref?.saleTradeReference??`Sale rev ${d.saleRevision}`,d.cost!==null?formatMoneyDisplay(d.cost,currency):'Incomplete'];
    }),[0,3]);
  }
 }

 function drawPreview(kind:string,res:CostPreviewResponse){
  previewHost.replaceChildren();
  const card=el('div');card.className='card';card.dataset.crudeCosts='preview-card';
  card.append(el('h4',`Reviewed preview · ${costCommandLabel(kind)}`));
  const cur=workspace?.parcel?.enrolled?workspace.parcel.currencyDisplayCode:'';
  const unit=workspace?.parcel?.enrolled?workspace.parcel.unitSymbol:'';
  if(res.assessment)drawAssessmentPreview(card,res.assessment,cur,unit);
  if(res.freightAdjustment)renderAdjustmentDetail(card,res.freightAdjustment,cur,dispatchLookup());
  if(!res.assessment&&!res.freightAdjustment){
   const note=el('p','Backend validation passed for this operation. Confirm to record the immutable fact.');
   note.className='field-help';card.append(note);
  }
  const btn=el('button',`Record ${costCommandLabel(kind).toLowerCase()}`);btn.type='button';btn.dataset.crudeCosts='record';
  btn.onclick=()=>void o.act(recordReviewed);
  card.append(btn);previewHost.append(card);sync();
 }

 async function previewActive(){
  if(!buildActiveCommand||!workspace)return;
  const myEditor=editorEpoch,myGen=generation,myStamp=stamp();
  const {effectiveAt,command}=await buildActiveCommand();
  if(myEditor!==editorEpoch||myGen!==generation||myStamp!==stamp())return;
  const kind=String(command.kind);
  const operationId=crypto.randomUUID();
  const body={context:o.context(),ownerId:workspace.ownerId,operationId,effectiveAt,command};
  get('message').textContent='Reviewing operational cost command with backend…';
  const res=await o.api<CostPreviewResponse>('crude/parcels/cost-scope/preview',body);
  if(myEditor!==editorEpoch||myGen!==generation||myStamp!==stamp())return;
  reviewed={kind,body,preview:res,operationId};
  get('message').textContent='Preview complete. Review backend totals and confirm to record.';
  drawPreview(kind,res);
 }

 async function recordReviewed(){
  if(!reviewed)return;
  const req:RequestCommand={
   path:'crude/parcels/cost-scope/record',
   operationId:reviewed.operationId,
   body:reviewed.body,
   label:costCommandLabel(reviewed.kind),
  };
  await sendWrite(req);
 }

 async function sendWrite(req:RequestCommand){
  checkedAbsent=undefined;
  const previouslyUncertain=pending.command===req?pending.sending():false;
  pending.command={...req,uncertain:true};retain();sync();
  get('message').textContent=`Recording ${req.label??'operational cost operation'}…`;
  try{
   const res=await o.api<CostPreviewResponse>(req.path,req.body);
   pending.clear();retain();clearEditor();
   get('message').textContent=`${req.label??'Operational cost operation'} recorded.`;
   if(typeof res.statementId==='string')selectedStatementId=res.statementId;
   if(typeof res.coverageId==='string')selectedCoverageId=res.coverageId;
   const hasDate=(()=>{try{return !!o.context().effectiveOn;}catch{return false;}})();
   if(hasDate){
    await load(selectedParcelId||undefined);
    if(selectedStatementId&&selectedParcelId)await loadStatement(selectedStatementId);
    await o.onRecorded?.();
   }
  }catch(error){
   const code=(error as {code?:string})?.code;
   pending.failed(code,previouslyUncertain);retain();
   if(pending.command){
    get('message').textContent=previouslyUncertain
     ?`${errorText(error)} Original cost request remains pinned until its status is checked or dismissed.`
     :'Operational cost outcome is unconfirmed. Check original request status or retry with the same request identity.';
   }else{
    reviewed=undefined;previewHost.replaceChildren();
    get('message').textContent=errorText(error);
   }
   sync();
  }
 }

 async function checkPendingStatus(){
  if(!pending.command)return;
  const savedBody=pending.command.body as {ownerId?:string;context?:unknown};
  const ownerId=workspace?.ownerId??savedBody?.ownerId??'';
  const statusContext=(()=>{
   try{
    const cur=o.context();
    if(cur.effectiveOn)return cur;
   }catch{/* fall back to original request context right after reload */}
   return savedBody?.context??o.context();
  })();
  const res=await o.api<{found:boolean;outcome?:Record<string,unknown>}>('crude/parcels/cost-scope/status',{
   context:statusContext,ownerId,operationId:pending.command.operationId,
  });
  if(res.found){
   const label=pending.command.label??'Original cost operation';
   if(typeof res.outcome?.statementId==='string')selectedStatementId=res.outcome.statementId;
   if(typeof res.outcome?.coverageId==='string')selectedCoverageId=res.outcome.coverageId;
   pending.clear();checkedAbsent=undefined;retain();clearEditor();
   get('message').textContent=`Confirmed: ${label.toLowerCase()} was recorded.`;
   const hasDate=(()=>{try{return !!o.context().effectiveOn;}catch{return false;}})();
   if(hasDate){
    await load(selectedParcelId||undefined);
    if(selectedStatementId&&selectedParcelId)await loadStatement(selectedStatementId);
    await o.onRecorded?.();
   }
  }else{
   checkedAbsent={command:pending.command,actor:o.identity()};
   get('message').textContent='Original cost request was not found on the server. You may retry it with the original identity or dismiss the local request.';
  }
  sync();
 }

 async function loadStatement(statementId:string){
  if(!canRead()||!selectedParcelId)return;
  const epoch=++generation;reading=true;selectedStatementId=statementId;sync();
  try{
   const res=await o.api<CostStatementResponse>('crude/parcels/cost-scope/statement',{
    context:o.context(),parcelId:selectedParcelId,statementId,
   });
   if(epoch!==generation)return;
   inspectedStatement=res;drawStatementDetail();
  }catch(error){
   if(epoch===generation)get('message').textContent=errorText(error);
  }finally{if(epoch===generation){reading=false;sync();}}
 }

 async function load(parcelId?:string,clearCurrentEditor=false){
  restore();
  root.hidden=!canRead();
  if(!canRead()){
   generation++;workspace=undefined;assessment=undefined;inspectedStatement=undefined;
   selectedParcelId='';selectedCoverageId='';selectedClaimId='';selectedAdjustmentIdx=-1;selectedStatementId='';lastContextKey='';
   clearEditor();
   coveragesHost.replaceChildren();parcelHost.replaceChildren();statementHost.replaceChildren();actionsHost.replaceChildren();actionsHost.hidden=true;
   return;
  }
  const hasDate=(()=>{try{return !!o.context().effectiveOn;}catch{return false;}})();
  if(!hasDate){
   generation++;workspace=undefined;assessment=undefined;inspectedStatement=undefined;
   selectedClaimId='';selectedAdjustmentIdx=-1;selectedStatementId='';lastContextKey='';
   clearEditor();
   coveragesHost.replaceChildren();parcelHost.replaceChildren();statementHost.replaceChildren();actionsHost.replaceChildren();actionsHost.hidden=true;
   sync();
   return;
  }
  const epoch=++generation;reading=true;
  const nextParcel=parcelId??'';
  const nextKey=stamp();
  const contextChanged=nextKey!==lastContextKey;
  if(clearCurrentEditor||nextParcel!==selectedParcelId||contextChanged){
   selectedClaimId='';selectedAdjustmentIdx=-1;
   clearEditor();
   if(nextParcel!==selectedParcelId||contextChanged){
    selectedStatementId='';inspectedStatement=undefined;statementHost.replaceChildren();
   }
  }
  lastContextKey=nextKey;
  selectedParcelId=nextParcel;
  sync();
  try{
   const ws=await o.api<CostWorkspaceResponse>('crude/parcels/cost-scope/workspace',{
    context:o.context(),parcelId:selectedParcelId||null,
   });
   if(epoch!==generation)return;
   workspace=ws;
   if(selectedParcelId&&ws.parcel?.enrolled){
    const assess=await o.api<CostAssessmentResponse>('crude/parcels/cost-scope/assessment',{
     context:o.context(),parcelId:selectedParcelId,
    });
    if(epoch!==generation)return;
    assessment=assess;
   }else{
    assessment=undefined;
   }
   drawCoverages();drawParcelSection();drawStatementDetail();
  }catch(error){
   if(epoch===generation){
    workspace=undefined;assessment=undefined;inspectedStatement=undefined;
    selectedClaimId='';selectedAdjustmentIdx=-1;selectedStatementId='';
    coveragesHost.replaceChildren();parcelHost.replaceChildren();statementHost.replaceChildren();actionsHost.replaceChildren();actionsHost.hidden=true;
    clearEditor();
    get('message').textContent=errorText(error);
   }
  }finally{if(epoch===generation){reading=false;sync();}}
 }

 editorForm.onsubmit=e=>{e.preventDefault();void o.act(async()=>{try{await previewActive();}catch(error){get('message').textContent=errorText(error);sync();}});};
 get<HTMLButtonElement>('status').onclick=()=>void o.act(checkPendingStatus);
 get<HTMLButtonElement>('retry').onclick=()=>void o.act(async()=>{if(pending.command)await sendWrite(pending.command);});
 get<HTMLButtonElement>('dismiss').onclick=()=>{if(!canDismiss())return;pending.clear();checkedAbsent=undefined;retain();get('message').textContent='Checked local cost request dismissed.';sync();};

 return {
  load,
  sync,
  edited:()=>canRead()&&(dirty||!!pending.command),
  unconfirmed:()=>canRead()&&!!pending.command,
  confirmDiscard:()=>!canRead()||confirmDiscard(),
  refresh(){drawCoverages();drawParcelSection();drawStatementDetail();sync();},
  reset(){
   generation++;workspace=undefined;assessment=undefined;inspectedStatement=undefined;
   selectedParcelId='';selectedCoverageId='';selectedClaimId='';selectedAdjustmentIdx=-1;selectedStatementId='';lastContextKey='';
   clearEditor();coveragesHost.replaceChildren();parcelHost.replaceChildren();statementHost.replaceChildren();get('message').textContent='';
   sync();
  },
 };
}
