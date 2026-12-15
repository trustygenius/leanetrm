import test from 'node:test';
import assert from 'node:assert/strict';
import {browserAvailable,browserTestTimeout,withBrowserPage} from './browser-page.mjs';

const settings={skip:!browserAvailable,timeout:browserTestTimeout};
const page='<meta name="viewport" content="width=device-width,initial-scale=1"><link rel="stylesheet" href="/app.css"><main id="details"></main>';

const initialActivity={
 tradeId:'trade-1',
 instrumentId:'inst-1',
 planId:'plan-1',
 quantity:'test_gas_quantity',
 currency:'usd',
 contextId:'ctx-1',
 asOf:'2041-03-01T16:00:00.000000Z',
 actuals:null,
 reconciliation:null,
 currentRevision:0,
 settlements:[],
 history:[],
 nextBeforePublication:null,
 statementConventions:['gas_storage_volume_statement_v1','gas_storage_all_in_statement_v1'],
 settlementConventions:['gas_storage_monthly_service_fees_v1','gas_storage_monthly_exact_v1'],
};

const reconciledResp={
 tradeId:'trade-1',
 instrumentId:'inst-1',
 planId:'plan-1',
 convention:'gas_storage_volume_statement_v1',
 quantity:'test_gas_quantity',
 currency:'usd',
 asOf:'2041-03-01T16:00:00.000000Z',
 preview:true,
 reconciliation:{
  openingVariance:'0',
  days:[{
   gasDay:'2041-02-01',opening:'28000',injection:'1000',withdrawal:'0',
   injectionFuel:'10',withdrawalFuel:'0',calculatedClosing:'28990',reportedClosing:'28990',
   closingVariance:'0',planVariance:'0',exceptions:[],
  }],
  payments:[{
   from:'2041-02-01',throughExclusive:'2041-03-01',paymentAt:'2041-03-20T00:00:00.000000Z',complete:true,
   injectionCharge:'-20',injectionChargeDisplay:'-20.00',withdrawalCharge:'0',withdrawalChargeDisplay:'0.00',
   capacity:'-500',capacityDisplay:'-500.00',charges:'-520',chargesDisplay:'-520.00',
   commodity:'0',commodityDisplay:'0.00',net:'-520',netDisplay:'-520.00',
  }],
 },
};

const afterRecordActivity={
 ...initialActivity,
 currentRevision:1,
 actuals:{
  id:'act-1',revision:1,effectiveAt:'2041-03-01T16:00:00.000000Z',evidence:'Operator stmt #1',
  actorId:'actor-1',publicationOrder:10,plan:{plan_id:'plan-1',revision:1},
  statement:{
   convention:'gas_storage_volume_statement_v1',instrumentId:'inst-1',planId:'plan-1',
   quantity:'test_gas_quantity',currency:'usd',opening:'28000',
   days:[{gasDay:'2041-02-01',injection:'1000',withdrawal:'0',closing:'28990',injectionPrice:null,withdrawalPrice:null}],
  },
 },
 reconciliation:reconciledResp.reconciliation,
};

test('previewing reconciliation keeps controls enabled, preserves evidence, and recording actuals unlocks and refreshes host',settings,()=>withBrowserPage(page,async evaluate=>{
 const result=await evaluate(`(async()=>{
  const {mountGasStorageActivity,createActivityCommandState}=await import('/gas-storage-activity.js');
  const cmd=createActivityCommandState();
  let recorded=false,changedCalls=0,busyDuringChange=null;
  const sent=[];
  const api=async(path,body)=>{
   sent.push({path,body});
   if(path==='gas-storage/activity')return recorded?${JSON.stringify(afterRecordActivity)}:${JSON.stringify(initialActivity)};
   if(path==='gas-storage/reconcile')return ${JSON.stringify(reconciledResp)};
   if(path==='gas-storage/actuals'){recorded=true;return {operationId:body.operationId,tradeId:body.tradeId,revision:1};}
   throw Error('Unexpected '+path);
  };
  const dispose=mountGasStorageActivity(document.getElementById('details'),{
   api,readContext:{snapshotId:'s'},workingContext:{snapshotId:'s'},tradeId:'trade-1',instrumentId:'inst-1',
   unit:'MMBtu',currency:'USD',openingInventory:'28000',zone:'UTC',commandState:cmd,
   onChanged:()=>{changedCalls++;busyDuringChange=cmd.busy;},
  });
  await new Promise(r=>setTimeout(r,80));
  const basis=document.getElementById('storage-actuals-convention');
  const rows=document.getElementById('storage-actuals-rows');
  const ev=document.getElementById('storage-actuals-evidence');
  basis.value='gas_storage_volume_statement_v1';basis.dispatchEvent(new Event('change',{bubbles:true}));
  rows.value='2041-02-01\\t1000\\t0\\t28990';rows.dispatchEvent(new Event('input',{bubbles:true}));
  ev.value='Operator stmt #1';ev.dispatchEvent(new Event('input',{bubbles:true}));
  document.getElementById('storage-actuals-preview').click();
  await new Promise(r=>setTimeout(r,80));
  const afterPreview={
   recordDisabled:document.getElementById('storage-actuals-record').disabled,
   previewDisabled:document.getElementById('storage-actuals-preview').disabled,
   evidencePreserved:document.getElementById('storage-actuals-evidence').value,
   busy:cmd.busy,
   status:document.getElementById('storage-actuals-status').textContent,
  };
  document.getElementById('storage-actuals-record').click();
  await new Promise(r=>setTimeout(r,80));
  const afterRecord={
   busy:cmd.busy,
   changedCalls,
   busyDuringChange,
   settleBtnPresent:!!document.getElementById('storage-settle-post'),
   settleBtnDisabled:document.getElementById('storage-settle-post')?.disabled??null,
   actualsWrites:sent.filter(x=>x.path==='gas-storage/actuals').length,
  };
  dispose();
  return {afterPreview,afterRecord};
 })()`);
 assert.equal(result.afterPreview.recordDisabled,false,'Record actuals must be enabled after preview');
 assert.equal(result.afterPreview.previewDisabled,false,'Preview button must stay unlocked');
 assert.equal(result.afterPreview.evidencePreserved,'Operator stmt #1','Evidence text must survive preview');
 assert.equal(result.afterPreview.busy,false);
 assert.match(result.afterPreview.status,/Preview reconciled/);
 assert.equal(result.afterRecord.actualsWrites,1);
 assert.equal(result.afterRecord.busy,false);
 assert.equal(result.afterRecord.changedCalls,1);
 assert.equal(result.afterRecord.busyDuringChange,false,'onChanged must run after busy is cleared');
 assert.equal(result.afterRecord.settleBtnPresent,true);
 assert.equal(result.afterRecord.settleBtnDisabled,false);
}));

