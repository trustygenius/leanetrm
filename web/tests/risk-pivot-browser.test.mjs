import test from 'node:test';
import assert from 'node:assert/strict';
import {browserAvailable,browserTestTimeout,withBrowserPage} from './browser-page.mjs';

// The pivot block of the shared report widget, as Risk and the Blotter draw it. Every amount of the fixtures is written here, and
// each cell is read back by the exact amount its figure carries.
const values=(delta,o={})=>{const amounts={base:'1000',up:'1001',down:'999',upPnl:`${delta}1`,downPnl:`-${delta}1`,delta:String(delta),gamma:`0.${delta}`};
 return {...amounts,display:amounts,currency:'USD',currencyReference:{code:'usd'},deltaUnit:'USD / MMBtu',gammaUnit:'USD / MMBtu²',...o};};
const total=(bookId,book,measure,measureLabel,v)=>({bookId,book,measure,measureLabel,values:v});
const contract=(id,label,curve,from,to,totals)=>({factor:{id,label,coordinate:'market_quote',kind:'contract',unit:'USD / MMBtu',curves:[curve],deliveryFrom:from,deliveryTo:to,
 factor:{coordinate:'market_quote',target:{kind:'contract'}}},bump:'0.1',totals,positions:[]});
const power={deltaUnit:'USD / MWh',gammaUnit:'USD / MWh²'};
const pv=(delta,o)=>total('b-east','Gas East','pv','Present value',values(delta,o));
const twoByThree=[
 contract('p3','PJM West · Mar 2027','pjm_west','2027-03-01','2027-04-01',[pv(60,power)]),
 contract('g2','Henry Hub · Feb 2027','nymex_ng','2027-02-01','2027-03-01',[pv(20)]),
 contract('g1','Henry Hub · Jan 2027','nymex_ng','2027-01-01','2027-02-01',[pv(10)]),
 contract('p1','PJM West · Jan 2027','pjm_west','2027-01-01','2027-02-01',[pv(40,power)]),
 contract('g3','Henry Hub · Mar 2027','nymex_ng','2027-03-01','2027-04-01',[pv(30)]),
];
const twoBooks=[
 contract('jan','Henry Hub · Jan 2027','nymex_ng','2027-01-01','2027-02-01',[total('b-east','Gas East','pv','Present value',values(1)),total('b-east','Gas East','execution_pnl','Execution P&L',values(2)),total('b-west','Gas West','pv','Present value',values(4))]),
 contract('feb','Henry Hub · Feb 2027','nymex_ng','2027-02-01','2027-03-01',[total('b-east','Gas East','pv','Present value',values(8)),total('b-west','Gas West','pv','Present value',values(16)),total('b-west','Gas West','execution_pnl','Execution P&L',values(32))]),
];
const sensitivity=(factors,o={})=>({context:{contextId:'c1'},snapshotId:'s1',scenario:{id:'base',depth:0,isBase:true},excludedPositions:[],projectionPolicies:[],factors,...o});
const run=(report,o={})=>({key:1,queued:false,running:false,retained:true,setupText:'Held contracts',context:{contextId:'c1'},scope:{bookIds:['b-east','b-west'],portfolioIds:[]},parts:[{report,unknown:false,unlisted:false}],...o});

