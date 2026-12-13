// Pure presentation-model label maps, month-pair helpers, and closed payload builder for
// commercial gas storage extrinsic valuation (D576). No DOM dependencies; every calculation,
// Greek, replicating basket, and refusal comes from the managed backend.

export type ExtrinsicModelDescriptor={
 model:string;
 kind:'plan'|'extrinsic';
 dayCount:string|null;
 numericalPolicy:string|null;
 maxMeanReversionRate?:string;
 minPaths?:number;
 maxPaths?:number;
 basisOrders?:number[];
 maxFactorWeight?:string;
 spreadOptionModels?:string[];
 correlationPolicies?:string[];
 basketPairingPolicies?:string[];
 maxCorrelationDecayRate?:string;
};

export type ActiveValuationPolicy={
 policyId:string;
 revision:number;
 model:string;
 parameters:Record<string,unknown>|null;
 reason:string;
 effectiveAt:string;
 publicationOrder:number;
};

export type ExtrinsicVolatilitySource={
 curve:string;
 sourceMode:string;
 productCode:string|null;
 monthlyVolatilities:{month:string;volatility:string|null;sourceKind:string|null}[];
};

export type ExtrinsicExpectedDay={
 gasDay:string;
 opening:string;
 closing:string;
 injection:string;
 withdrawal:string;
 forwardInjectionPrice:string;
 forwardWithdrawalPrice:string;
 injectionVolatility:string;
 withdrawalVolatility:string;
};

export type ExtrinsicCsoLeg={
 injectionMonth:string;
 withdrawalMonth:string;
 allocatedQuantity:string;
 injectionForward:string;
 withdrawalForward:string;
 injectionVolatility:string;
 withdrawalVolatility:string;
 correlation:string;
 yearsToExpiry:string;
 optionUnitValue:string;
 intrinsicUnitValue:string;
 timeUnitValue:string;
 extrinsicContribution:string;
};

export type ExtrinsicGreekRefusal={
 target:string;
 kind:string;
 code:string;
 message:string;
};

export type ExtrinsicGreeks={
 priceBumpSize:string;
 volatilityBumpSize:string;
 priceUnit:string;
 currency:string;
 curves:{curve:string;bumpSize:string;delta:string;gamma:string;upPnl:string;downPnl:string}[];
 parallelVegas:{curve:string;curves?:string[];month:string|null;underlyingCode:string|null;bumpSize:string;vega:string;upPnl:string;downPnl:string}[];
 monthlyVegas:{curve:string;curves?:string[];month:string|null;underlyingCode:string|null;bumpSize:string;vega:string;upPnl:string;downPnl:string}[];
 refusals?:ExtrinsicGreekRefusal[];
};

export type ExtrinsicWork={
 gasDays:number;
 inventoryLevels:number;
 priceSteps:number;
 maximumPriceNodes:number;
 decisionStates:number;
 paths:number;
 csoPairsEvaluated:number;
 csoPairsAllocated:number;
};

export type ExtrinsicValuationView={
 tradeId:string;
 model:string;
 dayCount:string;
 numericalPolicy:string;
 measure:string;
 measureLabel:string;
 currency:string;
 unit:string;
 totalPresentValue:string;
 totalPresentValueExact:string;
 intrinsicPresentValue:string;
 intrinsicPresentValueExact:string;
 extrinsicValue:string;
 extrinsicValueExact:string;
 capacityChargePresentValue:string;
 operatingPresentValue:string;
 intrinsicOperatingPresentValue:string;
 volatilitySources:ExtrinsicVolatilitySource[];
 expectedDays:ExtrinsicExpectedDay[];
 csoBasket:ExtrinsicCsoLeg[];
 greeks:ExtrinsicGreeks|null;
 work:ExtrinsicWork;
};

