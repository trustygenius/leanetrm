import {chooseCalendars} from './side-calendars.mjs';
import {openPhysicalTrade,openTradeDeliveries,selectDeliveryFrame} from './physical-operations-grid.mjs';
import {run as inventorySales} from './crude-inventory-sales.mjs';
import {prepareCrudeStore,runCrudeStoreFlow} from './crude-store-flow.mjs';
import {newTrade,closeNewTrade} from './new-trade.mjs';
import {captureSideTerms,retainedSideTerms,sideCards,sidePhone} from './instrument-side-qualification.mjs';
// Native API scenario against the owned synthetic crude fixture.
export async function run(actions){
 const {command,evaluate,wait,click,set,submit,persona,check,shot,idle,fitsWidth,url}=actions;
 await captureSideTerms(actions);
 const operationsVisible="document.querySelector('#crude-operations').getClientRects().length>0&&document.querySelector('#crude-operation-kind').getClientRects().length>0";
 await command('Emulation.setDeviceMetricsOverride',{width:1440,height:1000,deviceScaleFactor:1,mobile:false});
 await command('Page.navigate',{url:url+'/'});await wait("document.body?.dataset.startupState==='ready'&&"+idle);await persona('trader');
 const chooseFrame=async()=>{const id=await evaluate(`(async()=>{const w=await(await window.workspaceFetch('/api/workspace')).json();return w.frames.find(f=>w.initialFrameIds.includes(f.id)&&f.at.startsWith('2020-12-18')).id;})()`);await set('#snapshot',id);await wait(idle);};
 await chooseFrame();await click('#nav-futures');await wait(idle);await newTrade(actions,'crude');await wait("document.querySelector('#crude-commodity').options.length>1&&"+idle);
 await check('crude shares the common New trade page without a duplicate directory',"document.querySelector('#page-title').textContent==='New physical crude trade'&&document.querySelector('#futures-page').hasAttribute('data-entry')&&document.querySelector('#position-details-form').contains(document.querySelector('#crude-page'))&&getComputedStyle(document.querySelector('#crude-book-directory')).display==='none'");
 await check('crude delivery, consideration and optional fee have independent directions',"!document.querySelector('#crude-page').hidden&&document.querySelector('#crude-delivery-side .ticket-side-name').textContent==='Crude'&&document.querySelector('#crude-consideration-side .ticket-side-name').textContent==='Fixed price'");
 await check('contract profile and fee terms require explicit selection',"document.querySelector('#crude-profile').value===''&&document.querySelector('#crude-fee-mode').value===''&&document.querySelector('#crude-book-submit').disabled");
 await check('physical references remain separate, explicit and free of curve overrides',"!document.querySelector('#crude-curve')&&!document.querySelector('#crude-binding-choice')&&['commodity','grade','facility','custodyPoint','quantityCode','clock'].every(k=>document.querySelector('#crude-'+k).value==='')&&!document.querySelector('#crude-commodity').disabled");
 for(const id of ['crude-book','crude-entity','crude-party'])await set('#'+id,await evaluate(`document.querySelector('#${id}').options[1].value`));
 for(const [field,value] of [['commodity','synthetic_crude'],['grade','synthetic_grade_a'],['facility','test_facility_a'],['custodyPoint','test_delivery_point_a'],['quantityCode','synthetic_crude_quantity'],['clock','test_utc'],['profile','physical_crude_standard_volume_v1']])await set('#crude-'+field,value);
 await set('#crude-direction','receive');await set('#crude-cash-direction','pay');await set('#crude-from','2021-01-04T09:00');await set('#crude-to','2021-01-05T09:00');await set('#crude-quantity','1000');await set('#crude-price','70');await set('#crude-payment','2021-02-02');await set('#crude-fee-mode','none');
 await chooseCalendars(actions,'#crude-form','test_utc_every_day');await submit('#crude-form');await wait(idle);
 await check('native preview resolves exact physical references and independently values both sides',"!document.querySelector('#crude-result').hidden&&document.querySelectorAll('#crude-sides tbody tr').length===2&&document.querySelector('#crude-total').textContent==='Contractual present value: 10,000.000 USD'&&!document.querySelector('#crude-book-submit').disabled&&document.querySelector('#crude-reference').textContent.includes('Custody point')","({error:document.querySelector('#error').textContent,result:document.querySelector('#crude-total').textContent})");
 await set('#crude-price','71');await check('changed terms invalidate the reviewed booking',"document.querySelector('#crude-book-submit').disabled&&document.querySelector('#crude-result').hidden");
 await set('#crude-price','70');await click('#crude-add-fee');await set('#crude-fee','0.1');await set('#crude-fee-direction','receive');await set('#crude-fee-payment','2021-02-03');await chooseCalendars(actions,'#crude-form','test_utc_every_day');await submit('#crude-form');await wait(idle);
 await check('the optional handling fee is a separate server-valued side',"document.querySelectorAll('#crude-sides tbody tr').length===3&&document.querySelector('#crude-total').textContent==='Contractual present value: 10,100.000 USD'&&!document.querySelector('#crude-book-submit').disabled");
 await click('#crude-remove-fee');await check('removing the fee side clears its terms and invalidates booking',"document.querySelector('#crude-handling-side').hidden&&!document.querySelector('#crude-fee').value&&!document.querySelector('#crude-fee-direction').value&&document.querySelector('#crude-book-submit').disabled");
 await click('#crude-add-fee');await set('#crude-fee','0.1');await set('#crude-fee-direction','receive');await set('#crude-fee-payment','2021-02-03');await chooseCalendars(actions,'#crude-form','test_utc_every_day');await submit('#crude-form');await wait(idle);
 await evaluate(`{const original=window.fetch;window.fetch=async(...args)=>{const response=await original(...args);if(String(args[0]).endsWith('/crude/book')&&response.ok){const body=JSON.parse(args[1].body);sessionStorage.setItem('crude-browser-original',JSON.stringify(body));sessionStorage.setItem('crude-browser-receipt',JSON.stringify(await response.clone().json()));throw new TypeError('Synthetic lost accepted response');}return response;};}`);
 await click('#crude-book-submit');await wait(idle);
 await check('lost accepted response locks changes and retains status and retry recovery',"!document.querySelector('#crude-pending').hidden&&document.querySelector('#crude-quantity').disabled");
 await closeNewTrade(actions);
 await check('common workflow blocks a new trade until crude recovery',"document.querySelector('#futures-new').disabled&&[...document.querySelectorAll('#product-trade-pending button')].some(b=>b.textContent==='Reconcile physical crude request')");
 await command('Page.navigate',{url:url+'/'});await wait("document.querySelector('#nav-futures')&&"+idle);await chooseFrame();await click('#nav-futures');await wait(idle);
 await evaluate("[...document.querySelectorAll('#product-trade-pending button')].find(b=>b.textContent==='Reconcile physical crude request').click()");await wait("!document.querySelector('#crude-pending').hidden&&"+idle);
 await click('#crude-check');await wait("document.querySelector('#position-details').textContent.includes('Physical crude trade')&&"+idle);
 await check('status recovery opens exact retained crude details in common positions',"document.querySelector('#crude-pending').hidden&&document.querySelector('#position-details').textContent.includes('Physical crude trade')&&document.querySelector('#position-details').textContent.includes('Custody point')&&document.querySelector('#position-details').textContent.includes('Handling fee direction')", "({error:document.querySelector('#error').textContent,details:document.querySelector('#position-details').textContent})");
 const sideTerms=await retainedSideTerms(actions,'crude');
 await sideCards(actions,'#position-details',sideTerms,{label:'saved native crude Terms retain physical, consideration and optional fee Side occurrences',retained:true,bindings:[sideTerms.head.instrument_id],slots:[3]});
 await sidePhone(actions,'#position-details','physical-crude-sides-mobile');
 await check('the common crude position states its value measure without unsupported settlement actions',"document.querySelector('#position-details').textContent.includes('Value measure')&&!document.querySelector('#position-details').querySelector('[data-action=settle]')");
 await check('crude bookings fit the viewport',fitsWidth);await shot('physical-crude-booking');
 // Delivery has started in January; the authorized booked-facts path opens operations.
 const chooseJanuary=()=>selectDeliveryFrame(actions,'2021-01-15T08:');
 const capFacts=()=>evaluate(`{if(!window.crudeFactPages){window.crudeFactPages=[];const original=window.fetch;window.fetch=(path,init)=>{if(String(path).endsWith('/physical/operations/directory')&&init?.body){const body=JSON.parse(init.body);body.limit=2;window.crudeFactPages.push(body);return original(path,{...init,body:JSON.stringify(body)});}return original(path,init);};}}`);
 const openFacts=async()=>{
  await openTradeDeliveries(actions,'crude');await wait("!document.querySelector('#physical-operations-refresh').disabled&&"+idle);
  await openPhysicalTrade(actions,await evaluate("JSON.parse(sessionStorage.getItem('crude-browser-receipt')).tradeId"));await wait("!document.querySelector('#physical-operations-tabs-delivery').disabled&&"+idle);await click('#physical-operations-tabs-delivery');await wait(operationsVisible+"&&"+idle);
 };
 await capFacts();await chooseJanuary();await openFacts();
 await check('operations beyond the first fact page remain reachable under one retained context',"window.crudeFactPages.some(p=>p.offset>0)&&window.crudeFactPages.slice(1).every(p=>p.context.knowledgeMode==='retained')&&new Set(window.crudeFactPages.slice(1).map(p=>p.context.contextId)).size===1","window.crudeFactPages.map(p=>({offset:p.offset,context:p.context}))");
 await check('post-delivery facts open delivery and cash without requiring contractual PV',"document.querySelector('#page-title').textContent==='Trade deliveries'&&!document.querySelector('#crude-operations').hidden&&document.querySelector('#crude-operation-profile').value===''&&document.querySelector('#crude-operation-disposition').value===''&&!document.querySelector('#crude-operation-title').checked");
 const common=async(kind,key)=>{await set('#crude-operation-kind',kind);await set('#crude-operation-profile','physical_crude_receipt_cash_v1');await set('#crude-operation-businessKey',key);await set('#crude-operation-effectiveAt','2021-01-04T12:00:00');await set('#crude-operation-evidence','Synthetic certified custody evidence');};
 await common('receipt','browser-certified-receipt');await set('#crude-operation-quantity','400');await set('#crude-operation-disposition','owned_inventory');await click('#crude-operation-title');
 await evaluate(`{const original=window.fetch;window.fetch=async(...args)=>{const response=await original(...args);if(String(args[0]).endsWith('/crude/operations/receipt')&&response.ok){sessionStorage.setItem('crude-browser-operation',JSON.stringify(JSON.parse(args[1].body)));throw new TypeError('Synthetic lost receipt response');}return response;};}`);
 await submit('#crude-operation-form');await wait(idle);
 await check('lost receipt response stays in the common pending command with immutable recovery',"!document.querySelector('#physical-operations-pending').hidden&&document.querySelector('#crude-operation-quantity').disabled");
 await command('Page.navigate',{url:url+'/'});await wait("document.querySelector('#nav-futures')&&"+idle);await capFacts();await chooseJanuary();await click('#nav-futures');await wait(idle);
 await click('#nav-physical-operations');await wait("!document.querySelector('#physical-operations-status').disabled&&"+idle);await click('#physical-operations-status');await wait(idle);
 await openFacts();await wait(operationsVisible+"&&"+idle);
 await check('receipt status recovery reopens one accepted receipt with remaining contract volume',"document.querySelector('#physical-operations-pending').hidden&&document.querySelector('#crude-operation-ledger').textContent.includes('browser-certified-receipt')&&document.querySelector('#crude-operation-ledger').textContent.includes('600')");
 await common('invoice','browser-consideration-invoice');await set('#crude-operation-receipt',await evaluate("document.querySelector('#crude-operation-receipt').options[1].value"));await set('#crude-operation-component','consideration');await set('#crude-operation-precision','2');await set('#crude-operation-rounding','crude_cumulative_receipt_cash_v1');await submit('#crude-operation-form');await wait(idle);
 await check('invoice preview shows native allocation and original due date',"!document.querySelector('#crude-operation-issue').hidden&&document.querySelector('#crude-operations').textContent.includes('28000')&&document.querySelector('#crude-operations').textContent.includes('Feb 2, 2021')");
 await evaluate("[...document.querySelectorAll('#crude-operations button')].find(b=>b.textContent==='Refresh delivery and cash').click()");await wait(idle);
 await check('refresh invalidates the previously reviewed invoice',"document.querySelector('#crude-operation-issue').hidden");
 await submit('#crude-operation-form');await wait(idle);await click('#crude-operation-issue');await wait(idle);
 await common('payment','browser-partial-payment');await set('#crude-operation-effectiveAt','2021-01-06T12:00:00');await set('#crude-operation-invoice',await evaluate("document.querySelector('#crude-operation-invoice').options[1].value"));await set('#crude-operation-amount','10000');await set('#crude-operation-direction','pay');await submit('#crude-operation-form');await wait(idle);
 await check('partial payment is retained separately and leaves native invoice balance open',"document.querySelector('#crude-operation-ledger').textContent.includes('browser-partial-payment')&&document.querySelector('#crude-operation-ledger').textContent.includes('18000')");
 await check('delivery and cash remains visibly mounted after accepted operations',operationsVisible);await check('delivery and cash panel fits the viewport',fitsWidth);await shot('physical-crude-operations');

 await common('invoice_void','browser-blocked-void');
 await check('an invoice with active payments is not offered for voiding',"document.querySelector('#crude-operation-invoiceRecord').options.length===1");
 await common('payment_reverse','browser-payment-correction');await set('#crude-operation-effectiveAt','2021-01-07T12:00:00');
 await set('#crude-operation-paymentRecord',await evaluate("document.querySelector('#crude-operation-paymentRecord').options[1].value"));
 await check('record correction requires an explicit policy and does not request a refund amount',"document.querySelector('#crude-operation-recordPolicy').value===''&&document.querySelector('#crude-operation-amount').parentElement.hidden&&document.querySelector('#crude-operation-direction').parentElement.hidden&&document.querySelector('#crude-record-correction-note').textContent.includes('does not return money through a bank')");
 await set('#crude-operation-recordPolicy','crude_record_correction_v1');
 await evaluate(`{const original=window.fetch;window.fetch=async(...args)=>{const response=await original(...args);if(String(args[0]).endsWith('/crude/operations/payment/reverse')&&response.ok)throw new TypeError('Synthetic lost record correction response');return response;};}`);
 await submit('#crude-operation-form');await wait(idle);
 await check('lost record correction outcome retains the same common recovery controls',"!document.querySelector('#physical-operations-pending').hidden&&document.querySelector('#crude-operation-paymentRecord').disabled");
 await command('Page.navigate',{url:url+'/'});await wait("document.querySelector('#nav-futures')&&"+idle);await capFacts();await chooseJanuary();await click('#nav-futures');await wait(idle);await click('#nav-physical-operations');await wait("!document.querySelector('#physical-operations-status').disabled&&"+idle);await click('#physical-operations-status');await wait(idle);
 await openFacts();await wait(operationsVisible+"&&"+idle);
 await check('recovered payment correction retains history and restores the full invoice open balance',"document.querySelector('#physical-operations-pending').hidden&&document.querySelector('#crude-operation-ledger').textContent.includes('browser-payment-correction')&&document.querySelector('#crude-operation-ledger').textContent.includes('Reversed')&&[...document.querySelectorAll('#crude-operation-ledger section')].find(s=>s.querySelector('h4').textContent==='Invoice balances').querySelector('tbody tr').children[4].textContent==='-28000'","({pending:!document.querySelector('#physical-operations-pending').hidden,ledger:document.querySelector('#crude-operation-ledger').textContent})");
 await common('invoice_void','browser-invoice-void');await set('#crude-operation-effectiveAt','2021-01-08T12:00:00');await set('#crude-operation-recordPolicy','crude_record_correction_v1');await set('#crude-operation-invoiceRecord',await evaluate("document.querySelector('#crude-operation-invoiceRecord').options[1].value"));await submit('#crude-operation-form');await wait(idle);
 await check('invoice void preserves original rows and removes the voided record from payment choices',"document.querySelector('#crude-operation-ledger').textContent.includes('browser-invoice-void')&&document.querySelector('#crude-operation-ledger').textContent.includes('Voided')&&document.querySelector('#crude-operation-invoice').options.length===1");
 await common('invoice','browser-reissued-invoice');await set('#crude-operation-effectiveAt','2021-01-09T12:00:00');await set('#crude-operation-receipt',await evaluate("document.querySelector('#crude-operation-receipt').options[1].value"));await set('#crude-operation-component','consideration');await set('#crude-operation-precision','2');await set('#crude-operation-rounding','crude_cumulative_receipt_cash_v1');await submit('#crude-operation-form');await wait(idle);await click('#crude-operation-issue');await wait(idle);
 await check('corrected invoice can be reissued while retaining void and payment correction evidence',"document.querySelector('#crude-operation-ledger').textContent.includes('browser-reissued-invoice')&&document.querySelector('#crude-operation-ledger').textContent.includes('browser-invoice-void')&&document.querySelector('#crude-operation-ledger').textContent.includes('browser-payment-correction')&&document.querySelector('#crude-operation-invoice').options.length===2");
 await check('record corrections remain visibly mounted and fit the viewport',operationsVisible+'&&'+fitsWidth);await evaluate("[...document.querySelectorAll('#crude-operation-ledger h4')].find(h=>h.textContent.startsWith('Payment record reversals')).scrollIntoView({block:'center'})");await shot('physical-crude-record-corrections');

 await inventorySales(actions);
 await runCrudeStoreFlow(actions,await prepareCrudeStore(actions,JSON.parse(await evaluate("sessionStorage.getItem('crude-browser-original')"))),{incomplete:()=>incompleteTotals(actions)});
}

