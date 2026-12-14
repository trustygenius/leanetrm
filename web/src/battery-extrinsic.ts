import {emptyGridLayout,renderDataGrid} from './data-grid.js';
import {
 attachSvgCrosshair,
 createModelComparisonBoard,
 formatRefusalTarget,
 parseVisualNumber,
 renderFacilitySpecRibbon,
 renderValueWaterfall,
 svgNode,
 type CrosshairDatum,
} from './extrinsic-visuals.js';
import {
 batteryBasketPairingNames,
 batteryCurveRoleNames,
 batteryDayCountNames,
 batteryDegradationBasisNames,
 batteryDegradationModeNames,
 batteryDegradationValuationModeNames,
 batteryModelLabel,
 batteryNumericalPolicyNames,
 batterySpreadOptionModelNames,
 batteryThroughputPolicyNames,
 batteryVolatilitySourceKindNames,
 batteryVolatilitySourceModeNames,
 buildBatteryPolicyPayload,
 summarizeBatteryParameters,
 type BatteryActiveValuationPolicy,
 type BatteryDegradationView,
 type BatteryExtrinsicExpectedInterval,
 type BatteryExtrinsicModelDescriptor,
 type BatteryExtrinsicValuationView,
 type BatteryFacilitySummaryView,
} from './battery-extrinsic-model.js';
import {curveName,displayInstant,friendly,publicText} from './market-view.js';
import {PendingCommand} from './pending-command.js';
import {userTime,userZone} from './user-time-display.js';
import {valuationReason,type ValuationReason} from './valuation-status.js';

export {batteryModelLabel,summarizeBatteryParameters};
export type {BatteryActiveValuationPolicy,BatteryExtrinsicModelDescriptor,BatteryExtrinsicValuationView};

type Api=<T>(path:string,body?:unknown,signal?:AbortSignal)=>Promise<T>;

type PolicyHistoryRevision={
 policyId:string;
 revision:number;
 model:string;
 parameters:Record<string,unknown>|null;
 reason:string;
 effectiveAt:string;
 publicationOrder:number;
};

type PolicyHistoryResponse={
 tradeId:string;
 instrumentId:string;
 revisions:PolicyHistoryRevision[];
 hasMore:boolean;
};

export type BatteryExtrinsicCommandState={
 readonly pending:PendingCommand;
 busy:boolean;
 evaluating:boolean;
 confirmed:boolean;
 syncMounted?:()=>void;
};

export function createBatteryExtrinsicCommandState():BatteryExtrinsicCommandState{
 return {
  pending:new PendingCommand(code=>!!code&&!code.endsWith('_outcome_unknown')&&(
   code.startsWith('battery_')||code.startsWith('operating_')||
   code.startsWith('structured_power_')||code.startsWith('market_inputs')||
   ['access_denied','historical_read_only','numeric_format','request_format'].includes(code)
  )),
  busy:false,
  evaluating:false,
  confirmed:false,
 };
}

function el<K extends keyof HTMLElementTagNameMap>(tag:K,className?:string,text?:string){
 const node=document.createElement(tag);
 if(className)node.className=className;
 if(text!==undefined)node.textContent=publicText(text);
 return node;
}

const curveLabel=(code:string)=>{try{return curveName(code);}catch{return friendly(code);}};
const reasonText=(error:unknown)=>error instanceof Error?error.message:String(error);

function formatDegradationLine(deg:BatteryDegradationView):string{
 if(deg.mode==='none_v1')return batteryDegradationModeNames.none_v1;
 const cost=deg.costPerMwh??'0';
 const basis=deg.basis?(batteryDegradationBasisNames[deg.basis]??friendly(deg.basis)):'';
 const vm=deg.valuationMode?(batteryDegradationValuationModeNames[deg.valuationMode]??friendly(deg.valuationMode)):'';
 return `Linear wear ${cost}/MWh · ${basis} · ${vm}`;
}

