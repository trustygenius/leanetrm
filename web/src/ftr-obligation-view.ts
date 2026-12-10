import type {Holding} from './desk-model.js';
import {
 auditDetails,
 isoAccountRoleLabel,
 isoErcotSpTypeLabel,
 isoFtrAcquisitionKindLabel,
 isoFtrBillingPolicyLabel,
 isoFtrEntitlementBasisLabel,
 isoFtrOptionSettlementLabel,
 isoFtrOptionValuationLabel,
 isoFtrValuationPolicyLabel,
 isoFtrVolatilityModeLabel,
 isoPriceUnitBasisLabel,
 isoRightTypeLabel,
} from './display-labels.js';
import {trackEdits} from './edit-tracking.js';
import {displayExactInstant,displayName,publicText} from './market-view.js';
import {PendingCommand,actorTransport,restoreTradeRequest,type RequestCommand} from './pending-command.js';
import type {DetailRead,TermSection} from './position-panel.js';
import type {ProductEditor} from './product-tickets.js';
import {renderRegularTable} from './regular-table.js';
import {zonedField} from './user-time.js';
import {refreshUserTimes} from './user-time-display.js';
import {readIsoVirtualView} from './iso-virtuals-view.js';

type Api=<T>(path:string,body?:unknown,signal?:AbortSignal)=>Promise<T>;

interface IsoMarketItem{code:string;name:string;currencyCode:string;congestionPayoffSign:number;ftrBillingStyle:string;ftrSupportsOptions?:boolean;}
interface IsoTouClassItem{id:string;isoMarketCode:string;touClassCode:string;displayName:string;}
interface IsoNodeItem{id:string;isoMarketCode:string;nodeCode:string;displayName:string;nodeKind:string;settlementPointType?:string|null;}
interface IsoAuctionItem{id:string;isoMarketCode:string;auctionCode:string;roundNumber:number;deliveryFrom:string;deliveryTo:string;status:string;}
interface IsoAccountItem{id:string;isoMarketCode:string;externalAccountId:string;displayName:string;accountRole:string;}
interface BookItem{id:string;name:string;portfolio:string;}
interface PartyItem{id:string;revision:number;code:string;name:string;}
interface CurveItem{curveCode:string;contracts:{contractId:string;deliveryFrom:string;deliveryTo:string;}[];}
interface PrimaryEntitlementTradeItem{
 tradeId:string;
 tradeReference:string;
 isoMarketCode:string;
 sourceNodeCode:string;
 sinkNodeCode:string;
 touClassCode:string;
 touClassDisplayName?:string;
 deliveryFrom:string;
 deliveryTo:string;
 mwQuantity:string;
}
interface FtrCatalog{
 definitionRevisionId:string|null;
 referenceCatalogId:string;
 referenceRevisionId:string;
 isoMarkets:IsoMarketItem[];
 touClasses:IsoTouClassItem[];
 nodes:IsoNodeItem[];
 auctions:IsoAuctionItem[];
 accounts:IsoAccountItem[];
 books:BookItem[];
 legalEntities:PartyItem[];
 counterparties:PartyItem[];
 primaryEntitlementTrades?:PrimaryEntitlementTradeItem[];
 curves:CurveItem[];
}

interface FtrPaymentRecord{
 id:string;
 installment_ordinal:number;
 payment_reference:string;
 determined_at:string;
 paid_at:string;
 known_at:string|null;
 amount_numerator:string;
 amount_denominator:string;
 amountFormatted?:string;
 currency_code:string;
}

interface FtrTradeDetailResponse{
 head:Record<string,unknown>;
 book:{id:string;name:string;portfolio:string};
 instrument:Record<string,unknown>;
 members:{slot:number;side_id:string;side_kind:string;role:string;coefficient:string}[];
 account:{id:string;external_account_id:string;display_name:string;account_role:string};
 payments:FtrPaymentRecord[];
 valuation:{
  targetAllocationPv:string;
  acquisitionCostPv:string;
  netPresentValue:string;
  settledHours:number;
  unsettledHours:number;
  totalHours:number;
 }|null;
 valuationError:string|null;
}

interface FtrOptionTradeDetailResponse{
 head:Record<string,unknown>;
 book:{id:string;name:string;portfolio:string};
 instrument:Record<string,unknown>;
 members:{slot:number;side_id:string;side_kind:string;role:string;coefficient:string}[];
 account:{id:string;external_account_id:string;display_name:string;account_role:string};
 valuation:{
  targetAllocationPv:string;
  acquisitionCostPv:string;
  netPresentValue:string;
  deratingAdjustment:string;
  settledHours:number;
  unsettledHours:number;
  totalHours:number;
 }|null;
 valuationError:string|null;
}

interface IsoArrConversionItem{
 id:string;
 convertedMw:string;
 linkedFtrTradeId:string;
 linkedFtrBindingId:string;
 linkedFtrTradeReference:string;
 convertedAtUtc:string;
 memo:string|null;
}

interface IsoArrAllocationItem{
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
 conversions:IsoArrConversionItem[];
}

function el<K extends keyof HTMLElementTagNameMap>(tag:K,className?:string,text?:string){
 const node=document.createElement(tag);
 if(className)node.className=className;
 if(text!==undefined)node.textContent=publicText(text);
 return node;
}

function wrap(label:string,control:HTMLElement){
 const l=el('label',undefined,label);
 l.append(control);
 return l;
}

const str=(obj:Record<string,unknown>,key:string):string=>{
 const v=obj[key];
 return v===null||v===undefined?'':String(v);
};

const definiteFtrRefusal=(code:string|undefined)=>
 !!code&&!code.endsWith('_outcome_unknown')&&(code.startsWith('iso_ftr_')||code.startsWith('iso_arr_')||code.startsWith('iso_')||code.startsWith('ercot_')||['access_denied','bachelier_inputs','historical_read_only','numeric_format','request_format','trade_limit_reached'].includes(code));

