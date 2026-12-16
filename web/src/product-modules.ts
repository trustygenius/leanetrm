// D570 Core Web Product-Module Registry & Contribution Contracts.
// Pure presentation metadata and narrow host-composition registries:
// no business calculations, no heavy view imports, canonical deterministic ordering.

export type InstrumentGroupId = 'financial' | 'power' | 'gas-lng' | 'oil-liquids' | 'structured';
export type NavigationGroupId = 'overview' | 'trading' | 'markets' | 'risk' | 'scheduling' | 'settlements' | 'reference' | 'administration';
export type DeskPriceField = 'executionPrice' | 'fixedPrice' | 'premium';
export type DeskPriceLabel = 'Executed' | 'Fixed' | 'Side' | 'Fee' | 'Premium' | 'Strike' | 'Rate';

export type HoldingDescription = {
  side: string;
  exposure: 'long' | 'short' | 'flat' | null;
  mark?: string | null;
  suppressPriceUnit?: boolean;
  quantityNote?: string | null;
  priceNote?: string | null;
  markNote?: string | null;
};

export type PositionFactEntry = { label: string; text: string; unit: string | null };

export type InstrumentTypeSpec = {
  code: string;
  measure: 'presentValue' | 'executionPnl';
  label: string;
  pill: string;
  plural: string;
  price: DeskPriceField;
  priceLabel: DeskPriceLabel;
  tileKey: string;
  tileLabel: string;
  tileOrder: number;
  stripOrder?: number;
  pvChartOrder?: number;
  measureGroups?: {
    primary: string;
    variants: readonly { code: string; label: string; tileKey: string; tileLabel: string }[];
  };
  suppressExportPriceUnit?: boolean;
  amendRefusal?: string;
  positionSummaryFacts?: (holding: Record<string, unknown>, formats: { money: (value: string) => string }) => PositionFactEntry[];
  describeHolding: (holding: Record<string, unknown>) => HoldingDescription;
};

export type AssistantEntryPageSpec = {
  pageId: string;
  title: string;
  shows: string;
  emptySelection?: boolean;
};

export type NewTradeProductSpec = {
  key: string;
  name: string;
  groupId: InstrumentGroupId;
  order: number;
  modeLabel: string;
  about: string;
  loading: string;
  popoutLabel?: string;
  ticketKey?: string;
  assistantEntryPage?: AssistantEntryPageSpec;
};

export type NewTradeLinkSpec = {
  id: string;
  name: string;
  about: string;
  page: string;
  groupId: InstrumentGroupId;
  order: number;
};

export type NavigationPageSpec = {
  page: string;
  groupId: NavigationGroupId;
  openedOnly?: boolean;
  permissions: readonly string[];
};

export type AssistantPageSpec = {
  webPage?: string;
  reportPage: string;
  name: string;
  unopened?: boolean;
  blotterTradeInstrumentTypes?: readonly string[];
  buildReport?: (state: Record<string, unknown>, noBlotter: Record<string, null>) => { kind: string; selection: Record<string, unknown> };
  shows?: (panel: { kind: string; selection: Record<string, unknown> }) => string;
  isNamed?: (panel: { kind: string; selection: Record<string, unknown> }) => boolean;
};

export type RetainedSideTradeSpec = {
  instrumentType: string;
  convention: string;
  path: string;
  includeSnapshotAndBinding: boolean;
  expectBindingAsInstrument: boolean;
  termsTitle: string;
  datasetKey: string;
};

export type ExtendedDeadlineRouteSpec = {
  exact?: string;
  prefix?: string;
};

export type ApiRefusalPrefixSpec = {
  prefix: string;
  format: (
    error: { code: string; message?: string; [key: string]: unknown },
    requestRefusal: (e: { code: string; message?: string; [key: string]: unknown }) => string,
  ) => string;
  includeDetails?: boolean;
};

export type ReferenceSectionSpec = {
  groupName: string;
  value: string;
  name: string;
  consumer: string;
  within?: string;
};

export type DashboardToolItemSpec = {
  readonly id: string;
  readonly name: string;
  readonly description: string;
};

