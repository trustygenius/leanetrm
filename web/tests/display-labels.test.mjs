import test from 'node:test';
import assert from 'node:assert/strict';
import {
 instrumentKindLabel,
 accountClassLabel,
 marginComponentLabel,
 marginResultKindLabel,
 positionReconciliationLabel,
 reconciliationStatusLabel,
 provenanceLabel,
 settlementRoleLabel,
 publicationStateLabel,
 executionStatusLabel,
 executionPositionEffectLabel,
 intakeKindLabel,
 connectorLabel,
 clearingMethodLabel,
 clearingProgramLabel,
 marginMethodFamilyLabel,
 marginExclusionReasonLabel,
 formatContractKeyLabel,
 permissionLabel,
 humanCode,
} from '../dist/display-labels.js';
import {friendly} from '../dist/market-view.js';
import {evidenceText} from '../dist/evidence-display.js';

test('display-labels translates clearing, exchange and margin wire codes into plain domain text',()=>{
 assert.equal(instrumentKindLabel('Future'),'Future');
 assert.equal(instrumentKindLabel('FuturesOption'),'Futures option');
 assert.equal(instrumentKindLabel('ClearedSwap'),'Cleared swap');
 assert.equal(accountClassLabel('CustomerSegregated'),'Customer segregated');
 assert.equal(accountClassLabel('HouseProprietary'),'House proprietary');
 assert.equal(accountClassLabel('ClearedSwapsCustomer'),'Cleared swaps customer');
 assert.equal(marginComponentLabel('InitialMargin'),'Initial margin');
 assert.equal(marginComponentLabel('MaintenanceMargin'),'Maintenance margin');
 assert.equal(marginComponentLabel('VariationMargin'),'Variation margin');
 assert.equal(marginComponentLabel('DeliveryAddOn'),'Delivery add-on');
 assert.equal(marginResultKindLabel('InternalEstimate'),'Internal estimate');
 assert.equal(marginResultKindLabel('ExternalStatedRequirement'),'Clearing-house stated requirement');
 assert.equal(marginResultKindLabel('SyntheticProxy'),'Synthetic proxy');
 assert.equal(positionReconciliationLabel('QuantityMismatch'),'Quantity mismatch');
 assert.equal(positionReconciliationLabel('MissingInBook'),'Missing in book');
 assert.equal(reconciliationStatusLabel('VarianceObserved'),'Variance observed');
 assert.equal(reconciliationStatusLabel('CoverageIncomplete'),'Coverage incomplete');
 assert.equal(provenanceLabel('OperatorRetainedFile'),'Operator-uploaded file');
 assert.equal(provenanceLabel('SyntheticProxy'),'Offline test data (simulated)');
 assert.equal(settlementRoleLabel('daily_settlement'),'Daily settlement');
 assert.equal(publicationStateLabel('preliminary'),'Preliminary');
 assert.equal(publicationStateLabel('final'),'Final');
 assert.equal(executionStatusLabel('Bust'),'Busted (cancelled)');
 assert.equal(executionPositionEffectLabel('Open'),'Opening');
 assert.equal(executionPositionEffectLabel('Close'),'Closing');
 assert.equal(intakeKindLabel('trade_executions'),'Trade executions');
 assert.equal(intakeKindLabel('clearing_statements'),'Clearing statements');
 assert.equal(connectorLabel('cme_settlement_prices'),'CME settlement prices');
 assert.equal(clearingMethodLabel('DAILY_MTM'),'Daily mark-to-market');
 assert.equal(clearingProgramLabel('ENERGY_SPAN2'),'Energy SPAN 2');
 assert.equal(marginMethodFamilyLabel('InternalScenarioScan'),'Internal scenario scan');
 assert.equal(marginMethodFamilyLabel('CmeSpanLegacy'),'SPAN risk array');
 assert.equal(marginExclusionReasonLabel('missing_direct_observation'),'Missing market price at this close');
 assert.equal(marginExclusionReasonLabel('market_inputs_missing'),'Booked market inputs are unavailable at this close');
});

test('display-labels formats pipe-delimited contract keys, permissions and unknown fallback codes cleanly',()=>{
 assert.equal(formatContractKeyLabel('NYMEX|SYN_NG|SYN_NG_202602|2026-02|Future||'),'SYN_NG_202602 · Feb 2026 (Future)');
 assert.equal(formatContractKeyLabel('NYMEX|SYN_ON|SYN_ON_202602_C350|2026-02|FuturesOption|Call|3.50'),'SYN_ON_202602_C350 · Feb 2026 (Futures option · Call 3.50)');
 assert.equal(permissionLabel('RunJobs'),'run jobs');
 assert.equal(permissionLabel('ReadMarketData'),'read market data');
 assert.equal(permissionLabel('ReadTrades'),'read trades');
 assert.equal(permissionLabel('PublishMarketData'),'publish market data');
 assert.equal(humanCode('cancellation_requested'),'Cancellation requested');
 assert.equal(friendly('publishedfixing'),'Published fixing');
});

test('evidenceText formats expanded UTC instant keys in the user timezone while keeping payment dates and exactValues intact',()=>{
 const receipt={
  observedAt:'2026-01-01T00:30:00Z',
  valuationAt:'2026-01-01T00:30:00Z',
  coverageFrom:'2026-01-01T00:30:00Z',
  coverageTo:'2026-01-02T00:30:00Z',
  completedAt:'2026-01-01T00:30:15Z',
  paymentAt:'2026-02-01T00:00:00Z',
 };
 const formatted=evidenceText(receipt,{timeZone:'America/Chicago'});
 assert.match(formatted,/Observed At: Dec 31, 2025, 6:30 PM CST/);
 assert.match(formatted,/Valuation At: Dec 31, 2025, 6:30 PM CST/);
 assert.match(formatted,/Coverage From: Dec 31, 2025, 6:30 PM CST/);
 assert.match(formatted,/Coverage To: Jan 1, 2026, 6:30 PM CST/);
 assert.match(formatted,/Completed At: 2025-12-31 18:30:15 UTC-06:00 · America\/Chicago/);
 assert.match(formatted,/Payment At: 2026-02-01T00:00:00Z/);
 const exact=evidenceText(receipt,{exactValues:true,timeZone:'America/Chicago'});
 assert.match(exact,/"2026-01-01T00:30:00Z"/);
});

test('display-labels names facility assessments and allocation states in plain terms',async()=>{
 const {facilityConstraintLabel,facilityAllocationStateLabel}=await import('../dist/display-labels.js');
 assert.equal(facilityConstraintLabel('breached'),'Limit breached');
 assert.equal(facilityConstraintLabel('unassessed'),'Unassessed');
 assert.equal(facilityAllocationStateLabel('no_current_allocation'),'Removed from plan');
});
