// Pure DOM-free presentation helpers and types for D512 volatility surface definitions and absolute default shocks.
import {friendly,publicText,referenceName} from './market-view.js';

export type VolSurfaceProductRef={referenceCatalogId:string;referenceRevisionId:string;code:string;name?:string;exerciseStyle?:string};
export type VolSurfaceShockBasis='absolute'|'relative'|'volatility_points';
export type VolTransportWingRule='model_continuation_v1'|'refuse';
export type VolArbitragePolicy='report'|'refuse';
export type VolStrikeInterpolationPolicy='none'|'total_variance_linear_v1'|'residual_cubic_spline_v1';
export type VolStrikeExtrapolationPolicy='refuse'|'flat_variance_v1'|'model_continuation_v1';
export type VolTimeInterpolationPolicy='none'|'total_variance_linear_v1';
export type VolSurfaceShockDefault={basis:VolSurfaceShockBasis;amount:string;stability?:{first:string;second:string}};
export type VolSurfaceShockOwner={catalogId:string;definitionId:string;version:number};
export type VolSurfaceShockDefaultRevision={id:string;owner?:VolSurfaceShockOwner;revision:number;previousId?:string|null;default:VolSurfaceShockDefault;effectiveAt:string|null;knownAt:string;reason:string};
export type VolSurfaceShockDefaultState={stated?:VolSurfaceShockOwner;owner?:VolSurfaceShockOwner;status:'configured'|'missing';selected:VolSurfaceShockDefaultRevision|null;headRevision:number};
export type VolSurfaceDefinitionVersion={
 id:string;version:number;generation:number;state:'draft'|'published';code:string;name:string;
 product:VolSurfaceProductRef;model:string;solverPolicy:string;
 transportWingRule?:VolTransportWingRule|null;
 arbitragePolicy?:VolArbitragePolicy|null;
 strikeInterpolationPolicy?:VolStrikeInterpolationPolicy|null;
 strikeExtrapolationPolicy?:VolStrikeExtrapolationPolicy|null;
 timeInterpolationPolicy?:VolTimeInterpolationPolicy|null;
 publicationOrder:number|null;publishedAt:string|null;knownFrom:string|null;
 activeShockDefault?:VolSurfaceShockDefaultRevision|null;
};
export type VolSurfaceDefinitionSelection={id:string;version:number};
export type VolSurfaceBindingDefinitionSummary={
 id:string;version:number;code:string;name:string;model:string;solverPolicy:string;
 transportWingRule?:VolTransportWingRule|null;arbitragePolicy?:VolArbitragePolicy|null;
 strikeInterpolationPolicy?:VolStrikeInterpolationPolicy|null;
 strikeExtrapolationPolicy?:VolStrikeExtrapolationPolicy|null;
 timeInterpolationPolicy?:VolTimeInterpolationPolicy|null;
};
export type VolSurfaceBindingRevision={
 id:string;product:VolSurfaceProductRef;revision:number;previousId?:string|null;
 definition:VolSurfaceBindingDefinitionSummary;effectiveAt:string|null;knownAt:string;reason:string;
};
export type VolSurfaceBindingState={
 stated?:VolSurfaceProductRef;product?:VolSurfaceProductRef;status:'bound'|'unbound';
 selected:VolSurfaceBindingRevision|null;headRevision:number;
};

export const VOL_MODELS=['smile_quadratic_log_moneyness_v1','smile_svi_raw_v1'] as const;

