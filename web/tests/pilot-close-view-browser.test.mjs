import test from 'node:test';
import assert from 'node:assert/strict';
import {readFile} from 'node:fs/promises';
import {browserAvailable,browserTestTimeout,withBrowserPage} from './browser-page.mjs';

const page=(await readFile(new URL('../src/index.html',import.meta.url),'utf8')).replace(/<script\b[^>]*>[\s\S]*?<\/script>/gi,'');
const range={minimum:1,maximum:10};
const catalog={operation:'pilot_close_v1',operationName:'Synthetic pilot close',canCreate:true,warning:'Synthetic prices only.',
 priorCloses:[],anchorFrames:[],anchorScopes:[],books:[],curves:[],sources:[],valuationPolicyChoices:[],scheduleChoices:[],
 policies:Object.fromEntries(['generator','tickBasis','parameterPolicy','frozenPolicy','membershipPolicy','calendarPolicy','closePolicy'].map(name=>[name,[]])),
 schedulePolicy:{timeZone:'UTC',misfire:'run_once',overlap:'forbid'},
 fields:{seed:range,maximumTicks:range,bumpTicks:range,timeoutSeconds:range,maximumAttempts:range}};
// The catalog's rows are versions, not conventions.
const sessions=[{code:'nyc_close',version:1,name:'NYC Close',state:'published'},{code:'nyc_close',version:2,name:'NYC Close 16:00',state:'published'},
 {code:'uk_close',version:1,name:'UK Close',state:'published'},{code:'uk_close',version:2,name:'UK Close',state:'published'},
 {code:'uk_close',version:3,name:'UK Close',state:'draft'},{code:'unpublished',version:1,name:'Unpublished close',state:'draft'}];

test('a generated or retained close offers each published close session once',{skip:!browserAvailable,timeout:browserTestTimeout},()=>withBrowserPage(page,async evaluate=>{
 await evaluate(`(async()=>{
  const {setupPilotClose}=await import('/pilot-close-view.js');
  const replies={'jobs/pilot-close/catalog':${JSON.stringify(catalog)},'close-sessions/catalog':{sessions:${JSON.stringify(sessions)}}};
  await setupPilotClose({api:async path=>{if(!(path in replies))throw Error(path);return replies[path];},act:work=>work(),busy:()=>false,pending:()=>false,
   identity:()=>'operator',instant:at=>at,zone:()=>'UTC',mutate:async()=>{}}).load();
 })()`);
 for(const id of ['pilot-close-session','pilot-close-anchor-session'])
  assert.deepEqual(await evaluate(`[...document.getElementById('${id}').options].map(o=>[o.value,o.textContent])`),
   [['','Choose…'],['nyc_close','NYC Close 16:00'],['uk_close','UK Close']],id);
}));
