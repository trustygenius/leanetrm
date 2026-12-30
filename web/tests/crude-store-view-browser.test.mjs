import test from 'node:test';
import assert from 'node:assert/strict';
import {browserAvailable,browserTestTimeout,withBrowserPage} from './browser-page.mjs';

const browser={skip:!browserAvailable,timeout:browserTestTimeout};
const html='<link rel="stylesheet" href="/vendor/tabulator.css"><link rel="stylesheet" href="/app.css"><main id="host"></main>';
const place={book:'book',deliveryCatalog:'catalog',grade:'grade',facility:'facility',custodyPoint:'tank'};
const month={definitionRevisionId:'definition',assignmentCode:'assignment',curveName:'Synthetic crude forward'};
const read={canChoosePrice:true,lots:[{receiptId:'receipt',tradeId:'trade',tradeReference:'Crude purchase',place,receivedAt:'2021-01-04T12:00:00Z',quantity:'700',reserved:'0',unit:'bbl',currency:'USD',value:null,unavailableReason:'crude_stock_price_expired'}],
 places:[{place,book:'Crude book',portfolio:'Physical',grade:'Synthetic grade',facility:'Synthetic terminal',custodyPoint:'Tank 1',unit:'bbl',currency:'USD',quantity:'700',value:null,unavailableReason:'crude_stock_price_expired',
  price:{id:'price-1',revision:1,curveName:'Synthetic crude forward',deliveryFrom:'2021-01-01',deliveryTo:'2021-02-01',expiryAt:'2021-01-14T18:00:00Z',expired:true,expiresSoon:false},
  history:[{id:'price-1',revision:1,curveName:'Synthetic crude forward',deliveryFrom:'2021-01-01',deliveryTo:'2021-02-01',expiryAt:'2021-01-14T18:00:00Z',effectiveAt:'2021-01-05T09:00:00Z',measuredAt:'2021-01-06T21:00:00Z',chosenBy:'Risk analyst',evidence:'First choice',quantity:'650',priceBasisChange:null}],
  options:[{...month,contractId:'february',deliveryFrom:'2021-02-01',deliveryTo:'2021-03-01',expiryAt:'2021-02-18T18:00:00Z'}]}]};
// The page's own store: `answers` holds what each path answers next, a function being called and an Error being refused.
const setup=`(async()=>{
 const {setupCrudeStore}=await import('/crude-store-view.js');
 Object.assign(window,{zone:'UTC',actor:'risk',close:{snapshotId:'close',knowledgeMode:'current'},working:false,sent:[],errors:[],answers:{},read:${JSON.stringify(read)}});
 const refusal=code=>Object.assign(Error(code??'The connection was lost.'),code?{code}:{});
 window.refuse=(path,...codes)=>{answers[path]=codes.map(refusal);};
 const api=async(path,body)=>{
  sent.push({path,body:structuredClone(body)});const next=answers[path]?.shift();
  if(next instanceof Error)throw next;if(next!==undefined)return structuredClone(next);
  if(path==='crude/inventory/read')return structuredClone(read);
  if(path==='time/inspect')return{candidates:[{instant:new Date(body.localTime+'Z').toISOString().replace('.000Z','Z'),offset:'+00:00'}]};
  if(path==='crude/inventory/price/preview')return{quantity:'700',previousPriceId:'price-1',previousValue:null,previousReason:'crude_stock_price_expired',value:'56420',unavailableReason:null,priceBasisChange:null};
  if(path==='crude/inventory/price')return{operationId:body.operationId,priceId:'price-2',revision:2,unchanged:false};
  if(path==='crude/inventory/price/status')return{};
  throw Error(path);};
 window.jobs=[];const act=work=>{working=true;store.sync();const job=work().catch(e=>{errors.push(e.message);}).finally(()=>{working=false;store.sync();});jobs.push(job);return job;};
 window.settle=async()=>{while(jobs.length)await Promise.all(jobs.splice(0));};
 window.build=()=>{const host=document.querySelector('#host');host.replaceChildren();const root=document.createElement('div');host.append(root);
  window.store=setupCrudeStore(root,{api,act,busy:()=>working,zone:()=>zone,identity:()=>actor,changed:()=>{},closeContext:()=>close});};
 window.part=name=>document.querySelector('[data-store="'+name+'"]');
 window.pick=async()=>{for(let i=0;i<200;i++){const row=part('places').querySelector('.tabulator-row[data-row-key]');if(row){row.click();return;}await new Promise(r=>setTimeout(r,20));}throw Error('The barrels in store were not drawn.');};
 window.open=async()=>{await act(store.load);await settle();await pick();};
 window.enter=()=>{const set=(name,value)=>{const field=part('form').querySelector('[name='+name+']');field.value=value;field.dispatchEvent(new Event('input',{bubbles:true}));field.dispatchEvent(new Event('change',{bubbles:true}));};
  set('contract','february');set('effectiveAt','2021-01-15T08:00:00');set('evidence','Desk decision');};
 window.preview=async()=>{part('form').requestSubmit();await settle();};
 window.press=async name=>{part(name).click();await settle();};
 build();await open();})()`;
const text=name=>`part('${name}').textContent`;

