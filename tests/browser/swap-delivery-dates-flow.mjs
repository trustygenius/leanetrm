// A new swap's delivery start and end in the ticket itself: the end entered for one start does not outlive a change of start,
// whether the observation terms are then checked again, that check fails, or its reply arrives after another change. Nothing is booked.
import {chooseSwapSides} from './swap-sides.mjs';
import {newTrade,closeNewTrade} from './new-trade.mjs';

const input=suffix=>`document.querySelector('#swap-floating-${suffix}')`;
const calendar=suffix=>`document.querySelector('#swap-floating-${suffix}-calendar')`;
// The submitted end and the calendar that shows it, read in one evaluation.
const endCleared=`${input('to')}.value===''&&${calendar('to')}.textContent==='Choose a date…'`;
const endShown=date=>`${input('to')}.value===${JSON.stringify(date)}&&${calendar('to')}.textContent!=='Choose a date…'`;
const noError="document.querySelector('#swap-error').hidden";
const lastCheck="window.__deliveryDates.checks.at(-1)";

/** Runs from the Blotter as an account that may book swaps, on a frame whose gas forward curve has contiguous monthly contracts. */
export async function run({evaluate,wait,click,set:setValue,check,idle},curve='base_forward'){
 const set=async(selector,value)=>{await setValue(selector,value);await wait(idle);};
 const state=`({from:${input('from')}.value,to:${input('to')}.value,shown:${calendar('to')}.textContent,error:document.querySelector('#swap-error').textContent,checks:window.__deliveryDates.checks.slice(-3)})`;
 // Records each observation-terms check, and can fail the next one or hold its reply.
 await evaluate(`(()=>{const send=window.fetch,probe=window.__deliveryDates={send,checks:[],catalog:null,fail:false,hold:false,release:null};
  window.fetch=async(request,init)=>{const path=new URL(typeof request==='string'?request:request.url,location.href).pathname;
   if(path!=='/api/swaps/observation-options'&&path!=='/api/swaps/catalog')return send(request,init);
   if(path==='/api/swaps/catalog'){const response=await send(request,init);probe.catalog=await response.clone().json();return response;}
   const body=JSON.parse(init.body),entry={from:body.deliveryFrom??null,to:body.deliveryTo??null,status:null};probe.checks.push(entry);
   if(probe.fail){probe.fail=false;entry.status=503;return new Response(JSON.stringify({code:'request_failed',message:'Synthetic observation failure'}),{status:503,headers:{'Content-Type':'application/json'}});}
   const response=await send(request,init);entry.status=response.status;
   if(probe.hold){probe.hold=false;await new Promise(resolve=>probe.release=resolve);}
   return response;};})()`);
 try{
  await newTrade({click,wait},'swaps');await chooseSwapSides({click,wait,idle});
  await wait('!!window.__deliveryDates.catalog');
  const source=await evaluate(`window.__deliveryDates.catalog.indices.find(index=>index.curve===${JSON.stringify(curve)})`);
  await set('#swap-price-mode','agreed');await set('#swap-commodity',source.commodity);await set('#swap-index',source.index);await set('#swap-reset-frequency','monthly');
  await set('#swap-projection',JSON.stringify([source.definitionRevisionId,source.curve,source.index]));await set('#swap-settlement-mode','curve_target');await set('#swap-averaging','none');
  const months=source.contracts.map(contract=>[contract.deliveryFrom,contract.deliveryTo]);
  if(months.length<4||months.some(([from,to],n)=>n>0&&months[n-1][1]!==from||new Date(to)-new Date(from)>31*86400000))throw Error('The delivery-date flow needs four contiguous monthly contracts.');
  const [[first,firstEnd],,[third,thirdEnd],[,twoMonthEnd]]=months;

  await set('#swap-floating-from',first);await set('#swap-floating-to',firstEnd);
  await check('a qualified month is entered as a start and its paired end',`${endShown(firstEnd)}&&${noError}&&${lastCheck}.status===200`,state);

  // The start is chosen in its calendar, as a person does, so the ticket's own change handling runs.
  await evaluate(`(()=>{const picker=${calendar('from')}.parentElement,target=${JSON.stringify(third)};
   for(let n=0;n<12&&!picker.querySelector('[data-date="'+target+'"]');n++)picker.querySelector('[aria-label="Next month with data"]').click();
   picker.querySelector('[data-date="'+target+'"]').click();window.__deliveryDates.atChange=${endCleared};})()`);
  await wait(idle);
  await check('choosing another start in its calendar drops the earlier end from the value and the calendar at once',`window.__deliveryDates.atChange&&${input('from')}.value===${JSON.stringify(third)}&&${endCleared}`,state);
  await check('the new start is checked alone, without the earlier end, and nothing is refused',`${lastCheck}.from===${JSON.stringify(third)}&&${lastCheck}.to===null&&${lastCheck}.status===200&&${noError}`,state);
  await check('the end calendar then offers only the month the backend pairs with the new start',`[...${calendar('to')}.parentElement.querySelectorAll('[data-date]')].filter(cell=>!cell.disabled).map(cell=>cell.dataset.date).join()===${JSON.stringify(thirdEnd)}`,state);

  await set('#swap-floating-to',thirdEnd);
  await evaluate(`(()=>{window.__deliveryDates.fail=true;const start=${input('from')};start.value=${JSON.stringify(first)};start.dispatchEvent(new Event('input',{bubbles:true}));start.dispatchEvent(new Event('change',{bubbles:true}));})()`);
  await wait(idle);
  await check('a failed check after a start change leaves the dropped end dropped, in the value and the calendar',`${lastCheck}.status===503&&${lastCheck}.to===null&&${input('from')}.value===${JSON.stringify(first)}&&${endCleared}&&document.querySelector('#swap-error').textContent==='Synthetic observation failure'`,state);

  // A check of the first month is still unanswered when the start changes; its reply then arrives for dates no longer entered.
  await evaluate(`(()=>{window.__deliveryDates.hold=true;const end=${input('to')};end.value=${JSON.stringify(firstEnd)};end.dispatchEvent(new Event('input',{bubbles:true}));end.dispatchEvent(new Event('change',{bubbles:true}));})()`);
  await wait('!!window.__deliveryDates.release');
  await evaluate(`(()=>{const start=${input('from')};start.value=${JSON.stringify(third)};start.dispatchEvent(new Event('input',{bubbles:true}));start.dispatchEvent(new Event('change',{bubbles:true}));window.__deliveryDates.atChange=${endCleared};window.__deliveryDates.release();window.__deliveryDates.release=null;})()`);
  await wait(idle);
  await check('a start changed while an earlier check is unanswered drops the end at once',`window.__deliveryDates.atChange&&${lastCheck}.from===${JSON.stringify(first)}&&${lastCheck}.to===${JSON.stringify(firstEnd)}`,state);
  await check('the late reply for the earlier dates does not bring the dropped end back',`${input('from')}.value===${JSON.stringify(third)}&&${endCleared}&&${noError}`,state);

  await set('#swap-floating-to',thirdEnd);
  await check('the paired end is then accepted for the new start',`${endShown(thirdEnd)}&&${lastCheck}.from===${JSON.stringify(third)}&&${lastCheck}.to===${JSON.stringify(thirdEnd)}&&${lastCheck}.status===200&&${noError}`,state);
  await set('#swap-floating-from',third);
  await check('an end the backend pairs with the start is kept when the start is confirmed',`${endShown(thirdEnd)}&&${noError}`,state);

  // An end two months after the start is not offered in the calendar; entered directly, the backend still refuses it.
  await setValue('#swap-floating-to',twoMonthEnd);await wait(idle);
  await check('a period of more than one month is still refused by the backend',`${lastCheck}.status===422&&!document.querySelector('#swap-error').hidden&&document.querySelector('#swap-error').textContent.includes('one complete delivery month')`,state);
  await set('#swap-floating-to',thirdEnd);
  await check('the single month is accepted again after that refusal',`${endShown(thirdEnd)}&&${lastCheck}.status===200&&${noError}`,state);
 }finally{
  await evaluate("(()=>{const probe=window.__deliveryDates;if(probe){probe.release?.();window.fetch=probe.send;delete window.__deliveryDates;}})()");
 }
 await closeNewTrade({click,evaluate,wait});
}
