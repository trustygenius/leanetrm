import test from 'node:test';
import assert from 'node:assert/strict';
import {chartOptions} from '../dist/chart-view.js';
import {
 csoBasketChart,
 expectedFlowChart,
 inventoryComparisonOptions,
 planComparison,
 proposalPriceChart,
 storageObjectiveBasisNames,
 storageValueChart,
 storageValueRows,
 valuationComparisonRows,
 vegaLadderChart,
} from '../dist/gas-storage-insight.js';

const view={model:'gas_storage_1f_trinomial_dp_v1',currency:'USD',unit:'MMBtu',
 totalPresentValue:'1200.50',intrinsicPresentValue:'1000.25',extrinsicValue:'200.25',capacityChargePresentValue:'-300.00',
 operatingPresentValue:'1500.50',intrinsicOperatingPresentValue:'1300.25',
 expectedDays:[
  {gasDay:'2031-01-01',opening:'50',closing:'60',injection:'10',withdrawal:'0',forwardInjectionPrice:'3',forwardWithdrawalPrice:'3',injectionVolatility:'0.4',withdrawalVolatility:'0.4'},
  {gasDay:'2031-01-02',opening:'60',closing:'45.5',injection:'0',withdrawal:'14.5',forwardInjectionPrice:'3',forwardWithdrawalPrice:'3',injectionVolatility:'0.4',withdrawalVolatility:'0.4'}],
 csoBasket:[
  {injectionMonth:'2031-01',withdrawalMonth:'2031-02',allocatedQuantity:'40',extrinsicContribution:'12.5'},
  {injectionMonth:'2031-01',withdrawalMonth:'2031-03',allocatedQuantity:'20',extrinsicContribution:'7.25'}],
 greeks:null};
const day=(gasDay,injection,withdrawal,opening,closing)=>({gasDay,injection,withdrawal,opening,closing,band:0,injectionFuel:'0',withdrawalFuel:'0',openingExact:opening,closingExact:closing});

test('the valuation summary lists every backend value of the decomposition verbatim, with no figure computed',()=>{
 assert.deepEqual(storageValueRows(view),[
  ['Total storage PV','1200.50 USD'],['Intrinsic PV','1000.25 USD'],['Extrinsic option value','200.25 USD'],
  ['Operating PV before capacity charge','1500.50 USD'],['Intrinsic operating PV','1300.25 USD'],['Capacity charge PV','-300.00 USD']]);
});

test('the intrinsic and extrinsic breakdown draws the backend parts and total as signed bars',()=>{
 const spec=storageValueChart(view);
 assert.equal(spec.kind,'bar');assert.equal(spec.orientation,'horizontal');assert.equal(spec.colorBySign,true);assert.equal(spec.unit,'USD');
 assert.deepEqual(spec.series[0].points.map(p=>[p.label,p.y]),[
  ['Intrinsic operating value','1300.25'],['Extrinsic option value','200.25'],['Capacity charge','-300.00'],['Total storage PV','1200.50']]);
 assert.doesNotThrow(()=>chartOptions(spec,{width:600}));
});

test('expected inventory overlays the plan in force inside the contract range and its ratchet bands',()=>{
 const option=inventoryComparisonOptions({title:'Expected inventory against the plan in force',unit:'MMBtu',minimum:'0',maximum:'100',
  bands:[{lower:'0',upper:'30',injection:'20',withdrawal:'5'},{lower:'30',upper:'100',injection:'10',withdrawal:'15'}],
  series:[{name:'Plan in force',style:'solid',days:[day('2031-01-01','10','0','50','60'),day('2031-01-02','0','15','60','45')]},
   {name:'Expected under the model',style:'dashed',days:view.expectedDays}]});
 assert.deepEqual(option.xAxis.data,['2031-01-01','2031-01-02']);
 assert.equal(option.yAxis.min,0);assert.equal(option.yAxis.max,100);
 assert.deepEqual(option.series.map(s=>s.name),['Plan in force','Expected under the model']);
 assert.deepEqual(option.series[0].data.map(d=>d.text),['60','45']);
 assert.deepEqual(option.series[1].data.map(d=>d.text),['60','45.5']);
 assert.equal(option.series[1].lineStyle.type,'dashed');
 const areas=option.series[0].markArea.data;
 assert.equal(areas.length,2);
 assert.deepEqual(areas.map(([from,to])=>[from.yAxis,to.yAxis]),[[0,30],[30,100]]);
 assert.match(areas[0][0].name,/Band 1.*in 20.*out 5 MMBtu\/day/);
 const lines=option.series[0].markLine.data.map(l=>[l.name,l.yAxis]);
 assert.deepEqual(lines,[['Minimum 0',0],['Capacity 100',100]]);
 assert.equal(option.tooltip.formatter([{seriesName:'Plan in force',data:option.series[0].data[1],axisValue:'2031-01-02',marker:''}]),'2031-01-02<br>Plan in force: 45 MMBtu');
});

