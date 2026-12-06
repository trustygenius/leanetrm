// Curve volatility term-structure governance (Reference Data › Curves › Surface definitions):
// - Dated default curve volatility shocks (/api/curve-vol-shock-defaults/*),
// - Certified curve-to-surface ATM forward bindings (/api/curve-vol-surface-bindings/*).
// Presentation only: authority, currency/curve eligibility, and D238/D375 resolution stay in OpenEtrm.Api and PostgreSQL.
import {emptyGridLayout,renderDataGrid} from './data-grid.js';
import {auditDetails} from './display-labels.js';
import {displayInstant,distinctChoices,friendly,publicText,referenceName} from './market-view.js';
import {zonedField} from './user-time.js';
import {riskStabilityFields} from './risk-stability-fields.js';
import {
 type CurveVolCurveMeta,
 type CurveVolOwner,
 type CurveVolShockDefaultRevision,
 type CurveVolShockDefaultState,
 type CurveVolSourceMode,
 type CurveVolSurfaceBindingRevision,
 type CurveVolSurfaceBindingState,
 type VolSurfaceProductRef,
 curveVolOwnerKey,
 curveVolShockDefaultRows,
 curveVolSourceModeLabel,
 curveVolSurfaceBindingRows,
 volShockDefaultInput,
 volShockDefaultText,
 volSurfaceProductKey,
} from './vol-surface-definitions-model.js';

type Api=<T>(path:string,body?:unknown)=>Promise<T>;
type EligibleCurveRow=CurveVolCurveMeta&{referenceCatalogId:string;referenceRevisionId:string};
type EligibleOptionProductRow=VolSurfaceProductRef&{name:string;currencyCode:string;commodityCode:string;exerciseStyle:string};
type CurveShockSetupResponse={context:unknown;asOf:string;curves:EligibleCurveRow[];states:CurveVolShockDefaultState[];canEdit:boolean;bases:string[]};
type CurveShockHistoryResponse={owner:CurveVolOwner;revisions:CurveVolShockDefaultRevision[];hasMore:boolean};
type CurveBindingSetupResponse={
 context:unknown;asOf:string;curves:EligibleCurveRow[];products:EligibleOptionProductRow[];
 states:CurveVolSurfaceBindingState[];canEdit:boolean;sourceModes:CurveVolSourceMode[];
 coordinateRule:string;sliceMatchingRule:string;
};
type CurveBindingHistoryResponse={owner:CurveVolOwner;revisions:CurveVolSurfaceBindingRevision[];hasMore:boolean};

function el<K extends keyof HTMLElementTagNameMap>(tag:K,text?:string):HTMLElementTagNameMap[K]{
 const node=document.createElement(tag);if(text!==undefined)node.textContent=publicText(text);return node;
}

