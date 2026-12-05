// Presentation-only types and strict command payload builders for physical
// crude and liquids parcels, custody measurements (API MPMS 11.1 / direct NSV),
// governing basis selections, splits, and many-to-many trade allocations.
// No business math, conversions, or totals are computed in TypeScript.

export const crudeParcelProfile = 'crude_parcel_movement_v1';
export const directMeasurementMethod = 'direct_certified_nsv_v1';
export const apiMpms111Method = 'api_mpms_11_1_2004_ad2_v1';

export const transportModes = [
  ['marine_vessel', 'Marine vessel'],
  ['inland_barge', 'Inland barge'],
  ['pipeline', 'Pipeline batch'],
  ['rail', 'Railcar block'],
  ['truck', 'Truck load'],
  ['tank_transfer', 'In-terminal tank transfer'],
] as const;

export const parcelStages = [
  ['planned', 'Planned'],
  ['nominated', 'Nominated'],
  ['scheduled', 'Scheduled'],
  ['in_transit', 'In transit'],
  ['actualized', 'Actualized'],
  ['cancelled', 'Cancelled'],
] as const;

export const measurementRoles = [
  ['load_shore', 'Load shore / LACT'],
  ['load_vessel', 'Load vessel ullage'],
  ['discharge_vessel', 'Discharge vessel ullage'],
  ['discharge_shore', 'Discharge shore / outturn'],
  ['in_tank_gauge', 'In-tank gauge'],
] as const;

export const commodityGroups = [
  ['crude_oil', 'Crude oil (Table 6A / 54A)'],
  ['refined_products', 'Refined products (Table 6B / 54B)'],
  ['lubricating_oils', 'Lubricating oils (Table 6D / 54D)'],
] as const;

export const temperatureScales = [
  ['fahrenheit', '°F (Fahrenheit)'],
  ['celsius', '°C (Celsius)'],
] as const;

export const densityBases = [
  ['api_60f', 'API gravity at 60°F'],
  ['density_60f_kg_m3', 'Base density at 60°F (kg/m³)'],
  ['relative_density_60f', 'Relative density (SG 60/60°F)'],
  ['observed_api', 'Observed API gravity'],
  ['observed_density_kg_m3', 'Observed density (kg/m³)'],
] as const;

export const allocationRoles = [
  ['supply', 'Supply (purchase trade)'],
  ['sale', 'Sale (disposition trade)'],
  ['owned_inventory', 'Owned inventory'],
] as const;

export const custodySides = [
  ['origin', 'Origin custody point'],
  ['destination', 'Destination custody point'],
] as const;

export type LegalEntityChoice = { id: string; revision: number; name: string };
export type DeliveryPointChoice = {
  deliveryReferenceCatalogId: string;
  deliveryReferenceRevisionId: string;
  commodityCode: string;
  gradeCode: string;
  gradeName: string;
  quantityCode: string;
  unitCode: string;
  unitSymbol: string;
  facilityCode: string;
  facilityName: string;
  custodyPointCode: string;
  custodyPointName: string;
};

export type ParcelDirectoryRow = {
  id: string;
  parcelKey: string;
  parentParcelId: string | null;
  parentParcelKey: string | null;
  transportMode: string;
  legalEntityId: string;
  legalEntityName: string;
  gradeCode: string;
  gradeName: string;
  quantityCode: string;
  unitSymbol: string;
  originFacility: string;
  originPoint: string;
  destinationFacility: string;
  destinationPoint: string;
  stage: string;
  liftingFrom: string;
  liftingTo: string;
  carrierReference: string;
  plannedQuantity: string;
  supplyGoverningQuantity: string;
  dispositionGoverningQuantity: string;
  splitOutQuantity: string;
  supplyAllocated: string;
  dispositionAllocated: string;
  stateVersion: number;
  effectiveAt: string;
};

export type CompatibleTradeChoice = {
  nativeEvents?: {id:string;kind:string;businessKey:string;quantity:string}[];
  tradeId: string;
  tradeRevision: number;
  tradeReference: string;
  direction: number;
  facilityCode: string;
  custodyPointCode: string;
  matchesOrigin: boolean;
  matchesDestination: boolean;
  contractQuantity: string;
  otherAllocatedQuantity: string;
  remainingAvailable: string;
  effectiveAt: string;
};

