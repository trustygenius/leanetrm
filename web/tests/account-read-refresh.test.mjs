import test from 'node:test';
import assert from 'node:assert/strict';
import vm from 'node:vm';
import {readFile} from 'node:fs/promises';
import {transform} from 'esbuild';
import {createAsyncReadClient} from '../dist/async-read-client.js';
import {closeConventionProfile} from '../dist/close-convention-profile.js';
import {preferenceSession} from '../dist/preference-session.js';
import {newPreferences} from '../dist/preferences.js';
import {startReads} from '../dist/start-reads.js';

// Execute the actual account-refresh entry points while access is pending. The
// isolated view stubs have no account or database; SSE uses the real dispatcher.
const source=await readFile(new URL('../src/app.ts',import.meta.url),'utf8');
const entryPoint=name=>{
 const match=source.match(new RegExp(`(?:async )?function ${name}\\([^\\n]*?\\{[^]*?\\n\\}`));
 if(['cancelCurveRead','loadProfile'].includes(name))return source.match(new RegExp(`(?:async )?function ${name}\\([^\\n]+\\}`))[0];
 assert.ok(match,`Missing account entry point ${name}`);return match[0];
};
const compiled=async names=>(await transform(names.map(entryPoint).join('\n'),{loader:'ts',target:'es2022'})).code;
const script=await compiled(['cancelCurveRead','openProfile','loadIdentity']);
// The views an account change resets.
const views=['endOfDay','recInventory','settlementStatements','settlementDocuments','documentRegister','tradeChanges','exchangeIntake','fxWorkspace','isoMarkets','isoAuctions','marginWorkbench','structuredPower','closeConventionDefaults','lifecycle','physicalOperations','deliverySetup','referenceConsole','curveWorkspace','customCurves',
 'volSurfaces','optionChains','riskJobs','riskViewsNav','facilities','facilityViewsNav','jobs','dashboard','deliveryPrices','intervalSeries','intervalCurves','ppa','gas','crude',
 'lng','gasSetup','crudeSetup','referenceEditor','parties','unitConverter','futures','power','touProducts','schedules','dateEditor','closeDetails','priceSetup',
 'curveDefinitions','volSurfaceDefinitions','administration','aiSettings','agentGrants','referenceNavigation','marketCalendar','accessPolicy','tradeChangePolicy','assistantPolicy','issueReportPolicy','issueReports'];
const switchScript=(await transform([
 source.match(/^function renderProfileIdentity[^\n]+/m)?.[0],
 source.match(/^async function profileChoices[^\n]+/m)?.[0],
 source.match(/^\$\('open'\)\.onclick=[^\n]+/m)?.[0],
].map(value=>{assert.ok(value,'Missing account switch entry point');return value;}).join('\n'),{loader:'ts',target:'es2022'})).code;
const flush=()=>new Promise(resolve=>setImmediate(resolve));
class Source extends EventTarget{
 closed=false;
 close(){this.closed=true;}
 emit(type,value){this.dispatchEvent(new MessageEvent(type,{data:JSON.stringify(value)}));}
}

