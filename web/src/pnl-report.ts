import {words} from './lifecycle-text.js';
import {node,table,type Cells} from './risk-report-elements.js';
import {amountText} from './amount-display.js';
import {compareDecimalStrings} from './analytics-model.js';
import {currencyKey} from './currency-labels.js';
import {bridgeChart} from './pnl-bridge.js';
import {displayDate} from './market-view.js';
import {riskDeltaLabel,riskGammaLabel,volatilityDynamicsLabel} from './risk-report.js';
import {amount,commissionBridgePolicy,estimates,grossTranslationPolicy,isZero,quietPosition,unavailable,type Contribution,type Currency,type Endpoint,type GreekEffect,type Position,type Report,type ReportingCurrencyLine,type Total,type Values} from './pnl-model.js';

type Shown={instant:(at:string)=>string;currency:number;chooseCurrency:(index:number)=>void};
const currencyId=(c:Currency)=>currencyKey({code:c.code,...c.revision});
const section=(name:string,heading:string)=>{const part=node('section');part.className='pnl-section '+name;part.append(node('h3',heading));return part;};
const states:Record<string,string>={continuing:'Held',new:'New',closed:'Closed',cash_only:'Cash only'};
function coverage(values:Values){
 const prior=values.openingUnassessedDays??0,current=values.closingUnassessedDays??0;
 if(!Number.isSafeInteger(prior)||prior<0||!Number.isSafeInteger(current)||current<0||values.incomplete!==undefined&&values.incomplete!==(prior>0||current>0))
  throw Error('The P&L report returned inconsistent endpoint coverage.');
 const days=(count:number)=>`${count} unassessed ${count===1?'day':'days'}`;
 return prior||current?`incomplete: prior ${days(prior)}; current ${days(current)}`:'';
}
const reasons:Record<string,string>={finite_difference_unstable:'Estimate did not converge',closing_exact_price_unavailable:'No closing price',closing_volatility_unavailable:'No closing volatility'};
// A report attributes option volatility when it names its vega measure. A price-only report under surface-bound pricing names
// sticky strike, the fixed volatility dynamics of its price Greeks, and attributes no volatility.
const attributesVolatility=(report:Report)=>!!report.vegaMeasure;
const vegaHeading=(dynamics:string|null|undefined)=>dynamics==='sticky_moneyness_model_v1'?'Fixed-moneyness vega effect':dynamics==='sticky_strike_v1'?'Fixed-strike vega effect':'Vega effect';
// Whose calendar clock one calendar day was counted on.
const clockOwners:Record<string,(name:string|null)=>string>={prior_close_convention:name=>`of the prior date’s close convention, ${name}`,request:()=>'chosen for the prior date, a working snapshot'};
// A factor's name, which wraps in its cell so that the figures beside it stay in view.
const factorName=(label:string)=>{const name=node('span',label);name.className='pnl-factor-name';return name;};
// A Greek effect as a table cell: its amount, that it is unavailable, or its amount with what is missing from it.
function greek(effect:GreekEffect,unavailable='Unavailable',missing=(count:number)=>` · ${estimates(count)} unavailable`):string|HTMLElement{
 if(!effect.amount)return unavailable;
 if(!effect.unavailableEstimates)return amount(effect.amount);
 const cell=node('span');cell.append(amount(effect.amount),missing(effect.unavailableEstimates));return cell;
}

/** Draws one currency of a report. Every amount, price and estimate is the backend's; the page counts, orders, names and lays them out. */
export function drawReport(host:HTMLElement,report:Report,shown:Shown){
 if(!report.totals.length){
  host.append(node('p',comparedDates(report,shown)),node('p','No gross holdings or cash in this scope.'));
  if(report.reportingCurrency)host.append(reportingCurrencySection(report,shown));
  if(report.commissions)host.append(commissionsSection(report));
  return;
 }
 const total=report.totals[shown.currency]??report.totals[0],rows=report.positions.filter(p=>currencyId(p.values.economicPnl.currency)===currencyId(total.currency));
 host.append(hero(report,total,rows.length,shown),metrics(total.values));
 const lines=rows.flatMap(p=>(p.operatorLines??[]).map(line=>():Cells=>[
  holdingName(p),line.operatingDate,line.label,String(line.revision),amount(line.stated),amount(line.amount)]));
 if(lines.length){
  const part=section('pnl-operator','Operator-supplied amounts');
  part.append(node('p','The operator supplies each stated amount. These amounts are not estimated and are excluded from economic P&L. Change shows the difference from the opening balance.'),
   table(['Holding','Operating date','Item','Revision','Stated amount','Change'],lines));
  host.append(part);
 }
 host.append(factorsSection(report,total),bridgeSection(report,total),timeSection(report,total,shown),positionsSection(report,rows));
 if(report.reportingCurrency)host.append(reportingCurrencySection(report,shown));
 if(report.commissions)host.append(commissionsSection(report));
}

