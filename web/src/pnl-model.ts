import {node} from './risk-report-elements.js';
import {amountText} from './amount-display.js';
import {compareDecimalStrings} from './analytics-model.js';

/** The trading P&L report as the backend states it. An amount is exact text; its display text is the backend's too. */
export type Currency={code:string;revision:{catalogId:string;revisionId:string}};
export type Money={amount:string;currency:Currency};
// A Greek effect none of whose estimates is available has no amount; unavailableEstimates counts the missing ones.
export type GreekEffect={amount:Money|null;unavailableEstimates:number};
export type Step=GreekEffect&{label:string;kind:'greek'|'residual'|'cash'|'adjustment';start:Money;end:Money};
// What opening Greeks explain has no amount when none of the estimates is available; unavailableEstimates counts the missing ones.
export type Values={openingUnassessedDays?:number;closingUnassessedDays?:number;incomplete?:boolean;openingValue:Money;closingValue:Money;valueMovement:Money;cash:Money;priorCash:Money;transfers:Money;economicPnl:Money;
 /** Commission payments recognized between the dates, apart from economic P&L (D496). A report saved before D496 states none. */
 commissions?:Money;operatorSupplied?:Money|null;explained:Money|null;residual:Money;
 unavailableEstimates:number};
// A price factor of the opening holdings. It has no closing price, and so no change, when the closing endpoint states none.
export type Factor={unit:{currency:Currency;quantity:Currency;multiplier:string};unitLabel:string;axis:string;label:string;priceTick:string;opening:{price:string};closing:{price:string}|null;change:{price:string}|null;unavailableReason:string|null};
export type Contribution={formula:string;measure?:string;label:string;axes:string[];amount:Money|null;unavailableReason:string|null};
export type VolatilityFactor={axis:string;label:string;seriesCode:string;productCode:string;basis:string;measure:string;dynamics:string;
 opening:{volatility:string;futures:string};closing:{volatility:string;futures?:string}|null;smileSlide:string|null;change:{volatility:string}|null;unavailableReason:string|null};
export type RateFactor={axis:string;label:string;bump:{basisPoints:string;size:string};change:string|null;unavailableReason:string|null};
export type MissingAssessment={sourceSlot:number;day:string;owner:string;ownerOrdinal:number;reason:string};
export type Position={position:{tradeId:string;bindingId:string;bookId:string};tradeReference:string|null;instrumentReference:string|null;state:string;values:Values;
 operatorLines?:{operatingDate:string;label:string;revision:number;stated:Money;amount:Money}[];
 openingMissingAssessments?:MissingAssessment[];closingMissingAssessments?:MissingAssessment[];contributions:Contribution[]};
export type Total={currency:Currency;currencyLabel:string;values:Values;bridge:Step[];factorEffects:{axis:string;delta:GreekEffect;gamma:GreekEffect}[];
 volatilityFactorEffects?:{axis:string;vega:GreekEffect}[];rateFactorEffects?:{axis:string;rho:GreekEffect;rhoPerBasisPoint:GreekEffect}[];greekCoverage:string};
// A date a report compares. A recorded close states its convention and the business day it closes; a working snapshot, and a
// report saved before closes were stated, states neither.
export type Endpoint={at:string;context:{knownAt:string};close?:{session:string;name:string;businessDate:string}|null};
// The calendar clock one calendar day was counted on: the rule's code, what it is (its IANA zone, or its offset from UTC), and
// whose it is: the prior close's convention, by name, or the request's.
export type CalendarClock={source:string;name:string|null;rule:{code:string};zone:string};
export type CommissionAssessment={tradeId:string;bookId:string;revision:number;state:{kind:string;status:string;reason:string|null}};
export type CommissionBridge={openingComplete:boolean;closingComplete:boolean;openingAssessments:CommissionAssessment[];closingAssessments:CommissionAssessment[];
 rows:{bookId:string;currency:Currency;currencyLabel?:string;openingUnpaid:Money;restatedOpeningUnpaid:Money;priorKnowledgeAdjustment:Money;periodDeterminations:Money;periodReversals:Money;
  periodPayments:Money;closingUnpaid:Money;openingPaid:Money;restatedOpeningPaid:Money;closingPaid:Money}[]};
