// Plain words for the positions a close cannot value (D220). The backend decides which positions
// those are and why; a status it has not defined is refused rather than shown as a value.
export type ValuationReason='discount_coverage'|'discount_curve'|'option_settlement_missing'|'option_expired'|'option_underlying_missing'|'option_calibration_nonconvergent'|'option_settlement_below_intrinsic'|'option_settlement_above_bound'|'option_calibration_fallback_undeclared'|'source_expired'|'missing_observation'|'index_fixing_missing'|'delivery_mark_final_settlement'|'other_definition_versions'|'unpriced_delivery'|'needs_rebooking'|'gas_delivery_lifecycle'|'gas_market_context'|'gas_imbalance_transfer'|'swing_conflict'|'swing_determination'|'swing_model_scope'|'swing_numerical_scope'|'exercise_marks'|'exercise_determination'|'exercise_conflict'|'exercise_model_scope'|'holder_choice_inputs'|'physical_gas_risk_unavailable'|'gas_custody_acceptance_window'|'gas_custody_reconciliation'|'gas_park_loan_reconciliation'|'gas_balance_fee_advance_window'|'crude_delivery_lifecycle'|'crude_delivery_unresolved'|'crude_stock_price_missing'|'crude_stock_price_expired'|'crude_stock_price_unit'|'crude_stock_price_unmarked'|'crude_lifecycle'|'crude_market_context'|'lng_delivery_lifecycle'|'lng_market_context'|
 'financial_state_unavailable'|'financial_state_future'|'rights_mark_required'|'rights_mark_future'|'rights_mark_corrected'|'expiry_transition_required'|'gas_transport_financial_unpriced'|'heat_rate_call_marks'|'heat_rate_call_exercise'|'spread_option_inputs'|'gas_storage_market_context'|'gas_storage_plan'|'gas_storage_started'|'gas_storage_actuals_missing'|'gas_storage_actuals_breach'|'gas_storage_in_term_plan_breach'|'gas_storage_matured'|'gas_storage_ratchet'|'gas_storage_inventory'|'gas_storage_terminal'|'gas_storage_direction'|'gas_storage_extrinsic_marks'|'gas_storage_extrinsic_price'|'gas_storage_extrinsic_policy'|'gas_storage_extrinsic_correlation'|'gas_storage_extrinsic_numeric'|'gas_storage_infeasible'|'gas_storage_step'|'gas_storage_work'|'market_inputs_missing'|
 'vol_surface_binding_missing'|'vol_surface_missing'|'vol_surface_slice_missing'|'vol_surface_slice_ambiguous'|'vol_surface_atm_unfitted'|'vol_surface_atm_nonpositive'|'vol_surface_stale'|'vol_surface_arbitrage_refused'|
 'fx_table_not_selected'|'fx_delivery_due'|'fx_table_coverage'|'fx_path'|'fx_bundle'|
 'iso_generation_gap'|'iso_generation_source_ambiguous'|'iso_ftr_mta_missing'|'iso_ftr_mta_ambiguous'|'iso_ftr_da_source_ambiguous'|'interval_actual_missing'|'iso_ftr_unresolved_interval'|'ercot_rn_option_determinants_missing'|'side_payment_due'|'market_inputs_not_effective'|'curve_not_selected'|'iso_arr_clearing_missing'|
 'iso_virtual_actual_missing'|'iso_virtual_rt_source_conflict'|'iso_virtual_rt_source_ambiguous'|'iso_lmp_incomplete_hour'|'iso_lmp_data_invalid'|
 'operating_delivery_lifecycle'|'thermal_toll_extrinsic_marks'|'thermal_toll_extrinsic_price'|'thermal_toll_extrinsic_policy'|'thermal_toll_extrinsic_terms'|'thermal_toll_extrinsic_kind'|'thermal_toll_extrinsic_infeasible'|'thermal_toll_extrinsic_numeric'|'thermal_toll_extrinsic_work'|
 'battery_extrinsic_marks'|'battery_extrinsic_price'|'battery_extrinsic_policy'|'battery_extrinsic_terms'|'battery_extrinsic_kind'|'battery_extrinsic_infeasible'|'battery_extrinsic_numeric'|'battery_extrinsic_work'|'battery_extrinsic_correlation';
