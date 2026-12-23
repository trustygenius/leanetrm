import {openPositions} from './blotter-query.mjs';
import {runIsoVirtualsFlow} from './iso-virtuals-flow.mjs';

export async function run({command,evaluate,wait,click,set,persona,check,shot,idle,url}){
  await command('Runtime.enable');
  await command('Page.enable');
  await command('Emulation.setDeviceMetricsOverride',{width:1440,height:1050,deviceScaleFactor:1,mobile:false});
  await command('Page.navigate',{url:url+'/'});
  await wait("document.querySelector('#nav-futures')&&"+idle,30000);

  // 1. Trader Blotter: verify VIRTUAL pills, ISO virtual DART P&L summary tile, and docked 25h DST detail panel
  await persona('trader');
  const frame=await evaluate("(async()=>{const w=await(await window.workspaceFetch('/api/workspace')).json();return w.frames.find(f=>f.at.startsWith('2020-12-18')&&w.initialFrameIds.includes(f.id)).id;})()");
  await set('#snapshot',frame);
  await wait(idle,20000);
  await openPositions(click,wait);
  await wait("!!document.querySelector('#desk-positions .tabulator-row[data-row-key]')&&document.querySelector('#futures-page').dataset.pricingState==='complete'&&"+idle,30000);
  await set('#blotter-row-group','');
  await wait(idle,15000);

  await check('Blotter renders ISO virtual, UTC, and ERCOT DAM PTP rows with VIRTUAL pill and ISO virtual DART P&L tile',
    `(()=>{
      const grid=document.querySelector('#desk-positions')?.textContent||'';
      const strip=document.querySelector('#blotter-strip')?.textContent||'';
      return grid.includes('VIRTUAL')&&grid.includes('NODE_A')&&grid.includes('HB_NORTH')
        &&strip.includes('ISO virtual DART P&L')&&document.querySelector('#error').hidden;
    })()`);

  // Open 25h PJM INC strip in docked details panel
  await evaluate(`(()=>{
    const rows=[...document.querySelectorAll('#desk-positions .tabulator-row[data-row-key]')];
    const row=rows.find(r=>r.textContent.includes('VIRTUAL')&&r.textContent.includes('NODE_A')&&r.textContent.includes('2020-11-01')&&r.textContent.includes('Virtual supply (INC)'));
    if(!row)throw Error('Missing PJM 2020-11-01 25h INC VIRTUAL row in Blotter');
    row.click();
  })()`);
  await wait("!document.querySelector('#blotter-pane-details').hidden&&document.querySelector('#position-details')?.textContent.includes('Operating-day hourly matrix (25 hours)')&&"+idle,20000);

  await check('Docked 25h PJM INC detail displays plain practitioner labels, HB 01 (2nd) DST row, and collapsible audit details without raw wire enums',
    `(()=>{
      const text=document.querySelector('#position-details').textContent||'';
      const hasTerms=text.includes('Virtual supply (INC)')&&text.includes('DA–RT energy LMP spread')
        &&text.includes('Hourly integrated RT LMP (or 12×5m mean)')&&text.includes('25 hours')
        &&text.includes('HB 01 (2nd)')&&text.includes('Settled RT actual');
      const noRaw=!text.includes('energy_da_rt_spread_v1')&&!text.includes('hourly_integrated_rt_lmp_v1')
        &&!text.includes('intraday_rt_forward_mark_v1')&&!text.includes('settled_actual')&&!text.includes('undefined');
      const hasAudit=[...document.querySelectorAll('#position-details details summary')].some(s=>s.textContent.includes('Audit & technical details'));
      return hasTerms&&noRaw&&hasAudit&&document.querySelector('#error').hidden;
    })()`);
  await shot('iso-virtual-blotter-detail');

  // 2–3. Virtuals & UTC manual booking with DART determination, then award intake (shared with the feature video)
  await runIsoVirtualsFlow({evaluate,wait,click,set,persona,check,idle},undefined,{shot});

  // 4. Risk Analyst persona (ReadTrades without BookTrade/AmendTrade): write controls hidden in Blotter and Virtuals workbench, plain Side labels in Audit details
  await persona('risk');
  await set('#snapshot',frame);
  await wait(idle,20000);
  await openPositions(click,wait);
  await wait("!!document.querySelector('#desk-positions .tabulator-row[data-row-key]')&&document.querySelector('#futures-page').dataset.pricingState==='complete'&&"+idle,30000);
  await set('#blotter-row-group','');
  await wait(idle,15000);
  await evaluate(`(()=>{
    const rows=[...document.querySelectorAll('#desk-positions .tabulator-row[data-row-key]')];
    const row=rows.find(r=>r.textContent.includes('VIRTUAL')&&r.textContent.includes('NODE_A')&&r.textContent.includes('2020-11-01')&&r.textContent.includes('Virtual supply (INC)'));
    if(!row)throw Error('Missing PJM 2020-11-01 25h INC VIRTUAL row in Risk Analyst Blotter');
    row.click();
  })()`);
  await wait("!document.querySelector('#blotter-pane-details').hidden&&document.querySelector('#position-details')?.textContent.includes('Operating-day hourly matrix (25 hours)')&&"+idle,20000);
  await check('Read-only Risk Analyst Blotter detail hides Record DART determination button and renders plain Side labels inside Audit & technical details',
    `(()=>{
      const details=document.querySelector('#position-details');
      const noDet=!details.querySelector('[data-action="blotter-record-virtual-determination"]');
      const audit=details.querySelector('details');
      if(audit)audit.open=true;
      const text=details.textContent||'';
      const plainSides=text.includes('DA cleared award')&&(text.includes('RT energy floating')||text.includes('RT path floating'));
      const noRawSide=!text.includes('da_award')&&!text.includes('rt_energy')&&!text.includes('rt_path');
      return noDet&&plainSides&&noRawSide&&document.querySelector('#error').hidden;
    })()`);

  await click('#nav-iso-auctions');
  await wait("!document.querySelector('#iso-auctions-page').hidden&&!!document.querySelector('[data-iso-tab=\"virtuals\"]')&&"+idle,20000);
  await click('[data-iso-tab="virtuals"]');
  await wait("document.querySelector('[data-iso-tab=\"virtuals\"]')?.getAttribute('aria-selected')==='true'&&document.querySelector('#iso-auctions-page').textContent.includes('ISO virtual & UTC positions')&&"+idle,20000);
  await check('Risk Analyst sees read-only virtual positions and hourly matrix with booking and determination controls hidden',
    `(()=>{
      const hasPositions=document.querySelector('#iso-auctions-page').textContent.includes('ISO virtual & UTC positions');
      const noBook=!document.querySelector('[data-iso-virtual-book-form]');
      const noDet=!document.querySelector('[data-action="record-virtual-determination"]');
      return hasPositions&&noBook&&noDet&&document.querySelector('#error').hidden;
    })()`);

  // 5. ReadMarketData-only viewer sees no virtual trades or write forms and no uncaught page error
  await persona('viewer');
  await click('#nav-iso-auctions');
  await wait("!document.querySelector('#iso-auctions-page').hidden&&!!document.querySelector('[data-iso-tab=\"virtuals\"]')&&"+idle,20000);
  await click('[data-iso-tab="virtuals"]');
  await wait("document.querySelector('[data-iso-tab=\"virtuals\"]')?.getAttribute('aria-selected')==='true'&&!document.querySelector('[data-iso-virtual-book-form]')&&"+idle,15000);
  await check('ReadMarketData-only viewer cannot view virtual trade rows or booking forms and hits no page error',
    `(()=>{
      const text=document.querySelector('#iso-auctions-page').textContent||'';
      const noPositions=!text.includes('TR-000001');
      const noBook=!document.querySelector('[data-iso-virtual-book-form]');
      const noDet=!document.querySelector('[data-action="record-virtual-determination"]');
      return noPositions&&noBook&&noDet&&document.querySelector('#error').hidden;
    })()`);
}
