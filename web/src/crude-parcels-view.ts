import {
  allocationRoles,
  apiMpms111Method,
  buildAllocationCommand,
  buildCreateCommand,
  buildMeasureCommand,
  commodityGroups,
  crudeParcelProfile,
  custodySides,
  deliveryPointKey,
  deliveryPointLabel,
  densityBases,
  directMeasurementMethod,
  labelOf,
  measurementRoles,
  nullableDecimal,
  parcelStages,
  temperatureScales,
  transportModes,
  type ParcelDetailResponse,
  type ParcelDirectoryResponse,
  type ParcelPreviewResponse,
} from './crude-parcels-model.js';
import {clearChart} from './chart-view.js';
import {setupCrudeParcelCosts} from './crude-parcel-costs-view.js';
import {discrepancyBasisLabel,discrepancyStateLabel,measurementMethodLabel,renderCrudeParcelVisuals,temperatureUnitLabel} from './crude-parcels-visuals.js';
import {emptyGridLayout,renderDataGrid} from './data-grid.js';
import type {DescribedOperationsOptions} from './described-operations-view.js';
import {displayExactInstant,displayInstant} from './market-view.js';
import {PendingCommand,actorTransport,restoreTradeRequest,type RequestCommand} from './pending-command.js';
import {zonedInput} from './user-time.js';

const STORAGE_PREFIX='openetrm.crude.parcels.request.';
const el=<K extends keyof HTMLElementTagNameMap>(tag:K,text?:string)=>{const n=document.createElement(tag);if(text!==undefined)n.textContent=text;return n;};
const canonical=(v:unknown)=>JSON.stringify(v,(_k,x)=>x&&typeof x==='object'&&!Array.isArray(x)?Object.fromEntries(Object.entries(x).sort(([a],[b])=>a.localeCompare(b))):x);

function errorText(error:unknown):string{
 if(error instanceof Error)return error.message;
 if(typeof error==='object'&&error!==null&&'message' in error&&typeof (error as {message:unknown}).message==='string')return (error as {message:string}).message;
 return String(error);
}

function fieldWrap(label:string,control:HTMLElement,help?:string){
 const wrap=el('div');wrap.className='field';
 const l=el('label',label);
 if(control instanceof HTMLInputElement||control instanceof HTMLSelectElement||control instanceof HTMLTextAreaElement){
  if(!control.id)control.id='cp-'+Math.random().toString(36).slice(2,9);
  l.htmlFor=control.id;
 }
 wrap.append(l,control);
 if(help){const p=el('p',help);p.className='field-help';wrap.append(p);}
 return wrap;
}

function selectControl(options:readonly (readonly [string,string])[],value?:string,blankLabel?:string){
 const s=el('select');
 if(blankLabel!==undefined)s.append(new Option(blankLabel,''));
 for(const [code,label]of options)s.append(new Option(label,code));
 if(value!==undefined)s.value=value;
 return s;
}

function textInput(value='',placeholder='',type='text'){
 const i=el('input');i.type=type;i.value=value;if(placeholder)i.placeholder=placeholder;return i;
}

