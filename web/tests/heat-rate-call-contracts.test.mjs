import test from 'node:test';
import assert from 'node:assert/strict';
import {browserAvailable,browserTestTimeout,withBrowserPage} from './browser-page.mjs';

test('each exercise day listed in the shared table links to the power and fuel contracts retained for its own day',{skip:!browserAvailable,timeout:browserTestTimeout},()=>withBrowserPage('<main></main>',async evaluate=>{
 const result=await evaluate(`(async()=>{
  const {readHeatRateCallView}=await import('/heat-rate-call-view.js');
  const h={tradeId:'t',bindingId:'b',instrumentType:'heat_rate_call',definitionRevisionId:'def',executedAt:'2030-02-01T12:00:00Z',booking:{}};
  const position={...h,quantity:'2',curve:'power',fuelCurve:'gas',exerciseStyle:'daily_automatic_cash_exercise_v1',model:'spread_call_kirk_lognormal_v1',unavailableReason:null};
  const exercises=['2030-02-28','2030-03-01'].map((day,i)=>({delivery_day:day,exercise_at:day+'T11:00:00Z',payment_at:day+'T16:00:00Z',energy_per_unit:'12',power_contract_id:'p'+i,fuel_contract_id:'g'+i}));
  const opened=[],details=await readHeatRateCallView(async()=>({position,exercises}),{},h,(...exact)=>opened.push(exact));
  const host=document.querySelector('main');details.view('UTC').termsContent(host);
  let row;for(let i=0;i<100&&!(row=host.querySelector('.tabulator-row[data-row-key="2030-03-01"]'));i++)await new Promise(r=>setTimeout(r,20));
  row.click();await new Promise(r=>setTimeout(r,0));
  for(const b of host.querySelectorAll('.options-underlying-links button'))b.click();
  return {opened,chart:host.querySelector('.chart')?.getAttribute('aria-label'),scope:host.textContent.includes('Values and exercise determinations by delivery day are not available yet.')};
 })()`);
 assert.deepEqual(result.opened,[['power','p1','def'],['gas','g1','def']]);
 assert.equal(result.chart,'Exercise energy per capacity unit');assert.equal(result.scope,true,'the view says what the backend does not return');
}));
