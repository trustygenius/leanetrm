import {renderDataGrid,emptyGridLayout,type GridHandle,type GridLayout} from './data-grid.js';
import {displayInstant} from './market-view.js';

type Api=<T>(path:string,body?:unknown)=>Promise<T>;

export type ExchangeTargetSeriesChoice={
 definitionRevisionId:string;seriesId:string;seriesCode:string;contractKind:string|null;futuresSeriesCode:string|null;
 curveCode:string|null;curveName:string|null;quoteCode:string;currencyCode:string;currencyDisplayCode:string;
 unitCode:string;unitSymbol:string;clearingIncrement:string;deliveryFrom:string|null;deliveryTo:string|null;label:string;
};
export type ExchangeTargetSourceChoice={code:string;kind:string;locator:string};
export type ExchangeIntakeSummary={
 batchCount:number;settlementCount:number;promotedCount:number;mappingCount:number;clearingStatementCount:number;
 executionCount?:number;bookedExecutionCount?:number;accountMappingCount?:number;
};
export type ExchangeSettlementPromotionView={
 id:string;mappingId:string;observationId:string;definitionRevisionId:string;seriesId:string;
 sourceCode:string;observedAtUtc:string;correctsObservationId:string|null;publicationOrder:number;
};
export type ExchangeStagedSettlementView={
 id:string;batchId:string;provenanceKind:string;connectorId:string;providerCode:string;exchangeCode:string;
 productCode:string;contractCode:string;maturityPeriod:string;instrumentKind:string;optionRight:string|null;
 strikePrice:string|null;businessDate:string;observedAtUtc:string|null;role:string;publicationState:string;
 revisionNumber:number;price:string;previousRevisionPrice:string|null;priceDelta:string|null;currencyCode:string;
 quoteUnitCode:string;volume:string|null;openInterest:string|null;documentSha256:string;publicationOrder:number;
 promotion:ExchangeSettlementPromotionView|null;matchingMappingIds:string[];
};
export type ExchangeContractMappingView={
 id:string;providerCode:string;exchangeCode:string;productCode:string;contractCode:string;maturityPeriod:string;
 instrumentKind:string;optionRight:string|null;strikePrice:string|null;revision:number;definitionRevisionId:string;
 seriesId:string;referenceCatalogId:string;referenceRevisionId:string;sourceCode:string;publicationOrder:number;
};
export type ExchangeIntakeBatchView={
 id:string;connectorId:string;providerCode:string;provenanceKind:string;intakeKind:string;requestId:string;
 startedAtUtc:string;completedAtUtc:string;inputSha256:string;outputSha256:string;
 documents:unknown[];tradingEnabled:boolean;recordCount:number;publicationOrder:number;
};
export type ClearingPositionRow={
 exchangeCode:string;productCode:string;contractCode:string;maturityPeriod:string;instrumentKind:string;
 optionRight?:string|null;strikePrice?:string|null;longLots:string;shortLots:string;settlementPrice:string;
 currencyCode:string;variationMarginAmount?:string|null;
};
export type ClearingRequirementRow={
 component:string;currencyCode:string;amount:string;methodCode:string;programCode?:string|null;
};
export type ExchangeClearingStatementView={
 id:string;batchId:string;provenanceKind:string;connectorId:string;statementId:string;revisionNumber:number;
 predecessorStatementId:string|null;clearingHouseCode:string;clearingFirmCode:string;accountCode:string;
 accountClass:string;businessDate:string;asOfUtc:string;sourceVersion:string;documentSha256:string;
 positions:ClearingPositionRow[];requirements:ClearingRequirementRow[];publicationOrder:number;
};
export type ExchangeAccountMappingView={
 id:string;providerCode:string;exchangeCode:string;clearingHouseCode:string;clearingFirmCode:string;accountCode:string;
 revision:number;bookId:string;bookName:string;portfolioName:string;
 legalEntityId:string;legalEntityRevision:number;legalEntityCode:string;legalEntityName:string;
 counterpartyId:string;counterpartyRevision:number;counterpartyCode:string;counterpartyName:string;
 clearingBrokerId:string;clearingBrokerRevision:number;clearingBrokerCode:string;clearingBrokerName:string;
 executingBrokerId:string|null;executingBrokerRevision:number|null;executingBrokerCode:string|null;executingBrokerName:string|null;
 publicationOrder:number;
};
export type ExchangeExecutionBookingView={
 id:string;accountMappingId:string;tradeId:string;tradeRevision:number;bookId:string;bookName:string;
 definitionRevisionId:string;curveCode:string;contractId:string;signedLots:string;executionPrice:string;publicationOrder:number;
};
export type ExchangeStagedExecutionView={
 id:string;batchId:string;provenanceKind:string;connectorId:string;providerCode:string;exchangeCode:string;clearingHouseCode:string;
 executionId:string;revisionNumber:number;supersedesExecutionId:string|null;highestVisibleRevision:number;
 tradeDate:string;executedAtUtc:string;instrumentKind:string;productCode:string;contractCode:string;maturityPeriod:string;
 optionRight:string|null;strikePrice:string|null;side:string;quantityLots:string;executionPrice:string;currencyCode:string;
 priceUnitCode:string;positionEffect:string|null;accountCode:string;clearingFirmCode:string;
 executingBrokerCode:string|null;counterpartyCode:string|null;status:string;documentSha256:string;dedupKey:string;
 economicPayloadSha256:string;publicationOrder:number;streamBooked:boolean;booking:ExchangeExecutionBookingView|null;
 matchingAccountMappingIds:string[];
};
export type ExchangeBookChoice={id:string;name:string;portfolioId:string;portfolio:string};
export type ExchangePartyChoice={id:string;revision:number;code:string;name:string};
export type ExchangeFuturesContractChoice={
 definitionRevisionId:string;curveCode:string;contractId:string;futuresSeriesCode:string;productCode:string;exchangeCode:string;
 deliveryFrom:string;deliveryTo:string;currencyCode:string;currencyDisplayCode:string;unitCode:string;unitSymbol:string;
 quoteMultiplier:string;clearingIncrement:string;tradingTick:string;label:string;
};
export type ExchangeBookingDirectoryView={
 books:ExchangeBookChoice[];legalEntities:ExchangePartyChoice[];counterparties:ExchangePartyChoice[];
 futuresContracts:ExchangeFuturesContractChoice[];
};
export type ExchangeIntakeWorkspace={
 catalogId:string;definitionRevisionId:string;working:boolean;canEdit:boolean;
 canReadStp?:boolean;canReadTrades?:boolean;canBookTrades?:boolean;
 syntheticImportEnabled:boolean;
 defaultBusinessDate:string;defaultObservedAtUtc:string;summary:ExchangeIntakeSummary;
 mappings:ExchangeContractMappingView[];batches:ExchangeIntakeBatchView[];
 settlements:ExchangeStagedSettlementView[];clearingStatements:ExchangeClearingStatementView[];
 seriesChoices:ExchangeTargetSeriesChoice[];sourceChoices:ExchangeTargetSourceChoice[];
 accountMappings?:ExchangeAccountMappingView[];executions?:ExchangeStagedExecutionView[];
 bookingDirectory?:ExchangeBookingDirectoryView|null;
};
export type ExchangeClearingReconciliationResult={
 statementRecordId:string;statementId:string;revisionNumber:number;clearingHouseCode:string;clearingFirmCode:string;
 accountCode:string;accountClass:string;businessDate:string;mode:string;provenanceKind:string;positionBasis:string;status:string;
 marginProxySummary:{
  adapterId:string;methodFamily:string;methodVersion:string;resultKind:string;currencyCode:string;
  initialMargin:string;maintenanceMargin:string;addOnMargin:string;totalRequirement:string;inputSha256:string;outputSha256:string;
 }|null;
 positionDifferences:{
  contractKey:string;status:string;statementLongLots:string|null;statementShortLots:string|null;
  bookLongLots:string|null;bookShortLots:string|null;statementPrice:string|null;bookPrice:string|null;
  statementVariationMargin:string|null;bookVariationMargin:string|null;
 }[];
 marginDifferences:{
  component:string;currencyCode:string;statedAmount:string|null;assessedAmount:string|null;
  variance:string|null;matched:boolean;coverageComplete:boolean;
 }[];
};

type TabName='settlements'|'mappings'|'executions'|'account-mappings'|'statements'|'batches';
type TableName='settlements'|'mappings'|'executions'|'account-mappings'|'statements'|'batches'|'statement-positions'|'statement-requirements'|'reconcile-positions'|'reconcile-margins';

