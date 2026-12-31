import test from 'node:test';
import assert from 'node:assert/strict';
import {deliveryMarkets} from '../dist/ppa-components.js';

const priced=[{location:'hub',market:'DA'},{location:'hub',market:'RT'},{location:'zone',market:'RT'}];
const both=[{value:'DA',label:'Day-ahead'},{value:'RT',label:'Real-time'}];
const open={value:'not_stated',label:'Not stated in the contract'};

test('a delivery names a market its location has a price for, or says it names none',()=>{
 assert.deepEqual(deliveryMarkets(priced,'hub'),[...both,open]);
 assert.deepEqual(deliveryMarkets(priced,'zone'),[both[1],open]);
});
test('the market is not asked for where the location has no price of its own',()=>{
 assert.deepEqual(deliveryMarkets(priced,'unpriced'),[]);
 assert.deepEqual(deliveryMarkets(priced,''),[]);
 assert.deepEqual(deliveryMarkets([],'hub',{location:'hub'}),[]);
});
test('an amendment offers the market its delivery is booked on, at the same location only',()=>{
 assert.deepEqual(deliveryMarkets([],'hub',{location:'hub',market:'RT'}),[both[1],open]);
 assert.deepEqual(deliveryMarkets(priced,'zone',{location:'zone',market:'DA'}),[both[1],both[0],open]);
 assert.deepEqual(deliveryMarkets(priced,'zone',{location:'hub',market:'DA'}),[both[1],open]);
});
