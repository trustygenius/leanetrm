import test from 'node:test';
import assert from 'node:assert/strict';
import {columnGeometry,shareGeometry,meterColumns} from '../dist/facility-figures.js';

const box={width:300,height:100};
const close=(a,b)=>Math.abs(a-b)<0.02;

test('stacked columns place each segment on the one below, scaled to the tallest column or mark',()=>{
 const g=columnGeometry([{label:'1 Jan',stack:[{key:'a',value:'60'},{key:'b',value:'40'}],marks:[]},{label:'2 Jan',stack:[{key:'a',value:'50'}],marks:[{key:'m',value:'200'}]}],box);
 assert.equal(g.columns.length,2);
 const [first,second]=g.columns;
 assert.ok(first.x+first.width<=second.x,'columns do not overlap');
 const [a,b]=first.stack;
 assert.ok(close(a.y,b.y+b.height),'the second segment sits on the first');
 assert.ok(close(a.height/b.height,60/40));
 assert.ok(close(second.marks[0].y,0),'the largest value reaches the top of the plot');
 assert.ok(close(a.y+a.height,box.height),'every column starts at the baseline');
 assert.ok(close(second.stack[0].height,box.height/4));
});

test('a column of zeros or no columns at all stays inside its box',()=>{
 const g=columnGeometry([{label:'d',stack:[{key:'a',value:'0'}],marks:[{key:'m',value:'0'}]}],box);
 assert.equal(g.columns[0].stack[0].height,0);
 assert.ok(g.columns[0].marks[0].y>=0&&g.columns[0].marks[0].y<=box.height);
 assert.deepEqual(columnGeometry([],box).columns,[]);
});

test('exact fractions are placed and an unreadable or negative segment is refused rather than guessed',()=>{
 const g=columnGeometry([{label:'d',stack:[{key:'a',value:'1/3'},{key:'b',value:'2/3'}],marks:[]}],box);
 assert.ok(close(g.columns[0].stack[1].height,2*g.columns[0].stack[0].height));
 assert.throws(()=>columnGeometry([{label:'d',stack:[{key:'a',value:'lots'}],marks:[]}],box));
 assert.throws(()=>columnGeometry([{label:'d',stack:[{key:'a',value:'-5'}],marks:[]}],box));
});

test('a share bar lays segments end to end and places marks on the same scale',()=>{
 const g=shareGeometry([{key:'x',value:'60'},{key:'y',value:'25'},{key:'z',value:'5'}],[{key:'limit',value:'120'}],240);
 const [x,y,z]=g.segments;
 assert.ok(close(x.x,0)&&close(y.x,x.x+x.width)&&close(z.x,y.x+y.width));
 assert.ok(close(x.width/y.width,60/25));
 assert.ok(close(g.marks[0].x,240),'the largest extent fills the track');
 assert.ok(z.x+z.width<g.marks[0].x);
});

test('meter rows become allocated, unallocated and over-allocated segments with the reported quantity marked',()=>{
 const columns=meterColumns([
  {day:'2021-01-01',measured:'100',allocated:'60',unallocated:'40'},
  {day:'2021-01-02',measured:'90',allocated:'92',unallocated:'-2'},
  {day:'2021-01-03',measured:'80',allocated:null,unallocated:null}]);
 assert.deepEqual(columns.map(c=>c.stack),[
  [{key:'allocated',value:'60'},{key:'unallocated',value:'40'}],
  [{key:'allocated',value:'90'},{key:'over',value:'2'}],
  [{key:'awaiting',value:'80'}]]);
 assert.deepEqual(columns.map(c=>c.marks),[[{key:'reported',value:'100'}],[{key:'reported',value:'90'}],[{key:'reported',value:'80'}]]);
 assert.deepEqual(columns.map(c=>c.label),['2021-01-01','2021-01-02','2021-01-03']);
});
