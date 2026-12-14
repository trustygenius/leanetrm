import {friendly} from './market-view.js';

export type BatteryExtrinsicModelDescriptor={
 model:string;
 kind:'supplied_plan'|'extrinsic';
 dayCount:string|null;
 numericalPolicy:string|null;
 maxMeanReversionRate?:string;
 maxFactorWeight?:string;
 minSocLevels?:number;
 maxSocLevels?:number;
 minThroughputLevels?:number;
 maxThroughputLevels?:number;
 minPaths?:number;
 maxPaths?:number;
 basisOrders?:number[];
 spreadOptionModels?:string[];
 maxCorrelationDecayPerHour?:string;
 basketPairingPolicies?:string[];
 degradationModes?:string[];
 degradationBases?:string[];
 degradationValuationModes?:string[];
 maxDegradationCostPerMwh?:string;
};

export type BatteryDegradationView={
 mode:string;
 costPerMwh:string|null;
 basis:string|null;
 valuationMode:string|null;
};

export type BatteryFacilitySummaryView={
 maxChargeMw:string;
 maxDischargeMw:string;
 minSocMwh:string;
 maxSocMwh:string;
 openingSocMwh:string;
 openingThroughputMwh:string;
 terminalMinSocMwh:string;
 terminalMaxSocMwh:string;
 chargeEfficiency:string;
 dischargeEfficiency:string;
 throughputPolicy:string;
 maximumThroughputMwh:string|null;
 intervalMinutes:number;
 dischargeCurve:string|null;
 chargeCurve:string|null;
 variableCostPerMwh:string;
};

export type BatteryActiveValuationPolicy={
 policyId:string;
 revision:number;
 model:string;
 parameters:Record<string,unknown>|null;
 reason:string;
 effectiveAt:string;
 publicationOrder:number;
};

export type BatteryExtrinsicVolatilitySource={
 role:string;
 curve:string;
 sourceMode:string;
 productCode:string|null;
 monthlyVolatilities:{month:string;volatility:string|null;sourceKind:string|null}[];
};

export type BatteryExtrinsicCorrelationSource={
 firstCurve:string;
 secondCurve:string;
 month:string;
 correlation:string|null;
};

export type BatteryExtrinsicExpectedInterval={
 start:string;
 end:string;
 operatingDate:string;
 hourBeginning:number;
 minute:number;
 availableFraction:string;
 expectedChargeMw:string;
 expectedDischargeMw:string;
 expectedChargeMwh:string;
 expectedDischargeMwh:string;
 expectedOpeningSocMwh:string;
 expectedClosingSocMwh:string;
 expectedThroughputMwh:string;
 expectedDegradationCost:string;
 forwardDischargePrice:string;
 forwardChargePrice:string;
 dischargeVolatility:string;
 chargeVolatility:string;
 chargeDischargeCorrelation:string;
};

export type BatterySpreadBasketLegView={
 chargeIntervalIndex:number;
 chargeStart:string;
 dischargeIntervalIndex:number;
 dischargeStart:string;
 isReverseCycle:boolean;
 internalEnergyMwh:string;
 gridChargeMwh:string;
 gridDischargeMwh:string;
 forwardDischargePrice:string;
 forwardChargePrice:string;
 effectiveStrike:string;
 pairCorrelation:string;
 yearsToExercise:string;
 intrinsicUnitValue:string;
 optionUnitValue:string;
 extrinsicUnitValue:string;
 extrinsicContribution:string;
};

export type BatteryExtrinsicCurveGreek={
 role:string;
 curve:string;
 priceUnit:string;
 bumpSize:string;
 delta:string;
 gamma:string;
 upPnl:string;
 downPnl:string;
};

export type BatteryExtrinsicVegaRow={
 curve:string;
 curves?:string[];
 month:string|null;
 underlyingCode:string|null;
 bumpSize:string;
 vega:string;
 upPnl:string;
 downPnl:string;
};

export type BatteryExtrinsicGreekRefusal={
 target:string;
 curves?:string[];
 month?:string|null;
 kind:string;
 code:string;
 message:string;
};

