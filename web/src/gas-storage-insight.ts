import {chartTokens,clearChart,init,onAppearanceChange,seriesPalette as palette,renderChart,type Chart,type ChartSpec} from './chart-view.js';
import type {RatchetBand} from './gas-storage-charts.js';
import type {ExtrinsicGreeks,ExtrinsicValuationView} from './gas-storage-extrinsic-model.js';
import type {StoragePathDay,StorageProposal} from './gas-storage-path.js';
import {publicText} from './market-view.js';
import {plotNumber} from './plot-number.js';

// Summaries and charts of a commercial gas storage contract's valuation, plans and expected schedule. Every figure is a string the
// backend returned; numbers are parsed only to place marks. Nothing is summed, differenced or rolled up here.

type ValueView=Pick<ExtrinsicValuationView,'currency'|'totalPresentValue'|'intrinsicPresentValue'|'extrinsicValue'|'operatingPresentValue'|'intrinsicOperatingPresentValue'|'capacityChargePresentValue'>;
const valueFields:readonly [string,keyof ValueView][]=[
 ['Total storage PV','totalPresentValue'],['Intrinsic PV','intrinsicPresentValue'],['Extrinsic option value','extrinsicValue'],
 ['Operating PV before capacity charge','operatingPresentValue'],['Intrinsic operating PV','intrinsicOperatingPresentValue'],['Capacity charge PV','capacityChargePresentValue']];

/** The backend's value decomposition, one labelled figure per row. */
export function storageValueRows(view:ValueView):[string,string][]{
 return valueFields.map(([label,field])=>[label,`${view[field]} ${view.currency}`]);
}

/** Two valuations side by side: the one shown before and the one just evaluated. */
export function valuationComparisonRows(previous:ValueView,current:ValueView):[string,string,string][]{
 return valueFields.map(([label,field])=>[label,previous[field],current[field]]);
}

/** Intrinsic operating value, extrinsic option value and the (signed) capacity charge, which the backend states add to the total, and the total. */
export function storageValueChart(view:ValueView):ChartSpec{
 const point=(x:string,label:string,y:string)=>({x,label,y,text:`${y} ${view.currency}`});
 return {title:'Value breakdown',subtitle:'Intrinsic operating value, extrinsic option value and capacity charge make up the total',axis:'category',unit:view.currency,
  kind:'bar',orientation:'horizontal',colorBySign:true,series:[{name:'Present value',points:[
   point('intrinsic','Intrinsic operating value',view.intrinsicOperatingPresentValue),point('extrinsic','Extrinsic option value',view.extrinsicValue),
   point('capacity','Capacity charge',view.capacityChargePresentValue),point('total','Total storage PV',view.totalPresentValue)]}]};
}

export type InventorySeries={name:string;style:'solid'|'dashed';days:readonly {gasDay:string;closing:string}[]};
export type InventoryComparison={title:string;unit:string;minimum:string;maximum:string;bands:readonly RatchetBand[];series:readonly InventorySeries[]};
const escape=(value:string)=>value.replaceAll('&','&amp;').replaceAll('<','&lt;').replaceAll('>','&gt;');