const MODEL_LABELS:Record<string,string>={
 smile_quadratic_log_moneyness_v1:'Quadratic log-moneyness smile · version 1',
 smile_svi_raw_v1:'Raw SVI total-variance smile · version 1',
};
const SOLVER_LABELS:Record<string,string>={
 american_futures_option_crr_v1:'Cox–Ross–Rubinstein binomial tree (American)',
 european_futures_option_black76_v1:'Black-76 formula (European)',
};
const WING_RULE_LABELS:Record<string,string>={
 model_continuation_v1:'Model continuation (v1)',
 refuse:'Refuse outside fitted strikes',
};
const ARBITRAGE_POLICY_LABELS:Record<string,string>={
 report:'Report violations',
 refuse:'Refuse violations',
};
const STRIKE_INTERPOLATION_LABELS:Record<string,string>={
 none:'None (listed OTM anchors only)',
 total_variance_linear_v1:'Linear in total variance',
 residual_cubic_spline_v1:'Residual cubic spline (C²)',
};
const STRIKE_EXTRAPOLATION_LABELS:Record<string,string>={
 refuse:'Refuse wings',
 flat_variance_v1:'Flat total variance',
 model_continuation_v1:'Model continuation',
};
const TIME_INTERPOLATION_LABELS:Record<string,string>={
 none:'None (listed expiries only)',
 total_variance_linear_v1:'Same-underlying linear total variance',
};
const COORDINATE_STRIKE_MODE_LABELS:Record<string,string>={
 exact_otm_anchor:'Exact listed OTM anchor',
 total_variance_linear_v1:'Linear in total variance',
 residual_cubic_spline_v1:'Residual cubic spline (C²)',
 extrapolated_flat_variance_v1:'Extrapolated · flat total variance',
 extrapolated_model_continuation_v1:'Extrapolated · model continuation',
};
const COORDINATE_TIME_MODE_LABELS:Record<string,string>={
 exact_slice:'Exact listed expiry',
 total_variance_linear_v1:'Same-underlying linear total variance',
};
const ARBITRAGE_STATUS_LABELS:Record<string,string>={
 clean:'Clean (no violations)',
 violations_reported:'Violations reported',
 violations_refused:'Violations refused',
};
const ARBITRAGE_VIOLATION_KIND_LABELS:Record<string,string>={
 discrete_call_monotonicity:'Discrete call spread monotonicity',
 discrete_call_butterfly:'Discrete call butterfly convexity',
 discrete_put_monotonicity:'Discrete put spread monotonicity',
 discrete_put_butterfly:'Discrete put butterfly convexity',
 discrete_european_otm_monotonicity:'European OTM parity monotonicity',
 discrete_european_otm_butterfly:'European OTM parity butterfly',
 continuous_butterfly_density:'Continuous butterfly density g(k)',
 continuous_svi_wing_bound:'SVI asymptotic wing slope bound',
 discrete_calendar:'Same-underlying discrete calendar',
 continuous_calendar:'Same-underlying total variance calendar',
 continuous_svi_calendar_wing:'Same-underlying SVI wing calendar',
};

export function volModelLabel(modelId:string):string{
 if(!Object.hasOwn(MODEL_LABELS,modelId))throw Error(`Unsupported volatility model '${modelId}'.`);
 return MODEL_LABELS[modelId];
}

export function solverPolicyLabel(policyId:string):string{
 if(!Object.hasOwn(SOLVER_LABELS,policyId))throw Error(`Unsupported option solver policy '${policyId}'.`);
 return SOLVER_LABELS[policyId];
}

export function transportWingRuleLabel(rule:string|null|undefined):string{
 if(rule==null||rule==='')return 'None (sticky strike only)';
 if(!Object.hasOwn(WING_RULE_LABELS,rule))throw Error(`Unsupported transport wing rule '${rule}'.`);
 return WING_RULE_LABELS[rule];
}

export function arbitragePolicyLabel(policy:string|null|undefined):string{
 if(policy==null||policy==='')return 'Not configured';
 if(!Object.hasOwn(ARBITRAGE_POLICY_LABELS,policy))throw Error(`Unsupported arbitrage check policy '${policy}'.`);
 return ARBITRAGE_POLICY_LABELS[policy];
}

export function strikeInterpolationLabel(policy:string|null|undefined):string{
 if(policy==null||policy==='')return 'Not configured';
 if(!Object.hasOwn(STRIKE_INTERPOLATION_LABELS,policy))throw Error(`Unsupported strike interpolation policy '${policy}'.`);
 return STRIKE_INTERPOLATION_LABELS[policy];
}

export function strikeExtrapolationLabel(policy:string|null|undefined):string{
 if(policy==null||policy==='')return 'Not applicable';
 if(!Object.hasOwn(STRIKE_EXTRAPOLATION_LABELS,policy))throw Error(`Unsupported strike extrapolation policy '${policy}'.`);
 return STRIKE_EXTRAPOLATION_LABELS[policy];
}

export function timeInterpolationLabel(policy:string|null|undefined):string{
 if(policy==null||policy==='')return 'Not configured';
 if(!Object.hasOwn(TIME_INTERPOLATION_LABELS,policy))throw Error(`Unsupported time interpolation policy '${policy}'.`);
 return TIME_INTERPOLATION_LABELS[policy];
}

