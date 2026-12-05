import test from 'node:test';
import assert from 'node:assert/strict';
import {browserAvailable,browserTestTimeout,withBrowserPage} from './browser-page.mjs';

const workspaceFixture=(overrides={})=>({
 catalogId:'40000000-0000-0000-0000-000000000001',
 definitionRevisionId:'60000000-0000-0000-0000-000000000001',
 working:true,
 canEdit:true,
 syntheticImportEnabled:true,
 defaultBusinessDate:'2020-12-18',
 defaultObservedAtUtc:'2020-12-18T16:00:00.000000Z',
 summary:{batchCount:2,settlementCount:2,promotedCount:1,mappingCount:1,clearingStatementCount:1},
 mappings:[{
  id:'m-1',providerCode:'CME',exchangeCode:'NYMEX',productCode:'SYN_NG',contractCode:'SYN_NG_202101',
  maturityPeriod:'2021-01',instrumentKind:'Future',optionRight:null,strikePrice:null,revision:1,
  definitionRevisionId:'60000000-0000-0000-0000-000000000001',seriesId:'90000000-0000-0000-0000-000000000001',
  referenceCatalogId:'10000000-0000-0000-0000-000000000001',referenceRevisionId:'20000000-0000-0000-0000-000000000001',
  sourceCode:'fixture',publicationOrder:1
 }],
 batches:[{
  id:'b-1',connectorId:'cme_settlement_prices',providerCode:'CME',provenanceKind:'SyntheticProxy',
  intakeKind:'settlements',requestId:'11111111-1111-1111-1111-111111111111',
  startedAtUtc:'2020-12-18T16:00:00.000000Z',completedAtUtc:'2020-12-18T16:00:01.000000Z',
  inputSha256:'a'.repeat(64),outputSha256:'b'.repeat(64),documents:[],tradingEnabled:false,recordCount:2,publicationOrder:2
 }],
 settlements:[
  {
   id:'s-2',batchId:'b-1',provenanceKind:'SyntheticProxy',connectorId:'cme_settlement_prices',
   providerCode:'CME',exchangeCode:'NYMEX',productCode:'SYN_NG',contractCode:'SYN_NG_202101',
   maturityPeriod:'2021-01',instrumentKind:'Future',optionRight:null,strikePrice:null,
   businessDate:'2020-12-18',observedAtUtc:null,role:'daily_settlement',publicationState:'final',
   revisionNumber:2,price:'3.295',previousRevisionPrice:'3.275',priceDelta:'+0.02',
   currencyCode:'USD',quoteUnitCode:'MMBtu',volume:'1420',openInterest:'38000',
   documentSha256:'c'.repeat(64),publicationOrder:3,promotion:null,matchingMappingIds:['m-1']
  },
  {
   id:'s-1',batchId:'b-1',provenanceKind:'SyntheticProxy',connectorId:'cme_settlement_prices',
   providerCode:'CME',exchangeCode:'NYMEX',productCode:'SYN_NG',contractCode:'SYN_NG_202101',
   maturityPeriod:'2021-01',instrumentKind:'Future',optionRight:null,strikePrice:null,
   businessDate:'2020-12-18',observedAtUtc:null,role:'daily_settlement',publicationState:'final',
   revisionNumber:1,price:'3.275',previousRevisionPrice:null,priceDelta:null,
   currencyCode:'USD',quoteUnitCode:'MMBtu',volume:'1420',openInterest:'38000',
   documentSha256:'d'.repeat(64),publicationOrder:2,
   promotion:{id:'p-1',mappingId:'m-1',observationId:'obs-1',definitionRevisionId:'60000000-0000-0000-0000-000000000001',seriesId:'90000000-0000-0000-0000-000000000001',sourceCode:'fixture',observedAtUtc:'2020-12-18T16:00:00.000000Z',correctsObservationId:null,publicationOrder:3},
   matchingMappingIds:['m-1']
  }
 ],
 clearingStatements:[{
  id:'cs-1',batchId:'b-1',provenanceKind:'SyntheticProxy',connectorId:'cme_clearing_statements',
  statementId:'CME-STMT-20201218-01',revisionNumber:1,predecessorStatementId:null,
  clearingHouseCode:'CME_CLEARING',clearingFirmCode:'FCM-01',accountCode:'ACCT-01',accountClass:'CustomerSegregated',
  businessDate:'2020-12-18',asOfUtc:'2020-12-18T22:00:00.000000Z',sourceVersion:'cme_clear_synth_1.0',
  documentSha256:'e'.repeat(64),
  positions:[{exchangeCode:'NYMEX',productCode:'SYN_NG',contractCode:'SYN_NG_202012',maturityPeriod:'2020-12',instrumentKind:'Future',longLots:'10',shortLots:'0',settlementPrice:'3.275',currencyCode:'USD',variationMarginAmount:'2500.00'}],
  requirements:[{component:'InitialMargin',currencyCode:'USD',amount:'27071.00',methodCode:'cme_span2_api_v1',programCode:'ENERGY_SPAN2'},{component:'VariationMargin',currencyCode:'USD',amount:'1600.00',methodCode:'cme_vm',programCode:'ENERGY_SPAN2'}],
  publicationOrder:4
 }],
 seriesChoices:[{definitionRevisionId:'60000000-0000-0000-0000-000000000001',seriesId:'90000000-0000-0000-0000-000000000001',seriesCode:'series_1',contractKind:'future',futuresSeriesCode:'test_gas_202101',curveCode:'future',curveName:'Gas futures',quoteCode:'test_gas_outright',currencyCode:'usd',currencyDisplayCode:'USD',unitCode:'mmbtu_it',unitSymbol:'MMBtu (IT)',clearingIncrement:'0.001',deliveryFrom:'2021-01-01',deliveryTo:'2021-02-01',label:'Gas futures · test_gas_202101 (series_1 · USD/MMBtu (IT) · inc 0.001)'}],
 sourceChoices:[{code:'fixture',kind:'synthetic',locator:'synthetic:reference-fixture-v1'}],
 ...overrides
});

