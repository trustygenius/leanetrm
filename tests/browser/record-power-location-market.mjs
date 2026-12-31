import {withOwnedBrowser} from './owned-browser.mjs';
import {recordWorkflow} from './feature-video.mjs';
import {openHub,runPowerLocationMarketFlow} from './power-location-market-flow.mjs';

await withOwnedBrowser(process.argv[2],process.argv[3],async browser=>{
 await openHub(browser);
 await recordWorkflow(browser,browser.fixture.frames,mark=>runPowerLocationMarketFlow(browser,async(text,selector)=>{
  if(selector)await browser.evaluate(`document.querySelector(${JSON.stringify(selector)}).scrollIntoView({block:'center',behavior:'instant'})`);
  await mark(text);
 }));
});
