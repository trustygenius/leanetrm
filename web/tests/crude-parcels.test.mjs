import test from 'node:test';
import assert from 'node:assert/strict';
import {
  apiMpms111Method,
  buildAllocationCommand,
  buildCreateCommand,
  buildMeasureCommand,
  directMeasurementMethod,
  labelOf,
  transportModes,
} from '../dist/crude-parcels-model.js';

const origin = {
  deliveryReferenceCatalogId: '10000000-0000-0000-0000-000000000001',
  deliveryReferenceRevisionId: '20000000-0000-0000-0000-000000000001',
  commodityCode: 'synthetic_crude',
  gradeCode: 'synthetic_grade_a',
  gradeName: 'Synthetic grade A',
  quantityCode: 'synthetic_crude_quantity',
  unitCode: 'petroleum_barrel',
  unitSymbol: 'bbl',
  facilityCode: 'test_facility_a',
  facilityName: 'Export terminal',
  custodyPointCode: 'test_delivery_point_a',
  custodyPointName: 'Berth 1',
};

const entity = { id: '30000000-0000-0000-0000-000000000001', revision: 1, name: 'Synthetic Entity' };

test('buildCreateCommand retains explicit grade/point references and refuses cross-grade mismatches', () => {
  const cmd = buildCreateCommand({
    parcelKey: ' CARGO-01 ',
    transportMode: 'marine_vessel',
    entity,
    origin,
    destination: { ...origin, custodyPointCode: 'test_delivery_point_b', custodyPointName: 'Jetty 2' },
    stage: 'planned',
    liftingFrom: '2026-06-01T00:00:00Z',
    liftingTo: '2026-06-03T00:00:00Z',
    quantity: '100000',
    carrierReference: 'MT-SYNTH-01',
    discrepancyTolerancePercent: '',
    evidence: 'Schedule confirmation',
  });
  assert.equal(cmd.kind, 'create');
  assert.equal(cmd.parcelKey, 'CARGO-01');
  assert.equal(cmd.discrepancyTolerancePercent, null);
  assert.equal(labelOf(transportModes, 'marine_vessel'), 'Marine vessel');

  assert.throws(
    () => buildCreateCommand({
      parcelKey: 'CARGO-02',
      transportMode: 'pipeline',
      entity,
      origin,
      destination: { ...origin, gradeCode: 'other_grade' },
      stage: 'planned',
      liftingFrom: '2026-06-01T00:00:00Z',
      liftingTo: '2026-06-02T00:00:00Z',
      quantity: '50000',
      carrierReference: 'BATCH-1',
      discrepancyTolerancePercent: '0.25',
      evidence: 'Mismatch',
    }),
    /same exact grade/,
  );
});

test('buildMeasureCommand separates direct NSV from API MPMS 11.1 without client math', () => {
  const direct = buildMeasureCommand({
    parcelId: '40000000-0000-0000-0000-000000000001',
    expectedStateVersion: 1,
    role: 'load_shore',
    ticketKey: 'BL-01',
    expectedPreviousMeasurementId: null,
    observedAt: '2026-06-02T10:00:00Z',
    method: directMeasurementMethod,
    netStandardVolume: '100000',
    grossStandardVolume: '',
    bswPercent: '',
    obqRobVolume: '',
    evidence: 'Certified ticket',
  });
  assert.equal(direct.method, directMeasurementMethod);
  assert.equal(direct.netStandardVolume, '100000');
  assert.equal(direct.grossStandardVolume, null);
  assert.equal('computedVcf' in direct, false);

  const mpms = buildMeasureCommand({
    parcelId: '40000000-0000-0000-0000-000000000001',
    expectedStateVersion: 2,
    role: 'discharge_shore',
    ticketKey: 'OUT-01',
    expectedPreviousMeasurementId: null,
    observedAt: '2026-06-11T16:00:00Z',
    method: apiMpms111Method,
    commodityGroup: 'crude_oil',
    grossObservedVolume: '10000',
    observedTemperature: '85',
    temperatureScale: 'fahrenheit',
    gaugePressurePsi: '100',
    densityBasis: 'api_60f',
    densityInput: '35',
    glassHydrometerCorrection: false,
    bswPercent: '0.25',
    meterFactor: '1.0012',
    vcfDecimalPlaces: 5,
    volumeDecimalPlaces: 2,
    obqRobVolume: '12.5',
    evidence: 'Outturn LACT ticket',
  });
  assert.equal(mpms.method, apiMpms111Method);
  assert.equal(mpms.vcfDecimalPlaces, 5);
  assert.equal(mpms.glassHydrometerCorrection, false);
  assert.equal('netStandardVolume' in mpms, false);
});

