import {renderChart} from './chart-view.js';
import {
 apiMpms111Method,
 directMeasurementMethod,
 labelOf,
 measurementRoles,
 parcelStages,
 type ParcelDetailResponse,
} from './crude-parcels-model.js';
import {friendly} from './market-view.js';

const el=<K extends keyof HTMLElementTagNameMap>(tag:K,text?:string,css?:string)=>{
 const n=document.createElement(tag);
 if(text!==undefined)n.textContent=text;
 if(css)n.className=css;
 return n;
};

const methodLabels:Readonly<Record<string,string>>={
 [apiMpms111Method]:'API MPMS Ch. 11.1-2004 (Ad2)',
 [directMeasurementMethod]:'Direct certified 60°F NSV',
};

const tempUnitLabels:Readonly<Record<string,string>>={
 fahrenheit:'°F',
 celsius:'°C',
};

export const measurementMethodLabel=(code:string)=>Object.hasOwn(methodLabels,code)?methodLabels[code]:friendly(code);
export const temperatureUnitLabel=(code:string|null)=>code?(Object.hasOwn(tempUnitLabels,code)?tempUnitLabels[code]:friendly(code)):'';

const discrepancyStateLabels:Readonly<Record<string,string>>={
 within_limit:'Within tolerance',
 breached:'Tolerance breached',
 unassessed:'Unassessed',
};

const discrepancyBasisLabels:Readonly<Record<string,string>>={
 explicit_tolerance_percent:'Explicit tolerance %',
 missing_measurement_evidence:'Missing paired measurement',
 observed_variance_no_tolerance_policy:'Observed variance (no tolerance policy)',
 net_standard_volume:'Net standard volume',
};

export const discrepancyStateLabel=(code:string)=>Object.hasOwn(discrepancyStateLabels,code)?discrepancyStateLabels[code]:friendly(code);
export const discrepancyBasisLabel=(code:string)=>Object.hasOwn(discrepancyBasisLabels,code)?discrepancyBasisLabels[code]:friendly(code);

const progressionStages=parcelStages.filter(([code])=>code!=='cancelled');

function pct(part:string,total:string):number{
 const p=Number(part),t=Number(total);
 if(!Number.isFinite(p)||!Number.isFinite(t)||t<=0||p<=0)return 0;
 return Math.max(0,Math.min(100,(p/t)*100));
}

function discrepancyTone(state:string):'good'|'warn'|'bad'|'muted'{
 if(state==='within_limit'||state==='within_tolerance'||state==='matched')return 'good';
 if(state==='breached'||state==='exceeds_tolerance'||state==='tolerance_exceeded')return 'bad';
 if(state==='unassessed'||state==='pending'||state==='pending_pair')return 'muted';
 return 'warn';
}

/**
 * Presentation-only visual summary for a crude/liquids parcel:
 * stage progression rail, split lineage bar, backend-stated capacity/allocation
 * bars, and an ECharts GOV/GSV/NSV custody volume & discrepancy view.
 */