const fxReasons:Readonly<Partial<Record<ValuationReason,string>>>={
 fx_table_not_selected:'No FX valuation table selected',
 fx_delivery_due:'Value date is earlier than the valuation date; explicit FX settlement lifecycle is required',
 fx_table_coverage:'Selected FX table does not cover the required currency pair or value date',
 fx_path:'No explicit FX conversion path selected for this currency pair',
 fx_bundle:'Selected FX table uses a different currency reference revision',
 discount_curve:'Required currency discount curve is unavailable at this close',
 discount_coverage:'Value date is outside the currency discount curve',
 other_definition_versions:'Booked currency reference revision is unavailable at this close',
};
const atmSurfaceReasons:Readonly<Partial<Record<ValuationReason,string>>>={
 vol_surface_binding_missing:'No certified listed-option surface binding is active for the bound curve',
 vol_surface_missing:'No fitted listed-option volatility surface exists at this close',
 vol_surface_slice_missing:'The bound option surface has no expiry slice for a required delivery month',
 vol_surface_slice_ambiguous:'The bound option surface has multiple expiry slices for one delivery month',
 vol_surface_atm_unfitted:'A required delivery-month slice on the bound option surface is not fitted',
 vol_surface_atm_nonpositive:'The bound option surface evaluates to a non-positive ATM volatility',
 vol_surface_stale:'The bound option surface inputs were revised after it was fitted',
 vol_surface_arbitrage_refused:'The bound option surface failed static-arbitrage checks under its refuse policy',
};
// Reasons an FTR obligation or option and an ARR share: their auction marks and booked market inputs.
const isoAuctionReasons:Readonly<Partial<Record<ValuationReason,string>>>={
 iso_ftr_mta_missing:'No cleared auction mark for part of its delivery at this close',
 iso_ftr_mta_ambiguous:'Multiple cleared auction marks tie for the same delivery period',
 market_inputs_missing:'Booked market inputs are unavailable at this close',
 market_inputs_not_effective:'Booked market inputs do not apply on this business date',
};
const isoFtrReasons:Readonly<Partial<Record<ValuationReason,string>>>={
 ...isoAuctionReasons,
 iso_ftr_da_source_ambiguous:'Multiple day-ahead LMP sources match the same pricing node',
 interval_actual_missing:'Day-ahead LMP actuals are overdue for one or more elapsed delivery hours',
 iso_ftr_unresolved_interval:'Day-ahead LMP actuals are not yet captured for one or more elapsed delivery hours',
 side_payment_due:'A payment date has passed without its settlement recorded',
 curve_not_selected:'A required forward curve is not part of this close',
 missing_observation:'Missing curve price at this close',
};
// A crude trade and, once its delivery has started, its unpaid cash and its barrels in store. A saved result can still name a started
// delivery as the reason; the current calculation values it.
const crudeReasons:Readonly<Partial<Record<ValuationReason,string>>>={
 crude_delivery_unresolved:'The delivery window has ended with barrels undelivered. Record a late receipt or a release',
 crude_stock_price_missing:'No price chosen for the barrels in store',
 crude_stock_price_expired:'The price chosen for the barrels in store has expired. Choose a new one',
 crude_stock_price_unit:'The price chosen for the barrels in store has another unit or currency',
 crude_stock_price_unmarked:'This close has no mark for the price chosen for the barrels in store',
 crude_delivery_lifecycle:'Delivery has started and this calculation does not cover it',crude_lifecycle:'Delivery has started and this calculation does not cover it',
 source_expired:'Past marking cutoff',missing_observation:'Missing crude price at this close',index_fixing_missing:'Missing published crude fixing',crude_market_context:'Crude pricing inputs unavailable at this close',
};
// An expired source is a future's own contract, awaiting settlement, but for a swap an input of the
// composite or custom curve it is projected from. A PPA booked under other reference or definition
// versions than the close is not valued at it (D246), nor is one whose delivery the close has no price for (D252).
const reasons:Readonly<Record<string,Readonly<Partial<Record<ValuationReason,string>>>>>={
  future:{source_expired:'Contract expired · awaiting settlement',missing_observation:'Missing price at this close',market_inputs_missing:'Booked market inputs are unavailable at this close'},
  financial_swap:{source_expired:'Past marking cutoff',missing_observation:'Missing price at this close',index_fixing_missing:'Missing published index fixing'},
  heat_rate:{source_expired:'Past marking cutoff',missing_observation:'Missing price at this close',index_fixing_missing:'Missing published index fixing'},
  physical_lng:{lng_delivery_lifecycle:'Loading has started; operational actuals valuation is not supported',source_expired:'Past marking cutoff',missing_observation:'Missing LNG price at this close',index_fixing_missing:'Missing published LNG fixing',lng_market_context:'LNG pricing inputs unavailable at this close'},
  physical_crude:crudeReasons,crude_accepted_cash:crudeReasons,crude_in_store:crudeReasons,
  physical_gas:{...atmSurfaceReasons,swing_determination:'An elapsed swing deadline needs a commercial election',swing_conflict:'A commercial election is required for recorded operations or payment',
   swing_model_scope:'Swing economics exceed the selected model',swing_numerical_scope:'Swing inputs exceed the selected numerical grid',gas_imbalance_transfer:'Month-to-date cash-out cannot include accepted transfers',exercise_conflict:'Recorded delivery or payment conflicts with the exercise decision',exercise_marks:'Required exercise marks are unavailable',exercise_determination:'An elapsed exercise group needs a recorded election',exercise_model_scope:'The exercise group is outside the selected model',holder_choice_inputs:'The exercise model inputs are outside its supported range',gas_delivery_lifecycle:'Delivery has started; operational valuation is not yet supported',source_expired:'Past marking cutoff',missing_observation:'Missing gas price at this close',index_fixing_missing:'Missing published gas fixing',gas_market_context:'Gas pricing inputs unavailable at this close',delivery_mark_final_settlement:'Missing final settlement of its expired delivery contract',physical_gas_risk_unavailable:'Gas scenario risk is not supported; contractual PV remains available'},
  physical_gas_park_loan:{source_expired:'Past principal marking cutoff',missing_observation:'Missing principal mark at this close',index_fixing_missing:'Missing published principal fixing',delivery_mark_final_settlement:'Missing final settlement of the principal marking contract',gas_park_loan_reconciliation:'Reconciliation required after a linked source correction',gas_balance_fee_advance_window:'Advance window closed without accepted performance; remaining plan value unavailable',discount_curve:'Independent fee discount inputs are unavailable at this close'},
  physical_gas_park_custody:{gas_custody_acceptance_window:'Acceptance window closed without accepted custody; service plan value unavailable',gas_custody_reconciliation:'Reconciliation required after a custody observation correction',discount_curve:'Independent fee discount inputs are unavailable at this close',discount_coverage:'Fee payment date outside the discount curve'},
  physical_gas_transport:{financial_state_unavailable:'Financial state unavailable in this view',financial_state_future:'Latest financial state is not yet effective in this view',rights_mark_required:'No current whole-rights mark has been adopted',rights_mark_future:'Latest whole-rights mark is not yet effective in this view',rights_mark_corrected:'The adopted whole-rights observation was corrected; explicit re-adoption is required',expiry_transition_required:'Capacity window ended; explicit rights expiry is required',gas_transport_financial_unpriced:'Whole-rights valuation inputs are unavailable at this close',discount_curve:'Independent fee discount inputs are unavailable at this close',discount_coverage:'Fee payment date outside the discount curve',missing_observation:'Missing adopted whole-rights observation at this close'},
  futures_option:{option_settlement_missing:'Missing option settlement at this close',option_expired:'Expired · awaiting its recorded expiry',missing_observation:'Missing underlying price at this close',
   source_expired:'Underlying contract expired',option_underlying_missing:'Missing underlying price at this close',option_calibration_nonconvergent:'Settlement could not be calibrated',
   option_settlement_below_intrinsic:'Settlement below intrinsic value',option_settlement_above_bound:'Settlement above its no-arbitrage bound',option_calibration_fallback_undeclared:'Settlement at intrinsic without a declared fallback',
   discount_coverage:'Payment date outside the discount curve'},
  heat_rate_call:{...atmSurfaceReasons,heat_rate_call_marks:'No curve volatility and correlation marks for every delivery month',heat_rate_call_exercise:'An exercise day has passed; exercise results are Coming soon',
   spread_option_inputs:'A forward price or mark is outside the option model'},
  gas_storage:{...atmSurfaceReasons,gas_storage_plan:'No injection and withdrawal plan in force',
   gas_storage_started:'The term has started; pre-term plan and draft operations require a forward term',
   gas_storage_actuals_missing:'Operator actuals are missing for one or more completed gas days',
   gas_storage_actuals_breach:'Recorded operator actuals contain an unresolved balance, ratchet or capacity exception',
   gas_storage_in_term_plan_breach:'The active plan flow on the current gas day is not admissible from actual closing inventory',
   gas_storage_matured:'The storage term has completed with no remaining forward gas days',
   gas_storage_ratchet:'The plan exceeds a ratchet limit',
   gas_storage_inventory:'The plan leaves the contracted capacity',gas_storage_terminal:'The plan misses the terminal inventory',gas_storage_direction:'The plan flows both ways on a gas day',
   gas_storage_market_context:'The storage valuation needs the contract\'s own market definition at this close',
   gas_storage_extrinsic_marks:'Monthly curve volatility marks (and cross-curve correlations when curves differ) are unavailable for part of the term',
   gas_storage_extrinsic_price:'A forward price in the storage term is non-positive for the selected log-normal model',
   gas_storage_extrinsic_policy:'The active stochastic valuation policy is incomplete or unsupported',
   gas_storage_extrinsic_correlation:'The inter-month correlation matrix is incomplete or not positive semi-definite',
   gas_storage_extrinsic_numeric:'The stochastic storage model exceeded its exact numerical range for the selected volatility and horizon',
   gas_storage_infeasible:'No admissible daily schedule satisfies the ratchets, fuel and terminal bounds',
   gas_storage_step:'The inventory step is incompatible with the contract capacity, ratchets or fuel',
   gas_storage_work:'The requested inventory grid or path count exceeds the storage valuation work budget'},
  operating_right:{...atmSurfaceReasons,
   operating_delivery_lifecycle:'The operating horizon has started; extrinsic valuation applies only to unstarted horizons',
   thermal_toll_extrinsic_marks:'Monthly power and fuel volatility marks (or certified ATM surface bindings) and power–fuel correlation marks are unavailable for part of the term',
   thermal_toll_extrinsic_price:'A forward power or fuel price is non-positive under the selected relative volatility marks; strictly positive forwards are required (negative spark spreads are supported natively)',
   thermal_toll_extrinsic_policy:'The active stochastic thermal tolling valuation policy is incomplete or unsupported',
   thermal_toll_extrinsic_terms:'The stochastic model needs floating power and fuel prices and a startup lead that is a whole number of dispatch intervals; other tolls use supplied-plan valuation',
   thermal_toll_extrinsic_kind:'Extrinsic thermal tolling valuation applies only to thermal power operating rights',
   thermal_toll_extrinsic_infeasible:'No physically admissible schedule on the dispatch ladder satisfies facility constraints and terminal rules',
   thermal_toll_extrinsic_numeric:'The stochastic thermal tolling solver exceeded its finite numerical range for the selected inputs',
   thermal_toll_extrinsic_work:'The selected dispatch ladder, path count or horizon exceeds the thermal tolling valuation work budget; a short startup notice limits the lattice models to short horizons, and the two-factor LSMC model covers longer ones',
   battery_extrinsic_marks:'Monthly power volatility marks (or certified ATM surface bindings) and cross-curve correlation marks (when charge and discharge curves differ) are unavailable for part of the term',
   battery_extrinsic_price:'All three battery models require positive forward power prices on every floating interval under relative volatility marks',
   battery_extrinsic_policy:'The active stochastic battery storage valuation policy or cycling degradation policy is incomplete or unsupported',
   battery_extrinsic_terms:'Booked operating terms are outside the floating power battery storage extrinsic contract shape',
   battery_extrinsic_kind:'Extrinsic battery storage valuation applies only to battery operating rights',
   battery_extrinsic_infeasible:'No physically admissible state-of-charge and throughput trajectory satisfies power, efficiency, outage and terminal bounds',
   battery_extrinsic_numeric:'The stochastic battery storage solver exceeded its finite numerical range for the selected inputs',
   battery_extrinsic_work:'The selected SoC/throughput grid, path count or horizon exceeds the battery valuation work budget',
   battery_extrinsic_correlation:'The selected 1-factor battery model requires single-curve or perfectly correlated curves (ρ = 1); select 2-factor LSMC or Rolling Intrinsic for imperfect cross-curve correlation',
   source_expired:'Past marking cutoff',missing_observation:'Missing curve price at this close'},
  ppa:{other_definition_versions:'Booked market inputs are unavailable at this close',unpriced_delivery:'No price for part of its delivery at this close',needs_rebooking:'Needs rebooking'},
  fx_forward:fxReasons,
  fx_swap:fxReasons,
  iso_generation:{
   iso_generation_gap:'An unpaid interval needs an award, a valid meter reading or a price',
   iso_generation_source_ambiguous:'Multiple price sources match the same settlement node and market interval',
   market_inputs_missing:'The generation position needs a live real-time mark for its open deviation',
  },
  iso_ftr_obligation:isoFtrReasons,
  iso_ftr_option:{...isoFtrReasons,ercot_rn_option_determinants_missing:'ERCOT derating and hedge value determinants are missing for one or more settled hours'},
  iso_arr:{...isoAuctionReasons,iso_arr_clearing_missing:'Linked auction clearing prices are unavailable at this close'},
  iso_virtual:{
   iso_virtual_actual_missing:'Settled real-time LMP actuals are missing for one or more elapsed operating hours',
   iso_virtual_rt_source_conflict:'Hourly integrated and 5-minute real-time LMP actuals disagree on a settled hour',
   iso_virtual_rt_source_ambiguous:'Multiple real-time LMP sources match the same node and interval cadence',
   iso_lmp_incomplete_hour:'Subhourly real-time LMP or SPP actuals are incomplete for a settled hour',
   iso_lmp_data_invalid:'Real-time LMP component or curve unit inputs failed contract validation',
   market_inputs_missing:'Required intraday forward or DART spread curve marks are unavailable at this close',
  },
};

export function valuationReason(code:ValuationReason,instrumentType:string):string{
  if(typeof instrumentType!=='string'||!Object.hasOwn(reasons,instrumentType))throw Error('The Blotter returned an unknown instrument type.');
  const words=reasons[instrumentType];
  if(typeof code!=='string'||!Object.hasOwn(words,code))throw Error('The Blotter returned an unknown valuation status.');
  return words[code]!;
}

// The backend's count of positions a total leaves out; anything but a whole number of positions is refused.
export function excludedPositions(value:unknown):number{
  if(typeof value!=='number'||!Number.isInteger(value)||value<0)throw Error('The Blotter returned an invalid count of positions it cannot value.');
  return value;
}

// The note a valuation total carries when the backend left positions out of it.
export function valuationNote(excluded:number):string|null{
  const count=excludedPositions(excluded);
  return count===0?null:`Excludes ${count} position${count===1?'':'s'} that can't be valued at this close`;
}

// The measures that add only the positions a close values (D220); booked quantities and prices count every position.
const valuationMeasures:ReadonlySet<string>=new Set(['presentValue','executionPnl','markMin','markMax','markMean']);
export const valuationMeasure=(measure:string)=>valuationMeasures.has(measure);
