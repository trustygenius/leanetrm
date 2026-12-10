import {referenceName,distinctChoices} from './market-view.js';
import {operatingParameterFields,type StructuredPowerKind,type StructuredPowerVersion} from './structured-power-model.js';
import {userTime} from './user-time-display.js';
import {plotNumber} from './plot-number.js';

type Choice={code:string;label:string};
export type FacilityLabels={locations:Choice[];clocks:Choice[];kinds:Choice[];powerQuantities?:Choice[];energyQuantities?:Choice[];fuelQuantities?:Choice[]};
type Terms=StructuredPowerVersion['terms'];
export const facilityVersionKey=(value:StructuredPowerVersion)=>`${value.id}/${value.version}`;
const named=(choices:Choice[]|undefined,code:string)=>referenceName(choices?.find(x=>x.code===code)?.label,code);
export function facilityDirectoryRows(versions:StructuredPowerVersion[],catalog:FacilityLabels){
 const names=distinctChoices(versions.map(v=>({value:v.id,label:named(catalog.locations,v.terms.facilityCode)})));
 return versions.map((v,i)=>[names[i].label,named(catalog.kinds,v.terms.kind),String(v.version),v.effectiveFrom,v.effectiveTo,named(catalog.clocks,v.terms.clockCode),String(v.terms.intervalMinutes)]);
}
const parametersOf=(terms:Pick<Terms,'kind'>&Partial<Terms>)=>(terms[terms.kind as StructuredPowerKind]??{}) as Record<string,unknown>;
/** A saved parameter as the operating form names it: a choice's label, an exact value as saved, or Not supplied. */
function parameterText(kind:StructuredPowerKind,parameters:Record<string,unknown>,key:string){
 const value=parameters[key],field=operatingParameterFields(kind).find(x=>x.key===key);
 return value==null?'Not supplied':field?.choices?.find(([code])=>code===value)?.[1]??String(value);
}

/**
 * The saved values of a version that differ from the closest earlier known version of the same facility, as
 * [label, earlier, this version]. The comparison is of saved text only; no value is derived.
 */
export function facilityVersionChanges(value:StructuredPowerVersion,history:readonly StructuredPowerVersion[],catalog?:FacilityLabels){
 const earlier=history.filter(v=>v.id===value.id&&v.version<value.version).sort((a,b)=>b.version-a.version)[0];
 if(!earlier)return {previous:null,rows:[] as [string,string,string][]};
 const kind=value.terms.kind,rows:[string,string,string][]=[];
 if(earlier.terms.kind!==kind)return {previous:earlier.version,rows:[['Operating kind',named(catalog?.kinds,earlier.terms.kind),named(catalog?.kinds,kind)]] as [string,string,string][]};
 const before=parametersOf(earlier.terms),after=parametersOf(value.terms);
 for(const field of operatingParameterFields(kind)){const a=parameterText(kind,before,field.key),b=parameterText(kind,after,field.key);if(a!==b)rows.push([field.label,a,b]);}
 const terms:[string,(t:Terms)=>string][]=[['Native interval',t=>`${t.intervalMinutes} minutes`],['Operating clock',t=>named(catalog?.clocks,t.clockCode)],
  ['Power quantity',t=>t.powerQuantityCode?named(catalog?.powerQuantities,t.powerQuantityCode):'Not supplied'],['Energy quantity',t=>named(catalog?.energyQuantities,t.energyQuantityCode)],
  ['Fuel quantity',t=>t.fuelQuantityCode?named(catalog?.fuelQuantities,t.fuelQuantityCode):'Not supplied']];
 for(const [label,text] of terms){const a=text(earlier.terms),b=text(value.terms);if(a!==b)rows.push([label,a,b]);}
 return {previous:earlier.version,rows};
}

/** The saved lower and upper bound of a facility's main operating quantity, in the unit both are saved in; null when either is missing. */
export function facilityOperatingRange(terms:Pick<Terms,'kind'>&Partial<Terms>){
 const p=parametersOf(terms),bound=(key:string)=>typeof p[key]==='string'?p[key] as string:null;
 const range=terms.kind==='battery'?{title:'Usable stored energy',low:bound('minimumStoredMwh'),high:bound('maximumStoredMwh'),unit:'MWh'}:
  terms.kind==='thermal'?{title:'Online output',low:bound('minimumOutputMw'),high:bound('maximumOutputMw'),unit:'MW'}:null;
 return range&&range.low!==null&&range.high!==null?range as {title:string;low:string;high:string;unit:string}:null;
}