export function setupCurveVolGovernance(o:{
 api:Api;
 run:(work:()=>Promise<void>)=>Promise<void>;
 snapshotId:()=>string;
 zone:()=>string;
 isBusy:()=>boolean;
 authoringUnavailable:()=>string|null;
}){
 const element=el('div');element.className='curve-vol-governance';

 const fieldRow=(caption:string,control:HTMLElement,help?:HTMLElement)=>{
  const row=el('div'),label=el('label',caption);label.htmlFor=control.id;row.append(label,control);if(help)row.append(help);return row;
 };

 // 1. Curve volatility shock defaults section.
 const defaultsSection=el('section');defaultsSection.className='shock-default-panel';defaultsSection.id='curve-vol-shock-defaults-section';
 const defaultsHeading=el('h3','Curve volatility shock defaults');
 const defaultsIntro=el('p','Dated default volatility shock sizes per outright curve (used for curve volatility term-structure risk). Select a curve row to inspect its revision history or record a new default.');
 defaultsIntro.className='muted';
 const defaultsListHost=el('div');defaultsListHost.id='curve-vol-shock-default-list';defaultsListHost.className='vol-surface-def-grid';
 const defaultsEmpty=el('p','No outright curves are visible at this close.');defaultsEmpty.className='muted';defaultsEmpty.hidden=true;

 const defaultDetail=el('section');defaultDetail.className='shock-default-panel';defaultDetail.id='curve-vol-shock-default-detail';defaultDetail.hidden=true;
 const defaultTitle=el('h4');defaultTitle.id='curve-vol-shock-default-title';
 const defaultStatus=el('p');defaultStatus.className='field-help';defaultStatus.setAttribute('role','status');
 const defaultAuditHost=el('div');
 const defaultHistoryHost=el('div');defaultHistoryHost.id='curve-vol-shock-default-history';
 const defaultMore=el('p');defaultMore.className='field-help';defaultMore.hidden=true;
 const defaultForm=el('form');defaultForm.id='curve-vol-shock-default-form';defaultForm.noValidate=true;defaultForm.hidden=true;
 const defaultBasis=el('select');defaultBasis.id='curve-vol-shock-default-basis';
 const defaultStability=riskStabilityFields('curve-vol-shock-default');
 defaultBasis.append(
  new Option('Choose shock basis…',''),
  new Option('Absolute volatility points','volatility_points'),
  new Option('Absolute annualized decimal','absolute'),
  new Option('Relative (% of volatility)','relative'),
 );
 const defaultAmount=el('input');defaultAmount.id='curve-vol-shock-default-amount';defaultAmount.type='text';defaultAmount.inputMode='decimal';defaultAmount.maxLength=45;defaultAmount.autocomplete='off';
 const defaultHelp=el('p');defaultHelp.className='field-help';
 const syncDefaultHelp=()=>{
  if(defaultBasis.value==='relative'){
   defaultAmount.placeholder='e.g. 0.05 (5.00% of volatility)';
   defaultHelp.textContent='Positive relative fraction below 0.5 with an exact half step (0.05 = 5.00% of volatility).';
  }else if(defaultBasis.value==='volatility_points'){
   defaultAmount.placeholder='Volatility points';
   defaultHelp.textContent='1 point = 0.01 annualized volatility. The saved default shows the exact decimal equivalent.';
  }else if(defaultBasis.value==='absolute'){
   defaultAmount.placeholder='e.g. 0.01 (1.00 vol pt)';
   defaultHelp.textContent='Positive annualized volatility amount below 1 with an exact half step (0.01 = 1.00 vol pt).';
  }else{
   defaultAmount.placeholder='Choose a basis, then enter amount';
   defaultHelp.textContent='Choose absolute vol points (below 1) or relative fraction (below 0.5) with an exact half step.';
  }
 };
 syncDefaultHelp();
 defaultBasis.onchange=syncDefaultHelp;
 const defaultFromStart=el('input');defaultFromStart.id='curve-vol-shock-default-from-start';defaultFromStart.type='checkbox';
 const defaultEffective=el('input');defaultEffective.id='curve-vol-shock-default-effective';
 const defaultEffectiveRow=fieldRow('Effective',defaultEffective);
 const defaultInstant=zonedField(defaultEffective,o.zone,o.api,{allowNow:true});
 const defaultReason=el('input');defaultReason.id='curve-vol-shock-default-reason';defaultReason.type='text';defaultReason.maxLength=500;defaultReason.placeholder='Reason for recording this default shock';
 const defaultRecordBtn=el('button','Record curve volatility shock default');defaultRecordBtn.type='submit';defaultRecordBtn.id='curve-vol-shock-default-record';
 const defaultError=el('p');defaultError.className='field-error';defaultError.hidden=true;
 const defaultStartLabel=el('label');defaultStartLabel.append(defaultFromStart,' From the curve\'s start');
 defaultForm.append(
  fieldRow('Shock basis',defaultBasis),
  fieldRow('Volatility shock amount',defaultAmount,defaultHelp),
  defaultStability.element,
  defaultStartLabel,
  defaultEffectiveRow,
  fieldRow('Reason',defaultReason),
  defaultRecordBtn,
  defaultError,
 );
 defaultFromStart.onchange=()=>{defaultEffectiveRow.hidden=defaultFromStart.checked;};
 defaultDetail.append(defaultTitle,defaultStatus,defaultAuditHost,defaultHistoryHost,defaultMore,defaultForm);
 defaultsSection.append(defaultsHeading,defaultsIntro,defaultsListHost,defaultsEmpty,defaultDetail);

 // 2. Curve-to-surface ATM bindings section.
 const bindingsSection=el('section');bindingsSection.className='shock-default-panel';bindingsSection.id='curve-vol-surface-bindings-section';
 const bindingsHeading=el('h3','Curve-to-surface ATM bindings');
 const bindingsIntro=el('p','Choose whether each outright curve reads volatility from direct curve marks or explicitly from a certified listed option surface at ATM forward (k = 0). Select a curve row to review its history or record a binding change.');
 bindingsIntro.className='muted';
 const bindingsListHost=el('div');bindingsListHost.id='curve-vol-surface-binding-list';bindingsListHost.className='vol-surface-def-grid';
 const bindingsEmpty=el('p','No outright curves are visible at this close.');bindingsEmpty.className='muted';bindingsEmpty.hidden=true;

 const bindingDetail=el('section');bindingDetail.className='shock-default-panel';bindingDetail.id='curve-vol-surface-binding-detail';bindingDetail.hidden=true;
 const bindingTitle=el('h4');bindingTitle.id='curve-vol-surface-binding-title';
 const bindingStatus=el('p');bindingStatus.className='field-help';bindingStatus.setAttribute('role','status');
 const bindingAuditHost=el('div');
 const bindingHistoryHost=el('div');bindingHistoryHost.id='curve-vol-surface-binding-history';
 const bindingMore=el('p');bindingMore.className='field-help';bindingMore.hidden=true;
 const bindingForm=el('form');bindingForm.id='curve-vol-surface-binding-form';bindingForm.noValidate=true;bindingForm.hidden=true;
 const bindingModeSelect=el('select');bindingModeSelect.id='curve-vol-binding-mode';
 bindingModeSelect.append(
  new Option('Choose volatility source…',''),
  new Option(curveVolSourceModeLabel('direct_curve_marks_v1'),'direct_curve_marks_v1'),
  new Option(curveVolSourceModeLabel('listed_surface_atm_v1'),'listed_surface_atm_v1'),
 );
 const bindingProductSelect=el('select');bindingProductSelect.id='curve-vol-binding-product';
 const bindingProductRow=fieldRow('Listed option product (ATM forward)',bindingProductSelect);
 bindingProductRow.hidden=true;
 const bindingFromStart=el('input');bindingFromStart.id='curve-vol-binding-from-start';bindingFromStart.type='checkbox';
 const bindingEffective=el('input');bindingEffective.id='curve-vol-binding-effective';
 const bindingEffectiveRow=fieldRow('Effective',bindingEffective);
 const bindingInstant=zonedField(bindingEffective,o.zone,o.api,{allowNow:true});
 const bindingReason=el('input');bindingReason.id='curve-vol-binding-reason';bindingReason.type='text';bindingReason.maxLength=500;bindingReason.placeholder='Reason for changing this curve volatility source';
 const bindingRecordBtn=el('button','Record curve volatility binding');bindingRecordBtn.type='submit';bindingRecordBtn.id='curve-vol-binding-record';
 const bindingError=el('p');bindingError.className='field-error';bindingError.hidden=true;
 const bindingStartLabel=el('label');bindingStartLabel.append(bindingFromStart,' From the curve\'s start');
 bindingForm.append(
  fieldRow('Volatility source',bindingModeSelect),
  bindingProductRow,
  bindingStartLabel,
  bindingEffectiveRow,
  fieldRow('Reason',bindingReason),
  bindingRecordBtn,
  bindingError,
 );
 bindingModeSelect.onchange=()=>{bindingProductRow.hidden=bindingModeSelect.value!=='listed_surface_atm_v1';};
 bindingFromStart.onchange=()=>{bindingEffectiveRow.hidden=bindingFromStart.checked;};
 bindingDetail.append(bindingTitle,bindingStatus,bindingAuditHost,bindingHistoryHost,bindingMore,bindingForm);
 bindingsSection.append(bindingsHeading,bindingsIntro,bindingsListHost,bindingsEmpty,bindingDetail);

 element.append(defaultsSection,bindingsSection);

 let catalogId='';
 let curves:EligibleCurveRow[]=[];
 let products:EligibleOptionProductRow[]=[];
 let defaultStatesByKey=new Map<string,CurveVolShockDefaultState>();
 let bindingStatesByKey=new Map<string,CurveVolSurfaceBindingState>();
 let defaultSetup:CurveShockSetupResponse|undefined;
 let bindingSetup:CurveBindingSetupResponse|undefined;
 let openedDefaultCurve:EligibleCurveRow|undefined;
 let openedDefaultHistory:CurveShockHistoryResponse|undefined;
 let openedBindingCurve:EligibleCurveRow|undefined;
 let openedBindingHistory:CurveBindingHistoryResponse|undefined;
 let loaded=false;
 let loadSeq=0;
 let defaultSeq=0;
 let bindingSeq=0;
 let defaultHeadHasEffectiveAt=false;
 let bindingHeadHasEffectiveAt=false;
 let defaultGridLayout=emptyGridLayout();
 let defaultHistoryLayout=emptyGridLayout();
 let bindingGridLayout=emptyGridLayout();
 let bindingHistoryLayout=emptyGridLayout();
 let pendingDefault:{body:string;requestId:string}|undefined;
 let pendingBinding:{body:string;requestId:string}|undefined;

 function productNameMap():Map<string,string>{
  const map=new Map<string,string>();
  for(const p of products)map.set(volSurfaceProductKey(p),p.name);
  return map;
 }

 function curveOwner(curve:EligibleCurveRow):CurveVolOwner{
  return {catalogId,definitionRevisionId:curve.definitionRevisionId,curveCode:curve.curveCode};
 }

 function renderDefaultsGrid(){
  defaultsListHost.replaceChildren();
  defaultsEmpty.hidden=curves.length>0;
  if(!curves.length)return;
  const rows=curveVolShockDefaultRows(curves,defaultStatesByKey,iso=>displayInstant(iso,o.zone()),!!defaultSetup);
  renderDataGrid(defaultsListHost,'curve-vol-shock-defaults','catalog',
   ['Curve','Code','Commodity','Currency','Default shock','Revision','Effective'],
   rows,[5],o.isBusy,
   {
    keys:['curve','code','commodity','currency','shock','revision','effective'],
    rowKeys:curves.map(curveVolOwnerKey),
    layout:defaultGridLayout,
    onLayout(next){defaultGridLayout=next;},
    onRowOpen(index){void o.run(()=>openDefaultCurve(curves[index]));},
    pageSize:25,
   });
 }

 function renderDefaultHistory(curve:EligibleCurveRow,history:CurveShockHistoryResponse){
  defaultHistoryHost.replaceChildren();
  if(history.revisions.length){
   renderDataGrid(defaultHistoryHost,'curve-vol-shock-default-history',curveVolOwnerKey(curve),
    ['Revision','Default shock','Effective','Known','Reason'],
    history.revisions.map(r=>[
     String(r.revision),
     volShockDefaultText(r.default),
     r.effectiveAt?displayInstant(r.effectiveAt,o.zone()):'From the curve\'s start',
     displayInstant(r.knownAt,o.zone()),
     publicText(r.reason),
    ]),
    [0],o.isBusy,
    {keys:['revision','default','effective','known','reason'],rowKeys:history.revisions.map(r=>r.id),layout:defaultHistoryLayout,onLayout(next){defaultHistoryLayout=next;},pageSize:25});
  }
  defaultMore.textContent=history.hasMore?'Older revisions are not shown.':'';
  defaultMore.hidden=!history.hasMore;
 }

 async function openDefaultCurve(curve:EligibleCurveRow){
  const seq=++defaultSeq;
  openedDefaultCurve=curve;
  openedDefaultHistory=undefined;
  defaultDetail.hidden=false;
  defaultError.hidden=true;defaultError.textContent='';
  defaultTitle.textContent=publicText(`${referenceName(curve.curveName??curve.curveCode,curve.curveCode)} (${curve.curveCode})`);
  const state=defaultStatesByKey.get(curveVolOwnerKey(curve));
  defaultAuditHost.replaceChildren(auditDetails('Audit & technical details',[
   ['Curve code',curve.curveCode],
   ['Definition revision ID',curve.definitionRevisionId],
   ['Active revision ID',state?.selected?.id??'—'],
  ]));
  if(!defaultSetup){
   defaultStatus.textContent='Select a close to inspect or record curve volatility shock defaults.';
   defaultForm.hidden=true;
   defaultHistoryHost.replaceChildren();
   return;
  }
  defaultForm.hidden=true;
  defaultHeadHasEffectiveAt=false;
  defaultHistoryHost.replaceChildren();
  defaultStatus.textContent=state?.selected
   ?`Active default shock: ${volShockDefaultText(state.selected.default)} (revision ${state.selected.revision}).`
   :state?.headRevision
    ?`Revision ${state.headRevision} takes effect later; no default is active at this close.`
    :'No curve volatility shock default is configured yet.';
  sync();
  const history=await o.api<CurveShockHistoryResponse>('curve-vol-shock-defaults/history',
   {context:defaultSetup.context,asOf:defaultSetup.asOf,owner:curveOwner(curve),offset:0,limit:25});
  if(seq!==defaultSeq)return;
  openedDefaultHistory=history;
  renderDefaultHistory(curve,history);
  defaultHeadHasEffectiveAt=!!history.revisions[0]?.effectiveAt;
  defaultBasis.value='';defaultAmount.value='';defaultStability.set(state?.selected?.default.stability);syncDefaultHelp();
  defaultFromStart.checked=false;defaultEffectiveRow.hidden=false;defaultInstant.clear();defaultReason.value='';
  defaultForm.hidden=!defaultSetup.canEdit||!!o.authoringUnavailable();
  sync();
 }

 defaultForm.onsubmit=event=>{event.preventDefault();void o.run(async()=>{
  defaultError.hidden=true;defaultError.textContent='';
  if(!openedDefaultCurve||!defaultSetup)return;
  const unavailable=o.authoringUnavailable();
  if(unavailable){defaultError.textContent=unavailable;defaultError.hidden=false;return;}
  try{
   const shock=volShockDefaultInput(defaultAmount.value,defaultBasis.value),stability=defaultStability.value();
   if(stability)shock.stability=stability;
   const reason=defaultReason.value.trim();
   if(!reason)throw Error('State why this default volatility shock applies.');
   const effectiveAt=defaultFromStart.checked?null:defaultEffective.value?await defaultInstant.instant()
    :(()=>{throw Error('Choose when this default takes effect, or select From the curve\'s start.');})();
   const state=defaultStatesByKey.get(curveVolOwnerKey(openedDefaultCurve));
   const command={owner:curveOwner(openedDefaultCurve),expectedRevision:state?.headRevision??0,default:shock,effectiveAt,reason};
   const key=JSON.stringify(command);
   if(pendingDefault?.body!==key)pendingDefault={body:key,requestId:crypto.randomUUID()};
   await o.api('curve-vol-shock-defaults/record',{
    context:defaultSetup.context,asOf:defaultSetup.asOf,
    command:{...command,requestId:pendingDefault.requestId},
   });
   pendingDefault=undefined;
   const target=openedDefaultCurve;
   await load(catalogId,target,openedBindingCurve);
   defaultStatus.textContent=`Recorded curve volatility shock default for ${publicText(referenceName(target.curveName??target.curveCode,target.curveCode))}.`;
  }catch(cause){
   defaultError.textContent=cause instanceof Error?cause.message:String(cause);defaultError.hidden=false;
  }
 });};

 function renderBindingsGrid(){
  bindingsListHost.replaceChildren();
  bindingsEmpty.hidden=curves.length>0;
  if(!curves.length)return;
  const rows=curveVolSurfaceBindingRows(curves,bindingStatesByKey,productNameMap(),iso=>displayInstant(iso,o.zone()),!!bindingSetup);
  renderDataGrid(bindingsListHost,'curve-vol-surface-bindings','catalog',
   ['Curve','Code','Currency','Volatility source','Option product','Revision','Effective'],
   rows,[5],o.isBusy,
   {
    keys:['curve','code','currency','source','product','revision','effective'],
    rowKeys:curves.map(curveVolOwnerKey),
    layout:bindingGridLayout,
    onLayout(next){bindingGridLayout=next;},
    onRowOpen(index){void o.run(()=>openBindingCurve(curves[index]));},
    pageSize:25,
   });
 }

 function renderBindingHistory(curve:EligibleCurveRow,history:CurveBindingHistoryResponse){
  bindingHistoryHost.replaceChildren();
  const names=productNameMap();
  if(history.revisions.length){
   renderDataGrid(bindingHistoryHost,'curve-vol-surface-binding-history',curveVolOwnerKey(curve),
    ['Revision','Volatility source','Option product','Effective','Known','Reason'],
    history.revisions.map(r=>[
     String(r.revision),
     curveVolSourceModeLabel(r.sourceMode),
     r.sourceMode==='listed_surface_atm_v1'&&r.product
      ?publicText(referenceName(names.get(volSurfaceProductKey(r.product))??r.productName??r.product.name??r.product.code,r.product.code))
      :'—',
     r.effectiveAt?displayInstant(r.effectiveAt,o.zone()):'From the curve\'s start',
     displayInstant(r.knownAt,o.zone()),
     publicText(r.reason),
    ]),
    [0],o.isBusy,
    {keys:['revision','source','product','effective','known','reason'],rowKeys:history.revisions.map(r=>r.id),layout:bindingHistoryLayout,onLayout(next){bindingHistoryLayout=next;},pageSize:25});
  }
  bindingMore.textContent=history.hasMore?'Older revisions are not shown.':'';
  bindingMore.hidden=!history.hasMore;
 }

 function renderCompatibleProducts(curve:EligibleCurveRow){
  const eligible=products.filter(p=>!curve.currencyCode||!p.currencyCode||p.currencyCode===curve.currencyCode);
  const choices=distinctChoices(eligible.map(p=>({
   value:volSurfaceProductKey(p),
   label:`${referenceName(p.name,p.code)} (${p.currencyCode.toUpperCase()} · ${friendly(p.exerciseStyle)})`,
  })));
  bindingProductSelect.replaceChildren(new Option('Choose listed option product…',''),...choices.map(c=>new Option(c.label,c.value)));
 }

 const RULE_LABELS:Record<string,string>={
  atm_forward_k0_v1:'ATM forward (k = 0)',
  exact_delivery_month_v1:'Exact delivery month',
 };

 async function openBindingCurve(curve:EligibleCurveRow){
  const seq=++bindingSeq;
  openedBindingCurve=curve;
  openedBindingHistory=undefined;
  bindingDetail.hidden=false;
  bindingError.hidden=true;bindingError.textContent='';
  bindingTitle.textContent=publicText(`${referenceName(curve.curveName??curve.curveCode,curve.curveCode)} (${curve.curveCode})`);
  const state=bindingStatesByKey.get(curveVolOwnerKey(curve));
  const coordRule=state?.selected?.coordinateRule;
  const sliceRule=state?.selected?.sliceMatchingRule;
  bindingAuditHost.replaceChildren(auditDetails('Audit & technical details',[
   ['Curve code',curve.curveCode],
   ['Definition revision ID',curve.definitionRevisionId],
   ['Active binding ID',state?.selected?.id??'—'],
   ['Coordinate rule',coordRule?(RULE_LABELS[coordRule]??coordRule):'—'],
   ['Slice matching rule',sliceRule?(RULE_LABELS[sliceRule]??sliceRule):'—'],
  ]));
  if(!bindingSetup){
   bindingStatus.textContent='Select a close to inspect or record curve-to-surface ATM bindings.';
   bindingForm.hidden=true;
   bindingHistoryHost.replaceChildren();
   return;
  }
  bindingForm.hidden=true;
  bindingHeadHasEffectiveAt=false;
  bindingHistoryHost.replaceChildren();
  const mode=state?.sourceMode??'direct_curve_marks_v1';
  bindingStatus.textContent=mode==='listed_surface_atm_v1'&&state?.selected?.product
   ?`Active source: Listed option surface (ATM forward) via ${publicText(productNameMap().get(volSurfaceProductKey(state.selected.product))??state.selected.productName??state.selected.product.code)} (revision ${state.selected.revision}).`
   :state?.selected
    ?`Active source: Direct curve marks (revision ${state.selected.revision}).`
    :'Active source: Direct curve marks (no ATM surface binding recorded).';
  renderCompatibleProducts(curve);
  sync();
  const history=await o.api<CurveBindingHistoryResponse>('curve-vol-surface-bindings/history',
   {context:bindingSetup.context,asOf:bindingSetup.asOf,owner:curveOwner(curve),offset:0,limit:25});
  if(seq!==bindingSeq)return;
  openedBindingHistory=history;
  renderBindingHistory(curve,history);
  bindingHeadHasEffectiveAt=!!history.revisions[0]?.effectiveAt;
  bindingModeSelect.value='';bindingProductSelect.value='';bindingProductRow.hidden=true;
  bindingFromStart.checked=false;bindingEffectiveRow.hidden=false;bindingInstant.clear();bindingReason.value='';
  bindingForm.hidden=!bindingSetup.canEdit||!!o.authoringUnavailable();
  sync();
 }

 bindingForm.onsubmit=event=>{event.preventDefault();void o.run(async()=>{
  bindingError.hidden=true;bindingError.textContent='';
  if(!openedBindingCurve||!bindingSetup)return;
  const unavailable=o.authoringUnavailable();
  if(unavailable){bindingError.textContent=unavailable;bindingError.hidden=false;return;}
  try{
   const mode=bindingModeSelect.value as CurveVolSourceMode|'';
   if(mode!=='direct_curve_marks_v1'&&mode!=='listed_surface_atm_v1')
    throw Error('Choose whether this curve reads direct curve marks or a listed option surface (ATM forward).');
   let product:VolSurfaceProductRef|null=null;
   let coordinateRule:string|null=null;
   let sliceMatchingRule:string|null=null;
   if(mode==='listed_surface_atm_v1'){
    const chosen=products.find(p=>volSurfaceProductKey(p)===bindingProductSelect.value);
    if(!chosen)throw Error('Choose a compatible listed option product for ATM forward binding.');
    product={referenceCatalogId:chosen.referenceCatalogId,referenceRevisionId:chosen.referenceRevisionId,code:chosen.code};
    coordinateRule=bindingSetup.coordinateRule;
    sliceMatchingRule=bindingSetup.sliceMatchingRule;
   }
   const reason=bindingReason.value.trim();
   if(!reason)throw Error('State why this curve volatility binding revision applies.');
   const effectiveAt=bindingFromStart.checked?null:bindingEffective.value?await bindingInstant.instant()
    :(()=>{throw Error('Choose when this binding takes effect, or select From the curve\'s start.');})();
   const state=bindingStatesByKey.get(curveVolOwnerKey(openedBindingCurve));
   const command={
    owner:curveOwner(openedBindingCurve),expectedRevision:state?.headRevision??0,
    sourceMode:mode,product,coordinateRule,sliceMatchingRule,effectiveAt,reason,
   };
   const key=JSON.stringify(command);
   if(pendingBinding?.body!==key)pendingBinding={body:key,requestId:crypto.randomUUID()};
   await o.api('curve-vol-surface-bindings/record',{
    context:bindingSetup.context,asOf:bindingSetup.asOf,
    command:{...command,requestId:pendingBinding.requestId},
   });
   pendingBinding=undefined;
   const target=openedBindingCurve;
   await load(catalogId,openedDefaultCurve,target);
   bindingStatus.textContent=`Recorded curve volatility binding revision for ${publicText(referenceName(target.curveName??target.curveCode,target.curveCode))}.`;
  }catch(cause){
   bindingError.textContent=cause instanceof Error?cause.message:String(cause);bindingError.hidden=false;
  }
 });};

 async function load(nextCatalogId:string,selectDefault?:EligibleCurveRow,selectBinding?:EligibleCurveRow){
  const seq=++loadSeq;
  catalogId=nextCatalogId;
  defaultError.hidden=true;defaultError.textContent='';
  bindingError.hidden=true;bindingError.textContent='';
  const snap=o.snapshotId();
  if(!snap){
   curves=[];products=[];defaultStatesByKey=new Map();bindingStatesByKey=new Map();
   defaultSetup=undefined;bindingSetup=undefined;loaded=true;
   renderDefaultsGrid();renderBindingsGrid();
   defaultDetail.hidden=true;bindingDetail.hidden=true;
   sync();return;
  }
  const [nextDefaults,nextBindings]=await Promise.all([
   o.api<CurveShockSetupResponse>('curve-vol-shock-defaults/setup',{snapshotId:snap,owners:[]}),
   o.api<CurveBindingSetupResponse>('curve-vol-surface-bindings/setup',{snapshotId:snap,owners:[]}),
  ]);
  if(seq!==loadSeq)return;
  const nextDefaultMap=new Map<string,CurveVolShockDefaultState>();
  for(const s of nextDefaults.states){const ow=s.owner??s.stated;if(ow)nextDefaultMap.set(curveVolOwnerKey(ow),s);}
  const nextBindingMap=new Map<string,CurveVolSurfaceBindingState>();
  for(const s of nextBindings.states){const ow=s.owner??s.stated;if(ow)nextBindingMap.set(curveVolOwnerKey(ow),s);}
  curves=nextDefaults.curves??[];
  products=nextBindings.products??[];
  defaultStatesByKey=nextDefaultMap;
  bindingStatesByKey=nextBindingMap;
  defaultSetup=nextDefaults;
  bindingSetup=nextBindings;
  loaded=true;
  renderDefaultsGrid();
  renderBindingsGrid();
  const defTarget=selectDefault??openedDefaultCurve;
  if(defTarget){
   const found=curves.find(c=>curveVolOwnerKey(c)===curveVolOwnerKey(defTarget));
   if(found){await openDefaultCurve(found);if(seq!==loadSeq)return;}
   else{++defaultSeq;openedDefaultCurve=undefined;openedDefaultHistory=undefined;defaultDetail.hidden=true;}
  }else{++defaultSeq;openedDefaultCurve=undefined;openedDefaultHistory=undefined;defaultDetail.hidden=true;}
  const bindTarget=selectBinding??openedBindingCurve;
  if(bindTarget){
   const found=curves.find(c=>curveVolOwnerKey(c)===curveVolOwnerKey(bindTarget));
   if(found){await openBindingCurve(found);if(seq!==loadSeq)return;}
   else{++bindingSeq;openedBindingCurve=undefined;openedBindingHistory=undefined;bindingDetail.hidden=true;}
  }else{++bindingSeq;openedBindingCurve=undefined;openedBindingHistory=undefined;bindingDetail.hidden=true;}
  sync();
 }

 function sync(){
  const busy=o.isBusy();
  defaultBasis.disabled=busy;defaultAmount.disabled=busy;defaultFromStart.disabled=busy||defaultHeadHasEffectiveAt;
  defaultStability.disabled(busy);
  defaultEffective.disabled=busy;defaultReason.disabled=busy;defaultRecordBtn.disabled=busy;
  bindingModeSelect.disabled=busy;bindingProductSelect.disabled=busy;bindingFromStart.disabled=busy||bindingHeadHasEffectiveAt;
  bindingEffective.disabled=busy;bindingReason.disabled=busy;bindingRecordBtn.disabled=busy;
 }

 function refresh(){
  if(!loaded)return;
  renderDefaultsGrid();
  renderBindingsGrid();
  if(openedDefaultCurve&&openedDefaultHistory)renderDefaultHistory(openedDefaultCurve,openedDefaultHistory);
  if(openedBindingCurve&&openedBindingHistory)renderBindingHistory(openedBindingCurve,openedBindingHistory);
 }

 function reset(){
  ++loadSeq;++defaultSeq;++bindingSeq;
  loaded=false;catalogId='';curves=[];products=[];
  defaultStatesByKey=new Map();bindingStatesByKey=new Map();
  defaultSetup=undefined;bindingSetup=undefined;
  openedDefaultCurve=undefined;openedDefaultHistory=undefined;
  openedBindingCurve=undefined;openedBindingHistory=undefined;
  pendingDefault=undefined;pendingBinding=undefined;
  defaultHeadHasEffectiveAt=false;bindingHeadHasEffectiveAt=false;
  defaultInstant.clear();bindingInstant.clear();
  defaultStability.set();
  defaultsListHost.replaceChildren();defaultDetail.hidden=true;defaultsEmpty.hidden=true;
  bindingsListHost.replaceChildren();bindingDetail.hidden=true;bindingsEmpty.hidden=true;
  defaultError.hidden=true;bindingError.hidden=true;
 }

 return {element,load,sync,refresh,reset,contextChanged:()=>{++loadSeq;loaded=false;pendingDefault=undefined;pendingBinding=undefined;}};
}
