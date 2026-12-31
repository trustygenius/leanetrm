// Changes to booked trades that a second person approves (D654). The server refuses one until it is approved. This page asks
// whether to send it, lists what was sent, and lets the sender apply an approved one by sending the same request again.
import {userTime} from './user-time-display.js';
import {friendly} from './market-view.js';
import {powerMarketLabels} from './display-labels.js';
import {renderRegularTable} from './regular-table.js';
import {sentCode} from './trade-requests.js';

type Value=string|number|boolean|null;
type Difference={path:string[];from?:Value;to?:Value};
export type Command={path:string;body:Record<string,unknown>};
type State='waiting'|'approved'|'saved'|'rejected'|'withdrawn'|'out_of_date'|'request_used'|'expired'|'approver_left';
type Proposal={operationId:string;tradeReference:string;product:string;baseRevision:number;effectiveAt:string;reason:string|null;
 changes:{values:Difference[];others:number;replacesEarlier:boolean};names:Record<string,string|null>;proposedBy:string;proposedAt:string;expiresAt:string;state:State;
 mine:boolean;decidedBy:string|null;decidedAt:string|null;note:string|null;command:Command|null};
type Directory={canApprove:boolean;canAmend:boolean;policy:{secondPerson:number;freeHours:number};proposals:Proposal[]};
type Options={api:<T>(path:string,body?:unknown)=>Promise<T>;act:(work:()=>Promise<void>)=>Promise<void>;busy:()=>boolean;zone:()=>string};

export const approvalHeaders:Readonly<Record<string,string>>={'X-OpenETRM-Trade-Change':'send-for-approval'};
export const approvalQuestion='Another person has to approve this change. Send it for approval? The trade does not change until it is approved and you apply it.';
export const sentForApproval=()=>Object.assign(Error('Sent for approval. The trade has not changed. Follow it under Trading, Trade changes.'),{code:sentCode});

/** What answers a request that was refused for approval: the person says whether to send it, and `resend` sends it. */
export async function askForApproval(refused:Error&{code?:string},resend:(headers:Readonly<Record<string,string>>)=>Promise<Response>):Promise<Response>{
 if(refused.code!=='trade_change_needs_approval'||!confirm(approvalQuestion))throw refused;
 const response=await resend(approvalHeaders);
 if(response.status===202)throw sentForApproval();
 return response;
}

const states:Record<State,string>={waiting:'Waiting for approval',approved:'Approved, not applied yet',saved:'Applied',rejected:'Rejected',
 withdrawn:'Withdrawn',out_of_date:'Out of date: the trade changed since',request_used:'Void: its request number was used for another trade',expired:'Expired',approver_left:'Void: the approver no longer has access'};
const identity=/^[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}$/,moment=/^\d{4}-\d\d-\d\dT\d\d:\d\d(:\d\d(\.\d+)?)?(Z|[+-]\d\d:\d\d)$/;

const names:Readonly<Record<string,string>>={boundaryAt:'New terms from',effectiveDay:'New terms from'};
/** A term's name in words, from the keys and positions that lead to it. */
export function termLabel(path:readonly string[]):string{
 return path.map(part=>{
  if(/^\d+$/.test(part))return String(Number(part)+1);
  if(names[part])return names[part];
  const words=friendly(part.replace(/([a-z\d])([A-Z])/g,'$1_$2').toLowerCase());
  return words.replace(/ Revision$/,' record version').replace(/ ID$/i,'');
 }).join(' · ');
}
/** The value of a term, by its last key, in words: the name behind an identity, the person's own time zone for an instant. */
export function termValue(value:Value|undefined,names:Record<string,string|null>,time:(instant:string)=>string,term=''):string{
 if(value===undefined||value===null||value==='')return 'None';
 if(typeof value==='boolean')return value?'Yes':'No';
 const text=String(value);
 if(identity.test(text))return names[text]??'A record without a name here';
 if(moment.test(text))return time(text);
 if(term==='market')return powerMarketLabels[text]??text;
 return typeof value==='string'&&/^[a-z][a-z\d]*(_[a-z\d]+)+$/.test(text)?friendly(text):text;
}
/** The approved request. The backend names the close it was entered on, or none where that close is not open. */
export function approvedRequest(command:Command):Record<string,unknown>{
 const context=(command.body.context??command.body) as {snapshotId:string|null};
 if(!context.snapshotId)throw Error('The market close this change was entered on is not open here. Enter the change again and send it for approval.');
 return command.body;
}

const node=<K extends keyof HTMLElementTagNameMap>(tag:K,text?:string,css?:string)=>{const n=document.createElement(tag);if(text!==undefined)n.textContent=text;if(css)n.className=css;return n;};

