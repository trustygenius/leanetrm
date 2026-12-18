import test from 'node:test';
import assert from 'node:assert/strict';
import {createServer} from 'node:http';
import {access,constants} from 'node:fs/promises';
import {homedir,tmpdir} from 'node:os';
import {delimiter,join} from 'node:path';
import {spawn} from 'node:child_process';
import {fileURLToPath} from 'node:url';
import {browserAvailable,browserTestTimeout,withBrowserPage} from './browser-page.mjs';

const isExecutable=async target=>{try{await access(target,process.platform==='win32'?constants.F_OK:constants.X_OK);return true;}catch{return false;}};
async function resolveDotnet({env=process.env,home=homedir(),platform=process.platform,pathDelimiter=delimiter,check=isExecutable}={}){
 const bin=platform==='win32'?'dotnet.exe':'dotnet';
 if(env.DOTNET)return(await check(env.DOTNET))?env.DOTNET:null;
 const candidates=[
  ...(env.DOTNET_ROOT?[join(env.DOTNET_ROOT,bin)]:[]),
  ...(env.PATH??'').split(pathDelimiter).filter(Boolean).map(dir=>join(dir,bin)),
  ...(home?[join(home,'.dotnet',bin)]:[]),
 ];
 for(const candidate of candidates)if(await check(candidate))return candidate;
 return null;
}

const apiChecksDll=fileURLToPath(new URL('../../tests/OpenEtrm.Api.Checks/bin/Debug/net10.0/OpenEtrm.Api.Checks.dll',import.meta.url));
const dotnetBin=await resolveDotnet();
const dotnetCliHome=process.env.DOTNET_CLI_HOME||join(tmpdir(),'openetrm-dotnet-home');
const realBackendFormatterAvailable=Boolean(dotnetBin)&&await access(apiChecksDll).then(()=>true,()=>false);

// Independent exact-rational ties-to-even formatter matching OpenEtrm.MarketData.AmountFormat
// so browser tests verify the exact request shape sent to amounts/display and rendered DOM output.
const formatExactScript=`
 function parseFraction(text){
  const slash=text.indexOf('/');
  if(slash>=0)return[BigInt(text.slice(0,slash)),BigInt(text.slice(slash+1))];
  const neg=text.startsWith('-'),body=neg?text.slice(1):text,dot=body.indexOf('.');
  if(dot<0)return[BigInt(text),1n];
  const frac=body.slice(dot+1);
  return[(neg?-1n:1n)*BigInt(body.slice(0,dot)+frac),10n**BigInt(frac.length)];
 }
 function formatDisplay(req){
  const places=req.decimalPlaces,scale=10n**BigInt(places);
  const[num,den]=parseFraction(req.value);
  const neg=num<0n,absNum=(neg?-num:num)*scale;
  let q=absNum/den;const rem=absNum%den,twice=rem*2n;
  if(twice>den||(twice===den&&q%2n===1n))q+=1n;
  const signed=q===0n?0n:neg?-q:q;
  const whole=q/scale,frac=q%scale;
  const grouped=whole.toString().replace(/\\B(?=(\\d{3})+(?!\\d))/g,',');
  let suffix=places===0?'':frac.toString().padStart(places,'0');
  if(req.trimTrailingZeros)suffix=suffix.replace(/0+$/,'');
  return(signed<0n?'-':'')+grouped+(suffix?'.'+suffix:'');
 }
`;

