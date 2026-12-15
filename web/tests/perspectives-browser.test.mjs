import test from 'node:test';
import assert from 'node:assert/strict';
import {withBrowserPage, browserAvailable, browserTestTimeout} from './browser-page.mjs';

const browser = {skip: !browserAvailable, timeout: browserTestTimeout};

const sidebarHtml = `
<link rel="stylesheet" href="/app.css">
<aside id="app-sidebar" class="sidebar">
  <div id="perspective-bar" class="perspective-bar" hidden>
    <div class="perspective-head">
      <label for="perspective-select" class="perspective-label">Perspective</label>
      <button id="perspective-manage" type="button" class="perspective-manage">Edit</button>
    </div>
    <div class="perspective-controls">
      <select id="perspective-select" aria-label="Perspective"></select>
    </div>
    <p id="perspective-note" class="perspective-note" role="status" hidden></p>
  </div>
  <div id="perspective-menus" class="perspective-menus" hidden></div>
  <div id="sidebar-menus">
    <details id="nav-group-trading" class="nav-group" open><summary>Trading</summary><nav>
      <button id="nav-futures" class="nav-item"><span class="nav-icon">B</span><span class="nav-text">Blotter</span></button>
      <button id="nav-physical-power" class="nav-item"><span class="nav-icon">P</span><span class="nav-text">Operating facilities</span></button>
    </nav></details>
    <details id="nav-group-scheduling" class="nav-group" open><summary>Scheduling</summary><div id="scheduling-desks" class="nav-desks"></div><nav>
      <button id="nav-physical-operations" class="nav-item"><span class="nav-icon">T</span><span class="nav-text">Trade deliveries</span></button>
    </nav></details>
  </div>
</aside>
<dialog id="perspective-dialog" class="perspective-dialog"></dialog>
`;

const mockCatalogScript = `
window.catalog = {
  pages: [
    { id: 'futures', label: 'Blotter', group: 'Trading' },
    { id: 'physical-power', label: 'Operating facilities', group: 'Trading' },
    { id: 'physical-operations', label: 'Trade deliveries', group: 'Scheduling' },
  ],
  blotterViews: ['Power Positions'],
  presets: [
    {
      code: 'all', name: 'All', schedulingDesk: null, landing: null,
      sidebar: { groups: [{ label: 'Trading', entries: [{ kind: 'page', id: 'futures' }, { kind: 'page', id: 'physical-power' }] }] },
    },
    {
      code: 'power', name: 'Power & ISO', schedulingDesk: 'power',
      landing: { kind: 'page', target: 'physical-power' },
      sidebar: { groups: [{ label: 'Power', entries: [{ kind: 'page', id: 'physical-power' }, { kind: 'page', id: 'futures' }] }] },
    },
    {
      code: 'lng', name: 'LNG', schedulingDesk: 'lng',
      landing: { kind: 'page', target: 'physical-operations' },
      sidebar: { groups: [{ label: 'Scheduling', entries: [{ kind: 'page', id: 'physical-operations' }] }] },
    },
  ],
  perspectives: [],
  selection: { version: null, selectedKind: 'preset', presetCode: 'all', perspectiveId: null },
  selectionUnavailable: null,
  limits: { maxPerspectives: 20, maxGroups: 8, maxEntriesPerGroup: 16, maxNameLength: 60, maxGroupLabelLength: 40 },
};
`;

