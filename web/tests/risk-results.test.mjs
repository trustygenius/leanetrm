import test from 'node:test';
import assert from 'node:assert/strict';
import {reportPresentation,recentCompletedRuns,riskAddress,riskReportAddress,movedTotals,optionValuation,opensAsCurrent} from '../dist/risk-results.js';

const amounts={base:'100',up:'102',down:'98',upPnl:'2',downPnl:'-2',delta:'20/3',gamma:'0'};
const values=(o={})=>({...amounts,display:{...amounts,delta:'6.666666666667'},currency:'USD',currencyReference:{revision:'r1',code:'usd'},deltaUnit:'USD / gas',gammaUnit:'USD / gas²',...o});
const total=(book='A',v=values(),measure='pv')=>({bookId:book,book,measure,measureLabel:measure,values:v});
const factor=(id,totals)=>({factor:{id,label:id,coordinate:'market_quote',kind:'contract',unit:'gas',curves:['gas'],deliveryFrom:'2027-01-01',deliveryTo:'2027-02-01'},bump:'.3',totals,positions:[]});
const report=(factors,o={})=>({context:{contextId:'c1'},snapshotId:'s1',scenario:{id:'base',depth:0,isBase:true},excludedPositions:[],projectionPolicies:[],factors,...o});
const run=reports=>({key:1,queued:false,running:false,retained:false,setupText:'Synthetic scenario',context:{contextId:'c1'},scope:{bookIds:[],portfolioIds:[]},parts:reports.map(report=>({report,unknown:false,unlisted:false}))});

test('report graphics retain exact delta, gamma and P&L with separate units, measures and currencies',()=>{
 const r=run([report([factor('jan',[total(),total('A',values({currency:'EUR',currencyReference:{code:'eur'},deltaUnit:'EUR / gas'})),total('A',values(),'execution_pnl')]),factor('feb',[total('B')])])]);
 const p=reportPresentation(r,'delta');
 assert.equal(p.state,'complete');assert.equal(p.factors.length,2);
 assert.equal(p.charts.length,3,'incompatible measures and currencies have separate axes');
 assert.equal(p.charts[0].spec.series[0].points[0].y,'20/3');
 assert.equal(p.charts[0].spec.series[0].points[0].text,'6.666666666667');
 assert.equal(p.charts[0].spec.unit,'USD / gas');
 assert.equal(reportPresentation(r,'gamma').charts[0].spec.series[0].points[0].y,'0');
 assert.equal(reportPresentation(r,'upPnl').charts[0].spec.unit,'USD');
 assert.equal(reportPresentation(r,'downPnl').charts[0].spec.series[0].points[0].y,'-2');
 assert.equal(p.charts[0].spec.series[0].points[1].y,null,'a missing book total is not zero');
 assert.equal(p.charts[0].spec.series[1].points[1].y,'20/3');
});

test('missing parts and excluded positions remain incomplete coverage beside the results',()=>{
 const excluded=[{tradeId:'t1',bindingId:'b1',bookId:'A',tradeReference:'SYN-1',instrumentType:'future',reason:'source_expired'}];
 const r=run([report([factor('jan',[total()])],{excludedPositions:excluded})]);
 r.parts.push({unlisted:true,unknown:false});
 const p=reportPresentation(r,'delta');
 assert.equal(p.state,'incomplete');assert.deepEqual(p.excluded,excluded);assert.match(p.gaps[0].text,/missing/);
 const failed=reportPresentation({...r,parts:[{failure:'synthetic failure',unknown:false,unlisted:false}]},'delta');
 assert.equal(failed.state,'unavailable');assert.equal(failed.charts.length,0);
 const running=reportPresentation({...r,running:true},'delta');
 assert.equal(running.state,'running');assert.equal(running.charts.length,0);
});

