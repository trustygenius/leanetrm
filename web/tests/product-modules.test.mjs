import test from 'node:test';
import assert from 'node:assert/strict';
import { readFile } from 'node:fs/promises';
import {
  AppModuleHost,
  PositionModuleRegistry,
  ProductModuleRegistry,
  PublicationModuleRegistry,
} from '../dist/product-modules.js';
import { hostProductModules } from '../dist/host-modules.js';
import { hostPositionModules } from '../dist/host-position-modules.js';
import { hostPublicationModules } from '../dist/host-publication-modules.js';

const syntheticDescribe = () => ({ side: 'Synthetic', exposure: null });

const alphaModule = {
  id: 'alpha',
  instrumentTypes: [
    {
      code: 'alpha_spot',
      measure: 'presentValue',
      label: 'PV',
      pill: 'ALP',
      plural: 'Alpha spots',
      price: 'fixedPrice',
      priceLabel: 'Fixed',
      tileKey: 'alphaPv',
      tileLabel: 'Alpha PV',
      tileOrder: 20,
      stripOrder: 50,
      describeHolding: syntheticDescribe,
    },
  ],
  newTradeProducts: [
    {
      key: 'alpha',
      name: 'Alpha',
      groupId: 'structured',
      order: 20,
      modeLabel: 'New Alpha',
      about: 'synthetic alpha trade',
      loading: 'Loading alpha…',
      ticketKey: 'alpha',
      assistantEntryPage: {
        pageId: 'blotter_new_alpha',
        title: 'New trade',
        shows: 'Synthetic alpha entry.',
      },
    },
  ],
  newTradeLinks: [
    {
      id: 'alpha-link',
      name: 'Alpha workspace',
      about: 'Synthetic alpha workspace',
      page: 'alpha-page',
      groupId: 'structured',
      order: 20,
    },
  ],
  navigationPages: [{ page: 'alpha-page', groupId: 'trading', openedOnly: true, permissions: ['ReadTrades'] }],
  assistantPages: [{ webPage: 'alpha-page', reportPage: 'alpha_report', name: 'Alpha', blotterTradeInstrumentTypes: ['alpha_spot'] }],
  markNoteDescriptions: { 'Alpha note': 'Synthetic alpha mark note.' },
  dashboardToolGroups: [{ kind: 'alpha_tools', items: [{ id: 'alpha-page', name: 'Alpha', description: 'Alpha tool' }] }],
  retainedSideTrades: [
    {
      instrumentType: 'alpha_spot',
      convention: 'alpha_v1',
      path: 'alpha/get',
      includeSnapshotAndBinding: false,
      expectBindingAsInstrument: false,
      termsTitle: 'Alpha contract',
      datasetKey: 'alphaComposition',
    },
  ],
  extendedDeadlineRoutes: [{ exact: 'alpha', prefix: 'alpha/' }],
  apiRefusalPrefixes: [{ prefix: 'alpha/', format: (_e, req) => req(_e) }],
  pendingCommandPaths: ['alpha/book'],
};

const betaModule = {
  id: 'beta',
  instrumentTypes: [
    {
      code: 'beta_term',
      measure: 'presentValue',
      label: 'PV',
      pill: 'BET',
      plural: 'Beta terms',
      price: 'fixedPrice',
      priceLabel: 'Fixed',
      tileKey: 'betaPv',
      tileLabel: 'Beta PV',
      tileOrder: 10,
      stripOrder: 40,
      describeHolding: syntheticDescribe,
    },
  ],
  newTradeProducts: [
    {
      key: 'beta',
      name: 'Beta',
      groupId: 'structured',
      order: 10,
      modeLabel: 'New Beta',
      about: 'synthetic beta trade',
      loading: 'Loading beta…',
      ticketKey: 'beta',
      assistantEntryPage: {
        pageId: 'blotter_new_beta',
        title: 'New trade',
        shows: 'Synthetic beta entry.',
      },
    },
  ],
  newTradeLinks: [
    {
      id: 'beta-link',
      name: 'Beta workspace',
      about: 'Synthetic beta workspace',
      page: 'beta-page',
      groupId: 'structured',
      order: 10,
    },
  ],
  navigationPages: [{ page: 'beta-page', groupId: 'trading', openedOnly: true, permissions: ['ReadTrades'] }],
  assistantPages: [{ webPage: 'beta-page', reportPage: 'beta_report', name: 'Beta', blotterTradeInstrumentTypes: ['beta_term'] }],
  markNoteDescriptions: { 'Beta note': 'Synthetic beta mark note.' },
  dashboardToolGroups: [{ kind: 'beta_tools', items: [{ id: 'beta-page', name: 'Beta', description: 'Beta tool' }] }],
  retainedSideTrades: [
    {
      instrumentType: 'beta_term',
      convention: 'beta_v1',
      path: 'beta/get',
      includeSnapshotAndBinding: true,
      expectBindingAsInstrument: true,
      termsTitle: 'Beta contract',
      datasetKey: 'betaComposition',
    },
  ],
  extendedDeadlineRoutes: [{ prefix: 'beta/' }],
  apiRefusalPrefixes: [{ prefix: 'beta/', format: (_e, req) => req(_e) }],
  pendingCommandPaths: ['beta/book'],
};

