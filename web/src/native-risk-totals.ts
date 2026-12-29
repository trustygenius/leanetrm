import {distinctChoices} from './market-view.js';
import {amountText} from './amount-display.js';
import {node,table} from './risk-report-elements.js';

type NativeResult={measure:string;currency:unknown;valueAtRisk:string;expectedShortfall:string};
type NativeLabel={measure:string;currencyReference:unknown;measureLabel:string;currency:string};

export const nativeRiskKey=(measure:string,currency:unknown)=>JSON.stringify([measure,currency],(_key,value)=>
 value&&typeof value==='object'&&!Array.isArray(value)?Object.fromEntries(Object.entries(value).sort(([a],[b])=>a.localeCompare(b))):value);

/** Match the report's native measures in result order, independently of label order. */
export function nativeRiskRows(results:readonly NativeResult[],labels:readonly NativeLabel[]){
 const currencies=distinctChoices(labels.map(l=>({value:nativeRiskKey('',l.currencyReference),label:l.currency})));
 const names=new Map<string,NativeLabel>();
 labels.forEach((l,i)=>{
  const key=nativeRiskKey(l.measure,l.currencyReference);
  if(names.has(key))throw Error('A native risk measure or currency cannot be identified uniquely.');
  names.set(key,{...l,currency:currencies[i].label});
 });
 return results.map(p=>{
  const name=names.get(nativeRiskKey(p.measure,p.currency));
  if(!name)throw Error('A native risk measure or currency is missing.');
  return {...name,valueAtRisk:p.valueAtRisk,expectedShortfall:p.expectedShortfall};
 });
}

// The detail selector only controls the breakdown. Every separate result remains visible.
export function showNativeRisk(host:HTMLElement,results:readonly NativeResult[],labels:readonly NativeLabel[]){
 const rows=nativeRiskRows(results,labels);
 if(rows.length>1){
  const amount=(exact:string)=>{const cell=node('span',amountText(exact,'money'));cell.title=exact;return cell;};
  const summary=table(['Native measure','Currency','Value at risk','Expected shortfall'],
   rows.map(r=>()=>[r.measureLabel,r.currency,amount(r.valueAtRisk),amount(r.expectedShortfall)]));
  summary.classList.add('native-risk-totals');
  host.append(node('h4','VaR and expected shortfall by measure and currency'),summary);
 }
 return rows;
}
