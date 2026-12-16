using System.Collections.Immutable;
using OpenEtrm.MarketData.Trading;

namespace OpenEtrm.MarketData.Gas;

/// <summary>One completed gas day from an operator actuals statement (D600 / D602).</summary>
public sealed record GasStorageActualDay(
    DeliveryInterval GasDay,
    Quantity Injection,
    Quantity Withdrawal,
    ExactQuantity Closing);

/// <summary>An immutable D600 operator statement revision visible at the certified cutoff.</summary>
public sealed record GasStorageActualsRecord(
    Guid Id,
    int Revision,
    ExactQuantity Opening,
    ImmutableArray<GasStorageActualDay> Days);

/// <summary>
/// Result of slicing a commercial gas storage contract at a valuation instant (D602).
/// Pre-term contracts pass through unchanged. Started-term contracts validate every completed gas day
/// against reconciled D600 actuals, lock any in-progress gas day from the active plan revision,
/// retain every uncompleted payment month for capacity charges (D603), and expose strictly forward
/// gas days starting from the reconciled opening inventory.
/// </summary>
public sealed record GasStorageRemainingTermResult(
    bool Started,
    bool Matured,
    int CompletedDayCount,
    int InProgressDayCount,
    GasStorageState RemainingOpening,
    ImmutableArray<GasStorageContractDay> RemainingDays,
    ImmutableArray<GasStorageDay>? RemainingPlan,
    GasStorageActualsRecord? AppliedActuals,
    ImmutableArray<GasStorageContractDay> UncompletedDays)
{
    /// <summary>Number of leading contract gas days that are either completed (actual) or in progress (locked).</summary>
    public int ForwardStartIndex => CompletedDayCount + InProgressDayCount;

    /// <summary>Whether at least one strictly forward gas day remains for forward optimization/valuation.</summary>
    public bool HasForwardDays => !RemainingDays.IsEmpty;
}

/// <summary>
/// Pure started-term slicing, actuals-reconciliation admission, and policy projection for commercial gas storage (D602).
/// Never falls back silently to planned flows when completed gas days lack breach-free actuals.
/// </summary>
public static class GasStorageInTerm
{
    private static void ValidateContractGrid(GasStorageEntitlement entitlement, ImmutableArray<GasStorageContractDay> days)
    {
        if (days.IsDefaultOrEmpty || days.Any(d => d is null || d.GasDay is null))
            throw new MarketDataException("gas_storage_terms", "Supply a nonempty ordered schedule of contract gas days.");
        var zero = new Quantity(default, entitlement.Quantity);
        GasStoragePlans.ValidateGrid([.. days.Select(d => new GasStorageDay(d.GasDay, zero, zero))]);
    }