test('reports without exclusion evidence or with conflicting context, snapshot, scenarios or factors refuse display',()=>{
 assert.throws(()=>reportPresentation(run([report([],{excludedPositions:undefined})]),'delta'),/positions.*leaves out|exclusion/i);
 for(const changed of [{context:{contextId:'other'}},{snapshotId:'other'},{scenario:{id:'other',depth:0,isBase:true}}])
  assert.throws(()=>reportPresentation(run([report([factor('jan',[total()])]),report([factor('feb',[total()])],changed)]),'delta'),/context|close|scenario/i);
 assert.throws(()=>reportPresentation(run([report([factor('jan',[total()]),factor('jan',[total()])])]),'delta'),/factor.*twice|factor.*more than once/i);
});

const job=(id,o={})=>({id,state:'completed',asOf:'2026-11-02T00:00:00Z',finishedAt:'2026-11-02T01:00:00Z',context:{contextId:'c1'},scope:{bookIds:['A','B'],portfolioIds:[]},run:null,...o});
test('a trade subset never matches a whole-book report or a different selected subset',()=>{
 const whole=job('whole'),subset=job('subset',{scope:{bookIds:['A','B'],portfolioIds:[],tradeIds:['t2','t1']}});
 assert.deepEqual(recentCompletedRuns([whole,subset],{bookIds:['A','B'],portfolioIds:[],tradeIds:['t1','t2']},whole.asOf).map(j=>j.id),['subset']);
 assert.deepEqual(recentCompletedRuns([whole,subset],{bookIds:['A','B'],portfolioIds:[],tradeIds:null},whole.asOf).map(j=>j.id),['whole']);
 assert.deepEqual(recentCompletedRuns([whole,subset],{bookIds:['A','B'],portfolioIds:[],tradeIds:['t3']},whole.asOf),[]);
});
test('report parts must match the run’s exact selected trades',()=>{
 const r=run([report([factor('jan',[total()])],{tradeIds:['t1']})]);r.scope.tradeIds=['t2'];
 assert.throws(()=>reportPresentation(r,'delta'),/trade.*scope|selected trades/i);
 r.scope.tradeIds=['t1'];assert.equal(reportPresentation(r,'delta').state,'complete');
 r.parts.push({report:report([factor('feb',[total()])],{tradeIds:['t2']}),unknown:false,unlisted:false});
 assert.throws(()=>reportPresentation(r,'delta'),/trade.*scope|selected trades/i);
});
test('automatic report selection matches the explicit scope and close and requires all unique completed parts',()=>{
 const jobs=[job('wrong-scope',{scope:{bookIds:['A'],portfolioIds:[]}}),job('wrong-close',{asOf:'2026-11-01T00:00:00Z'}),job('running',{state:'running'}),job('missing',{run:{id:'missing',part:1,parts:2}}),
  job('part1',{run:{id:'complete',part:1,parts:2},finishedAt:'2026-11-02T02:00:00Z'}),job('part2',{run:{id:'complete',part:2,parts:2},scope:{bookIds:['B','A'],portfolioIds:[]}}),job('older')];
 const found=recentCompletedRuns(jobs,{bookIds:['A','B'],portfolioIds:[]},'2026-11-02T00:00:00Z');
 assert.deepEqual(found.map(j=>j.id),['part1','older']);
 assert.deepEqual(recentCompletedRuns([jobs[4],jobs[4]],{bookIds:['A','B'],portfolioIds:[]},jobs[4].asOf),[],'a duplicated part cannot complete a run');
 assert.deepEqual(recentCompletedRuns([jobs[4],{...jobs[5],context:{contextId:'different'}}],{bookIds:['A','B'],portfolioIds:[]},jobs[4].asOf),[]);
});

