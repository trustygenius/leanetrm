import {delivery} from './physical-interval-fixture.mjs';
import test from 'node:test';
import assert from 'node:assert/strict';
import {readFile} from 'node:fs/promises';
import {browserAvailable,withBrowserPage} from './browser-page.mjs';

const page=(await readFile(new URL('../src/index.html',import.meta.url),'utf8')).replace('<script type="module" src="/app.js"></script>','');
// What a trades widget's read answers: `count` positions of one synthetic book.
const trades=count=>({context:{contextId:'c1000000-0000-4000-8000-000000000001',effectiveOn:'2020-12-18',knownAt:'2020-12-19T00:00:00Z'},asOf:'2020-12-18T16:00:00Z',total:count,nextOffset:null,
 positions:Array.from({length:count},(_,row)=>({tradeId:'trade-'+row,bindingId:'binding-'+row,revision:1,tradeReference:'TR-'+String(row+1).padStart(6,'0'),bookId:'book',book:'Synthetic',instrumentType:'physical_gas',marketLabel:'Gas',deliveryFrom:'2021-01-01',deliveryTo:'2021-01-02',bookedQuantity:'1',bookedUnit:'MWh'}))});
// A saved layout of `widgets`, one above the other: the id, kind and content of each, and its rows on the Board.
const layout=(arrangement,widgets,h=5)=>JSON.stringify({version:1,arrangement,widgets:widgets.map(([id,kind,config={}],order)=>({id,kind,config,board:{x:0,y:order*h,w:6,h},morning:{section:'missed',order}}))});
async function fixture(work,size){
 await withBrowserPage(page,async(evaluate,command)=>{
  if(size)await command('Emulation.setDeviceMetricsOverride',{width:1440,...size,deviceScaleFactor:1,mobile:false});
  await evaluate(`(async()=>{
   const {setupDashboard}=await import('/dashboard-view.js');
   document.getElementById('market-page').hidden=true;document.getElementById('dashboard-page').hidden=false;
   window.state={version:'one',layout:{version:1,arrangement:'board',widgets:[{id:'first',kind:'power_tools',config:{items:['power']},board:{x:0,y:0,w:6,h:5},morning:{section:'weather_events',order:0}}]}};
   window.calls=[];window.errors=[];window.handler=async(path,body)=>{calls.push({path,body});return structuredClone(state);};
   window.last=Promise.resolve();window.readOnly=false;window.unapplied=false;
   window.dashboard=setupDashboard({api:(...args)=>handler(...args),act:work=>(last=work().catch(e=>errors.push(e.message)).finally(()=>dashboard.sync())),busy:()=>false,historical:()=>readOnly,
    market:()=>{if(unapplied)throw Error('Apply the changed context.');return {navigation:{curves:[]},snapshotId:'snapshot',historical:false,zone:'UTC',close:{at:'2020-12-18T16:00:00Z',label:null,badge:'latest'}};},available:()=>true,open:()=>{},curve:()=>{}});
   await dashboard.load();
   window.drawFrames=async count=>{while(count--)await new Promise(requestAnimationFrame);};
   window.body=id=>document.querySelector('[data-widget-id="'+id+'"] .dashboard-deferred');
   window.heights=()=>Object.fromEntries(state.layout.widgets.map(({id})=>[id,body(id).getBoundingClientRect().height]));
   window.growBodies=()=>{for(const {id} of state.layout.widgets){const more=document.createElement('div');more.style.height='600px';body(id).append(more);}};
  })()`);
  await work(evaluate);
 });
}

test('an uncertain layout save retries the same command and then unlocks editing',{skip:!browserAvailable},async()=>{
 await fixture(async evaluate=>{
  await evaluate(`(async()=>{handler=async(path,body)=>{calls.push({path,body});if(calls.filter(c=>c.body).length===1)throw Error('Reply lost');return {version:'two',layout:body.layout};};document.getElementById('dashboard-morning').click();await last;})()`);
  assert.equal(await evaluate("document.getElementById('dashboard-recovery').hidden"),false);
  assert.equal(await evaluate("document.getElementById('dashboard-board').disabled"),true);
  await evaluate("(async()=>{document.getElementById('dashboard-retry').click();await last;})()");
  const writes=await evaluate('calls.filter(c=>c.body)');
  assert.deepEqual(writes[0],writes[1]);
  assert.equal(await evaluate("document.getElementById('dashboard-recovery').hidden"),true);
  assert.equal(await evaluate("document.getElementById('dashboard-morning').getAttribute('aria-pressed')"),'true');
  assert.equal(await evaluate("document.getElementById('dashboard-board').disabled"),false);
 });
});

