import test from 'node:test';
import assert from 'node:assert/strict';
import {browserAvailable,withBrowserPage} from './browser-page.mjs';

const page='<link rel="stylesheet" href="/app.css"><div id="host"><label for="portfolios">Portfolios</label><select id="portfolios" multiple></select><label for="books">Books</label><select id="books" multiple></select></div>';
async function fixture(work){
 await withBrowserPage(page,async evaluate=>{
  await evaluate(`(async()=>{
   const {setupBookScopePicker}=await import('/scope-picker.js');
   window.busy=false;
   window.scope=setupBookScopePicker({books:document.getElementById('books'),portfolios:document.getElementById('portfolios'),busy:()=>busy});
   window.directory=[{id:'north',name:'North book',portfolio_id:'energy',portfolio:'Energy'},{id:'south',name:'South book',portfolio_id:'energy',portfolio:'Energy'},{id:'rates',name:'Rates book',portfolio_id:'rates-portfolio',portfolio:'Rates'}];
   scope.set(directory,{bookIds:[],portfolioIds:[]});
   window.selected=id=>Array.from(document.getElementById(id).selectedOptions,o=>o.value);
  })()`);
  await work(evaluate);
 });
}
test('searchable portfolio choices narrow the books while preserving an explicit intersection',{skip:!browserAvailable},async()=>{
 await fixture(async evaluate=>{
  await evaluate("document.querySelector('#portfolios-picker summary').click();document.querySelector('#portfolios-picker input[type=checkbox][value=energy]').click()");
  assert.deepEqual(await evaluate("selected('portfolios')"),['energy']);
  await evaluate("document.querySelector('#books-picker summary').click()");
  assert.deepEqual(await evaluate("Array.from(document.querySelectorAll('#books-picker .scope-option input'),n=>n.value)"),['north','south']);
  await evaluate("const search=document.querySelector('#books-picker input[type=search]');search.value='south';search.dispatchEvent(new Event('input',{bubbles:true}))");
  assert.deepEqual(await evaluate("Array.from(document.querySelectorAll('#books-picker .scope-option input')).filter(n=>n.checkVisibility()).map(n=>n.value)"),['south']);
  await evaluate("document.querySelector('#books-picker input[type=checkbox][value=south]').click();scope.set(directory,{bookIds:selected('books'),portfolioIds:['rates-portfolio']})");
  assert.deepEqual(await evaluate("selected('books')"),['south'],'changing portfolio choices must not silently broaden a selected book scope');
  assert.equal(await evaluate("document.querySelector('#books-picker').textContent.includes('Outside selected portfolios')"),true);
  await evaluate("document.querySelector('#books-picker [aria-label=\"Remove Energy · South book\"]').click()");
  assert.deepEqual(await evaluate("selected('books')"),[]);
 });
});
test('scope controls clear names on replacement and follow busy state',{skip:!browserAvailable},async()=>{
 await fixture(async evaluate=>{
  await evaluate("scope.set(directory,{bookIds:['north'],portfolioIds:['energy']});busy=true;scope.sync()");
  assert.equal(await evaluate("document.querySelector('#books-picker summary').getAttribute('aria-disabled')"),'true');
  await evaluate("busy=false;scope.set([],{bookIds:[],portfolioIds:[]});scope.sync()");
  assert.equal(await evaluate("document.getElementById('host').textContent.includes('North book')||document.getElementById('host').textContent.includes('Energy')"),false);
 });
});
test('refreshing the same directory keeps controls bound to the current selection',{skip:!browserAvailable},async()=>{
 await fixture(async evaluate=>{
  await evaluate("scope.set(directory,{bookIds:[],portfolioIds:[]});document.querySelector('#books-picker summary').click();document.querySelector('#books-picker input[value=north]').focus();document.querySelector('#books-picker input[value=north]').click()");
  assert.deepEqual(await evaluate("selected('books')"),['north']);
  assert.equal(await evaluate("document.activeElement.value"),'north','checkbox selection retains keyboard focus');
  await evaluate("scope.set(directory,{bookIds:['north'],portfolioIds:[]});document.querySelector('#books-picker input[value=north]').click()");
  assert.deepEqual(await evaluate("selected('books')"),[]);
  await evaluate("scope.set(directory,{bookIds:['north'],portfolioIds:[]});scope.set(directory,{bookIds:['north'],portfolioIds:[]});document.querySelector('#books-picker [aria-label=\"Remove Energy · North book\"]').click()");
  assert.deepEqual(await evaluate("selected('books')"),[]);
  await evaluate("document.querySelector('#books-picker').open=true;document.querySelector('#books-picker input[type=search]').dispatchEvent(new KeyboardEvent('keydown',{key:'Escape',bubbles:true,cancelable:true}))");
  assert.equal(await evaluate("document.querySelector('#books-picker').open"),false);
  assert.equal(await evaluate("document.activeElement===document.querySelector('#books-picker summary')"),true);
 });
});
test('equal book names in different portfolios have distinct choices, chips and summary',{skip:!browserAvailable},async()=>{
 await fixture(async evaluate=>{
  await evaluate("scope.set([{id:'north-hedge',name:'Hedge book',portfolio_id:'north',portfolio:'North'},{id:'south-hedge',name:'Hedge book',portfolio_id:'south',portfolio:'South'}],{bookIds:['north-hedge','south-hedge'],portfolioIds:[]})");
  assert.deepEqual(await evaluate("Array.from(document.querySelectorAll('#books-picker .scope-option'),n=>n.textContent)"),['North · Hedge book','South · Hedge book']);
  assert.deepEqual(await evaluate("Array.from(document.querySelectorAll('#books-picker .scope-chip>span'),n=>n.textContent)"),['North · Hedge book','South · Hedge book']);
  assert.equal(await evaluate("document.querySelector('#books-picker .scope-value').textContent"),'North · Hedge book, South · Hedge book');
 });
});