test('report links accept only exact retained job identities',()=>{
 const id='12345678-1234-4234-8234-123456789012';
 assert.equal(riskAddress('#risk/job/'+id),id);
 for(const value of ['#reference/x','#risk/job/../../x','#risk/job/'+id+'/extra','#risk/job/not-a-job'])assert.equal(riskAddress(value),undefined);
 assert.equal(riskReportAddress(id,{hosted:false,example:'baseline'}),'/#risk/job/'+id);
 assert.equal(riskReportAddress(id,{hosted:false,example:'exchange'}),'/?example=exchange#risk/job/'+id);
 assert.equal(riskReportAddress(id,{hosted:true,example:'exchange'}),'/app?example=exchange#risk/job/'+id);
 assert.equal(riskReportAddress(id,{hosted:true,example:'baseline'}),'/app#risk/job/'+id);
});

test('display windows bound graphics without changing report coverage or treating unrecorded scope as complete',()=>{
 const r=run([report(Array.from({length:130},(_,i)=>factor('f'+i,[total()])))])
 const p=reportPresentation(r,'delta',{offset:64,limit:64});
 assert.equal(p.factors.length,130);assert.equal(p.charts[0].spec.series[0].points.length,64);assert.equal(p.charts[0].spec.series[0].points[0].x,'f64');
 assert.equal(reportPresentation({...r,scope:undefined},'delta').state,'incomplete');
});
test('a factor shows the book measures it moves: an unmoved total draws no row or graphic group, and a factor that moves none says so',()=>{
 const still=values({upPnl:'0',downPnl:'0',delta:'0',gamma:'0',display:{...amounts,upPnl:'0',downPnl:'0',delta:'0',gamma:'0'}});
 const moved=factor('gas',[total('A'),total('B',still,'crude')]),idle=factor('idle',[total('A',still),total('B',still,'crude')]);
 assert.deepEqual(movedTotals(moved).map(t=>[t.book,t.measure]),[['A','pv']]);
 assert.deepEqual(movedTotals(idle),[]);
 const shown=reportPresentation(run([report([moved,idle])]),'delta');
 assert.deepEqual(shown.charts.map(c=>c.spec.title),['Delta · pv · Market factors']);
 assert.deepEqual(shown.charts[0].spec.series.map(s=>s.name),['A']);
});

