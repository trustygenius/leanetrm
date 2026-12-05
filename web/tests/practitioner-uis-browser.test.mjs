import test from 'node:test';
import assert from 'node:assert/strict';
import {readFile} from 'node:fs/promises';
import {browserAvailable,browserTestTimeout,withBrowserPage} from './browser-page.mjs';

const options={skip:!browserAvailable,timeout:browserTestTimeout};
const indexHtml=await readFile(new URL('../src/index.html',import.meta.url),'utf8');
const eodCss=await readFile(new URL('../src/end-of-day.css',import.meta.url),'utf8');

const uuidPattern=/[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}/i;

test('End-of-day and index.html use plain operational practitioner copy devoid of marketing slogans',options,()=>withBrowserPage(
 `<link rel="stylesheet" href="/app.css"><style>${eodCss}</style><main id="host"></main>`,
 async evaluate=>{
  await evaluate(`(async()=>{
   const {setupEndOfDay}=await import('/end-of-day.js');
   setupEndOfDay(document.getElementById('host'),{
    api:async()=>{throw Error('unused');},act:w=>w(),busy:()=>false,identity:()=>'u',instant:a=>a,openJobs:()=>{}
   });
  })()`);
  const text=await evaluate('document.body.innerText');
  assert.doesNotMatch(text,/Bring the day into focus|Every exception in sight/i);
  assert.equal(await evaluate("!!document.querySelector('.eod-orbit')"),false,'Decorative EOD orbit must be removed');
  assert.match(text,/End-of-day close/i);
  assert.doesNotMatch(indexHtml,/Make this view work for you|in one place|Scenario lab|Explore a market move/i);
 }
));

