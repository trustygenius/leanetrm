import assert from 'node:assert/strict';
import {writeFile} from 'node:fs/promises';
import {withOwnedBrowser} from './owned-browser.mjs';
import {checkParcelFulfillment} from './crude-parcel-fulfillment.mjs';

const q = JSON.stringify;

async function run(a) {
  const {command, evaluate, wait, click, set, submit, persona, check, shot, idle, fitsWidth, url, fixture: f} = a;
  await command('Page.enable');
  await command('Runtime.enable');
  await command('Emulation.setDeviceMetricsOverride', {width: 1440, height: 1100, deviceScaleFactor: 1, mobile: false});
  await command('Page.navigate', {url});
  await wait(idle, 60000);
  await persona('trader');

  await evaluate(`window.parcelCalls=[];{
    const send=window.fetch.bind(window);
    window.fetch=async(input,init)=>{
      const path=new URL(typeof input==='string'?input:input.url,location.href).pathname;
      const response=await send(input,init);
      if(path.startsWith('/api/')){
        const call={path,body:init?.body?JSON.parse(init.body):null,status:response.status};
        if(response.headers.get('content-type')?.includes('json'))call.result=await response.clone().json();
        parcelCalls.push(call);
        if(response.ok&&path==='/api/crude/parcels/directory')window.lastParcelDir=call.result;
        if(response.ok&&path==='/api/crude/parcels/read')window.lastParcelRead=call.result;
      }
      if(response.ok&&path==='/api/crude/parcels/record'&&window.parcelLoseReply){
        window.parcelLoseReply=false;
        throw new TypeError('Synthetic committed crude parcel reply lost');
      }
      return response;
    };
    window.parcelApi=async(path,body)=>{
      const bootstrap=await (await window.workspaceFetch('/api/bootstrap',undefined,send)).json();
      const response=await window.workspaceFetch('/api/'+path,body===undefined?{}:{
        method:'POST',
        headers:{'Content-Type':'application/json','X-Preview-CSRF':bootstrap.csrfToken},
        body:JSON.stringify(body),
      });
      return {status:response.status,value:await response.json()};
    };
  }`);

  async function api(path, body, expected = 200) {
    const result = await evaluate(`parcelApi(${q(path)},${body === undefined ? 'undefined' : q(body)})`);
    assert.ok((Array.isArray(expected) ? expected : [expected]).includes(result.status),
      `${path}: ${result.status}: ${JSON.stringify(result.value).slice(0, 1500)}`);
    return result.value;
  }

  const id = () => crypto.randomUUID();
  const workspace = await api('workspace');
  const frameAt = at => {
    const matches = workspace.frames.filter(fr => workspace.initialFrameIds.includes(fr.id) && Date.parse(fr.at) === Date.parse(at));
    assert.equal(matches.length, 1, 'Expected one synthetic frame at ' + at);
    return matches[0].id;
  };
  const bookFrameId = frameAt('2020-12-18T16:00:00Z');
  const opFrameId = frameAt('2021-01-15T08:00:00Z');
  const crudeBookCtx = {snapshotId: bookFrameId, convention: 'physical_crude_fixed_volume_v1', knowledgeMode: 'current'};
  const crudeCtx = {snapshotId: opFrameId, convention: 'physical_crude_fixed_volume_v1', knowledgeMode: 'current'};
  const business = {effectiveOn: f.day, knowledgeMode: 'current', retained: null, convention: 'facility_business_date_end_utc_v1'};

  // 1. Capture historical baseline BEFORE any parcels exist
  const baselineDir = await api('crude/parcels/directory', {context: business});
  assert.equal(baselineDir.profile, 'crude_parcel_movement_v1');
  assert.equal(baselineDir.totalCount, 0);
  const historicalContext = {...business, knowledgeMode: 'retained', retained: baselineDir.context};

  // 2. Book synthetic fixed-price crude purchase (10000 bbl) and two sales (4000 bbl, 5000 bbl) via native /api/crude/book
  const crudeCatalog = await api('crude/catalog', crudeBookCtx);
  const assignment = crudeCatalog.assignments[0];
  const profile = crudeCatalog.profiles[0];
  assert.ok(assignment && profile, 'Expected crude catalog assignment and profile');
  async function bookCrude(direction, quantity, bookId=f.bookId) {
    return api('crude/book', {
      ...crudeBookCtx,
      ...f.parties,
      operationId: id(),
      bookId,
      definitionRevisionId: assignment.definitionRevisionId,
      assignmentCode: assignment.code,
      profile: profile.code,
      quantityBasis: profile.quantityBasis,
      tolerance: profile.tolerance,
      discounting: profile.discounting,
      direction: direction === 1 ? 'receive' : 'deliver',
      quantity,
      deliveryFrom: '2021-01-01T00:00:00Z',
      deliveryTo: '2021-02-01T00:00:00Z',
      paymentAt: '2021-02-01T00:00:00Z',
      fixedPrice: '75',
      considerationDirection: direction === 1 ? 'pay' : 'receive',
      handlingFee: null,
      handlingFeeDirection: null,
      handlingFeePaymentAt: null,
      deliveryCalendarPolicy: f.physicalCalendar,
      considerationCalendarPolicy: f.cashCalendar,
      feeCalendarPolicy: null,
    });
  }
  const purchaseTrade = await bookCrude(1, '10000');
  const saleTrade1 = await bookCrude(-1, '4000');
  const saleTrade2 = await bookCrude(-1, '5000');
  console.log('PASS booked native synthetic crude purchase (10,000 bbl) and two sales (4,000 + 5,000 bbl)');

  // 3. Navigate UI to Scheduling -> Crude -> Parcels & movements tab
  await click('#profile-open');
  await set('#zone', 'UTC');
  await click('#profile-save', 60000);
  await click('#nav-facilities-crude', 60000);
  await wait(idle, 60000);
  await set('#date-context-on', f.day);
  await wait(idle, 60000);
  await wait("!document.querySelector('#use-business-date-current').disabled", 60000);
  await click('#use-business-date-current', 60000);
  await check('Crude view keeps Receipts & dispatches default and offers Parcels & movements tab',
    "!!document.querySelector('[data-facilities-view=\"crude-delivery\"]')&&!!document.querySelector('[data-facilities-view=\"crude-parcels\"]')");
  await click('[data-facilities-view="crude-parcels"]', 60000);
  await wait(`!!window.lastParcelDir&&${idle}`, 60000);

  // 4. Create a marine vessel parcel via UI Preview -> Record (explicit inputs, zero silent defaults per H5)
  await click('[data-crude-parcels="new"]', 60000);
  await wait("!!document.querySelector('[data-crude-parcel-field=\"parcelKey\"]')", 30000);
  await check('Create form leaves selects blank with zero silent defaults (H5)',
    "document.querySelector('[data-crude-parcel-field=\"transportMode\"]').value===''&&document.querySelector('[data-crude-parcel-field=\"legalEntity\"]').value===''&&document.querySelector('[data-crude-parcel-field=\"stage\"]').value===''");
  await set('[data-crude-parcel-field="effectiveAt"]', `${f.day}T07:00:00`);
  await set('[data-crude-parcel-field="parcelKey"]', 'CARGO-2021-001');
  await set('[data-crude-parcel-field="transportMode"]', 'marine_vessel');
  const targetPointMatch = `${assignment.gradeCode}|${assignment.facilityCode}|${assignment.custodyPointCode}`;
  await evaluate(`(()=>{
    const ent = document.querySelector('[data-crude-parcel-field="legalEntity"]');
    const entOpt = [...ent.options].find(o => o.value.startsWith(${q(f.parties.legalEntityId + '|')}));
    ent.value = entOpt ? entOpt.value : ent.options[1].value;
    ent.dispatchEvent(new Event('change', {bubbles: true}));
    for (const field of ['origin', 'destination']) {
      const sel = document.querySelector('[data-crude-parcel-field="' + field + '"]');
      const match = [...sel.options].find(o => o.value.endsWith(${q(targetPointMatch)}));
      sel.value = match ? match.value : sel.options[1].value;
      sel.dispatchEvent(new Event('change', {bubbles: true}));
    }
  })()`);
  await set('[data-crude-parcel-field="stage"]', 'planned');
  await set('[data-crude-parcel-field="liftingFrom"]', `${f.day}T00:00:00`);
  await set('[data-crude-parcel-field="liftingTo"]', `${f.day}T23:00:00`);
  await set('[data-crude-parcel-field="quantity"]', '10000');
  await set('[data-crude-parcel-field="carrierReference"]', 'MT-SYNTH-01');
  await set('[data-crude-parcel-field="tolerance"]', '0.25');
  await set('[data-crude-parcel-field="evidence"]', 'Synthetic marine lifting schedule');
  await submit('[data-crude-parcels="editor"]', 60000);
  await wait(`!!document.querySelector('[data-crude-parcels="record"]')&&${idle}`, 60000);
  await click('[data-crude-parcels="record"]', 60000);
  await wait(`window.lastParcelRead?.parcel?.parcelKey==='CARGO-2021-001'&&${idle}`, 60000);
  const parcelId = await evaluate('window.lastParcelRead.parcel.id');
  const ownerId = await evaluate('window.lastParcelRead.ownerId');
  const afterCreateRead = await api('crude/parcels/read', {context: business, parcelId});
  const midCutoffContext = {
    effectiveOn: f.day,
    knowledgeMode: 'retained',
    retained: afterCreateRead.context,
    convention: 'facility_business_date_end_utc_v1',
  };
  console.log('PASS UI created marine parcel CARGO-2021-001 through preview -> record');

  // 5. Record load_shore custody measurement via UI API MPMS 11.1 form with live backend VCF preview + lost-reply recovery!
  await click('[data-crude-parcel-op="measure"]', 60000);
  await wait("!!document.querySelector('[data-crude-parcel-field=\"ticketKey\"]')", 30000);
  await check('Measurement form leaves numeric/policy fields blank with zero silent defaults (H5)',
    "document.querySelector('[data-crude-parcel-field=\"psig\"]').value===''&&document.querySelector('[data-crude-parcel-field=\"vcfDp\"]').value===''&&document.querySelector('[data-crude-parcel-field=\"volDp\"]').value===''");
  await set('[data-crude-parcel-field="effectiveAt"]', `${f.day}T07:05:00`);
  await set('[data-crude-parcel-field="role"]', 'load_shore');
  await set('[data-crude-parcel-field="ticketKey"]', 'BL-001');
  await set('[data-crude-parcel-field="observedAt"]', `${f.day}T07:00:00`);
  await set('[data-crude-parcel-field="method"]', 'api_mpms_11_1_2004_ad2_v1');
  await set('[data-crude-parcel-field="commodityGroup"]', 'crude_oil');
  await set('[data-crude-parcel-field="gov"]', '10000');
  await set('[data-crude-parcel-field="temp"]', '85');
  await set('[data-crude-parcel-field="scale"]', 'fahrenheit');
  await set('[data-crude-parcel-field="psig"]', '100');
  await set('[data-crude-parcel-field="densityBasis"]', 'api_60f');
  await set('[data-crude-parcel-field="densityInput"]', '35');
  await set('[data-crude-parcel-field="bsw"]', '0.25');
  await set('[data-crude-parcel-field="meterFactor"]', '1.0012');
  await set('[data-crude-parcel-field="vcfDp"]', '5');
  await set('[data-crude-parcel-field="volDp"]', '2');
  await set('[data-crude-parcel-field="evidence"]', 'LACT prover ticket BL-001');
  await submit('[data-crude-parcels="editor"]', 60000);
  await wait(`!!document.querySelector('[data-crude-parcels="record"]')&&${idle}`, 60000);
  await check('UI API MPMS 11.1 preview renders exact backend VCF 0.98866, GSV 9898.46, NSV 9873.71',
    "(()=>{const t=document.querySelector('[data-crude-parcels=\"preview\"]').textContent;return t.includes('0.98866')&&t.includes('9898.46')&&t.includes('9873.71');})()");

  // Simulate dropped network reply on record, verify recovery status check confirms single commit without duplication
  await evaluate('window.parcelLoseReply=true');
  await click('[data-crude-parcels="record"]', 60000);
  await wait("!document.querySelector('[data-crude-parcels=\"pending\"]').hidden", 30000);
  await click('[data-crude-parcels="status"]', 60000);
  await wait(`document.querySelector('[data-crude-parcels="pending"]').hidden&&window.lastParcelRead?.measurements?.length===1&&${idle}`, 60000);
  const loadShoreId = await evaluate('window.lastParcelRead.measurements[0].id');
  console.log('PASS UI API MPMS 11.1 live preview (0.98866 / 9873.71) + lost-reply status recovery');

  // 6. Record load_vessel, discharge_vessel, discharge_shore tickets and verify discrepancies + governing staleness
  async function writeParcel(command, effectiveAt = `${f.day}T07:10:00Z`, opId = id(), expected = 200) {
    return api('crude/parcels/record', {context: business, ownerId, operationId: opId, effectiveAt, command}, expected);
  }
  const readNow = () => api('crude/parcels/read', {context: business, parcelId});

  let cur = await readNow();
  // Verify relative_density_60f (SG 60/60°F) API MPMS 11.1 passes full API + PG19 preview cleanly
  const sgPreview = await api('crude/parcels/preview', {
    context: business, ownerId, operationId: id(), effectiveAt: `${f.day}T07:08:00Z`,
    command: {
      kind: 'measure', parcelId, expectedStateVersion: cur.stateVersion,
      role: 'in_tank_gauge', ticketKey: 'SG-PREVIEW-01', expectedPreviousMeasurementId: null,
      observedAt: `${f.day}T07:08:00Z`, method: 'api_mpms_11_1_2004_ad2_v1',
      commodityGroup: 'crude_oil', grossObservedVolume: '10000', observedTemperature: '85',
      temperatureScale: 'fahrenheit', gaugePressurePsi: '0', densityBasis: 'relative_density_60f',
      densityInput: '0.8498', glassHydrometerCorrection: false, bswPercent: '0', meterFactor: '1',
      vcfDecimalPlaces: 5, volumeDecimalPlaces: 2, obqRobVolume: null,
      evidence: 'SG 60/60F API MPMS 11.1 preview check',
    },
  });
  assert.ok(sgPreview.computedMeasurement && Number(sgPreview.computedMeasurement.vcf) > 0.98 && Number(sgPreview.computedMeasurement.vcf) < 0.99,
    `Expected SG 60/60F VCF near 0.988, got ${JSON.stringify(sgPreview.computedMeasurement)}`);

  // M3: Measurement with observedAt > effectiveAt must be refused (422)
  await writeParcel({
    kind: 'measure', parcelId, expectedStateVersion: cur.stateVersion,
    role: 'load_vessel', ticketKey: 'FUT-OBS', expectedPreviousMeasurementId: null,
    observedAt: `${f.day}T09:00:00Z`, method: 'direct_certified_nsv_v1',
    netStandardVolume: '9890', grossStandardVolume: null, bswPercent: null, obqRobVolume: null,
    evidence: 'Observed after effective time',
  }, `${f.day}T07:10:00Z`, id(), 422);

  // Advance stage planned -> actualized
  await writeParcel({
    kind: 'stage', parcelId, expectedStateVersion: cur.stateVersion, expectedStageRevision: 1,
    stage: 'actualized', liftingFrom: `${f.day}T00:00:00Z`, liftingTo: `${f.day}T23:00:00Z`,
    quantity: '10000', carrierReference: 'MT-SYNTH-01', discrepancyTolerancePercent: '0.25', evidence: 'Discharged at berth',
  }, `${f.day}T07:10:00Z`);
  // Backward stage regression actualized -> planned refused
  cur = await readNow();
  await writeParcel({
    kind: 'stage', parcelId, expectedStateVersion: cur.stateVersion, expectedStageRevision: 2,
    stage: 'planned', liftingFrom: `${f.day}T00:00:00Z`, liftingTo: `${f.day}T23:00:00Z`,
    quantity: '10000', carrierReference: 'MT-SYNTH-01', discrepancyTolerancePercent: '0.25', evidence: 'Invalid regression',
  }, `${f.day}T07:11:00Z`, id(), 422);

  // Record load_vessel (9890), discharge_vessel (9870), discharge_shore (9840 -> -0.3414% breaches 0.25% tolerance)
  for (const [role, ticket, nsv, obq, eff] of [
    ['load_vessel', 'VES-LD-01', '9890', '15', `${f.day}T07:15:00Z`],
    ['discharge_vessel', 'VES-DS-01', '9870', '10', `${f.day}T07:20:00Z`],
    ['discharge_shore', 'OUT-001', '9840', null, `${f.day}T07:25:00Z`],
  ]) {
    cur = await readNow();
    await writeParcel({
      kind: 'measure', parcelId, expectedStateVersion: cur.stateVersion,
      role, ticketKey: ticket, expectedPreviousMeasurementId: null, observedAt: eff,
      method: 'direct_certified_nsv_v1', netStandardVolume: nsv, grossStandardVolume: null,
      bswPercent: null, obqRobVolume: obq, evidence: `Certified ${role} ticket`,
    }, eff);
  }
  cur = await readNow();
  const dischShore1Id = cur.measurements.find(m => m.role === 'discharge_shore' && m.revision === 1).id;
  assert.equal(cur.measurements.find(m => m.id === dischShore1Id).grossStandardVolume, null, 'H5 direct NSV-only ticket keeps GSV null');
  const transitDisc = cur.discrepancies.find(d => d.code === 'load_to_discharge_shore');
  assert.equal(transitDisc.deltaVolume, '-33.71');
  assert.equal(transitDisc.state, 'breached', 'Expected -0.3414% transit loss to breach 0.25% tolerance');

  // Pin independent FOB supply (load_shore = 9873.71) & DES disposition (discharge_shore = 9840)
  await writeParcel({
    kind: 'governing', parcelId, expectedStateVersion: cur.stateVersion, expectedGoverningRevision: 1,
    supplyBasisKind: 'measurement_ticket', supplyMeasurementId: loadShoreId,
    dispositionBasisKind: 'measurement_ticket', dispositionMeasurementId: dischShore1Id,
    evidence: 'Pin FOB load shore and DES discharge outturn',
  }, `${f.day}T07:30:00Z`);

  // Supersede discharge_shore rev 1 -> rev 2 (9850); verify stale governing warning without silent switch!
  cur = await readNow();
  const rev2Res = await writeParcel({
    kind: 'measure', parcelId, expectedStateVersion: cur.stateVersion,
    role: 'discharge_shore', ticketKey: 'OUT-001', expectedPreviousMeasurementId: dischShore1Id,
    observedAt: `${f.day}T07:25:00Z`, method: 'direct_certified_nsv_v1',
    netStandardVolume: '9850', grossStandardVolume: null, bswPercent: null, obqRobVolume: null,
    evidence: 'Revised outturn certificate',
  }, `${f.day}T07:35:00Z`);
  const dischShore2Id = rev2Res.outcome.measurementId;
  cur = await readNow();
  assert.equal(cur.balances.dispositionGoverningStale, true, 'Superseded governing ticket must flag stale');
  assert.equal(cur.balances.dispositionGoverningQuantity, '9840', 'Governing quantity must stay pinned until explicitly updated');

  // Update governing selection to discharge_shore rev 2 (9850)
  await writeParcel({
    kind: 'governing', parcelId, expectedStateVersion: cur.stateVersion, expectedGoverningRevision: 2,
    supplyBasisKind: 'measurement_ticket', supplyMeasurementId: loadShoreId,
    dispositionBasisKind: 'measurement_ticket', dispositionMeasurementId: dischShore2Id,
    evidence: 'Explicitly adopt revised outturn rev 2',
  }, `${f.day}T07:40:00Z`);
  cur = await readNow();
  assert.equal(cur.balances.dispositionGoverningStale, false);
  assert.equal(cur.balances.dispositionGoverningQuantity, '9850');

  // D238: a repeated historical fact returns its original identity and never restores the old value.
  const replayAt = `${f.day}T07:41:00Z`;
  cur = await readNow();
  const originalTicket = {kind:'measure',parcelId,expectedStateVersion:cur.stateVersion,
    role:'in_tank_gauge',ticketKey:'REPLAY-001',expectedPreviousMeasurementId:null,
    observedAt:replayAt,method:'direct_certified_nsv_v1',netStandardVolume:'100',
    grossStandardVolume:null,bswPercent:null,obqRobVolume:null,evidence:'Synthetic original gauge'};
  const originalTicketResult = await writeParcel(originalTicket,replayAt);
  cur = await readNow();
  const correctedTicket = await writeParcel({...originalTicket,expectedStateVersion:cur.stateVersion,
    expectedPreviousMeasurementId:originalTicketResult.outcome.measurementId,netStandardVolume:'99'},replayAt);
  cur = await readNow();
  const beforeReplayVersion = cur.stateVersion;
  const replayOperation = id();
  const replayBody = {...originalTicket,expectedStateVersion:cur.stateVersion,
    expectedPreviousMeasurementId:correctedTicket.outcome.measurementId};
  const historicalNoop = await writeParcel(replayBody,replayAt,replayOperation);
  assert.equal(historicalNoop.acknowledgement,true,'Historical duplicate must be a no-op');
  assert.equal(historicalNoop.outcome.measurementId,originalTicketResult.outcome.measurementId);
  assert.deepEqual((await writeParcel(replayBody,replayAt,replayOperation)).outcome,historicalNoop.outcome);
  cur = await readNow();
  assert.equal(cur.stateVersion,beforeReplayVersion,'Historical duplicate adds no physical fact');
  assert.equal(cur.measurements.filter(m=>m.ticketKey==='REPLAY-001').length,2);

  // 7. Split 2000 bbl off CARGO-2021-001 into daughter barge parcel CARGO-2021-001-B (net supply = 7873.71, net disp = 7850)
  const splitRes = await writeParcel({
    kind: 'split', parcelId, expectedStateVersion: cur.stateVersion,
    childParcelKey: 'CARGO-2021-001-B', childTransportMode: 'inland_barge',
    childOriginFacilityCode: cur.parcel.originFacilityCode, childOriginCustodyPointCode: cur.parcel.originCustodyPointCode,
    childDestinationFacilityCode: cur.parcel.destinationFacilityCode, childDestinationCustodyPointCode: cur.parcel.destinationCustodyPointCode,
    childLiftingFrom: `${f.day}T00:00:00Z`, childLiftingTo: `${f.day}T23:00:00Z`,
    quantity: '2000', carrierReference: 'BARGE-09', discrepancyTolerancePercent: null, evidence: 'Carve 2000 bbl barge sub-parcel',
  }, `${f.day}T07:45:00Z`);
  const childParcelId = splitRes.outcome.childParcelId;
  cur = await readNow();
  assert.equal(cur.balances.totalSplitOut, '2000');
  assert.equal(cur.balances.netSupplyCapacity, '7873.71');
  assert.equal(cur.balances.netDispositionCapacity, '7850');

  const childBeforeGrowth = await api('crude/parcels/read',{context:business,parcelId:childParcelId});
  const childInitialStage = childBeforeGrowth.stages[0];
  await writeParcel({kind:'stage',parcelId:childParcelId,expectedStateVersion:childBeforeGrowth.stateVersion,
    expectedStageRevision:childInitialStage.revision,stage:childInitialStage.stage,
    liftingFrom:childInitialStage.liftingFrom,liftingTo:childInitialStage.liftingTo,quantity:'3000',
    carrierReference:childInitialStage.carrierReference,discrepancyTolerancePercent:null,evidence:'Synthetic child enlargement'},
    `${f.day}T07:46:00Z`,id(),422);
  assert.equal((await api('crude/parcels/read',{context:business,parcelId:childParcelId})).balances.netSupplyCapacity,'2000');

  // 8. Many-to-many allocations: supply 7873.71 from purchase; sales 4000 + 3000 + owned inventory 850 = 7850!
  const allocOp = id();
  const allocCmd = {
    kind: 'allocate', parcelId, expectedStateVersion: cur.stateVersion, expectedAllocationPlanId: null,
    lines: [
      {role: 'supply', custodySide: 'origin', tradeId: purchaseTrade.tradeId, tradeRevision: 1, quantity: '7873.71'},
      {role: 'sale', custodySide: 'destination', tradeId: saleTrade1.tradeId, tradeRevision: 1, quantity: '4000'},
      {role: 'sale', custodySide: 'destination', tradeId: saleTrade2.tradeId, tradeRevision: 1, quantity: '3000'},
      {role: 'owned_inventory', custodySide: 'destination', tradeId: null, tradeRevision: null, quantity: '850'},
    ],
    evidence: 'Allocate parent net volume across purchase, two sales and owned stock',
  };
  const allocFirst = await writeParcel(allocCmd, `${f.day}T07:50:00Z`, allocOp);
  assert.equal(allocFirst.acknowledgement, false);
  // Idempotent exact retry (same operationId) -> acknowledgement=true, changed=false
  const allocRetry = await writeParcel(allocCmd, `${f.day}T07:50:00Z`, allocOp);
  assert.equal(allocRetry.acknowledgement, true);
  // Conflicting payload on same operationId -> 409
  await writeParcel({...allocCmd, evidence: 'Tampered evidence'}, `${f.day}T07:50:00Z`, allocOp, 409);
  // Semantic no-op (new operationId, identical canonical fact matching ACTIVE head) -> acknowledgement=true
  const allocNoop = await writeParcel(allocCmd, `${f.day}T07:50:00Z`, id());
  assert.equal(allocNoop.acknowledgement, true);

  // 9. Combined trade capacity + C2/M1/H3 regressions on childParcel
  let childCur = await api('crude/parcels/read', {context: business, parcelId: childParcelId});
  const childAlloc1 = await writeParcel({
    kind: 'allocate', parcelId: childParcelId, expectedStateVersion: childCur.stateVersion, expectedAllocationPlanId: null,
    lines: [{role: 'supply', custodySide: 'origin', tradeId: purchaseTrade.tradeId, tradeRevision: 1, quantity: '2000'}],
    evidence: 'Child supply 2000 + parent 7873.71 = 9873.71 <= 10000',
  }, `${f.day}T07:55:00Z`);
  assert.equal(childAlloc1.acknowledgement, false);

  // Pure combined capacity guard at 08:00:00Z (>= 07:55:00Z): 9873.71 + 200 > 10000 -> refused 422
  await api('crude/operations/receipt', {
    context: crudeCtx, tradeId: purchaseTrade.tradeId, expectedRevision: 1, expectedVersion: 0,
    operationId: id(), businessKey: 'LEG-OVER-01', profile: 'physical_crude_receipt_cash_v1',
    effectiveAt: `${f.day}T08:00:00Z`, evidence: 'Exceeds combined parcel + legacy purchase capacity',
    quantity: '200', titleTransferred: true, disposition: 'owned_inventory', saleTradeId: null, saleRevision: null,
  }, 422);

  // C2 + M1 + H3: Release child allocation at 08:05:00Z -> refuse double release (M1) -> refuse backdated legacy receipt at 08:00:00Z (H3) -> re-allocate identical terms at 08:05:00Z without hijacking rev 1 (C2)!
  childCur = await api('crude/parcels/read', {context: business, parcelId: childParcelId});
  const childRel = await writeParcel({
    kind: 'release', parcelId: childParcelId, expectedStateVersion: childCur.stateVersion,
    expectedAllocationPlanId: childCur.currentAllocationPlanId, evidence: 'Release child allocation',
  }, `${f.day}T08:05:00Z`);
  assert.equal(childRel.acknowledgement, false);

  childCur = await api('crude/parcels/read', {context: business, parcelId: childParcelId});
  await writeParcel({
    kind: 'release', parcelId: childParcelId, expectedStateVersion: childCur.stateVersion,
    expectedAllocationPlanId: childCur.currentAllocationPlanId, evidence: 'M1 double release must fail',
  }, `${f.day}T08:05:00Z`, id(), 422);

  // H3: Backdated legacy receipt at 08:00:00Z after 08:05:00Z release must be refused!
  await api('crude/operations/receipt', {
    context: crudeCtx, tradeId: purchaseTrade.tradeId, expectedRevision: 1, expectedVersion: 0,
    operationId: id(), businessKey: 'LEG-BACK-01', profile: 'physical_crude_receipt_cash_v1',
    effectiveAt: `${f.day}T08:00:00Z`, evidence: 'H3 backdated legacy receipt after later parcel release',
    quantity: '500', titleTransferred: true, disposition: 'owned_inventory', saleTradeId: null, saleRevision: null,
  }, 422);

  // C2: Re-allocating identical lines/evidence at 08:05:00Z must NOT match superseded rev 1!
  const childRealloc = await writeParcel({
    kind: 'allocate', parcelId: childParcelId, expectedStateVersion: childCur.stateVersion,
    expectedAllocationPlanId: childCur.currentAllocationPlanId,
    lines: [{role: 'supply', custodySide: 'origin', tradeId: purchaseTrade.tradeId, tradeRevision: 1, quantity: '2000'}],
    evidence: 'Child supply 2000 + parent 7873.71 = 9873.71 <= 10000',
  }, `${f.day}T08:05:00Z`);
  assert.equal(childRealloc.acknowledgement, false, 'C2 re-allocate after release must not hijack superseded rev 1');
  assert.equal(childRealloc.outcome.allocationRevision, 3);
  childCur = await api('crude/parcels/read',{context:business,parcelId:childParcelId});
  const historicalRelease = await writeParcel({kind:'release',parcelId:childParcelId,
    expectedStateVersion:childCur.stateVersion,expectedAllocationPlanId:childCur.currentAllocationPlanId,
    evidence:'Release child allocation'},`${f.day}T08:05:00Z`);
  assert.equal(historicalRelease.acknowledgement,true,'Historical release is returned without releasing the replacement plan');
  assert.equal(historicalRelease.outcome.allocationPlanId,childRel.outcome.allocationPlanId);
  assert.equal((await api('crude/parcels/read',{context:business,parcelId:childParcelId})).currentAllocationPlanId,childRealloc.outcome.allocationPlanId);
  console.log('PASS combined parcel + legacy capacity, historical fact noop, M1 double-release refusal, H3 backdated legacy guard, M3 observedAt<=effectiveAt');

  // 10. Historical read-only cutoff hides later parcels, blocks writes, and NEVER leaks post-cutoff hasFutureHeads (H4) + H7 literal search
  const selectedBaseline = await api('market/context', {
    effectiveOn: f.day, knownAt: baselineDir.context.knownAt, mode: 'at', selection: 'latest_correction',
  });
  const histCtxPinned = {...business, knowledgeMode: 'retained', retained: selectedBaseline.context};
  const histDir = await api('crude/parcels/directory', {context: histCtxPinned});
  assert.equal(histDir.totalCount, 0, 'Historical cutoff must hide later parcels');
  assert.equal(histDir.historical, true);
  assert.equal(histDir.canWrite, false);
  await api('crude/parcels/preview', {
    context: histCtxPinned, ownerId, operationId: id(), effectiveAt: f.effectiveAt, command: allocCmd,
  }, 422);

  const selectedMid = await api('market/context', {
    effectiveOn: f.day, knownAt: afterCreateRead.context.knownAt, mode: 'at', selection: 'latest_correction',
  });
  const midHistRead = await api('crude/parcels/read', {
    context: {...business, knowledgeMode: 'retained', retained: selectedMid.context}, parcelId,
  });
  assert.equal(midHistRead.stateVersion, 1, 'Mid-history cutoff sees initial parcel creation only');
  assert.equal(midHistRead.hasFutureHeads, false, 'H4 historical read must NEVER leak post-cutoff writes via hasFutureHeads');
  await api('market/current', {});

  // H7: SQL LIKE wildcards in search match literally, not as wildcards
  const pctDir = await api('crude/parcels/directory', {context: business, search: '%'});
  assert.equal(pctDir.totalCount, 0, 'H7 % wildcard must match literally');
  const underDir = await api('crude/parcels/directory', {context: business, search: '_'});
  assert.equal(underDir.totalCount, 0, 'H7 _ wildcard must match literally');

  // 11. Refresh UI and verify populated directory, detail, and narrow viewport fit
  await click('[data-crude-parcels="refresh"]', 60000);
  await wait(`window.lastParcelRead?.balances?.saleAllocated==='7000'&&window.lastParcelRead?.balances?.ownedInventoryAllocated==='850'&&${idle}`, 60000);
  await check('UI displays parent allocations (7000 sales, 850 owned stock) and child split link',
    "(()=>{const t=document.querySelector('[data-crude-parcels=\"detail\"]').textContent;return t.includes('7000 / 850 / 0')&&t.includes('CARGO-2021-001-B');})()");
  await shot('crude-parcels-desktop');
  await command('Emulation.setDeviceMetricsOverride', {width: 390, height: 844, deviceScaleFactor: 2, mobile: true});
  await wait(idle, 30000);
  await evaluate('new Promise(resolve=>requestAnimationFrame(()=>requestAnimationFrame(resolve)))');
  await check('Crude parcels page fits narrow 390px viewport', fitsWidth, "[...document.querySelectorAll('body *')].filter(e=>e.getBoundingClientRect().right>391&&e.getBoundingClientRect().width>0).slice(0,12).map(e=>({tag:e.tagName,cls:e.className,width:e.getBoundingClientRect().width,right:e.getBoundingClientRect().right}))");
  await shot('crude-parcels-mobile');
  await command('Emulation.setDeviceMetricsOverride', {width: 1440, height: 1100, deviceScaleFactor: 1, mobile: false});

  // 12. Authorization & cross-actor privacy (H2): risk (ReadTrades only) can read directory/parcel, cannot write (403),
  // and status lookup for another actor's operationId returns {found:false} identically to a random UUID (no existence oracle).
  await persona('risk');
  const riskDir = await api('crude/parcels/directory', {context: business});
  assert.equal(riskDir.totalCount, 2);
  assert.equal(riskDir.canWrite, false);
  await api('crude/parcels/preview', {
    context: business, ownerId: riskDir.ownerId, operationId: id(), effectiveAt: f.effectiveAt, command: allocCmd,
  }, 403);
  const otherStatus = await api('crude/parcels/status', {operationId: allocOp, ownerId: riskDir.ownerId}, 200);
  assert.equal(otherStatus.found, false, 'H2 other actor operationId must return found=false without existence oracle');
  const absentStatus = await api('crude/parcels/status', {operationId: id(), ownerId: riskDir.ownerId}, 200);
  assert.equal(absentStatus.found, false);
  console.log('PASS authorization, H4 historical non-leakage, H7 literal search, & H2 cross-actor status privacy');

  await persona('trader');
  // A future plan/trade cannot suppress a parcel choice visible at an earlier knowledge cutoff.
  const oldParcelChoices=await readNow();
  const oldNativeChoices=await api('crude/operations/read',{context:crudeCtx,tradeId:purchaseTrade.tradeId});
  assert.ok(oldNativeChoices.parcelAllocations.some(l=>l.planId===oldParcelChoices.currentAllocationPlanId));
  const laterPurchase=await bookCrude(1,'10000');
  await writeParcel({...allocCmd,expectedStateVersion:oldParcelChoices.stateVersion,
    expectedAllocationPlanId:oldParcelChoices.currentAllocationPlanId,
    lines:allocCmd.lines.map(l=>l.role==='supply'?{...l,tradeId:laterPurchase.tradeId}:l),
    evidence:'Synthetic later purchase allocation'},`${f.day}T07:56:00Z`);
  const nativeHistory=await api('market/context',{effectiveOn:f.day,knownAt:oldNativeChoices.context.knownAt,mode:'at',selection:'latest_correction',snapshotId:opFrameId,frameSelectionPolicy:'preserve_origin_or_unique_asof_frame_v1'});
  const oldNativeAgain=await api('crude/operations/read',{context:{...crudeCtx,snapshotId:nativeHistory.snapshotId,knowledgeMode:'retained',contextId:nativeHistory.context.contextId},tradeId:purchaseTrade.tradeId});
  assert.deepEqual(oldNativeAgain.parcelAllocations,oldNativeChoices.parcelAllocations,'Later allocations must not alter retained native choices');
  await api('market/current',{});
  console.log('PASS native parcel choices retain their original knowledge cutoff after future trade/plan publication');

  // Barrels that a parcel plan still has to move cannot be released, and released barrels cannot be planned.
  const releaseBarrels=async(quantity,expected)=>api('crude/operations/release',{context:crudeCtx,tradeId:laterPurchase.tradeId,expectedRevision:1,
    expectedVersion:(await api('crude/operations/read',{context:crudeCtx,tradeId:laterPurchase.tradeId})).version,operationId:id(),businessKey:'SHORT-01',
    profile:'physical_crude_receipt_cash_v1',effectiveAt:`${f.day}T08:00:00Z`,evidence:'Synthetic signed release',quantity,policy:'crude_release_without_compensation_v1'},expected);
  assert.equal((await releaseBarrels('2200',422)).code,'crude_released_capacity');
  await releaseBarrels('2000',200);
  childCur=await api('crude/parcels/read',{context:business,parcelId:childParcelId});
  const afterRelease=childCur.choices.supplyTrades.find(t=>t.tradeId===laterPurchase.tradeId);
  assert.deepEqual([afterRelease.otherAllocatedQuantity,afterRelease.remainingAvailable],['9873.71','126.29']);
  const overPlanned=await writeParcel({kind:'allocate',parcelId:childParcelId,expectedStateVersion:childCur.stateVersion,
    expectedAllocationPlanId:childCur.currentAllocationPlanId,lines:[{role:'supply',custodySide:'origin',tradeId:laterPurchase.tradeId,tradeRevision:1,quantity:'200'}],
    evidence:'Exceeds what the release leaves'},`${f.day}T08:06:00Z`,id(),422);
  assert.equal(overPlanned.code,'crude_parcel_trade_capacity');
  console.log('PASS a release and a parcel plan never use the same barrel');
  const fulfillment = await checkParcelFulfillment({api,bookCrude,business,crudeCtx,ownerId,day:f.day,tradingBookId:f.bookId,template:(await readNow()).parcel});
  await persona('trader');
  if(await evaluate("document.querySelector('#profile-dialog')?.open"))await click('#profile-cancel');
  await click('#nav-facilities-crude',60000);
  await wait(idle,60000);
  await set('#date-context-on',f.day);
  await wait(idle,60000);
  await wait("!document.querySelector('#use-business-date-current').disabled",60000);
  await click('#use-business-date-current',60000);
  await click('[data-facilities-view="crude-parcels"]',60000);
  await wait(idle,60000);
  await click('[data-crude-parcels="refresh"]',60000);
  await wait(`!!document.querySelector('.tabulator-row[data-row-key="${fulfillment.parcel}"]')&&${idle}`,60000);
  await click(`.tabulator-row[data-row-key="${fulfillment.parcel}"]`,60000);
  await wait(`window.lastParcelRead?.parcel?.id===${q(fulfillment.parcel)}&&${idle}`,60000);
  await click('[data-cost-scope-details] summary');
  await check('Enrolled parcel detail shows source identities and effective-date constraints without finance metadata',
    `(()=>{const d=window.lastParcelRead.costStructure,t=document.querySelector('[data-cost-scope-details]').textContent;
      return t.includes(d.receiptId)&&t.includes(d.tradingBookId)&&t.includes(d.constraintRevision)&&
        t.includes('Before enrollment; retained constraints apply')&&!t.includes('Accounting book');})()`);
  await evaluate("document.querySelector('[data-cost-scope-details]').scrollIntoView({block:'center'})");
  await shot('crude-parcel-enrolled-scope');
  await writeFile(f.reportPath, JSON.stringify({
    fulfillment,
    parcelId, childParcelId, purchaseTradeId: purchaseTrade.tradeId, allocOp, loadShoreId,
  }));
}

await withOwnedBrowser(process.argv[2], process.argv[3], run);
