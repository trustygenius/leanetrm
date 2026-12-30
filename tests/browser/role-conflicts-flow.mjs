// Run as an administrator on Users & access. Creates one account whose roles conflict and gives one up again, then makes it
// an administrator for as long as it takes to show that the one signed in cannot record a reason for their own account.
export async function checkRoleConflicts({evaluate,wait,click,set,submit,check,idle},stamp,step=async()=>{}){
 const q=selector=>`document.querySelector(${JSON.stringify(selector)})`,shown=selector=>`!!${q(selector)}?.offsetParent`;
 const name='Synthetic desk '+stamp,could='book trades and enter the prices that value them',reason='The desk has two people. Risk checks the marks each month.';
 const listed=`[...document.querySelectorAll('#admin-conflicts tbody tr')].find(r=>r.cells[0].textContent===${JSON.stringify(name)})`;
 const choose=async role=>click(`#admin-roles input[value=${role}]`);
 await click('#admin-new');await set('#admin-name',name);await set('#admin-login','synthetic_desk_'+stamp);await set('#admin-kind','human');
 await choose('trader');
 await check('a single role asks for no reason',`!${shown('#admin-conflict-fields')}`);
 await step('A new account is given the trader role. One role on its own raises no question.','#admin-roles');
 await choose('market_data_editor');
 await check('adding a role that conflicts says what one person could do and requires a reason',
  `${shown('#admin-conflict-fields')}&&${q('#admin-conflict-warning')}.textContent===${JSON.stringify(`With these roles one person could ${could}.`)}&&${q('#admin-conflict-reason')}.required`);
 await step('Adding the market data editor role would let one person book trades and enter the prices that value them.','#admin-conflict-fields');
 const accounts=await evaluate("document.querySelectorAll('#admin-members tbody tr').length");
 await evaluate(`${q('#admin-form')}.requestSubmit()`);
 await check('the account is not saved without the reason',`${q('#admin-conflict-reason')}.validity.valueMissing&&document.querySelectorAll('#admin-members tbody tr').length===${accounts}`);
 await set('#admin-conflict-reason',reason);
 await step('A small company can go ahead, but only with a reason on record.','#admin-conflict-fields');
 await submit('#admin-form');
 await check('the account is listed with what one person could do, the reason and who recorded it',
  `${shown('#admin-conflicts-card')}&&(row=>row?.cells[1].textContent==='Active'&&row.cells[2].textContent===${JSON.stringify(could)}&&row.cells[3].textContent===${JSON.stringify(reason)}&&!!row.cells[4].textContent&&!!row.cells[5].textContent)(${listed})`,
  `${q('#error')}.textContent`);
 await step('Every account with conflicting roles is listed with its reason, who recorded it and when.','#admin-conflicts');
 await check('the change records the reason',`${q('#admin-audit')}.textContent.includes(${JSON.stringify('Reason for conflicting roles: '+reason)})`);
 await check('the saved account keeps its reason without asking again',`${shown('#admin-conflict-fields')}&&!${q('#admin-conflict-reason')}.required&&${q('#admin-conflict-help')}.textContent.startsWith(${JSON.stringify('Recorded: '+reason)})`);
 await step('The account keeps its reason. A new one can replace it.','#admin-conflict-fields');
 await choose('market_data_editor');
 await check('giving up the role withdraws the question',`!${shown('#admin-conflict-fields')}`);
 await submit('#admin-form');await wait(idle);
 await check('an account without conflicting roles leaves the list',`!${listed}&&${q('#admin-audit')}.textContent.includes(${JSON.stringify(reason)})`);
 await step('Taking the role away ends the conflict. The recorded reason stays in the change history.','#admin-audit');
 const administrator=await evaluate(`${q('#admin-audit')}.querySelector('tbody tr').cells[1].textContent`);
 const open=async account=>{
  await evaluate(`[...document.querySelectorAll('#admin-members tbody tr')].find(r=>r.cells[0].textContent===${JSON.stringify(account)}).querySelector('button').click()`);
  await wait(`${q('#admin-name')}.value===${JSON.stringify(account)}`);
 };
 await choose('trader');await choose('access_administrator');await submit('#admin-form');await wait(idle);
 await open(administrator);await choose('trader');
 await check('an administrator is not asked for the reason for their own account while another can record it',
  `${shown('#admin-conflict-warning')}&&!${shown('#admin-conflict-reason')}&&${q('#admin-conflict-help')}.textContent==='Another administrator has to record the reason for your own account.'`);
 await step('An administrator cannot approve their own account while there is another administrator.','#admin-conflict-fields');
 await submit('#admin-form');
 await check('saving it is refused and says who can',`${q('#error')}.textContent.includes('Another administrator has to record the reason for your own account.')`,`${q('#error')}.textContent`);
 await step('Saving it anyway is refused.','#error');
 await open(name);await choose('access_administrator');await choose('viewer');await submit('#admin-form');await wait(idle);
}
