// Presentation-only Off-anchor / OTC coordinate inspector and synthetic OTC option valuation card (D512 Increment 7).
// Every volatility, total variance, option value, Greek, bracketing slice and refusal comes from POST /api/vol-surfaces/coordinate.
import {displayExactInstant,friendly,publicText,referenceName} from './market-view.js';
import {renderRegularTable} from './regular-table.js';
import {zonedField} from './user-time.js';
import {
 coordinateStrikeModeLabel,
 coordinateTimeModeLabel,
 otcCoordinatePolicySummary,
 solverPolicyLabel,
 type VolSurfaceDefinitionSelection,
} from './vol-surface-definitions-model.js';
import {
 decimalText,
 readoutFigure,
 significantText,
 type FuturesReadRequest,
 type SurfaceDefinitionRef,
 type SurfaceExpiry,
 type VolSurfaceResult,
} from './vol-surface-view.js';

type Api=<T>(path:string,body?:unknown)=>Promise<T>;

export type CoordinateSliceResponse={
 expiryAt:string;
 underlyingCode:string;
 yearFraction:string;
 volatility:string;
 totalVariance:string;
 strikeMode:string;
 extrapolated:boolean;
 bracketingStrikes:string[];
};

export type CoordinateSliceVegaResponse={
 expiryAt:string;
 underlyingCode:string;
 vega:string;
 relativeVega:string;
};

export type CoordinateOptionResponse={
 right:'call'|'put';
 exerciseStyle:string;
 solverPolicy:string;
 dynamics:string;
 discountFactor:string;
 priceUnit:string;
 value:string;
 priceBump:string;
 deltaMeasure:string;
 delta:string;
 gammaMeasure:string;
 gamma:string;
 vegaMeasure:string;
 vega:string;
 relativeVega:string;
 shockBasis:string;
 shockAmount:string;
 sliceVegas:CoordinateSliceVegaResponse[];
 calibrationTreePrices:number;
};

export type CoordinateReadResponse={
 snapshotId:string;
 definitionRevisionId:string;
 product:string;
 model:string;
 solverPolicy:string;
 surfaceRevisionId:string;
 valuationAt:string;
 coordinate:{
  underlyingCode:string;
  strike:string;
  expiryAt:string;
  futures:string;
  yearFraction:string;
  logMoneyness:string;
  volatility:string;
  totalVariance:string;
  strikeMode:string;
  extrapolated:boolean;
  bracketingStrikes:string[];
  timeMode:string;
  bracketingSlices:CoordinateSliceResponse[];
 };
 policies:{
  transportWingRule?:string|null;
  arbitragePolicy?:string|null;
  strikeInterpolationPolicy?:string|null;
  strikeExtrapolationPolicy?:string|null;
  timeInterpolationPolicy?:string|null;
 };
 option:CoordinateOptionResponse|null;
};

const MEASURE_LABELS:Record<string,string>={
 sticky_strike_delta:'Sticky-strike delta',
 sticky_moneyness_delta:'Sticky-moneyness delta',
 sticky_strike_gamma:'Sticky-strike gamma',
 sticky_moneyness_gamma:'Sticky-moneyness gamma',
 fixed_strike_vega:'Fixed-strike vega (per vol pt)',
 fixed_moneyness_vega:'Fixed-moneyness vega (per vol pt)',
};

const DYNAMICS_LABELS:Record<string,string>={
 sticky_strike_v1:'Sticky strike',
 sticky_moneyness_model_v1:'Sticky moneyness (smooth model)',
};

function measureLabel(code:string):string{
 return Object.hasOwn(MEASURE_LABELS,code)?MEASURE_LABELS[code]:friendly(code);
}

function dynamicsLabel(code:string):string{
 return Object.hasOwn(DYNAMICS_LABELS,code)?DYNAMICS_LABELS[code]:friendly(code);
}

function underlyingLabel(code:string):string{
 return referenceName(null,code);
}

function el<K extends keyof HTMLElementTagNameMap>(tag:K,className?:string,text?:string){
 const node=document.createElement(tag);
 if(className)node.className=className;
 if(text!==undefined)node.textContent=publicText(text);
 return node;
}

const volPoints=(value:string)=>decimalText(value,{shift:2,places:2});
const trimStrike=(value:string)=>value.includes('.')?value.replace(/0+$/,'').replace(/\.$/,''):value;

