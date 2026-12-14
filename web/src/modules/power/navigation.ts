import type { AppModulePageContextInput, AppModuleServices } from '../../product-modules.js';

// Pure navigation, context, and unsaved-leave helpers for the Power web module (zero DOM/vendor imports).

// PPA entry navigation: always awaits live-pause / page readiness before entering the ticket.
export async function openPpaEntry(
  setPage: (next: string) => Promise<void>,
  enterEntry: () => Promise<void>,
  openProduct: (product: string) => Promise<unknown>,
): Promise<void> {
  await setPage('futures');
  await enterEntry();
  await openProduct('ppa');
}

// REC inventory page context (no invented business date or close before inventory loads).
export function recInventoryPageContext(
  businessDate: string | null,
  input: AppModulePageContextInput,
): Record<string, unknown> {
  if (!input.view) {
    return { mode: 'current', ...(businessDate ? { businessDate } : {}), frameId: null, frameLabel: null };
  }
  return {
    mode: 'retained',
    contextId: input.view.contextId!,
    effectiveOn: input.view.effectiveOn,
    knownAtLabel: input.instant(input.view.knownAt!),
    frameId: null,
    frameLabel: null,
  };
}

// Power workspace unsaved-leave confirmation on physical-power and rec-inventory pages.
export function createPowerLeaveGuard(deps: {
  $: <T extends HTMLElement = HTMLElement>(id: string) => T;
  askInPanel: AppModuleServices['askInPanel'];
  recInventory: { unsaved: () => boolean; reset: () => void };
  structuredPower: { unsaved: () => boolean; contextChanged: () => void };
}) {
  let physicalLeaving: Promise<boolean> | undefined;
  let recLeaving: Promise<boolean> | undefined;
  return (page: string, move: string, modal?: HTMLDialogElement): Promise<boolean> | undefined => {
    if (page === 'rec-inventory' && move !== 'keeps' && move !== 'follows' && deps.recInventory.unsaved()) {
      if (modal?.open) modal.close();
      return (recLeaving ??= deps
        .askInPanel(deps.$('rec-inventory-page'), {
          text: 'Leaving discards unsaved certificate evidence fields. Outstanding commands remain with the original account for recovery.',
          keep: 'Keep editing',
          go: 'Leave page',
        })(new AbortController().signal)
        .then(going => {
          if (going) deps.recInventory.reset();
          return going;
        })
        .finally(() => {
          recLeaving = undefined;
        }));
    }
    if (page === 'physical-power' && move !== 'keeps' && move !== 'follows' && deps.structuredPower.unsaved()) {
      if (modal?.open) modal.close();
      return (physicalLeaving ??= deps
        .askInPanel(deps.$('physical-power-page'), {
          text: 'Leaving discards unsaved facility and plan edits. Outstanding save requests remain available for recovery.',
          keep: 'Keep editing',
          go: 'Leave page',
        })(new AbortController().signal)
        .then(going => {
          if (going) deps.structuredPower.contextChanged();
          return going;
        })
        .finally(() => {
          physicalLeaving = undefined;
        }));
    }
    return undefined;
  };
}
