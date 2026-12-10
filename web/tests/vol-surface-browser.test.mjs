import test from 'node:test';
import assert from 'node:assert/strict';
import {browserAvailable,browserTestTimeout,withBrowserPage} from './browser-page.mjs';

const page='<link rel="stylesheet" href="/app.css"><section id="vol-surfaces-page"></section>';
const fixture=`
 const {setupVolSurfaces}=await import('/vol-surface-view.js');
 const model='smile_quadratic_log_moneyness_v1',calls=[],errors=[];
 const clock={code:'UTC',kind:'fixed_offset',fixedOffsetSeconds:0,ianaZone:null,tzdbVersion:null};
 const defId='44444444-4444-4444-8444-444444444444';
 const publishedDef={id:defId,version:1,generation:1,state:'published',code:'p_default',name:'Synthetic Surface Default',
  product:{referenceCatalogId:'r1',referenceRevisionId:'r2',code:'p',name:'Synthetic product',exerciseStyle:'american'},
  model,solverPolicy:'american_futures_option_crr_v1',publicationOrder:1,publishedAt:'2026-10-16T15:00:00Z',knownFrom:'2026-10-16T15:00:01Z',
  activeShockDefault:{id:'55555555-5555-4555-8555-555555555555',revision:1,default:{basis:'absolute',amount:'0.01'},effectiveAt:null,knownAt:'2026-10-16T15:00:01Z',reason:'Initial'}};
 let legacy=true,job=null,lose=false,hold=null,release,readReplies=[],historical=false,failLibrary=false,legacySurface=false,configured=false;
 let context={snapshotId:'s',convention:'futures_option_premium_v1',knowledgeMode:'current'};
 const axes=['server_first','server_second'].map(id=>({id,label:id,unit:'server unit',preset:{name:'Server preset',points:[{id:'zero',value:'0',label:'Server zero'}]}}));
 addEventListener('unhandledrejection',e=>errors.push(String(e.reason)));addEventListener('error',e=>errors.push(String(e.error)));
 const sensitivitiesFor=body=>({offered:body?.surfaceDefinition?(configured?{policy:'option_sensitivities_configured_v1',bump:null,volatilityBump:'0.01',priceSettings:{version:'configured_curve_risk_v1',overrides:[]}}:{policy:'option_sensitivities_layers_v1',volatilityBump:'0.01'}):null,clocks:[clock],clockRequired:true});
 const api=async(path,body)=>{
  calls.push({path,body});
  if(path==='vol-surfaces/risk-settings')return {snapshotId:'s',definitionRevisionId:'d',context:{contextId:'risk-cut'},groups:['future'],receipts:body.underlying?[{axisId:'native',size:'0.012345678901234567'}]:[],offers:body.underlying?[{axisId:'native',factor:{coordinate:'market_quote',target:{kind:'contract',curve:{code:'synthetic'},contract:{id:'future'}}},unit:{currency:{code:'USD'},quantity:{code:'MWh'},multiplier:'1'},shockDefault:{status:'missing',size:null,reason:'Configure this curve',sources:[]}}]:[]};
  if(path.startsWith('reference/catalog'))return {definitionRevisionId:'d',rows:[{code:'p',name:'Synthetic product'}],hasMore:false};
  if(path==='vol-surfaces/library'){
   if(failLibrary)throw Error('Synthetic library unavailable');
   return {definitionRevisionId:'d',snapshotId:'s',model,product:body.product??null,offset:0,pageSize:48,surfaces:[],hasMore:false,canFit:true};
  }
  if(path==='vol-surfaces/axes')return {definitionRevisionId:'d',snapshotId:'s',model,initialAxis:axes[0].id,axes,requiresRefit:legacy,canFit:true,job,
   legacy:legacySurface,surfaceDefinition:null,shockDefault:null,definitions:[publishedDef],selectedDefinition:body.surfaceDefinition?publishedDef:null,sensitivities:sensitivitiesFor(body)};
  if(path==='vol-surfaces/read')return {definitionRevisionId:'d',snapshotId:'s',model,state:'notFitted',revision:null,surface:null,canFit:true,job,
   legacy:legacySurface,surfaceDefinition:null,shockDefault:null,definitions:[publishedDef],selectedDefinition:body.surfaceDefinition?publishedDef:null,sensitivities:sensitivitiesFor(body),...await readReplies.shift()};
  if(path==='vol-surfaces/fit'){
   if(hold)await hold;job={id:'job',state:'queued',errorCode:null};
   if(lose){lose=false;throw new TypeError('Failed to fetch');}
   return {jobId:'job',state:'queued'};
  }
  throw Error('Unexpected '+path);
 };
 const view=setupVolSurfaces({api,context:()=>context,historical:()=>historical,zone:()=>'UTC',
  frames:{here:()=>({at:'2026-10-16T16:00:00Z',close:null,closeId:null}),sessionName:s=>s,offered:()=>null,open:()=>{}},chain:()=>{}});
 const $=s=>document.querySelector(s),tick=()=>new Promise(r=>setTimeout(r,0));
 const selectClock=()=>{const c=$('#vol-fit-clock');c.value='UTC';c.dispatchEvent(new Event('change'));};
 const selectDef=async()=>{const d=$('#vol-surface-definition');d.value=defId+'|1';d.dispatchEvent(new Event('change'));await tick();await tick();};
 const completed={id:'job',state:'completed',errorCode:null};
 const fitted={state:'fitted',job:completed,revision:{id:'fit',knownFrom:'2026-11-17T12:00:00Z',inputsRevised:false},
  surfaceDefinition:{id:defId,version:1,code:'p_default',name:'Synthetic Surface Default'},
  shockDefault:{revisionId:'55555555-5555-4555-8555-555555555555',revision:1,basis:'absolute',amount:'0.01',effectiveAt:null},
  surface:{modelId:model,strikeAxis:[],expiries:[],series:[],sensitivities:null,projection:{
   numericalPolicy:'synthetic',normalImplementation:'synthetic',tolerance:'0.01',axes:[...axes,{...axes[0],id:'strike_v1',label:'Strike'}],
   x:{...axes[0],ticks:axes[0].preset.points,reversed:false},depth:{label:'Time',unit:'years',ticks:[]},height:{label:'Volatility',unit:'%',ticks:[]}}}};
 const until=async predicate=>{for(let tries=0;tries<160&&!predicate();tries++)await new Promise(r=>setTimeout(r,25));};
`;
const browser=(name,body,expected)=>test(name,{skip:!browserAvailable,timeout:browserTestTimeout},()=>withBrowserPage(page,async evaluate=>{
 const result=await evaluate(`(async()=>{${fixture}${body}})()`);
 assert.deepEqual(result,expected,await evaluate("document.querySelector('#vol-surface-error')?.textContent"));
}));

