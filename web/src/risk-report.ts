import {displayName,friendly} from './market-view.js';
import {displayPaymentDate} from './payment-date.js';
import {fxBumpConventionLabel} from './display-labels.js';
import type {SwingRiskSample} from './risk-report-elements.js';
import type {MonteCarloView} from './monte-carlo-risk.js';
import type {ProjectionPolicyReceipt} from './projection-policy.js';
import type {ValuationReason} from './valuation-status.js';
import type {JointReport} from './joint-risk.js';
import type {HistoricalView} from './historical-risk.js';
import type {ParametricView} from './parametric-risk.js';

export type RiskAmounts={base:string;up:string;down:string;upPnl:string;downPnl:string;delta:string;gamma:string};
export type RiskValues=RiskAmounts&{display:RiskAmounts;currency:string;currencyReference:import('./desk-model.js').Reference;deltaUnit:string;gammaUnit:string};
export type RiskTotal={bookId:string;book:string;measure:string;measureLabel:string;values:RiskValues};
/**
 * A shocked factor as a report states it: the catalog's target, by its id and label, in its own price unit, with the curves it belongs to
 * and, for a contract quote, the delivery period it covers.
 */
export type RiskFactor={id:string;label:string;coordinate:string;kind:string;unit:string;priceUnit:import('./financial-provenance.js').PriceUnitReference;curves:string[];deliveryFrom:string|null;deliveryTo:string|null};
/** A position a run leaves out because its base close cannot value it (D220), with the book it is held in. */
export type ExcludedPosition={tradeId:string;bindingId:string;bookId:string;tradeReference:string;instrumentType:string;reason:ValuationReason};
/** A holding's results under one factor: a position is named by its trade and binding. */
export type RiskPosition={valuationId?:string;tradeId:string;bindingId:string;bookId:string;book:string;tradeReference:string;instrumentReference:string;instrumentType:string;
  measure:string;measureLabel:string;values:RiskValues;swingRights?:Record<'base'|'up'|'down',SwingRiskSample[]>};

/** The option valuation a run's request selected, as the run states it among its inputs. */
export type OptionValuationPolicy={observationRole:string;numericalPolicy:string;scenarioPolicy:string;calibrationFallback:string;
  /** The model of European series, where the policy names one; the other model members govern American series. */
  european?:{numericalPolicy:string;calibrationFallback:string}|null};
export type PricerCallWork={unitPricerCalls:number;preparationUnitPricerCalls?:number;totalUnitPricerCalls?:number};
export function validPricerCalls(work:PricerCallWork){
 const count=(n:unknown)=>typeof n==='number'&&Number.isSafeInteger(n)&&n>=0;
 return !!work&&count(work.unitPricerCalls)&&(
  !('totalUnitPricerCalls' in work)&&!('preparationUnitPricerCalls' in work)||
  count(work.totalUnitPricerCalls)&&count(work.preparationUnitPricerCalls));
}
export function requirePricerCalls(work:PricerCallWork){
 if(!validPricerCalls(work))throw Error('The risk work receipt has incomplete pricer call counts.');
}
export function pricerCallText(work:PricerCallWork,label=''){
 requirePricerCalls(work);
 const calls=work.totalUnitPricerCalls??work.unitPricerCalls;
 return `${calls}${label?' '+label:''}${work.preparationUnitPricerCalls?' ('+work.preparationUnitPricerCalls+' in preparation)':''}`;
}
export type RiskWorkReport={heldInstruments:number;work:PricerCallWork&{positionCount:number;uniqueValuations:number;scenarioCount:number;preparationScenarioCount:number;rebuiltCurveNodes:number;reusedCurveNodes:number;repeatedInstrumentReferences:number;quantityApplications:number};connectedScenarios:{definitions:{revisionId:string};work:{evaluatedNodes:number;reusedReads:number;affectedNodes:number;traversedAffectedEdges:number};preparation:{sourceCompilations:number;declaredSourceNodes:number}}[]};
/**
 * A portfolio risk report: each factor's results by book and by holding, and the positions the run leaves out. An earlier job's
 * result can lack its list of those positions, which is refused when it is shown, never read as leaving out none.
 */