const optionPolicy={observationRole:'daily_settlement',numericalPolicy:'american_futures_option_crr_v1',scenarioPolicy:'option_implied_volatility_held_v1',calibrationFallback:'option_settlement_at_intrinsic_v1'};
// The lines a person reads for that policy and for the strike-centred tree without a fallback: each member by its plain label.
const stated='Option valuation · Pricing method: Cox–Ross–Rubinstein tree · Version 1 · Volatility source: Held implied volatilities · Version 1 · Calibration fallback: Settlement at intrinsic value · Version 1 · Option prices: Daily settlement';
const statedCentred='Option valuation · Pricing method: Leisen–Reimer tree · Version 1 · Volatility source: Held implied volatilities · Version 1 · Calibration fallback: None · Option prices: Daily settlement';
// A report that values options carries their scenario policy; the policy its request selected is among its inputs.
const valuingOptions=(policy,o={})=>report([factor('jan',[total()])],{scenarioPolicy:'option_implied_volatility_held_v1',optionCalibrations:[{mode:'solved'}],inputs:{positions:[],markets:[],pricingPolicy:{futuresOptions:policy}},...o});
test('a report that values options states the option valuation policy its run selected, by plain labels',()=>{
 assert.deepEqual(optionValuation(run([valuingOptions(optionPolicy)])),[stated]);
 const centred={...optionPolicy,numericalPolicy:'american_futures_option_leisen_reimer_v1',calibrationFallback:'none'};
 assert.deepEqual(optionValuation(run([valuingOptions(centred)])),[statedCentred],'another policy is shown by its own labels');
 assert.deepEqual(optionValuation(run([valuingOptions(optionPolicy),valuingOptions(optionPolicy,{factors:[factor('feb',[total()])]})])),[stated],'parts under one policy state it once');
 assert.deepEqual(optionValuation(run([valuingOptions(optionPolicy),valuingOptions(centred,{factors:[factor('feb',[total()])]})])),[stated,statedCentred],'parts under different policies state each');
});
test('a report that values no option states no option policy, and one that values options without stating theirs says so',()=>{
 assert.deepEqual(optionValuation(run([report([factor('jan',[total()])])])),[]);
 assert.deepEqual(optionValuation(run([report([factor('jan',[total()])],{scenarioPolicy:null,optionCalibrations:[],inputs:{positions:[],markets:[],pricingPolicy:{futuresOptions:optionPolicy}}})])),[],'a selected policy alone is no option holding');
 const waiting=run([valuingOptions(optionPolicy)]);waiting.parts.push({unknown:false,unlisted:true});
 assert.deepEqual(optionValuation(waiting),[stated],'a part without a report states nothing');
 for(const missing of [undefined,null,{...optionPolicy,numericalPolicy:undefined},{...optionPolicy,calibrationFallback:''}])
  assert.deepEqual(optionValuation(run([valuingOptions(missing)])),['Option valuation policy not recorded'],'nothing stands in for a policy the report does not state in full');
 assert.deepEqual(optionValuation(run([valuingOptions(optionPolicy,{inputs:undefined})])),['Option valuation policy not recorded']);
 // A policy that also names a model for European series states it after the members that govern American series.
 const european={numericalPolicy:'european_futures_option_black76_v1',calibrationFallback:'option_settlement_at_discounted_intrinsic_v1'};
 assert.deepEqual(optionValuation(run([valuingOptions({...optionPolicy,european})])),
  [`${stated} · European series pricing method: Black 76 · Version 1 · European series calibration fallback: Settlement at discounted intrinsic value · Version 1`]);
 for(const partial of [{numericalPolicy:european.numericalPolicy},{...european,calibrationFallback:''},'european_futures_option_black76_v1',[]])
  assert.deepEqual(optionValuation(run([valuingOptions({...optionPolicy,european:partial})])),['Option valuation policy not recorded'],'nothing stands in for a European member the report does not state in full');
 const surfaceOptPolicy={...optionPolicy,scenarioPolicy:'vol_surface_bound_v1'};
 const surfaceCalibrations=[
  {mode:'solved',surface:{bindingId:'b1',definitionId:'d1',definitionVersion:1,surfaceRevisionId:'s1'}},
  {mode:'option_settlement_at_intrinsic_v1',surface:{bindingId:'b1',definitionId:'d1',definitionVersion:1,surfaceRevisionId:'s1'}},
 ];
 assert.deepEqual(optionValuation(run([valuingOptions(surfaceOptPolicy,{scenarioPolicy:'vol_surface_bound_v1',optionCalibrations:surfaceCalibrations})])),
  ['Option valuation · Pricing method: Cox–Ross–Rubinstein tree · Version 1 · Volatility source: Bound volatility surfaces · Version 1 · Calibration fallback: Settlement at intrinsic value · Version 1 · Option prices: Daily settlement · Bound surface: 2 series across 1 surface revision']);
 // No member is shown by its wire identifier.
 for(const line of optionValuation(run([valuingOptions({...surfaceOptPolicy,european},{scenarioPolicy:'vol_surface_bound_v1',optionCalibrations:surfaceCalibrations})])))
  assert.doesNotMatch(line,/\b[a-z0-9]+_[a-z0-9_]+\b/);
});
test('a retained run opens as the scope’s current report only at the selected close and under the pricing policy the backend says is the stated one',()=>{
 const read=o=>job('read',{result:report([factor('jan',[total()])]),underStatedPricingPolicy:true,...o});
 assert.equal(opensAsCurrent(read(),'s1'),true);
 assert.equal(opensAsCurrent(read(),'s2'),false,'another close');
 assert.equal(opensAsCurrent(read({underStatedPricingPolicy:false}),'s1'),false,'another pricing policy');
 assert.equal(opensAsCurrent(read({underStatedPricingPolicy:undefined}),'s1'),false,'a job that does not say is not assumed to');
 assert.equal(opensAsCurrent(read({result:undefined}),'s1'),false,'a job without a result');
});
test('an explicitly selected pricing policy requires the backend report comparison for that exact choice',()=>{
 const saved={result:report([]),underStatedPricingPolicy:true,statedPricingPolicyId:'base'};
 assert.equal(opensAsCurrent(saved,'s1','native-gas-v1'),false);
 assert.equal(opensAsCurrent(saved,'s1','surface-bound-v1'),false);
 assert.equal(opensAsCurrent({...saved,underStatedPricingPolicy:false,statedPricingPolicyId:'surface-bound-v1'},'s1','surface-bound-v1'),true);
 assert.equal(opensAsCurrent({...saved,underStatedPricingPolicy:false,statedPricingPolicyId:'native-gas-v1'},'s1','native-gas-v1'),true);
 assert.equal(opensAsCurrent({...saved,statedPricingPolicyId:undefined},'s1','base'),false);
});

