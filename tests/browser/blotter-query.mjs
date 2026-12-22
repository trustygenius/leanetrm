import {idle as pageIdle} from './owned-browser.mjs';

// Scenarios that inspect positions explicitly request them. Returning to an
// existing result must leave its filters, selected trade and cached read alone.
export async function openPositions(click,wait,timeout=30000){
 await click('#nav-futures',timeout);
 await wait(`(()=>{const run=document.querySelector('#blotter-query-run');
  if(run?.checkVisibility()){if(run.disabled)return false;run.click();}
  return true;})()`,timeout);
 await wait(pageIdle,timeout);
}

// Start with an empty Blotter, then opt into an exact saved query.
export async function run({command,evaluate,wait,click,set,persona,check,idle,url,shot}){
 const {identifier}=await command('Page.addScriptToEvaluateOnNewDocument',{source:`
  window.queryReads=[];window.previewed=false;
  const send=window.fetch;
  window.fetch=async(input,init)=>{
   const path=String(input);
   if(path.startsWith('/api/trading/'))window.queryReads.push({path,body:JSON.parse(init.body)});
   if(path==='/api/table-views/blotter'&&window.failViews)return Response.json({code:'preview_error',message:'Synthetic view failure'},{status:503});
   if(path==='/api/trading/directory'&&window.failDirectory)return Response.json({kind:'invalid'});
   const response=await send(input,init);
   if(path==='/api/trading/positions'&&response.ok)window.queryFacts=await response.clone().json();
   return response;
  };
  new MutationObserver(()=>{if(document.querySelector('#blotter-facts-preview tbody tr'))window.previewed=true;}).observe(document,{childList:true,subtree:true});
 `});
 const ready="document.querySelector('#blotter-query')?.checkVisibility()&&!document.querySelector('#blotter-query-run').disabled";
 const empty="!document.querySelector('#desk-positions .tabulator-row')&&!window.previewed&&window.queryReads.every(r=>r.path==='/api/trading/directory')";
 const complete="document.querySelector('#futures-page')?.dataset.pricingState==='complete'&&"+idle;
 const reopen=async()=>{await evaluate('window.leavingQuery=true');await command('Page.reload');await wait('!window.leavingQuery&&'+idle);};
 try{
  await command('Emulation.setFocusEmulationEnabled',{enabled:true});
  await command('Emulation.setDeviceMetricsOverride',{width:1440,height:970,deviceScaleFactor:1,mobile:false});
  await command('Page.navigate',{url});await wait(idle);await persona('trader');
  await click('#nav-futures');await reopen();
  await wait("document.querySelector('#blotter-books')?.options.length>0&&"+idle);
  await check('opening the Blotter offers a query without reading positions or valuations',ready+'&&'+empty,'window.queryReads.map(r=>r.path)');
  await wait("document.body.dataset.startupState==='ready'");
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
  await click('#blotter-query-run');await wait(complete);
  await check('an explicit all-trades query reads the synthetic positions','window.queryFacts.total>1');
  const {bookId,tradeReference}=await evaluate('window.queryFacts.positions[0]');
  await click('#blotter-new-query');await wait(ready);
  await click('#blotter-books-picker>summary');await click('#blotter-books-picker input[value="'+bookId+'"]');
  await set('#blotter-query-text',tradeReference);
  await click('#nav-market');await click('#nav-futures');await wait(ready);
  await check('an unsubmitted query keeps both the book and the search across navigation',
   `document.querySelector('#blotter-books').value===${JSON.stringify(bookId)}&&document.querySelector('#blotter-query-text').value===${JSON.stringify(tradeReference)}`);
  await evaluate('window.queryReads=[];window.previewed=false');
  await click('#blotter-query-run');await wait(complete);
  const selected=`(()=>{const facts=window.queryReads.filter(r=>r.path==='/api/trading/positions');
    const rows=[...document.querySelectorAll('#desk-positions .tabulator-row[data-row-key]')];
    return facts.length===1&&JSON.stringify(facts[0].body.bookIds)===JSON.stringify([${JSON.stringify(bookId)}])&&
    !window.previewed&&rows.length>0&&rows.every(row=>row.textContent.includes(${JSON.stringify(tradeReference)}));})()`;
  await wait(selected);
  await check('the chosen book scopes the read and only matching trade rows appear',selected);
  await click('#blotter-settings>summary');await set('#blotter-name','Synthetic opening query');
  await click('#blotter-startup');await click('#blotter-save');await wait(complete);
  await reopen();await wait(complete);
  await wait(selected);
  await check('reopening runs only the chosen query with no unfiltered preview',selected);
  await shot('blotter-query-results');
  await click('#blotter-dock [aria-label="Close Summary"]');await click('#blotter-dock [aria-label="Close Charts"]');
  await check('closed panes free the space while matching rows stay visible',`document.querySelector('#blotter-pane-summary').hidden&&document.querySelector('#blotter-pane-charts').hidden&&${selected}`);
  await click('#blotter-reset-layout');
  await check('Restore layout restores Summary and Charts without changing or rerunning the query',`!document.querySelector('#blotter-pane-summary').hidden&&!document.querySelector('#blotter-pane-charts').hidden&&${selected}`);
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
 }finally{await command('Page.removeScriptToEvaluateOnNewDocument',{identifier});}
}