test('trade pickers search beyond the visible page, retain multiple indexes and discard a late book response',{skip:!browserAvailable},async()=>{
 const markup=['books','portfolios','stages','revisions','indexes','instrumentTypes','commodities'].map(k=>'<label><select id="blotter-'+k+'" multiple></select></label>').join('');
 await withBrowserPage(markup,async evaluate=>{
  await evaluate(`(async()=>{
   const {setupTradePickers}=await import('/trade-pickers.js');
   window.el=id=>document.getElementById('blotter-'+id);
   window.choices={indexes:Array.from({length:180},(_,i)=>({name:'Synthetic hub '+i,code:'hub_'+i})),instrumentTypes:['future'],commodities:[{name:'Gas',code:'gas'}]};
   window.requests=[];window.bookIds=[];
   window.pickers=setupTradePickers({busy:()=>false,scope:()=>({bookIds,portfolioIds:[]}),denied:()=>{},read:()=>new Promise(resolve=>requests.push(resolve))});
   window.show=()=>new Promise(resolve=>{const panel=el('indexes-picker');panel.addEventListener('toggle',resolve,{once:true});panel.open=true;});
   pickers.set({indexes:[],commodities:[],instrumentTypes:[],stages:['active']},'first');
   window.panel=el('indexes-picker');
   window.searchFor=query=>{const input=panel.querySelector('input[type=search]');input.value=query;input.dispatchEvent(new Event('input'));};
  })()`);
  assert.deepEqual(await evaluate('pickers.value().stages'),['active']);
  await evaluate("el('stages-picker').querySelector('input[value=expired]').click();el('revisions-picker').querySelector('input[value=amended]').click()");
  assert.deepEqual(await evaluate('pickers.value()'),{indexes:[],commodities:[],instrumentTypes:[],stages:['active','expired'],revisions:['amended']});
  await evaluate("el('stages-picker').querySelector('.scope-all').click();el('revisions-picker').querySelector('.scope-all').click()");
  assert.equal(await evaluate('!!pickers.value()'),false);
  assert.equal(await evaluate('requests.length'),0);
  await evaluate('show().then(()=>requests.shift()(choices))');
  assert.equal(await evaluate("panel.querySelectorAll('input[type=checkbox]').length"),60);
  assert.equal(await evaluate("el('instrumentTypes').options[0].text"),'Futures');
  await evaluate("panel.querySelector('input[value=hub_2]').click();searchFor('hub_179');panel.querySelector('input[value=hub_179]').click()");
  assert.deepEqual(await evaluate('pickers.value().indexes'),['hub_2','hub_179']);
  await evaluate("panel.querySelector('.scope-chip button').click();window.bookIds=['other'];el('books').dispatchEvent(new Event('change'))");
  assert.deepEqual(await evaluate('pickers.value().indexes'),['hub_179']);
  await evaluate("show().then(()=>{window.bookIds=[];pickers.set(pickers.value(),'first');requests.shift()(choices);})");
  assert.equal(await evaluate("panel.textContent.includes('Synthetic hub')"),false);
  assert.deepEqual(await evaluate('pickers.value().indexes'),['hub_179']);
  await evaluate("show().then(()=>requests.shift()(choices))");
  await evaluate("pickers.forgetChoices()");
  assert.equal(await evaluate("panel.textContent.includes('Synthetic hub')"),false);
  assert.deepEqual(await evaluate('pickers.value().indexes'),['hub_179']);
  await evaluate("show().then(()=>{pickers.clear();requests.shift()(choices);})");
  assert.equal(await evaluate("panel.textContent.includes('Synthetic hub')||el('indexes').options.length>0"),false);
 });
});
