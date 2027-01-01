import {openPositions} from './blotter-query.mjs';
import {openPhysicalTrade,openTradeDeliveries,selectDeliveryFrame} from './physical-operations-grid.mjs';

const q=JSON.stringify;
const panel='#crude-store-workspace';
const field=name=>`#crude-operation-${name}`;
// The table row whose first cell is this label, in any of the trade's ledgers.
const balance=(label,value)=>`[...document.querySelectorAll('#crude-operation-ledger tbody tr')].some(r=>r.cells[0]?.textContent===${q(label)}&&r.cells[1]?.textContent===${q(value)})`;

// Books a synthetic purchase of 1,000 barrels and records that 700 arrived. Its delivery window has ended at the close shown, so
// 300 barrels never moved. The steps on screen begin with what the desk then has to decide.
export async function prepareCrudeStore(actions,booking){
 const {evaluate}=actions;
 return evaluate(`(async()=>{
  const token=(await(await window.workspaceFetch('/api/bootstrap')).json()).csrfToken;
  const post=async(path,body)=>{const r=await window.workspaceFetch('/api/'+path,{method:'POST',headers:{'Content-Type':'application/json','X-Preview-CSRF':token},body:JSON.stringify(body)});if(!r.ok)throw Error(path+': '+await r.text());return r.json();};
  const workspace=await(await window.workspaceFetch('/api/workspace')).json();
  const frame=at=>workspace.frames.find(f=>workspace.initialFrameIds.includes(f.id)&&f.at.startsWith(at)).id;
  const entry={snapshotId:frame('2020-12-18'),convention:'physical_crude_fixed_volume_v1',knowledgeMode:'current'};
  const trade=(await post('crude/book',{...entry,...${q(booking)},operationId:crypto.randomUUID(),direction:'receive',considerationDirection:'pay',quantity:'1000',fixedPrice:'70',
   deliveryFrom:'2021-01-04T09:00:00Z',deliveryTo:'2021-01-05T09:00:00Z',paymentAt:'2021-02-02T00:00:00Z',handlingFee:null,handlingFeeDirection:null,handlingFeePaymentAt:null,feeCalendarPolicy:null})).tradeId;
  const context={...entry,snapshotId:frame('2021-01-15T08:')},state=await post('crude/operations/read',{context,tradeId:trade});
  await post('crude/operations/receipt',{context,tradeId:trade,expectedRevision:state.head.revision,expectedVersion:state.version,operationId:crypto.randomUUID(),businessKey:'store-flow-receipt',
   profile:'physical_crude_receipt_cash_v1',effectiveAt:'2021-01-04T12:00:00Z',evidence:'Synthetic certified receipt',quantity:'700',titleTransferred:true,disposition:'owned_inventory',saleTradeId:null,saleRevision:null});
  return trade;})()`);
}

// The Blotter row of one trade, with its details open. The grid draws only the rows in view, so it is scrolled to the trade.
async function openBlotterTrade({evaluate,wait,click,set,idle},trade){
 await openPositions(click,wait,60000);
 await wait(`!!document.querySelector('#desk-positions .tabulator-row[data-row-key]')&&document.querySelector('#futures-page').dataset.pricingState==='complete'&&${idle}`,60000);
 await set('#blotter-row-group','');await wait(idle,60000);
 await evaluate(`(async()=>{
  const view=document.querySelector('#desk-positions .tabulator-tableholder'),drawn=()=>new Promise(r=>requestAnimationFrame(()=>requestAnimationFrame(r)));
  view.scrollTop=0;await drawn();
  for(let i=0;i<120;i++){
   const row=[...view.querySelectorAll('.tabulator-row[data-row-key]')].find(r=>r.dataset.rowKey.includes(${q(trade)}));
   if(row){row.click();return;}
   const before=view.scrollTop;view.scrollTop+=Math.max(80,view.clientHeight*.8);await drawn();if(view.scrollTop===before)break;
  }
  throw Error('The Blotter does not show the trade.');})()`);
 await wait(`document.querySelector('#position-details').textContent.includes('Delivery progress and value')&&${idle}`,60000);
}

