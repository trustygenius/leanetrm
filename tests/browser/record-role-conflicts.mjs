import {withOwnedBrowser} from './owned-browser.mjs';
import {recordWorkflow} from './feature-video.mjs';
import {checkRoleConflicts} from './role-conflicts-flow.mjs';

await withOwnedBrowser(process.argv[2],process.argv[3],async browser=>{
 const {command,wait,persona,evaluate,idle,url}=browser;
 await command('Runtime.enable');await command('Page.enable');
 await command('Emulation.setDeviceMetricsOverride',{width:1440,height:1000,deviceScaleFactor:1,mobile:false});
 await command('Page.navigate',{url:url+'/'});
 await wait("!!document.querySelector('#profile-open')&&"+idle,30000);
 await persona('admin');
 await recordWorkflow(browser,browser.fixture.frames,mark=>checkRoleConflicts(browser,'one',async(text,selector)=>{
  await evaluate(`document.querySelector(${JSON.stringify(selector)}).scrollIntoView({block:'center',behavior:'instant'})`);
  await mark(text);
 }));
});
