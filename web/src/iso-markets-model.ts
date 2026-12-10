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

/** Rows that belong to the chosen ISO market; an empty code means no market is chosen, so every row is offered. */
export function rowsForMarket<T extends {isoMarketCode:string}>(rows:readonly T[],isoMarketCode:string):T[]{
 return isoMarketCode?rows.filter(r=>r.isoMarketCode===isoMarketCode):[...rows];
}

/**
 * Replace a dependent drop-down's choices. When an earlier selection leaves nothing to choose,
 * the drop-down is disabled and says why instead of sitting empty. The previous value is kept
 * only while it is still offered.
 */
export function replaceChoices(select:HTMLSelectElement,choices:readonly (readonly [label:string,value:string])[],emptyLabel:string,leading?:readonly [label:string,value:string]){
 const previous=select.value;
 const options=choices.length
  ?[...leading?[new Option(leading[0],leading[1])]:[],...choices.map(([label,value])=>new Option(label,value))]
  :[new Option(emptyLabel,'')];
 select.replaceChildren(...options);
 select.disabled=!choices.length;
 if(options.some(o=>o.value===previous))select.value=previous;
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
 referenceCatalogId?:string;referenceRevisionId?:string;
}):string{
 const q=new URLSearchParams();
 if(params.iso)q.set('iso',params.iso);
 if(params.modelId)q.set('modelId',params.modelId);
 if(params.nodeKind)q.set('nodeKind',params.nodeKind);
 if(params.search)q.set('search',params.search);
 if(params.limit!==undefined)q.set('limit',String(params.limit));
 if(params.offset!==undefined)q.set('offset',String(params.offset));
 if(params.snapshotId)q.set('snapshotId',params.snapshotId);
 if(params.referenceCatalogId)q.set('referenceCatalogId',params.referenceCatalogId);
 if(params.referenceRevisionId)q.set('referenceRevisionId',params.referenceRevisionId);
 const s=q.toString();
 return s?`iso/topology?${s}`:'iso/topology';
}

export type IsoVirtualTradeRow={
 tradeId:string;bindingId:string;instrumentId:string;
 tradeReference:string;instrumentReference:string;
 bookId:string;bookName:string;
 isoMarketCode:string;isoMarketName:string;
 isoAccountId:string;externalAccountId:string;
 operatingDate:string;virtualKind:string;
 sourceNodeId:string;sourceNodeCode:string;
 sinkNodeId:string|null;sinkNodeCode:string|null;
 settlementPolicy:string;rtSourcePolicy:string;valuationPolicy:string;
 paymentAt:string;currencyCode:string;currency:string;
 slotCount:number;quantityScale:string;totalClearedMwh:string;
 executedAt:string;
 daClearedCash:string|null;rtFloatingValue:string|null;
 realizedDartPnl:string|null;unrealizedDartPnl:string|null;netDartPnl:string|null;
 settledHours:number|null;unsettledHours:number|null;totalHours:number;
 valuationError:string|null;determinationCount:number;
};

export type IsoVirtualHourRow={
 hourStartUtc:string;hourEndUtc:string;operatingDate:string;
 hourBeginning:number;dstOccurrence:number;
 clearedMw:string;clearedDaPrice:string;
 rtPrice:string|null;rtPriceSource:string|null;
 daCash:string|null;rtCash:string|null;dartPnl:string|null;
 isSettled:boolean;
};

export type IsoVirtualDeterminationRow={
 id:string;da_cleared_num:string;da_cleared_den:string;
 rt_settled_num:string;rt_settled_den:string;
 realized_dart_num:string;realized_dart_den:string;
 unrealized_dart_num:string;unrealized_dart_den:string;
 net_dart_num:string;net_dart_den:string;
 settled_hours:number;unsettled_hours:number;total_hours:number;
 determined_at:string;input_sha256:string;
};

export type IsoVirtualTradeDetail={
 head:Record<string,unknown>;
 book:{id:string;name:string;portfolio:string};
 instrument:Record<string,unknown>;
 members:{slot:number;side_id:string;side_kind:string;role:string;coefficient:string}[];
 account:{id:string;external_account_id:string;display_name:string;account_role:string};
 determinations:IsoVirtualDeterminationRow[];
 hours:IsoVirtualHourRow[];
 valuation:{
  currency:string;
  daClearedCash:string;rtFloatingValue:string;
  realizedDartPnl:string;unrealizedDartPnl:string;netDartPnl:string;
  settledHours:number;unsettledHours:number;totalHours:number;totalClearedMwh:string;
 }|null;
 valuationError:string|null;
};

