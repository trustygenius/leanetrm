// Pure presentation labels, paste parsing, and strict payload builders for commercial
// gas storage actuals reconciliation and monthly settlement review (D600 / D601).
// Presentation only: all inventory balance, fuel, ratchet, and cash arithmetic live in the backend.

export const statementConventionNames:Readonly<Record<string,string>>={
 gas_storage_volume_statement_v1:'Service lease volumetric statement (fees only)',
 gas_storage_all_in_statement_v1:'Bundled statement (commodity + fees)',
};

export const settlementConventionNames:Readonly<Record<string,string>>={
 gas_storage_monthly_service_fees_v1:'Monthly service fees (capacity + injection/withdrawal)',
 gas_storage_monthly_exact_v1:'Monthly bundled settlement (commodity + fees)',
};

export const statementExceptionNames:Readonly<Record<string,string>>={
 direction:'Simultaneous injection & withdrawal',
 opening_outside_bands:'Opening inventory outside capacity range',
 ratchet:'Daily ratchet limit exceeded',
 inventory:'Reported closing outside capacity range',
 calculated_inventory:'Calculated closing outside capacity range',
 balance:'Reported closing differs from fuel-adjusted balance',
 terminal:'Final closing outside terminal inventory range',
};

export const activityEventKindNames:Readonly<Record<string,string>>={
 actuals:'Operator statement',
 settlement:'Monthly settlement',
};

export const statementConventionLabel=(code:string):string=>statementConventionNames[code]??code;
export const settlementConventionLabel=(code:string):string=>settlementConventionNames[code]??code;
export const statementExceptionLabel=(code:string):string=>statementExceptionNames[code]??code;

export function settlementConventionForStatement(statementConvention:string):string|null{
 if(statementConvention==='gas_storage_volume_statement_v1')return 'gas_storage_monthly_service_fees_v1';
 if(statementConvention==='gas_storage_all_in_statement_v1')return 'gas_storage_monthly_exact_v1';
 return null;
}

export type StorageStatementDayPayload={
 gasDay:string;
 injection:string;
 withdrawal:string;
 closing:string;
 injectionPrice:string|null;
 withdrawalPrice:string|null;
 facilityAllocationPlanIds?:string[];
};

export type FacilityStatementDraftDay={
 ordinal:number;
 gasDay:string;
 injection:string;
 withdrawal:string;
 calculatedClosing:string;
 closing:string|null;
 facilityAllocationPlanIds:string[];
 hasReconciliationRequired:boolean;
};

export type ParseStatementResult=
 |{ok:true;days:StorageStatementDayPayload[]}
 |{ok:false;error:string};

const isoDay=/^\d{4}-\d{2}-\d{2}$/;

function optionalPrice(raw:string|undefined):string|null{
 if(raw===undefined)return null;
 const trimmed=raw.trim();
 return trimmed===''||trimmed==='-'||trimmed==='—'?null:trimmed;
}

/**
 * Parses tab- or comma-separated daily operator statement rows into exact backend wire fields.
 * Columns: gasDay, injection, withdrawal, closing [, injectionPrice, withdrawalPrice].
 * Header rows starting with "gas" or "date" are skipped cleanly.
 */
export function parseStorageStatementPaste(raw:string,convention:string):ParseStatementResult{
 if(convention!=='gas_storage_volume_statement_v1'&&convention!=='gas_storage_all_in_statement_v1'){
  return {ok:false,error:'Select the statement basis explicitly before parsing daily rows.'};
 }
 const lines=raw.split(/\r?\n/).map(line=>line.trim()).filter(Boolean);
 if(!lines.length){
  return {ok:false,error:'Paste or enter at least one completed gas day row (gas day, injection, withdrawal, closing).'};
 }
 const isVolumeOnly=convention==='gas_storage_volume_statement_v1';
 const days:StorageStatementDayPayload[]=[];
 for(let i=0;i<lines.length;i++){
  const cols=lines[i].split(/\t|,/).map(c=>c.trim());
  if(i===0&&/^(gas|date)/i.test(cols[0]??''))continue;
  if(cols.length<4||cols.length>6){
   return {ok:false,error:`Row ${i+1}: expected 4 columns (gasDay, injection, withdrawal, closing)${isVolumeOnly?'':' plus optional injection/withdrawal prices'}.`};
  }
  const [gasDay,injection,withdrawal,closing,injRaw,wdrRaw]=cols;
  if(!isoDay.test(gasDay))return {ok:false,error:`Row ${i+1}: gas day must use YYYY-MM-DD format.`};
  if(!injection||!withdrawal||!closing)return {ok:false,error:`Row ${i+1}: supply injection, withdrawal, and closing quantities.`};
  const injectionPrice=optionalPrice(injRaw);
  const withdrawalPrice=optionalPrice(wdrRaw);
  if(isVolumeOnly&&(injectionPrice!==null||withdrawalPrice!==null)){
   return {ok:false,error:`Row ${i+1}: volumetric service-fee statements must omit commodity prices.`};
  }
  days.push({gasDay,injection,withdrawal,closing,injectionPrice,withdrawalPrice});
 }
 if(!days.length)return {ok:false,error:'Supply at least one completed gas day row after the header.'};
 return {ok:true,days};
}

