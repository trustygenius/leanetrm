import assert from 'node:assert/strict';
import {spawn} from 'node:child_process';
import {access, mkdtemp, readFile, readdir, rm} from 'node:fs/promises';
import {createServer} from 'node:http';
import {tmpdir} from 'node:os';
import {join} from 'node:path';
import test from 'node:test';
import {recordWorkflow} from './feature-video.mjs';
import {connect, stopOwnedBrowserGroup, waitForBrowserPage, withoutUserKeychain} from './owned-browser.mjs';
import {reloadPage} from './reload-page.mjs';

async function directory(t){
 const path=await mkdtemp(join(tmpdir(),'feature-video-'));
 t.after(()=>rm(path,{recursive:true,force:true}));return path;
}
const options={holdMs:12,intervalMs:3,maxSeconds:1,navigationMs:40};
// A check of what a navigation does to a capture is not held to a one-second recording when the machine is busy.
const patient={...options,maxSeconds:30};
// Waits, for a bounded time, until the recorder has done what a test's flow needs next.
async function until(met,ms=2000){for(const end=performance.now()+ms;!met()&&performance.now()<end;)await new Promise(resolve=>setTimeout(resolve,1));}
const picture=view=>({data:Buffer.from(view).toString('base64')});
// A page whose captures answer as each test directs. It announces a navigation to whoever listens, as the browser does.
function page(capture){
 const listeners=new Set();
 return {
  async command(method){assert(['Page.enable','Page.captureScreenshot'].includes(method),method);return method==='Page.enable'?{}:capture();},
  listen(listener){listeners.add(listener);return()=>listeners.delete(listener);},
  navigated(frame={id:'synthetic-main'}){for(const listener of [...listeners])listener({method:'Page.frameNavigated',params:{frame}});},
  get listeners(){return listeners.size;},
 };
}
// What the browser answers a capture that arrives while it replaces the page's document.
const refusal=()=>Error(JSON.stringify({code:-32000,message:'Not attached to an active page'}));
async function recorded(path){
 const timeline=JSON.parse(await readFile(join(path,'timeline.json'),'utf8'));
 return {timeline,views:await Promise.all(timeline.frames.map(frame=>readFile(join(path,frame.file),'utf8')))};
}

test('records real browser frames, ordered captions and the final saved view',async t=>{
 const path=await directory(t);let view='initial',calls=0;
 const browser=page(async()=>{calls++;return picture(view);});
 await recordWorkflow(browser,path,async mark=>{
  await mark('Create an entity.');view='saved';await mark('Revision 1 saved.');
 },options);
 const timeline=JSON.parse(await readFile(join(path,'timeline.json'),'utf8'));
 assert.equal(timeline.captions[0].text,'Create an entity.');
 assert.equal(timeline.captions[1].text,'Revision 1 saved.');
 assert(timeline.captions[1].at>timeline.captions[0].at);
 assert(timeline.duration>timeline.captions[1].at&&timeline.duration<1);
 assert.equal(await readFile(join(path,timeline.frames.at(-1).file),'utf8'),'saved');
 assert(calls>=3);const stopped=calls;
 await new Promise(resolve=>setTimeout(resolve,15));assert.equal(calls,stopped);
 assert.equal(browser.listeners,0,'a finished recording no longer listens to the page');
});
test('a failed business assertion never produces a completed timeline',async t=>{
 const path=await directory(t),browser=page(async()=>picture('x'));
 await assert.rejects(recordWorkflow(browser,path,async()=>{throw Error('saved result missing');},options),/saved result missing/);
 assert(!(await readdir(path)).includes('timeline.json'));
 assert.equal(browser.listeners,0,'a failed recording no longer listens to the page');
});
test('capture errors are surfaced and recording stops instead of certifying a flow',async t=>{
 const path=await directory(t);let calls=0;
 await assert.rejects(recordWorkflow(page(async()=>{if(++calls>1)throw Error('camera lost');return picture('x');}),path,async mark=>{await mark('Save.');},options),/camera lost/);
 assert(!(await readdir(path)).includes('timeline.json'));
});
test('an overlong flow fails closed',async t=>{
 const path=await directory(t);
 await assert.rejects(recordWorkflow(page(async()=>picture('x')),path,async mark=>{await mark('Wait.');},{...options,maxSeconds:0.005}),/duration limit/);
 assert(!(await readdir(path)).includes('timeline.json'));
});

