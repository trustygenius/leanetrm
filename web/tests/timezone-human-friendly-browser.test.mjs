import test from 'node:test';
import assert from 'node:assert/strict';
import {browserAvailable,browserTestTimeout,withBrowserPage} from './browser-page.mjs';
import {readFile} from 'node:fs/promises';

const browser={skip:!browserAvailable,timeout:browserTestTimeout};
const markup=await readFile(new URL('../src/index.html',import.meta.url),'utf8');
const pageMarkup=markup.replace(/<script\b[^>]*>[\s\S]*?<\/script>/g,'');

test('query knowledge cutoffs default to Current knowledge and reveal the input only for Historical cutoff',browser,()=>withBrowserPage(pageMarkup,async evaluate=>{
 const result=await evaluate(`(async()=>{
  const {setupIntervalSeries}=await import('/interval-series-view.js');
  const {setupIntervalCurves}=await import('/interval-curves-view.js');
  const api=async(path)=>{
   if(path==='interval-series')return {knownAt:'2026-01-02T00:00:00Z',series:[{id:'s-1',code:'PWR-DA',name:'Synthetic DA',kind:'power_price',specification:'da',specificationLabel:'Day ahead',specificationBasis:null,unit:'USD/MWh',clock:'America/New_York',clockLabel:'Eastern',intervalMinutes:60,head:1}],choices:{clockLabels:[],specificationLabels:[],clocks:[],resolutions:[],specifications:{}},canDefine:false,canRevise:false};
   if(path==='interval-series/latest')return {series:{id:'s-1'},knownAt:'2026-01-02T00:00:00Z',head:1,rows:[]};
   if(path==='interval-series/changes')return {series:{id:'s-1'},revisions:[],rows:[]};
   if(path==='interval-curves/catalog')return {knownAt:'2026-01-02T00:00:00Z',curves:[{code:'SYN-HOURLY',name:'Synthetic Hourly',kind:'shaped',quote:'USD/MWh',clock:'America/New_York',intervalMinutes:60,resolvable:false}]};
   if(path==='interval-curves/values')return {curve:'SYN-HOURLY',kind:'shaped',points:[],knownAt:'2026-01-02T00:00:00Z'};
   if(path==='time/inspect')return {candidates:[{instant:'2026-01-02T15:30:00Z',offset:'-06:00'}]};
   throw Error(path);
  };
  let zone='America/Chicago';
  const series=setupIntervalSeries({api,act:fn=>fn(),busy:()=>false,zone:()=>zone,identity:()=>'id-1'});
  const curves=setupIntervalCurves({api,act:fn=>fn(),busy:()=>false,zone:()=>zone,frame:()=>'f-1',unit:async q=>q});
  await series.load();await curves.load();
  const cSelect=document.querySelector('#interval-curves-select');
  cSelect.value='SYN-HOURLY';cSelect.dispatchEvent(new Event('change'));
  const sMode=document.querySelector('#interval-series-knowledge');
  const sWrap=document.querySelector('#interval-series-known-field');
  const cMode=document.querySelector('#interval-curves-knowledge');
  const cWrap=document.querySelector('#interval-curves-known-field');
  const initial={sMode:sMode.value,sHidden:sWrap.hidden,cMode:cMode.value,cHidden:cWrap.hidden};
  sMode.value='historical';sMode.dispatchEvent(new Event('change'));
  cMode.value='historical';cMode.dispatchEvent(new Event('change'));
  const historical={sHidden:sWrap.hidden,cHidden:cWrap.hidden};
  sMode.value='current';sMode.dispatchEvent(new Event('change'));
  cMode.value='current';cMode.dispatchEvent(new Event('change'));
  return {initial,historical,restored:{sHidden:sWrap.hidden,cHidden:cWrap.hidden}};
 })()`);
 assert.deepEqual(result.initial,{sMode:'current',sHidden:true,cMode:'current',cHidden:true});
 assert.deepEqual(result.historical,{sHidden:false,cHidden:false});
 assert.deepEqual(result.restored,{sHidden:true,cHidden:true});
}));

