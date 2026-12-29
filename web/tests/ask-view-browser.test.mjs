import test from 'node:test';
import assert from 'node:assert/strict';
import {readFile} from 'node:fs/promises';
import {browserAvailable,withBrowserPage,browserTestTimeout,pressKey} from './browser-page.mjs';

// The real shell, panel and Ask view with a synthetic identity and API. No application or account is attached.
const page=(await readFile(new URL('../src/index.html',import.meta.url),'utf8'))
 .replace('<script type="module" src="/app.js"></script>','').replace('</body>','<div id="host" hidden></div></body>');
const settle='new Promise(r=>requestAnimationFrame(()=>requestAnimationFrame(r)))';
const questions=['What changed in the synthetic book today?','Which <b>synthetic</b> trades are missing terms?'];
const context={mode:'current',contextId:'72000000-0000-4000-8000-000000000004',frameId:'72000000-0000-4000-8000-000000000005'};

// `setup` runs in the page before the identity is read, and changes what the synthetic account holds.
async function fixture(work,setup=''){
 await withBrowserPage(page,async(evaluate,command)=>{
  const viewport=async(width,height=900)=>{await command('Emulation.setDeviceMetricsOverride',{width,height,deviceScaleFactor:1,mobile:false});await evaluate(settle);};
  await viewport(1440);
  await evaluate(`(async()=>{
   document.getElementById('startup-screen').hidden=true;document.getElementById('context-toolbar').hidden=false;
   document.getElementById('error').hidden=document.getElementById('notice').hidden=true;
   const agentId='72000000-0000-4000-8000-000000000001',conversationId='72000000-0000-4000-8000-000000000002',turnId='72000000-0000-4000-8000-000000000003';
   window.state={record:{enabled:true,suggestedQuestions:${JSON.stringify(questions)}},choice:undefined,chosen:[],notices:[],calls:[],moves:[],uses:true,readable:true,agents:1,unsaved:false};
   window.context=${JSON.stringify(context)};
   window.report={panels:[{panelId:'main',kind:'curves',selection:{view:'curves',curve:null}}],focusedPanelId:'main'};
   window.turn={id:turnId,conversationId,agentId,version:1,ordinal:1,question:'Synthetic question',state:'running',askedAt:'2026-01-01T00:00:00Z',hidden:null,incomplete:false};
   window.events=[{sequence:1,turnId,kind:'accepted',at:turn.askedAt,payload:{ordinal:1,agentId,version:1}}];window.streams=[];
   window.EventSource=class extends EventTarget{static CLOSED=2;constructor(){super();streams.push(this);}close(){this.readyState=2;}};
   window.emit=(kind,payload)=>{const event={sequence:events.length+1,turnId,kind,payload,at:turn.askedAt};events.push(event);if(kind==='completed')turn.state='completed';
    streams.at(-1).dispatchEvent(new MessageEvent(kind,{lastEventId:String(event.sequence),data:JSON.stringify({turnId,hidden:null,payload,...kind==='completed'?{incomplete:false}:{}})}));};
   const agent={id:agentId,name:'Synthetic guide',version:1,draft:false,model:{vendor:'openai',displayName:'Synthetic model'},permissions:[],tools:['navigate'],grantDays:1,grant:null};
   localStorage.setItem('openetrm.assistant.agent.synthetic-ask',JSON.stringify({agentId,version:1}));
   const api=async(path,body)=>{state.calls.push(path);
    if(path==='assistant/ask-view'){if(state.failure)throw state.failure;return state.answer?state.answer():state.record;}
    if(path==='assistant/agents'){await state.agentsHeld;return {agents:state.agents?[agent]:[],vendors:[{code:'openai',name:'OpenAI'}]};}
    if(path==='assistant/turns/ask')return {turn};
    if(path==='assistant/conversations')return {conversations:[]};
    if(path.includes('/conversations/')&&path.includes('?after='))await state.conversationHeld;
    if(path.includes('/conversations/')&&path.includes('?after='))return {conversation:{id:conversationId,agentId,readThrough:0},turns:[turn],events:events.filter(e=>e.sequence>Number(path.split('=').at(-1)))};
    return {};};
   ${setup}
   const {setupAssistant}=await import('/assistant-panel.js'),{setupAskView}=await import('/ask-view.js');
   const readable=()=>state.readable;
   window.assistant=setupAssistant({api,root:'/api/',identity:()=>'synthetic-ask',zone:()=>'UTC',available:()=>state.uses,pageAvailable:readable,pageBusy:()=>false,act:async work=>work(),
    place:()=>({page:'market',report,context}),names:()=>({}),trade:()=>undefined,unsaved:()=>state.unsaved,open:async target=>{state.moves.push(['open',target.page]);},go:async target=>{state.moves.push(['go',target.page]);},
    restore:async()=>{},presentation:async()=>document.querySelector('main'),presentationLocate:()=>document.querySelector('main'),synced:()=>window.ask?.sync()});
   window.ask=setupAskView({api,panel:assistant,uses:()=>state.uses,pageAvailable:readable,choice:()=>state.choice,choose:view=>{state.choice=view;state.chosen.push(view);},notice:text=>state.notices.push(text)});
   window.signIn=async linked=>{assistant.reset();ask.reset();await ask.open(linked);await ${settle};};
   window.by=id=>document.getElementById(id);
   window.seen=id=>{const node=by(id);return !!node.getClientRects().length&&getComputedStyle(node).visibility==='visible';};
   window.view=()=>seen('assistant-panel')?by('assistant-panel').getBoundingClientRect().left===0?'ask':'dock':'page';
  })()`);
  await work(evaluate,{viewport,command,press:key=>pressKey(command,key)});
 });
}
const options={skip:!browserAvailable,timeout:browserTestTimeout};

