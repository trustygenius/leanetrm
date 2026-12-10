// Presentation-only types, plain-language display maps, and closed-schema
// command builders for crude parcel operational landed costs and late freight
// corrections. All cost totals, allocations and adjustment bridges come from
// the managed backend; TypeScript performs zero financial arithmetic.

export const crudeParcelCostProfile = 'crude_parcel_cost_v1';
export const goodsOnlyCoverage = 'goods_only_v1';
export const incurredInboundScope = 'incurred_inbound_owner_v1';
export const serviceVendorRole = 'service_vendor';

export const acquisitionSourceChoices = [
  ['receipt', 'Accepted receipt terms (pre-invoice)'],
  ['invoice', 'Active purchase invoice'],
] as const;

export const freightCoverageChoices = [
  ['selected_claims', 'Selected inbound freight claims'],
  ['no_freight', 'No inbound freight elected'],
] as const;

export const freightStateChoices = [
  ['estimate', 'Estimated'],
  ['actual', 'Actual'],
] as const;

export const freightRevisionCauseChoices = [
  ['estimate_revision', 'Estimate revision'],
  ['actualization', 'Actualized against invoice'],
  ['actual_correction', 'Actual invoice correction'],
] as const;

export const coverageStatusLabels: Readonly<Record<string, string>> = {
  proposed: 'Pending approval',
  accepted: 'Accepted',
  withdrawn: 'Withdrawn',
};

export const acquisitionStatusLabels: Readonly<Record<string, string>> = {
  unadopted: 'Not adopted',
  accepted: 'Accepted',
  invoice_confirmation_pending: 'Invoice confirmation pending',
  invoice_void: 'Invoice voided — evidence repair required',
};

export const freightCoverageLabels: Readonly<Record<string, string>> = {
  unselected: 'Not selected',
  no_freight: 'No inbound freight elected',
  selected_claims: 'Selected inbound freight claims',
};

export const costComponentKindLabels: Readonly<Record<string, string>> = {
  acquisition: 'Goods acquisition',
  freight: 'Inbound freight',
};

export const costComponentStateLabels: Readonly<Record<string, string>> = {
  missing: 'Missing evidence',
  estimate: 'Estimated',
  actual: 'Actual',
};

export const freightRevisionCauseLabels: Readonly<Record<string, string>> = {
  estimate_revision: 'Estimate revision',
  actualization: 'Actualized against invoice',
  actual_correction: 'Actual invoice correction',
};

export const costCommandLabels: Readonly<Record<string, string>> = {
  propose_book: 'Propose accounting book coverage',
  accept_book: 'Accept accounting book coverage',
  withdraw_book: 'Withdraw accounting book coverage',
  enroll: 'Enroll parcel for costing',
  adopt_acquisition: 'Adopt acquisition cost',
  adopt_freight: 'Adopt inbound freight coverage',
  revise_freight: 'Revise inbound freight claim',
  record_determination: 'Record cost determination',
  retain_statement: 'Retain immutable cost statement',
};

export function costProfileLabel(code: string | null | undefined): string {
  if (!code) return '—';
  if (code === crudeParcelCostProfile) return 'Specific-parcel landed cost (v1)';
  return 'Configured cost allocation profile';
}

export function coverageStatusLabel(status: string | null | undefined): string {
  return (status && Object.hasOwn(coverageStatusLabels, status)) ? coverageStatusLabels[status] : 'Unknown';
}

export function acquisitionStatusLabel(status: string | null | undefined): string {
  return (status && Object.hasOwn(acquisitionStatusLabels, status)) ? acquisitionStatusLabels[status] : 'Unknown';
}

export function freightCoverageLabel(coverage: string | null | undefined): string {
  return (coverage && Object.hasOwn(freightCoverageLabels, coverage)) ? freightCoverageLabels[coverage] : 'Unknown';
}

export function costComponentKindLabel(kind: string | null | undefined): string {
  return (kind && Object.hasOwn(costComponentKindLabels, kind)) ? costComponentKindLabels[kind] : 'Cost component';
}

export function costComponentStateLabel(state: string | null | undefined): string {
  return (state && Object.hasOwn(costComponentStateLabels, state)) ? costComponentStateLabels[state] : 'Unknown';
}