type ReportBase=RiskWorkReport&{priceSettings?:{factors:import('./risk-settings-receipts.js').PriceRiskReceipt[]};volatilitySettings?:{factors:import('./risk-settings-receipts.js').VolatilityRiskReceipt[]};unassessedDays?:number;incomplete?:boolean;projectionPolicies:ProjectionPolicyReceipt[];displayPolicy:unknown;scenario:{depth:number;isBase:boolean};context:{contextId:string};snapshotId:string;tradeIds?:string[]|null;
  detail?:string;inputs?:{positions:{tradeId:string;bindingId:string;bookId:string;measure:string;instrumentId?:string;revision?:number;
    definitionRevisionId?:string;instrumentType?:string;valuationId?:string;tradeReference?:string;instrumentReference?:string}[];markets:{definitions:{revisionId:string}}[];pricingPolicy?:{futuresOptions?:Partial<OptionValuationPolicy>|null}};
  excludedPositions?:ExcludedPosition[];scenarioPolicy?:string|null;volatilityDynamics?:string|null;deltaMeasure?:string|null;gammaMeasure?:string|null;mixedGammaMeasure?:string|null;optionCalibrations?:unknown[]};
export function volatilityDynamicsLabel(dynamics:string):string{
 if(dynamics==='sticky_moneyness_model_v1')return 'Sticky moneyness (model v1)';
 if(dynamics==='sticky_strike_v1')return 'Sticky strike (v1)';
 throw Error(`Unsupported option volatility dynamics '${dynamics}'.`);
}
export function riskDeltaLabel(dynamics?:string|null):string{
 if(dynamics==null||dynamics==='')return 'Delta';
 if(dynamics==='sticky_moneyness_model_v1')return 'Sticky-moneyness delta';
 if(dynamics==='sticky_strike_v1')return 'Sticky-strike delta';
 throw Error(`Unsupported option volatility dynamics '${dynamics}'.`);
}
export function riskGammaLabel(dynamics?:string|null):string{
 if(dynamics==null||dynamics==='')return 'Gamma';
 if(dynamics==='sticky_moneyness_model_v1')return 'Sticky-moneyness gamma';
 if(dynamics==='sticky_strike_v1')return 'Sticky-strike gamma';
 throw Error(`Unsupported option volatility dynamics '${dynamics}'.`);
}
export function riskMixedGammaLabel(dynamics?:string|null):string{
 if(dynamics==null||dynamics==='')return 'Cross-gamma';
 if(dynamics==='sticky_moneyness_model_v1')return 'Sticky-moneyness cross-gamma';
 if(dynamics==='sticky_strike_v1')return 'Sticky-strike cross-gamma';
 throw Error(`Unsupported option volatility dynamics '${dynamics}'.`);
}
export function validateDynamicsMeasures(report:Pick<ReportBase,'volatilityDynamics'|'deltaMeasure'|'gammaMeasure'|'mixedGammaMeasure'>):void{
 const d=report.volatilityDynamics??null;
 if(d!==null)volatilityDynamicsLabel(d);
 const expected=d==='sticky_moneyness_model_v1'
  ?{delta:'sticky_moneyness_delta',gamma:'sticky_moneyness_gamma',mixed:'sticky_moneyness_mixed_gamma'}
  :d==='sticky_strike_v1'
   ?{delta:'sticky_strike_delta',gamma:'sticky_strike_gamma',mixed:'sticky_strike_mixed_gamma'}
   :{delta:'delta',gamma:'gamma',mixed:'mixed_gamma'};
 if(report.deltaMeasure&&report.deltaMeasure!==expected.delta||
    report.gammaMeasure&&report.gammaMeasure!==expected.gamma||
    report.mixedGammaMeasure&&report.mixedGammaMeasure!==expected.mixed)
  throw Error('The risk report Greek measures do not match its option volatility dynamics.');
}
export type RiskFactorResult={factor:RiskFactor;bump:string;totals:RiskTotal[];positions:RiskPosition[]};
export type VolRiskAmounts={base:string;up:string;down:string;upPnl:string;downPnl:string;vega?:string;relativeVega?:string;sensitivity?:string};
export type VolRiskValues=VolRiskAmounts&{display:VolRiskAmounts;currency:string;currencyReference:import('./desk-model.js').Reference;vegaUnit?:string;relativeVegaUnit?:string;sensitivityUnit?:string};
export type VolRiskTotal={unassessedDays?:number;incomplete?:boolean;bookId:string;book:string;measure:string;measureLabel:string;values:VolRiskValues};
export type VolRiskPosition={unassessedDays?:number;incomplete?:boolean;tradeId:string;bindingId:string;bookId:string;book:string;tradeReference:string;instrumentReference:string;instrumentType:string;
  measure:string;measureLabel:string;values:VolRiskValues;calibrationMode?:string};
