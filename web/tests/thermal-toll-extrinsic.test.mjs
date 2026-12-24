import test from 'node:test';
import assert from 'node:assert/strict';
import {readFileSync} from 'node:fs';
import {
 buildThermalPolicyPayload,
 thermalCurveRoleNames,
 thermalDayCountNames,
 thermalFuelBasisNames,
 thermalModelLabel,
 thermalNumericalPolicyNames,
 thermalValuationModelNames,
 thermalVolatilitySourceKindNames,
 thermalVolatilitySourceModeNames,
} from '../dist/thermal-toll-extrinsic-model.js';
import {summaryTiles,pvChartPanels,positionChartPanels,positionRows,deskGroups,noteMeaning} from '../dist/desk-model.js';
import {setCurveNames} from '../dist/market-view.js';
import {valuationReason} from '../dist/valuation-status.js';

const fixture=JSON.parse(readFileSync(new URL('./fixtures/desk.json',import.meta.url),'utf8'));
setCurveNames(fixture.curveNames);

test('extrinsic thermal tolling domain labels use plain practitioner language with zero raw wire enums',()=>{
 for(const map of [
  thermalValuationModelNames,
  thermalDayCountNames,
  thermalNumericalPolicyNames,
  thermalFuelBasisNames,
  thermalCurveRoleNames,
  thermalVolatilitySourceModeNames,
  thermalVolatilitySourceKindNames,
 ]){
  for(const [wire,label] of Object.entries(map)){
   assert.ok(label.length>0,`empty label for ${wire}`);
   assert.ok(!label.includes('_'),`raw snake_case leaked in label for ${wire}: ${label}`);
   assert.ok(!/\bD\d{3}\b/.test(label),`internal decision number leaked in label: ${label}`);
  }
 }
 assert.equal(thermalModelLabel('thermal_toll_2f_lattice_dp_v1'),'2-Factor correlated lattice DP');
 assert.equal(thermalModelLabel('thermal_toll_2f_lsmc_v1'),'2-Factor correlated Monte Carlo (LSMC)');
 assert.equal(thermalModelLabel('thermal_toll_1f_spark_lattice_dp_v1'),'1-Factor spark-spread lattice DP');
 assert.equal(thermalModelLabel('thermal_toll_supplied_plan_v1'),'Supplied dispatch plan (static)');
 assert.equal(thermalDayCountNames['act_365_fixed_instant_v1'],'Actual/365 Fixed');
});

