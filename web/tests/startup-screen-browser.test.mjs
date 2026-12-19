import test from 'node:test';
import assert from 'node:assert/strict';
import {readFile} from 'node:fs/promises';
import {browserAvailable,browserTestTimeout,withBrowserPage} from './browser-page.mjs';
import {themeAudit} from './theme-audit.mjs';

const options={skip:!browserAvailable,timeout:browserTestTimeout};
const srcIndex=await readFile(new URL('../src/index.html',import.meta.url),'utf8');
const distIndex=await readFile(new URL('../dist/index.html',import.meta.url),'utf8');
const authSource=await readFile(new URL('../../src/OpenEtrm.Api/HostedAuthentication.cs',import.meta.url),'utf8');

function extractAuthAssets(){
  const style=/MapGet\("\/style\.css",\s*\(\)\s*=>\s*Results\.Content\("""([\s\S]*?)"""/.exec(authSource)?.[1];
  const script=/MapGet\("\/script\.js",\s*\(\)\s*=>\s*Results\.Content\("""([\s\S]*?)"""/.exec(authSource)?.[1];
  const page=/public static string Page\(string csrf,int minimum\) => \$\$"""([\s\S]*?)"""/.exec(authSource)?.[1];
  assert.ok(style&&script&&page,'HostedAuthentication assets must be present');
  const html=page
    .replace('{{csrf}}','synthetic-token')
    .replace('{{minimum}}','12')
    .replace('<link rel="stylesheet" href="/auth/style.css">',`<style>${style}</style>`)
    .replace('<script src="/auth/script.js"></script>',`<script>${script}</script>`);
  return html;
}

test('sign-in pairs the Daybreak icon with the LeanETRM trademark',options,async()=>{
  await withBrowserPage(extractAuthAssets(),async evaluate=>{
    assert.equal(await evaluate("document.querySelector('h1').textContent.trim()"),'LeanETRM™');
    assert.ok(await evaluate("document.querySelector('h1 svg[aria-hidden=true]')?.getBBox().width>0"));
    assert.equal(await evaluate("document.querySelector('h1 sup[aria-hidden=true]')?.innerText"),'™');
  });
});

test('Daybreak stays visible on startup and when navigation collapses in every theme',options,async()=>{
  const shell=distIndex.replace(/<script\b[^>]*>[\s\S]*?<\/script>/gi,'');
  await withBrowserPage(shell,async(evaluate,command)=>{
    await command('Emulation.setDeviceMetricsOverride',{width:1024,height:768,deviceScaleFactor:1,mobile:false});
    await evaluate("document.body.dataset.startupState='loading'");
    assert.ok(await evaluate("document.querySelector('.startup-brand svg')?.getBBox().width>0"));
    await evaluate("delete document.body.dataset.startupState");
    for(const skin of ['daybreak','foundry','energy'])for(const tone of ['light','dark']){
      await evaluate(`Object.assign(document.documentElement.dataset,{skin:'${skin}',tone:'${tone}'})`);
      for(const collapsed of [false,true]){
        const result=await evaluate(`(()=>{
          document.body.classList.toggle('sidebar-collapsed',${collapsed});
          const home=document.querySelector('.brand');
          const mark=home.querySelector('svg[aria-hidden=true]');
          home.focus();
          return {
            name:home.getAttribute('aria-label'),
            text:home.textContent.trim(),
            focused:document.activeElement===home,
            icon:mark.checkVisibility()&&mark.getBBox().width>0,
            wordmark:home.querySelector('.brand-name').checkVisibility(),
            trademark:home.querySelector('sup[aria-hidden=true]').checkVisibility(),
            fits:document.querySelector('#sidebar-toggle').getBoundingClientRect().right<=
              document.querySelector('.sidebar').getBoundingClientRect().right,
          };
        })()`);
        assert.deepEqual(result,{name:'LeanETRM home',text:'LeanETRM™',focused:true,icon:true,wordmark:!collapsed,trademark:!collapsed,fits:true});
        assert.deepEqual(await evaluate(`${themeAudit}(document.querySelector('.brand-row'),1).text`),[]);
      }
    }
  });
});

test('real index.html paints the full-viewport startup wait screen before app.js executes',options,async()=>{
  // Replace app.js execution with a non-executing script carrying the same src prefix so we observe pre-JS first paint.
  const preJsPage=distIndex.replace(/<script type="module" src="(\/app\.js[^"]*)"><\/script>/,'<script type="text/plain" src="$1"></script>');
  await withBrowserPage(preJsPage,async(evaluate,command)=>{
    const state=await evaluate(`(()=>{
      const el=document.getElementById('startup-screen');
      const style=getComputedStyle(el);
      const box=el.getBoundingClientRect();
      const bar=document.getElementById('startup-progress');
      const status=document.getElementById('startup-status');
      const entries=[...document.querySelectorAll('#startup-log .startup-log-entry')];
      return {
        visible:el.checkVisibility(),
        position:style.position,
        width:box.width,
        height:box.height,
        viewportWidth:document.documentElement.clientWidth,
        viewportHeight:document.documentElement.clientHeight,
        role:bar.getAttribute('role'),
        valuenow:bar.getAttribute('aria-valuenow'),
        statusText:status.textContent.trim(),
        entryCount:entries.length,
        spinnerVisible:document.querySelector('#startup-screen .startup-spinner')?.checkVisibility()??false,
      };
    })()`);
    assert.equal(state.visible,true,'startup screen must be visible on first paint before app.js runs');
    assert.equal(state.position,'fixed');
    assert.ok(state.width>=state.viewportWidth-1&&state.height>=state.viewportHeight-1,'startup screen must cover the viewport: '+JSON.stringify(state));
    assert.equal(state.role,'progressbar');
    assert.equal(state.valuenow,null,'pre-JS progress bar must be indeterminate');
    assert.match(state.statusText,/Loading application modules/i);
    assert.equal(state.entryCount,1);
    assert.equal(state.spinnerVisible,true);
    assert.deepEqual(await evaluate(`${themeAudit}(document.getElementById('startup-screen'))`),{grounds:[],text:[]});

    await command('Emulation.setDeviceMetricsOverride',{width:390,height:844,deviceScaleFactor:1,mobile:true});
    const mobile=await evaluate('({scroll:document.documentElement.scrollWidth,client:document.documentElement.clientWidth,card:document.querySelector(".startup-card").getBoundingClientRect().width})');
    assert.ok(mobile.scroll<=mobile.client+1,JSON.stringify(mobile));
    assert.ok(mobile.card<=390,JSON.stringify(mobile));
  });
});

test('startup wait screen renders progress bar, live activity log, contrast, failure recovery and dismissal',options,async()=>{
  const stripped=srcIndex.replace(/<script\b[^>]*>[\s\S]*?<\/script>/gi,'');
  await withBrowserPage(stripped,async(evaluate,command)=>{
    // Static HTML without app.js script keeps startup screen hidden for layout tests.
    assert.equal(await evaluate("document.getElementById('startup-screen').checkVisibility()"),false);

    await evaluate(`(async()=>{
      const {setupStartupScreen}=await import('/startup-screen.js');
      window.__clock=95;
      window.__reloaded=0;
      window.__startup=setupStartupScreen({now:()=>window.__clock,reload:()=>{window.__reloaded++;},intervalMs:0});
      window.__startup.begin();
    })()`);

    const initial=await evaluate(`({
      bodyState:document.body.dataset.startupState,
      visible:document.getElementById('startup-screen').checkVisibility(),
      position:getComputedStyle(document.getElementById('startup-screen')).position,
      percent:document.getElementById('startup-percent').textContent.trim(),
      valuenow:Number(document.getElementById('startup-progress').getAttribute('aria-valuenow')),
      status:document.getElementById('startup-status').textContent.trim(),
      steps:[...document.querySelectorAll('#startup-log .startup-log-entry')].map(li=>({id:li.dataset.step,state:li.dataset.state,text:li.textContent.trim()})),
    })`);
    assert.equal(initial.bodyState,'loading');
    assert.equal(initial.visible,true);
    assert.equal(initial.position,'fixed');
    assert.ok(initial.valuenow>0&&initial.valuenow<30);
    assert.match(initial.percent,/^\d+%$/);
    assert.match(initial.status,/Verifying session/i);
    assert.equal(initial.steps[0].state,'done');
    assert.equal(initial.steps[1].state,'active');

    await evaluate(`(()=>{
      window.__clock=280;
      window.__startup.finishStep('session','Private pilot · 14 permissions');
      window.__startup.configureMarket(true);
      window.__startup.startStep('preferences','Loading display preferences and perspectives…');
      window.__clock=420;
      window.__startup.finishStep('preferences','America/Chicago');
      window.__startup.startStep('market','Loading market curves and close conventions…');
    })()`);

    const mid=await evaluate(`({
      valuenow:Number(document.getElementById('startup-progress').getAttribute('aria-valuenow')),
      fillWidth:document.getElementById('startup-progress-fill').style.getPropertyValue('--startup-progress'),
      steps:[...document.querySelectorAll('#startup-log .startup-log-entry')].map(li=>({id:li.dataset.step,state:li.dataset.state,text:li.textContent.trim()})),
      elapsed:document.getElementById('startup-elapsed').textContent.trim(),
      text:document.getElementById('startup-screen').innerText,
    })`);
    assert.ok(mid.valuenow>initial.valuenow);
    assert.equal(mid.fillWidth,`${mid.valuenow}%`);
    assert.equal(mid.steps.length,6);
    assert.equal(mid.steps.find(s=>s.id==='session').state,'done');
    assert.match(mid.steps.find(s=>s.id==='session').text,/Private pilot · 14 permissions/);
    assert.equal(mid.steps.find(s=>s.id==='market').state,'active');
    assert.equal(mid.elapsed,'0.4 s');
    assert.doesNotMatch(mid.text,/[0-9a-f]{8}-[0-9a-f]{4}-/i,'startup screen must not show raw UUIDs');
    assert.deepEqual(await evaluate(`${themeAudit}(document.getElementById('startup-screen'))`),{grounds:[],text:[]});

    // Failure keeps #error and #profile-open unobstructed and shows failed step + enabled Reload button.
    await evaluate(`(()=>{
      window.__clock=910;
      const err=document.getElementById('error');
      err.textContent='Market navigation could not be verified.';
      err.hidden=false;
      window.__startup.fail('Market navigation could not be verified.');
    })()`);
    const failed=await evaluate(`({
      bodyState:document.body.dataset.startupState,
      position:getComputedStyle(document.getElementById('startup-screen')).position,
      errorVisible:document.getElementById('error').checkVisibility(),
      profileVisible:document.getElementById('profile-open').checkVisibility(),
      reloadVisible:document.getElementById('startup-reload').checkVisibility(),
      reloadDisabled:document.getElementById('startup-reload').disabled,
      failedStep:document.querySelector('#startup-log .startup-log-entry[data-state=failed]')?.dataset.step??null,
    })`);
    assert.equal(failed.bodyState,'failed');
    assert.notEqual(failed.position,'fixed','failed startup card drops inline so header and #error stay unobstructed');
    assert.equal(failed.errorVisible,true);
    assert.equal(failed.profileVisible,true);
    assert.equal(failed.reloadVisible,true);
    assert.equal(failed.reloadDisabled,false);
    assert.equal(failed.failedStep,'market');
    assert.deepEqual(await evaluate(`${themeAudit}(document.getElementById('startup-screen'))`),{grounds:[],text:[]});

    await evaluate("document.getElementById('startup-reload').click()");
    assert.equal(await evaluate('window.__reloaded'),1);

    await evaluate('window.__startup.dismiss()');
    assert.equal(await evaluate("document.getElementById('startup-screen').checkVisibility()"),false);

    // Fresh successful run hides the wait screen cleanly on complete().
    await evaluate(`(()=>{
      window.__startup=null;
      document.getElementById('startup-screen').hidden=false;
      delete document.body.dataset.startupState;
    })()`);
    await evaluate(`(async()=>{
      const {setupStartupScreen}=await import('/startup-screen.js');
      const s=setupStartupScreen({now:()=>120,intervalMs:0});
      s.begin();s.finishStep('session','Synthetic preview · 5 permissions');s.configureMarket(false);
      s.startStep('workspace','Opening Users & access…',{detail:'Users & access'});
      s.complete();
    })()`);
    assert.equal(await evaluate("document.body.dataset.startupState"),'ready');
    assert.equal(await evaluate("document.getElementById('startup-screen').checkVisibility()"),false);

    await command('Emulation.clearDeviceMetricsOverride');
  });
});

test('hosted sign-in page shows spinner, progress bar and activity log on submit while preserving form inputs',options,async()=>{
  const authHtml=extractAuthAssets();
  await withBrowserPage(authHtml,async(evaluate,command)=>{
    // Prevent real navigation during form submit so we can inspect the wait state in place.
    await evaluate(`(()=>{
      const form=document.getElementById('signin');
      form.addEventListener('submit',event=>event.preventDefault());
      form.querySelector('[name=login]').value='trader_demo';
      form.querySelector('[name=password]').value='synthetic-secret-value';
      form.requestSubmit();
    })()`);
    const waiting=await evaluate(`({
      signinHidden:document.getElementById('signin').hidden,
      inputsDisabled:[...document.querySelectorAll('#signin input')].some(i=>i.disabled),
      waitVisible:document.getElementById('auth-wait').checkVisibility(),
      status:document.getElementById('wait-status').textContent.trim(),
      entries:[...document.querySelectorAll('#wait-log li')].map(li=>({state:li.dataset.state,text:li.textContent.trim()})),
      spinnerVisible:document.querySelector('#auth-wait .spinner')?.checkVisibility()??false,
      progressRole:document.querySelector('#auth-wait [role=progressbar]')?.getAttribute('role')??null,
    })`);
    assert.equal(waiting.signinHidden,true);
    assert.equal(waiting.inputsDisabled,false,'inputs must stay enabled so the browser submits credentials');
    assert.equal(waiting.waitVisible,true);
    assert.equal(waiting.spinnerVisible,true);
    assert.equal(waiting.progressRole,'progressbar');
    assert.match(waiting.status,/Verifying credentials/i);
    assert.ok(waiting.entries.length>=3);
    assert.equal(waiting.entries[0].state,'done');
    assert.equal(waiting.entries[1].state,'active');
    assert.deepEqual(await evaluate(`${themeAudit}(document.body)`),{grounds:[],text:[]});

    await command('Emulation.setDeviceMetricsOverride',{width:390,height:844,deviceScaleFactor:1,mobile:true});
    const mobile=await evaluate('({scroll:document.documentElement.scrollWidth,client:document.documentElement.clientWidth})');
    assert.ok(mobile.scroll<=mobile.client+1,JSON.stringify(mobile));

    // Restoring from bfcache (pageshow with persisted=true) puts the sign-in form back cleanly.
    await evaluate("window.dispatchEvent(new PageTransitionEvent('pageshow',{persisted:true}))");
    assert.equal(await evaluate("document.getElementById('signin').hidden"),false);
    assert.equal(await evaluate("document.getElementById('auth-wait').hidden"),true);

    // Invitation claim flow (#invite=...) switches to the setup wait state and restores #claim on pageshow.
    const origin=await evaluate('location.origin');
    await command('Page.navigate',{url:'about:blank'});
    for(let i=0;i<100&&await evaluate("location.href")!=='about:blank';i++){
      await new Promise(r=>setTimeout(r,20));
    }
    await command('Page.navigate',{url:`${origin}/#invite=synthetic-invite-token`});
    for(let i=0;i<200&&!await evaluate("document.readyState==='complete'&&location.pathname==='/auth'&&document.getElementById('claim')?.hidden===false");i++){
      await new Promise(r=>setTimeout(r,25));
    }
    assert.equal(await evaluate("location.pathname"),'/auth');
    assert.equal(await evaluate("document.getElementById('claim').hidden"),false);
    await evaluate(`(()=>{
      const form=document.getElementById('claim');
      form.addEventListener('submit',event=>event.preventDefault());
      form.querySelector('[name=login]').value='new_trader';
      form.querySelector('[name=name]').value='New Trader';
      form.querySelector('[name=password]').value='synthetic-secret-value';
      form.requestSubmit();
    })()`);
    const claimWaiting=await evaluate(`({
      claimHidden:document.getElementById('claim').hidden,
      waitVisible:document.getElementById('auth-wait').checkVisibility(),
      title:document.getElementById('wait-title').textContent.trim(),
      status:document.getElementById('wait-status').textContent.trim(),
      inputsDisabled:[...document.querySelectorAll('#claim input')].some(i=>i.disabled),
    })`);
    assert.equal(claimWaiting.claimHidden,true);
    assert.equal(claimWaiting.waitVisible,true);
    assert.equal(claimWaiting.title,'Setting up account');
    assert.match(claimWaiting.status,/Verifying invitation/i);
    assert.equal(claimWaiting.inputsDisabled,false);
    await evaluate("window.dispatchEvent(new PageTransitionEvent('pageshow',{persisted:true}))");
    assert.equal(await evaluate("document.getElementById('claim').hidden"),false);
    assert.equal(await evaluate("document.getElementById('signin').hidden"),true);
    assert.equal(await evaluate("document.getElementById('auth-wait').hidden"),true);
  });
});
