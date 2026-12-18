import test from 'node:test';
import assert from 'node:assert/strict';
import {browserAvailable,browserTestTimeout,withBrowserPage} from './browser-page.mjs';

const settings={skip:!browserAvailable,timeout:browserTestTimeout};
const page='<link rel="stylesheet" href="/vendor/tabulator.css"><link rel="stylesheet" href="/app.css"><main id="details"></main>';
const setup=`(async()=>{
 const {readGasStorageView}=await import('/gas-storage-view.js');
 const context={snapshotId:'close',knowledgeMode:'retained',contextId:'cut'};
 const activity={contextId:'cut',tradeId:'trade',instrumentId:'binding',planId:'plan',currency:'usd',quantity:'energy',
  statementConventions:['gas_storage_volume_statement_v1','gas_storage_all_in_statement_v1'],
  settlementConventions:['gas_storage_monthly_exact_v1','gas_storage_monthly_service_fees_v1'],asOf:'2030-02-01T12:00:00Z',completedGasDays:['2030-01-31'],canRecord:true,canPost:true,
  actuals:null,currentRevision:0,reconciliation:null,settlements:[],reviews:[],history:[],nextBeforePublication:null};
 const terms={unit:'MMBtu',currency:'USD',commodity:'gas',minimum_inventory:'0',maximum_inventory:'100',
  injection_fuel:'0',withdrawal_fuel:'0',ratchet_basis:'bands',flow_policy:'single',fuel_basis:'in_kind',opening_inventory:'10',
  terminal_minimum:'0',terminal_maximum:'100',term_from:'2030-01-31',term_to:'2030-02-01',day_start_minute:0,clock_code:'UTC',
  payment_rule:{days:10},injection_curve_code:'a',withdrawal_curve_code:'a',injection_charge:'0',withdrawal_charge:'0',monthly_capacity_charge:'0'};
 const position={tradeId:'trade',bindingId:'binding',instrumentType:'gas_storage',unavailableReason:null,measureLabel:'Value'};
 const read={position,terms,ratchets:[{lower:'0',upper:'100',maximum_daily_injection:'20',maximum_daily_withdrawal:'20'}],
  days:[{gas_day:'2030-01-31'}],path:null,plan:{plan_id:'plan',revision:1,source:'supplied',effective_at:'2029-12-01T00:00:00Z'}};
 const api=async(path,body)=>{
  sent.push({path,body});
  if(path==='gas-storage/get')return read;
  if(path==='gas-storage/activity')return {...activity,...window.overrides};
  if(path==='gas-storage/reconcile')return {...body.statement,contextId:'cut',tradeId:'trade',preview:true,
   reconciliation:{openingVariance:'0',days:[{gasDay:'2030-01-31',opening:'10',injection:'5',withdrawal:'0',injectionFuel:'0',withdrawalFuel:'0',reportedClosing:'15',calculatedClosing:'15',closingVariance:'0',planVariance:'5',exceptions:[]}],
   payments:[{from:'2030-01-01',throughExclusive:'2030-02-01',paymentAt:'2030-02-10T00:00:00Z',complete:true,commodity:'-15',charges:'0',injectionCharge:'0',withdrawalCharge:'0',capacity:'0',net:'-15'}]}};
  if(path==='gas-storage/actuals'){
   if(sent.filter(r=>r.path===path).length===1)throw Error('Lost response');
   return {operationId:body.operationId,tradeId:'trade',kind:'actuals',id:'actual',revision:1,changed:true};
  }
  if(path==='gas-storage/activity/status')return null;
  throw Error('Unexpected '+path);
 };
 window.sent=[];
 window.detail=await readGasStorageView(api,context,{...position,tradeReference:'T1',instrumentReference:'I1',book:'Book',revision:'1',executedAt:'2029-11-01T00:00:00Z',booking:{}},
  {working:window.historical?null:{snapshotId:'close',knowledgeMode:'current'},recorded:()=>{}});
 window.by=id=>document.getElementById('storage-'+id);
 window.turn=()=>new Promise(r=>setTimeout(r,60));
 window.mount=()=>detail.view('UTC').termsContent(document.getElementById('details'));
 window.open=async()=>{window.dispose=mount();by('activity-open').click();await turn()};
 window.fill=(id,value)=>{const el=by(id);el.value=value;el.dispatchEvent(new Event('input',{bubbles:true}));};
 window.enter=async()=>{by('edit').click();fill('basis','gas_storage_all_in_statement_v1');fill('opening','10');fill('in-0','5');fill('out-0','0');fill('close-0','15');fill('buy-0','3');
  fill('actual-evidence','Operator statement');by('preview').click();await turn()};
 await open();
})()`;

