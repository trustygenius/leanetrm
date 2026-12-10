import {renderRegularTable} from './regular-table.js';
import {facilityAllocationStateLabel} from './display-labels.js';
import {drawColumns} from './facility-figure-view.js';
import type {FacilityAllocationTrack} from './ticket-types.js';

const names:[string,string][]=[['planned','Planned allocation'],['final','Accepted final input']];
const quantity=(value:string|null|undefined,unit:string)=>value===null||value===undefined?null:`${value} ${unit}`;
function chip(text:string,state:string){const n=document.createElement('span');n.className='directory-state';n.dataset.state=state;n.textContent=text;return n;}

/**
 * Read-only physical Side quantities; usable even when contractual PV is unavailable. Each Side shows its planned allocation by
 * delivery day with accepted final inputs marked, a count of its days by state, and the exact daily values. The backend states
 * only this trade's own quantities: no pool total, residual or other counterparty is shown or derived.
 */
export function facilityAllocationTrack(allocations:FacilityAllocationTrack[]){
 const track=document.createElement('section');track.className='ticket-facility-track';track.setAttribute('aria-label','Facility allocations and final inputs');
 const heading=document.createElement('h4');heading.textContent='Facility allocations and final inputs';
 const note=document.createElement('p');note.className='field-help';note.textContent='This trade’s physical Side shares of the facility schedule. Accepted final inputs retain their allocation source. Plans alone do not change final inputs.';
 track.append(heading,note);
 for(const side of [...new Set(allocations.map(a=>a.sideCode))]){
  const rows=allocations.filter(a=>a.sideCode===side),unit=rows[0].unit,card=document.createElement('div');card.className='facility-track-side';
  const title=document.createElement('h5');title.textContent=`Physical Side ${side}`;
  const states=document.createElement('div');states.className='facility-track-states';
  const planned=rows.filter(a=>a.state==='planned').length,removed=rows.length-planned,accepted=rows.filter(a=>a.finalState==='final').length;
  states.append(chip(`${planned} ${planned===1?'day':'days'} planned`,planned?'gain':'neutral'),chip(`${accepted} accepted as final`,accepted?'gain':'neutral'));
  if(removed)states.append(chip(`${removed} removed from plan`,'warn'));
  const figure=document.createElement('div');card.append(title,states,figure);
  drawColumns(figure,rows.map(a=>({label:a.day,stack:a.quantity===null?[]:[{key:'planned',value:a.quantity}],marks:a.finalState==='final'&&a.finalQuantity?[{key:'final',value:a.finalQuantity}]:[]})),
   {title:`Planned facility allocation for physical Side ${side}`,unit,names,tips:rows.map(a=>[a.day,quantity(a.quantity,unit)?`Planned ${quantity(a.quantity,unit)}`:facilityAllocationStateLabel(a.state),
    a.finalState==='final'?`Accepted final input ${quantity(a.finalQuantity,unit)}`:'Final input not accepted'].join('\n'))});
  track.append(card);
 }
 const values=document.createElement('details');values.className='facility-track-values';
 const summary=document.createElement('summary');summary.textContent='Daily values';
 const table=document.createElement('div');table.className='table-wrap';values.append(summary,table);track.append(values);
 const scope=allocations.map(a=>a.obligationId).join(':');
 renderRegularTable(table,'physical-side-facility-'+scope,scope,['Physical Side','Delivery day','Planned quantity','State','Accepted final input'],
  allocations.map(a=>[a.sideCode,a.day,quantity(a.quantity,a.unit)??'No current allocation',facilityAllocationStateLabel(a.state),a.finalState==='final'?quantity(a.finalQuantity,a.unit)!:'Not accepted']),[],()=>false);
 return track;
}
