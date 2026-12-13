import {renderChart,clearChart,polarity,type ChartSpec} from './chart-view.js';
import {svgNode,svgTooltip} from './mini-chart-view.js';
import {displayInstant,publicText} from './market-view.js';

// Pictures of gas transport: gross pipeline volumes by gas day, chosen against
// maximum capacity, a route's legs and a route's assigned deliveries by gas day.
// Every amount is exact backend text. These helpers only place it: they add,
// subtract, net or convert nothing.

type Stage={reported:number;quantity:string|null;reportedQuantity:string|null};
export type OutlookRow={period:string;occurrences:number;contracted:string;nominated:Stage;scheduled:Stage;allocated:Stage;
 path:{pipeline:string;product:string;unit:string;direction:string;referenceCatalogId:string;referenceRevisionId:string}};
export type CapacityInterval={scope:string;label:string;from:string;through:string;chosenPerHour:string;maximumPerHour:string;remainingPerHour:string;withinLimit:boolean};
export type RouteDiagram={unit:string;nodes:{key:string;kind:'receipt'|'transit'|'delivery';role:string;pipeline:string;point:string}[];
 segments:{key:string;from:string;to:string;fuelFraction:string;lossFraction:string}[];
 plans:{plan:string;unavailableReason:string|null;segments:{key:string;receipt:string;fuel:string;loss:string;delivery:string;conserved:boolean;timingAligned:boolean}[]|null}[]};
export type Head={status:'final'|'provisional'|'withdrawn';quantity:string|null}|null;
export type CalendarRow={day:string;trade:string;tradeRevision:number;plan:string;assigned:string;nominated:Head;scheduled:Head;
 audit:{allocationPlanId:string;routePlanId:string;obligationId:string;tradeId:string}};

/** A native head in plain words: its quantity, marked provisional, or that it was withdrawn or has not arrived. */
export function headText(head:Head){
 if(head===null)return 'awaiting';if(head.status==='withdrawn')return 'withdrawn';
 if(head.quantity===null)throw Error('A reported head needs its quantity.');return head.status==='provisional'?`${head.quantity} provisional`:head.quantity;
}
export type Tile={label:string;value:string;unit?:string;detail:string};

const flow=(direction:string)=>direction==='receive'?'Receipts':'Deliveries';

/** One headline tile per gross window total the backend returned. A stage
 * without complete evidence says how many booked Side days have reported:
 * `occurrences` counts each trade Side on each gas day, not calendar days. */
export function outlookTiles<R extends OutlookRow>(totals:R[],name:(row:R)=>string):Tile[]{
 return totals.map(row=>{
  const stage=(label:string,s:Stage)=>s.quantity!==null?`${label} ${s.quantity}`:`${label} ${s.reported} of ${row.occurrences} booked Side days reported`;
  return {label:`${flow(row.path.direction)} contracted · ${name(row)}`,value:row.contracted,unit:row.path.unit,
   detail:[stage('Nominated',row.nominated),stage('Scheduled',row.scheduled),stage('Allocated',row.allocated)].join(' · ')};
 });
}

/** One bar chart per unit: contracted and scheduled receipts and deliveries by
 * period. A period without complete schedule evidence stays a gap. */
export function outlookCharts<R extends OutlookRow>(rows:R[],name:(row:R)=>string,period:'day'|'month'):ChartSpec[]{
 const units=[...new Set(rows.map(r=>r.path.unit))].sort();
 return units.map(unit=>{
  const series=new Map<string,{name:string;points:{x:string;label:string;y:string|null}[]}>();
  const shown=rows.filter(r=>r.path.unit===unit),names=new Set(shown.map(name));
  for(const row of shown){
   const scope=names.size>1?`${name(row)} · `:'';
   for(const [measure,value] of [['contracted',row.contracted],['scheduled',row.scheduled.quantity]] as const){
    const key=JSON.stringify([row.path.referenceCatalogId,row.path.referenceRevisionId,row.path.pipeline,row.path.product,row.path.direction,measure]);
    if(!series.has(key))series.set(key,{name:`${scope}${flow(row.path.direction)} · ${measure==='contracted'?'Contracted':'Scheduled'}`,points:[]});
    series.get(key)!.points.push({x:row.period,label:period==='month'?row.period.slice(0,7):row.period,y:value});
   }
  }
  return {title:`Gross pipeline volumes · ${unit}`,subtitle:'Receipts and deliveries are shown separately, never netted. A period without a complete schedule is left blank.',
   axis:'category',categoryTitle:period==='month'?'Gas month':'Gas day',unit,kind:'bar',series:[...series.values()]};
 });
}

