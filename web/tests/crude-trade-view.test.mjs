import test from 'node:test';
import assert from 'node:assert/strict';
import {readCrudeView} from '../dist/crude-trade-view.js';
import {prepareAmountDisplay} from '../dist/amount-display.js';
const h={tradeId:'synthetic-trade',bindingId:'synthetic-instrument',revision:'1',tradeReference:'Crude trade',instrumentReference:'Crude instrument',book:'Energy',executedAt:'2030-01-01T12:00:00Z',trader:'Trader',booking:{tradeDate:'2030-01-01'}};
const request={assignmentCode:'grade_delivery',direction:'receive',considerationDirection:'pay',quantity:'1000',fixedPrice:'70',handlingFee:'0.1',handlingFeeDirection:'receive',paymentAt:'2030-03-01T12:00:00Z',handlingFeePaymentAt:'2030-03-04T00:00:00Z',deliveryFrom:'2030-02-04T12:00:00Z',deliveryTo:'2030-02-05T12:00:00Z',profile:'physical_crude_standard_volume_v1',tolerance:'0'};
const detail={profileName:'Fixed standard volume at 60°F · zero tolerance · undiscounted',head:{revision:1,instrument_id:h.bindingId,request},physical:{commodity_name:'Crude',grade_name:'Grade A',facility_name:'Terminal A',custody_point_name:'Custody A',unit:'bbl',currency:'USD',multiplier:'1',standard_temperature:'60',temperature_scale:'fahrenheit',curve_name:'Crude curve'},
 sideGroups:[{instrumentId:'retained-definition',bindingId:h.bindingId,label:'Retained crude composition',sides:[{slot:0,sideId:'retained-crude-side',label:'Delivery',roleLabel:'Physical obligation',directionLabel:'Company receives',overviewSections:[{label:'Terms',values:[{label:'Quantity',value:'1000 bbl'}]}]}]}]};
test('common crude details read exact retained selection, preserve independent directions, and require no PV',async()=>{
 let sent;
 const read=await readCrudeView(async(path,body)=>{sent={path,body};return detail;},{contextId:'retained',knowledgeMode:'retained'},h);
 assert.equal(sent.path,'trading/crude');assert.equal(sent.body.context.contextId,'retained');assert.equal(sent.body.context.convention,'trading_workspace_v1');assert.equal(sent.body.bindingId,h.bindingId);
 assert.equal(read.amend.allowed,false);const view=read.view('UTC');const rows=view.terms.flatMap(t=>t.rows);
 assert.ok(rows.some(([label,value])=>label==='Physical direction'&&value==='Receive'));
 assert.ok(rows.some(([label,value])=>label==='Consideration direction'&&value==='Pay'));
 assert.ok(rows.some(([label,value])=>label==='Handling fee direction'&&value==='Receive'));
 assert.ok(rows.some(([label,value])=>label==='Contract volume'&&value==='1000 bbl'));
 assert.ok(rows.some(([label,value])=>label==='Price unit'&&value==='USD / bbl'));
 assert.deepEqual(view.terms.map(s=>s.title),['Physical crude trade','Crude','Fixed price','Handling fee']);assert.equal(view.actions,undefined);
});
test('a started trade shows where its barrels are and what each part is worth',async()=>{
 const held={accepted:'9990',released:'0',undelivered:'10',parts:[
  {part:'undelivered',quantity:'10',presentValue:null,unavailableReason:'crude_delivery_unresolved'},
  {part:'accepted_cash',quantity:'9990',presentValue:'-789210',unavailableReason:null},
  {part:'in_store',quantity:'9990',presentValue:'805194',unavailableReason:null}]};
 const read=await readCrudeView(async()=>detail,{},{...h,held,currency:'USD',unit:'bbl'});
 const section=read.view('UTC').terms.find(s=>s.title==='Delivery progress and value');
 assert.deepEqual(section.rows.slice(0,3),[['Accepted','9990 bbl'],['Released','0 bbl'],['Still to be delivered','10 bbl']]);
 assert.deepEqual(section.rows.slice(4),[['Unpaid cash on accepted barrels','-789210 USD'],['Barrels in store','805194 USD']]);
 assert.equal(section.rows[3][0],'Barrels still to be delivered');assert.match(section.rows[3][1],/window/);
 assert.equal((await readCrudeView(async()=>detail,{},h)).view('UTC').terms.some(s=>s.title==='Delivery progress and value'),false);
});
test('the value of a part that is no short decimal is shown as the backend writes it for the deal',async()=>{
 const amountFormat={money:2,price:4,quantity:3,factor:6},held={accepted:'1000',released:'0',undelivered:'0',parts:[{part:'accepted_cash',quantity:'1000',presentValue:'-363200/31',unavailableReason:null}]};
 const row={...h,held,currency:'USD',unit:'bbl',amountFormat};
 await prepareAmountDisplay({holdings:[row]},async rows=>rows.map(r=>`${r.value} to ${r.decimalPlaces}`));
 const section=(await readCrudeView(async()=>detail,{},row)).view('UTC').terms.find(s=>s.title==='Delivery progress and value');
 assert.deepEqual(section.rows.at(-1),['Unpaid cash on accepted barrels','-363200/31 to 2 USD']);
});
test('common crude details reject another retained instrument or revision',async()=>{
 for(const head of [{...detail.head,revision:2},{...detail.head,instrument_id:'other'}])await assert.rejects(readCrudeView(async()=>({...detail,head}),{},h),/changed/);
});
test('retained crude details preserve exact intraday and fractional exclusive delivery boundaries',async()=>{
 const exact={...request,deliveryFrom:'2030-02-04T12:00:01.1234567Z',deliveryTo:'2030-02-04T12:00:02.7654321Z'};
 const read=await readCrudeView(async()=>({...detail,head:{...detail.head,request:exact}}),{},h);
 const delivery=read.view('America/Chicago').terms.flatMap(t=>t.rows).find(([name])=>name==='Delivery')[1];
 assert.ok(delivery.includes('06:00:01.1234567 UTC-06:00'));assert.ok(delivery.includes('06:00:02.7654321 UTC-06:00'));assert.ok(delivery.includes('exclusive'));
});
test('a crude price unit names its quote multiplier only when it is not one',async()=>{
 const read=await readCrudeView(async()=>({...detail,physical:{...detail.physical,multiplier:'100'}}),{},h);
 assert.ok(read.view('UTC').terms.flatMap(t=>t.rows).some(([label,value])=>label==='Price unit'&&value==='100 USD / bbl'));
});
test('booked crude details name the profile and temperature and show no assignment code',async()=>{
 const rows=(await readCrudeView(async()=>detail,{},h)).view('UTC').terms.flatMap(t=>t.rows);
 assert.ok(!rows.some(([label])=>label==='Assignment'));
 assert.ok(rows.some(([label,value])=>label==='Profile'&&value==='Fixed standard volume at 60°F · zero tolerance · undiscounted'));
 assert.ok(rows.some(([label,value])=>label==='Standard temperature'&&value==='60 °F'));
});
