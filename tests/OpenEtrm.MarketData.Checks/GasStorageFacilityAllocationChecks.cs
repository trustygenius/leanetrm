using System.Collections.Immutable;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Gas;
using OpenEtrm.MarketData.Trading;

internal static class GasStorageFacilityAllocationChecks
{
    private static readonly ReferenceRevision RefRev = new(
        Guid.Parse("10000000-0000-0000-0000-000000000001"),
        Guid.Parse("10000000-0000-0000-0000-000000000002"));
    private static readonly DefinitionRevision DefRev = new(
        Guid.Parse("20000000-0000-0000-0000-000000000001"),
        Guid.Parse("20000000-0000-0000-0000-000000000002"));
    private static readonly ReferenceKey Mmbtu = new(RefRev, "mmbtu");
    private static readonly ReferenceKey Mwh = new(RefRev, "mwh");
    private static readonly CurveKey GasCurve = new(DefRev, "henry_hub");

    private static Quantity Q(string v, ReferenceKey? unit = null) => new(ExactDecimal.Parse(v), unit ?? Mmbtu);
    private static ExactQuantity Eq(string v) => ExactQuantity.FromQuantity(Q(v));

    private static void RequireThrows(Action action, string expectedCode, string label)
    {
        try
        {
            action();
        }
        catch (MarketDataException ex) when (ex.Code == expectedCode)
        {
            return;
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException($"{label}: expected MarketDataException({expectedCode}), got {ex.GetType().Name}: {ex.Message}", ex);
        }
        throw new InvalidOperationException($"{label}: expected MarketDataException({expectedCode}), but succeeded.");
    }

    private static (GasStorageEntitlement Entitlement, ImmutableArray<GasStorageContractDay> Days) SampleContract(
        string injFuel = "0.01",
        string wdrFuel = "0")
    {
        var entitlement = new GasStorageEntitlement(
            DefRev,
            "lease",
            Mmbtu,
            Q("0"),
            Q("100000"),
            [
                new GasStorageRatchet(Q("0"), Q("50000"), Q("5000"), Q("5000")),
                new GasStorageRatchet(Q("50000"), Q("100000"), Q("3000"), Q("6000"))
            ],
            ExactDecimal.Parse(injFuel),
            ExactDecimal.Parse(wdrFuel),
            GasStorageEntitlement.OpeningInventoryBand,
            GasStorageEntitlement.SingleDirection,
            GasStorageEntitlement.InKindAtPoint);

        var contractId = new ContractKey(DefRev, Guid.Parse("30000000-0000-0000-0000-000000000001"));
        var days = ImmutableArray.CreateBuilder<GasStorageContractDay>();
        for (var i = 0; i < 4; i++)
        {
            var date = new DateOnly(2026, 4, 1 + i);
            var start = new DateTimeOffset(2026, 4, 1 + i, 14, 0, 0, TimeSpan.Zero);
            var end = start.AddHours(24);
            var gasDay = new DeliveryInterval(start, end, date, 14, 0, 1);
            var req = new CurveRequest(GasCurve, contractId);
            days.Add(new GasStorageContractDay(gasDay, new DateOnly(2026, 4, 1), new DateOnly(2026, 5, 1), req, req));
        }
        return (entitlement, days.ToImmutable());
    }