/** A schematic of saved parameters, never an estimate of dispatch, live state or availability. */
export function renderOperatingFacilityInsight(host:HTMLElement,value:StructuredPowerVersion|undefined,catalog:FacilityLabels|undefined,zone:string,history:readonly StructuredPowerVersion[]=[]){
 host.replaceChildren();host.hidden=!value||!catalog;if(!value||!catalog)return;
 const el=<K extends keyof HTMLElementTagNameMap>(tag:K,text?:string)=>{const node=document.createElement(tag);if(text!==undefined)node.textContent=text;return node;};
 const t=value.terms,parameters=parametersOf(t),fields=operatingParameterFields(t.kind);
 const text=(key:string)=>parameterText(t.kind,parameters,key);
 const energyLabel=named(catalog.energyQuantities,t.energyQuantityCode);
 const powerLabel=t.powerQuantityCode?named(catalog.powerQuantities,t.powerQuantityCode):null;
 const fuelLabel=t.fuelQuantityCode?named(catalog.fuelQuantities,t.fuelQuantityCode):null;
 const known=history.filter(v=>v.id===value.id).map(v=>v.version).sort((a,b)=>a-b);
 const header=el('header');header.append(el('p','SAVED FACILITY · '+named(catalog.kinds,t.kind)),el('h3',named(catalog.locations,t.facilityCode)),
  el('p',`Version ${value.version}${known.length>1?` of ${known.length} known (${known.join(', ')})`:''} · ${t.intervalMinutes} minute intervals · ${named(catalog.clocks,t.clockCode)}`));host.append(header);
 const dates=el('p');dates.append('Effective ',userTime(value.effectiveFrom,zone),' to ',userTime(value.effectiveTo,zone),' · end exclusive');host.append(dates);
 const layout=el('div');layout.className='operating-insight-layout';host.append(layout);
 const figure=el('figure'),svg=document.createElementNS('http://www.w3.org/2000/svg','svg');svg.setAttribute('viewBox','0 0 660 200');svg.setAttribute('role','img');
 const labels={battery:['Grid charging','Stored energy','Grid discharge'],thermal:['Fuel input','Thermal generation','Power output'],solar:['Production','Solar output right','Delivery quantity']}[t.kind];
 const details={battery:[text('maximumChargeMw')+' MW',text('minimumStoredMwh')+' – '+text('maximumStoredMwh')+' MWh',text('maximumDischargeMw')+' MW'],thermal:['Heat rate '+text('consumptionHeatRate'),'Saved operating limits',text('minimumOutputMw')+' – '+text('maximumOutputMw')+' MW'],solar:['Supplied forecast',text('stage'),energyLabel]}[t.kind];
 const efficiency={battery:['Efficiency '+text('chargeEfficiency'),'Throughput · '+text('throughputPolicy'),'Efficiency '+text('dischargeEfficiency')],thermal:['No-load '+text('consumptionNoLoadFuelPerHour')+' per hour','Up '+text('minimumUpMinutes')+' min · down '+text('minimumDownMinutes')+' min','Ramp '+text('rampUpMwPerHour')+' / '+text('rampDownMwPerHour')+' MW/h'],solar:['','','']}[t.kind];
 svg.setAttribute('aria-label',labels.map((l,i)=>l+': '+details[i]+(efficiency[i]?', '+efficiency[i]:'')).join(' → '));
 const shape=(tag:string,attrs:Record<string,string>,text?:string)=>{const node=document.createElementNS(svg.namespaceURI,tag);for(const [key,value]of Object.entries(attrs))node.setAttribute(key,value);if(text!==undefined)node.textContent=text;svg.append(node);return node;};
 for(let i=0;i<3;i++){const x=10+i*225;shape('rect',{x:String(x),y:'35',width:'190',height:'125',rx:'16',class:'operating-flow-node'});shape('text',{x:String(x+95),y:'78','text-anchor':'middle',class:'operating-flow-label'},labels[i]);shape('text',{x:String(x+95),y:'106','text-anchor':'middle',class:'operating-flow-value'},details[i]);
  if(efficiency[i])shape('text',{x:String(x+95),y:'130','text-anchor':'middle',class:'operating-flow-detail'},efficiency[i]);if(i<2)shape('path',{d:`M ${x+195} 95 h 22 m -7 -6 l 7 6 -7 6`,class:'operating-flow-arrow'});}
 figure.append(svg,el('figcaption','Physical relationship schematic. Saved limits, not live telemetry or a dispatch instruction.'));layout.append(figure);
 const facts=el('div');facts.className='operating-insight-facts';facts.append(el('h4','Saved operating limits'));
 const keys={battery:['maximumChargeMw','maximumDischargeMw','minimumStoredMwh','maximumStoredMwh','chargeEfficiency','dischargeEfficiency'],thermal:['minimumOutputMw','maximumOutputMw','rampUpMwPerHour','rampDownMwPerHour','minimumUpMinutes','minimumDownMinutes','maximumStarts','consumptionHeatRate'],solar:['stage']}[t.kind];
 const tiles=el('dl');tiles.className='operating-limit-tiles';
 for(const key of keys){const tile=el('div');tile.append(el('dt',fields.find(f=>f.key===key)!.label),el('dd',text(key)));tiles.append(tile);}
 const energyTile=el('div');energyTile.append(el('dt','Energy quantity'),el('dd',energyLabel));tiles.append(energyTile);
 if(powerLabel){const powerTile=el('div');powerTile.append(el('dt','Power quantity'),el('dd',powerLabel));tiles.append(powerTile);}
 if(fuelLabel){const fuelTile=el('div');fuelTile.append(el('dt','Fuel quantity'),el('dd',fuelLabel));tiles.append(fuelTile);}
 facts.append(tiles);layout.append(facts);
 const range=facilityOperatingRange(t);
 if(range)host.append(rangeBar(range));
 const guidance={battery:'A supplied plan needs opening stored energy, charge/discharge instructions and terminal bounds. Efficiencies and throughput policy are checked by the backend.',thermal:'A supplied plan needs opening commitment, elapsed time, output and availability. The backend checks starts, ramps, minimum up/down times and fuel quantities.',solar:'A supplied plan needs production, entitlement and delivery/payment choices. Saved measurement stage alone does not establish installed capacity, actual generation or certificate inventory.'}[t.kind];
 const note=el('p',guidance);note.className='field-help';host.append(note);
 const changes=facilityVersionChanges(value,history,catalog);
 if(changes.previous!==null){
  const section=el('section');section.className='operating-version-changes';section.append(el('h4',`Changes from version ${changes.previous}`));
  if(changes.rows.length){const table=el('table'),head=el('tr');for(const title of ['Saved field',`Version ${changes.previous}`,`Version ${value.version}`])head.append(el('th',title));table.append(head);
   for(const row of changes.rows){const tr=el('tr');tr.append(el('th',row[0]),el('td',row[1]),el('td',row[2]));table.append(tr);}
   const wrap=el('div');wrap.className='table-wrap';wrap.append(table);section.append(wrap);}
  else{const same=el('p','The saved operating parameters equal the earlier version; only the effective period differs.');same.className='field-help';section.append(same);}
  host.append(section);
 }
 const disclosure=el('details');disclosure.append(el('summary','All saved parameters'));
 const table=el('table');table.className='operating-parameter-table';const head=el('thead'),hr=el('tr');hr.append(el('th','Parameter'),el('th','Saved value'));head.append(hr);const body=el('tbody');
 const quantityRows:[string,string][]=[['Energy quantity (MWh)',energyLabel],...(powerLabel?[['Power quantity (MW)',powerLabel] as [string,string]]:[]),...(fuelLabel?[['Thermal fuel energy quantity',fuelLabel] as [string,string]]:[])];
 for(const [label,val] of quantityRows){const row=el('tr');row.append(el('th',label),el('td',val));body.append(row);}
 for(const field of fields){const row=el('tr');row.append(el('th',field.label),el('td',text(field.key)));body.append(row);}
 table.append(head,body);disclosure.append(table);host.append(disclosure);
}