test('a lease requires an explicit basis and sends only volumes to the retained preview',settings,()=>withBrowserPage(page,async evaluate=>{
 await evaluate("window.overrides={statementConventions:['gas_storage_volume_statement_v1','gas_storage_all_in_statement_v1']};"+setup);
 await evaluate("by('edit').click()");
 assert.equal(await evaluate("by('preview').disabled"),true);
 await evaluate("fill('basis','gas_storage_volume_statement_v1')");
 assert.equal(await evaluate("!!by('buy-0')||!!by('sell-0')"),false);
 await evaluate("(async()=>{fill('opening','10');fill('in-0','5');fill('out-0','0');fill('close-0','15');by('preview').click();await turn()})()");
 const body=await evaluate("sent.find(r=>r.path==='gas-storage/reconcile').body");
 assert.equal(body.statement.convention,'gas_storage_volume_statement_v1');
 assert.equal(body.context.contextId,'cut');
 assert.deepEqual(body.statement.days,[{gasDay:'2030-01-31',injection:'5',withdrawal:'0',closing:'15',injectionPrice:null,withdrawalPrice:null}]);
}));

test('adopting facility flows pins the allocation and edits detach only changed flows',settings,()=>withBrowserPage(page,async evaluate=>{
 const fixture=setup.replace("if(path==='gas-storage/get')return read;",`
  if(path==='gas-storage/get')return read;
  if(path==='gas-storage/facility-allocations/trade')return {tradeId:'trade',instrumentId:'binding',asOf:activity.asOf,
   statementDraft:{opening:'10',quantity:'energy',hasReconciliationRequired:false,days:[
    {gasDay:'2030-01-31',injection:'5',withdrawal:'0',closing:'15',facilityAllocationPlanIds:['allocation'],hasReconciliationRequired:false}]}};`);
 await evaluate(fixture);
 await evaluate("(async()=>{by('edit').click();fill('basis','gas_storage_volume_statement_v1');by('load-facility').click();await turn();by('preview').click();await turn()})()");
 const read=await evaluate("sent.find(r=>r.path==='gas-storage/facility-allocations/trade').body");
 assert.equal(read.context.contextId,'cut');
 assert.deepEqual(await evaluate("sent.find(r=>r.path==='gas-storage/reconcile').body.statement.days[0].facilityAllocationPlanIds"),['allocation']);
 await evaluate("(async()=>{fill('in-0','4');fill('close-0','14');by('preview').click();await turn()})()");
 assert.equal(await evaluate("Object.hasOwn(sent.filter(r=>r.path==='gas-storage/reconcile').at(-1).body.statement.days[0],'facilityAllocationPlanIds')"),false);
}));

test('storage actuals require a current preview and retain one uncertain request across remounts',settings,()=>withBrowserPage(page,async evaluate=>{
 await evaluate(setup);
 await evaluate('enter()');
 assert.equal(await evaluate("by('record').disabled"),false);
 await evaluate("fill('buy-0','3.01')");
 assert.ok(await evaluate("!by('record')||by('record').disabled"));
 await evaluate("(async()=>{by('preview').click();await turn();by('record').click();await turn()})()");
 assert.ok(await evaluate("detail.unsaved()&&detail.updatesBlocked()"));
 await evaluate("(async()=>{dispose();window.dispose=mount();await turn();by('retry').click();await turn()})()");
 const writes=await evaluate("sent.filter(r=>r.path==='gas-storage/actuals').map(r=>r.body)");
 assert.equal(writes.length,2);
 assert.deepEqual(writes[1],writes[0]);
 assert.equal(writes[0].statement.days[0].injectionPrice,'3.01');
 assert.equal(writes[0].statement.days[0].withdrawalPrice,null);
 assert.equal(writes[0].statement.planId,'plan');
 assert.equal(writes[0].expectedRevision,0);
 assert.equal(writes[0].context.knowledgeMode,'current');
 assert.equal(await evaluate("detail.unsaved()"),false);
}));
test('storage activity keeps the retained cutoff and hides writes without current authority',settings,()=>withBrowserPage(page,async evaluate=>{
 await evaluate('window.historical=true;'+setup);
 assert.equal(await evaluate("sent.find(r=>r.path==='gas-storage/activity').body.context.contextId"),'cut');
 assert.equal(await evaluate("!!by('edit')||!!by('post')"),false);
 await evaluate('dispose();window.historical=false;window.overrides={canRecord:false,canPost:false};'+setup);
 assert.equal(await evaluate("!!by('edit')||!!by('post')"),false);
}));
test('a different instrument cannot populate the selected storage view',settings,()=>withBrowserPage(page,async evaluate=>{
 await evaluate("window.overrides={instrumentId:'wrong'};"+setup);
 assert.equal(await evaluate("!!by('edit')"),false);
 assert.match(await evaluate("by('activity').textContent"),/match|refresh/i);
}));