test('a late layout read cannot replace a reset account dashboard',{skip:!browserAvailable},async()=>{
 await fixture(async evaluate=>{
  await evaluate(`(async()=>{handler=()=>new Promise(resolve=>window.finishRead=resolve);window.oldRead=dashboard.load();dashboard.reset();state.layout.widgets[0].id='second';handler=async()=>structuredClone(state);await dashboard.load();finishRead({version:'old',layout:{version:1,arrangement:'morning',widgets:[]}});await oldRead;})()`);
  assert.equal(await evaluate("document.querySelector('.dashboard-widget').dataset.widgetId"),'second');
 });
});

test('a late layout save cannot replace a reset account dashboard',{skip:!browserAvailable},async()=>{
 await fixture(async evaluate=>{
  await evaluate(`(async()=>{handler=()=>new Promise(resolve=>window.finishSave=resolve);document.getElementById('dashboard-morning').click();window.oldSave=last;dashboard.reset();state.layout.widgets[0].id='third';handler=async()=>structuredClone(state);await dashboard.load();finishSave({version:'old',layout:{version:1,arrangement:'morning',widgets:[]}});await oldSave;})()`);
  assert.equal(await evaluate("document.querySelector('.dashboard-widget')?.dataset.widgetId"),'third');
  assert.equal(await evaluate("document.getElementById('dashboard-board').getAttribute('aria-pressed')"),'true');
 });
});

test('read-only docking permits tab inspection without saving layout changes',{skip:!browserAvailable},async()=>{
 await fixture(async evaluate=>{
  await evaluate(`(async()=>{state.layout.arrangement='dock';state.layout.widgets.push({...structuredClone(state.layout.widgets[0]),id:'second'});readOnly=true;await dashboard.load();calls=[];document.querySelectorAll('.dashboard-dock .dock-tab')[1].click();})()`);
  assert.equal(await evaluate("document.querySelectorAll('.dashboard-dock .dock-tab')[1].getAttribute('aria-selected')"),'true');
  assert.equal(await evaluate('calls.length'),0);
  assert.equal(await evaluate("document.getElementById('dashboard-board').disabled"),true);
 });
});


// Five trades widgets, each taller once it is read than while it waits. Replies come over a network, so the browser draws frames before they arrive:
// two before the saved layout, three before a widget's trades. `at` is the top of the third widget while a changed context waits to be applied, and
// on every frame from the redraw until the widgets on screen have been read.
for(const [name,arrangement,width] of [['a Board laid out as a grid','board',1440],['a stacked Board','board',700],['Morning','morning',1440]])
 test(`${name} read again keeps the person at the widget they were looking at, and reads what is on screen`,{skip:!browserAvailable},async()=>{
  await fixture(async evaluate=>{
   const {scrolled,before,...again}=await evaluate(`(async()=>{
    const ids=['first','second','third','fourth','last'],card=id=>body(id).parentElement,top=()=>card('third').getBoundingClientRect().top;
    const shown=()=>ids.filter(id=>{const {top,bottom}=body(id).getBoundingClientRect();return bottom>0&&top<innerHeight;}),read=()=>ids.filter(id=>body(id).textContent.includes('TR-000001'));
    let waiting=0;
    const settled=async()=>{const at=[top()];for(let left=600;left&&(waiting||shown().some(id=>!read().includes(id)));left--){await drawFrames(1);at.push(top());}return at;};
    state.layout=${layout(arrangement,['first','second','third','fourth','last'].map(id=>[id,'trades']))};
    handler=async path=>{waiting++;try{await drawFrames(path==='dashboard/layout'?2:3);return path==='dashboard/layout'?structuredClone(state):${JSON.stringify(trades(8))};}finally{waiting--;}};
    await dashboard.load();
    for(const id of [...ids,'third']){card(id).scrollIntoView({block:'center'});await settled();}
    const result={scrolled:scrollY,before:{at:[top()],shown:shown(),read:shown()}},reads={load:()=>dashboard.load(),liveRefresh:()=>dashboard.liveRefresh(),
     context:async()=>{unapplied=true;dashboard.closeChanged();await drawFrames(2);const withdrawn=top();unapplied=false;await dashboard.load();return [withdrawn];}};
    for(const [name,again] of Object.entries(reads)){const at=new Set(await again());for(const place of await settled())at.add(place);result[name]={at:[...at],shown:shown(),read:read()};}
    return result;
   })()`);
   assert.ok(scrolled>0);
   assert.deepEqual(again,{load:before,liveRefresh:before,context:before});
  },{width,height:700});
 });

