using System.Collections.Immutable;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Calculation;
using OpenEtrm.MarketData.Power;
using OpenEtrm.MarketData.Power.Structured;
using OpenEtrm.MarketData.Risk;
using OpenEtrm.MarketData.Trading;
using static PpaAcceptanceFixture;

internal sealed partial class PowerAcceptanceChecks
{
    private void SwapsAndCurves()
    {
        var january = new PpaAcceptanceFixture(month: new(2027, 1, 1));
        var peak = new DeliveryHours(BlockMembership.Peak, new(7, 23, false), [new(2027, 1, 1)]);
        var physical = january.Physical(strike: "50", hours: peak);
        var known = At("2027-06-01T00:00:00Z");
        var market = january.Market(january.From.AddDays(-1), known, energy: "60", flatReplacement: true);
        var energy = (FlatIntervalCurve)market.Curves[january.C("synthetic_energy")].Curve;
        var curve = energy with
        {
            ActualRule = new("interval_end", 0, IntervalActualRule.PjmDayAheadReplay) { ReleaseClock = january.Clock }
        };

        // Replay the same captured history at each valuation. Only 4 January moves away from 60.
        var firstPeakDay = new DateOnly(2027, 1, 4);
        var actuals = january.Hours
            .Select(h => new IntervalActual(h.Start, h.End,
                new(D(h.OperatingDate == firstPeakDay ? "80" : "60"), january.EnergyPrice), known, Guid.NewGuid(), 1))
            .ToArray();

        MarketInputs ReplayAt(DateTimeOffset at)
        {
            var snapshot = market.Snapshot with { Id = Guid.NewGuid(), ValuationAt = at, MarketCutoff = at };
            var prepared = PreparedCurve.Prepare(curve, [(january.From, january.To)], [], actuals, at, known);
            return market with
            {
                Snapshot = snapshot,
                Build = market.Model.Build(snapshot, prepared.Dependencies(january.Month)),
                Curves = new Dictionary<CurveKey, PreparedCurve> { [curve.Key] = prepared }
            };
        }

        ValueMeasureSet AtValuation(DateTimeOffset at) =>
            ValuePpa(january, ReplayAt(at), physical, january.To, capacityMw: "50");

        var opening = AtValuation(At("2026-12-31T18:00:00Z"));
        Check("SW-21: physical path values January peak hours before release", () =>
        {
            var delivery = opening.Rows.Where(row => row.Kind == ComponentKind.Delivery).ToArray();
            Equal(320, delivery.Length, "delivery hours");
            var energyMwh = delivery.Select(row => row.Quantity).Aggregate((sum, next) => sum.Add(next));
            Equal(ExactQuantity.Parse("16000", january.Energy.Key), energyMwh, "January MWh");
            Equal("160000", opening.ValueExcludingOverdue.ToExactString(), "opening value");
        });

        Check("SW-22: physical path fixes 4 January once and realises it on delivery", () =>
        {
            // 13:30 Eastern on 3 January is the day-ahead release for 4 January.
            var release = At("2027-01-03T18:30:00Z");
            var before = AtValuation(release.AddSeconds(-1));
            Equal("160000", before.ValueExcludingOverdue.ToExactString(), "value just before release");
            var released = AtValuation(release);
            Equal("176000", released.ValueExcludingOverdue.ToExactString(), "released value");
            var change = PpaContractualChange.Calculate(opening, released);
            Equal("16000", change.Change.ToExactString(), "value change");
            Equal("16000", change.Fixing.ToExactString(), "fixing contribution");
            Equal("0", change.ForwardMarks.ToExactString(), "forward marks");
            Equal("0", change.CaptureCorrections.ToExactString(), "capture corrections");
            Equal(16, change.FixingIntervals, "newly fixed hours");
            Equal(304, change.RemainingForwardIntervals, "forward hours");

            var day = released.Rows.Where(row => row.Interval.OperatingDate == firstPeakDay).ToArray();
            var delivery = day.Where(row => row.Kind == ComponentKind.Delivery).ToArray();
            Equal(16, delivery.Count(row => row.PriceComponents.Single().State == RowPriceState.Actual),
                "4 January actual hours");
            var mwh = delivery.Select(row => row.Quantity).Aggregate((sum, next) => sum.Add(next));
            Equal(ExactQuantity.Parse("800", january.Energy.Key), mwh, "4 January MWh");
            ExactMoney Amount(ComponentKind kind) => day.Where(row => row.Kind == kind)
                .Select(row => row.Amount).Aggregate((sum, next) => sum.Add(next));
            Equal("64000", Amount(ComponentKind.Delivery).ToExactString(), "4 January delivery");
            Equal("-40000", Amount(ComponentKind.Payment).ToExactString(), "4 January strike");

            var delivered = AtValuation(At("2027-01-05T05:30:00Z"));
            Equal("24000", delivered.Classes[EconomicClass.Realised].ToExactString(), "realised value");
            Equal("152000", delivered.Classes[EconomicClass.Unrealised].ToExactString(), "unrealised value");
        });

        FinancialSwaps(january, peak, ReplayAt);
        WholeMonthQuotes(january, peak, market);
    }

