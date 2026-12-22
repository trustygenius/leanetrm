import {withOwnedBrowser} from './owned-browser.mjs';
import {recordWorkflow} from './feature-video.mjs';
import {withTradeQuery} from './blotter-query-flow.mjs';

await withOwnedBrowser(process.argv[2],process.argv[3],async browser=>{
 await withTradeQuery(browser,({saveAndRestore})=>recordWorkflow(browser,browser.fixture.frames,saveAndRestore),1000);
});
