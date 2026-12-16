// Presentation-only Workbench UI for commercial gas storage operator statements,
// daily reconciliation, actuals recording, reviewed monthly settlement posting,
// and paged activity history (D600 / D601).
import {emptyGridLayout,renderDataGrid} from './data-grid.js';
import {auditDetails} from './display-labels.js';
import {displayInstant,publicText} from './market-view.js';
import {PendingCommand} from './pending-command.js';
import {
 activityEventKindNames,
 attachFacilityProvenance,
 buildSettlementReviewPayload,
 formatFacilityDraftForEditor,
 formatStatementRowsForEditor,
 parseStorageStatementPaste,
 settlementConventionForStatement,
 settlementConventionLabel,
 statementConventionLabel,
 statementExceptionLabel,
 type FacilityDayProvenance,
 type FacilityStatementDraftDay,
 type StorageStatementDayPayload,
} from './gas-storage-activity-model.js';

type Api=<T>(path:string,body?:unknown,signal?:AbortSignal)=>Promise<T>;

export type StorageStatementDayView={
 gasDay:string;
 opening:string;
 injection:string;
 withdrawal:string;
 injectionFuel:string;
 withdrawalFuel:string;
 calculatedClosing:string;
 reportedClosing:string;
 closingVariance:string;
 planVariance:string;
 exceptions:string[];
};

export type StorageStatementPaymentView={
 from:string;
 throughExclusive:string;
 paymentAt:string;
 complete:boolean;
 injectionCharge:string;
 injectionChargeDisplay?:string;
 withdrawalCharge:string;
 withdrawalChargeDisplay?:string;
 capacity:string;
 capacityDisplay?:string;
 charges:string;
 chargesDisplay?:string;
 commodity:string|null;
 commodityDisplay?:string|null;
 net:string|null;
 netDisplay?:string|null;
};

export type StorageReconciliationView={
 openingVariance:string;
 days:StorageStatementDayView[];
 payments:StorageStatementPaymentView[];
};

export type StorageActualFacilitySourceView={
 ordinal:number;
 gasDay:string;
 allocationPlanId:string;
 planRevision:number;
 facilityId:string;
 activityBusinessKey:string;
 activityId:string;
 direction:string;
 quantity:string;
 reconciliationRequired:boolean;
};

export type StorageActualsView={
 id:string;
 revision:number;
 effectiveAt:string;
 evidence:string;
 actorId:string;
 publicationOrder:number;
 plan:{plan_id:string;revision:number};
 statement:{
  convention:string;
  instrumentId:string;
  planId:string;
  quantity:string;
  currency:string;
  opening:string;
  days:StorageStatementDayPayload[];
 };
 facilitySources?:StorageActualFacilitySourceView[];
};

type TradeFacilityAllocationResponse={
 tradeId:string;
 instrumentId:string;
 facilityId:string|null;
 linked:boolean;
 asOf:string;
 allocations:unknown[];
 statementDraft:{
  opening:string;
  quantity:string;
  hasReconciliationRequired:boolean;
  hasExactDecimalClosings:boolean;
  days:FacilityStatementDraftDay[];
 }|null;
 draftRefusalCode:string|null;
 draftRefusal:string|null;
};

export type StorageSettlementRowView={
 id:string;
 month:string;
 revision:number;
 actualsId:string;
 requiresReview:boolean;
 convention:string;
 effectiveAt:string;
 paymentAt:string;
 commodity:string;
 commodityDisplay?:string;
 capacity:string;
 capacityDisplay?:string;
 injectionCharge:string;
 injectionChargeDisplay?:string;
 withdrawalCharge:string;
 withdrawalChargeDisplay?:string;
 net:string;
 netDisplay?:string;
 change:string;
 changeDisplay?:string;
};

export type StorageActivityHistoryRow={
 kind:string;
 id:string;
 revision:number;
 actorId:string;
 evidence:string;
 publicationOrder:number;
 effectiveAt:string;
 actualsId:string;
 month:string|null;
 net:string|null;
 netDisplay?:string|null;
 change:string|null;
 changeDisplay?:string|null;
};

export type StorageActivityResponse={
 tradeId:string;
 instrumentId:string;
 planId:string|null;
 quantity:string;
 currency:string;
 contextId:string|null;
 asOf:string;
 actuals:StorageActualsView|null;
 reconciliation:StorageReconciliationView|null;
 currentRevision:number;
 settlements:StorageSettlementRowView[];
 history:StorageActivityHistoryRow[];
 nextBeforePublication:number|null;
 statementConventions?:string[];
 settlementConventions?:string[];
};

type ReconcilePreviewResponse={
 tradeId:string;
 instrumentId:string;
 planId:string;
 convention:string;
 quantity:string;
 currency:string;
 asOf:string;
 preview:boolean;
 reconciliation:StorageReconciliationView;
};

export type ActivityCommandState={
 busy:boolean;
 confirmed:boolean;
 syncMounted?:()=>void;
 pendingActuals:PendingCommand;
 pendingSettlement:PendingCommand;
};

