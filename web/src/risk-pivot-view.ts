import {node,table} from './risk-report-elements.js';
import type {RiskFactorResult,RiskValues} from './risk-report.js';
import type {RiskMetric} from './risk-results.js';
import {pivotOf,pivotDimensions,pivotDimensionLabels,type PivotDimension,type PivotValue} from './risk-pivot.js';

/** The two dimensions a report's pivot is arranged by. The widget keeps the choice while it shows one report after another. */
export type PivotChoice={rows:PivotDimension;columns:PivotDimension};
export const newPivotChoice=():PivotChoice=>({rows:'curve',columns:'delivery'});

// Display windows over the arrangement, each stated where it applies: the columns drawn, and the values listed in one cell.
const columnWindow=36,cellWindow=12;
const axes=[['Pivot rows','rows','columns'],['Pivot columns','columns','rows']] as const;

/** The pivot of a sensitivity report's curve shocks for the value on screen: two pickers, a button that exchanges them, and the
 *  arranged table or why there is none. `shown` draws one of the report's amounts as the rest of the widget does; `redraw` draws the report again after a pick. */
export function renderRiskPivot(choice:PivotChoice,factors:readonly RiskFactorResult[],metric:RiskMetric,metricLabel:string,
 shown:(values:RiskValues,key:RiskMetric)=>HTMLElement,redraw:()=>void,otherShocks:boolean):HTMLElement{
 const pivot=pivotOf(factors,metric,choice.rows,choice.columns);
 const block=node('details');block.open=true;block.className='risk-result-table risk-result-pivot';
 block.append(node('summary',`Pivot · ${metricLabel} by ${pivotDimensionLabels[choice.rows].toLowerCase()} and ${pivotDimensionLabels[choice.columns].toLowerCase()}${pivot.available&&pivot.unit?` · ${pivot.unit}`:''}`));
 const pickers=node('div');pickers.className='risk-result-controls';
 for(const [text,axis,other] of axes){
  const label=node('label',text+' '),choose=node('select');choose.setAttribute('aria-label',text);choose.dataset.pivotAxis=axis;
  for(const dimension of pivotDimensions){const option=new Option(pivotDimensionLabels[dimension],dimension);option.disabled=dimension===choice[other];choose.append(option);}
  choose.value=choice[axis];
  // A value that is no dimension is not taken: the report is drawn again with the choice as it stood.
  choose.onchange=()=>{const picked=pivotDimensions.find(dimension=>dimension===choose.value);if(picked)choice[axis]=picked;redraw();};
  label.append(choose);pickers.append(label);
 }
 const swap=node('button','Swap rows and columns');swap.type='button';swap.className='secondary';swap.dataset.pivotSwap='';
 swap.onclick=()=>{[choice.rows,choice.columns]=[choice.columns,choice.rows];redraw();};pickers.append(swap);
 block.append(pickers,node('p','A pivot rearranges the values of this report. Each is an independent shock and overlapping exposures are not added, so it has no totals. '
  +'A dash marks a cell where no shock moves a listed book measure.'+(otherShocks?' Volatility and FX shocks are not arranged here; their own sections follow.':'')));
 if(!pivot.available){const reason=node('p',pivot.reason);reason.setAttribute('role','status');block.append(reason);return block;}
 const line=(value:PivotValue)=>{
  const one=node('div'),notes=[...(pivot.unit?[]:[value.unit]),...value.tells];
  one.append(shown(value.values,metric));if(notes.length)one.append(node('span',' · '+notes.join(' · ')));
  return one;
 };
 const cell=(values:PivotValue[]):string|HTMLElement=>{
  if(!values.length)return '—';
  if(values.length===1)return line(values[0]);
  const stack=node('div');stack.append(...values.slice(0,cellWindow).map(line));
  if(values.length>cellWindow)stack.append(node('div',`${values.length-cellWindow} more values are not listed in this cell. Each is in the data table above.`));
  return stack;
 };
 const columns=pivot.columns.slice(0,columnWindow);
 block.append(table([pivotDimensionLabels[choice.rows],...columns.map(column=>column.label)],
  pivot.rows.map((row,r)=>()=>[row.label,...columns.map((_,c)=>cell(pivot.cells[r][c]))])));
 if(pivot.columns.length>columns.length)block.append(node('p',`Columns 1–${columns.length} of ${pivot.columns.length} · display window only. Put ${pivotDimensionLabels[choice.columns].toLowerCase()} on the rows to see every one.`));
 return block;
}
