import test from 'node:test';
import assert from 'node:assert/strict';
import {readFileSync} from 'node:fs';
import {
 batteryBasketPairingNames,
 batteryCurveRoleNames,
 batteryDayCountNames,
 batteryDegradationBasisNames,
 batteryDegradationModeNames,
 batteryDegradationValuationModeNames,
 batteryModelLabel,
 batteryModelNames,
 batteryNumericalPolicyNames,
 batterySpreadOptionModelNames,
 batteryThroughputPolicyNames,
 batteryVolatilitySourceKindNames,
 batteryVolatilitySourceModeNames,
 buildBatteryPolicyPayload,
 summarizeBatteryParameters,
} from '../dist/battery-extrinsic-model.js';
import {summarizeThermalParameters} from '../dist/thermal-toll-extrinsic-model.js';
import {summarizeStorageParameters} from '../dist/gas-storage-extrinsic-model.js';
import {formatRefusalTarget,parseVisualNumber} from '../dist/extrinsic-visuals.js';
import {summaryTiles,pvChartPanels,positionChartPanels,positionRows,deskGroups,noteMeaning,tileLabels} from '../dist/desk-model.js';
import {setCurveNames} from '../dist/market-view.js';
import {valuationReason} from '../dist/valuation-status.js';

const fixture=JSON.parse(readFileSync(new URL('./fixtures/desk.json',import.meta.url),'utf8'));
setCurveNames(fixture.curveNames);

test('extrinsic battery domain labels use plain practitioner language with zero raw wire enums or decision IDs',()=>{
 for(const map of [
  batteryModelNames,
  batteryNumericalPolicyNames,
  batteryDayCountNames,
  batteryDegradationModeNames,
  batteryDegradationBasisNames,
  batteryDegradationValuationModeNames,
  batterySpreadOptionModelNames,
  batteryBasketPairingNames,
  batteryThroughputPolicyNames,
  batteryCurveRoleNames,
  batteryVolatilitySourceModeNames,
  batteryVolatilitySourceKindNames,
 ]){
  for(const [wire,label] of Object.entries(map)){
   assert.ok(label.length>0,`empty label for ${wire}`);
   assert.ok(!label.includes('_'),`raw snake_case leaked in label for ${wire}: ${label}`);
   assert.ok(!/\bD\d{3}\b/.test(label),`internal decision number leaked in label: ${label}`);
  }
 }
 assert.equal(batteryModelLabel('battery_supplied_plan_v1'),'Supplied dispatch plan (static)');
 assert.equal(batteryModelLabel('battery_1f_ou_lattice_dp_v1'),'1-Factor arithmetic OU lattice DP');
 assert.equal(batteryModelLabel('battery_2f_lsmc_v1'),'2-Factor short/long Monte Carlo (LSMC)');
 assert.equal(batteryModelLabel('battery_rolling_intrinsic_spread_v1'),'Rolling intrinsic + spread option basket');
 assert.equal(batteryVolatilitySourceModeNames.listed_surface_atm_v1,'Certified listed-option surface (ATM forward)');
 assert.equal(tileLabels.batteryExtrinsicPv,'Battery extrinsic PV');
});