export function freightRevisionCauseLabel(cause: string | null | undefined): string {
  if (!cause) return 'Initial adoption';
  return Object.hasOwn(freightRevisionCauseLabels, cause) ? freightRevisionCauseLabels[cause] : 'Freight revision';
}

export function costCommandLabel(kind: string | null | undefined): string {
  return (kind && Object.hasOwn(costCommandLabels, kind)) ? costCommandLabels[kind] : 'Cost operation';
}

export function incompleteReasonLabel(reason: string): string {
  if (reason === 'freight_coverage_missing') return 'Inbound freight coverage has not been selected.';
  if (reason.startsWith('component_missing:')) return 'Required acquisition or cost component evidence is missing.';
  return 'Required landed-cost evidence is incomplete.';
}

export function formatMoneyDisplay(amount: string | null | undefined, currencyDisplayCode: string): string {
  if (amount === null || amount === undefined || amount === '') return '—';
  return `${amount} ${currencyDisplayCode}`;
}

export function formatSignedMoneyDisplay(delta: string | null | undefined, currencyDisplayCode: string): string {
  if (delta === null || delta === undefined || delta === '') return '—';
  if (delta.startsWith('-') || delta === '0') return `${delta} ${currencyDisplayCode}`;
  return `+${delta} ${currencyDisplayCode}`;
}

export function isKnownCostRejection(code: string | undefined): boolean {
  if (!code) return false;
  if (code.endsWith('_outcome_unknown')) return false;
  return /^(crude_cost_|crude_parcel_|temporal_)/.test(code) ||
    ['access_denied', 'historical_read_only', 'request_format', 'revision_conflict', 'request_too_large'].includes(code);
}

export type CostCoverageRow = {
  coverageId: string;
  coverageRevision: number;
  accountingBookId: string;
  profile: string;
  evidence: string;
  effectiveAt: string;
  legalEntityId: string;
  legalEntityRevision: number;
  legalEntityName: string;
  tradingBookId: string;
  tradingBookName: string;
  currencyCatalogId: string;
  currencyRevisionId: string;
  currencyCode: string;
  currencyDisplayCode: string;
  currencyName: string;
  quantityCatalogId: string;
  quantityRevisionId: string;
  quantityCode: string;
  unitSymbol: string;
  proposerActorId: string;
  proposerHumanId: string;
  proposerName: string;
  status: 'proposed' | 'accepted' | 'withdrawn';
  canAccept: boolean;
  acceptance: { id: string; actorId: string; humanId: string; approverName: string; effectiveAt: string } | null;
  withdrawal: { id: string; effectiveAt: string } | null;
};

export type CostWorkspaceChoices = {
  legalEntities: { id: string; revision: number; name: string }[];
  tradingBooks: { id: string; name: string }[];
  currencies: { catalogId: string; revisionId: string; code: string; displayCode: string; name: string; minorUnits: number }[];
  quantitySpecifications: { catalogId: string; revisionId: string; code: string; unitCode: string; unitSymbol: string; label: string }[];
  suppliers: { id: string; revision: number; name: string }[];
};

export type CostEnrollmentCandidate = {
  eligible: boolean;
  reason: string | null;
  planId?: string;
  supplyOrdinal?: number;
  receiptId?: string;
  receiptKey?: string;
  purchaseTradeId?: string;
  purchaseTradeReference?: string;
  tradingBookId?: string;
  tradingBookName?: string;
  quantity?: string;
  unitSymbol?: string;
  matchingCoverageIds?: string[];
};

export type CostDispatchReference = {
  dispatchId: string;
  ordinal: number;
  businessKey: string;
  saleTradeId: string;
  saleRevision: number;
  saleTradeReference: string;
  quantity: string;
  effectiveAt: string;
};

export type CostActiveInvoiceChoice = {
  invoiceId: string;
  businessKey: string;
  amount: string;
  direction: number;
  currencyCode: string;
  currencyDisplayCode?: string;
  effectiveAt: string;
  dueDate: string;
};

export type CostStatementSummary = {
  statementId: string;
  determinationId: string;
  determinationRevision: number;
  complete: boolean;
  total: string | null;
  remainingCost: string | null;
  evidence: string;
  effectiveAt: string;
  sourceKnownAt: string;
  statementKnownAt: string | null;
  hasFreightAdjustment: boolean;
};

