import {emptyGridLayout,renderDataGrid} from './data-grid.js';
import type {DescribedOperationsOptions} from './described-operations-view.js';
import {amountText} from './amount-display.js';
import {choosePrice,money,monthLabel,offerNote,placeKey,placeLine,previewLines,priceStatus,type Preview,type StoreLot,type StorePlace,type StoreRead} from './crude-store-model.js';
import {displayExactInstant,displayInstant,displayName} from './market-view.js';
import {PendingCommand,actorTransport,restoreTradeRequest,type RequestCommand} from './pending-command.js';
import {userZone} from './user-time-display.js';
import {zonedInput} from './user-time.js';
import {valuationReason} from './valuation-status.js';

export type CrudeStoreOptions=Pick<DescribedOperationsOptions,'api'|'act'|'busy'|'pendingElsewhere'|'zone'|'identity'|'changed'>&{
 /** The market close and knowledge the page reads, or null when no close is chosen. */
 closeContext:()=>Record<string,unknown>|null};
const path='crude/inventory/price',storage='openetrm.crude.store.request.';

/** The barrels in store by book, grade and tank, and the published price that somebody chose to value them. */
export function setupCrudeStore(root:HTMLElement,o:CrudeStoreOptions){
 root.classList.add('facility-operations');
 root.innerHTML=`<div class="card"><div class="card-heading"><h2>Crude in store</h2><button data-store="refresh" type="button" class="secondary">Refresh</button></div>
  <p class="field-help">Accepted barrels that are not yet dispatched, valued at the published price chosen for their book, grade and tank. A price that expires is not replaced until somebody chooses another one.</p>
  <p data-store="message" role="status"></p><div data-store="places" role="group" aria-label="Crude in store by place"></div></div>
  <div data-store="pending" class="operations-recovery" hidden><p role="status">The previous price choice is not yet confirmed. Check its status or send the original request again before you choose another price.</p>
   <button data-store="status" type="button">Check original request status</button><button data-store="retry" type="button" class="secondary">Send original request again</button><button data-store="discard" type="button" class="secondary">Discard request</button></div>
  <section data-store="detail" class="card" hidden><h3 data-store="title"></h3><p data-store="now"></p>
   <h4>Receipts in store</h4><div data-store="lots"></div><h4>Prices chosen</h4><div data-store="history"></div>
   <p data-store="reader" class="field-help" hidden></p>
   <form data-store="form" hidden><h4>Choose a price</h4><div class="schedule-fields">
    <label>Published price<select name="contract" required></select></label>
    <label>Applies from · <span data-store="zone"></span><input name="effectiveAt" type="datetime-local" step="1" required></label>
    <label>Reason<input name="evidence" maxlength="500" required></label></div>
    <p data-store="offers" class="field-help"></p>
    <div class="schedule-actions"><button type="submit" class="secondary">Preview</button><button data-store="record" type="button" disabled>Record price</button></div></form><dl data-store="preview" class="lifecycle-review-facts"></dl></section>`;
 const get=<T extends HTMLElement>(name:string)=>root.querySelector<T>(`[data-store="${name}"]`)!;
 const form=get<HTMLFormElement>('form'),contract=form.querySelector<HTMLSelectElement>('select')!,evidence=form.querySelector<HTMLInputElement>('[name=evidence]')!;
 get('zone').append(userZone(o.zone()));
 const effective=zonedInput(form.querySelector<HTMLInputElement>('[name=effectiveAt]')!,o.zone,o.api,{allowNow:true});
 const pending=new PendingCommand(code=>!!code&&!code.endsWith('outcome_unknown')&&(code.startsWith('crude_stock_price_')||['access_denied','historical_read_only','numeric_format','request_format'].includes(code)));
 const transport=actorTransport<RequestCommand>(()=>storage+o.identity(),()=>sessionStorage);
 let actor='',generation=0,edit=0,reading=false,dirty=false,absent=false,view:StoreRead|undefined,shown='',selected='';
 let reviewed:Record<string,unknown>|undefined;
 const grids=new Map<string,{destroy:()=>void}>();
 const scope=()=>JSON.stringify([o.identity(),o.closeContext()]);
 const current=()=>view!==undefined&&shown===scope();
 const place=()=>current()?view!.places.find(p=>placeKey(p.place)===selected):undefined;
 const working=()=>o.closeContext()?.knowledgeMode==='current';
 const blocked=()=>o.busy()||reading||!!pending.command||!!o.pendingElsewhere?.();
 const say=(text:string)=>{get('message').textContent=text;};
 function retain(){transport.write(pending.command);o.changed();}
 function restore(){
  if(actor===o.identity())return;
  actor=o.identity();pending.clear();absent=false;
  const saved=restoreTradeRequest(transport.read());
  if(saved?.path===path)pending.command={...saved,uncertain:true};
 }
 function sync(){
  restore();
  if(view&&!current()){clear();say('The close or the account changed. Refresh the barrels in store.');}
  const locked=blocked();
  get<HTMLButtonElement>('refresh').disabled=locked;
  for(const control of form.querySelectorAll<HTMLInputElement|HTMLSelectElement|HTMLButtonElement>('input,select,button'))control.disabled=locked||!working()||!place()?.options.length;
  get<HTMLButtonElement>('record').disabled=locked||!working()||!reviewed;
  get('pending').hidden=!pending.command;
  get<HTMLButtonElement>('status').disabled=get<HTMLButtonElement>('retry').disabled=o.busy()||reading;
  get<HTMLButtonElement>('discard').disabled=o.busy()||reading||!absent;
 }
 function draw(name:string,headers:string[],rows:string[][],displayRows:string[][],numeric:number[],rowKeys:string[],open?:(index:number)=>boolean){
  grids.get(name)?.destroy();const host=get(name);host.replaceChildren();
  grids.set(name,renderDataGrid(host,'crude-store-'+name,scope()+(name==='places'?'':selected),headers,rows,numeric,blocked,
   {keys:headers.map((_,i)=>'c'+i),rowKeys,displayRows,layout:emptyGridLayout(),onLayout:()=>{},stretch:true,...(open?{onRowOpen:open,onRowSelect:open}:{})}));
 }
 function drawPlaces(){
  if(!view)return;
  if(!view.places.length){grids.get('places')?.destroy();grids.delete('places');get('places').textContent='No crude in store, and no price chosen, at this close.';return;}
  const rows=view.places,cells=(value:(p:StorePlace)=>string)=>rows.map(p=>[displayName(p.book),displayName(p.grade),displayName(p.facility),displayName(p.custodyPoint),p.quantity,p.unit,
   p.price?monthLabel(p.price):'—',priceStatus(p,o.zone()),p.value===null?p.unavailableReason===null?'—':valuationReason(p.unavailableReason,'crude_in_store'):value(p),p.currency]);
  draw('places',['Book','Grade','Facility','Tank','Barrels','Unit','Price','Price status','Value','Currency'],
   cells(p=>p.value!),cells(p=>amountText(p.value!,'money')),[4],rows.map(p=>placeKey(p.place)),index=>{
    if(blocked()||dirty&&!confirm('Discard the price you were choosing?'))return false;
    selected=placeKey(rows[index].place);clearForm();drawDetail();sync();return true;});
 }
 function drawDetail(){
  const p=place();get('detail').hidden=!p;if(!p)return;
  get('title').textContent=`${displayName(p.grade)} · ${displayName(p.custodyPoint)} · ${displayName(p.book)}`;
  get('now').textContent=placeLine(p,o.zone());
  const lots=view!.lots.filter(l=>placeKey(l.place)===selected);
  const received=(value:(l:StoreLot)=>string)=>lots.map(l=>[l.tradeReference,displayInstant(l.receivedAt,o.zone()),l.quantity,l.reserved,value(l),l.currency]);
  draw('lots',['Trade','Received · '+o.zone(),'Barrels','Reserved for sale','Value','Currency'],received(l=>l.value??''),received(l=>l.value===null?'—':amountText(l.value,'money')),[2,3,4],lots.map(l=>l.receiptId));
  const chosen=p.history.map(h=>[monthLabel(h),displayInstant(h.effectiveAt,o.zone()),displayInstant(h.expiryAt,o.zone()),h.chosenBy,h.evidence,displayInstant(h.measuredAt,o.zone()),h.quantity,h.priceBasisChange===null?'—':money(h.priceBasisChange,p.currency)]);
  draw('history',['Price','Applies from · '+o.zone(),'Expires · '+o.zone(),'Chosen by','Reason','Measured at · '+o.zone(),'Barrels measured','Change from the new price alone'],chosen,chosen,[6],p.history.map(h=>h.id));
  form.hidden=!view!.canChoosePrice||!working();get('reader').hidden=!form.hidden;
  get('reader').textContent=working()?'Your role can read these prices. Choosing one needs permission to run valuations.':'This is a historical view. Return to current knowledge to choose a price.';
  const offers=get('offers');offers.textContent=offerNote(p);offers.hidden=!offers.textContent;
  const kept=contract.value;contract.replaceChildren(new Option('Choose…',''),...p.options.map(x=>new Option(`${monthLabel(x)} · expires ${displayExactInstant(x.expiryAt,o.zone())}`,x.contractId)));
  if(p.options.some(x=>x.contractId===kept))contract.value=kept;
 }
 function forget(){edit++;reviewed=undefined;get('preview').replaceChildren();}
 function clearForm(){forget();form.reset();effective.clear();dirty=false;o.changed();}
 function clear(){generation++;view=undefined;selected='';clearForm();for(const grid of grids.values())grid.destroy();grids.clear();for(const name of ['places','lots','history'])get(name).replaceChildren();get('detail').hidden=true;}
 /** Reads the barrels again. `keep` leaves what the person entered, to be previewed again against what is read. */
 async function load(keep=false){
  restore();const context=o.closeContext();
  if(!context){clear();say('Choose a market close in the Blotter to value the barrels in store.');sync();return;}
  const epoch=++generation,started=scope();reading=true;say('Reading the barrels in store…');sync();
  try{
   const read=await o.api<StoreRead>('crude/inventory/read',{context:{...context,convention:'physical_crude_fixed_volume_v1'},bookIds:[],portfolioIds:[]});
   if(epoch!==generation||started!==scope())return;
   view=read;shown=started;if(keep)forget();else clearForm();say('');drawPlaces();drawDetail();
  }catch(error){if(epoch===generation){clear();say('The barrels in store could not be read. Refresh to try again.');}throw error;}
  finally{reading=false;sync();}
 }
 /** Somebody else's choice or movement came first: show it, and keep what was entered. A failed read says so itself. */
 async function showChanged(error:unknown){
  if(['crude_stock_price_conflict','crude_stock_price_moved'].includes((error as {code?:string}).code??''))await load(true).catch(()=>undefined);
 }
 async function preview(){
  const p=place(),context=o.closeContext();if(!p||!context)throw Error('Choose a place first.');
  const edited=edit,started=scope(),zone=o.zone(),at=await effective.instant();
  const body=choosePrice(context,p,contract.value,at,evidence.value);
  const result=await o.api<Preview>(path+'/preview',body).catch(async error=>{await showChanged(error);throw error;});
  if(edited!==edit||started!==scope()||zone!==o.zone())return;
  reviewed=body;get('preview').replaceChildren(...previewLines(result,p).flatMap(([name,value])=>[Object.assign(document.createElement('dt'),{textContent:name}),Object.assign(document.createElement('dd'),{textContent:value})]));sync();
 }
 /** Says what was recorded, also when the barrels cannot be read again after it. */
 async function reread(done:string){
  try{await load();say(done);}catch{say(`${done} The barrels in store could not be read again. Refresh to see them.`);}
 }
 async function send(command:RequestCommand){
  const uncertain=pending.command===command?pending.sending():false,owner=o.identity();absent=false;
  pending.command={...command,uncertain:true};retain();sync();
  try{
   const recorded=await o.api<{unchanged:boolean}>(command.path,command.body);if(owner!==o.identity())return;
   pending.clear();retain();await reread(recorded.unchanged?'This price was already chosen for the same reason, so nothing changed.':'Price recorded.');
  }catch(error){
   if(owner===o.identity()){pending.failed((error as {code?:string}).code,uncertain);retain();if(!pending.command)await showChanged(error);}
   sync();throw error;
  }
 }
 async function check(){
  const command=pending.command;if(!command)return;
  const outcome=await o.api<{priceId?:string}>(path+'/status',{operationId:command.operationId});
  if(pending.command!==command)return;
  if(outcome.priceId){pending.clear();retain();await reread('The original price choice was recorded.');}
  else{absent=true;say('The original price choice was not recorded. Send it again or discard it.');}
  sync();
 }
 form.oninput=form.onchange=()=>{forget();dirty=true;o.changed();sync();};
 form.onsubmit=event=>{event.preventDefault();void o.act(preview);};
 get<HTMLButtonElement>('record').onclick=()=>void o.act(async()=>{if(!reviewed)throw Error('Preview the price first.');await send({path,operationId:String(reviewed.operationId),body:reviewed});});
 get<HTMLButtonElement>('refresh').onclick=()=>{if(!dirty||confirm('Discard the price you were choosing?'))void o.act(()=>load());};
 get<HTMLButtonElement>('status').onclick=()=>void o.act(check);
 get<HTMLButtonElement>('retry').onclick=()=>void o.act(async()=>{if(pending.command)await send(pending.command);});
 get<HTMLButtonElement>('discard').onclick=()=>{if(absent){pending.clear();absent=false;retain();say('The request was discarded.');sync();}};
 return{load:()=>load(),sync,edited:()=>dirty||!!pending.command,unconfirmed:()=>!!pending.command,
  leave:()=>{if(pending.command||dirty&&!confirm('Discard the price you were choosing?'))return false;clearForm();return true;},
  refresh(){get('zone').replaceChildren(userZone(o.zone()));effective.refresh();forget();if(current()){drawPlaces();drawDetail();}sync();},
  reset(){clear();say('');sync();}};
}
