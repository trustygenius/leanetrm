import {reportingDefaultGap,reportingDefaultStart,type OfferedReportingDefault} from './reporting-fx-default.js';

type Api=<T>(path:string,body?:unknown)=>Promise<T>;
type Currency={code:string;displayCode:string;name:string};
type Leg={baseCurrency:string;quoteCurrency:string;inverse:boolean};
/** The FX tables and currencies one view lists, as `GET /api/fx/workspace` reads them for its date and knowledge cutoff, each
 *  table revision with its standing there (D647), and the snapshot the view was read at. */
export type FxView={referenceRevision:{catalogId:string;revisionId:string};context?:{effectiveOn:string;knownAt:string;knowledgeMode?:string};
 currencies:Currency[];fxTables:{tableId:string;revision:number;name:string;standing:string;referenceCatalogId?:string;referenceRevisionId?:string}[];
 policies:{numerical:string;currentPv:string};reportingDefault?:OfferedReportingDefault;snapshotId?:string};
/** The reporting currency chosen in the header and the FX table it converts with. It names a table, not a revision: each view
 *  that converts resolves it to the revision of that table in force there (D647). An empty table is a currency still waiting for one. */
export type ReportingChoice={currency:string;tableId:string};
export type ResolvedReporting={currency:string;currencyLabel:string;tableId:string;revision:number;tableName:string};
/** What a page knows of the header's reporting currency. `state` is how the header's own view was read: not yet, read, FX
 *  tables refused to the person, or unknown after a failed read. `chosen` is whether the person chose it in the header rather
 *  than it starting on their saved default, and `gap` why a saved default is not offered in the header's view, if it is not. */
export type HeaderReporting={state:'unread'|'read'|'refused'|'unknown';choice:ReportingChoice|null;chosen:boolean;gap:string};

/** Reads the FX tables of one view: a date, and a knowledge cutoff where the view has one, otherwise current knowledge. */
export async function readFxView(api:Api,snapshotId:string|undefined,knownAt:string|null|undefined):Promise<FxView>{
 const params=new URLSearchParams();
 if(snapshotId)params.set('snapshotId',snapshotId);
 if(knownAt){params.set('knowledgeMode','at');params.set('knownAt',knownAt);}
 const query=params.toString();
 const view=await api<FxView>(`fx/workspace${query?`?${query}`:''}`);
 return snapshotId?{...view,snapshotId}:view;
}

/** What the header asks a page to convert to: native currencies (null), a choice to resolve in the page's own view, or why the
 *  header's reporting currency is not known, as the end of a sentence. A choice made in the header stands where the header could
 *  not read its own view; only the default it would start on is then unknown, and that is never taken as native currencies. */
export function headerPlan(header:HeaderReporting):ReportingChoice|null|string{
 if(!header.chosen&&header.state==='unknown')return 'the FX tables of the header could not be read, so your default reporting currency is not known';
 if(!header.chosen&&header.state==='unread')return 'the header has not read the FX tables yet';
 return header.choice;
}

/** The choice in this view: null for native currencies, the exact revision to send, or why it cannot be used here as the end
 *  of a sentence. The revision sent is the one of the table in force in the view; the server refuses any other. */
export function resolveReporting(choice:ReportingChoice|null,view:FxView):ResolvedReporting|string|null{
 if(!choice)return null;
 if(!choice.tableId)return 'no FX table is chosen in the header';
 const currency=view.currencies.find(c=>c.code===choice.currency);
 if(!currency)return 'the reporting currency is not defined in this view';
 const known=view.fxTables.filter(t=>t.tableId===choice.tableId);
 if(!known.length)return 'the FX table is not known in this view';
 const inForce=known.find(t=>t.standing==='in_force');
 if(!inForce)return 'the FX table has no revision in force in this view';
 return {currency:choice.currency,currencyLabel:currency.displayCode,tableId:choice.tableId,revision:inForce.revision,tableName:inForce.name};
}

/** The reporting selection a request sends: the resolved currency and table revision, with the single path the backend suggests
 *  for each currency of the table in the view it was resolved in, at the request's cutoff. A currency with several paths is refused rather than one picked. */