test('a day missing from one path is a gap, never an invented value',()=>{
 const option=inventoryComparisonOptions({title:'t',unit:'MMBtu',minimum:'0',maximum:'100',bands:[{lower:'0',upper:'100',injection:'1',withdrawal:'1'}],
  series:[{name:'A',style:'solid',days:[day('2031-01-02','0','0','5','5')]},{name:'B',style:'dashed',days:[day('2031-01-01','0','0','5','5'),day('2031-01-02','0','0','5','5')]}]});
 assert.deepEqual(option.xAxis.data,['2031-01-01','2031-01-02']);
 assert.equal(option.series[0].data[0],null);
});

test('the proposal shows its stated injection cost and withdrawal value by gas day',()=>{
 const proposal={currency:'USD',objectiveBasis:'forward_net_of_commodity_charges_undiscounted_v1',
  prices:[{gasDay:'2031-01-01',injectionCost:'3.01',withdrawalValue:'2.99'},{gasDay:'2031-01-02',injectionCost:'3.11',withdrawalValue:'3.49'}]};
 const spec=proposalPriceChart(proposal,'MMBtu');
 assert.equal(spec.unit,'USD/MMBtu');
 assert.deepEqual(spec.series.map(s=>[s.name,s.points.map(p=>p.y)]),[['Injection cost',['3.01','3.11']],['Withdrawal value',['2.99','3.49']]]);
 assert.equal(storageObjectiveBasisNames.forward_net_of_commodity_charges_undiscounted_v1,'Forward prices net of commodity charges, undiscounted');
});

test('proposed and recorded plans are joined by gas day with both sets of backend columns',()=>{
 const proposal={currency:'USD',path:[day('2031-01-01','10','0','50','60'),day('2031-01-02','0','15','60','45')],
  prices:[{gasDay:'2031-01-01',injectionCost:'3.01',withdrawalValue:'2.99'},{gasDay:'2031-01-02',injectionCost:'3.11',withdrawalValue:'3.49'}]};
 const recorded=[day('2031-01-01','0','0','50','50'),day('2031-01-02','0','5','50','45')];
 const compared=planComparison(proposal,recorded,'MMBtu','USD');
 assert.deepEqual(compared.headers,['Gas day','Injection cost · USD/MMBtu','Withdrawal value · USD/MMBtu','Proposed injection · MMBtu','Proposed withdrawal · MMBtu','Proposed closing · MMBtu',
  'Recorded injection · MMBtu','Recorded withdrawal · MMBtu','Recorded closing · MMBtu']);
 assert.deepEqual(compared.rows,[['2031-01-01','3.01','2.99','10','0','60','0','0','50'],['2031-01-02','3.11','3.49','0','15','45','0','5','45']]);
 const alone=planComparison(proposal,null,'MMBtu','USD');
 assert.equal(alone.headers.length,6);assert.deepEqual(alone.rows[0],['2031-01-01','3.01','2.99','10','0','60']);
});

test('expected daily flows put withdrawal below zero by its stated direction, not by changing its sign',()=>{
 const spec=expectedFlowChart(view);
 assert.equal(spec.kind,'bar');assert.equal(spec.unit,'MMBtu/day');
 assert.deepEqual(spec.series[0].points.map(p=>p.y),['10','0']);
 assert.deepEqual(spec.series[1].points.map(p=>[p.y,p.direction]),[['0','negative'],['14.5','negative']]);
 assert.doesNotThrow(()=>chartOptions(spec));
});

test('the monthly vega ladder is charted by curve, and absent when no monthly vegas were returned',()=>{
 const greeks={currency:'USD',monthlyVegas:[
  {curve:'gas_a',month:'2031-01',underlyingCode:null,vega:'4.5'},{curve:'gas_a',month:'2031-02',underlyingCode:null,vega:'3.25'},
  {curve:'gas_b',month:'2031-01',underlyingCode:null,vega:'-1'}],parallelVegas:[],curves:[]};
 const spec=vegaLadderChart(greeks,code=>code.toUpperCase());
 assert.equal(spec.unit,'USD');assert.equal(spec.kind,'bar');
 assert.deepEqual(spec.series.map(s=>[s.name,s.points.map(p=>[p.x,p.y])]),[['GAS_A',[['2031-01','4.5'],['2031-02','3.25']]],['GAS_B',[['2031-01','-1']]]]);
 assert.doesNotThrow(()=>chartOptions(spec));
 assert.equal(vegaLadderChart({...greeks,monthlyVegas:[]},String),null);
});

test('the calendar spread basket charts each leg by its months and backend extrinsic contribution',()=>{
 const spec=csoBasketChart(view);
 assert.equal(spec.orientation,'horizontal');assert.equal(spec.unit,'USD');
 assert.deepEqual(spec.series[0].points.map(p=>[p.label,p.y]),[['2031-01 → 2031-02','12.5'],['2031-01 → 2031-03','7.25']]);
 assert.equal(new Set(spec.series[0].points.map(p=>p.x)).size,2);
 assert.doesNotThrow(()=>chartOptions(spec,{width:500}));
});

test('a new evaluation is compared value by value with the one shown before it',()=>{
 const later={...view,model:'gas_storage_rolling_intrinsic_cso_v1',totalPresentValue:'1250.00',extrinsicValue:'249.75'};
 const compared=valuationComparisonRows(view,later);
 assert.deepEqual(compared[0],['Total storage PV','1200.50','1250.00']);
 assert.deepEqual(compared[2],['Extrinsic option value','200.25','249.75']);
 assert.equal(compared.length,6);
});
