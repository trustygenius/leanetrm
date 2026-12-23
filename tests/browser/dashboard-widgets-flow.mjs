import {reloadPage} from './reload-page.mjs';

export async function openDashboard({command,evaluate,wait,click,persona,idle,url},{width=1600,height=1100}={}){
 await command('Runtime.enable');await command('Page.enable');
 await command('Emulation.setDeviceMetricsOverride',{width,height,deviceScaleFactor:1,mobile:false});
 await command('Page.navigate',{url:url+'/'});await wait("document.body?.dataset.startupState==='ready'&&"+idle);await persona('trader');
 await click('#example');
 await click('#nav-dashboard');
 // The fixture owns this account's test layout. Use its ordinary CSRF/session transport to reset only it.
 await evaluate(`window.dashboardApi=async(path,body)=>{const boot=await(await window.workspaceFetch('/api/bootstrap')).json();const response=await window.workspaceFetch('/api/'+path,body===undefined?{}:{method:'POST',headers:{'Content-Type':'application/json','X-Preview-CSRF':boot.csrfToken},body:JSON.stringify(body)});if(!response.ok)throw Error(await response.text());return response.json();};`);
 await evaluate(`(async()=>{const saved=await dashboardApi('dashboard/layout');await dashboardApi('dashboard/layout',{requestId:crypto.randomUUID(),expectedVersion:saved.version,layout:{version:1,arrangement:'board',widgets:[]}});})()`);
 await click('#dashboard-reload');
}

