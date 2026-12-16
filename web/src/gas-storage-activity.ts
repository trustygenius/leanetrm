import {emptyGridLayout,renderDataGrid} from './data-grid.js';
import {displayPaymentDate} from './payment-date.js';
import {displayInstant,publicText} from './market-view.js';
import {retainedKnowledge} from './read-references.js';
import {PendingCommand} from './pending-command.js';

import {activityEventKindNames,attachFacilityProvenance,buildSettlementReviewPayload,parseStorageStatementPaste,
 facilityProvenance,settlementConventionForStatement,
 statementConventionLabel,statementConventionNames,statementExceptionLabel,settlementConventionLabel,
 type FacilityDayProvenance,type FacilityStatementDraftDay,type StorageStatementDayPayload} from './gas-storage-activity-model.js';

type Context=Record<string,unknown>;
type Api=<T>(path:string,body?:unknown,signal?:AbortSignal)=>Promise<T>;
type Contract={tradeId:string;instrumentId:string;unit:string;currency:string;read:Context;working:Context|null};
type Day=StorageStatementDayPayload;
type FacilityDraft={tradeId:string;instrumentId:string;asOf:string;draftRefusal:string|null;
 statementDraft:{opening:string;quantity:string;days:FacilityStatementDraftDay[];hasReconciliationRequired:boolean}|null};
type Statement={convention:string;instrumentId:string;planId:string;quantity:string;currency:string;opening:string;days:Day[]};
type Actuals={id:string;revision:number;evidence:string;statement:Statement;
 facilitySources?:{gasDay:string;planRevision:number;direction:string;quantity:string;reconciliationRequired:boolean}[]};
type Balance={gasDay:string;opening:string;injection:string;withdrawal:string;injectionFuel:string;withdrawalFuel:string;
 reportedClosing:string;calculatedClosing:string;closingVariance:string;planVariance:string;exceptions:string[]};
type Payment={from:string;paymentAt:string;complete:boolean;commodity:string|null;capacity:string;injectionCharge:string;
 withdrawalCharge:string;charges:string;net:string|null};
type Comparison={openingVariance:string;days:Balance[];payments:Payment[]};
type Review={month:string;state:'ready'|'posted'|'review'|'blocked'|'historical';expectedRevision:number;previousNet:string|null;reason:string|null};
type EventRow={id:string;kind:'actuals'|'settlement';revision:number;effectiveAt:string;actualsId:string;evidence:string;
 month:string|null;net:string|null;change:string|null};
type Activity={tradeId:string;instrumentId:string;quantity:string;currency:string;planId:string|null;contextId:string;asOf:string;
 statementConventions:string[];settlementConventions:string[];completedGasDays:string[];canRecord:boolean;canPost:boolean;currentRevision:number;actuals:Actuals|null;
 reconciliation:Comparison|null;reviews:Review[];history:EventRow[];nextBeforePublication:number|null;
 settlements:{month:string;revision:number;net:string;change:string;requiresReview:boolean;actualsId:string}[]};
type Outcome={operationId:string;tradeId:string;id:string;kind:'actuals'|'settlement';revision:number;changed:boolean;
 actualsId?:string;month?:string;change?:string;currency?:string;net?:string};
