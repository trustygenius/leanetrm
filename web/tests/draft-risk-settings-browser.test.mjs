import test from 'node:test';
import assert from 'node:assert/strict';
import {browserAvailable,browserTestTimeout,withBrowserPage} from './browser-page.mjs';

test('new draft risk uses configured settings and an explicit legacy override can reset to configured',
 {skip:!browserAvailable,timeout:browserTestTimeout},()=>withBrowserPage('<section id="draft"></section>',async evaluate=>{
 await evaluate(`(async()=>{
  window.requests=[];window.pending=Promise.resolve();
  (await import('/draft-valuation.js')).draftValuation(document.querySelector('#draft'),{
   product:'futures',api:async(path,body)=>{
    if(path==='amounts/display')return body.map(x=>x.value);
    if(path==='futures/price')return {context:{contextId:'synthetic-context'},canRunDealRisk:true,unbooked:true,
      measure:'execution_pnl',currency:'USD',executionPnl:'0',bumpPolicy:'explicit_tick',numericalPolicy:'exact',riskSettingsVersion:'configured_curve_risk_v1'};
    if(path==='futures/draft-risk'){requests.push(body);return {projectionPolicies:[],measure:'execution_pnl',currency:'USD',factors:[]};}
    throw Error(path);
   },act:work=>pending=work(),busy:()=>false,draft:async()=>({context:{snapshotId:'synthetic-snapshot'}}),key:()=> 'draft',
   denied:()=>{},markets:()=>[],shape:async()=> 'unused'});
  document.querySelector('#futures-draft-price').click();await pending;
  document.querySelector('#futures-draft-risk').click();await pending;
 })()`);
 assert.deepEqual(await evaluate('requests[0].priceSettings'),{version:'configured_curve_risk_v1',overrides:[]});
 assert.equal(await evaluate('requests[0].bumpPolicy'),'configured_curve_risk_v1');
 await evaluate(`(async()=>{
  const mode=document.querySelector('#futures-draft-risk-settings');mode.value='legacy';mode.dispatchEvent(new Event('change'));
  document.querySelector('#futures-draft-risk').click();await pending;
  mode.value='configured';mode.dispatchEvent(new Event('change'));document.querySelector('#futures-draft-risk').click();await pending;
 })()`);
 assert.equal(await evaluate('requests[1].bumpPolicy'),'explicit_tick');
 assert.equal(await evaluate('requests[1].priceSettings??null'),null);
 assert.deepEqual(await evaluate('requests[2].priceSettings'),{version:'configured_curve_risk_v1',overrides:[]});
}));
