using System.Collections.Immutable;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Power;
using OpenEtrm.MarketData.Power.Structured;
using OpenEtrm.MarketData.Trading;
using static PpaAcceptanceFixture;

internal sealed partial class PowerAcceptanceChecks
{
    private void Timing()
    {
        var day = new DateOnly(2041, 1, 5);
        var gas = new ThermalGasDay(CentralClock());
        Check("TM-01: a 500 MW Eastern power day spans two 09:00 Central gas days (engine)", () =>
        {
            var result = FullLoad(day);
            Equal("12000", result.Energy.ToExactString(), "MWh");
            Equal("84000", result.ConsumptionFuel.ToExactString(), "total MMBtu");
            var totals = result.FuelByGasDay(gas);
            Equal(2, totals.Length, "gas days");
            Equal(day.AddDays(-1), totals[0].GasDay, "first gas date");
            Equal(TimeSpan.FromHours(10), totals[0].Elapsed, "January 4 hours");
            Equal("35000", totals[0].ConsumptionFuel.ToExactString(), "January 4 MMBtu");
            Equal(day, totals[1].GasDay, "second gas date");
            Equal(TimeSpan.FromHours(14), totals[1].Elapsed, "January 5 hours");
            Equal("49000", totals[1].ConsumptionFuel.ToExactString(), "January 5 MMBtu");
            Equal("40000", totals[0].GuaranteedFuel.ToExactString(), "January 4 guaranteed MMBtu");
            Equal("56000", totals[1].GuaranteedFuel.ToExactString(), "January 5 guaranteed MMBtu");

            // Spring loses an hour before the boundary. Autumn repeats one. Use quarter-hours in both.
            foreach (var (date, hours) in new[] { (new DateOnly(2041, 3, 10), 9), (new DateOnly(2041, 11, 3), 11) })
            {
                var dst = FullLoad(date, 15).FuelByGasDay(gas);
                Equal(TimeSpan.FromHours(hours), dst[0].Elapsed, "elapsed before the gas boundary");
                Equal(TimeSpan.FromHours(14), dst[1].Elapsed, "elapsed after the gas boundary");
                Equal("49000", dst[1].ConsumptionFuel.ToExactString(), "post-boundary MMBtu");
            }
        });
        Check("TM-02: the floating fuel side prices January 4 at 3 and January 5 at 5 (engine)", () =>
        {
            var result = FullLoad(day);
            var grid = result.Rows.Select(row => row.Interval).ToArray();
            var prior = DayContract(1, day.AddDays(-1));
            var current = DayContract(2, day);
            var requests = gas.FuelRequests(grid, thermal.FuelCurve, [current, prior]);
            Equal(prior.Key, requests[9].Contract, "09:00 Eastern fuel contract");
            Equal(current.Key, requests[10].Contract, "10:00 Eastern fuel contract");
            Equal("350000", FuelExpense(result, requests, prior, current).ToExactString(), "USD fuel expense");
            RefuseFuel("thermal_gas_day", () => gas.FuelRequests(grid, thermal.FuelCurve, [current]));
            RefuseFuel("thermal_gas_day", () => gas.FuelRequests(grid, thermal.FuelCurve, [prior, current, DayContract(3, day)]));
            RefuseFuel("thermal_gas_day", () => gas.FlowDate(grid[9] with { End = grid[10].End }));
        });

        Check("TM-17: scenario tree only, binding notice precedes the price split", () =>
        {
            // One cutoff observation, then four hours at either 100 or 10 with equal probability.
            ImmutableArray<ThermalPriceNode> continuation = [new(0, 1, 100, 4), new(1, 1, 10, 4)];
            ImmutableArray<ThermalPriceNode>[] tree =
            [
                [new(-1, 1, 10, 4)],
                [new(0, 0.5m, 100, 4), new(0, 0.5m, 10, 4)],
                continuation, continuation, continuation
            ];
            ThermalScenarioResult WithNotice(int hours) => PriceTree(Plant(lead: hours), tree,
                startup: 25000, variableCost: "3", availableMw: "500", levels: 3);

            var binding = WithNotice(1);
            Equal(1m, binding.ExpectedStarts, "starts with notice");
            Equal(41900m, binding.OperatingPv, "value with notice");
            var immediate = WithNotice(0);
            Equal(0.5m, immediate.ExpectedStarts, "starts without notice");
            Equal(56500m, immediate.OperatingPv, "value without notice");
        });
    }

