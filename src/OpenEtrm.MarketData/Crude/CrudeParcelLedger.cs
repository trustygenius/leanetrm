using System.Collections.Immutable;
using System.Numerics;
using OpenEtrm.MarketData.Trading;

namespace OpenEtrm.MarketData.Crude;

public enum CrudeTransportMode
{
    MarineVessel = 1,
    InlandBarge = 2,
    Pipeline = 3,
    Rail = 4,
    Truck = 5,
    TankTransfer = 6
}

public enum CrudeParcelStageKind
{
    Planned = 1,
    Nominated = 2,
    Scheduled = 3,
    InTransit = 4,
    Actualized = 5,
    Cancelled = 6
}

public enum CrudeMeasurementRole
{
    LoadShore = 1,
    LoadVessel = 2,
    DischargeVessel = 3,
    DischargeShore = 4,
    InTankGauge = 5
}

public enum CrudeGoverningBasisKind
{
    PlannedSchedule = 1,
    MeasurementTicket = 2
}

public enum CrudeAllocationRole
{
    Supply = 1,
    Sale = 2,
    OwnedInventory = 3
}

public enum CrudeCustodySide
{
    Origin = 1,
    Destination = 2
}

public sealed record CrudeParcelIdentity(
    Guid ParcelId,
    string ParcelKey,
    Guid? ParentParcelId,
    Guid? ParentSplitId,
    CrudeTransportMode TransportMode,
    Guid OwnerLegalEntityId,
    int OwnerLegalEntityRevision,
    ReferenceKey Commodity,
    ReferenceKey Grade,
    QuantitySpecification Quantity,
    CrudeDeliveryLocation Origin,
    CrudeDeliveryLocation Destination);

public sealed record CrudeParcelStageRevision(
    Guid Id,
    int Revision,
    Guid? PreviousId,
    CrudeParcelStageKind Stage,
    DateTimeOffset LiftingFrom,
    DateTimeOffset LiftingTo,
    Quantity PlannedQuantity,
    string CarrierReference,
    ExactDecimal? DiscrepancyTolerancePercent,
    DateTimeOffset EffectiveAt,
    string Evidence);

public sealed record CrudeParcelSplitOut(
    Guid Id,
    Guid ParentStageId,
    Guid ChildParcelId,
    Quantity Quantity,
    DateTimeOffset EffectiveAt,
    string Evidence);

public sealed record CrudeParcelMeasurement(
    Guid Id,
    CrudeMeasurementRole Role,
    string TicketKey,
    int Revision,
    Guid? PreviousId,
    DateTimeOffset ObservedAt,
    PetroleumMeasurementResult Result,
    DateTimeOffset EffectiveAt,
    string Evidence);

public sealed record CrudeParcelGoverningSelection(
    Guid Id,
    int Revision,
    Guid? PreviousId,
    CrudeGoverningBasisKind SupplyBasisKind,
    Guid? SupplyMeasurementId,
    CrudeGoverningBasisKind DispositionBasisKind,
    Guid? DispositionMeasurementId,
    DateTimeOffset EffectiveAt,
    string Evidence);

public sealed record CrudeParcelTradeSource(
    Guid TradeId,
    int TradeRevision,
    int Direction,
    Guid OwnerLegalEntityId,
    int OwnerLegalEntityRevision,
    ReferenceKey Commodity,
    ReferenceKey Grade,
    ReferenceKey Quantity,
    CrudeDeliveryLocation Location,
    Quantity ContractQuantity,
    Quantity OtherAllocatedQuantity,
    DateTimeOffset EffectiveAt);

public sealed record CrudeParcelAllocationLine(
    CrudeAllocationRole Role,
    CrudeCustodySide CustodySide,
    Guid? TradeId,
    int? TradeRevision,
    Quantity Quantity);

public sealed record CrudeParcelAllocationPlan(
    Guid Id,
    int Revision,
    Guid? PreviousId,
    bool IsRelease,
    ImmutableArray<CrudeParcelAllocationLine> Lines,
    DateTimeOffset EffectiveAt,
    string Evidence);

public sealed record CrudeParcelDiscrepancy(
    string Code,
    string Label,
    CrudeMeasurementRole BaselineRole,
    CrudeMeasurementRole ComparisonRole,
    Quantity? BaselineQuantity,
    Quantity? ComparisonQuantity,
    ExactDecimal? DeltaVolume,
    ExactDecimal? DeltaPercent,
    string State,
    string Basis);

