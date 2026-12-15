import {amountText,displayPrecision,initialDisplayPrecision,prepareAmountDisplay} from './amount-display.js';
import {evidenceText,evidenceView} from './evidence-display.js';
import {exactNumber} from './exact-number.js';
import {retainedKnowledge} from './read-references.js';
import {contractDateEvidence,displayPaymentDate} from './payment-date.js';
import {renderRegularTable} from './regular-table.js';
import {displayInstant,friendly} from './market-view.js';
type Api=<T>(path:string,body?:unknown)=>Promise<T>;
type Context=Record<string,unknown>;
type Payment={membershipOrdinal:number;ordinal:number;deliveryFrom:string;deliveryTo:string;paymentAt:string;completionAt:string;state:string;final:boolean;realized:boolean;contractualAmount:string;remainingValue:string};
type Balance={determinationId:string;membershipOrdinal:number;deliveryFrom:string;deliveryTo:string;ordinal:number;dueAt:string;amount:string;applied:string;outstanding:string};
type Cash={groupSettlementId?:string|null;id:string;determinationId:string|null;recordKind:string;allocations:{determinationId:string;amount:string}[];amount:string;reversalAmount:string;effectiveAt:string;reference:string;canReverse:boolean};
type Detail={state:{tradeId:string;revision:number;tradeReference:string};context:{contextId:string};asOf:string;canAmend:boolean;currency:unknown;currencyLabel:string;decimalPlaces:number;roundingPolicy:string;
 settlement:{version:number;occurrences:unknown[];determinations:unknown[]};balances:Balance[];cashMovements:Cash[];
 valuation:Record<string,string|Payment[]>&{payments:Payment[]}};
const duePolicy='swap_due_nominal_v1',recognitionPolicy='swap_completed_period_trading_pnl_v1';
/** The measures a settlement lifecycle states (D215), in the words its view and the panel's Terms give them. */
export const lifecycleMeasures=[['Remaining contractual value','remainingValue'],['Determined outstanding','determinedOutstanding'],['PV of determined outstanding','determinedPv'],['Due / overdue balance','dueBalance'],['Realized trading P&L','realized'],['Unrealized trading P&L','unrealized'],['Actual net cash received','netCash'],['Corrections','corrections'],['Rounding effect','roundingEffect'],['Estimated remaining PV','estimatedRemainingPv']] as const;