// Whatever a kind shows while it reads, its card stays as tall as it was until what it reads is there; after that the card is as tall as what it shows.
test('each kind of widget read again keeps its height until what it reads arrives or is refused',{skip:!browserAvailable},async()=>{
 await fixture(async evaluate=>{
  const {first,tall,waiting,priced,answered}=await evaluate(`(async()=>{
   state.layout=${layout('morning',[['levels','latest_levels',{curves:['future']}],['chart','price_chart',{curve:'future',contractId:'contract'}],['positions','positions',{definitionId:'definition'}],['trades','trades'],['flows','flows',{desk:'gas'}]])};
   const asked=new Map(),request=async path=>{while(!asked.has(path))await drawFrames(1);return asked.get(path);},result={};
   handler=path=>path==='dashboard/layout'?Promise.resolve(structuredClone(state)):new Promise((resolve,reject)=>asked.set(path,{resolve,reject}));
   const read=async()=>{asked.clear();await dashboard.load();for(const path of ['market/curve-shapes','risk/definitions/definition/latest','trading/positions','physical/operations/directory'])await request(path);};
   // The levels and the chart share the curve read; the chart then reads its prices. Every other read is refused.
   const point={contractId:'contract',deliveryFrom:'2021-01-01',deliveryTo:'2021-02-01',price:'2.50',unavailableReason:null};
   const curve={curve:'future',definitionRevisionId:'revision',unit:'USD/MMBtu',contractCount:1,availability:null,unavailableReason:null,points:[point],front:point};
   const answer=async()=>{asked.get('market/curve-shapes').resolve({curves:[curve]});await request('history');result.priced=heights().chart;for(const {reject} of asked.values())reject(Error('Unavailable'));await drawFrames(2);};
   await read();await answer();result.first=heights();
   growBodies();result.tall=heights();await read();result.waiting=heights();await answer();result.answered=heights();
   return result;
  })()`);
  for(const id in first)assert.ok(tall[id]>=first[id]+600,id);
  assert.deepEqual(waiting,tall);
  assert.equal(priced,tall.chart);
  assert.deepEqual(answered,first);
 },{height:6000});
});

// The second widget names more curves than one read allows, so it is refused as soon as it is drawn.
test('a widget keeps its height while a changed context waits to be applied, and gives it back once it is refused',{skip:!browserAvailable},async()=>{
 await fixture(async evaluate=>{
  const {tall,first,...seen}=await evaluate(`(async()=>{
   state.layout=${layout('morning',[['trades','trades'],['refused','latest_levels',{curves:Array.from({length:65},(_,row)=>'curve-'+row)}]])};
   let reply;handler=path=>path==='dashboard/layout'?Promise.resolve(structuredClone(state)):new Promise(resolve=>{if(path==='trading/positions')reply=()=>resolve(${JSON.stringify(trades(8))});});
   const read=async()=>{reply=undefined;await dashboard.load();while(!reply||!body('refused').querySelector('.dashboard-refusal'))await drawFrames(1);},answer=async()=>{reply();await drawFrames(2);};
   await read();await answer();const result={first:heights()};
   growBodies();result.tall=heights();unapplied=true;dashboard.closeChanged();const reason=body('trades').firstChild;dashboard.closeChanged();result.withdrawn=heights();result['its reason is said once']=reason.isConnected;
   unapplied=false;await read();result['read again']=heights();
   unapplied=true;dashboard.closeChanged();await answer();result['its reply came after another change']=heights();
   unapplied=false;await read();await answer();result.answered=heights();
   unapplied=true;await dashboard.load();result['no market to read at']=heights();
   return result;
  })()`);
  assert.ok(first.trades>first.refused&&tall.refused>=first.refused+600);
  const waiting={...first,trades:tall.trades};
  assert.deepEqual(seen,{withdrawn:tall,'its reason is said once':true,'read again':waiting,'its reply came after another change':waiting,answered:first,'no market to read at':{trades:first.refused,refused:first.refused}});
 },{height:6000});
});

