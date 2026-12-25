import test from 'node:test';
import assert from 'node:assert/strict';
import {
 isoAccountRoleLabel,
 isoFtrAcquisitionKindLabel,
 isoFtrBillingPolicyLabel,
 isoFtrEntitlementBasisLabel,
 isoFtrExcessKindLabel,
 isoFtrFundingAttributionLabel,
 isoFtrValuationPolicyLabel,
} from '../dist/display-labels.js';
import {instrumentWords,noteMeaning,positionRows,tileLabels} from '../dist/desk-model.js';
import {restoreTradeRequest} from '../dist/pending-command.js';
import {tradingInstrumentTypes} from '../dist/trading-instrument-types.js';

const rev={catalogId:'11111111-1111-1111-1111-111111111111',revisionId:'22222222-2222-2222-2222-222222222222'};

test('ISO FTR display labels use plain domain language without raw wire enums',()=>{
 assert.equal(isoFtrValuationPolicyLabel('nodal_congestion_curve_v1'),'Nodal congestion curves');
 assert.equal(isoFtrValuationPolicyLabel('path_spread_curve_v1'),'Path spread curve');
 assert.equal(isoFtrValuationPolicyLabel('mark_to_auction_nodal_v1'),'Mark-to-auction (nodal)');
 assert.equal(isoFtrAcquisitionKindLabel('primary_auction'),'Primary auction award');
 assert.equal(isoFtrAcquisitionKindLabel('arr_self_schedule_zero_cost'),'ARR self-schedule (zero cost)');
 assert.equal(isoFtrAcquisitionKindLabel('secondary_transfer'),'Secondary transfer');
 assert.equal(isoFtrEntitlementBasisLabel('gross_target_allocation_v1'),'Gross target allocation');
 assert.equal(isoFtrEntitlementBasisLabel('iso_funded_passthrough_v1'),'ISO-funded passthrough');
 assert.equal(isoFtrBillingPolicyLabel('upfront_auction_invoice_v1'),'Upfront auction invoice');
 assert.equal(isoFtrBillingPolicyLabel('pro_rata_monthly_installment_v1'),'Pro-rata monthly installments');
 assert.equal(isoFtrBillingPolicyLabel('pro_rata_daily_installment_v1'),'Pro-rata daily installments');
 assert.equal(isoFtrBillingPolicyLabel('secondary_bilateral_v1'),'Secondary bilateral settlement');
 assert.equal(isoFtrExcessKindLabel('monthly_excess_allocation'),'Monthly excess allocation');
 assert.equal(isoFtrExcessKindLabel('annual_surplus_true_up'),'Annual surplus true-up');
 assert.equal(isoFtrExcessKindLabel('crr_balancing_account_distribution'),'CRR balancing account distribution');
 assert.equal(isoFtrFundingAttributionLabel('pro_rata_positive_targets_v1'),'Pro-rata to positive targets');
 assert.equal(isoAccountRoleLabel('ftr_participant'),'FTR / CRR participant');
});

test('iso_ftr_obligation is registered in tradingInstrumentTypes, desk-model and pending-command recovery',()=>{
 assert.ok(tradingInstrumentTypes.includes('iso_ftr_obligation'));
 assert.deepEqual(instrumentWords('iso_ftr_obligation'),{pill:'FTR',label:'PV'});
 assert.equal(tileLabels.isoFtrPv,'ISO FTR/CRR PV');
 assert.match(noteMeaning('Congestion & acquisition sides'),/nodal or path congestion sides/);

 const restored=restoreTradeRequest({path:'iso/ftr/book',operationId:'aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa',body:{isoMarketCode:'pjm'},uncertain:true});
 assert.equal(restored?.path,'iso/ftr/book');
 assert.equal(restored?.uncertain,true);
});

test('desk-model projects ISO FTR/CRR obligation Blotter rows with exact pill, side and valuation',()=>{
 const holding={
  instrumentType:'iso_ftr_obligation',
  contractIdentityKind:'iso_ftr_obligation',
  measure:'iso_ftr_contractual_present_value',
  measureLabel:'ISO FTR contractual PV',
  sideSchedules:false,
  tradeId:'33333333-3333-4333-8333-333333333333',
  bindingId:'44444444-4444-4444-8444-444444444444',
  revision:'1',
  tradeReference:'TR-000101',
  instrumentReference:'FTR-PJM-WEST-EAST',
  bookId:'55555555-5555-4555-8555-555555555555',
  book:'Power East',
  portfolioId:'66666666-6666-4666-8666-666666666666',
  portfolio:'North America Power',
  contractId:'77777777-7777-4777-8777-777777777777',
  curve:'pjm:WEST_HUB->EAST_HUB:on_peak',
  marketKey:'pjm:WEST_HUB->EAST_HUB:on_peak',
  marketLabel:'PJM Interconnection · WEST_HUB → EAST_HUB (On-Peak 5x16)',
  definitionRevisionId:'88888888-8888-4888-8888-888888888888',
  commodity:{code:'power',name:'Power'},
  deliveryFrom:'2026-06-01',
  deliveryTo:'2026-07-01',
  lots:null,
  quantity:'25',
  unit:'MW',
  quantitySpecification:{revision:rev,code:'power_mw'},
  currency:'USD',
  currencyReference:{revision:rev,code:'usd'},
  priceUnitReference:{currency:{revision:rev,code:'usd'},quantity:{revision:rev,code:'power_mw'},multiplier:'1'},
  priceUnitLabel:'USD/MW',
  quoteMultiplier:'1',
  executedAt:'2026-05-15T15:00:00Z',
  executionPrice:null,
  fixedPrice:'1450.25',
  mark:null,
  markMinusPrice:null,
  executionPnl:null,
  presentValue:'8425.5',
  settlement:'unprocessed',
  direction:'buy',
  unavailableReason:null,
  traderId:null,trader:'Desk Trader',traderCode:'trader',memo:null,
  booking:{tradeDate:'2026-05-15',legalEntity:'North Power LLC',counterparty:'PJM Settlement'},
  amountFormat:{decimals:2,tie:'to_even',group:true,trim:false},
  fixedAmountFormat:{decimals:2,tie:'to_even',group:true,trim:false},
 };
 const rows=positionRows([holding]);
 assert.equal(rows.length,1);
 assert.equal(rows[0].pill,'FTR');
 assert.equal(rows[0].side,'Long obligation');
 assert.equal(rows[0].exposure,'long');
 assert.equal(rows[0].value,'8425.5');
 assert.equal(rows[0].markNote,'Congestion & acquisition sides');

 // One obligation the close cannot value states its reason in its own row and leaves the others listed.
 const [unvalued,valued]=positionRows([{...holding,presentValue:null,unavailableReason:'iso_ftr_mta_missing'},holding]);
 assert.equal(unvalued.value,null);
 assert.equal(unvalued.unavailable,'No cleared auction mark for part of its delivery at this close');
 assert.equal(valued.value,'8425.5');
});
