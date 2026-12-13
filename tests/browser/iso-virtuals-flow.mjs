// ISO virtuals: manual virtual booking with DART determination, then cleared award intake booked atomically.
// Shared by the ISO virtuals browser acceptance suite and the feature video recording.
const frameOf="(async()=>{const w=await(await window.workspaceFetch('/api/workspace')).json();return w.frames.find(f=>f.at.startsWith('2020-12-18')&&w.initialFrameIds.includes(f.id)).id;})()";

export async function openIsoVirtuals({command,evaluate,wait,set,persona,idle,url}){
  await command('Runtime.enable');await command('Page.enable');await command('Page.navigate',{url:url+'/'});
  await wait("document.querySelector('#nav-iso-auctions')&&"+idle,30000);
  await persona('trader');
  await set('#snapshot',await evaluate(frameOf));
  await wait(idle,20000);
}

export async function runIsoVirtualsFlow({evaluate,wait,click,set,persona,check,idle},step=async()=>{},{shot}={}){
  const frame=await evaluate(frameOf);
  // 2. Markets -> ISO LMPs & auctions -> Virtuals & UTC tab
  await click('#nav-iso-auctions');
  await wait("!document.querySelector('#iso-auctions-page').hidden&&!!document.querySelector('[data-iso-tab=\"virtuals\"]')&&"+idle,20000);
  await click('[data-iso-tab="virtuals"]');
  await wait("document.querySelector('#iso-auctions-page').textContent.includes('ISO virtual & UTC positions')&&!!document.querySelector('#iso-virtual-load-hours')&&"+idle,20000);

  await check('Virtuals & UTC tab renders booked positions, detail panel, and hourly matrix with zero raw wire enums',
    `(()=>{
      const text=document.querySelector('#iso-auctions-page').textContent||'';
      const hasPlain=text.includes('ISO virtual & UTC positions')&&text.includes('Operating-day hourly matrix')
        &&text.includes('Virtual supply (INC)')&&text.includes('Up-to-Congestion (UTC)')&&text.includes('DAM PTP Obligation');
      const noRaw=!text.includes('pjm_utc_congestion_only_v1')&&!text.includes('pjm_utc_congestion_plus_loss_v1')
        &&!text.includes('ercot_dam_ptp_spp_v1')&&!text.includes('hourly_mean_15m_spp_v1')&&!text.includes('undefined');
      return hasPlain&&noRaw&&document.querySelector('#error').hidden;
    })()`);
  await step('Markets → ISO LMPs & auctions → Virtuals & UTC lists booked virtual positions. All data shown is synthetic.','#iso-auctions-page');

  // Verify backend operating-day DST compiler directly in the UI: PJM spring-forward = 23h, MISO fixed-EST = 24h, PJM fall-back = 25h
  await set('#iso-virtual-book-market','pjm');
  await set('#iso-virtual-book-op-date','2020-03-08');
  await click('#iso-virtual-load-hours');
  await wait("document.querySelector('#iso-auctions-page').textContent.includes('Loaded 23 native operating hours')&&"+idle,15000);

  await set('#iso-virtual-book-market','miso');
  await set('#iso-virtual-book-op-date','2020-03-08');
  await click('#iso-virtual-load-hours');
  await wait("document.querySelector('#iso-auctions-page').textContent.includes('Loaded 24 native operating hours')&&"+idle,15000);
  await step('Operating hours come from each market clock: 23 on the PJM spring-forward day, 24 for fixed-offset MISO.','#iso-virtual-load-hours');

  // Book a 25h PJM fall-back INC live through the manual form and record its immutable DART determination
  await set('#iso-virtual-book-market','pjm');
  await set('#iso-virtual-book-op-date','2020-11-01');
  await click('#iso-virtual-load-hours');
  await wait("document.querySelector('#iso-auctions-page').textContent.includes('Loaded 25 native operating hours')&&"+idle,15000);
  await wait("[...document.querySelector('#iso-virtual-book-source').options].some(o=>o.textContent.includes('NODE_A'))",15000);
  await evaluate(`(()=>{
    const source=document.querySelector('#iso-virtual-book-source');
    source.value=[...source.options].find(o=>o.textContent.includes('NODE_A')).value;
    source.dispatchEvent(new Event('change',{bubbles:true}));
  })()`);
  await set('#iso-virtual-book-rtNodeCurve','none');
  await set('#iso-virtual-book-trade-date','2020-10-31');
  await set('#iso-virtual-book-payment-at','2020-11-08T13:00');
  await set('#iso-virtual-book-mw','1');
  await set('#iso-virtual-book-da-price','41.00');
  await click('#iso-virtual-book-submit');
  await wait("document.querySelector('#iso-auctions-page').textContent.includes('25 operating hours')&&document.querySelector('#iso-auctions-page').textContent.includes('Booked TR-')&&"+idle,20000);
  await step('A trader books a 1 MW PJM virtual supply strip for the 25-hour fall-back day.','#iso-auctions-page');

  await click('[data-action="record-virtual-determination"]');
  await wait("document.querySelector('#iso-auctions-page').textContent.includes('DART settlement determination receipt')&&"+idle,20000);
  await step('Recording the DART settlement determination returns its immutable receipt.','#iso-auctions-page');
  await shot?.('iso-virtual-workbench');

  // 3. Virtual award intake tab: stage a JSON 25h DEC strip as editor, then book atomically as trader
  const fallbackHours=await evaluate("(async()=>{const r=await window.workspaceFetch('/api/iso/virtuals/operating-hours?iso=pjm&operatingDate=2020-11-01');return (await r.json()).hours;})()");
  const jsonBatch=JSON.stringify(fallbackHours.map((h,i)=>({
    external_award_id:'UI-JSON-DEC-'+String(i).padStart(2,'0'),
    external_account_id:'PJM-VIRT-01',
    operating_date:'2020-11-01',
    virtual_kind:'virtual_demand',
    source_node_code:'NODE_A',
    sink_node_code:null,
    hour_start_utc:h.hourStartUtc,
    hour_end_utc:h.hourEndUtc,
    hour_beginning:h.hourBeginning,
    dst_occurrence:h.dstOccurrence,
    cleared_mw:'1',
    cleared_da_price:'34.00',
    settlement_policy:'energy_da_rt_spread_v1',
    rt_source_policy:'hourly_integrated_rt_lmp_v1',
    valuation_policy:'intraday_rt_forward_mark_v1',
    currency_code:'usd',
  })));

  await persona('editor');
  await click('#nav-iso-auctions');
  await wait("!document.querySelector('#iso-auctions-page').hidden&&!!document.querySelector('[data-iso-tab=\"virtual-intake\"]')&&"+idle,20000);
  await click('[data-iso-tab="virtual-intake"]');
  await wait("document.querySelector('[data-iso-tab=\"virtual-intake\"]')?.getAttribute('aria-selected')==='true'&&!!document.querySelector('#iso-virtual-import-submit')&&"+idle,20000);
  await set('#iso-virtual-import-market','pjm');
  await set('#iso-virtual-import-format','json');
  await set('#iso-virtual-import-provenance','SyntheticFixture');
  await set('#iso-virtual-import-content',jsonBatch);
  await click('#iso-virtual-import-submit');
  await wait("document.querySelector('#iso-auctions-page').textContent.includes('Staged 25 award rows across 1 strips')&&"+idle,20000);
  await step('An editor stages a cleared 25-hour virtual demand award file.','#iso-auctions-page');

  await persona('trader');
  await set('#snapshot',frame);
  await wait(idle,20000);
  await click('#nav-iso-auctions');
  await wait("!document.querySelector('#iso-auctions-page').hidden&&!!document.querySelector('[data-iso-tab=\"virtual-intake\"]')&&"+idle,20000);
  await click('[data-iso-tab="virtual-intake"]');
  await wait("document.querySelector('[data-iso-tab=\"virtual-intake\"]')?.getAttribute('aria-selected')==='true'&&!!document.querySelector('#iso-virtual-intake-book-btn')&&!!document.querySelector('[data-strip-key]')&&"+idle,20000);
  await evaluate(`(()=>{
    const cb=document.querySelector('[data-strip-key]');
    if(!cb)throw Error('Missing staged virtual strip checkbox');
    if(!cb.checked)cb.click();
  })()`);
  await set('#iso-virtual-intake-trade-date','2020-10-31');
  await set('#iso-virtual-intake-payment-at','2020-11-08T13:00');
  await evaluate(`(()=>{
    const selected=document.querySelector('[data-strip-key]:checked');
    const pricing=[...document.querySelectorAll('[data-virtual-strip-curves]')].find(p=>p.dataset.virtualStripCurves===selected.dataset.stripKey);
    for(const input of pricing.querySelectorAll('select:not(:disabled)')){
      input.value='none';input.dispatchEvent(new Event('change',{bubbles:true}));
    }
  })()`);
  await click('#iso-virtual-intake-book-btn');
  await wait("document.querySelector('#iso-auctions-page').textContent.includes('Booked 1 staged virtual strip atomically')&&"+idle,20000);
  await step('The trader books the staged strip atomically.','#iso-auctions-page');
  await shot?.('iso-virtual-intake');
}
