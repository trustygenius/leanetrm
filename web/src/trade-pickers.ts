import {stageChoices,revisionChoices,tradeFields,type TradeFilters} from './blotter-layout.js';
import {instrumentName} from './desk-model.js';
import {setupMultiSelect,type BookScope} from './scope-picker.js';

type Choice={code:string;name:string};
export type TradeChoices={indexes:Choice[];instrumentTypes:string[];commodities:Choice[]};
const labels={indexes:'Indexes',instrumentTypes:'Instrument types',commodities:'Commodities'};

export function setupTradePickers(o:{busy:()=>boolean;scope:()=>BookScope;read:(scope:BookScope,signal:AbortSignal)=>Promise<TradeChoices>;denied:()=>void}){
 const fixed=([['stages','Lifecycle stages',stageChoices],['revisions','Revisions',revisionChoices]] as const).map(([key,label,items])=>{
  const select=document.getElementById('blotter-'+key) as HTMLSelectElement;
  select.replaceChildren(...Object.entries(items).map(([code,name])=>new Option(name,code)));
  const picker=setupMultiSelect(select,{label,all:()=>'All '+label.toLowerCase(),busy:o.busy});
  return {key,select,picker};
 });
 const fields=tradeFields.map(key=>{
  const select=document.getElementById('blotter-'+key) as HTMLSelectElement;
  const picker=setupMultiSelect(select,{label:labels[key],all:()=>'All '+labels[key].toLowerCase(),busy:o.busy,open:()=>void load(),pageSize:60});
  return {key,select,picker};
 });
 let context='',bookScope='',choices:TradeChoices|undefined,pending:AbortController|undefined;
 function value(){
  const filters:TradeFilters={indexes:[],instrumentTypes:[],commodities:[]};
  for(const {key,select} of fields)filters[key]=Array.from(select.selectedOptions,option=>option.value);
  for(const {key,select} of fixed)if(select.selectedOptions.length)filters[key]=Array.from(select.selectedOptions,option=>option.value);
  return Object.values(filters).some(codes=>codes.length)?filters:undefined;
 }
 function draw(filters?:TradeFilters,message=''){
  for(const {key,select,picker} of fixed){
   for(const option of select.options)option.selected=filters?.[key]?.includes(option.value)??false;
   picker.sync();
  }
  for(const {key,select,picker} of fields){
   const selected=new Set(filters?.[key]);
   const items=key==='instrumentTypes'?choices?.instrumentTypes.map(code=>({code,name:instrumentName(code)})):choices?.[key];
   const listed=new Map((items??[]).map(({code,name})=>[code,key==='indexes'&&name!==code?name+' · '+code:name]));
   const options=[...listed].map(([code,name])=>new Option(name,code,false,selected.has(code)));
   // Keep a saved selection even when it no longer matches a readable trade.
   for(const code of selected)if(!listed.has(code)){
    const option=new Option(code,code,false,true);option.disabled=!!choices;options.push(option);
   }
   select.replaceChildren(...options);picker.message(message||(choices&&!items?.length?'No traded '+labels[key].toLowerCase()+' in this selection':''));picker.sync();
  }
 }
 function invalidate(){
  pending?.abort();pending=undefined;choices=undefined;bookScope=JSON.stringify(o.scope());
  for(const {picker} of fields)picker.element.open=false;
 }
 async function load(){
  if(choices||pending||!context)return;
  const request=pending=new AbortController();
  draw(value(),'Loading trade choices…');
  try{
   const found=await o.read(o.scope(),request.signal);
   if(request.signal.aborted)return;
   choices=found;draw(value());
  }catch(error){
   if(request.signal.aborted)return;
   choices=undefined;
   if((error as {code?:string}).code==='access_denied'){o.denied();return;}
   draw(value(),'Could not load choices. Reopen to retry.');
  }finally{if(pending===request)pending=undefined;}
 }
 function forgetChoices(){const current=value();invalidate();draw(current);}
 for(const key of ['books','portfolios'])document.getElementById('blotter-'+key)!.addEventListener('change',forgetChoices);
 return {value,forgetChoices,sync:()=>[...fixed,...fields].forEach(({picker})=>picker.sync()),
  set(filters?:TradeFilters,contextId=''){
   if(context!==contextId||bookScope!==JSON.stringify(o.scope())){invalidate();context=contextId;}
   draw(filters);
  },
  clear(){invalidate();context='';for(const {picker} of fixed)picker.element.open=false;draw();}
 };
}
