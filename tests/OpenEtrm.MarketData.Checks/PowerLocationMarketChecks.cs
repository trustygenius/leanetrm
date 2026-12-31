using System.Collections.Immutable;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Power;
using OpenEtrm.MarketData.Trading;

// One location with a day-ahead and a real-time price, and contracts that settle on either.
internal static class PowerLocationMarketChecks
{
    // November 2031 has 721 hours. The strike is 40, the real-time mark 42 and the day-ahead mark 30.
    private const string RealTimeValue = "1442";
    private const string DayAheadValue = "-7210";

    internal static int Run()
    {
        PricesEachMarketFromItsOwnCurve();
        PricesABookedProgramFromItsMarketsCurve();
        KeepsTheFirstCurveForContractsThatNameNoMarket();
        RefusesAMarketTheLocationHasNoPriceFor();
        KeepsTheIdentityOfContractsThatNameNoMarket();
        RefusesTwoPricesForOneMarket();
        TellsWhetherABookedDeliveryHasItsPrices();
        Console.WriteLine("PASS power location markets: day-ahead -7210 and real-time 1442 at one location, unnamed contracts keep the first curve and their identity, missing and duplicate markets refuse, and a delivery without its price is known before it is valued");
        return 7;
    }

    private static void PricesEachMarketFromItsOwnCurve()
    {
        var fixture = new PpaAcceptanceFixture();
        var assignments = BothMarkets(fixture);
        foreach (var stored in new[] { false, true })
        {
            Equal(Value(fixture, assignments, PowerMarket.RealTime, stored), RealTimeValue);
            Equal(Value(fixture, assignments, PowerMarket.DayAhead, stored), DayAheadValue);
        }
        // The two in one request, so that neither contract's price reaches the other.
        var dayAhead = Contract(fixture, PowerMarket.DayAhead);
        var realTime = Contract(fixture, PowerMarket.RealTime);
        var market = fixture.Market(fixture.From.AddDays(-1));
        var session = fixture.Prepare(market, [dayAhead, realTime], assignments: assignments).Session(market.Build);
        Equal(PresentValue(fixture, session, dayAhead), DayAheadValue);
        Equal(PresentValue(fixture, session, realTime), RealTimeValue);
    }

    // What the 721 hours delivered are worth, without the strike paid for them.
    private static void PricesABookedProgramFromItsMarketsCurve()
    {
        var fixture = new PpaAcceptanceFixture();
        Equal(Delivered(fixture, BothMarkets(fixture), PowerMarket.RealTime), "30282");
        Equal(Delivered(fixture, BothMarkets(fixture), PowerMarket.DayAhead), "21630");
        Equal(Delivered(fixture, BothMarkets(fixture), null), "30282");
        Refuses("location_valuation_missing", () => Delivered(fixture, fixture.Assignments, PowerMarket.RealTime));
    }

    private static void KeepsTheFirstCurveForContractsThatNameNoMarket()
    {
        var fixture = new PpaAcceptanceFixture();
        foreach (var stored in new[] { false, true })
            Equal(Value(fixture, BothMarkets(fixture), null, stored), RealTimeValue);
    }

    private static void RefusesAMarketTheLocationHasNoPriceFor()
    {
        var fixture = new PpaAcceptanceFixture();
        var realTimeOnly = BothMarkets(fixture).Where(a => a.Market == PowerMarket.RealTime).ToImmutableArray();
        // An assignment of the market definitions states no market, so it answers no contract that names one.
        var statesNone = fixture.Assignments;
        foreach (var stored in new[] { false, true })
        {
            Refuses("location_valuation_missing", () => Value(fixture, realTimeOnly, PowerMarket.DayAhead, stored));
            Refuses("location_valuation_missing", () => Value(fixture, statesNone, PowerMarket.RealTime, stored));
        }
    }

    private static void KeepsTheIdentityOfContractsThatNameNoMarket()
    {
        var fixture = new PpaAcceptanceFixture();
        var terms = fixture.Terms(fixture.Profile);
        PowerPhysicalSide Side(PowerMarket? market) =>
            new(Guid.NewGuid(), terms, fixture.Asset.Location, SyntheticSideCalendars.Interval(terms, false), market);
        var unnamed = DefinitionIdentity.For(Side(null));
        var dayAhead = DefinitionIdentity.For(Side(PowerMarket.DayAhead));
        var realTime = DefinitionIdentity.For(Side(PowerMarket.RealTime));
        Equal(unnamed.Canonical.Contains("\"power_physical_side_v3\"", StringComparison.Ordinal), true);
        Equal(unnamed.Canonical.Contains("Market", StringComparison.Ordinal), false);
        Equal(dayAhead.Canonical.Contains("\"power_physical_side_v4\"", StringComparison.Ordinal), true);
        Equal(new[] { unnamed.Digest, dayAhead.Digest, realTime.Digest }.Distinct().Count(), 3);
    }

    private static void RefusesTwoPricesForOneMarket()
    {
        var fixture = new PpaAcceptanceFixture();
        var both = BothMarkets(fixture);
        var twice = both.Select(a => a with { Market = PowerMarket.RealTime, PricesUnnamed = false }).ToImmutableArray();
        Refuses("location_valuation_overlap", () => Value(fixture, twice, PowerMarket.RealTime, stored: false));
        var bothUnnamed = both.Select(a => a with { PricesUnnamed = true }).ToImmutableArray();
        Refuses("location_valuation_overlap", () => Value(fixture, bothUnnamed, null, stored: false));
    }

