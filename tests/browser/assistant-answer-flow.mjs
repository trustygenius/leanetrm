import {sideSession} from './side-session.mjs';
import {qualifyProvider,pricedModel} from './model-fixture.mjs';

// The page assistant's first answer (docs/ai-assistant.md §7.1, §10.1): consent, an answer with its steps and cost, the page it
// opens, and Back. The assistant panel's acceptance suite and the feature video share these actions and assertions.

// Each tab records its requests and how many agents each agents read listed, can lose its next ask or price read before it
// is sent or hold its next ask or workspace response until released, and keeps its assistant streams, across reloads.
export const pageRecorder='window.__requests=[];window.__streams=[];{const send=window.fetch;window.__fetch=send;window.fetch=async(...args)=>{const path=String(args[0]),'
  +"entry={path,body:args[1]?.body?JSON.parse(args[1].body):null};window.__requests.push(entry);if(path.endsWith('/assistant/turns/ask')){if(window.__drop){window.__drop=false;"
  +"throw TypeError('Synthetic lost connection');}if(window.__held)await window.__held;}if(window.__failEvaluate&&path.endsWith('/evaluate')){window.__failEvaluate=false;"
  +"throw TypeError('Synthetic lost connection');}const response=await send(...args);if(path.endsWith('/assistant/agents')&&response.ok)entry.agents=(await response.clone().json()).agents.length;"
  +"if(window.__holdWorkspace&&(path.endsWith('/trading/workspace')||path.endsWith('/trading/workspace/stream'))){window.__holdWorkspace=false;window.__heldWorkspaceRequest=entry.body;await new Promise(resolve=>{window.__releaseWorkspace=resolve;});}"
  +'return response;};const Native=window.EventSource;window.EventSource=class extends Native{constructor(...args){super(...args);const path=new URL(String(args[0]),location.href).pathname;if(path.startsWith("/api/assistant/conversations/")&&path.endsWith("/events"))window.__streams.push(this);}};}';

// What the panel shows, as expressions evaluated in the page.
export const q=selector=>`document.querySelector(${JSON.stringify(selector)})`;
export const shown=selector=>`!${q(selector)}.hidden`;
export const latest="document.querySelector('#assistant-turns > li:last-child')";
export const turns="document.querySelectorAll('#assistant-turns > li').length";
export const finished=`(!!${latest}?.querySelector('.assistant-usage')&&${q('#assistant-send')}.textContent==='Send')`;
export const notice=`${latest}?.querySelector('.assistant-target')`;
export const asks="window.__requests.filter(r=>r.path==='/api/assistant/turns/ask')";
export const looking="['#assistant-looking-page','#assistant-looking-shows','#assistant-looking-context'].map(s=>document.querySelector(s).textContent)";
export const buttons=`[...(${latest}?.querySelector('.assistant-target')?.querySelectorAll('button')??[])].map(b=>b.textContent).join()`;

/** Scripts the owned fake provider's answers, and releases the ones it holds, through its control listener. */
export function scriptedProvider(provider){
  const control=new URL(provider);
  if(control.protocol!=='http:'||control.hostname!=='127.0.0.1'||!control.port||control.pathname!=='/'||control.search)throw Error('The fake provider control must be the owned loopback listener.');
  const script=async(...answers)=>{if(!(await fetch(new URL('/respond',control),{method:'POST',body:JSON.stringify(answers)})).ok)throw Error('The fake provider refused a scripted answer.');};
  const release=async name=>{await fetch(new URL('/release/'+name,control),{method:'POST'});};
  return {script,release};
}

/** Asks through the composer, and presses a button of the latest answer's notice. */
export function panelActions({evaluate,set,wait}){
  // Sends a question once the composer takes it, and returns once the panel shows its turn, consent or a refusal.
  async function ask(question){
    const before=await evaluate(turns);
    await set('#assistant-question',question);await wait(`!${q('#assistant-send')}.disabled`);
    await evaluate(`${q('#assistant-composer')}.requestSubmit()`);
    await wait(`${turns}>${before}||${shown('#assistant-consent')}||${shown('#assistant-error')}`);
  }
  const press=label=>evaluate(`[...${latest}.querySelector('.assistant-target').querySelectorAll('button')].find(b=>b.textContent===${JSON.stringify(label)}).click()`);
  return {ask,press};
}

