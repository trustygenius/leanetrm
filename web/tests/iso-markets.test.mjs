import test from 'node:test';
import assert from 'node:assert/strict';
import {
 isoAuctionKindLabel,isoAuctionStatusLabel,isoCapacityMarketLabel,
 isoErcotSpTypeLabel,isoFtrBillingLabel,isoFtrMeasureLabel,isoLmpStructureLabel,
 isoNodeKindLabel,isoPriceMeasureLabel,isoPriceUnitBasisLabel,isoProvenanceLabel,
 isoRightTypeLabel,isoSeriesRoleLabel,isoTouSelectionLabel,isoVirtualRtBasisLabel,
} from '../dist/display-labels.js';
import {
 buildTopologyQuery,formatClockDescription,formatCongestionSign,formatCurrencyAmount,formatDateRange,
} from '../dist/iso-markets-model.js';
import {consoleMenu} from '../dist/console-menu.js';
import {pageReport,reportedPages} from '../dist/assistant-pages.js';

test('ISO display label maps cover every wire enum without raw snake_case leakage',()=>{
 assert.equal(isoLmpStructureLabel('energy_congestion_loss'),'Energy, congestion & loss');
 assert.equal(isoLmpStructureLabel('single_spp'),'Single settlement point price');
 assert.equal(isoVirtualRtBasisLabel('hourly_integrated_rt_lmp'),'Hourly integrated real-time LMP');
 assert.equal(isoVirtualRtBasisLabel('hourly_mean_15m_spp'),'Hourly mean of 15-minute SPP');
 assert.equal(isoVirtualRtBasisLabel('hourly_mean_15m_fmm_lmp'),'Hourly mean of 15-minute FMM LMP');
 assert.equal(isoFtrMeasureLabel('congestion_component'),'Congestion component');
 assert.equal(isoFtrMeasureLabel('settlement_point_price'),'Settlement point price');
 assert.equal(isoFtrBillingLabel('pro_rata_monthly'),'Pro-rata monthly');
 assert.equal(isoCapacityMarketLabel('not_applicable'),'Energy-only (no capacity market)');
 assert.equal(isoNodeKindLabel('resource_node'),'Resource node');
 assert.equal(isoErcotSpTypeLabel('LZ_DC'),'DC tie load zone');
 assert.equal(isoErcotSpTypeLabel('PCCRN'),'Private-use combined-cycle resource node');
 assert.equal(isoTouSelectionLabel('weekend_on_peak'),'Weekend & holiday peak');
 assert.equal(isoSeriesRoleLabel('rt_physical_interval_lmp'),'Real-time physical interval LMP');
 assert.equal(isoPriceMeasureLabel('loss_component'),'Marginal loss component');
 assert.equal(isoPriceMeasureLabel('ancillary_clearing_price'),'Ancillary clearing price');
 assert.equal(isoAuctionKindLabel('balance_of_planning_period'),'Balance of planning period');
 assert.equal(isoRightTypeLabel('obligation'),'Obligation');
 assert.equal(isoPriceUnitBasisLabel('per_mw_hour'),'Per MW-hour');
 assert.equal(isoPriceUnitBasisLabel('per_mw_period'),'Per MW-period');
 assert.equal(isoPriceUnitBasisLabel('per_mw_calendar_day'),'Per MW-calendar day');
 assert.equal(isoPriceUnitBasisLabel('mixed'),'Mixed unit bases');
 assert.equal(isoAuctionStatusLabel('cleared'),'Cleared');
 assert.equal(isoProvenanceLabel('OperatorRetainedFile'),'Operator-retained file');
});

test('ISO presentation helpers format MISO fixed-EST clock, IANA zones, half-hour offsets, NYISO sign, dates, and topology query',()=>{
 const base={
  code:'miso',name:'MISO',clockCode:'miso_est',currencyCode:'usd',energyQuantityCode:'power_mwh',powerQuantityCode:'power_mw',
  holidayCalendarCode:'nerc',daSettlementMinutes:60,rtPhysicalSettlementMinutes:5,rtFmmMinutes:null,
  rtVirtualSettlementBasis:'hourly_integrated_rt_lmp',lmpStructure:'energy_congestion_loss',congestionPayoffSign:1,
  ftrSettlementMeasure:'congestion_component',ftrSupportsOptions:false,ftrBillingStyle:'pro_rata_daily',
  capacityMarketKind:'pra',lmpSumTolerance:'0.01',clockKind:'fixed_offset',clockIanaZone:null,
  clockFixedOffsetSeconds:-18000,clockTzdbVersion:null,
 };
 assert.equal(formatClockDescription(base),'UTC−05:00 (fixed, no DST)');
 assert.equal(formatClockDescription({...base,clockFixedOffsetSeconds:19800}),'UTC+05:30 (fixed, no DST)');
 assert.equal(formatClockDescription({...base,clockKind:'iana',clockIanaZone:'America/New_York',clockFixedOffsetSeconds:null}),'America/New York');
 assert.match(formatCongestionSign(-1),/Negative/);
 assert.match(formatCongestionSign(1),/Positive/);
 assert.equal(formatDateRange('2026-07-01','2026-08-01'),'2026-07-01 to 2026-08-01');
 assert.equal(formatDateRange('2026-07-01',null),'2026-07-01 onward');
 assert.equal(formatCurrencyAmount('1250','usd'),'1250 USD');
 assert.equal(formatCurrencyAmount(null,'usd'),'—');
 assert.equal(
  buildTopologyQuery({iso:'pjm',nodeKind:'hub',search:'WEST',limit:50,offset:100,snapshotId:'snap-1'}),
  'iso/topology?iso=pjm&nodeKind=hub&search=WEST&limit=50&offset=100&snapshotId=snap-1'
 );
});

test('ISO markets console entry and assistant page reports stay closed and consistent',()=>{
 const menu=consoleMenu({pageAvailable:p=>p==='iso-markets'||p==='gas-setup',tables:['locations','iso_markets']});
 const physical=menu.find(g=>g.id==='physical');
 assert.ok(physical);
 const entry=physical.entries.find(e=>e.id==='iso-markets');
 assert.ok(entry);
 assert.equal(entry.name,'ISO markets & nodes');
 assert.deepEqual(entry.alsoTables,['iso_markets']);
 assert.ok(reportedPages.includes('iso_markets'));
 assert.ok(reportedPages.includes('iso_auctions'));
 assert.deepEqual(pageReport({page:'iso-markets'}),{panels:[{panelId:'main',kind:'iso_markets',selection:{}}],focusedPanelId:'main'});
 assert.deepEqual(pageReport({page:'iso-auctions'}),{panels:[{panelId:'main',kind:'iso_auctions',selection:{}}],focusedPanelId:'main'});
});

test('ISO dependent choices offer only the chosen market and every market when none is chosen',async()=>{
 const {rowsForMarket}=await import('../dist/iso-markets-model.js');
 const models=[
  {id:'m1',isoMarketCode:'pjm',modelCode:'PJM 2026-06'},
  {id:'m2',isoMarketCode:'miso',modelCode:'MISO 2026-06'},
  {id:'m3',isoMarketCode:'pjm',modelCode:'PJM 2026-09'},
 ];
 assert.deepEqual(rowsForMarket(models,'pjm').map(m=>m.id),['m1','m3']);
 assert.deepEqual(rowsForMarket(models,'miso').map(m=>m.id),['m2']);
 assert.deepEqual(rowsForMarket(models,'ercot'),[]);
 assert.deepEqual(rowsForMarket(models,'').map(m=>m.id),['m1','m2','m3']);
});
