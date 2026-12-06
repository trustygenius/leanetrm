import {cloneRead} from './read-references.js';
/** Presentation transport only. Targets, units and containment policies are
 * offered by the backend; membership resolution and shock arithmetic stay there. */
// D502: the default shock a target's curves give it, as the catalog states it; only a configured one carries a size.
export type ShockDefaultOffer={status:'configured'|'missing'|'conflict'|'invalid';size:string|null;reason:string|null;sources:unknown[]};
export type ScenarioTarget={id:string;label:string;coordinate:string;kind:string;unit:string;priceUnit:unknown;factor:{coordinate:string;target:Record<string,unknown>};
  shockDefault?:ShockDefaultOffer};
export type ScenarioShift={factor:ScenarioTarget['factor'];size:string;convention:string};
export type VolSurfaceDynamics='sticky_strike_v1'|'sticky_moneyness_model_v1';
export type VolDynamicsChoice={id:VolSurfaceDynamics;label:string};
export type VolSurfaceShockDefaultOffer={id:string;revision:number;basis:'absolute'|'relative';amount:string};
export type VolSurfaceSliceRef={expiryAt:string;underlyingCode:string};
export type VolSurfaceTargetRef=
 |{definitionRevisionId:string;product:{referenceCatalogId:string;referenceRevisionId:string;code:string};slice?:VolSurfaceSliceRef;kind?:undefined;curve?:undefined;bucketMonth?:undefined}
 |{definitionRevisionId:string;kind:'curve_vol';curve:string;bucketMonth?:string;product?:undefined;slice?:undefined};
export type VolSurfaceSliceOffer={
 id:string;expiryAt:string;underlyingCode:string;label:string;status:string;fitted:boolean;activeSeriesCount:number;
 parameters:{a:string;b:string;c:string}|null;
 target:Extract<VolSurfaceTargetRef,{product:unknown}>&{slice:VolSurfaceSliceRef};
};
export type VolModelParameterOffer={
 name:string;label:string;measure:string;measureLabel:string;factorUnit:string;unitLabelSuffix:string;
 perUnit:string;maxBumpSize:string;collinearWithBasis:'absolute'|'relative'|null;
};
export type BoundCurveSummary={definitionRevisionId:string;curveCode:string;curveName:string;bindingId:string;bindingRevision:number};
export type VolSurfaceShockTarget={
 id:string;label:string;
 target:Extract<VolSurfaceTargetRef,{product:unknown}>;
 surfaceRevisionId:string;bindingId:string;bindingRevision:number;productCode:string;productName:string;
 definitionId:string;definitionVersion:number;definitionCode:string;definitionName:string;
 transportWingRule?:string|null;
 model:string;solverPolicy:string;activeSeriesCount:number;
 allActiveSlicesFitted?:boolean;
 boundCurves?:BoundCurveSummary[];
 slices?:VolSurfaceSliceOffer[];
 modelParameters?:VolModelParameterOffer[];
 shockDefault:VolSurfaceShockDefaultOffer|null;
};
export type CurveVolBucketOffer={
 id:string;month:string;label:string;activeInputCount:number;
 target:Extract<VolSurfaceTargetRef,{kind:'curve_vol'}>&{bucketMonth:string};
};
export type CurveVolShockTarget={
 id:string;kind:'curve_vol';label:string;
 definitionRevisionId:string;curveCode:string;curveName:string;surfaceRevisionId:string;
 target:Extract<VolSurfaceTargetRef,{kind:'curve_vol'}>;
 activeInputCount:number;
 buckets:CurveVolBucketOffer[];
 shockDefault:VolSurfaceShockDefaultOffer|null;
};
export type AnyVolShockTarget=VolSurfaceShockTarget|CurveVolShockTarget;
export const isCurveVolTarget=(target:AnyVolShockTarget|undefined):target is CurveVolShockTarget=>!!target&&'kind' in target&&target.kind==='curve_vol';
export type VolSurfaceShockBasis='absolute'|'relative'|'model_parameter';
export type VolSurfaceBump={target:VolSurfaceTargetRef;basis:VolSurfaceShockBasis;size:string;convention:string;parameter?:string;settings?:{version:'configured_volatility_risk_v1';selection:'configured'|'override'}};
export type VolSurfaceShift={target:VolSurfaceTargetRef;size:string;convention:string;parameter?:string};
export type VolSurfaceBumpConventions={absolute:string;relative:string;modelParameter?:string};
export type VolSurfaceStressConventions={absolute:string;relative:string;modelParameter?:string};
export type VolShockScopeKey={surfaceId:string;sliceId:string;basis:VolSurfaceShockBasis;parameter?:string;collinearWithBasis?:string|null};