const totalErrors:Record<string,string>={fx_pnl_incomplete:'at least one position could not be translated.',fx_numeric_range:'the amounts exceed the range this report adds exactly.'};
const flowKinds:Record<string,string>={economic_cash:'Cash',non_earning_transfer:'Non-earning transfer',commission:'Commission payment'};
// What a rate converts: a holding's value or an unpaid fee balance at a report date, cash or a fee payment at its own date, a
// transfer at its own, or at a report date a value whose payments are discounted by calendar date.
const rateUses:Record<number,string>={1:'Value or unpaid fees at a report date',2:'Cash or fee payment',3:'Non-earning transfer',
 4:'Value discounted by calendar date, at a report date'};
const rateUse=(use:number)=>rateUses[use]??'Other';
// Why the backend could not translate a figure or read a rate, by its reason code.
const fxReasons:Record<string,string>={
 fx_rate_missing:'No FX rate is available for this currency and date at this knowledge cutoff.',
 fx_bundle_missing:'The selected FX source is not available for this date at this knowledge cutoff.',
 fx_fixing_missing:'The selected FX source has no final fixing for this date at this knowledge cutoff.',
 fx_table_coverage:'The selected FX table has no rate for this date.',
 fx_table_reference:'The FX table revision in force at this date and knowledge cutoff defines its currencies in other reference data than the reporting currency.',
 fx_carry_age:'The latest FX close before this date is too old to use.',
 fx_endpoint_anchor:'This report date does not fall on a scheduled FX close.',
 rate_coverage:'The interest-rate curves of the selected FX source do not cover this date.',
 discount_coverage:'The interest-rate curves of the selected FX source do not cover this date.',
 fx_value_basis:'The value of this holding is not on a basis this report translates.',
 fx_value_timing:'The payments of this holding are not all discounted on one stated time basis, so no single FX rate applies to its value.',
 fx_numeric_range:'The amounts exceed the range this report adds exactly.',
 pnl_incomplete_valuation:'The value of this holding in its own currency is incomplete.'};
