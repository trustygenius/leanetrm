import type { WebPositionModule } from '../../product-modules.js';
import type { Holding } from '../../desk-model.js';
import type { DetailRead } from '../../position-panel.js';
import type { PositionFact } from '../../position-facts.js';
import { readIsoFtrView } from '../../ftr-obligation-view.js';
import { readBookedPpaView, readPpaView } from '../../ppa-trade-view.js';

type Api = <T>(path: string, body?: unknown, signal?: AbortSignal) => Promise<T>;

// D570 Stage 1 Power position-detail readers (Blotter and detached position window).
export const powerPositionModule: WebPositionModule<DetailRead> = {
  id: 'power',
  instrumentTypes: ['heat_rate_call', 'iso_arr', 'iso_ftr_obligation', 'iso_ftr_option', 'iso_virtual', 'operating_right', 'ppa', 'rec_forward'],
  allowedReadOperations: [
    'physical/power-trades/get',
    'physical/power-trades/extrinsic',
    'physical/power-trades/valuation-policy/history',
    'physical/power-trades/battery/extrinsic',
    'physical/power-trades/battery/valuation-policy/history',
    'rec/trades/get',
    'ppa/schedules/pivot',
    'ppa/editor',
    'ppa/preview',
    'ppa/inspect',
  ],
  allowedGetReadPatterns: [/^iso\/ftr\/trades\/[0-9a-f-]{36}(?:\?snapshotId=[0-9a-f-]{36})?$/i],
  readPositionDetail(ctx) {
    const api = ctx.api as Api;
    const h = ctx.holding as Holding;
    switch (h.instrumentType) {
      case 'iso_ftr_obligation':
      case 'iso_ftr_option':
      case 'iso_arr':
      case 'iso_virtual':
        return readIsoFtrView(api, ctx.inspectionContext, h, {
          zone: ctx.zone!,
          ...(ctx.recorded ? { recorded: ctx.recorded } : {}),
          working: ctx.working ?? false,
          canAmend: ctx.canAmend ?? false,
        });
      case 'heat_rate_call':
        // Loaded on use: the heat-rate call view draws a data grid, which needs a browser document.
        return import('../../heat-rate-call-view.js').then(view => view.readHeatRateCallView(api, ctx.inspectionContext, h, ctx.openCurve));
      case 'operating_right':
      case 'rec_forward':
        return import('../../retained-side-trade-view.js').then(view => view.readRetainedSideTrade(api, ctx.inspectionContext, h, {
          recorded: ctx.recorded ?? (() => {}),
          working: ctx.working ? ctx.context : null,
        }));
      case 'ppa':
        return readPpaView(api, ctx.context, h, ctx.knownAt, ctx.manage ? () => ctx.manage!('ppa', h.tradeId) : undefined);
      default:
        return null;
    }
  },
  readBookedFactDetail(ctx) {
    const fact = ctx.fact as PositionFact;
    if (fact.instrumentType !== 'ppa') return null;
    return readBookedPpaView(ctx.api as Api, ctx.context, fact, ctx.knownAt, () => ctx.manage('ppa', fact.tradeId));
  },
};