test('switching perspectives curates sidebar, enforces mayLeave, and aligns Scheduling desk', browser, () =>
  withBrowserPage(sidebarHtml, async evaluate => {
    await evaluate(`(async()=>{
      ${mockCatalogScript}
      window.calls = []; window.opened = []; window.blotterOpened = []; window.allowLeave = true; window.activePage = 'futures';
      window.api = async (path, body) => {
        calls.push({ path, body: structuredClone(body) });
        if (path === 'perspectives/catalog') return structuredClone(catalog);
        if (path === 'perspectives/select') {
          catalog.selection = { version: 'sel-2', selectedKind: body.selectedKind, presetCode: body.presetCode ?? null, perspectiveId: body.perspectiveId ?? null };
          return structuredClone(catalog.selection);
        }
        throw Error('Unexpected path: ' + path);
      };
      const mod = await import('/perspectives-view.js');
      window.perspectives = mod.setupPerspectives({
        api,
        act: async work => { await work(); },
        busy: () => false,
        mayLeave: async () => allowLeave,
        openPage: async (id, desk) => { opened.push({ id, desk }); activePage = id; },
        openBlotterView: async name => { blotterOpened.push(name); },
        currentState: () => ({ page: activePage, entering: false, blotterView: null, riskView: 'risk', facilityView: 'facilities', inReference: false }),
      });
      await perspectives.load();
    })()`);

    // Initially on All: #sidebar-menus visible, #perspective-menus hidden.
    assert.equal(await evaluate("document.getElementById('perspective-bar').hidden"), false);
    assert.equal(await evaluate("document.getElementById('sidebar-menus').hidden"), false);
    assert.equal(await evaluate("document.getElementById('perspective-menus').hidden"), true);

    // Refused mayLeave keeps All active and does not call perspectives/select.
    await evaluate(`(async()=>{
      allowLeave = false;
      const sel = document.getElementById('perspective-select');
      sel.value = 'preset:power';
      sel.dispatchEvent(new Event('change'));
      await new Promise(r => setTimeout(r, 20));
    })()`);
    assert.equal(await evaluate("document.getElementById('perspective-select').value"), 'preset:all');
    assert.equal(await evaluate("calls.filter(c => c.path === 'perspectives/select').length"), 0);

    // Allowed mayLeave switches to Power & ISO, hides #sidebar-menus, opens landing page.
    await evaluate(`(async()=>{
      allowLeave = true;
      const sel = document.getElementById('perspective-select');
      sel.value = 'preset:power';
      sel.dispatchEvent(new Event('change'));
      await new Promise(r => setTimeout(r, 30));
    })()`);
    assert.equal(await evaluate("document.getElementById('sidebar-menus').hidden"), true);
    assert.equal(await evaluate("document.getElementById('perspective-menus').hidden"), false);
    assert.deepEqual(await evaluate('opened'), [{ id: 'physical-power', desk: 'power' }]);

    // Switching to LNG renders Trade deliveries as Cargoes and passes desk='lng'.
    await evaluate(`(async()=>{
      const sel = document.getElementById('perspective-select');
      sel.value = 'preset:lng';
      sel.dispatchEvent(new Event('change'));
      await new Promise(r => setTimeout(r, 30));
    })()`);
    const lngLabels = await evaluate("[...document.querySelectorAll('#perspective-menus .nav-text')].map(n => n.textContent)");
    assert.deepEqual(lngLabels, ['Cargoes']);
    assert.deepEqual(await evaluate('opened[opened.length - 1]'), { id: 'physical-operations', desk: 'lng' });

    // Switching back to All restores #sidebar-menus without forcing navigation away.
    await evaluate(`(async()=>{
      const sel = document.getElementById('perspective-select');
      sel.value = 'preset:all';
      sel.dispatchEvent(new Event('change'));
      await new Promise(r => setTimeout(r, 30));
    })()`);
    assert.equal(await evaluate("document.getElementById('sidebar-menus').hidden"), false);
    assert.equal(await evaluate("document.getElementById('perspective-menus').hidden"), true);
    // Verify failed perspectives/select inside non-rethrowing act() still reverts #perspective-select.
    await evaluate(`(async()=>{
      window.failSelect = true;
      const origApi = window.api;
      window.api = async (path, body) => {
        if (path === 'perspectives/select' && window.failSelect) throw Error('Transient failure');
        return origApi(path, body);
      };
      const mod = await import('/perspectives-view.js');
      window.perspectives2 = mod.setupPerspectives({
        api: window.api,
        act: async work => { try { await work(); } catch {} },
        busy: () => false,
        mayLeave: async () => true,
        openPage: async () => {},
        openBlotterView: async () => {},
        currentState: () => ({ page: 'futures', entering: false, blotterView: null, riskView: 'risk', facilityView: 'facilities', inReference: false }),
      });
      await perspectives2.load();
      const sel = document.getElementById('perspective-select');
      sel.value = 'preset:power';
      sel.dispatchEvent(new Event('change'));
      await new Promise(r => setTimeout(r, 30));
    })()`);
    assert.equal(await evaluate("document.getElementById('perspective-select').value"), 'preset:all');
  }));

