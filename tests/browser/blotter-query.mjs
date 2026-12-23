import {withTradeQuery} from './blotter-query-flow.mjs';
import {idle as pageIdle} from './owned-browser.mjs';

// Scenarios that inspect positions explicitly request them. Returning to an
// existing result must leave its filters, selected trade and cached read alone.
export async function openPositions(click,wait,timeout=30000){
 await click('#nav-futures',timeout);
 await wait(`(()=>{const run=document.querySelector('#blotter-query-run');
  if(run?.checkVisibility()){if(run.disabled)return false;
   document.querySelector('#blotter-stages-picker .scope-all').click();run.click();}
  return true;})()`,timeout);
 await wait(pageIdle,timeout);
}

export async function run(browser){
 const {evaluate,wait,click,set,check,shot}=browser;
 await withTradeQuery(browser,async({ready,empty,complete,reopen,saveAndRestore})=>{
  await set('#blotter-query-text','Synthetic search');
  for(const skin of ['foundry','energy','daybreak'])for(const tone of ['light','dark']){
   await click('[data-choose-skin="'+skin+'"]');await click('[data-choose-tone="'+tone+'"]');
   await evaluate("document.querySelector('#blotter-query-text').focus()");
   await check(skin+' '+tone+' keeps the query and keyboard focus without reading trades',
    `document.documentElement.dataset.skin==='${skin}'&&document.documentElement.dataset.tone==='${tone}'&&
     document.activeElement.value==='Synthetic search'&&document.activeElement.matches(':focus')&&
     document.activeElement.scrollWidth<=document.activeElement.clientWidth+1&&${empty}`,
    "({skin:document.documentElement.dataset.skin,tone:document.documentElement.dataset.tone,focus:document.activeElement.id,value:document.activeElement.value,reads:window.queryReads.map(r=>r.path)})");
  }
  await set('#blotter-query-text','');
  await shot('blotter-query');
  await saveAndRestore();
  // A different landing page has already read sidebar views. Recheck the
  // exact saved version on first opening, even if that list is cached.
  await click('#nav-market');await reopen();
  await evaluate('window.failViews=true');await click('#nav-futures');
  await check('a failed saved-view lookup offers retry without using cached criteria',
   "document.querySelector('#blotter-query-retry').checkVisibility()&&document.querySelector('#blotter-query-run').disabled&&"+empty);
  await evaluate('window.failViews=false');await click('#blotter-query-retry');await wait(ready);
  await set('#blotter-saved','Synthetic opening query');await wait(complete);
  await click('#blotter-settings>summary');await click('#blotter-delete');await reopen();await wait(ready);
  await check('deleting the chosen view restores query-first startup',empty);
  await click('#nav-market');await evaluate('window.failDirectory=true');await click('#nav-futures');
  await check('a failed read hides stale book names and offers a retry',
   "document.querySelector('#blotter-query-retry').checkVisibility()&&document.querySelector('#blotter-query-run').disabled&&!document.querySelector('#blotter-books').options.length");
  await evaluate('window.failDirectory=false');await click('#blotter-query-retry');await wait(ready);
  await check('retrying restores the query without reading trades',empty);
  await pendingFilters(browser,complete,false);
  await click('#blotter-new-query');await wait(ready);
  await pendingFilters(browser,complete,true);
 });
}

async function pendingFilters({evaluate,click,wait,check},complete,leaveEarly){
 if(leaveEarly){
  await click('#blotter-instrumentTypes-picker>summary');
  await wait("!!document.querySelector('#blotter-instrumentTypes-picker input[value=future]')");
  await click('#blotter-instrumentTypes-picker input[value=future]');
  await click('#blotter-instrumentTypes-picker>summary');
 }
 await evaluate('window.queryReads=[];delete window.resumeValuation');
 await evaluate(`(()=>{
  const send=window.fetch;
  window.fetch=async(path,init)=>{
   if(String(path).startsWith('/api/trading/workspace')){
    window.fetch=send;
    await new Promise(resolve=>{window.resumeValuation=resolve;});
   }
   return send(path,init);
  };
 })()`);
 // The normal click helper waits for valuation to finish.
 await evaluate("document.querySelector('#blotter-query-run').click()");
 await wait("!!window.resumeValuation&&document.body.getAttribute('aria-busy')==='false'");
 await evaluate("document.querySelector('#blotter-scope').open=true;document.querySelector('#blotter-instrumentTypes-picker>summary').click()");
 await wait("document.querySelector('#blotter-instrumentTypes-picker input[value=future]')?.checkVisibility()");
 await evaluate("document.querySelector('#blotter-instrumentTypes-picker input[value=future]').click();document.querySelector('#blotter-scope').open=false");
 if(leaveEarly){
  await check('clearing a filter while pricing edits the draft',"!document.querySelector('#blotter-instrumentTypes').value");
  await evaluate("document.querySelector('#nav-market').click()");
  await wait("document.querySelector('#futures-page').hidden");
  await evaluate('window.resumeValuation()');
  await click('#nav-futures');await wait(complete);
  await check('a cancelled valuation resumes its applied filter even if the draft is empty',
   "window.queryReads.filter(r=>r.path==='/api/trading/positions').at(-1)?.body.tradeFilters?.instrumentTypes[0]==='future'&&!document.querySelector('#blotter-instrumentTypes').value");
  return;
 }
 await check('the picker accepts an edit while pricing',"document.querySelector('#blotter-instrumentTypes').value==='future'");
 await evaluate('window.resumeValuation()');await wait(complete);
 const pending="document.querySelector('#blotter-instrumentTypes').value==='future'&&!window.queryReads.some(r=>r.path==='/api/trading/positions'&&r.body.tradeFilters?.instrumentTypes.length)";
 await check('a late valuation preserves an unapplied instrument selection',pending);
 await click('#nav-market');await click('#nav-futures');await wait(complete);
 await check('returning to results leaves the selection pending until Apply',pending);
}
