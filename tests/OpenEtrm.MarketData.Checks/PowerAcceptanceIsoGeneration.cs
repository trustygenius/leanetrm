using System.Collections.Immutable;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Iso;
using OpenEtrm.MarketData.Iso.Ftr;
using OpenEtrm.MarketData.Iso.Physical;
using OpenEtrm.MarketData.Power;
using OpenEtrm.MarketData.Risk;
using OpenEtrm.MarketData.Trading;
using OpenEtrm.Shared.Temporal;
using static OpenEtrm.MarketData.Iso.Physical.IsoGenerationFactKind;

internal sealed partial class PowerAcceptanceChecks
{
    internal static int RunIsoGeneration()
    {
        var suite = new PowerAcceptanceChecks();
        suite.GenerationAmounts();
        suite.GenerationEvidence();
        suite.GenerationIntake();
        suite.GenerationValuation();
        return suite.passed;
    }

    internal static void InspectGenerationSchedule(Action<SidedInstrument, SideValuationContext> inspect)
    {
        var f = new Generation();
        f.Hour(0, "500", "400", "80");
        inspect(f.Position(), f.Context(f.Start.AddHours(1)));
    }

    private void GenerationAmounts()
    {
        foreach (var (id, award, meter, rt, revenue) in new[]
        {
            ("RT-01", "500", "500", "80", "25000"),
            ("RT-02", "500", "400", "80", "17000"),
            ("RT-03", "500", "500", "15", "25000"),
            ("RT-04", "500", "0", "15", "17500"),
            ("RT-05", "500", "0", "100", "-25000"),
            ("RT-06", "500", "400", "-20", "27000"),
            ("RT-06 overgeneration", "300", "500", "80", "31000"),
            ("RT-06 overgeneration", "300", "500", "-20", "11000"),
            ("RT-12", "0", "500", "80", "40000")
        })
        {
            Check($"{id} award {award} MW, delivered {meter} MWh at RT {rt}", () =>
            {
                var f = new Generation();
                f.Hour(0, award, meter, rt);
                var position = f.Position();
                var at = f.Start.AddHours(1);
                var da = position.DayAhead.Report(f.Day, at).Lines.Single();
                var deviations = position.RealTime.Report(f.Day, at);
                Equal(EconomicClass.Realised, da.Class, "day-ahead class");
                Equal(12, deviations.Lines.Length, "native intervals");
                Equal(12, deviations.Totals.Single(t => t.Class == EconomicClass.Realised).Count, "actuals");
                Equal(da.AwardedEnergy, deviations.Lines.Select(l => l.AwardedEnergy!).Aggregate((a,b) => a.Add(b)), "award");
                var replacement = deviations.Lines.Select(l => l.Amount!).Aggregate((a,b) => a.Add(b));
                Equal(f.Money(revenue), da.Amount!.Add(replacement), "line reconciliation");
                Equal(f.Money(revenue), position.PV(f.Context(at)).PresentValue, "position");
                if (id == "RT-05") Equal(f.Money("-50000"), replacement, "replacement");
                if (id == "RT-01")
                {
                    Equal("0.27", deviations.Lines[0].DisplayAmount, "rounded only for display");
                    Equal(f.Money("0"), replacement, "exact offset of non-zero lines");
                }
            });
        }

        Check("RT-08 five-minute settlement retains the price of each reading", () =>
        {
            var f = new Generation();
            f.AwardHour(0, "0");
            for (var k = 0; k < 12; k++)
            {
                f.Fact(Meter, k, k < 5 ? "0.2" : "0");
                f.RtPrice(k, k < 6 ? "100" : "-100");
            }
            var p = f.Position();
            var at = f.Start.AddHours(1);
            var lines = p.RealTime.Report(f.Day, at);
            Equal(f.Money("100"), lines.Totals.Single().Amount, "day");
            Equal(f.Money("100"), p.RealTime.PV(f.Context(at)).Rows.Single().Amount, "month");
            var first = lines.Lines[0].Price!;
            Equal(1, first.Components.ProviderRevision, "provider revision");
            Equal(f.Prices[1].BatchId, first.BatchId, "batch");
            Equal(f.Price("1"), first.Components.CongestionComponent, "congestion");
            Equal(f.Price("-1"), first.Components.MarginalLossComponent, "loss");
        });

        foreach (var (day, hours, amount) in new[]
        {
            (new DateOnly(2026, 11, 1), 25, "600000"), (new DateOnly(2027, 3, 14), 23, "552000")
        })
        {
            Check($"RT-08 PJM {hours}-hour day", () =>
            {
                var f = new Generation(day);
                for (var h = 0; h < hours; h++) f.Hour(h, "480", "480", "20");
                var p = f.Position();
                var at = f.Start.AddHours(hours);
                var da = p.DayAhead.Report(day, at);
                var rt = p.RealTime.Report(day, at);
                Equal(hours, da.Lines.Length, "hours");
                Equal(hours * 12, rt.Lines.Length, "five-minute intervals");
                Equal(hours, da.Lines.Select(l => (l.Interval.HourBeginning, l.Interval.Occurrence)).Distinct().Count(), "labels");
                Equal(true, rt.Lines.All(l => l.Amount == f.Money("0")), "deviations");
                Equal(f.Money(amount), p.PV(f.Context(at)).PresentValue, "day");
            });
        }

        Check("RT-08 repeated hours keep distinct awards and display rounding never enters a total", () =>
        {
            var f = new Generation(new(2026, 11, 1));
            f.Hour(0, "0", "0", "10");
            f.Hour(1, "480", "480", "10");
            f.Hour(2, "0", "0", "10");
            var at = f.Start.AddHours(3);
            var rt = f.Position().RealTime.Report(f.Day, at);
            Equal(true, rt.Lines.All(l => l.Amount == f.Money("0")), "independent repeated hours");
            Equal(1, rt.Lines[12].Interval.HourBeginning, "first hour");
            Equal(1, rt.Lines[24].Interval.HourBeginning, "second hour");
            Equal(false, rt.Lines[12].Interval.Occurrence == rt.Lines[24].Interval.Occurrence, "occurrence");

            var ties = new Generation();
            ties.AwardHour(0, "0");
            ties.Fact(Meter, 0, "0.005");
            ties.Fact(Meter, 1, "0.005");
            ties.RtPrice(0, "1");
            ties.RtPrice(1, "1");
            var report = ties.Position().RealTime.Report(ties.Day, ties.Start.AddMinutes(10));
            Equal("0.00", report.Lines[0].DisplayAmount, "half cent ties to even");
            Equal(ties.Money("0.01"), report.Totals.Single(t => t.Class == EconomicClass.Realised).Amount, "two exact half cents");
        });

        Check("E2E-04 step 10 seven days of deviation lines reconcile to the monthly row", () =>
        {
            var f = new Generation(days: 7);
            for (var h = 0; h < 168; h++) f.Hour(h, "500", "400", "80");
            var p = f.Position();
            var at = f.Start.AddDays(7);
            for (var d = 0; d < 7; d++)
                Equal(f.Money("-192000"), p.RealTime.Report(f.Day.AddDays(d), at).Totals.Single().Amount, "daily deviations");
            Equal(f.Money("-1344000"), p.RealTime.PV(f.Context(at)).Rows.Single().Amount, "weekly deviations");
            Equal(f.Money("2856000"), p.PV(f.Context(at)).PresentValue, "weekly revenue");
        });
    }

