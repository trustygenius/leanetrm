import {openStorageContract} from './gas-storage-extrinsic-flow.mjs';

export async function openStorageActivity(browser){
 const {rowKey,readContract}=await openStorageContract(browser,{width:1440,height:1000},'activity');
 const {evaluate,wait,click,idle}=browser;
 const row='#desk-positions [data-row-key='+JSON.stringify(rowKey)+']';
 await evaluate(`document.querySelector(${JSON.stringify(row+' .desk-reference')}).click()`);
 await wait("!!document.querySelector('#storage-activity-open')&&"+idle,30000);
 await click('#blotter-dock [data-maximize=details]');
 await click('#storage-activity-open');
 await wait("!!document.querySelector('#storage-edit')",20000);
 return readContract;
}

export async function runStorageActivity(browser,step=async()=>{},readContract){
 const {click,set,wait,check}=browser;
 const shown=selector=>wait(`!!document.querySelector(${JSON.stringify(selector)})`,20000);
 const status=text=>wait(`document.querySelector('#storage-message')?.textContent.includes(${JSON.stringify(text)})`,20000);
 const month='#storage-months [data-row-key="2021-01-01"]';
 async function post(amount,reason){
  await click('#storage-monthly');
  await shown(month);
  await click(month);
  await shown('#storage-confirm');
  await check('the selected month shows the exact reviewed amount',
   `document.getElementById('storage-net').textContent.includes(${JSON.stringify(amount)})`,
   "document.getElementById('storage-activity').innerText");
  await set('#storage-post-evidence',reason);
  await click('#storage-confirm');
  await step('Check the signed net and booked payment date before posting.','#storage-review');
  await click('#storage-post');
  await status('Posted');
 }
 await click('#storage-edit');
 await set('#storage-basis','gas_storage_all_in_statement_v1');
 await set('#storage-opening','50000');
 for(const [index,values] of [['0',['1000','0','50990','3','']],['1',['0','990','50000','','4']],['2',['0','0','50000','','']]]){
  for(const [i,name] of ['in','out','close','buy','sell'].entries())if(values[i])await set('#storage-'+name+'-'+index,values[i]);
 }
 await set('#storage-actual-evidence','January operator statement');
 await step('Enter three completed gas days and their all-in prices. Idle flows are explicit zeros.','#storage-activity');
 await click('#storage-preview');
 await shown('#storage-record:not(:disabled)');
 await step('Reconcile reported inventory with fuel and the booked plan.','#storage-comparison');
 await click('#storage-record');
 await status('Recorded');
 await step('The first revision keeps daily quantities and reported closes.','#storage-activity');
 if(readContract){
  const held=await readContract();
  if(held.position.unavailableReason!=='gas_storage_matured'||held.path?.[0].injection!=='1000'||held.path?.[1].withdrawal!=='990')
   throw Error('The completed storage path must show the measured flows and no remaining forward value.');
 }
 await post('440.1','January cash review');
 await step('The monthly obligation is on file. Its source is the first statement.','#storage-activity');
 await click('#storage-statement');
 await click('#storage-edit');
 await set('#storage-buy-0','3.01');
 await set('#storage-actual-evidence','Corrected injection price');
 await click('#storage-preview');
 await shown('#storage-record:not(:disabled)');
 await click('#storage-record');
 await status('Recorded');
 await click('#storage-monthly');
 await shown(month);
 await check('corrected prices require a separate review', "document.querySelector('#storage-months').innerText.includes('Review')","document.querySelector('#storage-months').innerText");
 await step('The corrected statement leaves the prior posting in force until review.','#storage-activity');
 await post('430.1','Approve the price correction');
 await check('one cent on 1,000 units produces a signed change of −10',
  "document.querySelector('#storage-message').textContent.includes('-10')","document.querySelector('#storage-message').innerText");
 await click('#storage-history');
 await shown('#storage-events [data-row-key]');
 await check('the original and revised obligations remain visible',
  "['440.1','430.1'].every(x=>document.querySelector('#storage-events').innerText.includes(x))",
  "document.querySelector('#storage-events').innerText");
 await step('The history preserves both statements and the signed adjustment.','#storage-activity');
 console.log('PASS storage workbench recorded, posted and corrected through the Blotter');
}
