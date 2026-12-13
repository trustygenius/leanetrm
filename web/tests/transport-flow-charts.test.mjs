import test from 'node:test';
import assert from 'node:assert/strict';
import {outlookTiles,outlookCharts,capacityCharts,routeLayout,calendarMonths,headText} from '../dist/transport-flow-charts.js';
import {polarity} from '../dist/chart-view.js';

const stage=(quantity,reported=1)=>({reported,quantity,reportedQuantity:quantity});
const row=(period,direction,contracted,scheduled,patch={})=>({period,occurrences:1,contracted,nominated:stage(null,0),scheduled:stage(scheduled,scheduled===null?0:1),allocated:stage(null,0),
 path:{pipeline:'line_a',product:'gas',unit:'MMBtu',direction,referenceCatalogId:'c',referenceRevisionId:'r'},...patch});
const name=r=>r.path.pipeline==='line_a'?'Line A':'Line B';

test('outlook tiles show each backend window total and say how much evidence has reported',()=>{
 const tiles=outlookTiles([{...row('2026-12-01','receive','3000','2250'),occurrences:3},{...row('2026-12-01','deliver','1000',null),occurrences:2}],name);
 assert.deepEqual(tiles.map(t=>[t.label,t.value,t.unit]),[['Receipts contracted · Line A','3000','MMBtu'],['Deliveries contracted · Line A','1000','MMBtu']]);
 assert.match(tiles[0].detail,/Scheduled 2250/);
 assert.match(tiles[1].detail,/Scheduled 0 of 2 booked Side days reported/);
});

test('outlook charts keep receipts and deliveries apart, leave incomplete schedules blank and split units',()=>{
 const charts=outlookCharts([row('2026-12-01','receive','100','90'),row('2026-12-01','deliver','80',null),row('2026-12-02','receive','100','100'),
  row('2026-12-01','receive','5','5',{path:{pipeline:'line_b',product:'gas',unit:'GJ',direction:'receive',referenceCatalogId:'c',referenceRevisionId:'r'}})],name,'day');
 assert.deepEqual(charts.map(c=>c.unit),['GJ','MMBtu']);
 const mmbtu=charts[1];
 assert.deepEqual(mmbtu.series.map(s=>s.name),['Receipts · Contracted','Receipts · Scheduled','Deliveries · Contracted','Deliveries · Scheduled']);
 assert.deepEqual(mmbtu.series[1].points.map(p=>[p.x,p.y]),[['2026-12-01','90'],['2026-12-02','100']]);
 assert.deepEqual(mmbtu.series[3].points.map(p=>p.y),[null]);
 const both=outlookCharts([row('2026-12','receive','1','1'),row('2026-12','receive','2','2',{path:{pipeline:'line_b',product:'gas',unit:'MMBtu',direction:'receive',referenceCatalogId:'c',referenceRevisionId:'r'}})],name,'month')[0];
 assert.equal(both.series[0].name,'Line A · Receipts · Contracted');assert.equal(both.categoryTitle,'Gas month');
});

test('capacity charts show chosen against maximum per scope and mark an exceeded interval',()=>{
 const interval=(scope,label,from,chosen,maximum,within)=>({scope,label,from,through:from.replace('08:','09:'),chosenPerHour:chosen,maximumPerHour:maximum,remainingPerHour:'r',withinLimit:within});
 const charts=capacityCharts([interval('Agreement','Whole entitlement','2032-03-14T08:00:00Z','110','100',false),interval('Path','path_a','2032-03-14T08:00:00Z','40','50',true)],'MMBtu','UTC');
 assert.deepEqual(charts.map(c=>c.title),['Agreement · Whole entitlement','Path · path_a']);
 assert.equal(charts[0].unit,'MMBtu / hour');
 assert.deepEqual(charts[0].series.map(s=>[s.name,s.points[0].y]),[['Chosen','110'],['Maximum','100']]);
 assert.equal(charts[0].series[0].points[0].color,polarity.loss);assert.equal(charts[0].series[0].points[0].text,'Capacity exceeded');
 assert.equal(charts[1].series[0].points[0].color,undefined);
});

test('route layout places receipts first, transit by furthest upstream node and deliveries last',()=>{
 const nodes=[['a','receipt'],['h','transit'],['m','transit'],['b','delivery'],['c','delivery']].map(([key,kind])=>({key,kind}));
 const segments=[['a','h'],['h','m'],['h','b'],['m','c']].map(([from,to])=>({key:from+to,from,to}));
 const layout=routeLayout({nodes,segments});
 assert.equal(layout.columns,4);
 assert.deepEqual(Object.fromEntries(layout.nodes.map(n=>[n.key,n.column])),{a:0,h:1,m:2,b:3,c:3});
 assert.deepEqual(layout.nodes.filter(n=>n.column===3).map(n=>n.row),[0,1]);
 assert.throws(()=>routeLayout({nodes,segments:[...segments,{key:'x',from:'a',to:'missing'}]}),/two saved nodes/);
 assert.throws(()=>routeLayout({nodes,segments:[...segments,{key:'mh',from:'m',to:'h'}]}),/without cycles/);
});

test('delivery calendar lays out Monday-first months and keeps every entry of a day',()=>{
 const entry=(day,trade)=>({day,trade,tradeRevision:1,assigned:'98',nominated:null,scheduled:null});
 const months=calendarMonths([entry('2026-12-01','TR-1'),entry('2026-12-01','TR-2'),entry('2027-01-31','TR-1')]);
 assert.deepEqual(months.map(m=>m.label),['December 2026','January 2027']);
 const december=months[0].weeks.flat();
 assert.equal(december[0],null);assert.equal(december[1].day,'2026-12-01');
 assert.deepEqual(december[1].entries.map(e=>e.trade),['TR-1','TR-2']);
 assert.equal(months[1].weeks.flat().filter(Boolean).length,31);
 assert.ok(months.every(m=>m.weeks.every(w=>w.length===7)));
 assert.throws(()=>calendarMonths([entry('Dec 1','TR-1')]),/gas dates/);
});

test('a native head reads as its quantity, provisional, withdrawn or awaiting',()=>{
 assert.equal(headText(null),'awaiting');assert.equal(headText({status:'withdrawn',quantity:null}),'withdrawn');
 assert.equal(headText({status:'provisional',quantity:'97'}),'97 provisional');assert.equal(headText({status:'final',quantity:'0'}),'0');
 assert.throws(()=>headText({status:'final',quantity:null}),/needs its quantity/);
});