test('Settlement and P&L formats rational fractions, 15-decimal values, negatives and ties-to-even at currency precision while preserving exact evidence',{skip:!browserAvailable,timeout:browserTestTimeout},()=>withBrowserPage('<div id="editor-shelf"></div><div id="host"></div>',async evaluate=>{
 const result=await evaluate(`(async()=>{
  ${formatExactScript}
  const {setupSwapSettlement}=await import('/swap-settlement.js');
  const displayRequests=[];
  const fraction='111559817144503455859/497000000000000000'; // 224.46643288632486... -> 224.47
  const negFraction='-4500188209039799630727950060251926939852123/200000000000000000000000000000000000000000'; // -22.500941... -> -22.50
  const longDecimal='-1836.68237404654315'; // -> -1,836.68
  const tieEvenDown='2.005'; // -> 2.00
  const tieEvenUp='-2.015'; // -> -2.02
  const tinyNegative='-1/1000'; // -> 0.00 (never -0.00)
  const detail={
   state:{tradeId:'tr-175',revision:1,tradeReference:'TR-000175'},
   context:{contextId:'ctx-1'},
   asOf:'2026-12-11T21:00:00Z',
   canAmend:true,
   currency:{code:'usd'},
   currencyLabel:'USD',
   decimalPlaces:2,
   roundingPolicy:'currency_minor_units_to_even_v1',
   settlement:{version:1,occurrences:[],determinations:[{id:'d1',exactAmount:fraction}]},
   balances:[{determinationId:'d1',membershipOrdinal:0,deliveryFrom:'2026-11-01',deliveryTo:'2026-12-01',ordinal:1,dueAt:'2026-12-18T00:00:00Z',amount:'-1234.5',applied:'-234.5',outstanding:'-1000'}],
   cashMovements:[{id:'c1',determinationId:'d1',recordKind:'payment',allocations:[{determinationId:'d1',amount:'-234.5'}],amount:'-234.5',reversalAmount:'234.5',effectiveAt:'2026-12-11T18:00:00Z',reference:'WIRE-1',canReverse:true}],
   valuation:{
    remainingValue:fraction,
    determinedOutstanding:'-1000',
    determinedPv:longDecimal,
    dueBalance:tieEvenDown,
    realized:tieEvenUp,
    unrealized:negFraction,
    netCash:'-234.5',
    corrections:tinyNegative,
    roundingEffect:'7/200', // 0.035 -> 0.04
    estimatedRemainingPv:fraction,
    payments:[{membershipOrdinal:0,ordinal:0,deliveryFrom:'2026-12-01',deliveryTo:'2027-01-01',paymentAt:'2027-01-18T00:00:00Z',completionAt:'2027-01-01T00:00:00Z',state:'Projected',final:false,realized:false,contractualAmount:longDecimal,remainingValue:fraction}],
   },
  };
  const pnlResponse={
   report:{
    overlaps:'Synthetic overlaps note.',
    trades:[{
     bridge:{
      economicPnl:fraction,
      remainingValueMovement:negFraction,
      netCashMovement:longDecimal,
      realizedTransfer:'5/200', // 0.025 -> 0.02
      unrealizedMovement:'-7/200', // -0.035 -> -0.04
     },
     transitions:[{membershipOrdinal:0,deliveryFrom:'2026-12-01',deliveryTo:'2027-01-01',openingState:'Projected',closingState:'Projected',forecastToFinal:false,openingPv:longDecimal,closingPv:fraction}],
    }],
   },
  };
  const beforeDetail=JSON.stringify(detail);
  const view=setupSwapSettlement({
   api:async(path,body)=>{
    if(path==='swaps/settlement/inspect')return detail;
    if(path==='workspace/navigation')return{frames:[]};
    if(path==='swaps/settlement/pnl')return pnlResponse;
    if(path==='amounts/display'){displayRequests.push(...body);return body.map(formatDisplay);}
    throw Error('Unexpected operation '+path);
   },
   act:async work=>work(),
   busy:()=>false,
   zone:()=>'UTC',
   context:()=>({snapshotId:'snap-1'}),
   pending:()=>undefined,
   host:()=>document.querySelector('#host'),
  });
  await view.open('tr-175');
  document.querySelector('#swap-settlement-opening').click();
  const policy=document.querySelector('#swap-pnl-contract-policy');
  policy.value='reject_contract_changes_v1';
  policy.dispatchEvent(new Event('change'));
  document.querySelector('#swap-settlement-reconcile').click();
  for(let i=0;i<20&&!document.querySelector('#swap-settlement-bridge table');i++)await new Promise(r=>setTimeout(r,10));
  const cells=selector=>[...document.querySelectorAll(selector+' tbody tr')].map(tr=>[...tr.querySelectorAll('td')].map(td=>({text:td.textContent,title:td.title})));
  const options=selector=>[...document.querySelectorAll(selector+' thead select option')].map(o=>o.textContent);
  return{
   detailUnchanged:JSON.stringify(detail)===beforeDetail,
   displayRequests,
   summary:cells('#swap-settlement > div:nth-of-type(2)'),
   summaryOptions:options('#swap-settlement > div:nth-of-type(2)'),
   payments:cells('#swap-settlement-payments'),
   balances:cells('#swap-settlement-balances'),
   cash:cells('#swap-settlement-cash'),
   bridge:cells('#swap-settlement-bridge > .regular-table-scroll'),
   transitions:cells('#swap-settlement-bridge > div:last-of-type'),
   evidencePre:document.querySelector('#swap-settlement details pre.swap-evidence')?.textContent??'',
   allVisibleTdText:[...document.querySelectorAll('#swap-settlement tbody td')].map(td=>td.textContent).join(' | '),
   allOptionText:[...document.querySelectorAll('#swap-settlement thead select option')].map(o=>o.textContent).join(' | '),
   searchMatchesFormatted:(()=>{
    const search=document.querySelector('#swap-settlement > div:nth-of-type(2) .table-search');
    search.value='224.47';search.dispatchEvent(new Event('input'));
    const shown=[...document.querySelectorAll('#swap-settlement > div:nth-of-type(2) tbody tr')].filter(tr=>!tr.hidden).map(tr=>tr.querySelector('td').textContent);
    search.value='';search.dispatchEvent(new Event('input'));
    return shown;
   })(),
  };
 })()`);
 assert.equal(result.detailUnchanged,true,'raw settlement payload must remain untouched');
 assert.ok(result.displayRequests.length>0,'amounts/display must be called for settlement amounts');
 assert.ok(result.displayRequests.every(r=>r.decimalPlaces===2&&r.tick===null&&r.trimTrailingZeros===false),'all settlement amounts must request 2dp USD formatting without trimming trailing zeros');
 const summaryByName=Object.fromEntries(result.summary.map(([name,amt])=>[name.text,amt]));
 assert.equal(summaryByName['Remaining contractual value'].text,'224.47');
 assert.equal(summaryByName['Remaining contractual value'].title,'111559817144503455859/497000000000000000');
 assert.equal(summaryByName['Unrealized trading P&L'].text,'-22.50');
 assert.equal(summaryByName['Estimated remaining PV'].text,'224.47');
 assert.equal(summaryByName['PV of determined outstanding'].text,'-1,836.68');
 assert.equal(summaryByName['PV of determined outstanding'].title,'-1836.68237404654315');
 assert.equal(summaryByName['Due / overdue balance'].text,'2.00');
 assert.equal(summaryByName['Realized trading P&L'].text,'-2.02');
 assert.equal(summaryByName['Corrections'].text,'0.00');
 assert.equal(summaryByName['Rounding effect'].text,'0.04');
 assert.equal(summaryByName['Determined outstanding'].text,'-1,000.00');
 assert.equal(summaryByName['Actual net cash received'].text,'-234.50');
 assert.equal(result.payments[0][1].text,'-1,836.68');
 assert.equal(result.payments[0][2].text,'224.47');
 assert.equal(result.balances[0][1].text,'-1,234.50');
 assert.equal(result.balances[0][2].text,'-1,000.00');
 assert.match(result.balances[0][0].text,/applied -234\.50 USD/);
 assert.equal(result.cash[0][1].text,'-234.50');
 assert.match(result.cash[0][0].text,/-234\.50 USD/);
 const bridgeByName=Object.fromEntries(result.bridge.map(([name,amt])=>[name.text,amt]));
 assert.equal(bridgeByName['Economic P&L'].text,'224.47');
 assert.equal(bridgeByName['Change in remaining value'].text,'-22.50');
 assert.equal(bridgeByName['Change in cumulative contractual cash'].text,'-1,836.68');
 assert.equal(bridgeByName['Realized trading transfer'].text,'0.02');
 assert.equal(bridgeByName['Change in unrealized trading P&L'].text,'-0.04');
 assert.equal(result.transitions[0][1].text,'-1,836.68');
 assert.equal(result.transitions[0][2].text,'224.47');
 assert.ok(!result.allVisibleTdText.includes('/497000000000000000'),'no raw rational fractions in visible table cells');
 assert.ok(!result.allVisibleTdText.includes('-1836.68237404654315'),'no 15-decimal raw amounts in visible table cells');
 assert.ok(!result.allOptionText.includes('/497000000000000000'),'no raw rational fractions in column filter options');
 assert.ok(!result.allOptionText.includes('-1836.68237404654315'),'no 15-decimal raw amounts in column filter options');
 assert.deepEqual(result.searchMatchesFormatted,['Remaining contractual value','Estimated remaining PV']);
 assert.ok(result.evidencePre.includes('111559817144503455859/497000000000000000'),'raw evidence details retain full exact precision');
}));

