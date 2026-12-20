import {withOwnedBrowser} from './owned-browser.mjs';
import {sideSession} from './side-session.mjs';
import {qualifyProvider,pricedModel} from './model-fixture.mjs';
import {recordWorkflow} from './feature-video.mjs';
import {checkAgentAccess} from './agent-access-flow.mjs';

// Prepare the same split of delegator and operating rights using installed roles.
async function prepare(url){
 const side=await sideSession(url);
 const trader=(await side.call('admin')).members.find(m=>m.login==='trader');
 await side.replaceRoles(trader,['trader','gas_operator']);
 const login='synthetic_agent_manager';
 await side.call('admin/create',{operationId:crypto.randomUUID(),login,name:'Synthetic agent manager',kind:'human',roles:['access_administrator','viewer']});
 await side.call('profile',{profile:login});
 await qualifyProvider(side,'synthetic-permissions-fixture');
 const model=await pricedModel(side,{identifier:'synthetic-agent-model',displayName:'Synthetic model',efforts:['low']});
 await model.enable();
 const modelVersion=(await side.call('settings/ai/agents')).models.find(m=>m.id===model.id).version;
 const name='Gas operations guide';
 const agent=await side.call('settings/ai/agents/create',{operationId:crypto.randomUUID(),name});
 const saved=await side.call('settings/ai/agents/save-operating-role',{operationId:crypto.randomUUID(),agentId:agent.id,expectedVersion:agent.version,
  description:'Review gas operations.',instructions:'Prepare changes for separate approval.',modelId:model.id,modelVersion,reasoning:'low',
  caching:false,tools:['read_workspace_page','read_page_operation','propose_page_action'],allowedRoles:['trader','risk_analyst'],
  limits:{toolSteps:8,inputTokens:200000,outputTokens:2048,elapsedSeconds:120,readSeconds:15,retries:1,historyTurns:20},
  grantDays:1,operatingRole:'gas_lifecycle_operator'});
 const published=await side.call('settings/ai/agents/publish',{operationId:crypto.randomUUID(),agentId:agent.id,expectedVersion:saved.version});
 await side.call('profile',{profile:'trader'});
 await side.call('assistant/grants/grant',{operationId:crypto.randomUUID(),agentId:agent.id,version:published.publishedVersion});
 return name;
}

await withOwnedBrowser(process.argv[2],process.argv[3],async browser=>{
 const {command,wait,persona,evaluate,idle,url}=browser;
 const name=await prepare(url);
 await command('Runtime.enable');await command('Page.enable');
 await command('Emulation.setDeviceMetricsOverride',{width:1440,height:1000,deviceScaleFactor:1,mobile:false});
 await command('Page.navigate',{url:url+'/'});
 await wait("!!document.querySelector('#profile-open')&&"+idle,30000);
 await persona('admin');
 await recordWorkflow(browser,browser.fixture.frames,mark=>checkAgentAccess(browser,name,async(text,selector)=>{
  await evaluate(`document.querySelector(${JSON.stringify(selector)}).scrollIntoView({block:'center',behavior:'instant'})`);
  await mark(text);
 }));
});