// One line of the trade's details, by its label.
const part=(label,value)=>`[...document.querySelectorAll('#position-details dt')].some(t=>t.textContent===${q(label)}&&t.nextElementSibling?.textContent===${q(value)})`;

// The same, for an amount of money, however its separators and decimals are shown; the barrels in the tank, which may hold other
// trades' barrels too; and the trade's own row in the Blotter.
const money=(root,label,value)=>`[...document.querySelectorAll('${root} dt')].some(t=>{const [amount,...unit]=(t.nextElementSibling?.textContent??'').replaceAll(',','').split(' ');return t.textContent===${q(label)}&&Number(amount)===${value}&&unit.join(' ')==='USD';})`;
const stored=`Number([...document.querySelectorAll('${panel} [data-store=preview] dt')].find(t=>t.textContent==='Barrels in store')?.nextElementSibling.textContent.split(' ')[0])`;
const row=trade=>`([...document.querySelectorAll('#desk-positions .tabulator-row[data-row-key]')].find(r=>r.dataset.rowKey.includes(${q(trade)}))?.textContent??'')`;

/** Barrels in store have no value until somebody names their price, and barrels that never arrived are released. */
export async function runCrudeStoreFlow(actions,trade,{step=async()=>{},incomplete=async()=>{}}={}){
 const {evaluate,wait,click,set,submit,persona,check,shot,idle,fitsWidth}=actions;
 const details="document.querySelector('#position-details').textContent";
 await selectDeliveryFrame(actions,'2021-01-15T08:');
 await openBlotterTrade(actions,trade);
 await check('a started crude trade says why it has no value',`${details}.includes('No price chosen for the barrels in store')&&${details}.includes('700')`,details);
 await step('700 of 1,000 barrels arrived. The trade has no value until their price is chosen.','#position-details');

 const openStore=async()=>{
  await click('#nav-facilities-crude',60000);await wait(idle,60000);
  await click('[data-facilities-view="crude-store"]',60000);
  await wait(`!!document.querySelector('${panel} [data-store=places] .tabulator-row[data-row-key]')&&${idle}`,60000);
  await check('the store lists its barrels by book, grade and tank without a price',`document.querySelector('${panel} [data-store=places]').textContent.includes('No price chosen')`,`document.querySelector('${panel}').textContent`);
  await evaluate(`[...document.querySelectorAll('${panel} [data-store=places] .tabulator-row[data-row-key]')].find(r=>r.textContent.includes('No price chosen')).click()`);
  await wait(`!document.querySelector('${panel} [data-store=detail]').hidden&&${idle}`);
 };
 await openStore();
 await check('a trader reads the barrels but may not choose the price that values them',`document.querySelector('${panel} [data-store=form]').getClientRects().length===0&&document.querySelector('${panel} [data-store=reader]').textContent.includes('permission to run valuations')`,`document.querySelector('${panel}').textContent`);
 await step('A trader sees the barrels in store. Choosing their price needs the valuation permission.',`${panel} [data-store=places]`);
 // Each user leaves from the Blotter, the page they come back to.
 const become=async who=>{await openPositions(click,wait,60000);await wait(idle,60000);await persona(who);await wait(`!document.querySelector('#profile-dialog').open&&${idle}`,60000);await selectDeliveryFrame(actions,'2021-01-15T08:');};
 await become('risk');await openStore();
 await check('a price is never chosen for the desk',`document.querySelector('${panel} select[name=contract]').getClientRects().length>0&&document.querySelector('${panel} select[name=contract]').value===''&&document.querySelector('${panel} [data-store=record]').disabled`);
 await set(`${panel} select[name=contract]`,await evaluate(`[...document.querySelector('${panel} select[name=contract]').options].find(o=>o.textContent.includes('Jan 2021')).value`));
 await set(`${panel} input[name=effectiveAt]`,'2021-01-05T09:00:00');
 await set(`${panel} input[name=evidence]`,'Synthetic desk decision');
 await submit(`${panel} [data-store=form]`);
 await wait(`!document.querySelector('${panel} [data-store=record]').disabled&&${idle}`,60000);
 await check('the preview states the barrels and their value at the chosen price',`${money(`${panel} [data-store=preview]`,'Value at the new price',`80*${stored}`)}&&${stored}>=700`,`document.querySelector('${panel} [data-store=preview]').textContent`);
 await step('The preview shows the value at the chosen published price.',`${panel} [data-store=preview]`);
 await click(`${panel} [data-store=record]`,60000);
 await wait(`document.querySelector('${panel} [data-store=message]').textContent==='Price recorded.'&&${idle}`,60000);
 await check('the store then has a price, its expiry and a history',`!document.querySelector('${panel} [data-store=places]').textContent.includes('No price chosen')&&/Until .*UTC/.test(document.querySelector('${panel} [data-store=places]').textContent)&&/[0-9],[0-9]{3}[.][0-9]/.test(document.querySelector('${panel} [data-store=places]').textContent)`,`document.querySelector('${panel}').textContent`);
 await check('the store fits the viewport',fitsWidth);await shot?.('crude-store');

 await become('trader');await openBlotterTrade(actions,trade);
 await check('the trade now has a value, and names the barrels it cannot value',`${money('#position-details','Barrels in store',56000)}&&${money('#position-details','Unpaid cash on accepted barrels',-49000)}&&${details}.includes('The delivery window has ended with barrels undelivered')&&/7,000/.test(${row(trade)})&&${row(trade)}.includes('incomplete: undelivered barrels are not valued')`,`${details}+${row(trade)}`);
 await step('The trade has a value again. 300 barrels never arrived, so it is marked incomplete.','#position-details');
 await incomplete();

 await openTradeDeliveries(actions,'crude');await openPhysicalTrade(actions,trade);
 await wait(`!document.querySelector('#physical-operations-tabs-delivery').disabled&&${idle}`);await click('#physical-operations-tabs-delivery');
 await wait(`document.querySelector('${field('kind')}').getClientRects().length>0&&${idle}`);
 await set(field('kind'),'receipt');
 await check('a receipt after the window asks for the agreement to accept it late',`document.querySelector('${field('late')}').getClientRects().length>0`);
 await set(field('kind'),'release');await set(field('profile'),'physical_crude_receipt_cash_v1');
 await set(field('businessKey'),'store-flow-release');await set(field('effectiveAt'),'2021-01-06T09:00:00');await set(field('evidence'),'Synthetic signed release');
 await check('a release asks for the volume released',`document.querySelector('label[for="crude-operation-quantity"]').textContent==='Released standard volume'`);
 await set(field('quantity'),'300');await set(field('releaseTerms'),'crude_release_without_compensation_v1');
 await step('Both sides agreed to release the 300 barrels without compensation.','#crude-operation-form');
 await submit('#crude-operation-form');await wait(idle,60000);
 await check('the release ends the obligation for the missing barrels',balance('Released','300')+'&&'+balance('Remaining contract','0'),"document.querySelector('#crude-operations').textContent");

 await openBlotterTrade(actions,trade);
 await check('the released barrels no longer make the value incomplete',`!${details}.includes('The delivery window has ended')&&${part('Released','300 bbl (42 US gal)')}&&${part('Still to be delivered','0 bbl (42 US gal)')}&&${money('#position-details','Barrels in store',56000)}&&/7,000/.test(${row(trade)})&&!${row(trade)}.includes('incomplete')`,`${details}+${row(trade)}`);
 await step('Every barrel is accounted for, and the value is complete.','#position-details');
}
