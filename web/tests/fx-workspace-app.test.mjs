import test from 'node:test';
import assert from 'node:assert/strict';
import vm from 'node:vm';
import {readFile} from 'node:fs/promises';
import {transform} from 'esbuild';

const source=await readFile(new URL('../src/app.ts',import.meta.url),'utf8');
function extractFunction(name){
 const match=source.match(new RegExp(`(?:async )?function ${name}\\([^\\n]*?\\{[^]*?\\n\\}`));
 assert.ok(match,`Missing app.ts function ${name}`);
 return match[0];
}
const statusFn=source.match(/^function pageStatus\(\)[^\n]+/m)?.[0];
assert.ok(statusFn,'Missing pageStatus in app.ts');
const script=(await transform([
 statusFn,
 extractFunction('setPage'),
 extractFunction('refreshLiveScreen'),
 extractFunction('openWorkingDay'),
 extractFunction('returnToWorking'),
].join('\n'),{loader:'ts',target:'es2022'})).code;

function makeNode(id){
 const classes=new Set();
 const node={
  id,value:'',textContent:'',title:'',hidden:true,type:'',
  classList:{toggle(name,on){if(on)classes.add(name);else classes.delete(name);},contains(name){return classes.has(name);}},
  closest(){return node;},
 };
 return node;
}

function createHarness(overrides={}){
 const nodes=new Map();
 const $=id=>{if(!nodes.has(id))nodes.set(id,makeNode(id));return nodes.get(id);};
 const noop=()=>{};
 let fxLoads=0;
 const ctx={
  page:'market',
  pageRead:undefined,
  navigation:{live:undefined,frames:[{id:'frame-live-1'}],context:{effectiveOn:'2026-12-11',knownAt:'2026-12-11T22:00:00Z'}},
  liveId:'live-1',
  curve:'',
  contract:'',
  result:undefined,
  historyData:undefined,
  historySeries:[],
  closeCheckDue:false,
  administrationScope:'preview',
  exampleId:'standard',
  currentProfile:'editor',
  referenceTable:'',
  viewHistory:[],
  contextDirty:false,
  sessionStorage:{},
  location:{hash:'',pathname:'/',search:''},
  document:{title:''},
  window:{history:{state:null,replaceState:noop}},
  $,select:$,text(id,value){$(id).textContent=value;},
  can:()=>true,
  pageDocumentTitle:p=>p,
  cancelCurveRead:noop,
  invalidateMarketDates:noop,
  rememberPage:noop,
  showReadContext:noop,
  pageGroup:p=>p==='fx-markets'?'Markets':'Markets',
  isCurvePage:()=>false,
  showsDate:()=>true,
  showsContext:()=>true,
  usesBusinessDate:()=>false,
  deliveriesName:()=>'Deliveries',
  facilityViewNames:{},
  consoleViewName:()=>'',
  pageView:()=>undefined,
  schedulingEntry:()=>undefined,
  renderBlotterViews:noop,
  syncControls:noop,
  renderFrames:noop,
  renderWorkspaceMode:noop,
  loadNavigation:async()=>{},
  loadWorkspace:async()=>{},
  loadSelectedClose:async()=>{},
  loadReference:async()=>{},
  loadBoard:async()=>{},
  build:async()=>{},
  history:async()=>{},
  currentInputs:async()=>{},
  selectWorkspaceClose:async()=>({kind:'choose',date:'2026-12-11'}),
  initializeContext:async()=>{},
  askWorkspaceClose:noop,
  closeSession:'test',loadCloseSessions:noop,marketCalendar:{selectedChanged:noop},
  currentPlace:()=>({page:'fx-markets',session:'test',context:{effectiveOn:'2026-12-11',knownAt:'2026-12-11T22:00:00Z'}}),
  api:async()=>({frame:{id:'paused-1'},context:{effectiveOn:'2026-12-11',knownAt:'2026-12-11T22:00:00Z'}}),
  stopLive:noop,
  connectLive:noop,
  clearPrices:noop,
  reload:async()=>{},
  appModules:{
   allPageElementIds:()=>[],
   allNavButtonPages:()=>[],
   skipsCloseCheck:()=>false,
   onLeavePage:noop,
   pageTitle:()=>undefined,
   pageStatus:()=>undefined,
   loadCurrentInputsPage:async()=>false,
  },
  futures:{leavePage:noop,showDesk:noop,poppedOut:()=>false,liveRefresh:async()=>{}},
  dashboard:{leave:noop,liveRefresh:async()=>{}},
  volSurfaces:{leave:noop},
  optionChains:{leave:noop},
  exchangeIntake:{leave:noop},
  marginWorkbench:{leave:noop},
  administration:{leave:noop},
  lifecycle:{reset:noop},
  physicalOperations:{reset:noop,pendingDesk:()=>null},
  riskViewsNav:{page:noop},
  facilityViewsNav:{page:noop},
  facilities:{view:()=>'',load:async()=>{}},
  desks:{want:noop,page:noop},
  deliverySetup:{show:noop},
  curveWorkspace:{show:noop},
  referenceConsole:{show:noop,sync:noop},
  showHeaderReporting:noop,
  dateEditor:{showContext:noop,load:async()=>{},initialize:async()=>{}},
  jobs:{contextChanged:noop},
  ask:{leave:noop},
  customCurves:{liveRefresh:async()=>{},load:async()=>{}},
  volSurfaceDefinitions:{load:async()=>{}},
  intervalSeries:{load:async()=>{}},
  intervalCurves:{load:async()=>{}},
  fxWorkspace:{load:async()=>{fxLoads++;}},
  ...overrides,
 };
 vm.createContext(ctx);
 vm.runInContext(script,ctx);
 return{ctx,$,getFxLoads:()=>fxLoads};
}

test('setPage shows #fx-markets-page when opening fx-markets, hides it when leaving, and sets FX status copy',async()=>{
 const {ctx,$}=createHarness();
 await ctx.setPage('fx-markets');
 assert.equal($('fx-markets-page').hidden,false,'opening fx-markets must unhide #fx-markets-page');
 assert.match($('status').textContent,/FX markets/i,'status bar on fx-markets must describe FX markets');
 await ctx.setPage('market');
 assert.equal($('fx-markets-page').hidden,true,'leaving fx-markets must hide #fx-markets-page');
});

test('refreshLiveScreen reloads fxWorkspace when a live update arrives on fx-markets',async()=>{
 const {ctx,getFxLoads}=createHarness({
  page:'fx-markets',
  navigation:{live:{id:'live-1',generation:2},frames:[{id:'frame-live-1'}],context:{effectiveOn:'2026-12-11',knownAt:'2026-12-11T22:00:00Z'}},
 });
 await ctx.refreshLiveScreen({live:{id:'live-1',generation:2},context:{effectiveOn:'2026-12-11',knownAt:'2026-12-11T22:00:00Z'}});
 assert.equal(getFxLoads(),1,'refreshLiveScreen must reload fxWorkspace when page is fx-markets');
});

test('returnToWorking reloads fxWorkspace on fx-markets when the selected day has multiple closes',async()=>{
 const {ctx,getFxLoads}=createHarness({page:'fx-markets'});
 await ctx.returnToWorking();
 assert.equal(getFxLoads(),1,'returnToWorking must reload fxWorkspace when choice.kind is not single');
});

test('a page something other than Ask opens shows in Traditional, and reading the same page again leaves Ask open',async()=>{
 let left=0;const {ctx}=createHarness({ask:{leave(){left++;}}});
 await ctx.setPage('market');assert.equal(left,0);
 await ctx.setPage('jobs');assert.equal(left,1);
});