type Draft={edited:boolean;basis:string;provenance:Record<string,FacilityDayProvenance>;rows:Day[];opening:string;through:number;offset:number;evidence:string;preview?:Comparison};
type Tab='statement'|'monthly'|'history';
const bundled='gas_storage_all_in_statement_v1';
const states={ready:'Ready',posted:'Posted',review:'Review required',blocked:'Blocked',historical:'Prior statement'};
const message=(error:unknown)=>error instanceof Error?error.message:String(error);
function node<K extends keyof HTMLElementTagNameMap>(tag:K,style='',text?:string){
 const el=document.createElement(tag);el.className=style;if(text!==undefined)el.textContent=publicText(text);return el;
}
function identified<T extends HTMLElement>(id:string,el:T){el.id='storage-'+id;return el;}
function button(id:string,label:string,act:()=>void,style='secondary'){
 const b=identified(id,node('button',style,label));b.type='button';b.onclick=act;return b;
}
function label(text:string,control:HTMLElement){
 const box=node('label','sa-label');box.htmlFor=control.id;box.append(node('span','',text),control);return box;
}
function input(id:string,value:string,change:(value:string)=>void){
 const el=identified(id,node('input'));el.value=value;el.autocomplete='off';el.oninput=()=>change(el.value);return el;
}
function facts(pairs:[string,string][]){
 const list=node('dl','sa-facts');
 for(const [title,value] of pairs){const pair=node('div');pair.append(node('dt','',title),node('dd','',value));list.append(pair);}
 return list;
}
const price=(v:string|null)=>v??'—';
function draftFor(data:Activity):Draft{
 const previous=data.actuals?.statement;
 const rows=data.completedGasDays.map((gasDay,i)=>({...previous?.days[i]??{
  gasDay,injection:'',withdrawal:'',closing:'',injectionPrice:null,withdrawalPrice:null}}));
 const provenance:Record<string,FacilityDayProvenance>={};
 for(const row of rows)if(row.facilityAllocationPlanIds?.length)provenance[row.gasDay]={
  gasDay:row.gasDay,injection:row.injection,withdrawal:row.withdrawal,planIds:row.facilityAllocationPlanIds};
 return {edited:false,basis:previous?.convention??'',provenance,rows,opening:previous?.opening??'',through:rows.length,offset:0,evidence:''};
}
function statementFor(data:Activity,draft:Draft):Statement{
 const days=attachFacilityProvenance(draft.rows.slice(0,draft.through),draft.provenance);
 return {instrumentId:data.instrumentId,planId:data.planId!,convention:draft.basis,
  currency:data.currency,quantity:data.quantity,opening:draft.opening,days};
}

