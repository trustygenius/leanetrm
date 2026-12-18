import {userTime,userZone,refreshUserTimes} from './user-time-display.js';
import {renderRegularTable} from './regular-table.js';
import {readCurveShapes} from './curve-shapes.js';
import {readableCurves,refusalNote,closeFooter,levelsFooter,type DashboardMarket} from './dashboard-levels.js';
import {deliveryLabel,friendly,displayName} from './market-view.js';
import {physicalDeliveryGrid} from './physical-delivery.js';
import {dashboardPageSize,positionQuery,dashboardPositionPage,readDashboardDelivery,type DashboardApi} from './dashboard-data.js';
import type {PositionFacts,PositionFact} from './position-facts.js';
import {powerTools,statusTopics} from './dashboard-catalog.js';
import type {StatusTopic} from './dashboard-layout.js';

const el=<K extends keyof HTMLElementTagNameMap>(tag:K,className='',text='')=>{const n=document.createElement(tag);n.className=className;n.textContent=text;return n;};
const button=(text:string,run:()=>void)=>{const b=el('button','secondary',text);b.type='button';b.onclick=run;return b;};
type Actions={open:(page:string)=>void;available:(page:string)=>boolean;curve:(code:string,contractId:string|null)=>void};

/** Local paging of an already authorized bounded response; every financial string stays backend-owned. */
function localTable(host:HTMLElement,id:string,headers:string[],rows:(string|HTMLElement)[][],numeric:number[],activate?:(index:number)=>void,zone?:()=>string){
 let offset=0;const table=el('div'),pager=el('div','dashboard-pager');host.replaceChildren(table,pager);
 function draw(){
  const shown=rows.slice(offset,offset+dashboardPageSize);
  renderRegularTable(table,id,'dashboard',headers,shown,numeric,()=>false,activate?{onRowActivate:index=>activate(offset+index)}:undefined);
  if(zone)refreshUserTimes(table,zone());
  const previous=button('Previous',()=>{offset-=dashboardPageSize;draw();}),next=button('Next',()=>{offset+=dashboardPageSize;draw();});
  previous.disabled=offset===0;next.disabled=offset+shown.length>=rows.length;
  pager.replaceChildren(el('span','',rows.length?`${offset+1}–${offset+shown.length} of ${rows.length} · filter this page`:'No records'),previous,next);
 }
 draw();
}

export function curveBrowserBody(id:string,market:DashboardMarket,api:DashboardApi,actions:Actions){
 const body=el('div','dashboard-records'),list=el('div'),detail=el('div','dashboard-detail');
 let generation=0,disposed=false;
 const curves=readableCurves(market.navigation),{footer,freshen}=closeFooter(market,levelsFooter);
 body.append(el('p','dashboard-intro','Select a curve to inspect its contracts.'),list,detail,footer);
 localTable(list,id+'-curves',['Curve','Market','Type'],curves.map(c=>[c.name,c.category?.name??'—',friendly(c.marketType)]),[],index=>void choose(index));
 async function choose(index:number){
  const curve=curves[index],epoch=++generation;detail.replaceChildren(el('p','muted','Loading contracts…'));
  try{
   const shape=(await readCurveShapes(api,{snapshotId:market.snapshotId,context:market.navigation.context??undefined},[curve.code])).get(curve.code);
   if(disposed||epoch!==generation)return;
   if(!shape||typeof shape==='string')throw Error(shape??'The curve read did not return this curve.');
   if(!shape.points)throw Error(shape.unavailableReason??'No contracts are available for this curve.');
   const table=el('div');detail.replaceChildren(el('h4','',curve.name),button('Open curve',()=>actions.curve(curve.code,null)),table);
   localTable(table,id+'-contracts',['Delivery','Price', 'Unit'],shape.points.map(p=>[deliveryLabel(p.deliveryFrom,p.deliveryTo),p.price??p.unavailableReason??'Unavailable',shape.unit??'—']),[],row=>actions.curve(curve.code,shape.points![row].contractId));
  }catch(error){if(!disposed&&epoch===generation)detail.replaceChildren(refusalNote(error));}
 }
 return {body,freshen,dispose(){disposed=true;generation++;}};
}