export type BatteryExtrinsicGreeksView={
 priceBumpSize:string;
 volatilityBumpSize:string;
 dischargeUnit:string;
 chargeUnit:string;
 currency:string;
 curves:BatteryExtrinsicCurveGreek[];
 parallelVegas:BatteryExtrinsicVegaRow[];
 monthlyVegas:BatteryExtrinsicVegaRow[];
 refusals:BatteryExtrinsicGreekRefusal[];
};

export type BatteryExtrinsicWork={
 intervals:number;
 socLevels:number;
 throughputLevels:number;
 peakPhysicalStates:number;
 totalPhysicalStates:number;
 latticeEpochs:number;
 leadQuadratureNodes:number;
 maxMarketNodesPerEpoch:number;
 totalEvaluatedStates:number;
 pathCount:number;
 basisOrder:number;
 spreadBasketLegs:number;
};

export type BatteryExtrinsicValuationView={
 tradeId:string;
 context?:{contextId:string;effectiveOn:string;knownAt:string}|null;
 model:string;
 dayCount:string;
 numericalPolicy:string;
 measure:string;
 measureLabel:string;
 currency:string;
 dischargeUnit:string;
 chargeUnit:string;
 degradation:BatteryDegradationView;
 facilitySummary:BatteryFacilitySummaryView;
 totalPresentValue:string;
 totalPresentValueExact:string;
 intrinsicPresentValue:string;
 intrinsicPresentValueExact:string;
 extrinsicValue:string;
 extrinsicValueExact:string;
 suppliedPlanPresentValue:string;
 suppliedPlanPresentValueExact:string;
 accessFeePresentValue:string;
 accessFeePresentValueExact:string;
 operatingPresentValue:string;
 operatingPresentValueExact:string;
 intrinsicOperatingPresentValue:string;
 intrinsicOperatingPresentValueExact:string;
 suppliedOperatingPresentValue:string;
 suppliedOperatingPresentValueExact:string;
 expectedDegradationCost:string;
 expectedDegradationCostExact:string;
 intrinsicDegradationCost:string;
 intrinsicDegradationCostExact:string;
 expectedTotalChargeMwh:string;
 expectedTotalDischargeMwh:string;
 expectedTotalThroughputMwh:string;
 expectedFullCycleEquivalents:string;
 expectedClosingSocMwh:string;
 volatilitySources:BatteryExtrinsicVolatilitySource[];
 correlationSources:BatteryExtrinsicCorrelationSource[];
 expectedIntervals:BatteryExtrinsicExpectedInterval[];
 spreadBasket:BatterySpreadBasketLegView[];
 greeks:BatteryExtrinsicGreeksView|null;
 work:BatteryExtrinsicWork;
};

export const batteryModelNames:Readonly<Record<string,string>>={
 battery_supplied_plan_v1:'Supplied dispatch plan (static)',
 battery_1f_ou_lattice_dp_v1:'1-Factor arithmetic OU lattice DP',
 battery_2f_lsmc_v1:'2-Factor short/long Monte Carlo (LSMC)',
 battery_rolling_intrinsic_spread_v1:'Rolling intrinsic + spread option basket',
};

export const batteryModelLabel=(code:string)=>batteryModelNames[code]??friendly(code);

export const batteryNumericalPolicyNames:Readonly<Record<string,string>>={
 battery_1f_ou_lattice_dp_exact_v1:'1-Factor forward-calibrated arithmetic OU trinomial lattice DP',
 battery_2f_lsmc_antithetic_v1:'2-Factor short/long antithetic out-of-sample LSMC',
 battery_rolling_intrinsic_spread_exact_v1:'Deterministic Bellman DP + capacity-conserving spread option basket',
};

export const batteryDayCountNames:Readonly<Record<string,string>>={
 act_365_fixed:'Actual/365 Fixed',
 act_365_fixed_instant_v1:'Actual/365 Fixed',
};

