import {
 auditDetails,
 isoAccountRoleLabel,
 isoBidStatusLabel,
 isoErcotSpTypeLabel,
 isoFtrAcquisitionKindLabel,
 isoFtrBillingPolicyLabel,
 isoFtrExcessKindLabel,
 isoFtrFundingAttributionLabel,
 isoFtrValuationPolicyLabel,
 isoPriceUnitBasisLabel,
 isoProvenanceLabel,
 isoRightTypeLabel,
} from './display-labels.js';
import {
 MAX_ISO_UPLOAD_BYTES,
 formatCurrencyAmount,
 formatDateRange,
 marketName,
 replaceChoices,
 rowsForMarket,
 type IsoTopologyResponse,
} from './iso-markets-model.js';
import {displayExactInstant,displayName,publicText} from './market-view.js';
import {zonedField} from './user-time.js';

export interface IsoBidBlockRow{
 id:string;
 bidOrdinal:number;
 bidCode:string;
 sourceNodeId:string;
 sourceNodeCode:string;
 sinkNodeId:string;
 sinkNodeCode:string;
 touClassId:string;
 touClassCode:string;
 touClassDisplayName?:string;
 rightKind:string;
 bidMw:string;
 bidPricePerMw:string;
 priceUnitBasis:string;
 estimatedCreditRequired:string;
}

export interface IsoBidReconciliationLine{
 bidId:string|null;
 bidCode:string|null;
 matchedAwardRowId:string|null;
 externalAwardId:string|null;
 sourceNodeCode:string;
 sinkNodeCode:string;
 touClassCode:string;
 touClassDisplayName?:string;
 rightKind:string;
 status:string;
 bidMw:string;
 clearedMw:string;
 rejectedMw:string;
 bidPricePerMw:string|null;
 clearingPricePerMw:string|null;
 clearingMarginPerMw:string|null;
}

export interface IsoBidPortfolioRow{
 id:string;
 isoMarketCode:string;
 isoAccountId:string;
 externalAccountId:string;
 accountDisplayName:string;
 bookId:string;
 bookName:string;
 auctionId:string;
 auctionCode:string;
 roundNumber:number;
 portfolioCode:string;
 revisionNumber:number;
 creditLimit:string|null;
 currencyCode:string;
 memo:string|null;
 bids:IsoBidBlockRow[];
 reconciliation:{
  totalBidMw:string;
  totalClearedMw:string;
  totalRejectedMw:string;
  totalUnmatchedAwardMw:string;
  totalEstimatedCredit:string;
  creditHeadroom:string|null;
  fullClearedCount:number;
  partialClearedCount:number;
  rejectedCount:number;
  unmatchedAwardCount:number;
  lines:IsoBidReconciliationLine[];
 };
}

export interface IsoArrConversionRow{
 id:string;
 convertedMw:string;
 linkedFtrTradeId:string;
 linkedFtrBindingId:string;
 linkedFtrTradeReference:string;
 convertedAtUtc:string;
 memo:string|null;
}

export interface IsoArrAllocationRow{
 arrTradeId:string;
 tradeReference:string;
 instrumentReference:string;
 bookId:string;
 bookName:string;
 isoMarketCode:string;
 isoMarketName:string;
 isoAccountId:string;
 externalAccountId:string;
 sourceNodeId:string;
 sourceNodeCode:string;
 sinkNodeId:string;
 sinkNodeCode:string;
 touClassId:string;
 touClassCode:string;
 touClassDisplayName:string;
 stageCode:string;
 linkedAuctionId:string;
 linkedAuctionCode:string;
 deliveryFrom:string;
 deliveryTo:string;
 currencyCode:string;
 allocatedMw:string;
 convertedMw:string;
 remainingCashArrMw:string;
 presentValue:string|null;
 eligibleHours:number|null;
 valuationError:string|null;
 conversions:IsoArrConversionRow[];
}

export interface IsoBillingDeterminantRow{
 id:string;
 isoMarketCode:string;
 determinantKind:string;
 sourceNodeId:string;
 sourceNodeCode:string;
 sinkNodeId:string;
 sinkNodeCode:string;
 sinkSettlementPointType:string|null;
 hourStartUtc:string;
 hourEndUtc:string;
 deratingAmountPerMw:string;
 hedgeValuePerMw:string;
 currencyCode:string;
 revisionNumber:number;
 provenanceKind:string;
 documentSha256:string;
}

type Api=<T>(path:string,body?:unknown)=>Promise<T>;

export interface IsoAccountRow{
 id:string;
 isoMarketCode:string;
 legalEntityId:string|null;
 legalEntityRevision:number|null;
 legalEntityName:string|null;
 externalAccountId:string;
 displayName:string;
 accountRole:string;
 effectiveFrom:string;
 effectiveTo:string|null;
}

export interface IsoAccountMappingRow{
 id:string;
 isoAccountId:string;
 externalAccountId:string;
 isoMarketCode:string;
 bookId:string;
 bookName:string;
 counterpartyId:string;
 counterpartyRevision:number;
 counterpartyName:string;
}

export interface IsoFtrCapabilities{
 canReadTrades:boolean;
 canSaveAccounts:boolean;
 canManageMappings:boolean;
 canStageAwards:boolean;
 canBookAwards:boolean;
 canRecordFundingFactors:boolean;
 canDetermineFunding:boolean;
 canRecordExcess:boolean;
 canRecordPayment:boolean;
}

export interface IsoFtrCatalogState{
 definitionRevisionId:string|null;
 referenceCatalogId:string;
 referenceRevisionId:string;
 accounts:IsoAccountRow[];
 mappings:IsoAccountMappingRow[];
 books:{id:string;name:string;portfolio:string}[];
 legalEntities:{id:string;revision:number;code:string;name:string}[];
 counterparties:{id:string;revision:number;code:string;name:string}[];
 capabilities?:IsoFtrCapabilities;
}

export interface IsoFtrAwardBatchRow{
 id:string;
 isoMarketCode:string;
 auctionId:string;
 auctionCode:string;
 roundNumber:number;
 provenanceKind:string;
 documentSha256:string;
 rowCount:number;
 publicationOrder:number;
}

export interface IsoFtrStagedAwardRow{
 id:string;
 batchId:string;
 isoMarketCode:string;
 isoAccountId:string;
 externalAccountId:string;
 accountDisplayName:string;
 auctionId:string;
 auctionCode:string;
 externalAwardId:string;
 sourceNodeCode:string;
 sinkNodeCode:string;
 touClassCode:string;
 touClassDisplayName?:string;
 deliveryFrom:string;
 deliveryTo:string;
 mwQuantity:string;
 clearingPrice:string;
 priceUnitBasis:string;
 billingSchedulePolicy:string;
 valuationPolicy:string;
 acquisitionKind:string;
 currencyCode:string;
 bookedTradeId:string|null;
 bookedTradeReference:string|null;
}

export interface IsoFtrAwardsState{
 batches:IsoFtrAwardBatchRow[];
 rows:IsoFtrStagedAwardRow[];
}

export interface IsoFtrFundingFactorRow{
 id:string;
 isoMarketCode:string;
 hourStartUtc:string;
 hourEndUtc:string;
 fundingNumerator:number;
 fundingDenominator:number;
 revisionNumber:number;
 provenanceKind:string;
 documentSha256:string;
}

export interface IsoFtrAccountHourDetRow{
 id:string;
 isLatestRevision?:boolean;
 isoAccountId:string;
 externalAccountId:string;
 isoMarketCode:string;
 hourStartUtc:string;
 hourEndUtc:string;
 fundingRatio:string;
 currencyCode:string;
 grossPositiveTargets:string;
 grossNegativeTargets:string;
 netTarget:string;
 fundedAmount:string;
 fundingShortfall:string;
 attributionPolicy:string|null;
}

export interface IsoFtrExcessAllocationRow{
 id:string;
 isLatestRevision?:boolean;
 isoAccountId:string;
 externalAccountId:string;
 isoMarketCode:string;
 periodFrom:string;
 periodTo:string;
 allocationKind:string;
 amount:string;
 currencyCode:string;
 revisionNumber:number;
 provenanceKind:string;
 documentSha256:string;
}

export interface IsoFtrFundingSummaryRow{
 isoAccountId:string;
 isoMarketCode:string;
 currencyCode:string;
 settledHoursCount:number;
 totalNetTargets:string;
 totalHourlyShortfalls:string;
 totalHourlyFunded:string;
 totalPeriodExcessAllocations:string;
 netPeriodFundedCash:string;
}

export interface IsoFtrFundingState{
 accounts:IsoAccountRow[];
 fundingFactors:IsoFtrFundingFactorRow[];
 accountHourDeterminations:IsoFtrAccountHourDetRow[];
 excessAllocations:IsoFtrExcessAllocationRow[];
 summaries:IsoFtrFundingSummaryRow[];
}

export interface IsoFtrOpsHost{
 api:Api;
 zone:()=>string;
 snapshotId:()=>string;
 isDisabled:()=>boolean;
 setBusy:(on:boolean)=>void;
 setMessage:(text:string)=>void;
 reload:()=>Promise<void>;
 redraw:()=>void;
 drawTable:(
  name:string,parent:HTMLElement,title:string,headers:string[],keys:string[],
  buildRows:(zone:string)=>string[][],rowKeys:string[],numeric:number[],
  open?:(index:number)=>boolean,hasZoneTimestamps?:boolean
 )=>void;
}

const SHA256_RE=/^[0-9a-f]{64}$/;

function el<K extends keyof HTMLElementTagNameMap>(tag:K,text?:string,className?:string):HTMLElementTagNameMap[K]{
 const n=document.createElement(tag);
 if(text!==undefined)n.textContent=text;
 if(className)n.className=className;
 return n;
}

function wrap(label:string,control:HTMLElement){
 const x=el('label',label);x.append(control);return x;
}

function newReqId():string{
 return typeof crypto!=='undefined'&&typeof crypto.randomUUID==='function'
  ?crypto.randomUUID()
  :'00000000-0000-4000-8000-'+String(Date.now()).padStart(12,'0').slice(-12);
}

function createPending(){
 let sig='';let reqId:string|null=null;
 return {
  forPayload(payload:unknown):string{
   const next=JSON.stringify(payload);
   if(reqId&&sig===next)return reqId;
   sig=next;reqId=newReqId();return reqId;
  },
  clear(){sig='';reqId=null;},
 };
}

function errText(e:unknown):string{
 const raw=e instanceof Error?e.message:String(e);
 return publicText(raw)||'The ISO FTR/CRR operation could not be completed.';
}

