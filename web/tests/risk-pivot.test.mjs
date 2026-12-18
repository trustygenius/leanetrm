import test from 'node:test';
import assert from 'node:assert/strict';
import {pivotOf,pivotDimensions,pivotDimensionLabels,deliveryPeriodLabel} from '../dist/risk-pivot.js';

// One book total of a shock. Every amount differs, so a cell that shows the wrong figure or the wrong measure of it fails.
const values=(delta,o={})=>({base:'1000',up:'1001',down:'999',upPnl:`${delta}1`,downPnl:`-${delta}1`,delta:String(delta),gamma:`0.${delta}`,
 display:{},currency:'USD',currencyReference:{code:'usd'},deltaUnit:'USD / MMBtu',gammaUnit:'USD / MMBtu²',...o});
const total=(bookId,book,measure,measureLabel,v)=>({bookId,book,measure,measureLabel,values:v});
const pv=(delta,o)=>total('b-east','Gas East','pv','Present value',values(delta,o));
const factor=(id,label,curve,kind,from,to,totals,target={})=>({factor:{id,label,coordinate:'market_quote',kind,unit:'USD / MMBtu',curves:[curve],
 deliveryFrom:from,deliveryTo:to,factor:{coordinate:'market_quote',target:{kind,...target}}},bump:'0.1',totals,positions:[]});
const contract=(id,label,curve,from,to,totals)=>factor(id,label,curve,'contract',from,to,totals);
const exact=pivot=>pivot.cells.map(row=>row.map(cell=>cell.map(value=>value.exact)));
const labels=list=>list.map(one=>one.label);

// Two curves over three months, in an order no arrangement keeps: Power has no February shock.
const power={deltaUnit:'USD / MWh',gammaUnit:'USD / MWh²'};
const twoByThree=[
 contract('p3','PJM West · Mar 2027','pjm_west','2027-03-01','2027-04-01',[pv(60,power)]),
 contract('g2','Henry Hub · Feb 2027','nymex_ng','2027-02-01','2027-03-01',[pv(20)]),
 contract('g1','Henry Hub · Jan 2027','nymex_ng','2027-01-01','2027-02-01',[pv(10)]),
 contract('p1','PJM West · Jan 2027','pjm_west','2027-01-01','2027-02-01',[pv(40,power)]),
 contract('g3','Henry Hub · Mar 2027','nymex_ng','2027-03-01','2027-04-01',[pv(30)]),
];

// One curve, two months, two books and two measures; a total no shock moves is stated too. The six moved deltas are powers of
// two, so a figure that added any of them would equal none of them.
const east=(measure,label,delta)=>total('b-east','Gas East',measure,label,values(delta));
const west=(measure,label,delta)=>total('b-west','Gas West',measure,label,values(delta));
const still=total('b-west','Gas West','execution_pnl','Execution P&L',{...values(0),upPnl:'0',downPnl:'0',delta:'0',gamma:'0'});
const twoBooks=[
 contract('jan','Henry Hub · Jan 2027','nymex_ng','2027-01-01','2027-02-01',[east('pv','Present value',1),east('execution_pnl','Execution P&L',2),west('pv','Present value',4),still]),
 contract('feb','Henry Hub · Feb 2027','nymex_ng','2027-02-01','2027-03-01',[east('pv','Present value',8),west('pv','Present value',16),west('execution_pnl','Execution P&L',32)]),
];

test('the five dimensions are offered under their business names',()=>{
 assert.deepEqual(pivotDimensions,['curve','delivery','book','measure','factor']);
 assert.deepEqual(pivotDimensionLabels,{curve:'Curve',delivery:'Delivery period',book:'Book',measure:'Measure',factor:'Shocked factor'});
});

