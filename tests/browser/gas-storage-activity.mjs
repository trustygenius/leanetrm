import {withOwnedBrowser} from './owned-browser.mjs';
import {openStorageActivity,runStorageActivity} from './gas-storage-activity-flow.mjs';

await withOwnedBrowser(process.argv[2],process.argv[3],async browser=>{
 const readContract=await openStorageActivity(browser);
 await runStorageActivity(browser,undefined,readContract);
});