    private void WholeMonthQuotes(PpaAcceptanceFixture f, DeliveryHours peak, MarketInputs market)
    {
        var at = market.Snapshot.ValuationAt;
        var key = f.C("synthetic_energy");
        IntervalBlockDefinition Block(CurveKey source, BlockMembership membership) =>
            new(source, membership, peak.Peak, [market.Model.ContractDefinition(market.Curves[source].Dependencies(f.Month).Single().Contract)]);
        var monthly = Block(key, BlockMembership.Peak);
        var offPeak = Block(f.C("synthetic_hub"), BlockMembership.OffPeak);
        var curve = new FlatIntervalCurve(key, f.EnergyPrice, new(f.Clock, 60, peak.Holidays), [monthly, offPeak], FlatIntervalCurve.WholeMonth)
        {
            ActualRule = new("interval_end", 0, IntervalActualRule.SupportedVersion)
        };
        var profile = new ContractProfileQuantity(f.Clock, 60, peak, f.Capacity, f.Energy).Rows(f.Month);
        var fixedHours = profile.Take(80).Select(r => new IntervalActual(r.Interval.Start, r.Interval.End,
            new(D("90"), f.EnergyPrice), at, Guid.NewGuid(), 1)).ToArray();
        PreparedCurve Prepare(FlatIntervalCurve definition, IntervalActual[] actuals) =>
            PreparedCurve.Prepare(definition, [(f.From, f.To)], [], actuals, at, at);
        ImmutableArray<IntervalPriceResolution> Prices(PreparedCurve prepared) =>
            new IntervalPriceResolver(market.Build, new Dictionary<CurveKey, PreparedCurve> { [key] = prepared }).Prices(key, f.Month);

        static void Reject(string code, Action operation)
        {
            try { operation(); }
            catch (MarketDataException e) when (e.Code == code) { return; }
            throw new InvalidOperationException($"Expected {code}.");
        }

        string Spread(ImmutableArray<IntervalPriceResolution> prices)
        {
            var byStart = prices.ToDictionary(p => p.Start);
            var strike = ExactUnitPrice.Parse("50", f.EnergyPrice);
            return profile.Select(r => r.PerUnit.Scale(D("50")).Times(byStart[r.Interval.Start].Price!.Subtract(strike)))
                .Aggregate((a, b) => a.Add(b)).ToExactString();
        }

        void JanuaryValue(ImmutableArray<IntervalPriceResolution> prices, IntervalPriceState firstWeek)
        {
            var byStart = prices.ToDictionary(p => p.Start);
            var selected = profile.Select(r => byStart[r.Interval.Start]).ToArray();
            Equal(320, selected.Length, "eligible peak hours");
            Equal(80, selected.Take(80).Count(p => p.State == firstWeek && p.Price!.ToExactString() == "90"), "first five days");
            Equal(240, selected.Skip(80).Count(p => p.State == IntervalPriceState.Projected && p.Price!.ToExactString() == "50"),
                "remaining fifteen days");
            var mean = selected.Select(p => p.Price!).Aggregate((a, b) => a.Add(b)).Divide(320);
            Equal("60", mean.ToExactString(), "reconstructed January peak");
            Equal("160000", Spread(prices), "50 MW January spread");
        }

        Check("SW-13: five fixed peak days preserve the whole-month price and leave off-peak unchanged", () =>
        {
            var prices = Prices(Prepare(curve, fixedHours));
            JanuaryValue(prices, IntervalPriceState.Actual);
            Equal(424, prices.Count(p => p.Price!.ToExactString() == "30"), "independent off-peak hours");
            Equal(80, prices.Count(p => p.Actual is not null && p.ForwardLineage.IsEmpty), "fixed hours without forward risk");
            Equal(240, prices.Count(p => p.State == IntervalPriceState.Projected && p.ConstructionSource?.Curve == key &&
                p.Anchor is null && p.ForwardLineage.Count == 1), "residuals cannot bind directly to the unadjusted market point");
        });

        Check("SW-13 SW-22: the same 4 January fixing has two explicit quote conventions", () =>
        {
            var firstDay = fixedHours.Take(16).Select(a => a with { Price = new(D("80"), f.EnergyPrice) }).ToArray();
            Equal("176000", Spread(Prices(Prepare(curve with { Policy = FlatIntervalCurve.ReplaceActuals }, firstDay))),
                "balance-of-month forecast at 60");
            var whole = Prices(Prepare(curve, firstDay));
            Equal("160000", Spread(whole), "whole-month forecast at 60");
            Equal("1120", whole.Single(p => p.Start == profile[^1].Interval.Start).Price!.Scale(D("19")).ToExactString(),
                "exact remaining price times 19");
        });

        Check("SW-13: sparse demand still calibrates the complete peak block using only eligible fixings", () =>
        {
            var last = profile[^1].Interval;
            var later = fixedHours[0] with { KnownAt = at.AddMinutes(1) };
            var window = ImmutableArray.Create((last.Start, last.End));
            var sparse = PreparedCurve.Prepare(curve, window, [], fixedHours, at, at);
            Equal(1, sparse.Dependencies(f.Month).Length, "no off-peak demand");
            Equal("50", Prices(sparse).Single().Price!.ToExactString(), "whole-month residual on one hour");
            var hindsight = PreparedCurve.Prepare(curve, window, [], [later], at, later.KnownAt);
            Equal("60", Prices(hindsight).Single().Price!.ToExactString(), "unreleased hour excluded");
            var one = PreparedCurve.Prepare(curve, window, [], [fixedHours[0]], at, at);
            Equal("19110", Prices(one).Single().Price!.Scale(D("319")).ToExactString(), "one fixed hour leaves 319");
            var fixedOnly = PreparedCurve.Prepare(curve, [(fixedHours[0].Start, fixedHours[^1].End)], [], fixedHours, at, at);
            Equal(false, fixedOnly.Dependencies(f.Month).Any(d => d.Curve == key), "fixed peak has no live peak input");
            Reject("interval_actual", () => PreparedCurve.Prepare(curve, window, [], [later], at, at));
            Reject("interval_actual_missing", () => PreparedCurve.Prepare(curve, window, [], [], fixedHours[0].End, fixedHours[0].End));
        });

        Check("SW-13: negative residuals remain exact and a fully fixed product needs no monthly mark", () =>
        {
            var all = profile.Select(r => new IntervalActual(r.Interval.Start, r.Interval.End,
                new(D("90"), f.EnergyPrice), at, Guid.NewGuid(), 1)).ToArray();
            var negative = Prices(Prepare(curve, all[..224]));
            Equal(96, negative.Count(p => p.Price!.ToExactString() == "-10"), "six days at negative ten");
            var fixedMonth = Prepare(curve, all);
            Equal(offPeak.Curve, fixedMonth.Dependencies(f.Month).Single().Curve, "only off-peak remains");
            Equal("640000", Spread(Prices(fixedMonth)), "actuals supersede the whole quote");
        });

        Check("SW-13: the repeated hour contributes to the monthly duration", () =>
        {
            var fall = new PpaAcceptanceFixture(month: new(2027, 11, 1));
            var observed = fall.Market(fall.From.AddDays(-1), energy: "60", flatReplacement: true);
            var native = (FlatIntervalCurve)observed.Curves[fall.C("synthetic_energy")].Curve;
            var instant = observed.Snapshot.ValuationAt;
            var sunday = fall.Hours.Where(h => h.OperatingDate.Day == 7).Select(h => new IntervalActual(h.Start, h.End,
                new(D("89"), fall.EnergyPrice), instant, Guid.NewGuid(), 1)).ToArray();
            var prepared = PreparedCurve.Prepare(native with { Policy = FlatIntervalCurve.WholeMonth },
                [(fall.From, fall.To)], [], sunday, instant, instant);
            var prices = new IntervalPriceResolver(observed.Build, new Dictionary<CurveKey, PreparedCurve> { [native.Key] = prepared })
                .Prices(native.Key, fall.Month);
            Equal(25, prices.Count(p => p.State == IntervalPriceState.Actual), "fixed Sunday hours");
            Equal(696, prices.Count(p => p.Price!.Scale(D("696")).ToExactString() == "41035"), "remaining 696 hours");
        });

        var daily = new IntervalBlockDefinition(f.C("synthetic_daily"), BlockMembership.DailyPeak, monthly.Peak,
            [.. Enumerable.Range(4, 5).Select(day => new MarketContract(new(f.Definitions, Guid.NewGuid()), ContractKind.Forward,
                new(2027, 1, day), new(2027, 1, day + 1), f.To, null))]);
        var nested = curve with { Blocks = [daily, monthly, offPeak] };
        Check("SW-11 SW-13: overlapping daily forwards constrain the month and reprice the residual", () =>
        {
            var quote = new QuoteSpecification(f.R("synthetic_quote"), QuoteKind.Outright, f.Currency, f.Energy.Key,
                D("1"), D("0.01"), D("0.01"), D("-10000"), D("10000"));
            var source = f.R("synthetic_source");
            var curves = nested.Blocks.Select(b => new Curve(b.Curve, quote.Key, f.R("synthetic_node"), f.R(b.Curve.Code),
                new(SettlementKind.Index, f.R("synthetic_index"), null), CurveRule.Direct, [.. b.Contracts.Select(c => c.Key)],
                [], ObservationRole.TraderMark, source, null));
            var contracts = nested.Blocks.SelectMany(b => b.Contracts).ToArray();
            var series = contracts.Select(c => new MarketSeries(new(f.Definitions, Guid.NewGuid()), c.Key, quote.Key, null)).ToArray();
            var model = new CurveModel(f.Definitions, f.Reference, [f.Energy], [quote], contracts, curves, [], [], series);
            var snapshot = market.Snapshot with
            {
                Id = Guid.NewGuid(),
                Selections = [.. series.Select(s => new SelectedObservation(new(s.Key, InputUse.Variable),
                    new(new(f.Definitions.CatalogId, Guid.NewGuid()), s.Key, source, ObservationRole.TraderMark,
                        PublicationState.Final, at, D(daily.Contracts.Any(c => c.Key == s.Contract) ? "90" : "60"))))]
            };
            var prepared = PreparedCurve.Prepare(nested, [(f.From, f.To)], [], [], at, snapshot.Knowledge!.KnownAt);
            var bump = new QuoteBump(new(series[0].Key, InputUse.Variable), quote.Key, f.EnergyPrice, D("1"), QuoteBump.Convention);
            var scenarios = model.BuildScenarios(snapshot, prepared.Dependencies(f.Month), [bump]);
            var inputs = new Dictionary<CurveKey, PreparedCurve> { [key] = prepared };
            var resolver = new IntervalPriceResolver(scenarios.Base, inputs);
            var prices = resolver.Prices(key, f.Month);
            JanuaryValue(prices, IntervalPriceState.Projected);
            var last = profile[^1].Interval.Start;
            Equal(6, prices.Single(p => p.Start == last).ForwardLineage.Count, "month and five daily inputs");
            var up = new IntervalPriceResolver(scenarios.Factors.Single().Up, inputs, resolver).Prices(key, f.Month);
            Equal("91", up.Single(p => p.Start == fixedHours[0].Start).Price!.ToExactString(), "bumped first day");
            Equal("749", up.Single(p => p.Start == last).Price!.Scale(D("15")).ToExactString(), "exact residual times 15");

            var physical = f.Physical(strike: "50", hours: peak);
            var valuation = market with { Model = model, Snapshot = snapshot, Build = scenarios.Base, Curves = inputs };
            Equal("160000", ValuePpa(f, valuation, physical, f.To, "50").ValueExcludingOverdue.ToExactString(),
                "connected Side retains the monthly constraint");
            var graph = new ScheduleGraphBuilder(scenarios.Base.Connected, new(4096, 8192, 1024, 32768));
            var column = new PpaPriceGraphCompiler(f.Prepare(valuation, [physical]), scenarios.Base, graph, resolver, resolver, default)
                .Compile(key, f.Month, false, null).Values;
            var residual = column.Cell(PpaPriceGraphCompiler.Find(column.Grid, last, last.AddHours(1)));
            var session = graph.Compile().Base();
            var shifted = session.WithMarketShifts([new(CurveShockCoordinate.MarketQuote,
                new ContractCurveTarget(daily.Curve, daily.Contracts[0].Key), f.EnergyPrice, D("1"), CurveShift.ParentAdditive)]);
            Equal("749", shifted.Price(residual).Scale(D("15")).ToExactString(), "daily shock recalibrates the connected column");
            Equal("50", session.Price(residual).ToExactString(), "base residual is unchanged");
            var monthlyShift = session.WithMarketShifts([new(CurveShockCoordinate.MarketQuote,
                new ParallelCurveTarget(key), f.EnergyPrice, D("1"), CurveShift.ParentAdditive)]);
            Equal("154", monthlyShift.Price(residual).Scale(D("3")).ToExactString(), "monthly shock redistributes across residual hours");

            var partial = Prepare(nested, [fixedHours[0] with { Price = new(D("210"), f.EnergyPrice) }]);
            var mixed = new IntervalPriceResolver(scenarios.Base, new Dictionary<CurveKey, PreparedCurve> { [key] = partial })
                .Prices(key, f.Month);
            Equal("49.5", mixed.Single(p => p.Start == last).Price!.ToExactString(), "one actual replaces one hour of daily price");
            Equal("160000", Spread(mixed), "partial fixing preserves January");
            var replaced = Prepare(nested, fixedHours[..16]);
            Equal(false, replaced.Dependencies(f.Month).Any(d => d.Contract == daily.Contracts[0].Key), "fully fixed daily input removed");
            var sparse = PreparedCurve.Prepare(nested, [(last, last.AddHours(1))], [], [], at, at);
            Equal(6, sparse.Dependencies(f.Month).Length, "one residual hour still needs all overlapping marks");
            var selected = new IntervalPriceResolver(scenarios.Base, new Dictionary<CurveKey, PreparedCurve> { [key] = sparse });
            Equal("50", selected.Prices(key, f.Month).Single().Price!.ToExactString(), "daily marks outside requested hour");
        });

        Check("SW-11: ambiguous overlaps and mixed monthly policies refuse", () =>
        {
            var stub = monthly with { Contracts = [monthly.Contracts[0] with { DeliveryFrom = new(2027, 1, 11) }] };
            Reject("interval_flat_policy", () => Prepare(curve with { Policy = curve.Policy + "+" + FlatIntervalCurve.ReplaceActuals }, []));
            Reject("interval_flat_policy", () => Prepare(curve with { Blocks = [daily, stub, offPeak] }, []));
            Reject("interval_flat_policy", () => Prepare(curve with { ActualRule = null }, []));
            var expired = daily with { Contracts = daily.Contracts.SetItem(0, daily.Contracts[0] with { Expiry = at }) };
            Reject("interval_flat_delivered", () => Prepare(curve with { Blocks = [expired, monthly, offPeak] }, []));
            Reject("interval_block_partition", () => Prepare(nested with { Policy = FlatIntervalCurve.ReplaceActuals }, []));
            Reject("interval_block_partition", () => Prepare(nested with { Blocks = [daily, daily, monthly, offPeak] }, []));
            Reject("interval_block_partition", () => Prepare(curve with { Blocks = [monthly, monthly, offPeak] }, []));
            var crossing = daily with { Membership = BlockMembership.All, Peak = null };
            Reject("interval_block_partition", () => Prepare(nested with { Blocks = [crossing, monthly, offPeak] }, []));
            var allDaily = daily with { Contracts = [.. profile.Select(p => p.Interval.OperatingDate).Distinct().Select(day =>
                new MarketContract(new(f.Definitions, Guid.NewGuid()), ContractKind.Forward, day, day.AddDays(1), f.To, null))] };
            Reject("interval_block_partition", () => Prepare(curve with { Blocks = [allDaily, monthly, offPeak] }, []));
        });
    }