// Draws one run and leaves `pivot()` in the page: what a person reads of the pivot block, or null when the report has none.
const draw=(evaluate,shownRun)=>evaluate(`(async()=>{
 const {setupRiskResults}=await import('/risk-results-view.js');
 const host=document.querySelector('#host');
 setupRiskResults(host,()=>'UTC').show(${JSON.stringify(shownRun)});
 globalThis.pivot=()=>{
  const block=host.querySelector('.risk-result-pivot');if(!block)return null;
  return {summary:block.querySelector('summary').textContent,
   pickers:Array.from(block.querySelectorAll('select'),s=>({name:s.getAttribute('aria-label'),labelled:s.closest('label').textContent.startsWith(s.getAttribute('aria-label')),value:s.value,
    options:Array.from(s.options,o=>o.textContent),disabled:Array.from(s.options).filter(o=>o.disabled).map(o=>o.value)})),
   headers:Array.from(block.querySelectorAll('thead th'),h=>h.textContent),
   rows:Array.from(block.querySelectorAll('tbody tr'),r=>Array.from(r.cells,c=>c.textContent)),
   exact:Array.from(block.querySelectorAll('tbody tr'),r=>Array.from(r.cells).slice(1).map(c=>Array.from(c.querySelectorAll('span[title]'),s=>s.title))),
   status:Array.from(block.querySelectorAll('[role=status]'),s=>s.textContent),
   notes:Array.from(block.querySelectorAll(':scope > p'),p=>p.textContent),
   buttons:Array.from(block.querySelectorAll('button'),b=>b.textContent)};
 };
 globalThis.pick=(axis,value)=>{const s=host.querySelector('.risk-result-pivot select[data-pivot-axis='+axis+']');s.value=value;s.dispatchEvent(new Event('change'));};
 return true;
})()`);
const page='<link rel="stylesheet" href="/app.css"><div id="host" style="width:1100px"></div>';
const browser={skip:!browserAvailable,timeout:browserTestTimeout};

test('a sensitivity report shows its values by curve and delivery period under labelled pickers, each in its own cell and with no total',browser,()=>withBrowserPage(page,async evaluate=>{
 await draw(evaluate,run(sensitivity(twoByThree)));
 const pivot=await evaluate('pivot()');
 assert.equal(pivot.summary,'Pivot · Delta by curve and delivery period');
 const dimensions=['Curve','Delivery period','Book','Measure','Shocked factor'];
 assert.deepEqual(pivot.pickers,[
  {name:'Pivot rows',labelled:true,value:'curve',options:dimensions,disabled:['delivery']},
  {name:'Pivot columns',labelled:true,value:'delivery',options:dimensions,disabled:['curve']}]);
 assert.deepEqual(pivot.headers,['Curve','Jan 2027','Feb 2027','Mar 2027']);
 assert.deepEqual(pivot.rows,[['PJM West','40 · USD / MWh','—','60 · USD / MWh'],['Henry Hub','10 · USD / MMBtu','20 · USD / MMBtu','30 · USD / MMBtu']]);
 assert.deepEqual(pivot.exact,[[['40'],[],['60']],[['10'],['20'],['30']]]);
 assert.ok(![...pivot.headers,...pivot.rows.map(row=>row[0])].some(text=>/total|sum/i.test(text)),'no total row or column');
 assert.match(pivot.notes[0],/independent shock.*not added.*no totals/);
 assert.doesNotMatch(pivot.notes[0],/Volatility/,'a report with curve shocks only says nothing of other shocks');
 assert.deepEqual(pivot.status,[]);
}));

test('the value chosen for the report fills the pivot, and one shared unit moves to its heading',browser,()=>withBrowserPage(page,async evaluate=>{
 await draw(evaluate,run(sensitivity(twoByThree)));
 await evaluate("document.querySelector('#host [data-risk-metric=gamma]').click()");
 let pivot=await evaluate('pivot()');
 assert.equal(pivot.summary,'Pivot · Gamma by curve and delivery period');
 assert.deepEqual(pivot.exact,[[['0.40'],[],['0.60']],[['0.10'],['0.20'],['0.30']]]);
 assert.equal(pivot.rows[0][1],'0.40 · USD / MWh²');
 await evaluate("document.querySelector('#host [data-risk-metric=upPnl]').click()");
 pivot=await evaluate('pivot()');
 assert.equal(pivot.summary,'Pivot · Up P&L by curve and delivery period · USD');
 assert.deepEqual(pivot.rows,[['PJM West','401','—','601'],['Henry Hub','101','201','301']]);
 await evaluate("document.querySelector('#host [data-risk-metric=downPnl]').click()");
 assert.deepEqual((await evaluate('pivot()')).exact,[[['-401'],[],['-601']],[['-101'],['-201'],['-301']]]);
}));