const reconcileFixture={
 statementRecordId:'cs-1',statementId:'CME-STMT-20201218-01',revisionNumber:1,
 clearingHouseCode:'CME_CLEARING',clearingFirmCode:'FCM-01',accountCode:'ACCT-01',accountClass:'CustomerSegregated',
 businessDate:'2020-12-18',mode:'SyntheticMarginProxy',provenanceKind:'SyntheticProxy',positionBasis:'StatementReportedPositionsOnly',status:'Matched',
 marginProxySummary:{adapterId:'cme_span2_proxy',methodFamily:'CmeSpan2',methodVersion:'cme_span2_api_v1',resultKind:'SyntheticProxy',currencyCode:'USD',initialMargin:'27071',maintenanceMargin:'24610',addOnMargin:'0',totalRequirement:'27071',inputSha256:'1'.repeat(64),outputSha256:'2'.repeat(64)},
 positionDifferences:[{contractKey:'NYMEX|SYN_NG|SYN_NG_202012|2020-12|Future||',status:'Matched',statementLongLots:'10',statementShortLots:'0',bookLongLots:'10',bookShortLots:'0',statementPrice:'3.275',bookPrice:'3.275',statementVariationMargin:'2500.00',bookVariationMargin:'2500.00'}],
 marginDifferences:[{component:'InitialMargin',currencyCode:'USD',statedAmount:'27071.00',assessedAmount:'27071',variance:'0',matched:true,coverageComplete:true}]
};

const settle=()=>new Promise(r=>setTimeout(r,50));
const page='<link rel="stylesheet" href="/vendor/tabulator.css"><link rel="stylesheet" href="/app.css"><main id="host"></main>';
const rows=table=>`[...document.querySelectorAll('[data-exchange-table="${table}"] .tabulator-row[data-row-key]')].map(r=>[...r.querySelectorAll('.tabulator-cell')].map(c=>c.textContent.trim()))`;
async function waitFor(evaluate,expression){for(let i=0;i<100;i++){if(await evaluate(expression))return;await settle();}throw Error('Timed out waiting for '+expression);}

