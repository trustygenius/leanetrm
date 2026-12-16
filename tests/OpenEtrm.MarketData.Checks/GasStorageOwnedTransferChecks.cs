using System.Collections.Immutable;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Gas;
using OpenEtrm.MarketData.Trading;

internal static class GasStorageOwnedTransferChecks
{
    private static readonly ReferenceRevision RefRev = new(
        Guid.Parse("10000000-0000-0000-0000-000000000001"),
        Guid.Parse("10000000-0000-0000-0000-000000000002"));
    private static readonly DefinitionRevision DefRev = new(
        Guid.Parse("20000000-0000-0000-0000-000000000001"),
        Guid.Parse("20000000-0000-0000-0000-000000000002"));
    private static readonly ReferenceKey Mmbtu = new(RefRev, "mmbtu");
    private static readonly CurveKey GasCurve = new(DefRev, "henry_hub");

    private static Quantity Q(string v) => new(ExactDecimal.Parse(v), Mmbtu);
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

    public static void Run()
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
            ExactDecimal.Parse("0.015"),
            ExactDecimal.Parse("0.01"),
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
            var gd = new DeliveryInterval(start, end, date, 14, 0, 1);
            var req = new CurveRequest(GasCurve, contractId);
            days.Add(new GasStorageContractDay(gd, new DateOnly(2026, 4, 1), new DateOnly(2026, 5, 1), req, req));
        }
        var schedule = days.ToImmutable();
        var opening = new GasStorageState(schedule[0].GasDay.Start, Eq("20000"));
        var terminal = new GasStorageTerminal(Q("0"), Q("100000"));
        var asOf = schedule[3].GasDay.End;

        // Day 0: Inject 2000 at 1.5% fuel -> net working gas = 1970, fuel = 30 -> closing = 21970
        // Day 1: Idle (0 / 0) -> closing = 21970
        // Day 2: Withdraw 990 at 1.0% fuel -> gross draw = 1000, net delivered = 990, fuel shrinkage = 10 -> closing = 20970
        // Day 3: Withdraw 1980 at 1.0% fuel -> gross draw = 2000, net delivered = 1980, fuel shrinkage = 20 -> closing = 18970
        var actuals = new GasStorageActualsRecord(
            Guid.Parse("70000000-0000-0000-0000-000000000001"),
            1,
            Eq("20000"),
            [
                new GasStorageActualDay(schedule[0].GasDay, Q("2000"), Q("0"), Eq("21970")),
                new GasStorageActualDay(schedule[1].GasDay, Q("0"), Q("0"), Eq("21970")),
                new GasStorageActualDay(schedule[2].GasDay, Q("0"), Q("990"), Eq("20970")),
                new GasStorageActualDay(schedule[3].GasDay, Q("0"), Q("1980"), Eq("18970"))
            ]);

        // 1. Injection day exact decomposition: gross=2000, net=1970, fuel=30, net + fuel == gross!
        var inj = GasStorageOwnedTransfer.DeriveDay(entitlement, opening, terminal, schedule, actuals, 0, asOf);
        if (inj.Direction != GasStorageOwnedTransferDirection.Injection ||
            inj.GrossQuantity.Amount.ToString() != "2000" ||
            inj.NetWorkingGasQuantity.Amount.ToString() != "1970" ||
            inj.FuelShrinkageQuantity.Amount.ToString() != "30")
        {
            throw new InvalidOperationException($"Unexpected injection transfer quantities: {inj}");
        }

        // 2. Idle day refuses cleanly with gas_storage_owned_idle_day.
        RequireThrows(() => GasStorageOwnedTransfer.DeriveDay(entitlement, opening, terminal, schedule, actuals, 1, asOf),
            "gas_storage_owned_idle_day", "idle day");

        // 3. Withdrawal day exact zero-division algebra: gross=1000, delivered=990, fuel=10, delivered + fuel == opening - closing!
        var wdr = GasStorageOwnedTransfer.DeriveDay(entitlement, opening, terminal, schedule, actuals, 2, asOf);
        if (wdr.Direction != GasStorageOwnedTransferDirection.Withdrawal ||
            wdr.GrossQuantity.Amount.ToString() != "1000" ||
            wdr.NetWorkingGasQuantity.Amount.ToString() != "990" ||
            wdr.FuelShrinkageQuantity.Amount.ToString() != "10")
        {
            throw new InvalidOperationException($"Unexpected withdrawal transfer quantities: {wdr}");
        }

        // 4. Uncompleted gas day refuses cleanly.
        RequireThrows(() => GasStorageOwnedTransfer.DeriveDay(entitlement, opening, terminal, schedule, actuals, 2, schedule[2].GasDay.End.AddSeconds(-1)),
            "gas_storage_statement", "uncompleted gas day");

        // 5. Earlier breach in prefix blocks transferring a later reconciled day with plain practitioner text (no raw wire codes)!
        var breachedActuals = new GasStorageActualsRecord(
            Guid.Parse("70000000-0000-0000-0000-000000000002"),
            2,
            Eq("20000"),
            [
                new GasStorageActualDay(schedule[0].GasDay, Q("2000"), Q("0"), Eq("21999")), // fuel balance breach!
                new GasStorageActualDay(schedule[1].GasDay, Q("0"), Q("0"), Eq("21999")),
                new GasStorageActualDay(schedule[2].GasDay, Q("0"), Q("990"), Eq("20999"))
            ]);
        try
        {
            GasStorageOwnedTransfer.DeriveDay(entitlement, opening, terminal, schedule, breachedActuals, 2, asOf);
            throw new InvalidOperationException("earlier prefix breach: expected gas_storage_actuals_breach");
        }
        catch (MarketDataException ex) when (ex.Code == "gas_storage_actuals_breach")
        {
            if (ex.Message.Contains("opening_outside_bands", StringComparison.Ordinal) ||
                ex.Message.Contains("calculated_inventory", StringComparison.Ordinal) ||
                !ex.Message.Contains("fuel-adjusted balance", StringComparison.Ordinal))
            {
                throw new InvalidOperationException($"Expected plain practitioner wording without raw wire codes, got: {ex.Message}");
            }
        }

        // 6. Lot capacity check prevents negative stock on withdrawal!
        GasStorageOwnedTransfer.RequireWithdrawalLotCapacity(Q("1000"), wdr.GrossQuantity);
        RequireThrows(() => GasStorageOwnedTransfer.RequireWithdrawalLotCapacity(Q("999.99"), wdr.GrossQuantity),
            "gas_storage_owned_stock_capacity", "insufficient lot stock");

        Console.WriteLine("PASS gas storage owned transfer: exact zero-division injection/withdrawal fuel algebra, breach gating and lot capacity guard");
    }
}