export function coordinateStrikeModeLabel(mode:string):string{
 if(!Object.hasOwn(COORDINATE_STRIKE_MODE_LABELS,mode))throw Error(`Unsupported coordinate strike mode '${mode}'.`);
 return COORDINATE_STRIKE_MODE_LABELS[mode];
}

export function coordinateTimeModeLabel(mode:string):string{
 if(!Object.hasOwn(COORDINATE_TIME_MODE_LABELS,mode))throw Error(`Unsupported coordinate time mode '${mode}'.`);
 return COORDINATE_TIME_MODE_LABELS[mode];
}

/** Concise plain-language summary of a definition's off-anchor OTC coordinate policies. */
export function otcCoordinatePolicySummary(def:{
 strikeInterpolationPolicy?:string|null;
 strikeExtrapolationPolicy?:string|null;
 timeInterpolationPolicy?:string|null;
}):string{
 const s=def.strikeInterpolationPolicy??null,e=def.strikeExtrapolationPolicy??null,t=def.timeInterpolationPolicy??null;
 if(!s&&!e&&!t)return 'Not configured';
 const parts:string[]=[];
 if(s)parts.push(strikeInterpolationLabel(s));
 if(e)parts.push(strikeExtrapolationLabel(e));
 if(t)parts.push(timeInterpolationLabel(t));
 return parts.join(' · ');
}

export function arbitrageStatusLabel(status:string):string{
 if(!Object.hasOwn(ARBITRAGE_STATUS_LABELS,status))throw Error(`Unsupported arbitrage check status '${status}'.`);
 return ARBITRAGE_STATUS_LABELS[status];
}

export function arbitrageViolationKindLabel(kind:string):string{
 if(!Object.hasOwn(ARBITRAGE_VIOLATION_KIND_LABELS,kind))throw Error(`Unsupported arbitrage violation kind '${kind}'.`);
 return ARBITRAGE_VIOLATION_KIND_LABELS[kind];
}

// Exact decimal string shift by 2 places (annualized fraction -> vol points or percent), half-to-even rounding. Display only.
function exactVolPoints(value:string):string{
 const match=/^(-?)(\d+)(?:\.(\d+))?$/.exec(value.trim());
 if(!match)throw Error('Expected exact decimal text for volatility shock amount.');
 const [,minus,whole,fraction='']=match,places=2,kept=2+places,digits=fraction.padEnd(kept,'0'),rest=digits.slice(kept);
 let scaled=BigInt(whole+digits.slice(0,kept));
 if(rest[0]>'5'||rest[0]==='5'&&(/[1-9]/.test(rest.slice(1))||scaled%2n===1n))scaled++;
 const text=scaled.toString().padStart(places+1,'0');
 return (scaled===0n?'':minus?'-':'')+text.slice(0,-places)+'.'+text.slice(-places);
}

/** Formats an absolute or relative volatility default shock cleanly without floating-point arithmetic. */
export function volShockDefaultText(value:VolSurfaceShockDefault):string{
 const stability=value.stability?` · relative stability ${value.stability.first} / ${value.stability.second}`:'';
 if(value.basis==='volatility_points')return `±${value.amount} vol pts${stability}`;
 if(value.basis==='absolute')return `±${value.amount} (±${exactVolPoints(value.amount)} vol pts)${stability}`;
 if(value.basis==='relative')return `±${value.amount} (±${exactVolPoints(value.amount)}% relative)${stability}`;
 throw Error('Unsupported volatility shock basis.');
}

/** Parses user input for an explicit absolute or relative volatility default shock without supplying any silent default. */
export function volShockDefaultInput(amount:string,basis:string):VolSurfaceShockDefault{
 const normalizedBasis=(basis??'').trim();
 if(normalizedBasis!=='absolute'&&normalizedBasis!=='relative'&&normalizedBasis!=='volatility_points')
  throw Error('Choose the default volatility shock basis (absolute vol points or relative % of vol).');
 const trimmed=amount.trim();
 if(!trimmed)throw Error(normalizedBasis==='relative'
  ?'Enter the default relative volatility shock amount (for example 0.05 for 5% of volatility).'
  :normalizedBasis==='volatility_points'?'Enter the absolute volatility shock in points (1 point = 0.01 annualized volatility).'
  :'Enter the default volatility shock amount (for example 0.01 for one volatility point).');
 return {basis:normalizedBasis,amount:trimmed};
}