    public static GasStorageRemainingTermResult Slice(
        GasStorageEntitlement entitlement,
        GasStorageState opening,
        GasStorageTerminal terminal,
        ImmutableArray<GasStorageContractDay> days,
        DateTimeOffset valuationAt,
        GasStorageActualsRecord? actuals,
        ImmutableArray<GasStorageDay>? activePlan)
    {
        GasStoragePlans.ValidateEntitlement(entitlement);
        GasStoragePlans.ValidateTerminal(entitlement, terminal);
        if (opening is null || opening.Inventory is null || opening.Inventory.Specification != entitlement.Quantity)
            throw new MarketDataException("gas_storage_terms", "Supply the contract's entitlement, opening state, terminal bounds and gas days.");
        ValidateContractGrid(entitlement, days);
        if (activePlan is { } p && (p.IsDefault || p.Length != days.Length))
            throw new MarketDataException("gas_storage_plan", "A plan states every gas day of the term once, in order.");

        // 1. Pre-term: strictly before the first gas day begins — return untouched.
        if (valuationAt < days[0].GasDay.Start)
        {
            return new(
                Started: false,
                Matured: false,
                CompletedDayCount: 0,
                InProgressDayCount: 0,
                RemainingOpening: opening,
                RemainingDays: days,
                RemainingPlan: activePlan,
                AppliedActuals: null,
                UncompletedDays: days);
        }

        // 2. Partition gas days at valuationAt:
        //    - Completed: EndsAt <= valuationAt
        //    - In-progress: StartsAt <= valuationAt < EndsAt (at most one contiguous day)
        //    - Forward: StartsAt > valuationAt
        var completedCount = 0;
        while (completedCount < days.Length && days[completedCount].GasDay.End <= valuationAt)
            completedCount++;

        var inProgressCount = completedCount < days.Length &&
                              days[completedCount].GasDay.Start <= valuationAt &&
                              valuationAt < days[completedCount].GasDay.End
            ? 1
            : 0;

        var forwardStart = completedCount + inProgressCount;
        var balance = opening.Inventory;

        // Fail closed if direct callers supply actuals covering gas days not yet completed at valuationAt.
        if (actuals is not null && !actuals.Days.IsDefault && actuals.Days.Length > completedCount)
            throw new MarketDataException("gas_storage_actuals_breach",
                "Recorded operator actuals contain gas days that have not completed at the valuation instant.");

        // 3. Reconcile every completed gas day against D600 actuals (fail closed).
        if (completedCount > 0)
        {
            if (actuals is null || actuals.Days.IsDefault || actuals.Days.Length < completedCount)
                throw new MarketDataException("gas_storage_actuals_missing",
                    "Started storage valuation requires recorded operator actuals covering every completed gas day.");
            if (actuals.Opening.Specification != entitlement.Quantity ||
                GasStoragePlans.Compare(actuals.Opening, opening.Inventory) != 0)
                throw new MarketDataException("gas_storage_actuals_breach",
                    "Recorded operator actuals opening inventory does not match the booked contract.");

            for (var i = 0; i < completedCount; i++)
            {
                var actual = actuals.Days[i];
                if (actual is null || actual.GasDay != days[i].GasDay)
                    throw new MarketDataException("gas_storage_actuals_breach",
                        "Recorded operator actuals gas days do not match the booked contract schedule.");
                var observed = GasStoragePlans.Observe(
                    entitlement,
                    balance,
                    new GasStorageDay(actual.GasDay, actual.Injection, actual.Withdrawal),
                    actual.Closing,
                    finalTarget: i == days.Length - 1 ? terminal : null);
                if (!observed.Exceptions.IsEmpty)
                    throw new MarketDataException("gas_storage_actuals_breach",
                        $"Recorded operator actuals contain an unresolved exception on {actual.GasDay.OperatingDate:yyyy-MM-dd} ({string.Join(", ", observed.Exceptions)}).");
                balance = actual.Closing;
            }
        }

        // 4. Lock the in-progress gas day from the active plan revision (D602).
        if (inProgressCount == 1)
        {
            if (activePlan is not { } plan)
                throw new MarketDataException("gas_storage_plan",
                    "Valuing during an in-progress gas day requires a recorded plan in force for the current gas day.");
            var currentFlow = plan[completedCount];
            if (currentFlow is null || currentFlow.GasDay != days[completedCount].GasDay)
                throw new MarketDataException("gas_storage_plan",
                    "The active plan's in-progress gas day does not match the booked contract schedule.");
            var step = GasStoragePlans.Movement(entitlement, balance, currentFlow).Closing;
            var observed = GasStoragePlans.Observe(
                entitlement,
                balance,
                currentFlow,
                step,
                finalTarget: completedCount == days.Length - 1 ? terminal : null);
            if (!observed.Exceptions.IsEmpty)
                throw new MarketDataException("gas_storage_in_term_plan_breach",
                    $"The active plan's flow on in-progress gas day {currentFlow.GasDay.OperatingDate:yyyy-MM-dd} is inadmissible from actual closing inventory ({string.Join(", ", observed.Exceptions)}). Revise the plan.");
            balance = observed.Closing;
        }

        // D603: capacity charges leave forward PV only when every gas day of a month has completed
        // (matching the exact gas_storage_post_month settlement eligibility boundary).
        var uncompletedDays = completedCount < days.Length
            ? days.AsSpan(completedCount..).ToImmutableArray()
            : ImmutableArray<GasStorageContractDay>.Empty;
        var matured = completedCount >= days.Length;

        // 5. Post-maturity or final gas day already in progress and locked: zero strictly forward operating days remain.
        if (forwardStart >= days.Length)
        {
            return new(
                Started: true,
                Matured: matured,
                CompletedDayCount: completedCount,
                InProgressDayCount: inProgressCount,
                RemainingOpening: new GasStorageState(days[^1].GasDay.End, balance),
                RemainingDays: [],
                RemainingPlan: activePlan is null ? null : [],
                AppliedActuals: completedCount > 0 ? actuals : null,
                UncompletedDays: uncompletedDays);
        }

        var remainingDays = days.AsSpan(forwardStart..).ToImmutableArray();
        var remainingOpening = new GasStorageState(remainingDays[0].GasDay.Start, balance);
        ImmutableArray<GasStorageDay>? remainingPlan = activePlan is { } full
            ? full.AsSpan(forwardStart..).ToImmutableArray()
            : null;

        return new(
            Started: true,
            Matured: false,
            CompletedDayCount: completedCount,
            InProgressDayCount: inProgressCount,
            RemainingOpening: remainingOpening,
            RemainingDays: remainingDays,
            RemainingPlan: remainingPlan,
            AppliedActuals: completedCount > 0 ? actuals : null,
            UncompletedDays: uncompletedDays);
    }