/** An administrator's independent session holding a qualified provider and a priced model, which publishes agents that use it. */
export async function agentAdministrator(url,{login,key,identifier,displayName}){
  const side=await sideSession(url);
  await side.call('admin/create',{operationId:crypto.randomUUID(),login,name:'Browser panel administrator',kind:'human',roles:['access_administrator','viewer']});
  await side.call('profile',{profile:login});
  await qualifyProvider(side,key);
  const model=await pricedModel(side,{identifier,displayName,efforts:['low']});await model.enable();
  const modelVersion=(await side.call('settings/ai/agents')).models.find(m=>m.id===model.id).version;
  async function publish(agent,tools,allowedRoles=['trader']){
    const saved=await side.call('settings/ai/agents/save-operating-role',{operationId:crypto.randomUUID(),agentId:agent.id,expectedVersion:agent.version,
      description:'Answers questions about the page it is opened on.',instructions:'Synthetic agent test instructions.',modelId:model.id,modelVersion,reasoning:'low',
      caching:false,tools,allowedRoles,limits:{toolSteps:8,inputTokens:200000,outputTokens:2048,elapsedSeconds:120,readSeconds:15,retries:2,historyTurns:20},grantDays:28,operatingRole:'none'});
    return side.call('settings/ai/agents/publish',{operationId:crypto.randomUUID(),agentId:saved.id,expectedVersion:saved.version});
  }
  const create=name=>side.call('settings/ai/agents/create',{operationId:crypto.randomUUID(),name});
  return {side,create,publish};
}

/**
 * The first question to `agent` ({id,name,model}, not yet granted) from Curves & prices at the As of `frame`, on a page opened with
 * `pageRecorder` whose first ask this is. Returns the conversation's id and a read of what it stored.
 */
