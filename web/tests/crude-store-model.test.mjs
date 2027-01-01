import test from 'node:test';
import assert from 'node:assert/strict';
import {choosePrice,monthLabel,offerNote,placeLine,previewLines,priceStatus} from '../dist/crude-store-model.js';
import {prepareAmountDisplay,shownAmounts} from '../dist/amount-display.js';
const price={id:'price-1',revision:1,curveName:'Synthetic crude forward',deliveryFrom:'2021-01-01',deliveryTo:'2021-02-01',expiryAt:'2021-01-20T18:00:00Z',expired:false,expiresSoon:false};
const option={definitionRevisionId:'definition',assignmentCode:'assignment',curveName:'Synthetic crude forward',contractId:'february',deliveryFrom:'2021-02-01',deliveryTo:'2021-03-01',expiryAt:'2021-02-18T18:00:00Z'};
const place={place:{book:'book',deliveryCatalog:'catalog',grade:'grade',facility:'facility',custodyPoint:'tank'},quantity:'7000',unit:'bbl',currency:'USD',price,options:[option]};
const context={snapshotId:'close',knowledgeMode:'current'};
const status=(price,zone='UTC',quantity='700')=>priceStatus({price,quantity},zone);
test('a place says whether its price is missing, valid, about to expire or expired, in the chosen time zone',()=>{
 assert.equal(status(null),'No price chosen');assert.equal(status(null,'UTC','0'),'No barrels in store');
 assert.match(status(price),/^Until .*6:00.*UTC$/);assert.match(status(price,'America/Chicago'),/12:00.*CST$/);
 assert.match(status({...price,expiresSoon:true}),/^Expires soon/);
 assert.match(status({...price,expired:true,expiresSoon:true}),/^Expired .*choose a new price$/);
 assert.match(status({...price,expired:true},'UTC','0'),/^Expired [^·]*$/);
 assert.match(monthLabel(option),/Synthetic crude forward · Feb 2021/);
});
test('a price choice names the price it replaces and the barrels it was reviewed for, and never a default',()=>{
 const body=choosePrice(context,place,'february','2021-01-15T08:00:00Z',' Desk decision ','operation');
 assert.deepEqual(body,{context:{...context,convention:'physical_crude_fixed_volume_v1'},operationId:'operation',bookId:'book',deliveryCatalogId:'catalog',gradeCode:'grade',facilityCode:'facility',
  custodyPointCode:'tank',definitionRevisionId:'definition',assignmentCode:'assignment',contractId:'february',effectiveAt:'2021-01-15T08:00:00Z',expectedPreviousId:'price-1',expectedQuantity:'7000',evidence:'Desk decision'});
 assert.equal(choosePrice(context,{...place,price:null},'february','2021-01-15T08:00:00Z','Reason').expectedPreviousId,null);
 assert.throws(()=>choosePrice(context,place,'','2021-01-15T08:00:00Z','Reason'),/published price/);
 assert.throws(()=>choosePrice(context,place,'february','2021-01-15T08:00:00Z',' '),/reason/);
});
test('the preview separates the new value from the change that the new price alone causes',()=>{
 assert.deepEqual(previewLines({quantity:'7000',previousPriceId:'price-1',previousValue:'560000',previousReason:null,value:'564200',unavailableReason:null,priceBasisChange:'4200'},place),
  [['Barrels in store','7000 bbl'],['Value at the current price','560000 USD'],['Value at the new price','564200 USD'],['Change from the new price alone','4200 USD']]);
 const expired=previewLines({quantity:'7000',previousPriceId:'price-1',previousValue:null,previousReason:'crude_stock_price_expired',value:'564200',unavailableReason:null,priceBasisChange:null},place);
 assert.match(expired[1][1],/expired/);assert.match(expired[3][1],/Not available/);
 assert.deepEqual(previewLines({quantity:'0',previousPriceId:null,previousValue:null,previousReason:null,value:null,unavailableReason:null,priceBasisChange:null},place),
  [['Barrels in store','None. The price will value the next barrels received here.']]);
});
test('a place reads as one line that gives each reason once',()=>{
 const at={price,quantity:'700',unit:'bbl',currency:'USD',value:'56000',unavailableReason:null};
 assert.match(placeLine(at,'UTC'),/^700 bbl · 56000 USD · Synthetic crude forward · Jan 2021 · Until /);
 assert.equal(placeLine({...at,price:null,value:null,unavailableReason:'crude_stock_price_missing'},'UTC'),'700 bbl · No price chosen');
 assert.match(placeLine({...at,price:{...price,expired:true},value:null,unavailableReason:'crude_stock_price_expired'},'UTC'),/^700 bbl · Synthetic crude forward · Jan 2021 · Expired .* · choose a new price$/);
 assert.match(placeLine({...at,value:null,unavailableReason:'crude_stock_price_unmarked'},'UTC'),/This close has no mark/);
 assert.equal(placeLine({...at,price:null,quantity:'0',value:null},'UTC'),'0 bbl · No barrels in store');
});
test('a place without a published price to choose says so',()=>{
 assert.equal(offerNote(place),'');
 assert.match(offerNote({...place,options:[]}),/No published price .* this grade and tank/);
});
test('an exact value that is no short decimal is shown as the backend writes it, and barrels stay exact',async()=>{
 const read={places:[{quantity:'400000.123456',value:'-363200/31',price:{priceBasisChange:'10/3'},history:[{priceBasisChange:'10/3'}]}],lots:[{quantity:'7000',value:null}]};
 const preview={quantity:'7000',previousPriceId:'price-1',previousValue:'-363200/31',previousReason:null,value:'-363100/31',unavailableReason:null,priceBasisChange:'100/31'};
 const sent=[],format=async rows=>{sent.push(...rows.map(r=>r.value));return rows.map(r=>`shown ${r.value}`);};
 await prepareAmountDisplay(shownAmounts('crude/inventory/read',read),format);await prepareAmountDisplay(shownAmounts('crude/inventory/price/preview',preview),format);
 assert.deepEqual(sent.sort(),['-363100/31','-363200/31','10/3','100/31']);
 assert.deepEqual(previewLines(preview,place).slice(1),[['Value at the current price','shown -363200/31 USD'],['Value at the new price','shown -363100/31 USD'],['Change from the new price alone','shown 100/31 USD']]);
});
