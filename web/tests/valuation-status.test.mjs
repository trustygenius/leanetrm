import test from 'node:test';
import assert from 'node:assert/strict';
import {readFileSync} from 'node:fs';
import {tradingInstrumentTypes} from '../dist/trading-instrument-types.js';
import {valuationReason,valuationNote,excludedPositions,valuationMeasure} from '../dist/valuation-status.js';

test('a started physical position names the correct cutoff and keeps missing prices distinct',()=>{
 assert.match(valuationReason('crude_delivery_lifecycle','physical_crude'),/Delivery has started/);
 assert.match(valuationReason('lng_delivery_lifecycle','physical_lng'),/Loading has started/);
 for(const product of ['physical_crude','physical_lng']){
  for(const code of ['index_fixing_missing','source_expired','missing_observation'])
   assert.match(valuationReason(code,product),/fixing|cutoff|price/);
  const other=product==='physical_crude'?'lng_delivery_lifecycle':'crude_delivery_lifecycle';
  assert.throws(()=>valuationReason(other,product),/unknown valuation status/);
 }
});

test('each part of a started crude trade says in plain words why it has no value',()=>{
 for(const part of ['physical_crude','crude_accepted_cash','crude_in_store'])
  for(const code of ['crude_delivery_unresolved','crude_stock_price_missing','crude_stock_price_expired','crude_stock_price_unit','missing_observation']){
   const text=valuationReason(code,part);assert.match(text,/barrels|price/i);assert.doesNotMatch(text,/_|not supported/);
  }
});

test('a month-to-date cash-out with a transfer has a product-specific refusal label',()=>{
 assert.equal(valuationReason('gas_imbalance_transfer','physical_gas'),'Month-to-date cash-out cannot include accepted transfers');
 assert.throws(()=>valuationReason('gas_imbalance_transfer','financial_swap'),/unknown valuation status/);
});

test('a future without its exact close source has an explicit status, without widening other product statuses',()=>{
 assert.equal(valuationReason('market_inputs_missing','future'),'Booked market inputs are unavailable at this close');
 for(const instrumentType of ['ppa','financial_swap','heat_rate'])
  assert.throws(()=>valuationReason('market_inputs_missing',instrumentType),{message:'The Blotter returned an unknown valuation status.'});
});

