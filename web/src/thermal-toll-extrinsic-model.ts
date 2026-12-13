// Pure presentation-model label maps and closed payload builder for extrinsic thermal
// power tolling valuation (D577). No DOM dependencies; every valuation, Greek, expected
// hourly dispatch profile, and refusal comes from the managed backend.

export type ThermalExtrinsicModelDescriptor={
 model:string;
 kind:'supplied_plan'|'extrinsic';
 dayCount:string|null;
 numericalPolicy:string|null;
 maxMeanReversionRate?:string;
 minDispatchLevels?:number;
 maxDispatchLevels?:number;
 minPaths?:number;
 maxPaths?:number;
 basisOrders?:number[];
};

export type ThermalActiveValuationPolicy={
 policyId:string;
 revision:number;
 model:string;
 parameters:Record<string,unknown>|null;
 reason:string;
 effectiveAt:string;
 publicationOrder:number;
};

export type ThermalExtrinsicVolatilitySource={
 curve:string;
 sourceMode:string;
 productCode:string|null;
 monthlyVolatilities:{month:string;volatility:string|null;sourceKind:string|null}[];
};

export type ThermalExtrinsicCorrelationSource={
 firstCurve:string;
 secondCurve:string;
 month:string;
 correlation:string|null;
};

export type ThermalExtrinsicExpectedInterval={
 start:string;
 end:string;
 operatingDate:string;
 hourBeginning:number;
 minute:number;
 expectedOutputMw:string;
 expectedEnergyMwh:string;
 expectedFuel:string;
 expectedOnlineProbability:string;
 expectedStartProbability:string;
 availableMw:string;
 forwardPowerPrice:string;
 forwardFuelPrice:string;
 forwardSparkSpread:string;
 powerVolatility:string;
 fuelVolatility:string;
 powerFuelCorrelation:string;
};

export type ThermalExtrinsicGreekRefusal={
 target:string;
 kind:string;
 code:string;
 message:string;
};

export type ThermalExtrinsicGreeks={
 powerBumpSize:string;
 fuelBumpSize:string;
 volatilityBumpSize:string;
 powerUnit:string;
 fuelUnit:string;
 currency:string;
 curves:{role:string;curve:string;priceUnit:string;bumpSize:string;delta:string;gamma:string;upPnl:string;downPnl:string}[];
 parallelVegas:{curve:string;curves?:string[];month:string|null;underlyingCode:string|null;bumpSize:string;vega:string;upPnl:string;downPnl:string}[];
 monthlyVegas:{curve:string;curves?:string[];month:string|null;underlyingCode:string|null;bumpSize:string;vega:string;upPnl:string;downPnl:string}[];
 refusals?:ThermalExtrinsicGreekRefusal[];
};

export type ThermalExtrinsicWork={
 intervals:number;
 dispatchLevels:number;
 peakPhysicalStates:number;
 totalPhysicalStates:number;
 latticeEpochs:number;
 leadQuadratureNodes:number;
 maxMarketNodesPerEpoch:number;
 totalEvaluatedStates:number;
 pathCount:number;
 basisOrder:number;
};

export type ThermalExtrinsicValuationView={
 tradeId:string;
 model:string;
 dayCount:string;
 numericalPolicy:string;
 measure:string;
 measureLabel:string;
 currency:string;
 powerUnit:string;
 fuelUnit:string;
 fuelQuantityBasis:string;
 heatRate:string;
 variableCostPerMwh:string;
 totalPresentValue:string;
 totalPresentValueExact:string;
 intrinsicPresentValue:string;
 intrinsicPresentValueExact:string;
 extrinsicValue:string;
 extrinsicValueExact:string;
 suppliedPlanPresentValue:string;
 suppliedPlanPresentValueExact:string;
 accessFeePresentValue:string;
 operatingPresentValue:string;
 intrinsicOperatingPresentValue:string;
 expectedTotalEnergyMwh:string;
 expectedTotalFuel:string;
 expectedTotalStarts:string;
 volatilitySources:ThermalExtrinsicVolatilitySource[];
 correlationSources:ThermalExtrinsicCorrelationSource[];
 expectedIntervals:ThermalExtrinsicExpectedInterval[];
 greeks:ThermalExtrinsicGreeks|null;
 work:ThermalExtrinsicWork;
};

export const thermalValuationModelNames:Readonly<Record<string,string>>={
 thermal_toll_supplied_plan_v1:'Supplied dispatch plan (static)',
 thermal_toll_2f_lattice_dp_v1:'2-Factor correlated lattice DP',
 thermal_toll_2f_lsmc_v1:'2-Factor correlated Monte Carlo (LSMC)',
 thermal_toll_1f_spark_lattice_dp_v1:'1-Factor spark-spread lattice DP',
};

export const thermalDayCountNames:Readonly<Record<string,string>>={
 act_365_fixed_instant_v1:'Actual/365 Fixed',
 actual_365_fixed_v1:'Actual/365 Fixed',
};

export const thermalNumericalPolicyNames:Readonly<Record<string,string>>={
 thermal_toll_2f_lattice_dp_exact_v1:'2-Factor correlated recombining lattice DP',
 thermal_toll_2f_lsmc_antithetic_v1:'Antithetic seeded Monte Carlo regression',
 thermal_toll_1f_spark_lattice_dp_exact_v1:'1-Factor arithmetic spark-spread trinomial lattice DP',
};

export const thermalFuelBasisNames:Readonly<Record<string,string>>={
 guaranteed:'Contract guaranteed fuel',
 consumption:'Modeled consumption fuel',
};

