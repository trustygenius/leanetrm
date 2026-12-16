import {renderRegularTable} from './regular-table.js';
type Api=<T>(path:string,body?:unknown)=>Promise<T>;
type Clock={catalogId:string;revisionId:string;code:string};
type Agreement={id:string;code:string;name:string;revision:number};
type Terms={id:string;agreementCode:string;revision:number;agreementId:string;effectiveMonth:string;procedure:string;scopePolicy:string;products:string[];
 dueGrouping:string;clock:Clock|null;taxTreatment:string};
export type SettlementTermsDirectory={procedures:string[];dueGroupings:string[];products:string[];productLabels?:Record<string,string>;
 agreementProducts?:Record<string,string[]>;scopePolicy:string;taxTreatment:string;working:boolean;canEdit:boolean;
 agreements:Agreement[];clocks:Clock[];terms:Terms[]};

// The backend's own terms in the reader's words; a term this editor does not know is shown as the backend named it.
const procedures:Record<string,string>={gross_each_payee_invoices_v1:'Each party invoices what it is owed',net_we_issue_v1:'One net statement, issued by us',
 net_counterparty_issues_v1:'One net statement, issued by the counterparty'};
const groupings:Record<string,string>={due_instant_v1:'By due instant',due_date_in_zone_v1:'By local due date'};
const taxes:Record<string,string>={no_tax_lines_v1:'No tax lines'};
const fallbackProducts:Record<string,string>={physical_gas:'Physical gas'};
const named=(names:Record<string,string>,code:string)=>names[code]??code;
export const productLabel=(code:string,labels?:Record<string,string>)=>labels?.[code]??fallbackProducts[code]??code;
export const availableProductsFor=(d:Pick<SettlementTermsDirectory,'products'|'agreementProducts'>,agreementId:string):string[]=>
 agreementId&&d.agreementProducts?.[agreementId]?d.agreementProducts[agreementId]:d.products;
export const formatProductList=(codes:string[],labels?:Record<string,string>)=>codes.map(p=>productLabel(p,labels)).join(', ');

const element=<K extends keyof HTMLElementTagNameMap>(tag:K,text?:string)=>{const n=document.createElement(tag);if(text!==undefined)n.textContent=text;return n;};
const monthName=(value:string)=>new Intl.DateTimeFormat('en',{month:'long',year:'numeric',timeZone:'UTC'}).format(new Date(value+'T00:00:00Z'));
const clockKey=(c:Clock)=>JSON.stringify([c.catalogId,c.revisionId,c.code]);