export type DashboardToolGroupSpec = {
  kind: string;
  items: readonly DashboardToolItemSpec[];
};

export type WebProductModule = {
  id: string;
  instrumentTypes?: readonly InstrumentTypeSpec[];
  markNoteDescriptions?: Readonly<Record<string, string>>;
  newTradeProducts?: readonly NewTradeProductSpec[];
  newTradeLinks?: readonly NewTradeLinkSpec[];
  navigationPages?: readonly NavigationPageSpec[];
  assistantPages?: readonly AssistantPageSpec[];
  pageNames?: Readonly<Record<string, string>>;
  referenceSections?: readonly ReferenceSectionSpec[];
  dashboardToolGroups?: readonly DashboardToolGroupSpec[];
  retainedSideTrades?: readonly RetainedSideTradeSpec[];
  extendedDeadlineRoutes?: readonly ExtendedDeadlineRouteSpec[];
  apiRefusalPrefixes?: readonly ApiRefusalPrefixSpec[];
  pendingCommandPaths?: readonly string[];
};

const byOrdinal = (a: string, b: string) => (a < b ? -1 : a > b ? 1 : 0);

function addUnique<T>(map: Map<string, T>, key: string, value: T, kind: string) {
  if (!key) throw Error(`Product module contribution ${kind} requires a non-empty key.`);
  if (map.has(key)) throw Error(`Duplicate product module ${kind} '${key}'.`);
  map.set(key, value);
}

export class ProductModuleRegistry {
  readonly modules: readonly WebProductModule[];
  readonly instrumentTypes: readonly InstrumentTypeSpec[];
  readonly instrumentTypeCodes: readonly string[];
  readonly instrumentTypesByCode: ReadonlyMap<string, InstrumentTypeSpec>;
  readonly instrumentTypesByTileKey: ReadonlyMap<string, InstrumentTypeSpec>;
  readonly markNoteDescriptions: ReadonlyMap<string, string>;
  readonly newTradeProducts: readonly NewTradeProductSpec[];
  readonly newTradeProductsByKey: ReadonlyMap<string, NewTradeProductSpec>;
  readonly newTradeLinks: readonly NewTradeLinkSpec[];
  readonly ticketKeys: readonly string[];
  readonly navigationPages: readonly NavigationPageSpec[];
  readonly navigationPagesByName: ReadonlyMap<string, NavigationPageSpec>;
  readonly assistantPages: readonly AssistantPageSpec[];
  readonly assistantPagesByReportPage: ReadonlyMap<string, AssistantPageSpec>;
  readonly assistantPagesByWebPage: ReadonlyMap<string, AssistantPageSpec>;
  readonly assistantBlotterTradePages: ReadonlyMap<string, AssistantPageSpec>;
  readonly assistantEntryPagesByProduct: ReadonlyMap<string, AssistantEntryPageSpec>;
  readonly assistantEntryPagesByReportPage: ReadonlyMap<string, AssistantEntryPageSpec>;
  readonly pageNames: Readonly<Record<string, string>>;
  readonly referenceSections: readonly ReferenceSectionSpec[];
  readonly dashboardToolGroupsByKind: ReadonlyMap<string, readonly DashboardToolItemSpec[]>;
  readonly retainedSideTradesByType: ReadonlyMap<string, RetainedSideTradeSpec>;
  readonly extendedDeadlineRoutes: readonly ExtendedDeadlineRouteSpec[];
  readonly apiRefusalPrefixes: readonly ApiRefusalPrefixSpec[];
  readonly pendingCommandPaths: ReadonlySet<string>;