    // Known without valuing anything, for each Side of a booked contract. The payment delivers nothing, so it needs no price.
    private static void TellsWhetherABookedDeliveryHasItsPrices()
    {
        var fixture = new PpaAcceptanceFixture();
        var both = BothMarkets(fixture);
        var realTimeOnly = both.Where(a => a.Market == PowerMarket.RealTime).ToImmutableArray();
        // The last day of the month has no price; the assignment before it ends when that day starts.
        var allButADay = realTimeOnly.Select(a => a with { To = fixture.To.AddDays(-1) }).ToImmutableArray();
        var elsewhere = realTimeOnly.Select(a => a with { Location = new(fixture.Asset.Location.Revision, "elsewhere") }).ToImmutableArray();
        var month = new DeliveryCoverage(fixture.From, fixture.To);
        var untilTheLastDay = new DeliveryCoverage(fixture.From, fixture.To.AddDays(-1));
        string Priced(PowerMarket? named, ImmutableArray<LocationAssignment> assignments, DeliveryCoverage coverage)
        {
            var contract = Contract(fixture, named);
            contract = RetainedSideSchedules.Attach(contract,
                contract.Sides.ToDictionary(m => m.Side.Id, m => ScheduleDefinitionCompiler.Generate(m.Side)));
            var market = fixture.Market(fixture.From.AddDays(-1));
            var reference = fixture.Prepare(market, [fixture.Physical()], assignments: fixture.Assignments).Reference with { Assignments = assignments };
            return string.Join(' ', contract.Memberships.Select(m => reference.AssignsPrices(m.Side, coverage) ? "yes" : "no"));
        }
        Equal(Priced(PowerMarket.DayAhead, both, month), "yes yes");
        Equal(Priced(null, both, month), "yes yes");
        Equal(Priced(PowerMarket.RealTime, realTimeOnly, month), "yes yes");
        Equal(Priced(PowerMarket.DayAhead, realTimeOnly, month), "no yes");
        Equal(Priced(PowerMarket.RealTime, fixture.Assignments, month), "no yes");
        Equal(Priced(PowerMarket.RealTime, allButADay, month), "no yes");
        Equal(Priced(PowerMarket.RealTime, allButADay, untilTheLastDay), "yes yes");
        Equal(Priced(null, elsewhere, month), "no yes");
    }

    // The location had a real-time curve first and was given a day-ahead one later.
    private static ImmutableArray<LocationAssignment> BothMarkets(PpaAcceptanceFixture fixture)
    {
        LocationAssignment Priced(string code, string curve, PowerMarket market, bool unnamed) =>
            new(code, fixture.Asset.Location, ValuedAttribute.Energy, fixture.From, fixture.To, fixture.C(curve),
                fixture.EnergyPrice, ExactDecimal.Parse("0")) { Market = market, PricesUnnamed = unnamed };
        return [Priced("real_time", "synthetic_energy", PowerMarket.RealTime, true),
            Priced("day_ahead", "synthetic_hub", PowerMarket.DayAhead, false)];
    }

    private static PpaInstrument Contract(PpaAcceptanceFixture fixture, PowerMarket? market)
    {
        var unnamed = fixture.Physical();
        var delivery = (PowerPhysicalSide)unnamed.Memberships[0].Side;
        var named = new PowerPhysicalSide(Guid.NewGuid(), delivery.Terms, delivery.Location, delivery.CalendarPolicy, market);
        return new(Guid.NewGuid(), fixture.Definitions, fixture.Reference,
            unnamed.Memberships.SetItem(0, unnamed.Memberships[0] with { Side = named }), false, PpaInstrument.Implementation);
    }

    private static string Value(PpaAcceptanceFixture fixture, ImmutableArray<LocationAssignment> assignments, PowerMarket? named, bool stored)
    {
        var contract = Contract(fixture, named);
        if (stored)
            contract = RetainedSideSchedules.Attach(contract,
                contract.Sides.ToDictionary(m => m.Side.Id, m => ScheduleDefinitionCompiler.Generate(m.Side)));
        var market = fixture.Market(fixture.From.AddDays(-1));
        return PresentValue(fixture, fixture.Prepare(market, [contract], assignments: assignments).Session(market.Build), contract);
    }

    private static string Delivered(PpaAcceptanceFixture fixture, ImmutableArray<LocationAssignment> assignments, PowerMarket? named)
    {
        var side = Contract(fixture, named).Memberships[0].Side;
        var definition = ScheduleDefinitionCompiler.Generate(side);
        var program = BookedSideProgram.Compile(definition);
        var market = fixture.Market(fixture.From.AddDays(-1));
        // Prepared for a contract that any assignment can price, so that only the program looks its own price up.
        var inputs = fixture.Prepare(market, [fixture.Physical()], assignments: fixture.Assignments);
        var sources = new ScheduleMarketSources(market.Build.Graph.Plan.Context, market.Build,
            inputs.Reference with { Assignments = assignments }, inputs.Read, inputs.KnowledgePolicy, inputs.Policy, [], []);
        return sources.Evaluate(program, side.Id, market.Build,
            new ExplicitDiscounting(ExactDecimal.Parse("1"), DiscountFactorSource.Undiscounted)).PresentValue.ToExactString();
    }

    private static string PresentValue(PpaAcceptanceFixture fixture, IntervalValuationSession session, PpaInstrument contract) =>
        session.Value(contract, new(fixture.From, fixture.To),
            new ExplicitDiscounting(ExactDecimal.Parse("1"), DiscountFactorSource.Undiscounted)).PresentValue.ToExactString();

    private static void Equal<T>(T actual, T expected)
    {
        if (!EqualityComparer<T>.Default.Equals(actual, expected)) throw new Exception($"Expected {expected}; got {actual}.");
    }

    private static void Refuses(string code, Func<string> value)
    {
        string result;
        try { result = value(); }
        catch (MarketDataException error) when (error.Code == code) { return; }
        throw new Exception($"Expected {code}; got {result}.");
    }
}
