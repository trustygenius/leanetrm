import {clockLabel,friendly} from './market-view.js';

// Presentation-only types and formatting helpers for ISO market topology,
// multi-component LMPs, and ISO auction clearing marks. All calculations,
// validations, and unit normalizations execute in the managed backend.

export const MAX_ISO_UPLOAD_BYTES=1_048_576;

export type IsoMarketRow={
 code:string;name:string;clockCode:string;currencyCode:string;
 energyQuantityCode:string;powerQuantityCode:string;holidayCalendarCode:string;
 daSettlementMinutes:number;rtPhysicalSettlementMinutes:number;rtFmmMinutes:number|null;
 rtVirtualSettlementBasis:string;lmpStructure:string;congestionPayoffSign:number;
 ftrSettlementMeasure:string;ftrSupportsOptions:boolean;ftrBillingStyle:string;
 capacityMarketKind:string;lmpSumTolerance:string;
 clockKind:string;clockIanaZone:string|null;clockFixedOffsetSeconds:number|null;clockTzdbVersion:string|null;
};

export type IsoTouClassRow={
 id:string;isoReferenceCatalogId:string;isoReferenceRevisionId:string;
 isoMarketCode:string;touClassCode:string;displayName:string;
 touProductId:string;touProductCode:string;touProductVersion:number;
 touSelection:string;peakStartHour:number;peakEndHour:number;peakSaturday:boolean;
 publicationOrder:number;
};

export type IsoNetworkModelRow={
 id:string;isoReferenceCatalogId:string;isoReferenceRevisionId:string;
 isoMarketCode:string;modelCode:string;effectiveFrom:string;effectiveTo:string|null;
 sourceCode:string;publicationOrder:number;
};

export type IsoPricingNodeRow={
 id:string;networkModelId:string;modelCode:string;isoMarketCode:string;
 externalNodeId:string;nodeCode:string;displayName:string;nodeKind:string;
 settlementPointType:string|null;parentZoneNodeId:string|null;
 activeFrom:string;activeTo:string|null;publicationOrder:number;
};

export type IsoNodeRemapRow={
 id:string;isoMarketCode:string;remapGroupId:string;
 fromNodeId:string;fromNodeCode:string;fromDisplayName:string;
 toNodeId:string;toNodeCode:string;toDisplayName:string;
 weightNumerator:number;weightDenominator:number;effectiveDate:string;
 reason:string;publicationOrder:number;
};

export type IsoNodeLocationLinkRow={
 id:string;isoMarketCode:string;nodeId:string;nodeCode:string;nodeDisplayName:string;
 referenceCatalogId:string;referenceRevisionId:string;locationCode:string;locationName:string;
 publicationOrder:number;
};

export type IsoComponentSourceRow={
 id:string;isoMarketCode:string;nodeId:string;nodeCode:string;nodeDisplayName:string;
 provider:string;dataset:string;market:string;intervalMinutes:number;seriesRole:string;
 isoReferenceCatalogId:string;isoReferenceRevisionId:string;
 clockCode:string;currencyCode:string;quantityCode:string;publicationOrder:number;
};

export type IsoAuctionRow={
 id:string;isoReferenceCatalogId:string;isoReferenceRevisionId:string;
 isoMarketCode:string;auctionKind:string;auctionCode:string;roundNumber:number;
 deliveryFrom:string;deliveryTo:string;clearingKnownAtUtc:string;status:string;
 publicationOrder:number;
};

export type IsoTopologyResponse={
 working:boolean;canEditDefinitions:boolean;canImportMarks:boolean;canEditReference:boolean;
 referenceCatalogId:string;referenceRevisionId:string;
 markets:IsoMarketRow[];
 touClasses:IsoTouClassRow[];
 networkModels:IsoNetworkModelRow[];
 nodesPage:{total:number;limit:number;offset:number;hasMore:boolean;rows:IsoPricingNodeRow[]};
 remaps:IsoNodeRemapRow[];
 locationLinks:IsoNodeLocationLinkRow[];
 componentSources:IsoComponentSourceRow[];
 auctions:IsoAuctionRow[];
};

export type IsoComponentPriceRow={
 startsAtUtc:string;endsAtUtc:string;
 totalLmp:string|null;energyComponent:string|null;congestionComponent:string|null;
 lossComponent:string|null;settlementPointPrice:string|null;
 providerRevision:number;batchId:string;provenanceKind:string;documentSha256:string;publicationOrder:number;
};