    private void GenerationIntake()
    {
        Check("RT-12 valuation at the cutoff refuses a later day-ahead price even after delivery", () =>
        {
            var f = new Generation();
            f.AwardHour(0, "480");
            var at = f.Start.AddHours(1);
            f.Prices[0] = f.Prices[0] with { KnownAt = at.AddMicroseconds(1) };
            var later = f.Position();
            Refused("iso_generation_cutoff", () => later.DayAhead.PV(f.Context(at, knownAt: at)));
            f.Prices[0] = f.Prices[0] with { KnownAt = at };
            Equal(f.Money("24000"), f.Position().DayAhead.PV(f.Context(at, knownAt: at)).PresentValue, "inclusive cutoff");
        });

        foreach (var (day, count) in new[] { (new DateOnly(2026, 11, 1), 25), (new DateOnly(2027, 3, 14), 23) })
            Check($"E2E-04 step 6 and RT-12 full PJM award day with {count} hours", () =>
            {
                var f = new Generation(day);
                var position = f.Position().DayAhead.Position;
                var zero = IsoGenerationAwards.NotCleared(position, day);
                Equal(count, zero.Length, "all hours");
                Equal(true, zero.All(x => x.Mw == default(ExactDecimal)), "explicit zero");
                var rows = zero.Select((x, i) => FormattableString.Invariant($"{x.Start:O},{x.Occurrence},{i}")).ToArray();
                string FileFor(IEnumerable<string> body) => "start,occurrence,mw\n" + string.Join("\n", body) + "\n";
                var parsed = IsoGenerationAwards.Parse(position, day, FileFor(rows));
                Equal(count, parsed.Length, "read each hour");
                Equal(ExactDecimal.Parse("2"), parsed[2].Mw, "distinct third hour");
                Equal(count == 25 ? 2 : 1, parsed[2].Occurrence, "repeat");
                Refused("iso_generation_awards", () => IsoGenerationAwards.Parse(position, day, FileFor(rows.Skip(1))));
                Refused("iso_generation_awards", () => IsoGenerationAwards.Parse(position, day, FileFor(rows.Append(rows[0]))));
                foreach (var invalid in new[] { rows[2].Split(',')[0] + ",3,2", rows[0], "2026-11-01T01:00:00,1,2",
                    rows[2] + ",extra", rows[2][..^1] + "-1", rows[2][..^1] + "1e4" })
                    Refused("iso_generation_awards", () => IsoGenerationAwards.Parse(position, day,
                        FileFor(rows.Select((row, index) => index == 2 ? invalid : row))));
                Refused("iso_generation_awards", () => IsoGenerationAwards.Parse(position, day,
                    FileFor(rows).Replace("mw", "mwh", StringComparison.Ordinal)));
                Refused("iso_generation_awards", () => IsoGenerationAwards.Parse(position, day, new string('x', 1_000_001)));
                Refused("iso_generation_day", () => IsoGenerationAwards.NotCleared(position, f.To));
            });
    }

