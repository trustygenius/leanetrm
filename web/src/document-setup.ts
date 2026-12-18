import {renderRegularTable} from './regular-table.js';
import {displayInstant} from './market-view.js';
import {zonedInput} from './user-time.js';
import {userZone} from './user-time-display.js';
type Api=<T>(path:string,body?:unknown)=>Promise<T>;
type Clock={catalogId:string;revisionId:string;code:string};
type Entity={id:string;code:string;name:string;revision:number};
type Series={id:string;code:string;prefix:string;width:number;firstNumber:number;firstNumberText:string;clock:Clock;legalEntity:Entity|null};
type SeriesDirectory={working:boolean;canEdit:boolean;series:Series[];entities:Entity[];clocks:Clock[]};
type Details={id:string;partyKind:string;partyId:string;revision:number;effectiveAt:string;addressLines:string[];countryCode:string;invoiceContact:string;taxRegistration:string|null};
type Party={kind:string;id:string;code:string;name:string;revision:number};
type DetailsDirectory={working:boolean;canEdit:boolean;details:Details[];parties:Party[]};
type Currency={catalogId:string;revisionId:string;code:string};
type Remittance={id:string;revision:number;legalEntity:Entity|null;currency:Currency;effectiveAt:string;lines:string[];evidence:string;state:string;inForce:boolean;
 proposedBy:string|null;proposedByMe:boolean;decidedBy:string|null;decisionEvidence:string|null;canApprove:boolean;canReject:boolean};
type RemittanceDirectory={working:boolean;canEdit:boolean;instructions:Remittance[];entities:Entity[];currencies:(Currency&{displayCode:string;name:string})[]};
type Options={api:Api;act:(work:()=>Promise<void>)=>Promise<void>;source:()=>string;busy:()=>boolean;zone:()=>string};

const element=<K extends keyof HTMLElementTagNameMap>(tag:K,text?:string)=>{const n=document.createElement(tag);if(text!==undefined)n.textContent=text;return n;};
const clockKey=(c:Clock)=>JSON.stringify([c.catalogId,c.revisionId,c.code]);
const kinds:Record<string,string>={legal_entity:'Legal entity',counterparty:'Counterparty'};
const remittanceStates:Record<string,string>={pending:'Awaiting approval',approved:'Approved',rejected:'Rejected'};
const currencyKey=(c:Currency)=>JSON.stringify([c.catalogId,c.revisionId,c.code]);

// One editor card: a summary of the retained records, and on working data for an authorized account a form that saves one record.
// A retry of the same record keeps its operation, so an interrupted save is answered with its first outcome.
function card<D extends {working:boolean;canEdit:boolean}>(o:Options,id:string,intro:string,read:string,write:string,action:string,
 summarize:(host:HTMLElement,d:D)=>void,fields:(add:<T extends HTMLElement>(label:string,field:T,name:string)=>T,d:D)=>()=>Promise<unknown>,saved:(result:Record<string,unknown>)=>string){
 const root=document.getElementById(id)!,summary=element('div'),editor=element('div'),message=element('p');
 message.setAttribute('role','status');message.dataset.setup=`${id}-message`;root.append(element('p',intro),summary,editor,message);
 let generation=0,dirty=false,retained:{key:string;operationId:string}|undefined,loaded:D|undefined,summaryHost:HTMLElement|undefined;
 const reset=()=>{generation++;dirty=false;retained=undefined;loaded=undefined;summaryHost=undefined;summary.replaceChildren();editor.replaceChildren();message.textContent='';};
 function refresh(){if(loaded&&summaryHost){summaryHost.replaceChildren();summarize(summaryHost,loaded);}}
 async function load(){
  const request=++generation,snapshotId=o.source();
  const d=await o.api<D>(read,{snapshotId});if(request!==generation||o.source()!==snapshotId)return;
  loaded=d;dirty=false;summary.replaceChildren();editor.replaceChildren();
  summaryHost=element('div');summary.append(summaryHost);summarize(summaryHost,d);
  if(!d.working||!d.canEdit)return;
  const open=element('button',action);open.type='button';open.className='secondary';open.dataset.setup=`${id}-new`;summary.append(open);
  open.onclick=()=>{
   const f=element('form');f.className='card';f.dataset.setup=`${id}-form`;f.append(element('h3',action));
   const box=element('div');box.className='schedule-fields';f.append(box);
   const add=<T extends HTMLElement>(label:string,field:T,name:string)=>{field.dataset.setupField=name;const l=element('label',label);l.append(field);box.append(l);return field;};
   const record=fields(add,d);
   const submit=element('button','Save');submit.type='submit';
   const cancel=element('button','Cancel');cancel.type='button';cancel.className='secondary';cancel.onclick=()=>{dirty=false;retained=undefined;editor.replaceChildren();};
   f.append(submit,cancel);editor.replaceChildren(f);f.oninput=f.onchange=()=>{dirty=true;};
   f.onsubmit=e=>{e.preventDefault();void o.act(async()=>{
    if(!f.reportValidity())return;
    const value=await record(),key=JSON.stringify(value);if(retained?.key!==key)retained={key,operationId:crypto.randomUUID()};
    const result=await o.api<Record<string,unknown>>(write,{operationId:retained.operationId,record:value});
    if(request!==generation)return;retained=undefined;await load();message.textContent=saved(result);
   });};
  };
 }
 return {load,reset,refresh,edited:()=>dirty,say:(text:string)=>{message.textContent=text;}};
}