  constructor(modules: readonly WebProductModule[]) {
    const seenModules = new Set<string>();
    for (const mod of modules) {
      if (!mod?.id) throw Error('Every web product module requires a non-empty identifier.');
      if (seenModules.has(mod.id)) throw Error(`Duplicate web product module '${mod.id}'.`);
      seenModules.add(mod.id);
    }
    this.modules = Object.freeze([...modules].sort((a, b) => byOrdinal(a.id, b.id)));

    const byCode = new Map<string, InstrumentTypeSpec>();
    const byTileKey = new Map<string, InstrumentTypeSpec>();
    const markNotes = new Map<string, string>();
    const newTradeByKey = new Map<string, NewTradeProductSpec>();
    const newTradeLinkById = new Map<string, NewTradeLinkSpec>();
    const ticketKeySet = new Set<string>();
    const navByName = new Map<string, NavigationPageSpec>();
    const assistantByReport = new Map<string, AssistantPageSpec>();
    const assistantByWeb = new Map<string, AssistantPageSpec>();
    const assistantByBlotterType = new Map<string, AssistantPageSpec>();
    const entryByProduct = new Map<string, AssistantEntryPageSpec>();
    const entryByReport = new Map<string, AssistantEntryPageSpec>();
    const refSectionByValue = new Map<string, ReferenceSectionSpec>();
    const dashboardToolsByKind = new Map<string, readonly DashboardToolItemSpec[]>();
    const retainedByType = new Map<string, RetainedSideTradeSpec>();
    const deadlineKeys = new Set<string>();
    const deadlines: ExtendedDeadlineRouteSpec[] = [];
    const refusalByPrefix = new Map<string, ApiRefusalPrefixSpec>();
    const pendingPaths = new Set<string>();

    for (const mod of this.modules) {
      for (const spec of [...(mod.instrumentTypes ?? [])].sort((a, b) => byOrdinal(a.code, b.code))) {
        addUnique(byCode, spec.code, spec, 'instrument type');
        addUnique(byTileKey, spec.tileKey, spec, 'summary tile key');
        if (spec.measureGroups) {
          const seen = new Set([spec.measureGroups.primary]);
          for (const variant of spec.measureGroups.variants) {
            if (!variant.code || seen.has(variant.code)) throw Error('Invalid or duplicate measure group.');
            seen.add(variant.code);
            addUnique(byTileKey, variant.tileKey, spec, 'summary tile key');
          }
        }
      }
      for (const [noteKey, description] of Object.entries(mod.markNoteDescriptions ?? {}).sort((a, b) => byOrdinal(a[0], b[0]))) {
        addUnique(markNotes, noteKey, description, 'mark note description');
      }
      for (const spec of [...(mod.newTradeProducts ?? [])].sort((a, b) => byOrdinal(a.key, b.key))) {
        addUnique(newTradeByKey, spec.key, spec, 'new-trade product');
        if (spec.ticketKey) {
          if (ticketKeySet.has(spec.ticketKey)) throw Error(`Duplicate product module ticket key '${spec.ticketKey}'.`);
          ticketKeySet.add(spec.ticketKey);
        }
        if (spec.assistantEntryPage) {
          addUnique(entryByProduct, spec.key, spec.assistantEntryPage, 'assistant entry product');
          addUnique(entryByReport, spec.assistantEntryPage.pageId, spec.assistantEntryPage, 'assistant entry page');
        }
      }
      for (const link of [...(mod.newTradeLinks ?? [])].sort((a, b) => byOrdinal(a.id, b.id))) {
        addUnique(newTradeLinkById, link.id, link, 'new-trade link');
      }
      for (const nav of [...(mod.navigationPages ?? [])].sort((a, b) => byOrdinal(a.page, b.page))) {
        addUnique(navByName, nav.page, nav, 'navigation page');
      }
      for (const ap of [...(mod.assistantPages ?? [])].sort((a, b) => byOrdinal(a.reportPage, b.reportPage))) {
        addUnique(assistantByReport, ap.reportPage, ap, 'assistant report page');
        if (ap.webPage) addUnique(assistantByWeb, ap.webPage, ap, 'assistant web page');
        for (const instrumentType of ap.blotterTradeInstrumentTypes ?? []) {
          addUnique(assistantByBlotterType, instrumentType, ap, 'assistant blotter trade type');
        }
      }
      for (const section of [...(mod.referenceSections ?? [])].sort((a, b) => byOrdinal(a.value, b.value))) {
        if (!section.groupName) throw Error(`Reference section '${section.value}' requires a non-empty groupName.`);
        addUnique(refSectionByValue, section.value, section, 'reference section');
      }
      for (const group of [...(mod.dashboardToolGroups ?? [])].sort((a, b) => byOrdinal(a.kind, b.kind))) {
        addUnique(dashboardToolsByKind, group.kind, Object.freeze([...group.items]), 'dashboard tool group');
      }
      for (const rs of [...(mod.retainedSideTrades ?? [])].sort((a, b) => byOrdinal(a.instrumentType, b.instrumentType))) {
        addUnique(retainedByType, rs.instrumentType, rs, 'retained-side trade type');
      }
      for (const route of mod.extendedDeadlineRoutes ?? []) {
        const key = `${route.exact ?? ''}|${route.prefix ?? ''}`;
        if (!route.exact && !route.prefix) throw Error('Extended deadline route requires an exact path or prefix.');
        if (deadlineKeys.has(key)) throw Error(`Duplicate extended deadline route '${key}'.`);
        deadlineKeys.add(key);
        deadlines.push(route);
      }
      for (const prefix of [...(mod.apiRefusalPrefixes ?? [])].sort((a, b) => byOrdinal(a.prefix, b.prefix))) {
        addUnique(refusalByPrefix, prefix.prefix, prefix, 'API refusal prefix');
      }
      for (const path of [...(mod.pendingCommandPaths ?? [])].sort(byOrdinal)) {
        if (!path || pendingPaths.has(path)) throw Error(`Duplicate or empty pending command path '${path}'.`);
        pendingPaths.add(path);
      }
    }

    this.instrumentTypes = Object.freeze([...byCode.values()].sort((a, b) => a.tileOrder - b.tileOrder || byOrdinal(a.code, b.code)));
    this.instrumentTypeCodes = Object.freeze(this.instrumentTypes.map(s => s.code));
    this.instrumentTypesByCode = byCode;
    this.instrumentTypesByTileKey = byTileKey;
    this.markNoteDescriptions = markNotes;
    this.newTradeProducts = Object.freeze([...newTradeByKey.values()].sort((a, b) => a.order - b.order || byOrdinal(a.key, b.key)));
    this.newTradeProductsByKey = newTradeByKey;
    this.newTradeLinks = Object.freeze([...newTradeLinkById.values()].sort((a, b) => a.order - b.order || byOrdinal(a.id, b.id)));
    this.ticketKeys = Object.freeze([...ticketKeySet].sort(byOrdinal));
    this.navigationPages = Object.freeze([...navByName.values()]);
    this.navigationPagesByName = navByName;
    this.assistantPages = Object.freeze([...assistantByReport.values()]);
    this.assistantPagesByReportPage = assistantByReport;
    this.assistantPagesByWebPage = assistantByWeb;
    this.assistantBlotterTradePages = assistantByBlotterType;
    this.assistantEntryPagesByProduct = entryByProduct;
    this.assistantEntryPagesByReportPage = entryByReport;
    this.pageNames = Object.freeze(Object.assign({}, ...modules.map(mod => mod.pageNames ?? {})));
    this.referenceSections = Object.freeze([...refSectionByValue.values()]);
    this.dashboardToolGroupsByKind = dashboardToolsByKind;
    this.retainedSideTradesByType = retainedByType;
    this.extendedDeadlineRoutes = Object.freeze(deadlines.sort((a, b) => byOrdinal(a.exact ?? a.prefix ?? '', b.exact ?? b.prefix ?? '')));
    this.apiRefusalPrefixes = Object.freeze([...refusalByPrefix.values()]);
    this.pendingCommandPaths = pendingPaths;
  }

