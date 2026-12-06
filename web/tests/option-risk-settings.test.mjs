import test from 'node:test';
import assert from 'node:assert/strict';
import {prepareOptionRiskSettings,inspectOptionRiskSettings} from '../dist/option-risk-settings.js';

test('option inspection retains missing settings and exact override targets without resolving a default',async()=>{
 const calls=[],factor={coordinate:'market_quote',target:{kind:'contract',curve:{code:'synthetic'},contract:{id:'c'}}};
 const result=await inspectOptionRiskSettings(async(path,body)=>{
  calls.push(body);return {snapshotId:'s',definitionRevisionId:'d',context:{contextId:'cut'},groups:['f'],receipts:[],
   offers:body.underlying?[{axisId:'native',factor,shockDefault:{status:'missing',size:null}}]:[]};
 },{snapshotId:'s'},'p','d',{version:'configured_curve_risk_v1',overrides:[]});
 assert.equal(calls[1].inspect,true);assert.equal(calls[1].context.contextId,'cut');
 assert.equal(result.offers[0].shockDefault.status,'missing');assert.deepEqual(result.offers[0].factor,factor);
});

test('option preparation transports each native receipt under one exact backend cutoff',async()=>{
 const calls=[],context={snapshotId:'s',convention:'options',knowledgeMode:'current'},settings={version:'configured',overrides:[]};
 const prepared=await prepareOptionRiskSettings(async(path,body)=>{
  calls.push(body);
  return {snapshotId:'s',definitionRevisionId:'d',context:{contextId:'c',effectiveOn:'2026-01-01',knownAt:'2026-01-02',knownThrough:3},
   groups:['f1','f2'],receipts:body.underlying?[{axisId:body.underlying,size:'0.000123456789012345'}]:[]};
 },context,'product','d',settings);
 assert.equal(calls.length,3);
 assert.equal(calls[1].context.knowledgeMode,'retained');
 assert.equal(calls[2].context.contextId,'c');
 assert.deepEqual(prepared.resolvedPrices,[{axisId:'f1',size:'0.000123456789012345'},{axisId:'f2',size:'0.000123456789012345'}]);
 assert.equal(prepared.preparedContext.contextId,'c');
});

test('option preparation refuses a part at another cutoff',async()=>{
 await assert.rejects(prepareOptionRiskSettings(async(path,body)=>({snapshotId:'s',definitionRevisionId:'d',
  context:{contextId:body.underlying?'other':'c'},groups:['f'],receipts:[]}),
  {snapshotId:'s'},'product','d',{}),/context/);
});