// Every choice starts empty: saving states it, and nothing is chosen for the person.
function choose<T>(values:T[],value:(x:T)=>string,label:(x:T)=>string,prompt:string){
 const s=element('select');s.required=true;s.append(new Option(prompt,'',true,true));for(const x of values)s.append(new Option(label(x),value(x)));return s;
}
function input(type:string,required=true){const i=element('input');i.type=type;i.required=required;return i;}

// One remittance revision opened from the table: its printed lines and evidence, and the decision this reader may take. A retry of
// the same decision keeps its operation, so an interrupted decision is answered with its first outcome.
function remittanceDecision(o:Options,host:HTMLElement,x:Remittance,decided:(text:string)=>Promise<void>){
 const panel=element('section');panel.className='card';panel.dataset.setup='remittance-instructions-details';
 panel.append(element('h3',`Revision ${x.revision} · ${x.legalEntity?.name??''} · ${x.currency.code.toUpperCase()}`));
 const printed=element('ol');for(const line of x.lines)printed.append(element('li',line));
 panel.append(element('p','Printed lines'),printed,element('p',`State: ${remittanceStates[x.state]??x.state}${x.inForce?' · in force now':''}`),element('p',`Evidence: ${x.evidence}`));
 if(x.decisionEvidence)panel.append(element('p',`Decision evidence: ${x.decisionEvidence}`));
 if(x.canReject){
  if(x.proposedByMe)panel.append(element('p','You proposed this revision. Another person approves it; you may withdraw it.'));
  const evidence=element('textarea');evidence.required=true;evidence.maxLength=500;evidence.dataset.setupField='decision-evidence';
  const label=element('label','Decision evidence');label.append(evidence);panel.append(label);
  let retained:{key:string;operationId:string}|undefined;
  const decide=(outcome:string,text:string)=>{const b=element('button',text);b.type='button';b.dataset.setup=`remittance-instructions-${outcome}`;
   if(outcome==='rejected')b.className='secondary';
   b.onclick=()=>void o.act(async()=>{
    if(!evidence.reportValidity())return;
    const record={proposalId:x.id,outcome,evidence:evidence.value.trim()},key=JSON.stringify(record);
    if(retained?.key!==key)retained={key,operationId:crypto.randomUUID()};
    await o.api('desk/remittance-instructions/decision',{operationId:retained.operationId,record});retained=undefined;
    await decided(outcome==='approved'?`Approved remittance instructions revision ${x.revision}.`:`Rejected remittance instructions revision ${x.revision}.`);
   });
   return b;};
  panel.append(...x.canApprove?[decide('approved','Approve')]:[],decide('rejected',x.proposedByMe?'Withdraw':'Reject'));
 }
 host.replaceChildren(panel);
}