/** One chart per capacity scope: chosen against maximum rate by interval.
 * An interval over its limit is drawn in the loss colour and says so. */
export function capacityCharts(profile:CapacityInterval[],unit:string,zone:string):ChartSpec[]{
 const scopes=[...new Map(profile.map(i=>[JSON.stringify([i.scope,i.label]),i])).values()];
 return scopes.map(scope=>{
  const intervals=profile.filter(i=>i.scope===scope.scope&&i.label===scope.label);
  const label=(i:CapacityInterval)=>`${displayInstant(i.from,zone)} – ${displayInstant(i.through,zone)}`;
  return {title:`${scope.scope} · ${scope.label}`,subtitle:'Chosen and maximum rate for each assessed interval.',axis:'category',categoryTitle:'Interval',unit:`${unit} / hour`,kind:'bar',
   series:[{name:'Chosen',points:intervals.map(i=>({x:i.from,label:label(i),y:i.chosenPerHour,text:i.withinLimit?`Remaining ${i.remainingPerHour}`:'Capacity exceeded',...(i.withinLimit?{}:{color:polarity.loss})}))},
    {name:'Maximum',points:intervals.map(i=>({x:i.from,label:label(i),y:i.maximumPerHour}))}]};
 });
}

/** Columns for a route picture: receipts first, each other node one column
 * past its furthest upstream node, deliveries last. Rows keep saved order. */
export function routeLayout(diagram:Pick<RouteDiagram,'nodes'|'segments'>){
 const keys=new Set(diagram.nodes.map(n=>n.key));
 if(keys.size!==diagram.nodes.length||diagram.segments.some(s=>!keys.has(s.from)||!keys.has(s.to)))throw Error('The route picture needs each segment to join two saved nodes.');
 const column=new Map(diagram.nodes.map(n=>[n.key,0]));
 for(let pass=0;pass<diagram.nodes.length;pass++){
  let moved=false;
  for(const s of diagram.segments){const next=column.get(s.from)!+1;if(next>column.get(s.to)!){column.set(s.to,next);moved=true;}}
  if(!moved)break;if(pass===diagram.nodes.length-1)throw Error('The route picture needs a route without cycles.');
 }
 const last=Math.max(0,...[...column.values()]);
 for(const n of diagram.nodes)if(n.kind==='delivery')column.set(n.key,Math.max(last,1));
 const columns=Math.max(...[...column.values()])+1,rows=new Map<number,number>();
 const placed=diagram.nodes.map(n=>{const c=column.get(n.key)!,r=rows.get(c)??0;rows.set(c,r+1);return {key:n.key,column:c,row:r};});
 return {columns,rows:Math.max(1,...rows.values()),nodes:placed};
}

/** Calendar months covering the assigned gas days, Monday first. Each cell
 * lists that day's assignments exactly as returned. */
export function calendarMonths(rows:CalendarRow[]){
 const byDay=new Map<string,CalendarRow[]>();for(const r of rows){if(!/^\d{4}-\d{2}-\d{2}$/.test(r.day))throw Error('A delivery calendar needs gas dates.');byDay.set(r.day,[...byDay.get(r.day)??[],r]);}
 const months=[...new Set(rows.map(r=>r.day.slice(0,7)))].sort();
 return months.map(month=>{
  const first=new Date(month+'-01T00:00:00Z'),lead=(first.getUTCDay()+6)%7,days=new Date(Date.UTC(first.getUTCFullYear(),first.getUTCMonth()+1,0)).getUTCDate();
  const cells:({day:string;entries:CalendarRow[]}|null)[]=Array(lead).fill(null);
  for(let d=1;d<=days;d++){const day=`${month}-${String(d).padStart(2,'0')}`;cells.push({day,entries:byDay.get(day)??[]});}
  while(cells.length%7)cells.push(null);
  const weeks=[];for(let i=0;i<cells.length;i+=7)weeks.push(cells.slice(i,i+7));
  return {month,label:first.toLocaleString('en-US',{month:'long',year:'numeric',timeZone:'UTC'}),weeks};
 });
}

const node=<K extends keyof HTMLElementTagNameMap>(tag:K,className?:string,text?:string)=>{const n=document.createElement(tag);if(className)n.className=className;if(text!==undefined)n.textContent=text;return n;};

