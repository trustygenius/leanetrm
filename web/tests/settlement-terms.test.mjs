import test from 'node:test';
import assert from 'node:assert/strict';
import {availableProductsFor,formatProductList,productLabel} from '../dist/settlement-terms.js';

test('settlement-terms helpers resolve backend product labels and per-agreement subsets without hardcoded product switches',()=>{
 const labels={physical_gas:'Physical gas',gas_storage:'Gas storage'};
 assert.equal(productLabel('gas_storage',labels),'Gas storage');
 assert.equal(productLabel('physical_gas',labels),'Physical gas');
 assert.equal(productLabel('unknown_product',labels),'unknown_product');
 assert.equal(formatProductList(['physical_gas','gas_storage'],labels),'Physical gas, Gas storage');

 const directory={
  products:['physical_gas','gas_storage'],
  agreementProducts:{
   'ag-phys':['physical_gas'],
   'ag-storage':['gas_storage'],
   'ag-both':['physical_gas','gas_storage'],
  },
 };
 assert.deepEqual(availableProductsFor(directory,'ag-phys'),['physical_gas']);
 assert.deepEqual(availableProductsFor(directory,'ag-storage'),['gas_storage']);
 assert.deepEqual(availableProductsFor(directory,'ag-both'),['physical_gas','gas_storage']);
 assert.deepEqual(availableProductsFor(directory,''),['physical_gas','gas_storage']);
});
