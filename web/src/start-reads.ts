type Api=<T>(path:string)=>Promise<T>;

/** Starts reads that need nothing from each other's answers. The first request for a started path receives its answer or
 * refusal; every other request is made as usual. */
export function startReads(api:Api,paths:readonly string[]):Api{
 const started=new Map(paths.map(path=>[path,api<unknown>(path)]));
 // A caller that fails before it reaches a read leaves that read's own refusal to nobody.
 for(const read of started.values())read.catch(()=>{});
 return async <T>(path:string)=>{
  const read=started.get(path);started.delete(path);
  return await (read??api(path)) as T;
 };
}