export type MeasurementRow = {
  id: string;
  role: string;
  ticketKey: string;
  revision: number;
  previousId: string | null;
  method: string;
  observedAt: string;
  commodityGroup: string | null;
  grossObservedVolume: string | null;
  observedTemperature: string | null;
  temperatureScale: string | null;
  gaugePressurePsi: string | null;
  densityBasis: string | null;
  densityInput: string | null;
  glassHydrometerCorrection: boolean | null;
  bswPercent: string | null;
  meterFactor: string | null;
  vcfDecimalPlaces: number | null;
  volumeDecimalPlaces: number | null;
  obqRobVolume: string | null;
  density60: string | null;
  api60: string | null;
  ctl: string | null;
  cpl: string | null;
  vcf: string | null;
  grossStandardVolume: string | null;
  netStandardVolume: string;
  effectiveAt: string;
  evidence: string;
};

export type DiscrepancyRow = {
  code: string;
  label: string;
  baselineRole: string;
  comparisonRole: string;
  baselineQuantity: string | null;
  comparisonQuantity: string | null;
  deltaVolume: string | null;
  deltaPercent: string | null;
  state: string;
  basis: string;
};

export type ParcelBalances = {
  stage: string;
  stageRevision: number;
  plannedQuantity: string;
  supplyGoverningQuantity: string;
  dispositionGoverningQuantity: string;
  supplyGoverningStale: boolean;
  dispositionGoverningStale: boolean;
  totalSplitOut: string;
  netSupplyCapacity: string;
  netDispositionCapacity: string;
  supplyAllocated: string;
  supplyUnallocated: string;
  saleAllocated: string;
  ownedInventoryAllocated: string;
  dispositionUnallocated: string;
  commercialBasisVariance: string;
  activeRoleTotals: Record<string, string>;
};

export type ParcelDirectoryResponse = {
  profile: string;
  ownerId: string;
  context: { contextId: string; effectiveOn: string; knownAt: string };
  at: string;
  historical: boolean;
  canWrite: boolean;
  totalCount: number;
  page: number;
  pageSize: number;
  hasMore: boolean;
  parcels: ParcelDirectoryRow[];
  choices: {
    legalEntities: LegalEntityChoice[];
    deliveryPoints: DeliveryPointChoice[];
  };
};

export type ParcelDetailResponse = {
  profile: string;
  ownerId: string;
  context: { contextId: string; effectiveOn: string; knownAt: string };
  at: string;
  historical: boolean;
  canWrite: boolean;
  stateVersion: number;
  hasFutureHeads: boolean;
  parcel: {
    id: string;
    parcelKey: string;
    parentParcelId: string | null;
    parentParcelKey: string | null;
    parentSplitId: string | null;
    transportMode: string;
    legalEntityId: string;
    legalEntityRevision: number;
    legalEntityName: string;
    deliveryReferenceCatalogId: string;
    deliveryReferenceRevisionId: string;
    commodityCode: string;
    gradeCode: string;
    gradeName: string;
    quantityCode: string;
    unitSymbol: string;
    originFacilityCode: string;
    originFacilityName: string;
    originCustodyPointCode: string;
    originCustodyPointName: string;
    destinationFacilityCode: string;
    destinationFacilityName: string;
    destinationCustodyPointCode: string;
    destinationCustodyPointName: string;
    effectiveAt: string;
  };
  assessment: {
    profile: string;
    activities: { sourceId: string; stage: string; label: string; geometry: { kind: string; from: string; through: string | null }; quantity: string }[];
    measures: { code: string; label: string; value: string }[];
    constraints: { code: string; label: string; state: string; observed: string | null; limit: string | null; residual: string | null; basis: string }[];
  };
  assessmentQuantityLabel: string;
  balances: ParcelBalances;
  discrepancies: DiscrepancyRow[];
  stages: { id: string; revision: number; previousId: string | null; stage: string; liftingFrom: string; liftingTo: string; quantity: string; carrierReference: string; discrepancyTolerancePercent: string | null; effectiveAt: string; evidence: string }[];
  splits: { id: string; parentStageId: string; childParcelId: string; childParcelKey: string; quantity: string; effectiveAt: string; evidence: string }[];
  children: { id: string; parentStageId: string; childParcelId: string; childParcelKey: string; quantity: string; effectiveAt: string; evidence: string }[];
  measurements: MeasurementRow[];
  activeMeasurementIds: string[];
  governingSelections: { id: string; revision: number; supplyBasisKind: string; supplyMeasurementId: string | null; dispositionBasisKind: string; dispositionMeasurementId: string | null; effectiveAt: string; evidence: string }[];
  currentGoverning: { id: string; revision: number; supplyBasisKind: string; supplyMeasurementId: string | null; dispositionBasisKind: string; dispositionMeasurementId: string | null };
  allocationPlans: { id: string; revision: number; kind: string; effectiveAt: string; evidence: string; lines: { ordinal: number; role: string; custodySide: string; tradeId: string | null; tradeRevision: number | null; tradeReference: string | null; quantity: string; nativeEventId?: string | null }[] }[];
  currentAllocationPlanId: string | null;
  currentAllocationPlanIsRelease: boolean;
  choices: {
    supplyTrades: CompatibleTradeChoice[];
    saleTrades: CompatibleTradeChoice[];
    deliveryPoints: DeliveryPointChoice[];
    activeMeasurements: { id: string; role: string; ticketKey: string; revision: number; method: string; observedAt: string; netStandardVolume: string }[];
  };
};