export async function reportingSelection(api:Api,view:FxView,resolved:ResolvedReporting,cutoff:string){
 const table=view.fxTables.find(t=>t.tableId===resolved.tableId&&t.revision===resolved.revision);
 const revision={catalogId:table?.referenceCatalogId||view.referenceRevision.catalogId,revisionId:table?.referenceRevisionId||view.referenceRevision.revisionId};
 const suggested=await api<{pathsByCurrency:{currencyCode:string;suggestedPaths:{legs:Leg[]}[]}[]}>('fx/tables/paths',{
  tableId:resolved.tableId,revision:resolved.revision,reportingCurrency:resolved.currency,...(view.snapshotId?{snapshotId:view.snapshotId}:{}),
  effectiveOn:view.context?.effectiveOn,knownAt:cutoff,knowledgeMode:'at'});
 const paths:{currency:{code:string;revision:typeof revision};legs:Leg[]}[]=[],ambiguous:string[]=[];
 for(const entry of suggested.pathsByCurrency??[]){
  if(entry.suggestedPaths.length===1)paths.push({currency:{code:entry.currencyCode,revision},legs:entry.suggestedPaths[0].legs});
  else if(entry.suggestedPaths.length>1)ambiguous.push(view.currencies.find(c=>c.code===entry.currencyCode)?.displayCode??entry.currencyCode.toUpperCase());
 }
 if(ambiguous.length)throw Error(`The FX table has several triangulation paths for ${ambiguous.join(', ')}. Choose a table with one path for each currency, or convert in FX markets.`);
 return {currency:{code:resolved.currency,revision},numericalPolicy:view.policies.numerical,valuePolicy:view.policies.currentPv,paths:[],
  table:{tableId:resolved.tableId,revision:resolved.revision,paths}};
}

/** The header's reporting currency and FX table. They start on the person's saved default as the header's view offers it, and a
 *  choice made here stands until the person returns to the default, reloads the page or signs out. Nothing here converts: pages read the choice. */