test('a delivery period reads as the report words it: a month, a run of months, a day, or its two dates with the end exclusive',()=>{
 assert.equal(deliveryPeriodLabel('2027-01-01','2027-02-01'),'Jan 2027');
 assert.equal(deliveryPeriodLabel('2026-12-01','2027-01-01'),'Dec 2026');
 assert.equal(deliveryPeriodLabel('2027-01-01','2027-04-01'),'Jan 2027 – Mar 2027');
 assert.equal(deliveryPeriodLabel('2026-11-01','2027-02-01'),'Nov 2026 – Jan 2027');
 assert.equal(deliveryPeriodLabel('2027-01-05','2027-01-06'),'Jan 5, 2027');
 assert.equal(deliveryPeriodLabel('2028-02-29','2028-03-01'),'Feb 29, 2028');
 assert.equal(deliveryPeriodLabel('2027-12-31','2028-01-01'),'Dec 31, 2027');
 assert.equal(deliveryPeriodLabel('2027-01-05','2027-01-09'),'Jan 5, 2027 to Jan 9, 2027, exclusive');
 assert.equal(deliveryPeriodLabel('2027-01-15','2027-02-15'),'Jan 15, 2027 to Feb 15, 2027, exclusive');
 for(const [from,to] of [['2027-13-01','2027-02-01'],['2027-02-30','2027-03-01'],['soon','2027-02-01'],['2027-01-01','2027-1-9'],['2027-01-01T00:00:00Z','2027-02-01']])
  assert.throws(()=>deliveryPeriodLabel(from,to),/delivery date/i,`${from} to ${to}`);
});

test('curve by delivery period puts each value in its own cell, months in calendar order and curves in report order',()=>{
 const pivot=pivotOf(twoByThree,'delta','curve','delivery');
 assert.equal(pivot.available,true);
 assert.deepEqual(labels(pivot.rows),['PJM West','Henry Hub']);
 assert.deepEqual(labels(pivot.columns),['Jan 2027','Feb 2027','Mar 2027']);
 assert.deepEqual(exact(pivot),[[['40'],[],['60']],[['10'],['20'],['30']]]);
 assert.equal(pivot.unit,null,'gas and power deltas have different units, so no one unit heads the pivot');
 assert.deepEqual(pivot.cells.map(row=>row.map(cell=>cell.map(value=>value.unit))),[[['USD / MWh'],[],['USD / MWh']],[['USD / MMBtu'],['USD / MMBtu'],['USD / MMBtu']]]);
 assert.deepEqual(pivot.cells.flat(2).map(value=>value.tells),[[],[],[],[],[]],'a value alone in its cell needs nothing to tell it apart');
});

test('the transposed arrangement holds the same values, and there is never a total row or column',()=>{
 const pivot=pivotOf(twoByThree,'delta','delivery','curve');
 assert.deepEqual(labels(pivot.rows),['Jan 2027','Feb 2027','Mar 2027']);
 assert.deepEqual(labels(pivot.columns),['PJM West','Henry Hub']);
 assert.deepEqual(exact(pivot),[[['40'],['10']],[[],['20']],[['60'],['30']]]);
 for(const rows of pivotDimensions)for(const columns of pivotDimensions){
  if(rows===columns)continue;
  const any=pivotOf(twoByThree,'delta',rows,columns);
  assert.equal(any.cells.length,any.rows.length);
  assert.ok(any.cells.every(row=>row.length===any.columns.length));
  assert.ok(![...labels(any.rows),...labels(any.columns)].some(label=>/total|sum|all\b/i.test(label)),`${rows} by ${columns} has no total heading`);
  assert.deepEqual(any.cells.flat(2).map(value=>value.exact).sort(),['10','20','30','40','60'],`${rows} by ${columns} states each value once and adds none`);
 }
});

