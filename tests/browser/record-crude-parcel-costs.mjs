import {withOwnedBrowser} from './owned-browser.mjs';
import {recordWorkflow} from './feature-video.mjs';
import {prepareCrudeParcelCosts,runCrudeParcelCostsFlow} from './crude-parcel-costs-flow.mjs';

await withOwnedBrowser(process.argv[2],process.argv[3],async browser=>{
 const setup=await prepareCrudeParcelCosts(browser,{width:1440,height:1000});
 await recordWorkflow(browser,browser.fixture.frames,mark=>runCrudeParcelCostsFlow(browser,setup,{
  step:async(text,selector)=>{
   await browser.evaluate(`document.querySelector(${JSON.stringify(selector)})?.scrollIntoView({block:'center',behavior:'instant'})`);
   await mark(text);
  },
 }),{holdMs:3600});
});
