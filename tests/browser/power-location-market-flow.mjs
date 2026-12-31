// A power contract at a hub with a day-ahead and a real-time price names the market it settles on (D655).
// Shared by the power location acceptance check and the feature video recording.
import {openPpaBookings} from './new-trade.mjs';
import {ppaCaptureScript,ppaTicket} from './ppa-ticket.mjs';

const market='#ppa-component-0-market';
const shown=id=>`document.querySelector('#${id}').textContent`;

export async function openHub({command,evaluate,wait,click,set,persona,idle,url}){
 await command('Runtime.enable');await command('Page.enable');
 await command('Emulation.setDeviceMetricsOverride',{width:1440,height:1000,deviceScaleFactor:1,mobile:false});
 await command('Page.navigate',{url:url+'/'});await wait("document.body?.dataset.startupState==='ready'&&"+idle,30000);await persona('trader');
 await click('#profile-open');await set('#zone','America/New_York');await click('#preferences-form button[type=submit]');await wait(idle);
 await evaluate(ppaCaptureScript);
 await set('#snapshot',await evaluate("(async()=>{const w=await(await window.workspaceFetch('/api/workspace')).json();return w.frames.find(f=>f.at.startsWith('2020-12-18')&&w.initialFrameIds.includes(f.id)).id;})()"));await wait(idle,30000);
 await openPpaBookings({click,wait,evaluate});
}

/** Books 80 MW for 2 November 2031, a Sunday of 25 off-peak hours, bought at 40. Off-peak is 40 day-ahead and 60 real-time. */
export async function runPowerLocationMarketFlow({evaluate,wait,click,set,check,idle},step=async()=>{}){
 const ticket=ppaTicket({evaluate,wait,click,set});
 const priced=async(name,amount)=>check(`the ${name} contract is worth its hours at that market's price`,`${shown('ppa-measures')}.includes(${JSON.stringify(amount)})&&document.querySelector('#error').hidden`,shown('ppa-measures'));
 await ticket.chooseFrame('2020-12-18T16:00:00Z');
 await ticket.terms('fixed_physical',async()=>{},async()=>{
  await check('a hub with two prices offers both markets by name and chooses neither',
   `[...document.querySelector('${market}').options].map(o=>o.textContent).join('|')==='Choose…|Day-ahead|Real-time|Not stated in the contract'&&document.querySelector('${market}').value===''`,`[...document.querySelector('${market}').options].map(o=>o.textContent)`);
  await step('This hub has a day-ahead and a real-time price. The delivery asks which one it settles on.',market);
  await click('#ppa-preview');
  await check('a contract without a choice of market is not priced',`${shown('error')}==='Complete Power: Market.'&&document.querySelector('#ppa-result').hidden`,shown('error'));
  await set(market,'not_stated');await click('#ppa-preview');await wait(idle,30000);
  await check('a contract that states no market is refused where two prices cover its delivery',`${shown('ppa-error')}.includes('Choose the market the contract settles on.')&&document.querySelector('#ppa-result').hidden`,shown('ppa-error'));
  await step('It is not priced until one of the two is chosen.','#ppa-error');
  await set(market,'DA');
 });
 await priced('day-ahead','0.000');
 await step('Day-ahead: 2,000 MWh bought at 40 and worth 40.','#ppa-measures');
 await set(market,'RT');await click('#ppa-preview');await ticket.nativeReady();
 await priced('real-time','40,000.000');
 await step('Real-time: the same 2,000 MWh are worth 60, so the contract gains 40,000.','#ppa-measures');
 await set('#ppa-reason','Synthetic real-time delivery');await click('#ppa-confirm');await click('#ppa-submit');
 await wait("!!window.ppaSavedTrade&&"+idle,60000);
 const delivery="[...document.querySelectorAll('#position-details dt')].filter(term=>term.textContent==='Market').map(term=>term.nextElementSibling.textContent)";
 await wait(`${delivery}.length===1&&`+idle,60000);
 await check('the booked contract shows the market it settles on',`${delivery}[0]==='Real-time'&&document.querySelector('#error').hidden`,delivery);
 await evaluate("[...document.querySelectorAll('#position-details dt')].find(term=>term.textContent==='Market').scrollIntoView({block:'center',behavior:'instant'})");
 await step('Booked. The trade shows the market it settles on.');
}
