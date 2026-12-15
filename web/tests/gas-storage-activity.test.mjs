import test from 'node:test';
import assert from 'node:assert/strict';
import {
 activityEventKindNames,
 buildSettlementReviewPayload,
 formatStatementRowsForEditor,
 parseStorageStatementPaste,
 settlementConventionForStatement,
 settlementConventionNames,
 statementConventionNames,
 statementExceptionNames,
} from '../dist/gas-storage-activity-model.js';
import {valuationReason} from '../dist/valuation-status.js';

test('storage activity labels use plain practitioner language with zero raw wire enums or internal IDs',()=>{
 for(const map of [statementConventionNames,settlementConventionNames,statementExceptionNames,activityEventKindNames]){
  for(const [wire,label] of Object.entries(map)){
   assert.ok(label.length>0,`empty label for ${wire}`);
   assert.ok(!label.includes('_'),`raw snake_case leaked in label for ${wire}: ${label}`);
   assert.ok(!/\bD\d{3}\b/.test(label),`internal decision number leaked in label: ${label}`);
  }
 }
 assert.equal(settlementConventionForStatement('gas_storage_volume_statement_v1'),'gas_storage_monthly_service_fees_v1');
 assert.equal(settlementConventionForStatement('gas_storage_all_in_statement_v1'),'gas_storage_monthly_exact_v1');
 assert.equal(settlementConventionForStatement('unknown'),null);
});

test('parseStorageStatementPaste enforces explicit basis, volumetric no-price rule, and bundled prices',()=>{
 assert.equal(parseStorageStatementPaste('2021-01-01\t100\t0\t199','').ok,false);
 assert.equal(parseStorageStatementPaste('','gas_storage_volume_statement_v1').ok,false);

 const volText='Gas day\tInjection\tWithdrawal\tClosing\n2021-01-01\t1000\t0\t29990\n2021-01-02\t0\t500\t29490';
 const vol=parseStorageStatementPaste(volText,'gas_storage_volume_statement_v1');
 assert.equal(vol.ok,true);
 assert.deepEqual(vol.days,[
  {gasDay:'2021-01-01',injection:'1000',withdrawal:'0',closing:'29990',injectionPrice:null,withdrawalPrice:null},
  {gasDay:'2021-01-02',injection:'0',withdrawal:'500',closing:'29490',injectionPrice:null,withdrawalPrice:null},
 ]);
 // Volumetric lease statements must refuse commodity prices rather than silently dropping them.
 const volWithPrice=parseStorageStatementPaste('2021-01-01\t1000\t0\t29990\t3.25\t','gas_storage_volume_statement_v1');
 assert.equal(volWithPrice.ok,false);

 const bundled=parseStorageStatementPaste('2021-01-01,1000,0,29990,3.25,\n2021-01-02,0,500,29490,,4.10','gas_storage_all_in_statement_v1');
 assert.equal(bundled.ok,true);
 assert.deepEqual(bundled.days,[
  {gasDay:'2021-01-01',injection:'1000',withdrawal:'0',closing:'29990',injectionPrice:'3.25',withdrawalPrice:null},
  {gasDay:'2021-01-02',injection:'0',withdrawal:'500',closing:'29490',injectionPrice:null,withdrawalPrice:'4.10'},
 ]);
 assert.equal(formatStatementRowsForEditor(vol.days,'gas_storage_volume_statement_v1'),'2021-01-01\t1000\t0\t29990\n2021-01-02\t0\t500\t29490');
});

test('buildSettlementReviewPayload enforces exact review confirmation and maps convention cleanly',()=>{
 assert.equal(buildSettlementReviewPayload({
  actualsId:'',statementConvention:'gas_storage_volume_statement_v1',month:'2021-02-01',currency:'usd',expectedNet:'-535',evidence:'ok',
 }).ok,false);
 assert.equal(buildSettlementReviewPayload({
  actualsId:'a1',statementConvention:'gas_storage_volume_statement_v1',month:'2021-02-01',currency:'usd',expectedNet:' ',evidence:'ok',
 }).ok,false);
 assert.equal(buildSettlementReviewPayload({
  actualsId:'a1',statementConvention:'gas_storage_volume_statement_v1',month:'2021-02-01',currency:'usd',expectedNet:'-535',evidence:' ',
 }).ok,false);
 assert.deepEqual(buildSettlementReviewPayload({
  actualsId:'a1',statementConvention:'gas_storage_volume_statement_v1',month:'2021-02-01',currency:'usd',expectedNet:' -535 ',evidence:' Operator invoice #42 ',
 }),{
  ok:true,
  payload:{month:'2021-02-01',convention:'gas_storage_monthly_service_fees_v1',currency:'usd',actualsId:'a1',expectedNet:'-535',evidence:'Operator invoice #42'},
 });
});

test('valuationReason maps all D602 started-term storage statuses cleanly with zero Coming soon text',()=>{
 for(const code of ['gas_storage_started','gas_storage_actuals_missing','gas_storage_actuals_breach','gas_storage_in_term_plan_breach','gas_storage_matured']){
  const label=valuationReason(code,'gas_storage');
  assert.ok(label.length>10,`empty valuation reason for ${code}`);
  assert.ok(!label.includes('_'),`raw code leaked for ${code}: ${label}`);
  assert.ok(!/coming soon/i.test(label),`stale placeholder text in ${code}: ${label}`);
 }
});
