import {emptyGridLayout,renderDataGrid,type GridLayout} from './data-grid.js';
import {auditDetails,fxCashFixingLabel,fxTableStandingLabel} from './display-labels.js';
import {priceUnit} from './desk-model.js';
import {displayDate,friendly} from './market-view.js';
import {zonedField} from './user-time.js';
import {refreshUserTimes,userTime} from './user-time-display.js';
import {reportingDefaultNote,reportingDefaultStart,type OfferedReportingDefault} from './reporting-fx-default.js';

type Api=<T>(path:string,body?:unknown)=>Promise<T>;

export type FxCurrencyOption={code:string;displayCode:string;name:string;minorUnits:number;reference:{code:string;revision:{catalogId:string;revisionId:string}}};
export type FxQuantityOption={code:string;commodity:string;unitCode:string;unitSymbol:string;dimension:string;name:string};
export type FxRateCurveOption={definitionRevisionId:string;code:string;currencyCode:string;currencyLabel:string;interpolationPolicy:string};
export type FxTableEntry={baseCurrency:string;quoteCurrency:string;valueDate:string;rate:string;isSpot:boolean};
export type FxTableRecord={
 tableId:string;id:string;code:string;name:string;revision:number;previousId:string|null;
 referenceCatalogId:string;referenceRevisionId:string;spotDate:string;
 interpolationPolicy:string;extrapolationPolicy:string;effectiveAt:string;knownAt:string;reason:string;
 // In the view read: the revision in force at its valuation time, one the revision in force replaced, or one effective after it.
 standing:'in_force'|'superseded'|'effective_later';
 entries:FxTableEntry[];
};
// A calculation offers only the revision of each table in force in the view; the server refuses any other.
const inForce=(tables:FxTableRecord[])=>tables.filter(t=>t.standing==='in_force');
export type FxFixingRecord={
 observationId:string;firstObservationId:string;correctsObservationId:string|null;
 anchorAt:string;publishedAt:string;knownAt:string;value:string;sourceEventId:string;sourceRevisionId:string;
};
export type FxCurveRecord={
 definitionRevisionId:string;code:string;referenceCatalogId:string;referenceRevisionId:string;
 baseCurrency:string;quoteCurrency:string;spotSeriesId:string;sourceCode:string;
 baseRateCurveCode:string;quoteRateCurveCode:string;spotLag:number;
 sourceClockCode?:string;settlementClockCode?:string;
 anchorTime:string;releaseTime:string;settlementTime:string;fixingPolicy?:string;
 fixings:FxFixingRecord[];
};
export type CurrencyDiscountDefaultRecord={
 id:string;definitionRevisionId:string;referenceCatalogId:string;referenceRevisionId:string;
 currencyCode:string;curveCode:string;effectiveAt:string;knownAt:string;publicationOrder:number;active:boolean;
 status?:'active'|'scheduled'|'superseded';
};
export type FxWorkspacePayload={
 context:{effectiveOn:string;knownAt:string;knowledgeMode?:string;contextId:string|null};
 // Whether the read is working data; a historical view or a stated cutoff offers no write.
 working:boolean;
 referenceRevision:{catalogId:string;revisionId:string};
 definitionRevision:{catalogId:string;revisionId:string};
 currencies:FxCurrencyOption[];
 quantities:FxQuantityOption[];
 rateCurves:FxRateCurveOption[];
 fxTables:FxTableRecord[];
 reportingDefault?:OfferedReportingDefault;
 fxCurves:FxCurveRecord[];
 currencyDiscountDefaults:CurrencyDiscountDefaultRecord[];
 policies:{
  numerical:string;currentPv:string;
  interpolation:{id:string;label:string}[];
  extrapolation:{id:string;label:string}[];
  bumpConventions:{id:string;label:string}[];
 };
 permissions:{canWriteTables:boolean;canImportFixings:boolean;canSealDefaults:boolean};
};

type ConvertLeg={baseCurrency:string;quoteCurrency:string;inverse:boolean;valueDate?:string;rateDecimal?:string;rateNumerator?:string;rateDenominator?:string};
type ConvertResult={
 status:'converted'|'path_selection_required'|'no_path';
 mode?:'money'|'price';
 sourceAmount?:string;targetAmount?:string;sourcePrice?:string;targetPrice?:string;
 sourceCurrency:string;targetCurrency:string;valueDate:string;
 factorDecimal?:string;factorNumerator?:string;factorDenominator?:string;
 targetNumerator?:string;targetDenominator?:string;
 sourceQuantity?:string;sourceMultiplier?:string;targetQuantity?:string;targetMultiplier?:string;
 legs?:ConvertLeg[];
 suggestedPaths?:{legs:ConvertLeg[]}[];
};
type TablePathsResult={
 tableId:string;revision:number;
 referenceRevision:{catalogId:string;revisionId:string};
 reportingCurrency:string;
 pathsByCurrency:{currencyCode:string;suggestedPaths:{legs:ConvertLeg[]}[]}[];
};

type DatedCashResult={
 code:string;revision:number;spotDate:string;reportingCurrency:string;numericalPolicy:string;
 totalError:string|null;totalForwardNominal:string|null;totalSpotCurrent:string|null;
 items:{id:string;paymentDate:string;nativeAmount:string;nativeCurrency:string;forwardNominalAmount:string|null;spotCurrentAmount:string|null;reportingCurrency:string;forwardRate:string|null;spotRate:string|null;unavailableReason:string|null}[];
};

export type FxWorkspaceOptions={
 api:Api;
 zone:()=>string;
 busy:()=>boolean;
 act:(work:()=>Promise<void>)=>Promise<void>;
 snapshotId:()=>string|null;
};

