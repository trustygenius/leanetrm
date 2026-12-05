import {friendly,publicText,deliveryMonth} from './market-view.js';
import {valuationReason,type ValuationReason} from './valuation-status.js';

const lookup=(map:Readonly<Record<string,string>>,code:string|null|undefined):string=>{
 if(!code)return '—';
 return Object.hasOwn(map,code)?map[code]:friendly(code);
};

export const instrumentKindLabels:Readonly<Record<string,string>>={
 Future:'Future',
 FuturesOption:'Futures option',
 ClearedSwap:'Cleared swap',
};
export const accountClassLabels:Readonly<Record<string,string>>={
 CustomerSegregated:'Customer segregated',
 HouseProprietary:'House proprietary',
 Omnibus:'Omnibus',
 ClearedSwapsCustomer:'Cleared swaps customer',
};
export const marginComponentLabels:Readonly<Record<string,string>>={
 InitialMargin:'Initial margin',
 MaintenanceMargin:'Maintenance margin',
 VariationMargin:'Variation margin',
 IntermediaryAddOn:'Intermediary add-on',
 DeliveryAddOn:'Delivery add-on',
 ConcentrationAddOn:'Concentration add-on',
 LiquidityAddOn:'Liquidity add-on',
 OptionPremium:'Option premium',
};
export const marginResultKindLabels:Readonly<Record<string,string>>={
 InternalEstimate:'Internal estimate',
 ExternalMethodologyCalculation:'External methodology calculation',
 ExternalStatedRequirement:'Clearing-house stated requirement',
 QualifiedLocalReproduction:'Qualified local reproduction',
 SyntheticProxy:'Synthetic proxy',
};
export const marginMethodFamilyLabels:Readonly<Record<string,string>>={
 InternalScenarioScan:'Internal scenario scan',
 CmeSpanLegacy:'SPAN risk array',
 CmeSpan2:'CME SPAN 2',
 IceIrm:'ICE IRM',
 BilateralStandardizedSchedule:'BCBS–IOSCO standardized schedule',
};
export const positionReconciliationLabels:Readonly<Record<string,string>>={
 Matched:'Matched',
 QuantityMismatch:'Quantity mismatch',
 PriceMismatch:'Price mismatch',
 VariationMarginMismatch:'Variation margin mismatch',
 MissingInStatement:'Missing in statement',
 MissingInBook:'Missing in book',
};
export const reconciliationStatusLabels:Readonly<Record<string,string>>={
 Matched:'Matched',
 VarianceObserved:'Variance observed',
 CoverageIncomplete:'Coverage incomplete',
};
export const provenanceLabels:Readonly<Record<string,string>>={
 OfficialExchangeApi:'Official exchange feed',
 OperatorRetainedFile:'Operator-uploaded file',
 SyntheticProxy:'Offline test data (simulated)',
 OperatorSuppliedInputs:'Operator-supplied inputs',
};
export const settlementRoleLabels:Readonly<Record<string,string>>={
 daily_settlement:'Daily settlement',
 final_contract_settlement:'Final contract settlement',
 index_fixing:'Index fixing',
 DailySettlement:'Daily settlement',
 FinalContractSettlement:'Final contract settlement',
 IndexFixing:'Index fixing',
};
export const publicationStateLabels:Readonly<Record<string,string>>={
 preliminary:'Preliminary',
 final:'Final',
 Preliminary:'Preliminary',
 Final:'Final',
};
export const executionStatusLabels:Readonly<Record<string,string>>={
 New:'New',
 Amended:'Amended',
 Cancelled:'Cancelled',
 Bust:'Busted (cancelled)',
};
export const executionPositionEffectLabels:Readonly<Record<string,string>>={
 Open:'Opening',
 Close:'Closing',
};
export const intakeKindLabels:Readonly<Record<string,string>>={
 settlements:'Settlements',
 clearing_statements:'Clearing statements',
 trade_executions:'Trade executions',
};
export const connectorLabels:Readonly<Record<string,string>>={
 cme_settlement_prices:'CME settlement prices',
 ice_settlement_prices:'ICE settlement prices',
 cme_clearing_statements:'CME clearing statements',
 ice_clearing_statements:'ICE clearing statements',
 cme_stp_fixml:'CME STP (FIXML)',
 ice_stp_fix44:'ICE STP (FIX 4.4)',
 broker_drop_copy_json:'Broker drop-copy',
 operator_settlement_upload:'Operator settlement upload',
 operator_clearing_statement_upload:'Operator clearing statement upload',
 operator_execution_upload:'Operator execution upload',
};
export const clearingMethodLabels:Readonly<Record<string,string>>={
 SPAN:'SPAN',
 DAILY_MTM:'Daily mark-to-market',
 cme_span2_api_v1:'CME SPAN 2',
 cme_vm:'CME variation margin',
 ice_irm_v1:'ICE IRM',
 native_futures_execution_pnl:'Futures execution P&L',
 native_futures_pv_scenario_scan:'Futures PV scenario scan',
 span_clean_room_local:'16-scenario SPAN risk array',
 bilateral_standardized_schedule:'BCBS–IOSCO standardized schedule',
 cme_span2_proxy:'CME SPAN 2 proxy',
};
export const clearingProgramLabels:Readonly<Record<string,string>>={
 HOUSE:'House',
 ENERGY_SPAN2:'Energy SPAN 2',
};
export const marginExclusionReasonLabels:Readonly<Record<string,string>>={
 missing_direct_observation:'Missing market price at this close',
 margin_knowledge_cutoff:'Position unavailable at this knowledge cutoff',
 missing_observation:'Missing price at this close',
 source_expired:'Contract expired · awaiting settlement',
 market_inputs_missing:'Booked market inputs are unavailable at this close',
};