test('buildBatteryPolicyPayload enforces zero silent defaults across all 4 models and all cycling degradation modes',()=>{
 const blank={
  model:'',
  meanReversionRate:'',
  shortMeanReversionRate:'',
  longMeanReversionRate:'',
  shortFactorWeight:'',
  longFactorWeight:'',
  shortLongCorrelation:'',
  socLevels:'',
  throughputLevels:'',
  pathCount:'',
  seed:'',
  basisOrder:'',
  spreadOptionModel:'',
  correlationDecayRatePerHour:'',
  basketPairingPolicy:'',
  degradationMode:'',
  degradationCostPerMwh:'',
  degradationBasis:'',
  degradationValuationMode:'',
 };
 assert.equal(buildBatteryPolicyPayload(blank).ok,false);
 assert.deepEqual(buildBatteryPolicyPayload({...blank,model:'battery_supplied_plan_v1'}),{
  ok:true,model:'battery_supplied_plan_v1',parameters:null,
 });

 // 1F Arithmetic OU Lattice DP with none_v1 and linear_throughput_v1 degradation
 const ouBase={
  ...blank,
  model:'battery_1f_ou_lattice_dp_v1',
  meanReversionRate:'3.5',
  socLevels:'11',
  throughputLevels:'5',
  degradationMode:'linear_throughput_v1',
  degradationCostPerMwh:'5.00',
  degradationBasis:'grid_charge_plus_discharge',
  degradationValuationMode:'deduct_from_pv',
 };
 assert.equal(buildBatteryPolicyPayload({...ouBase,degradationMode:''}).ok,false);
 assert.equal(buildBatteryPolicyPayload({...ouBase,degradationCostPerMwh:''}).ok,false);
 assert.equal(buildBatteryPolicyPayload({...ouBase,degradationBasis:''}).ok,false);
 assert.equal(buildBatteryPolicyPayload({...ouBase,degradationValuationMode:''}).ok,false);
 assert.equal(buildBatteryPolicyPayload({...ouBase,socLevels:'4'}).ok,false);
 assert.equal(buildBatteryPolicyPayload({...ouBase,socLevels:'66'}).ok,false);
 assert.equal(buildBatteryPolicyPayload({...ouBase,throughputLevels:'0'}).ok,false);
 assert.equal(buildBatteryPolicyPayload({...ouBase,throughputLevels:'18'}).ok,false);
 assert.deepEqual(buildBatteryPolicyPayload(ouBase),{
  ok:true,
  model:'battery_1f_ou_lattice_dp_v1',
  parameters:{
   meanReversionRate:'3.5',
   socLevels:11,
   throughputLevels:5,
   degradation:{
    mode:'linear_throughput_v1',
    costPerMwh:'5.00',
    basis:'grid_charge_plus_discharge',
    valuationMode:'deduct_from_pv',
   },
  },
 });
 assert.deepEqual(buildBatteryPolicyPayload({...ouBase,degradationMode:'none_v1',degradationCostPerMwh:'',degradationBasis:'',degradationValuationMode:''}),{
  ok:true,
  model:'battery_1f_ou_lattice_dp_v1',
  parameters:{
   meanReversionRate:'3.5',
   socLevels:11,
   throughputLevels:5,
   degradation:{mode:'none_v1'},
  },
 });

 // 2F Short/Long LSMC
 const lsmcBase={
  ...blank,
  model:'battery_2f_lsmc_v1',
  shortMeanReversionRate:'8.0',
  longMeanReversionRate:'0.5',
  shortFactorWeight:'0.8',
  longFactorWeight:'0.6',
  shortLongCorrelation:'0.25',
  socLevels:'9',
  throughputLevels:'5',
  pathCount:'512',
  seed:'42',
  basisOrder:'2',
  degradationMode:'linear_throughput_v1',
  degradationCostPerMwh:'3.50',
  degradationBasis:'full_cycle_equivalent',
  degradationValuationMode:'dispatch_hurdle_only',
 };
 assert.equal(buildBatteryPolicyPayload({...lsmcBase,shortMeanReversionRate:'0.2',longMeanReversionRate:'1.0'}).ok,false);
 assert.equal(buildBatteryPolicyPayload({...lsmcBase,shortFactorWeight:'0',longFactorWeight:'0'}).ok,false);
 assert.equal(buildBatteryPolicyPayload({...lsmcBase,shortMeanReversionRate:'5',longMeanReversionRate:'5',shortFactorWeight:'1',longFactorWeight:'1',shortLongCorrelation:'-1'}).ok,false);
 assert.equal(buildBatteryPolicyPayload({...lsmcBase,pathCount:'511'}).ok,false);
 assert.equal(buildBatteryPolicyPayload({...lsmcBase,seed:'9007199254740992'}).ok,false);
 assert.equal(buildBatteryPolicyPayload({...lsmcBase,basisOrder:'3'}).ok,false);
 assert.deepEqual(buildBatteryPolicyPayload(lsmcBase),{
  ok:true,
  model:'battery_2f_lsmc_v1',
  parameters:{
   shortMeanReversionRate:'8.0',
   longMeanReversionRate:'0.5',
   shortFactorWeight:'0.8',
   longFactorWeight:'0.6',
   shortLongCorrelation:'0.25',
   socLevels:9,
   throughputLevels:5,
   pathCount:512,
   seed:42,
   basisOrder:2,
   degradation:{
    mode:'linear_throughput_v1',
    costPerMwh:'3.50',
    basis:'full_cycle_equivalent',
    valuationMode:'dispatch_hurdle_only',
   },
  },
 });

 // Rolling Intrinsic + Spread Option Basket
 const rollBase={
  ...blank,
  model:'battery_rolling_intrinsic_spread_v1',
  socLevels:'11',
  throughputLevels:'5',
  spreadOptionModel:'bachelier_normal_v1',
  correlationDecayRatePerHour:'0.08',
  basketPairingPolicy:'intraday_greedy_envelope_v1',
  degradationMode:'linear_throughput_v1',
  degradationCostPerMwh:'2.0',
  degradationBasis:'discharged_energy',
  degradationValuationMode:'deduct_from_pv',
 };
 assert.equal(buildBatteryPolicyPayload({...rollBase,spreadOptionModel:''}).ok,false);
 assert.equal(buildBatteryPolicyPayload({...rollBase,basketPairingPolicy:''}).ok,false);
 assert.deepEqual(buildBatteryPolicyPayload(rollBase),{
  ok:true,
  model:'battery_rolling_intrinsic_spread_v1',
  parameters:{
   socLevels:11,
   throughputLevels:5,
   spreadOptionModel:'bachelier_normal_v1',
   correlationDecayRatePerHour:'0.08',
   basketPairingPolicy:'intraday_greedy_envelope_v1',
   degradation:{
    mode:'linear_throughput_v1',
    costPerMwh:'2.0',
    basis:'discharged_energy',
    valuationMode:'deduct_from_pv',
   },
  },
 });
});