    /// <summary>
    /// Admits an explicit started-term plan revision: verifies completed days match breach-free recorded actuals
    /// verbatim and validates the remaining in-progress + forward schedule from actual closing inventory (D602).
    /// </summary>
    public static GasStoragePlanResult ValidateInTermPlan(
        GasStorageEntitlement entitlement,
        GasStorageState opening,
        GasStorageTerminal terminal,
        ImmutableArray<GasStorageContractDay> days,
        DateTimeOffset valuationAt,
        GasStorageActualsRecord? actuals,
        ImmutableArray<GasStorageDay> plan)
    {
        GasStoragePlans.ValidateEntitlement(entitlement);
        GasStoragePlans.ValidateTerminal(entitlement, terminal);
        if (opening is null || opening.Inventory is null || opening.Inventory.Specification != entitlement.Quantity)
            throw new MarketDataException("gas_storage_terms", "Supply the contract's entitlement, opening state, terminal bounds and gas days.");
        ValidateContractGrid(entitlement, days);
        if (plan.IsDefault || plan.Length != days.Length)
            throw new MarketDataException("gas_storage_plan", "A plan states every gas day of the term once, in order.");
        if (valuationAt < days[0].GasDay.Start)
            throw new MarketDataException("gas_storage_input", "Use gas_storage_plan_v1 before the first gas day starts.");

        var completedCount = 0;
        while (completedCount < days.Length && days[completedCount].GasDay.End <= valuationAt)
            completedCount++;
        if (completedCount >= days.Length)
            throw new MarketDataException("gas_storage_matured", "The storage term has completed with no remaining forward gas days.");

        if (actuals is not null && !actuals.Days.IsDefault && actuals.Days.Length > completedCount)
            throw new MarketDataException("gas_storage_actuals_breach",
                "Recorded operator actuals contain gas days that have not completed at the valuation instant.");

        var balance = opening.Inventory;
        if (completedCount > 0)
        {
            if (actuals is null || actuals.Days.IsDefault || actuals.Days.Length < completedCount)
                throw new MarketDataException("gas_storage_actuals_missing",
                    "Started storage plan revisions require recorded operator actuals covering every completed gas day.");
            if (actuals.Opening.Specification != entitlement.Quantity ||
                GasStoragePlans.Compare(actuals.Opening, opening.Inventory) != 0)
                throw new MarketDataException("gas_storage_actuals_breach",
                    "Recorded operator actuals opening inventory does not match the booked contract.");
            for (var i = 0; i < completedCount; i++)
            {
                var actual = actuals.Days[i];
                if (actual is null || actual.GasDay != days[i].GasDay)
                    throw new MarketDataException("gas_storage_actuals_breach",
                        "Recorded operator actuals gas days do not match the booked contract schedule.");
                var observed = GasStoragePlans.Observe(
                    entitlement, balance,
                    new GasStorageDay(actual.GasDay, actual.Injection, actual.Withdrawal),
                    actual.Closing, finalTarget: null);
                if (!observed.Exceptions.IsEmpty)
                    throw new MarketDataException("gas_storage_actuals_breach",
                        $"Recorded operator actuals contain an unresolved exception on {actual.GasDay.OperatingDate:yyyy-MM-dd} ({string.Join(", ", observed.Exceptions)}).");
                if (plan[i].GasDay != days[i].GasDay ||
                    plan[i].Injection.Amount != actual.Injection.Amount ||
                    plan[i].Withdrawal.Amount != actual.Withdrawal.Amount)
                    throw new MarketDataException("gas_storage_in_term_plan_breach",
                        $"Completed gas day {actual.GasDay.OperatingDate:yyyy-MM-dd} must match recorded operator actuals verbatim.");
                balance = actual.Closing;
            }
        }

        var remaining = plan.AsSpan(completedCount..).ToImmutableArray();
        return GasStoragePlans.Evaluate(
            entitlement,
            new GasStorageState(days[completedCount].GasDay.Start, balance),
            terminal,
            remaining,
            GasStoragePlans.Implementation);
    }