test('ProductModuleRegistry is order-independent and canonically sorted', () => {
  const forward = new ProductModuleRegistry([alphaModule, betaModule]);
  const reversed = new ProductModuleRegistry([betaModule, alphaModule]);

  assert.deepEqual(forward.modules.map(m => m.id), ['alpha', 'beta']);
  assert.deepEqual(reversed.modules.map(m => m.id), ['alpha', 'beta']);
  assert.deepEqual(forward.instrumentTypeCodes, ['beta_term', 'alpha_spot']);
  assert.deepEqual(reversed.instrumentTypeCodes, forward.instrumentTypeCodes);
  assert.deepEqual(forward.newTradeProducts.map(p => p.key), ['beta', 'alpha']);
  assert.deepEqual(reversed.newTradeProducts.map(p => p.key), forward.newTradeProducts.map(p => p.key));
  assert.deepEqual(forward.newTradeLinks.map(l => l.id), ['beta-link', 'alpha-link']);
  assert.deepEqual(reversed.newTradeLinks.map(l => l.id), forward.newTradeLinks.map(l => l.id));
  assert.deepEqual(forward.ticketKeys, ['alpha', 'beta']);
  assert.deepEqual(reversed.ticketKeys, forward.ticketKeys);
  assert.deepEqual(forward.navigationPages.map(p => p.page), ['alpha-page', 'beta-page']);
  assert.deepEqual(reversed.navigationPages.map(p => p.page), forward.navigationPages.map(p => p.page));
  assert.deepEqual(forward.assistantPages.map(p => p.reportPage), ['alpha_report', 'beta_report']);
  assert.deepEqual(reversed.assistantPages.map(p => p.reportPage), forward.assistantPages.map(p => p.reportPage));
  assert.deepEqual(forward.extendedDeadlineRoutes, reversed.extendedDeadlineRoutes);
  assert.deepEqual(forward.apiRefusalPrefixes.map(p => p.prefix), ['alpha/', 'beta/']);
  assert.deepEqual(reversed.apiRefusalPrefixes.map(p => p.prefix), forward.apiRefusalPrefixes.map(p => p.prefix));
  assert.equal(forward.isExtendedDeadlineRoute('alpha'), true);
  assert.equal(forward.isExtendedDeadlineRoute('alpha/preview'), true);
  assert.equal(forward.isExtendedDeadlineRoute('beta/preview'), true);
  assert.equal(forward.isExtendedDeadlineRoute('gamma/preview'), false);
});

