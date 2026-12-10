import test from 'node:test';
import assert from 'node:assert/strict';
import {
 formatVirtualHourLabel,
 formatVirtualPath,
 isoVirtualKindLabel,
 isoVirtualRtPriceSourceLabel,
 isoVirtualRtSourceLabel,
 isoVirtualSettlementLabel,
 isoVirtualSideRoleLabel,
 isoVirtualValuationLabel,
} from '../dist/iso-markets-model.js';
import {instrumentWords,noteMeaning,positionRows,tileLabels} from '../dist/desk-model.js';
import {restoreTradeRequest} from '../dist/pending-command.js';
import {tradingInstrumentTypes} from '../dist/trading-instrument-types.js';

const rev={catalogId:'11111111-1111-1111-1111-111111111111',revisionId:'22222222-2222-2222-2222-222222222222'};

test('Slice 4 ISO virtual and UTC display labels use plain practitioner language',()=>{
 assert.equal(isoVirtualKindLabel('virtual_supply'),'Virtual supply (INC)');
 assert.equal(isoVirtualKindLabel('virtual_demand'),'Virtual demand (DEC)');
 assert.equal(isoVirtualKindLabel('up_to_congestion'),'Up-to-Congestion (UTC)');
 assert.equal(isoVirtualKindLabel('dam_ptp_obligation'),'DAM PTP Obligation');
 assert.equal(isoVirtualSettlementLabel('energy_da_rt_spread_v1'),'DA–RT energy LMP spread');
 assert.equal(isoVirtualSettlementLabel('pjm_utc_congestion_only_v1'),'PJM UTC congestion only');
 assert.equal(isoVirtualSettlementLabel('pjm_utc_congestion_plus_loss_v1'),'PJM UTC congestion + marginal loss');
 assert.equal(isoVirtualSettlementLabel('ercot_dam_ptp_spp_v1'),'ERCOT DAM PTP settlement point spread');
 assert.equal(isoVirtualRtSourceLabel('hourly_integrated_rt_lmp_v1'),'Hourly integrated RT LMP (or 12×5m mean)');
 assert.equal(isoVirtualRtSourceLabel('hourly_mean_15m_spp_v1'),'Hourly mean of 4×15m RT SPP');
 assert.equal(isoVirtualRtSourceLabel('hourly_mean_15m_fmm_lmp_v1'),'Hourly mean of 4×15m RT FMM LMP');
 assert.equal(isoVirtualValuationLabel('intraday_rt_forward_mark_v1'),'Intraday RT forward mark');
 assert.equal(isoVirtualValuationLabel('explicit_dart_spread_mark_v1'),'Explicit DART spread mark');
 assert.equal(isoVirtualRtPriceSourceLabel('settled_actual'),'Settled RT actual');
 assert.equal(isoVirtualRtPriceSourceLabel('intraday_forward_mark'),'Intraday RT forward mark');
 assert.equal(isoVirtualRtPriceSourceLabel('dart_spread_mark'),'Explicit DART spread mark');
 assert.equal(isoVirtualSideRoleLabel('da_award'),'DA cleared award');
 assert.equal(isoVirtualSideRoleLabel('rt_energy'),'RT energy floating');
 assert.equal(isoVirtualSideRoleLabel('rt_path'),'RT path floating');
 assert.equal(formatVirtualHourLabel(1,1),'HB 01');
 assert.equal(formatVirtualHourLabel(1,2),'HB 01 (2nd)');
 assert.equal(formatVirtualHourLabel(15,1),'HB 15');
 assert.equal(formatVirtualPath('NODE_A',null),'NODE_A');
 assert.equal(formatVirtualPath('NODE_A','NODE_B'),'NODE_A → NODE_B');
});

test('iso_virtual is registered in tradingInstrumentTypes, desk-model, and pending-command recovery',()=>{
 assert.ok(tradingInstrumentTypes.includes('iso_virtual'));
 assert.deepEqual(instrumentWords('iso_virtual'),{pill:'VIRTUAL',label:'DART P&L'});
 assert.equal(tileLabels.isoVirtualPv,'ISO virtual DART P&L');
 assert.match(noteMeaning('DA cleared & RT floating'),/cleared day-ahead strip/);

 const restored=restoreTradeRequest({
  path:'iso/virtuals/book',
  operationId:'cccccccc-cccc-4ccc-8ccc-cccccccccccc',
  body:{isoMarketCode:'pjm',virtualKind:'virtual_supply'},
  uncertain:true,
 });
 assert.equal(restored?.path,'iso/virtuals/book');
 assert.equal(restored?.uncertain,true);
});

