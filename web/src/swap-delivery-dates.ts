import {createAvailableDatePicker} from './available-date-picker.js';

type Suffix='from'|'to';
/**
 * The delivery start and end of a swap's floating sides, chosen in calendars over the periods the backend qualified. Each hidden
 * input holds what is submitted and its calendar shows it. Both are written here in one step, so what is shown never waits for the
 * observation terms to be checked again: that check can fail, or be skipped while the page is busy.
 */
export function setupSwapDeliveryDates(options:{sides:readonly string[];input:(side:string,suffix:Suffix)=>HTMLInputElement;label:(side:string,suffix:Suffix)=>string;
 choices:(side:string)=>{starts:string[];ends:string[]};ready:(side:string)=>boolean;busy:(side:string)=>boolean;booked:()=>boolean;readOnly:()=>boolean;edited:()=>void}){
 const pickers=options.sides.flatMap(side=>(['from','to'] as const).map(suffix=>{
  const input=options.input(side,suffix),host=document.createElement('div');input.hidden=true;input.required=false;input.after(host);
  const picker=createAvailableDatePicker(host,{id:input.id+'-calendar',label:options.label(side,suffix),busy:()=>options.busy(side),onChange:date=>{input.value=date;input.dispatchEvent(new Event('input',{bubbles:true}));input.dispatchEvent(new Event('change',{bubbles:true}));options.edited();}});
  const retained=document.createElement('p');retained.className='field-help';retained.hidden=true;host.append(retained);return{side,suffix,input,picker,retained};
 }));
 /**
  * Draws every calendar from its input and the dates now offered. With `clear`, a new swap whose terms are complete first loses the
  * dates the backend does not offer, on `source` alone when one is named; the result says whether any was lost. A booked trade keeps
  * its dates, and one outside the offered dates is named as entered but unverified.
  */
 function sync(clear=false,source?:string){let changed=false;
  for(const {side,suffix,input,picker,retained} of pickers){const choices=options.choices(side)[suffix==='from'?'starts':'ends'];
   if(clear&&!options.booked()&&options.ready(side)&&(!source||side===source)&&input.value&&!choices.includes(input.value)){input.value='';changed=true;}
   const unavailable=!!input.value&&!choices.includes(input.value);retained.hidden=!unavailable;retained.textContent=unavailable?`Entered date: ${input.value} · select compatible observation terms to verify availability.`:'';
   picker.set(options.readOnly()&&unavailable?[...choices,input.value]:choices,input.value);}
  return changed;
 }
 /**
  * A side's start changed. A new swap's end that the backend does not pair with the new start is dropped before the observation
  * terms are checked again, so the two are never sent as one period. A booked trade keeps its end, which is drawn as unverified.
  */
 function startChanged(side:string){
  const to=options.input(side,'to');
  if(!options.booked()&&options.ready(side)&&to.value&&!options.choices(side).ends.includes(to.value))to.value='';
  sync();
 }
 return{sync,startChanged};
}
