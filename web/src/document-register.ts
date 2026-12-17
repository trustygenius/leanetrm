import {userTime} from './user-time-display.js';
import {friendly} from './market-view.js';
import {renderDataGrid,emptyGridLayout,type GridHandle,type GridLayout} from './data-grid.js';
import {renderRegularTable} from './regular-table.js';
import {auditDetails} from './display-labels.js';

type Api=<T>(path:string,body?:unknown)=>Promise<T>;
type Named={id:string;name:string};
type Scan={state:'clean'|'detected'|'not_scanned';engine?:string;engineVersion?:string;signatureVersion?:string;detection?:string|null;scannedAt?:string};
type Link={kind:'agreement';id:string;code:string;name:string;revision:number}
 |{kind:'trade';tradeId:string;revision:number;product:string;executedAt:string}
 |{kind:'confirmation';id:string;reference:string;status:string;tradeId:string;revision:number;product:string};
type Row={source:'record'|'agreement';id:string;recordId:string|null;revision:number;class:string;reference:string;title:string;status:string;reason:string|null;
 documentDate:string|null;sortAt:string;filedAt:string|null;filename:string;filedBy:string|null;legalEntity:Named|null;counterparty:Named|null;scan:Scan;
 links:Link[];linksWithheld:number};
type Revision={id:string;revision:number;title:string;status:string;reason?:string|null;documentDate?:string;filedAt?:string;effectiveAt?:string;filedBy?:string|null;
 filename:string|null;sha256:string|null;scan:Scan|null};
type Details=Row&{sha256:string;byteSize:number;downloadsComplete:boolean;revisions:Revision[];downloads:{at:string;by:string|null;revision:number}[]};
type Register={working:boolean;classes:{class:string;canFile:boolean}[];rows:Row[];next?:{sortAt:string;id:string}};
type Party={id:string;name:string;revision:number};
type Directory={entities:Party[];parties:Party[];agreements:{id:string;code:string;name:string;revision:number;status:string}[];
 trades:{trade_id:string;revision:number;product:string;executed_at:string;confirmations:{id:string;revision:number;reference:string;status:string}[]}[]};
type Options={api:Api;act:(work:()=>Promise<void>)=>Promise<void>;source:()=>string;busy:()=>boolean;zone:()=>string};

const classNames:Record<string,string>={agreement_file:'Agreement file',agreement_supporting:'Agreement supporting document',term_sheet:'Term sheet',
 trade_confirmation:'Trade confirmation'};
const scanNames:Record<Scan['state'],string>={clean:'Scanned, nothing found',detected:'Scan reported a detection',not_scanned:'Not scanned'};
const maximumBytes=8*1024*1024,pageRows=100;
const node=<K extends keyof HTMLElementTagNameMap>(tag:K,text?:string,css?:string)=>{const n=document.createElement(tag);if(text!==undefined)n.textContent=text;if(css)n.className=css;return n;};
const labelled=(label:string,field:HTMLElement)=>{const wrapper=node('label',label);wrapper.append(field);return wrapper;};
const button=(label:string,click:()=>void,css='secondary')=>{const b=node('button',label,css);b.type='button';b.dataset.action=label.toLowerCase().replaceAll(' ','-');b.onclick=click;return b;};
const sizeText=(bytes:number)=>bytes<1024*1024?`${Math.max(1,Math.round(bytes/1024))} KB`:`${(bytes/1024/1024).toFixed(1)} MB`;
function options<T>(select:HTMLSelectElement,rows:readonly T[],value:(row:T)=>string,label:(row:T)=>string,empty?:string){
 select.replaceChildren();
 if(empty!==undefined){const none=node('option',empty);none.value='';select.append(none);}
 for(const row of rows){const option=node('option',label(row));option.value=value(row);select.append(option);}
}
function base64(file:File):Promise<string>{
 return new Promise((resolve,reject)=>{const reader=new FileReader();reader.onerror=()=>reject(Error('The file could not be read.'));
  reader.onload=()=>resolve(String(reader.result).split(',')[1]);reader.readAsDataURL(file);});
}
/** Hands a stored file to the browser as a download. The application never renders a stored file. */
export function saveFile(filename:string,content:string){
 const bytes=Uint8Array.from(atob(content),c=>c.charCodeAt(0)),url=URL.createObjectURL(new Blob([bytes],{type:'application/octet-stream'}));
 const link=document.createElement('a');link.href=url;link.download=filename;link.click();setTimeout(()=>URL.revokeObjectURL(url),1000);
}
type Download={filename:string;content:string|null;scan:Scan;needsAcknowledgement:boolean};
/**
 * Downloads one stored file. A file whose latest scan reported a detection is sent only after the reader confirms,
 * and the confirmation travels with the second request, so nothing is handed over or recorded before it.
 */
