import test from 'node:test';
import assert from 'node:assert/strict';
import {instrumentWords, noteMeaning, positionRows, tileLabels} from '../dist/desk-model.js';
import {tradingInstrumentTypes} from '../dist/trading-instrument-types.js';
import {valuationReason} from '../dist/valuation-status.js';

test('PJM generation identifies unpaid revenue and explains an incomplete holding', () => {
  assert.ok(tradingInstrumentTypes.includes('iso_generation'));
  assert.deepEqual(instrumentWords('iso_generation'), {pill:'GEN', label:'PV'});
  assert.equal(tileLabels.isoGenerationPv, 'Unpaid generation revenue');
  assert.match(valuationReason('iso_generation_gap', 'iso_generation'), /unpaid interval/i);
  assert.match(valuationReason('iso_generation_source_ambiguous', 'iso_generation'), /multiple/i);
});

test('the generation row shows an exact value or an explanation with no quoted price', () => {
  const holding = {
    instrumentType:'iso_generation', contractIdentityKind:'iso_generation',
    measure:'iso_generation_present_value', measureLabel:'Unpaid generation revenue',
    marketLabel:'PJM generation · Unit A', curve:'pjm:unit_a:node_a', projectionCurves:['unit_rt'],
    quantity:'1', unit:'whole position', commodity:{code:'power', name:'Power'},
    quantitySpecification:{code:'power', revision:{catalogId:'catalog', revisionId:'revision'}},
    mark:null, currency:'USD', deliveryFrom:'2020-12-18', deliveryTo:'2020-12-20',
    presentValue:'-25000', unavailableReason:null,
  };
  const [valued, gap] = positionRows([holding, {...holding, presentValue:null, unavailableReason:'iso_generation_gap'}]);
  assert.equal(valued.value, '-25000');
  assert.equal(valued.price, null);
  assert.match(noteMeaning(valued.markNote), /open deviations/);
  assert.equal(gap.value, null);
  assert.match(gap.unavailable, /unpaid interval/);
});
