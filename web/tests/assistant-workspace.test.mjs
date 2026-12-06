import test from 'node:test';
import assert from 'node:assert/strict';
import {aiTabs} from '../dist/agent-settings.js';
import {grantPhrase} from '../dist/agent-grants.js';
import {promptRequest} from '../dist/page-prompts.js';
import {settingsRequest,operationLabel} from '../dist/page-settings.js';
import {newPreferences,parsePreferences} from '../dist/preferences.js';

test('prompt administration is separately delegable',()=>{
  assert.deepEqual(aiTabs(['ManageAssistantPrompts']),['prompts']);
  assert.match(grantPhrase(['ReadMarketData','UseAssistantWorkspace']),/approval/);
  assert.deepEqual(promptRequest('curves',3,'Ask about missing choices.'),{page:'curves',expectedVersion:3,instructions:'Ask about missing choices.'});
  assert.throws(()=>promptRequest('',0,'text'));
  assert.throws(()=>promptRequest('curves',-1,'text'));
});

test('minimizing the assistant keeps it available and remembers its compact layout',()=>{
  const initial=newPreferences('UTC');
  assert.equal(initial.assistantMinimized,false);
  const minimized=parsePreferences(JSON.stringify({...initial,assistantMinimized:true}));
  assert.equal(minimized.assistantMinimized,true);
  assert.equal(minimized.assistantHidden,false);
  assert.throws(()=>parsePreferences(JSON.stringify({...initial,assistantMinimized:'yes'})));
});

test('history search requires a saved boolean opt-in and older profiles start unchecked',()=>{
  const initial=newPreferences('UTC');
  assert.equal(initial.assistantSearchHistory,false);
  const {assistantSearchHistory,...older}=initial;
  assert.equal(parsePreferences(JSON.stringify(older)).assistantSearchHistory,false);
  assert.equal(parsePreferences(JSON.stringify({...initial,assistantSearchHistory:true})).assistantSearchHistory,true);
  for(const value of [null,'true',1,{},[]])assert.throws(()=>parsePreferences(JSON.stringify({...initial,assistantSearchHistory:value})));
});

test('a settings save keeps only the choices made',()=>{
  assert.deepEqual(settingsRequest('options',2,{page:'allow',reads:undefined,tools:{navigate:'deny',read_trades:''},operations:{}}),
    {scope:'options',expectedVersion:2,settings:{page:'allow',tools:{navigate:'deny'}}});
  assert.throws(()=>settingsRequest('',0,{}));
  assert.throws(()=>settingsRequest('application',-1,{}));
});

test('settings rows name operations in words, keeping the identity as the saved value',()=>{
  assert.equal(operationLabel('vol-surfaces.read_v1'),'Vol surfaces read');
  assert.equal(operationLabel('portfolio.risk.jobs.id.cancel_v1'),'Portfolio risk jobs by id cancel');
  assert.equal(operationLabel('swaps.book_command_v1'),'Swaps book');
});
