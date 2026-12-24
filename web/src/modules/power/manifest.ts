import type { WebProductModule } from '../../product-modules.js';
import { ppaPageNames } from '../../ppa-side-label.js';

// D570 Stage 1 Power web module metadata manifest (pure data/presentation rules, zero heavy view imports).
const isZeroDecimal = (value: string) => /^-?0+(?:\.0+)?(?:\/\d+)?$/.test(value);

export const powerWebModule: WebProductModule = {
  id: 'power',
  instrumentTypes: [
    {
      code: 'operating_right',
      measure: 'presentValue',
      label: 'PV',
      pill: 'RIGHT',
      plural: 'Operating rights',
      price: 'fixedPrice',
      priceLabel: 'Side',
      tileKey: 'operatingPv',
      measureGroups: {
        primary: 'operating_contractual_present_value',
        variants: [
          { code: 'thermal_toll_extrinsic_present_value', label: 'Extrinsic PV', tileKey: 'operatingExtrinsicPv', tileLabel: 'Thermal toll extrinsic PV' },
          { code: 'battery_extrinsic_present_value', label: 'Battery extrinsic PV', tileKey: 'batteryExtrinsicPv', tileLabel: 'Battery extrinsic PV' },
        ],
      },
      tileLabel: 'Operating-right PV',
      tileOrder: 10,
      stripOrder: 130,
      pvChartOrder: 60,
      describeHolding(h) {
        if (!h.sideSchedules) throw Error('The booked product requires its registered independent Side schedules.');
        return {
          side: 'Independent sides',
          exposure: null,
          suppressPriceUnit: true,
          quantityNote: h.quantity === null ? 'By side' : null,
          priceNote: 'By side',
          markNote: h.measure === 'thermal_toll_extrinsic_present_value' || h.measure === 'battery_extrinsic_present_value'
            ? 'Extrinsic model' : 'Independent side schedules',
        };
      },
    },
    {
      code: 'rec_forward',
      measure: 'presentValue',
      label: 'PV',
      pill: 'REC',
      plural: 'REC forwards',
      price: 'fixedPrice',
      priceLabel: 'Side',
      tileKey: 'recPv',
      tileLabel: 'REC forward PV',
      tileOrder: 20,
      stripOrder: 140,
      pvChartOrder: 70,
      describeHolding(h) {
        if (!h.sideSchedules) throw Error('The booked product requires its registered independent Side schedules.');
        return {
          side: 'Independent sides',
          exposure: null,
          suppressPriceUnit: true,
          quantityNote: h.quantity === null ? 'By side' : null,
          priceNote: 'By side',
          markNote: 'Independent side schedules',
        };
      },
    },
    {
      code: 'iso_ftr_obligation',
      measure: 'presentValue',
      label: 'PV',
      pill: 'FTR',
      plural: 'ISO FTR/CRR obligations',
      price: 'fixedPrice',
      priceLabel: 'Fixed',
      tileKey: 'isoFtrPv',
      tileLabel: 'ISO FTR/CRR PV',
      tileOrder: 22,
      stripOrder: 142,
      describeHolding(h) {
        if (h.contractIdentityKind !== 'iso_ftr_obligation' || h.measure !== 'iso_ftr_contractual_present_value' || h.quantity === null) {
          throw Error('The ISO FTR/CRR obligation must retain its MW quantity and value measure.');
        }
        return {
          side: h.direction === 'sell' ? 'Sold obligation' : 'Long obligation',
          exposure: h.direction === 'sell' ? 'short' : 'long',
          quantityNote: null,
          priceNote: null,
          markNote: 'Congestion & acquisition sides',
        };
      },
    },
    {
      code: 'iso_ftr_option',
      measure: 'presentValue',
      label: 'PV',
      pill: 'FTR OPT',
      plural: 'ISO FTR/CRR options',
      price: 'fixedPrice',
      priceLabel: 'Fixed',
      tileKey: 'isoFtrOptionPv',
      tileLabel: 'ISO FTR/CRR option PV',
      tileOrder: 24,
      stripOrder: 144,
      describeHolding(h) {
        if (h.contractIdentityKind !== 'iso_ftr_option' || h.measure !== 'iso_ftr_option_contractual_present_value' || h.quantity === null) {
          throw Error('The ISO FTR/CRR option must retain its MW quantity and value measure.');
        }
        return {
          side: h.direction === 'sell' ? 'Sold option' : 'Long option',
          exposure: h.direction === 'sell' ? 'short' : 'long',
          quantityNote: null,
          priceNote: null,
          markNote: 'Option & acquisition sides',
        };
      },
    },
    {
      code: 'iso_arr',
      measure: 'presentValue',
      label: 'PV',
      pill: 'ARR',
      plural: 'ISO ARRs',
      price: 'fixedPrice',
      priceLabel: 'Side',
      tileKey: 'isoArrPv',
      tileLabel: 'ISO ARR PV',
      tileOrder: 26,
      stripOrder: 146,
      describeHolding(h) {
        if (h.contractIdentityKind !== 'iso_arr' || h.measure !== 'iso_arr_contractual_present_value' || h.quantity === null) {
          throw Error('The ISO ARR position must retain its remaining cash ARR MW and value measure.');
        }
        const zero = isZeroDecimal(String(h.quantity));
        return {
          side: zero ? 'Converted ARR' : 'Cash ARR',
          exposure: zero ? 'flat' : 'long',
          suppressPriceUnit: true,
          quantityNote: null,
          priceNote: null,
          markNote: 'Linked auction clearing',
        };
      },
    },
    {
      code: 'iso_virtual',
      measure: 'presentValue',
      label: 'DART P&L',
      pill: 'VIRTUAL',
      plural: 'ISO virtuals & UTC',
      price: 'fixedPrice',
      priceLabel: 'Side',
      tileKey: 'isoVirtualPv',
      tileLabel: 'ISO virtual DART P&L',
      tileOrder: 27,
      stripOrder: 147,
      describeHolding(h) {
        if (h.contractIdentityKind !== 'iso_virtual' || h.measure !== 'iso_virtual_dart_present_value' || h.quantity === null) {
          throw Error('The ISO virtual position must retain its cleared MWh and DART value measure.');
        }
        return {
          side: h.direction === 'sell' ? 'Virtual supply (INC)' : 'Virtual demand / path',
          exposure: h.direction === 'sell' ? 'short' : 'long',
          suppressPriceUnit: true,
          quantityNote: null,
          priceNote: 'By side',
          markNote: 'DA cleared & RT floating',
        };
      },
    },
    {
      code: 'iso_generation',
      measure: 'presentValue',
      label: 'PV',
      pill: 'GEN',
      plural: 'ISO generation positions',
      price: 'fixedPrice',
      priceLabel: 'Side',
      tileKey: 'isoGenerationPv',
      tileLabel: 'Unpaid generation revenue',
      tileOrder: 28,
      stripOrder: 148,
      describeHolding(h) {
        if (h.contractIdentityKind !== 'iso_generation' || h.measure !== 'iso_generation_present_value' || h.quantity !== '1') {
          throw Error('Generation requires one whole position and its unpaid revenue measure.');
        }
        return {
          side: 'Generation',
          exposure: null,
          suppressPriceUnit: true,
          priceNote: 'By side',
          markNote: 'Day-ahead awards and real-time deviations',
        };
      },
    },
    {
      code: 'heat_rate_call',
      measure: 'presentValue',
      label: 'PV',
      pill: 'TOLL',
      plural: 'Heat-rate call options',
      price: 'fixedPrice',
      priceLabel: 'Strike',
      tileKey: 'heatRateCallPv',
      tileLabel: 'Heat-rate call option PV',
      tileOrder: 30,
      stripOrder: 150,
      pvChartOrder: 80,
      describeHolding(h) {
        if (
          h.contractIdentityKind !== 'heat_rate_call' ||
          h.measure !== 'heat_rate_call_present_value' ||
          h.quantity === null ||
          !['buy', 'sell'].includes(String(h.direction ?? ''))
        ) {
          throw Error('The heat-rate call option must retain its capacity, side and value measure.');
        }
        return {
          side: h.direction === 'buy' ? 'Bought call' : 'Written call',
          exposure: h.direction === 'buy' ? 'long' : 'short',
          suppressPriceUnit: !h.priceUnitLabel,
          quantityNote: null,
          priceNote: null,
          markNote: 'Model value',
        };
      },
    },
    {
      code: 'ppa',
      measure: 'presentValue',
      label: 'Value excl. overdue',
      pill: 'PPA',
      plural: 'PPAs',
      price: 'fixedPrice',
      priceLabel: 'Side',
      tileKey: 'ppaValue',
      tileLabel: 'PPA value excluding overdue cash',
      tileOrder: 60,
      stripOrder: 40,
      pvChartOrder: 30,
      suppressExportPriceUnit: true,
      amendRefusal: 'PPA amendments and terminations are made in PPA bookings.',
      positionSummaryFacts(h, formats) {
        if (h.unavailableReason !== null) return [];
        const complete = h.completePv === null ? 'Unavailable while cash is overdue' : formats.money(String(h.completePv ?? h.presentValue));
        return [
          { label: 'Complete PV', text: complete, unit: String(h.currency) },
          { label: 'Overdue known', text: formats.money(String(h.overdueKnown)), unit: String(h.currency) },
          { label: 'Overdue estimated', text: formats.money(String(h.overdueEstimated)), unit: String(h.currency) },
        ];
      },
      describeHolding(h) {
        if (h.contractIdentityKind !== 'ppa_instrument' || h.measure !== 'ppa_value_excluding_overdue') {
          throw Error('The Blotter returned a PPA without its valuation measure.');
        }
        return {
          side: 'Multi-side',
          exposure: null,
          suppressPriceUnit: true,
          quantityNote: h.quantity === null ? 'By period' : null,
          priceNote: 'By side',
          markNote: 'Independent side schedules',
        };
      },
    },
  ],
  markNoteDescriptions: {
    'Day-ahead awards and real-time deviations': 'Unpaid energy revenue at the settlement node. Only open deviations use a forward price.',
    'Congestion & acquisition sides': 'Valued from its nodal or path congestion sides and acquisition cash schedule: no single curve price is its mark.',
    'Option & acquisition sides': 'Valued from its non-negative congestion option side (Bachelier, MTA, or ERCOT §7.9.1.2 derated) and acquisition cash schedule.',
    'Linked auction clearing': 'Valued from the linked ISO FTR auction clearing price applied to remaining unconverted cash ARR MW.',
    'DA cleared & RT floating': 'Valued across the operating-day 23h/24h/25h cleared day-ahead strip against settled RT actuals and explicit intraday marks.',
    'Model value': 'Valued by its option model from both forward curves and its volatility and correlation marks: no one market price is its mark.',
  },
  newTradeProducts: [
    {
      key: 'ppa',
      name: 'PPA',
      groupId: 'power',
      order: 10,
      modeLabel: 'New PPA',
      about: 'power delivery and cash components on independent schedules',
      loading: 'Loading PPA choices…',
      popoutLabel: 'PPA',
      ticketKey: 'ppa',
      assistantEntryPage: {
        pageId: 'blotter_new_ppa',
        title: 'New trade',
        shows: 'A new PPA is being entered. The assistant does not read a trade being entered.',
      },
    },
    {
      key: 'rec',
      name: 'REC forward',
      groupId: 'power',
      order: 20,
      modeLabel: 'New REC forward',
      about: 'qualified certificates with exact generation vintage, independent physical market value and consideration',
      loading: 'Loading qualified REC choices…',
      popoutLabel: 'REC forward',
      ticketKey: 'rec',
      assistantEntryPage: {
        pageId: 'blotter_new_rec',
        title: 'New trade',
        shows: 'A qualified REC forward is being entered. The assistant does not read a trade being entered.',
        emptySelection: true,
      },
    },
    {
      key: 'ftr',
      name: 'ISO FTR/CRR obligation',
      groupId: 'power',
      order: 30,
      modeLabel: 'New ISO FTR/CRR obligation',
      about: 'ISO financial transmission right (FTR/CRR/TCR/TCC) obligation on independent nodal or corridor congestion sides and an acquisition payment schedule',
      loading: 'Loading ISO FTR/CRR choices…',
      ticketKey: 'ftr',
      assistantEntryPage: {
        pageId: 'blotter_new_ftr',
        title: 'New trade',
        shows: 'A new ISO FTR/CRR obligation is being entered. The assistant does not read a trade being entered.',
        emptySelection: true,
      },
    },
    {
      key: 'toll',
      name: 'Heat-rate call option',
      groupId: 'structured',
      order: 20,
      modeLabel: 'New heat-rate call option',
      about: 'a cash-settled daily option on power against fuel at the contractual heat rate',
      loading: 'Loading the option choices…',
      ticketKey: 'toll',
      assistantEntryPage: {
        pageId: 'blotter_new_heat_rate_call',
        title: 'New trade',
        shows: 'A new heat-rate call option is being entered. The assistant does not read a trade being entered.',
      },
    },
  ],
  newTradeLinks: [
    {
      id: 'operating-right',
      name: 'Operating right',
      about: 'Thermal toll, battery or solar output right · entered on Operating facilities',
      page: 'physical-power',
      groupId: 'structured',
      order: 10,
    },
  ],
  pageNames: ppaPageNames,
  navigationPages: [
    {
      page: 'ppa',
      groupId: 'trading',
      openedOnly: true,
      permissions: ['ReadMarketData', 'ReadTrades'],
    },
  ],
  assistantPages: [
    {
      webPage: 'ppa',
      reportPage: 'ppa',
      name: 'PPA bookings',
      unopened: true,
      buildReport(state, noBlotter) {
        const trade = state.trade as { tradeId: string; revision: number } | null;
        const book = state.book as string | null;
        return {
          kind: 'ppa',
          selection: trade
            ? { view: 'trade', ...noBlotter, bookIds: null, tradeId: trade.tradeId, instrumentType: 'ppa', revision: trade.revision }
            : { view: 'ppa_book', ...noBlotter, bookIds: book ? [book] : [], tradeId: null, instrumentType: null, revision: null },
        };
      },
      shows(panel) {
        const s = panel.selection;
        return `${s.view === 'trade' ? `Inspected PPA trade, revision ${s.revision}` : (s.bookIds as string[]).length ? 'PPA trades of the selected book' : 'No PPA trades are listed yet: load a book’s PPA trades to ask about them'}. Read at the As of date and knowledge cutoff of the context below, not this page’s own.`;
      },
      isNamed(panel) {
        return !(panel.selection.view === 'ppa_book' && !(panel.selection.bookIds as string[]).length);
      },
    },
    {
      reportPage: 'blotter_operating_right',
      name: 'Blotter',
      blotterTradeInstrumentTypes: ['operating_right'],
      shows: () => 'A saved operating right is open. The assistant does not read this trade.',
    },
    {
      reportPage: 'blotter_rec_forward',
      name: 'Blotter',
      blotterTradeInstrumentTypes: ['rec_forward'],
      shows: () => 'A saved REC forward is open. The assistant does not read this trade.',
    },
    {
      reportPage: 'blotter_iso_ftr',
      name: 'Blotter',
      blotterTradeInstrumentTypes: ['iso_ftr_obligation', 'iso_ftr_option', 'iso_arr', 'iso_virtual'],
      shows: () => 'A saved ISO FTR/CRR obligation is open. The assistant does not read this trade.',
    },
    {
      webPage: 'rec-inventory',
      reportPage: 'rec_inventory',
      name: 'REC inventory',
      shows: () => 'Certificate inventory and standalone forwards. The assistant does not read this page.',
    },
    {
      webPage: 'physical-power',
      reportPage: 'physical_power',
      name: 'Operating facilities',
      shows: () => 'Operating facilities and supplied plans. The assistant does not read this page.',
    },
    {
      webPage: 'iso-markets',
      reportPage: 'iso_markets',
      name: 'ISO markets & nodes',
    },
    {
      webPage: 'iso-auctions',
      reportPage: 'iso_auctions',
      name: 'ISO LMPs & auctions',
    },
  ],
  referenceSections: [
    {
      groupName: 'Locations & delivery',
      value: 'iso_markets',
      name: 'ISO markets',
      consumer: 'Used by ISO topology, pricing-node remaps, multi-component LMP validation and auction clearing normalization.',
      within: 'iso-markets',
    },
  ],
  dashboardToolGroups: [
    {
      kind: 'power_tools',
      items: [
        { id: 'market', name: 'Curves & prices', description: 'Power curves in the shared market workspace' },
        { id: 'delivery', name: 'Delivery prices', description: 'Prices for explicit delivery periods' },
        { id: 'interval-series', name: 'Interval data', description: 'Meter and interval observations' },
        { id: 'interval-curves', name: 'Interval curves', description: 'Shapes and interval pricing' },
        { id: 'power', name: 'Power TOUs', description: 'Time-of-use products and calendars' },
        { id: 'ppa', name: 'PPA bookings', description: 'Physical power agreements' },
        { id: 'physical-power', name: 'Operating facilities', description: 'Generation, storage and operating plans' },
        { id: 'rec-inventory', name: 'REC inventory', description: 'Renewable certificate holdings' },
      ],
    },
  ],
  retainedSideTrades: [
    {
      instrumentType: 'operating_right',
      convention: 'trading_workspace_v1',
      path: 'physical/power-trades/get',
      includeSnapshotAndBinding: true,
      expectBindingAsInstrument: true,
      termsTitle: 'Operating-right contract',
      datasetKey: 'operatingSideComposition',
    },
    {
      instrumentType: 'rec_forward',
      convention: 'rec_forward_v1',
      path: 'rec/trades/get',
      includeSnapshotAndBinding: false,
      expectBindingAsInstrument: false,
      termsTitle: 'REC forward contract',
      datasetKey: 'recSideComposition',
    },
  ],
  extendedDeadlineRoutes: [{ exact: 'ppa', prefix: 'ppa/' }],
  apiRefusalPrefixes: [
    {
      prefix: 'ppa/',
      format: (error, requestRefusal) => requestRefusal(error),
      includeDetails: true,
    },
  ],
  pendingCommandPaths: ['heat-rate-calls/book', 'iso/ftr/book', 'iso/ftr/options/book', 'iso/virtuals/book'],
};