const fxReason=(code:string|null|undefined)=>fxReasons[code??'']??'Unavailable';
// A line's amount, or that it is unavailable.
const line=(stated:ReportingCurrencyLine)=>stated.amount?amount(stated.amount):unavailable();
function reportingCurrencySection(report:Report,shown:Shown){
 const fx=report.reportingCurrency!;
 const ccy=fx.currencyLabel??fx.currency.code.toUpperCase();
 const part=section('pnl-reporting-fx',`Reporting currency consolidation (${ccy})`);
 part.append(node('p','Consolidated figures are translated by the backend using the selected FX source and knowledge cutoffs. Native currency results above remain unchanged.'));
 // A saved report keeps the figures it stored, whatever translation has replaced the one that produced them.
 if(fx.policy!==grossTranslationPolicy)part.append(node('p','The consolidated figures in this saved report were translated by an earlier method. Run the report again to translate them by the current one.'));
 // Opening FX rates corrected after the opening knowledge cutoff move the consolidated figure; the part they move is stated with
 // it. Commission payments are stated beside P&L and are no part of it. A line stated as zero is not drawn; one the backend
 // could not state is drawn as unavailable. A listed commission payment rests on the commission figures, so they are drawn
 // beside it even when they are zero.
 const stated=(own?:ReportingCurrencyLine)=>!!own&&(!own.amount||!isZero(own.amount)),correction=stated(fx.openingFxCorrection)?fx.openingFxCorrection!:null;
 const feeListed=!!fx.unconvertedPriorFlows?.some(f=>f.kind==='commission');
 const cards=node('div');cards.className='pnl-metrics';
 const card=(label:string,figure:HTMLElement)=>{const item=node('div');item.append(node('span',`${label} (${ccy})`),figure);cards.append(item);};
 if(fx.total)for(const [label,m] of [['Consolidated economic P&L',fx.total.economicPnl],['PV movement',fx.total.valueMovement],['Period cash',fx.total.cash],['Prior cash adjustment',fx.total.priorCash],['Non-earning transfers',fx.total.transfers]] as const)card(label,amount(m));
 else if(fx.totalError)part.append(node('p',`Consolidated total unavailable: ${totalErrors[fx.totalError]??'the translation is incomplete.'}`));
 if(correction)card(correction.amount?'Included: opening FX rates corrected since the opening':'Opening FX rate correction',line(correction));
 if(feeListed||stated(fx.commissions))card('Commission payments, not in P&L',line(fx.commissions));
 if(cards.childElementCount)part.append(cards);
 if(correction)part.append(node('p',correction.amount
  ?'FX rates for the opening date were corrected after the opening knowledge cutoff. The amount shown is the opening holdings at the corrected rates less the same holdings at the rates first known. It is part of the consolidated economic P&L, not an addition to it.'
  :'The part of the consolidated figures that a change in opening FX rates between the two knowledge cutoffs would explain cannot be stated for at least one opening holding. The translated positions show which.'));
 const book=(id:string)=>report.scope.books.find(b=>b.id===id)?.name??id;
 if(fx.positions.length){
  const each=fx.positions.some(p=>stated(p.openingFxCorrection)),paid=feeListed||fx.positions.some(p=>stated(p.commissions));
  part.append(node('h4',`Translated positions (${ccy})`),table(['Book','Opening','Closing','PV movement','Period cash','Economic P&L',...(paid?['Commissions']:[]),...(each?['Opening FX rate correction']:[]),'Status'],
   fx.positions.map(p=>{const own=[...(paid?[p.commissions?line(p.commissions):unavailable()]:[]),...(each?[p.openingFxCorrection?line(p.openingFxCorrection):unavailable()]:[])];return p.values
    ?[book(p.position.bookId),amount(p.values.openingValue),amount(p.values.closingValue),amount(p.values.valueMovement),amount(p.values.cash),amount(p.values.economicPnl),...own,'Translated']
    :[book(p.position.bookId),unavailable(),unavailable(),unavailable(),unavailable(),unavailable(),...own,fxReason(p.errorCode)];})));
 }
 if(fx.unconvertedPriorFlows?.length){
  part.append(node('h4',`Earlier cash with no FX rate (${fx.unconvertedPriorFlows.length})`),
   node('p','These amounts settled on or before the opening date and are the same at both knowledge cutoffs. Neither knowledge cutoff can read an FX rate for them, for the same reason and from the same FX source, so they add no prior cash adjustment to the consolidated figures and no correction to the commission payments.'),
   table(['Book','Type','Effective','Amount','Native currency','Why no rate was read'],
    fx.unconvertedPriorFlows.map(f=>[book(f.position.bookId),flowKinds[f.kind]??'Other',shown.instant(f.effectiveAt),amount(f.amount),f.nativeCurrencyLabel??f.amount.currency.code.toUpperCase(),fxReason(f.code)])));
 }
 const bridge=fx.commissionBridge;
 if(bridge?.rows.length&&bridge.policy!==commissionBridgePolicy){
  part.append(node('p','The fee balances in this saved report were translated by an earlier method and are not shown. Run the report again to see them.'));
 }else if(bridge?.rows.length){
  const native=(r:typeof bridge.rows[number])=>[book(r.bookId),r.nativeCurrencyLabel??r.nativeCurrency.code.toUpperCase()];
  const blanks=(count:number)=>Array.from({length:count},unavailable);
  part.append(node('h4',`Unpaid fees at the opening, as now known (${ccy})`),
   node('p','Opening unpaid as now known is opening unpaid, plus the correction of the opening FX rate, plus earlier fees and payments corrected since, each at the rate of its own date, plus the FX movement on those corrections from their dates to the opening.'),
   table(['Book','Native currency','Opening unpaid','Opening FX rate correction','Earlier fee and payment corrections','FX movement on those corrections','Opening unpaid as now known','Status'],
    bridge.rows.map(r=>r.values
     ?[...native(r),amount(r.values.openingUnpaid),amount(r.values.openingFxCorrection),amount(r.values.priorCorrections),amount(r.values.priorFxRemeasurement),amount(r.values.restatedOpeningUnpaid),'Translated']
     :[...native(r),...blanks(5),fxReason(r.errorCode)])),
   node('h4',`Unpaid fees over the period (${ccy})`),
   node('p','Closing unpaid is opening unpaid as now known, plus fees determined and reversed, less fees paid, each at the rate of its own date, plus the FX movement on the balance left unpaid between those dates, plus rounding. Rounding is the difference between rounding a balance once and rounding its parts.'),
   table(['Book','Native currency','Opening unpaid as now known','Fees determined','Fees reversed','Fees paid','FX movement on the unpaid balance','Rounding','Closing unpaid','Status'],
    bridge.rows.map(r=>r.values
     ?[...native(r),amount(r.values.restatedOpeningUnpaid),amount(r.values.periodDeterminations),amount(r.values.periodReversals),amount(r.values.periodPayments),amount(r.values.fxRemeasurement),amount(r.values.quantizationAdjustment),amount(r.values.closingUnpaid),'Translated']
     :[...native(r),...blanks(7),fxReason(r.errorCode)])),
   node('h4',`Paid fees (${ccy})`),
   node('p','Each payment is translated at the rate of its own date, so paid fees need a rate for every payment made. Opening paid as now known is opening paid, plus corrections of those rates, plus payments corrected since.'),
   table(['Book','Native currency','Opening paid','FX rate corrections','Payment corrections','Opening paid as now known','Closing paid','Status'],
    bridge.rows.map(r=>r.paid
     ?[...native(r),amount(r.paid.opening),amount(r.paid.fxCorrection),amount(r.paid.corrections),amount(r.paid.restatedOpening),amount(r.paid.closing),'Translated']
     :[...native(r),...blanks(5),fxReason(r.paidErrorCode)])));
 }
 if(fx.rates.length){
  const details=node('details');
  details.append(node('summary',`Applied FX rates (${fx.rates.length})`),table(['Source currency','Use','Factor (exact rational)','Legs'],
   fx.rates.map(r=>[
    r.queryCurrencyLabel??r.query.currency.code.toUpperCase(),
    rateUse(r.query.use),
    `${r.numerator} / ${r.denominator}`,
    r.legs.map(l=>l.kind==='fx_table'
     ?`${l.baseCurrencyLabel??l.baseCurrency?.code.toUpperCase()}/${l.quoteCurrencyLabel??l.quoteCurrency?.code.toUpperCase()}${l.inverse?' (inverse)':''} · table rev ${l.revision}`
     :`CIP curve${l.inverse?' (inverse)':''}`).join(' → '),
   ])));
  part.append(details);
 }
 if(fx.diagnostics.length){
  part.append(node('h4',`FX rates that could not be read (${fx.diagnostics.length})`),table(['Currency','Rate used for','Date','Knowledge cutoff','Reason'],
   fx.diagnostics.map(d=>[d.query.currency.code.toUpperCase(),rateUse(d.query.use),shown.instant(d.query.at),shown.instant(d.query.knownAt),fxReason(d.code)])));
 }
 return part;
}

