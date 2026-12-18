import {withOwnedBrowser} from './owned-browser.mjs';
import {recordWorkflow} from './feature-video.mjs';
import {openDashboard} from './dashboard-widgets-flow.mjs';
import {appearance} from './appearance-flow.mjs';

await withOwnedBrowser(process.argv[2],process.argv[3],async browser=>{
 await openDashboard(browser,{width:1440,height:1000});
 await browser.evaluate("document.querySelector('#dashboard-add details').open=true");
 await browser.set('#dashboard-add select[aria-label="Widget kind"]','curve_browser');
 await browser.submit('#dashboard-add form');
 await browser.wait("!!document.querySelector('.dashboard-records tbody tr')&&"+browser.idle);
 await recordWorkflow(browser,browser.fixture.frames,mark=>appearance(browser,mark));
});
