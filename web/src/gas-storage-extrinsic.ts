import {emptyGridLayout,renderDataGrid} from './data-grid.js';
import {
 attachSvgCrosshair,
 type CrosshairDatum,
 createModelComparisonBoard,
 formatRefusalTarget,
 parseVisualNumber,
 renderFacilitySpecRibbon,
 renderValueWaterfall,
} from './extrinsic-visuals.js';
import {drawPath,type RatchetBand} from './gas-storage-charts.js';
import {
 clearStorageChart,
 csoBasketChart,
 expectedFlowChart,
 renderInventoryComparison,
 renderStorageChart,
 storageValueChart,
 storageValueRows,
 valuationComparisonRows,
 vegaLadderChart,
} from './gas-storage-insight.js';
import type {StoragePathDay} from './gas-storage-path.js';
import {
 basketPairingNames,
 buildPolicyPayload,
 correlationPolicyNames,
 dayCountNames,
 distinctDeliveryMonths,
 numericalPolicyNames,
 orderedMonthPairs,
 spreadOptionModelNames,
 storageModelLabel,
 summarizeStorageParameters,
 volatilitySourceKindNames,
 volatilitySourceModeNames,
 type ActiveValuationPolicy,
 type ExtrinsicModelDescriptor,
 type ExtrinsicValuationView,
} from './gas-storage-extrinsic-model.js';
import {curveName,displayInstant,friendly,publicText} from './market-view.js';
import {PendingCommand} from './pending-command.js';
import {renderRegularTable} from './regular-table.js';
import {userTime,userZone} from './user-time-display.js';
import {valuationReason,type ValuationReason} from './valuation-status.js';

export {storageModelLabel,summarizeStorageParameters};
export type {ActiveValuationPolicy,ExtrinsicModelDescriptor,ExtrinsicValuationView};

type Api=<T>(path:string,body?:unknown,signal?:AbortSignal)=>Promise<T>;

type PolicyHistoryRevision={policyId:string;revision:number;model:string;parameters:Record<string,unknown>|null;reason:string;effectiveAt:string;publicationOrder:number};
type PolicyHistoryResponse={
 tradeId:string;
 instrumentId:string;
 revisions:PolicyHistoryRevision[];
 hasMore:boolean;
};

export type ExtrinsicCommandState={
 readonly pending:PendingCommand;
 busy:boolean;
 evaluating:boolean;
 confirmed:boolean;
 syncMounted?:()=>void;
};