test('ProductModuleRegistry refuses duplicate modules and duplicate contributions', () => {
  assert.throws(() => new ProductModuleRegistry([alphaModule, { ...alphaModule }]), /Duplicate web product module/);
  assert.throws(
    () => new ProductModuleRegistry([alphaModule, { id: 'other', instrumentTypes: alphaModule.instrumentTypes }]),
    /Duplicate product module instrument type/,
  );
  assert.throws(
    () =>
      new ProductModuleRegistry([
        alphaModule,
        { id: 'other', instrumentTypes: [{ ...alphaModule.instrumentTypes[0], code: 'other_code' }] },
      ]),
    /Duplicate product module summary tile key/,
  );
  assert.throws(
    () => new ProductModuleRegistry([alphaModule, { id: 'other', newTradeProducts: alphaModule.newTradeProducts }]),
    /Duplicate product module new-trade product/,
  );
  assert.throws(
    () =>
      new ProductModuleRegistry([
        alphaModule,
        { id: 'other', newTradeProducts: [{ ...alphaModule.newTradeProducts[0], key: 'other_key', assistantEntryPage: undefined }] },
      ]),
    /Duplicate product module ticket key/,
  );
  assert.throws(
    () => new ProductModuleRegistry([alphaModule, { id: 'other', newTradeLinks: alphaModule.newTradeLinks }]),
    /Duplicate product module new-trade link/,
  );
  assert.throws(
    () => new ProductModuleRegistry([alphaModule, { id: 'other', navigationPages: alphaModule.navigationPages }]),
    /Duplicate product module navigation page/,
  );
  assert.throws(
    () => new ProductModuleRegistry([alphaModule, { id: 'other', assistantPages: alphaModule.assistantPages }]),
    /Duplicate product module assistant report page/,
  );
  assert.throws(
    () => new ProductModuleRegistry([alphaModule, { id: 'other', retainedSideTrades: alphaModule.retainedSideTrades }]),
    /Duplicate product module retained-side trade type/,
  );
  assert.throws(
    () => new ProductModuleRegistry([alphaModule, { id: 'other', extendedDeadlineRoutes: alphaModule.extendedDeadlineRoutes }]),
    /Duplicate extended deadline route/,
  );
  assert.throws(
    () => new ProductModuleRegistry([alphaModule, { id: 'other', apiRefusalPrefixes: alphaModule.apiRefusalPrefixes }]),
    /Duplicate product module API refusal prefix/,
  );
  assert.throws(
    () => new ProductModuleRegistry([alphaModule, { id: 'other', pendingCommandPaths: alphaModule.pendingCommandPaths }]),
    /Duplicate or empty pending command path/,
  );
});

test('PositionModuleRegistry and PublicationModuleRegistry are order-independent and refuse duplicates', () => {
  const posA = { id: 'alpha', instrumentTypes: ['alpha_spot'], allowedReadOperations: ['z/read', 'a/read'], readPositionDetail: () => null };
  const posB = { id: 'beta', instrumentTypes: ['beta_term'], allowedReadOperations: ['m/read'], readPositionDetail: () => null };
  const p1 = new PositionModuleRegistry([posA, posB]);
  const p2 = new PositionModuleRegistry([posB, posA]);
  assert.deepEqual(p1.modules.map(m => m.id), ['alpha', 'beta']);
  assert.deepEqual(p2.modules.map(m => m.id), ['alpha', 'beta']);
  assert.deepEqual(p1.allowedReadOperations, ['a/read', 'm/read', 'z/read']);
  assert.deepEqual(p2.allowedReadOperations, p1.allowedReadOperations);
  assert.throws(() => new PositionModuleRegistry([posA, { ...posA }]), /Duplicate position module/);
  assert.throws(() => new PositionModuleRegistry([posA, { ...posB, instrumentTypes: ['alpha_spot'] }]), /Duplicate product module position instrument type/);

  const pubA = { id: 'alpha', hostId: 'host-a', mount: () => ({ sync() {}, reset() {} }) };
  const pubB = { id: 'beta', hostId: 'host-b', mount: () => ({ sync() {}, reset() {} }) };
  const u1 = new PublicationModuleRegistry([pubA, pubB]);
  const u2 = new PublicationModuleRegistry([pubB, pubA]);
  assert.deepEqual(u1.modules.map(m => m.id), ['alpha', 'beta']);
  assert.deepEqual(u2.modules.map(m => m.id), ['alpha', 'beta']);
  assert.throws(() => new PublicationModuleRegistry([pubA, { ...pubA }]), /Duplicate publication module/);
  assert.throws(() => new PublicationModuleRegistry([pubA, { ...pubB, hostId: 'host-a' }]), /Duplicate publication hostId/);
  assert.throws(() => new PublicationModuleRegistry([{ ...pubA, hostId: '' }]), /non-empty hostId/);

  assert.throws(
    () =>
      new ProductModuleRegistry([
        { id: 'r1', referenceSections: [{ groupName: 'Locations & delivery', value: 'dup_ref', name: 'A', consumer: 'A' }] },
        { id: 'r2', referenceSections: [{ groupName: 'Locations & delivery', value: 'dup_ref', name: 'B', consumer: 'B' }] },
      ]),
    /Duplicate product module reference section/,
  );
  assert.throws(
    () => new ProductModuleRegistry([{ id: 'r1', referenceSections: [{ groupName: '', value: 'bad_ref', name: 'A', consumer: 'A' }] }]),
    /non-empty groupName/,
  );
});