test('the chosen value fills the cells with its own figures and unit',()=>{
 assert.deepEqual(exact(pivotOf(twoByThree,'gamma','curve','delivery')),[[['0.40'],[],['0.60']],[['0.10'],['0.20'],['0.30']]]);
 const up=pivotOf(twoByThree,'upPnl','curve','delivery');
 assert.deepEqual(exact(up),[[['401'],[],['601']],[['101'],['201'],['301']]]);
 assert.equal(up.unit,'USD','P&L is in the report currency, which every value here shares');
 assert.deepEqual(exact(pivotOf(twoByThree,'downPnl','curve','delivery')),[[['-401'],[],['-601']],[['-101'],['-201'],['-301']]]);
 assert.equal(pivotOf(twoByThree.slice(1,3),'delta','curve','delivery').unit,'USD / MMBtu');
 assert.equal(pivotOf(twoByThree.slice(1,3),'gamma','curve','delivery').unit,'USD / MMBtu²');
});

test('several values in one cell are listed, each with what tells it apart, and never added',()=>{
 const byBook=pivotOf(twoBooks,'delta','book','measure');
 assert.deepEqual(labels(byBook.rows),['Gas East','Gas West']);
 assert.deepEqual(labels(byBook.columns),['Present value','Execution P&L']);
 assert.deepEqual(exact(byBook),[[['1','8'],['2']],[['4','16'],['32']]]);
 assert.deepEqual(byBook.cells[0][0].map(value=>value.tells),[['Henry Hub · Jan 2027'],['Henry Hub · Feb 2027']]);
 assert.deepEqual(byBook.cells[0][1][0].tells,[]);

 const byMonth=pivotOf(twoBooks,'delta','delivery','book');
 assert.deepEqual(exact(byMonth),[[['1','2'],['4']],[['8'],['16','32']]]);
 assert.deepEqual(byMonth.cells[0][0].map(value=>value.tells),[['Present value'],['Execution P&L']]);
 assert.deepEqual(byMonth.cells[1][1].map(value=>value.tells),[['Present value'],['Execution P&L']]);

 const byFactor=pivotOf(twoBooks,'delta','factor','measure');
 assert.deepEqual(labels(byFactor.rows),['Henry Hub · Jan 2027','Henry Hub · Feb 2027']);
 assert.deepEqual(exact(byFactor),[[['1','4'],['2']],[['8','16'],['32']]]);
 assert.deepEqual(byFactor.cells[1][0].map(value=>value.tells),[['Gas East'],['Gas West']]);

 const byCurve=pivotOf(twoBooks,'delta','curve','delivery');
 assert.deepEqual(exact(byCurve),[[['1','2','4'],['8','16','32']]]);
 assert.deepEqual(byCurve.cells[0][0].map(value=>value.tells),[['Gas East','Present value'],['Gas East','Execution P&L'],['Gas West','Present value']]);

 const byMeasure=pivotOf(twoBooks,'delta','measure','curve');
 assert.deepEqual(exact(byMeasure),[[['1','4','8','16']],[['2','32']]]);
 assert.deepEqual(byMeasure.cells[0][0].map(value=>value.tells),[['Henry Hub · Jan 2027','Gas East'],['Henry Hub · Jan 2027','Gas West'],['Henry Hub · Feb 2027','Gas East'],['Henry Hub · Feb 2027','Gas West']]);
});

test('every pair of dimensions arranges the same six moved values, and swapping the pair transposes the cells',()=>{
 for(const rows of pivotDimensions)for(const columns of pivotDimensions){
  if(rows===columns)continue;
  const pivot=pivotOf(twoBooks,'delta',rows,columns),mirror=pivotOf(twoBooks,'delta',columns,rows);
  assert.equal(pivot.available,true,`${rows} by ${columns}`);
  assert.deepEqual(pivot.cells.flat(2).map(value=>value.exact).sort(),['1','16','2','32','4','8'],`${rows} by ${columns}: the unmoved total is not listed and nothing is added`);
  assert.deepEqual(exact(pivot),pivot.rows.map((_,r)=>pivot.columns.map((_,c)=>mirror.cells[c][r].map(value=>value.exact))),`${rows} by ${columns} transposes`);
 }
});

