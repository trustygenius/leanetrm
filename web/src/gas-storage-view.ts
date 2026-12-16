import type {Holding} from './desk-model.js';
import {drawPath,drawRatchets,type PathStep,type RatchetBand} from './gas-storage-charts.js';
import {displayInstant,publicText} from './market-view.js';
import type {DetailRead,TermSection} from './position-panel.js';
import {valuationReason,type ValuationReason} from './valuation-status.js';
import {storageDayDetail,storagePathTable,storageSearchNames,type StoragePathDay,type StorageProposal} from './gas-storage-path.js';
import {clearStorageChart,planComparison,proposalPriceChart,renderInventoryComparison,renderStorageChart,storageObjectiveBasisNames} from './gas-storage-insight.js';
import {emptyGridLayout,renderDataGrid} from './data-grid.js';
import {
 createExtrinsicCommandState,
 mountGasStorageExtrinsic,
 storageModelLabel,
 type ActiveValuationPolicy,
 type ExtrinsicModelDescriptor,
 type ExtrinsicValuationView,
} from './gas-storage-extrinsic.js';
import {createActivityCommandState,mountGasStorageActivity} from './gas-storage-activity.js';
import {createOwnedBridgeCommandState,mountGasStorageOwnedBridge} from './gas-storage-owned-bridge.js';
import {PendingCommand} from './pending-command.js';

// A booked gas storage contract's Details: its entitlement and ratchets drawn, the plan in force with its inventory path,
// stochastic extrinsic valuation and valuation-policy governance, and controls to propose and record plans. Every figure,
// limit and refusal is the backend's.
type Api=<T>(path:string,body?:unknown,signal?:AbortSignal)=>Promise<T>;
const product='gas_storage',convention='gas_storage_trade_v1';
type Terms={unit:string;currency:string;commodity:string;injection_curve_code:string;withdrawal_curve_code:string;minimum_inventory:string;maximum_inventory:string;
 injection_fuel:string;withdrawal_fuel:string;ratchet_basis:string;flow_policy:string;fuel_basis:string;opening_inventory:string;terminal_minimum:string;terminal_maximum:string;
 injection_charge:string;withdrawal_charge:string;monthly_capacity_charge:string;term_from:string;term_to:string;clock_code:string;day_start_minute:number|string;payment_rule:{days:number|string}};
type Band={lower:string;upper:string;maximum_daily_injection:string;maximum_daily_withdrawal:string};
type Path=(StoragePathDay&{maximumDailyInjection:string;maximumDailyWithdrawal:string})[];
type InTermStatus={started:boolean;matured:boolean;hasForwardDays?:boolean;completedDayCount:number;inProgressDayCount:number;
 firstForwardGasDay:string|null;reconciledOpeningInventory:string|null;reconciledOpeningInventoryExact:string|null;
 actualsId:string|null;actualsRevision:number|null;planConvention:string;refusal:ValuationReason|null};
type Read={position:{tradeId:string;bindingId:string;instrumentType:string;measureLabel:string;unavailableReason:ValuationReason|null};terms:Terms;ratchets:Band[];
 days:{gas_day:string}[];plan:{revision:number|string;source:string;inventory_step:string|null;effective_at:string;actual_revision?:number|null}|null;path:Path|null;planRefusal:ValuationReason|null;planSearches:string[];
 inTerm?:InTermStatus|null;valuationPolicy?:ActiveValuationPolicy|null;extrinsicValuation?:ExtrinsicValuationView|null;extrinsicRefusal?:ValuationReason|null;extrinsicModels?:ExtrinsicModelDescriptor[]};
type Proposal=StorageProposal;
/** What the view needs of its host: something to hear that a plan or policy was recorded, so the position is read and valued again, and the
 *  working context a plan or policy is recorded under, which a view reading at retained knowledge does not itself hold: null where the window
 *  has none, which then proposes and records nothing. */