test('sign-in opens Ask where it is enabled and no choice was made, follows a choice, and a link opens the page it names',options,async()=>{
 await fixture(async evaluate=>{
  for(const [enabled,choice,linked,expected] of [[true,undefined,false,'ask'],[true,'ask',false,'ask'],[true,'traditional',false,'page'],
   [true,undefined,true,'page'],[true,'ask',true,'page'],[false,undefined,false,'page'],[false,'ask',false,'page']]){
   await evaluate(`state.record={enabled:${enabled},suggestedQuestions:[]};state.choice=${JSON.stringify(choice)};state.chosen=[];signIn(${linked})`);
   const label=JSON.stringify({enabled,choice,linked});
   assert.equal(await evaluate('view()'),expected,label);
   assert.equal(await evaluate("seen('ask-switch')"),enabled,`${label}: the control shows only where Ask is enabled`);
   assert.deepEqual(await evaluate('state.chosen'),[],`${label}: opening records no choice`);
  }
 });
});

test('no agent, no permission or an unreadable setting opens Traditional with no Ask control',options,async()=>{
 await fixture(async evaluate=>{
  await evaluate('state.agents=0;signIn(false)');
  assert.deepEqual(await evaluate("[view(),seen('ask-switch')]"),['page',false]);
  await evaluate('state.agents=1;state.uses=false;state.calls=[];signIn(false)');
  assert.deepEqual(await evaluate("[view(),seen('ask-switch'),state.calls.includes('assistant/ask-view')]"),['page',false,false]);
  await evaluate("state.uses=true;state.failure=Object.assign(Error('Synthetic failure'),{code:'preview_error'});signIn(false)");
  assert.deepEqual(await evaluate("[view(),seen('ask-switch'),state.notices.length]"),['page',false,1]);
  await evaluate("state.failure=undefined;state.notices=[];state.record={enabled:'yes',suggestedQuestions:[]};signIn(false)");
  assert.deepEqual(await evaluate("[view(),seen('ask-switch'),state.notices.length]"),['page',false,1],'a setting that does not read as one is not guessed');
 });
});