    private void FinancialSwaps(PpaAcceptanceFixture january, DeliveryHours peak, Func<DateTimeOffset, MarketInputs> replay)
    {
        var terms = january.Terms(january.Profile with { Hours = peak });
        var pay = new FixedSide(Guid.NewGuid(), terms, new FlatPrice(new(D("50"), january.EnergyPrice)),
            SyntheticSideCalendars.Interval(terms, false));
        var receive = new FloatingSide(Guid.NewGuid(), terms,
            new(january.C("synthetic_energy"), D("1"), new(D("0"), january.EnergyPrice), null),
            SyntheticSideCalendars.Interval(terms, true));
        var contract = PowerSwap.Create(Guid.NewGuid(), new(pay, D("-1")), new(receive, D("1")), discounting: false);
        var swap = RetainedSideSchedules.Attach(contract, contract.Sides.ToDictionary(
            m => m.Side.Id, m => ScheduleDefinitionCompiler.Generate(m.Side)));
        Check("SW-21: interval swaps retain their payment schedules and reject dated or same-direction terms", () =>
        {
            Equal(contract.EconomicIdentity, swap.EconomicIdentity, "retained swap identity");
            Equal(swap.RetainedScheduleIdentity, PowerSwap.Plan(swap).RetainedScheduleIdentity, "retained payment schedules");
            void Reject(Func<FinancialSwapInstrument> create)
            {
                try { _ = create(); }
                catch (MarketDataException ex) when (ex.Code == "swap_instrument") { return; }
                throw new InvalidOperationException("Expected a refusal of incompatible swap terms.");
            }
            Reject(() => new FinancialSwapInstrument(Guid.NewGuid(), contract.Sides, FinancialSwapInstrument.Implementation, false));
            Reject(() => PowerSwap.Create(Guid.NewGuid(), new(pay, D("1")), new(receive, D("1")), false));
        });
        var virtualPpa = new PpaInstrument(Guid.NewGuid(), january.Definitions, january.Reference,
            [new(new(PpaRole.IndexedPayment), receive, D("1")), new(new(PpaRole.StrikePayment), pay, D("-1"))],
            false, PpaInstrument.Implementation);
        Trade Book(Instrument instrument) => new(Guid.NewGuid(), Guid.NewGuid(),
            [new(Guid.NewGuid(), instrument, new(D("50"), january.Capacity.Key), coverage: new(january.From, january.To))]);
        var swapTrade = Book(swap);
        var ppaTrade = Book(virtualPpa);
        ExactBookRiskRun Value(DateTimeOffset at)
        {
            var market = replay(at);
            var inputs = january.Prepare(market, [PowerSwap.Plan(swap), virtualPpa]);
            return PowerRisk(market, inputs, [swapTrade, ppaTrade]);
        }

        BookValueMeasures SwapBook(ExactBookRiskRun run) => run.BaseMeasures.Single(b => b.BookId == swapTrade.BookId);
        ValueMeasureSet Swap(ExactBookRiskRun run) => SwapBook(run).Measures;
        var opening = Value(At("2026-12-31T18:00:00Z"));
        Check("SW-21: financial swap values 320 January peak hours before release", () =>
        {
            Equal("interval_power_swap_v1", swap.EconomicIdentity.Version, "swap contract");
            var rows = Swap(opening).Rows;
            Equal(640, rows.Length, "two payments per interval");
            Equal(true, rows.All(r => r.Kind == ComponentKind.Payment), "cash only");
            var quantity = rows.Where(r => r.SideId == receive.Id).Select(r => r.Quantity).Aggregate((a, b) => a.Add(b));
            Equal(ExactQuantity.Parse("16000", january.Energy.Key), quantity, "January MWh");
            Equal("160000", Swap(opening).ValueExcludingOverdue.ToExactString(), "opening value");
        });

        var release = At("2027-01-03T18:30:00Z");
        var published = Value(release);
        var delivered = Value(At("2027-01-05T05:30:00Z"));
        Check("SW-22: financial swap fixes the index once and realises the spread on delivery", () =>
        {
            Equal("160000", Swap(Value(release.AddSeconds(-1))).ValueExcludingOverdue.ToExactString(), "before release");
            var released = Swap(published);
            Equal("176000", released.ValueExcludingOverdue.ToExactString(), "released value");
            Equal("0", released.RealisedCash.ToExactString(), "no delivery at release");
            var after = Swap(delivered);
            Equal("24000", after.RealisedCash.ToExactString(), "realised net cash");
            Equal("152000", after.Classes[EconomicClass.Unrealised].ToExactString(), "unrealised spread");
            Equal("24000", after.Lifecycles[PaymentLifecycle.DeliveredUnsettled].ToExactString(), "outstanding");
            Equal("176000", after.ValueExcludingOverdue.ToExactString(), "no double counting");
            var first = new PowerSwapProjection(swapTrade, SwapBook(opening));
            var last = new PowerSwapProjection(swapTrade, SwapBook(published));
            Equal(320, first.Forward.Intervals, "opening projected hours");
            Equal(16, last.Fixed.Intervals, "known hours");
            Equal("800", last.Fixed.Energy.ToExactString(), "fixed MWh");
            Equal("-40000", last.Fixed.Strike.ToExactString(), "strike cash");
            Equal("64000", last.Fixed.Indexed.ToExactString(), "index cash");
            Equal("24000", last.Fixed.Net.ToExactString(), "fixed spread");
            Equal(304, last.Forward.Intervals, "unfixed hours");
            Equal("15200", last.Forward.Energy.ToExactString(), "remaining MWh");
            Equal("152000", last.Forward.Net.ToExactString(), "remaining spread");
            Equal("8000", first.Forward.Net.Subtract(last.Forward.Net).ToExactString(),
                "4 January's 800 MWh at the original 10 spread leave the forward book exactly once");
            Equal(0, released.Rows.Count(r => r.SideId == receive.Id &&
                r.Interval.OperatingDate == new DateOnly(2027, 1, 4) &&
                r.PriceComponents.Single().State == RowPriceState.Projected), "4 January outstanding forwards");
            var change = first.ChangeTo(last);
            Equal("16000", change.Change.ToExactString(), "change");
            Equal("16000", change.Fixing.ToExactString(), "fixing contribution");
            Equal("0", change.ForwardMarks.ToExactString(), "forward marks");
            Equal("0", change.CaptureCorrections.ToExactString(), "corrections");
            Equal(16, change.FixingIntervals, "newly fixed hours");
            Equal(304, change.RemainingForwardIntervals, "forward hours");
            var next = last.ChangeTo(new PowerSwapProjection(swapTrade, SwapBook(delivered)));
            Equal(16, next.FixingIntervals, "only the second auction is new");
            Equal("0", next.Change.ToExactString(), "delivery transfers value without creating P&L");
            var oneHour = Swap(Value(At("2027-01-04T13:00:00Z")));
            Equal("1500", oneHour.RealisedCash.ToExactString(), "first delivered hour");
            Equal("174500", oneHour.Classes[EconomicClass.Unrealised].ToExactString(), "rest of January");
        });

        var completed = Value(january.To);
        Check("RSK-10: financial swap sheds forward risk and retains outstanding settlement", () =>
        {
            void Exposure(ExactBookRiskRun run, string up, string down)
            {
                var risk = run.Factors.Single().Totals.Single(b => b.BookId == swapTrade.BookId).Values;
                Equal(up, risk.UpPnl.ToExactString(), "forward +1");
                Equal(down, risk.DownPnl.ToExactString(), "forward -1");
            }
            Exposure(opening, "16000", "-16000");
            Exposure(published, "15200", "-15200");
            // The 5 January auction has also published by the time 4 January has been delivered.
            Exposure(delivered, "14400", "-14400");
            Equal(0, completed.Contracts.Single(c => c.Id == swap.Id).Dependencies.Length, "live dependencies");
            Equal(0, new PowerSwapProjection(swapTrade, SwapBook(completed)).Forward.Intervals, "forward hours");
            Equal("176000", Swap(completed).Lifecycles[PaymentLifecycle.DeliveredUnsettled].ToExactString(),
                "fully delivered and unpaid");
            var unpaid = Swap(Value(At("2027-02-11T00:00:00Z")));
            Equal("0", unpaid.ValueExcludingOverdue.ToExactString(), "no future PV after the payment day");
            Equal("176000", unpaid.OverdueKnownBalance.ToExactString(), "unpaid settlement stays outstanding");
        });

        var catalog = january.Definitions.CatalogId;
        var netTerms = new SwapNetTerms(new(catalog, Guid.NewGuid(), 1), new(catalog, Guid.NewGuid(), 1),
            new(january.Currency, 2, CashTieRule.ToEven, SwapSettlementRounding.Implementation),
            "swap_due_nominal_v1", "swap_completed_period_trading_pnl_v1", "swap_explicit_correction_due_v1");
        ImmutableArray<SwapNetCandidate> Gross(ExactBookRiskRun run) =>
            new PowerSwapProjection(swapTrade, SwapBook(run)).MonthlyPayments(
                january.Month, Guid.NewGuid(), Guid.NewGuid(), netTerms);

        Check("E2E-01: an open or undelivered swap month cannot settle", () =>
        {
            var lastAuction = Value(At("2027-01-28T18:30:00Z"));
            Equal(0, new PowerSwapProjection(swapTrade, SwapBook(lastAuction)).Forward.Intervals, "all hours fixed");
            foreach (var run in new[] { delivered, lastAuction })
            {
                try { Gross(run); }
                catch (MarketDataException ex) when (ex.Code == "settlement_not_final") { continue; }
                throw new InvalidOperationException("Expected a refusal of an unfinished payment.");
            }
        });

        Check("E2E-01: booked swap and virtual PPA agree through monthly net payment calculation", () =>
        {
            ValueMeasureSet Ppa(ExactBookRiskRun run) => run.BaseMeasures.Single(b => b.BookId == ppaTrade.BookId).Measures;
            foreach (var run in new[] { opening, published, delivered, completed })
            {
                var actual = Swap(run);
                var expected = Ppa(run);
                Equal(expected.ValueExcludingOverdue, actual.ValueExcludingOverdue, "value");
                Equal(expected.RealisedCash, actual.RealisedCash, "realised cash");
                var payments = expected.Rows.ToDictionary(r => (r.Slot, r.Interval));
                Equal(payments.Count, actual.Rows.Length, "interval payments");
                foreach (var row in actual.Rows)
                {
                    var other = payments[(row.Slot, row.Interval)];
                    Equal((other.Quantity, other.Amount, other.ValueAt, other.Class, other.PriceComponents.Single().State),
                        (row.Quantity, row.Amount, row.ValueAt, row.Class, row.PriceComponents.Single().State), "payment");
                }
                foreach (var factor in run.Factors)
                {
                    var exposure = factor.Totals.Single(t => t.BookId == swapTrade.BookId).Values;
                    var benchmark = factor.Totals.Single(t => t.BookId == ppaTrade.BookId).Values;
                    Equal((benchmark.UpPnl, benchmark.DownPnl), (exposure.UpPnl, exposure.DownPnl), "remaining risk");
                }
            }
            var gross = Gross(completed);
            Equal(2, gross.Length, "monthly gross payments");
            Equal(true, gross.All(c => c.TradeId == swapTrade.Id && c.Contribution.DueAt == At("2027-02-10T00:00:00Z")),
                "swap owner and due date");
            var swapPayment = NetPayment(gross, Swap(completed));
            var ppaPayment = NetPayment(PpaPayments(ppaTrade, Ppa(completed), netTerms), Ppa(completed));
            Equal("-800000", swapPayment.GrossPaid.ToExactString(), "January strike");
            Equal("976000", swapPayment.GrossReceived.ToExactString(), "January index");
            Equal("176000", swapPayment.Cash.ToExactString(), "monthly payment");
            Equal(ppaPayment.Cash, swapPayment.Cash, "net payment parity");
            Equal(true, swapPayment.Remaining.Concat(ppaPayment.Remaining).All(p => p.Outstanding.Numerator == "0"),
                "all four gross balances clear");
        });

        Check("SW-22: a dated settlement cannot replace interval fixings", () =>
        {
            var binding = swapTrade.Instruments.Single();
            var zero = ExactMoney.Parse("0", january.Currency);
            var dated = new SwapSettlementInputs(swapTrade.Id, binding.Id, binding.Quantity, [], zero, zero,
                [new(0, january.Month, january.Month.AddMonths(1), january.To, "retained_contract_clock_v1")],
                "swap_due_nominal_v1", "swap_completed_period_trading_pnl_v1");
            try { dated.RequiredPrices(swap); }
            catch (MarketDataException ex) when (ex.Code == "settlement_capability") { return; }
            throw new InvalidOperationException("Expected a refusal of dated settlement.");
        });

        Check("SW-22: a shaped swap multiplies each fixing by its own MWh", () =>
        {
            var profile = january.Profile with
            {
                HourlyFactors = Enumerable.Repeat(D("1"), 24).ToImmutableArray().SetItem(0, D("2"))
            };
            var shaped = january.Terms(profile);
            var strike = new FixedSide(Guid.NewGuid(), shaped, pay.Price, SyntheticSideCalendars.Interval(shaped, false));
            var index = new FloatingSide(Guid.NewGuid(), shaped, receive.Price, SyntheticSideCalendars.Interval(shaped, true));
            var instrument = PowerSwap.Create(Guid.NewGuid(), new(strike, D("-1")), new(index, D("1")), discounting: false);
            var end = january.From.AddHours(2);
            var trade = new Trade(Guid.NewGuid(), Guid.NewGuid(),
                [new(Guid.NewGuid(), instrument, new(D("50"), january.Capacity.Key), coverage: new(january.From, end))]);
            var market = january.Market(end, actuals: h => h.Start >= end ? null : h.Start == january.From ? "-10" : "90",
                flatReplacement: true);
            var inputs = january.Prepare(market, [PowerSwap.Plan(instrument)]);
            var run = PowerRisk(market, inputs, [trade]);
            // 100 MWh at -10 and 50 MWh at 90, against 150 MWh at 50.
            Equal("-4000", run.BaseMeasures.Single().Measures.RealisedCash.ToExactString(), "signed interval spread");
        });

        Check("SW-22: a swap projection cannot borrow the virtual PPA's payment rows", () =>
        {
            var other = published.BaseMeasures.Single(b => b.BookId == ppaTrade.BookId);
            var own = SwapBook(published);
            var wrongTrade = own with { Bindings = [own.Bindings.Single() with { TradeId = ppaTrade.Id }] };
            foreach (var invalid in new[] { other, wrongTrade })
            {
                try { _ = new PowerSwapProjection(swapTrade, invalid); }
                catch (MarketDataException ex) when (ex.Code == "swap_pnl_scope") { continue; }
                throw new InvalidOperationException("Expected a refusal of another trade's payments.");
            }
        });
    }