const provenanceLabels:Record<string,string>={
 OfficialExchangeApi:'Official exchange API',
 OperatorRetainedFile:'Operator retained file',
 SyntheticProxy:'Synthetic proxy (offline fixture)',
 OperatorSuppliedInputs:'Operator-supplied inputs',
};
const roleLabels:Record<string,string>={
 daily_settlement:'Daily settlement',
 final_contract_settlement:'Final contract settlement',
 index_fixing:'Index fixing',
};
const reconciliationLabels:Record<string,string>={
 Matched:'Matched',
 VarianceObserved:'Variance observed',
 CoverageIncomplete:'Coverage incomplete',
};

const node=<K extends keyof HTMLElementTagNameMap>(tag:K,text?:string,css?:string)=>{
 const n=document.createElement(tag);
 if(text!==undefined)n.textContent=text;
 if(css)n.className=css;
 return n;
};
const shortHash=(hex:string)=>hex.length>16?hex.slice(0,16)+'…':hex;
const shortIdTag=(prefix:string,id:string)=>`${prefix}${id.replaceAll('-','').slice(0,12)}`;
const rawNum=(value:string|null|undefined)=>value?value.replace(/^\+/,''):'';
const parseNonNegInt=(text:string)=>{
 if(!/^\d+$/.test(text))return Number.NaN;
 const n=Number(text);
 return Number.isSafeInteger(n)&&n<=2147483647?n:Number.NaN;
};
let requestSeq=0;
const newRequestId=()=>{
 const c=globalThis.crypto as Partial<Crypto>|undefined;
 if(c?.randomUUID)return c.randomUUID();
 if(c?.getRandomValues){
  const b=new Uint8Array(16);c.getRandomValues(b);
  b[6]=(b[6]&0x0f)|0x40;b[8]=(b[8]&0x3f)|0x80;
  const h=[...b].map(x=>x.toString(16).padStart(2,'0')).join('');
  return `${h.slice(0,8)}-${h.slice(8,12)}-${h.slice(12,16)}-${h.slice(16,20)}-${h.slice(20)}`;
 }
 requestSeq=(requestSeq+1)&0xffff;
 return `00000000-0000-4000-8000-${String(Date.now()).padStart(8,'0').slice(-8)}${requestSeq.toString(16).padStart(4,'0')}`;
};
const labelOf=(map:Record<string,string>,value:string)=>map[value]??value;