function commissionsSection(report:Report){
 const fees=report.commissions!,part=section('pnl-commissions','Unpaid and paid fees');
 part.append(node('p','Fee balances and payments are separate from gross P&L. Closing unpaid equals opening unpaid plus the knowledge adjustment, determinations and reversals, less payments.'));
 if(!fees.openingComplete||!fees.closingComplete)part.append(node('p','Unassessed fees remain incomplete; the amounts below cover determined fees.'));
 const book=(id:string)=>report.scope.books.find(b=>b.id===id)?.name??id;
 part.append(table(['Book','Currency','Opening unpaid','Knowledge adjustment','Determinations','Reversals','Period paid','Closing unpaid','Opening paid','Closing paid'],
  fees.rows.map(r=>[book(r.bookId),r.currencyLabel??r.currency.code.toUpperCase(),...[r.openingUnpaid,r.priorKnowledgeAdjustment,r.periodDeterminations,r.periodReversals,r.periodPayments,r.closingUnpaid,r.openingPaid,r.closingPaid].map(amount)])));
 const states=[...fees.openingAssessments.map(a=>({...a,endpoint:'Opening'})),...fees.closingAssessments.map(a=>({...a,endpoint:'Closing'}))].filter(a=>a.state.status!=='determined');
 if(states.length)part.append(table(['Endpoint','Book','Trade','Commission','Status','Reason'],states.map(a=>[a.endpoint,book(a.bookId),a.tradeId,words(a.state.kind),words(a.state.status),words(a.state.reason??'')])))
 return part;
}

