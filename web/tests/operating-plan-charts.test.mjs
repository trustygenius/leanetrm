import test from 'node:test';
import assert from 'node:assert/strict';
import {operatingPlanCharts,operatingPlanIntervalRows} from '../dist/operating-plan-charts.js';
import {chartOptions} from '../dist/chart-view.js';

const q=(numerator,code='mwh',denominator='1')=>({numerator,denominator,specification:{code}});
const money=(numerator,denominator='1')=>({numerator,denominator,currency:{code:'usd'}});
const interval=(hour)=>({start:`2031-01-02T0${hour}:00:00Z`,end:`2031-01-02T0${hour+1}:00:00Z`});
const labels={instant:at=>'at '+at.slice(11,16),quantity:code=>({mwh:'MWh',fuel:'MMBtu'})[code]??code,side:name=>'Side '+name,money:value=>'$'+value,currency:'US dollar'};
const battery={kind:'battery',closingState:null,valuation:null,intervals:[
 {interval:interval(0),quantities:[{name:'grid_charge',quantity:q('10')},{name:'grid_discharge',quantity:q('0')},{name:'opening_stored_energy',quantity:q('0')},{name:'closing_stored_energy',quantity:q('9')},{name:'cumulative_grid_throughput',quantity:q('10')}]},
 {interval:interval(1),quantities:[{name:'grid_charge',quantity:q('0')},{name:'grid_discharge',quantity:q('81','mwh','10')},{name:'opening_stored_energy',quantity:q('9')},{name:'closing_stored_energy',quantity:q('0')},{name:'cumulative_grid_throughput',quantity:q('181','mwh','10')}]}]};

test('battery charts draw backend interval flows and the stored-energy path against the saved stored-energy limits',()=>{
 const [flows,state]=operatingPlanCharts(battery,{minimumStoredMwh:'0',maximumStoredMwh:'20'},labels);
 assert.equal(flows.kind,'bar');assert.equal(flows.unit,'MWh');
 assert.deepEqual(flows.series.map(s=>s.name),['Grid discharge','Grid charge']);
 assert.deepEqual(flows.series[0].points.map(p=>[p.label,p.y]),[['at 00:00','0'],['at 01:00','81/10']]);
 assert.deepEqual(flows.series[1].points.map(p=>p.direction),['negative','negative'],'charging is drawn below zero, never by negating the exact figure');
 assert.deepEqual(flows.series[1].points.map(p=>p.y),['10','0']);
 assert.equal(state.title,'Stored energy');
 assert.deepEqual(state.series[0].points.map(p=>[p.label,p.y]),[['at 00:00','0'],['at 01:00','9'],['at 02:00','0']],'the path opens at the first interval start and closes each interval at its end');
 assert.deepEqual(state.references,[{value:'0',label:'Minimum usable stored energy · 0 MWh'},{value:'20',label:'Maximum usable stored energy · 20 MWh'}]);
 for(const spec of [flows,state])chartOptions(spec);
});

test('a limit that is not saved draws no reference line and invents none',()=>{
 const [,state]=operatingPlanCharts(battery,{maximumStoredMwh:'20'},labels);
 assert.deepEqual(state.references.map(r=>r.value),['20']);
 const [,unsaved]=operatingPlanCharts(battery,undefined,labels);
 assert.deepEqual(unsaved.references,[]);
});

test('thermal charts keep output energy and fuel quantities in their own units and draw no state path',()=>{
 const thermal={kind:'thermal',valuation:null,closingState:{at:'2031-01-02T02:00:00Z',commitment:'online',elapsedMinutes:120,startsUsed:1,quantities:[]},intervals:[0,1].map(h=>({interval:interval(h),quantities:[{name:'energy_output',quantity:q('50')},{name:'guaranteed_fuel',quantity:q('400','fuel')},{name:'consumption_fuel',quantity:q('420','fuel')}]}))};
 const charts=operatingPlanCharts(thermal,{maximumOutputMw:'60'},labels);
 assert.deepEqual(charts.map(c=>[c.title,c.unit]),[['Energy output by interval','MWh'],['Fuel by interval','MMBtu']]);
 assert.deepEqual(charts[1].series.map(s=>s.name),['Guaranteed fuel','Modeled consumption fuel']);
});

test('series in one chart must share one quantity unit',()=>{
 const mixed={...battery,intervals:[{interval:interval(0),quantities:[{name:'grid_charge',quantity:q('1','kwh')},{name:'grid_discharge',quantity:q('0')},{name:'closing_stored_energy',quantity:q('1')},{name:'opening_stored_energy',quantity:q('0')}]}]};
 assert.throws(()=>operatingPlanCharts(mixed,undefined,labels),/one quantity unit/);
});

test('valuation charts show backend side contributions and each side’s gross present value by interval',()=>{
 const valued={...battery,valuation:{currency:{code:'usd'},value:money('610'),sides:[
  {id:'a',name:'discharge',coefficient:'1',contribution:money('810'),grossValue:money('810'),rows:[{interval:interval(1),presentValue:money('810')}]},
  {id:'b',name:'charge',coefficient:'-1',contribution:money('-200'),grossValue:money('200'),rows:[{interval:interval(0),presentValue:money('200')}]}]}};
 const charts=operatingPlanCharts(valued,undefined,labels),value=charts.find(c=>c.title==='Gross present value by interval'),sides=charts.find(c=>c.title==='Signed contribution by side');
 assert.equal(value.unit,'US dollar');assert.deepEqual(value.series.map(s=>s.name),['Side discharge','Side charge']);
 assert.deepEqual(value.series[1].points.map(p=>[p.label,p.y]),[['at 00:00','200'],['at 01:00',null]],'intervals run in time order and a side without a row there has a gap');
 assert.deepEqual(value.series[0].points.map(p=>p.y),[null,'810']);
 assert.equal(sides.orientation,'horizontal');assert.equal(sides.colorBySign,true);
 assert.deepEqual(sides.series[0].points.map(p=>[p.label,p.y,p.text]),[['Side discharge','810','$810'],['Side charge','-200','$-200']]);
 for(const spec of charts)chartOptions(spec);
});

test('interval rows pivot each backend quantity into its own column without arithmetic',()=>{
 const rows=operatingPlanIntervalRows(battery);
 assert.deepEqual(rows.names,['grid_charge','grid_discharge','opening_stored_energy','closing_stored_energy','cumulative_grid_throughput']);
 assert.deepEqual(rows.rows[1].values,['0','81/10','9','0','181/10']);
 assert.deepEqual(rows.rows[0].interval,interval(0));
 assert.deepEqual(rows.units,['MWh','MWh','MWh','MWh','MWh'].map(()=>'mwh'));
});
