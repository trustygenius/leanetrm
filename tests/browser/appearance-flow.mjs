import {reloadPage} from './reload-page.mjs';

// Run in the disposable dashboard fixture. No clicks here submit layout or business operations.
export async function appearance(browser,step=async()=>{}){
 const {click,check,wait,evaluate}=browser;
 const widgets="JSON.stringify([...document.querySelectorAll('#dashboard-widgets [data-widget-id]')].map(card=>card.dataset.widgetId).sort())";
 const saved=await evaluate(widgets);
 await check('dashboard has widgets to preserve',widgets+"!=='[]'");
 const is=(skin,tone)=>`document.documentElement.dataset.skin==='${skin}'&&getComputedStyle(document.documentElement).colorScheme==='${tone}'`;
 const open=()=>click('#appearance-open');
 await check('Daybreak Grid starts in dark mode',is('daybreak','dark'));
 await step('Daybreak Grid is the default workspace theme.');
 await open();
 await check('all three themes are available',"document.querySelectorAll('[data-choose-skin]:enabled').length===3");
 await step('Choose a theme from the page header.');
 await click('[data-choose-skin="foundry"]');
 await check('Foundry Daybreak starts light',is('foundry','light'));
 await step('Foundry Daybreak uses a high-contrast industrial palette.');
 await open();await click('[data-choose-skin="energy"]');
 await check('Energy Grid starts dark',is('energy','dark'));
 await step('Energy Grid keeps the same dashboard in view.');
 await open();await click('[data-choose-tone="light"]');await click('#appearance-close');
 await check('Energy Grid is now light',is('energy','light'));
 await step('Each theme remembers its own light or dark mode.');
 await reloadPage(browser);
 await wait("!document.querySelector('#dashboard-page').hidden");
 await check('reload restores theme and mode',is('energy','light'));
 await step('Reloading restores the choice in this browser.');
 await open();await click('[data-choose-skin="daybreak"]');
 await check('Daybreak Grid retained its dark mode',is('daybreak','dark'));
 await check('the same widgets survive theme changes and reload',widgets+'==='+JSON.stringify(saved));
 await step('Return to Daybreak Grid without changing the saved layout.');
}