test('effective-time inputs stay blank until explicitly stamped with Use current time in the active zone',browser,()=>withBrowserPage('<main></main>',async evaluate=>{
 const result=await evaluate(`(async()=>{
  const {zonedField}=await import('/user-time.js'),{refreshUserTimes}=await import('/user-time-display.js');
  let zone='America/Chicago';
  const inspections=[];
  const api=async(path,body)=>{if(path==='time/inspect'){inspections.push(body);return {candidates:[{instant:'2026-07-02T00:30:00Z',offset:'+09:00'}]};}throw Error(path);};
  const label=document.createElement('label'),input=document.createElement('input');
  label.append('Effective time',input);
  document.querySelector('main').append(label);
  const control=zonedField(input,()=>zone,api,{allowNow:true,clock:()=>'2026-07-01T19:15:25Z'});
  const blankInitial=input.value;
  const nowBtn=label.querySelector('button.user-time-now');
  nowBtn.click();
  const stampedChicago=input.value;
  const resolvedNow=await control.instant();
  zone='Asia/Tokyo';refreshUserTimes(document,zone);
  const redrawnTokyo=input.value;
  const zoneLabel=label.querySelector('[data-user-time-zone]')?.textContent??'';
  input.value='2026-07-02T09:30:15';input.dispatchEvent(new Event('input',{bubbles:true}));
  const resolvedTyped=await control.instant();
  return {blankInitial,nowText:nowBtn.textContent,stampedChicago,resolvedNow,redrawnTokyo,zoneLabel,resolvedTyped,inspections};
 })()`);
 assert.equal(result.blankInitial,'','must not silently prefill wall-clock time on open');
 assert.equal(result.nowText,'Use current time');
 assert.equal(result.stampedChicago,'2026-07-01T14:15:25');
 assert.equal(result.resolvedNow,'2026-07-01T19:15:25Z');
 assert.equal(result.redrawnTokyo,'2026-07-02T04:15:25');
 assert.equal(result.zoneLabel,'Asia/Tokyo');
 assert.equal(result.resolvedTyped,'2026-07-02T00:30:00Z');
 assert.deepEqual(result.inspections,[{localTime:'2026-07-02T09:30:15',timeZone:'Asia/Tokyo'}]);
}));

test('risk-history-grid and settlement-statements redraw UTC instants on timezone change and use human labels',browser,()=>withBrowserPage('<link rel="stylesheet" href="/vendor/tabulator.css"><div id="grid"></div><div id="statements"></div>',async evaluate=>{
 const result=await evaluate(`(async()=>{
  const {renderHistoryGrid,historyGridState}=await import('/risk-history-grid.js');
  const {refreshUserTimes}=await import('/user-time-display.js');
  const {setupSettlementStatements}=await import('/settlement-statements.js');
  let zone='UTC';
  const manifest={
   sessions:[{date:'2026-01-15',close:'2026-01-15T21:00:00Z'}],
   samples:[{id:'2026-01-15',from:{at:'2026-01-14T21:00:00Z',marks:[{value:'3.10',observation:{id:'obs-1'}}]},to:{at:'2026-01-15T21:00:00Z',marks:[{value:'3.25',observation:{id:'obs-2'}}]},changes:['0.15']}],
   rejected:[],
   evidence:[{observation:{key:{id:'obs-2'},observedAt:'2026-01-15T21:00:00Z',source:{code:'SYN-CLOSE'}}}],
   dayPrices:[{at:'2026-01-15T21:00:00Z',choices:[{selectedType:'official_close_v1',officialCloseStatus:'missing_official_close',availableTypes:['official_close_v1']}]}]
  };
  const gridHost=document.querySelector('#grid');
  renderHistoryGrid(gridHost,manifest,[{id:'f-1',label:'Henry Hub',unit:'USD/MMBtu'}],historyGridState(),()=>{},zone);
  const gridBefore=gridHost.textContent;
  zone='America/Chicago';refreshUserTimes(gridHost,zone);
  const gridAfter=gridHost.textContent;

  const stmtHost=document.querySelector('#statements');
  const api=async(path)=>{
   if(path==='settlements/statements/read')return {
    month:'2026-01-01',
    scopes:[{
     legalEntity:{id:'le-1',code:'LE1',name:'Synthetic Energy LLC'},
     counterparty:{id:'cp-1',code:'CP1',name:'North Counterparty'},
     agreement:{id:'ag-1',code:'NAESB-01',name:'Base Contract'},
     state:'ready',refusal:null,
     terms:{revision:1,effectiveMonth:'2026-01-01',procedure:'net_we_issue_v1',dueGrouping:'due_instant_v1',nets:true},
     dueRows:[{currency:'usd',dueGroup:'2026-02-20T21:00:00Z',receive:'100.00',pay:'0.00',net:'100.00'}],
     lines:[],documents:[],exceptions:[],
     notCovered:[{tradeId:'TR-100',cashSlot:1,code:'cash_fee_adjustment',reason:'payment_kind'}],
     next:[],canIssue:false
    }]
   };
   throw Error(path);
  };
  zone='UTC';
  const statements=setupSettlementStatements(stmtHost,{api,context:()=>({}),zone:()=>zone,busy:()=>false});
  stmtHost.querySelector('[data-statements="month"]').value='2026-01';
  await statements.load();
  await new Promise(r=>setTimeout(r,80));
  stmtHost.querySelector('.tabulator-row')?.click();
  await new Promise(r=>setTimeout(r,80));
  const stmtBefore=stmtHost.querySelector('[data-statements="detail"]').textContent;
  zone='America/Chicago';statements.refresh();
  await new Promise(r=>setTimeout(r,80));
  const stmtAfter=stmtHost.querySelector('[data-statements="detail"]').textContent;
  return {gridBefore,gridAfter,stmtBefore,stmtAfter};
 })()`);
 assert.match(result.gridBefore,/Jan 15, 2026, 9:00 PM UTC/);
 assert.match(result.gridBefore,/Official close: Missing Official Close/);
 assert.doesNotMatch(result.gridBefore,/missing_official_close/);
 assert.match(result.gridAfter,/Jan 15, 2026, 3:00 PM CST/);
 assert.doesNotMatch(result.gridAfter,/2026-01-15T21:00:00Z/);
 assert.match(result.stmtBefore,/Feb 20, 2026, 9:00 PM/);
 assert.match(result.stmtBefore,/Cash Fee Adjustment/);
 assert.doesNotMatch(result.stmtBefore,/cash_fee_adjustment/);
 assert.match(result.stmtAfter,/Feb 20, 2026, 3:00 PM/);
}));

