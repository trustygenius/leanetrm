// Start with an empty Blotter, then opt into an exact saved query.
export async function withTradeQuery({command,evaluate,wait,click,set,persona,check,idle,url,shot},work,height=970){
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
  await command('Emulation.setDeviceMetricsOverride',{width:1440,height,deviceScaleFactor:1,mobile:false});
  await command('Page.navigate',{url});await wait(idle);await persona('trader');
  await click('#nav-futures');await reopen();
  await wait("document.querySelector('#blotter-books')?.options.length>0&&"+idle);
  await check('opening the Blotter offers a query without reading positions or valuations',ready+'&&'+empty,'window.queryReads.map(r=>r.path)');
  await wait("document.body.dataset.startupState==='ready'");
  await work({ready,empty,complete,reopen,saveAndRestore});
 }finally{await command('Page.removeScriptToEvaluateOnNewDocument',{identifier});}

 async function saveAndRestore(step=async()=>{}){
  await check('Active is selected on a fresh query without retrieving positions',
   "document.querySelector('#blotter-stages').value==='active'&&!document.querySelector('#blotter-revisions').value&&"+empty);
  await step('New queries start with active trades at the selected close.');
  await click('#blotter-stages-picker>summary');await click('#blotter-stages-picker .scope-all');
  await click('#blotter-stages-picker>summary');
  await click('#blotter-query-run');await wait(complete);
  await check('an explicit all-trades query reads the synthetic positions',"window.queryFacts.total>1&&!window.queryReads.find(r=>r.path==='/api/trading/positions').body.tradeFilters");
  await step('Show all trades requests the positions in this synthetic workspace.');
  await click('#blotter-new-query');await wait(ready);
  await click('#blotter-stages-picker>summary');
  await click('#blotter-stages-picker input[value=active]');
  await click('#blotter-stages-picker input[value=expired]');
  await click('#blotter-revisions-picker>summary');
  await click('#blotter-revisions-picker input[value=amended]');
  await click('#blotter-revisions-picker>summary');
  await step('Combine Expired and Amended, or clear either field to include all choices.');
  await click('#blotter-query-run');await wait(complete);
  await check('expiry and amendment reach the same position query',
   "(()=>{const f=window.queryReads.filter(r=>r.path==='/api/trading/positions').at(-1).body.tradeFilters;return f.stages.join()==='expired'&&f.revisions.join()==='amended'&&window.queryFacts.positions.every(p=>p.revision>1);})()");
  await click('#blotter-new-query');await wait(ready);await evaluate('window.queryReads=[]');
  await click('#blotter-query-run');await wait(complete);
  await check('a new query returns to active trades',"window.queryFacts.total>0&&window.queryReads.find(r=>r.path==='/api/trading/positions').body.tradeFilters.stages.join()==='active'");
  const {bookId,tradeReference,instrumentType}=await evaluate('window.queryFacts.positions[0]');
  await click('#blotter-new-query');await wait(ready);
  await click('#blotter-books-picker>summary');await click('#blotter-books-picker input[value="'+bookId+'"]');
  await click('#blotter-instrumentTypes-picker>summary');
  await wait("document.querySelector('#blotter-instrumentTypes-picker input[type=checkbox]')!==null");
  await click('#blotter-instrumentTypes-picker input[value="'+instrumentType+'"]');
  await click('#blotter-commodities-picker>summary');
  await check('the selected book offers only traded choices without reading more rows',
   "document.querySelector('#blotter-commodities').options.length>0&&window.queryReads.filter(r=>r.path==='/api/trading/positions').length===1");
  await click('#blotter-commodities-picker>summary');
  await set('#blotter-query-text',tradeReference);
  await step('Choose a book, an instrument type and a trade reference.');
  await click('#nav-market');await click('#nav-futures');await wait(ready);
  await check('an unsubmitted query keeps both the book and the search across navigation',
   `document.querySelector('#blotter-books').value===${JSON.stringify(bookId)}&&document.querySelector('#blotter-query-text').value===${JSON.stringify(tradeReference)}`);
  await evaluate('window.queryReads=[];window.previewed=false');
  await click('#blotter-query-run');await wait(complete);
  const selected=`(()=>{const facts=window.queryReads.filter(r=>r.path==='/api/trading/positions');
    const rows=[...document.querySelectorAll('#desk-positions .tabulator-row[data-row-key]')];
    return facts.length===1&&facts[0].body.tradeFilters?.stages?.join()==='active'&&JSON.stringify(facts[0].body.tradeFilters?.instrumentTypes)===JSON.stringify([${JSON.stringify(instrumentType)}])&&
      JSON.stringify(facts[0].body.bookIds)===JSON.stringify([${JSON.stringify(bookId)}])&&
    !window.previewed&&rows.length>0&&rows.every(row=>row.textContent.includes(${JSON.stringify(tradeReference)}));})()`;
  await wait(selected);
  await check('the chosen book scopes the read and only matching trade rows appear',selected);
  await step('The book and instrument type set the totals. Search narrows the rows on screen.');
  await click('#blotter-settings>summary');await set('#blotter-name','Synthetic opening query');
  await click('#blotter-startup');
  await step('Name the view and choose to open it automatically in this browser.');
  await click('#blotter-save');await wait(complete);
  await reopen();await wait(complete);
  await wait(selected);
  await check('reopening runs only the chosen query with no unfiltered preview',selected);
  await shot('blotter-query-results');
  await step('Reloading runs the saved query and shows the matching trade.');
  await click('#blotter-dock [aria-label="Close Summary"]');await click('#blotter-dock [aria-label="Close Charts"]');
  await check('closed panes free the space while matching rows stay visible',`document.querySelector('#blotter-pane-summary').hidden&&document.querySelector('#blotter-pane-charts').hidden&&${selected}`);
  await step('Close Summary and Charts to give the positions more space.');
  await click('#blotter-reset-layout');
  await check('Restore layout restores Summary and Charts without changing or rerunning the query',`!document.querySelector('#blotter-pane-summary').hidden&&!document.querySelector('#blotter-pane-charts').hidden&&${selected}`);
  await step('Restore layout brings the panes back and keeps the same results.');
 }
}