test('each position-specific status reads in plain words for the instrument it concerns',()=>{
 assert.match(valuationReason('exercise_conflict','physical_gas'),/delivery or payment/);
 assert.equal(valuationReason('source_expired','future'),'Contract expired · awaiting settlement');
 assert.equal(valuationReason('source_expired','financial_swap'),'Past marking cutoff');
 assert.equal(valuationReason('source_expired','heat_rate'),'Past marking cutoff');
 for(const instrumentType of ['future','financial_swap','heat_rate'])assert.equal(valuationReason('missing_observation',instrumentType),'Missing price at this close');
});
test('a missing due index fixing is explicit for indexed swap sides, with no status fallback',()=>{
 for(const instrumentType of ['financial_swap','heat_rate'])
  assert.equal(valuationReason('index_fixing_missing',instrumentType),'Missing published index fixing');
 for(const instrumentType of ['future','ppa'])
  assert.throws(()=>valuationReason('index_fixing_missing',instrumentType),{message:'The Blotter returned an unknown valuation status.'});
});
test('a PPA booked under other reference or definition versions than the close reads in plain words, and only for a PPA',()=>{
 assert.equal(valuationReason('other_definition_versions','ppa'),'Booked market inputs are unavailable at this close');
 for(const instrumentType of ['future','financial_swap','heat_rate'])
  assert.throws(()=>valuationReason('other_definition_versions',instrumentType),{message:'The Blotter returned an unknown valuation status.'});
 assert.throws(()=>valuationReason('source_expired','ppa'),{message:'The Blotter returned an unknown valuation status.'});
});
test('a PPA whose delivery the close cannot price reads in plain words, and only for a PPA',()=>{
 assert.equal(valuationReason('unpriced_delivery','ppa'),'No price for part of its delivery at this close');
 for(const instrumentType of ['future','financial_swap','heat_rate'])
  assert.throws(()=>valuationReason('unpriced_delivery',instrumentType),{message:'The Blotter returned an unknown valuation status.'});
});
test('a PPA with an unavailable retained schedule explicitly needs rebooking, without a pricing fallback',()=>{
 assert.equal(valuationReason('needs_rebooking','ppa'),'Needs rebooking');
 for(const instrumentType of ['future','financial_swap','heat_rate'])
  assert.throws(()=>valuationReason('needs_rebooking',instrumentType),{message:'The Blotter returned an unknown valuation status.'});
});
test('a status or instrument the Blotter does not define is refused, never shown as valued or as another reason',()=>{
 for(const code of ['index_fixing_missing','','toString','__proto__',undefined,null])
  assert.throws(()=>valuationReason(code,'future'),{message:'The Blotter returned an unknown valuation status.'});
 for(const instrumentType of ['option','','toString',undefined])
  assert.throws(()=>valuationReason('source_expired',instrumentType),{message:'The Blotter returned an unknown instrument type.'});
});
test('a total says how many positions the close leaves out',()=>{
 assert.equal(valuationNote(0),null);
 assert.equal(valuationNote(1),"Excludes 1 position that can't be valued at this close");
 assert.equal(valuationNote(3),"Excludes 3 positions that can't be valued at this close");
});
test('a count that is not a whole number of positions is refused',()=>{
 for(const count of [-1,1.5,Number.NaN,'2',null,undefined])
  assert.throws(()=>valuationNote(count),{message:'The Blotter returned an invalid count of positions it cannot value.'});
});
test('a group states its own count of positions it leaves out, or is refused',()=>{
 assert.equal(excludedPositions(0),0);assert.equal(excludedPositions(4),4);
 for(const count of [-1,1.5,Number.NaN,'2',null,undefined])
  assert.throws(()=>excludedPositions(count),{message:'The Blotter returned an invalid count of positions it cannot value.'});
});
test('only valuation measures leave unvalued positions out; booked facts count every position',()=>{
 for(const measure of ['presentValue','executionPnl','markMin','markMax','markMean'])assert.equal(valuationMeasure(measure),true,measure);
 for(const measure of ['tradeCount','lots','quantity','executionPriceMin','executionPriceMean','fixedPriceMax','mark',''])assert.equal(valuationMeasure(measure),false,measure);
});
test('an undelivered gas day whose contract expired without its final settlement says so',()=>{
 assert.equal(valuationReason('delivery_mark_final_settlement','physical_gas'),'Missing final settlement of its expired delivery contract');
});

test('Park and loan unavailable values name the native reconciliation or selected market problem',()=>{
 assert.match(valuationReason('gas_park_loan_reconciliation','physical_gas_park_loan'),/Reconciliation required/);
 assert.match(valuationReason('discount_curve','physical_gas_park_loan'),/fee discount/);
 assert.match(valuationReason('missing_observation','physical_gas_park_loan'),/Missing principal mark/);
 assert.throws(()=>valuationReason('gas_park_loan_reconciliation','physical_gas'),/unknown valuation status/);
});

test('a closed balance-time advance window has its own product-specific unavailable label',()=>{
 assert.equal(valuationReason('gas_balance_fee_advance_window','physical_gas_park_loan'),'Advance window closed without accepted performance; remaining plan value unavailable');
 assert.throws(()=>valuationReason('gas_balance_fee_advance_window','physical_gas'),/unknown valuation status/);
});

test('custody unavailable rows state the acceptance or source issue without implying commodity pricing',()=>{
 assert.match(valuationReason('gas_custody_acceptance_window','physical_gas_park_custody'),/acceptance window.*unavailable/i);
 assert.match(valuationReason('gas_custody_reconciliation','physical_gas_park_custody'),/reconciliation.*observation/i);
 assert.match(valuationReason('discount_curve','physical_gas_park_custody'),/fee discount/i);
 assert.throws(()=>valuationReason('missing_observation','physical_gas_park_custody'),/unknown valuation status/);
});

