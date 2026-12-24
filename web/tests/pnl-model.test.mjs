import test from 'node:test';
import assert from 'node:assert/strict';
import {quietPosition} from '../dist/pnl-model.js';

test('a stated operator amount keeps its holding visible even if two charges cancel',()=>{
 const zero={amount:'0'};
 const values={cash:zero,valueMovement:zero,economicPnl:zero};
 assert.equal(quietPosition({values}),true);
 assert.equal(quietPosition({values:{...values,commissions:{amount:'-1'}}}),false);
 assert.equal(quietPosition({values:{...values,operatorSupplied:zero},
  operatorLines:[{amount:{amount:'50'}},{amount:{amount:'-50'}}]}),false);
});
