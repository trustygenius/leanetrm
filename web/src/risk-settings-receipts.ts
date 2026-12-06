import {renderRegularTable} from './regular-table.js';
import {node} from './risk-report-elements.js';

type Source={id?:string;revision:number;owner:unknown;default:unknown;effectiveAt?:string|null;knownAt?:string};
export type PriceRiskReceipt={axisId?:string;input?:{series:{id:string}};selection:string;size:string;convention?:string;
 unit:{currency:{code:string};quantity:{code:string};multiplier:string};modelPriceStep?:string|null;sources:Source[];
 stability?:{first:string;second:string}|null};
export type VolatilityRiskReceipt={axisId:string;requested:{settings:{selection:string}};bump:{size:string;basis:string;convention:string};
 inputIds:string[];curveSource?:Source|null;surfaceSource?:Source|null;stability?:{first:string;second:string}|null};

/** Receipt presentation only: all amounts, source revisions and tolerances are server facts. */
export function riskSettingsReceipts(prices:readonly PriceRiskReceipt[],volatility:readonly VolatilityRiskReceipt[],scope:string,labels:ReadonlyMap<string,string>=new Map()){
 const section=node('details');section.className='risk-settings-receipts';
 section.append(node('summary',`Applied risk settings · ${prices.length+volatility.length} factors`));
 const entries=[...prices.map(r=>({id:r.axisId??r.input?.series.id??'',selection:r.selection,size:r.size,
  convention:r.convention??'Absolute native price',unit:`${r.unit.currency.code} / ${r.unit.quantity.code} · multiplier ${r.unit.multiplier}`,
  sources:r.sources,stability:r.stability,evidence:r})),...volatility.map(r=>({id:r.axisId,selection:r.requested.settings.selection,size:r.bump.size,
  convention:r.bump.convention,unit:r.bump.basis==='absolute'?'Decimal annualized volatility':r.bump.basis,
  sources:[r.curveSource,r.surfaceSource].filter((s):s is Source=>!!s),stability:r.stability,evidence:r}))];
 const grid=node('div'),details=node('pre'),paging=node('div');details.hidden=true;let page=0;
 section.append(grid,paging,details);
 function draw(){
  const shown=entries.slice(page*100,page*100+100);
  renderRegularTable(grid,'risk-settings-'+scope,scope,['Factor','Selection','Effective bump','Unit','Convention','Settings revision','First relative tolerance','Second relative tolerance'],
   shown.map(r=>[labels.get(r.id)??r.id,r.selection,r.size,r.unit,r.convention,r.sources.map(s=>String(s.revision)).join(', ')||'Explicit override',r.stability?.first??'Calculation policy',r.stability?.second??'Calculation policy']),[2],()=>false,
   {onRowActivate:index=>{details.hidden=false;details.textContent=JSON.stringify(shown[index].evidence,null,2);}});
  paging.replaceChildren();if(entries.length<=100)return;
  for(const [label,next,disabled] of [['Previous factors',page-1,page===0],['Next factors',page+1,(page+1)*100>=entries.length]] as const){
   const button=node('button',label);button.type='button';button.disabled=disabled;button.onclick=()=>{page=next;draw();};paging.append(button);
  }
 }
 draw();return section;
}