browser('configured surface admission transports prepared settings and retries without recomputing them',`
 configured=true;await view.open('p');await selectDef();selectClock();lose=true;
 $('#vol-fit').click();await until(()=>!$('#vol-fit-retry').hidden);$('#vol-fit-retry').click();await tick();await tick();
 const fits=calls.filter(c=>c.path==='vol-surfaces/fit'),reads=calls.filter(c=>c.path==='vol-surfaces/risk-settings');
 const result={reads:reads.length,same:JSON.stringify(fits[0].body)===JSON.stringify(fits[1].body),
  receipt:fits[0].body.resolvedPrices,cut:fits[0].body.preparedContext.contextId,errors};view.leave();return result;
`,{reads:2,same:true,receipt:[{axisId:'native',size:'0.012345678901234567'}],cut:'risk-cut',errors:[]});

browser('Options reviews missing factor settings, submits an explicit override and supports reset',`
 configured=true;await view.open('p');await selectDef();selectClock();
 $('#vol-price-overrides').open=true;$('#vol-price-settings-review').click();await until(()=>$('#vol-price-overrides tbody tr'));
 $('#vol-price-overrides tbody tr').click();$('#vol-price-override').value='0.50';$('#vol-price-override-apply').click();
 const marked=$('#vol-price-overrides').textContent.includes('Override · 0.50');
 $('#vol-price-override-reset').click();const reset=!$('#vol-price-overrides').textContent.includes('Override · 0.50');
 $('#vol-price-override').value='0.75';$('#vol-price-override-apply').click();$('#vol-fit').click();
 await until(()=>calls.some(c=>c.path==='vol-surfaces/fit'));
 const request=calls.find(c=>c.path==='vol-surfaces/fit').body;
 view.leave();return {marked,reset,size:request.sensitivities.priceSettings.overrides[0].size,
 target:request.sensitivities.priceSettings.overrides[0].factor.target.contract.id,errors};
`,{marked:true,reset:true,size:'0.75',target:'future',errors:[]});

browser('legacy surfaces expose a working clock and an explicit refit; lost acknowledgement retries the same command',`
 await view.open('p');
 const initial=[$('#vol-surfaces-page').dataset.state,$('#vol-fit-retry').hidden,!$('#vol-fit').hidden];
 selectClock();$('#vol-fit').click();await tick();
 const withoutDef=[calls.filter(c=>c.path==='vol-surfaces/fit').length,/surface definition/i.test($('#vol-fit-failure').textContent)];
 await selectDef();selectClock();lose=true;$('#vol-fit').click();await tick();await tick();
 const lost=[!$('#vol-fit-retry').hidden,$('#vol-fit').hidden,calls.find(c=>c.path==='vol-surfaces/fit').body.sensitivities.clock.code,calls.find(c=>c.path==='vol-surfaces/fit').body.surfaceDefinition];
 $('#vol-fit-retry').click();await tick();await tick();
 const fits=calls.filter(c=>c.path==='vol-surfaces/fit'),same=JSON.stringify(fits[0].body)===JSON.stringify(fits[1].body);
 const polling=$('#vol-fit-status').textContent;
 view.leave();return {initial,withoutDef,lost,same,polling,errors};
`,{initial:['requiresRefit',true,true],withoutDef:[0,true],lost:[true,true,'UTC',{id:'44444444-4444-4444-8444-444444444444',version:1}],same:true,polling:'Calibrating retained axis inputs…',errors:[]});

