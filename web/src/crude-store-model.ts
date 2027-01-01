import {amountText} from './amount-display.js';
import {deliveryLabel,displayExactInstant,displayName} from './market-view.js';
import {valuationReason,type ValuationReason} from './valuation-status.js';

type Place={book:string;deliveryCatalog:string;grade:string;facility:string;custodyPoint:string};
type Price={id:string;revision:number;curveName:string;deliveryFrom:string;deliveryTo:string;expiryAt:string;expired:boolean;expiresSoon:boolean;effectiveAt:string;measuredAt:string;chosenBy:string;evidence:string;quantity:string;priceBasisChange:string|null};
type Option={definitionRevisionId:string;assignmentCode:string;curveName:string;contractId:string;deliveryFrom:string;deliveryTo:string;expiryAt:string};
export type StorePlace={place:Place;book:string;portfolio:string;grade:string;facility:string;custodyPoint:string;unit:string;currency:string;quantity:string;value:string|null;unavailableReason:ValuationReason|null;price:Price|null;history:Price[];options:Option[]};
export type StoreLot={receiptId:string;tradeId:string;tradeReference:string;place:Place;receivedAt:string;quantity:string;reserved:string;unit:string;currency:string;value:string|null;unavailableReason:ValuationReason|null};
export type StoreRead={canChoosePrice:boolean;places:StorePlace[];lots:StoreLot[]};
export type Preview={quantity:string;previousPriceId:string|null;previousValue:string|null;previousReason:ValuationReason|null;value:string|null;unavailableReason:ValuationReason|null;priceBasisChange:string|null};

export const placeKey=(p:Place)=>JSON.stringify([p.book,p.deliveryCatalog,p.grade,p.facility,p.custodyPoint]);
export const monthLabel=(p:Pick<Option,'curveName'|'deliveryFrom'|'deliveryTo'>)=>`${displayName(p.curveName)} · ${deliveryLabel(p.deliveryFrom,p.deliveryTo)}`;
export const money=(value:string,currency:string)=>`${amountText(value,'money')} ${currency}`;
export const worth=(value:string|null,reason:ValuationReason|null,currency:string)=>value!==null?money(value,currency):reason===null?'—':valuationReason(reason,'crude_in_store');
/** What a person has to know about the price of one place: that none is chosen, that it has expired, or that it soon will. An empty tank needs no price. */
export function priceStatus({price,quantity}:Pick<StorePlace,'price'|'quantity'>,zone:string):string{
 const empty=quantity==='0';
 if(!price)return empty?'No barrels in store':'No price chosen';
 const at=displayExactInstant(price.expiryAt,zone);
 return price.expired?`Expired ${at}${empty?'':' · choose a new price'}`:price.expiresSoon?`Expires soon · ${at}`:`Until ${at}`;
}
/** One place in a line. The price status already says that a price is missing or has expired, so only another reason is added to it. */
export function placeLine(p:Pick<StorePlace,'price'|'quantity'|'unit'|'currency'|'value'|'unavailableReason'>,zone:string):string{
 const said=p.unavailableReason===null||['crude_stock_price_missing','crude_stock_price_expired'].includes(p.unavailableReason);
 return [`${p.quantity} ${p.unit}`,p.value===null&&said?'':worth(p.value,p.unavailableReason,p.currency),p.price?monthLabel(p.price):'',priceStatus(p,zone)].filter(Boolean).join(' · ');
}
/** Why a place has no price to choose; empty when it has one. */
export const offerNote=(place:Pick<StorePlace,'options'>)=>place.options.length?'':'No published price that is still trading at this close covers this grade and tank. One has to be published for them before it can be chosen.';
/** The command names the price and the barrels the person saw, so neither changes unseen between the review and the record. */
export function choosePrice(context:Record<string,unknown>,place:StorePlace,contractId:string,effectiveAt:string,evidence:string,operationId=crypto.randomUUID()){
 const option=place.options.find(o=>o.contractId===contractId);
 if(!option)throw Error('Choose a published price.');
 if(!evidence.trim())throw Error('Enter the reason for this price.');
 return{context:{...context,convention:'physical_crude_fixed_volume_v1'},operationId,bookId:place.place.book,deliveryCatalogId:place.place.deliveryCatalog,gradeCode:place.place.grade,
  facilityCode:place.place.facility,custodyPointCode:place.place.custodyPoint,definitionRevisionId:option.definitionRevisionId,assignmentCode:option.assignmentCode,contractId:option.contractId,
  effectiveAt,expectedPreviousId:place.price?.id??null,expectedQuantity:place.quantity,evidence:evidence.trim()};
}
export function previewLines(preview:Preview,place:Pick<StorePlace,'unit'|'currency'>):[string,string][]{
 if(preview.quantity==='0')return [['Barrels in store','None. The price will value the next barrels received here.']];
 return [['Barrels in store',`${preview.quantity} ${place.unit}`],
  ...(preview.previousPriceId===null?[]:[['Value at the current price',worth(preview.previousValue,preview.previousReason,place.currency)] as [string,string]]),
  ['Value at the new price',worth(preview.value,preview.unavailableReason,place.currency)],
  ...(preview.previousPriceId===null?[]:[['Change from the new price alone',preview.priceBasisChange===null?'Not available, because one of the two prices gives no value':money(preview.priceBasisChange,place.currency)] as [string,string]])];
}