test('books and measures are told apart by identity, not by name',()=>{
 const sameName=[contract('jan','Henry Hub · Jan 2027','nymex_ng','2027-01-01','2027-02-01',
  [total('b-1','Gas','pv','Present value',values(1)),total('b-2','Gas','pv','Present value',values(2))])];
 const pivot=pivotOf(sameName,'delta','book','measure');
 assert.deepEqual(labels(pivot.rows),['Gas','Gas']);
 assert.deepEqual(exact(pivot),[[['1']],[['2']]]);
});

test('a factor is placed by the delivery period its report states: contract dates, a bucket\'s dates, the whole curve, or selected points',()=>{
 const one=delta=>[pv(delta)];
 const mixed=[
  factor('all','Henry Hub · all retained contracts','nymex_ng','parallel',null,null,one(1)),
  factor('bucket','Henry Hub · Jan 2027 – Mar 2027','nymex_ng','delivery_bucket',null,null,one(2),{from:'2027-01-01',to:'2027-04-01'}),
  contract('feb','Henry Hub · Feb 2027','nymex_ng','2027-02-01','2027-03-01',one(3)),
  factor('points','Henry Hub · Jan 2027 · output position 3','nymex_ng','points',null,null,one(4)),
  contract('jan','Henry Hub · Jan 2027','nymex_ng','2027-01-01','2027-02-01',one(5)),
  factor('quoted','Henry Hub · Jan 2027 · output position 1','nymex_ng','points','2027-01-01','2027-02-01',one(6)),
 ];
 const pivot=pivotOf(mixed,'delta','delivery','curve');
 assert.deepEqual(labels(pivot.rows),['Jan 2027','Jan 2027 – Mar 2027','Feb 2027','Whole curve','Selected curve points']);
 assert.deepEqual(exact(pivot),[[['5','6']],[['2']],[['3']],[['1']],[['4']]]);
 assert.deepEqual(labels(pivot.columns),['Henry Hub'],'every kind of factor label names the same curve');
});

test('a factor whose period cannot be read is never placed in another period',()=>{
 const unknownKind=[factor('x','Henry Hub · something new','nymex_ng','future_kind',null,null,[pv(1)]),contract('jan','Henry Hub · Jan 2027','nymex_ng','2027-01-01','2027-02-01',[pv(2)])];
 const pivot=pivotOf(unknownKind,'delta','delivery','book');
 assert.deepEqual(labels(pivot.rows),['Jan 2027','Delivery period not stated']);
 assert.deepEqual(exact(pivot),[[['2']],[['1']]]);
 const halfStated=[factor('x','Henry Hub · Jan 2027','nymex_ng','contract','2027-01-01',null,[pv(1)])];
 assert.deepEqual(labels(pivotOf(halfStated,'delta','delivery','book').rows),['Delivery period not stated']);
 const bucketWithoutDates=[factor('x','Henry Hub · Jan 2027','nymex_ng','delivery_bucket',null,null,[pv(1)])];
 assert.deepEqual(labels(pivotOf(bucketWithoutDates,'delta','delivery','book').rows),['Delivery period not stated']);
 const unreadable=pivotOf([contract('x','Henry Hub · Jan 2027','nymex_ng','2027-01-01','2027-02-31',[pv(1)])],'delta','delivery','book');
 assert.equal(unreadable.available,false);
 assert.match(unreadable.reason,/delivery date/i);
 assert.equal(pivotOf([contract('x','Henry Hub · Jan 2027','nymex_ng','2027-01-01','2027-02-31',[pv(1)])],'delta','book','measure').available,true,
  'an arrangement that does not use the period is unaffected');
});