export function surfaceDefinitionKey(id:string,version:number):string{return `${id}|${version}`;}

export function volSurfaceProductKey(product:Pick<VolSurfaceProductRef,'referenceCatalogId'|'referenceRevisionId'|'code'>):string{
 return `${product.referenceCatalogId}|${product.referenceRevisionId}|${product.code}`;
}

export function parseSurfaceDefinitionValue(value:string):VolSurfaceDefinitionSelection|null{
 const trimmed=value.trim();
 if(!trimmed)return null;
 const parts=trimmed.split('|');
 if(parts.length!==2||!parts[0]||!/^[1-9]\d*$/.test(parts[1]))return null;
 return {id:parts[0],version:Number(parts[1])};
}

/** Clean human choice label for selecting a published definition on Vol surfaces. */
export function volSurfaceDefinitionChoiceLabel(def:VolSurfaceDefinitionVersion):string{
 const base=`${referenceName(def.name,def.code)} · v${def.version}`;
 if(!def.activeShockDefault)return `${base} · No active default shock`;
 return `${base} · ${volShockDefaultText(def.activeShockDefault.default)}`;
}

/** Formats definitions and their resolved shock states into shared DataGrid rows without raw implementation ids. */
export function volSurfaceDefinitionRows(
 definitions:readonly VolSurfaceDefinitionVersion[],
 statesByKey:ReadonlyMap<string,Pick<VolSurfaceShockDefaultState,'status'|'selected'|'headRevision'>>
):string[][]{
 return definitions.map(def=>{
  const state=statesByKey.get(surfaceDefinitionKey(def.id,def.version));
  const shock=def.state==='draft'?'Assigned on publish'
   :state?.selected?`${volShockDefaultText(state.selected.default)} · rev ${state.selected.revision}`
   :state?.headRevision?'Takes effect later':'Not configured';
  return [
   publicText(def.name),
   publicText(def.code),
   publicText(referenceName(def.product.name??def.product.code,def.product.code)),
   volModelLabel(def.model),
   solverPolicyLabel(def.solverPolicy),
   transportWingRuleLabel(def.transportWingRule),
   arbitragePolicyLabel(def.arbitragePolicy),
   otcCoordinatePolicySummary(def),
   friendly(def.state),
   String(def.version),
   shock,
  ];
 });
}

/** Formats listed option products and their active certified surface bindings into shared DataGrid rows. */
export function volSurfaceBindingRows(
 products:readonly VolSurfaceProductRef[],
 statesByProductKey:ReadonlyMap<string,Pick<VolSurfaceBindingState,'status'|'selected'|'headRevision'>>,
 formatInstant:(iso:string)=>string,
 bindingSetupLoaded=true
):string[][]{
 return products.map(product=>{
  const state=statesByProductKey.get(volSurfaceProductKey(product));
  const selected=state?.selected;
  const status=!bindingSetupLoaded?'No close selected':selected?'Bound':state?.headRevision?'Takes effect later':'Unbound';
  const target=selected?`${referenceName(selected.definition.name,selected.definition.code)} · v${selected.definition.version}`:'—';
  const revision=selected?String(selected.revision):state?.headRevision?String(state.headRevision):'—';
  const effective=selected?(selected.effectiveAt?formatInstant(selected.effectiveAt):'From the product\'s start'):'—';
  return [
   publicText(referenceName(product.name??product.code,product.code)),
   publicText(product.code),
   product.exerciseStyle?friendly(product.exerciseStyle):'—',
   status,
   publicText(target),
   revision,
   effective,
  ];
 });
}

export type CurveVolOwner={catalogId:string;definitionRevisionId:string;curveCode:string};
export type CurveVolCurveMeta={definitionRevisionId:string;curveCode:string;curveName?:string;commodityCode?:string;currencyCode?:string};
export type CurveVolShockDefaultRevision={id:string;owner?:CurveVolOwner;revision:number;previousId?:string|null;default:VolSurfaceShockDefault;effectiveAt:string|null;knownAt:string;reason:string};
export type CurveVolShockDefaultState={stated?:CurveVolOwner;owner?:CurveVolOwner;status:'configured'|'missing';selected:CurveVolShockDefaultRevision|null;headRevision:number};
export type CurveVolSourceMode='direct_curve_marks_v1'|'listed_surface_atm_v1';
export type CurveVolSurfaceBindingRevision={
 id:string;owner?:CurveVolOwner;revision:number;previousId?:string|null;
 sourceMode:CurveVolSourceMode;product?:VolSurfaceProductRef|null;productName?:string|null;
 coordinateRule?:string|null;sliceMatchingRule?:string|null;
 effectiveAt:string|null;knownAt:string;reason:string;
};
export type CurveVolSurfaceBindingState={
 stated?:CurveVolOwner;owner?:CurveVolOwner;status:'bound'|'direct'|'unbound';
 sourceMode:CurveVolSourceMode;selected:CurveVolSurfaceBindingRevision|null;headRevision:number;
};

