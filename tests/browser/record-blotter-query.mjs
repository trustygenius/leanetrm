import {withOwnedBrowser} from './owned-browser.mjs';
import {recordWorkflow} from './feature-video.mjs';
import {withTradeQuery} from './blotter-query-flow.mjs';

await withOwnedBrowser(process.argv[2],process.argv[3],async browser=>{
 await withTradeQuery(browser,({saveAndRestore,ready,complete})=>recordWorkflow(browser,browser.fixture.frames,async step=>{
  const {click,wait,evaluate,check}=browser;
  await step('Find trades lists no positions until you run a query.');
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
  await click('#blotter-new-query');await wait(ready);await evaluate('window.queryReads=[]');
  await saveAndRestore(step);
 }),1000);
});