test('parameter summarizers, refusal target formatting and visual number parser handle all three extrinsic families cleanly',()=>{
 assert.ok(summarizeBatteryParameters('battery_1f_ou_lattice_dp_v1',{meanReversionRate:'3.5',socLevels:11,throughputLevels:5,degradation:{mode:'linear_throughput_v1',costPerMwh:'5',basis:'grid_charge_plus_discharge',valuationMode:'deduct_from_pv'}}).includes('Wear 5/MWh (grid, deduct)'));
 assert.ok(summarizeBatteryParameters('battery_2f_lsmc_v1',{shortMeanReversionRate:'8',longMeanReversionRate:'1',shortFactorWeight:'0.7',longFactorWeight:'0.3',shortLongCorrelation:'0.2',pathCount:512,basisOrder:2,seed:42,socLevels:11,throughputLevels:5,degradation:{mode:'none_v1'}}).includes('TP=5'));
 assert.ok(summarizeThermalParameters('thermal_toll_2f_lattice_dp_v1',{powerMeanReversionRate:'2.5',fuelMeanReversionRate:'1.25',dispatchLevels:5}).includes('αP=2.5/yr'));
 assert.ok(summarizeStorageParameters('gas_storage_1f_trinomial_dp_v1',{inventoryStep:'5000',meanReversionRate:'1.5'}).includes('Step 5000'));
 const map=c=>({hub_a:'Hub Alpha',hub_b:'Hub Beta'}[c]??c);
 assert.equal(formatRefusalTarget('hub_a / hub_b (2026-07)',map),'Hub Alpha / Hub Beta (2026-07)');
 assert.equal(formatRefusalTarget('ignored',map,['hub_a','hub_b'],'2026-08'),'Hub Alpha / Hub Beta (2026-08)');
 assert.equal(parseVisualNumber('1,234.50'),1234.5);
 assert.equal(parseVisualNumber('3/4'),0.75);
 assert.equal(parseVisualNumber(null),0);
});

test('valuationReason maps every operating_right battery extrinsic and ATM surface code cleanly',()=>{
 for(const code of [
  'operating_delivery_lifecycle',
  'battery_extrinsic_marks','battery_extrinsic_price','battery_extrinsic_policy',
  'battery_extrinsic_terms','battery_extrinsic_kind','battery_extrinsic_infeasible',
  'battery_extrinsic_numeric','battery_extrinsic_work','battery_extrinsic_correlation',
  'vol_surface_missing','vol_surface_atm_unfitted','vol_surface_arbitrage_refused',
 ]){
  const text=valuationReason(code,'operating_right');
  assert.ok(text.length>10&&!text.includes('_'),`${code} -> ${text}`);
 }
});