export type VolRiskSliceInfo={expiryAt:string;underlyingCode:string;label:string};
export type VolRiskFactorResult={
 id:string;kind?:'listed_surface'|'curve_vol';label:string;
 target:{definitionRevisionId:string;kind?:'curve_vol';curve?:string;bucketMonth?:string;product?:{referenceCatalogId:string;referenceRevisionId:string;code:string};slice?:{expiryAt:string;underlyingCode:string}};
 surfaceRevisionId:string;productCode?:string|null;productName?:string|null;
 curveCode?:string|null;curveName?:string|null;bucketMonth?:string|null;bucketLabel?:string|null;
 slice?:VolRiskSliceInfo|null;
 basis:'absolute'|'relative'|'model_parameter';measure:string;measureLabel?:string;
 modelParameter?:string|null;modelParameterLabel?:string|null;
 bump:string;bumpConvention:string;
 totals:VolRiskTotal[];positions:VolRiskPosition[];
};
export function volFactorScopeLabel(f:Pick<VolRiskFactorResult,'kind'|'slice'|'bucketMonth'|'bucketLabel'>):string{
 if(f.kind==='curve_vol')return f.bucketLabel??f.bucketMonth??'Whole curve';
 return f.slice?.label??'Whole surface';
}
export function volFactorKindLabel(f:Pick<VolRiskFactorResult,'basis'|'measure'|'measureLabel'|'modelParameter'|'modelParameterLabel'>):string{
 if(f.basis==='model_parameter'){
  const param=f.modelParameterLabel??(f.modelParameter?`Parameter ${f.modelParameter}`:'Model parameter');
  return f.measureLabel?`${param} (${f.measureLabel})`:param;
 }
 return f.basis==='relative'?'Parallel relative (relative vega)':'Parallel absolute (vega)';
}
export function volFactorMeasureLabel(f:Pick<VolRiskFactorResult,'basis'|'measure'|'measureLabel'>):string{
 if(f.measureLabel)return f.measureLabel;
 if(f.basis==='relative')return 'Relative vega';
 if(f.basis==='absolute')return 'Vega';
 return f.measure;
}
export type ReportingCurrencyFxSensValues={base:string;up:string;down:string;upPnl:string;downPnl:string;delta:string;gamma:string;
 display:{base:string;up:string;down:string;upPnl:string;downPnl:string;delta:string;gamma:string}};
export type ReportingCurrencyRisk={
 currency:{code:string;revision:{catalogId:string;revisionId:string}};
 currencyLabel:string;tableId:string;tableRevision:number;tableCode:string;tableName?:string;numericalPolicy:string;
 measures:{measure:string;measureLabel:string;portfolioTotal:string|null;portfolioTotalDisplay:string|null;portfolioUnavailableReason:string|null;
  books:{bookId:string;book:string;total:string|null;display:string|null;unavailableReason:string|null}[];
  fxSensitivities:{baseCurrency:string;quoteCurrency:string;pair:string;bump:string;convention:string;
   portfolio:ReportingCurrencyFxSensValues|null;
   books:{bookId:string;book:string;values:ReportingCurrencyFxSensValues|null;unavailableReason:string|null}[];
   unavailableReason:string|null}[];
 }[];
};
export type NativeFxRiskTotal={unassessedDays:number;incomplete:boolean;measure:string;measureLabel:string;bookId:string;book:string;currency:string;
 currencyReference:{code:string;revision:{catalogId:string;revisionId:string}};
 values:ReportingCurrencyFxSensValues};
