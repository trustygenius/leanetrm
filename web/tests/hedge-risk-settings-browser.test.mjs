import test from 'node:test';
import assert from 'node:assert/strict';
import {browserAvailable,browserTestTimeout,withBrowserPage} from './browser-page.mjs';

test('hedge factors resolve configured settings with explicit override and reset',
 {skip:!browserAvailable,timeout:browserTestTimeout},()=>withBrowserPage('<main id="host"></main>',async evaluate=>{
 const result=await evaluate(`(async()=>{
  const {setupStructuredPowerHedges}=await import('/structured-power-hedges-view.js');
  const host=document.querySelector('#host'),requests=[];let pending=Promise.resolve();
  setupStructuredPowerHedges(host,{api:async(path,body)=>{
   if(path==='physical/power-trades/catalog')return {snapshotId:'s',contextId:'c',books:[{id:'b',name:'Synthetic'}]};
   if(path==='portfolio/risk/scope')return {snapshotId:'s',contextId:'c',trades:[{tradeId:'h',tradeReference:'H',bookId:'b',product:'future',available:true}],nextOffset:null};
   if(path==='portfolio/risk/catalog')return {pricingPolicy:{},numericalPolicy:'exact',bumpConvention:'absolute_symmetric_v1',context:{contextId:'c'},scenarioTargets:[
    {id:'f',label:'Synthetic factor',unit:'USD/MWh',kind:'contract',factor:{coordinate:'market_quote',target:{kind:'contract',contract:'k'}},shockDefault:{status:'configured',size:'0.25',sources:[]}}]};
   if(path==='physical/power-trades/hedges'){requests.push(body);return {valuation:{snapshotId:'s',context:{contextId:'c'}},operatingTradeId:'o',hedgeTradeIds:['h'],baseValues:[],priceChanges:[],priceSettings:{factors:[{selection:body.priceSettings.overrides.length?'override':'configured',size:body.priceSettings.overrides[0]?.size??'0.25',axisId:'f'}]}};}
   if(path==='amounts/display')return body.map(x=>x.value);throw Error(path);
  },zone:()=> 'UTC',act:work=>pending=work(),busy:()=>false,source:()=>({snapshotId:'s',contextKey:'k'}),selected:()=>({tradeId:'o',bookId:'b',tradeReference:'O'})});
  const field=label=>[...host.querySelectorAll('label')].find(n=>n.firstChild.textContent===label)?.querySelector('input,select');
  const set=(label,value)=>{const n=field(label);if(!n)throw Error('Missing '+label);n.value=value;n.dispatchEvent(new Event('change',{bubbles:true}));};
  const click=async text=>{[...host.querySelectorAll('button')].find(n=>n.textContent===text).click();await pending;};
  await click('Load hedge books');set('Hedge report books','b');await click('Load financial hedge choices');set('Financial hedge trades','h');await click('Load shared factor choices');
  set('Shared price factor','f');set('Hedge numerical policy','exact');set('Hedge pricing policy','selected_catalog_policy');set('Hedge aggregation policy','shared_price_changes_v1');set('Hedge report convention','operating_right_price_hedge_v1');
  await click('Calculate price hedge report');const effective=host.textContent.includes('0.25');
  set('Risk settings','override');set('Absolute symmetric bump','0.5');await click('Calculate price hedge report');
  await click('Reset to configured');await click('Calculate price hedge report');return {requests,effective};
 })()`);
 assert.equal(result.effective,true);
 assert.equal(result.requests[0].bumps[0].size,'');
 assert.deepEqual(result.requests[0].priceSettings,{version:'configured_curve_risk_v1',overrides:[]});
 assert.equal(result.requests[1].priceSettings.overrides[0].size,'0.5');
 assert.deepEqual(result.requests[2].priceSettings.overrides,[]);
}));
