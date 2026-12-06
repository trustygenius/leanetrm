import {cloneRead,retainedKnowledge} from './read-references.js';

type Api=<T>(path:string,body?:unknown)=>Promise<T>;
type Context={snapshotId:string;convention?:string;knowledgeMode?:string;contextId?:string};
export type OptionPriceOffer={axisId:string;factor:unknown;unit:{currency:{code:string};quantity:{code:string};multiplier:string};
 shockDefault:{status:string;size:string|null;reason?:string|null;modelPriceStep?:string|null;sources:unknown[]}};
type Prepared={snapshotId:string;definitionRevisionId:string;context:{contextId:string;effectiveOn?:string;knownAt?:string;knownThrough?:number};groups:string[];receipts:unknown[];offers?:OptionPriceOffer[]};

// Each group is an independent backend read at the first response's cutoff.
// This only transports exact receipts; model resolution and unit conversion stay managed.
async function readSettings(api:Api,context:Context,product:string,definitionRevisionId:string,priceSettings:unknown,inspect=false){
 const body={context,product,definitionRevisionId,priceSettings,...(inspect?{inspect}: {})};
 const directory=await api<Prepared>('vol-surfaces/risk-settings',body);
 if(directory.snapshotId!==context.snapshotId||directory.definitionRevisionId!==definitionRevisionId||!directory.context.contextId)
  throw Error('Option risk settings do not match the selected context and definition.');
 const captured={...context,...retainedKnowledge(directory.context)},resolvedPrices:unknown[]=[],offers:OptionPriceOffer[]=[];
 for(const underlying of directory.groups){
  const part=await api<Prepared>('vol-surfaces/risk-settings',{...body,context:captured,underlying});
  if(part.context.contextId!==directory.context.contextId||part.snapshotId!==directory.snapshotId||part.definitionRevisionId!==directory.definitionRevisionId)
   throw Error('An option settings part belongs to a different context. Prepare the settings again.');
  resolvedPrices.push(...part.receipts);
  offers.push(...part.offers??[]);
 }
 return cloneRead({resolvedPrices,preparedContext:directory.context,offers});
}
export async function prepareOptionRiskSettings(api:Api,context:Context,product:string,definitionRevisionId:string,priceSettings:unknown){
 const {resolvedPrices,preparedContext}=await readSettings(api,context,product,definitionRevisionId,priceSettings);
 return cloneRead({resolvedPrices,preparedContext});
}
export async function inspectOptionRiskSettings(api:Api,context:Context,product:string,definitionRevisionId:string,priceSettings:unknown){
 const {offers,preparedContext}=await readSettings(api,context,product,definitionRevisionId,priceSettings,true);
 return {offers,preparedContext};
}