export function renderTiles(host:HTMLElement,tiles:Tile[],label:string){
 const row=node('div','facility-tiles transport-tiles');row.setAttribute('aria-label',label);
 for(const t of tiles){const box=node('div','facility-tile'),value=node('strong','facility-tile-value',t.value);if(t.unit)value.append(' ',node('small','facility-tile-unit',t.unit));
  box.append(node('span','facility-tile-label',publicText(t.label)),value,node('small','transport-tile-detail',t.detail));row.append(box);}
 host.append(row);
}

/** Charts drawn into `host`; returns the chart hosts so a redraw can dispose them. */
export function renderCharts(host:HTMLElement,specs:ChartSpec[]):HTMLElement[]{
 return specs.map(spec=>{const chart=node('div','chart transport-chart');host.append(chart);renderChart(chart,spec);return chart;});
}
export function disposeCharts(charts:HTMLElement[]){for(const chart of charts.splice(0))clearChart(chart);}

/** Receipt → segments → delivery, with each leg's assessed quantities for the
 * chosen plan. Plans without a current assessment state their reason. */
export function renderRouteDiagram(host:HTMLElement,diagram:RouteDiagram){
 const section=node('section','card transport-route-diagram');section.setAttribute('aria-label','Route picture');section.append(node('h3','Route picture'));
 const layout=routeLayout(diagram),plans=diagram.plans.filter(p=>p.segments);
 const legs=(index:number)=>new Map((plans[index]?.segments??[]).map(s=>[s.key,s]));
 const controls=node('div','transport-route-plans');let selected=0;
 const picture=node('div','transport-route-picture');
 function draw(){
  const width=Math.max(480,layout.columns*220),height=Math.max(190,layout.rows*110+70),x=(c:number)=>60+c*((width-120)/Math.max(1,layout.columns-1)),y=(r:number)=>80+r*110;
  const at=new Map(layout.nodes.map(n=>[n.key,{x:x(n.column),y:y(n.row)}])),cols=new Map(layout.nodes.map(n=>[n.key,n.column])),kinds=new Map(diagram.nodes.map(n=>[n.key,n]));
  const svg=svgNode('svg',{viewBox:`0 0 ${width} ${height}`,role:'img','aria-label':'Route from receipt to delivery',class:'transport-route-svg'});
  const marker=svgNode('marker',{id:'transport-route-arrow',viewBox:'0 0 10 10',refX:9,refY:5,markerWidth:7,markerHeight:7,orient:'auto-start-reverse'});
  marker.append(svgNode('path',{d:'M0,0 L10,5 L0,10 z',class:'transport-route-arrow'}));const defs=svgNode('defs',{});defs.append(marker);svg.append(defs);
  const quantities=legs(selected);
  for(const s of diagram.segments){
   const a=at.get(s.from)!,b=at.get(s.to)!,q=quantities.get(s.key),idle=q&&q.receipt==='0';
   // A leg that skips a column on the same row arcs above the nodes it passes, so it never crosses them.
   const span=Math.abs(cols.get(s.to)!-cols.get(s.from)!),lift=a.y===b.y&&span>1?60:0,mid={x:(a.x+b.x)/2,y:(a.y+b.y)/2-lift};
   const line=svgNode('path',{d:`M${a.x+18},${a.y} Q${mid.x},${mid.y-lift} ${b.x-18},${b.y}`,fill:'none',class:'transport-route-leg','marker-end':'url(#transport-route-arrow)',...(idle?{'data-idle':''}:{}),...(q&&(!q.conserved||!q.timingAligned)?{'data-state':'danger'}:{})});
   const tip=q?`${s.key}: receipt ${q.receipt}, fuel ${q.fuel}, loss ${q.loss}, delivery ${q.delivery} ${diagram.unit}${q.conserved?'':' · conservation mismatch'}${q.timingAligned?'':' · transit timing misaligned'}`:`${s.key}: fuel fraction ${s.fuelFraction}, loss fraction ${s.lossFraction}`;
   svg.append(svgTooltip(line,tip));
   const text=svgNode('text',{x:mid.x,y:mid.y-8,class:'transport-route-leg-label','text-anchor':'middle'});text.textContent=q?`${q.receipt} → ${q.delivery}`:s.key;
   const sub=svgNode('text',{x:mid.x,y:mid.y+14,class:'transport-route-leg-detail','text-anchor':'middle'});sub.textContent=q?`${s.key} · fuel ${q.fuel}${q.loss!=='0'?` · loss ${q.loss}`:''}`:`fuel ${s.fuelFraction}`;
   svg.append(text,sub);
  }
  for(const n of layout.nodes){
   const p=at.get(n.key)!,info=kinds.get(n.key)!;
   const dot=svgNode('circle',{cx:p.x,cy:p.y,r:16,class:'transport-route-node','data-kind':info.kind});svg.append(svgTooltip(dot,`${n.key} · ${info.role} · ${info.pipeline} · ${info.point}`));
   const name=svgNode('text',{x:p.x,y:p.y+34,class:'transport-route-node-label','text-anchor':'middle'});name.textContent=n.key;
   const point=svgNode('text',{x:p.x,y:p.y+48,class:'transport-route-leg-detail','text-anchor':'middle'});point.textContent=info.point;svg.append(name,point);
  }
  picture.replaceChildren(svg);
 }
 if(plans.length>1){
  const label=node('label','','Chosen plan '),choose=node('select');for(const [i,p] of plans.entries())choose.add(new Option(p.plan,String(i)));
  choose.onchange=()=>{selected=Number(choose.value);draw();};label.append(choose);controls.append(label);
 }
 const caption=plans.length?`Leg quantities in ${diagram.unit} for ${plans.length>1?'the chosen plan':plans[0].plan}: receipt → delivery, with fuel and loss.`:'No chosen plan has a current assessment. Saved segments and their fuel fractions are shown.';
 controls.append(node('p','field-help',caption));
 for(const p of diagram.plans)if(!p.segments)controls.append(node('p','field-help',`${p.plan}: ${p.unavailableReason??'No current assessment'}`));
 section.append(controls,picture);host.append(section);draw();
}