test('a monthly review stays bound to its source, price and revision until confirmed',settings,()=>withBrowserPage(page,async evaluate=>{
 const month=setup.replace("detail.view('UTC')","detail.view('America/Chicago')").replace("if(path==='gas-storage/activity/status')return null;",`
  if(path==='gas-storage/settle')throw Error('Response lost');
  if(path==='gas-storage/activity/status'){
   const last=sent.find(r=>r.path==='gas-storage/settle').body;
   return {...last,id:'payment',kind:'settlement',revision:4,changed:true,net:'-15',change:'-2'};
  }`);
 await evaluate(`window.overrides={currentRevision:7,actuals:{id:'statement',revision:7,evidence:'Receipt',
  statement:{instrumentId:'binding',convention:'gas_storage_all_in_statement_v1',days:[{gasDay:'2030-01-31',injectionPrice:'3',withdrawalPrice:null}]}},
  reconciliation:{openingVariance:'0',days:[{gasDay:'2030-01-31',reportedClosing:'15',closingVariance:'0',exceptions:[]}],
   payments:[{from:'2030-01-01',paymentAt:'2030-02-10T00:00:00Z',net:'-15',commodity:'-15',charges:'0'}]},
  reviews:[{month:'2030-01-01',state:'review',expectedRevision:3,previousNet:'-13'}]};`+month);
 await evaluate("(async()=>{by('monthly').click();await turn();by('months').querySelector('[data-row-key]').click()})()");
 assert.ok(await evaluate("document.getElementById('details').textContent.includes('Feb 10, 2030')"));
 assert.ok(await evaluate("by('post').disabled"));
 await evaluate("fill('post-evidence','Signed amendment');by('refresh').click()");
 assert.ok(await evaluate("detail.unsaved()&&by('post').disabled&&by('post-evidence').value==='Signed amendment'"));
 await evaluate("(async()=>{by('confirm').click();by('post').click();await turn();by('check-status').click();await turn()})()");
 const writes=await evaluate("sent.filter(r=>r.path==='gas-storage/settle').map(r=>r.body)");
 assert.equal(writes.length,1);
 assert.deepEqual({...writes[0],operationId:'id'},{
  context:{snapshotId:'close',knowledgeMode:'current',convention:'gas_storage_trade_v1'},tradeId:'trade',operationId:'id',
  actualsId:'statement',expectedRevision:3,month:'2030-01-01',expectedNet:'-15',currency:'usd',
  convention:'gas_storage_monthly_exact_v1',evidence:'Signed amendment',
 });
 assert.equal(await evaluate("detail.unsaved()"),false);
 assert.match(await evaluate("by('message').textContent"),/change -2/);
 // A write advances the Blotter version. Keep the receipt available until the operator leaves.
 assert.ok(await evaluate("detail.updatesBlocked()&&!detail.unsaved()"));
 await evaluate("by('activity-close').click()");
 assert.ok(await evaluate("!detail.updatesBlocked()&&!!by('activity-open')"));
}));

