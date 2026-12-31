// A change to a booked trade that a second person approves, from turning the rule on to applying the change. Starts with the rule off
// and turns it off again at the end.
import {newTrade} from './new-trade.mjs';
import {chooseFutures} from './futures-selection.mjs';

const read=selector=>`document.querySelector(${JSON.stringify(selector)})`;

export async function openTradeChanges({command,wait,persona,idle,url}){
 await command('Runtime.enable');await command('Page.enable');
 await command('Emulation.setDeviceMetricsOverride',{width:1440,height:1000,deviceScaleFactor:1,mobile:false});
 await command('Page.navigate',{url:url+'/'});
 await wait(`!!${read('#profile-open')}&&`+idle,30000);
 await persona('admin');
}

export async function runTradeChangesFlow(browser,stamp=Date.now(),step=async()=>{}){
 const {evaluate,wait,click,set,submit,check,persona,idle}=browser,login='synthetic_approver_'+stamp,name='Synthetic approver '+stamp;
 const policy=async on=>{
  await click('#nav-admin');await wait(idle);
  if(!await evaluate(`${read('#trade-change-policy-page details')}.open`))await click('#trade-change-policy-page summary');
  if(await evaluate(`${read('[data-policy-field=secondPerson]')}.checked`)!==on)await click('[data-policy-field=secondPerson]');
 };
 const savePolicy=async()=>{await evaluate(`${read('#trade-change-policy-page form')}.requestSubmit()`);await wait(idle);};
 const openPage=async()=>{await click('#nav-trade-changes');await wait(`!${read('#trade-changes-page')}.hidden&&${idle}`);};
 const openChange=async()=>{await click('[data-trade-changes-table=proposals] [data-trade-change]');await wait(`!!${read('[data-trade-changes-table=values]')}`);};
 const message=text=>`${read('[data-trade-changes=message]')}.textContent.includes(${JSON.stringify(text)})`;

 await click('#nav-admin');await wait(idle);
 await click('#admin-new');await set('#admin-name',name);await set('#admin-login',login);await set('#admin-kind','human');
 await click('#admin-roles input[value=trade_change_approver]');await submit('#admin-form');await wait(idle);
 await check('an account can hold only the approver role',`${read('#admin-members')}.textContent.includes(${JSON.stringify(name)})&&${read('#error')}.hidden`);
 await step('A second person gets the Trade change approver role. It approves changes and can change nothing itself.','#admin-roles');
 await policy(true);await step('The access administrator turns the rule on. It is off in every workspace until then.','#trade-change-policy-page');
 await savePolicy();
 await check('the rule is saved',`${read('[data-policy-field=secondPerson]')}.checked&&${read('#error')}.hidden`);

 await persona('trader');
 const frame=await evaluate("(async()=>{const w=await(await window.workspaceFetch('/api/workspace')).json();return w.frames.find(f=>f.at.startsWith('2020-12-18')&&w.initialFrameIds.includes(f.id)).id;})()");
 await set('#snapshot',frame);await wait(idle);await click('#nav-futures');await wait(idle);
 await newTrade(browser,'futures');await chooseFutures(browser);await evaluate(`${read('#futures-book')}.selectedIndex=1`);
 await set('#futures-lots','12');await set('#futures-execution','2.9');
 await evaluate("for(const id of ['futures-legal-entity','futures-counterparty','futures-clearing-broker']){const s=document.getElementById(id);s.selectedIndex=1;s.dispatchEvent(new Event('input',{bubbles:true}));}");
 await submit('#futures-form');await wait(idle);
 await check('a new booking needs no approval',`${read('#error')}.hidden&&!${read('#position-details')}.hidden&&!!${read('#position-details-head .side-panel-reference')}?.textContent`,`${read('#error')}.textContent`);
 const reference=await evaluate(`${read('#position-details-head .side-panel-reference')}.textContent`);
 await click('#side-panel-amend');await wait(`!${read('#trade-editing')}.hidden&&${read('#trade-lots')}.value==='12'&&${idle}`);
 await set('#trade-lots','15');await set('#trade-reason','Lots were keyed wrong');
 await submit('#trade-amend-form');await wait(`!${read('#trade-preview-result')}.hidden&&${idle}`);
 await step(`The trader changes ${reference} from 12 to 15 lots.`,'#trade-lots');
 await evaluate("window.__asked=[];window.confirm=text=>{window.__asked.push(text);return true;}");
 await click('#trade-confirm');await click('#trade-submit');await wait(idle);
 await check('the refused change asks whether to send it, and says that nothing changed',
  `window.__asked.length===1&&window.__asked[0].startsWith('Another person has to approve this change.')&&!${read('#notice')}.hidden&&${read('#notice')}.textContent.includes('Sent for approval. The trade has not changed.')&&${read('#error')}.hidden&&(${read('#trade-editing')}.hidden||${read('#trade-error')}.hidden)`,
  `[window.__asked,${read('#notice')}.textContent,${read('#trade-editing')}.hidden,${read('#trade-error')}.hidden,${read('#trade-error')}.textContent]`);
 await step('The database refuses to save it alone. The trader sends it for approval.','#notice');
 await openPage();await openChange();
 await check('the sender can withdraw the change and cannot approve it',`!!${read('[data-trade-changes=withdraw]')}&&!${read('[data-trade-changes=approve]')}&&!${read('[data-trade-changes=apply]')}`);
 await step('Whoever sent it cannot approve it.','[data-trade-changes=detail]');

 await persona(login);await openPage();await openChange();
 await check('the approver reads each value now and after the change',
  `(rows=>rows.length===1&&[...rows[0].cells].map(c=>c.textContent).join('|')==='Lots|12|15')([...document.querySelectorAll('[data-trade-changes-table=values] tbody tr')])&&${read('[data-trade-changes=detail]')}.textContent.includes('Lots were keyed wrong')`,
  `${read('[data-trade-changes=detail]')}.textContent`);
 await step('The approver reads each value now and after the change, and the reason.','[data-trade-changes-table=values]');
 await click('[data-trade-changes=approve]');await wait(idle);
 const said=`[${JSON.stringify(reference)},${read('[data-trade-changes=message]')}.textContent,${read('#error')}.textContent]`;
 await check('the change is approved',message(`can now apply the change to ${reference}.`),said);
 await step('Approved. The trade still has its old terms.','[data-trade-changes=message]');

 await persona('trader');await set('#snapshot',frame);await wait(idle);await openPage();await openChange();
 await click('[data-trade-changes=apply]');await wait(idle);
 await check('the trader applies the approved change once',`${message(`${reference} is changed.`)}&&!${read('[data-trade-changes=apply]')}&&${read('[data-trade-changes-table=proposals]')}.textContent.includes('Applied')`,`[${read('[data-trade-changes=message]')}.textContent,${read('#error')}.textContent]`);
 await step('The trader applies it. The trade gets its new version, once.','[data-trade-changes=detail]');

 await persona('admin');await policy(false);await savePolicy();
 await check('the rule can be turned off again',`!${read('[data-policy-field=secondPerson]')}.checked&&${read('#error')}.hidden`);
}
