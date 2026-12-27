// A person's default reporting currency and FX table (D644): saved in the profile, then what Trading P&L and the dated
// cash FX calculator start on. The fixture supplies a second currency and the FX table "Desk FX rates" in two revisions
// (tools/reporting_default_fixture.py). All data is synthetic.
const profile=name=>`#profile-reporting-default [data-reporting-default="${name}"]`;
const value=selector=>`document.querySelector(${JSON.stringify(selector)}).value`;
const chosen=selector=>`document.querySelector(${JSON.stringify(selector)}).selectedOptions[0].textContent`;
const summary="document.querySelector('#risk-pnl-view .pnl-advanced summary').textContent";
const note=selector=>`(n=>n.hidden?'':n.textContent)(document.querySelector(${JSON.stringify(selector)}))`;
const pnl={currency:'#risk-pnl-view [data-pnl-fx="currency"]',table:'#risk-pnl-view [data-pnl-fx="table"]',note:'#risk-pnl-view .pnl-fx-default'};
const cash={table:'[data-fx="cash-table"]',currency:'[data-fx="cash-rep-ccy"]',note:'[data-fx="cash-default"]'};
const profileOpen=`document.querySelector('#profile-dialog').open&&!document.querySelector(${JSON.stringify(profile('currency'))}).disabled`;
const started=/^Starts on your default reporting currency and FX table\./;
// The flow uses no curve, so a load waits for the page and not the curve list, which the page shown may not draw.
const loaded=idle=>"!!document.querySelector('#profile-open')&&"+idle;
const shown=selector=>`document.querySelector(${JSON.stringify(selector)}).getClientRects().length>0`;

async function openDate({evaluate,set,wait,idle}){
 const frame=await evaluate("(async()=>{const w=await(await window.workspaceFetch('/api/workspace')).json();return w.frames.find(f=>f.at.startsWith('2020-12-18')&&w.initialFrameIds.includes(f.id)).id;})()");
 await set('#snapshot',frame);await wait(idle);
}
async function openPnl({click,wait,idle}){
 await click('#nav-risk');await wait("!document.querySelector('#risk-page').hidden&&"+idle);
 await click('#nav-risk-pnl');await wait(`${summary}!=='Advanced settings'&&!document.querySelector(${JSON.stringify(pnl.currency)}).parentElement.hidden&&`+idle);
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
 await check('Trading P&L starts in native currencies for a person with no saved default, and names no reporting currency',
  `${value(pnl.currency)}===''&&!/reporting currency|default/i.test(${summary})&&${note(pnl.note)}===''`,summary);
}

