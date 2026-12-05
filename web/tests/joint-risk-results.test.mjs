import test from 'node:test';
import assert from 'node:assert/strict';
import {reportPresentation} from '../dist/risk-results.js';

const identity={tradeId:'t1',bindingId:'b1',bookId:'A',book:'Book A',tradeReference:'TR-1',instrumentReference:'I-1',instrumentType:'future',measure:'pv',measureLabel:'Present value'};
const currencyReference={code:'usd',revision:'r1'};
const values={base:'100',value:'302/3',pnl:'2/3',loss:'-2/3',currency:'USD',currencyReference,display:{base:'100',value:'100.666666666667',pnl:'0.666666666667',loss:'-0.666666666667'}};
const sample={id:'up',label:'Joint upward stress',shifts:[],totals:[{...identity,values}],positions:[{...identity,values}]};
const joint={kind:'scenarios',request:{convention:'portfolio_joint_risk_v1',scenarios:{id:'named',version:'1',convention:'independent_joint_absolute_curve_scenarios_v1',scenarios:[{id:'up',label:'Joint upward stress',shifts:[{}]}]},derivatives:null},
 baseTotals:[{...identity,value:'100',display:'100',currency:'USD',currencyReference}],axes:[],samples:[sample],derivatives:[],partitions:[{definitions:{revisionId:'m1'},applicableAxes:[],work:{scenarioCount:2},samples:[{id:'up',unchanged:false,scenario:{id:'child'}}]}]};
const report=(extra={})=>({detail:'Holdings',context:{contextId:'c1'},snapshotId:'s1',scenario:{id:'base',depth:0,isBase:true},excludedPositions:[],projectionPolicies:[],inputs:{positions:[identity],markets:[{definitions:{revisionId:'m1'}}]},joint:structuredClone(joint),...extra});
const run=(...reports)=>({key:1,queued:false,running:false,retained:false,setupText:'Named stresses',context:{contextId:'c1'},scope:{bookIds:['A'],portfolioIds:[]},parts:reports.map(report=>({report,unknown:false,unlisted:false}))});

test('joint graphics preserve backend exact loss and display strings without aggregating scenarios',()=>{
 const view=reportPresentation(run(report()),'delta');
 assert.equal(view.joint.kind,'scenarios');assert.equal(view.state,'complete');assert.equal(view.charts.length,1);
 assert.equal(view.charts[0].spec.unit,'USD');
 assert.equal(view.charts[0].spec.series[0].points[0].y,'-2/3');
 assert.equal(view.charts[0].spec.series[0].points[0].text,'-0.666666666667');
});
test('joint reports cannot be combined as sensitivity parts or lose an expected sample/binding',()=>{
 assert.throws(()=>reportPresentation(run(report(),report({joint:undefined})),'delta'),/joint|one complete/i);
 const missing=report();missing.joint.samples=[];
 assert.throws(()=>reportPresentation(run(missing),'delta'),/sample|scenario|coverage/i);
 const position=report();position.joint.samples[0].positions=[];
 assert.throws(()=>reportPresentation(run(position),'delta'),/binding|position|coverage/i);
});
test('a derivative chart displays backend step agreement and keeps native derivative units',()=>{
 const r=report();r.joint.kind='derivatives';r.joint.request.scenarios=null;r.joint.request.derivatives={convention:'exact_central_half_nominal_double_v1',axes:[{id:'a'}],mixed:[]};r.joint.samples=[];
 r.joint.partitions=[{definitions:{revisionId:'m1'},applicableAxes:['a'],work:{scenarioCount:7},samples:Array.from({length:6},(_,i)=>({id:'stencil/'+i,unchanged:false,scenario:{id:'child/'+i}}))}];
 r.joint.axes=[{id:'a',factor:{label:'Synthetic factor',unit:'USD / unit'}}];
 const estimate={half:'1',nominal:'2',double:'3',stable:false,currency:'USD',currencyReference,unit:'USD / (USD / unit)',tolerance:{absolute:'0',relative:'0'},display:{half:'1',nominal:'2',double:'3'}};
 r.joint.derivatives=['central_first_difference_v1','central_diagonal_second_difference_v1'].map(formula=>({id:'a',formula,axes:['a'],factorUnits:[],totals:[{...identity,values:estimate}],positions:[{...identity,values:estimate}]}));
 const p=reportPresentation(run(r),'delta');assert.equal(p.joint.derivatives[0].totals[0].values.stable,false);
 assert.equal(p.charts[0].spec.series[0].points[0].y,'2');assert.equal(p.charts[0].spec.unit,estimate.unit);
});