test('settlement-documents, curve-mark-inspector, worker-pool-view, and lifecycle-job-report hide raw digests/UUIDs and humanize wire codes',browser,()=>withBrowserPage('<link rel="stylesheet" href="/vendor/tabulator.css"><div id="docs"></div><div id="inspector"></div><div id="jobs-page"><div id="jobs-worker-pool"></div><div id="jobs-infra-log"></div></div><div id="lifecycle"></div>',async evaluate=>{
 const result=await evaluate(`(async()=>{
  const {setupSettlementDocuments}=await import('/settlement-documents.js');
  const {setupMarkInspector}=await import('/curve-mark-inspector.js');
  const {setupWorkerPool}=await import('/worker-pool-view.js');
  const {setupLifecycleJobReport}=await import('/lifecycle-job-report.js');

  const docHost=document.querySelector('#docs');
  const billing={id:'bd-1',revision:1,effectiveAt:'2026-01-01T00:00:00Z',addressLines:['100 Synthetic Way'],countryCode:'US',invoiceContact:'settlements@example.test',taxRegistration:null};
  const docs=setupSettlementDocuments(docHost,{
   api:async()=>({month:'2026-01-01',later:[],documents:[{
    id:'doc-1',kind:'invoice',number:'INV-2026-001',label:'invoice',documentDate:'2026-02-01',month:'2026-01-01',ordinal:1,previousId:null,issuedAfterDue:false,layoutVersion:'v1',
    legalEntity:{id:'le-1',code:'LE1',name:'Synthetic Energy',revision:1,details:billing},
    counterparty:{id:'cp-1',code:'CP1',name:'North Counterparty',revision:1,details:billing},
    agreement:{id:'ag-1',code:'NAESB-01',name:'Base Contract',revision:1},
    currency:{catalogId:'cat',revisionId:'rev',code:'usd'},
    terms:{id:'t-1',revision:1,effectiveMonth:'2026-01-01',procedure:'net_we_issue_v1',dueGrouping:'due_instant_v1',taxTreatment:'exclusive'},
    series:{id:'ser-1',code:'INV'},
    totals:{receive:'100.00',pay:'0.00',net:'100.00'},
    lines:[],dueRows:[],notIncluded:[],evidence:'Reviewed by ops',effectiveAt:'2026-02-01T00:00:00Z',
    contentDigest:'0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef'
   }]}),
   context:()=>({}),busy:()=>false
  });
  docHost.querySelector('[data-documents="month"]').value='2026-01';
  await docs.load();
  await new Promise(r=>setTimeout(r,80));
  docHost.querySelector('.tabulator-row')?.click();
  await new Promise(r=>setTimeout(r,40));
  const docAudit=docHost.querySelector('[data-documents="detail"] details.audit-details');
  const docPrimaryText=[...docHost.querySelector('[data-documents="detail"]').children].filter(el=>el!==docAudit).map(el=>el.textContent).join(' ');

  const inspHost=document.querySelector('#inspector');
  const insp=setupMarkInspector(inspHost,{zone:()=>'America/Chicago',reset(){},edit(){},strip(){},next(){},previous(){},close(){}});
  const cellKey={firstCurve:'NG-HH',secondCurve:null,month:'2026-03'};
  insp.update(
   {key:cellKey,editable:true},
   {
    convention:{},view:{mode:'grid',kind:'outright'},curves:[{code:'NG-HH',name:'Henry Hub'}],
    draft:{cells:[{state:{key:cellKey,selected:{revision:2,value:'3.25'},writeHead:{revision:3,value:'3.30'},editBlock:null},enteredValue:null,proposedValue:null,isNewMark:false,difference:null,error:null}]}
   },
   new Map(),false
  );
  insp.revisions([{
   mark:{id:'11111111-2222-3333-4444-555555555555',revision:2,value:'3.25',effectiveAt:'2026-01-15T18:00:00Z',knownAt:'2026-01-15T18:05:00Z'},
   previousId:'66666666-7777-8888-9999-aaaaaaaaaaaa',actorId:'analyst-1',reason:'Published mark',effectiveEligible:true
  }],0,false,false);
  const inspAudit=inspHost.querySelector('details.audit-details');
  const inspPrimary=[...inspHost.querySelectorAll('.mark-inspector-facts')].map(el=>el.textContent).join(' ');

  const poolWidget=setupWorkerPool({
   identity:()=>'id-1',instant:at=>at,busy:()=>false,act:fn=>fn(),
   api:async()=>({pool:null,canReadLogs:false}),scale:async()=>{}
  });
  poolWidget.show({
   clusterId:'c1',maximum:2,desired:1,observed:1,observedAt:'2026-01-15T18:00:00Z',generation:1,
   diagnostic:'scale_pending_capacity',canScale:false,
   tasks:[{
    id:'w-1',node:'worker-a',engine:'managed',seen:'2026-01-15T18:00:00Z',state:'busy',
    workload:{jobId:'j-1',kind:'sensitivities',attempt:1,startedAt:'2026-01-15T17:59:00Z',scenarioCount:null,shocks:12,run:null,selectedTradeCount:4,bookCount:1,booksTruncated:false,books:[{id:'99999999-aaaa-bbbb-cccc-dddddddddddd',name:'Gas Trading'}]}
   }]
  },false);
  document.querySelector('#jobs-worker-pool button[aria-label="Inspect worker w-1"]').click();
  const poolText=document.querySelector('#jobs-worker-pool').textContent;
  poolWidget.clear();

  const lcHost=document.querySelector('#lifecycle');
  const lc=setupLifecycleJobReport(lcHost,{
   api:async()=>({
    job:{id:'j-2',name:'Daily Sweep',state:'completed'},
    close:{id:'c-1',name:'NYMEX Close',at:'2026-01-15T21:00:00Z',businessDate:'2026-01-15'},
    definition:{kind:'gas_billing_scope'},
    scope:{counts:{pending_review:1},executed:1,proposals:1,childJobs:0,scanSourceRunId:null,completedSourceRunId:'r-1'},
    results:[{runId:'r-1',sourceContextId:'ctx-1',knownAt:'2026-01-15T21:00:00Z',mode:'review',recordedAt:'2026-01-15T21:02:00Z',proposal:{observedAt:'2026-01-15T21:00:00Z'},outcome:null}]
   }),
   act:fn=>fn(),busy:()=>false,identity:()=>'id-1',instant:at=>at,zone:()=>'America/Chicago'
  });
  await lc.load('j-2');
  const lcText=lcHost.textContent;

  return {
   docAuditOpen:docAudit?.open,docAuditText:docAudit?.textContent??'',docPrimaryText,
   inspAuditOpen:inspAudit?.open,inspAuditText:inspAudit?.textContent??'',inspPrimary,
   poolText,lcText
  };
 })()`);
 assert.equal(result.docAuditOpen,false);
 assert.match(result.docAuditText,/0123456789abcdef/);
 assert.doesNotMatch(result.docPrimaryText,/0123456789abcdef/);
 assert.equal(result.inspAuditOpen,false);
 assert.match(result.inspPrimary,/Latest published/);
 assert.doesNotMatch(result.inspPrimary,/Write head/);
 assert.doesNotMatch(result.inspPrimary,/11111111-2222-3333-4444-555555555555/);
 assert.match(result.inspAuditText,/11111111-2222-3333-4444-555555555555/);
 assert.match(result.poolText,/Scale Pending Capacity/);
 assert.doesNotMatch(result.poolText,/scale_pending_capacity/);
 assert.doesNotMatch(result.poolText,/99999999-aaaa-bbbb-cccc-dddddddddddd/);
 assert.match(result.poolText,/Gas Trading/);
 assert.match(result.lcText,/Pending Review/);
 assert.doesNotMatch(result.lcText,/pending_review/);
 assert.match(result.lcText,/Jan 15, 2026, 3:00 PM CST/);
}));