test('a capture the browser refuses while the page reloads is left out, and the reloaded page is recorded',async t=>{
 const path=await directory(t);let view='arranged',reloading=false,restored=0;
 const browser=page(async()=>{
  if(reloading){
   // The refusal reaches the recorder a moment before the navigation is announced.
   reloading=false;view='restored';setTimeout(browser.navigated,2);throw refusal();
  }
  if(view==='restored')restored++;
  return picture(view);
 });
 await recordWorkflow(browser,path,async mark=>{
  await mark('Arrange the dashboard.');reloading=true;await until(()=>restored>1);await mark('Reload restores the arrangement.');
 },patient);
 assert(restored>1,'sampling continued on the reloaded page while the flow ran');
 const {timeline,views}=await recorded(path);
 assert.deepEqual([...new Set(views)],['arranged','restored'],'every frame shows the page before or after its reload');
 assert.equal(timeline.captions.length,2);
});
test('a capture a reload leaves unanswered is given up when the page navigates, not waited out',async t=>{
 const path=await directory(t);let view='arranged',reloading=false,restored=0,expire,expired=false;
 const unhandled=[],note=reason=>unhandled.push(reason);
 process.on('unhandledRejection',note);t.after(()=>process.off('unhandledRejection',note));
 const browser=page(()=>{
  if(reloading){
   reloading=false;view='restored';setTimeout(browser.navigated,2);
   // The browser never answers it. The driver fails such a command at its deadline, which this test lets pass at its end.
   return new Promise((_,reject)=>{expire=()=>{expired=true;reject(Error('Browser command timed out: Page.captureScreenshot'));};});
  }
  if(view==='restored')restored++;
  return Promise.resolve(picture(view));
 });
 const overdue=setTimeout(()=>expire?.(),3000);t.after(()=>clearTimeout(overdue));
 await recordWorkflow(browser,path,async mark=>{
  await mark('Arrange the dashboard.');reloading=true;await until(()=>restored>1);await mark('Reload restores the arrangement.');
 },patient);
 assert(!expired&&restored>1,'the reloaded page was sampled while the earlier capture was still unanswered');
 assert.equal((await recorded(path)).views.at(-1),'restored');
 expire();await new Promise(resolve=>setImmediate(resolve));
 assert.deepEqual(unhandled,[],'the capture that was given up is not reported by itself when its deadline passes');
});
test('the opening and closing views are sampled again when a navigation takes their capture',async t=>{
 const path=await directory(t);let view='opening',taken=true;
 const browser=page(async()=>{
  if(!taken)return picture(view);
  taken=false;setTimeout(browser.navigated,2);throw refusal();
 });
 await recordWorkflow(browser,path,async mark=>{await mark('Save.');view='saved';taken=true;},patient);
 const {timeline,views}=await recorded(path);
 assert.equal(views[0],'opening');assert.equal(timeline.frames[0].at,0);
 assert.equal(views.at(-1),'saved','the saved result is the view after the navigation');
});
test('a refused capture still fails the recording when no navigation of the page explains it',async t=>{
 for(const [cause,before,after] of [
  ['nothing navigates',()=>{},()=>{}],
  ['only a child frame navigates',()=>{},browser=>browser.navigated({id:'synthetic-child',parentId:'synthetic-main'})],
  ['the page navigated before the capture was sent',browser=>browser.navigated(),()=>{}],
 ]){
  const path=await directory(t);let calls=0;
  const browser=page(async()=>{
   if(++calls===1)return picture('x');
   setTimeout(()=>after(browser),2);throw refusal();
  });
  await assert.rejects(recordWorkflow(browser,path,async mark=>{before(browser);await mark('Save.');},patient),/Not attached to an active page/,cause);
  assert(!(await readdir(path)).includes('timeline.json'),cause);
 }
});