export const storageValuationModelNames:Readonly<Record<string,string>>={
 gas_storage_plan_v1:'Deterministic plan in force',
 gas_storage_1f_trinomial_dp_v1:'1-Factor mean-reverting trinomial lattice',
 gas_storage_2f_lsmc_v1:'2-Factor Schwartz–Smith Monte Carlo (LSMC)',
 gas_storage_rolling_intrinsic_cso_v1:'Rolling intrinsic + calendar spread option basket',
};

export const spreadOptionModelNames:Readonly<Record<string,string>>={
 kirk_lognormal_v1:'Kirk log-normal spread option',
 bachelier_normal_v1:'Bachelier normal spread option',
};

export const correlationPolicyNames:Readonly<Record<string,string>>={
 exponential_decay_v1:'Exponential decay across delivery months',
 explicit_matrix_v1:'Explicit inter-month correlation matrix',
};

export const basketPairingNames:Readonly<Record<string,string>>={
 monthly_greedy_capacity_v1:'Monthly capacity-conserving greedy basket',
};

export const volatilitySourceModeNames:Readonly<Record<string,string>>={
 direct_curve_marks_v1:'Direct monthly curve volatility marks',
 listed_surface_atm_v1:'Certified listed-option surface (ATM forward)',
};

export const volatilitySourceKindNames:Readonly<Record<string,string>>={
 curve_term_structure_v1:'Curve volatility mark',
 surface_atm_forward_v1:'ATM listed-option surface',
};

export const dayCountNames:Readonly<Record<string,string>>={
 actual_365_fixed_v1:'Actual/365 Fixed',
 act_365_fixed_instant_v1:'Actual/365 Fixed (exact instants)',
};

export const numericalPolicyNames:Readonly<Record<string,string>>={
 gas_storage_1f_trinomial_dp_exact_v1:'Exact 1-factor trinomial lattice DP',
 gas_storage_2f_lsmc_antithetic_v1:'Antithetic seeded Monte Carlo regression',
 gas_storage_cso_lattice_decimal_v1:'Exact calendar spread option basket',
};

export function storageModelLabel(model:string):string{
 return storageValuationModelNames[model]??'Custom valuation model';
}

export function distinctDeliveryMonths(days:readonly {gas_day:string}[]):string[]{
 const seen=new Set<string>();
 for(const d of days)if(typeof d.gas_day==='string'&&d.gas_day.length>=7)seen.add(d.gas_day.slice(0,7));
 return [...seen].sort();
}

export function orderedMonthPairs(months:readonly string[]):[string,string][]{
 const pairs:[string,string][]=[];
 for(let i=0;i<months.length;i++)for(let j=i+1;j<months.length;j++)pairs.push([months[i],months[j]]);
 return pairs;
}

export type ExtrinsicBuildResult={ok:true;model:string;parameters:Record<string,unknown>|null}|{ok:false;message:string};

