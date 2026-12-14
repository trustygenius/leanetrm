import type {Holding} from './desk-model.js';
import type {DetailRead,TermSection} from './position-panel.js';
import {requireBoundInstrumentSides,renderInstrumentSides,type InstrumentSideGroup} from './instrument-sides.js';
import {displayExactInstant,displayInstant} from './market-view.js';
import {retainedKnowledge} from './read-references.js';
import {sameUtcInstant} from './user-time.js';
import {valuationReason,type ValuationReason} from './valuation-status.js';
import {
 batteryModelLabel,
 createBatteryExtrinsicCommandState,
 mountBatteryExtrinsic,
 type BatteryActiveValuationPolicy,
 type BatteryExtrinsicModelDescriptor,
 type BatteryExtrinsicValuationView,
} from './battery-extrinsic.js';
import {
 createThermalExtrinsicCommandState,
 mountThermalTollExtrinsic,
 thermalModelLabel,
 type ThermalActiveValuationPolicy,
 type ThermalExtrinsicModelDescriptor,
 type ThermalExtrinsicValuationView,
} from './thermal-toll-extrinsic.js';

type Api=<T>(path:string,body?:unknown,signal?:AbortSignal)=>Promise<T>;
type Source={snapshotId:string;contextId:string;asOf:string;businessDate:string;knownAt:string};
type Saved={
 tradeId:string;
 bindingId?:string;
 instrumentId:string;
 revision:number;
 resourceKind?:string;
 sideGroups:InstrumentSideGroup[];
 retainedSource:Source;
 context:{contextId:string;effectiveOn:string;knownAt:string};
 asOf:string;
 valuationPolicy?:ThermalActiveValuationPolicy|BatteryActiveValuationPolicy|null;
 extrinsicValuation?:ThermalExtrinsicValuationView|BatteryExtrinsicValuationView|null;
 extrinsicRefusal?:ValuationReason|null;
 extrinsicModels?:ThermalExtrinsicModelDescriptor[]|BatteryExtrinsicModelDescriptor[];
};

export type OperatingHost={recorded:()=>void;working:Record<string,unknown>|null};

