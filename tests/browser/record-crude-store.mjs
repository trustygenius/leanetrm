import {withOwnedBrowser} from './owned-browser.mjs';
import {recordWorkflow} from './feature-video.mjs';
import {prepareCrudeStore,runCrudeStoreFlow} from './crude-store-flow.mjs';

await withOwnedBrowser(process.argv[2],process.argv[3],async browser=>{
 const {command,evaluate,wait,click,set,persona,idle,url,fixture:f}=browser;
 await command('Page.enable');await command('Runtime.enable');
 await command('Emulation.setDeviceMetricsOverride',{width:1440,height:1000,deviceScaleFactor:1,mobile:false});
 await command('Page.navigate',{url});await wait(idle,60000);await persona('trader');
 await click('#profile-open');await set('#zone','UTC');await click('#profile-save',60000);
 const terms=await evaluate(`(async()=>{
  const token=(await(await window.workspaceFetch('/api/bootstrap')).json()).csrfToken,workspace=await(await window.workspaceFetch('/api/workspace')).json();
  const snapshotId=workspace.frames.find(x=>workspace.initialFrameIds.includes(x.id)&&x.at.startsWith('2020-12-18')).id;
  const r=await window.workspaceFetch('/api/crude/catalog',{method:'POST',headers:{'Content-Type':'application/json','X-Preview-CSRF':token},body:JSON.stringify({snapshotId,convention:'physical_crude_fixed_volume_v1',knowledgeMode:'current'})});
  if(!r.ok)throw Error(await r.text());
  const {assignments:[assignment],profiles:[profile]}=await r.json();
  return{definitionRevisionId:assignment.definitionRevisionId,assignmentCode:assignment.code,profile:profile.code,quantityBasis:profile.quantityBasis,tolerance:profile.tolerance,discounting:profile.discounting};})()`);
 const trade=await prepareCrudeStore(browser,{...f.parties,...terms,bookId:f.bookId,deliveryCalendarPolicy:f.physicalCalendar,considerationCalendarPolicy:f.cashCalendar});
 await recordWorkflow(browser,f.frames,mark=>runCrudeStoreFlow(browser,trade,{step:async(text,selector)=>{
  await evaluate(`document.querySelector(${JSON.stringify(selector)})?.scrollIntoView({block:'center',behavior:'instant'})`);
  await evaluate("[...document.querySelectorAll('#position-details *')].find(n=>!n.children.length&&n.textContent==='Delivery progress and value')?.scrollIntoView({block:'start',behavior:'instant'})");
  await mark(text);
 }}),{holdMs:5200});
});
