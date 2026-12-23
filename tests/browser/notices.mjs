// A saved-change notice describes one action; the next action clears it.
export async function run({command,evaluate,wait,click,set,submit,persona,check,idle,url}){
  await command('Runtime.enable');await command('Page.enable');await command('Emulation.setDeviceMetricsOverride',{width:1440,height:1050,deviceScaleFactor:1,mobile:false});
  await command('Page.navigate',{url:url+'/'});await wait("document.body?.dataset.startupState==='ready'&&"+idle);
  await persona('editor');await click('#nav-market');await click('#curve-query-all');
  const frame=await evaluate("(async()=>{const w=await(await window.workspaceFetch('/api/workspace')).json();return w.frames.find(f=>w.initialFrameIds.includes(f.id)&&f.at.startsWith('2020-12-15')).id;})()");
  await set('#snapshot',frame);await wait(idle);
  await evaluate("[...document.querySelectorAll('.curve-button')].find(b=>b.textContent.startsWith('Gas futures')).click()");await wait(idle);
  await click('[data-view=inputs]');await click('#source-all');await click('#inputs tbody tr:last-child button');
  // Use an untouched synthetic input, independent of earlier correction scenarios.
  await check('the notice scenario starts from one current observation version',"document.querySelectorAll('#revisions tbody tr').length===1");
  await set('#correction-value',await evaluate("[...document.querySelectorAll('#revisions tbody tr')].at(-1).cells[1].textContent.trim()==='2.5'?'2.6':'2.5'"));await submit('#correction-form');
  await check('saving a correction confirms it with a notice',"!document.querySelector('#notice').hidden&&document.querySelector('#notice').textContent.includes('Your change was saved')","[document.querySelector('#error').textContent,document.querySelector('#snapshot').selectedOptions[0]?.textContent,document.querySelector('#revision-card').hidden]");
  await click('#nav-schedules');
  await check('the next action clears the earlier saved-change notice',"document.querySelector('#notice').hidden");
  await click('#nav-market');await persona('trader');
  await check('another demo user never sees the earlier saved-change notice',"document.querySelector('#notice').hidden&&document.querySelector('#profile-label').textContent==='Trader'");
}