// The period a report compares. A recorded close reads as its business day, since its convention names its time of day; any
// other date reads as its instant. Two closes of one convention name it once; otherwise each close names its own.
function comparedDates(report:Report,shown:Shown){
 const {opening:from,closing:to}=report,day=(end:Endpoint)=>end.close?displayDate(end.close.businessDate):shown.instant(end.at);
 if(from.close&&to.close&&from.close.session===to.close.session)return `${from.close.name} · ${day(from)} → ${day(to)}`;
 const named=(end:Endpoint)=>end.close?`${end.close.name} · ${day(end)}`:day(end);
 return `${named(from)} → ${named(to)}`;
}

function hero(report:Report,total:Total,rows:number,shown:Shown){
 const top=node('div'),result=node('div'),period=node('div');top.className='pnl-hero';period.className='pnl-period';
 result.append(node('p','Economic P&L'),amount(total.values.economicPnl),node('small',total.currencyLabel??total.currency.code.toUpperCase()));
 if(coverage(total.values))result.append(node('p',coverage(total.values)));
 period.append(node('span',report.scope.books.map(b=>b.name).join(' · ')+' · '+report.scope.tradeSelection),node('strong',comparedDates(report,shown)),
  node('span',rows===1?'1 holding or cash item':`${rows} holdings and cash items`));
 if(report.volatilityDynamics)period.append(node('span',`Option volatility dynamics · ${volatilityDynamicsLabel(report.volatilityDynamics)}`));
 if(report.opening.context.knownAt===report.closing.context.knownAt)period.append(node('span',`Known as of ${shown.instant(report.opening.context.knownAt)}`));
 else period.append(node('span',`Prior known as of ${shown.instant(report.opening.context.knownAt)}`),node('span',`Current known as of ${shown.instant(report.closing.context.knownAt)}`));
 top.append(result,period);
 if(report.totals.length>1){
  const chooser=node('select');chooser.setAttribute('aria-label','Report currency');
  for(const [n,t] of report.totals.entries())chooser.add(new Option(t.currencyLabel??t.currency.code.toUpperCase(),String(n),false,t===total));
  chooser.onchange=()=>shown.chooseCurrency(Number(chooser.value));top.append(chooser);
 }
 return top;
}

function metrics(values:Values){
 const cards=node('div');cards.className='pnl-metrics';
 // Commissions paid are stated beside P&L and are no part of it (D496).
 for(const [label,money] of [['PV movement',values.valueMovement],['Period cash',values.cash],['Available Greek effects',values.explained],['Residual',values.residual],
  ...(values.operatorSupplied?[['Operator supplied, outside economic P&L',values.operatorSupplied] as const]:[]),
  ...(values.commissions?[['Commission payments, not in P&L',values.commissions] as const]:[])] as const){
  const card=node('div');card.append(node('span',label),money?amount(money):unavailable());cards.append(card);
 }
 return cards;
}

