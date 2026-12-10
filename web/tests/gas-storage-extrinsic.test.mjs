import test from 'node:test';
import assert from 'node:assert/strict';
import {readFileSync} from 'node:fs';
import {
 buildPolicyPayload,
 distinctDeliveryMonths,
 orderedMonthPairs,
 storageModelLabel,
 storageValuationModelNames,
 spreadOptionModelNames,
 correlationPolicyNames,
 basketPairingNames,
 volatilitySourceModeNames,
 volatilitySourceKindNames,
 dayCountNames,
 numericalPolicyNames,
} from '../dist/gas-storage-extrinsic-model.js';
import {summaryTiles,pvChartPanels,positionChartPanels,positionRows,deskGroups,noteMeaning} from '../dist/desk-model.js';
import {setCurveNames} from '../dist/market-view.js';
import {valuationReason} from '../dist/valuation-status.js';

const fixture=JSON.parse(readFileSync(new URL('./fixtures/desk.json',import.meta.url),'utf8'));
setCurveNames(fixture.curveNames);

test('extrinsic storage domain labels use plain practitioner language with zero raw wire enums',()=>{
 for(const map of [storageValuationModelNames,spreadOptionModelNames,correlationPolicyNames,basketPairingNames,volatilitySourceModeNames,volatilitySourceKindNames,dayCountNames,numericalPolicyNames]){
  for(const [wire,label] of Object.entries(map)){
   assert.ok(label.length>0,`empty label for ${wire}`);
   assert.ok(!label.includes('_'),`raw snake_case leaked in label for ${wire}: ${label}`);
   assert.ok(!/\bD\d{3}\b/.test(label),`internal decision number leaked in label: ${label}`);
  }
 }
 assert.equal(storageModelLabel('gas_storage_1f_trinomial_dp_v1'),'1-Factor mean-reverting trinomial lattice');
 assert.equal(storageModelLabel('gas_storage_2f_lsmc_v1'),'2-Factor Schwartz–Smith Monte Carlo (LSMC)');
 assert.equal(storageModelLabel('gas_storage_rolling_intrinsic_cso_v1'),'Rolling intrinsic + calendar spread option basket');
 assert.equal(storageModelLabel('gas_storage_plan_v1'),'Deterministic plan in force');
 assert.equal(numericalPolicyNames.gas_storage_1f_trinomial_dp_exact_v1,'Exact 1-factor trinomial lattice DP');
 assert.equal(numericalPolicyNames.gas_storage_2f_lsmc_antithetic_v1,'Antithetic seeded Monte Carlo regression');
 assert.equal(numericalPolicyNames.gas_storage_cso_lattice_decimal_v1,'Exact calendar spread option basket');
 assert.equal(dayCountNames.act_365_fixed_instant_v1,'Actual/365 Fixed (exact instants)');
});

test('distinctDeliveryMonths and orderedMonthPairs build canonical month-pair lists',()=>{
 const months=distinctDeliveryMonths([{gas_day:'2041-01-31'},{gas_day:'2041-02-01'},{gas_day:'2041-02-15'},{gas_day:'2041-03-01'}]);
 assert.deepEqual(months,['2041-01','2041-02','2041-03']);
 assert.deepEqual(orderedMonthPairs(months),[['2041-01','2041-02'],['2041-01','2041-03'],['2041-02','2041-03']]);
});

