// Presentation-only Workbench UI for commercial gas storage working-gas title transfers
// to Owned Gas Holdings (D605). All working-gas balance, fuel shrinkage, and lot capacity
// enforcement live in the managed backend and PostgreSQL.
import {emptyGridLayout,renderDataGrid} from './data-grid.js';
import {auditDetails} from './display-labels.js';
import {displayInstant,distinctChoices,publicText} from './market-view.js';
import {PendingCommand} from './pending-command.js';
import {
 buildOwnedTransferPayload,
 ownedOriginPolicyLabel,
 ownedTransferDirectionLabel,
 ownedTransferStatusLabel,
} from './gas-storage-owned-bridge-model.js';

type Api=<T>(path:string,body?:unknown,signal?:AbortSignal)=>Promise<T>;

export type OwnedBridgeLotView={
 lotId:string;
 originPolicy:string;
 quantity:string;
 remainingQuantity:string;
 availableQuantity:string;
 effectiveAt:string;
 availableAt:string;
};

export type OwnedBridgeAccountView={
 accountId:string;
 code:string;
 locationCode:string;
 quantityCode:string;
 currencyCode:string;
 markCurveCode:string;
 effectiveAt:string;
 lots:OwnedBridgeLotView[];
};

export type OwnedBridgeTransferView={
 transferId:string;
 ordinal:number;
 gasDay:string;
 actualRevision:number;
 reconciliationRequired:boolean;
 accountId:string;
 accountCode:string;
 direction:string;
 grossQuantity:string;
 netQuantity:string;
 fuelQuantity:string;
 lotId:string;
 primaryEvidenceId:string;
 fuelEvidenceId:string|null;
 deliveryConsumptionId:string|null;
 fuelConsumptionId:string|null;
 effectiveAt:string;
 evidence:string;
 publicationOrder:number;
};

export type OwnedBridgeEligibleDayView={
 ordinal:number;
 gasDay:string;
 status:string;
 direction:string|null;
 grossQuantity:string|null;
 netWorkingGasQuantity:string|null;
 fuelShrinkageQuantity:string|null;
 transferId:string|null;
 accountCode:string|null;
 lotId:string|null;
 reconciliationRequired:boolean;
 refusalCode:string|null;
 refusal:string|null;
};

export type OwnedBridgeReadResponse={
 tradeId:string;
 instrumentId:string;
 quantityCode:string;
 currencyCode:string;
 asOf:string;
 latestActualsId:string|null;
 latestActualsRevision:number;
 compatibleAccounts:OwnedBridgeAccountView[];
 transfers:OwnedBridgeTransferView[];
 eligibleDays:OwnedBridgeEligibleDayView[];
};

type OwnedBridgePreviewResponse={
 preview:boolean;
 tradeId:string;
 instrumentId:string;
 actualsId:string;
 ordinal:number;
 gasDay:string;
 accountId:string;
 accountCode:string;
 direction:string;
 quantityCode:string;
 grossQuantity:string;
 netWorkingGasQuantity:string;
 fuelShrinkageQuantity:string;
 lotId:string|null;
 lotAvailableBefore:string|null;
 lotAvailableAfter:string|null;
 asOf:string;
};

export type OwnedBridgeCommandState={
 busy:boolean;
 confirmed:boolean;
 syncMounted?:()=>void;
 pending:PendingCommand;
};

const isDefinitiveRefusal=(code?:string)=>
 !!code&&!code.endsWith('_outcome_unknown')&&(code.startsWith('gas_storage_')||code.startsWith('gas_owned_')||code.startsWith('gas_stock_')||['access_denied','historical_read_only','numeric_format','request_format'].includes(code));

export function createOwnedBridgeCommandState():OwnedBridgeCommandState{
 return {busy:false,confirmed:false,pending:new PendingCommand(isDefinitiveRefusal)};
}

function el<K extends keyof HTMLElementTagNameMap>(tag:K,className?:string,text?:string):HTMLElementTagNameMap[K]{
 const node=document.createElement(tag);
 if(className)node.className=className;
 if(text!==undefined)node.textContent=publicText(text);
 return node;
}

