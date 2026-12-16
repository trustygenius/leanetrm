import test from 'node:test';
import assert from 'node:assert/strict';
import {
 activityEventKindNames,
 attachFacilityProvenance,
 buildSettlementReviewPayload,
 formatFacilityDraftForEditor,
 formatStatementRowsForEditor,
 parseStorageStatementPaste,
 settlementConventionForStatement,
 settlementConventionNames,
 statementConventionNames,
 statementExceptionNames,
} from '../dist/gas-storage-activity-model.js';
import {valuationReason} from '../dist/valuation-status.js';
import {
 buildOwnedTransferPayload,
 ownedOriginPolicyNames,
 ownedTransferDirectionNames,
 ownedTransferStatusNames,
} from '../dist/gas-storage-owned-bridge-model.js';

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

test('facility allocation draft formatting preserves provenance when adding closing/prices and strips provenance on altered flows',()=>{
 const formatted=formatFacilityDraftForEditor([
  {ordinal:0,gasDay:'2021-02-01',injection:'1000',withdrawal:'0',calculatedClosing:'29990',closing:'29990',facilityAllocationPlanIds:['p2','p1'],hasReconciliationRequired:false},
  {ordinal:1,gasDay:'2021-02-02',injection:'0',withdrawal:'500',calculatedClosing:'29490',closing:null,facilityAllocationPlanIds:['p3'],hasReconciliationRequired:true},
 ],'gas_storage_volume_statement_v1');
 assert.equal(formatted.text,'2021-02-01\t1000\t0\t29990\n2021-02-02\t0\t500\t');
 assert.deepEqual(formatted.provenanceByDay,{
  '2021-02-01':{gasDay:'2021-02-01',injection:'1000',withdrawal:'0',planIds:['p1','p2']},
  '2021-02-02':{gasDay:'2021-02-02',injection:'0',withdrawal:'500',planIds:['p3']},
 });
 assert.deepEqual(formatted.missingClosingDays,['2021-02-02']);

 // Entering the missing closing inventory preserves provenance when flows match.
 const parsed=parseStorageStatementPaste('2021-02-01\t1000\t0\t29990\n2021-02-02\t0\t500\t29490','gas_storage_volume_statement_v1');
 assert.equal(parsed.ok,true);
 const attached=attachFacilityProvenance(parsed.days,formatted.provenanceByDay);
 assert.deepEqual(attached[0].facilityAllocationPlanIds,['p1','p2']);
 assert.deepEqual(attached[1].facilityAllocationPlanIds,['p3']);

 // Editing a day's flow strips provenance for that altered day while preserving untouched days.
 const edited=parseStorageStatementPaste('2021-02-01\t1000\t0\t29990\n2021-02-02\t0\t510\t29480','gas_storage_volume_statement_v1');
 assert.equal(edited.ok,true);
 const editedAttached=attachFacilityProvenance(edited.days,formatted.provenanceByDay);
 assert.deepEqual(editedAttached[0].facilityAllocationPlanIds,['p1','p2']);
 assert.equal('facilityAllocationPlanIds' in editedAttached[1],false);

 const manual=attachFacilityProvenance(parsed.days,null);
 assert.equal('facilityAllocationPlanIds' in manual[0],false);
 assert.equal('facilityAllocationPlanIds' in manual[1],false);
});

test('owned gas bridge labels use practitioner language and payload validation enforces lot selection on withdrawals only',()=>{
 for(const map of [ownedTransferDirectionNames,ownedTransferStatusNames,ownedOriginPolicyNames]){
  for(const [wire,label] of Object.entries(map)){
   assert.ok(label.length>0,`empty label for ${wire}`);
   assert.ok(!label.includes('_'),`raw snake_case leaked in label for ${wire}: ${label}`);
   assert.ok(!/\bD\d{3}\b/.test(label),`internal decision number leaked in label: ${label}`);
  }
 }
 // Injection omits lotId (creates a new lot); withdrawal requires lotId.
 assert.deepEqual(buildOwnedTransferPayload({
  actualsId:'a1',gasDay:'2021-02-01',direction:'injection',accountId:'acct1',lotId:'ignored',evidence:' Cavern receipt ',
 }),{ok:true,payload:{actualsId:'a1',gasDay:'2021-02-01',accountId:'acct1',lotId:null,evidence:'Cavern receipt'}});
 assert.equal(buildOwnedTransferPayload({
  actualsId:'a1',gasDay:'2021-02-02',direction:'withdrawal',accountId:'acct1',lotId:'',evidence:'Withdraw',
 }).ok,false);
 assert.deepEqual(buildOwnedTransferPayload({
  actualsId:'a1',gasDay:'2021-02-02',direction:'withdrawal',accountId:'acct1',lotId:' lot1 ',evidence:' Meter ticket ',
 }),{ok:true,payload:{actualsId:'a1',gasDay:'2021-02-02',accountId:'acct1',lotId:'lot1',evidence:'Meter ticket'}});
});