/** Persisted exchange settlement, STP trade-capture and clearing-statement intake, explicit mappings, native observation promotion and reviewed futures booking (D527, D529). */
export function setupExchangeIntake(root:HTMLElement,o:{api:Api;snapshotId:()=>string;zone:()=>string;busy:()=>boolean}){
 let epoch=0,actionToken=0,activeTab:TabName='settlements',workspace:ExchangeIntakeWorkspace|undefined;
 let selectedSettlementId:string|undefined,selectedStatementId:string|undefined,selectedExecutionId:string|undefined;
 let reconciliation:ExchangeClearingReconciliationResult|undefined;
 let working=false;
 let syntheticDateValue='';
 let prefillMapping:{
  providerCode:string;exchangeCode:string;productCode:string;contractCode:string;maturityPeriod:string;
  instrumentKind:string;optionRight:string|null;strikePrice:string|null;
 }|undefined;
 let prefillAccountMapping:{
  providerCode:string;exchangeCode:string;clearingHouseCode:string;clearingFirmCode:string;accountCode:string;
 }|undefined;
 const tables=new Map<TableName,GridHandle>(),layouts=new Map<string,GridLayout>();

 root.replaceChildren();
 root.classList.add('exchange-intake');

 const intro=node('p','Raw exchange intake stays staged and never activates products, books trades or publishes closes on its own. Promoting a staged settlement writes a native observation; booking a staged STP future requires explicit account mapping and trade-booking authority.','exchange-intake-intro');
 const tiles=node('div',undefined,'exchange-intake-tiles');tiles.dataset.exchange='summary';
 const message=node('p',undefined,'exchange-intake-message');message.dataset.exchange='message';message.setAttribute('role','status');
 const syntheticBar=node('section',undefined,'exchange-intake-synthetic');syntheticBar.dataset.exchange='synthetic-bar';syntheticBar.hidden=true;
 const tabBar=node('div',undefined,'page-tabs exchange-intake-tabs');tabBar.setAttribute('role','tablist');
 const body=node('div',undefined,'exchange-intake-body');

 const tabs:readonly {id:TabName;label:string}[]=[
  {id:'settlements',label:'Settlements'},
  {id:'mappings',label:'Contract mappings'},
  {id:'executions',label:'Executions (STP)'},
  {id:'account-mappings',label:'Account mappings'},
  {id:'statements',label:'Clearing statements'},
  {id:'batches',label:'Intake batches'},
 ];
 const tabButtons=new Map<TabName,HTMLButtonElement>();
 for(const t of tabs){
  const btn=node('button',t.label,'side-panel-tab');
  btn.type='button';btn.setAttribute('role','tab');btn.dataset.exchangeTab=t.id;
  btn.onclick=()=>{if(isDisabled()||btn.hidden)return;activeTab=t.id;renderTabState();renderActiveTab();};
  tabButtons.set(t.id,btn);tabBar.append(btn);
 }

 root.append(intro,tiles,message,syntheticBar,tabBar,body);

 const isDisabled=()=>o.busy()||working;
 const formatTime=(iso:string)=>displayInstant(iso.replace(/(\.\d{3})\d+/,'$1'),o.zone());
 const canSeeStp=()=>Boolean(workspace?.canReadStp);
 const canSeeTrades=()=>Boolean(workspace?.canReadTrades);
 const canBook=()=>Boolean(workspace?.canBookTrades);

 function clearTable(name:TableName){
  const grid=tables.get(name);if(!grid)return;
  if(grid.ready())layouts.set(name,grid.layout());
  grid.destroy();tables.delete(name);
 }
 function clearAllTables(){for(const name of [...tables.keys()])clearTable(name);}

 function drawTable(
  name:TableName,parent:HTMLElement,title:string,headers:string[],keys:string[],
  rows:string[][],rowKeys:string[],numeric:number[],open?:(index:number)=>boolean,displayRows?:string[][]
 ){
  clearTable(name);
  const section=node('section',undefined,'exchange-intake-table');
  const host=node('div');host.dataset.exchangeTable=name;host.setAttribute('aria-label',title);
  section.append(node('h4',title),host);parent.append(section);
  tables.set(name,renderDataGrid(host,'exchange-intake-'+name,JSON.stringify([name,workspace?.catalogId,activeTab,selectedStatementId]),headers,rows,numeric,isDisabled,{
   keys,rowKeys,searchText:(displayRows??rows).map(r=>r.join(' ')),pageSize:rows.length>25?25:undefined,rowHeight:41,
   layout:layouts.get(name)??emptyGridLayout(),onLayout:next=>layouts.set(name,next),stretch:true,
   ...displayRows?{displayRows}:{},
   ...open?{onRowOpen:open,onRowSelect:open}:{}
  }));
 }

 function ensureVisibleTab(){
  if(activeTab==='executions'&&!canSeeStp())activeTab='settlements';
  if(activeTab==='account-mappings'&&!canSeeTrades())activeTab='settlements';
 }

 function renderTabState(){
  ensureVisibleTab();
  for(const [id,btn] of tabButtons){
   const visible=id==='executions'?canSeeStp():id==='account-mappings'?canSeeTrades():true;
   btn.hidden=!visible;
   const active=visible&&id===activeTab;
   btn.setAttribute('aria-selected',String(active));
   btn.classList.toggle('active',active);
   btn.disabled=isDisabled();
  }
 }

 function renderSummary(){
  tiles.replaceChildren();
  if(!workspace)return;
  const s=workspace.summary;
  const items:[string,string,string][]=[
   ['Batches',String(s.batchCount),'batches'],
   ['Staged settlements',String(s.settlementCount),'settlements'],
   ['Promoted',String(s.promotedCount),'promoted'],
   ['Contract mappings',String(s.mappingCount),'mappings'],
   ['Clearing statements',String(s.clearingStatementCount),'statements'],
  ];
  if(canSeeStp()){
   items.push(['STP executions',String(s.executionCount??workspace.executions?.length??0),'executions']);
  }
  if(canSeeTrades()){
   items.push(['Booked STP',String(s.bookedExecutionCount??0),'booked-executions']);
   items.push(['Account mappings',String(s.accountMappingCount??workspace.accountMappings?.length??0),'account-mappings']);
  }
  for(const [label,value,key] of items){
   const tile=node('div',undefined,'facility-tile');tile.dataset.exchangeTile=key;
   tile.append(node('span',label,'facility-tile-label'),node('strong',value,'facility-tile-value'));
   tiles.append(tile);
  }
 }

 function renderSyntheticBar(){
  syntheticBar.replaceChildren();
  if(!workspace||!workspace.syntheticImportEnabled||!workspace.canEdit){
   syntheticBar.hidden=true;return;
  }
  syntheticBar.hidden=false;
  const badge=node('p','Synthetic loopback proxy · invented offline fixtures · never live exchange data','exchange-intake-synthetic-badge');
  const controls=node('div',undefined,'exchange-intake-synthetic-controls');
  const dateLabel=node('label','Business date');
  const dateInput=node('input');dateInput.type='date';dateInput.dataset.exchange='synthetic-date';
  dateInput.value=syntheticDateValue||workspace.defaultBusinessDate;
  dateInput.oninput=()=>{syntheticDateValue=dateInput.value;};
  dateLabel.append(dateInput);

  const mkBtn=(label:string,key:string,handler:()=>Promise<void>)=>{
   const b=node('button',label,'secondary');b.type='button';b.dataset.exchange=key;b.disabled=isDisabled();
   b.onclick=()=>{if(!isDisabled())void handler();};
   return b;
  };
  const currentDate=()=>dateInput.value||workspace!.defaultBusinessDate;

  controls.append(
   dateLabel,
   mkBtn('Import CME Rev 1','import-cme-1',()=>runAction('Importing synthetic CME settlements (Rev 1)…',async()=>{
    const res=await o.api<{insertedCount:number;duplicateCount:number;replayed:boolean}>('exchange-intake/synthetic/settlements',{
     requestId:newRequestId(),snapshotId:o.snapshotId(),venue:'CME',businessDate:currentDate(),role:'DailySettlement',revisionNumber:1});
    return `CME Rev 1 imported (${res.insertedCount} new, ${res.duplicateCount} unchanged).`;
   })),
   mkBtn('Import CME Rev 2 correction','import-cme-2',()=>runAction('Importing synthetic CME settlement correction (Rev 2)…',async()=>{
    const res=await o.api<{insertedCount:number;duplicateCount:number;replayed:boolean}>('exchange-intake/synthetic/settlements',{
     requestId:newRequestId(),snapshotId:o.snapshotId(),venue:'CME',businessDate:currentDate(),role:'DailySettlement',revisionNumber:2});
    return `CME Rev 2 correction imported (${res.insertedCount} new, ${res.duplicateCount} unchanged).`;
   })),
   mkBtn('Import ICE Rev 1','import-ice-1',()=>runAction('Importing synthetic ICE settlement (Rev 1)…',async()=>{
    const res=await o.api<{insertedCount:number;duplicateCount:number;replayed:boolean}>('exchange-intake/synthetic/settlements',{
     requestId:newRequestId(),snapshotId:o.snapshotId(),venue:'ICE',businessDate:currentDate(),role:'FinalContractSettlement',revisionNumber:1});
    return `ICE Rev 1 imported (${res.insertedCount} new, ${res.duplicateCount} unchanged).`;
   })),
   mkBtn('Import ICE Rev 2 correction','import-ice-2',()=>runAction('Importing synthetic ICE settlement correction (Rev 2)…',async()=>{
    const res=await o.api<{insertedCount:number;duplicateCount:number;replayed:boolean}>('exchange-intake/synthetic/settlements',{
     requestId:newRequestId(),snapshotId:o.snapshotId(),venue:'ICE',businessDate:currentDate(),role:'FinalContractSettlement',revisionNumber:2});
    return `ICE Rev 2 correction imported (${res.insertedCount} new, ${res.duplicateCount} unchanged).`;
   })),
   mkBtn('Import CME clearing statement','import-stmt-cme',()=>runAction('Importing synthetic CME clearing statement…',async()=>{
    const res=await o.api<{insertedCount:number;duplicateCount:number}>('exchange-intake/synthetic/clearing-statements',{
     requestId:newRequestId(),snapshotId:o.snapshotId(),venue:'CME',businessDate:currentDate(),revisionNumber:1,clearingFirmCode:'FCM-01',accountCode:'ACCT-01'});
    return `CME clearing statement imported (${res.insertedCount} new, ${res.duplicateCount} unchanged).`;
   })),
   mkBtn('Import ICE clearing statement','import-stmt-ice',()=>runAction('Importing synthetic ICE clearing statement…',async()=>{
    const res=await o.api<{insertedCount:number;duplicateCount:number}>('exchange-intake/synthetic/clearing-statements',{
     requestId:newRequestId(),snapshotId:o.snapshotId(),venue:'ICE',businessDate:currentDate(),revisionNumber:1,clearingFirmCode:'FCM-02',accountCode:'ACCT-ICE-01'});
    return `ICE clearing statement imported (${res.insertedCount} new, ${res.duplicateCount} unchanged).`;
   })),
   mkBtn('Import CME STP (Rev 1)','import-stp-cme-1',()=>runAction('Importing synthetic CME STP executions (FIXML Rev 1)…',async()=>{
    const res=await o.api<{insertedCount:number;duplicateCount:number}>('exchange-intake/synthetic/executions',{
     requestId:newRequestId(),snapshotId:o.snapshotId(),venue:'CME',tradeDate:currentDate(),revisionMode:'Initial'});
    return `CME STP Rev 1 imported (${res.insertedCount} new, ${res.duplicateCount} unchanged).`;
   })),
   mkBtn('Import CME STP (Rev 2)','import-stp-cme-2',()=>runAction('Importing synthetic CME STP amendment (FIXML Rev 2)…',async()=>{
    const res=await o.api<{insertedCount:number;duplicateCount:number}>('exchange-intake/synthetic/executions',{
     requestId:newRequestId(),snapshotId:o.snapshotId(),venue:'CME',tradeDate:currentDate(),revisionMode:'Amendment'});
    return `CME STP Rev 2 imported (${res.insertedCount} new, ${res.duplicateCount} unchanged).`;
   })),
   mkBtn('Import ICE STP (FIX 4.4)','import-stp-ice',()=>runAction('Importing synthetic ICE STP executions (FIX 4.4)…',async()=>{
    const res=await o.api<{insertedCount:number;duplicateCount:number}>('exchange-intake/synthetic/executions',{
     requestId:newRequestId(),snapshotId:o.snapshotId(),venue:'ICE',tradeDate:currentDate(),revisionMode:'Initial'});
    return `ICE STP imported (${res.insertedCount} new, ${res.duplicateCount} unchanged).`;
   })),
   mkBtn('Import Broker drop-copy','import-stp-broker',()=>runAction('Importing synthetic Broker JSON drop-copy…',async()=>{
    const res=await o.api<{insertedCount:number;duplicateCount:number}>('exchange-intake/synthetic/executions',{
     requestId:newRequestId(),snapshotId:o.snapshotId(),venue:'BROKER',tradeDate:currentDate(),revisionMode:'Initial'});
    return `Broker drop-copy imported (${res.insertedCount} new, ${res.duplicateCount} unchanged).`;
   }))
  );
  syntheticBar.append(badge,controls);
 }

 function renderActiveTab(){
  clearAllTables();body.replaceChildren();
  if(!workspace)return;
  ensureVisibleTab();
  if(activeTab==='settlements')renderSettlementsTab();
  else if(activeTab==='mappings')renderMappingsTab();
  else if(activeTab==='executions')renderExecutionsTab();
  else if(activeTab==='account-mappings')renderAccountMappingsTab();
  else if(activeTab==='statements')renderStatementsTab();
  else renderBatchesTab();
 }

 function renderSettlementsTab(){
  const list=workspace!.settlements;
  const detailHost=node('section',undefined,'exchange-intake-detail');detailHost.dataset.exchange='settlement-detail';
  if(!list.length){
   body.append(node('p','No exchange settlement revisions are visible in this context.','exchange-intake-empty'));
   return;
  }
  const rows=list.map(s=>[
   s.providerCode,s.exchangeCode,s.productCode,s.contractCode,s.maturityPeriod,s.businessDate,
   labelOf(roleLabels,s.role),String(s.revisionNumber),s.price,rawNum(s.previousRevisionPrice),rawNum(s.priceDelta),
   s.currencyCode,labelOf(provenanceLabels,s.provenanceKind),
   s.promotion?'Promoted':'Staged'
  ]);
  const displayRows=list.map(s=>[
   s.providerCode,s.exchangeCode,s.productCode,s.contractCode,s.maturityPeriod,s.businessDate,
   labelOf(roleLabels,s.role),String(s.revisionNumber),s.price,s.previousRevisionPrice??'—',s.priceDelta??'—',
   s.currencyCode,labelOf(provenanceLabels,s.provenanceKind),
   s.promotion?'Promoted':'Staged'
  ]);
  drawTable('settlements',body,'Staged settlement revisions',
   ['Provider','Exchange','Product','Contract','Maturity','Business date','Role','Rev','Price','Prev price','Delta','Currency','Provenance','Status'],
   ['provider','exchange','product','contract','maturity','date','role','rev','price','prev','delta','currency','provenance','status'],
   rows,list.map(s=>s.id),[7,8,9,10],index=>{
    selectedSettlementId=list[index].id;renderSettlementDetail(detailHost,list[index]);return true;
   },displayRows);
  body.append(detailHost);
  const current=list.find(s=>s.id===selectedSettlementId)??list[0];
  selectedSettlementId=current.id;
  renderSettlementDetail(detailHost,current);
 }

 function renderSettlementDetail(host:HTMLElement,s:ExchangeStagedSettlementView){
  host.replaceChildren();
  host.append(node('h3',`${s.providerCode} · ${s.exchangeCode} · ${s.contractCode} (Rev ${s.revisionNumber})`));
  const facts=node('dl',undefined,'exchange-intake-facts');
  const addFact=(dt:string,dd:string)=>{facts.append(node('dt',dt),node('dd',dd));};
  addFact('Business date',s.businessDate);
  addFact('Role / state',`${labelOf(roleLabels,s.role)} · ${s.publicationState}`);
  addFact('Price',`${s.price} ${s.currencyCode}/${s.quoteUnitCode}`);
  if(s.optionRight&&s.strikePrice)addFact('Option',`${s.optionRight} · strike ${s.strikePrice}`);
  if(s.previousRevisionPrice!==null)addFact('Previous revision',`${s.previousRevisionPrice} (Δ ${s.priceDelta})`);
  if(s.volume!==null||s.openInterest!==null)addFact('Volume / OI',`${s.volume??'—'} / ${s.openInterest??'—'}`);
  addFact('Provenance',`${labelOf(provenanceLabels,s.provenanceKind)} · ${s.connectorId}`);
  addFact('Document SHA-256',s.documentSha256);
  host.append(facts);

  if(s.promotion){
   const p=s.promotion;
   const promoBox=node('div',undefined,'exchange-intake-promoted');promoBox.dataset.exchange='promotion-receipt';
   promoBox.append(node('h4','Promoted native observation'));
   const pf=node('dl',undefined,'exchange-intake-facts');
   const addP=(dt:string,dd:string)=>{pf.append(node('dt',dt),node('dd',dd));};
   addP('Observation ID',p.observationId);
   addP('Series ID',p.seriesId);
   addP('Source',p.sourceCode);
   addP('Observed UTC',p.observedAtUtc);
   if(p.correctsObservationId)addP('Corrects observation',p.correctsObservationId);
   promoBox.append(pf);host.append(promoBox);
   return;
  }

  if(!workspace!.canEdit){
   host.append(node('p',workspace!.working?'Read-only identity: observation import permission is required to promote settlements.':'Historical context is read-only. Return to working data to promote settlements.','exchange-intake-note'));
   return;
  }

  const matchingMappings=workspace!.mappings.filter(m=>s.matchingMappingIds.includes(m.id));
  if(!matchingMappings.length){
   const box=node('div',undefined,'exchange-intake-action-box');
   box.append(node('p','No native contract mapping exists for this exchange contract yet. Save an explicit mapping first.'));
   const btn=node('button','Create mapping for this contract','secondary');btn.type='button';btn.dataset.exchange='prefill-mapping';btn.disabled=isDisabled();
   btn.onclick=()=>{
    prefillMapping={
     providerCode:s.providerCode,exchangeCode:s.exchangeCode,productCode:s.productCode,
     contractCode:s.contractCode,maturityPeriod:s.maturityPeriod,instrumentKind:s.instrumentKind,
     optionRight:s.optionRight,strikePrice:s.strikePrice
    };
    activeTab='mappings';renderTabState();renderActiveTab();
   };
   box.append(btn);host.append(box);return;
  }

  const form=node('form',undefined,'exchange-intake-form');form.dataset.exchange='promote-form';form.noValidate=true;
  form.append(node('h4','Promote to native observation'));
  const fields=node('div',undefined,'exchange-intake-fields');
  const mapLabel=node('label','Contract mapping');
  const mapSelect=node('select');mapSelect.dataset.exchange='promote-mapping';
  const seriesById=new Map(workspace!.seriesChoices.map(c=>[c.seriesId,c]));
  for(const m of matchingMappings){
   const ser=seriesById.get(m.seriesId);
   mapSelect.append(new Option(`Rev ${m.revision} → ${ser?ser.label:shortIdTag('Series ',m.seriesId)} (${m.sourceCode})`,m.id));
  }
  mapLabel.append(mapSelect);

  const obsLabel=node('label','Explicit UTC cut instant');
  const obsInput=node('input');obsInput.type='text';obsInput.dataset.exchange='promote-observed';
  obsInput.value=s.observedAtUtc??(s.businessDate===workspace!.defaultBusinessDate?workspace!.defaultObservedAtUtc:'');
  obsInput.placeholder=`${s.businessDate}T16:00:00Z`;
  obsLabel.append(obsInput);

  const submit=node('button','Promote to native observation');submit.type='submit';submit.dataset.exchange='promote-submit';submit.disabled=isDisabled();
  fields.append(mapLabel,obsLabel);
  form.append(fields,submit);
  form.onsubmit=event=>{
   event.preventDefault();if(isDisabled())return;
   const observedAtUtc=obsInput.value.trim();
   if(!observedAtUtc){message.textContent='Supply an explicit UTC cut instant before promoting.';return;}
   void runAction('Promoting staged settlement into native market observations…',async()=>{
    const res=await o.api<{observationId:string;correctsObservationId:string|null}>('exchange-intake/settlements/promote',{
     requestId:newRequestId(),snapshotId:o.snapshotId(),stagedSettlementId:s.id,mappingId:mapSelect.value,observedAtUtc});
    return res.correctsObservationId
     ?`Promoted correction observation ${res.observationId} (corrects ${res.correctsObservationId}).`
     :`Promoted native observation ${res.observationId}.`;
   });
  };
  host.append(form);
 }

 function renderMappingsTab(){
  const list=workspace!.mappings;
  const seriesById=new Map(workspace!.seriesChoices.map(c=>[c.seriesId,c]));
  if(list.length){
   drawTable('mappings',body,'Explicit exchange contract mappings',
    ['Provider','Exchange','Product','Contract','Maturity','Kind','Rev','Native series','Source'],
    ['provider','exchange','product','contract','maturity','kind','rev','series','source'],
    list.map(m=>[
     m.providerCode,m.exchangeCode,m.productCode,m.contractCode,m.maturityPeriod,
     m.optionRight&&m.strikePrice?`${m.instrumentKind} (${m.optionRight} ${m.strikePrice})`:m.instrumentKind,
     String(m.revision),seriesById.get(m.seriesId)?.label??shortIdTag('Series ',m.seriesId),m.sourceCode
    ]),
    list.map(m=>m.id),[6]);
  }else{
   body.append(node('p','No exchange contract mappings have been saved in this context yet.','exchange-intake-empty'));
  }

  if(!workspace!.canEdit)return;
  const form=node('form',undefined,'exchange-intake-form');form.dataset.exchange='mapping-form';form.noValidate=true;
  form.append(node('h4','Save exchange contract mapping'));
  const fields=node('div',undefined,'exchange-intake-fields');
  const mkInput=(label:string,key:string,initial:string,placeholder='')=>{
   const l=node('label',label),inp=node('input');inp.type='text';inp.dataset.exchange=key;inp.value=initial;
   if(placeholder)inp.placeholder=placeholder;
   l.append(inp);fields.append(l);return {label:l,input:inp};
  };
  const firstUnmapped=prefillMapping??workspace!.settlements.find(s=>!s.matchingMappingIds.length);
  const provider=mkInput('Provider code','map-provider',firstUnmapped?.providerCode??'','e.g. CME').input;
  const exchange=mkInput('Exchange code','map-exchange',firstUnmapped?.exchangeCode??'','e.g. NYMEX').input;
  const product=mkInput('Product code','map-product',firstUnmapped?.productCode??'','e.g. NG').input;
  const contract=mkInput('Contract code','map-contract',firstUnmapped?.contractCode??'','e.g. NG_202101').input;
  const maturity=mkInput('Maturity period','map-maturity',firstUnmapped?.maturityPeriod??'','YYYY-MM').input;

  const kindLabel=node('label','Instrument kind');
  const kindSel=node('select');kindSel.dataset.exchange='map-kind';
  for(const k of ['Future','FuturesOption','ClearedSwap'])kindSel.append(new Option(k,k));
  if(firstUnmapped?.instrumentKind)kindSel.value=firstUnmapped.instrumentKind;
  kindLabel.append(kindSel);fields.append(kindLabel);

  const optRightLabel=node('label','Option right');
  const optRightSel=node('select');optRightSel.dataset.exchange='map-option-right';
  for(const r of ['Call','Put'])optRightSel.append(new Option(r,r));
  if(firstUnmapped?.optionRight)optRightSel.value=firstUnmapped.optionRight;
  optRightLabel.append(optRightSel);fields.append(optRightLabel);

  const strikeField=mkInput('Strike price','map-strike-price',firstUnmapped?.strikePrice??'','e.g. 3.50');
  const syncOptionFields=()=>{
   const isOption=kindSel.value==='FuturesOption';
   optRightLabel.hidden=!isOption;
   strikeField.label.hidden=!isOption;
  };
  kindSel.onchange=syncOptionFields;
  syncOptionFields();

  const seriesLabel=node('label','Native quoted series');
  const seriesSel=node('select');seriesSel.dataset.exchange='map-series';
  for(const c of workspace!.seriesChoices)seriesSel.append(new Option(c.label,`${c.definitionRevisionId}|${c.seriesId}`));
  seriesLabel.append(seriesSel);fields.append(seriesLabel);

  const sourceLabel=node('label','Reference source');
  const sourceSel=node('select');sourceSel.dataset.exchange='map-source';
  for(const src of workspace!.sourceChoices)sourceSel.append(new Option(`${src.code} (${src.kind})`,src.code));
  sourceLabel.append(sourceSel);fields.append(sourceLabel);

  const expRev=mkInput('Expected revision','map-expected-revision','0').input;
  const submit=node('button','Save contract mapping');submit.type='submit';submit.dataset.exchange='mapping-save';submit.disabled=isDisabled();
  form.append(fields,submit);
  form.onsubmit=event=>{
   event.preventDefault();if(isDisabled())return;
   const [defRev,seriesId]=(seriesSel.value||'').split('|');
   const expectedRevision=parseNonNegInt(expRev.value.trim());
   if(!defRev||!seriesId||!Number.isInteger(expectedRevision)||expectedRevision<0){
    message.textContent='Select a native series and enter a non-negative integer expected revision.';return;
   }
   const isOption=kindSel.value==='FuturesOption';
   const strikeText=strikeField.input.value.trim();
   if(isOption&&!strikeText){
    message.textContent='Supply an explicit strike price for FuturesOption contract mappings.';return;
   }
   void runAction('Saving exchange contract mapping…',async()=>{
    const res=await o.api<{id:string;revision:number}>('exchange-intake/mappings/save',{
     requestId:newRequestId(),snapshotId:o.snapshotId(),expectedRevision,
     providerCode:provider.value.trim(),exchangeCode:exchange.value.trim(),productCode:product.value.trim(),
     contractCode:contract.value.trim(),maturityPeriod:maturity.value.trim(),instrumentKind:kindSel.value,
     optionRight:isOption?optRightSel.value:null,strikePrice:isOption?strikeText:null,
     definitionRevisionId:defRev,seriesId,sourceCode:sourceSel.value
    });
    prefillMapping=undefined;
    return `Saved contract mapping revision ${res.revision}.`;
   });
  };
  body.append(form);
 }

 function renderStatementsTab(){
  const list=workspace!.clearingStatements;
  const detailHost=node('section',undefined,'exchange-intake-detail');detailHost.dataset.exchange='statement-detail';
  if(!list.length){
   body.append(node('p','No external clearing statements are visible in this context.','exchange-intake-empty'));
   return;
  }
  drawTable('statements',body,'Persisted clearing statements',
   ['Clearing house','Firm','Account','Class','Statement ID','Rev','Business date','Provenance'],
   ['ch','firm','account','class','statement','rev','date','provenance'],
   list.map(cs=>[cs.clearingHouseCode,cs.clearingFirmCode,cs.accountCode,cs.accountClass,cs.statementId,String(cs.revisionNumber),cs.businessDate,labelOf(provenanceLabels,cs.provenanceKind)]),
   list.map(cs=>cs.id),[5],index=>{
    selectedStatementId=list[index].id;reconciliation=undefined;renderStatementDetail(detailHost,list[index]);return true;
   });
  body.append(detailHost);
  const current=list.find(cs=>cs.id===selectedStatementId)??list[0];
  selectedStatementId=current.id;
  renderStatementDetail(detailHost,current);
 }

 function renderStatementDetail(host:HTMLElement,cs:ExchangeClearingStatementView){
  clearTable('statement-positions');clearTable('statement-requirements');
  clearTable('reconcile-positions');clearTable('reconcile-margins');
  host.replaceChildren();
  host.append(node('h3',`${cs.clearingHouseCode} · ${cs.accountCode} · ${cs.statementId} (Rev ${cs.revisionNumber})`));
  const facts=node('dl',undefined,'exchange-intake-facts');
  const addF=(dt:string,dd:string)=>{facts.append(node('dt',dt),node('dd',dd));};
  addF('Clearing firm',cs.clearingFirmCode);
  addF('Account class',cs.accountClass);
  addF('Business date',cs.businessDate);
  addF('As-of',formatTime(cs.asOfUtc));
  addF('Source version',cs.sourceVersion);
  addF('Provenance',labelOf(provenanceLabels,cs.provenanceKind));
  addF('Document SHA-256',cs.documentSha256);
  host.append(facts);

  drawTable('statement-positions',host,'Statement positions',
   ['Exchange','Product','Contract','Maturity','Long lots','Short lots','Settle price','Currency','Variation margin'],
   ['exchange','product','contract','maturity','long','short','price','currency','vm'],
   cs.positions.map(p=>[p.exchangeCode,p.productCode,p.contractCode,p.maturityPeriod,p.longLots,p.shortLots,p.settlementPrice,p.currencyCode,rawNum(p.variationMarginAmount)]),
   cs.positions.map((p,i)=>`${p.contractCode}:${i}`),[4,5,6,8],undefined,
   cs.positions.map(p=>[p.exchangeCode,p.productCode,p.contractCode,p.maturityPeriod,p.longLots,p.shortLots,p.settlementPrice,p.currencyCode,p.variationMarginAmount??'—']));

  drawTable('statement-requirements',host,'Stated margin requirements',
   ['Component','Currency','Amount','Method','Program'],
   ['component','currency','amount','method','program'],
   cs.requirements.map(r=>[r.component,r.currencyCode,r.amount,r.methodCode,r.programCode??'—']),
   cs.requirements.map((r,i)=>`${r.component}:${r.currencyCode}:${i}`),[2]);

  const controls=node('div',undefined,'exchange-intake-reconcile-controls');controls.dataset.exchange='reconcile-controls';
  const resultHost=node('div',undefined,'exchange-intake-reconcile-result');resultHost.dataset.exchange='reconcile-result';

  if(workspace!.syntheticImportEnabled){
   const vmLabel=node('label','Assessed variation margin (leave blank to test CoverageIncomplete)');
   const vmInput=node('input');vmInput.type='text';vmInput.dataset.exchange='reconcile-vm';
   vmInput.value='';vmInput.placeholder='e.g. 1600.00';
   vmLabel.append(vmInput);
   const synthBtn=node('button','Reconcile via synthetic margin proxy','secondary');
   synthBtn.type='button';synthBtn.dataset.exchange='reconcile-synthetic';synthBtn.disabled=isDisabled();
   synthBtn.onclick=()=>{
    if(isDisabled())return;
    void runReconcile(resultHost,sid=>({
     snapshotId:sid,statementRecordId:cs.id,mode:'SyntheticMarginProxy',
     bookPositions:null,assessedRequirements:null,
     assessedVariationMargin:vmInput.value.trim()||null,
     useStatementPositionsForMarginProxy:true
    }));
   };
   controls.append(vmLabel,synthBtn);
  }
  const explicitBtn=node('button','Verify statement baseline via explicit inputs','secondary');
  explicitBtn.type='button';explicitBtn.dataset.exchange='reconcile-explicit';explicitBtn.disabled=isDisabled();
  explicitBtn.onclick=()=>{
   if(isDisabled())return;
   void runReconcile(resultHost,sid=>({
    snapshotId:sid,statementRecordId:cs.id,mode:'ExplicitInputs',
    bookPositions:cs.positions,assessedRequirements:cs.requirements,assessedVariationMargin:null
   }));
  };
  controls.append(explicitBtn);
  host.append(controls,resultHost);
  if(reconciliation&&reconciliation.statementRecordId===cs.id)renderReconciliation(resultHost,reconciliation);
 }

 async function runReconcile(resultHost:HTMLElement,buildPayload:(sid:string)=>Record<string,unknown>){
  const token=++actionToken,ticket=++epoch;working=true;sync();message.textContent='Running clearing statement reconciliation…';
  try{
   const sid=o.snapshotId();
   if(!sid){message.textContent='Select an active market context before reconciling clearing statements.';return;}
   const res=await o.api<ExchangeClearingReconciliationResult>('exchange-intake/clearing-statements/reconcile',buildPayload(sid));
   if(ticket!==epoch)return;
   reconciliation=res;
   message.textContent=`Reconciliation status: ${labelOf(reconciliationLabels,res.status)} (${labelOf(provenanceLabels,res.provenanceKind)}).`;
   renderReconciliation(resultHost,res);
  }catch(error){
   if(ticket===epoch)message.textContent=error instanceof Error?error.message:String(error);
  }finally{
   if(token===actionToken){working=false;sync();}
  }
 }

 function renderReconciliation(host:HTMLElement,res:ExchangeClearingReconciliationResult){
  clearTable('reconcile-positions');clearTable('reconcile-margins');
  host.replaceChildren();
  const statusLine=node('p',`Status: ${labelOf(reconciliationLabels,res.status)} · Provenance: ${labelOf(provenanceLabels,res.provenanceKind)}`,'exchange-intake-reconcile-status');
  statusLine.dataset.exchange='reconcile-status';statusLine.dataset.status=res.status;
  host.append(statusLine);

  const basisNote=node('p',
   res.positionBasis==='StatementReportedPositionsOnly'
    ?'Position basis: statement-reported positions only (synthetic margin proxy check; not compared against internal book positions).'
    :'Position basis: explicit caller-supplied inputs (baseline self-check from UI, or custom book positions via API).',
   res.positionBasis==='StatementReportedPositionsOnly'?'exchange-intake-synthetic-badge':'exchange-intake-note');
  basisNote.dataset.exchange='reconcile-position-basis';basisNote.dataset.basis=res.positionBasis;
  host.append(basisNote);

  if(res.marginProxySummary){
   const m=res.marginProxySummary;
   const mf=node('dl',undefined,'exchange-intake-facts');mf.dataset.exchange='reconcile-margin-summary';
   const addM=(dt:string,dd:string)=>{mf.append(node('dt',dt),node('dd',dd));};
   addM('Margin adapter',`${m.adapterId} · ${m.methodVersion}`);
   addM('Result kind',labelOf(provenanceLabels,m.resultKind));
   addM('Initial / Maintenance',`${m.initialMargin} / ${m.maintenanceMargin} ${m.currencyCode}`);
   addM('Total requirement',`${m.totalRequirement} ${m.currencyCode}`);
   addM('Output SHA-256',shortHash(m.outputSha256));
   host.append(mf);
  }

  drawTable('reconcile-positions',host,'Position reconciliation',
   ['Contract','Status','Stmt long','Stmt short','Book long','Book short','Stmt price','Book price','Stmt VM','Book VM'],
   ['contract','status','slong','sshort','blong','bshort','sprice','bprice','svm','bvm'],
   res.positionDifferences.map(p=>[p.contractKey,p.status,rawNum(p.statementLongLots),rawNum(p.statementShortLots),rawNum(p.bookLongLots),rawNum(p.bookShortLots),rawNum(p.statementPrice),rawNum(p.bookPrice),rawNum(p.statementVariationMargin),rawNum(p.bookVariationMargin)]),
   res.positionDifferences.map(p=>p.contractKey),[2,3,4,5,6,7,8,9],undefined,
   res.positionDifferences.map(p=>[p.contractKey,p.status,p.statementLongLots??'—',p.statementShortLots??'—',p.bookLongLots??'—',p.bookShortLots??'—',p.statementPrice??'—',p.bookPrice??'—',p.statementVariationMargin??'—',p.bookVariationMargin??'—']));

  drawTable('reconcile-margins',host,'Margin reconciliation',
   ['Component','Currency','Stated','Assessed','Variance','Matched','Coverage'],
   ['component','currency','stated','assessed','variance','matched','coverage'],
   res.marginDifferences.map(m=>[m.component,m.currencyCode,rawNum(m.statedAmount),rawNum(m.assessedAmount),rawNum(m.variance),m.matched?'Yes':'No',m.coverageComplete?'Complete':'Incomplete']),
   res.marginDifferences.map(m=>`${m.component}:${m.currencyCode}`),[2,3,4],undefined,
   res.marginDifferences.map(m=>[m.component,m.currencyCode,m.statedAmount??'—',m.assessedAmount??'—',m.variance??'—',m.matched?'Yes':'No',m.coverageComplete?'Complete':'Incomplete']));
 }

 function executionBookingStatus(e:ExchangeStagedExecutionView){
  if(e.booking)return 'Booked';
  if(e.streamBooked)return 'Stream booked';
  if(e.revisionNumber<e.highestVisibleRevision)return 'Superseded';
  if(e.status==='Cancelled'||e.status==='Bust')return 'Non-bookable';
  if(e.instrumentKind!=='Future')return 'Review only';
  return 'Staged';
 }

 function renderExecutionsTab(){
  const list=workspace!.executions??[];
  const detailHost=node('section',undefined,'exchange-intake-detail');detailHost.dataset.exchange='execution-detail';
  if(!list.length){
   body.append(node('p','No trade-capture STP executions are visible in this context.','exchange-intake-empty'));
   return;
  }
  const rows=list.map(e=>[
   e.providerCode,e.exchangeCode,e.executionId,String(e.revisionNumber),e.status,
   e.optionRight&&e.strikePrice?`${e.instrumentKind} (${e.optionRight} ${e.strikePrice})`:e.instrumentKind,
   e.productCode,e.contractCode,e.maturityPeriod,e.side,rawNum(e.quantityLots),rawNum(e.executionPrice),
   e.currencyCode,e.accountCode,e.clearingFirmCode,executionBookingStatus(e)
  ]);
  drawTable('executions',body,'Staged STP trade-capture executions',
   ['Provider','Exchange','Exec ID','Rev','Status','Kind','Product','Contract','Maturity','Side','Lots','Price','Currency','Account','Firm','Booking'],
   ['provider','exchange','execId','rev','status','kind','product','contract','maturity','side','lots','price','currency','account','firm','booking'],
   rows,list.map(e=>e.id),[3,10,11],index=>{
    selectedExecutionId=list[index].id;renderExecutionDetail(detailHost,list[index]);return true;
   });
  body.append(detailHost);
  const current=list.find(e=>e.id===selectedExecutionId)??list[0];
  selectedExecutionId=current.id;
  renderExecutionDetail(detailHost,current);
 }

 function renderExecutionDetail(host:HTMLElement,e:ExchangeStagedExecutionView){
  host.replaceChildren();
  host.append(node('h3',`${e.providerCode} · ${e.exchangeCode} · ${e.executionId} (Rev ${e.revisionNumber})`));
  const facts=node('dl',undefined,'exchange-intake-facts');
  const addF=(dt:string,dd:string)=>{facts.append(node('dt',dt),node('dd',dd));};
  addF('Trade date / Executed',`${e.tradeDate} · ${formatTime(e.executedAtUtc)}`);
  addF('Status / Revision',`${e.status} · Rev ${e.revisionNumber} of ${e.highestVisibleRevision}${e.supersedesExecutionId?` (supersedes ${e.supersedesExecutionId})`:''}`);
  addF('Instrument',`${e.instrumentKind} · ${e.productCode} · ${e.contractCode} (${e.maturityPeriod})${e.optionRight&&e.strikePrice?` · ${e.optionRight} ${e.strikePrice}`:''}`);
  addF('Economics',`${e.side} ${e.quantityLots} lots @ ${e.executionPrice} ${e.currencyCode}/${e.priceUnitCode}${e.positionEffect?` · ${e.positionEffect}`:''}`);
  addF('Clearing / Account',`${e.clearingHouseCode} · ${e.clearingFirmCode} · ${e.accountCode}`);
  if(e.executingBrokerCode||e.counterpartyCode)addF('External broker / Cpty',`${e.executingBrokerCode??'—'} / ${e.counterpartyCode??'—'}`);
  addF('Provenance',`${labelOf(provenanceLabels,e.provenanceKind)} · ${e.connectorId}`);
  addF('Document SHA-256',e.documentSha256);
  addF('Economic payload SHA-256',shortHash(e.economicPayloadSha256));
  host.append(facts);

  if(e.booking){
   const bk=e.booking;
   const box=node('div',undefined,'exchange-intake-promoted');box.dataset.exchange='booking-receipt';
   box.append(node('h4','Booked native futures trade'));
   const bf=node('dl',undefined,'exchange-intake-facts');
   const addB=(dt:string,dd:string)=>{bf.append(node('dt',dt),node('dd',dd));};
   addB('Trade ID',bk.tradeId);
   addB('Trade revision',String(bk.tradeRevision));
   addB('Book',bk.bookName);
   addB('Curve / Contract',`${bk.curveCode} · ${bk.contractId}`);
   addB('Signed lots / Price',`${bk.signedLots} lots @ ${bk.executionPrice}`);
   addB('Account mapping',bk.accountMappingId);
   box.append(bf);host.append(box);
   return;
  }

  if(!canSeeTrades()){
   host.append(node('p','Staging view only: trade-read and trade-booking authority are required to map external accounts or book native trades.','exchange-intake-note'));
   return;
  }
  if(!canBook()){
   host.append(node('p',workspace!.working?'Read-only identity: trade-booking permission is required to book staged executions.':'Historical context is read-only. Return to working data to book staged executions.','exchange-intake-note'));
   return;
  }
  if(e.streamBooked){
   host.append(node('p','Another revision of this external execution stream is already booked into a native trade. Use explicit native trade amendment for later revisions.','exchange-intake-note'));
   return;
  }
  if(e.revisionNumber<e.highestVisibleRevision){
   host.append(node('p',`This execution revision is superseded by revision ${e.highestVisibleRevision}. Review and book the latest revision instead.`,'exchange-intake-note'));
   return;
  }
  if(e.status!=='New'&&e.status!=='Amended'){
   host.append(node('p',`${e.status} executions cannot be booked into native trades.`,'exchange-intake-note'));
   return;
  }
  if(e.instrumentKind!=='Future'){
   host.append(node('p',`Reviewed STP booking currently supports native Future executions only (${e.instrumentKind} remains staged for review).`,'exchange-intake-note'));
   return;
  }

  const matchingAccounts=(workspace!.accountMappings??[]).filter(m=>e.matchingAccountMappingIds.includes(m.id));
  if(!matchingAccounts.length){
   const box=node('div',undefined,'exchange-intake-action-box');
   box.append(node('p','No external account-to-book mapping exists for this clearing house, firm and account yet. Save an explicit account mapping first.'));
   const btn=node('button','Create account mapping for this execution','secondary');
   btn.type='button';btn.dataset.exchange='prefill-account-mapping';btn.disabled=isDisabled();
   btn.onclick=()=>{
    prefillAccountMapping={
     providerCode:e.providerCode,exchangeCode:e.exchangeCode,clearingHouseCode:e.clearingHouseCode,
     clearingFirmCode:e.clearingFirmCode,accountCode:e.accountCode
    };
    activeTab='account-mappings';renderTabState();renderActiveTab();
   };
   box.append(btn);host.append(box);return;
  }

  const form=node('form',undefined,'exchange-intake-form');form.dataset.exchange='book-execution-form';form.noValidate=true;
  form.append(node('h4','Book native future'));
  const fields=node('div',undefined,'exchange-intake-fields');

  const acctLabel=node('label','External account mapping');
  const acctSel=node('select');acctSel.dataset.exchange='book-account-mapping';
  for(const m of matchingAccounts){
   acctSel.append(new Option(`Rev ${m.revision} → ${m.bookName} (${m.legalEntityCode} / ${m.counterpartyCode} / CB ${m.clearingBrokerCode})`,m.id));
  }
  acctLabel.append(acctSel);

  const contractLabel=node('label','Target native futures contract');
  const contractSel=node('select');contractSel.dataset.exchange='book-contract';
  contractSel.append(new Option('— Select native futures contract —',''));
  for(const c of workspace!.bookingDirectory?.futuresContracts??[]){
   contractSel.append(new Option(c.label,`${c.definitionRevisionId}|${c.curveCode}|${c.contractId}`));
  }
  contractLabel.append(contractSel);

  const memoLabel=node('label','Trade memo (optional)');
  const memoInput=node('input');memoInput.type='text';memoInput.dataset.exchange='book-memo';
  memoInput.placeholder=`STP ${e.providerCode}/${e.exchangeCode} ${e.executionId} rev ${e.revisionNumber}`;
  memoLabel.append(memoInput);

  const submit=node('button','Book native future');submit.type='submit';submit.dataset.exchange='book-execution-submit';submit.disabled=isDisabled();
  fields.append(acctLabel,contractLabel,memoLabel);
  form.append(fields,submit);
  form.onsubmit=event=>{
   event.preventDefault();if(isDisabled())return;
   const [defRev,curveCode,contractId]=(contractSel.value||'').split('|');
   if(!acctSel.value||!defRev||!curveCode||!contractId){
    message.textContent='Select an explicit account mapping and target native futures contract before booking.';return;
   }
   void runAction('Booking staged STP future into native trading ledger…',async()=>{
    const res=await o.api<{tradeId:string;bookName:string;signedLots:string;executionPrice:string}>('exchange-intake/executions/book',{
     requestId:newRequestId(),snapshotId:o.snapshotId(),stagedExecutionId:e.id,accountMappingId:acctSel.value,
     definitionRevisionId:defRev,curveCode,contractId,memo:memoInput.value.trim()||null
    });
    return `Booked native futures trade ${res.tradeId} in ${res.bookName} (${res.signedLots} lots @ ${res.executionPrice}).`;
   });
  };
  host.append(form);
 }

 function renderAccountMappingsTab(){
  const list=workspace!.accountMappings??[];
  if(list.length){
   drawTable('account-mappings',body,'External account-to-book mappings',
    ['Provider','Exchange','Clearing house','Clearing firm','Account','Rev','Book','Legal entity','Counterparty','Clearing broker','Executing broker'],
    ['provider','exchange','ch','firm','account','rev','book','entity','cpty','cb','eb'],
    list.map(m=>[
     m.providerCode,m.exchangeCode,m.clearingHouseCode,m.clearingFirmCode,m.accountCode,String(m.revision),
     `${m.bookName} (${m.portfolioName})`,`${m.legalEntityName} (v${m.legalEntityRevision})`,
     `${m.counterpartyName} (v${m.counterpartyRevision})`,`${m.clearingBrokerName} (v${m.clearingBrokerRevision})`,
     m.executingBrokerName?`${m.executingBrokerName} (v${m.executingBrokerRevision})`:'—'
    ]),
    list.map(m=>m.id),[5]);
  }else{
   body.append(node('p','No external account-to-book mappings have been saved in this context yet.','exchange-intake-empty'));
  }

  if(!canBook()||!workspace!.bookingDirectory)return;
  const dir=workspace!.bookingDirectory;
  const form=node('form',undefined,'exchange-intake-form');form.dataset.exchange='account-mapping-form';form.noValidate=true;
  form.append(node('h4','Save external account-to-book mapping'));
  const fields=node('div',undefined,'exchange-intake-fields');
  const mkInput=(label:string,key:string,initial:string,placeholder='')=>{
   const l=node('label',label),inp=node('input');inp.type='text';inp.dataset.exchange=key;inp.value=initial;
   if(placeholder)inp.placeholder=placeholder;
   l.append(inp);fields.append(l);return inp;
  };
  const src=prefillAccountMapping;
  const provider=mkInput('Provider code','acct-map-provider',src?.providerCode??'','e.g. CME');
  const exchange=mkInput('Exchange code','acct-map-exchange',src?.exchangeCode??'','e.g. NYMEX');
  const clearingHouse=mkInput('Clearing house','acct-map-clearing-house',src?.clearingHouseCode??'','e.g. CME_CLEARING');
  const clearingFirm=mkInput('Clearing firm','acct-map-clearing-firm',src?.clearingFirmCode??'','e.g. FCM-01');
  const account=mkInput('External account','acct-map-account',src?.accountCode??'','e.g. ACCT-01');

  const bookLabel=node('label','Internal book');
  const bookSel=node('select');bookSel.dataset.exchange='acct-map-book';
  bookSel.append(new Option('— Select book —',''));
  for(const b of dir.books)bookSel.append(new Option(`${b.name} (${b.portfolio})`,b.id));
  bookLabel.append(bookSel);fields.append(bookLabel);

  const entityLabel=node('label','Legal entity');
  const entitySel=node('select');entitySel.dataset.exchange='acct-map-entity';
  entitySel.append(new Option('— Select legal entity —',''));
  for(const le of dir.legalEntities)entitySel.append(new Option(`${le.name} (${le.code} · v${le.revision})`,`${le.id}|${le.revision}`));
  entityLabel.append(entitySel);fields.append(entityLabel);

  const cptyLabel=node('label','Counterparty');
  const cptySel=node('select');cptySel.dataset.exchange='acct-map-counterparty';
  cptySel.append(new Option('— Select counterparty —',''));
  for(const cp of dir.counterparties)cptySel.append(new Option(`${cp.name} (${cp.code} · v${cp.revision})`,`${cp.id}|${cp.revision}`));
  cptyLabel.append(cptySel);fields.append(cptyLabel);

  const cbLabel=node('label','Clearing broker');
  const cbSel=node('select');cbSel.dataset.exchange='acct-map-clearing-broker';
  cbSel.append(new Option('— Select clearing broker —',''));
  for(const cp of dir.counterparties)cbSel.append(new Option(`${cp.name} (${cp.code} · v${cp.revision})`,`${cp.id}|${cp.revision}`));
  cbLabel.append(cbSel);fields.append(cbLabel);

  const ebLabel=node('label','Executing broker (optional)');
  const ebSel=node('select');ebSel.dataset.exchange='acct-map-executing-broker';
  ebSel.append(new Option('— None —',''));
  for(const cp of dir.counterparties)ebSel.append(new Option(`${cp.name} (${cp.code} · v${cp.revision})`,`${cp.id}|${cp.revision}`));
  ebLabel.append(ebSel);fields.append(ebLabel);

  const expRev=mkInput('Expected revision','acct-map-expected-revision','0');
  const submit=node('button','Save account mapping');submit.type='submit';submit.dataset.exchange='account-mapping-save';submit.disabled=isDisabled();
  form.append(fields,submit);
  form.onsubmit=event=>{
   event.preventDefault();if(isDisabled())return;
   const expectedRevision=parseNonNegInt(expRev.value.trim());
   const [leId,leRev]=(entitySel.value||'').split('|');
   const [cpId,cpRev]=(cptySel.value||'').split('|');
   const [cbId,cbRev]=(cbSel.value||'').split('|');
   const [ebId,ebRev]=ebSel.value?ebSel.value.split('|'):['',''];
   if(!bookSel.value||!leId||!cpId||!cbId||!Number.isInteger(expectedRevision)||expectedRevision<0){
    message.textContent='Select an internal book, legal entity, counterparty, clearing broker and non-negative integer expected revision.';return;
   }
   void runAction('Saving external account-to-book mapping…',async()=>{
    const res=await o.api<{id:string;revision:number}>('exchange-intake/account-mappings/save',{
     requestId:newRequestId(),snapshotId:o.snapshotId(),expectedRevision,
     providerCode:provider.value.trim(),exchangeCode:exchange.value.trim(),
     clearingHouseCode:clearingHouse.value.trim(),clearingFirmCode:clearingFirm.value.trim(),accountCode:account.value.trim(),
     bookId:bookSel.value,legalEntityId:leId,legalEntityRevision:Number(leRev),
     counterpartyId:cpId,counterpartyRevision:Number(cpRev),
     clearingBrokerId:cbId,clearingBrokerRevision:Number(cbRev),
     executingBrokerId:ebId||null,executingBrokerRevision:ebRev?Number(ebRev):null
    });
    prefillAccountMapping=undefined;
    return `Saved external account mapping revision ${res.revision}.`;
   });
  };
  body.append(form);
 }

 function renderBatchesTab(){
  const list=workspace!.batches;
  if(!list.length){
   body.append(node('p','No exchange intake batches have been recorded in this context.','exchange-intake-empty'));
   return;
  }
  drawTable('batches',body,'Persisted exchange intake batches',
   ['Order','Connector','Provider','Kind','Provenance','Records','Completed','Request ID','Output SHA-256','Trading enabled'],
   ['order','connector','provider','kind','provenance','records','completed','request','sha','trading'],
   list.map(b=>[String(b.publicationOrder),b.connectorId,b.providerCode,b.intakeKind,labelOf(provenanceLabels,b.provenanceKind),String(b.recordCount),formatTime(b.completedAtUtc),shortIdTag('req_',b.requestId),shortHash(b.outputSha256),b.tradingEnabled?'Yes':'No']),
   list.map(b=>b.id),[0,5]);
 }

 async function runAction(progressText:string,work:()=>Promise<string>){
  const token=++actionToken,ticket=++epoch;working=true;sync();message.textContent=progressText;
  try{
   const summaryText=await work();
   if(ticket!==epoch)return;
   await loadInternal(summaryText);
  }catch(error){
   if(ticket===epoch)message.textContent=error instanceof Error?error.message:String(error);
  }finally{
   if(token===actionToken){working=false;sync();}
  }
 }

 async function loadInternal(afterMessage?:string){
  const ticket=++epoch;
  try{
   const sid=o.snapshotId();
   if(!sid){
    workspace=undefined;clearAllTables();tiles.replaceChildren();syntheticBar.hidden=true;body.replaceChildren();renderTabState();
    message.textContent='Select an active market context to read exchange intake.';return;
   }
   if(!afterMessage)message.textContent='Reading exchange intake…';
   const data=await o.api<ExchangeIntakeWorkspace>('exchange-intake?snapshotId='+encodeURIComponent(sid));
   if(ticket!==epoch)return;
   workspace=data;
   if(!syntheticDateValue)syntheticDateValue=data.defaultBusinessDate;
   reconciliation=undefined;
   renderSummary();
   renderSyntheticBar();
   renderTabState();
   renderActiveTab();
   const stpNote=data.canReadStp?`, ${data.summary.executionCount??0} STP executions`:'';
   message.textContent=afterMessage??(data.working
    ?`Loaded ${data.summary.settlementCount} staged settlement revisions${stpNote} and ${data.summary.clearingStatementCount} clearing statements.`
    :`Historical view (read-only) · ${data.summary.settlementCount} settlement revisions${stpNote} and ${data.summary.clearingStatementCount} clearing statements visible at this cutoff.`);
  }catch(error){
   if(ticket===epoch){
    workspace=undefined;clearAllTables();tiles.replaceChildren();syntheticBar.hidden=true;body.replaceChildren();renderTabState();
    message.textContent=error instanceof Error?error.message:String(error);
   }
  }
 }

 function refresh(){
  if(!workspace)return;
  renderSummary();
  renderSyntheticBar();
  renderTabState();
  renderActiveTab();
 }

 function sync(){
  const disabled=isDisabled();
  renderTabState();
  root.querySelectorAll<HTMLButtonElement|HTMLInputElement|HTMLSelectElement>('button,input,select').forEach(el=>{
   if(!el.closest('.standard-data-grid')&&!el.closest('.table-filters')&&!el.closest('.grid-column-filters'))el.disabled=disabled;
  });
 }

 function reset(){
  epoch++;actionToken++;working=false;activeTab='settlements';
  workspace=undefined;selectedSettlementId=undefined;selectedStatementId=undefined;selectedExecutionId=undefined;
  reconciliation=undefined;prefillMapping=undefined;prefillAccountMapping=undefined;syntheticDateValue='';
  clearAllTables();layouts.clear();
  tiles.replaceChildren();syntheticBar.replaceChildren();syntheticBar.hidden=true;body.replaceChildren();message.textContent='';
  renderTabState();
 }

 renderTabState();

 return {
  reset,
  refresh,
  async load(){await loadInternal();sync();},
  sync
 };
}