test('Programmatic API token console issues, reveals once, revokes, explores OpenAPI 3.1, hides raw UUIDs, and clears secrets on reset',options,()=>withBrowserPage(
 '<meta name="viewport" content="width=device-width, initial-scale=1"><link rel="stylesheet" href="/vendor/tabulator.css"><link rel="stylesheet" href="/app.css"><main id="host"></main>',
 async(evaluate,command)=>{
  const members=[
   {id:'11111111-1111-4111-8111-111111111111',login:'alice_trader',name:'Alice Trader',kind:'human',enabled:true,version:1,roles:['trader']},
   {id:'22222222-2222-4222-8222-222222222222',login:'risk_svc',name:'Nightly Risk Service',kind:'service',enabled:true,version:1,roles:['risk_analyst']},
   {id:'33333333-3333-4333-8333-333333333333',login:'suspended_user',name:'Suspended Person',kind:'human',enabled:false,version:1,roles:['viewer']},
   {id:'44444444-4444-4444-8444-444444444444',login:'desk_agent',name:'Desk Agent',kind:'agent',enabled:true,version:1,roles:['agent_reader']},
  ];
  const initialTokens=[{
   id:'aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa',
   name:'Existing market feed',
   tokenPrefix:'oet_12345678',
   principalId:'22222222-2222-4222-8222-222222222222',
   principalLogin:'risk_svc',
   principalName:'Nightly Risk Service',
   principalKind:'service',
   loginKind:'service_credential',
   scopes:['ReadMarketData'],
   createdAt:'2026-12-01T15:00:00Z',
   expiresAt:'2027-01-01T15:00:00Z',
   revokedAt:null,
   revocationReason:null,
   createdBy:'Admin User',
   revokedBy:null,
   active:true,
  }];
  const openApiSchema={
   openapi:'3.1.0',
   info:{title:'OpenETRM Programmatic API',version:'1.0.0',description:'Stateless scoped bearer-token API.'},
   'x-contracts':{
    authentication:'HTTP Authorization: Bearer oet_<64 lowercase hex>.',
    numbers:'Exact decimal strings.',
    timestamps:'Explicit UTC ISO-8601 instants.',
    closes:'Recorded closes follow D375 close-in-force resolution.',
    idempotency:'Durable jobs require a client UUID requestId (D238).',
    allowedScopes:['ReadMarketData','ReadTrades','RunScenario'],
   },
   paths:{
    '/api/v1/whoami':{get:{summary:'Inspect authenticated token and effective permissions','x-required-permissions':[],responses:{'200':{description:'Token identity'}}}},
    '/api/v1/curves/evaluate':{post:{summary:'Evaluate a curve at an explicit close and context','x-required-permissions':['ReadMarketData'],requestBody:{required:true,content:{'application/json':{schema:{type:'object',required:['closeId','curve','context']}}}},responses:{'200':{description:'Curve evaluation'}}}},
    '/api/v1/risk/jobs':{post:{summary:'Submit a durable risk job (D238)','x-required-permissions':['ReadMarketData','ReadTrades','RunScenario'],requestBody:{required:true,content:{'application/json':{schema:{type:'object',required:['requestId','closeId','context','bookIds','portfolioIds','bumps']}}}},responses:{'202':{description:'Risk job queued'}}}},
   },
  };
  await evaluate(`(async()=>{
   const {setupApiTokens,knownApiTokenRejection}=await import('/api-tokens-view.js');
   window.__rejections=[knownApiTokenRejection('api_token_scope_invalid'),knownApiTokenRejection('api_token_limit'),knownApiTokenRejection('api_token_outcome_unknown')];
   window.__zone='America/Chicago';
   window.__profile='admin-1';
   window.__calls=[];
   window.__failNextIssue=false;
   window.__failNextRead=false;
   window.__tokens=${JSON.stringify(initialTokens)};
   window.__audit=[
    {id:1,tokenId:'aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa',principalId:'22222222-2222-4222-8222-222222222222',event:'issued',at:'2026-12-01T15:00:00Z',operationId:'cccccccc-cccc-4ccc-8ccc-cccccccccccc',actor:'Admin User',detail:{name:'Existing market feed',tokenPrefix:'oet_12345678',scopes:['ReadMarketData'],expiresAt:'2027-01-01T15:00:00Z'}},
    {id:2,tokenId:'99999999-9999-4999-8999-999999999999',principalId:'33333333-3333-4333-8333-333333333333',event:'disabled',at:'2026-12-01T16:00:00Z',operationId:null,actor:null,detail:{name:'Retired script',tokenPrefix:'oet_99887766',reason:'principal_disabled'}},
   ];
   window.__api=async(path,body)=>{
    __calls.push({path,body});
    if(path==='admin/tokens'&&body===undefined){if(__failNextRead){const failure=__failNextRead;__failNextRead=false;if(failure==='denied')throw Object.assign(new Error('Access denied'),{code:'access_denied'});throw new TypeError('Synthetic directory refresh failure');}return {allowedScopes:['ReadMarketData','ReadTrades','RunScenario'],maxLifetimeDays:366,tokens:structuredClone(__tokens),audit:structuredClone(__audit)};}
    if(path==='admin/tokens/schema')return ${JSON.stringify(openApiSchema)};
    if(path==='time/inspect'){
     const off=body.timeZone==='America/Chicago'?'-06:00':'+00:00';
     const utc=body.timeZone==='America/Chicago'?'2027-02-01T18:30:25Z':'2027-02-01T12:30:25Z';
     const inspected={candidates:[{instant:utc,offset:off}]};
     if(window.__delayTime)return await new Promise(resolve=>{window.__resolveTime=()=>resolve(inspected);});
     return inspected;
    }
    if(path==='admin/tokens'&&body!==undefined){
     if(__failNextIssue){__failNextIssue=false;throw new TypeError('Synthetic dropped token reply');}
     const rec={id:'dddddddd-dddd-4ddd-8ddd-dddddddddddd',name:body.name,tokenPrefix:'oet_abcdef01',principalId:body.principalId,principalLogin:'alice_trader',principalName:'Alice Trader',principalKind:'human',loginKind:'human_interactive',scopes:body.scopes,createdAt:'2026-12-05T10:00:00Z',expiresAt:body.expiresAt,revokedAt:null,revocationReason:null,createdBy:'Admin User',revokedBy:null,active:true};
     __tokens=[rec,...__tokens];
     __audit=[{id:3,tokenId:rec.id,principalId:rec.principalId,event:'issued',at:'2026-12-05T10:00:00Z',operationId:body.operationId,actor:'Admin User',detail:{name:body.name,tokenPrefix:rec.tokenPrefix,scopes:body.scopes,expiresAt:body.expiresAt}},...__audit];
     const receipt={token:'oet_'+'a1b2c3d4'.repeat(8),replayed:false,record:rec};
     if(window.__delayIssue)return await new Promise(resolve=>{window.__resolveIssue=()=>resolve(receipt);});
     return receipt;
    }
    if(path.startsWith('admin/tokens/')&&path.endsWith('/revoke')){
     const id=path.split('/')[2];
     const tok=__tokens.find(t=>t.id===id);
     tok.active=false;tok.revokedAt='2026-12-05T11:00:00Z';tok.revocationReason=body.reason;tok.revokedBy='Admin User';
     __audit=[{id:4,tokenId:id,principalId:tok.principalId,event:'revoked',at:'2026-12-05T11:00:00Z',operationId:body.operationId,actor:'Admin User',detail:{name:tok.name,tokenPrefix:tok.tokenPrefix,reason:body.reason,alreadyRevoked:false}},...__audit];
     return {replayed:false,record:tok};
    }
    throw Error('Unexpected path: '+path);
   };
   window.__view=setupApiTokens(document.getElementById('host'),{
    run:work=>window.__action=work(),api:__api,busy:()=>false,zone:()=>__zone,profile:()=>__profile,
    members:()=>${JSON.stringify(members)},onDenied:()=>{window.__denied=(window.__denied??0)+1;}
   });
   await __view.load();
  })()`);

  assert.deepEqual(await evaluate('__rejections'),[true,true,false],'Definite api_token_scope_invalid and api_token_limit release pending retry while unknown outcome stays uncertain');
  const principalOptions=await evaluate("[...document.querySelectorAll('[data-api-tokens=principal] option')].map(o=>o.value)");
  assert.deepEqual(principalOptions,['','11111111-1111-4111-8111-111111111111','22222222-2222-4222-8222-222222222222'],'Only enabled human and service accounts are offered');
  assert.equal(await evaluate("document.querySelector('[data-api-tokens=expires]').value"),'','Expiry must never silently prefill');
  assert.equal(await evaluate("document.querySelectorAll('[data-api-tokens=scopes] input:checked').length"),0,'Scopes must never be silently pre-checked');

  const initialText=await evaluate('document.body.innerText');
  assert.equal(uuidPattern.test(initialText),false,'Visible token UI text must never expose raw UUIDs');
  assert.doesNotMatch(initialText,/\[object Object\]|principal_disabled/,'JSONB audit details must render as plain language, never [object Object] or raw snake_case');
  assert.match(initialText,/Existing market feed/);
  assert.match(initialText,/Retired script \(oet_99887766…\)/);
  assert.match(initialText,/Account disabled/);
  assert.match(initialText,/Read market data/);
  assert.match(initialText,/9:00 AM/);

  await evaluate("__zone='UTC';__view.refresh()");
  assert.match(await evaluate('document.body.innerText'),/3:00 PM/,'Refreshing profile zone updates token timestamps live');
  assert.equal(await evaluate("document.querySelector('[data-user-time-zone]').textContent"),'UTC','Standalone refresh updates zone label live');
  await evaluate("__zone='America/Chicago';__view.refresh()");

  await evaluate(`(()=>{
   document.querySelector('[data-api-tokens=principal]').value='11111111-1111-4111-8111-111111111111';
   document.querySelector('[data-api-tokens=name]').value='Daily desk script';
   document.querySelector('[data-api-tokens=scopes] input[value=ReadMarketData]').checked=true;
   document.querySelector('[data-api-tokens=scopes] input[value=ReadTrades]').checked=true;
   const exp=document.querySelector('[data-api-tokens=expires]');
   exp.value='2027-02-01T12:30:25';
   exp.dispatchEvent(new Event('input',{bubbles:true}));
   __failNextIssue=true;
   window.__savedStorageSetItem=Storage.prototype.setItem;Storage.prototype.setItem=function(key,value){if(key.startsWith('openetrm.admin.tokens.request.'))throw new Error('Synthetic storage failure');return __savedStorageSetItem.call(this,key,value);};
   document.querySelector('[data-api-tokens=issue-form]').requestSubmit();
  })()`);
  await evaluate('__action.catch(()=>{})');
  assert.equal(await evaluate("!document.querySelector('[data-api-tokens=pending]').hidden"),true,'Transport loss retains D238 retry banner');
  await evaluate('__view.load()');
  assert.equal(await evaluate("!document.querySelector('[data-api-tokens=pending]').hidden"),true,'Refresh retains an uncertain request when browser storage fails');
  await evaluate('Storage.prototype.setItem=__savedStorageSetItem');

  await evaluate("__failNextRead=true;document.querySelector('[data-api-tokens=retry]').click();__action.catch(()=>{})");
  const issueCalls=await evaluate("__calls.filter(c=>c.path==='admin/tokens'&&c.body)");
  assert.equal(issueCalls.length,2);
  assert.equal(issueCalls[0].body.operationId,issueCalls[1].body.operationId,'Retry reuses exact D238 operationId');
  assert.equal(issueCalls[1].body.expiresAt,'2027-02-01T18:30:25Z','Local Chicago expiry resolved to canonical UTC');
  assert.match(await evaluate("document.querySelector('[data-api-tokens=secret]').textContent"),/oet_a1b2c3d4/,'Freshly issued token secret is shown once');
  assert.equal(await evaluate("document.querySelector('[data-api-tokens=pending]').hidden"),true,'Successful issuance is no longer pending after a refresh failure');
  await evaluate('__view.load()');

  await evaluate("document.querySelector('[data-api-tokens=load-schema]').click();__action");
  const schemaText=await evaluate("document.querySelector('[data-api-tokens=schema-host]').innerText");
  assert.match(schemaText,/\/api\/v1\/curves\/evaluate/);
  assert.match(schemaText,/Read market data/);
  assert.doesNotMatch(schemaText,/\bD375\b|\bD238\b/,'Visible OpenAPI contract view strips internal decision numbers');
  await evaluate("document.querySelector('[data-api-tokens=schema-table] tbody tr:nth-child(3)').click()");
  const endpointDetail=await evaluate("document.querySelector('[data-api-tokens=schema-detail]').innerText");
  assert.match(endpointDetail,/\$OPENETRM_TOKEN/,'Curl template uses placeholder variable, never an embedded secret');
  assert.match(endpointDetail,/"mode": "at"/,'Risk job curl template uses pinned historical mode');
  assert.doesNotMatch(endpointDetail,/oet_a1b2c3d4/);

  await evaluate("document.querySelector('[data-api-tokens=tokens-table] tbody tr').click()");
  await evaluate("document.querySelector('[data-api-tokens=revoke-reason]').value='Rotated credential';document.querySelector('[data-api-tokens=revoke-form]').requestSubmit();__action");
  const revokeCalls=await evaluate("__calls.filter(c=>c.path.endsWith('/revoke'))");
  assert.equal(revokeCalls.length,1);
  assert.equal(revokeCalls[0].body.reason,'Rotated credential');
  assert.match(await evaluate("document.querySelector('[data-api-tokens=tokens-table]').innerText"),/Revoked/);

  await command('Emulation.setDeviceMetricsOverride',{width:390,height:844,deviceScaleFactor:1,mobile:true});
  assert.equal(await evaluate('document.documentElement.scrollWidth<=document.documentElement.clientWidth+1'),true,'API token workspace fits 390px viewport');
  await command('Emulation.clearDeviceMetricsOverride');

  await evaluate('__view.leave()');
  assert.equal(await evaluate("document.querySelector('[data-api-tokens=secret]').hidden"),true,'Leaving page wipes one-time secret immediately');
  await evaluate('__view.clear()');
  assert.doesNotMatch(await evaluate('document.body.innerText'),/oet_a1b2c3d4/);

  await evaluate(`(async()=>{
   await __view.load();__delayIssue=true;
   document.querySelector('[data-api-tokens=principal]').value='11111111-1111-4111-8111-111111111111';
   document.querySelector('[data-api-tokens=name]').value='Delayed script';
   document.querySelector('[data-api-tokens=scopes] input[value=ReadMarketData]').checked=true;
   const exp=document.querySelector('[data-api-tokens=expires]');exp.value='2027-02-01T12:30:25';exp.dispatchEvent(new Event('input',{bubbles:true}));
   document.querySelector('[data-api-tokens=issue-form]').requestSubmit();
   while(!window.__resolveIssue)await new Promise(resolve=>setTimeout(resolve,10));
   __view.leave();__resolveIssue();await __action;
  })()`);
  assert.equal(await evaluate("document.querySelector('[data-api-tokens=secret]').hidden"),true,'An issuance that finishes after leaving must not reveal a secret');
  assert.doesNotMatch(await evaluate('document.body.innerText'),/oet_a1b2c3d4/);
  await evaluate('__view.load()');
  assert.equal(await evaluate("!document.querySelector('[data-api-tokens=pending]').hidden"),true,'Leaving during issuance retains the exact request for reconciliation');
  await evaluate("document.querySelector('[data-api-tokens=discard]').click()");

  await evaluate(`(async()=>{
   __view.reset();await __view.load();__delayIssue=false;__failNextRead='denied';
   document.querySelector('[data-api-tokens=principal]').value='11111111-1111-4111-8111-111111111111';
   document.querySelector('[data-api-tokens=name]').value='Denied refresh';
   document.querySelector('[data-api-tokens=scopes] input[value=ReadMarketData]').checked=true;
   const exp=document.querySelector('[data-api-tokens=expires]');exp.value='2027-02-01T12:30:25';exp.dispatchEvent(new Event('input',{bubbles:true}));
   document.querySelector('[data-api-tokens=issue-form]').requestSubmit();await __action.catch(()=>{});
  })()`);
  assert.equal(await evaluate('__denied'),1,'A denied refresh clears administrative access');
  assert.equal(await evaluate("document.querySelector('[data-api-tokens=secret]').hidden"),true,'A denied refresh wipes the secret');

  await evaluate(`(async()=>{
   __view.reset();await __view.load();__delayIssue=true;window.__resolveIssue=undefined;
   document.querySelector('[data-api-tokens=principal]').value='11111111-1111-4111-8111-111111111111';
   document.querySelector('[data-api-tokens=name]').value='Old actor request';
   document.querySelector('[data-api-tokens=scopes] input[value=ReadMarketData]').checked=true;
   const exp=document.querySelector('[data-api-tokens=expires]');exp.value='2027-02-01T12:30:25';exp.dispatchEvent(new Event('input',{bubbles:true}));
   document.querySelector('[data-api-tokens=issue-form]').requestSubmit();
   while(!window.__resolveIssue)await new Promise(resolve=>setTimeout(resolve,10));
   __profile='admin-2';__view.reset();__resolveIssue();await __action;
  })()`);
  assert.equal(await evaluate("document.querySelector('[data-api-tokens=secret]').hidden"),true,'An old actor response cannot reveal a secret');
  assert.equal(await evaluate("sessionStorage.getItem('openetrm.admin.tokens.request.admin-2')"),null,'An old actor response cannot retain a request for the new actor');

  const posts=await evaluate("__calls.filter(c=>c.path==='admin/tokens'&&c.body).length");
  await evaluate(`(async()=>{
   __view.reset();await __view.load();__delayIssue=false;__delayTime=true;
   document.querySelector('[data-api-tokens=principal]').value='11111111-1111-4111-8111-111111111111';
   document.querySelector('[data-api-tokens=name]').value='Abandoned request';
   document.querySelector('[data-api-tokens=scopes] input[value=ReadMarketData]').checked=true;
   const exp=document.querySelector('[data-api-tokens=expires]');exp.value='2027-02-01T12:30:25';exp.dispatchEvent(new Event('input',{bubbles:true}));
   document.querySelector('[data-api-tokens=issue-form]').requestSubmit();
   while(!window.__resolveTime)await new Promise(resolve=>setTimeout(resolve,10));
   __view.leave();__resolveTime();await __action;
  })()`);
  assert.equal(await evaluate("__calls.filter(c=>c.path==='admin/tokens'&&c.body).length"),posts,'Leaving while expiry resolves cannot start issuance');
 }
));