test('desk-model keeps Operating-right PV, Thermal toll extrinsic PV and Battery extrinsic PV distinct simultaneously on the same market',()=>{
 const usdRef={revision:{catalogId:'c1',revisionId:'r1'},code:'USD'};
 const qtyRef={revision:{catalogId:'c1',revisionId:'r1'},code:'resource_right'};
 const commonHolding={
  ...fixture.holdings[0],
  instrumentType:'operating_right',
  contractIdentityKind:'operating_right',
  commodity:{code:'power',name:'Power'},
  curve:'local_power_all_in',
  marketKey:'local_power_all_in',
  marketLabel:'Local power · operating rights',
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
 const hTherm={...commonHolding,tradeId:'t-therm',bindingId:'b-therm',tradeReference:'OP-2',measure:'thermal_toll_extrinsic_present_value',measureLabel:'Thermal toll extrinsic PV',presentValue:'2950',valuationModel:'thermal_toll_2f_lattice_dp_v1'};
 const hBatt={...commonHolding,tradeId:'t-batt',bindingId:'b-batt',tradeReference:'OP-3',measure:'battery_extrinsic_present_value',measureLabel:'Battery extrinsic PV',presentValue:'1840.25',valuationModel:'battery_1f_ou_lattice_dp_v1'};

 const rows=positionRows([hPlan,hTherm,hBatt],'UTC');
 assert.equal(rows[0].measure,'PV');
 assert.equal(rows[1].measure,'Extrinsic PV');
 assert.equal(rows[2].measure,'Battery extrinsic PV');
 assert.equal(rows[2].markNote,'Extrinsic model');
 assert.ok(noteMeaning(rows[2].markNote).length>10);
 assert.ok(rows[2].words.includes('Battery extrinsic PV · USD'));

 const planGroup={instrumentType:'operating_right',measure:'operating_contractual_present_value',currency:'USD',currencyReference:usdRef,presentValue:'320',executionPnl:null,tradeCount:1,unvaluedPositions:0};
 const thermGroup={instrumentType:'operating_right',measure:'thermal_toll_extrinsic_present_value',currency:'USD',currencyReference:usdRef,presentValue:'2950',executionPnl:null,tradeCount:1,unvaluedPositions:0};
 const battGroup={instrumentType:'operating_right',measure:'battery_extrinsic_present_value',currency:'USD',currencyReference:usdRef,presentValue:'1840.25',executionPnl:null,tradeCount:1,unvaluedPositions:0};
 const marketBase={commodity:{code:'power',name:'Power'},market:'local_power_all_in',marketLabel:'Local power · operating rights',definitionRevisionId:hPlan.definitionRevisionId,quantity:'1',unit:'right',quantitySpecification:qtyRef};
 const summaries=[
  {view:fixture.summaries[0].view,groups:[planGroup,thermGroup,battGroup]},
  {view:fixture.summaries[1].view,groups:[{...planGroup,bookId:hPlan.bookId,book:hPlan.book},{...thermGroup,bookId:hTherm.bookId,book:hTherm.book},{...battGroup,bookId:hBatt.bookId,book:hBatt.book}]},
  {view:fixture.summaries[2].view,groups:[{commodity:{code:'power',name:'Power'},instrumentType:'operating_right',quantity:'3',unit:'right',quantitySpecification:qtyRef,currency:'USD',currencyReference:usdRef,tradeCount:3}]},
  {view:fixture.summaries[3].view,groups:[{...planGroup,...marketBase},{...thermGroup,...marketBase},{...battGroup,...marketBase}]},
 ];
 const tiles=summaryTiles(summaries);
 assert.equal(tiles.find(t=>t.key==='operatingPv').rows[0].total,'320');
 assert.equal(tiles.find(t=>t.key==='operatingExtrinsicPv').rows[0].total,'2950');
 assert.equal(tiles.find(t=>t.key==='batteryExtrinsicPv').rows[0].total,'1840.25');

 const colors=new Map([['power','#5893ee']]);
 const pvPanels=pvChartPanels(summaries,colors,v=>v);
 assert.deepEqual(pvPanels.map(p=>p.series[0].name),['Operating-right PV','Thermal toll extrinsic PV','Battery extrinsic PV']);

 const posPanels=positionChartPanels(summaries,[hPlan,hTherm,hBatt],colors,v=>v);
 assert.equal(posPanels.length,1);
 assert.equal(posPanels[0].series[0].points.length,3);

 const grouped=deskGroups('market',summaries,[hPlan,hTherm,hBatt]);
 assert.equal(grouped.headers[0].subtotals.length,3);
});