export const batteryDegradationModeNames:Readonly<Record<string,string>>={
 none_v1:'No marginal cycling wear',
 linear_throughput_v1:'Linear cycling wear cost',
};

export const batteryDegradationBasisNames:Readonly<Record<string,string>>={
 grid_charge_plus_discharge:'Grid charge + discharge (MWh)',
 discharged_energy:'Grid discharged energy (MWh)',
 full_cycle_equivalent:'Full-cycle equivalent (MWh)',
};

export const batteryDegradationValuationModeNames:Readonly<Record<string,string>>={
 deduct_from_pv:'Deduct wear from PV (owner economics)',
 dispatch_hurdle_only:'Dispatch hurdle only (contractual cash PV)',
};

export const batterySpreadOptionModelNames:Readonly<Record<string,string>>={
 bachelier_normal_v1:'Bachelier normal spread option',
 kirk_lognormal_v1:'Kirk lognormal spread option',
};

export const batteryBasketPairingNames:Readonly<Record<string,string>>={
 intraday_greedy_envelope_v1:'Capacity & SoC envelope greedy pairing',
};

export const batteryThroughputPolicyNames:Readonly<Record<string,string>>={
 uncapped:'Uncapped grid throughput',
 grid_charge_plus_discharge:'Cumulative grid charge + discharge cap',
};

export const batteryCurveRoleNames:Readonly<Record<string,string>>={
 energy:'Power (charge & discharge)',
 discharge:'Discharging power',
 charge:'Charging power',
};

export const batteryVolatilitySourceModeNames:Readonly<Record<string,string>>={
 direct_curve_marks_v1:'Direct monthly curve marks',
 listed_surface_atm_v1:'Certified listed-option surface (ATM forward)',
};

export const batteryVolatilitySourceKindNames:Readonly<Record<string,string>>={
 curve_term_structure_v1:'Monthly curve mark',
 surface_atm_forward_v1:'Fitted option surface (ATM forward)',
};

export type BatteryPolicyFormInput={
 model:string;
 meanReversionRate:string;
 shortMeanReversionRate:string;
 longMeanReversionRate:string;
 shortFactorWeight:string;
 longFactorWeight:string;
 shortLongCorrelation:string;
 socLevels:string;
 throughputLevels:string;
 pathCount:string;
 seed:string;
 basisOrder:string;
 spreadOptionModel:string;
 correlationDecayRatePerHour:string;
 basketPairingPolicy:string;
 degradationMode:string;
 degradationCostPerMwh:string;
 degradationBasis:string;
 degradationValuationMode:string;
};

export type BuiltBatteryPolicy=
 | {ok:true;model:string;parameters:Record<string,unknown>|null}
 | {ok:false;message:string};

const DECIMAL=/^-?[0-9]+(?:\.[0-9]{1,18})?$/;
const INT=/^-?(?:0|[1-9][0-9]*)$/;
const MAX_SAFE_SEED=9_007_199_254_740_991;

function parseDecimal(raw:string,label:string,min:number,max:number):{ok:true;text:string;value:number}|{ok:false;message:string}{
 const text=raw.trim();
 if(!text||!DECIMAL.test(text))return {ok:false,message:`Enter an exact decimal value for ${label}.`};
 const value=Number(text);
 if(!Number.isFinite(value)||value<min||value>max)return {ok:false,message:`${label} must be between ${min} and ${max}.`};
 return {ok:true,text,value};
}

function parseIntRange(raw:string,label:string,min:number,max:number):{ok:true;value:number}|{ok:false;message:string}{
 const text=raw.trim();
 if(!text||!INT.test(text))return {ok:false,message:`Enter a whole number for ${label}.`};
 const value=Number(text);
 if(!Number.isSafeInteger(value)||value<min||value>max)return {ok:false,message:`${label} must be a whole number between ${min} and ${max}.`};
 return {ok:true,value};
}