test('personal perspective editor clones preset, recovers uncertain save with same requestId, rechecks mayLeave on retry, and renders assistant preview safely', browser, () =>
  withBrowserPage(sidebarHtml, async evaluate => {
    await evaluate(`(async()=>{
      ${mockCatalogScript}
      window.calls = []; window.failOnce = true; window.allowLeave = true; window.opened = [];
      window.api = async (path, body) => {
        calls.push({ path, body: structuredClone(body) });
        if (path === 'perspectives/catalog') return structuredClone(catalog);
        if (path === 'perspectives/save') {
          if (failOnce) { failOnce = false; throw Object.assign(Error('Network timeout'), { code: 'response_unknown' }); }
          const saved = { id: '11111111-1111-1111-1111-111111111111', version: '22222222-2222-2222-2222-222222222222', definition: body.definition, unavailableEntries: [] };
          catalog.perspectives = [saved];
          if (body.activate) catalog.selection = { version: 'sel-3', selectedKind: 'personal', presetCode: null, perspectiveId: saved.id };
          return { ...saved, activated: !!body.activate, selection: catalog.selection };
        }
        if (path === 'assistant/actions/review') {
          return {
            operation: 'perspectives.save_v1',
            page: 'perspectives',
            body: { requestId: '33333333-3333-3333-3333-333333333333', id: '11111111-1111-1111-1111-111111111111', definition: { name: '<img src=x onerror=alert(1)>' } },
            parameters: {},
            context: { mode: 'current', cutoff: null, frameId: null },
            status: 'awaiting_user_approval',
            perspectivePreview: {
              action: 'update',
              name: '<img src=x onerror=alert(1)>',
              existingName: 'Daily Gas Desk',
              targetFound: true,
              versionMatches: false,
              activate: true,
              schedulingDesk: 'Power',
              landing: 'Operating facilities',
              groups: [{ label: 'Trading', entries: ['Operating facilities', 'Blotter'] }],
              hiddenPages: ['Trade deliveries'],
              missingBlotterViews: [],
              unauthorizedPages: [],
              note: 'Perspectives only organize sidebar navigation and landing views. Permissions, market close, knowledge cutoff, and pricing policies are not changed.',
            },
          };
        }
        throw Error('Unexpected path: ' + path);
      };
      const mod = await import('/perspectives-view.js');
      window.perspectives = mod.setupPerspectives({
        api,
        act: async work => { await work(); },
        busy: () => false,
        mayLeave: async () => allowLeave,
        openPage: async (id, desk) => { opened.push({ id, desk }); },
        openBlotterView: async () => {},
        currentState: () => ({ page: 'futures', entering: false, blotterView: null, riskView: 'risk', facilityView: 'facilities', inReference: false }),
      });
      await perspectives.load();
      document.getElementById('perspective-manage').click();
      await new Promise(r => setTimeout(r, 20));
      document.getElementById('perspective-clone-source').value = 'power';
      document.getElementById('perspective-clone-btn').click();
      await new Promise(r => setTimeout(r, 20));
      const nameInput = document.getElementById('perspective-name');
      nameInput.value = 'My Power Desk';
      nameInput.dispatchEvent(new Event('input'));
      document.getElementById('perspective-editor-form').requestSubmit();
      await new Promise(r => setTimeout(r, 30));
    })()`);

    // Uncertain reply exposes retry banner and flags unconfirmed().
    assert.equal(await evaluate("document.getElementById('perspective-pending').hidden"), false);
    assert.equal(await evaluate("perspectives.unconfirmed()"), true);
    // Simulate user having new unsaved edits before retrying: retry still completes save with same requestId,
    // but respects mayLeave() === false and stays on the current page.
    await evaluate(`(async()=>{
      allowLeave = false;
      document.getElementById('perspective-pending-retry').click();
      await new Promise(r => setTimeout(r, 30));
    })()`);

    const saves = await evaluate("calls.filter(c => c.path === 'perspectives/save').map(c => c.body)");
    assert.equal(saves.length, 2);
    assert.equal(saves[0].requestId, saves[1].requestId, 'retry must preserve exact requestId (D238)');
    assert.equal(saves[0].definition.name, 'My Power Desk');
    assert.equal(await evaluate("perspectives.unconfirmed()"), false);
    assert.deepEqual(await evaluate('opened'), [], 'declined mayLeave on retry must not discard current page edits');
    assert.equal(await evaluate("document.getElementById('perspective-select').value"), 'personal:11111111-1111-1111-1111-111111111111');

    // Verify assistant-actions.ts renders plain-language perspectivePreview safely with existingName + stale warning and data-own-controls.
    await evaluate(`(async()=>{
      document.getElementById('perspective-dialog').close();
      const actionsMod = await import('/assistant-actions.js');
      window.actions = actionsMod.setupAssistantActions({ api, identity: () => 'trader', zone: () => 'UTC', changed: async () => {} });
      await actions.review({ turnId: 'a1000000-0000-0000-0000-000000000001', step: 1 });
    })()`);
    assert.equal(await evaluate("document.querySelector('dialog.assistant-action-review').hasAttribute('data-own-controls')"), true);
    assert.equal(await evaluate("document.querySelectorAll('dialog.assistant-action-review img').length"), 0, 'preview must not execute HTML');
    const previewText = await evaluate("document.querySelector('dialog.assistant-action-review .perspective-review-summary').textContent");
    assert.match(previewText, /Daily Gas Desk/);
    assert.match(previewText, /changed after the proposal was prepared/i);
    assert.match(previewText, /Operating facilities/);
    assert.match(previewText, /Trade deliveries/);
    assert.match(previewText, /Permissions, market close, knowledge cutoff, and pricing policies are not changed/);
  }));