export function parseVolShockMode(mode:string,target:AnyVolShockTarget|undefined):{basis:'absolute'|'relative';parameter?:undefined;spec?:undefined}|{basis:'model_parameter';parameter:string;spec:VolModelParameterOffer}|null{
 if(mode==='absolute'||mode==='relative')return {basis:mode};
 if(mode.startsWith('param:')&&target&&!isCurveVolTarget(target)){
  const name=mode.slice('param:'.length);
  const spec=target.modelParameters?.find(p=>p.name===name);
  if(spec)return {basis:'model_parameter',parameter:spec.name,spec};
 }
 return null;
}

function resolveVolTarget(target:AnyVolShockTarget,subScopeId?:string):{ref:VolSurfaceTargetRef;slice?:VolSurfaceSliceOffer;bucket?:CurveVolBucketOffer}{
 if(!subScopeId)return {ref:cloneRead(target.target)};
 if(isCurveVolTarget(target)){
  const bucket=target.buckets?.find(b=>b.id===subScopeId);
  if(!bucket)throw Error('Choose an available monthly volatility bucket for this curve.');
  return {ref:cloneRead(bucket.target),bucket};
 }
 const slice=target.slices?.find(s=>s.id===subScopeId);
 if(!slice)throw Error('Choose an available expiry slice for this bound volatility surface.');
 return {ref:cloneRead(slice.target),slice};
}

export function volSurfaceShockConflict(existing:readonly VolShockScopeKey[],candidate:VolShockScopeKey):string|null{
 if(existing.some(b=>b.surfaceId===candidate.surfaceId&&b.sliceId===candidate.sliceId&&b.basis===candidate.basis&&(b.parameter??'')===(candidate.parameter??'')))
  return 'That volatility target, scope, and shock kind is already in this scenario.';
 const sameScope=existing.filter(b=>b.surfaceId===candidate.surfaceId&&b.sliceId===candidate.sliceId);
 if(sameScope.some(b=>b.collinearWithBasis===candidate.basis)
  ||!!candidate.collinearWithBasis&&sameScope.some(b=>b.basis===candidate.collinearWithBasis))
  return 'A model parameter collinear with a parallel surface shift on the same scope cannot be combined with that parallel shock.';
 return null;
}

export function scenarioShift(target:ScenarioTarget|undefined,size:string,convention:string,bucket?:{from:string;to:string}):ScenarioShift{
 if(!target)throw Error('Choose an available scenario target.');
 const factor=cloneRead(target.factor);
 if(target.kind==='delivery_bucket'){
  if(!bucket?.from||!bucket.to)throw Error('Enter the delivery start and exclusive end for this bucket.');
  factor.target={...factor.target,from:bucket.from,to:bucket.to};
 }
 return {factor,size,convention};
}
export function volSurfaceBump(
 target:AnyVolShockTarget|undefined,
 mode:string,
 size:string,
 conventions:VolSurfaceBumpConventions|undefined,
 sliceId?:string,
):VolSurfaceBump{
 if(!target)throw Error('Choose an available volatility surface or curve volatility target.');
 const parsed=parseVolShockMode(mode,target);
 if(!parsed)throw Error('Choose the volatility shock basis or model parameter.');
 const {ref,slice}=resolveVolTarget(target,sliceId);
 if(parsed.basis==='model_parameter'){
  if(isCurveVolTarget(target))throw Error('Model-parameter shocks apply only to bound listed option surfaces.');
  if(slice&&!slice.fitted)throw Error('Model-parameter volatility shocks require a fitted expiry slice.');
  if(!slice&&target.allActiveSlicesFitted===false)throw Error('Whole-surface model-parameter volatility shocks require every active expiry slice to be fitted.');
 }
 const trimmed=size.trim();
 if(!trimmed){
  if(parsed.basis==='model_parameter')throw Error(`Enter a positive bump for ${parsed.spec.label} (strictly below ${parsed.spec.maxBumpSize}).`);
  throw Error(parsed.basis==='relative'?'Enter a positive relative volatility bump (for example 0.05 for 5% of vol).':'Enter a positive absolute volatility bump (for example 0.01 for 1 vol pt).');
 }
 const convention=parsed.basis==='model_parameter'?conventions?.modelParameter:conventions?.[parsed.basis];
 if(!convention)throw Error('The risk catalog did not offer a volatility bump convention for this shock kind.');
 return parsed.basis==='model_parameter'
  ?{target:ref,basis:'model_parameter',size:trimmed,convention,parameter:parsed.parameter}
  :{target:ref,basis:parsed.basis,size:trimmed,convention};
}
/** A blank override explicitly selects the source policy; the server resolves its amount. */
export function selectedVolSurfaceBump(target:AnyVolShockTarget|undefined,mode:string,size:string,conventions:VolSurfaceBumpConventions|undefined,sliceId?:string):VolSurfaceBump{
 if(size.trim()||mode.startsWith('param:'))return {...volSurfaceBump(target,mode,size,conventions,sliceId),settings:{version:'configured_volatility_risk_v1',selection:'override'}};
 if(!target)throw Error('Choose an available volatility surface or curve volatility target.');
 if(mode!=='absolute'&&mode!=='relative')throw Error('Choose the configured volatility shock convention.');
 const convention=conventions?.[mode];
 if(!convention)throw Error('The risk catalog did not offer that volatility convention.');
 return {target:resolveVolTarget(target,sliceId).ref,basis:mode,size:'',convention,settings:{version:'configured_volatility_risk_v1',selection:'configured'}};
}
export function volSurfaceShift(
 target:AnyVolShockTarget|undefined,
 mode:string,
 size:string,
 conventions:VolSurfaceStressConventions|undefined,
 sliceId?:string,
):VolSurfaceShift{
 if(!target)throw Error('Choose an available volatility surface or curve volatility target.');
 const parsed=parseVolShockMode(mode,target);
 if(!parsed)throw Error('Choose the volatility stress convention or model parameter.');
 const {ref,slice}=resolveVolTarget(target,sliceId);
 if(parsed.basis==='model_parameter'){
  if(isCurveVolTarget(target))throw Error('Model-parameter stresses apply only to bound listed option surfaces.');
  if(slice&&!slice.fitted)throw Error('Model-parameter volatility stresses require a fitted expiry slice.');
  if(!slice&&target.allActiveSlicesFitted===false)throw Error('Whole-surface model-parameter volatility stresses require every active expiry slice to be fitted.');
 }
 const trimmed=size.trim();
 if(!trimmed){
  if(parsed.basis==='model_parameter')throw Error(`Enter a signed additive shift for ${parsed.spec.label} (for example 0.05 or -0.05).`);
  throw Error(parsed.basis==='relative'?'Enter a signed relative volatility shift above -1 (for example 0.05 or -0.05).':'Enter a signed absolute volatility shift (for example 0.02 or -0.02).');
 }
 const convention=parsed.basis==='model_parameter'?conventions?.modelParameter:conventions?.[parsed.basis];
 if(!convention)throw Error('The risk catalog did not offer a volatility stress convention for this shock kind.');
 return parsed.basis==='model_parameter'
  ?{target:ref,size:trimmed,convention,parameter:parsed.parameter}
  :{target:ref,size:trimmed,convention};
}