test('picking other dimensions rearranges the same values, and several in one cell are listed with what tells them apart',browser,()=>withBrowserPage(page,async evaluate=>{
 await draw(evaluate,run(sensitivity(twoBooks)));
 let pivot=await evaluate('pivot()');
 assert.deepEqual(pivot.headers,['Curve','Jan 2027','Feb 2027']);
 assert.deepEqual(pivot.exact,[[['1','2','4'],['8','16','32']]]);
 assert.equal(pivot.rows[0][1],'1 · Gas East · Present value2 · Gas East · Execution P&L4 · Gas West · Present value','each value on its own line, none added');
 await evaluate("pick('rows','book')");
 pivot=await evaluate('pivot()');
 assert.equal(pivot.summary,'Pivot · Delta by book and delivery period · USD / MMBtu');
 assert.deepEqual(pivot.pickers.map(p=>[p.value,p.disabled]),[['book',['delivery']],['delivery',['book']]]);
 assert.deepEqual(pivot.headers,['Book','Jan 2027','Feb 2027']);
 assert.deepEqual(pivot.rows,[['Gas East','1 · Present value2 · Execution P&L','8'],['Gas West','4','16 · Present value32 · Execution P&L']]);
 await evaluate("pick('columns','measure')");
 pivot=await evaluate('pivot()');
 assert.deepEqual(pivot.headers,['Book','Present value','Execution P&L']);
 assert.deepEqual(pivot.exact,[[['1','8'],['2']],[['4','16'],['32']]]);
 assert.equal(pivot.rows[0][1],'1 · Henry Hub · Jan 20278 · Henry Hub · Feb 2027');
}));

test('one dimension on both axes shows no table and says to choose two, and a value that is no dimension is not taken',browser,()=>withBrowserPage(page,async evaluate=>{
 await draw(evaluate,run(sensitivity(twoBooks)));
 await evaluate("pick('rows','delivery')");
 let pivot=await evaluate('pivot()');
 assert.deepEqual(pivot.pickers.map(p=>p.value),['delivery','delivery']);
 assert.deepEqual(pivot.status,['Rows and columns are the same dimension. Choose two different dimensions.']);
 assert.deepEqual([pivot.headers,pivot.rows],[[],[]]);
 assert.ok(await evaluate("!!document.querySelector('#host .risk-result-table:not(.risk-result-pivot) table')"),'the report\'s own data table stays');
 await evaluate("pick('columns','book')");
 pivot=await evaluate('pivot()');
 assert.deepEqual([pivot.status,pivot.headers],[[],['Delivery period','Gas East','Gas West']]);
 await evaluate("pick('rows','nothing')");
 pivot=await evaluate('pivot()');
 assert.deepEqual([pivot.pickers.map(p=>p.value),pivot.headers],[['delivery','book'],['Delivery period','Gas East','Gas West']]);
}));

test('a report whose shocks move nothing says so in place of a table',browser,()=>withBrowserPage(page,async evaluate=>{
 const still={...values(0),upPnl:'0',downPnl:'0',delta:'0',gamma:'0'};
 await draw(evaluate,run(sensitivity([contract('jan','Henry Hub · Jan 2027','nymex_ng','2027-01-01','2027-02-01',[total('b-east','Gas East','pv','Present value',{...still,display:still})])])));
 const pivot=await evaluate('pivot()');
 assert.deepEqual([pivot.status,pivot.headers],[['No shock in this report moves a book measure.'],[]]);
}));