test('Settlement and P&L respects non-2-decimal currency precision such as 0 decimal places',{skip:!browserAvailable,timeout:browserTestTimeout},()=>withBrowserPage('<div id="editor-shelf"></div><div id="host"></div>',async evaluate=>{
 const result=await evaluate(`(async()=>{
  ${formatExactScript}
  const {setupSwapSettlement,lifecycleMeasures}=await import('/swap-settlement.js');
  const displayRequests=[];
  const detail={
   state:{tradeId:'tr-jpy',revision:1,tradeReference:'TR-JPY-1'},
   context:{contextId:'ctx-jpy'},
   asOf:'2026-12-11T21:00:00Z',
   canAmend:true,
   currency:{code:'jpy'},
   currencyLabel:'JPY',
   decimalPlaces:0,
   roundingPolicy:'currency_minor_units_to_even_v1',
   settlement:{version:1,occurrences:[],determinations:[]},
   balances:[],
   cashMovements:[],
   valuation:{...Object.fromEntries(lifecycleMeasures.map(([,k])=>[k,'0'])),remainingValue:'2469/2',unrealized:'-2467/2',estimatedRemainingPv:'1234.6',payments:[]},
  };
  const view=setupSwapSettlement({
   api:async(path,body)=>{
    if(path==='swaps/settlement/inspect')return detail;
    if(path==='workspace/navigation')return{frames:[]};
    if(path==='amounts/display'){displayRequests.push(...body);return body.map(formatDisplay);}
    throw Error('Unexpected operation '+path);
   },
   act:async work=>work(),busy:()=>false,zone:()=>'UTC',context:()=>({snapshotId:'snap-jpy'}),pending:()=>undefined,host:()=>document.querySelector('#host'),
  });
  await view.open('tr-jpy');
  const rows=Object.fromEntries([...document.querySelectorAll('#swap-settlement > div:nth-of-type(2) tbody tr')].map(tr=>{
   const[name,amt]=[...tr.querySelectorAll('td')];return[name.textContent,amt.textContent];
  }));
  return{displayRequests,rows};
 })()`);
 assert.ok(result.displayRequests.every(r=>r.decimalPlaces===0&&r.trimTrailingZeros===false));
 assert.equal(result.rows['Remaining contractual value'],'1,234'); // 1234.5 ties to even -> 1,234
 assert.equal(result.rows['Unrealized trading P&L'],'-1,234'); // -1233.5 ties to even -> -1,234
 assert.equal(result.rows['Estimated remaining PV'],'1,235');
}));