export function setupFtrObligationTicket(o:{
 api:Api;
 source:()=>{snapshotId:string};
 historical:()=>boolean;
 actor:()=>string;
 zone:()=>string;
 onBooked:(tradeId:string)=>Promise<void>;
}):ProductEditor{
 const root=document.getElementById('ftr-obligation-page')!;
 root.classList.add('option-ticket','structured-entry');
 root.dataset.ownControls='';

 const status=el('p','side-panel-status');status.setAttribute('role','status');
 const form=el('form');form.noValidate=true;
 const fields=el('fieldset','option-fields');
 const edits=trackEdits(form);

 // 1. Acquisition & ISO Market
 const sAcq=el('section');sAcq.append(el('h3',undefined,'ISO market & path'));
 const isoSel=el('select');isoSel.id='ftr-iso-market';

 const rightKind=el('select');rightKind.id='ftr-right-kind';
 const optObl=new Option(isoRightTypeLabel('obligation'),'obligation');
 const optOpt=new Option(isoRightTypeLabel('option'),'option');
 rightKind.append(optObl,optOpt);
 const capNote=el('p','field-help');capNote.id='ftr-option-capability-note';

 const acqKind=el('select');
 acqKind.id='ftr-acquisition-kind';
 const syncAcquisitionKinds=()=>{
  const prev=acqKind.value;
  const opts=rightKind.value==='option'
   ?['primary_auction','secondary_transfer']
   :['primary_auction','arr_self_schedule_zero_cost','secondary_transfer'];
  acqKind.replaceChildren(...opts.map(k=>new Option(isoFtrAcquisitionKindLabel(k),k)));
  if(opts.includes(prev))acqKind.value=prev;
 };
 syncAcquisitionKinds();

 const settleBasis=el('select');
 settleBasis.id='ftr-settlement-basis';
 const syncSettleBasis=()=>{
  const prev=settleBasis.value;
  const bases=rightKind.value==='option'
   ?['gross_target_allocation_v1']
   :['gross_target_allocation_v1','iso_funded_passthrough_v1'];
  settleBasis.replaceChildren(new Option('Choose…',''),...bases.map(b=>new Option(isoFtrEntitlementBasisLabel(b),b)));
  if(bases.includes(prev))settleBasis.value=prev;
 };
 syncSettleBasis();
 const settleBasisWrap=wrap('Secondary entitlement settlement basis',settleBasis);

 const pinnedTrade=el('select');pinnedTrade.id='ftr-pinned-trade';
 const pinnedTradeWrap=wrap('Pinned primary FTR entitlement',pinnedTrade);

 const touSel=el('select');touSel.id='ftr-tou-class';
 const srcSel=el('select');srcSel.id='ftr-source-node';
 const sinkSel=el('select');sinkSel.id='ftr-sink-node';
 const aucSel=el('select');aucSel.id='ftr-auction';
 const extAward=el('input');extAward.id='ftr-external-award';extAward.placeholder='Optional ISO award reference';

 sAcq.append(
  wrap('ISO market',isoSel),
  wrap('Right kind',rightKind),
  capNote,
  wrap('Acquisition kind',acqKind),
  settleBasisWrap,
  pinnedTradeWrap,
  wrap('TOU class',touSel),
  wrap('Source pricing node',srcSel),
  wrap('Sink pricing node',sinkSel),
  wrap('Auction (optional)',aucSel),
  wrap('External award ID (optional)',extAward),
 );

 // 2. Delivery & Quantity
 const sDel=el('section');sDel.append(el('h3',undefined,'Delivery & quantity'));
 const delFrom=el('input');delFrom.type='date';delFrom.id='ftr-delivery-from';delFrom.required=true;
 const delTo=el('input');delTo.type='date';delTo.id='ftr-delivery-to';delTo.required=true;
 const mwQty=el('input');mwQty.id='ftr-mw-quantity';mwQty.inputMode='decimal';mwQty.required=true;mwQty.placeholder='e.g. 25';
 const tradeDate=el('input');tradeDate.type='date';tradeDate.id='ftr-trade-date';tradeDate.required=true;
 sDel.append(
  wrap('Delivery start',delFrom),
  wrap('Delivery end (exclusive)',delTo),
  wrap('MW quantity',mwQty),
  wrap('Trade date',tradeDate),
 );

 // 3. Valuation & Curves
 const sVal=el('section');sVal.append(el('h3',undefined,'Valuation & curve inputs'));
 const valPolicy=el('select');valPolicy.id='ftr-valuation-policy';
 for(const p of ['nodal_congestion_curve_v1','mark_to_auction_nodal_v1','path_spread_curve_v1'])
  valPolicy.append(new Option(isoFtrValuationPolicyLabel(p),p));
 const valPolicyWrap=wrap('Valuation policy',valPolicy);

 const optSettlePolicy=el('select');optSettlePolicy.id='ftr-option-settlement-policy';
 const optSettleWrap=wrap('Option settlement policy',optSettlePolicy);

 const optValPolicy=el('select');optValPolicy.id='ftr-option-valuation-policy';
 for(const p of ['bachelier_hourly_spread_option_v1','mark_to_auction_option_v1','path_option_mark_v1'])
  optValPolicy.append(new Option(isoFtrOptionValuationLabel(p),p));
 const optValWrap=wrap('Option valuation policy',optValPolicy);

 const volModeSel=el('select');volModeSel.id='ftr-volatility-mode';
 for(const vm of ['nodal_normal_vol_with_correlation_v1','path_normal_spread_vol_v1'])
  volModeSel.append(new Option(isoFtrVolatilityModeLabel(vm),vm));
 const volModeWrap=wrap('Volatility input mode',volModeSel);

 const actualRule=el('select');actualRule.id='ftr-actual-rule';
 const periodBox=el('div','ftr-periods-box');
 const periodHelp=el('p','field-help','Curve-marked positions declare explicit per-period forward curves and payment instants.');
 const periodList=el('div','ftr-period-rows');
 const addPeriodBtn=el('button','secondary','Add valuation period');addPeriodBtn.type='button';addPeriodBtn.id='ftr-add-period';
 periodBox.append(periodHelp,periodList,addPeriodBtn);
 sVal.append(valPolicyWrap,optSettleWrap,optValWrap,volModeWrap,wrap('Actual LMP release rule',actualRule),periodBox);

 // 4. Acquisition Billing
 const sBill=el('section');sBill.append(el('h3',undefined,'Acquisition billing'));
 const billPolicy=el('select');billPolicy.id='ftr-billing-policy';
 const syncBillingOptions=()=>{
  const prev=billPolicy.value;
  const allowSecondary=acqKind.value==='secondary_transfer';
  const opts=allowSecondary
   ?['upfront_auction_invoice_v1','pro_rata_monthly_installment_v1','pro_rata_daily_installment_v1','secondary_bilateral_v1']
   :['upfront_auction_invoice_v1','pro_rata_monthly_installment_v1','pro_rata_daily_installment_v1'];
  billPolicy.replaceChildren(...opts.map(bp=>new Option(isoFtrBillingPolicyLabel(bp),bp)));
  if(opts.includes(prev))billPolicy.value=prev;
 };
 syncBillingOptions();
 const priceBasis=el('select');priceBasis.id='ftr-price-unit-basis';
 for(const pb of ['per_mw_period','per_mw_hour','per_mw_calendar_day'])
  priceBasis.append(new Option(isoPriceUnitBasisLabel(pb),pb));
 const acqPrice=el('input');acqPrice.id='ftr-acquisition-price';acqPrice.inputMode='decimal';acqPrice.required=true;acqPrice.placeholder='e.g. 1250.00';
 const upfrontInput=el('input');upfrontInput.id='ftr-upfront-payment';
 const upfrontWrap=wrap('Upfront payment time',upfrontInput);
 const upfrontCtrl=zonedField(upfrontInput,o.zone,o.api,{allowNow:true});
 const payLag=el('input');payLag.id='ftr-payment-lag';payLag.type='number';payLag.min='0';payLag.max='90';payLag.placeholder='0–90 days';
 const payLagWrap=wrap('Payment lag (calendar days, 0–90)',payLag);
 sBill.append(
  wrap('Billing schedule policy',billPolicy),
  wrap('Acquisition price unit basis',priceBasis),
  wrap('Acquisition price',acqPrice),
  upfrontWrap,
  payLagWrap,
 );

 // 5. Booking & Account
 const sBook=el('section');sBook.append(el('h3',undefined,'Booking & account'));
 const acctSel=el('select');acctSel.id='ftr-iso-account';
 const bookSel=el('select');bookSel.id='ftr-book';
 const leSel=el('select');leSel.id='ftr-legal-entity';
 const cpSel=el('select');cpSel.id='ftr-counterparty';
 const memoIn=el('input');memoIn.id='ftr-memo';memoIn.maxLength=240;memoIn.placeholder='Optional booking note';
 sBook.append(
  wrap('ISO participant account',acctSel),
  wrap('Book',bookSel),
  wrap('Legal entity',leSel),
  wrap('Counterparty',cpSel),
  wrap('Memo',memoIn),
 );

 fields.append(sAcq,sDel,sVal,sBill,sBook);

 const actions=el('div','option-booking');
 const submit=el('button',undefined,'Book ISO FTR/CRR obligation');submit.type='submit';submit.id='ftr-book-submit';
 const retry=el('button','secondary','Retry original booking');retry.type='button';retry.id='ftr-retry';retry.hidden=true;
 const discard=el('button','secondary','Discard after checking');discard.type='button';discard.id='ftr-discard';discard.hidden=true;
 const said=el('p','field-help');said.id='ftr-booking-status';said.setAttribute('role','status');
 actions.append(submit,retry,discard,said);
 form.append(fields,actions);
 root.replaceChildren(status,form);

 interface PeriodRowUi{
  line:HTMLElement;
  from:HTMLInputElement;
  to:HTMLInputElement;
  payCtrl:ReturnType<typeof zonedField>;
  srcCurve:HTMLSelectElement;
  srcContract:HTMLSelectElement;
  sinkCurve:HTMLSelectElement;
  sinkContract:HTMLSelectElement;
  pathCurve:HTMLSelectElement;
  pathContract:HTMLSelectElement;
  pathSpreadVol:HTMLInputElement;
  srcNormalVol:HTMLInputElement;
  sinkNormalVol:HTMLInputElement;
  nodalCorr:HTMLInputElement;
 }

 let catalog:FtrCatalog|undefined;
 let periodRows:PeriodRowUi[]=[];
 let busy=false;
 const pending=new PendingCommand(definiteFtrRefusal);
 const transport=actorTransport<RequestCommand>(()=>'iso-ftr-ticket-request:'+o.actor(),()=>sessionStorage);

 function restorePending(){
  if(pending.command)return;
  const saved=restoreTradeRequest(transport.read());
  if(saved){pending.command=saved;pending.command.uncertain=true;}
 }

 function savePending(){
  transport.write(pending.command);
 }

 function fillContracts(curveSel:HTMLSelectElement,contractSel:HTMLSelectElement){
  const cur=contractSel.value;
  contractSel.replaceChildren(new Option('Choose contract…',''));
  const found=catalog?.curves.find(c=>c.curveCode===curveSel.value);
  for(const ct of found?.contracts??[])
   contractSel.append(new Option(`${ct.deliveryFrom} to ${ct.deliveryTo}`,ct.contractId));
  if(found?.contracts.some(c=>c.contractId===cur))contractSel.value=cur;
 }

 function populateCurveSelect(sel:HTMLSelectElement){
  const cur=sel.value;
  sel.replaceChildren(new Option('Choose curve…',''));
  for(const c of catalog?.curves??[])sel.append(new Option(c.curveCode,c.curveCode));
  if(catalog?.curves.some(c=>c.curveCode===cur))sel.value=cur;
 }

 function addPeriodRow(){
  const line=el('div','storage-ratchet-row');
  const from=el('input');from.type='date';from.value=delFrom.value;
  const to=el('input');to.type='date';to.value=delTo.value;
  const payIn=el('input');
  const payWrap=wrap('Period payment time',payIn);
  const payCtrl=zonedField(payIn,o.zone,o.api,{allowNow:true});

  const srcCurve=el('select');const srcContract=el('select');
  const sinkCurve=el('select');const sinkContract=el('select');
  const pathCurve=el('select');const pathContract=el('select');
  populateCurveSelect(srcCurve);populateCurveSelect(sinkCurve);populateCurveSelect(pathCurve);
  srcCurve.onchange=()=>fillContracts(srcCurve,srcContract);
  sinkCurve.onchange=()=>fillContracts(sinkCurve,sinkContract);
  pathCurve.onchange=()=>fillContracts(pathCurve,pathContract);
  fillContracts(srcCurve,srcContract);fillContracts(sinkCurve,sinkContract);fillContracts(pathCurve,pathContract);

  const srcGroup=el('div');srcGroup.dataset.curveKind='nodal';
  srcGroup.append(wrap('Source curve',srcCurve),wrap('Source contract',srcContract),wrap('Sink curve',sinkCurve),wrap('Sink contract',sinkContract));
  const pathGroup=el('div');pathGroup.dataset.curveKind='path';
  pathGroup.append(wrap('Path spread curve',pathCurve),wrap('Path spread contract',pathContract));

  const pathSpreadVol=el('input');pathSpreadVol.inputMode='decimal';pathSpreadVol.placeholder='e.g. 12.50';pathSpreadVol.dataset.optVol='path';
  const pathVolGroup=el('div');pathVolGroup.dataset.volKind='path';
  pathVolGroup.append(wrap('Path normal spread vol (currency/MWh)',pathSpreadVol));

  const srcNormalVol=el('input');srcNormalVol.inputMode='decimal';srcNormalVol.placeholder='e.g. 10.0';srcNormalVol.dataset.optVol='source';
  const sinkNormalVol=el('input');sinkNormalVol.inputMode='decimal';sinkNormalVol.placeholder='e.g. 15.0';sinkNormalVol.dataset.optVol='sink';
  const nodalCorr=el('input');nodalCorr.inputMode='decimal';nodalCorr.placeholder='-1 to 1 (e.g. 0.4)';nodalCorr.dataset.optVol='corr';
  const nodalVolGroup=el('div');nodalVolGroup.dataset.volKind='nodal';
  nodalVolGroup.append(
   wrap('Source normal vol (currency/MWh)',srcNormalVol),
   wrap('Sink normal vol (currency/MWh)',sinkNormalVol),
   wrap('Nodal correlation (−1 to +1)',nodalCorr),
  );

  const rm=el('button','secondary','Remove period');rm.type='button';
  rm.onclick=()=>{
   const idx=periodRows.findIndex(r=>r.line===line);
   if(idx>=0)periodRows.splice(idx,1);
   line.remove();edits.mark();syncVisibility();
  };
  line.append(wrap('Period start',from),wrap('Period end',to),payWrap,srcGroup,pathGroup,pathVolGroup,nodalVolGroup,rm);
  periodList.append(line);
  periodRows.push({line,from,to,payCtrl,srcCurve,srcContract,sinkCurve,sinkContract,pathCurve,pathContract,pathSpreadVol,srcNormalVol,sinkNormalVol,nodalCorr});
  syncVisibility();
 }

 addPeriodBtn.onclick=()=>{addPeriodRow();edits.mark();};

 function refillForIso(){
  if(!catalog)return;
  const iso=isoSel.value;
  const market=catalog.isoMarkets.find(m=>m.code===iso);
  const supportsOptions=market?.ftrSupportsOptions===true;
  optOpt.disabled=!supportsOptions;
  if(!supportsOptions&&rightKind.value==='option')rightKind.value='obligation';
  if(!supportsOptions){
   capNote.textContent=market?`${market.name} supports obligation contracts only; option contracts are not available under its sealed ISO contract.`:'';
  }else if(iso==='ercot'){
   capNote.textContent='ERCOT supports Hub/Load Zone CRR options and §7.9.1.2 derated Resource-Node PTP options. Option with Refund is refused.';
  }else{
   capNote.textContent=market?`${market.name} supports both obligation and option transmission rights.`:'';
  }

  const prevSettle=optSettlePolicy.value;
  const settleOpts=iso==='ercot'
   ?['ercot_crr_option_hub_lz_v1','ercot_rn_ptp_option_derated_v1']
   :['standard_da_spread_option_v1'];
  optSettlePolicy.replaceChildren(...settleOpts.map(p=>new Option(isoFtrOptionSettlementLabel(p),p)));
  if(settleOpts.includes(prevSettle))optSettlePolicy.value=prevSettle;

  const setOpts=(sel:HTMLSelectElement,items:[string,string][],blank?:string)=>{
   const prev=sel.value;
   sel.replaceChildren(...(blank?[new Option(blank,'')]:[]),...items.map(([v,l])=>new Option(publicText(l),v)));
   if(items.some(([v])=>v===prev))sel.value=prev;
  };
  setOpts(touSel,catalog.touClasses.filter(t=>t.isoMarketCode===iso).map(t=>[t.id,displayName(t.displayName)]),'Choose TOU class…');
  const nodes=catalog.nodes.filter(n=>n.isoMarketCode===iso).map(n=>{
   const spTag=n.settlementPointType?` · ${isoErcotSpTypeLabel(n.settlementPointType)}`:'';
   return [n.id,`${n.nodeCode} · ${n.displayName}${spTag}`] as [string,string];
  });
  setOpts(srcSel,nodes,'Choose source node…');
  setOpts(sinkSel,nodes,'Choose sink node…');
  setOpts(aucSel,catalog.auctions.filter(a=>a.isoMarketCode===iso).map(a=>[a.id,`${a.auctionCode} · R${a.roundNumber} (${a.deliveryFrom}–${a.deliveryTo})`]),'None');
  setOpts(acctSel,catalog.accounts.filter(a=>a.isoMarketCode===iso).map(a=>[a.id,`${a.externalAccountId} · ${a.displayName} (${isoAccountRoleLabel(a.accountRole)})`]),'Choose ISO account…');
  const primaryTrades=(catalog.primaryEntitlementTrades??[])
   .filter(t=>t.isoMarketCode===iso)
   .map(t=>[t.tradeId,`${t.tradeReference} · ${t.sourceNodeCode} → ${t.sinkNodeCode} (${t.touClassDisplayName??t.touClassCode}, ${t.deliveryFrom} to ${t.deliveryTo}, ${t.mwQuantity} MW)`] as [string,string]);
  setOpts(pinnedTrade,primaryTrades,'Choose primary FTR trade…');
  actualRule.replaceChildren(new Option('Due interval actuals','interval_actual_due_v1'));
  if(iso==='pjm')actualRule.append(new Option('PJM day-ahead normal release replay','pjm_da_normal_release_replay_v1'));
 }

 function syncVisibility(){
  syncAcquisitionKinds();
  syncSettleBasis();
  syncBillingOptions();
  const isOpt=rightKind.value==='option';
  const isSecondary=acqKind.value==='secondary_transfer';
  const isArr=!isOpt&&acqKind.value==='arr_self_schedule_zero_cost';

  settleBasisWrap.hidden=!isSecondary;
  pinnedTradeWrap.hidden=isOpt||!isSecondary||settleBasis.value!=='iso_funded_passthrough_v1';
  if(isArr){acqPrice.value='0';acqPrice.disabled=true;}
  else acqPrice.disabled=false;

  valPolicyWrap.hidden=isOpt;
  optSettleWrap.hidden=!isOpt;
  optValWrap.hidden=!isOpt;
  volModeWrap.hidden=!isOpt||optValPolicy.value!=='bachelier_hourly_spread_option_v1';

  let needsCurves=false;
  let useNodalCurves=false;
  let usePathCurves=false;
  let useNodalVol=false;
  let usePathVol=false;
  if(isOpt){
   if(optValPolicy.value==='bachelier_hourly_spread_option_v1'){
    needsCurves=true;
    useNodalCurves=volModeSel.value==='nodal_normal_vol_with_correlation_v1';
    usePathCurves=volModeSel.value==='path_normal_spread_vol_v1';
    useNodalVol=useNodalCurves;
    usePathVol=usePathCurves;
   }else if(optValPolicy.value==='path_option_mark_v1'){
    needsCurves=true;
    usePathCurves=true;
   }
  }else{
   needsCurves=valPolicy.value==='nodal_congestion_curve_v1'||valPolicy.value==='path_spread_curve_v1';
   useNodalCurves=valPolicy.value==='nodal_congestion_curve_v1';
   usePathCurves=valPolicy.value==='path_spread_curve_v1';
  }

  periodBox.hidden=!needsCurves;
  for(const row of periodRows){
   const n=row.line.querySelector<HTMLElement>('[data-curve-kind="nodal"]');
   const p=row.line.querySelector<HTMLElement>('[data-curve-kind="path"]');
   const pv=row.line.querySelector<HTMLElement>('[data-vol-kind="path"]');
   const nv=row.line.querySelector<HTMLElement>('[data-vol-kind="nodal"]');
   if(n)n.hidden=!useNodalCurves;
   if(p)p.hidden=!usePathCurves;
   if(pv)pv.hidden=!usePathVol;
   if(nv)nv.hidden=!useNodalVol;
  }

  const isUpfront=billPolicy.value==='upfront_auction_invoice_v1'||billPolicy.value==='secondary_bilateral_v1';
  const isMta=isOpt?optValPolicy.value==='mark_to_auction_option_v1':valPolicy.value==='mark_to_auction_nodal_v1';
  const needsLag=!isUpfront||isMta;
  upfrontWrap.hidden=!isUpfront;
  payLagWrap.hidden=!needsLag;
  submit.textContent=isOpt?'Book ISO FTR/CRR option':'Book ISO FTR/CRR obligation';
  sync();
 }

 isoSel.onchange=()=>{refillForIso();syncVisibility();};
 rightKind.onchange=()=>{
  if(rightKind.value==='option'&&optValPolicy.value!=='mark_to_auction_option_v1'&&periodRows.length===0)addPeriodRow();
  syncVisibility();
 };
 acqKind.onchange=syncVisibility;
 settleBasis.onchange=syncVisibility;
 valPolicy.onchange=()=>{
  if((valPolicy.value==='nodal_congestion_curve_v1'||valPolicy.value==='path_spread_curve_v1')&&periodRows.length===0)addPeriodRow();
  syncVisibility();
 };
 optSettlePolicy.onchange=syncVisibility;
 optValPolicy.onchange=()=>{
  if(optValPolicy.value!=='mark_to_auction_option_v1'&&periodRows.length===0)addPeriodRow();
  syncVisibility();
 };
 volModeSel.onchange=syncVisibility;
 billPolicy.onchange=syncVisibility;

 function sync(){
  restorePending();
  const hasPending=!!pending.command;
  const readonly=o.historical();
  fields.disabled=!catalog||busy||hasPending||readonly;
  submit.disabled=!catalog||busy||hasPending||readonly;
  retry.hidden=!hasPending;retry.disabled=busy||readonly;
  discard.hidden=!hasPending;discard.disabled=busy;
  if(readonly)status.textContent='Return to working data to book an ISO FTR/CRR trade.';
  else if(hasPending)status.textContent='Previous booking outcome is unconfirmed. Retry the original request or discard after verifying the Blotter.';
  else if(catalog&&!catalog.accounts.length)status.textContent='Register an ISO participant account under Markets → ISO LMPs & auctions → Award intake before booking.';
  else status.textContent='';
 }

 async function sendCommand(command:RequestCommand){
  const wasUncertain=pending.sending();
  savePending();
  busy=true;said.textContent=command.path.includes('options')?'Booking ISO FTR/CRR option…':'Booking ISO FTR/CRR obligation…';sync();
  try{
   const res=await o.api<{tradeId:string;tradeReference:string;instrumentReused:boolean}>(command.path,{...command.body,requestId:command.operationId});
   pending.clear();savePending();edits.clear();
   said.textContent=`Booked ${res.tradeReference}${res.instrumentReused?' (reused canonical instrument)':''}.`;
   busy=false;sync();
   await o.onBooked(res.tradeId);
  }catch(err){
   const code=(err as {code?:string})?.code;
   pending.failed(code,wasUncertain);savePending();
   said.textContent=err instanceof Error?err.message:String(err);
   busy=false;sync();
  }
 }

 form.onsubmit=async ev=>{
  ev.preventDefault();
  if(!catalog||busy||o.historical())return;
  if(pending.command){said.textContent='Resolve the pending booking request before submitting another.';return;}
  said.textContent='';
  try{
   if(!catalog.definitionRevisionId)
    throw Error('No sealed market-data definition revision is available for this ISO reference revision.');
   if(!isoSel.value||!touSel.value||!srcSel.value||!sinkSel.value||!acctSel.value||!bookSel.value||!leSel.value||!cpSel.value)
    throw Error('Select ISO market, TOU class, source and sink nodes, ISO account, book, legal entity, and counterparty.');
   if(!delFrom.value||!delTo.value||!tradeDate.value||!mwQty.value.trim()||!acqPrice.value.trim())
    throw Error('Complete delivery dates, trade date, MW quantity, and acquisition price.');
   if(!actualRule.value)throw Error('Select an explicit interval actual release rule.');
   const le=catalog.legalEntities.find(x=>x.id===leSel.value);
   const cp=catalog.counterparties.find(x=>x.id===cpSel.value);
   if(!le||!cp)throw Error('Select valid legal entity and counterparty revisions.');

   const isOpt=rightKind.value==='option';
   const isUpfront=billPolicy.value==='upfront_auction_invoice_v1'||billPolicy.value==='secondary_bilateral_v1';
   const isMta=isOpt?optValPolicy.value==='mark_to_auction_option_v1':valPolicy.value==='mark_to_auction_nodal_v1';
   const needsLag=!isUpfront||isMta;
   const upfrontPaymentAtUtc=isUpfront?await upfrontCtrl.instant():null;
   if(needsLag&&!payLag.value.trim())
    throw Error('Enter an explicit settlement payment lag between 0 and 90 calendar days.');
   const paymentLagDays=payLag.value.trim()?Number(payLag.value):null;

   if(isOpt){
    const isBachelier=optValPolicy.value==='bachelier_hourly_spread_option_v1';
    const isPathMark=optValPolicy.value==='path_option_mark_v1';
    const needsCurves=isBachelier||isPathMark;
    let periods:Record<string,unknown>[]|null=null;
    if(needsCurves){
     if(!periodRows.length)throw Error('Add at least one valuation period with explicit forward curves and option inputs.');
     periods=[];
     for(const r of periodRows){
      const payUtc=await r.payCtrl.instant();
      const useNodal=isBachelier&&volModeSel.value==='nodal_normal_vol_with_correlation_v1';
      const usePath=isPathMark||(isBachelier&&volModeSel.value==='path_normal_spread_vol_v1');
      periods.push({
       deliveryFrom:r.from.value,
       deliveryTo:r.to.value,
       paymentAtUtc:payUtc,
       pathCurveCode:usePath?r.pathCurve.value||null:null,
       pathContractId:usePath?r.pathContract.value||null:null,
       sinkCurveCode:useNodal?r.sinkCurve.value||null:null,
       sinkContractId:useNodal?r.sinkContract.value||null:null,
       sourceCurveCode:useNodal?r.srcCurve.value||null:null,
       sourceContractId:useNodal?r.srcContract.value||null:null,
       pathSpreadNormalVol:isBachelier&&usePath?r.pathSpreadVol.value.trim()||null:null,
       sinkNormalVol:isBachelier&&useNodal?r.sinkNormalVol.value.trim()||null:null,
       sourceNormalVol:isBachelier&&useNodal?r.srcNormalVol.value.trim()||null:null,
       nodalCorrelation:isBachelier&&useNodal?r.nodalCorr.value.trim()||null:null,
      });
     }
    }
    const body:Record<string,unknown>={
     snapshotId:o.source().snapshotId||null,
     tradeId:null,
     bookId:bookSel.value,
     definitionRevisionId:catalog.definitionRevisionId,
     isoReferenceCatalogId:catalog.referenceCatalogId,
     isoReferenceRevisionId:catalog.referenceRevisionId,
     isoMarketCode:isoSel.value,
     isoAccountId:acctSel.value,
     sourceNodeId:srcSel.value,
     sinkNodeId:sinkSel.value,
     touClassId:touSel.value,
     deliveryFrom:delFrom.value,
     deliveryTo:delTo.value,
     valuationPolicy:optValPolicy.value,
     optionSettlementPolicy:optSettlePolicy.value,
     volatilityInputMode:isBachelier?volModeSel.value:null,
     actualRuleVersion:actualRule.value,
     billingSchedulePolicy:billPolicy.value,
     priceUnitBasis:priceBasis.value,
     acquisitionPrice:acqPrice.value.trim(),
     mwQuantity:mwQty.value.trim(),
     acquisitionKind:acqKind.value,
     entitlementSettlementBasis:acqKind.value==='secondary_transfer'?settleBasis.value||null:null,
     auctionId:aucSel.value||null,
     externalAwardId:extAward.value.trim()||null,
     tradeDate:tradeDate.value,
     legalEntityId:le.id,
     legalEntityRevision:le.revision,
     counterpartyId:cp.id,
     counterpartyRevision:cp.revision,
     upfrontPaymentAtUtc,
     paymentLagDays,
     periods,
     memo:memoIn.value.trim()||null,
    };
    const cmd=pending.begin('iso/ftr/options/book',body,undefined,'Book ISO FTR/CRR option');
    await sendCommand(cmd);
    return;
   }

   const isCurve=valPolicy.value==='nodal_congestion_curve_v1'||valPolicy.value==='path_spread_curve_v1';
   let periods:Record<string,unknown>[]|null=null;
   if(isCurve){
    if(!periodRows.length)throw Error('Add at least one valuation period with explicit forward curve contracts.');
    periods=[];
    for(const r of periodRows){
     const payUtc=await r.payCtrl.instant();
     periods.push({
      deliveryFrom:r.from.value,
      deliveryTo:r.to.value,
      paymentAtUtc:payUtc,
      sourceCurveCode:valPolicy.value==='nodal_congestion_curve_v1'?r.srcCurve.value||null:null,
      sourceContractId:valPolicy.value==='nodal_congestion_curve_v1'?r.srcContract.value||null:null,
      sinkCurveCode:valPolicy.value==='nodal_congestion_curve_v1'?r.sinkCurve.value||null:null,
      sinkContractId:valPolicy.value==='nodal_congestion_curve_v1'?r.sinkContract.value||null:null,
      pathCurveCode:valPolicy.value==='path_spread_curve_v1'?r.pathCurve.value||null:null,
      pathContractId:valPolicy.value==='path_spread_curve_v1'?r.pathContract.value||null:null,
     });
    }
   }

   const body:Record<string,unknown>={
    snapshotId:o.source().snapshotId||null,
    tradeId:null,
    bookId:bookSel.value,
    definitionRevisionId:catalog.definitionRevisionId,
    isoReferenceCatalogId:catalog.referenceCatalogId,
    isoReferenceRevisionId:catalog.referenceRevisionId,
    isoMarketCode:isoSel.value,
    isoAccountId:acctSel.value,
    sourceNodeId:srcSel.value,
    sinkNodeId:sinkSel.value,
    touClassId:touSel.value,
    deliveryFrom:delFrom.value,
    deliveryTo:delTo.value,
    valuationPolicy:valPolicy.value,
    actualRuleVersion:actualRule.value,
    billingSchedulePolicy:billPolicy.value,
    priceUnitBasis:priceBasis.value,
    acquisitionPrice:acqPrice.value.trim(),
    mwQuantity:mwQty.value.trim(),
    acquisitionKind:acqKind.value,
    entitlementSettlementBasis:acqKind.value==='secondary_transfer'?settleBasis.value||null:null,
    pinnedEntitlementTradeId:acqKind.value==='secondary_transfer'&&settleBasis.value==='iso_funded_passthrough_v1'?pinnedTrade.value||null:null,
    auctionId:aucSel.value||null,
    externalAwardId:extAward.value.trim()||null,
    tradeDate:tradeDate.value,
    legalEntityId:le.id,
    legalEntityRevision:le.revision,
    counterpartyId:cp.id,
    counterpartyRevision:cp.revision,
    upfrontPaymentAtUtc,
    paymentLagDays,
    periods,
    memo:memoIn.value.trim()||null,
   };
   const cmd=pending.begin('iso/ftr/book',body,undefined,'Book ISO FTR/CRR obligation');
   await sendCommand(cmd);
  }catch(err){
   said.textContent=err instanceof Error?err.message:String(err);
  }
 };

 retry.onclick=()=>{if(pending.command&&!busy)void sendCommand(pending.command);};
 discard.onclick=()=>{pending.clear();savePending();said.textContent='Pending booking cleared.';sync();};

 return {
  root,
  async begin(){
   busy=true;status.textContent='Loading ISO FTR/CRR booking catalog…';said.textContent='';sync();
   try{
    const sid=o.source().snapshotId;
    const q=sid?`?snapshotId=${encodeURIComponent(sid)}`:'';
    catalog=await o.api<FtrCatalog>(`iso/ftr/catalog${q}`);
    isoSel.replaceChildren(...catalog.isoMarkets.map(m=>new Option(m.name,m.code)));
    bookSel.replaceChildren(new Option('Choose book…',''),...catalog.books.map(b=>new Option(`${displayName(b.portfolio)} · ${displayName(b.name)}`,b.id)));
    leSel.replaceChildren(new Option('Choose legal entity…',''),...catalog.legalEntities.map(x=>new Option(`${x.name} (${x.code})`,x.id)));
    cpSel.replaceChildren(new Option('Choose counterparty…',''),...catalog.counterparties.map(x=>new Option(`${x.name} (${x.code})`,x.id)));
    rightKind.value='obligation';
    periodRows=[];periodList.replaceChildren();
    refillForIso();
    edits.clear();
   }finally{
    busy=false;syncVisibility();
   }
  },
  async inspect(){
   status.textContent='Inspect booked ISO FTR/CRR obligations, options, and ARRs directly from the Blotter position panel.';
  },
  reset(){
   edits.clear();said.textContent='';status.textContent='';
   rightKind.value='obligation';
   periodRows=[];periodList.replaceChildren();
  },
  unsaved:()=>edits.edited()||!!pending.command,
  pending:()=>!!pending.command,
  sync(){refreshUserTimes(root,o.zone());sync();},
 };
}

