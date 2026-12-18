const card='#remittance-instructions';
const rows=`[...document.querySelectorAll('${card} tbody tr')]`;
const buttons=`[...document.querySelectorAll('[data-setup=remittance-instructions-details] button')].map(b=>b.textContent).join()`;

// Opens Entities & counterparties as one account, in UTC, on the sample prices. A new account has no default close
// convention, so where the fixture records sessions it first chooses the one the sample is recorded under.
async function openAs({evaluate,wait,click,set,submit,persona,idle},login){
 await persona(login);
 await click('#profile-open');await set('#zone','UTC');await submit('#preferences-form');
 await click('#nav-market');
 if(await evaluate("(s=>!s.value&&[...s.options].some(o=>o.value==='demo_close_1600'))(document.querySelector('#close-session'))")){
  await set('#close-session','demo_close_1600');await wait(idle,30000);
 }
 await click('#example');
 await click('#nav-parties');
 await wait(`!!document.querySelector('[data-setup=remittance-instructions-new]')&&${idle}`,30000);
}

// Two people hold the opt-in remittance administrator role, granted by the access administrator in Users & access. The
// accounts are created in this browser's own session, which is the session that may then open them.
export async function openRemittanceInstructions(browser){
 const {command,evaluate,wait,click,set,submit,persona,idle,url}=browser;
 await command('Runtime.enable');await command('Page.enable');await command('Page.navigate',{url:url+'/'});
 await wait("document.querySelectorAll('.curve-button').length>0&&"+idle);
 await persona('admin');
 const stamp=Date.now(),people={};
 for(const [role,name] of [['proposer','Synthetic remittance proposer'],['approver','Synthetic remittance approver']]){
  people[role]=`remittance_${role}_${stamp}`;
  await click('#admin-new');await set('#admin-name',name);await set('#admin-login',people[role]);await set('#admin-kind','human');
  await evaluate("document.querySelector('#admin-roles input[value=remittance_administrator]').checked=true");
  await submit('#admin-form');
  await wait(`document.querySelector('#admin-members').textContent.includes(${JSON.stringify(name)})&&${idle}`,30000);
 }
 await openAs(browser,people.proposer);
 return people;
}

// Shared by the acceptance suite and the video. The optional pauses are only for reading; the business operations and
// assertions are exactly the same.
export async function proposeAndApproveRemittance(browser,people,step=async()=>{}){
 const {evaluate,wait,click,set,submit,check,idle}=browser;
 await step('Remittance instructions print on every document a legal entity issues in one currency. All data shown is synthetic.',card);
 await click('[data-setup=remittance-instructions-new]');
 await check('every remittance choice starts empty',
  "['remittance-entity','remittance-currency','remittance-effective','remittance-lines','remittance-evidence'].every(n=>document.querySelector('[data-setup-field='+n+']').value==='')");
 await evaluate(`(()=>{for(const [name,pick] of [['remittance-entity',o=>o.value!==''],['remittance-currency',o=>o.textContent.startsWith('USD')]]){
  const s=document.querySelector('[data-setup-field='+name+']');s.value=[...s.options].find(pick).value;s.dispatchEvent(new Event('change',{bubbles:true}));}})()`);
 await set('[data-setup-field=remittance-effective]','2020-01-01T00:00');
 await set('[data-setup-field=remittance-lines]','Synthetic Bank, Example City\nAccount SYN-0001');
 await set('[data-setup-field=remittance-evidence]','Synthetic bank letter');
 await step('Propose the printed lines, the time they take effect and the evidence for them.','[data-setup=remittance-instructions-form]');
 await submit('[data-setup=remittance-instructions-form]');
 await wait(`${rows}.length===1&&${idle}`,30000);
 await check('a proposal is listed awaiting approval and prints nothing yet',
  `${rows}[0].textContent.includes('Awaiting approval')&&${rows}[0].textContent.includes('Account SYN-0001')&&document.querySelector('[data-setup=remittance-instructions-message]').textContent.includes('Another person approves it')`);
 await step('The proposal is listed awaiting approval. No document prints it yet.',card);
 await click(`${card} tbody tr`);
 await check('its proposer may only withdraw it',`${buttons}==='Withdraw'`);
 await step('Revision 1 awaits approval. Its proposer may withdraw it but cannot approve it.','[data-setup=remittance-instructions-details]');
 await openAs(browser,people.approver);
 await click(`${card} tbody tr`);
 await check('another remittance administrator may approve or reject it',`${buttons}==='Approve,Reject'`);
 await step('Another remittance administrator opens the pending revision and reads its lines and evidence.','[data-setup=remittance-instructions-details]');
 await set('[data-setup-field=decision-evidence]','Synthetic call-back to the bank');
 await step('A second person checks the instructions and approves them with evidence.','[data-setup=remittance-instructions-details]');
 await click('[data-setup=remittance-instructions-approved]');
 await wait(`${rows}[0]?.textContent.includes('Approved')&&${idle}`,30000);
 await check('the approved revision is in force, names who proposed and who decided it, and offers no further decision',
  `(cells=>cells[5]==='Approved'&&cells[6]==='In force'&&cells[7]==='Synthetic remittance proposer'&&cells[8]==='Synthetic remittance approver')([...${rows}[0].cells].map(c=>c.textContent))`+
  `&&${buttons}===''&&document.querySelector('[data-setup=remittance-instructions-message]').textContent.includes('Approved remittance instructions revision 1')`);
 await step('Approved and marked in force. Documents issued from its effective time print revision 1.',card);
}
