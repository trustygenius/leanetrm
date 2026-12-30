import {displayPaymentDate} from './payment-date.js';
import {holdingFormats,type CrudeHeld,type Holding} from './desk-model.js';
import {valuationReason} from './valuation-status.js';
import type {DetailRead,TermSection} from './position-panel.js';
import {displayExactInstant,friendly,displayName} from './market-view.js';
import {standardTemperature} from './crude-selection.js';
import {requireBoundInstrumentSides,renderInstrumentSides,type InstrumentSideGroup} from './instrument-sides.js';
type Api=<T>(path:string,body?:unknown)=>Promise<T>;
type Row=Record<string,string|number|null>;
export type CrudeTerms={assignmentCode:string;direction:string;considerationDirection:string;quantity:string;fixedPrice:string|null;handlingFee:string|null;handlingFeeDirection:string|null;handlingFeePaymentAt:string|null;paymentAt:string;deliveryFrom:string;deliveryTo:string;profile:string;tolerance:string;assessment?:{pricingMonth:string;publicationTime:string;publicationClock:{code:string};assessment:{curve:string};differential:string;provisionalPrice:string;provisionalDueAt:string}};
const direction=(value:string)=>value==='receive'?'Receive':value==='deliver'?'Deliver':value==='pay'?'Pay':value;
// Retained contractual facts remain inspectable when delivery has started and PV is unavailable.
export async function readCrudeView(api:Api,context:Record<string,unknown>,h:Holding):Promise<DetailRead>{
 const detail=await api<{head:{revision:number;instrument_id:string;request:CrudeTerms};physical:Row;profileName:string;sideGroups:InstrumentSideGroup[]}>('trading/crude',{context:{...context,convention:'trading_workspace_v1'},tradeId:h.tradeId,bindingId:h.bindingId,revision:Number(h.revision),instrumentType:'physical_crude'});
 if(String(detail.head.revision)!==h.revision||detail.head.instrument_id!==h.bindingId)throw Error('The crude position changed. Refresh the Blotter.');
 const composition=requireBoundInstrumentSides(detail.sideGroups,h.bindingId);
 return{amend:{allowed:false,reason:'Crude amendments and custody measurement conversion are not supported. Accepted certified receipts and invoice cash are separate operational facts.'},view:zone=>{
  const terms:TermSection[]=[{title:'Physical crude trade',rows:[['Trade',h.tradeReference],['Instrument',h.instrumentReference],['Book',h.book],['Value measure','PV']]},...heldSections(h),
   ...crudeInstrumentSections(detail,zone)];
  return{termsLabel:'Physical overview',terms,termsContent:(host:HTMLElement)=>renderInstrumentSides(host,composition,{zone,retained:true}),history:[{title:`Revision ${h.revision}`,rows:[['Booked',displayExactInstant(h.executedAt,zone)],['Booker',h.trader??''],['Trade date',h.booking.tradeDate??'Unavailable']]}]};
 }};
}

const partNames:Record<CrudeHeld['parts'][number]['part'],string>={undelivered:'Barrels still to be delivered',accepted_cash:'Unpaid cash on accepted barrels',in_store:'Barrels in store'};
// Every barrel counts once: still to be delivered, or accepted and then in store or sold. The backend values each part.
function heldSections(h:Holding):TermSection[]{
 if(!h.held)return [];
 const amount=(quantity:string)=>`${quantity} ${h.unit}`,{money}=holdingFormats(h);
 return [{title:'Delivery progress and value',rows:[['Accepted',amount(h.held.accepted)],['Released',amount(h.held.released)],['Still to be delivered',amount(h.held.undelivered)],
  ...h.held.parts.map(p=>[partNames[p.part],p.unavailableReason!==null?valuationReason(p.unavailableReason,'physical_crude'):`${money(p.presentValue!)} ${h.currency}`] as [string,string])]}];
}

export type CrudeInstrumentFacts={head:{revision:number;instrument_id:string;request:CrudeTerms};physical:Row;profileName:string};
export function crudeInstrumentSections(detail:CrudeInstrumentFacts,zone:string):TermSection[]{
 const t=detail.head.request,p=detail.physical,priceUnit=`${p.multiplier==='1'?'':p.multiplier+' '}${p.currency} / ${p.unit}`;
 return [   {title:'Crude',rows:[['Commodity',displayName(String(p.commodity_name))],['Grade',displayName(String(p.grade_name))],['Facility',displayName(String(p.facility_name))],['Custody point',displayName(String(p.custody_point_name))],['Physical direction',direction(t.direction)],['Contract volume',`${t.quantity} ${p.unit}`],['Standard temperature',standardTemperature(String(p.standard_temperature),String(p.temperature_scale))],['Delivery',`${displayExactInstant(t.deliveryFrom,zone)} to ${displayExactInstant(t.deliveryTo,zone)} · exclusive`],['Pricing curve',displayName(String(p.curve_name))],['Profile',displayName(detail.profileName)],['Tolerance',t.tolerance]]},
   t.assessment?{title:'Monthly assessment',rows:[['Consideration direction',direction(t.considerationDirection)],['Pricing month',t.assessment.pricingMonth],['Assessment source',friendly(t.assessment.assessment.curve)],['Publication',`${t.assessment.publicationTime} · ${friendly(t.assessment.publicationClock.code)}`],['Differential',t.assessment.differential],['Provisional price',t.assessment.provisionalPrice],['Price unit',priceUnit],['Provisional due',displayPaymentDate(t.assessment.provisionalDueAt)],['Final due',displayPaymentDate(t.paymentAt)]]}:
   {title:'Fixed price',rows:[['Consideration direction',direction(t.considerationDirection)],['Fixed price',t.fixedPrice??'Unavailable'],['Price unit',priceUnit],['Payment',displayPaymentDate(t.paymentAt)]]},
   {title:'Handling fee',rows:t.handlingFee===null?[['Handling fee','None']]:[['Handling fee',t.handlingFee],['Price unit',priceUnit],['Handling fee direction',direction(t.handlingFeeDirection!)],['Payment',displayPaymentDate(t.handlingFeePaymentAt!)]]}];
}
