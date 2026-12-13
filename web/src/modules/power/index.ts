import type { AppModuleInstance, AppModuleServices, WebAppModule } from '../../product-modules.js';
import { setupFtrObligationTicket } from '../../ftr-obligation-view.js';
import { setupHeatRateCallTicket } from '../../heat-rate-call-ticket.js';
import { setupIsoAuctions, setupIsoMarkets } from '../../iso-markets-view.js';
import { setupPowerImports } from '../../power-imports-view.js';
import { setupPowerView } from '../../power-view.js';
import { setupPpa, type PpaReceipt } from '../../ppa-editor.js';
import { recContext } from '../../rec-inventory-model.js';
import { setupRecInventory } from '../../rec-inventory-view.js';
import { setupStructuredPower } from '../../structured-power-view.js';
import { setupTouProducts } from '../../tou-products.js';
import { createPowerLeaveGuard, openPpaEntry, recInventoryPageContext } from './navigation.js';

export { createPowerLeaveGuard, openPpaEntry, recInventoryPageContext };

// D570 Stage 1 Power main-window application module.
export const powerAppModule: WebAppModule = {
  id: 'power',
  setup(s: AppModuleServices): AppModuleInstance {
    const deliveryPrices = setupPowerImports({ zone: s.zone, api: s.api, act: s.act, busy: s.busy, instant: s.instant });
    const ftrTicket = setupFtrObligationTicket({
      api: s.api,
      source: () => ({ snapshotId: s.frame().id }),
      historical: () => s.contextDirty() || !!s.historicalContext(),
      actor: s.actor,
      zone: s.zone,
      onBooked: s.ticketBooked,
    });
    const tollTicket = setupHeatRateCallTicket({
      api: s.api,
      facilityActivity: s.facilityActivity,
      source: () => ({ snapshotId: s.frame().id }),
      historical: () => s.contextDirty() || !!s.historicalContext(),
      actor: s.actor,
      onBooked: s.ticketBooked,
    });
    const ppa = setupPpa({
      api: s.api,
      act: s.act,
      busy: s.busy,
      zone: s.zone,
      actor: s.actor,
      can: s.can,
      historical: () => s.contextDirty() || !!s.historicalContext(),
      onBooked: (receipt: PpaReceipt) => s.bookedReleased(receipt),
    });
    const power = setupPowerView({
      api: s.api,
      act: s.act,
      zone: s.zone,
      name: s.curveName,
      source: () => {
        if (s.contextDirty()) throw Error('Apply the changed market context first.');
        const f = s.frame();
        return { snapshotId: f.id, curve: s.currentCurve(), name: s.instant(f.at) };
      },
    });
    const touProducts = setupTouProducts(s.act, s.api, s.busy, s.zone, async () => {
      power.reset();
      if (s.select('snapshot').value) await power.load();
    });
    const recInventory = setupRecInventory(s.$('rec-inventory-page'), {
      api: s.api,
      act: s.act,
      zone: s.zone,
      busy: s.busy,
      identity: s.identity,
      context: () => {
        if (s.contextDirty()) throw Error('Apply the changed inventory context first.');
        return recContext(
          s.$<HTMLInputElement>('date-context-on').value,
          s.historicalContext() ? 'retained' : 'current',
          s.historicalContext() ?? null,
        );
      },
      inventoryAvailable: () => s.can('ReadRecInventory'),
      changed: s.syncUnloadQuestion,
      trading: {
        snapshots: () => s.frames().map(f => ({ id: f.id, label: s.instant(f.at) })),
        context: snapshotId => ({
          snapshotId,
          convention: 'rec_forward_v1',
          knowledgeMode: s.historicalContext() ? 'retained' : 'current',
          ...(s.historicalContext() ? s.retainedKnowledge(s.historicalContext()!) : {}),
        }),
        booked: s.ticketBooked,
        openTrade: async (id, revision) => {
          if (s.busy() || !(await s.mayLeave('page'))) return;
          await s.act(async () => {
            await s.openTradeInBlotter(id, 'rec_forward', revision);
          });
        },
      },
    });
    const isoMarkets = setupIsoMarkets(s.$('iso-markets-page'), {
      api: s.api,
      zone: s.zone,
      busy: s.busy,
      snapshotId: () => {
        if (s.contextDirty()) throw Error('Apply the changed header context before reading ISO markets.');
        return s.select('snapshot').value;
      },
    });
    const isoAuctions = setupIsoAuctions(s.$('iso-auctions-page'), {
      api: s.api,
      zone: s.zone,
      busy: s.busy,
      snapshotId: () => {
        if (s.contextDirty()) throw Error('Apply the changed header context before reading ISO LMPs and auctions.');
        return s.select('snapshot').value;
      },
    });
    const recPrompt = document.createElement('div');
    recPrompt.className = 'side-panel-prompt';
    recPrompt.hidden = true;
    s.$('rec-inventory-page').prepend(recPrompt);

    const structuredPower = setupStructuredPower(s.$('physical-power-page'), {
      api: s.api,
      act: s.act,
      facilityActivity: s.facilityActivity,
      zone: s.zone,
      busy: s.busy,
      source: () => {
        if (s.contextDirty()) throw Error('Apply the changed market context first.');
        return { snapshotId: s.frame().id, contextKey: JSON.stringify([s.frame().id, s.historicalContext()]) };
      },
      identity: s.identity,
      trading: {
        available: () => s.can('ReadTrades'),
        canHedge: () => s.can('RunScenario'),
        extrinsicContext: () => {
          if (s.contextDirty()) throw Error('Apply the changed market context first.');
          const retained = s.historicalContext();
          const readContext = {
            snapshotId: s.frame().id,
            convention: 'trading_workspace_v1',
            knowledgeMode: retained ? 'retained' : 'current',
            ...(retained ? s.retainedKnowledge(retained) : {}),
          };
          return { readContext, workingContext: retained ? null : readContext };
        },
        openTrade: async (tradeId, revision) => {
          if (s.busy() || !(await s.mayLeave('page'))) return;
          await s.act(async () => {
            await s.openTradeInBlotter(tradeId, 'operating_right', revision);
          });
        },
      },
    });
    const physicalPrompt = document.createElement('div');
    physicalPrompt.id = 'physical-power-page-prompt';
    physicalPrompt.className = 'side-panel-prompt';
    physicalPrompt.hidden = true;
    s.$('physical-power-page').prepend(physicalPrompt);
    s.$('physical-power-page').addEventListener('input', () => s.syncUnloadQuestion());
    s.$('physical-power-page').addEventListener('change', () => s.syncUnloadQuestion());

    const recForward = recInventory.forward!;
    const mayLeaveGuard = createPowerLeaveGuard({ $: s.$, askInPanel: s.askInPanel, recInventory, structuredPower });

    async function loadPowerPage({ refreshProducts }: { refreshProducts: boolean }) {
      power.reset();
      const historical = !!s.historicalContext();
      s.$('power-historical').hidden = !historical;
      for (const id of ['power-products-card', 'power-check-card']) s.$(id).hidden = historical;
      if (historical) {
        touProducts.reset();
        return;
      }
      if (refreshProducts) await touProducts.load();
      if (s.select('snapshot').value) await power.load();
    }

    const titles: Record<string, string> = {
      ppa: 'PPA bookings',
      'rec-inventory': 'REC inventory',
      'iso-markets': 'ISO markets & nodes',
      'iso-auctions': 'ISO LMPs & auctions',
      'physical-power': 'Operating facilities',
      delivery: 'Delivery prices',
      power: 'Power TOUs',
    };

    const statuses: Record<string, string> = {
      'rec-inventory': 'REC inventory · exact certificate serials and supplied evidence.',
      'iso-markets': 'ISO markets & nodes · sealed market contracts, versioned network models and pricing nodes.',
      'iso-auctions': 'ISO LMPs & auctions · multi-component interval prices, spreads and clearing marks.',
      'physical-power': 'Operating facilities · exact saved parameters and supplied-plan pricing.',
      delivery: 'Delivery prices · selected delivery dates and knowledge cutoff.',
      ppa: 'PPA bookings · exact selected inputs and certified knowledge.',
    };

    return {
      id: 'power',
      pageElementIds: ['rec-inventory-page', 'iso-markets-page', 'iso-auctions-page', 'physical-power-page', 'delivery-page', 'ftr-obligation-page', 'ppa-page', 'power-page'],
      readsContextPages: ['rec-inventory', 'iso-markets', 'iso-auctions', 'physical-power', 'delivery', 'power'],
      navButtonPages: ['physical-power', 'rec-inventory', 'iso-auctions', 'delivery'],
      schedulingEntryPages: ['rec-inventory'],
      tickets: {
        rec: {
          root: recForward.root,
          begin: () => recForward.begin(s.frame().id),
          inspect: async (id, selection) => {
            if (!selection) throw Error('Select the exact REC trade revision.');
            await recForward.inspect(s.frame().id, id, selection.revision);
          },
          reset: recForward.reset,
          unsaved: recForward.unsaved,
          pending: recForward.unconfirmed,
          sync: recForward.sync,
        },
        ftr: ftrTicket,
        ppa: {
          root: s.$('ppa-page'),
          begin: () => ppa.begin(s.frame().at),
          inspect: id => ppa.inspect(s.frame().at, id),
          reset: ppa.reset,
          unsaved: ppa.unsaved,
          pending: ppa.pending,
          sync: ppa.sync,
        },
        toll: tollTicket,
      },
      pageTitle: page => titles[page],
      pageStatus: page => statuses[page],
      contextDateHelp: page =>
        page === 'rec-inventory'
          ? 'The header pins retained historical context. Under working data, use the local REC inventory business date; certificate forwards select a separate financial close.'
          : undefined,
      showsDate: page => (page === 'ppa' || page === 'delivery' ? false : undefined),
      usesBusinessDate: page => (page === 'rec-inventory' ? true : undefined),
      skipsCloseCheck: page => page === 'rec-inventory',
      assistantUnavailable: page => page === 'iso-markets' || page === 'iso-auctions',
      async showPage(page) {
        switch (page) {
          case 'ppa':
            await openPpaEntry(s.setPage, s.enterBlotterEntry, s.openBlotterProduct);
            return true;
          case 'rec-inventory':
            await s.setPage('rec-inventory');
            await recInventory.load();
            return true;
          case 'iso-markets':
            await s.setPage('iso-markets');
            await isoMarkets.load();
            return true;
          case 'iso-auctions':
            await s.setPage('iso-auctions');
            await isoAuctions.load();
            return true;
          case 'physical-power':
            await s.setPage('physical-power');
            await structuredPower.load();
            return true;
          case 'delivery':
            await s.setPage('delivery');
            await deliveryPrices.load();
            return true;
          case 'power':
            await s.setPage('power');
            await loadPowerPage({ refreshProducts: true });
            return true;
          default:
            return false;
        }
      },
      async loadSelectedClose(page, hasSnapshot) {
        if (page === 'rec-inventory') {
          await recInventory.load();
          return true;
        }
        if (!hasSnapshot) return false;
        if (page === 'iso-markets') {
          await isoMarkets.load();
          return true;
        }
        if (page === 'iso-auctions') {
          await isoAuctions.load();
          return true;
        }
        if (page === 'physical-power') {
          await structuredPower.load();
          return true;
        }
        if (page === 'power') {
          await loadPowerPage({ refreshProducts: false });
          return true;
        }
        return false;
      },
      async loadContextPage(page) {
        if (page === 'rec-inventory') {
          await recInventory.load();
          return true;
        }
        if (page === 'iso-markets') {
          await isoMarkets.load();
          return true;
        }
        if (page === 'iso-auctions') {
          await isoAuctions.load();
          return true;
        }
        if (page === 'power') {
          await loadPowerPage({ refreshProducts: false });
          return true;
        }
        return false;
      },
      async loadCurrentInputsPage(page, wasHistorical) {
        if (page === 'rec-inventory') {
          await recInventory.load();
          return true;
        }
        if (page === 'power') {
          await loadPowerPage({ refreshProducts: wasHistorical });
          return true;
        }
        return false;
      },
      onLeavePage(fromPage, toPage) {
        if (fromPage === 'iso-markets' && toPage !== 'iso-markets') isoMarkets.leave();
        if (fromPage === 'iso-auctions' && toPage !== 'iso-auctions') isoAuctions.leave();
      },
      syncControls() {
        recInventory.sync();
        structuredPower.sync();
        deliveryPrices.sync();
        ppa.sync();
      },
      closeChanged() {
        recInventory.reset();
        isoMarkets.reset();
        isoAuctions.reset();
        structuredPower.contextChanged();
      },
      dirtyContext() {
        recInventory.reset();
        isoMarkets.reset();
        isoAuctions.reset();
        structuredPower.contextChanged();
        touProducts.reset();
        deliveryPrices.reset();
        ppa.reset();
        power.reset();
      },
      applyContextReset() {
        recInventory.reset();
        isoMarkets.reset();
        isoAuctions.reset();
        structuredPower.contextChanged();
      },
      currentInputsReset() {
        recInventory.reset();
        isoMarkets.reset();
        isoAuctions.reset();
        structuredPower.contextChanged();
        ppa.reset();
        power.reset();
      },
      retainedLookupReset() {
        power.reset();
      },
      resetAll(hidePage) {
        recInventory.reset();
        hidePage('rec-inventory-page');
        isoMarkets.reset();
        hidePage('iso-markets-page');
        isoAuctions.reset();
        hidePage('iso-auctions-page');
        structuredPower.reset();
        hidePage('physical-power-page');
        deliveryPrices.reset();
        hidePage('delivery-page');
        ppa.reset();
        hidePage('ppa-page');
        power.reset();
        hidePage('power-page');
        touProducts.reset();
      },
      refreshDisplay(hasNavigation) {
        if (hasNavigation) power.refresh();
        touProducts.refresh();
        deliveryPrices.refresh();
        recInventory.refresh();
        ppa.refresh();
        isoMarkets.refresh();
        isoAuctions.refresh();
      },
      pageState(page) {
        switch (page) {
          case 'power':
            return { page, frame: !!s.select('snapshot').value };
          case 'rec-inventory': {
            const businessDate = recInventory.businessDate();
            return { page, ...(businessDate ? { businessDate } : {}) };
          }
          case 'physical-power':
            return { page };
          case 'ppa':
            return { page, ...ppa.shown() };
          case 'delivery':
            return { page, assistant: deliveryPrices.assistant() };
          default:
            return undefined;
        }
      },
      pageContext(page, input) {
        if (page === 'rec-inventory') return recInventoryPageContext(recInventory.businessDate(), input);
        return undefined;
      },
      unsaved(page) {
        switch (page) {
          case 'rec-inventory':
            return recInventory.unsaved();
          case 'physical-power':
            return structuredPower.unsaved();
          case 'ppa':
            return ppa.unsaved();
          default:
            return undefined;
        }
      },
      holdsEdits(page) {
        return (page === 'rec-inventory' && recInventory.unsaved()) || (page === 'physical-power' && structuredPower.unsaved());
      },
      hasUnloadHold() {
        return recInventory.unsaved() || structuredPower.unsaved();
      },
      mayLeave: mayLeaveGuard,
    };
  },
};