test('AppModuleHost orders modules deterministically, refuses duplicates, and delegates lifecycle hooks', () => {
  const events = [];
  const fakeTicket = name => ({
    root: {},
    begin: async () => { events.push(`begin:${name}`); },
    inspect: async () => {},
    reset: () => {},
    unsaved: () => false,
    pending: () => false,
    sync: () => {},
  });
  const modA = {
    id: 'alpha',
    setup: () => ({
      id: 'alpha',
      pageElementIds: ['alpha-page'],
      readsContextPages: ['alpha'],
      navButtonPages: ['alpha'],
      schedulingEntryPages: ['alpha'],
      tickets: { alpha: fakeTicket('alpha') },
      pageTitle: p => (p === 'alpha' ? 'Alpha page' : undefined),
      syncControls: () => events.push('sync:alpha'),
    }),
  };
  const modB = {
    id: 'beta',
    setup: () => ({
      id: 'beta',
      pageElementIds: ['beta-page'],
      readsContextPages: ['beta'],
      navButtonPages: ['beta'],
      schedulingEntryPages: ['beta'],
      tickets: { beta: fakeTicket('beta') },
      pageTitle: p => (p === 'beta' ? 'Beta page' : undefined),
      syncControls: () => events.push('sync:beta'),
    }),
  };
  const host1 = new AppModuleHost([modB, modA], {});
  assert.deepEqual(host1.instances.map(i => i.id), ['alpha', 'beta']);
  assert.deepEqual(host1.allPageElementIds(), ['alpha-page', 'beta-page']);
  assert.deepEqual(host1.allReadsContextPages(), ['alpha', 'beta']);
  assert.deepEqual(host1.allNavButtonPages(), ['alpha', 'beta']);
  assert.equal(host1.isSchedulingEntryPage('alpha'), true);
  assert.equal(host1.pageTitle('alpha'), 'Alpha page');
  assert.equal(host1.pageTitle('beta'), 'Beta page');
  host1.syncControls();
  assert.deepEqual(events, ['sync:alpha', 'sync:beta']);
  assert.deepEqual(Object.keys(host1.tickets()).sort(), ['alpha', 'beta']);

  assert.throws(() => new AppModuleHost([modA, { ...modA }], {}), /Duplicate app product module/);
  assert.throws(
    () => new AppModuleHost([{ id: 'bad', setup: () => ({ id: 'bad', pageElementIds: ['missing-suffix'] }) }], {}),
    /must end with '-page'/,
  );
  assert.throws(
    () => new AppModuleHost([modA, { id: 'gamma', setup: () => ({ id: 'gamma', pageElementIds: ['alpha-page'] }) }], {}),
    /Duplicate app module page element ID/,
  );
  assert.throws(
    () => new AppModuleHost([modA, { id: 'gamma', setup: () => ({ id: 'gamma', pageElementIds: [], readsContextPages: ['alpha'] }) }], {}),
    /Duplicate or empty app module context page/,
  );
  assert.throws(
    () => new AppModuleHost([modA, { id: 'gamma', setup: () => ({ id: 'gamma', pageElementIds: [], navButtonPages: ['alpha'] }) }], {}),
    /Duplicate or empty app module nav button page/,
  );
  assert.throws(
    () => new AppModuleHost([modA, { id: 'gamma', setup: () => ({ id: 'gamma', pageElementIds: [], schedulingEntryPages: ['alpha'] }) }], {}),
    /Duplicate or empty app module scheduling entry page/,
  );
  const dupTicketHost = new AppModuleHost([modA, { id: 'gamma', setup: () => ({ id: 'gamma', pageElementIds: [], tickets: { alpha: fakeTicket('dup') } }) }], {});
  assert.throws(() => dupTicketHost.tickets(), /Duplicate app module ticket/);
});

