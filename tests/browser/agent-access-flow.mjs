// Run against a published gas agent in an owned workspace. Only the trader
// holds the extra operating permissions and has granted the agent access.
export async function checkAgentAccess({evaluate,wait,check,idle},name,step=async()=>{}){
 const inspect=async person=>{
  const row=`[...document.querySelectorAll('#admin-members tbody tr')].find(r=>r.cells[0].textContent===${JSON.stringify(person)})`;
  await evaluate(`${row}.querySelector('[data-agent-access]').click()`);
  await wait(`${idle}&&!document.querySelector('#admin-agent-access-card').hidden&&document.querySelector('#admin-agent-access-title').textContent.includes(${JSON.stringify(person)})`);
 };
 const agent=`[...document.querySelectorAll('#admin-agent-access tbody tr')].find(r=>r.cells[0].textContent.includes(${JSON.stringify(name)}))`;
 const permission=`[...document.querySelectorAll('#admin-agent-permissions tbody tr')].find(r=>r.cells[0].textContent==='Record Gas Owned Holdings')`;
 await step('Open Users & access to check the saved roles of two synthetic accounts.','#admin-members');
 await inspect('Synthetic risk');
 await check('An allowed role alone cannot grant access to a gas agent',`${agent}.innerText.includes('Blocked')&&${agent}.innerText.includes('grant')`);
 await step('The risk analyst has an eligible role but lacks a required permission and a covering grant.','#admin-agent-access');
 await evaluate(`${agent}.click()`);
 await check('The agent holds the operating permission the analyst lacks',`${permission}.cells[1].textContent==='Blocked'&&${permission}.cells[2].textContent==='None'&&${permission}.cells[3].textContent==='Gas lifecycle operator'`);
 await step('Recording gas holdings requires authority from the person and the agent.','#admin-agent-permissions');
 await inspect('Synthetic trader');
 await check('The trader’s combined roles and explicit consent allow a new request',`${agent}.cells[1].textContent==='Allowed'&&document.querySelector('#admin-agent-details').hidden`);
 await step('The trader supplied a grant and holds the missing permission through a second role.','#admin-agent-access');
 await evaluate(`${agent}.click()`);
 await check('The selected version permits workspace proposals under separate approval',`[...document.querySelectorAll('#admin-agent-tools tbody tr')].some(r=>r.cells[0].textContent==='Propose changes for authorization'&&r.cells[1].textContent==='Allowed')`);
 await step('Inspect the enabled tools. Proposed changes still require user approval.','#admin-agent-tools');
 await check('Combined roles and consent cover the operating permission',`${permission}.cells[1].textContent==='Allowed'&&${permission}.cells[2].textContent!=='None'&&${permission}.cells[4].textContent==='Yes'`);
 await step('Compare which roles supply each permission and what the grant covers.','#admin-agent-permissions');
}
