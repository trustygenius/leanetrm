// FX markets, as each person of the synthetic preview sees it. Shared by the FX workspace browser acceptance suite and
// the feature video recording.
const page="document.querySelector('#fx-markets-page')";
const seen=selector=>`!!${page}.querySelector(${JSON.stringify(selector)})?.checkVisibility()`;
const status="document.querySelector('#status').textContent";
// The view of the selected tab, drawn once the page has read its workspace.
const view='[data-fx="tab-view"]';
// The synthetic market date the page is read at: without a selected snapshot the page asks for one (D646).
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
// What a reader sees of each tab on screen: whether it is the selected one, and its colour, background, underline,
// weight and outline. Exactly one tab is selected, it alone looks different, and the others all look alike.
const tabLooks=`[...${page}.querySelectorAll('[role=tab]')].filter(tab=>tab.checkVisibility()).map(tab=>{const s=getComputedStyle(tab);return{tab:tab.textContent,selected:tab.getAttribute('aria-selected')==='true',look:[s.color,s.backgroundColor,s.borderBottomColor,s.borderBottomStyle,s.borderBottomWidth,s.fontWeight,s.textDecorationLine,s.boxShadow,s.outlineStyle].join(' ')};})`;
const oneTabMarked=`(tabs=>{const chosen=tabs.filter(t=>t.selected),others=tabs.filter(t=>!t.selected);return chosen.length===1&&others.length>0&&others.every(t=>t.look===others[0].look&&t.look!==chosen[0].look);})(${tabLooks})`;
// The widths every tab must fit without the page scrolling sideways.
const widths=[{name:'desktop',width:1440,height:1000,mobile:false},{name:'tablet',width:768,height:1024,mobile:false},{name:'phone',width:390,height:844,mobile:true}];
const overflowing=`[...${page}.querySelectorAll('*')].filter(n=>n.checkVisibility()&&n.getBoundingClientRect().right>document.documentElement.clientWidth+1).slice(0,8).map(n=>({tag:n.tagName,class:String(n.className),right:Math.round(n.getBoundingClientRect().right)}))`;

export async function openFxMarkets({command,wait,idle,url}){
 await command('Runtime.enable');await command('Page.enable');await command('Page.navigate',{url:url+'/'});
 await wait("document.querySelector('#nav-fx-markets')&&"+idle,30000);
}

// Opens FX markets as the person, read at the synthetic market date.
async function showFxMarketsAs({evaluate,wait,click,set,persona,idle},person){
 await persona(person);
 await set('#snapshot',await evaluate(frameOf));
 await wait(idle,20000);
 await click('#nav-fx-markets');
 await wait(`!!${page}.querySelector('${view} section')&&`+idle,20000);
}

// Chooses a tab and waits until the page has drawn it.
async function chooseTab({wait,click,idle},tab){
 const selector=`#fx-markets-page [data-fx-tab="${tab}"]`;
 await click(selector);
 await wait(`document.querySelector(${JSON.stringify(selector)}).getAttribute('aria-selected')==='true'&&`+idle,20000);
}

const note=`${page}.querySelector('.fx-note')?.textContent`;
const readOnly='This view is read-only. Return to working data to record FX tables, fixings or currency discount defaults.';
const tableForm='[data-fx="table-save"]';