// What moved: each price factor these holdings are priced on, its two prices and what its opening delta and gamma explain.
function factorsSection(report:Report,total:Total){
 const part=section('pnl-factors','What moved'),named=new Map(report.factors.map(f=>[f.axis,f]));
 const deltaHead=riskDeltaLabel(report.volatilityDynamics)+' effect',gammaHead=riskGammaLabel(report.volatilityDynamics)+' effect';
 if(!total.factorEffects.length&&!total.volatilityFactorEffects?.length&&!total.rateFactorEffects?.length){part.append(node('p','No holding in this currency is priced on a market factor.'));return part;}
 if(total.factorEffects.length)part.append(table(['Factor','Opening','Closing','Change',deltaHead,gammaHead],total.factorEffects.map(effect=>{
  const factor=named.get(effect.axis);if(!factor)throw Error('The backend P&L result is incomplete.');
  const price=(value:string)=>amountText(value,'price',factor.priceTick)+' '+(factor.unitLabel??`${factor.unit.currency.code}/${factor.unit.quantity.code}`);
  return [factorName(factor.label),price(factor.opening.price),factor.closing?price(factor.closing.price):reasons.closing_exact_price_unavailable,factor.change?price(factor.change.price):'—',
   greek(effect.delta),greek(effect.gamma)];
 })));
 if(report.volatilityFactors?.length&&total.volatilityFactorEffects?.length){
  const volNamed=new Map(report.volatilityFactors.map(f=>[f.axis,f]));
  const vol=(value:string)=>amountText(value,'factor');
  part.append(node('h4','Option volatility'),table(['Option series','Opening vol (decimal)','Closing vol (decimal)','Smile slide (decimal)','Effective vol change (decimal)',vegaHeading(report.volatilityDynamics)],
   total.volatilityFactorEffects.map(effect=>{
    const factor=volNamed.get(effect.axis);if(!factor)throw Error('The backend P&L result is incomplete.');
    return [factorName(factor.label),vol(factor.opening.volatility),
     factor.closing?vol(factor.closing.volatility):reasons[factor.unavailableReason??'']??reasons.closing_volatility_unavailable,
     factor.smileSlide?vol(factor.smileSlide):'—',factor.change?vol(factor.change.volatility):'—',greek(effect.vega)];
   })));
 }
 if(report.rateFactors?.length&&total.rateFactorEffects?.length){
  const namedRates=new Map(report.rateFactors.map(f=>[f.axis,f]));
  part.append(node('h4','Parallel yield curves'),table(['Yield curve','Bump (basis points)','Parallel change (decimal annual rate)','Rho per +1 bp','Rho effect'],total.rateFactorEffects.map(effect=>{
   const factor=namedRates.get(effect.axis);if(!factor)throw Error('The backend P&L result is incomplete.');
   return [factor.label,factor.bump.basisPoints,factor.change??factor.unavailableReason??'Unavailable',greek(effect.rhoPerBasisPoint),greek(effect.rho)];
  })));
 }
 return part;
}

function bridgeSection(report:Report,total:Total){
 const part=section('pnl-bridge','What drove the result');part.append(node('p',report.policies.coverage));
 if(total.greekCoverage==='partial'){
  // Of this currency's own factors, how many have no closing price (and, when it attributes option volatility, no closing volatility).
  const closed=new Set(report.factors.filter(f=>f.closing).map(f=>f.axis)),unpriced=total.factorEffects.filter(effect=>!closed.has(effect.axis)).length;
  const closedVol=new Set((report.volatilityFactors??[]).filter(f=>f.closing).map(f=>f.axis)),unpricedVol=(total.volatilityFactorEffects??[]).filter(effect=>!closedVol.has(effect.axis)).length;
  const volatility=attributesVolatility(report),missing=[...(unpriced||!volatility?[`${unpriced} ${unpriced===1?'factor':'factors'} without a closing price`]:[]),
   ...(unpricedVol?[`${unpricedVol} option series without a closing volatility`]:[])];
  part.append(node('p',`Partial ${volatility?'price- and volatility-Greek':'price-Greek'} coverage · ${missing.join(' · ')}${missing.length?' · ':''}`+
   `${estimates(total.values.unavailableEstimates)} unavailable. Their effects remain in Residual.`));
 }
 try{
  const legend=node('p',attributesVolatility(report)?'Solid bars are opening price and volatility Greeks and cash. The hollow bar is the residual they do not explain. The last bar is the result.'
   :'Solid bars are opening price Greeks and cash. The hollow bar is the residual they do not explain. The last bar is the result.');legend.className='pnl-legend';
  part.append(bridgeChart(total.bridge,total.values.economicPnl),legend);
 }catch{part.append(node('p','The bridge cannot be plotted at this scale. Exact values remain available below.'));}
 const exact=node('details'),inResidual=(count:number)=>` · ${estimates(count)} unavailable, in Residual`;
 exact.append(node('summary','Exact reconciliation'),table(['Contribution','Amount'],[
  ...total.bridge.map((s):Cells=>[s.label,greek(s,`Unavailable · ${estimates(s.unavailableEstimates)}, in Residual`,inResidual)]),['Economic P&L',amount(total.values.economicPnl)]]));
 part.append(exact);return part;
}