// The currency field's value while the default is not known and nothing is chosen: not a currency, and never sent.
const notKnown='?';
export function setupHeaderReporting(hosts:{currency:HTMLElement;table:HTMLElement},o:{api:Api;view:()=>{snapshotId:string;knownAt:string|null}|null;changed:()=>void}){
 const field=(name:string,control:HTMLSelectElement)=>{const label=document.createElement('label');label.append(name,control);return label;};
 const currency=document.createElement('select'),table=document.createElement('select'),note=document.createElement('p'),restore=document.createElement('button'),retry=document.createElement('button');
 const currencyField=field('Reporting currency',currency),tableField=field('FX table',table);
 currency.id='reporting-currency';table.id='reporting-fx-table';note.className='field-help';note.setAttribute('role','status');
 currency.append(new Option('Native currencies',''));table.append(new Option('Choose an FX table…',''));
 for(const [button,text] of [[restore,'Use my default'],[retry,'Read the FX tables again']] as const)Object.assign(button,{type:'button',className:'text-button',textContent:text,hidden:true});
 hosts.currency.replaceChildren(currencyField);hosts.table.replaceChildren(tableField,note,restore,retry);
 let state:HeaderReporting['state']='unread',chosen=false,offered:OfferedReportingDefault|undefined,read=0,shown='',available=false,person=0;
 const gap=()=>state==='read'&&!chosen?reportingDefaultGap(offered):'';
 const picked=()=>currency.value===notKnown?'':currency.value;
 const choice=():ReportingChoice|null=>(chosen||state==='read')&&picked()?{currency:picked(),tableId:table.value}:null;
 // Until the person chooses, the field does not show a currency the header could not read; Native currencies stays choosable.
 const dropUnknown=()=>currency.querySelector(`option[value="${notKnown}"]`)?.remove();
 function askUnknown(){if(!currency.querySelector(`option[value="${notKnown}"]`))currency.prepend(new Option('Default not known',notKnown));currency.value=notKnown;table.value='';}
 function show(){
  tableField.hidden=!picked();restore.hidden=!chosen||!offered;retry.hidden=state!=='unknown';
  currency.disabled=table.disabled=state==='refused';
  const missing=gap();
  const native=[...currency.options].find(option=>option.value==='');if(native)native.textContent=missing?'Native currencies · default unavailable':'Native currencies';
  note.textContent=state==='unknown'?(chosen?'The FX tables of this view could not be read. Your choice stands; each report checks it in its own view.':
    'The FX tables could not be read, so your default reporting currency is not known here. Read them again, or choose a currency or Native currencies.'):
   state==='refused'?'The FX tables cannot be read here, so reports are in native currencies.':
   chosen?'Chosen here until you reload the page. Your profile holds your default.':
   missing?missing[0].toUpperCase()+missing.slice(1)+', so nothing is preselected. Choose here, or change the default in your profile.':
   picked()?'Starts on your default reporting currency and FX table. Change them here, or change the default in your profile.':'';
  note.hidden=!note.textContent;
 }
 // Both fields back to their placeholders: nothing an earlier read listed stays in the page, enabled or not.
 function clear(){
  currency.replaceChildren(new Option('Native currencies',''));table.replaceChildren(new Option('Choose an FX table…',''));
 }
 function start(){
  const begin=reportingDefaultStart(offered);
  dropUnknown();currency.value=begin?.currency??'';table.value=begin?begin.table.split(':')[0]:'';
 }
 // The name of the selected option: a choice kept from an earlier view carries its own name apart from what the view lacks.
 const nameOf=(control:HTMLSelectElement)=>{const option=control.value?control.selectedOptions[0]:undefined;return option?option.dataset.name??option.textContent??'':'';};
 // A choice the view does not list stays selected under its own name until the person picks another.
 function keep(control:HTMLSelectElement,value:string,name:string,missing:string){
  if(value&&![...control.options].some(c=>c.value===value)){const kept=new Option(`${name} · ${missing}`,value);kept.dataset.name=name;control.add(kept);}
  control.value=value;
 }
 // A currency chosen without a table asks for one: the panel that holds the FX table opens.
 currency.onchange=()=>{
  chosen=true;dropUnknown();if(!currency.value)table.value='';show();
  const panel=hosts.table.closest('details');if(currency.value&&!table.value&&panel)panel.open=true;
  o.changed();
 };
 table.onchange=()=>{chosen=true;show();o.changed();};
 restore.onclick=()=>{chosen=false;start();show();o.changed();};
 retry.onclick=async()=>{const reader=person;await load(available,true);if(reader===person)o.changed();};
 // FX tables refused to the person: nothing can be chosen, a choice made here ends and reports are in native currencies.
 function refuse(){state='refused';offered=undefined;chosen=false;clear();show();}
 /** Reads the header's view, once for each view unless `again`. Fields the person has not chosen follow the default as this
  *  view offers it. A person who cannot read market data reports in native currencies. */
 async function load(may:boolean,again=false){
  available=may;
  const view=o.view(),key=available&&view?`${view.snapshotId} ${view.knownAt??''}`:String(available);
  if(key===shown&&!again&&state==='read')return;
  const version=++read;shown=key;
  if(!available){refuse();return;}
  if(!view){state='unread';offered=undefined;show();return;}
  let listed:FxView;
  try{listed=await readFxView(o.api,view.snapshotId,view.knownAt);}
  catch(error){
   if(version!==read)return;
   // A refusal of access is an answer. Any other failure leaves the default unknown; a choice made here still stands.
   if((error as {status?:number}).status===403)refuse();else{state='unknown';offered=undefined;if(!chosen)askUnknown();show();}
   return;
  }
  if(version!==read)return;
  const before={currency:currency.value,table:table.value,currencyName:nameOf(currency),tableName:nameOf(table)};
  state='read';offered=listed.reportingDefault;
  // The tables a choice can convert with here: those with a revision in force in the view, named by that revision.
  const tables=new Map(listed.fxTables.filter(row=>row.standing==='in_force').map(row=>[row.tableId,{name:row.name,revision:row.revision}]));
  currency.replaceChildren(new Option('Native currencies',''),...listed.currencies.map(c=>Object.assign(new Option(c.displayCode,c.code),{title:c.name})));
  table.replaceChildren(new Option('Choose an FX table…',''),...[...tables].map(([id,row])=>new Option(row.name,id)));
  if(chosen){keep(currency,before.currency,before.currencyName,'not defined in this view');keep(table,before.table,before.tableName,'no revision in force in this view');}
  else start();
  show();
 }
 return {
  load,
  current:():HeaderReporting=>({state,choice:choice(),chosen,gap:gap()}),
  /** The saved default changed: the next load reads the view again, whichever page it was saved from. */
  defaultChanged(){shown='';},
  /** Another person signed in: the window's choice, the tables read for the earlier person and any read still on its way are
  *  theirs no longer. */
  forget(){chosen=false;read++;person++;shown='';state='unread';offered=undefined;clear();show();},
 };
}