function drawBatteryDualTrackChart(
 host:HTMLElement,
 intervals:readonly BatteryExtrinsicExpectedInterval[],
 summary:BatteryFacilitySummaryView,
 currency:string,
 zone:string,
):void{
 host.replaceChildren();
 if(!intervals.length)return;

 const w=760,h=316,padL=58,padR=58,padT=22,socBottom=162,flowTop=188,flowBottom=286;
 const plotW=w-padL-padR;
 const socH=socBottom-padT;
 const flowH=flowBottom-flowTop;
 const flowZero=flowTop+flowH/2;

 const minSoc=parseVisualNumber(summary.minSocMwh);
 const maxSoc=Math.max(minSoc+1e-6,parseVisualNumber(summary.maxSocMwh));
 const termMin=parseVisualNumber(summary.terminalMinSocMwh);
 const termMax=parseVisualNumber(summary.terminalMaxSocMwh);
 const openSoc=parseVisualNumber(summary.openingSocMwh);
 const closingSocs=intervals.map(r=>parseVisualNumber(r.expectedClosingSocMwh));
 const charges=intervals.map(r=>Math.max(0,parseVisualNumber(r.expectedChargeMw)));
 const discharges=intervals.map(r=>Math.max(0,parseVisualNumber(r.expectedDischargeMw)));
 const disPrices=intervals.map(r=>parseVisualNumber(r.forwardDischargePrice));
 const chgPrices=intervals.map(r=>parseVisualNumber(r.forwardChargePrice));
 const avails=intervals.map(r=>Math.max(0,Math.min(1,parseVisualNumber(r.availableFraction))));
 const hasDistinctChgPrice=disPrices.some((p,i)=>Math.abs(chgPrices[i]-p)>1e-9);

 const socLo=Math.min(minSoc,openSoc,...closingSocs);
 const socHi=Math.max(maxSoc,openSoc,...closingSocs,socLo+1);
 const pAll=[...disPrices,...chgPrices];
 const pMinRaw=Math.min(...pAll);
 const pMaxRaw=Math.max(...pAll);
 const pPad=Math.max(1,(pMaxRaw-pMinRaw)*0.15);
 const pLo=pMinRaw-pPad;
 const pHi=pMaxRaw+pPad;

 const maxFlowMw=Math.max(1,parseVisualNumber(summary.maxChargeMw),parseVisualNumber(summary.maxDischargeMw),...charges,...discharges);

 const n=intervals.length;
 const slotW=plotW/n;
 const barW=Math.min(slotW,Math.max(0.5,Math.min(20,slotW*0.64)));
 const xCenter=(i:number)=>padL+(i+0.5)*slotW;
 const ySoc=(v:number)=>socBottom-((v-socLo)/(socHi-socLo||1))*socH;
 const yPrice=(v:number)=>socBottom-((v-pLo)/(pHi-pLo||1))*socH;

 const svg=svgNode('svg',{
  class:'battery-dispatch-svg',
  viewBox:`0 0 ${w} ${h}`,
  role:'img',
  'aria-label':'Expected battery state of charge, forward power prices, and charge/discharge dispatch schedule',
 });

 // Soft gradient fill under the expected SoC trajectory.
 const gradId=`battery-soc-grad-${Math.random().toString(36).slice(2,8)}`;
 const defs=svgNode('defs');
 const grad=svgNode('linearGradient',{id:gradId,x1:'0',y1:'0',x2:'0',y2:'1'});
 grad.append(
  svgNode('stop',{offset:'0%','stop-color':'var(--brand-cool)','stop-opacity':'0.28'}),
  svgNode('stop',{offset:'100%','stop-color':'var(--brand-cool)','stop-opacity':'0.02'}),
 );
 defs.append(grad);
 svg.append(defs);

 // Outage/derate vertical backdrop shading on partially or fully unavailable intervals.
 for(let i=0;i<n;i++){
  if(avails[i]<0.999){
   svg.append(svgNode('rect',{
    x:(padL+i*slotW).toFixed(1),
    y:padT,
    width:slotW.toFixed(1),
    height:(flowBottom-padT).toFixed(1),
    class:'battery-chart-outage',
   }));
  }
 }

 // Track 1 horizontal gridlines + dual Y-axis ticks (SoC MWh left, Forward price right).
 for(let step=0;step<=4;step++){
  const frac=step/4;
  const y=socBottom-socH*frac;
  svg.append(svgNode('line',{x1:padL,y1:y.toFixed(1),x2:w-padR,y2:y.toFixed(1),class:'thermal-dispatch-grid'}));
  const socTick=svgNode('text',{x:padL-6,y:(y+3.5).toFixed(1),'text-anchor':'end',class:'thermal-dispatch-axis'},`${(socLo+(socHi-socLo)*frac).toFixed(0)}`);
  const priceTick=svgNode('text',{x:w-padR+6,y:(y+3.5).toFixed(1),'text-anchor':'start',class:'thermal-dispatch-axis'},`${(pLo+(pHi-pLo)*frac).toFixed(1)}`);
  svg.append(socTick,priceTick);
 }

 // Capacity bounds (Min / Max SoC dashed lines) and Terminal SoC target band at right edge.
 for(const bound of [minSoc,maxSoc]){
  const yb=ySoc(bound);
  svg.append(svgNode('line',{x1:padL,y1:yb.toFixed(1),x2:w-padR,y2:yb.toFixed(1),class:'battery-chart-bound'}));
 }
 const yTermTop=ySoc(termMax);
 const yTermBot=ySoc(termMin);
 svg.append(svgNode('rect',{
  x:(w-padR-4).toFixed(1),
  y:Math.min(yTermTop,yTermBot).toFixed(1),
  width:8,
  height:Math.max(3,Math.abs(yTermBot-yTermTop)).toFixed(1),
  rx:2,
  class:'battery-chart-terminal-band',
 }));

 // Expected SoC area & line (starts at opening SoC at left edge, steps through interval closes).
 const socCoords:[number,number][]=[[padL,ySoc(openSoc)],...closingSocs.map((v,i):[number,number]=>[xCenter(i),ySoc(v)])];
 const socLineD=socCoords.map(([x,y],idx)=>`${idx?'L':'M'}${x.toFixed(1)},${y.toFixed(1)}`).join(' ');
 const socAreaD=`${socLineD} L${socCoords[socCoords.length-1][0].toFixed(1)},${socBottom.toFixed(1)} L${padL.toFixed(1)},${socBottom.toFixed(1)} Z`;
 svg.append(
  svgNode('path',{d:socAreaD,fill:`url(#${gradId})`}),
  svgNode('path',{d:socLineD,class:'battery-chart-soc-line'}),
 );

 // Forward power price overlay (discharge dashed; separate dotted charge curve when distinct).
 const pricePts=disPrices.map((p,i)=>`${xCenter(i).toFixed(1)},${yPrice(p).toFixed(1)}`).join(' ');
 if(n>1){
  svg.append(svgNode('polyline',{points:pricePts,class:'battery-chart-price-line'}));
  if(hasDistinctChgPrice){
   const chgPts=chgPrices.map((p,i)=>`${xCenter(i).toFixed(1)},${yPrice(p).toFixed(1)}`).join(' ');
   svg.append(svgNode('polyline',{points:chgPts,class:'battery-chart-chg-price-line'}));
  }
 }

 // Track 2: Diverging Charge (blue upward) vs Discharge (amber downward) MW bars around zero line.
 svg.append(
  svgNode('line',{x1:padL,y1:flowTop,x2:w-padR,y2:flowTop,class:'thermal-dispatch-grid'}),
  svgNode('line',{x1:padL,y1:flowZero.toFixed(1),x2:w-padR,y2:flowZero.toFixed(1),class:'battery-chart-zero-line'}),
  svgNode('line',{x1:padL,y1:flowBottom,x2:w-padR,y2:flowBottom,class:'thermal-dispatch-grid'}),
  svgNode('text',{x:padL-6,y:(flowTop+6).toFixed(1),'text-anchor':'end',class:'thermal-dispatch-axis'},`+${maxFlowMw.toFixed(0)}`),
  svgNode('text',{x:padL-6,y:(flowZero+3.5).toFixed(1),'text-anchor':'end',class:'thermal-dispatch-axis'},'0'),
  svgNode('text',{x:padL-6,y:(flowBottom+2).toFixed(1),'text-anchor':'end',class:'thermal-dispatch-axis'},`−${maxFlowMw.toFixed(0)}`),
 );

 const halfReach=flowH/2-2;
 for(let i=0;i<n;i++){
  const x=padL+i*slotW+(slotW-barW)/2;
  if(charges[i]>0){
   const bh=Math.max(1,(charges[i]/maxFlowMw)*halfReach);
   svg.append(svgNode('rect',{x:x.toFixed(1),y:(flowZero-bh).toFixed(1),width:barW.toFixed(2),height:bh.toFixed(1),rx:Math.min(1.5,barW/2),class:'battery-chart-charge-bar'}));
  }
  if(discharges[i]>0){
   const bh=Math.max(1,(discharges[i]/maxFlowMw)*halfReach);
   svg.append(svgNode('rect',{x:x.toFixed(1),y:flowZero.toFixed(1),width:barW.toFixed(2),height:bh.toFixed(1),rx:Math.min(1.5,barW/2),class:'battery-chart-discharge-bar'}));
  }
 }

 // Sparse X-axis labels (include MM-DD prefix when horizon spans multiple operating dates).
 const multiDay=intervals[0].operatingDate!==intervals[n-1].operatingDate;
 const stepX=Math.max(1,Math.ceil(n/(multiDay?6:8)));
 for(let i=0;i<n;i+=stepX){
  const cx=xCenter(i);
  const iv=intervals[i];
  const hh=iv.minute?`H${String(iv.hourBeginning).padStart(2,'0')}:${String(iv.minute).padStart(2,'0')}`:`H${String(iv.hourBeginning).padStart(2,'0')}`;
  const labelText=multiDay?`${iv.operatingDate.slice(5)} ${hh}`:hh;
  svg.append(svgNode('text',{x:cx.toFixed(1),y:h-10,'text-anchor':'middle',class:'thermal-dispatch-axis'},labelText));
 }

 // Track axis titles.
 svg.append(
  svgNode('text',{x:padL,y:13,class:'thermal-dispatch-axis-title'},'State of charge (MWh)'),
  svgNode('text',{x:w-padR,y:13,'text-anchor':'end',class:'thermal-dispatch-axis-title'},`Forward price (${currency}/MWh)`),
  svgNode('text',{x:padL,y:flowTop-7,class:'thermal-dispatch-axis-title'},'Expected dispatch (MW · +Charge / −Discharge)'),
 );

 const hudHost=el('div','extrinsic-hud-host');
 const crosshairData:CrosshairDatum[]=intervals.map((iv,i)=>({
  index:i,
  xCenter:xCenter(i),
  xLeft:padL+i*slotW,
  width:slotW,
  title:`${displayInstant(iv.start,zone)} · ${iv.operatingDate} H${String(iv.hourBeginning).padStart(2,'0')}:${String(iv.minute).padStart(2,'0')}`,
  metrics:[
   {label:'SoC (open → close)',value:`${iv.expectedOpeningSocMwh} → ${iv.expectedClosingSocMwh} MWh`,tone:'soc'},
   {label:'Charge',value:`${iv.expectedChargeMw} MW (${iv.expectedChargeMwh} MWh)`,tone:'charge'},
   {label:'Discharge',value:`${iv.expectedDischargeMw} MW (${iv.expectedDischargeMwh} MWh)`,tone:'discharge'},
   {label:'Forward price',value:iv.forwardDischargePrice===iv.forwardChargePrice?`${iv.forwardDischargePrice} ${currency}`:`Dis ${iv.forwardDischargePrice} / Chg ${iv.forwardChargePrice} ${currency}`},
   {label:'Cycling wear',value:`${iv.expectedDegradationCost} ${currency}`},
   {label:'Availability',value:`${(avails[i]*100).toFixed(0)}%`},
  ],
  markers:[
   {y:ySoc(closingSocs[i]),className:'extrinsic-marker-soc'},
   {y:yPrice(disPrices[i]),className:'extrinsic-marker-price'},
  ],
 }));
 attachSvgCrosshair(svg,hudHost,{
  plotTop:padT,
  plotBottom:flowBottom,
  emptyHint:'Hover, focus or click any interval on the chart to inspect exact expected SoC, dispatch MW, price and cycling wear',
  data:crosshairData,
 });

 const legend=el('div','thermal-dispatch-legend');
 const item=(cls:string,text:string)=>{
  const span=el('span','thermal-dispatch-legend-item');
  span.append(el('i',cls),document.createTextNode(text));
  return span;
 };
 legend.append(
  item('battery-legend-soc','Expected SoC (MWh)'),
  item('battery-legend-price',hasDistinctChgPrice?'Discharge forward price':'Forward power price'),
  ...(hasDistinctChgPrice?[item('battery-legend-chg-price','Charge forward price')]:[]),
  item('battery-legend-charge','Expected charge (MW)'),
  item('battery-legend-discharge','Expected discharge (MW)'),
  item('battery-legend-terminal','Terminal SoC target'),
 );

 host.append(hudHost,svg,legend);
}

