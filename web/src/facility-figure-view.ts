// The facility quantity figures as SVG, drawn from facility-figures.ts geometry. Every label and tooltip repeats the exact
// backend string; segments are told apart by fill and outline as well as colour, and each figure names itself for assistive
// technology. A figure that cannot be placed explains why in place of a picture.
import {columnGeometry,meterColumns,shareGeometry,type Column,type MeterDay,type Segment} from './facility-figures.js';
import {svgNode,svgTooltip} from './mini-chart-view.js';

const W=640,H=228,left=56,right=16,top=26,bottom=H-36;
const short=(value:number)=>Math.abs(value)>=1e6?`${+(value/1e6).toFixed(2)}M`:Math.abs(value)>=1e4?`${+(value/1e3).toFixed(1)}k`:`${+value.toFixed(2)}`;
const text=(x:number,y:number,content:string,anchor='start')=>{const n=svgNode('text',{x,y,'text-anchor':anchor,class:'facility-figure-label'});n.textContent=content;return n;};
function legend(names:[string,string][],keys:string[]){
 const list=document.createElement('ul');list.className='facility-figure-legend';
 for(const [key,name] of names.filter(([key])=>keys.includes(key))){
  const item=document.createElement('li'),swatch=document.createElement('i');swatch.dataset.segment=key;item.append(swatch,name);list.append(item);
 }
 return list;
}
function unavailable(host:HTMLElement,reason:string){const note=document.createElement('p');note.className='field-help';note.textContent=reason;host.replaceChildren(note);}

/**
 * Stacked columns by gas day with their marks, a hover title per day (`tips`, exact backend figures) and a legend of the
 * segment kinds drawn. `names` gives each segment key its legend name.
 */
export function drawColumns(host:HTMLElement,columns:Column[],o:{title:string;unit:string;names:[string,string][];tips:string[]}){
 let placed;
 try{placed=columnGeometry(columns,{width:W-left-right,height:bottom-top});}
 catch{return unavailable(host,`${o.title} · the chart is unavailable because a quantity is not an exact non-negative figure. The values remain in the table.`);}
 const svg=svgNode('svg',{viewBox:`0 0 ${W} ${H}`,role:'img','aria-label':`${o.title}, in ${o.unit}`,class:'facility-figure'}),slot=(W-left-right)/Math.max(columns.length,1);
 for(const tick of [0,placed.max/2,placed.max]){
  const y=top+(placed.max===0?bottom-top:(bottom-top)-tick/placed.max*(bottom-top));
  svg.append(svgNode('line',{x1:left,x2:W-right,y1:y,y2:y,class:'facility-figure-grid'}),text(left-6,y+4,short(tick),'end'));
 }
 svg.append(text(4,12,o.unit));
 placed.columns.forEach((column,i)=>{
  const group=svgNode('g',{class:'facility-figure-column'});
  // An over-allocation is drawn at least 3px tall so a small one stays visible; its exact size is in the title and table.
  for(const s of column.stack){const height=s.key==='over'&&s.height>0?Math.max(s.height,3):s.height;
   group.append(svgNode('rect',{x:left+column.x,y:top+s.y+s.height-height,width:column.width,height,'data-segment':s.key}));}
  for(const m of column.marks)group.append(svgNode('line',{x1:left+column.x-3,x2:left+column.x+column.width+3,y1:top+m.y,y2:top+m.y,'data-segment':m.key}));
  group.append(svgNode('rect',{x:left+column.centre-slot/2,y:top,width:slot,height:bottom-top,class:'facility-figure-target'}));
  svg.append(svgTooltip(group,o.tips[i]));
 });
 const labelled=columns.length<=3?columns.map((_,i)=>i):[0,Math.floor(columns.length/2),columns.length-1];
 for(const i of labelled)svg.append(text(left+placed.columns[i].centre,H-14,columns[i].label,'middle'));
 host.replaceChildren(svg,legend(o.names,[...new Set(placed.columns.flatMap(c=>[...c.stack,...c.marks].map(s=>s.key)))]));
}

const meterNames:[string,string][]=[['allocated','Allocated'],['unallocated','Unallocated'],['over','Allocated above the report'],['awaiting','Awaiting allocation'],['reported','Reported']];
export type MeterSeries=MeterDay&{unit:string;sourceNote:string};
/** Reported, allocated and unallocated quantity by gas day for one point and unit, as the facility report states them. */
export function drawMeterDays(host:HTMLElement,days:MeterSeries[],title:string){
 const unit=days[0]?.unit??'';
 drawColumns(host,meterColumns(days),{title,unit,names:meterNames,tips:days.map(d=>[d.day,`Reported ${d.measured} ${unit}`,d.allocated===null?'Awaiting allocation':`Allocated ${d.allocated} ${unit}`,
  d.unallocated===null?'':`Unallocated ${d.unallocated} ${unit}`,d.sourceNote].filter(Boolean).join('\n'))});
}

export type ShareSegment=Segment&{label:string};
/**
 * One facility day as a bar: each allocation target's quantity end to end, then the backend's unallocated quantity, with the
 * reported quantity and any operating limit marked on the same scale. The list beside it repeats every figure exactly.
 */
export function drawShareBar(host:HTMLElement,segments:ShareSegment[],marks:ShareSegment[],unit:string,title:string){
 const width=W-right*2;let placed;
 try{placed=shareGeometry(segments,marks,width);}
 catch{return unavailable(host,`${title} · the bar is unavailable because a quantity is not an exact non-negative figure. The values remain listed below.`);}
 const svg=svgNode('svg',{viewBox:`0 0 ${W} 58`,role:'img','aria-label':`${title}, in ${unit}`,class:'facility-figure facility-share'});
 svg.append(svgNode('rect',{x:right,y:18,width,height:22,class:'facility-share-track'}));
 placed.segments.forEach((s,i)=>svg.append(svgTooltip(svgNode('rect',{x:right+s.x,y:18,width:Math.max(s.width,0),height:22,'data-segment':s.key}),`${segments[i].label} · ${s.value} ${unit}`)));
 placed.marks.forEach((m,i)=>{
  svg.append(svgTooltip(svgNode('line',{x1:right+m.x,x2:right+m.x,y1:10,y2:48,'data-segment':m.key}),`${marks[i].label} · ${m.value} ${unit}`));
 });
 const list=document.createElement('ul');list.className='facility-share-list';
 for(const s of [...segments,...marks]){
  const item=document.createElement('li'),swatch=document.createElement('i'),name=document.createElement('span'),value=document.createElement('strong');
  swatch.dataset.segment=s.key;name.textContent=s.label;value.textContent=`${s.value} ${unit}`;item.append(swatch,name,value);list.append(item);
 }
 host.replaceChildren(svg,list);
}