test('TR-000176 ~15-decimal USD values format to 2 contractual decimal places while preserving exact precision in tooltips and evidence',{skip:!browserAvailable,timeout:browserTestTimeout},()=>withBrowserPage('<div id="editor-shelf"></div><div id="host"></div>',async evaluate=>{
 const result=await evaluate(`(async()=>{
  ${formatExactScript}
  const {setupSwapSettlement}=await import('/swap-settlement.js');
  const displayRequests=[];
  const pos15='12345.678901234567891'; // -> 12,345.68
  const neg15='-9876.543210987654321'; // -> -9,876.54
  const belowHalf15='0.004999999999999'; // -> 0.00
  const aboveHalf15='0.005000000000001'; // -> 0.01
  const tinyNeg15='-0.000000000000001'; // -> 0.00
  const detail={
   state:{tradeId:'tr-176',revision:1,tradeReference:'TR-000176'},
   context:{contextId:'ctx-176'},
   asOf:'2026-12-11T21:00:00Z',
   canAmend:true,
   currency:{code:'usd'},
   currencyLabel:'USD',
   decimalPlaces:2,
   roundingPolicy:'currency_minor_units_to_even_v1',
   settlement:{version:1,occurrences:[],determinations:[{id:'d176',exactAmount:pos15}]},
   balances:[{determinationId:'d176',membershipOrdinal:0,deliveryFrom:'2026-11-01',deliveryTo:'2026-12-01',ordinal:1,dueAt:'2026-12-18T00:00:00Z',amount:pos15,applied:belowHalf15,outstanding:neg15}],
   cashMovements:[{id:'c176',determinationId:'d176',recordKind:'payment',allocations:[{determinationId:'d176',amount:aboveHalf15}],amount:aboveHalf15,reversalAmount:tinyNeg15,effectiveAt:'2026-12-11T18:00:00Z',reference:'WIRE-176',canReverse:true}],
   valuation:{
    remainingValue:pos15,
    determinedOutstanding:neg15,
    determinedPv:neg15,
    dueBalance:belowHalf15,
    realized:aboveHalf15,
    unrealized:pos15,
    netCash:aboveHalf15,
    corrections:tinyNeg15,
    roundingEffect:belowHalf15,
    estimatedRemainingPv:neg15,
    payments:[{membershipOrdinal:0,ordinal:0,deliveryFrom:'2026-12-01',deliveryTo:'2027-01-01',paymentAt:'2027-01-18T00:00:00Z',completionAt:'2027-01-01T00:00:00Z',state:'Projected',final:false,realized:false,contractualAmount:pos15,remainingValue:neg15}],
   },
  };
  const view=setupSwapSettlement({
   api:async(path,body)=>{
    if(path==='swaps/settlement/inspect')return detail;
    if(path==='workspace/navigation')return{frames:[]};
    if(path==='amounts/display'){displayRequests.push(...body);return body.map(formatDisplay);}
    throw Error('Unexpected operation '+path);
   },
   act:async work=>work(),busy:()=>false,zone:()=>'UTC',context:()=>({snapshotId:'snap-176'}),pending:()=>undefined,host:()=>document.querySelector('#host'),
  });
  await view.open('tr-176');
  const summary=Object.fromEntries([...document.querySelectorAll('#swap-settlement > div:nth-of-type(2) tbody tr')].map(tr=>{
   const[n,a]=[...tr.querySelectorAll('td')];return[n.textContent,{text:a.textContent,title:a.title}];
  }));
  const numericTexts=[...document.querySelectorAll('#swap-settlement tbody td.numeric')].map(td=>td.textContent);
  return{
   status:document.querySelector('#swap-settlement [role="status"]').textContent,
   displayRequests,
   summary,
   numericTexts,
   evidencePre:document.querySelector('#swap-settlement details pre.swap-evidence')?.textContent??'',
  };
 })()`);
 assert.match(result.status,/Contractual precision: 2 decimal places, ties to even/);
 assert.ok(result.displayRequests.every(r=>r.decimalPlaces===2&&r.trimTrailingZeros===false));
 assert.equal(result.summary['Remaining contractual value'].text,'12,345.68');
 assert.equal(result.summary['Remaining contractual value'].title,'12345.678901234567891');
 assert.equal(result.summary['Estimated remaining PV'].text,'-9,876.54');
 assert.equal(result.summary['Estimated remaining PV'].title,'-9876.543210987654321');
 assert.equal(result.summary['Due / overdue balance'].text,'0.00');
 assert.equal(result.summary['Realized trading P&L'].text,'0.01');
 assert.equal(result.summary['Corrections'].text,'0.00');
 assert.ok(result.numericTexts.every(t=>/^-?[\d,]+\.\d{2}$/.test(t)),`expected all numeric cells at 2dp, got ${JSON.stringify(result.numericTexts)}`);
 assert.ok(result.evidencePre.includes('12345.678901234567891'));
}));

