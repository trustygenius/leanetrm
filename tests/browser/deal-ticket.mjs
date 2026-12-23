// The deal ticket (docs/deal-ticket.md) enters a physical gas trade from New trade: live previews of the whole draft, lookups that say
// where their values came from, refusals that keep the last schedule, a booking whose response is lost reconciled after a reload, and the
// booked trade opened with read-only Side schedules in the Blotter and in its own window, the coming-soon items drawn and never sent,
// and the quantity links of a linked side. Native daily work and request recovery are checked in the Operations scenarios.
import {newTrade} from './new-trade.mjs';
import {sideSession,correctSyntheticBase} from './side-session.mjs';
import {blotterAt,bookedTicket as booked,decemberClose,gasTicket,openBookedSchedules,q} from './gas-ticket.mjs';
import {captureSideTerms,retainedSideTerms,sideCards,sidePhone} from './instrument-side-qualification.mjs';

export async function run(actions){
 const {command,evaluate,wait,set,click,check,persona,shot,idle,url,tab}=actions;
 const {ticket,card,field,control,choose,status,current,month,observed,until,tradeTerms,physicalTerms,cashTerms,addSide}=gasTicket(actions);
 await captureSideTerms(actions);

 // A desk-sized window shows the Blotter's grid beside the Details pane; the last step narrows it.
 await command('Emulation.setDeviceMetricsOverride',{width:1440,height:1050,deviceScaleFactor:1,mobile:false});
 await command('Page.navigate',{url:url+'/'});await wait("document.body?.dataset.startupState==='ready'&&"+idle);await persona('trader');
 const frame=await decemberClose(evaluate);await blotterAt(actions,frame);
 await newTrade(actions,'gas');
 await wait(`document.querySelectorAll(${q(ticket+' .ticket-card')}).length===2`);
 await check('New trade opens physical gas in the deal ticket with one physical and one payment card',
  `[...document.querySelectorAll(${q(ticket+' .ticket-card')})].map(c=>c.dataset.kind).join()==='physical,cash'`);
 await check('the common band rows line up across the cards',`(()=>{const cards=[...document.querySelectorAll(${q(ticket+' .ticket-card')})],rows=[...cards[0].querySelectorAll('[data-band]')].map(r=>r.dataset.band);
  return rows.length>0&&rows.every(band=>new Set(cards.map(c=>Math.round(c.querySelector('[data-band="'+band+'"]').getBoundingClientRect().top))).size===1);})()`);

 // Coming-soon items are drawn with their hover text and never sent: every preview and booking request is kept to be read later.
 await evaluate(`{const original=window.fetch;window.ticketBodies=[];window.fetch=async(...args)=>{const sent=/[/]tickets[/](preview|book)$/.exec(String(args[0]));if(sent)ticketBodies.push({path:sent[1],draft:JSON.parse(args[1].body).draft});return original(...args);};}`);
 const soonIds=await evaluate(`[...document.querySelectorAll(${q(ticket+' .ticket-field[data-state=soon]')})].map(f=>f.dataset.field)`);
 await check('a coming-soon field is disabled, tagged Coming soon and says what it will do on hover',
  `(()=>{const f=document.querySelector(${q(ticket+' .ticket-upcoming [data-field=heat_content]')}),c=f?.querySelector('.ticket-control');
   return !!c&&c.disabled&&c.getAttribute('aria-disabled')==='true'&&f.title===c.title&&/Btu per cubic foot/.test(c.title)&&f.querySelector('.ticket-soon-tag')?.textContent==='Coming soon';})()`,q(soonIds));
 await check('Index payment is available while the Imbalance tab remains coming soon',
  `(()=>{const add=[...document.querySelectorAll(${q(ticket+' .ticket-add-kind')})].find(b=>b.textContent==='Index payment'),tab=document.querySelector(${q(ticket+' .ticket-tab[data-tab="imbalance"]')});
   return !!add&&!add.disabled&&tab.disabled&&tab.getAttribute('aria-disabled')==='true'&&/cash-out/.test(tab.title);})()`);

 await tradeTerms();await physicalTerms('physical-1','deliver','5000');
 await wait(`!!document.querySelector(${q(field('physical-1','gas_day_start')+' .ticket-chip')})&&!!document.querySelector(${q(field('physical-1','price')+' .ticket-chip')})`);
 await check('choosing the delivery point fills the gas-day start and market price from labelled lookups',
  `document.querySelector(${q(field('physical-1','price')+' .ticket-chip')}).textContent.includes('close 2020-12-18')&&/^\\d\\d:\\d\\d$/.test(document.querySelector(${q(field('physical-1','gas_day_start')+' .ticket-value')}).textContent)`);
 await cashTerms('cash-1','cash','receive','physical-1','3.412');
 await until(current()+`&&${month()}.includes('-155,000')`);
 await set(`${ticket} .ticket-level`,'day');
 await wait(`document.querySelectorAll(${q(ticket+' .tabulator-row[data-row-key^="2021-01-"]')}).length>0`);
 // The holder draws only the rows in view: scrolling it through collects every drawn day row.
 const days=await evaluate(`(async()=>{const holder=document.querySelector(${q(ticket+' .tabulator-tableholder')}),seen=new Set();
  for(let top=0;top<=holder.scrollHeight;top+=200){holder.scrollTop=top;await new Promise(r=>setTimeout(r,60));for(const row of holder.querySelectorAll('.tabulator-row[data-row-key^="2021-01-"]'))seen.add(row.dataset.rowKey);}
  holder.scrollTop=0;return [...seen];})()`);
 await check('the day level shows the 31 January gas days under their month',`${days.length}===31&&${month()}.length>0`,q(days));
 await check('a new trade\'s schedule takes no entries',`!document.querySelector(${q(ticket+' .ticket-cell-input')})`);
 await set(`${ticket} .ticket-level`,'month');await wait(`!document.querySelector(${q(ticket+' .tabulator-row[data-row-key^="2021-01-"]')})`);

 await set(control('physical-1','quantity'),'10000');
 await until(current()+`&&${month()}.includes('-310,000')`);
 await check('changing the quantity updates the month amount from the backend preview',`${month()}.includes('1,057,720')`);
 await check('cells the change moved are marked',`!!document.querySelector(${q(ticket+' .tabulator-row[data-row-key="2021-01"] .grid-changed')})`);

 // A burst of edits: the first preview's response is held until the last one has been drawn, then arrives late and is discarded.
 await evaluate(`{const original=window.fetch;window.ticketFetch=original;window.previewHold={count:0};
  window.fetch=async(...args)=>{const response=await original(...args);if(!String(args[0]).endsWith('/tickets/preview'))return response;
   const n=++previewHold.count;
   if(n===1)await new Promise(release=>{previewHold.release=release;});
   return response;};}`);
 await set(control('physical-1','quantity'),'11000');await until("!!previewHold.release");
 for(const quantity of ['12000','13000','14000','15000']){await set(control('physical-1','quantity'),quantity);await new Promise(r=>setTimeout(r,450));}
 // Superseded previews may be cancelled before responding. Release the held
 // answer after the actual latest schedule is drawn, not after a response count.
 await until(current()+`&&${month()}.includes('-465,000')`);
 await evaluate('previewHold.release()');await new Promise(r=>setTimeout(r,400));
 await evaluate('window.fetch=window.ticketFetch');
 await check('after a burst of edits the schedule is the last edit\'s, never a late earlier response',current()+`&&${month()}.includes('-465,000')`,observed);

 await set(control('physical-1','quantity'),'15,000');
 await until(`${status()}?.dataset.kind==='stale'`);
 await check('a refused quantity keeps the last schedule, marked stale, with the reason on Quantity',
  `${month()}.includes('-465,000')&&!!document.querySelector(${q(ticket+' .standard-data-grid.stale')})&&document.querySelector(${q(field('physical-1','quantity')+' .ticket-error')})?.textContent.length>0`,observed);
 await set(control('physical-1','quantity'),'10000');await until(current()+`&&${month()}.includes('-310,000')`);

 await addSide('Fee','fee-1');
 await wait(`!!document.querySelector(${q(ticket+' .ticket-tab[data-tab="fee-1"]')})`);
 await check('Add side · Fee adds a fee card and its schedule tab',`document.querySelectorAll(${q(ticket+' .ticket-card')}).length===3`);
 await click(card('fee-1'));
 await check('clicking the fee card selects its schedule tab',`document.querySelector(${q(ticket+' .ticket-tab[data-tab="fee-1"]')}).getAttribute('aria-selected')==='true'&&document.querySelector(${q(card('fee-1'))}).classList.contains('selected')`);
 await cashTerms('fee-1','fee','pay','physical-1','0.045');
 await click(`${ticket} .ticket-tab[data-tab="instrument"]`);
 await until(current()+`&&${month()}.includes('1,043,770')`);
 const previewed=await evaluate(month());
 await shot('deal-ticket');

 // The booking's response is lost: its request is kept and the ticket locked, and after a reload the Blotter offers to reconcile it.
 await evaluate(`{const original=window.fetch;window.fetch=async(...args)=>{const response=await original(...args);if(String(args[0]).endsWith('/tickets/book')&&response.ok){window.__ticketBooked=await response.clone().json();throw new TypeError('Synthetic lost booking response');}return response;};}`);
 const reconcile=`[...document.querySelectorAll('#gas-ticket .ticket-booking button')].find(b=>b.textContent==='Check booking status'&&!b.disabled)`;
 await click(`${ticket} .ticket-book`);await wait(`!!${reconcile}`);
 await check('no preview or booking request carries a coming-soon field',
  `['preview','book'].every(path=>ticketBodies.some(b=>b.path===path))&&ticketBodies.every(b=>{const sent=[b.draft.trade,...b.draft.sides.map(s=>s.values)].flatMap(Object.keys);
   return ${q(soonIds)}.every(id=>!sent.includes(id))&&b.draft.sides.every(s=>s.kind!=='floating');})&&${q(soonIds)}.length===10`,`({soon:${q(soonIds)},bodies:ticketBodies.length})`);
 await check('a booking whose response is lost keeps its request and locks the ticket',`document.querySelector('#gas-ticket > div').inert&&document.querySelector('#gas-ticket .ticket-booking').textContent.includes('The booking is not confirmed')`,"document.querySelector('#gas-ticket .ticket-booking').textContent");
 const bookedReceipt=await evaluate('window.__ticketBooked');
 await command('Page.navigate',{url:url+'/'});await wait("document.body?.dataset.startupState==='ready'&&"+idle);
 await set('#snapshot',frame.id);await wait(idle);
 await evaluate("window.__pendingChangeWaits=0;{const send=window.fetch;window.fetch=(input,init)=>{if(String(input)==='/api/trading/changes')window.__pendingChangeWaits++;return send(input,init);};}");
 await click('#nav-futures');await wait("document.querySelector('#page-title').textContent==='Blotter'&&"+idle);
 await evaluate('new Promise(resolve=>setTimeout(resolve,1200))');
 await check('an unconfirmed product booking defers automatic Blotter value updates',"!document.querySelector('#product-trade-pending').hidden&&window.__pendingChangeWaits===0","({waits:window.__pendingChangeWaits,pending:document.querySelector('#product-trade-pending').textContent})");
 await evaluate("[...document.querySelectorAll('#product-trade-pending button')].find(b=>b.textContent==='Reconcile physical gas request').click()");
 await wait(`!!${reconcile}&&document.querySelectorAll(${q(ticket+' .ticket-card')}).length===3`);
 await check('the reconciled ticket shows the request\'s exact terms, locked',`document.querySelector(${q(control('physical-1','quantity'))}).value==='10000'&&document.querySelector('#gas-ticket > div').inert`);
 await evaluate(`${reconcile}.click()`);
 await wait("document.querySelector('#position-details').dataset.mode==='position'&&document.querySelector('#desk-positions .standard-data-grid')?.dataset.selectedRow?.startsWith("+q(bookedReceipt.tradeId+':')+")&&"+idle);
 await click('#position-details-tabs-terms');await wait(idle);
 await sideCards(actions,'#position-details',await retainedSideTerms(actions,'gas'),{label:'saved native gas Terms expose every exact contractual Side without schedule or price reconstruction',retained:true,bindings:[bookedReceipt.instrumentId],roles:['Contractual gas delivery','Contractual gas consideration','Contractual usage fee']});
 await sidePhone(actions,'#position-details','physical-gas-sides-mobile');
 await openBookedSchedules(actions);
 await wait(`!!document.querySelector(${q(booked+' .ticket-tab[data-tab=instrument]')})`);await click(`${booked} .ticket-tab[data-tab=instrument]`);
 await until(`!!document.querySelector(${q(booked)})&&`+current(booked),`({error:document.querySelector('#error').textContent,booking:document.querySelector('#gas-ticket .ticket-booking')?.textContent,details:document.querySelector('#position-details').textContent.slice(0,300)})`);
 await check('the booked trade opens read-only in the Details pane with the schedule it was previewed with',
  `${month(booked)}===${q(previewed)}&&document.querySelectorAll(${q(booked+' .ticket-card')}).length===0&&!document.querySelector(${q(booked+' .ticket-control:not([disabled])')})&&!document.querySelector(${q(booked+' .ticket-book')})`,
  `({booked:${month(booked)},previewed:${q(previewed)}})`);
 // The row's own window opens the same read-only ticket.
 const reference=await evaluate("document.querySelector('#details-title').textContent.split(' · ')[0]"),rows="[...document.querySelectorAll('#desk-positions .tabulator-row:not(.tabulator-group)')].filter(r=>r.getClientRects().length)";
 await set('#blotter-filters .table-search',reference);await wait(`${rows}.length===1&&${rows}[0].textContent.includes(${q(reference)})`);
 await evaluate("window.__opened=[];window.open=(...args)=>{window.__opened.push(args[0]);return null;}");
 const at=await evaluate(`(()=>{const r=${rows}[0].querySelector('.desk-reference').getBoundingClientRect();return {x:r.left+r.width/2,y:r.top+r.height/2};})()`);
 for(const type of ['mousePressed','mouseReleased'])await command('Input.dispatchMouseEvent',{type,...at,button:'right',buttons:type==='mousePressed'?2:0,clickCount:1});
 await wait("!!document.querySelector('.blotter-row-menu:not([hidden])')");
 await evaluate("[...document.querySelectorAll('.blotter-row-menu:not([hidden]) [role=menuitem]')].find(i=>i.firstChild.textContent==='Open in its own window').click()");
 await wait('window.__opened.length===1');
 const own=await tab();
 try{
  await own.command('Page.navigate',{url:await evaluate('window.__opened[0]')});
  await own.wait("!!document.querySelector('#position-window-tabs-schedules')");await own.evaluate("document.querySelector('#position-window-tabs-schedules').click()");
  const windowTicket='#position-window-view .deal-ticket[data-mode=booked]';
  await own.wait(`!!document.querySelector(${q(windowTicket+' .ticket-tab[data-tab=instrument]')})`);await own.evaluate(`document.querySelector(${q(windowTicket+' .ticket-tab[data-tab=instrument]')}).click()`);
  await own.wait(`!!document.querySelector(${q(windowTicket+' .tabulator-row[data-row-key="2021-01"]')})`,30000);
  await check('the trade\'s own window opens the same read-only ticket',`${q(await own.evaluate(month(windowTicket)))}===${q(previewed)}`);
 }finally{await own.close();}
 await check('booked side schedules fit the viewport and expose no instrument editor',`document.documentElement.scrollWidth<=innerWidth&&!document.querySelector(${q(booked+' .ticket-card')})`);
 await set(`${booked} .ticket-level`,'day');await click(`${booked} .ticket-tab[data-tab="physical-1"]`);
 await check('physical schedule inspection is read-only; daily work belongs to Scheduling',`!document.querySelector(${q(booked+' .ticket-cell-input')})&&!document.querySelector(${q(booked+' .ticket-record')})&&!document.querySelector('.gas-operations')`);


 // A linked side's receipt, delivery and fuel are drawn in the Quantity links tab exactly as the preview returned them.
 await newTrade(actions,'gas');
 await wait(`document.querySelectorAll(${q(ticket+' .ticket-card')}).length===2`);
 await evaluate(`{const original=window.linksFetch=window.fetch;window.fetch=async(...args)=>{const response=await original(...args);if(String(args[0]).endsWith('/tickets/preview')&&response.ok)window.lastPreview=await response.clone().json();return response;};}`);
 await click(`${card('cash-1')} .ticket-remove`);
 await addSide('Physical','physical-2');
 await tradeTerms();await physicalTerms('physical-1','receive','10000');await physicalTerms('physical-2','deliver',null);
 await choose('physical-2','link_source','physical-1');await choose('physical-2','link_formula','gross_less_fraction');await set(control('physical-2','link_fraction'),'0.02');
 await until(current()+`&&window.lastPreview?.links?.length===1`);
 await click(`${ticket} .ticket-tab[data-tab="links"]`);
 const links=`(document.querySelector(${q(ticket+' .ticket-grid .tabulator-row')})?.textContent??'')`;
 await wait(`${links}.length>0`);
 await check('the Quantity links tab shows the linked side\'s receipt, delivery and fuel as the preview returned them',
  `(()=>{const l=window.lastPreview.links[0],text=${links};return l.source==='physical-1'&&l.target==='physical-2'&&l.receipt==='310000'&&l.delivery==='303800'&&l.fuel==='6200'&&
   ['physical-1','physical-2','310,000','303,800','6,200'].every(v=>text.includes(v));})()`,`({links:window.lastPreview?.links,text:${links}})`);
 // A fee charged on the linked side's receipt rather than its delivery is charged on the gas before its fuel.
 await addSide('Fee','fee-1');
 await cashTerms('fee-1','fee','pay','physical-2','0.1');
 const fee=`(document.querySelector(${q(card('fee-1')+' .ticket-summary')})?.textContent??'')`;
 await until(current()+`&&${fee}.includes('-30,380')`,`({fee:${fee},status:document.querySelector(${q(ticket+' .ticket-status')})?.textContent})`);
 await choose('fee-1','fee_stage','receipt');
 await until(current()+`&&${fee}.includes('-31,000')`,`({fee:${fee}})`);
 await check('a fee on the linked side\'s receipt rather than its delivery is charged before the fuel',`${fee}.includes('-31,000')`);
 await evaluate('window.fetch=window.linksFetch');
}