test('buildAllocationCommand nulls trade fields on owned inventory and refuses empty plans', () => {
  const alloc = buildAllocationCommand({
    parcelId: '40000000-0000-0000-0000-000000000001',
    expectedStateVersion: 3,
    expectedAllocationPlanId: null,
    lines: [
      { role: 'supply', custodySide: 'origin', tradeId: '50000000-0000-0000-0000-000000000001', tradeRevision: 1, quantity: '100000' },
      { role: 'owned_inventory', custodySide: 'destination', tradeId: 'ignored', tradeRevision: 1, quantity: '24720' },
    ],
    evidence: 'Alloc',
  });
  const lines = alloc.lines;
  assert.equal(lines[1].tradeId, null);
  assert.equal(lines[1].tradeRevision, null);
  assert.throws(
    () => buildAllocationCommand({ parcelId: '40000000-0000-0000-0000-000000000001', expectedStateVersion: 1, expectedAllocationPlanId: null, lines: [], evidence: 'Empty' }),
    /at least one/,
  );
});

test('buildMeasureCommand refuses empty decimal places instead of silently coercing to 0 (H5)', () => {
  assert.throws(
    () => buildMeasureCommand({
      parcelId: '40000000-0000-0000-0000-000000000001',
      expectedStateVersion: 2,
      role: 'load_shore',
      ticketKey: 'BL-01',
      expectedPreviousMeasurementId: null,
      observedAt: '2026-06-02T10:00:00Z',
      method: apiMpms111Method,
      commodityGroup: 'crude_oil',
      grossObservedVolume: '10000',
      observedTemperature: '85',
      temperatureScale: 'fahrenheit',
      gaugePressurePsi: '0',
      densityBasis: 'api_60f',
      densityInput: '35',
      glassHydrometerCorrection: false,
      bswPercent: '0',
      meterFactor: '1',
      vcfDecimalPlaces: '5',
      volumeDecimalPlaces: '',
      obqRobVolume: '',
      evidence: 'Blank volume decimal places must fail',
    }),
    /volume decimal places/,
  );
  assert.throws(
    () => buildMeasureCommand({
      parcelId: '40000000-0000-0000-0000-000000000001',
      expectedStateVersion: 2,
      role: '',
      ticketKey: 'BL-01',
      expectedPreviousMeasurementId: null,
      observedAt: '2026-06-02T10:00:00Z',
      method: directMeasurementMethod,
      netStandardVolume: '10000',
      grossStandardVolume: '',
      bswPercent: '',
      obqRobVolume: '',
      evidence: 'Blank role must fail',
    }),
    /custody role/,
  );
});

test('restoreTradeRequest preserves crude/parcels/record pending commands for reload recovery', async () => {
  const { restoreTradeRequest } = await import('../dist/pending-command.js');
  const saved = restoreTradeRequest({
    path: 'crude/parcels/record',
    operationId: '11111111-1111-4111-8111-111111111111',
    body: { command: { kind: 'create' } },
    uncertain: true,
  });
  assert.equal(saved?.path, 'crude/parcels/record');
  assert.equal(saved?.uncertain, true);
});

test('allocation replacement retains an explicitly selected native receipt identity',()=>{
 const command=buildAllocationCommand({parcelId:'parcel',expectedStateVersion:7,expectedAllocationPlanId:'prior',
  lines:[{role:'supply',custodySide:'origin',tradeId:'purchase',tradeRevision:1,quantity:'100',nativeEventId:'receipt'}],evidence:'Synthetic adoption'});
 assert.equal(command.lines[0].nativeEventId,'receipt');assert.equal(command.lines[0].quantity,'100');
});