test('desk-model projects ISO virtual INC, DEC, UTC, and ERCOT DAM PTP Blotter rows cleanly',()=>{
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
  deliveryFrom:'2020-11-01',
  deliveryTo:'2020-11-02',
  lots:null,
  unit:'MWh',
  quantitySpecification:{revision:rev,code:'power_mwh'},
  currency:'USD',
  currencyReference:{revision:rev,code:'usd'},
  priceUnitReference:{currency:{revision:rev,code:'usd'},quantity:{revision:rev,code:'power_mwh'},multiplier:'1'},
  priceUnitLabel:'USD/MWh',
  quoteMultiplier:'1',
  executedAt:'2020-10-31T18:00:00Z',
  executionPrice:null,
  mark:null,
  markMinusPrice:null,
  executionPnl:null,
  settlement:'unprocessed',
  unavailableReason:null,
  traderId:null,trader:'Desk Trader',traderCode:'trader',memo:null,
  booking:{tradeDate:'2020-10-31',legalEntity:'North Power LLC',counterparty:'PJM Settlement'},
  amountFormat:{decimals:2,tie:'to_even',group:true,trim:false},
  fixedAmountFormat:{decimals:2,tie:'to_even',group:true,trim:false},
 };

 const rows=positionRows([
  {
   ...base,
   instrumentType:'iso_virtual',
   contractIdentityKind:'iso_virtual',
   measure:'iso_virtual_dart_present_value',
   measureLabel:'ISO virtual DART P&L',
   tradeId:'33333333-3333-4333-8333-333333333401',
   bindingId:'44444444-4444-4444-8444-444444444401',
   tradeReference:'TR-000401',
   instrumentReference:'IN-000401',
   curve:'pjm:virtual_supply:NODE_A:2020-11-01',
   marketKey:'pjm:virtual_supply:NODE_A:2020-11-01',
   marketLabel:'PJM Virtual supply (INC) · NODE_A · 2020-11-01 (25h)',
   quantity:'250',
   fixedPrice:'42.50',
   presentValue:'1250.00',
   direction:'sell',
  },
  {
   ...base,
   instrumentType:'iso_virtual',
   contractIdentityKind:'iso_virtual',
   measure:'iso_virtual_dart_present_value',
   measureLabel:'ISO virtual DART P&L',
   tradeId:'33333333-3333-4333-8333-333333333402',
   bindingId:'44444444-4444-4444-8444-444444444402',
   tradeReference:'TR-000402',
   instrumentReference:'IN-000402',
   curve:'pjm:up_to_congestion:NODE_A->NODE_B:2020-11-01',
   marketKey:'pjm:up_to_congestion:NODE_A->NODE_B:2020-11-01',
   marketLabel:'PJM Up-to-Congestion (UTC) · NODE_A → NODE_B · 2020-11-01 (25h)',
   quantity:'125',
   fixedPrice:'6.00',
   presentValue:'-375.50',
   direction:'buy',
  },
 ],v=>v);

 assert.equal(rows.length,2);
 assert.equal(rows[0].pill,'VIRTUAL');
 assert.equal(rows[0].side,'Virtual supply (INC)');
 assert.equal(rows[0].exposure,'short');
 assert.equal(rows[0].value,'1250.00');
 assert.equal(rows[0].markNote,'DA cleared & RT floating');
 assert.equal(rows[0].priceNote,'By side');
 assert.equal(rows[1].pill,'VIRTUAL');
 assert.equal(rows[1].side,'Virtual demand / path');
 assert.equal(rows[1].exposure,'long');
 assert.equal(rows[1].value,'-375.50');
 assert.equal(rows[1].markNote,'DA cleared & RT floating');

 const unavail=positionRows([
  {
   ...base,
   instrumentType:'iso_virtual',
   contractIdentityKind:'iso_virtual',
   measure:'iso_virtual_dart_present_value',
   measureLabel:'ISO virtual DART P&L',
   tradeId:'33333333-3333-4333-8333-333333333403',
   bindingId:'44444444-4444-4444-8444-444444444403',
   tradeReference:'TR-000403',
   instrumentReference:'IN-000403',
   curve:'pjm:virtual_supply:NODE_CONFLICT:2020-11-01',
   marketKey:'pjm:virtual_supply:NODE_CONFLICT:2020-11-01',
   marketLabel:'PJM Virtual supply (INC) · NODE_CONFLICT · 2020-11-01 (25h)',
   quantity:'250',
   fixedPrice:'40.00',
   presentValue:null,
   direction:'sell',
   unavailableReason:'iso_virtual_rt_source_conflict',
  },
 ],v=>v);
 assert.equal(unavail.length,1);
 assert.equal(unavail[0].value,null);
 assert.match(unavail[0].unavailable??'',/5-minute real-time LMP actuals disagree/);
 assert.doesNotMatch(unavail[0].unavailable??'',/iso_virtual_rt_source_conflict/);
});