const isDefinitiveRefusal=(code?:string)=>
 !!code&&!code.endsWith('_outcome_unknown')&&(code.startsWith('gas_storage_')||['access_denied','historical_read_only','numeric_format','request_format'].includes(code));

export function createActivityCommandState():ActivityCommandState{
 return {
  busy:false,
  confirmed:false,
  pendingActuals:new PendingCommand(isDefinitiveRefusal),
  pendingSettlement:new PendingCommand(isDefinitiveRefusal),
 };
}

function el<K extends keyof HTMLElementTagNameMap>(tag:K,className?:string,text?:string):HTMLElementTagNameMap[K]{
 const node=document.createElement(tag);
 if(className)node.className=className;
 if(text!==undefined)node.textContent=publicText(text);
 return node;
}

const reason=(error:unknown)=>error instanceof Error?error.message:String(error);
const money=(display:string|null|undefined,exact:string|null|undefined,currency:string)=>
 display!=null?`${display} ${currency}`:exact!=null?`${exact} ${currency}`:'—';

export function mountGasStorageActivity(host:HTMLElement,opts:{
 api:Api;
 readContext:Record<string,unknown>;
 workingContext:Record<string,unknown>|null;
 tradeId:string;
 instrumentId:string;
 unit:string;
 currency:string;
 openingInventory:string;
 zone:string;
 onChanged:()=>void;
 commandState:ActivityCommandState;
}):()=>void{
 const root=el('section','storage-extrinsic-panel');
 root.id='storage-activity-panel';
 const heading=el('h3','option-section-title','Operator statements & monthly settlement');
 const statusBanner=el('p','field-help');
 statusBanner.id='storage-activity-status';
 statusBanner.setAttribute('role','status');
 const contentHost=el('div','storage-extrinsic-results');
 root.append(heading,statusBanner,contentHost);
 host.append(root);

 const abort=new AbortController();
 let alive=true;
 let disposers:(()=>void)[]=[];
 let previewDisposers:(()=>void)[]=[];
 let state:StorageActivityResponse|null=null;
 let preview:ReconcilePreviewResponse|null=null;
 let previewStatement:{convention:string;opening:string;days:StorageStatementDayPayload[]}|null=null;
 let draftProvenance:Record<string,FacilityDayProvenance>|null=null;
 let historyRows:StorageActivityHistoryRow[]=[];
 let nextBefore:number|null=null;
 let loadingMore=false;
 let syncActualsFn:(()=>void)|null=null;
 let syncSettleFn:(()=>void)|null=null;

 const syncAll=()=>{syncActualsFn?.();syncSettleFn?.();};
 opts.commandState.syncMounted=syncAll;

 const clearPreviewDisposers=()=>{for(const fn of previewDisposers)fn();previewDisposers=[];};
 const clearDisposers=()=>{clearPreviewDisposers();for(const fn of disposers)fn();disposers=[];};

 function renderReconciliationBlock(container:HTMLElement,title:string,rec:StorageReconciliationView,convention:string,currency:string,sink:(()=>void)[]=disposers){
  const box=el('div','storage-extrinsic-block');
  box.append(el('h4','storage-extrinsic-subhead',title));
  const summary=el('p','field-help',
   `Basis: ${statementConventionLabel(convention)} · Opening variance: ${rec.openingVariance} ${opts.unit} · ${rec.days.length} gas days`);
  box.append(summary);

  // Monthly cash summary grid
  if(rec.payments.length){
   const payHost=el('div');
   box.append(payHost);
   let payLayout=emptyGridLayout();
   const payGrid=renderDataGrid(
    payHost,
    `storage-activity-payments-${opts.tradeId}`,
    'storage-activity-payments',
    ['Month','Complete','Capacity','Inj. charge','Wdr. charge','Total fees','Commodity','Net','Payment date'],
    rec.payments.map(p=>[
     p.from,p.complete?'Complete':'Partial',p.capacity,p.injectionCharge,p.withdrawalCharge,p.charges,p.commodity??'',p.net??'',displayInstant(p.paymentAt,opts.zone),
    ]),
    [2,3,4,5,6,7],
    ()=>false,
    {
     keys:['month','complete','cap','inj','wdr','fees','comm','net','payAt'],
     layout:payLayout,onLayout:v=>payLayout=v,pageSize:12,
     displayRows:rec.payments.map(p=>[
      p.from,p.complete?'Complete':'Partial',
      money(p.capacityDisplay,p.capacity,currency),
      money(p.injectionChargeDisplay,p.injectionCharge,currency),
      money(p.withdrawalChargeDisplay,p.withdrawalCharge,currency),
      money(p.chargesDisplay,p.charges,currency),
      money(p.commodityDisplay,p.commodity,currency),
      money(p.netDisplay,p.net,currency),
      displayInstant(p.paymentAt,opts.zone),
     ]),
    },
   );
   sink.push(()=>payGrid.destroy());
  }

  // Daily balance & exception grid
  const daysHost=el('div');
  box.append(daysHost);
  let daysLayout=emptyGridLayout();
  const daysGrid=renderDataGrid(
   daysHost,
   `storage-activity-days-${opts.tradeId}`,
   'storage-activity-days',
   ['Gas day',`Opening (${opts.unit})`,'Injection','Inj. fuel','Withdrawal','Wdr. fuel','Calc. closing','Reported closing','Balance var.','Plan var.','Exceptions'],
   rec.days.map(d=>[
    d.gasDay,d.opening,d.injection,d.injectionFuel,d.withdrawal,d.withdrawalFuel,d.calculatedClosing,d.reportedClosing,
    d.closingVariance,d.planVariance,d.exceptions.length?d.exceptions.map(statementExceptionLabel).join('; '):'None',
   ]),
   [1,2,3,4,5,6,7,8,9],
   ()=>false,
   {keys:['day','open','inj','injFuel','wdr','wdrFuel','calc','rep','bVar','pVar','exc'],layout:daysLayout,onLayout:v=>daysLayout=v,pageSize:15},
  );
  sink.push(()=>daysGrid.destroy());
  container.append(box);
 }

 async function submitActuals(statusEl:HTMLElement){
  if(opts.commandState.busy||!opts.commandState.pendingActuals.command)return;
  const cmd=opts.commandState.pendingActuals.command,wasUncertain=opts.commandState.pendingActuals.sending();
  opts.commandState.busy=true;statusEl.textContent='Recording operator statement…';syncAll();
  try{
   const receipt=await opts.api<{operationId:string;tradeId:string;revision:number}>('gas-storage/actuals',{...cmd.body,operationId:cmd.operationId});
   if(receipt?.operationId!==cmd.operationId||receipt.tradeId!==opts.tradeId)
    throw Error('The response did not identify this statement request. Retry to confirm its outcome.');
   opts.commandState.pendingActuals.clear();
   preview=null;previewStatement=null;draftProvenance=null;
   opts.commandState.busy=false;
   opts.commandState.confirmed=true;
   if(alive){
    statusEl.textContent='Operator statement recorded.';
    await loadActivity();
   }
   if(opts.commandState.syncMounted){opts.commandState.confirmed=false;opts.onChanged();}
  }catch(error){
   opts.commandState.pendingActuals.failed((error as {code?:string}|null)?.code,wasUncertain);
   if(alive)statusEl.textContent=`${opts.commandState.pendingActuals.command?'Statement unconfirmed — retry original: ':'Statement refused: '}${reason(error)}`;
  }finally{opts.commandState.busy=false;opts.commandState.syncMounted?.();}
 }

 function renderPendingActualsFallback(){
  const cmd=opts.commandState.pendingActuals.command;
  if(!cmd||opts.workingContext===null)return;
  const box=el('div','storage-extrinsic-block');
  box.append(el('h4','storage-extrinsic-subhead','Pending operator statement confirmation'));
  const body=cmd.body as {evidence?:string;statement?:{days?:unknown[]}};
  const count=Array.isArray(body.statement?.days)?body.statement!.days.length:0;
  const info=el('p','field-help',`${count} gas days · Evidence: ${String(body.evidence??'')}`);
  const retryBtn=el('button',undefined,'Retry original statement');retryBtn.type='button';retryBtn.id='storage-actuals-record';
  const stmtStatus=el('p','field-help','An earlier operator statement request is awaiting confirmation. Retry the original statement.');
  stmtStatus.id='storage-actuals-status';stmtStatus.setAttribute('role','status');
  const syncFallback=()=>{retryBtn.disabled=opts.commandState.busy;};
  syncActualsFn=syncFallback;
  retryBtn.onclick=()=>void submitActuals(stmtStatus);
  syncFallback();
  box.append(info,retryBtn,stmtStatus);
  contentHost.append(box);
 }

 async function submitSettlement(statusEl:HTMLElement){
  if(opts.commandState.busy||!opts.commandState.pendingSettlement.command)return;
  const cmd=opts.commandState.pendingSettlement.command,wasUncertain=opts.commandState.pendingSettlement.sending();
  opts.commandState.busy=true;statusEl.textContent='Posting monthly settlement…';syncAll();
  try{
   const receipt=await opts.api<{operationId:string;tradeId:string;revision:number}>('gas-storage/settle',{...cmd.body,operationId:cmd.operationId});
   if(receipt?.operationId!==cmd.operationId||receipt.tradeId!==opts.tradeId)
    throw Error('The response did not identify this settlement request. Retry to confirm its outcome.');
   opts.commandState.pendingSettlement.clear();
   opts.commandState.busy=false;
   opts.commandState.confirmed=true;
   if(alive){
    statusEl.textContent='Monthly settlement posted.';
    await loadActivity();
   }
   if(opts.commandState.syncMounted){opts.commandState.confirmed=false;opts.onChanged();}
  }catch(error){
   opts.commandState.pendingSettlement.failed((error as {code?:string}|null)?.code,wasUncertain);
   if(alive)statusEl.textContent=`${opts.commandState.pendingSettlement.command?'Settlement unconfirmed — retry original: ':'Settlement refused: '}${reason(error)}`;
  }finally{opts.commandState.busy=false;opts.commandState.syncMounted?.();}
 }

 function renderPendingSettlementFallback(){
  const cmd=opts.commandState.pendingSettlement.command;
  if(!cmd||opts.workingContext===null)return;
  const box=el('div','storage-extrinsic-block');
  box.append(el('h4','storage-extrinsic-subhead','Pending monthly settlement confirmation'));
  const body=cmd.body as Record<string,unknown>;
  const info=el('p','field-help',
   `Month ${String(body.month??'')} · Net ${String(body.expectedNet??'')} ${String(body.currency??opts.currency).toUpperCase()} · Evidence: ${String(body.evidence??'')}`);
  const retryBtn=el('button',undefined,'Retry original settlement');retryBtn.type='button';retryBtn.id='storage-settle-post';
  const settleStatus=el('p','field-help','An earlier monthly settlement request is awaiting confirmation. Retry the original settlement.');
  settleStatus.id='storage-settle-status';settleStatus.setAttribute('role','status');
  const syncFallback=()=>{retryBtn.disabled=opts.commandState.busy;};
  syncSettleFn=syncFallback;
  retryBtn.onclick=()=>void submitSettlement(settleStatus);
  syncFallback();
  box.append(info,retryBtn,settleStatus);
  contentHost.append(box);
 }

 function render(){
  clearDisposers();
  syncActualsFn=null;syncSettleFn=null;
  contentHost.replaceChildren();
  if(!state){renderPendingActualsFallback();renderPendingSettlementFallback();return;}
  const s=state;
  const currency=s.currency.toUpperCase();

  // 1. Active statement summary banner
  const activeBox=el('div','storage-extrinsic-active');
  if(s.actuals){
   const needsReviewCount=s.settlements.filter(row=>row.requiresReview).length;
   activeBox.append(el('strong',undefined,
    `Recorded statement · revision ${s.actuals.revision} (${statementConventionLabel(s.actuals.statement.convention)})`));
   activeBox.append(el('p','field-help',
    `Effective ${displayInstant(s.actuals.effectiveAt,opts.zone)} · ${s.actuals.statement.days.length} completed gas days · Evidence: ${s.actuals.evidence}`));
   if(needsReviewCount>0){
    const warn=el('p','storage-extrinsic-refusal',
     `${needsReviewCount} posted ${needsReviewCount===1?'month requires':'months require'} settlement review against statement revision ${s.actuals.revision}.`);
    activeBox.append(warn);
   }
   const facSources=s.actuals.facilitySources??[];
   if(facSources.length>0){
    const staleCount=facSources.filter(src=>src.reconciliationRequired).length;
    activeBox.append(el('p','field-help',
     `Facility allocation provenance: ${facSources.length} adopted ${facSources.length===1?'slice':'slices'}.`));
    if(staleCount>0){
     activeBox.append(el('p','storage-extrinsic-refusal',
      `${staleCount} adopted facility ${staleCount===1?'allocation requires':'allocations require'} reconciliation against updated physical facility activity.`));
    }
    const srcHost=el('div');
    activeBox.append(srcHost);
    let srcLayout=emptyGridLayout();
    const srcGrid=renderDataGrid(
     srcHost,
     `storage-actual-facility-sources-${opts.tradeId}`,
     'storage-actual-facility-sources',
     ['Gas day','Direction',`Allocated (${opts.unit})`,'Activity','Plan rev.','Status'],
     facSources.map(src=>[
      src.gasDay,
      src.direction==='inject'?'Injection':'Withdrawal',
      src.quantity,
      src.activityBusinessKey,
      String(src.planRevision),
      src.reconciliationRequired?'Reconciliation required':'Current',
     ]),
     [2,4],
     ()=>false,
     {keys:['day','dir','qty','act','rev','status'],layout:srcLayout,onLayout:v=>srcLayout=v,pageSize:10},
    );
    disposers.push(()=>srcGrid.destroy());
   }
   activeBox.append(auditDetails('Statement audit details',[
    ['Statement ID',s.actuals.id],
    ['Pinned plan ID',s.actuals.plan.plan_id],
    ['Pinned plan revision',String(s.actuals.plan.revision)],
    ['Convention',s.actuals.statement.convention],
    ['Publication order',String(s.actuals.publicationOrder)],
    ...(facSources.length>0?[['Facility source slices',String(facSources.length)] as [string,string]]:[]),
   ]));
  }else{
   activeBox.append(el('p','field-help','No operator statement recorded yet for this storage contract.'));
  }
  contentHost.append(activeBox);

  // 2. Posted monthly obligations table
  const settleBox=el('div','storage-extrinsic-block');
  settleBox.append(el('h4','storage-extrinsic-subhead','Posted monthly settlement obligations'));
  if(s.settlements.length){
   const settleHost=el('div');
   settleBox.append(settleHost);
   let sLayout=emptyGridLayout();
   const sGrid=renderDataGrid(
    settleHost,
    `storage-settlements-${opts.tradeId}`,
    'storage-settlements',
    ['Month','Rev.','Basis','Status','Capacity','Inj. charge','Wdr. charge','Commodity','Net','Change','Payment date'],
    s.settlements.map(r=>[
     r.month,String(r.revision),settlementConventionLabel(r.convention),r.requiresReview?'Review required':'Current',
     r.capacity,r.injectionCharge,r.withdrawalCharge,r.commodity,r.net,r.change,displayInstant(r.paymentAt,opts.zone),
    ]),
    [1,4,5,6,7,8,9],
    ()=>false,
    {
     keys:['month','rev','basis','status','cap','inj','wdr','comm','net','chg','payAt'],
     layout:sLayout,onLayout:v=>sLayout=v,pageSize:12,
     displayRows:s.settlements.map(r=>[
      r.month,String(r.revision),settlementConventionLabel(r.convention),r.requiresReview?'Review required':'Current',
      money(r.capacityDisplay,r.capacity,currency),
      money(r.injectionChargeDisplay,r.injectionCharge,currency),
      money(r.withdrawalChargeDisplay,r.withdrawalCharge,currency),
      money(r.commodityDisplay,r.commodity,currency),
      money(r.netDisplay,r.net,currency),
      money(r.changeDisplay,r.change,currency),
      displayInstant(r.paymentAt,opts.zone),
     ]),
    },
   );
   disposers.push(()=>sGrid.destroy());
  }else{
   settleBox.append(el('p','field-help','No monthly settlement obligations posted yet.'));
  }
  contentHost.append(settleBox);

  // 3. Retained statement reconciliation tables
  if(s.actuals&&s.reconciliation){
   renderReconciliationBlock(
    contentHost,
    `Recorded statement reconciliation (revision ${s.actuals.revision})`,
    s.reconciliation,
    s.actuals.statement.convention,
    currency,
   );
  }

  // 4. Working-context forms: preview/record statement + post reviewed monthly settlement
  if(opts.workingContext!==null){
   const stmtBox=el('div','storage-extrinsic-block');
   stmtBox.append(el('h4','storage-extrinsic-subhead','Reconcile & record operator statement'));
   if(!s.planId){
    stmtBox.append(el('p','field-help','Record an intrinsic plan first before reconciling operator statements.'));
   }else{
    const form=el('div','storage-extrinsic-form');
    const pendingActBody=opts.commandState.pendingActuals.command?.body as {evidence?:string;statement?:{convention?:string;opening?:string;days?:StorageStatementDayPayload[]}}|undefined;
    const basisSel=el('select');basisSel.id='storage-actuals-convention';
    basisSel.append(new Option('Choose statement basis…',''));
    for(const code of s.statementConventions??['gas_storage_volume_statement_v1','gas_storage_all_in_statement_v1']){
     basisSel.append(new Option(statementConventionLabel(code),code));
    }
    if(pendingActBody?.statement?.convention)basisSel.value=pendingActBody.statement.convention;
    else if(previewStatement?.convention)basisSel.value=previewStatement.convention;
    else if(s.actuals)basisSel.value=s.actuals.statement.convention;

    const openInput=el('input');openInput.id='storage-actuals-opening';openInput.inputMode='decimal';
    openInput.value=pendingActBody?.statement?.opening??previewStatement?.opening??s.actuals?.statement.opening??opts.openingInventory;

    const rowsArea=el('textarea');rowsArea.id='storage-actuals-rows';rowsArea.rows=5;rowsArea.spellcheck=false;
    rowsArea.placeholder='2021-01-01\t10000\t0\t259800';
    if(pendingActBody?.statement?.days)rowsArea.value=formatStatementRowsForEditor(pendingActBody.statement.days,basisSel.value);
    else if(previewStatement?.days)rowsArea.value=formatStatementRowsForEditor(previewStatement.days,basisSel.value);
    else if(s.actuals)rowsArea.value=formatStatementRowsForEditor(s.actuals.statement.days,s.actuals.statement.convention);

    const evidenceInput=el('input');evidenceInput.id='storage-actuals-evidence';
    evidenceInput.placeholder='Operator statement reference or measurement evidence';
    if(pendingActBody?.evidence)evidenceInput.value=pendingActBody.evidence;

    const loadFacilityBtn=el('button','secondary','Load facility allocations');loadFacilityBtn.type='button';loadFacilityBtn.id='storage-actuals-load-facility';
    const previewBtn=el('button','secondary','Preview reconciliation');previewBtn.type='button';previewBtn.id='storage-actuals-preview';
    const recordBtn=el('button',undefined,'Record actuals');recordBtn.type='button';recordBtn.id='storage-actuals-record';
    const stmtStatus=el('p','field-help');stmtStatus.id='storage-actuals-status';stmtStatus.setAttribute('role','status');
    const previewHost=el('div');

    const wrapField=(labelText:string,ctrl:HTMLElement)=>{
     const w=el('div','option-row');const l=el('label',undefined,labelText);l.htmlFor=ctrl.id;w.append(l,ctrl);return w;
    };
    const params=el('div','storage-extrinsic-params');
    params.append(wrapField('Statement basis',basisSel),wrapField(`Opening inventory · ${opts.unit}`,openInput));
    const actions=el('div','storage-extrinsic-actions');actions.append(loadFacilityBtn,previewBtn,recordBtn);
    form.append(params,wrapField('Completed gas day rows (tab or comma separated)',rowsArea),wrapField('Evidence',evidenceInput),actions,stmtStatus,previewHost);
    stmtBox.append(form);

    const renderPreviewInPlace=()=>{
     clearPreviewDisposers();
     previewHost.replaceChildren();
     if(preview&&previewStatement){
      renderReconciliationBlock(previewHost,'Preview reconciliation (not yet recorded)',preview.reconciliation,preview.convention,currency,previewDisposers);
     }
    };
    const syncActuals=()=>{
     const busy=opts.commandState.busy;
     const hasPending=!!opts.commandState.pendingActuals.command;
     basisSel.disabled=openInput.disabled=rowsArea.disabled=evidenceInput.disabled=loadFacilityBtn.disabled=previewBtn.disabled=busy||hasPending;
     recordBtn.disabled=busy||(!previewStatement&&!hasPending);
     recordBtn.textContent=hasPending?'Retry original statement':'Record actuals';
    };
    syncActualsFn=syncActuals;
    const invalidatePreview=(editedRows=false)=>{
     if(opts.commandState.pendingActuals.command)return;
     const hadPreview=!!preview||!!previewStatement;
     if(hadPreview){
      preview=null;previewStatement=null;clearPreviewDisposers();previewHost.replaceChildren();
      stmtStatus.textContent=editedRows&&draftProvenance
       ?'Statement edited (days whose injection/withdrawal changed will omit facility links); preview reconciliation again before recording.'
       :'Statement changed; preview reconciliation again before recording.';
      syncActuals();
     }else if(editedRows&&draftProvenance){
      stmtStatus.textContent='Draft edited (unchanged flows keep facility links; altered flows will be recorded as manual). Preview reconciliation when ready.';
     }
    };
    basisSel.addEventListener('change',()=>invalidatePreview(false));
    openInput.addEventListener('input',()=>invalidatePreview(false));
    rowsArea.addEventListener('input',()=>invalidatePreview(true));

    loadFacilityBtn.onclick=()=>void(async()=>{
     if(opts.commandState.busy||opts.commandState.pendingActuals.command)return;
     opts.commandState.busy=true;stmtStatus.textContent='Loading allocated physical facility movements…';syncAll();
     try{
      const resp=await opts.api<TradeFacilityAllocationResponse>('gas-storage/facility-allocations/trade',{
       context:opts.readContext,tradeId:opts.tradeId,
      },abort.signal);
      if(!alive)return;
      if(!resp.linked){
       stmtStatus.textContent='This storage contract is not linked to a physical storage facility.';
       return;
      }
      if(resp.draftRefusal){
       stmtStatus.textContent=`Facility allocations cannot draft a statement: ${resp.draftRefusal}`;
       return;
      }
      if(!resp.statementDraft?.days?.length){
       stmtStatus.textContent='No completed-day physical facility allocations are recorded for this trade yet.';
       return;
      }
      const formatted=formatFacilityDraftForEditor(resp.statementDraft.days,basisSel.value);
      openInput.value=resp.statementDraft.opening;
      rowsArea.value=formatted.text;
      draftProvenance=formatted.provenanceByDay;
      preview=null;previewStatement=null;clearPreviewDisposers();previewHost.replaceChildren();
      const notes:string[]=[`Loaded ${resp.statementDraft.days.length} gas days from physical facility allocations.`];
      if(resp.statementDraft.hasReconciliationRequired)notes.push('One or more facility allocations require reconciliation before recording.');
      if(formatted.missingClosingDays.length)notes.push(`Enter operator closing inventory for ${formatted.missingClosingDays.join(', ')}.`);
      if(!basisSel.value)notes.push('Select a statement basis, then preview reconciliation.');
      else notes.push('Preview reconciliation to review before recording.');
      stmtStatus.textContent=notes.join(' ');
     }catch(error){
      if(alive)stmtStatus.textContent=`Could not load facility allocations: ${reason(error)}`;
     }finally{opts.commandState.busy=false;opts.commandState.syncMounted?.();}
    })();

    renderPreviewInPlace();
    if(opts.commandState.pendingActuals.command){
     stmtStatus.textContent='An earlier operator statement request is awaiting confirmation. Retry the original statement.';
    }

    previewBtn.onclick=()=>void(async()=>{
     if(opts.commandState.busy||opts.commandState.pendingActuals.command)return;
     const parsed=parseStorageStatementPaste(rowsArea.value,basisSel.value);
     if(!parsed.ok){stmtStatus.textContent=parsed.error;return;}
     const opening=openInput.value.trim();
     if(!opening){stmtStatus.textContent='Enter the statement opening inventory.';return;}
     const daysWithProvenance=attachFacilityProvenance(parsed.days,draftProvenance);
     opts.commandState.busy=true;stmtStatus.textContent='Reconciling statement…';syncAll();
     try{
      const stmtPayload={
       convention:basisSel.value,instrumentId:s.instrumentId,planId:s.planId!,quantity:s.quantity,currency:s.currency,
       opening,days:daysWithProvenance,
      };
      const result=await opts.api<ReconcilePreviewResponse>('gas-storage/reconcile',{
       context:opts.readContext,tradeId:opts.tradeId,statement:stmtPayload,
      },abort.signal);
      if(!alive)return;
      preview=result;
      previewStatement={convention:basisSel.value,opening,days:daysWithProvenance};
      stmtStatus.textContent=`Preview reconciled (${result.reconciliation.days.length} gas days). Review variances and record when ready.`;
      renderPreviewInPlace();
     }catch(error){
      if(alive){preview=null;previewStatement=null;clearPreviewDisposers();previewHost.replaceChildren();stmtStatus.textContent=`Reconciliation refused: ${reason(error)}`;}
     }finally{opts.commandState.busy=false;opts.commandState.syncMounted?.();}
    })();

    recordBtn.onclick=()=>void(async()=>{
     if(opts.commandState.busy)return;
     if(!opts.commandState.pendingActuals.command){
      if(!previewStatement){stmtStatus.textContent='Preview reconciliation before recording actuals.';return;}
      const ev=evidenceInput.value.trim();
      if(!ev){stmtStatus.textContent='Enter evidence before recording actuals.';return;}
      opts.commandState.pendingActuals.begin('gas-storage/actuals',{
       context:opts.workingContext,tradeId:opts.tradeId,expectedRevision:s.currentRevision,evidence:ev,
       statement:{
        convention:previewStatement.convention,instrumentId:s.instrumentId,planId:s.planId!,
        quantity:s.quantity,currency:s.currency,opening:previewStatement.opening,days:previewStatement.days,
       },
      });
     }
     await submitActuals(stmtStatus);
    })();

    syncActuals();
   }
   contentHost.append(stmtBox);

   // 5. Post reviewed monthly settlement form (when an actuals revision has complete months, or when a settlement retry is pending)
   const completeMonths=s.actuals&&s.reconciliation?s.reconciliation.payments.filter(p=>p.complete&&p.net!==null):[];
   if(s.actuals&&s.reconciliation&&completeMonths.length){
    const postBox=el('div','storage-extrinsic-block');
    postBox.append(el('h4','storage-extrinsic-subhead','Review & post monthly settlement'));
    const pendingSettleBody=opts.commandState.pendingSettlement.command?.body as {month?:string;expectedNet?:string;evidence?:string}|undefined;
    const postForm=el('div','storage-extrinsic-form');
    const monthSel=el('select');monthSel.id='storage-settle-month';
    monthSel.append(new Option('Choose delivery month…',''));
    for(const m of completeMonths){
     monthSel.append(new Option(`${m.from.slice(0,7)} · ${money(m.netDisplay,m.net,currency)}`,m.from));
    }
    if(pendingSettleBody?.month){
     if(![...monthSel.options].some(o=>o.value===pendingSettleBody.month))monthSel.append(new Option(pendingSettleBody.month.slice(0,7),pendingSettleBody.month));
     monthSel.value=pendingSettleBody.month;
    }
    const netInput=el('input');netInput.id='storage-settle-net';netInput.inputMode='decimal';
    netInput.placeholder='Enter exact signed net to confirm (e.g. -535)';
    if(pendingSettleBody?.expectedNet)netInput.value=pendingSettleBody.expectedNet;
    const settleEvInput=el('input');settleEvInput.id='storage-settle-evidence';
    settleEvInput.placeholder='Review note or operator invoice reference';
    if(pendingSettleBody?.evidence)settleEvInput.value=pendingSettleBody.evidence;
    const postBtn=el('button',undefined,'Post monthly settlement');postBtn.type='button';postBtn.id='storage-settle-post';
    const settleStatus=el('p','field-help');settleStatus.id='storage-settle-status';settleStatus.setAttribute('role','status');
    const settleBasis=settlementConventionForStatement(s.actuals.statement.convention);
    const basisNote=el('p','field-help',
     `Settlement basis: ${settleBasis?settlementConventionLabel(settleBasis):s.actuals.statement.convention}`);

    const wrap=(labelText:string,ctrl:HTMLElement)=>{
     const w=el('div','option-row');const l=el('label',undefined,labelText);l.htmlFor=ctrl.id;w.append(l,ctrl);return w;
    };
    const grid=el('div','storage-extrinsic-params');
    grid.append(wrap('Delivery month',monthSel),wrap(`Confirm exact net (${currency})`,netInput));
    const actions=el('div','storage-extrinsic-actions');actions.append(postBtn);
    postForm.append(basisNote,grid,wrap('Review evidence',settleEvInput),actions,settleStatus);
    postBox.append(postForm);

    const syncSettle=()=>{
     const busy=opts.commandState.busy;
     const hasPending=!!opts.commandState.pendingSettlement.command;
     monthSel.disabled=netInput.disabled=settleEvInput.disabled=busy||hasPending;
     postBtn.disabled=busy;
     postBtn.textContent=hasPending?'Retry original settlement':'Post monthly settlement';
    };
    syncSettleFn=syncSettle;
    if(opts.commandState.pendingSettlement.command){
     settleStatus.textContent='An earlier monthly settlement request is awaiting confirmation. Retry the original settlement.';
    }

    postBtn.onclick=()=>void(async()=>{
     if(opts.commandState.busy)return;
     if(!opts.commandState.pendingSettlement.command){
      const built=buildSettlementReviewPayload({
       actualsId:s.actuals!.id,
       statementConvention:s.actuals!.statement.convention,
       month:monthSel.value,
       currency:s.currency,
       expectedNet:netInput.value,
       evidence:settleEvInput.value,
      });
      if(!built.ok){settleStatus.textContent=built.error;return;}
      const existing=s.settlements.find(r=>r.month===built.payload.month);
      opts.commandState.pendingSettlement.begin('gas-storage/settle',{
       context:opts.workingContext,tradeId:opts.tradeId,expectedRevision:existing?existing.revision:0,...built.payload,
      });
     }
     await submitSettlement(settleStatus);
    })();
    syncSettle();
    contentHost.append(postBox);
   }else if(opts.commandState.pendingSettlement.command){
    renderPendingSettlementFallback();
   }else if(s.actuals&&s.reconciliation){
    const postBox=el('div','storage-extrinsic-block');
    postBox.append(el('h4','storage-extrinsic-subhead','Review & post monthly settlement'),
     el('p','field-help','No complete delivery month is ready to post in the current statement revision.'));
    contentHost.append(postBox);
   }
  }else{
   contentHost.append(el('p','field-help','Record operator statements and post monthly settlements from the working Blotter view.'));
  }

  // 6. Activity history table (paged)
  if(historyRows.length){
   const histBox=el('div','storage-extrinsic-block');
   histBox.append(el('h4','storage-extrinsic-subhead','Statement & settlement history'));
   const histHost=el('div');
   histBox.append(histHost);
   let hLayout=emptyGridLayout();
   const hGrid=renderDataGrid(
    histHost,
    `storage-activity-history-${opts.tradeId}`,
    'storage-activity-history',
    ['Event','Rev.','Month','Net','Change','Effective','Evidence'],
    historyRows.map(r=>[
     activityEventKindNames[r.kind]??r.kind,String(r.revision),r.month??'—',r.net??'',r.change??'',displayInstant(r.effectiveAt,opts.zone),r.evidence,
    ]),
    [1,3,4],
    ()=>false,
    {
     keys:['kind','rev','month','net','chg','eff','ev'],
     layout:hLayout,onLayout:v=>hLayout=v,pageSize:15,
     displayRows:historyRows.map(r=>[
      activityEventKindNames[r.kind]??r.kind,String(r.revision),r.month??'—',
      money(r.netDisplay,r.net,currency),money(r.changeDisplay,r.change,currency),
      displayInstant(r.effectiveAt,opts.zone),r.evidence,
     ]),
    },
   );
   disposers.push(()=>hGrid.destroy());
   if(nextBefore!==null){
    const moreBtn=el('button','secondary','Load older activity');moreBtn.type='button';moreBtn.disabled=loadingMore;
    moreBtn.onclick=()=>{
     if(loadingMore)return;
     loadingMore=true;moreBtn.disabled=true;
     void loadActivity(nextBefore!).finally(()=>{loadingMore=false;});
    };
    histBox.append(moreBtn);
   }
   contentHost.append(histBox);
  }
 }

 async function loadActivity(beforePublication?:number){
  if(beforePublication===undefined)statusBanner.textContent='Loading statement & settlement activity…';
  try{
   const resp=await opts.api<StorageActivityResponse>('gas-storage/activity',{
    context:opts.readContext,tradeId:opts.tradeId,
    ...(beforePublication!==undefined?{beforePublication}:{}),
   },abort.signal);
   if(!alive)return;
   state=resp;
   historyRows=beforePublication===undefined?resp.history:[...historyRows,...resp.history];
   nextBefore=resp.nextBeforePublication;
   statusBanner.textContent='';
   render();
  }catch(error){
   if(!alive)return;
   const code=(error as {code?:string}|null)?.code;
   if(code==='access_denied'||code==='gas_storage_denied'){
    statusBanner.textContent='Operator statement and settlement activity requires gas operations read access.';
   }else{
    statusBanner.textContent=`Statement activity unavailable: ${reason(error)}`;
   }
   render();
  }
 }

 if(opts.commandState.pendingActuals.command)renderPendingActualsFallback();
 if(opts.commandState.pendingSettlement.command)renderPendingSettlementFallback();
 if(opts.commandState.confirmed){
  queueMicrotask(()=>{if(alive&&opts.commandState.syncMounted===syncAll&&opts.commandState.confirmed){opts.commandState.confirmed=false;opts.onChanged();}});
 }
 void loadActivity();
 return()=>{alive=false;if(opts.commandState.syncMounted===syncAll)opts.commandState.syncMounted=undefined;abort.abort();clearDisposers();root.remove();};
}