test('opening waits only for what decides it: not for a link or a choice of Traditional, nor for agents where Ask is off, nor for the kept conversation',options,async()=>{
 await fixture(async evaluate=>{
  const opened=linked=>evaluate(`(()=>{assistant.reset();ask.reset();return Promise.race([ask.open(${linked}).then(()=>true),new Promise(r=>setTimeout(()=>r(false),400))]);})()`);
  await evaluate('state.answer=()=>new Promise(()=>{})');
  assert.equal(await opened(true),true,'a link');
  await evaluate("state.choice='traditional'");assert.equal(await opened(false),true,'a choice of Traditional');
  await evaluate("state.choice=undefined;state.answer=undefined;state.record={enabled:false,suggestedQuestions:[]};state.agentsHeld=new Promise(()=>{});0");
  assert.equal(await opened(false),true,'Ask is not enabled');
  await evaluate("state.agentsHeld=undefined;state.record={enabled:true,suggestedQuestions:[]};state.conversationHeld=new Promise(r=>window.releaseConversation=r);sessionStorage.setItem('openetrm.assistant.panel.synthetic-ask',JSON.stringify({conversationId:turn.conversationId,open:true}));0");
  assert.equal(await opened(false),true,'the kept conversation');
  assert.equal(await evaluate('view()'),'ask');
  await evaluate(`releaseConversation();${settle}`);
  assert.deepEqual(await evaluate("[view(),by('assistant-turns').children.length]"),['ask',1]);
  await evaluate("by('ask-switch').click()");
  assert.equal(await evaluate('view()'),'dock','the panel this tab kept open is beside the page again');
 });
});

test('a question the page asks about unsaved work shows the page, with the answer that keeps it in focus',options,async()=>{
 await fixture(async evaluate=>{
  await evaluate(`(async()=>{const host=document.createElement('div');host.id='synthetic-entry';host.tabIndex=-1;host.innerHTML='<div id="synthetic-entry-prompt" hidden></div>';document.querySelector('main').append(host);
   const {askLeave}=await import('/side-panel.js');await signIn(false);window.before=view();askLeave(host)(new AbortController().signal).then(going=>window.going=going);await ${settle};})()`);
  assert.deepEqual(await evaluate("[before,view(),seen('synthetic-entry-prompt'),document.activeElement.textContent,state.chosen]"),['ask','page',true,'Keep editing',[]]);
  await evaluate(`document.activeElement.click();${settle}`);
  assert.equal(await evaluate('going'),false);
 });
});

test('Ask covers the workspace under the top bar, and the page and navigation behind it are out of reach',options,async()=>{
 await fixture(async(evaluate,{press,viewport})=>{
  await evaluate("by('nav-group-trading').hidden=false;by('nav-new-trade').hidden=false;by('market-page').hidden=false;by('workspace-footer').hidden=false;document.querySelector('main').style.minHeight='2400px';scrollTo(0,500);signIn(false)");
  const box=await evaluate("(()=>{const p=by('assistant-panel').getBoundingClientRect(),h=document.querySelector('main>header').getBoundingClientRect();return {left:p.left,right:p.right,top:p.top,bottom:p.bottom,header:h.bottom,headerTop:h.top};})()");
  assert.deepEqual([box.left,box.right,box.bottom],[0,1440,900]);
  assert.ok(box.headerTop>=0&&box.top>=box.header&&box.top-box.header<40,JSON.stringify(box));
  assert.deepEqual(await evaluate("['market-date-open','as-of-context-summary','profile-open','ask-switch','ask-title'].filter(id=>by(id)&&!seen(id))"),[],'the top bar stays');
  assert.deepEqual(await evaluate("['page-title','nav-new-trade','sidebar-toggle','market-page','workspace-footer','assistant-launcher','assistant-close','assistant-resize'].filter(seen)"),[],'nothing of the page shows');
  assert.equal(await evaluate("getComputedStyle(by('app-sidebar')).overflowY"),'hidden','the hidden navigation leaves no scrollbar');
  // Every stop of a full keyboard round is in the top bar, the brand link or Ask.
  const outside=await evaluate(`(async()=>{window.stops=[];document.addEventListener('focusin',event=>stops.push(event.target.closest('main>header,.brand-row,#assistant-panel')?'':event.target.id||event.target.tagName));})()`);
  assert.equal(outside,undefined);
  for(let i=0;i<40;i++)await press('Tab');
  assert.deepEqual(await evaluate('[...new Set(stops)]'),['']);
  // A message for the page stays readable: Ask starts under it.
  await evaluate("by('error').textContent='Synthetic problem.';by('error').hidden=false;"+settle);
  assert.ok(await evaluate("seen('error')&&by('assistant-panel').getBoundingClientRect().top>=by('error').getBoundingClientRect().bottom"));
  await evaluate("by('error').hidden=true;scrollTo(0,300);"+settle);
  assert.equal(await evaluate('scrollY'),0,'the hidden page cannot scroll the top bar away');
  await evaluate("by('ask-switch').click();"+settle);
  assert.deepEqual(await evaluate("[view(),scrollY,seen('page-title'),seen('nav-new-trade'),seen('ask-title'),by('ask-switch').textContent,document.activeElement.id]"),['page',0,true,true,false,'Ask','ask-switch']);
  await viewport(1000);await evaluate("by('ask-switch').click();"+settle);
  assert.ok(await evaluate("(()=>{const p=by('assistant-panel').getBoundingClientRect(),h=document.querySelector('main>header').getBoundingClientRect();return p.left===0&&p.right===1000&&p.top>=h.bottom;})()"),'a narrower top bar wraps and Ask starts under it');
 });
});

