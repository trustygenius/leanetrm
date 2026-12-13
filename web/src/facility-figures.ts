import {plotNumber} from './plot-number.js';
// Pixel geometry for the facility quantity figures: stacked columns over gas days and a single share bar for one facility day.
// Every value is an exact backend string. It is read as a number only to place pixels; nothing here totals, nets or judges a
// quantity, and a value that is not an exact non-negative decimal or rational is refused rather than drawn as a guess.
export type Segment={key:string;value:string};
export type Column={label:string;stack:Segment[];marks:Segment[]};
export type PlacedColumn={label:string;x:number;width:number;centre:number;stack:(Segment&{y:number;height:number})[];marks:(Segment&{y:number})[]};

const hundredths=(n:number)=>Math.round(n*100)/100;
function amount(value:string){
 const n=plotNumber(value);
 if(n<0)throw Error('A facility quantity figure needs non-negative quantities.');
 return n;
}
// A segment's top is where the next one starts; the scale reaches the tallest column top or mark, so neither leaves the box.
function extent(stacks:Segment[][],marks:Segment[]){
 const tops=stacks.map(stack=>stack.reduce((top,s)=>top+amount(s.value),0));
 return Math.max(0,...tops,...marks.map(m=>amount(m.value)));
}

/** Columns left to right in a width x height box, each stack drawn up from the baseline, with its marks on the same scale. */
export function columnGeometry(columns:Column[],box:{width:number;height:number}):{columns:PlacedColumn[];max:number}{
 const max=extent(columns.map(c=>c.stack),columns.flatMap(c=>c.marks)),step=columns.length?box.width/columns.length:0;
 const width=hundredths(Math.max(Math.min(step*0.7,36),1)),y=(n:number)=>hundredths(max===0?box.height:box.height-n/max*box.height);
 return {max,columns:columns.map((c,i)=>{
  const centre=hundredths(step*i+step/2);let base=0;
  const stack=c.stack.map(s=>{const top=base+amount(s.value),placed={...s,y:y(top),height:hundredths(y(base)-y(top))};base=top;return placed;});
  return {label:c.label,x:hundredths(centre-width/2),width,centre,stack,marks:c.marks.map(m=>({...m,y:y(amount(m.value))}))};
 })};
}

/** Segments laid end to end along a track of `width`, with marks (a reported quantity, a limit) placed on the same scale. */
export function shareGeometry(segments:Segment[],marks:Segment[],width:number){
 const max=extent([segments],marks),x=(n:number)=>hundredths(max===0?0:n/max*width);let base=0;
 return {max,segments:segments.map(s=>{const end=base+amount(s.value),placed={...s,x:x(base),width:hundredths(x(end)-x(base))};base=end;return placed;}),
  marks:marks.map(m=>({...m,x:x(amount(m.value))}))};
}

export type MeterDay={day:string;measured:string;allocated:string|null;unallocated:string|null};
/**
 * A meter day as the backend states it: allocated and unallocated stacked to the reported quantity, or, when the allocation
 * exceeds a corrected report, the reported part and the backend's over-allocation above it. An unallocated day is drawn whole.
 */
export function meterColumns(days:MeterDay[]):Column[]{
 return days.map(d=>({label:d.day,marks:[{key:'reported',value:d.measured}],
  stack:d.allocated===null||d.unallocated===null?[{key:'awaiting',value:d.measured}]:
   d.unallocated.startsWith('-')?[{key:'allocated',value:d.measured},{key:'over',value:d.unallocated.slice(1)}]:
   [{key:'allocated',value:d.allocated},{key:'unallocated',value:d.unallocated}]}));
}
