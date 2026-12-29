import {emptyGridLayout,renderDataGrid,type GridLayout} from './data-grid.js';
import {
 auditDetails,isoAuctionKindLabel,isoAuctionStatusLabel,isoCapacityMarketLabel,
 isoErcotSpTypeLabel,isoFtrBillingLabel,isoFtrMeasureLabel,isoLmpStructureLabel,
 isoNodeKindLabel,isoPriceMeasureLabel,isoPriceUnitBasisLabel,isoProvenanceLabel,
 isoRightTypeLabel,isoSeriesRoleLabel,isoTouSelectionLabel,isoVirtualRtBasisLabel,
} from './display-labels.js';
import {
 MAX_ISO_UPLOAD_BYTES,buildTopologyQuery,formatClockDescription,formatCongestionSign,
 formatCurrencyAmount,formatDateRange,marketName,replaceChoices,rowsForMarket,
 type IsoAuctionClearingPriceRow,type IsoAuctionClearingPricesResponse,type IsoAuctionRow,
 type IsoComponentPricesResponse,type IsoComponentSourceRow,
 type IsoNormalizeMarkResponse,type IsoPricingNodeRow,type IsoRemapResolveResponse,
 type IsoSpreadResponse,type IsoTopologyResponse,
} from './iso-markets-model.js';
import {displayExactInstant,displayName,friendly,publicText} from './market-view.js';
import {refreshUserTimes,userTime} from './user-time-display.js';
import {zonedField} from './user-time.js';
import {createIsoFtrOpsTabs} from './iso-ftr-ops-view.js';
import {createGenerationSettlement} from './iso-generation-settlement.js';
import {createIsoVirtualsTabs} from './iso-virtuals-view.js';

type Api=<T>(path:string,body?:unknown)=>Promise<T>;
type GridHandle=ReturnType<typeof renderDataGrid>;

export type IsoViewOptions={
 api:Api;
 zone:()=>string;
 busy:()=>boolean;
 snapshotId:()=>string;
};

export type IsoViewController={
 load:()=>Promise<void>;
 refresh:()=>void;
 reset:()=>void;
 leave:()=>void;
};

function el<K extends keyof HTMLElementTagNameMap>(tag:K,text?:string,className?:string):HTMLElementTagNameMap[K]{
 const n=document.createElement(tag);
 if(text!==undefined)n.textContent=text;
 if(className)n.className=className;
 return n;
}

function fact(dl:HTMLElement,label:string,value:string|HTMLElement){
 dl.append(el('dt',label));
 const dd=el('dd');
 if(typeof value==='string')dd.textContent=value;
 else dd.append(value);
 dl.append(dd);
}

function errMsg(error:unknown):string{
 const raw=error instanceof Error?error.message:String(error);
 return publicText(raw)||'The ISO market operation could not be completed.';
}

function newRequestId():string{
 return typeof crypto!=='undefined'&&typeof crypto.randomUUID==='function'
  ?crypto.randomUUID()
  :'00000000-0000-4000-8000-'+String(Date.now()).padStart(12,'0').slice(-12);
}

function createPendingRequest(){
 let slot:{key:string;id:string}|null=null;
 return {
  forPayload(payload:unknown):string{
   const key=JSON.stringify(payload);
   if(slot&&slot.key===key)return slot.id;
   const id=newRequestId();
   slot={key,id};
   return id;
  },
  clear(){slot=null;},
 };
}

function marketSessionLabel(code:string):string{
 if(code==='DA')return 'Day-ahead';
 if(code==='RT')return 'Real-time';
 return friendly(code);
}

function tile(label:string,value:string):HTMLElement{
 const box=el('div',undefined,'facility-tile');
 box.append(el('span',label,'facility-tile-label'),el('strong',value,'facility-tile-value'));
 return box;
}

/**
 * Reference Data -> ISO markets & nodes workspace:
 * - Sealed ISO market contracts and TOU class bindings
 * - Versioned operational network models and paged pricing nodes
 * - Exact-rational node remaps (with backend resolver) and reference location links
 */
