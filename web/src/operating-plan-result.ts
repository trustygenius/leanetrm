import {clearChart,renderChart} from './chart-view.js';
import {renderDataGrid,emptyGridLayout,type GridHandle} from './data-grid.js';
import {displayExactInstant,displayName,friendly} from './market-view.js';
import {operatingQuantityLabel,operatingValueTermLabel} from './display-labels.js';
import {amountText,prepareAmountDisplay} from './amount-display.js';
import {userTime,valueDate} from './user-time-display.js';
import {operatingPlanValue} from './structured-entry.js';
import {exactText,operatingPlanCharts,operatingPlanIntervalRows,type PlanFraction,type PlanInterval} from './operating-plan-charts.js';

type Api=<T>(path:string,body?:unknown)=>Promise<T>;
type Quantity=PlanFraction&{specification:{code:string}};
type Money=PlanFraction&{currency:{code:string}};
type Interval=PlanInterval&{operatingDate?:string;hourBeginning?:number;minute?:number;occurrence?:number};
/** A supplied-plan result as the facility preview, the booking review and a saved operating trade's valuation return it. */
export type OperatingPlanResult={facilityId?:string;facilityVersion?:number;kind:string;intervals:{interval:Interval;quantities:{name:string;quantity:Quantity}[]}[];
 closingState:{at:string;commitment:string|null;elapsedMinutes:number|null;startsUsed:number|null;quantities:{name:string;quantity:Quantity}[]}|null;
 valuation:{measure:string;perspective:string;currency:{code:string};currencyLabel?:string;value:Money;sides:{id:string;name:string;coefficient:string;quote:{code:string};grossValue:Money;contribution:Money;
  rows:{interval:Interval;paymentAt:string;valueTiming:'Instant'|'UtcPaymentDay';quantity:Quantity;price:PlanFraction;priceUnitLabel:string;amount:Money;presentValue:Money}[]}[]}|null;limitations:string[]};
type Options={api:Api;zone:()=>string;identity:()=>string;busy:()=>boolean;quantityLabel:(code:string)=>string;quoteLabel:(code:string)=>string;
 /** The saved parameters of the result's exact facility version, when the page has read it; limits are drawn only from these. */
 parameters:(result:OperatingPlanResult)=>Readonly<Record<string,unknown>>|undefined;
 /** A booking review shows its value summary and sides only; the plan preview above it holds the charts. */
 compact?:boolean};

