import {withOwnedBrowser} from './owned-browser.mjs';
import {recordWorkflow} from './feature-video.mjs';
import {q} from './assistant-answer-flow.mjs';
import {checkAskView,openAskSettings,prepareAskView} from './ask-view-flow.mjs';

await withOwnedBrowser(process.argv[2],process.argv[3],async browser=>{
 const {command,wait,evaluate,idle,url}=browser,fixture=await prepareAskView(url,'demo');
 await command('Runtime.enable');await command('Page.enable');
 await command('Emulation.setDeviceMetricsOverride',{width:1440,height:1000,deviceScaleFactor:1,mobile:false});
 await command('Page.navigate',{url:url+'/'});
 await wait("!!document.querySelector('#profile-open')&&"+idle,30000);
 await openAskSettings(browser);
 await recordWorkflow(browser,browser.fixture.frames,mark=>checkAskView(browser,fixture,async(text,selector)=>{
  await evaluate(`${q(selector)}.scrollIntoView({block:'nearest',behavior:'instant'})`);
  await mark(text);
 }));
});