// The newest date has two closes at one instant, so sign-in asks which to use before it opens Ask.
const closes=['Synthetic close A','Synthetic close B'].map((name,i)=>({id:`synthetic-close-${i+1}`,at:'2026-01-06T21:00:00Z',name,businessDate:'2026-01-06'}));
const calendar=`const {setupMarketCalendar}=await import('/market-calendar.js');window.picked=[];
 window.calendar=setupMarketCalendar(document.getElementById('market-date-calendar'),{zone:()=>'UTC',busy:()=>false,enabled:()=>true,selected:()=>'',current:()=>undefined,select:id=>picked.push(id),open:()=>{},newer:()=>{}});
 calendar.update(${JSON.stringify({context:null,curve:null,timeZone:'UTC',selectionPolicy:'exact_snapshot_no_close_substitution_v1',dates:[{date:'2026-01-06',frames:closes,replaced:0}],unavailable:[],minDate:'2026-01-06',maxDate:'2026-01-06'})});`;

test('a close the calendar asks for can be chosen or dismissed over Ask on a phone, and leaves Ask usable',options,async()=>{
 await fixture(async(evaluate,{viewport,command})=>{
  // A press at the middle of what is drawn, which a dialog that cannot be seen would swallow.
  const press=async selector=>{
   const target=`document.querySelector(${JSON.stringify(selector)})`;
   const [x,y,drawn]=await evaluate(`(()=>{const n=${target};n.scrollIntoView({block:'nearest'});const b=n.getBoundingClientRect();return [b.x+b.width/2,b.y+b.height/2,!!n.getClientRects().length];})()`);
   assert.ok(drawn,`${selector} is drawn`);
   for(const type of ['mousePressed','mouseReleased'])await command('Input.dispatchMouseEvent',{type,x,y,button:'left',clickCount:1});
   await evaluate(settle);
  };
  for(const [name,before,after] of [['signed in on a phone',390,390],['a window narrowed to a phone\'s width',1440,700]])
   for(const [answer,picked] of [['[data-frame-id=synthetic-close-2]',['synthetic-close-2']],['#market-date-close',[]]]){
    const label=`${name}, ${answer}`;
    await viewport(before);
    await evaluate("picked.length=0;state.choice=undefined;calendar.show('2026-01-06');signIn(false)");
    await viewport(after);
    assert.deepEqual(await evaluate("[view(),by('market-date-dialog').matches(':modal')]"),['ask',true],label);
    await press(answer);
    assert.deepEqual(await evaluate("[picked,by('market-date-dialog').open,view()]"),[picked,false,'ask'],label);
    await press('#assistant-traditional');
    assert.equal(await evaluate('view()'),'page',`${label}: Traditional answers`);
   }
 },calendar);
});

test('Traditional and Ask switch in place, each is remembered, and the assistant returns to the side as it was',options,async()=>{
 await fixture(async evaluate=>{
  await evaluate('signIn(false)');
  assert.equal(await evaluate("by('ask-switch').textContent"),'Traditional');
  assert.equal(await evaluate('document.activeElement.id'),'assistant-question','the question box is ready');
  await evaluate("by('ask-switch').click()");
  assert.deepEqual(await evaluate('[view(),state.chosen.join()]'),['page','traditional']);
  await evaluate("by('assistant-launcher').click();by('assistant-question').value='Synthetic draft'");
  assert.equal(await evaluate('view()'),'dock');
  await evaluate("by('ask-switch').click()");
  assert.deepEqual(await evaluate("[view(),by('assistant-question').value,state.chosen.join()]"),['ask','Synthetic draft','traditional,ask']);
  await evaluate("by('ask-switch').click()");
  assert.deepEqual(await evaluate("[view(),by('assistant-question').value]"),['dock','Synthetic draft'],'an open side panel comes back with its question');
 });
});

