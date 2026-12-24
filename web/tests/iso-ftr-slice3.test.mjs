import test from 'node:test';
import assert from 'node:assert/strict';
import {
 isoBidStatusLabel,
 isoCreditGroupLabel,
 isoFtrOptionSettlementLabel,
 isoFtrOptionValuationLabel,
 isoFtrVolatilityModeLabel,
 marginMethodFamilyLabel,
} from '../dist/display-labels.js';
import {instrumentWords,noteMeaning,positionRows,tileLabels} from '../dist/desk-model.js';
import {restoreTradeRequest} from '../dist/pending-command.js';
import {tradingInstrumentTypes} from '../dist/trading-instrument-types.js';

const rev={catalogId:'11111111-1111-1111-1111-111111111111',revisionId:'22222222-2222-2222-2222-222222222222'};

test('Slice 3 ISO FTR option, ARR, bid, and credit display labels use plain domain language',()=>{
 assert.equal(isoFtrOptionSettlementLabel('standard_da_spread_option_v1'),'Standard DA spread option');
 assert.equal(isoFtrOptionSettlementLabel('ercot_crr_option_hub_lz_v1'),'ERCOT Hub / Load Zone PTP option');
 assert.equal(isoFtrOptionSettlementLabel('ercot_rn_ptp_option_derated_v1'),'ERCOT §7.9.1.2 Resource-Node PTP option (derated)');
 assert.equal(isoFtrOptionValuationLabel('bachelier_hourly_spread_option_v1'),'Bachelier hourly spread option');
 assert.equal(isoFtrOptionValuationLabel('mark_to_auction_option_v1'),'Mark-to-auction (option)');
 assert.equal(isoFtrOptionValuationLabel('path_option_mark_v1'),'Path option forward mark');
 assert.equal(isoFtrVolatilityModeLabel('path_normal_spread_vol_v1'),'Path normal spread volatility');
 assert.equal(isoFtrVolatilityModeLabel('nodal_normal_vol_with_correlation_v1'),'Nodal normal volatilities & correlation');
 assert.equal(isoBidStatusLabel('ClearedFull'),'Cleared (full)');
 assert.equal(isoBidStatusLabel('ClearedPartial'),'Cleared (partial)');
 assert.equal(isoBidStatusLabel('Rejected'),'Rejected');
 assert.equal(isoBidStatusLabel('UnmatchedAward'),'Unmatched award');
 assert.equal(isoCreditGroupLabel('pjm_path_exposure'),'PJM path exposure');
 assert.equal(isoCreditGroupLabel('pjm_floor_and_adder'),'PJM minimum floor & undiversified adder');
 assert.equal(isoCreditGroupLabel('ercot_auction_exposure'),'ERCOT forward auction exposure');
 assert.equal(isoCreditGroupLabel('ercot_neg_obligation_buf'),'ERCOT negative obligation buffer');
 assert.match(marginMethodFamilyLabel('IsoPjmFtrCredit'),/PJM FTR/);
 assert.match(marginMethodFamilyLabel('IsoErcotCrrCredit'),/ERCOT CRR/);
});

test('iso_ftr_option and iso_arr are registered in tradingInstrumentTypes, desk-model and pending-command recovery',()=>{
 assert.ok(tradingInstrumentTypes.includes('iso_ftr_option'));
 assert.ok(tradingInstrumentTypes.includes('iso_arr'));
 assert.deepEqual(instrumentWords('iso_ftr_option'),{pill:'FTR OPT',label:'PV'});
 assert.deepEqual(instrumentWords('iso_arr'),{pill:'ARR',label:'PV'});
 assert.equal(tileLabels.isoFtrOptionPv,'ISO FTR/CRR option PV');
 assert.equal(tileLabels.isoArrPv,'ISO ARR PV');
 assert.match(noteMeaning('Option & acquisition sides'),/Bachelier/);
 assert.match(noteMeaning('Linked auction clearing'),/unconverted cash ARR/);

 const restored=restoreTradeRequest({path:'iso/ftr/options/book',operationId:'bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb',body:{isoMarketCode:'pjm'},uncertain:true});
 assert.equal(restored?.path,'iso/ftr/options/book');
 assert.equal(restored?.uncertain,true);
});

