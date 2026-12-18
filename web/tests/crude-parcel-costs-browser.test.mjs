import test from 'node:test';
import assert from 'node:assert/strict';
import {browserAvailable,browserTestTimeout,withBrowserPage} from './browser-page.mjs';

const options={skip:!browserAvailable,timeout:browserTestTimeout};
const uuidPattern=/[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}/i;

test('Crude parcel cost panel enforces ReadParcelCosts visibility, plain labels, live timezone refresh, stale preview invalidation, reload recovery and historical read-only lock',options,()=>withBrowserPage(
 '<meta name="viewport" content="width=device-width, initial-scale=1"><link rel="stylesheet" href="/vendor/tabulator.css"><link rel="stylesheet" href="/app.css"><main id="host"></main>',
 async evaluate=>{
  const parcelId='41000000-0000-4000-8000-000000000001';
  const planId='42000000-0000-4000-8000-000000000001';
  const enrollmentId='43000000-0000-4000-8000-000000000001';
  const coverageId='44000000-0000-4000-8000-000000000001';
  const bookId='45000000-0000-4000-8000-000000000001';
  const receiptId='46000000-0000-4000-8000-000000000001';
  const claimId='47000000-0000-4000-8000-000000000001';
  const rev1Id='48000000-0000-4000-8000-000000000001';
  const rev2Id='48000000-0000-4000-8000-000000000002';
  const det1Id='49000000-0000-4000-8000-000000000001';
  const stmt1Id='4a000000-0000-4000-8000-000000000001';
  const disp1Id='4b000000-0000-4000-8000-000000000001';
  const disp2Id='4b000000-0000-4000-8000-000000000002';
  const sale1Id='4c000000-0000-4000-8000-000000000001';
  const sale2Id='4c000000-0000-4000-8000-000000000002';
  const supplierId='4d000000-0000-4000-8000-000000000001';
  const refCat='10000000-0000-0000-0000-000000000001';
  const refRev='20000000-0000-0000-8000-000000000001';
  const srcVer='a'.repeat(64);

  const wsPayload={
   ownerId:'owner-1',
   context:{contextId:'51000000-0000-4000-8000-000000000001',effectiveOn:'2021-01-15',knownAt:'2021-01-15T18:00:00Z'},
   historical:false,
   capabilities:{proposeBook:true,approveBook:true,enroll:true,recordCosts:true},
   coverages:[{
    coverageId,coverageRevision:1,accountingBookId:bookId,profile:'crude_parcel_cost_v1',evidence:'Approved cost policy',
    effectiveAt:'2021-01-15T12:00:00Z',legalEntityId:'30000000-0000-4000-8000-000000000001',legalEntityRevision:1,legalEntityName:'Synthetic Entity 01',
    tradingBookId:'31000000-0000-4000-8000-000000000001',tradingBookName:'Crude Desk Book',
    currencyCatalogId:refCat,currencyRevisionId:refRev,currencyCode:'usd',currencyDisplayCode:'USD',currencyName:'US Dollar',
    quantityCatalogId:refCat,quantityRevisionId:refRev,quantityCode:'synthetic_crude_quantity',unitSymbol:'bbl',
    proposerActorId:'32000000-0000-4000-8000-000000000001',proposerHumanId:'32000000-0000-4000-8000-000000000001',proposerName:'Alice Editor',
    status:'accepted',canAccept:false,
    acceptance:{id:'33000000-0000-4000-8000-000000000001',actorId:'34000000-0000-4000-8000-000000000001',humanId:'34000000-0000-4000-8000-000000000001',approverName:'Bob Approver',effectiveAt:'2021-01-15T12:05:00Z'},
    withdrawal:null,
   },{
    coverageId:'44000000-0000-4000-8000-000000000002',coverageRevision:1,accountingBookId:'45000000-0000-4000-8000-000000000002',profile:'crude_parcel_cost_v1',evidence:'Self-proposed coverage',
    effectiveAt:'2021-01-15T12:02:00Z',legalEntityId:'30000000-0000-4000-8000-000000000001',legalEntityRevision:1,legalEntityName:'Synthetic Entity 01',
    tradingBookId:'31000000-0000-4000-8000-000000000001',tradingBookName:'Crude Desk Book',
    currencyCatalogId:refCat,currencyRevisionId:refRev,currencyCode:'usd',currencyDisplayCode:'USD',currencyName:'US Dollar',
    quantityCatalogId:refCat,quantityRevisionId:refRev,quantityCode:'synthetic_crude_quantity',unitSymbol:'bbl',
    proposerActorId:'32000000-0000-4000-8000-000000000001',proposerHumanId:'32000000-0000-4000-8000-000000000001',proposerName:'Alice Editor',
    status:'proposed',canAccept:false,
    acceptance:null,
    withdrawal:null,
   }],
   choices:{
    legalEntities:[{id:'30000000-0000-4000-8000-000000000001',revision:1,name:'Synthetic Entity 01'}],
    tradingBooks:[{id:'31000000-0000-4000-8000-000000000001',name:'Crude Desk Book'}],
    currencies:[{catalogId:refCat,revisionId:refRev,code:'usd',displayCode:'USD',name:'US Dollar',minorUnits:2}],
    quantitySpecifications:[{catalogId:refCat,revisionId:refRev,code:'synthetic_crude_quantity',unitCode:'bbl',unitSymbol:'bbl',label:'Synthetic Crude Grade A'}],
    suppliers:[{id:supplierId,revision:1,name:'Synthetic Carrier Corp'}],
   },
   parcel:{
    enrolled:true,stateVersion:4,enrollmentId,coverageId,accountingBookId:bookId,
    receiptId,receiptKey:'REC-100K',purchaseTradeId:'4e000000-0000-4000-8000-000000000001',purchaseTradeReference:'TR-000101',
    tradingBookId:'31000000-0000-4000-8000-000000000001',tradingBookName:'Crude Desk Book',
    currencyCode:'usd',currencyDisplayCode:'USD',unitSymbol:'bbl',
    receiptQuantity:'100000',dispatchedQuantity:'75000',enrolledAt:'2021-01-15T12:10:00Z',
    dispatches:[
     {dispatchId:disp1Id,ordinal:1,businessKey:'DISP-40K',saleTradeId:sale1Id,saleRevision:1,saleTradeReference:'TR-000201',quantity:'40000',effectiveAt:'2021-01-15T13:00:00Z'},
     {dispatchId:disp2Id,ordinal:2,businessKey:'DISP-35K',saleTradeId:sale2Id,saleRevision:1,saleTradeReference:'TR-000202',quantity:'35000',effectiveAt:'2021-01-15T14:00:00Z'},
    ],
    activeInvoices:[
     {invoiceId:'52000000-0000-4000-8000-000000000001',businessKey:'INV-EUR-99',amount:'6200000',currencyCode:'eur',currencyDisplayCode:'EUR',dueDate:'2021-01-25',effectiveAt:'2021-01-15T12:15:00Z'},
    ],
    claimSuppliers:[{supplierId,supplierRevision:1,name:'Synthetic Carrier Corp'}],
    determinationCount:1,
    statements:[{statementId:stmt1Id,determinationId:det1Id,determinationRevision:1,complete:true,total:'7100000',remainingCost:'1775000',evidence:'Statement S1 baseline',effectiveAt:'2021-01-15T14:30:00Z',sourceKnownAt:'2021-01-15T14:30:00Z',statementKnownAt:'2021-01-15T14:35:00Z',hasFreightAdjustment:false}],
    statementsTotal:1,
    statementsHasMore:false,
    freightAdjustments:[],
    freightAdjustmentsTotal:0,
    freightAdjustmentsHasMore:false,
   },
  };

  const assessPayload={
   context:wsPayload.context,
   sourceVersion:srcVer,
   headId:det1Id,
   current:true,
   freightClaims:[{
    claimId,claimKey:'INBOUND-LEG-01',supplierId,supplierRevision:1,serviceKey:'VOYAGE-01',
    serviceFrom:'2021-01-14T00:00:00Z',serviceTo:'2021-01-15T06:00:00Z',
    revisionId:rev1Id,revision:1,previousRevisionId:null,state:'estimate',amount:'100000',
    cause:null,reason:null,documentKey:'ACC-100',documentRevision:'1',lineKey:'1',documentDate:null,
    evidence:'Incurred inbound freight estimate',effectiveAt:'2021-01-15T12:20:00Z',knownAt:'2021-01-15T12:21:00Z',
   }],
   accepted:{determinationId:det1Id,assessment:{complete:true,reasons:[],ownedQuantity:'25000',availableQuantity:'25000',total:'7100000',remainingCost:'1775000',
    components:[
     {componentId:enrollmentId,revisionId:'4f000000-0000-4000-8000-000000000001',amount:'7000000',remainingCost:'1750000',dispatchCosts:['2800000','2450000']},
     {componentId:claimId,revisionId:rev1Id,amount:'100000',remainingCost:'25000',dispatchCosts:['40000','35000']},
    ],
    dispatches:[
     {dispatchId:disp1Id,saleTradeId:sale1Id,saleRevision:1,ordinal:1,cost:'2840000'},
     {dispatchId:disp2Id,saleTradeId:sale2Id,saleRevision:1,ordinal:2,cost:'2485000'},
    ]},freightAdjustment:null},
   input:{
    enrollmentId,coverageId,planId,receiptId,implementation:'crude_parcel_cost_v1',decimalPlaces:2,rounding:'ties_to_even',
    currency:{catalogId:refCat,revisionId:refRev,code:'usd'},
    quantitySpecification:{catalogId:refCat,revisionId:refRev,code:'synthetic_crude_quantity'},
    receiptQuantity:'100000',reservedQuantity:'0',
    dispatches:[
     {dispatchId:disp1Id,saleTradeId:sale1Id,saleRevision:1,ordinal:1,quantity:'40000'},
     {dispatchId:disp2Id,saleTradeId:sale2Id,saleRevision:1,ordinal:2,quantity:'35000'},
    ],
    components:[
     {componentId:enrollmentId,revisionId:'4f000000-0000-4000-8000-000000000001',kind:'acquisition',state:'actual',amount:'7000000'},
     {componentId:claimId,revisionId:rev1Id,kind:'freight',state:'estimate',amount:'100000'},
    ],
    acquisitionEvidenceId:'4f000000-0000-4000-8000-000000000001',acquisitionStatus:'accepted',
    freightCoverageId:'50000000-0000-4000-8000-000000000001',freightCoverage:'selected_claims',
    activeInvoiceIds:[],voidIds:[],stateVersion:4,withdrawalId:null,sourceVersion:srcVer,headId:det1Id,
   },
   assessment:{complete:true,reasons:[],ownedQuantity:'25000',availableQuantity:'25000',total:'7100000',remainingCost:'1775000',
    components:[
     {componentId:enrollmentId,revisionId:'4f000000-0000-4000-8000-000000000001',amount:'7000000',remainingCost:'1750000',dispatchCosts:['2800000','2450000']},
     {componentId:claimId,revisionId:rev1Id,amount:'100000',remainingCost:'25000',dispatchCosts:['40000','35000']},
    ],
    dispatches:[
     {dispatchId:disp1Id,saleTradeId:sale1Id,saleRevision:1,ordinal:1,cost:'2840000'},
     {dispatchId:disp2Id,saleTradeId:sale2Id,saleRevision:1,ordinal:2,cost:'2485000'},
    ]},
  };

  await evaluate(`(async()=>{
   const {setupCrudeParcelCosts}=await import('/crude-parcel-costs-view.js');
   window.__calls=[];
   window.__perms=new Set();
   window.__zone='America/Chicago';
   window.__ctx={effectiveOn:'2021-01-15',knowledgeMode:'current',retained:null,convention:'facility_business_date_end_utc_v1'};
   window.__ws=${JSON.stringify(wsPayload)};
   window.__assess=${JSON.stringify(assessPayload)};
   window.__dropRecord=false;
   window.__rejectRecord=false;
   window.__ambiguousTime=false;
   window.__hideStatementsInHistorical=false;
   window.__recordedOps=new Map();
   window.__api=async(path,body)=>{
    __calls.push({path,body});
    if(path==='time/inspect'){
     if(__ambiguousTime){
      return {candidates:[{instant:'2021-11-07T06:30:00Z',offset:'-05:00'},{instant:'2021-11-07T07:30:00Z',offset:'-06:00'}]};
     }
     const utc=body.timeZone==='America/Chicago'?'2021-01-15T15:00:00Z':'2021-01-15T09:00:00Z';
     return {candidates:[{instant:utc,offset:body.timeZone==='America/Chicago'?'-06:00':'+00:00'}]};
    }
    if(path==='crude/parcels/cost-scope/workspace'){
     const copy=structuredClone({...__ws,historical:__ctx.knowledgeMode!=='current'});
     if(copy.historical&&__hideStatementsInHistorical&&copy.parcel?.enrolled){
      copy.parcel.statements=[];copy.parcel.statementsTotal=0;copy.parcel.statementsHasMore=false;
     }
     return copy;
    }
    if(path==='crude/parcels/cost-scope/assessment')return structuredClone(__assess);
    if(path==='crude/parcels/cost-scope/statement')return {
     statementId:${JSON.stringify(stmt1Id)},determinationId:${JSON.stringify(det1Id)},input:__assess.input,assessment:__assess.assessment,
     effectiveAt:'2021-01-15T14:30:00Z',sourceKnownAt:'2021-01-15T14:30:00Z',acceptedKnownAt:'2021-01-15T14:31:00Z',statementKnownAt:'2021-01-15T14:35:00Z',
     freightAdjustment:null,freightAdjustments:[]
    };
    if(path==='crude/parcels/cost-scope/preview'){
     return {
      assessment:{...__assess.assessment,total:'7120000',remainingCost:'1780000',
       dispatches:[{dispatchId:${JSON.stringify(disp1Id)},saleTradeId:${JSON.stringify(sale1Id)},saleRevision:1,ordinal:1,cost:'2848000'},
        {dispatchId:${JSON.stringify(disp2Id)},saleTradeId:${JSON.stringify(sale2Id)},saleRevision:1,ordinal:2,cost:'2492000'}]},
      freightAdjustment:{
       componentId:${JSON.stringify(claimId)},claimKey:'INBOUND-LEG-01',previousRevisionId:${JSON.stringify(rev1Id)},revisionId:${JSON.stringify(rev2Id)},
       previousAmount:'100000',amount:'120000',total:'20000',previousRemainingCost:'25000',remainingCost:'30000',remainingCostDelta:'5000',
       cause:'actualization',reason:'Final carrier invoice',documentKey:'INV-120',documentRevision:'1',lineKey:'1',documentDate:'2021-01-14',
       dispatches:[
        {dispatchId:${JSON.stringify(disp1Id)},saleTradeId:${JSON.stringify(sale1Id)},saleRevision:1,ordinal:1,previousCost:'40000',cost:'48000',delta:'8000'},
        {dispatchId:${JSON.stringify(disp2Id)},saleTradeId:${JSON.stringify(sale2Id)},saleRevision:1,ordinal:2,previousCost:'35000',cost:'42000',delta:'7000'},
       ]
      }
     };
    }
    if(path==='crude/parcels/cost-scope/record'){
     if(__rejectRecord){__rejectRecord=false;throw Object.assign(new Error('Synthetic known rejection'),{code:'crude_cost_stale_head'});}
     if(__dropRecord){__dropRecord=false;throw new TypeError('Synthetic dropped reply');}
     __recordedOps.set(body.operationId,{determinationId:'49000000-0000-4000-8000-000000000002'});
     return {determinationId:'49000000-0000-4000-8000-000000000002',freightRevisionId:${JSON.stringify(rev2Id)}};
    }
    if(path==='crude/parcels/cost-scope/status'){
     return __recordedOps.has(body.operationId)?{found:true,outcome:__recordedOps.get(body.operationId)}:{found:false};
    }
    throw Error('Unexpected path: '+path);
   };
   window.__panel=setupCrudeParcelCosts(document.getElementById('host'),{
    api:__api,act:w=>window.__act=w(),busy:()=>false,zone:()=>__zone,identity:()=>'trader-1',
    context:()=>{if(!__ctx)throw Error('Apply the changed context');return __ctx;},permission:p=>__perms.has(p),changed:()=>{},
   });
   await __panel.load(${JSON.stringify(parcelId)});
  })()`);

  // 1. Without ReadParcelCosts: hidden and zero API calls
  assert.equal(await evaluate('document.getElementById("host").hidden'),true,'Cost panel stays hidden without ReadParcelCosts');
  assert.equal(await evaluate('__calls.length'),0,'Zero cost API calls without ReadParcelCosts');

  // 2. With ReadParcelCosts: renders independent quantities, plain labels, and zero raw UUIDs outside <details>
  await evaluate(`(async()=>{__perms=new Set(['ReadParcelCosts','RecordParcelCosts','ApproveAccountingPolicy']);await __panel.load(${JSON.stringify(parcelId)});})()`);
  assert.equal(await evaluate('document.getElementById("host").hidden'),false);
  const visibleText=await evaluate('document.body.innerText');
  assert.equal(uuidPattern.test(visibleText),false,'Primary visible text must keep UUIDs inside collapsible Audit & technical details');
  assert.doesNotMatch(visibleText,/crude_parcel_cost_v1|selected_claims|estimate_revision|goods_only_v1/,'No raw wire enums in visible practitioner UI');
  assert.match(visibleText,/100000 bbl/);
  assert.match(visibleText,/75000 bbl/);
  assert.match(visibleText,/25000 bbl/);
  assert.match(visibleText,/7100000 USD/);
  assert.match(visibleText,/1775000 USD/);
  assert.match(visibleText,/Synthetic Carrier Corp/);
  assert.match(visibleText,/DISP-40K/);
  assert.match(visibleText,/TR-000201/);
  assert.match(visibleText,/Statement #1/);

  // 2b. Self-proposed coverage disables Accept button even when ApproveAccountingPolicy is held (M3)
  await evaluate(`document.querySelector('.tabulator-row[data-row-key="44000000-0000-4000-8000-000000000002"]').click()`);
  assert.equal(await evaluate(`document.querySelector('[data-crude-cost-op="accept_book"]').disabled`),true,'Self-approval button must stay disabled when canAccept is false');

  // 2c. Adopt acquisition uses each invoice's own currencyDisplayCode (M3)
  await evaluate(`document.querySelector('[data-crude-cost-op="adopt_acquisition"]').click()`);
  const invoiceOptionText=await evaluate(`[...document.querySelector('[data-crude-cost-field="invoiceId"]').options].map(o=>o.text).join('|')`);
  assert.match(invoiceOptionText,/INV-EUR-99 · 6200000 EUR/,'Active invoice dropdown must display the invoice currency, not the parcel currency');

  // 3. Open revise_freight editor, assert blank initial selectors and document fields (M2), mounted Use-current-time & DST select (H1)
  await evaluate(`(async()=>{
   document.querySelector('[data-crude-cost-op="revise_freight"]').click();
   if(document.querySelector('[data-crude-cost-field="claimId"]').value!=='')throw Error('Claim selector must not silently default');
   if(document.querySelector('[data-crude-cost-field="cause"]').value!=='')throw Error('Revision cause must not silently default');
   if(!document.querySelector('[data-crude-costs="editor"] [data-user-time-now]'))throw Error('Effective instant must mount Use current time button (H1)');
   const claim=document.querySelector('[data-crude-cost-field="claimId"]');
   claim.value=${JSON.stringify(claimId)};claim.dispatchEvent(new Event('change',{bubbles:true}));
   if(document.querySelector('[data-crude-cost-field="documentKey"]').value!=='')throw Error('documentKey must stay blank on claim select (M2)');
   if(document.querySelector('[data-crude-cost-field="documentRevision"]').value!=='')throw Error('documentRevision must stay blank on claim select (M2)');
   if(document.querySelector('[data-crude-cost-field="lineKey"]').value!=='')throw Error('lineKey must stay blank on claim select (M2)');
   const priorText=document.querySelector('[data-crude-costs="prior-claim-doc"]').textContent;
   if(!priorText.includes('ACC-100'))throw Error('Prior claim document help text should display ACC-100');
   const cause=document.querySelector('[data-crude-cost-field="cause"]');
   cause.value='actualization';cause.dispatchEvent(new Event('change',{bubbles:true}));
   document.querySelector('[data-crude-cost-field="amount"]').value='120000';
   document.querySelector('[data-crude-cost-field="documentKey"]').value='INV-120';
   document.querySelector('[data-crude-cost-field="documentRevision"]').value='1';
   document.querySelector('[data-crude-cost-field="lineKey"]').value='1';
   document.querySelector('[data-crude-cost-field="documentDate"]').value='2021-01-14';
   document.querySelector('[data-crude-cost-field="reason"]').value='Final carrier invoice';
   document.querySelector('[data-crude-cost-field="evidence"]').value='Reviewed carrier invoice';
   // Verify DST repeated-hour 2-candidate offset <select> is mounted and selectable (H1)
   __ambiguousTime=true;
   document.querySelector('[data-crude-cost-field="effectiveAt"]').value='2021-11-07T01:30:00';
   document.querySelector('[data-crude-cost-field="effectiveAt"]').dispatchEvent(new Event('input',{bubbles:true}));
   document.querySelector('[data-crude-costs="editor"]').requestSubmit();
   await __act;
  })()`);
  const dstSelectInfo=await evaluate(`(()=>{const s=document.querySelector('[data-crude-costs="editor"] select[aria-label*="Repeated local time"]');return {mounted:!!s,visible:!!s&&!s.hidden,options:s?s.options.length:0};})()`);
  assert.deepEqual(dstSelectInfo,{mounted:true,visible:true,options:3},'Repeated local time offset select must be mounted and populated (H1)');

  await evaluate(`(async()=>{
   __ambiguousTime=false;
   document.querySelector('[data-crude-cost-field="effectiveAt"]').value='2021-01-15T09:00:00';
   document.querySelector('[data-crude-cost-field="effectiveAt"]').dispatchEvent(new Event('input',{bubbles:true}));
   document.querySelector('[data-crude-costs="editor"]').requestSubmit();
   await __act;
  })()`);
  const previewText=await evaluate('document.querySelector("[data-crude-costs=preview]").innerText');
  assert.match(previewText,/\+20000 USD/);
  assert.match(previewText,/\+8000 USD/);
  assert.match(previewText,/\+7000 USD/);
  assert.match(previewText,/\+5000 USD/);

  // Changing <select> via change event invalidates stale preview (H2)
  await evaluate(`(()=>{
   const c=document.querySelector('[data-crude-cost-field="cause"]');
   c.value='estimate_revision';c.dispatchEvent(new Event('change',{bubbles:true}));
  })()`);
  assert.equal(await evaluate("document.querySelector('[data-crude-costs=preview]').innerText.trim()"),'','Select change event must invalidate stale preview (H2)');
  await evaluate(`(async()=>{
   const c=document.querySelector('[data-crude-cost-field="cause"]');
   c.value='actualization';c.dispatchEvent(new Event('change',{bubbles:true}));
   document.querySelector('[data-crude-cost-field="documentDate"]').value='2021-01-14';
   document.querySelector('[data-crude-costs="editor"]').requestSubmit();
   await __act;
  })()`);

  // Changing timezone updates zone labels live and invalidates stale preview
  await evaluate("__zone='UTC';__panel.refresh();");
  assert.equal(await evaluate("document.querySelector('[data-user-time-zone]').textContent"),'UTC');
  assert.equal(await evaluate("document.querySelector('[data-crude-costs=preview]').innerText.trim()"),'','Timezone switch invalidates stale preview');

  // Fresh known rejection clears reviewed preview so stale Record button cannot be re-clicked (M4)
  await evaluate(`(async()=>{
   document.querySelector('[data-crude-costs="editor"]').requestSubmit();
   await __act;
   __rejectRecord=true;
   document.querySelector('[data-crude-costs="record"]').click();
   await __act;
  })()`);
  assert.equal(await evaluate("document.querySelector('[data-crude-costs=record]')"),null,'Known rejection must clear stale Record button (M4)');
  assert.match(await evaluate("document.querySelector('[data-crude-costs=message]').textContent"),/Synthetic known rejection/);

  // Re-preview and simulate dropped transport reply even with storage failure
  await evaluate(`(async()=>{
   document.querySelector('[data-crude-costs="editor"]').requestSubmit();
   await __act;
   __dropRecord=true;
   window.__origSetItem=Storage.prototype.setItem;
   Storage.prototype.setItem=function(k,v){if(k.startsWith('openetrm.crude.parcel.costs.request.'))throw new Error('Storage full');return __origSetItem.call(this,k,v);};
   document.querySelector('[data-crude-costs="record"]').click();
   await __act;
  })()`);
  assert.equal(await evaluate("!document.querySelector('[data-crude-costs=pending]').hidden"),true,'Dropped reply keeps recovery banner active');
  assert.equal(await evaluate('__panel.unconfirmed()'),true);
  await evaluate(`(async()=>{await __panel.load(${JSON.stringify(parcelId)});})()`);
  assert.equal(await evaluate("!document.querySelector('[data-crude-costs=pending]').hidden"),true,'Reload preserves uncertain command in memory even when storage failed');

  // Revoking ReadParcelCosts must NOT trap navigation via hidden unconfirmed() (M1)
  await evaluate(`__perms=new Set();__panel.sync();`);
  assert.equal(await evaluate('__panel.unconfirmed()'),false,'Revoked ReadParcelCosts must not report unconfirmed()');
  assert.equal(await evaluate('__panel.edited()'),false,'Revoked ReadParcelCosts must not report edited()');
  await evaluate(`__perms=new Set(['ReadParcelCosts','RecordParcelCosts','ApproveAccountingPolicy']);__panel.sync();`);
  assert.equal(await evaluate('__panel.unconfirmed()'),true,'Restored ReadParcelCosts resumes pending command state');

  // Historical cutoff mode must disable both status check and retry.
  await evaluate(`(async()=>{
   Storage.prototype.setItem=__origSetItem;
   __ctx={effectiveOn:'2021-01-14',knowledgeMode:'retained',retained:{contextId:'51000000-0000-4000-8000-000000000001',effectiveOn:'2021-01-14',knownAt:'2021-01-14T18:00:00Z'},convention:'facility_business_date_end_utc_v1'};
   __panel.sync();
  })()`);
  assert.equal(await evaluate("document.querySelector('[data-crude-costs=status]').disabled"),true,'Historical cutoff must disable pending status check');
  assert.equal(await evaluate("document.querySelector('[data-crude-costs=retry]').disabled"),true,'Historical cutoff must disable pending retry');
  await evaluate('__ctx=null;__panel.sync();');
  assert.equal(await evaluate("document.querySelector('[data-crude-costs=status]').disabled"),true,'An unapplied header must lock pending status');
  assert.equal(await evaluate("document.querySelector('[data-crude-costs=retry]').disabled"),true,'An unapplied header must lock retry');
  // A different working date must not change the original request context.
  await evaluate(`(async()=>{
   __ctx={effectiveOn:'2021-01-14',knowledgeMode:'current',retained:null,convention:'facility_business_date_end_utc_v1'};
   __panel.sync();
   document.querySelector('[data-crude-costs="status"]').click();
   await __act;
  })()`);
  const statusCall=await evaluate("__calls.filter(c=>c.path==='crude/parcels/cost-scope/status').at(-1)");
  assert.equal(statusCall.body.context.effectiveOn,'2021-01-15','Status recovery must query with the original request operating date, not a switched working date');
  assert.equal(statusCall.body.context.knowledgeMode,'current','Status recovery must query with the original working knowledge mode');
  assert.equal(await evaluate("document.querySelector('[data-crude-costs=dismiss]').disabled"),false,'Server absent status unlocks dismiss');
  await evaluate(`(async()=>{
   __ctx={effectiveOn:'2021-01-15',knowledgeMode:'current',retained:null,convention:'facility_business_date_end_utc_v1'};
   __panel.sync();
   document.querySelector('[data-crude-costs="retry"]').click();
   await __act;
  })()`);
  const recordCalls=await evaluate("__calls.filter(c=>c.path==='crude/parcels/cost-scope/record').map(c=>c.body.operationId)");
  assert.equal(recordCalls.length,3,'One rejected record + one dropped record + one retried record');
  assert.equal(recordCalls[1],recordCalls[2],'Retry preserves the exact original operationId');
  assert.equal(await evaluate("document.querySelector('[data-crude-costs=pending]').hidden"),true,'Confirmed retry clears pending banner');

  // 4. Open Statement #1, then switch to Historical cutoff where Statement #1 did not exist -> must not leak (H2)
  await evaluate(`(async()=>{
   document.querySelector('.tabulator-row[data-row-key="${stmt1Id}"]').click();
   await __act;
  })()`);
  assert.equal(await evaluate("!!document.querySelector('[data-crude-costs=retained-statement]')"),true,'Statement #1 opens in working view');
  await evaluate(`(async()=>{
   __hideStatementsInHistorical=true;
   __ctx={effectiveOn:'2021-01-15',knowledgeMode:'retained',retained:{contextId:'51000000-0000-4000-8000-000000000001',effectiveOn:'2021-01-15',knownAt:'2021-01-15T14:00:00Z'},convention:'facility_business_date_end_utc_v1'};
   await __panel.load(${JSON.stringify(parcelId)});
  })()`);
  assert.equal(await evaluate("document.querySelector('[data-crude-costs=actions]').hidden"),true,'Historical view hides write actions');
  assert.equal(await evaluate("document.querySelector('[data-crude-costs=retained-statement]')"),null,'Historical cutoff before statement retention must clear inspected statement (H2)');

  // 5. Adopt freight mounts Use-current-time buttons on effectiveAt, serviceFrom and serviceTo (H1)
  await evaluate(`(async()=>{
   __ctx={effectiveOn:'2021-01-15',knowledgeMode:'current',retained:null,convention:'facility_business_date_end_utc_v1'};
   __assess.input.freightCoverage='unselected';
   await __panel.load(${JSON.stringify(parcelId)});
   document.querySelector('[data-crude-cost-op="adopt_freight"]').click();
   const cov=document.querySelector('[data-crude-cost-field="coverage"]');
   cov.value='selected_claims';cov.dispatchEvent(new Event('change',{bubbles:true}));
  })()`);
  assert.equal(await evaluate("document.querySelectorAll('[data-crude-costs=editor] [data-user-time-now]').length"),3,'adopt_freight must mount Use current time buttons on effectiveAt, serviceFrom and serviceTo (H1)');

  // 6. Withdrawn accounting coverage closes ALL write actions including retain_statement (matching SQL 0532 crude_cost_policy) while keeping existing retained statements readable
  await evaluate(`(async()=>{
   __assess.input.withdrawalId='53000000-0000-4000-8000-000000000001';
   await __panel.load(${JSON.stringify(parcelId)},true);
  })()`);
  assert.equal(await evaluate("document.querySelector('[data-crude-costs=actions]').hidden"),true,'Withdrawn coverage must hide all parcel cost write buttons including retain_statement');
  assert.equal(await evaluate("document.querySelector('[data-crude-cost-op=retain_statement]')"),null,'Withdrawn coverage must not render retain_statement button');
  assert.match(await evaluate("document.querySelector('[data-crude-costs=withdrawn-coverage-note]').textContent"),/cannot .*retain a new statement/i);
  await evaluate(`(async()=>{
   document.querySelector('.tabulator-row[data-row-key="${stmt1Id}"]').click();
   await __act;
  })()`);
  assert.equal(await evaluate("!!document.querySelector('[data-crude-costs=retained-statement]')"),true,'Existing retained statements stay readable after coverage withdrawal');
 }
));