test('exchange intake renders backend deltas, sorts/filters numeric columns cleanly, promotes with UTC instant, saves option mappings, and reconciles statements',{skip:!browserAvailable,timeout:browserTestTimeout},()=>withBrowserPage(page,async evaluate=>{
 await evaluate(`(async()=>{
  const {setupExchangeIntake}=await import('/exchange-intake.js');
  window.calls=[];window.pageErrors=[];
  window.addEventListener('error',e=>{if(!/ResizeObserver loop/.test(e.message))pageErrors.push(e.message);});
  window.api=async(path,body)=>{
   calls.push({path,body:body===undefined?null:structuredClone(body)});
   if(path.startsWith('exchange-intake?'))return structuredClone(${JSON.stringify(workspaceFixture())});
   if(path==='exchange-intake/settlements/promote')return {observationId:'obs-2',correctsObservationId:'obs-1'};
   if(path==='exchange-intake/mappings/save')return {id:'m-opt',revision:1};
   if(path==='exchange-intake/clearing-statements/reconcile')return structuredClone(${JSON.stringify(reconcileFixture)});
   throw Error('Unexpected API call: '+path);
  };
  window.view=setupExchangeIntake(document.querySelector('#host'),{api,snapshotId:()=>'snap-1',zone:()=>'UTC',busy:()=>false});
  await window.view.load();
 })()`);
 await waitFor(evaluate,`document.querySelectorAll('[data-exchange-table="settlements"] .tabulator-row[data-row-key]').length===2`);
 await settle();

 // Verifies backend-supplied summary tiles, synthetic warning, and revision delta cells.
 assert.equal(await evaluate("document.querySelector('[data-exchange-tile=\"settlements\"] strong').textContent"),'2');
 assert.match(await evaluate("document.querySelector('[data-exchange=\"synthetic-bar\"]').textContent"),/Synthetic loopback proxy/);
 const gridRows=await evaluate(rows('settlements'));
 assert.equal(gridRows[0][7],'2');
 assert.equal(gridRows[0][8],'3.295');
 assert.equal(gridRows[0][9],'3.275');
 assert.equal(gridRows[0][10],'+0.02');
 assert.equal(gridRows[0][13],'Staged');
 assert.equal(gridRows[1][13],'Promoted');

 // H5: Sorting on Delta / Prev price columns with blank ('—') and '+0.02' display cells must sort cleanly without throwing.
 await evaluate("document.querySelector('[data-exchange-table=\"settlements\"] .tabulator-col[tabulator-field=\"c10\"]').click()");
 await settle();
 const ascRows=await evaluate(rows('settlements'));
 assert.deepEqual(ascRows.map(r=>r[10]),['—','+0.02']);
 await evaluate("document.querySelector('[data-exchange-table=\"settlements\"] .tabulator-col[tabulator-field=\"c10\"]').click()");
 await settle();
 const descRows=await evaluate(rows('settlements'));
 assert.deepEqual(descRows.map(r=>r[10]),['+0.02','—']);
 await evaluate("document.querySelector('[data-exchange-table=\"settlements\"] .tabulator-col[tabulator-field=\"c9\"]').click()");
 await settle();
 assert.deepEqual(await evaluate('pageErrors'),[]);

 // Promotes Rev 2 with explicit UTC cut instant.
 await evaluate("document.querySelector('[data-exchange=\"promote-submit\"]').click()");
 await waitFor(evaluate,"calls.some(c=>c.path==='exchange-intake/settlements/promote')");
 const promoCall=await evaluate("calls.find(c=>c.path==='exchange-intake/settlements/promote')");
 assert.equal(promoCall.body.stagedSettlementId,'s-2');
 assert.equal(promoCall.body.mappingId,'m-1');
 assert.equal(promoCall.body.observedAtUtc,'2020-12-18T16:00:00.000000Z');

 // M5: Contract mappings tab supports FuturesOption right + strike and does not prefill synthetic fixtures when all rows are mapped.
 await evaluate("document.querySelector('[data-exchange-tab=\"mappings\"]').click()");
 await waitFor(evaluate,"!!document.querySelector('[data-exchange=\"mapping-form\"]')");
 assert.equal(await evaluate("document.querySelector('[data-exchange=\"map-product\"]').value"),'');
 assert.equal(await evaluate("document.querySelector('[data-exchange=\"map-option-right\"]').closest('label').hidden"),true);
 await evaluate(`(()=>{
  const set=(sel,val)=>{const el=document.querySelector(sel);el.value=val;el.dispatchEvent(new Event('change',{bubbles:true}));el.dispatchEvent(new Event('input',{bubbles:true}));};
  set('[data-exchange="map-provider"]','CME');
  set('[data-exchange="map-exchange"]','NYMEX');
  set('[data-exchange="map-product"]','SYN_ON');
  set('[data-exchange="map-contract"]','SYN_ON_202101_C350');
  set('[data-exchange="map-maturity"]','2021-01');
  set('[data-exchange="map-kind"]','FuturesOption');
 })()`);
 assert.equal(await evaluate("document.querySelector('[data-exchange=\"map-option-right\"]').closest('label').hidden"),false);
 await evaluate(`(()=>{
  document.querySelector('[data-exchange="map-option-right"]').value='Call';
  document.querySelector('[data-exchange="map-strike-price"]').value='3.50';
  document.querySelector('[data-exchange="mapping-save"]').click();
 })()`);
 await waitFor(evaluate,"calls.some(c=>c.path==='exchange-intake/mappings/save')");
 const mapCall=await evaluate("calls.find(c=>c.path==='exchange-intake/mappings/save')");
 assert.equal(mapCall.body.instrumentKind,'FuturesOption');
 assert.equal(mapCall.body.optionRight,'Call');
 assert.equal(mapCall.body.strikePrice,'3.50');

 // Switches to Clearing statements, verifies blank VM input, explicit positionBasis opt-in & warning.
 await evaluate("document.querySelector('[data-exchange-tab=\"statements\"]').click()");
 await waitFor(evaluate,`document.querySelectorAll('[data-exchange-table="statements"] .tabulator-row[data-row-key]').length===1`);
 assert.equal(await evaluate("document.querySelector('[data-exchange=\"reconcile-vm\"]').value"),'');
 await evaluate("document.querySelector('[data-exchange=\"reconcile-vm\"]').value='1600.00';document.querySelector('[data-exchange=\"reconcile-synthetic\"]').click()");
 await waitFor(evaluate,"!!document.querySelector('[data-exchange=\"reconcile-status\"]')");
 const recCall=await evaluate("calls.find(c=>c.path==='exchange-intake/clearing-statements/reconcile')");
 assert.equal(recCall.body.useStatementPositionsForMarginProxy,true);
 assert.equal(recCall.body.assessedVariationMargin,'1600.00');
 assert.equal(await evaluate("document.querySelector('[data-exchange=\"reconcile-status\"]').dataset.status"),'Matched');
 assert.equal(await evaluate("document.querySelector('[data-exchange=\"reconcile-position-basis\"]').dataset.basis"),'StatementReportedPositionsOnly');
 assert.match(await evaluate("document.querySelector('[data-exchange=\"reconcile-margin-summary\"]').textContent"),/27071 \/ 24610 USD/);

 // Switches to Intake batches and verifies short request tag (not 'internal record') and tradingEnabled=No.
 await evaluate("document.querySelector('[data-exchange-tab=\"batches\"]').click()");
 await waitFor(evaluate,`document.querySelectorAll('[data-exchange-table="batches"] .tabulator-row[data-row-key]').length===1`);
 const batchRows=await evaluate(rows('batches'));
 assert.equal(batchRows[0][7],'req_111111111111');
 assert.equal(batchRows[0][9],'No');
}));

