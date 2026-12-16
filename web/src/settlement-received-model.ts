export type ReceivedParty={id:string;revision:number;name:string|null};
export type ReceivedCurrency={catalogId:string;revisionId:string;code:string};
export type ReceivedDispute={id:string;revision:number;previousId:string|null;status:string;reason:string;evidence:string;effectiveAt:string};
export type ReceivedMatchLine={matchId:string;product:string;sourceId:string;tradeId?:string|null;sourceLabel:string;serviceMonth?:string|null;direction:string;
 expectedAmount:string;invoicedAmount:string;variance:string;initialStatus:string;currentStatus:string;active:boolean;reason:string|null;evidence:string;effectiveAt:string;disputes:ReceivedDispute[]};
export type ReceivedTotals={matchedInvoiced:string;expected:string;variance:string;unallocated:string};
export type ReceivedDocumentRow={id:string;legalEntity:ReceivedParty;counterparty:ReceivedParty;agreementCode:string|null;serviceMonth:string|null;
 counterpartyReference:string;documentKind:string;invoiceDate:string;dueDate:string;currency:ReceivedCurrency;invoicedAmount:string;
 attachmentDigest:string|null;evidence:string;effectiveAt:string;totals:ReceivedTotals;state:string;matches:ReceivedMatchLine[]};

export const receivedStates:Record<string,string>={
 unmatched:'Unmatched',matched:'Matched',partially_matched:'Partially matched',
 variance_accepted:'Variance accepted',disputed:'Disputed',overallocated:'Overallocated',
 resolved_rejected:'Rejected',resolved_superseded:'Superseded'};
export const receivedKinds:Record<string,string>={invoice:'Invoice',credit_note:'Credit note',net_statement:'Net statement'};

export const receivedLabel=(map:Record<string,string>,code:string)=>map[code]??code;

export function formatReceivedRow(d:ReceivedDocumentRow):string[]{
 return [
  d.counterpartyReference,
  receivedLabel(receivedKinds,d.documentKind),
  d.counterparty.name??d.counterparty.id,
  d.legalEntity.name??d.legalEntity.id,
  d.agreementCode??'None',
  d.serviceMonth??'',
  d.invoiceDate,
  d.dueDate,
  d.currency.code.toUpperCase(),
  d.invoicedAmount,
  d.totals.matchedInvoiced,
  d.totals.expected,
  d.totals.variance,
  d.totals.unallocated,
  receivedLabel(receivedStates,d.state)];
}

export function formatMatchRow(m:ReceivedMatchLine,productLabels:Record<string,string>):string[]{
 return [
  productLabels[m.product]??m.product,
  m.sourceLabel,
  m.direction==='receive'?'Receive':m.direction==='pay'?'Pay':m.direction,
  m.expectedAmount,
  m.invoicedAmount,
  m.variance,
  receivedLabel(receivedStates,m.currentStatus),
  m.reason??''];
}