const browserPath=process.env.CHROME_BIN??'/Applications/Google Chrome.app/Contents/MacOS/Google Chrome';
const browserAvailable=await access(browserPath).then(()=>true,()=>false);
test('a real browser page that reloads under the recorder is recorded through every reload',{skip:!browserAvailable,timeout:90000},async t=>{
 const path=await directory(t),profile=await mkdtemp(join(tmpdir(),'feature-video-browser-'));
 // A reload's response waits for the recorder's next capture to be on its way, or a moment at most, so a capture is under
 // way when the browser replaces the document.
 let requests=0,release;
 const server=createServer((request,response)=>{
  if(request.url!=='/'){response.statusCode=404;response.end();return;}
  const send=()=>{release=undefined;response.setHeader('Content-Type','text/html');response.end('<!doctype html><title>Synthetic</title><body aria-busy="false"><h1>Synthetic recorded page</h1>');};
  if(requests++===0)return send();
  const late=setTimeout(send,250);release=()=>{clearTimeout(late);send();};
 });
 await new Promise(resolve=>server.listen(0,'127.0.0.1',resolve));
 // The page's server closes whatever becomes of the browser, so a browser that cannot be confirmed stopped fails the check
 // without keeping its process open.
 t.after(async()=>{server.closeAllConnections();await new Promise(resolve=>server.close(resolve));});
 const chrome=spawn(browserPath,['--headless=new',withoutUserKeychain,'--no-first-run','--disable-background-networking','--disable-component-update','--disable-sync','--disable-extensions','--disable-default-apps','--metrics-recording-only','--remote-debugging-port=0',`--user-data-dir=${profile}`,'about:blank'],{detached:true,stdio:'ignore'});
 let socket,driver,failure;
 try{
  socket=new WebSocket(await waitForBrowserPage(profile,chrome));driver=await connect(socket);
  const {command,evaluate,listen,wait}=driver;
  await command('Emulation.setDeviceMetricsOverride',{width:1440,height:1000,deviceScaleFactor:1,mobile:false});
  await command('Page.navigate',{url:`http://127.0.0.1:${server.address().port}/`});
  await wait("document.body?.getAttribute('aria-busy')==='false'");
  let sent=0,answered=0;
  const sampled={listen,command(method,params){
   const reply=command(method,params);
   if(method==='Page.captureScreenshot'){sent++;reply.then(()=>answered++,()=>{});release?.();}
   return reply;
  }};
  const reloads=5;
  await recordWorkflow(sampled,path,async mark=>{
   await mark('Open the synthetic page.');
   for(let reload=1;reload<=reloads;reload++){
    await reloadPage({command,evaluate,wait});
    await mark(`Reload ${reload} shows the page again.`);
   }
  },{holdMs:60,intervalMs:5,maxSeconds:60});
  t.diagnostic(`${sent-answered} of ${sent} captures met a reload and gave no picture`);
  assert(sent>answered,'no capture met a reload, so the recorder was not put to the test');
  const timeline=JSON.parse(await readFile(join(path,'timeline.json'),'utf8'));
  assert.equal(requests,reloads+1);
  assert.equal(timeline.captions.length,reloads+1);
  assert(timeline.frames.at(-1).at>timeline.captions.at(-1).at,'the saved result is sampled after the last reload');
  assert(timeline.duration<20,'no capture was waited out to the driver’s deadline');
  for(const frame of timeline.frames)assert.deepEqual([...(await readFile(join(path,frame.file))).subarray(0,3)],[0xff,0xd8,0xff],frame.file+' is a JPEG picture');
 }catch(error){failure=error;throw error;}
 finally{
  driver?.abandon();socket?.close();
  await stopOwnedBrowserGroup(chrome,failure);await rm(profile,{recursive:true,force:true});
 }
});