/** ECharts options for closing inventory paths by gas day, drawn over the contract's range and its ratchet bands. */
export function inventoryComparisonOptions(c:InventoryComparison){
 const t=chartTokens;
 // Gas days are ISO dates, so their text order is their calendar order.
 const days=[...new Set(c.series.flatMap(s=>s.days.map(d=>d.gasDay)))].sort();
 const low=plotNumber(c.minimum),high=plotNumber(c.maximum);
 const bands=c.bands.map((b,i)=>[
  {yAxis:plotNumber(b.lower),name:publicText(`Band ${i+1} · in ${b.injection} · out ${b.withdrawal} ${c.unit}/day`),itemStyle:{color:i%2?t['surface-3']:t['surface-2'],opacity:.7}},
  {yAxis:plotNumber(b.upper)}]);
 const edge=(name:string,value:number)=>({name,yAxis:value,lineStyle:{color:t['border-strong'],type:'dashed' as const,width:1},label:{formatter:name,position:'insideEndTop' as const,color:t['text-3'],fontSize:10}});
 return {
  backgroundColor:'transparent',animation:false,textStyle:{color:t['text-2'],fontFamily:'inherit'},aria:{enabled:true,description:publicText(c.title)},
  grid:{left:12,right:24,top:60,bottom:days.length>31?64:28,containLabel:true},
  legend:{top:0,left:0,textStyle:{color:t['text-2'],fontSize:11},data:c.series.map(s=>s.name)},
  tooltip:{trigger:'axis',confine:true,backgroundColor:t['surface-3'],borderColor:t['border-strong'],textStyle:{color:t.text,fontSize:12},
   formatter:(items:{seriesName:string;data:{text:string}|null;axisValue:string;marker:string}[])=>
    [escape(items[0]?.axisValue??''),...items.filter(i=>i.data).map(i=>`${i.marker}${escape(i.seriesName)}: ${escape(i.data!.text)} ${escape(c.unit)}`)].join('<br>')},
  xAxis:{type:'category',data:days,name:'Gas day',nameLocation:'middle',nameGap:28,nameTextStyle:{color:t['text-3'],fontSize:11},
   axisLine:{lineStyle:{color:t['border-strong']}},axisTick:{show:false},axisLabel:{color:t['text-3'],fontSize:11,hideOverlap:true}},
  yAxis:{type:'value',min:low,max:high,name:`Closing inventory · ${c.unit}`,nameTextStyle:{color:t['text-3'],align:'left' as const,fontSize:11},
   axisLabel:{color:t['text-3'],fontSize:10},splitLine:{show:false}},
  dataZoom:[{type:'inside',filterMode:'none',disabled:days.length<=31},{type:'slider',show:days.length>31,height:16,bottom:8,borderColor:t.border,backgroundColor:t['surface-2'],
   fillerColor:t.accent+'33',textStyle:{color:t['text-3'],fontSize:10}}],
  series:c.series.map((s,i)=>{
   const byDay=new Map(s.days.map(d=>[d.gasDay,d.closing]));
   return {id:`path-${i}`,name:s.name,type:'line',symbol:'none',connectNulls:false,z:3,
    lineStyle:{color:palette[i%palette.length],width:2,type:s.style},itemStyle:{color:palette[i%palette.length]},
    data:days.map(day=>{const closing=byDay.get(day);return closing===undefined?null:{value:plotNumber(closing),text:closing};}),
    ...(i===0?{markArea:{silent:true,label:{position:'insideTopLeft',color:t['text-3'],fontSize:10},data:bands},
     markLine:{silent:true,symbol:'none',data:[edge(`Minimum ${c.minimum}`,low),edge(`Capacity ${c.maximum}`,high)]}}:{})};
  }),
 };
}

const drawn=new WeakMap<HTMLElement,{chart:Chart;resize:ResizeObserver;unsubscribe:()=>void}>();
/** Removes a chart drawn by this module or by the shared chart view. */
export function clearStorageChart(host:HTMLElement){
 const existing=drawn.get(host);if(existing){existing.unsubscribe();existing.resize.disconnect();existing.chart.dispose();drawn.delete(host);}
 clearChart(host);
}
/** Draws closing inventory paths over the contract's bands, with a caption naming the chart. */
export function renderInventoryComparison(host:HTMLElement,c:InventoryComparison){
 clearStorageChart(host);
 const toolbar=document.createElement('div');toolbar.className='chart-toolbar';
 const caption=document.createElement('span'),name=document.createElement('strong');name.textContent=publicText(c.title);caption.append(name);toolbar.append(caption);
 const plot=document.createElement('div');plot.className='storage-compare-plot';plot.setAttribute('role','img');
 plot.setAttribute('aria-label',publicText(`${c.title}: ${c.series.map(s=>s.name).join(', ')}, in ${c.unit}`));
 host.classList.add('storage-compare-chart');host.append(toolbar,plot);
 const chart=init(plot,undefined,{renderer:'canvas'});
 const repaint=()=>chart.setOption(inventoryComparisonOptions(c));repaint();
 const resize=new ResizeObserver(()=>chart.resize());resize.observe(plot);drawn.set(host,{chart,resize,unsubscribe:onAppearanceChange(repaint)});
}
/** Draws a shared chart, or says why it could not be drawn, rather than losing the rest of the panel. */
export function renderStorageChart(host:HTMLElement,spec:ChartSpec){
 host.classList.add('storage-standard-chart');
 try{renderChart(host,spec);}catch(error){clearChart(host,`This chart could not be drawn: ${error instanceof Error?error.message:String(error)}`);}
}

export const storageObjectiveBasisNames:Readonly<Record<string,string>>={
 forward_net_of_commodity_charges_undiscounted_v1:'Forward prices net of commodity charges, undiscounted'};

