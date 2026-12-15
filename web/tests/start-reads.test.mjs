import test from 'node:test';
import assert from 'node:assert/strict';
import {startReads} from '../dist/start-reads.js';

const flush=()=>new Promise(resolve=>setImmediate(resolve));
function server(){
 const asked=[];
 return {asked,api:path=>new Promise((resolve,reject)=>asked.push({path,resolve,reject}))};
}

test('every read starts at once and its answer goes to the first request for that path',async()=>{
 const {asked,api}=server(),read=startReads(api,['preferences','directory']);
 assert.deepEqual(asked.map(a=>a.path),['preferences','directory'],'both must be on their way before either is answered');
 asked[1].resolve('the directory');asked[0].resolve('the preferences');
 assert.equal(await read('preferences'),'the preferences');assert.equal(await read('directory'),'the directory');
 assert.equal(asked.length,2,'a started read is not requested again');
});

test('a later request for the same path, and a path that was not started, are requests of their own',async()=>{
 const {asked,api}=server(),read=startReads(api,['directory']);
 asked[0].resolve('first');assert.equal(await read('directory'),'first');
 const again=read('directory'),other=read('closes');
 assert.deepEqual(asked.map(a=>a.path),['directory','directory','closes']);
 asked[1].resolve('second');asked[2].resolve('closes');assert.equal(await again,'second');assert.equal(await other,'closes');
});

test('a refusal goes to whoever asks for that path, and is no error where nobody does',async()=>{
 const {asked,api}=server(),read=startReads(api,['preferences','directory']);
 asked[0].reject(Error('Synthetic refusal'));asked[1].reject(Error('Synthetic refusal nobody asks for'));
 await flush();
 await assert.rejects(read('preferences'),/^Error: Synthetic refusal$/);
});
