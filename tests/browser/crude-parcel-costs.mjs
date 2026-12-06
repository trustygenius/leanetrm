import assert from 'node:assert/strict';
import {writeFile} from 'node:fs/promises';
import {execFileSync} from 'node:child_process';
import {withOwnedBrowser} from './owned-browser.mjs';

async function run(a) {
  const {command,evaluate,wait,persona,idle,url,fixture:f}=a;
  await command('Page.enable');await command('Runtime.enable');
  await command('Page.navigate',{url});await wait(idle,60000);await persona('trader');
  await evaluate(`window.costApi=async(path,body)=>{
    const b=await(await workspaceFetch('/api/bootstrap')).json();
    const response=await workspaceFetch('/api/'+path,body===undefined?{}:{method:'POST',
      headers:{'Content-Type':'application/json','X-Preview-CSRF':b.csrfToken},body:JSON.stringify(body)});
    return {status:response.status,value:await response.json()};
  };`);
  const api=async(path,body,expected=200)=>{
    const r=await evaluate(`costApi(${JSON.stringify(path)},${body===undefined?'undefined':JSON.stringify(body)})`);
    assert.equal(r.status,expected,`${path}: ${JSON.stringify(r.value)}`);return r.value;
  };
  for(const route of ['preview','record']) {
    const sizes=await evaluate(`(async()=>{
      const b=await(await workspaceFetch('/api/bootstrap')).json();const responses=[];
      for(const length of [262144,262145]) {
        const response=await workspaceFetch('/api/crude/parcels/cost-scope/${route}',{method:'POST',
          headers:{'Content-Type':'application/json','X-Preview-CSRF':b.csrfToken},body:'{}'.padEnd(length,' ')});
        responses.push({status:response.status,value:await response.json()});
      }return responses;
    })()`);
    assert.equal(sizes[0].status,400,'A full 256 KiB envelope reaches typed binding');
    assert.equal(sizes[1].status,413);assert.equal(sizes[1].value.code,'request_too_large');
  }
  const id=()=>crypto.randomUUID();
  const day=f.day,at=minute=>`${day}T07:${String(minute).padStart(2,'0')}:00Z`;
  const business={effectiveOn:day,knowledgeMode:'current',retained:null,convention:'facility_business_date_end_utc_v1'};
  const workspace=await api('workspace');
  const frame=date=>workspace.frames.find(x=>workspace.initialFrameIds.includes(x.id)&&Date.parse(x.at)===Date.parse(date)).id;
  const booking={snapshotId:frame('2020-12-18T16:00:00Z'),convention:'physical_crude_fixed_volume_v1',knowledgeMode:'current'};
  const nativeContext={...booking,snapshotId:frame(`${day}T08:00:00Z`)};
  const catalog=await api('crude/catalog',booking),assignment=catalog.assignments[0],profile=catalog.profiles[0];
  const book=async(direction,quantity,price)=>api('crude/book',{...booking,...f.parties,operationId:id(),bookId:f.bookId,
    definitionRevisionId:assignment.definitionRevisionId,assignmentCode:assignment.code,profile:profile.code,
    quantityBasis:profile.quantityBasis,tolerance:profile.tolerance,discounting:profile.discounting,direction,quantity,
    deliveryFrom:'2021-01-01T00:00:00Z',deliveryTo:'2021-02-01T00:00:00Z',paymentAt:'2021-02-01T00:00:00Z',
    fixedPrice:price,considerationDirection:direction==='receive'?'pay':'receive',handlingFee:null,handlingFeeDirection:null,
    handlingFeePaymentAt:null,deliveryCalendarPolicy:f.physicalCalendar,considerationCalendarPolicy:f.cashCalendar,feeCalendarPolicy:null});
  const purchase=(await book('receive','100000','70')).tradeId;
  const sales=[(await book('deliver','40000','80')).tradeId,(await book('deliver','35000','82')).tradeId];
  const directory=await api('crude/parcels/directory',{context:business});
  const p=directory.choices.deliveryPoints[0];
  const point={...p,catalogId:p.deliveryReferenceCatalogId,revisionId:p.deliveryReferenceRevisionId};
  const owner=directory.ownerId;
  const parcelWrite=(cmd,minute)=>api('crude/parcels/record',{context:business,ownerId:owner,operationId:id(),effectiveAt:at(minute),command:cmd});
  const parcelCommand={kind:'create',parcelKey:'SYNTHETIC-F3',transportMode:'marine_vessel',
    legalEntityId:f.parties.legalEntityId,legalEntityRevision:f.parties.legalEntityRevision,
    deliveryReferenceCatalogId:point.catalogId,deliveryReferenceRevisionId:point.revisionId,commodityCode:point.commodityCode,
    gradeCode:point.gradeCode,originFacilityCode:point.facilityCode,originCustodyPointCode:point.custodyPointCode,
    destinationFacilityCode:point.facilityCode,destinationCustodyPointCode:point.custodyPointCode,stage:'planned',
    liftingFrom:`${day}T00:00:00Z`,liftingTo:`${day}T23:00:00Z`,quantity:'100000',carrierReference:'SYNTHETIC-F3',
    discrepancyTolerancePercent:null,evidence:'Synthetic owned goods'};
  const parcel=(await parcelWrite(parcelCommand,0)).parcelId;
  const readParcel=()=>api('crude/parcels/read',{context:business,parcelId:parcel});
  const line=(role,tradeId,quantity)=>({role,custodySide:role==='supply'?'origin':'destination',tradeId,tradeRevision:tradeId?1:null,quantity});
  let detail=await readParcel();
  await parcelWrite({kind:'allocate',parcelId:parcel,expectedStateVersion:detail.stateVersion,expectedAllocationPlanId:null,
    lines:[line('supply',purchase,'100000'),line('sale',sales[0],'40000'),line('sale',sales[1],'35000'),line('owned_inventory',null,'25000')],
    evidence:'Synthetic complete quantity allocations'},1);
  detail=await readParcel();const plan=detail.allocationPlans.find(p=>p.id===detail.currentAllocationPlanId);
  const native=async(tradeId,kind,fields,minute,expected=200)=>{
    const state=await api('crude/operations/read',{context:nativeContext,tradeId});
    const body={context:nativeContext,tradeId,expectedRevision:state.head.revision,expectedVersion:state.version,operationId:id(),
      businessKey:`SYNTHETIC-${id()}`,profile:state.profile,effectiveAt:at(minute),evidence:'Synthetic F3 source',...fields};
    if(kind==='invoice')body.previewHash=(await api('crude/operations/invoice/preview',body)).previewHash;
    return api(`crude/operations/${kind==='invoice'?'invoice/issue':kind}`,body,expected);
  };
  const supply=plan.lines.find(l=>l.role==='supply');
  const receipt=(await native(purchase,'receipt',{quantity:'100000',titleTransferred:true,disposition:'owned_inventory',saleTradeId:null,saleRevision:null,
    parcelAllocations:[{planId:plan.id,ordinal:supply.ordinal}]},2)).eventId;
  const reservations=[];
  for(let n=0;n<2;n++)reservations.push((await native(purchase,'allocation',{receiptId:receipt,quantity:n===0?'40000':'35000',saleTradeId:sales[n],saleRevision:1,
    parcelAllocations:[{planId:plan.id,ordinal:plan.lines.find(l=>l.tradeId===sales[n]).ordinal}]},3)).eventId);
  const scopeWrite=(cmd,minute,who=owner)=>api('crude/parcels/cost-scope/record',{context:business,ownerId:who,operationId:id(),effectiveAt:at(minute),command:cmd});
  const coverage=(await scopeWrite({kind:'propose_book',bookId:id(),legalEntityId:f.parties.legalEntityId,legalEntityRevision:f.parties.legalEntityRevision,
    tradingBookId:f.bookId,currencyCatalogId:point.catalogId,currencyRevisionId:point.revisionId,currencyCode:'usd',
    quantityCatalogId:point.catalogId,quantityRevisionId:point.revisionId,quantityCode:point.quantityCode,
    profile:'crude_parcel_cost_v1',evidence:'Synthetic reviewed cost profile'},4)).coverageId;
  await api('profile',{profile:'risk'});const approver=(await readParcel()).ownerId;
  await scopeWrite({kind:'accept_book',coverageId:coverage,evidence:'Synthetic independent acceptance'},4,approver);
  await api('profile',{profile:'trader'});detail=await readParcel();
  await scopeWrite({kind:'enroll',coverageId:coverage,parcelId:parcel,receiptId:receipt,planId:plan.id,supplyOrdinal:supply.ordinal,
    expectedStateVersion:detail.stateVersion,evidence:'Synthetic whole receipt'},5);
  if(f.upgradeOnly) {
    await native(purchase,'dispatch',{receiptId:receipt,allocationId:reservations[0],quantity:'40000',titleTransferred:true},6);
    await native(purchase,'dispatch',{receiptId:receipt,allocationId:reservations[1],quantity:'35000',titleTransferred:true},7);
    const invoice=(await native(purchase,'invoice',{receiptId:receipt,component:'consideration',decimalPlaces:2,roundingPolicy:'crude_cumulative_receipt_cash_v1'},8)).eventId;
    await native(purchase,'invoice/void',{invoiceId:invoice,reversalPolicy:'crude_record_correction_v1'},9);
    await native(purchase,'invoice',{receiptId:receipt,component:'consideration',decimalPlaces:2,roundingPolicy:'crude_cumulative_receipt_cash_v1'},10);
    await writeFile(f.reportPath,JSON.stringify({parcel,purchase,sales,receipt,planId:plan.id,coverageId:coverage}));
    return;
  }
  const read=()=>api('crude/parcels/cost-scope/assessment',{context:business,parcelId:parcel});
  const pending=await read();assert.equal(pending.assessment.complete,false);assert.equal(pending.assessment.total,null);
  const accept=async(kind,fields,minute,parcelId=parcel,planId=plan.id)=>{
    const assessment=()=>api('crude/parcels/cost-scope/assessment',{context:business,parcelId});
    const current=await assessment();
    const body={context:business,ownerId:owner,operationId:id(),effectiveAt:at(minute),command:{kind,parcelId,planId,
      expectedHeadId:current.headId,sourceVersion:current.sourceVersion,evidence:'Synthetic reviewed source',...fields}};
    const preview=await api('crude/parcels/cost-scope/preview',body);
    assert.equal((await assessment()).headId,current.headId,'Preview creates no determination or source');
    const accepted=await api('crude/parcels/cost-scope/record',body);
    assert.deepEqual(accepted.assessment,preview.assessment);
    assert.deepEqual(await api('crude/parcels/cost-scope/record',body),accepted,'Retry retains its first outcome');
    return accepted;
  };
  await native(purchase,'dispatch',{receiptId:receipt,allocationId:reservations[0],quantity:'40000',titleTransferred:true},6);
  const incomplete=await accept('record_determination',{},7);
  const retain=async(determinationId,minute)=>scopeWrite({kind:'retain_statement',parcelId:parcel,determinationId,evidence:'Synthetic retained statement'},minute);
  const initialStatement=await retain(incomplete.determinationId,7);
  const acquisition=await accept('adopt_acquisition',{previousEvidenceId:null,sourceKind:'receipt',invoiceId:null,goodsCoverage:'goods_only_v1'},8);
  assert.equal(acquisition.assessment.total,null);assert.equal(acquisition.assessment.components[0].amount,'7000000');
  const claim={claimId:id(),claimKey:'SYNTHETIC-INBOUND',supplierId:f.parties.counterpartyId,supplierRevision:f.parties.counterpartyRevision,
    supplierRole:'service_vendor',serviceKey:'SYNTHETIC-LEG-1',serviceFrom:'2021-01-14T00:00:00Z',serviceTo:'2021-01-15T06:00:00Z',
    scope:'incurred_inbound_owner_v1',state:'estimate',amount:'100000',documentKey:'SYNTHETIC-ACCRUAL',documentRevision:'1',lineKey:'1',
    liabilityEvidence:'Owner separately bears this completed inbound leg; purchase is goods only',evidence:'Synthetic incurred service'};
  const freight=await accept('adopt_freight',{coverage:'selected_claims',currencyCatalogId:point.catalogId,currencyRevisionId:point.revisionId,currencyCode:'usd',claims:[claim]},9);
  assert.equal(freight.assessment.total,'7100000');assert.equal(freight.assessment.remainingCost,'4260000');
  assert.equal((await read()).current,true,'Committed source pins match the current complete determination');
  await native(purchase,'dispatch',{receiptId:receipt,allocationId:reservations[1],quantity:'35000',titleTransferred:true},10);
  assert.equal((await read()).current,false,'New movement invalidates accepted financial coverage');
  const determination=await accept('record_determination',{},11);
  assert.deepEqual(determination.assessment.dispatches.map(d=>d.cost),['2840000','2485000']);
  assert.equal(determination.assessment.remainingCost,'1775000');
  assert.equal((await read()).current,true);
  const s1=await retain(determination.determinationId,11);
  const saved=await api('crude/parcels/cost-scope/statement',{context:business,parcelId:parcel,statementId:s1.statementId});
  assert.deepEqual(saved.assessment,determination.assessment);
  assert.equal((await api('crude/parcels/cost-scope/statement',{context:business,parcelId:parcel,statementId:initialStatement.statementId})).assessment.complete,false);
  const invoice=(await native(purchase,'invoice',{receiptId:receipt,component:'consideration',decimalPlaces:2,roundingPolicy:'crude_cumulative_receipt_cash_v1'},12)).eventId;
  assert.equal((await read()).current,false,'Equal invoice creation still changes source evidence');
  const confirmed=await accept('adopt_acquisition',{previousEvidenceId:acquisition.acquisitionEvidenceId,sourceKind:'invoice',invoiceId:invoice,goodsCoverage:'goods_only_v1'},13);
  assert.equal(confirmed.assessment.total,'7100000');
  assert.deepEqual(confirmed.assessment.dispatches,determination.assessment.dispatches,'Invoice confirmation adds no acquisition cost');
  const payment=(await native(purchase,'payment',{invoiceId:invoice,amount:'100',direction:'pay'},14)).eventId;
  await native(purchase,'invoice/void',{invoiceId:invoice,reversalPolicy:'crude_record_correction_v1'},15,422);
  await native(purchase,'payment/reverse',{paymentId:payment,reversalPolicy:'crude_record_correction_v1'},16);
  assert.equal((await read()).assessment.total,'7100000','Payment reversal keeps the acquisition invoice cost');
  await native(purchase,'invoice/void',{invoiceId:invoice,reversalPolicy:'crude_record_correction_v1'},17);
  const voided=await read();
  assert.equal(voided.current,false);assert.equal(voided.assessment.complete,false);assert.equal(voided.assessment.total,null);
  const repair=await accept('adopt_acquisition',{previousEvidenceId:confirmed.acquisitionEvidenceId,sourceKind:'receipt',invoiceId:null,goodsCoverage:'goods_only_v1'},18);
  assert.equal(repair.assessment.total,'7100000','Explicit receipt repair replaces equal evidence on the same component');
  const replacement=(await native(purchase,'invoice',{receiptId:receipt,component:'consideration',decimalPlaces:2,roundingPolicy:'crude_cumulative_receipt_cash_v1'},19)).eventId;
  assert.equal((await read()).assessment.complete,false,'Reissued acquisition invoice requires explicit source confirmation');
  const reissued=await accept('adopt_acquisition',{previousEvidenceId:repair.acquisitionEvidenceId,sourceKind:'invoice',invoiceId:replacement,goodsCoverage:'goods_only_v1'},20);
  assert.equal(reissued.assessment.total,'7100000');
  await native(purchase,'invoice/void',{invoiceId:replacement,reversalPolicy:'crude_record_correction_v1'},21);
  assert.equal((await read()).assessment.total,null,'A second void cannot reactivate earlier receipt evidence');
  const repaired=await accept('adopt_acquisition',{previousEvidenceId:reissued.acquisitionEvidenceId,sourceKind:'receipt',invoiceId:null,goodsCoverage:'goods_only_v1'},22);
  assert.equal(repaired.assessment.total,'7100000');
  assert.equal((await read()).current,true);
  assert.deepEqual((await api('crude/parcels/cost-scope/statement',{context:business,parcelId:parcel,statementId:s1.statementId})).assessment,saved.assessment);
  // Native acquisition activity can precede enrollment. The finance observer must
  // discover those same occurrences on both a fresh install and a populated upgrade.
  const ownedParcel=async(key,quantity,price,minute)=>{
    const purchaseId=(await book('receive',quantity,price)).tradeId;
    const parcelId=(await parcelWrite({...parcelCommand,parcelKey:key,transportMode:'pipeline',quantity},minute)).parcelId;
    let detail=await api('crude/parcels/read',{context:business,parcelId});
    await parcelWrite({kind:'allocate',parcelId,expectedStateVersion:detail.stateVersion,expectedAllocationPlanId:null,
      lines:[line('supply',purchaseId,quantity),line('owned_inventory',null,quantity)],evidence:'Synthetic whole receipt'},minute+1);
    detail=await api('crude/parcels/read',{context:business,parcelId});
    const plan=detail.allocationPlans.find(p=>p.id===detail.currentAllocationPlanId),supply=plan.lines.find(l=>l.role==='supply');
    const receiptId=(await native(purchaseId,'receipt',{quantity,titleTransferred:true,disposition:'owned_inventory',saleTradeId:null,
      saleRevision:null,parcelAllocations:[{planId:plan.id,ordinal:supply.ordinal}]},minute+2)).eventId;
    return {purchaseId,parcelId,plan,supply,receiptId};
  };
  const {purchaseId:earlyPurchase,parcelId:earlyParcel,plan:earlyPlan,supply:earlySupply,receiptId:preEnrollmentReceipt}=
    await ownedParcel('SYNTHETIC-F3-EARLY','1','70',23);
  const preEnrollmentVoided=(await native(earlyPurchase,'invoice',{receiptId:preEnrollmentReceipt,component:'consideration',decimalPlaces:2,
    roundingPolicy:'crude_cumulative_receipt_cash_v1'},26)).eventId;
  await native(earlyPurchase,'invoice/void',{invoiceId:preEnrollmentVoided,reversalPolicy:'crude_record_correction_v1'},27);
  const preEnrollmentInvoice=(await native(earlyPurchase,'invoice',{receiptId:preEnrollmentReceipt,component:'consideration',decimalPlaces:2,
    roundingPolicy:'crude_cumulative_receipt_cash_v1'},28)).eventId;
  const early=await api('crude/parcels/read',{context:business,parcelId:earlyParcel});
  await scopeWrite({kind:'enroll',coverageId:coverage,parcelId:earlyParcel,receiptId:preEnrollmentReceipt,planId:earlyPlan.id,
    supplyOrdinal:earlySupply.ordinal,expectedStateVersion:early.stateVersion,evidence:'Synthetic prior invoice enrollment'},29);
  await accept('adopt_acquisition',{previousEvidenceId:null,sourceKind:'invoice',invoiceId:preEnrollmentInvoice,goodsCoverage:'goods_only_v1'},30,earlyParcel,earlyPlan.id);
  const maxClaims=Array.from({length:100},(_,i)=>({...claim,claimId:id(),claimKey:`SYNTHETIC-${i}`,serviceKey:`SYNTHETIC-${i}`,amount:'0'}));
  const earlyCurrent=await api('crude/parcels/cost-scope/assessment',{context:business,parcelId:earlyParcel});
  const maxBody={context:business,ownerId:owner,operationId:id(),effectiveAt:at(31),command:{kind:'adopt_freight',parcelId:earlyParcel,planId:earlyPlan.id,
    expectedHeadId:earlyCurrent.headId,sourceVersion:earlyCurrent.sourceVersion,evidence:'Synthetic maximum claim count',coverage:'selected_claims',
    currencyCatalogId:point.catalogId,currencyRevisionId:point.revisionId,currencyCode:'usd',claims:maxClaims}};
  assert.equal((await api('crude/parcels/cost-scope/preview',maxBody)).assessment.total,'70');
  for(const claims of [
    [maxClaims[0],{...maxClaims[1],claimKey:maxClaims[0].claimKey}],
    [{...maxClaims[0],state:'actual'},{...maxClaims[1],state:'actual',documentRevision:'2'}],
    [{...maxClaims[0],claimId:earlyCurrent.input.enrollmentId}],
    [{...maxClaims[0],claimId:earlyCurrent.input.acquisitionEvidenceId}],
  ]) await api('crude/parcels/cost-scope/preview',{...maxBody,command:{...maxBody.command,claims}},422);
  await api('crude/parcels/cost-scope/preview',{...maxBody,command:{...maxBody.command,claims:[...maxClaims,{...claim,claimId:id()}]}},422);
  const noFreight=await accept('adopt_freight',{coverage:'no_freight',currencyCatalogId:point.catalogId,currencyRevisionId:point.revisionId,
    currencyCode:'usd',claims:[]},31,earlyParcel,earlyPlan.id);
  assert.equal(noFreight.assessment.total,'70');assert.equal(noFreight.assessment.remainingCost,'70');
  const zero=await ownedParcel('SYNTHETIC-F3-ZERO','0.001','0.01',32);
  const zeroDetail=await api('crude/parcels/read',{context:business,parcelId:zero.parcelId});
  await scopeWrite({kind:'enroll',coverageId:coverage,parcelId:zero.parcelId,receiptId:zero.receiptId,planId:zero.plan.id,
    supplyOrdinal:zero.supply.ordinal,expectedStateVersion:zeroDetail.stateVersion,evidence:'Synthetic rounded-zero goods'},35);
  const zeroSource=await accept('adopt_acquisition',{previousEvidenceId:null,sourceKind:'receipt',invoiceId:null,goodsCoverage:'goods_only_v1'},36,zero.parcelId,zero.plan.id);
  const zeroCost=await accept('adopt_freight',{coverage:'no_freight',currencyCatalogId:point.catalogId,currencyRevisionId:point.revisionId,
    currencyCode:'usd',claims:[]},37,zero.parcelId,zero.plan.id);
  assert.equal(zeroCost.assessment.complete,true);assert.equal(zeroCost.assessment.total,'0');
  const zeroInvoice=(await native(zero.purchaseId,'invoice',{receiptId:zero.receiptId,component:'consideration',decimalPlaces:2,
    roundingPolicy:'crude_cumulative_receipt_cash_v1'},38)).eventId;
  const zeroConfirmed=await accept('adopt_acquisition',{previousEvidenceId:zeroSource.acquisitionEvidenceId,sourceKind:'invoice',
    invoiceId:zeroInvoice,goodsCoverage:'goods_only_v1'},39,zero.parcelId,zero.plan.id);
  await native(zero.purchaseId,'invoice/void',{invoiceId:zeroInvoice,reversalPolicy:'crude_record_correction_v1'},40);
  assert.equal((await api('crude/parcels/cost-scope/assessment',{context:business,parcelId:zero.parcelId})).assessment.total,null);
  const zeroRepair=await accept('adopt_acquisition',{previousEvidenceId:zeroConfirmed.acquisitionEvidenceId,sourceKind:'receipt',
    invoiceId:null,goodsCoverage:'goods_only_v1'},41,zero.parcelId,zero.plan.id);
  assert.equal(zeroRepair.assessment.complete,true);assert.equal(zeroRepair.assessment.total,'0');
  assert.notEqual(zeroRepair.acquisitionEvidenceId,zeroConfirmed.acquisitionEvidenceId);
  await writeFile(f.reportPath,JSON.stringify({parcel,purchase,sales,receipt,planId:plan.id,coverageId:coverage,invoice,replacement,
    acquisitionEvidenceId:repaired.acquisitionEvidenceId,determinationId:repaired.determinationId,statementId:s1.statementId,s1:saved.assessment,
    preEnrollmentReceipt,preEnrollmentVoided,preEnrollmentInvoice,earlyParcel}));
  execFileSync(f.python,['tools/crude_parcel_cost_source_races.py',url,f.reportPath],{stdio:'inherit',timeout:180000});
  console.log('PASS F3 reviewed source adoption, pending movement, immutable statements and equal invoice confirmation');
}
await withOwnedBrowser(process.argv[2],process.argv[3],run);