    private void GenerationEvidence()
    {
        foreach (var (id, award, meter, price, outage, before, after) in new[]
        {
            ("RT-05", "500", "0", "100", false, "25000", "-25000"),
            ("RT-11", "500", "0", "100", true, "-25000", "-25000"),
            ("RT-04", "500", "0", "15", false, "25000", "17500"),
            ("RT-12", "0", "500", "80", false, "0", "40000")
        })
        {
            Check($"{id} estimate, strict gap and late actual", () =>
            {
                var f = new Generation();
                f.Hour(0, award, null, price);
                if (outage) f.Availability(0, "0");
                var at = f.Start.AddHours(1);
                var strict = f.Position();
                // The first reading falls due between the hour and the next five-minute close.
                var pending = f.Position(estimate: true, deadline: 56);
                Equal(12, strict.RealTime.Report(f.Day, at).Gaps, "strict gaps");
                Equal("reading_missing", strict.RealTime.Report(f.Day, at).Lines[0].Reason, "strict reason");
                Equal(EconomicClass.Estimated, pending.RealTime.Report(f.Day, at).Totals.Single().Class, "pending class");
                Equal(f.Money(before), pending.PV(f.Context(at)).PresentValue, "estimated");
                var due = f.Start.AddMinutes(61);
                Equal(0, pending.RealTime.Report(f.Day, due.AddMicroseconds(-1)).Gaps, "before deadline");
                var report = pending.RealTime.Report(f.Day, due);
                Equal(1, report.Gaps, "at deadline");
                Equal("reading_overdue", report.Lines[0].Reason, "overdue");
                Refused("iso_generation_gap", () => pending.PV(f.Context(due)), "reading_overdue", "unit_1", f.Start.ToString("O"));
                var late = due.AddMinutes(1);
                f.Readings(0, meter, late);
                var actual = f.Position(estimate: true, deadline: 56);
                Equal(EconomicClass.Realised, actual.RealTime.Report(f.Day, late).Totals.Single().Class, "late actual");
                Equal(f.Money(after), actual.PV(f.Context(late)).PresentValue, "actual");
                Equal(true, actual.EconomicIdentity == pending.EconomicIdentity, "fixed terms");
                Equal(true, actual.PricingBindingIdentity != pending.PricingBindingIdentity, "changed evidence");
                Refused("iso_generation_binding", () => new IsoGenerationInstrument(Guid.NewGuid(), pending.DayAhead, actual.RealTime));
            });
        }

        Check("RT-12 withdrawn award, independent prices and ordered gap reasons", () =>
        {
            var f = new Generation();
            var at = f.Start.AddHours(1);
            f.Fact(Award, 0, null);
            var absent = f.Position();
            Equal(0, absent.DayAhead.Report(f.Day, f.Start).Lines.Length, "unawarded future");
            Equal(0, absent.RealTime.Report(f.Day, f.Start).Lines.Length, "future deviation");
            Equal("no_award", absent.DayAhead.Report(f.Day, at).Lines[0].Reason, "day ahead");
            Equal("no_award", absent.RealTime.Report(f.Day, at).Lines[0].Reason, "deviation");
            f.Facts.Clear();
            f.Fact(Award, 0, "0");
            f.Fact(Meter, 0, "-1");
            f.Fact(Meter, 1, "-1");
            f.RtPrice(1, "20");
            f.RtPrice(2, "20");
            f.Fact(Meter, 2, "1");
            var p = f.Position(estimate: true);
            Equal("day_ahead_price", p.DayAhead.Report(f.Day, at).Lines.Single().Reason, "no day-ahead price");
            var rt = p.RealTime.Report(f.Day, at);
            Equal("real_time_price", rt.Lines[0].Reason, "missing price before range");
            Equal("reading_out_of_range", rt.Lines[1].Reason, "unsigned");
            Equal(null, rt.Lines[1].Amount, "no amount for gap");
            Equal(f.Money("20"), rt.Lines[2].Amount, "independent RT");
            Equal(f.Money("-20"), f.Position(signed: true).RealTime.Report(f.Day, at).Lines[1].Amount, "station draw");
            Refused("iso_generation_gap", () => p.PV(f.Context(f.Start)), "day_ahead_price");
        });

        Check("RT-12 a missing award refuses settlement even with complete prices and metering", () =>
        {
            var f = new Generation();
            f.Hour(0, "0", "500", "80");
            var at = f.Start.AddHours(1);
            var explicitZero = f.Position();
            f.Facts.RemoveAt(0);
            var missing = f.Position();
            Equal(12, missing.RealTime.Report(f.Day, at).Gaps, "no award");
            Refused("iso_generation_gap", () => missing.PV(f.Context(at)), "no_award");
            Equal(f.Money("40000"), explicitZero.PV(f.Context(at)).PresentValue, "retained zero award");
            f.Facts.Reverse();
            f.Prices.Reverse();
            Equal(missing.PricingBindingIdentity, f.Position().PricingBindingIdentity, "stable evidence ordering");
        });

        Check("RT-08 strict grid, node, price components, ambiguity and evidence cutoff", () =>
        {
            var f = new Generation();
            f.Hour(0, "500", "500", "80");
            var reading = f.Facts[1];
            f.Facts.Add(reading);
            Refused("iso_generation_fact", () => f.Position());
            f.Facts.RemoveAt(f.Facts.Count - 1);
            f.Facts[1] = reading with { End = f.Start.AddHours(1) };
            Refused("iso_generation_fact", () => f.Position());
            f.Facts[1] = reading;
            var rt = f.Prices[1];
            f.Prices[1] = rt with { NodeId = Guid.NewGuid() };
            Refused("iso_generation_price", () => f.Position());
            f.Prices[1] = rt with { Role = IsoSeriesRole.RtVirtualHourlyLmp };
            Refused("iso_generation_price", () => f.Position());
            f.Prices[1] = rt with { Components = rt.Components with { TotalLmp = f.Price("79") } };
            Refused("iso_lmp_component_mismatch", () => f.Position());
            f.Prices[1] = rt with { KnownAt = f.Cutoff.AddMicroseconds(1) };
            Refused("iso_generation_cutoff", () => f.Position());
            f.Prices[1] = rt;
            f.Prices.Add(rt);
            Refused("iso_generation_price", () => f.Position());
        });

        Check("RT-01 release replay and interval eligibility use separate clocks", () =>
        {
            var f = new Generation();
            var release = f.Start.AddHours(-10.5);
            f.AwardHour(0, "500");
            f.Prices[0] = f.Prices[0] with { KnownAt = f.Start };
            var p = f.Position(replay: true);
            var unknown = p.DayAhead.Report(f.Day, release.AddMicroseconds(-1));
            Equal(0, unknown.Gaps, "open unavailable");
            Equal("day_ahead_price", unknown.Lines.Single().Reason, "before release");
            Equal(f.Money("25000"), p.DayAhead.Report(f.Day, release).Lines.Single().Amount, "at release");
            var interval = f.Position().DayAhead;
            Equal("day_ahead_price", interval.Report(f.Day, release).Lines.Single().Reason, "before knowledge");
            Equal(EconomicClass.Unrealised, interval.Report(f.Day, f.Start).Lines.Single().Class, "known");
        });
    }