  dashboardToolItems(kind: string): readonly DashboardToolItemSpec[] {
    return this.dashboardToolGroupsByKind.get(kind) ?? [];
  }

  isExtendedDeadlineRoute(route: string): boolean {
    return this.extendedDeadlineRoutes.some(r => (r.exact !== undefined && route === r.exact) || (r.prefix !== undefined && route.startsWith(r.prefix)));
  }

  matchApiRefusal(path: string): ApiRefusalPrefixSpec | undefined {
    return this.apiRefusalPrefixes.find(r => path.startsWith(r.prefix));
  }

  amendRefusal(instrumentType: string): string | undefined {
    return this.instrumentTypesByCode.get(instrumentType)?.amendRefusal;
  }

  positionSummaryFacts(holding: Record<string, unknown>, formats: { money: (value: string) => string }): PositionFactEntry[] {
    const type = typeof holding.instrumentType === 'string' ? this.instrumentTypesByCode.get(holding.instrumentType) : undefined;
    return type?.positionSummaryFacts ? type.positionSummaryFacts(holding, formats) : [];
  }

  suppressesExportPriceUnit(instrumentType: string): boolean {
    return this.instrumentTypesByCode.get(instrumentType)?.suppressExportPriceUnit === true;
  }
}

export type PositionDetailContext<TApi = unknown, THolding = unknown> = {
  api: TApi;
  context: Record<string, unknown>;
  inspectionContext: Record<string, unknown>;
  holding: THolding;
  knownAt: string;
  zone?: () => string;
  recorded?: () => void;
  working?: boolean;
  canAmend?: boolean;
  openCurve?: (curve: string, id: string | null, definition?: string) => void;
  manage?: (product: string, tradeId: string) => void;
};