/** Settlement terms of each agreement (D515 / D606): retained revisions, and an explicit form an agreement manager records them through. */
export function setupSettlementTerms(o:{api:Api;act:(work:()=>Promise<void>)=>Promise<void>;source:()=>string;busy:()=>boolean;zone:()=>string}){
 const root=document.getElementById('settlement-terms')!,summary=element('div'),editor=element('div'),message=element('p');
 const intro=element('p','How each agreement’s cash is stated, netted and documented, from a delivery month on. Statements read these terms.');
 message.setAttribute('role','status');message.dataset.terms='message';root.append(intro,summary,editor,message);
 let generation=0,dirty=false,retained:{key:string;operationId:string}|undefined;
 const reset=()=>{generation++;dirty=false;retained=undefined;summary.replaceChildren();editor.replaceChildren();message.textContent='';};
 async function load(){
  const request=++generation,snapshotId=o.source();
  const d=await o.api<SettlementTermsDirectory>('desk/settlement-terms/read',{snapshotId});if(request!==generation||o.source()!==snapshotId)return;
  dirty=false;retained=undefined;summary.replaceChildren();editor.replaceChildren();
  const agreementName=(code:string)=>{const a=d.agreements.find(x=>x.code===code);return a?`${a.name} · ${code}`:code;};
  const host=element('div');summary.append(host);
  const multiProduct=d.products.length>1;
  const orderProducts=(codes:string[])=>[...codes].sort((a,b)=>{
   const ia=d.products.indexOf(a),ib=d.products.indexOf(b);
   return (ia===-1?999:ia)-(ib===-1?999:ib)||a.localeCompare(b);
  });
  const headers=multiProduct?['Agreement','Revision','From','Products','Procedure','Due grouping','Tax']:['Agreement','Revision','From','Procedure','Due grouping','Tax'];
  renderRegularTable(host,'settlement-terms',snapshotId,headers,d.terms.map(t=>multiProduct
   ?[agreementName(t.agreementCode),String(t.revision),monthName(t.effectiveMonth),formatProductList(orderProducts(t.products),d.productLabels),
     named(procedures,t.procedure),named(groupings,t.dueGrouping)+(t.clock?` · ${t.clock.code}`:''),named(taxes,t.taxTreatment)]
   :[agreementName(t.agreementCode),String(t.revision),monthName(t.effectiveMonth),
     named(procedures,t.procedure),named(groupings,t.dueGrouping)+(t.clock?` · ${t.clock.code}`:''),named(taxes,t.taxTreatment)]),[1],o.busy);
  if(!d.working||!d.canEdit)return;
  const record=element('button','Record terms');record.type='button';record.className='secondary';record.dataset.terms='record';record.onclick=()=>{dirty=false;retained=undefined;message.textContent='';form(d);};
  summary.append(record);
  function form(d:SettlementTermsDirectory){
   const f=element('form');f.className='card';f.dataset.terms='form';f.append(element('h3','Settlement terms revision'));
   const fields=element('div');fields.className='schedule-fields';f.append(fields);
   const add=<T extends HTMLElement>(label:string,field:T,name:string)=>{field.dataset.termsField=name;const l=element('label',label);l.append(field);fields.append(l);return field;};
   // Every choice starts empty: saving states it, and nothing is chosen for the person.
   const choose=<T,>(values:T[],value:(x:T)=>string,label:(x:T)=>string,prompt:string)=>{const s=element('select');s.required=true;
    s.append(new Option(prompt,'',true,true));for(const x of values)s.append(new Option(label(x),value(x)));return s;};
   const agreement=add('Agreement',choose(d.agreements,a=>a.id,a=>`${a.name} · ${a.code} · revision ${a.revision}`,'Choose an agreement'),'agreement');
   const month=add('Governs delivery months from',element('input'),'month');month.type='month';month.required=true;
   const procedure=add('Procedure',choose(d.procedures,x=>x,x=>named(procedures,x),'Choose who documents what'),'procedure');
   const grouping=add('Due grouping',choose(d.dueGroupings,x=>x,x=>named(groupings,x),'Choose how due amounts group'),'grouping');
   const clock=add('Clock for local due dates',choose(d.clocks,clockKey,c=>c.code,'Choose a published clock'),'clock');
   const clockLabel=clock.closest('label')!;
   const local=()=>grouping.value==='due_date_in_zone_v1';
   const syncClock=()=>{clockLabel.hidden=!local();clock.required=local();if(!local())clock.value='';};syncClock();

   const productHost=element('div');productHost.dataset.terms='products';fields.append(productHost);
   let renderedAgreement='';
   let checkboxes:HTMLInputElement[]=[];
   const syncProducts=()=>{
    const key=agreement.value;
    if(key===renderedAgreement&&productHost.childElementCount>0)return;
    renderedAgreement=key;productHost.replaceChildren();checkboxes=[];
    const available=availableProductsFor(d,key);
    if(!key&&d.products.length>1){
     productHost.append(element('p',`Products: choose an agreement to elect its covered products · ${named(taxes,d.taxTreatment)}`));
     return;
    }
    if(available.length<=1){
     productHost.append(element('p',`Products: ${formatProductList(available,d.productLabels)} · ${named(taxes,d.taxTreatment)}`));
     return;
    }
    const group=element('fieldset');group.append(element('legend','Products covered by these terms'));
    for(const code of available){
     const box=element('input');box.type='checkbox';box.value=code;box.dataset.termsProduct=code;
     const wrap=element('label');wrap.append(box,document.createTextNode(' '+productLabel(code,d.productLabels)));
     group.append(wrap);checkboxes.push(box);
    }
    productHost.append(group,element('p',named(taxes,d.taxTreatment)));
   };
   syncProducts();

   const submit=element('button','Save terms');submit.type='submit';
   const cancel=element('button','Cancel');cancel.type='button';cancel.className='secondary';cancel.onclick=()=>{dirty=false;retained=undefined;editor.replaceChildren();};
   f.append(submit,cancel);editor.replaceChildren(f);
   f.oninput=f.onchange=()=>{dirty=true;message.textContent='';syncClock();syncProducts();};
   f.onsubmit=e=>{e.preventDefault();void o.act(async()=>{
    if(!f.reportValidity())return;
    const chosen=d.agreements.find(a=>a.id===agreement.value)!,picked=d.clocks.find(c=>clockKey(c)===clock.value);
    const available=availableProductsFor(d,chosen.id);
    const elected=available.length<=1?[...available]:checkboxes.filter(b=>b.checked).map(b=>b.value).sort();
    if(!elected.length){message.textContent='Choose at least one product covered by this agreement.';return;}
    const record={agreementId:chosen.id,effectiveMonth:month.value+'-01',procedure:procedure.value,scopePolicy:d.scopePolicy,products:elected,
     dueGrouping:grouping.value,clock:local()&&picked?picked:null,taxTreatment:d.taxTreatment,
     expectedRevision:Math.max(0,...d.terms.filter(t=>t.agreementCode===chosen.code).map(t=>t.revision))};
    // A retry of the same record keeps its operation, so an interrupted save is answered with its first outcome.
    const key=JSON.stringify(record);if(retained?.key!==key)retained={key,operationId:crypto.randomUUID()};
    const result=await o.api<{revision:number}>('desk/settlement-terms',{operationId:retained.operationId,record});
    if(request!==generation)return;retained=undefined;await load();message.textContent=`Saved terms revision ${result.revision}.`;
   });};
  }
 }
 return {load,reset,edited:()=>dirty};
}
