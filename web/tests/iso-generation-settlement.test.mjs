import test from 'node:test';
import assert from 'node:assert/strict';
import {browserAvailable,browserTestTimeout,withBrowserPage} from './browser-page.mjs';
import {themeAudit} from './theme-audit.mjs';
import { dayStatus, changeLabel, lineStatus } from '../dist/iso-generation-settlement.js';

test('generation settlement distinguishes a missing receipt from a stale or current one', () => {
  assert.equal(dayStatus({ended:false}), 'Day open');
  assert.equal(dayStatus({ended:true, sequence:null}), 'No receipt');
  assert.equal(dayStatus({ended:true, sequence:1, stale:true}), 'Inputs changed');
  assert.equal(dayStatus({ended:true, sequence:2, stale:false}), 'Current');
});

test('settlement names all six transitions and preserves gap reasons', () => {
  assert.deepEqual(['adjustment','realised_withdrawn','estimate_restated','estimate_settled',
    'estimate_withdrawn','gap_resolved'].map(changeLabel),
    ['Adjustment','Realised amount withdrawn','Estimate restated','Estimate settled','Estimate withdrawn','Gap resolved']);
  assert.equal(lineStatus({state:'gap', reason:'reading_overdue'}), 'Gap · Reading overdue');
  assert.equal(lineStatus({state:'estimated'}), 'Estimated');
  assert.equal(lineStatus({state:'realised'}), 'Realised');
});

const page = '<!doctype html><link rel="stylesheet" href="/app.css"><section class="exchange-intake"><div id="settlement"></div></section>';
test('a corrected generation day retains the first receipt and the selected comparison across all themes',
  {skip:!browserAvailable, timeout:browserTestTimeout}, ()=>withBrowserPage(page,async evaluate=>{
    await evaluate(`(async()=>{
      const {createGenerationSettlement}=await import('/iso-generation-settlement.js');
      const date='2020-12-18',at='2020-12-20T05:00:00Z';
      const totals={dayAhead:'25000',deviation:'-7200',realised:'17800',net:'17800',estimated:'0',gaps:0,
        awardedMwh:'500',meteredMwh:'410',deviationMwh:'-90'};
      const old={...totals,deviation:'-8000',realised:'17000',net:'17000',meteredMwh:'400',deviationMwh:'-100'};
      const before={operatingDate:date,sequence:1,knownAt:at,valuationAt:at,totals:old,inputSha256:'first',lines:[],changes:[]};
      const after={...before,sequence:2,totals,inputSha256:'second',changes:[{start:at,side:'deviation',label:'adjustment',
        beforeAmount:'-400',afterAmount:'400',difference:'800',inputs:['meter']}]};
      window.calls=[];window.tables={};window.notice='';
      let saved=false;
      const api=async(path,body)=>{
        calls.push({path,body});
        if(path.startsWith('iso/topology?')){
          const q=new URL(path,location.href).searchParams;
          const offset=Number(q.get('offset'));
          const rows=offset?[{id:'hub',isoMarketCode:'pjm',nodeCode:'HUB',displayName:'Hub'}]:[];
          return {nodesPage:{offset,total:201,rows,hasMore:offset===0}};
        }
        if(path.endsWith('/positions'))return [{tradeId:'unit',tradeReference:'TR-000001',operatorResource:'Unit A',nodeId:'node',
          node:'Generator',book:'Generation',currency:'USD',canDetermine:true,isoReferenceCatalogId:'catalog',
          isoReferenceRevisionId:'revision',deliveryFrom:date,deliveryTo:'2020-12-19'}];
        if(path.endsWith('/determine')){saved=true;return after;}
        if(path.endsWith('/receipt'))return before;
        if(!path.endsWith('/settlement'))throw Error('Unexpected request');
        if(window.failRefresh)throw Error('Month unavailable');
        return {knownAt:at,totals,hours:[{start:at,totals}],lines:[],basis:body.referenceNodeId?{amount:'-1000'}:null,
          days:[{operatingDate:date,ended:true,sequence:saved?2:1,stale:!saved,totals}],receipts:saved?[after,before]:[before]};
      };
      const host=document.querySelector('#settlement');
      const redraw=()=>{
        host.replaceChildren();
        view.render(host,{working:true,nodesPage:{hasMore:true,rows:[]}});
      };
      const view=createGenerationSettlement({api,zone:()=>'America/New_York',isDisabled:()=>false,redraw,
        request:{forPayload:()=>'command',clear(){}},setMessage(text){window.notice=text;},setBusy(){},
        drawTable:(key,parent,title,headers,fields,rows,ids,numeric,open)=>{
          tables[key]={title,rows:rows('America/New_York'),open};
        }});
      await view.load();
      tables['generation-positions'].open(0);
    })()`);
    assert.equal(await evaluate("tables['generation-days'].rows[0][2]"),'Inputs changed');
    assert.equal(await evaluate("tables['generation-hours'].rows[0][6]"),'17800');
    await evaluate("[...document.querySelectorAll('button')].find(b=>b.textContent==='Next').click()");
    const query=new URLSearchParams((await evaluate("calls.at(-1).path")).split('?')[1]);
    assert.equal(query.get('offset'),'200');
    assert.equal(query.get('referenceRevisionId'),'revision');
    await evaluate("document.querySelector('select').value='hub';document.querySelector('form').requestSubmit()");
    assert.match(await evaluate("document.querySelector('#settlement').textContent"),/Settled basis -1000/);
    for (const skin of ['daybreak','foundry','energy']) for (const tone of ['light','dark']) {
      const report=await evaluate(`(()=>{
        Object.assign(document.documentElement.dataset,{skin:'${skin}',tone:'${tone}'});
        document.querySelector('select').focus();
        return ${themeAudit}(document.querySelector('#settlement'),${tone==='light'?1:0.2});
      })()`);
      assert.deepEqual(report.text,[],skin+' '+tone);
      assert.equal(await evaluate("document.activeElement.value"),'hub');
    }
    await evaluate("[...document.querySelectorAll('button')].find(b=>b.textContent.startsWith('Determine')).click()");
    assert.deepEqual(await evaluate("calls.find(c=>c.path.endsWith('/determine')).body"),
      {tradeId:'unit',operatingDate:'2020-12-18',requestId:'command'});
    assert.equal(await evaluate("tables['generation-days'].rows[0][2]"),'Current');
    assert.deepEqual(await evaluate("tables['generation-changes'].rows[0].slice(2)"),['Adjustment','-400','400','800','Meter']);
    assert.equal(await evaluate("document.querySelector('select').value"),'hub');
    await evaluate("tables['generation-receipts'].open(1)");
    assert.equal(await evaluate("tables['generation-lines'].title"),'Receipt 1 · Native intervals');
    // A confirmed determination remains readable even if refreshing the month fails.
    await evaluate("window.failRefresh=true;[...document.querySelectorAll('button')].find(b=>b.textContent.startsWith('Determine')).click()");
    assert.equal(await evaluate("tables['generation-lines'].title"),'Receipt 2 · Native intervals');
    assert.match(await evaluate('window.notice'),/Receipt 2.*refresh/i);
    assert.equal(await evaluate("[...document.querySelectorAll('button')].some(b=>b.textContent.startsWith('Determine')&&!b.disabled)"),false);
    await evaluate("window.failRefresh=false;document.querySelector('form').requestSubmit()");
    assert.equal(await evaluate("tables['generation-lines'].title"),'Current inputs · Native intervals');
    assert.equal(await evaluate("calls.filter(c=>c.path.endsWith('/determine')).length"),2);
  }));