test('a Positions widget reloaded while it is being read again keeps its height until its newest read is shown',{skip:!browserAvailable},async()=>{
 await fixture(async evaluate=>{
  const {first,tall,...again}=await evaluate(`(async()=>{
   state.layout=${layout('morning',[['positions','positions',{definitionId:'definition'}]])};
   const replies=[],height=()=>heights().positions,read=async count=>{while(replies.length<count)await drawFrames(1);},answer=async reply=>{replies[reply]();await drawFrames(2);return height();};
   handler=path=>path==='dashboard/layout'?Promise.resolve(structuredClone(state)):new Promise(resolve=>replies.push(()=>resolve({state:'none',definition:{name:'Synthetic',version:1},newer:null,incomplete:null})));
   await dashboard.load();await read(1);const result={first:await answer(0)};growBodies();result.tall=height();
   await dashboard.load();await read(2);[...body('positions').querySelectorAll('button')].find(button=>button.textContent==='Reload').click();await read(3);
   result.replaced=await answer(1);result.newest=await answer(2);
   return result;
  })()`);
  assert.ok(tall>=first+600);
  assert.deepEqual(again,{replaced:tall,newest:first});
 },{height:6000});
});

// The second widget is below the window, so it has not been read when the context changes.
test('a widget withdrawn for a changed context is not read when it comes on screen, and the next render draws it again',{skip:!browserAvailable},async()=>{
 await fixture(async evaluate=>{
  const seen=await evaluate(`(async()=>{
   state.layout=${layout('board',[['first','trades'],['second','trades']],12)};
   let reads=0;handler=async(path,body)=>{if(path!=='dashboard/layout'){reads++;return ${JSON.stringify(trades(8))};}return body?{version:'two',layout:body.layout}:structuredClone(state);};
   const read=async count=>{for(let left=60;left&&reads<count;left--)await drawFrames(1);await drawFrames(5);return [reads,...['first','second'].map(id=>body(id).textContent.includes('TR-000001'))];};
   await dashboard.load();const result={first:await read(1)};
   unapplied=true;dashboard.closeChanged();body('second').scrollIntoView();result.withdrawn=await read(1);
   unapplied=false;document.getElementById('dashboard-morning').click();await last;result['drawn again']=await read(3);
   return result;
  })()`);
  assert.deepEqual(seen,{first:[1,true,false],withdrawn:[1,false,false],'drawn again':[3,true,true]});
 },{height:700});
});

// A Board card of twelve rows is far taller than the one line an unread widget shows in Morning.
test('a widget still to be read keeps no height in another arrangement, chosen here or elsewhere',{skip:!browserAvailable},async()=>{
 await fixture(async evaluate=>{
  const {board,...morning}=await evaluate(`(async()=>{
   const unread=()=>{if(!body('second').textContent.startsWith('Scroll'))throw Error('The second widget was read.');return heights().second;};
   state.layout=${layout('board',[['first','trades'],['second','trades']],12)};
   handler=async(path,body)=>path!=='dashboard/layout'?${JSON.stringify(trades(8))}:body?{version:'two',layout:body.layout}:structuredClone(state);
   const readAgain=async()=>{await dashboard.load();await dashboard.load();return unread();};
   const result={board:await readAgain()};
   document.getElementById('dashboard-morning').click();await last;result.here=unread();
   await readAgain();state.layout.arrangement='morning';await dashboard.load();result.elsewhere=unread();
   return result;
  })()`);
  assert.ok(board>900&&morning.here<100,JSON.stringify({board,morning}));
  assert.equal(morning.elsewhere,morning.here);
 },{height:700});
});

test('the space held for a dashboard being read again is given back when that read answers or fails, or the person leaves',{skip:!browserAvailable},async()=>{
 await fixture(async evaluate=>{
  const space=await evaluate(`(async()=>{
   const host=document.getElementById('dashboard-widgets'),seen={},look=name=>seen[name]=[host.childElementCount,host.getBoundingClientRect().height];
   const replies=[],held=()=>new Promise((resolve,reject)=>replies.push({resolve,reject})),one=structuredClone(state),three=structuredClone(state);
   three.layout.widgets=[0,1,2].map(row=>({...one.layout.widgets[0],id:'row-'+row,board:{x:0,y:row*5,w:6,h:5}}));
   look('one widget');handler=async()=>structuredClone(three);await dashboard.load();look('three widgets');
   handler=held;const older=dashboard.load(),newer=dashboard.load();look('being read');
   replies[0].resolve(one);await older;look('an older read settled');
   replies[1].resolve(one);await newer;look('one widget again');
   const failing=dashboard.load();replies[2].reject(Error('Layout unavailable'));await failing.catch(()=>{});look('the read failed');
   handler=async()=>structuredClone(three);await dashboard.load();handler=held;
   const left=dashboard.load();dashboard.leave();look('left while reading');replies[3].resolve(three);await left;look('its reply came later');
   return seen;
  })()`),one=space['one widget'][1],three=space['three widgets'][1];
  assert.ok(one>0&&three>2*one);
  assert.deepEqual(space,{'one widget':[1,one],'three widgets':[1,three],'being read':[0,three],'an older read settled':[0,three],'one widget again':[1,one],
   'the read failed':[0,0],'left while reading':[0,0],'its reply came later':[0,0]});
 });
});

