import test from 'node:test';
import assert from 'node:assert/strict';
import {built} from './theme-tokens.mjs';
import {browserAvailable,withBrowserPage,browserTestTimeout} from './browser-page.mjs';
import {themeAudit} from './theme-audit.mjs';

const header=built('index.html').match(/<header>.*?<\/header>/s)[0];
const page=`<link rel="stylesheet" href="/app.css"><main>${header}
  <input id="draft" value="untouched"><div id="chart"></div></main>`;
const browser={skip:!browserAvailable,timeout:browserTestTimeout};

test('all three free skins change in place, retain independent modes and update an existing chart',browser,async()=>{
 await withBrowserPage(page,async evaluate=>{
  await evaluate(`(async()=>{
   await import('/appearance.js');
   const {renderChart}=await import('/chart-view.js');
   renderChart(document.querySelector('#chart'),{title:'Test',axis:'category',unit:'USD',series:[{name:'Sample',points:[{x:'1',y:'3.21'}]}]});
   window.canvas=document.querySelector('#chart canvas');
   window.chart=(await import('/vendor/echarts.js')).getInstanceByDom(document.querySelector('.standard-chart-plot'));
   window.draft=document.querySelector('#draft'); draft.value='edited';
  })()`);
  const state=()=>evaluate(`[document.documentElement.dataset.skin, getComputedStyle(document.documentElement).colorScheme]`);
  const click=selector=>evaluate(`document.querySelector('${selector}').click()`);
  const open=()=>click('#appearance-open');
  assert.deepEqual(await state(),['daybreak','dark']);
  for(const [name,mode] of [['foundry','light'],['energy','dark'],['daybreak','dark']]){
   await open();
   await click('[data-choose-skin="'+name+'"]');
   assert.deepEqual(await state(),[name,mode]);
   await open();
   await click('[data-choose-tone="'+(mode==='dark'?'light':'dark')+'"]');
   assert.deepEqual(await state(),[name,mode==='dark'?'light':'dark']);
   assert.deepEqual(await evaluate(`${themeAudit}(document.querySelector('#appearance'),1).text`),[]);
   await click('#appearance-close');
   assert.ok(await evaluate("draft===document.querySelector('#draft')&&draft.value==='edited'&&canvas===document.querySelector('#chart canvas')&&!!canvas"));
   assert.ok(await evaluate("chart.getOption().xAxis[0].axisLabel.color===getComputedStyle(document.documentElement).getPropertyValue('--text-3').trim()"));
  }
  await open();await click('[data-choose-skin="foundry"]');
  assert.deepEqual(await state(),['foundry','dark']);
  await evaluate("window.dispatchEvent(new StorageEvent('storage',{key:'leanetrm.appearance.v1',newValue:null}))");
  assert.deepEqual(await state(),['daybreak','dark']);
 });
});
test('blocked storage keeps appearance usable for this window',browser,async()=>{
 await withBrowserPage(page,async evaluate=>{
  await evaluate(`(async()=>{Object.defineProperty(window,'localStorage',{get(){throw Error('blocked')}});await import('/appearance.js')})()`);
  await evaluate(`document.querySelector('#appearance-open').click();document.querySelector('[data-choose-skin="energy"]').click()`);
  assert.equal(await evaluate('document.documentElement.dataset.skin'),'energy');
 });
});