test('Escape closes History in Ask and never leaves Ask',options,async()=>{
 await fixture(async evaluate=>{
  const escape="document.activeElement.dispatchEvent(new KeyboardEvent('keydown',{key:'Escape',bubbles:true,cancelable:true}))";
  await evaluate(`signIn(false).then(()=>by('assistant-history-open').click())`);
  assert.equal(await evaluate("seen('assistant-history')"),true);
  await evaluate(escape);
  assert.deepEqual(await evaluate("[seen('assistant-history'),view()]"),[false,'ask']);
  await evaluate("by('assistant-question').focus();"+escape);
  assert.equal(await evaluate('view()'),'ask');
 });
});

test('a suggested question fills the box as text and is not sent',options,async()=>{
 await fixture(async evaluate=>{
  await evaluate('signIn(false)');
  assert.deepEqual(await evaluate("[...by('assistant-suggestions').querySelectorAll('button')].map(b=>b.textContent)"),questions);
  assert.equal(await evaluate("by('assistant-suggestions').querySelectorAll('b').length"),0,'markup in a question stays text');
  await evaluate("state.calls=[];by('assistant-suggestions').querySelectorAll('button')[1].click()");
  assert.deepEqual(await evaluate("[by('assistant-question').value,document.activeElement.id,by('assistant-send').disabled,state.calls.filter(p=>p==='assistant/turns/ask').length]"),[questions[1],'assistant-question',false,0]);
  await evaluate("by('assistant-suggestions').querySelectorAll('button')[0].click()");
  assert.equal(await evaluate("by('assistant-question').value"),questions[0],'another suggestion takes the place of one');
  await evaluate("by('assistant-question').value='My own words';by('assistant-suggestions').querySelectorAll('button')[0].click()");
  assert.equal(await evaluate("by('assistant-question').value"),`My own words\n${questions[0]}`,'a typed question is kept');
  await evaluate("by('ask-switch').click();by('assistant-launcher').click()");
  assert.equal(await evaluate("seen('assistant-suggestions')"),false,'the side panel is unchanged');
  await evaluate("by('ask-switch').click();by('assistant-composer').requestSubmit();"+settle);
  assert.equal(await evaluate("seen('assistant-suggestions')"),false,'they go once a conversation starts');
 });
});

test('a target in Ask waits as Open in Traditional, which returns to the page and then moves',options,async()=>{
 await fixture(async evaluate=>{
  await evaluate("signIn(false).then(()=>{by('assistant-question').value='Synthetic question';by('assistant-question').dispatchEvent(new Event('input'));by('assistant-composer').requestSubmit();})");
  await evaluate(settle);
  await evaluate("emit('navigation',{ordinal:1,target:{page:'schedules',selection:null,kind:'page',label:'Schedules',context}});"+settle);
  const targets="[...document.querySelectorAll('.assistant-target button')].map(b=>b.textContent)";
  assert.deepEqual(await evaluate(`[${targets}.join(),state.moves.length,view()]`),['Open in Traditional',0,'ask'],'the page behind Ask does not move by itself');
  await evaluate("document.querySelector('.assistant-target button').click();"+settle);
  assert.deepEqual(await evaluate(`[view(),state.moves,state.chosen]`),['dock',[['go','schedules']],[]],'opening one target is not a choice of view');
 });
});