export function setupTradeChanges(root:HTMLElement,o:Options){
 let epoch=0,read:Directory|undefined,chosen:string|undefined;
 root.replaceChildren();root.classList.add('trade-changes');
 const intro=node('p','A change to a booked trade that another person approves before it is saved. Whoever sent it applies it after it is approved.','statements-intro');
 const refresh=node('button','Refresh','secondary'),message=node('p',undefined,'statements-message'),list=node('section',undefined,'statements-list'),detail=node('section',undefined,'statements-detail');
 refresh.type='button';refresh.dataset.tradeChanges='refresh';refresh.onclick=()=>void o.act(load);
 message.setAttribute('role','status');message.dataset.tradeChanges='message';list.dataset.tradeChanges='list';detail.dataset.tradeChanges='detail';
 root.append(intro,refresh,message,list,detail);
 const time=(value:string)=>userTime(value,o.zone());

 function rule(directory:Directory){
  const {secondPerson,freeHours}=directory.policy;
  if(!secondPerson)return 'This workspace does not ask for a second person. An access administrator can turn that on under Users & access.';
  return freeHours?`Changes need a second person from ${freeHours} ${freeHours===1?'hour':'hours'} after booking.`:'Every change to a booked trade needs a second person.';
 }
 function show(){
  list.replaceChildren();detail.replaceChildren();
  message.textContent=rule(read!)+(read!.proposals.length?'':' Nothing has been sent for approval.');
  if(!read!.proposals.length)return;
  const host=node('div');host.dataset.tradeChangesTable='proposals';list.append(host);
  renderRegularTable(host,'trade-changes',JSON.stringify(['trade-changes',o.zone()]),['Trade','Product','Sent by','Sent','State',''],read!.proposals.map(p=>{
   const open=node('button','Open','secondary');open.type='button';open.dataset.tradeChange=p.operationId;open.setAttribute('aria-label',`Open the change to ${p.tradeReference}`);
   open.onclick=()=>{chosen=p.operationId;show();detail.scrollIntoView({block:'nearest'});};
   return [p.tradeReference,friendly(p.product),p.mine?`${p.proposedBy} (you)`:p.proposedBy,time(p.proposedAt),states[p.state],open];
  }),[],o.busy);
  const proposal=read!.proposals.find(p=>p.operationId===chosen);if(proposal)describe(proposal);
 }
 function describe(p:Proposal){
  detail.append(node('h3',`Change to ${p.tradeReference}`));
  const facts=node('dl',undefined,'audit-details-facts');
  const fact=(name:string,...value:(string|Node)[])=>{const d=node('dd');d.append(...value);facts.append(node('dt',name),d);};
  fact('State',states[p.state]);fact('Sent',time(p.proposedAt),` by ${p.proposedBy}`);
  if(p.state==='waiting'||p.state==='approved')fact('Can be approved and applied until',time(p.expiresAt));
  fact('Changes version',String(p.baseRevision));fact('Applies from',time(p.effectiveAt));fact('Reason given',p.reason??'None');
  if(p.decidedAt)fact(p.state==='withdrawn'?'Withdrawn':p.state==='rejected'?'Rejected':'Approved',time(p.decidedAt),` by ${p.decidedBy}`);
  if(p.note)fact('Note',p.note);
  const host=node('div');host.dataset.tradeChangesTable='values';
  const text=(value:string)=>time(value).textContent!;
  detail.append(facts,node('h4','What changes'),host);
  renderRegularTable(host,'trade-change-values',JSON.stringify([p.operationId,o.zone()]),['Term','Now','After the change'],p.changes.values.map(v=>[
   termLabel(v.path),termValue(v.from,p.names,text,v.path.at(-1)),termValue(v.to,p.names,text,v.path.at(-1))]),[],o.busy);
  if(p.changes.others)detail.append(node('p',`${p.changes.others} more ${p.changes.others===1?'value changes':'values change'} and ${p.changes.others===1?'is':'are'} not listed here.`,'trade-changes-more'));
  if(p.changes.replacesEarlier)detail.append(node('p','This change starts before the last one, so it also replaces the terms the trade had before that one. The list compares it with the last one only. Open the trade to see its earlier versions.','trade-changes-earlier'));
  if(p.state==='waiting'&&(p.mine||read!.canApprove))decision(p);
  if(p.command)actions(button('Apply the change','apply','',()=>apply(p)));
 }
 const button=(label:string,action:string,css:string,work:()=>Promise<void>)=>{const b=node('button',label,css);b.type='button';b.dataset.tradeChanges=action;b.onclick=()=>void o.act(work);return b;};
 const actions=(...buttons:HTMLElement[])=>{const row=node('div',undefined,'document-actions');row.append(...buttons);detail.append(row);};
 function decision(p:Proposal){
  if(p.mine){detail.append(node('p','You sent this change. Another person approves it; you may withdraw it.'));actions(button('Withdraw','withdraw','secondary',()=>decide(p,'withdrawn','')));return;}
  const note=node('textarea'),label=node('label','Note (needed to reject)');note.maxLength=500;note.dataset.tradeChanges='note';label.append(note);detail.append(label);
  actions(button('Approve','approve','',()=>decide(p,'approved',note.value)),button('Reject','reject','secondary',async()=>{
   if(!note.value.trim())throw Error('Say why the change is rejected.');
   await decide(p,'rejected',note.value);
  }));
 }
 async function decide(p:Proposal,outcome:'approved'|'rejected'|'withdrawn',note:string){
  await o.api('trade-changes/decide',{operationId:p.operationId,decision:outcome,note:note.trim()});
  await load();
  message.textContent=outcome==='approved'?`Approved. ${p.proposedBy} can now apply the change to ${p.tradeReference}.`:`${states[outcome]}: the change to ${p.tradeReference}.`;
 }
 async function apply(p:Proposal){
  await o.api(p.command!.path,approvedRequest(p.command!));
  await load();
  message.textContent=`${p.tradeReference} is changed.`;
 }
 async function load(){
  const ticket=++epoch;message.textContent='Reading trade changes…';
  const value=await o.api<Directory>('trade-changes');if(ticket!==epoch)return;
  read=value;show();
 }
 return {load,
  reset(){epoch++;read=undefined;chosen=undefined;list.replaceChildren();detail.replaceChildren();message.textContent='';},
  // The profile time zone changed: shown instants follow it.
  refresh(){if(read)show();},
  sync(){root.querySelectorAll<HTMLButtonElement|HTMLTextAreaElement>('button,textarea').forEach(control=>{control.disabled=o.busy();});}
 };
}