export function renderCrudeParcelVisuals(
 detail:ParcelDetailResponse,
 o:{
  onOpenParcel:(parcelId:string)=>void;
  registerChart:(host:HTMLElement)=>void;
 }
):HTMLElement{
 const board=el('section',undefined,'card crude-visual-board');
 board.dataset.crudeVisual='board';

 const p=detail.parcel,b=detail.balances,u=p.unitSymbol;

 // 1. Stage progression rail
 const rail=el('div',undefined,'crude-stage-rail');
 rail.dataset.crudeVisual='stage-rail';
 rail.setAttribute('aria-label','Parcel stage progression');
 if(b.stage==='cancelled'){
  const badge=el('span','Cancelled','crude-stage-step is-cancelled');
  badge.dataset.stage='cancelled';badge.dataset.stageCurrent='';
  rail.append(badge);
 }else{
  const currentIdx=progressionStages.findIndex(([code])=>code===b.stage);
  progressionStages.forEach(([code,label],idx)=>{
   const step=el('span',label,'crude-stage-step');
   step.dataset.stage=code;
   if(idx<currentIdx)step.classList.add('is-complete');
   if(idx===currentIdx){step.classList.add('is-current');step.dataset.stageCurrent='';}
   rail.append(step);
  });
 }
 board.append(rail);

 // 2. Split lineage strip (when parent or split children exist)
 if(p.parentParcelId||detail.children.length){
  const lineage=el('div',undefined,'crude-lineage-strip');
  lineage.dataset.crudeVisual='lineage';
  lineage.append(el('span','Parcel lineage','crude-visual-eyebrow'));
  const chain=el('div',undefined,'crude-lineage-chain');
  if(p.parentParcelId){
   const parentBtn=el('button',`Parent: ${p.parentParcelKey??'Parent parcel'}`,'secondary crude-lineage-node');
   parentBtn.type='button';parentBtn.dataset.crudeVisual='lineage-parent';
   parentBtn.onclick=()=>o.onOpenParcel(p.parentParcelId!);
   chain.append(parentBtn,el('span','→','crude-lineage-arrow'));
  }
  const currentPill=el('span',`${p.parcelKey} (${b.plannedQuantity} ${u})`,'crude-lineage-current');
  chain.append(currentPill);
  if(detail.children.length){
   chain.append(el('span','→','crude-lineage-arrow'));
   const kids=el('div',undefined,'crude-lineage-children');
   for(const c of detail.children){
    const childBtn=el('button',`${c.childParcelKey} · ${c.quantity} ${u}`,'secondary crude-lineage-node');
    childBtn.type='button';childBtn.dataset.crudeVisual='lineage-child';
    childBtn.onclick=()=>o.onOpenParcel(c.childParcelId);
    kids.append(childBtn);
   }
   chain.append(kids);
  }
  lineage.append(chain);
  board.append(lineage);
 }

 // 3. Capacity & allocation bars (strictly from backend ParcelBalances)
 const capacityGrid=el('div',undefined,'crude-capacity-grid');
 capacityGrid.dataset.crudeVisual='capacity';

 const renderBar=(title:string,totalLabel:string,totalValue:string,unallocatedValue:string,segments:{label:string;value:string;cls:string}[])=>{
  const box=el('div',undefined,'crude-capacity-card');
  const overAllocated=Number(unallocatedValue)<0;
  if(overAllocated)box.classList.add('is-overallocated');
  const head=el('div',undefined,'crude-capacity-head');
  head.append(el('strong',title),el('span',`${totalLabel}: ${totalValue} ${u}${overAllocated?' · Exceeds capacity':''}`,'field-help'));
  const track=el('div',undefined,'crude-capacity-track');
  const legend=el('div',undefined,'crude-capacity-legend');
  const rawWidths=segments.map(s=>pct(s.value,totalValue));
  const widthSum=rawWidths.reduce((a,c)=>a+c,0);
  const scale=widthSum>100?100/widthSum:1;
  segments.forEach((seg,idx)=>{
   const w=rawWidths[idx]*scale;
   if(w>0){
    const fill=el('span',undefined,`crude-capacity-seg ${seg.cls}`);
    fill.style.width=`${w.toFixed(2)}%`;
    fill.title=`${seg.label}: ${seg.value} ${u}`;
    track.append(fill);
   }
   const item=el('span',undefined,'crude-capacity-key');
   item.append(el('i',undefined,`crude-capacity-dot ${seg.cls}`),document.createTextNode(`${seg.label}: ${seg.value} ${u}`));
   legend.append(item);
  });
  box.append(head,track,legend);
  return box;
 };

 capacityGrid.append(
  renderBar('Supply capacity','Net capacity',b.netSupplyCapacity,b.supplyUnallocated,[
   {label:'Allocated',value:b.supplyAllocated,cls:'seg-supply'},
   {label:'Unallocated',value:b.supplyUnallocated,cls:'seg-open'},
  ]),
  renderBar('Disposition capacity','Net capacity',b.netDispositionCapacity,b.dispositionUnallocated,[
   {label:'Sales',value:b.saleAllocated,cls:'seg-sale'},
   {label:'Owned stock',value:b.ownedInventoryAllocated,cls:'seg-stock'},
   {label:'Unallocated',value:b.dispositionUnallocated,cls:'seg-open'},
  ])
 );
 board.append(capacityGrid);

 // 4. Custody volumes chart (GOV / GSV / NSV) + discrepancy chips
 const activeSet=new Set(detail.activeMeasurementIds);
 const activeMeasurements=detail.measurements.filter(m=>activeSet.has(m.id));
 if(activeMeasurements.length||detail.discrepancies.length){
  const custodyRow=el('div',undefined,'crude-custody-grid');
  custodyRow.dataset.crudeVisual='custody';

  if(activeMeasurements.length){
   const chartHost=el('div',undefined,'exchange-chart-card crude-custody-chart');
   chartHost.dataset.crudeVisual='custody-chart';
   custodyRow.append(chartHost);
   o.registerChart(chartHost);
   const labels=activeMeasurements.map(m=>`${labelOf(measurementRoles,m.role)} (${m.ticketKey})`);
   const series=[];
   if(activeMeasurements.some(m=>m.grossObservedVolume!==null)){
    series.push({name:'Gross observed (GOV)',points:activeMeasurements.map((m,i)=>({x:m.id,label:labels[i],y:m.grossObservedVolume}))});
   }
   if(activeMeasurements.some(m=>m.grossStandardVolume!==null)){
    series.push({name:'Gross standard 60°F (GSV)',points:activeMeasurements.map((m,i)=>({x:m.id,label:labels[i],y:m.grossStandardVolume}))});
   }
   series.push({name:'Net standard 60°F (NSV)',points:activeMeasurements.map((m,i)=>({x:m.id,label:labels[i],y:m.netStandardVolume}))});
   renderChart(chartHost,{
    title:'Custody ticket volumes',
    subtitle:`Active measurement tickets (${u})`,
    axis:'category',categoryTitle:'Custody ticket',unit:u,kind:'bar',
    series,
   });
  }

  if(detail.discrepancies.length){
   const discWrap=el('div',undefined,'crude-discrepancy-cards');
   discWrap.append(el('span','Custody discrepancy checks','crude-visual-eyebrow'));
   for(const d of detail.discrepancies){
    const card=el('div',undefined,`crude-discrepancy-card tone-${discrepancyTone(d.state)}`);
    const top=el('div',undefined,'crude-discrepancy-top');
    top.append(el('strong',d.label),el('span',discrepancyStateLabel(d.state),'crude-discrepancy-state'));
    const figure=d.deltaVolume!==null
     ?`${d.deltaVolume} ${u}${d.deltaPercent!==null?` (${d.deltaPercent}%)`:''}`
     :'Awaiting paired measurement';
    const sub=`${d.baselineQuantity??'—'} vs ${d.comparisonQuantity??'—'} ${u} · ${discrepancyBasisLabel(d.basis)}`;
    card.append(top,el('div',figure,'crude-discrepancy-figure'),el('small',sub,'field-help'));
    discWrap.append(card);
   }
   custodyRow.append(discWrap);
  }
  board.append(custodyRow);
 }

 return board;
}
