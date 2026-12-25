import {agentAdministrator,finished,latest,panelActions,q,scriptedProvider,shown} from './assistant-answer-flow.mjs';

// Ask (docs/ask-view.md): an administrator enables it, a trader signs in to it, asks a suggested question, follows a target into
// Traditional and has a choice of view kept. The Ask view's acceptance suite and the feature video share these actions and
// assertions.
const suggested=['What does this page show?','Where are the date schedules?'];
const inAsk="document.body.classList.contains('assistant-ask')";

/** An agent the synthetic trader already allows, so that the flow is about the view. */
export async function prepareAskView(url,stamp){
  const {side,create,publish}=await agentAdministrator(url,{login:'synthetic_ask_manager_'+stamp,key:'synthetic-ask-view-fixture-'+stamp,identifier:'synthetic-ask-model-'+stamp,displayName:'Synthetic model'});
  const agent=await publish(await create('Desk guide '+stamp),['read_current_page','read_market_data','navigate']);
  await side.call('profile',{profile:'trader'});
  await side.call('assistant/grants/grant',{operationId:crypto.randomUUID(),agentId:agent.id,version:agent.publishedVersion});
  return {choice:`${agent.id}:${agent.publishedVersion}`};
}

export async function openAskSettings({persona,click,wait,idle}){
  await persona('admin');await click('#nav-ai');await click('#ai-tab-prompts');await wait(`${idle}&&${q('#ask-setting-version')}.textContent!==''`);
}

export async function checkAskView({command,evaluate,wait,click,set,submit,persona,check,idle,provider},{choice},step=async()=>{}){
  const {script}=scriptedProvider(provider),{press}=panelActions({evaluate,set,wait});
  const reload=async()=>{const before=await evaluate('performance.timeOrigin');await command('Page.reload');await wait(`performance.timeOrigin!==${before}&&document.body?.dataset.startupState==='ready'&&${idle}`,30000);};
  const visible=selector=>`(()=>{const n=${q(selector)};return !!n.getClientRects().length&&getComputedStyle(n).visibility==='visible';})()`;

  await check('Ask is not enabled until an administrator enables it',`${q('#ask-setting-version')}.textContent==='Ask is not enabled in this workspace, and no setting is saved.'&&!${q('#ask-setting-enabled')}.checked`);
  await click('#ask-setting-enabled');await set('#ask-setting-questions',suggested.join('\n')+'\n');
  await step('An administrator enables Ask and enters two suggested questions, one on each line.','#ask-setting-form');
  await submit('#ask-setting-form');await wait(`${q('#ask-setting-status')}.textContent==='Ask settings saved.'&&${idle}`);
  await check('the saved setting names its version and who saved it',`${q('#ask-setting-version')}.textContent.startsWith('Version 1, saved by ')`,`${q('#ask-setting-version')}.textContent`);

  await persona('trader');await wait(inAsk);
  await check('Ask opens first after sign-in, with the dates in the top bar and nothing of the page or the navigation',
    `${visible('#ask-title')}&&${visible('#context-toolbar')}&&!${visible('#page-title')}&&!${visible('#nav-futures')}&&${q('#ask-switch')}.textContent==='Traditional'&&${q('#assistant-panel')}.getBoundingClientRect().left===0`);
  await check('the workspace’s questions are offered in order',`JSON.stringify([...${q('#assistant-suggestions')}.querySelectorAll('button')].map(b=>b.textContent))===${JSON.stringify(JSON.stringify(suggested))}`);
  await step('The trader signs in. Ask opens first, with the market dates still in the top bar.','#assistant-suggestions');

  await set('#assistant-agent',choice);
  await evaluate(`[...${q('#assistant-suggestions')}.querySelectorAll('button')].at(-1).click()`);
  await check('a suggested question fills the question box and is not sent',`${q('#assistant-question')}.value===${JSON.stringify(suggested[1])}&&!${latest}&&!${q('#assistant-send')}.disabled`);
  await step('A suggested question fills the box. It can be changed before it is sent.','#assistant-composer');
  const behind=await evaluate(`${q('#page-title')}.textContent`);
  await script({tools:[['toolu_ask_01','navigate',{page:'schedules',target:null}]]},{text:'Date schedules are on the Schedules page.'});
  await submit('#assistant-composer');await wait(finished);
  await check('a target waits in Ask as Open in Traditional, and the page behind does not move',
    `${inAsk}&&[...${latest}.querySelectorAll('.assistant-target button')].map(b=>b.textContent).join()==='Open in Traditional'&&${q('#page-title')}.textContent===${JSON.stringify(behind)}`,`${latest}.textContent`);
  await step('A scripted stand-in answers, not a real model. The page it names waits for the trader.','#assistant-turns > li:last-child .assistant-target');
  await press('Open in Traditional');await wait(`!${inAsk}&&${q('#page-title')}.textContent==='Date schedules'&&${idle}`);
  await check('Open in Traditional goes to the page with the assistant at the side',`${visible('#page-title')}&&${visible('#nav-futures')}&&${shown('#assistant-panel')}&&${q('#assistant-panel')}.getBoundingClientRect().left>600&&${q('#ask-switch')}.textContent==='Ask'`);
  await step('Open in Traditional goes to that page, with the conversation at the side.','#assistant-turns > li:last-child .assistant-target');

  const saved="fetch('/api/settings/preferences').then(r=>r.json()).then(r=>r.current?.preferences.assistantView??null)";
  await check('following a target makes no choice of view',`${saved}.then(view=>view===null)`,saved);
  await reload();await wait(inAsk);
  await click('#ask-switch');await wait(`${saved}.then(view=>view==='traditional')`);
  await check('Traditional returns to the workspace and keeps the choice with the account',`!${inAsk}&&${visible('#nav-futures')}&&document.activeElement===${q('#ask-switch')}`);
  await step('Traditional in the top bar returns to the workspace. The account keeps that choice.','#ask-switch');
  await reload();
  await check('the next opening follows the choice, with Ask in the top bar',`!${inAsk}&&${visible('#page-title')}&&${visible('#ask-switch')}&&${q('#ask-switch')}.textContent==='Ask'`);
  await step('After a reload the workspace opens, and Ask is one press away.','#ask-switch');
}
