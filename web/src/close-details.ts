import {displayDate,displayExactInstant,displayInstant,displayName,publicText} from './market-view.js';
import type {MarketNavigation} from './market-navigation.js';

type Recording={id:string;name:string;recordedAt:string;recordedBy:string|null};
type Request={session:string;businessDate:string};
type History=Request&{inForce:Recording|null;revision:number|null;replaced:Recording[]};
type Read=(request:Request,signal:AbortSignal)=>Promise<History>;

// Navigation owns the applied cutoff. A historical frame has a new snapshot ID but
// its origin still identifies the precise recorded close the history must describe.
export function setupCloseDetails(read:Read){
 const summary=document.getElementById('close-revision')!;
 const detail=document.getElementById('close-recording')!;
 const earlier=document.getElementById('close-history') as HTMLDetailsElement;
 const list=document.getElementById('close-history-list')!;
 let active:{owner:MarketNavigation;id:string;session:string;controller:AbortController;zone:string;history?:History}|undefined;

 function show(label:string,description:string,warning=false){
  summary.textContent=label;summary.hidden=!label;summary.classList.toggle('unavailable',warning);
  detail.textContent=description;detail.hidden=!description;
 }
 function clear(){
  if(!active)return;
  active.controller.abort();active=undefined;
  show('','');earlier.hidden=true;earlier.open=false;list.replaceChildren();
 }
 function render(history:History,zone:string,historical:boolean){
  const {inForce,revision,replaced}=history;
  if(!inForce)return;
  const rows=replaced.map(record=>{
   const row=document.createElement('li');
   row.textContent=displayName(record.name)+' · '+displayExactInstant(record.recordedAt,zone)+
    (!historical&&record.recordedBy?' · '+publicText(record.recordedBy):'');
   return row;
  });
  show('Revision '+revision+' · Recorded '+displayInstant(inForce.recordedAt,zone),
   displayName(inForce.name)+' · Recorded '+displayExactInstant(inForce.recordedAt,zone)+
   '. For unvalued positions, check the Blotter row for missing prices, pending settlement or incomplete setup.');
  list.replaceChildren(...rows);earlier.hidden=!rows.length;
 }
 async function load(request:Request,origin:string,reading:NonNullable<typeof active>){
  try{
   const result=await read(request,reading.controller.signal);
   if(active!==reading)return;
   if(result.session!==request.session||result.businessDate!==request.businessDate||
    result.inForce?.id!==origin||!Number.isSafeInteger(result.revision)||!result.revision||result.revision<1){
    show('Close details unavailable','Refresh to check the selected close again.',true);return;
   }
   render(result,reading.zone,!!reading.owner.context);reading.history=result;
  }catch{
   if(active===reading)show('Close details unavailable','Refresh to check the selected close again.',true);
  }
 }
 function sync(owner:MarketNavigation|undefined,id:string,session:string|null,zone:string,busy=false){
  if(active&&active.owner===owner&&active.id===id&&active.session===session){
   if(active.zone!==zone){active.zone=zone;if(active.history)render(active.history,zone,!!owner?.context);}
   return;
  }
  clear();
  // Wait for navigation to settle before reading a newly chosen close.
  if(!owner||!session||owner.live||busy)return;
  active={owner,id,session,zone,controller:new AbortController()};
  const frame=owner.frames.find(f=>f.id===id);
  if(!frame&&owner.context&&!id){
   const day=owner.context.effectiveOn;
   if(owner.frames.some(f=>f.close?.session===session&&f.businessDate===day))
    show('Choose a close for valuations','Select a market close for '+displayDate(day)+' to see prices.');
   else if(owner.frameCatalog?.hasMoreDurableCloses)
    show('No match in recent closes','Valuations are unavailable without a selected close. Check the market date and knowledge cutoff.',true);
   else show('No close available at this cutoff','Valuations are unavailable for '+displayDate(day)+
    '. Try a different market date or change As known on. Booked positions use the same knowledge cutoff.',true);
   return;
  }
  if(!frame?.close||frame.close.session!==session||!frame.originCloseId)return;
  show('Checking close details…','');
  void load({session,businessDate:frame.businessDate},frame.originCloseId,active);
 }
 return {sync,clear};
}