browser('an axis edit while fit admission waits preserves the fit status read in the same product and context',`
 legacy=false;await view.open('p');await selectDef();selectClock();
 hold=new Promise(r=>release=r);$('#vol-fit-here').click();await tick();
 const axis=$('#vol-axis');axis.value='server_second';axis.dispatchEvent(new Event('change'));await tick();await tick();
 const before=calls.filter(c=>c.path==='vol-surfaces/read').length;
 release();await tick();await tick();await tick();
 const result={refreshed:calls.filter(c=>c.path==='vol-surfaces/read').length>before,axis:calls.filter(c=>c.path==='vol-surfaces/read').at(-1).body.axis,
  active:/Queued/.test($('#vol-fit-status').textContent),errors};view.leave();return result;
`,{refreshed:true,axis:'server_second',active:true,errors:[]});

browser('a fit completing after the surface cutoff gets one fresh read before its final result is shown',`
 legacy=false;readReplies=[{job:{...completed,state:'running'}},{job:completed},fitted];
 await view.open('p');await until(()=>$('#vol-surfaces-page').dataset.state==='fitted');
 const result={state:$('#vol-surfaces-page').dataset.state,reads:calls.filter(c=>c.path==='vol-surfaces/read').length,errors};
 await new Promise(r=>setTimeout(r,1800));
 result.readsAfter=calls.filter(c=>c.path==='vol-surfaces/read').length;view.leave();return result;
`,{state:'fitted',reads:3,readsAfter:3,errors:[]});

browser('a completed job with no surface after the fresh read stays explicitly not fitted and stops reading',`
 legacy=false;readReplies=[{job:{...completed,state:'running'}},{job:completed},{job:completed}];
 await view.open('p');await until(()=>calls.filter(c=>c.path==='vol-surfaces/read').length===3);
 await new Promise(r=>setTimeout(r,1800));
 const result={state:$('#vol-surfaces-page').dataset.state,reads:calls.filter(c=>c.path==='vol-surfaces/read').length,errors};view.leave();return result;
`,{state:'notFitted',reads:3,errors:[]});

browser('completion while hidden waits for visibility, then reconciles once',`
 legacy=false;let releaseRead;
 readReplies=[{job:{...completed,state:'running'}},new Promise(r=>releaseRead=r),fitted];
 await view.open('p');await until(()=>calls.filter(c=>c.path==='vol-surfaces/read').length===2);
 Object.defineProperty(document,'hidden',{configurable:true,value:true});document.dispatchEvent(new Event('visibilitychange'));
 releaseRead({job:completed});await tick();await tick();
 const whileHidden=calls.filter(c=>c.path==='vol-surfaces/read').length;
 delete document.hidden;document.dispatchEvent(new Event('visibilitychange'));
 await until(()=>$('#vol-surfaces-page').dataset.state==='fitted');
 const result={whileHidden,state:$('#vol-surfaces-page').dataset.state,reads:calls.filter(c=>c.path==='vol-surfaces/read').length,errors};view.leave();return result;
`,{whileHidden:2,state:'fitted',reads:3,errors:[]});

browser('a historical surface keeps its retained cutoff when the operational job is completed',`
 legacy=false;historical=true;context={...context,knowledgeMode:'retained',contextId:'historical'};
 readReplies=[{job:completed},fitted];await view.open('p');
 await new Promise(r=>setTimeout(r,1800));
 const reads=calls.filter(c=>c.path==='vol-surfaces/read');
 const result={state:$('#vol-surfaces-page').dataset.state,reads:reads.length,context:reads[0].body.context,errors};view.leave();return result;
`,{state:'notFitted',reads:1,context:{snapshotId:'s',convention:'futures_option_premium_v1',knowledgeMode:'retained',contextId:'historical'},errors:[]});