test('unassessed cash-out days mark the report as an incomplete subtotal once across factor parts',()=>{
 const reports=[report([factor('jan',[total()])],{incomplete:true,unassessedDays:2}),report([factor('feb',[total()])],{incomplete:true,unassessedDays:2})];
 const shown=reportPresentation(run(reports),'delta');
 assert.equal(shown.state,'incomplete');assert.equal(shown.unassessedDays,2);
 assert.throws(()=>reportPresentation(run([reports[0],{...reports[1],unassessedDays:3}]),'delta'),/coverage/);
});

test('volatility surface shocks stay strictly separated from curve factors and separate absolute vega from relative vega',()=>{
 const absVal={base:'1000',up:'1050',down:'950',upPnl:'50',downPnl:'-50',vega:'50',display:{base:'1000',up:'1050',down:'950',upPnl:'50',downPnl:'-50',vega:'50'},currency:'USD',currencyReference:{revision:'r1',code:'usd'},vegaUnit:'USD / vol pt'};
 const relVal={base:'1000',up:'1090',down:'910',upPnl:'90',downPnl:'-90',relativeVega:'18',display:{base:'1000',up:'1090',down:'910',upPnl:'90',downPnl:'-90',relativeVega:'18'},currency:'USD',currencyReference:{revision:'r1',code:'usd'},relativeVegaUnit:'USD / 1% vol'};
 const vf=(id,basis,measure,bump,values)=>({id,label:'Synthetic Gas Option (on)',target:{definitionRevisionId:'d1',product:{referenceCatalogId:'c1',referenceRevisionId:'r1',code:'on'}},
  surfaceRevisionId:'s1',productCode:'on',productName:'Synthetic Gas Option',basis,measure,bump,bumpConvention:basis==='relative'?'parallel_vol_surface_relative_v1':'parallel_vol_surface_absolute_v1',
  totals:[{bookId:'A',book:'Options book',measure:'futures_option_pv',measureLabel:'Futures option PV',values}],positions:[]});
 const absFactor=vf('vol:on:absolute','absolute','vega','0.01',absVal);
 const relFactor=vf('vol:on:relative','relative','relativeVega','0.05',relVal);
 const presented=reportPresentation(run([report([],[{volatilityFactors:[absFactor,relFactor]}][0])]),'delta');
 assert.equal(presented.state,'complete');
 assert.equal(presented.factors.length,0);
 assert.equal(presented.volatilityFactors.length,2);
 assert.equal(presented.volatilityCharts.length,2,'absolute vega and relative vega never share a chart axis');
 assert.equal(presented.volatilityCharts[0].spec.unit,'USD / vol pt');
 assert.equal(presented.volatilityCharts[0].spec.series[0].points[0].y,'50');
 assert.equal(presented.volatilityCharts[1].spec.unit,'USD / 1% vol');
 assert.equal(presented.volatilityCharts[1].spec.series[0].points[0].y,'18');
 const pnlView=reportPresentation(run([report([],{volatilityFactors:[absFactor,relFactor]})]),'delta',undefined,'upPnl');
 assert.equal(pnlView.volatilityCharts[0].spec.unit,'USD');
 assert.equal(pnlView.volatilityCharts[0].spec.series[0].points[0].y,'50');
 assert.equal(pnlView.volatilityCharts[1].spec.series[0].points[0].y,'90');
 assert.throws(()=>reportPresentation(run([report([],{volatilityFactors:[vf('bad','relative','vega','0.05',absVal)]})]),'delta'),/inconsistent volatility shock basis/i);
 assert.throws(()=>reportPresentation(run([report([],{volatilityFactors:[absFactor,absFactor]})]),'delta'),/volatility factor more than once/i);
});

