import test from 'node:test';
import assert from 'node:assert/strict';
import {formatReceivedRow,formatMatchRow,receivedStates,receivedKinds} from '../dist/settlement-received-model.js';

test('formatReceivedRow displays backend totals and optional agreement without client-side arithmetic',()=>{
 const row=formatReceivedRow({
  id:'11111111-1111-1111-1111-111111111111',
  legalEntity:{id:'e1',revision:1,name:'Entity A'},
  counterparty:{id:'p1',revision:1,name:'Storage Operator B'},
  agreementCode:null,
  serviceMonth:'2026-02-01',
  counterpartyReference:'OP-INV-2026-02',
  documentKind:'invoice',
  invoiceDate:'2026-03-05',
  dueDate:'2026-03-25',
  currency:{catalogId:'c1',revisionId:'r1',code:'usd'},
  invoicedAmount:'-545.00',
  attachmentDigest:null,
  evidence:'PDF received',
  effectiveAt:'2026-03-05T12:00:00Z',
  totals:{matchedInvoiced:'-545.00',expected:'-520.00',variance:'-25.00',unallocated:'0'},
  state:'disputed',
  matches:[]
 });
 assert.deepEqual(row,[
  'OP-INV-2026-02','Invoice','Storage Operator B','Entity A','None','2026-02-01',
  '2026-03-05','2026-03-25','USD','-545.00','-545.00','-520.00','-25.00','0','Disputed']);
});

test('formatMatchRow resolves backend-supplied product labels with fallback to code',()=>{
 const match={
  matchId:'m1',product:'custom_product',sourceId:'s1',sourceLabel:'Monthly obligation',
  direction:'pay',expectedAmount:'-520.00',invoicedAmount:'-545.00',variance:'-25.00',
  initialStatus:'disputed',currentStatus:'variance_accepted',active:true,
  reason:'Tariff surcharge verified',evidence:'Tariff notice',effectiveAt:'2026-03-06T00:00:00Z',disputes:[]
 };
 assert.equal(formatMatchRow(match,{custom_product:'Custom Product'})[0],'Custom Product');
 assert.equal(formatMatchRow(match,{})[0],'custom_product');
 assert.equal(formatMatchRow(match,{custom_product:'Custom Product'})[6],receivedStates.variance_accepted);
 assert.equal(receivedKinds.credit_note,'Credit note');
});
