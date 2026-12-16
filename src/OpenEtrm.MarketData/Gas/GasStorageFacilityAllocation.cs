using System.Collections.Immutable;
using OpenEtrm.MarketData.Trading;

namespace OpenEtrm.MarketData.Gas;

/// <summary>Direction of a physical storage facility movement allocated to commercial storage contracts (D604).</summary>
public enum GasStorageFacilityDirection
{
    Inject,
    Withdraw
}

/// <summary>One contract's allocated share of a physical storage facility movement on a specific booked gas day (D604).</summary>
public sealed record GasStorageFacilityAllocationClaim(
    Guid TradeId,
    Guid InstrumentId,
    int GasDayOrdinal,
    DateOnly GasDay,
    Quantity Quantity);

/// <summary>Exact conservation assessment for a physical storage facility movement across commercial storage contracts (D604).</summary>
public sealed record GasStorageFacilityAllocationAssessment(
    ExactQuantity Measured,
    ExactQuantity Allocated,
    ExactQuantity Unallocated,
    bool ExceedsMeasured,
    ImmutableArray<GasStorageFacilityAllocationClaim> Claims);

/// <summary>One commercial contract's own-trade projection of an allocated physical storage facility slice (D604).</summary>
public sealed record GasStorageFacilityAllocatedSlice(
    Guid PlanId,
    int PlanRevision,
    Guid ActivityId,
    string ActivityBusinessKey,
    int GasDayOrdinal,
    DateOnly GasDay,
    GasStorageFacilityDirection Direction,
    Quantity Quantity,
    bool ReconciliationRequired);

/// <summary>One completed gas day drafted from allocated physical facility activity with exact provenance (D604).</summary>
public sealed record GasStorageFacilityStatementDayDraft(
    int GasDayOrdinal,
    DateOnly GasDay,
    Quantity Injection,
    Quantity Withdrawal,
    ExactQuantity CalculatedClosing,
    string? ExactDecimalClosing,
    ImmutableArray<Guid> FacilityAllocationPlanIds,
    bool HasReconciliationRequired);

/// <summary>
/// Pure exact-conservation rules for allocating shared physical storage facility movements across
/// commercial gas storage contracts and deriving completed-day statement drafts with provenance (D604).
/// Never clips over-allocation, never silently nets opposite-direction flows on one gas day, and never
/// silently rounds non-terminating rational closing balances.
/// </summary>
public static class GasStorageFacilityAllocation
{
    private static readonly ExactDecimal MinusOne = ExactDecimal.Parse("-1");

    public static GasStorageFacilityDirection ParseDirection(string? direction) => direction switch
    {
        "inject" => GasStorageFacilityDirection.Inject,
        "withdraw" => GasStorageFacilityDirection.Withdraw,
        _ => throw new MarketDataException("gas_storage_input",
            "Specify the physical storage movement direction explicitly as inject or withdraw.")
    };

    public static string DirectionWire(GasStorageFacilityDirection direction) => direction switch
    {
        GasStorageFacilityDirection.Inject => "inject",
        GasStorageFacilityDirection.Withdraw => "withdraw",
        _ => throw new MarketDataException("gas_storage_input", "Unsupported physical storage movement direction.")
    };