test('permission refresh retires pending reads before temporarily clearing account context',async()=>{
 const nodes=new Map(),node=id=>{if(!nodes.has(id))nodes.set(id,{dataset:{},replaceChildren(){},closest(){return this;}});return nodes.get(id);};
 const noop=()=>{},curveController=new AbortController(),pageController=new AbortController();
 let locationResets=0,parkLoanResets=0,transportResets=0,pointResets=0,markResets=0,perspectiveResets=0,roadmapShown='gas';const productResets=[];
 const context={currentProfile:'synthetic-reader',viewHistory:[{}],inspectedContexts:new Map([['old',{}]]),navigation:{context:{contextId:'synthetic-retained-context',knownThrough:4}},
  permissions:['ReadMarketData'],marketGeneration:0,curveRead:curveController,pageRead:{controller:pageController},schedulingRoadmap:{show:desk=>{roadmapShown=desk;}},perspectives:{reset(){perspectiveResets++;}},lastListedBlotterViews:'[]',
  $:node,select:node,choose:noop,forgetCurveQuery:noop,clearPrices:noop,clearReference:noop,setCurveNames:noop,renderBlotterViews:noop,scheduleWorkspace:undefined,
  gasLocations:{reset(){locationResets++;}},parkLoan:{reset(){parkLoanResets++;}},transportTicket:{reset(){transportResets++;}},pointTraderMark:{reset(){pointResets++;}},curveMarks:{reset(){markResets++;}}};
 for(const name of views)
  context[name]={reset:noop,invalidate:noop,clear:noop};
 const assistantResets=[];for(const name of ['assistant','ask'])context[name]={reset:()=>assistantResets.push(name)};
 for(const name of ['headerReporting','reportingDefaultFields'])context[name]={forget:()=>assistantResets.push(name)};
 let closeClears=0;
 context.closeDetails.clear=()=>closeClears++;
 for(const name of ['exchangeIntake','fxWorkspace','isoMarkets','isoAuctions','marginWorkbench','recInventory','structuredPower','optionChains','volSurfaceDefinitions'])context[name]={reset:()=>productResets.push(name),leave:()=>{}};
 context.appModules={resetAll:hidePage=>{for(const [name,id] of [['recInventory','rec-inventory-page'],['isoMarkets','iso-markets-page'],['isoAuctions','iso-auctions-page'],['structuredPower','physical-power-page'],['deliveryPrices','delivery-page'],['ppa','ppa-page'],['power','power-page']]){context[name].reset();hidePage(id);}context.touProducts.reset();}};
 let stream,submitted,accessReads=0,denyAccess;
 const heldAccess=new Promise((resolve,reject)=>{denyAccess=reject;});
 context.api=async path=>{assert.equal(path,'access');return ++accessReads===1?{permissions:['ReadMarketData','ReadTrading']}:heldAccess;};
 const protocol='async_reads_v1',channelId='10000000-0000-4000-8000-000000000001';
 context.readClient=createAsyncReadClient({getIdentity:()=>({profile:context.currentProfile,context:context.navigation?.context??null}),
  post:async(path,body)=>{
   if(path.endsWith('/channels'))return {protocol,channelId,profile:context.currentProfile,context:context.navigation.context,admissionWindowMs:230000};
   if(path.endsWith('/cancel'))return {...body,state:'cancellation_requested'};
   submitted=body;return {channelId,requestId:body.requestId,state:'accepted'};
  },createEventSource:()=>stream=new Source()});
 vm.createContext(context);vm.runInContext(script,context);
 const pending=context.readClient.read('curve.shapes.v1',{snapshotId:'20000000-0000-4000-8000-000000000001'}).then(()=> 'installed',error=>error.code);
 let refreshing;
 try{
  await flush();stream.emit('ready',{protocol,channelId});await flush();assert.ok(submitted);
  refreshing=context.openProfile().catch(error=>error.message);await flush();
  assert.equal(accessReads,2,'a changed permission list must enter identity refresh and await fresh access');
  assert.equal(roadmapShown,null,'the former desk roadmap must clear while fresh access is pending');
  assert.deepEqual(assistantResets,['assistant','ask','headerReporting','reportingDefaultFields'],'the former conversation and reporting choices must clear while fresh access is pending');
  assert.equal(closeClears,1,'clear the previous close recording while fresh access is pending');
  assert.equal(perspectiveResets,1,'perspectives must release the previous account state before fresh access returns');
  assert.equal(locationResets,1);assert.equal(node('gas-locations-page').hidden,true);
  assert.equal(parkLoanResets,1,'the Park and loan ticket must release the previous account draft');
  assert.equal(transportResets,1,'the Transport ticket must release the previous account draft');
  assert.deepEqual(productResets.sort(),['exchangeIntake','fxWorkspace','isoAuctions','isoMarkets','marginWorkbench','optionChains','recInventory','structuredPower','volSurfaceDefinitions'],'Exchange intake, FX markets, ISO markets/auctions, margin, REC, power, options and surface definitions must each release the prior account state before access returns');
  assert.equal(node('exchange-intake-page').hidden,true,'the previous account intake view must be hidden while access is pending');
  assert.equal(node('fx-markets-page').hidden,true,'the previous account FX markets view must be hidden while access is pending');
  assert.equal(node('iso-markets-page').hidden,true,'the previous account ISO markets view must be hidden while access is pending');
  assert.equal(node('iso-auctions-page').hidden,true,'the previous account ISO auctions view must be hidden while access is pending');
  assert.equal(node('margin-page').hidden,true,'the previous account margin view must be hidden while access is pending');
  assert.equal(node('rec-inventory-page').hidden,true,'the previous account REC view must be hidden while access is pending');
  assert.equal(node('physical-power-page').hidden,true,'the previous account power view must be hidden while access is pending');
  assert.equal(node('options-page').hidden,true,'the previous account option view must be hidden while access is pending');
  assert.equal(node('vol-surface-definitions-page').hidden,true,'the previous account surface definitions view must be hidden while access is pending');
  assert.equal(markResets,1,'the curve marks view must release the previous account state');
  assert.equal(node('curve-marks-page').hidden,true,'the previous account curve marks view must be hidden while access is pending');
  assert.equal(pointResets,1,'the market publisher must release the previous account view and retain only its actor-bound recovery');
  assert.equal(context.navigation,undefined,'the new account metadata is still loading');
  stream.emit('response',{protocol,channelId,requestId:submitted.requestId,operation:submitted.operation,state:'completed',snapshotId:submitted.body.snapshotId,result:{curves:[]}});
  assert.equal(await pending,'async_read_reset','an intentional refresh must not appear to be an unexpected authority change');
  assert.equal(stream.closed,true);assert.equal(curveController.signal.aborted,true);assert.equal(pageController.signal.aborted,true);
  assert.equal(context.pageRead,undefined,'the superseded page cannot publish a late error');
 }finally{
  context.readClient.close();denyAccess(Error('Synthetic access read ended'));await refreshing;
 }
});