async function computeFileSha256Hex(file:File):Promise<string>{
 const buf=await file.arrayBuffer();
 const digest=await crypto.subtle.digest('SHA-256',buf);
 return [...new Uint8Array(digest)].map(b=>b.toString(16).padStart(2,'0')).join('');
}

function capabilitiesOf(cat:IsoFtrCatalogState):IsoFtrCapabilities{
 return cat.capabilities??{
  canReadTrades:false,canSaveAccounts:false,canManageMappings:false,
  canStageAwards:false,canBookAwards:false,canRecordFundingFactors:false,
  canDetermineFunding:false,canRecordExcess:false,canRecordPayment:false,
 };
}

export function createIsoFtrOpsTabs(host:IsoFtrOpsHost){
 let catalog:IsoFtrCatalogState|null=null;
 let awards:IsoFtrAwardsState|null=null;
 let funding:IsoFtrFundingState|null=null;
 let bidPortfolios:IsoBidPortfolioRow[]=[];
 let arrAllocations:IsoArrAllocationRow[]=[];
 let determinants:IsoBillingDeterminantRow[]=[];
 let selectedBidPortfolioId:string|null=null;
 let selectedArrTradeId:string|null=null;
 let accessError:string|null=null;
 const selectedStagedIds=new Set<string>();

 const pendingAcct=createPending();
 const pendingMap=createPending();
 const pendingImport=createPending();
 const pendingBook=createPending();
 const pendingFactor=createPending();
 const pendingDet=createPending();
 const pendingExcess=createPending();
 const pendingBidSave=createPending();
 const pendingArrAlloc=createPending();
 const pendingArrConv=createPending();
 const pendingBillDet=createPending();

 async function loadAll(){
  accessError=null;
  const sid=host.snapshotId();
  const q=sid?`?snapshotId=${encodeURIComponent(sid)}`:'';
  try{
   const cat=await host.api<IsoFtrCatalogState>(`iso/ftr/catalog${q}`);
   catalog=cat;
   const caps=capabilitiesOf(cat);
   if(caps.canReadTrades){
    const [awd,fnd,bidsRes,arrsRes,detsRes]=await Promise.all([
     host.api<IsoFtrAwardsState>(`iso/ftr/awards${q}`),
     host.api<IsoFtrFundingState>(`iso/ftr/funding${q}`),
     host.api<{portfolios:IsoBidPortfolioRow[]}>(`iso/ftr/bids${q}`),
     host.api<{allocations:IsoArrAllocationRow[]}>(`iso/ftr/arrs${q}`),
     host.api<{determinants:IsoBillingDeterminantRow[]}>(`iso/ftr/options/determinants${q}`),
    ]);
    awards=awd;funding=fnd;
    bidPortfolios=bidsRes.portfolios??[];
    arrAllocations=arrsRes.allocations??[];
    determinants=detsRes.determinants??[];
    if(selectedBidPortfolioId&&!bidPortfolios.some(p=>p.id===selectedBidPortfolioId))selectedBidPortfolioId=null;
    if(!selectedBidPortfolioId&&bidPortfolios.length)selectedBidPortfolioId=bidPortfolios[0].id;
    if(selectedArrTradeId&&!arrAllocations.some(a=>a.arrTradeId===selectedArrTradeId))selectedArrTradeId=null;
    if(!selectedArrTradeId&&arrAllocations.length)selectedArrTradeId=arrAllocations[0].arrTradeId;
    const openIds=new Set(awd.rows.filter(r=>!r.bookedTradeId).map(r=>r.id));
    for(const id of [...selectedStagedIds])if(!openIds.has(id))selectedStagedIds.delete(id);
   }else{
    awards=null;funding=null;bidPortfolios=[];arrAllocations=[];determinants=[];
    selectedBidPortfolioId=null;selectedArrTradeId=null;selectedStagedIds.clear();
   }
  }catch(e){
   catalog=null;awards=null;funding=null;bidPortfolios=[];arrAllocations=[];determinants=[];
   accessError=errText(e);
  }
 }

 function renderAwardsTab(body:HTMLElement,topology:IsoTopologyResponse){
  if(accessError){
   body.append(el('p',accessError,'exchange-intake-empty'));
   return;
  }
  if(!catalog){
   body.append(el('p','Loading ISO participant accounts and award intake…','exchange-intake-empty'));
   return;
  }
  const caps=capabilitiesOf(catalog);

  // 1. ISO Participant Accounts
  if(catalog.accounts.length){
   const accts=catalog.accounts;
   const showLe=caps.canReadTrades;
   host.drawTable(
    'ftr-accounts',body,'ISO participant accounts',
    showLe
     ?['ISO market','Account ID','Display name','Role','Legal entity','Effective window']
     :['ISO market','Account ID','Display name','Role','Effective window'],
    showLe?['iso','ext','name','role','le','window']:['iso','ext','name','role','window'],
    ()=>accts.map(a=>showLe
     ?[
      marketName(topology.markets,a.isoMarketCode),
      a.externalAccountId,
      a.displayName,
      isoAccountRoleLabel(a.accountRole),
      a.legalEntityName?displayName(a.legalEntityName):'—',
      formatDateRange(a.effectiveFrom,a.effectiveTo),
     ]
     :[
      marketName(topology.markets,a.isoMarketCode),
      a.externalAccountId,
      a.displayName,
      isoAccountRoleLabel(a.accountRole),
      formatDateRange(a.effectiveFrom,a.effectiveTo),
     ]),
    accts.map(a=>a.id),[],
   );
  }else{
   body.append(el('p','No ISO participant accounts have been registered in this context yet.','exchange-intake-empty'));
  }

  if(caps.canSaveAccounts&&topology.markets.length&&catalog.legalEntities.length){
   const f=el('form',undefined,'exchange-intake-form');f.noValidate=true;
   f.append(el('h4','Register ISO participant account'));
   const box=el('div',undefined,'exchange-intake-fields');
   const isoSel=el('select');for(const m of topology.markets)isoSel.append(new Option(m.name,m.code));
   const leSel=el('select');for(const le of catalog.legalEntities)leSel.append(new Option(`${le.name} (${le.code})`,le.id));
   const extIn=el('input');extIn.required=true;extIn.placeholder='e.g. PJM-FTR-001';
   const nameIn=el('input');nameIn.required=true;nameIn.placeholder='Account display name';
   const roleSel=el('select');
   for(const r of ['ftr_participant','virtual_trader','generator','lse','qse','scheduling_coordinator'])
    roleSel.append(new Option(isoAccountRoleLabel(r),r));
   const fromIn=el('input');fromIn.type='date';fromIn.required=true;
   const toIn=el('input');toIn.type='date';
   box.append(
    wrap('ISO market',isoSel),wrap('Legal entity',leSel),wrap('External account ID',extIn),
    wrap('Display name',nameIn),wrap('Account role',roleSel),
    wrap('Effective start',fromIn),wrap('Effective end (optional)',toIn),
   );
   const btn=el('button','Save ISO account','primary');btn.type='submit';
   const act=el('div',undefined,'exchange-intake-action-box');act.append(btn);
   f.append(box,act);
   f.onsubmit=async ev=>{
    ev.preventDefault();if(host.isDisabled())return;
    const le=catalog!.legalEntities.find(x=>x.id===leSel.value);
    if(!le||!extIn.value.trim()||!nameIn.value.trim()||!fromIn.value){
     host.setMessage('Enter external account ID, display name, legal entity, and effective start date.');return;
    }
    host.setBusy(true);host.setMessage('');
    try{
     const payload={
      isoReferenceCatalogId:catalog!.referenceCatalogId,
      isoReferenceRevisionId:catalog!.referenceRevisionId,
      isoMarketCode:isoSel.value,
      legalEntityId:le.id,legalEntityRevision:le.revision,
      externalAccountId:extIn.value.trim(),displayName:nameIn.value.trim(),
      accountRole:roleSel.value,effectiveFrom:fromIn.value,effectiveTo:toIn.value||null,
     };
     const requestId=pendingAcct.forPayload(payload);
     await host.api('iso/ftr/accounts/save',{requestId,...payload});
     pendingAcct.clear();
     host.setMessage('ISO participant account saved.');
     await host.reload();
    }catch(e){host.setMessage(errText(e));}finally{host.setBusy(false);}
   };
   body.append(f);
  }

  // 2. Account-to-Book Mappings (trade-read authority)
  if(caps.canReadTrades&&catalog.mappings.length){
   const maps=catalog.mappings;
   host.drawTable(
    'ftr-mappings',body,'Account-to-book booking mappings',
    ['ISO market','ISO account','Book','Counterparty'],
    ['iso','acct','book','cp'],
    ()=>maps.map(m=>[
     marketName(topology.markets,m.isoMarketCode),
     m.externalAccountId,
     displayName(m.bookName),
     displayName(m.counterpartyName),
    ]),
    maps.map(m=>m.id),[],
   );
  }

  if(caps.canManageMappings&&catalog.accounts.length&&catalog.books.length&&catalog.counterparties.length){
   const mf=el('form',undefined,'exchange-intake-form');mf.noValidate=true;
   mf.append(el('h4','Map ISO account to booking book'));
   const box=el('div',undefined,'exchange-intake-fields');
   const acctSel=el('select');
   for(const a of catalog.accounts)acctSel.append(new Option(`${marketName(topology.markets,a.isoMarketCode)} · ${a.externalAccountId} (${a.displayName})`,a.id));
   const bookSel=el('select');
   for(const b of catalog.books)bookSel.append(new Option(`${displayName(b.portfolio)} · ${displayName(b.name)}`,b.id));
   const cpSel=el('select');
   for(const c of catalog.counterparties)cpSel.append(new Option(`${c.name} (${c.code})`,c.id));
   box.append(wrap('ISO participant account',acctSel),wrap('Target book',bookSel),wrap('ISO clearing counterparty',cpSel));
   const btn=el('button','Save account mapping','primary');btn.type='submit';
   const act=el('div',undefined,'exchange-intake-action-box');act.append(btn);
   mf.append(box,act);
   mf.onsubmit=async ev=>{
    ev.preventDefault();if(host.isDisabled())return;
    const cp=catalog!.counterparties.find(x=>x.id===cpSel.value);
    if(!cp){host.setMessage('Select a valid counterparty.');return;}
    host.setBusy(true);host.setMessage('');
    try{
     const payload={
      isoAccountId:acctSel.value,bookId:bookSel.value,
      counterpartyId:cp.id,counterpartyRevision:cp.revision,
     };
     const requestId=pendingMap.forPayload(payload);
     await host.api('iso/ftr/account-mappings/save',{requestId,...payload});
     pendingMap.clear();
     host.setMessage('Account-to-book mapping saved.');
     await host.reload();
    }catch(e){host.setMessage(errText(e));}finally{host.setBusy(false);}
   };
   body.append(mf);
  }

  // 3. Stage Bulk Auction Awards (1 MB CSV/JSON)
  const clearedAuctions=topology.auctions.filter(a=>a.status==='cleared'||a.status==='finalized');
  if(caps.canStageAwards&&clearedAuctions.length){
   const imp=el('form',undefined,'exchange-intake-form');imp.noValidate=true;
   imp.append(el('h4','Stage ISO auction award file (CSV or JSON, up to 1 MB)'));
   const box=el('div',undefined,'exchange-intake-fields');
   const aucSel=el('select');
   for(const a of clearedAuctions)
    aucSel.append(new Option(`${marketName(topology.markets,a.isoMarketCode)} · ${a.auctionCode} (R${a.roundNumber})`,a.id));
   const nmSel=el('select');
   const fillAwardModels=()=>{
    const iso=clearedAuctions.find(a=>a.id===aucSel.value)?.isoMarketCode??'';
    replaceChoices(nmSel,
     rowsForMarket(topology.networkModels,iso).map(nm=>[`${nm.modelCode} (${formatDateRange(nm.effectiveFrom,nm.effectiveTo)})`,nm.id] as const),
     'All models (unique node codes)',['All models (unique node codes)','']);
    nmSel.disabled=false; // "All models" stays a valid choice when the market has none.
   };
   fillAwardModels();
   aucSel.onchange=fillAwardModels;
   const fmtSel=el('select');fmtSel.append(new Option('CSV','csv'),new Option('JSON','json'));
   const provSel=el('select');
   for(const p of ['OperatorRetainedFile','OfficialIsoApi','SyntheticFixture'])provSel.append(new Option(isoProvenanceLabel(p),p));
   const fileIn=el('input');fileIn.type='file';fileIn.accept='.csv,.json,text/csv,application/json';
   const txt=el('textarea');txt.rows=4;txt.placeholder='Paste 14-column award CSV or JSON rows, or upload a local file above.';
   fileIn.onchange=async()=>{
    const f=fileIn.files?.[0];if(!f)return;
    if(f.size>MAX_ISO_UPLOAD_BYTES){
     fileIn.value='';host.setMessage('Selected file exceeds the 1 MB (1,048,576 byte) upload limit.');return;
    }
    txt.value=await f.text();
   };
   box.append(wrap('Cleared auction',aucSel),wrap('Network model (optional)',nmSel),wrap('Format',fmtSel),wrap('Provenance',provSel),wrap('Upload file',fileIn));
   const btn=el('button','Stage award batch','primary');btn.type='submit';
   const act=el('div',undefined,'exchange-intake-action-box');act.append(btn);
   imp.append(box,wrap('Award file contents',txt),act);
   imp.onsubmit=async ev=>{
    ev.preventDefault();if(host.isDisabled())return;
    const auc=clearedAuctions.find(a=>a.id===aucSel.value);
    if(!auc||!txt.value.trim()){host.setMessage('Choose a cleared auction and supply award rows.');return;}
    if(new TextEncoder().encode(txt.value).length>MAX_ISO_UPLOAD_BYTES){
     host.setMessage('Award payload exceeds the 1 MB (1,048,576 byte) upload limit.');return;
    }
    host.setBusy(true);host.setMessage('');
    try{
     const payload={
      isoMarketCode:auc.isoMarketCode,auctionId:auc.id,
      networkModelId:nmSel.value||null,provenanceKind:provSel.value,
      format:fmtSel.value,contentText:txt.value,documentSha256:null,
     };
     const requestId=pendingImport.forPayload(payload);
     const res=await host.api<{insertedRows:number;duplicateRows:number;replayed?:boolean}>('iso/ftr/awards/import',{requestId,...payload});
     pendingImport.clear();
     const total=res.insertedRows+res.duplicateRows;
     host.setMessage(`Staged ${total} award rows (${res.insertedRows} new, ${res.duplicateRows} unchanged${res.replayed?', already recorded':''}).`);
     await host.reload();
    }catch(e){host.setMessage(errText(e));}finally{host.setBusy(false);}
   };
   body.append(imp);
  }

  // 4. Staged Award Rows Table & Reviewed Atomic Booking
  if(!caps.canReadTrades){
   body.append(el('p','Viewing staged award bookings and trade references requires trade-read authority.','exchange-intake-empty'));
   return;
  }
  if(awards&&awards.rows.length){
   const rowsRef=awards.rows;
   host.drawTable(
    'ftr-staged-awards',body,`Staged auction awards (${rowsRef.length} total)`,
    ['Select','Award ID','ISO','Account','Path','TOU','Window','MW','Clearing price','Unit basis','Valuation','Status'],
    ['sel','award','iso','acct','path','tou','win','mw','price','basis','val','status'],
    ()=>rowsRef.map(r=>[
     r.bookedTradeId?'Booked':selectedStagedIds.has(r.id)?'Selected':'Unselected',
     r.externalAwardId,
     marketName(topology.markets,r.isoMarketCode),
     r.externalAccountId,
     `${r.sourceNodeCode} → ${r.sinkNodeCode}`,
     r.touClassDisplayName??r.touClassCode,
     formatDateRange(r.deliveryFrom,r.deliveryTo),
     r.mwQuantity,
     formatCurrencyAmount(r.clearingPrice,r.currencyCode),
     isoPriceUnitBasisLabel(r.priceUnitBasis),
     isoFtrValuationPolicyLabel(r.valuationPolicy),
     r.bookedTradeReference??'Staged',
    ]),
    rowsRef.map(r=>r.id),[7,8],
    idx=>{
     const picked=rowsRef[idx];
     if(!picked||picked.bookedTradeId)return false;
     if(selectedStagedIds.has(picked.id))selectedStagedIds.delete(picked.id);
     else selectedStagedIds.add(picked.id);
     host.redraw();
     return true;
    },
   );

   const unbooked=rowsRef.filter(r=>!r.bookedTradeId);
   if(caps.canBookAwards&&unbooked.length&&catalog.mappings.length){
    const bf=el('form',undefined,'exchange-intake-form');bf.noValidate=true;
    bf.append(el('h4',`Book reviewed staged awards (${selectedStagedIds.size} selected)`));
    const box=el('div',undefined,'exchange-intake-fields');
    const mapSel=el('select');
    for(const m of catalog.mappings)
     mapSel.append(new Option(`${marketName(topology.markets,m.isoMarketCode)} · ${m.externalAccountId} → ${displayName(m.bookName)}`,m.id));
    const ruleSel=el('select');
    const refillRule=()=>{
     const mapping=catalog!.mappings.find(m=>m.id===mapSel.value);
     ruleSel.replaceChildren(new Option('Due interval actuals','interval_actual_due_v1'));
     if(mapping?.isoMarketCode==='pjm')ruleSel.append(new Option('PJM day-ahead normal release replay','pjm_da_normal_release_replay_v1'));
    };
    refillRule();
    mapSel.onchange=refillRule;
    const tdIn=el('input');tdIn.type='date';tdIn.required=true;
    const upIn=el('input');const upLbl=wrap('Upfront payment time (required for upfront billing)',upIn);
    const upCtrl=zonedField(upIn,host.zone,host.api,{allowNow:true});
    const lagIn=el('input');lagIn.type='number';lagIn.min='0';lagIn.max='90';lagIn.placeholder='0–90 days';
    box.append(wrap('Account-to-book mapping',mapSel),wrap('Actual LMP release rule',ruleSel),wrap('Trade date',tdIn),upLbl,wrap('Payment lag days (0–90)',lagIn));
    const selAll=el('button','Select all unbooked for mapping','secondary');selAll.type='button';
    selAll.onclick=()=>{
     const mapping=catalog!.mappings.find(m=>m.id===mapSel.value);
     if(!mapping)return;
     selectedStagedIds.clear();
     for(const r of unbooked)if(r.isoAccountId===mapping.isoAccountId)selectedStagedIds.add(r.id);
     host.redraw();
    };
    const bookBtn=el('button','Book selected staged awards','primary');bookBtn.type='submit';
    const act=el('div',undefined,'exchange-intake-action-box');act.append(selAll,bookBtn);
    bf.append(box,act);
    bf.onsubmit=async ev=>{
     ev.preventDefault();if(host.isDisabled())return;
     if(!selectedStagedIds.size){host.setMessage('Select one or more unbooked staged award rows first.');return;}
     if(!tdIn.value){host.setMessage('Enter an explicit trade date.');return;}
     if(!catalog!.definitionRevisionId){host.setMessage('No sealed market-data definition revision is available for this reference revision.');return;}
     host.setBusy(true);host.setMessage('');
     try{
      const upfrontPaymentAtUtc=upIn.value.trim()?await upCtrl.instant():null;
      const payload={
       snapshotId:host.snapshotId()||null,
       accountMappingId:mapSel.value,
       definitionRevisionId:catalog!.definitionRevisionId,
       tradeDate:tdIn.value,
       stagedRowIds:[...selectedStagedIds],
       actualRuleVersion:ruleSel.value,
       upfrontPaymentAtUtc,
       paymentLagDays:lagIn.value.trim()?Number(lagIn.value):null,
       periods:null,
       memo:'Booked from reviewed staged ISO auction awards',
      };
      const requestId=pendingBook.forPayload(payload);
      const res=await host.api<{bookedCount:number}>('iso/ftr/awards/book',{requestId,...payload});
      pendingBook.clear();
      selectedStagedIds.clear();
      host.setMessage(`Booked ${res.bookedCount} ISO FTR/CRR obligations atomically.`);
      await host.reload();
     }catch(e){host.setMessage(errText(e));}finally{host.setBusy(false);}
    };
    body.append(bf);
   }
  }else{
   body.append(el('p','No auction award rows have been staged yet.','exchange-intake-empty'));
  }

  if(awards&&awards.batches.length){
   const b=awards.batches[0];
   body.append(auditDetails('Audit & technical details (latest award intake batch)',[
    ['Batch ID',b.id],
    ['Auction',`${b.auctionCode} (Round ${b.roundNumber})`],
    ['Provenance',isoProvenanceLabel(b.provenanceKind)],
    ['Document SHA-256',b.documentSha256],
    ['Rows staged',String(b.rowCount)],
   ]));
  }
 }

 function renderFundingTab(body:HTMLElement,topology:IsoTopologyResponse){
  if(accessError){
   body.append(el('p',accessError,'exchange-intake-empty'));
   return;
  }
  if(!catalog){
   body.append(el('p','Loading ISO participant account funding and excess allocations…','exchange-intake-empty'));
   return;
  }
  const caps=capabilitiesOf(catalog);

  // 1-4: Funding read tables (trade-read authority)
  if(caps.canReadTrades&&funding){
   if(funding.summaries.length){
    const sums=funding.summaries;
    const acctMap=new Map(funding.accounts.map(a=>[a.id,`${a.externalAccountId} · ${a.displayName}`]));
    host.drawTable(
     'ftr-funding-summaries',body,'Participant account funding summary',
     ['ISO market','ISO account','Settled hours','Total net targets','Hourly shortfalls','Hourly funded','Period excess','Net funded cash'],
     ['iso','acct','hrs','target','shortfall','funded','excess','net'],
     ()=>sums.map(s=>[
      marketName(topology.markets,s.isoMarketCode),
      acctMap.get(s.isoAccountId)??s.isoAccountId,
      String(s.settledHoursCount),
      formatCurrencyAmount(s.totalNetTargets,s.currencyCode),
      formatCurrencyAmount(s.totalHourlyShortfalls,s.currencyCode),
      formatCurrencyAmount(s.totalHourlyFunded,s.currencyCode),
      formatCurrencyAmount(s.totalPeriodExcessAllocations,s.currencyCode),
      formatCurrencyAmount(s.netPeriodFundedCash,s.currencyCode),
     ]),
     sums.map(s=>`${s.isoAccountId}:${s.currencyCode}`),[2,3,4,5,6,7],
    );
   }

   if(funding.accountHourDeterminations.length){
    const dets=funding.accountHourDeterminations;
    host.drawTable(
     'ftr-account-hour-dets',body,'Participant-hour netted funding determinations',
     ['ISO','Account','Operating hour','Gross positive','Gross negative','Net target','Funding ratio','Funded amount','Shortfall','Attribution','Revision status'],
     ['iso','acct','hr','pos','neg','net','ratio','funded','shortfall','attr','revstat'],
     z=>dets.map(d=>[
      marketName(topology.markets,d.isoMarketCode),
      d.externalAccountId,
      displayExactInstant(d.hourStartUtc,z),
      formatCurrencyAmount(d.grossPositiveTargets,d.currencyCode),
      formatCurrencyAmount(d.grossNegativeTargets,d.currencyCode),
      formatCurrencyAmount(d.netTarget,d.currencyCode),
      d.fundingRatio,
      formatCurrencyAmount(d.fundedAmount,d.currencyCode),
      formatCurrencyAmount(d.fundingShortfall,d.currencyCode),
      d.attributionPolicy?isoFtrFundingAttributionLabel(d.attributionPolicy):'Account-level only',
      d.isLatestRevision===false?'Superseded':'Latest',
     ]),
     dets.map(d=>d.id),[3,4,5,7,8],undefined,true,
    );
   }else{
    body.append(el('p','No participant-hour funding determinations have been recorded yet.','exchange-intake-empty'));
   }

   if(funding.excessAllocations.length){
    const ex=funding.excessAllocations;
    host.drawTable(
     'ftr-excess-allocations',body,'Period excess congestion allocations (separate from hourly funding)',
     ['ISO','Account','Period','Allocation kind','Amount','Revision','Revision status','Provenance'],
     ['iso','acct','period','kind','amt','rev','revstat','prov'],
     ()=>ex.map(e=>[
      marketName(topology.markets,e.isoMarketCode),
      e.externalAccountId,
      formatDateRange(e.periodFrom,e.periodTo),
      isoFtrExcessKindLabel(e.allocationKind),
      formatCurrencyAmount(e.amount,e.currencyCode),
      String(e.revisionNumber),
      e.isLatestRevision===false?'Superseded':'Latest',
      isoProvenanceLabel(e.provenanceKind),
     ]),
     ex.map(e=>e.id),[4,5],
    );
   }

   if(funding.fundingFactors.length){
    const facs=funding.fundingFactors;
    host.drawTable(
     'ftr-funding-factors',body,'Hourly ISO funding factors',
     ['ISO market','Hour start','Hour end','Funding ratio','Revision','Provenance'],
     ['iso','start','end','ratio','rev','prov'],
     z=>facs.map(f=>[
      marketName(topology.markets,f.isoMarketCode),
      displayExactInstant(f.hourStartUtc,z),
      displayExactInstant(f.hourEndUtc,z),
      `${f.fundingNumerator}/${f.fundingDenominator}`,
      String(f.revisionNumber),
      isoProvenanceLabel(f.provenanceKind),
     ]),
     facs.map(f=>f.id),[4],undefined,true,
    );
   }
  }else if(!caps.canReadTrades){
   body.append(el('p','Viewing participant-account funding determinations requires trade-read authority.','exchange-intake-empty'));
  }

  // 5. Record Hourly Funding Factor Form (ImportObservations)
  if(caps.canRecordFundingFactors&&topology.markets.length){
   const ff=el('form',undefined,'exchange-intake-form');ff.noValidate=true;
   ff.append(el('h4','Record hourly ISO funding factor'));
   const box=el('div',undefined,'exchange-intake-fields');
   const isoSel=el('select');for(const m of topology.markets)isoSel.append(new Option(m.name,m.code));
   const startIn=el('input');const startLbl=wrap('Operating hour start',startIn);
   const startCtrl=zonedField(startIn,host.zone,host.api,{allowNow:true});
   const endIn=el('input');const endLbl=wrap('Operating hour end',endIn);
   const endCtrl=zonedField(endIn,host.zone,host.api,{allowNow:true});
   const numIn=el('input');numIn.type='number';numIn.min='0';numIn.required=true;numIn.placeholder='e.g. 85';
   const denIn=el('input');denIn.type='number';denIn.min='1';denIn.required=true;denIn.placeholder='e.g. 100';
   const revIn=el('input');revIn.type='number';revIn.min='1';revIn.value='1';revIn.required=true;
   const provSel=el('select');
   for(const p of ['OperatorRetainedFile','OfficialIsoApi','SyntheticFixture'])provSel.append(new Option(isoProvenanceLabel(p),p));
   const shaIn=el('input');shaIn.required=true;shaIn.placeholder='64-char hex SHA-256 or upload file below';
   const evFile=el('input');evFile.type='file';
   evFile.onchange=async()=>{
    const f=evFile.files?.[0];if(!f)return;
    shaIn.value=await computeFileSha256Hex(f);
   };
   box.append(
    wrap('ISO market',isoSel),startLbl,endLbl,
    wrap('Funding numerator',numIn),wrap('Funding denominator',denIn),
    wrap('Provider revision',revIn),wrap('Provenance',provSel),
    wrap('Source document SHA-256',shaIn),wrap('Hash retained evidence file (optional)',evFile),
   );
   const btn=el('button','Record funding factor','primary');btn.type='submit';
   const act=el('div',undefined,'exchange-intake-action-box');act.append(btn);
   ff.append(box,act);
   ff.onsubmit=async ev=>{
    ev.preventDefault();if(host.isDisabled())return;
    const sha=shaIn.value.trim().toLowerCase();
    if(!SHA256_RE.test(sha)){
     host.setMessage('Supply a 64-character lowercase SHA-256 digest of the retained ISO evidence file.');return;
    }
    host.setBusy(true);host.setMessage('');
    try{
     const hStart=await startCtrl.instant();
     const hEnd=await endCtrl.instant();
     const factorRow={
      hourStartUtc:hStart,hourEndUtc:hEnd,
      fundingNumerator:Number(numIn.value),fundingDenominator:Number(denIn.value),
      revisionNumber:Number(revIn.value),
     };
     const payload={
      isoReferenceCatalogId:topology.referenceCatalogId,
      isoReferenceRevisionId:topology.referenceRevisionId,
      isoMarketCode:isoSel.value,provenanceKind:provSel.value,documentSha256:sha,
      factors:[factorRow],
     };
     const requestId=pendingFactor.forPayload(payload);
     await host.api('iso/ftr/funding-factors/record',{requestId,...payload});
     pendingFactor.clear();
     host.setMessage('Hourly ISO funding factor recorded.');
     await host.reload();
    }catch(e){host.setMessage(errText(e));}finally{host.setBusy(false);}
   };
   body.append(ff);
  }

  // 6. Determine Participant-Account Operating-Hour Funding Form (AmendTrade)
  if(caps.canDetermineFunding&&funding&&funding.accounts.length){
   const df=el('form',undefined,'exchange-intake-form');df.noValidate=true;
   df.append(el('h4','Determine participant-account operating-hour funding'));
   const box=el('div',undefined,'exchange-intake-fields');
   const acctSel=el('select');
   for(const a of funding.accounts)acctSel.append(new Option(`${marketName(topology.markets,a.isoMarketCode)} · ${a.externalAccountId} (${a.displayName})`,a.id));
   const hrIn=el('input');const hrLbl=wrap('Operating hour start',hrIn);
   const hrCtrl=zonedField(hrIn,host.zone,host.api,{allowNow:true});
   const attrSel=el('select');
   attrSel.append(new Option('Account-level only (no per-trade shortfall attribution)',''));
   attrSel.append(new Option(isoFtrFundingAttributionLabel('pro_rata_positive_targets_v1'),'pro_rata_positive_targets_v1'));
   box.append(wrap('ISO participant account',acctSel),hrLbl,wrap('Shortfall attribution policy',attrSel));
   const btn=el('button','Determine account-hour funding','primary');btn.type='submit';
   const act=el('div',undefined,'exchange-intake-action-box');act.append(btn);
   df.append(box,act);
   df.onsubmit=async ev=>{
    ev.preventDefault();if(host.isDisabled())return;
    host.setBusy(true);host.setMessage('');
    try{
     const hrUtc=await hrCtrl.instant();
     const payload={
      isoAccountId:acctSel.value,
      hourStartUtc:hrUtc,
      attributionPolicy:attrSel.value||null,
     };
     const requestId=pendingDet.forPayload(payload);
     const res=await host.api<{netTarget:string;fundedAmount:string;fundingShortfall:string}>('iso/ftr/funding/determine',{requestId,...payload});
     pendingDet.clear();
     host.setMessage(`Account-hour determined: net target ${res.netTarget}, funded ${res.fundedAmount}, shortfall ${res.fundingShortfall}.`);
     await host.reload();
    }catch(e){host.setMessage(errText(e));}finally{host.setBusy(false);}
   };
   body.append(df);
  }

  // 7. Record Separate Period Excess Allocation Form (AmendTrade)
  if(caps.canRecordExcess&&funding&&funding.accounts.length){
   const ef=el('form',undefined,'exchange-intake-form');ef.noValidate=true;
   ef.append(el('h4','Record period excess congestion allocation'));
   const ebox=el('div',undefined,'exchange-intake-fields');
   const eAcct=el('select');
   for(const a of funding.accounts)eAcct.append(new Option(`${marketName(topology.markets,a.isoMarketCode)} · ${a.externalAccountId}`,a.id));
   const pFrom=el('input');pFrom.type='date';pFrom.required=true;
   const pTo=el('input');pTo.type='date';pTo.required=true;
   const kSel=el('select');
   for(const k of ['monthly_excess_allocation','annual_surplus_true_up','crr_balancing_account_distribution'])
    kSel.append(new Option(isoFtrExcessKindLabel(k),k));
   const amtIn=el('input');amtIn.inputMode='decimal';amtIn.required=true;amtIn.placeholder='e.g. 420.50';
   const ccySel=el('select');
   const syncExcessCcy=()=>{
    const a=funding!.accounts.find(x=>x.id===eAcct.value);
    const mkt=a?topology.markets.find(m=>m.code===a.isoMarketCode):undefined;
    ccySel.replaceChildren();
    if(mkt)ccySel.append(new Option(mkt.currencyCode.toUpperCase(),mkt.currencyCode));
    else ccySel.append(new Option('Choose account first…',''));
   };
   syncExcessCcy();
   eAcct.onchange=syncExcessCcy;
   const eRev=el('input');eRev.type='number';eRev.min='1';eRev.value='1';
   const eProv=el('select');
   for(const p of ['OperatorRetainedFile','OfficialIsoApi','SyntheticFixture'])eProv.append(new Option(isoProvenanceLabel(p),p));
   const eShaIn=el('input');eShaIn.required=true;eShaIn.placeholder='64-char hex SHA-256 or upload file below';
   const eEvFile=el('input');eEvFile.type='file';
   eEvFile.onchange=async()=>{
    const f=eEvFile.files?.[0];if(!f)return;
    eShaIn.value=await computeFileSha256Hex(f);
   };
   ebox.append(
    wrap('ISO account',eAcct),wrap('Period start',pFrom),wrap('Period end (exclusive)',pTo),
    wrap('Allocation kind',kSel),wrap('Amount',amtIn),wrap('Currency',ccySel),
    wrap('Revision',eRev),wrap('Provenance',eProv),
    wrap('Source document SHA-256',eShaIn),wrap('Hash retained evidence file (optional)',eEvFile),
   );
   const eBtn=el('button','Record excess allocation','primary');eBtn.type='submit';
   const eAct=el('div',undefined,'exchange-intake-action-box');eAct.append(eBtn);
   ef.append(ebox,eAct);
   ef.onsubmit=async ev=>{
    ev.preventDefault();if(host.isDisabled())return;
    const sha=eShaIn.value.trim().toLowerCase();
    if(!SHA256_RE.test(sha)){
     host.setMessage('Supply a 64-character lowercase SHA-256 digest of the retained ISO statement.');return;
    }
    if(!ccySel.value){host.setMessage('Select an ISO account with a defined market currency.');return;}
    host.setBusy(true);host.setMessage('');
    try{
     const payload={
      isoAccountId:eAcct.value,periodFrom:pFrom.value,periodTo:pTo.value,
      allocationKind:kSel.value,amount:amtIn.value.trim(),
      currencyCode:ccySel.value,revisionNumber:Number(eRev.value),
      provenanceKind:eProv.value,documentSha256:sha,
     };
     const requestId=pendingExcess.forPayload(payload);
     await host.api('iso/ftr/excess-allocations/record',{requestId,...payload});
     pendingExcess.clear();
     host.setMessage('Period excess congestion allocation recorded.');
     await host.reload();
    }catch(e){host.setMessage(errText(e));}finally{host.setBusy(false);}
   };
   body.append(ef);
  }
 }

 function renderBidsTab(body:HTMLElement,topology:IsoTopologyResponse){
  if(accessError){
   body.append(el('p',accessError,'exchange-intake-empty'));
   return;
  }
  if(!catalog){
   body.append(el('p','Loading pre-auction bid portfolios and merit-order reconciliation…','exchange-intake-empty'));
   return;
  }
  const caps=capabilitiesOf(catalog);
  if(!caps.canReadTrades){
   body.append(el('p','Viewing pre-auction bid portfolios and award reconciliation requires trade-read authority.','exchange-intake-empty'));
   return;
  }

  if(bidPortfolios.length){
   const list=bidPortfolios;
   host.drawTable(
    'ftr-bid-portfolios',body,`Pre-auction bid portfolios (${list.length} total)`,
    ['ISO market','Portfolio','Rev','Account','Book','Auction','Bid MW','Cleared MW','Rejected MW','Credit limit','Headroom'],
    ['iso','code','rev','acct','book','auct','bidmw','clrmw','rejmw','limit','headroom'],
    ()=>list.map(p=>[
     marketName(topology.markets,p.isoMarketCode),
     p.portfolioCode,
     String(p.revisionNumber),
     p.externalAccountId,
     displayName(p.bookName),
     `${p.auctionCode} (R${p.roundNumber})`,
     p.reconciliation.totalBidMw,
     p.reconciliation.totalClearedMw,
     p.reconciliation.totalRejectedMw,
     p.creditLimit?formatCurrencyAmount(p.creditLimit,p.currencyCode):'Not specified',
     p.reconciliation.creditHeadroom?formatCurrencyAmount(p.reconciliation.creditHeadroom,p.currencyCode):'—',
    ]),
    list.map(p=>p.id),[2,6,7,8,9,10],
    idx=>{selectedBidPortfolioId=list[idx].id;host.redraw();return true;},
   );

   const chosen=list.find(p=>p.id===selectedBidPortfolioId)??list[0];
   if(chosen){
    const rec=chosen.reconciliation;
    const lines=rec.lines;
    host.drawTable(
     'ftr-bid-reconciliation',body,
     `Merit-order reconciliation · ${chosen.portfolioCode} (Rev ${chosen.revisionNumber}) — ${rec.fullClearedCount} full, ${rec.partialClearedCount} partial, ${rec.rejectedCount} rejected, ${rec.unmatchedAwardCount} unmatched awards`,
     ['Bid code','Path','TOU','Right','Status','Bid MW','Cleared MW','Rejected MW','Bid price','Clearing price','Margin','Matched award'],
     ['bid','path','tou','right','status','bidmw','clrmw','rejmw','bidpx','clrpx','margin','award'],
     ()=>lines.map(l=>[
      l.bidCode??'—',
      `${l.sourceNodeCode} → ${l.sinkNodeCode}`,
      l.touClassDisplayName||l.touClassCode,
      isoRightTypeLabel(l.rightKind),
      isoBidStatusLabel(l.status),
      l.bidMw,
      l.clearedMw,
      l.rejectedMw,
      l.bidPricePerMw?formatCurrencyAmount(l.bidPricePerMw,chosen.currencyCode):'—',
      l.clearingPricePerMw?formatCurrencyAmount(l.clearingPricePerMw,chosen.currencyCode):'—',
      l.clearingMarginPerMw?formatCurrencyAmount(l.clearingMarginPerMw,chosen.currencyCode):'—',
      l.externalAwardId??'—',
     ]),
     lines.map((l,i)=>`${chosen.id}:${l.bidId??l.matchedAwardRowId??i}`),[5,6,7,8,9,10],
    );
    body.append(auditDetails('Audit & technical details (selected bid portfolio)',[
     ['Bid Portfolio ID',chosen.id],
     ['ISO Account ID',chosen.isoAccountId],
     ['Auction ID',chosen.auctionId],
     ['Book ID',chosen.bookId],
     ['Estimated credit required',formatCurrencyAmount(rec.totalEstimatedCredit,chosen.currencyCode)],
     ['Unmatched award MW',rec.totalUnmatchedAwardMw],
    ]));
   }
  }else{
   body.append(el('p','No pre-auction bid portfolios have been staged in this context yet.','exchange-intake-empty'));
  }

  if(caps.canBookAwards&&catalog.accounts.length&&catalog.books.length&&topology.auctions.length){
   const bf=el('form',undefined,'exchange-intake-form');bf.noValidate=true;bf.id='iso-bid-portfolio-form';
   bf.append(el('h4','Stage pre-auction bid portfolio'));
   const box=el('div',undefined,'exchange-intake-fields');
   const isoSel=el('select');isoSel.id='bid-iso-market';
   for(const m of topology.markets)isoSel.append(new Option(m.name,m.code));
   const acctSel=el('select');acctSel.id='bid-iso-account';
   const bookSel=el('select');bookSel.id='bid-book';
   for(const b of catalog.books)bookSel.append(new Option(`${displayName(b.portfolio)} · ${displayName(b.name)}`,b.id));
   const aucSel=el('select');aucSel.id='bid-auction';
   const codeIn=el('input');codeIn.id='bid-portfolio-code';codeIn.required=true;codeIn.placeholder='e.g. PJM-2026-Q3-BIDS';
   const revIn=el('input');revIn.id='bid-revision';revIn.type='number';revIn.min='1';revIn.value='1';revIn.required=true;
   const limIn=el('input');limIn.id='bid-credit-limit';limIn.inputMode='decimal';limIn.placeholder='Optional credit limit';
   const memoIn=el('input');memoIn.id='bid-memo';memoIn.placeholder='Optional bid note';
   box.append(
    wrap('ISO market',isoSel),wrap('ISO account',acctSel),wrap('Book',bookSel),wrap('Auction',aucSel),
    wrap('Portfolio code',codeIn),wrap('Revision',revIn),wrap('Credit limit (optional)',limIn),wrap('Memo',memoIn),
   );

   const blocksHost=el('div',undefined,'ftr-period-rows');
   interface BidBlockUi{
    row:HTMLElement;code:HTMLInputElement;src:HTMLSelectElement;sink:HTMLSelectElement;
    tou:HTMLSelectElement;right:HTMLSelectElement;mw:HTMLInputElement;px:HTMLInputElement;
    basis:HTMLSelectElement;estCr:HTMLInputElement;
   }
   const blockUis:BidBlockUi[]=[];

   const fillIsoControls=()=>{
    const iso=isoSel.value;
    const market=topology.markets.find(m=>m.code===iso);
    const supportsOpt=market?.ftrSupportsOptions===true;
    const name=marketName(topology.markets,iso);
    replaceChoices(acctSel,rowsForMarket(catalog!.accounts,iso).map(a=>[`${a.externalAccountId} · ${a.displayName}`,a.id] as const),`No ISO accounts are registered for ${name}`);
    replaceChoices(aucSel,rowsForMarket(topology.auctions,iso).map(a=>[`${a.auctionCode} · R${a.roundNumber} (${a.deliveryFrom}–${a.deliveryTo})`,a.id] as const),`No auctions are registered for ${name}`);
    const nodes=rowsForMarket(topology.nodesPage.rows,iso).map(n=>[`${n.nodeCode} · ${n.displayName}`,n.id] as const);
    const tous=rowsForMarket(topology.touClasses,iso).map(t=>[displayName(t.displayName),t.id] as const);
    for(const b of blockUis){
     const pr=b.right.value;
     replaceChoices(b.src,nodes,`No pricing nodes for ${name}`,['Choose source node…','']);
     replaceChoices(b.sink,nodes,`No pricing nodes for ${name}`,['Choose sink node…','']);
     replaceChoices(b.tou,tous,`No TOU classes are bound for ${name}`);
     b.right.replaceChildren(new Option(isoRightTypeLabel('obligation'),'obligation'));
     if(supportsOpt)b.right.append(new Option(isoRightTypeLabel('option'),'option'));
     if(pr==='option'&&supportsOpt)b.right.value='option';
    }
   };

   const addBidBlock=()=>{
    const row=el('div',undefined,'storage-ratchet-row');
    const code=el('input');code.required=true;code.placeholder=`BID-${blockUis.length+1}`;code.dataset.bidField='code';
    const src=el('select');src.dataset.bidField='source';
    const sink=el('select');sink.dataset.bidField='sink';
    const tou=el('select');tou.dataset.bidField='tou';
    const right=el('select');right.dataset.bidField='right';
    const mw=el('input');mw.inputMode='decimal';mw.required=true;mw.placeholder='e.g. 25';mw.dataset.bidField='mw';
    const px=el('input');px.inputMode='decimal';px.required=true;px.placeholder='e.g. 4.50';px.dataset.bidField='price';
    const basis=el('select');basis.dataset.bidField='basis';
    for(const pb of ['per_mw_hour','per_mw_period','per_mw_calendar_day'])basis.append(new Option(isoPriceUnitBasisLabel(pb),pb));
    const estCr=el('input');estCr.inputMode='decimal';estCr.required=true;estCr.placeholder='e.g. 1200';estCr.dataset.bidField='credit';
    const rm=el('button','Remove block','secondary');rm.type='button';
    rm.onclick=()=>{
     const idx=blockUis.findIndex(x=>x.row===row);
     if(idx>=0)blockUis.splice(idx,1);
     row.remove();
    };
    row.append(
     wrap('Bid code',code),wrap('Source node',src),wrap('Sink node',sink),wrap('TOU class',tou),
     wrap('Right kind',right),wrap('Bid MW',mw),wrap('Bid price',px),wrap('Unit basis',basis),
     wrap('Est. credit required',estCr),rm,
    );
    blocksHost.append(row);
    blockUis.push({row,code,src,sink,tou,right,mw,px,basis,estCr});
    fillIsoControls();
   };

   isoSel.onchange=fillIsoControls;
   addBidBlock();

   const addBtn=el('button','Add bid block','secondary');addBtn.type='button';addBtn.id='bid-add-block';
   addBtn.onclick=addBidBlock;
   const saveBtn=el('button','Save bid portfolio','primary');saveBtn.type='submit';saveBtn.id='bid-save-submit';
   const act=el('div',undefined,'exchange-intake-action-box');act.append(addBtn,saveBtn);
   bf.append(box,blocksHost,act);
   bf.onsubmit=async ev=>{
    ev.preventDefault();if(host.isDisabled())return;
    if(!acctSel.value||!aucSel.value||!codeIn.value.trim()||!blockUis.length){
     host.setMessage('Select ISO account and auction, enter portfolio code, and add at least one bid block.');return;
    }
    if(blockUis.some(b=>!b.src.value||!b.sink.value||!b.tou.value)){
     host.setMessage('Choose a source node, sink node and TOU class for every bid block.');return;
    }
    host.setBusy(true);host.setMessage('');
    try{
     const payload={
      isoReferenceCatalogId:catalog!.referenceCatalogId,
      isoReferenceRevisionId:catalog!.referenceRevisionId,
      isoMarketCode:isoSel.value,
      isoAccountId:acctSel.value,
      bookId:bookSel.value,
      auctionId:aucSel.value,
      portfolioCode:codeIn.value.trim(),
      revisionNumber:Number(revIn.value),
      creditLimit:limIn.value.trim()||null,
      memo:memoIn.value.trim()||null,
      bids:blockUis.map(b=>({
       bidCode:b.code.value.trim(),
       sourceNodeId:b.src.value,
       sinkNodeId:b.sink.value,
       touClassId:b.tou.value,
       rightKind:b.right.value,
       bidMw:b.mw.value.trim(),
       bidPricePerMw:b.px.value.trim(),
       priceUnitBasis:b.basis.value,
       estimatedCreditRequired:b.estCr.value.trim(),
      })),
     };
     const requestId=pendingBidSave.forPayload(payload);
     const res=await host.api<{bidPortfolioId:string;portfolioCode:string;bidCount:number;replayed?:boolean}>('iso/ftr/bids/save',{requestId,...payload});
     pendingBidSave.clear();
     selectedBidPortfolioId=res.bidPortfolioId;
     host.setMessage(`Saved bid portfolio ${res.portfolioCode} (${res.bidCount} blocks${res.replayed?', already recorded':''}).`);
     await host.reload();
    }catch(e){host.setMessage(errText(e));}finally{host.setBusy(false);}
   };
   body.append(bf);
  }
 }

 function renderArrsTab(body:HTMLElement,topology:IsoTopologyResponse){
  if(accessError){
   body.append(el('p',accessError,'exchange-intake-empty'));
   return;
  }
  if(!catalog){
   body.append(el('p','Loading Auction Revenue Rights (ARRs) and self-schedule conversions…','exchange-intake-empty'));
   return;
  }
  const caps=capabilitiesOf(catalog);
  if(!caps.canReadTrades){
   body.append(el('p','Viewing Auction Revenue Rights and self-schedule conversions requires trade-read authority.','exchange-intake-empty'));
   return;
  }

  if(arrAllocations.length){
   const list=arrAllocations;
   host.drawTable(
    'ftr-arr-allocations',body,`Allocated Auction Revenue Rights (${list.length} total)`,
    ['Trade','ISO market','Stage','Account','Path','TOU','Linked auction','Delivery window','Allocated MW','Converted MW','Remaining cash MW','Present value'],
    ['trade','iso','stage','acct','path','tou','auct','win','alloc','conv','rem','pv'],
    ()=>list.map(a=>[
     a.tradeReference,
     a.isoMarketName,
     a.stageCode,
     a.externalAccountId,
     `${a.sourceNodeCode} → ${a.sinkNodeCode}`,
     a.touClassDisplayName||a.touClassCode,
     a.linkedAuctionCode,
     formatDateRange(a.deliveryFrom,a.deliveryTo),
     a.allocatedMw,
     a.convertedMw,
     a.remainingCashArrMw,
     a.presentValue!==null?formatCurrencyAmount(a.presentValue,a.currencyCode):a.valuationError??'—',
    ]),
    list.map(a=>a.arrTradeId),[8,9,10,11],
    idx=>{selectedArrTradeId=list[idx].arrTradeId;host.redraw();return true;},
   );

   const chosen=list.find(a=>a.arrTradeId===selectedArrTradeId)??list[0];
   if(chosen){
    if(chosen.conversions.length){
     const convs=chosen.conversions;
     host.drawTable(
      'ftr-arr-conversions',body,`Self-schedule conversions · ${chosen.tradeReference} (${chosen.convertedMw} of ${chosen.allocatedMw} MW converted)`,
      ['Converted MW','Linked zero-cost FTR trade','Converted time','Memo'],
      ['mw','ftr','time','memo'],
      z=>convs.map(c=>[
       `${c.convertedMw} MW`,
       c.linkedFtrTradeReference,
       displayExactInstant(c.convertedAtUtc,z),
       c.memo??'—',
      ]),
      convs.map(c=>c.id),[0],undefined,true,
     );
    }
    body.append(auditDetails('Audit & technical details (selected ARR allocation)',[
     ['ARR Trade ID',chosen.arrTradeId],
     ['Instrument Reference',chosen.instrumentReference],
     ['Linked Auction ID',chosen.linkedAuctionId],
     ['ISO Account ID',chosen.isoAccountId],
     ['Source Node ID',chosen.sourceNodeId],
     ['Sink Node ID',chosen.sinkNodeId],
    ]));
   }
  }else{
   body.append(el('p','No Auction Revenue Rights (ARRs) have been allocated in this context yet.','exchange-intake-empty'));
  }

  // Allocate LSE ARR form
  if(caps.canBookAwards&&catalog.accounts.length&&catalog.books.length&&catalog.legalEntities.length&&catalog.counterparties.length&&topology.auctions.length){
   const af=el('form',undefined,'exchange-intake-form');af.noValidate=true;af.id='iso-arr-allocate-form';
   af.append(el('h4','Allocate LSE Auction Revenue Right (ARR)'));
   const box=el('div',undefined,'exchange-intake-fields');
   const isoSel=el('select');isoSel.id='arr-iso-market';
   for(const m of topology.markets)isoSel.append(new Option(m.name,m.code));
   const acctSel=el('select');acctSel.id='arr-iso-account';
   const bookSel=el('select');bookSel.id='arr-book';
   for(const b of catalog.books)bookSel.append(new Option(`${displayName(b.portfolio)} · ${displayName(b.name)}`,b.id));
   const srcSel=el('select');srcSel.id='arr-source-node';
   const sinkSel=el('select');sinkSel.id='arr-sink-node';
   const touSel=el('select');touSel.id='arr-tou-class';
   const aucSel=el('select');aucSel.id='arr-linked-auction';
   const stageIn=el('input');stageIn.id='arr-stage-code';stageIn.required=true;stageIn.placeholder='e.g. Stage 1A';
   const fromIn=el('input');fromIn.id='arr-delivery-from';fromIn.type='date';fromIn.required=true;
   const toIn=el('input');toIn.id='arr-delivery-to';toIn.type='date';toIn.required=true;
   const mwIn=el('input');mwIn.id='arr-allocated-mw';mwIn.inputMode='decimal';mwIn.required=true;mwIn.placeholder='e.g. 50';
   const tdIn=el('input');tdIn.id='arr-trade-date';tdIn.type='date';tdIn.required=true;
   const lagIn=el('input');lagIn.id='arr-payment-lag';lagIn.type='number';lagIn.min='0';lagIn.max='90';lagIn.required=true;lagIn.placeholder='e.g. 10';
   const leSel=el('select');leSel.id='arr-legal-entity';
   for(const le of catalog.legalEntities)leSel.append(new Option(`${le.name} (${le.code})`,le.id));
   const cpSel=el('select');cpSel.id='arr-counterparty';
   for(const cp of catalog.counterparties)cpSel.append(new Option(`${cp.name} (${cp.code})`,cp.id));
   const extIn=el('input');extIn.id='arr-external-id';extIn.placeholder='Optional ISO ARR ID';
   const memoIn=el('input');memoIn.id='arr-memo';memoIn.placeholder='Optional allocation note';

   const refillArrIso=()=>{
    const iso=isoSel.value,name=marketName(topology.markets,iso);
    replaceChoices(acctSel,rowsForMarket(catalog!.accounts,iso).map(a=>[`${a.externalAccountId} · ${a.displayName}`,a.id] as const),`No ISO accounts are registered for ${name}`);
    const nodes=rowsForMarket(topology.nodesPage.rows,iso).map(n=>[`${n.nodeCode} · ${n.displayName}`,n.id] as const);
    replaceChoices(srcSel,nodes,`No pricing nodes for ${name}`,['Choose source node…','']);
    replaceChoices(sinkSel,nodes,`No pricing nodes for ${name}`,['Choose sink node…','']);
    replaceChoices(touSel,rowsForMarket(topology.touClasses,iso).map(t=>[displayName(t.displayName),t.id] as const),`No TOU classes are bound for ${name}`);
    replaceChoices(aucSel,rowsForMarket(topology.auctions,iso).map(a=>[`${a.auctionCode} · R${a.roundNumber} (${a.deliveryFrom}–${a.deliveryTo})`,a.id] as const),`No auctions are registered for ${name}`);
   };
   refillArrIso();
   isoSel.onchange=refillArrIso;

   box.append(
    wrap('ISO market',isoSel),wrap('ISO account',acctSel),wrap('Book',bookSel),
    wrap('Source node',srcSel),wrap('Sink node',sinkSel),wrap('TOU class',touSel),
    wrap('Linked FTR auction',aucSel),wrap('Allocation stage',stageIn),
    wrap('Delivery start',fromIn),wrap('Delivery end (exclusive)',toIn),
    wrap('Allocated MW',mwIn),wrap('Trade date',tdIn),wrap('Payment lag days (0–90)',lagIn),
    wrap('Legal entity',leSel),wrap('Counterparty',cpSel),
    wrap('External allocation ID (optional)',extIn),wrap('Memo',memoIn),
   );
   const allocBtn=el('button','Allocate ARR','primary');allocBtn.type='submit';allocBtn.id='arr-allocate-submit';
   const act=el('div',undefined,'exchange-intake-action-box');act.append(allocBtn);
   af.append(box,act);
   af.onsubmit=async ev=>{
    ev.preventDefault();if(host.isDisabled())return;
    const le=catalog!.legalEntities.find(x=>x.id===leSel.value);
    const cp=catalog!.counterparties.find(x=>x.id===cpSel.value);
    if(!catalog!.definitionRevisionId||!le||!cp||!acctSel.value||!srcSel.value||!sinkSel.value||!touSel.value||!aucSel.value||!stageIn.value.trim()||!fromIn.value||!toIn.value||!mwIn.value.trim()||!tdIn.value||!lagIn.value.trim()){
     host.setMessage('Complete ISO account, path, TOU class, linked auction, stage, delivery dates, MW, trade date, payment lag days, and parties.');return;
    }
    host.setBusy(true);host.setMessage('');
    try{
     const payload={
      snapshotId:host.snapshotId()||null,
      tradeId:null,
      bookId:bookSel.value,
      definitionRevisionId:catalog!.definitionRevisionId,
      isoReferenceCatalogId:catalog!.referenceCatalogId,
      isoReferenceRevisionId:catalog!.referenceRevisionId,
      isoMarketCode:isoSel.value,
      isoAccountId:acctSel.value,
      sourceNodeId:srcSel.value,
      sinkNodeId:sinkSel.value,
      touClassId:touSel.value,
      stageCode:stageIn.value.trim(),
      linkedAuctionId:aucSel.value,
      deliveryFrom:fromIn.value,
      deliveryTo:toIn.value,
      allocatedMw:mwIn.value.trim(),
      tradeDate:tdIn.value,
      legalEntityId:le.id,legalEntityRevision:le.revision,
      counterpartyId:cp.id,counterpartyRevision:cp.revision,
      externalAllocationId:extIn.value.trim()||null,
      paymentLagDays:Number(lagIn.value),
      memo:memoIn.value.trim()||null,
     };
     const requestId=pendingArrAlloc.forPayload(payload);
     const res=await host.api<{tradeId:string;tradeReference:string;replayed?:boolean}>('iso/ftr/arrs/allocate',{requestId,...payload});
     pendingArrAlloc.clear();
     selectedArrTradeId=res.tradeId;
     host.setMessage(`Allocated ARR ${res.tradeReference}${res.replayed?' (already recorded)':''}.`);
     await host.reload();
    }catch(e){host.setMessage(errText(e));}finally{host.setBusy(false);}
   };
   body.append(af);
  }

  // Self-schedule conversion form (only for ARRs with remaining cash MW > 0)
  const convertible=arrAllocations.filter(a=>Number(a.remainingCashArrMw)>0);
  if(caps.canBookAwards&&convertible.length&&catalog.legalEntities.length&&catalog.counterparties.length){
   const cf=el('form',undefined,'exchange-intake-form');cf.noValidate=true;cf.id='iso-arr-convert-form';
   cf.append(el('h4','Convert remaining cash ARR MW to zero-cost FTR obligation'));
   const box=el('div',undefined,'exchange-intake-fields');
   const arrSel=el('select');arrSel.id='arr-convert-trade';
   for(const a of convertible)
    arrSel.append(new Option(`${a.tradeReference} · ${a.sourceNodeCode} → ${a.sinkNodeCode} (${a.remainingCashArrMw} of ${a.allocatedMw} MW remaining)`,a.arrTradeId));
   if(selectedArrTradeId&&convertible.some(a=>a.arrTradeId===selectedArrTradeId))arrSel.value=selectedArrTradeId;
   const convMw=el('input');convMw.id='arr-convert-mw';convMw.inputMode='decimal';convMw.required=true;convMw.placeholder='e.g. 20';
   const valSel=el('select');valSel.id='arr-convert-val-policy';
   valSel.append(new Option(isoFtrValuationPolicyLabel('mark_to_auction_nodal_v1'),'mark_to_auction_nodal_v1'));
   const billSel=el('select');billSel.id='arr-convert-bill-policy';
   for(const bp of ['upfront_auction_invoice_v1','pro_rata_monthly_installment_v1','pro_rata_daily_installment_v1'])
    billSel.append(new Option(isoFtrBillingPolicyLabel(bp),bp));
   const basisSel=el('select');basisSel.id='arr-convert-unit-basis';
   for(const pb of ['per_mw_period','per_mw_hour','per_mw_calendar_day'])basisSel.append(new Option(isoPriceUnitBasisLabel(pb),pb));
   const ruleSel=el('select');ruleSel.id='arr-convert-actual-rule';
   const syncConvRule=()=>{
    const picked=convertible.find(a=>a.arrTradeId===arrSel.value);
    ruleSel.replaceChildren(new Option('Due interval actuals','interval_actual_due_v1'));
    if(picked?.isoMarketCode==='pjm')ruleSel.append(new Option('PJM day-ahead normal release replay','pjm_da_normal_release_replay_v1'));
   };
   syncConvRule();
   arrSel.onchange=syncConvRule;
   const tdIn=el('input');tdIn.id='arr-convert-trade-date';tdIn.type='date';tdIn.required=true;
   const upIn=el('input');upIn.id='arr-convert-upfront-time';
   const upLbl=wrap('Upfront payment time (required for upfront billing)',upIn);
   const upCtrl=zonedField(upIn,host.zone,host.api,{allowNow:true});
   const lagIn=el('input');lagIn.id='arr-convert-payment-lag';lagIn.type='number';lagIn.min='0';lagIn.max='90';lagIn.placeholder='e.g. 10';
   const leSel=el('select');leSel.id='arr-convert-legal-entity';
   for(const le of catalog.legalEntities)leSel.append(new Option(`${le.name} (${le.code})`,le.id));
   const cpSel=el('select');cpSel.id='arr-convert-counterparty';
   for(const cp of catalog.counterparties)cpSel.append(new Option(`${cp.name} (${cp.code})`,cp.id));
   const memoIn=el('input');memoIn.id='arr-convert-memo';memoIn.placeholder='Optional conversion memo';

   const syncConvBill=()=>{upLbl.hidden=billSel.value!=='upfront_auction_invoice_v1';};
   syncConvBill();
   billSel.onchange=syncConvBill;

   box.append(
    wrap('ARR allocation',arrSel),wrap('Convert MW',convMw),wrap('FTR valuation policy',valSel),
    wrap('Billing schedule',billSel),wrap('Price unit basis',basisSel),wrap('Actual LMP release rule',ruleSel),
    wrap('Trade date',tdIn),upLbl,wrap('Payment lag days (0–90)',lagIn),
    wrap('Legal entity',leSel),wrap('Counterparty',cpSel),wrap('Memo',memoIn),
   );
   const convBtn=el('button','Convert ARR to zero-cost FTR','primary');convBtn.type='submit';convBtn.id='arr-convert-submit';
   const act=el('div',undefined,'exchange-intake-action-box');act.append(convBtn);
   cf.append(box,act);
   cf.onsubmit=async ev=>{
    ev.preventDefault();if(host.isDisabled())return;
    const le=catalog!.legalEntities.find(x=>x.id===leSel.value);
    const cp=catalog!.counterparties.find(x=>x.id===cpSel.value);
    if(!le||!cp||!convMw.value.trim()||!tdIn.value){
     host.setMessage('Enter convert MW, trade date, legal entity, and counterparty.');return;
    }
    host.setBusy(true);host.setMessage('');
    try{
     const upfrontPaymentAtUtc=billSel.value==='upfront_auction_invoice_v1'?await upCtrl.instant():null;
     const payload={
      snapshotId:host.snapshotId()||null,
      arrTradeId:arrSel.value,
      convertMw:convMw.value.trim(),
      valuationPolicy:valSel.value,
      billingSchedulePolicy:billSel.value,
      priceUnitBasis:basisSel.value,
      tradeDate:tdIn.value,
      legalEntityId:le.id,legalEntityRevision:le.revision,
      counterpartyId:cp.id,counterpartyRevision:cp.revision,
      actualRuleVersion:ruleSel.value,
      upfrontPaymentAtUtc,
      paymentLagDays:lagIn.value.trim()?Number(lagIn.value):null,
      periods:null,
      memo:memoIn.value.trim()||null,
     };
     const requestId=pendingArrConv.forPayload(payload);
     const res=await host.api<{linkedFtrTradeReference:string;convertedMw:string;remainingCashArrMw:string;replayed?:boolean}>('iso/ftr/arrs/convert',{requestId,...payload});
     pendingArrConv.clear();
     host.setMessage(`Converted ${res.convertedMw} MW into zero-cost FTR ${res.linkedFtrTradeReference} (${res.remainingCashArrMw} MW cash ARR remaining${res.replayed?', already recorded':''}).`);
     await host.reload();
    }catch(e){host.setMessage(errText(e));}finally{host.setBusy(false);}
   };
   body.append(cf);
  }
 }

 function renderOptionsTab(body:HTMLElement,topology:IsoTopologyResponse){
  if(accessError){
   body.append(el('p',accessError,'exchange-intake-empty'));
   return;
  }
  if(!catalog){
   body.append(el('p','Loading ERCOT §7.9.1.2 Resource-Node PTP option billing determinants…','exchange-intake-empty'));
   return;
  }
  const caps=capabilitiesOf(catalog);
  if(caps.canReadTrades){
   if(determinants.length){
    const list=determinants;
    host.drawTable(
     'ftr-ercot-determinants',body,`Certified ERCOT §7.9.1.2 billing determinants (${list.length} rows)`,
     ['ISO market','Path','Sink SP type','Operating hour start','Operating hour end','Derating / MW','Hedge value / MW','Revision','Provenance'],
     ['iso','path','sp','start','end','der','hdg','rev','prov'],
     z=>list.map(d=>[
      marketName(topology.markets,d.isoMarketCode),
      `${d.sourceNodeCode} → ${d.sinkNodeCode}`,
      d.sinkSettlementPointType?isoErcotSpTypeLabel(d.sinkSettlementPointType):'—',
      displayExactInstant(d.hourStartUtc,z),
      displayExactInstant(d.hourEndUtc,z),
      formatCurrencyAmount(d.deratingAmountPerMw,d.currencyCode),
      formatCurrencyAmount(d.hedgeValuePerMw,d.currencyCode),
      String(d.revisionNumber),
      isoProvenanceLabel(d.provenanceKind),
     ]),
     list.map(d=>d.id),[5,6,7],undefined,true,
    );
    const latest=list[0];
    body.append(auditDetails('Audit & technical details (latest ERCOT §7.9.1.2 determinant)',[
     ['Determinant ID',latest.id],
     ['Source Node ID',latest.sourceNodeId],
     ['Sink Resource Node ID',latest.sinkNodeId],
     ['Provenance',isoProvenanceLabel(latest.provenanceKind)],
     ['Document SHA-256',latest.documentSha256],
    ]));
   }else{
    body.append(el('p','No certified ERCOT §7.9.1.2 Resource-Node PTP option billing determinants have been recorded yet.','exchange-intake-empty'));
   }
  }else{
   body.append(el('p','Viewing certified ERCOT §7.9.1.2 billing determinants requires trade-read authority.','exchange-intake-empty'));
  }

  if(caps.canRecordFundingFactors){
   const ercotNodes=topology.nodesPage.rows.filter(n=>n.isoMarketCode==='ercot');
   const rnSinks=ercotNodes.filter(n=>n.settlementPointType&&['RN','PCCRN','LCCRN','PUN'].includes(n.settlementPointType));
   if(ercotNodes.length>=2&&rnSinks.length>=1){
    const df=el('form',undefined,'exchange-intake-form');df.noValidate=true;df.id='iso-ercot-determinants-form';
    df.append(el('h4','Record certified ERCOT §7.9.1.2 hourly billing determinant'));
    const box=el('div',undefined,'exchange-intake-fields');
    const srcSel=el('select');srcSel.id='det-source-node';
    srcSel.append(new Option('Choose source node…',''));
    for(const n of ercotNodes)srcSel.append(new Option(`${n.nodeCode} · ${n.displayName}${n.settlementPointType?' · '+isoErcotSpTypeLabel(n.settlementPointType):''}`,n.id));
    const sinkSel=el('select');sinkSel.id='det-sink-node';
    sinkSel.append(new Option('Choose Resource-Node sink…',''));
    for(const n of rnSinks)sinkSel.append(new Option(`${n.nodeCode} · ${n.displayName} · ${isoErcotSpTypeLabel(n.settlementPointType)}`,n.id));
    const startIn=el('input');startIn.id='det-hour-start';
    const startLbl=wrap('Operating hour start',startIn);
    const startCtrl=zonedField(startIn,host.zone,host.api,{allowNow:true});
    const endIn=el('input');endIn.id='det-hour-end';
    const endLbl=wrap('Operating hour end',endIn);
    const endCtrl=zonedField(endIn,host.zone,host.api,{allowNow:true});
    const derIn=el('input');derIn.id='det-derating';derIn.inputMode='decimal';derIn.required=true;derIn.placeholder='e.g. 20.00';
    const hdgIn=el('input');hdgIn.id='det-hedge';hdgIn.inputMode='decimal';hdgIn.required=true;hdgIn.placeholder='e.g. 80.00';
    const revIn=el('input');revIn.id='det-revision';revIn.type='number';revIn.min='1';revIn.value='1';revIn.required=true;
    const provSel=el('select');provSel.id='det-provenance';
    for(const p of ['OperatorRetainedFile','OfficialIsoApi','SyntheticFixture'])provSel.append(new Option(isoProvenanceLabel(p),p));
    const shaIn=el('input');shaIn.id='det-sha256';shaIn.required=true;shaIn.placeholder='64-char hex SHA-256 or upload file below';
    const evFile=el('input');evFile.type='file';
    evFile.onchange=async()=>{
     const f=evFile.files?.[0];if(!f)return;
     shaIn.value=await computeFileSha256Hex(f);
    };
    box.append(
     wrap('ERCOT source node',srcSel),wrap('ERCOT Resource-Node sink',sinkSel),
     startLbl,endLbl,
     wrap('Derating amount per MW (USD)',derIn),wrap('Hedge value per MW (USD)',hdgIn),
     wrap('Provider revision',revIn),wrap('Provenance',provSel),
     wrap('Source document SHA-256',shaIn),wrap('Hash retained evidence file (optional)',evFile),
    );
    const btn=el('button','Record ERCOT §7.9.1.2 determinant','primary');btn.type='submit';btn.id='det-record-submit';
    const act=el('div',undefined,'exchange-intake-action-box');act.append(btn);
    df.append(box,act);
    df.onsubmit=async ev=>{
     ev.preventDefault();if(host.isDisabled())return;
     const sha=shaIn.value.trim().toLowerCase();
     if(!srcSel.value||!sinkSel.value){
      host.setMessage('Choose distinct ERCOT source and Resource-Node sink nodes.');return;
     }
     if(!SHA256_RE.test(sha)){
      host.setMessage('Supply a 64-character lowercase SHA-256 digest of the retained ERCOT settlement statement.');return;
     }
     if(!derIn.value.trim()||!hdgIn.value.trim()){
      host.setMessage('Enter explicit derating amount and hedge value per MW.');return;
     }
     host.setBusy(true);host.setMessage('');
     try{
      const hStart=await startCtrl.instant();
      const hEnd=await endCtrl.instant();
      const payload={
       isoReferenceCatalogId:topology.referenceCatalogId,
       isoReferenceRevisionId:topology.referenceRevisionId,
       isoMarketCode:'ercot',
       determinantKind:'ercot_rn_ptp_option_derating_v1',
       provenanceKind:provSel.value,
       documentSha256:sha,
       rows:[{
        sourceNodeId:srcSel.value,
        sinkNodeId:sinkSel.value,
        hourStartUtc:hStart,
        hourEndUtc:hEnd,
        deratingAmountPerMw:derIn.value.trim(),
        hedgeValuePerMw:hdgIn.value.trim(),
        revisionNumber:Number(revIn.value),
       }],
      };
      const requestId=pendingBillDet.forPayload(payload);
      const res=await host.api<{insertedCount:number;idempotentCount:number;replayed?:boolean}>('iso/ftr/options/determinants/record',{requestId,...payload});
      pendingBillDet.clear();
      host.setMessage(`Recorded ERCOT §7.9.1.2 determinants (${res.insertedCount} new, ${res.idempotentCount} unchanged${res.replayed?', already recorded':''}).`);
      await host.reload();
     }catch(e){host.setMessage(errText(e));}finally{host.setBusy(false);}
    };
    body.append(df);
   }else{
    body.append(el('p','Register ERCOT pricing nodes including at least one Resource Node (RN, PCCRN, LCCRN, or PUN) under Reference Data → ISO markets & nodes before recording §7.9.1.2 determinants.','exchange-intake-empty'));
   }
  }
 }

 return {
  load:loadAll,
  renderAwardsTab,
  renderFundingTab,
  renderBidsTab,
  renderArrsTab,
  renderOptionsTab,
  stagedCount:()=>awards?.rows.length??0,
  determinationsCount:()=>funding?.accountHourDeterminations.length??0,
  reset(){
   catalog=null;awards=null;funding=null;bidPortfolios=[];arrAllocations=[];determinants=[];
   selectedBidPortfolioId=null;selectedArrTradeId=null;accessError=null;selectedStagedIds.clear();
   pendingAcct.clear();pendingMap.clear();pendingImport.clear();pendingBook.clear();
   pendingFactor.clear();pendingDet.clear();pendingExcess.clear();
   pendingBidSave.clear();pendingArrAlloc.clear();pendingArrConv.clear();pendingBillDet.clear();
  },
 };
}