const rejectedRiskAdmissions=new Set(['risk_settings','risk_settings_admission','risk_settings_override','risk_settings_missing','risk_settings_conflict','risk_settings_invalid','risk_settings_receipt','risk_hybrid_policy','risk_pca_hybrid_qualification','risk_pca_hybrid_policy','risk_pca_hybrid_numeric','risk_monte_carlo_policy','risk_monte_carlo_scope','risk_monte_carlo_history','risk_monte_carlo_capacity','risk_monte_carlo_covariance','risk_monte_carlo_numeric','risk_monte_carlo_exposures','risk_monte_carlo_input','risk_parametric_numeric','risk_result_limit','risk_historical_input','risk_statistical_history','risk_historical_scope','risk_historical_policy','risk_historical_samples','risk_historical_exposures','risk_historical_comparison','risk_historical_capacity','request_format','request_too_large','request_token','access_denied','risk_context','risk_job_context','risk_job_conflict','risk_factor','risk_bump','risk_stress','scenario_shift','scenario_coordinate','scenario_target','scenario_bucket','scenario_volatility','vol_surface_shock_policy','vol_surface_shock_collinear','vol_model_param','vol_model_param_unfitted','vol_dynamics','vol_dynamics_policy','vol_dynamics_wing_rule_missing','vol_dynamics_unfitted','vol_dynamics_wing_refused','vol_dynamics_nonpositive','curve_vol_surface_bound_target','curve_vol_surface_binding_missing','curve_vol_surface_binding_stale','vol_surface_slice_missing','vol_surface_slice_ambiguous','vol_surface_atm_unfitted','vol_surface_atm_nonpositive','unit_mismatch','risk_position','risk_convention','risk_policy','risk_detail','numeric_format','numeric_range','futures_context','portfolio_context','portfolio_policy','swap_risk_model','blotter_view','risk_joint_contract','risk_joint_input','risk_scenario_capacity','risk_size','risk_sensitivity','risk_axis_input','risk_job_run','risk_parametric_policy','risk_parametric_scope','risk_parametric_delta','risk_parametric_capacity','risk_parametric_input','risk_history_capture','risk_capture_capacity','risk_history_manifest','risk_history_policy','risk_history_calendar','risk_history_clock','risk_history_capacity','risk_history_window']);
export function knownRiskRejection(code:string|undefined):boolean{return !!code&&rejectedRiskAdmissions.has(code);}