test('Settlement and P&L ignores stale formatter replies and surfaces formatter or precision failures instead of raw values',{skip:!browserAvailable,timeout:browserTestTimeout},()=>withBrowserPage('<div id="editor-shelf"></div><div id="host"></div>',async evaluate=>{
 const result=await evaluate(`(async()=>{
  ${formatExactScript}
  const {setupSwapSettlement,lifecycleMeasures}=await import('/swap-settlement.js');
  const staleOpenFraction='111559817144503455859/497000000000000000';
  const staleBridgeFraction='222222222222222222221/497000000000000000';
  const failRefreshFraction='333333333333333333331/497000000000000000';
  const incompleteOpenFraction='444444444444444444441/497000000000000000';
  const badPrecisionFraction='555555555555555555551/497000000000000000';
  const failReconcileFraction='666666666666666666661/497000000000000000';
  const contextChangeDisplayFraction='777777777777777777771/497000000000000000';
  const contextChangeNavFraction='888888888888888888881/497000000000000000';
  const makeDetail=(id,ref,rem,decimalPlaces=2)=>({
   state:{tradeId:id,revision:1,tradeReference:ref},context:{contextId:'ctx-'+id},asOf:'2026-12-11T21:00:00Z',canAmend:true,currency:{code:'usd'},currencyLabel:'USD',decimalPlaces,
   roundingPolicy:'currency_minor_units_to_even_v1',settlement:{version:1,occurrences:[],determinations:[]},balances:[],cashMovements:[],
   valuation:{...Object.fromEntries(lifecycleMeasures.map(([,k])=>[k,'0'])),remainingValue:rem,payments:[]},
  });
  let releaseFirst,releaseBridge,releaseCtxDisplay,releaseCtxNav,failDisplay=false,failReconcileDisplay=false,incompleteDisplay=false,missingPrecision=false,holdCtxDisplay=false,holdCtxNav=false,snapId='snap-1';
  const view=setupSwapSettlement({
   api:async(path,body)=>{
    if(path==='swaps/settlement/inspect'){
     if(missingPrecision)return makeDetail(body.tradeId,'TR-BAD',badPrecisionFraction,null);
     if(failDisplay)return makeDetail(body.tradeId,'TR-FAIL',failRefreshFraction);
     if(incompleteDisplay)return makeDetail(body.tradeId,'TR-INC',incompleteOpenFraction);
     if(holdCtxDisplay)return makeDetail(body.tradeId,'TR-CTX-D',contextChangeDisplayFraction);
     if(holdCtxNav)return makeDetail(body.tradeId,'TR-CTX-N',contextChangeNavFraction);
     return body.tradeId==='tr-a'?makeDetail('tr-a','TR-A',staleOpenFraction):makeDetail('tr-b','TR-B','-1836.68237404654315');
    }
    if(path==='workspace/navigation'){
     if(holdCtxNav)await new Promise(resolve=>{releaseCtxNav=resolve;});
     return{frames:[]};
    }
    if(path==='swaps/settlement/pnl')return{report:{overlaps:'ok',trades:[{bridge:{economicPnl:failReconcileDisplay?failReconcileFraction:staleBridgeFraction},transitions:[]}]}};
    if(path==='amounts/display'){
     if(failDisplay||failReconcileDisplay)throw Error('Backend display unavailable');
     if(incompleteDisplay)return[];
     if(body.some(r=>r.value===staleOpenFraction))await new Promise(resolve=>{releaseFirst=resolve;});
     else if(body.some(r=>r.value===staleBridgeFraction))await new Promise(resolve=>{releaseBridge=resolve;});
     else if(body.some(r=>r.value===contextChangeDisplayFraction))await new Promise(resolve=>{releaseCtxDisplay=resolve;});
     return body.map(formatDisplay);
    }
    throw Error('Unexpected '+path);
   },
   act:async work=>work(),busy:()=>false,zone:()=>'UTC',context:()=>({snapshotId:snapId}),pending:()=>undefined,host:()=>document.querySelector('#host'),
  });
  const snapshot=()=>({
   open:view.isOpen(),
   title:document.querySelector('#swap-settlement-title').textContent,
   status:document.querySelector('#swap-settlement > p[role="status"]').textContent,
   alert:document.querySelector('#swap-settlement [role="alert"]').textContent,
   summary:document.querySelector('#swap-settlement > div:nth-of-type(2)').textContent,
   payments:document.querySelector('#swap-settlement-payments').textContent,
   balances:document.querySelector('#swap-settlement-balances').textContent,
   cash:document.querySelector('#swap-settlement-cash').textContent,
   bridge:document.querySelector('#swap-settlement-bridge').textContent,
   body:document.querySelector('#swap-settlement').textContent,
   openingDisabled:document.querySelector('#swap-settlement-opening').disabled,
   reconcileDisabled:document.querySelector('#swap-settlement-reconcile').disabled,
   refreshDisabled:document.querySelector('#swap-settlement-refresh').disabled,
  });
  // 1. Stale amounts/display from tr-a resolving after opening tr-b must not overwrite tr-b.
  const firstOpen=view.open('tr-a');
  while(!releaseFirst)await new Promise(r=>setTimeout(r,5));
  const secondOpen=view.open('tr-b');
  await secondOpen;
  releaseFirst();
  await firstOpen;
  const afterStaleOpen=snapshot();
  // 2. Stale amounts/display from reconcile resolving after policy change must not render bridge.
  document.querySelector('#swap-settlement-opening').click();
  const policy=document.querySelector('#swap-pnl-contract-policy');
  policy.value='reject_contract_changes_v1';policy.dispatchEvent(new Event('change'));
  document.querySelector('#swap-settlement-reconcile').click();
  while(!releaseBridge)await new Promise(r=>setTimeout(r,5));
  policy.value='closing_context_contract_changes_v1';policy.dispatchEvent(new Event('change'));
  releaseBridge();
  await new Promise(r=>setTimeout(r,20));
  const bridgeAfterStale=document.querySelector('#swap-settlement-bridge').textContent;
  // 3. Formatter error on refresh surfaces visibly, clears prior trade title/tables, disables actions, and recovers on retry.
  failDisplay=true;
  document.querySelector('#swap-settlement-refresh').click();
  await new Promise(r=>setTimeout(r,20));
  const afterFailRefresh=snapshot();
  failDisplay=false;
  document.querySelector('#swap-settlement-refresh').click();
  await new Promise(r=>setTimeout(r,20));
  const afterRetryRefresh=snapshot();
  // 4. Incomplete formatter reply on open clears previously visible TR-B title/tables and unmounts the panel.
  incompleteDisplay=true;
  let incompleteError='';
  try{await view.open('tr-inc');}catch(e){incompleteError=e.message;}
  const afterIncompleteOpen=snapshot();
  incompleteDisplay=false;
  // 5. Missing currency precision on open clears previously visible TR-B title/tables instead of defaulting silently.
  await view.open('tr-b');
  missingPrecision=true;
  let precisionError='';
  try{await view.open('tr-bad');}catch(e){precisionError=e.message;}
  const afterBadPrecisionOpen=snapshot();
  missingPrecision=false;
  // 6. Failed reconcile preserves valid inspection tables while dropping only the bridge and showing the alert.
  await view.open('tr-b');
  document.querySelector('#swap-settlement-opening').click();
  policy.value='reject_contract_changes_v1';policy.dispatchEvent(new Event('change'));
  failReconcileDisplay=true;
  document.querySelector('#swap-settlement-reconcile').click();
  await new Promise(r=>setTimeout(r,20));
  const afterFailReconcile=snapshot();
  failReconcileDisplay=false;
  // 7. Context change while refresh is in flight clears tables and states the context-change message instead of leaving an empty unmessaged panel.
  holdCtxDisplay=true;
  document.querySelector('#swap-settlement-refresh').click();
  while(!releaseCtxDisplay)await new Promise(r=>setTimeout(r,5));
  snapId='snap-2';
  releaseCtxDisplay();
  await new Promise(r=>setTimeout(r,20));
  const afterCtxChangeDisplay=snapshot();
  holdCtxDisplay=false;
  // 8. Context change during workspace/navigation after tables were painted also clears old-context tables and shows the status message.
  await view.open('tr-b');
  holdCtxNav=true;
  document.querySelector('#swap-settlement-refresh').click();
  while(!releaseCtxNav)await new Promise(r=>setTimeout(r,5));
  snapId='snap-3';
  releaseCtxNav();
  await new Promise(r=>setTimeout(r,20));
  const afterCtxChangeNav=snapshot();
  holdCtxNav=false;
  return{afterStaleOpen,bridgeAfterStale,afterFailRefresh,afterRetryRefresh,incompleteError,afterIncompleteOpen,precisionError,afterBadPrecisionOpen,afterFailReconcile,afterCtxChangeDisplay,afterCtxChangeNav};
 })()`);
 assert.equal(result.afterStaleOpen.title,'Settlement and P&L · TR-B');
 assert.ok(result.afterStaleOpen.body.includes('-1,836.68'));
 assert.ok(!result.afterStaleOpen.body.includes('224.47'));
 assert.ok(!result.afterStaleOpen.body.includes('/497000000000000000'));
 assert.equal(result.bridgeAfterStale,'');
 assert.match(result.afterFailRefresh.alert,/Backend display unavailable/);
 assert.equal(result.afterFailRefresh.title,'Settlement and P&L');
 assert.equal(result.afterFailRefresh.summary,'');
 assert.equal(result.afterFailRefresh.payments,'');
 assert.equal(result.afterFailRefresh.balances,'');
 assert.equal(result.afterFailRefresh.cash,'');
 assert.ok(!result.afterFailRefresh.body.includes('-1,836.68'));
 assert.ok(!result.afterFailRefresh.body.includes('TR-B'));
 assert.ok(!result.afterFailRefresh.body.includes('333333333333333333331/497000000000000000'));
 assert.equal(result.afterFailRefresh.openingDisabled,true);
 assert.equal(result.afterFailRefresh.reconcileDisabled,true);
 assert.equal(result.afterFailRefresh.refreshDisabled,false);
 assert.equal(result.afterRetryRefresh.title,'Settlement and P&L · TR-B');
 assert.ok(result.afterRetryRefresh.summary.includes('-1,836.68'));
 assert.match(result.incompleteError,/incomplete/i);
 assert.equal(result.afterIncompleteOpen.open,false);
 assert.equal(result.afterIncompleteOpen.title,'Settlement and P&L');
 assert.equal(result.afterIncompleteOpen.summary,'');
 assert.equal(result.afterIncompleteOpen.payments,'');
 assert.ok(!result.afterIncompleteOpen.body.includes('TR-B'));
 assert.ok(!result.afterIncompleteOpen.body.includes('-1,836.68'));
 assert.ok(!result.afterIncompleteOpen.body.includes('444444444444444444441/497000000000000000'));
 assert.match(result.precisionError,/currency display precision/i);
 assert.ok(!/Choose 0–18/.test(result.precisionError));
 assert.equal(result.afterBadPrecisionOpen.open,false);
 assert.equal(result.afterBadPrecisionOpen.title,'Settlement and P&L');
 assert.equal(result.afterBadPrecisionOpen.summary,'');
 assert.ok(!result.afterBadPrecisionOpen.body.includes('TR-B'));
 assert.ok(!result.afterBadPrecisionOpen.body.includes('-1,836.68'));
 assert.ok(!result.afterBadPrecisionOpen.body.includes('555555555555555555551/497000000000000000'));
 assert.match(result.afterFailReconcile.alert,/Backend display unavailable/);
 assert.equal(result.afterFailReconcile.bridge,'');
 assert.equal(result.afterFailReconcile.title,'Settlement and P&L · TR-B');
 assert.ok(result.afterFailReconcile.summary.includes('-1,836.68'));
 for(const state of [result.afterCtxChangeDisplay,result.afterCtxChangeNav]){
  assert.equal(state.open,true);
  assert.equal(state.title,'Settlement and P&L');
  assert.equal(state.summary,'');
  assert.equal(state.payments,'');
  assert.match(state.status,/Financial context changed\. Refresh settlement before continuing\./);
  assert.equal(state.openingDisabled,true);
  assert.equal(state.reconcileDisabled,true);
  assert.equal(state.refreshDisabled,false);
 }
}));