/** Counterparty document series, billing details (D523) and remittance instructions (D603): what numbers, addresses and
 * payment instructions a counterparty document prints. */
export function setupDocumentSetup(o:Options){
 let effectiveControl:ReturnType<typeof zonedInput>|undefined,remittanceControl:ReturnType<typeof zonedInput>|undefined;
 const series=card<SeriesDirectory>(o,'document-series','Each series numbers one legal entity’s counterparty documents without gaps and dates them on one published clock. A series never changes; a new format is a new series.',
  'desk/document-series/read','desk/document-series','Create series',
  (host,d)=>renderRegularTable(host,'document-series',o.source(),['Code','Legal entity','First number','Clock'],d.series.map(x=>[
   x.code,x.legalEntity?.name??'',x.firstNumberText,x.clock.code]),[],o.busy),
  (add,d)=>{
   const code=add('Code · permanent',input('text'),'code');code.pattern='[a-z][a-z0-9_]{0,47}';
   const entity=add('Legal entity',choose(d.entities,e=>e.id,e=>`${e.name} · ${e.code}`,'Choose a legal entity'),'entity');
   const prefix=add('Prefix',input('text',false),'prefix');prefix.pattern='[A-Z0-9/\\-]{0,16}';
   const width=add('Digits',input('number'),'width');width.min='1';width.max='12';
   const first=add('First number',input('number'),'first');first.min='1';
   const clock=add('Clock for document dates',choose(d.clocks,clockKey,c=>c.code,'Choose a published clock'),'clock');
   return async()=>({code:code.value,legalEntityId:entity.value,prefix:prefix.value,width:Number(width.value),firstNumber:Number(first.value),
    clock:d.clocks.find(c=>clockKey(c)===clock.value)});
  },result=>`Saved series ${result.code}.`);
 const details=card<DetailsDirectory>(o,'billing-details','The address, contact and tax registration printed for each party, effective from a time. A document prints the revision in force when it is issued.',
  'desk/billing-details/read','desk/billing-details','Record billing details',
  (host,d)=>{
   const name=(x:Details)=>d.parties.find(p=>p.kind===x.partyKind&&p.id===x.partyId)?.name??x.partyId;
   renderRegularTable(host,'billing-details',JSON.stringify([o.source(),o.zone()]),['Party','Kind','Revision',`Effective · ${o.zone()}`,'Address','Country','Contact','Tax registration'],d.details.map(x=>[
    name(x),kinds[x.partyKind]??x.partyKind,String(x.revision),displayInstant(x.effectiveAt,o.zone()),x.addressLines.join(', '),x.countryCode,x.invoiceContact,x.taxRegistration??'']),[2],o.busy);
  },
  (add,d)=>{
   const party=add('Party',choose(d.parties,p=>JSON.stringify([p.kind,p.id]),p=>`${kinds[p.kind]??p.kind} · ${p.name}`,'Choose a party'),'party');
   const effectiveInput=add('Effective from · ',input('datetime-local'),'effective');effectiveInput.step='1';effectiveInput.before(userZone(o.zone()));
   const effective=zonedInput(effectiveInput,o.zone,o.api,{allowNow:true});effectiveControl=effective;
   const address=add('Address · one line each, up to six',element('textarea'),'address');address.required=true;
   const country=add('Country code',input('text'),'country');country.pattern='[A-Z]{2}';
   const contact=add('Invoice contact',input('text'),'contact');contact.maxLength=200;
   const tax=add('Tax registration · optional',input('text',false),'tax');tax.maxLength=100;
   return async()=>{
    const [kind,id]=JSON.parse(party.value) as [string,string];
    return {partyKind:kind,partyId:id,effectiveAt:await effective.instant(),addressLines:address.value.split('\n').map(line=>line.trim()).filter(Boolean),
     countryCode:country.value,invoiceContact:contact.value.trim(),taxRegistration:tax.value.trim()||null,
     expectedRevision:Math.max(0,...d.details.filter(x=>x.partyKind===kind&&x.partyId===id).map(x=>x.revision))};
   };
  },result=>`Saved billing details revision ${result.revision}.`);
 let opened:string|undefined;
 const remittance=card<RemittanceDirectory>(o,'remittance-instructions','The bank or payment lines a legal entity’s documents print for one currency, effective from a time. One person proposes a revision and another approves it; a document prints the approved revision in force when it is issued, and the table marks the one in force now.',
  'desk/remittance-instructions/read','desk/remittance-instructions','Propose remittance instructions',
  (host,d)=>{
   const listed=element('div'),details=element('div');host.append(listed,details);
   const open=(x:Remittance)=>{opened=x.id;remittanceDecision(o,details,x,async text=>{await remittance.load();remittance.say(text);});};
   renderRegularTable(listed,'remittance-instructions',JSON.stringify([o.source(),o.zone()]),['Legal entity','Currency','Revision',`Effective · ${o.zone()}`,'Printed lines','State','In force now','Proposed by','Decided by'],
    d.instructions.map(x=>[x.legalEntity?.name??'',x.currency.code.toUpperCase(),String(x.revision),displayInstant(x.effectiveAt,o.zone()),x.lines.join(' · '),
     remittanceStates[x.state]??x.state,x.inForce?'In force':'',x.proposedBy??'',x.decidedBy??'']),[2],o.busy,{onRowActivate:index=>open(d.instructions[index])});
   const kept=d.instructions.find(x=>x.id===opened);if(kept)open(kept);
  },
  (add,d)=>{
   const entity=add('Legal entity',choose(d.entities,e=>e.id,e=>`${e.name} · ${e.code}`,'Choose a legal entity'),'remittance-entity');
   const currency=add('Currency',choose(d.currencies,currencyKey,c=>`${c.displayCode} · ${c.name}`,'Choose a currency'),'remittance-currency');
   const effectiveInput=add('Effective from · ',input('datetime-local'),'remittance-effective');effectiveInput.step='1';effectiveInput.before(userZone(o.zone()));
   const effective=zonedInput(effectiveInput,o.zone,o.api,{allowNow:true});remittanceControl=effective;
   const lines=add('Printed lines · one line each, up to eight',element('textarea'),'remittance-lines');lines.required=true;
   const evidence=add('Evidence',element('textarea'),'remittance-evidence');evidence.required=true;evidence.maxLength=500;
   return async()=>{
    const chosen=d.currencies.find(c=>currencyKey(c)===currency.value)!;
    return {legalEntityId:entity.value,currency:{catalogId:chosen.catalogId,revisionId:chosen.revisionId,code:chosen.code},effectiveAt:await effective.instant(),
     lines:lines.value.split('\n').map(line=>line.trim()).filter(Boolean),evidence:evidence.value.trim(),
     expectedRevision:Math.max(0,...d.instructions.filter(x=>x.legalEntity?.id===entity.value&&x.currency.catalogId===chosen.catalogId&&x.currency.code===chosen.code)
      .map(x=>x.revision))};
   };
  },result=>result.state==='pending'?`Proposed remittance instructions revision ${result.revision}. Another person approves it before documents print it.`
  :`Remittance instructions revision ${result.revision} already states these lines and is ${(remittanceStates[String(result.state)]??String(result.state)).toLowerCase()}.`);
 return {
  async load(){await Promise.all([series.load(),details.load(),remittance.load()]);},
  reset(){effectiveControl=undefined;remittanceControl=undefined;opened=undefined;series.reset();details.reset();remittance.reset();},
  refresh(){effectiveControl?.refresh();remittanceControl?.refresh();details.refresh();remittance.refresh();},
  edited:()=>series.edited()||details.edited()||remittance.edited()
 };
}
