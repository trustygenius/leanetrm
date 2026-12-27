// A person's default reporting currency and FX table (D644) and the header's reporting currency that starts on it (D645): saved in
// the profile, then what the header, and through it Trading P&L, and the dated cash FX calculator start on. The fixture supplies a
// second currency and the FX table "Desk FX rates" in three revisions: at the flow's date the first is superseded, the second is in
// force and the third is effective later (D647), so each form converts with the second (tools/reporting_default_fixture.py).
// All data is synthetic.
const profile=name=>`#profile-reporting-default [data-reporting-default="${name}"]`;
const value=selector=>`document.querySelector(${JSON.stringify(selector)}).value`;
const chosen=selector=>`document.querySelector(${JSON.stringify(selector)}).selectedOptions[0].textContent`;
const summary="document.querySelector('#risk-pnl-view .pnl-advanced summary').textContent";
const note=selector=>`(n=>n.hidden?'':n.textContent)(document.querySelector(${JSON.stringify(selector)}))`;
const header={currency:'#reporting-currency',table:'#reporting-fx-table',note:'#reporting-fx-table-control .field-help',restore:'#reporting-fx-table-control button',panel:'#as-of-context'};
const pnlNote='#risk-pnl-view .pnl-fx-default';
const cash={table:'[data-fx="cash-table"]',currency:'[data-fx="cash-rep-ccy"]',note:'[data-fx="cash-default"]'};
const profileOpen=`document.querySelector('#profile-dialog').open&&!document.querySelector(${JSON.stringify(profile('currency'))}).disabled`;
const started=/^Starts on your default reporting currency and FX table\./;
// The flow uses no curve, so a load waits for the page and not the curve list, which the page shown may not draw.
const loaded=idle=>"!!document.querySelector('#profile-open')&&"+idle;
const shown=selector=>`document.querySelector(${JSON.stringify(selector)}).getClientRects().length>0`;
const inEuro=`${summary}.endsWith(' · reporting currency EUR with Desk FX rates (Rev 2)')`;
// The revisions of the flow's table a form offers: exactly the one in force at the date.
const offeredText=selector=>`JSON.stringify([...document.querySelector(${JSON.stringify(selector)}).options].map(o=>o.textContent).filter(t=>t.startsWith('Desk FX rates')))`;
const offered=selector=>`(t=>t.length===1&&t[0].startsWith('Desk FX rates (Rev 2'))(JSON.parse(${offeredText(selector)}))`;
// The FX tables list, apart from the grid of the selected table's pillars on the same tab.
const list='#fx-markets-page section:has(#column-filters-fx-tables-grid)';
const tables={search:`${list} .table-search`,convert:'[data-fx="convert-table"]',grid:list,
 rows:`[...document.querySelectorAll(${JSON.stringify(list+' .tabulator-row')})].map(r=>[...r.querySelectorAll('.tabulator-cell')].slice(0,3).map(c=>c.textContent))`};
const native=`!/reporting currency/i.test(${summary})&&${note(pnlNote)}===''`;

async function openDate({evaluate,set,wait,idle}){
 const frame=await evaluate("(async()=>{const w=await(await window.workspaceFetch('/api/workspace')).json();return w.frames.find(f=>f.at.startsWith('2020-12-18')&&w.initialFrameIds.includes(f.id)).id;})()");
 await set('#snapshot',frame);await wait(idle);
}
async function openPnl({click,wait,idle}){
 await click('#nav-risk');await wait("!document.querySelector('#risk-page').hidden&&"+idle);
 await click('#nav-risk-pnl');await wait(`${summary}!=='Advanced settings'&&${shown(header.currency)}&&`+idle);
}
async function openDatedCash({click,wait,idle}){
 await click('#nav-fx-markets');await wait("!!document.querySelector('[data-fx-tab=\"dated-cash\"]')&&"+idle);
 await click('[data-fx-tab="dated-cash"]');await wait(`!!document.querySelector(${JSON.stringify(cash.table)})&&`+idle);
}

