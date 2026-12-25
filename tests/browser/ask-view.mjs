import {q} from './assistant-answer-flow.mjs';
import {checkAskView,openAskSettings,prepareAskView} from './ask-view-flow.mjs';

// The Ask view's acceptance suite. It enables Ask for the whole owned preview, so it runs after the suites that expect the
// workspace to open first.
export async function run(browser){
  const {command,evaluate,wait,click,set,check,idle,url}=browser,fixture=await prepareAskView(url,String(Date.now()));
  const viewport=width=>command('Emulation.setDeviceMetricsOverride',{width,height:1000,deviceScaleFactor:1,mobile:false});
  const inAsk="document.body.classList.contains('assistant-ask')",usable=selector=>`(()=>{const n=${q(selector)};return !!n.getClientRects().length&&getComputedStyle(n).visibility==='visible'&&!n.closest('[inert]');})()`;
  await command('Runtime.enable');await command('Page.enable');await viewport(1440);
  await command('Page.navigate',{url:url+'/'});await wait("document.body?.dataset.startupState==='ready'&&"+idle,30000);
  await openAskSettings(browser);
  await checkAskView(browser,fixture);

  // A contract panel covers the page on a phone and makes everything beside it inert. Under Ask it must not.
  await click('#nav-market');await wait(idle);
  await set('#snapshot',await evaluate(`[...${q('#snapshot')}.options].map(o=>o.value).find(Boolean)`));await wait(idle);
  const curve=':is(.curve-button,.market-card)[data-curve=future]';
  await click('#curve-query-run');await wait(`!!${q(curve)}&&${idle}`);await click(curve);
  await wait("!!document.querySelector('#contracts tbody tr')");await click('#contracts tbody tr:first-child');await wait(`!${q('#contract-panel')}.hidden&&${idle}`);
  await click('#ask-switch');await wait(inAsk);await viewport(700);
  await wait(`matchMedia('(max-width:760px)').matches&&${usable('#assistant-traditional')}`,5000);
  await check('narrowing the window over an open contract panel leaves Ask and its way out usable',`${inAsk}&&${usable('#assistant-question')}&&${usable('#assistant-traditional')}`);
  await click('#assistant-traditional');await wait(`!${inAsk}&&!!${q('#assistant-launcher')}.closest('[inert]')`,5000);
  await check('back in Traditional the contract panel covers the page again',usable('#contract-panel'));
  await viewport(1440);await wait(`!${q('#ask-switch')}.closest('[inert]')`);

  // An address followed while Ask is open shows what it names, also where the page behind Ask is already the one it names.
  await evaluate("location.hash='#reference/units'");await wait(`!${q('#reference-page')}.hidden&&${idle}`);
  await click('#ask-switch');await wait(inAsk);
  await evaluate("location.hash='#reference/currencies'");await wait(`!${inAsk}&&${idle}`);
  await check('an address followed in Ask opens in Traditional',`${usable('#reference-page')}&&location.hash==='#reference/currencies'`,'location.hash');
}
