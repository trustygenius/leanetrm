import type {ChartPoint,ChartSpec} from './chart-view.js';
import {operatingQuantityLabel} from './display-labels.js';
import {operatingParameterFields,type StructuredPowerKind} from './structured-power-model.js';
// Charts of one supplied-plan result. Every plotted figure is a backend quantity, present value or contribution, and every
// reference line is a saved facility parameter in the same unit. Nothing is converted, netted or summed here; a limit stated in
// another unit (a MW rating against interval MWh) is not drawn.

export type PlanFraction={numerator:string;denominator:string};
export type PlanQuantity=PlanFraction&{specification:{code:string}};
export type PlanInterval={start:string;end:string};
export type PlanResult={kind:string;intervals:{interval:PlanInterval;quantities:{name:string;quantity:PlanQuantity}[]}[];
 valuation:{currency:{code:string};currencyLabel?:string;sides:{id:string;name:string;contribution:PlanFraction;rows:{interval:PlanInterval;presentValue:PlanFraction}[]}[]}|null};
/** How the page names an instant, a quantity unit, a Side, a money amount and the valuation currency. */
export type PlanLabels={instant:(at:string)=>string;quantity:(code:string)=>string;side:(name:string)=>string;money:(value:string)=>string;currency:string};

export const exactText=(value:PlanFraction)=>value.denominator==='1'?value.numerator:`${value.numerator}/${value.denominator}`;
type Flow={name:string;below?:true};
const flows:Record<StructuredPowerKind,{title:string;names:Flow[]}[]>={
 battery:[{title:'Grid charge and discharge by interval',names:[{name:'grid_discharge'},{name:'grid_charge',below:true}]}],
 thermal:[{title:'Energy output by interval',names:[{name:'energy_output'}]},{title:'Fuel by interval',names:[{name:'guaranteed_fuel'},{name:'consumption_fuel'}]}],
 solar:[{title:'Solar energy by interval',names:[{name:'physical_energy'},{name:'delivery_obligation'},{name:'payment_energy'},{name:'replacement_energy'},{name:'surplus_energy'}]}],
};
const known=(kind:string):kind is StructuredPowerKind=>Object.hasOwn(flows,kind);

/** The result's quantities as one row per interval and one column per quantity name, in the backend's order. */
export function operatingPlanIntervalRows(result:Pick<PlanResult,'intervals'>){
 const names=result.intervals[0]?.quantities.map(q=>q.name)??[],units=result.intervals[0]?.quantities.map(q=>q.quantity.specification.code)??[];
 const rows=result.intervals.map(row=>{
  if(row.quantities.length!==names.length||row.quantities.some((q,i)=>q.name!==names[i]||q.quantity.specification.code!==units[i]))
   throw Error('Every interval of a supplied-plan result must state the same quantities in the same units.');
  return {interval:row.interval,values:row.quantities.map(q=>exactText(q.quantity))};
 });
 return {names,units,rows};
}

export function operatingPlanCharts(result:PlanResult,parameters:Readonly<Record<string,unknown>>|undefined,labels:PlanLabels):ChartSpec[]{
 if(!known(result.kind))throw Error('This supplied-plan result names an operating kind the page does not know.');
 const table=operatingPlanIntervalRows(result),column=(name:string)=>table.names.indexOf(name);
 const unitOf=(names:string[])=>{
  const codes=new Set(names.map(name=>table.units[column(name)]));
  if(codes.size!==1)throw Error('A supplied-plan chart needs one quantity unit for all of its series.');
  return labels.quantity([...codes][0]);
 };
 const charts:ChartSpec[]=[];
 if(table.rows.length){
  for(const chart of flows[result.kind]){
   const present=chart.names.filter(flow=>column(flow.name)>=0);if(!present.length)continue;
   charts.push({title:chart.title,axis:'delivery',categoryTitle:'Interval start',kind:'bar',unit:unitOf(present.map(f=>f.name)),
    ...(present.some(f=>f.below)?{subtitle:'Grid charge is drawn below zero.'}:{}),
    series:present.map(flow=>({name:operatingQuantityLabel(flow.name),points:table.rows.map(row=>({x:row.interval.start,label:labels.instant(row.interval.start),
     y:row.values[column(flow.name)],...(flow.below?{direction:'negative' as const}:{})}))}))});
  }
  if(result.kind==='battery'&&column('opening_stored_energy')>=0&&column('closing_stored_energy')>=0){
   const unit=unitOf(['opening_stored_energy','closing_stored_energy']),first=table.rows[0];
   const points:ChartPoint[]=[{x:first.interval.start,label:labels.instant(first.interval.start),y:first.values[column('opening_stored_energy')]},
    ...table.rows.map(row=>({x:row.interval.end,label:labels.instant(row.interval.end),y:row.values[column('closing_stored_energy')]}))];
   const limits=operatingParameterFields('battery').filter(field=>['minimumStoredMwh','maximumStoredMwh'].includes(field.key)&&typeof parameters?.[field.key]==='string');
   charts.push({title:'Stored energy',subtitle:'Opening state, then each interval’s closing state, against the saved usable limits.',axis:'delivery',categoryTitle:'Instant',kind:'line',unit,
    references:limits.map(field=>{const value=parameters![field.key] as string;return {value,label:`${field.label.replace(/ \(MWh\)$/,'')} · ${value} ${unit}`};}),
    series:[{name:'Stored energy',points}]});
  }
 }
 const value=result.valuation;
 if(value){
  const currency=labels.currency;
  charts.push({title:'Signed contribution by side',axis:'category',categoryTitle:'Side',kind:'bar',orientation:'horizontal',colorBySign:true,unit:currency,
   series:[{name:'Contribution',points:value.sides.map(side=>({x:side.id,label:labels.side(side.name),y:exactText(side.contribution),text:labels.money(exactText(side.contribution))}))}]});
  // Every side is drawn over the same intervals in time order; an interval a side has no row for is a gap, not a zero.
  const key=(interval:PlanInterval)=>`${interval.start}/${interval.end}`,intervals=new Map<string,PlanInterval>();
  for(const side of value.sides)for(const row of side.rows)intervals.set(key(row.interval),row.interval);
  const ordered=[...intervals.values()].sort((a,b)=>Date.parse(a.start)-Date.parse(b.start)||Date.parse(a.end)-Date.parse(b.end));
  if(ordered.length)charts.push({title:'Gross present value by interval',subtitle:'Each side’s gross amounts before its sign; the side summary states the signed contributions.',
   axis:'delivery',categoryTitle:'Interval start',kind:'bar',unit:currency,
   series:value.sides.map(side=>{const rows=new Map(side.rows.map(row=>[key(row.interval),row]));
    return {id:side.id,name:labels.side(side.name),points:ordered.map(interval=>{const row=rows.get(key(interval));return {x:key(interval),label:labels.instant(interval.start),y:row?exactText(row.presentValue):null};})};})});
 }
 return charts;
}