export type IsoVirtualOperatingHourSlot={
 slotOrdinal:number;hourStartUtc:string;hourEndUtc:string;
 hourBeginning:number;dstOccurrence:number;
};

export type IsoVirtualOperatingHoursResponse={
 isoMarketCode:string;operatingDate:string;clockCode:string;currencyCode:string;
 lmpStructure:string;expectedRtSourcePolicy:string;hourCount:number;
 hours:IsoVirtualOperatingHourSlot[];
};

export type IsoVirtualAwardBatchRow={
 id:string;isoMarketCode:string;provenanceKind:string;sourceFormat:string;
 documentSha256:string;rowCount:number;stripCount:number;publicationOrder:number;
};

export type IsoVirtualAwardStripRow={
 batchId:string;stripKey:string;isoMarketCode:string;
 isoAccountId:string;externalAccountId:string;accountDisplayName:string;
 operatingDate:string;virtualKind:string;
 sourceNodeId:string;sourceNodeCode:string;sinkNodeId:string|null;sinkNodeCode:string|null;
 settlementPolicy:string;rtSourcePolicy:string;valuationPolicy:string;
 currencyCode:string;slotCount:number;totalClearedMwh:string;
 bookedTradeId:string|null;bookedTradeReference:string|null;
};

export type IsoVirtualAwardBatchesResponse={
 batches:IsoVirtualAwardBatchRow[];
 strips:IsoVirtualAwardStripRow[];
 rows:Record<string,unknown>[];
};

const isoVirtualKindLabels:Record<string,string>={
 virtual_supply:'Virtual supply (INC)',
 virtual_demand:'Virtual demand (DEC)',
 up_to_congestion:'Up-to-Congestion (UTC)',
 dam_ptp_obligation:'DAM PTP Obligation',
};

const isoVirtualSettlementLabels:Record<string,string>={
 energy_da_rt_spread_v1:'DA–RT energy LMP spread',
 pjm_utc_congestion_only_v1:'PJM UTC congestion only',
 pjm_utc_congestion_plus_loss_v1:'PJM UTC congestion + marginal loss',
 ercot_dam_ptp_spp_v1:'ERCOT DAM PTP settlement point spread',
};

const isoVirtualRtSourceLabels:Record<string,string>={
 hourly_integrated_rt_lmp_v1:'Hourly integrated RT LMP (or 12×5m mean)',
 hourly_mean_15m_spp_v1:'Hourly mean of 4×15m RT SPP',
 hourly_mean_15m_fmm_lmp_v1:'Hourly mean of 4×15m RT FMM LMP',
};

const isoVirtualValuationLabels:Record<string,string>={
 intraday_rt_forward_mark_v1:'Intraday RT forward mark',
 explicit_dart_spread_mark_v1:'Explicit DART spread mark',
};

const isoVirtualRtPriceSourceLabels:Record<string,string>={
 settled_actual:'Settled RT actual',
 intraday_forward_mark:'Intraday RT forward mark',
 dart_spread_mark:'Explicit DART spread mark',
};

export function isoVirtualKindLabel(code:string|null|undefined):string{
 if(!code)return '—';
 return isoVirtualKindLabels[code]??friendly(code);
}

export function isoVirtualSettlementLabel(code:string|null|undefined):string{
 if(!code)return '—';
 return isoVirtualSettlementLabels[code]??friendly(code);
}

export function isoVirtualRtSourceLabel(code:string|null|undefined):string{
 if(!code)return '—';
 return isoVirtualRtSourceLabels[code]??friendly(code);
}

export function isoVirtualValuationLabel(code:string|null|undefined):string{
 if(!code)return '—';
 return isoVirtualValuationLabels[code]??friendly(code);
}

export function isoVirtualRtPriceSourceLabel(code:string|null|undefined):string{
 if(!code)return '—';
 return isoVirtualRtPriceSourceLabels[code]??friendly(code);
}

const isoVirtualSideRoleLabels:Record<string,string>={
 da_award:'DA cleared award',
 rt_energy:'RT energy floating',
 rt_path:'RT path floating',
};

export function isoVirtualSideRoleLabel(code:string|null|undefined):string{
 if(!code)return '—';
 return isoVirtualSideRoleLabels[code]??friendly(code);
}

export function formatVirtualHourLabel(hourBeginning:number,dstOccurrence:number):string{
 const hb=String(hourBeginning).padStart(2,'0');
 return dstOccurrence===2?`HB ${hb} (2nd)`:`HB ${hb}`;
}

export function formatVirtualPath(sourceCode:string,sinkCode:string|null|undefined):string{
 return sinkCode?`${sourceCode} → ${sinkCode}`:sourceCode;
}