    /// <summary>
    /// Projects a full-term stochastic valuation policy onto the remaining forward delivery months (D602).
    /// For CSO with an explicit inter-month correlation matrix, validates all pairs belong to the full contract term
    /// (still refusing unknown months) and extracts the principal submatrix over remaining delivery months
    /// (preserving positive semi-definiteness by Cauchy interlacing / Sylvester's criterion).
    /// </summary>
    public static GasStorageExtrinsicPolicy ProjectPolicyForRemainingTerm(
        ImmutableArray<GasStorageContractDay> fullDays,
        ImmutableArray<GasStorageContractDay> remainingDays,
        GasStorageExtrinsicPolicy policy)
    {
        if (policy is null || fullDays.IsDefaultOrEmpty || remainingDays.IsDefaultOrEmpty)
            return policy!;
        if (policy.Model != GasStorageExtrinsicPolicy.RollingIntrinsicCsoModel ||
            policy.RollingIntrinsicCso is not { } cso ||
            cso.CorrelationPolicy != GasStorageExtrinsicPolicy.CorrelationExplicitMatrix ||
            cso.PairCorrelations is not { IsDefault: false } pairs)
        {
            return policy;
        }

        var fullMonths = fullDays
            .Select(d => new DateOnly(d.GasDay.OperatingDate.Year, d.GasDay.OperatingDate.Month, 1))
            .ToHashSet();
        var remMonths = remainingDays
            .Select(d => new DateOnly(d.GasDay.OperatingDate.Year, d.GasDay.OperatingDate.Month, 1))
            .ToHashSet();

        foreach (var pair in pairs)
        {
            if (!fullMonths.Contains(pair.FirstMonth) || !fullMonths.Contains(pair.SecondMonth))
                throw new MarketDataException("gas_storage_extrinsic_correlation",
                    "Explicit inter-month correlation pairs must reference delivery months belonging to the contract term.");
        }

        if (fullMonths.Count == remMonths.Count)
            return policy;

        var projectedPairs = pairs
            .Where(p => remMonths.Contains(p.FirstMonth) && remMonths.Contains(p.SecondMonth))
            .ToImmutableArray();
        return GasStorageExtrinsicPolicy.ForRollingIntrinsicCso(cso with { PairCorrelations = projectedPairs });
    }

    /// <summary>Computes the fuel-adjusted closing inventory for a single daily flow using exact rational arithmetic.</summary>
    public static ExactQuantity ComputeFlowClosing(GasStorageEntitlement entitlement, ExactQuantity opening, GasStorageDay day) =>
        GasStoragePlans.Movement(entitlement, opening, day).Closing;
}
