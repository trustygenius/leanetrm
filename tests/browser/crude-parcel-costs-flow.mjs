import assert from 'node:assert/strict';
import {reloadPageLeaving} from './reload-page.mjs';

const q=JSON.stringify;
const uuidPattern=/[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}/i;

async function installProbes(evaluate){
 await evaluate(`if(!window.__f5ProbesInstalled){
  window.__f5ProbesInstalled=true;
  window.costUiCalls=[];
  const send=window.fetch.bind(window);
  window.fetch=async(input,init)=>{
   const path=new URL(typeof input==='string'?input:input.url,location.href).pathname;
   const response=await send(input,init);
   if(path.startsWith('/api/')){
    const entry={path,status:response.status,body:init?.body?JSON.parse(init.body):null};
    if(response.headers.get('content-type')?.includes('json'))entry.result=await response.clone().json();
    window.costUiCalls.push(entry);
    if(response.ok&&path==='/api/crude/parcels/cost-scope/workspace')window.lastCostWorkspace=entry.result;
    if(response.ok&&path==='/api/crude/parcels/cost-scope/assessment')window.lastCostAssessment=entry.result;
    if(response.ok&&path==='/api/crude/parcels/cost-scope/statement')window.lastCostStatement=entry.result;
   }
   if(response.ok&&path==='/api/crude/parcels/cost-scope/record'&&window.loseCostRecordReply){
    window.loseCostRecordReply=false;
    throw new TypeError('Synthetic committed cost record reply dropped');
   }
   return response;
  };
  window.f5Api=async(path,body)=>{
   const boot=await(await window.workspaceFetch('/api/bootstrap',undefined,send)).json();
   const response=await window.workspaceFetch('/api/'+path,body===undefined?{}:{
    method:'POST',
    headers:{'Content-Type':'application/json','X-Preview-CSRF':boot.csrfToken},
    body:JSON.stringify(body),
   });
   return {status:response.status,value:await response.json()};
  };
 }`);
}

async function callApi(evaluate,path,body,expected=200){
 const r=await evaluate(`f5Api(${q(path)},${body===undefined?'undefined':q(body)})`);
 assert.equal(r.status,expected,`${path}: ${r.status} ${JSON.stringify(r.value).slice(0,1200)}`);
 return r.value;
}

async function openParcelsOnDay({click,set,wait,idle},day){
 await click('#nav-facilities-crude',60000);
 await wait(idle,60000);
 await set('#date-context-on',day);
 await wait(idle,60000);
 await wait("!document.querySelector('#use-business-date-current').disabled",60000);
 await click('#use-business-date-current',60000);
 await click('[data-facilities-view="crude-parcels"]',60000);
 await wait(`!document.querySelector('#crude-parcels-workspace').hidden&&${idle}`,60000);
}