test('trade widget timestamps refresh in the selected profile zone without rereading facts',{skip:!browserAvailable},async()=>{
 await withBrowserPage('<main></main>',async evaluate=>{
  const result=await evaluate(`(async()=>{
   const {tradesBody}=await import('/dashboard-records.js'),{refreshUserTimes}=await import('/user-time-display.js');
   let reads=0;
   const widget=tradesBody('time-test',{snapshotId:'close',navigation:{context:null},zone:'UTC'},async()=>{reads++;return {context:{contextId:'c1000000-0000-4000-8000-000000000001',effectiveOn:'2020-12-18',knownAt:'2020-12-19T00:00:00Z'},asOf:'2020-12-18T16:00:00Z',positions:[],total:0,nextOffset:null};},{open:()=>{},available:()=>true,curve:()=>{},zone:()=>'UTC'});
   document.querySelector('main').append(widget.body);await new Promise(requestAnimationFrame);
   const before=widget.body.querySelector('.fine-print').textContent;
   refreshUserTimes(document,'America/Chicago');
   const after=widget.body.querySelector('.fine-print').textContent;
   return {before,after,reads,instants:[...widget.body.querySelectorAll('time')].map(t=>t.dateTime)};
  })()`);
  assert.equal(result.reads,1);assert.deepEqual(result.instants,['2020-12-18T16:00:00Z','2020-12-19T00:00:00Z']);
  assert.notEqual(result.before,result.after);assert.match(result.after,/10:00/);assert.match(result.after,/Chicago|CST/);
 });
});


test('delivery times and later pages follow profile zone changes while facts keep domain labels',{skip:!browserAvailable},async()=>{
 await withBrowserPage('<main></main>',async evaluate=>{
  const result=await evaluate(`(async()=>{
   const {tradesBody}=await import('/dashboard-records.js'),{refreshUserTimes}=await import('/user-time-display.js');
   let zone='UTC',reads=0;
   const source=${JSON.stringify(delivery)};
   source.rows=Array.from({length:13},(_,i)=>({...source.rows[0],key:String(i)}));
   const position={tradeId:'trade',bindingId:'binding',revision:1,tradeReference:'TR-000001',bookId:'book',book:'Synthetic',instrumentType:'physical_gas',marketLabel:'Gas',deliveryFrom:'2021-01-01',deliveryTo:'2021-01-02',bookedQuantity:'1',bookedUnit:'MWh'};
   const widget=tradesBody('delivery-time',{snapshotId:'close',navigation:{context:null},zone:'UTC'},async path=>{reads++;return path==='gas/quantities/read'?{delivery:source}:{context:{contextId:'c1000000-0000-4000-8000-000000000001',effectiveOn:'2020-12-18',knownAt:'2020-12-19T00:00:00Z'},asOf:'2020-12-18T16:00:00Z',positions:[position],total:1,nextOffset:null};},{open:()=>{},available:()=>true,curve:()=>{},zone:()=>zone},'gas');
   document.querySelector('main').append(widget.body);await new Promise(requestAnimationFrame);widget.body.querySelector('tbody tr').click();await new Promise(requestAnimationFrame);
   const before=widget.body.querySelector('.dashboard-detail tbody').textContent;
   zone='America/Chicago';refreshUserTimes(document,zone);
   const after=widget.body.querySelector('.dashboard-detail tbody').textContent;
   [...widget.body.querySelectorAll('.dashboard-detail button')].find(b=>b.textContent==='Next').click();
   const next=widget.body.querySelector('.dashboard-detail tbody').textContent;
   widget.body.querySelector('.dashboard-detail tbody tr').click();const facts=widget.body.querySelector('.dashboard-detail .dashboard-facts').textContent;
   widget.body.querySelector('tbody tr').click();await new Promise(requestAnimationFrame);
   return {before,after,next,facts,reads,selected:widget.body.querySelector('.dashboard-detail tbody').textContent};
  })()`);
  assert.notEqual(result.before,result.after);assert.match(result.after,/6:00 PM/);assert.match(result.next,/6:00 PM/);assert.match(result.selected,/6:00 PM/);
  assert.match(result.facts,/Deliver/);assert.equal(result.reads,3);
 });
});
