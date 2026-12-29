import {openPositions} from './blotter-query.mjs';
import {selectRecentJob} from './risk-history-selection.mjs';
// Risk owns its setup; both entry points show the same exact report widget. All data is the owned synthetic preview's.
import {runJointChecks} from './joint-risk-workspace.mjs';
const off=id=>`document.querySelector('${id}').classList.contains('risk-view-off')`;
export async function run({command,evaluate,wait,click,set,persona,check,shot,idle,fitsWidth,url}){
 await command('Page.enable');await command('Runtime.enable');await command('Emulation.setDeviceMetricsOverride',{width:1440,height:1150,deviceScaleFactor:1,mobile:false});
 const hook=`(()=>{const send=window.fetch;window.__workspaceRiskReads=[];window.__workspaceRiskPosts=[];window.__hideWorkspaceHistory=sessionStorage.getItem('synthetic.risk.hide-history')==='true';sessionStorage.removeItem('synthetic.risk.hide-history');window.fetch=async(input,init)=>{
  const path=String(input),post=(path==='/api/portfolio/risk/jobs'||path==='/api/portfolio/risk/jobs/batch')&&init?.method==='POST';
  if(post)window.__workspaceRiskPosts.push(JSON.parse(init.body));
  let response=await send(input,init);
  if(path==='/api/portfolio/risk/jobs'&&(init?.method??'GET')==='GET'&&response.ok&&(window.__hideWorkspaceHistory||window.__omitWorkspaceJob)){
   const jobs=await response.json();response=new Response(JSON.stringify(window.__hideWorkspaceHistory?[]:jobs.filter(j=>j.id!==window.__omitWorkspaceJob)),{status:200,headers:response.headers});
  }
  if(path.includes('/portfolio/risk')&&response.ok){let data=await response.clone().json();
   if(post&&path==='/api/portfolio/risk/jobs/batch'&&Array.isArray(data.jobs)&&data.jobs.length>0&&window.__completeWorkspaceFirst){
    for(let n=0;n<100;n++){const r=await window.workspaceFetch('/api/portfolio/risk/jobs/'+data.jobs[0].id,undefined,send);const j=await r.json();if(j.state==='completed'){window.__workspaceFirstCompleted=true;break;}await new Promise(r=>setTimeout(r,100));}
   }
   window.__workspaceRiskReads.push({path,data});if(post&&window.__holdWorkspaceReply){window.__heldWorkspaceJob=path==='/api/portfolio/risk/jobs/batch'?data.jobs?.[0]:data;await new Promise(()=>{});}}
  return response;
 };})();`;
 await command('Page.addScriptToEvaluateOnNewDocument',{source:hook});
 await command('Page.navigate',{url});await wait(idle);await persona('risk');
 const frame=await evaluate("(async()=>{const b=await(await window.workspaceFetch('/api/workspace')).json();return b.frames.find(f=>f.at.startsWith('2020-12-18')&&b.initialFrameIds.includes(f.id)).id;})()");
 await set('#snapshot',frame);await wait(idle);
 await evaluate('window.__hideWorkspaceHistory=true');
 await click('#nav-risk');await wait("!document.querySelector('#risk-page').hidden&&"+idle);
 await click('#nav-risk-scenarios');await wait(idle);
 const otherClose=await evaluate("[...document.querySelector('#snapshot').options].map(o=>o.value).filter(v=>v&&v!==document.querySelector('#snapshot').value)[0]??''");
 if(otherClose){const here=await evaluate("document.querySelector('#snapshot').value");await set('#snapshot',otherClose);await wait(idle);
  await check('changing the close on Scenarios & Greeks with no matching report leaves its form open',`document.querySelector('#page-title').textContent==='Scenarios & Greeks'&&document.querySelector('#risk-workspace-editor').open&&!${off('#risk-workspace-editor')}`);
  await set('#snapshot',here);await wait(idle);}
 // P&L explain reads its dates with the header, not with the market catalog, which Risk does not load: the header convention's
 // closes and the working snapshots, and no other convention's close.
 await click('#nav-risk-pnl');await wait(idle);
 const closes="[...document.querySelectorAll('#risk-pnl-view .pnl-close select')]",convention="document.querySelector('#risk-pnl-view .pnl-convention output').textContent";
 const pnlCloses=`({header:document.querySelector('#snapshot').value,convention:${convention},picked:${closes}.map(s=>s.value),offered:${closes}.map(s=>s.options.length),`+
  `fields:[...document.querySelectorAll('#risk-pnl-view > .pnl-controls > label:not([hidden])')].map(l=>l.firstChild.textContent),note:document.querySelector('#risk-pnl-view [role=status]').textContent})`;
 const offersHeader=`(()=>{const [opening,closing]=${closes},listed=[...document.querySelector('#snapshot').options].map(o=>o.value).filter(Boolean),offered=[...closing.options].map(o=>o.value).filter(Boolean);`+
  `const session=document.querySelector('#close-session');`+
  `return closing.value===document.querySelector('#snapshot').value&&offered.length===listed.length&&listed.every(id=>offered.includes(id))&&session.value!==''&&${convention}===session.selectedOptions[0].textContent`+
  `&&(opening.value!==''||offered[0]===closing.value);})()`;
 await check('P&L explain names the header close convention once, lists exactly the dates the header lists and offers the header date with the date before it',offersHeader,pnlCloses);
 // A recorded close as the prior date brings its convention's calendar clock, so none is asked; a working snapshot has none.
 await check('P&L explain labels its dates Prior date and Current date and asks the calendar clock only for a working snapshot as the prior date',
  `(()=>{const fields=${pnlCloses}.fields,prior=${closes}[0].selectedOptions[0].textContent;`+
  `return fields.slice(0,3).join('|')==='Close convention|Prior date|Current date'&&fields.includes('Calendar clock')===prior.startsWith('Working snapshot')&&fields.includes('Time effect');})()`,pnlCloses);
 // The price bump is an advanced setting: closed, and filled with what the backend's policies offer.
 const bump="document.querySelector('#risk-pnl-view .pnl-advanced')";
 await check('P&L explain keeps its price bump in closed Advanced settings, filled with what the backend offers',
  `!!${bump}&&!${bump}.open&&${bump}.querySelector('summary').textContent==='Configured curve settings · agreement within 0.000001 + 0.15 of a delta, 0.1 of a gamma'`,
  `${bump}?.querySelector('summary').textContent`);
 if(otherClose){const here=await evaluate("document.querySelector('#snapshot').value");await set('#snapshot',otherClose);await wait(idle);
  await check('P&L explain follows a header date changed while it is open',offersHeader,pnlCloses);
  await set('#snapshot',here);await wait(idle);}
 await click('#nav-risk');await wait(idle);
 await check('Risk opens on report availability and owns Run risk, with run history in its own view',
  "document.querySelector('#risk-workspace-results').textContent.includes('No report selected')&&document.querySelectorAll('#risk-workspace-results .empty-state button').length===2&&document.querySelector('#risk-workspace-note').textContent.includes('No completed recent report')&&!document.querySelector('#risk-jobs-new').disabled&&document.querySelector('.risk-report-library').classList.contains('risk-view-off')&&!document.querySelector('#snapshot').closest('.date-control').hidden",
  "({results:document.querySelector('#risk-workspace-results').innerText,note:document.querySelector('#risk-workspace-note').innerText,disabled:document.querySelector('#risk-jobs-new').disabled,error:document.querySelector('#error').innerText,dateHidden:document.querySelector('#snapshot').closest('.date-control').hidden})");
 await click('#risk-jobs-new');await wait("!document.querySelector('#workspace-risk-fields').disabled&&"+idle);
 await check('the shared run editor opens inside Risk without loading or opening the Blotter',
  "document.querySelector('#risk-workspace-editor').open&&document.querySelector('#risk-workspace-editor-body').contains(document.querySelector('#workspace-risk-report'))&&document.querySelector('#futures-page').hidden&&new Set([...document.querySelectorAll('[id]')].map(n=>n.id)).size===document.querySelectorAll('[id]').length");
 const catalog="window.__workspaceRiskReads.findLast(r=>r.path==='/api/portfolio/risk/catalog').data";
 // A held contract's target, so the shock moves a held measure and the report draws its chart.
 const target=await evaluate(`${catalog}.heldContractTargets[0]`);
 await click('#workspace-risk-form input[value=custom]');await set('#workspace-risk-factor',target);await set('#workspace-risk-bump','0.05');
 await click('#risk-jobs-new');
 await check('Run risk on an open, edited setup brings it into view and keeps its choices without asking',
  `document.querySelector('#risk-workspace-editor').open&&document.querySelector('#workspace-risk-form input[value=custom]').checked&&document.querySelector('#workspace-risk-factor').value===${JSON.stringify(target)}&&document.querySelector('#workspace-risk-bump').value==='0.05'&&document.querySelector('#risk-page-prompt').hidden`);
 await click('#workspace-risk-run');
 await wait("document.querySelector('#risk-workspace-results canvas')&&"+idle,60000);
 await check('a drawn report replaces the scope status that said none matched',"document.querySelector('#risk-workspace-note').textContent===''");
 const baseline=await evaluate("window.__workspaceRiskReads.findLast(r=>r.path==='/api/portfolio/risk').data");
 await check('Risk shows each moved total\'s delta at display precision with its exact amount beneath it, and its native unit',
  `(()=>{const f=${JSON.stringify(baseline.factors[0])},root=document.querySelector('#risk-workspace-results');const moved=f.totals.filter(t=>[t.values.delta,t.values.gamma,t.values.upPnl,t.values.downPnl].some(v=>!/^-?0+(?:\\.0+)?(?:\\/\\d+)?$/.test(v)));return moved.length>0&&moved.every(t=>[...root.querySelectorAll('td span[title]')].some(n=>n.title===t.values.delta)&&root.textContent.includes(t.values.deltaUnit))&&root.querySelector('[data-chart-kind=bar]')&&root.querySelector('.risk-coverage').dataset.state===${JSON.stringify(baseline.excludedPositions.length?'incomplete':'complete')};})()`,
  `({titles:[...document.querySelectorAll('#risk-workspace-results td span[title]')].map(n=>n.title).slice(0,6),deltas:${JSON.stringify(baseline.factors[0].totals.map(t=>[t.values.display.delta,t.values.delta,t.values.deltaUnit]))},coverage:document.querySelector('#risk-workspace-results .risk-coverage')?.dataset.state,bar:!!document.querySelector('#risk-workspace-results [data-chart-kind=bar]')})`);
 await click('#risk-workspace-results [data-risk-metric=gamma]');
 await check('gamma shows each moved total\'s exact backend gamma beneath its display text, with the squared factor unit',
  `(()=>{const root=document.querySelector('#risk-workspace-results');return ${JSON.stringify(baseline.factors[0].totals)}.filter(t=>[t.values.delta,t.values.gamma,t.values.upPnl,t.values.downPnl].some(v=>!/^-?0+(?:\\.0+)?(?:\\/\\d+)?$/.test(v))).every(t=>[...root.querySelectorAll('td span[title]')].some(n=>n.title===t.values.gamma)&&root.textContent.includes(t.values.gammaUnit));})()`);
 await set('#risk-workspace-results select[aria-label="Risk graphic"]','heatmap');
 await check('the same report has a graphical heatmap with an accessible table and factor drill-through',
  "!!document.querySelector('#risk-workspace-results [data-chart-kind=heatmap] canvas')&&!!document.querySelector('#risk-workspace-results .risk-result-table table')&&!!document.querySelector('#risk-workspace-results [data-risk-factor]')");
 await click('#risk-workspace-results [data-risk-factor]');
 await check('a factor exposes book totals and the positions its shock moves',"document.querySelector('#risk-workspace-results .risk-factor-detail').textContent.includes('Positions this shock moves')&&document.querySelector('#risk-workspace-results .risk-factor-detail table')");
 await shot('risk-workspace-heatmap');

 await openPositions(click,wait);await wait("!document.querySelector('#blotter-risk').disabled&&"+idle,60000);await click('#blotter-risk');await wait("!document.querySelector('#risk-fields').disabled&&"+idle);
 await click('#risk-form input[value=custom]');await set('#risk-factor',target);await set('#risk-bump','0.05');await click('#risk-run');await wait("!document.querySelector('#desk-run').hidden&&"+idle,60000);
 await evaluate("document.querySelector('#desk-risk-full').open=true");await wait("document.querySelector('#desk-risk-full-results canvas')");
 await check('the Blotter renders the same exact financial values through the shared full-report widget',
  `(()=>{const report=window.__workspaceRiskReads.findLast(r=>r.path==='/api/portfolio/risk').data,base=${JSON.stringify(baseline)};return JSON.stringify(report.factors.map(f=>f.totals))===JSON.stringify(base.factors.map(f=>f.totals))&&base.factors[0].totals.filter(t=>[t.values.delta,t.values.gamma,t.values.upPnl,t.values.downPnl].some(v=>!/^-?0+(?:\\.0+)?(?:\\/\\d+)?$/.test(v))).every(t=>[...document.querySelectorAll('#desk-risk-full-results td span[title]')].some(n=>n.title===t.values.delta));})()`);

 await tradeSelection({command,evaluate,wait,click,set,check,shot,idle,url,frame});
 await runJointChecks({command,evaluate,wait,click,set,check,shot,idle,url,frame});
 await click('#nav-risk');await wait(idle);await click('#risk-jobs-new');await wait("!document.querySelector('#workspace-risk-fields').disabled&&"+idle);
 await click('#workspace-risk-form input[value=custom]');await set('#workspace-risk-factor',target);await set('#workspace-risk-bump','0.05');
 await evaluate('window.__hideWorkspaceHistory=false;window.__holdWorkspaceReply=true;document.querySelector("#workspace-risk-queue").click();true');
 await wait("!!window.__heldWorkspaceJob",60000);
 const original=await evaluate('window.__workspaceRiskPosts.at(-1).requestId');
 await check('an in-flight queued write is retained before its response, with the exact original request identity',
  `(()=>{const key=Object.keys(sessionStorage).find(k=>k.startsWith('openetrm.risk.workspace.submission.'));if(!key)return false;const retained=JSON.parse(sessionStorage.getItem(key)),command=retained.parts[0].command;return command.operationId===${JSON.stringify(original)}&&command.path==='portfolio/risk/jobs'&&(()=>{const e=new Event('beforeunload',{cancelable:true});window.dispatchEvent(e);return e.defaultPrevented;})();})()`);
 const before=await evaluate('performance.timeOrigin');await evaluate('setTimeout(()=>location.reload(),0);true');
 for(let n=0;n<100;n++){if(await command('Page.handleJavaScriptDialog',{accept:true}).then(()=>true,()=>false))break;if(await evaluate(`performance.timeOrigin!==${before}`).catch(()=>false))break;await new Promise(r=>setTimeout(r,50));}
 await wait(`performance.timeOrigin!==${before}&&${idle}`,60000);await click('#nav-risk');
 await wait("document.querySelector('#risk-workspace-results canvas')&&"+idle,60000);
 await check('reload reconciles the committed request under its original identity without another queued write',
  `window.__workspaceRiskPosts.length===0&&window.__workspaceRiskReads.some(r=>r.data?.requestId===${JSON.stringify(original)})&&!Object.keys(sessionStorage).some(k=>k.startsWith('openetrm.risk.workspace.submission.'))`);
 const link=await evaluate("document.querySelector('#risk-workspace-results .risk-report-link').href");
 await command('Page.navigate',{url:link});await wait("document.querySelector('#risk-workspace-results canvas')&&"+idle,60000);
 await check('a retained report URL opens directly after reload with its captured context and completed values',
  "location.hash.startsWith('#risk/job/')&&document.querySelector('#risk-workspace-context-note').textContent.startsWith('Retained report:')&&!document.querySelector('#risk-workspace-export').disabled");
 await shot('risk-workspace-retained-report');
 await click('#profile-open');await set('#zone','America/Chicago');await evaluate("document.querySelector('#preferences-form').requestSubmit();true");await wait(idle);
 await check('retained report timestamps follow a changed display zone without repricing',"document.querySelector('#risk-workspace-results .risk-result-heading .field-help').textContent.includes('10:00 AM')");

 // Retained reads work without a header close. A new calculation still requires an explicit selection.
 await set('#snapshot',frame);await wait(idle);

 // Profile's modal must close before asking about Risk edits. Keeping them also restores a declined report address.
 await click('#risk-jobs-new');await wait("!document.querySelector('#workspace-risk-fields').disabled&&"+idle);
 await click('#workspace-risk-form input[value=custom]');await set('#workspace-risk-factor',target);
 await evaluate("const n=document.querySelector('#workspace-risk-bump');n.focus();n.select();");await command('Input.insertText',{text:'0.07'});
 await evaluate(`location.hash=${JSON.stringify(new URL(link).hash)}`);await wait("!document.querySelector('#risk-page-prompt').hidden");await click('#risk-page-prompt button.secondary');
 await check('keeping Risk edits restores the displayed address instead of retaining a declined report link',"!location.hash&&document.querySelector('#workspace-risk-bump').value==='0.07'");
 await click('#profile-open');await set('#profile','trader');await click('#open');await wait("!document.querySelector('#risk-page-prompt').hidden");
 await check('the Risk leave question is reachable outside the Profile modal',"!document.querySelector('#profile-dialog').open&&document.querySelector('#profile-label').textContent==='Risk Analyst'");
 await click('#risk-page-prompt button.secondary');
 await check('keeping Risk edits cancels the account change',"document.querySelector('#profile-label').textContent==='Risk Analyst'&&document.querySelector('#workspace-risk-bump').value==='0.07'");
 await click('#profile-open');await set('#profile','trader');await click('#open');await wait("!document.querySelector('#risk-page-prompt').hidden");await click('#risk-page-prompt button:not(.secondary)');await wait("document.querySelector('#profile-label').textContent==='Trader'&&"+idle);
 await check('discarding setup edits permits account change and clears previous report content',"document.querySelector('#risk-workspace-results').textContent===''&&document.querySelector('#nav-risk').hidden");
 await persona('risk');await set('#snapshot',frame);await wait(idle);await click('#nav-risk');await wait(idle);
 await check('Risk automatically opens the recent completed report matching the selected scope and exact close',"!!document.querySelector('#risk-workspace-results canvas')&&location.hash.startsWith('#risk/job/')&&document.querySelector('#risk-workspace-context-note').textContent.startsWith('Retained report:')");
 // A header close changed on P&L explain can open a retained report, which ends the reload early: the pickers still follow the header.
 if(otherClose){
  await evaluate("history.replaceState(null,'',location.pathname+location.search);true");await set('#snapshot',otherClose);await wait(idle);
  await click('#nav-risk-pnl');await wait(idle);await set('#snapshot',frame);await wait(idle);
  await check('P&L explain follows the header date when the reload opens a retained report',`location.hash.startsWith('#risk/job/')&&${offersHeader}`,pnlCloses);
  await click('#nav-risk');await wait(idle);
 }
 const book=await evaluate("document.querySelector('#risk-workspace-books option').value");await set('#risk-workspace-books',book);await wait(idle);
 await click('#nav-risk-scenarios');await wait(idle);
 await click('#workspace-risk-form input[value=custom]');await set('#workspace-risk-factor',await evaluate(`${catalog}.scenarioTargets.find(t=>t.kind==='contract').id`));await set('#workspace-risk-bump','0.05');await click('#workspace-risk-run');await wait(idle);
 await wait(idle,60000);
 await check('a finished run shows its report',`document.querySelector('#page-title').textContent==='Reports'&&!${off('#risk-workspace-results')}`);
 await check('a Risk-owned book selection reaches the backend and shows only the selected holdings',`(()=>{const report=window.__workspaceRiskReads.findLast(r=>r.path==='/api/portfolio/risk').data;return report.factors.some(f=>f.positions.length>0)&&report.factors.every(f=>f.positions.every(p=>p.bookId===${JSON.stringify(book)}));})()`);
 await set('#risk-workspace-books','');await wait(idle);

 const single=new URL(link).hash.split('/').at(-1);
 await selectRecentJob({wait,set},single,'#workspace-risk-job-history');await wait(idle);
 await check('the embedded retained history updates the report URL to the actual run shown',`location.hash===${JSON.stringify('#risk/job/'+single)}&&document.querySelector('#risk-workspace-results .risk-report-link').hash===location.hash`);

 // Recover from a known sibling, and from first-command replay when history
 // cannot find that admitted sibling. Neither case may select newer inputs.
 let parts;
 for(const lostFirst of [false,true]){
 await click('#risk-jobs-new');await wait("!document.querySelector('#workspace-risk-fields').disabled&&"+idle);await click('#workspace-risk-form input[value=held]');
 await evaluate(`window.__completeWorkspaceFirst=${!lostFirst};window.__workspaceFirstCompleted=false;window.__holdWorkspaceReply=true;${lostFirst?"sessionStorage.setItem('synthetic.risk.hide-history','true');":""}document.querySelector('#workspace-risk-queue').click();true`);await wait(`window.__heldWorkspaceJob?.run?.part===1`,60000);
 const intended=await evaluate("(()=>{const key=Object.keys(sessionStorage).find(k=>k.startsWith('openetrm.risk.workspace.submission.')),r=JSON.parse(sessionStorage.getItem(key));return {id:r.id,context:r.context,parts:r.parts.map((p,i)=>({part:i+1,requestId:p.command?.operationId??p.job?.requestId})),firstCompleted:window.__workspaceFirstCompleted,keptFirstResult:r.parts[0].job?.result!==undefined};})()");
 await check('every multipart identity is retained before dispatch, including completed and unsent ordinals',`(()=>{const r=${JSON.stringify(intended)};return r.parts.length>2&&r.parts.every(p=>!!p.requestId)&&r.firstCompleted===${!lostFirst}&&!r.keptFirstResult;})()`);
 const prior=await evaluate('performance.timeOrigin');await evaluate('setTimeout(()=>location.reload(),0);true');
 for(let n=0;n<100;n++){if(await command('Page.handleJavaScriptDialog',{accept:true}).then(()=>true,()=>false))break;if(await evaluate(`performance.timeOrigin!==${prior}`).catch(()=>false))break;await new Promise(r=>setTimeout(r,50));}
 await wait(`performance.timeOrigin!==${prior}&&${idle}`,60000);await click('#nav-risk');await wait(idle);
 if(await evaluate("!document.querySelector('#workspace-risk-job-retry').hidden"))await click('#workspace-risk-job-retry');
 await wait("document.querySelector('#risk-workspace-results canvas')&&document.querySelector('#workspace-risk-job-parts').textContent.includes('Completed')&&"+idle,60000);
 await evaluate('window.__hideWorkspaceHistory=false');
 parts=await evaluate(`(async()=>{const jobs=await(await window.workspaceFetch('/api/portfolio/risk/jobs')).json();return jobs.filter(j=>j.run?.id===${JSON.stringify(intended.id)}).sort((a,b)=>a.run.part-b.run.part);})()`);
 await check(lostFirst?'an original replay absent from history renews the original batch identity once':'reload hydrates earlier completed reports without re-submitting',
  `(()=>{const intended=${JSON.stringify(intended)},jobs=${JSON.stringify(parts)};return jobs.length===intended.parts.length&&jobs.every(j=>j.state==='completed'&&j.run.parts===intended.parts.length&&['contextId','effectiveOn','knownAt','knownThrough'].every(k=>j.context[k]===intended.context[k]))&&window.__workspaceRiskPosts.length===${lostFirst?1:0}&&(!${lostFirst}||window.__workspaceRiskPosts[0].requestId===intended.id)&&!document.querySelector('#risk-workspace-results').textContent.includes('not yet queued')&&!document.querySelector('#risk-workspace-export').disabled;})()`);
 }
 await evaluate(`location.hash=${JSON.stringify('#risk/job/'+parts[0].id)}`);await wait(idle);
 await evaluate(`window.__omitWorkspaceJob=${JSON.stringify(parts[1].id)};document.querySelector('.risk-report-library').open=true`);
 await click('#risk-jobs-refresh');await wait(idle);
 await click(`[data-risk-job="${parts[0].id}"]`);
 await wait("document.querySelector('#risk-workspace-results .risk-coverage')?.dataset.state==='incomplete'&&"+idle,60000);
 await check('an unlisted real sibling is incomplete and prevents complete-report export',
  "document.querySelector('#risk-workspace-results').textContent.includes('missing from the job history')&&document.querySelector('#risk-workspace-export').disabled");
 await command('Emulation.setDeviceMetricsOverride',{width:390,height:844,deviceScaleFactor:1,mobile:true});
 await evaluate("document.querySelector('#risk-workspace-results').scrollIntoView({block:'start'});");
 await evaluate('new Promise(resolve=>requestAnimationFrame(()=>requestAnimationFrame(resolve)))');
 await shot('risk-workspace-phone');
 await check('Risk controls and graphical widgets fit a phone viewport',fitsWidth,"({width:document.documentElement.clientWidth,scroll:document.documentElement.scrollWidth,wide:[...document.querySelectorAll('#risk-page *')].filter(n=>n.getClientRects().length&&n.getBoundingClientRect().right>document.documentElement.clientWidth+1&&!n.closest('.table-wrap')).slice(0,12).map(n=>({id:n.id,class:n.className,right:n.getBoundingClientRect().right,width:n.getBoundingClientRect().width}))})");
}