test('a price is previewed for the barrels on screen, then recorded, and an unchanged choice says so',browser,()=>withBrowserPage(html,async evaluate=>{
 await evaluate(setup);
 assert.equal(await evaluate("part('record').disabled"),true);
 for(const value of ['Measured at','Barrels measured','650','Jan 6, 2021'])assert.ok((await evaluate(text('history'))).includes(value),value);
 // Barrels without a value sort without failing.
 await evaluate("[...part('lots').querySelectorAll('.tabulator-col')].find(c=>c.textContent.includes('Value')).click()");
 await evaluate('(async()=>{enter();await preview();})()');
 assert.match(await evaluate(text('preview')),/56420 USD/);
 assert.equal(await evaluate("sent.find(c=>c.path.endsWith('/preview')).body.expectedQuantity"),'700');
 await evaluate("press('record')");
 assert.equal(await evaluate(text('message')),'Price recorded.');
 assert.deepEqual(await evaluate("(({operationId,...body})=>body)(sent.find(c=>c.path==='crude/inventory/price').body)"),await evaluate("(({operationId,...body})=>body)(sent.find(c=>c.path.endsWith('/preview')).body)"));
 await evaluate("(async()=>{await pick();answers['crude/inventory/price']=[{priceId:'price-1',revision:1,unchanged:true}];enter();await preview();await press('record');})()");
 assert.equal(await evaluate(text('message')),'This price was already chosen for the same reason, so nothing changed.');
 assert.deepEqual(await evaluate('errors'),[]);
}));
test('a recorded price stays confirmed when the barrels cannot be read again, and moved barrels keep what was entered',browser,()=>withBrowserPage(html,async evaluate=>{
 await evaluate(setup);
 await evaluate("(async()=>{enter();await preview();refuse('crude/inventory/price','crude_stock_price_moved');read.places[0].quantity='900';await press('record');})()");
 assert.match(await evaluate(text('now')),/^900 bbl/);
 assert.deepEqual(await evaluate("[part('pending').hidden,part('record').disabled,part('form').querySelector('[name=evidence]').value,part('form').querySelector('[name=contract]').value,part('form').querySelector('[name=effectiveAt]').value]"),
  [true,true,'Desk decision','february','2021-01-15T08:00']);
 assert.deepEqual(await evaluate('errors.splice(0)'),['crude_stock_price_moved']);
 await evaluate("(async()=>{refuse('crude/inventory/price/preview','crude_stock_price_conflict');read.places[0].quantity='950';await preview();})()");
 assert.match(await evaluate(text('now')),/^950 bbl/);assert.equal(await evaluate("part('form').querySelector('[name=evidence]').value"),'Desk decision');
 assert.deepEqual(await evaluate('errors.splice(0)'),['crude_stock_price_conflict']);
 await evaluate("(async()=>{await preview();refuse('crude/inventory/read',undefined);await press('record');})()");
 assert.match(await evaluate(text('message')),/^Price recorded\. .*could not be read again/);
 assert.equal(await evaluate("part('pending').hidden"),true);
}));
test('a lost answer keeps the exact request until its outcome is known',browser,()=>withBrowserPage(html,async evaluate=>{
 await evaluate(setup);
 await evaluate("(async()=>{enter();await preview();refuse('crude/inventory/price',undefined);await press('record');})()");
 assert.deepEqual(await evaluate("[part('pending').hidden,part('record').disabled,part('discard').disabled,store.leave()]"),[false,true,true,false]);
 const original=await evaluate("sent.filter(c=>c.path==='crude/inventory/price').at(-1).body");
 // A page opened afresh still holds the request; another account does not see it.
 await evaluate('(async()=>{build();await open();})()');
 assert.equal(await evaluate("part('pending').hidden"),false);
 await evaluate("actor='other';store.sync()");assert.equal(await evaluate("part('pending').hidden"),true);
 await evaluate("(async()=>{actor='risk';store.sync();await open();await press('status');})()");
 assert.equal(await evaluate("part('discard').disabled"),false);assert.match(await evaluate(text('message')),/was not recorded/);
 await evaluate("press('retry')");
 assert.deepEqual(await evaluate("sent.filter(c=>c.path==='crude/inventory/price').at(-1).body"),original);
 assert.equal(await evaluate(text('message')),'Price recorded.');assert.equal(await evaluate("part('pending').hidden"),true);
}));
test('expiry times follow the time zone, a historical view only reads, and a place without a published price says so',browser,()=>withBrowserPage(html,async evaluate=>{
 await evaluate(setup);
 assert.match(await evaluate(text('now')),/6:00.*UTC/);
 await evaluate("(async()=>{enter();await preview();zone='America/Chicago';store.refresh();})()");
 assert.match(await evaluate(text('now')),/12:00.*CST/);assert.match(await evaluate("part('form').querySelector('select').options[1].textContent"),/12:00.*CST/);
 assert.equal(await evaluate("part('record').disabled"),true);assert.equal(await evaluate(text('preview')),'');
 await evaluate("(async()=>{window.confirm=()=>true;read.places[0].options=[];await open();})()");
 assert.match(await evaluate(text('offers')),/No published price/);assert.equal(await evaluate("part('form').querySelector('[type=submit]').disabled"),true);
 await evaluate("(async()=>{close={snapshotId:'close',knowledgeMode:'historical'};store.sync();await open();})()");
 assert.equal(await evaluate("part('form').hidden"),true);assert.match(await evaluate(text('reader')),/historical view/);
}));