    public static void Run()
    {
        var tradeA = Guid.Parse("40000000-0000-0000-0000-000000000001");
        var instA = Guid.Parse("40000000-0000-0000-0000-000000000011");
        var tradeB = Guid.Parse("40000000-0000-0000-0000-000000000002");
        var instB = Guid.Parse("40000000-0000-0000-0000-000000000012");
        var day1 = new DateOnly(2026, 4, 1);

        // 1. Direction parsing is explicit with zero defaults.
        if (GasStorageFacilityAllocation.ParseDirection("inject") != GasStorageFacilityDirection.Inject ||
            GasStorageFacilityAllocation.ParseDirection("withdraw") != GasStorageFacilityDirection.Withdraw)
            throw new InvalidOperationException("Expected explicit inject/withdraw direction parsing.");
        RequireThrows(() => GasStorageFacilityAllocation.ParseDirection("both"), "gas_storage_input", "unknown direction");
        RequireThrows(() => GasStorageFacilityAllocation.ParseDirection(null), "gas_storage_input", "null direction");

        // 2. Exact multi-contract conservation: 10,000 measured split 6,250.5 + 3,000.25 = 9,250.75 allocated, 749.25 unallocated.
        var claims = ImmutableArray.Create(
            new GasStorageFacilityAllocationClaim(tradeA, instA, 0, day1, Q("6250.5")),
            new GasStorageFacilityAllocationClaim(tradeB, instB, 0, day1, Q("3000.25")));
        var conserved = GasStorageFacilityAllocation.RequireConserving(Q("10000"), claims);
        if (conserved.ExceedsMeasured ||
            conserved.Measured.ToExactString() != "10000" ||
            conserved.Allocated.ToExactString() != "9250.75" ||
            conserved.Unallocated.ToExactString() != "749.25")
        {
            throw new InvalidOperationException($"Unexpected conservation result: {conserved}");
        }

        // Exact boundary (SUM == measured) is admissible with zero unallocated.
        var exact = GasStorageFacilityAllocation.RequireConserving(Q("9250.75"), claims);
        if (exact.ExceedsMeasured || exact.Unallocated.ToExactString() != "0")
            throw new InvalidOperationException($"Expected exact zero unallocated at boundary, got {exact}");

        // 3. Over-allocation: Assess reports honest breach fact (negative unallocated, ExceedsMeasured=true); RequireConserving refuses!
        var breached = GasStorageFacilityAllocation.Assess(Q("9000"), claims);
        if (!breached.ExceedsMeasured || breached.Unallocated.ToExactString() != "-250.75")
            throw new InvalidOperationException($"Expected negative unallocated -250.75 on downward correction, got {breached}");
        RequireThrows(() => GasStorageFacilityAllocation.RequireConserving(Q("9000"), claims),
            "gas_storage_facility_conservation", "over-allocation refused");

        // 4. Input guards: zero/negative claims, duplicate contract/day, unit mismatch, conflicting trade/instrument.
        RequireThrows(() => GasStorageFacilityAllocation.Assess(Q("-1"), []), "gas_storage_input", "negative measured");
        RequireThrows(() => GasStorageFacilityAllocation.Assess(Q("100"),
            [new GasStorageFacilityAllocationClaim(tradeA, instA, 0, day1, Q("0"))]), "gas_storage_input", "zero claim");
        RequireThrows(() => GasStorageFacilityAllocation.Assess(Q("100"),
            [new GasStorageFacilityAllocationClaim(tradeA, instA, 0, day1, Q("-5"))]), "gas_storage_input", "negative claim");
        RequireThrows(() => GasStorageFacilityAllocation.Assess(Q("100"),
            [new GasStorageFacilityAllocationClaim(tradeA, instA, 0, day1, Q("50", Mwh))]), "gas_storage_facility_unit", "unit mismatch");
        RequireThrows(() => GasStorageFacilityAllocation.Assess(Q("100"),
            [
                new GasStorageFacilityAllocationClaim(tradeA, instA, 0, day1, Q("40")),
                new GasStorageFacilityAllocationClaim(tradeA, instA, 0, day1, Q("30"))
            ]), "gas_storage_input", "duplicate contract day");
        RequireThrows(() => GasStorageFacilityAllocation.Assess(Q("100"),
            [
                new GasStorageFacilityAllocationClaim(tradeA, instA, 0, day1, Q("40")),
                new GasStorageFacilityAllocationClaim(tradeB, instA, 1, day1.AddDays(1), Q("30"))
            ]), "gas_storage_input", "conflicting trade for same instrument");

        // 5. Statement draft derivation across completed days with multiple physical windows, idle days, and exact fuel math.
        var (entitlement, days) = SampleContract(injFuel: "0.01", wdrFuel: "0");
        var plan1 = Guid.Parse("50000000-0000-0000-0000-000000000001");
        var plan2 = Guid.Parse("50000000-0000-0000-0000-000000000002");
        var plan3 = Guid.Parse("50000000-0000-0000-0000-000000000003");
        var plan4 = Guid.Parse("50000000-0000-0000-0000-000000000004");
        var act1 = Guid.Parse("60000000-0000-0000-0000-000000000001");
        var act2 = Guid.Parse("60000000-0000-0000-0000-000000000002");
        var act3 = Guid.Parse("60000000-0000-0000-0000-000000000003");
        var act4 = Guid.Parse("60000000-0000-0000-0000-000000000004");

        // Day 0: two injection windows (600 + 400 = 1000, net after 1% fuel = 990 -> closing 29990)
        // Day 1: idle (no allocations -> 0 / 0 -> closing 29990)
        // Day 2: withdrawal 500 (0% wdr fuel -> closing 29490) with reconciliationRequired=true
        // Day 3: in-progress at 2026-04-04T20:00:00Z (ends 2026-04-05T14:00:00Z) -> excluded from completed draft!
        var slices = ImmutableArray.Create(
            new GasStorageFacilityAllocatedSlice(plan2, 1, act2, "act-d0-pm", 0, days[0].GasDay.OperatingDate, GasStorageFacilityDirection.Inject, Q("400"), false),
            new GasStorageFacilityAllocatedSlice(plan1, 1, act1, "act-d0-am", 0, days[0].GasDay.OperatingDate, GasStorageFacilityDirection.Inject, Q("600"), false),
            new GasStorageFacilityAllocatedSlice(plan3, 2, act3, "act-d2", 2, days[2].GasDay.OperatingDate, GasStorageFacilityDirection.Withdraw, Q("500"), true),
            new GasStorageFacilityAllocatedSlice(plan4, 1, act4, "act-d3", 3, days[3].GasDay.OperatingDate, GasStorageFacilityDirection.Inject, Q("100"), false));

        var draft = GasStorageFacilityAllocation.DeriveStatementDraft(
            entitlement,
            Eq("29000"),
            days,
            new DateTimeOffset(2026, 4, 4, 20, 0, 0, TimeSpan.Zero),
            slices);

        if (draft.Length != 3)
            throw new InvalidOperationException($"Expected 3 completed draft days, got {draft.Length}");
        if (draft[0].Injection.Amount.ToString() != "1000" || draft[0].Withdrawal.Amount.ToString() != "0" ||
            draft[0].ExactDecimalClosing != "29990" || !draft[0].FacilityAllocationPlanIds.SequenceEqual([plan1, plan2]) ||
            draft[0].HasReconciliationRequired)
        {
            throw new InvalidOperationException($"Unexpected day 0 draft: {draft[0]}");
        }
        if (draft[1].Injection.Amount.ToString() != "0" || draft[1].Withdrawal.Amount.ToString() != "0" ||
            draft[1].ExactDecimalClosing != "29990" || !draft[1].FacilityAllocationPlanIds.IsEmpty)
        {
            throw new InvalidOperationException($"Unexpected idle day 1 draft: {draft[1]}");
        }
        if (draft[2].Injection.Amount.ToString() != "0" || draft[2].Withdrawal.Amount.ToString() != "500" ||
            draft[2].ExactDecimalClosing != "29490" || !draft[2].FacilityAllocationPlanIds.SequenceEqual([plan3]) ||
            !draft[2].HasReconciliationRequired)
        {
            throw new InvalidOperationException($"Unexpected day 2 draft: {draft[2]}");
        }

        // 5b. Trailing completed days with no allocations yet are NOT fabricated as idle zeros;
        //     empty allocations return an empty draft.
        var emptyDraft = GasStorageFacilityAllocation.DeriveStatementDraft(
            entitlement, Eq("29000"), days, new DateTimeOffset(2026, 4, 6, 0, 0, 0, TimeSpan.Zero), []);
        if (!emptyDraft.IsEmpty)
            throw new InvalidOperationException($"Expected empty draft when no allocations exist, got {emptyDraft.Length}");
        var partialDraft = GasStorageFacilityAllocation.DeriveStatementDraft(
            entitlement, Eq("29000"), days, new DateTimeOffset(2026, 4, 6, 0, 0, 0, TimeSpan.Zero),
            [new GasStorageFacilityAllocatedSlice(plan1, 1, act1, "act-d0", 0, days[0].GasDay.OperatingDate, GasStorageFacilityDirection.Inject, Q("500"), false)]);
        if (partialDraft.Length != 1)
            throw new InvalidOperationException($"Expected draft to stop at latest allocated completed day (len 1), got {partialDraft.Length}");

        // 6. Simultaneous injection and withdrawal on the same day must refuse (never silently netted!).
        var mixedSlices = ImmutableArray.Create(
            new GasStorageFacilityAllocatedSlice(plan1, 1, act1, "act-d0-inj", 0, days[0].GasDay.OperatingDate, GasStorageFacilityDirection.Inject, Q("600"), false),
            new GasStorageFacilityAllocatedSlice(plan2, 1, act2, "act-d0-wdr", 0, days[0].GasDay.OperatingDate, GasStorageFacilityDirection.Withdraw, Q("200"), false));
        RequireThrows(() => GasStorageFacilityAllocation.DeriveStatementDraft(
            entitlement, Eq("29000"), days, new DateTimeOffset(2026, 4, 2, 14, 0, 0, TimeSpan.Zero), mixedSlices),
            "gas_storage_statement", "simultaneous injection and withdrawal on one day");

        // 7. Non-terminating rational closing with withdrawal fuel (1000 / 0.99) preserves exact rational closing
        //    and sets ExactDecimalClosing = null instead of silently rounding!
        var (wdrFuelEntitlement, wdrDays) = SampleContract(injFuel: "0", wdrFuel: "0.01");
        var rationalDraft = GasStorageFacilityAllocation.DeriveStatementDraft(
            wdrFuelEntitlement,
            Eq("29000"),
            wdrDays,
            new DateTimeOffset(2026, 4, 2, 14, 0, 0, TimeSpan.Zero),
            [new GasStorageFacilityAllocatedSlice(plan1, 1, act1, "act-wdr", 0, wdrDays[0].GasDay.OperatingDate, GasStorageFacilityDirection.Withdraw, Q("1000"), false)]);
        if (rationalDraft.Length != 1 || rationalDraft[0].ExactDecimalClosing is not null ||
            rationalDraft[0].CalculatedClosing.ToExactString() != "2771000/99")
        {
            throw new InvalidOperationException($"Expected exact rational 2771000/99 with null ExactDecimalClosing, got {rationalDraft[0]}");
        }

        // Exact divisible withdrawal fuel (990 / 0.99 = 1000 exact -> closing 28000) succeeds with exact decimal string!
        var exactWdrDraft = GasStorageFacilityAllocation.DeriveStatementDraft(
            wdrFuelEntitlement,
            Eq("29000"),
            wdrDays,
            new DateTimeOffset(2026, 4, 2, 14, 0, 0, TimeSpan.Zero),
            [new GasStorageFacilityAllocatedSlice(plan1, 1, act1, "act-wdr-exact", 0, wdrDays[0].GasDay.OperatingDate, GasStorageFacilityDirection.Withdraw, Q("990"), false)]);
        if (exactWdrDraft[0].ExactDecimalClosing != "28000" || exactWdrDraft[0].CalculatedClosing.ToExactString() != "28000")
            throw new InvalidOperationException($"Expected exact decimal closing 28000, got {exactWdrDraft[0]}");

        Console.WriteLine("PASS gas storage facility allocation: exact conservation, multi-window draft derivation, no silent netting and no silent rounding");
    }
}