browser('leaving during the final completion read discards its answer',`
 legacy=false;let releaseRead;readReplies=[{job:completed},new Promise(r=>releaseRead=r)];
 const opening=view.open('p');await until(()=>calls.filter(c=>c.path==='vol-surfaces/read').length===2);
 view.leave();releaseRead(fitted);await opening;await tick();
 return {restored:$('#vol-surfaces-page').dataset.state==='fitted',controlsHidden:$('#vol-axis-controls').hidden,reads:calls.filter(c=>c.path==='vol-surfaces/read').length,errors};
`,{restored:false,controlsHidden:true,reads:2,errors:[]});

browser('a completion library failure remains visible after the final surface read',`
 legacy=false;let releaseRead;
 readReplies=[{job:{...completed,state:'running'}},{job:completed},new Promise(r=>releaseRead=r)];
 await view.open('p');failLibrary=true;
 await until(()=>calls.filter(c=>c.path==='vol-surfaces/read').length===3);await tick();await tick();
 releaseRead(fitted);await tick();await tick();
 const result={state:$('#vol-surfaces-page').dataset.state,error:$('#vol-surface-error').textContent,errors};view.leave();return result;
`,{state:'error',error:'Synthetic library unavailable',errors:[]});

for(const action of ['leave','reset'])browser(`a fit answer after ${action} does not reread a discarded view`,`
 legacy=false;await view.open('p');await selectDef();selectClock();
 hold=new Promise(r=>release=r);$('#vol-fit-here').click();await tick();
 view.${action}();const before=calls.filter(c=>c.path==='vol-surfaces/read').length;
 release();await tick();await tick();await tick();
 return {extraReads:calls.filter(c=>c.path==='vol-surfaces/read').length-before,controlsHidden:$('#vol-axis-controls').hidden,errors};
`,{extraReads:0,controlsHidden:true,errors:[]});

browser('a pre-0465 legacy fitted surface displays an explicit legacy notice',`
 legacy=false;legacySurface=true;
 readReplies=[{...fitted,job:null,legacy:true,surfaceDefinition:null,shockDefault:null}];
 await view.open('p');await tick();
 const status=$('#vol-fit-status').textContent;
 view.leave();return {legacyNotice:/Legacy surface/i.test(status),errors};
`,{legacyNotice:true,errors:[]});

browser('selecting a published definition exits requiresRefit recovery when that definition does not require refit',`
 legacy=true;
 await view.open('p');
 const stuckBefore=$('#vol-surfaces-page').dataset.state;
 legacy=false;readReplies=[{...fitted,job:null}];
 await selectDef();
 const after=$('#vol-surfaces-page').dataset.state;
 view.leave();return {stuckBefore,after,errors};
`,{stuckBefore:'requiresRefit',after:'fitted',errors:[]});

browser('multiple calibrated surfaces render definitionRequired explicitly and disambiguate duplicate close chips',`
 legacy=false;
 readReplies=[{state:'definitionRequired',ambiguous:true,surface:null,job:null,revision:null}];
 await view.open('p');await tick();
 const state=$('#vol-surfaces-page').dataset.state;
 const prompt=$('#vol-missing').textContent;
 const fitBtn=!!$('#vol-fit-here');
 view.leave();return {state,promptsChoice:/Choose an explicit published surface definition/.test(prompt),fitBtn,errors};
`,{state:'definitionRequired',promptsChoice:true,fitBtn:false,errors:[]});