export type ParcelPreviewResponse = {
  profile: string;
  ownerId: string;
  operationId: string;
  kind: string;
  parcelId: string;
  effectiveAt: string;
  command: Record<string, unknown>;
  computedMeasurement: {
    method: string;
    density60KgM3: string | null;
    api60: string | null;
    ctl: string | null;
    cpl: string | null;
    vcf: string | null;
    grossStandardVolume: string | null;
    netStandardVolume: string;
    bswPercent: string | null;
    obqRobVolume: string | null;
  } | null;
  outcome: Record<string, unknown>;
  acknowledgement: boolean;
  preview: {
    balances: ParcelBalances;
    discrepancies: DiscrepancyRow[];
    stateVersion: number;
  } | null;
};

export function labelOf(entries: readonly (readonly [string, string])[], value: string): string {
  return entries.find(([code]) => code === value)?.[1] ?? value;
}

export function deliveryPointKey(point: DeliveryPointChoice): string {
  return [
    point.deliveryReferenceCatalogId,
    point.deliveryReferenceRevisionId,
    point.commodityCode,
    point.gradeCode,
    point.facilityCode,
    point.custodyPointCode,
  ].join('|');
}

export function deliveryPointLabel(point: DeliveryPointChoice): string {
  return `${point.gradeName} · ${point.facilityName} / ${point.custodyPointName} (${point.unitSymbol})`;
}

export function nullableDecimal(raw: string): string | null {
  const trimmed = raw.trim();
  return trimmed === '' ? null : trimmed;
}

function requireChoice(raw: string | undefined, label: string): string {
  const trimmed = (raw ?? '').trim();
  if (!trimmed) throw Error(`Choose an explicit ${label}.`);
  return trimmed;
}

function requireExactInt(raw: number | string | undefined, label: string, min: number, max: number): number {
  const text = raw === undefined ? '' : String(raw).trim();
  if (!/^-?\d+$/.test(text)) throw Error(`Supply an explicit integer between ${min} and ${max} for ${label}.`);
  const parsed = Number(text);
  if (!Number.isSafeInteger(parsed) || parsed < min || parsed > max)
    throw Error(`Supply an explicit integer between ${min} and ${max} for ${label}.`);
  return parsed;
}

export function buildCreateCommand(input: {
  parcelKey: string;
  transportMode: string;
  entity: LegalEntityChoice;
  origin: DeliveryPointChoice;
  destination: DeliveryPointChoice;
  stage: string;
  liftingFrom: string;
  liftingTo: string;
  quantity: string;
  carrierReference: string;
  discrepancyTolerancePercent: string;
  evidence: string;
}): Record<string, unknown> {
  const transportMode = requireChoice(input.transportMode, 'transport mode');
  const stage = requireChoice(input.stage, 'initial stage');
  if (
    input.origin.deliveryReferenceCatalogId !== input.destination.deliveryReferenceCatalogId ||
    input.origin.deliveryReferenceRevisionId !== input.destination.deliveryReferenceRevisionId ||
    input.origin.commodityCode !== input.destination.commodityCode ||
    input.origin.gradeCode !== input.destination.gradeCode
  ) {
    throw Error('Origin and destination delivery points must belong to the same exact grade and reference revision.');
  }
  return {
    kind: 'create',
    parcelKey: input.parcelKey.trim(),
    transportMode,
    legalEntityId: input.entity.id,
    legalEntityRevision: input.entity.revision,
    deliveryReferenceCatalogId: input.origin.deliveryReferenceCatalogId,
    deliveryReferenceRevisionId: input.origin.deliveryReferenceRevisionId,
    commodityCode: input.origin.commodityCode,
    gradeCode: input.origin.gradeCode,
    originFacilityCode: input.origin.facilityCode,
    originCustodyPointCode: input.origin.custodyPointCode,
    destinationFacilityCode: input.destination.facilityCode,
    destinationCustodyPointCode: input.destination.custodyPointCode,
    stage,
    liftingFrom: input.liftingFrom,
    liftingTo: input.liftingTo,
    quantity: input.quantity.trim(),
    carrierReference: input.carrierReference.trim(),
    discrepancyTolerancePercent: nullableDecimal(input.discrepancyTolerancePercent),
    evidence: input.evidence.trim(),
  };
}