test('exchange intake hides synthetic proxy controls and VM input in hosted mode and for read-only identities',{skip:!browserAvailable,timeout:browserTestTimeout},()=>withBrowserPage(page,async evaluate=>{
 await evaluate(`(async()=>{
  const {setupExchangeIntake}=await import('/exchange-intake.js');
  window.api=async()=>structuredClone(${JSON.stringify(workspaceFixture({canEdit:false,canReadStp:false,canReadTrades:false,canBookTrades:false,syntheticImportEnabled:false}))});
  window.view=setupExchangeIntake(document.querySelector('#host'),{api,snapshotId:()=>'snap-1',zone:()=>'UTC',busy:()=>false});
  await window.view.load();
 })()`);
 await waitFor(evaluate,`document.querySelectorAll('[data-exchange-table="settlements"] .tabulator-row[data-row-key]').length===2`);
 assert.equal(await evaluate("document.querySelector('[data-exchange=\"synthetic-bar\"]').hidden"),true);
 assert.equal(await evaluate("document.querySelector('[data-exchange=\"promote-form\"]')"),null);
 assert.equal(await evaluate("document.querySelector('[data-exchange-tab=\"executions\"]').hidden"),true);
 assert.equal(await evaluate("document.querySelector('[data-exchange-tab=\"account-mappings\"]').hidden"),true);
 assert.equal(await evaluate("document.querySelector('[data-exchange-tile=\"executions\"]')"),null);
 await evaluate("document.querySelector('[data-exchange-tab=\"statements\"]').click()");
 await waitFor(evaluate,`document.querySelectorAll('[data-exchange-table="statements"] .tabulator-row[data-row-key]').length===1`);
 assert.equal(await evaluate("document.querySelector('[data-exchange=\"reconcile-synthetic\"]')"),null);
 assert.equal(await evaluate("document.querySelector('[data-exchange=\"reconcile-vm\"]')"),null);
 assert.ok(await evaluate("!!document.querySelector('[data-exchange=\"reconcile-explicit\"]')"));
}));