test('a covered singleton is visible without any market stalk', {skip:!browserAvailable,timeout:browserTestTimeout},()=>
 withBrowserPage('<link rel="stylesheet" href="/app.css"><canvas style="width:800px"></canvas>',async evaluate=>{
  assert.equal(await evaluate(`(async()=>{
   const {drawSurface3d}=await import('/vol-surface-3d.js');
   const canvas=document.querySelector('canvas'),ctx=canvas.getContext('2d');let dots=0;
   const arc=ctx.arc.bind(ctx);ctx.arc=(...args)=>{dots++;arc(...args);};
   const tick=(value,label)=>({id:value,value,label});
   const surface={expiries:[{expiryAt:'2027-01-01',status:'fitted',yearFraction:'0.25',timeLabel:'0.25',nodes:[
    {pointId:'0',axisValue:'0',label:'ATM',logMoneyness:'0',strike:'100',fitted:'0.4',covered:true,reason:null}]}],series:[],
    projection:{x:{id:'log_moneyness_v1',label:'Log-moneyness',unit:'ln(K/F)',reversed:false,ticks:[tick('0','ATM')]},
     depth:{label:'Time to expiry',unit:'years'},height:{label:'Volatility',unit:'%',ticks:[tick('0.3','30'),tick('0.5','50')]}}};
   const drawing=drawSurface3d(canvas,surface,{current:()=>null,subscribe:()=>()=>{},set:()=>{}});
   drawing.dispose();return dots>0;
  })()`),true);
 }));

 test('volatility model and product labels do not show implementation identifiers',{skip:!browserAvailable,timeout:browserTestTimeout},()=>withBrowserPage(page,async evaluate=>{
 const result=await evaluate(`(async()=>{${fixture}await view.open('p');const text=document.querySelector('#vol-surfaces-page').innerText;view.leave();return text;})()`);
 assert.match(result,/Quadratic log-moneyness smile/);assert.doesNotMatch(result,/smile_quadratic_log_moneyness_v1/);
 }));

 test('switching volatility model to Raw SVI displays backend ATM vol, SVI parameters and static-arbitrage violations table in plain language',{skip:!browserAvailable,timeout:browserTestTimeout},()=>withBrowserPage(page,async evaluate=>{
  const result=await evaluate(`(async()=>{
   const {setupVolSurfaces}=await import('/vol-surface-view.js');
   const calls=[],errors=[];
   addEventListener('unhandledrejection',e=>errors.push(String(e.reason)));addEventListener('error',e=>errors.push(String(e.error)));
   const axes=[{id:'log_moneyness_v1',label:'Log-moneyness',unit:'ln(K/F)',reversed:false,preset:{name:'Moneyness',points:[{id:'0',value:'0',label:'ATM'}]}}];
   const sviExpiry={expiryAt:'2027-06-25T19:30:00Z',underlyingCode:'ng_n27',futures:'3.00',status:'fitted',
    parameters:{a:'0.04',b:'0.12',rho:'-0.3',m:'0.01',sigma:'0.2'},atTheMoneyVolatility:'0.3578',points:9,rmsResidual:'0.0004',maxAbsResidual:'0.0008',
    grid:[{strike:'3.00',logMoneyness:'0',fitted:'0.3578'}],atTheMoneyStrike:'3.00',daysToExpiry:'182.5',yearFraction:'0.5',timeLabel:'0.5',
    nodes:[{pointId:'0',axisValue:'0',label:'ATM',logMoneyness:'0',strike:'3.00',fitted:'0.3578',covered:true,reason:null}]};
   const api=async(path,body)=>{
    calls.push({path,body});
    if(path.startsWith('reference/catalog'))return {definitionRevisionId:'d',rows:[{code:'p',name:'Synthetic product'}],hasMore:false};
    if(path==='vol-surfaces/library')return {definitionRevisionId:'d',snapshotId:'s',model:body.model,product:body.product??null,offset:0,pageSize:48,surfaces:[],hasMore:false,canFit:false};
    if(path==='vol-surfaces/axes')return {definitionRevisionId:'d',snapshotId:'s',model:body.model,initialAxis:'log_moneyness_v1',axes,requiresRefit:false,canFit:false,job:null,
     definitions:[],selectedDefinition:null,sensitivities:{offered:null,clocks:[],clockRequired:false}};
    if(path==='vol-surfaces/read')return {definitionRevisionId:'d',snapshotId:'s',model:body.model,state:body.model==='smile_svi_raw_v1'?'fitted':'notFitted',
     revision:body.model==='smile_svi_raw_v1'?{id:'svi-rev',knownFrom:'2026-10-16T16:00:00Z',inputsRevised:false}:null,job:null,canFit:false,
     definitions:[],selectedDefinition:null,sensitivities:{offered:null,clocks:[],clockRequired:false},
     surface:body.model==='smile_svi_raw_v1'?{
      modelId:'smile_svi_raw_v1',strikeAxis:['3.00'],expiries:[sviExpiry],series:[],sensitivities:null,
      projection:{numericalPolicy:'p',normalImplementation:'n',tolerance:'0.0001',axes:[...axes,{...axes[0],id:'strike_v1',label:'Strike'}],
       x:{...axes[0],ticks:axes[0].preset.points},
       depth:{id:'t',label:'Time',unit:'years',ticks:[{id:'0.5',value:'0.5',label:'0.5y'}],reversed:false},
       height:{id:'v',label:'Vol',unit:'%',ticks:[{id:'0.3',value:'0.3',label:'30'},{id:'0.5',value:'0.5',label:'50'}],reversed:false}},
      arbitrage:{
       policy:'report',status:'violations_reported',discreteButterflyChecked:true,continuousButterflyChecked:false,sameUnderlyingCalendarPairsChecked:1,violationCount:1,
       violations:[{kind:'discrete_call_butterfly',underlyingCode:'ng_n27',expiryAt:'2027-06-25T19:30:00Z',laterExpiryAt:null,right:'call',strikes:['2.8','3.0','3.2'],logMoneyness:null,metricValue:'-0.015',boundValue:'0',detail:'Discrete call butterfly spread is negative.'}],
      },
     }:null};
    throw Error('Unexpected '+path);
   };
   const view=setupVolSurfaces({api,context:()=>({snapshotId:'s',convention:'futures_option_premium_v1',knowledgeMode:'current'}),historical:()=>false,zone:()=>'America/New_York',
    frames:{here:()=>({at:'2026-10-16T16:00:00Z',close:null,closeId:null}),sessionName:s=>s,offered:()=>null,open:()=>{}},chain:()=>{}});
   const $=s=>document.querySelector(s),tick=()=>new Promise(r=>setTimeout(r,30));
   await view.open('p');await tick();
   const initialModelSpan=$('#vol-model').textContent;
   const initialSpanTag=$('#vol-model').tagName;
   $('#vol-model-select').value='smile_svi_raw_v1';
   $('#vol-model-select').dispatchEvent(new Event('change'));
   await tick();await tick();
   const sviModelSpan=$('#vol-model').textContent;
   const arbVisible=!$('#vol-arbitrage').hidden;
   const arbText=$('#vol-arbitrage').innerText;
   const stripText=$('#vol-expiry-strip').innerText;
   const statusText=$('#vol-fit-status').innerText;
   const pageText=$('#vol-surfaces-page').innerText;
   const errorText=$('#vol-surface-error').hidden?'':$('#vol-surface-error').textContent;
   view.leave();
   return {
    initialModelSpan,initialSpanTag,sviModelSpan,arbVisible,errorText,
    hasViolationLabel:arbText.includes('Discrete call butterfly convexity'),
    hasUserZoneExpiry:arbText.includes('Jun 25, 2027')&&!arbText.includes('2027-06-25T19:30:00Z'),
    hasAtmVol:stripText.includes('35.78 vol pts')&&stripText.includes('ρ -0.3'),
    hasStatusChip:statusText.includes('Report violations')&&statusText.includes('Violations reported'),
    hasRawIds:/smile_svi_raw_v1|discrete_call_butterfly|violations_reported/.test(pageText),
    sviReadRequested:calls.some(c=>c.path==='vol-surfaces/read'&&c.body.model==='smile_svi_raw_v1'),
    errors,
   };
  })()`);
  assert.deepEqual(result,{
   initialModelSpan:'Quadratic log-moneyness smile · version 1',
   initialSpanTag:'SPAN',
   sviModelSpan:'Raw SVI total-variance smile · version 1',
   arbVisible:true,
   errorText:'',
   hasViolationLabel:true,
   hasUserZoneExpiry:true,
   hasAtmVol:true,
   hasStatusChip:true,
   hasRawIds:false,
   sviReadRequested:true,
   errors:[],
  });
 }));

