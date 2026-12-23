import {withOwnedBrowser} from './owned-browser.mjs';
import {recordWorkflow} from './feature-video.mjs';
import {withTradeQuery} from './blotter-query-flow.mjs';

await withOwnedBrowser(process.argv[2],process.argv[3],async browser=>{
 await withTradeQuery(browser,({saveAndRestore,ready,complete})=>recordWorkflow(browser,browser.fixture.frames,async step=>{
  const {click,wait,evaluate,check,set}=browser;
  await step('Find trades lists no positions until you run a query.');
  await click('#blotter-stages-picker>summary');
  await step('Active includes unexpired trades. Select several stages or clear them all.');
  await click('#blotter-stages-picker .scope-all');
  await click('#blotter-indexes-picker>summary');
  await wait("document.querySelectorAll('#blotter-indexes-picker input[type=checkbox]').length>=2");
  await step('The index picker lists only indexes on trades in the selected books.');
  const indexes=await evaluate("Array.from(document.querySelector('#blotter-indexes').options,o=>o.value)");
  for(const code of indexes)await click('#blotter-indexes-picker input[value="'+code+'"]');
  await step('Choose multiple indexes to include trades that use any of them.');
  await click('#blotter-instrumentTypes-picker>summary');
  await click('#blotter-instrumentTypes-picker input[value=financial_swap]');
  await click('#blotter-commodities-picker>summary');
  await click('#blotter-commodities-picker input[value=test_gas]');
  await click('#blotter-commodities-picker>summary');
  await step('Select Swaps and gas to narrow the query further.');
  await click('#blotter-query-run');await wait(complete);
  await check('the combined query selects only the eight synthetic gas swaps',
   "window.queryFacts.total===8&&window.queryFacts.positions.every(p=>p.instrumentType==='financial_swap')");
  await step('The positions, totals and charts now cover the matching swaps.');
  // Count only previews and requests from the new query, after the gas results have been cleared.
  await click('#blotter-new-query');await wait(ready);await evaluate('window.queryReads=[];window.previewed=false');
  await saveAndRestore(step);
  await click('#nav-market');
  await check('the market opens on an empty query',"!document.querySelector('.market-card,.curve-button')");
  await step('Curves & prices opens with the full width available for your query.');
  await set('#commodity','test_gas');await click('#curve-query-run');
  await wait("!!document.querySelector('.market-card[data-state=priced]')");
  await step('Leave the name blank to see a whole market. The list groups these gas curves by type.');
  await click('#curve-query [data-type=futures]');await click('#curve-query-run');
  await wait("!!document.querySelector('.market-card[data-state=priced]')&&!document.querySelector('#curve-library').checkVisibility()");
  await step('Gas futures fit one group, so the cards use the full board.');
  await click('#curve-query-new');
  await set('#curve-query-text','power');await click('#curve-query-run');
  await wait("!!document.querySelector('.market-card[data-state=priced]')");
  await step('Search by name or code to see just the matching curves and prices.');
  await click('#curve-query-new');await click('#curve-query-all');
  await step('Show all curves opens the full authorized list.');
 },{holdMs:3200}),1000);
});