test('buildPolicyPayload enforces zero silent defaults, safe integer seed bounds, and even path bounds',()=>{
 const blank={step:'',alpha:'',shortWeight:'',longWeight:'',shortLongCorr:'',pathCount:'',seed:'',basisOrder:'',spreadModel:'',corrPolicy:'',decayRate:'',basketPolicy:'',pairCorrelations:[]};
 assert.equal(buildPolicyPayload('',blank).ok,false);
 assert.deepEqual(buildPolicyPayload('gas_storage_plan_v1',blank),{ok:true,model:'gas_storage_plan_v1',parameters:null});

 assert.equal(buildPolicyPayload('gas_storage_1f_trinomial_dp_v1',{...blank,step:'500'}).ok,false);
 assert.deepEqual(buildPolicyPayload('gas_storage_1f_trinomial_dp_v1',{...blank,step:' 500 ',alpha:' 2.5 '}),{
  ok:true,model:'gas_storage_1f_trinomial_dp_v1',parameters:{inventoryStep:'500',meanReversionRate:'2.5'},
 });

 assert.equal(buildPolicyPayload('gas_storage_2f_lsmc_v1',{...blank,step:'500',alpha:'2',shortWeight:'0.7',longWeight:'0.3',shortLongCorr:'0.2',pathCount:'512',seed:'42',basisOrder:''}).ok,false);
 assert.equal(buildPolicyPayload('gas_storage_2f_lsmc_v1',{...blank,step:'500',alpha:'2',shortWeight:'0.7',longWeight:'0.3',shortLongCorr:'0.2',pathCount:'512',seed:'9007199254740992',basisOrder:'2'}).ok,false);
 assert.equal(buildPolicyPayload('gas_storage_2f_lsmc_v1',{...blank,step:'500',alpha:'2',shortWeight:'0.7',longWeight:'0.3',shortLongCorr:'0.2',pathCount:'512',seed:'-9007199254740992',basisOrder:'2'}).ok,false);
 assert.equal(buildPolicyPayload('gas_storage_2f_lsmc_v1',{...blank,step:'500',alpha:'2',shortWeight:'0.7',longWeight:'0.3',shortLongCorr:'0.2',pathCount:'65',seed:'42',basisOrder:'2'}).ok,false);
 assert.equal(buildPolicyPayload('gas_storage_2f_lsmc_v1',{...blank,step:'500',alpha:'2',shortWeight:'0.7',longWeight:'0.3',shortLongCorr:'0.2',pathCount:'32',seed:'42',basisOrder:'2'}).ok,false);
 assert.equal(buildPolicyPayload('gas_storage_2f_lsmc_v1',{...blank,step:'500',alpha:'2',shortWeight:'0.7',longWeight:'0.3',shortLongCorr:'0.2',pathCount:'32768',seed:'42',basisOrder:'2'}).ok,false);
 assert.equal(buildPolicyPayload('gas_storage_2f_lsmc_v1',{...blank,step:'500',alpha:'2',shortWeight:'0.7',longWeight:'0.3',shortLongCorr:'0.2',pathCount:'64',seed:'9007199254740991',basisOrder:'1'}).ok,true);
 assert.equal(buildPolicyPayload('gas_storage_2f_lsmc_v1',{...blank,step:'500',alpha:'2',shortWeight:'0.7',longWeight:'0.3',shortLongCorr:'0.2',pathCount:'16384',seed:'-9007199254740991',basisOrder:'2'}).ok,true);
 assert.deepEqual(buildPolicyPayload('gas_storage_2f_lsmc_v1',{...blank,step:'500',alpha:'2',shortWeight:'0.7',longWeight:'0.3',shortLongCorr:'0.25',pathCount:'1024',seed:'1337',basisOrder:'2'}),{
  ok:true,
  model:'gas_storage_2f_lsmc_v1',
  parameters:{inventoryStep:'500',meanReversionRate:'2',shortFactorWeight:'0.7',longFactorWeight:'0.3',shortLongCorrelation:'0.25',pathCount:1024,seed:1337,basisOrder:2},
 });

 assert.deepEqual(buildPolicyPayload('gas_storage_rolling_intrinsic_cso_v1',{
  ...blank,step:'500',spreadModel:'kirk_lognormal_v1',corrPolicy:'exponential_decay_v1',decayRate:'1.5',basketPolicy:'monthly_greedy_capacity_v1',
 }),{
  ok:true,
  model:'gas_storage_rolling_intrinsic_cso_v1',
  parameters:{inventoryStep:'500',spreadOptionModel:'kirk_lognormal_v1',correlationPolicy:'exponential_decay_v1',correlationDecayRate:'1.5',pairCorrelations:null,basketPairingPolicy:'monthly_greedy_capacity_v1'},
 });

 assert.equal(buildPolicyPayload('gas_storage_rolling_intrinsic_cso_v1',{
  ...blank,step:'500',spreadModel:'bachelier_normal_v1',corrPolicy:'explicit_matrix_v1',basketPolicy:'monthly_greedy_capacity_v1',
  pairCorrelations:[{firstMonth:'2041-01',secondMonth:'2041-02',correlation:''}],
 }).ok,false);
 assert.deepEqual(buildPolicyPayload('gas_storage_rolling_intrinsic_cso_v1',{
  ...blank,step:'500',spreadModel:'bachelier_normal_v1',corrPolicy:'explicit_matrix_v1',basketPolicy:'monthly_greedy_capacity_v1',
  pairCorrelations:[{firstMonth:'2041-01',secondMonth:'2041-02',correlation:'0.65'}],
 }),{
  ok:true,
  model:'gas_storage_rolling_intrinsic_cso_v1',
  parameters:{inventoryStep:'500',spreadOptionModel:'bachelier_normal_v1',correlationPolicy:'explicit_matrix_v1',correlationDecayRate:null,pairCorrelations:[{firstMonth:'2041-01',secondMonth:'2041-02',correlation:'0.65'}],basketPairingPolicy:'monthly_greedy_capacity_v1'},
 });
});

test('valuationReason maps all gas storage extrinsic and ATM surface codes cleanly',()=>{
 for(const code of [
  'gas_storage_extrinsic_marks','gas_storage_extrinsic_price','gas_storage_extrinsic_policy',
  'gas_storage_extrinsic_correlation','gas_storage_extrinsic_numeric','gas_storage_infeasible',
  'gas_storage_step','gas_storage_work',
  'vol_surface_missing','vol_surface_atm_unfitted','vol_surface_arbitrage_refused',
 ]){
  const text=valuationReason(code,'gas_storage');
  assert.ok(text.length>10&&!text.includes('_'),`${code} -> ${text}`);
 }
});