const stpFixture=(overrides={})=>workspaceFixture({
 canEdit:false,
 canReadStp:true,
 canReadTrades:true,
 canBookTrades:true,
 syntheticImportEnabled:true,
 summary:{batchCount:3,settlementCount:2,promotedCount:1,mappingCount:1,clearingStatementCount:1,executionCount:3,bookedExecutionCount:0,accountMappingCount:1},
 accountMappings:[{
  id:'am-1',providerCode:'CME',exchangeCode:'NYMEX',clearingHouseCode:'CME_CLEARING',clearingFirmCode:'FCM-01',accountCode:'ACCT-01',
  revision:1,bookId:'book-a',bookName:'Book A',portfolioName:'Gas Desk',
  legalEntityId:'le-1',legalEntityRevision:1,legalEntityCode:'LE1',legalEntityName:'Synth Energy LLC',
  counterpartyId:'cp-1',counterpartyRevision:1,counterpartyCode:'CP1',counterpartyName:'Synth Exchange Clearing',
  clearingBrokerId:'cb-1',clearingBrokerRevision:1,clearingBrokerCode:'CB1',clearingBrokerName:'Synth FCM',
  executingBrokerId:null,executingBrokerRevision:null,executingBrokerCode:null,executingBrokerName:null,publicationOrder:5
 }],
 executions:[
  {
   id:'ex-rev2',batchId:'b-stp',provenanceKind:'SyntheticProxy',connectorId:'cme_stp_fixml',
   providerCode:'CME',exchangeCode:'NYMEX',clearingHouseCode:'CME_CLEARING',
   executionId:'CME-SYNTH-1001',revisionNumber:2,supersedesExecutionId:'CME-SYNTH-1001',highestVisibleRevision:2,
   tradeDate:'2020-12-18',executedAtUtc:'2020-12-18T14:45:00.000000Z',instrumentKind:'Future',
   productCode:'SYN_NG',contractCode:'SYN_NG_202101',maturityPeriod:'2021-01',optionRight:null,strikePrice:null,
   side:'Buy',quantityLots:'10',executionPrice:'3.255',currencyCode:'USD',priceUnitCode:'MMBtu',positionEffect:'Open',
   accountCode:'ACCT-01',clearingFirmCode:'FCM-01',executingBrokerCode:'BRK-01',counterpartyCode:null,status:'Amended',
   documentSha256:'f'.repeat(64),dedupKey:'1'.repeat(64),economicPayloadSha256:'2'.repeat(64),
   publicationOrder:6,streamBooked:false,booking:null,matchingAccountMappingIds:['am-1']
  },
  {
   id:'ex-rev1',batchId:'b-stp',provenanceKind:'SyntheticProxy',connectorId:'cme_stp_fixml',
   providerCode:'CME',exchangeCode:'NYMEX',clearingHouseCode:'CME_CLEARING',
   executionId:'CME-SYNTH-1001',revisionNumber:1,supersedesExecutionId:null,highestVisibleRevision:2,
   tradeDate:'2020-12-18',executedAtUtc:'2020-12-18T14:15:00.000000Z',instrumentKind:'Future',
   productCode:'SYN_NG',contractCode:'SYN_NG_202101',maturityPeriod:'2021-01',optionRight:null,strikePrice:null,
   side:'Buy',quantityLots:'10',executionPrice:'3.250',currencyCode:'USD',priceUnitCode:'MMBtu',positionEffect:'Open',
   accountCode:'ACCT-01',clearingFirmCode:'FCM-01',executingBrokerCode:'BRK-01',counterpartyCode:null,status:'New',
   documentSha256:'f'.repeat(64),dedupKey:'3'.repeat(64),economicPayloadSha256:'4'.repeat(64),
   publicationOrder:5,streamBooked:false,booking:null,matchingAccountMappingIds:['am-1']
  },
  {
   id:'ex-opt',batchId:'b-stp',provenanceKind:'SyntheticProxy',connectorId:'cme_stp_fixml',
   providerCode:'CME',exchangeCode:'NYMEX',clearingHouseCode:'CME_CLEARING',
   executionId:'CME-SYNTH-1002',revisionNumber:1,supersedesExecutionId:null,highestVisibleRevision:1,
   tradeDate:'2020-12-18',executedAtUtc:'2020-12-18T14:30:00.000000Z',instrumentKind:'FuturesOption',
   productCode:'SYN_ON',contractCode:'SYN_ON_202101_C350',maturityPeriod:'2021-01',optionRight:'Call',strikePrice:'3.50',
   side:'Sell',quantityLots:'5',executionPrice:'0.225',currencyCode:'USD',priceUnitCode:'MMBtu',positionEffect:'Open',
   accountCode:'ACCT-01',clearingFirmCode:'FCM-01',executingBrokerCode:null,counterpartyCode:null,status:'New',
   documentSha256:'f'.repeat(64),dedupKey:'5'.repeat(64),economicPayloadSha256:'6'.repeat(64),
   publicationOrder:5,streamBooked:false,booking:null,matchingAccountMappingIds:['am-1']
  }
 ],
 bookingDirectory:{
  books:[{id:'book-a',name:'Book A',portfolioId:'pf-1',portfolio:'Gas Desk'}],
  legalEntities:[{id:'le-1',revision:1,code:'LE1',name:'Synth Energy LLC'}],
  counterparties:[{id:'cp-1',revision:1,code:'CP1',name:'Synth Exchange Clearing'},{id:'cb-1',revision:1,code:'CB1',name:'Synth FCM'}],
  futuresContracts:[{
   definitionRevisionId:'60000000-0000-0000-0000-000000000001',curveCode:'future',contractId:'c-gas-1',
   futuresSeriesCode:'test_gas_202101',productCode:'test_gas',exchangeCode:'NYMEX',
   deliveryFrom:'2021-01-01',deliveryTo:'2021-02-01',currencyCode:'usd',currencyDisplayCode:'USD',
   unitCode:'mmbtu_it',unitSymbol:'MMBtu (IT)',quoteMultiplier:'1',clearingIncrement:'0.001',tradingTick:'0.001',
   label:'Synthetic Gas · test_gas_202101 (future · 2021-01-01..2021-02-01 · USD/MMBtu (IT))'
  }]
 },
 ...overrides
});