// Prepares synthetic trades, parcel, allocation, receipt and reservations before the UI flow
// (and confirms missing contractual PV does not block any operational cost step).
export async function prepareCrudeParcelCosts(browser,{width=1440,height=1000}={}){
 const {command,evaluate,wait,click,set,persona,idle,url,fixture:f}=browser;
 await command('Page.enable');
 await command('Runtime.enable');
 await command('Emulation.setDeviceMetricsOverride',{width,height,deviceScaleFactor:1,mobile:false});
 await command('Page.navigate',{url});
 await wait(idle,60000);
 await persona('trader');
 await click('#profile-open');
 await set('#zone','UTC');
 await click('#profile-save',60000);
 await installProbes(evaluate);

 const id=()=>crypto.randomUUID();
 const day=f.day,at=minute=>`${day}T07:${String(minute).padStart(2,'0')}:00Z`;
 const business={effectiveOn:day,knowledgeMode:'current',retained:null,convention:'facility_business_date_end_utc_v1'};
 const workspace=await callApi(evaluate,'workspace');
 const frame=date=>workspace.frames.find(x=>workspace.initialFrameIds.includes(x.id)&&Date.parse(x.at)===Date.parse(date)).id;
 const booking={snapshotId:frame('2020-12-18T16:00:00Z'),convention:'physical_crude_fixed_volume_v1',knowledgeMode:'current'};
 const nativeContext={...booking,snapshotId:frame(`${day}T08:00:00Z`)};
 const catalog=await callApi(evaluate,'crude/catalog',booking);
 const assignment=catalog.assignments[0],profile=catalog.profiles[0];
 assert.ok(assignment&&profile,'Expected synthetic crude assignment and profile');

 const book=async(direction,quantity,price)=>callApi(evaluate,'crude/book',{
  ...booking,...f.parties,operationId:id(),bookId:f.bookId,
  definitionRevisionId:assignment.definitionRevisionId,assignmentCode:assignment.code,profile:profile.code,
  quantityBasis:profile.quantityBasis,tolerance:profile.tolerance,discounting:profile.discounting,direction,quantity,
  deliveryFrom:'2021-01-01T00:00:00Z',deliveryTo:'2021-02-01T00:00:00Z',paymentAt:'2021-02-01T00:00:00Z',
  fixedPrice:price,considerationDirection:direction==='receive'?'pay':'receive',handlingFee:null,handlingFeeDirection:null,
  handlingFeePaymentAt:null,deliveryCalendarPolicy:f.physicalCalendar,considerationCalendarPolicy:f.cashCalendar,feeCalendarPolicy:null,
 });

 const purchase=(await book('receive','100000','70')).tradeId;
 const sales=[(await book('deliver','40000','80')).tradeId,(await book('deliver','35000','82')).tradeId];

 // Confirm contractual PV is unavailable once delivery has started (CP15); operational costing must still proceed.
 const pvRefusal=await callApi(evaluate,'crude/editor',{context:nativeContext,tradeId:purchase},422);
 assert.equal(pvRefusal.code,'crude_lifecycle','Expected in-term contractual PV refusal before operational costing');

 const directory=await callApi(evaluate,'crude/parcels/directory',{context:business});
 const point=directory.choices.deliveryPoints[0];
 const owner=directory.ownerId;
 const parcelWrite=(cmd,minute)=>callApi(evaluate,'crude/parcels/record',{context:business,ownerId:owner,operationId:id(),effectiveAt:at(minute),command:cmd});
 const parcelKey='SYNTHETIC-F5-01';
 const parcelId=(await parcelWrite({
  kind:'create',parcelKey,transportMode:'marine_vessel',
  legalEntityId:f.parties.legalEntityId,legalEntityRevision:f.parties.legalEntityRevision,
  deliveryReferenceCatalogId:point.deliveryReferenceCatalogId,deliveryReferenceRevisionId:point.deliveryReferenceRevisionId,
  commodityCode:point.commodityCode,gradeCode:point.gradeCode,
  originFacilityCode:point.facilityCode,originCustodyPointCode:point.custodyPointCode,
  destinationFacilityCode:point.facilityCode,destinationCustodyPointCode:point.custodyPointCode,
  stage:'planned',liftingFrom:`${day}T00:00:00Z`,liftingTo:`${day}T23:00:00Z`,quantity:'100000',
  carrierReference:'MT-SYNTH-F5',discrepancyTolerancePercent:null,evidence:'Synthetic F5 owned cargo',
 },0)).parcelId;

 let detail=await callApi(evaluate,'crude/parcels/read',{context:business,parcelId});
 const line=(role,tradeId,quantity)=>({role,custodySide:role==='supply'?'origin':'destination',tradeId,tradeRevision:tradeId?1:null,quantity});
 await parcelWrite({
  kind:'allocate',parcelId,expectedStateVersion:detail.stateVersion,expectedAllocationPlanId:null,
  lines:[line('supply',purchase,'100000'),line('sale',sales[0],'40000'),line('sale',sales[1],'35000'),line('owned_inventory',null,'25000')],
  evidence:'Synthetic F5 parcel allocations',
 },1);
 detail=await callApi(evaluate,'crude/parcels/read',{context:business,parcelId});
 const plan=detail.allocationPlans.find(p=>p.id===detail.currentAllocationPlanId);
 const supply=plan.lines.find(l=>l.role==='supply');

 const nativeWrite=async(tradeId,kind,businessKey,fields,minute)=>{
  const state=await callApi(evaluate,'crude/operations/read',{context:nativeContext,tradeId});
  return callApi(evaluate,`crude/operations/${kind}`,{
   context:nativeContext,tradeId,expectedRevision:state.head.revision,expectedVersion:state.version,
   operationId:id(),businessKey,profile:state.profile,
   effectiveAt:at(minute),evidence:'Synthetic F5 native event',...fields,
  });
 };

 const receiptId=(await nativeWrite(purchase,'receipt','SYNTH-F5-REC-100K',{
  quantity:'100000',titleTransferred:true,disposition:'owned_inventory',saleTradeId:null,saleRevision:null,
  parcelAllocations:[{planId:plan.id,ordinal:supply.ordinal}],
 },2)).eventId;
 const reservations=[];
 for(let n=0;n<2;n++){
  reservations.push((await nativeWrite(purchase,'allocation',n===0?'SYNTH-F5-RES-40K':'SYNTH-F5-RES-35K',{
   receiptId,quantity:n===0?'40000':'35000',saleTradeId:sales[n],saleRevision:1,
   parcelAllocations:[{planId:plan.id,ordinal:plan.lines.find(l=>l.tradeId===sales[n]).ordinal}],
  },3)).eventId);
 }

 await openParcelsOnDay(browser,day);
 await wait(`!!window.lastCostWorkspace&&${idle}`,60000);
 return {day,business,nativeContext,purchase,sales,parcelId,parcelKey,receiptId,reservations,planId:plan.id,point,nativeWrite};
}