// Shared by the browser acceptance suite and the feature video recording.
export async function runReportingDefaultFlow(browser,step=async()=>{}){
 const {command,evaluate,wait,click,set,submit,check,idle}=browser;
 await step('Trading P&L reports each trade in its own currency until a reporting currency is chosen. All data shown is synthetic.','#risk-pnl-view .pnl-advanced');

 await click('#profile-open');await wait(profileOpen);
 await check('the profile offers a default reporting currency and FX table and has none saved',
  `${value(profile('currency'))}===''&&document.querySelector(${JSON.stringify(profile('table'))}).parentElement.hidden`);
 await set(profile('currency'),'eur');
 const table=await evaluate(`[...document.querySelector(${JSON.stringify(profile('table'))}).options].find(o=>o.textContent==='Desk FX rates')?.value??''`);
 await check('the profile lists the FX table once, by name, with no revision',`${JSON.stringify(table)}!==''&&[...document.querySelector(${JSON.stringify(profile('table'))}).options].filter(o=>o.textContent.startsWith('Desk FX rates')).length===1`);
 await set(profile('table'),table);
 await step('In the profile, choose a default reporting currency and a default FX table.','#profile-reporting-default');
 await submit('#preferences-form');await wait("!document.querySelector('#profile-dialog').open&&"+idle);
 await wait(`/your default$/.test(${summary})&&`+idle);
 await check('saving the default moves the open Trading P&L form to it, on the newest revision of the table, and the closed Advanced settings line says so',
  `!document.querySelector('#risk-pnl-view .pnl-advanced').open&&${summary}.endsWith(' · reporting currency EUR with Desk FX rates (Rev 2), your default')`,summary);
 await step('Trading P&L now starts on the default and says so, with the newest revision of the table.','#risk-pnl-view .pnl-advanced');

 await evaluate("document.querySelector('#risk-pnl-view .pnl-advanced').open=true");
 await check('the fields show the exact currency and table revision a run will send, and that they are the default',
  `${value(pnl.currency)}==='eur'&&${chosen(pnl.table)}==='Desk FX rates (Rev 2)'&&${started}.test(${note(pnl.note)})`,note(pnl.note));
 await step('Advanced settings show the currency and the exact table revision a run will send.',pnl.note);

 await set(pnl.currency,'');
 await check('native currencies chosen on the page stands over the default',`!/reporting currency|default/i.test(${summary})&&${note(pnl.note)}===''`,summary);
 await step('Choosing native currencies on the page overrides the default for this view.','#risk-pnl-view .pnl-advanced');
 await click('#risk-pnl-view .pnl-advanced button.secondary');
 await check('Restore offered values returns the form to the default',`${value(pnl.currency)}==='eur'&&${chosen(pnl.table)}==='Desk FX rates (Rev 2)'&&/your default$/.test(${summary})`,summary);

 // A change of Risk scope clears the form and reads it again: the fields are back, on the default.
 const book=await evaluate("document.querySelector('#risk-workspace-books option').value");
 await set('#risk-workspace-books',book);await wait(`!document.querySelector(${JSON.stringify(pnl.currency)}).parentElement.hidden&&`+idle);
 await check('after a change of Risk scope the form is read again and starts on the default',
  `${value(pnl.currency)}==='eur'&&${chosen(pnl.table)}==='Desk FX rates (Rev 2)'&&/your default$/.test(${summary})`,summary);
 await set('#risk-workspace-books','');await wait(`!document.querySelector(${JSON.stringify(pnl.currency)}).parentElement.hidden&&`+idle);

 await openDatedCash(browser);
 await check('the FX markets page shows the dated cash FX calculator',`${shown(cash.table)}&&${shown(cash.currency)}`);
 await check('the dated cash FX calculator starts on the same default and says so',
  `${chosen(cash.table)}==='Desk FX rates (Rev 2)'&&${value(cash.currency)}==='eur'&&${started}.test(${note(cash.note)})`,note(cash.note));
 await step('The dated cash FX calculator starts on the same default.',cash.note);

 // The default is the person's saved record: a reloaded page reads it again.
 await command('Page.reload');await wait(loaded(idle),30000);
 await openDate(browser);await openPnl(browser);
 await check('a reloaded page starts Trading P&L on the saved default',`${summary}.endsWith(' · reporting currency EUR with Desk FX rates (Rev 2), your default')`,summary);
 await step('After a reload the saved default is still what Trading P&L starts on.','#risk-pnl-view .pnl-advanced');

 await click('#profile-open');await wait(profileOpen);
 await check('the profile shows the saved default',`${value(profile('currency'))}==='eur'&&${chosen(profile('table'))}==='Desk FX rates'`);
 await set(profile('currency'),'');
 await step('Choosing "No default" in the profile clears it.','#profile-reporting-default');
 await submit('#preferences-form');await wait("!document.querySelector('#profile-dialog').open&&"+idle);
 await wait(`!/reporting currency/.test(${summary})&&`+idle);
 await check('with the default cleared Trading P&L is back in native currencies',`${value(pnl.currency)}===''&&!/reporting currency|default/i.test(${summary})`,summary);
 await openDatedCash(browser);
 await check('and the dated cash FX calculator asks for an FX table and a reporting currency',
  `${shown(cash.table)}&&${chosen(cash.table)}==='Choose an FX table…'&&${chosen(cash.currency)}==='Choose a reporting currency…'&&${note(cash.note)}===''`);
 await step('With no default, the calculator asks for an FX table and a reporting currency.','[data-fx="cash-table"]');
}
