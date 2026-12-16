import {renderDataGrid,emptyGridLayout,type GridHandle,type GridLayout} from './data-grid.js';
import {cloneRead} from './read-references.js';
import {auditDetails} from './display-labels.js';
import {formatReceivedRow,formatMatchRow,receivedStates,receivedKinds,receivedLabel,type ReceivedDocumentRow,type ReceivedMatchLine} from './settlement-received-model.js';

type Api=<T>(path:string,body?:unknown)=>Promise<T>;
type Read={documents:ReceivedDocumentRow[];products:string[];productLabels:Record<string,string>;canRecord:boolean;canResolveDisputes:boolean};
type TableName='documents'|'matches'|'disputes';

const named=receivedLabel;
const node=<K extends keyof HTMLElementTagNameMap>(tag:K,text?:string,css?:string)=>{
 const n=document.createElement(tag);if(text!==undefined)n.textContent=text;if(css)n.className=css;return n;};

/** P46 Phase E received counterparty/operator invoices, typed product matching and disputes (D607).
 * Presentation only: every reconciliation total, variance and status comes directly from the backend. */
export function setupSettlementReceived(root:HTMLElement,o:{api:Api;context:()=>Record<string,unknown>;busy:()=>boolean}){
 let epoch=0,read:Read|undefined,selectedDoc:string|undefined,selectedMatch:string|undefined,submitting=false;
 let retainedRecord:{key:string;operationId:string}|undefined,retainedMatch:{key:string;operationId:string}|undefined,retainedDispute:{key:string;operationId:string}|undefined;
 const tables=new Map<TableName,GridHandle>(),layouts=new Map<string,GridLayout>();
 root.replaceChildren();root.classList.add('settlement-received');

 const filterForm=node('form',undefined,'statements-form');filterForm.noValidate=true;
 const monthLabel=node('label','Service month (optional)'),monthInput=node('input');
 monthInput.type='month';monthInput.dataset.received='month';monthLabel.append(monthInput);
 const refresh=node('button','Read received invoices');refresh.type='submit';refresh.dataset.received='read';
 filterForm.append(monthLabel,refresh);

 const message=node('p',undefined,'statements-message');message.dataset.received='message';message.setAttribute('role','status');
 const recordHost=node('section',undefined,'received-record');recordHost.dataset.received='record-section';
 const listHost=node('section',undefined,'statements-list');
 const detailHost=node('section',undefined,'statements-detail');detailHost.dataset.received='detail';

 root.append(
  node('p','Counterparty and service-vendor invoices recorded for matching and dispute tracking. Matching never alters native bills or settlements.','statements-intro'),
  filterForm,message,recordHost,listHost,detailHost);

 const readContext=()=>({...cloneRead(o.context()),convention:'physical_gas_fixed_quantity_v4'});
 function clear(name:TableName){const grid=tables.get(name);if(!grid)return;if(grid.ready())layouts.set(name,grid.layout());grid.destroy();tables.delete(name);}
 function table(name:TableName,parent:HTMLElement,title:string,headers:string[],keys:string[],rows:string[][],rowKeys:string[],numeric:number[],open?:(index:number)=>boolean){
  clear(name);const section=node('section',undefined,'statements-table'),host=node('div');
  host.dataset.receivedTable=name;host.setAttribute('aria-label',title);
  section.append(node('h4',title),host);parent.append(section);
  tables.set(name,renderDataGrid(host,'received-'+name,JSON.stringify([name,selectedDoc,selectedMatch]),headers,rows,numeric,o.busy,{
   keys,rowKeys,searchText:rows.map(r=>r.join(' ')),pageSize:rows.length>25?25:undefined,rowHeight:41,
   layout:layouts.get(name)??emptyGridLayout(),onLayout:next=>layouts.set(name,next),stretch:true,
   ...open?{onRowOpen:open,onRowSelect:open}:{}}));
 }

 function renderRecordForm(){
  recordHost.replaceChildren();
  if(!read?.canRecord)return;
  const details=node('details');details.dataset.received='record-disclosure';
  details.append(node('summary','Record received invoice'));
  const form=node('form',undefined,'statements-form');form.noValidate=true;form.dataset.received='record-form';
  const field=(labelText:string,name:string,type='text',placeholder='')=>{
   const l=node('label',labelText),i=node('input');i.type=type;i.name=name;i.dataset.received=name;if(placeholder)i.placeholder=placeholder;l.append(i);return {l,i};
  };
  const entity=field('Legal entity ID','legalEntityId');
  const party=field('Counterparty ID','counterpartyId');
  const agreement=field('Agreement code (optional)','agreementCode');
  const svcMonth=field('Service month (optional)','serviceMonth','month');
  const cpRef=field('Counterparty reference','counterpartyReference');
  const kindLabel=node('label','Document kind'),kind=node('select');kind.dataset.received='documentKind';
  for(const [k,v] of Object.entries(receivedKinds))kind.append(new Option(v,k));kindLabel.append(kind);
  const invDate=field('Invoice date','invoiceDate','date');
  const dueDate=field('Due date','dueDate','date');
  const currCat=field('Currency catalog ID','currencyCatalogId');
  const currRev=field('Currency revision ID','currencyRevisionId');
  const currCode=field('Currency code','currencyCode','text','usd');
  const amount=field('Invoiced amount (signed)','invoicedAmount','text','-520.00');
  const evidence=field('Review evidence','evidence');
  const submit=node('button','Record invoice');submit.type='submit';submit.dataset.received='record-submit';
  const status=node('p',undefined,'statements-message');status.setAttribute('role','status');
  form.append(entity.l,party.l,agreement.l,svcMonth.l,cpRef.l,kindLabel,invDate.l,dueDate.l,currCat.l,currRev.l,currCode.l,amount.l,evidence.l,submit,status);
  form.onsubmit=event=>{
   event.preventDefault();if(o.busy()||submitting)return;
   submitting=true;submit.disabled=true;
   const body={
    context:readContext(),legalEntityId:entity.i.value.trim(),counterpartyId:party.i.value.trim(),
    agreementCode:agreement.i.value.trim()||null,serviceMonth:svcMonth.i.value?svcMonth.i.value+'-01':null,
    counterpartyReference:cpRef.i.value.trim(),documentKind:kind.value,
    invoiceDate:invDate.i.value,dueDate:dueDate.i.value,
    currency:{catalogId:currCat.i.value.trim(),revisionId:currRev.i.value.trim(),code:currCode.i.value.trim()},
    invoicedAmount:amount.i.value.trim(),attachmentDigest:null,evidence:evidence.i.value.trim()};
   const key=JSON.stringify(body);if(retainedRecord?.key!==key)retainedRecord={key,operationId:crypto.randomUUID()};
   status.textContent='Recording received invoice…';
   void o.api<{id:string;counterpartyReference:string}>('settlements/received/record',{...body,operationId:retainedRecord.operationId}).then(async res=>{
    retainedRecord=undefined;selectedDoc=res.id;status.textContent=`Recorded ${res.counterpartyReference}.`;await load();
   },err=>{status.textContent=err instanceof Error?err.message:String(err);}).finally(()=>{submitting=false;submit.disabled=false;});
  };
  details.append(form);recordHost.append(details);
 }

 function showList(){
  clear('matches');clear('disputes');detailHost.replaceChildren();listHost.replaceChildren();
  renderRecordForm();
  const docs=read!.documents;
  if(!docs.length){message.textContent='No received invoices match this scope.';return;}
  message.textContent=`${docs.length} received ${docs.length===1?'invoice':'invoices'}. Select one to inspect matches, variances and disputes.`;
  table('documents',listHost,'Received invoices',
   ['Reference','Kind','Counterparty','Legal entity','Agreement','Month','Invoice date','Due date','Currency','Invoiced','Matched','Expected','Variance','Unallocated','State'],
   ['reference','kind','counterparty','entity','agreement','month','invoice-date','due-date','currency','invoiced','matched','expected','variance','unallocated','state'],
   docs.map(formatReceivedRow),docs.map(d=>d.id),[9,10,11,12,13],index=>{showDetail(docs[index]);return true;});
  const chosen=selectedDoc?docs.find(d=>d.id===selectedDoc):undefined;
  if(chosen)showDetail(chosen);
 }

 function showDetail(doc:ReceivedDocumentRow){
  const prevMatch=selectedDoc===doc.id?selectedMatch:undefined;
  selectedDoc=doc.id;selectedMatch=prevMatch;clear('matches');clear('disputes');detailHost.replaceChildren();
  const labels=read!.productLabels;
  const heading=node('header',undefined,'statements-detail-heading');
  heading.append(
   node('h3',`${doc.counterpartyReference} · ${doc.counterparty.name??doc.counterparty.id}`),
   node('p',`${named(receivedKinds,doc.documentKind)} · ${named(receivedStates,doc.state)} · Invoiced ${doc.invoicedAmount} ${doc.currency.code.toUpperCase()} · Matched ${doc.totals.matchedInvoiced} · Expected ${doc.totals.expected} · Variance ${doc.totals.variance} · Unallocated ${doc.totals.unallocated}`));
  detailHost.append(heading,node('p',`Evidence: ${doc.evidence}`,'document-evidence'));
  if(doc.attachmentDigest)detailHost.append(auditDetails('Attachment audit details',[['SHA-256 digest',doc.attachmentDigest]]));

  const disputeHost=node('section',undefined,'received-disputes');
  if(doc.matches.length){
   table('matches',detailHost,'Matched obligations',
    ['Product','Source','Direction','Expected','Invoiced','Variance','Status','Reason'],
    ['product','source','direction','expected','invoiced','variance','status','reason'],
    doc.matches.map(m=>formatMatchRow(m,labels)),doc.matches.map(m=>m.matchId),[3,4,5],
    index=>{showMatchDisputes(doc,doc.matches[index],disputeHost);return true;});
  }else{
   detailHost.append(node('p','No obligations matched yet.'));
  }
  detailHost.append(disputeHost);
  if(prevMatch){
   const restored=doc.matches.find(m=>m.matchId===prevMatch);
   if(restored)showMatchDisputes(doc,restored,disputeHost);
  }

  if(read!.canRecord&&read!.products.length){
   const matchSection=node('details');matchSection.append(node('summary','Match native obligation'));
   const form=node('form',undefined,'statements-form');form.noValidate=true;form.dataset.received='match-form';
   const prodLabel=node('label','Product'),prod=node('select');prod.dataset.received='match-product';
   for(const p of read!.products)prod.append(new Option(labels[p]??p,p));prodLabel.append(prod);
   const srcLabel=node('label','Native source JSON'),src=node('input');src.type='text';src.dataset.received='match-source';src.placeholder='{"sourceKey":"..."}';srcLabel.append(src);
   const amtLabel=node('label','Invoiced amount'),amt=node('input');amt.type='text';amt.dataset.received='match-amount';amt.value=doc.totals.unallocated;amtLabel.append(amt);
   const stLabel=node('label','Status'),st=node('select');st.dataset.received='match-status';
   for(const [k,v] of [['matched','Matched'],['variance_accepted','Variance accepted'],['disputed','Disputed']])st.append(new Option(v,k));stLabel.append(st);
   const reasonLabel=node('label','Reason (required for variance or dispute)'),reason=node('input');reason.type='text';reason.dataset.received='match-reason';reasonLabel.append(reason);
   const evLabel=node('label','Evidence'),ev=node('input');ev.type='text';ev.dataset.received='match-evidence';evLabel.append(ev);
   const btn=node('button','Match line');btn.type='submit';btn.dataset.received='match-submit';
   const msg=node('p',undefined,'statements-message');msg.setAttribute('role','status');
   form.append(prodLabel,srcLabel,amtLabel,stLabel,reasonLabel,evLabel,btn,msg);
   form.onsubmit=event=>{
    event.preventDefault();if(o.busy()||submitting)return;
    let parsedSource:unknown;
    try{parsedSource=JSON.parse(src.value);}catch{msg.textContent='Enter valid JSON for the native source key.';return;}
    submitting=true;btn.disabled=true;
    const body={context:readContext(),receivedDocumentId:doc.id,product:prod.value,source:parsedSource,
     invoicedAmount:amt.value.trim(),initialStatus:st.value,reason:reason.value.trim()||null,evidence:ev.value.trim()};
    const key=JSON.stringify(body);if(retainedMatch?.key!==key)retainedMatch={key,operationId:crypto.randomUUID()};
    msg.textContent='Matching…';
    void o.api('settlements/received/match',{...body,operationId:retainedMatch.operationId}).then(async()=>{
     retainedMatch=undefined;msg.textContent='Matched.';await load();
    },err=>{msg.textContent=err instanceof Error?err.message:String(err);}).finally(()=>{submitting=false;btn.disabled=false;});
   };
   matchSection.append(form);detailHost.append(matchSection);
  }
 }

 function showMatchDisputes(doc:ReceivedDocumentRow,match:ReceivedMatchLine,host:HTMLElement){
  selectedMatch=match.matchId;clear('disputes');host.replaceChildren();
  host.append(node('h4',`Dispute history · ${match.sourceLabel} (${named(receivedStates,match.currentStatus)})`));
  if(match.disputes.length){
   table('disputes',host,'Dispute revisions',['Revision','Status','Reason','Evidence','Effective at'],
    ['revision','status','reason','evidence','effective'],
    match.disputes.map(d=>[String(d.revision),named(receivedStates,d.status),d.reason,d.evidence,d.effectiveAt]),
    match.disputes.map(d=>d.id),[0]);
  }
  if(read!.canResolveDisputes&&match.active){
   const form=node('form',undefined,'statements-form');form.noValidate=true;form.dataset.received='dispute-form';
   const stLabel=node('label','Next status'),st=node('select');st.dataset.received='dispute-status';
   const choices=match.currentStatus==='disputed'
    ?[['variance_accepted','Accept variance'],['resolved_rejected','Reject invoice line'],['resolved_superseded','Mark superseded']]
    :[['disputed','Open dispute']];
   for(const [k,v] of choices)st.append(new Option(v,k));stLabel.append(st);
   const reasonLabel=node('label','Reason'),reason=node('input');reason.type='text';reason.dataset.received='dispute-reason';reasonLabel.append(reason);
   const evLabel=node('label','Resolution evidence'),ev=node('input');ev.type='text';ev.dataset.received='dispute-evidence';evLabel.append(ev);
   const btn=node('button','Record status change');btn.type='submit';btn.dataset.received='dispute-submit';
   const msg=node('p',undefined,'statements-message');msg.setAttribute('role','status');
   form.append(stLabel,reasonLabel,evLabel,btn,msg);
   form.onsubmit=event=>{
    event.preventDefault();if(o.busy()||submitting)return;
    submitting=true;btn.disabled=true;
    const body={context:readContext(),receivedDocumentId:doc.id,product:match.product,matchId:match.matchId,
     status:st.value,reason:reason.value.trim(),evidence:ev.value.trim(),expectedRevision:match.disputes.length};
    const key=JSON.stringify(body);if(retainedDispute?.key!==key)retainedDispute={key,operationId:crypto.randomUUID()};
    msg.textContent='Recording status revision…';
    void o.api('settlements/received/dispute',{...body,operationId:retainedDispute.operationId}).then(async()=>{
     retainedDispute=undefined;msg.textContent='Recorded.';await load();
    },err=>{msg.textContent=err instanceof Error?err.message:String(err);}).finally(()=>{submitting=false;btn.disabled=false;});
   };
   host.append(form);
  }
 }

 async function load(){
  const ticket=++epoch;message.textContent='Reading received invoices…';
  try{
   const value=await o.api<Read>('settlements/received/read',{
    context:readContext(),legalEntityId:null,counterpartyId:null,
    serviceMonth:monthInput.value?monthInput.value+'-01':null});
   if(ticket!==epoch)return;read=value;showList();
  }catch(err){if(ticket===epoch){read=undefined;clear('documents');clear('matches');clear('disputes');listHost.replaceChildren();detailHost.replaceChildren();recordHost.replaceChildren();message.textContent=err instanceof Error?err.message:String(err);}}
 }
 function forget(){epoch++;read=undefined;selectedDoc=undefined;selectedMatch=undefined;retainedRecord=undefined;retainedMatch=undefined;retainedDispute=undefined;for(const name of [...tables.keys()])clear(name);recordHost.replaceChildren();listHost.replaceChildren();detailHost.replaceChildren();message.textContent='';}
 filterForm.onsubmit=event=>{event.preventDefault();if(!o.busy())void load();};
 monthInput.onchange=forget;
 return {
  reset:forget,
  async load(){await load();},
  sync(){refresh.disabled=o.busy();monthInput.disabled=o.busy();}
 };
}
