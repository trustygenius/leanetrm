import assert from 'node:assert/strict';

// Independent end-to-end cases over native title, inventory and invoicing.
export async function checkParcelFulfillment({api, bookCrude, business, crudeCtx, ownerId, day, template}) {
  const id = () => crypto.randomUUID();
  const at = minute => `${day}T07:${String(minute).padStart(2, '0')}:00Z`;
  const readParcel = parcelId => api('crude/parcels/read', {context:business,parcelId});
  const write = (command,minute,expected=200) => api('crude/parcels/record', {
    context:business,ownerId,operationId:id(),effectiveAt:at(minute),command,
  },expected);
  const readNative = tradeId => api('crude/operations/read',{context:crudeCtx,tradeId});
  let lastNativeRequest;
  async function native(tradeId,kind,fields,minute,expected=200) {
    const state = await readNative(tradeId);
    const body = {context:crudeCtx,tradeId,expectedRevision:state.head.revision,expectedVersion:state.version,
      operationId:id(),businessKey:`synthetic-${id()}`,profile:state.profile,effectiveAt:at(minute),
      evidence:'Synthetic parcel fulfillment regression',...fields};
    if(kind==='invoice') {
      const preview = await api('crude/operations/invoice/preview',body);
      body.previewHash = preview.previewHash;
    }
    lastNativeRequest={path:`crude/operations/${kind==='invoice'?'invoice/issue':kind}`,body};
    return api(lastNativeRequest.path,body,expected);
  }
  async function create(key,quantity,minute) {
    const p=template;
    return (await write({kind:'create',parcelKey:key,transportMode:'marine_vessel',
      legalEntityId:p.legalEntityId,legalEntityRevision:p.legalEntityRevision,
      deliveryReferenceCatalogId:p.deliveryReferenceCatalogId,deliveryReferenceRevisionId:p.deliveryReferenceRevisionId,
      commodityCode:p.commodityCode,gradeCode:p.gradeCode,
      originFacilityCode:p.originFacilityCode,originCustodyPointCode:p.originCustodyPointCode,
      destinationFacilityCode:p.destinationFacilityCode,destinationCustodyPointCode:p.destinationCustodyPointCode,
      stage:'planned',liftingFrom:`${day}T00:00:00Z`,liftingTo:`${day}T23:00:00Z`,quantity,
      carrierReference:'SYNTHETIC-FULFILLMENT',discrepancyTolerancePercent:null,evidence:'Synthetic parcel'},minute)).parcelId;
  }
  async function allocate(parcelId,lines,minute,expected=200) {
    const state=await readParcel(parcelId);
    return write({kind:'allocate',parcelId,expectedStateVersion:state.stateVersion,
      expectedAllocationPlanId:state.currentAllocationPlanId,lines,evidence:'Synthetic explicit allocations'},minute,expected);
  }
  const line=(role,tradeId,quantity,nativeEventId)=>({role,custodySide:role==='supply'?'origin':'destination',
    tradeId,tradeRevision:tradeId?1:null,quantity,...(nativeEventId?{nativeEventId}:{})});
  const invoiceFields=receiptId=>({receiptId,component:'consideration',decimalPlaces:2,roundingPolicy:'crude_cumulative_receipt_cash_v1'});

  // Parcel first: keep allocations active while native receipt and sale reservations fulfill them.
  const purchase=(await bookCrude(1,'10000')).tradeId;
  const sale=(await bookCrude(-1,'4000')).tradeId;
  const parcel=await create('FULFILLMENT-PARCEL-FIRST','10000',0);
  await allocate(parcel,[line('supply',purchase,'10000'),line('sale',sale,'4000'),line('owned_inventory',null,'6000')],1);
  let detail=await readParcel(parcel);
  const plan=detail.allocationPlans.find(p=>p.id===detail.currentAllocationPlanId);
  const link=role=>({planId:plan.id,ordinal:plan.lines.find(l=>l.role===role).ordinal});
  const receiptFields={quantity:'10000',titleTransferred:true,disposition:'owned_inventory',saleTradeId:null,saleRevision:null};
  await native(purchase,'receipt',receiptFields,2,422); // Unlinked receipt still double-claims capacity.
  await native(purchase,'receipt',{...receiptFields,quantity:'9999',parcelAllocations:[link('supply')]},2,422);
  const beforeReceiptContext=detail.context;
  const beforeReceiptVersion=detail.stateVersion;
  const receipt=await native(purchase,'receipt',{...receiptFields,parcelAllocations:[link('supply')]},2);
  assert.ok(receipt.eventId);
  const fulfilledVersion=(await readParcel(parcel)).stateVersion;
  const retriedReceipt=await api(lastNativeRequest.path,lastNativeRequest.body);
  assert.equal(retriedReceipt.eventId,receipt.eventId);
  assert.equal((await readParcel(parcel)).stateVersion,fulfilledVersion,'An exact native retry must not add another fulfillment');
  const selectedHistory=await api('market/context',{effectiveOn:day,knownAt:beforeReceiptContext.knownAt,mode:'at',selection:'latest_correction'});
  const historical=await api('crude/parcels/read',{parcelId:parcel,context:{...business,knowledgeMode:'retained',retained:selectedHistory.context}});
  assert.equal(historical.stateVersion,beforeReceiptVersion);
  assert.equal(historical.allocationPlans.find(p=>p.id===plan.id).lines.find(l=>l.role==='supply').nativeEventId,null);
  await api('market/current',{});
  const originalReceipt=(await readNative(purchase)).receipts.find(r=>r.id===receipt.eventId);
  await native(purchase,'receipt',{...receiptFields,quantity:'9000',businessKey:originalReceipt.business_key},2,422);

  detail=await readParcel(parcel);
  assert.equal(detail.currentAllocationPlanId,plan.id,'Fulfillment retains the active allocation plan');
  assert.equal(detail.allocationPlans.find(p=>p.id===plan.id).lines.find(l=>l.role==='supply').nativeEventId,receipt.eventId);
  await native(purchase,'invoice',invoiceFields(receipt.eventId),3);
  // A same-quantity reservation from another purchase cannot fulfill this parcel's sale.
  const unrelatedPurchase=(await bookCrude(1,'4000')).tradeId;
  const unrelatedReceipt=await native(unrelatedPurchase,'receipt',{...receiptFields,quantity:'4000'},3);
  await native(unrelatedPurchase,'allocation',{receiptId:unrelatedReceipt.eventId,quantity:'4000',saleTradeId:sale,saleRevision:1,
    parcelAllocations:[link('sale')]},4,422);
  assert.equal((await readNative(unrelatedPurchase)).allocations.length,0,'Failed lineage admission rolls back the native reservation');
  const reservation=await native(purchase,'allocation',{receiptId:receipt.eventId,quantity:'4000',saleTradeId:sale,saleRevision:1,
    parcelAllocations:[link('sale')]},4);
  const dispatch=await native(purchase,'dispatch',{receiptId:receipt.eventId,allocationId:reservation.eventId,quantity:'4000',titleTransferred:true},5);
  await native(sale,'invoice',{dispatchId:dispatch.eventId,component:'consideration',decimalPlaces:2,roundingPolicy:'crude_cumulative_receipt_cash_v1'},6);
  const owned=await readNative(purchase);
  assert.equal(owned.balances.acceptedQuantity,'10000');
  assert.equal(owned.balances.ownedQuantity,'6000');
  assert.equal(owned.balances.dispatchedQuantity,'4000');
  assert.equal(owned.invoices[0].amount,'750000');
  assert.equal((await readNative(sale)).invoices[0].amount,'300000');
  // Native event cannot fulfill another parcel's capacity.
  const receiptFirst=(await bookCrude(1,'100')).tradeId;
  const accepted=await native(receiptFirst,'receipt',{...receiptFields,quantity:'100'},0);
  const adopted=await create('FULFILLMENT-RECEIPT-FIRST','100',1);
  await allocate(adopted,[line('supply',receiptFirst,'100',accepted.eventId),line('owned_inventory',null,'100')],2);
  await native(receiptFirst,'invoice',invoiceFields(accepted.eventId),3);
  const adoptedDetail=await readParcel(adopted);
  assert.equal(adoptedDetail.balances.supplyAllocated,'100');
  assert.equal((await readNative(receiptFirst)).invoices[0].amount,'7500');
  await allocate(adopted,[line('supply',purchase,'100',receipt.eventId)],4,422);
  // A complete replacement must explicitly carry the exact native event links forward.
  await allocate(parcel,[line('supply',purchase,'10000',receipt.eventId),line('sale',sale,'4000',reservation.eventId),line('owned_inventory',null,'6000')],7);
  assert.equal((await readParcel(parcel)).balances.supplyAllocated,'10000');
  await allocate(parcel,[line('supply',receiptFirst,'100',accepted.eventId),line('owned_inventory',null,'100')],8,422);
  assert.equal((await readParcel(parcel)).balances.supplyAllocated,'10000','Rejected cross-parcel event reuse preserves the current plan');
  // Preview must enforce the same native receipt lineage as commit, and roll back all proposed facts.
  const sourceA=(await bookCrude(1,'100')).tradeId;
  const sourceB=(await bookCrude(1,'100')).tradeId;
  const saleB=(await bookCrude(-1,'100')).tradeId;
  const receiptA=await native(sourceA,'receipt',{...receiptFields,quantity:'100'},8);
  const receiptB=await native(sourceB,'receipt',{...receiptFields,quantity:'100'},8);
  const reservationB=await native(sourceB,'allocation',{receiptId:receiptB.eventId,quantity:'100',saleTradeId:saleB,saleRevision:1},9);
  const previewParcel=await create('FULFILLMENT-PREVIEW-LINEAGE','100',9);
  const beforePreview=await readParcel(previewParcel);
  const mismatchedLines=[line('supply',sourceA,'100',receiptA.eventId),line('sale',saleB,'100',reservationB.eventId)];
  await api('crude/parcels/preview',{context:business,ownerId,operationId:id(),effectiveAt:at(10),
    command:{kind:'allocate',parcelId:previewParcel,expectedStateVersion:beforePreview.stateVersion,
      expectedAllocationPlanId:beforePreview.currentAllocationPlanId,lines:mismatchedLines,evidence:'Synthetic mismatched preview'}},422);
  await allocate(previewParcel,mismatchedLines,10,422);
  const afterPreview=await readParcel(previewParcel);
  assert.equal(afterPreview.stateVersion,beforePreview.stateVersion);
  assert.deepEqual(afterPreview.allocationPlans,beforePreview.allocationPlans);
  await api('crude/parcels/preview',{context:business,ownerId,operationId:id(),effectiveAt:at(10),
    command:{kind:'allocate',parcelId:previewParcel,expectedStateVersion:beforePreview.stateVersion,
      expectedAllocationPlanId:beforePreview.currentAllocationPlanId,
      lines:[line('supply',sourceB,'100',receiptB.eventId),line('sale',saleB,'100',reservationB.eventId)],
      evidence:'Synthetic matching preview'}});
  assert.equal((await readParcel(previewParcel)).stateVersion,beforePreview.stateVersion,'Valid preview also leaves no durable facts');

  // Fulfilled physical sources cannot be discarded to receive a second cargo under one parcel.
  const replacementPurchase=(await bookCrude(1,'10000')).tradeId;
  await allocate(parcel,[line('supply',replacementPurchase,'10000'),line('owned_inventory',null,'10000')],11,422);
  const fulfilled=await readParcel(parcel);
  await write({kind:'release',parcelId:parcel,expectedStateVersion:fulfilled.stateVersion,
    expectedAllocationPlanId:fulfilled.currentAllocationPlanId,evidence:'Synthetic fulfilled release'},11,422);
  assert.equal((await readParcel(parcel)).currentAllocationPlanId,fulfilled.currentAllocationPlanId);
  const fulfilledStage=fulfilled.stages.at(-1);
  await write({kind:'stage',parcelId:parcel,expectedStateVersion:fulfilled.stateVersion,
    expectedStageRevision:fulfilledStage.revision,stage:fulfilledStage.stage,
    liftingFrom:fulfilledStage.liftingFrom,liftingTo:fulfilledStage.liftingTo,quantity:'9999',
    carrierReference:fulfilledStage.carrierReference,discrepancyTolerancePercent:null,
    evidence:'Synthetic shrink below fulfilled quantity'},11,422);

  console.log('PASS parcel-first and receipt-first native fulfillment, title, reservations, dispatch, invoices and non-duplication');
  return {parcel,adopted,receiptId:receipt.eventId,reservationId:reservation.eventId};
}