test('buildThermalPolicyPayload enforces zero silent defaults, dispatch level bounds, even path bounds and safe integer seeds',()=>{
 const blank={powerAlpha:'',fuelAlpha:'',sparkAlpha:'',dispatchLevels:'',pathCount:'',seed:'',basisOrder:''};
 assert.equal(buildThermalPolicyPayload('',blank).ok,false);
 assert.deepEqual(buildThermalPolicyPayload('thermal_toll_supplied_plan_v1',blank),{
  ok:true,model:'thermal_toll_supplied_plan_v1',parameters:null,
 });

 // 2F Lattice DP
 assert.equal(buildThermalPolicyPayload('thermal_toll_2f_lattice_dp_v1',{...blank,powerAlpha:'2.5',fuelAlpha:'1.25',dispatchLevels:'1'}).ok,false);
 assert.equal(buildThermalPolicyPayload('thermal_toll_2f_lattice_dp_v1',{...blank,powerAlpha:'2.5',fuelAlpha:'1.25',dispatchLevels:'10'}).ok,false);
 assert.equal(buildThermalPolicyPayload('thermal_toll_2f_lattice_dp_v1',{...blank,powerAlpha:'2.5',dispatchLevels:'5'}).ok,false);
 assert.deepEqual(buildThermalPolicyPayload('thermal_toll_2f_lattice_dp_v1',{...blank,powerAlpha:' 2.5 ',fuelAlpha:' 1.25 ',dispatchLevels:' 5 '}),{
  ok:true,
  model:'thermal_toll_2f_lattice_dp_v1',
  parameters:{powerMeanReversionRate:'2.5',fuelMeanReversionRate:'1.25',dispatchLevels:5},
 });

 // 2F LSMC
 const lsmcBase={...blank,powerAlpha:'2.5',fuelAlpha:'1.25',dispatchLevels:'5',pathCount:'512',seed:'42',basisOrder:'2'};
 assert.equal(buildThermalPolicyPayload('thermal_toll_2f_lsmc_v1',{...lsmcBase,pathCount:'511'}).ok,false);
 assert.equal(buildThermalPolicyPayload('thermal_toll_2f_lsmc_v1',{...lsmcBase,pathCount:'32'}).ok,false);
 assert.equal(buildThermalPolicyPayload('thermal_toll_2f_lsmc_v1',{...lsmcBase,pathCount:'32768'}).ok,false);
 assert.equal(buildThermalPolicyPayload('thermal_toll_2f_lsmc_v1',{...lsmcBase,seed:'9007199254740992'}).ok,false);
 assert.equal(buildThermalPolicyPayload('thermal_toll_2f_lsmc_v1',{...lsmcBase,seed:'-9007199254740992'}).ok,false);
 assert.equal(buildThermalPolicyPayload('thermal_toll_2f_lsmc_v1',{...lsmcBase,basisOrder:''}).ok,false);
 assert.deepEqual(buildThermalPolicyPayload('thermal_toll_2f_lsmc_v1',lsmcBase),{
  ok:true,
  model:'thermal_toll_2f_lsmc_v1',
  parameters:{powerMeanReversionRate:'2.5',fuelMeanReversionRate:'1.25',dispatchLevels:5,pathCount:512,seed:42,basisOrder:2},
 });

 // 1F Spark-Spread Lattice DP
 assert.equal(buildThermalPolicyPayload('thermal_toll_1f_spark_lattice_dp_v1',{...blank,dispatchLevels:'5'}).ok,false);
 assert.deepEqual(buildThermalPolicyPayload('thermal_toll_1f_spark_lattice_dp_v1',{...blank,sparkAlpha:' 2.0 ',dispatchLevels:' 5 '}),{
  ok:true,
  model:'thermal_toll_1f_spark_lattice_dp_v1',
  parameters:{meanReversionRate:'2.0',dispatchLevels:5},
 });
});

test('valuationReason maps all operating_right thermal tolling extrinsic and ATM surface codes cleanly',()=>{
 for(const code of [
  'operating_delivery_lifecycle',
  'thermal_toll_extrinsic_marks','thermal_toll_extrinsic_price','thermal_toll_extrinsic_policy',
  'thermal_toll_extrinsic_terms','thermal_toll_extrinsic_kind','thermal_toll_extrinsic_infeasible',
  'thermal_toll_extrinsic_numeric','thermal_toll_extrinsic_work',
  'vol_surface_missing','vol_surface_atm_unfitted','vol_surface_arbitrage_refused',
 ]){
  const text=valuationReason(code,'operating_right');
  assert.ok(text.length>10&&!text.includes('_'),`${code} -> ${text}`);
 }
 assert.match(valuationReason('thermal_toll_extrinsic_terms','operating_right'),/startup lead that is a whole number of dispatch intervals/);
 assert.match(valuationReason('thermal_toll_extrinsic_work','operating_right'),/short startup notice .* LSMC/);
});

