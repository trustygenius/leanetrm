import {sharedAuthority} from './side-session.mjs';

// One synthetic page of a term sheet. The page reads the file's bytes only to send them.
const sheet="%PDF-1.4\n1 0 obj\n<< /Type /Catalog >>\nendobj\ntrailer\n<< /Root 1 0 R >>\n%%EOF\n% synthetic term sheet\n";
const table="document.querySelector('[data-register-table]')";
const message="document.querySelector('[data-register=\"message\"]').textContent";

export async function openDocumentRegister({command,wait,click,set,submit,check,idle,url}){
 // A contracts officer files and reads every kind this page lists.
 const authority=await sharedAuthority(url),editor=(await authority.call('admin')).members.find(m=>m.login==='editor');
 const granted=await authority.replaceRoles(editor,[...new Set([...editor.roles,'contracts_officer'])]);
 await command('Runtime.enable');await command('Page.enable');await command('Page.navigate',{url:url+'/'});
 await wait("document.querySelectorAll('.curve-button').length>0&&"+idle);
 await click('#profile-open');await set('#profile','editor');await click('#open');await click('#example');
 await click('#profile-open');await set('#zone','UTC');await submit('#preferences-form');
 await click('#nav-document-register');
 await check('the register lists each agreement that has a file',`${table}?.innerText.includes('Agreement file')&&${message}.includes('Select one')`);
 // The acceptance suite returns the account to its earlier roles for the suites that follow.
 return ()=>authority.replaceRoles(granted,editor.roles);
}

// Shared by the acceptance suite and the video. The optional pauses are only
// for reading; the business operations and assertions are exactly the same.
export async function fileAndWithdrawTermSheet({click,set,submit,check,evaluate},step=async()=>{}){
 await step('Agreement files are listed with filed documents. All data shown is synthetic.','[data-register-table]');
 await click('[data-register="file"]');await set('[data-register="filing-class"]','term_sheet');
 await step('File a document. A file is scanned for malware before it is stored, and refused if the scanner does not answer.','[data-register="editor"]');
 await set('[data-register="title"]','Synthetic winter strip');await set('[data-register="date"]','2020-12-10');
 await evaluate(`for(const name of ['entity','filing-counterparty']){const s=document.querySelector('[data-register="'+name+'"]');s.selectedIndex=1;s.dispatchEvent(new Event('change',{bubbles:true}));}
  {const files=new DataTransfer();files.items.add(new File([${JSON.stringify(sheet)}],'winter-strip.pdf',{type:'application/pdf'}));document.querySelector('[data-register="pdf"]').files=files.files;}`);
 await step('Choose the kind, title, date on the document, the parties and the PDF.','[data-register="filing"]');
 await submit('[data-register="filing"]');
 await check('a filed term sheet is recorded under its own reference and opens',
  `${message}==='TS-000001 is recorded.'&&document.querySelector('[data-register="detail"] h3').textContent==='TS-000001 · Synthetic winter strip'&&document.querySelector('[data-register="detail"]').innerText.includes('Scanned, nothing found')`,
  `${message}+' | '+document.querySelector('#error')?.innerText`);
 await check('technical identifiers stay inside the audit disclosure',
  "!document.querySelector('[data-register=\"detail\"] details').open&&!/[0-9a-f]{64}/.test([...document.querySelectorAll('[data-register=\"detail\"] > :not(details)')].map(n=>n.innerText).join(' '))");
 await step('The file was scanned and stored. The document has its reference, revision 1 and no downloads yet.','[data-register="detail"]');
 await evaluate("document.querySelector('[data-register=\"detail\"] details').open=true");
 await check('the audit disclosure holds the content digest and the scan engine',
  "/[0-9a-f]{64}/.test(document.querySelector('[data-register=\"detail\"] details').innerText)&&document.querySelector('[data-register=\"detail\"] details').innerText.includes('PreviewStandIn')");
 await step('The content digest, identifiers and scan details are under Audit & technical details. This preview uses a stand-in, not a real scanner.','[data-register="detail"] details');
 await click('[data-register="detail"] [data-action="withdraw"]');await set('[data-register="reason"]','Filed against the wrong counterparty');
 await step('Withdraw it with a reason. The document and its file are kept.','[data-register="change"]');
 await submit('[data-register="change"]');
 await check('a withdrawn document leaves the default list',`${message}==='TS-000001 is recorded.'&&!${table}.innerText.includes('TS-000001')`);
 await click('[data-register="withdrawn"]');await submit('.document-register form');
 await check('a withdrawn document is listed when asked for',`${table}.innerText.includes('TS-000001')&&${table}.innerText.includes('Withdrawn')`);
 await step('It is hidden by default and listed again when withdrawn documents are included.','[data-register-table]');
}