export type CostFreightAdjustmentView = {
  adjustmentId?: string;
  determinationId?: string;
  determinationRevision?: number;
  componentId: string;
  claimKey?: string;
  previousRevisionId: string;
  revisionId: string;
  previousAmount: string;
  amount: string;
  total: string;
  previousRemainingCost: string;
  remainingCost: string;
  remainingCostDelta: string;
  dispatchedDelta?: string;
  cause?: string;
  reason?: string;
  documentKey?: string;
  documentRevision?: string;
  lineKey?: string;
  documentDate?: string | null;
  effectiveAt?: string;
  knownAt?: string | null;
  dispatches?: {
    dispatchId: string;
    saleTradeId: string;
    saleRevision: number;
    ordinal: number;
    previousCost: string;
    cost: string;
    delta: string;
  }[];
};

export type CostParcelWorkspaceView =
  | {
      enrolled: false;
      stateVersion: number;
      enrollmentCandidate: CostEnrollmentCandidate;
    }
  | {
      enrolled: true;
      stateVersion: number;
      enrollmentId: string;
      coverageId: string;
      accountingBookId: string;
      receiptId: string;
      receiptKey: string;
      purchaseTradeId: string;
      purchaseTradeReference: string;
      tradingBookId: string;
      tradingBookName: string;
      currencyCode: string;
      currencyDisplayCode: string;
      unitSymbol: string;
      receiptQuantity: string;
      dispatchedQuantity: string;
      enrolledAt: string;
      dispatches: CostDispatchReference[];
      activeInvoices: CostActiveInvoiceChoice[];
      claimSuppliers: { supplierId: string; supplierRevision: number; name: string }[];
      determinationCount?: number;
      statementsTotal?: number;
      statementsHasMore?: boolean;
      statements: CostStatementSummary[];
      freightAdjustmentsTotal?: number;
      freightAdjustmentsHasMore?: boolean;
      freightAdjustments: CostFreightAdjustmentView[];
    };

export type CostWorkspaceResponse = {
  ownerId: string;
  context: { contextId: string; effectiveOn: string; knownAt: string };
  historical: boolean;
  capabilities: {
    proposeBook: boolean;
    approveBook: boolean;
    enroll: boolean;
    recordCosts: boolean;
  };
  coverages: CostCoverageRow[];
  choices: CostWorkspaceChoices;
  parcel: CostParcelWorkspaceView | null;
};

export type CostFreightClaimRow = {
  claimId: string;
  claimKey: string;
  supplierId: string;
  supplierRevision: number;
  serviceKey: string;
  serviceFrom: string;
  serviceTo: string;
  revisionId: string;
  revision: number;
  previousRevisionId: string | null;
  state: 'estimate' | 'actual';
  amount: string;
  cause: string | null;
  reason: string | null;
  documentKey: string;
  documentRevision: string;
  lineKey: string;
  documentDate: string | null;
  evidence: string;
  effectiveAt: string;
  knownAt: string | null;
};

export type CostAssessmentBody = {
  complete: boolean;
  reasons: string[];
  ownedQuantity: string;
  availableQuantity: string;
  total: string | null;
  remainingCost: string | null;
  components: {
    componentId: string;
    revisionId: string;
    amount: string | null;
    remainingCost: string | null;
    dispatchCosts: string[];
  }[];
  dispatches: {
    dispatchId: string;
    saleTradeId: string;
    saleRevision: number;
    ordinal: number;
    cost: string | null;
  }[];
};

export type CostManifestInput = {
  enrollmentId: string;
  coverageId: string;
  planId: string;
  receiptId: string;
  implementation: string;
  decimalPlaces: number;
  rounding: string;
  currency: { catalogId: string; revisionId: string; code: string };
  quantitySpecification: { catalogId: string; revisionId: string; code: string };
  receiptQuantity: string;
  reservedQuantity: string;
  dispatches: { dispatchId: string; saleTradeId: string; saleRevision: number; ordinal: number; quantity: string }[];
  components: { componentId: string; revisionId: string; kind: string; state: string; amount: string | null }[];
  acquisitionEvidenceId: string | null;
  acquisitionStatus: string;
  freightCoverageId: string | null;
  freightCoverage: string;
  activeInvoiceIds: string[];
  voidIds: string[];
  stateVersion: number;
  withdrawalId: string | null;
  sourceVersion: string;
  headId: string | null;
};

