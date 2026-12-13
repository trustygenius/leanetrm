// ISO markets & nodes. Shared by the ISO FTR browser acceptance suite and the feature video recording.
const page="document.querySelector('#iso-markets-page')";
const models=`[...${page}.querySelector('[data-iso-filter=model]').options].map(o=>o.textContent)`;
const note=`${page}.querySelector('[data-iso-filter-note]')`;
const message=`${page}.querySelector('.exchange-intake-message').textContent`;

export async function openIsoMarkets({command,wait,click,persona,idle,url}){
 await command('Runtime.enable');await command('Page.enable');await command('Page.navigate',{url:url+'/'});
 await wait("document.querySelector('#nav-iso-markets')&&"+idle,30000);
 await persona('editor');
 await click('#nav-iso-markets');
 await wait(`!${page}.hidden&&${page}.querySelectorAll('.facility-tile').length===6&&`+idle,20000);
}

async function registerModel({set,submit,wait,idle},market,code){
 const form='#iso-markets-page [data-iso-form="network-model"]';
 await set(form+' [data-iso-field="market"]',market);
 await set(form+' [data-iso-field="model-code"]',code);
 await set(form+' [data-iso-field="effective-from"]','2026-08-01');
 await set(form+' [data-iso-field="source"]','iso_feed');
 await submit(form);
 await wait(`${message}==='Network model saved.'&&${models}.some(t=>t.includes(${JSON.stringify(code)}))&&`+idle,20000);
}

export async function runIsoMarketsUiFlow(browser,step=async()=>{}){
 const {evaluate,wait,click,set,check,idle}=browser;
 await check('ISO summary tiles show each label above its count',
  `(()=>{const tile=${page}.querySelector('.facility-tile');const label=tile.querySelector('.facility-tile-label'),value=tile.querySelector('.facility-tile-value');
    return label.textContent==='ISO markets'&&Number(value.textContent)>=3&&value.getBoundingClientRect().top>=label.getBoundingClientRect().bottom-1;})()`,
  `[...${page}.querySelectorAll('.facility-tile')].map(t=>t.textContent)`);
 await step('ISO markets & nodes shows each summary count under its label. All data shown is synthetic.','#iso-markets-page .exchange-intake-tiles');

 await click('[data-iso-tab="nodes"]');
 await wait(`!!${page}.querySelector('[data-iso-form="network-model"]')&&`+idle,20000);
 await step('Register an August network model for PJM and for ERCOT.','#iso-markets-page [data-iso-form="network-model"]');
 await registerModel(browser,'pjm','PJM_2026_M08');
 await registerModel(browser,'ercot','ERCOT_2026_M08');
 await check('Saving a network model keeps its confirmation visible and lists the model',
  `${message}==='Network model saved.'&&${models}.some(t=>t.endsWith(' · PJM_2026_M08'))&&${models}.some(t=>t.endsWith(' · ERCOT_2026_M08'))`,models);
 await step('Both models are saved; with no market chosen the filter offers every market’s models.','#iso-markets-page [data-iso-filter=model]');

 await set('#iso-markets-page [data-iso-filter=iso]','pjm');
 await wait(`${page}.querySelector('[data-iso-filter=iso]').value==='pjm'&&!${note}.hidden&&`+idle,20000);
 await check('Choosing PJM applies the filter at once and offers only PJM network models',
  `(()=>{const m=${models};return m[0]==='All network models'&&m.includes('PJM_2026_M08')&&!m.some(t=>t.includes('ERCOT'))&&${note}.textContent.includes('PJM')&&document.querySelector('#error').hidden;})()`,models);
 await evaluate(`${page}.querySelector('[data-iso-filter=model]').scrollIntoView({block:'center'})`);
 await step('Choosing PJM filters at once: only PJM network models are offered, and a note says every tab shows PJM only.','#iso-markets-page [data-iso-filter=model]');

 await set('#iso-markets-page [data-iso-filter=iso]','ercot');
 await wait(`${page}.querySelector('[data-iso-filter=iso]').value==='ercot'&&${models}.includes('ERCOT_2026_M08')&&`+idle,20000);
 await check('Switching to ERCOT replaces the network model choices',`!${models}.some(t=>t.includes('PJM'))`,models);
 await step('Switching to ERCOT replaces the network model choices.','#iso-markets-page [data-iso-filter=model]');

 await set('#iso-markets-page [data-iso-filter=iso]','');
 await wait(`${note}.hidden&&${models}.some(t=>t.startsWith('PJM'))&&`+idle,20000);
 await check('Returning to all markets clears the filter note and offers every model again',
  `${models}.some(t=>t.startsWith('ERCOT'))&&document.querySelector('#error').hidden`,models);
 await step('All ISO markets restores every model and removes the filter note.','#iso-markets-page .exchange-intake-tiles');
}
