import {renderDataGrid,emptyGridLayout,type GridHandle,type GridLayout} from './data-grid.js';
import {cloneRead} from './read-references.js';
import {
 formatTrialBalanceRow,formatJournalBatchRow,formatJournalEntryRow,
 accountingLabel,accountingPurposeLabels,
 type AccountingBookRow,type JournalBatchRow,type TrialBalanceRow
} from './accounting-ledger-model.js';

type Api=<T>(path:string,body?:unknown)=>Promise<T>;
type Read={books:AccountingBookRow[];journalBatches:JournalBatchRow[];trialBalance:TrialBalanceRow[];
 canProposePolicy:boolean;canApprovePolicy:boolean;canPost:boolean;canClosePeriods:boolean};
type TableName='books'|'trial-balance'|'batches'|'entries';

const node=<K extends keyof HTMLElementTagNameMap>(tag:K,text?:string,css?:string)=>{
 const n=document.createElement(tag);if(text!==undefined)n.textContent=text;if(css)n.className=css;return n;};

/** Shared book-scoped accounting ledger, dual-control policies, fiscal periods, balanced
 * double-entry journals and trial balance (D608). Presentation only: all totals come from the backend. */
export function setupAccountingLedger(root:HTMLElement,o:{api:Api;context:()=>Record<string,unknown>;busy:()=>boolean}){
 let epoch=0,read:Read|undefined,selectedBook:string|undefined,selectedBatch:string|undefined,submitting=false;
 let retainedPeriod:{key:string;operationId:string}|undefined;
 const tables=new Map<TableName,GridHandle>(),layouts=new Map<string,GridLayout>();
 root.replaceChildren();root.classList.add('accounting-ledger');

 const form=node('form',undefined,'statements-form');form.noValidate=true;
 const monthLabel=node('label','Period month (optional)'),monthInput=node('input');
 monthInput.type='month';monthInput.dataset.accounting='month';monthLabel.append(monthInput);
 const refresh=node('button','Read ledger');refresh.type='submit';refresh.dataset.accounting='read';
 form.append(monthLabel,refresh);

 const message=node('p',undefined,'statements-message');message.dataset.accounting='message';message.setAttribute('role','status');
 const booksHost=node('section',undefined,'statements-list');
 const tbHost=node('section',undefined,'statements-list');
 const batchesHost=node('section',undefined,'statements-list');
 const detailHost=node('section',undefined,'statements-detail');detailHost.dataset.accounting='detail';

 root.append(
  node('p','Book-scoped accounting policies, fiscal period controls, trial balance and immutable balanced journal batches. Trading valuation remains separate.','statements-intro'),
  form,message,booksHost,tbHost,batchesHost,detailHost);

 const readContext=()=>({...cloneRead(o.context()),convention:'trading_workspace_v1'});
 function clear(name:TableName){const g=tables.get(name);if(!g)return;if(g.ready())layouts.set(name,g.layout());g.destroy();tables.delete(name);}
 function table(name:TableName,parent:HTMLElement,title:string,headers:string[],keys:string[],rows:string[][],rowKeys:string[],numeric:number[],open?:(index:number)=>boolean){
  clear(name);const section=node('section',undefined,'statements-table'),host=node('div');
  host.dataset.accountingTable=name;host.setAttribute('aria-label',title);
  section.append(node('h4',title),host);parent.append(section);
  tables.set(name,renderDataGrid(host,'accounting-'+name,JSON.stringify([name,selectedBook,selectedBatch]),headers,rows,numeric,o.busy,{
   keys,rowKeys,searchText:rows.map(r=>r.join(' ')),pageSize:rows.length>25?25:undefined,rowHeight:41,
   layout:layouts.get(name)??emptyGridLayout(),onLayout:next=>layouts.set(name,next),stretch:true,
   ...open?{onRowOpen:open,onRowSelect:open}:{}}));
 }

 function show(){
  for(const name of ['books','trial-balance','batches','entries'] as const)clear(name);
  booksHost.replaceChildren();tbHost.replaceChildren();batchesHost.replaceChildren();detailHost.replaceChildren();
  const books=read!.books;
  if(!books.length){message.textContent='No accounting books are registered in this context.';return;}
  message.textContent=`${books.length} accounting ${books.length===1?'book':'books'} · ${read!.journalBatches.length} balanced journal ${read!.journalBatches.length===1?'batch':'batches'}.`;

  table('books',booksHost,'Accounting books',
   ['Code','Name','Currency','Clock','Approved policy','Open periods'],
   ['code','name','currency','clock','policy','periods'],
   books.map(b=>{
    const approved=b.policies.find(p=>p.approved);
    const openPeriods=b.periods.filter(p=>p.state==='open').map(p=>p.periodMonth.slice(0,7)).join(', ')||'None';
    return [b.code,b.name,b.currency.code.toUpperCase(),b.clock.code,approved?`Rev ${approved.revision} · ${approved.inventoryCostingMethod}`:'Unapproved',openPeriods];
   }),
   books.map(b=>b.bookId),[],index=>{selectedBook=books[index].bookId;showBookPeriodControl(books[index]);return true;});

  if(read!.trialBalance.length){
   table('trial-balance',tbHost,'Trial balance',
    ['Account','Name','Role','Normal side','Debits','Credits','Net balance'],
    ['code','name','role','side','debits','credits','net'],
    read!.trialBalance.map(formatTrialBalanceRow),
    read!.trialBalance.map(r=>`${r.bookId}:${r.accountCode}`),[4,5,6]);
  }

  if(read!.journalBatches.length){
   const batches=read!.journalBatches;
   table('batches',batchesHost,'Balanced journal batches',
    ['Period','Purpose','Module','Description','Currency','Debits','Credits','Effective at'],
    ['period','purpose','module','description','currency','debits','credits','effective'],
    batches.map(formatJournalBatchRow),batches.map(b=>b.batchId),[5,6],
    index=>{showBatch(batches[index]);return true;});
   const restored=selectedBatch?batches.find(b=>b.batchId===selectedBatch):undefined;
   if(restored)showBatch(restored);
  }
 }

 function showBookPeriodControl(book:AccountingBookRow){
  selectedBatch=undefined;clear('entries');
  if(!read!.canClosePeriods)return;
  const section=node('section',undefined,'statements-next');
  section.append(node('h4',`Fiscal period control · ${book.code}`));
  const pForm=node('form',undefined,'statements-form');pForm.noValidate=true;
  const pMonthL=node('label','Period month'),pMonth=node('input');pMonth.type='month';pMonth.required=true;pMonthL.append(pMonth);
  const stL=node('label','State'),st=node('select');st.append(new Option('Open','open'),new Option('Closed','closed'));stL.append(st);
  const reasonL=node('label','Reason'),reason=node('input');reason.type='text';reason.required=true;reasonL.append(reason);
  const btn=node('button','Set period state');btn.type='submit';
  const status=node('p',undefined,'statements-message');status.setAttribute('role','status');
  pForm.append(pMonthL,stL,reasonL,btn,status);
  pForm.onsubmit=event=>{
   event.preventDefault();if(o.busy()||submitting||!pMonth.value)return;
   const monthIso=pMonth.value+'-01';
   const existing=book.periods.find(p=>p.periodMonth===monthIso);
   submitting=true;btn.disabled=true;
   const body={context:readContext(),bookId:book.bookId,periodMonth:monthIso,state:st.value,reason:reason.value.trim(),expectedRevision:existing?.revision??0};
   const key=JSON.stringify(body);if(retainedPeriod?.key!==key)retainedPeriod={key,operationId:crypto.randomUUID()};
   status.textContent='Recording fiscal period transition…';
   void o.api('accounting/ledger/period-state',{...body,operationId:retainedPeriod.operationId}).then(async()=>{
    retainedPeriod=undefined;status.textContent='Recorded.';await load();
   },err=>{status.textContent=err instanceof Error?err.message:String(err);}).finally(()=>{submitting=false;btn.disabled=false;});
  };
  section.append(pForm);detailHost.replaceChildren(section);
 }

 function showBatch(batch:JournalBatchRow){
  selectedBatch=batch.batchId;clear('entries');detailHost.replaceChildren();
  const heading=node('header',undefined,'statements-detail-heading');
  heading.append(
   node('h3',`${accountingLabel(accountingPurposeLabels,batch.purpose)} · ${batch.periodMonth}`),
   node('p',`${batch.description} · Debits ${batch.debitTotal} ${batch.currency.toUpperCase()} = Credits ${batch.creditTotal} ${batch.currency.toUpperCase()}`));
  detailHost.append(heading,node('p',`Evidence: ${batch.evidence}`,'document-evidence'));
  table('entries',detailHost,'Journal lines',
   ['Line','Account','Name','Role','Side','Amount','Memo'],
   ['line','code','name','role','side','amount','memo'],
   batch.entries.map(formatJournalEntryRow),batch.entries.map(e=>`${batch.batchId}:${e.lineNumber}`),[0,5]);
 }

 async function load(){
  const ticket=++epoch;message.textContent='Reading accounting ledger…';
  try{
   const value=await o.api<Read>('accounting/ledger/read',{
    context:readContext(),bookId:null,periodMonth:monthInput.value?monthInput.value+'-01':null});
   if(ticket!==epoch)return;read=value;show();
  }catch(err){if(ticket===epoch){read=undefined;for(const name of [...tables.keys()])clear(name);booksHost.replaceChildren();tbHost.replaceChildren();batchesHost.replaceChildren();detailHost.replaceChildren();message.textContent=err instanceof Error?err.message:String(err);}}
 }
 function forget(){epoch++;read=undefined;selectedBook=undefined;selectedBatch=undefined;retainedPeriod=undefined;for(const name of [...tables.keys()])clear(name);booksHost.replaceChildren();tbHost.replaceChildren();batchesHost.replaceChildren();detailHost.replaceChildren();message.textContent='';}
 form.onsubmit=event=>{event.preventDefault();if(!o.busy())void load();};
 monthInput.onchange=forget;
 return {
  reset:forget,
  async load(){await load();},
  sync(){refresh.disabled=o.busy();monthInput.disabled=o.busy();}
 };
}