export type BookedFactContext<TApi = unknown, TFact = unknown> = {
  api: TApi;
  context: Record<string, unknown>;
  fact: TFact;
  knownAt: string;
  manage: (product: string, tradeId: string) => void;
};

export type WebPositionModule<TDetail = unknown> = {
  id: string;
  instrumentTypes: readonly string[];
  allowedReadOperations?: readonly string[];
  allowedGetReadPatterns?: readonly RegExp[];
  readPositionDetail: (ctx: PositionDetailContext) => Promise<TDetail> | null;
  readBookedFactDetail?: (ctx: BookedFactContext) => Promise<TDetail> | null;
};

export class PositionModuleRegistry<TDetail = unknown> {
  readonly modules: readonly WebPositionModule<TDetail>[];
  readonly byInstrumentType: ReadonlyMap<string, WebPositionModule<TDetail>>;
  readonly allowedReadOperations: readonly string[];
  readonly allowedGetReadPatterns: readonly RegExp[];

  constructor(modules: readonly WebPositionModule<TDetail>[]) {
    const seen = new Set<string>();
    for (const mod of modules) {
      if (!mod?.id) throw Error('Every position module requires a non-empty identifier.');
      if (seen.has(mod.id)) throw Error(`Duplicate position module '${mod.id}'.`);
      seen.add(mod.id);
    }
    this.modules = Object.freeze([...modules].sort((a, b) => byOrdinal(a.id, b.id)));
    const byType = new Map<string, WebPositionModule<TDetail>>();
    const ops = new Set<string>();
    const patterns: RegExp[] = [];
    for (const mod of this.modules) {
      for (const code of [...mod.instrumentTypes].sort(byOrdinal)) addUnique(byType, code, mod, 'position instrument type');
      for (const op of [...(mod.allowedReadOperations ?? [])].sort(byOrdinal)) ops.add(op);
      for (const pattern of mod.allowedGetReadPatterns ?? []) patterns.push(pattern);
    }
    this.byInstrumentType = byType;
    this.allowedReadOperations = Object.freeze([...ops].sort(byOrdinal));
    this.allowedGetReadPatterns = Object.freeze(patterns);
  }

  isAllowedGetRead(path: string): boolean {
    return this.allowedGetReadPatterns.some(pattern => pattern.test(path));
  }

  readPositionDetail(instrumentType: string, ctx: PositionDetailContext): Promise<TDetail> | null {
    const mod = this.byInstrumentType.get(instrumentType);
    return mod ? mod.readPositionDetail(ctx) : null;
  }

  readBookedFactDetail(instrumentType: string, ctx: BookedFactContext): Promise<TDetail> | null {
    const mod = this.byInstrumentType.get(instrumentType);
    return mod?.readBookedFactDetail ? mod.readBookedFactDetail(ctx) : null;
  }
}

export type PublicationPreviewBinding = {
  sync: () => void;
  reset: () => void;
  hidesOccurrencePreview?: (implementation: string) => boolean;
  implementationNote?: (implementation: string) => string | null;
};