export function formatStatementRowsForEditor(days:readonly StorageStatementDayPayload[],convention:string):string{
 const includePrices=convention==='gas_storage_all_in_statement_v1';
 return days.map(d=>includePrices
  ?[d.gasDay,d.injection,d.withdrawal,d.closing,d.injectionPrice??'',d.withdrawalPrice??''].join('\t')
  :[d.gasDay,d.injection,d.withdrawal,d.closing].join('\t')).join('\n');
}

export type FacilityDayProvenance={
 gasDay:string;
 injection:string;
 withdrawal:string;
 planIds:string[];
};

export function formatFacilityDraftForEditor(
 draftDays:readonly FacilityStatementDraftDay[],
 convention:string,
):{text:string;provenanceByDay:Record<string,FacilityDayProvenance>;missingClosingDays:string[]}{
 const includePrices=convention==='gas_storage_all_in_statement_v1';
 const provenanceByDay:Record<string,FacilityDayProvenance>={};
 const missingClosingDays:string[]=[];
 const lines:string[]=[];
 for(const d of draftDays){
  if(d.closing===null)missingClosingDays.push(d.gasDay);
  if(d.facilityAllocationPlanIds.length>0){
   provenanceByDay[d.gasDay]={
    gasDay:d.gasDay,
    injection:d.injection,
    withdrawal:d.withdrawal,
    planIds:[...d.facilityAllocationPlanIds].sort(),
   };
  }
  const cols=includePrices
   ?[d.gasDay,d.injection,d.withdrawal,d.closing??'','','']
   :[d.gasDay,d.injection,d.withdrawal,d.closing??''];
  lines.push(cols.join('\t'));
 }
 return {text:lines.join('\n'),provenanceByDay,missingClosingDays};
}

export function attachFacilityProvenance(
 days:readonly StorageStatementDayPayload[],
 provenanceByDay:Readonly<Record<string,FacilityDayProvenance>>|null,
):StorageStatementDayPayload[]{
 if(!provenanceByDay)return days.map(d=>({
  gasDay:d.gasDay,injection:d.injection,withdrawal:d.withdrawal,closing:d.closing,
  injectionPrice:d.injectionPrice,withdrawalPrice:d.withdrawalPrice,
 }));
 return days.map(d=>{
  const prov=provenanceByDay[d.gasDay];
  const base:StorageStatementDayPayload={
   gasDay:d.gasDay,injection:d.injection,withdrawal:d.withdrawal,closing:d.closing,
   injectionPrice:d.injectionPrice,withdrawalPrice:d.withdrawalPrice,
  };
  const matchesFlow=!!prov&&prov.injection===d.injection&&prov.withdrawal===d.withdrawal&&prov.planIds.length>0;
  return matchesFlow?{...base,facilityAllocationPlanIds:[...prov.planIds].sort()}:base;
 });
}

export type BuildSettlementResult=
 |{ok:true;payload:{month:string;convention:string;currency:string;actualsId:string;expectedNet:string;evidence:string}}
 |{ok:false;error:string};

export function buildSettlementReviewPayload(input:{
 actualsId:string;
 statementConvention:string;
 month:string;
 currency:string;
 expectedNet:string;
 evidence:string;
}):BuildSettlementResult{
 if(!input.actualsId)return {ok:false,error:'Record an operator statement before posting a monthly settlement.'};
 const convention=settlementConventionForStatement(input.statementConvention);
 if(!convention)return {ok:false,error:'The active statement uses an unsupported settlement convention.'};
 if(!isoDay.test(input.month))return {ok:false,error:'Select a complete delivery month to post.'};
 const expectedNet=input.expectedNet.trim();
 if(!expectedNet)return {ok:false,error:'Confirm the exact signed monthly net amount before posting.'};
 const evidence=input.evidence.trim();
 if(!evidence)return {ok:false,error:'Enter review evidence for this monthly settlement posting.'};
 return {ok:true,payload:{month:input.month,convention,currency:input.currency,actualsId:input.actualsId,expectedNet,evidence}};
}