test('a walkthrough waits in Ask as Open in Traditional, and entering Ask stops one that is presenting',options,async()=>{
 await fixture(async evaluate=>{
  const until=condition=>evaluate(`(async()=>{const end=performance.now()+5000;while(!(${condition})){if(performance.now()>end)return false;await new Promise(r=>setTimeout(r,20));}return true;})()`);
  const active="!!document.querySelector('.assistant-walkthrough:not([hidden]) .assistant-walkthrough-continue:not([hidden])')",control="document.querySelector('[data-assistant-walkthrough-control]')";
  await evaluate("signIn(false).then(()=>{by('assistant-question').value='Synthetic question';by('assistant-question').dispatchEvent(new Event('input'));by('assistant-composer').requestSubmit();})");
  await evaluate(settle);
  await evaluate("emit('walkthrough',{ordinal:1,agentLabel:'Synthetic guide',plan:{pageReport:report,context,steps:[{kind:'say',page:'curves',text:'Opening the screen controls.'},{kind:'pause',page:'curves'}]}});new Promise(r=>setTimeout(r,200))");
  assert.deepEqual(await evaluate(`[view(),${control}?.textContent,${active}]`),['ask','Open in Traditional',false],'the hidden page is not presented');
  await evaluate(control+'.click()');
  assert.equal(await until(active),true,'it presents the page once that shows');
  assert.deepEqual(await evaluate('[view(),state.chosen]'),['dock',[]]);
  await evaluate("by('ask-switch').click();"+settle);
  assert.deepEqual(await evaluate(`[view(),${active},${control}?.textContent]`),['ask',false,'Open in Traditional']);
 });
});

test('an earlier account’s late answer opens nothing and offers nothing to the next account',options,async()=>{
 await fixture(async evaluate=>{
  await evaluate("(async()=>{window.held=new Promise(r=>window.release=r);window.first=signIn(false);assistant.reset();state.record={enabled:false,suggestedQuestions:[]};ask.reset();await ask.open(false);release();await first;})().then(()=>"+settle+")");
  assert.deepEqual(await evaluate("[view(),seen('ask-switch'),by('assistant-suggestions').childElementCount]"),['page',false,0]);
 },"const read=window.structuredClone(state.record);let asked=0;state.answer=async()=>{if(++asked>1)return state.record;await window.held;return read;};");
});

test('a page the assistant cannot read opens in Traditional and its Ask control says why',options,async()=>{
 await fixture(async evaluate=>{
  await evaluate('state.readable=false;signIn(false)');
  assert.deepEqual(await evaluate("[view(),seen('ask-switch'),by('ask-switch').getAttribute('aria-disabled')]"),['page',true,'true']);
  const reason=await evaluate("by(by('ask-switch').getAttribute('aria-describedby')).textContent");
  assert.match(reason,/cannot read this page/);
  await evaluate("by('ask-switch').click()");
  assert.deepEqual(await evaluate('[view(),state.notices,state.chosen]'),['page',[reason],[]]);
  await evaluate("state.readable=true;assistant.sync();by('ask-switch').click()");
  assert.deepEqual(await evaluate("[view(),by('ask-switch').getAttribute('aria-disabled'),by('ask-switch').hasAttribute('aria-describedby')]"),['ask','false',false]);
  await evaluate('ask.leave()');
  assert.deepEqual(await evaluate('[view(),state.chosen]'),['page',['ask']],'giving way to a page something else opened is not a choice');
  await evaluate("by('ask-switch').click();state.uses=false;assistant.sync()");
  assert.deepEqual(await evaluate("[view(),seen('page-title')]"),['page',true],'losing access leaves nothing covered');
 });
});

test('a phone shows Ask as the full sheet with Traditional in its header',options,async()=>{
 await fixture(async(evaluate,{viewport})=>{
  await viewport(390,800);await evaluate('signIn(false)');
  assert.deepEqual(await evaluate("(()=>{const p=by('assistant-panel').getBoundingClientRect();return [p.left,p.top,p.right,p.bottom];})()"),[0,0,390,800]);
  assert.deepEqual(await evaluate("[seen('assistant-traditional'),seen('profile-open'),document.documentElement.scrollWidth<=390]"),[true,false,true]);
  assert.deepEqual(await evaluate("['assistant-traditional','ask-switch'].map(id=>!!by(id).closest('[data-own-controls]'))"),[true,true],'a busy page does not disable the way out');
  await evaluate("by('notice').textContent='Your preferences could not be saved.';by('notice').hidden=false;"+settle);
  assert.ok(await evaluate("seen('notice')&&by('notice').getBoundingClientRect().top>=0&&by('assistant-panel').getBoundingClientRect().top>=by('notice').getBoundingClientRect().bottom"),'a message for the page is readable');
  await evaluate("by('notice').hidden=true;"+settle);
  assert.equal(await evaluate("by('assistant-panel').getBoundingClientRect().top"),0);
  await evaluate("by('assistant-traditional').click()");
  assert.deepEqual(await evaluate("[view(),state.chosen.join(),document.activeElement.id]"),['page','traditional','ask-switch']);
  await viewport(1440);await evaluate("by('ask-switch').click()");
  assert.equal(await evaluate("seen('assistant-traditional')"),false,'a wide window has one control, in the top bar');
 });
});

