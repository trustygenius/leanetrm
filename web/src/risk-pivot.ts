import type {RiskFactorResult,RiskTotal,RiskValues} from './risk-report.js';
import {movedTotals,type RiskMetric} from './risk-results.js';

/** A pivot arranges a sensitivity report's own book totals by two of their dimensions. It is presentation of server values only:
 *  each value is an independent shock and overlapping exposures are not added, so a cell that several values fall in lists them,
 *  each with what tells it apart, and there is no total row, column or cell. */
export type PivotDimension='curve'|'delivery'|'book'|'measure'|'factor';
export const pivotDimensionLabels:Record<PivotDimension,string>={curve:'Curve',delivery:'Delivery period',book:'Book',measure:'Measure',factor:'Shocked factor'};
export const pivotDimensions=Object.keys(pivotDimensionLabels) as PivotDimension[];
export type PivotHeading={key:string;label:string};
/** One book total of one shock: the chosen value as the report states it, its unit, and what tells it from the others in its cell. */
export type PivotValue={exact:string;values:RiskValues;unit:string;tells:string[]};
export type Pivot={available:false;reason:string}|{available:true;rows:PivotHeading[];columns:PivotHeading[];cells:PivotValue[][][];unit:string|null};

// The report states each factor's request beside its label; a delivery bucket's period is the request's own.
type Factor=RiskFactorResult['factor']&{factor?:{target?:{from?:string|null;to?:string|null}}};
type Point={factor:Factor;total:RiskTotal;value:PivotValue};
type Placed=PivotHeading&{order?:readonly number[]};
// What makes a pivot unavailable; anything else that goes wrong is a fault and is thrown as it is.
class Unavailable extends Error{}

const monthNames=['Jan','Feb','Mar','Apr','May','Jun','Jul','Aug','Sep','Oct','Nov','Dec'];
type Day={year:number;month:number;day:number;at:number};
function dayOf(text:string):Day{
 const found=/^(\d{4})-(\d{2})-(\d{2})$/.exec(text),year=Number(found?.[1]),month=Number(found?.[2]),day=Number(found?.[3]),at=Date.UTC(year,month-1,day),read=new Date(at);
 if(!found||read.getUTCFullYear()!==year||read.getUTCMonth()!==month-1||read.getUTCDate()!==day)throw new Unavailable(`The report states a delivery date that cannot be read: ${text}.`);
 return {year,month,day,at};
}
/** A delivery period from its first day to its exclusive end, worded as the report words a factor's period: a month, a run of
 *  whole months, one day, or both dates. The dates are contractual calendar dates and take no time zone. */
export function deliveryPeriodLabel(from:string,to:string):string{
 const a=dayOf(from),b=dayOf(to);
 const month=(d:Day)=>`${monthNames[d.month-1]} ${d.year}`,day=(d:Day)=>`${monthNames[d.month-1]} ${d.day}, ${d.year}`;
 if(a.day===1&&b.day===1&&b.at>a.at){
  const months=b.year*12+b.month-(a.year*12+a.month),last=b.month===1?{...b,year:b.year-1,month:12}:{...b,month:b.month-1};
  return months===1?month(a):`${month(a)} – ${month(last)}`;
 }
 return b.at-a.at===86400000?day(a):`${day(a)} to ${day(b)}, exclusive`;
}