function timeSection(report:Report,total:Total,shown:Shown){
 const mode=report.policies.timeModes.find(m=>m.id===report.time.mode);if(!mode)throw Error('The backend P&L result is incomplete.');
 const part=section('pnl-time',mode.label);
 if(report.time.status==='complete'){
  const value=report.time.totals?.find(t=>currencyId(t.currency)===currencyId(total.currency));
  part.append(value?amount(value.value):node('span','No opening exposure in this currency.'));
 }else part.append(node('p','Time effect unavailable for the complete opening scope.'));
 part.append(node('p','Frozen opening markets and knowledge. This diagnostic is separate from the period reconciliation.'));
 const counted=report.time.clock;
 if(counted){
  const owner=clockOwners[counted.source];if(!owner)throw Error('The backend P&L result is incomplete.');
  // A rule's code is a name: where it does not say what the clock is, what the clock is follows it.
  const clock=counted.rule.code===counted.zone?counted.zone:`${counted.rule.code} (${counted.zone})`;
  part.append(node('p',`One calendar day is counted on ${clock}, the calendar clock ${owner(counted.name)}.`));
 }
 for(const p of report.time.partitions)part.append(node('small',p.status==='complete'?`Value at ${shown.instant(p.clock.at)}${p.clock.calendar?' · '+p.clock.calendar.zone:''}`:p.detail??'This part of the scope has no time effect.'));
 return part;
}

type SortKey='openingValue'|'closingValue'|'cash'|'commissions'|'economicPnl'|'explained'|'residual';
const columns=(hasVol:boolean):[string,SortKey|null][]=>[['Holding',null],['Book',null],['Priced on',null],['Status',null],['Opening PV','openingValue'],['Closing PV','closingValue'],['Cash','cash'],['Commissions','commissions'],
 ['P&L','economicPnl'],[hasVol?'Price & vol Greeks':'Price Greeks','explained'],['Residual','residual']];
const pageSize=100;
const holdingName=(p:Position)=>p.tradeReference&&p.instrumentReference?`${p.tradeReference} · ${p.instrumentReference}`:'Ledger cash';

