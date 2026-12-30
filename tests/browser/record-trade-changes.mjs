import {withOwnedBrowser} from './owned-browser.mjs';
import {recordWorkflow} from './feature-video.mjs';
import {openTradeChanges,runTradeChangesFlow} from './trade-changes-flow.mjs';

await withOwnedBrowser(process.argv[2],process.argv[3],async browser=>{
 await openTradeChanges(browser);
 await recordWorkflow(browser,browser.fixture.frames,mark=>runTradeChangesFlow(browser,'one',async(text,selector)=>{
  await browser.evaluate(`document.querySelector(${JSON.stringify(selector)}).scrollIntoView({block:'center',behavior:'instant'})`);
  await mark(text);
 }));
});