export type WebPublicationModule = {
  id: string;
  hostId: string;
  mount: (
    host: HTMLElement,
    options: unknown,
    selected: () => unknown,
    indexName: (key: { code: string; revision: { catalogId: string; revisionId: string } }) => string,
  ) => PublicationPreviewBinding;
};

export class PublicationModuleRegistry {
  readonly modules: readonly WebPublicationModule[];

  constructor(modules: readonly WebPublicationModule[]) {
    const seen = new Set<string>();
    const seenHosts = new Set<string>();
    for (const mod of modules) {
      if (!mod?.id) throw Error('Every publication module requires a non-empty identifier.');
      if (seen.has(mod.id)) throw Error(`Duplicate publication module '${mod.id}'.`);
      seen.add(mod.id);
      if (!mod.hostId) throw Error(`Publication module '${mod.id}' requires a non-empty hostId.`);
      if (seenHosts.has(mod.hostId)) throw Error(`Duplicate publication hostId '${mod.hostId}'.`);
      seenHosts.add(mod.hostId);
    }
    this.modules = Object.freeze([...modules].sort((a, b) => byOrdinal(a.id, b.id)));
  }
}

export type AppModuleServices = {
  $: <T extends HTMLElement = HTMLElement>(id: string) => T;
  select: (id: string) => HTMLSelectElement;
  api: <T>(path: string, body?: unknown, signal?: AbortSignal) => Promise<T>;
  act: (work: () => Promise<void>) => Promise<void>;
  busy: () => boolean;
  zone: () => string;
  can: (permission: string) => boolean;
  instant: (iso: string) => string;
  curveName: (code: string) => string;
  currentCurve: () => string;
  actor: () => string;
  identity: () => string;
  frame: () => { id: string; at: string };
  frames: () => readonly { id: string; at: string }[];
  contextDirty: () => boolean;
  historicalContext: () => { contextId?: string; effectiveOn: string; knownAt?: string; knownThrough: number | null } | null;
  retainedKnowledge: (context: { contextId?: string; effectiveOn: string; knownAt?: string }) => Record<string, unknown>;
  facilityActivity: { available: () => boolean; open: (profileId: string) => Promise<void> };
  syncUnloadQuestion: () => void;
  mayLeave: (move?: 'discards' | 'closes' | 'keeps' | 'follows' | 'page', modal?: HTMLDialogElement) => Promise<boolean>;
  setPage: (next: string) => Promise<void>;
  askInPanel: (host: HTMLElement, question: { text: string; keep: string; go: string }) => (signal: AbortSignal) => Promise<boolean>;
  openTradeInBlotter: (tradeId: string, instrumentType: string, revision: number) => Promise<void>;
  ticketBooked: (tradeId: string) => Promise<void>;
  bookedReleased: (receipt: unknown) => Promise<boolean>;
  enterBlotterEntry: () => Promise<void>;
  openBlotterProduct: (product: string) => Promise<unknown>;
};

export type AppModulePageContextInput = {
  view: { contextId?: string; effectiveOn: string; knownAt?: string } | null;
  instant: (iso: string) => string;
  businessDateInput: () => string;
};

export type AppModuleInstance = {
  id: string;
  pageElementIds: readonly string[];
  readsContextPages?: readonly string[];
  navButtonPages?: readonly string[];
  schedulingEntryPages?: readonly string[];
  tickets?: Record<string, {
    root: HTMLElement;
    begin: () => Promise<void>;
    inspect: (trade: string, selection?: { bindingId: string; revision: number }) => Promise<void>;
    reset: () => void;
    unsaved: () => boolean;
    pending: () => boolean;
    sync: () => void;
  }>;
  pageTitle?: (page: string) => string | undefined;
  pageStatus?: (page: string) => string | undefined;
  contextDateHelp?: (page: string) => string | undefined;
  showsDate?: (page: string) => boolean | undefined;
  usesBusinessDate?: (page: string) => boolean | undefined;
  skipsCloseCheck?: (page: string) => boolean;
  assistantUnavailable?: (page: string) => boolean;
  showPage?: (page: string) => Promise<boolean>;
  loadSelectedClose?: (page: string, hasSnapshot: boolean) => Promise<boolean>;
  loadContextPage?: (page: string) => Promise<boolean>;
  loadCurrentInputsPage?: (page: string, wasHistorical: boolean) => Promise<boolean>;
  onLeavePage?: (fromPage: string, toPage: string) => void;
  syncControls?: () => void;
  closeChanged?: () => void;
  dirtyContext?: () => void;
  applyContextReset?: () => void;
  currentInputsReset?: () => void;
  retainedLookupReset?: () => void;
  resetAll?: (hidePage: (elementId: string) => void) => void;
  refreshDisplay?: (hasNavigation: boolean) => void;
  pageState?: (page: string) => Record<string, unknown> | undefined;
  pageContext?: (page: string, input: AppModulePageContextInput) => Record<string, unknown> | undefined;
  unsaved?: (page: string) => boolean | undefined;
  holdsEdits?: (page: string) => boolean;
  hasUnloadHold?: () => boolean;
  mayLeave?: (page: string, move: string, modal?: HTMLDialogElement) => Promise<boolean> | undefined;
};