function buildDegradation(input:BatteryPolicyFormInput):{ok:true;value:Record<string,unknown>}|{ok:false;message:string}{
 const mode=input.degradationMode.trim();
 if(mode==='none_v1')return {ok:true,value:{mode:'none_v1'}};
 if(mode==='linear_throughput_v1'){
  const cost=parseDecimal(input.degradationCostPerMwh,'Cycling wear cost per MWh',0,10000);
  if(!cost.ok)return cost;
  const basis=input.degradationBasis.trim();
  if(!['grid_charge_plus_discharge','discharged_energy','full_cycle_equivalent'].includes(basis))
   return {ok:false,message:'Select a cycling degradation volume basis explicitly.'};
  const valMode=input.degradationValuationMode.trim();
  if(!['deduct_from_pv','dispatch_hurdle_only'].includes(valMode))
   return {ok:false,message:'Select whether cycling degradation deducts from PV or acts as a dispatch hurdle only.'};
  return {
   ok:true,
   value:{
    mode:'linear_throughput_v1',
    costPerMwh:cost.text,
    basis,
    valuationMode:valMode,
   },
  };
 }
 return {ok:false,message:'Select an explicit cycling degradation policy.'};
}

/**
 * Validates and builds the exact closed JSON parameters block for a battery valuation policy.
 * Zero silent defaults: every required model and degradation input must be explicitly supplied.
 */
export function buildBatteryPolicyPayload(input:BatteryPolicyFormInput):BuiltBatteryPolicy{
 const model=input.model.trim();
 if(!model)return {ok:false,message:'Select a valuation model explicitly.'};
 if(model==='battery_supplied_plan_v1')return {ok:true,model,parameters:null};

 const soc=parseIntRange(input.socLevels,'State-of-charge grid levels',5,65);
 if(!soc.ok)return soc;
 const tp=parseIntRange(input.throughputLevels,'Throughput grid levels',1,17);
 if(!tp.ok)return tp;
 const deg=buildDegradation(input);
 if(!deg.ok)return deg;

 if(model==='battery_1f_ou_lattice_dp_v1'){
  const alpha=parseDecimal(input.meanReversionRate,'Mean reversion rate',0,50);
  if(!alpha.ok)return alpha;
  return {
   ok:true,
   model,
   parameters:{
    meanReversionRate:alpha.text,
    socLevels:soc.value,
    throughputLevels:tp.value,
    degradation:deg.value,
   },
  };
 }

 if(model==='battery_2f_lsmc_v1'){
  const aS=parseDecimal(input.shortMeanReversionRate,'Short-factor mean reversion rate',0,50);
  if(!aS.ok)return aS;
  const aL=parseDecimal(input.longMeanReversionRate,'Long-factor mean reversion rate',0,50);
  if(!aL.ok)return aL;
  if(aS.value<aL.value)return {ok:false,message:'Short-factor mean reversion rate must be greater than or equal to long-factor mean reversion rate.'};
  const wS=parseDecimal(input.shortFactorWeight,'Short-factor weight',0,10);
  if(!wS.ok)return wS;
  const wL=parseDecimal(input.longFactorWeight,'Long-factor weight',0,10);
  if(!wL.ok)return wL;
  if(wS.value===0&&wL.value===0)return {ok:false,message:'At least one of short-factor weight or long-factor weight must be positive.'};
  const rho=parseDecimal(input.shortLongCorrelation,'Short–long factor correlation',-1,1);
  if(!rho.ok)return rho;
  if(aS.value===aL.value&&wS.value===wL.value&&rho.value===-1)
   return {ok:false,message:'Identical mean reversion rates and equal factor weights cannot use correlation −1 (factors cancel to zero variance).'};
  const paths=parseIntRange(input.pathCount,'Monte Carlo path count',64,16384);
  if(!paths.ok)return paths;
  if(paths.value%2!==0)return {ok:false,message:'Monte Carlo path count must be an even integer for exact antithetic pairing.'};
  const seedText=input.seed.trim();
  if(!seedText||!INT.test(seedText))return {ok:false,message:'Enter a whole-number deterministic RNG seed.'};
  const seedVal=Number(seedText);
  if(!Number.isSafeInteger(seedVal)||seedVal<-MAX_SAFE_SEED||seedVal>MAX_SAFE_SEED)
   return {ok:false,message:'Deterministic RNG seed must be a safe integer between -9007199254740991 and 9007199254740991.'};
  const basis=parseIntRange(input.basisOrder,'Regression basis order',1,2);
  if(!basis.ok)return basis;
  return {
   ok:true,
   model,
   parameters:{
    shortMeanReversionRate:aS.text,
    longMeanReversionRate:aL.text,
    shortFactorWeight:wS.text,
    longFactorWeight:wL.text,
    shortLongCorrelation:rho.text,
    socLevels:soc.value,
    throughputLevels:tp.value,
    pathCount:paths.value,
    seed:seedVal,
    basisOrder:basis.value,
    degradation:deg.value,
   },
  };
 }

 if(model==='battery_rolling_intrinsic_spread_v1'){
  const spModel=input.spreadOptionModel.trim();
  if(!['bachelier_normal_v1','kirk_lognormal_v1'].includes(spModel))
   return {ok:false,message:'Select a spread option model explicitly.'};
  const decay=parseDecimal(input.correlationDecayRatePerHour,'Inter-interval correlation decay (per hour)',0,10);
  if(!decay.ok)return decay;
  const pairing=input.basketPairingPolicy.trim();
  if(pairing!=='intraday_greedy_envelope_v1')
   return {ok:false,message:'Select the supported spread basket pairing policy explicitly.'};
  return {
   ok:true,
   model,
   parameters:{
    socLevels:soc.value,
    throughputLevels:tp.value,
    spreadOptionModel:spModel,
    correlationDecayRatePerHour:decay.text,
    basketPairingPolicy:pairing,
    degradation:deg.value,
   },
  };
 }

 return {ok:false,message:'Select a supported battery valuation model explicitly.'};
}