test('STP executions tab enforces role separation, requires explicit contract selection, books native futures, and saves account mappings',{skip:!browserAvailable,timeout:browserTestTimeout},()=>withBrowserPage(page,async evaluate=>{
 await evaluate(`(async()=>{
  const {setupExchangeIntake}=await import('/exchange-intake.js');
  window.calls=[];window.pageErrors=[];
  window.addEventListener('error',e=>{if(!/ResizeObserver loop/.test(e.message))pageErrors.push(e.message);});
  let booked=false;
  window.api=async(path,body)=>{
   calls.push({path,body:body===undefined?null:structuredClone(body)});
   if(path.startsWith('exchange-intake?')){
    const fx=structuredClone(${JSON.stringify(stpFixture())});
    if(booked){
     fx.summary.bookedExecutionCount=1;
     fx.executions[0].streamBooked=true;
     fx.executions[1].streamBooked=true;
     fx.executions[0].booking={
      id:'bk-1',accountMappingId:'am-1',tradeId:'tr-900',tradeRevision:1,bookId:'book-a',bookName:'Book A',
      definitionRevisionId:'60000000-0000-0000-0000-000000000001',curveCode:'future',contractId:'c-gas-1',
      signedLots:'10',executionPrice:'3.255',publicationOrder:9
     };
    }
    return fx;
   }
   if(path==='exchange-intake/executions/book'){
    booked=true;
    return {bookingId:'bk-1',tradeId:'tr-900',bookName:'Book A',signedLots:'10',executionPrice:'3.255'};
   }
   if(path==='exchange-intake/account-mappings/save')return {id:'am-2',revision:1};
   throw Error('Unexpected API call: '+path);
  };
  window.view=setupExchangeIntake(document.querySelector('#host'),{api,snapshotId:()=>'snap-1',zone:()=>'UTC',busy:()=>false});
  await window.view.load();
 })()`);
 await waitFor(evaluate,"document.querySelector('[data-exchange-tab=\"executions\"]').hidden===false");
 assert.equal(await evaluate("document.querySelector('[data-exchange-tab=\"account-mappings\"]').hidden"),false);
 assert.equal(await evaluate("document.querySelector('[data-exchange=\"synthetic-bar\"]').hidden"),true);

 // Open Executions (STP) tab and verify numeric sorting and explicit blank contract default.
 await evaluate("document.querySelector('[data-exchange-tab=\"executions\"]').click()");
 await waitFor(evaluate,`document.querySelectorAll('[data-exchange-table="executions"] .tabulator-row[data-row-key]').length===3`);
 await evaluate("document.querySelector('[data-exchange-table=\"executions\"] .tabulator-col[tabulator-field=\"c11\"]').click()");
 await settle();
 assert.deepEqual(await evaluate('pageErrors'),[]);

 // Submitting without selecting a native contract is refused client-side without silent default!
 assert.equal(await evaluate("document.querySelector('[data-exchange=\"book-contract\"]').value"),'');
 await evaluate("document.querySelector('[data-exchange=\"book-execution-submit\"]').click()");
 await settle();
 assert.equal(await evaluate("calls.some(c=>c.path==='exchange-intake/executions/book')"),false);

 // Select explicit native contract and submit booking -> shows Booked native futures trade receipt.
 await evaluate(`(()=>{
  const sel=document.querySelector('[data-exchange="book-contract"]');
  sel.value=sel.options[1].value;
  document.querySelector('[data-exchange="book-memo"]').value='Desk reviewed';
  document.querySelector('[data-exchange="book-execution-submit"]').click();
 })()`);
 await waitFor(evaluate,"!!document.querySelector('[data-exchange=\"booking-receipt\"]')");
 const bookCall=await evaluate("calls.find(c=>c.path==='exchange-intake/executions/book')");
 assert.equal(bookCall.body.stagedExecutionId,'ex-rev2');
 assert.equal(bookCall.body.accountMappingId,'am-1');
 assert.equal(bookCall.body.curveCode,'future');
 assert.equal(bookCall.body.contractId,'c-gas-1');
 assert.equal(bookCall.body.memo,'Desk reviewed');
 assert.match(await evaluate("document.querySelector('[data-exchange=\"booking-receipt\"]').textContent"),/tr-900/);

 // Switch to Account mappings tab and verify explicit selects (no silent defaults) and save payload.
 await evaluate("document.querySelector('[data-exchange-tab=\"account-mappings\"]').click()");
 await waitFor(evaluate,"!!document.querySelector('[data-exchange=\"account-mapping-form\"]')");
 assert.equal(await evaluate("document.querySelector('[data-exchange=\"acct-map-book\"]').value"),'');
 await evaluate(`(()=>{
  const set=(sel,val)=>{document.querySelector(sel).value=val;};
  set('[data-exchange="acct-map-provider"]','ICE');
  set('[data-exchange="acct-map-exchange"]','IFED');
  set('[data-exchange="acct-map-clearing-house"]','ICE_CLEAR_EUROPE');
  set('[data-exchange="acct-map-clearing-firm"]','FCM-02');
  set('[data-exchange="acct-map-account"]','ACCT-ICE-01');
  set('[data-exchange="acct-map-book"]','book-a');
  set('[data-exchange="acct-map-entity"]','le-1|1');
  set('[data-exchange="acct-map-counterparty"]','cp-1|1');
  set('[data-exchange="acct-map-clearing-broker"]','cb-1|1');
  document.querySelector('[data-exchange="account-mapping-save"]').click();
 })()`);
 await waitFor(evaluate,"calls.some(c=>c.path==='exchange-intake/account-mappings/save')");
 const acctCall=await evaluate("calls.find(c=>c.path==='exchange-intake/account-mappings/save')");
 assert.equal(acctCall.body.providerCode,'ICE');
 assert.equal(acctCall.body.bookId,'book-a');
 assert.equal(acctCall.body.clearingBrokerId,'cb-1');
 assert.equal(acctCall.body.executingBrokerId,null);
}));

