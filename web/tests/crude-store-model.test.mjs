import test from 'node:test';
import assert from 'node:assert/strict';
import {choosePrice,monthLabel,previewLines,priceStatus} from '../dist/crude-store-model.js';
const price={id:'price-1',revision:1,curveName:'Synthetic crude forward',deliveryFrom:'2021-01-01',deliveryTo:'2021-02-01',expiryAt:'2021-01-20T18:00:00Z',expired:false,expiresSoon:false};
const option={definitionRevisionId:'definition',assignmentCode:'assignment',curveName:'Synthetic crude forward',contractId:'february',deliveryFrom:'2021-02-01',deliveryTo:'2021-03-01',expiryAt:'2021-02-18T18:00:00Z'};
const place={place:{book:'book',deliveryCatalog:'catalog',grade:'grade',facility:'facility',custodyPoint:'tank'},unit:'bbl',currency:'USD',price,options:[option]};
const context={snapshotId:'close',knowledgeMode:'current'};
test('a place says whether its price is missing, valid, about to expire or expired, in the chosen time zone',()=>{
 assert.equal(priceStatus(null,'UTC'),'No price chosen');
 assert.match(priceStatus(price,'UTC'),/^Until .*6:00/);assert.match(priceStatus(price,'America/Chicago'),/12:00/);
 assert.match(priceStatus({...price,expiresSoon:true},'UTC'),/^Expires soon/);
 assert.match(priceStatus({...price,expired:true,expiresSoon:true},'UTC'),/^Expired .*choose a new price$/);
 assert.match(monthLabel(option),/Synthetic crude forward · Feb 2021/);
});
test('a price choice names the price it replaces and never a default',()=>{
 const body=choosePrice(context,place,'february','2021-01-15T08:00:00Z',' Desk decision ','operation');
 assert.deepEqual(body,{context:{...context,convention:'physical_crude_fixed_volume_v1'},operationId:'operation',bookId:'book',deliveryCatalogId:'catalog',gradeCode:'grade',facilityCode:'facility',
  custodyPointCode:'tank',definitionRevisionId:'definition',assignmentCode:'assignment',contractId:'february',effectiveAt:'2021-01-15T08:00:00Z',expectedPreviousId:'price-1',evidence:'Desk decision'});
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
  [['Barrels in store','0 bbl'],['Value at the new price','—']]);
});