export type WebAppModule = {
  id: string;
  setup: (services: AppModuleServices) => AppModuleInstance;
};

export class AppModuleHost {
  readonly instances: readonly AppModuleInstance[];

  constructor(modules: readonly WebAppModule[], services: AppModuleServices) {
    const seen = new Set<string>();
    for (const mod of modules) {
      if (!mod?.id) throw Error('Every app product module requires a non-empty identifier.');
      if (seen.has(mod.id)) throw Error(`Duplicate app product module '${mod.id}'.`);
      seen.add(mod.id);
    }
    const instances = [...modules].sort((a, b) => byOrdinal(a.id, b.id)).map(mod => mod.setup(services));
    const seenPageElements = new Set<string>();
    const seenReadsContext = new Set<string>();
    const seenNavButtons = new Set<string>();
    const seenSchedulingEntries = new Set<string>();
    for (const inst of instances) {
      for (const elementId of inst.pageElementIds) {
        if (!elementId || !elementId.endsWith('-page'))
          throw Error(`App module '${inst.id}' page element ID '${elementId}' must end with '-page'.`);
        if (seenPageElements.has(elementId)) throw Error(`Duplicate app module page element ID '${elementId}'.`);
        seenPageElements.add(elementId);
      }
      for (const page of inst.readsContextPages ?? []) {
        if (!page || seenReadsContext.has(page)) throw Error(`Duplicate or empty app module context page '${page}'.`);
        seenReadsContext.add(page);
      }
      for (const page of inst.navButtonPages ?? []) {
        if (!page || seenNavButtons.has(page)) throw Error(`Duplicate or empty app module nav button page '${page}'.`);
        seenNavButtons.add(page);
      }
      for (const page of inst.schedulingEntryPages ?? []) {
        if (!page || seenSchedulingEntries.has(page)) throw Error(`Duplicate or empty app module scheduling entry page '${page}'.`);
        seenSchedulingEntries.add(page);
      }
    }
    this.instances = Object.freeze(instances);
  }

  tickets(): Record<string, NonNullable<AppModuleInstance['tickets']>[string]> {
    const combined: Record<string, NonNullable<AppModuleInstance['tickets']>[string]> = {};
    for (const inst of this.instances) {
      for (const [key, editor] of Object.entries(inst.tickets ?? {})) {
        if (Object.hasOwn(combined, key)) throw Error(`Duplicate app module ticket '${key}'.`);
        combined[key] = editor;
      }
    }
    return combined;
  }

  pageTitle(page: string): string | undefined {
    for (const inst of this.instances) {
      const title = inst.pageTitle?.(page);
      if (title !== undefined) return title;
    }
    return undefined;
  }

  pageStatus(page: string): string | undefined {
    for (const inst of this.instances) {
      const status = inst.pageStatus?.(page);
      if (status !== undefined) return status;
    }
    return undefined;
  }

  contextDateHelp(page: string): string | undefined {
    for (const inst of this.instances) {
      const help = inst.contextDateHelp?.(page);
      if (help !== undefined) return help;
    }
    return undefined;
  }