test('Crude parcels workspace renders stage rail, GOV/GSV/NSV custody chart, allocation bars, and split lineage from backend figures',options,()=>withBrowserPage(
 '<link rel="stylesheet" href="/vendor/tabulator.css"><link rel="stylesheet" href="/app.css"><main id="host"></main>',
 async evaluate=>{
  const directory={
   profile:'crude_parcel_movement_v1',ownerId:'owner-1',
   context:{contextId:'ctx-1',effectiveOn:'2026-12-01',knownAt:'2026-12-01T20:00:00Z'},
   at:'2026-12-01T20:00:00Z',historical:false,canWrite:true,totalCount:1,page:1,pageSize:25,hasMore:false,
   parcels:[{
    id:'p-1',parcelKey:'CR-2026-001',parentParcelId:'p-0',parentParcelKey:'CR-2026-000',
    transportMode:'marine_vessel',legalEntityId:'le-1',legalEntityName:'North Desk LLC',
    gradeCode:'WTI',gradeName:'WTI Midland',quantityCode:'bbl',unitSymbol:'bbl',
    originFacility:'HOUSTON_TERM',originPoint:'BERTH_1',destinationFacility:'ROTTERDAM_TERM',destinationPoint:'JETTY_4',
    stage:'in_transit',liftingFrom:'2026-12-01T08:00:00Z',liftingTo:'2026-12-02T08:00:00Z',
    carrierReference:'MT SYNTHETIC STAR',plannedQuantity:'100000',supplyGoverningQuantity:'99850',
    dispositionGoverningQuantity:'99620',splitOutQuantity:'20000',supplyAllocated:'65000',dispositionAllocated:'55000',
    stateVersion:4,effectiveAt:'2026-12-01T12:00:00Z',
   }],
   choices:{legalEntities:[],deliveryPoints:[]},
  };
  const detail={
   profile:'crude_parcel_movement_v1',ownerId:'owner-1',
   context:directory.context,at:directory.at,historical:false,canWrite:true,stateVersion:4,hasFutureHeads:false,
   parcel:{
    id:'p-1',parcelKey:'CR-2026-001',parentParcelId:'p-0',parentParcelKey:'CR-2026-000',parentSplitId:'sp-0',
    transportMode:'marine_vessel',legalEntityId:'le-1',legalEntityRevision:1,legalEntityName:'North Desk LLC',
    deliveryReferenceCatalogId:'cat-1',deliveryReferenceRevisionId:'rev-1',commodityCode:'crude',gradeCode:'WTI',gradeName:'WTI Midland',
    quantityCode:'bbl',unitSymbol:'bbl',originFacilityCode:'HOUSTON_TERM',originFacilityName:'Houston Terminal',
    originCustodyPointCode:'BERTH_1',originCustodyPointName:'Berth 1',destinationFacilityCode:'ROTTERDAM_TERM',destinationFacilityName:'Rotterdam Terminal',
    destinationCustodyPointCode:'JETTY_4',destinationCustodyPointName:'Jetty 4',effectiveAt:'2026-12-01T12:00:00Z',
   },
   assessment:{profile:'crude_parcel_movement_v1',activities:[],measures:[],constraints:[]},
   assessmentQuantityLabel:'bbl',
   balances:{
    stage:'in_transit',stageRevision:3,plannedQuantity:'100000',
    supplyGoverningQuantity:'99850',dispositionGoverningQuantity:'99620',
    supplyGoverningStale:false,dispositionGoverningStale:false,
    totalSplitOut:'20000',netSupplyCapacity:'79850',netDispositionCapacity:'79620',
    supplyAllocated:'65000',supplyUnallocated:'14850',
    saleAllocated:'45000',ownedInventoryAllocated:'10000',dispositionUnallocated:'24620',
    commercialBasisVariance:'-230',activeRoleTotals:{load_shore:'99850',discharge_shore:'99620'},
   },
   discrepancies:[{
    code:'load_to_discharge_shore',label:'Load shore vs Discharge shore',baselineRole:'load_shore',comparisonRole:'discharge_shore',
    baselineQuantity:'99850',comparisonQuantity:'99620',deltaVolume:'-230',deltaPercent:'-0.23',state:'within_limit',basis:'explicit_tolerance_percent',
   }],
   stages:[{id:'st-1',revision:3,previousId:null,stage:'in_transit',liftingFrom:'2026-12-01T08:00:00Z',liftingTo:'2026-12-02T08:00:00Z',quantity:'100000',carrierReference:'MT SYNTHETIC STAR',discrepancyTolerancePercent:'0.5',effectiveAt:'2026-12-01T12:00:00Z',evidence:'BOL issued'}],
   splits:[],
   children:[{id:'sp-1',parentStageId:'st-1',childParcelId:'p-2',childParcelKey:'CR-2026-001-A',quantity:'20000',effectiveAt:'2026-12-01T14:00:00Z',evidence:'Sub-lot carved'}],
   measurements:[
    {id:'m-1',role:'load_shore',ticketKey:'LOAD-1',revision:1,previousId:null,method:'api_mpms_11_1_2004_ad2_v1',observedAt:'2026-12-01T10:00:00Z',commodityGroup:'crude_oil',grossObservedVolume:'100400',observedTemperature:'72',temperatureScale:'fahrenheit',gaugePressurePsi:'15',densityBasis:'api_60f',densityInput:'39.6',glassHydrometerCorrection:false,bswPercent:'0.15',meterFactor:'1.0000',vcfDecimalPlaces:5,volumeDecimalPlaces:2,obqRobVolume:null,density60:'826.5',api60:'39.6',ctl:'0.99600',cpl:'1.00000',vcf:'0.99600',grossStandardVolume:'100000',netStandardVolume:'99850',effectiveAt:'2026-12-01T10:05:00Z',evidence:'Load shore LACT'},
    {id:'m-2',role:'discharge_shore',ticketKey:'DISC-1',revision:1,previousId:null,method:'direct_certified_nsv_v1',observedAt:'2026-12-05T10:00:00Z',commodityGroup:null,grossObservedVolume:null,observedTemperature:null,temperatureScale:null,gaugePressurePsi:null,densityBasis:null,densityInput:null,glassHydrometerCorrection:null,bswPercent:'0.18',meterFactor:null,vcfDecimalPlaces:null,volumeDecimalPlaces:2,obqRobVolume:null,density60:null,api60:null,ctl:null,cpl:null,vcf:null,grossStandardVolume:'99800',netStandardVolume:'99620',effectiveAt:'2026-12-05T10:05:00Z',evidence:'Outturn inspector'},
   ],
   activeMeasurementIds:['m-1','m-2'],
   governingSelections:[],
   currentGoverning:{id:'g-1',revision:1,supplyBasisKind:'measurement',supplyMeasurementId:'m-1',dispositionBasisKind:'measurement',dispositionMeasurementId:'m-2'},
   allocationPlans:[{id:'ap-1',revision:1,kind:'allocate',effectiveAt:'2026-12-01T16:00:00Z',evidence:'Initial allocation',lines:[
    {ordinal:1,role:'supply',custodySide:'origin',tradeId:'t-1',tradeRevision:1,tradeReference:'TR-CR-001',quantity:'65000',nativeEventId:null},
    {ordinal:2,role:'sale',custodySide:'destination',tradeId:'t-2',tradeRevision:1,tradeReference:'TR-CR-002',quantity:'45000',nativeEventId:null},
    {ordinal:3,role:'owned_inventory',custodySide:'destination',tradeId:null,tradeRevision:null,tradeReference:null,quantity:'10000',nativeEventId:null},
   ]}],
   currentAllocationPlanId:'ap-1',currentAllocationPlanIsRelease:false,
   choices:{supplyTrades:[],saleTrades:[],deliveryPoints:[],activeMeasurements:[]},
  };
  await evaluate(`(async()=>{
   const {setupCrudeParcels}=await import('/crude-parcels-view.js');
   window.__opened=[];
   const view=setupCrudeParcels(document.getElementById('host'),{
    api:async(path,body)=>{
     if(path==='crude/parcels/directory')return ${JSON.stringify(directory)};
     if(path==='crude/parcels/read'){__opened.push(body.parcelId);return ${JSON.stringify(detail)};}
     throw Error('Unexpected '+path);
    },
    act:w=>w(),busy:()=>false,zone:()=>'UTC',identity:()=>'trader-1',permission:()=>true,
    context:()=>({effectiveOn:'2026-12-01',knowledgeMode:'current',retained:null,convention:'facility_business_date_end_utc_v1'}),
    changed:()=>{},
   });
   await view.load();
   for(let i=0;i<50&&!document.querySelector('[data-crude-parcels=directory] .tabulator-row');i++)await new Promise(r=>setTimeout(r,20));
   document.querySelector('[data-crude-parcels=directory] .tabulator-row').click();
   for(let i=0;i<50&&!document.querySelector('[data-crude-visual=board]');i++)await new Promise(r=>setTimeout(r,20));
  })()`);

  assert.equal(await evaluate("document.querySelector('[data-crude-visual=stage-rail] [data-stage-current]')?.dataset.stage"),'in_transit');
  assert.equal(await evaluate("!!document.querySelector('[data-crude-visual=custody-chart] canvas')"),true,'Custody GOV/GSV/NSV chart draws on canvas');
  assert.equal(await evaluate("!!document.querySelector('.crude-discrepancy-card.tone-good')"),true,'Real backend within_limit state renders with green tone-good class');
  const visualText=await evaluate("document.querySelector('[data-crude-visual=board]').innerText");
  assert.match(visualText,/65000/);
  assert.match(visualText,/14850/);
  assert.match(visualText,/Within tolerance/i);
  assert.match(visualText,/Explicit tolerance %/);
  assert.match(visualText,/CR-2026-000/);
  assert.match(visualText,/CR-2026-001-A/);
  assert.doesNotMatch(await evaluate("document.querySelector('[data-crude-parcels=detail]').innerText"),/api_mpms_11_1_2004_ad2_v1|direct_certified_nsv_v1|within_limit|explicit_tolerance_percent/);
  await evaluate("document.querySelector('[data-crude-visual=lineage-child]').click()");
  assert.equal(await evaluate("__opened.at(-1)"),'p-2','Clicking a lineage child chip opens the child parcel');
 }
));