// Opens a synthetic account whose reads are answered by hand, recording what each one's answer changes.
async function opening(permissions=['ReadMarketData'],arrived={}){
 const nodes=new Map(),node=id=>{if(!nodes.has(id))nodes.set(id,{dataset:{},hidden:false,value:'',replaceChildren(){},closest(){return this;}});return nodes.get(id);};
 const noop=()=>{},asked=new Map(),applied=[],forgotten=[];
 const api=path=>new Promise((resolve,reject)=>{assert.ok(!asked.has(path),`${path} is read once`);asked.set(path,{resolve,reject});});
 const context={api,startReads,currentProfile:'synthetic-reader',administrationScope:'synthetic-run:tenant:workspace',exampleId:'standard',permissions:[],marketGeneration:0,contextDirty:false,curveRead:undefined,pageRead:undefined,scheduleWorkspace:undefined,
  viewHistory:[],inspectedContexts:new Map(),lastListedBlotterViews:'',$:node,select:node,hostedPilot:false,openedLink:null,sidebarGroups:[],location:{hash:''},sessionStorage:{},closeSessionNames:new Map(),nativeCurveInspector:{element:{hidden:true}},
  can:permission=>context.permissions.includes(permission),pageAvailable:()=>true,restoredPage:()=>null,firstPage:()=>'market',startupPageName:page=>page,riskAddress:()=>false,isRiskView:()=>false,isFacilityView:()=>false,historicalContext:()=>false,
  clearTableFilters:noop,renderTimeZones:()=>applied.push('time zone '+context.prefs.timeZone),renderFrames:noop,renderContext:noop,renderWorkspaceMode:noop,stopLive:noop,initializeContext:noop,selectWorkspaceClose:async()=>({kind:'none'}),loadLastCloses:async()=>{},
  showCurveType:type=>applied.push('type '+type),updateCurveMarkets:()=>applied.push('market '+context.draftMarket),
  preferenceIdentity:()=>'synthetic-reader',validateMarketNavigation:value=>value,setCurveNames:names=>{if(names.length)applied.push('curves '+names);},
  choose:(id,options)=>{if(id==='close-session')applied.push('close conventions '+(options.length-1));},showPage:async page=>{applied.push('page '+page);},
  perspectives:{reset:noop,landing:()=>null,async load(read){applied.push('perspectives '+(await read('perspectives/catalog')).length);}}};
 for(const name of ['schedulingRoadmap','forgetCurveQuery','forgetLastCloses','clearPrices','clearReference','renderBlotterViews','gasLocations','parkLoan','transportTicket','pointTraderMark','curveMarks','assistant','desks','appModules','readClient'])
  context[name]=Object.assign(()=>{},{show:noop,reset:noop,start:noop,resetAll:noop});
 for(const name of ['assistant','ask'])context[name]={reset(){forgotten.push(name);}};
 for(const name of ['headerReporting','reportingDefaultFields'])context[name]={forget(){forgotten.push(name);}};
 Object.assign(context.ask,{leave:noop,async open(linked){applied.push(`Ask, ${linked?'':'not '}by a link`);}});
 for(const name of views)context[name]={reset:noop,invalidate:noop,clear:noop,contextChanged:noop,views:async()=>{}};
 context.savedPreferences=preferenceSession(api,noop);context.closeConventionDefaults=closeConventionProfile(api);
 Object.assign(context,arrived);
 vm.createContext(context);vm.runInContext(await compiled(['cancelCurveRead','loadProfile','loadNavigation','loadCloseSessions','loadIdentity']),context);
 const opened=context.loadIdentity({profile:'synthetic-reader',permissions});
 await flush();
 return {asked,applied,opened,forgotten};
}
const openingReads=['close-sessions/catalog','close-sessions/choice','perspectives/catalog','settings/preferences','workspace/navigation'];