test('resolveDotnet discovers dotnet portably from DOTNET, DOTNET_ROOT, PATH and home without hard-coded user paths',async()=>{
 const present=set=>async target=>set.has(target);
 assert.equal(await resolveDotnet({env:{DOTNET:'/custom/dotnet',PATH:'/usr/bin'},home:'/home/user',platform:'linux',pathDelimiter:':',check:present(new Set(['/custom/dotnet','/usr/bin/dotnet']))}),'/custom/dotnet');
 assert.equal(await resolveDotnet({env:{DOTNET:'/missing/dotnet',PATH:'/usr/bin'},home:'/home/user',platform:'linux',pathDelimiter:':',check:present(new Set(['/usr/bin/dotnet']))}),null);
 assert.equal(await resolveDotnet({env:{DOTNET_ROOT:'/opt/dotnet',PATH:'/usr/bin'},home:'/home/user',platform:'linux',pathDelimiter:':',check:present(new Set(['/opt/dotnet/dotnet','/usr/bin/dotnet']))}),'/opt/dotnet/dotnet');
 assert.equal(await resolveDotnet({env:{PATH:'/empty:/opt/bin'},home:'/home/user',platform:'linux',pathDelimiter:':',check:present(new Set(['/opt/bin/dotnet']))}),'/opt/bin/dotnet');
 assert.equal(await resolveDotnet({env:{PATH:'/empty'},home:'/home/user',platform:'linux',pathDelimiter:':',check:present(new Set(['/home/user/.dotnet/dotnet']))}),'/home/user/.dotnet/dotnet');
 assert.equal(await resolveDotnet({env:{PATH:''},home:'/home/user',platform:'linux',pathDelimiter:':',check:present(new Set())}),null);
});