export const thermalCurveRoleNames:Readonly<Record<string,string>>={
 power:'Power output',
 fuel:'Fuel input',
};

export const thermalVolatilitySourceModeNames:Readonly<Record<string,string>>={
 direct_curve_marks_v1:'Direct monthly curve volatility marks',
 listed_surface_atm_v1:'Certified listed-option surface (ATM forward)',
};

export const thermalVolatilitySourceKindNames:Readonly<Record<string,string>>={
 curve_term_structure_v1:'Curve volatility mark',
 surface_atm_forward_v1:'ATM listed-option surface',
};

export function thermalModelLabel(model:string):string{
 return thermalValuationModelNames[model]??'Custom valuation model';
}

export type ThermalExtrinsicBuildResult={ok:true;model:string;parameters:Record<string,unknown>|null}|{ok:false;message:string};

export function buildThermalPolicyPayload(
 model:string,
 inputs:{
  powerAlpha:string;
  fuelAlpha:string;
  sparkAlpha:string;
  dispatchLevels:string;
  pathCount:string;
  seed:string;
  basisOrder:string;
 },
):ThermalExtrinsicBuildResult{
 if(!model)return {ok:false,message:'Choose a valuation model.'};
 if(model==='thermal_toll_supplied_plan_v1')return {ok:true,model,parameters:null};

 const levelsRaw=inputs.dispatchLevels.trim();
 if(!/^[1-9]\d*$/.test(levelsRaw))return {ok:false,message:'Enter discrete dispatch output levels (integer from 2 to 9).'};
 const dispatchLevels=Number(levelsRaw);
 if(!Number.isSafeInteger(dispatchLevels)||dispatchLevels<2||dispatchLevels>9)
  return {ok:false,message:'Enter discrete dispatch output levels (integer from 2 to 9).'};

 if(model==='thermal_toll_2f_lattice_dp_v1'){
  const powerMeanReversionRate=inputs.powerAlpha.trim();
  const fuelMeanReversionRate=inputs.fuelAlpha.trim();
  if(!powerMeanReversionRate)return {ok:false,message:'Enter the annual power mean reversion rate.'};
  if(!fuelMeanReversionRate)return {ok:false,message:'Enter the annual fuel mean reversion rate.'};
  return {ok:true,model,parameters:{powerMeanReversionRate,fuelMeanReversionRate,dispatchLevels}};
 }

 if(model==='thermal_toll_2f_lsmc_v1'){
  const powerMeanReversionRate=inputs.powerAlpha.trim();
  const fuelMeanReversionRate=inputs.fuelAlpha.trim();
  const pathsRaw=inputs.pathCount.trim(),seedRaw=inputs.seed.trim(),basisRaw=inputs.basisOrder.trim();
  if(!powerMeanReversionRate)return {ok:false,message:'Enter the annual power mean reversion rate.'};
  if(!fuelMeanReversionRate)return {ok:false,message:'Enter the annual fuel mean reversion rate.'};
  if(!/^[1-9]\d*$/.test(pathsRaw))return {ok:false,message:'Enter an even integer path count (64 to 16,384).'};
  const pathCount=Number(pathsRaw);
  if(!Number.isSafeInteger(pathCount)||pathCount<64||pathCount>16384||pathCount%2!==0)
   return {ok:false,message:'Enter an even integer path count (64 to 16,384).'};
  if(!/^-?(?:0|[1-9]\d*)$/.test(seedRaw))return {ok:false,message:'Enter a safe integer deterministic seed.'};
  const seed=Number(seedRaw);
  if(!Number.isSafeInteger(seed))return {ok:false,message:'Deterministic seed must be a safe integer within ±9,007,199,254,740,991.'};
  if(basisRaw!=='1'&&basisRaw!=='2')return {ok:false,message:'Choose the regression basis order (Linear or Quadratic).'};
  return {
   ok:true,
   model,
   parameters:{
    powerMeanReversionRate,
    fuelMeanReversionRate,
    dispatchLevels,
    pathCount,
    seed,
    basisOrder:Number(basisRaw),
   },
  };
 }

 if(model==='thermal_toll_1f_spark_lattice_dp_v1'){
  const meanReversionRate=inputs.sparkAlpha.trim();
  if(!meanReversionRate)return {ok:false,message:'Enter the annual spark-spread mean reversion rate.'};
  return {ok:true,model,parameters:{meanReversionRate,dispatchLevels}};
 }

 return {ok:false,message:'Select a supported thermal tolling valuation model.'};
}

export function summarizeThermalParameters(model:string,params:Record<string,unknown>|null):string{
 if(!params||model==='thermal_toll_supplied_plan_v1')return 'Static booked dispatch schedule';
 const parts:string[]=[];
 if(model==='thermal_toll_2f_lattice_dp_v1'){
  parts.push(`αP=${String(params.powerMeanReversionRate??'—')}/yr`,`αF=${String(params.fuelMeanReversionRate??'—')}/yr`,`${String(params.dispatchLevels??'—')} levels`);
 }else if(model==='thermal_toll_2f_lsmc_v1'){
  parts.push(`αP=${String(params.powerMeanReversionRate??'—')}/yr`,`αF=${String(params.fuelMeanReversionRate??'—')}/yr`,`${String(params.pathCount??'—')} paths`,`${String(params.dispatchLevels??'—')} levels`);
 }else if(model==='thermal_toll_1f_spark_lattice_dp_v1'){
  parts.push(`αS=${String(params.meanReversionRate??'—')}/yr`,`${String(params.dispatchLevels??'—')} levels`);
 }
 return parts.join(' · ');
}
