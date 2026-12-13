import {withOwnedBrowser} from './owned-browser.mjs';
import {recordWorkflow} from './feature-video.mjs';
import {openIsoMarkets,runIsoMarketsUiFlow} from './iso-markets-ui-flow.mjs';

await withOwnedBrowser(process.argv[2],process.argv[3],async browser=>{
 await browser.command('Emulation.setDeviceMetricsOverride',{width:1440,height:1000,deviceScaleFactor:1,mobile:false});
 await openIsoMarkets(browser);
 await recordWorkflow(browser,browser.fixture.frames,mark=>runIsoMarketsUiFlow(browser,async(text,selector)=>{
  await browser.evaluate(`document.querySelector(${JSON.stringify(selector)})?.scrollIntoView({block:'center',behavior:'instant'})`);
  await mark(text);
 }));
});