export function summarizeBatteryParameters(model:string,params:Record<string,unknown>|null):string{
 if(!params||model==='battery_supplied_plan_v1')return 'Static booked schedule';
 const parts:string[]=[];
 if(model==='battery_1f_ou_lattice_dp_v1'){
  parts.push(`α=${String(params.meanReversionRate??'—')}/yr`, `SoC=${String(params.socLevels??'—')}`, `TP=${String(params.throughputLevels??'—')}`);
 }else if(model==='battery_2f_lsmc_v1'){
  parts.push(
   `αS=${String(params.shortMeanReversionRate??'—')}, αL=${String(params.longMeanReversionRate??'—')}`,
   `w=${String(params.shortFactorWeight??'—')}/${String(params.longFactorWeight??'—')}`,
   `ρ=${String(params.shortLongCorrelation??'—')}`,
   `${String(params.pathCount??'—')} paths`,
   `deg ${String(params.basisOrder??'—')}`,
   `seed ${String(params.seed??'—')}`,
   `SoC=${String(params.socLevels??'—')}`,
   `TP=${String(params.throughputLevels??'—')}`,
  );
 }else if(model==='battery_rolling_intrinsic_spread_v1'){
  const sm=batterySpreadOptionModelNames[String(params.spreadOptionModel??'')]??friendly(String(params.spreadOptionModel??''));
  parts.push(sm, `λ=${String(params.correlationDecayRatePerHour??'—')}/h`, `SoC=${String(params.socLevels??'—')}`, `TP=${String(params.throughputLevels??'—')}`);
 }
 const deg=params.degradation as Record<string,unknown>|undefined;
 if(deg?.mode==='linear_throughput_v1'){
  const vm=deg.valuationMode==='dispatch_hurdle_only'?'hurdle':'deduct';
  const basis=deg.basis=== 'discharged_energy'?'dis':deg.basis==='full_cycle_equivalent'?'FCE':'grid';
  parts.push(`Wear ${String(deg.costPerMwh??'0')}/MWh (${basis}, ${vm})`);
 }else if(deg?.mode==='none_v1'){
  parts.push('No wear');
 }
 return parts.join(' · ');
}