async function readIsoFtrOptionView(
 api:Api,
 snapshotId:string|null,
 h:Holding,
):Promise<DetailRead>{
 const q=snapshotId?`?snapshotId=${encodeURIComponent(snapshotId)}`:'';
 const detail=await api<FtrOptionTradeDetailResponse>(`iso/ftr/options/trades/${encodeURIComponent(h.tradeId)}${q}`);
 const inst=detail.instrument;
 const head=detail.head;
 const ccy=str(inst,'currency')||h.currency;
 const touLabel=str(inst,'tou_class_display_name')||str(inst,'tou_class_code');
 const sinkSp=str(inst,'sink_settlement_point_type');
 const volMode=str(inst,'volatility_input_mode');

 return {
  amend:{allowed:false,reason:'ISO FTR/CRR options are immutable per booking revision; record ERCOT §7.9.1.2 billing determinants under Markets → ISO LMPs & auctions.'},
  view:zone=>{
   const terms:TermSection[]=[
    {
     title:'ISO FTR / CRR option',
     rows:[
      ['Trade',h.tradeReference],
      ['Instrument',h.instrumentReference],
      ['Book',h.book],
      ['ISO market',str(inst,'iso_market_name')||str(inst,'iso_market_code')],
      ['Path',`${str(inst,'source_node_code')} → ${str(inst,'sink_node_code')}`],
      ...(sinkSp?[['Sink settlement point type',isoErcotSpTypeLabel(sinkSp)] as [string,string]]:[]),
      ['TOU class',touLabel],
      ['Delivery window',`${str(inst,'delivery_from')} to ${str(inst,'delivery_to')}`],
      ['Quantity',`${str(head,'mw_quantity')} ${str(inst,'power_unit')||'MW'}`],
      ['Acquisition kind',isoFtrAcquisitionKindLabel(str(head,'acquisition_kind'))],
      ...(str(head,'entitlement_settlement_basis')?[['Entitlement settlement basis',isoFtrEntitlementBasisLabel(str(head,'entitlement_settlement_basis'))] as [string,string]]:[]),
      ['ISO account',`${detail.account.external_account_id} · ${detail.account.display_name}`],
      ...(str(head,'external_award_id')?[['External award ID',str(head,'external_award_id')] as [string,string]]:[]),
     ],
    },
    {
     title:'Option valuation & billing',
     rows:[
      ['Option settlement policy',isoFtrOptionSettlementLabel(str(inst,'option_settlement_policy'))],
      ['Option valuation policy',isoFtrOptionValuationLabel(str(inst,'valuation_policy'))],
      ...(volMode?[['Volatility input mode',isoFtrVolatilityModeLabel(volMode)] as [string,string]]:[]),
      ['Billing schedule',isoFtrBillingPolicyLabel(str(inst,'billing_schedule_policy'))],
      ['Price unit basis',isoPriceUnitBasisLabel(str(inst,'price_unit_basis'))],
      ['Acquisition price',`${str(inst,'acquisition_price')} ${ccy}`],
      ['Total per-MW price',`${str(inst,'total_per_mw_price')} ${ccy}/MW`],
      ...(detail.valuation?[
       ['Target allocation PV',`${detail.valuation.targetAllocationPv} ${ccy}`] as [string,string],
       ...(detail.valuation.deratingAdjustment!=='0'||str(inst,'option_settlement_policy')==='ercot_rn_ptp_option_derated_v1'
        ?[['ERCOT §7.9.1.2 derating adjustment',`${detail.valuation.deratingAdjustment} ${ccy}`] as [string,string]]:[]),
       ['Acquisition cost PV',`${detail.valuation.acquisitionCostPv} ${ccy}`] as [string,string],
       ['Net present value',`${detail.valuation.netPresentValue} ${ccy}`] as [string,string],
       ['Eligible hours',`${detail.valuation.settledHours} settled · ${detail.valuation.unsettledHours} unsettled (${detail.valuation.totalHours} total)`] as [string,string],
      ]:detail.valuationError?[['Valuation status',detail.valuationError] as [string,string]]:[['Valuation status','Select a snapshot to inspect live valuation.'] as [string,string]]),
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
     ],
    },
   ];

   return {
    termsLabel:'Option',
    terms,
    history,
    termsContent:(box:HTMLElement)=>{
     const wrapBox=el('section','ftr-detail-extra');
     wrapBox.append(auditDetails('Audit & technical details',[
      ['Trade ID',h.tradeId],
      ['Binding ID',h.bindingId],
      ['Instrument ID',h.instrumentId??str(head,'instrument_id')],
      ['ISO Account ID',detail.account.id],
      ['Source Node ID',str(inst,'source_node_id')],
      ['Sink Node ID',str(inst,'sink_node_id')],
      ...(str(head,'auction_id')?[['Auction ID',str(head,'auction_id')] as [string,string]]:[]),
      ['Sides',detail.members.map(m=>`${displayName(m.role)} (${m.coefficient}) · ${m.side_id}`).join(', ')],
     ]));
     box.append(wrapBox);
     return ()=>{wrapBox.remove();};
    },
   };
  },
 };
}