export type CostAssessmentResponse = {
  context: { contextId: string; effectiveOn: string; knownAt: string };
  input: CostManifestInput;
  sourceVersion: string;
  headId: string | null;
  current: boolean;
  freightClaims: CostFreightClaimRow[];
  accepted: {
    determinationId: string;
    assessment: CostAssessmentBody;
    freightAdjustment: CostFreightAdjustmentView | null;
  } | null;
  assessment: CostAssessmentBody;
};

export type CostStatementResponse = {
  statementId: string;
  determinationId: string;
  input: CostManifestInput;
  assessment: CostAssessmentBody;
  effectiveAt: string;
  sourceKnownAt: string;
  acceptedKnownAt: string | null;
  statementKnownAt: string | null;
  freightAdjustment: CostFreightAdjustmentView | null;
  freightAdjustments: CostFreightAdjustmentView[];
};

export type CostPreviewResponse = {
  input?: CostManifestInput;
  assessment?: CostAssessmentBody;
  freightAdjustment?: CostFreightAdjustmentView | null;
  coverageId?: string;
  enrollmentId?: string;
  statementId?: string;
  determinationId?: string;
  acquisitionEvidenceId?: string;
  freightRevisionId?: string;
  [key: string]: unknown;
};

function requireText(raw: string | undefined, label: string, max = 128): string {
  const value = (raw ?? '').trim();
  if (!value) throw Error(`Supply an explicit ${label}.`);
  if (value.length > max) throw Error(`${label} cannot exceed ${max} characters.`);
  return value;
}

function requireExactDate(raw: string | undefined, label: string): string {
  const value = (raw ?? '').trim();
  const match = /^(\d{4})-(\d{2})-(\d{2})$/.exec(value);
  if (!match) throw Error(`Choose an explicit calendar date (YYYY-MM-DD) for ${label}.`);
  const year = Number(match[1]), month = Number(match[2]), day = Number(match[3]);
  const check = new Date(Date.UTC(year, month - 1, day));
  if (check.getUTCFullYear() !== year || check.getUTCMonth() + 1 !== month || check.getUTCDate() !== day) {
    throw Error(`Choose a valid calendar date (YYYY-MM-DD) for ${label}.`);
  }
  return value;
}

export function allowedRevisionCausesForState(currentState: 'estimate' | 'actual'): readonly (readonly [string, string])[] {
  if (currentState === 'actual') return [['actual_correction', 'Actual invoice correction']];
  return [
    ['estimate_revision', 'Estimate revision'],
    ['actualization', 'Actualized against invoice'],
  ];
}

export function revisionTargetStateForCause(cause: string): 'estimate' | 'actual' {
  if (cause === 'estimate_revision') return 'estimate';
  if (cause === 'actualization' || cause === 'actual_correction') return 'actual';
  throw Error('Choose an explicit freight revision cause.');
}

export function buildProposeBookCommand(input: {
  bookId: string;
  legalEntityId: string;
  legalEntityRevision: number;
  tradingBookId: string;
  currencyCatalogId: string;
  currencyRevisionId: string;
  currencyCode: string;
  quantityCatalogId: string;
  quantityRevisionId: string;
  quantityCode: string;
  profile: string;
  evidence: string;
}): Record<string, unknown> {
  return {
    kind: 'propose_book',
    bookId: requireText(input.bookId, 'accounting book identity', 36),
    legalEntityId: requireText(input.legalEntityId, 'legal entity', 36),
    legalEntityRevision: input.legalEntityRevision,
    tradingBookId: requireText(input.tradingBookId, 'trading book', 36),
    currencyCatalogId: requireText(input.currencyCatalogId, 'currency catalog', 36),
    currencyRevisionId: requireText(input.currencyRevisionId, 'currency revision', 36),
    currencyCode: requireText(input.currencyCode, 'currency'),
    quantityCatalogId: requireText(input.quantityCatalogId, 'quantity catalog', 36),
    quantityRevisionId: requireText(input.quantityRevisionId, 'quantity revision', 36),
    quantityCode: requireText(input.quantityCode, 'quantity specification'),
    profile: requireText(input.profile, 'cost profile'),
    evidence: requireText(input.evidence, 'evidence', 500),
  };
}