    /// <summary>
    /// Computes exact allocated and unallocated quantities for a single physical storage facility movement.
    /// Does not throw on <see cref="GasStorageFacilityAllocationAssessment.ExceedsMeasured"/> so historical
    /// or post-correction assessments can report reconciliation breaches honestly as facts.
    /// </summary>
    public static GasStorageFacilityAllocationAssessment Assess(
        Quantity measured,
        ImmutableArray<GasStorageFacilityAllocationClaim> claims)
    {
        if (measured is null || measured.Amount.CompareTo(default) < 0)
            throw new MarketDataException("gas_storage_input", "Measured physical storage movement quantity must be nonnegative.");
        if (claims.IsDefault)
            throw new MarketDataException("gas_storage_input", "Supply an explicit list of commercial storage allocation claims.");

        var unit = measured.Specification;
        var exactMeasured = ExactQuantity.FromQuantity(measured);
        var allocated = ExactQuantity.FromQuantity(new Quantity(default, unit));
        var seenDay = new HashSet<(Guid InstrumentId, int Ordinal)>();
        var tradeByInstrument = new Dictionary<Guid, Guid>();
        var instrumentByTrade = new Dictionary<Guid, Guid>();

        foreach (var claim in claims)
        {
            if (claim is null || claim.TradeId == Guid.Empty || claim.InstrumentId == Guid.Empty ||
                claim.GasDayOrdinal < 0 || claim.Quantity is null)
            {
                throw new MarketDataException("gas_storage_input",
                    "Every storage facility allocation claim must identify a trade, instrument, gas day ordinal and positive quantity.");
            }
            if (claim.Quantity.Specification != unit)
                throw new MarketDataException("gas_storage_facility_unit",
                    "Allocated commercial storage contract unit must match the physical facility quantity unit.");
            if (claim.Quantity.Amount.CompareTo(default) <= 0)
                throw new MarketDataException("gas_storage_input",
                    "Every storage facility allocation claim must carry a strictly positive quantity.");
            if (!seenDay.Add((claim.InstrumentId, claim.GasDayOrdinal)))
                throw new MarketDataException("gas_storage_input",
                    "An allocation plan cannot allocate the same physical movement twice to the same contract gas day.");
            if (tradeByInstrument.TryGetValue(claim.InstrumentId, out var existingTrade) && existingTrade != claim.TradeId)
                throw new MarketDataException("gas_storage_input", "Conflicting trade identity for the same storage instrument.");
            if (instrumentByTrade.TryGetValue(claim.TradeId, out var existingInst) && existingInst != claim.InstrumentId)
                throw new MarketDataException("gas_storage_input", "Conflicting instrument identity for the same storage trade.");
            tradeByInstrument[claim.InstrumentId] = claim.TradeId;
            instrumentByTrade[claim.TradeId] = claim.InstrumentId;

            allocated = allocated.Add(ExactQuantity.FromQuantity(claim.Quantity));
        }

        var unallocated = exactMeasured.Add(allocated.Scale(MinusOne));
        var exceeds = GasStoragePlans.Compare(allocated, exactMeasured) > 0;
        return new GasStorageFacilityAllocationAssessment(exactMeasured, allocated, unallocated, exceeds, claims);
    }

    /// <summary>
    /// Enforces strict physical conservation (<c>SUM(allocated) &lt;= measured</c>) before writing a new allocation plan.
    /// </summary>
    public static GasStorageFacilityAllocationAssessment RequireConserving(
        Quantity measured,
        ImmutableArray<GasStorageFacilityAllocationClaim> claims)
    {
        var assessment = Assess(measured, claims);
        if (assessment.ExceedsMeasured)
        {
            throw new MarketDataException("gas_storage_facility_conservation",
                $"Allocated storage quantities ({assessment.Allocated.ToExactString()}) exceed measured facility movement ({assessment.Measured.ToExactString()}).");
        }
        return assessment;
    }