    private static PowerClock EasternClock() => PowerClock.Capture(TimeZoneInfo.FindSystemTimeZoneById("America/New_York"));
    private static PowerClock CentralClock() => PowerClock.Capture(TimeZoneInfo.FindSystemTimeZoneById("America/Chicago"))
        .CaptureForDelivery(new(2041, 1, 1), new(2042, 1, 1));

    private MarketContract DayContract(int id, DateOnly day) =>
        new(thermal.Fixture.K(id), ContractKind.Forward, day, day.AddDays(1), Fixture.Utc("2040-12-31T00:00:00Z"), null);

    private static void RefuseFuel(string code, Action action)
    {
        try { action(); }
        catch (MarketDataException e) when (e.Code == code) { return; }
        throw new InvalidOperationException($"Expected {code}.");
    }

    private ThermalTollResult FullLoad(DateOnly day, int minutes = 60)
    {
        var terms = Plant() with
        {
            Clock = thermal.Fixture.R("eastern"), OperatingClock = EasternClock(), IntervalMinutes = minutes,
            GuaranteedFuel = thermal.FuelTerms("8", "0", "0")
        };
        var grid = PowerHours.Compile(day, day.AddDays(1), terms.OperatingClock, TimeOfUse.All(minutes), [], minutes);
        var output = thermal.Mw("500");
        return ThermalToll.Evaluate(terms, new(grid[0].Start, ThermalCommitment.Online, TimeSpan.FromHours(4), output, 0),
            [.. grid.Select(hour => new ThermalDispatchInterval(hour.Delivery, ThermalCommitment.Online, output, output, null))]);
    }

    private ExactMoney FuelExpense(ThermalTollResult result, ImmutableArray<CurveRequest> requests,
        MarketContract prior, MarketContract current)
    {
        var f = thermal.Fixture;
        var quote = thermal.FuelQuote;
        var curve = f.Direct(thermal.FuelCurve.Code, prior.Key, quote.Key, SettlementKind.Index)
            with { Constituents = [prior.Key, current.Key] };
        var model = new CurveModel(f.Revision, f.Reference, [thermal.FuelSpec], [quote], [prior, current], [curve], [], [],
            [new(f.S(2), prior.Key, quote.Key, null), new(f.S(3), current.Key, quote.Key, null)]);
        var snapshot = f.Snapshot() with { Selections = [f.Select(2, QuoteKind.Outright, quote.Key.Code, "3"),
            f.Select(3, QuoteKind.Outright, quote.Key.Code, "5")] };
        var port = new OperatingOutputPort(new(f.Revision, Guid.NewGuid(), 1), result.Terms.Resource.Asset,
            OperatingOutputKind.ConsumptionFuelInput, thermal.FuelSpec.Key);
        var periods = result.Rows.Select((row, i) => new OperatingSidePeriod(row.Interval, new(2041, 1, 1),
            new(2041, 2, 1), new(port, null), requests[i]));
        var side = new FloatingSide(Guid.NewGuid(), new OperatingSideTerms(new(D("1"), thermal.RightSpec.Key), quote,
            null, ComponentKind.Delivery, [.. periods], OperatingSideTerms.SupportedImplementation,
            new(CalendarBinding.NotApplicable(), CalendarBinding.NotApplicable(), CalendarBinding.NotApplicable(), SideCalendarPolicy.Implementation)));
        var quantities = OperatingQuantityInputs.Scenario(snapshot,
            [.. result.Rows.Select(row => new OperatingScenarioQuantityCell(port, row.Interval, row.ConsumptionFuel))],
            OperatingQuantityInputs.ScenarioImplementation);
        var context = new SideValuationContext(model.Build(snapshot, side.Dependencies),
            new ExplicitDiscounting(D("1"), DiscountFactorSource.Undiscounted)).WithOperatingQuantities(quantities);
        return side.PV(context).PresentValue;
    }
}