export function buildAcceptBookCommand(coverageId: string, evidence: string): Record<string, unknown> {
  return {
    kind: 'accept_book',
    coverageId: requireText(coverageId, 'accounting book coverage', 36),
    evidence: requireText(evidence, 'acceptance evidence', 500),
  };
}

export function buildWithdrawBookCommand(coverageId: string, evidence: string): Record<string, unknown> {
  return {
    kind: 'withdraw_book',
    coverageId: requireText(coverageId, 'accounting book coverage', 36),
    evidence: requireText(evidence, 'withdrawal evidence', 500),
  };
}

export function buildEnrollCommand(input: {
  coverageId: string;
  parcelId: string;
  receiptId: string;
  planId: string;
  supplyOrdinal: number;
  expectedStateVersion: number;
  evidence: string;
}): Record<string, unknown> {
  return {
    kind: 'enroll',
    coverageId: requireText(input.coverageId, 'accepted accounting book coverage', 36),
    parcelId: requireText(input.parcelId, 'parcel', 36),
    receiptId: requireText(input.receiptId, 'owned receipt', 36),
    planId: requireText(input.planId, 'allocation plan', 36),
    supplyOrdinal: input.supplyOrdinal,
    expectedStateVersion: input.expectedStateVersion,
    evidence: requireText(input.evidence, 'enrollment evidence', 500),
  };
}

export function buildAdoptAcquisitionCommand(input: {
  parcelId: string;
  planId: string;
  expectedHeadId: string | null;
  sourceVersion: string;
  previousEvidenceId: string | null;
  sourceKind: string;
  invoiceId: string | null;
  evidence: string;
}): Record<string, unknown> {
  const sourceKind = requireText(input.sourceKind, 'acquisition evidence source');
  if (sourceKind !== 'receipt' && sourceKind !== 'invoice') {
    throw Error('Choose either accepted receipt terms or an active purchase invoice.');
  }
  const invoiceId = sourceKind === 'invoice' ? requireText(input.invoiceId ?? '', 'active purchase invoice', 36) : null;
  return {
    kind: 'adopt_acquisition',
    parcelId: requireText(input.parcelId, 'parcel', 36),
    planId: requireText(input.planId, 'allocation plan', 36),
    expectedHeadId: input.expectedHeadId,
    sourceVersion: requireText(input.sourceVersion, 'source version', 64),
    previousEvidenceId: input.previousEvidenceId,
    sourceKind,
    invoiceId,
    goodsCoverage: goodsOnlyCoverage,
    evidence: requireText(input.evidence, 'acquisition evidence', 500),
  };
}

export type FreightClaimInput = {
  claimId: string;
  claimKey: string;
  supplierId: string;
  supplierRevision: number;
  serviceKey: string;
  serviceFrom: string;
  serviceTo: string;
  state: string;
  amount: string;
  documentKey: string;
  documentRevision: string;
  lineKey: string;
  liabilityEvidence: string;
  evidence: string;
};

export function buildAdoptFreightCommand(input: {
  parcelId: string;
  planId: string;
  expectedHeadId: string | null;
  sourceVersion: string;
  coverage: string;
  currencyCatalogId: string;
  currencyRevisionId: string;
  currencyCode: string;
  claims: FreightClaimInput[];
  evidence: string;
}): Record<string, unknown> {
  const coverage = requireText(input.coverage, 'freight coverage');
  if (coverage !== 'no_freight' && coverage !== 'selected_claims') {
    throw Error('Choose either selected inbound freight claims or no inbound freight.');
  }
  if (coverage === 'selected_claims' && !input.claims.length) {
    throw Error('Add at least one inbound freight claim line, or elect no inbound freight.');
  }
  if (coverage === 'no_freight' && input.claims.length) {
    throw Error('Remove claim lines when electing no inbound freight.');
  }
  return {
    kind: 'adopt_freight',
    parcelId: requireText(input.parcelId, 'parcel', 36),
    planId: requireText(input.planId, 'allocation plan', 36),
    expectedHeadId: input.expectedHeadId,
    sourceVersion: requireText(input.sourceVersion, 'source version', 64),
    coverage,
    currencyCatalogId: requireText(input.currencyCatalogId, 'currency catalog', 36),
    currencyRevisionId: requireText(input.currencyRevisionId, 'currency revision', 36),
    currencyCode: requireText(input.currencyCode, 'currency'),
    claims: coverage === 'no_freight' ? [] : input.claims.map((claim, idx) => {
      const label = `claim ${idx + 1}`;
      const state = requireText(claim.state, `${label} evidence state`);
      if (state !== 'estimate' && state !== 'actual') throw Error(`Choose Estimated or Actual for ${label}.`);
      return {
        claimId: requireText(claim.claimId, `${label} identity`, 36),
        claimKey: requireText(claim.claimKey, `${label} reference`),
        supplierId: requireText(claim.supplierId, `${label} supplier`, 36),
        supplierRevision: claim.supplierRevision,
        supplierRole: serviceVendorRole,
        serviceKey: requireText(claim.serviceKey, `${label} service leg reference`),
        serviceFrom: requireText(claim.serviceFrom, `${label} service start`),
        serviceTo: requireText(claim.serviceTo, `${label} service end`),
        scope: incurredInboundScope,
        state,
        amount: requireText(claim.amount, `${label} total amount`),
        documentKey: requireText(claim.documentKey, `${label} document reference`),
        documentRevision: requireText(claim.documentRevision, `${label} document revision`),
        lineKey: requireText(claim.lineKey, `${label} line key`),
        liabilityEvidence: requireText(claim.liabilityEvidence, `${label} separate liability evidence`, 500),
        evidence: requireText(claim.evidence, `${label} service evidence`, 500),
      };
    }),
    evidence: requireText(input.evidence, 'freight coverage evidence', 500),
  };
}