// The saved range drawn on a scale from zero to its upper bound. The exact strings are the labels; numbers only place the band.
function rangeBar(range:{title:string;low:string;high:string;unit:string}){
 const figure=document.createElement('figure');figure.className='operating-range';
 const NS='http://www.w3.org/2000/svg',svg=document.createElementNS(NS,'svg');svg.setAttribute('viewBox','0 0 660 64');svg.setAttribute('role','img');
 svg.setAttribute('aria-label',`${range.title}: ${range.low} to ${range.high} ${range.unit}, drawn from 0`);
 const node=(tag:string,attrs:Record<string,string|number>,text?:string)=>{const n=document.createElementNS(NS,tag);for(const [k,v] of Object.entries(attrs))n.setAttribute(k,String(v));if(text!==undefined)n.textContent=text;svg.append(n);return n;};
 const high=plotNumber(range.high),low=plotNumber(range.low),left=20,width=620,share=high>0?Math.min(Math.max(low/high,0),1):0;
 node('rect',{x:left,y:22,width,height:14,rx:7,class:'operating-range-track'});
 node('rect',{x:left+width*share,y:22,width:width*(1-share),height:14,rx:7,class:'operating-range-band'});
 node('text',{x:left,y:56,class:'operating-range-label'},'0');
 node('text',{x:left+width*share,y:14,'text-anchor':share>.9?'end':'start',class:'operating-range-label'},`Minimum ${range.low} ${range.unit}`);
 node('text',{x:left+width,y:56,'text-anchor':'end',class:'operating-range-label'},`Maximum ${range.high} ${range.unit}`);
 const caption=document.createElement('figcaption');caption.textContent=`${range.title} · saved bounds`;figure.append(svg,caption);return figure;
}