// One detail owns the edit buffer and the exact pending command, even when its tab unmounts.
export function storageActivity(api:Api,contract:Contract){
 const pending=new PendingCommand(code=>!!code&&!code.endsWith('_outcome_unknown')&&
  (code.startsWith('gas_storage_')||['numeric_format','numeric_range','request_format','access_denied','historical_read_only'].includes(code)));
 let open=false,busy=false,reviewingReceipt=false,tab:Tab='statement',data:Activity|undefined,draft:Draft|undefined;
 let selectedMonth='',postEvidence='',confirmed=false,notice='',error=false;
 let active:(()=>void)|undefined,readContext=contract.read;
 const working=contract.working?.knowledgeMode==='current'?contract.working:null;
 const unsaved=()=>!!pending.command||!!draft||!!postEvidence||confirmed;
 const announce=(text:string,failure=false)=>{notice=text;error=failure;};
 function resetReview(){selectedMonth='';postEvidence='';confirmed=false;}

 async function read(context:Context,actualsId?:string,beforePublication?:number){
  const result=await api<Activity>('gas-storage/activity',{context,tradeId:contract.tradeId,actualsId,beforePublication});
  if(result.tradeId!==contract.tradeId||result.instrumentId!==contract.instrumentId||!result.contextId||
     (context.contextId&&result.contextId!==context.contextId)||(actualsId&&result.actuals?.id!==actualsId)||
     (result.actuals&&result.actuals.statement.instrumentId!==contract.instrumentId))
   throw Error('The storage activity does not match this contract or cutoff. Refresh the Blotter.');
  return result;
 }

 async function act(task:()=>Promise<void>){
  if(busy)return;
  busy=true;announce('Working…');active?.();
  try{await task();}
  catch(e){
   const code=(e as {code?:string})?.code;
   if(code==='access_denied'||code==='gas_storage_denied'){data=undefined;draft=undefined;resetReview();}
   announce(message(e),true);
  }
  finally{busy=false;active?.();}
 }
 async function load(context:Context,id?:string){
  const result=await read(context,id);
  readContext={...context,...retainedKnowledge(result)};data=result;resetReview();announce('');
 }
 function preview(){
  if(!draft||!data||!working||!data.statementConventions.includes(draft.basis))return;
  const statement=statementFor(data,draft);
  void act(async()=>{
   const result=await api<{tradeId:string;instrumentId:string;planId:string;contextId:string;reconciliation:Comparison}>(
    'gas-storage/reconcile',{context:readContext,tradeId:contract.tradeId,statement});
   if(result.tradeId!==contract.tradeId||result.instrumentId!==contract.instrumentId||result.planId!==statement.planId||
      result.contextId!==data?.contextId)throw Error('The comparison does not match this plan. Refresh the Blotter.');
   draft!.preview=result.reconciliation;announce('Preview only. Review balances and enter the source before recording.');
  });
 }
 function send(path?:string,body?:Context,recover=false){
  if(!working||busy)return;
  if(path&&body)pending.begin('gas-storage/'+path,{context:working,tradeId:contract.tradeId,...body});
  const command=pending.command;if(!command)return;
  void act(async()=>{
   const retry=pending.sending();
   let receipt:Outcome;
   try{
    const result=recover?await api<Outcome|null>('gas-storage/activity/status',{operationId:command.operationId})
     :await api<Outcome>(command.path,{...command.body,operationId:command.operationId});
    if(!result)throw Error('No receipt found yet. Retry the original request to confirm it.');
    const settlement=command.path==='gas-storage/settle';
    if(result.operationId!==command.operationId||result.tradeId!==contract.tradeId||!result.id||
       result.kind!==(settlement?'settlement':'actuals')||settlement&&
       (result.actualsId!==command.body.actualsId||result.month!==command.body.month||result.currency!==command.body.currency))
     throw Error('The response does not match this request. Check its status.');
    receipt=result;
   }catch(e){
    pending.failed((e as {code?:string})?.code,retry);
    throw e;
   }
   // Posting advances the Blotter version. Keep this detail through its own
   // background refresh so the receipt and the next review stay together.
   reviewingReceipt=true;
   pending.clear();draft=undefined;resetReview();data=undefined;readContext=working;
   const result=!receipt.changed?'Already recorded. The current revision is unchanged.':receipt.kind==='actuals'?
    'Recorded statement · revision '+receipt.revision:
    'Posted '+receipt.month+' · revision '+receipt.revision+' · change '+receipt.change+' '+contract.currency;
   try{await load(working);announce(result);}
   catch(e){announce(result+' Reload activity to see the latest revision. '+message(e),true);}
  });
 }

 function mount(box:HTMLElement,zone:string){
  const root=identified('activity',node('section','storage-activity'));
  root.dataset.ownControls='';box.append(root);
  let disposeGrids:(()=>void)[]=[];
  function clean(){for(const release of disposeGrids)release();disposeGrids=[];}
  function grid(host:HTMLElement,id:string,headers:string[],rows:string[][],keys:string[],numeric:number[],choose:(i:number)=>void){
   const area=identified(id,node('div','sa-grid'));host.append(area);
   let layout=emptyGridLayout();
   const handle=renderDataGrid(area,'storage-'+contract.tradeId+'-'+id,'storage-'+id,headers,rows,numeric,()=>busy,
    {keys:headers.map((_,i)=>'col'+i),layout,onLayout:value=>layout=value,pageSize:14,rowKeys:keys,onRowOpen:choose});
   disposeGrids.push(()=>handle.destroy());
  }
  function balances(host:HTMLElement,result:Comparison,rows:Day[]){
   const detail=node('div');
   const ds=result.days;
   host.append(facts([['Opening variance',result.openingVariance],['Reported close · '+contract.unit,ds.at(-1)!.reportedClosing],
    ['Closing variance',ds.at(-1)!.closingVariance]]));
   grid(host,'balances',['Gas day','Injection','Withdrawal','Close','Variance','Vs plan','Exceptions'],
    ds.map(d=>[d.gasDay,d.injection,d.withdrawal,d.reportedClosing,d.closingVariance,d.planVariance,d.exceptions.map(statementExceptionLabel).join(', ')||'—']),
    ds.map(d=>d.gasDay),[1,2,3,4,5],i=>{
     const d=ds[i],r=rows[i];
     detail.replaceChildren(node('h4','',d.gasDay+' · '+contract.unit),facts([['Opening',d.opening],['Calculated close',d.calculatedClosing],
      ['Injection fuel',d.injectionFuel],['Withdrawal fuel',d.withdrawalFuel],['Injection price',price(r.injectionPrice)],
      ['Withdrawal price',price(r.withdrawalPrice)]]));
    });
   host.append(detail);
  }
  function editor(host:HTMLElement,a:Activity,d:Draft){
   const fields=node('div','sa-fields'),actions=node('div','sa-actions');
   const comparison=identified('comparison',node('div','sa-stack'));
   const record=button('record','Record actuals',()=>{
    if(d.preview&&d.evidence.trim())send('actuals',{expectedRevision:a.currentRevision,evidence:d.evidence.trim(),statement:statementFor(a,d)});
   },'');
   function sync(){record.disabled=busy||!d.preview||!d.evidence.trim();}
   function invalidate(){
    if(d.preview){d.preview=undefined;clean();comparison.replaceChildren();notice='';root.querySelector('#storage-message')?.replaceChildren();}
    sync();
   }
   const basis=identified('basis',node('select'));
   const prompt=new Option('Choose a statement basis…','');prompt.disabled=true;basis.add(prompt);
   for(const code of a.statementConventions)if(Object.hasOwn(statementConventionNames,code))
    basis.add(new Option(statementConventionLabel(code),code));
   basis.value=d.basis;basis.disabled=!!a.actuals;
   basis.oninput=()=>{
    if(a.actuals||!basis.value||basis.value===d.basis)return;
    if(d.rows.some(row=>row.injectionPrice!==null||row.withdrawalPrice!==null)){
     basis.value=d.basis;announce('Clear the commodity prices before changing basis.',true);draw();return;
    }
    d.basis=basis.value;invalidate();draw();
   };
   fields.append(label('Statement basis',basis));host.append(fields);
   if(!d.basis||!basis.value){
    const previewButton=button('preview','Preview balances',preview);previewButton.disabled=true;
    host.append(previewButton,button('cancel','Discard edits',()=>{draft=undefined;announce('');draw();}));return;
   }
   const includePrices=d.basis===bundled;
   const opening=input('opening',d.opening,v=>{d.opening=v;d.edited=true;facility.disabled=true;invalidate();});
   const end=identified('through',node('select'));
   const minimum=a.actuals?.statement.days.length??1;
   d.rows.forEach((row,i)=>{if(i+1>=minimum)end.add(new Option(row.gasDay,String(i+1)));});
   end.value=String(d.through);end.onchange=()=>{d.through=Number(end.value);d.offset=0;invalidate();draw();};
   fields.append(label('Opening · '+contract.unit,opening),label('Report through',end));
   const evidence=input('actual-evidence',d.evidence,v=>{d.evidence=v;sync();});evidence.maxLength=1024;
   fields.append(label('Source or correction reason',evidence));
   host.append(node('p','field-help','Enter both flows, including zeros. '+(includePrices?
    'Leave idle or unknown prices blank. Paste five tab-separated columns into Injection.':
    'Paste injection, withdrawal and reported close into Injection. Service fees exclude commodity cash.')));
   const facility=button('load-facility','Load facility allocations',()=>void act(async()=>{
    const result=await api<FacilityDraft>('gas-storage/facility-allocations/trade',{context:readContext,tradeId:a.tradeId});
    const source=result.statementDraft;
    if(result.tradeId!==a.tradeId||result.instrumentId!==a.instrumentId||result.asOf!==a.asOf)
     throw Error('The facility draft does not match the selected contract and close.');
    if(!source)throw Error(result.draftRefusal||'No allocated activity is available.');
    if(source.hasReconciliationRequired)throw Error('Reconcile the revised facility activity before using these allocations.');
    if(source.quantity!==a.quantity||source.days.length<minimum||source.days.length>d.rows.length||
     source.days.some((r,i)=>r.gasDay!==d.rows[i].gasDay||r.hasReconciliationRequired))
     throw Error('The facility rows do not cover the required gas days and units.');
    d.opening=source.opening;d.through=source.days.length;d.offset=0;
    d.provenance=facilityProvenance(source.days);
    source.days.forEach((r,i)=>{
     const row=d.rows[i],unchanged=row.injection===r.injection&&row.withdrawal===r.withdrawal;
     d.rows[i]={gasDay:r.gasDay,injection:r.injection,withdrawal:r.withdrawal,closing:r.closing??'',
      injectionPrice:unchanged?row.injectionPrice:null,withdrawalPrice:unchanged?row.withdrawalPrice:null};
    });
    d.preview=undefined;announce('Loaded facility flows. Verify reported closes and supply any required prices.');
   }));
   facility.disabled=d.edited;
   host.append(facility);
   const scroll=node('div','sa-scroll'),table=node('table','sa-entry'),head=table.createTHead().insertRow();
   const columns=['Injection','Withdrawal','Reported close'];
   if(includePrices)columns.push('Injection price','Withdrawal price');
   for(const title of ['Gas day',...columns])head.append(node('th','',title));
   const body=table.createTBody(),pageSize=7;
   for(let i=d.offset;i<Math.min(d.through,d.offset+pageSize);i++){
    const day=d.rows[i],tr=body.insertRow();tr.append(node('th','',day.gasDay));
    const keys=['injection','withdrawal','closing','injectionPrice','withdrawalPrice'] as const;
    keys.slice(0,columns.length).forEach((key,n)=>{
     const field=input(['in','out','close','buy','sell'][n]+'-'+i,day[key]??'',v=>{
      if(key==='injectionPrice'||key==='withdrawalPrice')day[key]=v.trim()||null;else day[key]=v.trim();
      d.edited=true;facility.disabled=true;invalidate();
     });
     field.setAttribute('aria-label',day.gasDay+' '+columns[n]);field.inputMode='decimal';
     if(n===0)field.onpaste=e=>{
      const raw=e.clipboardData?.getData('text/plain');if(!raw||!/[,\t]/.test(raw))return;
      e.preventDefault();
      const dated=/^(gas|date|\d{4}-\d{2}-\d{2}[,\t])/i.test(raw.trim());
      const lines=raw.replace(/\r/g,'').replace(/\n$/,'').split('\n');
      if(!dated&&(i+lines.length>d.through||lines.some(line=>line.split('\t').length!==columns.length))){
       announce('Paste '+columns.length+' columns per row within the selected reporting period.',true);draw();return;
      }
      const parsed=parseStorageStatementPaste(dated?raw:lines.map((row,j)=>d.rows[i+j].gasDay+'\t'+row).join('\n'),d.basis);
      if(!parsed.ok){announce(parsed.error,true);draw();return;}
      const values=parsed.days;
      if(i+values.length>d.through||values.some((row,j)=>row.gasDay!==d.rows[i+j].gasDay)){
       announce('The pasted gas days must match the selected reporting period in order.',true);draw();return;
      }
      values.forEach((row,j)=>d.rows[i+j]=row);
      d.edited=true;
      invalidate();announce('Pasted '+values.length+' days. Review the rows before previewing.');draw();
     };
     tr.insertCell().append(field);
    });
   }
   scroll.append(table);host.append(scroll);
   if(d.through>pageSize){
    const pages=node('div','sa-actions');
    const back=button('previous-days','Previous days',()=>{d.offset-=pageSize;draw();});
    const next=button('next-days','Next days',()=>{d.offset+=pageSize;draw();});
    back.disabled=!d.offset;next.disabled=d.offset+pageSize>=d.through;
    pages.append(back,node('span','field-help',d.rows[d.offset].gasDay+' to '+d.rows[Math.min(d.offset+pageSize,d.through)-1].gasDay),next);
    host.append(pages);
   }
   actions.append(button('preview','Preview balances',preview,''),button('cancel','Discard edits',()=>{draft=undefined;announce('');draw();}));
   host.append(actions,comparison);
   if(d.preview){
    comparison.append(node('h4','','Statement preview · '+contract.unit));
    balances(comparison,d.preview,d.rows);
    const months=d.preview.payments;
    grid(comparison,'preview-months',['Delivery month','Coverage','Commodity','Charges','Net · '+contract.currency],
     months.map(p=>[p.from,p.complete?'Complete':'Partial',price(p.commodity),p.charges,price(p.net)]),months.map(p=>p.from),[2,3,4],
     i=>{terms.replaceChildren(paymentTerms(months[i]));});
    const terms=node('div');sync();comparison.append(terms,record);
   }
  }
  function paymentTerms(p:Payment){
   return facts([['Payment date',displayPaymentDate(p.paymentAt)],['Commodity',price(p.commodity)],['Capacity',p.capacity],
    ['Injection charge',p.injectionCharge],['Withdrawal charge',p.withdrawalCharge],['Total charges',p.charges]]);
  }
  function monthly(host:HTMLElement,a:Activity){
   if(!a.reconciliation||!a.actuals){host.append(node('p','field-help','Record a statement to review monthly obligations.'));return;}
   const statement=a.actuals.statement;
   const convention=settlementConventionForStatement(statement.convention);
   if(!convention||!a.settlementConventions.includes(convention)){
    host.append(node('p','sa-error','This statement has no supported settlement basis.'));return;
   }
   host.append(node('p','field-help',settlementConventionLabel(convention)));
   const months=a.reconciliation.payments,detail=identified('review',node('div','sa-stack'));
   function show(p:Payment){
    const review=a.reviews.find(r=>r.month===p.from)!;
    const posted=a.settlements.find(s=>s.month===p.from);
    const net=identified('net',node('strong','sa-net',price(p.net)+' '+contract.currency));
    detail.replaceChildren(node('h4','',p.from+' · '+states[review.state]),net,paymentTerms(p));
    if(posted)detail.append(facts([['Posting revision',String(posted.revision)],['Net in force',posted.net],['Last adjustment',posted.change]]));
    if(review.reason)detail.append(node('p','sa-error',review.reason));
    if(!working||!a.canPost||!['ready','review'].includes(review.state)||p.net===null)return;
    const post=button('post',review.state==='review'?'Post revision':'Post month',()=>{
     if(!confirmed||!postEvidence.trim()||busy)return;
     const reviewBody=buildSettlementReviewPayload({actualsId:a.actuals!.id,statementConvention:statement.convention,
      month:p.from,currency:a.currency,expectedNet:p.net!,evidence:postEvidence});
     if(!reviewBody.ok){announce(reviewBody.error,true);draw();return;}
     send('settle',{...reviewBody.payload,expectedRevision:review.expectedRevision});
    },'');
    function sync(){
     post.disabled=busy||!confirmed||!postEvidence.trim();
     for(const control of root.querySelectorAll<HTMLButtonElement>('.sa-nav button'))control.disabled=busy||unsaved();
    }
    const source=input('post-evidence',postEvidence,v=>{postEvidence=v;sync();});source.maxLength=1024;
    const check=identified('confirm',node('input'));check.type='checkbox';check.checked=confirmed;
    check.onchange=()=>{confirmed=check.checked;sync();};
    const consent=node('label','sa-consent');consent.append(check,node('span','','I reviewed '+p.net+' '+contract.currency+
     ' for '+p.from+' against statement '+a.actuals!.revision+'.'));
    const actions=node('div','sa-actions');
    actions.append(post,button('cancel-post','Cancel review',()=>{resetReview();draw();}));
    detail.append(label('Settlement evidence',source),consent,actions);sync();
   }
   host.append(node('p','field-help','Select a delivery month. Positive is receivable, negative is payable. Amounts are in '+contract.currency+'.'));
   grid(host,'months',['Delivery month','Status','Commodity','Charges','Statement net','In force'],
    months.map(p=>{const r=a.reviews.find(x=>x.month===p.from)!;return [p.from,states[r.state],price(p.commodity),p.charges,price(p.net),price(r.previousNet)];}),
    months.map(p=>p.from),[2,3,4,5],i=>{
     if(unsaved())return false;
     selectedMonth=months[i].from;show(months[i]);
    });
   host.append(detail);
   const selected=months.find(m=>m.from===selectedMonth);if(selected)show(selected);
   if(working&&!a.canPost)host.append(node('p','field-help','Your account can inspect obligations. Posting requires settlement permission.'));
  }
  function history(host:HTMLElement,a:Activity){
   if(!a.history.length){host.append(node('p','field-help','No recorded activity at this cutoff.'));return;}
   const detail=node('div','sa-stack');
   grid(host,'events',['Effective','Record','Revision','Month','Net','Change','Evidence'],a.history.map(e=>[
    displayInstant(e.effectiveAt,zone),activityEventKindNames[e.kind],String(e.revision),e.month??'—',price(e.net),price(e.change),e.evidence]),
    a.history.map(e=>e.id),[2,4,5],i=>{
     const e=a.history[i];
     detail.replaceChildren(node('p','',e.evidence),button('inspect','View source statement',()=>void act(async()=>{
      await load(readContext,e.actualsId);tab='statement';
     })));
    });
   host.append(detail);
   if(a.nextBeforePublication!==null)host.append(button('older','Load older activity',()=>void act(async()=>{
    const next=await read(readContext,a.actuals?.id,a.nextBeforePublication!);
    data={...a,history:[...a.history,...next.history],nextBeforePublication:next.nextBeforePublication};announce('');
   })));
  }
  function draw(){
   clean();root.replaceChildren();
   const top=node('div','sa-head');
   top.append(node('h3','option-section-title','Actuals & settlement'));
   root.append(top);
   if(!open){
    top.append(button('activity-open','Open activity',()=>{open=true;void act(()=>load(readContext));}));
    root.append(node('p','field-help','Check reported inventory, monthly obligations and corrections.'));
    return;
   }
   const status=identified('message',node('p',error?'sa-error':'sa-notice',notice));
   status.setAttribute('role',error?'alert':'status');
   root.append(status);
   if(pending.command){
    if(!busy){
     root.append(node('p','field-help','The outcome is uncertain. Check the receipt or resend the same request.'));
     const actions=node('div','sa-actions');
     actions.append(button('check-status','Check receipt',()=>send(undefined,undefined,true)),
      button('retry','Retry original request',()=>send()));
     root.append(actions);
    }
    return;
   }
   const close=button('activity-close','Close activity',()=>{
    if(busy||unsaved())return;
    reviewingReceipt=false;open=false;tab='statement';data=undefined;resetReview();announce('');draw();
   });
   close.disabled=busy||unsaved();
   const a=data;
   if(!a){
    if(!busy)top.append(close);
    if(!busy)root.append(button('reload','Reload activity',()=>void act(()=>load(readContext))));
    return;
   }
   const old=a.actuals&&a.actuals.revision!==a.currentRevision;
   top.append(node('span','sa-tag',old?'Prior statement':!working?'Read only':a.actuals?'Statement '+a.actuals.revision:'No statement'));
   const meta=node('p','field-help','As of '+displayInstant(a.asOf,zone)+' · '+contract.unit+' · '+contract.currency);
   const bar=node('div','sa-actions sa-nav');
   for(const [key,title] of [['statement','Statement'],['monthly','Settlement'],['history','History']] as const){
    const b=button(key,title,()=>{if(tab===key||unsaved())return;tab=key;resetReview();announce('');draw();});
    b.setAttribute('aria-pressed',String(key===tab));b.disabled=unsaved();bar.append(b);
   }
   const reload=button('refresh',old?'Back to current statement':'Refresh',()=>{
    if(!unsaved())void act(()=>load(old?readContext:working??readContext));
   });
   reload.disabled=unsaved();bar.append(reload,close);
   if(reviewingReceipt)meta.append(' · Close activity to resume automatic Blotter updates.');
   const panel=node('div','sa-stack');
   root.append(meta,bar,panel);
   if(tab==='history')history(panel,a);
   else if(tab==='monthly')monthly(panel,a);
   else if(draft)editor(panel,a,draft);
   else{
    const canEdit=working&&a.canRecord&&!old&&a.planId&&a.completedGasDays.length>0;
    if(canEdit)panel.append(button('edit',a.actuals?'Correct or extend statement':'Enter actuals',()=>{
     draft=draftFor(a);announce('');draw();
    },''));
    if(!a.planId)panel.append(node('p','field-help','A booked plan is required to report gas days.'));
    else if(!a.completedGasDays.length)panel.append(node('p','field-help','No gas day has completed at the selected close.'));
    else if(!working||!a.canRecord)panel.append(node('p','field-help','Statement entry requires working data and recording permission.'));
    if(a.actuals&&a.reconciliation){
     panel.append(node('h4','','Statement '+a.actuals.revision+' · '+a.actuals.evidence));
     panel.append(node('p','field-help',statementConventionLabel(a.actuals.statement.convention)));
     balances(panel,a.reconciliation,a.actuals.statement.days);
     const sources=a.actuals.facilitySources;
     if(sources?.length){
      const detail=node('div');
      grid(panel,'facility-sources',['Gas day','Direction','Quantity','Allocation revision','Status'],
       sources.map(s=>[s.gasDay,s.direction,s.quantity,String(s.planRevision),s.reconciliationRequired?'Reconcile':'Current']),
       sources.map((_,i)=>String(i)),[2,3],i=>{const s=sources[i];detail.textContent=s.gasDay+' · '+s.direction+' · '+s.quantity+' '+contract.unit;});
      panel.append(detail);
     }
    }
   }
   if(busy)root.querySelectorAll('button,input,select').forEach(el=>el.setAttribute('disabled',''));
  }
  active=draw;draw();
  return ()=>{clean();if(active===draw)active=undefined;root.remove();};
 }
 return {mount,unsaved,blocked:()=>busy||unsaved()||(reviewingReceipt&&!!active)};
}