const CURVE_VOL_SOURCE_LABELS:Record<CurveVolSourceMode,string>={
 direct_curve_marks_v1:'Direct curve marks',
 listed_surface_atm_v1:'Listed option surface (ATM forward)',
};

export function curveVolSourceModeLabel(mode:string|null|undefined):string{
 if(mode==null||mode==='')return CURVE_VOL_SOURCE_LABELS.direct_curve_marks_v1;
 if(!Object.hasOwn(CURVE_VOL_SOURCE_LABELS,mode))throw Error(`Unsupported curve volatility source mode '${mode}'.`);
 return CURVE_VOL_SOURCE_LABELS[mode as CurveVolSourceMode];
}

export function curveVolOwnerKey(owner:Pick<CurveVolOwner,'definitionRevisionId'|'curveCode'>):string{
 return `${owner.definitionRevisionId}|${owner.curveCode}`;
}

/** Formats outright curves and their active dated curve volatility shock defaults into shared DataGrid rows. */
export function curveVolShockDefaultRows(
 curves:readonly CurveVolCurveMeta[],
 statesByKey:ReadonlyMap<string,Pick<CurveVolShockDefaultState,'status'|'selected'|'headRevision'>>,
 formatInstant:(iso:string)=>string,
 setupLoaded=true
):string[][]{
 return curves.map(curve=>{
  const state=statesByKey.get(curveVolOwnerKey(curve));
  const selected=state?.selected;
  const shock=!setupLoaded?'No close selected':selected?volShockDefaultText(selected.default):state?.headRevision?'Takes effect later':'Not configured';
  const revision=selected?String(selected.revision):state?.headRevision?String(state.headRevision):'—';
  const effective=selected?(selected.effectiveAt?formatInstant(selected.effectiveAt):'From the curve\'s start'):'—';
  return [
   publicText(referenceName(curve.curveName??curve.curveCode,curve.curveCode)),
   publicText(curve.curveCode),
   curve.commodityCode?friendly(curve.commodityCode):'—',
   curve.currencyCode?curve.currencyCode.toUpperCase():'—',
   shock,
   revision,
   effective,
  ];
 });
}

/** Formats outright curves and their active curve-to-surface ATM bindings into shared DataGrid rows. */
export function curveVolSurfaceBindingRows(
 curves:readonly CurveVolCurveMeta[],
 statesByKey:ReadonlyMap<string,Pick<CurveVolSurfaceBindingState,'status'|'sourceMode'|'selected'|'headRevision'>>,
 productNames:ReadonlyMap<string,string>,
 formatInstant:(iso:string)=>string,
 setupLoaded=true
):string[][]{
 return curves.map(curve=>{
  const state=statesByKey.get(curveVolOwnerKey(curve));
  const selected=state?.selected;
  const mode=state?.sourceMode??'direct_curve_marks_v1';
  const sourceText=!setupLoaded?'No close selected':curveVolSourceModeLabel(mode);
  const productRef=selected?.product;
  const productText=mode==='listed_surface_atm_v1'&&productRef
   ?publicText(referenceName(productNames.get(volSurfaceProductKey(productRef))??productRef.name??productRef.code,productRef.code))
   :'—';
  const revision=selected?String(selected.revision):state?.headRevision?String(state.headRevision):'—';
  const effective=selected?(selected.effectiveAt?formatInstant(selected.effectiveAt):'From the curve\'s start'):'—';
  return [
   publicText(referenceName(curve.curveName??curve.curveCode,curve.curveCode)),
   publicText(curve.curveCode),
   curve.currencyCode?curve.currencyCode.toUpperCase():'—',
   sourceText,
   productText,
   revision,
   effective,
  ];
 });
}
