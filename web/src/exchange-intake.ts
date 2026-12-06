import {renderDataGrid,emptyGridLayout,type GridHandle,type GridLayout} from './data-grid.js';
import {renderChart,clearChart} from './chart-view.js';
import {displayExactInstant,friendly} from './market-view.js';
import {zonedField} from './user-time.js';
import {userTime} from './user-time-display.js';
import {
 accountClassLabel,
 auditDetails,
 clearingMethodLabel,
 clearingProgramLabel,
 connectorLabel,
 executionPositionEffectLabel,
 executionStatusLabel,
 formatContractKeyLabel,
 instrumentKindLabel,
 intakeKindLabel,
 marginComponentLabel,
 marginResultKindLabel,
 positionReconciliationLabel,
 provenanceLabel,
 publicationStateLabel,
 reconciliationStatusLabel,
 settlementRoleLabel,
} from './display-labels.js';

type Api=<T>(path:string,body?:unknown)=>Promise<T>;

export type ExchangeTargetSeriesChoice={
 definitionRevisionId:string;seriesId:string;seriesCode:string;contractKind:string|null;futuresSeriesCode:string|null;
 curveCode:string|null;curveName:string|null;quoteCode:string;currencyCode:string;currencyDisplayCode:string;
 unitCode:string;unitSymbol:string;clearingIncrement:string;deliveryFrom:string|null;deliveryTo:string|null;label:string;
};
export type ExchangeTargetSourceChoice={code:string;kind:string;locator:string};
export type ExchangeIntakeSummary={
 batchCount:number;settlementCount:number;promotedCount:number;mappingCount:number;clearingStatementCount:number;
 executionCount?:number;bookedExecutionCount?:number;accountMappingCount?:number;followUpCount?:number;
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
export type ExchangeExecutionAmendmentView={
 id:string;outcome:'amended'|'unchanged';tradeId:string;tradeRevision:number;bookId:string;bookName:string;
 signedLots:string;executionPrice:string;reason:string;publicationOrder:number;
};
export type ExchangeStagedExecutionView={
 id:string;batchId:string;provenanceKind:string;connectorId:string;providerCode:string;exchangeCode:string;clearingHouseCode:string;
 executionId:string;revisionNumber:number;supersedesExecutionId:string|null;highestVisibleRevision:number;
 tradeDate:string;executedAtUtc:string;instrumentKind:string;productCode:string;contractCode:string;maturityPeriod:string;
 optionRight:string|null;strikePrice:string|null;side:string;quantityLots:string;executionPrice:string;currencyCode:string;
 priceUnitCode:string;positionEffect:string|null;accountCode:string;clearingFirmCode:string;
 executingBrokerCode:string|null;counterpartyCode:string|null;status:string;documentSha256:string;dedupKey:string;
 economicPayloadSha256:string;publicationOrder:number;streamBooked:boolean;booking:ExchangeExecutionBookingView|null;
 matchingAccountMappingIds:string[];followUp:'Amendment'|'Cancellation'|null;amendment:ExchangeExecutionAmendmentView|null;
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
 canReadStp?:boolean;canReadTrades?:boolean;canBookTrades?:boolean;canRunScenario?:boolean;canAmendTrades?:boolean;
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
 unvaluedBookPositions?:number;
 bookScopeLabel?:string|null;
};

type TabName='settlements'|'mappings'|'executions'|'account-mappings'|'statements'|'batches';
type TableName='settlements'|'mappings'|'executions'|'follow-ups'|'account-mappings'|'statements'|'batches'|'statement-positions'|'statement-requirements'|'reconcile-positions'|'reconcile-margins';
type RetainedImportKind='settlements'|'clearing-statements'|'executions:CmeFixml'|'executions:IceFix44'|'executions:BrokerDropCopyJson';

const node=<K extends keyof HTMLElementTagNameMap>(tag:K,text?:string,css?:string)=>{
 const n=document.createElement(tag);
 if(text!==undefined)n.textContent=text;
 if(css)n.className=css;
 return n;
};
const appendFact=(dl:HTMLDListElement,dt:string,dd:string|HTMLElement)=>{
 const value=node('dd');
 if(typeof dd==='string')value.textContent=dd;
 else value.append(dd);
 dl.append(node('dt',dt),value);
};
const shortIdTag=(prefix:string,id:string)=>`${prefix}${id.replaceAll('-','').slice(0,12)}`;
const rawNum=(value:string|null|undefined)=>value?value.replace(/^\+/,''):'';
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

const MAX_RETAINED_BYTES=1024*1024;
const retainedImportOptions:readonly {kind:RetainedImportKind;label:string;defaultProvider:string;providerLocked?:boolean;defaultFile:string;accept:string}[]=[
 {kind:'settlements',label:'Settlements (JSON feed)',defaultProvider:'CME',defaultFile:'settlements.json',accept:'.json,.txt'},
 {kind:'clearing-statements',label:'Clearing statements (JSON)',defaultProvider:'CME',defaultFile:'clearing-statement.json',accept:'.json,.txt'},
 {kind:'executions:CmeFixml',label:'STP executions · CME FIXML XML',defaultProvider:'CME',providerLocked:true,defaultFile:'cme-stp-executions.xml',accept:'.xml,.txt'},
 {kind:'executions:IceFix44',label:'STP executions · ICE FIX 4.4 (35=AE)',defaultProvider:'ICE',providerLocked:true,defaultFile:'ice-stp-executions.fix',accept:'.fix,.txt'},
 {kind:'executions:BrokerDropCopyJson',label:'STP executions · Broker JSON drop-copy',defaultProvider:'BROKER',defaultFile:'broker-drop-copy.json',accept:'.json,.txt'},
];

function buildFix44Frame(fields:[number,string][]){
 const soh='\u0001';
 const body=fields.map(([tag,val])=>`${tag}=${val}${soh}`).join('');
 const enc=new TextEncoder();
 const headerAndBody=`8=FIX.4.4${soh}9=${enc.encode(body).length}${soh}${body}`;
 let sum=0;for(const b of enc.encode(headerAndBody))sum=(sum+b)&0xff;
 return `${headerAndBody}10=${String(sum).padStart(3,'0')}${soh}`;
}

function nextMonthOf(isoDate:string){
 const m=/^(\d{4})-(\d{2})-\d{2}$/.exec(isoDate);
 if(!m)return {period:'2026-02',compact:'202602'};
 let y=Number(m[1]),mo=Number(m[2])+1;
 if(mo>12){mo=1;y++;}
 const mm=String(mo).padStart(2,'0');
 return {period:`${y}-${mm}`,compact:`${y}${mm}`};
}

function buildImportTemplate(kind:RetainedImportKind,businessDate:string,observedAtUtc:string):{fileName:string;providerCode:string;payload:string}{
 const biz=businessDate||'2026-01-15';
 const obs=observedAtUtc||`${biz}T16:00:00Z`;
 const compactDate=biz.replaceAll('-','');
 const next=nextMonthOf(biz);
 if(kind==='settlements'){
  return {
   fileName:`settlements-${biz}.json`,
   providerCode:'CME',
   payload:JSON.stringify({
    settlements:[{
     exchangeCode:'NYMEX',productCode:'SYN_NG',contractCode:`SYN_NG_${next.compact}`,maturityPeriod:next.period,
     instrumentKind:'Future',businessDate:biz,observedAtUtc:obs,role:'DailySettlement',publicationState:'Final',
     revisionNumber:1,price:'3.275',currencyCode:'USD',quoteUnitCode:'MMBtu',volume:'1400',openInterest:'12500'
    }]
   },null,2)
  };
 }
 if(kind==='clearing-statements'){
  return {
   fileName:`clearing-statement-${biz}.json`,
   providerCode:'CME',
   payload:JSON.stringify({
    statements:[{
     statementId:`STMT-OP-${compactDate}`,revisionNumber:1,clearingHouseCode:'CME_CLEARING',
     clearingFirmCode:'FCM-01',accountCode:'ACCT-01',accountClass:'CustomerSegregated',
     businessDate:biz,asOfUtc:obs,sourceVersion:'operator_upload_v1',
     positions:[{
      exchangeCode:'NYMEX',productCode:'SYN_NG',contractCode:`SYN_NG_${next.compact}`,maturityPeriod:next.period,
      instrumentKind:'Future',longLots:'10',shortLots:'0',settlementPrice:'3.275',currencyCode:'USD',variationMarginAmount:'1250.00'
     }],
     requirements:[
      {component:'InitialMargin',currencyCode:'USD',amount:'16500.00',methodCode:'SPAN',programCode:'HOUSE'},
      {component:'MaintenanceMargin',currencyCode:'USD',amount:'15000.00',methodCode:'SPAN',programCode:'HOUSE'},
      {component:'VariationMargin',currencyCode:'USD',amount:'1250.00',methodCode:'DAILY_MTM',programCode:'HOUSE'}
     ]
    }]
   },null,2)
  };
 }
 if(kind==='executions:CmeFixml'){
  return {
   fileName:`cme-stp-${biz}.xml`,
   providerCode:'CME',
   payload:`<FIXML>\n  <Batch Complete="true">\n    <TrdCaptRpt ExecID="OP-CME-${compactDate}-01" Rev="1" TransTyp="0" TrdDt="${biz}" TxnTm="${biz}T14:15:00Z" LastQty="5" LastPx="3.260" Ccy="USD" PxUOM="MMBtu" ClrHouse="CME_CLEARING">\n      <Instrmt Sym="SYN_NG" ID="SYN_NG_${next.compact}" Exch="NYMEX" SecTyp="FUT" MMY="${next.compact}" />\n      <RptSide Side="1" Acct="ACCT-01" PosEfct="O">\n        <Pty ID="FCM-01" R="4" />\n        <Pty ID="BRK-01" R="1" />\n      </RptSide>\n    </TrdCaptRpt>\n  </Batch>\n</FIXML>`
  };
 }
 if(kind==='executions:IceFix44'){
  return {
   fileName:`ice-stp-${biz}.fix`,
   providerCode:'ICE',
   payload:buildFix44Frame([
    [35,'AE'],[17,`OP-ICE-${compactDate}-01`],[571,'TR-OP-01'],[487,'0'],[75,compactDate],
    [60,`${compactDate}-15:05:00.000`],[55,'SYN_H'],[48,`SYN_H_${next.compact}`],[207,'IFED'],
    [9002,'ICE_CLEAR_EUROPE'],[167,'FUT'],[200,next.compact],[54,'1'],[32,'6'],[31,'3.185'],
    [15,'USD'],[996,'MMBtu'],[1,'ACCT-ICE-01'],[439,'FCM-02'],[77,'O']
   ])
  };
 }
 return {
  fileName:`broker-drop-copy-${biz}.json`,
  providerCode:'BROKER',
  payload:JSON.stringify({
   complete:true,
   executions:[{
    executionId:`OP-BRK-${compactDate}-01`,revisionNumber:1,tradeDate:biz,executedAtUtc:`${biz}T16:00:00Z`,
    exchangeCode:'SYNTH_EEX',clearingHouseCode:'SYNTH_ECC',instrumentKind:'Future',productCode:'SYN_DE_BASE',
    contractCode:`SYN_DE_BASE_${next.compact}`,maturityPeriod:next.period,side:'Buy',quantityLots:'2',
    executionPrice:'74.50',currencyCode:'EUR',priceUnitCode:'MWh',positionEffect:'Open',
    accountCode:'ACCT-EU-01',clearingFirmCode:'FCM-09',executingBrokerCode:'BRK-EU-01',status:'New'
   }]
  },null,2)
 };
}

/** Persisted exchange settlement, STP trade-capture and clearing-statement intake, explicit mappings, native observation promotion and reviewed futures booking (D527, D529, D532). */
export function setupExchangeIntake(root:HTMLElement,o:{api:Api;snapshotId:()=>string;zone:()=>string;busy:()=>boolean;openInMargin?:(statement:ExchangeClearingStatementView)=>void|Promise<void>}){
 let epoch=0,actionToken=0,activeTab:TabName='settlements',workspace:ExchangeIntakeWorkspace|undefined;
 let selectedSettlementId:string|undefined,selectedStatementId:string|undefined,selectedExecutionId:string|undefined,selectedBatchId:string|undefined;
 let editingMapping:ExchangeContractMappingView|undefined;
 let editingAccountMapping:ExchangeAccountMappingView|undefined;
 let reconciliation:ExchangeClearingReconciliationResult|undefined;
 let working=false;
 let syntheticDateValue='';
 let importKind:RetainedImportKind='settlements';
 let importProvider='CME';
 let importFileName='';
 let importPayload='';
 let importFileNote='';
 let prefillMapping:{
  providerCode:string;exchangeCode:string;productCode:string;contractCode:string;maturityPeriod:string;
  instrumentKind:string;optionRight:string|null;strikePrice:string|null;
 }|undefined;
 let prefillAccountMapping:{
  providerCode:string;exchangeCode:string;clearingHouseCode:string;clearingFirmCode:string;accountCode:string;
 }|undefined;
 const tables=new Map<TableName,GridHandle>(),layouts=new Map<string,GridLayout>();
 const chartHosts=new Set<HTMLElement>();

 root.replaceChildren();
 root.classList.add('exchange-intake');

 const intro=node('p','Raw exchange intake stays staged and never activates products, books trades or publishes closes on its own. Promoting a staged settlement writes a market observation; booking a staged execution requires an account mapping and trade-booking permission.','exchange-intake-intro');
 const tiles=node('div',undefined,'exchange-intake-tiles');tiles.dataset.exchange='summary';
 const message=node('p',undefined,'exchange-intake-message');message.dataset.exchange='message';message.setAttribute('role','status');
 const importerPanel=node('details',undefined,'exchange-importer-card');importerPanel.dataset.exchange='file-importer';importerPanel.hidden=true;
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

 root.append(intro,tiles,message,importerPanel,syntheticBar,tabBar,body);

 const isDisabled=()=>o.busy()||working;
 const formatTime=(iso:string)=>displayExactInstant(iso,o.zone());
 const canSeeStp=()=>Boolean(workspace?.canReadStp);
 const canSeeTrades=()=>Boolean(workspace?.canReadTrades);
 const canBook=()=>Boolean(workspace?.canBookTrades);
 const canAmend=()=>Boolean(workspace?.canAmendTrades);

 function clearTable(name:TableName){
  const grid=tables.get(name);if(!grid)return;
  if(grid.ready())layouts.set(name,grid.layout());
  grid.destroy();tables.delete(name);
 }
 function clearAllTables(){for(const name of [...tables.keys()])clearTable(name);}
 function clearAllCharts(){for(const h of chartHosts)clearChart(h);chartHosts.clear();}

 function drawTable(
  name:TableName,parent:HTMLElement,title:string,headers:string[],keys:string[],
  rows:string[][],rowKeys:string[],numeric:number[],open?:(index:number)=>boolean,displayRows?:string[][]
 ){
  clearTable(name);
  const section=node('section',undefined,'exchange-intake-table');
  const host=node('div');host.dataset.exchangeTable=name;host.setAttribute('aria-label',title);
  section.append(node('h4',title),host);parent.append(section);
  tables.set(name,renderDataGrid(host,'exchange-intake-'+name,JSON.stringify([name,workspace?.catalogId,activeTab,selectedStatementId,o.zone()]),headers,rows,numeric,isDisabled,{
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

 function renderImporterPanel(){
  const wasOpen=importerPanel.dataset.initialized==='1'?importerPanel.open:true;
  importerPanel.replaceChildren();
  if(!workspace||!workspace.canEdit){
   importerPanel.hidden=true;return;
  }
  importerPanel.hidden=false;
  importerPanel.dataset.initialized='1';
  importerPanel.open=wasOpen;

  const summary=node('summary',undefined,'exchange-importer-summary');
  const titleWrap=node('span',undefined,'exchange-importer-title');
  titleWrap.append(
   node('strong','Import exchange file or document'),
   node('span','Uploaded file · Duplicate-safe','exchange-importer-badge')
  );
  summary.append(titleWrap);

  const form=node('form',undefined,'exchange-importer-form');form.dataset.exchange='import-form';form.noValidate=true;
  form.append(node('p','Upload an exchange file (up to 1 MB) or paste the raw document text below to stage settlements, clearing statements, or trade executions.','exchange-intake-note'));

  const fields=node('div',undefined,'exchange-intake-fields');
  const kindLabel=node('label','Document kind');
  const kindSel=node('select');kindSel.dataset.exchange='import-kind';
  for(const opt of retainedImportOptions)kindSel.append(new Option(opt.label,opt.kind));
  kindSel.value=importKind;
  kindLabel.append(kindSel);

  const providerLabel=node('label','Provider code');
  const providerInput=node('input');providerInput.type='text';providerInput.dataset.exchange='import-provider';
  providerInput.placeholder='e.g. CME, ICE, BROKER';
  providerInput.value=importProvider;
  providerLabel.append(providerInput);

  const fileLabel=node('label','Document filename');
  const fileNameInput=node('input');fileNameInput.type='text';fileNameInput.dataset.exchange='import-filename';
  fileNameInput.placeholder='e.g. settlements-2026-01-15.json';
  fileNameInput.value=importFileName;
  fileNameInput.oninput=()=>{importFileName=fileNameInput.value;};
  fileLabel.append(fileNameInput);

  fields.append(kindLabel,providerLabel,fileLabel);

  const dropzone=node('div',undefined,'exchange-dropzone');dropzone.dataset.exchange='import-dropzone';
  const fileInput=node('input');fileInput.type='file';fileInput.dataset.exchange='import-file';
  fileInput.className='exchange-dropzone-input';
  const dropText=node('div',undefined,'exchange-dropzone-copy');
  const dropPrimary=node('strong','Drop an exchange file here or choose from disk');
  const dropMeta=node('span',importFileNote||'Accepts JSON, FIXML, or FIX 4.4 files (max 1 MB).','exchange-dropzone-meta');
  dropMeta.dataset.exchange='import-file-meta';
  dropText.append(dropPrimary,dropMeta);
  dropzone.append(dropText,fileInput);

  const payloadWrap=node('label',undefined,'exchange-importer-payload-label');
  const payloadHead=node('span',undefined,'exchange-importer-payload-head');
  payloadHead.append(node('span','Raw document content'));
  const templateBtn=node('button','Insert sample template','text-button');
  templateBtn.type='button';templateBtn.dataset.exchange='import-template';templateBtn.disabled=isDisabled();
  payloadHead.append(templateBtn);
  const payloadArea=node('textarea');payloadArea.rows=6;payloadArea.spellcheck=false;
  payloadArea.dataset.exchange='import-payload';
  payloadArea.placeholder='Drop a file above, paste a JSON / FIXML / FIX 4.4 document, or click "Insert sample template" to see the expected format.';
  payloadArea.value=importPayload;
  payloadArea.oninput=()=>{importPayload=payloadArea.value;};
  payloadWrap.append(payloadHead,payloadArea);

  const actions=node('div',undefined,'exchange-importer-actions');
  const submitBtn=node('button','Stage document');submitBtn.type='submit';submitBtn.dataset.exchange='import-submit';submitBtn.disabled=isDisabled();
  const clearBtn=node('button','Clear','secondary');clearBtn.type='button';clearBtn.dataset.exchange='import-clear';clearBtn.disabled=isDisabled();
  actions.append(submitBtn,clearBtn);

  const syncKindState=()=>{
   const opt=retainedImportOptions.find(x=>x.kind===kindSel.value)??retainedImportOptions[0];
   importKind=opt.kind;
   fileInput.accept=opt.accept;
   if(opt.providerLocked){
    importProvider=opt.defaultProvider;
    providerInput.value=opt.defaultProvider;
    providerInput.readOnly=true;
    providerInput.dataset.locked='true';
   }else{
    providerInput.readOnly=false;
    delete providerInput.dataset.locked;
    if(!providerInput.value.trim()){importProvider=opt.defaultProvider;providerInput.value=opt.defaultProvider;}
   }
   providerInput.disabled=isDisabled();
  };
  kindSel.onchange=()=>{
   const opt=retainedImportOptions.find(x=>x.kind===kindSel.value)??retainedImportOptions[0];
   importProvider=opt.defaultProvider;
   providerInput.value=opt.defaultProvider;
   syncKindState();
  };
  providerInput.oninput=()=>{if(!providerInput.readOnly)importProvider=providerInput.value;};
  syncKindState();

  const loadFile=async(file:File)=>{
   if(isDisabled())return;
   if(file.size>MAX_RETAINED_BYTES){
    message.textContent=`File "${file.name}" exceeds the 1 MB file size limit (${file.size.toLocaleString()} bytes).`;
    return;
   }
   const ticket=epoch;
   const text=await file.text();
   if(ticket!==epoch)return;
   importFileName=file.name;importPayload=text;
   importFileNote=`Loaded ${file.name} (${file.size.toLocaleString()} bytes) · ready to stage.`;
   fileNameInput.value=importFileName;payloadArea.value=importPayload;dropMeta.textContent=importFileNote;
   message.textContent=importFileNote;
  };
  fileInput.onchange=()=>{
   if(isDisabled())return;
   const f=fileInput.files?.[0];
   if(f)void loadFile(f);
  };
  dropzone.ondragover=event=>{event.preventDefault();if(!isDisabled())dropzone.classList.add('drag-over');};
  dropzone.ondragleave=()=>{dropzone.classList.remove('drag-over');};
  dropzone.ondrop=event=>{
   event.preventDefault();dropzone.classList.remove('drag-over');
   if(isDisabled())return;
   const f=event.dataTransfer?.files?.[0];
   if(f)void loadFile(f);
  };

  templateBtn.onclick=()=>{
   if(isDisabled())return;
   const tpl=buildImportTemplate(importKind,workspace!.defaultBusinessDate,workspace!.defaultObservedAtUtc);
   importFileName=tpl.fileName;importPayload=tpl.payload;
   if(!providerInput.readOnly){importProvider=tpl.providerCode;providerInput.value=tpl.providerCode;}
   importFileNote=`Inserted editable sample template (${tpl.fileName}) · review and edit before staging.`;
   fileNameInput.value=importFileName;payloadArea.value=importPayload;dropMeta.textContent=importFileNote;
   message.textContent=importFileNote;
  };

  clearBtn.onclick=()=>{
   if(isDisabled())return;
   importFileName='';importPayload='';importFileNote='';
   fileNameInput.value='';payloadArea.value='';fileInput.value='';
   dropMeta.textContent='Accepts JSON, FIXML, or FIX 4.4 files (max 1 MB).';
  };

  form.onsubmit=event=>{
   event.preventDefault();if(isDisabled())return;
   const providerCode=providerInput.value.trim();
   const fileName=fileNameInput.value.trim();
   const rawPayload=payloadArea.value;
   if(!providerCode){message.textContent='Enter a provider code before staging.';return;}
   if(!fileName){message.textContent='Enter a document filename before staging.';return;}
   if(!rawPayload.trim()){message.textContent='Drop a file or paste a document before staging.';return;}
   const byteLen=new TextEncoder().encode(rawPayload).length;
   if(byteLen>MAX_RETAINED_BYTES){message.textContent=`Document exceeds the 1 MB file size limit (${byteLen.toLocaleString()} bytes).`;return;}

   const kind=importKind;
   const requestId=newRequestId();
   void runAction(`Staging ${fileName}…`,async()=>{
    let endpoint='exchange-intake/import/settlements';
    let bodyPayload:Record<string,unknown>={requestId,providerCode,fileName,rawPayload};
    let targetTab:TabName='settlements';
    if(kind==='clearing-statements'){
     endpoint='exchange-intake/import/clearing-statements';
     targetTab='statements';
    }else if(kind.startsWith('executions:')){
     endpoint='exchange-intake/import/executions';
     const format=kind.slice('executions:'.length);
     bodyPayload={requestId,format,providerCode,fileName,rawPayload};
     targetTab=canSeeStp()?'executions':'batches';
    }
    const res=await o.api<{insertedCount?:number;duplicateCount?:number;replayed?:boolean}>(endpoint,bodyPayload);
    activeTab=targetTab;
    importFileNote=`Staged ${fileName} (${res.insertedCount??0} new, ${res.duplicateCount??0} unchanged).`;
    return `Staged ${fileName} (${res.insertedCount??0} new, ${res.duplicateCount??0} unchanged${res.replayed?', already recorded':''}).`;
   });
  };

  form.append(fields,dropzone,payloadWrap,actions);
  importerPanel.append(summary,form);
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
   items.push(['Changes after booking',String(s.followUpCount??0),'follow-ups']);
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
  const badge=node('p','Offline test data · simulated exchange files (not live market data)','exchange-intake-synthetic-badge');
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
   mkBtn('Import CME Rev 1','import-cme-1',()=>runAction('Importing test CME settlements (Rev 1)…',async()=>{
    const res=await o.api<{insertedCount:number;duplicateCount:number;replayed:boolean}>('exchange-intake/synthetic/settlements',{
     requestId:newRequestId(),snapshotId:o.snapshotId(),venue:'CME',businessDate:currentDate(),role:'DailySettlement',revisionNumber:1});
    return `CME Rev 1 imported (${res.insertedCount} new, ${res.duplicateCount} unchanged).`;
   })),
   mkBtn('Import CME Rev 2 correction','import-cme-2',()=>runAction('Importing test CME settlement correction (Rev 2)…',async()=>{
    const res=await o.api<{insertedCount:number;duplicateCount:number;replayed:boolean}>('exchange-intake/synthetic/settlements',{
     requestId:newRequestId(),snapshotId:o.snapshotId(),venue:'CME',businessDate:currentDate(),role:'DailySettlement',revisionNumber:2});
    return `CME Rev 2 correction imported (${res.insertedCount} new, ${res.duplicateCount} unchanged).`;
   })),
   mkBtn('Import ICE Rev 1','import-ice-1',()=>runAction('Importing test ICE settlement (Rev 1)…',async()=>{
    const res=await o.api<{insertedCount:number;duplicateCount:number;replayed:boolean}>('exchange-intake/synthetic/settlements',{
     requestId:newRequestId(),snapshotId:o.snapshotId(),venue:'ICE',businessDate:currentDate(),role:'FinalContractSettlement',revisionNumber:1});
    return `ICE Rev 1 imported (${res.insertedCount} new, ${res.duplicateCount} unchanged).`;
   })),
   mkBtn('Import ICE Rev 2 correction','import-ice-2',()=>runAction('Importing test ICE settlement correction (Rev 2)…',async()=>{
    const res=await o.api<{insertedCount:number;duplicateCount:number;replayed:boolean}>('exchange-intake/synthetic/settlements',{
     requestId:newRequestId(),snapshotId:o.snapshotId(),venue:'ICE',businessDate:currentDate(),role:'FinalContractSettlement',revisionNumber:2});
    return `ICE Rev 2 correction imported (${res.insertedCount} new, ${res.duplicateCount} unchanged).`;
   })),
   mkBtn('Import CME clearing statement','import-stmt-cme',()=>runAction('Importing test CME clearing statement…',async()=>{
    const res=await o.api<{insertedCount:number;duplicateCount:number}>('exchange-intake/synthetic/clearing-statements',{
     requestId:newRequestId(),snapshotId:o.snapshotId(),venue:'CME',businessDate:currentDate(),revisionNumber:1,clearingFirmCode:'FCM-01',accountCode:'ACCT-01'});
    return `CME clearing statement imported (${res.insertedCount} new, ${res.duplicateCount} unchanged).`;
   })),
   mkBtn('Import ICE clearing statement','import-stmt-ice',()=>runAction('Importing test ICE clearing statement…',async()=>{
    const res=await o.api<{insertedCount:number;duplicateCount:number}>('exchange-intake/synthetic/clearing-statements',{
     requestId:newRequestId(),snapshotId:o.snapshotId(),venue:'ICE',businessDate:currentDate(),revisionNumber:1,clearingFirmCode:'FCM-02',accountCode:'ACCT-ICE-01'});
    return `ICE clearing statement imported (${res.insertedCount} new, ${res.duplicateCount} unchanged).`;
   })),
   mkBtn('Import CME STP (Rev 1)','import-stp-cme-1',()=>runAction('Importing test CME STP executions (Rev 1)…',async()=>{
    const res=await o.api<{insertedCount:number;duplicateCount:number}>('exchange-intake/synthetic/executions',{
     requestId:newRequestId(),snapshotId:o.snapshotId(),venue:'CME',tradeDate:currentDate(),revisionMode:'Initial'});
    return `CME STP Rev 1 imported (${res.insertedCount} new, ${res.duplicateCount} unchanged).`;
   })),
   mkBtn('Import CME STP (Rev 2)','import-stp-cme-2',()=>runAction('Importing test CME STP amendment (Rev 2)…',async()=>{
    const res=await o.api<{insertedCount:number;duplicateCount:number}>('exchange-intake/synthetic/executions',{
     requestId:newRequestId(),snapshotId:o.snapshotId(),venue:'CME',tradeDate:currentDate(),revisionMode:'Amendment'});
    return `CME STP Rev 2 imported (${res.insertedCount} new, ${res.duplicateCount} unchanged).`;
   })),
   mkBtn('Import ICE STP (FIX 4.4)','import-stp-ice',()=>runAction('Importing test ICE STP executions (FIX 4.4)…',async()=>{
    const res=await o.api<{insertedCount:number;duplicateCount:number}>('exchange-intake/synthetic/executions',{
     requestId:newRequestId(),snapshotId:o.snapshotId(),venue:'ICE',tradeDate:currentDate(),revisionMode:'Initial'});
    return `ICE STP imported (${res.insertedCount} new, ${res.duplicateCount} unchanged).`;
   })),
   mkBtn('Import Broker drop-copy','import-stp-broker',()=>runAction('Importing test Broker drop-copy…',async()=>{
    const res=await o.api<{insertedCount:number;duplicateCount:number}>('exchange-intake/synthetic/executions',{
     requestId:newRequestId(),snapshotId:o.snapshotId(),venue:'BROKER',tradeDate:currentDate(),revisionMode:'Initial'});
    return `Broker drop-copy imported (${res.insertedCount} new, ${res.duplicateCount} unchanged).`;
   }))
  );
  syntheticBar.append(badge,controls);
 }

 function renderActiveTab(){
  clearAllCharts();clearAllTables();body.replaceChildren();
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
   settlementRoleLabel(s.role),String(s.revisionNumber),s.price,rawNum(s.previousRevisionPrice),rawNum(s.priceDelta),
   s.currencyCode,provenanceLabel(s.provenanceKind),
   s.promotion?'Promoted':'Staged'
  ]);
  const displayRows=list.map(s=>[
   s.providerCode,s.exchangeCode,s.productCode,s.contractCode,s.maturityPeriod,s.businessDate,
   settlementRoleLabel(s.role),String(s.revisionNumber),s.price,s.previousRevisionPrice??'—',s.priceDelta??'—',
   s.currencyCode,provenanceLabel(s.provenanceKind),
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
  appendFact(facts,'Business date',s.businessDate);
  appendFact(facts,'Role / state',`${settlementRoleLabel(s.role)} · ${publicationStateLabel(s.publicationState)}`);
  appendFact(facts,'Price',`${s.price} ${s.currencyCode}/${s.quoteUnitCode}`);
  if(s.observedAtUtc)appendFact(facts,'Feed cut time',userTime(s.observedAtUtc,o.zone()));
  if(s.optionRight&&s.strikePrice)appendFact(facts,'Option',`${s.optionRight} · strike ${s.strikePrice}`);
  if(s.previousRevisionPrice!==null)appendFact(facts,'Previous revision',`${s.previousRevisionPrice} (Δ ${s.priceDelta})`);
  if(s.volume!==null||s.openInterest!==null)appendFact(facts,'Volume / OI',`${s.volume??'—'} / ${s.openInterest??'—'}`);
  appendFact(facts,'Source',`${provenanceLabel(s.provenanceKind)} · ${connectorLabel(s.connectorId)}`);
  host.append(facts,auditDetails('Audit & technical details',[
   ['Connector ID',s.connectorId],
   ['Document SHA-256',s.documentSha256],
  ]));

  const seriesById=new Map(workspace!.seriesChoices.map(c=>[c.seriesId,c]));
  if(s.promotion){
   const p=s.promotion;
   const promoBox=node('div',undefined,'exchange-intake-promoted');promoBox.dataset.exchange='promotion-receipt';
   promoBox.append(node('h4','Published market observation'));
   const pf=node('dl',undefined,'exchange-intake-facts');
   appendFact(pf,'Market series',seriesById.get(p.seriesId)?.label??shortIdTag('Series ',p.seriesId));
   appendFact(pf,'Source',friendly(p.sourceCode));
   appendFact(pf,'Observed time',userTime(p.observedAtUtc,o.zone()));
   appendFact(pf,'Publication type',p.correctsObservationId?'Correction to earlier observation':'Initial observation');
   const auditRows:[string,string][]=[
    ['Observation ID',p.observationId],
    ['Series ID',p.seriesId],
   ];
   if(p.correctsObservationId)auditRows.push(['Corrects observation',p.correctsObservationId]);
   promoBox.append(pf,auditDetails('Observation audit IDs',auditRows));
   host.append(promoBox);
   return;
  }

  if(!workspace!.canEdit){
   host.append(node('p',workspace!.working?'Read-only account: market-data import permission is required to promote settlements.':'Historical view is read-only. Return to working data to promote settlements.','exchange-intake-note'));
   return;
  }

  const matchingMappings=workspace!.mappings.filter(m=>s.matchingMappingIds.includes(m.id));
  if(!matchingMappings.length){
   const box=node('div',undefined,'exchange-intake-action-box');
   box.append(node('p','No contract mapping exists for this exchange contract yet. Save an explicit mapping first.'));
   const btn=node('button','Create mapping for this contract','secondary');btn.type='button';btn.dataset.exchange='prefill-mapping';btn.disabled=isDisabled();
   btn.onclick=()=>{
    editingMapping=undefined;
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
  form.append(node('h4','Promote to market observation'));
  const fields=node('div',undefined,'exchange-intake-fields');
  const mapLabel=node('label','Contract mapping');
  const mapSelect=node('select');mapSelect.dataset.exchange='promote-mapping';
  for(const m of matchingMappings){
   const ser=seriesById.get(m.seriesId);
   mapSelect.append(new Option(`Rev ${m.revision} → ${ser?ser.label:shortIdTag('Series ',m.seriesId)} (${friendly(m.sourceCode)})`,m.id));
  }
  mapLabel.append(mapSelect);
  fields.append(mapLabel);

  let obsControl:ReturnType<typeof zonedField>|undefined;
  let obsInput:HTMLInputElement|undefined;
  if(s.observedAtUtc){
   const roWrap=node('div');roWrap.dataset.exchange='promote-observed-readonly';
   roWrap.append(node('span','Cut time (supplied by feed)','label'),userTime(s.observedAtUtc,o.zone()));
   fields.append(roWrap);
  }else{
   const obsLabel=node('label','Cut time');
   obsInput=node('input');obsInput.dataset.exchange='promote-observed';
   obsLabel.append(obsInput);
   obsControl=zonedField(obsInput,o.zone,o.api,{allowNow:true});
   if(s.businessDate===workspace!.defaultBusinessDate&&workspace!.defaultObservedAtUtc){
    obsControl.set(workspace!.defaultObservedAtUtc);
   }
   fields.append(obsLabel);
  }

  const submit=node('button','Promote to market observation');submit.type='submit';submit.dataset.exchange='promote-submit';submit.disabled=isDisabled();
  form.append(fields,submit);
  form.onsubmit=event=>{
   event.preventDefault();if(isDisabled())return;
   if(!s.observedAtUtc&&!obsInput?.value){message.textContent='Choose an explicit cut time before promoting.';return;}
   void runAction('Promoting staged settlement into market observations…',async()=>{
    const observedAtUtc=s.observedAtUtc??await obsControl!.instant();
    const res=await o.api<{observationId:string;correctsObservationId:string|null}>('exchange-intake/settlements/promote',{
     requestId:newRequestId(),snapshotId:o.snapshotId(),stagedSettlementId:s.id,mappingId:mapSelect.value,observedAtUtc});
    return res.correctsObservationId
     ?'Published settlement correction to market observations.'
     :'Published settlement price to market observations.';
   });
  };
  host.append(form);
 }

 function renderMappingsTab(){
  const list=workspace!.mappings;
  const seriesById=new Map(workspace!.seriesChoices.map(c=>[c.seriesId,c]));
  if(list.length){
   drawTable('mappings',body,'Explicit exchange contract mappings',
    ['Provider','Exchange','Product','Contract','Maturity','Kind','Rev','Market series','Source'],
    ['provider','exchange','product','contract','maturity','kind','rev','series','source'],
    list.map(m=>[
     m.providerCode,m.exchangeCode,m.productCode,m.contractCode,m.maturityPeriod,
     m.optionRight&&m.strikePrice?`${instrumentKindLabel(m.instrumentKind)} (${m.optionRight} ${m.strikePrice})`:instrumentKindLabel(m.instrumentKind),
     String(m.revision),seriesById.get(m.seriesId)?.label??shortIdTag('Series ',m.seriesId),friendly(m.sourceCode)
    ]),
    list.map(m=>m.id),[6],workspace!.canEdit?index=>{
     editingMapping=list[index];prefillMapping=undefined;renderActiveTab();return true;
    }:undefined);
  }else{
   body.append(node('p','No exchange contract mappings have been saved in this context yet.','exchange-intake-empty'));
  }

  if(!workspace!.canEdit)return;
  const form=node('form',undefined,'exchange-intake-form');form.dataset.exchange='mapping-form';form.noValidate=true;
  const formHead=node('div',undefined,'exchange-intake-action-box');
  formHead.append(node('h4',editingMapping?`Update contract mapping (revision ${editingMapping.revision})`:'New contract mapping'));
  if(editingMapping){
   const newBtn=node('button','Start new mapping','secondary');newBtn.type='button';newBtn.dataset.exchange='mapping-new';
   newBtn.onclick=()=>{editingMapping=undefined;prefillMapping=undefined;renderActiveTab();};
   formHead.append(newBtn);
  }
  form.append(formHead);
  const fields=node('div',undefined,'exchange-intake-fields');
  const mkInput=(label:string,key:string,initial:string,placeholder='')=>{
   const l=node('label',label),inp=node('input');inp.type='text';inp.dataset.exchange=key;inp.value=initial;
   if(placeholder)inp.placeholder=placeholder;
   l.append(inp);fields.append(l);return {label:l,input:inp};
  };
  const firstUnmapped=editingMapping??prefillMapping??workspace!.settlements.find(s=>!s.matchingMappingIds.length);
  const provider=mkInput('Provider code','map-provider',firstUnmapped?.providerCode??'','e.g. CME').input;
  const exchange=mkInput('Exchange code','map-exchange',firstUnmapped?.exchangeCode??'','e.g. NYMEX').input;
  const product=mkInput('Product code','map-product',firstUnmapped?.productCode??'','e.g. NG').input;
  const contract=mkInput('Contract code','map-contract',firstUnmapped?.contractCode??'','e.g. NG_202101').input;
  const maturity=mkInput('Maturity period','map-maturity',firstUnmapped?.maturityPeriod??'','YYYY-MM').input;

  const kindLabel=node('label','Instrument kind');
  const kindSel=node('select');kindSel.dataset.exchange='map-kind';
  for(const k of ['Future','FuturesOption','ClearedSwap'])kindSel.append(new Option(instrumentKindLabel(k),k));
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

  const seriesLabel=node('label','Market quoted series');
  const seriesSel=node('select');seriesSel.dataset.exchange='map-series';
  for(const c of workspace!.seriesChoices)seriesSel.append(new Option(c.label,`${c.definitionRevisionId}|${c.seriesId}`));
  if(editingMapping)seriesSel.value=`${editingMapping.definitionRevisionId}|${editingMapping.seriesId}`;
  seriesLabel.append(seriesSel);fields.append(seriesLabel);

  const sourceLabel=node('label','Reference source');
  const sourceSel=node('select');sourceSel.dataset.exchange='map-source';
  for(const src of workspace!.sourceChoices)sourceSel.append(new Option(`${friendly(src.code)} (${friendly(src.kind)})`,src.code));
  if(editingMapping)sourceSel.value=editingMapping.sourceCode;
  sourceLabel.append(sourceSel);fields.append(sourceLabel);

  const expectedRevision=editingMapping?.revision??0;
  const modeNote=node('p',editingMapping?`Updating revision ${expectedRevision} (select a row above to edit another mapping).`:'Creating a new mapping (click any saved row above to update an existing mapping).','exchange-intake-note');
  const submit=node('button',editingMapping?'Update contract mapping':'Save contract mapping');submit.type='submit';submit.dataset.exchange='mapping-save';submit.disabled=isDisabled();
  form.append(fields,modeNote,submit);
  form.onsubmit=event=>{
   event.preventDefault();if(isDisabled())return;
   const [defRev,seriesId]=(seriesSel.value||'').split('|');
   if(!defRev||!seriesId){
    message.textContent='Select a market series before saving.';return;
   }
   const isOption=kindSel.value==='FuturesOption';
   const strikeText=strikeField.input.value.trim();
   if(isOption&&!strikeText){
    message.textContent='Enter an explicit strike price for futures option contract mappings.';return;
   }
   void runAction('Saving exchange contract mapping…',async()=>{
    const res=await o.api<{id:string;revision:number}>('exchange-intake/mappings/save',{
     requestId:newRequestId(),snapshotId:o.snapshotId(),expectedRevision,
     providerCode:provider.value.trim(),exchangeCode:exchange.value.trim(),productCode:product.value.trim(),
     contractCode:contract.value.trim(),maturityPeriod:maturity.value.trim(),instrumentKind:kindSel.value,
     optionRight:isOption?optRightSel.value:null,strikePrice:isOption?strikeText:null,
     definitionRevisionId:defRev,seriesId,sourceCode:sourceSel.value
    });
    prefillMapping=undefined;editingMapping=undefined;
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
  drawTable('statements',body,'Clearing statements',
   ['Clearing house','Firm','Account','Account class','Statement','Rev','Business date','Source'],
   ['ch','firm','account','class','statement','rev','date','provenance'],
   list.map(cs=>[cs.clearingHouseCode,cs.clearingFirmCode,cs.accountCode,accountClassLabel(cs.accountClass),cs.statementId,String(cs.revisionNumber),cs.businessDate,provenanceLabel(cs.provenanceKind)]),
   list.map(cs=>cs.id),[5],index=>{
    selectedStatementId=list[index].id;reconciliation=undefined;renderStatementDetail(detailHost,list[index]);return true;
   });
  body.append(detailHost);
  const current=list.find(cs=>cs.id===selectedStatementId)??list[0];
  selectedStatementId=current.id;
  renderStatementDetail(detailHost,current);
 }

 function renderStatementDetail(host:HTMLElement,cs:ExchangeClearingStatementView){
  clearAllCharts();
  clearTable('statement-positions');clearTable('statement-requirements');
  clearTable('reconcile-positions');clearTable('reconcile-margins');
  host.replaceChildren();
  host.append(node('h3',`${cs.clearingHouseCode} · ${cs.accountCode} · ${cs.statementId} (Rev ${cs.revisionNumber})`));
  const facts=node('dl',undefined,'exchange-intake-facts');
  appendFact(facts,'Clearing firm',cs.clearingFirmCode);
  appendFact(facts,'Account class',accountClassLabel(cs.accountClass));
  appendFact(facts,'Business date',cs.businessDate);
  appendFact(facts,'As-of time',userTime(cs.asOfUtc,o.zone()));
  appendFact(facts,'Source',provenanceLabel(cs.provenanceKind));
  host.append(facts,auditDetails('Audit & technical details',[
   ['Source version',cs.sourceVersion],
   ['Document SHA-256',cs.documentSha256],
  ]));

  drawTable('statement-positions',host,'Statement positions',
   ['Exchange','Product','Contract','Maturity','Long lots','Short lots','Settle price','Currency','Variation margin'],
   ['exchange','product','contract','maturity','long','short','price','currency','vm'],
   cs.positions.map(p=>[p.exchangeCode,p.productCode,p.contractCode,p.maturityPeriod,p.longLots,p.shortLots,p.settlementPrice,p.currencyCode,rawNum(p.variationMarginAmount)]),
   cs.positions.map((p,i)=>`${p.contractCode}:${i}`),[4,5,6,8],undefined,
   cs.positions.map(p=>[p.exchangeCode,p.productCode,p.contractCode,p.maturityPeriod,p.longLots,p.shortLots,p.settlementPrice,p.currencyCode,p.variationMarginAmount??'—']));

  drawTable('statement-requirements',host,'Stated margin requirements',
   ['Component','Currency','Amount','Method','Program'],
   ['component','currency','amount','method','program'],
   cs.requirements.map(r=>[marginComponentLabel(r.component),r.currencyCode,r.amount,clearingMethodLabel(r.methodCode),r.programCode?clearingProgramLabel(r.programCode):'—']),
   cs.requirements.map((r,i)=>`${r.component}:${r.currencyCode}:${i}`),[2]);

  const resultHost=node('div',undefined,'exchange-intake-reconcile-result');resultHost.dataset.exchange='reconcile-result';

  if(canSeeTrades()){
   const internalPanel=node('section',undefined,'exchange-reconcile-internal');internalPanel.dataset.exchange='reconcile-internal-panel';
   internalPanel.append(node('h4','Reconcile against live internal futures books'));
   const internalFields=node('div',undefined,'exchange-intake-reconcile-controls');
   const bookLabel=node('label','Internal book scope');
   const bookSel=node('select');bookSel.dataset.exchange='reconcile-book';
   bookSel.append(new Option('All visible futures books',''));
   for(const b of workspace!.bookingDirectory?.books??[]){
    bookSel.append(new Option(`${b.name} (${b.portfolio})`,b.id));
   }
   bookLabel.append(bookSel);
   internalFields.append(bookLabel);

   let shockInput:HTMLInputElement|undefined;
   if(workspace!.canRunScenario){
    const shockLabel=node('label','Price shock fraction (optional — leave blank for positions only)');
    shockInput=node('input');shockInput.type='text';shockInput.dataset.exchange='reconcile-shock';
    shockInput.value='';shockInput.placeholder='e.g. 0.10';
    shockLabel.append(shockInput);
    internalFields.append(shockLabel);
   }

   const internalBtn=node('button','Reconcile against internal futures books');
   internalBtn.type='button';internalBtn.dataset.exchange='reconcile-internal-books';internalBtn.disabled=isDisabled();
   internalBtn.onclick=()=>{
    if(isDisabled())return;
    const selectedBook=bookSel.value;
    const shock=shockInput?.value.trim()||null;
    void runReconcile(resultHost,sid=>({
     snapshotId:sid,statementRecordId:cs.id,mode:'InternalBooks',
     bookPositions:null,assessedRequirements:null,assessedVariationMargin:null,
     useStatementPositionsForMarginProxy:false,
     bookIds:selectedBook?[selectedBook]:null,
     scenarioShockFraction:shock
    }));
   };
   internalFields.append(internalBtn);
   internalPanel.append(internalFields,node('p','Daily variation margin needs settlement evidence or an explicit assessment. Execution P&L is not used as variation margin.','exchange-intake-note'));
   host.append(internalPanel);
  }

  const controls=node('div',undefined,'exchange-intake-reconcile-controls');controls.dataset.exchange='reconcile-controls';

  if(workspace!.syntheticImportEnabled){
   const vmLabel=node('label','Assessed variation margin (optional — leave blank if not assessed)');
   const vmInput=node('input');vmInput.type='text';vmInput.dataset.exchange='reconcile-vm';
   vmInput.value='';vmInput.placeholder='e.g. 1600.00';
   vmLabel.append(vmInput);
   const synthBtn=node('button','Reconcile via simulated margin proxy','secondary');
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
  if(o.openInMargin&&workspace?.canReadTrades&&workspace?.canRunScenario){
   const openMarginBtn=node('button','Open in Risk → Margin','secondary');
   openMarginBtn.type='button';openMarginBtn.dataset.exchange='open-in-margin';openMarginBtn.disabled=isDisabled();
   openMarginBtn.onclick=()=>{if(!isDisabled())void o.openInMargin!(cs);};
   controls.append(openMarginBtn);
  }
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
   message.textContent=`Reconciliation status: ${reconciliationStatusLabel(res.status)} (${provenanceLabel(res.provenanceKind)}).`;
   const liveHost=resultHost.isConnected?resultHost:body.querySelector<HTMLElement>('[data-exchange="reconcile-result"]');
   if(liveHost&&liveHost.isConnected&&selectedStatementId===res.statementRecordId)renderReconciliation(liveHost,res);
  }catch(error){
   if(ticket===epoch)message.textContent=error instanceof Error?error.message:String(error);
  }finally{
   if(token===actionToken){working=false;sync();}
  }
 }

 function renderReconciliation(host:HTMLElement,res:ExchangeClearingReconciliationResult){
  clearAllCharts();
  clearTable('reconcile-positions');clearTable('reconcile-margins');
  host.replaceChildren();
  const statusLine=node('p',`Status: ${reconciliationStatusLabel(res.status)} · Source: ${provenanceLabel(res.provenanceKind)}`,'exchange-intake-reconcile-status');
  statusLine.dataset.exchange='reconcile-status';statusLine.dataset.status=res.status;
  host.append(statusLine);

  const basisText=res.positionBasis==='StatementReportedPositionsOnly'
   ?'Position basis: statement-reported positions only (simulated margin check; not compared against internal book positions).'
   :res.positionBasis==='InternalFuturesBooks'
    ?`Position basis: live internal futures books (${res.bookScopeLabel??'All visible books'})${res.unvaluedBookPositions?` · ${res.unvaluedBookPositions} unvalued internal position(s) excluded`:''}.`
    :'Position basis: margin inputs supplied for this check.';
  const basisNote=node('p',basisText,res.positionBasis==='StatementReportedPositionsOnly'?'exchange-intake-synthetic-badge':'exchange-intake-note');
  basisNote.dataset.exchange='reconcile-position-basis';basisNote.dataset.basis=res.positionBasis;
  host.append(basisNote);

  if(res.marginProxySummary){
   const m=res.marginProxySummary;
   const mf=node('dl',undefined,'exchange-intake-facts');mf.dataset.exchange='reconcile-margin-summary';
   appendFact(mf,'Margin model',clearingMethodLabel(m.adapterId));
   appendFact(mf,'Assessment type',marginResultKindLabel(m.resultKind));
   appendFact(mf,'Initial / Maintenance',`${m.initialMargin} / ${m.maintenanceMargin} ${m.currencyCode}`);
   appendFact(mf,'Total requirement',`${m.totalRequirement} ${m.currencyCode}`);
   host.append(mf,auditDetails('Margin calculation audit details',[
    ['Adapter ID',m.adapterId],
    ['Method version',m.methodVersion],
    ['Output SHA-256',m.outputSha256],
   ]));
  }

  if(res.marginDifferences.length||res.positionDifferences.length){
   const chartsWrap=node('div',undefined,'exchange-chart-grid');chartsWrap.dataset.exchange='reconcile-charts';
   host.append(chartsWrap);
   if(res.marginDifferences.length){
    const currencies=[...new Set(res.marginDifferences.map(m=>m.currencyCode))];
    for(const currency of currencies){
     const rowsForCcy=res.marginDifferences.filter(m=>m.currencyCode===currency);
     const chartHost=node('div',undefined,'exchange-chart-card');chartHost.dataset.exchange='reconcile-margin-chart';chartHost.dataset.currency=currency;
     chartsWrap.append(chartHost);chartHosts.add(chartHost);
     renderChart(chartHost,{
      title:currencies.length===1?'Stated vs Assessed Margin':`Stated vs Assessed Margin (${currency})`,
      subtitle:`${res.clearingHouseCode} · ${res.accountCode} · ${res.businessDate}`,
      axis:'category',categoryTitle:'Margin component',unit:currency,kind:'bar',
      series:[
       {name:'Stated (clearing statement)',points:rowsForCcy.map(m=>({x:`${marginComponentLabel(m.component)} (${m.currencyCode})`,y:m.statedAmount}))},
       {name:'Assessed',points:rowsForCcy.map(m=>({x:`${marginComponentLabel(m.component)} (${m.currencyCode})`,y:m.assessedAmount}))}
      ]
     });
    }
   }
   if(res.positionDifferences.length){
    const posChartHost=node('div',undefined,'exchange-chart-card');posChartHost.dataset.exchange='reconcile-position-chart';
    chartsWrap.append(posChartHost);chartHosts.add(posChartHost);
    renderChart(posChartHost,{
     title:'Statement vs Book Lots',
     subtitle:`${res.positionDifferences.length} contract(s) compared`,
     axis:'category',categoryTitle:'Contract',unit:'lots',kind:'bar',
     series:[
      {name:'Statement long',points:res.positionDifferences.map(p=>({x:p.contractKey,label:formatContractKeyLabel(p.contractKey),y:p.statementLongLots}))},
      {name:'Book long',points:res.positionDifferences.map(p=>({x:p.contractKey,label:formatContractKeyLabel(p.contractKey),y:p.bookLongLots}))},
      {name:'Statement short',points:res.positionDifferences.map(p=>({x:p.contractKey,label:formatContractKeyLabel(p.contractKey),y:p.statementShortLots}))},
      {name:'Book short',points:res.positionDifferences.map(p=>({x:p.contractKey,label:formatContractKeyLabel(p.contractKey),y:p.bookShortLots}))}
     ]
    });
   }
  }

  drawTable('reconcile-positions',host,'Position reconciliation',
   ['Contract','Status','Statement long','Statement short','Book long','Book short','Statement price','Book price','Statement VM','Book VM'],
   ['contract','status','slong','sshort','blong','bshort','sprice','bprice','svm','bvm'],
   res.positionDifferences.map(p=>[formatContractKeyLabel(p.contractKey),positionReconciliationLabel(p.status),rawNum(p.statementLongLots),rawNum(p.statementShortLots),rawNum(p.bookLongLots),rawNum(p.bookShortLots),rawNum(p.statementPrice),rawNum(p.bookPrice),rawNum(p.statementVariationMargin),rawNum(p.bookVariationMargin)]),
   res.positionDifferences.map(p=>p.contractKey),[2,3,4,5,6,7,8,9],undefined,
   res.positionDifferences.map(p=>[formatContractKeyLabel(p.contractKey),positionReconciliationLabel(p.status),p.statementLongLots??'—',p.statementShortLots??'—',p.bookLongLots??'—',p.bookShortLots??'—',p.statementPrice??'—',p.bookPrice??'—',p.statementVariationMargin??'—',p.bookVariationMargin??'—']));

  drawTable('reconcile-margins',host,'Margin reconciliation',
   ['Component','Currency','Stated','Assessed','Variance','Matched','Coverage'],
   ['component','currency','stated','assessed','variance','matched','coverage'],
   res.marginDifferences.map(m=>[marginComponentLabel(m.component),m.currencyCode,rawNum(m.statedAmount),rawNum(m.assessedAmount),rawNum(m.variance),m.matched?'Yes':'No',m.coverageComplete?'Complete':'Incomplete']),
   res.marginDifferences.map(m=>`${m.component}:${m.currencyCode}`),[2,3,4],undefined,
   res.marginDifferences.map(m=>[marginComponentLabel(m.component),m.currencyCode,m.statedAmount??'—',m.assessedAmount??'—',m.variance??'—',m.matched?'Yes':'No',m.coverageComplete?'Complete':'Incomplete']));
 }

 function executionBookingStatus(e:ExchangeStagedExecutionView){
  if(e.booking)return 'Booked';
  if(e.amendment)return e.amendment.outcome==='amended'?'Applied to trade':'No change to trade';
  if(e.followUp==='Amendment')return 'Change to review';
  if(e.followUp==='Cancellation')return 'Cancelled after booking';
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
  const changes=list.filter(e=>e.followUp);
  if(changes.length){
   drawTable('follow-ups',body,'Changes after booking',
    ['Provider','Exchange','Exec ID','Rev','Change','Side','Lots','Price','Account'],
    ['provider','exchange','execId','rev','change','side','lots','price','account'],
    changes.map(e=>[e.providerCode,e.exchangeCode,e.executionId,String(e.revisionNumber),
     e.followUp==='Amendment'?'Amendment to review':'Cancelled by the exchange',e.side,rawNum(e.quantityLots),rawNum(e.executionPrice),e.accountCode]),
    changes.map(e=>e.id),[3,6,7],index=>{
     selectedExecutionId=changes[index].id;renderExecutionDetail(detailHost,changes[index]);return true;
    });
  }
  const rows=list.map(e=>[
   e.providerCode,e.exchangeCode,e.executionId,String(e.revisionNumber),executionStatusLabel(e.status),
   e.optionRight&&e.strikePrice?`${instrumentKindLabel(e.instrumentKind)} (${e.optionRight} ${e.strikePrice})`:instrumentKindLabel(e.instrumentKind),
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
  appendFact(facts,'Trade date',e.tradeDate);
  appendFact(facts,'Execution time',userTime(e.executedAtUtc,o.zone()));
  appendFact(facts,'Status / Revision',`${executionStatusLabel(e.status)} · Rev ${e.revisionNumber} of ${e.highestVisibleRevision}${e.supersedesExecutionId?` (supersedes ${e.supersedesExecutionId})`:''}`);
  appendFact(facts,'Instrument',`${instrumentKindLabel(e.instrumentKind)} · ${e.productCode} · ${e.contractCode} (${e.maturityPeriod})${e.optionRight&&e.strikePrice?` · ${e.optionRight} ${e.strikePrice}`:''}`);
  appendFact(facts,'Economics',`${e.side} ${e.quantityLots} lots @ ${e.executionPrice} ${e.currencyCode}/${e.priceUnitCode}${e.positionEffect?` · ${executionPositionEffectLabel(e.positionEffect)}`:''}`);
  appendFact(facts,'Clearing / Account',`${e.clearingHouseCode} · ${e.clearingFirmCode} · ${e.accountCode}`);
  if(e.executingBrokerCode||e.counterpartyCode)appendFact(facts,'External broker / Counterparty',`${e.executingBrokerCode??'—'} / ${e.counterpartyCode??'—'}`);
  appendFact(facts,'Source',`${provenanceLabel(e.provenanceKind)} · ${connectorLabel(e.connectorId)}`);
  host.append(facts,auditDetails('Audit & technical details',[
   ['Connector ID',e.connectorId],
   ['Document SHA-256',e.documentSha256],
   ['Economic payload SHA-256',e.economicPayloadSha256],
  ]));

  if(e.booking){
   const bk=e.booking;
   const box=node('div',undefined,'exchange-intake-promoted');box.dataset.exchange='booking-receipt';
   box.append(node('h4','Booked futures trade'));
   const bf=node('dl',undefined,'exchange-intake-facts');
   const mappedContract=workspace!.bookingDirectory?.futuresContracts.find(c=>c.contractId===bk.contractId);
   const mappedAccount=(workspace!.accountMappings??[]).find(m=>m.id===bk.accountMappingId);
   appendFact(bf,'Book',bk.bookName);
   appendFact(bf,'Trade revision',String(bk.tradeRevision));
   appendFact(bf,'Contract',mappedContract?mappedContract.label:`${bk.curveCode} · ${shortIdTag('Contract ',bk.contractId)}`);
   appendFact(bf,'Signed lots / Price',`${bk.signedLots} lots @ ${bk.executionPrice}`);
   appendFact(bf,'Account mapping',mappedAccount?`${mappedAccount.clearingHouseCode} · ${mappedAccount.accountCode} (Rev ${mappedAccount.revision})`:shortIdTag('Mapping ',bk.accountMappingId));
   box.append(bf,auditDetails('Booking audit IDs',[
    ['Trade ID',bk.tradeId],
    ['Contract ID',bk.contractId],
    ['Account mapping ID',bk.accountMappingId],
   ]));
   host.append(box);
   return;
  }

  if(e.amendment){
   renderAmendmentReceipt(host,e.amendment);
   return;
  }
  if(!canSeeTrades()){
   host.append(node('p','Staging view only: trade-read and trade-booking authority are required to map external accounts or book trades.','exchange-intake-note'));
   return;
  }
  if(e.followUp==='Cancellation'){
   host.append(node('p','The exchange cancelled this execution after it was booked. Cancelling a booked trade is not supported yet; the booked trade is unchanged.','exchange-intake-note'));
   return;
  }
  if(e.followUp==='Amendment'){
   renderAmendmentForm(host,e);
   return;
  }
  if(!canBook()){
   host.append(node('p',workspace!.working?'Read-only account: trade-booking permission is required to book staged executions.':'Historical view is read-only. Return to working data to book staged executions.','exchange-intake-note'));
   return;
  }
  if(e.streamBooked){
   host.append(node('p','Another revision of this external execution stream is already booked into a trade. Its later revisions are listed under Changes after booking.','exchange-intake-note'));
   return;
  }
  if(e.revisionNumber<e.highestVisibleRevision){
   host.append(node('p',`This execution revision is superseded by revision ${e.highestVisibleRevision}. Review and book the latest revision instead.`,'exchange-intake-note'));
   return;
  }
  if(e.status!=='New'&&e.status!=='Amended'){
   host.append(node('p',`${executionStatusLabel(e.status)} executions cannot be booked into trades.`,'exchange-intake-note'));
   return;
  }
  if(e.instrumentKind!=='Future'){
   host.append(node('p',`Reviewed STP booking currently supports Future executions only (${instrumentKindLabel(e.instrumentKind)} remains staged for review).`,'exchange-intake-note'));
   return;
  }

  const matchingAccounts=(workspace!.accountMappings??[]).filter(m=>e.matchingAccountMappingIds.includes(m.id));
  if(!matchingAccounts.length){
   const box=node('div',undefined,'exchange-intake-action-box');
   box.append(node('p','No external account-to-book mapping exists for this clearing house, firm and account yet. Save an explicit account mapping first.'));
   const btn=node('button','Create account mapping for this execution','secondary');
   btn.type='button';btn.dataset.exchange='prefill-account-mapping';btn.disabled=isDisabled();
   btn.onclick=()=>{
    editingAccountMapping=undefined;
    prefillAccountMapping={
     providerCode:e.providerCode,exchangeCode:e.exchangeCode,clearingHouseCode:e.clearingHouseCode,
     clearingFirmCode:e.clearingFirmCode,accountCode:e.accountCode
    };
    activeTab='account-mappings';renderTabState();renderActiveTab();
   };
   box.append(btn);host.append(box);return;
  }

  const form=node('form',undefined,'exchange-intake-form');form.dataset.exchange='book-execution-form';form.noValidate=true;
  form.append(node('h4','Book future'));
  const fields=node('div',undefined,'exchange-intake-fields');

  const acctLabel=node('label','External account mapping');
  const acctSel=node('select');acctSel.dataset.exchange='book-account-mapping';
  for(const m of matchingAccounts){
   acctSel.append(new Option(`Rev ${m.revision} → ${m.bookName} (${m.legalEntityName} / ${m.counterpartyName} / CB ${m.clearingBrokerName})`,m.id));
  }
  acctLabel.append(acctSel);

  const contractLabel=node('label','Target futures contract');
  const contractSel=node('select');contractSel.dataset.exchange='book-contract';
  contractSel.append(new Option('— Select futures contract —',''));
  for(const c of workspace!.bookingDirectory?.futuresContracts??[]){
   contractSel.append(new Option(c.label,`${c.definitionRevisionId}|${c.curveCode}|${c.contractId}`));
  }
  contractLabel.append(contractSel);

  const memoLabel=node('label','Trade memo (optional)');
  const memoInput=node('input');memoInput.type='text';memoInput.dataset.exchange='book-memo';
  memoInput.placeholder=`STP ${e.providerCode}/${e.exchangeCode} ${e.executionId} rev ${e.revisionNumber}`;
  memoLabel.append(memoInput);

  const submit=node('button','Book future');submit.type='submit';submit.dataset.exchange='book-execution-submit';submit.disabled=isDisabled();
  fields.append(acctLabel,contractLabel,memoLabel);
  form.append(fields,submit);
  form.onsubmit=event=>{
   event.preventDefault();if(isDisabled())return;
   const [defRev,curveCode,contractId]=(contractSel.value||'').split('|');
   if(!acctSel.value||!defRev||!curveCode||!contractId){
    message.textContent='Select an explicit account mapping and target futures contract before booking.';return;
   }
   void runAction('Booking staged STP future into trading ledger…',async()=>{
    const res=await o.api<{tradeId:string;bookName:string;signedLots:string;executionPrice:string}>('exchange-intake/executions/book',{
     requestId:newRequestId(),snapshotId:o.snapshotId(),stagedExecutionId:e.id,accountMappingId:acctSel.value,
     definitionRevisionId:defRev,curveCode,contractId,memo:memoInput.value.trim()||null
    });
    return `Booked futures trade in ${res.bookName} (${res.signedLots} lots @ ${res.executionPrice}).`;
   });
  };
  host.append(form);
 }

 function streamRows(e:ExchangeStagedExecutionView){
  return (workspace!.executions??[]).filter(x=>x.providerCode===e.providerCode&&x.exchangeCode===e.exchangeCode&&x.executionId===e.executionId);
 }

 function renderAmendmentReceipt(host:HTMLElement,a:ExchangeExecutionAmendmentView){
  const box=node('div',undefined,'exchange-intake-promoted');box.dataset.exchange='amendment-receipt';
  box.append(node('h4',a.outcome==='amended'?'Applied to the booked trade':'Reviewed: no booked term changed'));
  const facts=node('dl',undefined,'exchange-intake-facts');
  appendFact(facts,'Book',a.bookName);
  appendFact(facts,'Trade version',a.outcome==='amended'?`${a.tradeRevision} (new)`:`${a.tradeRevision} (unchanged)`);
  appendFact(facts,'Signed lots / Price',`${a.signedLots} lots @ ${a.executionPrice}`);
  appendFact(facts,'Reason',a.reason);
  box.append(facts,auditDetails('Amendment audit IDs',[['Trade ID',a.tradeId],['Amendment ID',a.id]]));
  host.append(box);
 }

 function renderAmendmentForm(host:HTMLElement,e:ExchangeStagedExecutionView){
  const stream=streamRows(e);
  const booked=stream.find(x=>x.booking)?.booking;
  if(!booked){
   host.append(node('p','The booked revision of this execution is not in the current list, so this change cannot be reviewed here.','exchange-intake-note'));
   return;
  }
  const applied=stream.map(x=>x.amendment).filter(a=>a?.outcome==='amended').sort((a,b)=>b!.tradeRevision-a!.tradeRevision)[0];
  const contract=workspace!.bookingDirectory?.futuresContracts.find(c=>c.contractId===booked.contractId&&c.curveCode===booked.curveCode&&c.definitionRevisionId===booked.definitionRevisionId);
  const box=node('div',undefined,'exchange-intake-promoted');box.dataset.exchange='amendment-booked';
  box.append(node('h4','Booked trade as last recorded from the exchange'));
  const facts=node('dl',undefined,'exchange-intake-facts');
  appendFact(facts,'Book',applied?.bookName??booked.bookName);
  appendFact(facts,'Trade version',String(applied?.tradeRevision??booked.tradeRevision));
  appendFact(facts,'Signed lots / Price',`${applied?.signedLots??booked.signedLots} lots @ ${applied?.executionPrice??booked.executionPrice}`);
  appendFact(facts,'Contract',contract?contract.label:'Not in the current contract directory');
  appendFact(facts,'This revision',`${e.side} ${e.quantityLots} lots @ ${e.executionPrice} ${e.currencyCode}/${e.priceUnitCode}`);
  box.append(facts);host.append(box);
  if(!canAmend()){
   host.append(node('p',workspace!.working?'Read-only account: trade-amendment permission is required to apply this change.':'Historical view is read-only. Return to working data to apply this change.','exchange-intake-note'));
   return;
  }
  const matchingAccounts=(workspace!.accountMappings??[]).filter(m=>e.matchingAccountMappingIds.includes(m.id));
  if(!matchingAccounts.length){
   host.append(node('p','No external account-to-book mapping exists for this account. Save an explicit account mapping first.','exchange-intake-note'));
   return;
  }
  const form=node('form',undefined,'exchange-intake-form');form.dataset.exchange='amend-execution-form';form.noValidate=true;
  form.append(node('h4','Apply to the booked trade'),
   node('p','The booked trade keeps its contract, execution time and trade date. If nothing it books changes, the review is recorded without a new trade version.','exchange-intake-note'));
  const fields=node('div',undefined,'exchange-intake-fields');
  const acctLabel=node('label','External account mapping');
  const acctSel=node('select');acctSel.dataset.exchange='amend-account-mapping';
  for(const m of matchingAccounts)acctSel.append(new Option(`Rev ${m.revision} → ${m.bookName} (${m.legalEntityName} / ${m.counterpartyName} / CB ${m.clearingBrokerName})`,m.id));
  acctLabel.append(acctSel);
  const reasonLabel=node('label','Reason');
  const reasonInput=node('input');reasonInput.type='text';reasonInput.maxLength=500;reasonInput.dataset.exchange='amend-reason';
  reasonLabel.append(reasonInput);
  const memoLabel=node('label','Trade memo (optional)');
  const memoInput=node('input');memoInput.type='text';memoInput.dataset.exchange='amend-memo';
  memoInput.placeholder=`STP ${e.providerCode}/${e.exchangeCode} ${e.executionId} rev ${e.revisionNumber}`;
  memoLabel.append(memoInput);
  const submit=node('button','Apply amendment');submit.type='submit';submit.dataset.exchange='amend-execution-submit';submit.disabled=isDisabled();
  fields.append(acctLabel,reasonLabel,memoLabel);
  form.append(fields,submit);
  form.onsubmit=event=>{
   event.preventDefault();if(isDisabled())return;
   if(!acctSel.value||!reasonInput.value.trim()){
    message.textContent='Select an account mapping and state a reason before applying.';return;
   }
   void runAction('Applying the exchange revision to the booked trade…',async()=>{
    const res=await o.api<ExchangeExecutionAmendmentView&{outcome:'amended'|'unchanged'}>('exchange-intake/executions/amend',{
     requestId:newRequestId(),snapshotId:o.snapshotId(),stagedExecutionId:e.id,accountMappingId:acctSel.value,
     definitionRevisionId:booked.definitionRevisionId,curveCode:booked.curveCode,contractId:booked.contractId,reason:reasonInput.value.trim(),memo:memoInput.value.trim()||null
    });
    return res.outcome==='amended'
     ?`Amended the trade in ${res.bookName} to ${res.signedLots} lots @ ${res.executionPrice} (version ${res.tradeRevision}).`
     :`Recorded the review: no booked term changed (trade version ${res.tradeRevision}).`;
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
    list.map(m=>m.id),[5],canBook()&&workspace!.bookingDirectory?index=>{
     editingAccountMapping=list[index];prefillAccountMapping=undefined;renderActiveTab();return true;
    }:undefined);
  }else{
   body.append(node('p','No external account-to-book mappings have been saved in this context yet.','exchange-intake-empty'));
  }

  if(!canBook()||!workspace!.bookingDirectory)return;
  const dir=workspace!.bookingDirectory;
  const form=node('form',undefined,'exchange-intake-form');form.dataset.exchange='account-mapping-form';form.noValidate=true;
  const formHead=node('div',undefined,'exchange-intake-action-box');
  formHead.append(node('h4',editingAccountMapping?`Update account mapping (revision ${editingAccountMapping.revision})`:'New account-to-book mapping'));
  if(editingAccountMapping){
   const newBtn=node('button','Start new account mapping','secondary');newBtn.type='button';newBtn.dataset.exchange='account-mapping-new';
   newBtn.onclick=()=>{editingAccountMapping=undefined;prefillAccountMapping=undefined;renderActiveTab();};
   formHead.append(newBtn);
  }
  form.append(formHead);
  const fields=node('div',undefined,'exchange-intake-fields');
  const mkInput=(label:string,key:string,initial:string,placeholder='')=>{
   const l=node('label',label),inp=node('input');inp.type='text';inp.dataset.exchange=key;inp.value=initial;
   if(placeholder)inp.placeholder=placeholder;
   l.append(inp);fields.append(l);return inp;
  };
  const src=editingAccountMapping??prefillAccountMapping;
  const provider=mkInput('Provider code','acct-map-provider',src?.providerCode??'','e.g. CME');
  const exchange=mkInput('Exchange code','acct-map-exchange',src?.exchangeCode??'','e.g. NYMEX');
  const clearingHouse=mkInput('Clearing house','acct-map-clearing-house',src?.clearingHouseCode??'','e.g. CME_CLEARING');
  const clearingFirm=mkInput('Clearing firm','acct-map-clearing-firm',src?.clearingFirmCode??'','e.g. FCM-01');
  const account=mkInput('External account','acct-map-account',src?.accountCode??'','e.g. ACCT-01');

  const bookLabel=node('label','Internal book');
  const bookSel=node('select');bookSel.dataset.exchange='acct-map-book';
  bookSel.append(new Option('— Select book —',''));
  for(const b of dir.books)bookSel.append(new Option(`${b.name} (${b.portfolio})`,b.id));
  if(editingAccountMapping)bookSel.value=editingAccountMapping.bookId;
  bookLabel.append(bookSel);fields.append(bookLabel);

  const entityLabel=node('label','Legal entity');
  const entitySel=node('select');entitySel.dataset.exchange='acct-map-entity';
  entitySel.append(new Option('— Select legal entity —',''));
  for(const le of dir.legalEntities)entitySel.append(new Option(`${le.name} (${le.code} · v${le.revision})`,`${le.id}|${le.revision}`));
  if(editingAccountMapping)entitySel.value=`${editingAccountMapping.legalEntityId}|${editingAccountMapping.legalEntityRevision}`;
  entityLabel.append(entitySel);fields.append(entityLabel);

  const cptyLabel=node('label','Counterparty');
  const cptySel=node('select');cptySel.dataset.exchange='acct-map-counterparty';
  cptySel.append(new Option('— Select counterparty —',''));
  for(const cp of dir.counterparties)cptySel.append(new Option(`${cp.name} (${cp.code} · v${cp.revision})`,`${cp.id}|${cp.revision}`));
  if(editingAccountMapping)cptySel.value=`${editingAccountMapping.counterpartyId}|${editingAccountMapping.counterpartyRevision}`;
  cptyLabel.append(cptySel);fields.append(cptyLabel);

  const cbLabel=node('label','Clearing broker');
  const cbSel=node('select');cbSel.dataset.exchange='acct-map-clearing-broker';
  cbSel.append(new Option('— Select clearing broker —',''));
  for(const cp of dir.counterparties)cbSel.append(new Option(`${cp.name} (${cp.code} · v${cp.revision})`,`${cp.id}|${cp.revision}`));
  if(editingAccountMapping)cbSel.value=`${editingAccountMapping.clearingBrokerId}|${editingAccountMapping.clearingBrokerRevision}`;
  cbLabel.append(cbSel);fields.append(cbLabel);

  const ebLabel=node('label','Executing broker (optional)');
  const ebSel=node('select');ebSel.dataset.exchange='acct-map-executing-broker';
  ebSel.append(new Option('— None —',''));
  for(const cp of dir.counterparties)ebSel.append(new Option(`${cp.name} (${cp.code} · v${cp.revision})`,`${cp.id}|${cp.revision}`));
  if(editingAccountMapping?.executingBrokerId&&editingAccountMapping.executingBrokerRevision)
   ebSel.value=`${editingAccountMapping.executingBrokerId}|${editingAccountMapping.executingBrokerRevision}`;
  ebLabel.append(ebSel);fields.append(ebLabel);

  const expectedRevision=editingAccountMapping?.revision??0;
  const modeNote=node('p',editingAccountMapping?`Updating revision ${expectedRevision} (select a row above to edit another mapping).`:'Creating a new account mapping (click any saved row above to update an existing mapping).','exchange-intake-note');
  const submit=node('button',editingAccountMapping?'Update account mapping':'Save account mapping');submit.type='submit';submit.dataset.exchange='account-mapping-save';submit.disabled=isDisabled();
  form.append(fields,modeNote,submit);
  form.onsubmit=event=>{
   event.preventDefault();if(isDisabled())return;
   const [leId,leRev]=(entitySel.value||'').split('|');
   const [cpId,cpRev]=(cptySel.value||'').split('|');
   const [cbId,cbRev]=(cbSel.value||'').split('|');
   const [ebId,ebRev]=ebSel.value?ebSel.value.split('|'):['',''];
   if(!bookSel.value||!leId||!cpId||!cbId){
    message.textContent='Select an internal book, legal entity, counterparty and clearing broker before saving.';return;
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
    prefillAccountMapping=undefined;editingAccountMapping=undefined;
    return `Saved external account mapping revision ${res.revision}.`;
   });
  };
  body.append(form);
 }

 function renderBatchesTab(){
  const list=workspace!.batches;
  const detailHost=node('section',undefined,'exchange-intake-detail');detailHost.dataset.exchange='batch-detail';
  if(!list.length){
   body.append(node('p','No exchange intake batches have been recorded in this context.','exchange-intake-empty'));
   return;
  }
  drawTable('batches',body,'Exchange intake batches',
   ['Order','Source feed','Provider','Data type','Provenance','Records','Completed','Auto-trading enabled'],
   ['order','connector','provider','kind','provenance','records','completed','trading'],
   list.map(b=>[String(b.publicationOrder),connectorLabel(b.connectorId),b.providerCode,intakeKindLabel(b.intakeKind),provenanceLabel(b.provenanceKind),String(b.recordCount),formatTime(b.completedAtUtc),b.tradingEnabled?'Yes':'No']),
   list.map(b=>b.id),[0,5],index=>{
    selectedBatchId=list[index].id;renderBatchDetail(detailHost,list[index]);return true;
   });
  body.append(detailHost);
  const current=list.find(b=>b.id===selectedBatchId)??list[0];
  selectedBatchId=current.id;
  renderBatchDetail(detailHost,current);
 }

 function renderBatchDetail(host:HTMLElement,b:ExchangeIntakeBatchView){
  host.replaceChildren();
  host.append(node('h3',`${connectorLabel(b.connectorId)} · ${intakeKindLabel(b.intakeKind)} (#${b.publicationOrder})`));
  const facts=node('dl',undefined,'exchange-intake-facts');
  appendFact(facts,'Provider',b.providerCode);
  appendFact(facts,'Source',provenanceLabel(b.provenanceKind));
  appendFact(facts,'Records',String(b.recordCount));
  appendFact(facts,'Started',userTime(b.startedAtUtc,o.zone()));
  appendFact(facts,'Completed',userTime(b.completedAtUtc,o.zone()));
  appendFact(facts,'Auto-trading enabled',b.tradingEnabled?'Yes':'No');
  host.append(facts,auditDetails('Batch audit & technical details',[
   ['Connector ID',b.connectorId],
   ['Request ID',b.requestId],
   ['Input SHA-256',b.inputSha256],
   ['Output SHA-256',b.outputSha256],
  ]));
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
    workspace=undefined;clearAllCharts();clearAllTables();tiles.replaceChildren();importerPanel.replaceChildren();importerPanel.hidden=true;syntheticBar.hidden=true;body.replaceChildren();renderTabState();
    message.textContent='Select an active market context to read exchange intake.';return;
   }
   if(!afterMessage)message.textContent='Reading exchange intake…';
   const data=await o.api<ExchangeIntakeWorkspace>('exchange-intake?snapshotId='+encodeURIComponent(sid));
   if(ticket!==epoch)return;
   workspace=data;
   if(!syntheticDateValue)syntheticDateValue=data.defaultBusinessDate;
   reconciliation=undefined;
   renderSummary();
   renderImporterPanel();
   renderSyntheticBar();
   renderTabState();
   renderActiveTab();
   const stpNote=data.canReadStp?`, ${data.summary.executionCount??0} STP executions`:'';
   message.textContent=afterMessage??(data.working
    ?`Loaded ${data.summary.settlementCount} staged settlement revisions${stpNote} and ${data.summary.clearingStatementCount} clearing statements.`
    :`Historical view (read-only) · ${data.summary.settlementCount} settlement revisions${stpNote} and ${data.summary.clearingStatementCount} clearing statements visible at this cutoff.`);
  }catch(error){
   if(ticket===epoch){
    workspace=undefined;clearAllCharts();clearAllTables();tiles.replaceChildren();importerPanel.replaceChildren();importerPanel.hidden=true;syntheticBar.hidden=true;body.replaceChildren();renderTabState();
    message.textContent=error instanceof Error?error.message:String(error);
   }
  }
 }

 function refresh(){
  if(!workspace)return;
  renderSummary();
  renderImporterPanel();
  renderSyntheticBar();
  renderTabState();
  renderActiveTab();
 }

 function leave(){
  clearAllCharts();clearAllTables();
 }

 function sync(){
  const disabled=isDisabled();
  renderTabState();
  root.querySelectorAll<HTMLButtonElement|HTMLInputElement|HTMLSelectElement|HTMLTextAreaElement>('button,input,select,textarea').forEach(el=>{
   if(!el.closest('.standard-data-grid')&&!el.closest('.table-filters')&&!el.closest('.grid-column-filters'))el.disabled=disabled;
  });
 }

 function reset(){
  epoch++;actionToken++;working=false;activeTab='settlements';
  workspace=undefined;selectedSettlementId=undefined;selectedStatementId=undefined;selectedExecutionId=undefined;selectedBatchId=undefined;
  editingMapping=undefined;editingAccountMapping=undefined;
  reconciliation=undefined;prefillMapping=undefined;prefillAccountMapping=undefined;syntheticDateValue='';
  importKind='settlements';importProvider='CME';importFileName='';importPayload='';importFileNote='';
  delete importerPanel.dataset.initialized;
  clearAllCharts();clearAllTables();layouts.clear();
  tiles.replaceChildren();importerPanel.replaceChildren();importerPanel.hidden=true;syntheticBar.replaceChildren();syntheticBar.hidden=true;body.replaceChildren();message.textContent='';
  renderTabState();
 }

 renderTabState();

 return {
  reset,
  leave,
  refresh,
  async load(){await loadInternal();sync();},
  sync
 };
}
