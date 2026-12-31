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
 IsoPjmFtrCredit:'PJM FTR credit (clean-room)',
 IsoErcotCrrCredit:'ERCOT CRR credit (clean-room)',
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
 ngx_synth_settlements:'NGX (AECO) synthetic settlements',
 ice_eu_synth_settlements:'ICE Europe (NBP / TTF) synthetic settlements',
 eex_synth_settlements:'EEX power synthetic settlements',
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

// Supplied-plan quantities, operating resources and value terms of an operating facility, as the backend names them.
export const operatingQuantityLabels:Readonly<Record<string,string>>={
 grid_charge:'Grid charge',grid_discharge:'Grid discharge',opening_stored_energy:'Opening stored energy',closing_stored_energy:'Closing stored energy',
 cumulative_grid_throughput:'Cumulative grid throughput',stored_energy:'Stored energy',energy_output:'Energy output',guaranteed_fuel:'Guaranteed fuel',
 consumption_fuel:'Modeled consumption fuel',previous_output:'Previous output',physical_energy:'Physical energy',payment_energy:'Payment energy',
 delivery_obligation:'Delivery obligation',replacement_energy:'Replacement energy',surplus_energy:'Surplus energy',eligible_actual_energy:'Eligible actual energy',
};
/** The market whose hourly prices settle power at a location. */
export const powerMarketLabels:Readonly<Record<string,string>>={DA:'Day-ahead',RT:'Real-time'};
export const powerAveragingLabels:Readonly<Record<string,string>>={
 duration_weighted_price_mean_v1:'Native-hour average',mean_of_daily_means_v1:'Mean of daily averages'};
export const operatingResourceKindLabels:Readonly<Record<string,string>>={battery:'Battery storage',thermal:'Thermal generation',solar:'Solar output'};
export const operatingValueTermLabels:Readonly<Record<string,string>>={
 remaining_operating_value_v1:'Remaining operating value',resource_right_holder_v1:'Holder of the complete operating right',
 online:'Online',offline:'Offline',
};

// Facility quantity ledger: the operating assessment of a facility day and the state of a trade's own allocation.
export const facilityConstraintLabels:Readonly<Record<string,string>>={within_limit:'Within limit',breached:'Limit breached',unassessed:'Unassessed'};
export const facilityAllocationStateLabels:Readonly<Record<string,string>>={planned:'Planned',no_current_allocation:'Removed from plan'};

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
export const facilityConstraintLabel=(code:string|null|undefined)=>lookup(facilityConstraintLabels,code);
export const facilityAllocationStateLabel=(code:string|null|undefined)=>lookup(facilityAllocationStateLabels,code);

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

