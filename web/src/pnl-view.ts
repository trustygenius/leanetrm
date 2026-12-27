import {node} from './risk-report-elements.js';
import {prepareAmountDisplay} from './amount-display.js';
import {PendingCommand,actorTransport,type RequestCommand} from './pending-command.js';
import {zonedInput} from './user-time.js';
import {drawReport} from './pnl-report.js';
import {reportVersion,type Report} from './pnl-model.js';
import {reportingDefaultGap,reportingDefaultNote,reportingDefaultStart,type OfferedReportingDefault} from './reporting-fx-default.js';

type ClockChoice={code:string;kind:string;fixedOffsetSeconds:number|null;ianaZone:string|null;tzdbVersion:string|null};
// The price bump of the opening estimates and the agreement they must reach, as a request states them.
type BumpSelection={ticks:number;priceSteps:number|null;absoluteTolerance:string;deltaRelativeTolerance:string;gammaRelativeTolerance:string};
type Bounds={min:number;max:number};
type Policies={accounting:string;attribution:string;volatilityAttribution?:string;volatilityDynamicsChoices?:{id:string;label:string}[];factors:string;pricingPolicy?:unknown;surfaceBoundPricingPolicy?:unknown;factorBump:{offered:BumpSelection;ticks:Bounds;priceSteps:number[]};clockPolicy:string;
 rateAttribution?:string;volatilityAndRateAttribution?:string;ratePolicy?:string;
 configuredFactors?:string;priceSettingsVersion?:string;
 timeModes:{id:string;label:string}[];clocks:ClockChoice[]};
// A date the person can compare: a recorded close of the header's close convention, named by its business day, or a working
// snapshot, named by its instant. A working snapshot has no convention.
type Frame={id:string;at:string;label:string;session:string|null};
type SavedEntry={id:string;name:string;savedAt:string;openingAt:string;closingAt:string;books:string[];tradeSelection:string};
type Shown={report:Report;artifact?:string;name?:string;unsaved?:string};
// convention names the close convention the header has in use, or is null when none is chosen.
type Options={api:<T>(path:string,body?:unknown)=>Promise<T>;act:(work:()=>Promise<void>)=>Promise<void>;busy:()=>boolean;canRun:()=>boolean;identity:()=>string;zone:()=>string;
 convention:()=>string|null;frames:()=>Frame[];selected:()=>string|undefined;scope:()=>{bookIds:string[];portfolioIds:string[];tradeIds:string[]|null};knownAt:()=>string;instant:(at:string)=>string;changed:()=>void};
const oneDay='one_calendar_day_model_decay_v1';
const originalKnowledge='original_endpoints_v1',restatedKnowledge='restated_v1';
// What the server answers when it refuses a save outright. Such a refusal of a first attempt leaves nothing saved.
const refused=(code:string|undefined)=>!!code&&(code.startsWith('pnl_')||code.startsWith('vol_dynamics')||code.startsWith('vol_surface')||code==='access_denied'||code==='request_format');