public sealed record CrudeParcelAssessment(
    CrudeParcelIdentity Parcel,
    CrudeParcelStageRevision CurrentStage,
    CrudeParcelGoverningSelection CurrentGoverning,
    Quantity SupplyGoverningQuantity,
    Quantity DispositionGoverningQuantity,
    bool SupplyGoverningStale,
    bool DispositionGoverningStale,
    Quantity TotalSplitOut,
    Quantity NetSupplyCapacity,
    Quantity NetDispositionCapacity,
    Quantity SupplyAllocated,
    Quantity SupplyUnallocated,
    Quantity SaleAllocated,
    Quantity OwnedInventoryAllocated,
    Quantity DispositionUnallocated,
    ExactDecimal CommercialBasisVariance,
    ImmutableDictionary<CrudeMeasurementRole, Quantity> ActiveRoleTotals,
    ImmutableArray<CrudeParcelMeasurement> ActiveMeasurements,
    ImmutableArray<CrudeParcelDiscrepancy> Discrepancies,
    CrudeParcelAllocationPlan? CurrentAllocationPlan);

// Pure managed kernel for physical crude/liquids parcels, scheduling stages,
// splits, multi-role custody measurement discrepancies, explicit governing
// basis resolution, and many-to-many trade/stock allocation conservation.
public static class CrudeParcelLedger
{
    public const string Implementation = "crude_parcel_movement_v1";

    public static CrudeTransportMode ParseTransportMode(string value) => value switch
    {
        "marine_vessel" => CrudeTransportMode.MarineVessel,
        "inland_barge" => CrudeTransportMode.InlandBarge,
        "pipeline" => CrudeTransportMode.Pipeline,
        "rail" => CrudeTransportMode.Rail,
        "truck" => CrudeTransportMode.Truck,
        "tank_transfer" => CrudeTransportMode.TankTransfer,
        _ => throw new MarketDataException("crude_parcel_input", "Choose an explicit transport mode: marine_vessel, inland_barge, pipeline, rail, truck, or tank_transfer.")
    };

    public static string FormatTransportMode(CrudeTransportMode value) => value switch
    {
        CrudeTransportMode.MarineVessel => "marine_vessel",
        CrudeTransportMode.InlandBarge => "inland_barge",
        CrudeTransportMode.Pipeline => "pipeline",
        CrudeTransportMode.Rail => "rail",
        CrudeTransportMode.Truck => "truck",
        CrudeTransportMode.TankTransfer => "tank_transfer",
        _ => throw new MarketDataException("crude_parcel_input", "Unsupported transport mode.")
    };

    public static CrudeParcelStageKind ParseStage(string value) => value switch
    {
        "planned" => CrudeParcelStageKind.Planned,
        "nominated" => CrudeParcelStageKind.Nominated,
        "scheduled" => CrudeParcelStageKind.Scheduled,
        "in_transit" => CrudeParcelStageKind.InTransit,
        "actualized" => CrudeParcelStageKind.Actualized,
        "cancelled" => CrudeParcelStageKind.Cancelled,
        _ => throw new MarketDataException("crude_parcel_stage", "Choose an explicit parcel stage: planned, nominated, scheduled, in_transit, actualized, or cancelled.")
    };

    public static string FormatStage(CrudeParcelStageKind value) => value switch
    {
        CrudeParcelStageKind.Planned => "planned",
        CrudeParcelStageKind.Nominated => "nominated",
        CrudeParcelStageKind.Scheduled => "scheduled",
        CrudeParcelStageKind.InTransit => "in_transit",
        CrudeParcelStageKind.Actualized => "actualized",
        CrudeParcelStageKind.Cancelled => "cancelled",
        _ => throw new MarketDataException("crude_parcel_stage", "Unsupported parcel stage.")
    };

    public static CrudeMeasurementRole ParseMeasurementRole(string value) => value switch
    {
        "load_shore" => CrudeMeasurementRole.LoadShore,
        "load_vessel" => CrudeMeasurementRole.LoadVessel,
        "discharge_vessel" => CrudeMeasurementRole.DischargeVessel,
        "discharge_shore" => CrudeMeasurementRole.DischargeShore,
        "in_tank_gauge" => CrudeMeasurementRole.InTankGauge,
        _ => throw new MarketDataException("crude_parcel_measurement", "Choose an explicit measurement role: load_shore, load_vessel, discharge_vessel, discharge_shore, or in_tank_gauge.")
    };

