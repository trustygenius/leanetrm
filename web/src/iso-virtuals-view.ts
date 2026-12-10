import type {Holding} from './desk-model.js';
import {auditDetails,isoProvenanceLabel} from './display-labels.js';
import {
 MAX_ISO_UPLOAD_BYTES,
 buildTopologyQuery,
 formatCurrencyAmount,
 formatVirtualHourLabel,
 formatVirtualPath,
 isoVirtualKindLabel,
 isoVirtualRtPriceSourceLabel,
 isoVirtualRtSourceLabel,
 isoVirtualSettlementLabel,
 isoVirtualSideRoleLabel,
 isoVirtualValuationLabel,
 marketName,
 type IsoTopologyResponse,
 type IsoPricingNodeRow,
 type IsoVirtualAwardBatchesResponse,
 type IsoVirtualOperatingHoursResponse,
 type IsoVirtualTradeDetail,
 type IsoVirtualTradeRow,
} from './iso-markets-model.js';
import {displayExactInstant,publicText} from './market-view.js';
import type {DetailRead,TermSection} from './position-panel.js';
import {renderRegularTable} from './regular-table.js';
import {zonedField} from './user-time.js';
import {userTime} from './user-time-display.js';

type Api=<T>(path:string,body?:unknown,signal?:AbortSignal)=>Promise<T>;

type DrawTable=(
 name:string,parent:HTMLElement,title:string,headers:string[],keys:string[],
 buildRows:(zone:string)=>string[][],rowKeys:string[],numeric:number[],
 open?:(index:number)=>boolean,hasZoneTimestamps?:boolean
)=>void;

export type IsoVirtualsHost={
 api:Api;
 zone:()=>string;
 snapshotId:()=>string;
 isDisabled:()=>boolean;
 setBusy:(busy:boolean)=>void;
 setMessage:(text:string)=>void;
 reload:()=>Promise<void>;
 redraw:()=>void;
 drawTable:DrawTable;
};

interface AccountsAndMappingsPayload{
 accounts:{id:string;isoMarketCode:string;externalAccountId:string;displayName:string;accountRole:string;legalEntityId:string|null;legalEntityRevision:number|null}[];
 mappings:{id:string;isoAccountId:string;externalAccountId:string;isoMarketCode:string;bookId:string;bookName:string;counterpartyId:string;counterpartyRevision:number;counterpartyName:string}[];
 books:{id:string;name:string;portfolio_id:string;portfolio:string}[];
 legalEntities:{id:string;revision:number;code:string;name:string}[];
 counterparties:{id:string;revision:number;code:string;name:string}[];
 capabilities:{canReadTrades:boolean;canStageAwards:boolean;canBookAwards:boolean;canDetermineFunding:boolean};
}

interface FtrCatalogMeta{
 definitionRevisionId:string|null;
 curves:{curveCode:string;contracts:{contractId:string;deliveryFrom:string;deliveryTo:string}[]}[];
}

type VirtualCurveRole='rtNodeCurve'|'dartSpreadCurve'|'rtSourceCurve'|'rtSinkCurve'|'rtSourceLossCurve'|'rtSinkLossCurve';
type VirtualCurveValues=Partial<Record<VirtualCurveRole,string>>;
const virtualCurveLabels:Record<VirtualCurveRole,string>={
 rtNodeCurve:'RT node forward curve',dartSpreadCurve:'DART spread curve',
 rtSourceCurve:'RT source forward curve',rtSinkCurve:'RT sink forward curve',
 rtSourceLossCurve:'RT source marginal-loss curve',rtSinkLossCurve:'RT sink marginal-loss curve',
};

// Both booking forms edit the same explicit curve bindings. The backend validates
// their units, policies and pricing coverage; no curve is selected from mark levels.
function createVirtualCurveFields(catalog:FtrCatalogMeta|null,prefix:string,values:VirtualCurveValues={}){
 const fields=el('div',undefined,'exchange-intake-fields');
 const controls=new Map<VirtualCurveRole,{select:HTMLSelectElement;label:HTMLElement}>();
 let active:VirtualCurveRole[]=[];
 for(const role of Object.keys(virtualCurveLabels) as VirtualCurveRole[]){
  const select=el('select');select.id=`${prefix}-${role}`;select.dataset.virtualCurve=role;
  select.append(new Option('Choose a curve or no curve…',''),new Option('No curve (settled hours only)','none'));
  for(const curve of catalog?.curves??[])for(const contract of curve.contracts)
   select.append(new Option(`${curve.curveCode} · ${contract.deliveryFrom} to ${contract.deliveryTo}`,`${curve.curveCode}|${contract.contractId}`));
  select.value=values[role]??'';
  select.onchange=()=>{values[role]=select.value;};
  const label=wrap(virtualCurveLabels[role],select);fields.append(label);controls.set(role,{select,label});
 }
 return {
  element:fields,
  setPolicy(kind:string,valuation:string,settlement:string){
   const path=kind==='up_to_congestion'||kind==='dam_ptp_obligation';
   active=valuation==='explicit_dart_spread_mark_v1'?['dartSpreadCurve']
    :!path?['rtNodeCurve']
    :settlement==='pjm_utc_congestion_plus_loss_v1'?['rtSourceCurve','rtSinkCurve','rtSourceLossCurve','rtSinkLossCurve']
    :['rtSourceCurve','rtSinkCurve'];
   for(const [role,{select,label}] of controls){
    const shown=active.includes(role);label.hidden=!shown;select.disabled=!shown;
    if(!shown){select.value='';delete values[role];}
   }
  },
  read(){
   const curves:Partial<Record<VirtualCurveRole,{curveCode:string;contractId:string}>>={};
   let omitted=0;
   for(const role of active){
    const value=controls.get(role)!.select.value;
    if(!value)throw Error(`Choose ${virtualCurveLabels[role].toLowerCase()}, or explicitly select no curve for settled hours.`);
    if(value==='none'){omitted++;continue;}
    const [curveCode,contractId]=value.split('|');curves[role]={curveCode,contractId};
   }
   if(omitted&&omitted!==active.length)throw Error('Choose the complete set of forward and marginal-loss curves for this policy, or explicitly omit all curves for settled hours.');
   return omitted===active.length?null:curves;
  },
 };
}