export async function runFxMarketsFlow(actions,step=async()=>{}){
 const {check,wait,click,set,persona,evaluate,idle}=actions;
 let synthetic=' All data shown is synthetic.';
 // A read names its market date: with no market close chosen the page asks for one instead of reading the server's date.
 await persona('viewer');
 await set('#snapshot','');
 await wait(idle,20000);
 await click('#nav-fx-markets');
 await wait(`!!${page}.querySelector('.fx-note')&&`+idle,20000);
 await check('With no market close chosen FX markets asks for one and shows no error',
  `${note}==='Choose a market close in the header to read FX markets.'&&!${page}.querySelector('${view} section')&&document.querySelector('#error').hidden`,
  `({note:${note},error:document.querySelector('#error').textContent})`);
 await step('With no market close chosen, FX markets asks for one.'+synthetic,'#fx-markets-page');
 synthetic='';
 for(const person of people){
  await showFxMarketsAs(actions,person.id);
  await check(`FX markets is on screen and named in the status line for the ${person.id}`,
   `!document.querySelector('#nav-fx-markets').hidden&&${seen(view)}&&${status}.startsWith('FX markets')&&document.querySelector('#error').hidden`,
   `({navigationHidden:document.querySelector('#nav-fx-markets').hidden,pageHidden:${page}.hidden,status:${status},error:document.querySelector('#error').textContent})`);
  for(const form of forms){
   const offered=person.offered.includes(form.tab);
   const cards=`[...${page}.querySelectorAll('${view} :is(h3,h4)')].filter(heading=>heading.checkVisibility()).map(heading=>heading.textContent)`;
   await chooseTab(actions,form.tab);
   await check(`${form.tabName} is the one tab shown as selected for the ${person.id}`,oneTabMarked,tabLooks);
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
    offered?'#fx-markets-page '+form.save:'#fx-markets-page [role=tablist]');
   synthetic='';
  }
 }
 // A historical view replays the market context selected in the header: it is read-only, whatever the person holds.
 await showFxMarketsAs(actions,'editor');
 await evaluate("document.querySelector('#as-of-context').open=true");
 await set('#date-context-on','2020-12-18');
 await wait(idle,20000);
 await click('#date-context-latest');
 await click('#apply-view-context',60000);
 await wait(`document.querySelector('#workspace-mode-label').textContent.startsWith('Historical view')&&!!${page}.querySelector('${view} section')&&`+idle,60000);
 await chooseTab(actions,'tables');
 await check('In a historical view the editor reads FX markets, is told it is read-only and is offered no FX table form',
  `${note}===${JSON.stringify(readOnly)}&&${seen(view)}&&!${page}.querySelector(${JSON.stringify(tableForm)})&&document.querySelector('#error').hidden`,
  `({note:${note},form:!!${page}.querySelector(${JSON.stringify(tableForm)}),mode:document.querySelector('#workspace-mode-label').textContent,error:document.querySelector('#error').textContent})`);
 await step('In a historical view FX markets is read-only: the editor is offered no form until they return to working data.','#fx-markets-page .fx-note');
 await click('#current-view-context',60000);
 await wait(`document.querySelector('#workspace-mode-label').textContent.startsWith('Working data')&&`+idle,60000);
 await showFxMarketsAs(actions,'editor');
 await chooseTab(actions,'tables');
 await check('Back in working data the editor is offered Record or revise FX table again',
  `${seen(tableForm)}&&!${page}.querySelector('.fx-note')&&document.querySelector('#error').hidden`,`({note:${note}})`);
}

// Every tab, with each form the preview offers, fits desktop, tablet and phone widths. The editor is offered the FX
// table and fixing forms and the approver the discount-default form. Not recorded: the feature video keeps one
// desktop size.
export async function checkFxMarketsWidths(actions){
 const {command,evaluate,check,fitsWidth}=actions;
 for(const person of people.filter(p=>p.offered.length)){
  await command('Emulation.clearDeviceMetricsOverride');
  await showFxMarketsAs(actions,person.id);
  const tabs=await evaluate(`[...${page}.querySelectorAll('[data-fx-tab]')].map(tab=>[tab.dataset.fxTab,tab.textContent])`);
  for(const size of widths){
   await command('Emulation.setDeviceMetricsOverride',{width:size.width,height:size.height,deviceScaleFactor:1,mobile:size.mobile});
   for(const [tab,tabName] of tabs){
    await chooseTab(actions,tab);
    await check(`For the ${person.id}, ${tabName} fits a ${size.name} width of ${size.width} pixels`,fitsWidth,overflowing);
   }
  }
 }
 await command('Emulation.clearDeviceMetricsOverride');
}
