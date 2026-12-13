import {drawPath,drawRatchets,type PathStep} from './gas-storage-charts.js';
import {displayInstant} from './market-view.js';
import {assessmentText,planText,sourceText,type FacilitySummary} from './operation-directory.js';

// What the backend draws for an opened physical facility (D483): its range and ratchets, the measured path the assessor
// computed, and the chosen plan's witnessed path. Every value is exact text from the backend.
type Interval={from:string;through:string;opening:string;closing:string;injectionPerHour:string;withdrawalPerHour:string;breach?:string|null};
// Each path carries the range and band edges of the rule revision it was assessed under.
type Path={from:string;through:string;rulesRevision:number;minimum:string;maximum:string;edges:string[];intervals:Interval[]};
type Band={lower:string;upper:string;injectionPerHour:string;withdrawalPerHour:string};
export type FacilityDrawing={quantity:string;ratchets:{rulesRevision:number;bands:Band[]};measured:Path|null;plan:Path|null};

const node=<K extends keyof HTMLElementTagNameMap>(tag:K,className?:string,text?:string)=>{const n=document.createElement(tag);if(className)n.className=className;if(text!==undefined)n.textContent=text;return n;};
export function facilityTile(label:string,value:string,state?:string,title?:string,unit?:string){
 const box=node('div','facility-tile');if(state)box.dataset.state=state;if(title)box.title=title;
 const shown=node('strong','facility-tile-value',value);if(unit)shown.append(' ',node('small','facility-tile-unit',unit));
 box.append(node('span','facility-tile-label',label),shown);return box;
}

/** Tiles of the facility's state, then its inventory paths and ratchets, drawn above its evidence tables. */
export function drawFacilityInsight(host:HTMLElement,summary:FacilitySummary,drawing:FacilityDrawing,zone:string){
 const root=node('section','facility-insight');root.setAttribute('aria-label','Facility overview');
 const unit=summary.unit,tiles=node('div','facility-tiles');
 tiles.append(
  facilityTile('Closing level',summary.closing??'Unassessed',undefined,summary.reason??undefined,summary.closing===null?undefined:unit),
  facilityTile('Headroom to maximum',summary.headroom??'—',undefined,undefined,summary.headroom===null?undefined:unit),
  facilityTile('Fill',summary.fillPercent===null?'—':`${summary.fillPercent}%`,undefined,summary.fillPercent===null?undefined:'Of the inventory range, rounded for display'),
  facilityTile('Assessment',assessmentText(summary),summary.assessment==='breached'?'danger':summary.assessment==='within_limit'?'gain':undefined,summary.reason??undefined),
  facilityTile('Plan',planText(summary.plan),summary.plan==='reassessment_required'?'warn':undefined),
  facilityTile('Source',sourceText(summary.source),summary.source==='exact'?undefined:'warn'),
  facilityTile('Measured through',summary.measuredThrough?displayInstant(summary.measuredThrough,zone):'—'));
 root.append(tiles);
 if(summary.reason)root.append(node('p','field-help',summary.reason));
 const note=(text:string)=>node('p','field-help',text);
 const steps=(path:Path):PathStep[]=>path.intervals.map(i=>({label:displayInstant(i.from,zone),detail:`to ${displayInstant(i.through,zone)}`,injection:i.injectionPerHour,
  withdrawal:i.withdrawalPerHour,opening:i.opening,closing:i.closing,band:null,breach:i.breach??null}));
 // Each breached interval is listed in words under its chart, so a breach never rests on the red ring alone.
 const breaches=(path:Path)=>{
  const breached=path.intervals.filter(i=>i.breach);if(!breached.length)return null;
  const list=node('ul','facility-breaches');list.setAttribute('aria-label','Breached intervals');
  for(const i of breached.slice(0,12))list.append(node('li',undefined,`${displayInstant(i.from,zone)} to ${displayInstant(i.through,zone)} · ${i.breach}`));
  if(breached.length>12)list.append(node('li',undefined,`${breached.length-12} more breached ${breached.length-12===1?'interval':'intervals'} in the activity records below`));
  return list;
 };
 const chart=(title:string,path:Path,legend:string)=>{
  const figure=node('figure','facility-chart'),body=node('div');
  figure.append(node('figcaption',undefined,`${title} · ${displayInstant(path.from,zone)} to ${displayInstant(path.through,zone)} · rule revision ${path.rulesRevision}`),body,note(legend));
  const list=breaches(path);if(list)figure.append(list);root.append(figure);
  drawPath(body,{steps:steps(path),minimum:path.minimum,maximum:path.maximum,edges:path.edges,unit,per:'hour',title});
 };
 const bands='Dashed lines mark the inventory minimum, capacity and ratchet band edges of this rule revision. Bars beneath show flow per hour; a red ring marks a breached interval.';
 if(drawing.measured)chart('Measured inventory and flows',drawing.measured,bands);
 if(drawing.plan)chart(summary.plan==='reassessment_required'?'Chosen plan, needing reassessment':'Chosen plan inventory and flows',drawing.plan,
  summary.plan==='reassessment_required'?`${bands} The plan was witnessed against earlier activity or rules and must be reassessed before it is relied on.`:bands);
 if(!drawing.measured&&!drawing.plan)root.append(note('No inventory path is drawn because no measured activity or chosen plan is recorded for this facility. Record activity or choose a plan under Facility activity.'));
 else if(!drawing.measured)root.append(note('No measured path is drawn because no measured activity is assessed for this facility yet; the chosen plan is shown alone.'));
 if(drawing.ratchets.bands.length){
  const figure=node('figure','facility-chart'),body=node('div');
  figure.append(node('figcaption',undefined,`Ratchets · flow limits by inventory · rule revision ${drawing.ratchets.rulesRevision}`),body,
   note(summary.closing===null?'Injection limits are solid, withdrawal limits dashed. No closing level is marked because the facility is unassessed.':'Injection limits are solid, withdrawal limits dashed. A dotted line marks the measured closing level when it lies within the bands.'));root.append(figure);
  drawRatchets(body,{bands:drawing.ratchets.bands.map(b=>({lower:b.lower,upper:b.upper,injection:b.injectionPerHour,withdrawal:b.withdrawalPerHour})),unit,per:'hour',
   opening:summary.closing,openingLabel:'Closing',terminal:null});
 }else root.append(note(`No ratchet bands are defined in rule revision ${drawing.ratchets.rulesRevision}, so no flow-limit chart is drawn.`));
 host.replaceChildren(root);
}