export async function downloadStored(api:Api,request:{snapshotId:string;source:'record'|'agreement';id:string}){
 let got=await api<Download>('documents/download',{...request,acknowledgeDetection:false});
 if(got.needsAcknowledgement){
  if(!confirm(`A malware scan of this file reported "${got.scan.detection??'a detection'}" (${got.scan.engine??'scanner'}, signatures ${got.scan.signatureVersion??'unknown'}). `+
   'Download it only if you intend to examine it safely.'))return;
  got=await api<Download>('documents/download',{...request,acknowledgeDetection:true});
 }
 if(got.content!==null)saveFile(got.filename,got.content);
}

/** Filed legal documents and agreement files: one filterable list, with a document's history, links and downloads on selection. */
export function setupDocumentRegister(root:HTMLElement,o:Options){
 let epoch=0,read:Register|undefined,rows:Row[]=[],grid:GridHandle|undefined,layout:GridLayout=emptyGridLayout(),directory:Directory|undefined;
 let retained:{key:string;operationId:string}|undefined;
 root.replaceChildren();root.classList.add('document-register');
 const filters=node('form',undefined,'statements-form'),kind=node('select'),party=node('select'),text=node('input'),from=node('input'),to=node('input'),
  withdrawn=node('input'),go=node('button','Read documents'),file=button('File a document',()=>showFiling());
 filters.noValidate=true;text.type='search';from.type='date';to.type='date';withdrawn.type='checkbox';withdrawn.dataset.register='withdrawn';go.type='submit';
 kind.dataset.register='class';party.dataset.register='counterparty';text.dataset.register='text';go.dataset.register='read';file.dataset.register='file';
 const withdrawnLabel=node('label');withdrawnLabel.append(withdrawn,' Include withdrawn');
 filters.append(labelled('Kind',kind),labelled('Counterparty',party),labelled('Title, reference or file name',text),labelled('Document date from',from),
  labelled('Document date to',to),withdrawnLabel,go,file);
 const message=node('p',undefined,'statements-message');message.dataset.register='message';message.setAttribute('role','status');
 const list=node('section',undefined,'statements-list'),more=button('Read more documents',()=>void o.act(()=>load(true))),
  detail=node('section',undefined,'statements-detail'),editor=node('section',undefined,'statements-detail');
 more.hidden=true;more.dataset.register='more';detail.dataset.register='detail';editor.dataset.register='editor';
 root.append(node('p','Agreement files, supporting documents, term sheets and confirmation files. A filed document is evidence: it creates no obligation and proves no payment.','statements-intro'),
  filters,message,list,more,detail,editor);

 const time=(value:string|null|undefined)=>value?userTime(value,o.zone()):'—';
 const linkText=(link:Link)=>link.kind==='agreement'?`Agreement ${link.name} · ${link.code}`
  :link.kind==='trade'?`${friendly(link.product)} trade executed ${time(link.executedAt)}`
  :`Confirmation ${link.reference} (${friendly(link.status)}) · ${friendly(link.product)} trade`;
 function clear(){if(grid){if(grid.ready())layout=grid.layout();grid.destroy();grid=undefined;}list.replaceChildren();detail.replaceChildren();editor.replaceChildren();}
 function filter(){
  return {limit:pageRows,classes:kind.value?[kind.value]:null,text:text.value.trim()||null,counterpartyId:party.value||null,
   documentFrom:from.value||null,documentTo:to.value||null,withdrawn:withdrawn.checked};
 }
 function show(){
  clear();more.hidden=!read!.next;file.hidden=!read!.working||!read!.classes.some(c=>c.canFile);
  if(!read!.classes.length){message.textContent='Your current role does not include any kind of filed document.';return;}
  message.textContent=rows.length?`${rows.length} ${rows.length===1?'document':'documents'}${read!.next?' so far':''}. Select one for its history, links and file.`:'No document matches.';
  if(!rows.length)return;
  const host=node('div');host.dataset.registerTable='documents';host.setAttribute('aria-label','Filed documents');list.append(host);
  const cells=rows.map(r=>[r.reference,classNames[r.class]??friendly(r.class),r.title,r.counterparty?.name??'—',r.legalEntity?.name??'—',
   r.documentDate??'—',time(r.filedAt),r.filedBy??'—',friendly(r.status),scanNames[r.scan.state]]);
  grid=renderDataGrid(host,'document-register',JSON.stringify(['documents',o.source()]),
   ['Reference','Kind','Title','Counterparty','Legal entity','Document date','Filed','Filed by','Status','Scan'],cells,[],o.busy,{
    keys:['reference','kind','title','counterparty','entity','date','filed','filedBy','status','scan'],rowKeys:rows.map(r=>r.id),
    searchText:cells.map(row=>row.join(' ')),pageSize:rows.length>25?25:undefined,rowHeight:41,layout,onLayout:next=>{layout=next;},stretch:true,
    onRowOpen:index=>{void o.act(()=>open(rows[index]));return true;},onRowSelect:index=>{void o.act(()=>open(rows[index]));return true;}});
 }
 async function load(next=false){
  const ticket=++epoch,snapshotId=o.source();message.textContent='Reading documents…';
  const value=await o.api<Register>('documents/register',{snapshotId,filter:{...filter(),after:next?read?.next??null:null}});
  if(ticket!==epoch)return;
  rows=next?[...rows,...value.rows]:value.rows;read=value;
  const chosen=kind.value;options(kind,value.classes,c=>c.class,c=>classNames[c.class]??friendly(c.class),'All kinds');kind.value=chosen;
  if(!directory){
   directory=await o.api<Directory>('desk/directory',{snapshotId});if(ticket!==epoch)return;
   options(party,directory.parties,p=>p.id,p=>p.name,'All counterparties');
  }
  show();
 }
 const download=(source:Row['source'],id:string)=>downloadStored(o.api,{snapshotId:o.source(),source,id});
 async function open(row:Row){
  const ticket=epoch,d=await o.api<Details>('documents/details',{snapshotId:o.source(),source:row.source,id:row.id});
  if(ticket!==epoch)return;
  detail.replaceChildren();editor.replaceChildren();
  detail.append(node('h3',`${d.reference} · ${d.title}`));
  const facts=node('dl','audit-details-facts');
  const fact=(name:string,value:string)=>{facts.append(node('dt',name),node('dd',value));};
  fact('Kind',classNames[d.class]??friendly(d.class));fact('Status',friendly(d.status)+(d.reason?` — ${d.reason}`:''));
  fact('Counterparty',d.counterparty?.name??'—');fact('Legal entity',d.legalEntity?.name??'—');
  if(d.documentDate)fact('Document date',d.documentDate);
  if(d.filedAt)fact('Filed',`${time(d.filedAt)} by ${d.filedBy??'—'}`);
  fact('File',`${d.filename} · ${sizeText(d.byteSize)}`);fact('Scan',scanNames[d.scan.state]+(d.scan.detection?`: ${d.scan.detection}`:''));
  if(d.links.length)fact('Filed against',d.links.map(linkText).join('; '));
  if(d.linksWithheld)fact('Links not shown',`${d.linksWithheld} ${d.linksWithheld===1?'link is':'links are'} to records your role or this context cannot view.`);
  detail.append(facts);
  const actions=node('div','document-actions');
  actions.append(button('Download',()=>void o.act(()=>download(d.source,d.id)),''));
  const canChange=read!.working&&d.source==='record'&&read!.classes.some(c=>c.class===d.class&&c.canFile);
  if(canChange&&d.status==='current')actions.append(button('Replace file',()=>showChange(d,'replace')),button('Correct title or date',()=>showChange(d,'correct')),
   button('Withdraw',()=>showChange(d,'withdraw')));
  if(canChange&&d.status==='withdrawn')actions.append(button('Reinstate',()=>void o.act(()=>change(d,'reinstate',{}))));
  detail.append(actions);
  const table=(title:string,headers:string[],cells:(string|HTMLElement)[][])=>{
   detail.append(node('h4',title));const host=node('div');detail.append(host);
   renderRegularTable(host,'document-'+title.toLowerCase().replaceAll(' ','-'),d.id,headers,cells,[],o.busy);
  };
  table('Revisions',['Revision','Title','Status','Document date','Recorded','Recorded by','File',''],d.revisions.map(r=>[
   String(r.revision),r.title,friendly(r.status)+(r.reason?` — ${r.reason}`:''),r.documentDate??'—',time(r.filedAt??r.effectiveAt),r.filedBy??'—',r.filename??'No file',
   r.filename?button('Download',()=>void o.act(()=>download(d.source,r.id))):'']));
  if(d.downloads.length)table(d.downloadsComplete?'Downloads':'Your downloads',['Downloaded','By','Revision'],d.downloads.map(x=>[time(x.at),x.by??'—',String(x.revision)]));
  else detail.append(node('p',d.downloadsComplete?'This document has not been downloaded.':'You have not downloaded this document.'));
  detail.append(auditDetails('Audit & technical details',[['Content digest (SHA-256)',d.sha256],['Document identifier',d.recordId??d.id],['Revision identifier',d.id],
   ['Size in bytes',String(d.byteSize)],['Scan engine',d.scan.engine?`${d.scan.engine} ${d.scan.engineVersion??''}`.trim():'—'],
   ['Scan signatures',d.scan.signatureVersion??'—'],['Scanned',time(d.scan.scannedAt)]]));
 }
 // A retried command keeps its operation, so a repeated click or a lost answer records the fact once.
 async function send(record:Record<string,unknown>){
  const key=JSON.stringify(record);if(retained?.key!==key)retained={key,operationId:crypto.randomUUID()};
  const saved=await o.api<{id:string;recordId:string;reference:string}>('documents/file',{operationId:retained.operationId,record});
  retained=undefined;await load();
  const row=rows.find(r=>r.recordId===saved.recordId);if(row)await open(row);
  message.textContent=`${saved.reference} is recorded.`;
 }
 async function pdf(input:HTMLInputElement){
  const chosen=input.files?.[0];
  if(!chosen)throw Error('Choose the PDF to file.');
  if(chosen.size>maximumBytes||!chosen.name.toLowerCase().endsWith('.pdf'))throw Error('Choose a PDF of at most 8 MB.');
  return {filename:chosen.name,content:await base64(chosen)};
 }
 const change=(d:Details,action:string,body:Record<string,unknown>)=>send({action,recordId:d.recordId,expectedRevision:d.revision,...body});
 function showChange(d:Details,action:'replace'|'correct'|'withdraw'){
  const form=node('form',undefined,'desk-form'),save=node('button',action==='replace'?'Replace file':action==='correct'?'Save correction':'Withdraw');
  save.type='submit';form.noValidate=true;form.dataset.register='change';editor.replaceChildren(node('h4',`${save.textContent} · ${d.reference}`),form);
  if(action==='replace'){
   const input=node('input');input.type='file';input.accept='application/pdf';form.append(labelled('PDF (up to 8 MB)',input),save);
   form.onsubmit=event=>{event.preventDefault();void o.act(async()=>change(d,action,await pdf(input)));};
  }else if(action==='withdraw'){
   const reason=node('textarea');reason.maxLength=500;reason.dataset.register='reason';form.append(labelled('Reason (the document and its file are kept)',reason),save);
   form.onsubmit=event=>{event.preventDefault();void o.act(async()=>{if(!reason.value.trim())throw Error('State why the document is withdrawn.');await change(d,action,{reason:reason.value.trim()});});};
  }else{
   // A correction restates the title and date. What the document is filed against stays exactly as recorded.
   const title=node('input'),date=node('input');title.maxLength=160;title.value=d.title;date.type='date';date.value=d.documentDate??'';
   title.dataset.register='title';date.dataset.register='date';
   form.append(labelled('Title',title),labelled('Date on the document',date),save);
   form.onsubmit=event=>{event.preventDefault();void o.act(async()=>{
    if(!title.value.trim()||!date.value)throw Error('Enter the title and the date on the document.');
    await change(d,action,{title:title.value.trim(),documentDate:date.value,links:null,legalEntityId:null,legalEntityRevision:null,counterpartyId:null,counterpartyRevision:null});});};
  }
 }
 /** Title, date and what the document is filed against; a kind decides which links it takes. */
 function termFields(kindOf:string){
  const title=node('input'),date=node('input'),entity=node('select'),counterparty=node('select'),agreement=node('select'),trades=node('select'),confirmation=node('select');
  title.maxLength=160;date.type='date';trades.multiple=true;
  title.dataset.register='title';date.dataset.register='date';entity.dataset.register='entity';counterparty.dataset.register='filing-counterparty';agreement.dataset.register='agreement';
  const dir=directory!,heads=dir.agreements.filter((a,i,all)=>all.findIndex(x=>x.code===a.code)===i);
  options(entity,dir.entities,p=>p.id,p=>p.name,'Taken from the agreement or trade');options(counterparty,dir.parties,p=>p.id,p=>p.name,'Taken from the agreement or trade');
  options(agreement,heads,a=>a.id,a=>`${a.name} · ${a.code}`,kindOf==='term_sheet'?'No agreement':undefined);
  options(trades,dir.trades,t=>`${t.trade_id}/${t.revision}`,t=>`${friendly(t.product)} trade executed ${time(t.executed_at)} · revision ${t.revision}`);
  const confirmations=dir.trades.flatMap(t=>t.confirmations.map(c=>({...c,trade:t})));
  options(confirmation,confirmations,c=>c.id,c=>`${c.reference} (${friendly(c.status)}) · ${friendly(c.trade.product)} trade executed ${time(c.trade.executed_at)}`);
  const fields=[labelled('Title',title),labelled('Date on the document',date)];
  if(kindOf==='agreement_supporting')fields.push(labelled('Agreement',agreement));
  if(kindOf==='term_sheet')fields.push(labelled('Agreement (optional)',agreement),labelled('Trades it led to (optional)',trades),labelled('Legal entity',entity),labelled('Counterparty',counterparty));
  if(kindOf==='trade_confirmation')fields.push(labelled('Recorded confirmation',confirmation));
  return {fields,read(){
   if(!title.value.trim()||!date.value)throw Error('Enter the title and the date on the document.');
   const links:Record<string,unknown>[]=[];
   if(kindOf!=='trade_confirmation'&&agreement.value)links.push({kind:'agreement',id:agreement.value});
   if(kindOf==='term_sheet')for(const option of trades.selectedOptions){const [tradeId,revision]=option.value.split('/');links.push({kind:'trade',tradeId,revision:Number(revision)});}
   if(kindOf==='trade_confirmation'){if(!confirmation.value)throw Error('Choose the recorded confirmation this file belongs to.');links.push({kind:'confirmation',id:confirmation.value});}
   const chosen=(select:HTMLSelectElement,list:Party[])=>list.find(p=>p.id===select.value);
   const e=kindOf==='term_sheet'?chosen(entity,dir.entities):undefined,p=kindOf==='term_sheet'?chosen(counterparty,dir.parties):undefined;
   if(!links.length&&(!e||!p))throw Error('Choose the legal entity and counterparty, or an agreement or trade.');
   return {title:title.value.trim(),documentDate:date.value,links,legalEntityId:e?.id??null,legalEntityRevision:e?.revision??null,
    counterpartyId:p?.id??null,counterpartyRevision:p?.revision??null};
  }};
 }
 function showFiling(){
  detail.replaceChildren();
  const form=node('form',undefined,'desk-form'),filing=node('select'),input=node('input'),save=node('button','File document'),body=node('div');
  form.noValidate=true;input.type='file';input.accept='application/pdf';save.type='submit';filing.dataset.register='filing-class';form.dataset.register='filing';input.dataset.register='pdf';
  options(filing,read!.classes.filter(c=>c.canFile),c=>c.class,c=>classNames[c.class]??friendly(c.class));
  let terms=termFields(filing.value);
  const redraw=()=>{terms=termFields(filing.value);body.replaceChildren(...terms.fields);};
  filing.onchange=redraw;redraw();
  form.append(labelled('Kind',filing),body,labelled('PDF (up to 8 MB)',input),save);
  editor.replaceChildren(node('h4','File a document'),node('p','The file is scanned for malware before it is stored. A file is refused if the scanner reports a detection or does not answer.'),form);
  form.onsubmit=event=>{event.preventDefault();void o.act(async()=>send({action:'file',class:filing.value,...terms.read(),...await pdf(input)}));};
 }
 function forget(){epoch++;read=undefined;rows=[];directory=undefined;retained=undefined;clear();more.hidden=true;message.textContent='';}
 filters.onsubmit=event=>{event.preventDefault();if(!o.busy())void o.act(()=>load());};
 return {
  reset:forget,
  load:()=>load(),
  // The profile time zone changed: shown instants follow it.
  refresh(){if(read)show();},
  sync(){for(const control of [go,file,more,kind,party,text,from,to,withdrawn])control.disabled=o.busy();}
 };
}
