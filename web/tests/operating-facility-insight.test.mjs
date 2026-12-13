import test from 'node:test';
import assert from 'node:assert/strict';
import {facilityVersionChanges,facilityOperatingRange} from '../dist/operating-facility-insight.js';

const battery=(version,parameters,extra={})=>({id:'f',version,effectiveFrom:'2031-01-01T00:00:00Z',effectiveTo:'2032-01-01T00:00:00Z',
 terms:{facilityCode:'site',kind:'battery',clockCode:'utc',intervalMinutes:60,powerQuantityCode:'mw',energyQuantityCode:'mwh',fuelQuantityCode:null,
  battery:{maximumChargeMw:'10',maximumDischargeMw:'10',minimumStoredMwh:'0',maximumStoredMwh:'20',throughputPolicy:'uncapped',maximumThroughputMwh:null,...parameters},...extra}});

test('a version lists the saved values that differ from the version before it, labelled in plain language',()=>{
 const history=[battery(1,{}),battery(3,{maximumDischargeMw:'12',throughputPolicy:'grid_charge_plus_discharge',maximumThroughputMwh:'500'}),battery(2,{maximumStoredMwh:'24'},{intervalMinutes:30}),battery(1,{},{facilityCode:'other'})];
 history[3].id='other';
 const changes=facilityVersionChanges(history[1],history);
 assert.equal(changes.previous,2,'the comparison is with the closest earlier version of the same facility');
 assert.deepEqual(changes.rows,[
  ['Maximum discharging power (MW)','10','12'],
  ['Maximum usable stored energy (MWh)','24','20'],
  ['Cumulative grid throughput budget','Explicitly uncapped','Grid charge plus discharge budget'],
  ['Maximum cumulative grid throughput (MWh; only with budget)','Not supplied','500'],
  ['Native interval','30 minutes','60 minutes']]);
});

test('the first known version has nothing to compare with',()=>{
 assert.deepEqual(facilityVersionChanges(battery(1,{}),[battery(1,{})]),{previous:null,rows:[]});
});

test('the operating range uses only saved limits in one unit and is absent when a bound is not saved',()=>{
 assert.deepEqual(facilityOperatingRange(battery(1,{}).terms),{title:'Usable stored energy',low:'0',high:'20',unit:'MWh'});
 const thermal={kind:'thermal',thermal:{minimumOutputMw:'40',maximumOutputMw:'100'}};
 assert.deepEqual(facilityOperatingRange(thermal),{title:'Online output',low:'40',high:'100',unit:'MW'});
 assert.equal(facilityOperatingRange({kind:'thermal',thermal:{maximumOutputMw:'100'}}),null);
 assert.equal(facilityOperatingRange({kind:'solar',solar:{stage:'generated'}}),null);
});