test('market-data editor sees STP executions staging view only and never account mappings or trade booking forms',{skip:!browserAvailable,timeout:browserTestTimeout},()=>withBrowserPage(page,async evaluate=>{
 await evaluate(`(async()=>{
  const {setupExchangeIntake}=await import('/exchange-intake.js');
  const fx=structuredClone(${JSON.stringify(stpFixture({canEdit:true,canReadStp:true,canReadTrades:false,canBookTrades:false,accountMappings:[],bookingDirectory:null}))});
  fx.executions.forEach(e=>{e.matchingAccountMappingIds=[];e.booking=null;e.streamBooked=false;});
  window.api=async()=>fx;
  window.view=setupExchangeIntake(document.querySelector('#host'),{api,snapshotId:()=>'snap-1',zone:()=>'UTC',busy:()=>false});
  await window.view.load();
 })()`);
 await waitFor(evaluate,"document.querySelector('[data-exchange-tab=\"executions\"]').hidden===false");
 assert.equal(await evaluate("document.querySelector('[data-exchange-tab=\"account-mappings\"]').hidden"),true);
 assert.equal(await evaluate("document.querySelector('[data-exchange-tile=\"account-mappings\"]')"),null);
 await evaluate("document.querySelector('[data-exchange-tab=\"executions\"]').click()");
 await waitFor(evaluate,"!!document.querySelector('[data-exchange=\"execution-detail\"]')");
 assert.equal(await evaluate("document.querySelector('[data-exchange=\"book-execution-form\"]')"),null);
 assert.equal(await evaluate("document.querySelector('[data-exchange=\"prefill-account-mapping\"]')"),null);
 assert.match(await evaluate("document.querySelector('[data-exchange=\"execution-detail\"]').textContent"),/trade-read and trade-booking authority are required/);
}));

