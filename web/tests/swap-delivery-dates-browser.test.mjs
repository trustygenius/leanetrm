import test from 'node:test';
import assert from 'node:assert/strict';
import {browserAvailable,withBrowserPage,browserTestTimeout} from './browser-page.mjs';

// One floating side over synthetic monthly periods. `s` is what the editor would hold: the periods the backend last qualified,
// whether the terms are complete, and whether a booked trade is open. Nothing here checks the terms again, so every assertion
// holds whether that check succeeds, fails or is overtaken.
const page='<input id="swap-floating-from" type="date"><input id="swap-floating-to" type="date">';
const mount=`(async()=>{
 const {setupSwapDeliveryDates}=await import('/swap-delivery-dates.js'),{deliveryChoices}=await import('/swap-selection.js');
 const month=(deliveryFrom,deliveryTo)=>({resetFrequency:'monthly',averagingMethod:'none',deliveryFrom,deliveryTo});
 window.month=month;window.s={periods:[month('2021-01-01','2021-02-01'),month('2021-02-01','2021-03-01'),month('2021-03-01','2021-04-01')],ready:true,booked:false,readOnly:false,edits:0};
 window.field=suffix=>document.querySelector('#swap-floating-'+suffix);
 window.dates=setupSwapDeliveryDates({sides:['floating'],input:(side,suffix)=>field(suffix),label:(side,suffix)=>'Floating delivery '+suffix,
  choices:()=>deliveryChoices(s.periods,'monthly','none',field('from').value),ready:()=>s.ready,busy:()=>!s.ready,booked:()=>s.booked,readOnly:()=>s.readOnly,edited:()=>{s.edits++;}});
 window.enter=(from,to)=>{field('from').value=from;field('to').value=to;dates.sync();};
 window.shown=()=>({from:field('from').value,to:field('to').value,
  fromCalendar:document.querySelector('#swap-floating-from-calendar').textContent,toCalendar:document.querySelector('#swap-floating-to-calendar').textContent,
  notes:[...document.querySelectorAll('.field-help:not([hidden])')].map(note=>note.textContent).filter(text=>text.startsWith('Entered date')),
  ends:[...document.querySelector('#swap-floating-to-calendar').parentElement.querySelectorAll('[data-date]')].filter(cell=>!cell.disabled).map(cell=>cell.dataset.date),
  starts:[...document.querySelector('#swap-floating-from-calendar').parentElement.querySelectorAll('[data-date]')].filter(cell=>!cell.disabled).map(cell=>cell.dataset.date)});
})()`;
const run=(name,body)=>test(name,{skip:!browserAvailable,timeout:browserTestTimeout},()=>withBrowserPage(page,async evaluate=>{await evaluate(mount);await body(evaluate);}));

run('a new swap’s changed start drops the unpaired end from the value and the calendar together',async evaluate=>{
 const paired=await evaluate("(()=>{enter('2021-01-01','2021-02-01');return shown();})()");
 assert.equal(paired.to,'2021-02-01');assert.match(paired.toCalendar,/2021/);assert.deepEqual(paired.notes,[]);
 // The start changes and the terms are never checked again: the request failed, or the page was busy and skipped it.
 const changed=await evaluate("(()=>{field('from').value='2021-03-01';dates.startChanged('floating');return shown();})()");
 assert.equal(changed.from,'2021-03-01');assert.equal(changed.to,'');
 assert.equal(changed.toCalendar,'Choose a date…');assert.deepEqual(changed.notes,[]);assert.deepEqual(changed.ends,['2021-04-01']);
});

run('a reply for the earlier start does not bring the dropped end back',async evaluate=>{
 const late=await evaluate("(()=>{enter('2021-01-01','2021-02-01');field('from').value='2021-03-01';dates.startChanged('floating');s.periods=[...s.periods];const cleared=dates.sync(true,'floating');return {cleared,...shown()};})()");
 assert.equal(late.cleared,false);assert.equal(late.from,'2021-03-01');assert.equal(late.to,'');assert.equal(late.toCalendar,'Choose a date…');
});

run('an end the backend pairs with the start is kept',async evaluate=>{
 const kept=await evaluate("(()=>{enter('2021-01-01','2021-02-01');dates.startChanged('floating');return shown();})()");
 assert.equal(kept.to,'2021-02-01');assert.match(kept.toCalendar,/2021/);
});

run('a month the backend did not qualify is not a start and is not bridged by an end',async evaluate=>{
 const gap=await evaluate("(()=>{s.periods=[month('2020-11-01','2020-12-01'),month('2021-01-01','2021-02-01')];enter('2020-11-01','2020-12-01');const first=shown();field('from').value='2021-01-01';dates.startChanged('floating');return {first,then:shown()};})()");
 assert.deepEqual(gap.first.ends,['2020-12-01']);assert.deepEqual(gap.first.starts,['2020-11-01']);
 assert.equal(gap.then.to,'');assert.deepEqual(gap.then.ends,['2021-02-01']);assert.deepEqual(gap.then.starts,['2021-01-01']);
});

run('changed observation terms keep a new swap’s dates in view until the backend answers, then drop the ones it does not offer',async evaluate=>{
 // The sampling changed, so no periods are known; that check failing leaves this state in place.
 const waiting=await evaluate("(()=>{enter('2021-01-01','2021-02-01');s.periods=[];s.ready=false;dates.sync(true,'floating');return shown();})()");
 assert.equal(waiting.from,'2021-01-01');assert.equal(waiting.to,'2021-02-01');
 assert.deepEqual(waiting.notes,['Entered date: 2021-01-01 · select compatible observation terms to verify availability.','Entered date: 2021-02-01 · select compatible observation terms to verify availability.']);
 const answered=await evaluate("(()=>{s.periods=[month('2021-03-01','2021-04-01')];s.ready=true;const cleared=dates.sync(true,'floating');return {cleared,...shown()};})()");
 assert.equal(answered.cleared,true);assert.equal(answered.from,'');assert.equal(answered.to,'');
 // With no start there is no end to offer.
 assert.equal(answered.fromCalendar,'Choose a date…');assert.equal(answered.toCalendar,'No dates with data');assert.deepEqual(answered.starts,['2021-03-01']);assert.deepEqual(answered.notes,[]);
});

run('an amendment keeps its booked end beside a changed start and says it is unverified',async evaluate=>{
 const amended=await evaluate("(()=>{s.booked=true;enter('2021-01-01','2021-02-01');field('from').value='2021-03-01';dates.startChanged('floating');const cleared=dates.sync(true,'floating');return {cleared,...shown()};})()");
 assert.equal(amended.cleared,false);assert.equal(amended.to,'2021-02-01');
 assert.deepEqual(amended.notes,['Entered date: 2021-02-01 · select compatible observation terms to verify availability.']);assert.deepEqual(amended.ends,['2021-04-01']);
});

run('choosing a date in a calendar writes the input and reports the edit',async evaluate=>{
 const chosen=await evaluate("(()=>{enter('2021-01-01','');let changes=0;field('to').addEventListener('change',()=>changes++);document.querySelector('#swap-floating-to-calendar').parentElement.querySelector('[data-date=\"2021-02-01\"]').click();return {changes,edits:s.edits,...shown()};})()");
 assert.equal(chosen.to,'2021-02-01');assert.equal(chosen.changes,1);assert.equal(chosen.edits,1);
});