    public static string FormatMeasurementRole(CrudeMeasurementRole value) => value switch
    {
        CrudeMeasurementRole.LoadShore => "load_shore",
        CrudeMeasurementRole.LoadVessel => "load_vessel",
        CrudeMeasurementRole.DischargeVessel => "discharge_vessel",
        CrudeMeasurementRole.DischargeShore => "discharge_shore",
        CrudeMeasurementRole.InTankGauge => "in_tank_gauge",
        _ => throw new MarketDataException("crude_parcel_measurement", "Unsupported measurement role.")
    };

    public static CrudeGoverningBasisKind ParseGoverningBasis(string value) => value switch
    {
        "planned_schedule" => CrudeGoverningBasisKind.PlannedSchedule,
        "measurement_ticket" => CrudeGoverningBasisKind.MeasurementTicket,
        _ => throw new MarketDataException("crude_parcel_governing", "Choose an explicit governing basis: planned_schedule or measurement_ticket.")
    };

    public static string FormatGoverningBasis(CrudeGoverningBasisKind value) => value switch
    {
        CrudeGoverningBasisKind.PlannedSchedule => "planned_schedule",
        CrudeGoverningBasisKind.MeasurementTicket => "measurement_ticket",
        _ => throw new MarketDataException("crude_parcel_governing", "Unsupported governing basis.")
    };

    public static CrudeAllocationRole ParseAllocationRole(string value) => value switch
    {
        "supply" => CrudeAllocationRole.Supply,
        "sale" => CrudeAllocationRole.Sale,
        "owned_inventory" => CrudeAllocationRole.OwnedInventory,
        _ => throw new MarketDataException("crude_parcel_allocation", "Choose an explicit allocation role: supply, sale, or owned_inventory.")
    };

    public static string FormatAllocationRole(CrudeAllocationRole value) => value switch
    {
        CrudeAllocationRole.Supply => "supply",
        CrudeAllocationRole.Sale => "sale",
        CrudeAllocationRole.OwnedInventory => "owned_inventory",
        _ => throw new MarketDataException("crude_parcel_allocation", "Unsupported allocation role.")
    };

    public static CrudeCustodySide ParseCustodySide(string value) => value switch
    {
        "origin" => CrudeCustodySide.Origin,
        "destination" => CrudeCustodySide.Destination,
        _ => throw new MarketDataException("crude_parcel_allocation", "Choose an explicit custody side: origin or destination.")
    };

    public static string FormatCustodySide(CrudeCustodySide value) => value switch
    {
        CrudeCustodySide.Origin => "origin",
        CrudeCustodySide.Destination => "destination",
        _ => throw new MarketDataException("crude_parcel_allocation", "Unsupported custody side.")
    };

    public static bool CanTransition(CrudeParcelStageKind from, CrudeParcelStageKind to)
    {
        if (!Enum.IsDefined(from) || !Enum.IsDefined(to)) return false;
        if (from == CrudeParcelStageKind.Cancelled) return false;
        if (to == CrudeParcelStageKind.Cancelled) return true;
        return (int)to >= (int)from;
    }