test('joint reports refuse incomplete or duplicate retained partition sample receipts',()=>{
 const missing=report();missing.joint.partitions[0].work.scenarioCount=3;
 assert.throws(()=>reportPresentation(run(missing),'delta'),/coverage|scenario/i);
 const duplicate=report();duplicate.joint.partitions[0].samples.push(structuredClone(duplicate.joint.partitions[0].samples[0]));duplicate.joint.partitions[0].work.scenarioCount=3;
 assert.throws(()=>reportPresentation(run(duplicate),'delta'),/coverage|scenario/i);
 const old=report({factors:[]});assert.throws(()=>reportPresentation(run(old),'delta'),/coverage|scenario/i);
});

test('joint derivatives with price and volatility axes chart Delta, Vega, Volga, Vanna and Cross-volga without price factor assumptions',async()=>{
 const {jointAxisLabel,jointMetricLabels,jointCharts}=await import('../dist/joint-risk.js');
 const r=report();
 r.joint.kind='derivatives';
 r.joint.request.scenarios=null;
 r.joint.request.derivatives={
  convention:'exact_central_half_nominal_double_v1',
  axes:[
   {id:'px',bump:{factor:{coordinate:'market_quote',target:{}},size:'0.1',convention:'c'},deltaTolerance:{absolute:'0',relative:'0'},gammaTolerance:{absolute:'0',relative:'0'}},
   {id:'v1',volatilityBump:{target:{definitionRevisionId:'d1',kind:'curve_vol',curve:'local_power',bucketMonth:'2026-02'},basis:'absolute',size:'0.01',convention:'vol_surface_parallel_absolute_v1'},deltaTolerance:{absolute:'0',relative:'0'},gammaTolerance:{absolute:'0',relative:'0'}},
   {id:'v2',volatilityBump:{target:{definitionRevisionId:'d1',kind:'curve_vol',curve:'local_gas',bucketMonth:'2026-02'},basis:'absolute',size:'0.01',convention:'vol_surface_parallel_absolute_v1'},deltaTolerance:{absolute:'0',relative:'0'},gammaTolerance:{absolute:'0',relative:'0'}},
  ],
  mixed:[
   {id:'vanna',firstAxis:'px',secondAxis:'v1',tolerance:{absolute:'0',relative:'0'}},
   {id:'xvolga',firstAxis:'v1',secondAxis:'v2',tolerance:{absolute:'0',relative:'0'}},
  ],
 };
 r.joint.samples=[];
 r.joint.axes=[
  {id:'px',kind:'price',factor:{label:'Local Power Feb 2026',unit:'USD/MWh'},bump:'0.1'},
  {id:'v1',kind:'volatility',volatilityFactor:{id:'cv:pwr:2026-02',kind:'curve_vol',label:'Local Power (local_power) — Feb 2026',basis:'absolute',bumpConvention:'vol_surface_parallel_absolute_v1'},bump:'0.01'},
  {id:'v2',kind:'volatility',volatilityFactor:{id:'cv:gas:2026-02',kind:'curve_vol',label:'Local Gas (local_gas) — Feb 2026',basis:'absolute',bumpConvention:'vol_surface_parallel_absolute_v1'},bump:'0.01'},
 ];
 r.joint.partitions=[{definitions:{revisionId:'m1'},applicableAxes:['px','v1','v2'],work:{scenarioCount:2},samples:[{id:'stencil/0',unchanged:false,scenario:{id:'child/0'}}]}];
 const est=(val,unit)=>({half:val,nominal:val,double:val,stable:true,currency:'USD',currencyReference,unit,tolerance:{absolute:'0',relative:'0'},display:{half:val,nominal:val,double:val}});
 r.joint.derivatives=[
  {id:'px',formula:'central_first_difference_v1',measure:'delta',measureLabel:'Delta',axes:['px'],factorUnits:[{unit:'USD/MWh'}],totals:[{...identity,values:est('10','USD / (USD/MWh)')}],positions:[{...identity,values:est('10','USD / (USD/MWh)')}]},
  {id:'px',formula:'central_diagonal_second_difference_v1',measure:'gamma',measureLabel:'Gamma',axes:['px'],factorUnits:[{unit:'USD/MWh'}],totals:[{...identity,values:est('2','USD / ((USD/MWh) × (USD/MWh))')}],positions:[{...identity,values:est('2','USD / ((USD/MWh) × (USD/MWh))')}]},
  {id:'v1',formula:'central_first_difference_v1',measure:'vega',measureLabel:'Vega',axes:['v1'],factorUnits:[{unit:'annualized vol',dimension:'annualized_decimal_volatility'}],totals:[{...identity,values:est('400','USD / (annualized vol)')}],positions:[{...identity,values:est('400','USD / (annualized vol)')}]},
  {id:'v1',formula:'central_diagonal_second_difference_v1',measure:'volga',measureLabel:'Volga',axes:['v1'],factorUnits:[{unit:'annualized vol',dimension:'annualized_decimal_volatility'}],totals:[{...identity,values:est('50','USD / ((annualized vol) × (annualized vol))')}],positions:[{...identity,values:est('50','USD / ((annualized vol) × (annualized vol))')}]},
  {id:'v2',formula:'central_first_difference_v1',measure:'vega',measureLabel:'Vega',axes:['v2'],factorUnits:[{unit:'annualized vol',dimension:'annualized_decimal_volatility'}],totals:[{...identity,values:est('-150','USD / (annualized vol)')}],positions:[{...identity,values:est('-150','USD / (annualized vol)')}]},
  {id:'v2',formula:'central_diagonal_second_difference_v1',measure:'volga',measureLabel:'Volga',axes:['v2'],factorUnits:[{unit:'annualized vol',dimension:'annualized_decimal_volatility'}],totals:[{...identity,values:est('20','USD / ((annualized vol) × (annualized vol))')}],positions:[{...identity,values:est('20','USD / ((annualized vol) × (annualized vol))')}]},
  {id:'vanna',formula:'central_mixed_second_difference_v1',measure:'vanna',measureLabel:'Vanna',axes:['px','v1'],factorUnits:[{unit:'USD/MWh'},{unit:'annualized vol',dimension:'annualized_decimal_volatility'}],totals:[{...identity,values:est('12.5','USD / ((USD/MWh) × (annualized vol))')}],positions:[{...identity,values:est('12.5','USD / ((USD/MWh) × (annualized vol))')}]},
  {id:'xvolga',formula:'central_mixed_second_difference_v1',measure:'cross_volga',measureLabel:'Cross-volga',axes:['v1','v2'],factorUnits:[{unit:'annualized vol',dimension:'annualized_decimal_volatility'},{unit:'annualized vol',dimension:'annualized_decimal_volatility'}],totals:[{...identity,values:est('-8','USD / ((annualized vol) × (annualized vol))')}],positions:[{...identity,values:est('-8','USD / ((annualized vol) × (annualized vol))')}]},
 ];
 const p=reportPresentation(run(r),'delta');
 assert.equal(jointAxisLabel(p.joint.axes[1],'fallback'),'Local Power (local_power) — Feb 2026');
 const labels=jointMetricLabels(p.joint);
 assert.equal(labels.delta,'First-order (Delta & Vega)');
 assert.equal(labels.gamma,'Second-order (Gamma & Volga)');
 assert.equal(labels.mixedGamma,'Cross-sensitivities');
 const mixed=jointCharts(p.joint,'mixedGamma');
 assert.equal(mixed.length,2,'Vanna and Cross-volga keep separate native sensitivity units');
 assert.equal(mixed[0].spec.series[0].points[0].label,'Local Power Feb 2026 × Local Power (local_power) — Feb 2026');
 assert.equal(mixed[1].spec.series[0].points[1].label,'Local Power (local_power) — Feb 2026 × Local Gas (local_gas) — Feb 2026');
});