    private void GenerationValuation()
    {
        Check("RT-11 outage exposes only the open deviation to the day contract", () =>
        {
            var f = new Generation();
            f.AwardHour(0, "500");
            f.Availability(0, "0");
            var at = f.Start.AddHours(-1);
            var p = f.Position(mark: true);
            var da = p.DayAhead.Report(f.Day, at).Lines.Single();
            Equal(EconomicClass.Unrealised, da.Class, "open award");
            Equal(f.Money("25000"), da.Amount, "award");
            var rt = p.RealTime.Report(f.Day, at);
            Equal(true, rt.Lines.All(l => l.Class == EconomicClass.Unrealised && l.Amount is null), "unpriced open lines");
            Equal(ExactQuantity.Parse("-500", f.Market.EnergyQuantity),
                rt.Lines.Select(l => l.Energy!).Aggregate((a,b) => a.Add(b)), "replacement energy");
            Equal(true, p.Dependencies.IsEmpty, "static");
            var context = f.Marked(at, "100");
            Equal(f.Contracts[0].Key, p.DependenciesAt(context.Snapshot).Single().Contract, "open day");
            Equal(f.Money("-50000"), p.RealTime.PV(context).PresentValue, "replacement");
            Equal(f.Money("-25000"), p.PV(context).PresentValue, "net");
            Equal(f.Money("-25500"), p.PV(f.Marked(at, "101")).PresentValue, "up one");
            Equal(true, p.DependenciesAt(f.Context(f.Start.AddHours(1)).Snapshot).IsEmpty, "ended");
            Refused("iso_generation_gap", () => f.Position().PV(f.Context(at)), "no_real_time_mark");
            Refused("iso_generation_curve", () => f.Position(mark: true, contracts: []).PV(context));
            var duplicate = f.Contracts[0] with { Key = new(f.Definition, Guid.NewGuid()) };
            Refused("iso_generation_curve", () => f.Position(mark: true, contracts: [f.Contracts[0], duplicate]).PV(context));
            Refused("iso_lmp_unit_mismatch", () => p.PV(f.Marked(at, "100", multiplier: "2")));
        });

        Check("TM-11 four unavailable hours of a fourteen-hour award", () =>
        {
            var f = new Generation();
            for (var h = 10; h < 24; h++) f.AwardHour(h, "500");
            for (var h = 10; h < 14; h++) f.Availability(h, "0");
            Equal(f.Money("190000"), f.Position(mark: true).PV(f.Marked(f.Start, "80")).PresentValue, "shortfall");
        });

        Check("RT-11 an ended estimate and an open deviation use different prices", () =>
        {
            var f = new Generation();
            f.AwardHour(0, "480");
            f.Availability(0, "0");
            f.RtPrice(0, "20");
            var p = f.Position(mark: true, estimate: true);
            var at = f.Start.AddMinutes(5);
            // First 40 MWh at 20. Only the other 440 MWh are exposed to the mark.
            Equal(f.Money("-800"), p.RealTime.Report(f.Day, at).Lines[0].Amount, "ended");
            Equal(f.Money("-20800"), p.PV(f.Marked(at, "100")).PresentValue, "mixed hour");
            Equal(f.Money("-21240"), p.PV(f.Marked(at, "101")).PresentValue, "only open exposure");
            f.Prices.RemoveAt(1);
            var gap = f.Position(mark: true, estimate: true);
            Refused("iso_generation_gap", () => gap.PV(f.Marked(at, "100")), "real_time_price");
        });

        Check("RT-11 dispatch is capped per interval and only exposed operating days consume a mark", () =>
        {
            var f = new Generation(days: 2);
            f.AwardHour(0, "500");
            f.AwardHour(24, "500");
            f.Fact(Instruction, 288, "600");
            f.Fact(Available, 288, "560");
            f.Fact(Instruction, 289, "440");
            f.Fact(Available, 290, "380");
            var p = f.Position(mark: true);
            var context = f.Marked(f.Start, "20", "80");
            Equal(f.Contracts[1].Key, p.DependenciesAt(context.Snapshot).Single().Contract, "day two");
            Equal(f.Money("49200"), p.PV(context).PresentValue, "5 - 5 - 10 MWh at 80");
            var previous = f.Context(f.Start, knownAt: f.Start.AddDays(-2));
            Equal(true, p.DependenciesAt(previous.Snapshot).IsEmpty, "later evidence ignored");
            Refused("iso_generation_cutoff", () => p.PV(previous));
        });

        Check("RT-08 partial months discount once per Side and leave at UTC midnight", () =>
        {
            var f = new Generation(new(2027, 1, 31), 2);
            for (var h = 0; h < 48; h++) f.Hour(h, "500", h < 24 ? "400" : "500", "80");
            var p = f.Position();
            var due = new DateTimeOffset(2027, 2, 3, 0, 0, 0, TimeSpan.Zero);
            var discounts = new GenerationDiscounts();
            var context = f.Context(due.AddMicroseconds(-1), discounts);
            Equal(2, p.DayAhead.GenerateSchedule().Rows.Count, "scheduled payments");
            // January 408,000 at .9 plus February 600,000 at .8.
            Equal(f.Money("847200"), p.PV(context).PresentValue, "discounted");
            Equal(4, discounts.Keys.Distinct().Count(), "one key per month per Side");
            Equal(f.Money("480000"), p.PV(f.Context(due, discounts)).PresentValue, "January due");
            Equal(f.Money("0"), p.PV(f.Context(due.AddMonths(1), discounts)).PresentValue, "fully paid");
            var partial = f.Position(loadFrom: f.Day.AddDays(1));
            Refused("iso_generation_window", () => partial.PV(context));
            Refused("iso_generation_window", () => partial.DayAhead.Report(f.Day, due));
            Equal(f.Money("600000"), partial.PV(f.Context(due)).PresentValue, "paid month need not be loaded");
            f.Facts.RemoveAt(0);
            var gap = f.Position();
            Refused("iso_generation_gap", () => gap.PV(context), "no_award");
            Equal(f.Money("600000"), gap.PV(f.Context(due)).PresentValue, "paid gap leaves PV");
            Equal(1, gap.DayAhead.Report(f.Day, due).Gaps, "paid gap remains visible");
            Refused("payment_before_completion", () => f.Position(lag: 1));
            var shortCalendar = new CalendarDefinition(f.Key("short"), f.Day, f.Day.AddDays(1), 0, [], CalendarDefinition.Implementation);
            Refused("payment_calendar", () => f.Position(calendar: shortCalendar));
        });

        Check("RT-12 no award before delivery needs neither mark nor discount", () =>
        {
            var f = new Generation();
            var discounts = new GenerationDiscounts();
            var p = f.Position();
            Equal(f.Money("0"), p.PV(f.Context(f.Start, discounts)).PresentValue, "no awards");
            Equal(0, discounts.Keys.Count, "unused factors");
            f.AwardHour(0, "500");
            Equal(f.Money("25000"), f.Position().PV(f.Context(f.Start)).PresentValue, "flat output, no mark");
        });

        Check("RT-01 the generation position is held once as a whole", () =>
        {
            var f = new Generation();
            var p = f.Position();
            var retained = new InstrumentIdentityMap(Guid.NewGuid()).Retain(p);
            Equal(true, ReferenceEquals(retained, p), "retained");
            Equal(false, p.EconomicIdentity == f.Position(deadline: 61).EconomicIdentity, "meter deadline identity");
            Equal(false, p.EconomicIdentity == f.Position(estimate: true).EconomicIdentity, "pending rule identity");
            Trade Hold(string quantity, DeliveryCoverage? coverage = null) => new(Guid.NewGuid(), Guid.NewGuid(),
                [new(Guid.NewGuid(), p, new(ExactDecimal.Parse(quantity), p.UnitQuantity.Specification), coverage: coverage)]);
            foreach (var q in new[] { "-1", "0.5", "2" }) Refused("risk_whole_position", () => Hold(q));
            Refused("risk_whole_position", () => Hold("1", new(f.Start, f.Start.AddDays(1))));
            var setup = new ValuationSetup(ValuationMeasure.PresentValue, ImmutableDictionary<Guid, FuturesMarketBinding>.Empty, null);
            Equal(1, ValuationPortfolio.FromTrades([Hold("1")], setup).Positions.Length, "one position");
            Refused("risk_whole_position", () => ValuationPortfolio.FromTrades([Hold("1"), Hold("1")], setup));
            Refused("iso_generation_market", () => f.Position(market: "ercot"), "ercot");
            Refused("iso_generation_measure", () => f.Position(measure: IsoPriceMeasure.CongestionComponent));
        });
    }

