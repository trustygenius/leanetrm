import {openDocumentRegister,fileAndWithdrawTermSheet} from './document-register-flow.mjs';

export async function run(browser){
 const restore=await openDocumentRegister(browser);
 try{await fileAndWithdrawTermSheet(browser);}
 finally{await restore();}
}