test('reset hides gated STP/account-mappings tabs and blank expectedRevision is refused without coercing to 0 (M3, L1)',{skip:!browserAvailable,timeout:browserTestTimeout},()=>withBrowserPage(page,async evaluate=>{
 await evaluate(`(async()=>{
  const {setupExchangeIntake}=await import('/exchange-intake.js');
  window.calls=[];window.mode='trader';
  window.api=async(path,body)=>{
   calls.push({path,body:body===undefined?null:structuredClone(body)});
   if(path.startsWith('exchange-intake?')){
    if(window.mode==='trader')return structuredClone(${JSON.stringify(stpFixture({canEdit:true}))});
    return structuredClone(${JSON.stringify(workspaceFixture({canEdit:false,canReadStp:false,canReadTrades:false,canBookTrades:false}))});
   }
   throw Error('Unexpected write call: '+path);
  };
  window.view=setupExchangeIntake(document.querySelector('#host'),{api,snapshotId:()=>'snap-1',zone:()=>'UTC',busy:()=>false});
 })()`);
 // Before first load, gated STP & account-mappings tabs must already be hidden (M3).
 assert.equal(await evaluate("document.querySelector('[data-exchange-tab=\"executions\"]').hidden"),true);
 assert.equal(await evaluate("document.querySelector('[data-exchange-tab=\"account-mappings\"]').hidden"),true);

 // Load as trader+editor, verify blank expectedRevision is rejected in BOTH contract & account mapping forms (L1).
 await evaluate("window.view.load()");
 await waitFor(evaluate,"document.querySelector('[data-exchange-tab=\"account-mappings\"]').hidden===false");
 await evaluate("document.querySelector('[data-exchange-tab=\"mappings\"]').click()");
 await waitFor(evaluate,"!!document.querySelector('[data-exchange=\"mapping-form\"]')");
 await evaluate(`(()=>{
  document.querySelector('[data-exchange="map-expected-revision"]').value='   ';
  document.querySelector('[data-exchange="mapping-save"]').click();
 })()`);
 await settle();
 assert.equal(await evaluate("calls.some(c=>c.path==='exchange-intake/mappings/save')"),false);
 assert.match(await evaluate("document.querySelector('[data-exchange=\"message\"]').textContent"),/non-negative integer/);

 await evaluate("document.querySelector('[data-exchange-tab=\"account-mappings\"]').click()");
 await waitFor(evaluate,"!!document.querySelector('[data-exchange=\"account-mapping-form\"]')");
 await evaluate(`(()=>{
  const set=(sel,val)=>{document.querySelector(sel).value=val;};
  set('[data-exchange="acct-map-book"]','book-a');
  set('[data-exchange="acct-map-entity"]','le-1|1');
  set('[data-exchange="acct-map-counterparty"]','cp-1|1');
  set('[data-exchange="acct-map-clearing-broker"]','cb-1|1');
  set('[data-exchange="acct-map-expected-revision"]','');
  document.querySelector('[data-exchange="account-mapping-save"]').click();
 })()`);
 await settle();
 assert.equal(await evaluate("calls.some(c=>c.path==='exchange-intake/account-mappings/save')"),false);
 assert.match(await evaluate("document.querySelector('[data-exchange=\"message\"]').textContent"),/non-negative integer/);

 // Calling reset() (as on profile switch) must immediately hide gated tabs and reset activeTab to settlements (M3).
 await evaluate("window.view.reset()");
 assert.equal(await evaluate("document.querySelector('[data-exchange-tab=\"executions\"]').hidden"),true);
 assert.equal(await evaluate("document.querySelector('[data-exchange-tab=\"account-mappings\"]').hidden"),true);
 assert.equal(await evaluate("document.querySelector('[data-exchange-tab=\"settlements\"]').getAttribute('aria-selected')"),'true');

 // Subsequent load as viewer keeps STP/account-mappings tabs hidden and displays settlements tab.
 await evaluate("(async()=>{window.mode='viewer';await window.view.load();})()");
 await waitFor(evaluate,"document.querySelectorAll('[data-exchange-table=\"settlements\"] .tabulator-row[data-row-key]').length===2");
 assert.equal(await evaluate("document.querySelector('[data-exchange-tab=\"executions\"]').hidden"),true);
 assert.equal(await evaluate("document.querySelector('[data-exchange-tab=\"account-mappings\"]').hidden"),true);
}));

