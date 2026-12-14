import {emptyGridLayout,renderDataGrid} from './data-grid.js';
import {curveName,displayInstant,friendly,publicText} from './market-view.js';
import {PendingCommand} from './pending-command.js';
import {
 buildThermalPolicyPayload,
 thermalCurveRoleNames,
 thermalDayCountNames,
 thermalFuelBasisNames,
 thermalModelLabel,
 thermalNumericalPolicyNames,
 thermalVolatilitySourceKindNames,
 thermalVolatilitySourceModeNames,
 type ThermalActiveValuationPolicy,
 type ThermalExtrinsicExpectedInterval,
 type ThermalExtrinsicModelDescriptor,
 type ThermalExtrinsicValuationView,
} from './thermal-toll-extrinsic-model.js';
import {userTime,userZone} from './user-time-display.js';
import {valuationReason,type ValuationReason} from './valuation-status.js';

export {thermalModelLabel};
export type {ThermalActiveValuationPolicy,ThermalExtrinsicModelDescriptor,ThermalExtrinsicValuationView};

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

export type ThermalExtrinsicCommandState={
 readonly pending:PendingCommand;
 busy:boolean;
 evaluating:boolean;
 confirmed:boolean;
 syncMounted?:()=>void;
};

export function createThermalExtrinsicCommandState():ThermalExtrinsicCommandState{
 return {
  pending:new PendingCommand(code=>!!code&&!code.endsWith('_outcome_unknown')&&(
   code.startsWith('thermal_toll_')||code.startsWith('operating_')||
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

function svgEl<K extends keyof SVGElementTagNameMap>(tag:K,attrs:Record<string,string|number>={}){
 const node=document.createElementNS('http://www.w3.org/2000/svg',tag);
 for(const [k,v] of Object.entries(attrs))node.setAttribute(k,String(v));
 return node;
}

const curveLabel=(code:string)=>{try{return curveName(code);}catch{return friendly(code);}};
const reasonText=(error:unknown)=>error instanceof Error?error.message:String(error);

function drawDispatchChart(host:HTMLElement,intervals:readonly ThermalExtrinsicExpectedInterval[]):void{
 host.replaceChildren();
 if(!intervals.length)return;
 const w=720,h=210,padL=52,padR=48,padT=20,padB=34;
 const plotW=w-padL-padR,plotH=h-padT-padB;
 const outputs=intervals.map(r=>Math.max(0,Number(r.expectedOutputMw)||0));
 const avails=intervals.map(r=>Math.max(0,Number(r.availableMw)||0));
 const probs=intervals.map(r=>Math.max(0,Math.min(1,Number(r.expectedOnlineProbability)||0)));
 const maxMw=Math.max(1,...outputs,...avails);
 const svg=svgEl('svg',{class:'thermal-dispatch-svg',viewBox:`0 0 ${w} ${h}`,role:'img','aria-label':'Expected hourly dispatch output and online probability'});

 // Horizontal gridlines and dual Y-axis ticks (MW left, Online % right).
 for(let step=0;step<=4;step++){
  const frac=step/4;
  const y=padT+plotH*(1-frac);
  svg.append(svgEl('line',{x1:padL,y1:y.toFixed(1),x2:w-padR,y2:y.toFixed(1),class:'thermal-dispatch-grid'}));
  const leftTick=svgEl('text',{x:padL-6,y:(y+3.5).toFixed(1),'text-anchor':'end',class:'thermal-dispatch-axis'});
  leftTick.textContent=`${Math.round(maxMw*frac)}`;
  const rightTick=svgEl('text',{x:w-padR+6,y:(y+3.5).toFixed(1),'text-anchor':'start',class:'thermal-dispatch-axis'});
  rightTick.textContent=`${Math.round(100*frac)}%`;
  svg.append(leftTick,rightTick);
 }

 const n=intervals.length;
 const slotW=plotW/n;
 const barW=Math.max(2,Math.min(22,slotW*0.66));

 // Expected output MW bars.
 for(let i=0;i<n;i++){
  const x=padL+i*slotW+(slotW-barW)/2;
  const barH=(outputs[i]/maxMw)*plotH;
  const y=padT+plotH-barH;
  const rect=svgEl('rect',{x:x.toFixed(1),y:y.toFixed(1),width:barW.toFixed(1),height:Math.max(0.5,barH).toFixed(1),rx:1.5,class:'thermal-dispatch-bar'});
  const tip=svgEl('title');
  tip.textContent=`${intervals[i].operatingDate} H${String(intervals[i].hourBeginning).padStart(2,'0')}:${String(intervals[i].minute).padStart(2,'0')} · Exp. ${intervals[i].expectedOutputMw} MW / Avail. ${intervals[i].availableMw} MW · Online ${(probs[i]*100).toFixed(1)}%`;
  rect.append(tip);
  svg.append(rect);
 }

 // Available capacity dashed step line.
 const availPts:string[]=[];
 const probPts:string[]=[];
 for(let i=0;i<n;i++){
  const cx=padL+(i+0.5)*slotW;
  const ay=padT+plotH-(avails[i]/maxMw)*plotH;
  const py=padT+plotH-probs[i]*plotH;
  availPts.push(`${cx.toFixed(1)},${ay.toFixed(1)}`);
  probPts.push(`${cx.toFixed(1)},${py.toFixed(1)}`);
 }
 if(availPts.length>1){
  svg.append(svgEl('polyline',{points:availPts.join(' '),class:'thermal-dispatch-avail'}));
  svg.append(svgEl('polyline',{points:probPts.join(' '),class:'thermal-dispatch-prob'}));
 }

 // Sparse X-axis interval labels.
 const stepX=Math.max(1,Math.ceil(n/8));
 for(let i=0;i<n;i+=stepX){
  const cx=padL+(i+0.5)*slotW;
  const lbl=svgEl('text',{x:cx.toFixed(1),y:h-10,'text-anchor':'middle',class:'thermal-dispatch-axis'});
  lbl.textContent=`H${String(intervals[i].hourBeginning).padStart(2,'0')}`;
  svg.append(lbl);
 }

 // Axis titles.
 const mwTitle=svgEl('text',{x:padL,y:12,class:'thermal-dispatch-axis-title'});
 mwTitle.textContent='MW';
 const pctTitle=svgEl('text',{x:w-padR,y:12,'text-anchor':'end',class:'thermal-dispatch-axis-title'});
 pctTitle.textContent='Online %';
 svg.append(mwTitle,pctTitle);

 const legend=el('div','thermal-dispatch-legend');
 const item=(cls:string,text:string)=>{
  const span=el('span','thermal-dispatch-legend-item');
  span.append(el('i',cls),document.createTextNode(text));
  return span;
 };
 legend.append(
  item('thermal-legend-bar','Expected output (MW)'),
  item('thermal-legend-avail','Available capacity (MW)'),
  item('thermal-legend-prob','Online probability (%)'),
 );
 host.append(svg,legend);
}

export type MountThermalExtrinsicOptions={
 api:Api;
 readContext:Record<string,unknown>;
 workingContext:Record<string,unknown>|null;
 tradeId:string;
 zone:string;
 activePolicy:ThermalActiveValuationPolicy|null;
 activeValuation:ThermalExtrinsicValuationView|null;
 activeRefusal:ValuationReason|null;
 models:readonly ThermalExtrinsicModelDescriptor[];
 onRecorded:()=>void;
 commandState?:ThermalExtrinsicCommandState;
 onBusyChange?:(busy:boolean,pending:boolean)=>void;
};

/**
 * Interactive stochastic extrinsic valuation and valuation-policy governance panel
 * for a booked thermal power tolling right (D577). Presentation only: every valuation,
 * Greek, expected dispatch profile, refusal and persistence transition comes from the backend.
 */
export function mountThermalTollExtrinsic(host:HTMLElement,opts:MountThermalExtrinsicOptions):()=>void{
 const state=opts.commandState??createThermalExtrinsicCommandState();
 const root=el('section','storage-extrinsic-panel thermal-extrinsic-panel');
 root.id='thermal-toll-extrinsic-panel';
 root.dataset.userTimeEvidence='';
 const zoneMarker=userZone(opts.zone);
 zoneMarker.hidden=true;
 let currentZone=opts.zone;
 root.append(zoneMarker,el('h3','option-section-title','Extrinsic valuation and stochastic models'));

 const activeBox=el('div','storage-extrinsic-active');
 const activeLine=el('p','field-help');
 if(opts.activePolicy){
  activeLine.append(
   document.createTextNode(`${thermalModelLabel(opts.activePolicy.model)} · Revision ${opts.activePolicy.revision} · Effective `),
   userTime(opts.activePolicy.effectiveAt,currentZone),
  );
 }else{
  activeLine.textContent='Active valuation policy: Supplied dispatch plan (no stochastic policy recorded).';
 }
 activeBox.append(activeLine);
 if(opts.activeRefusal){
  activeBox.append(el('p','field-help storage-extrinsic-refusal',`Extrinsic valuation unavailable: ${valuationReason(opts.activeRefusal,'operating_right')}`));
 }
 root.append(activeBox);

 const disposers:(()=>void)[]=[];
 const clearDisposers=(list:(()=>void)[])=>{while(list.length)list.pop()!();};
 const resultDisposers:(()=>void)[]=[];
 const historyDisposers:(()=>void)[]=[];
 let lastView:ThermalExtrinsicValuationView|null=null;
 let lastIsPreview=false;

 const resultHost=el('div','storage-extrinsic-results');
 const renderResult=(view:ThermalExtrinsicValuationView,isPreview:boolean)=>{
  lastView=view;
  lastIsPreview=isPreview;
  clearDisposers(resultDisposers);
  resultHost.replaceChildren();
  resultHost.append(
   el('p','field-help storage-extrinsic-banner',
    `${isPreview?'Interactive evaluation (not yet recorded)':'Active recorded valuation'} · ${thermalModelLabel(view.model)}`),
  );

  // 1. Value decomposition and expected dispatch summary cards.
  const kpis=el('div','storage-extrinsic-kpis');
  const card=(label:string,value:string,accent?:boolean)=>{
   const c=el('div',accent?'storage-extrinsic-kpi storage-extrinsic-kpi-accent':'storage-extrinsic-kpi');
   c.append(el('span','storage-extrinsic-kpi-label',label),el('strong','storage-extrinsic-kpi-value',value));
   return c;
  };
  kpis.append(
   card('Total thermal toll PV',`${view.totalPresentValue} ${view.currency}`,true),
   card('Intrinsic optimal PV',`${view.intrinsicPresentValue} ${view.currency}`),
   card('Extrinsic option value',`${view.extrinsicValue} ${view.currency}`,true),
   card('Supplied plan PV',`${view.suppliedPlanPresentValue} ${view.currency}`),
   card('Horizon access fee PV',`${view.accessFeePresentValue} ${view.currency}`),
   card('Expected generation',`${view.expectedTotalEnergyMwh} MWh`),
   card('Expected fuel burn',view.expectedTotalFuel),
   card('Expected starts',view.expectedTotalStarts),
  );
  resultHost.append(kpis);

  // 2. Active volatility and cross-curve correlation sources.
  const volRows:string[][]=[];
  for(const src of view.volatilitySources){
   const modeLabel=thermalVolatilitySourceModeNames[src.sourceMode]??friendly(src.sourceMode);
   const displayCurve=curveLabel(src.curve);
   const surfaceLabel=src.productCode?friendly(src.productCode):'Direct curve';
   for(const m of src.monthlyVolatilities){
    volRows.push([
     displayCurve,
     modeLabel,
     surfaceLabel,
     m.month,
     m.volatility??'Missing',
     m.sourceKind?(thermalVolatilitySourceKindNames[m.sourceKind]??friendly(m.sourceKind)):'Unavailable',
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
    `thermal-toll-extrinsic-vols-${opts.tradeId}`,
    'thermal-toll-extrinsic-vols',
    ['Curve','Source mode','Option surface','Month','Annualized volatility','Origin'],
    volRows,
    [4],
    ()=>false,
    {keys:['curve','sourceMode','product','month','volatility','origin'],layout:volLayout,onLayout:v=>volLayout=v,pageSize:12},
   );
   resultDisposers.push(()=>volGrid.destroy());
   resultHost.append(volBox);
  }

  if(view.correlationSources.length){
   const corrBox=el('div','storage-extrinsic-block');
   corrBox.append(el('h4','storage-extrinsic-subhead','Power–fuel correlation marks'));
   const corrHost=el('div');
   corrBox.append(corrHost);
   let corrLayout=emptyGridLayout();
   const corrGrid=renderDataGrid(
    corrHost,
    `thermal-toll-extrinsic-corrs-${opts.tradeId}`,
    'thermal-toll-extrinsic-corrs',
    ['Curve pair','Month','Correlation'],
    view.correlationSources.map(c=>[`${curveLabel(c.firstCurve)} / ${curveLabel(c.secondCurve)}`,c.month,c.correlation??'Missing']),
    [2],
    ()=>false,
    {keys:['pair','month','correlation'],layout:corrLayout,onLayout:v=>corrLayout=v,pageSize:12},
   );
   resultDisposers.push(()=>corrGrid.destroy());
   resultHost.append(corrBox);
  }

  // 3. Power & Fuel Curve Greeks and Monthly Bucket Vega Ladder.
  if(view.greeks){
   const g=view.greeks;
   const gBox=el('div','storage-extrinsic-block');
   gBox.append(
    el('h4','storage-extrinsic-subhead','Power and fuel price sensitivities and monthly vega ladder'),
    el('p','field-help',
     `Computed by deterministic market repricing (power bump ${g.powerBumpSize} ${g.powerUnit}; fuel bump ${g.fuelBumpSize} ${g.fuelUnit}; volatility bump ${g.volatilityBumpSize} annualized).`),
   );
   if(g.curves.length){
    const cHost=el('div');
    gBox.append(cHost);
    let cLayout=emptyGridLayout();
    const cGrid=renderDataGrid(
     cHost,
     `thermal-toll-extrinsic-curve-greeks-${opts.tradeId}`,
     'thermal-toll-extrinsic-curve-greeks',
     ['Leg','Curve','Price unit','Price bump','Delta','Gamma',`Up P&L (${g.currency})`,`Down P&L (${g.currency})`],
     g.curves.map(c=>[thermalCurveRoleNames[c.role]??friendly(c.role),curveLabel(c.curve),c.priceUnit,c.bumpSize,c.delta,c.gamma,c.upPnl,c.downPnl]),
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
     `thermal-toll-extrinsic-vega-ladder-${opts.tradeId}`,
     'thermal-toll-extrinsic-vega-ladder',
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
     `thermal-toll-extrinsic-greek-refusals-${opts.tradeId}`,
     'thermal-toll-extrinsic-greek-refusals',
     ['Target','Sensitivity','Reason'],
     g.refusals.map(r=>[curveLabel(r.target),friendly(r.kind),publicText(r.message)]),
     [],
     ()=>false,
     {keys:['target','kind','reason'],layout:rLayout,onLayout:v=>rLayout=v,pageSize:10},
    );
    resultDisposers.push(()=>rGrid.destroy());
   }
   resultHost.append(gBox);
  }

  // 4. Expected hourly dispatch & commitment profile chart + paged table.
  if(view.expectedIntervals.length){
   const dispBox=el('div','storage-extrinsic-block');
   dispBox.append(el('h4','storage-extrinsic-subhead','Expected hourly dispatch and commitment profile'));
   const chartHost=el('div','thermal-dispatch-chart');
   dispBox.append(chartHost);
   drawDispatchChart(chartHost,view.expectedIntervals);
   const tableHost=el('div');
   dispBox.append(tableHost);
   let intLayout=emptyGridLayout();
   const intGrid=renderDataGrid(
    tableHost,
    `thermal-toll-extrinsic-intervals-${opts.tradeId}`,
    'thermal-toll-extrinsic-intervals',
    ['Interval start','Operating date','Avail. (MW)','Exp. output (MW)','Exp. energy (MWh)','Exp. fuel','Online prob.','Start prob.','Power fwd','Fuel fwd','Spark spread','Power vol','Fuel vol','Corr.'],
    view.expectedIntervals.map(r=>[
     displayInstant(r.start,currentZone),r.operatingDate,r.availableMw,r.expectedOutputMw,r.expectedEnergyMwh,r.expectedFuel,
     r.expectedOnlineProbability,r.expectedStartProbability,r.forwardPowerPrice,r.forwardFuelPrice,r.forwardSparkSpread,
     r.powerVolatility,r.fuelVolatility,r.powerFuelCorrelation,
    ]),
    [2,3,4,5,6,7,8,9,10,11,12,13],
    ()=>false,
    {
     keys:['start','day','avail','out','energy','fuel','online','startP','pFwd','fFwd','spark','pVol','fVol','rho'],
     layout:intLayout,
     onLayout:v=>intLayout=v,
     pageSize:24,
     cells:(idx,col)=>col===0?userTime(view.expectedIntervals[idx].start,currentZone):null,
    },
   );
   resultDisposers.push(()=>intGrid.destroy());
   resultHost.append(dispBox);
  }

  // 5. Collapsible Audit & technical details (verbatim UUIDs, exact rationals, solver work).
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
   `${view.work.dispatchLevels} dispatch levels`,
   `${view.work.peakPhysicalStates} peak states`,
   ...(view.work.latticeEpochs>0?[`${view.work.latticeEpochs} price epochs`]:[]),
   ...(view.work.maxMarketNodesPerEpoch>0?[`${view.work.maxMarketNodesPerEpoch} max market nodes`]:[]),
   ...(view.work.totalEvaluatedStates>0?[`${view.work.totalEvaluatedStates} evaluated states`]:[]),
   ...(view.work.pathCount>0?[`${view.work.pathCount} paths (order ${view.work.basisOrder})`]:[]),
  ];
  row('Model identifier',view.model,true);
  row('Day-count basis',thermalDayCountNames[view.dayCount]??friendly(view.dayCount));
  row('Numerical method',thermalNumericalPolicyNames[view.numericalPolicy]??friendly(view.numericalPolicy));
  row('Valuation measure',view.measureLabel);
  row('Fuel basis',thermalFuelBasisNames[view.fuelQuantityBasis]??friendly(view.fuelQuantityBasis));
  row('Heat rate',view.heatRate);
  row('Variable O&M',`${view.variableCostPerMwh} ${view.powerUnit}`);
  row('Exact total PV',view.totalPresentValueExact);
  row('Exact intrinsic PV',view.intrinsicPresentValueExact);
  row('Exact extrinsic PV',view.extrinsicValueExact);
  row('Exact supplied-plan PV',view.suppliedPlanPresentValueExact);
  row('Operating PV (before access fee)',`${view.operatingPresentValue} ${view.currency}`);
  row('Intrinsic operating PV',`${view.intrinsicOperatingPresentValue} ${view.currency}`);
  row('Solver work',workParts.join(' · '));
  row('Trade ID',view.tradeId,true);
  if(opts.activePolicy)row('Active policy ID',opts.activePolicy.policyId,true);
  audit.append(dl);
  resultHost.append(audit);
 };

 // Interactive model & parameter form (zero silent default when no policy is recorded!).
 const form=el('div','storage-extrinsic-form');
 const modelSelect=el('select');
 modelSelect.id='thermal-toll-extrinsic-model';
 modelSelect.append(new Option('Choose…',''));
 const modelList=opts.models.length
  ? opts.models.map(m=>m.model)
  : ['thermal_toll_2f_lattice_dp_v1','thermal_toll_2f_lsmc_v1','thermal_toll_1f_spark_lattice_dp_v1','thermal_toll_supplied_plan_v1'];
 for(const code of modelList)modelSelect.append(new Option(thermalModelLabel(code),code));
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

 const powerAlphaField=makeField('thermal-toll-extrinsic-power-alpha','Power mean reversion rate (per year)');
 const fuelAlphaField=makeField('thermal-toll-extrinsic-fuel-alpha','Fuel mean reversion rate (per year)');
 const sparkAlphaField=makeField('thermal-toll-extrinsic-spark-alpha','Spark-spread mean reversion rate (per year)');
 const dispatchLevelsField=makeField('thermal-toll-extrinsic-levels','Discrete dispatch levels (2–9)','numeric');
 const pathCountField=makeField('thermal-toll-extrinsic-paths','Antithetic path count (even, 64–16,384)','numeric');
 const seedField=makeField('thermal-toll-extrinsic-seed','Deterministic seed','numeric');
 const basisSelect=makeSelect('thermal-toll-extrinsic-basis','Regression basis order',[['1','Linear (order 1)'],['2','Quadratic (order 2)']]);
 const planNote=el('p','field-help','Reverts the thermal toll back to static supplied-plan valuation; takes no stochastic parameters.');

 const paramsGrid=el('div','storage-extrinsic-params');
 paramsGrid.append(
  planNote,
  powerAlphaField.wrap,
  fuelAlphaField.wrap,
  sparkAlphaField.wrap,
  dispatchLevelsField.wrap,
  pathCountField.wrap,
  seedField.wrap,
  basisSelect.wrap,
 );
 form.append(paramsGrid);

 const reasonRow=el('div','option-row');
 const reasonInput=el('input');
 reasonInput.id='thermal-toll-extrinsic-reason';
 const reasonLabel=el('label',undefined,'Policy reason');
 reasonLabel.htmlFor=reasonInput.id;
 reasonRow.append(reasonLabel,reasonInput);

 const actions=el('div','storage-extrinsic-actions');
 const evaluateBtn=el('button','secondary','Value extrinsic');
 evaluateBtn.type='button';
 evaluateBtn.id='thermal-toll-extrinsic-evaluate';
 const recordBtn=el('button',undefined,'Record valuation policy');
 recordBtn.type='button';
 recordBtn.id='thermal-toll-extrinsic-record';
 const statusLine=el('p','field-help');
 statusLine.id='thermal-toll-extrinsic-status';
 statusLine.setAttribute('role','status');
 actions.append(evaluateBtn);
 if(opts.workingContext!==null){
  form.append(reasonRow);
  actions.append(recordBtn);
 }else{
  form.append(el('p','field-help','Record or change valuation policies from the Blotter in the main working window.'));
 }
 form.append(actions,statusLine);
 root.append(form,resultHost);

 // Policy revision history section.
 const historyBox=el('div','storage-extrinsic-block');
 historyBox.append(el('h4','storage-extrinsic-subhead','Valuation policy history'));
 const historyContent=el('div','storage-extrinsic-history');
 historyContent.id='thermal-toll-extrinsic-history';
 historyBox.append(historyContent);
 root.append(historyBox);

 const applyPolicyFields=(model:string,p:Record<string,unknown>|null)=>{
  modelSelect.value=model;
  const str=(k:string)=>!p||p[k]===undefined||p[k]===null?'':String(p[k]);
  powerAlphaField.inp.value=str('powerMeanReversionRate');
  fuelAlphaField.inp.value=str('fuelMeanReversionRate');
  sparkAlphaField.inp.value=str('meanReversionRate');
  dispatchLevelsField.inp.value=str('dispatchLevels');
  pathCountField.inp.value=str('pathCount');
  seedField.inp.value=str('seed');
  basisSelect.sel.value=str('basisOrder');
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
  const is2fDp=m==='thermal_toll_2f_lattice_dp_v1';
  const is2fLsmc=m==='thermal_toll_2f_lsmc_v1';
  const is1fSpark=m==='thermal_toll_1f_spark_lattice_dp_v1';
  const isPlan=m==='thermal_toll_supplied_plan_v1';
  planNote.hidden=!isPlan;
  powerAlphaField.wrap.hidden=!(is2fDp||is2fLsmc);
  fuelAlphaField.wrap.hidden=!(is2fDp||is2fLsmc);
  sparkAlphaField.wrap.hidden=!is1fSpark;
  dispatchLevelsField.wrap.hidden=!(is2fDp||is2fLsmc||is1fSpark);
  pathCountField.wrap.hidden=!is2fLsmc;
  seedField.wrap.hidden=!is2fLsmc;
  basisSelect.wrap.hidden=!is2fLsmc;

  const isBusy=state.busy||state.evaluating;
  const locked=isBusy||!!state.pending.command;
  modelSelect.disabled=locked;
  powerAlphaField.inp.disabled=fuelAlphaField.inp.disabled=sparkAlphaField.inp.disabled=dispatchLevelsField.inp.disabled=locked;
  pathCountField.inp.disabled=seedField.inp.disabled=basisSelect.sel.disabled=locked;
  reasonInput.disabled=locked;
  evaluateBtn.disabled=locked||!(is2fDp||is2fLsmc||is1fSpark);
  recordBtn.disabled=isBusy||(!m&&!state.pending.command);
  recordBtn.textContent=state.pending.command?'Retry original policy change':'Record valuation policy';
  opts.onBusyChange?.(isBusy,!!state.pending.command);
 };
 state.syncMounted=updateVisibility;

 modelSelect.addEventListener('change',()=>{statusLine.textContent='';updateVisibility();});

 const collectPayload=()=>buildThermalPolicyPayload(modelSelect.value,{
  powerAlpha:powerAlphaField.inp.value,
  fuelAlpha:fuelAlphaField.inp.value,
  sparkAlpha:sparkAlphaField.inp.value,
  dispatchLevels:dispatchLevelsField.inp.value,
  pathCount:pathCountField.inp.value,
  seed:seedField.inp.value,
  basisOrder:basisSelect.sel.value,
 });

 evaluateBtn.onclick=()=>void(async()=>{
  if(state.busy||state.evaluating||state.pending.command)return;
  const built=collectPayload();
  if(!built.ok){statusLine.textContent=built.message;return;}
  if(built.model==='thermal_toll_supplied_plan_v1'){statusLine.textContent='Choose one of the stochastic models to evaluate extrinsic value.';return;}
  state.evaluating=true;statusLine.textContent='Evaluating stochastic model and Greeks…';updateVisibility();
  try{
   const result=await opts.api<ThermalExtrinsicValuationView>('physical/power-trades/extrinsic',{
    context:opts.readContext,
    tradeId:opts.tradeId,
    model:built.model,
    parameters:built.parameters,
    includeGreeks:true,
   },abort.signal);
   if(!alive)return;
   statusLine.textContent='';
   renderResult(result,true);
  }catch(error){
   if(alive)statusLine.textContent=`Extrinsic valuation refused: ${reasonText(error)}`;
  }finally{
   state.evaluating=false;
   state.syncMounted?.();
  }
 })();

 recordBtn.onclick=()=>void(async()=>{
  if(state.busy||state.evaluating||opts.workingContext===null)return;
  if(!state.pending.command){
   const built=collectPayload();
   if(!built.ok){statusLine.textContent=built.message;return;}
   const why=reasonInput.value.trim();
   if(!why){statusLine.textContent='Enter the reason for recording this valuation policy.';return;}
   state.pending.begin('physical/power-trades/valuation-policy',{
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
   const receipt=await opts.api<{operationId:string;tradeId:string;revision:number}>('physical/power-trades/valuation-policy',{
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
   thermalModelLabel(r.model),
   displayInstant(r.effectiveAt,currentZone),
   r.reason,
  ]);
  const grid=renderDataGrid(
   tableHost,
   `thermal-toll-extrinsic-history-${opts.tradeId}`,
   'thermal-toll-extrinsic-history',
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
   moreBtn.id='thermal-toll-extrinsic-history-more';
   moreBtn.disabled=historyLoading;
   moreBtn.onclick=()=>void loadHistoryPage(loadedRevisions.length);
   historyContent.append(moreBtn);
  }
 };

 const loadHistoryPage=async(offset:number)=>{
  if(historyLoading)return;
  historyLoading=true;
  const moreBtn=historyContent.querySelector<HTMLButtonElement>('#thermal-toll-extrinsic-history-more');
  if(moreBtn)moreBtn.disabled=true;
  try{
   const hist=await opts.api<PolicyHistoryResponse>('physical/power-trades/valuation-policy/history',{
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
   if(lastView)renderResult(lastView,lastIsPreview);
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
