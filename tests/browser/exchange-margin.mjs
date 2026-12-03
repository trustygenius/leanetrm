import {withOwnedBrowser} from './owned-browser.mjs';

if(process.argv.length!==4)throw Error('Use the owned synthetic exchange margin preview.');

const passed=await withOwnedBrowser(process.argv[2],process.argv[3],async ({command,wait,click,persona,check,shot,idle,fitsWidth,url})=>{
  await command('Runtime.enable');
  await command('Emulation.setDeviceMetricsOverride',{width:1440,height:1050,deviceScaleFactor:1,mobile:false});
  await command('Page.navigate',{url:url+'/?example=exchange#exchange-margin'});
  await wait("document.querySelectorAll('.exchange-margin-venue').length===2&&"+idle);
  await check('the viewer sees the offline lab without import controls',
    "document.querySelector('#page-title').textContent==='Settlement margin lab'&&" +
    "!document.querySelector('.exchange-margin-permission').hidden&&!document.querySelector('.exchange-margin-venue button')");
  await persona('editor');
  const button=label=>'.exchange-margin-venue button[aria-label="'+label+'"]';
  await click(button('Import original for CME'));
  await check('original CME import displays its retained estimate',
    "document.querySelector('[data-venue=cme] .exchange-margin-metric').textContent==='160XTS'&&" +
    "document.querySelector('.exchange-margin-details h3').textContent==='CME · Original'");
  await click(button('Import correction for CME'));
  await click(button('Import original for ICE'));
  await click(button('Import correction for ICE'));
  await check('both comparisons display the exact before and after estimates and changes',
    "document.querySelector('[data-venue=cme] .exchange-margin-change').textContent==='+8 XTS vs. original'&&" +
    "document.querySelector('[data-venue=ice] .exchange-margin-change').textContent==='+7.5 XTS vs. original'&&" +
    "[...document.querySelectorAll('.exchange-margin-venue meter')].map(m=>m.value).join(',')==='160,168,75,82.5'");
  await click('.exchange-margin-history-grid tbody tr:nth-child(2)');
  await check('selecting a correction shows its prior revision, cutoff and native scenario PV',
    "document.querySelector('.exchange-margin-details h3').textContent==='CME · Correction'&&" +
    "document.querySelector('.exchange-margin-evidence').textContent.includes('synthetic-original-v1')&&" +
    "document.querySelector('.exchange-margin-evidence').textContent.includes('Knowledge cutoff')&&" +
    "document.querySelector('.exchange-margin-scenarios').textContent.includes('-168 XTS')");
  await shot('exchange-margin-lab');
  await command('Page.reload');
  await wait("document.querySelectorAll('.exchange-margin-history-grid tbody tr').length===4&&"+idle);
  await command('Emulation.setDeviceMetricsOverride',{width:390,height:820,deviceScaleFactor:1,mobile:true});
  await check('reload reads the four retained revisions and the narrow layout fits',fitsWidth+
    "&&document.querySelectorAll('.exchange-margin-history-grid tbody tr').length===4&&document.querySelector('#error').hidden");
});
console.log(passed+' synthetic exchange margin browser checks passed.');
