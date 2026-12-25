import {withOwnedBrowser} from './owned-browser.mjs';
import {recordWorkflow} from './feature-video.mjs';
import {agentAdministrator,checkFirstAnswer,pageRecorder,q,scriptedProvider,shown} from './assistant-answer-flow.mjs';

const name='Market guide',model='Synthetic model';

await withOwnedBrowser(process.argv[2],process.argv[3],async browser=>{
 const {command,wait,click,set,persona,evaluate,idle,url,provider}=browser;
 const {create,publish}=await agentAdministrator(url,{login:'synthetic_agent_manager',key:'synthetic-assistant-answer-fixture',identifier:'synthetic-answer-model',displayName:model});
 const agent=await publish(await create(name),['read_current_page','read_market_data','read_trades','navigate']);
 await command('Runtime.enable');await command('Page.enable');
 await command('Emulation.setDeviceMetricsOverride',{width:1440,height:1000,deviceScaleFactor:1,mobile:false});
 await command('Page.addScriptToEvaluateOnNewDocument',{source:pageRecorder});
 await command('Page.navigate',{url:url+'/'});
 await wait("!!document.querySelector('#profile-open')&&"+idle,30000);
 await persona('trader');await click('#nav-market');await wait(idle);
 await click('#assistant-launcher');
 const choice=`${agent.id}:${agent.publishedVersion}`;
 await wait(`${shown('#assistant-panel')}&&[...${q('#assistant-agent')}.options].some(option=>option.value===${JSON.stringify(choice)})`);
 const frame=await evaluate(`[...${q('#snapshot')}.options].map(option=>option.value).find(Boolean)`);
 await set('#snapshot',frame);await wait(idle);await set('#assistant-agent',choice);
 await recordWorkflow(browser,browser.fixture.frames,mark=>checkFirstAnswer(browser,{agent:{id:agent.id,name,model},frame,script:scriptedProvider(provider).script},async(text,selector)=>{
  await evaluate(`${q(selector)}.scrollIntoView({block:'nearest',behavior:'instant'})`);
  await mark(text);
 }));
});