export function createExtrinsicCommandState():ExtrinsicCommandState{
 return {
  pending:new PendingCommand(code=>!!code&&!code.endsWith('_outcome_unknown')&&(code.startsWith('gas_storage_')||['access_denied','historical_read_only','numeric_format','request_format'].includes(code))),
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

export type MountExtrinsicOptions={
 api:Api;
 readContext:Record<string,unknown>;
 workingContext:Record<string,unknown>|null;
 tradeId:string;
 unit:string;
 currency:string;
 zone:string;
 drawing:{minimum:string;maximum:string;edges:string[];unit:string;per:'day'};
 /** The contract's ratchet bands, drawn behind expected inventory. */
 bands:readonly RatchetBand[];
 /** The recorded plan in force's daily path, which expected inventory is drawn against; null when none is in force. */
 planPath:readonly StoragePathDay[]|null;
 days:readonly {gas_day:string}[];
 activePolicy:ActiveValuationPolicy|null;
 activeValuation:ExtrinsicValuationView|null;
 activeRefusal:ValuationReason|null;
 models:readonly ExtrinsicModelDescriptor[];
 onRecorded:()=>void;
 commandState?:ExtrinsicCommandState;
 onBusyChange?:(busy:boolean,pending:boolean)=>void;
};

/**
 * Interactive stochastic extrinsic valuation and valuation-policy governance panel
 * for a booked commercial gas storage contract. Presentation only: every valuation,
 * Greek, replicating basket, refusal and persistence transition comes from the backend.
 */
export function mountGasStorageExtrinsic(host:HTMLElement,opts:MountExtrinsicOptions):()=>void{
 const state=opts.commandState??createExtrinsicCommandState();
 const root=el('section','storage-extrinsic-panel');
 root.id='storage-extrinsic-panel';
 root.dataset.userTimeEvidence='';
 // Hidden marker updated by refreshUserTimes(doc, nextZone) before 'user-time-change' fires.
 const zoneMarker=userZone(opts.zone);
 zoneMarker.hidden=true;
 let currentZone=opts.zone;
 root.append(zoneMarker,el('h3','option-section-title','Extrinsic valuation and stochastic models'));

 const activeBox=el('div','storage-extrinsic-active');
 const activeLine=el('p','field-help');
 if(opts.activePolicy){
  activeLine.append(
   document.createTextNode(`${storageModelLabel(opts.activePolicy.model)} · Revision ${opts.activePolicy.revision} · Effective `),
   userTime(opts.activePolicy.effectiveAt,currentZone),
  );
  const activeSummary=summarizeStorageParameters(opts.activePolicy.model,opts.activePolicy.parameters);
  if(activeSummary)activeBox.append(activeLine,el('p','field-help',`Active policy settings: ${activeSummary}`));
  else activeBox.append(activeLine);
 }else{
  activeLine.textContent='Active valuation policy: Deterministic plan in force (no stochastic policy recorded).';
  activeBox.append(activeLine);
 }
 if(opts.activeRefusal){
  activeBox.append(el('p','field-help storage-extrinsic-refusal',`Extrinsic valuation unavailable: ${valuationReason(opts.activeRefusal,'gas_storage')}`));
 }
 root.append(activeBox);

 const months=distinctDeliveryMonths(opts.days);
 const pairs=orderedMonthPairs(months);
 const disposers:(()=>void)[]=[];
 const clearDisposers=(list:(()=>void)[])=>{while(list.length)list.pop()!();};
 const resultDisposers:(()=>void)[]=[];
 const historyDisposers:(()=>void)[]=[];

 // Result area (reused for active valuation on initial read and interactive runs).
 const compareHost=el('div','extrinsic-compare-host');
 const resultHost=el('div','storage-extrinsic-results');
 type Shown={view:ExtrinsicValuationView;isPreview:boolean};
 const resultLabel=(shown:Shown)=>`${shown.isPreview?'Interactive evaluation':'Recorded valuation'} · ${storageModelLabel(shown.view.model)}`;
 // What the result area shows now, so the next evaluation can be compared with it.
 let shown:Shown|null=null;
 const chartHost=()=>{const host=el('div','storage-extrinsic-chart');resultDisposers.push(()=>clearStorageChart(host));return host;};

 const comparisonBoard=createModelComparisonBoard<{view:ExtrinsicValuationView;isPreview:boolean}>(compareHost,{
  title:'Session model comparison',
  onSelect:entry=>renderResult(entry.view.view,entry.view.isPreview,false),
 });

 const renderResult=(view:ExtrinsicValuationView,isPreview:boolean,recordComparison=true,paramSummaryOverride?:string)=>{
  if(recordComparison){
   const summaryText=paramSummaryOverride??(
    !isPreview&&opts.activePolicy
     ? summarizeStorageParameters(opts.activePolicy.model,opts.activePolicy.parameters)
     : `${view.work.inventoryLevels} inventory levels · ${view.work.gasDays} days`
   );
   const key=`${view.model}|${summaryText}|${view.totalPresentValueExact}`;
   comparisonBoard.record({
    key,
    modelLabel:storageModelLabel(view.model),
    parameterSummary:summaryText,
    totalDisplay:view.totalPresentValue,
    intrinsicDisplay:view.intrinsicPresentValue,
    extrinsicDisplay:view.extrinsicValue,
    currency:view.currency,
    extraMetricLabel:'Evaluated horizon',
    extraMetricValue:`${view.work.gasDays} days`,
    activeRecorded:!isPreview,
    view:{view,isPreview},
   });
  }

  const previous=shown;
  shown={view,isPreview};
  clearDisposers(resultDisposers);
  resultHost.replaceChildren();
  resultHost.append(
   el('p','field-help storage-extrinsic-banner',
    `${isPreview?'Interactive evaluation (not yet recorded)':'Active recorded valuation'} · ${storageModelLabel(view.model)}`),
  );

  // 0. Facility capacity ribbon and value decomposition waterfall.
  const specHost=el('div','extrinsic-spec-host');
  renderFacilitySpecRibbon(specHost,[
   {label:'Working gas range',value:`${opts.drawing.minimum}–${opts.drawing.maximum} ${view.unit}`},
   {label:'Ratchet breakpoints',value:`${opts.drawing.edges.length} edge${opts.drawing.edges.length===1?'':'s'}`},
   {label:'Horizon',value:`${view.work.gasDays} gas days · ${view.work.inventoryLevels} grid levels`},
   {label:'Currency',value:view.currency},
  ]);
  resultHost.append(specHost);

  const waterfallHost=el('div','extrinsic-waterfall-host');
  renderValueWaterfall(waterfallHost,{
   title:'Gas storage PV decomposition',
   totalLabel:'Total storage PV',
   totalDisplayValue:view.totalPresentValue,
   currency:view.currency,
   segments:[
    {
     id:'intrinsic',
     label:'Intrinsic operating PV',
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
     id:'capacity',
     label:'Monthly capacity charge',
     displayValue:view.capacityChargePresentValue,
     numericValue:parseVisualNumber(view.capacityChargePresentValue),
     tone:'fee',
    },
   ],
  });
  resultHost.append(waterfallHost);

  // 1. Valuation summary: the backend's decomposition as figures, a breakdown chart, and the previous result beside it.
  const summary=el('div','storage-value-summary');
  const kpis=el('div','storage-extrinsic-kpis');
  const accented=new Set(['Total storage PV','Extrinsic option value']);
  for(const [label,value] of storageValueRows(view)){
   const c=el('div',accented.has(label)?'storage-extrinsic-kpi storage-extrinsic-kpi-accent':'storage-extrinsic-kpi');
   c.append(el('span','storage-extrinsic-kpi-label',label),el('strong','storage-extrinsic-kpi-value',value));
   kpis.append(c);
  }
  const breakdown=chartHost();
  summary.append(kpis,breakdown);
  resultHost.append(summary);
  renderStorageChart(breakdown,storageValueChart(view));
  if(previous){
   const compareBox=el('div','storage-extrinsic-block storage-extrinsic-compare');
   compareBox.append(el('h4','storage-extrinsic-subhead','Compared with the previous result'));
   const compareHost=el('div');
   compareBox.append(compareHost);
   renderRegularTable(compareHost,`storage-extrinsic-compare-${opts.tradeId}`,'storage-extrinsic-compare',
    ['Value',`${resultLabel(previous)} · ${previous.view.currency}`,`${resultLabel(shown)} · ${view.currency}`],
    valuationComparisonRows(previous.view,view),[1,2],()=>false);
   resultHost.append(compareBox);
  }

  // 2. Active volatility sources table.
  const volRows:string[][]=[];
  for(const src of view.volatilitySources){
   const modeLabel=volatilitySourceModeNames[src.sourceMode]??friendly(src.sourceMode);
   const displayCurve=curveLabel(src.curve);
   const surfaceLabel=src.productCode?friendly(src.productCode):'Direct curve';
   for(const m of src.monthlyVolatilities){
    volRows.push([
     displayCurve,
     modeLabel,
     surfaceLabel,
     m.month,
     m.volatility??'Missing',
     m.sourceKind?(volatilitySourceKindNames[m.sourceKind]??friendly(m.sourceKind)):'Unavailable',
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
    `storage-extrinsic-vols-${opts.tradeId}`,
    'storage-extrinsic-vols',
    ['Curve','Source mode','Option surface','Month','Annualized volatility','Origin'],
    volRows,
    [4],
    ()=>false,
    {keys:['curve','sourceMode','product','month','volatility','origin'],layout:volLayout,onLayout:v=>volLayout=v,pageSize:12},
   );
   resultDisposers.push(()=>volGrid.destroy());
   resultHost.append(volBox);
  }

  // 3. Greeks & Monthly Bucket Vega Ladder (when evaluated with includeGreeks: true).
  if(view.greeks){
   const g=view.greeks;
   const gBox=el('div','storage-extrinsic-block');
   gBox.append(
    el('h4','storage-extrinsic-subhead','Price sensitivities and monthly vega ladder'),
    el('p','field-help',`Computed by deterministic market repricing (price bump ${g.priceBumpSize} ${g.priceUnit}; volatility bump ${g.volatilityBumpSize} annualized).`),
   );
   if(g.curves.length){
    const cHost=el('div');
    gBox.append(cHost);
    let cLayout=emptyGridLayout();
    const cGrid=renderDataGrid(
     cHost,
     `storage-extrinsic-curve-greeks-${opts.tradeId}`,
     'storage-extrinsic-curve-greeks',
     ['Curve',`Price bump (${g.priceUnit})`,'Delta','Gamma',`Up P&L (${g.currency})`,`Down P&L (${g.currency})`],
     g.curves.map(c=>[curveLabel(c.curve),c.bumpSize,c.delta,c.gamma,c.upPnl,c.downPnl]),
     [1,2,3,4,5],
     ()=>false,
     {keys:['curve','bump','delta','gamma','up','down'],layout:cLayout,onLayout:v=>cLayout=v,pageSize:10},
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
     `storage-extrinsic-vega-ladder-${opts.tradeId}`,
     'storage-extrinsic-vega-ladder',
     ['Bucket','Curve','Volatility target','Vol bump','Vega',`Up P&L (${g.currency})`,`Down P&L (${g.currency})`],
     vegaRows,
     [3,4,5,6],
     ()=>false,
     {keys:['bucket','curve','target','bump','vega','up','down'],layout:vLayout,onLayout:v=>vLayout=v,pageSize:16},
    );
    resultDisposers.push(()=>vGrid.destroy());
   }
   const ladder=vegaLadderChart(g,curveLabel);
   const ladderHost=ladder?chartHost():null;
   if(ladderHost)gBox.append(ladderHost);
   if(g.refusals?.length){
    const rHost=el('div');
    gBox.append(el('p','field-help storage-extrinsic-refusal','Some sensitivity bumps were refused by the market boundary:'),rHost);
    let rLayout=emptyGridLayout();
    const rGrid=renderDataGrid(
     rHost,
     `storage-extrinsic-greek-refusals-${opts.tradeId}`,
     'storage-extrinsic-greek-refusals',
     ['Target','Sensitivity','Reason'],
     g.refusals.map(r=>[formatRefusalTarget(r.target,curveLabel),friendly(r.kind),publicText(r.message)]),
     [],
     ()=>false,
     {keys:['target','kind','reason'],layout:rLayout,onLayout:v=>rLayout=v,pageSize:10},
    );
    resultDisposers.push(()=>rGrid.destroy());
   }
   resultHost.append(gBox);
   if(ladder&&ladderHost)renderStorageChart(ladderHost,ladder);
  }

  // 4. CSO Replicating Basket (for Rolling Intrinsic + CSO).
  if(view.csoBasket.length){
   const csoBox=el('div','storage-extrinsic-block');
   csoBox.append(el('h4','storage-extrinsic-subhead','Calendar spread option replicating basket'));
   const csoChart=chartHost();
   csoBox.append(csoChart);
   const csoHost=el('div');
   csoBox.append(csoHost);
   let csoLayout=emptyGridLayout();
   const csoGrid=renderDataGrid(
    csoHost,
    `storage-extrinsic-cso-${opts.tradeId}`,
    'storage-extrinsic-cso',
    ['Inject month','Withdraw month',`Allocated (${view.unit})`,'Inj. forward','Wdr. forward','Correlation','Years','Option unit','Intrinsic unit','Time value','Extrinsic PV'],
    view.csoBasket.map(leg=>[
     leg.injectionMonth,leg.withdrawalMonth,leg.allocatedQuantity,leg.injectionForward,leg.withdrawalForward,
     leg.correlation,leg.yearsToExpiry,leg.optionUnitValue,leg.intrinsicUnitValue,leg.timeUnitValue,leg.extrinsicContribution,
    ]),
    [2,3,4,5,6,7,8,9,10],
    ()=>false,
    {keys:['injM','wdrM','qty','injF','wdrF','rho','t','opt','intr','tv','ext'],layout:csoLayout,onLayout:v=>csoLayout=v,pageSize:15},
   );
   resultDisposers.push(()=>csoGrid.destroy());
   resultHost.append(csoBox);
   renderStorageChart(csoChart,csoBasketChart(view));
  }

  // 5. Expected daily inventory & flow profile chart + table.
  if(view.expectedDays.length){
   const pathBox=el('div','storage-extrinsic-block');
   pathBox.append(el('h4','storage-extrinsic-subhead','Expected inventory and daily flow profile'),
    el('p','field-help',opts.planPath
     ?'Expected closing inventory under the model, drawn against the recorded plan in force, inside the contracted range and its ratchet bands.'
     :'Expected closing inventory under the model inside the contracted range and its ratchet bands. No plan is in force to compare with.'));
   const inventoryHost=chartHost(),flowHost=chartHost();
   pathBox.append(inventoryHost,flowHost);
   const chartWrap=el('div','thermal-dispatch-chart storage-extrinsic-chart');
   const hudHost=el('div','extrinsic-hud-host');
   const pathChart=el('div');
   chartWrap.append(hudHost,pathChart);
   const inspection=el('details','storage-day-inspection');
   inspection.append(el('summary',undefined,'Inspect daily inventory, flows, forward prices and volatility'),chartWrap);
   pathBox.append(inspection);
   drawPath(pathChart,{
    ...opts.drawing,
    interactive:false,
    title:'Expected inventory and daily flows',
    steps:view.expectedDays.map(d=>({label:d.gasDay,opening:d.opening,closing:d.closing,injection:d.injection,withdrawal:d.withdrawal,band:null})),
   });
   const pathSvg=pathChart.querySelector('svg');
   if(pathSvg&&view.expectedDays.length){
    const W=640,left=64,right=92,top=30,flowBottom=296;
    const step=(W-left-right)/view.expectedDays.length;
    const hudData:CrosshairDatum[]=view.expectedDays.map((d,i)=>({
     index:i,
     xCenter:left+(i+0.5)*step,
     xLeft:left+i*step,
     width:step,
     title:`Gas day ${d.gasDay}`,
     metrics:[
      {label:'Inventory (open → close)',value:`${d.opening} → ${d.closing} ${view.unit}`,tone:'soc'},
      {label:'Expected injection',value:`${d.injection} ${view.unit}`,tone:'charge'},
      {label:'Expected withdrawal',value:`${d.withdrawal} ${view.unit}`,tone:'discharge'},
      {label:'Inj. / Wdr. fwd',value:`${d.forwardInjectionPrice} / ${d.forwardWithdrawalPrice}`},
      {label:'Inj. / Wdr. vol',value:`${d.injectionVolatility} / ${d.withdrawalVolatility}`},
     ],
    }));
    attachSvgCrosshair(pathSvg,hudHost,{
     plotTop:top,
     plotBottom:flowBottom,
     emptyHint:'Hover, focus or click any gas day on the trajectory chart to inspect expected inventory, flows, forward prices and volatility',
     data:hudData,
    });
   }
   const tableHost=el('div');
   pathBox.append(tableHost);
   let dayLayout=emptyGridLayout();
   const dayGrid=renderDataGrid(
    tableHost,
    `storage-extrinsic-days-${opts.tradeId}`,
    'storage-extrinsic-days',
    ['Gas day',`Exp. opening (${view.unit})`,`Exp. injection (${view.unit})`,`Exp. withdrawal (${view.unit})`,`Exp. closing (${view.unit})`,'Inj. forward','Wdr. forward','Inj. vol','Wdr. vol'],
    view.expectedDays.map(d=>[d.gasDay,d.opening,d.injection,d.withdrawal,d.closing,d.forwardInjectionPrice,d.forwardWithdrawalPrice,d.injectionVolatility,d.withdrawalVolatility]),
    [1,2,3,4,5,6,7,8],
    ()=>false,
    {keys:['day','open','inj','wdr','close','injF','wdrF','injV','wdrV'],layout:dayLayout,onLayout:v=>dayLayout=v,pageSize:31},
   );
   resultDisposers.push(()=>dayGrid.destroy());
   resultHost.append(pathBox);
   renderInventoryComparison(inventoryHost,{
    title:opts.planPath?'Expected inventory against the plan in force':'Expected inventory',
    unit:view.unit,minimum:opts.drawing.minimum,maximum:opts.drawing.maximum,bands:opts.bands,
    series:[...(opts.planPath?[{name:'Plan in force',style:'solid' as const,days:opts.planPath}]:[]),{name:'Expected under the model',style:'dashed' as const,days:view.expectedDays}],
   });
   renderStorageChart(flowHost,expectedFlowChart(view));
  }

  // 6. Collapsible Audit & technical details (verbatim UUIDs, exact rationals, numerical policy, work counters).
  const audit=el('details','storage-extrinsic-audit');
  audit.append(el('summary',undefined,'Audit & technical details'));
  const dl=el('dl','storage-extrinsic-dl');
  const row=(k:string,v:string,raw=false)=>{
   const dt=document.createElement('dt');dt.textContent=k;
   const dd=document.createElement('dd');dd.textContent=raw?v:publicText(v);
   dl.append(dt,dd);
  };
  const workParts=[
   `${view.work.gasDays} days`,
   `${view.work.inventoryLevels} inventory levels`,
   ...(view.work.maximumPriceNodes>0?[`${view.work.maximumPriceNodes} max price nodes`,...(view.work.priceSteps>0?[`${view.work.priceSteps} price steps`]:[])]:[]),
   ...(view.work.decisionStates>0?[`${view.work.decisionStates} decision states`]:[]),
   ...(view.work.paths>0?[`${view.work.paths} paths`]:[]),
   ...(view.work.csoPairsEvaluated>0?[`${view.work.csoPairsAllocated}/${view.work.csoPairsEvaluated} CSO pairs allocated`]:[]),
  ];
  row('Model identifier',view.model,true);
  row('Day-count basis',dayCountNames[view.dayCount]??friendly(view.dayCount));
  row('Numerical method',numericalPolicyNames[view.numericalPolicy]??friendly(view.numericalPolicy));
  row('Valuation measure',view.measureLabel);
  row('Exact total PV',view.totalPresentValueExact);
  row('Exact intrinsic PV',view.intrinsicPresentValueExact);
  row('Exact extrinsic PV',view.extrinsicValueExact);
  row('Solver work',workParts.join(' · '));
  row('Trade ID',view.tradeId,true);
  if(opts.activePolicy)row('Active policy ID',opts.activePolicy.policyId,true);
  audit.append(dl);
  resultHost.append(audit);
 };

 // Interactive model & parameter form (zero silent default when no policy is recorded!).
 const form=el('div','storage-extrinsic-form');
 const modelSelect=el('select');
 modelSelect.id='storage-extrinsic-model';
 modelSelect.append(new Option('Choose…',''));
 const modelList=opts.models.length
  ? opts.models.map(m=>m.model)
  : ['gas_storage_1f_trinomial_dp_v1','gas_storage_2f_lsmc_v1','gas_storage_rolling_intrinsic_cso_v1','gas_storage_plan_v1'];
 for(const code of modelList)modelSelect.append(new Option(storageModelLabel(code),code));
 const modelLabel=el('label',undefined,'Valuation model');
 modelLabel.htmlFor=modelSelect.id;
 const modelRow=el('div','option-row');
 modelRow.append(modelLabel,modelSelect);
 form.append(modelRow);

 // Parameter inputs.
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

 const stepField=makeField('storage-extrinsic-step',`Inventory step · ${opts.unit}`);
 const alphaField=makeField('storage-extrinsic-alpha','Mean reversion rate (per year)');
 const shortWeightField=makeField('storage-extrinsic-short-weight','Short-factor weight');
 const longWeightField=makeField('storage-extrinsic-long-weight','Long-factor weight');
 const shortLongCorrField=makeField('storage-extrinsic-sl-corr','Short/long correlation (−1 to 1)');
 const pathCountField=makeField('storage-extrinsic-paths','Antithetic path count (even, 64–16,384)','numeric');
 const seedField=makeField('storage-extrinsic-seed','Deterministic seed','numeric');
 const basisSelect=makeSelect('storage-extrinsic-basis','Regression basis order',[['1','Linear (order 1)'],['2','Quadratic (order 2)']]);
 const spreadSelect=makeSelect('storage-extrinsic-spread','Spread option model',[
  ['kirk_lognormal_v1',spreadOptionModelNames.kirk_lognormal_v1],
  ['bachelier_normal_v1',spreadOptionModelNames.bachelier_normal_v1],
 ]);
 const corrPolicySelect=makeSelect('storage-extrinsic-corr-policy','Inter-month correlation policy',[
  ['exponential_decay_v1',correlationPolicyNames.exponential_decay_v1],
  ['explicit_matrix_v1',correlationPolicyNames.explicit_matrix_v1],
 ]);
 const decayField=makeField('storage-extrinsic-decay','Correlation decay rate (per year)');
 const basketSelect=makeSelect('storage-extrinsic-basket','Basket capacity pairing',[
  ['monthly_greedy_capacity_v1',basketPairingNames.monthly_greedy_capacity_v1],
 ]);
 const planNote=el('p','field-help','Reverts the contract back to deterministic plan-in-force valuation; takes no stochastic parameters.');

 const matrixBox=el('div','storage-extrinsic-matrix');
 const pairInputs:{firstMonth:string;secondMonth:string;inp:HTMLInputElement}[]=[];
 if(pairs.length===0){
  matrixBox.append(el('p','field-help','Single-month storage terms have no inter-month correlation pairs.'));
 }else{
  matrixBox.append(el('p','field-help','Supply every ordered delivery-month correlation (must form a positive semi-definite matrix):'));
  for(const [m1,m2] of pairs){
   const f=makeField(`storage-extrinsic-pair-${m1}-${m2}`,`${m1} vs ${m2}`);
   matrixBox.append(f.wrap);
   pairInputs.push({firstMonth:m1,secondMonth:m2,inp:f.inp});
  }
 }

 const paramsGrid=el('div','storage-extrinsic-params');
 paramsGrid.append(
  planNote,
  stepField.wrap,
  alphaField.wrap,
  shortWeightField.wrap,
  longWeightField.wrap,
  shortLongCorrField.wrap,
  pathCountField.wrap,
  seedField.wrap,
  basisSelect.wrap,
  spreadSelect.wrap,
  corrPolicySelect.wrap,
  decayField.wrap,
  matrixBox,
  basketSelect.wrap,
 );
 form.append(paramsGrid);

 const reasonRow=el('div','option-row');
 const reasonInput=el('input');
 reasonInput.id='storage-extrinsic-reason';
 const reasonLabel=el('label',undefined,'Policy reason');
 reasonLabel.htmlFor=reasonInput.id;
 reasonRow.append(reasonLabel,reasonInput);

 const actions=el('div','storage-extrinsic-actions');
 const evaluateBtn=el('button','secondary','Value extrinsic');
 evaluateBtn.type='button';
 evaluateBtn.id='storage-extrinsic-evaluate';
 const recordBtn=el('button',undefined,'Record valuation policy');
 recordBtn.type='button';
 recordBtn.id='storage-extrinsic-record';
 const statusLine=el('p','field-help');
 statusLine.id='storage-extrinsic-status';
 statusLine.setAttribute('role','status');
 actions.append(evaluateBtn);
 if(opts.workingContext!==null){
  form.append(reasonRow);
  actions.append(recordBtn);
 }else{
  form.append(el('p','field-help','Record or change valuation policies from the Blotter in the main working window.'));
 }
 form.append(actions,statusLine);
 root.append(form,compareHost,resultHost);

 // Policy revision history section.
 const historyBox=el('div','storage-extrinsic-block');
 historyBox.append(el('h4','storage-extrinsic-subhead','Valuation policy history'));
 const historyContent=el('div','storage-extrinsic-history');
 historyContent.id='storage-extrinsic-history';
 historyBox.append(historyContent);
 root.append(historyBox);

 const applyPolicyFields=(model:string,p:Record<string,unknown>|null)=>{
  modelSelect.value=model;
  const str=(k:string)=>!p||p[k]===undefined||p[k]===null?'':String(p[k]);
  stepField.inp.value=str('inventoryStep');
  alphaField.inp.value=str('meanReversionRate');
  shortWeightField.inp.value=str('shortFactorWeight');
  longWeightField.inp.value=str('longFactorWeight');
  shortLongCorrField.inp.value=str('shortLongCorrelation');
  pathCountField.inp.value=str('pathCount');
  seedField.inp.value=str('seed');
  basisSelect.sel.value=str('basisOrder');
  spreadSelect.sel.value=str('spreadOptionModel');
  corrPolicySelect.sel.value=str('correlationPolicy');
  decayField.inp.value=str('correlationDecayRate');
  basketSelect.sel.value=str('basketPairingPolicy');
  const existingPairs=p&&Array.isArray(p.pairCorrelations)?p.pairCorrelations as {firstMonth:string;secondMonth:string;correlation:string}[]:[];
  const byPair=new Map(existingPairs.map(e=>[`${e.firstMonth}|${e.secondMonth}`,String(e.correlation)]));
  for(const pi of pairInputs)pi.inp.value=byPair.get(`${pi.firstMonth}|${pi.secondMonth}`)??'';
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
  const is1f=m==='gas_storage_1f_trinomial_dp_v1';
  const is2f=m==='gas_storage_2f_lsmc_v1';
  const isCso=m==='gas_storage_rolling_intrinsic_cso_v1';
  const isPlan=m==='gas_storage_plan_v1';
  planNote.hidden=!isPlan;
  stepField.wrap.hidden=!(is1f||is2f||isCso);
  alphaField.wrap.hidden=!(is1f||is2f);
  shortWeightField.wrap.hidden=!is2f;
  longWeightField.wrap.hidden=!is2f;
  shortLongCorrField.wrap.hidden=!is2f;
  pathCountField.wrap.hidden=!is2f;
  seedField.wrap.hidden=!is2f;
  basisSelect.wrap.hidden=!is2f;
  spreadSelect.wrap.hidden=!isCso;
  corrPolicySelect.wrap.hidden=!isCso;
  decayField.wrap.hidden=!(isCso&&corrPolicySelect.sel.value==='exponential_decay_v1');
  matrixBox.hidden=!(isCso&&corrPolicySelect.sel.value==='explicit_matrix_v1');
  basketSelect.wrap.hidden=!isCso;

  const isBusy=state.busy||state.evaluating;
  const locked=isBusy||!!state.pending.command;
  modelSelect.disabled=locked;
  stepField.inp.disabled=alphaField.inp.disabled=shortWeightField.inp.disabled=longWeightField.inp.disabled=locked;
  shortLongCorrField.inp.disabled=pathCountField.inp.disabled=seedField.inp.disabled=basisSelect.sel.disabled=locked;
  spreadSelect.sel.disabled=corrPolicySelect.sel.disabled=decayField.inp.disabled=basketSelect.sel.disabled=locked;
  for(const pi of pairInputs)pi.inp.disabled=locked;
  reasonInput.disabled=locked;
  evaluateBtn.disabled=locked||!(is1f||is2f||isCso);
  recordBtn.disabled=isBusy||(!m&&!state.pending.command);
  recordBtn.textContent=state.pending.command?'Retry original policy change':'Record valuation policy';
  opts.onBusyChange?.(isBusy,!!state.pending.command);
 };
 state.syncMounted=updateVisibility;

 modelSelect.addEventListener('change',()=>{statusLine.textContent='';updateVisibility();});
 corrPolicySelect.sel.addEventListener('change',()=>{statusLine.textContent='';updateVisibility();});

 const collectPayload=()=>buildPolicyPayload(modelSelect.value,{
  step:stepField.inp.value,
  alpha:alphaField.inp.value,
  shortWeight:shortWeightField.inp.value,
  longWeight:longWeightField.inp.value,
  shortLongCorr:shortLongCorrField.inp.value,
  pathCount:pathCountField.inp.value,
  seed:seedField.inp.value,
  basisOrder:basisSelect.sel.value,
  spreadModel:spreadSelect.sel.value,
  corrPolicy:corrPolicySelect.sel.value,
  decayRate:decayField.inp.value,
  basketPolicy:basketSelect.sel.value,
  pairCorrelations:pairInputs.map(p=>({firstMonth:p.firstMonth,secondMonth:p.secondMonth,correlation:p.inp.value})),
 });

 evaluateBtn.onclick=()=>void(async()=>{
  if(state.busy||state.evaluating||state.pending.command)return;
  const built=collectPayload();
  if(!built.ok){statusLine.textContent=built.message;return;}
  if(built.model==='gas_storage_plan_v1'){statusLine.textContent='Choose one of the stochastic models to evaluate extrinsic value.';return;}
  state.evaluating=true;statusLine.textContent='Evaluating stochastic model and Greeks…';updateVisibility();
  try{
   const result=await opts.api<ExtrinsicValuationView>('gas-storage/extrinsic',{
    context:opts.readContext,
    tradeId:opts.tradeId,
    model:built.model,
    parameters:built.parameters,
    includeGreeks:true,
   },abort.signal);
   if(!alive)return;
   statusLine.textContent='';
   renderResult(result,true,true,summarizeStorageParameters(built.model,built.parameters));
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
   state.pending.begin('gas-storage/valuation-policy',{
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
   const receipt=await opts.api<{operationId:string;tradeId:string;revision:number}>('gas-storage/valuation-policy',{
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

 // Initial render of active valuation detail (if active policy is extrinsic and priced).
 if(opts.activeValuation)renderResult(opts.activeValuation,false);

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
   storageModelLabel(r.model),
   displayInstant(r.effectiveAt,currentZone),
   r.reason,
  ]);
  const grid=renderDataGrid(
   tableHost,
   `storage-extrinsic-history-${opts.tradeId}`,
   'storage-extrinsic-history',
   ['Revision','Valuation model','Effective','Reason'],
   rows,
   [0],
   ()=>false,
   {
    keys:['rev','model','effective','reason'],
    rowKeys:loadedRevisions.map(r=>r.policyId),
    layout:histLayout,
    onLayout:v=>histLayout=v,
    pageSize:10,
    cells:(idx,col)=>col===2?userTime(loadedRevisions[idx].effectiveAt,currentZone):null,
   },
  );
  historyDisposers.push(()=>grid.destroy());
  if(hasMoreHistory){
   const moreBtn=el('button','secondary','Load more revisions');
   moreBtn.type='button';
   moreBtn.id='storage-extrinsic-history-more';
   moreBtn.disabled=historyLoading;
   moreBtn.onclick=()=>void loadHistoryPage(loadedRevisions.length);
   historyContent.append(moreBtn);
  }
 };

 const loadHistoryPage=async(offset:number)=>{
  if(historyLoading)return;
  historyLoading=true;
  const moreBtn=historyContent.querySelector<HTMLButtonElement>('#storage-extrinsic-history-more');
  if(moreBtn)moreBtn.disabled=true;
  try{
   const hist=await opts.api<PolicyHistoryResponse>('gas-storage/valuation-policy/history',{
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