    /// <summary>
    /// Derives a contiguous completed-day volumetric statement draft for a single commercial storage contract
    /// from its own-trade physical facility allocation slices, preserving exact allocation plan provenance per gas day.
    /// </summary>
    public static ImmutableArray<GasStorageFacilityStatementDayDraft> DeriveStatementDraft(
        GasStorageEntitlement entitlement,
        ExactQuantity openingInventory,
        ImmutableArray<GasStorageContractDay> contractDays,
        DateTimeOffset asOf,
        ImmutableArray<GasStorageFacilityAllocatedSlice> allocations)
    {
        GasStoragePlans.ValidateEntitlement(entitlement);
        if (openingInventory is null || openingInventory.Specification != entitlement.Quantity)
            throw new MarketDataException("gas_storage_terms", "Opening inventory must use the contract quantity specification.");
        if (contractDays.IsDefaultOrEmpty || contractDays.Any(d => d is null || d.GasDay is null))
            throw new MarketDataException("gas_storage_terms", "Supply a nonempty ordered schedule of contract gas days.");
        if (allocations.IsDefault)
            throw new MarketDataException("gas_storage_input", "Supply an explicit list of trade facility allocations.");

        var unit = entitlement.Quantity;
        var zero = new Quantity(default, unit);
        GasStoragePlans.ValidateGrid([.. contractDays.Select(d => new GasStorageDay(d.GasDay, zero, zero))]);

        var completedCount = 0;
        while (completedCount < contractDays.Length && contractDays[completedCount].GasDay.End <= asOf)
            completedCount++;
        if (completedCount == 0)
            return [];

        var byOrdinal = new Dictionary<int, List<GasStorageFacilityAllocatedSlice>>();
        var seenSlice = new HashSet<(Guid PlanId, int Ordinal)>();
        var maxAllocatedCompletedOrdinal = -1;
        foreach (var slice in allocations)
        {
            if (slice is null || slice.PlanId == Guid.Empty || slice.ActivityId == Guid.Empty ||
                string.IsNullOrWhiteSpace(slice.ActivityBusinessKey) || slice.Quantity is null)
            {
                throw new MarketDataException("gas_storage_input",
                    "Every trade facility allocation slice must identify its plan, activity, gas day and positive quantity.");
            }
            if (slice.Quantity.Specification != unit)
                throw new MarketDataException("gas_storage_facility_unit",
                    "Trade facility allocation unit does not match the storage contract quantity specification.");
            if (slice.Quantity.Amount.CompareTo(default) <= 0)
                throw new MarketDataException("gas_storage_input",
                    "Trade facility allocation quantities must be strictly positive.");
            if (slice.GasDayOrdinal < 0 || slice.GasDayOrdinal >= contractDays.Length ||
                contractDays[slice.GasDayOrdinal].GasDay.OperatingDate != slice.GasDay)
            {
                throw new MarketDataException("gas_storage_facility_window",
                    "Trade facility allocation references a gas day outside the contract schedule.");
            }
            if (!seenSlice.Add((slice.PlanId, slice.GasDayOrdinal)))
                throw new MarketDataException("gas_storage_input",
                    "Duplicate facility allocation slice for the same plan and gas day.");

            if (slice.GasDayOrdinal < completedCount)
            {
                if (slice.GasDayOrdinal > maxAllocatedCompletedOrdinal)
                    maxAllocatedCompletedOrdinal = slice.GasDayOrdinal;
                if (!byOrdinal.TryGetValue(slice.GasDayOrdinal, out var bucket))
                {
                    bucket = [];
                    byOrdinal[slice.GasDayOrdinal] = bucket;
                }
                bucket.Add(slice);
            }
        }

        if (maxAllocatedCompletedOrdinal < 0)
            return [];

        var draftCount = maxAllocatedCompletedOrdinal + 1;
        var draft = ImmutableArray.CreateBuilder<GasStorageFacilityStatementDayDraft>(draftCount);
        var balance = openingInventory;
        for (var ordinal = 0; ordinal < draftCount; ordinal++)
        {
            var termDay = contractDays[ordinal];
            var inj = ExactQuantity.FromQuantity(zero);
            var wdr = ExactQuantity.FromQuantity(zero);
            var planIds = ImmutableArray.CreateBuilder<Guid>();
            var hasReconc = false;

            if (byOrdinal.TryGetValue(ordinal, out var bucket))
            {
                foreach (var slice in bucket)
                {
                    if (slice.Direction == GasStorageFacilityDirection.Inject)
                        inj = inj.Add(ExactQuantity.FromQuantity(slice.Quantity));
                    else
                        wdr = wdr.Add(ExactQuantity.FromQuantity(slice.Quantity));
                    planIds.Add(slice.PlanId);
                    if (slice.ReconciliationRequired)
                        hasReconc = true;
                }
            }

            var injQty = inj.ToQuantity();
            var wdrQty = wdr.ToQuantity();
            if (injQty.Amount.CompareTo(default) > 0 && wdrQty.Amount.CompareTo(default) > 0)
            {
                throw new MarketDataException("gas_storage_statement",
                    $"Facility allocations on {termDay.GasDay.OperatingDate:yyyy-MM-dd} contain both injection and withdrawal; resolve before drafting a single-direction statement.");
            }

            var closing = GasStoragePlans.Movement(entitlement, balance, new GasStorageDay(termDay.GasDay, injQty, wdrQty)).Closing;
            string? exactDecimalClosing;
            try
            {
                exactDecimalClosing = closing.ToQuantity().Amount.ToString();
            }
            catch (MarketDataException ex) when (ex.Code == "precision_loss")
            {
                exactDecimalClosing = null;
            }

            var sortedPlanIds = planIds.ToImmutable().Distinct().OrderBy(id => id).ToImmutableArray();
            draft.Add(new GasStorageFacilityStatementDayDraft(
                ordinal,
                termDay.GasDay.OperatingDate,
                injQty,
                wdrQty,
                closing,
                exactDecimalClosing,
                sortedPlanIds,
                hasReconc));

            balance = closing;
        }

        return draft.MoveToImmutable();
    }
}