// Every total that leaves undelivered barrels out says so: the split of a tile by book, and a pivot in a column of its own.
async function incompleteTotals({evaluate,wait,click,set,check,idle}){
 await check('the split by book says which book leaves barrels out',"[...document.querySelectorAll('#desk-chart-books .desk-split')].some(s=>s.textContent.includes('incomplete')&&s.title.includes('undelivered barrels are not valued'))","document.querySelector('#desk-chart-books').textContent");
 const apply=async mode=>{
  await evaluate("document.querySelector('#blotter-pivot').open=true");await set('#blotter-mode',mode);
  if(mode==='pivot')await evaluate("for(const n of document.querySelectorAll('#blotter-dimensions input'))n.checked=n.value==='book';for(const n of document.querySelectorAll('#blotter-measures input'))n.checked=n.value==='presentValue'");
  await click('#blotter-apply');await wait(`document.querySelector('#blotter-table-title').textContent${mode==='pivot'?"==='Pivot summary'":".startsWith('Positions')"}&&document.querySelector('#futures-page').dataset.pricingState==='complete'&&${idle}`,60000);
 };
 await apply('pivot');
 await check('a pivot total that leaves barrels out says so in words',"document.querySelector('#desk-positions').textContent.includes('Completeness')&&document.querySelector('#desk-positions').textContent.includes('undelivered barrels are not valued')","document.querySelector('#desk-positions').textContent");
 await apply('trades');await evaluate("document.querySelector('#blotter-pivot').open=false");
}
