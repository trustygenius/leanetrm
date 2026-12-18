// Stored files reach the browser only through the one recorded download path. This module has no view dependencies, so the
// pages that offer a download share it without loading the register's tables.
type Api=<T>(path:string,body?:unknown)=>Promise<T>;
export type Scan={state:'clean'|'detected'|'not_scanned';engine?:string;engineVersion?:string;signatureVersion?:string;detection?:string|null;scannedAt?:string};

/** Hands a stored file to the browser as a download. The application never renders a stored file. */
export function saveFile(filename:string,content:string){
 const bytes=Uint8Array.from(atob(content),c=>c.charCodeAt(0)),url=URL.createObjectURL(new Blob([bytes],{type:'application/octet-stream'}));
 const link=document.createElement('a');link.href=url;link.download=filename;link.click();setTimeout(()=>URL.revokeObjectURL(url),1000);
}
type Download={filename:string;content:string|null;scan:Scan;needsAcknowledgement:boolean};
/**
 * Downloads one stored file. A file whose latest scan reported a detection is sent only after the reader confirms,
 * and the confirmation travels with the second request, so nothing is handed over or recorded before it.
 */
export async function downloadStored(api:Api,request:{snapshotId:string;source:'record'|'agreement';id:string}){
 let got=await api<Download>('documents/download',{...request,acknowledgeDetection:false});
 if(got.needsAcknowledgement){
  if(!confirm(`A malware scan of this file reported "${got.scan.detection??'a detection'}" (${got.scan.engine??'scanner'}, signatures ${got.scan.signatureVersion??'unknown'}). `+
   'Download it only if you intend to examine it safely.'))return;
  got=await api<Download>('documents/download',{...request,acknowledgeDetection:true});
 }
 if(got.content!==null)saveFile(got.filename,got.content);
}
