export type AccountingAccount={accountCode:string;accountName:string;accountRole:string;normalSide:string};
export type AccountingPolicyRow={policyId:string;revision:number;inventoryCostingMethod:string;storageCapacityFeePolicy:string;
 injectionFeePolicy:string;withdrawalFeePolicy:string;fuelShrinkagePolicy:string;accrualReversalPolicy:string;roundingPolicy:string;
 evidence:string;effectiveAt:string;approved:boolean};
export type AccountingPeriodRow={periodMonth:string;revision:number;state:string;reason:string;effectiveAt:string};
export type AccountingBookRow={bookId:string;code:string;name:string;legalEntityId:string;legalEntityRevision:number;tradingBookId:string;
 currency:{catalogId:string;revisionId:string;code:string;minorUnits:number};
 clock:{catalogId:string;revisionId:string;code:string};
 accounts:AccountingAccount[];policies:AccountingPolicyRow[];periods:AccountingPeriodRow[]};
export type JournalEntryRow={lineNumber:number;accountCode:string;accountName:string;accountRole:string;side:string;amount:string;memo:string};
export type JournalBatchRow={batchId:string;bookId:string;policyId:string;periodMonth:string;currency:string;sourceModule:string;
 purpose:string;description:string;evidence:string;debitTotal:string;creditTotal:string;effectiveAt:string;entries:JournalEntryRow[]};
export type TrialBalanceRow={bookId:string;accountCode:string;accountName:string;accountRole:string;normalSide:string;
 debitTotal:string;creditTotal:string;netBalance:string};

export const accountingPurposeLabels:Record<string,string>={
 wacog_opening_cost:'Opening inventory cost',
 wacog_injection:'Inventory capitalization',
 wacog_withdrawal:'COGS withdrawal relief',
 storage_fee_accrual:'Monthly service fee accrual',
 storage_fee_ap_clearing:'Accrual AP clearing'};

export const accountingRoleLabels:Record<string,string>={
 inventory_asset:'Inventory asset',
 cogs_expense:'Cost of goods sold',
 storage_fee_expense:'Service fee expense',
 storage_fee_variance:'Invoice fee variance',
 unbilled_accrual_liability:'Unbilled accrual liability',
 accounts_payable:'Accounts payable',
 inventory_clearing_payable:'Inventory clearing payable',
 fuel_loss_expense:'Fuel shrinkage expense'};

export const accountingLabel=(map:Record<string,string>,code:string)=>map[code]??code;

export function formatTrialBalanceRow(r:TrialBalanceRow):string[]{
 return [
  r.accountCode,
  r.accountName,
  accountingLabel(accountingRoleLabels,r.accountRole),
  r.normalSide==='debit'?'Debit':'Credit',
  r.debitTotal,
  r.creditTotal,
  r.netBalance];
}

export function formatJournalBatchRow(b:JournalBatchRow):string[]{
 return [
  b.periodMonth,
  accountingLabel(accountingPurposeLabels,b.purpose),
  b.sourceModule,
  b.description,
  b.currency.toUpperCase(),
  b.debitTotal,
  b.creditTotal,
  b.effectiveAt];
}

export function formatJournalEntryRow(e:JournalEntryRow):string[]{
 return [
  String(e.lineNumber),
  e.accountCode,
  e.accountName,
  accountingLabel(accountingRoleLabels,e.accountRole),
  e.side==='debit'?'Debit':'Credit',
  e.amount,
  e.memo];
}