test('dynamics-named Delta and Gamma labels distinguish sticky moneyness from sticky strike and refuse mixed parts',()=>{
 const stickyMoneyness=report([factor('jan',[total()])],{
  scenarioPolicy:'vol_surface_bound_v1',
  volatilityDynamics:'sticky_moneyness_model_v1',
  deltaMeasure:'sticky_moneyness_delta',
  gammaMeasure:'sticky_moneyness_gamma',
  optionCalibrations:[{mode:'solved',surface:{bindingId:'b1',definitionId:'d1',definitionVersion:1,surfaceRevisionId:'s1'}}],
  inputs:{positions:[],markets:[],pricingPolicy:{futuresOptions:{...optionPolicy,scenarioPolicy:'vol_surface_bound_v1'}}},
 });
 const stickyStrike=report([factor('feb',[total()])],{
  scenarioPolicy:'vol_surface_bound_v1',
  volatilityDynamics:'sticky_strike_v1',
  deltaMeasure:'sticky_strike_delta',
  gammaMeasure:'sticky_strike_gamma',
 });
 const smDelta=reportPresentation(run([stickyMoneyness]),'delta');
 assert.equal(smDelta.volatilityDynamics,'sticky_moneyness_model_v1');
 assert.match(smDelta.charts[0].spec.title,/Sticky-moneyness delta/);
 const smGamma=reportPresentation(run([stickyMoneyness]),'gamma');
 assert.match(smGamma.charts[0].spec.title,/Sticky-moneyness gamma/);
 const ssDelta=reportPresentation(run([stickyStrike]),'delta');
 assert.equal(ssDelta.volatilityDynamics,'sticky_strike_v1');
 assert.match(ssDelta.charts[0].spec.title,/Sticky-strike delta/);
 // The dynamics read by their name, never their identifier.
 assert.match(optionValuation(run([stickyMoneyness]))[0],/ · Volatility dynamics: Sticky moneyness \(model v1\)$/);
 assert.doesNotMatch(optionValuation(run([stickyStrike]))[0],/sticky_strike_v1/);
 assert.throws(()=>reportPresentation(run([stickyMoneyness,stickyStrike]),'delta'),/do not share one option volatility dynamics model/i);
 assert.throws(()=>reportPresentation(run([{...stickyMoneyness,volatilityDynamics:'sticky_delta_v1'}]),'delta'),/Unsupported option volatility dynamics/);
 assert.throws(()=>reportPresentation(run([{...stickyMoneyness,deltaMeasure:'sticky_strike_delta'}]),'delta'),/Greek measures do not match/);
});