test('bounded swing valuation refusals remain readable on the physical gas holding',()=>{
 for(const [code,text] of [['swing_determination','election'],['swing_conflict','commercial'],['swing_model_scope','model'],['swing_numerical_scope','grid']]){
  assert.match(valuationReason(code,'physical_gas'),new RegExp(text,'i'));
 }
});

// The reasons IsoFtrBlotter, IsoFtrOptionBlotter and IsoArrBlotter can state for a position.
const isoFtrReasons={
 iso_ftr_mta_missing:'No cleared auction mark for part of its delivery at this close',
 iso_ftr_mta_ambiguous:'Multiple cleared auction marks tie for the same delivery period',
 iso_ftr_da_source_ambiguous:'Multiple day-ahead LMP sources match the same pricing node',
 interval_actual_missing:'Day-ahead LMP actuals are overdue for one or more elapsed delivery hours',
 iso_ftr_unresolved_interval:'Day-ahead LMP actuals are not yet captured for one or more elapsed delivery hours',
 side_payment_due:'A payment date has passed without its settlement recorded',
 market_inputs_missing:'Booked market inputs are unavailable at this close',
 market_inputs_not_effective:'Booked market inputs do not apply on this business date',
 curve_not_selected:'A required forward curve is not part of this close',
 missing_observation:'Missing curve price at this close',
};
const isoReasons={
 iso_ftr_obligation:isoFtrReasons,
 iso_ftr_option:{...isoFtrReasons,ercot_rn_option_determinants_missing:'ERCOT derating and hedge value determinants are missing for one or more settled hours'},
 iso_arr:{
  iso_arr_clearing_missing:'Linked auction clearing prices are unavailable at this close',
  iso_ftr_mta_missing:isoFtrReasons.iso_ftr_mta_missing,iso_ftr_mta_ambiguous:isoFtrReasons.iso_ftr_mta_ambiguous,
  market_inputs_missing:isoFtrReasons.market_inputs_missing,market_inputs_not_effective:isoFtrReasons.market_inputs_not_effective,
 },
};
test('each reason an ISO FTR obligation, FTR option or ARR cannot be valued reads in plain words',()=>{
 for(const [instrumentType,reasons] of Object.entries(isoReasons))for(const [code,words] of Object.entries(reasons))
  assert.equal(valuationReason(code,instrumentType),words,`${instrumentType} ${code}`);
});
test('an ISO FTR or ARR reason that is another product\'s code or an exception message is refused',()=>{
 const refused={message:'The Blotter returned an unknown valuation status.'};
 for(const code of ['iso_ftr_unit_mismatch','iso_virtual_actual_missing','Certified nodal MTA clearing mark is missing for period 2026-08-01 to 2026-09-01.'])
  for(const instrumentType of Object.keys(isoReasons))assert.throws(()=>valuationReason(code,instrumentType),refused,`${instrumentType} ${code}`);
 assert.throws(()=>valuationReason('ercot_rn_option_determinants_missing','iso_ftr_obligation'),refused);
 assert.throws(()=>valuationReason('iso_arr_clearing_missing','iso_ftr_obligation'),refused);
 assert.throws(()=>valuationReason('side_payment_due','iso_arr'),refused);
});
test('every instrument type the Blotter lists has its own reasons, unless its Blotter never leaves a position unvalued',()=>{
 // A failed REC valuation fails the read, so no REC row states a reason; one that starts to needs an entry here.
 const neverUnvalued=['rec_forward'];
 assert.doesNotMatch(readFileSync(new URL('../../src/OpenEtrm.Api/RecBlotter.cs',import.meta.url),'utf8'),/unavailableReason/);
 const missing=tradingInstrumentTypes.filter(type=>{
  try{valuationReason('undefined_status',type);}catch(error){return error.message==='The Blotter returned an unknown instrument type.';}
  throw Error(`${type} accepted a status no Blotter defines.`);
 });
 assert.deepEqual(missing,neverUnvalued);
});