async function readIsoArrView(
 api:Api,
 snapshotId:string|null,
 h:Holding,
):Promise<DetailRead>{
 const params=new URLSearchParams({tradeId:h.tradeId});
 if(snapshotId)params.set('snapshotId',snapshotId);
 const res=await api<{allocations:IsoArrAllocationItem[]}>(`iso/ftr/arrs?${params.toString()}`);
 const item=res.allocations.find(a=>a.arrTradeId===h.tradeId);
 if(!item)throw Error('The selected ISO ARR allocation could not be found in this context.');
 const ccy=item.currencyCode.toUpperCase()||h.currency;

 return {
  amend:{allowed:false,reason:'Convert remaining cash ARR MW into zero-cost FTR obligations under Markets → ISO LMPs & auctions → ARRs & conversions.'},
  view:zone=>{
   const terms:TermSection[]=[
    {
     title:'ISO Auction Revenue Right (ARR)',
     rows:[
      ['Trade',item.tradeReference],
      ['Instrument',item.instrumentReference],
      ['Book',displayName(item.bookName)],
      ['ISO market',item.isoMarketName],
      ['Allocation stage',item.stageCode],
      ['Path',`${item.sourceNodeCode} → ${item.sinkNodeCode}`],
      ['TOU class',item.touClassDisplayName||item.touClassCode],
      ['Linked FTR auction',item.linkedAuctionCode],
      ['Delivery window',`${item.deliveryFrom} to ${item.deliveryTo}`],
      ['ISO account',item.externalAccountId],
      ['Allocated MW',`${item.allocatedMw} MW`],
      ['Converted to FTR MW',`${item.convertedMw} MW`],
      ['Remaining cash ARR MW',`${item.remainingCashArrMw} MW`],
     ],
    },
    {
     title:'Valuation',
     rows:[
      ...(item.presentValue!==null?[
       ['Remaining cash ARR PV',`${item.presentValue} ${ccy}`] as [string,string],
       ...(item.eligibleHours!==null?[['Eligible hours',String(item.eligibleHours)] as [string,string]]:[]),
      ]:item.valuationError?[['Valuation status',item.valuationError] as [string,string]]:[['Valuation status','Select a snapshot to inspect ARR valuation.'] as [string,string]]),
     ],
    },
   ];

   const history:TermSection[]=[
    {
     title:`Revision ${h.revision}`,
     rows:[
      ['Allocated',displayExactInstant(h.executedAt,zone)],
      ['Trade date',h.booking.tradeDate??'—'],
      ['Legal entity',h.booking.legalEntity??'—'],
      ['Counterparty',h.booking.counterparty??'—'],
      ['Self-schedule conversions',String(item.conversions.length)],
     ],
    },
   ];

   return {
    termsLabel:'ARR',
    terms,
    history,
    termsContent:(box:HTMLElement)=>{
     const wrapBox=el('section','ftr-detail-extra');
     if(item.conversions.length){
      wrapBox.append(el('h3','option-section-title','Self-schedule conversions to FTR obligations'));
      const tableHost=el('div');
      wrapBox.append(tableHost);
      const rows=item.conversions.map(c=>[
       `${c.convertedMw} MW`,
       c.linkedFtrTradeReference,
       displayExactInstant(c.convertedAtUtc,zone),
       c.memo??'—',
      ]);
      renderRegularTable(
       tableHost,
       'iso-arr-conversions',
       `${h.tradeId}:${h.bindingId}:${zone}`,
       ['Converted MW','Linked FTR trade','Converted time','Memo'],
       rows,
       [0],
       ()=>false,
      );
     }
     wrapBox.append(auditDetails('Audit & technical details',[
      ['ARR Trade ID',item.arrTradeId],
      ['Binding ID',h.bindingId],
      ['Instrument ID',h.instrumentId??''],
      ['Linked Auction ID',item.linkedAuctionId],
      ['ISO Account ID',item.isoAccountId],
      ['Source Node ID',item.sourceNodeId],
      ['Sink Node ID',item.sinkNodeId],
     ]));
     box.append(wrapBox);
     return ()=>{wrapBox.remove();};
    },
   };
  },
 };
}