test('uncertain monthly settlement survives panel unmount/remount with restored values and completes retry',settings,()=>withBrowserPage(page,async evaluate=>{
 const result=await evaluate(`(async()=>{
  const {mountGasStorageActivity,createActivityCommandState}=await import('/gas-storage-activity.js');
  const cmd=createActivityCommandState();
  let settleAttempts=0,changedCalls=0,busyDuringChange=null;
  const opIds=[];
  const api=async(path,body)=>{
   if(path==='gas-storage/activity')return ${JSON.stringify(afterRecordActivity)};
   if(path==='gas-storage/settle'){
    settleAttempts++;opIds.push(body.operationId);
    if(settleAttempts===1)throw Object.assign(Error('Outcome uncertain'),{code:'gas_storage_outcome_unknown'});
    return {operationId:body.operationId,tradeId:body.tradeId,revision:1};
   }
   throw Error('Unexpected '+path);
  };
  const opts={api,readContext:{snapshotId:'s'},workingContext:{snapshotId:'s'},tradeId:'trade-1',instrumentId:'inst-1',
   unit:'MMBtu',currency:'USD',openingInventory:'28000',zone:'UTC',commandState:cmd,
   onChanged:()=>{changedCalls++;busyDuringChange=cmd.busy;}};
  let dispose=mountGasStorageActivity(document.getElementById('details'),opts);
  await new Promise(r=>setTimeout(r,80));
  const monthSel=document.getElementById('storage-settle-month');
  const netIn=document.getElementById('storage-settle-net');
  const evIn=document.getElementById('storage-settle-evidence');
  monthSel.value='2041-02-01';netIn.value='-520';evIn.value='Invoice #99';
  document.getElementById('storage-settle-post').click();
  await new Promise(r=>setTimeout(r,80));
  dispose();
  // Remount: pending settlement values and retry button must be restored immediately.
  dispose=mountGasStorageActivity(document.getElementById('details'),opts);
  await new Promise(r=>setTimeout(r,80));
  const afterRemount={
   month:document.getElementById('storage-settle-month').value,
   net:document.getElementById('storage-settle-net').value,
   ev:document.getElementById('storage-settle-evidence').value,
   btnText:document.getElementById('storage-settle-post').textContent,
   btnDisabled:document.getElementById('storage-settle-post').disabled,
  };
  document.getElementById('storage-settle-post').click();
  await new Promise(r=>setTimeout(r,80));
  const afterRetry={
   pendingCleared:!cmd.pendingSettlement.command,
   busy:cmd.busy,
   changedCalls,
   busyDuringChange,
   sameOpId:opIds.length===2&&opIds[0]===opIds[1],
  };
  dispose();
  return {afterRemount,afterRetry};
 })()`);
 assert.equal(result.afterRemount.month,'2041-02-01');
 assert.equal(result.afterRemount.net,'-520');
 assert.equal(result.afterRemount.ev,'Invoice #99');
 assert.equal(result.afterRemount.btnText,'Retry original settlement');
 assert.equal(result.afterRemount.btnDisabled,false);
 assert.equal(result.afterRetry.pendingCleared,true);
 assert.equal(result.afterRetry.busy,false);
 assert.equal(result.afterRetry.changedCalls,1);
 assert.equal(result.afterRetry.busyDuringChange,false);
 assert.equal(result.afterRetry.sameOpId,true);
}));