    private static ExactBookRiskRun PowerRisk(MarketInputs market, IntervalValuationInputs inputs, ImmutableArray<Trade> trades)
    {
        var portfolio = ValuationPortfolio.FromTrades(trades,
            new(ValuationMeasure.PresentValue, ImmutableDictionary<Guid, FuturesMarketBinding>.Empty,
                new ExplicitDiscounting(D("1"), DiscountFactorSource.Undiscounted)) { Interval = inputs });
        var prepared = RiskEngine.Prepare(market.Build, [portfolio]);
        return RiskEngine.CalculateExact(prepared, prepared.Factors.IsEmpty ? [] : [market.Bumps["synthetic_energy"]],
            RiskEngine.ExactNumericalPolicy).Groups.Single();
    }

    private static ImmutableArray<SwapNetCandidate> PpaPayments(Trade trade, ValueMeasureSet value, SwapNetTerms terms)
    {
        var sides = ((SidedInstrument)trade.Instruments.Single().Instrument).Sides;
        Equal(2, value.Periods.Length, "one monthly amount per side");
        return sides.Select((side, ordinal) =>
        {
            var gross = value.Periods.Single(p => p.Key.SideId == side.Side.Id);
            Equal(PaymentLifecycle.DeliveredUnsettled, gross.Key.Lifecycle, "eligible gross payment");
            Equal(At("2027-02-10T00:00:00Z"), gross.Key.ValueAt, "payment date");
            return new SwapNetCandidate(trade.Id, new(Guid.NewGuid(), ordinal, gross.Key.Month, gross.Key.Month.AddMonths(1),
                1, gross.Key.ValueAt, gross.Amount, ExactMoney.Parse("0", value.Currency)), terms);
        }).ToImmutableArray();
    }

    private static SwapNetPlan NetPayment(ImmutableArray<SwapNetCandidate> candidates, ValueMeasureSet value) =>
        SwapNetSettlement.Calculate(candidates,
            [.. candidates.Select(c => new SwapNetAllocation(c.Contribution.Id, c.Contribution.Amount))],
            value.RealisedCash, SwapNetSettlement.Policy);
}
