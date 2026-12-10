import {withOwnedBrowser} from './owned-browser.mjs';
import {prepareCrudeParcelCosts,runCrudeParcelCostsFlow} from './crude-parcel-costs-flow.mjs';

await withOwnedBrowser(process.argv[2],process.argv[3],async browser=>{
 const setup=await prepareCrudeParcelCosts(browser,{width:1440,height:1000});
 await runCrudeParcelCostsFlow(browser,setup);
});