// Runs the full shared F5 practitioner UI acceptance workflow (also recorded as feature evidence).
export async function runCrudeParcelCostsFlow(browser,setup,{step=async()=>{}}={}){
 const {evaluate,wait,click,set,submit,persona,check,idle,fixture:f}=browser;
 const {day,purchase,parcelId,parcelKey,receiptId,reservations,nativeWrite}=setup;
 const selectFirstMatching=async(field,needle)=>evaluate(`(()=>{
  const s=document.querySelector('[data-crude-cost-field="${field}"]');
  const o=[...s.options].find(x=>x.value&&x.value.includes(${q(needle)}));
  if(!o)throw Error('Option not found for ${field}: '+${q(needle)});
  s.value=o.value;s.dispatchEvent(new Event('change',{bubbles:true}));
 })()`);

 // 1. Propose accounting book coverage via UI preview -> record
 await click('[data-crude-cost-op="propose_book"]',60000);
 await wait("!!document.querySelector('[data-crude-cost-field=\"legalEntity\"]')",30000);
 await check('Propose book form starts blank with zero silent defaults',
  "document.querySelector('[data-crude-cost-field=\"legalEntity\"]').value===''&&document.querySelector('[data-crude-cost-field=\"tradingBook\"]').value===''&&document.querySelector('[data-crude-cost-field=\"currency\"]').value===''&&document.querySelector('[data-crude-cost-field=\"quantitySpec\"]').value===''&&document.querySelector('[data-crude-cost-field=\"profile\"]').value===''");
 await set('[data-crude-cost-field="effectiveAt"]',`${day}T07:04:00`);
 await selectFirstMatching('legalEntity',`${f.parties.legalEntityId}|`);
 await selectFirstMatching('tradingBook',f.bookId);
 await selectFirstMatching('currency','|usd');
 await selectFirstMatching('quantitySpec',setup.point.quantityCode);
 await set('[data-crude-cost-field="profile"]','crude_parcel_cost_v1');
 await set('[data-crude-cost-field="evidence"]','Synthetic reviewed crude cost profile');
 await submit('[data-crude-costs="editor"]',60000);
 await wait(`!!document.querySelector('[data-crude-costs="record"]')&&${idle}`,60000);
 await step('Propose an accounting book coverage for the synthetic crude trading book.','[data-crude-costs="preview"]');
 await click('[data-crude-costs="record"]',60000);
 await wait(`window.lastCostWorkspace?.coverages?.some(c=>c.status==='proposed')&&${idle}`,60000);

 // 2. Switch to independent approver (risk) and accept the proposed coverage
 await persona('risk');
 await installProbes(evaluate);
 await openParcelsOnDay(browser,day);
 await wait(`!!document.querySelector('[data-crude-cost-op="accept_book"]')&&${idle}`,60000);
 await click('[data-crude-cost-op="accept_book"]',60000);
 await wait("!!document.querySelector('[data-crude-cost-field=\"evidence\"]')",30000);
 await set('[data-crude-cost-field="effectiveAt"]',`${day}T07:04:30`);
 await set('[data-crude-cost-field="evidence"]','Independent accounting policy approval');
 await submit('[data-crude-costs="editor"]',60000);
 await wait(`!!document.querySelector('[data-crude-costs="record"]')&&${idle}`,60000);
 await click('[data-crude-costs="record"]',60000);
 await wait(`window.lastCostWorkspace?.coverages?.some(c=>c.status==='accepted')&&${idle}`,60000);
 await step('An independent approver accepts the proposed accounting book coverage.','[data-crude-costs="coverages"]');

 // Return to trader, select parcel SYNTHETIC-F5-01, and enroll via UI
 await persona('trader');
 await installProbes(evaluate);
 await openParcelsOnDay(browser,day);
 await wait(`!!document.querySelector('.tabulator-row[data-row-key="${parcelId}"]')&&${idle}`,60000);
 await click(`.tabulator-row[data-row-key="${parcelId}"]`,60000);
 await wait(`!!document.querySelector('[data-crude-cost-op="enroll"]')&&${idle}`,60000);
 await click('[data-crude-cost-op="enroll"]',60000);
 await wait("!!document.querySelector('[data-crude-cost-field=\"coverageId\"]')",30000);
 await check('Enrollment form requires explicit coverage selection',"document.querySelector('[data-crude-cost-field=\"coverageId\"]').value===''");
 await set('[data-crude-cost-field="effectiveAt"]',`${day}T07:05:00`);
 await evaluate(`(()=>{
  const s=document.querySelector('[data-crude-cost-field="coverageId"]');
  s.value=s.options[1].value;s.dispatchEvent(new Event('change',{bubbles:true}));
 })()`);
 await set('[data-crude-cost-field="evidence"]','Enroll whole owned receipt for operational landed costs');
 await submit('[data-crude-costs="editor"]',60000);
 await wait(`!!document.querySelector('[data-crude-costs="record"]')&&${idle}`,60000);
 await click('[data-crude-costs="record"]',60000);
 await wait(`window.lastCostWorkspace?.parcel?.enrolled===true&&${idle}`,60000);
 await step('Enroll the fulfilled crude parcel receipt under the accepted book coverage.','[data-crude-costs="parcel-section"]');

 // 3. CP01: Adopt acquisition (7m) + inbound freight estimate (100k) while 75k is reserved and 0 dispatched -> 7.1m stays stock cost
 await check('Enrolled parcel displays 100000 owned, 75000 reserved, 25000 available and incomplete status before adoption',
  "(()=>{const t=document.querySelector('[data-crude-costs=\"parcel-section\"]').innerText;return t.includes('100000 bbl')&&t.includes('75000 bbl')&&t.includes('25000 bbl')&&t.includes('Incomplete');})()");

 await click('[data-crude-cost-op="adopt_acquisition"]',60000);
 await wait("!!document.querySelector('[data-crude-cost-field=\"sourceKind\"]')",30000);
 await set('[data-crude-cost-field="effectiveAt"]',`${day}T07:05:30`);
 await set('[data-crude-cost-field="sourceKind"]','receipt');
 await set('[data-crude-cost-field="evidence"]','Adopt fixed receipt goods consideration');
 await submit('[data-crude-costs="editor"]',60000);
 await wait(`!!document.querySelector('[data-crude-costs="record"]')&&${idle}`,60000);
 await click('[data-crude-costs="record"]',60000);
 await wait(`window.lastCostAssessment?.input?.acquisitionStatus==='accepted'&&${idle}`,60000);

 await click('[data-crude-cost-op="adopt_freight"]',60000);
 await wait("!!document.querySelector('[data-crude-cost-field=\"coverage\"]')",30000);
 await set('[data-crude-cost-field="effectiveAt"]',`${day}T07:06:00`);
 await set('[data-crude-cost-field="coverage"]','selected_claims');
 await wait("!!document.querySelector('[data-crude-cost-claim=\"claimKey\"]')",30000);
 await set('[data-crude-cost-claim="claimKey"]','SYNTH-INBOUND-01');
 await evaluate(`(()=>{
  const s=document.querySelector('[data-crude-cost-claim="supplier"]');
  const o=[...s.options].find(x=>x.value.startsWith(${q(f.parties.counterpartyId+'|')}));
  s.value=o?o.value:s.options[1].value;s.dispatchEvent(new Event('change',{bubbles:true}));
 })()`);
 await set('[data-crude-cost-claim="serviceKey"]','VOYAGE-LEG-1');
 await set('[data-crude-cost-claim="serviceFrom"]','2021-01-14T00:00:00');
 await set('[data-crude-cost-claim="serviceTo"]','2021-01-15T06:00:00');
 await set('[data-crude-cost-claim="state"]','estimate');
 await set('[data-crude-cost-claim="amount"]','100000');
 await set('[data-crude-cost-claim="documentKey"]','ACCRUAL-100K');
 await set('[data-crude-cost-claim="documentRevision"]','1');
 await set('[data-crude-cost-claim="lineKey"]','1');
 await set('[data-crude-cost-claim="liabilityEvidence"]','Owner separately bears completed inbound voyage leg');
 await set('[data-crude-cost-claim="evidence"]','Reviewed inbound freight accrual');
 await set('[data-crude-cost-field="evidence"]','Adopt incurred inbound freight estimate');
 await submit('[data-crude-costs="editor"]',60000);
 await wait(`!!document.querySelector('[data-crude-costs="record"]')&&${idle}`,60000);
 await click('[data-crude-costs="record"]',60000);
 await wait(`window.lastCostAssessment?.assessment?.total==='7100000'&&window.lastCostAssessment?.assessment?.remainingCost==='7100000'&&${idle}`,60000);
 await check('CP01 reserved stock retains full 7100000 USD landed cost (100000 owned, 75000 reserved, 25000 available)',
  "window.lastCostAssessment.input.reservedQuantity==='75000'&&window.lastCostAssessment.assessment.ownedQuantity==='100000'&&window.lastCostAssessment.assessment.availableQuantity==='25000'&&window.lastCostAssessment.assessment.remainingCost==='7100000'");

 // CP02: Record native dispatches (40k + 35k), refresh, record updated cost determination, and retain S1
 await nativeWrite(purchase,'dispatch','SYNTH-F5-DISP-40K',{receiptId,allocationId:reservations[0],quantity:'40000',titleTransferred:true},7);
 await nativeWrite(purchase,'dispatch','SYNTH-F5-DISP-35K',{receiptId,allocationId:reservations[1],quantity:'35000',titleTransferred:true},8);
 await click('[data-crude-parcels="refresh"]',60000);
 await wait(`window.lastCostWorkspace?.parcel?.dispatchedQuantity==='75000'&&window.lastCostAssessment?.current===false&&${idle}`,60000);
 await click('[data-crude-cost-op="record_determination"]',60000);
 await wait("!!document.querySelector('[data-crude-cost-field=\"evidence\"]')",30000);
 await set('[data-crude-cost-field="effectiveAt"]',`${day}T07:09:00`);
 await set('[data-crude-cost-field="evidence"]','Determine landed cost after 40k and 35k dispatches');
 await submit('[data-crude-costs="editor"]',60000);
 await wait(`!!document.querySelector('[data-crude-costs="record"]')&&${idle}`,60000);
 await check('Determination preview shows exact backend totals 7100000, 2840000, 2485000 and 1775000',
  "(()=>{const t=document.querySelector('[data-crude-costs=\"preview\"]').innerText;return t.includes('7100000 USD')&&t.includes('2840000 USD')&&t.includes('2485000 USD')&&t.includes('1775000 USD');})()");
 await click('[data-crude-costs="record"]',60000);
 await wait(`window.lastCostAssessment?.current===true&&window.lastCostAssessment?.assessment?.remainingCost==='1775000'&&${idle}`,60000);

 // Retain immutable Statement #1
 await click('[data-crude-cost-op="retain_statement"]',60000);
 await wait("!!document.querySelector('[data-crude-cost-field=\"evidence\"]')",30000);
 await set('[data-crude-cost-field="effectiveAt"]',`${day}T07:10:00`);
 await set('[data-crude-cost-field="evidence"]','Statement S1 before final carrier invoice');
 await submit('[data-crude-costs="editor"]',60000);
 await wait(`!!document.querySelector('[data-crude-costs="record"]')&&${idle}`,60000);
 await click('[data-crude-costs="record"]',60000);
 await wait(`window.lastCostWorkspace?.parcel?.statements?.length===1&&!!window.lastCostStatement&&${idle}`,60000);
 const s1Info=await evaluate(`({id:window.lastCostStatement.statementId,knownAt:window.lastCostStatement.statementKnownAt})`);
 const s1CutoffMs=(Math.floor(Date.parse(s1Info.knownAt)/1000)+1)*1000;
 await step('Adopt costs on reserved stock, dispatch 75000 bbl, verify 7100000 USD allocation and retain Statement 1.','[data-crude-costs="statement-detail"]');

 // Ensure database clock passes s1CutoffMs before revising freight so historical cutoff sits cleanly between S1 and S2.
 let clockAdvanced=false;
 for(let attempt=0;attempt<30;attempt++){
  const probe=await callApi(evaluate,'crude/parcels/cost-scope/workspace',{context:setup.business,parcelId:null});
  if(Date.parse(probe.context.knownAt)>s1CutoffMs){clockAdvanced=true;break;}
  await new Promise(resolve=>setTimeout(resolve,120));
 }
 assert.equal(clockAdvanced,true,'Database clock did not advance past S1 cutoff before freight revision');

 // 4. Late freight actualization (100k -> 120k) with dropped reply + full reload recovery -> retain S2
 await click('[data-crude-cost-op="revise_freight"]',60000);
 await wait("!!document.querySelector('[data-crude-cost-field=\"claimId\"]')",30000);
 await set('[data-crude-cost-field="effectiveAt"]',`${day}T07:12:00`);
 await evaluate(`(()=>{
  const s=document.querySelector('[data-crude-cost-field="claimId"]');
  s.value=s.options[1].value;s.dispatchEvent(new Event('change',{bubbles:true}));
 })()`);
 await set('[data-crude-cost-field="cause"]','actualization');
 await set('[data-crude-cost-field="amount"]','120000');
 await set('[data-crude-cost-field="documentKey"]','INV-CARRIER-120K');
 await set('[data-crude-cost-field="documentRevision"]','1');
 await set('[data-crude-cost-field="lineKey"]','1');
 await set('[data-crude-cost-field="documentDate"]','2021-01-14');
 await set('[data-crude-cost-field="reason"]','Final carrier freight invoice settled above estimate');
 await set('[data-crude-cost-field="evidence"]','Reviewed supplier invoice INV-CARRIER-120K');
 await submit('[data-crude-costs="editor"]',60000);
 await wait(`!!document.querySelector('[data-crude-costs="record"]')&&${idle}`,60000);
 await check('Freight revision preview displays exact adjustment bridge +20000, +8000, +7000 and +5000 USD',
  "(()=>{const t=document.querySelector('[data-crude-costs=\"preview\"]').innerText;return t.includes('7120000 USD')&&t.includes('+20000 USD')&&t.includes('+8000 USD')&&t.includes('+7000 USD')&&t.includes('+5000 USD');})()");
 await step('Preview late freight actualization to 120000 USD with its per-dispatch adjustment bridge.','[data-crude-costs="preview"]');

 // Simulate dropped committed record reply, reload the browser page, and confirm single commit via auto-restored recovery banner
 await evaluate('window.loseCostRecordReply=true');
 await click('[data-crude-costs="record"]',60000);
 await wait("!document.querySelector('[data-crude-costs=\"pending\"]').hidden",30000);
 // Open an existing reference link in this tab, retaining its session and pending request.
 await evaluate("history.replaceState(history.state,'','#reference/currencies')");
 await reloadPageLeaving(browser);
 await installProbes(evaluate);
 // A different page can enter a historical view before the pending parcel request is restored.
 await click('#as-of-context>summary');
 await set('#date-context-on',day);
 await wait(idle,60000);
 await click('#date-context-latest',60000);
 await wait(`window.costUiCalls.some(c=>c.path==='/api/date-schedules/context'&&c.body?.mode==='current'&&c.status===200)&&${idle}`,30000);
 await click('#apply-view-context',60000);
 await wait(`document.querySelector('#date-context').dataset.contextMode==='retained'&&${idle}`,30000);
 await click('#nav-facilities-crude',60000);
 await wait("!document.querySelector('[data-crude-costs=\"pending\"]').hidden",30000);
 await wait(idle,60000);
 await check('Historical recovery keeps both actions disabled',
  "document.querySelector('[data-crude-costs=status]').disabled&&document.querySelector('[data-crude-costs=retry]').disabled");
 await click('#current-view-context',60000);
 await wait(`document.querySelector('#workspace-mode-label').textContent.includes('current knowledge')&&${idle}`,10000);
 await check('Returning to current knowledge preserves the pending request',
  "!document.querySelector('[data-crude-costs=pending]').hidden&&!document.querySelector('[data-crude-costs=status]').disabled");
 await click('[data-crude-costs="status"]',60000);
 await wait(`document.querySelector('[data-crude-costs="pending"]').hidden&&${idle}`,60000);
 await openParcelsOnDay(browser,day);
 await wait(`!!document.querySelector('.tabulator-row[data-row-key="${parcelId}"]')&&${idle}`,60000);
 await click(`.tabulator-row[data-row-key="${parcelId}"]`,60000);
 await wait(`window.lastCostAssessment?.assessment?.total==='7120000'&&${idle}`,60000);
 await check('Reload recovery confirms single freight adjustment commit without duplication',
  "window.lastCostWorkspace?.parcel?.freightAdjustments?.length===1&&window.lastCostAssessment?.assessment?.remainingCost==='1780000'");

 // Retain Statement #2
 await wait(`!!document.querySelector('[data-crude-cost-op="retain_statement"]')&&${idle}`,60000);
 await click('[data-crude-cost-op="retain_statement"]',60000);
 await wait("!!document.querySelector('[data-crude-cost-field=\"evidence\"]')",30000);
 await set('[data-crude-cost-field="effectiveAt"]',`${day}T07:13:00`);
 await set('[data-crude-cost-field="evidence"]','Statement S2 after final freight invoice');
 await submit('[data-crude-costs="editor"]',60000);
 await wait(`!!document.querySelector('[data-crude-costs="record"]')&&${idle}`,60000);
 await click('[data-crude-costs="record"]',60000);
 await wait(`window.lastCostWorkspace?.parcel?.statements?.length===2&&window.lastCostStatement?.assessment?.total==='7120000'&&${idle}`,60000);
 await check('Retained Statement 2 displays corrected total 7120000 USD and full adjustment bridge +20000/+8000/+7000/+5000',
  "(()=>{const t=document.querySelector('[data-crude-costs=\"statement-detail\"]').innerText;return t.includes('7120000 USD')&&t.includes('1780000 USD')&&t.includes('+20000 USD')&&t.includes('+8000 USD')&&t.includes('+7000 USD')&&t.includes('+5000 USD');})()");
 await step('After reload recovery, retain Statement 2 showing 7120000 USD and the +20000 USD bridge.','[data-crude-costs="statement-detail"]');

 // 5. Inspect immutable S1 alongside S2 and verify plain domain labels & hidden raw UUIDs
 await wait(`!!document.querySelector('.tabulator-row[data-row-key="${s1Info.id}"]')&&${idle}`,60000);
 await click(`.tabulator-row[data-row-key="${s1Info.id}"]`,60000);
 await wait(`window.lastCostStatement?.statementId===${q(s1Info.id)}&&${idle}`,60000);
 await check('Retained Statement 1 remains immutable at 7100000 USD and 1775000 USD with zero adjustments',
  "(()=>{const t=document.querySelector('[data-crude-costs=\"statement-detail\"]').innerText;return t.includes('7100000 USD')&&t.includes('1775000 USD')&&window.lastCostStatement.freightAdjustments.length===0;})()");
 const visibleCosts=await evaluate("document.querySelector('[data-crude-parcels=\"costs\"]').innerText");
 assert.equal(uuidPattern.test(visibleCosts),false,'Visible cost panel must keep UUIDs inside collapsible Audit & technical details');
 assert.doesNotMatch(visibleCosts,/crude_parcel_cost_v1|selected_claims|estimate_revision|goods_only_v1/,'No raw wire enums in visible cost UI');
 await step('Open Statement 1 to confirm its original 7100000 USD total stays immutable.','[data-crude-costs="statement-detail"]');

 // 6. Live user timezone refresh + Historical cutoff read-only verification
 await click('#profile-open');
 await set('#zone','America/Chicago');
 await click('#profile-save',60000);
 await wait("document.querySelector('[data-crude-parcels=\"costs\"]').innerText.includes('America/Chicago')",30000);
 await click('#profile-open');
 await set('#zone','UTC');
 await click('#profile-save',60000);
 await wait("document.querySelector('[data-crude-parcels=\"costs\"]').innerText.includes('UTC')",30000);

 // Switch to Historical cutoff right after Statement #1 knowledge instant -> S2 hidden & writes locked
 const s1CutoffLocal=new Date(s1CutoffMs).toISOString().slice(0,19);
 await click('#as-of-context>summary');
 await set('#date-context-view',s1CutoffLocal);
 await click('#apply-view-context',60000);
 await wait(`window.lastCostWorkspace?.historical===true&&!!document.querySelector('.tabulator-row[data-row-key="${parcelId}"]')&&${idle}`,60000);
 await click(`.tabulator-row[data-row-key="${parcelId}"]`,60000);
 await wait(`window.lastCostWorkspace?.historical===true&&window.lastCostWorkspace?.parcel?.enrolled===true&&${idle}`,60000);
 await check('Historical cutoff is strictly read-only and hides Statement 2 recorded after the cutoff',
  "document.querySelector('[data-crude-costs=\"actions\"]').hidden&&window.lastCostWorkspace.parcel.statements.length===1&&window.lastCostWorkspace.parcel.freightAdjustments.length===0");
 await step('Historical cutoff mode is read-only and shows only Statement 1 as known at that time.','[data-crude-costs="parcel-section"]');
 await click('#current-view-context',60000);
 await wait(`document.querySelector('#workspace-mode-label').textContent.includes('current knowledge')&&${idle}`,60000);

 // 7. Native visibility separation: switch to editor (ReadTrades + AmendTrade, NO ReadParcelCosts)
 await persona('editor');
 await installProbes(evaluate);
 await evaluate('window.costUiCalls.length=0');
 await openParcelsOnDay(browser,day);
 await wait(`!!document.querySelector('.tabulator-row[data-row-key="${parcelId}"]')&&${idle}`,60000);
 await click(`.tabulator-row[data-row-key="${parcelId}"]`,60000);
 await wait(`document.querySelector('[data-crude-parcels="detail"]').innerText.includes(${q(parcelKey)})&&${idle}`,60000);
 await check('Operator without ReadParcelCosts sees no cost UI and makes zero cost API requests',
  "document.querySelector('[data-crude-parcels=\"costs\"]').hidden&&!window.costUiCalls.some(c=>c.path.includes('/cost-scope/'))&&document.querySelector('[data-cost-scope-details]').textContent.includes('Enrollment effective')&&!document.querySelector('[data-crude-parcels=\"detail\"]').textContent.includes('7120000')");
 await callApi(evaluate,'crude/parcels/cost-scope/workspace',{context:setup.business,parcelId},403);
 await step('An operator without parcel cost access sees only structural parcel constraints and no cost data.','[data-crude-parcels="detail"]');
 console.log('PASS F5 shared workspace UI: governance, enrollment, S1, freight actualization bridge, reload recovery, S1 immutability, historical cutoff and visibility separation');
}