export type MountBatteryExtrinsicOptions={
 api:Api;
 readContext:Record<string,unknown>;
 workingContext:Record<string,unknown>|null;
 tradeId:string;
 zone:string;
 activePolicy:BatteryActiveValuationPolicy|null;
 activeValuation:BatteryExtrinsicValuationView|null;
 activeRefusal:ValuationReason|null;
 models:readonly BatteryExtrinsicModelDescriptor[];
 onRecorded:()=>void;
 commandState?:BatteryExtrinsicCommandState;
 onBusyChange?:(busy:boolean,pending:boolean)=>void;
 idPrefix?:string;
};

/**
 * Interactive stochastic extrinsic valuation and valuation-policy governance panel
 * for a booked battery storage operating right. Presentation only: every valuation,
 * Greek, cycling degradation cost, spread basket, expected dispatch profile, refusal
 * and persistence transition comes from the managed backend.
 */
export function mountBatteryExtrinsic(host:HTMLElement,opts:MountBatteryExtrinsicOptions):()=>void{
 const state=opts.commandState??createBatteryExtrinsicCommandState();
 const domId=(suffix:string)=>`${opts.idPrefix??''}${suffix}`;
 const root=el('section','storage-extrinsic-panel battery-extrinsic-panel');
 root.id=domId('battery-extrinsic-panel');
 root.dataset.userTimeEvidence='';
 const zoneMarker=userZone(opts.zone);
 zoneMarker.hidden=true;
 let currentZone=opts.zone;
 root.append(zoneMarker,el('h3','option-section-title','Extrinsic valuation and stochastic models'));

 const activeBox=el('div','storage-extrinsic-active');
 const activeLine=el('p','field-help');
 if(opts.activePolicy){
  activeLine.append(
   document.createTextNode(`${batteryModelLabel(opts.activePolicy.model)} · Revision ${opts.activePolicy.revision} · Effective `),
   userTime(opts.activePolicy.effectiveAt,currentZone),
  );
  const paramSummary=summarizeBatteryParameters(opts.activePolicy.model,opts.activePolicy.parameters);
  if(paramSummary)activeBox.append(activeLine,el('p','field-help',`Active policy settings: ${paramSummary}`));
  else activeBox.append(activeLine);
 }else{
  activeLine.textContent='Active valuation policy: Supplied dispatch plan (no stochastic policy recorded).';
  activeBox.append(activeLine);
 }
 if(opts.activeRefusal){
  activeBox.append(el('p','field-help storage-extrinsic-refusal',`Extrinsic valuation unavailable: ${valuationReason(opts.activeRefusal,'operating_right')}`));
 }
 root.append(activeBox);

 const disposers:(()=>void)[]=[];
 const clearDisposers=(list:(()=>void)[])=>{while(list.length)list.pop()!();};
 const resultDisposers:(()=>void)[]=[];
 const historyDisposers:(()=>void)[]=[];
 let lastView:BatteryExtrinsicValuationView|null=null;
 let lastIsPreview=false;

 const compareHost=el('div','extrinsic-compare-host');
 const resultHost=el('div','storage-extrinsic-results');

 const comparisonBoard=createModelComparisonBoard<{view:BatteryExtrinsicValuationView;isPreview:boolean}>(compareHost,{
  title:'Session model comparison',
  onSelect:entry=>renderResult(entry.view.view,entry.view.isPreview,false),
 });

 const renderResult=(view:BatteryExtrinsicValuationView,isPreview:boolean,recordComparison=true,paramSummaryOverride?:string)=>{
  lastView=view;
  lastIsPreview=isPreview;
  if(recordComparison){
   const summaryText=paramSummaryOverride??(
    !isPreview&&opts.activePolicy
     ? summarizeBatteryParameters(opts.activePolicy.model,opts.activePolicy.parameters)
     : formatDegradationLine(view.degradation)
   );
   const key=`${view.model}|${summaryText}|${view.totalPresentValueExact}`;
   comparisonBoard.record({
    key,
    modelLabel:batteryModelLabel(view.model),
    parameterSummary:summaryText,
    totalDisplay:view.totalPresentValue,
    intrinsicDisplay:view.intrinsicPresentValue,
    extrinsicDisplay:view.extrinsicValue,
    currency:view.currency,
    extraMetricLabel:'Expected cycles (FCE)',
    extraMetricValue:view.expectedFullCycleEquivalents,
    activeRecorded:!isPreview,
    view:{view,isPreview},
   });
  }

  clearDisposers(resultDisposers);
  resultHost.replaceChildren();
  resultHost.append(
   el('p','field-help storage-extrinsic-banner',
    `${isPreview?'Interactive evaluation (not yet recorded)':'Active recorded valuation'} · ${batteryModelLabel(view.model)}`),
  );

  // 1. Physical facility & degradation specification ribbon.
  const specHost=el('div','extrinsic-spec-host');
  const fs=view.facilitySummary;
  renderFacilitySpecRibbon(specHost,[
   {label:'Power rating',value:`Chg ${fs.maxChargeMw} / Dis ${fs.maxDischargeMw} MW`},
   {label:'Energy capacity',value:`${fs.minSocMwh}–${fs.maxSocMwh} MWh`},
   {label:'Opening / Terminal SoC',value:`${fs.openingSocMwh} → ${fs.terminalMinSocMwh}–${fs.terminalMaxSocMwh} MWh`},
   {label:'Efficiency (chg / dis)',value:`${fs.chargeEfficiency} / ${fs.dischargeEfficiency}`},
   {label:'Throughput limit',value:fs.maximumThroughputMwh?`${fs.maximumThroughputMwh} MWh (used ${fs.openingThroughputMwh})`:'Uncapped'},
   {label:'Interval cadence',value:`${fs.intervalMinutes} min`},
   {label:'Cycling wear policy',value:formatDegradationLine(view.degradation)},
  ]);
  resultHost.append(specHost);

  // 2. Proportional Value Decomposition Waterfall (strictly additive PV components; cycling wear shown as footnote).
  const waterfallHost=el('div','extrinsic-waterfall-host');
  const isDeductWear=view.degradation.mode==='linear_throughput_v1'&&view.degradation.valuationMode==='deduct_from_pv';
  const wearNum=parseVisualNumber(view.expectedDegradationCost);
  const showWearFootnote=view.degradation.mode==='linear_throughput_v1'||Math.abs(wearNum)>1e-9;
  renderValueWaterfall(waterfallHost,{
   title:'Battery PV decomposition',
   totalLabel:'Total battery PV',
   totalDisplayValue:view.totalPresentValue,
   currency:view.currency,
   segments:[
    {
     id:'intrinsic',
     label:'Intrinsic optimal operating PV',
     displayValue:view.intrinsicOperatingPresentValue,
     numericValue:parseVisualNumber(view.intrinsicOperatingPresentValue),
     tone:'intrinsic',
    },
    {
     id:'extrinsic',
     label:'Extrinsic option value',
     displayValue:view.extrinsicValue,
     numericValue:parseVisualNumber(view.extrinsicValue),
     tone:'extrinsic',
    },
    {
     id:'access',
     label:'Horizon access fee PV',
     displayValue:view.accessFeePresentValue,
     numericValue:parseVisualNumber(view.accessFeePresentValue),
     tone:'fee',
    },
   ],
   footnote:showWearFootnote?{
    label:'Expected cycling wear',
    value:isDeductWear?`−${view.expectedDegradationCost}`:view.expectedDegradationCost,
    note:isDeductWear?'Already deducted inside operating PV':'Dispatch hurdle only (not deducted from cash PV)',
    tone:'degradation',
   }:undefined,
  });
  resultHost.append(waterfallHost);

  // 3. Value & Expected Operation KPI cards.
  const kpis=el('div','storage-extrinsic-kpis');
  const card=(label:string,value:string,accent?:boolean)=>{
   const c=el('div',accent?'storage-extrinsic-kpi storage-extrinsic-kpi-accent':'storage-extrinsic-kpi');
   c.append(el('span','storage-extrinsic-kpi-label',label),el('strong','storage-extrinsic-kpi-value',value));
   return c;
  };
  kpis.append(
   card('Total battery PV',`${view.totalPresentValue} ${view.currency}`,true),
   card('Intrinsic optimal PV',`${view.intrinsicPresentValue} ${view.currency}`),
   card('Extrinsic option value',`${view.extrinsicValue} ${view.currency}`,true),
   card('Supplied plan PV',`${view.suppliedPlanPresentValue} ${view.currency}`),
   card('Expected cycling wear',`${view.expectedDegradationCost} ${view.currency}`),
   card('Expected charge / discharge',`${view.expectedTotalChargeMwh} / ${view.expectedTotalDischargeMwh} MWh`),
   card('Expected full cycles (FCE)',view.expectedFullCycleEquivalents),
   card('Expected closing SoC',`${view.expectedClosingSocMwh} MWh`),
  );
  resultHost.append(kpis);

  // 4. Interactive Dual-Track Battery Dispatch & SoC Visualizer.
  if(view.expectedIntervals.length){
   const chartBox=el('div','storage-extrinsic-block');
   chartBox.append(el('h4','storage-extrinsic-subhead','Expected state of charge, power prices and dispatch profile'));
   const chartHost=el('div','thermal-dispatch-chart battery-dispatch-chart');
   chartBox.append(chartHost);
   drawBatteryDualTrackChart(chartHost,view.expectedIntervals,view.facilitySummary,view.currency,currentZone);
   resultHost.append(chartBox);
  }

  // 5. Volatility & cross-curve correlation sources.
  const volRows:string[][]=[];
  for(const src of view.volatilitySources){
   const modeLabel=batteryVolatilitySourceModeNames[src.sourceMode]??friendly(src.sourceMode);
   const displayCurve=curveLabel(src.curve);
   const roleLabel=batteryCurveRoleNames[src.role]??friendly(src.role);
   const surfaceLabel=src.productCode?friendly(src.productCode):'Direct curve';
   for(const m of src.monthlyVolatilities){
    volRows.push([
     roleLabel,
     displayCurve,
     modeLabel,
     surfaceLabel,
     m.month,
     m.volatility??'Missing',
     m.sourceKind?(batteryVolatilitySourceKindNames[m.sourceKind]??friendly(m.sourceKind)):'Unavailable',
    ]);
   }
  }
  if(volRows.length){
   const volBox=el('div','storage-extrinsic-block');
   volBox.append(el('h4','storage-extrinsic-subhead','Volatility sources'));
   const volGridHost=el('div');
   volBox.append(volGridHost);
   let volLayout=emptyGridLayout();
   const volGrid=renderDataGrid(
    volGridHost,
    `battery-extrinsic-vols-${opts.tradeId}`,
    'battery-extrinsic-vols',
    ['Role','Curve','Source mode','Option surface','Month','Annualized volatility','Origin'],
    volRows,
    [5],
    ()=>false,
    {keys:['role','curve','sourceMode','product','month','volatility','origin'],layout:volLayout,onLayout:v=>volLayout=v,pageSize:12},
   );
   resultDisposers.push(()=>volGrid.destroy());
   resultHost.append(volBox);
  }

  if(view.correlationSources.length){
   const corrBox=el('div','storage-extrinsic-block');
   corrBox.append(el('h4','storage-extrinsic-subhead','Cross-curve correlation marks'));
   const corrHost=el('div');
   corrBox.append(corrHost);
   let corrLayout=emptyGridLayout();
   const corrGrid=renderDataGrid(
    corrHost,
    `battery-extrinsic-corrs-${opts.tradeId}`,
    'battery-extrinsic-corrs',
    ['Curve pair','Month','Correlation'],
    view.correlationSources.map(c=>[`${curveLabel(c.firstCurve)} / ${curveLabel(c.secondCurve)}`,c.month,c.correlation??'Missing']),
    [2],
    ()=>false,
    {keys:['pair','month','correlation'],layout:corrLayout,onLayout:v=>corrLayout=v,pageSize:12},
   );
   resultDisposers.push(()=>corrGrid.destroy());
   resultHost.append(corrBox);
  }

  // 6. Spread Option Replicating Basket (for Rolling Intrinsic + Spread Option Basket).
  if(view.spreadBasket.length){
   const basketBox=el('div','storage-extrinsic-block');
   basketBox.append(el('h4','storage-extrinsic-subhead','Spread option replicating basket'));
   const basketHost=el('div');
   basketBox.append(basketHost);
   let bLayout=emptyGridLayout();
   const bGrid=renderDataGrid(
    basketHost,
    `battery-extrinsic-basket-${opts.tradeId}`,
    'battery-extrinsic-basket',
    ['Charge interval','Discharge interval','Cycle','Internal (MWh)','Grid chg (MWh)','Grid dis (MWh)','Dis. fwd','Chg. fwd','Eff. strike','Corr.','Years','Option unit','Intrinsic unit','Extrinsic unit',`Extrinsic PV (${view.currency})`],
    view.spreadBasket.map(leg=>[
     displayInstant(leg.chargeStart,currentZone),
     displayInstant(leg.dischargeStart,currentZone),
     leg.isReverseCycle?'Reverse':'Forward',
     leg.internalEnergyMwh,
     leg.gridChargeMwh,
     leg.gridDischargeMwh,
     leg.forwardDischargePrice,
     leg.forwardChargePrice,
     leg.effectiveStrike,
     leg.pairCorrelation,
     leg.yearsToExercise,
     leg.optionUnitValue,
     leg.intrinsicUnitValue,
     leg.extrinsicUnitValue,
     leg.extrinsicContribution,
    ]),
    [3,4,5,6,7,8,9,10,11,12,13,14],
    ()=>false,
    {
     keys:['chgAt','disAt','dir','intMwh','gChg','gDis','fDis','fChg','strike','rho','t','opt','intr','extU','extPv'],
     layout:bLayout,
     onLayout:v=>bLayout=v,
     pageSize:12,
     cells:(idx,col)=>col===0?userTime(view.spreadBasket[idx].chargeStart,currentZone):col===1?userTime(view.spreadBasket[idx].dischargeStart,currentZone):null,
    },
   );
   resultDisposers.push(()=>bGrid.destroy());
   resultHost.append(basketBox);
  }

  // 7. Power Curve Greeks and Monthly Bucket Vega Ladder.
  if(view.greeks){
   const g=view.greeks;
   const gBox=el('div','storage-extrinsic-block');
   const unitNote=g.dischargeUnit===g.chargeUnit?g.dischargeUnit:`${g.dischargeUnit} (discharge) / ${g.chargeUnit} (charge)`;
   gBox.append(
    el('h4','storage-extrinsic-subhead','Power price sensitivities and monthly vega ladder'),
    el('p','field-help',
     `Computed by deterministic market repricing (price bump ${g.priceBumpSize} ${unitNote}; volatility bump ${g.volatilityBumpSize} annualized).`),
   );
   if(g.curves.length){
    const cHost=el('div');
    gBox.append(cHost);
    let cLayout=emptyGridLayout();
    const cGrid=renderDataGrid(
     cHost,
     `battery-extrinsic-curve-greeks-${opts.tradeId}`,
     'battery-extrinsic-curve-greeks',
     ['Leg','Curve','Price unit','Price bump','Delta','Gamma',`Up P&L (${g.currency})`,`Down P&L (${g.currency})`],
     g.curves.map(c=>[batteryCurveRoleNames[c.role]??friendly(c.role),curveLabel(c.curve),c.priceUnit,c.bumpSize,c.delta,c.gamma,c.upPnl,c.downPnl]),
     [3,4,5,6,7],
     ()=>false,
     {keys:['role','curve','unit','bump','delta','gamma','up','down'],layout:cLayout,onLayout:v=>cLayout=v,pageSize:10},
    );
    resultDisposers.push(()=>cGrid.destroy());
   }
   const vegaCurveText=(v:{curve:string;curves?:string[]})=>
    Array.isArray(v.curves)&&v.curves.length>1?v.curves.map(curveLabel).join(' / '):curveLabel(v.curve);
   const vegaRows=[
    ...g.parallelVegas.map(v=>['Parallel',vegaCurveText(v),v.underlyingCode?friendly(v.underlyingCode):'All months',v.bumpSize,v.vega,v.upPnl,v.downPnl]),
    ...g.monthlyVegas.map(v=>[v.month??'Bucket',vegaCurveText(v),v.underlyingCode?friendly(v.underlyingCode):'Curve bucket',v.bumpSize,v.vega,v.upPnl,v.downPnl]),
   ];
   if(vegaRows.length){
    const vHost=el('div');
    gBox.append(vHost);
    let vLayout=emptyGridLayout();
    const vGrid=renderDataGrid(
     vHost,
     `battery-extrinsic-vega-ladder-${opts.tradeId}`,
     'battery-extrinsic-vega-ladder',
     ['Bucket','Curve','Volatility target','Vol bump','Vega',`Up P&L (${g.currency})`,`Down P&L (${g.currency})`],
     vegaRows,
     [3,4,5,6],
     ()=>false,
     {keys:['bucket','curve','target','bump','vega','up','down'],layout:vLayout,onLayout:v=>vLayout=v,pageSize:16},
    );
    resultDisposers.push(()=>vGrid.destroy());
   }
   if(g.refusals?.length){
    const rHost=el('div');
    gBox.append(el('p','field-help storage-extrinsic-refusal','Some sensitivity bumps were refused by the market boundary:'),rHost);
    let rLayout=emptyGridLayout();
    const rGrid=renderDataGrid(
     rHost,
     `battery-extrinsic-greek-refusals-${opts.tradeId}`,
     'battery-extrinsic-greek-refusals',
     ['Target','Sensitivity','Reason'],
     g.refusals.map(r=>[formatRefusalTarget(r.target,curveLabel,r.curves,r.month),friendly(r.kind),publicText(r.message)]),
     [],
     ()=>false,
     {keys:['target','kind','reason'],layout:rLayout,onLayout:v=>rLayout=v,pageSize:10},
    );
    resultDisposers.push(()=>rGrid.destroy());
   }
   resultHost.append(gBox);
  }

  // 8. Expected Interval Schedule Table.
  if(view.expectedIntervals.length){
   const intBox=el('div','storage-extrinsic-block');
   intBox.append(el('h4','storage-extrinsic-subhead','Expected interval schedule'));
   const tableHost=el('div');
   intBox.append(tableHost);
   let intLayout=emptyGridLayout();
   const intGrid=renderDataGrid(
    tableHost,
    `battery-extrinsic-intervals-${opts.tradeId}`,
    'battery-extrinsic-intervals',
    ['Interval start','Operating date','Avail.','Charge (MW)','Discharge (MW)','Open SoC (MWh)','Close SoC (MWh)','Throughput (MWh)',`Wear (${view.currency})`,'Dis. fwd','Chg. fwd','Dis. vol','Chg. vol','Corr.'],
    view.expectedIntervals.map(r=>[
     displayInstant(r.start,currentZone),r.operatingDate,r.availableFraction,r.expectedChargeMw,r.expectedDischargeMw,
     r.expectedOpeningSocMwh,r.expectedClosingSocMwh,r.expectedThroughputMwh,r.expectedDegradationCost,
     r.forwardDischargePrice,r.forwardChargePrice,r.dischargeVolatility,r.chargeVolatility,r.chargeDischargeCorrelation,
    ]),
    [2,3,4,5,6,7,8,9,10,11,12,13],
    ()=>false,
    {
     keys:['start','day','avail','chgMw','disMw','oSoc','cSoc','tp','wear','dFwd','cFwd','dVol','cVol','rho'],
     layout:intLayout,
     onLayout:v=>intLayout=v,
     pageSize:24,
     cells:(idx,col)=>col===0?userTime(view.expectedIntervals[idx].start,currentZone):null,
    },
   );
   resultDisposers.push(()=>intGrid.destroy());
   resultHost.append(intBox);
  }

  // 9. Collapsible Audit & technical details (verbatim UUIDs, exact rationals, solver work).
  const audit=el('details','storage-extrinsic-audit');
  audit.append(el('summary',undefined,'Audit & technical details'));
  const dl=el('dl','storage-extrinsic-dl');
  const row=(k:string,v:string,raw=false)=>{
   const dt=document.createElement('dt');dt.textContent=k;
   const dd=document.createElement('dd');dd.textContent=raw?v:publicText(v);
   dl.append(dt,dd);
  };
  const workParts=[
   `${view.work.intervals} intervals`,
   `${view.work.socLevels} SoC levels`,
   `${view.work.throughputLevels} throughput levels`,
   `${view.work.peakPhysicalStates} peak states`,
   ...(view.work.latticeEpochs>0?[`${view.work.latticeEpochs} price epochs`]:[]),
   ...(view.work.maxMarketNodesPerEpoch>0?[`${view.work.maxMarketNodesPerEpoch} max market nodes`]:[]),
   ...(view.work.totalEvaluatedStates>0?[`${view.work.totalEvaluatedStates} evaluated states`]:[]),
   ...(view.work.pathCount>0?[`${view.work.pathCount} paths (order ${view.work.basisOrder})`]:[]),
   ...(view.work.spreadBasketLegs>0?[`${view.work.spreadBasketLegs} spread basket legs`]:[]),
  ];
  row('Model identifier',view.model,true);
  row('Day-count basis',batteryDayCountNames[view.dayCount]??friendly(view.dayCount));
  row('Numerical method',batteryNumericalPolicyNames[view.numericalPolicy]??friendly(view.numericalPolicy));
  row('Valuation measure',view.measureLabel);
  row('Cycling degradation policy',formatDegradationLine(view.degradation));
  row('Throughput policy',batteryThroughputPolicyNames[view.facilitySummary.throughputPolicy]??friendly(view.facilitySummary.throughputPolicy));
  row('Variable O&M',`${view.facilitySummary.variableCostPerMwh} ${view.dischargeUnit}`);
  row('Exact total PV',view.totalPresentValueExact);
  row('Exact intrinsic PV',view.intrinsicPresentValueExact);
  row('Exact extrinsic PV',view.extrinsicValueExact);
  row('Exact supplied-plan PV',view.suppliedPlanPresentValueExact);
  row('Exact expected wear cost',view.expectedDegradationCostExact);
  row('Operating PV (before access fee)',`${view.operatingPresentValue} ${view.currency}`);
  row('Intrinsic operating PV',`${view.intrinsicOperatingPresentValue} ${view.currency}`);
  row('Solver work',workParts.join(' · '));
  row('Trade ID',view.tradeId,true);
  if(opts.activePolicy)row('Active policy ID',opts.activePolicy.policyId,true);
  audit.append(dl);
  resultHost.append(audit);
 };

 // Interactive model & cycling degradation parameter form (zero silent default when no policy is recorded!).
 const form=el('div','storage-extrinsic-form');
 const modelSelect=el('select');
 modelSelect.id=domId('battery-extrinsic-model');
 modelSelect.append(new Option('Choose…',''));
 const modelList=opts.models.length
  ? opts.models.map(m=>m.model)
  : ['battery_1f_ou_lattice_dp_v1','battery_2f_lsmc_v1','battery_rolling_intrinsic_spread_v1','battery_supplied_plan_v1'];
 for(const code of modelList)modelSelect.append(new Option(batteryModelLabel(code),code));
 const modelLabel=el('label',undefined,'Valuation model');
 modelLabel.htmlFor=modelSelect.id;
 const modelRow=el('div','option-row');
 modelRow.append(modelLabel,modelSelect);
 form.append(modelRow);

 const makeField=(id:string,labelText:string,inputMode:'decimal'|'numeric'='decimal')=>{
  const wrap=el('div','option-row');
  const lbl=el('label',undefined,labelText);
  lbl.htmlFor=id;
  const inp=el('input');
  inp.id=id;
  inp.inputMode=inputMode;
  wrap.append(lbl,inp);
  return {wrap,inp};
 };
 const makeSelect=(id:string,labelText:string,entries:[string,string][])=>{
  const wrap=el('div','option-row');
  const lbl=el('label',undefined,labelText);
  lbl.htmlFor=id;
  const sel=el('select');
  sel.id=id;
  sel.append(new Option('Choose…',''));
  for(const [val,text] of entries)sel.append(new Option(text,val));
  wrap.append(lbl,sel);
  return {wrap,sel};
 };

 const alphaField=makeField(domId('battery-extrinsic-alpha'),'Mean reversion rate (per year)');
 const shortAlphaField=makeField(domId('battery-extrinsic-short-alpha'),'Short-factor mean reversion (per year)');
 const longAlphaField=makeField(domId('battery-extrinsic-long-alpha'),'Long-factor mean reversion (per year)');
 const shortWeightField=makeField(domId('battery-extrinsic-short-weight'),'Short-factor weight');
 const longWeightField=makeField(domId('battery-extrinsic-long-weight'),'Long-factor weight');
 const slCorrField=makeField(domId('battery-extrinsic-sl-corr'),'Short–long correlation (−1 to 1)');
 const socLevelsField=makeField(domId('battery-extrinsic-soc-levels'),'State-of-charge grid levels (5–65)','numeric');
 const tpLevelsField=makeField(domId('battery-extrinsic-throughput-levels'),'Throughput grid levels (1–17)','numeric');
 const pathCountField=makeField(domId('battery-extrinsic-paths'),'Antithetic path count (even, 64–16,384)','numeric');
 const seedField=makeField(domId('battery-extrinsic-seed'),'Deterministic seed','numeric');
 const basisSelect=makeSelect(domId('battery-extrinsic-basis'),'Regression basis order',[['1','Linear (order 1)'],['2','Quadratic (order 2)']]);
 const spreadSelect=makeSelect(domId('battery-extrinsic-spread-model'),'Spread option model',[
  ['bachelier_normal_v1',batterySpreadOptionModelNames.bachelier_normal_v1],
  ['kirk_lognormal_v1',batterySpreadOptionModelNames.kirk_lognormal_v1],
 ]);
 const decayField=makeField(domId('battery-extrinsic-decay'),'Inter-interval correlation decay (per hour)');
 const pairingSelect=makeSelect(domId('battery-extrinsic-pairing'),'Spread basket pairing',[
  ['intraday_greedy_envelope_v1',batteryBasketPairingNames.intraday_greedy_envelope_v1],
 ]);
 const planNote=el('p','field-help','Reverts the battery storage right back to static supplied-plan valuation; takes no stochastic parameters.');

 const degBox=el('div','battery-degradation-box');
 degBox.append(el('span','battery-degradation-title','Cycling wear & degradation policy'));
 const degGrid=el('div','storage-extrinsic-params');
 const degModeSelect=makeSelect(domId('battery-extrinsic-deg-mode'),'Degradation mode',[
  ['none_v1',batteryDegradationModeNames.none_v1],
  ['linear_throughput_v1',batteryDegradationModeNames.linear_throughput_v1],
 ]);
 const degCostField=makeField(domId('battery-extrinsic-deg-cost'),'Wear cost per MWh');
 const degBasisSelect=makeSelect(domId('battery-extrinsic-deg-basis'),'Volume basis',[
  ['grid_charge_plus_discharge',batteryDegradationBasisNames.grid_charge_plus_discharge],
  ['discharged_energy',batteryDegradationBasisNames.discharged_energy],
  ['full_cycle_equivalent',batteryDegradationBasisNames.full_cycle_equivalent],
 ]);
 const degValSelect=makeSelect(domId('battery-extrinsic-deg-valuation'),'PV valuation treatment',[
  ['deduct_from_pv',batteryDegradationValuationModeNames.deduct_from_pv],
  ['dispatch_hurdle_only',batteryDegradationValuationModeNames.dispatch_hurdle_only],
 ]);
 degGrid.append(degModeSelect.wrap,degCostField.wrap,degBasisSelect.wrap,degValSelect.wrap);
 degBox.append(degGrid);

 const paramsGrid=el('div','storage-extrinsic-params');
 paramsGrid.append(
  planNote,
  alphaField.wrap,
  shortAlphaField.wrap,
  longAlphaField.wrap,
  shortWeightField.wrap,
  longWeightField.wrap,
  slCorrField.wrap,
  socLevelsField.wrap,
  tpLevelsField.wrap,
  pathCountField.wrap,
  seedField.wrap,
  basisSelect.wrap,
  spreadSelect.wrap,
  decayField.wrap,
  pairingSelect.wrap,
 );
 form.append(paramsGrid,degBox);

 const reasonRow=el('div','option-row');
 const reasonInput=el('input');
 reasonInput.id=domId('battery-extrinsic-reason');
 const reasonLabel=el('label',undefined,'Policy reason');
 reasonLabel.htmlFor=reasonInput.id;
 reasonRow.append(reasonLabel,reasonInput);

 const actions=el('div','storage-extrinsic-actions');
 const evaluateBtn=el('button','secondary','Value extrinsic');
 evaluateBtn.type='button';
 evaluateBtn.id=domId('battery-extrinsic-evaluate');
 const recordBtn=el('button',undefined,'Record valuation policy');
 recordBtn.type='button';
 recordBtn.id=domId('battery-extrinsic-record');
 const statusLine=el('p','field-help');
 statusLine.id=domId('battery-extrinsic-status');
 statusLine.setAttribute('role','status');
 actions.append(evaluateBtn);
 if(opts.workingContext!==null){
  form.append(reasonRow);
  actions.append(recordBtn);
 }else{
  form.append(el('p','field-help','Record or change valuation policies from the main working window.'));
 }
 form.append(actions,statusLine);
 root.append(form,compareHost,resultHost);

 // Policy revision history section.
 const historyBox=el('div','storage-extrinsic-block');
 historyBox.append(el('h4','storage-extrinsic-subhead','Valuation policy history'));
 const historyContent=el('div','storage-extrinsic-history');
 historyContent.id=domId('battery-extrinsic-history');
 historyBox.append(historyContent);
 root.append(historyBox);

 const applyPolicyFields=(model:string,p:Record<string,unknown>|null)=>{
  modelSelect.value=model;
  const str=(k:string)=>!p||p[k]===undefined||p[k]===null?'':String(p[k]);
  alphaField.inp.value=str('meanReversionRate');
  shortAlphaField.inp.value=str('shortMeanReversionRate');
  longAlphaField.inp.value=str('longMeanReversionRate');
  shortWeightField.inp.value=str('shortFactorWeight');
  longWeightField.inp.value=str('longFactorWeight');
  slCorrField.inp.value=str('shortLongCorrelation');
  socLevelsField.inp.value=str('socLevels');
  tpLevelsField.inp.value=str('throughputLevels');
  pathCountField.inp.value=str('pathCount');
  seedField.inp.value=str('seed');
  basisSelect.sel.value=str('basisOrder');
  spreadSelect.sel.value=str('spreadOptionModel');
  decayField.inp.value=str('correlationDecayRatePerHour');
  pairingSelect.sel.value=str('basketPairingPolicy');
  const deg=(p?.degradation??null) as Record<string,unknown>|null;
  degModeSelect.sel.value=deg&&deg.mode?String(deg.mode):'';
  degCostField.inp.value=deg&&deg.costPerMwh!==undefined&&deg.costPerMwh!==null?String(deg.costPerMwh):'';
  degBasisSelect.sel.value=deg&&deg.basis?String(deg.basis):'';
  degValSelect.sel.value=deg&&deg.valuationMode?String(deg.valuationMode):'';
 };

 // Pre-populate ONLY from a pending command awaiting confirmation or an already-recorded policy (never invent defaults!).
 if(state.pending.command){
  const body=state.pending.command.body;
  applyPolicyFields(String(body.model??''),(body.parameters??null) as Record<string,unknown>|null);
  reasonInput.value=String(body.reason??'');
  statusLine.textContent='An earlier policy change request is awaiting confirmation. Retry the original policy change.';
 }else if(opts.activePolicy){
  applyPolicyFields(opts.activePolicy.model,opts.activePolicy.parameters);
 }

 let alive=true;
 const abort=new AbortController();

 const updateVisibility=()=>{
  const m=modelSelect.value;
  const is1f=m==='battery_1f_ou_lattice_dp_v1';
  const is2f=m==='battery_2f_lsmc_v1';
  const isRolling=m==='battery_rolling_intrinsic_spread_v1';
  const isPlan=m==='battery_supplied_plan_v1';
  const isStochastic=is1f||is2f||isRolling;
  const isLinearDeg=isStochastic&&degModeSelect.sel.value==='linear_throughput_v1';

  planNote.hidden=!isPlan;
  alphaField.wrap.hidden=!is1f;
  shortAlphaField.wrap.hidden=!is2f;
  longAlphaField.wrap.hidden=!is2f;
  shortWeightField.wrap.hidden=!is2f;
  longWeightField.wrap.hidden=!is2f;
  slCorrField.wrap.hidden=!is2f;
  socLevelsField.wrap.hidden=!isStochastic;
  tpLevelsField.wrap.hidden=!isStochastic;
  pathCountField.wrap.hidden=!is2f;
  seedField.wrap.hidden=!is2f;
  basisSelect.wrap.hidden=!is2f;
  spreadSelect.wrap.hidden=!isRolling;
  decayField.wrap.hidden=!isRolling;
  pairingSelect.wrap.hidden=!isRolling;
  degBox.hidden=!isStochastic;
  degCostField.wrap.hidden=!isLinearDeg;
  degBasisSelect.wrap.hidden=!isLinearDeg;
  degValSelect.wrap.hidden=!isLinearDeg;

  const isBusy=state.busy||state.evaluating;
  const locked=isBusy||!!state.pending.command;
  modelSelect.disabled=locked;
  alphaField.inp.disabled=shortAlphaField.inp.disabled=longAlphaField.inp.disabled=locked;
  shortWeightField.inp.disabled=longWeightField.inp.disabled=slCorrField.inp.disabled=locked;
  socLevelsField.inp.disabled=tpLevelsField.inp.disabled=pathCountField.inp.disabled=seedField.inp.disabled=locked;
  basisSelect.sel.disabled=spreadSelect.sel.disabled=decayField.inp.disabled=pairingSelect.sel.disabled=locked;
  degModeSelect.sel.disabled=degCostField.inp.disabled=degBasisSelect.sel.disabled=degValSelect.sel.disabled=locked;
  reasonInput.disabled=locked;
  evaluateBtn.disabled=locked||!isStochastic;
  recordBtn.disabled=isBusy||(!m&&!state.pending.command);
  recordBtn.textContent=state.pending.command?'Retry original policy change':'Record valuation policy';
  opts.onBusyChange?.(isBusy,!!state.pending.command);
 };
 state.syncMounted=updateVisibility;

 modelSelect.addEventListener('change',()=>{statusLine.textContent='';updateVisibility();});
 degModeSelect.sel.addEventListener('change',()=>{statusLine.textContent='';updateVisibility();});

 const collectPayload=()=>buildBatteryPolicyPayload({
  model:modelSelect.value,
  meanReversionRate:alphaField.inp.value,
  shortMeanReversionRate:shortAlphaField.inp.value,
  longMeanReversionRate:longAlphaField.inp.value,
  shortFactorWeight:shortWeightField.inp.value,
  longFactorWeight:longWeightField.inp.value,
  shortLongCorrelation:slCorrField.inp.value,
  socLevels:socLevelsField.inp.value,
  throughputLevels:tpLevelsField.inp.value,
  pathCount:pathCountField.inp.value,
  seed:seedField.inp.value,
  basisOrder:basisSelect.sel.value,
  spreadOptionModel:spreadSelect.sel.value,
  correlationDecayRatePerHour:decayField.inp.value,
  basketPairingPolicy:pairingSelect.sel.value,
  degradationMode:degModeSelect.sel.value,
  degradationCostPerMwh:degCostField.inp.value,
  degradationBasis:degBasisSelect.sel.value,
  degradationValuationMode:degValSelect.sel.value,
 });

 evaluateBtn.onclick=()=>void(async()=>{
  if(state.busy||state.evaluating||state.pending.command)return;
  const built=collectPayload();
  if(!built.ok){statusLine.textContent=built.message;return;}
  if(built.model==='battery_supplied_plan_v1'){statusLine.textContent='Choose one of the stochastic models to evaluate extrinsic value.';return;}
  state.evaluating=true;statusLine.textContent='Evaluating stochastic battery model and Greeks…';updateVisibility();
  try{
   const result=await opts.api<BatteryExtrinsicValuationView>('physical/power-trades/battery/extrinsic',{
    context:opts.readContext,
    tradeId:opts.tradeId,
    model:built.model,
    parameters:built.parameters,
    includeGreeks:true,
   },abort.signal);
   if(!alive)return;
   statusLine.textContent='';
   renderResult(result,true,true,summarizeBatteryParameters(built.model,built.parameters));
  }catch(error){
   if(alive)statusLine.textContent=`Extrinsic valuation refused: ${reasonText(error)}`;
  }finally{
   if(alive){
    state.evaluating=false;
    state.syncMounted?.();
   }
  }
 })();

 recordBtn.onclick=()=>void(async()=>{
  if(state.busy||state.evaluating||opts.workingContext===null)return;
  if(!state.pending.command){
   const built=collectPayload();
   if(!built.ok){statusLine.textContent=built.message;return;}
   const why=reasonInput.value.trim();
   if(!why){statusLine.textContent='Enter the reason for recording this valuation policy.';return;}
   state.pending.begin('physical/power-trades/battery/valuation-policy',{
    context:opts.workingContext,
    tradeId:opts.tradeId,
    expectedRevision:opts.activePolicy?opts.activePolicy.revision:0,
    reason:why,
    model:built.model,
    parameters:built.parameters,
   });
  }
  const command=state.pending.command!,wasUncertain=state.pending.sending();
  state.busy=true;statusLine.textContent='Recording valuation policy…';updateVisibility();
  try{
   const receipt=await opts.api<{operationId:string;tradeId:string;revision:number}>('physical/power-trades/battery/valuation-policy',{
    ...command.body,
    operationId:command.operationId,
   });
   if(receipt?.operationId!==command.operationId||receipt.tradeId!==opts.tradeId)
    throw Error('The response did not identify this policy request. Retry the original policy change to confirm its outcome.');
   state.pending.clear();
   state.confirmed=true;
   state.busy=false;
   if(alive)statusLine.textContent=`Valuation policy revision ${receipt.revision} recorded.`;
   if(state.syncMounted){
    state.confirmed=false;
    state.syncMounted();
    opts.onRecorded();
   }
  }catch(error){
   state.pending.failed((error as {code?:string}|null)?.code,wasUncertain);
   state.busy=false;
   if(alive){
    statusLine.textContent=`${state.pending.command?'The policy change is not confirmed. Retry the original policy change: ':'Policy change refused: '}${reasonText(error)}`;
   }
   state.syncMounted?.();
  }
 })();

 if(opts.activeValuation)renderResult(opts.activeValuation,false,true);

 // Policy revision history with live display-timezone updates and explicit Load more pagination.
 const pageSize=25;
 let loadedRevisions:PolicyHistoryRevision[]=[];
 let hasMoreHistory=false;
 let historyLoading=false;
 let histLayout=emptyGridLayout();

 const renderHistory=()=>{
  clearDisposers(historyDisposers);
  historyContent.replaceChildren();
  if(!loadedRevisions.length){
   historyContent.append(el('p','field-help','No valuation policy revisions recorded yet.'));
   return;
  }
  const tableHost=el('div');
  historyContent.append(tableHost);
  const rows=loadedRevisions.map(r=>[
   String(r.revision),
   batteryModelLabel(r.model),
   summarizeBatteryParameters(r.model,r.parameters),
   displayInstant(r.effectiveAt,currentZone),
   r.reason,
  ]);
  const grid=renderDataGrid(
   tableHost,
   `battery-extrinsic-history-${opts.tradeId}`,
   'battery-extrinsic-history',
   ['Revision','Valuation model','Parameters & wear','Effective','Reason'],
   rows,
   [0],
   ()=>false,
   {
    keys:['rev','model','params','effective','reason'],
    rowKeys:loadedRevisions.map(r=>r.policyId),
    layout:histLayout,
    onLayout:v=>histLayout=v,
    pageSize:10,
    cells:(idx,col)=>col===3?userTime(loadedRevisions[idx].effectiveAt,currentZone):null,
   },
  );
  historyDisposers.push(()=>grid.destroy());
  if(hasMoreHistory){
   const moreBtn=el('button','secondary','Load more revisions');
   moreBtn.type='button';
   moreBtn.id=domId('battery-extrinsic-history-more');
   moreBtn.disabled=historyLoading;
   moreBtn.onclick=()=>void loadHistoryPage(loadedRevisions.length);
   historyContent.append(moreBtn);
  }
 };

 const loadHistoryPage=async(offset:number)=>{
  if(historyLoading)return;
  historyLoading=true;
  const moreBtn=historyContent.querySelector<HTMLButtonElement>(`#${domId('battery-extrinsic-history-more')}`);
  if(moreBtn)moreBtn.disabled=true;
  try{
   const hist=await opts.api<PolicyHistoryResponse>('physical/power-trades/battery/valuation-policy/history',{
    context:opts.readContext,
    tradeId:opts.tradeId,
    offset,
    limit:pageSize,
   },abort.signal);
   if(!alive)return;
   loadedRevisions=offset===0?hist.revisions:[...loadedRevisions,...hist.revisions];
   hasMoreHistory=hist.hasMore;
   historyLoading=false;
   renderHistory();
  }catch(error){
   historyLoading=false;
   if(alive){
    if(offset===0)historyContent.replaceChildren(el('p','field-help',`Could not read valuation policy history: ${reasonText(error)}`));
    else{
     if(moreBtn)moreBtn.disabled=false;
     historyContent.append(el('p','field-help storage-extrinsic-refusal',`Could not load additional revisions: ${reasonText(error)}`));
    }
   }
  }
 };

 const onZoneChange=()=>{
  const next=zoneMarker.textContent?.trim();
  if(next&&next!==currentZone){
   currentZone=next;
   if(loadedRevisions.length)renderHistory();
   if(lastView)renderResult(lastView,lastIsPreview,false);
  }
 };
 root.addEventListener('user-time-change',onZoneChange);
 disposers.push(()=>root.removeEventListener('user-time-change',onZoneChange));

 if(!opts.activePolicy){
  historyContent.append(el('p','field-help','No valuation policy revisions recorded yet.'));
 }else{
  void loadHistoryPage(0);
 }

 updateVisibility();
 host.append(root);
 if(state.confirmed)queueMicrotask(()=>{if(alive&&state.syncMounted===updateVisibility&&state.confirmed){state.confirmed=false;opts.onRecorded();}});
 return()=>{
  alive=false;
  state.evaluating=false;
  if(state.syncMounted===updateVisibility)state.syncMounted=undefined;
  abort.abort();
  clearDisposers(resultDisposers);
  clearDisposers(historyDisposers);
  clearDisposers(disposers);
  root.remove();
 };
}