test('Ask keeps readable text and visible focus in every theme, light and dark',options,async()=>{
 await fixture(async evaluate=>{
  await evaluate("signIn(false).then(()=>{by('assistant-suggestions').querySelector('button').click();})");
  const measured=await evaluate(`(async()=>{
   const canvas=document.createElement('canvas').getContext('2d',{willReadFrequently:true});canvas.canvas.width=canvas.canvas.height=1;
   const rgba=color=>{canvas.clearRect(0,0,1,1);canvas.fillStyle=color;canvas.fillRect(0,0,1,1);const d=canvas.getImageData(0,0,1,1).data;return [d[0],d[1],d[2],d[3]/255];};
   const over=(a,b)=>a.slice(0,3).map((v,i)=>v*a[3]+b[i]*(1-a[3])).concat(1);
   const behind=node=>{const layers=[];for(let n=node;n;n=n.parentElement){const c=rgba(getComputedStyle(n).backgroundColor);layers.push(c);if(c[3]===1)break;}return layers.reduceRight((under,c)=>over(c,under),[255,255,255,1]);};
   const light=c=>{const [r,g,b]=c.slice(0,3).map(v=>{v/=255;return v<=.04045?v/12.92:((v+.055)/1.055)**2.4;});return .2126*r+.7152*g+.0722*b;};
   const ratio=(a,b)=>{const [x,y]=[light(a),light(b)].sort((p,q)=>q-p);return (x+.05)/(y+.05);};
   const root=document.documentElement,results=[];
   for(const skin of ['foundry','energy','daybreak'])for(const tone of ['light','dark']){
    root.dataset.skin=skin;root.dataset.tone=tone;root.style.colorScheme=tone;await ${settle};
    for(const selector of ['#ask-title','#ask-switch','#assistant-empty','#assistant-suggestions button','#assistant-looking-page','#assistant-looking-context','#assistant-question','#assistant-send','#assistant-history-open']){
     const node=document.querySelector(selector),under=behind(node);results.push({theme:skin+' '+tone,selector,ratio:ratio(over(rgba(getComputedStyle(node).color),under),under)});
    }
    const button=document.querySelector('#assistant-suggestions button');button.focus({focusVisible:true});const style=getComputedStyle(button);
    results.push({theme:skin+' '+tone,selector:'focus outline',ratio:style.outlineStyle==='none'||!parseFloat(style.outlineWidth)?0:ratio(rgba(style.outlineColor),behind(button.parentElement)),floor:3});
   }
   return results;
  })()`);
  assert.equal(measured.length,60);
  assert.deepEqual(measured.filter(m=>!(m.ratio>=(m.floor??4.5))),[]);
 });
});