test('desk-model projects ISO FTR option and ARR Blotter rows cleanly (long/short option and active/converted ARR)',()=>{
 const base={
  sideSchedules:false,
  revision:'1',
  bookId:'55555555-5555-4555-8555-555555555555',
  book:'Power East',
  portfolioId:'66666666-6666-4666-8666-666666666666',
  portfolio:'North America Power',
  contractId:'77777777-7777-4777-8777-777777777777',
  definitionRevisionId:'88888888-8888-4888-8888-888888888888',
  commodity:{code:'power',name:'Power'},
  deliveryFrom:'2026-07-01',
  deliveryTo:'2026-08-01',
  lots:null,
  unit:'MW',
  quantitySpecification:{revision:rev,code:'power_mw'},
  currency:'USD',
  currencyReference:{revision:rev,code:'usd'},
  priceUnitReference:{currency:{revision:rev,code:'usd'},quantity:{revision:rev,code:'power_mw'},multiplier:'1'},
  priceUnitLabel:'USD/MW',
  quoteMultiplier:'1',
  executedAt:'2026-05-15T15:00:00Z',
  executionPrice:null,
  mark:null,
  markMinusPrice:null,
  executionPnl:null,
  settlement:'unprocessed',
  unavailableReason:null,
  traderId:null,trader:'Desk Trader',traderCode:'trader',memo:null,
  booking:{tradeDate:'2026-05-15',legalEntity:'North Power LLC',counterparty:'PJM Settlement'},
  amountFormat:{decimals:2,tie:'to_even',group:true,trim:false},
  fixedAmountFormat:{decimals:2,tie:'to_even',group:true,trim:false},
 };

 const holdings=[
  {
   ...base,
   instrumentType:'iso_ftr_option',
   contractIdentityKind:'iso_ftr_option',
   measure:'iso_ftr_option_contractual_present_value',
   measureLabel:'ISO FTR option contractual PV',
   tradeId:'33333333-3333-4333-8333-333333333301',
   bindingId:'44444444-4444-4444-8444-444444444401',
   tradeReference:'TR-000201',
   instrumentReference:'IN-000201',
   curve:'pjm:NODE_A->NODE_B:on_peak_5x16:option',
   marketKey:'pjm:NODE_A->NODE_B:on_peak_5x16:option',
   marketLabel:'PJM Interconnection Option · NODE_A → NODE_B (PJM 5x16 On-Peak)',
   quantity:'10',
   fixedPrice:'640',
   presentValue:'2150.25',
   direction:'buy',
  },
  {
   ...base,
   instrumentType:'iso_ftr_option',
   contractIdentityKind:'iso_ftr_option',
   measure:'iso_ftr_option_contractual_present_value',
   measureLabel:'ISO FTR option contractual PV',
   tradeId:'33333333-3333-4333-8333-333333333302',
   bindingId:'44444444-4444-4444-8444-444444444402',
   tradeReference:'TR-000202',
   instrumentReference:'IN-000201',
   curve:'pjm:NODE_A->NODE_B:on_peak_5x16:option',
   marketKey:'pjm:NODE_A->NODE_B:on_peak_5x16:option',
   marketLabel:'PJM Interconnection Option · NODE_A → NODE_B (PJM 5x16 On-Peak)',
   quantity:'-1',
   fixedPrice:'640',
   presentValue:'-215.025',
   direction:'sell',
  },
  {
   ...base,
   instrumentType:'iso_arr',
   contractIdentityKind:'iso_arr',
   measure:'iso_arr_contractual_present_value',
   measureLabel:'ISO ARR contractual PV',
   tradeId:'33333333-3333-4333-8333-333333333303',
   bindingId:'44444444-4444-4444-8444-444444444403',
   tradeReference:'TR-000203',
   instrumentReference:'IN-000203',
   curve:'pjm:NODE_A->NODE_B:on_peak_5x16:arr:Stage 1A',
   marketKey:'pjm:NODE_A->NODE_B:on_peak_5x16:arr:Stage 1A',
   marketLabel:'PJM Interconnection ARR (Stage 1A) · NODE_A → NODE_B (PJM 5x16 On-Peak)',
   quantity:'30',
   fixedPrice:null,
   presentValue:'19200',
   direction:'buy',
  },
  {
   ...base,
   instrumentType:'iso_arr',
   contractIdentityKind:'iso_arr',
   measure:'iso_arr_contractual_present_value',
   measureLabel:'ISO ARR contractual PV',
   tradeId:'33333333-3333-4333-8333-333333333304',
   bindingId:'44444444-4444-4444-8444-444444444404',
   tradeReference:'TR-000204',
   instrumentReference:'IN-000203',
   curve:'pjm:NODE_A->NODE_B:on_peak_5x16:arr:Stage 1A',
   marketKey:'pjm:NODE_A->NODE_B:on_peak_5x16:arr:Stage 1A',
   marketLabel:'PJM Interconnection ARR (Stage 1A) · NODE_A → NODE_B (PJM 5x16 On-Peak)',
   quantity:'0',
   fixedPrice:null,
   presentValue:'0',
   direction:'buy',
  },
 ];
 const rows=positionRows(holdings);

 assert.equal(rows.length,4);
 assert.equal(rows[0].pill,'FTR OPT');
 assert.equal(rows[0].side,'Long option');
 assert.equal(rows[0].exposure,'long');
 assert.equal(rows[0].markNote,'Option & acquisition sides');

 assert.equal(rows[1].pill,'FTR OPT');
 assert.equal(rows[1].side,'Sold option');
 assert.equal(rows[1].exposure,'short');

 assert.equal(rows[2].pill,'ARR');
 assert.equal(rows[2].side,'Cash ARR');
 assert.equal(rows[2].exposure,'long');
 assert.equal(rows[2].priceUnit,null);
 assert.equal(rows[2].markNote,'Linked auction clearing');

 assert.equal(rows[3].pill,'ARR');
 assert.equal(rows[3].side,'Converted ARR');
 assert.equal(rows[3].exposure,'flat');
 assert.equal(rows[3].value,'0');

 // Options and ARRs the close cannot value state their reasons in their own rows and leave the others listed.
 const [option,shortOption,arr,converted]=positionRows([
  {...holdings[0],presentValue:null,unavailableReason:'ercot_rn_option_determinants_missing'},holdings[1],
  {...holdings[2],presentValue:null,unavailableReason:'iso_arr_clearing_missing'},holdings[3],
 ]);
 assert.deepEqual([option.value,option.unavailable],[null,'ERCOT derating and hedge value determinants are missing for one or more settled hours']);
 assert.deepEqual([arr.value,arr.unavailable],[null,'Linked auction clearing prices are unavailable at this close']);
 assert.deepEqual([shortOption.value,converted.value],['-215.025','0']);
});