export function setupVolSurfaceCoordinatePanel(o:{
 api:Api;
 zone:()=>string;
 context:()=>FuturesReadRequest;
 requestMeta:()=>{product:string;model:string;definitionRevisionId:string;surfaceDefinition:VolSurfaceDefinitionSelection|null};
}){
 const element=el('section','vol-card vol-otc-card');
 element.id='vol-otc-card';
 element.dataset.userTimeEvidence='';
 element.hidden=true;

 const head=el('div','vol-card-head');
 const title=el('h3',undefined,'Off-anchor / OTC coordinate');
 const policyChip=el('span','vol-chip');policyChip.id='vol-otc-policy-chip';
 head.append(title,policyChip);

 const intro=el('p','field-help','Query an unlisted strike or intermediate same-underlying expiry under this surface definition’s interpolation and extrapolation rules, and optionally value a synthetic OTC Call or Put.');

 const form=el('form','vol-otc-form');form.id='vol-otc-form';form.noValidate=true;

 const underlyingSelect=el('select');underlyingSelect.id='vol-otc-underlying';
 const listedExpiriesBar=el('div','vol-otc-listed-expiries');listedExpiriesBar.id='vol-otc-listed-expiries';

 const strikeInput=el('input');strikeInput.id='vol-otc-strike';strikeInput.type='text';strikeInput.inputMode='decimal';
 strikeInput.placeholder='e.g. 3.37';strikeInput.autocomplete='off';strikeInput.maxLength=32;

 const expiryInput=el('input');expiryInput.id='vol-otc-expiry';
 const fieldRow=(caption:string,control:HTMLElement,extra?:HTMLElement)=>{
  const row=el('div','vol-otc-field'),label=el('label',undefined,caption);label.htmlFor=control.id;
  row.append(label,control);if(extra)row.append(extra);return row;
 };
 const expiryRow=fieldRow('Expiry instant',expiryInput,listedExpiriesBar);
 const expiryControl=zonedField(expiryInput,o.zone,o.api);

 const rightSelect=el('select');rightSelect.id='vol-otc-option-right';
 rightSelect.append(
  new Option('Volatility coordinate only',''),
  new Option('Call','call'),
  new Option('Put','put'),
 );
 const dynamicsSelect=el('select');dynamicsSelect.id='vol-otc-option-dynamics';
 dynamicsSelect.append(
  new Option('Choose volatility dynamics…',''),
  new Option(dynamicsLabel('sticky_strike_v1'),'sticky_strike_v1'),
  new Option(dynamicsLabel('sticky_moneyness_model_v1'),'sticky_moneyness_model_v1'),
 );
 const dynamicsRow=fieldRow('Volatility dynamics',dynamicsSelect);
 dynamicsRow.hidden=true;
 rightSelect.onchange=()=>{
  const withOption=rightSelect.value==='call'||rightSelect.value==='put';
  dynamicsRow.hidden=!withOption;
  if(!withOption)dynamicsSelect.value='';
 };

 const evaluateBtn=el('button','secondary','Evaluate coordinate');evaluateBtn.type='submit';evaluateBtn.id='vol-otc-evaluate';
 const actions=el('div','vol-otc-actions');actions.append(evaluateBtn);

 const grid=el('div','vol-otc-grid');
 grid.append(
  fieldRow('Underlying futures',underlyingSelect),
  fieldRow('Strike',strikeInput),
  expiryRow,
  fieldRow('Synthetic OTC option',rightSelect),
  dynamicsRow,
  actions,
 );
 form.append(grid);

 const errorNote=el('p','field-error');errorNote.id='vol-otc-error';errorNote.hidden=true;
 const resultHost=el('div','vol-otc-result');resultHost.id='vol-otc-result';resultHost.hidden=true;

 element.append(head,intro,form,errorNote,resultHost);

 let currentRevision='';
 let expiriesByUnderlying=new Map<string,SurfaceExpiry[]>();
 let lastResponse:CoordinateReadResponse|null=null;
 let busy=false;
 let requestSeq=0;

 function clearEvaluationState(){
  ++requestSeq;
  busy=false;
  evaluateBtn.disabled=false;
  evaluateBtn.textContent='Evaluate coordinate';
  lastResponse=null;
  resultHost.hidden=true;resultHost.replaceChildren();
  errorNote.hidden=true;errorNote.textContent='';
 }

 function renderListedExpiries(){
  listedExpiriesBar.replaceChildren();
  const underlying=underlyingSelect.value;
  const list=expiriesByUnderlying.get(underlying)??[];
  if(!list.length)return;
  listedExpiriesBar.append(el('span','field-help','Listed expiries: '));
  for(const exp of list){
   const btn=el('button','text-button vol-otc-expiry-chip',displayExactInstant(exp.expiryAt,o.zone()));
   btn.type='button';
   btn.dataset.expiryAt=exp.expiryAt;
   btn.onclick=()=>{
    expiryControl.set(exp.expiryAt);
    errorNote.hidden=true;errorNote.textContent='';
   };
   listedExpiriesBar.append(btn);
  }
 }
 underlyingSelect.onchange=renderListedExpiries;

 function renderResponse(res:CoordinateReadResponse){
  resultHost.replaceChildren();
  resultHost.hidden=false;

  const coord=res.coordinate;
  const summarySection=el('div','vol-otc-section');
  summarySection.append(el('h4',undefined,'Resolved volatility coordinate'));
  const dl=el('dl','vol-otc-dl');
  const row=(term:string,value:string)=>{
   const item=el('div','vol-otc-kv');
   item.append(el('dt',undefined,term),el('dd',undefined,value));
   dl.append(item);
  };
  row('Implied volatility',`${volPoints(coord.volatility)} vol pts (${significantText(coord.volatility,6)})`);
  row('Total implied variance',significantText(coord.totalVariance,6));
  row('Log-moneyness',decimalText(coord.logMoneyness,{places:4,signed:true}));
  row('Futures reference',trimStrike(coord.futures));
  row('Year fraction',significantText(coord.yearFraction,6));
  row('Target expiry',displayExactInstant(coord.expiryAt,o.zone()));
  row('Strike method',coordinateStrikeModeLabel(coord.strikeMode));
  row('Wing status',coord.extrapolated?'Extrapolated wing':'Within anchor range');
  row('Time method',coordinateTimeModeLabel(coord.timeMode));
  row('Bracketing strikes',coord.bracketingStrikes.length?coord.bracketingStrikes.map(trimStrike).join(' / '):'—');
  summarySection.append(dl);
  resultHost.append(summarySection);

  if(coord.bracketingSlices.length){
   const sliceSection=el('div','vol-otc-section');
   sliceSection.append(el('h4',undefined,'Bracketing slices'));
   const tableHost=el('div','vol-otc-table');
   sliceSection.append(tableHost);
   renderRegularTable(tableHost,'vol-otc-slices',res.surfaceRevisionId,
    ['Expiry','Underlying','Year fraction','Implied vol (vol pts)','Total variance','Strike method','Bracketing strikes'],
    coord.bracketingSlices.map(s=>[
     displayExactInstant(s.expiryAt,o.zone()),
     underlyingLabel(s.underlyingCode),
     significantText(s.yearFraction,6),
     volPoints(s.volatility),
     significantText(s.totalVariance,6),
     coordinateStrikeModeLabel(s.strikeMode),
     s.bracketingStrikes.length?s.bracketingStrikes.map(trimStrike).join(' / '):'—',
    ]),
    [2,3,4],()=>false);
   resultHost.append(sliceSection);
  }

  if(res.option){
   const opt=res.option;
   const optSection=el('div','vol-otc-section');
   optSection.append(el('h4',undefined,`Synthetic OTC ${opt.right==='call'?'Call':'Put'} valuation`));
   const optDl=el('dl','vol-otc-dl');
   const optRow=(term:string,value:string)=>{
    const item=el('div','vol-otc-kv');
    item.append(el('dt',undefined,term),el('dd',undefined,value));
    optDl.append(item);
   };
   optRow('Value',`${readoutFigure(opt.value)} ${publicText(opt.priceUnit)}`);
   optRow('Solver policy',solverPolicyLabel(opt.solverPolicy));
   optRow('Volatility dynamics',dynamicsLabel(opt.dynamics));
   optRow('Discount factor',significantText(opt.discountFactor,6));
   optRow(measureLabel(opt.deltaMeasure),readoutFigure(opt.delta));
   optRow(measureLabel(opt.gammaMeasure),readoutFigure(opt.gamma));
   optRow(measureLabel(opt.vegaMeasure),readoutFigure(opt.vega));
   optRow('Relative vega (per 1% vol)',readoutFigure(opt.relativeVega));
   optRow('Calibration solves',String(opt.calibrationTreePrices));
   optSection.append(optDl);

   if(opt.sliceVegas.length){
    optSection.append(el('h5',undefined,'Bracketing slice vega decomposition'));
    const vegaHost=el('div','vol-otc-table');
    optSection.append(vegaHost);
    renderRegularTable(vegaHost,'vol-otc-slice-vegas',res.surfaceRevisionId,
     ['Expiry','Underlying','Slice vega (per vol pt)','Relative vega (per 1% vol)'],
     opt.sliceVegas.map(v=>[
      displayExactInstant(v.expiryAt,o.zone()),
      underlyingLabel(v.underlyingCode),
      readoutFigure(v.vega),
      readoutFigure(v.relativeVega),
     ]),
     [2,3],()=>false);
   }
   resultHost.append(optSection);
  }
 }

 form.onsubmit=event=>{
  event.preventDefault();
  if(busy)return;
  errorNote.hidden=true;errorNote.textContent='';
  const meta=o.requestMeta();
  if(!meta.surfaceDefinition){
   errorNote.textContent='Select an explicit published surface definition before evaluating an off-anchor coordinate.';
   errorNote.hidden=false;return;
  }
  const underlyingCode=underlyingSelect.value.trim();
  const strike=strikeInput.value.trim();
  if(!underlyingCode){
   errorNote.textContent='Choose an underlying futures series from this surface.';
   errorNote.hidden=false;return;
  }
  if(!strike){
   errorNote.textContent='Enter a strictly positive strike price.';
   errorNote.hidden=false;return;
  }
  if(!expiryInput.value){
   errorNote.textContent='Enter an expiry instant or choose one of the listed expiries.';
   errorNote.hidden=false;return;
  }
  const right=rightSelect.value;
  const dynamics=dynamicsSelect.value;
  if((right==='call'||right==='put')&&!dynamics){
   errorNote.textContent='Choose explicit volatility dynamics (Sticky strike or Sticky moneyness) before pricing a synthetic OTC option.';
   errorNote.hidden=false;return;
  }

  const seq=++requestSeq;
  busy=true;evaluateBtn.disabled=true;evaluateBtn.textContent='Evaluating…';
  void (async()=>{
   try{
    const expiryAt=await expiryControl.instant();
    if(seq!==requestSeq)return;
    const body={
     context:o.context(),
     product:meta.product,
     model:meta.model,
     definitionRevisionId:meta.definitionRevisionId,
     surfaceDefinition:meta.surfaceDefinition,
     underlyingCode,
     strike,
     expiryAt,
     ...(right==='call'||right==='put'?{option:{right,dynamics}}:{}),
    };
    const response=await o.api<CoordinateReadResponse>('vol-surfaces/coordinate',body);
    if(seq!==requestSeq)return;
    lastResponse=response;
    renderResponse(response);
   }catch(cause){
    if(seq!==requestSeq)return;
    lastResponse=null;
    resultHost.hidden=true;resultHost.replaceChildren();
    errorNote.textContent=cause instanceof Error?cause.message:String(cause);
    errorNote.hidden=false;
   }finally{
    if(seq===requestSeq){busy=false;evaluateBtn.disabled=false;evaluateBtn.textContent='Evaluate coordinate';}
   }
  })();
 };

 function refresh(){
  expiryControl.refresh();
  renderListedExpiries();
  if(lastResponse)renderResponse(lastResponse);
 }
 element.addEventListener('user-time-change',refresh);

 return {
  element,
  update(surface:VolSurfaceResult,definition:SurfaceDefinitionRef|null|undefined,revision:string){
   if(!definition){
    currentRevision='';
    clearEvaluationState();
    element.hidden=true;return;
   }
   element.hidden=false;
   const summary=otcCoordinatePolicySummary(definition);
   policyChip.textContent=summary;
   policyChip.className=summary==='Not configured'?'vol-chip vol-chip-warn':'vol-chip';

   const grouped=new Map<string,SurfaceExpiry[]>();
   for(const exp of surface.expiries){
    if(exp.status!=='fitted')continue;
    const list=grouped.get(exp.underlyingCode)??[];
    list.push(exp);
    grouped.set(exp.underlyingCode,list);
   }
   expiriesByUnderlying=grouped;

   if(currentRevision!==revision){
    currentRevision=revision;
    clearEvaluationState();
    const prev=underlyingSelect.value;
    const underlyings=[...grouped.keys()].sort();
    underlyingSelect.replaceChildren(
     new Option('Choose underlying futures…',''),
     ...underlyings.map(u=>new Option(underlyingLabel(u),u)),
    );
    underlyingSelect.value=underlyings.includes(prev)?prev:'';
    renderListedExpiries();
   }
  },
  refresh,
  reset(){
   currentRevision='';
   expiriesByUnderlying=new Map();
   clearEvaluationState();
   underlyingSelect.replaceChildren(new Option('Choose underlying futures…',''));
   listedExpiriesBar.replaceChildren();
   strikeInput.value='';
   expiryControl.clear();
   rightSelect.value='';
   dynamicsSelect.value='';
   dynamicsRow.hidden=true;
   element.hidden=true;
  },
 };
}