for (const failure of ['reply', 'refresh']) {
  test(`perspective ${failure} recovery retains the command and notifies the leave guard`, browser, () =>
    withBrowserPage(sidebarHtml, async evaluate => {
      await evaluate(`(async()=>{
        ${mockCatalogScript}
        window.calls=[]; window.pendingStates=[]; window.fail=true; window.saved=false;
        window.api=async(path,body)=>{
          calls.push({path,body:structuredClone(body)});
          if(path==='perspectives/catalog'){
            if(saved&&fail&&${JSON.stringify(failure)}==='refresh'){fail=false;throw Error('Refresh unavailable');}
            return structuredClone(catalog);
          }
          if(path==='perspectives/save'){
            const item={id:'11111111-1111-1111-1111-111111111111',version:'22222222-2222-2222-2222-222222222222',definition:body.definition,unavailableEntries:[]};
            catalog.perspectives=[item];saved=true;
            if(fail&&${JSON.stringify(failure)}==='reply'){fail=false;throw Error('Reply lost');}
            return {...item,activated:false};
          }
          throw Error('Unexpected request');
        };
        const mod=await import('/perspectives-view.js');
        window.perspectives=mod.setupPerspectives({api,act:async work=>work(),busy:()=>false,mayLeave:async()=>true,
          openPage:async()=>{},openBlotterView:async()=>{},onPendingChanged:()=>pendingStates.push(perspectives.unconfirmed()),
          currentState:()=>({page:'futures',entering:false,blotterView:null,riskView:'risk',facilityView:'facilities',inReference:false})});
        await perspectives.load();document.getElementById('perspective-manage').click();
        const name=document.getElementById('perspective-name');name.value='Recovery Desk';name.dispatchEvent(new Event('input'));
        document.getElementById('perspective-editor-form').requestSubmit();
        await new Promise(r=>setTimeout(r,40));
      })()`);
      assert.equal(await evaluate('perspectives.unconfirmed()'),true,'recovery keeps the first command');
      assert.equal(await evaluate('pendingStates.at(-1)'),true,'parent must arm its leave warning');
      assert.equal(await evaluate("document.getElementById('perspective-save-btn').disabled"),true);
      await evaluate(`(async()=>{document.getElementById('perspective-pending-retry').click();await new Promise(r=>setTimeout(r,40));})()`);
      const commands=await evaluate("calls.filter(c=>c.path==='perspectives/save').map(c=>c.body)");
      assert.equal(commands.length,2);assert.deepEqual(commands[0],commands[1]);
      assert.equal(await evaluate('perspectives.unconfirmed()'),false);
      assert.equal(await evaluate('pendingStates.at(-1)'),false,'parent clears its leave warning after recovery');
      assert.equal(await evaluate("document.getElementById('perspective-save-btn').textContent"),'Save changes');
    }));
}