test('a curve is named from its factors only when they agree, and is otherwise shown by its code',()=>{
 const one=[pv(1)];
 const name=factors=>labels(pivotOf(factors,'delta','curve','book').rows);
 assert.deepEqual(name([contract('a','Spark spread · version 2 · Jan 2027','spark','2027-01-01','2027-02-01',one)]),['Spark spread · version 2'],'a name may itself hold the separator');
 assert.deepEqual(name([factor('a','Henry Hub · all retained outputs','nymex_ng','parallel',null,null,one)]),['Henry Hub']);
 assert.deepEqual(name([factor('a','Henry Hub · Jan 2027 · output position 3','nymex_ng','points',null,null,one)]),['Henry Hub']);
 assert.deepEqual(name([factor('a','Henry Hub · Jan 2027 – Mar 2027','nymex_ng','delivery_bucket',null,null,one,{from:'2027-01-01',to:'2027-04-01'})]),['Henry Hub']);
 assert.deepEqual(name([contract('a','Henry Hub · Jan 2027','nymex_ng','2027-01-01','2027-02-01',one),contract('b','Henry Hub Gas · Feb 2027','nymex_ng','2027-02-01','2027-03-01',one)]),['nymex_ng'],'two names for one curve');
 assert.deepEqual(name([contract('a','Henry Hub','nymex_ng','2027-01-01','2027-02-01',one)]),['nymex_ng'],'a label with no period after the name');
 assert.deepEqual(name([factor('a','Henry Hub · something new','nymex_ng','future_kind',null,null,one)]),['nymex_ng'],'a kind of factor this page does not know');
 assert.deepEqual(name([contract('a','Henry Hub · Jan 2027','nymex_ng','2027-01-01','2027-02-01',one),contract('b','Henry Hub · Jan 2027','nymex_ng_alt','2027-01-01','2027-02-01',one)]),
  ['Henry Hub (nymex_ng)','Henry Hub (nymex_ng_alt)'],'two curves of one name are told apart by their codes');
 const noCurve=[{...contract('a','Henry Hub · Jan 2027','nymex_ng','2027-01-01','2027-02-01',one)}];noCurve[0].factor={...noCurve[0].factor,curves:['nymex_ng','ice_b']};
 const refused=pivotOf(noCurve,'delta','curve','book');
 assert.equal(refused.available,false);
 assert.match(refused.reason,/single curve/i);
 assert.equal(pivotOf(noCurve,'delta','book','measure').available,true);
});

test('a pivot is unavailable, with its reason, when both axes are one dimension or no shock moves a book measure',()=>{
 for(const dimension of pivotDimensions){
  const same=pivotOf(twoByThree,'delta',dimension,dimension);
  assert.equal(same.available,false);
  assert.match(same.reason,/two different/i);
 }
 const unmoved=pivotOf([contract('jan','Henry Hub · Jan 2027','nymex_ng','2027-01-01','2027-02-01',[still])],'delta','curve','delivery');
 assert.equal(unmoved.available,false);
 assert.equal(unmoved.reason,'No shock in this report moves a book measure.');
 const none=pivotOf([],'delta','curve','delivery');
 assert.equal(none.available,false);
 assert.equal(none.reason,'This report holds no curve shock.');
});

test('values in several currencies or units stay separate and each states its own',()=>{
 const eur={currency:'EUR',currencyReference:{code:'eur'},deltaUnit:'EUR / MMBtu'};
 const mixed=[contract('jan','Henry Hub · Jan 2027','nymex_ng','2027-01-01','2027-02-01',[pv(1),pv(2,eur)])];
 const pivot=pivotOf(mixed,'delta','curve','delivery');
 assert.equal(pivot.unit,null);
 assert.deepEqual(pivot.cells[0][0].map(value=>[value.exact,value.unit,value.tells]),[['1','USD / MMBtu',[]],['2','EUR / MMBtu',[]]]);
 assert.deepEqual(pivotOf(mixed,'upPnl','curve','delivery').cells[0][0].map(value=>value.unit),['USD','EUR']);
});