export function buildMeasureCommand(input: {
  parcelId: string;
  expectedStateVersion: number;
  role: string;
  ticketKey: string;
  expectedPreviousMeasurementId: string | null;
  observedAt: string;
  method: string;
  netStandardVolume?: string;
  grossStandardVolume?: string;
  commodityGroup?: string;
  grossObservedVolume?: string;
  observedTemperature?: string;
  temperatureScale?: string;
  gaugePressurePsi?: string;
  densityBasis?: string;
  densityInput?: string;
  glassHydrometerCorrection?: boolean;
  bswPercent: string;
  meterFactor?: string;
  vcfDecimalPlaces?: number | string;
  volumeDecimalPlaces?: number | string;
  obqRobVolume: string;
  evidence: string;
}): Record<string, unknown> {
  const role = requireChoice(input.role, 'custody role');
  const method = requireChoice(input.method, 'measurement method');
  const base = {
    kind: 'measure',
    parcelId: input.parcelId,
    expectedStateVersion: input.expectedStateVersion,
    role,
    ticketKey: input.ticketKey.trim(),
    expectedPreviousMeasurementId: input.expectedPreviousMeasurementId,
    observedAt: input.observedAt,
    method,
    obqRobVolume: nullableDecimal(input.obqRobVolume),
    evidence: input.evidence.trim(),
  };
  if (method === directMeasurementMethod) {
    return {
      ...base,
      netStandardVolume: (input.netStandardVolume ?? '').trim(),
      grossStandardVolume: nullableDecimal(input.grossStandardVolume ?? ''),
      bswPercent: nullableDecimal(input.bswPercent),
    };
  }
  if (method === apiMpms111Method) {
    return {
      ...base,
      commodityGroup: requireChoice(input.commodityGroup, 'API MPMS 11.1 commodity group'),
      grossObservedVolume: (input.grossObservedVolume ?? '').trim(),
      observedTemperature: (input.observedTemperature ?? '').trim(),
      temperatureScale: requireChoice(input.temperatureScale, 'temperature scale'),
      gaugePressurePsi: (input.gaugePressurePsi ?? '').trim(),
      densityBasis: requireChoice(input.densityBasis, 'density or gravity basis'),
      densityInput: (input.densityInput ?? '').trim(),
      glassHydrometerCorrection: Boolean(input.glassHydrometerCorrection),
      bswPercent: input.bswPercent.trim(),
      meterFactor: (input.meterFactor ?? '').trim(),
      vcfDecimalPlaces: requireExactInt(input.vcfDecimalPlaces, 'VCF decimal places', 4, 8),
      volumeDecimalPlaces: requireExactInt(input.volumeDecimalPlaces, 'volume decimal places', 0, 6),
    };
  }
  throw Error('Choose an explicit measurement method.');
}

export function buildAllocationCommand(input: {
  parcelId: string;
  expectedStateVersion: number;
  expectedAllocationPlanId: string | null;
  lines: { role: string; custodySide: string; tradeId: string | null; tradeRevision: number | null; quantity: string; nativeEventId?:string|null }[];
  evidence: string;
}): Record<string, unknown> {
  if (!input.lines.length) throw Error('Add at least one explicit allocation line.');
  return {
    kind: 'allocate',
    parcelId: input.parcelId,
    expectedStateVersion: input.expectedStateVersion,
    expectedAllocationPlanId: input.expectedAllocationPlanId,
    lines: input.lines.map(line => {
      const role = requireChoice(line.role, 'allocation role');
      const custodySide = requireChoice(line.custodySide, 'custody side');
      return {
        role,
        custodySide,
        tradeId: role === 'owned_inventory' ? null : line.tradeId,
        tradeRevision: role === 'owned_inventory' ? null : line.tradeRevision,
        quantity: line.quantity.trim(),
        ...(role!=='owned_inventory'&&line.nativeEventId?{nativeEventId:line.nativeEventId}:{}),
      };
    }),
    evidence: input.evidence.trim(),
  };
}
