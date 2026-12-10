import type {Holding} from './desk-model.js';
import {displayDate,displayInstant} from './market-view.js';
import type {DetailRead} from './position-panel.js';
import {valuationReason,type ValuationReason} from './valuation-status.js';
import {amountText,prepareAmountDisplay} from './amount-display.js';
import {renderDataGrid,emptyGridLayout} from './data-grid.js';
import {clearChart,renderChart} from './chart-view.js';

type Api=<T>(path:string,body?:unknown,signal?:AbortSignal)=>Promise<T>;
const product='heat_rate_call',convention='heat_rate_call_trade_v1';
type Exercise={power_contract_id:string;fuel_contract_id:string;delivery_day:string;exercise_at:string;payment_at:string;energy_per_unit:string};
type Position={definitionRevisionId:string;tradeId:string;bindingId:string;instrumentType:string;quantity:string;unit:string;direction:string;curve:string;fuelCurve:string;
 heatRate:string;heatRateUnit:string;strike:string;currency:string;strikeUnit:string;exerciseEnergyUnit:string;exerciseStyle:string;model:string;deliveryFrom:string;deliveryTo:string;
 measureLabel:string;presentValue?:string;unavailableReason:ValuationReason|null};
type Read={position:Position;exercises:Exercise[]};
const styles:Readonly<Record<string,string>>={daily_automatic_cash_exercise_v1:'Daily, automatic, cash settled'};
const models:Readonly<Record<string,string>>={spread_call_kirk_lognormal_v1:'Two-price spread call (Kirk)'};
const named=(names:Readonly<Record<string,string>>,code:string)=>{if(!Object.hasOwn(names,code))throw Error('The option names a version this page does not know. Refresh the Blotter.');return names[code];};
let exerciseLayout=emptyGridLayout();

/** The retained terms, dated exercises and strip value of one booked heat-rate call option. Every value shown is the backend's. */
export async function readHeatRateCallView(api:Api,context:Record<string,unknown>,h:Holding,openContract?:(curve:string,id:string,definition:string)=>void):Promise<DetailRead>{
 if(h.instrumentType!==product)throw Error('Select an exact heat-rate call option.');
 const {position:p,exercises}=await api<Read>('heat-rate-calls/get',{context:{...context,convention},tradeId:h.tradeId});
 if(p?.tradeId!==h.tradeId||p.bindingId!==h.bindingId||p.instrumentType!==product||!Array.isArray(exercises)||!exercises.length)
  throw Error('The option response does not match its selected trade. Refresh the Blotter.');
 const unavailable=p.unavailableReason===null?null:valuationReason(p.unavailableReason,product);
 if(p.presentValue!==undefined)await prepareAmountDisplay({presentValue:p.presentValue},body=>api<string[]>('amounts/display',body));
 const links=!!openContract&&p.definitionRevisionId===h.definitionRevisionId,first=exercises[0],last=exercises.at(-1)!;
 return {amend:{allowed:false,reason:'Amending a booked heat-rate call option is Coming soon.'},view:zone=>({
  termsLabel:'Option terms',
  termsContent:(host:HTMLElement)=>{
   const el=<K extends keyof HTMLElementTagNameMap>(tag:K,text?:string)=>{const node=document.createElement(tag);if(text!==undefined)node.textContent=text;return node;};
   const section=el('section');section.className='heat-rate-call-exercises';section.append(el('h3','Exercise schedule'));
   const scope=el('p','This read returns the strip’s total value. Values and exercise determinations by delivery day are not available yet.');scope.className='field-help';section.append(scope);
   const chart=el('div');chart.className='chart';section.append(chart);
   const table=el('div');section.append(table);
   const contracts=el('div');contracts.className='option-exercise-contracts';
   const chosen=el('p',links?'Select a delivery day to open its retained power and fuel contracts.':'');chosen.className='field-help';
   const buttons=el('div');buttons.className='options-underlying-links';contracts.append(chosen,buttons);section.append(contracts);host.append(section);
   renderChart(chart,{title:'Exercise energy per capacity unit',subtitle:'Retained at booking for each delivery day.',axis:'delivery',categoryTitle:'Delivery day',kind:'bar',
    unit:`${p.exerciseEnergyUnit} per ${p.unit}`,series:[{name:'Energy per capacity unit',points:exercises.map(e=>({x:e.delivery_day,label:displayDate(e.delivery_day),y:e.energy_per_unit}))}]});
   function show(exercise:Exercise){
    buttons.replaceChildren();chosen.textContent=links?`Underlying contracts for ${displayDate(exercise.delivery_day)}`:'';if(!links)return;
    for(const [role,curve,id] of [['Power',p.curve,exercise.power_contract_id],['Fuel',p.fuelCurve,exercise.fuel_contract_id]]){
     if(!id)continue;
     const link=el('button',role+' · '+curve);link.type='button';link.className='secondary';
     link.title='Open the '+role.toLowerCase()+' contract for '+displayDate(exercise.delivery_day);
     link.onclick=()=>openContract!(curve,id,p.definitionRevisionId);buttons.append(link);
    }
   }
   const rows=exercises.map(e=>[e.delivery_day,e.energy_per_unit,e.exercise_at,e.payment_at]);
   const grid=renderDataGrid(table,'heat-rate-call-exercises',h.tradeId,['Delivery day',`Energy · ${p.exerciseEnergyUnit} per ${p.unit}`,'Exercise','Payment'],rows,[1],()=>false,{
    keys:['day','energy','exercise','payment'],rowKeys:exercises.map(e=>e.delivery_day),layout:exerciseLayout,onLayout:value=>{exerciseLayout=value;},pageSize:25,
    displayRows:exercises.map(e=>[displayDate(e.delivery_day),e.energy_per_unit,displayInstant(e.exercise_at,zone),displayInstant(e.payment_at,zone)]),
    onRowOpen:index=>{show(exercises[index]);return true;}});
   return ()=>{grid.destroy();clearChart(chart);section.remove();};
  },
  terms:[
   {title:'Heat-rate call option',rows:[['Trade',h.tradeReference],['Instrument',h.instrumentReference],['Book',h.book],
    ['Side',p.direction==='buy'?'Bought':'Written'],['Capacity',`${p.quantity.replace(/^-/,'')} ${p.unit}`],
    ['Power curve',p.curve],['Fuel curve',p.fuelCurve],['Heat rate',`${p.heatRate} ${p.heatRateUnit}`],['Strike',`${p.strike} ${p.strikeUnit}`],
    ['Exercise',named(styles,p.exerciseStyle)],['Model',named(models,p.model)],['Value measure',p.measureLabel],
    ...p.presentValue!==undefined?[['Present value',`${amountText(p.presentValue,'money')} ${p.currency}`] as [string,string]]:[],
    ...unavailable?[['Value unavailable',unavailable] as [string,string]]:[]]},
   {title:'Exercise days',rows:[['Days',String(exercises.length)],['First delivery day',displayDate(first.delivery_day)],['Last delivery day',displayDate(last.delivery_day)]]}],
  history:[{title:`Revision ${h.revision}`,rows:[['Booked',displayInstant(h.executedAt,zone)],['Booker',h.trader??''],['Trade date',h.booking.tradeDate??'Unavailable']]}],
 })};
}