    private static void Refused(string code, Action action, params string[] detail)
    {
        try { action(); }
        catch (MarketDataException error) when (error.Code == code && detail.All(d => error.Message.Contains(d, StringComparison.Ordinal))) { return; }
        throw new InvalidOperationException($"Expected {code} {string.Join(" ", detail)}");
    }

    private sealed class GenerationDiscounts : ISideDiscounting
    {
        internal readonly List<SidePaymentKey> Keys = [];
        public ImmutableArray<SidePaymentFactor> Resolve(ImmutableArray<SidePaymentKey> payments, MarketSnapshot snapshot)
        {
            Keys.AddRange(payments);
            return [..payments.Select(key => new SidePaymentFactor(key,
                ExactDecimal.Parse(key.PaymentAt.Month == 2 ? "0.9" : "0.8"), snapshot, DiscountFactorSource.Explicit))];
        }
    }

    private sealed class Generation
    {
        private static readonly PowerClock Clock = PowerClock.Capture(TimeZoneInfo.FindSystemTimeZoneById("America/New_York"));
        private static readonly ExactDecimal One = ExactDecimal.Parse("1");
        private static readonly ExplicitDiscounting Par = new(One, DiscountFactorSource.Undiscounted);
        private readonly ReferenceRevision reference = new(Guid.NewGuid(), Guid.NewGuid());
        private readonly Guid node = Guid.NewGuid();
        private readonly Dictionary<IsoGenerationFactKind, Guid> series = [];
        internal readonly DefinitionRevision Definition = new(Guid.NewGuid(), Guid.NewGuid());
        internal readonly List<IsoGenerationFact> Facts = [];
        internal readonly List<IsoGenerationPrice> Prices = [];
        internal readonly IsoMarketContract Market;
        internal readonly DateOnly Day, To;
        internal readonly DateTimeOffset Start, Cutoff;
        internal readonly ImmutableArray<MarketContract> Contracts;
        private CurveKey Curve => new(Definition, "rt");
        internal ReferenceKey Key(string code) => new(reference, code);
        internal UnitPrice Price(string price) => new(ExactDecimal.Parse(price), new PriceUnit(Market.Currency, Market.EnergyQuantity, One));
        internal ExactMoney Money(string amount) => ExactMoney.Parse(amount, Market.Currency);