test('per-slice parallel vegas form a term-structure vega ladder while model-parameter b and c stay in separate native-unit panels',()=>{
 const vegaVal=(v)=>({base:'1000',up:'1050',down:'950',upPnl:'50',downPnl:'-50',vega:v,display:{base:'1000',up:'1050',down:'950',upPnl:'50',downPnl:'-50',vega:v},currency:'USD',currencyReference:{revision:'r1',code:'usd'},vegaUnit:'USD / vol pt'});
 const paramVal=(s,unit)=>({base:'1000',up:'1020',down:'980',upPnl:'20',downPnl:'-20',sensitivity:s,display:{base:'1000',up:'1020',down:'980',upPnl:'20',downPnl:'-20',sensitivity:s},currency:'USD',currencyReference:{revision:'r1',code:'usd'},sensitivityUnit:unit});
 const baseTarget={definitionRevisionId:'d1',product:{referenceCatalogId:'c1',referenceRevisionId:'r1',code:'on'}};
 const mk=(id,extra,values)=>({id,label:'Synthetic Gas Option (on)',target:baseTarget,surfaceRevisionId:'s1',productCode:'on',productName:'Synthetic Gas Option',
  totals:[{bookId:'A',book:'Options book',measure:'futures_option_pv',measureLabel:'Futures option PV',values}],positions:[],...extra});
 const s1=mk('vol:on:s1:abs',{basis:'absolute',measure:'vega',measureLabel:'Vega',bump:'0.01',bumpConvention:'absolute_annualized_volatility_symmetric_v1',
  slice:{expiryAt:'2026-11-24T19:30:00Z',underlyingCode:'ng_z26',label:'ng_z26 · 2026-11-24'}},vegaVal('30'));
 const s2=mk('vol:on:s2:abs',{basis:'absolute',measure:'vega',measureLabel:'Vega',bump:'0.01',bumpConvention:'absolute_annualized_volatility_symmetric_v1',
  slice:{expiryAt:'2026-12-24T19:30:00Z',underlyingCode:'ng_f27',label:'ng_f27 · 2026-12-24'}},vegaVal('20'));
 const slopeB=mk('vol:on:param:b',{basis:'model_parameter',measure:'vegaSlope',measureLabel:'Slope vega (b)',modelParameter:'b',modelParameterLabel:'Slope (b)',
  bump:'0.05',bumpConvention:'model_parameter_volatility_symmetric_v1',slice:null},paramVal('-12.5','USD / 0.01 slope'));
 const curvC=mk('vol:on:param:c',{basis:'model_parameter',measure:'vegaCurvature',measureLabel:'Curvature vega (c)',modelParameter:'c',modelParameterLabel:'Curvature (c)',
  bump:'0.05',bumpConvention:'model_parameter_volatility_symmetric_v1',slice:null},paramVal('4.25','USD / 0.01 curvature'));

 const presented=reportPresentation(run([report([],{volatilityFactors:[s1,s2,slopeB,curvC]})]),'delta');
 assert.equal(presented.volatilityCharts.length,3,'per-slice parallel vegas share one vega ladder while b and c each keep their own native-unit panel');
 assert.equal(presented.volatilityCharts[0].spec.unit,'USD / vol pt');
 assert.deepEqual(presented.volatilityCharts[0].spec.series[0].points.map(p=>p.y),['30','20']);
 assert.match(presented.volatilityCharts[0].spec.series[0].points[0].label,/ng_z26 · 2026-11-24/);
 assert.equal(presented.volatilityCharts[1].spec.unit,'USD / 0.01 slope');
 assert.equal(presented.volatilityCharts[1].spec.series[0].points[0].y,'-12.5');
 assert.equal(presented.volatilityCharts[2].spec.unit,'USD / 0.01 curvature');
 assert.equal(presented.volatilityCharts[2].spec.series[0].points[0].y,'4.25');

 // F10a: volWindow slices volatilityCharts to the active page window while retaining all volatilityFactors.
 const paged=reportPresentation(run([report([],{volatilityFactors:[s1,s2,slopeB,curvC]})]),'delta',undefined,'sensitivity',{offset:1,limit:2});
 assert.equal(paged.volatilityFactors.length,4);
 assert.equal(paged.volatilityCharts.length,2,'page window [s2, slopeB] yields two chart panels');
 assert.deepEqual(paged.volatilityCharts[0].spec.series[0].points.map(p=>p.x),['vol:on:s2:abs']);
 assert.deepEqual(paged.volatilityCharts[1].spec.series[0].points.map(p=>p.x),['vol:on:param:b']);
});

