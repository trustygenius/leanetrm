// Pure presentation labels and strict payload validation for commercial gas storage
// working-gas title transfers to Owned Gas Holdings (D605).
// Presentation only: all inventory balance, fuel shrinkage, and lot capacity arithmetic live in the backend.

export const ownedTransferDirectionNames:Readonly<Record<string,string>>={
 injection:'Injection (create working-gas lot)',
 withdrawal:'Withdrawal (consume working-gas lot)',
};

export const ownedTransferStatusNames:Readonly<Record<string,string>>={
 ready:'Ready to transfer',
 transferred:'Transferred',
 reconciliation_required:'Reconciliation required',
 idle:'Idle day',
 breached:'Statement exception',
 uncompleted:'Gas day not completed',
};

export const ownedOriginPolicyNames:Readonly<Record<string,string>>={
 gas_storage_injection_v1:'Storage injection',
 opening_owned_stock_v1:'Opening owned stock',
 operator_balance_transfer_v1:'Operator balance transfer',
 title_transfer_loan_v1:'Title transfer loan',
 physical_futures_delivery_v1:'Physical futures delivery',
};

export const ownedTransferDirectionLabel=(code:string):string=>ownedTransferDirectionNames[code]??code;
export const ownedTransferStatusLabel=(code:string):string=>ownedTransferStatusNames[code]??code;
export const ownedOriginPolicyLabel=(code:string):string=>ownedOriginPolicyNames[code]??code;

export type BuildOwnedTransferResult=
 |{ok:true;payload:{actualsId:string;gasDay:string;accountId:string;lotId:string|null;evidence:string}}
 |{ok:false;error:string};

const isoDay=/^\d{4}-\d{2}-\d{2}$/;

export function buildOwnedTransferPayload(input:{
 actualsId:string;
 gasDay:string;
 direction:string;
 accountId:string;
 lotId:string;
 evidence:string;
}):BuildOwnedTransferResult{
 if(!input.actualsId)return {ok:false,error:'Record a reconciled operator statement before transferring working-gas title.'};
 if(!isoDay.test(input.gasDay))return {ok:false,error:'Select a completed gas day to transfer.'};
 if(input.direction!=='injection'&&input.direction!=='withdrawal'){
  return {ok:false,error:'Selected gas day must be an injection or withdrawal day.'};
 }
 if(!input.accountId)return {ok:false,error:'Select a compatible Owned Gas Holdings inventory account.'};
 const trimmedLot=input.lotId.trim();
 if(input.direction==='withdrawal'&&!trimmedLot){
  return {ok:false,error:'Select an available working-gas lot to consume for this withdrawal.'};
 }
 const evidence=input.evidence.trim();
 if(!evidence)return {ok:false,error:'Enter evidence for this working-gas title transfer.'};
 return {
  ok:true,
  payload:{
   actualsId:input.actualsId,
   gasDay:input.gasDay,
   accountId:input.accountId,
   lotId:input.direction==='withdrawal'?trimmedLot:null,
   evidence,
  },
 };
}