/** Retained settlement, cash and P&L reads. New actions use the shared policy-bound workspace. */
export function setupSwapSettlement(options:{api:Api;act:(work:()=>Promise<void>)=>Promise<void>;busy:()=>boolean;zone:()=>string;context:()=>Context;
 host:()=>HTMLElement;lifecycle?:()=>void;pending:()=>unknown}){
 const node=<K extends keyof HTMLElementTagNameMap>(tag:K,text?:string)=>{const n=document.createElement(tag);if(text!==undefined)n.textContent=text;return n;};
 const shelf=document.getElementById('editor-shelf')!,root=node('div');root.id='swap-settlement';root.className='editing swap-settlement-editing';root.hidden=true;root.setAttribute('aria-labelledby','swap-settlement-title');
 const mounted=()=>root.parentElement!==shelf;
 const heading=node('div');heading.className='swap-settlement-heading';const title=node('h3','Settlement and P&L');title.id='swap-settlement-title';heading.append(title);
 const status=node('p');status.setAttribute('role','status');const error=node('p');error.setAttribute('role','alert');
 const refresh=node('button','Refresh settlement');refresh.type='button';refresh.id='swap-settlement-refresh';
 const summary=node('div'),payments=node('div'),evidence=node('section'),balances=node('div'),cashHistory=node('div'),pnl=node('section');payments.id='swap-settlement-payments';balances.id='swap-settlement-balances';cashHistory.id='swap-settlement-cash';
 const navigate=node('button','Open Lifecycle');navigate.id='swap-open-lifecycle';navigate.type='button';navigate.onclick=()=>{if(!options.busy()&&!options.pending())options.lifecycle?.();};
 const actionHelp=node('p','Determinations and payments use saved action policies in Lifecycle.');
 const label=(host:HTMLElement,text:string,field:HTMLElement)=>{const wrap=node('div'),caption=node('label',text);caption.htmlFor=field.id;wrap.append(caption,field);host.append(wrap);};
 const baseline=node('button','Use this view as opening');baseline.id='swap-settlement-opening';baseline.type='button';
 const reconcile=node('button','Reconcile opening to this view');reconcile.id='swap-settlement-reconcile';reconcile.type='button';
 const openingSnapshot=node('select');openingSnapshot.id='swap-pnl-opening-snapshot';const captureOpening=node('button','Capture selected opening snapshot');captureOpening.type='button';captureOpening.id='swap-pnl-capture-opening';
 const contractPolicy=node('select');contractPolicy.id='swap-pnl-contract-policy';contractPolicy.append(new Option('Choose a contractual-change policy…',''),new Option('Unchanged contracts · bridge v1','reject_contract_changes_v1'),new Option('New trades / future amendments · closing-context v1','closing_context_contract_changes_v1'));
 const openingLabel=node('p'),bridge=node('div');bridge.id='swap-settlement-bridge';pnl.append(node('h3','Trading P&L reconciliation'),baseline);label(pnl,'Opening market snapshot',openingSnapshot);pnl.append(captureOpening,openingLabel);label(pnl,'Contractual changes valued under',contractPolicy);pnl.append(reconcile,bridge);
 pnl.append(node('p','Closing-context v1 values prior and revised terms in the closing market. New-trade economics, amendments and continuing economics reconcile to total trading P&L; payments and netting do not create earnings. Book transfers and unsupported transformations are refused.'));
 root.append(heading,status,error,refresh,summary,node('h3','Contractual payment occurrences'),payments,evidence,node('h3','Determined balances and adjustments'),balances,
  actionHelp,...(options.lifecycle?[navigate]:[node('p','Open Lifecycle under Trading in the main workspace.')]),node('h3','Cash history'),cashHistory,pnl);shelf.append(root);
 let detail:Detail|undefined,tradeId:string|undefined,selectedKey='',generation=0;
 let opening:{tradeId:string;context:Context;asOf:string}|undefined;
 const key=()=>JSON.stringify(options.context()),context=()=>({...options.context(),convention:'independent_side_financial_swap_v2'});
 const current=()=>{if(!detail||selectedKey!==key())throw Error('The financial context changed. Refresh and review settlement.');return detail;};
 function sync(){
  navigate.disabled=options.busy()||!!options.pending();refresh.disabled=options.busy();baseline.disabled=!detail||selectedKey!==key()||options.busy();
  reconcile.disabled=!detail||selectedKey!==key()||!opening||opening.tradeId!==tradeId||options.busy();
 }
 function clearView(){
  detail=undefined;selectedKey='';
  title.textContent='Settlement and P&L';status.textContent='';openingLabel.textContent='';
  summary.replaceChildren();payments.replaceChildren();balances.replaceChildren();cashHistory.replaceChildren();
  evidence.replaceChildren();bridge.replaceChildren();
 }
 function invalidate(){generation++;evidence.replaceChildren();bridge.replaceChildren();sync();}
 async function run(work:()=>Promise<void>,keep=false){await options.act(async()=>{error.textContent='';try{await work();}catch(e){if(!keep){invalidate();clearView();}error.textContent=(e as Error).message;}});sync();}
 function contributionName(report:Detail,id:string){const b=report.balances.find(b=>b.determinationId===id);return b?`Side ${b.membershipOrdinal+1} · ${b.deliveryFrom} to ${b.deliveryTo} · ${b.ordinal===1?'original':'adjustment '+String(b.ordinal-1)}`:id;}
 function allocationEvidence(report:Detail,allocations:Cash['allocations'],money:(value:string)=>string){const details=node('details'),summary=node('summary',allocations.map(a=>`${contributionName(report,a.determinationId)}: ${money(a.amount)} ${report.currencyLabel}`).join('; ')),raw=node('pre');raw.className='swap-evidence';raw.textContent=evidenceText(allocations,{timeZone:options.zone()});details.append(summary,raw);return details;}
 // Offers a select new choices, keeping the one chosen while it is still offered.
 function offer(select:HTMLSelectElement,...choices:HTMLOptionElement[]){const chosen=select.value;select.replaceChildren(...choices);select.value=choices.some(o=>o.value===chosen)?chosen:'';}
 // Format exact settlement values on the backend using the trade's explicit currency precision; never round in the browser or mutate raw responses.
 async function prepareMoney(values:Iterable<string>,decimalPlaces:number){
  if(!Number.isInteger(decimalPlaces)||decimalPlaces<0||decimalPlaces>18)throw Error('The settlement read did not state a supported currency display precision.');
  const policy=displayPrecision({...initialDisplayPrecision(),money:decimalPlaces});
  const unique=[...new Set(values)].filter(value=>exactNumber(value)!==null);
  if(unique.length)await prepareAmountDisplay(unique.map(amount=>({amount})),body=>options.api<string[]>('amounts/display',body),undefined,policy);
  return (value:string)=>amountText(value,'money',undefined,policy);
 }
 // A column that stacks several facts of a row (`stacked`) has no column filter: its rows' text is searched instead.
 function table(host:HTMLElement,id:string,headers:string[],rows:(string|HTMLElement)[][],numeric:number[]=[],stacked:number[]=[],displayRows?:string[][]){host.replaceChildren();renderRegularTable(host,id,JSON.stringify(detail?.context),headers,rows,numeric,options.busy,{noColumnFilter:stacked,...(displayRows?{displayRows}:{})});}
 async function load(){
  if(!tradeId)return;invalidate();clearView();sync();const version=generation,scope=key();
  const staleContext=()=>{
   if(version!==generation)return true;
   if(scope===key())return false;
   clearView();
   if(mounted())status.textContent='Financial context changed. Refresh settlement before continuing.';
   sync();
   return true;
  };
  try{
   const result=await options.api<Detail>('swaps/settlement/inspect',{context:context(),tradeId,revision:null,duePolicy,recognitionPolicy});
   if(staleContext())return;
   const money=await prepareMoney([
    ...lifecycleMeasures.map(([,field])=>result.valuation[field]).filter((value):value is string=>typeof value==='string'),
    ...result.valuation.payments.flatMap(p=>[p.contractualAmount,p.remainingValue]),
    ...result.balances.flatMap(b=>[b.amount,b.applied,b.outstanding]),
    ...result.cashMovements.flatMap(p=>[p.amount,...p.allocations.map(a=>a.amount)]),
   ],result.decimalPlaces);
   if(staleContext())return;detail=result;selectedKey=scope;title.textContent=`Settlement and P&L · ${result.state.tradeReference}`;
   status.textContent=`As of ${displayInstant(result.asOf,options.zone())}. ${result.canAmend?'Working view.':'Read only historical view.'} Currency: ${result.currencyLabel}. Contractual precision: ${result.decimalPlaces} decimal places, ties to even.`;
   summary.replaceChildren();
   const summaryRows=lifecycleMeasures.map(([name,field])=>[name,String(result.valuation[field])]);
   table(summary,'swap-settlement-summary',['Measure',`Amount · ${result.currencyLabel}`],summaryRows,[1],[],summaryRows.map(([name,raw])=>[name,money(raw)]));
   summary.append(node('p','Amounts retain the contractual currency. Determined PV is included in remaining value; due cash is part of outstanding. Corrections and rounding are overlapping detail. Payments do not recognize profit again.'));
   // The panel has no room for a column per fact (D221): what identifies a payment or a contribution is read together, with a payment's
   // action, beside the figures.
   const paymentRows=result.valuation.payments.map(p=>{
     const occurrence=node('div');occurrence.className='swap-settlement-stack';
     occurrence.append(node('strong',`Side ${p.membershipOrdinal+1} · ${p.deliveryFrom} to ${p.deliveryTo}, end exclusive`),node('span',`${friendly(p.state)} · ${p.realized?'P&L realized':'P&L not realized'}`),
      node('span',`Delivery completes ${displayInstant(p.completionAt,options.zone())} · payment ${displayPaymentDate(p.paymentAt)}`));
     return[occurrence,p.contractualAmount,p.remainingValue] as [HTMLElement,string,string];});
   table(payments,'swap-settlement-payments',['Payment',`Signed cash · ${result.currencyLabel}`,`Remaining PV · ${result.currencyLabel}`],
    paymentRows,[1,2],[0],paymentRows.map(([occurrence,cash,rem])=>[occurrence.textContent??'',money(cash),money(rem)]));
   const balanceRows=result.balances.map(b=>{const contribution=node('div');contribution.className='swap-settlement-stack';
    const due=node('span',`Due ${b.ordinal===1?displayPaymentDate(b.dueAt):displayInstant(b.dueAt,options.zone())} · applied `);
    const applied=node('span',`${money(b.applied)} ${result.currencyLabel}`);applied.title=b.applied;due.append(applied);
    contribution.append(node('strong',`Side ${b.membershipOrdinal+1} · ${b.deliveryFrom} · ${b.ordinal===1?'original':'adjustment'}`),due);return[contribution,b.amount,b.outstanding] as [HTMLElement,string,string];});
   table(balances,'swap-settlement-balances',['Contribution',`Determined · ${result.currencyLabel}`,`Outstanding · ${result.currencyLabel}`],balanceRows,[1,2],[0],
    balanceRows.map(([contribution,amount,outstanding])=>[contribution.textContent??'',money(amount),money(outstanding)]));
   const cashRows=result.cashMovements.map(p=>{const movement=node('div');movement.className='swap-settlement-stack';
    movement.append(node('strong',p.reference),node('span',`${displayInstant(p.effectiveAt,options.zone())} · ${p.groupSettlementId?'Cross-trade payment allocation':p.recordKind==='zero_net_discharge_v1'?'Noncash zero-net discharge':'Cash movement'}`),allocationEvidence(result,p.allocations,money));return[movement,p.amount] as [HTMLElement,string];});
   table(cashHistory,'swap-settlement-cash',['Cash movement',`Signed cash · ${result.currencyLabel}`],cashRows,[1],[0],cashRows.map(([movement,amount])=>[movement.textContent??'',money(amount)]));
   const lineage=node('details'),caption=node('summary','Accepted settlement and fixing evidence'),raw=evidenceView(contractDateEvidence(result.settlement),options.zone);raw.className='swap-evidence';lineage.append(caption,raw);evidence.append(lineage);
   const workspace=await options.api<{frames:{id:string;at:string}[]}>('workspace/navigation');
   if(staleContext())return;
   offer(openingSnapshot,new Option('Choose…',''),...workspace.frames.map(f=>new Option(displayInstant(f.at,options.zone()),f.id)));
   openingLabel.textContent=opening&&opening.tradeId===tradeId?`Opening: ${displayInstant(opening.asOf,options.zone())} · retained knowledge context.`:'Capture a view, then select the closing financial context and refresh.';
   sync();
  }catch(e){
   if(version===generation){invalidate();clearView();}
   throw e;
  }
 }
 // A bridge is of the opening and the contractual-change policy it was reconciled under; choosing either again removes it.
 const dropBridge=()=>bridge.replaceChildren();
 baseline.onclick=()=>{const report=current();dropBridge();opening={tradeId:report.state.tradeId,asOf:report.asOf,context:{...context(),...retainedKnowledge(report.context)}};openingLabel.textContent=`Opening: ${displayInstant(report.asOf,options.zone())} · retained knowledge context.`;sync();};
 captureOpening.onclick=()=>void run(async()=>{const report=current();dropBridge();const version=generation,scope=key();if(!openingSnapshot.value)throw Error('Select the opening market snapshot.');const selected={...context(),snapshotId:openingSnapshot.value,knowledgeMode:'current',contextId:null};const saved=await options.api<{context:{contextId:string};asOf:string}>('swaps/catalog',selected);if(version!==generation||scope!==key())return;opening={tradeId:report.state.tradeId,asOf:saved.asOf,context:{...selected,...retainedKnowledge(saved.context)}};openingLabel.textContent=`Opening: ${displayInstant(saved.asOf,options.zone())} · retained knowledge context.`;sync();},true);
 contractPolicy.onchange=dropBridge;openingSnapshot.onchange=dropBridge;
 reconcile.onclick=()=>void run(async()=>{const report=current();dropBridge();if(!contractPolicy.value)throw Error('Choose the explicit contractual-change valuation policy.');if(!opening||opening.tradeId!==tradeId)throw Error('Capture the opening view first.');const version=generation,scope=key(),policy=contractPolicy.value;
  const value=await options.api<{report:{trades:{bridge:Record<string,string>;transitions:{membershipOrdinal:number;deliveryFrom:string;deliveryTo:string;openingState:string;closingState:string;forecastToFinal:boolean;openingPv:string;closingPv:string}[]}[];overlaps:string}}>('swaps/settlement/pnl',{opening:opening.context,closing:{...context(),...retainedKnowledge(report.context)},tradeIds:[tradeId],bookIds:[],contractChanges:contractPolicy.value,duePolicy,recognitionPolicy});
  if(version!==generation||scope!==key()||policy!==contractPolicy.value)return;
  const trade=value.report.trades[0];
  const money=await prepareMoney([...Object.values(trade.bridge),...trade.transitions.flatMap(p=>[p.openingPv,p.closingPv])],report.decimalPlaces);
  if(version!==generation||scope!==key()||policy!==contractPolicy.value)return;
  const labels:Record<string,string>={newTradeEconomics:'New-trade economics at closing',contractualAmendment:'Impact of amendments',continuingEconomics:'Continuing economics under prior terms',economicPnl:'Economic P&L',remainingValueMovement:'Change in remaining value',netCashMovement:'Change in cumulative contractual cash',periodCashReceived:'Contractual cash received during the period',priorCashKnowledgeAdjustment:'Prior cash · change in knowledge',realizedTransfer:'Realized trading transfer',unrealizedMovement:'Change in unrealized trading P&L',contractualCashMovement:'Change in contractual cash',discountEffectMovement:'Change in discount effect',correctionsMovement:'Correction movement · overlapping detail',roundingEffectMovement:'Rounding movement · overlapping detail'};
  const bridgeRows=Object.entries(trade.bridge).map(([key,amount])=>[labels[key]??key,amount]);
  table(bridge,'swap-settlement-bridge',['Bridge measure',`Amount · ${report.currencyLabel}`],bridgeRows,[1],[],bridgeRows.map(([name,amount])=>[name,money(amount)]));bridge.append(node('p',value.report.overlaps));
  const transitions=node('div');bridge.append(node('h3','Period transitions'),transitions);
  const transitionRows=trade.transitions.map(p=>{const period=node('div');period.className='swap-settlement-stack';
   period.append(node('strong',`Side ${p.membershipOrdinal+1} · ${p.deliveryFrom} to ${p.deliveryTo}, end exclusive`),node('span',`Opening ${friendly(p.openingState)} · closing ${friendly(p.closingState)}${p.forecastToFinal?' · forecast became final':''}`));return[period,p.openingPv,p.closingPv] as [HTMLElement,string,string];});
  table(transitions,'swap-settlement-transitions',['Period',`Opening PV · ${report.currencyLabel}`,`Closing PV · ${report.currencyLabel}`],transitionRows,[1,2],[0],transitionRows.map(([period,openPv,closePv])=>[period.textContent??'',money(openPv),money(closePv)]));},true);
 refresh.onclick=()=>{if(!options.busy())void run(load);};
 return {async open(id:string){
   if(tradeId!==id){contractPolicy.value='';openingSnapshot.value='';if(opening?.tradeId!==id)opening=undefined;}
   tradeId=id;error.textContent='';
   try{await load();}
   catch(e){if(tradeId===id&&!detail){shelf.append(root);root.hidden=true;}throw e;}
   if(detail&&tradeId===id&&!mounted()){options.host().append(root);root.hidden=false;}
  },
  reset(){invalidate();clearView();tradeId=undefined;contractPolicy.value='';openingSnapshot.value='';shelf.append(root);root.hidden=true;},sync,
  refresh(){detail=undefined;invalidate();if(mounted())status.textContent='Financial context changed. Refresh settlement before continuing.';},
  async liveRefresh(_settled?:string){if(mounted())await load();},isOpen:mounted,unsaved:()=>false,
  revision:()=>mounted()?detail?.state.revision:undefined};
}