test('real backend OpenEtrm.Api UnitOperations.Display formats TR-000175 fractions and TR-000176 15-decimal values end-to-end in Settlement and P&L',{skip:!browserAvailable||!realBackendFormatterAvailable,timeout:browserTestTimeout},async()=>{
 const bridge=createServer(async(req,res)=>{
  res.setHeader('Access-Control-Allow-Origin','*');
  res.setHeader('Access-Control-Allow-Headers','Content-Type');
  if(req.method==='OPTIONS'){res.writeHead(204).end();return;}
  if(req.method!=='POST'||req.url!=='/api/amounts/display'){res.writeHead(404).end();return;}
  const chunks=[];for await(const chunk of req)chunks.push(chunk);
  const body=Buffer.concat(chunks);
  try{
   const stdout=await new Promise((resolve,reject)=>{
    const child=spawn(dotnetBin,['exec',apiChecksDll,'--display-amounts'],{env:{...process.env,DOTNET_CLI_HOME:dotnetCliHome}});
    const out=[],err=[];
    child.stdout.on('data',d=>out.push(d));child.stderr.on('data',d=>err.push(d));
    child.on('error',reject);
    child.on('close',code=>code===0?resolve(Buffer.concat(out).toString('utf8')):reject(Error(Buffer.concat(err).toString('utf8')||`exit ${code}`)));
    child.stdin.end(body);
   });
   res.writeHead(200,{'Content-Type':'application/json'});res.end(stdout.trim());
  }catch(error){
   res.writeHead(400,{'Content-Type':'application/json'});res.end(JSON.stringify({message:String(error)}));
  }
 });
 await new Promise(r=>bridge.listen(0,'127.0.0.1',r));
 const displayUrl=`http://127.0.0.1:${bridge.address().port}/api/amounts/display`;
 try{
  await withBrowserPage('<div id="editor-shelf"></div><div id="host"></div>',async evaluate=>{
   const result=await evaluate(`(async()=>{
    const {setupSwapSettlement,lifecycleMeasures}=await import('/swap-settlement.js');
    const tr175={
     state:{tradeId:'tr-175',revision:1,tradeReference:'TR-000175'},context:{contextId:'ctx-175'},asOf:'2026-12-11T21:00:00Z',canAmend:true,currency:{code:'usd'},currencyLabel:'USD',decimalPlaces:2,
     roundingPolicy:'currency_minor_units_to_even_v1',settlement:{version:1,occurrences:[],determinations:[]},balances:[],cashMovements:[],
     valuation:{...Object.fromEntries(lifecycleMeasures.map(([,k])=>[k,'0'])),remainingValue:'111559817144503455859/497000000000000000',unrealized:'-4500188209039799630727950060251926939852123/200000000000000000000000000000000000000000',estimatedRemainingPv:'111559817144503455859/497000000000000000',payments:[]},
    };
    const tr176={
     state:{tradeId:'tr-176',revision:1,tradeReference:'TR-000176'},context:{contextId:'ctx-176'},asOf:'2026-12-11T21:00:00Z',canAmend:true,currency:{code:'usd'},currencyLabel:'USD',decimalPlaces:2,
     roundingPolicy:'currency_minor_units_to_even_v1',settlement:{version:1,occurrences:[],determinations:[]},balances:[],cashMovements:[],
     valuation:{...Object.fromEntries(lifecycleMeasures.map(([,k])=>[k,'0'])),remainingValue:'12345.678901234567891',unrealized:'-1836.68237404654315',estimatedRemainingPv:'-0.000000000000001',payments:[]},
    };
    let displayCalls=0;
    const view=setupSwapSettlement({
     api:async(path,body)=>{
      if(path==='swaps/settlement/inspect')return body.tradeId==='tr-175'?tr175:tr176;
      if(path==='workspace/navigation')return{frames:[]};
      if(path==='amounts/display'){
       displayCalls++;
       const r=await fetch(${JSON.stringify(displayUrl)},{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify(body)});
       if(!r.ok)throw Error('Real backend display failed: '+await r.text());
       return r.json();
      }
      throw Error('Unexpected '+path);
     },
     act:async work=>work(),busy:()=>false,zone:()=>'UTC',context:()=>({snapshotId:'snap-real'}),pending:()=>undefined,host:()=>document.querySelector('#host'),
    });
    const readSummary=()=>Object.fromEntries([...document.querySelectorAll('#swap-settlement > div:nth-of-type(2) tbody tr')].map(tr=>{const[n,a]=[...tr.querySelectorAll('td')];return[n.textContent,{text:a.textContent,title:a.title}];}));
    await view.open('tr-175');const s175=readSummary();
    await view.open('tr-176');const s176=readSummary();
    return{displayCalls,s175,s176};
   })()`);
   assert.ok(result.displayCalls>=2);
   assert.equal(result.s175['Remaining contractual value'].text,'224.47');
   assert.equal(result.s175['Remaining contractual value'].title,'111559817144503455859/497000000000000000');
   assert.equal(result.s175['Unrealized trading P&L'].text,'-22.50');
   assert.equal(result.s175['Estimated remaining PV'].text,'224.47');
   assert.equal(result.s176['Remaining contractual value'].text,'12,345.68');
   assert.equal(result.s176['Remaining contractual value'].title,'12345.678901234567891');
   assert.equal(result.s176['Unrealized trading P&L'].text,'-1,836.68');
   assert.equal(result.s176['Estimated remaining PV'].text,'0.00');
  });
 }finally{
  await new Promise(r=>bridge.close(r));
 }
});