test('Vol surfaces renders fit-coverage summary and loads close sweeps on demand without unsolicited calls',options,()=>withBrowserPage(
 '<link rel="stylesheet" href="/app.css"><section id="vol-surfaces-page"></section>',
 async evaluate=>{
  await evaluate(`(async()=>{
   const {setupVolSurfaces}=await import('/vol-surface-view.js');
   const model='smile_quadratic_log_moneyness_v1';
   const defId='44444444-4444-4444-8444-444444444444';
   const publishedDef={id:defId,version:1,generation:1,state:'published',code:'ng_default',name:'Gas Vol Default',
    product:{referenceCatalogId:'r1',referenceRevisionId:'r2',code:'ng',name:'Natural gas options',exerciseStyle:'american'},
    model,solverPolicy:'american_futures_option_crr_v1',publicationOrder:1,publishedAt:'2026-10-16T15:00:00Z',knownFrom:'2026-10-16T15:00:01Z',
    activeShockDefault:{id:'55555555-5555-4555-8555-555555555555',revision:1,default:{basis:'absolute',amount:'0.01'},effectiveAt:null,knownAt:'2026-10-16T15:00:01Z',reason:'Initial'}};
   window.__calls=[];window.__openedJobs=false;window.__zone='UTC';
   const api=async(path,body)=>{
    __calls.push({path,body});
    if(path.startsWith('reference/catalog'))return {definitionRevisionId:'d',rows:[{code:'ng',name:'Natural gas options'}],hasMore:false};
    if(path==='vol-surfaces/library')return {definitionRevisionId:'d',snapshotId:'s',model,product:body.product??null,offset:0,pageSize:48,surfaces:[],hasMore:false,canFit:true};
    if(path==='vol-surfaces/axes')return {definitionRevisionId:'d',snapshotId:'s',model,initialAxis:'strike_v1',axes:[{id:'strike_v1',label:'Strike',unit:'USD',preset:{name:'Preset',points:[{id:'k1',value:'3',label:'3.00'}]},reversed:false}],requiresRefit:false,canFit:true,job:null,legacy:false,surfaceDefinition:null,shockDefault:null,definitions:[publishedDef],selectedDefinition:publishedDef,sensitivities:{offered:null,clocks:[],clockRequired:false}};
    if(path==='vol-surfaces/read')return {definitionRevisionId:'d',snapshotId:'s',model,state:'fitted',revision:{id:'fit-1',knownFrom:'2026-12-01T21:00:00Z',inputsRevised:false},surfaceDefinition:{id:defId,version:1,code:'ng_default',name:'Gas Vol Default'},shockDefault:null,definitions:[publishedDef],selectedDefinition:publishedDef,canFit:true,job:{id:'j1',state:'completed',errorCode:null},legacy:false,sensitivities:{offered:null,clocks:[],clockRequired:false},
     surface:{modelId:model,strikeAxis:['3.00'],expiries:[
      {expiryAt:'2027-01-25T19:30:00Z',underlyingCode:'NGF27',futures:'3.20',status:'fitted',parameters:{a:'0.42',b:'0.00',c:'0.00'},points:4,rmsResidual:'0.0012',maxAbsResidual:'0.0020',grid:[{strike:'3.00',logMoneyness:'-0.0645',fitted:'0.42'}],atTheMoneyStrike:'3.20',daysToExpiry:'55',yearFraction:'0.15',timeLabel:'55d',nodes:[{pointId:'k1',axisValue:'3',label:'3.00',logMoneyness:'-0.0645',strike:'3.00',fitted:'0.42',covered:true,reason:null}]},
      {expiryAt:'2027-02-24T19:30:00Z',underlyingCode:'NGG27',futures:'3.15',status:'vol_fit_insufficient_strikes',parameters:null,points:1,rmsResidual:null,maxAbsResidual:null,grid:[],atTheMoneyStrike:'3.15',daysToExpiry:'85',yearFraction:'0.23',timeLabel:'85d',nodes:[]},
     ],series:[],sensitivities:null,projection:{numericalPolicy:'n',normalImplementation:'n',tolerance:'0.01',axes:[{id:'strike_v1',label:'Strike',unit:'USD',preset:{name:'Preset',points:[{id:'k1',value:'3',label:'3.00'}]},reversed:false}],x:{id:'strike_v1',label:'Strike',unit:'USD',ticks:[{id:'k1',value:'3',label:'3.00'}],reversed:false},depth:{id:'time',label:'Time',unit:'years',ticks:[],reversed:false},height:{id:'vol',label:'Volatility',unit:'%',ticks:[],reversed:false}}}};
    if(path==='jobs')return {total:1,page:0,jobs:[{id:'sweep-1',name:'NYMEX close vol sweep',operation:'vol_surface_close_sweep_v1',state:'active',dueAt:'2026-12-01T21:05:00Z',runs:[{startedAt:'2026-12-01T21:05:00Z'}]}]};
    if(path==='jobs/vol-surface-sweeps/sweep-1')return {job:{id:'sweep-1',name:'NYMEX close vol sweep',state:'active'},enrollmentId:'enr-1',enrollmentRevision:2,source:{session:'demo_close_1600',from:'2026-12-01',to:'2026-12-10',pageLimit:10,dispatchLimit:10},targets:[{id:defId,version:1,code:'ng_default',name:'Gas Vol Default',product:'ng',model,solverPolicy:'american_futures_option_crr_v1'}],sweptThrough:{id:'c-1',businessDate:'2026-12-01',at:'2026-12-01T21:00:00Z'},inProgress:null,scans:[{runId:'r-1',closeId:'c-1',businessDate:'2026-12-01',items:1,dispatched:1,backpressure:false,more:false,recordedAt:'2026-12-01T21:05:00Z',dispatches:[{definitionId:defId,definitionVersion:1,code:'ng_default',name:'Gas Vol Default',product:'ng',model,state:'queued',reason:null,riskJobId:'rj-1',riskJobState:'completed',riskJobError:null,surfaceRevisionId:'fit-1'}]}]};
    throw Error('Unexpected '+path);
   };
   window.__volView=setupVolSurfaces({api,context:()=>({snapshotId:'s',convention:'futures_option_premium_v1',knowledgeMode:'current'}),historical:()=>false,zone:()=>__zone,identity:()=>'trader-1',
    frames:{here:()=>({at:'2026-12-01T21:00:00Z',close:{session:'demo_close_1600',businessDate:'2026-12-01'},closeId:'c-1'}),sessionName:s=>s,offered:()=>null,open:()=>{}},chain:()=>{},openJobs:()=>{__openedJobs=true;}});
   await __volView.open('ng');
  })()`);

  assert.equal(await evaluate("__calls.some(c=>c.path==='jobs')"),false,'Jobs are not polled until requested');
  const covText=await evaluate("document.querySelector('[data-vol-coverage=summary]').innerText");
  assert.match(covText,/1 fitted/i);
  assert.match(covText,/1 unfitted/i);
  assert.match(covText,/\b4\b/,'Fit points count only fitted expiries (4, not 4+1)');
  assert.match(await evaluate("document.querySelector('[data-vol-coverage=pills]').innerText"),/RMS 0\.12 vol pts/,'Expiry coverage pill formats RMS in vol pts');
  await evaluate("(async()=>{document.querySelector('[data-vol-sweeps=load]').click();await new Promise(r=>setTimeout(r,80));})()");
  const sweepText=await evaluate("document.querySelector('[data-vol-sweeps=panel]').innerText");
  assert.match(sweepText,/NYMEX close vol sweep/);
  assert.match(sweepText,/Published/);
  assert.match(sweepText,/9:05 PM/);
  assert.equal(await evaluate("document.querySelector('[data-vol-sweeps=panel] .table-search')?.disabled"),false,'Sweep report table filter input must remain enabled after load');
  await evaluate("(async()=>{__zone='America/Chicago';await __volView.refresh();})()");
  assert.match(await evaluate("document.querySelector('[data-vol-sweeps=panel]').innerText"),/3:05 PM/,'Sweep job picker timestamp refreshes live on timezone switch');
  await evaluate("document.querySelector('[data-vol-sweeps=open-jobs]').click()");
  assert.equal(await evaluate('__openedJobs'),true);
 }
));