async function tradeSelection({command,evaluate,wait,click,set,check,shot,idle,url,frame}){
 await click('#nav-risk');await wait(idle);
 const scopePage="window.__workspaceRiskReads.findLast(r=>r.path==='/api/portfolio/risk/scope').data";
 const book=await evaluate(`${scopePage}.trades.find(t=>t.available).bookId`);
 const portfolio=await evaluate(`${scopePage}.books.find(b=>b.id===${JSON.stringify(book)}).portfolio_id`);
 await set('#risk-workspace-portfolios',portfolio);await wait(idle);
 await set('#risk-workspace-books',book);await wait(idle);
 await check('selecting a portfolio and book lists that book’s trades',
  `(()=>{const page=${scopePage};return page.trades.length>0&&page.trades.every(t=>t.bookId===${JSON.stringify(book)})&&document.querySelector('#risk-workspace-trades').options.length>0&&[...document.querySelectorAll('#risk-workspace-books-picker .scope-option input')].every(o=>page.books.find(b=>b.id===o.value)?.portfolio_id===${JSON.stringify(portfolio)});})()`);
 await set('#risk-workspace-trade-mode','selected');await wait(idle);
 await check('an empty individual selection cannot run whole-book risk',"document.querySelector('#risk-jobs-new').disabled&&document.querySelector('#risk-workspace-trade-help').textContent.includes('Select at least one trade')");
 const trade=await evaluate("[...document.querySelector('#risk-workspace-trades').options].find(o=>!o.disabled).value");
 await set('#risk-workspace-trades',trade);await wait(idle);
 await click('#risk-jobs-new');await wait("!document.querySelector('#workspace-risk-fields').disabled&&"+idle);
 await check('the report setup names the chosen trade before submission',
  `document.querySelector('#workspace-risk-scope').textContent.includes('trade '+${scopePage}.trades.find(t=>t.tradeId===${JSON.stringify(trade)}).tradeReference+' only')`);
 const target=await evaluate("window.__workspaceRiskReads.findLast(r=>r.path==='/api/portfolio/risk/catalog').data.scenarioTargets.find(t=>t.kind==='contract').id");
 await click('#workspace-risk-form input[value=custom]');await set('#workspace-risk-factor',target);await set('#workspace-risk-bump','0.05');await click('#workspace-risk-run');
 // A shock that moves none of the selected trade's measures draws no chart; the report's coverage line shows it is drawn.
 await wait("document.querySelector('#risk-workspace-results .risk-coverage')&&"+idle,60000);
 await check('an individual trade report includes only that trade and labels its captured subset',
  `(()=>{const r=window.__workspaceRiskReads.findLast(r=>r.path==='/api/portfolio/risk').data;return JSON.stringify(r.tradeIds)===${JSON.stringify(JSON.stringify([trade]))}&&r.inputs.positions.length>0&&r.inputs.positions.every(p=>p.tradeId===${JSON.stringify(trade)})&&document.querySelector('#risk-workspace-results').textContent.includes('1 selected trade');})()`);
 await shot('risk-workspace-selected-trade');
 await evaluate('window.__hideWorkspaceHistory=false;true');await click('#workspace-risk-queue');
 await wait("window.__workspaceRiskReads.some(r=>r.path==='/api/portfolio/risk/jobs'&&r.data?.id)&&"+idle,60000);
 const job=await evaluate("window.__workspaceRiskReads.findLast(r=>r.path==='/api/portfolio/risk/jobs'&&r.data?.id).data.id");
 await wait(`window.__workspaceRiskReads.some(r=>r.data?.id===${JSON.stringify(job)}&&r.data?.state==='completed'&&r.data?.result)&&${idle}`,60000);
 await evaluate(`location.hash=${JSON.stringify('#risk/job/'+job)};true`);
 await wait("document.querySelector('#risk-workspace-results .risk-coverage')&&document.querySelector('#risk-workspace-context-note').textContent.startsWith('Retained report:')&&"+idle,60000);
 const origin=await evaluate('performance.timeOrigin');await command('Page.reload');
 try{await wait(`performance.timeOrigin!==${origin}&&document.querySelector('#risk-workspace-results .risk-coverage')&&${idle}`,60000);}
 catch(error){console.error('TRADE_RELOAD_STATE',JSON.stringify(await evaluate(`({origin:performance.timeOrigin,before:${origin},hash:location.hash,busy:document.body.getAttribute('aria-busy'),error:document.querySelector('#error')?.textContent,note:document.querySelector('#risk-workspace-note')?.textContent,result:document.querySelector('#risk-workspace-results')?.textContent})`)));await shot('risk-joint-trade-reload-failure');throw error;}
 await check('a queued trade subset survives a retained link and reload without widening its captured selection',
  `(()=>{const j=window.__workspaceRiskReads.findLast(r=>r.data?.id===${JSON.stringify(job)}&&r.data?.result).data;return JSON.stringify(j.scope.tradeIds)===${JSON.stringify(JSON.stringify([trade]))}&&j.result.inputs.positions.every(p=>p.tradeId===${JSON.stringify(trade)})&&document.querySelector('#risk-workspace-results').textContent.includes('1 selected trade');})()`);
 await set('#snapshot',frame);await wait(idle);
 await set('#risk-workspace-portfolios',portfolio);await wait(idle);await set('#risk-workspace-books',book);await wait(idle);
 await click('#risk-workspace-refresh');await wait(idle);
 await check('a retained subset is never automatically opened as the whole-book report at the same close',
  "document.querySelector('#risk-workspace-trade-mode').value==='all'&&document.querySelector('#risk-workspace-note').textContent.includes('No completed recent report')&&document.querySelector('#risk-workspace-results').textContent.includes('No report selected')",
  "({mode:document.querySelector('#risk-workspace-trade-mode').value,note:document.querySelector('#risk-workspace-note').textContent,results:document.querySelector('#risk-workspace-results').textContent,hash:location.hash,scope:window.__workspaceRiskReads.filter(r=>r.path==='/api/portfolio/risk/scope').map(r=>({count:r.data.total,ctx:r.data.contextId}))})");
 await set('#risk-workspace-books','');await wait(idle);await set('#risk-workspace-portfolios','');await wait(idle);
 await click('#nav-market');await wait(idle);await click('#nav-risk-runs');await wait(idle);
 await check('a Risk view chosen from another page stays when a recent report opens',`document.querySelector('#page-title').textContent==='Run history'&&${off('#risk-workspace-results')}&&!${off('.risk-report-library')}`);
}