export function setupIsoMarkets(root:HTMLElement,o:IsoViewOptions):IsoViewController{
 root.classList.add('exchange-intake');
 root.dataset.isoView='markets';

 type Tab='contracts'|'nodes'|'remaps';
 let active=false;
 let activeTab:Tab='contracts';
 let topology:IsoTopologyResponse|null=null;
 let selectedMarketCode:string|null=null;
 let selectedNodeId:string|null=null;
 let isoFilter='';
 let modelFilter='';
 let kindFilter='';
 let searchText='';
 let nodeOffset=0;
 const nodePageSize=50;
 let remapResolution:IsoRemapResolveResponse|null=null;
 let pending=false;
 const pendingNetworkModel=createPendingRequest();
 const tables=new Map<string,GridHandle>();
 const layouts=new Map<string,GridLayout>();

 const intro=el('p','Sealed ISO market contracts define operating clocks, settlement cadences, LMP decomposition structure, and FTR rules. Pricing nodes, remaps, and location links are versioned operational records under the active market catalog.','exchange-intake-intro');
 const tiles=el('div',undefined,'exchange-intake-tiles');
 const filterNote=el('p',undefined,'exchange-intake-note');filterNote.hidden=true;filterNote.dataset.isoFilterNote='';
 const message=el('p',undefined,'exchange-intake-message');message.setAttribute('role','status');
 const tabBar=el('div',undefined,'page-tabs exchange-intake-tabs');tabBar.setAttribute('role','tablist');
 const body=el('div',undefined,'exchange-intake-body');

 const tabs:[Tab,string][]=[
  ['contracts','Market contracts & TOU classes'],
  ['nodes','Network models & pricing nodes'],
  ['remaps','Node remaps & location links'],
 ];
 const tabButtons=new Map<Tab,HTMLButtonElement>();
 for(const [id,label] of tabs){
  const btn=el('button',label,'tab');
  btn.type='button';btn.setAttribute('role','tab');btn.dataset.isoTab=id;
  btn.onclick=()=>{activeTab=id;render();};
  tabButtons.set(id,btn);tabBar.append(btn);
 }
 root.replaceChildren(intro,tiles,filterNote,message,tabBar,body);

 const isDisabled=()=>pending||o.busy();

 function clearTables(){
  for(const [k,grid] of tables){
   if(grid.ready())layouts.set(k,grid.layout());
   grid.destroy();
  }
  tables.clear();
 }

 function drawTable(
  name:string,parent:HTMLElement,title:string,headers:string[],keys:string[],
  rows:string[][],rowKeys:string[],numeric:number[],open?:(index:number)=>boolean,displayRows?:string[][]
 ){
  const section=el('section',undefined,'exchange-intake-table');
  const host=el('div');host.dataset.isoTable=name;host.setAttribute('aria-label',title);
  section.append(el('h4',title),host);parent.append(section);
  tables.set(name,renderDataGrid(host,'iso-markets-'+name,JSON.stringify([name,activeTab,o.zone()]),headers,rows,numeric,isDisabled,{
   keys,rowKeys,searchText:(displayRows??rows).map(r=>r.join(' ')),pageSize:rows.length>25?25:undefined,rowHeight:41,
   layout:layouts.get(name)??emptyGridLayout(),onLayout:next=>layouts.set(name,next),stretch:true,
   ...displayRows?{displayRows}:{},
   ...open?{onRowOpen:open,onRowSelect:open}:{}
  }));
 }

 // A notice from the action that asked for this reload stays visible unless the reload fails.
 async function load(notice=''){
  active=true;pending=true;message.textContent=notice;
  try{
   const sid=o.snapshotId();
   const path=buildTopologyQuery({
    iso:isoFilter||undefined,modelId:modelFilter||undefined,nodeKind:kindFilter||undefined,
    search:searchText||undefined,limit:nodePageSize,offset:nodeOffset,snapshotId:sid||undefined,
   });
   topology=await o.api<IsoTopologyResponse>(path);
   if(selectedMarketCode&&!topology.markets.some(m=>m.code===selectedMarketCode))selectedMarketCode=null;
   if(!selectedMarketCode&&topology.markets.length)selectedMarketCode=topology.markets[0].code;
   if(selectedNodeId&&!topology.nodesPage.rows.some(n=>n.id===selectedNodeId))selectedNodeId=null;
   if(active)render();
  }catch(e){
   message.textContent=errMsg(e);
  }finally{
   pending=false;
  }
 }

 function renderSummary(){
  tiles.replaceChildren();
  if(!topology){filterNote.hidden=true;return;}
  tiles.append(
   tile('ISO markets',String(topology.markets.length)),
   tile('TOU class bindings',String(topology.touClasses.length)),
   tile('Network models',String(topology.networkModels.length)),
   tile('Pricing nodes',String(topology.nodesPage.total)),
   tile('Node remaps',String(topology.remaps.length)),
   tile('Location links',String(topology.locationLinks.length)),
  );
  filterNote.hidden=!isoFilter;
  filterNote.textContent=isoFilter
   ?`Counts and lists on every tab show ${marketName(topology.markets,isoFilter)} only. Choose All ISO markets under Network models & pricing nodes to see every market.`
   :'';
 }

 function renderContractsTab(){
  if(!topology)return;
  if(!topology.markets.length){
   body.append(el('p','No ISO market contracts are registered in this sealed reference revision.','exchange-intake-empty'));
   return;
  }
  const rows=topology.markets.map(m=>[
   m.name,
   formatClockDescription(m),
   `${m.daSettlementMinutes}m DA / ${m.rtPhysicalSettlementMinutes}m RT`,
   isoLmpStructureLabel(m.lmpStructure),
   m.congestionPayoffSign===-1?'Negative (−1)':'Positive (+1)',
   m.ftrSupportsOptions?'Yes':'No',
   isoCapacityMarketLabel(m.capacityMarketKind),
  ]);
  drawTable(
   'markets',body,'Sealed ISO market contracts',
   ['ISO market','Operating clock','DA / RT cadence','LMP structure','Congestion sign','FTR options','Capacity market'],
   ['name','clock','cadence','structure','sign','options','capacity'],
   rows,topology.markets.map(m=>m.code),[],
   idx=>{selectedMarketCode=topology!.markets[idx].code;render();return true;}
  );

  const selected=topology.markets.find(m=>m.code===selectedMarketCode)??topology.markets[0];
  if(selected){
   const detail=el('section',undefined,'exchange-intake-detail');
   detail.append(el('h3',`${selected.name} · contract rules`));
   const dl=el('dl',undefined,'exchange-intake-facts');
   fact(dl,'Operating clock',formatClockDescription(selected));
   fact(dl,'Settlement currency',selected.currencyCode.toUpperCase());
   fact(dl,'Energy / power units',`${friendly(selected.energyQuantityCode)} / ${friendly(selected.powerQuantityCode)}`);
   fact(dl,'Holiday calendar',friendly(selected.holidayCalendarCode));
   fact(dl,'DA settlement interval',`${selected.daSettlementMinutes} minutes`);
   fact(dl,'RT physical interval',`${selected.rtPhysicalSettlementMinutes} minutes`);
   fact(dl,'RT FMM interval',selected.rtFmmMinutes!==null?`${selected.rtFmmMinutes} minutes`:'None');
   fact(dl,'RT virtual basis',isoVirtualRtBasisLabel(selected.rtVirtualSettlementBasis));
   fact(dl,'LMP structure',isoLmpStructureLabel(selected.lmpStructure));
   fact(dl,'Congestion payoff sign',formatCongestionSign(selected.congestionPayoffSign));
   fact(dl,'FTR settlement measure',isoFtrMeasureLabel(selected.ftrSettlementMeasure));
   fact(dl,'Option contracts supported',selected.ftrSupportsOptions?'Yes':'No');
   fact(dl,'FTR billing style',isoFtrBillingLabel(selected.ftrBillingStyle));
   fact(dl,'Capacity market',isoCapacityMarketLabel(selected.capacityMarketKind));
   fact(dl,'Component sum tolerance',selected.lmpSumTolerance);
   detail.append(dl,auditDetails('Audit & technical details',[
    ['Market code',selected.code],
    ['Clock rule code',selected.clockCode],
    ['Energy quantity code',selected.energyQuantityCode],
    ['Power quantity code',selected.powerQuantityCode],
    ['Holiday calendar code',selected.holidayCalendarCode],
    ['TZDB version',selected.clockTzdbVersion??'Fixed offset'],
    ['Reference catalog ID',topology.referenceCatalogId],
    ['Reference revision ID',topology.referenceRevisionId],
   ]));
   body.append(detail);
  }

  if(topology.touClasses.length){
   drawTable(
    'tou-classes',body,'Bound ISO TOU classes',
    ['ISO market','TOU class','Selection','Published TOU product','Peak hours'],
    ['iso','name','selection','product','hours'],
    topology.touClasses.map(tc=>[
     marketName(topology!.markets,tc.isoMarketCode),
     displayName(tc.displayName),
     isoTouSelectionLabel(tc.touSelection),
     `${friendly(tc.touProductCode)} · Version ${tc.touProductVersion}`,
     `HB ${String(tc.peakStartHour).padStart(2,'0')}–${String(tc.peakEndHour).padStart(2,'0')}${tc.peakSaturday?' (Mon–Sat)':' (Mon–Fri)'}`,
    ]),
    topology.touClasses.map(tc=>tc.id),[],
   );
  }else{
   body.append(el('p','No ISO TOU class bindings have been recorded in this catalog yet.','exchange-intake-empty'));
  }
 }

 function renderNodesTab(){
  if(!topology)return;
  const filterBar=el('form',undefined,'exchange-intake-form');
  filterBar.noValidate=true;
  filterBar.append(el('h4','Filter pricing nodes'));
  const fields=el('div',undefined,'exchange-intake-fields');

  const isoSel=el('select');isoSel.dataset.isoFilter='iso';
  isoSel.append(new Option('All ISO markets',''));
  for(const m of topology.markets)isoSel.append(new Option(m.name,m.code));
  isoSel.value=isoFilter;
  const isoLbl=el('label','ISO market');isoLbl.append(isoSel);

  const modelSel=el('select');modelSel.dataset.isoFilter='model';
  const fillModels=()=>{
   const iso=isoSel.value;
   replaceChoices(modelSel,
    rowsForMarket(topology!.networkModels,iso).map(nm=>[iso?nm.modelCode:`${marketName(topology!.markets,nm.isoMarketCode)} · ${nm.modelCode}`,nm.id] as const),
    iso?`No network models for ${marketName(topology!.markets,iso)}`:'No network models are registered',['All network models','']);
  };
  fillModels();
  if([...modelSel.options].some(opt=>opt.value===modelFilter))modelSel.value=modelFilter;
  const modelLbl=el('label','Network model');modelLbl.append(modelSel);

  const kindSel=el('select');
  kindSel.append(new Option('All node kinds',''));
  for(const k of ['hub','zone','interface','aggregate','generator','load','bus','resource_node','trading_hub'])
   kindSel.append(new Option(isoNodeKindLabel(k),k));
  kindSel.value=kindFilter;
  const kindLbl=el('label','Node kind');kindLbl.append(kindSel);

  const qInput=el('input');qInput.type='search';qInput.value=searchText;qInput.placeholder='Node code, external ID, or name';
  const qLbl=el('label','Search');qLbl.append(qInput);

  fields.append(isoLbl,modelLbl,kindLbl,qLbl);
  const actions=el('div',undefined,'exchange-intake-action-box');
  const applyBtn=el('button','Apply filters','primary');applyBtn.type='submit';
  const resetBtn=el('button','Reset','secondary');resetBtn.type='button';
  resetBtn.onclick=()=>{if(isDisabled())return;isoFilter='';modelFilter='';kindFilter='';searchText='';nodeOffset=0;void load();};
  actions.append(applyBtn,resetBtn);
  filterBar.append(fields,actions);
  const applyFilters=()=>{
   if(isDisabled())return;
   isoFilter=isoSel.value;modelFilter=modelSel.value;kindFilter=kindSel.value;searchText=qInput.value.trim();nodeOffset=0;
   void load();
  };
  isoSel.onchange=()=>{fillModels();applyFilters();};
  modelSel.onchange=()=>{
   const model=topology!.networkModels.find(nm=>nm.id===modelSel.value);
   if(model&&isoSel.value!==model.isoMarketCode){isoSel.value=model.isoMarketCode;fillModels();modelSel.value=model.id;}
   applyFilters();
  };
  kindSel.onchange=applyFilters;
  filterBar.onsubmit=ev=>{ev.preventDefault();applyFilters();};
  body.append(filterBar);

  if(topology.networkModels.length){
   drawTable(
    'models',body,'Operational network models',
    ['ISO market','Model release','Effective window','Reference source'],
    ['iso','code','window','source'],
    topology.networkModels.map(nm=>[
     marketName(topology!.markets,nm.isoMarketCode),
     nm.modelCode,
     formatDateRange(nm.effectiveFrom,nm.effectiveTo),
     friendly(nm.sourceCode),
    ]),
    topology.networkModels.map(nm=>nm.id),[],
   );
  }

  const page=topology.nodesPage;
  if(page.rows.length){
   drawTable(
    'nodes',body,`Pricing nodes (showing ${page.offset+1}–${page.offset+page.rows.length} of ${page.total})`,
    ['ISO market','Node code','Display name','External ID','Node kind','ERCOT SP type','Network model','Active dates'],
    ['iso','code','name','ext','kind','sp','model','active'],
    page.rows.map(n=>[
     marketName(topology!.markets,n.isoMarketCode),
     n.nodeCode,
     n.displayName,
     n.externalNodeId,
     isoNodeKindLabel(n.nodeKind),
     n.settlementPointType?isoErcotSpTypeLabel(n.settlementPointType):'—',
     n.modelCode,
     formatDateRange(n.activeFrom,n.activeTo),
    ]),
    page.rows.map(n=>n.id),[],
    idx=>{selectedNodeId=page.rows[idx].id;render();return true;}
   );
   const pager=el('div',undefined,'exchange-intake-action-box');
   const prev=el('button','Previous page','secondary');prev.type='button';prev.disabled=page.offset===0||isDisabled();
   prev.onclick=()=>{nodeOffset=Math.max(0,nodeOffset-nodePageSize);void load();};
   const next=el('button','Next page','secondary');next.type='button';next.disabled=!page.hasMore||isDisabled();
   next.onclick=()=>{nodeOffset+=nodePageSize;void load();};
   pager.append(prev,next);
   body.append(pager);

   const chosen:IsoPricingNodeRow|undefined=page.rows.find(n=>n.id===selectedNodeId);
   if(chosen){
    const detail=el('section',undefined,'exchange-intake-detail');
    detail.append(el('h3',`${chosen.nodeCode} · ${chosen.displayName}`));
    const dl=el('dl',undefined,'exchange-intake-facts');
    fact(dl,'ISO market',marketName(topology.markets,chosen.isoMarketCode));
    fact(dl,'Network model',chosen.modelCode);
    fact(dl,'External ISO ID',chosen.externalNodeId);
    fact(dl,'Node kind',isoNodeKindLabel(chosen.nodeKind));
    fact(dl,'ERCOT settlement point type',chosen.settlementPointType?isoErcotSpTypeLabel(chosen.settlementPointType):'Not applicable');
    fact(dl,'Active operating dates',formatDateRange(chosen.activeFrom,chosen.activeTo));
    detail.append(dl,auditDetails('Audit & technical details',[
     ['Node ID',chosen.id],
     ['Network model ID',chosen.networkModelId],
     ['Parent zone node ID',chosen.parentZoneNodeId??'None'],
     ['Publication order',String(chosen.publicationOrder)],
    ]));
    body.append(detail);
   }
  }else{
   body.append(el('p','No pricing nodes match the active filter in this context.','exchange-intake-empty'));
  }

  if(topology.canEditDefinitions&&topology.markets.length){
   const nmForm=el('form',undefined,'exchange-intake-form');nmForm.noValidate=true;nmForm.dataset.isoForm='network-model';
   nmForm.append(el('h4','Register operational network model'));
   const nf=el('div',undefined,'exchange-intake-fields');
   const nmIso=el('select');nmIso.dataset.isoField='market';for(const m of topology.markets)nmIso.append(new Option(m.name,m.code));
   if(isoFilter)nmIso.value=isoFilter;
   const nmCode=el('input');nmCode.dataset.isoField='model-code';nmCode.required=true;nmCode.placeholder='e.g. PJM 2026-06 model';
   const nmFrom=el('input');nmFrom.dataset.isoField='effective-from';nmFrom.type='date';nmFrom.required=true;
   const nmTo=el('input');nmTo.type='date';
   const nmSource=el('input');nmSource.dataset.isoField='source';nmSource.required=true;nmSource.placeholder='Sealed reference source code';
   const wrap=(l:string,c:HTMLElement)=>{const x=el('label',l);x.append(c);return x;};
   nf.append(wrap('ISO market',nmIso),wrap('Model release code',nmCode),wrap('Effective from',nmFrom),wrap('Effective to (optional)',nmTo),wrap('Reference source code',nmSource));
   const nmBtn=el('button','Save network model','primary');nmBtn.type='submit';
   nmForm.append(nf,el('div',undefined,'exchange-intake-action-box'));
   nmForm.lastElementChild!.append(nmBtn);
   nmForm.onsubmit=async ev=>{
    ev.preventDefault();if(isDisabled())return;
    pending=true;message.textContent='';
    try{
     const fieldsBody={
      isoReferenceCatalogId:topology!.referenceCatalogId,
      isoReferenceRevisionId:topology!.referenceRevisionId,
      isoMarketCode:nmIso.value,modelCode:nmCode.value.trim(),
      effectiveFrom:nmFrom.value,effectiveTo:nmTo.value||null,sourceCode:nmSource.value.trim(),
     };
     const requestId=pendingNetworkModel.forPayload(fieldsBody);
     await o.api('iso/network-models/save',{requestId,...fieldsBody});
     pendingNetworkModel.clear();
     await load('Network model saved.');
    }catch(e){message.textContent=errMsg(e);}finally{pending=false;}
   };
   body.append(nmForm);
  }
 }

 function renderRemapsTab(){
  if(!topology)return;
  if(topology.remaps.length){
   drawTable(
    'remaps',body,'Recorded pricing-node remaps',
    ['ISO market','Retired node','Successor node','Exact weight','Effective date','Reason'],
    ['iso','from','to','weight','date','reason'],
    topology.remaps.map(r=>[
     marketName(topology!.markets,r.isoMarketCode),
     `${r.fromNodeCode} · ${r.fromDisplayName}`,
     `${r.toNodeCode} · ${r.toDisplayName}`,
     `${r.weightNumerator}/${r.weightDenominator}`,
     r.effectiveDate,
     r.reason,
    ]),
    topology.remaps.map(r=>r.id),[],
   );
  }else{
   body.append(el('p','No pricing-node remaps have been recorded in this context.','exchange-intake-empty'));
  }

  // Interactive backend node remap resolver
  if(topology.nodesPage.rows.length){
   const resolveForm=el('form',undefined,'exchange-intake-form');resolveForm.noValidate=true;
   resolveForm.append(el('h4','Resolve active successor nodes'));
   const rf=el('div',undefined,'exchange-intake-fields');
   const nodeSel=el('select');
   for(const n of topology.nodesPage.rows)
    nodeSel.append(new Option(`${marketName(topology.markets,n.isoMarketCode)} · ${n.nodeCode} (${n.displayName})`,n.id));
   const dateInput=el('input');dateInput.type='date';dateInput.required=true;
   const l1=el('label','Pricing node');l1.append(nodeSel);
   const l2=el('label','As-of operating date');l2.append(dateInput);
   rf.append(l1,l2);
   const rBtn=el('button','Resolve successor weights','primary');rBtn.type='submit';
   const rBox=el('div',undefined,'exchange-intake-action-box');rBox.append(rBtn);
   resolveForm.append(rf,rBox);
   resolveForm.onsubmit=async ev=>{
    ev.preventDefault();if(isDisabled())return;
    const picked=topology!.nodesPage.rows.find(n=>n.id===nodeSel.value);
    if(!picked||!dateInput.value){message.textContent='Choose a pricing node and operating date.';return;}
    pending=true;message.textContent='';
    try{
     const sid=o.snapshotId();
     remapResolution=await o.api<IsoRemapResolveResponse>('iso/remaps/resolve',{
      isoMarketCode:picked.isoMarketCode,nodeId:picked.id,asOfDate:dateInput.value,
      snapshotId:sid||null,referenceCatalogId:topology!.referenceCatalogId,referenceRevisionId:topology!.referenceRevisionId,
     });
     render();
    }catch(e){message.textContent=errMsg(e);}finally{pending=false;}
   };
   body.append(resolveForm);

   if(remapResolution){
    const resCard=el('section',undefined,'exchange-intake-detail');
    resCard.append(el('h3',`Resolved targets as of ${remapResolution.asOfDate}`));
    const dl=el('dl',undefined,'exchange-intake-facts');
    for(const t of remapResolution.targets){
     fact(dl,t.nodeCode?`${t.nodeCode} · ${t.displayName??''}`:'Unmapped terminal node',`Weight ${t.weightFraction}`);
    }
    resCard.append(dl);
    body.append(resCard);
   }
  }

  if(topology.locationLinks.length){
   drawTable(
    'location-links',body,'Operational node to reference location links',
    ['ISO market','Pricing node','Reference location'],
    ['iso','node','locName'],
    topology.locationLinks.map(l=>[
     marketName(topology!.markets,l.isoMarketCode),
     `${l.nodeCode} · ${l.nodeDisplayName}`,
     displayName(l.locationName),
    ]),
    topology.locationLinks.map(l=>l.id),[],
   );
  }
 }

 function render(){
  clearTables();
  renderSummary();
  for(const [id,btn] of tabButtons){
   btn.classList.toggle('active',activeTab===id);
   btn.setAttribute('aria-selected',String(activeTab===id));
  }
  body.replaceChildren();
  if(!topology)return;
  if(activeTab==='contracts')renderContractsTab();
  else if(activeTab==='nodes')renderNodesTab();
  else renderRemapsTab();
 }

 return {
  load,
  refresh:()=>{if(active&&topology)refreshUserTimes(root,o.zone());},
  reset:()=>{active=false;clearTables();pendingNetworkModel.clear();topology=null;selectedMarketCode=null;selectedNodeId=null;remapResolution=null;message.textContent='';tiles.replaceChildren();filterNote.hidden=true;body.replaceChildren();},
  leave:()=>{active=false;clearTables();},
 };
}