export const instrumentKindLabel=(code:string|null|undefined)=>lookup(instrumentKindLabels,code);
export const accountClassLabel=(code:string|null|undefined)=>lookup(accountClassLabels,code);
export const marginComponentLabel=(code:string|null|undefined)=>lookup(marginComponentLabels,code);
export const marginResultKindLabel=(code:string|null|undefined)=>lookup(marginResultKindLabels,code);
export const marginMethodFamilyLabel=(code:string|null|undefined)=>lookup(marginMethodFamilyLabels,code);
export const positionReconciliationLabel=(code:string|null|undefined)=>lookup(positionReconciliationLabels,code);
export const reconciliationStatusLabel=(code:string|null|undefined)=>lookup(reconciliationStatusLabels,code);
export const provenanceLabel=(code:string|null|undefined)=>lookup(provenanceLabels,code);
export const settlementRoleLabel=(code:string|null|undefined)=>lookup(settlementRoleLabels,code);
export const publicationStateLabel=(code:string|null|undefined)=>lookup(publicationStateLabels,code);
export const executionStatusLabel=(code:string|null|undefined)=>lookup(executionStatusLabels,code);
export const executionPositionEffectLabel=(code:string|null|undefined)=>lookup(executionPositionEffectLabels,code);
export const intakeKindLabel=(code:string|null|undefined)=>lookup(intakeKindLabels,code);
export const connectorLabel=(code:string|null|undefined)=>lookup(connectorLabels,code);
export const clearingMethodLabel=(code:string|null|undefined)=>lookup(clearingMethodLabels,code);
export const clearingProgramLabel=(code:string|null|undefined)=>lookup(clearingProgramLabels,code);

export function marginExclusionReasonLabel(code:string):string{
 if(Object.hasOwn(marginExclusionReasonLabels,code))return marginExclusionReasonLabels[code];
 try{return valuationReason(code as ValuationReason,'future');}catch{return friendly(code);}
}

/** Formats a pipe-delimited clearing contract key (EXCH|PROD|CONTRACT|YYYY-MM|KIND|RIGHT|STRIKE) for human reading. */
export function formatContractKeyLabel(key:string):string{
 const parts=key.split('|');
 if(parts.length<5)return publicText(key);
 const [,product,contract,maturity,kind,right,strike]=parts;
 const name=contract||product||key;
 const period=/^\d{4}-\d{2}$/.test(maturity)?deliveryMonth(maturity+'-01'):maturity;
 const kindText=kind?instrumentKindLabel(kind):'';
 const optionText=right&&strike?`${right} ${strike}`:'';
 const detail=[kindText,optionText].filter(Boolean).join(' · ');
 return `${name}${period?' · '+period:''}${detail?` (${detail})`:''}`;
}

export function permissionLabel(code:string):string{
 return code.replace(/([a-z\d])([A-Z])/g,'$1 $2').replace(/([A-Z])([A-Z][a-z])/g,'$1 $2').toLowerCase();
}

export const humanCode=(code:string|null|undefined):string=>code?friendly(code):'—';

/** Collapsible disclosure for internal UUIDs, SHA-256 digests and software/adapter versions. */
export function auditDetails(summaryText:string,rows:readonly (readonly [string,string|HTMLElement])[]):HTMLDetailsElement{
 const details=document.createElement('details');
 details.className='audit-details';
 const summary=document.createElement('summary');
 summary.textContent=summaryText;
 const list=document.createElement('dl');
 list.className='audit-details-facts';
 for(const [label,value] of rows){
  const dt=document.createElement('dt');dt.textContent=label;
  const dd=document.createElement('dd');
  if(typeof value==='string')dd.textContent=value;
  else dd.append(value);
  list.append(dt,dd);
 }
 details.append(summary,list);
 return details;
}