// The same actions and assertions serve the native check and the feature recording.
export async function dashboardWidgets({command,evaluate,wait,click,set,submit,check,shot,idle,fitsWidth},{expectedTrades=8,narrowViewport=true,step=async()=>{}}={}){
 await step('Add market data from the widget catalog. All records are synthetic.','#dashboard-add');
 const choose=async(kind)=>{await evaluate("document.querySelector('#dashboard-add details').open=true");await set('#dashboard-add select[aria-label="Widget kind"]',kind);};
 const added=count=>wait(`document.querySelectorAll('.dashboard-widget').length===${count}&&${idle}`);
 await choose('curve_browser');await submit('#dashboard-add form');await added(1);
 await wait("!!document.querySelector('.dashboard-records tbody tr')");
 await click('.dashboard-records tbody tr');await wait("document.querySelector('.dashboard-detail').textContent.includes('Open curve')");
 await check('Market data opens contracts from a clicked curve row',"document.querySelectorAll('.dashboard-detail tbody tr').length>0");
 await choose('trades');await submit('#dashboard-add form');await added(2);
 await evaluate("[...document.querySelectorAll('.dashboard-widget')].find(c=>c.querySelector('h3').textContent==='Trades').scrollIntoView()");
 if(expectedTrades){
  await wait(`[...document.querySelectorAll('.dashboard-widget')].find(c=>c.querySelector('h3').textContent==='Trades').querySelectorAll('tbody tr').length===${expectedTrades}`);
  await evaluate("[...document.querySelectorAll('.dashboard-widget')].find(c=>c.querySelector('h3').textContent==='Trades').querySelector('tbody tr').click()");
  await check('Trades has active filters and clicked-row details',"(()=>{const c=[...document.querySelectorAll('.dashboard-widget')].find(c=>c.querySelector('h3').textContent==='Trades');return !c.querySelector('.table-search').disabled&&!!c.querySelector('.dashboard-facts')&&c.textContent.includes('Open Blotter');})()");
 }else {await wait("[...document.querySelectorAll('.dashboard-widget')].find(c=>c.querySelector('h3').textContent==='Trades').textContent.includes('No positions in this scope')");await check('an empty trade fixture states that no positions are in scope',"[...document.querySelectorAll('.dashboard-widget')].find(c=>c.querySelector('h3').textContent==='Trades').textContent.includes('No positions in this scope')");}
 await step('Trades display booked records or an explicit empty state.','#dashboard-widgets');
 await choose('power_tools');
 await check('Power tools choices reflect loaded permissions',"document.querySelectorAll('#dashboard-add fieldset:not([hidden]) input').length>=4");
 await evaluate("for(const input of document.querySelectorAll('#dashboard-add fieldset:not([hidden]) input'))input.checked=['power','delivery','interval-series','physical-power'].includes(input.value)");
 await submit('#dashboard-add form');await added(3);
 await choose('system_status');await evaluate("for(const input of document.querySelectorAll('#dashboard-add fieldset:not([hidden]) input'))input.checked=true");await submit('#dashboard-add form');await added(4);
 await choose('flows');await set('#dashboard-add select[aria-label="Scheduling desk"]','gas');await submit('#dashboard-add form');await added(5);
 await evaluate("[...document.querySelectorAll('.dashboard-widget')].find(c=>c.querySelector('h3').textContent==='Delivery schedule').scrollIntoView()");
 await wait("[...document.querySelectorAll('.dashboard-widget')].find(c=>c.querySelector('h3').textContent==='Delivery schedule').textContent.includes('No positions in this scope')");
 await check('News states collection availability and empty flows invent no quantities',"document.querySelector('#dashboard-widgets').textContent.includes('No headline source connected.')&&!document.querySelector('.dashboard-refusal')");
 await step('Select power workspaces and status sections. News collection is unavailable.','#dashboard-widgets');
 // Actual pointer events exercise capture, preview and exactly one native save.
 const box=async selector=>evaluate(`(()=>{const r=document.querySelector(${JSON.stringify(selector)}).getBoundingClientRect();return {x:r.x+r.width/2,y:r.y+r.height/2};})()`);
 const drag=async(selector,dx,dy)=>{const start=await box(selector);await command('Input.dispatchMouseEvent',{type:'mouseMoved',...start});await command('Input.dispatchMouseEvent',{type:'mousePressed',...start,button:'left',clickCount:1});await command('Input.dispatchMouseEvent',{type:'mouseMoved',x:start.x+dx,y:start.y+dy,button:'left',buttons:1});await command('Input.dispatchMouseEvent',{type:'mouseReleased',x:start.x+dx,y:start.y+dy,button:'left',clickCount:1});await wait(idle);};
 await evaluate("document.querySelector('.dashboard-widget').scrollIntoView({block:'center'})");
 const before=await evaluate("dashboardApi('dashboard/layout')");
 const start=await box('.dashboard-widget .dashboard-widget-name');
 await command('Input.dispatchMouseEvent',{type:'mousePressed',...start,button:'left',clickCount:1});
 await command('Input.dispatchMouseEvent',{type:'mouseMoved',x:start.x,y:start.y+88,button:'left',buttons:1});
 await wait("!!document.querySelector('.dashboard-drop-preview')");
 await command('Input.dispatchKeyEvent',{type:'keyDown',key:'Escape',code:'Escape',windowsVirtualKeyCode:27});
 await command('Input.dispatchKeyEvent',{type:'keyUp',key:'Escape',code:'Escape',windowsVirtualKeyCode:27});
 await command('Input.dispatchMouseEvent',{type:'mouseReleased',x:start.x,y:start.y+88,button:'left',clickCount:1});
 const canceled=await evaluate("dashboardApi('dashboard/layout')");
 await check('Escape cancels the placement preview without saving',JSON.stringify(canceled.version===before.version)+"&&!document.querySelector('.dashboard-drop-preview')");
 await step('Drag a widget header to move it on the Board.','.dashboard-widget');
 await drag('.dashboard-widget .dashboard-widget-name',0,88);
 await wait(`document.querySelector('.dashboard-widget').style.gridRow.startsWith('${before.layout.widgets[0].board.y+2} ')`);
 const moved=await evaluate("dashboardApi('dashboard/layout')");
 await check('dragging a header saves the snapped Board position',JSON.stringify(moved.layout.widgets[0].board.y===before.layout.widgets[0].board.y+1));
 await evaluate("document.querySelector('.dashboard-widget .dashboard-resize').scrollIntoView({block:'center'})");
 await drag('.dashboard-widget .dashboard-resize',0,88);
 const resized=await evaluate("dashboardApi('dashboard/layout')");
 await check('dragging the corner saves the new height',JSON.stringify(resized.layout.widgets[0].board.h===moved.layout.widgets[0].board.h+1));
 await evaluate("document.querySelector('#dashboard-controls')?.scrollIntoView();window.scrollTo(0,0)");await shot('dashboard-widgets');
 await step('Resize widgets by dragging their lower-right corner.','.dashboard-widget');
 await click('#dashboard-dock');await wait("document.querySelectorAll('.dashboard-dock .dock-tab').length===5");
 // The shared keyboard docking menu exercises the same move as an edge drop.
 await evaluate("document.querySelector('.dashboard-dock .dock-tab').dispatchEvent(new MouseEvent('contextmenu',{bubbles:true,clientX:400,clientY:300}))");
 await evaluate("[...document.querySelectorAll('[role=menuitem]')].find(b=>b.textContent==='Move to new group right').click()");await wait(idle);
 await check('docking creates a saved split with every widget once',"document.querySelectorAll('.dashboard-dock .dock-group').length===2&&document.querySelectorAll('.dashboard-dock .dock-tab').length===5");
 const separator='.dashboard-dock .dock-divider';await evaluate(`document.querySelector('${separator}').focus()`);
 await command('Input.dispatchKeyEvent',{type:'keyDown',key:'ArrowRight',code:'ArrowRight',windowsVirtualKeyCode:39});await command('Input.dispatchKeyEvent',{type:'keyUp',key:'ArrowRight',code:'ArrowRight',windowsVirtualKeyCode:39});await wait(idle);
 const docked=await evaluate("dashboardApi('dashboard/layout')");
 await check('docked divider resizing is persisted',JSON.stringify(docked.layout.dock.layout.ratio===.55));
 await step('Dock widgets in split panes and resize the divider.','.dashboard-dock');
 await shot('dashboard-docked');
 await reloadPage({command,evaluate,wait});await wait(idle);
 await check('reload restores dock groups and divider ratio',"document.querySelectorAll('.dashboard-dock .dock-group').length===2&&document.querySelector('.dashboard-dock .dock-divider').getAttribute('aria-valuenow')==='55'");
 await step('Reload restores the saved groups and divider size.','.dashboard-dock');
 if(!narrowViewport)return;
 await command('Emulation.setDeviceMetricsOverride',{width:720,height:1000,deviceScaleFactor:1,mobile:false});await wait("document.querySelectorAll('.dashboard-dock .dock-group').length===1");
 if(expectedTrades)await wait("document.querySelectorAll('.dashboard-dock .dashboard-widget:not([hidden]) tbody tr').length>0");
 else await wait("document.querySelector('.dashboard-dock .dashboard-widget:not([hidden])').textContent.includes('No positions in this scope')");
 await check('narrow docking keeps all tabs without horizontal overflow',`${fitsWidth}&&document.querySelectorAll('.dashboard-dock .dock-tab').length===5`);await shot('dashboard-mobile');
 await step('Narrow layouts keep every widget available as a tab.','.dashboard-dock');
}
