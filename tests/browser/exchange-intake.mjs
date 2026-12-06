export async function run({command,evaluate,wait,click,set,persona,check,shot,idle,url}){
 await command('Runtime.enable');await command('Page.enable');
 await command('Emulation.setDeviceMetricsOverride',{width:1440,height:1050,deviceScaleFactor:1,mobile:false});
 await command('Page.navigate',{url:url+'/'});
 await wait("document.querySelector('#nav-exchange-intake')&&"+idle,30000);

 await persona('editor');
 await click('#nav-exchange-intake');
 await wait("!document.querySelector('#exchange-intake-page').hidden&&"+idle,20000);

 await check('Exchange intake shows explicit test-data warning and summary tiles',
  "!document.querySelector('[data-exchange=\"synthetic-bar\"]').hidden&&document.querySelector('[data-exchange=\"synthetic-bar\"]').textContent.includes('Offline test data')&&document.querySelector('#error').hidden");

 // Import CME Rev 1 on default preview business date (2020-12-18 -> SYN_NG_202101)
 await click('[data-exchange="import-cme-1"]');
 await wait("document.querySelector('[data-exchange-table=\"settlements\"]')?.textContent.includes('SYN_NG_202101')&&"+idle,20000);
 await check('Staged CME Rev 1 settlements render in the shared filterable data grid',
  "document.querySelector('[data-exchange-table=\"settlements\"]').textContent.includes('SYN_NG_202101')&&document.querySelector('[data-exchange-table=\"settlements\"]').textContent.includes('3.275')&&document.querySelector('#error').hidden");

 // Select SYN_NG_202101 Rev 1 row and create explicit contract mapping via prefill button
 await evaluate(`(()=>{const rows=[...document.querySelectorAll('[data-exchange-table="settlements"] .tabulator-row[data-row-key]')];const target=rows.find(r=>r.textContent.includes('SYN_NG_202101')&&r.textContent.includes('3.275'));if(!target)throw Error('Missing SYN_NG_202101 Rev 1 row');target.click();})()`);
 await wait("!!document.querySelector('[data-exchange=\"prefill-mapping\"]')&&"+idle,15000);
 await click('[data-exchange="prefill-mapping"]');
 await wait("!!document.querySelector('[data-exchange=\"mapping-form\"]')&&"+idle,15000);
 const gasOption=await evaluate("Array.from(document.querySelector('[data-exchange=\"map-series\"]').options).find(o=>o.textContent.includes('series_1'))?.value||''");
 if(!gasOption)throw Error('Expected sealed series_1 choice in native series selector');
 await set('[data-exchange="map-series"]',gasOption);
 await click('[data-exchange="mapping-save"]');
 await wait("document.querySelector('[data-exchange-table=\"mappings\"]')?.textContent.includes('SYN_NG_202101')&&"+idle,20000);
 await check('Explicit contract mapping saves and appears in mappings grid',
  "document.querySelector('[data-exchange-table=\"mappings\"]').textContent.includes('SYN_NG_202101')&&document.querySelector('[data-exchange-table=\"mappings\"]').textContent.includes('series_1')&&document.querySelector('#error').hidden");

 // Return to Settlements, select SYN_NG_202101 Rev 1, promote into native market_data.observations
 await click('[data-exchange-tab="settlements"]');
 await wait("document.querySelector('[data-exchange-table=\"settlements\"]')?.textContent.includes('SYN_NG_202101')&&"+idle,15000);
 await evaluate(`(()=>{const rows=[...document.querySelectorAll('[data-exchange-table="settlements"] .tabulator-row[data-row-key]')];const target=rows.find(r=>r.textContent.includes('SYN_NG_202101')&&r.textContent.includes('3.275'));if(!target)throw Error('Missing SYN_NG_202101 Rev 1 row');target.click();})()`);
 await wait("!!document.querySelector('[data-exchange=\"promote-submit\"]')&&"+idle,15000);
 await click('[data-exchange="promote-submit"]');
 await wait("!!document.querySelector('[data-exchange=\"promotion-receipt\"]')&&"+idle,20000);
 await check('Promoting Rev 1 displays native observation receipt without errors',
  "document.querySelector('[data-exchange=\"promotion-receipt\"]').textContent.includes('Observation ID')&&document.querySelector('#error').hidden");

 // Import CME Rev 2 correction and verify backend-computed previous price and delta
 await click('[data-exchange="import-cme-2"]');
 await wait("[...document.querySelectorAll('[data-exchange-table=\"settlements\"] .tabulator-row[data-row-key]')].some(r=>r.textContent.includes('SYN_NG_202101')&&r.textContent.includes('3.295'))&&"+idle,20000);
 await check('CME Rev 2 correction shows backend-computed previous price (3.275) and delta (+0.02)',
  "[...document.querySelectorAll('[data-exchange-table=\"settlements\"] .tabulator-row[data-row-key]')].some(r=>r.textContent.includes('SYN_NG_202101')&&r.textContent.includes('3.295')&&r.textContent.includes('+0.02'))&&document.querySelector('#error').hidden");

 // Select SYN_NG_202101 Rev 2 row and promote the linked correction
 await evaluate(`(()=>{const rows=[...document.querySelectorAll('[data-exchange-table="settlements"] .tabulator-row[data-row-key]')];const target=rows.find(r=>r.textContent.includes('SYN_NG_202101')&&r.textContent.includes('3.295'));if(!target)throw Error('Missing SYN_NG_202101 Rev 2 row');target.click();})()`);
 await wait("!!document.querySelector('[data-exchange=\"promote-submit\"]')&&"+idle,15000);
 await click('[data-exchange="promote-submit"]');
 await wait("!!document.querySelector('[data-exchange=\"promotion-receipt\"]')&&document.querySelector('[data-exchange=\"promotion-receipt\"]').textContent.includes('Corrects observation')&&"+idle,20000);
 await check('Promoting Rev 2 shows linked Corrects observation native receipt',
  "document.querySelector('[data-exchange=\"promotion-receipt\"]').textContent.includes('Corrects observation')&&document.querySelector('#error').hidden");
 await shot('exchange-intake-settlements');

 // Import CME clearing statement for 2020-12-18 and run reconciliation (Matched + CoverageIncomplete)
 const beforeStatements=await evaluate("Number(document.querySelector('[data-exchange-tile=\"statements\"] strong').textContent)");
 await click('[data-exchange="import-stmt-cme"]');
 await wait(`Number(document.querySelector('[data-exchange-tile="statements"] strong').textContent)>${beforeStatements}&&`+idle,20000);
 await click('[data-exchange-tab="statements"]');
 await wait("document.querySelector('[data-exchange-table=\"statements\"]')?.textContent.includes('CME-STMT-20201218-01')&&"+idle,15000);
 await evaluate(`(()=>{const rows=[...document.querySelectorAll('[data-exchange-table="statements"] .tabulator-row[data-row-key]')];const target=rows.find(r=>r.textContent.includes('CME-STMT-20201218-01'));if(!target)throw Error('Missing CME-STMT-20201218-01 row');target.click();})()`);
 await wait("!!document.querySelector('[data-exchange=\"reconcile-synthetic\"]')&&"+idle,15000);
 await click('[data-exchange="reconcile-synthetic"]');
 await wait("document.querySelector('[data-exchange=\"reconcile-status\"]')?.dataset.status==='CoverageIncomplete'&&"+idle,20000);
 await check('Blank assessed variation margin surfaces CoverageIncomplete and explicit positionBasis notice',
  "document.querySelector('[data-exchange=\"reconcile-status\"]').dataset.status==='CoverageIncomplete'&&document.querySelector('[data-exchange=\"reconcile-position-basis\"]')?.dataset.basis==='StatementReportedPositionsOnly'&&document.querySelector('#error').hidden");

 await set('[data-exchange="reconcile-vm"]','1600.00');
 await click('[data-exchange="reconcile-synthetic"]');
 await wait("document.querySelector('[data-exchange=\"reconcile-status\"]')?.dataset.status==='Matched'&&"+idle,20000);
 await check('Synthetic SPAN 2 proxy reconciliation with explicit VM 1600.00 matches CME clearing statement (27071 / 24610 USD)',
  "document.querySelector('[data-exchange=\"reconcile-status\"]').dataset.status==='Matched'&&document.querySelector('[data-exchange=\"reconcile-margin-summary\"]').textContent.includes('27071 / 24610 USD')&&document.querySelector('#error').hidden");
 await shot('exchange-intake-clearing');

 // Reload page and verify persisted state survives reload cleanly
 await command('Page.reload',{ignoreCache:true});
 await wait("document.querySelector('#nav-exchange-intake')&&"+idle,30000);
 await click('#nav-exchange-intake');
 await wait("document.querySelector('[data-exchange-table=\"settlements\"]')?.textContent.includes('SYN_NG_202101')&&"+idle,20000);
 await check('Persisted exchange intake state survives full browser reload',
  "Number(document.querySelector('[data-exchange-tile=\"promoted\"] strong').textContent)>=2&&Number(document.querySelector('[data-exchange-tile=\"statements\"] strong').textContent)>=1&&document.querySelector('#error').hidden");

 // D529: Editor imports synthetic CME STP Rev 1 + Rev 2; sees Executions (STP) staging view only and never Account mappings
 const beforeExecs1=await evaluate("Number(document.querySelector('[data-exchange-tile=\"executions\"] strong')?.textContent||0)");
 await click('[data-exchange="import-stp-cme-1"]');
 await wait(`Number(document.querySelector('[data-exchange-tile="executions"] strong')?.textContent||0)>${beforeExecs1}&&document.querySelector('[data-exchange="message"]')?.textContent.includes('CME STP Rev 1 imported')&&`+idle,20000);
 const beforeExecs2=await evaluate("Number(document.querySelector('[data-exchange-tile=\"executions\"] strong')?.textContent||0)");
 await click('[data-exchange="import-stp-cme-2"]');
 await wait(`Number(document.querySelector('[data-exchange-tile="executions"] strong')?.textContent||0)>${beforeExecs2}&&document.querySelector('[data-exchange="message"]')?.textContent.includes('CME STP Rev 2 imported')&&`+idle,20000);
 await click('[data-exchange-tab="executions"]');
 await wait("document.querySelector('[data-exchange-table=\"executions\"]')?.textContent.includes('CME-SYNTH-20201218-1001')&&"+idle,15000);
 await check('Editor sees staged CME STP executions without account mappings or trade-booking controls',
  "document.querySelector('[data-exchange-tab=\"account-mappings\"]').hidden&&!document.querySelector('[data-exchange=\"book-execution-form\"]')&&document.querySelector('[data-exchange=\"execution-detail\"]').textContent.includes('trade-read and trade-booking authority')&&document.querySelector('#error').hidden");

 // Switch to trader: map CME external account to Book A, then book Rev 2 Future (+10 @ 3.275) into native trading ledger
 await persona('trader');
 await click('#nav-exchange-intake');
 await wait("document.querySelector('[data-exchange-tab=\"executions\"]')?.hidden===false&&"+idle,20000);
 const beforeBooked=await evaluate("Number(document.querySelector('[data-exchange-tile=\"booked-executions\"] strong')?.textContent||0)");
 await click('[data-exchange-tab="executions"]');
 await wait("document.querySelector('[data-exchange-table=\"executions\"]')?.textContent.includes('CME-SYNTH-20201218-1001')&&"+idle,15000);
 await evaluate(`(()=>{const rows=[...document.querySelectorAll('[data-exchange-table="executions"] .tabulator-row[data-row-key]')];const target=rows.find(r=>r.textContent.includes('CME-SYNTH-20201218-1001')&&r.textContent.includes('3.275'));if(!target)throw Error('Missing CME-SYNTH-20201218-1001 Rev 2 row');target.click();})()`);
 await wait("(!!document.querySelector('[data-exchange=\"prefill-account-mapping\"]')||!!document.querySelector('[data-exchange=\"book-execution-form\"]'))&&"+idle,15000);
 const needsAccountMap=await evaluate("!!document.querySelector('[data-exchange=\"prefill-account-mapping\"]')");
 if(needsAccountMap){
  await click('[data-exchange="prefill-account-mapping"]');
  await wait("!!document.querySelector('[data-exchange=\"account-mapping-form\"]')&&"+idle,15000);
  await evaluate(`(()=>{
   const pick=(sel,pred)=>{const s=document.querySelector(sel);const opt=[...s.options].find(pred);if(!opt)throw Error('Missing option for '+sel);s.value=opt.value;s.dispatchEvent(new Event('change',{bubbles:true}));};
   pick('[data-exchange="acct-map-book"]',o=>o.textContent.includes('Book A'));
   pick('[data-exchange="acct-map-entity"]',o=>o.value!=='');
   pick('[data-exchange="acct-map-counterparty"]',o=>o.value!=='');
   pick('[data-exchange="acct-map-clearing-broker"]',o=>o.value!=='');
  })()`);
  await click('[data-exchange="account-mapping-save"]');
  await wait("document.querySelector('[data-exchange-table=\"account-mappings\"]')?.textContent.includes('ACCT-01')&&"+idle,20000);
  await click('[data-exchange-tab="executions"]');
  await wait("document.querySelector('[data-exchange-table=\"executions\"]')?.textContent.includes('CME-SYNTH-20201218-1001')&&"+idle,15000);
  await evaluate(`(()=>{const rows=[...document.querySelectorAll('[data-exchange-table="executions"] .tabulator-row[data-row-key]')];const target=rows.find(r=>r.textContent.includes('CME-SYNTH-20201218-1001')&&r.textContent.includes('3.275'));if(!target)throw Error('Missing CME-SYNTH-20201218-1001 Rev 2 row');target.click();})()`);
  await wait("!!document.querySelector('[data-exchange=\"book-execution-form\"]')&&"+idle,15000);
 }
 const gasFutureOpt=await evaluate("Array.from(document.querySelector('[data-exchange=\"book-contract\"]').options).find(o=>o.textContent.includes('test_gas_202101'))?.value||''");
 if(!gasFutureOpt)throw Error('Expected eligible native test_gas_202101 futures contract in book-contract selector');
 await set('[data-exchange="book-contract"]',gasFutureOpt);
 await click('[data-exchange="book-execution-submit"]');
 await wait("!!document.querySelector('[data-exchange=\"booking-receipt\"]')&&"+idle,20000);
 await check('Trader books CME STP Rev 2 Future into native Book A trade and sees persistent receipt',
  "document.querySelector('[data-exchange=\"booking-receipt\"]').textContent.includes('Book A')&&document.querySelector('[data-exchange=\"booking-receipt\"]').textContent.includes('10 lots @ 3.275')&&document.querySelector('#error').hidden");
 await shot('exchange-intake-stp-booking');

 // D543: a later exchange revision of a booked stream is listed under Changes after booking and applied on review
 await wait("[...document.querySelectorAll('[data-exchange-table=\"follow-ups\"] .tabulator-row[data-row-key]')].some(r=>r.textContent.includes('AMD-1'))&&"+idle,15000);
 const beforeChanges=await evaluate("Number(document.querySelector('[data-exchange-tile=\"follow-ups\"] strong').textContent)");
 await evaluate(`(()=>{const rows=[...document.querySelectorAll('[data-exchange-table="follow-ups"] .tabulator-row[data-row-key]')];const target=rows.find(r=>r.textContent.includes('AMD-2'));if(!target)throw Error('Missing AMD-2 cancellation');target.click();})()`);
 await wait("document.querySelector('[data-exchange=\"execution-detail\"]')?.textContent.includes('Cancelling a booked trade is not supported yet')&&"+idle,15000);
 await evaluate(`(()=>{const rows=[...document.querySelectorAll('[data-exchange-table="follow-ups"] .tabulator-row[data-row-key]')];const target=rows.find(r=>r.textContent.includes('AMD-1'));if(!target)throw Error('Missing AMD-1 amendment');target.click();})()`);
 await wait("!!document.querySelector('[data-exchange=\"amend-execution-form\"]')&&"+idle,15000);
 await set('[data-exchange="amend-reason"]','Exchange price correction');
 await click('[data-exchange="amend-execution-submit"]');
 await wait("!!document.querySelector('[data-exchange=\"amendment-receipt\"]')&&"+idle,20000);
 await check('Trader applies a later exchange revision to the booked trade and sees the amendment receipt',
  `document.querySelector('[data-exchange="amendment-receipt"]').textContent.includes('Applied to the booked trade')&&document.querySelector('[data-exchange="amendment-receipt"]').textContent.includes('8 lots @ 3.3')&&Number(document.querySelector('[data-exchange-tile="follow-ups"] strong').textContent)===${beforeChanges}-1&&document.querySelector('#error').hidden`);
 await shot('exchange-intake-stp-amendment');

 // Reload page as trader and verify booked STP trade receipt survives reload
 await command('Page.reload',{ignoreCache:true});
 await wait("document.querySelector('#nav-exchange-intake')&&"+idle,30000);
 await click('#nav-exchange-intake');
 await wait(`Number(document.querySelector('[data-exchange-tile="booked-executions"] strong')?.textContent||0)>${beforeBooked}&&`+idle,20000);
 await check('Booked STP trade count survives full reload for trader',
  `Number(document.querySelector('[data-exchange-tile="booked-executions"] strong').textContent)>${beforeBooked}&&document.querySelector('#error').hidden`);

 // Viewer identity sees persisted settlement/clearing tables read-only with synthetic bar, file importer, write forms, STP tabs AND Risk -> Margin hidden
 await persona('viewer');
 await click('#nav-exchange-intake');
 await wait("document.querySelector('[data-exchange-table=\"settlements\"]')?.textContent.includes('SYN_NG_202101')&&"+idle,20000);
 await check('Viewer inspects persisted exchange intake read-only without file importer, synthetic import, promotion, STP tabs or Margin nav',
  "document.querySelector('[data-exchange=\"file-importer\"]').hidden&&document.querySelector('[data-exchange=\"synthetic-bar\"]').hidden&&!document.querySelector('[data-exchange=\"promote-form\"]')&&document.querySelector('[data-exchange-tab=\"executions\"]').hidden&&document.querySelector('[data-exchange-tab=\"account-mappings\"]').hidden&&document.querySelector('#nav-margin').hidden&&document.querySelector('#error').hidden");

 // D532: Editor stages a retained settlement file via the hosted-safe exchange file importer UI
 await persona('editor');
 await click('#nav-exchange-intake');
 await wait("document.querySelector('[data-exchange=\"file-importer\"]')?.hidden===false&&"+idle,20000);
 const beforeOpBatches=await evaluate("Number(document.querySelector('[data-exchange-tile=\"batches\"] strong').textContent)");
 await click('[data-exchange="import-template"]');
 await wait("document.querySelector('[data-exchange=\"import-filename\"]')?.value.startsWith('settlements-')&&"+idle,10000);
 await evaluate(`(()=>{
  const p=document.querySelector('[data-exchange="import-payload"]');
  const obj=JSON.parse(p.value);
  obj.settlements[0].contractCode='SYN_NG_OP_FILE';
  obj.settlements[0].price='3.315';
  p.value=JSON.stringify(obj,null,2);
  p.dispatchEvent(new Event('input',{bubbles:true}));
 })()`);
 await click('[data-exchange="import-submit"]');
 await wait(`Number(document.querySelector('[data-exchange-tile="batches"] strong').textContent)>${beforeOpBatches}&&document.querySelector('[data-exchange-table="settlements"]')?.textContent.includes('SYN_NG_OP_FILE')&&`+idle,20000);
 await check('Exchange file importer stages document under Operator-uploaded file provenance',
  "document.querySelector('[data-exchange-table=\"settlements\"]').textContent.includes('SYN_NG_OP_FILE')&&document.querySelector('[data-exchange-table=\"settlements\"]').textContent.includes('Operator-uploaded file')&&document.querySelector('#error').hidden");

 // D532: Risk persona reconciles a clearing statement against live internal futures books with ECharts charts
 await persona('risk');
 await click('#nav-exchange-intake');
 await wait("document.querySelector('[data-exchange-tab=\"statements\"]')&&"+idle,20000);
 await click('[data-exchange-tab="statements"]');
 await wait("[...document.querySelectorAll('[data-exchange-table=\"statements\"] .tabulator-row[data-row-key]')].some(r=>r.textContent.includes('CME-STMT-20201218-01'))&&"+idle,15000);
 await evaluate(`(()=>{const rows=[...document.querySelectorAll('[data-exchange-table="statements"] .tabulator-row[data-row-key]')];const target=rows.find(r=>r.textContent.includes('CME-STMT-20201218-01'));if(!target)throw Error('Missing CME-STMT-20201218-01 reconciliation fixture');target.click();})()`);
 await wait("!!document.querySelector('[data-exchange=\"reconcile-internal-books\"]')&&"+idle,20000);
 const reconciliationBook=await evaluate("Array.from(document.querySelector('[data-exchange=\"reconcile-book\"]').options).find(o=>o.textContent.startsWith('Book A ('))?.value||''");
 if(!reconciliationBook)throw Error('Expected Book A reconciliation scope');
 await set('[data-exchange="reconcile-book"]',reconciliationBook);
 await set('[data-exchange="reconcile-shock"]','0.10');
 await click('[data-exchange="reconcile-internal-books"]');
 await wait("!document.querySelector('[data-exchange=\"message\"]')?.textContent.startsWith('Running clearing statement reconciliation')&&"+idle,25000);
 // The API unit-mismatch fixture deliberately maps this statement's crude and gas contracts to one series.
 await check('Ambiguous clearing mappings are refused without invented reconciliation results',
  "document.querySelector('[data-exchange=\"message\"]').textContent.includes('Several clearing contracts map to the same internal position')&&!document.querySelector('[data-exchange=\"reconcile-position-basis\"]')&&document.querySelector('#error').hidden");
 await evaluate(`(()=>{const rows=[...document.querySelectorAll('[data-exchange-table="statements"] .tabulator-row[data-row-key]')];const target=rows.find(r=>r.textContent.includes('OP-LIVE-BOOK-A-01'));if(!target)throw Error('Missing unambiguous OP-LIVE-BOOK-A-01 reconciliation fixture');target.click();})()`);
 await wait("document.querySelector('[data-exchange=\"statement-detail\"] h3')?.textContent.includes('OP-LIVE-BOOK-A-01')&&!!document.querySelector('[data-exchange=\"reconcile-internal-books\"]')&&"+idle,15000);
 await set('[data-exchange="reconcile-book"]',reconciliationBook);
 await set('[data-exchange="reconcile-shock"]','0.10');
 await click('[data-exchange="reconcile-internal-books"]');
 await wait("!document.querySelector('[data-exchange=\"message\"]')?.textContent.startsWith('Running clearing statement reconciliation')&&"+idle,25000);
 if(!await evaluate("document.querySelector('[data-exchange=\"reconcile-position-basis\"]')?.dataset.basis==='InternalFuturesBooks'"))
  throw Error('Internal-book reconciliation failed: '+await evaluate("document.querySelector('[data-exchange=\"message\"]')?.textContent"));
 try{
  await wait("document.querySelector('[data-exchange=\"reconcile-position-basis\"]')?.dataset.basis==='InternalFuturesBooks'&&!!document.querySelector('[data-exchange=\"reconcile-margin-chart\"] canvas')&&!!document.querySelector('[data-exchange=\"reconcile-position-chart\"] canvas')&&"+idle,25000);
 }catch(error){
  throw Error('Internal-book chart state: '+JSON.stringify(await evaluate("({message:document.querySelector('[data-exchange=\"message\"]')?.textContent,status:document.querySelector('[data-exchange=\"reconcile-status\"]')?.textContent,margin:document.querySelector('[data-exchange=\"reconcile-margin-chart\"]')?.textContent,positions:document.querySelector('[data-exchange=\"reconcile-position-chart\"]')?.textContent})")),{cause:error});
 }
 await check('Risk reconciles clearing statement against live internal futures books with ECharts comparison charts',
  "document.querySelector('[data-exchange=\"reconcile-position-basis\"]').dataset.basis==='InternalFuturesBooks'&&document.querySelector('[data-exchange=\"reconcile-status\"]').dataset.status==='CoverageIncomplete'&&!!document.querySelector('[data-exchange=\"reconcile-margin-chart\"] canvas')&&!!document.querySelector('[data-exchange=\"reconcile-position-chart\"] canvas')&&document.querySelector('#error').hidden");

 // D532: Risk opens dedicated Risk -> Margin workbench and evaluates all 3 methodologies on live booked futures
 await check('Risk persona sees Margin entry under Risk navigation group',
  "!document.querySelector('#nav-margin').hidden&&document.querySelector('#error').hidden");
 await click('#nav-margin');
 await wait("!document.querySelector('#margin-page').hidden&&!!document.querySelector('[data-margin=\"evaluate-submit\"]')&&"+idle,20000);
 const marginBook=await evaluate("Array.from(document.querySelector('[data-margin=\"scope\"]').options).find(o=>o.value.startsWith('book:')&&o.textContent.startsWith('Book A ·'))?.value||''");
 if(!marginBook)throw Error('Expected Book A margin scope');
 await set('[data-margin="scope"]',marginBook);

 // 1) Futures Scenario Scan (PV) with explicit 0.10 shock and 0.90 maintenance ratio
 await set('[data-margin="param-shock"]','0.10');
 await set('[data-margin="param-maint-ratio"]','0.90');
 await click('[data-margin="evaluate-submit"]');
 await wait("!!document.querySelector('[data-margin-kpi=\"portfolio-im\"] strong')&&!!document.querySelector('[data-margin=\"chart-scenarios\"] canvas')&&!!document.querySelector('[data-margin=\"chart-attribution\"] canvas')&&"+idle,25000);
 await check('Risk -> Margin evaluates Futures Scenario Scan (PV) with KPI cards, ECharts charts, Tabulator grid and collapsed audit receipt',
  "document.querySelector('[data-margin-kpi=\"portfolio-im\"] strong').textContent.includes('USD')&&!!document.querySelector('[data-margin=\"chart-scenarios\"] canvas')&&!!document.querySelector('[data-margin=\"chart-attribution\"] canvas')&&document.querySelector('[data-margin=\"audit\"]').textContent.includes('Official clearing call: No')&&document.querySelector('[data-margin=\"audit\"] details.audit-details')?.open===false&&document.querySelector('#error').hidden");
 await shot('margin-workbench');

 // 2) Clean-Room 16-Scenario Local SPAN Risk Array
 await set('[data-margin="methodology"]','LocalSpanRiskArray');
 await wait("!!document.querySelector('[data-margin=\"param-scan\"]')&&"+idle,10000);
 await click('[data-margin="evaluate-submit"]');
 await wait("document.querySelector('[data-margin=\"audit\"]')?.textContent.includes('span_clean_room_local')&&!!document.querySelector('[data-margin=\"chart-scenarios\"] canvas')&&"+idle,25000);
 await check('Risk -> Margin evaluates Clean-Room 16-Scenario Local SPAN Risk Array cleanly',
  "document.querySelector('[data-margin=\"audit\"]').textContent.includes('span_clean_room_local')&&document.querySelector('[data-margin-kpi=\"maintenance-im\"] strong').textContent.includes('USD')&&document.querySelector('#error').hidden");

 // 3) BCBS-IOSCO Standardized Schedule (NGR)
 await set('[data-margin="methodology"]','BcbsIoscoSchedule');
 await wait("!!document.querySelector('[data-margin=\"param-ngr\"]')&&"+idle,10000);
 await click('[data-margin="evaluate-submit"]');
 await wait("document.querySelector('[data-margin=\"audit\"]')?.textContent.includes('bilateral_standardized_schedule')&&!!document.querySelector('[data-margin=\"chart-scenarios\"] canvas')&&"+idle,25000);
 await check('Risk -> Margin evaluates BCBS-IOSCO Standardized Schedule (NGR) cleanly',
  "document.querySelector('[data-margin=\"audit\"]').textContent.includes('bilateral_standardized_schedule')&&document.querySelector('#error').hidden");
}
