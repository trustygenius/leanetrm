import {openPositions} from './blotter-query.mjs';
import {closeNewTrade,startNewTrade} from './new-trade.mjs';

export async function run({command,evaluate,wait,click,set,persona,check,shot,idle,url}){
  await command('Runtime.enable');
  await command('Page.enable');
  await command('Emulation.setDeviceMetricsOverride',{width:1440,height:1050,deviceScaleFactor:1,mobile:false});
  await command('Page.navigate',{url:url+'/'});
  await wait("document.querySelector('#nav-futures')&&"+idle,30000);

  // 1. Trader Blotter: verify booked ISO FTR option & ARR rows, badges, summary strip, and docked detail views
  await persona('trader');
  const frame=await evaluate("(async()=>{const w=await(await window.workspaceFetch('/api/workspace')).json();return w.frames.find(f=>f.at.startsWith('2020-12-18')&&w.initialFrameIds.includes(f.id)).id;})()");
  await set('#snapshot',frame);
  await wait(idle,20000);
  await openPositions(click,wait);
  await wait("!!document.querySelector('#desk-positions .tabulator-row[data-row-key]')&&document.querySelector('#futures-page').dataset.pricingState==='complete'&&"+idle,30000);
  await set('#blotter-row-group','');
  await wait(idle,15000);

  await check('Blotter renders booked ISO FTR/CRR option and ARR rows with FTR OPT / ARR pills and summary strip totals',
    `(()=>{
      const grid=document.querySelector('#desk-positions')?.textContent||'';
      const strip=document.querySelector('#blotter-strip')?.textContent||'';
      return grid.includes('FTR OPT')&&grid.includes('ARR')&&grid.includes('NODE_A')&&grid.includes('GEN_RN_1')
        &&strip.includes('ISO FTR/CRR option PV')&&strip.includes('ISO ARR PV')&&document.querySelector('#error').hidden;
    })()`);

  await check('An option without an auction mark and an ARR without clearing prices show Not valued with their reasons in plain words',
    `(()=>{
      const unvalued=[...document.querySelectorAll('#desk-positions .desk-unvalued')].map(cell=>({row:cell.closest('.tabulator-row').textContent,chip:cell.querySelector('.desk-chip').textContent,text:cell.textContent}));
      const option=unvalued.find(u=>u.row.includes('FTR OPT')&&u.row.includes('HB_HOUSTON')),arr=unvalued.find(u=>u.row.includes('Stage 2'));
      return option?.chip==='Not valued'&&option.text.includes('No cleared auction mark for part of its delivery at this close')
        &&arr?.chip==='Not valued'&&arr.text.includes('Linked auction clearing prices are unavailable at this close')
        &&!unvalued.some(u=>u.row.includes('iso_ftr_mta_missing')||u.row.includes('iso_arr_clearing_missing'));
    })()`);

  // Open PJM Bachelier FTR option row in docked details panel
  await evaluate(`(()=>{
    const rows=[...document.querySelectorAll('#desk-positions .tabulator-row[data-row-key]')];
    const row=rows.find(r=>r.textContent.includes('FTR OPT')&&r.textContent.includes('PJM Interconnection Option')&&r.textContent.includes('NODE_C')&&r.textContent.includes('Long option'));
    if(!row)throw Error('Missing PJM Bachelier long FTR OPT row in Blotter');
    row.click();
  })()`);
  await wait("!document.querySelector('#blotter-pane-details').hidden&&document.querySelector('#position-details')?.textContent.includes('Option settlement policy')&&"+idle,20000);

  await check('Docked PJM Bachelier FTR option detail displays plain domain labels, valuation breakdown, and collapsible audit details',
    `(()=>{
      const text=document.querySelector('#position-details').textContent||'';
      const hasTerms=text.includes('Standard DA spread option')&&text.includes('Bachelier hourly spread option')&&text.includes('Nodal normal volatilities & correlation')&&text.includes('Target allocation PV');
      const noRaw=!text.includes('bachelier_hourly_spread_option_v1')&&!text.includes('standard_da_spread_option_v1')&&!text.includes('nodal_normal_vol_with_correlation_v1')&&!text.includes('undefined');
      const hasAudit=[...document.querySelectorAll('#position-details details summary')].some(s=>s.textContent.includes('Audit & technical details'));
      return hasTerms&&noRaw&&hasAudit&&document.querySelector('#error').hidden;
    })()`);
  await shot('iso-ftr-option-detail');

  // Open ERCOT §7.9.1.2 Resource-Node PTP option row
  await evaluate(`(()=>{
    const rows=[...document.querySelectorAll('#desk-positions .tabulator-row[data-row-key]')];
    const row=rows.find(r=>r.textContent.includes('FTR OPT')&&r.textContent.includes('GEN_RN_1'));
    if(!row)throw Error('Missing ERCOT GEN_RN_1 FTR OPT row in Blotter');
    row.click();
  })()`);
  await wait("document.querySelector('#position-details')?.textContent.includes('ERCOT §7.9.1.2 derating adjustment')&&"+idle,20000);

  await check('Docked ERCOT §7.9.1.2 RN option detail shows Resource-Node SP type and certified derating adjustment without raw wire enums',
    `(()=>{
      const text=document.querySelector('#position-details').textContent||'';
      const ok=text.includes('ERCOT §7.9.1.2 Resource-Node PTP option (derated)')&&text.includes('Resource node')&&text.includes('ERCOT §7.9.1.2 derating adjustment')&&text.includes('-3200');
      const noRaw=!text.includes('ercot_rn_ptp_option_derated_v1')&&!text.includes('mark_to_auction_option_v1');
      return ok&&noRaw&&document.querySelector('#error').hidden;
    })()`);

  // Open PJM Stage 1A ARR row and inspect remaining cash MW + self-schedule conversion lineage
  await evaluate(`(()=>{
    const rows=[...document.querySelectorAll('#desk-positions .tabulator-row[data-row-key]')];
    const row=rows.find(r=>r.textContent.includes('Stage 1A')&&r.textContent.includes('Cash ARR'));
    if(!row)throw Error('Missing PJM Stage 1A Cash ARR row in Blotter');
    row.click();
  })()`);
  await wait("document.querySelector('#position-details')?.textContent.includes('Self-schedule conversions to FTR obligations')&&"+idle,20000);

  await check('Docked ARR detail shows allocated, converted, and remaining cash MW plus linked FTR self-schedule conversion table',
    `(()=>{
      const text=document.querySelector('#position-details').textContent||'';
      return text.includes('ISO Auction Revenue Right (ARR)')&&text.includes('50 MW')&&text.includes('20 MW')&&text.includes('30 MW')
        &&text.includes('Self-schedule conversions to FTR obligations')&&text.includes('TR-')&&document.querySelector('#error').hidden;
    })()`);
  await shot('iso-ftr-arr-detail');

  // 2. New trade -> Power -> ISO FTR/CRR ticket: capability-gated Obligation vs. Option right kind
  await startNewTrade({click,wait,evaluate});
  await click('#new-trade-ftr');
  await wait("!document.querySelector('#ftr-obligation-page').hidden&&!!document.querySelector('#ftr-right-kind')&&"+idle,20000);

  // Switch ISO to NYISO -> Option choice must be disabled and note must explain obligation-only rule
  await set('#ftr-iso-market','nyiso');
  await wait("document.querySelector('#ftr-option-capability-note')?.textContent.includes('NYISO')&&"+idle,10000);
  await check('NYISO disables Option right kind in New Trade ticket with factual capability explanation',
    `(()=>{
      const opt=document.querySelector('#ftr-right-kind option[value="option"]');
      const note=document.querySelector('#ftr-option-capability-note')?.textContent||'';
      return opt?.disabled===true&&document.querySelector('#ftr-right-kind').value==='obligation'&&note.includes('obligation contracts only')&&document.querySelector('#error').hidden;
    })()`);

  // Switch ISO to ERCOT and select Option -> ERCOT Hub/LZ vs §7.9.1.2 RN policy & SP tags visible
  await set('#ftr-iso-market','ercot');
  await wait("document.querySelector('#ftr-right-kind option[value=\"option\"]')?.disabled===false&&"+idle,10000);
  await set('#ftr-right-kind','option');
  await wait("document.querySelector('#ftr-book-submit')?.textContent.includes('option')&&"+idle,10000);
  await check('ERCOT Option ticket renders plain settlement, valuation, and volatility choices without raw wire enums',
    `(()=>{
      const text=document.querySelector('#ftr-obligation-page').textContent||'';
      const hasPlain=text.includes('ERCOT Hub / Load Zone PTP option')&&text.includes('ERCOT §7.9.1.2 Resource-Node PTP option (derated)')
        &&text.includes('Bachelier hourly spread option')&&text.includes('Mark-to-auction (option)')&&text.includes('Resource node');
      const noRaw=!text.includes('ercot_crr_option_hub_lz_v1')&&!text.includes('bachelier_hourly_spread_option_v1')&&!text.includes('nodal_normal_vol_with_correlation_v1');
      return hasPlain&&noRaw&&document.querySelector('#error').hidden;
    })()`);
  await shot('iso-ftr-option-ticket');
  await closeNewTrade({click,evaluate,wait});

  // 3. Markets -> ISO LMPs & auctions -> Bid portfolios, ARRs & conversions, and FTR options & ERCOT §7.9.1.2 tabs
  await click('#nav-iso-auctions');
  await wait("!document.querySelector('#iso-auctions-page').hidden&&!!document.querySelector('[data-iso-tab=\"bids\"]')&&"+idle,20000);

  await click('[data-iso-tab="bids"]');
  await wait("document.querySelector('#iso-auctions-page').textContent.includes('PJM-2026-07-BIDS')&&"+idle,20000);
  await check('Bid portfolios tab renders staged pre-auction portfolios and live merit-order reconciliation with plain status labels',
    `(()=>{
      const text=document.querySelector('#iso-auctions-page').textContent||'';
      const ok=text.includes('PJM-2026-07-BIDS')&&text.includes('BID-HIGH')&&text.includes('Cleared (full)')&&text.includes('Cleared (partial)')&&text.includes('Rejected');
      const noRaw=!text.includes('ClearedFull')&&!text.includes('ClearedPartial')&&!text.includes('per_mw_hour');
      return ok&&noRaw&&document.querySelector('#error').hidden;
    })()`);
  await shot('iso-ftr-bids-tab');

  await click('[data-iso-tab="arrs"]');
  await wait("document.querySelector('#iso-auctions-page').textContent.includes('Stage 1A')&&"+idle,20000);
  await check('ARRs & conversions tab renders allocated ARRs, remaining cash MW, and self-schedule conversion history',
    `(()=>{
      const text=document.querySelector('#iso-auctions-page').textContent||'';
      return text.includes('Stage 1A')&&text.includes('PJM_2026_07_M')&&text.includes('Self-schedule conversions')&&text.includes('Convert remaining cash ARR MW')&&document.querySelector('#error').hidden;
    })()`);
  await shot('iso-ftr-arrs-tab');

  await click('[data-iso-tab="options"]');
  await wait("document.querySelector('#iso-auctions-page').textContent.includes('GEN_RN_1')&&"+idle,20000);
  await check('FTR options & ERCOT §7.9.1.2 tab renders certified billing determinants with SP type and formatted amounts without raw wire enums',
    `(()=>{
      const text=document.querySelector('#iso-auctions-page').textContent||'';
      const ok=text.includes('HB_WEST')&&text.includes('GEN_RN_1')&&text.includes('Resource node')
        &&(text.includes('80 USD')||text.includes('80.00 USD'))&&(text.includes('20 USD')||text.includes('20.00 USD'));
      const noRaw=!text.includes('ercot_rn_ptp_option_derating_v1');
      return ok&&noRaw&&document.querySelector('#error').hidden;
    })()`);
  await shot('iso-ftr-options-tab');

  // 4. Editor persona (ImportObservations, NO ReadTrades) sees ERCOT §7.9.1.2 intake form without trade leakage
  await persona('editor');
  await click('#nav-iso-auctions');
  await wait("!document.querySelector('#iso-auctions-page').hidden&&!!document.querySelector('[data-iso-tab=\"options\"]')&&"+idle,20000);
  await click('[data-iso-tab="options"]');
  await wait("!!document.querySelector('#iso-ercot-determinants-form')&&"+idle,20000);
  await check('Editor without ReadTrades can record ERCOT §7.9.1.2 determinants while trade-read determinants table stays gated',
    "!!document.querySelector('#iso-ercot-determinants-form')&&document.querySelector('#iso-auctions-page').textContent.includes('requires trade-read authority')&&document.querySelector('#error').hidden");

  // 5. Risk -> Margin workbench: evaluate ISO PJM FTR Credit & ISO ERCOT CRR Credit (Clean-Room Internal Estimates)
  await persona('risk');
  await set('#snapshot',frame);
  await wait(idle,20000);
  await click('#nav-margin');
  await wait("!document.querySelector('#margin-page').hidden&&!!document.querySelector('[data-margin=\"methodology\"]')&&"+idle,25000);

  await set('[data-margin="methodology"]','IsoPjmFtrCredit');
  await wait("!!document.querySelector('[data-margin=\"param-iso-adder\"]')&&"+idle,10000);
  await set('[data-margin="param-iso-rule"]','pjm_tariff_2026_r1');
  await set('[data-margin="param-iso-floor"]','0.10');
  await set('[data-margin="param-iso-adder"]','0.25');
  await click('[data-margin="evaluate-submit"]');
  await wait("document.querySelector('[data-margin=\"message\"]').textContent.startsWith('Multiple visible day-ahead')&&"+idle,25000);
  await check('Risk -> Margin refuses ISO PJM FTR Credit over a node with two day-ahead sources, says why and shows no requirement',
    "document.querySelector('[data-margin=\"message\"]').textContent==='Multiple visible day-ahead hourly LMP sources match this pricing node.'&&!document.querySelector('[data-margin-kpi=\"portfolio-im\"]')");

  // Book A holds no position on that node
  const bookA=await evaluate("Array.from(document.querySelector('[data-margin=\"scope\"]').options).find(o=>o.value.startsWith('book:')&&o.textContent.startsWith('Book A ·'))?.value||''");
  if(!bookA)throw Error('Expected Book A margin scope');
  await set('[data-margin="scope"]',bookA);
  await click('[data-margin="evaluate-submit"]');
  await wait("document.querySelector('[data-margin=\"audit\"]')?.textContent.includes('pjm_ftr_credit_v1')&&!!document.querySelector('[data-margin-kpi=\"portfolio-im\"] strong')&&"+idle,25000);
  await check('Risk -> Margin evaluates ISO PJM FTR Credit as Internal Estimate with plain component labels and SHA-256 audit details',
    "(()=>{const t=document.querySelector('#margin-page').textContent||'';return document.querySelector('[data-margin-kpi=\"portfolio-im\"] strong').textContent.includes('USD')&&t.includes('PJM path exposure')&&!t.includes('pjm_path_exposure')&&!t.includes('SPAN Down vs Up')&&document.querySelector('[data-margin=\"audit\"]').textContent.includes('pjm_ftr_credit_v1')&&document.querySelector('[data-margin=\"audit\"]').textContent.includes('Official clearing call: No')&&document.querySelector('#error').hidden;})()");
  await shot('iso-ftr-margin-pjm');

  await set('[data-margin="scope"]','all');
  await set('[data-margin="methodology"]','IsoErcotCrrCredit');
  await wait("!!document.querySelector('[data-margin=\"param-iso-fwd-mult\"]')&&"+idle,10000);
  await set('[data-margin="param-iso-rule"]','ercot_proto_2026_r1');
  await set('[data-margin="param-iso-fwd-mult"]','1.10');
  await set('[data-margin="param-iso-neg-mult"]','1.25');
  await set('[data-margin="param-iso-floor"]','0.15');
  await click('[data-margin="evaluate-submit"]');
  await wait("document.querySelector('[data-margin=\"audit\"]')?.textContent.includes('ercot_crr_credit_v1')&&!!document.querySelector('[data-margin-kpi=\"portfolio-im\"] strong')&&"+idle,25000);
  await check('Risk -> Margin evaluates ISO ERCOT CRR Credit as Internal Estimate with plain component labels and SHA-256 audit details',
    "(()=>{const t=document.querySelector('#margin-page').textContent||'';return document.querySelector('[data-margin-kpi=\"portfolio-im\"] strong').textContent.includes('USD')&&t.includes('ERCOT forward auction exposure')&&!t.includes('ercot_auction_exposure')&&!t.includes('SPAN Down vs Up')&&document.querySelector('[data-margin=\"audit\"]').textContent.includes('ercot_crr_credit_v1')&&document.querySelector('[data-margin=\"audit\"]').textContent.includes('Official clearing call: No')&&document.querySelector('#error').hidden;})()");
  await shot('iso-ftr-margin-ercot');
}