export function setupCrudeParcels(root:HTMLElement,o:DescribedOperationsOptions){
 root.classList.add('facility-operations','crude-parcels-workspace');
 root.innerHTML=`
  <div class="card">
   <div class="card-heading">
    <h2 data-crude-parcels="heading">Crude &amp; liquids parcels and movements</h2>
    <div class="actions">
     <button data-crude-parcels="new" type="button">New parcel</button>
     <button data-crude-parcels="refresh" type="button" class="secondary">Refresh</button>
    </div>
   </div>
   <p data-crude-parcels="context" class="field-help"></p>
   <p class="field-help">Independent physical movements across marine vessels, barges, pipelines, rail, trucks and tanks. Custody volume conversions use explicit backend API MPMS Ch. 11.1-2004 (Ad2) or certified 60°F NSV; governing bases and trade allocations never switch silently.</p>
   <form data-crude-parcels="filters" class="actions">
    <label>Search <input data-crude-parcels="search" type="search" maxlength="200" placeholder="Parcel key, carrier, grade or point"></label>
    <label>Mode <select data-crude-parcels="filter-mode"></select></label>
    <label>Stage <select data-crude-parcels="filter-stage"></select></label>
    <button type="submit" class="secondary">Apply</button>
   </form>
   <div data-crude-parcels="directory" role="group" aria-label="Crude parcel directory"></div>
   <div data-crude-parcels="pager" class="actions">
    <button data-crude-parcels="prev" type="button" class="secondary">Previous page</button>
    <span data-crude-parcels="page-info" class="field-help"></span>
    <button data-crude-parcels="next" type="button" class="secondary">Next page</button>
   </div>
  </div>
  <div data-crude-parcels="pending" class="operations-recovery" hidden>
   <p data-crude-parcels="pending-text" role="status"></p>
   <button data-crude-parcels="status" type="button">Check original request status</button>
   <button data-crude-parcels="retry" type="button" class="secondary">Retry original request</button>
   <button data-crude-parcels="dismiss" type="button" class="secondary" disabled>Dismiss checked request</button>
  </div>
  <p data-crude-parcels="message" role="status"></p>
  <section data-crude-parcels="detail"></section>
  <div data-crude-parcels="op-actions" class="actions" hidden></div>
  <form data-crude-parcels="editor" class="card" hidden></form>
  <section data-crude-parcels="preview"></section>
  <section data-crude-parcels="costs"></section>
 `;

 const get=<T extends HTMLElement>(name:string)=>root.querySelector<T>(`[data-crude-parcels="${name}"]`)!;
 const searchInput=get<HTMLInputElement>('search');
 const modeFilter=get<HTMLSelectElement>('filter-mode');
 const stageFilter=get<HTMLSelectElement>('filter-stage');
 modeFilter.append(new Option('All modes',''),...transportModes.map(([c,l])=>new Option(l,c)));
 stageFilter.append(new Option('All stages',''),...parcelStages.map(([c,l])=>new Option(l,c)));
 const editorForm=get<HTMLFormElement>('editor');
 const previewHost=get('preview');
 const detailHost=get('detail');
 const opActions=get('op-actions');

 const pending=new PendingCommand(code=>!!code&&(/^(crude_parcel_|petroleum_measurement_|temporal_)/.test(code)||['access_denied','historical_read_only','request_format','revision_conflict'].includes(code)));
 const transport=actorTransport<RequestCommand>(()=>STORAGE_PREFIX+o.identity(),()=>sessionStorage);

 let actor='',generation=0,reading=false,dirty=false,page=1,selectedId='',activeEditorKind='';
 let directory:ParcelDirectoryResponse|undefined,detail:ParcelDetailResponse|undefined;
 let reviewed:{body:Record<string,unknown>;preview:ParcelPreviewResponse;operationId:string}|undefined;
 let checkedAbsent:{command:RequestCommand;actor:string}|undefined;
 let buildActiveCommand:(()=>Promise<{effectiveAt:string;command:Record<string,unknown>}>)|undefined;
 const chartHosts=new Set<HTMLElement>();
 function clearAllCharts(){for(const h of chartHosts)clearChart(h);chartHosts.clear();}

 const costs=setupCrudeParcelCosts(get('costs'),{
  ...o,
  pendingElsewhere:()=>!!pending.command||!!o.pendingElsewhere?.(),
  onRecorded:async()=>{await loadDirectory();if(selectedId)await loadParcel(selectedId,false);},
 });

 const stamp=()=>{try{return o.identity()+canonical(o.context());}catch{return '';}};
 const blocked=()=>o.busy()||reading||!!pending.command||costs.unconfirmed()||!!o.pendingElsewhere?.();
 const canDismiss=()=>!!pending.command&&checkedAbsent?.command===pending.command&&checkedAbsent.actor===o.identity();
 const working=()=>{try{const c=o.context();return c.knowledgeMode==='current'&&c.retained===null;}catch{return false;}};
 const canCreate=()=>working()&&o.permission('AmendTrade')&&directory?.canWrite===true;
 const canEditParcel=()=>working()&&o.permission('AmendTrade')&&detail?.canWrite===true;
 const editorWritable=()=>activeEditorKind==='create'?canCreate():canEditParcel();

 function retain(){transport.write(pending.command);o.changed();}
 function restore(){
  if(actor===o.identity())return;
  actor=o.identity();checkedAbsent=undefined;pending.clear();
  const saved=restoreTradeRequest(transport.read());
  if(saved?.path==='crude/parcels/record')pending.command={...saved,uncertain:true};
 }

 function clearEditor(){
  activeEditorKind='';buildActiveCommand=undefined;reviewed=undefined;dirty=false;
  editorForm.hidden=true;editorForm.replaceChildren();previewHost.replaceChildren();
  o.changed();sync();
 }

 function invalidatePreview(){
  reviewed=undefined;dirty=true;previewHost.replaceChildren();o.changed();sync();
 }

 function confirmDiscard():boolean{
  return (!dirty||confirm('Discard unsaved parcel edits?'))&&costs.confirmDiscard();
 }

 function drawContext(){
  const src=detail??directory,host=get('context');
  host.title=src?.context.knownAt??'';
  host.textContent=src?`Business date ${src.context.effectiveOn} · ${src.historical?'Historical, read only':src.canWrite?'Working data · writable':'Working data · read only'} · known as of ${displayInstant(src.context.knownAt,o.zone())} · ${o.zone()}`:'';
 }

 function sync(){
  restore();drawContext();costs.sync();
  const dis=blocked();
  get<HTMLButtonElement>('refresh').disabled=dis;
  get<HTMLButtonElement>('new').disabled=dis||!canCreate()||!(directory?.choices.legalEntities.length&&directory?.choices.deliveryPoints.length);
  get<HTMLButtonElement>('prev').disabled=dis||!directory||directory.page<=1;
  get<HTMLButtonElement>('next').disabled=dis||!directory||!directory.hasMore;
  for(const ctrl of get('filters').querySelectorAll<HTMLInputElement|HTMLSelectElement|HTMLButtonElement>('input,select,button'))ctrl.disabled=dis;
  for(const btn of opActions.querySelectorAll<HTMLButtonElement>('button'))btn.disabled=dis||!canEditParcel()||detail?.balances.stage==='cancelled';
  for(const ctrl of editorForm.querySelectorAll<HTMLInputElement|HTMLSelectElement|HTMLButtonElement>('input,select,button'))ctrl.disabled=dis||!editorWritable();
  const recBtn=previewHost.querySelector<HTMLButtonElement>('[data-crude-parcels="record"]');
  if(recBtn)recBtn.disabled=dis||!editorWritable()||!reviewed;
  const pBox=get('pending');pBox.hidden=!pending.command;
  if(pending.command){
   get('pending-text').textContent='The previous parcel command outcome is not yet confirmed. Check its status or retry the original request before starting another write.';
   get<HTMLButtonElement>('status').disabled=o.busy()||reading;
   get<HTMLButtonElement>('retry').disabled=o.busy()||reading||!working();
   get<HTMLButtonElement>('dismiss').disabled=o.busy()||reading||!canDismiss();
  }
 }

 function renderGrid(host:HTMLElement,key:string,headers:string[],rows:string[][],numeric:number[],extra?:Partial<Parameters<typeof renderDataGrid>[7]>){
  const wrap=el('div');host.append(wrap);
  renderDataGrid(wrap,key,stamp()+selectedId,headers,rows,numeric,()=>blocked(),{
   keys:headers.map((_,i)=>'c'+i),layout:emptyGridLayout(),onLayout:()=>{},stretch:true,...extra,
  });
 }

 function drawDirectory(){
  const host=get('directory');host.replaceChildren();
  if(!directory)return;
  get('page-info').textContent=`Page ${directory.page} · ${directory.parcels.length} of ${directory.totalCount} parcels`;
  if(!directory.parcels.length){
   host.append(el('p','No crude or liquids parcels match the current filters and context.'));
   return;
  }
  const rows=directory.parcels.map(p=>[
   p.parcelKey,
   labelOf(transportModes,p.transportMode),
   labelOf(parcelStages,p.stage),
   p.gradeName,
   `${p.originFacility} / ${p.originPoint}`,
   `${p.destinationFacility} / ${p.destinationPoint}`,
   `${displayInstant(p.liftingFrom,o.zone())} – ${displayInstant(p.liftingTo,o.zone())}`,
   p.carrierReference,
   `${p.supplyGoverningQuantity} ${p.unitSymbol}`,
   `${p.dispositionGoverningQuantity} ${p.unitSymbol}`,
   p.supplyAllocated,
   p.dispositionAllocated,
  ]);
  renderGrid(host,'crude-parcels-directory',
   ['Parcel','Mode','Stage','Grade','Origin','Destination','Lifting window','Carrier / batch','Supply gov.','Disp. gov.','Supply alloc.','Disp. alloc.'],
   rows,[10,11],{
    rowKeys:directory.parcels.map(p=>p.id),
    onRowOpen:idx=>{
     const row=directory!.parcels[idx];if(!row)return false;
     if(!confirmDiscard())return false;
     void o.act(()=>loadParcel(row.id));return true;
    },
   });
 }

 function drawDetail(){
  clearAllCharts();
  detailHost.replaceChildren();opActions.replaceChildren();opActions.hidden=true;
  if(!detail)return;
  const d=detail,p=d.parcel,b=d.balances,u=p.unitSymbol;
  const header=el('div');header.className='card';
  const heading=el('div');heading.className='card-heading';
  heading.append(el('h3',`${p.parcelKey} · ${labelOf(transportModes,p.transportMode)} · ${labelOf(parcelStages,b.stage)}`));
  if(p.parentParcelId){
   const parentBtn=el('button',`Open parent parcel ${p.parentParcelKey??''}`);parentBtn.type='button';parentBtn.className='secondary';
   parentBtn.onclick=()=>{if(!confirmDiscard())return;void o.act(()=>loadParcel(p.parentParcelId!));};
   heading.append(parentBtn);
  }
  header.append(heading);
  if(b.supplyGoverningStale||b.dispositionGoverningStale){
   const warn=el('p','Governing measurement alert: a pinned governing custody ticket has been superseded by a newer revision. Review measurements and explicitly update the governing basis.');
   warn.setAttribute('role','alert');warn.className='warning';
   header.append(warn);
  }
  if(d.hasFutureHeads){
   const future=el('p','This parcel has later revisions after the selected operating date. Return to current working data before recording new operations.');
   future.className='field-help';header.append(future);
  }
  const meta=el('dl');meta.className='summary-grid';
  const kv=(k:string,v:string)=>{meta.append(el('dt',k),el('dd',v));};
  kv('Legal entity',`${p.legalEntityName} (rev ${p.legalEntityRevision})`);
  kv('Grade & unit',`${p.gradeName} · ${u} (60°F standard volume)`);
  kv('Origin custody',`${p.originFacilityName} / ${p.originCustodyPointName}`);
  kv('Destination custody',`${p.destinationFacilityName} / ${p.destinationCustodyPointName}`);
  kv('State version',`v${d.stateVersion} · Stage rev ${b.stageRevision}`);
  kv('Planned quantity',`${b.plannedQuantity} ${u}`);
  kv('Supply governing / net',`${b.supplyGoverningQuantity} / ${b.netSupplyCapacity} ${u}${b.supplyGoverningStale?' (STALE)':''}`);
  kv('Disposition governing / net',`${b.dispositionGoverningQuantity} / ${b.netDispositionCapacity} ${u}${b.dispositionGoverningStale?' (STALE)':''}`);
  kv('Split-out volume',`${b.totalSplitOut} ${u}`);
  kv('Supply allocated / unallocated',`${b.supplyAllocated} / ${b.supplyUnallocated} ${u}`);
  kv('Sales / Owned stock / Unallocated',`${b.saleAllocated} / ${b.ownedInventoryAllocated} / ${b.dispositionUnallocated} ${u}`);
  kv('Commercial basis variance',`${b.commercialBasisVariance} ${u}`);
  if(d.costStructure?.enrolled){
   kv('Retained receipt scope',`${d.costStructure.quantity} ${u}`);
   const constraints=el('p','Keep this receipt whole, with unchanged governing quantities and linked reservations in the same trading book. Fixed consideration only; parcel splits are unavailable. These retained constraints also protect edits to earlier operating dates.');
   constraints.className='field-help';constraints.dataset.costScope='enrolled';header.append(constraints);
   const scope=el('details');scope.dataset.costScopeDetails='';scope.append(el('summary','Receipt scope details'));
   const pins=el('dl');pins.className='summary-grid';pins.style.overflowWrap='anywhere';
   for(const [name,value] of [
    ['Receipt',d.costStructure.receiptId!],['Trading book',d.costStructure.tradingBookId!],
    ['Constraint revision',d.costStructure.constraintRevision!],
    ['Effective from',displayExactInstant(d.costStructure.effectiveAt!,o.zone())],
    ['Selected operating date',d.costStructure.activeAtRead?'Enrollment effective':'Before enrollment; retained constraints apply'],
   ])pins.append(el('dt',name),el('dd',value));
   scope.append(pins);header.append(scope);
  }
  header.append(meta);detailHost.append(header);

  detailHost.append(renderCrudeParcelVisuals(d,{
   onOpenParcel:id=>{if(!confirmDiscard())return;void o.act(()=>loadParcel(id));},
   registerChart:host=>chartHosts.add(host),
  }));

  const discCard=el('div');discCard.className='card';
  discCard.append(el('h4','Custody discrepancies & conservation constraints'));
  renderGrid(discCard,'crude-parcel-discrepancies',
   ['Comparison','Baseline','Comparison vol.','Delta ('+u+')','Delta %','State','Basis'],
   d.discrepancies.map(x=>[x.label,x.baselineQuantity??'—',x.comparisonQuantity??'—',x.deltaVolume??'—',x.deltaPercent!==null?`${x.deltaPercent}%`:'—',discrepancyStateLabel(x.state),discrepancyBasisLabel(x.basis)]),
   [1,2,3]);
  detailHost.append(discCard);

  const measCard=el('div');measCard.className='card';
  measCard.append(el('h4','Custody measurement tickets (60°F standard volume)'));
  if(d.measurements.length){
   const activeSet=new Set(d.activeMeasurementIds);
   renderGrid(measCard,'crude-parcel-measurements',
    ['Role','Ticket','Rev','Status','Method','Observed ('+o.zone()+')','GOV','Temp','PSIG','API 60°F','CTL','CPL','VCF','GSV','NSV','BS&W %','OBQ/ROB','Evidence'],
    d.measurements.map(m=>[
     labelOf(measurementRoles,m.role),m.ticketKey,String(m.revision),activeSet.has(m.id)?'Active':'Superseded',
     measurementMethodLabel(m.method),displayExactInstant(m.observedAt,o.zone()),
     m.grossObservedVolume??'—',m.observedTemperature!==null?`${m.observedTemperature} ${temperatureUnitLabel(m.temperatureScale)}`:'—',
     m.gaugePressurePsi??'—',m.api60??'—',m.ctl??'—',m.cpl??'—',m.vcf??'—',
     m.grossStandardVolume??'—',m.netStandardVolume,m.bswPercent??'—',m.obqRobVolume??'—',m.evidence,
    ]),[6,8,9,10,11,12,13,14,15,16]);
  }else measCard.append(el('p','No custody measurement tickets recorded yet.'));
  detailHost.append(measCard);

  const allocCard=el('div');allocCard.className='card';
  allocCard.append(el('h4','Trade & owned-inventory allocations'));
  const latestPlan=d.allocationPlans.at(-1);
  if(latestPlan&&latestPlan.kind==='allocate'){
   renderGrid(allocCard,'crude-parcel-allocations',
    ['Role','Custody side','Trade','Revision','Quantity ('+u+')','Native fulfillment'],
    latestPlan.lines.map(l=>[labelOf(allocationRoles,l.role),labelOf(custodySides,l.custodySide),l.tradeReference??'Owned inventory',l.tradeRevision!==null?String(l.tradeRevision):'—',l.quantity,l.role==='owned_inventory'?'Not applicable':l.nativeEventId?'Receipt or reservation linked':'Unfulfilled']),
    [4]);
  }else allocCard.append(el('p',latestPlan?.kind==='release'?'Active allocations were explicitly released.':'No trade or owned-inventory allocations recorded yet.'));
  detailHost.append(allocCard);

  if(d.children.length){
   const childCard=el('div');childCard.className='card';
   childCard.append(el('h4','Split child parcels'));
   renderGrid(childCard,'crude-parcel-children',
    ['Child parcel','Split volume ('+u+')','Effective ('+o.zone()+')','Evidence'],
    d.children.map(c=>[c.childParcelKey,c.quantity,displayExactInstant(c.effectiveAt,o.zone()),c.evidence]),
    [1],{
     rowKeys:d.children.map(c=>c.childParcelId),
     onRowOpen:idx=>{
      const c=d.children[idx];if(!c)return false;
      if(!confirmDiscard())return false;
      void o.act(()=>loadParcel(c.childParcelId));return true;
     },
    });
   detailHost.append(childCard);
  }

  const histCard=el('div');histCard.className='card';
  histCard.append(el('h4',`Delivery behavior timeline (${d.assessment.profile}) & stage history`));
  renderGrid(histCard,'crude-parcel-activities',
   ['Stage / Role','Label','Geometry','From ('+o.zone()+')','Through ('+o.zone()+')','Quantity ('+u+')'],
   d.assessment.activities.map(a=>[a.stage,a.label,a.geometry.kind,displayExactInstant(a.geometry.from,o.zone()),a.geometry.through?displayExactInstant(a.geometry.through,o.zone()):'—',a.quantity]),
   [5]);
  renderGrid(histCard,'crude-parcel-stages',
   ['Stage rev','Stage','Lifting from','Lifting to','Planned ('+u+')','Carrier / batch','Tolerance %','Effective','Evidence'],
   d.stages.map(s=>[String(s.revision),labelOf(parcelStages,s.stage),displayExactInstant(s.liftingFrom,o.zone()),displayExactInstant(s.liftingTo,o.zone()),s.quantity,s.carrierReference,s.discrepancyTolerancePercent??'None',displayExactInstant(s.effectiveAt,o.zone()),s.evidence]),
   [4]);
  detailHost.append(histCard);

  if(b.stage!=='cancelled'){
   opActions.hidden=false;
   const addOp=(kind:string,label:string)=>{
    const btn=el('button',label);btn.type='button';btn.className='secondary';btn.dataset.crudeParcelOp=kind;
    btn.onclick=()=>openEditor(kind);opActions.append(btn);
   };
   addOp('stage','Advance / revise stage');
   addOp('measure','Record custody measurement');
   addOp('governing','Select governing basis');
   addOp('allocate','Save allocations');
   if(d.currentAllocationPlanId&&!d.currentAllocationPlanIsRelease)addOp('release','Release allocations');
   addOp('split','Split parcel');
  }
 }

 function attachEffectivePicker(form:HTMLFormElement){
  const eff=textInput('','','datetime-local');eff.step='1';eff.dataset.crudeParcelField='effectiveAt';
  const zoned=zonedInput(eff,o.zone,o.api);
  form.append(fieldWrap(`Effective instant (${o.zone()})`,eff,'Must fall on the selected UTC operating business date.'));
  return zoned;
 }

 function appendFormFooter(form:HTMLFormElement,submitLabel:string){
  const bar=el('div');bar.className='actions';
  const prevBtn=el('button',submitLabel);prevBtn.type='submit';prevBtn.dataset.crudeParcels='preview-btn';
  const cancelBtn=el('button','Cancel');cancelBtn.type='button';cancelBtn.className='secondary';
  cancelBtn.onclick=()=>clearEditor();
  bar.append(prevBtn,cancelBtn);form.append(bar);
 }

 function openEditor(kind:string){
  const allowed=kind==='create'?canCreate():canEditParcel();
  if(!allowed){get('message').textContent='Return to writable working data with AmendTrade permission to record parcel operations.';return;}
  if(dirty&&activeEditorKind&&activeEditorKind!==kind&&!confirm('Discard unsaved parcel inputs?'))return;
  clearEditor();activeEditorKind=kind;editorForm.hidden=false;

  if(kind==='create'){
   if(!directory)return;
   editorForm.append(el('h3','Create physical crude / liquids parcel'));
   const effZoned=attachEffectivePicker(editorForm);
   const keyIn=textInput('','e.g. CARGO-2026-001');keyIn.dataset.crudeParcelField='parcelKey';
   const modeSel=selectControl(transportModes,'','Choose transport mode…');modeSel.dataset.crudeParcelField='transportMode';
   const entSel=selectControl(directory.choices.legalEntities.map(e=>[`${e.id}|${e.revision}`,`${e.name} (rev ${e.revision})`]),'','Choose legal entity…');entSel.dataset.crudeParcelField='legalEntity';
   const pts=directory.choices.deliveryPoints;
   const ptOpts=pts.map(pt=>[deliveryPointKey(pt),deliveryPointLabel(pt)] as const);
   const origSel=selectControl(ptOpts,'','Choose origin delivery point…');origSel.dataset.crudeParcelField='origin';
   const destSel=selectControl(ptOpts,'','Choose destination delivery point…');destSel.dataset.crudeParcelField='destination';
   const stageSel=selectControl(parcelStages.filter(([c])=>c!=='cancelled'),'','Choose initial stage…');stageSel.dataset.crudeParcelField='stage';
   const fromIn=textInput('','','datetime-local');fromIn.step='1';fromIn.dataset.crudeParcelField='liftingFrom';const fromZ=zonedInput(fromIn,o.zone,o.api);
   const toIn=textInput('','','datetime-local');toIn.step='1';toIn.dataset.crudeParcelField='liftingTo';const toZ=zonedInput(toIn,o.zone,o.api);
   const qtyIn=textInput('','Positive 60°F standard volume');qtyIn.dataset.crudeParcelField='quantity';
   const carIn=textInput('','Vessel / voyage / pipeline batch / railcar ID');carIn.dataset.crudeParcelField='carrierReference';
   const tolIn=textInput('','Optional, e.g. 0.25');tolIn.dataset.crudeParcelField='tolerance';
   const evIn=textInput('','Nomination / lifting schedule reference');evIn.dataset.crudeParcelField='evidence';
   editorForm.append(
    fieldWrap('Parcel key',keyIn),fieldWrap('Transport mode',modeSel),fieldWrap('Owner legal entity',entSel),
    fieldWrap('Origin grade & custody point',origSel),fieldWrap('Destination grade & custody point',destSel),
    fieldWrap('Initial stage',stageSel),fieldWrap(`Lifting window start (${o.zone()})`,fromIn),fieldWrap(`Lifting window end (${o.zone()})`,toIn),
    fieldWrap('Planned quantity (60°F standard volume)',qtyIn),fieldWrap('Carrier / voyage / batch reference',carIn),
    fieldWrap('Discrepancy tolerance % (optional)',tolIn),fieldWrap('Evidence',evIn),
   );
   buildActiveCommand=async()=>{
    const entity=directory!.choices.legalEntities.find(e=>`${e.id}|${e.revision}`===entSel.value);
    const origin=pts.find(pt=>deliveryPointKey(pt)===origSel.value);
    const destination=pts.find(pt=>deliveryPointKey(pt)===destSel.value);
    if(!entity||!origin||!destination)throw Error('Choose legal entity, origin and destination delivery points.');
    return {
     effectiveAt:await effZoned.instant(),
     command:buildCreateCommand({
      parcelKey:keyIn.value,transportMode:modeSel.value,entity,origin,destination,stage:stageSel.value,
      liftingFrom:await fromZ.instant(),liftingTo:await toZ.instant(),quantity:qtyIn.value,
      carrierReference:carIn.value,discrepancyTolerancePercent:tolIn.value,evidence:evIn.value,
     }),
    };
   };
   appendFormFooter(editorForm,'Preview new parcel');
  }else if(kind==='stage'&&detail){
   const cur=detail.stages.at(-1)!;
   editorForm.append(el('h3',`Advance or revise stage (current: ${labelOf(parcelStages,cur.stage)}, rev ${cur.revision})`));
   const effZoned=attachEffectivePicker(editorForm);
   const stageSel=selectControl(parcelStages,cur.stage);stageSel.dataset.crudeParcelField='stage';
   const fromIn=textInput('','','datetime-local');fromIn.step='1';fromIn.dataset.crudeParcelField='liftingFrom';const fromZ=zonedInput(fromIn,o.zone,o.api);fromZ.set(cur.liftingFrom);
   const toIn=textInput('','','datetime-local');toIn.step='1';toIn.dataset.crudeParcelField='liftingTo';const toZ=zonedInput(toIn,o.zone,o.api);toZ.set(cur.liftingTo);
   const qtyIn=textInput(cur.quantity);qtyIn.dataset.crudeParcelField='quantity';
   const carIn=textInput(cur.carrierReference);carIn.dataset.crudeParcelField='carrierReference';
   const tolIn=textInput(cur.discrepancyTolerancePercent??'');tolIn.dataset.crudeParcelField='tolerance';
   const evIn=textInput('','Stage revision evidence');evIn.dataset.crudeParcelField='evidence';
   editorForm.append(
    fieldWrap('Stage',stageSel),fieldWrap(`Lifting window start (${o.zone()})`,fromIn),fieldWrap(`Lifting window end (${o.zone()})`,toIn),
    fieldWrap('Planned quantity',qtyIn),fieldWrap('Carrier / voyage / batch reference',carIn),
    fieldWrap('Discrepancy tolerance % (optional)',tolIn),fieldWrap('Evidence',evIn),
   );
   buildActiveCommand=async()=>({
    effectiveAt:await effZoned.instant(),
    command:{
     kind:'stage',parcelId:detail!.parcel.id,expectedStateVersion:detail!.stateVersion,expectedStageRevision:cur.revision,
     stage:stageSel.value,liftingFrom:await fromZ.instant(),liftingTo:await toZ.instant(),
     quantity:qtyIn.value.trim(),carrierReference:carIn.value.trim(),
     discrepancyTolerancePercent:nullableDecimal(tolIn.value),evidence:evIn.value.trim(),
    },
   });
   appendFormFooter(editorForm,'Preview stage revision');
  }else if(kind==='measure'&&detail){
   editorForm.append(el('h3','Record custody measurement ticket'));
   const effZoned=attachEffectivePicker(editorForm);
   const roleSel=selectControl(measurementRoles,'','Choose custody role…');roleSel.dataset.crudeParcelField='role';
   const ticketIn=textInput('','e.g. BL-001 or OUT-001');ticketIn.dataset.crudeParcelField='ticketKey';
   const supersedeSel=selectControl([['','New ticket (revision 1)'],...detail.choices.activeMeasurements.map(m=>[m.id,`${labelOf(measurementRoles,m.role)} · ${m.ticketKey} (rev ${m.revision}, ${m.netStandardVolume})`] as const)],'');
   supersedeSel.dataset.crudeParcelField='previousMeasurementId';
   const clearStaleSupersede=()=>{
    if(!supersedeSel.value)return;
    const found=detail?.choices.activeMeasurements.find(m=>m.id===supersedeSel.value);
    if(!found||found.role!==roleSel.value||found.ticketKey!==ticketIn.value.trim())supersedeSel.value='';
   };
   supersedeSel.onchange=()=>{
    const found=detail?.choices.activeMeasurements.find(m=>m.id===supersedeSel.value);
    if(found){roleSel.value=found.role;ticketIn.value=found.ticketKey;}
    invalidatePreview();
   };
   roleSel.onchange=()=>{clearStaleSupersede();invalidatePreview();};
   ticketIn.oninput=()=>{clearStaleSupersede();invalidatePreview();};
   const obsIn=textInput('','','datetime-local');obsIn.step='1';obsIn.dataset.crudeParcelField='observedAt';const obsZ=zonedInput(obsIn,o.zone,o.api);
   const methodSel=selectControl([[apiMpms111Method,'API MPMS Ch. 11.1-2004 (Ad2) / ASTM D1250'],[directMeasurementMethod,'Direct certified 60°F NSV']],'','Choose measurement method…');
   methodSel.dataset.crudeParcelField='method';
   const obqIn=textInput('','Optional OBQ/ROB evidence (informational; GOV is net of OBQ/ROB)');obqIn.dataset.crudeParcelField='obqRob';
   const evIn=textInput('','Inspector certificate / LACT meter ticket reference');evIn.dataset.crudeParcelField='evidence';

   const directBox=el('div');
   const nsvIn=textInput('','Positive certified NSV');nsvIn.dataset.crudeParcelField='netStandardVolume';
   const gsvIn=textInput('','Optional certified GSV');gsvIn.dataset.crudeParcelField='grossStandardVolume';
   const dBswIn=textInput('','Optional BS&W % (requires GSV)');dBswIn.dataset.crudeParcelField='directBsw';
   directBox.append(fieldWrap('Certified Net Standard Volume (NSV)',nsvIn),fieldWrap('Certified Gross Standard Volume (GSV, optional)',gsvIn),fieldWrap('BS&W % (optional)',dBswIn));

   // Explicit API MPMS 11.1 fields with zero silent defaults (H5)
   const mpmsBox=el('div');
   const grpSel=selectControl(commodityGroups,'','Choose commodity group…');grpSel.dataset.crudeParcelField='commodityGroup';
   const govIn=textInput('','Gross observed volume (net of free water & OBQ/ROB)');govIn.dataset.crudeParcelField='gov';
   const tempIn=textInput('','Observed temperature (e.g. 85)');tempIn.dataset.crudeParcelField='temp';
   const scaleSel=selectControl(temperatureScales,'','Choose temperature scale…');scaleSel.dataset.crudeParcelField='scale';
   const psigIn=textInput('','Explicit 0–1500 psig (e.g. 0 for atmospheric)');psigIn.dataset.crudeParcelField='psig';
   const densBasisSel=selectControl(densityBases,'','Choose density / gravity basis…');densBasisSel.dataset.crudeParcelField='densityBasis';
   const densIn=textInput('','e.g. 35 for °API or 849.01 for kg/m³');densIn.dataset.crudeParcelField='densityInput';
   const hydChk=el('input');hydChk.type='checkbox';hydChk.dataset.crudeParcelField='hydrometer';
   const bswIn=textInput('','Explicit BS&W % (0 to <100, e.g. 0.25)');bswIn.dataset.crudeParcelField='bsw';
   const mfIn=textInput('','Explicit meter factor (0.5–1.5, e.g. 1)');mfIn.dataset.crudeParcelField='meterFactor';
   const vcfDpIn=textInput('','Explicit 4–8 (standard: 5)','number');vcfDpIn.min='4';vcfDpIn.max='8';vcfDpIn.dataset.crudeParcelField='vcfDp';
   const volDpIn=textInput('','Explicit 0–6 (e.g. 2)','number');volDpIn.min='0';volDpIn.max='6';volDpIn.dataset.crudeParcelField='volDp';
   mpmsBox.append(
    fieldWrap('API MPMS 11.1 commodity group',grpSel),
    fieldWrap('Gross Observed Volume (GOV)',govIn),
    fieldWrap('Observed temperature',tempIn),
    fieldWrap('Temperature scale',scaleSel),
    fieldWrap('Gauge pressure (psig)',psigIn),
    fieldWrap('Density / gravity basis',densBasisSel),
    fieldWrap('Density / gravity value',densIn),
    fieldWrap('Apply glass hydrometer correction (HYC, observed atmospheric basis only)',hydChk),
    fieldWrap('BS&W %',bswIn),
    fieldWrap('Meter factor',mfIn),
    fieldWrap('VCF decimal places (ties to even)',vcfDpIn),
    fieldWrap('Volume decimal places (ties to even)',volDpIn),
   );

   const toggleMethod=()=>{
    directBox.hidden=methodSel.value!==directMeasurementMethod;
    mpmsBox.hidden=methodSel.value!==apiMpms111Method;
   };
   methodSel.onchange=()=>{toggleMethod();invalidatePreview();};
   toggleMethod();

   editorForm.append(
    fieldWrap('Custody role',roleSel),fieldWrap('Ticket key',ticketIn),
    fieldWrap('Supersede existing ticket (optional)',supersedeSel),
    fieldWrap(`Observed timestamp (${o.zone()})`,obsIn,'Must be at or before the effective instant.'),
    fieldWrap('Measurement method',methodSel),
    directBox,mpmsBox,
    fieldWrap('Documented OBQ / ROB evidence (optional)',obqIn,'Informational vessel OBQ/ROB volume; not subtracted from GOV.'),
    fieldWrap('Evidence',evIn),
   );
   buildActiveCommand=async()=>({
    effectiveAt:await effZoned.instant(),
    command:buildMeasureCommand({
     parcelId:detail!.parcel.id,expectedStateVersion:detail!.stateVersion,
     role:roleSel.value,ticketKey:ticketIn.value,
     expectedPreviousMeasurementId:supersedeSel.value||null,
     observedAt:await obsZ.instant(),method:methodSel.value,
     netStandardVolume:nsvIn.value,grossStandardVolume:gsvIn.value,
     commodityGroup:grpSel.value,grossObservedVolume:govIn.value,
     observedTemperature:tempIn.value,temperatureScale:scaleSel.value,
     gaugePressurePsi:psigIn.value,densityBasis:densBasisSel.value,densityInput:densIn.value,
     glassHydrometerCorrection:hydChk.checked,
     bswPercent:methodSel.value===directMeasurementMethod?dBswIn.value:bswIn.value,
     meterFactor:mfIn.value,vcfDecimalPlaces:vcfDpIn.value,volumeDecimalPlaces:volDpIn.value,
     obqRobVolume:obqIn.value,evidence:evIn.value,
    }),
   });
   appendFormFooter(editorForm,'Preview custody measurement & VCF');
  }else if(kind==='governing'&&detail){
   const curG=detail.currentGoverning;
   editorForm.append(el('h3',`Select governing quantity bases (rev ${curG.revision})`));
   const effZoned=attachEffectivePicker(editorForm);
   const ticketOpts:(readonly [string,string])[]=detail.choices.activeMeasurements.map(m=>[m.id,`${labelOf(measurementRoles,m.role)} · ${m.ticketKey} rev ${m.revision} (${m.netStandardVolume} ${detail!.parcel.unitSymbol})`] as const);
   const seenIds=new Set(ticketOpts.map(([id])=>id));
   for(const pinnedId of [curG.supplyMeasurementId,curG.dispositionMeasurementId]){
    if(pinnedId&&!seenIds.has(pinnedId)){
     const m=detail.measurements.find(x=>x.id===pinnedId);
     if(m){
      seenIds.add(pinnedId);
      ticketOpts.push([m.id,`${labelOf(measurementRoles,m.role)} · ${m.ticketKey} rev ${m.revision} (${m.netStandardVolume} ${detail.parcel.unitSymbol}) (Superseded)`]);
     }
    }
   }
   const basisOpts=[['planned_schedule','Planned schedule quantity'],['measurement_ticket','Pinned custody measurement ticket']] as const;
   const supKind=selectControl(basisOpts,curG.supplyBasisKind);supKind.dataset.crudeParcelField='supplyBasisKind';
   const supMeas=selectControl(ticketOpts,curG.supplyMeasurementId??'','Choose measurement ticket…');supMeas.dataset.crudeParcelField='supplyMeasurementId';
   const dispKind=selectControl(basisOpts,curG.dispositionBasisKind);dispKind.dataset.crudeParcelField='dispositionBasisKind';
   const dispMeas=selectControl(ticketOpts,curG.dispositionMeasurementId??'','Choose measurement ticket…');dispMeas.dataset.crudeParcelField='dispositionMeasurementId';
   const evIn=textInput('','Commercial governing basis agreement reference');evIn.dataset.crudeParcelField='evidence';
   const syncGov=()=>{supMeas.parentElement!.hidden=supKind.value!=='measurement_ticket';dispMeas.parentElement!.hidden=dispKind.value!=='measurement_ticket';};
   supKind.onchange=()=>{syncGov();invalidatePreview();};dispKind.onchange=()=>{syncGov();invalidatePreview();};
   editorForm.append(
    fieldWrap('Supply governing basis',supKind),fieldWrap('Supply governing ticket',supMeas),
    fieldWrap('Disposition governing basis',dispKind),fieldWrap('Disposition governing ticket',dispMeas),
    fieldWrap('Evidence',evIn),
   );
   syncGov();
   buildActiveCommand=async()=>({
    effectiveAt:await effZoned.instant(),
    command:{
     kind:'governing',parcelId:detail!.parcel.id,expectedStateVersion:detail!.stateVersion,expectedGoverningRevision:curG.revision,
     supplyBasisKind:supKind.value,supplyMeasurementId:supKind.value==='measurement_ticket'?supMeas.value||null:null,
     dispositionBasisKind:dispKind.value,dispositionMeasurementId:dispKind.value==='measurement_ticket'?dispMeas.value||null:null,
     evidence:evIn.value.trim(),
    },
   });
   appendFormFooter(editorForm,'Preview governing basis selection');
  }else if(kind==='allocate'&&detail){
   editorForm.append(el('h3','Complete-replacement trade & owned-inventory allocations'));
   const effZoned=attachEffectivePicker(editorForm);
   const rowsHost=el('div');rowsHost.dataset.crudeParcels='alloc-rows';
   type RowRef={role:HTMLSelectElement;side:HTMLSelectElement;trade:HTMLSelectElement;native:HTMLSelectElement;qty:HTMLInputElement;wrap:HTMLElement};
   const rowRefs:RowRef[]=[];
   const addLine=(init?:{role:string;custodySide:string;tradeId:string|null;tradeRevision:number|null;quantity:string;nativeEventId?:string|null})=>{
    const wrap=el('div');wrap.className='actions';wrap.dataset.crudeParcels='alloc-row';
    const role=selectControl(allocationRoles,init?.role??'','Choose role…');role.dataset.crudeParcelLine='role';role.setAttribute('aria-label','Allocation role');
    const side=selectControl(custodySides,init?.custodySide??'','Choose custody side…');side.dataset.crudeParcelLine='custodySide';side.setAttribute('aria-label','Custody side');
    const trade=el('select');trade.dataset.crudeParcelLine='trade';trade.setAttribute('aria-label','Compatible trade');
    const native=el('select');native.dataset.crudeParcelLine='nativeEvent';native.setAttribute('aria-label','Existing native receipt or reservation (optional)');
    let initialNative=init?.nativeEventId??'';
    const fillNative=()=>{
     const list=role.value==='supply'?detail!.choices.supplyTrades:role.value==='sale'?detail!.choices.saleTrades:[];
     const events=list.find(t=>`${t.tradeId}|${t.tradeRevision}`===trade.value)?.nativeEvents??[];
     const previous=initialNative||native.value;initialNative='';
     native.replaceChildren(new Option('No native fulfillment selected',''),...events.map(e=>new Option(`${e.businessKey} · ${e.quantity}`,e.id)));
     native.value=events.some(e=>e.id===previous)?previous:'';native.hidden=role.value==='owned_inventory';
    };
    trade.onchange=()=>{fillNative();invalidatePreview();};
    const qty=textInput(init?.quantity??'','Quantity');qty.dataset.crudeParcelLine='quantity';qty.setAttribute('aria-label','Allocation quantity');
    const rm=el('button','Remove');rm.type='button';rm.className='secondary';
    let initialTrade=init?.tradeId?`${init.tradeId}|${init.tradeRevision}`:'';
    const fillTrades=()=>{
     const list=role.value==='supply'?detail!.choices.supplyTrades:role.value==='sale'?detail!.choices.saleTrades:[];
     const filtered=side.value?list.filter(t=>side.value==='origin'?t.matchesOrigin:t.matchesDestination):[];
     const prev=trade.value;
     trade.replaceChildren(new Option(role.value==='owned_inventory'?'No trade (owned stock)':'Choose compatible trade…',''));
     for(const t of filtered)trade.append(new Option(`${t.tradeReference} rev ${t.tradeRevision} (avail ${t.remainingAvailable} / ${t.contractQuantity})`,`${t.tradeId}|${t.tradeRevision}`));
     trade.hidden=role.value==='owned_inventory';
     if(initialTrade&&filtered.some(t=>`${t.tradeId}|${t.tradeRevision}`===initialTrade)){
      trade.value=initialTrade;initialTrade='';
     }else{
      initialTrade='';
      if(filtered.some(t=>`${t.tradeId}|${t.tradeRevision}`===prev))trade.value=prev;
     }
     fillNative();
    };
    role.onchange=()=>{fillTrades();invalidatePreview();};side.onchange=()=>{fillTrades();invalidatePreview();};
    fillTrades();
    rm.onclick=()=>{const i=rowRefs.findIndex(r=>r.wrap===wrap);if(i>=0)rowRefs.splice(i,1);wrap.remove();invalidatePreview();};
    wrap.append(role,side,trade,native,qty,rm);rowsHost.append(wrap);
    rowRefs.push({role,side,trade,native,qty,wrap});
   };
   const prevPlan=detail.allocationPlans.at(-1);
   if(prevPlan&&prevPlan.kind==='allocate'&&prevPlan.lines.length)for(const l of prevPlan.lines)addLine(l);
   else addLine();
   const addBtn=el('button','Add allocation line');addBtn.type='button';addBtn.className='secondary';addBtn.dataset.crudeParcels='add-alloc-line';
   addBtn.onclick=()=>{addLine();invalidatePreview();};
   const evIn=textInput('','Commercial allocation instructions');evIn.dataset.crudeParcelField='evidence';
   editorForm.append(rowsHost,addBtn,fieldWrap('Evidence',evIn));
   buildActiveCommand=async()=>({
    effectiveAt:await effZoned.instant(),
    command:buildAllocationCommand({
     parcelId:detail!.parcel.id,expectedStateVersion:detail!.stateVersion,
     expectedAllocationPlanId:detail!.currentAllocationPlanId,
     lines:rowRefs.map(r=>{
      const [tid,trev]=r.trade.value?r.trade.value.split('|'):['',''];
      return {role:r.role.value,custodySide:r.side.value,tradeId:tid||null,tradeRevision:trev?Number(trev):null,quantity:r.qty.value,nativeEventId:r.native.value||null};
     }),
     evidence:evIn.value,
    }),
   });
   appendFormFooter(editorForm,'Preview allocations');
  }else if(kind==='release'&&detail&&detail.currentAllocationPlanId&&!detail.currentAllocationPlanIsRelease){
   editorForm.append(el('h3','Release active parcel allocations'));
   const effZoned=attachEffectivePicker(editorForm);
   const evIn=textInput('','Release evidence');evIn.dataset.crudeParcelField='evidence';
   editorForm.append(fieldWrap('Evidence',evIn));
   buildActiveCommand=async()=>({
    effectiveAt:await effZoned.instant(),
    command:{kind:'release',parcelId:detail!.parcel.id,expectedStateVersion:detail!.stateVersion,expectedAllocationPlanId:detail!.currentAllocationPlanId!,evidence:evIn.value.trim()},
   });
   appendFormFooter(editorForm,'Preview release');
  }else if(kind==='split'&&detail){
   const cur=detail.stages.at(-1)!;
   editorForm.append(el('h3',`Split daughter parcel off ${detail.parcel.parcelKey}`));
   const effZoned=attachEffectivePicker(editorForm);
   const keyIn=textInput('','Daughter parcel key, e.g. '+detail.parcel.parcelKey+'-B');keyIn.dataset.crudeParcelField='childParcelKey';
   const modeSel=selectControl(transportModes,'','Choose transport mode…');modeSel.dataset.crudeParcelField='childTransportMode';
   const pts=detail.choices.deliveryPoints;
   const ptOpts=pts.map(pt=>[deliveryPointKey(pt),deliveryPointLabel(pt)] as const);
   const origSel=selectControl(ptOpts,'','Choose child origin point…');origSel.dataset.crudeParcelField='childOrigin';
   const destSel=selectControl(ptOpts,'','Choose child destination point…');destSel.dataset.crudeParcelField='childDestination';
   const fromIn=textInput('','','datetime-local');fromIn.step='1';fromIn.dataset.crudeParcelField='childLiftingFrom';const fromZ=zonedInput(fromIn,o.zone,o.api);fromZ.set(cur.liftingFrom);
   const toIn=textInput('','','datetime-local');toIn.step='1';toIn.dataset.crudeParcelField='childLiftingTo';const toZ=zonedInput(toIn,o.zone,o.api);toZ.set(cur.liftingTo);
   const qtyIn=textInput('','Positive split volume');qtyIn.dataset.crudeParcelField='quantity';
   const carIn=textInput('','Vessel / barge / batch reference');carIn.dataset.crudeParcelField='carrierReference';
   const tolIn=textInput('','Optional, e.g. 0.25');tolIn.dataset.crudeParcelField='tolerance';
   const evIn=textInput('','Parcel split instruction');evIn.dataset.crudeParcelField='evidence';
   editorForm.append(
    fieldWrap('Child parcel key',keyIn),fieldWrap('Child transport mode',modeSel),
    fieldWrap('Child origin custody point',origSel),fieldWrap('Child destination custody point',destSel),
    fieldWrap(`Child lifting start (${o.zone()})`,fromIn),fieldWrap(`Child lifting end (${o.zone()})`,toIn),
    fieldWrap('Split quantity (60°F standard volume)',qtyIn),fieldWrap('Carrier / voyage / batch reference',carIn),
    fieldWrap('Discrepancy tolerance % (optional)',tolIn),fieldWrap('Evidence',evIn),
   );
   buildActiveCommand=async()=>{
    const origin=pts.find(pt=>deliveryPointKey(pt)===origSel.value);
    const dest=pts.find(pt=>deliveryPointKey(pt)===destSel.value);
    if(!modeSel.value||!origin||!dest)throw Error('Choose child transport mode, origin and destination delivery points.');
    return {
     effectiveAt:await effZoned.instant(),
     command:{
      kind:'split',parcelId:detail!.parcel.id,expectedStateVersion:detail!.stateVersion,
      childParcelKey:keyIn.value.trim(),childTransportMode:modeSel.value,
      childOriginFacilityCode:origin.facilityCode,childOriginCustodyPointCode:origin.custodyPointCode,
      childDestinationFacilityCode:dest.facilityCode,childDestinationCustodyPointCode:dest.custodyPointCode,
      childLiftingFrom:await fromZ.instant(),childLiftingTo:await toZ.instant(),
      quantity:qtyIn.value.trim(),carrierReference:carIn.value.trim(),
      discrepancyTolerancePercent:nullableDecimal(tolIn.value),evidence:evIn.value.trim(),
     },
    };
   };
   appendFormFooter(editorForm,'Preview parcel split');
  }
  editorForm.oninput=()=>invalidatePreview();
  sync();
 }

 function drawPreview(res:ParcelPreviewResponse){
  previewHost.replaceChildren();
  const card=el('div');card.className='card';
  card.append(el('h4',`Reviewed preview · ${res.kind}`));
  if(res.computedMeasurement){
   const m=res.computedMeasurement,dl=el('dl');dl.className='summary-grid';
   const kv=(k:string,v:string|null)=>{if(v!==null)dl.append(el('dt',k),el('dd',v));};
   kv('Method',m.method);kv('Base density 60°F (kg/m³)',m.density60KgM3);kv('API gravity 60°F',m.api60);
   kv('CTL',m.ctl);kv('CPL',m.cpl);kv('Rounded VCF (CTPL)',m.vcf);
   kv('Gross Standard Volume (GSV)',m.grossStandardVolume);kv('Net Standard Volume (NSV)',m.netStandardVolume);
   kv('BS&W %',m.bswPercent);kv('OBQ / ROB evidence',m.obqRobVolume);
   card.append(dl);
  }
  if(res.preview){
   const b=res.preview.balances,dl=el('dl');dl.className='summary-grid';
   dl.append(
    el('dt','Post-change stage'),el('dd',labelOf(parcelStages,b.stage)),
    el('dt','Supply gov. / net / alloc.'),el('dd',`${b.supplyGoverningQuantity} / ${b.netSupplyCapacity} / ${b.supplyAllocated}`),
    el('dt','Disp. gov. / net / sales / stock'),el('dd',`${b.dispositionGoverningQuantity} / ${b.netDispositionCapacity} / ${b.saleAllocated} / ${b.ownedInventoryAllocated}`),
    el('dt','Split-out volume'),el('dd',b.totalSplitOut),
   );
   card.append(dl);
  }else if(res.acknowledgement){
   const note=el('p','This command matches the current recorded head. Recording will acknowledge the existing fact without creating a duplicate.');
   note.className='field-help';card.append(note);
  }
  const btn=el('button',res.acknowledgement?'Acknowledge existing fact':'Record reviewed operation');btn.type='button';btn.dataset.crudeParcels='record';
  btn.onclick=()=>void o.act(recordReviewed);
  card.append(btn);previewHost.append(card);sync();
 }

 async function previewActive(){
  if(!buildActiveCommand)return;
  const ownerId=(detail??directory)?.ownerId;
  if(!ownerId)throw Error('Refresh the parcel workspace before previewing.');
  const {effectiveAt,command}=await buildActiveCommand();
  const operationId=crypto.randomUUID();
  const body={context:o.context(),ownerId,operationId,effectiveAt,command};
  get('message').textContent='Reviewing parcel command with backend…';
  const res=await o.api<ParcelPreviewResponse>('crude/parcels/preview',body);
  reviewed={body,preview:res,operationId};
  get('message').textContent=res.acknowledgement
   ?'Preview matches the current recorded head. Review and acknowledge or cancel.'
   :'Preview complete. Review computed values and record to commit.';
  drawPreview(res);
 }

 async function recordReviewed(){
  if(!reviewed)return;
  const req:RequestCommand={path:'crude/parcels/record',operationId:reviewed.operationId,body:reviewed.body};
  await sendWrite(req);
 }

 async function sendWrite(req:RequestCommand){
  checkedAbsent=undefined;
  const previouslyUncertain=pending.command===req?pending.sending():false;
  pending.command={...req,uncertain:true};retain();sync();
  get('message').textContent='Recording parcel operation…';
  try{
   const res=await o.api<ParcelPreviewResponse>(req.path,req.body);
   pending.clear();retain();
   const targetId=res.parcelId;
   clearEditor();
   get('message').textContent=res.acknowledgement?'Original parcel operation acknowledged without creating a duplicate.':'Parcel operation recorded.';
   await loadDirectory();
   if(targetId)await loadParcel(targetId);
  }catch(error){
   const code=(error as {code?:string})?.code;
   pending.failed(code,previouslyUncertain);retain();
   get('message').textContent=pending.command?'Parcel operation outcome is unconfirmed. Check status or retry the original request.':errorText(error);
   sync();
  }
 }

 async function checkPendingStatus(){
  if(!pending.command)return;
  const ownerId=(detail??directory)?.ownerId??(pending.command.body as {ownerId?:string})?.ownerId??'';
  const res=await o.api<{found:boolean;parcelId?:string;kind?:string}>('crude/parcels/status',{operationId:pending.command.operationId,ownerId});
  if(res.found){
   pending.clear();checkedAbsent=undefined;retain();clearEditor();
   get('message').textContent='Confirmed: the original parcel operation was recorded.';
   await loadDirectory();if(res.parcelId)await loadParcel(res.parcelId);
  }else{
   checkedAbsent={command:pending.command,actor:o.identity()};
   get('message').textContent='Original operation was not found on the server. You may retry it or dismiss the local request.';
  }
  sync();
 }

 async function loadDirectory(){
  const epoch=++generation;reading=true;sync();
  try{
   const res=await o.api<ParcelDirectoryResponse>('crude/parcels/directory',{
    context:o.context(),
    search:searchInput.value.trim()||null,
    transportMode:modeFilter.value||null,
    stage:stageFilter.value||null,
    page,pageSize:50,
   });
   if(epoch!==generation)return;
   if(res.profile!==crudeParcelProfile)throw Error('Unexpected crude parcel profile.');
   directory=res;drawDirectory();drawContext();
  }finally{if(epoch===generation){reading=false;sync();}}
 }

 async function loadParcel(id:string,refreshCosts=true,clearCostEditor=false){
  const epoch=++generation;reading=true;selectedId=id;clearEditor();sync();
  try{
   const res=await o.api<ParcelDetailResponse>('crude/parcels/read',{context:o.context(),parcelId:id});
   if(epoch!==generation)return;
   if(res.profile!==crudeParcelProfile)throw Error('Unexpected crude parcel profile.');
   detail=res;drawDetail();drawContext();o.inspected?.(res);
   if(refreshCosts)await costs.load(id,clearCostEditor);
  }finally{if(epoch===generation){reading=false;sync();}}
 }

 get<HTMLButtonElement>('new').onclick=()=>openEditor('create');
 get<HTMLButtonElement>('refresh').onclick=()=>{if(!confirmDiscard())return;void o.act(async()=>{await loadDirectory();if(selectedId)await loadParcel(selectedId,true,true);else await costs.load(undefined,true);});};
 get<HTMLButtonElement>('prev').onclick=()=>{if(page>1){page--;void o.act(loadDirectory);}};
 get<HTMLButtonElement>('next').onclick=()=>{if(directory?.hasMore){page++;void o.act(loadDirectory);}};
 get<HTMLFormElement>('filters').onsubmit=e=>{e.preventDefault();page=1;void o.act(loadDirectory);};
 editorForm.onsubmit=e=>{e.preventDefault();void o.act(async()=>{try{await previewActive();}catch(error){get('message').textContent=errorText(error);sync();}});};
 get<HTMLButtonElement>('status').onclick=()=>void o.act(checkPendingStatus);
 get<HTMLButtonElement>('retry').onclick=()=>void o.act(async()=>{if(pending.command)await sendWrite(pending.command);});
 get<HTMLButtonElement>('dismiss').onclick=()=>{if(!canDismiss())return;pending.clear();checkedAbsent=undefined;retain();get('message').textContent='Checked local parcel request dismissed.';sync();};

 return {
  async load(id?:string){
   restore();
   const hasDate=(()=>{try{return !!o.context().effectiveOn;}catch{return false;}})();
   if(!hasDate){
    clearAllCharts();directory=undefined;detail=undefined;selectedId='';detailHost.replaceChildren();opActions.hidden=true;get('directory').replaceChildren();o.inspected?.(null);
    await costs.load();
    sync();
    return;
   }
   await loadDirectory();
   const target=id??(selectedId&&directory?.parcels.some(p=>p.id===selectedId)?selectedId:'');
   if(target)await loadParcel(target);
   else{clearAllCharts();detail=undefined;selectedId='';detailHost.replaceChildren();opActions.hidden=true;o.inspected?.(null);await costs.load();}
   sync();
  },
  selected:()=>selectedId||null,
  sync,
  edited:()=>dirty||!!pending.command||costs.edited(),
  unconfirmed:()=>!!pending.command||costs.unconfirmed(),
  leave(returningToWorking=false){
   if(pending.command||(!returningToWorking&&costs.unconfirmed())||!confirmDiscard())return false;
   clearAllCharts();return true;
  },
  refresh(){drawDirectory();drawDetail();drawContext();costs.refresh();sync();},
  reset(){generation++;clearAllCharts();directory=undefined;detail=undefined;selectedId='';clearEditor();detailHost.replaceChildren();get('directory').replaceChildren();get('message').textContent='';costs.reset();sync();},
 };
}
