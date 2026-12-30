import {deliveryLabel,displayInstant,displayName} from './market-view.js';
import {valuationReason,type ValuationReason} from './valuation-status.js';

type Place={book:string;deliveryCatalog:string;grade:string;facility:string;custodyPoint:string};
type Price={id:string;revision:number;curveName:string;deliveryFrom:string;deliveryTo:string;expiryAt:string;expired:boolean;expiresSoon:boolean;effectiveAt:string;chosenBy:string;evidence:string;quantity:string;priceBasisChange:string|null};
type Option={definitionRevisionId:string;assignmentCode:string;curveName:string;contractId:string;deliveryFrom:string;deliveryTo:string;expiryAt:string};
export type StorePlace={place:Place;book:string;portfolio:string;grade:string;facility:string;custodyPoint:string;unit:string;currency:string;quantity:string;value:string|null;unavailableReason:ValuationReason|null;price:Price|null;history:Price[];options:Option[]};
export type StoreLot={receiptId:string;tradeId:string;tradeReference:string;place:Place;receivedAt:string;quantity:string;reserved:string;unit:string;currency:string;value:string|null;unavailableReason:ValuationReason|null};
export type StoreRead={canChoosePrice:boolean;places:StorePlace[];lots:StoreLot[]};
export type Preview={quantity:string;previousPriceId:string|null;previousValue:string|null;previousReason:ValuationReason|null;value:string|null;unavailableReason:ValuationReason|null;priceBasisChange:string|null};

export const placeKey=(p:Place)=>JSON.stringify([p.book,p.deliveryCatalog,p.grade,p.facility,p.custodyPoint]);
export const monthLabel=(p:Pick<Option,'curveName'|'deliveryFrom'|'deliveryTo'>)=>`${displayName(p.curveName)} · ${deliveryLabel(p.deliveryFrom,p.deliveryTo)}`;
export const worth=(value:string|null,reason:ValuationReason|null,currency:string)=>value!==null?`${value} ${currency}`:reason===null?'—':valuationReason(reason,'crude_in_store');
/** What a person has to know about the price of one place: that none is chosen, that it has expired, or that it soon will. */
export function priceStatus(price:Price|null,zone:string):string{
 if(!price)return 'No price chosen';
 const at=displayInstant(price.expiryAt,zone);
 return price.expired?`Expired ${at} · choose a new price`:price.expiresSoon?`Expires soon · ${at}`:`Until ${at}`;
}
/** The command names what the person saw, so a price that somebody else chose in between is never replaced unseen. */
export function choosePrice(context:Record<string,unknown>,place:StorePlace,contractId:string,effectiveAt:string,evidence:string,operationId=crypto.randomUUID()){
 const option=place.options.find(o=>o.contractId===contractId);
 if(!option)throw Error('Choose a published price.');
 if(!evidence.trim())throw Error('Enter the reason for this price.');
 return{context:{...context,convention:'physical_crude_fixed_volume_v1'},operationId,bookId:place.place.book,deliveryCatalogId:place.place.deliveryCatalog,gradeCode:place.place.grade,
  facilityCode:place.place.facility,custodyPointCode:place.place.custodyPoint,definitionRevisionId:option.definitionRevisionId,assignmentCode:option.assignmentCode,contractId:option.contractId,
  effectiveAt,expectedPreviousId:place.price?.id??null,evidence:evidence.trim()};
}
export function previewLines(preview:Preview,place:Pick<StorePlace,'unit'|'currency'>):[string,string][]{
 return [['Barrels in store',`${preview.quantity} ${place.unit}`],
  ...(preview.previousPriceId===null?[]:[['Value at the current price',worth(preview.previousValue,preview.previousReason,place.currency)] as [string,string]]),
  ['Value at the new price',worth(preview.value,preview.unavailableReason,place.currency)],
  ...(preview.previousPriceId===null?[]:[['Change from the new price alone',preview.priceBasisChange===null?'Not available, because one of the two prices gives no value':`${preview.priceBasisChange} ${place.currency}`] as [string,string]])];
}