test('desk-model keeps Operating-right PV and Thermal toll extrinsic PV separate across tiles, rows, noteMeaning, words, headers and charts',()=>{
 const usdRef={revision:{catalogId:'c1',revisionId:'r1'},code:'USD'};
 const qtyRef={revision:{catalogId:'c1',revisionId:'r1'},code:'resource_right'};
 const commonHolding={
  ...fixture.holdings[0],
  instrumentType:'operating_right',
  contractIdentityKind:'operating_right',
  commodity:{code:'power',name:'Power'},
  curve:'local_power_all_in',
  marketKey:'local_power_all_in/local_gas',
  marketLabel:'Thermal toll · test_facility_a',
  quantity:'1',
  unit:'right',
  quantitySpecification:qtyRef,
  currency:'USD',
  currencyReference:usdRef,
  direction:null,
  executionPrice:null,
  fixedPrice:null,
  mark:null,
  markMinusPrice:null,
  executionPnl:null,
  unavailableReason:null,
  settlement:'unprocessed',
  sideSchedules:true,
 };
 const hPlan={...commonHolding,tradeId:'t-plan',bindingId:'b-plan',tradeReference:'OP-1',measure:'operating_contractual_present_value',measureLabel:'Supplied operating-right PV',presentValue:'320'};
 const hExt={...commonHolding,tradeId:'t-ext',bindingId:'b-ext',tradeReference:'OP-2',measure:'thermal_toll_extrinsic_present_value',measureLabel:'Thermal toll extrinsic PV',presentValue:'2950',valuationModel:'thermal_toll_2f_lattice_dp_v1'};
 const rows=positionRows([hPlan,hExt],'UTC');
 assert.equal(rows[0].measure,'PV');
 assert.equal(rows[0].markNote,'Independent side schedules');
 assert.equal(rows[1].measure,'Extrinsic PV');
 assert.equal(rows[1].markNote,'Extrinsic model');
 assert.ok(noteMeaning(rows[0].markNote).length>10);
 assert.ok(noteMeaning(rows[1].markNote).length>10);
 assert.ok(rows[1].words.includes('Extrinsic PV · USD'),`Expected Extrinsic PV in words: ${rows[1].words}`);
 assert.ok(rows[1].words.includes('Extrinsic model'));

 const planGroup={instrumentType:'operating_right',measure:'operating_contractual_present_value',currency:'USD',currencyReference:usdRef,presentValue:'320',executionPnl:null,tradeCount:1,unvaluedPositions:0};
 const extGroup={instrumentType:'operating_right',measure:'thermal_toll_extrinsic_present_value',currency:'USD',currencyReference:usdRef,presentValue:'2950',executionPnl:null,tradeCount:1,unvaluedPositions:0};
 const planBook={...planGroup,bookId:hPlan.bookId,book:hPlan.book};
 const extBook={...extGroup,bookId:hExt.bookId,book:hExt.book};
 const marketBase={commodity:{code:'power',name:'Power'},market:'local_power_all_in/local_gas',marketLabel:'Thermal toll · test_facility_a',definitionRevisionId:hPlan.definitionRevisionId,quantity:'1',unit:'right',quantitySpecification:qtyRef};
 const summaries=[
  {view:fixture.summaries[0].view,groups:[planGroup,extGroup]},
  {view:fixture.summaries[1].view,groups:[planBook,extBook]},
  {view:fixture.summaries[2].view,groups:[{commodity:{code:'power',name:'Power'},instrumentType:'operating_right',quantity:'2',unit:'right',quantitySpecification:qtyRef,currency:'USD',currencyReference:usdRef,tradeCount:2}]},
  {view:fixture.summaries[3].view,groups:[{...planGroup,...marketBase},{...extGroup,...marketBase}]},
 ];
 const tiles=summaryTiles(summaries);
 const planTile=tiles.find(t=>t.key==='operatingPv');
 const extTile=tiles.find(t=>t.key==='operatingExtrinsicPv');
 assert.equal(planTile.rows[0].total,'320');
 assert.equal(extTile.rows[0].total,'2950');

 const colors=new Map([['power','#5893ee']]);
 const pvPanels=pvChartPanels(summaries,colors,v=>v);
 assert.equal(pvPanels.length,2);
 assert.deepEqual(pvPanels.map(p=>p.series[0].name),['Operating-right PV','Thermal toll extrinsic PV']);

 const posPanels=positionChartPanels(summaries,[hPlan,hExt],colors,v=>v);
 assert.equal(posPanels.length,1);
 assert.equal(posPanels[0].series[0].points.length,2);

 const grouped=deskGroups('market',summaries,[hPlan,hExt]);
 assert.equal(grouped.headers[0].subtotals.length,2);
});