export type IsoComponentPricesResponse={
 source:IsoComponentSourceRow;
 total:number;limit:number;offset:number;hasMore:boolean;
 rows:IsoComponentPriceRow[];
 batches:{id:string;provenanceKind:string;documentSha256:string;requestId:string;rowCount:number;publicationOrder:number}[];
};

export type IsoSpreadResponse={
 isoMarketCode:string;measure:string;congestionPayoffSign:number;intervalMinutes:number;
 aggregatedToHourly:boolean;intervalCount:number;
 meanSpread:string|null;minSpread:string|null;maxSpread:string|null;
 rows:{startsAtUtc:string;endsAtUtc:string;sourcePrice:string;sinkPrice:string;signedSpread:string}[];
};

export type IsoAuctionClearingPriceRow={
 id:string;auctionId:string;isoMarketCode:string;touClassCode:string;rightType:string;
 nodeId:string|null;nodeCode:string|null;nodeDisplayName:string|null;
 sourceNodeId:string|null;sourceNodeCode:string|null;sourceDisplayName:string|null;
 sinkNodeId:string|null;sinkNodeCode:string|null;sinkDisplayName:string|null;
 clearingPrice:string;priceUnitBasis:string;currencyCode:string;
 provenanceKind:string;documentSha256:string;publicationOrder:number;
};

export type IsoAuctionClearingPricesResponse={
 auction:IsoAuctionRow;
 total:number;limit:number;offset:number;hasMore:boolean;
 rows:IsoAuctionClearingPriceRow[];
};

export type IsoNormalizeMarkResponse={
 auctionId:string;auctionCode:string;isoMarketCode:string;touClassCode:string;
 rightType:string;priceUnitBasis:string;
 sourcePriceUnitBasis?:string|null;sinkPriceUnitBasis?:string|null;
 currencyCode:string;mwQuantity:string;
 deliveryFrom:string;deliveryTo:string;asOfOperatingDate:string;
 totalEligibleHours:number;remainingEligibleHours:number;
 rawClearingPrice:string|null;rawSourceNodeClearingPrice:string|null;rawSinkNodeClearingPrice:string|null;
 normalizedHourlyRate:string;fullPeriodValue:string;remainingPeriodValue:string;
};

export type IsoRemapResolveResponse={
 isoMarketCode:string;sourceNodeId:string;asOfDate:string;
 targets:{nodeId:string;nodeCode:string|null;displayName:string|null;weightNumerator:string;weightDenominator:string;weightFraction:string}[];
};

export function marketName(markets:readonly IsoMarketRow[],code:string):string{
 return markets.find(m=>m.code===code)?.name??friendly(code);
}

export function formatClockDescription(m:IsoMarketRow):string{
 const base=clockLabel({
  code:m.clockCode,
  kind:m.clockKind,
  iana_zone:m.clockIanaZone,
  fixed_offset_seconds:m.clockFixedOffsetSeconds,
 });
 return m.clockKind==='fixed_offset'&&m.clockFixedOffsetSeconds!==null?`${base} (fixed, no DST)`:base;
}

export function formatCongestionSign(sign:number):string{
 return sign===-1?'Negative (−1 · Sink − Source negated)':'Positive (+1 · Sink − Source)';
}

export function formatDateRange(from:string,to:string|null):string{
 return to?`${from} to ${to}`:`${from} onward`;
}

export function formatCurrencyAmount(amount:string|null|undefined,currencyCode:string):string{
 if(amount===null||amount===undefined||amount==='')return '—';
 return `${amount} ${currencyCode.toUpperCase()}`;
}

export function buildTopologyQuery(params:{
 iso?:string;modelId?:string;nodeKind?:string;search?:string;limit?:number;offset?:number;snapshotId?:string;
}):string{
 const q=new URLSearchParams();
 if(params.iso)q.set('iso',params.iso);
 if(params.modelId)q.set('modelId',params.modelId);
 if(params.nodeKind)q.set('nodeKind',params.nodeKind);
 if(params.search)q.set('search',params.search);
 if(params.limit!==undefined)q.set('limit',String(params.limit));
 if(params.offset!==undefined)q.set('offset',String(params.offset));
 if(params.snapshotId)q.set('snapshotId',params.snapshotId);
 const s=q.toString();
 return s?`iso/topology?${s}`:'iso/topology';
}