export type StorageHost={recorded:()=>void;working:Record<string,unknown>|null};
// A version this page has no words for is shown by its identifier, never hidden.
const names:Readonly<Record<string,string>>={gas_day_opening_inventory_band_v1:'By the band a gas day opens in',single_direction_per_gas_day_v1:'One direction per gas day',
 in_kind_fuel_at_storage_point_v1:'In kind, at the storage point',supplied:'Entered by the desk',...storageSearchNames};
const named=(code:string)=>names[code]??code;
const reason=(error:unknown)=>error instanceof Error?error.message:String(error);
function el<K extends keyof HTMLElementTagNameMap>(tag:K,className?:string,text?:string){
 const node=document.createElement(tag);if(className)node.className=className;if(text!==undefined)node.textContent=publicText(text);return node;
}
const bands=(rows:Band[]):RatchetBand[]=>rows.map(b=>({lower:b.lower,upper:b.upper,injection:b.maximum_daily_injection,withdrawal:b.maximum_daily_withdrawal}));
const steps=(days:StoragePathDay[]):PathStep[]=>days.map(d=>({label:d.gasDay,injection:d.injection,withdrawal:d.withdrawal,opening:d.opening,closing:d.closing,band:d.band}));
const start=(minute:number|string)=>{const m=Number(minute);return `${String(Math.floor(m/60)).padStart(2,'0')}:${String(m%60).padStart(2,'0')}`;};