test('joint named scenarios accept surfaceVolatility shifts alongside curve shifts',()=>{
 const r=report();
 const sv=[{target:{definitionRevisionId:'d1',kind:'curve_vol',curve:'local_power',bucketMonth:'2026-02'},size:'0.05',convention:'absolute_annualized_volatility_parent_additive_v1',label:'Local Power (local_power) — Feb 2026',scopeLabel:'Curve volatility bucket',unitLabel:'Annualized volatility'}];
 r.joint.request.scenarios.scenarios[0].surfaceVolatility=sv;
 r.joint.samples[0].surfaceVolatility=sv;
 const p=reportPresentation(run(r),'loss');
 assert.equal(p.state,'complete');
 assert.deepEqual(p.joint.samples[0].surfaceVolatility,sv);
 assert.equal(p.joint.samples[0].surfaceVolatility[0].label,'Local Power (local_power) — Feb 2026');
 assert.equal(p.joint.samples[0].surfaceVolatility[0].unitLabel,'Annualized volatility');
});

test('joint report title stays Selected Greeks and cross-gamma for price-only derivatives and switches to cross-sensitivities when volatility axes are present',async()=>{
 const {jointReportTitle}=await import('../dist/joint-risk.js');
 assert.equal(jointReportTitle(report().joint),'Joint scenario report');
 const priceOnly=structuredClone(joint);
 priceOnly.kind='derivatives';
 priceOnly.axes=[{id:'a',kind:'price',factor:{label:'Synthetic factor',unit:'USD / unit'},bump:'0.05'}];
 assert.equal(jointReportTitle(priceOnly),'Selected Greeks and cross-gamma');
 const withVol=structuredClone(priceOnly);
 withVol.axes.push({id:'v1',kind:'volatility',volatilityFactor:{id:'cv:pwr:2026-02',kind:'curve_vol',label:'Local Power — Feb 2026',basis:'absolute',bumpConvention:'vol_surface_parallel_absolute_v1'},bump:'0.01'});
 assert.equal(jointReportTitle(withVol),'Selected Greeks and cross-sensitivities');
});