test('the reads that open an account start together, and their answers apply in turn however they arrive',async()=>{
 const {asked,applied,opened}=await opening();
 assert.deepEqual([...asked.keys()].sort(),openingReads,'every read must be on its way before any is answered');
 for(const [path,answer] of [['close-sessions/choice',{session:'synthetic-close'}],['close-sessions/catalog',{sessions:[{code:'synthetic-close',name:'Synthetic close',state:'published'}]}],
  ['workspace/navigation',{profile:'synthetic-reader',curveNames:['synthetic_gas']}],['perspectives/catalog',['Synthetic view']]]){asked.get(path).resolve(answer);await flush();}
 assert.deepEqual(applied,[],'nothing is shown before the preferences it is shown in');
 asked.get('settings/preferences').resolve({ownerId:'synthetic-owner',current:{version:1,preferences:{...newPreferences('UTC'),timeZone:'Europe/Oslo',market:'gas',marketType:'futures'}}});
 await opened;
 assert.deepEqual(applied,['type futures','time zone Europe/Oslo','perspectives 1','curves synthetic_gas','market gas','close conventions 1','page market','Ask, not by a link']);
});

const answers={'close-sessions/choice':{session:'synthetic-close'},'close-sessions/catalog':{sessions:[{code:'synthetic-close',name:'Synthetic close',state:'published'}]},'workspace/navigation':{profile:'synthetic-reader',curveNames:[]},'perspectives/catalog':[],
 'settings/preferences':{ownerId:'synthetic-owner',current:{version:1,preferences:newPreferences('UTC')}}};
for(const [name,arrived] of [['a reference address',{location:{hash:'#reference/units'},openReferenceAddress:async()=>{}}],['a risk address',{riskAddress:()=>'synthetic-run'}],['a page link',{openedLink:{page:'market',curve:'synthetic_gas'},selectLinkedClose:async()=>({kind:'none'}),selectCurve:async()=>{}}]])
 test(`${name} opens its page in place of Ask`,async()=>{
  const {asked,applied,opened}=await opening(undefined,arrived);
  for(const [path,read] of asked)read.resolve(answers[path]);
  await opened;
  assert.equal(applied.at(-1),'Ask, by a link');
 });