export async function readGasStorageView(api:Api,context:Record<string,unknown>,h:Holding,host:StorageHost):Promise<DetailRead>{
 if(h.instrumentType!==product)throw Error('Select an exact gas storage contract.');
 const selected={context:{...context,convention},tradeId:h.tradeId};
 const read=await api<Read>('gas-storage/get',selected),t=read.terms,p=read.position;
 if(p?.tradeId!==h.tradeId||p.bindingId!==h.bindingId||p.instrumentType!==product||!Array.isArray(read.ratchets)||!read.ratchets.length||!read.days?.length)
  throw Error('The storage response does not match its selected trade. Refresh the Blotter.');
 const unavailable=p.unavailableReason===null?null:valuationReason(p.unavailableReason,product);
 const activePolicy=read.valuationPolicy??null;
 let busy=false,confirmed=false,syncMounted:(()=>void)|undefined;
 const pending=new PendingCommand(code=>!!code&&!code.endsWith('_outcome_unknown')&&(code.startsWith('gas_storage_')||['access_denied','historical_read_only','numeric_format','request_format'].includes(code)));
 const extrinsicState=createExtrinsicCommandState();
 const activityState=createActivityCommandState();
 const ownedBridgeState=createOwnedBridgeCommandState();
 return {amend:{allowed:false,reason:'Amending a booked storage contract is Coming soon.'},
  updatesBlocked:()=>busy||!!pending.command||extrinsicState.busy||extrinsicState.evaluating||!!extrinsicState.pending.command||activityState.busy||!!activityState.pendingActuals.command||!!activityState.pendingSettlement.command||ownedBridgeState.busy||!!ownedBridgeState.pending.command,
  unsaved:()=>!!pending.command||!!extrinsicState.pending.command||!!activityState.pendingActuals.command||!!activityState.pendingSettlement.command||!!ownedBridgeState.pending.command,
  view:zone=>{
  const terms:TermSection[]=[
   {title:'Gas storage contract',rows:[['Trade',h.tradeReference],['Instrument',h.instrumentReference],['Book',h.book],['Commodity',t.commodity],
    ['Contracted capacity',`${t.maximum_inventory} ${t.unit}`],['Minimum inventory',`${t.minimum_inventory} ${t.unit}`],
    ['Term',`${t.term_from} to ${t.term_to} (gas days from ${start(t.day_start_minute)}, ${t.clock_code})`],['Gas days',String(read.days.length)],
    ['Valuation model',activePolicy?`${storageModelLabel(activePolicy.model)} (rev ${activePolicy.revision})`:'Deterministic plan in force'],
    ['Value measure',p.measureLabel],
    ...(read.inTerm?.started?[['In-term status',read.inTerm.matured?'Matured · all gas days completed':read.inTerm.hasForwardDays===false&&!read.inTerm.refusal?'Final gas day in progress · awaiting closing actuals':read.inTerm.refusal?valuationReason(read.inTerm.refusal,product):
     `Actuals rev ${read.inTerm.actualsRevision??'none'} (${read.inTerm.completedDayCount} completed) · forward from ${read.inTerm.firstForwardGasDay} at ${read.inTerm.reconciledOpeningInventory} ${t.unit}`] as [string,string]]:[]),
    ...unavailable?[['Value unavailable',unavailable] as [string,string]]:[]]},
   {title:'Inventory',rows:[['Opening inventory',`${t.opening_inventory} ${t.unit}`],['Terminal inventory',`${t.terminal_minimum} to ${t.terminal_maximum} ${t.unit}`]]},
   {title:'Ratchets and fuel',rows:[['Ratchets apply',named(t.ratchet_basis)],['Daily flow',named(t.flow_policy)],
    ...read.ratchets.map((b,i)=>[`Band ${i+1} · ${b.lower} to ${b.upper} ${t.unit}`,`in ${b.maximum_daily_injection} · out ${b.maximum_daily_withdrawal} ${t.unit}/day`] as [string,string]),
    ['Injection fuel',t.injection_fuel],['Withdrawal fuel',t.withdrawal_fuel],['Fuel retained',named(t.fuel_basis)]]},
   {title:'Prices and charges',rows:[['Injection priced at',t.injection_curve_code],['Withdrawal priced at',t.withdrawal_curve_code],
    ['Injection charge',`${t.injection_charge} ${t.currency}/${t.unit}`],['Withdrawal charge',`${t.withdrawal_charge} ${t.currency}/${t.unit}`],
    ['Capacity charge',`${t.monthly_capacity_charge} ${t.currency}/${t.unit} of capacity each month`],['Paid',`${t.payment_rule.days} calendar days after each month`]]}];
  const history:TermSection[]=[{title:`Revision ${h.revision}`,rows:[['Booked',displayInstant(h.executedAt,zone)],['Booker',h.trader??''],['Trade date',h.booking.tradeDate??'Unavailable']]},
    ...(read.plan?[{title:`Plan revision ${read.plan.revision}`,rows:[['Source',named(read.plan.source)] as [string,string],['Effective',displayInstant(read.plan.effective_at,zone)] as [string,string],
     ...(read.plan.inventory_step?[['Inventory step',`${read.plan.inventory_step} ${t.unit}`] as [string,string]]:[]),
     ...(read.plan.actual_revision!=null?[['Branched from actuals',`Revision ${read.plan.actual_revision}`] as [string,string]]:[])]}]:[]),
    ...(activePolicy?[{title:`Valuation policy revision ${activePolicy.revision}`,rows:[['Model',storageModelLabel(activePolicy.model)] as [string,string],
     ['Effective',displayInstant(activePolicy.effectiveAt,zone)] as [string,string],['Reason',activePolicy.reason] as [string,string]]}]:[])];
  return {termsLabel:'Contract',terms,history,
   termsContent:(box:HTMLElement)=>{
    const root=el('section','storage-panel');root.dataset.ownControls='';
    const ratchets=el('div'),path=el('div'),daily=el('div'),state=el('p','field-help'),drawing={minimum:t.minimum_inventory,maximum:t.maximum_inventory,edges:read.ratchets.map(b=>b.upper),unit:t.unit,per:'day' as const};
    root.append(el('h3','option-section-title','Ratchets'),ratchets);
    const extrinsicHost=el('div');
    root.append(extrinsicHost);
    const disposeExtrinsic=mountGasStorageExtrinsic(extrinsicHost,{
     api,
     readContext:selected.context,
     workingContext:host.working?{...host.working,convention}:null,
     tradeId:h.tradeId,
     unit:t.unit,
     currency:t.currency,
     zone,
     drawing,
     bands:bands(read.ratchets),
     planPath:read.path,
     days:read.days,
     activePolicy,
     activeValuation:read.extrinsicValuation??null,
     activeRefusal:read.extrinsicRefusal??null,
     models:read.extrinsicModels??[],
     onRecorded:()=>host.recorded(),
     commandState:extrinsicState,
    });
    root.append(el('h3','option-section-title',read.plan?`Plan in force · revision ${read.plan.revision}`:'Plan'),state,path,daily);
    const disposeDaily=read.path?storagePathTable(daily,'storage-held-'+h.tradeId,read.path,t.unit):()=>{};
    const activityHost=el('div');
    root.append(activityHost);
    const disposeActivity=mountGasStorageActivity(activityHost,{
     api,
     readContext:selected.context,
     workingContext:host.working?{...host.working,convention}:null,
     tradeId:h.tradeId,
     instrumentId:p.bindingId,
     unit:t.unit,
     currency:t.currency,
     openingInventory:t.opening_inventory,
     zone,
     onChanged:()=>host.recorded(),
     commandState:activityState,
    });
    const ownedBridgeHost=el('div');
    root.append(ownedBridgeHost);
    const disposeOwnedBridge=mountGasStorageOwnedBridge(ownedBridgeHost,{
     api,
     readContext:selected.context,
     workingContext:host.working?{...host.working,convention}:null,
     tradeId:h.tradeId,
     unit:t.unit,
     zone,
     onChanged:()=>host.recorded(),
     commandState:ownedBridgeState,
    });
    drawRatchets(ratchets,{bands:bands(read.ratchets),unit:t.unit,per:'day',opening:read.inTerm?.reconciledOpeningInventory??t.opening_inventory,
     openingLabel:read.inTerm?.started&&read.inTerm.reconciledOpeningInventory?'Forward opening':'Opening',terminal:[t.terminal_minimum,t.terminal_maximum]});
    if(read.path){
     const inTermNote=read.inTerm?.started?(read.inTerm.matured?' · Term matured':read.inTerm.hasForwardDays===false&&!read.inTerm.refusal?' · Final gas day in progress':read.inTerm.refusal?` · ${valuationReason(read.inTerm.refusal,product)}`:
      ` · Forward from ${read.inTerm.firstForwardGasDay} at ${read.inTerm.reconciledOpeningInventory} ${t.unit} (actuals rev ${read.inTerm.actualsRevision??'none'})`):'';
     state.textContent=publicText(named(read.plan!.source)+inTermNote);
     const splitAt=read.inTerm?.started&&!read.inTerm.matured&&read.inTerm.hasForwardDays!==false&&!read.inTerm.refusal?read.inTerm.completedDayCount+read.inTerm.inProgressDayCount:undefined;
     drawPath(path,{...drawing,title:'Planned inventory and daily flows',steps:steps(read.path),splitAt,
      splitLabel:read.inTerm?.firstForwardGasDay?`Forward · ${read.inTerm.firstForwardGasDay}`:'Forward'});
    }
    else state.textContent=read.planRefusal?valuationReason(read.planRefusal,product):'No plan in force. Propose one from the forward curve, then record it.';
    const working=host.working;
    if(working===null){root.append(el('p','field-help','Propose and record a plan from the Blotter in the main window.'));box.append(root);return()=>{disposeExtrinsic();disposeActivity();disposeOwnedBridge();disposeDaily();root.remove();};}
    // Propose a plan at this close's forwards, review its path, and record it as the plan in force.
    const search=el('select'),step=el('input'),propose=el('button','secondary','Propose plan'),proposed=el('div'),compared=el('div','storage-plan-compare'),prices=el('div','storage-plan-prices'),proposedRows=el('div'),summary=el('p','field-help'),why=el('input'),adopt=el('button',undefined,'Record as plan'),said=el('p','field-help');
    search.id='storage-plan-search';search.append(new Option('Choose…',''),...(read.planSearches??[]).map(code=>new Option(storageSearchNames[code]??code,code)));
    step.id='storage-plan-step';step.inputMode='decimal';why.id='storage-plan-reason';propose.type=adopt.type='button';propose.id='storage-propose';adopt.id='storage-adopt';said.setAttribute('role','status');
    const searchLabel=el('label',undefined,'Plan search');searchLabel.htmlFor=search.id;
    const stepLabel=el('label',undefined,`Inventory step · ${t.unit}`);stepLabel.htmlFor=step.id;const whyLabel=el('label',undefined,'Reason');whyLabel.htmlFor=why.id;
    const stepRow=el('div','option-row'),whyRow=el('div','option-row');stepRow.append(stepLabel,step);whyRow.append(whyLabel,why);
    const adoption=el('div','storage-adoption');adoption.hidden=true;adoption.append(summary,proposed,compared,prices,proposedRows,whyRow,adopt);
    root.append(el('h3','option-section-title','Propose a plan'),el('p','field-help','Searches plans that move inventory in whole steps from the opening inventory, at this close\'s forward prices net of the commodity charges. A smaller step searches more plans.'),
     searchLabel,search,stepRow,propose,adoption,said);
    let proposal:Proposal|undefined,alive=true,disposeProposed:(()=>void)|undefined;
    // The proposal's prices and flows beside the recorded plan, by gas day; the selected day opens its exact path below.
    const showProposal=(result:Proposal)=>{
     disposeProposed?.();
     const basis=storageObjectiveBasisNames[result.objectiveBasis]??result.objectiveBasis;
     summary.textContent=publicText(result.inTerm
      ? `Remaining forward value: ${result.presentValue} ${result.currency} from ${result.firstForwardGasDay??'forward'} (reconciled opening ${result.reconciledOpeningInventory??'—'} ${t.unit}${result.actualsRevision!=null?`, actuals rev ${result.actualsRevision}`:''}), on a step of ${result.inventoryStep} ${t.unit}. Search objective: ${result.objective} ${result.currency} (${basis}).`
      : `Planned contract value: ${result.presentValue} ${result.currency}, including capacity charges, on a step of ${result.inventoryStep} ${t.unit}. Search objective: ${result.objective} ${result.currency} (${basis}).`);
     const proposalSplit=result.inTerm?(result.completedDayCount??0)+(result.inProgressDayCount??0):undefined;
     drawPath(proposed,{...drawing,title:result.inTerm?'Proposed inventory and daily flows (actuals + forward)':'Proposed inventory and daily flows',steps:steps(result.path),
      splitAt:proposalSplit,splitLabel:result.firstForwardGasDay?`Forward · ${result.firstForwardGasDay}`:'Forward'});
     if(read.path)renderInventoryComparison(compared,{title:'Proposed plan against the plan in force',unit:t.unit,minimum:t.minimum_inventory,maximum:t.maximum_inventory,
      bands:bands(read.ratchets),series:[{name:'Plan in force',style:'solid',days:read.path},{name:'Proposed plan',style:'dashed',days:result.path}]});
     renderStorageChart(prices,proposalPriceChart({currency:t.currency,prices:result.prices},t.unit));
     const table=planComparison(result,read.path,t.unit,t.currency),grid=el('div'),detail=el('div');
     proposedRows.append(el('h4','storage-extrinsic-subhead',read.path?'Proposed and recorded plan by gas day':'Proposed plan by gas day'),grid,detail);
     let layout=emptyGridLayout();
     const handle=renderDataGrid(grid,'storage-proposed-'+h.tradeId,read.path?'storage-plan-compare':'storage-plan-proposed',table.headers,table.rows,table.headers.map((_,i)=>i).slice(1),()=>false,
      {keys:table.headers.map((_,i)=>'c'+i),rowKeys:result.path.map(d=>d.gasDay),layout,onLayout:value=>layout=value,pageSize:31,
       onRowOpen:index=>{const d=result.path[index];storageDayDetail(detail,'storage-proposed-detail-'+h.tradeId,d);}});
     disposeProposed=()=>{handle.destroy();clearStorageChart(compared);clearStorageChart(prices);proposedRows.replaceChildren();};
    };
    const abort=new AbortController();
    const sync=()=>{
     propose.disabled=search.disabled=step.disabled=why.disabled=busy||!!pending.command;
     adopt.disabled=busy||(!proposal&&!pending.command);adopt.textContent=pending.command?'Retry the original plan':'Record as plan';
    };
    syncMounted=sync;
    const invalidate=()=>{
     if(pending.command)return;
     proposal=undefined;adoption.hidden=true;disposeProposed?.();disposeProposed=undefined;proposed.replaceChildren();summary.textContent='';said.textContent='';sync();
    };
    search.addEventListener('change',invalidate);step.addEventListener('input',invalidate);step.addEventListener('change',invalidate);
    propose.onclick=()=>void(async()=>{
     if(busy||pending.command)return;if(!search.value){said.textContent='Choose the plan search.';return;}if(!step.value.trim()){said.textContent='Enter the inventory step.';return;}
     busy=true;said.textContent='Searching…';sync();
     try{
      const result=await api<Proposal>('gas-storage/proposal',{...selected,search:{implementation:search.value,inventoryStep:step.value.trim()}},abort.signal);if(!alive)return;
      proposal=result;adoption.hidden=false;said.textContent='';
      showProposal(result);
     }catch(error){if(alive){adoption.hidden=true;proposal=undefined;said.textContent=`No plan was proposed: ${reason(error)}`;}}
     finally{busy=false;syncMounted?.();}
    })();
    adopt.onclick=()=>void(async()=>{
     if(busy)return;
     if(!pending.command){
      if(!proposal)return;if(!why.value.trim()){said.textContent='Enter the reason for recording this plan.';return;}
      const inTermFields=proposal.inTerm?{convention:proposal.planConvention??'gas_storage_in_term_plan_v1',actualsId:proposal.actualsId??null}:{};
      pending.begin('gas-storage/plan',{context:{...working,convention},tradeId:h.tradeId,expectedRevision:read.plan?Number(read.plan.revision):0,reason:why.value.trim(),
       source:{kind:proposal.implementation,inventoryStep:proposal.inventoryStep},days:proposal.path.map(d=>({gasDay:d.gasDay,injection:d.injection,withdrawal:d.withdrawal})),...inTermFields});
     }
     const command=pending.command!,wasUncertain=pending.sending();busy=true;said.textContent='Recording…';sync();
     try{
      const receipt=await api<{operationId:string;tradeId:string}>('gas-storage/plan',{...command.body,operationId:command.operationId});
      if(receipt?.operationId!==command.operationId||receipt.tradeId!==h.tradeId)throw Error('The response did not identify this plan request. Retry the original plan to confirm its outcome.');
      pending.clear();confirmed=true;
      if(alive)said.textContent='Plan recorded.';busy=false;
      if(syncMounted){confirmed=false;host.recorded();}
     }catch(error){pending.failed((error as {code?:string}|null)?.code,wasUncertain);if(alive)said.textContent=`${pending.command?'The plan is not confirmed. Retry the original plan: ':'Plan refused: '}${reason(error)}`;}
     finally{busy=false;syncMounted?.();}
    })();
    if(pending.command){
     adoption.hidden=false;summary.textContent='An earlier plan request is awaiting confirmation. Retry the original plan.';
     why.value=String(pending.command.body.reason);
    }
    sync();
    box.append(root);
    if(confirmed)queueMicrotask(()=>{if(alive&&syncMounted===sync&&confirmed){confirmed=false;host.recorded();}});
    return()=>{alive=false;if(syncMounted===sync)syncMounted=undefined;abort.abort();disposeExtrinsic();disposeActivity();disposeOwnedBridge();disposeDaily();disposeProposed?.();root.remove();};
   }};
 }};
}