export function buildReviseFreightCommand(input: {
  parcelId: string;
  planId: string;
  expectedHeadId: string;
  sourceVersion: string;
  claimId: string;
  previousRevisionId: string;
  currencyCatalogId: string;
  currencyRevisionId: string;
  currencyCode: string;
  cause: string;
  amount: string;
  reason: string;
  documentKey: string;
  documentRevision: string;
  lineKey: string;
  documentDate: string | null;
  evidence: string;
}): Record<string, unknown> {
  const cause = requireText(input.cause, 'freight revision cause');
  const state = revisionTargetStateForCause(cause);
  const documentDate = state === 'actual' ? requireExactDate(input.documentDate ?? '', 'document date') : null;
  return {
    kind: 'revise_freight',
    parcelId: requireText(input.parcelId, 'parcel', 36),
    planId: requireText(input.planId, 'allocation plan', 36),
    expectedHeadId: requireText(input.expectedHeadId, 'current cost determination head', 36),
    sourceVersion: requireText(input.sourceVersion, 'source version', 64),
    claimId: requireText(input.claimId, 'freight claim', 36),
    previousRevisionId: requireText(input.previousRevisionId, 'previous freight revision', 36),
    currencyCatalogId: requireText(input.currencyCatalogId, 'currency catalog', 36),
    currencyRevisionId: requireText(input.currencyRevisionId, 'currency revision', 36),
    currencyCode: requireText(input.currencyCode, 'currency'),
    state,
    amount: requireText(input.amount, 'replacement freight total'),
    cause,
    reason: requireText(input.reason, 'revision reason', 500),
    documentKey: requireText(input.documentKey, 'document reference'),
    documentRevision: requireText(input.documentRevision, 'document revision'),
    lineKey: requireText(input.lineKey, 'line key'),
    documentDate,
    evidence: requireText(input.evidence, 'revision evidence', 500),
  };
}

export function buildRecordDeterminationCommand(input: {
  parcelId: string;
  planId: string;
  expectedHeadId: string | null;
  sourceVersion: string;
  evidence: string;
}): Record<string, unknown> {
  return {
    kind: 'record_determination',
    parcelId: requireText(input.parcelId, 'parcel', 36),
    planId: requireText(input.planId, 'allocation plan', 36),
    expectedHeadId: input.expectedHeadId,
    sourceVersion: requireText(input.sourceVersion, 'source version', 64),
    evidence: requireText(input.evidence, 'determination evidence', 500),
  };
}

export function buildRetainStatementCommand(input: {
  parcelId: string;
  determinationId: string;
  evidence: string;
}): Record<string, unknown> {
  return {
    kind: 'retain_statement',
    parcelId: requireText(input.parcelId, 'parcel', 36),
    determinationId: requireText(input.determinationId, 'cost determination', 36),
    evidence: requireText(input.evidence, 'statement retention evidence', 500),
  };
}
