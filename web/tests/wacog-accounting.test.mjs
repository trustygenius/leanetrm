import test from 'node:test';
import assert from 'node:assert/strict';
import {formatTrialBalanceRow,formatJournalBatchRow,formatJournalEntryRow,accountingRoleLabels} from '../dist/accounting-ledger-model.js';

test('formatTrialBalanceRow formats backend-computed balances without client math',()=>{
 const row=formatTrialBalanceRow({
  bookId:'b1',accountCode:'1200',accountName:'Working Gas Inventory',
  accountRole:'inventory_asset',normalSide:'debit',debitTotal:'52250',creditTotal:'26125',netBalance:'26125'
 });
 assert.deepEqual(row,['1200','Working Gas Inventory',accountingRoleLabels.inventory_asset,'Debit','52250','26125','26125']);
});

test('formatJournalBatchRow and formatJournalEntryRow humanize purpose and role labels',()=>{
 const batchRow=formatJournalBatchRow({
  batchId:'j1',bookId:'b1',policyId:'p1',periodMonth:'2021-02-01',currency:'usd',
  sourceModule:'gas',purpose:'storage_fee_ap_clearing',description:'Clear accrual against invoice',
  evidence:'Matched PDF',debitTotal:'545',creditTotal:'545',effectiveAt:'2021-04-09T14:00:00Z',entries:[]
 });
 assert.equal(batchRow[1],'Accrual AP clearing');
 assert.equal(batchRow[4],'USD');
 assert.equal(batchRow[5],'545');
 assert.equal(batchRow[6],'545');

 const entryRow=formatJournalEntryRow({
  lineNumber:2,accountCode:'5150',accountName:'Storage Fee Variance',
  accountRole:'storage_fee_variance',side:'debit',amount:'25',memo:'Accepted surcharge'
 });
 assert.deepEqual(entryRow,['2','5150','Storage Fee Variance','Invoice fee variance','Debit','25','Accepted surcharge']);
});
