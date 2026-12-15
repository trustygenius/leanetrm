import {writeFile} from 'node:fs/promises';
import {join} from 'node:path';
import {setTimeout as delay} from 'node:timers/promises';

// Only called inside withOwnedBrowser. Sample its real viewport; the timestamps
// preserve time spent waiting for the API as well as the deliberate reading pauses.
// A flow may reload or leave its page while it is sampled. The browser has no picture of a document it is replacing: a
// capture that meets the replacement is refused or left without an answer. The recorder hears the page's navigation from
// the browser, leaves that sample out and takes the next one from the new document. A capture can fail just before its
// navigation is announced, so a failed capture waits up to navigationMs for the announcement. One that fails with no
// navigation of the page behind it still fails the recording.
export async function recordWorkflow({command,listen},directory,workflow,{holdMs=5000,intervalMs=200,maxSeconds=90,navigationMs=5000}={}){
 const frames=[],captions=[],start=performance.now(),stopped=Promise.withResolvers();
 let running=true,failure,bytes=0,navigated;
 const seconds=()=>(performance.now()-start)/1000;
 await command('Page.enable');
 // One capture is outstanding at a time, and `navigated` tells it that its page has navigated.
 const deafen=listen(({method,params})=>{if(method==='Page.frameNavigated'&&!params.frame.parentId)navigated?.();});
 // Gives whether the page had a frame to give.
 async function capture(){
  if(seconds()>maxSeconds)throw Error('Feature video duration limit exceeded');
  // Each capture waits on a promise of its own, so nothing holds a frame's picture after the capture ends.
  const replaced=Promise.withResolvers();let left=false,answer;
  navigated=()=>{left=true;replaced.resolve();};
  try{answer=await Promise.race([command('Page.captureScreenshot',{format:'jpeg',quality:90,captureBeyondViewport:false}),replaced.promise]);}
  catch(error){
   const patience=new AbortController();
   if(!left)await Promise.race([replaced.promise,delay(navigationMs,undefined,{signal:patience.signal})]);
   patience.abort();
   if(!left)throw error;
  }finally{navigated=undefined;}
  if(!answer)return false;
  const image=Buffer.from(answer.data,'base64');bytes+=image.length;
  if(bytes>128*1024*1024||frames.length>=1000)throw Error('Feature video capture size limit exceeded');
  const file=`frame-${String(frames.length).padStart(4,'0')}.jpg`,at=seconds();
  await writeFile(join(directory,file),image,{flag:'wx'});frames.push({file,at});
  return true;
 }
 // The opening and closing views are evidence, so they are sampled until the page gives one.
 const view=async()=>{while(!await capture())await delay(intervalMs);};
 try{
  await view();
  const loop=(async()=>{
   while(running){
    await Promise.race([delay(intervalMs),stopped.promise]);
    if(running)await capture();
   }
  })().catch(error=>{failure=error;});
  try{
   await workflow(async text=>{
    if(failure)throw failure;
    if(typeof text!=='string'||!text.trim()||/[\r\n<>]/.test(text))throw Error('A plain single-line caption is required');
    captions.push({at:seconds(),text});await delay(holdMs);
    if(failure)throw failure;
   });
  }finally{running=false;stopped.resolve();await loop;}
  if(failure)throw failure;
  await view();
 }finally{deafen();}
 const duration=seconds();
 if(duration>maxSeconds)throw Error('Feature video duration limit exceeded');
 if(!captions.length)throw Error('Feature video requires captions');
 // The first captured view represents the start; avoid an artificial blank lead-in.
 frames[0].at=0;captions[0].at=0;
 await writeFile(join(directory,'timeline.json'),JSON.stringify({duration,frames,captions},null,2),{flag:'wx'});
}