    public static CrudeParcelAssessment Assess(
        CrudeParcelIdentity parcel,
        ImmutableArray<CrudeParcelStageRevision> stages,
        ImmutableArray<CrudeParcelSplitOut> splits,
        ImmutableArray<CrudeParcelMeasurement> measurements,
        ImmutableArray<CrudeParcelGoverningSelection> governingSelections,
        ImmutableArray<CrudeParcelAllocationPlan> allocationPlans,
        ImmutableArray<CrudeParcelTradeSource> tradeSources,
        DateTimeOffset asOf)
    {
        if (parcel is null || parcel.ParcelId == Guid.Empty || string.IsNullOrWhiteSpace(parcel.ParcelKey) ||
            !Enum.IsDefined(parcel.TransportMode) || parcel.OwnerLegalEntityId == Guid.Empty || parcel.OwnerLegalEntityRevision < 1 ||
            parcel.Quantity is null || parcel.Origin is null || parcel.Destination is null ||
            (parcel.ParentParcelId is null) != (parcel.ParentSplitId is null) ||
            !TradingInstant.IsSupported(asOf) ||
            stages.IsDefaultOrEmpty || splits.IsDefault || measurements.IsDefault ||
            governingSelections.IsDefaultOrEmpty || allocationPlans.IsDefault || tradeSources.IsDefault)
            throw new MarketDataException("crude_parcel_input", "Supply complete explicit parcel identity, stages, governing basis and operational evidence.");

        var spec = parcel.Quantity.Key;
        var orderedStages = stages.OrderBy(s => s.Revision).ToImmutableArray();
        var stageIds = new HashSet<Guid>();
        CrudeParcelStageRevision? priorStage = null;
        foreach (var stage in orderedStages)
        {
            if (stage.Id == Guid.Empty || stage.Revision != (priorStage?.Revision ?? 0) + 1 ||
                stage.PreviousId != priorStage?.Id || !Enum.IsDefined(stage.Stage) ||
                !TradingInstant.IsSupported(stage.LiftingFrom) || !TradingInstant.IsSupported(stage.LiftingTo) ||
                stage.LiftingFrom >= stage.LiftingTo ||
                !TradingInstant.IsSupported(stage.EffectiveAt) || stage.EffectiveAt > asOf ||
                stage.PlannedQuantity.Specification != spec || stage.PlannedQuantity.Amount.CompareTo(default) <= 0 ||
                string.IsNullOrWhiteSpace(stage.Evidence))
                throw new MarketDataException("crude_parcel_stage", "Parcel stage revisions must form a monotonic, valid UTC schedule chain.");
            if (stage.DiscrepancyTolerancePercent is { } tol &&
                (tol.CompareTo(default) < 0 || tol.CompareTo(ExactDecimal.Parse("100")) > 0))
                throw new MarketDataException("crude_parcel_stage", "Discrepancy tolerance percentage must lie in [0, 100].");
            if (priorStage is not null)
            {
                if (stage.EffectiveAt < priorStage.EffectiveAt)
                    throw new MarketDataException("crude_parcel_stage", "Parcel stage revisions cannot precede an earlier stage revision.");
                if (!CanTransition(priorStage.Stage, stage.Stage))
                    throw new MarketDataException("crude_parcel_stage",
                        $"Parcel stage cannot transition from {FormatStage(priorStage.Stage)} to {FormatStage(stage.Stage)}.");
            }
            if (!stageIds.Add(stage.Id))
                throw new MarketDataException("crude_parcel_stage", "Duplicate parcel stage identity.");
            priorStage = stage;
        }
        var firstStage = orderedStages[0];
        var currentStage = orderedStages[^1];

        // Validate measurements and build exact active latest ticket per (Role, TicketKey)
        var measurementById = new Dictionary<Guid, CrudeParcelMeasurement>();
        var byTicket = new Dictionary<(CrudeMeasurementRole Role, string TicketKey), List<CrudeParcelMeasurement>>();
        foreach (var m in measurements)
        {
            if (m.Id == Guid.Empty || !Enum.IsDefined(m.Role) || string.IsNullOrWhiteSpace(m.TicketKey) ||
                m.Revision < 1 || !TradingInstant.IsSupported(m.ObservedAt) || !TradingInstant.IsSupported(m.EffectiveAt) ||
                m.ObservedAt > m.EffectiveAt || m.EffectiveAt > asOf || m.Result is null ||
                m.Result.NetStandardVolume.CompareTo(default) <= 0 || string.IsNullOrWhiteSpace(m.Evidence))
                throw new MarketDataException("crude_parcel_measurement", "Supply complete valid custody measurement tickets with observedAt <= effectiveAt.");
            if (!measurementById.TryAdd(m.Id, m))
                throw new MarketDataException("crude_parcel_measurement", "Duplicate measurement ticket identity.");
            var ticketId = (m.Role, m.TicketKey.Trim());
            if (!byTicket.TryGetValue(ticketId, out var chain)) byTicket[ticketId] = chain = [];
            chain.Add(m);
        }

        var activeMeasurementsBuilder = ImmutableArray.CreateBuilder<CrudeParcelMeasurement>();
        var activeIds = new HashSet<Guid>();
        foreach (var (_, chain) in byTicket.OrderBy(kv => kv.Key.Role).ThenBy(kv => kv.Key.TicketKey, StringComparer.Ordinal))
        {
            var ordered = chain.OrderBy(m => m.Revision).ToArray();
            CrudeParcelMeasurement? prev = null;
            foreach (var m in ordered)
            {
                if (m.Revision != (prev?.Revision ?? 0) + 1 || m.PreviousId != prev?.Id ||
                    (prev is not null && m.EffectiveAt < prev.EffectiveAt))
                    throw new MarketDataException("crude_parcel_measurement", "Custody ticket revisions must form a contiguous forward-effective chain.");
                prev = m;
            }
            activeMeasurementsBuilder.Add(ordered[^1]);
            activeIds.Add(ordered[^1].Id);
        }
        var activeMeasurements = activeMeasurementsBuilder.ToImmutable();

        var roleTotalsBuilder = ImmutableDictionary.CreateBuilder<CrudeMeasurementRole, Quantity>();
        foreach (var group in activeMeasurements.GroupBy(m => m.Role))
        {
            var sum = group.Aggregate(default(ExactDecimal), (acc, m) => acc + m.Result.NetStandardVolume);
            roleTotalsBuilder.Add(group.Key, new(sum, spec));
        }
        var activeRoleTotals = roleTotalsBuilder.ToImmutable();

        // Validate governing selections chain
        var orderedGoverning = governingSelections.OrderBy(g => g.Revision).ToImmutableArray();
        CrudeParcelGoverningSelection? prevGov = null;
        foreach (var g in orderedGoverning)
        {
            if (g.Id == Guid.Empty || g.Revision != (prevGov?.Revision ?? 0) + 1 || g.PreviousId != prevGov?.Id ||
                !Enum.IsDefined(g.SupplyBasisKind) || !Enum.IsDefined(g.DispositionBasisKind) ||
                !TradingInstant.IsSupported(g.EffectiveAt) || g.EffectiveAt > asOf ||
                (prevGov is not null && g.EffectiveAt < prevGov.EffectiveAt) ||
                string.IsNullOrWhiteSpace(g.Evidence))
                throw new MarketDataException("crude_parcel_governing", "Governing basis selections must form a monotonic chain.");
            ValidateGoverningSelectionSide(g.SupplyBasisKind, g.SupplyMeasurementId, g.EffectiveAt, measurementById);
            ValidateGoverningSelectionSide(g.DispositionBasisKind, g.DispositionMeasurementId, g.EffectiveAt, measurementById);
            prevGov = g;
        }
        var currentGoverning = orderedGoverning[^1];

        var (supplyGoverningQty, supplyGoverningStale) = ResolveGoverningQuantity(
            currentGoverning.SupplyBasisKind, currentGoverning.SupplyMeasurementId, currentStage.PlannedQuantity, measurementById, activeIds, spec);
        var (dispositionGoverningQty, dispositionGoverningStale) = ResolveGoverningQuantity(
            currentGoverning.DispositionBasisKind, currentGoverning.DispositionMeasurementId, currentStage.PlannedQuantity, measurementById, activeIds, spec);

        // A split creates the child's immutable initial entitlement. Later schedules and
        // governing tickets cannot enlarge it; unselected measurements remain evidence.
        if (parcel.ParentSplitId is not null &&
            (orderedStages.Any(s => s.PlannedQuantity.Amount.CompareTo(firstStage.PlannedQuantity.Amount) > 0) ||
             supplyGoverningQty.Amount.CompareTo(firstStage.PlannedQuantity.Amount) > 0 ||
             dispositionGoverningQty.Amount.CompareTo(firstStage.PlannedQuantity.Amount) > 0))
            throw new MarketDataException("crude_parcel_conservation", "A split child's allocatable quantity cannot exceed its initial carved entitlement.");

        // Validate parcel splits and deduct from parent net allocatable capacity
        var stageById = orderedStages.ToDictionary(s => s.Id);
        var splitIds = new HashSet<Guid>();
        var totalSplitAmount = default(ExactDecimal);
        foreach (var split in splits)
        {
            if (split.Id == Guid.Empty || split.ChildParcelId == Guid.Empty || split.ChildParcelId == parcel.ParcelId ||
                !stageById.TryGetValue(split.ParentStageId, out var parentStage) || split.Quantity.Specification != spec ||
                split.Quantity.Amount.CompareTo(default) <= 0 || !TradingInstant.IsSupported(split.EffectiveAt) ||
                split.EffectiveAt < parentStage.EffectiveAt || split.EffectiveAt < firstStage.EffectiveAt ||
                split.EffectiveAt > asOf || string.IsNullOrWhiteSpace(split.Evidence) || !splitIds.Add(split.Id))
                throw new MarketDataException("crude_parcel_split", "Parcel split must reference a valid stage and positive child quantity at or after the parent stage effective time.");
            totalSplitAmount += split.Quantity.Amount;
        }
        if (currentStage.Stage == CrudeParcelStageKind.Cancelled && totalSplitAmount.CompareTo(default) > 0)
            throw new MarketDataException("crude_parcel_stage", "Cannot cancel a parcel that has split-out child parcels.");

        var netSupplyAmount = supplyGoverningQty.Amount - totalSplitAmount;
        var netDispositionAmount = dispositionGoverningQty.Amount - totalSplitAmount;
        if (netSupplyAmount.CompareTo(default) < 0 || netDispositionAmount.CompareTo(default) < 0)
            throw new MarketDataException("crude_parcel_conservation", "Total split-out parcel volume exceeds the governing parcel quantity.");
        var totalSplitOut = new Quantity(totalSplitAmount, spec);
        var netSupplyCapacity = new Quantity(netSupplyAmount, spec);
        var netDispositionCapacity = new Quantity(netDispositionAmount, spec);

        // Validate allocation plans chain & current complete-replacement plan
        var orderedPlans = allocationPlans.OrderBy(p => p.Revision).ToImmutableArray();
        CrudeParcelAllocationPlan? prevPlan = null;
        foreach (var plan in orderedPlans)
        {
            if (plan.Id == Guid.Empty || plan.Revision != (prevPlan?.Revision ?? 0) + 1 || plan.PreviousId != prevPlan?.Id ||
                plan.Lines.IsDefault || !TradingInstant.IsSupported(plan.EffectiveAt) || plan.EffectiveAt > asOf ||
                (prevPlan is not null && plan.EffectiveAt < prevPlan.EffectiveAt) ||
                string.IsNullOrWhiteSpace(plan.Evidence))
                throw new MarketDataException("crude_parcel_allocation", "Allocation plans must form a contiguous forward-effective chain.");
            if (plan.IsRelease && (plan.Lines.Length != 0 || prevPlan is null || prevPlan.IsRelease))
                throw new MarketDataException("crude_parcel_allocation", "An allocation release must supersede an active allocation plan with zero lines.");
            if (!plan.IsRelease && plan.Lines.Length == 0)
                throw new MarketDataException("crude_parcel_allocation", "An active allocation plan must contain at least one explicit line.");
            prevPlan = plan;
        }
        var currentPlan = orderedPlans.Length == 0 ? null : orderedPlans[^1];

        var tradeLookup = new Dictionary<(Guid TradeId, int Revision), CrudeParcelTradeSource>();
        foreach (var t in tradeSources)
        {
            if (t.TradeId == Guid.Empty || t.TradeRevision < 1 || t.Direction is not (-1 or 1) ||
                t.ContractQuantity.Amount.CompareTo(default) <= 0 || t.OtherAllocatedQuantity.Amount.CompareTo(default) < 0)
                throw new MarketDataException("crude_parcel_trade_compatibility", "Invalid crude trade capacity source.");
            tradeLookup[(t.TradeId, t.TradeRevision)] = t;
        }

        var supplyAllocatedAmount = default(ExactDecimal);
        var saleAllocatedAmount = default(ExactDecimal);
        var ownedAllocatedAmount = default(ExactDecimal);
        if (currentPlan is not null && !currentPlan.IsRelease)
        {
            if (currentStage.Stage == CrudeParcelStageKind.Cancelled)
                throw new MarketDataException("crude_parcel_stage", "Release active allocations before cancelling a parcel.");

            var seenTradeKeys = new HashSet<(CrudeAllocationRole Role, CrudeCustodySide Side, Guid? TradeId, int? Revision)>();
            var parcelTradeTotals = new Dictionary<(Guid TradeId, int Revision), ExactDecimal>();

            foreach (var line in currentPlan.Lines)
            {
                if (!Enum.IsDefined(line.Role) || !Enum.IsDefined(line.CustodySide) ||
                    line.Quantity.Specification != spec || line.Quantity.Amount.CompareTo(default) <= 0)
                    throw new MarketDataException("crude_parcel_allocation", "Allocation lines require positive quantities in the parcel specification.");
                var lineKey = (line.Role, line.CustodySide, line.TradeId, line.TradeRevision);
                if (!seenTradeKeys.Add(lineKey))
                    throw new MarketDataException("crude_parcel_allocation", "Duplicate allocation target line in complete-replacement plan.");

                if (line.Role == CrudeAllocationRole.OwnedInventory)
                {
                    if (line.TradeId is not null || line.TradeRevision is not null)
                        throw new MarketDataException("crude_parcel_allocation", "Owned inventory allocations must not reference a trade.");
                    ownedAllocatedAmount += line.Quantity.Amount;
                }
                else
                {
                    if (line.TradeId is not { } tid || tid == Guid.Empty || line.TradeRevision is not { } trev || trev < 1)
                        throw new MarketDataException("crude_parcel_allocation", "Supply and sale allocations must specify an exact booked trade revision.");
                    if (!tradeLookup.TryGetValue((tid, trev), out var trade))
                        throw new MarketDataException("crude_parcel_trade_compatibility", "Referenced trade revision is unavailable in the selected context.");
                    var expectedDirection = line.Role == CrudeAllocationRole.Supply ? 1 : -1;
                    var expectedLocation = line.CustodySide == CrudeCustodySide.Origin ? parcel.Origin : parcel.Destination;
                    if (trade.Direction != expectedDirection ||
                        trade.OwnerLegalEntityId != parcel.OwnerLegalEntityId ||
                        trade.OwnerLegalEntityRevision != parcel.OwnerLegalEntityRevision ||
                        trade.Commodity != parcel.Commodity ||
                        trade.Grade != parcel.Grade ||
                        trade.Quantity != spec ||
                        trade.Location != expectedLocation ||
                        trade.EffectiveAt > currentPlan.EffectiveAt)
                        throw new MarketDataException("crude_parcel_trade_compatibility",
                            "Allocated trade must match parcel legal entity, grade, quantity specification, direction, exact custody side location and effective time.");

                    parcelTradeTotals[(tid, trev)] = parcelTradeTotals.GetValueOrDefault((tid, trev)) + line.Quantity.Amount;
                    if (line.Role == CrudeAllocationRole.Supply) supplyAllocatedAmount += line.Quantity.Amount;
                    else saleAllocatedAmount += line.Quantity.Amount;
                }
            }

            foreach (var ((tid, trev), allocatedOnParcel) in parcelTradeTotals)
            {
                var trade = tradeLookup[(tid, trev)];
                if ((trade.OtherAllocatedQuantity.Amount + allocatedOnParcel).CompareTo(trade.ContractQuantity.Amount) > 0)
                    throw new MarketDataException("crude_parcel_trade_capacity",
                        "Combined allocations across parcels and legacy crude receipts exceed the booked trade contract quantity.");
            }
        }

        if (supplyAllocatedAmount.CompareTo(netSupplyAmount) > 0 ||
            (saleAllocatedAmount + ownedAllocatedAmount).CompareTo(netDispositionAmount) > 0)
            throw new MarketDataException("crude_parcel_conservation",
                "Parcel allocations exceed net allocatable parcel capacity.");

        var discrepancies = BuildDiscrepancies(activeRoleTotals, currentStage.DiscrepancyTolerancePercent);
        var commercialVariance = dispositionGoverningQty.Amount - supplyGoverningQty.Amount;

        return new(
            parcel, currentStage, currentGoverning,
            supplyGoverningQty, dispositionGoverningQty,
            supplyGoverningStale, dispositionGoverningStale,
            totalSplitOut, netSupplyCapacity, netDispositionCapacity,
            new(supplyAllocatedAmount, spec),
            new(netSupplyAmount - supplyAllocatedAmount, spec),
            new(saleAllocatedAmount, spec),
            new(ownedAllocatedAmount, spec),
            new(netDispositionAmount - saleAllocatedAmount - ownedAllocatedAmount, spec),
            commercialVariance,
            activeRoleTotals, activeMeasurements, discrepancies, currentPlan);
    }