test('desk-model keeps Storage plan PV and Storage extrinsic PV separate across tiles, rows, noteMeaning, words, headers, and charts',()=>{
 const usdRef={revision:{catalogId:'c1',revisionId:'r1'},code:'USD'};
 const qtyRef={revision:{catalogId:'c1',revisionId:'r1'},code:'mmbtu'};
 const commonHolding={
  ...fixture.holdings[0],
  instrumentType:'gas_storage',
  contractIdentityKind:'gas_storage',
  commodity:{code:'gas',name:'Natural gas'},
  curve:'local_gas',
  marketKey:'local_gas/local_gas',
  marketLabel:'Gas storage · 100000 MMBtu',
  quantity:'100000',
  unit:'MMBtu',
  quantitySpecification:qtyRef,
  currency:'USD',
  currencyReference:usdRef,
  direction:'buy',
  executionPrice:null,
  fixedPrice:null,
  mark:null,
  markMinusPrice:null,
  executionPnl:null,
  unavailableReason:null,
  settlement:'unprocessed',
 };
 const hPlan={...commonHolding,tradeId:'t-plan',bindingId:'b-plan',tradeReference:'STOR-1',measure:'gas_storage_plan_present_value',measureLabel:'Storage plan PV',presentValue:'1200'};
 const hExt={...commonHolding,tradeId:'t-ext',bindingId:'b-ext',tradeReference:'STOR-2',measure:'gas_storage_extrinsic_present_value',measureLabel:'Storage extrinsic PV',presentValue:'1850',valuationModel:'gas_storage_1f_trinomial_dp_v1'};
 const rows=positionRows([hPlan,hExt],'UTC');
 assert.equal(rows[0].measure,'PV');
 assert.equal(rows[0].markNote,'Plan value');
 assert.equal(rows[1].measure,'Extrinsic PV');
 assert.equal(rows[1].markNote,'Extrinsic model');
 assert.ok(noteMeaning(rows[0].markNote).length>10);
 assert.ok(noteMeaning(rows[1].markNote).length>10);
 assert.ok(rows[1].words.includes('Extrinsic PV · USD'),`Expected Extrinsic PV in words: ${rows[1].words}`);
 assert.ok(rows[1].words.includes('Extrinsic model'));

 const planGroup={instrumentType:'gas_storage',measure:'gas_storage_plan_present_value',currency:'USD',currencyReference:usdRef,presentValue:'1200',executionPnl:null,tradeCount:1,unvaluedPositions:0};
 const extGroup={instrumentType:'gas_storage',measure:'gas_storage_extrinsic_present_value',currency:'USD',currencyReference:usdRef,presentValue:'1850',executionPnl:null,tradeCount:1,unvaluedPositions:0};
 const planBook={...planGroup,bookId:hPlan.bookId,book:hPlan.book};
 const extBook={...extGroup,bookId:hExt.bookId,book:hExt.book};
 const marketBase={commodity:{code:'gas',name:'Natural gas'},market:'local_gas/local_gas',marketLabel:'Gas storage · 100000 MMBtu',definitionRevisionId:hPlan.definitionRevisionId,quantity:'100000',unit:'MMBtu',quantitySpecification:qtyRef};
 const summaries=[
  {view:fixture.summaries[0].view,groups:[planGroup,extGroup]},
  {view:fixture.summaries[1].view,groups:[planBook,extBook]},
  {view:fixture.summaries[2].view,groups:[{commodity:{code:'gas',name:'Natural gas'},instrumentType:'gas_storage',quantity:'200000',unit:'MMBtu',quantitySpecification:qtyRef,currency:'USD',currencyReference:usdRef,tradeCount:2}]},
  {view:fixture.summaries[3].view,groups:[{...planGroup,...marketBase},{...extGroup,...marketBase}]},
 ];
 const tiles=summaryTiles(summaries);
 const planTile=tiles.find(t=>t.key==='gasStoragePv');
 const extTile=tiles.find(t=>t.key==='gasStorageExtrinsicPv');
 assert.equal(planTile.rows[0].total,'1200');
 assert.equal(extTile.rows[0].total,'1850');

 const colors=new Map([['gas','#5893ee']]);
 const pvPanels=pvChartPanels(summaries,colors,v=>v);
 assert.equal(pvPanels.length,2);
 assert.deepEqual(pvPanels.map(p=>p.series[0].name),['Storage plan PV','Storage extrinsic PV']);

 const posPanels=positionChartPanels(summaries,[hPlan,hExt],colors,v=>v);
 assert.equal(posPanels.length,1);
 assert.equal(posPanels[0].series[0].points.length,2);

 const grouped=deskGroups('market',summaries,[hPlan,hExt]);
 assert.equal(grouped.headers[0].subtotals.length,2);
});