test('curve volatility whole-curve and monthly-bucket vegas render readable labels and valuationReason maps all ATM surface unavailability codes',async()=>{
 const {volFactorScopeLabel}=await import('../dist/risk-report.js');
 const {valuationReason}=await import('../dist/valuation-status.js');
 const vegaVal=(v)=>({base:'500',up:'512',down:'488',upPnl:'12',downPnl:'-12',vega:v,display:{base:'500',up:'512',down:'488',upPnl:'12',downPnl:'-12',vega:v},currency:'USD',currencyReference:{revision:'r1',code:'usd'},vegaUnit:'USD / vol pt'});
 const mkCurve=(id,bucketMonth,bucketLabel,v)=>({
  id,kind:'curve_vol',label:'Local Power (local_power) — curve volatility',
  target:{definitionRevisionId:'d1',kind:'curve_vol',curve:'local_power',...(bucketMonth?{bucketMonth}:{})},
  surfaceRevisionId:'cv1',curveCode:'local_power',curveName:'Local Power',
  bucketMonth:bucketMonth??null,bucketLabel:bucketLabel??null,
  basis:'absolute',measure:'vega',measureLabel:'Vega',bump:'0.01',bumpConvention:'vol_surface_parallel_absolute_v1',
  totals:[{bookId:'A',book:'Power book',measure:'pv',measureLabel:'Present value',values:vegaVal(v)}],positions:[],
 });
 const whole=mkCurve('cv:pwr:all',null,null,'25');
 const feb=mkCurve('cv:pwr:2026-02','2026-02','Feb 2026','15');
 const mar=mkCurve('cv:pwr:2026-03','2026-03','Mar 2026','10');
 assert.equal(volFactorScopeLabel(whole),'Whole curve');
 assert.equal(volFactorScopeLabel(feb),'Feb 2026');
 const presented=reportPresentation(run([report([],{volatilityFactors:[whole,feb,mar]})]),'delta');
 assert.equal(presented.volatilityCharts.length,1);
 assert.deepEqual(presented.volatilityCharts[0].spec.series[0].points.map(p=>p.label),[
  'Local Power (local_power) — curve volatility · ±0.01 (±1.00 vol pts)',
  'Feb 2026 · Local Power · ±0.01 (±1.00 vol pts)',
  'Mar 2026 · Local Power · ±0.01 (±1.00 vol pts)',
 ]);
 for(const reason of ['vol_surface_binding_missing','vol_surface_missing','vol_surface_slice_missing','vol_surface_slice_ambiguous','vol_surface_atm_unfitted','vol_surface_atm_nonpositive','vol_surface_stale']){
  const text=valuationReason(reason,'heat_rate_call');
  assert.ok(text.length>10&&!text.includes('_'),`plain human text for ${reason}: ${text}`);
  assert.ok(valuationReason(reason,'physical_gas').length>10);
 }
});

test('multi-part reports require matching reportingCurrencyRisk and propagate identical reporting-currency FX valuation',()=>{
 const rcr={currencyCode:'eur',currencyLabel:'EUR',tableCode:'desk_fx_live',tableName:'Synthetic desk FX table',tableRevision:2,measures:[]};
 const p1=report([factor('jan',[total()])],{reportingCurrencyRisk:rcr});
 const p2=report([factor('feb',[total()])],{reportingCurrencyRisk:{...rcr}});
 const combined=reportPresentation(run([p1,p2]),'delta');
 assert.equal(combined.state,'complete');
 assert.deepEqual(combined.reportingCurrencyRisk,rcr);
 const mismatched=report([factor('feb',[total()])],{reportingCurrencyRisk:{...rcr,tableRevision:3}});
 assert.throws(()=>reportPresentation(run([p1,mismatched]),'delta'),/reporting-currency FX valuation/i);
 const missing=report([factor('feb',[total()])]);
 assert.throws(()=>reportPresentation(run([p1,missing]),'delta'),/reporting-currency FX valuation/i);
});