        internal Generation(DateOnly? day = null, int days = 1)
        {
            Day = day ?? new DateOnly(2027, 1, 5);
            To = Day.AddDays(days);
            Start = Clock.StartOfDay(Day).ToUniversalTime();
            Cutoff = Clock.StartOfDay(To).ToUniversalTime();
            Market = MarketFor("pjm");
            Contracts = [.. Enumerable.Range(0, days).Select(i => new MarketContract(new(Definition, Guid.NewGuid()),
                ContractKind.Forward, Day.AddDays(i), Day.AddDays(i + 1), Start.AddDays(i + 1), null))];
        }

        private IsoMarketContract MarketFor(string code) => new(reference, code, "Synthetic market", Key("ept"),
            Key("usd"), Key("mwh"), Key("mw"), Key("holidays"), 60, 5, null, IsoVirtualRtBasis.HourlyIntegratedRtLmp,
            IsoLmpStructure.EnergyCongestionLoss, 1, IsoFtrSettlementMeasure.CongestionComponent, true,
            IsoFtrBillingStyle.ProRataDaily, IsoCapacityMarketKind.Rpm, ExactDecimal.Parse("0.01"));

        internal void Fact(IsoGenerationFactKind kind, int index, string? value, DateTimeOffset? known = null)
        {
            int minutes = kind == Award ? 60 : 5;
            var start = Start.AddMinutes(index * minutes);
            if (!series.ContainsKey(kind)) series[kind] = Guid.NewGuid();
            Facts.Add(new(kind, start, start.AddMinutes(minutes), value is null ? null : ExactDecimal.Parse(value),
                series[kind], 1, known ?? Start.AddDays(-1)));
        }