export async function readIsoFtrView(
 api:Api,
 context:Record<string,unknown>,
 h:Holding,
 host:{zone:()=>string;recorded?:()=>void;working:boolean;canAmend?:boolean}
):Promise<DetailRead>{
 const snapshotId=typeof context.snapshotId==='string'&&context.snapshotId?context.snapshotId:null;
 if(h.instrumentType==='iso_ftr_option')return readIsoFtrOptionView(api,snapshotId,h);
 if(h.instrumentType==='iso_arr')return readIsoArrView(api,snapshotId,h);
 if(h.instrumentType==='iso_virtual')return readIsoVirtualView(api,snapshotId,h,host);

 const q=snapshotId?`?snapshotId=${encodeURIComponent(snapshotId)}`:'';
 const detail=await api<FtrTradeDetailResponse>(`iso/ftr/trades/${encodeURIComponent(h.tradeId)}${q}`);
 const inst=detail.instrument;
 const head=detail.head;
 const ccy=str(inst,'currency')||h.currency;
 const touLabel=str(inst,'tou_class_display_name')||str(inst,'tou_class_code');

 return {
  amend:{allowed:false,reason:'ISO FTR/CRR obligations are immutable per booking revision; record settlement funding or payments below.'},
  view:zone=>{
   const terms:TermSection[]=[
    {
     title:'ISO FTR / CRR obligation',
     rows:[
      ['Trade',h.tradeReference],
      ['Instrument',h.instrumentReference],
      ['Book',h.book],
      ['ISO market',str(inst,'iso_market_name')||str(inst,'iso_market_code')],
      ['Path',`${str(inst,'source_node_code')} → ${str(inst,'sink_node_code')}`],
      ['TOU class',touLabel],
      ['Delivery window',`${str(inst,'delivery_from')} to ${str(inst,'delivery_to')}`],
      ['Quantity',`${str(head,'mw_quantity')} ${str(inst,'power_unit')||'MW'}`],
      ['Acquisition kind',isoFtrAcquisitionKindLabel(str(head,'acquisition_kind'))],
      ...(str(head,'entitlement_settlement_basis')?[['Entitlement settlement basis',isoFtrEntitlementBasisLabel(str(head,'entitlement_settlement_basis'))] as [string,string]]:[]),
      ['ISO account',`${detail.account.external_account_id} · ${detail.account.display_name}`],
      ...(str(head,'external_award_id')?[['External award ID',str(head,'external_award_id')] as [string,string]]:[]),
     ],
    },
    {
     title:'Valuation & billing',
     rows:[
      ['Valuation policy',isoFtrValuationPolicyLabel(str(inst,'valuation_policy'))],
      ['Billing schedule',isoFtrBillingPolicyLabel(str(inst,'billing_schedule_policy'))],
      ['Price unit basis',isoPriceUnitBasisLabel(str(inst,'price_unit_basis'))],
      ['Acquisition price',`${str(inst,'acquisition_price')} ${ccy}`],
      ['Total per-MW price',`${str(inst,'total_per_mw_price')} ${ccy}/MW`],
      ...(detail.valuation?[
       ['Target allocation PV',`${detail.valuation.targetAllocationPv} ${ccy}`] as [string,string],
       ['Acquisition cost PV',`${detail.valuation.acquisitionCostPv} ${ccy}`] as [string,string],
       ['Net present value',`${detail.valuation.netPresentValue} ${ccy}`] as [string,string],
       ['Eligible hours',`${detail.valuation.settledHours} settled · ${detail.valuation.unsettledHours} unsettled (${detail.valuation.totalHours} total)`] as [string,string],
      ]:detail.valuationError?[['Valuation status',detail.valuationError] as [string,string]]:[['Valuation status','Select a snapshot to inspect live valuation.'] as [string,string]]),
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
      ['Recorded payments',String(detail.payments.length)],
     ],
    },
   ];

   return {
    termsLabel:'Obligation',
    terms,
    history,
    termsContent:(box:HTMLElement)=>{
     const wrapBox=el('section','ftr-detail-extra');
     wrapBox.dataset.ownControls='';

     if(detail.payments.length){
      wrapBox.append(el('h3','option-section-title','Recorded acquisition payments'));
      const tableHost=el('div');
      wrapBox.append(tableHost);
      const rows=detail.payments.map(pm=>[
       String(pm.installment_ordinal),
       pm.payment_reference,
       displayExactInstant(pm.determined_at,zone),
       displayExactInstant(pm.paid_at,zone),
       pm.amountFormatted??`${pm.amount_numerator}/${pm.amount_denominator}`,
       pm.currency_code.toUpperCase(),
      ]);
      renderRegularTable(
       tableHost,
       'iso-ftr-payments',
       `${h.tradeId}:${h.bindingId}:${zone}`,
       ['Installment','Reference','Determination time','Payment time','Amount','Currency'],
       rows,
       [0,4],
       ()=>false,
      );
     }

     if(host.working&&host.recorded){
      const pForm=el('form','exchange-intake-form');pForm.noValidate=true;
      pForm.append(el('h4',undefined,'Record acquisition payment'));
      pForm.append(el('p','field-help','Enter signed cashflow amount: negative for cash outflow paid on a positive purchase price, positive for cash inflow received on counterflow or sale.'));
      const pf=el('div','exchange-intake-fields');
      const ordIn=el('input');ordIn.type='number';ordIn.min='0';ordIn.value='0';
      const refIn=el('input');refIn.required=true;refIn.placeholder='e.g. INV-2026-001';
      const amtIn=el('input');amtIn.required=true;amtIn.inputMode='decimal';amtIn.placeholder='e.g. -10000.00';
      const detIn=el('input');const detLbl=wrap('Determination time',detIn);
      const detCtrl=zonedField(detIn,host.zone,api,{allowNow:true});
      const paidIn=el('input');const paidLbl=wrap('Payment time',paidIn);
      const paidCtrl=zonedField(paidIn,host.zone,api,{allowNow:true});
      pf.append(wrap('Installment ordinal',ordIn),wrap('Payment reference',refIn),wrap(`Signed cashflow (${ccy})`,amtIn),detLbl,paidLbl);
      const pBtn=el('button','primary','Record payment');pBtn.type='submit';
      const pMsg=el('p','field-help');pMsg.setAttribute('role','status');
      pForm.append(pf,pBtn,pMsg);
      let reqId:string|null=null;let lastSig='';
      pForm.onsubmit=async ev=>{
       ev.preventDefault();
       pBtn.disabled=true;pMsg.textContent='';
       try{
        const detUtc=await detCtrl.instant();
        const paidUtc=await paidCtrl.instant();
        const payload={
         tradeId:h.tradeId,
         bindingId:h.bindingId,
         installmentOrdinal:Number(ordIn.value),
         paymentReference:refIn.value.trim(),
         determinedAtUtc:detUtc,
         paidAtUtc:paidUtc,
         amount:amtIn.value.trim(),
         currencyCode:str(inst,'currency_code')||ccy.toLowerCase(),
        };
        const sig=JSON.stringify(payload);
        if(!reqId||sig!==lastSig){reqId=crypto.randomUUID();lastSig=sig;}
        await api('iso/ftr/payments/record',{requestId:reqId,...payload});
        reqId=null;lastSig='';
        pMsg.textContent='Payment recorded.';
        host.recorded?.();
       }catch(e){
        pMsg.textContent=e instanceof Error?e.message:String(e);
       }finally{
        pBtn.disabled=false;
       }
      };
      wrapBox.append(pForm);
     }

     wrapBox.append(auditDetails('Audit & technical details',[
      ['Trade ID',h.tradeId],
      ['Binding ID',h.bindingId],
      ['Instrument ID',h.instrumentId??str(head,'instrument_id')],
      ['ISO Account ID',detail.account.id],
      ['Source Node ID',str(inst,'source_node_id')],
      ['Sink Node ID',str(inst,'sink_node_id')],
      ...(str(head,'auction_id')?[['Auction ID',str(head,'auction_id')] as [string,string]]:[]),
      ['Sides',detail.members.map(m=>`${displayName(m.role)} (${m.coefficient}) · ${m.side_id}`).join(', ')],
     ]));

     box.append(wrapBox);
     return ()=>{wrapBox.remove();};
    },
   };
  },
 };
}