test('equal working-gas lots at one close remain distinguishable through withdrawal and recording',settings,()=>withBrowserPage(page,async evaluate=>{
 const asOf='2030-02-01T12:00:00Z',days=['2030-01-29','2030-01-30','2030-01-31'];
 const account={accountId:'account',code:'Inventory',locationCode:'point',quantityCode:'energy',currencyCode:'usd',markCurveCode:'supply',effectiveAt:asOf};
 const lots=['lot-a','lot-b'].map(lotId=>({lotId,originPolicy:'gas_storage_injection_v1',quantity:'5',remainingQuantity:'5',
  availableQuantity:'5',effectiveAt:asOf,availableAt:asOf}));
 // Transfer order differs from lot order. Only the exact lot identifies the injection day.
 const transfers=lots.map(({lotId},ordinal)=>({lotId,ordinal,gasDay:days[ordinal],transferId:'transfer-'+ordinal,
  direction:'injection',accountId:account.accountId,accountCode:account.code,actualRevision:1,reconciliationRequired:false,
  grossQuantity:'5',netQuantity:'5',fuelQuantity:'0',effectiveAt:asOf,evidence:'Receipt '+ordinal})).reverse();
 const withdrawal={gasDay:days[2],ordinal:2,direction:'withdrawal',grossQuantity:'2',netWorkingGasQuantity:'2',fuelShrinkageQuantity:'0'};
 const bridge={tradeId:'trade',instrumentId:'binding',asOf,quantityCode:'energy',currencyCode:'usd',latestActualsId:'actual',latestActualsRevision:1,
  compatibleAccounts:[{...account,lots}],transfers,eligibleDays:[{...withdrawal,status:'ready',reconciliationRequired:false}]};
 const preview={...withdrawal,preview:true,tradeId:'trade',instrumentId:'binding',actualsId:'actual',asOf,quantityCode:'energy',
  accountId:account.accountId,accountCode:account.code,lotAvailableBefore:'5',lotAvailableAfter:'3'};
 const fixture=setup.replace("if(path==='gas-storage/get')return read;",`
  if(path==='gas-storage/get')return {...read,terms:{...read.terms,term_from:'2030-01-29'},days:${JSON.stringify(days.map(gas_day=>({gas_day})))}};
  if(path==='gas-storage/owned-holdings/read')return ${JSON.stringify(bridge)};
  if(path==='gas-storage/owned-holdings/preview')return {...${JSON.stringify(preview)},lotId:body.lotId};
  if(path==='gas-storage/owned-holdings/apply')return {operationId:body.operationId,tradeId:'trade',transferId:'withdrawal',lotId:body.lotId};`);
 await evaluate(fixture);
 await evaluate(`window.pick=(id,value)=>{fill(id,value);by(id).dispatchEvent(new Event('change',{bubbles:true}))};
  pick('owned-day','2030-01-31');pick('owned-account','account')`);
 const labels=await evaluate("Object.fromEntries([...by('owned-lot').options].filter(o=>o.value).map(o=>[o.value,o.text]))");
 assert.notEqual(labels['lot-a'],labels['lot-b']);
 assert.match(labels['lot-a'],/2030-01-29/);
 assert.match(labels['lot-b'],/2030-01-30/);
 const grid=await evaluate(`[...by('owned-bridge-panel').querySelectorAll('.storage-extrinsic-block')]
  .find(n=>n.querySelector('h4')?.textContent.includes('available lots')).innerText`);
 for(const day of days.slice(0,2))assert.ok(grid.includes(day),day);
 await evaluate("pick('owned-lot','lot-a');by('owned-preview').click();turn()");
 assert.equal(await evaluate("by('owned-apply').disabled"),false);
 await evaluate("pick('owned-lot','lot-b')");
 assert.equal(await evaluate("by('owned-apply').disabled"),true);
 await evaluate("by('owned-preview').click();turn()");
 const review=await evaluate("by('owned-apply').closest('.storage-extrinsic-form').querySelector('details').textContent");
 assert.match(review,/2030-01-30|lot-b/);
 assert.doesNotMatch(review,/2030-01-29|lot-a/);
 await evaluate("fill('owned-evidence','Reviewed withdrawal');by('owned-apply').click();turn()");
 assert.deepEqual(await evaluate("sent.filter(r=>r.path==='gas-storage/owned-holdings/preview').map(r=>r.body.lotId)"),['lot-a','lot-b']);
 assert.deepEqual(await evaluate("sent.filter(r=>r.path==='gas-storage/owned-holdings/apply').map(r=>r.body.lotId)"),['lot-b']);
}));
