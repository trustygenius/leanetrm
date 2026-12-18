import {withOwnedBrowser} from './owned-browser.mjs';
import {recordWorkflow} from './feature-video.mjs';
import {openStorageActivity,runStorageActivity} from './gas-storage-activity-flow.mjs';

await withOwnedBrowser(process.argv[2],process.argv[3],async browser=>{
 await openStorageActivity(browser);
 await recordWorkflow(browser,browser.fixture.frames,mark=>runStorageActivity(browser,async(text,selector)=>{
  await browser.evaluate(`document.querySelector(${JSON.stringify(selector)}).scrollIntoView({block:'start',behavior:'instant'})`);
  await mark(text);
 }),{holdMs:4000});
});