/** Compare endpoints under original or restated knowledge, then optionally save the exact result. */
export function setupPnlView(host:HTMLElement,o:Options){
 const title=node('div'),controls=node('div'),convention=node('output'),opening=node('select'),closing=node('select'),known=node('input'),priorKnown=node('input'),knowledgeMode=node('select'),timeMode=node('select'),clock=node('select'),
  clockField=node('label','Calendar clock'),run=node('button','Run P&L'),note=node('p');
 // The application's page title names the page; the card says what it does.
 title.className='pnl-intro';title.append(node('p','Compare a prior date with a current date for the selected Risk scope. The result reconciles value and cash, and shows what price Greeks at the prior date explain.'));
 controls.className='pnl-controls';run.type='button';note.setAttribute('role','status');known.type='datetime-local';known.step='1';
 const knownName=()=>'Known as of · '+o.zone(),knownField=node('label',knownName());
 const priorKnownName=()=>'Prior known as of · '+o.zone(),priorKnownField=node('label',priorKnownName());
 priorKnown.type='datetime-local';priorKnown.step='1';priorKnownField.hidden=true;
 knowledgeMode.append(new Option('Restated at one cutoff',restatedKnowledge),new Option('As known at each endpoint',originalKnowledge));
 // The header chooses the close convention. It is stated once here: every recorded close the two pickers list is a business day of it.
 for(const [label,input] of [['Close convention',convention],['Prior date',opening],['Current date',closing],['Knowledge view',knowledgeMode],[priorKnownField,priorKnown],[knownField,known],['Time effect',timeMode],[clockField,clock]] as const){
  const field=typeof label==='string'?node('label',label):label;field.append(input);controls.append(field);
  if(input===opening||input===closing)field.className='pnl-close';else if(input===known)field.className='pnl-known';else if(input===convention)field.className='pnl-convention';
 }
 controls.append(run);
 // The price bump is an advanced setting: closed until opened, filled with what the backend offers, and sent as selected.
 const advanced=node('details'),selection=node('summary'),bumpFields=node('div'),basis=node('select'),steps=node('select'),ticks=node('input'),absolute=node('input'),deltaAgreement=node('input'),gammaAgreement=node('input'),
  agreements=[absolute,deltaAgreement,gammaAgreement],ticksName=node('label','Trading ticks'),volDynamics=node('select'),volDynamicsField=node('label','Option volatility attribution'),
  fxCurrency=node('select'),fxCurrencyField=node('label','Reporting currency'),fxTable=node('select'),fxTableField=node('label','FX table'),
  fxDefault=node('p'),offer=node('button','Restore offered values');
 const rateMode=node('select'),rateBump=node('input'),rateAbsolute=node('input'),rateRelative=node('input');
 rateMode.append(new Option('Keep rate effects in residual',''),new Option('Parallel yield-curve rho','parallel'));
 for(const input of [rateBump,rateAbsolute,rateRelative])input.inputMode='decimal';
 advanced.className='pnl-advanced';bumpFields.className='pnl-controls';offer.type='button';offer.className='secondary';
 basis.append(new Option('Configured curve settings','configured'),new Option('Override · model price steps','steps'),new Option('Override · trading ticks','ticks'));
 ticks.type='number';ticks.step='1';
 volDynamics.append(new Option('Price Greeks only (held IV)',''));volDynamicsField.hidden=true;
 fxCurrency.dataset.pnlFx='currency';fxCurrency.append(new Option('Native currencies only',''));fxCurrencyField.hidden=true;
 fxTable.dataset.pnlFx='table';fxTable.append(new Option('Choose an FX table…',''));fxTableField.hidden=true;
 for(const agreement of agreements)agreement.inputMode='decimal';
 for(const [label,input] of [['Price bump',basis],['Price steps',steps],[ticksName,ticks],['Agreement · absolute tolerance',absolute],
  ['Delta agreement · relative tolerance',deltaAgreement],['Gamma agreement · relative tolerance',gammaAgreement],[volDynamicsField,volDynamics],[fxCurrencyField,fxCurrency],[fxTableField,fxTable],
  ['Rate attribution',rateMode],['Parallel rate bump · basis points',rateBump],['Rho agreement · currency per basis point',rateAbsolute],['Rho agreement · relative tolerance',rateRelative]] as const){
  const field=typeof label==='string'?node('label',label):label;field.append(input);bumpFields.append(field);
 }
 bumpFields.append(offer);
 advanced.append(selection,node('p','How far each price is moved to estimate delta and gamma, and how closely the estimates at half, full and double that move must agree to be used. '+
  'A pricing model may declare a price step: the smallest price move it resolves.'),bumpFields,fxDefault);
 fxDefault.className='field-help pnl-fx-default';fxDefault.hidden=true;
 // The cutoff reads as local time. Untouched, it stays the exact instant it was given; edited, the backend resolves it.
 const knownAt=zonedInput(known,o.zone,o.api),priorKnownAt=zonedInput(priorKnown,o.zone,o.api);
 const result=node('div'),library=node('details'),libraryBody=node('div');library.append(node('summary','Saved P&L reports'),libraryBody);library.className='pnl-library';
 host.classList.add('pnl-view');host.replaceChildren(title,controls,advanced,note,result,library);
 let epoch=0,owner=o.identity(),current:Shown|undefined,currency=0,policies:Policies|undefined,chosen=false,bumpChosen=false,fxChosen=false,listed:Frame[]=[];
 let fxCatalog:{referenceRevision:{catalogId:string;revisionId:string};context?:{effectiveOn:string;knownAt:string;knowledgeMode?:string};currencies:{code:string;displayCode:string;name:string}[];fxTables:{tableId:string;revision:number;name:string;referenceCatalogId:string;referenceRevisionId:string;spotDate:string;entries:{baseCurrency:string;quoteCurrency:string}[]}[];policies:{numerical:string;currentPv:string};reportingDefault?:OfferedReportingDefault}|undefined;
 // The person's saved default as the last FX read stated it, kept also where that read lists nothing to choose from.
 let fxOffered:OfferedReportingDefault|undefined;
 // What the form knows of the FX tables of its view: not read yet, read, refused to the person (reports here are in native
 // currencies), or unknown after a failed read. Only the newest read counts: a read that arrives after a later one is dropped.
 let fxState:'unread'|'read'|'refused'|'unknown'='unread',fxRead=0,fxApplied=0;
 const pending=new PendingCommand(refused);
 const transport=actorTransport<RequestCommand>(()=>'openetrm-pnl-save:'+o.identity(),()=>sessionStorage);
 function restore(){
  const saved=transport.read();
  pending.command=saved?.path==='portfolio/pnl/save'&&typeof saved.operationId==='string'&&typeof saved.body?.artifact==='string'&&typeof saved.body?.name==='string'?saved:undefined;
 }
 restore();
 const guarded=(version:number)=>version===epoch&&owner===o.identity();
 const setNote=(text:string)=>{note.textContent=text;};
 // The amounts the page shows are shown as the shared amount display formats them; the evidence a report carries is not sent
 // for display. A report whose display cannot be prepared is still drawn, with its exact amounts: formatting never hides a result.
 const prepared=async(report:Report)=>{
  const shown={totals:report.totals,positions:report.positions,factors:report.factors,volatilityFactors:report.volatilityFactors,time:{totals:report.time.totals},commissions:report.commissions?.rows,reportingCurrency:report.reportingCurrency};
  await prepareAmountDisplay(shown,request=>o.api<string[]>('amounts/display',request)).catch(()=>undefined);return report;
 };
 const action=(text:string,work:()=>void,secondary=false)=>{const control=node('button',text);control.type='button';control.disabled=o.busy();if(secondary)control.className='secondary';control.onclick=work;return control;};
 // The person may give up an unconfirmed save. Whether it reached the server is read from the saved reports, which are read again.
 const discard=()=>action('Discard unconfirmed save',()=>{
  pending.clear();transport.write(undefined);setNote('Discarded the unconfirmed save. If it reached the server, the report is listed under Saved P&L reports.');drawSave();o.changed();
  void o.act(readLibrary);},true);
 // The bar under a result: its name and Save while it can be kept, and otherwise what became of it.
 function saveBar(shown:Shown){
  const save=node('div');save.className='pnl-save';
  if(shown.artifact){
   const name=node('input');name.type='text';name.maxLength=80;name.placeholder='Name this report';name.setAttribute('aria-label','Report name');
   name.value=typeof pending.command?.body.name==='string'?pending.command.body.name:'';
   // The name of an unconfirmed save is fixed. It is read-only rather than disabled: the application re-enables every control when an action ends.
   name.readOnly=!!pending.command;
   const keep=action(pending.command?'Retry save':'Save report',()=>void o.act(async()=>{
    if(!name.value.trim())throw Error('Name the report before saving.');
    await sendSave(pending.begin('portfolio/pnl/save',{name:name.value.trim(),artifact:shown.artifact}));}));
   save.append(node('span','Keep this exact result'),name,keep);if(pending.command)save.append(discard());
  }else save.append(node('span',shown.name===undefined?`Not saved · ${shown.unsaved}`:`Saved · ${shown.name}`));
  return save;
 }
 function draw(){
  result.replaceChildren();
  if(!current&&pending.command){
   const recovery=node('div');recovery.className='pnl-save';
   recovery.append(node('p',`Save of “${String(pending.command.body.name)}” is unconfirmed.`),action('Retry save',()=>void o.act(()=>sendSave(pending.command!))),discard());
   result.append(recovery);return;
  }
  if(!current){
   const empty=node('div');empty.className='pnl-empty';
   empty.append(node('h3','No result yet'),node('p','Choose a prior date and a current date, then run the selected Risk scope. A result stays unsaved until you choose to keep it.'));
   result.append(empty);return;
  }
  const report=current.report;if(report.version!==reportVersion||!report.totals.length&&!report.commissions)throw Error('The backend P&L result is incomplete.');
  // Choosing a currency draws the report again; the keyboard stays on the chooser.
  drawReport(result,report,{instant:o.instant,currency,chooseCurrency:index=>{currency=index;draw();result.querySelector<HTMLElement>('.pnl-hero select')?.focus();}});
  result.append(saveBar(current));
 }
 // What happens to a save changes the bar alone: the result above it stays as the person sorted and opened it.
 function drawSave(){const bar=result.querySelector(':scope > .pnl-save');if(current&&bar)bar.replaceWith(saveBar(current));else draw();}
 async function sendSave(command:RequestCommand){
  const version=epoch,retry=pending.sending();transport.write(command);o.changed();
  try{
   const saved=await o.api<{report:Report;name:string}>('portfolio/pnl/save',{requestId:command.operationId,...command.body});if(!guarded(version))return;
   pending.clear();transport.write(undefined);
   if(current?.report.id===saved.report.id){current={report:current.report,name:saved.name};drawSave();}
   else{const report=await prepared(saved.report);if(!guarded(version))return;current={report,name:saved.name};draw();}
   setNote('Saved the exact displayed result.');
  }catch(error){
   if(guarded(version)){
    const code=(error as {code?:string}).code;
    if(code==='pnl_unsaved'){
     pending.clear();if(current)current={report:current.report,unsaved:'Run again to create a savable result.'};
     setNote('The result was not saved and is no longer available to save. Run the report again.');
    }else{
     pending.failed(code,retry);
     setNote(pending.command?'Save was not confirmed. Retry preserves the original request and result.':
      code==='pnl_save_conflict'?'The save was refused: this result is already saved under another name.':'The save was refused and nothing was saved.');
    }
    transport.write(pending.command);drawSave();
    // A definite refusal can mean the result is already kept: the saved reports say whether it is.
    if(!pending.command)await readLibrary().catch(()=>undefined);
   }
   throw error;
  }finally{o.changed();}
  // The save is confirmed whether or not the saved reports can then be read.
  await readLibrary();
 }
 // One calendar day is counted on a calendar clock, from the prior date. A recorded close brings its convention's clock; a
 // working snapshot has no convention, so the person names the clock. The clock is asked only then.
 const clockNeeded=()=>timeMode.value===oneDay&&listed.some(f=>f.id===opening.value&&f.session===null);
 function askClock(){clockField.hidden=!clockNeeded();}
 // The closed section still says what will be sent.
 function describeBump(){
  const byStep=basis.value==='steps',count=(value:string,unit:string)=>`${value} ${unit}${value==='1'?'':'s'}`;
  steps.parentElement!.hidden=!byStep;ticksName.firstChild!.textContent=byStep?'Trading ticks · where no model declares a step':'Trading ticks';
  ticksName.hidden=basis.value==='configured';
  const volLabel=volDynamics.value?` · option vol: ${volDynamics.selectedOptions[0]?.textContent??volDynamics.value}`:'';
  // The reporting currency is part of what will be sent, so it is named here too, with whether it is the person's saved default.
  const gap=fxGap();
  const fxLabel=fxCatalog&&fxCurrency.value?` · reporting currency ${fxCatalog.currencies.find(c=>c.code===fxCurrency.value)?.displayCode??''} `+
   (fxTable.value?`with ${fxTable.selectedOptions[0]?.textContent??''}${fxChosen?'':', your default'}`:'with no FX table chosen'):
   fxState==='unknown'?` · reporting currency not known: ${gap}`:gap?` · native currencies only: ${gap}`:'';
  selection.textContent=policies?(basis.value==='configured'?'Configured curve settings':'Advanced override · price bump of '+(byStep?`${count(steps.value,'price step')} where a model declares one, otherwise `:'')+count(ticks.value,'tick'))+
   ` · agreement within ${absolute.value.trim()} + ${deltaAgreement.value.trim()} of a delta, ${gammaAgreement.value.trim()} of a gamma${volLabel}${fxLabel}`:'Advanced settings';
 }
 // Until the person changes it, the selection is what the backend offers. Its bounds are the backend's.
 function offerBump(){
  const {offered,ticks:tickBounds,priceSteps:stepCounts}=policies!.factorBump,stepCount=steps.value;
  steps.replaceChildren(...stepCounts.map(count=>new Option(String(count))));steps.value=stepCount;ticks.min=String(tickBounds.min);ticks.max=String(tickBounds.max);
  if(!bumpChosen){
   basis.value=policies!.configuredFactors?'configured':offered.priceSteps===null?'ticks':'steps';steps.value=String(offered.priceSteps??stepCounts[0]);ticks.value=String(offered.ticks);
   absolute.value=offered.absoluteTolerance;deltaAgreement.value=offered.deltaRelativeTolerance;gammaAgreement.value=offered.gammaRelativeTolerance;
  }
  describeBump();
 }
 // What the request states. The backend decides what a selection means; the page only refuses to send one it cannot read.
 function selectedBump():BumpSelection{
  const tickCount=Number(ticks.value);
  if(!ticks.value.trim()||!Number.isInteger(tickCount)||tickCount<Number(ticks.min)||tickCount>Number(ticks.max)||agreements.some(agreement=>!agreement.value.trim()))
   throw Error(`Enter whole trading ticks from ${ticks.min} to ${ticks.max} and the three agreement tolerances.`);
  // A count chosen earlier that the backend no longer offers leaves none chosen.
  if(basis.value==='steps'&&!steps.value)throw Error('Choose the number of price steps.');
  return{ticks:tickCount,priceSteps:basis.value==='steps'?Number(steps.value):null,absoluteTolerance:absolute.value.trim(),deltaRelativeTolerance:deltaAgreement.value.trim(),gammaRelativeTolerance:gammaAgreement.value.trim()};
 }
 async function loadPolicies(){
  const version=epoch,loaded=await o.api<Policies>('portfolio/pnl/policies');if(!guarded(version))return;
  policies=loaded;offerBump();const mode=timeMode.value,selectedClock=clock.value,selectedDynamics=volDynamics.value;
  timeMode.replaceChildren(...loaded.timeModes.map(m=>new Option(m.label,m.id)));timeMode.value=loaded.timeModes.some(m=>m.id===mode)?mode:oneDay;
  clock.replaceChildren(new Option('Choose a clock…',''),...loaded.clocks.map(c=>new Option(c.code,c.code)));clock.value=selectedClock;askClock();
  const volChoices=loaded.volatilityAttribution&&loaded.surfaceBoundPricingPolicy&&loaded.volatilityDynamicsChoices?.length?loaded.volatilityDynamicsChoices:[];
  volDynamicsField.hidden=!volChoices.length;
  volDynamics.replaceChildren(new Option('Price Greeks only (held IV)',''),...volChoices.map(d=>new Option(d.label,d.id)));
  volDynamics.value=volChoices.some(d=>d.id===selectedDynamics)?selectedDynamics:'';
  await loadFxCatalog();
  describeBump();
 }
 // Reads the FX tables of the form's current date and knowledge cutoff, and says whether this read is the one shown.
 async function loadFxCatalog(){
  const read=++fxRead,params=new URLSearchParams();
  const snap=closing.value||o.selected();
  if(snap)params.set('snapshotId',snap);
  const cutoff=o.knownAt();
  if(cutoff){params.set('knowledgeMode','at');params.set('knownAt',cutoff);}
  const qs=params.toString();
  let ws:NonNullable<typeof fxCatalog>;
  try{ws=await o.api<NonNullable<typeof fxCatalog>>(`fx/workspace${qs?`?${qs}`:''}`);}
  catch(error){
   if(read!==fxRead)return false;
   // A refusal is an answer: the person cannot read FX tables here. Any other failure leaves the reporting currency unknown.
   const status=(error as {status?:number}).status;
   fxApplied=read;fxState=status!==undefined&&status<500?'refused':'unknown';fxCatalog=undefined;fxOffered=undefined;fxCurrencyField.hidden=true;startFx();
   return true;
  }
  if(read!==fxRead)return false;
  fxApplied=read;fxState='read';fxOffered=ws?.reportingDefault;
  // A view that lists no FX table offers no reporting currency, and a run there is in native currencies. A saved default is
  // still named, with why it is not offered; a choice made on the page is kept for a view that lists it again.
  if(!ws?.currencies?.length||!ws?.fxTables?.length){fxCatalog=undefined;fxCurrencyField.hidden=true;startFx();return true;}
  fxCatalog=ws;
  const prevCcy=fxCurrency.value,prevTbl=fxTable.value;
  fxCurrency.replaceChildren(new Option('Native currencies only',''),...ws.currencies.map(c=>new Option(`${c.displayCode} · ${c.name}`,c.code)));
  fxCurrency.value=ws.currencies.some(c=>c.code===prevCcy)?prevCcy:'';
  fxTable.replaceChildren(new Option('Choose an FX table…',''),...ws.fxTables.map(t=>new Option(`${t.name} (Rev ${t.revision})`,`${t.tableId}:${t.revision}`)));
  fxTable.value=ws.fxTables.some(t=>`${t.tableId}:${t.revision}`===prevTbl)?prevTbl:'';
  fxCurrencyField.hidden=false;
  startFx();
  return true;
 }
 // Why a run here sends no reporting currency, as the end of a sentence; empty where the fields name the one it sends.
 function fxGap(){
  if(fxState==='unknown')return 'the FX tables could not be read';
  if(fxState==='refused')return 'the FX tables cannot be read here';
  if(fxCatalog&&fxCurrency.value)return '';
  if(!fxCatalog&&fxChosen&&fxCurrency.value)return 'this view lists no FX table';
  return reportingDefaultGap(fxOffered);
 }
 // What a run sends for the reporting currency, to tell whether a result on screen still matches the form.
 const fxSent=()=>fxState==='unknown'?'unknown':fxCatalog&&fxCurrency.value?`${fxCurrency.value} ${fxTable.value}`:'';
 // Until the person chooses, the FX fields show their saved default as this view resolves it: the newest revision of its
 // table known here, or nothing where it cannot be offered. A choice made on the page stands. The report sends what the fields show.
 function startFx(){
  const start=fxCatalog&&!fxChosen?reportingDefaultStart(fxOffered):null;
  if(fxCatalog&&!fxChosen){fxCurrency.value=start?.currency??'';fxTable.value=start?.table??'';}
  fxTableField.hidden=!fxCatalog||!fxCurrency.value;
  fxDefault.textContent=fxState==='unknown'?'The FX tables could not be read, so the reporting currency of this view is not known. Run P&L reads them again first.':
   fxState==='refused'?'The FX tables cannot be read here, so reports here are in native currencies.':
   !fxCatalog&&fxChosen&&fxCurrency.value?'This view lists no FX table, so reports here are in native currencies. The reporting currency you chose returns with its table.':
   reportingDefaultNote(fxOffered,!!start&&!!fxCurrency.value&&!!fxTable.value,!!fxCatalog);
  fxDefault.hidden=!fxDefault.textContent;
 }
 async function buildFxSelection(version:number,cutoff:string){
  if(!fxCurrency.value||!fxCatalog)return null;
  if(!fxTable.value)throw Error('Choose an FX table for reporting-currency consolidation.');
  const [tableId,revText]=fxTable.value.split(':');
  const table=fxCatalog.fxTables.find(t=>t.tableId===tableId&&t.revision===Number(revText));
  if(!table)throw Error('The selected FX table is no longer available.');
  const target=fxCurrency.value;
  const rev={catalogId:table.referenceCatalogId||fxCatalog.referenceRevision.catalogId,revisionId:table.referenceRevisionId||fxCatalog.referenceRevision.revisionId};
  const suggested=await o.api<{pathsByCurrency:{currencyCode:string;suggestedPaths:{legs:{baseCurrency:string;quoteCurrency:string;inverse:boolean}[]}[]}[]}>('fx/tables/paths',{
   tableId,revision:Number(revText),reportingCurrency:target,
   effectiveOn:fxCatalog.context?.effectiveOn,knownAt:cutoff,knowledgeMode:'at',
  });
  if(!guarded(version))return null;
  const paths:{currency:{code:string;revision:typeof rev};legs:{baseCurrency:string;quoteCurrency:string;inverse:boolean}[]}[]=[];
  const ambiguous:string[]=[];
  for(const entry of suggested.pathsByCurrency??[]){
   if(entry.suggestedPaths.length===1)paths.push({currency:{code:entry.currencyCode,revision:rev},legs:entry.suggestedPaths[0].legs});
   else if(entry.suggestedPaths.length>1)ambiguous.push(entry.currencyCode);
  }
  if(ambiguous.length){
   const labels=ambiguous.map(code=>fxCatalog!.currencies.find(c=>c.code===code)?.displayCode??code.toUpperCase());
   throw Error(`The selected FX table has multiple triangulation paths for ${labels.join(', ')}; choose a table with unambiguous paths or use the FX Markets workspace.`);
  }
  return{currency:{code:target,revision:rev},numericalPolicy:fxCatalog.policies.numerical,valuePolicy:fxCatalog.policies.currentPv,paths:[],table:{tableId,revision:Number(revText),paths}};
 }
 async function readLibrary(){
  const version=epoch,listed=await o.api<{reports:SavedEntry[];more:boolean}>('portfolio/pnl/saved');if(!guarded(version))return;
  libraryBody.replaceChildren();
  for(const saved of listed.reports){
   const entry=node('div'),open=node('button',saved.name);entry.className='pnl-saved';open.className='pnl-saved-link';open.type='button';
   open.onclick=()=>void o.act(async()=>{
    if(pending.command)throw Error('Reconcile the outstanding save before opening another report.');
    const version=epoch,loaded=await o.api<{report:Report;name:string}>('portfolio/pnl/saved/'+encodeURIComponent(saved.id));if(!guarded(version))return;
    if(loaded.report.version!==reportVersion)throw Error('This report was saved in an earlier format and cannot be shown.');
    const report=await prepared(loaded.report);if(!guarded(version))return;
    current={report,name:loaded.name};currency=0;draw();});
   entry.append(open,node('small',`Saved ${o.instant(saved.savedAt)} · ${o.instant(saved.openingAt)} → ${o.instant(saved.closingAt)} · ${saved.books.join(' · ')} · ${saved.tradeSelection}`));
   libraryBody.append(entry);
  }
  if(!listed.reports.length)libraryBody.append(node('p','No saved P&L reports.'));
  if(listed.more){const more=node('p','Showing the 100 most recently saved reports. Older reports are not listed.');more.className='pnl-library-more';libraryBody.append(more);}
  // The saved reports are the record of what is kept: an unsaved result on screen that they hold reads as saved, under its name.
  const held=current&&current.name===undefined&&!pending.command?listed.reports.find(saved=>saved.id===current!.report.id):undefined;
  if(held){current={report:current!.report,name:held.name};setNote(`This result is already saved as “${held.name}”.`);drawSave();}
 }
 run.onclick=()=>void o.act(async()=>{
  if(pending.command)throw Error('Reconcile the outstanding save before running another report.');
  if(!opening.value||!closing.value||!known.value)throw Error('Choose both dates and an explicit knowledge cutoff.');
  const version=++epoch;setNote('Preparing both dates and repricing shared factor scenarios…');
  try{
   // What the backend offers is shown before it is sent: a run pressed before it arrived shows it and stops.
   const unseen=!policies;if(unseen)await loadPolicies();if(!guarded(version))return;
   if(unseen)throw Error('The settings the backend offers are now shown, Advanced settings included. Check them, then run again.');
   // So is the reporting currency: where the FX tables of this view are not read, or could not be read, they are read first.
   if(fxApplied!==fxRead||fxState==='unread'||fxState==='unknown'){
    await loadFxCatalog();if(!guarded(version))return;describeBump();
    throw Error(fxState==='unknown'?'The FX tables could not be read, so the reporting currency is not known. Try Run P&L again.':'The reporting currency this view offers is now shown. Check it, then run again.');
   }
   const calendar=clockNeeded()?policies!.clocks.find(c=>c.code===clock.value)??null:null;
   if(clockNeeded()&&!calendar)throw Error('Choose the calendar clock. A working snapshot has no close convention to take it from.');
   const configured=basis.value==='configured',factorBump=configured?null:selectedBump();
   if(agreements.some(input=>!input.value.trim()))throw Error('Enter the three numerical agreement tolerances.');
   const agreement={absoluteTolerance:absolute.value.trim(),deltaRelativeTolerance:deltaAgreement.value.trim(),gammaRelativeTolerance:gammaAgreement.value.trim()};
   const cutoff=await knownAt.instant();if(!guarded(version))return;
   const fxSelection=await buildFxSelection(version,cutoff);if(!guarded(version))return;
   if(knowledgeMode.value===originalKnowledge&&!priorKnown.value)throw Error('Choose the prior endpoint knowledge cutoff.');
   const openingCutoff=knowledgeMode.value===originalKnowledge?await priorKnownAt.instant():cutoff;if(!guarded(version))return;
   const endpoint=(id:string)=>({snapshotId:id,convention:'trading_workspace_v1',knowledgeMode:'at'});
   const chosenDynamics=!volDynamicsField.hidden&&volDynamics.value?volDynamics.value:null;
   const rates=rateMode.value?{policy:policies!.ratePolicy,basisPoints:rateBump.value.trim(),absoluteTolerance:rateAbsolute.value.trim(),relativeTolerance:rateRelative.value.trim()}:null;
   if(rates&&(!rates.policy||!rates.basisPoints||!rates.absoluteTolerance||!rates.relativeTolerance))throw Error('Enter the parallel rate bump and both rho tolerances.');
   const response=await o.api<{report:Report;artifact:string|null;saveRefusal:{code:string;message:string}|null}>('portfolio/pnl/run',{...o.scope(),opening:endpoint(opening.value),closing:endpoint(closing.value),
    knownAt:null,knowledge:{mode:knowledgeMode.value,openingKnownAt:openingCutoff,closingKnownAt:cutoff},accountingPolicy:policies!.accounting,
    attributionPolicy:rates?(chosenDynamics?policies!.volatilityAndRateAttribution:policies!.rateAttribution):chosenDynamics?policies!.volatilityAttribution!:policies!.attribution,
    factorPolicy:configured?policies!.configuredFactors:policies!.factors,factorBump,
    ...(configured?{priceSettings:{version:policies!.priceSettingsVersion,overrides:[]},agreement}:{}),
    pricingPolicy:chosenDynamics?policies!.surfaceBoundPricingPolicy!:policies!.pricingPolicy,
    ...(chosenDynamics?{volatilityDynamics:chosenDynamics}:{}),
    ...(rates?{rates}:{}),
    ...(fxSelection?{fx:fxSelection}:{}),
    time:{mode:timeMode.value,policy:policies!.clockPolicy,clock:calendar}});
   if(!guarded(version))return;
   // The result is presented whether or not the backend could keep it for a later Save.
   if(!response.artifact&&!response.saveRefusal)throw Error('The backend P&L result is incomplete.');
   const report=await prepared(response.report);if(!guarded(version))return;
   current=response.artifact?{report,artifact:response.artifact}:{report,unsaved:response.saveRefusal!.message};currency=0;
   setNote(current.artifact?'Reconciled. Inspect the result, then save it if you want to keep it.':'Reconciled. This result cannot be saved.');draw();
  }catch(error){if(guarded(version))setNote('P&L did not run.');throw error;}
 });
 function inputsChanged(){epoch++;current=undefined;draw();setNote('Inputs changed. Run P&L for this selection.');}
 for(const field of [opening,closing])field.onchange=()=>{chosen=true;askClock();inputsChanged();if(field===closing)followFxDate();};
 // The FX tables, and the revision a default resolves to, are those of the current date: a change of it reads them again.
 function followFxDate(){if(policies)void o.act(async()=>{if(await loadFxCatalog())describeBump();});}
 clock.onchange=inputsChanged;timeMode.onchange=()=>{askClock();inputsChanged();};
 // A repeated local time adds an offset selector beside its input. Either control changes the retained cutoff.
 for(const field of [knownField,priorKnownField])field.addEventListener('change',inputsChanged,true);
 knowledgeMode.onchange=()=>{priorKnownField.hidden=knowledgeMode.value!==originalKnowledge;inputsChanged();};
 for(const field of [basis,steps,ticks,...agreements,rateMode,rateBump,rateAbsolute,rateRelative])field.onchange=()=>{bumpChosen=true;describeBump();inputsChanged();};
 volDynamics.onchange=()=>{describeBump();inputsChanged();};
 for(const field of [fxCurrency,fxTable])field.onchange=()=>{fxChosen=true;startFx();describeBump();inputsChanged();};
 // A selection is one person's: it is dropped for what the backend offers when they ask, and when another person takes over.
 function forgetBump(){bumpChosen=false;if(policies)offerBump();}
 // So is the clock a person chose for a working snapshot: another person is asked again.
 function forgetSelections(){forgetBump();clock.value='';volDynamics.value='';forgetFx();knowledgeMode.value=restatedKnowledge;priorKnownField.hidden=true;priorKnownAt.clear();describeBump();}
 // The FX fields return to where they start: the person's saved default where this view offers it, otherwise native currencies.
 function forgetFx(){fxChosen=false;fxCurrency.value='';fxTable.value='';fxTableField.hidden=true;startFx();}
 // Until the next read the form knows no FX table, and a read still on its way is dropped.
 function clearFxCatalog(){fxRead++;fxState='unread';fxCatalog=undefined;fxOffered=undefined;fxCurrencyField.hidden=true;forgetFx();}
 offer.onclick=()=>{forgetBump();volDynamics.value='';forgetFx();describeBump();inputsChanged();};
 describeBump();askClock();
 function refreshFrames(){
  const named=o.convention(),stated=named??'None chosen',before=[opening.value,closing.value];listed=o.frames().slice().sort((a,b)=>a.at.localeCompare(b.at));
  // The convention is written when it changes, not on every read: an output is announced when it is written. A name too
  // long for its field can be read in full where the person points.
  if(convention.textContent!==stated){convention.textContent=stated;convention.title=named??'';}
  // A date the person chose that is no longer listed is not replaced by another: its picker is left for them to choose again.
  for(const [index,select] of [opening,closing].entries()){
   select.replaceChildren(new Option(listed.length?'Choose a date…':'No dates to compare',''),...listed.map(f=>new Option(f.label,f.id)));
   select.value=listed.some(f=>f.id===before[index])?before[index]:'';
  }
  const dropped=chosen&&before.some((id,index)=>id&&![opening,closing][index].value);
  // Until the person chooses, the header's date is the current date and what came before it is the prior date: the recorded
  // close before it, where it is a recorded close and one exists, and otherwise the date before it of either kind. Both show
  // in the pickers and can be changed before Run. When the header names no date among them, nothing is offered.
  if(!chosen){
   const end=listed.find(f=>f.id===o.selected()),earlier=end?listed.filter(f=>f.at<end.at):[];
   const start=(end?.session?earlier.filter(f=>f.session===end.session).at(-1):undefined)??earlier.at(-1);
   closing.value=end?.id??'';opening.value=start?.id??'';
  }
  if(named===null)setNote('Choose a close convention in the header’s As of details to list its dates.');
  else if(!listed.length)setNote('Choose a market close in the header to list the dates you can compare.');
  else if(dropped)setNote('A date you chose is no longer listed. Choose it again.');
  askClock();followKnowledge();
 }
 // An empty cutoff takes the Risk scope's own knowledge cutoff, once that scope can be read.
 function followKnowledge(){if(!known.value){const cutoff=o.knownAt();if(cutoff)knownAt.set(cutoff);}}
 return{
  async load(){refreshFrames();draw();await Promise.all([loadPolicies(),readLibrary()]);},
  sync(available:boolean){
   if(owner!==o.identity()){owner=o.identity();epoch++;current=undefined;pending.clear();restore();knownAt.clear();chosen=false;clearFxCatalog();forgetSelections();draw();}
   knownField.firstChild!.textContent=knownName();knownAt.refresh();if(available)followKnowledge();
   priorKnownField.firstChild!.textContent=priorKnownName();priorKnownAt.refresh();
   run.disabled=o.busy()||!o.canRun()||!available;for(const field of [opening,closing,known,priorKnown,knowledgeMode,timeMode,clock,basis,steps,ticks,...agreements,volDynamics,fxCurrency,fxTable,rateMode,rateBump,rateAbsolute,rateRelative,offer])field.disabled=o.busy();
  },
  // A change of scope or market context. The dates a person chose stay chosen; ones they did not follow the header again.
  // The FX fields wait for the next read of the form, and until then the closed Advanced settings line names no reporting currency.
  reset(){epoch++;current=undefined;clearFxCatalog();describeBump();knownAt.clear();priorKnownAt.clear();setNote('');if(owner!==o.identity()){owner=o.identity();pending.clear();restore();chosen=false;forgetSelections();}draw();},
  // The person saved another default in their profile. Fields they have not chosen follow it; a result on screen that no
  // longer matches the fields is cleared for a new run. Before the page's first read there is nothing to move.
  async reportingDefaultChanged(){
   if(!policies)return;
   const before=fxSent();
   if(!await loadFxCatalog())return;
   describeBump();if(before!==fxSent())inputsChanged();
  },
  // The display precision changed: the report on screen is formatted again.
  async refresh(){const version=epoch,shown=current;if(!shown)return;await prepared(shown.report);if(guarded(version)&&current===shown)draw();},
  unconfirmed:()=>!!pending.command,
  // The saved report this view shows, as the read the assistant may make of it. A result that is not saved names none:
  // the assistant reads what is kept, never a result only this page holds.
  assistant:()=>current&&owner===o.identity()&&current.name!==undefined?{operation:'portfolio.pnl.saved.id_v1',inputJson:JSON.stringify({body:null,parameters:{id:current.report.id}})}:undefined};
}