export type NativeFxRiskFactor={baseCurrency:string;quoteCurrency:string;pair:string;bump:string;convention:string;
 valueDate?:string|null;sourceCode?:string|null;unavailableReason:string|null;totals:NativeFxRiskTotal[]};
export type RiskSensitivityReport=ReportBase&{monteCarlo?:undefined;joint?:undefined;parametric?:undefined;historical?:undefined;factors:RiskFactorResult[];volatilityFactors?:VolRiskFactorResult[];reportingCurrencyRisk?:ReportingCurrencyRisk|null;fxRisk?:NativeFxRiskFactor[]|null};
export type RiskReport=RiskSensitivityReport|(ReportBase&{monteCarlo?:undefined;joint:JointReport;parametric?:undefined;historical?:undefined;factors?:never;volatilityFactors?:never;reportingCurrencyRisk?:never;fxRisk?:never})|(ReportBase&{monteCarlo?:undefined;parametric:ParametricView;joint?:undefined;historical?:undefined;factors?:never;volatilityFactors?:never;reportingCurrencyRisk?:never;fxRisk?:never})|(ReportBase&{monteCarlo?:undefined;historical:HistoricalView;parametric?:undefined;joint?:undefined;factors?:never;volatilityFactors?:never;reportingCurrencyRisk?:never;fxRisk?:never})|(ReportBase&{monteCarlo:MonteCarloView;historical?:undefined;parametric?:undefined;joint?:undefined;factors?:never;volatilityFactors?:never;reportingCurrencyRisk?:never;fxRisk?:never});
export function renderNativeFxRisk(factors:readonly NativeFxRiskFactor[]){
 const mk=<K extends keyof HTMLElementTagNameMap>(tag:K,text?:string,cls?:string)=>{const n=document.createElement(tag);if(text!==undefined)n.textContent=text;if(cls)n.className=cls;return n;};
 const makeTable=(headers:string[],rows:string[][])=>{
  const t=mk('table'),thead=mk('thead'),hr=mk('tr'),tbody=mk('tbody');
  for(const h of headers)hr.append(mk('th',h));thead.append(hr);
  for(const row of rows){const tr=mk('tr');for(const cell of row)tr.append(mk('td',cell));tbody.append(tr);}
  t.append(thead,tbody);return t;
 };
 const section=mk('section',undefined,'risk-native-fx card');
 section.append(mk('h3','FX rate sensitivity (native currency)'),
  mk('p','Symmetric up/down FX scenario repricing in each book’s native valuation currency.'));
 for(const f of factors){
  const basis=fxBumpConventionLabel(f.convention);
  const scope=[f.valueDate?`value date ${displayPaymentDate(f.valueDate)}`:null,f.sourceCode?`table ${displayName(f.sourceCode)}`:null].filter(Boolean).join(' · ');
  section.append(mk('h4',`${f.pair} · ±${f.bump} (${basis})${scope?` · ${scope}`:''}`));
  if(f.unavailableReason){
   section.append(mk('p',`Unavailable: ${f.unavailableReason}`));
   continue;
  }
  if(!f.totals.length){
   section.append(mk('p','This FX shock moves no book measure.'));
   continue;
  }
  section.append(makeTable(['Book','Measure','Currency','Base PV','Up P&L','Down P&L','FX Delta','FX Gamma'],
   f.totals.map(t=>[t.book,t.measureLabel,t.currency,t.values.display.base,t.values.display.upPnl,t.values.display.downPnl,t.values.display.delta,t.values.display.gamma])));
 }
 return section;
}
export function renderReportingCurrencyRisk(fx:ReportingCurrencyRisk){
 const mk=<K extends keyof HTMLElementTagNameMap>(tag:K,text?:string,cls?:string)=>{const n=document.createElement(tag);if(text!==undefined)n.textContent=text;if(cls)n.className=cls;return n;};
 const makeTable=(headers:string[],rows:string[][])=>{
  const t=mk('table'),thead=mk('thead'),hr=mk('tr'),tbody=mk('tbody');
  for(const h of headers)hr.append(mk('th',h));thead.append(hr);
  for(const row of rows){const tr=mk('tr');for(const cell of row)tr.append(mk('td',cell));tbody.append(tr);}
  t.append(thead,tbody);return t;
 };
 const section=mk('section',undefined,'risk-reporting-fx card');
 const tableLabel=fx.tableName??friendly(fx.tableCode);
 section.append(mk('h3',`Reporting currency risk (${fx.currencyLabel})`),
  mk('p',`FX table ${tableLabel} (revision ${fx.tableRevision}). FX Delta and FX Gamma come from symmetric up/down scenario repricing.`));
 for(const m of fx.measures){
  section.append(mk('h4',m.measureLabel),
   mk('p',m.portfolioTotalDisplay!==null?`Portfolio total: ${m.portfolioTotalDisplay} ${fx.currencyLabel}`:`Portfolio total unavailable: ${m.portfolioUnavailableReason??'Missing FX coverage'}`));
  if(m.books.length){
   section.append(makeTable(['Book',`Total (${fx.currencyLabel})`,'Status'],
    m.books.map(b=>[b.book,b.display??'Unavailable',b.unavailableReason??'Translated'])));
  }
  if(m.fxSensitivities.length){
   section.append(makeTable(['FX pair','Bump',`Up P&L (${fx.currencyLabel})`,`Down P&L (${fx.currencyLabel})`,'FX Delta','FX Gamma','Status'],
    m.fxSensitivities.map(s=>s.portfolio
     ?[s.pair,`±${s.bump}`,s.portfolio.display.upPnl,s.portfolio.display.downPnl,s.portfolio.display.delta,s.portfolio.display.gamma,'Calculated']
     :[s.pair,`±${s.bump}`,'Unavailable','Unavailable','Unavailable','Unavailable',s.unavailableReason??'Unavailable'])));
  }
 }
 return section;
}
export function sensitivityFactors(report:{factors?:RiskFactorResult[];joint?:unknown;parametric?:unknown;historical?:unknown;monteCarlo?:unknown}):RiskFactorResult[]{
 if(report.monteCarlo||report.joint||report.parametric||report.historical||!Array.isArray(report.factors))throw Error('This report is not an independent sensitivity report. Open its complete scenario, Greek or statistical report.');
 return report.factors;
}
export function sensitivityVolatilityFactors(report:{volatilityFactors?:VolRiskFactorResult[];joint?:unknown;parametric?:unknown;historical?:unknown;monteCarlo?:unknown}):VolRiskFactorResult[]{
 if(report.monteCarlo||report.joint||report.parametric||report.historical)throw Error('This report is not an independent sensitivity report. Open its complete scenario, Greek or statistical report.');
 if(report.volatilityFactors===undefined)return [];
 if(!Array.isArray(report.volatilityFactors))throw Error('The report states volatility factors in an unsupported shape.');
 return report.volatilityFactors;
}
export function riskWorkDetails(report:RiskWorkReport){
  return [
    `Materialization · ${report.work.rebuiltCurveNodes} curve nodes evaluated · ${report.work.reusedCurveNodes} reused.`,
    ...report.connectedScenarios.map((m,i)=>`Connected market ${i+1} · ${m.work.evaluatedNodes} graph nodes evaluated · ${m.work.reusedReads} reused reads · ${m.work.affectedNodes} affected nodes · ${m.work.traversedAffectedEdges} affected edges traversed · ${m.preparation.sourceCompilations} source compilations · ${m.preparation.declaredSourceNodes} declared source nodes.`),
  ];
}