export async function openReportingDefault(browser){
 const {command,wait,click,set,submit,persona,check,idle,url}=browser;
 await command('Runtime.enable');await command('Page.enable');await command('Page.navigate',{url:url+'/'});
 await wait(loaded(idle),30000);
 await persona('risk');
 await click('#profile-open');await set('#zone','UTC');await submit('#preferences-form');
 await openDate(browser);await openPnl(browser);
 await check('for a person with no saved default the header names no reporting currency and Trading P&L reports in native currencies',
  `${value(header.currency)}===''&&${chosen(header.currency)}==='Native currencies'&&${native}`,summary);
}

// Shared by the browser acceptance suite and the feature video recording.
export async function runReportingDefaultFlow(browser,step=async()=>{}){
 const {command,evaluate,wait,click,set,submit,check,idle}=browser;
 await step('The header shows the reporting currency. Without one, Trading P&L reports each trade in its own currency. All data shown is synthetic.','#reporting-currency-control');

 await click('#profile-open');await wait(profileOpen);
 await check('the profile offers a default reporting currency and FX table and has none saved',
  `${value(profile('currency'))}===''&&document.querySelector(${JSON.stringify(profile('table'))}).parentElement.hidden`);
 await set(profile('currency'),'eur');
 const table=await evaluate(`[...document.querySelector(${JSON.stringify(profile('table'))}).options].find(o=>o.textContent==='Desk FX rates')?.value??''`);
 await check('the profile lists the FX table once, by name, with no revision',`${JSON.stringify(table)}!==''&&[...document.querySelector(${JSON.stringify(profile('table'))}).options].filter(o=>o.textContent.startsWith('Desk FX rates')).length===1`);
 await set(profile('table'),table);
 await step('In the profile, choose a default reporting currency and a default FX table.','#profile-reporting-default');
 await submit('#preferences-form');await wait("!document.querySelector('#profile-dialog').open&&"+idle);
 await wait(`${inEuro}&&`+idle);
 await check('saving the default moves the header to it, and the open Trading P&L form converts with the revision of the table in force at the date',
  `${value(header.currency)}==='eur'&&${chosen(header.table)}==='Desk FX rates'&&!document.querySelector('#risk-pnl-view .pnl-advanced').open&&${inEuro}`,summary);
 await step('The header now starts on the default. Trading P&L converts with it, on the revision of the table in force at this date.','#reporting-currency-control');

 await evaluate(`document.querySelector(${JSON.stringify(header.panel)}).open=true`);
 await check('the FX table is in the As of details and says both start on the default',
  `${shown(header.table)}&&${chosen(header.table)}==='Desk FX rates'&&${started}.test(${note(header.note)})`,note(header.note));
 await step('The FX table is in the As of details. Both start on the default and can be changed here.','#reporting-fx-table-control');
 await evaluate(`document.querySelector(${JSON.stringify(header.panel)}).open=false`);

 await evaluate("document.querySelector('#risk-pnl-view .pnl-advanced').open=true");
 await check('Trading P&L names the exact currency and table revision a run will send, and that they are the header\'s',
  `${note(pnlNote)}==='Reported in EUR with Desk FX rates (Rev 2), the reporting currency and FX table of the header.'`,note(pnlNote));
 await step('Trading P&L names the currency and the exact table revision a run will send.',pnlNote);

 await set(header.currency,'');
 await wait(`${native}&&`+idle);
 await check('native currencies chosen in the header stand over the default until the page is reloaded',
  `${native}&&/^Chosen here until you reload the page\./.test(${note(header.note)})`,note(header.note));
 await step('Choosing Native currencies in the header overrides the default.','#reporting-currency-control');
 await evaluate(`document.querySelector(${JSON.stringify(header.panel)}).open=true`);
 await click(header.restore);
 await wait(`${inEuro}&&`+idle);
 await check('Use my default returns the header, and Trading P&L, to the default',
  `${value(header.currency)}==='eur'&&${chosen(header.table)}==='Desk FX rates'&&${started}.test(${note(header.note)})&&${inEuro}`,summary);
 await evaluate(`document.querySelector(${JSON.stringify(header.panel)}).open=false`);

 // A change of Risk scope clears the form and reads it again: it converts with the header's choice again.
 const book=await evaluate("document.querySelector('#risk-workspace-books option').value");
 await set('#risk-workspace-books',book);await wait(`${inEuro}&&`+idle);
 await check('after a change of Risk scope the form is read again and converts with the header\'s reporting currency',inEuro,summary);
 await set('#risk-workspace-books','');await wait(`${inEuro}&&`+idle);
 // VaR / ES does not convert, so the header does not offer the reporting currency there.
 await click('#nav-risk-var');await wait("document.querySelector('#page-title').textContent==='VaR / ES'&&"+idle);
 await check('VaR / ES, which does not convert, shows no reporting currency in the header',`!${shown(header.currency)}&&!${shown('#reporting-fx-table-control')}`);
 await click('#nav-risk-pnl');await wait(`${shown(header.currency)}&&${inEuro}&&`+idle);

 await openDatedCash(browser);
 await check('the FX markets page shows the dated cash FX calculator and no header reporting currency',
  `${shown(cash.table)}&&${shown(cash.currency)}&&!${shown(header.currency)}`);
 await check('the dated cash FX calculator starts on the same default and says so',
  `${chosen(cash.table)}==='Desk FX rates (Rev 2)'&&${value(cash.currency)}==='eur'&&${started}.test(${note(cash.note)})`,note(cash.note));
 await check('the calculator offers only the revision of the table in force at the date',offered(cash.table),offeredText(cash.table));
 await step('The dated cash FX calculator starts on the same default.',cash.note);

 // Each revision of the table states its standing at the date; the converter offers only the one in force.
 await click('[data-fx-tab="tables"]');await wait(`!!document.querySelector(${JSON.stringify(tables.search)})&&`+idle);
 await set(tables.search,'Desk FX rates');await wait(`${tables.rows}.length===3`);
 await check('the FX tables list states each revision\'s standing at the date: superseded, in force, effective later',
  `JSON.stringify(${tables.rows}.sort((a,b)=>a[1].localeCompare(b[1])))===${JSON.stringify(JSON.stringify([['Desk FX rates','Rev 1','Superseded'],['Desk FX rates','Rev 2','In force'],['Desk FX rates','Rev 3','Effective later']]))}`,`JSON.stringify(${tables.rows})`);
 await check('the converter offers only the revision in force at the date',offered(tables.convert),offeredText(tables.convert));
 await step('FX tables state each revision\'s standing at this date. Calculations use the revision in force.',tables.grid);

 // The default is the person's saved record: a reloaded page reads it again.
 await command('Page.reload');await wait(loaded(idle),30000);
 await openDate(browser);await openPnl(browser);
 await wait(`${inEuro}&&`+idle);
 await check('a reloaded page starts the header, and Trading P&L, on the saved default',`${value(header.currency)}==='eur'&&${inEuro}`,summary);
 await step('After a reload the saved default is still where the header starts.','#reporting-currency-control');

 // The default is cleared from another page: the header reads it again on the way back to Risk.
 await openDatedCash(browser);
 await click('#profile-open');await wait(profileOpen);
 await check('the profile shows the saved default',`${value(profile('currency'))}==='eur'&&${chosen(profile('table'))}==='Desk FX rates'`);
 await set(profile('currency'),'');
 await step('Choosing "No default" in the profile clears it.','#profile-reporting-default');
 await submit('#preferences-form');await wait("!document.querySelector('#profile-dialog').open&&"+idle);
 await wait(`${chosen(cash.table)}==='Choose an FX table…'&&`+idle);
 await check('with the default cleared the dated cash FX calculator asks for an FX table and a reporting currency',
  `${shown(cash.table)}&&${chosen(cash.table)}==='Choose an FX table…'&&${chosen(cash.currency)}==='Choose a reporting currency…'&&${note(cash.note)}===''`);
 await step('With no default, the calculator asks for an FX table and a reporting currency.','[data-fx="cash-table"]');
 await openPnl(browser);await wait(`${native}&&`+idle);
 await check('back on Trading P&L the header, and the form, are in native currencies',`${value(header.currency)}===''&&${native}`,summary);
 await step('Back on Trading P&L, the header and the form are in native currencies.','#reporting-currency-control');
}