test('the Ask settings save the exact record, keep an unconfirmed save, and leave a refused edit in place',options,async()=>{
 await withBrowserPage(page,async evaluate=>{
  await evaluate(`(async()=>{
   window.by=id=>document.getElementById(id);window.sent=[];window.errors=[];window.changed=0;window.replies=[];window.actor='synthetic-editor';
   window.record=null;sessionStorage.clear();
   const api=async(path,body)=>{
    if(path==='settings/ai/ask-view')return {current:record};
    sent.push(structuredClone(body));const reply=replies.shift();if(reply)throw Object.assign(Error(reply),{code:reply});
    record={version:body.expectedVersion+1,enabled:body.enabled,suggestedQuestions:body.suggestedQuestions,recordedAt:'2026-01-05T16:30:00Z',recordedBy:'Synthetic editor'};return {version:record.version};};
   const act=async work=>{try{await work();}catch(error){errors.push(error.code);}};
   window.open=async()=>{window.form=(await import('/ask-settings.js')).setupAskSettings({api,act,busy:()=>false,identity:()=>actor,zone:()=>'America/Chicago',onAskChanged:()=>changed++});await form.load();};
   window.type=text=>{by('ask-setting-questions').value=text;by('ask-setting-questions').dispatchEvent(new Event('input'));};
   window.submit=()=>by('ask-setting-form').requestSubmit();
   await open();
  })()`);
  assert.deepEqual(await evaluate("[by('ask-setting-version').textContent,by('ask-setting-enabled').checked,by('ask-setting-save').disabled,form.unconfirmed()]"),['Ask is not enabled in this workspace, and no setting is saved.',false,true,false]);
  await evaluate("by('ask-setting-enabled').click();type('  First synthetic question?  \\n\\n   \\nSecond <i>one</i>?\\n')");
  assert.equal(await evaluate('form.unconfirmed()'),true);
  await evaluate('submit();'+settle);
  const {operationId,...body}=await evaluate('sent[0]');
  assert.match(operationId,/^[0-9a-f-]{36}$/);
  assert.deepEqual(body,{expectedVersion:0,enabled:true,suggestedQuestions:['First synthetic question?','Second <i>one</i>?']});
  assert.deepEqual(await evaluate("[changed,form.unconfirmed(),by('ask-setting-questions').value,by('ask-setting-status').textContent]"),[1,false,'First synthetic question?\nSecond <i>one</i>?','Ask settings saved.']);
  const shown=await evaluate("by('ask-setting-version').textContent");
  assert.ok(shown.startsWith('Version 1')&&shown.includes('Synthetic editor')&&/10:30/.test(shown),shown);
  // A refusal the server states leaves the edit for correction, with nothing retained.
  await evaluate("replies=['ask_view_input'];type('Same?\\nSame?');submit();"+settle);
  assert.deepEqual(await evaluate("[errors.join(),by('ask-setting-questions').value,by('ask-setting-retry').hidden,by('ask-setting-save').disabled,changed]"),['ask_view_input','Same?\nSame?',true,false,1]);
  // An unanswered save is kept across a reload and sent again exactly as it was.
  await evaluate("replies=['response_unknown'];by('ask-setting-enabled').click();type('Third?');submit();"+settle);
  assert.deepEqual(await evaluate("[by('ask-setting-retry').hidden,by('ask-setting-save').disabled,by('ask-setting-questions').disabled,form.unconfirmed()]"),[false,true,true,true]);
  await evaluate("open().then(()=>by('ask-setting-retry').click());"+settle);
  await evaluate(settle);
  const [first,again]=await evaluate('sent.slice(-2)');
  assert.deepEqual(again,first);assert.deepEqual([first.expectedVersion,first.enabled,first.suggestedQuestions],[1,false,['Third?']]);
  assert.deepEqual(await evaluate("[by('ask-setting-retry').hidden,record.version,changed]"),[true,2,2]);
  // Another editor saved first: the edit is kept, what replaced its base is named, and only a further Save replaces that.
  await evaluate("record={version:7,enabled:true,suggestedQuestions:['Theirs?'],recordedAt:'2026-01-06T16:30:00Z',recordedBy:'Another editor'};replies=['ask_view_version_conflict'];type('Mine?');submit();"+settle);
  assert.deepEqual(await evaluate("[by('ask-setting-questions').value,by('ask-setting-save').disabled,by('ask-setting-discard').hidden,by('ask-setting-discard').textContent]"),['Mine?',false,false,'Discard my changes']);
  assert.match(await evaluate("by('ask-setting-version').textContent"),/^Version 7, saved by Another editor /);
  assert.match(await evaluate("by('ask-setting-status').textContent"),/saved while you were editing/);
  await evaluate("by('ask-setting-discard').click()");
  assert.deepEqual(await evaluate("[by('ask-setting-questions').value,by('ask-setting-discard').hidden,form.unconfirmed()]"),['Theirs?',true,false]);
  await evaluate("replies=['ask_view_version_conflict'];type('Mine?');submit();"+settle);await evaluate('submit();'+settle);
  assert.deepEqual(await evaluate("[sent.at(-1).expectedVersion,record.version,record.suggestedQuestions.join(),by('ask-setting-discard').hidden]"),[7,8,'Mine?',true]);
  // Another account on this browser sees none of it.
  await evaluate("replies=['response_unknown'];type('Fourth?');submit();"+settle);
  await evaluate("actor='another-editor';form.reset();form.load();"+settle);
  assert.deepEqual(await evaluate("[by('ask-setting-retry').hidden,by('ask-setting-questions').value]"),[true,'Mine?']);
 });
});