/** A month calendar of each gas day's route assignments with the booked
 * obligation's own nominated and scheduled quantities beside them. */
export function renderDeliveryCalendar(host:HTMLElement,rows:CalendarRow[],unit:string){
 const section=node('section','card transport-calendar');section.setAttribute('aria-label','Assigned deliveries by gas day');
 section.append(node('h3','Assigned deliveries by gas day'));
 if(!rows.length){section.append(node('p','field-help','No current delivery assignment for this route. Assign a terminal delivery plan to see its gas days here.'));host.append(section);return;}
 const several=new Set(rows.map(r=>r.plan)).size>1;
 section.append(node('p','field-help',`Route quantity assigned to each booked delivery, with that trade's nominated and scheduled quantity, in ${unit}.${several?' Each route plan assignment is listed separately; the trade quantities are the same obligation\'s, not additional.':''}`));
 for(const month of calendarMonths(rows)){
  const table=node('table','transport-calendar-month'),caption=node('caption','',month.label),head=node('tr');table.append(caption);
  for(const d of ['Mon','Tue','Wed','Thu','Fri','Sat','Sun'])head.append(node('th','',d));const thead=node('thead');thead.append(head);table.append(thead);
  const body=node('tbody');
  for(const week of month.weeks){const tr=node('tr');for(const cell of week){const td=node('td');
   if(cell){td.dataset.day=cell.day;td.append(node('span','transport-calendar-day',String(Number(cell.day.slice(8)))));
    for(const e of cell.entries){const entry=node('div','transport-calendar-entry');entry.dataset.state=e.scheduled===null?'pending':e.scheduled.status==='final'?'scheduled':e.scheduled.status;
     entry.title=`${e.trade} revision ${e.tradeRevision} · ${e.plan} · assigned ${e.assigned} · nominated ${headText(e.nominated)} · scheduled ${headText(e.scheduled)} ${unit}`;
     entry.append(node('strong','',e.assigned),node('small','',`${e.trade}${several?' · '+e.plan:''} · scheduled ${headText(e.scheduled)}`));td.append(entry);}}
   else td.className='transport-calendar-blank';tr.append(td);}body.append(tr);}
  table.append(body);section.append(table);
 }
 const audit=node('details'),list=node('dl');audit.append(node('summary','','Audit & technical details'),list);
 for(const [plan,ids] of new Map(rows.map(r=>[r.plan,r.audit]))){list.append(node('dt','',plan),node('dd','',`Assignment ${ids.allocationPlanId} · route plan ${ids.routePlanId}`));}
 section.append(audit);host.append(section);
}