test('an account asks only for what its permissions cover',async()=>{
 assert.deepEqual([...(await opening(['BookTrade'])).asked.keys()].sort(),['perspectives/catalog','settings/preferences']);
 assert.deepEqual([...(await opening([])).asked.keys()],['settings/preferences']);
});

test('an opening that fails reports its first refusal and drops the answers it no longer needs',async()=>{
 const {asked,applied,opened,forgotten}=await opening();
 assert.deepEqual(forgotten,['assistant','ask','headerReporting','reportingDefaultFields'],'the last account’s conversation and reporting choices go before anything of the next one is read');
 const refused=assert.rejects(opened,/^Error: Synthetic preferences refusal$/);
 asked.get('workspace/navigation').reject(Error('Synthetic directory refusal'));await flush();
 asked.get('settings/preferences').reject(Error('Synthetic preferences refusal'));await refused;
 asked.get('perspectives/catalog').reject(Error('Synthetic late refusal'));await flush();
 assert.deepEqual(applied,[]);
});

for(const admitted of [true,false])test(admitted?'an accepted actor is named even when its selected market context cannot load':'a refused actor switch keeps the original identity',async()=>{
 const nodes=new Map(),node=id=>{if(!nodes.has(id))nodes.set(id,{value:'',textContent:'',hidden:false,open:true,selectedOptions:[],setAttribute(name,value){this[name]=value;},close(){this.open=false;}});return nodes.get(id);};
 node('profile').options=[{value:'viewer',textContent:'Viewer'},{value:'trader',textContent:'Trader'}];node('profile').value='trader';node('profile-label').textContent='Viewer';node('profile-title').textContent='Viewer';
 let failure,identityLoads=0,backs=0,forgotten=0;
 const context={currentProfile:'viewer',permissions:['ReadMarketData'],bootstrapPath:'bootstrap',hostedPilot:false,
  $:node,select:node,text(id,value){node(id).textContent=value;},friendly:value=>value,
  choose(id,options,value){node(id).options=options.map(option=>({value:option.value,textContent:option.name}));const selected=options.find(option=>option.value===value);node(id).value=value;node(id).selectedOptions=selected?[{textContent:selected.name}]:[];},
  deadlines:{read(){}},setHostMode(){},mayLeaveForDialog:async()=>true,
  futures:{ended(){}},savedPreferences:{invalidate(){}},blotterBack:async()=>{backs++;},headerReporting:{forget(){forgotten++;}},reportingDefaultFields:{forget(){forgotten++;}},
  profileAction:async(_control,work)=>{try{await work();}catch(error){failure=error.message;}},
  api:async(path,body)=>{if(path==='profile'){assert.equal(body.profile,'trader');if(!admitted)throw Error('Synthetic actor admission denied');return {};}
   assert.equal(path,'bootstrap');return {profiles:[{id:'viewer',name:'Viewer'},{id:'trader',name:'Trader'}],customProfiles:[],requestDeadlines:{},mode:'preview'};},
  loadIdentity:async()=>{identityLoads++;context.permissions=['ReadMarketData','BookTrade'];throw Error('Choose a market date above.');}};
 vm.createContext(context);vm.runInContext(switchScript,context);node('open').onclick();
 for(let i=0;i<8&&failure===undefined;i++)await flush();
 assert.equal(context.currentProfile,admitted?'trader':'viewer');
 assert.equal(node('profile-label').textContent,admitted?'Trader':'Viewer','the header must name the actor whose admission succeeded');
 assert.equal(node('profile-title').textContent,admitted?'Trader':'Viewer');
 assert.equal(identityLoads,admitted?1:0);assert.equal(backs,admitted?0:1);
 assert.equal(forgotten,2,'the header\'s reporting currency and the profile\'s default fields are cleared before the switch is sent, whose outcome may be unknown');
 assert.equal(failure,admitted?'Choose a market date above.':'Synthetic actor admission denied','the original source or admission refusal remains visible');
 assert.equal(node('profile-dialog').open,true,'a context refusal must not look like a completed dialog action');
 if(admitted)assert.match(node('profile-access').textContent,/Book Trade/);
});