export async function checkFirstAnswer({evaluate,wait,click,set,check,idle},{agent,frame,script},step=async()=>{}){
  const {ask,press}=panelActions({evaluate,set,wait});
  await step('Ask the assistant about the page in view. A scripted stand-in answers, not a real model.','#assistant-panel');
  // Consent (§7.1): an ask without a grant asks for it; Allow grants the version and sends the question again as a new request.
  await ask('What does this page show?');await wait(shown('#assistant-consent'));
  const until=new Date(Date.now()+28*86400000).toISOString().slice(0,10);
  await check('asking without a covering grant shows the consent naming the agent, provider, model, its reads and the date the grant would end',
    `${q('#assistant-consent-text')}.textContent===${JSON.stringify(`Allow ${agent.name}, which sends your questions and the data it reads to Anthropic (${agent.model}) through the vendor account your administrators configured, whose owner may be able to see them, to read trades and market data on your behalf until ${until}?`)}`
    +`&&${q('#assistant-question')}.value==='What does this page show?'`,`${q('#assistant-consent-text')}.textContent`);
  await step('The first question needs consent, which names the agent, its provider and what it may read.','#assistant-consent');
  await script({text:'Reading the page. ',tools:[['toolu_panel_01','read_current_page',{panelId:null}]]},{tools:[['toolu_panel_02','navigate',{page:'schedules',target:null}]]},
    {text:'The page lists **curves**:\n- Synthetic one\n- Synthetic two\n\nSee `curve` and [the blotter](https://example.invalid/x) <b>here</b>.'});
  await click('#assistant-allow');await wait(`${finished}&&${q('#page-title')}.textContent==='Date schedules'&&${idle}&&${buttons}==='Back'`);
  await check('Allow grants that version alone and sends the same question under a new request identity, reporting exactly what Looking at showed',
    `(()=>{const a=${asks},g=window.__requests.filter(r=>r.path==='/api/assistant/grants/grant');return a.length===2&&g.length===1&&Object.keys(g[0].body).sort().join()==='agentId,operationId,version'`
    +`&&g[0].body.agentId===${JSON.stringify(agent.id)}&&g[0].body.version===1&&a[0].body.operationId!==a[1].body.operationId&&a.every(r=>r.body.question==='What does this page show?'&&r.body.conversationId===null`
    +`&&JSON.stringify(r.body.pageReport)===JSON.stringify({panels:[{panelId:'main',kind:'curves',selection:{view:'curves',curve:null}}],focusedPanelId:'main'})&&JSON.stringify(r.body.knowledge)===JSON.stringify({mode:'current',contextId:null,frameId:${JSON.stringify(frame)}}));})()`,asks);
  await check('a live target that keeps the context and leaves nothing unsaved moves the page, with its notice and Back',
    `${notice}.textContent.startsWith('Took you to Schedules')&&${buttons}==='Back'`,`${notice}?.textContent`);
  await step('The answer opened Schedules. The notice names the page and offers Back.','#assistant-turns > li:last-child .assistant-target');
  await check('step lines name each tool in plain words, collapsed until opened',
    `(()=>{const d=${latest}.querySelector('.assistant-steps');return !d.open&&d.querySelector('summary').textContent==='2 steps'&&[...d.querySelectorAll('li')].map(l=>l.textContent).join('|')==='Read the page|Navigate';})()`);
  await click('#assistant-turns > li:last-child .assistant-steps > summary');
  await step('Each step names what the assistant did.','#assistant-turns > li:last-child .assistant-steps');
  await check('the answer is drawn from text nodes: emphasis, lists and code, with a link and markup left as literal text',
    `(()=>{const a=${latest}.querySelector('.assistant-answer');return a.querySelector('strong')?.textContent==='curves'&&a.querySelectorAll('ul > li').length===2&&a.querySelector('code')?.textContent==='curve'`
    +`&&!a.querySelector('a,b,img,table,script')&&a.textContent.includes('[the blotter](https://example.invalid/x) <b>here</b>.');})()`,`${latest}.querySelector('.assistant-answer').innerHTML`);
  await step('Links and markup in an answer stay plain text.','#assistant-turns > li:last-child .assistant-answer');
  const conversation=await evaluate(`(async()=>(await (await window.workspaceFetch('/api/assistant/conversations',undefined,window.__fetch)).json()).conversations[0].id)()`);
  const stored=async()=>evaluate(`(async()=>(await (await window.workspaceFetch('/api/assistant/conversations/${conversation}?after=0',undefined,window.__fetch)).json()))()`);
  const cost=(await stored()).events.findLast(e=>e.kind==='usage').payload.cost[0];
  await check('the usage line gives tokens by dimension and the exact cost as the turn records it',
    `/^Tokens: [0-9,]+ input · [0-9,]+ cache read · [0-9,]+ cache write · [0-9,]+ output \\([0-9,]+ reasoning\\) · Cost: usd /.test(${latest}.querySelector('.assistant-usage').textContent)`
    +`&&${latest}.querySelector('.assistant-usage').textContent.endsWith(${JSON.stringify(`Cost: usd ${cost.amount}`)})`,`${latest}.querySelector('.assistant-usage').textContent`);
  await step('The usage line gives the tokens and the exact recorded cost.','#assistant-turns > li:last-child .assistant-usage');
  await press('Back');await wait(`${q('#page-title')}.textContent==='Curves & prices'&&${idle}`);
  await check('Back restores the page, what it showed and its context',
    `JSON.stringify(${looking}.slice(0,2))===${JSON.stringify(JSON.stringify(['Curves & prices','Curve directory']))}&&${q('#snapshot')}.value===${JSON.stringify(frame)}`);
  await step('Back restores the page and its As of date.','#assistant-looking-page');
  return {conversation,stored};
}