export type ReportingCurrencyAmounts={openingValue:Money;closingValue:Money;valueMovement:Money;cash:Money;priorCash:Money;transfers:Money;economicPnl:Money};
// A stated line that can be unavailable while the lines beside it are stated.
export type ReportingCurrencyLine={amount:Money|null;errorCode:string|null;detail:string|null};
// Unpaid fees: the opening restated under closing knowledge, then the period to the closing. Paid fees are stated apart and can be
// unavailable alone, since they need a rate for every payment ever made.
export type ReportingCurrencyCommissionRow={bookId:string;nativeCurrency:Currency;nativeCurrencyLabel?:string;errorCode:string|null;detail:string|null;
 values:{openingUnpaid:Money;openingFxCorrection:Money;priorCorrections:Money;priorFxRemeasurement:Money;priorKnowledgeAdjustment:Money;restatedOpeningUnpaid:Money;
  periodDeterminations:Money;periodReversals:Money;periodPayments:Money;fxRemeasurement:Money;quantizationAdjustment:Money;closingUnpaid:Money}|null;
 paidErrorCode:string|null;paidDetail:string|null;paid:{opening:Money;fxCorrection:Money;corrections:Money;restatedOpening:Money;closing:Money}|null};
// One rate the report asked for. Use is 1 for a holding's value or an unpaid fee balance at a report date, 2 for cash or a fee
// payment, 3 for a transfer and 4 for a value discounted by calendar date at a report date.
export type ReportingCurrencyRateQuery={currency:Currency;at:string;knownAt:string;use:number};
export const commissionBridgePolicy='fx_commission_unpaid_paid_bridge_v2';
export const grossTranslationPolicy='fx_gross_pnl_translation_v2';
// A report saved before the consolidation named its policy states neither the opening FX correction nor unconverted earlier cash,
// and one saved before each holding stated its own commission payments has only the report's.
export type ReportingCurrencyPnl={currency:Currency;currencyLabel?:string;numericalPolicy:string;policy?:string;totalError:string|null;total:ReportingCurrencyAmounts|null;
 commissions:ReportingCurrencyLine;openingFxCorrection?:ReportingCurrencyLine;
 unconvertedPriorFlows?:{position:{tradeId:string;bindingId:string;bookId:string};allocationId:string;kind:string;effectiveAt:string;amount:Money;nativeCurrencyLabel?:string;code:string;detail:string}[];
 commissionBridge?:{policy:string;currency:Currency;currencyLabel?:string;openingComplete:boolean;closingComplete:boolean;rows:ReportingCurrencyCommissionRow[]}|null;
 positions:{position:{tradeId:string;bindingId:string;bookId:string};values:ReportingCurrencyAmounts|null;errorCode:string|null;detail:string|null;commissions?:ReportingCurrencyLine;openingFxCorrection?:ReportingCurrencyLine}[];
 diagnostics:{query:ReportingCurrencyRateQuery;code:string;detail:string}[];
 rates:{query:ReportingCurrencyRateQuery;queryCurrencyLabel?:string;numerator:string;denominator:string;legs:{kind?:string;inverse:boolean;tableId?:string;revision?:number;baseCurrency?:Currency;baseCurrencyLabel?:string;quoteCurrency?:Currency;quoteCurrencyLabel?:string;valueDate?:string}[]}[]};
export type Report={id:string;version:string;scope:{books:{id:string;name:string}[];tradeSelection:string};
 rateFactors?:RateFactor[];
 volatilityDynamics?:string|null;deltaMeasure?:string|null;gammaMeasure?:string|null;mixedGammaMeasure?:string|null;vegaMeasure?:string|null;
 commissions?:CommissionBridge;
 reportingCurrency?:ReportingCurrencyPnl|null;
 opening:Endpoint;closing:Endpoint;
 time:{mode:string;status:string;clock?:CalendarClock|null;totals:{currency:Currency;value:Money}[]|null;partitions:{status:string;detail?:string;clock:{at:string;calendar?:{zone:string}}}[]};
 policies:{coverage:string;volatilityDynamics?:string|null;timeModes:{id:string;label:string}[]};factors:Factor[];volatilityFactors?:VolatilityFactor[];totals:Total[];positions:Position[]};
export const reportVersion='trading_pnl_report_v2';

export const isZero=(m:Money)=>compareDecimalStrings(m.amount,'0')===0;
// Recorded charges remain visible even when they offset one another.
export const quietPosition=(p:Position)=>!p.values.incomplete&&!p.operatorLines?.length&&
 [p.values.valueMovement,p.values.cash,p.values.economicPnl,p.values.commissions,p.values.operatorSupplied].every(m=>!m||isZero(m));
export const sign=(m:Money)=>isZero(m)?'flat':m.amount.startsWith('-')?'loss':'gain';
export const moneyText=(m:Money)=>amountText(m.amount,'money');
/** An amount as its display text, in its sign's ink, with the exact value as its title. */
export function amount(m:Money){const text=node('span',moneyText(m));text.className='pnl-money '+sign(m);text.title=m.amount;return text;}
export const estimates=(count:number)=>`${count} ${count===1?'estimate':'estimates'}`;
/** What stands where an amount would, when there is none to show. */
export function unavailable(){const text=node('span','Unavailable');text.className='pnl-unavailable';return text;}