/**
 * Markets -> ISO LMPs & auctions workspace:
 * - Multi-component LMP series viewer, hosted-safe CSV/JSON uploader, and signed path spread calculator
 * - ISO auction clearing price viewer, hosted-safe uploader, and server-backed MTA normalization calculator
 */
export function setupIsoAuctions(root:HTMLElement,o:IsoViewOptions):IsoViewController{
 root.classList.add('exchange-intake');
 root.dataset.isoView='auctions';

 type Tab='lmp'|'auctions'|'awards'|'funding'|'bids'|'arrs'|'options'|'virtuals'|'virtual-intake'|'generation';
 let active=false;
 let activeTab:Tab='lmp';
 let topology:IsoTopologyResponse|null=null;
 let selectedSourceId:string|null=null;
 let lmpPrices:IsoComponentPricesResponse|null=null;
 let spreadResult:IsoSpreadResponse|null=null;
 let selectedAuctionId:string|null=null;
 let clearingPrices:IsoAuctionClearingPricesResponse|null=null;
 let normalizedResult:IsoNormalizeMarkResponse|null=null;
 let pending=false;
 let readVersion=0;
 let fromDate='';
 const pendingLmpImport=createPendingRequest();
 const pendingClearingImport=createPendingRequest();
 const pendingAuctionSave=createPendingRequest();
 const tables=new Map<string,GridHandle>();
 const layouts=new Map<string,GridLayout>();
 const zoneRedrawers=new Map<string,()=>void>();

 const intro=el('p','Inspect multi-component nodal LMPs, compute signed ISO path spreads, normalize auction clearing prices, stage bid portfolios and awards, manage ARRs and self-schedule conversions, record ERCOT §7.9.1.2 determinants, track participant-hour funding, and book or settle operating-day ISO virtuals and Up-to-Congestion strips.','exchange-intake-intro');
 const tiles=el('div',undefined,'exchange-intake-tiles');
 const message=el('p',undefined,'exchange-intake-message');message.setAttribute('role','status');
 const tabBar=el('div',undefined,'page-tabs exchange-intake-tabs');tabBar.setAttribute('role','tablist');
 const body=el('div',undefined,'exchange-intake-body');

 const opsTabs:ReadonlySet<Tab>=new Set(['awards','funding','bids','arrs','options']);
 const virtualTabs:ReadonlySet<Tab>=new Set(['virtuals','virtual-intake']);
 const tabs:[Tab,string][]=[
  ['lmp','Multi-component LMPs & spreads'],
  ['auctions','Auction clearing prices & MTA'],
  ['awards','Award intake'],
  ['funding','Account funding'],
  ['bids','Bid portfolios'],
  ['arrs','ARRs & conversions'],
  ['options','FTR options & ERCOT §7.9.1.2'],
  ['virtuals','Virtuals & UTC'],
  ['virtual-intake','Virtual award intake'],
  ['generation','Generation settlement'],
 ];
 const tabButtons=new Map<Tab,HTMLButtonElement>();
 for(const [id,label] of tabs){
  const btn=el('button',label,'tab');
  btn.type='button';btn.setAttribute('role','tab');btn.dataset.isoTab=id;
  btn.onclick=()=>{
   if(activeTab===id||pending)return;
   activeTab=id;
   if(id==='generation'&&topology){
    void generation.load();
   }else if(opsTabs.has(id)&&topology){
    void (async()=>{pending=true;try{await ftrOps.load();if(active)render();}finally{pending=false;}})();
   }else if(virtualTabs.has(id)&&topology){
    void (async()=>{pending=true;try{await virtualOps.load();if(active)render();}catch(e){message.textContent=errMsg(e);}finally{pending=false;}})();
   }else{
    render();
   }
  };
  tabButtons.set(id,btn);tabBar.append(btn);
 }
 root.replaceChildren(intro,tiles,message,tabBar,body);

 const isDisabled=()=>pending||o.busy();

 function clearTables(){
  for(const [k,grid] of tables){
   if(grid.ready())layouts.set(k,grid.layout());
   grid.destroy();
  }
  tables.clear();
  zoneRedrawers.clear();
 }

 function drawTable(
  name:string,parent:HTMLElement,title:string,headers:string[],keys:string[],
  buildRows:(zone:string)=>string[][],rowKeys:string[],numeric:number[],
  open?:(index:number)=>boolean,hasZoneTimestamps=false
 ){
  const section=el('section',undefined,'exchange-intake-table');
  const host=el('div');host.dataset.isoTable=name;host.setAttribute('aria-label',title);
  section.append(el('h4',title),host);parent.append(section);
  const mount=()=>{
   const prev=tables.get(name);
   if(prev){
    if(prev.ready())layouts.set(name,prev.layout());
    prev.destroy();
   }
   const z=o.zone();
   const rows=buildRows(z);
   tables.set(name,renderDataGrid(host,'iso-auctions-'+name,JSON.stringify([name,activeTab,selectedSourceId,selectedAuctionId,z]),headers,rows,numeric,isDisabled,{
    keys,rowKeys,searchText:rows.map(r=>r.join(' ')),pageSize:rows.length>25?25:undefined,rowHeight:41,
    layout:layouts.get(name)??emptyGridLayout(),onLayout:next=>layouts.set(name,next),stretch:true,
    ...open?{onRowOpen:open,onRowSelect:open}:{}
   }));
  };
  mount();
  if(hasZoneTimestamps)zoneRedrawers.set(name,mount);
 }

 const ftrOps=createIsoFtrOpsTabs({
  api:o.api,
  zone:o.zone,
  snapshotId:o.snapshotId,
  isDisabled,
  setBusy:on=>{pending=on;},
  setMessage:text=>{message.textContent=text;},
  reload:async()=>{await ftrOps.load();if(active)render();},
  redraw:()=>{if(active)render();},
  drawTable,
 });

 const generation=createGenerationSettlement({
  api:o.api,zone:o.zone,isDisabled,drawTable,request:createPendingRequest(),
  setBusy:on=>{pending=on;},setMessage:text=>{message.textContent=text;},
  redraw:()=>{if(active&&activeTab==='generation')render();},
 });

 const virtualOps=createIsoVirtualsTabs({
  api:o.api,
  zone:o.zone,
  snapshotId:o.snapshotId,
  isDisabled,
  setBusy:on=>{pending=on;},
  setMessage:text=>{message.textContent=text;},
  reload:async()=>{await virtualOps.load();if(active)render();},
  redraw:()=>{if(active)render();},
  drawTable,
 });

 async function readSourcePrices(sourceId:string,sid:string,offset=0,from=''){
  const q=new URLSearchParams({sourceId,limit:'200',offset:String(offset)});
  if(from)q.set('fromUtc',from+'T00:00:00Z');
  if(sid)q.set('snapshotId',sid);
  return o.api<IsoComponentPricesResponse>(`iso/lmp/prices?${q.toString()}`);
 }

 async function readAuctionMarks(auctionId:string,sid:string){
  const q=new URLSearchParams({auctionId,limit:'200',offset:'0'});
  if(sid)q.set('snapshotId',sid);
  return o.api<IsoAuctionClearingPricesResponse>(`iso/auctions/clearing-prices?${q.toString()}`);
 }

 // A notice from the action that asked for this reload stays visible unless the reload fails.
 async function load(notice=''){
  const version=++readVersion;
  active=true;pending=true;message.textContent=notice;
  try{
   const sid=o.snapshotId();
   const next=await o.api<IsoTopologyResponse>(buildTopologyQuery({limit:200,offset:0,snapshotId:sid||undefined}));
   if(version!==readVersion||sid!==o.snapshotId())return;
   const source=next.componentSources.find(s=>s.id===selectedSourceId)??next.componentSources[0];
   const auction=next.auctions.find(a=>a.id===selectedAuctionId)??next.auctions[0];
   const from=source?.id===selectedSourceId?fromDate:'';
   const prices=source?await readSourcePrices(source.id,sid,0,from):null;
   if(version!==readVersion||sid!==o.snapshotId())return;
   const marks=auction?await readAuctionMarks(auction.id,sid):null;
   if(version!==readVersion||sid!==o.snapshotId())return;
   topology=next;selectedSourceId=source?.id??null;fromDate=from;lmpPrices=prices;
   selectedAuctionId=auction?.id??null;clearingPrices=marks;
   if(activeTab==='generation'){await generation.load();return;}
   if(opsTabs.has(activeTab))await ftrOps.load();
   else if(virtualTabs.has(activeTab))await virtualOps.load();
   if(version===readVersion&&sid===o.snapshotId())render();
  }catch(e){
   if(version===readVersion)message.textContent=errMsg(e);
  }finally{
   if(version===readVersion)pending=false;
  }
 }

 function renderSummary(){
  tiles.replaceChildren();
  if(!topology)return;
  tiles.append(
   tile('LMP sources',String(topology.componentSources.length)),
   tile('Loaded intervals',String(lmpPrices?.total??0)),
   tile('ISO auctions',String(topology.auctions.length)),
   tile('Loaded clearing marks',String(clearingPrices?.total??0)),
  );
 }

 function touClassLabel(isoCode:string,touClassCode:string):string{
  const match=topology?.touClasses.find(tc=>tc.isoMarketCode===isoCode&&tc.touClassCode===touClassCode);
  return match?displayName(match.displayName):friendly(touClassCode);
 }

 // Page within the chosen source without rebuilding the other forms on this tab.
 async function showPrices(sourceId:string,offset:number,host?:HTMLElement,from=''){
  if(!active||isDisabled())return;
  const version=++readVersion;
  pending=true;
  message.textContent='Loading intervals…';
  try{
   const snapshot=o.snapshotId();
   const page=await readSourcePrices(sourceId,snapshot,offset,from);
   if(version!==readVersion)return;
   if(snapshot!==o.snapshotId()||activeTab!=='lmp'||host&&!body.contains(host)){
    message.textContent='The view changed. Reload the intervals.';
    return;
   }
   if(page.source.id!==sourceId||page.offset!==offset)throw Error('The returned intervals do not match the requested page.');
   selectedSourceId=sourceId;fromDate=from;
   lmpPrices=page;
   message.textContent='';
   if(host){renderIntervals(host,page);renderSummary();}
   else render();
  }catch(e){
   if(version===readVersion)message.textContent=errMsg(e);
  }finally{if(version===readVersion)pending=false;}
 }

 function renderIntervals(host:HTMLElement,page:IsoComponentPricesResponse){
  if(!topology)return;
  host.replaceChildren();
  const s=page.source;
  const source=topology.componentSources.find(row=>row.id===s.id);
  const title=source?[source.isoMarketCode,source.nodeCode,marketSessionLabel(source.market),friendly(s.dataset)].join(' · '):friendly(s.dataset);
  if(page.offset||page.hasMore||fromDate){
   const pager=el('div',undefined,'exchange-intake-action-box');
   const date=el('input');date.id='iso-lmp-from';date.type='date';date.value=fromDate;
   const label=el('label','From date (UTC)');label.append(date);
   const apply=el('button','Apply start date','secondary');apply.type='button';apply.id='iso-lmp-apply';
   apply.onclick=()=>{if(date.reportValidity())void showPrices(s.id,0,host,date.value);};
   pager.append(label,apply);
   const end=page.offset+page.rows.length;
   const last=Math.max(0,Math.floor((page.total-1)/page.limit)*page.limit);
   const maxOffset=100000; // iso_read_component_prices server offset limit
   if(page.rows.length)pager.append(el('span',`Intervals ${page.offset+1}–${end} of ${page.total}. Table filters apply to these intervals.`));
   if(last>maxOffset)pager.append(el('span','Choose a later start date to reach intervals beyond the server offset limit.'));
   const move=(key:string,label:string,offset:number,enabled:boolean)=>{
    const button=el('button',label,'secondary');
    button.id='iso-lmp-'+key;button.type='button';button.disabled=!enabled||offset>maxOffset;
    button.onclick=()=>{void showPrices(s.id,offset,host,fromDate);};
    pager.append(button);
   };
   move('first','First intervals',0,page.offset>0);
   move('previous','Previous intervals',Math.max(0,page.offset-page.limit),page.offset>0);
   move('next','Next intervals',end,page.hasMore&&page.rows.length>0);
   move('last','Last intervals',last,last!==page.offset);
   host.append(pager);
  }
  const isSpp=topology.markets.find(m=>m.code===s.isoMarketCode)?.lmpStructure==='single_spp';
  if(page.rows.length){
   const headers=isSpp
    ?['Interval start','Interval end','Settlement point price','Revision','Provenance']
    :['Interval start','Interval end','Total LMP','Energy','Congestion','Marginal loss','Revision','Provenance'];
   const keys=isSpp
    ?['start','end','spp','rev','prov']
    :['start','end','total','energy','cong','loss','rev','prov'];
   const numeric=isSpp?[2,3]:[2,3,4,5,6];
   const rowsRef=page.rows;
   drawTable('lmp-rows',host,`Intervals for ${title} (${page.total} total)`,headers,keys,
    z=>rowsRef.map(r=>isSpp
     ?[displayExactInstant(r.startsAtUtc,z),displayExactInstant(r.endsAtUtc,z),r.settlementPointPrice??'—',String(r.providerRevision),isoProvenanceLabel(r.provenanceKind)]
     :[displayExactInstant(r.startsAtUtc,z),displayExactInstant(r.endsAtUtc,z),r.totalLmp??'—',r.energyComponent??'—',r.congestionComponent??'—',r.lossComponent??'—',String(r.providerRevision),isoProvenanceLabel(r.provenanceKind)]),
    rowsRef.map(r=>r.startsAtUtc),numeric,undefined,true);
  }else{
   tables.get('lmp-rows')?.destroy();
   tables.delete('lmp-rows');zoneRedrawers.delete('lmp-rows');
   host.append(el('p',page.total?'This window is empty. Return to the first intervals.':`No intervals found for ${title} in this range.`,'exchange-intake-empty'));
  }
  if(page.batches.length){
   const b=page.batches[0];
   host.append(auditDetails('Audit & technical details (latest LMP batch)',[
    ['Dataset code',s.dataset],
    ['Batch ID',b.id],
    ['Provenance',isoProvenanceLabel(b.provenanceKind)],
    ['Document SHA-256',b.documentSha256],
    ['Request ID',b.requestId],
    ['Rows in batch',String(b.rowCount)],
    ['Publication order',String(b.publicationOrder)],
   ]));
  }
 }

 function renderLmpTab(){
  if(!topology)return;
  if(topology.componentSources.length){
   drawTable(
    'sources',body,'Multi-component LMP & SPP sources',
    ['ISO market','Pricing node','Session','Cadence','Series role','Dataset','Currency'],
    ['iso','node','market','cadence','role','dataset','ccy'],
    ()=>topology!.componentSources.map(s=>[
     marketName(topology!.markets,s.isoMarketCode),
     `${s.nodeCode} · ${s.nodeDisplayName}`,
     marketSessionLabel(s.market),
     `${s.intervalMinutes} min`,
     isoSeriesRoleLabel(s.seriesRole),
     friendly(s.dataset),
     s.currencyCode.toUpperCase(),
    ]),
    topology.componentSources.map(s=>s.id),[],
    idx=>{
     const picked:IsoComponentSourceRow=topology!.componentSources[idx];
     void showPrices(picked.id,0);
     return true;
    }
   );
  }else{
   body.append(el('p','No multi-component LMP sources have been registered in this context yet.','exchange-intake-empty'));
  }

  if(lmpPrices){
   const intervals=el('section');
   body.append(intervals);
   renderIntervals(intervals,lmpPrices);
  }

  // Hosted-safe CSV/JSON LMP file importer
  if(topology.canImportMarks&&topology.componentSources.length){
   const impForm=el('form',undefined,'exchange-intake-form');impForm.noValidate=true;
   impForm.append(el('h4','Import multi-component LMP file (CSV or JSON, up to 1 MB)'));
   const fields=el('div',undefined,'exchange-intake-fields');
   const srcSel=el('select');
   for(const s of topology.componentSources)
    srcSel.append(new Option(`${marketName(topology.markets,s.isoMarketCode)} · ${s.nodeCode} · ${marketSessionLabel(s.market)} (${s.intervalMinutes}m)`,s.id));
   if(selectedSourceId)srcSel.value=selectedSourceId;
   const fmtSel=el('select');fmtSel.append(new Option('CSV','csv'),new Option('JSON','json'));
   const provSel=el('select');
   for(const p of ['OperatorRetainedFile','OfficialIsoApi','SyntheticFixture'])provSel.append(new Option(isoProvenanceLabel(p),p));
   const fileInput=el('input');fileInput.type='file';fileInput.accept='.csv,.json,text/csv,application/json';
   const textArea=el('textarea');textArea.rows=4;textArea.placeholder='Paste CSV or JSON rows, or select a local file above.';
   fileInput.onchange=async()=>{
    const f=fileInput.files?.[0];
    if(!f)return;
    if(f.size>MAX_ISO_UPLOAD_BYTES){
     fileInput.value='';
     message.textContent='Selected file exceeds the 1 MB (1,048,576 byte) upload limit.';
     return;
    }
    textArea.value=await f.text();
   };
   const wrap=(l:string,c:HTMLElement)=>{const x=el('label',l);x.append(c);return x;};
   fields.append(wrap('Target LMP source',srcSel),wrap('Format',fmtSel),wrap('Provenance',provSel),wrap('Upload file',fileInput));
   const btn=el('button','Import LMP batch','primary');btn.type='submit';
   const actBox=el('div',undefined,'exchange-intake-action-box');actBox.append(btn);
   impForm.append(fields,wrap('File contents',textArea),actBox);
   impForm.onsubmit=async ev=>{
    ev.preventDefault();if(isDisabled())return;
    const version=++readVersion;
    pending=true;message.textContent='';
    try{
     const fieldsBody={
      sourceId:srcSel.value,provenanceKind:provSel.value,
      fileFormat:fmtSel.value,fileContent:textArea.value,
     };
     const requestId=pendingLmpImport.forPayload(fieldsBody);
     const res=await o.api<{insertedMeasures:number;duplicateMeasures:number;intervalCount:number}>('iso/lmp/import',{
      requestId,...fieldsBody,
     });
     if(version!==readVersion)return;
     pendingLmpImport.clear();
     if(selectedSourceId!==fieldsBody.sourceId)fromDate='';
     selectedSourceId=fieldsBody.sourceId;
     await load(`Imported ${res.intervalCount} intervals (${res.insertedMeasures} new measures, ${res.duplicateMeasures} unchanged).`);
    }catch(e){if(version===readVersion)message.textContent=errMsg(e);}
    finally{if(version===readVersion)pending=false;}
   };
   body.append(impForm);
  }

  // Signed path spread inspector (backend-computed)
  if(topology.componentSources.length>=2){
   const spForm=el('form',undefined,'exchange-intake-form');spForm.noValidate=true;
   spForm.append(el('h4','Signed path spread inspector'));
   const sf=el('div',undefined,'exchange-intake-fields');
   const srcSel=el('select');const snkSel=el('select');
   for(const s of topology.componentSources){
    const lbl=`${marketName(topology.markets,s.isoMarketCode)} · ${s.nodeCode} · ${marketSessionLabel(s.market)} (${s.intervalMinutes}m)`;
    srcSel.append(new Option(lbl,s.id));snkSel.append(new Option(lbl,s.id));
   }
   if(topology.componentSources.length>1)snkSel.selectedIndex=1;
   const aggChk=el('input');aggChk.type='checkbox';
   const aggLbl=el('label','Aggregate subhourly intervals to hourly mean');aggLbl.prepend(aggChk);
   const lSrc=el('label','Source node series');lSrc.append(srcSel);
   const lSnk=el('label','Sink node series');lSnk.append(snkSel);
   sf.append(lSrc,lSnk,aggLbl);
   const spBtn=el('button','Compute signed spread','primary');spBtn.type='submit';
   const actBox=el('div',undefined,'exchange-intake-action-box');actBox.append(spBtn);
   spForm.append(sf,actBox);
   spForm.onsubmit=async ev=>{
    ev.preventDefault();if(isDisabled())return;
    pending=true;message.textContent='';
    try{
     const sid=o.snapshotId();
     spreadResult=await o.api<IsoSpreadResponse>('iso/lmp/spread',{
      sourceNodeSourceId:srcSel.value,sinkNodeSourceId:snkSel.value,
      aggregateToHourly:aggChk.checked,snapshotId:sid||null,
     });
     if(active)render();
    }catch(e){message.textContent=errMsg(e);}finally{pending=false;}
   };
   body.append(spForm);

   if(spreadResult){
    const detail=el('section',undefined,'exchange-intake-detail');
    detail.append(el('h3',`Path spread summary · ${isoPriceMeasureLabel(spreadResult.measure)}`));
    const dl=el('dl',undefined,'exchange-intake-facts');
    fact(dl,'Intervals aligned',String(spreadResult.intervalCount));
    fact(dl,'Interval cadence',`${spreadResult.intervalMinutes} minutes${spreadResult.aggregatedToHourly?' (hourly mean)':''}`);
    fact(dl,'Congestion payoff sign',formatCongestionSign(spreadResult.congestionPayoffSign));
    fact(dl,'Mean spread',spreadResult.meanSpread??'—');
    fact(dl,'Minimum spread',spreadResult.minSpread??'—');
    fact(dl,'Maximum spread',spreadResult.maxSpread??'—');
    detail.append(dl);
    body.append(detail);
    if(spreadResult.rows.length){
     const spRows=spreadResult.rows;
     drawTable(
      'spread-rows',body,'Interval path spreads',
      ['Interval start','Interval end','Source price','Sink price','Signed spread'],
      ['start','end','src','snk','spread'],
      z=>spRows.map(r=>[displayExactInstant(r.startsAtUtc,z),displayExactInstant(r.endsAtUtc,z),r.sourcePrice,r.sinkPrice,r.signedSpread]),
      spRows.map(r=>r.startsAtUtc),[2,3,4],undefined,true,
     );
    }
   }
  }
 }

 function renderAuctionsTab(){
  if(!topology)return;
  const zone=o.zone();
  if(topology.auctions.length){
   const auctionRows=topology.auctions;
   drawTable(
    'auctions',body,'ISO auctions',
    ['ISO market','Auction code','Kind','Round','Delivery window','Clearing known at','Status'],
    ['iso','code','kind','round','window','known','status'],
    z=>auctionRows.map(a=>[
     marketName(topology!.markets,a.isoMarketCode),
     a.auctionCode,
     isoAuctionKindLabel(a.auctionKind),
     String(a.roundNumber),
     formatDateRange(a.deliveryFrom,a.deliveryTo),
     displayExactInstant(a.clearingKnownAtUtc,z),
     isoAuctionStatusLabel(a.status),
    ]),
    auctionRows.map(a=>a.id),[3],
    idx=>{
     const picked:IsoAuctionRow=topology!.auctions[idx];
     const version=++readVersion;
     void (async()=>{
      pending=true;
      try{
       const sid=o.snapshotId();
       const marks=await readAuctionMarks(picked.id,sid);
       if(version!==readVersion||sid!==o.snapshotId())return;
       selectedAuctionId=picked.id;normalizedResult=null;clearingPrices=marks;
       render();
      }catch(e){if(version===readVersion)message.textContent=errMsg(e);}
      finally{if(version===readVersion)pending=false;}
     })();
     return true;
    },
    true
   );
  }else{
   body.append(el('p','No ISO auctions have been recorded in this context yet.','exchange-intake-empty'));
  }

  if(clearingPrices){
   const a=clearingPrices.auction;
   const selectedMarket=topology.markets.find(m=>m.code===a.isoMarketCode);
   const detail=el('section',undefined,'exchange-intake-detail');
   detail.append(el('h3',`${a.auctionCode} · Round ${a.roundNumber}`));
   const dl=el('dl',undefined,'exchange-intake-facts');
   fact(dl,'ISO market',marketName(topology.markets,a.isoMarketCode));
   fact(dl,'Auction kind',isoAuctionKindLabel(a.auctionKind));
   fact(dl,'Delivery window',formatDateRange(a.deliveryFrom,a.deliveryTo));
   fact(dl,'Clearing known at',userTime(a.clearingKnownAtUtc,zone));
   fact(dl,'Status',isoAuctionStatusLabel(a.status));
   detail.append(dl,auditDetails('Audit & technical details',[
    ['Auction ID',a.id],
    ['Publication order',String(a.publicationOrder)],
   ]));
   body.append(detail);

   if(clearingPrices.rows.length){
    const marksRef=clearingPrices.rows;
    drawTable(
     'clearing-prices',body,`Clearing prices (${clearingPrices.total} total)`,
     ['TOU class','Right type','Node / path','Clearing price','Unit basis','Provenance'],
     ['tou','right','path','price','basis','prov'],
     ()=>marksRef.map((r:IsoAuctionClearingPriceRow)=>[
      touClassLabel(r.isoMarketCode,r.touClassCode),
      isoRightTypeLabel(r.rightType),
      r.rightType==='obligation'
       ?`${r.nodeCode??''} · ${r.nodeDisplayName??''}`
       :`${r.sourceNodeCode??''} → ${r.sinkNodeCode??''}`,
      formatCurrencyAmount(r.clearingPrice,r.currencyCode),
      isoPriceUnitBasisLabel(r.priceUnitBasis),
      isoProvenanceLabel(r.provenanceKind),
     ]),
     marksRef.map(r=>r.id),[3],
    );

    // Server-backed MTA hourly-rate & remaining-period value calculator
    const normForm=el('form',undefined,'exchange-intake-form');normForm.noValidate=true;
    normForm.append(el('h4','Mark-to-auction normalization calculator'));
    const nf=el('div',undefined,'exchange-intake-fields');
    const touSel=el('select');
    replaceChoices(touSel,
     rowsForMarket(topology.touClasses,a.isoMarketCode).map(tc=>[displayName(tc.displayName),tc.touClassCode] as const),
     `No TOU classes are bound for ${marketName(topology.markets,a.isoMarketCode)}`);
    const rightSel=el('select');
    rightSel.append(new Option('Obligation','obligation'));
    if(selectedMarket?.ftrSupportsOptions!==false)
     rightSel.append(new Option('Option','option'));
    const isoNodes=topology.nodesPage.rows.filter(n=>n.isoMarketCode===a.isoMarketCode);
    const srcSel=el('select');srcSel.append(new Option('None (single node)',''));
    const snkSel=el('select');snkSel.append(new Option('None',''));
    const singleSel=el('select');singleSel.append(new Option('None (path)',''));
    for(const n of isoNodes){
     const lbl=`${n.nodeCode} · ${n.displayName}`;
     srcSel.append(new Option(lbl,n.id));snkSel.append(new Option(lbl,n.id));singleSel.append(new Option(lbl,n.id));
    }
    // A mark is either one node or a source→sink path; options are always paths.
    const syncRightFields=()=>{
     const isOption=rightSel.value==='option';
     if(isOption)singleSel.value='';
     const path=Boolean(srcSel.value||snkSel.value);
     singleSel.disabled=isOption||path;
     srcSel.disabled=snkSel.disabled=Boolean(singleSel.value);
    };
    rightSel.onchange=srcSel.onchange=snkSel.onchange=singleSel.onchange=syncRightFields;syncRightFields();
    const mwInput=el('input');mwInput.type='text';mwInput.required=true;mwInput.placeholder='Enter MW quantity (e.g. 25)';
    const asOfInput=el('input');asOfInput.type='date';
    const wrap=(l:string,c:HTMLElement)=>{const x=el('label',l);x.append(c);return x;};
    nf.append(
     wrap('TOU class',touSel),wrap('Right type',rightSel),wrap('Single node (obligation)',singleSel),
     wrap('Source node (path)',srcSel),wrap('Sink node (path)',snkSel),
     wrap('MW quantity',mwInput),wrap('As-of operating date (optional)',asOfInput),
    );
    const nBtn=el('button','Normalize clearing rate','primary');nBtn.type='submit';
    const nBox=el('div',undefined,'exchange-intake-action-box');nBox.append(nBtn);
    normForm.append(nf,nBox);
    normForm.onsubmit=async ev=>{
     ev.preventDefault();if(isDisabled())return;
     const mwText=mwInput.value.trim();
     if(!touSel.value){message.textContent='Choose a TOU class for this auction market.';return;}
     if(!singleSel.value&&!(srcSel.value&&snkSel.value)){message.textContent='Choose a single node, or both a source and a sink node.';return;}
     if(!mwText){message.textContent='Enter an explicit non-zero MW quantity.';return;}
     pending=true;message.textContent='';
     try{
      const sid=o.snapshotId();
      normalizedResult=await o.api<IsoNormalizeMarkResponse>('iso/auctions/normalize',{
       auctionId:a.id,touClassCode:touSel.value,rightType:rightSel.value,
       nodeId:singleSel.value||null,sourceNodeId:srcSel.value||null,sinkNodeId:snkSel.value||null,
       mwQuantity:mwText,asOfOperatingDate:asOfInput.value||null,snapshotId:sid||null,
      });
      if(active)render();
     }catch(e){message.textContent=errMsg(e);}finally{pending=false;}
    };
    body.append(normForm);

    if(normalizedResult){
     const rCard=el('section',undefined,'exchange-intake-detail');
     rCard.append(el('h3',`Normalized auction mark · ${normalizedResult.auctionCode}`));
     const rdl=el('dl',undefined,'exchange-intake-facts');
     fact(rdl,'Retained unit basis',isoPriceUnitBasisLabel(normalizedResult.priceUnitBasis));
     fact(rdl,'Raw clearing price',formatCurrencyAmount(normalizedResult.rawClearingPrice,normalizedResult.currencyCode));
     fact(rdl,'Normalized hourly rate',`${normalizedResult.normalizedHourlyRate} ${normalizedResult.currencyCode.toUpperCase()}/MWh`);
     fact(rdl,'Total eligible TOU hours',String(normalizedResult.totalEligibleHours));
     fact(rdl,'Remaining eligible hours',`${normalizedResult.remainingEligibleHours} (from ${normalizedResult.asOfOperatingDate})`);
     fact(rdl,'Full period value',formatCurrencyAmount(normalizedResult.fullPeriodValue,normalizedResult.currencyCode));
     fact(rdl,'Remaining period value',formatCurrencyAmount(normalizedResult.remainingPeriodValue,normalizedResult.currencyCode));
     rCard.append(rdl);
     body.append(rCard);
    }
   }else{
    body.append(el('p','No clearing prices have been imported for this auction yet.','exchange-intake-empty'));
   }

   if(topology.canImportMarks){
    const cForm=el('form',undefined,'exchange-intake-form');cForm.noValidate=true;
    cForm.append(el('h4','Import auction clearing prices (CSV or JSON, up to 1 MB)'));
    const cf=el('div',undefined,'exchange-intake-fields');
    const nmSel=el('select');
    nmSel.append(new Option('All models (unique node codes)',''));
    for(const nm of topology.networkModels.filter(m=>m.isoMarketCode===a.isoMarketCode))
     nmSel.append(new Option(`${nm.modelCode} (${formatDateRange(nm.effectiveFrom,nm.effectiveTo)})`,nm.id));
    const fmtSel=el('select');fmtSel.append(new Option('CSV','csv'),new Option('JSON','json'));
    const provSel=el('select');
    for(const p of ['OperatorRetainedFile','OfficialIsoApi','SyntheticFixture'])provSel.append(new Option(isoProvenanceLabel(p),p));
    const fileIn=el('input');fileIn.type='file';fileIn.accept='.csv,.json,text/csv,application/json';
    const txt=el('textarea');txt.rows=4;txt.placeholder='Paste CSV or JSON clearing marks, or upload a local file above.';
    fileIn.onchange=async()=>{
     const f=fileIn.files?.[0];
     if(!f)return;
     if(f.size>MAX_ISO_UPLOAD_BYTES){
      fileIn.value='';
      message.textContent='Selected file exceeds the 1 MB (1,048,576 byte) upload limit.';
      return;
     }
     txt.value=await f.text();
    };
    const wrap=(l:string,c:HTMLElement)=>{const x=el('label',l);x.append(c);return x;};
    cf.append(wrap('Network model (optional)',nmSel),wrap('Format',fmtSel),wrap('Provenance',provSel),wrap('Upload file',fileIn));
    const cBtn=el('button','Import clearing prices','primary');cBtn.type='submit';
    const cBox=el('div',undefined,'exchange-intake-action-box');cBox.append(cBtn);
    cForm.append(cf,wrap('File contents',txt),cBox);
    cForm.onsubmit=async ev=>{
     ev.preventDefault();if(isDisabled())return;
     pending=true;message.textContent='';
     try{
      const fieldsBody={
       auctionId:a.id,provenanceKind:provSel.value,
       fileFormat:fmtSel.value,fileContent:txt.value,
       networkModelId:nmSel.value||null,
      };
      const requestId=pendingClearingImport.forPayload(fieldsBody);
      const res=await o.api<{insertedCount:number;duplicateCount:number}>('iso/auctions/clearing-prices/import',{
       requestId,...fieldsBody,
      });
      pendingClearingImport.clear();
      await load(`Imported ${res.insertedCount} clearing marks (${res.duplicateCount} unchanged).`);
     }catch(e){message.textContent=errMsg(e);}finally{pending=false;}
    };
    body.append(cForm);
   }
  }

  if(topology.canEditDefinitions&&topology.markets.length){
   const aForm=el('form',undefined,'exchange-intake-form');aForm.noValidate=true;
   aForm.append(el('h4','Register ISO auction'));
   const af=el('div',undefined,'exchange-intake-fields');
   const isoSel=el('select');for(const m of topology.markets)isoSel.append(new Option(m.name,m.code));
   const kindSel=el('select');
   for(const k of ['annual','monthly','balance_of_planning_period','long_term','seasonal','capacity_bra','capacity_incremental','capacity_strip','capacity_monthly','capacity_spot'])
    kindSel.append(new Option(isoAuctionKindLabel(k),k));
   const codeIn=el('input');codeIn.required=true;codeIn.placeholder='e.g. PJM 2026-07 monthly';
   const roundIn=el('input');roundIn.type='number';roundIn.min='1';roundIn.max='64';roundIn.required=true;roundIn.placeholder='1';
   const fromIn=el('input');fromIn.type='date';fromIn.required=true;
   const toIn=el('input');toIn.type='date';toIn.required=true;
   const statusSel=el('select');for(const s of ['scheduled','cleared','finalized','cancelled'])statusSel.append(new Option(isoAuctionStatusLabel(s),s));
   const knownIn=el('input');
   const knownLbl=el('label','Clearing knowledge time');knownLbl.append(knownIn);
   const knownControl=zonedField(knownIn,o.zone,o.api,{allowNow:true});
   const wrap=(l:string,c:HTMLElement)=>{const x=el('label',l);x.append(c);return x;};
   af.append(
    wrap('ISO market',isoSel),wrap('Auction kind',kindSel),wrap('Auction code',codeIn),
    wrap('Round',roundIn),wrap('Delivery start',fromIn),wrap('Delivery end (exclusive)',toIn),
    knownLbl,wrap('Status',statusSel),
   );
   const aBtn=el('button','Save auction','primary');aBtn.type='submit';
   const aBox=el('div',undefined,'exchange-intake-action-box');aBox.append(aBtn);
   aForm.append(af,aBox);
   aForm.onsubmit=async ev=>{
    ev.preventDefault();if(isDisabled())return;
    pending=true;message.textContent='';
    try{
     const knownUtc=await knownControl.instant();
     const fieldsBody={
      isoReferenceCatalogId:topology!.referenceCatalogId,
      isoReferenceRevisionId:topology!.referenceRevisionId,
      isoMarketCode:isoSel.value,auctionKind:kindSel.value,auctionCode:codeIn.value.trim(),
      roundNumber:Number(roundIn.value),deliveryFrom:fromIn.value,deliveryTo:toIn.value,
      clearingKnownAtUtc:knownUtc,status:statusSel.value,
     };
     const requestId=pendingAuctionSave.forPayload(fieldsBody);
     await o.api('iso/auctions/save',{requestId,...fieldsBody});
     pendingAuctionSave.clear();
     await load('ISO auction saved.');
    }catch(e){message.textContent=errMsg(e);}finally{pending=false;}
   };
   body.append(aForm);
  }
 }

 function render(){
  clearTables();
  renderSummary();
  for(const [id,btn] of tabButtons){
   btn.classList.toggle('active',activeTab===id);
   btn.setAttribute('aria-selected',String(activeTab===id));
  }
  body.replaceChildren();
  if(!topology)return;
  if(activeTab==='lmp')renderLmpTab();
  else if(activeTab==='auctions')renderAuctionsTab();
  else if(activeTab==='awards')ftrOps.renderAwardsTab(body,topology);
  else if(activeTab==='funding')ftrOps.renderFundingTab(body,topology);
  else if(activeTab==='bids')ftrOps.renderBidsTab(body,topology);
  else if(activeTab==='arrs')ftrOps.renderArrsTab(body,topology);
  else if(activeTab==='options')ftrOps.renderOptionsTab(body,topology);
  else if(activeTab==='generation')generation.render(body,topology);
  else if(activeTab==='virtuals')virtualOps.renderVirtualsTab(body,topology);
  else virtualOps.renderVirtualIntakeTab(body,topology);
 }

 return {
  load,
  refresh:()=>{
   if(!active||!topology)return;
   refreshUserTimes(root,o.zone());
   for(const redraw of zoneRedrawers.values())redraw();
  },
  reset:()=>{
   readVersion++;active=false;pending=false;fromDate='';clearTables();
   pendingLmpImport.clear();pendingClearingImport.clear();pendingAuctionSave.clear();
   ftrOps.reset();
   virtualOps.reset();
   generation.reset();
   topology=null;selectedSourceId=null;lmpPrices=null;spreadResult=null;selectedAuctionId=null;clearingPrices=null;normalizedResult=null;
   message.textContent='';tiles.replaceChildren();body.replaceChildren();
  },
  leave:()=>{readVersion++;active=false;pending=false;clearTables();},
 };
}