const policyLabel=(list:{id:string;label:string}[],id:string)=>list.find(p=>p.id===id)?.label??friendly(id);
const el=<K extends keyof HTMLElementTagNameMap>(tag:K,text?:string,cls?:string)=>{
 const n=document.createElement(tag);
 if(text!==undefined)n.textContent=text;
 if(cls)n.className=cls;
 return n;
};
const field=(caption:string,control:HTMLElement)=>{const label=el('label',caption);label.append(control);return label;};
const actions=(...buttons:HTMLButtonElement[])=>{const box=el('div',undefined,'exchange-intake-action-box');box.append(...buttons);return box;};
const uuid=()=>crypto.randomUUID?crypto.randomUUID():'xxxxxxxx-xxxx-4xxx-yxxx-xxxxxxxxxxxx'.replace(/[xy]/g,c=>{
 const r=Math.random()*16|0;return (c==='x'?r:(r&3)|8).toString(16);
});

type FxTab='tables'|'curves'|'defaults'|'dated-cash';

export function setupFxWorkspace(host:HTMLElement,o:FxWorkspaceOptions){
 let epoch=0;
 let data:FxWorkspacePayload|null=null;
 // The read refused because no market date was chosen: a choice to make, not a failure.
 let undated=false;
 // The snapshot the shown workspace was read at. Its calculations run in that same view: at the snapshot's time under
 // the workspace's knowledge cutoff, so they use the FX table revisions it lists as in force.
 let snapshot:string|null=null;
 const view=(ws:FxWorkspacePayload)=>({...(snapshot?{snapshotId:snapshot}:{}),effectiveOn:ws.context.effectiveOn,knownAt:ws.context.knownAt,knowledgeMode:'at'});
 let activeTab:FxTab='tables';
 let selectedTableKey:string|null=null;
 let selectedCurveKey:string|null=null;
 const pendingRequests=new Map<string,{fingerprint:string;requestId:string}>();
 const layouts:Record<string,GridLayout>={};
 const layout=(key:string)=>layouts[key]??emptyGridLayout();

 function beginRequest(slot:string,payloadWithoutId:unknown):string{
  const fingerprint=JSON.stringify(payloadWithoutId);
  const prior=pendingRequests.get(slot);
  if(prior&&prior.fingerprint===fingerprint)return prior.requestId;
  const requestId=uuid();
  pendingRequests.set(slot,{fingerprint,requestId});
  return requestId;
 }
 function settleRequest(slot:string,error?:unknown){
  if(!error){pendingRequests.delete(slot);return;}
  const e=error as {status?:number;code?:string};
  // Preserve requestId across 503 / unknown outcomes so retries receive D238 first-outcome replay.
  const ambiguous=e?.code==='fx_outcome_unknown'||e?.status===503||e?.status===undefined;
  if(!ambiguous)pendingRequests.delete(slot);
 }

 // The page shares the layout of the other Markets workspaces (exchange intake, ISO markets).
 const root=el('div',undefined,'exchange-intake');
 const tabs=el('div',undefined,'page-tabs exchange-intake-tabs');
 tabs.setAttribute('role','tablist');
 const status=el('p','','exchange-intake-message');
 status.setAttribute('role','status');
 const body=el('div',undefined,'exchange-intake-body');
 body.dataset.fx='tab-view';
 root.append(tabs,status,body);
 host.replaceChildren(root);

 const tabDefs:[FxTab,string][]=[
  ['tables','FX tables & converter'],
  ['curves','FX CIP curves & fixings'],
  ['defaults','Currency discount defaults'],
  ['dated-cash','Dated cash FX'],
 ];
 const tabButtons=new Map<FxTab,HTMLButtonElement>();
 for(const [id,label] of tabDefs){
  const btn=el('button',label,'side-panel-tab');
  btn.type='button';btn.setAttribute('role','tab');btn.dataset.fxTab=id;
  btn.onclick=()=>{activeTab=id;render();};
  tabButtons.set(id,btn);
  tabs.append(btn);
 }

 const ccyDisplay=(code:string)=>{
  const found=data?.currencies.find(c=>c.code===code);
  return found?found.displayCode:friendly(code);
 };
 const ccyOptionText=(c:FxCurrencyOption)=>`${c.displayCode} · ${c.name}`;
 const unitLabel=(currency:string,quantity?:string,multiplier?:string)=>priceUnit({currency:ccyDisplay(currency),
  unit:data?.quantities.find(q=>q.code===quantity)?.unitSymbol??friendly(quantity??''),quoteMultiplier:multiplier});
 const fillCurrencySelect=(select:HTMLSelectElement,selected?:string)=>{
  select.replaceChildren(...(data?.currencies??[]).map(c=>new Option(ccyOptionText(c),c.code,false,c.code===selected)));
 };
 const makeZonedField=(labelText:string,dataFx:string)=>{
  const label=el('label',labelText);
  const input=el('input'); input.dataset.fx=dataFx;
  label.append(input);
  const control=zonedField(input,o.zone,o.api,{allowNow:true});
  return {label,input,control};
 };
 const latestTables=(tables:FxTableRecord[])=>{
  const byId=new Map<string,FxTableRecord>();
  for(const t of tables){
   const cur=byId.get(t.tableId);
   if(!cur||t.revision>cur.revision)byId.set(t.tableId,t);
  }
  return [...byId.values()].sort((a,b)=>a.code.localeCompare(b.code));
 };

 function renderTabs(){
  for(const [id,btn] of tabButtons)btn.setAttribute('aria-selected',String(id===activeTab));
 }

 function render(){
  renderTabs();
  body.replaceChildren();
  if(!data){
   body.append(el('p',undated?'Choose a market close in the header to read FX markets.':'Load FX markets to inspect tables, CIP curves, currency discount defaults and conversions.',undated?'fx-note':'exchange-intake-empty'));
   return;
  }
  if(!data.working)body.append(el('p','This view is read-only. Return to working data to record FX tables, fixings or currency discount defaults.','fx-note'));
  if(activeTab==='tables')renderTablesTab(data);
  else if(activeTab==='curves')renderCurvesTab(data);
  else if(activeTab==='defaults')renderDefaultsTab(data);
  else renderDatedCashTab(data);
  refreshUserTimes(host,o.zone());
 }

 function renderTablesTab(ws:FxWorkspacePayload){
  const latest=latestTables(ws.fxTables),usable=inForce(ws.fxTables);
  const first=usable[0]??latest[0];
  if(!first)selectedTableKey=null;
  else if(!selectedTableKey||!ws.fxTables.some(t=>`${t.tableId}:${t.revision}`===selectedTableKey))
   selectedTableKey=`${first.tableId}:${first.revision}`;

  // 1. FX Tables Grid
  const listCard=el('section',undefined,'exchange-intake-table');
  listCard.append(el('h4','FX spot and forward tables'));
  const gridHost=el('div');
  if(!ws.fxTables.length){
   gridHost.append(el('p','No FX tables recorded in this knowledge view.','exchange-intake-empty'));
  }else{
   const tableKeys=ws.fxTables.map(t=>`${t.tableId}:${t.revision}`);
   const rows=ws.fxTables.map(t=>{
    const pairs=new Set(t.entries.map(e=>`${ccyDisplay(e.baseCurrency)}/${ccyDisplay(e.quoteCurrency)}`));
    return [
     t.name,
     `Rev ${t.revision}`,
     fxTableStandingLabel(t.standing),
     displayDate(t.spotDate),
     String(pairs.size),
     String(t.entries.length),
     policyLabel(ws.policies.interpolation,t.interpolationPolicy),
     policyLabel(ws.policies.extrapolation,t.extrapolationPolicy),
     userTime(t.effectiveAt,o.zone()),
    ];
   });
   renderDataGrid(gridHost,'fx-tables-grid','fx',
    ['Table','Revision','Standing','Spot date','Pairs','Pillars','Interpolation','Extrapolation','Effective time'],
    rows,[4,5],o.busy,{
     keys:['table','revision','standing','spotDate','pairs','pillars','interpolation','extrapolation','effectiveAt'],rowKeys:tableKeys,layout:layout('fx-tables-grid'),onLayout:v=>{layouts['fx-tables-grid']=v;},
     onRowOpen:i=>{selectedTableKey=tableKeys[i];render();},
     onRowSelect:i=>{selectedTableKey=tableKeys[i];render();},
    });
  }
  listCard.append(gridHost);
  body.append(listCard);

  // 2. Selected Table Detail
  const selected=ws.fxTables.find(t=>`${t.tableId}:${t.revision}`===selectedTableKey)??null;
  if(selected){
   const detail=el('section',undefined,'exchange-intake-detail');
   detail.append(el('h3',`${selected.name} · Revision ${selected.revision}`));
   const ratesHost=el('div');
   const rateKeys=selected.entries.map(e=>`${e.baseCurrency}:${e.quoteCurrency}:${e.valueDate}`);
   renderDataGrid(ratesHost,'fx-table-rates-grid','fx',
    ['Pair','Value date','Rate','Tenor type'],
    selected.entries.map(e=>[
     `${ccyDisplay(e.baseCurrency)}/${ccyDisplay(e.quoteCurrency)}`,
     displayDate(e.valueDate),
     e.rate,
     e.isSpot?'Spot':'Forward',
    ]),[2],o.busy,{keys:['pair','valueDate','rate','tenor'],rowKeys:rateKeys,layout:layout('fx-table-rates-grid'),onLayout:v=>{layouts['fx-table-rates-grid']=v;}});
   detail.append(ratesHost,auditDetails('Audit & technical details',[
    ['Table code',selected.code],
    ['Table ID',selected.tableId],
    ['Revision ID',selected.id],
    ['Reference revision',`${selected.referenceCatalogId} / ${selected.referenceRevisionId}`],
    ['Known at',userTime(selected.knownAt,o.zone())],
    ['Reason',selected.reason],
   ]));
   body.append(detail);
  }

  // 3. Currency & Unit Price Converter (backend-computed via POST /api/fx/tables/convert)
  const convCard=el('section',undefined,'exchange-intake-form');
  convCard.append(el('h4','Currency and unit price converter'));
  const convForm=el('div',undefined,'exchange-intake-fields');
  const tblSel=el('select'); tblSel.dataset.fx='convert-table';
  // The converter starts on the revision opened in the list only when it is in force; otherwise nothing is chosen.
  const convTable=usable.find(t=>`${t.tableId}:${t.revision}`===selectedTableKey);
  if(!usable.length)tblSel.add(new Option('No FX tables available',''));
  else{
   tblSel.add(new Option('Choose an FX table…','',!convTable,!convTable));
   for(const t of usable)tblSel.add(new Option(`${t.name} (Rev ${t.revision} · spot ${displayDate(t.spotDate)})`,`${t.tableId}:${t.revision}`,false,t===convTable));
  }
  const modeSel=el('select'); modeSel.dataset.fx='convert-mode';
  modeSel.add(new Option('Money amount','money'));
  modeSel.add(new Option('Unit price (currency + unit + multiplier)','price'));
  const valDate=el('input'); valDate.type='date'; valDate.dataset.fx='convert-date';
  valDate.value=convTable?.spotDate??ws.context.effectiveOn;
  const srcCcy=el('select'); srcCcy.dataset.fx='convert-src-ccy'; fillCurrencySelect(srcCcy,ws.currencies[0]?.code);
  const dstCcy=el('select'); dstCcy.dataset.fx='convert-dst-ccy'; fillCurrencySelect(dstCcy,ws.currencies[1]?.code??ws.currencies[0]?.code);
  const valueInput=el('input'); valueInput.type='text'; valueInput.inputMode='decimal'; valueInput.dataset.fx='convert-value'; valueInput.placeholder='e.g. 1000 or 3.45';

  const unitRow=el('div',undefined,'exchange-intake-fields'); unitRow.hidden=true;
  const srcQty=el('select'); srcQty.dataset.fx='convert-src-qty';
  const dstQty=el('select'); dstQty.dataset.fx='convert-dst-qty';
  for(const q of ws.quantities){
   srcQty.add(new Option(`${q.unitSymbol} · ${q.name}`,q.code));
   dstQty.add(new Option(`${q.unitSymbol} · ${q.name}`,q.code));
  }
  const srcMult=el('input'); srcMult.type='text'; srcMult.inputMode='decimal'; srcMult.dataset.fx='convert-src-mult';
  const dstMult=el('input'); dstMult.type='text'; dstMult.inputMode='decimal'; dstMult.dataset.fx='convert-dst-mult';
  for(const m of [srcMult,dstMult])m.placeholder='1, or 0.01 for pence/cents';
  unitRow.append(field('Source unit',srcQty),field('Source multiplier',srcMult),field('Target unit',dstQty),field('Target multiplier',dstMult));
  modeSel.onchange=()=>{unitRow.hidden=modeSel.value!=='price';};

  convForm.append(field('FX table',tblSel),field('Mode',modeSel),field('Value date',valDate),field('From currency',srcCcy),field('To currency',dstCcy),field('Amount or price',valueInput));
  const convBtn=el('button','Convert'); convBtn.type='button'; convBtn.dataset.fx='convert-run';
  const convOut=el('div',undefined,'fx-stack'); convOut.dataset.fx='convert-output';

  async function runConvert(explicitLegs?:ConvertLeg[]){
   const version=epoch;
   if(!tblSel.value)throw Error('Select an FX table first.');
   const [tableId,revText]=tblSel.value.split(':');
   const val=valueInput.value.trim();
   if(!val)throw Error('Enter a numeric amount or price.');
   const payload:Record<string,unknown>={
    tableId,revision:Number(revText),valueDate:valDate.value,
    sourceCurrency:srcCcy.value,targetCurrency:dstCcy.value,
    ...(modeSel.value==='money'?{amount:val,numericalPolicy:ws.policies.numerical}:{price:val,sourceQuantity:srcQty.value,sourceMultiplier:srcMult.value.trim(),targetQuantity:dstQty.value,targetMultiplier:dstMult.value.trim()}),
    ...(explicitLegs?{legs:explicitLegs}:{useUniqueSuggestedPath:true}),
    ...view(ws),
   };
   const res=await o.api<ConvertResult>('fx/tables/convert',payload);
   if(version!==epoch)return;
   convOut.replaceChildren();
   if(res.status==='no_path'){
    convOut.append(el('p',`No direct, inverse or two-leg path connects ${ccyDisplay(res.sourceCurrency)} to ${ccyDisplay(res.targetCurrency)} in this table.`,'exchange-intake-note'));
    return;
   }
   if(res.status==='path_selection_required'&&res.suggestedPaths?.length){
    convOut.append(el('p','Multiple triangulation paths exist. Select the exact path to apply:','exchange-intake-note'));
    const choices=actions();
    for(const candidate of res.suggestedPaths){
     const label=candidate.legs.map(l=>`${ccyDisplay(l.baseCurrency)}/${ccyDisplay(l.quoteCurrency)}${l.inverse?' (inverse)':''}`).join(' → ');
     const pick=el('button',label,'secondary'); pick.type='button';
     pick.onclick=()=>void o.act(()=>runConvert(candidate.legs));
     choices.append(pick);
    }
    convOut.append(choices);
    return;
   }
   const resultText=res.mode==='money'
    ?`${res.sourceAmount} ${ccyDisplay(res.sourceCurrency)} = ${res.targetAmount} ${ccyDisplay(res.targetCurrency)}`
    :`${res.sourcePrice} ${unitLabel(res.sourceCurrency,res.sourceQuantity,res.sourceMultiplier)} → ${res.targetPrice} ${unitLabel(res.targetCurrency,res.targetQuantity,res.targetMultiplier)}`;
   const summary=el('p',resultText,'fx-convert-result');
   convOut.append(summary,el('p',`Effective FX factor: ${res.factorDecimal} (value date ${displayDate(res.valueDate)})`,'exchange-intake-note'));
   if(res.legs?.length){
    const ul=el('ul');
    for(const leg of res.legs)ul.append(el('li',`${ccyDisplay(leg.baseCurrency)}/${ccyDisplay(leg.quoteCurrency)}${leg.inverse?' (inverse)':''}: ${leg.rateDecimal}`));
    convOut.append(ul);
   }
  }
  convBtn.onclick=()=>void o.act(()=>runConvert());
  convCard.append(convForm,unitRow,actions(convBtn),convOut);
  body.append(convCard);

  // 4. Create / Update FX Table Form
  if(ws.permissions.canWriteTables){
   const editor=el('section',undefined,'exchange-intake-form');
   editor.append(el('h4','Record or revise FX table'));
   const form=el('div',undefined,'exchange-intake-fields');
   const codeIn=el('input'); codeIn.type='text'; codeIn.dataset.fx='table-code'; codeIn.placeholder='e.g. desk_fx_eod';
   const nameIn=el('input'); nameIn.type='text'; nameIn.dataset.fx='table-name'; nameIn.placeholder='Desk FX Table';
   const spotIn=el('input'); spotIn.type='date'; spotIn.dataset.fx='table-spot'; spotIn.value=ws.context.effectiveOn;
   const {label:effLabel,control:effCtl}=makeZonedField('Effective time','table-effective');
   const interpSel=el('select'); interpSel.dataset.fx='table-interp';
   for(const p of ws.policies.interpolation)interpSel.add(new Option(p.label,p.id));
   const extrapSel=el('select'); extrapSel.dataset.fx='table-extrap';
   for(const p of ws.policies.extrapolation)extrapSel.add(new Option(p.label,p.id));
   const reasonIn=el('input'); reasonIn.type='text'; reasonIn.dataset.fx='table-reason'; reasonIn.placeholder='Reason for revision';
   const entryMode=el('select'); entryMode.dataset.fx='table-entry-mode';
   entryMode.add(new Option('Structured rate rows','rows'));
   entryMode.add(new Option('CSV import (paste or file)','csv'));

   form.append(field('Table code',codeIn),field('Table name',nameIn),field('Spot date',spotIn),field('Interpolation policy',interpSel),field('Extrapolation policy',extrapSel),field('Input format',entryMode),field('Reason',reasonIn),effLabel);

   // Structured rows container
   const rowsBox=el('div',undefined,'fx-stack');
   type RowRef={base:HTMLSelectElement;quote:HTMLSelectElement;date:HTMLInputElement;rate:HTMLInputElement;tenor:HTMLSelectElement};
   const rowRefs:RowRef[]=[];
   function addRow(init?:Partial<FxTableEntry>){
    const row=el('div',undefined,'exchange-intake-fields fx-rate-row');
    const base=el('select'); fillCurrencySelect(base,init?.baseCurrency??ws.currencies[0]?.code);
    const quote=el('select'); fillCurrencySelect(quote,init?.quoteCurrency??ws.currencies[1]?.code??ws.currencies[0]?.code);
    const date=el('input'); date.type='date'; date.value=init?.valueDate??spotIn.value;
    const rate=el('input'); rate.type='text'; rate.inputMode='decimal'; rate.value=init?.rate??'';
    const tenor=el('select');
    tenor.add(new Option('Spot','spot',false,init?.isSpot??true));
    tenor.add(new Option('Forward','forward',false,init?.isSpot===false));
    const del=el('button','Remove','secondary'); del.type='button';
    const ref:RowRef={base,quote,date,rate,tenor};
    del.onclick=()=>{const i=rowRefs.indexOf(ref);if(i>=0)rowRefs.splice(i,1);row.remove();};
    row.append(field('Base currency',base),field('Quote currency',quote),field('Value date',date),field('Rate',rate),field('Tenor type',tenor),del);
    rowRefs.push(ref);
    rowsBox.append(row);
   }
   addRow();
   const addRowBtn=el('button','Add rate row','secondary'); addRowBtn.type='button'; addRowBtn.onclick=()=>addRow();
   const addRowBox=actions(addRowBtn);

   // CSV import section (raw CSV posted straight to backend FxObservedTable.ParseCsv)
   const csvSection=el('div',undefined,'fx-stack'); csvSection.hidden=true;
   const csvHelp=el('p','Columns: pair,value_date,rate,is_spot (or base_currency,quote_currency,value_date,rate,is_spot).','exchange-intake-note');
   const csvFile=el('input'); csvFile.type='file'; csvFile.accept='.csv,text/csv';
   const csvArea=el('textarea'); csvArea.rows=5; csvArea.dataset.fx='table-csv';
   csvArea.placeholder='pair,value_date,rate,is_spot\nEUR/USD,2026-11-05,1.10,spot\nUSD/CAD,2026-11-05,1.38,spot';
   csvFile.onchange=async()=>{const version=epoch;const f=csvFile.files?.[0];if(!f)return;const text=await f.text();if(version===epoch)csvArea.value=text;};
   csvSection.append(csvHelp,field('CSV file',csvFile),field('CSV rows',csvArea));
   entryMode.onchange=()=>{rowsBox.hidden=addRowBox.hidden=entryMode.value!=='rows';csvSection.hidden=entryMode.value!=='csv';};

   const saveBtn=el('button','Save FX table'); saveBtn.type='button'; saveBtn.dataset.fx='table-save';
   saveBtn.onclick=()=>void o.act(async()=>{
    const version=epoch;
    const code=codeIn.value.trim(),name=nameIn.value.trim(),reason=reasonIn.value.trim();
    if(!code||!name||!reason||!spotIn.value)throw Error('Enter table code, name, spot date and reason.');
    const effectiveAt=await effCtl.instant();
    if(version!==epoch)return;
    const existingHead=latest.find(t=>t.code===code)?.revision??0;
    const baseWithoutId={
     code,name,expectedRevision:existingHead,
     referenceCatalogId:ws.referenceRevision.catalogId,referenceRevisionId:ws.referenceRevision.revisionId,
     spotDate:spotIn.value,interpolationPolicy:interpSel.value,extrapolationPolicy:extrapSel.value,
     effectiveAt,reason,
     ...(entryMode.value==='csv'
      ?{entries:[],csv:csvArea.value}
      :{entries:rowRefs.map(r=>({baseCurrency:r.base.value,quoteCurrency:r.quote.value,valueDate:r.date.value,rate:r.rate.value.trim(),isSpot:r.tenor.value==='spot'}))}),
    };
    const requestId=beginRequest('table-save',baseWithoutId);
    try{
     const saved=await o.api<{tableId:string;revision:number;changed:boolean}>('fx/tables/save',{requestId,...baseWithoutId});
     settleRequest('table-save');
     if(version!==epoch)return;
     selectedTableKey=`${saved.tableId}:${saved.revision}`;
     status.textContent=saved.changed?`Saved FX table ${name} (revision ${saved.revision}).`:`FX table ${name} revision ${saved.revision} already recorded.`;
     await load();
    }catch(error){
     settleRequest('table-save',error);
     throw error;
    }
   });
   editor.append(form,rowsBox,addRowBox,csvSection,actions(saveBtn));
   body.append(editor);
  }
 }

 function renderCurvesTab(ws:FxWorkspacePayload){
  if(!ws.fxCurves.length)selectedCurveKey=null;
  else if(!selectedCurveKey||!ws.fxCurves.some(c=>`${c.definitionRevisionId}:${c.code}`===selectedCurveKey))
   selectedCurveKey=`${ws.fxCurves[0].definitionRevisionId}:${ws.fxCurves[0].code}`;
  const card=el('section',undefined,'exchange-intake-table');
  card.append(el('h4','Covered interest parity FX curves'));
  const hostGrid=el('div');
  if(!ws.fxCurves.length){
   hostGrid.append(el('p','No FX CIP curves defined in this market revision.','exchange-intake-empty'));
  }else{
   const curveKeys=ws.fxCurves.map(c=>`${c.definitionRevisionId}:${c.code}`);
   renderDataGrid(hostGrid,'fx-curves-grid','fx',
    ['Curve','Pair','Base rate curve','Quote rate curve','Spot lag','Source','Anchor / Release','Cash fixing','Latest fixing'],
    ws.fxCurves.map(c=>[
     friendly(c.code),
     `${ccyDisplay(c.baseCurrency)}/${ccyDisplay(c.quoteCurrency)}`,
     friendly(c.baseRateCurveCode),
     friendly(c.quoteRateCurveCode),
     `T+${c.spotLag}`,
     friendly(c.sourceCode),
     `${c.anchorTime} / ${c.releaseTime}${c.sourceClockCode?` · ${friendly(c.sourceClockCode)}`:''}`,
     fxCashFixingLabel(c.fixingPolicy),
     c.fixings[0]?.value??'No fixing',
    ]),[],o.busy,{
     keys:['curve','pair','baseRateCurve','quoteRateCurve','spotLag','source','anchorRelease','cashFixing','latestFixing'],rowKeys:curveKeys,layout:layout('fx-curves-grid'),onLayout:v=>{layouts['fx-curves-grid']=v;},
     onRowOpen:i=>{selectedCurveKey=curveKeys[i];render();},
     onRowSelect:i=>{selectedCurveKey=curveKeys[i];render();},
    });
  }
  card.append(hostGrid);
  body.append(card);

  const selected=ws.fxCurves.find(c=>`${c.definitionRevisionId}:${c.code}`===selectedCurveKey)??null;
  if(selected){
   const fixCard=el('section',undefined,'exchange-intake-detail');
   fixCard.append(el('h3',`${friendly(selected.code)} (${ccyDisplay(selected.baseCurrency)}/${ccyDisplay(selected.quoteCurrency)}) fixings`));
   const fixHost=el('div');
   if(!selected.fixings.length){
    fixHost.append(el('p','No fixings recorded for this FX curve in the selected knowledge view.','exchange-intake-empty'));
   }else{
    renderDataGrid(fixHost,'fx-fixings-grid','fx',
     ['Anchor time','Published time','Known time','Value','Source event','Revision'],
     selected.fixings.map(f=>[
      userTime(f.anchorAt,o.zone()),userTime(f.publishedAt,o.zone()),userTime(f.knownAt,o.zone()),
      f.value,f.sourceEventId,f.sourceRevisionId,
     ]),[3],o.busy,{keys:['anchorAt','publishedAt','knownAt','value','sourceEvent','sourceRevision'],rowKeys:selected.fixings.map(f=>f.observationId),layout:layout('fx-fixings-grid'),onLayout:v=>{layouts['fx-fixings-grid']=v;}});
   }
   fixCard.append(fixHost);

   if(ws.permissions.canImportFixings){
    const form=el('div',undefined,'exchange-intake-fields');
    const {label:anchorLbl,control:anchorCtl}=makeZonedField('Anchor time','fixing-anchor');
    const {label:pubLbl,control:pubCtl}=makeZonedField('Published time','fixing-published');
    const valIn=el('input'); valIn.type='text'; valIn.inputMode='decimal'; valIn.dataset.fx='fixing-value';
    const evIn=el('input'); evIn.type='text'; evIn.dataset.fx='fixing-event'; evIn.placeholder='e.g. eur-usd-2026-11-05';
    const revIn=el('input'); revIn.type='text'; revIn.dataset.fx='fixing-rev'; revIn.value='1';
    const corrSel=el('select'); corrSel.dataset.fx='fixing-corrects';
    corrSel.add(new Option('New fixing',''));
    for(const f of selected.fixings)corrSel.add(new Option(`${f.sourceEventId} (${f.value})`,f.observationId));
    form.append(anchorLbl,pubLbl,field('Fixing rate',valIn),field('Source event reference',evIn),field('Source revision',revIn),field('Corrects prior fixing',corrSel));
    const btn=el('button','Record FX fixing'); btn.type='button'; btn.dataset.fx='fixing-save';
    btn.onclick=()=>void o.act(async()=>{
     const version=epoch;
     const anchorAt=await anchorCtl.instant(),publishedAt=await pubCtl.instant();
     if(version!==epoch)return;
     const payloadWithoutId={
      definitionRevisionId:selected.definitionRevisionId,curveCode:selected.code,
      anchorAt,publishedAt,value:valIn.value.trim(),sourceEventId:evIn.value.trim(),
      sourceRevisionId:revIn.value.trim(),correctsObservationId:corrSel.value||null,
     };
     const requestId=beginRequest('fixing-save',payloadWithoutId);
     try{
      const res=await o.api<{changed:boolean;value:string}>('fx/fixings/record',{requestId,...payloadWithoutId});
      settleRequest('fixing-save');
      if(version!==epoch)return;
      status.textContent=res.changed?`Recorded FX fixing ${res.value} for ${friendly(selected.code)}.`:`FX fixing ${res.value} already recorded.`;
      await load();
     }catch(error){
      settleRequest('fixing-save',error);
      throw error;
     }
    });
    fixCard.append(el('h4','Record fixing release'),form,actions(btn));
   }
   body.append(fixCard);
  }
 }

 function renderDefaultsTab(ws:FxWorkspacePayload){
  const card=el('section',undefined,'exchange-intake-table');
  card.append(el('h4','Currency discount curve defaults'));
  const gridHost=el('div');
  if(!ws.currencyDiscountDefaults.length){
   gridHost.append(el('p','No currency discount defaults configured in this knowledge view.','exchange-intake-empty'));
  }else{
   renderDataGrid(gridHost,'fx-discount-defaults-grid','fx',
    ['Currency','Discount rate curve','Effective time','Known time','Status'],
    ws.currencyDiscountDefaults.map(d=>[
     ccyDisplay(d.currencyCode),
     friendly(d.curveCode),
     userTime(d.effectiveAt,o.zone()),
     userTime(d.knownAt,o.zone()),
     d.status==='scheduled'?'Scheduled':d.active?'Active':'Superseded',
    ]),[],o.busy,{keys:['currency','curve','effectiveAt','knownAt','status'],rowKeys:ws.currencyDiscountDefaults.map(d=>d.id),layout:layout('fx-discount-defaults-grid'),onLayout:v=>{layouts['fx-discount-defaults-grid']=v;}});
  }
  card.append(gridHost);
  body.append(card);

  if(ws.permissions.canSealDefaults){
   const formCard=el('section',undefined,'exchange-intake-form');
   formCard.append(el('h4','Set currency discount default'));
   const form=el('div',undefined,'exchange-intake-fields');
   const ccySel=el('select'); ccySel.dataset.fx='default-ccy'; fillCurrencySelect(ccySel,ws.currencies[0]?.code);
   const curveSel=el('select'); curveSel.dataset.fx='default-curve';
   function syncRateCurves(){
    const matching=ws.rateCurves.filter(r=>r.currencyCode===ccySel.value);
    curveSel.replaceChildren(...(matching.length
     ?matching.map(r=>new Option(friendly(r.code),`${r.definitionRevisionId}:${r.code}`))
     :[new Option('No rate curves for selected currency','')]));
   }
   ccySel.onchange=syncRateCurves;
   syncRateCurves();
   const {label:effLbl,control:effCtl}=makeZonedField('Effective time','default-effective');
   form.append(field('Currency',ccySel),field('Discount rate curve',curveSel),effLbl);
   const saveBtn=el('button','Save discount default'); saveBtn.type='button'; saveBtn.dataset.fx='default-save';
   saveBtn.onclick=()=>void o.act(async()=>{
    const version=epoch;
    if(!curveSel.value)throw Error('Select a rate curve matching the chosen currency.');
    const [definitionRevisionId,curveCode]=curveSel.value.split(':');
    const effectiveAt=await effCtl.instant();
    if(version!==epoch)return;
    const payloadWithoutId={definitionRevisionId,currencyCode:ccySel.value,curveCode,effectiveAt};
    const requestId=beginRequest('default-save',payloadWithoutId);
    try{
     const res=await o.api<{changed:boolean;currencyCode:string;curveCode:string}>('fx/currency-discount-defaults',{requestId,...payloadWithoutId});
     settleRequest('default-save');
     if(version!==epoch)return;
     status.textContent=res.changed?`Set ${ccyDisplay(res.currencyCode)} discount default to ${friendly(res.curveCode)}.`:`Discount default already recorded.`;
     await load();
    }catch(error){
     settleRequest('default-save',error);
     throw error;
    }
   });
   formCard.append(form,actions(saveBtn));
   body.append(formCard);
  }
 }

 function renderDatedCashTab(ws:FxWorkspacePayload){
  const card=el('section',undefined,'exchange-intake-form');
  card.append(el('h4','Dated cash FX projection'),
   el('p','Projects future nominal cash at payment-date FX forward rates alongside immediate spot-translated current PV. Future nominal cash is never mixed with spot-translated current PV.','exchange-intake-note'));
  const controls=el('div',undefined,'exchange-intake-fields');
  // Both start on the person's saved default where this view offers it, and otherwise on nothing: the projection asks for them.
  const start=reportingDefaultStart(ws.reportingDefault);
  const cashTables=inForce(ws.fxTables);
  const tblSel=el('select'); tblSel.dataset.fx='cash-table'; tblSel.add(new Option(cashTables.length?'Choose an FX table…':'No FX tables available',''));
  for(const t of cashTables)tblSel.add(new Option(`${t.name} (Rev ${t.revision})`,`${t.tableId}:${t.revision}`));
  tblSel.value=start?.table??'';
  const repCcy=el('select'); repCcy.dataset.fx='cash-rep-ccy'; fillCurrencySelect(repCcy); repCcy.add(new Option('Choose a reporting currency…',''),0);
  repCcy.value=start?.currency??'';
  controls.append(field('FX table',tblSel),field('Reporting currency',repCcy));
  const startNote=el('p',reportingDefaultNote(ws.reportingDefault,!!start&&!!tblSel.value&&!!repCcy.value),'field-help'); startNote.dataset.fx='cash-default'; startNote.hidden=!startNote.textContent;
  const itemsHost=el('div',undefined,'fx-stack');
  type ItemRow={id:HTMLInputElement;amount:HTMLInputElement;ccy:HTMLSelectElement;date:HTMLInputElement};
  const items:ItemRow[]=[];
  function addItem(){
   const row=el('div',undefined,'exchange-intake-fields fx-rate-row');
   const id=el('input'); id.type='text'; id.value=`Cash-${items.length+1}`;
   const amount=el('input'); amount.type='text'; amount.inputMode='decimal';
   const ccy=el('select'); fillCurrencySelect(ccy,ws.currencies[1]?.code??ws.currencies[0]?.code);
   const date=el('input'); date.type='date'; date.value=ws.context.effectiveOn;
   const del=el('button','Remove','secondary'); del.type='button';
   const ref:ItemRow={id,amount,ccy,date};
   del.onclick=()=>{const i=items.indexOf(ref);if(i>=0)items.splice(i,1);row.remove();};
   row.append(field('Item',id),field('Amount',amount),field('Currency',ccy),field('Payment date',date),del);
   items.push(ref);
   itemsHost.append(row);
  }
  addItem();
  const addBtn=el('button','Add cash item','secondary'); addBtn.type='button'; addBtn.onclick=()=>addItem();
  const runBtn=el('button','Project dated cash'); runBtn.type='button'; runBtn.dataset.fx='cash-run';
  const outHost=el('div',undefined,'fx-stack'); outHost.dataset.fx='cash-output';
  const chosenPaths=new Map<string,ConvertLeg[]>();
  for(const control of [tblSel,repCcy])control.onchange=()=>{chosenPaths.clear();outHost.replaceChildren();startNote.textContent=reportingDefaultNote(ws.reportingDefault,false);startNote.hidden=!startNote.textContent;};

  async function runDatedCash(){
   const version=epoch;
   if(!tblSel.value||!repCcy.value)throw Error('Choose an FX table and a reporting currency first.');
   const [tableId,revText]=tblSel.value.split(':');
   const table=ws.fxTables.find(t=>t.tableId===tableId&&t.revision===Number(revText));
   if(!table)throw Error('Selected FX table is unavailable.');
   const tableRefRev={catalogId:table.referenceCatalogId,revisionId:table.referenceRevisionId};
   const needed=[...new Set(items.map(i=>i.ccy.value).filter(c=>c!==repCcy.value))];
   const paths:unknown[]=[];
   if(needed.length){
    const suggested=await o.api<TablePathsResult>('fx/tables/paths',{
     tableId,revision:Number(revText),reportingCurrency:repCcy.value,sourceCurrencies:needed,...view(ws),
    });
    if(version!==epoch)return;
    const ambiguous:{currencyCode:string;suggestedPaths:{legs:ConvertLeg[]}[]}[]=[];
    for(const entry of suggested.pathsByCurrency??[]){
     const picked=chosenPaths.get(entry.currencyCode);
     if(picked){
      paths.push({currency:{code:entry.currencyCode,revision:tableRefRev},legs:picked});
     }else if(entry.suggestedPaths.length===1){
      paths.push({currency:{code:entry.currencyCode,revision:tableRefRev},legs:entry.suggestedPaths[0].legs});
     }else if(entry.suggestedPaths.length>1){
      ambiguous.push(entry);
     }
    }
    if(ambiguous.length){
     outHost.replaceChildren(el('p','Multiple triangulation paths exist for dated cash currencies. Select the exact path for each currency:','exchange-intake-note'));
     for(const entry of ambiguous){
      const group=actions();
      group.append(el('strong',`${ccyDisplay(entry.currencyCode)} → ${ccyDisplay(repCcy.value)}: `));
      for(const candidate of entry.suggestedPaths){
       const label=candidate.legs.map(l=>`${ccyDisplay(l.baseCurrency)}/${ccyDisplay(l.quoteCurrency)}${l.inverse?' (inverse)':''}`).join(' → ');
       const pick=el('button',label,'secondary'); pick.type='button';
       pick.onclick=()=>{chosenPaths.set(entry.currencyCode,candidate.legs);void o.act(runDatedCash);};
       group.append(pick);
      }
      outHost.append(group);
     }
     return;
    }
   }
   const res=await o.api<DatedCashResult>('fx/dated-cash',{
    tableId,revision:Number(revText),reportingCurrency:repCcy.value,paths,
    items:items.map(i=>({id:i.id.value.trim(),amount:i.amount.value.trim(),currencyCode:i.ccy.value,paymentDate:i.date.value})),
    numericalPolicy:ws.policies.numerical,...view(ws),
   });
   if(version!==epoch)return;
   outHost.replaceChildren();
   const totalsLine=res.totalError
    ?`Totals unavailable: ${res.totalError}`
    :`Forward nominal total: ${res.totalForwardNominal} ${ccyDisplay(res.reportingCurrency)} · Spot current total: ${res.totalSpotCurrent} ${ccyDisplay(res.reportingCurrency)}`;
   outHost.append(el('p',totalsLine,'fx-convert-result'));
   const tableHost=el('div');
   renderDataGrid(tableHost,'fx-dated-cash-grid','fx',
    ['Item','Payment date','Native amount','Forward FX rate','Forward nominal','Spot FX rate','Spot current','Status'],
    res.items.map(r=>[
     r.id,displayDate(r.paymentDate),`${r.nativeAmount} ${ccyDisplay(r.nativeCurrency)}`,
     r.forwardRate??'—',r.forwardNominalAmount?`${r.forwardNominalAmount} ${ccyDisplay(r.reportingCurrency)}`:'Unavailable',
     r.spotRate??'—',r.spotCurrentAmount?`${r.spotCurrentAmount} ${ccyDisplay(r.reportingCurrency)}`:'Unavailable',
     r.unavailableReason??'Projected',
    ]),[2,3,4,5,6],o.busy,{keys:['item','paymentDate','nativeAmount','forwardRate','forwardNominal','spotRate','spotCurrent','status'],layout:layout('fx-dated-cash-grid'),onLayout:v=>{layouts['fx-dated-cash-grid']=v;}});
   outHost.append(tableHost);
  }
  runBtn.onclick=()=>void o.act(runDatedCash);

  card.append(controls,startNote,itemsHost,actions(addBtn),actions(runBtn),outHost);
  body.append(card);
 }

 async function load(){
  const version=++epoch;
  const snap=o.snapshotId();
  const qs=snap?`?snapshotId=${encodeURIComponent(snap)}`:'';
  let loaded:FxWorkspacePayload|null=null;
  try{loaded=await o.api<FxWorkspacePayload>(`fx/workspace${qs}`);}
  catch(error){if((error as {code?:string})?.code!=='fx_market_date')throw error;}
  if(version!==epoch)return;
  data=loaded;undated=!loaded;snapshot=snap;
  render();
 }

 return{
  load,
  reset(){epoch++;data=null;undated=false;snapshot=null;activeTab='tables';selectedTableKey=null;selectedCurveKey=null;pendingRequests.clear();status.textContent='';body.replaceChildren();},
  refresh(){refreshUserTimes(host,o.zone());},
 };
}