function el<K extends keyof HTMLElementTagNameMap>(tag:K,text?:string,className?:string):HTMLElementTagNameMap[K]{
 const n=document.createElement(tag);
 if(text!==undefined)n.textContent=publicText(text);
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

function wrap(label:string,control:HTMLElement){
 const l=el('label',label);
 l.append(control);
 return l;
}

function errMsg(error:unknown):string{
 const raw=error instanceof Error?error.message:String(error);
 return publicText(raw)||'The ISO virtual operation could not be completed.';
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

const str=(obj:Record<string,unknown>,key:string):string=>{
 const v=obj[key];
 return v===null||v===undefined?'':String(v);
};

export function createIsoVirtualsTabs(h:IsoVirtualsHost){
 let trades:IsoVirtualTradeRow[]=[];
 let selectedTradeId:string|null=null;
 let tradeDetail:IsoVirtualTradeDetail|null=null;
 let batches:IsoVirtualAwardBatchesResponse|null=null;
 let accountsData:AccountsAndMappingsPayload|null=null;
 let catalogMeta:FtrCatalogMeta|null=null;
 let accessError:string|null=null;
 let isoFilter='';
 let dateFilter='';
 let operatingHours:IsoVirtualOperatingHoursResponse|null=null;
 const selectedStripKeys=new Set<string>();
 const stripCurveValues=new Map<string,VirtualCurveValues>();
 const pendingBook=createPendingRequest();
 const pendingImport=createPendingRequest();
 const pendingBulkBook=createPendingRequest();
 const pendingDetermination=createPendingRequest();

 async function loadTradeDetail(tradeId:string){
  const sid=h.snapshotId();
  const q=sid?`?snapshotId=${encodeURIComponent(sid)}`:'';
  tradeDetail=await h.api<IsoVirtualTradeDetail>(`iso/virtuals/trades/${encodeURIComponent(tradeId)}${q}`);
 }

 async function load(){
  accessError=null;
  const sid=h.snapshotId();
  const tq=new URLSearchParams();
  if(sid)tq.set('snapshotId',sid);
  if(isoFilter)tq.set('iso',isoFilter);
  if(dateFilter)tq.set('operatingDate',dateFilter);
  const tqs=tq.toString();

  const bq=new URLSearchParams();
  if(sid)bq.set('snapshotId',sid);
  if(isoFilter)bq.set('iso',isoFilter);
  if(dateFilter)bq.set('operatingDate',dateFilter);
  const bqs=bq.toString();

  const aq=sid?`?snapshotId=${encodeURIComponent(sid)}`:'';

  try{
   const cat=await h.api<AccountsAndMappingsPayload&FtrCatalogMeta>(`iso/ftr/catalog${aq}`);
   accountsData=cat;
   catalogMeta=cat;
   if(cat.capabilities?.canReadTrades){
    const [tradesRes,batchesRes]=await Promise.all([
     h.api<{trades:IsoVirtualTradeRow[]}>(tqs?`iso/virtuals/trades?${tqs}`:'iso/virtuals/trades'),
     h.api<IsoVirtualAwardBatchesResponse>(bqs?`iso/virtuals/awards/batches?${bqs}`:'iso/virtuals/awards/batches'),
    ]);
    trades=tradesRes.trades;
    batches=batchesRes;
    if(selectedTradeId&&!trades.some(t=>t.tradeId===selectedTradeId)){
     selectedTradeId=null;
     tradeDetail=null;
    }
    if(!selectedTradeId&&trades.length)selectedTradeId=trades[0].tradeId;
    if(selectedTradeId)await loadTradeDetail(selectedTradeId);
   }else{
    trades=[];
    batches=null;
    selectedTradeId=null;
    tradeDetail=null;
   }
  }catch(e){
   accountsData=null;
   catalogMeta=null;
   trades=[];
   batches=null;
   selectedTradeId=null;
   tradeDetail=null;
   accessError=errMsg(e);
  }
 }

 function renderVirtualsTab(body:HTMLElement,topology:IsoTopologyResponse){
  if(accessError){
   body.append(el('p',accessError,'exchange-intake-empty'));
   return;
  }
  if(!accountsData){
   body.append(el('p','Loading ISO virtual and UTC positions…','exchange-intake-empty'));
   return;
  }
  const zone=h.zone();
  // 1. Filter bar
  const filterBar=el('form',undefined,'exchange-intake-form');filterBar.noValidate=true;
  const fRow=el('div',undefined,'exchange-intake-fields');
  const isoSel=el('select');isoSel.id='iso-virtual-filter-market';
  isoSel.append(new Option('All ISO markets',''));
  for(const m of topology.markets)isoSel.append(new Option(m.name,m.code));
  isoSel.value=isoFilter;
  const dateIn=el('input');dateIn.id='iso-virtual-filter-date';dateIn.type='date';dateIn.value=dateFilter;
  const filterBtn=el('button','Apply filter','secondary');filterBtn.type='submit';
  const clearBtn=el('button','Clear','secondary');clearBtn.type='button';
  clearBtn.onclick=()=>{
   isoFilter='';dateFilter='';
   void (async()=>{h.setBusy(true);try{await h.reload();}catch(e){h.setMessage(errMsg(e));}finally{h.setBusy(false);}})();
  };
  fRow.append(wrap('ISO market',isoSel),wrap('Operating date',dateIn));
  const fAct=el('div',undefined,'exchange-intake-action-box');fAct.append(filterBtn,clearBtn);
  filterBar.append(fRow,fAct);
  filterBar.onsubmit=ev=>{
   ev.preventDefault();if(h.isDisabled())return;
   isoFilter=isoSel.value;dateFilter=dateIn.value;
   void (async()=>{h.setBusy(true);try{await h.reload();}catch(e){h.setMessage(errMsg(e));}finally{h.setBusy(false);}})();
  };
  body.append(filterBar);

  // 2. Booked operating-day virtual strips table
  if(trades.length){
   const snapshotTrades=trades;
   h.drawTable(
    'virtual-trades',body,'ISO virtual & UTC positions',
    ['Trade','ISO market','Operating date','Product','Node / path','Hours','Cleared MWh','DA cleared','RT floating','Realized DART','Unrealized DART','Net DART P&L','Status'],
    ['ref','iso','opDate','kind','path','hours','mwh','da','rt','realized','unrealized','net','status'],
    ()=>snapshotTrades.map(t=>[
     t.tradeReference,
     marketName(topology.markets,t.isoMarketCode),
     t.operatingDate,
     isoVirtualKindLabel(t.virtualKind),
     formatVirtualPath(t.sourceNodeCode,t.sinkNodeCode),
     t.settledHours!==null&&t.unsettledHours!==null?`${t.settledHours}/${t.totalHours} settled`:String(t.totalHours),
     t.totalClearedMwh,
     formatCurrencyAmount(t.daClearedCash,t.currency),
     formatCurrencyAmount(t.rtFloatingValue,t.currency),
     formatCurrencyAmount(t.realizedDartPnl,t.currency),
     formatCurrencyAmount(t.unrealizedDartPnl,t.currency),
     formatCurrencyAmount(t.netDartPnl,t.currency),
     t.valuationError?'Unavailable':t.unsettledHours===0?'Settled':'Intraday',
    ]),
    snapshotTrades.map(t=>t.tradeId),
    [6,7,8,9,10,11],
    idx=>{
     const picked=snapshotTrades[idx];
     selectedTradeId=picked.tradeId;
     void (async()=>{
      h.setBusy(true);
      try{await loadTradeDetail(picked.tradeId);h.redraw();}
      catch(e){h.setMessage(errMsg(e));}
      finally{h.setBusy(false);}
     })();
     return true;
    },
   );
  }else{
   body.append(el('p','No ISO virtual or Up-to-Congestion strips have been booked in this context yet.','exchange-intake-empty'));
  }

  // 3. Selected operating-day detail & 23/24/25h DST hourly matrix
  if(tradeDetail){
   const detail=tradeDetail;
   const inst=detail.instrument;
   const head=detail.head;
   const ccy=str(inst,'currency')||str(inst,'currency_code').toUpperCase();
   const card=el('section',undefined,'exchange-intake-detail');
   card.dataset.virtualDetail=str(head,'trade_id');
   card.append(el('h3',`${str(head,'trade_reference')?`TR-${String(head.trade_reference).padStart(6,'0')}`:''} · ${isoVirtualKindLabel(str(inst,'virtual_kind'))} · ${formatVirtualPath(str(inst,'source_node_code'),str(inst,'sink_node_code')||null)} (${str(inst,'operating_date')})`));

   const dl=el('dl',undefined,'exchange-intake-facts');
   fact(dl,'ISO market',str(inst,'iso_market_name')||marketName(topology.markets,str(inst,'iso_market_code')));
   fact(dl,'Operating date',str(inst,'operating_date'));
   fact(dl,'Operating-day hours',`${str(inst,'slot_count')} hours`);
   fact(dl,'Settlement policy',isoVirtualSettlementLabel(str(inst,'settlement_policy')));
   fact(dl,'RT source policy',isoVirtualRtSourceLabel(str(inst,'rt_source_policy')));
   fact(dl,'Valuation policy',isoVirtualValuationLabel(str(inst,'valuation_policy')));
   fact(dl,'Payment time',userTime(str(inst,'payment_at'),zone));
   fact(dl,'Book',`${detail.book.name} (${detail.book.portfolio})`);
   fact(dl,'ISO account',`${detail.account.external_account_id} · ${detail.account.display_name}`);
   if(detail.valuation){
    fact(dl,'DA cleared cash',formatCurrencyAmount(detail.valuation.daClearedCash,ccy));
    fact(dl,'RT floating value',formatCurrencyAmount(detail.valuation.rtFloatingValue,ccy));
    fact(dl,'Realized DART P&L',formatCurrencyAmount(detail.valuation.realizedDartPnl,ccy));
    fact(dl,'Unrealized DART P&L',formatCurrencyAmount(detail.valuation.unrealizedDartPnl,ccy));
    fact(dl,'Net DART P&L',formatCurrencyAmount(detail.valuation.netDartPnl,ccy));
    fact(dl,'Hour settlement',`${detail.valuation.settledHours} settled / ${detail.valuation.unsettledHours} unsettled (${detail.valuation.totalHours} total)`);
   }else if(detail.valuationError){
    fact(dl,'Valuation status',publicText(detail.valuationError));
   }
   card.append(dl);

   if(topology.working&&accountsData?.capabilities.canDetermineFunding&&detail.valuation){
    const detBtn=el('button','Record DART determination','primary');
    detBtn.type='button';detBtn.dataset.action='record-virtual-determination';
    detBtn.onclick=()=>{
     if(h.isDisabled())return;
     void (async()=>{
      h.setBusy(true);h.setMessage('');
      try{
       const sid=h.snapshotId();
       const payload={snapshotId:sid||null,tradeId:str(head,'trade_id')};
       const requestId=pendingDetermination.forPayload(payload);
       const res=await h.api<{created:boolean;inputSha256:string}>('iso/virtuals/determinations/record',{requestId,...payload});
       pendingDetermination.clear();
       await h.reload();
       h.setMessage(res.created?'Recorded immutable DART settlement determination receipt.':'Identical DART settlement determination receipt already recorded.');
      }catch(e){h.setMessage(errMsg(e));}
      finally{h.setBusy(false);}
     })();
    };
    const actRow=el('div',undefined,'exchange-intake-action-box');actRow.append(detBtn);
    card.append(actRow);
   }

   card.append(auditDetails('Audit & technical details',[
    ['Trade ID',str(head,'trade_id')],
    ['Binding ID',str(head,'binding_id')],
    ['Instrument ID',str(head,'instrument_id')],
    ['Definition revision ID',str(head,'definition_revision_id')],
    ['Quantity scale',str(head,'quantity_scale')],
    ...detail.members.map(m=>[`Side slot ${m.slot} (${isoVirtualSideRoleLabel(m.role)}, coeff ${m.coefficient})`,m.side_id] as [string,string]),
    ...detail.determinations.map((d,i)=>[`Determination #${i+1} SHA-256`,d.input_sha256] as [string,string]),
   ]));
   body.append(card);

   // 23h/24h/25h DST hourly matrix table
   const hourRows=detail.hours;
   h.drawTable(
    'virtual-hourly-matrix',body,`Operating-day hourly matrix (${hourRows.length} hours)`,
    ['Hour','Interval','Cleared MW','Cleared DA price','RT / mark price','Price source','DA cash','RT cash','DART P&L','Status'],
    ['hb','interval','mw','daPrice','rtPrice','src','daCash','rtCash','dart','status'],
    z=>hourRows.map(r=>[
     formatVirtualHourLabel(r.hourBeginning,r.dstOccurrence),
     `${displayExactInstant(r.hourStartUtc,z)} – ${displayExactInstant(r.hourEndUtc,z)}`,
     r.clearedMw,
     formatCurrencyAmount(r.clearedDaPrice,ccy),
     formatCurrencyAmount(r.rtPrice,ccy),
     isoVirtualRtPriceSourceLabel(r.rtPriceSource),
     formatCurrencyAmount(r.daCash,ccy),
     formatCurrencyAmount(r.rtCash,ccy),
     formatCurrencyAmount(r.dartPnl,ccy),
     r.isSettled?'Settled':'Open / Intraday',
    ]),
    hourRows.map(r=>r.hourStartUtc),
    [2,3,4,6,7,8],
    undefined,
    true,
   );
  }

  // 4. Manual operating-day virtual / UTC strip booking form (working mode + BookTrade only)
  if(topology.working&&accountsData?.capabilities.canBookAwards&&topology.markets.length&&accountsData.books.length){
   renderManualBookForm(body,topology,accountsData);
  }
 }

 function renderManualBookForm(body:HTMLElement,topology:IsoTopologyResponse,accts:AccountsAndMappingsPayload){
  const form=el('form',undefined,'exchange-intake-form');form.noValidate=true;form.dataset.isoVirtualBookForm='true';
  form.append(el('h4','Book operating-day virtual / UTC strip'));

  const isoSel=el('select');isoSel.id='iso-virtual-book-market';
  for(const m of topology.markets)isoSel.append(new Option(m.name,m.code));
  if(operatingHours)isoSel.value=operatingHours.isoMarketCode;

  const opDateIn=el('input');opDateIn.id='iso-virtual-book-op-date';opDateIn.type='date';opDateIn.required=true;
  if(operatingHours)opDateIn.value=operatingHours.operatingDate;

  const kindSel=el('select');kindSel.id='iso-virtual-book-kind';
  const settleSel=el('select');settleSel.id='iso-virtual-book-settlement';
  const valSel=el('select');valSel.id='iso-virtual-book-valuation';
  for(const v of ['intraday_rt_forward_mark_v1','explicit_dart_spread_mark_v1'])
   valSel.append(new Option(isoVirtualValuationLabel(v),v));

  const srcSel=el('select');srcSel.id='iso-virtual-book-source';
  const sinkSel=el('select');sinkSel.id='iso-virtual-book-sink';
  const acctSel=el('select');acctSel.id='iso-virtual-book-account';
  const bookSel=el('select');bookSel.id='iso-virtual-book-book';
  for(const b of accts.books)bookSel.append(new Option(`${b.name} (${b.portfolio})`,b.id));

  const leSel=el('select');leSel.id='iso-virtual-book-le';
  for(const le of accts.legalEntities)leSel.append(new Option(`${le.name} (${le.code})`,`${le.id}|${le.revision}`));

  const cpSel=el('select');cpSel.id='iso-virtual-book-cp';
  for(const cp of accts.counterparties)cpSel.append(new Option(`${cp.name} (${cp.code})`,`${cp.id}|${cp.revision}`));

  const tradeDateIn=el('input');tradeDateIn.id='iso-virtual-book-trade-date';tradeDateIn.type='date';tradeDateIn.required=true;
  const payIn=el('input');payIn.id='iso-virtual-book-payment-at';
  const payLbl=el('label','Settlement payment time');payLbl.append(payIn);
  const payControl=zonedField(payIn,h.zone,h.api,{allowNow:true});

  const mwIn=el('input');mwIn.id='iso-virtual-book-mw';mwIn.type='text';mwIn.placeholder='Cleared MW per hour (e.g. 25)';
  const daPriceIn=el('input');daPriceIn.id='iso-virtual-book-da-price';daPriceIn.type='text';daPriceIn.placeholder='Cleared DA price / spread (e.g. 42.50)';

  const curveFields=createVirtualCurveFields(catalogMeta,'iso-virtual-book');
  const syncCurveControls=()=>curveFields.setPolicy(kindSel.value,valSel.value,settleSel.value);

  const nodeSearch=el('input');nodeSearch.type='search';nodeSearch.id='iso-virtual-node-search';
  const nodeFind=el('button','Find pricing nodes','secondary');nodeFind.type='button';nodeFind.id='iso-virtual-node-find';
  const nodePrev=el('button','Previous nodes','secondary');nodePrev.type='button';nodePrev.id='iso-virtual-node-prev';
  const nodeNext=el('button','Next nodes','secondary');nodeNext.type='button';nodeNext.id='iso-virtual-node-next';
  const nodeStatus=el('p',undefined,'field-help');nodeStatus.setAttribute('role','status');
  const nodeActions=el('div',undefined,'exchange-intake-action-box');nodeActions.append(nodeFind,nodePrev,nodeNext);
  let nodeRequest=0,nodeOffset=0,nodeHasMore=false,nodeLoading=false;
  let nodeRows:IsoPricingNodeRow[]=[];
  const selectedNodes=new Map<HTMLSelectElement,IsoPricingNodeRow>();
  const drawNodeChoices=()=>{
   for(const select of [srcSel,sinkSel]){
    const selected=selectedNodes.get(select);
    const offered=selected&&!nodeRows.some(n=>n.id===selected.id)?[selected,...nodeRows]:nodeRows;
    select.replaceChildren(new Option(select===srcSel?'Choose source node…':'Choose sink node…',''),...offered.map(n=>new Option(`${n.nodeCode} · ${n.displayName}`,n.id)));
    select.value=selected?.id??'';
   }
  };
  const syncNodeControls=()=>{
   srcSel.disabled=nodeLoading;
   sinkSel.disabled=nodeLoading||!(kindSel.value==='up_to_congestion'||kindSel.value==='dam_ptp_obligation');
   nodeFind.disabled=nodeLoading;nodePrev.disabled=nodeLoading||nodeOffset===0;nodeNext.disabled=nodeLoading||!nodeHasMore;
  };
  for(const select of [srcSel,sinkSel])select.onchange=()=>{
   const selected=nodeRows.find(n=>n.id===select.value)??selectedNodes.get(select);
   if(selected&&select.value===selected.id)selectedNodes.set(select,selected);else selectedNodes.delete(select);
  };
  const loadNodes=async(offset:number)=>{
   const request=++nodeRequest,iso=isoSel.value;
   nodeLoading=true;syncNodeControls();nodeStatus.textContent='Loading pricing nodes…';
   try{
    const response=await h.api<IsoTopologyResponse>(buildTopologyQuery({
     iso,search:nodeSearch.value.trim(),limit:200,offset,snapshotId:h.snapshotId()||undefined,
     referenceCatalogId:topology.referenceCatalogId,referenceRevisionId:topology.referenceRevisionId,
    }));
    if(request!==nodeRequest)return;
    nodeRows=response.nodesPage.rows.filter(n=>n.isoMarketCode===iso);
    nodeOffset=response.nodesPage.offset;nodeHasMore=response.nodesPage.hasMore;
    drawNodeChoices();
    nodeStatus.textContent=nodeRows.length?`Showing pricing nodes ${nodeOffset+1}–${nodeOffset+nodeRows.length} of ${response.nodesPage.total}.`:'No pricing nodes match this market and search.';
   }catch(error){
    if(request!==nodeRequest)return;
    nodeRows=[];nodeOffset=0;nodeHasMore=false;drawNodeChoices();nodeStatus.textContent=errMsg(error);
   }finally{
    if(request===nodeRequest){nodeLoading=false;syncNodeControls();}
   }
  };
  nodeFind.onclick=()=>{if(!h.isDisabled())void loadNodes(0);};
  nodePrev.onclick=()=>{if(!h.isDisabled())void loadNodes(Math.max(0,nodeOffset-200));};
  nodeNext.onclick=()=>{if(!h.isDisabled())void loadNodes(nodeOffset+200);};
  nodeSearch.onkeydown=event=>{if(event.key==='Enter'){event.preventDefault();nodeFind.click();}};

  const syncMarketOptions=()=>{
   const mkt=topology.markets.find(m=>m.code===isoSel.value);
   const isSpp=mkt?.lmpStructure==='single_spp';
   const prevKind=kindSel.value;
   const allowedKinds=['virtual_supply','virtual_demand',...(isSpp?['dam_ptp_obligation']:isoSel.value==='pjm'?['up_to_congestion']:[])];
   kindSel.replaceChildren(...allowedKinds.map(k=>new Option(isoVirtualKindLabel(k),k)));
   if(allowedKinds.includes(prevKind))kindSel.value=prevKind;

   selectedNodes.clear();nodeRows=[];nodeSearch.value='';nodeOffset=0;nodeHasMore=false;drawNodeChoices();

   const isoAccts=accts.accounts.filter(a=>a.isoMarketCode===isoSel.value);
   acctSel.replaceChildren(...isoAccts.map(a=>new Option(`${a.externalAccountId} · ${a.displayName}`,a.id)));
   syncKindOptions();
   void loadNodes(0);
  };

  const syncKindOptions=()=>{
   const k=kindSel.value;
   const isPath=k==='up_to_congestion'||k==='dam_ptp_obligation';
   if(!isPath){sinkSel.value='';selectedNodes.delete(sinkSel);}
   syncNodeControls();
   const policies=k==='up_to_congestion'
    ?['pjm_utc_congestion_only_v1','pjm_utc_congestion_plus_loss_v1']
    :k==='dam_ptp_obligation'
     ?['ercot_dam_ptp_spp_v1']
     :['energy_da_rt_spread_v1'];
   settleSel.replaceChildren(...policies.map(p=>new Option(isoVirtualSettlementLabel(p),p)));
   syncCurveControls();
  };

  isoSel.onchange=syncMarketOptions;
  kindSel.onchange=syncKindOptions;
  settleSel.onchange=syncCurveControls;
  valSel.onchange=syncCurveControls;
  syncMarketOptions();

  const loadHoursBtn=el('button','Load operating-day hours','secondary');
  loadHoursBtn.type='button';loadHoursBtn.id='iso-virtual-load-hours';
  loadHoursBtn.onclick=()=>{
   if(h.isDisabled())return;
   if(!opDateIn.value){h.setMessage('Choose an operating date first.');return;}
   void (async()=>{
    h.setBusy(true);h.setMessage('');
    try{
     const q=new URLSearchParams({
      iso:isoSel.value,
      operatingDate:opDateIn.value,
      isoReferenceCatalogId:topology.referenceCatalogId,
      isoReferenceRevisionId:topology.referenceRevisionId,
     });
     const sid=h.snapshotId();if(sid)q.set('snapshotId',sid);
     operatingHours=await h.api<IsoVirtualOperatingHoursResponse>(`iso/virtuals/operating-hours?${q.toString()}`);
     h.setMessage(`Loaded ${operatingHours.hourCount} native operating hours for ${operatingHours.operatingDate} (${isoVirtualRtSourceLabel(operatingHours.expectedRtSourcePolicy)}).`);
     h.redraw();
    }catch(e){h.setMessage(errMsg(e));}
    finally{h.setBusy(false);}
   })();
  };

  const fields=el('div',undefined,'exchange-intake-fields');
  fields.append(
   wrap('ISO market',isoSel),
   wrap('Operating date',opDateIn),
   wrap('Virtual product',kindSel),
   wrap('Settlement policy',settleSel),
   wrap('Valuation policy',valSel),
   wrap('Search pricing nodes in this ISO market',nodeSearch),
   nodeActions,
   nodeStatus,
   wrap('Source pricing node',srcSel),
   wrap('Sink pricing node (path only)',sinkSel),
   wrap('ISO participant account',acctSel),
   wrap('Book',bookSel),
   wrap('Legal entity',leSel),
   wrap('Counterparty',cpSel),
   wrap('Trade date',tradeDateIn),
   payLbl,
   wrap('Cleared MW (all loaded hours)',mwIn),
   wrap('Cleared DA price (all loaded hours)',daPriceIn),
  );

  const info=el('p',operatingHours
   ?`Loaded ${operatingHours.hourCount} native hours for ${operatingHours.operatingDate} (${marketName(topology.markets,operatingHours.isoMarketCode)} · ${isoVirtualRtSourceLabel(operatingHours.expectedRtSourcePolicy)}).`
   :'Load operating-day hours from the backend before booking so DST 23h/24h/25h slot boundaries are verified by the market clock.','field-help');

  const bookBtn=el('button','Book virtual strip','primary');bookBtn.type='submit';bookBtn.id='iso-virtual-book-submit';
  const actBox=el('div',undefined,'exchange-intake-action-box');actBox.append(loadHoursBtn,bookBtn);
  form.append(fields,curveFields.element,info,actBox);

  form.onsubmit=async ev=>{
   ev.preventDefault();if(h.isDisabled())return;
   if(!operatingHours||operatingHours.isoMarketCode!==isoSel.value||operatingHours.operatingDate!==opDateIn.value){
    h.setMessage('Load the native operating-day hours for the selected ISO market and operating date before booking.');
    return;
   }
   const mwText=mwIn.value.trim();
   const daText=daPriceIn.value.trim();
   if(!mwText||!daText){h.setMessage('Enter explicit cleared MW and cleared DA price values.');return;}
   if(!tradeDateIn.value){h.setMessage('Enter an explicit trade date.');return;}
   if(nodeLoading||!srcSel.value){h.setMessage('Choose a source pricing node after its market choices finish loading.');return;}
   if(!catalogMeta?.definitionRevisionId){h.setMessage('No sealed market-data definition revision is available.');return;}

   h.setBusy(true);h.setMessage('');
   try{
    const payUtc=await payControl.instant();
    const [leId,leRev]=leSel.value.split('|');
    const [cpId,cpRev]=cpSel.value.split('|');
    const isPath=kindSel.value==='up_to_congestion'||kindSel.value==='dam_ptp_obligation';
    const curves=curveFields.read();

    const bodyPayload={
     snapshotId:h.snapshotId()||null,
     bookId:bookSel.value,
     definitionRevisionId:catalogMeta.definitionRevisionId,
     isoReferenceCatalogId:topology.referenceCatalogId,
     isoReferenceRevisionId:topology.referenceRevisionId,
     isoMarketCode:isoSel.value,
     isoAccountId:acctSel.value,
     operatingDate:operatingHours.operatingDate,
     virtualKind:kindSel.value,
     sourceNodeId:srcSel.value,
     sinkNodeId:isPath?sinkSel.value:null,
     settlementPolicy:settleSel.value,
     rtSourcePolicy:operatingHours.expectedRtSourcePolicy,
     valuationPolicy:valSel.value,
     paymentAtUtc:payUtc,
     tradeDate:tradeDateIn.value,
     legalEntityId:leId,
     legalEntityRevision:Number(leRev),
     counterpartyId:cpId,
     counterpartyRevision:Number(cpRev),
     curves,
     slots:operatingHours.hours.map(slot=>({
      hourStartUtc:slot.hourStartUtc,
      hourEndUtc:slot.hourEndUtc,
      hourBeginning:slot.hourBeginning,
      dstOccurrence:slot.dstOccurrence,
      clearedMw:mwText,
      clearedDaPrice:daText,
     })),
    };
    const requestId=pendingBook.forPayload(bodyPayload);
    const res=await h.api<{tradeId:string;tradeReference:string;slotCount:number;instrumentReused:boolean}>('iso/virtuals/book',{requestId,...bodyPayload});
    pendingBook.clear();
    selectedTradeId=res.tradeId;
    await h.reload();
    h.setMessage(`Booked ${res.tradeReference} (${res.slotCount} operating hours${res.instrumentReused?' · economic instrument reused':''}).`);
   }catch(e){h.setMessage(errMsg(e));}
   finally{h.setBusy(false);}
  };
  body.append(form);
 }

 function renderVirtualIntakeTab(body:HTMLElement,topology:IsoTopologyResponse){
  if(accessError){
   body.append(el('p',accessError,'exchange-intake-empty'));
   return;
  }
  if(!accountsData){
   body.append(el('p','Loading ISO virtual award intake…','exchange-intake-empty'));
   return;
  }
  // 1. Staged batches & grouped operating-day strips tables
  const stagedStrips=batches?.strips??[];
  if(!accountsData.capabilities.canReadTrades){
   body.append(el('p','Trade-read access is required to inspect staged virtual award batches; you may still stage daily cleared award files below.','exchange-intake-empty'));
  }else if(stagedStrips.length){
   h.drawTable(
    'virtual-award-strips',body,`Staged daily cleared virtual strips (${stagedStrips.length})`,
    ['Operating date','ISO market','Account','Product','Node / path','Hours','Cleared MWh','Settlement policy','Booking status'],
    ['opDate','iso','acct','kind','path','hours','mwh','settle','status'],
    ()=>stagedStrips.map(s=>[
     s.operatingDate,
     marketName(topology.markets,s.isoMarketCode),
     s.externalAccountId,
     isoVirtualKindLabel(s.virtualKind),
     formatVirtualPath(s.sourceNodeCode,s.sinkNodeCode),
     String(s.slotCount),
     s.totalClearedMwh,
     isoVirtualSettlementLabel(s.settlementPolicy),
     s.bookedTradeReference?`Booked · ${s.bookedTradeReference}`:'Staged (unbooked)',
    ]),
    stagedStrips.map(s=>`${s.batchId}|${s.stripKey}`),
    [5,6],
   );
  }else{
   body.append(el('p','No daily cleared virtual award strips have been staged yet.','exchange-intake-empty'));
  }

  // 2. Bulk book unbooked strips form (filtered to selected mapping's ISO account, P3-1)
  const unbooked=stagedStrips.filter(s=>!s.bookedTradeId);
  if(topology.working&&accountsData?.capabilities.canBookAwards&&unbooked.length&&accountsData.mappings.length){
   const bForm=el('form',undefined,'exchange-intake-form');bForm.noValidate=true;bForm.dataset.virtualBulkBook='true';
   bForm.append(el('h4','Book staged virtual strips into official trades'));
   const mapSel=el('select');mapSel.id='iso-virtual-intake-mapping';
   for(const m of accountsData.mappings)
    mapSel.append(new Option(`${m.externalAccountId} (${marketName(topology.markets,m.isoMarketCode)}) → ${m.bookName} / ${m.counterpartyName}`,m.id));
   const tdIn=el('input');tdIn.id='iso-virtual-intake-trade-date';tdIn.type='date';tdIn.required=true;
   const payIn=el('input');payIn.id='iso-virtual-intake-payment-at';
   const payLbl=el('label','Settlement payment time');payLbl.append(payIn);
   const payControl=zonedField(payIn,h.zone,h.api,{allowNow:true});

   const checkList=el('div',undefined,'exchange-intake-checklist');
   const stripCurveFields=new Map<string,ReturnType<typeof createVirtualCurveFields>>();
   const matchingUnbooked=()=>{
    const activeMap=accountsData!.mappings.find(m=>m.id===mapSel.value);
    return activeMap?unbooked.filter(s=>s.isoAccountId===activeMap.isoAccountId):[];
   };
   const renderChecklist=()=>{
    checkList.replaceChildren();
    stripCurveFields.clear();
    const list=matchingUnbooked();
    if(!list.length){
     checkList.append(el('p','No unbooked staged strips match the selected ISO participant account mapping.','field-help'));
     return;
    }
    for(const s of list){
     const key=`${s.batchId}|${s.stripKey}`;
     const cb=el('input');cb.type='checkbox';cb.checked=selectedStripKeys.has(key);
     cb.dataset.stripKey=s.stripKey;
     const pricing=el('div');pricing.hidden=true;
     const showPricing=()=>{
      if(cb.checked&&!stripCurveFields.has(key)){
       let values=stripCurveValues.get(key);
       if(!values){values={};stripCurveValues.set(key,values);}
       const curveFields=createVirtualCurveFields(catalogMeta,`iso-virtual-strip-${stripCurveFields.size}`,values);
       curveFields.setPolicy(s.virtualKind,s.valuationPolicy,s.settlementPolicy);
       stripCurveFields.set(key,curveFields);pricing.dataset.virtualStripCurves=s.stripKey;
       pricing.append(el('p',`${isoVirtualValuationLabel(s.valuationPolicy)} · ${isoVirtualSettlementLabel(s.settlementPolicy)}`,'field-help'),curveFields.element);
      }
      pricing.hidden=!cb.checked;
     };
     cb.onchange=()=>{if(cb.checked)selectedStripKeys.add(key);else selectedStripKeys.delete(key);showPricing();};
     showPricing();
     const lbl=el('label',`${s.operatingDate} · ${s.externalAccountId} · ${isoVirtualKindLabel(s.virtualKind)} · ${formatVirtualPath(s.sourceNodeCode,s.sinkNodeCode)} (${s.slotCount}h, ${s.totalClearedMwh} MWh)`);
     lbl.prepend(cb);
     checkList.append(lbl,pricing);
    }
   };
   mapSel.onchange=()=>{selectedStripKeys.clear();renderChecklist();};
   renderChecklist();

   const bf=el('div',undefined,'exchange-intake-fields');
   bf.append(wrap('Account-to-book mapping',mapSel),wrap('Trade date',tdIn),payLbl);
   const bBtn=el('button','Book selected virtual strips','primary');bBtn.type='submit';bBtn.id='iso-virtual-intake-book-btn';
   const bAct=el('div',undefined,'exchange-intake-action-box');bAct.append(bBtn);
   bForm.append(bf,checkList,bAct);

   bForm.onsubmit=async ev=>{
    ev.preventDefault();if(h.isDisabled())return;
    const chosen=matchingUnbooked().filter(s=>selectedStripKeys.has(`${s.batchId}|${s.stripKey}`));
    if(!chosen.length){h.setMessage('Select at least one staged virtual strip to book.');return;}
    if(!tdIn.value){h.setMessage('Enter an explicit trade date.');return;}
    if(!catalogMeta?.definitionRevisionId){h.setMessage('No sealed market-data definition revision is available.');return;}
    h.setBusy(true);h.setMessage('');
    try{
     const payUtc=await payControl.instant();
     const payload={
      snapshotId:h.snapshotId()||null,
      definitionRevisionId:catalogMeta.definitionRevisionId,
      tradeDate:tdIn.value,
      paymentAtUtc:payUtc,
      strips:chosen.map(s=>({batchId:s.batchId,stripKey:s.stripKey,accountMappingId:mapSel.value,curves:stripCurveFields.get(`${s.batchId}|${s.stripKey}`)!.read()})),
     };
     const requestId=pendingBulkBook.forPayload(payload);
     const res=await h.api<{bookedCount:number}>('iso/virtuals/awards/book',{requestId,...payload});
     pendingBulkBook.clear();
     for(const s of chosen)stripCurveValues.delete(`${s.batchId}|${s.stripKey}`);
     selectedStripKeys.clear();
     await h.reload();
     h.setMessage(`Booked ${res.bookedCount} staged virtual strip${res.bookedCount===1?'':'s'} atomically.`);
    }catch(e){h.setMessage(errMsg(e));}
    finally{h.setBusy(false);}
   };
   body.append(bForm);
  }

  // 3. Stage CSV / JSON daily cleared virtual award file form
  if(topology.working&&accountsData?.capabilities.canStageAwards&&topology.markets.length){
   const iForm=el('form',undefined,'exchange-intake-form');iForm.noValidate=true;iForm.dataset.virtualIntakeForm='true';
   iForm.append(el('h4','Stage daily cleared virtual awards (CSV or JSON, up to 1 MB / 10,000 rows)'));
   const isoSel=el('select');isoSel.id='iso-virtual-import-market';
   for(const m of topology.markets)isoSel.append(new Option(m.name,m.code));
   const fmtSel=el('select');fmtSel.id='iso-virtual-import-format';
   fmtSel.append(new Option('CSV','csv'),new Option('JSON','json'));
   const provSel=el('select');provSel.id='iso-virtual-import-provenance';
   for(const p of ['OperatorRetainedFile','OfficialIsoApi','SyntheticFixture'])
    provSel.append(new Option(isoProvenanceLabel(p),p));
   const fileIn=el('input');fileIn.type='file';fileIn.accept='.csv,.json,text/csv,application/json';
   const txt=el('textarea');txt.id='iso-virtual-import-content';txt.rows=5;
   txt.placeholder='Paste CSV or JSON daily cleared DA virtual awards, or select a local file above.';
   fileIn.onchange=async()=>{
    const f=fileIn.files?.[0];
    if(!f)return;
    if(f.size>MAX_ISO_UPLOAD_BYTES){
     fileIn.value='';
     h.setMessage('Selected file exceeds the 1 MB (1,048,576 byte) upload limit.');
     return;
    }
    txt.value=await f.text();
   };
   const fields=el('div',undefined,'exchange-intake-fields');
   fields.append(wrap('ISO market',isoSel),wrap('Format',fmtSel),wrap('Provenance',provSel),wrap('Upload file',fileIn));
   const btn=el('button','Stage daily virtual awards','primary');btn.type='submit';btn.id='iso-virtual-import-submit';
   const act=el('div',undefined,'exchange-intake-action-box');act.append(btn);
   iForm.append(fields,wrap('File contents',txt),act);
   iForm.onsubmit=async ev=>{
    ev.preventDefault();if(h.isDisabled())return;
    h.setBusy(true);h.setMessage('');
    try{
     const payload={
      isoReferenceCatalogId:topology.referenceCatalogId,
      isoReferenceRevisionId:topology.referenceRevisionId,
      isoMarketCode:isoSel.value,
      provenanceKind:provSel.value,
      fileFormat:fmtSel.value,
      fileContent:txt.value,
     };
     const requestId=pendingImport.forPayload(payload);
     const res=await h.api<{insertedRows:number;duplicateRows:number;insertedStrips:number}>('iso/virtuals/awards/import',{requestId,...payload});
     pendingImport.clear();
     await h.reload();
     h.setMessage(`Staged ${res.insertedRows} award rows across ${res.insertedStrips} strips (${res.duplicateRows} unchanged).`);
    }catch(e){h.setMessage(errMsg(e));}
    finally{h.setBusy(false);}
   };
   body.append(iForm);
  }
 }

 return {
  load,
  renderVirtualsTab,
  renderVirtualIntakeTab,
  reset(){
   trades=[];selectedTradeId=null;tradeDetail=null;batches=null;accountsData=null;catalogMeta=null;accessError=null;
   operatingHours=null;selectedStripKeys.clear();stripCurveValues.clear();
   pendingBook.clear();pendingImport.clear();pendingBulkBook.clear();pendingDetermination.clear();
  },
 };
}

export async function readIsoVirtualView(
 api:Api,
 snapshotId:string|null,
 h:Holding,
 host:{zone:()=>string;recorded?:()=>void;working:boolean;canAmend?:boolean}
):Promise<DetailRead>{
 const q=snapshotId?`?snapshotId=${encodeURIComponent(snapshotId)}`:'';
 const detail=await api<IsoVirtualTradeDetail>(`iso/virtuals/trades/${encodeURIComponent(h.tradeId)}${q}`);
 const inst=detail.instrument;
 const head=detail.head;
 const ccy=str(inst,'currency')||h.currency;
 const pendingDet=createPendingRequest();

 return {
  amend:{allowed:false,reason:'Cleared ISO virtual and UTC strips are immutable per operating day; record DART settlement determinations below.'},
  view:zone=>{
   const terms:TermSection[]=[
    {
     title:'ISO virtual / UTC strip',
     rows:[
      ['Trade',h.tradeReference],
      ['Instrument',h.instrumentReference],
      ['Book',h.book],
      ['ISO market',str(inst,'iso_market_name')||str(inst,'iso_market_code')],
      ['Product',isoVirtualKindLabel(str(inst,'virtual_kind'))],
      ['Operating date',str(inst,'operating_date')],
      ['Node / path',formatVirtualPath(str(inst,'source_node_code'),str(inst,'sink_node_code')||null)],
      ['Operating-day hours',`${str(inst,'slot_count')} hours`],
      ['Total cleared energy',`${h.quantity??str(inst,'total_cleared_mwh')} ${h.unit||'MWh'}`],
      ['ISO account',`${detail.account.external_account_id} · ${detail.account.display_name}`],
      ['Payment time',displayExactInstant(str(inst,'payment_at'),zone)],
     ],
    },
    {
     title:'Settlement & DART P&L',
     rows:[
      ['Settlement policy',isoVirtualSettlementLabel(str(inst,'settlement_policy'))],
      ['RT source policy',isoVirtualRtSourceLabel(str(inst,'rt_source_policy'))],
      ['Valuation policy',isoVirtualValuationLabel(str(inst,'valuation_policy'))],
      ...(detail.valuation?[
       ['DA cleared cash',`${detail.valuation.daClearedCash} ${ccy}`] as [string,string],
       ['RT floating value',`${detail.valuation.rtFloatingValue} ${ccy}`] as [string,string],
       ['Realized DART P&L',`${detail.valuation.realizedDartPnl} ${ccy}`] as [string,string],
       ['Unrealized DART P&L',`${detail.valuation.unrealizedDartPnl} ${ccy}`] as [string,string],
       ['Net DART P&L',`${detail.valuation.netDartPnl} ${ccy}`] as [string,string],
       ['Hours settled',`${detail.valuation.settledHours} settled / ${detail.valuation.unsettledHours} unsettled (${detail.valuation.totalHours} total)`] as [string,string],
      ]:detail.valuationError?[['Valuation status',publicText(detail.valuationError)] as [string,string]]:[]),
     ],
    },
   ];

   const history:TermSection[]=[
    {
     title:`Revision ${h.revision}`,
     rows:[
      ['Booked',displayExactInstant(h.executedAt,zone)],
      ['Trade date',h.booking.tradeDate??'—'],
      ['Legal entity',h.booking.legalEntity??'—'],
      ['Counterparty',h.booking.counterparty??'—'],
      ['Recorded determinations',String(detail.determinations.length)],
     ],
    },
   ];

   return {
    termsLabel:'Virtual / UTC',
    terms,
    history,
    termsContent:(box:HTMLElement)=>{
     const wrapBox=el('section',undefined,'ftr-detail-extra');
     wrapBox.dataset.ownControls='';
     const status=el('p',undefined,'side-panel-status');status.setAttribute('role','status');
     wrapBox.append(status);

     if(host.working&&host.canAmend&&detail.valuation){
      const btn=el('button','Record DART determination','primary');btn.type='button';
      btn.dataset.action='blotter-record-virtual-determination';
      btn.onclick=async()=>{
       btn.disabled=true;status.textContent='';
       try{
        const payload={snapshotId:snapshotId||null,tradeId:h.tradeId};
        const requestId=pendingDet.forPayload(payload);
        const res=await api<{created:boolean}>('iso/virtuals/determinations/record',{requestId,...payload});
        pendingDet.clear();
        status.textContent=res.created?'DART settlement determination recorded.':'Identical DART determination already recorded.';
        host.recorded?.();
       }catch(e){status.textContent=errMsg(e);}
       finally{btn.disabled=false;}
      };
      wrapBox.append(btn);
     }

     wrapBox.append(el('h4',`Operating-day hourly matrix (${detail.hours.length} hours)`));
     const hourHost=el('div');wrapBox.append(hourHost);
     const rows=detail.hours.map(r=>[
      formatVirtualHourLabel(r.hourBeginning,r.dstOccurrence),
      displayExactInstant(r.hourStartUtc,zone),
      r.clearedMw,
      formatCurrencyAmount(r.clearedDaPrice,ccy),
      formatCurrencyAmount(r.rtPrice,ccy),
      isoVirtualRtPriceSourceLabel(r.rtPriceSource),
      formatCurrencyAmount(r.dartPnl,ccy),
      r.isSettled?'Settled':'Open',
     ]);
     renderRegularTable(
      hourHost,
      'iso-virtual-hours',
      `${h.tradeId}:${h.bindingId}:${zone}`,
      ['Hour','Start','MW','DA price','RT / mark','Source','DART P&L','Status'],
      rows,
      [2,3,4,6],
      ()=>false,
     );

     wrapBox.append(auditDetails('Audit & technical details',[
      ['Trade ID',h.tradeId],
      ['Binding ID',h.bindingId],
      ['Instrument ID',h.instrumentId??str(head,'instrument_id')],
      ['Definition revision ID',h.definitionRevisionId],
      ['Quantity scale',str(head,'quantity_scale')],
      ...detail.members.map(m=>[`Side slot ${m.slot} (${isoVirtualSideRoleLabel(m.role)}, coeff ${m.coefficient})`,m.side_id] as [string,string]),
      ...detail.determinations.map((d,i)=>[`Determination #${i+1} (${displayExactInstant(d.determined_at,zone)})`,d.input_sha256] as [string,string]),
     ]));
     box.append(wrapBox);
     return ()=>{wrapBox.remove();};
    },
   };
  },
 };
}
