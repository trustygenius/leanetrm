import {appearance} from './appearance-flow.mjs';
import {withOwnedBrowser} from './owned-browser.mjs';
import {openDashboard,dashboardWidgets} from './dashboard-widgets-flow.mjs';

export async function run(browser){await openDashboard(browser);await dashboardWidgets(browser);await appearance(browser);}

if(process.argv[1]?.endsWith('/dashboard-widgets.mjs'))console.log(`${await withOwnedBrowser(process.argv[2],process.argv[3],run)} dashboard widget browser checks passed.`);