const isoLmpStructureLabels:Record<string,string>={
 energy_congestion_loss:'Energy, congestion & loss',
 single_spp:'Single settlement point price',
};
const isoVirtualRtBasisLabels:Record<string,string>={
 hourly_integrated_rt_lmp:'Hourly integrated real-time LMP',
 hourly_mean_15m_spp:'Hourly mean of 15-minute SPP',
 hourly_mean_15m_fmm_lmp:'Hourly mean of 15-minute FMM LMP',
};
const isoFtrMeasureLabels:Record<string,string>={
 congestion_component:'Congestion component',
 settlement_point_price:'Settlement point price',
};
const isoFtrBillingLabels:Record<string,string>={
 pro_rata_monthly:'Pro-rata monthly',
 pro_rata_daily:'Pro-rata daily',
 upfront_invoice:'Upfront invoice',
 bpm_invoice:'BPM invoice',
 upfront_or_multi_year:'Upfront or multi-year',
 upfront_seasonal:'Upfront seasonal',
};
const isoCapacityMarketLabels:Record<string,string>={
 rpm:'Reliability Pricing Model (RPM)',
 not_applicable:'Energy-only (no capacity market)',
 pra:'Planning Resource Auction (PRA)',
 resource_adequacy:'Resource Adequacy',
 icap:'Installed Capacity (ICAP)',
 fcm:'Forward Capacity Market (FCM)',
 bilateral_seasonal_ra:'Bilateral seasonal resource adequacy',
};
const isoNodeKindLabels:Record<string,string>={
 hub:'Hub',
 zone:'Zone',
 interface:'Interface',
 aggregate:'Aggregate',
 generator:'Generator',
 load:'Load',
 bus:'Bus',
 resource_node:'Resource node',
 trading_hub:'Trading hub',
};
const isoErcotSpTypeLabels:Record<string,string>={
 HU:'Hub',
 SH:'ERCOT Hub',
 AH:'Ancillary hub',
 LZ:'Load zone',
 LZ_DC:'DC tie load zone',
 RN:'Resource node',
 PCCRN:'Private-use combined-cycle resource node',
 LCCRN:'Logical combined-cycle resource node',
 PUN:'Private-use network',
};
const isoTouSelectionLabels:Record<string,string>={
 all_hours:'All hours (24H)',
 on_peak:'On-peak',
 off_peak:'Off-peak',
 weekend_on_peak:'Weekend & holiday peak',
 night_off_peak:'Overnight off-peak',
};
const isoSeriesRoleLabels:Record<string,string>={
 da_hourly_lmp:'Day-ahead hourly LMP',
 rt_physical_interval_lmp:'Real-time physical interval LMP',
 rt_virtual_hourly_lmp:'Real-time virtual hourly LMP',
 rt_fmm_lmp:'Fifteen-minute market (FMM) LMP',
};
const isoPriceMeasureLabels:Record<string,string>={
 total_lmp:'Total LMP',
 energy_component:'Energy component',
 congestion_component:'Congestion component',
 loss_component:'Marginal loss component',
 settlement_point_price:'Settlement point price',
 ancillary_clearing_price:'Ancillary clearing price',
};
const isoAuctionKindLabels:Record<string,string>={
 annual:'Annual',
 monthly:'Monthly',
 balance_of_planning_period:'Balance of planning period',
 long_term:'Long-term',
 seasonal:'Seasonal',
 capacity_bra:'Capacity base residual auction',
 capacity_incremental:'Capacity incremental auction',
 capacity_strip:'Capacity strip',
 capacity_monthly:'Capacity monthly',
 capacity_spot:'Capacity spot',
};
const isoRightTypeLabels:Record<string,string>={
 obligation:'Obligation',
 option:'Option',
};
const isoPriceUnitBasisLabels:Record<string,string>={
 per_mw_hour:'Per MW-hour',
 per_mw_period:'Per MW-period',
 per_mw_calendar_day:'Per MW-calendar day',
 mixed:'Mixed unit bases',
};
const isoAuctionStatusLabels:Record<string,string>={
 scheduled:'Scheduled',
 cleared:'Cleared',
 finalized:'Finalized',
 cancelled:'Cancelled',
};
const isoProvenanceLabels:Record<string,string>={
 OfficialIsoApi:'Official ISO API',
 OperatorRetainedFile:'Operator-retained file',
 SyntheticFixture:'Synthetic test fixture',
};
const isoFtrValuationPolicyLabels:Record<string,string>={
 nodal_congestion_curve_v1:'Nodal congestion curves',
 path_spread_curve_v1:'Path spread curve',
 mark_to_auction_nodal_v1:'Mark-to-auction (nodal)',
};
const isoFtrAcquisitionKindLabels:Record<string,string>={
 primary_auction:'Primary auction award',
 arr_self_schedule_zero_cost:'ARR self-schedule (zero cost)',
 secondary_transfer:'Secondary transfer',
};
const isoFtrEntitlementBasisLabels:Record<string,string>={
 gross_target_allocation_v1:'Gross target allocation',
 iso_funded_passthrough_v1:'ISO-funded passthrough',
};
const isoFtrBillingPolicyLabels:Record<string,string>={
 upfront_auction_invoice_v1:'Upfront auction invoice',
 pro_rata_monthly_installment_v1:'Pro-rata monthly installments',
 pro_rata_daily_installment_v1:'Pro-rata daily installments',
 secondary_bilateral_v1:'Secondary bilateral settlement',
};
const isoFtrExcessKindLabels:Record<string,string>={
 monthly_excess_allocation:'Monthly excess allocation',
 annual_surplus_true_up:'Annual surplus true-up',
 crr_balancing_account_distribution:'CRR balancing account distribution',
};
const isoFtrFundingAttributionLabels:Record<string,string>={
 pro_rata_positive_targets_v1:'Pro-rata to positive targets',
};
const isoAccountRoleLabels:Record<string,string>={
 ftr_participant:'FTR / CRR participant',
 virtual_trader:'Virtual trader',
 generator:'Generator',
 lse:'Load-serving entity (LSE)',
 qse:'Qualified scheduling entity (QSE)',
 scheduling_coordinator:'Scheduling coordinator',
};