test('host web composition roots register Power module, assistant pages, reference sections, and cleanly spliced HTML/CSS', async () => {
  const { pageReport, lookingAt, reportedPages } = await import('../dist/assistant-pages.js');
  const { referenceGroups } = await import('../dist/data-sections.js');
  assert.ok(hostProductModules.modules.some(m => m.id === 'power'));
  for (const code of ['operating_right', 'rec_forward', 'iso_ftr_obligation', 'iso_ftr_option', 'iso_arr', 'heat_rate_call', 'ppa']) {
    assert.ok(hostProductModules.instrumentTypesByCode.has(code), `missing Power instrument type ${code}`);
    assert.ok(hostPositionModules.byInstrumentType.has(code), `missing Power position reader ${code}`);
  }
  assert.ok(hostPublicationModules.modules.some(m => m.id === 'power'));
  assert.ok(hostPositionModules.allowedReadOperations.includes('ppa/schedules/pivot'));
  assert.equal(hostPositionModules.isAllowedGetRead('iso/ftr/trades/11111111-2222-3333-4444-555555555555'), true);
  assert.equal(hostPositionModules.isAllowedGetRead('iso/ftr/trades/11111111-2222-3333-4444-555555555555?snapshotId=aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee'), true);
  assert.equal(hostPositionModules.isAllowedGetRead('iso/ftr/trades/not-a-uuid'), false);
  assert.ok(hostProductModules.isExtendedDeadlineRoute('ppa'));
  assert.ok(hostProductModules.isExtendedDeadlineRoute('ppa/book'));
  assert.ok(hostProductModules.pendingCommandPaths.has('heat-rate-calls/book'));
  assert.ok(hostProductModules.pendingCommandPaths.has('iso/ftr/book'));
  assert.ok(hostProductModules.pendingCommandPaths.has('iso/ftr/options/book'));
  assert.ok(hostProductModules.dashboardToolItems('power_tools').some(item => item.id === 'ppa'));
  assert.ok(hostProductModules.markNoteDescriptions.has('Congestion & acquisition sides'));
  assert.ok(hostProductModules.markNoteDescriptions.has('Option & acquisition sides'));
  assert.ok(hostProductModules.markNoteDescriptions.has('Linked auction clearing'));
  assert.ok(hostProductModules.markNoteDescriptions.has('Model value'));

  // Power unsupported assistant pages and reference sections composed through ProductModuleRegistry
  for (const page of ['rec_inventory', 'physical_power', 'iso_markets', 'iso_auctions', 'blotter_new_rec', 'blotter_new_ftr', 'blotter_operating_right', 'blotter_rec_forward', 'blotter_iso_ftr']) {
    assert.ok(reportedPages.includes(page), `missing Power assistant page ${page}`);
  }
  const names = { curve: c => c, table: t => t };
  const current = { mode: 'current', frameId: null, frameLabel: null };
  assert.deepEqual(pageReport({ page: 'rec-inventory' }), { panels: [{ panelId: 'main', kind: 'rec_inventory', selection: {} }], focusedPanelId: 'main' });
  assert.equal(lookingAt(pageReport({ page: 'rec-inventory' }), current, names).shows, 'Certificate inventory and standalone forwards. The assistant does not read this page.');
  assert.deepEqual(pageReport({ page: 'physical-power' }), { panels: [{ panelId: 'main', kind: 'physical_power', selection: {} }], focusedPanelId: 'main' });
  assert.equal(lookingAt(pageReport({ page: 'physical-power' }), current, names).shows, 'Operating facilities and supplied plans. The assistant does not read this page.');
  assert.deepEqual(pageReport({ page: 'iso-markets' }), { panels: [{ panelId: 'main', kind: 'iso_markets', selection: {} }], focusedPanelId: 'main' });
  assert.equal(lookingAt(pageReport({ page: 'iso-markets' }), current, names).page, 'ISO markets & nodes');
  assert.deepEqual(pageReport({ page: 'iso-auctions' }), { panels: [{ panelId: 'main', kind: 'iso_auctions', selection: {} }], focusedPanelId: 'main' });
  assert.equal(lookingAt(pageReport({ page: 'iso-auctions' }), current, names).page, 'ISO LMPs & auctions');

  const locationsGroup = referenceGroups.find(g => g.name === 'Locations & delivery');
  assert.ok(locationsGroup?.sections.some(s => s.value === 'iso_markets' && s.within === 'iso-markets'));

  const builtHtml = await readFile(new URL('../dist/index.html', import.meta.url), 'utf8');
  const builtCss = await readFile(new URL('../dist/app.css', import.meta.url), 'utf8');
  assert.equal(builtHtml.includes('<!-- module-pages -->'), false);
  assert.ok(builtHtml.includes('\n  <section id="rec-inventory-page"'), 'spliced Power page should align at 2-space indentation');
  assert.ok(builtHtml.includes('\n  <section id="iso-markets-page"'));
  assert.ok(builtHtml.includes('\n  <section id="ppa-page"'));
  assert.ok(builtHtml.includes('\n  <section id="ftr-obligation-page"'));
  assert.equal(builtCss.includes('/* module-styles */'), false);
  assert.ok(builtCss.includes('#ppa-page'));
});