  showsDate(page: string): boolean | undefined {
    for (const inst of this.instances) {
      const value = inst.showsDate?.(page);
      if (value !== undefined) return value;
    }
    return undefined;
  }

  usesBusinessDate(page: string): boolean | undefined {
    for (const inst of this.instances) {
      const value = inst.usesBusinessDate?.(page);
      if (value !== undefined) return value;
    }
    return undefined;
  }

  skipsCloseCheck(page: string): boolean {
    return this.instances.some(inst => inst.skipsCloseCheck?.(page) === true);
  }

  assistantUnavailable(page: string): boolean {
    return this.instances.some(inst => inst.assistantUnavailable?.(page) === true);
  }

  allPageElementIds(): readonly string[] {
    return this.instances.flatMap(inst => inst.pageElementIds);
  }

  allReadsContextPages(): readonly string[] {
    return this.instances.flatMap(inst => inst.readsContextPages ?? []);
  }

  allNavButtonPages(): readonly string[] {
    return this.instances.flatMap(inst => inst.navButtonPages ?? []);
  }

  isSchedulingEntryPage(page: string): boolean {
    return this.instances.some(inst => inst.schedulingEntryPages?.includes(page) === true);
  }

  async showPage(page: string): Promise<boolean> {
    for (const inst of this.instances) if (await inst.showPage?.(page)) return true;
    return false;
  }

  async loadSelectedClose(page: string, hasSnapshot: boolean): Promise<boolean> {
    for (const inst of this.instances) if (await inst.loadSelectedClose?.(page, hasSnapshot)) return true;
    return false;
  }

  async loadContextPage(page: string): Promise<boolean> {
    for (const inst of this.instances) if (await inst.loadContextPage?.(page)) return true;
    return false;
  }

  async loadCurrentInputsPage(page: string, wasHistorical: boolean): Promise<boolean> {
    for (const inst of this.instances) if (await inst.loadCurrentInputsPage?.(page, wasHistorical)) return true;
    return false;
  }

  onLeavePage(fromPage: string, toPage: string) {
    for (const inst of this.instances) inst.onLeavePage?.(fromPage, toPage);
  }

  syncControls() {
    for (const inst of this.instances) inst.syncControls?.();
  }

  closeChanged() {
    for (const inst of this.instances) inst.closeChanged?.();
  }

  dirtyContext() {
    for (const inst of this.instances) inst.dirtyContext?.();
  }

  applyContextReset() {
    for (const inst of this.instances) inst.applyContextReset?.();
  }

  currentInputsReset() {
    for (const inst of this.instances) inst.currentInputsReset?.();
  }

  retainedLookupReset() {
    for (const inst of this.instances) inst.retainedLookupReset?.();
  }

  resetAll(hidePage: (elementId: string) => void) {
    for (const inst of this.instances) inst.resetAll?.(hidePage);
  }

  refreshDisplay(hasNavigation: boolean) {
    for (const inst of this.instances) inst.refreshDisplay?.(hasNavigation);
  }

  pageState(page: string): Record<string, unknown> | undefined {
    for (const inst of this.instances) {
      const state = inst.pageState?.(page);
      if (state !== undefined) return state;
    }
    return undefined;
  }

  pageContext(page: string, input: AppModulePageContextInput): Record<string, unknown> | undefined {
    for (const inst of this.instances) {
      const context = inst.pageContext?.(page, input);
      if (context !== undefined) return context;
    }
    return undefined;
  }

  unsaved(page: string): boolean | undefined {
    for (const inst of this.instances) {
      const value = inst.unsaved?.(page);
      if (value !== undefined) return value;
    }
    return undefined;
  }

  holdsEdits(page: string): boolean {
    return this.instances.some(inst => inst.holdsEdits?.(page) === true);
  }

  hasUnloadHold(): boolean {
    return this.instances.some(inst => inst.hasUnloadHold?.() === true);
  }

  mayLeave(page: string, move: string, modal?: HTMLDialogElement): Promise<boolean> | undefined {
    for (const inst of this.instances) {
      const decision = inst.mayLeave?.(page, move, modal);
      if (decision !== undefined) return decision;
    }
    return undefined;
  }
}
