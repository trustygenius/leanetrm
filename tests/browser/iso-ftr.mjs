import {openPositions} from './blotter-query.mjs';
import {closeNewTrade,startNewTrade} from './new-trade.mjs';

export async function run({command,evaluate,wait,click,set,persona,check,shot,idle,url}){
  await command('Runtime.enable');
  await command('Page.enable');
  await command('Emulation.setDeviceMetricsOverride',{width:1440,height:1050,deviceScaleFactor:1,mobile:false});
  await command('Page.navigate',{url:url+'/'});
  await wait("document.querySelector('#nav-futures')&&"+idle,30000);

  // 1. Trader Blotter: verify booked ISO FTR rows, FTR pill, summary strip, and docked FTR detail view
  await persona('trader');
  const frame=await evaluate("(async()=>{const w=await(await window.workspaceFetch('/api/workspace')).json();return w.frames.find(f=>f.at.startsWith('2020-12-18')&&w.initialFrameIds.includes(f.id)).id;})()");
  await set('#snapshot',frame);
  await wait(idle,20000);
  await openPositions(click,wait);
  await wait("!!document.querySelector('#desk-positions .tabulator-row[data-row-key]')&&document.querySelector('#futures-page').dataset.pricingState==='complete'&&"+idle,30000);
  await set('#blotter-row-group','');
  await wait(idle,15000);

  await check('Blotter renders booked ISO FTR/CRR rows with FTR badge and ISO FTR/CRR PV summary strip',
    "document.querySelector('#desk-positions').textContent.includes('NODE_A')&&document.querySelector('#desk-positions').textContent.includes('FTR')&&document.querySelector('#blotter-strip')?.textContent.includes('ISO FTR/CRR PV')&&document.querySelector('#error').hidden");

  await check('An obligation without a cleared auction mark shows Not valued with its reason in plain words',
    `(()=>{
      const row=[...document.querySelectorAll('#desk-positions .tabulator-row[data-row-key]')].find(r=>r.textContent.includes('NODE_D')&&r.textContent.includes('NODE_B'));
      const cell=row?.querySelector('.desk-unvalued');
      return cell?.querySelector('.desk-chip').textContent==='Not valued'&&cell.textContent.includes('No cleared auction mark for part of its delivery at this close')&&!row.textContent.includes('iso_ftr_mta_missing');
    })()`);

  await check('An obligation on a node with two day-ahead sources shows Not valued with its reason in plain words',
    `(()=>{
      const row=[...document.querySelectorAll('#desk-positions .tabulator-row[data-row-key]')].find(r=>r.textContent.includes('NODE_E'));
      const cell=row?.querySelector('.desk-unvalued');
      return cell?.querySelector('.desk-chip').textContent==='Not valued'&&cell.textContent.includes('Multiple day-ahead LMP sources match the same pricing node')&&!row.textContent.includes('iso_ftr_da_source_ambiguous');
    })()`);

  // Open an ISO FTR row in the Blotter details pane
  await evaluate(`(()=>{
    const rows=[...document.querySelectorAll('#desk-positions .tabulator-row[data-row-key]')];
    const ftrRow=rows.find(r=>r.textContent.includes('NODE_A')&&r.textContent.includes('NODE_C'));
    if(!ftrRow)throw Error('Missing PJM NODE_A -> NODE_C FTR row in Blotter');
    ftrRow.click();
  })()`);
  await wait("!document.querySelector('#blotter-pane-details').hidden&&document.querySelector('#position-details')?.textContent.includes('Target allocation PV')&&"+idle,20000);

  await check('Docked ISO FTR detail shows Target/Acquisition/Net PV breakdown, human TOU display name, plain labels, and collapsible audit details',
    `(()=>{
      const text=document.querySelector('#position-details').textContent||'';
      const hasBreakdown=text.includes('Target allocation PV')&&text.includes('Acquisition cost PV')&&text.includes('Net present value');
      const hasPlain=text.includes('Nodal congestion curves')&&text.includes('Pro-rata monthly installments')&&text.includes('PJM 5x16 On-Peak');
      const noRawEnums=!text.includes('nodal_congestion_curve_v1')&&!text.includes('pro_rata_monthly_installment_v1')&&!text.includes('on_peak_5x16')&&!text.includes('undefined');
      const hasAudit=[...document.querySelectorAll('#position-details details summary')].some(s=>s.textContent.includes('Audit & technical details'));
      return hasBreakdown&&hasPlain&&noRawEnums&&hasAudit&&document.querySelector('#error').hidden;
    })()`);
  await shot('iso-ftr-blotter-detail');

  // Open the paid ERCOT CRR row and verify recorded payments table renders with backend-formatted amount
  await evaluate(`(()=>{
    const rows=[...document.querySelectorAll('#desk-positions .tabulator-row[data-row-key]')];
    const ercotRow=rows.find(r=>r.textContent.includes('HB_WEST')&&r.textContent.includes('HB_HOUSTON')&&r.textContent.includes('ERCOT'));
    if(!ercotRow)throw Error('Missing ERCOT HB_WEST -> HB_HOUSTON FTR row in Blotter');
    ercotRow.click();
  })()`);
  await wait("document.querySelector('#position-details')?.textContent.includes('ERCOT-INV-202607-01')&&"+idle,20000);
  await check('Paid ERCOT CRR detail renders recorded acquisition payment in shared table',
    "document.querySelector('#position-details').textContent.includes('ERCOT-INV-202607-01')&&document.querySelector('#position-details').textContent.includes('ERCOT 5x16 On-Peak')&&document.querySelector('#error').hidden");

  // 2. New trade -> Power -> ISO FTR/CRR obligation form
  await startNewTrade({click,wait,evaluate});
  await click('#new-trade-ftr');
  await wait("!document.querySelector('#ftr-obligation-page').hidden&&document.querySelector('#ftr-obligation-page').textContent.includes('ISO market')&&"+idle,20000);
  await check('New trade ISO FTR/CRR obligation form renders plain domain choices without raw wire enums',
    `(()=>{
      const root=document.querySelector('#ftr-obligation-page');
      const text=root.textContent||'';
      const hasMarkets=text.includes('PJM Interconnection')&&text.includes('ERCOT');
      const hasLabels=text.includes('Nodal congestion curves')&&text.includes('Upfront auction invoice')&&text.includes('Primary auction');
      const noRaw=!text.includes('nodal_congestion_curve_v1')&&!text.includes('upfront_auction_invoice_v1')&&!text.includes('arr_self_schedule_zero_cost');
      return hasMarkets&&hasLabels&&noRaw&&document.querySelector('#error').hidden;
    })()`);
  await shot('iso-ftr-new-trade');
  await closeNewTrade({click,evaluate,wait});

  // 3. Markets -> ISO LMPs & auctions -> Award intake & Account funding tabs (trader)
  // Keep the live source and context, but return a one-row window of a two-interval series.
  await evaluate(`(()=>{
    const original=window.fetch;
    window.restoreIntervals=()=>{window.fetch=original;};
    window.intervalPages=[];
    window.fetch=async(input,init)=>{
      const url=new URL(String(input),location.href);
      if(url.pathname!=='/api/iso/lmp/prices')return original(input,init);
      const offset=Number(url.searchParams.get('offset'));
      window.intervalPages.push([url.searchParams.get('sourceId'),url.searchParams.get('snapshotId'),offset,url.searchParams.get('fromUtc')]);
      url.searchParams.delete('fromUtc');
      url.searchParams.set('offset','0');
      const response=await original(url.pathname+url.search,init);
      if(!response.ok)return response;
      const page=await response.json();
      const first=page.rows[0];
      if(!first)throw Error('Expected a fixture interval');
      const rows=offset===0?[first]:[{...first,startsAtUtc:'2026-07-06T13:00:00Z',endsAtUtc:'2026-07-06T14:00:00Z',providerRevision:321}];
      if(window.deferIntervals){
        window.deferIntervals=false;
        await new Promise(resolve=>{window.releaseIntervals=resolve;});
      }
      const total=window.longSeries?105120:2;
      return Response.json({...page,offset,limit:1,rows,total,hasMore:offset+1<total});
    };
  })()`);

  await click('#nav-iso-auctions');
  await wait("!document.querySelector('#iso-auctions-page').hidden&&!!document.querySelector('[data-iso-tab=\"awards\"]')&&"+idle,20000);

  await check('an interval series offers the next window with the first range visible',
    "!!document.querySelector('#iso-lmp-next:not(:disabled)')&&document.querySelector('#iso-lmp-previous')?.disabled&&document.querySelector('#iso-auctions-page').innerText.includes('1–1 of 2')",
    "window.intervalPages");
  await click('#iso-lmp-next');
  await wait("document.querySelector('[data-iso-table=lmp-rows]')?.innerText.includes('321')");
  await check('the last interval keeps the source and close, and allows going back',
    "document.querySelector('#iso-lmp-next').disabled&&!document.querySelector('#iso-lmp-previous').disabled&&window.intervalPages[1][2]===1&&window.intervalPages[0].slice(0,2).join()===window.intervalPages[1].slice(0,2).join()");
  await click('#iso-lmp-previous');
  await wait("window.intervalPages.length===3&&document.querySelector('#iso-lmp-previous')?.disabled");
  await check('returning to the first interval discards the later rows',
    "window.intervalPages[2][2]===0&&!document.querySelector('[data-iso-table=lmp-rows]').innerText.includes('321')");
  await evaluate('window.longSeries=true');
  await click('#iso-lmp-next');
  await wait("document.querySelector('#iso-auctions-page').innerText.includes('of 105120')");
  await check('long series offer a date boundary instead of an invalid last offset',
    "document.querySelector('#iso-lmp-last').disabled&&!document.querySelector('#iso-lmp-from').disabled");
  await set('#iso-lmp-from','2026-07-06');
  await click('#iso-lmp-apply');
  await wait("window.intervalPages.length===5&&document.querySelector('#iso-lmp-previous')?.disabled");
  await click('#iso-lmp-next');
  await wait("window.intervalPages.length===6&&!document.querySelector('#iso-lmp-previous')?.disabled");
  await check('the UTC start resets the window and follows subsequent requests',
    "window.intervalPages.slice(-2).every((p,i)=>p[2]===i&&p[3]==='2026-07-06T00:00:00Z')");
  await evaluate('window.deferIntervals=true');
  await click('#iso-lmp-next');
  await wait("!!window.releaseIntervals");
  await click('#nav-futures');await wait(idle);
  await click('#nav-iso-auctions');
  await wait("window.intervalPages.length===8&&document.querySelector('#iso-lmp-previous')?.disabled&&"+idle);
  await evaluate('window.releaseIntervals();new Promise(resolve=>requestAnimationFrame(()=>resolve(true)))');
  await check('a late interval response cannot replace a reopened page',
    "document.querySelector('#iso-auctions-page').innerText.includes('1–1 of 105120')");
  await evaluate('window.restoreIntervals()');
  await click('[data-iso-tab="awards"]');
  await wait("document.querySelector('#iso-auctions-page').textContent.includes('PJM-ACCT-01')&&document.querySelector('#iso-auctions-page').textContent.includes('ERCOT-AWD-001')&&"+idle,20000);
  await check('Award intake tab renders ISO participant accounts, mappings, and staged auction awards in DataGrid',
    `(()=>{
      const text=document.querySelector('#iso-auctions-page').textContent||'';
      const hasData=text.includes('PJM-ACCT-01')&&text.includes('ERCOT-ACCT-01')&&text.includes('ERCOT-AWD-001')&&text.includes('ERCOT-AWD-002')&&text.includes('ERCOT 5x16 On-Peak');
      const noRaw=!text.includes('upfront_auction_invoice_v1')&&!text.includes('mark_to_auction_nodal_v1')&&!text.includes('ftr_participant')&&!text.includes('on_peak_5x16');
      return hasData&&noRaw&&document.querySelector('#error').hidden;
    })()`);
  await shot('iso-ftr-award-intake');

  await click('[data-iso-tab="funding"]');
  await wait("document.querySelector('#iso-auctions-page').textContent.includes('Monthly excess allocation')&&"+idle,20000);
  await check('Account funding tab renders participant-hour netted funding, summaries, and separate excess allocations',
    `(()=>{
      const text=document.querySelector('#iso-auctions-page').textContent||'';
      const hasFunding=text.includes('PJM-ACCT-01')&&text.includes('Monthly excess allocation')&&text.includes('17/20')&&text.includes('Latest');
      const noRaw=!text.includes('monthly_excess_allocation')&&!text.includes('pro_rata_positive_targets_v1')&&!text.includes('backend-computed');
      return hasFunding&&noRaw&&document.querySelector('#error').hidden;
    })()`);
  await shot('iso-ftr-account-funding');

  // 4. Editor (ReadMarketData + ImportObservations + WriteMarketDefinitions, NO ReadTrades) operates Award Intake & Funding Factor tabs cleanly without trade/legal-entity leakage
  await persona('editor');
  await click('#nav-iso-auctions');
  await wait("!document.querySelector('#iso-auctions-page').hidden&&!!document.querySelector('[data-iso-tab=\"awards\"]')&&"+idle,20000);
  await click('[data-iso-tab="awards"]');
  await wait("document.querySelector('#iso-auctions-page').textContent.includes('Stage ISO auction award file')&&"+idle,20000);
  await check('Editor opens Award intake tab cleanly with staging form visible and trade booking/mappings hidden',
    `(()=>{
      const text=document.querySelector('#iso-auctions-page').textContent||'';
      const hasStage=text.includes('Stage ISO auction award file')&&text.includes('PJM-ACCT-01');
      const noTradeControls=!text.includes('Book reviewed staged awards')&&!text.includes('Map ISO account to book');
      return hasStage&&noTradeControls&&document.querySelector('#error').hidden;
    })()`);
  await click('[data-iso-tab="funding"]');
  await wait("document.querySelector('#iso-auctions-page').textContent.includes('Record hourly ISO funding factor')&&"+idle,20000);
  await check('Editor opens Account funding tab cleanly with funding factor form visible and trade determinations hidden',
    `(()=>{
      const text=document.querySelector('#iso-auctions-page').textContent||'';
      const hasFactor=text.includes('Record hourly ISO funding factor');
      const noTradeControls=!text.includes('Determine participant-account operating-hour funding')&&!text.includes('Record separate period excess congestion');
      return hasFactor&&noTradeControls&&document.querySelector('#error').hidden;
    })()`);

  // 5. Viewer (ReadMarketData only) still uses LMPs & Auctions tabs cleanly without error
  await persona('viewer');
  await click('#nav-iso-auctions');
  await wait("!document.querySelector('#iso-auctions-page').hidden&&!!document.querySelector('[data-iso-tab=\"auctions\"]')&&"+idle,20000);
  await click('[data-iso-tab="auctions"]');
  await wait("document.querySelector('#iso-auctions-page').textContent.includes('ERCOT_2026_07_M')&&"+idle,20000);
  await check('ReadMarketData-only viewer reads ISO auctions without triggering trade-permission errors',
    "document.querySelector('#iso-auctions-page').textContent.includes('ERCOT_2026_07_M')&&document.querySelector('#error').hidden");
}