        private void Lmp(IsoSeriesRole role, DateTimeOffset start, DateTimeOffset end, string price) =>
            Prices.Add(new(node, role, new(start, end, Price(price), Price(price), Price("1"), Price("-1"), null, 1),
                Guid.NewGuid(), role == IsoSeriesRole.DaHourlyLmp ? Start.AddDays(-1) : end));

        internal void RtPrice(int k, string price) =>
            Lmp(IsoSeriesRole.RtPhysicalIntervalLmp, Start.AddMinutes(5 * k), Start.AddMinutes(5 * k + 5), price);

        internal void AwardHour(int hour, string mw)
        {
            Fact(Award, hour, mw);
            Lmp(IsoSeriesRole.DaHourlyLmp, Start.AddHours(hour), Start.AddHours(hour + 1), "50");
        }

        internal void Availability(int hour, string mw)
        {
            for (var k = 0; k < 12; k++) Fact(Available, 12 * hour + k, mw);
        }

        internal void Readings(int hour, string mwh, DateTimeOffset? known = null)
        {
            for (var k = 0; k < 12; k++)
            {
                var value = mwh switch
                {
                    "500" => k < 8 ? "41.67" : "41.66",
                    "400" => k < 4 ? "33.34" : "33.33",
                    "480" => "40",
                    "0" => "0",
                    _ => throw new ArgumentException(mwh)
                };
                Fact(Meter, hour * 12 + k, value, known ?? Start.AddHours(hour).AddMinutes(5 * (k + 1)));
            }
        }

        internal void Hour(int hour, string award, string? meter, string price)
        {
            AwardHour(hour, award);
            if (meter is not null) Readings(hour, meter);
            for (var k = 0; k < 12; k++) RtPrice(12 * hour + k, price);
        }