test('an opening hands over the catalog it already requested', browser, () =>
  withBrowserPage(sidebarHtml, async evaluate => {
    await evaluate(`(async()=>{
      ${mockCatalogScript}
      window.requested = [];
      const {setupPerspectives} = await import('/perspectives-view.js');
      window.perspectives = setupPerspectives({
        api: async path => { requested.push(path); return structuredClone(catalog); },
        act: async work => { await work(); }, busy: () => false,
        mayLeave: async () => true, openPage: async () => {}, openBlotterView: async () => {},
        currentState: () => ({page: 'futures', entering: false, blotterView: null,
          riskView: 'risk', facilityView: 'facilities', inReference: false}),
      });
      await perspectives.load(async () => ({...structuredClone(catalog), selection: {...catalog.selection, presetCode: 'power'}}));
    })()`);
    assert.deepEqual(await evaluate('requested'), []);
    assert.equal(await evaluate("document.getElementById('perspective-select').value"), 'preset:power');
  }));

test('a stale background catalog cannot replace a committed perspective selection', browser, () =>
  withBrowserPage(sidebarHtml, async evaluate => {
    await evaluate(`(async()=>{
      ${mockCatalogScript}
      window.delayCatalog = false; window.releaseCatalog = null;
      window.api = async (path, body) => {
        if (path === 'perspectives/catalog') {
          const captured = structuredClone(catalog);
          if (delayCatalog) return new Promise(resolve => { releaseCatalog = () => resolve(captured); });
          return captured;
        }
        if (path === 'perspectives/select') {
          catalog.selection = {version: 'sel-2', selectedKind: body.selectedKind,
            presetCode: body.presetCode ?? null, perspectiveId: body.perspectiveId ?? null};
          return structuredClone(catalog.selection);
        }
        throw Error('Unexpected path: ' + path);
      };
      const {setupPerspectives} = await import('/perspectives-view.js');
      window.perspectives = setupPerspectives({
        api, act: async work => { await work(); }, busy: () => false,
        mayLeave: async () => true, openPage: async () => {}, openBlotterView: async () => {},
        currentState: () => ({page: 'futures', entering: false, blotterView: null,
          riskView: 'risk', facilityView: 'facilities', inReference: false}),
      });
      await perspectives.load();
      delayCatalog = true;
      window.oldRefresh = perspectives.refresh(false);
      const select = document.getElementById('perspective-select');
      select.value = 'preset:power';
      select.dispatchEvent(new Event('change'));
      await new Promise(resolve => setTimeout(resolve, 30));
    })()`);
    assert.equal(await evaluate('catalog.selection.presetCode'), 'power');
    assert.equal(await evaluate("document.getElementById('perspective-select').value"), 'preset:power');
    await evaluate('(async()=>{releaseCatalog();await oldRefresh;})()');
    assert.equal(await evaluate("document.getElementById('perspective-select').value"), 'preset:power',
      'a catalog captured before the selection must not restore the previous sidebar');
    assert.equal(await evaluate("document.getElementById('sidebar-menus').hidden"), true);
  }));
