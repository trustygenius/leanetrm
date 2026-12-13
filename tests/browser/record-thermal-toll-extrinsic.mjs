import {withOwnedBrowser} from './owned-browser.mjs';
import {recordWorkflow} from './feature-video.mjs';
import {openThermalTollExtrinsic,runThermalTollExtrinsicFlow} from './thermal-toll-extrinsic-flow.mjs';

await withOwnedBrowser(process.argv[2],process.argv[3],async browser=>{
 const booked=await openThermalTollExtrinsic(browser,{width:1440,height:1000});
 await recordWorkflow(browser,browser.fixture.frames,mark=>runThermalTollExtrinsicFlow(browser,booked,async(text,selector)=>{
  await browser.evaluate(`(()=>{
   const target=${JSON.stringify(selector)};
   const node=target.startsWith('heading:')
    ? [...document.querySelectorAll('#thermal-toll-extrinsic-panel h4')].find(h=>h.textContent?.includes(target.slice(8)))?.parentElement
    : document.querySelector(target);
   node?.scrollIntoView({block:'start',behavior:'instant'});
  })()`);
  await mark(text);
 }),{holdMs:4200});
});
