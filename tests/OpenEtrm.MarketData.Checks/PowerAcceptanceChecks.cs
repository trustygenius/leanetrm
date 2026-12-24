using System.Collections.Immutable;
using OpenEtrm.MarketData.Power;
using OpenEtrm.MarketData.Power.Structured;
using OpenEtrm.MarketData.Trading;
using static PpaAcceptanceFixture;

internal sealed partial class PowerAcceptanceChecks
{
    private int passed;

    internal static int Run()
    {
        var suite = new PowerAcceptanceChecks();
        suite.SwapsAndCurves();
        suite.Ppa();
        suite.SparkSpread();
        suite.HeatRateCalls();
        suite.Toll();
        suite.Timing();
        suite.Valuation();
        return suite.passed;
    }

    private void Check(string name, Action verify)
    {
        try { verify(); }
        catch (Exception error)
        {
            throw new InvalidOperationException($"Power acceptance {name} failed. {error.Message}", error);
        }
        Console.WriteLine($"PASS power acceptance {name}");
        passed++;
    }

    private static void Equal<T>(T expected, T actual, string measure)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new InvalidOperationException($"{measure} expected {expected}, got {actual}.");
    }

    private static ValueMeasureSet ValuePpa(PpaAcceptanceFixture fixture, PpaAcceptanceFixture.MarketInputs market,
        PpaInstrument instrument, DateTimeOffset end, string capacityMw, QuantitySeries? meter = null)
    {
        var inputs = fixture.Prepare(market, [instrument], meter);
        var undiscounted = new ExplicitDiscounting(D("1"), DiscountFactorSource.Undiscounted);
        var unit = inputs.Session(market.Build).Value(instrument, new(fixture.From, end), undiscounted);
        return ValueMeasures.From(unit).Scale(D(capacityMw));
    }

    private readonly ThermalTollExtrinsicChecks.ThermalEnv thermal =
        ThermalTollExtrinsicChecks.ThermalEnv.Create("50", "4");

    // Isolate each constraint on the same initially offline 200–500 MW plant.
    private ThermalTollTerms Plant(string heatRate = "7", int minUp = 1, int minDown = 0, int lead = 0) =>
        thermal.BuildTerms(minOut: "200", maxOut: "500", rampUp: "500", rampDown: "500",
            startupMax: "500", shutdownMax: "500", minUpHours: minUp, minDownHours: minDown,
            leadHours: lead, maxStarts: 8, heatRate: heatRate, noLoad: "0", startupFuel: "0");

    private ThermalScenarioResult Dispatch(ThermalTollTerms terms, decimal[] power, decimal gas = 4,
        string variableCost = "3", decimal startup = 0, string availableMw = "500", int levels = 3)
    {
        var path = power.Select((price, i) =>
            ImmutableArray.Create(new ThermalPriceNode(i == 0 ? -1 : 0, 1, price, gas))).ToArray();
        return PriceTree(terms, path, startup, variableCost, availableMw, levels);
    }

    private ThermalScenarioResult PriceTree(ThermalTollTerms terms, ImmutableArray<ThermalPriceNode>[] nodes,
        decimal startup, string variableCost, string availableMw, int levels)
    {
        var (grid, plan, initial) = thermal.BuildHorizon(nodes.Length, availableMw: _ => availableMw);
        var steps = grid.Select((hour, i) =>
            new ThermalScenarioStep(hour.Interval.Start, 1, 1, 0, 0, 0, nodes[i]));
        return ThermalScenarioToll.Price(terms, initial, plan, grid, "consumption", D(variableCost),
            new ThermalScenarioInputs(levels, startup, 0, [.. steps]));
    }
}