export function tradesBody(id:string,market:DashboardMarket,api:DashboardApi,actions:Actions&{zone:()=>string},desk?:'gas'|'crude'|'lng'){
 const body=el('div','dashboard-records'),list=el('div'),pager=el('div','dashboard-pager'),detail=el('div','dashboard-detail'),note=el('p','fine-print');
 let generation=0,selection=0,disposed=false,reading=false,first:PositionFacts|undefined;
 body.append(el('p','dashboard-intro',desk?`${desk.toUpperCase()} · choose a trade to inspect delivery flows.`:'All readable books · booked facts, without valuation.'),list,pager,detail,note);
 async function load(offset:number){
  const epoch=++generation;selection++;reading=true;list.replaceChildren(el('p','muted','Loading trades…'));pager.replaceChildren();detail.replaceChildren();note.textContent='';
  try{
   const value=await api(desk?'physical/operations/directory':'trading/positions',positionQuery(market,offset,first,desk));
   if(disposed||epoch!==generation)return;
   const page=dashboardPositionPage(value,offset,first);first??=page;
   reading=false;
   renderRegularTable(list,id+'-trades',page.context.contextId,['Trade','Book','Product','Delivery from','Delivery to · excl.'],page.positions.map(p=>[p.tradeReference,p.book,friendly(p.instrumentType),p.deliveryFrom??'—',p.deliveryTo??'—']),[],()=>reading,{onRowActivate:index=>void choose(page,page.positions[index])});
   const previous=button('Previous',()=>void load(Math.max(0,offset-dashboardPageSize))),next=button('Next',()=>{if(page.nextOffset!==null)void load(page.nextOffset);});
   previous.disabled=offset===0;next.disabled=page.nextOffset===null;
   pager.replaceChildren(el('span','',page.total?`${offset+1}–${offset+page.positions.length} of ${page.total} positions · filter this page`:'No positions in this scope'),previous,next);
   note.replaceChildren(userTime(page.asOf,actions.zone(),'As of '),document.createTextNode(' · '),userTime(page.context.knownAt,actions.zone(),'Known '));
  }catch(error){if(!disposed&&epoch===generation){list.replaceChildren(refusalNote(error),button('Retry',()=>void load(offset)));}}
  finally{if(epoch===generation)reading=false;}
 }
 async function choose(page:PositionFacts,position:PositionFact){
  const epoch=++selection;detail.replaceChildren(el('h4','',position.tradeReference));
  if(!desk){
   const facts=el('dl','dashboard-facts');for(const [label,value] of [['Book',position.book],['Market',position.marketLabel??'Unavailable'],['Quantity',position.bookedQuantity===null?'Not a scalar quantity':`${position.bookedQuantity} ${position.bookedUnit}`],['Revision',String(position.revision)]]){facts.append(el('dt','',label),el('dd','',value));}
   detail.append(facts,button('Open Blotter',()=>actions.open('futures')));return;
  }
  detail.append(el('p','muted','Loading delivery schedule…'));
  try{
   const view=await readDashboardDelivery(api,market,page,position);if(disposed||epoch!==selection)return;
   const model=physicalDeliveryGrid(view,actions.zone()),table=el('div');
   detail.replaceChildren(el('h4','',`${position.tradeReference} · delivery schedule`),el('p','fine-print','Contract quantities and independent reported stages. Units and directions remain separate.'),table);
   const rows=model.displayRows.map((row,i)=>row.map((value,c)=>model.keys[c]==='start'||model.keys[c]==='end'?userTime(model.rows[i][c],actions.zone()):value));
   localTable(table,id+'-flows',model.headers,rows,[],index=>{
    const row=view.rows[index],facts=el('dl','dashboard-facts');
    for(const [label,value] of [['Period',row.period],['Side',displayName(row.sideCode)],['Direction',friendly(row.direction)],['Unit',row.unit],['Source status',friendly(row.sourceStatus)],['Selected track',friendly(row.selectedTrack)]])facts.append(el('dt','',label),el('dd','',value));
    detail.querySelector('.dashboard-facts')?.remove();detail.append(facts);
   },actions.zone);
  }catch(error){if(!disposed&&epoch===selection)detail.replaceChildren(refusalNote(error));}
 }
 return {body,shown:load(0),dispose(){disposed=true;generation++;selection++;}};
}

export function powerToolsBody(items:readonly string[],actions:Actions){
 const body=el('div','dashboard-tools');
 for(const id of items){const tool=powerTools.find(t=>t.id===id);if(!tool)continue;const link=button(tool.name,()=>actions.open(id));link.className='dashboard-tool';link.append(el('span','',tool.description),el('span','dashboard-tool-arrow','↗'));link.disabled=!actions.available(id);if(link.disabled)link.title='Your current roles do not allow this workspace.';body.append(link);}
 return {body};
}
export function systemStatusBody(topics:readonly StatusTopic[],market:()=>DashboardMarket){
 const body=el('div','dashboard-updates');
 function freshen(){
  body.replaceChildren();
  for(const topic of topics){
   const article=el('section','dashboard-update'),label=statusTopics.find(t=>t.id===topic)!.name;
   article.append(el('span','dashboard-update-source',topic==='headlines'?'NEWS COLLECTION':'SYSTEM'),el('h4','',label));
   if(topic==='headlines')article.append(el('p','','No headline source connected.'),el('p','fine-print','Website collection and headline feeds are not available in this release.'));
   else try{const now=market();if(topic==='market')article.append(closeFooter(now,levelsFooter).footer);else {const zone=el('p','fine-print');zone.append('Display time zone: ',userZone(now.zone));article.append(el('p','',now.historical?'Historical view · read only':'Working data · current knowledge'),zone);}}
   catch(error){article.append(el('p','muted',error instanceof Error?error.message:'Apply a context to see this update.'));}
   body.append(article);
  }
 }
 freshen();return {body,freshen};
}