const reason=(error:unknown)=>error instanceof Error?error.message:String(error);

export function mountGasStorageOwnedBridge(host:HTMLElement,opts:{
 api:Api;
 readContext:Record<string,unknown>;
 workingContext:Record<string,unknown>|null;
 tradeId:string;
 unit:string;
 zone:string;
 onChanged:()=>void;
 commandState:OwnedBridgeCommandState;
}):()=>void{
 const root=el('section','storage-extrinsic-panel');
 root.id='storage-owned-bridge-panel';
 const heading=el('h3','option-section-title','Working-gas title & Owned Gas Holdings');
 const statusBanner=el('p','field-help');
 statusBanner.id='storage-owned-bridge-status';
 statusBanner.setAttribute('role','status');
 const contentHost=el('div','storage-extrinsic-results');
 root.append(heading,statusBanner,contentHost);
 host.append(root);

 const abort=new AbortController();
 let alive=true;
 let disposers:(()=>void)[]=[];
 let state:OwnedBridgeReadResponse|null=null;
 let preview:OwnedBridgePreviewResponse|null=null;
 let syncFormFn:(()=>void)|null=null;

 const syncAll=()=>{syncFormFn?.();};
 opts.commandState.syncMounted=syncAll;

 const clearDisposers=()=>{for(const fn of disposers)fn();disposers=[];};

 async function submitTransfer(statusEl:HTMLElement){
  if(opts.commandState.busy||!opts.commandState.pending.command)return;
  const cmd=opts.commandState.pending.command,wasUncertain=opts.commandState.pending.sending();
  opts.commandState.busy=true;statusEl.textContent='Recording working-gas title transfer…';syncAll();
  try{
   const receipt=await opts.api<{operationId:string;tradeId:string;transferId:string}>('gas-storage/owned-holdings/apply',{...cmd.body,operationId:cmd.operationId});
   if(receipt?.operationId!==cmd.operationId||receipt.tradeId!==opts.tradeId)
    throw Error('The response did not identify this working-gas transfer request. Retry to confirm its outcome.');
   opts.commandState.pending.clear();
   preview=null;
   opts.commandState.busy=false;
   opts.commandState.confirmed=true;
   if(alive){
    // The host will replace this retained detail with a newly certified read.
    abort.abort();state=null;render();
    statusBanner.textContent='Transfer recorded. Close activity to refresh title and inventory.';
   }
   if(opts.commandState.syncMounted){opts.commandState.confirmed=false;opts.onChanged();}
  }catch(error){
   opts.commandState.pending.failed((error as {code?:string}|null)?.code,wasUncertain);
   if(alive)statusEl.textContent=`${opts.commandState.pending.command?'Transfer unconfirmed — retry original: ':'Transfer refused: '}${reason(error)}`;
  }finally{opts.commandState.busy=false;opts.commandState.syncMounted?.();}
 }

 function renderPendingFallback(){
  const cmd=opts.commandState.pending.command;
  if(!cmd||opts.workingContext===null)return;
  const box=el('div','storage-extrinsic-block');
  box.append(el('h4','storage-extrinsic-subhead','Pending working-gas transfer confirmation'));
  const body=cmd.body as Record<string,unknown>;
  const info=el('p','field-help',`Gas day ${String(body.gasDay??'')} · Evidence: ${String(body.evidence??'')}`);
  const retryBtn=el('button',undefined,'Retry original transfer');retryBtn.type='button';retryBtn.id='storage-owned-apply';
  const statusEl=el('p','field-help','An earlier working-gas title transfer is awaiting confirmation. Retry the original request.');
  statusEl.id='storage-owned-apply-status';statusEl.setAttribute('role','status');
  const syncFallback=()=>{retryBtn.disabled=opts.commandState.busy;};
  syncFormFn=syncFallback;
  retryBtn.onclick=()=>void submitTransfer(statusEl);
  syncFallback();
  box.append(info,retryBtn,statusEl);
  contentHost.append(box);
 }

 function render(){
  clearDisposers();
  syncFormFn=null;
  contentHost.replaceChildren();
  if(!state){renderPendingFallback();return;}
  const s=state;

  // 1. Transfers summary and reconciliation banner
  const transfersBox=el('div','storage-extrinsic-block');
  transfersBox.append(el('h4','storage-extrinsic-subhead','Working-gas title transfers'));
  const reconcileCount=s.transfers.filter(t=>t.reconciliationRequired).length;
  if(reconcileCount>0){
   transfersBox.append(el('p','storage-extrinsic-refusal',
    `${reconcileCount} working-gas ${reconcileCount===1?'transfer references':'transfers reference'} an earlier operator statement value that later changed. Accepted Owned Gas Holdings title is never rewritten automatically, and in-place lot quantity reconciliation for storage-injected lots is not yet supported — record any offsetting inventory movement separately rather than editing the original storage title evidence directly.`));
  }
  if(s.transfers.length){
   const tHost=el('div');
   transfersBox.append(tHost);
   let tLayout=emptyGridLayout();
   const tGrid=renderDataGrid(
    tHost,
    `storage-owned-transfers-${opts.tradeId}`,
    'storage-owned-transfers',
    ['Gas day','Direction','Account',`Gross (${opts.unit})`,`Net working gas (${opts.unit})`,`In-kind fuel (${opts.unit})`,'Actuals rev.','Status','Effective'],
    s.transfers.map(t=>[
     t.gasDay,ownedTransferDirectionLabel(t.direction),t.accountCode,
     t.grossQuantity,t.netQuantity,t.fuelQuantity,String(t.actualRevision),
     t.reconciliationRequired?'Reconciliation required':'Current',
     displayInstant(t.effectiveAt,opts.zone),
    ]),
    [3,4,5,6],
    ()=>false,
    {keys:['day','dir','acct','gross','net','fuel','rev','status','eff'],layout:tLayout,onLayout:v=>tLayout=v,pageSize:15},
   );
   disposers.push(()=>tGrid.destroy());
  }else{
   transfersBox.append(el('p','field-help','No working-gas title transfers have been recorded from this storage contract yet.'));
  }
  contentHost.append(transfersBox);

  // 2. Compatible Owned Gas Holdings inventory accounts and available working-gas lots
  const acctBox=el('div','storage-extrinsic-block');
  acctBox.append(el('h4','storage-extrinsic-subhead','Compatible Owned Gas Holdings accounts & available lots'));
  const lotRows=s.compatibleAccounts.flatMap(a=>a.lots.map(l=>({account:a,lot:l})));
  const injectedOn=new Map(s.transfers.filter(t=>t.direction==='injection').map(t=>[t.lotId,t.gasDay]));
  const lotNames=new Map(distinctChoices(lotRows.map(({lot})=>{
   const day=injectedOn.get(lot.lotId);
   return {value:lot.lotId,label:ownedOriginPolicyLabel(lot.originPolicy)+(day?' · '+day:'')};
  })).map(choice=>[choice.value,choice.label]));
  if(!s.compatibleAccounts.length){
   acctBox.append(el('p','field-help','No active owned-inventory Gas Owned Holdings accounts match this contract book, legal entity, quantity unit and currency.'));
  }else if(lotRows.length){
   const lHost=el('div');
   acctBox.append(lHost);
   let lLayout=emptyGridLayout();
   const lGrid=renderDataGrid(
    lHost,
    `storage-owned-lots-${opts.tradeId}`,
    'storage-owned-lots',
    ['Account','Mark curve','Origin',`Original (${opts.unit})`,`Remaining (${opts.unit})`,`Available (${opts.unit})`,'Available at'],
    lotRows.map(({account,lot})=>[
     account.code,account.markCurveCode,lotNames.get(lot.lotId)!,
     lot.quantity,lot.remainingQuantity,lot.availableQuantity,displayInstant(lot.availableAt,opts.zone),
    ]),
    [3,4,5],
    ()=>false,
    {keys:['acct','curve','origin','orig','rem','avail','availAt'],layout:lLayout,onLayout:v=>lLayout=v,pageSize:10},
   );
   disposers.push(()=>lGrid.destroy());
  }else{
   acctBox.append(el('p','field-help',
    `${s.compatibleAccounts.length} compatible owned-inventory ${s.compatibleAccounts.length===1?'account is':'accounts are'} available (${s.compatibleAccounts.map(a=>a.code).join(', ')}); no open working-gas lots are held yet.`));
  }
  contentHost.append(acctBox);

  // 3. Statement day transfer eligibility grid
  if(s.eligibleDays.length){
   const eligBox=el('div','storage-extrinsic-block');
   eligBox.append(el('h4','storage-extrinsic-subhead',`Completed gas day title eligibility (actuals revision ${s.latestActualsRevision})`));
   const eHost=el('div');
   eligBox.append(eHost);
   let eLayout=emptyGridLayout();
   const eGrid=renderDataGrid(
    eHost,
    `storage-owned-eligible-${opts.tradeId}`,
    'storage-owned-eligible',
    ['Gas day','Status','Direction',`Gross (${opts.unit})`,`Net (${opts.unit})`,`Fuel (${opts.unit})`,'Note'],
    s.eligibleDays.map(d=>[
     d.gasDay,ownedTransferStatusLabel(d.status),d.direction?ownedTransferDirectionLabel(d.direction):'—',
     d.grossQuantity??'—',d.netWorkingGasQuantity??'—',d.fuelShrinkageQuantity??'—',
     d.refusal??(d.accountCode?`Account ${d.accountCode}`:''),
    ]),
    [3,4,5],
    ()=>false,
    {keys:['day','status','dir','gross','net','fuel','note'],layout:eLayout,onLayout:v=>eLayout=v,pageSize:15},
   );
   disposers.push(()=>eGrid.destroy());
   contentHost.append(eligBox);
  }

  // 4. Working-context form to preview & apply working-gas transfer
  const readyDays=s.eligibleDays.filter(d=>d.status==='ready');
  const pendingGasDay=(opts.commandState.pending.command?.body as {gasDay?:string}|undefined)?.gasDay;
  const pendingMatchesReady=!!pendingGasDay&&readyDays.some(d=>d.gasDay===pendingGasDay);
  if(opts.workingContext!==null){
   if(opts.commandState.pending.command&&(!s.latestActualsId||!pendingMatchesReady||!s.compatibleAccounts.length)){
    renderPendingFallback();
   }else if(!s.latestActualsId){
    contentHost.append(el('p','field-help','Record a reconciled operator statement above before transferring working-gas title to Owned Gas Holdings.'));
   }else if(!s.compatibleAccounts.length){
    contentHost.append(el('p','field-help','Create a compatible owned-inventory Gas Owned Holdings account before transferring working-gas title.'));
   }else if(!readyDays.length){
    contentHost.append(el('p','field-help',s.transfers.length>0
     ?'All reconciled non-idle completed gas days in the current statement have already been transferred.'
     :'No reconciled non-idle completed gas days are currently ready to transfer.'));
   }else{
    const formBox=el('div','storage-extrinsic-block');
    formBox.append(el('h4','storage-extrinsic-subhead','Record working-gas title transfer'));
    const form=el('div','storage-extrinsic-form');
    const pendingBody=opts.commandState.pending.command?.body as {gasDay?:string;accountId?:string;lotId?:string|null;evidence?:string}|undefined;

    const daySel=el('select');daySel.id='storage-owned-day';
    daySel.append(new Option('Choose completed gas day…',''));
    for(const d of readyDays){
     daySel.append(new Option(`${d.gasDay} · ${ownedTransferDirectionLabel(d.direction??'')} · net ${d.netWorkingGasQuantity} ${opts.unit}`,d.gasDay));
    }
    if(pendingBody?.gasDay)daySel.value=pendingBody.gasDay;

    const acctSel=el('select');acctSel.id='storage-owned-account';
    acctSel.append(new Option('Choose inventory account…',''));
    for(const a of s.compatibleAccounts){
     acctSel.append(new Option(`${a.code} (${a.markCurveCode})`,a.accountId));
    }
    if(pendingBody?.accountId)acctSel.value=pendingBody.accountId;

    const lotSel=el('select');lotSel.id='storage-owned-lot';
    const lotRow=el('div','option-row');
    const lotLabel=el('label',undefined,'Source working-gas lot (withdrawals)');lotLabel.htmlFor=lotSel.id;
    lotRow.append(lotLabel,lotSel);

    const evInput=el('input');evInput.id='storage-owned-evidence';
    evInput.placeholder='Storage title transfer or withdrawal evidence';
    if(pendingBody?.evidence)evInput.value=pendingBody.evidence;

    const previewBtn=el('button','secondary','Preview transfer');previewBtn.type='button';previewBtn.id='storage-owned-preview';
    const applyBtn=el('button',undefined,'Record working-gas transfer');applyBtn.type='button';applyBtn.id='storage-owned-apply';
    const formStatus=el('p','field-help');formStatus.id='storage-owned-apply-status';formStatus.setAttribute('role','status');
    const previewBox=el('div');

    const selectedDay=()=>readyDays.find(d=>d.gasDay===daySel.value)??null;
    const refreshLots=()=>{
     const acct=s.compatibleAccounts.find(a=>a.accountId===acctSel.value);
     const prevVal=pendingBody?.lotId??lotSel.value;
     lotSel.replaceChildren(new Option('Choose working-gas lot…',''));
     if(acct){
      for(const l of acct.lots){
       lotSel.append(new Option(`${lotNames.get(l.lotId)} · avail ${l.availableQuantity} ${opts.unit} (${displayInstant(l.availableAt,opts.zone)})`,l.lotId));
      }
     }
     if(prevVal&&[...lotSel.options].some(o=>o.value===prevVal))lotSel.value=prevVal;
     const day=selectedDay();
     lotRow.hidden=day?.direction!=='withdrawal';
    };

    const renderPreview=()=>{
     previewBox.replaceChildren();
     if(!preview)return;
     const rows:[string,string][]=[
      ['Gas day',preview.gasDay],
      ['Direction',ownedTransferDirectionLabel(preview.direction)],
      ['Account',preview.accountCode],
      ['Gross volume',`${preview.grossQuantity} ${opts.unit}`],
      ['Net working gas',`${preview.netWorkingGasQuantity} ${opts.unit}`],
      ['In-kind fuel shrinkage',`${preview.fuelShrinkageQuantity} ${opts.unit}`],
     ];
     if(preview.lotId){
      rows.push(['Source lot',lotNames.get(preview.lotId)??preview.lotId],['Lot ID',preview.lotId]);
     }
     if(preview.lotAvailableBefore!==null&&preview.lotAvailableAfter!==null){
      rows.push(['Lot available before',`${preview.lotAvailableBefore} ${opts.unit}`]);
      rows.push(['Lot available after',`${preview.lotAvailableAfter} ${opts.unit}`]);
     }
     previewBox.append(auditDetails('Preview working-gas transfer (not yet recorded)',rows));
    };

    const syncForm=()=>{
     const busy=opts.commandState.busy;
     const hasPending=!!opts.commandState.pending.command;
     daySel.disabled=acctSel.disabled=lotSel.disabled=evInput.disabled=previewBtn.disabled=busy||hasPending;
     applyBtn.disabled=busy||(!preview&&!hasPending);
     applyBtn.textContent=hasPending?'Retry original transfer':'Record working-gas transfer';
     const day=selectedDay();
     lotRow.hidden=day?.direction!=='withdrawal';
    };
    syncFormFn=syncForm;

    const invalidate=()=>{
     if(opts.commandState.pending.command)return;
     if(preview){preview=null;renderPreview();formStatus.textContent='Selection changed; preview transfer again before recording.';}
     refreshLots();
     syncForm();
    };
    daySel.addEventListener('change',invalidate);
    acctSel.addEventListener('change',invalidate);
    lotSel.addEventListener('change',()=>{
     if(opts.commandState.pending.command)return;
     if(preview){preview=null;renderPreview();formStatus.textContent='Lot changed; preview transfer again before recording.';syncForm();}
    });

    previewBtn.onclick=()=>void(async()=>{
     if(opts.commandState.busy||opts.commandState.pending.command)return;
     const day=selectedDay();
     const built=buildOwnedTransferPayload({
      actualsId:s.latestActualsId!,gasDay:daySel.value,direction:day?.direction??'',
      accountId:acctSel.value,lotId:lotSel.value,evidence:evInput.value.trim()||'preview',
     });
     if(!built.ok){formStatus.textContent=built.error;return;}
     opts.commandState.busy=true;formStatus.textContent='Previewing working-gas transfer…';syncAll();
     try{
      const resp=await opts.api<OwnedBridgePreviewResponse>('gas-storage/owned-holdings/preview',{
       context:opts.readContext,tradeId:opts.tradeId,actualsId:built.payload.actualsId,
       gasDay:built.payload.gasDay,accountId:built.payload.accountId,lotId:built.payload.lotId,
      },abort.signal);
      if(!alive)return;
      preview=resp;
      renderPreview();
      formStatus.textContent='Preview verified. Enter evidence and record when ready.';
     }catch(error){
      if(alive){preview=null;renderPreview();formStatus.textContent=`Preview refused: ${reason(error)}`;}
     }finally{opts.commandState.busy=false;opts.commandState.syncMounted?.();}
    })();

    applyBtn.onclick=()=>void(async()=>{
     if(opts.commandState.busy)return;
     if(!opts.commandState.pending.command){
      if(!preview){formStatus.textContent='Preview the transfer before recording.';return;}
      const built=buildOwnedTransferPayload({
       actualsId:preview.actualsId,gasDay:preview.gasDay,direction:preview.direction,
       accountId:preview.accountId,lotId:preview.lotId??'',evidence:evInput.value,
      });
      if(!built.ok){formStatus.textContent=built.error;return;}
      opts.commandState.pending.begin('gas-storage/owned-holdings/apply',{
       context:opts.workingContext,tradeId:opts.tradeId,...built.payload,
      });
     }
     await submitTransfer(formStatus);
    })();

    const wrap=(labelText:string,ctrl:HTMLElement)=>{
     const w=el('div','option-row');const l=el('label',undefined,labelText);l.htmlFor=ctrl.id;w.append(l,ctrl);return w;
    };
    const params=el('div','storage-extrinsic-params');
    params.append(wrap('Completed gas day',daySel),wrap('Inventory account',acctSel));
    const actions=el('div','storage-extrinsic-actions');actions.append(previewBtn,applyBtn);
    form.append(params,lotRow,wrap('Evidence',evInput),actions,formStatus,previewBox);
    formBox.append(form);
    contentHost.append(formBox);

    refreshLots();
    renderPreview();
    if(opts.commandState.pending.command){
     formStatus.textContent='An earlier working-gas transfer is awaiting confirmation. Retry the original transfer.';
    }
    syncForm();
   }
  }else{
   contentHost.append(el('p','field-help','Record working-gas title transfers from the working Blotter view.'));
  }
 }

 async function loadBridge(){
  statusBanner.textContent='Loading working-gas title linkage…';
  try{
   const resp=await opts.api<OwnedBridgeReadResponse>('gas-storage/owned-holdings/read',{
    context:opts.readContext,tradeId:opts.tradeId,
   },abort.signal);
   if(!alive||abort.signal.aborted)return;
   state=resp;
   statusBanner.textContent='';
   render();
  }catch(error){
   if(!alive||abort.signal.aborted)return;
   state=null;preview=null;
   const code=(error as {code?:string}|null)?.code;
   if(code==='access_denied'||code==='gas_storage_denied'||code==='gas_owned_denied'){
    statusBanner.textContent='Working-gas title linkage requires Owned Gas Holdings read access.';
   }else{
    statusBanner.textContent=`Working-gas title linkage unavailable: ${reason(error)}`;
   }
   render();
  }
 }

 if(opts.commandState.pending.command)renderPendingFallback();
 if(opts.commandState.confirmed){
  queueMicrotask(()=>{if(alive&&opts.commandState.syncMounted===syncAll&&opts.commandState.confirmed){opts.commandState.confirmed=false;opts.onChanged();}});
 }
 void loadBridge();
 return()=>{alive=false;if(opts.commandState.syncMounted===syncAll)opts.commandState.syncMounted=undefined;abort.abort();clearDisposers();root.remove();};
}