type ProposalPrices=Pick<StorageProposal,'currency'|'prices'>;
/** The prices a proposal was searched at: what a unit delivered in costs and a unit delivered out earns, each gas day. */
export function proposalPriceChart(proposal:ProposalPrices,unit:string):ChartSpec{
 return {title:'Prices the plan was searched at',subtitle:'Injection cost and withdrawal value by gas day',axis:'category',categoryTitle:'Gas day',
  unit:`${proposal.currency}/${unit}`,dense:proposal.prices.length>31,series:[
   {name:'Injection cost',points:proposal.prices.map(p=>({x:p.gasDay,y:p.injectionCost}))},
   {name:'Withdrawal value',points:proposal.prices.map(p=>({x:p.gasDay,y:p.withdrawalValue}))}]};
}

/** A proposal's prices and flows by gas day beside the recorded plan in force, when there is one. */
export function planComparison(proposal:Pick<StorageProposal,'path'|'prices'>,recorded:readonly StoragePathDay[]|null,unit:string,currency:string){
 const prices=new Map(proposal.prices.map(p=>[p.gasDay,p])),held=new Map((recorded??[]).map(d=>[d.gasDay,d]));
 const headers=['Gas day',`Injection cost · ${currency}/${unit}`,`Withdrawal value · ${currency}/${unit}`,`Proposed injection · ${unit}`,`Proposed withdrawal · ${unit}`,`Proposed closing · ${unit}`,
  ...(recorded?[`Recorded injection · ${unit}`,`Recorded withdrawal · ${unit}`,`Recorded closing · ${unit}`]:[])];
 const rows=proposal.path.map(d=>{
  const price=prices.get(d.gasDay),plan=held.get(d.gasDay);
  return [d.gasDay,price?.injectionCost??'Unavailable',price?.withdrawalValue??'Unavailable',d.injection,d.withdrawal,d.closing,
   ...(recorded?[plan?.injection??'Unavailable',plan?.withdrawal??'Unavailable',plan?.closing??'Unavailable']:[])];
 });
 return {headers,rows};
}

/** Expected daily injection above zero and withdrawal below it, each the backend's unsigned amount. */
export function expectedFlowChart(view:Pick<ExtrinsicValuationView,'unit'|'expectedDays'>):ChartSpec{
 return {title:'Expected daily flows',axis:'category',categoryTitle:'Gas day',unit:`${view.unit}/day`,kind:'bar',dense:view.expectedDays.length>31,series:[
  {name:'Expected injection',points:view.expectedDays.map(d=>({x:d.gasDay,y:d.injection}))},
  {name:'Expected withdrawal',points:view.expectedDays.map(d=>({x:d.gasDay,y:d.withdrawal,direction:'negative' as const}))}]};
}

/** Monthly bucket vegas by delivery month, one series per curve and volatility target; null when none were returned. */
export function vegaLadderChart(greeks:Pick<ExtrinsicGreeks,'currency'|'monthlyVegas'>,curveLabel:(code:string)=>string):ChartSpec|null{
 const series=new Map<string,{x:string;y:string}[]>();
 for(const v of greeks.monthlyVegas){
  if(v.month===null)continue;
  const curve=Array.isArray(v.curves)&&v.curves.length>1?v.curves.map(curveLabel).join(' / '):curveLabel(v.curve);
  const name=v.underlyingCode?`${curve} · ${v.underlyingCode}`:curve;
  const points=series.get(name)??[];if(points.some(p=>p.x===v.month))continue;points.push({x:v.month,y:v.vega});series.set(name,points);
 }
 if(!series.size)return null;
 return {title:'Monthly vega ladder',subtitle:'Value change for the stated volatility bump in each delivery month',axis:'category',categoryTitle:'Delivery month',
  unit:greeks.currency,kind:'bar',colorBySign:series.size===1,series:[...series].map(([name,points])=>({name,points}))};
}

/** Each replicating calendar spread leg by its injection and withdrawal months, with its extrinsic contribution. */
export function csoBasketChart(view:Pick<ExtrinsicValuationView,'currency'|'csoBasket'>):ChartSpec{
 return {title:'Extrinsic value by calendar spread leg',axis:'category',unit:view.currency,kind:'bar',orientation:'horizontal',series:[{name:'Extrinsic contribution',
  points:view.csoBasket.map((leg,i)=>({x:String(i),label:`${leg.injectionMonth} → ${leg.withdrawalMonth}`,y:leg.extrinsicContribution,text:`${leg.extrinsicContribution} ${view.currency}`}))}]};
}