    private static void ValidateGoverningSelectionSide(
        CrudeGoverningBasisKind kind, Guid? measurementId, DateTimeOffset governingEffectiveAt,
        Dictionary<Guid, CrudeParcelMeasurement> byId)
    {
        if (kind == CrudeGoverningBasisKind.PlannedSchedule)
        {
            if (measurementId is not null)
                throw new MarketDataException("crude_parcel_governing", "Planned schedule governing basis cannot reference a measurement ticket.");
        }
        else
        {
            if (measurementId is not { } id || !byId.TryGetValue(id, out var pinned))
                throw new MarketDataException("crude_parcel_governing", "Measurement governing basis must pin an exact recorded measurement ticket.");
            if (pinned.EffectiveAt > governingEffectiveAt)
                throw new MarketDataException("crude_parcel_governing", "Governing basis selection cannot precede its pinned measurement ticket's effective time.");
        }
    }

    private static (Quantity Quantity, bool Stale) ResolveGoverningQuantity(
        CrudeGoverningBasisKind kind, Guid? measurementId, Quantity plannedQuantity,
        Dictionary<Guid, CrudeParcelMeasurement> byId, HashSet<Guid> activeIds, ReferenceKey spec)
    {
        if (kind == CrudeGoverningBasisKind.PlannedSchedule)
            return (plannedQuantity, false);
        var pinned = byId[measurementId!.Value];
        return (new(pinned.Result.NetStandardVolume, spec), !activeIds.Contains(pinned.Id));
    }