const volValues={base:'1000',up:'1050',down:'950',upPnl:'50',downPnl:'-50',vega:'50',display:{base:'1000',up:'1050',down:'950',upPnl:'50',downPnl:'-50',vega:'50'},currency:'USD',currencyReference:{code:'usd'},vegaUnit:'USD / vol pt'};
const volFactor={id:'vol:def1:on:absolute',label:'Synthetic Gas Option (on)',target:{definitionRevisionId:'d1',product:{referenceCatalogId:'c1',referenceRevisionId:'r1',code:'on'}},surfaceRevisionId:'s1',productCode:'on',productName:'Synthetic Gas Option',
 basis:'absolute',measure:'vega',bump:'0.01',bumpConvention:'parallel_vol_surface_absolute_v1',totals:[{bookId:'b-east',book:'Gas East',measure:'futures_option_pv',measureLabel:'Futures option PV',values:volValues}],positions:[]};
const identity={tradeId:'t1',bindingId:'b1',bookId:'b-east',book:'Gas East',tradeReference:'TR-1',instrumentReference:'I-1',instrumentType:'future',measure:'pv',measureLabel:'Present value'};
const jointValues={base:'100',value:'101',pnl:'1',loss:'-1',currency:'USD',currencyReference:{code:'usd'},display:{base:'100',value:'101',pnl:'1',loss:'-1'}};
const joint={kind:'scenarios',request:{convention:'portfolio_joint_risk_v1',scenarios:{id:'named',version:'1',convention:'independent_joint_absolute_curve_scenarios_v1',scenarios:[{id:'up',label:'Joint upward stress',shifts:[{}]}]},derivatives:null},
 baseTotals:[{...identity,value:'100',display:'100',currency:'USD',currencyReference:{code:'usd'}}],axes:[],samples:[{id:'up',label:'Joint upward stress',shifts:[],totals:[{...identity,values:jointValues}],positions:[{...identity,values:jointValues}]}],derivatives:[],
 partitions:[{definitions:{revisionId:'m1'},applicableAxes:[],work:{scenarioCount:2},samples:[{id:'up',unchanged:false,scenario:{id:'child'}}]}]};

test('the pivot appears only for curve shocks: not for a volatility-only, a joint, a running or an unavailable report',browser,()=>withBrowserPage(page,async evaluate=>{
 await draw(evaluate,run(sensitivity([],{volatilityFactors:[volFactor]})));
 assert.equal(await evaluate('pivot()'),null,'volatility shocks only');
 assert.ok(await evaluate("!!document.querySelector('#host .risk-vol-results')"),'the volatility section itself is drawn');
 await draw(evaluate,run({detail:'Holdings',context:{contextId:'c1'},snapshotId:'s1',scenario:{id:'base',depth:0,isBase:true},excludedPositions:[],projectionPolicies:[],inputs:{positions:[identity],markets:[{definitions:{revisionId:'m1'}}]},joint}));
 assert.equal(await evaluate('pivot()'),null,'a joint scenario report');
 assert.match(await evaluate("document.querySelector('#host .risk-result-heading h3').textContent"),/Joint scenario report/);
 await draw(evaluate,run(sensitivity(twoByThree),{running:true}));
 assert.equal(await evaluate('pivot()'),null,'a run still in progress');
 await draw(evaluate,run(sensitivity(twoByThree),{parts:[{failure:'synthetic failure',unknown:false,unlisted:false}]}));
 assert.equal(await evaluate('pivot()'),null,'a run with no report');
 await draw(evaluate,run(sensitivity(twoByThree,{volatilityFactors:[volFactor]})));
 const both=await evaluate('pivot()');
 assert.deepEqual(both.headers,['Curve','Jan 2027','Feb 2027','Mar 2027']);
 assert.match(both.notes[0],/Volatility and FX shocks are not arranged here/);
 assert.ok(!both.rows.flat().some(text=>/Synthetic Gas Option/.test(text)),'a volatility shock is in no pivot cell');
}));