export async function readRetainedSideTrade(
 api:Api,
 context:Record<string,unknown>,
 holding:Holding,
 host?:OperatingHost,
):Promise<DetailRead>{
 const operating=holding.instrumentType==='operating_right';
 if(!operating&&holding.instrumentType!=='rec_forward')throw Error('Select an exact supported retained Side contract.');
 const convention=operating?'trading_workspace_v1':'rec_forward_v1';
 const requested={...context,convention},revision=Number(holding.revision);
 const result=await api<Saved>(operating?'physical/power-trades/get':'rec/trades/get',{
  context:requested,tradeId:holding.tradeId,revision,...operating?{snapshotId:context.snapshotId,bindingId:holding.bindingId}:{}});
 const source=result.retainedSource;
 const expectedInstrument=operating?holding.bindingId:(holding.instrumentId??holding.contractId??holding.bindingId);
 const responseBinding=result.bindingId??result.instrumentId;
 if(result.tradeId!==holding.tradeId||result.instrumentId!==expectedInstrument||responseBinding!==holding.bindingId||result.revision!==revision||
  !source||source.snapshotId!==context.snapshotId||typeof source.contextId!=='string'||!source.contextId||source.contextId!==result.context?.contextId||
  source.businessDate!==result.context.effectiveOn||!sameUtcInstant(source.asOf,result.asOf)||!sameUtcInstant(source.knownAt,result.context.knownAt)||
  context.knowledgeMode==='retained'&&source.contextId!==context.contextId)
  throw Error('The retained Side response does not match its exact source, trade, binding and revision. Refresh the selected view.');
 const groups=requireBoundInstrumentSides(result.sideGroups,holding.bindingId);
 const isThermal=operating&&result.resourceKind==='thermal';
 const isBattery=operating&&result.resourceKind==='battery';
 const hasExtrinsic=isThermal||isBattery;
 const activePolicy=hasExtrinsic?(result.valuationPolicy??null):null;
 const thermalState=isThermal?createThermalExtrinsicCommandState():null;
 const batteryState=isBattery?createBatteryExtrinsicCommandState():null;
 const activeState=thermalState??batteryState;
 const modelLabel=(code:string)=>isBattery?batteryModelLabel(code):thermalModelLabel(code);
 const unavailable=holding.unavailableReason===null
  ? null
  : (operating?valuationReason(holding.unavailableReason as ValuationReason,'operating_right'):String(holding.unavailableReason));
 return{
  amend:{allowed:false,reason:'This retained contract is read-only. Use its supported workspace for changes.'},
  ...(activeState?{
   updatesBlocked:()=>activeState.busy||activeState.evaluating||!!activeState.pending.command,
   unsaved:()=>!!activeState.pending.command,
  }:{}),
  view:zone=>{
   const terms:TermSection[]=[{title:operating?'Operating-right contract':'REC forward contract',rows:[
    ['Trade',holding.tradeReference],['Instrument',holding.instrumentReference],['Book',holding.book],
    ['Business date',source.businessDate],['As of',displayExactInstant(source.asOf,zone)],['Knowledge cutoff',displayExactInstant(source.knownAt,zone)],
    ...(hasExtrinsic?[['Valuation model',activePolicy?`${modelLabel(activePolicy.model)} (rev ${activePolicy.revision})`:'Supplied dispatch plan (static)'] as [string,string]]:[]),
    ...unavailable?[['Value unavailable',unavailable] as [string,string]]:[]]}];
   const history:TermSection[]=[
    {title:`Revision ${holding.revision}`,rows:[['Booked',displayExactInstant(holding.executedAt,zone)],['Booker',holding.trader??''],['Trade date',holding.booking.tradeDate??'Unavailable']]},
    ...(activePolicy?[{title:`Valuation policy revision ${activePolicy.revision}`,rows:[
     ['Model',modelLabel(activePolicy.model)] as [string,string],
     ['Effective',displayInstant(activePolicy.effectiveAt,zone)] as [string,string],
     ['Reason',activePolicy.reason] as [string,string],
    ]}]:[]),
   ];
   return{
    termsLabel:'Retained contract Sides',
    terms,
    termsContent:container=>{
     const disposers:(()=>void)[]=[];
     const extrinsicReadContext=context.knowledgeMode==='retained'?requested:{...requested,...retainedKnowledge(result.context)};
     const extrinsicWorkingContext=host?.working?{...host.working,convention}:null;
     if(isThermal&&thermalState){
      const extrinsicHost=document.createElement('div');
      extrinsicHost.className='thermal-extrinsic-host';
      extrinsicHost.dataset.ownControls='';
      container.append(extrinsicHost);
      disposers.push(mountThermalTollExtrinsic(extrinsicHost,{
       api,
       readContext:extrinsicReadContext,
       workingContext:extrinsicWorkingContext,
       tradeId:holding.tradeId,
       zone,
       activePolicy:activePolicy as ThermalActiveValuationPolicy|null,
       activeValuation:(result.extrinsicValuation??null) as ThermalExtrinsicValuationView|null,
       activeRefusal:result.extrinsicRefusal??null,
       models:(result.extrinsicModels??[]) as ThermalExtrinsicModelDescriptor[],
       onRecorded:()=>host?.recorded(),
       commandState:thermalState,
      }));
      disposers.push(()=>extrinsicHost.remove());
     }else if(isBattery&&batteryState){
      const extrinsicHost=document.createElement('div');
      extrinsicHost.className='thermal-extrinsic-host battery-extrinsic-host';
      extrinsicHost.dataset.ownControls='';
      container.append(extrinsicHost);
      disposers.push(mountBatteryExtrinsic(extrinsicHost,{
       api,
       readContext:extrinsicReadContext,
       workingContext:extrinsicWorkingContext,
       tradeId:holding.tradeId,
       zone,
       activePolicy:activePolicy as BatteryActiveValuationPolicy|null,
       activeValuation:(result.extrinsicValuation??null) as BatteryExtrinsicValuationView|null,
       activeRefusal:result.extrinsicRefusal??null,
       models:(result.extrinsicModels??[]) as BatteryExtrinsicModelDescriptor[],
       onRecorded:()=>host?.recorded(),
       commandState:batteryState,
      }));
      disposers.push(()=>extrinsicHost.remove());
     }
     const content=document.createElement('div');
     if(operating)content.dataset.operatingSideComposition='';else content.dataset.recSideComposition='';
     container.append(content);
     const remove=renderInstrumentSides(content,groups,{zone,retained:true});
     disposers.push(()=>{remove();content.remove();});
     return()=>{while(disposers.length)disposers.pop()!();};
    },
    history,
   };
  },
 };
}