test('Off-anchor / OTC coordinate panel evaluates unlisted strikes and intermediate expiries via zonedField, prices synthetic OTC Call with slice vegas, refreshes timezone live, and shows zero raw wire enums',{skip:!browserAvailable,timeout:browserTestTimeout},()=>withBrowserPage(page,async evaluate=>{
  const result=await evaluate(`(async()=>{
   const {setupVolSurfaces}=await import('/vol-surface-view.js');
   const {refreshUserTimes}=await import('/user-time-display.js');
   const calls=[],errors=[];
   let zone='UTC';
   addEventListener('unhandledrejection',e=>errors.push(String(e.reason)));addEventListener('error',e=>errors.push(String(e.error)));
   const defId='77777777-7777-4777-8777-777777777777';
   const defSummary={
    id:defId,version:1,code:'nymex_on_otc',name:'NYMEX ON OTC Surface',
    transportWingRule:'model_continuation_v1',arbitragePolicy:'refuse',
    strikeInterpolationPolicy:'residual_cubic_spline_v1',strikeExtrapolationPolicy:'flat_variance_v1',timeInterpolationPolicy:'total_variance_linear_v1',
   };
   const axes=[{id:'strike_v1',label:'Strike',unit:'USD/MMBtu',preset:{name:'Strikes',points:[{id:'3',value:'3.25',label:'3.25'}]},reversed:false}];
   const exp1={expiryAt:'2026-11-06T19:30:00Z',underlyingCode:'nymex_ng_20261201',futures:'3.50',status:'fitted',
    parameters:{a:'0.008',b:'0.010',rho:'-0.3',m:'0.01',sigma:'0.25'},points:7,rmsResidual:'0.001',maxAbsResidual:'0.002',
    grid:[{strike:'3.25',logMoneyness:'-0.074',fitted:'0.39'}],atTheMoneyStrike:'3.50',atTheMoneyVolatility:'0.3900',
    daysToExpiry:'21',yearFraction:'0.057534',timeLabel:'21d',nodes:[{pointId:'3',axisValue:'3.25',label:'3.25',logMoneyness:'-0.074',strike:'3.25',fitted:'0.39',covered:true,reason:null}]};
   const exp2={...exp1,expiryAt:'2026-11-24T19:30:00Z',daysToExpiry:'39',yearFraction:'0.106849',timeLabel:'39d',atTheMoneyVolatility:'0.4100'};
   const api=async(path,body)=>{
    calls.push({path,body});
    if(path.startsWith('reference/catalog'))return {definitionRevisionId:'d',rows:[{code:'nymex_on',name:'NYMEX Henry Hub Natural Gas Option'}],hasMore:false};
    if(path==='vol-surfaces/library')return {definitionRevisionId:'d',snapshotId:'s',model:body.model,product:body.product??null,offset:0,pageSize:48,surfaces:[],hasMore:false,canFit:false};
    if(path==='vol-surfaces/axes')return {definitionRevisionId:'d',snapshotId:'s',model:body.model,initialAxis:'strike_v1',axes,requiresRefit:false,canFit:false,job:null,
     definitions:[],selectedDefinition:null,sensitivities:{offered:null,clocks:[],clockRequired:false}};
    if(path==='vol-surfaces/read')return {definitionRevisionId:'d',snapshotId:'s',model:body.model,state:'fitted',
     revision:{id:'otc-rev',knownFrom:'2026-10-16T16:00:00Z',inputsRevised:false},job:null,canFit:false,
     surfaceDefinition:defSummary,
     shockDefault:{revisionId:'88888888-8888-4888-8888-888888888888',revision:1,basis:'absolute',amount:'0.01',effectiveAt:null},
     definitions:[],selectedDefinition:null,sensitivities:{offered:null,clocks:[],clockRequired:false},
     surface:{modelId:body.model,strikeAxis:['3.25'],expiries:[exp1,exp2],series:[],sensitivities:null,surfaceDefinition:defSummary,
      projection:{numericalPolicy:'p',normalImplementation:'n',tolerance:'0.0001',axes,
       x:{...axes[0],ticks:axes[0].preset.points},
       depth:{id:'t',label:'Time',unit:'years',ticks:[{id:'0.05',value:'0.05',label:'21d'}],reversed:false},
       height:{id:'v',label:'Vol',unit:'%',ticks:[{id:'0.3',value:'0.3',label:'30'},{id:'0.5',value:'0.5',label:'50'}],reversed:false}},
      arbitrage:{policy:'refuse',status:'clean',discreteButterflyChecked:true,continuousButterflyChecked:false,sameUnderlyingCalendarPairsChecked:1,violationCount:0,violations:[]}}};
    if(path==='time/inspect')return {candidates:[{instant:'2026-11-15T19:30:00Z',offset:'+00:00'}]};
    if(path==='vol-surfaces/coordinate')return {
     snapshotId:'s',definitionRevisionId:'d',product:'nymex_on',model:body.model,solverPolicy:'american_futures_option_crr_v1',
     surfaceRevisionId:'otc-rev',valuationAt:'2026-10-16T16:00:00Z',
     coordinate:{
      underlyingCode:'nymex_ng_20261201',strike:'3.37',expiryAt:'2026-11-15T19:30:00Z',futures:'3.50',yearFraction:'0.082192',
      logMoneyness:'-0.037849',volatility:'0.4025',totalVariance:'0.013316',
      strikeMode:'residual_cubic_spline_v1',extrapolated:false,bracketingStrikes:['3.25','3.50'],
      timeMode:'total_variance_linear_v1',
      bracketingSlices:[
       {expiryAt:'2026-11-06T19:30:00Z',underlyingCode:'nymex_ng_20261201',yearFraction:'0.057534',volatility:'0.3910',totalVariance:'0.008796',strikeMode:'residual_cubic_spline_v1',extrapolated:false,bracketingStrikes:['3.25','3.50']},
       {expiryAt:'2026-11-24T19:30:00Z',underlyingCode:'nymex_ng_20261201',yearFraction:'0.106849',volatility:'0.4115',totalVariance:'0.018093',strikeMode:'residual_cubic_spline_v1',extrapolated:false,bracketingStrikes:['3.25','3.50']},
      ],
     },
     policies:{transportWingRule:'model_continuation_v1',arbitragePolicy:'refuse',strikeInterpolationPolicy:'residual_cubic_spline_v1',strikeExtrapolationPolicy:'flat_variance_v1',timeInterpolationPolicy:'total_variance_linear_v1'},
     option:{
      right:'call',exerciseStyle:'american',solverPolicy:'american_futures_option_crr_v1',dynamics:'sticky_moneyness_model_v1',
      discountFactor:'0.9965',priceUnit:'USD/MMBtu',value:'0.2418',priceBump:'0.001',
      deltaMeasure:'sticky_moneyness_delta',delta:'0.6184',gammaMeasure:'sticky_moneyness_gamma',gamma:'0.9412',
      vegaMeasure:'fixed_moneyness_vega',vega:'0.003812',relativeVega:'0.001534',shockBasis:'absolute',shockAmount:'0.01',
      sliceVegas:[
       {expiryAt:'2026-11-06T19:30:00Z',underlyingCode:'nymex_ng_20261201',vega:'0.001420',relativeVega:'0.000572'},
       {expiryAt:'2026-11-24T19:30:00Z',underlyingCode:'nymex_ng_20261201',vega:'0.002392',relativeVega:'0.000963'},
      ],
      calibrationTreePrices:0,
     },
    };
    throw Error('Unexpected '+path);
   };
   const view=setupVolSurfaces({api,context:()=>({snapshotId:'s',convention:'futures_option_premium_v1',knowledgeMode:'current'}),historical:()=>false,zone:()=>zone,
    frames:{here:()=>({at:'2026-10-16T16:00:00Z',close:null,closeId:null}),sessionName:s=>s,offered:()=>null,open:()=>{}},chain:()=>{}});
   const $=s=>document.querySelector(s),tick=()=>new Promise(r=>setTimeout(r,30));
   await view.open('nymex_on');await tick();await tick();
   const cardVisible=!$('#vol-otc-card').hidden;
   const chipText=$('#vol-otc-policy-chip').textContent;

   // Select underlying -> shows 2 listed expiry chips; submitting without dynamics for Call refuses locally.
   $('#vol-otc-underlying').value='nymex_ng_20261201';
   $('#vol-otc-underlying').dispatchEvent(new Event('change'));
   const listedChipCount=document.querySelectorAll('.vol-otc-expiry-chip').length;
   $('#vol-otc-strike').value='3.37';
   $('#vol-otc-expiry').value='2026-11-15T19:30:00';
   $('#vol-otc-option-right').value='call';
   $('#vol-otc-option-right').dispatchEvent(new Event('change'));
   $('#vol-otc-evaluate').click();await tick();
   const missingDynamicsCalls=calls.filter(c=>c.path==='vol-surfaces/coordinate').length;
   const missingDynamicsErr=/volatility dynamics/i.test($('#vol-otc-error').textContent);

   // Select Sticky moneyness and evaluate.
   $('#vol-otc-option-dynamics').value='sticky_moneyness_model_v1';
   $('#vol-otc-evaluate').click();await tick();await tick();
   const coordCall=calls.find(c=>c.path==='vol-surfaces/coordinate');
   const resultText=$('#vol-otc-result').textContent;

   // Switch display timezone live -> refreshDisplay + refreshUserTimes updates instants with zero extra calls and keeps result intact.
   const callsBeforeZone=calls.length;
   zone='America/New_York';
   view.refreshDisplay();
   refreshUserTimes(document,zone);await tick();
   const resultAfterZone=$('#vol-otc-result').textContent;
   const extraCallsOnZone=calls.length-callsBeforeZone;
   const pageText=$('#vol-otc-card').innerText;
   view.leave();
   return {
    cardVisible,
    chipHasPlainPolicy:chipText==='Residual cubic spline (C²) · Flat total variance · Same-underlying linear total variance',
    listedChipCount,
    missingDynamicsCalls,
    missingDynamicsErr,
    sentStrike:coordCall?.body?.strike,
    sentExpiry:coordCall?.body?.expiryAt,
    sentOption:coordCall?.body?.option,
    showsVolPts:resultText.includes('40.25 vol pts'),
    showsStrikeMode:resultText.includes('Residual cubic spline (C²)'),
    showsWingStatus:resultText.includes('Within anchor range'),
    showsTimeMode:resultText.includes('Same-underlying linear total variance'),
    showsOtcOption:resultText.includes('Synthetic OTC Call valuation')&&resultText.includes('Sticky-moneyness delta')&&resultText.includes('Bracketing slice vega decomposition'),
    zoneUpdated:resultText!==resultAfterZone&&/(?:2:30|14:30).*EST/.test(resultAfterZone)&&!resultAfterZone.includes('2026-11-15T19:30:00Z'),
    extraCallsOnZone,
    hasRawEnums:/residual_cubic_spline_v1|flat_variance_v1|total_variance_linear_v1|sticky_moneyness_model_v1|sticky_moneyness_delta|nymex_ng_20261201/.test(pageText),
    errors,
   };
  })()`);
  assert.deepEqual(result,{
   cardVisible:true,
   chipHasPlainPolicy:true,
   listedChipCount:2,
   missingDynamicsCalls:0,
   missingDynamicsErr:true,
   sentStrike:'3.37',
   sentExpiry:'2026-11-15T19:30:00Z',
   sentOption:{right:'call',dynamics:'sticky_moneyness_model_v1'},
   showsVolPts:true,
   showsStrikeMode:true,
   showsWingStatus:true,
   showsTimeMode:true,
   showsOtcOption:true,
   zoneUpdated:true,
   extraCallsOnZone:0,
   hasRawEnums:false,
   errors:[],
  });
 }));