    private static ImmutableArray<CrudeParcelDiscrepancy> BuildDiscrepancies(
        ImmutableDictionary<CrudeMeasurementRole, Quantity> roleTotals, ExactDecimal? tolerancePercent)
    {
        var pairs = new (string Code, string Label, CrudeMeasurementRole Baseline, CrudeMeasurementRole Comparison)[]
        {
            ("load_ship_vs_shore", "Load ship vs shore", CrudeMeasurementRole.LoadShore, CrudeMeasurementRole.LoadVessel),
            ("voyage_vessel_loss_gain", "Voyage vessel loss/gain", CrudeMeasurementRole.LoadVessel, CrudeMeasurementRole.DischargeVessel),
            ("discharge_ship_vs_shore", "Discharge ship vs shore", CrudeMeasurementRole.DischargeVessel, CrudeMeasurementRole.DischargeShore),
            ("load_to_discharge_shore", "Load-to-discharge shore transit", CrudeMeasurementRole.LoadShore, CrudeMeasurementRole.DischargeShore)
        };
        var builder = ImmutableArray.CreateBuilder<CrudeParcelDiscrepancy>(pairs.Length);
        foreach (var (code, label, baseRole, compRole) in pairs)
        {
            var hasBase = roleTotals.TryGetValue(baseRole, out var baseQty);
            var hasComp = roleTotals.TryGetValue(compRole, out var compQty);
            if (!hasBase || !hasComp)
            {
                builder.Add(new(code, label, baseRole, compRole, hasBase ? baseQty : null, hasComp ? compQty : null,
                    null, null, "unassessed", "missing_measurement_evidence"));
                continue;
            }
            var delta = compQty!.Amount - baseQty!.Amount;
            var pct = PetroleumMeasurement.RoundScaledQuotient(
                delta.ScaledValue * new BigInteger(100),
                baseQty.Amount.ScaledValue, 4);
            string state, basis;
            if (delta.CompareTo(default) == 0)
            {
                state = "within_limit";
                basis = "net_standard_volume";
            }
            else if (tolerancePercent is { } tol)
            {
                // Exact rational comparison |delta| / base * 100 <= tol without 4-dp rounding bias:
                // |delta.ScaledValue| * 100 * WorkingScale <= tol.ScaledValue * base.ScaledValue
                var lhs = BigInteger.Abs(delta.ScaledValue) * new BigInteger(100) * ExactDecimal.WorkingScale;
                var rhs = tol.ScaledValue * baseQty.Amount.ScaledValue;
                state = lhs <= rhs ? "within_limit" : "breached";
                basis = "explicit_tolerance_percent";
            }
            else
            {
                state = "unassessed";
                basis = "observed_variance_no_tolerance_policy";
            }
            builder.Add(new(code, label, baseRole, compRole, baseQty, compQty, delta, pct, state, basis));
        }
        return builder.ToImmutable();
    }
}