// Holdings and cash of one currency. A holding whose value did not move and that paid or earned nothing is counted and listed on
// request; a holding's estimates open in a row of their own beneath it. Ledger cash of a trade held at neither close has no reference.
function positionsSection(report:Report,all:Position[]){
 const part=section('pnl-positions','Positions & cash'),wrap=node('div'),grid=node('table'),header=node('thead'),head=node('tr'),body=node('tbody'),toggle=node('button');
 const paging=node('div'),previous=node('button','Previous rows'),next=node('button','Next rows'),range=node('span');
 const books=new Map(report.scope.books.map(b=>[b.id,b.name]));
 const factors=new Map([...report.factors.map(f=>[f.axis,f.label] as const),...(report.volatilityFactors??[]).map(f=>[f.axis,f.label] as const)]);
 const still=quietPosition,quiet=all.filter(still).length;
 // Commission payments sit only on a commission's own cash row, so their column shows when this currency has one (D496).
 const paid=all.some(p=>p.values.commissions&&!isZero(p.values.commissions)),shownColumns=columns(attributesVolatility(report)).filter(([,key])=>key!=='commissions'||paid);
 const name=holdingName,identity=(p:Position)=>p.position.tradeId+'/'+p.position.bindingId;
 const pricedOn=(axes:string[],between:string)=>factorName(axes.map(axis=>factors.get(axis)??axis).join(between));
 let sort:{key:SortKey;descending:boolean}|undefined,quietShown=false,page=0;const open=new Set<string>();
 // A column that sorts has a button. The headings are built once, so the keyboard stays on a button when the rows are drawn again.
 const sorted=new Map<SortKey,HTMLElement>();
 for(const [label,key] of shownColumns){
  const cell=node('th');head.append(cell);if(!key){cell.textContent=label;continue;}
  const control=node('button',label);control.type='button';control.className='pnl-sort';
  control.onclick=()=>{sort=sort?.key===key?{key,descending:!sort.descending}:{key,descending:true};page=0;draw();};
  cell.append(control);sorted.set(key,cell);
 }
 function detail(p:Position){
  const row=node('tr'),cell=node('td');row.className='pnl-detail';cell.colSpan=shownColumns.length;
  if(p.contributions.length)cell.append(table(['Greek','Factor','Contribution'],p.contributions.map((c:Contribution):Cells=>[c.label,pricedOn(c.axes,' × '),c.amount?amount(c.amount):reasons[c.unavailableReason??'']??'Unavailable'])));
  const missing=([['Opening',p.openingMissingAssessments],['Closing',p.closingMissingAssessments]] as const)
   .flatMap(([endpoint,assessments])=>(assessments??[]).map(a=>[endpoint,String(a.sourceSlot+1),a.day,`${words(a.owner)} ${a.ownerOrdinal+1}`,words(a.reason)]));
  if(missing.length)cell.append(table(['Endpoint','Source side','Gas day','Assessment owner','Reason'],missing));
  row.append(cell);return row;
 }
 // What a holding's opening Greeks explain: nothing to show when none of its estimates is available, and a mark when some are missing.
 function explained(p:Position){
  if(!p.values.explained)return unavailable();
  const cell=node('span');cell.append(amount(p.values.explained));
  if(p.values.unavailableEstimates){
   const mark=node('span',' · partial');mark.className='pnl-partial';mark.title=`${estimates(p.values.unavailableEstimates)} unavailable, in Residual`;cell.append(mark);
  }
  return cell;
 }
 function draw(){
  const listed=all.filter(p=>quietShown||!still(p));
  if(sort){
   // A holding with no amount in the sorted column comes last either way.
   const {key,descending}=sort,figure=(p:Position)=>p.values[key]?.amount;
   listed.sort((a,b)=>{const x=figure(a),y=figure(b);return x===undefined||y===undefined?Number(x===undefined)-Number(y===undefined):compareDecimalStrings(x,y)*(descending?-1:1);});
  }
  page=Math.max(0,Math.min(page,Math.ceil(listed.length/pageSize)-1));
  for(const [key,cell] of sorted)cell.setAttribute('aria-sort',sort?.key===key?(sort.descending?'descending':'ascending'):'none');
  // The rows are drawn again; the keyboard returns to the holding it was on.
  const focused=body.contains(document.activeElement)?(document.activeElement as HTMLElement).dataset.holding:undefined;
  body.replaceChildren();
  for(const p of listed.slice(page*pageSize,(page+1)*pageSize)){
   const row=node('tr'),id=identity(p),priced=[...new Set(p.contributions.flatMap(c=>c.axes))];
   let holding:string|HTMLElement=name(p);
   if(p.contributions.length||p.openingMissingAssessments?.length||p.closingMissingAssessments?.length){
    const control=node('button',name(p));control.type='button';control.className='pnl-holding';control.dataset.holding=id;control.setAttribute('aria-expanded',String(open.has(id)));
    control.onclick=()=>{if(!open.delete(id))open.add(id);draw();};holding=control;
   }
   for(const value of [holding,books.get(p.position.bookId)??'—',priced.length?pricedOn(priced,', '):'—',[states[p.state]??p.state,coverage(p.values)].filter(Boolean).join(' · '),amount(p.values.openingValue),
    amount(p.values.closingValue),amount(p.values.cash),...(paid?[p.values.commissions?amount(p.values.commissions):'—']:[]),amount(p.values.economicPnl),explained(p),amount(p.values.residual)]){const cell=node('td');cell.append(value);row.append(cell);}
   body.append(row);if(open.has(id))body.append(detail(p));
  }
  if(focused)[...body.querySelectorAll<HTMLElement>('.pnl-holding')].find(control=>control.dataset.holding===focused)?.focus();
  toggle.hidden=!quiet;toggle.textContent=`${quietShown?'Hide':'Show'} ${quiet} ${quiet===1?'holding':'holdings'} with no P&L`;
  // A paging control that does not apply is hidden rather than disabled: the application re-enables every control when an action ends.
  paging.hidden=listed.length<=pageSize;previous.hidden=page===0;next.hidden=(page+1)*pageSize>=listed.length;
  range.textContent=`Rows ${page*pageSize+1}–${Math.min(listed.length,(page+1)*pageSize)} of ${listed.length}`;
 }
 toggle.type=previous.type=next.type='button';toggle.className='text-button';previous.className=next.className='secondary';
 toggle.onclick=()=>{quietShown=!quietShown;page=0;draw();};previous.onclick=()=>{page--;draw();};next.onclick=()=>{page++;draw();};
 wrap.className='table-wrap';paging.className='actions';paging.append(previous,range,next);header.append(head);grid.append(header,body);wrap.append(grid,paging);part.append(toggle,wrap);draw();
 return part;
}