export function buildPolicyPayload(
 model:string,
 inputs:{
  step:string;
  alpha:string;
  shortWeight:string;
  longWeight:string;
  shortLongCorr:string;
  pathCount:string;
  seed:string;
  basisOrder:string;
  spreadModel:string;
  corrPolicy:string;
  decayRate:string;
  basketPolicy:string;
  pairCorrelations:readonly {firstMonth:string;secondMonth:string;correlation:string}[];
 },
):ExtrinsicBuildResult{
 if(!model)return {ok:false,message:'Choose a valuation model.'};
 if(model==='gas_storage_plan_v1')return {ok:true,model,parameters:null};
 const step=inputs.step.trim();
 if(!step)return {ok:false,message:'Enter the inventory step.'};
 if(model==='gas_storage_1f_trinomial_dp_v1'){
  const alpha=inputs.alpha.trim();
  if(!alpha)return {ok:false,message:'Enter the annual mean reversion rate.'};
  return {ok:true,model,parameters:{inventoryStep:step,meanReversionRate:alpha}};
 }
 if(model==='gas_storage_2f_lsmc_v1'){
  const alpha=inputs.alpha.trim(),wS=inputs.shortWeight.trim(),wL=inputs.longWeight.trim(),rho=inputs.shortLongCorr.trim();
  const pathsRaw=inputs.pathCount.trim(),seedRaw=inputs.seed.trim(),basisRaw=inputs.basisOrder.trim();
  if(!alpha)return {ok:false,message:'Enter the short-factor mean reversion rate.'};
  if(!wS||!wL)return {ok:false,message:'Enter both short and long factor weights.'};
  if(!rho)return {ok:false,message:'Enter the short/long factor correlation.'};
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
    inventoryStep:step,
    meanReversionRate:alpha,
    shortFactorWeight:wS,
    longFactorWeight:wL,
    shortLongCorrelation:rho,
    pathCount,
    seed,
    basisOrder:Number(basisRaw),
   },
  };
 }
 if(model==='gas_storage_rolling_intrinsic_cso_v1'){
  if(!inputs.spreadModel)return {ok:false,message:'Choose the calendar spread option model.'};
  if(!inputs.corrPolicy)return {ok:false,message:'Choose the inter-month correlation policy.'};
  if(!inputs.basketPolicy)return {ok:false,message:'Choose the basket capacity pairing policy.'};
  if(inputs.corrPolicy==='exponential_decay_v1'){
   const decay=inputs.decayRate.trim();
   if(!decay)return {ok:false,message:'Enter the annual correlation decay rate.'};
   return {
    ok:true,
    model,
    parameters:{
     inventoryStep:step,
     spreadOptionModel:inputs.spreadModel,
     correlationPolicy:inputs.corrPolicy,
     correlationDecayRate:decay,
     pairCorrelations:null,
     basketPairingPolicy:inputs.basketPolicy,
    },
   };
  }
  if(inputs.corrPolicy==='explicit_matrix_v1'){
   const cleaned:{firstMonth:string;secondMonth:string;correlation:string}[]=[];
   for(const p of inputs.pairCorrelations){
    const val=p.correlation.trim();
    if(!val)return {ok:false,message:`Enter the correlation between ${p.firstMonth} and ${p.secondMonth}.`};
    cleaned.push({firstMonth:p.firstMonth,secondMonth:p.secondMonth,correlation:val});
   }
   return {
    ok:true,
    model,
    parameters:{
     inventoryStep:step,
     spreadOptionModel:inputs.spreadModel,
     correlationPolicy:inputs.corrPolicy,
     correlationDecayRate:null,
     pairCorrelations:cleaned,
     basketPairingPolicy:inputs.basketPolicy,
    },
   };
  }
  return {ok:false,message:'Choose a supported inter-month correlation policy.'};
 }
 return {ok:false,message:'Choose a supported valuation model.'};
}

export function summarizeStorageParameters(model:string,params:Record<string,unknown>|null):string{
 if(!params||model==='gas_storage_plan_v1')return 'Deterministic plan in force';
 const parts:string[]=[];
 if(model==='gas_storage_1f_trinomial_dp_v1'){
  parts.push(`Step ${String(params.inventoryStep??'—')}`,`α=${String(params.meanReversionRate??'—')}/yr`);
 }else if(model==='gas_storage_2f_lsmc_v1'){
  parts.push(`Step ${String(params.inventoryStep??'—')}`,`α=${String(params.meanReversionRate??'—')}/yr`,`${String(params.pathCount??'—')} paths`);
 }else if(model==='gas_storage_rolling_intrinsic_cso_v1'){
  const sm=spreadOptionModelNames[String(params.spreadOptionModel??'')]??String(params.spreadOptionModel??'');
  parts.push(`Step ${String(params.inventoryStep??'—')}`,sm);
  if(params.correlationPolicy==='exponential_decay_v1')parts.push(`λ=${String(params.correlationDecayRate??'—')}/yr`);
  else if(params.correlationPolicy==='explicit_matrix_v1')parts.push('Explicit matrix');
 }
 return parts.join(' · ');
}