const isoFtrOptionSettlementLabels:Record<string,string>={
 standard_da_spread_option_v1:'Standard DA spread option',
 ercot_crr_option_hub_lz_v1:'ERCOT Hub / Load Zone PTP option',
 ercot_rn_ptp_option_derated_v1:'ERCOT §7.9.1.2 Resource-Node PTP option (derated)',
};
const isoFtrOptionValuationLabels:Record<string,string>={
 bachelier_hourly_spread_option_v1:'Bachelier hourly spread option',
 mark_to_auction_option_v1:'Mark-to-auction (option)',
 path_option_mark_v1:'Path option forward mark',
};
const isoFtrVolatilityModeLabels:Record<string,string>={
 path_normal_spread_vol_v1:'Path normal spread volatility',
 nodal_normal_vol_with_correlation_v1:'Nodal normal volatilities & correlation',
};
const isoBidStatusLabels:Record<string,string>={
 ClearedFull:'Cleared (full)',
 ClearedPartial:'Cleared (partial)',
 Rejected:'Rejected',
 UnmatchedAward:'Unmatched award',
};
const isoCreditGroupLabels:Record<string,string>={
 pjm_path_exposure:'PJM path exposure',
 pjm_floor_and_adder:'PJM minimum floor & undiversified adder',
 pjm_total_credit:'PJM total credit requirement',
 ercot_auction_exposure:'ERCOT forward auction exposure',
 ercot_neg_obligation_buf:'ERCOT negative obligation buffer',
 ercot_min_credit_floor:'ERCOT minimum credit floor',
 ercot_total_credit:'ERCOT total credit requirement',
};

export const isoLmpStructureLabel=(code:string|null|undefined)=>lookup(isoLmpStructureLabels,code);
export const isoVirtualRtBasisLabel=(code:string|null|undefined)=>lookup(isoVirtualRtBasisLabels,code);
export const isoFtrMeasureLabel=(code:string|null|undefined)=>lookup(isoFtrMeasureLabels,code);
export const isoFtrBillingLabel=(code:string|null|undefined)=>lookup(isoFtrBillingLabels,code);
export const isoCapacityMarketLabel=(code:string|null|undefined)=>lookup(isoCapacityMarketLabels,code);
export const isoNodeKindLabel=(code:string|null|undefined)=>lookup(isoNodeKindLabels,code);
export const isoErcotSpTypeLabel=(code:string|null|undefined)=>lookup(isoErcotSpTypeLabels,code);
export const isoTouSelectionLabel=(code:string|null|undefined)=>lookup(isoTouSelectionLabels,code);
export const isoSeriesRoleLabel=(code:string|null|undefined)=>lookup(isoSeriesRoleLabels,code);
export const isoPriceMeasureLabel=(code:string|null|undefined)=>lookup(isoPriceMeasureLabels,code);
export const isoAuctionKindLabel=(code:string|null|undefined)=>lookup(isoAuctionKindLabels,code);
export const isoRightTypeLabel=(code:string|null|undefined)=>lookup(isoRightTypeLabels,code);
export const isoPriceUnitBasisLabel=(code:string|null|undefined)=>lookup(isoPriceUnitBasisLabels,code);
export const isoAuctionStatusLabel=(code:string|null|undefined)=>lookup(isoAuctionStatusLabels,code);
export const isoProvenanceLabel=(code:string|null|undefined)=>lookup(isoProvenanceLabels,code);
export const isoFtrValuationPolicyLabel=(code:string|null|undefined)=>lookup(isoFtrValuationPolicyLabels,code);
export const isoFtrAcquisitionKindLabel=(code:string|null|undefined)=>lookup(isoFtrAcquisitionKindLabels,code);
export const isoFtrEntitlementBasisLabel=(code:string|null|undefined)=>lookup(isoFtrEntitlementBasisLabels,code);
export const isoFtrBillingPolicyLabel=(code:string|null|undefined)=>lookup(isoFtrBillingPolicyLabels,code);
export const isoFtrExcessKindLabel=(code:string|null|undefined)=>lookup(isoFtrExcessKindLabels,code);
export const isoFtrFundingAttributionLabel=(code:string|null|undefined)=>lookup(isoFtrFundingAttributionLabels,code);
export const isoAccountRoleLabel=(code:string|null|undefined)=>lookup(isoAccountRoleLabels,code);
export const isoFtrOptionSettlementLabel=(code:string|null|undefined)=>lookup(isoFtrOptionSettlementLabels,code);
export const isoFtrOptionValuationLabel=(code:string|null|undefined)=>lookup(isoFtrOptionValuationLabels,code);
export const isoFtrVolatilityModeLabel=(code:string|null|undefined)=>lookup(isoFtrVolatilityModeLabels,code);
export const isoBidStatusLabel=(code:string|null|undefined)=>lookup(isoBidStatusLabels,code);
export const isoCreditGroupLabel=(code:string|null|undefined)=>isoCreditGroupLabels[code??'']??null;