        internal IsoGenerationInstrument Position(bool estimate = false, bool signed = false, bool mark = false,
            bool replay = false, int deadline = 60, int lag = 3, DateOnly? loadFrom = null, CalendarDefinition? calendar = null,
            ImmutableArray<MarketContract>? contracts = null, string market = "pjm", IsoPriceMeasure measure = IsoPriceMeasure.TotalLmp)
        {
            var payment = new PaymentRule(PaymentFrequency.Monthly, PaymentDateRule.DaysAfterPeriodEnd, lag, null,
                calendar is null ? PaymentDayBasis.CalendarDays : PaymentDayBasis.BusinessDays,
                null, DateRoll.Unadjusted, calendar is null ? null : new(calendar.Key, calendar.BusinessDays), PaymentRule.Implementation);
            var policy = calendar is null
                ? new SideCalendarPolicy(CalendarBinding.NotApplicable(), CalendarBinding.NotApplicable(),
                    CalendarBinding.NotApplicable(), SideCalendarPolicy.Implementation)
                : SideCalendarPolicy.UseOne(calendar, false, false, true);
            var terms = new IsoGenerationTerms(MarketFor(market), Clock, node, Key("unit_1"), Day, To, Key("unit"),
                "iso_energy_two_settlement_v1", measure, payment, policy);
            var from = loadFrom ?? Day;
            var boundary = Clock.StartOfDay(from).ToUniversalTime();
            var evidence = new IsoGenerationEvidence(terms, from, To, Cutoff,
                Facts.Where(x => x.Start >= boundary), Prices.Where(x => x.Components.Start >= boundary),
                mark ? Curve : null, contracts ?? (mark ? Contracts : []));
            var rt = new IsoDeviationTerms("da_award_flat_within_interval_v1", "native_interval_meter_v1",
                new(AssetVolumes.DeadlineVersion, deadline), signed ? "signed_net_output_v1" : "net_output_nonnegative_v1",
                "instruction_else_award_capped_by_available_v1", estimate ? "estimate_until_meter_deadline_v1" : "gap_until_actual_v1",
                mark ? "operating_day_contract_v1" : "none", mark ? Curve : null);
            return new(Guid.NewGuid(), new(Guid.NewGuid(), terms, evidence,
                replay ? IsoFtrActualRuleTerm.PjmDayAheadReplay : IsoFtrActualRuleTerm.IntervalEndDue),
                new(Guid.NewGuid(), terms, evidence, rt));
        }

        private MarketSnapshot Snapshot(DateTimeOffset at, DateTimeOffset knownAt, ImmutableArray<SelectedObservation> rows) =>
            new MarketSnapshot(Guid.NewGuid(), Definition, at, at, InputSelectionPolicy.ExactPinnedFinalObservationsNoAgeFiltering, rows)
                .WithKnowledge(Guid.NewGuid(), knownAt);

        internal SideValuationContext Context(DateTimeOffset at, ISideDiscounting? discounts = null, DateTimeOffset? knownAt = null) =>
            new(Snapshot(at, knownAt ?? Cutoff, []), discounts ?? Par);

        internal SideValuationContext Marked(DateTimeOffset at, string first, string? second = null, string multiplier = "1")
        {
            var quote = new QuoteSpecification(Key("quote"), QuoteKind.Outright, Market.Currency, Market.EnergyQuantity,
                ExactDecimal.Parse(multiplier), One, One, ExactDecimal.Parse("-10000"), ExactDecimal.Parse("10000"));
            var curve = new Curve(Curve, quote.Key, Key("unit_1"), Key("flat"),
                new(SettlementKind.Index, Key("index"), null), CurveRule.Direct, [..Contracts.Select(c => c.Key)],
                [], ObservationRole.TraderMark, Key("marks"), null);
            var inputs = Contracts.Select(c => new MarketSeries(new(Definition, Guid.NewGuid()), c.Key, quote.Key, null)).ToArray();
            var model = new CurveModel(Definition, reference,
                [new(Market.EnergyQuantity, Key("power"), Key("basis"), Key("mwh_unit"), Key("energy"))],
                [quote], Contracts, [curve], [], [], inputs);
            var snapshot = Snapshot(at, at, [..inputs.Select((s, i) => new SelectedObservation(new(s.Key, InputUse.Variable),
                new(new(Definition.CatalogId, Guid.NewGuid()), s.Key, Key("marks"), ObservationRole.TraderMark,
                    PublicationState.Final, at, ExactDecimal.Parse(i == 0 ? first : second!))))]);
            return new(model.Build(snapshot, [..Contracts.Select(c => new CurveRequest(Curve, c.Key))]), Par);
        }
    }
}
