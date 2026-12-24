using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Iso.Physical;
using OpenEtrm.MarketData.Power;
using OpenEtrm.MarketData.Power.Structured;
using static OpenEtrm.MarketData.Iso.Physical.IsoFuelKind;
using static OpenEtrm.MarketData.Iso.Physical.IsoGenerationFactKind;
using static PpaAcceptanceFixture;

internal sealed partial class PowerAcceptanceChecks
{
    internal static void RunCommitmentFuel()
    {
        var suite = new PowerAcceptanceChecks();
        suite.CommitmentFuel();
        Console.WriteLine($"{suite.passed} commitment and fuel checks passed.");
    }

    private void CommitmentFuel()
    {
        var day = new DateOnly(2041, 1, 5);
        var clock = new ThermalGasDay(CentralClock());
        var f = new Generation(day);
        for (var h = 0; h < 24; h++) f.Fact(Award, h, "500");
        var position = f.Position().DayAhead.Position;
        var gas = f.Key("mmbtu");
        var heatRate = new QuantityFactor(D("7"), gas, f.Market.EnergyQuantity, QuantityFactor.Implementation);
        var fuel = new IsoGenerationFuelInputs(position.Resource, heatRate, [], null);
        var prior = f.Start.AddDays(-1);
        var intraday = f.Start.AddHours(13);
        var known = intraday.AddMinutes(15);
        var source = Guid.Parse("00000000-0000-0000-0000-000000000001");

        IsoFuelRevision Supply(IsoFuelKind kind, string value) =>
            new(source, day, kind, 1, prior, prior, ExactQuantity.Parse(value, gas));
        IsoGenerationFuelCoverage Read(IsoGenerationFuelInputs input, DateTimeOffset at, DateTimeOffset cutoff,
            DateOnly? flow = null, IEnumerable<IsoGenerationFact>? facts = null) =>
            IsoGenerationFuelCoverage.Calculate(new(position, day, f.To, cutoff, facts ?? f.Facts, [], null, []),
                flow ?? day, at, clock, input);

        Check("TM-08: an award leaves fuel open on both Central gas days", () =>
        {
            var first = Read(fuel, prior, prior, day.AddDays(-1));
            var second = Read(fuel, prior, prior);
            Equal("5000", first.AwardedEnergy.ToExactString(), "first MWh");
            Equal("35000", first.OpenFuel.ToExactString(), "first MMBtu short");
            Equal("7000", second.AwardedEnergy.ToExactString(), "second MWh");
            Equal("49000", second.ImpliedFuel.ToExactString(), "second MMBtu");
            Equal("0", second.ConfirmedSupply.ToExactString(), "confirmed MMBtu");
            Equal("49000", second.OpenFuel.ToExactString(), "second MMBtu short");
            Equal("0", second.UncommittedGas.ToExactString(), "uncommitted MMBtu");
            Equal(null, second.ActualBurn, "no forecast as burn");
        });

        var confirmed = Supply(Confirmed, "49000");
        Check("TM-09: purchased gas remains uncommitted before an award", () =>
        {
            var result = Read(fuel with { Supply = [confirmed] }, prior, prior, facts: []);
            Equal("0", result.AwardedEnergy.ToExactString(), "committed MWh");
            Equal("-49000", result.OpenFuel.ToExactString(), "signed exposure");
            Equal("49000", result.UncommittedGas.ToExactString(), "long MMBtu");
            Equal(null, result.Intervals[0].Award, "award not yet posted");
            Equal(null, result.ScheduledSupply, "no pipeline response");
        });

        var nomination = Supply(Nominated, "42000");
        var revised = nomination with { Revision = 2, EffectiveAt = intraday, KnownAt = known,
            Quantity = ExactQuantity.Parse("49000", gas) };
        Check("TM-10: both effective and knowledge boundaries govern an intraday revision", () =>
        {
            var inputs = fuel with { Supply = [revised, nomination] };
            Equal("42000", Read(inputs, intraday.AddMicroseconds(-1), known).NominatedSupply!.ToExactString(), "before effective");
            Equal("42000", Read(inputs, intraday, known.AddMicroseconds(-1)).NominatedSupply!.ToExactString(), "before known");
            var now = Read(inputs, intraday, known);
            Equal("49000", now.NominatedSupply!.ToExactString(), "whole gas day at both boundaries");
            Equal("49000", now.OpenFuel.ToExactString(), "nomination alone is not confirmation");
            Equal(revised, now.SupplyHeads.Single(), "selected revision");
            var withdrawal = revised with { Revision = 3, KnownAt = known.AddMinutes(1), Quantity = null };
            Equal(null, Read(inputs with { Supply = [withdrawal, revised, nomination] }, intraday,
                withdrawal.KnownAt).NominatedSupply, "no revival after withdrawal");

            var responses = fuel with { Supply = [nomination with { Kind = Confirmed }, revised with { Kind = Confirmed }] };
            Equal("7000", Read(responses, intraday, known.AddMicroseconds(-1)).OpenFuel.ToExactString(), "prior confirmation");
            Equal("0", Read(responses, intraday, known).OpenFuel.ToExactString(), "revised confirmation");
            Equal("35000", Read(fuel with { Supply = [confirmed] }, prior, prior, day.AddDays(-1))
                .OpenFuel.ToExactString(), "no cross-day supply");
        });

        var schedule = Supply(Scheduled, "49000");
        var cut = schedule with { Revision = 2, EffectiveAt = intraday, KnownAt = known,
            Quantity = ExactQuantity.Parse("35000", gas) };
        Check("TM-11: a pipeline cut reduces fuel cover without assigning the lost hours", () =>
        {
            var inputs = fuel with { Supply = [confirmed, cut, schedule] };
            var before = Read(inputs, intraday, known.AddMicroseconds(-1));
            Equal("7000", before.FuelLimitedEnergy!.ToExactString(), "MWh before cut");
            Equal("0", before.EnergyShortfall!.ToExactString(), "no initial shortfall");
            var after = Read(inputs, intraday, known);
            Equal("49000", after.ConfirmedSupply.ToExactString(), "unchanged confirmation");
            Equal("0", after.OpenFuel.ToExactString(), "implied less confirmed");
            Equal("35000", after.ScheduledSupply!.ToExactString(), "scheduled MMBtu");
            Equal("14000", after.PipelineCut!.ToExactString(), "cut MMBtu");
            Equal("5000", after.FuelLimitedEnergy!.ToExactString(), "supported MWh");
            Equal("2000", after.EnergyShortfall!.ToExactString(), "uncovered MWh");
            Equal(true, after.Intervals.All(x => x.Available is null), "no invented availability");
        });

        Check("RT-13: a partial hourly award leaves native five-minute flexibility", () =>
        {
            var partial = new Generation(day);
            partial.Fact(Award, 10, "300");
            partial.Availability(10, "500");
            partial.Fact(Award, 11, "300");
            partial.Fact(Available, 132, "310");
            partial.Fact(Available, 133, "270");
            var result = Read(fuel, prior, prior, facts: partial.Facts);
            Equal("600", result.AwardedEnergy.ToExactString(), "two hourly awards counted once");
            Equal(12, result.Intervals.Count(x => x.UncommittedMw == D("200")), "intervals with 200 MW free");
            Equal(D("10"), result.Intervals[12].UncommittedMw, "five-minute flexibility");
            Equal(D("30"), result.Intervals[13].UnavailableAwardMw, "next five-minute shortfall");
            Equal(null, result.Intervals[14].UncommittedMw, "availability unknown");
        });

        Check("E2E-04 step 11: a forced outage leaves the award and pipeline cut intact", () =>
        {
            var outage = new Generation(day);
            for (var h = 10; h < 24; h++) outage.Availability(h, h < 14 ? "0" : "500");
            var result = Read(fuel with { Supply = [confirmed, cut] }, intraday, known,
                facts: f.Facts.Concat(outage.Facts));
            Equal("7000", result.AwardedEnergy.ToExactString(), "unchanged MWh");
            Equal(48, result.Intervals.Count(x => x.UnavailableAwardMw == D("500")), "four hours unavailable");
            Equal(true, result.Intervals.All(x => x.UncommittedMw == D("0")), "no negative flexibility");
            Equal("2000", result.EnergyShortfall!.ToExactString(), "cut counted once");
        });

        Check("TM-10: incompatible or ambiguous supply and incomplete award history are refused", () =>
        {
            void Invalid(IsoGenerationFuelInputs inputs) =>
                RefuseFuel("iso_generation_fuel", () => Read(inputs, intraday, known));
            Invalid(fuel with { Resource = f.Key("other_unit") });
            Invalid(fuel with { HeatRate = new(D("7"), gas, f.Market.PowerQuantity, QuantityFactor.Implementation) });
            Invalid(fuel with { Supply = [confirmed, confirmed] });
            Invalid(fuel with { Supply = [Supply(Confirmed, "-1")] });
            Invalid(fuel with { Supply = [confirmed with { Quantity = ExactQuantity.Parse("1", f.Key("other")) }] });
            Invalid(fuel with { Supply = [confirmed, Supply(Scheduled, "50000")] });
            RefuseFuel("iso_generation_gap", () => Read(fuel, intraday, known, facts: []));
        });

        Check("TM-11: separate obligations retain their own schedules and exact fractional energy", () =>
        {
            var other = Guid.Parse("00000000-0000-0000-0000-000000000002");
            var second = Supply(Confirmed, "10") with { ObligationId = other };
            var part = fuel with { Supply = [second, confirmed, cut] };
            var pending = Read(part, intraday, known);
            Equal("49010", pending.ConfirmedSupply.ToExactString(), "both confirmations");
            Equal(null, pending.EnergyShortfall, "schedule still incomplete");
            var complete = Read(part with { Supply = [..part.Supply, Supply(Scheduled, "1") with { ObligationId = other }] },
                intraday, known);
            Equal("35001/7", complete.FuelLimitedEnergy!.ToExactString(), "exact MWh");
            Equal("13999/7", complete.EnergyShortfall!.ToExactString(), "exact shortage");
        });

        foreach (var (flow, hours, mwh, implied, burn, imbalance) in new[]
        {
            (day, 24, "12000", "84000", "72000", "2000"),
            (new DateOnly(2041, 3, 9), 23, "11500", "80500", "69000", "-1000"),
            (new DateOnly(2041, 11, 2), 25, "12500", "87500", "75000", "5000")
        })
        {
            Check($"TM-12: hourly fuel burn versus allocation over a {hours}-hour gas day", () =>
            {
                // Two Eastern operating days straddle one complete Central gas day.
                var two = new Generation(flow, 2);
                var count = hours + 24;
                for (var i = 0; i < count; i++) two.Fact(Award, i, "500");
                var evidence = two.Position().DayAhead.Evidence;
                var unit = two.Key("mmbtu");
                var rate = new QuantityFactor(D("7"), unit, two.Market.EnergyQuantity, QuantityFactor.Implementation);
                var allocated = new IsoFuelRevision(source, flow, Allocated, 1, two.Cutoff, two.Cutoff,
                    ExactQuantity.Parse("70000", unit));
                var readings = new QuantitySeries(source, "metered_energy", two.Market.Clock, 60, unit,
                    [..Enumerable.Range(0, count).Select(i => new QuantityCell(two.Start.AddHours(i),
                        two.Start.AddHours(i + 1), i >= 10 && i < 10 + hours ? D("3000") : D("1"), 1, two.Cutoff, source))]);
                var inputs = new IsoGenerationFuelInputs(two.Key("unit_1"), rate, [allocated], readings);
                IsoGenerationFuelCoverage View(IsoGenerationFuelInputs data) =>
                    IsoGenerationFuelCoverage.Calculate(evidence, flow, two.Cutoff, clock, data);
                var result = View(inputs);
                Equal(true, result.CoversWholeGasDay, "full day participation");
                Equal(hours * 12, result.Intervals.Length, "native intervals");
                Equal(mwh, result.AwardedEnergy.ToExactString(), "MWh");
                Equal(implied, result.ImpliedFuel.ToExactString(), "implied MMBtu");
                Equal(burn, result.ActualBurn!.ToExactString(), "metered MMBtu");
                Equal("70000", result.AllocatedSupply!.ToExactString(), "allocation");
                Equal(imbalance, result.BurnLessAllocation!.ToExactString(), "signed imbalance");
                var gap = View(inputs with { Burn = readings with { Cells = readings.Cells.RemoveAt(10) } });
                Equal(null, gap.ActualBurn, "no partial actual");
                Equal(null, gap.BurnLessAllocation, "no manufactured imbalance");
                Equal(hours - 1, gap.Burn!.Cells.Length, "incomplete evidence retained");
                Equal(null, View(inputs with { Supply = [] }).BurnLessAllocation, "absent allocation");
                RefuseFuel("iso_generation_window", () => IsoGenerationFuelCoverage.Calculate(
                    two.Position(loadFrom: flow.AddDays(1)).DayAhead.Evidence, flow, two.Cutoff, clock, inputs));
            });
        }

        Check("E2E-04 step 9: metered burn uses the selected hourly gas series independently of generation", () =>
        {
            var metered = new Generation(day);
            for (var i = 0; i < 24; i++) metered.Readings(i, "400");
            var meter = new QuantitySeries(source, "metered_energy", f.Market.Clock, 60, gas,
                [..Enumerable.Range(0, 24).Select(i => new QuantityCell(f.Start.AddHours(i),
                    f.Start.AddHours(i + 1), D("2890.5"), 1, f.Cutoff, source))]);
            IsoGenerationFuelCoverage View(QuantitySeries selected) =>
                Read(fuel with { Burn = selected, Supply = [Supply(Allocated, "70000")] },
                    f.Cutoff, f.Cutoff, facts: f.Facts.Concat(metered.Facts));
            var edge = View(meter);
            Equal(false, edge.CoversWholeGasDay, "participation ends before the gas day");
            Equal(meter.Id, edge.Burn!.Id, "burn series");
            Equal(14, edge.Burn.Cells.Length, "only participating readings for this gas day");
            Equal(meter.Cells[10], edge.Burn.Cells[0], "first contributing reading");
            Equal("40467", edge.ActualBurn!.ToExactString(), "14 metered hours in the participation window");
            Equal(null, edge.BurnLessAllocation, "partial participation cannot reconcile a whole-day allocation");
            var cell = meter.Cells[10];
            RefuseFuel("iso_generation_burn", () => View(meter with { Cells = [..meter.Cells, cell] }));
            RefuseFuel("iso_generation_burn", () => View(meter with { Quantity = f.Market.EnergyQuantity }));
            RefuseFuel("iso_generation_burn", () => View(meter with { IntervalMinutes = 5 }));
            RefuseFuel("iso_generation_burn", () => View(meter with { Cells = [cell with { KnownAt = f.Cutoff.AddMinutes(1) }] }));
            RefuseFuel("iso_generation_burn", () => View(meter with { Cells = [cell with { Value = D("-1") }] }));
        });
    }
}