export const fxInstrumentKindLabels:Readonly<Record<string,string>>={
 fx_forward:'FX forward',
 fx_swap:'FX swap',
};
export const fxValuationPolicyLabels:Readonly<Record<string,string>>={
 fx_two_curve_spot_pv_v1:'Two-curve spot PV',
 fx_observed_forward_pv_v1:'Observed forward PV',
};
export const fxMeasureLabels:Readonly<Record<string,string>>={
 fx_forward_present_value:'FX forward PV',
 fx_swap_present_value:'FX swap PV',
};
export const fxBumpConventionLabels:Readonly<Record<string,string>>={
 symmetric_absolute_fx_rate_bump_v1:'Absolute FX rate bump',
 symmetric_relative_fx_rate_bump_v1:'Relative FX rate bump',
};
// How cash at an instant selects its scheduled FX fixing: the latest one already released, or the one of the latest anchor.
export const fxCashFixingLabels:Readonly<Record<string,string>>={
 fx_scheduled_final_mid_v1:'Latest released fixing',
 fx_scheduled_final_mid_v2:'Fixing of the latest anchor',
};
export const fxInstrumentKindLabel=(code:string|null|undefined)=>lookup(fxInstrumentKindLabels,code);
export const fxCashFixingLabel=(code:string|null|undefined)=>lookup(fxCashFixingLabels,code);
// Where an FX table revision stands in the view read: the one in force, one that another revision in force has replaced, or effective after the view.
export const fxTableStandingLabels:Readonly<Record<string,string>>={
 in_force:'In force',
 superseded:'Superseded',
 effective_later:'Effective later',
};
export const fxTableStandingLabel=(code:string|null|undefined)=>lookup(fxTableStandingLabels,code);
export const fxValuationPolicyLabel=(code:string|null|undefined)=>lookup(fxValuationPolicyLabels,code);
export const fxMeasureLabel=(code:string|null|undefined)=>lookup(fxMeasureLabels,code);
export const fxBumpConventionLabel=(code:string|null|undefined)=>lookup(fxBumpConventionLabels,code);
export const powerMarketLabel=(code:string|null|undefined)=>lookup(powerMarketLabels,code);
export const operatingQuantityLabel=(code:string|null|undefined)=>lookup(operatingQuantityLabels,code);
export const operatingResourceKindLabel=(code:string|null|undefined)=>lookup(operatingResourceKindLabels,code);
export const operatingValueTermLabel=(code:string|null|undefined)=>lookup(operatingValueTermLabels,code);