test('Exchange intake links directly to Risk -> Margin, handles live lowercase currencyCode vs uppercase ISO, respects permissions, and isolates per-commodity SPAN charges',options,()=>withBrowserPage(
 '<link rel="stylesheet" href="/vendor/tabulator.css"><link rel="stylesheet" href="/app.css"><section id="ex-host"></section><section id="mg-host"></section>',
 async evaluate=>{
  const statement={
   id:'cs-1',batchId:'b-1',provenanceKind:'OperatorRetainedFile',connectorId:'cme_clearing_statements',
   statementId:'CME-STMT-20261201-01',revisionNumber:1,predecessorStatementId:null,
   clearingHouseCode:'CME',clearingFirmCode:'FCM-01',accountCode:'HOUSE-001',accountClass:'HouseProprietary',
   businessDate:'2026-12-01',asOfUtc:'2026-12-01T21:30:00Z',sourceVersion:'operator_upload_v1',
   documentSha256:'a'.repeat(64),
   positions:[{exchangeCode:'NYMEX',productCode:'NG',contractCode:'NG_202701',maturityPeriod:'2027-01',instrumentKind:'Future',optionRight:null,strikePrice:null,longLots:'10',shortLots:'0',settlementPrice:'3.25',currencyCode:'USD',variationMarginAmount:'1200.00'}],
   requirements:[
    {component:'InitialMargin',currencyCode:'USD',amount:'15000.00',methodCode:'SPAN',programCode:'HOUSE'},
    {component:'MaintenanceMargin',currencyCode:'USD',amount:'13500.00',methodCode:'SPAN',programCode:'HOUSE'},
   ],
   publicationOrder:1,
  };
  const intakeWorkspace={
   catalogId:'40000000-0000-0000-0000-000000000001',
   definitionRevisionId:'60000000-0000-0000-0000-000000000001',
   working:true,canEdit:false,canReadTrades:true,canRunScenario:true,syntheticImportEnabled:false,
   defaultBusinessDate:'2026-12-01',defaultObservedAtUtc:'2026-12-01T21:00:00Z',
   summary:{batchCount:1,settlementCount:0,promotedCount:0,mappingCount:0,clearingStatementCount:1,executionCount:0,bookedExecutionCount:0,accountMappingCount:0},
   mappings:[],accountMappings:[],batches:[],settlements:[],clearingStatements:[statement],executions:[],
   seriesChoices:[],sourceChoices:[],bookChoices:[],counterpartyChoices:[],legalEntityChoices:[],
  };
  // Mirrors real live MarginAnalyticsStore output: lowercase currencyCode ('eur','usd') + uppercase currencyDisplayCode ('EUR','USD').
  const marginEval={
   methodology:'LocalSpanRiskArray',adapterId:'clean_room_span_risk_array',methodFamily:'CmeSpanLegacy',
   methodVersion:'1.0',softwareVersion:'1.0',parameterSetVersion:'p1',resultKind:'InternalEstimate',
   isOfficialClearingStatement:false,grossPositionMargined:false,
   valuationAtUtc:'2026-12-01T21:00:00Z',knowledgeCutoffUtc:'2026-12-01T21:00:00Z',
   provenanceNotice:'Internal SPAN risk-array estimate.',
   currencySummaries:[
    {currencyCode:'eur',currencyDisplayCode:'EUR',portfolioInitialMargin:'5000.00',maintenanceMargin:'4500.00',standaloneImSum:'5000.00',nettingBenefit:'0.00',portfolioBasePv:'0',portfolioDownPv:'-5000',portfolioUpPv:'5000',totalExecutionPnl:'0.00',worstScenario:'Span16PointWorst',contractCount:1,tradePositionCount:1,inputSha256:'e'.repeat(64),outputSha256:'f'.repeat(64)},
    {currencyCode:'usd',currencyDisplayCode:'USD',portfolioInitialMargin:'14200.00',maintenanceMargin:'12780.00',standaloneImSum:'14200.00',nettingBenefit:'0.00',portfolioBasePv:'1000',portfolioDownPv:'-13200',portfolioUpPv:'15200',totalExecutionPnl:'500.00',worstScenario:'Span16PointWorst',contractCount:1,tradePositionCount:1,inputSha256:'b'.repeat(64),outputSha256:'c'.repeat(64)},
   ],
   contracts:[
    {contractKey:'NYMEX/NG/2027-01',exchangeCode:'NYMEX',productCode:'NG',futuresSeriesCode:'NGF27',commodityCode:'natural_gas',curveCode:'henry_hub',maturityPeriod:'2027-01',currencyCode:'usd',currencyDisplayCode:'USD',bookNames:'Gas Desk',longLots:'10',shortLots:'0',netLots:'10',markPrice:'3.25',shockSize:'0.10',basePv:'1000',downShockPv:'-13200',upShockPv:'15200',standaloneIm:'14200.00',portfolioContribution:'14200.00',executionPnl:'500.00',grossNotional:'325000',positionCount:1},
   ],
   components:[
    {currencyCode:'usd',currencyDisplayCode:'USD',component:'InitialMargin',groupCode:null,amount:'14200.00',explanation:'Portfolio IM'},
    {currencyCode:'usd',currencyDisplayCode:'USD',component:'DeliveryAddOn',groupCode:'NG',amount:'500.00',explanation:'NG spot charge'},
    {currencyCode:'usd',currencyDisplayCode:'USD',component:'DeliveryAddOn',groupCode:'CL',amount:'700.00',explanation:'CL spot charge'},
   ],
   excludedPositions:[],
  };
  await evaluate(`(async()=>{
   const {setupExchangeIntake}=await import('/exchange-intake.js');
   const {setupMarginWorkbench}=await import('/margin-workbench.js');
   window.__handoff=null;window.__returned=false;window.__canRisk=false;
   const api=async(path,body)=>{
    if(path.startsWith('exchange-intake'))return {...${JSON.stringify(intakeWorkspace)},canRunScenario:__canRisk};
    if(path==='margin/catalog')return {convention:'futures_v1',valuationAtUtc:'2026-12-01T21:00:00Z',knowledgeCutoffUtc:'2026-12-01T21:00:00Z',working:true,totalFuturesPositions:1,valuedFuturesPositions:1,unvaluedFuturesPositions:0,books:[],portfolios:[],methodologies:[{id:'NativeScenarioScan',label:'Futures Scenario Scan',methodFamily:'InternalScenarioScan',methodVersion:'1.0',resultKind:'InternalEstimate',requiresExternalEntitlement:false,summary:'Scenario scan'}]};
    if(path==='margin/evaluate')return ${JSON.stringify(marginEval)};
    throw Error('Unexpected '+path);
   };
   const margin=setupMarginWorkbench(document.getElementById('mg-host'),{
    api,zone:()=>'UTC',busy:()=>false,
    context:()=>({snapshotId:'s',convention:'futures_v1',knowledgeMode:'current'}),
    openExchangeIntake:()=>{__returned=true;},
   });
   const ex=setupExchangeIntake(document.getElementById('ex-host'),{
    api,zone:()=>'UTC',busy:()=>false,snapshotId:()=>'s',
    openInMargin:async st=>{__handoff=st;await margin.loadWithStatement(st);},
   });
   await ex.load();
   document.querySelector('[data-exchange-tab=statements]').click();
   await new Promise(r=>setTimeout(r,50));
   document.querySelector('[data-exchange-table=statements] .tabulator-row').click();
   await new Promise(r=>setTimeout(r,50));
   window.__buttonHiddenWithoutRisk=!document.querySelector('[data-exchange=open-in-margin]');
   __canRisk=true;
   await ex.load();
   document.querySelector('[data-exchange-tab=statements]').click();
   await new Promise(r=>setTimeout(r,50));
   document.querySelector('[data-exchange-table=statements] .tabulator-row').click();
   await new Promise(r=>setTimeout(r,50));
   document.querySelector('[data-exchange=open-in-margin]').click();
   await new Promise(r=>setTimeout(r,80));
  })()`);

  assert.equal(await evaluate('__buttonHiddenWithoutRisk'),true,'Open in Risk -> Margin is hidden when user lacks RunScenario permission');
  assert.equal(await evaluate("__handoff?.accountCode"),'HOUSE-001');
  assert.equal(await evaluate("!!document.querySelector('[data-margin=clearing-compare-chart] canvas')"),true,'Side-by-side clearing vs calculated chart draws even when backend currencyCode is lowercase usd');
  const compareText=await evaluate("document.querySelector('[data-margin=clearing-compare]').innerText");
  assert.match(compareText,/CME · HOUSE-001/);
  assert.match(compareText,/15000\.00/);
  assert.match(compareText,/14200\.00/);
  assert.match(compareText,/Clearing-house stated requirement/);
  assert.doesNotMatch(compareText,/Delivery add-on|\b500\.00\b/i,'Per-commodity DeliveryAddOn is not misattributed as a portfolio total in clearing comparison');
  assert.match(compareText,/Per-commodity component charges/i);
  await evaluate("document.querySelector('[data-margin=return-exchange]').click()");
  assert.equal(await evaluate('__returned'),true);
 }
));