test('more than 36 columns are drawn as a stated window, and a cell of more than 12 values says where the rest are',browser,()=>withBrowserPage(page,async evaluate=>{
 const month=n=>`${2027+Math.floor(n/12)}-${String(n%12+1).padStart(2,'0')}-01`;
 const many=Array.from({length:40},(_,n)=>contract(`f${n}`,`Henry Hub · month ${n+1}`,'nymex_ng',month(n),month(n+1),[pv(n+1)]));
 await draw(evaluate,run(sensitivity(many)));
 let pivot=await evaluate('pivot()');
 assert.equal(pivot.headers.length,37,'the row heading and 36 months');
 assert.deepEqual([pivot.headers[1],pivot.headers[36]],['Jan 2027','Dec 2029']);
 assert.equal(pivot.notes[1],'Columns 1–36 of 40 · display window only. Put delivery period on the rows to see every one.');
 await evaluate("pick('rows','book')");await evaluate("pick('columns','measure')");
 pivot=await evaluate('pivot()');
 assert.equal(pivot.exact[0][0].length,12);
 assert.deepEqual(pivot.exact[0][0].slice(0,3),['1','2','3']);
 assert.match(pivot.rows[0][1],/28 more values are not listed in this cell\. Each is in the data table above\.$/);
}));

test('Swap rows and columns exchanges the two choices and draws the same values transposed',browser,()=>withBrowserPage(page,async evaluate=>{
 await draw(evaluate,run(sensitivity(twoByThree)));
 const swap="document.querySelector('#host .risk-result-pivot button[data-pivot-swap]')";
 assert.deepEqual(await evaluate(`[${swap}.textContent,${swap}.type]`),['Swap rows and columns','button']);
 await evaluate(`${swap}.click()`);
 let pivot=await evaluate('pivot()');
 assert.equal(pivot.summary,'Pivot · Delta by delivery period and curve');
 assert.deepEqual(pivot.pickers.map(p=>[p.value,p.disabled]),[['delivery',['curve']],['curve',['delivery']]]);
 assert.deepEqual(pivot.headers,['Delivery period','PJM West','Henry Hub']);
 assert.deepEqual(pivot.rows.map(row=>row[0]),['Jan 2027','Feb 2027','Mar 2027']);
 assert.deepEqual(pivot.exact,[[['40'],['10']],[[],['20']],[['60'],['30']]]);
 await evaluate(`${swap}.click()`);
 pivot=await evaluate('pivot()');
 assert.deepEqual([pivot.pickers.map(p=>p.value),pivot.headers],[['curve','delivery'],['Curve','Jan 2027','Feb 2027','Mar 2027']]);
 assert.deepEqual(pivot.exact,[[['40'],[],['60']],[['10'],['20'],['30']]]);
}));

test('swapping brings a dimension too wide for the columns onto the rows, and leaves one dimension on both axes as it is',browser,()=>withBrowserPage(page,async evaluate=>{
 const month=n=>`${2027+Math.floor(n/12)}-${String(n%12+1).padStart(2,'0')}-01`;
 const many=Array.from({length:40},(_,n)=>contract(`f${n}`,`Henry Hub · month ${n+1}`,'nymex_ng',month(n),month(n+1),[pv(n+1)]));
 await draw(evaluate,run(sensitivity(many)));
 assert.equal((await evaluate('pivot()')).notes.length,2,'the column window is stated');
 await evaluate("document.querySelector('#host .risk-result-pivot button[data-pivot-swap]').click()");
 let pivot=await evaluate('pivot()');
 assert.deepEqual([pivot.rows.length,pivot.headers,pivot.notes.length],[40,['Delivery period','Henry Hub'],1]);
 assert.deepEqual([pivot.rows[0],pivot.rows[39]],[['Jan 2027','1'],['Apr 2030','40']]);
 await evaluate("pick('columns','delivery')");
 await evaluate("document.querySelector('#host .risk-result-pivot button[data-pivot-swap]').click()");
 pivot=await evaluate('pivot()');
 assert.deepEqual([pivot.pickers.map(p=>p.value),pivot.status],[['delivery','delivery'],['Rows and columns are the same dimension. Choose two different dimensions.']]);
}));