// Presentation of one backend supplied-plan result: value summary, charts, the interval quantities in a shared table, side
// schedules and closing state. Every figure is the backend's; nothing is netted, converted or derived here.
export function operatingPlanResultView(host:HTMLElement,o:Options){
 const el=<K extends keyof HTMLElementTagNameMap>(tag:K,text?:string)=>{const node=document.createElement(tag);if(text!==undefined)node.textContent=text;return node;};
 const note=(parent:HTMLElement,text:string)=>{const node=el('p',text);node.className='field-help';parent.append(node);return node;};
 let shown:OperatingPlanResult|undefined,zone='',charts:HTMLElement[]=[],grid:GridHandle|undefined,layout=emptyGridLayout();
 const sideName=(name:string)=>displayName(name);
 const money=(value:PlanFraction)=>amountText(exactText(value),'money');
 const quantity=(value:Quantity)=>`${amountText(exactText(value),'quantity')} ${o.quantityLabel(value.specification.code)}`;
 function table(parent:HTMLElement,headers:string[],rows:(string|HTMLElement)[][]){const wrap=el('div');wrap.className='table-wrap';const node=el('table'),head=el('thead'),heading=el('tr');for(const title of headers)heading.append(el('th',title));head.append(heading);node.append(head);const body=el('tbody');for(const values of rows){const row=el('tr');for(const text of values){const cell=el('td');cell.append(text);row.append(cell);}body.append(row);}node.append(body);wrap.append(node);parent.append(wrap);}
 function facts(parent:HTMLElement,title:string,rows:[string,string|HTMLElement][]){
  const section=el('section');section.className='operating-result-facts';section.append(el('h4',title));const list=el('dl');
  for(const [name,value] of rows){const item=el('div'),dd=el('dd');dd.append(value);item.append(el('dt',name),dd);list.append(item);}
  section.append(list);parent.append(section);
 }
 function clear(){for(const chart of charts)clearChart(chart);charts=[];grid?.destroy();grid=undefined;host.replaceChildren();}
 /** Formats every amount the result shows, through the shared display policy, before it is drawn. */
 async function prepare(result:OperatingPlanResult){
  const value=result.valuation;
  await prepareAmountDisplay({presentValue:value?exactText(value.value):'',sides:value?.sides.map(side=>({presentValue:exactText(side.grossValue),contribution:exactText(side.contribution),
   rows:side.rows.map(row=>({quantity:exactText(row.quantity),price:exactText(row.price),cashAmount:exactText(row.amount)}))})),
   quantities:[...result.intervals.flatMap(row=>row.quantities.map(q=>({quantity:exactText(q.quantity)}))),...(result.closingState?.quantities??[]).map(q=>({quantity:exactText(q.quantity)}))]},body=>o.api<string[]>('amounts/display',body));
 }
 function draw(result:OperatingPlanResult){
  clear();shown=result;zone=o.zone();const value=result.valuation,currency=value?value.currencyLabel??friendly(value.currency.code):'';
  const first=result.intervals[0]?.interval,last=result.intervals.at(-1)?.interval;
  const summary=el('div');summary.className='operating-result-summary';host.append(summary);
  if(value){const total=el('div');total.className='operating-result-value';total.append(operatingPlanValue(money(value.value),currency),el('small',`${operatingValueTermLabel(value.measure)} · ${operatingValueTermLabel(value.perspective)}`));summary.append(total);}
  const span=el('span');if(first&&last)span.append(userTime(first.start,zone),' to ',userTime(last.end,zone));
  facts(summary,'Supplied plan',[['Intervals',String(result.intervals.length)],...(first&&last?[['Period · end exclusive',span] as [string,HTMLElement]]:[]),...(value?[['Sides',String(value.sides.length)] as [string,string]]:[])]);
  const state=result.closingState;
  if(state)facts(summary,'Closing state',[['At',userTime(state.at,zone)],...(state.commitment?[['Commitment',operatingValueTermLabel(state.commitment)] as [string,string]]:[]),
   ...(state.elapsedMinutes!==null?[['Elapsed in state',`${state.elapsedMinutes} minutes`] as [string,string]]:[]),...(state.startsUsed!==null?[['Starts used',String(state.startsUsed)] as [string,string]]:[]),
   ...state.quantities.map(q=>[operatingQuantityLabel(q.name),quantity(q.quantity)] as [string,string])]);
  if(value)table(host,['Side','Sign','Gross value','Signed contribution'],value.sides.map(side=>[sideName(side.name),side.coefficient,money(side.grossValue),money(side.contribution)]));
  if(!o.compact){
   const specs=operatingPlanCharts(result,o.parameters(result),{instant:at=>displayExactInstant(at,zone),quantity:o.quantityLabel,side:sideName,money:amount=>amountText(amount,'money'),currency});
   if(specs.length){const figures=el('div');figures.className='operating-result-charts';host.append(figures);
    for(const spec of specs){const chart=el('div');chart.className='chart';figures.append(chart);charts.push(chart);renderChart(chart,spec);}}
   if(result.kind==='battery'&&!o.parameters(result))note(host,'Stored-energy limits are not drawn: this result’s facility version is not in the facility table above.');
   if(value)for(const side of value.sides){const details=el('details');details.append(el('summary',`${sideName(side.name)} · ${o.quoteLabel(side.quote.code)} · gross side schedule`));
    table(details,['Interval start','Interval end','Value date','Quantity','Native quantity','Price','Gross amount','Present value'],side.rows.map(row=>[userTime(row.interval.start,zone),userTime(row.interval.end,zone),valueDate(row.paymentAt,row.valueTiming,zone),amountText(exactText(row.quantity),'quantity'),o.quantityLabel(row.quantity.specification.code),amountText(exactText(row.price),'price')+' '+row.priceUnitLabel,money(row.amount),money(row.presentValue)]));host.append(details);}
   const intervals=operatingPlanIntervalRows(result);
   if(intervals.rows.length){
    host.append(el('h4','Interval quantities'));const gridHost=el('div');gridHost.className='operating-result-intervals';host.append(gridHost);
    const headers=['Interval start','Interval end',...intervals.names.map((name,i)=>`${operatingQuantityLabel(name)} · ${o.quantityLabel(intervals.units[i])}`)];
    const rows=intervals.rows.map(row=>[row.interval.start,row.interval.end,...row.values]);
    const displayRows=intervals.rows.map(row=>[displayExactInstant(row.interval.start,zone),displayExactInstant(row.interval.end,zone),...row.values.map(v=>amountText(v,'quantity'))]);
    grid=renderDataGrid(gridHost,'operating-plan-intervals',o.identity(),headers,rows,intervals.names.map((_,i)=>i+2),o.busy,
     {keys:['start','end',...intervals.names],rowKeys:intervals.rows.map(row=>row.interval.start),layout,onLayout:value=>{layout=value;},pageSize:25,displayRows});
   }
  }
  for(const text of result.limitations)note(host,text);
 }
 return {prepare,draw,clear:()=>{shown=undefined;clear();},
  /** Redraws the shown result's instants in the person's current time zone. */
  refresh(){if(shown&&zone!==o.zone())draw(shown);}};
}