const whole:Placed={key:'whole',label:'Whole curve',order:[1]},selected:Placed={key:'points',label:'Selected curve points',order:[2]},unstated:Placed={key:'unstated',label:'Delivery period not stated',order:[3]};
const period=(from:string,to:string):Placed=>({key:`${from}/${to}`,label:deliveryPeriodLabel(from,to),order:[0,dayOf(from).at,dayOf(to).at]});
// A factor is placed only in a period its report states. A whole-curve shock and a selection of points have none of their own, and
// a factor of a kind this page does not know, or with half a period, is not placed in another's.
function deliveryOf(f:Factor):Placed{
 if(f.kind==='delivery_bucket'){const target=f.factor?.target;return target?.from&&target.to?period(target.from,target.to):unstated;}
 if(f.deliveryFrom&&f.deliveryTo)return period(f.deliveryFrom,f.deliveryTo);
 if(f.deliveryFrom||f.deliveryTo)return unstated;
 return f.kind==='parallel'?whole:f.kind==='points'?selected:unstated;
}
function curveOf(f:Factor):string{
 if(!Array.isArray(f.curves)||f.curves.length!==1||!f.curves[0])throw new Unavailable('A shocked factor of this report names no single curve, so the report cannot be arranged by curve.');
 return f.curves[0];
}
// The report names a factor as its curve's name followed by its period, and for selected points by the output too. The name is
// what is left once those are taken off the end; it may itself hold the separator. A label of any other shape gives no name.
function curveNameIn(f:Factor):string|null{
 const parts=f.label.split(' · '),trailing=f.kind==='points'?2:f.kind==='contract'||f.kind==='parallel'||f.kind==='delivery_bucket'?1:0;
 return trailing&&parts.length>trailing?parts.slice(0,-trailing).join(' · '):null;
}
function placed(dimension:PivotDimension,point:Point):Placed{
 const {factor,total}=point;
 return dimension==='curve'?{key:curveOf(factor),label:curveOf(factor)}:dimension==='delivery'?deliveryOf(factor):dimension==='book'?{key:total.bookId,label:total.book}
  :dimension==='measure'?{key:total.measure,label:total.measureLabel}:{key:factor.id,label:factor.label};
}
// The headings of one axis in the order the report first states them, delivery periods in calendar order with the factors that
// have no period after them. A curve is named when every factor of it gives the same name and is otherwise shown by its code; two
// curves of one name carry their codes.
function headings(dimension:PivotDimension,points:readonly Point[]):PivotHeading[]{
 const found=new Map<string,Placed>(),names=new Map<string,Set<string|null>>();
 for(const point of points){
  const one=placed(dimension,point);if(!found.has(one.key))found.set(one.key,one);
  if(dimension==='curve'){const held=names.get(one.key)??new Set();held.add(curveNameIn(point.factor));names.set(one.key,held);}
 }
 let list=[...found.values()];
 if(dimension==='delivery')list=list.map((one,index)=>({one,index})).sort((a,b)=>{
  const x=a.one.order!,y=b.one.order!;for(let n=0;n<Math.max(x.length,y.length);n++)if((x[n]??0)!==(y[n]??0))return (x[n]??0)-(y[n]??0);
  return a.index-b.index;}).map(sorted=>sorted.one);
 if(dimension==='curve'){
  list=list.map(one=>{const held=[...names.get(one.key)!];return {...one,label:held.length===1&&held[0]?held[0]:one.key};});
  const count=new Map<string,number>();for(const one of list)count.set(one.label,(count.get(one.label)??0)+1);
  list=list.map(one=>count.get(one.label)!>1?{...one,label:`${one.label} (${one.key})`}:one);
 }
 return list.map(({key,label})=>({key,label}));
}

const told=['factor','book','measure'] as const;
/** The report's moved book totals arranged by `rows` and `columns`, for the chosen value. Unavailable, with the reason, when the
 *  two are one dimension, when no shock moves a book measure, or when the report does not state what an axis needs. */
export function pivotOf(factors:readonly RiskFactorResult[],metric:RiskMetric,rows:PivotDimension,columns:PivotDimension):Pivot{
 if(rows===columns)return {available:false,reason:'Rows and columns are the same dimension. Choose two different dimensions.'};
 if(!factors.length)return {available:false,reason:'This report holds no curve shock.'};
 const unitOf=(v:RiskValues)=>metric==='delta'?v.deltaUnit:metric==='gamma'?v.gammaUnit:v.currency;
 const points:Point[]=factors.flatMap(f=>movedTotals(f).map(total=>({factor:f.factor,total,value:{exact:total.values[metric],values:total.values,unit:unitOf(total.values),tells:[]}})));
 if(!points.length)return {available:false,reason:'No shock in this report moves a book measure.'};
 try{
  const rowHeadings=headings(rows,points),columnHeadings=headings(columns,points);
  const at=(list:PivotHeading[])=>new Map(list.map((one,index)=>[one.key,index]));
  const rowAt=at(rowHeadings),columnAt=at(columnHeadings);
  const held:Point[][][]=rowHeadings.map(()=>columnHeadings.map(()=>[]));
  for(const point of points)held[rowAt.get(placed(rows,point).key)!][columnAt.get(placed(columns,point).key)!].push(point);
  for(const cell of held.flat())if(cell.length>1)for(const dimension of told){
   if(dimension===rows||dimension===columns||new Set(cell.map(point=>placed(dimension,point).key)).size===1)continue;
   for(const point of cell)point.value.tells.push(placed(dimension,point).label);
  }
  const units=new Set(points.map(point=>point.value.unit));
  return {available:true,rows:rowHeadings,columns:columnHeadings,cells:held.map(row=>row.map(cell=>cell.map(point=>point.value))),unit:units.size===1?[...units][0]:null};
 }catch(error){
  if(error instanceof Unavailable)return {available:false,reason:error.message};
  throw error;
 }
}