test('crude parcel cost command builders enforce explicit inputs, closed cause/state transitions and reload recovery', async () => {
  const m = await import('../dist/crude-parcel-costs-model.js');
  const { restoreTradeRequest } = await import('../dist/pending-command.js');

  assert.deepEqual(m.allowedRevisionCausesForState('estimate').map(([c]) => c), ['estimate_revision', 'actualization']);
  assert.deepEqual(m.allowedRevisionCausesForState('actual').map(([c]) => c), ['actual_correction']);
  assert.equal(m.revisionTargetStateForCause('estimate_revision'), 'estimate');
  assert.equal(m.revisionTargetStateForCause('actualization'), 'actual');
  assert.equal(m.revisionTargetStateForCause('actual_correction'), 'actual');
  assert.throws(() => m.revisionTargetStateForCause('prior_period_restatement'), /revision cause/);

  const parcelId = '40000000-0000-0000-0000-000000000001';
  const planId = '40000000-0000-0000-0000-000000000002';
  const headId = '40000000-0000-0000-0000-000000000003';
  const claimId = '40000000-0000-0000-0000-000000000004';
  const prevRevId = '40000000-0000-0000-0000-000000000005';
  const catId = '10000000-0000-0000-0000-000000000001';
  const revId = '20000000-0000-0000-0000-000000000001';
  const srcVer = 'a'.repeat(64);

  const acqReceipt = m.buildAdoptAcquisitionCommand({
    parcelId, planId, expectedHeadId: null, sourceVersion: srcVer,
    previousEvidenceId: null, sourceKind: 'receipt', invoiceId: null, evidence: 'Goods-only receipt',
  });
  assert.equal(acqReceipt.goodsCoverage, 'goods_only_v1');
  assert.equal(acqReceipt.invoiceId, null);
  assert.throws(() => m.buildAdoptAcquisitionCommand({
    parcelId, planId, expectedHeadId: null, sourceVersion: srcVer,
    previousEvidenceId: null, sourceKind: 'invoice', invoiceId: null, evidence: 'Missing invoice',
  }), /active purchase invoice/);

  const noFreight = m.buildAdoptFreightCommand({
    parcelId, planId, expectedHeadId: headId, sourceVersion: srcVer,
    coverage: 'no_freight', currencyCatalogId: catId, currencyRevisionId: revId, currencyCode: 'usd',
    claims: [], evidence: 'Confirmed zero inbound freight',
  });
  assert.equal(noFreight.coverage, 'no_freight');
  assert.deepEqual(noFreight.claims, []);
  assert.throws(() => m.buildAdoptFreightCommand({
    parcelId, planId, expectedHeadId: headId, sourceVersion: srcVer,
    coverage: 'selected_claims', currencyCatalogId: catId, currencyRevisionId: revId, currencyCode: 'usd',
    claims: [], evidence: 'Empty claims must fail',
  }), /at least one/);

  const actualRev = m.buildReviseFreightCommand({
    parcelId, planId, expectedHeadId: headId, sourceVersion: srcVer,
    claimId, previousRevisionId: prevRevId,
    currencyCatalogId: catId, currencyRevisionId: revId, currencyCode: 'usd',
    cause: 'actualization', amount: '120000', reason: 'Final carrier invoice',
    documentKey: 'INV-120', documentRevision: '1', lineKey: '1',
    documentDate: '2021-01-14', evidence: 'Carrier invoice PDF',
  });
  assert.equal(actualRev.state, 'actual');
  assert.equal(actualRev.documentDate, '2021-01-14');
  assert.throws(() => m.buildReviseFreightCommand({
    parcelId, planId, expectedHeadId: headId, sourceVersion: srcVer,
    claimId, previousRevisionId: prevRevId,
    currencyCatalogId: catId, currencyRevisionId: revId, currencyCode: 'usd',
    cause: 'actualization', amount: '120000', reason: 'Missing date',
    documentKey: 'INV-120', documentRevision: '1', lineKey: '1',
    documentDate: null, evidence: 'Carrier invoice',
  }), /calendar date/);

  const estRev = m.buildReviseFreightCommand({
    parcelId, planId, expectedHeadId: headId, sourceVersion: srcVer,
    claimId, previousRevisionId: prevRevId,
    currencyCatalogId: catId, currencyRevisionId: revId, currencyCode: 'usd',
    cause: 'estimate_revision', amount: '95000', reason: 'Updated accrual',
    documentKey: 'ACC-95', documentRevision: '2', lineKey: '1',
    documentDate: '2021-01-14', evidence: 'Broker note',
  });
  assert.equal(estRev.state, 'estimate');
  assert.equal(estRev.documentDate, null);

  assert.equal(m.isKnownCostRejection('crude_cost_stale'), true);
  assert.equal(m.isKnownCostRejection('crude_cost_outcome_unknown'), false);
  assert.equal(m.isKnownCostRejection(undefined), false);

  assert.equal(m.acquisitionStatusLabel('invoice_void'), 'Invoice voided — evidence repair required');
  assert.equal(m.freightCoverageLabel('unselected'), 'Not selected');
  assert.equal(m.incompleteReasonLabel('freight_coverage_missing'), 'Inbound freight coverage has not been selected.');
  assert.equal(m.formatSignedMoneyDisplay('20000', 'USD'), '+20000 USD');
  assert.equal(m.formatSignedMoneyDisplay('-5000', 'USD'), '-5000 USD');

  const saved = restoreTradeRequest({
    path: 'crude/parcels/cost-scope/record',
    operationId: '22222222-2222-4222-8222-222222222222',
    body: { command: { kind: 'revise_freight' } },
    uncertain: true,
    label: 'Revise inbound freight claim',
  });
  assert.equal(saved?.path, 'crude/parcels/cost-scope/record');
  assert.equal(saved?.label, 'Revise inbound freight claim');
});
