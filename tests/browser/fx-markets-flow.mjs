// FX markets, as each person of the synthetic preview sees it. Shared by the FX workspace browser acceptance suite and
// the feature video recording.
const page="document.querySelector('#fx-markets-page')";
const seen=selector=>`!!${page}.querySelector(${JSON.stringify(selector)})?.checkVisibility()`;
const status="document.querySelector('#status').textContent";
// The synthetic market date the page is read at: without a selected snapshot the page reads today's date.
const frameOf="(async()=>{const w=await(await window.workspaceFetch('/api/workspace')).json();return w.frames.find(f=>f.at.startsWith('2020-12-18')&&w.initialFrameIds.includes(f.id)).id;})()";
// The write forms whose appearance depends on the person alone: the tab that holds each, the row to open where the form
// records against a chosen FX curve (the FX workspace check's synthetic EUR/USD curve) and the columns of the table that
// row is in, the card every reader is then shown, the button that submits the form and the permission it needs.
const forms=[
 {tab:'tables',tabName:'FX tables & converter',card:'FX spot and forward tables',save:'[data-fx="table-save"]',name:'Record or revise FX table',needs:'write market definitions'},
 {tab:'curves',tabName:'FX CIP curves & fixings',row:'.tabulator-row[data-row-key$=":fx_eur_usd"]',grid:'fx-curves-grid',gridName:'covered interest parity FX curves',columns:['Curve','Pair','Base rate curve','Quote rate curve','Spot lag','Source','Anchor / Release','Cash fixing','Latest fixing'],card:'FX EUR USD (EUR/USD) fixings',save:'[data-fx="fixing-save"]',name:'Record fixing release',needs:'import observations'},
 {tab:'defaults',tabName:'Currency discount defaults',card:'Currency discount curve defaults',save:'[data-fx="default-save"]',name:'Set currency discount default',needs:'seal market definitions'},
];
// The people of the synthetic preview, and the tabs whose form each one's role allows.
const people=[{id:'viewer',offered:[]},{id:'editor',offered:['tables','curves']},{id:'approver',offered:['defaults']}];

export async function openFxMarkets({command,wait,idle,url}){
 await command('Runtime.enable');await command('Page.enable');await command('Page.navigate',{url:url+'/'});
 await wait("document.querySelector('#nav-fx-markets')&&"+idle,30000);
}

export async function runFxMarketsFlow({evaluate,wait,click,set,persona,check,idle},step=async()=>{}){
 let synthetic=' All data shown is synthetic.';
 for(const person of people){
  await persona(person.id);
  await set('#snapshot',await evaluate(frameOf));
  await wait(idle,20000);
  await click('#nav-fx-markets');
  await wait(`!!${page}.querySelector('.fx-tab-stack')&&`+idle,20000);
  await check(`FX markets is on screen and named in the status line for the ${person.id}`,
   `!document.querySelector('#nav-fx-markets').hidden&&${seen('.fx-tab-stack')}&&${status}.startsWith('FX markets')&&document.querySelector('#error').hidden`,
   `({navigationHidden:document.querySelector('#nav-fx-markets').hidden,pageHidden:${page}.hidden,status:${status},error:document.querySelector('#error').textContent})`);
  for(const form of forms){
   const tab=`#fx-markets-page [data-fx-tab="${form.tab}"]`,offered=person.offered.includes(form.tab);
   const cards=`[...${page}.querySelectorAll('.fx-tab-stack h3')].filter(heading=>heading.checkVisibility()).map(heading=>heading.textContent)`;
   await click(tab);
   await wait(`document.querySelector(${JSON.stringify(tab)}).getAttribute('aria-selected')==='true'&&`+idle,20000);
   if(form.row){
    const row='#fx-markets-page '+form.row;
    await wait(`!!document.querySelector(${JSON.stringify(row)})&&`+idle,20000);
    const columns=`[...document.querySelector('#fx-markets-page #column-filters-${form.grid}').parentElement.querySelectorAll('.tabulator-col-title')].map(title=>title.textContent)`;
    await check(`The ${person.id} sees each column of the ${form.gridName} and its row named by the curve`,
     `!!document.querySelector(${JSON.stringify(row)})&&JSON.stringify(${columns})===${JSON.stringify(JSON.stringify(form.columns))}`,columns);
    await click(row);
   }
   await check(`The ${person.id} reads ${form.tabName} and ${offered?'is':'is not'} offered ${form.name}`,
    `${cards}.includes(${JSON.stringify(form.card)})&&${seen(form.save)}===${offered}`,cards);
   await step((offered
    ?`The ${person.id} may ${form.needs}: ${form.tabName} offers ${form.name}.`
    :`The ${person.id} may not ${form.needs}: ${form.tabName} offers no ${form.name} form.`)+synthetic,
    offered?'#fx-markets-page '+form.save:'#fx-markets-page .tab-strip');
   synthetic='';
  }
 }
}
