using System.Collections.Immutable;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Calculation;
using OpenEtrm.MarketData.Options;
using OpenEtrm.MarketData.Power;
using OpenEtrm.MarketData.Power.Structured;
using OpenEtrm.MarketData.Risk;
using OpenEtrm.MarketData.Trading;
using OpenEtrm.Shared.Temporal;

internal sealed partial class PowerAcceptanceChecks
{
    private void HeatRateCalls()
    {
        static LatticeDecimal Price(string value) => LatticeDecimal.Parse(value);
        static HeatRateCallMarks ZeroVolatility(HeatRateCallChecks.Strip strip) => new([new(strip.Bucket,
            new(strip.PowerVolatility.Id, "0", VolatilityInput.Annualized),
            new(strip.FuelVolatility.Id, "0", VolatilityInput.Annualized), "0")], HeatRateCallMarks.HeldLogReturn);
        void Payoff(string name, string power, string perMwh, string total)
        {
            Check($"{name} (zero-volatility valuation only)", () =>
            {
                // One year, no discounting, zero volatility on both legs. Converted gas costs 7 x 4.
                var unit = KirkSpreadCall.UnitPrice(new(Price(power), Price("28"), Price("3"),
                    Price("0"), Price("0"), Price("0"), Price("1"), Price("1")));
                Equal(Price(perMwh), unit, "payoff per MWh");
                Equal(Price(total), unit * Price("8000"), "payoff for 8,000 MWh");
            });
        }

        Payoff("HR-01: heat-rate call at power 50", "50", "19", "152000");
        Payoff("HR-02: heat-rate call at the conversion cost of 31", "31", "0", "0");
        Payoff("HR-03: heat-rate call below conversion cost at 20", "20", "0", "0");
        Check("HR-04: a negative power price pays zero for 8,000 MWh (engine)", () =>
        {
            var strip = new HeatRateCallChecks.Strip(discounted: false);
            var terms = strip.Terms with { Exercises = [strip.Exercise(2)], Strike = new(ExactDecimal.Parse("3"), strip.Terms.PowerQuote) };
            var option = strip.Instrument(terms, ZeroVolatility(strip));
            var down = strip.Run(option, "500", strip.PowerBump with { Size = ExactDecimal.Parse("60") })
                .Groups.Single().Factors.Single().Positions.Single().Values.Down;
            Equal("0", down.ToExactString(), "strip at -10 power");
        });
        Payoff("HR-05: heat-rate call at power 100", "100", "69", "552000");

        Check("HR-18: exact and binary64 strip valuation refuse live power shocks from 50 to zero or -10 (engine)", () =>
        {
            var strip = new HeatRateCallChecks.Strip(discounted: false);
            var option = strip.Instrument();
            var market = strip.Model.Build(strip.Snapshot, option.Dependencies);
            var prepared = RiskEngine.PrepareConnected(market.Connected, market.PricingBindings, [strip.Portfolio(option)], market);
            foreach (var size in new[] { "50", "60" })
            {
                var bump = new ConnectedRiskBump(CurveShockCoordinate.MarketQuote,
                    new ContractCurveTarget(strip.Power.Curve, strip.Power.Contract), PriceUnit.FromQuote(strip.Terms.PowerQuote),
                    ExactDecimal.Parse(size), ConnectedRiskBump.Convention);
                RefuseFuel("spread_option_inputs", () => RiskEngine.CalculateExact(prepared, [bump], RiskEngine.ExactNumericalPolicy));
                RefuseFuel("spread_option_inputs", () => RiskEngine.CalculateBinary64(prepared, [bump], DeterministicBinary64.PolicyId));
            }
        });
        Check("HR-18: either volatile leg requires a positive power forward before expiry (engine)", () =>
        {
            foreach (var (price, power) in new[] { ("-10", -10d), ("0", 0d) })
            {
                var inputs = new SpreadCallInputs(Price(price), Price("28"), Price("3"), Price("0.4"), Price("0.1"),
                    Price("0"), Price("1"), Price("1"));
                RefuseFuel("spread_option_inputs", () => KirkSpreadCall.PowerUnitPrice(inputs));
                RefuseFuel("spread_option_inputs", () => KirkSpreadCall.PowerUnitPrice(inputs with { ShortVolatility = Price("0") }));
                RefuseFuel("spread_option_inputs", () => KirkSpreadCall.PowerUnitPrice(inputs with { LongVolatility = Price("0") }));
                RefuseFuel("spread_option_inputs", () => DeterministicBinary64.KirkSpreadCallPrice(power, 28, 3, 0.4, 0.1, 0, 1, 1,
                    allowNonPositiveLong: true));
                RefuseFuel("spread_option_inputs", () => DeterministicBinary64.KirkSpreadCallPrice(power, 28, 3, 0.4, 0, 0, 1, 1,
                    allowNonPositiveLong: true));
                RefuseFuel("spread_option_inputs", () => DeterministicBinary64.KirkSpreadCallPrice(power, 28, 3, 0, 0.1, 0, 1, 1,
                    allowNonPositiveLong: true));
            }
        });
        Check("HR-18: non-positive power pays zero at expiry or with both volatilities zero (engine)", () =>
        {
            foreach (var (price, power) in new[] { ("-10", -10d), ("0", 0d) })
            {
                var inputs = new SpreadCallInputs(Price(price), Price("28"), Price("3"), Price("0"), Price("0"),
                    Price("0"), Price("1"), Price("1"));
                Equal(Price("0"), KirkSpreadCall.PowerUnitPrice(inputs) * Price("8000"), "zero-volatility payoff");
                Equal(0d, DeterministicBinary64.KirkSpreadCallPrice(power, 28, 3, 0, 0, 0, 1, 1,
                    allowNonPositiveLong: true), "binary64 zero-volatility payoff");
                var expired = inputs with { Years = Price("0"), LongVolatility = Price("0.4"), ShortVolatility = Price("0.1") };
                Equal(Price("0"), KirkSpreadCall.PowerUnitPrice(expired), "expiry payoff");
                Equal(0d, DeterministicBinary64.KirkSpreadCallPrice(power, 28, 3, 0.4, 0.1, 0, 0, 1,
                    allowNonPositiveLong: true), "binary64 expiry payoff");
                RefuseFuel("spread_option_inputs", () => KirkSpreadCall.UnitPrice(inputs));
                RefuseFuel("spread_option_inputs", () => DeterministicBinary64.KirkSpreadCallPrice(power, 28, 3, 0, 0, 0, 1, 1));
                RefuseFuel("spread_option_inputs", () => KirkSpreadCall.PowerUnitPrice(inputs with { Short = Price("0") }));
                RefuseFuel("spread_option_inputs", () => KirkSpreadCall.PowerUnitPrice(inputs with { LongVolatility = Price("-1") }));
            }
        });
        Check("HR-18: only the power payoff admits expiry and still discounts positive intrinsic value (engine)", () =>
        {
            var expired = new SpreadCallInputs(Price("50"), Price("28"), Price("3"), Price("0.4"), Price("0.1"),
                Price("0"), Price("0"), Price("0.5"));
            Equal(Price("9.5"), KirkSpreadCall.PowerUnitPrice(expired), "discounted expiry payoff");
            Equal(9.5d, DeterministicBinary64.KirkSpreadCallPrice(50, 28, 3, 0.4, 0.1, 0, 0, 0.5,
                allowNonPositiveLong: true), "binary64 discounted expiry payoff");
            RefuseFuel("spread_option_inputs", () => KirkSpreadCall.UnitPrice(expired));
            RefuseFuel("spread_option_inputs", () => DeterministicBinary64.KirkSpreadCallPrice(50, 28, 3, 0.4, 0.1, 0, 0, 0.5));
            RefuseFuel("spread_option_inputs", () => KirkSpreadCall.PowerUnitPrice(expired with { Years = Price("-1") }));
            RefuseFuel("spread_option_inputs", () => DeterministicBinary64.KirkSpreadCallPrice(50, 28, 3, 0.4, 0.1, 0, -1, 0.5,
                allowNonPositiveLong: true));
        });

        Check("HR-01: exact and binary64 valuation scale both quotes and the strike (engine)", () =>
        {
            var strip = new HeatRateCallChecks.Strip(discounted: false);
            var f = strip.F;
            var power = strip.Terms.PowerQuote with { Multiplier = ExactDecimal.Parse("0.5") };
            var fuel = strip.Terms.FuelQuote with { Multiplier = ExactDecimal.Parse("2") };
            var model = f.Model([
                f.Direct(strip.Power.Curve.Code, strip.Power.Contract, power.Key, SettlementKind.Index),
                f.Direct(strip.Fuel.Curve.Code, strip.Fuel.Contract, fuel.Key, SettlementKind.Index)
            ], f.Quotes.Replace(strip.Terms.PowerQuote, power).Replace(strip.Terms.FuelQuote, fuel));
            var snapshot = strip.Snapshot with { Selections = [
                f.Select(5, QuoteKind.Outright, power.Key.Code, "100"),
                f.Select(8, QuoteKind.Outright, fuel.Key.Code, "2")] };
            var terms = strip.Terms with { PowerQuote = power, FuelQuote = fuel,
                Strike = new(ExactDecimal.Parse("6"), power), Exercises = [strip.Exercise(2)] };
            var option = strip.Instrument(terms, ZeroVolatility(strip));
            var market = model.Build(snapshot, option.Dependencies);
            var prepared = RiskEngine.PrepareConnected(market.Connected, market.PricingBindings, [strip.Portfolio(option, "500")], market);
            var exact = RiskEngine.CalculateExact(prepared, [], RiskEngine.ExactNumericalPolicy);
            var binary = RiskEngine.CalculateBinary64(prepared, [], DeterministicBinary64.PolicyId);
            // With zero volatility, 8,000 MWh earn (100 - 6) × 0.5 - 7 × (2 × 2) per MWh.
            Equal("152000", exact.Groups.Single().BaseValues.Single().Value.ToExactString(), "exact PV");
            Equal(152000d, binary.Groups.Single().BaseValues.Single().Value, "binary64 PV");
        });

        Check("HR-14: the exercise contract selects the gas reference independently of the power day (engine)", () =>
        {
            var f = thermal.Fixture;
            var day = new DateOnly(2041, 1, 4);
            var calendar = new PaymentCalendar(f.R("business_days"),
                DateSet.Create(day.AddDays(-1), day.AddDays(1), [day.AddDays(-1), day]));
            var rule = new HeatRateCallExerciseRule(1, new(11, 0), calendar, HeatRateCallExerciseRule.BusinessDayLead)
            {
                FuelGasDay = new(CentralClock())
            };
            var payment = new PaymentRule(PaymentFrequency.Monthly, PaymentDateRule.DaysAfterPeriodEnd, 1, null,
                PaymentDayBasis.CalendarDays, null, DateRoll.Unadjusted, null, PaymentRule.Implementation);
            var power = new HeatRateCallCurve(thermal.PowerCurve, [DayContract(10, day)]);
            var gas = new HeatRateCallCurve(thermal.FuelCurve, [DayContract(2, day), DayContract(1, day.AddDays(-1))]);
            HeatRateCallExercise Exercise(int start, int end, int? lag = null, HeatRateCallCurve? fuel = null) => HeatRateCallSchedule.Expand(
                new(day, day.AddDays(1), EasternClock(), 60, new(BlockMembership.Peak, new(start, end, false), []),
                    thermal.PowerSpec, thermal.EnergySpec),
                rule with { GasIndexLagDays = lag }, payment, power, fuel ?? gas).Single();

            var early = Exercise(7, 10);
            var late = Exercise(10, 23);
            Equal(f.K(1), early.Fuel.Contract, "before the gas boundary");
            Equal(f.K(2), late.Fuel.Contract, "at the gas boundary");
            Equal(f.K(2), Exercise(7, 10, 0).Fuel.Contract, "explicit same-day index");
            var lagged = Exercise(7, 23, 1);
            Equal(new CurveRequest(thermal.FuelCurve, f.K(1)), lagged.Fuel, "prior calendar day's gas");
            Equal(new CurveRequest(thermal.PowerCurve, f.K(10)), lagged.Power, "delivery day's power");
            Equal(ExactDecimal.Parse("16"), lagged.EnergyPerUnit, "daily MWh per MW");
            Equal(early.ExerciseAt, lagged.ExerciseAt, "unchanged exercise cutoff");
            var package = DayContract(3, day.AddDays(-1)) with { DeliveryTo = day.AddDays(1) };
            Equal(package.Key, Exercise(7, 23, fuel: gas with { Contracts = [package] }).Fuel.Contract,
                "one dated contract covering both gas days");
            RefuseFuel("heat_rate_call_schedule", () => Exercise(7, 23));
            RefuseFuel("heat_rate_call_schedule", () => Exercise(7, 23, 2));
            RefuseFuel("heat_rate_call_schedule", () => Exercise(7, 23, -1));
            var wrongRevision = package with { Key = new(new(f.Revision.CatalogId, Guid.NewGuid()), package.Key.Id) };
            RefuseFuel("heat_rate_call_schedule", () => Exercise(7, 23, 1, gas with { Contracts = [wrongRevision] }));
        });
        HeatRateSettlement();
    }

    private void HeatRateSettlement()
    {
        var f = thermal.Fixture;
        var date = new DateOnly(2041, 1, 4);
        var prior = date.AddDays(-1);
        var calendar = new PaymentCalendar(f.R("business_days"), DateSet.Create(prior, date.AddDays(2), [prior, date]));
        var rule = new HeatRateCallExerciseRule(1, new(11, 0), calendar, HeatRateCallExerciseRule.BusinessDayLead)
            { FuelGasDay = new(CentralClock()), GasIndexLagDays = 1 };
        var payment = new PaymentRule(PaymentFrequency.Monthly, PaymentDateRule.DaysAfterPeriodEnd, 1, null,
            PaymentDayBasis.CalendarDays, null, DateRoll.Unadjusted, null, PaymentRule.Implementation);
        var power = new HeatRateCallCurve(thermal.PowerCurve, [DayContract(10, date), DayContract(11, date.AddDays(1))]);
        var fuel = new HeatRateCallCurve(thermal.FuelCurve, [DayContract(1, prior), DayContract(2, date)]);
        static ExactDecimal N(string value) => ExactDecimal.Parse(value);
        Money Cash(string value) => new(N(value), thermal.Currency);
        ImmutableArray<HeatRateCallDay> Days(int end = 23, int count = 1, int minutes = 60) =>
            HeatRateCallSchedule.ExpandDays(new(date, date.AddDays(count), EasternClock(), minutes,
                new(BlockMembership.Peak, new(7, end, true), []), thermal.PowerSpec, thermal.EnergySpec), rule, payment, power, fuel);
        var days = Days();
        var first = days[0].Exercise;
        var cutoff = Fixture.Utc("2041-01-03T16:00:00Z");
        var source = f.R("settlement_source");
        var charges = new HeatRateCallCashTerms(Cash("10000"), cutoff.AddDays(-1), Cash("2"),
            new(thermal.Currency, N("0.01"), CashTieRule.ToEven, CashRoundingStage.Cashflow));
        HeatRateCallSettlement Open(ImmutableArray<HeatRateCallDay> plan, bool hourly = false,
            bool intervalPrices = false, string mw = "500")
        {
            var instrument = new HeatRateCallInstrument(Guid.NewGuid(), new(thermal.PowerSpec.Key,
                thermal.PowerQuote, thermal.FuelQuote, new(N("7"), thermal.FuelSpec.Key, thermal.EnergySpec.Key,
                    QuantityFactor.Implementation), new(N("3"), thermal.PowerQuote),
                hourly ? HeatRateCallTerms.HourlyAutomaticCash : HeatRateCallTerms.DailyAutomaticCash,
                KirkSpreadCall.Implementation, HeatRateCallTerms.ActualOver365, [.. plan.Select(d => d.Exercise)]), null);
            var binding = new TradeInstrument(Guid.NewGuid(), instrument, thermal.Mw(mw));
            return HeatRateCallSettlement.Open(new(Guid.NewGuid(), Guid.NewGuid(), [binding]), binding.Id,
                plan, source, source, intervalPrices, charges);
        }
        HeatRateCallFixing Price(CurveRequest request, DateOnly day, QuoteSpecification quote, string value,
            DeliveryInterval? interval = null) => new(Guid.NewGuid(), null, request, day, interval, source,
                new(N(value), quote), PublicationState.Final, cutoff.AddMinutes(-5), cutoff.AddMinutes(-1));
        var gas = Price(first.Fuel, prior, thermal.FuelQuote, "4");
        var high = Price(first.Power, date, thermal.PowerQuote, "50");
        HeatRateCallRecord Record(params HeatRateCallFixing[] prices) =>
            new(Guid.NewGuid(), date, cutoff, cutoff, [.. prices], gas);

        Check("HR-11: a determined day leaves only the remaining strip at risk (engine)", () =>
        {
            var strip = Open(Days(count: 2));
            Equal(cutoff, first.ExerciseAt, "11:00 Eastern cutoff");
            RefuseFuel("heat_rate_call_cutoff", () => strip.Record(Record(high) with { AsOf = cutoff.AddMicroseconds(-1) }));
            RefuseFuel("heat_rate_call_cutoff", () => strip.Record(Record(high) with { KnownAt = cutoff.AddMicroseconds(-1) }));
            var result = strip.Record(Record(high));
            Equal(Cash("152000"), result.History.Single().Total, "daily exercise at cutoff");
            Equal(true, result.History.Single().Exercised, "in the money");
            Equal(date.AddDays(1), result.Remaining(cutoff).Single().DeliveryDay, "remaining risk");
            var projected = result.TradeAt(cutoff, cutoff)!;
            var residual = (HeatRateCallInstrument)projected.Instruments.Single(b => b.Id == result.Trade.Instruments.Single().Id).Instrument;
            Equal(date.AddDays(1), residual.Terms.Exercises.Single().DeliveryDay, "projected risk");
            Equal(result.Trade.Instruments.Single().RetainedInstrumentId,
                projected.Instruments.Single(b => b.Instrument == residual).RetainedInstrumentId, "original instrument attribution");
            RefuseFuel("heat_rate_call_missing", () => result.TradeAt(cutoff, cutoff.AddMicroseconds(-1)));
            Equal(0, strip.History.Length, "original state");
        });
        Check("HR-11: an out-of-the-money day expires without exercise cash (engine)", () =>
        {
            var result = Open(days).Record(Record(high with { Price = new(N("-10"), thermal.PowerQuote) }));
            Equal(false, result.History.Single().Exercised, "expired");
            Equal(Cash("0"), result.History.Single().Total, "negative-price settlement");
            Equal(0, result.Remaining(cutoff).Length, "expired exposure");
            Equal(false, result.Cash.Any(c => c.Kind == HeatRateCallCashKind.Exercise), "no option payment");
            Equal(true, result.TradeAt(cutoff, cutoff)!.Instruments.All(b => b.Instrument is TimedCashPayment),
                "expired strip leaves only separate cash");
        });
        Check("HR-12: the trade premium survives expiry and is paid once (engine)", () =>
        {
            var command = Record(high with { Price = new(N("31"), thermal.PowerQuote) });
            var result = Open(days).Record(command).Record(command);
            var premium = result.Cash.Single(c => c.Kind == HeatRateCallCashKind.Premium);
            Equal(N("-10000"), premium.Holding.Quantity.Amount, "premium");
            Equal(charges.PremiumAt, ((TimedCashPayment)premium.Holding.Instrument).PaymentAt, "premium due");
            Equal(1, result.History.Length, "replay");
        });
        Check("HR-13: capacity is charged on a zero-payoff day (engine)", () =>
        {
            var command = Record(high with { Price = new(N("20"), thermal.PowerQuote) });
            foreach (var mw in new[] { "500", "-500" })
            {
                var fee = Open(days, mw: mw).Record(command).Cash.Single(c => c.Kind == HeatRateCallCashKind.Capacity);
                Equal(N(mw) * N("-2"), fee.Holding.Quantity.Amount, "capacity fee");
                Equal(first.PaymentAt, ((TimedCashPayment)fee.Holding.Instrument).PaymentAt, "capacity due");
            }
        });
        Check("HR-15: a delayed first determination uses only fixings available at exercise (engine)", () =>
        {
            var strip = Open(days);
            var powerAtCutoff = high with { PublishedAt = cutoff, KnownAt = cutoff };
            var gasAtCutoff = gas with { PublishedAt = cutoff, KnownAt = cutoff };
            var later = cutoff.AddHours(6);
            var delayed = Record(powerAtCutoff) with { Fuel = gasAtCutoff, AsOf = later, KnownAt = later };
            Equal(Cash("152000"), strip.Record(delayed).History.Single().Total, "inclusive cutoff");

            var after = cutoff.AddMicroseconds(1);
            foreach (var published in new[] { cutoff, after })
            {
                RefuseFuel("heat_rate_call_fixing", () => strip.Record(delayed with
                    { Power = [high with { PublishedAt = published, KnownAt = after }] }));
                RefuseFuel("heat_rate_call_fixing", () => strip.Record(delayed with
                    { Fuel = gas with { PublishedAt = published, KnownAt = after } }));
            }
        });
        Check("HR-16: missing, stale, mismatched or unavailable fixings cannot determine a day (engine)", () =>
        {
            var strip = Open(days);
            RefuseFuel("heat_rate_call_fixing", () => strip.Record(Record()));
            RefuseFuel("heat_rate_call_fixing", () => strip.Record(Record(high) with { Fuel = null }));
            RefuseFuel("heat_rate_call_fixing", () => strip.Record(Record(high) with { Fuel = gas with { IndexDay = date } }));
            RefuseFuel("heat_rate_call_fixing", () => strip.Record(Record(high) with
                { Fuel = gas with { Request = new(thermal.FuelCurve, f.K(2)) } }));
            foreach (var bad in new[] { high with { State = PublicationState.Preliminary },
                high with { KnownAt = cutoff.AddSeconds(1) }, high with { Source = f.R("other") },
                high with { Price = gas.Price }, high with { IndexDay = prior } })
                RefuseFuel("heat_rate_call_fixing", () => strip.Record(Record(bad)));
            RefuseFuel("heat_rate_call_missing", () => strip.Remaining(cutoff));
        });
        Check("HR-17: a corrected final fixing restates only the cash difference (engine)", () =>
        {
            var original = Record(high);
            var opened = Open(days);
            var old = opened.Record(original);
            var corrected = gas with { Id = Guid.NewGuid(), CorrectsId = gas.Id, Price = new(N("5"), thermal.FuelQuote),
                KnownAt = cutoff.AddHours(2), PublishedAt = cutoff.AddHours(1) };
            var command = Record(high) with { Fuel = corrected, KnownAt = cutoff.AddHours(2),
                AsOf = cutoff.AddHours(2), CorrectionDueAt = first.PaymentAt.AddDays(1) };
            var result = old.Record(command);
            Equal(Cash("152000"), old.History.Single().Total, "retained original");
            Equal(Cash("96000"), result.History[1].Total, "new total");
            Equal(Cash("-56000"), result.History[1].Contribution, "correction");
            Equal(original.Id, result.History[1].PreviousId, "superseded determination");
            Equal(2, result.Record(original).Record(command).History.Length, "no duplicate on retry");
            Equal(first.PaymentAt.AddDays(1), ((TimedCashPayment)result.Cash.Last().Holding.Instrument).PaymentAt, "correction due");
            Equal(N("141000"), result.TradeAt(command.AsOf, cutoff)!.Instruments.Aggregate(default(ExactDecimal),
                (sum, b) => sum + b.Quantity.Amount), "before correction knowledge");
            var replay = opened.Replay(result.WriteHistory());
            Equal(Cash("-56000"), replay.History.Last().Contribution, "correction replay");
            Equal(result.Cash.Last().Holding.Id, replay.Cash.Last().Holding.Id, "stable cash identity on replay");
            RefuseFuel("heat_rate_call_history", () => Open(days).Replay(result.WriteHistory()));
            Equal(N("85000"), result.Cash.Aggregate(default(ExactDecimal), (sum, c) => sum + c.Holding.Quantity.Amount),
                "net including one premium and fee");
            RefuseFuel("heat_rate_call_correction", () => old.Record(command with { Fuel = corrected with { CorrectsId = null } }));
            RefuseFuel("heat_rate_call_conflict", () => old.Record(command with { Id = original.Id }));
            var reverse = high with { Id = Guid.NewGuid(), CorrectsId = high.Id, Price = new(N("20"), thermal.PowerQuote),
                KnownAt = cutoff.AddHours(3), PublishedAt = cutoff.AddHours(3) };
            var expired = result.Record(command with { Power = [reverse], Id = Guid.NewGuid(),
                KnownAt = cutoff.AddHours(3), AsOf = cutoff.AddHours(3) });
            Equal(Cash("-96000"), expired.History.Last().Contribution, "corrected through the exercise threshold");
            Equal(false, expired.History.Last().Exercised, "new determination expires");
            var reused = high with { CorrectsId = reverse.Id, KnownAt = cutoff.AddHours(4), PublishedAt = cutoff.AddHours(4) };
            RefuseFuel("heat_rate_call_correction", () => expired.Record(command with { Power = [reused],
                Id = Guid.NewGuid(), KnownAt = reused.KnownAt, AsOf = reused.KnownAt }));
        });
        Check("HR-19: settlement cash traces to the signed trade, exercise and both publications (engine)", () =>
        {
            var result = Open(days, mw: "-500").Record(Record(high));
            var item = result.Cash.Single(c => c.Kind == HeatRateCallCashKind.Exercise);
            var evidence = result.History.Single(d => d.Record.Id == item.DeterminationId);
            Equal(result.Trade.Id, item.TradeId, "trade");
            Equal(result.Trade.Instruments.Single().Id, item.OptionBindingId, "option binding");
            Equal(first, evidence.Exercise, "retained exercise");
            Equal(high.Id, evidence.Record.Power.Single().Id, "power fixing");
            Equal(gas.Id, evidence.Record.Fuel!.Id, "fuel fixing");
            Equal(first.PaymentAt, ((TimedCashPayment)item.Holding.Instrument).PaymentAt, "contractual payment");
            Equal(N("-152000"), item.Holding.Quantity.Amount, "written option");
            Equal(thermal.Currency, item.Holding.Quantity.Specification, "payment currency");
        });
        Check("HR-19: exercise cash reconciles to the latest totals across delivery days (engine)", () =>
        {
            var plan = Days(count: 2);
            var second = plan[1].Exercise;
            var next = new HeatRateCallRecord(Guid.NewGuid(), second.DeliveryDay, second.ExerciseAt, second.ExerciseAt,
                [Price(second.Power, second.DeliveryDay, thermal.PowerQuote, "40")],
                Price(second.Fuel, date, thermal.FuelQuote, "4"));
            var at = second.ExerciseAt.AddHours(1);
            var corrected = gas with { Id = Guid.NewGuid(), CorrectsId = gas.Id, Price = new(N("5"), thermal.FuelQuote),
                PublishedAt = at, KnownAt = at };
            var result = Open(plan).Record(Record(high)).Record(next).Record(Record(high) with
                { Fuel = corrected, AsOf = at, KnownAt = at, CorrectionDueAt = first.PaymentAt.AddDays(1) });

            var latest = result.History.GroupBy(d => d.Record.DeliveryDay).ToDictionary(g => g.Key, g => g.Last().Total.Amount);
            Equal(N("96000"), latest[date], "corrected first day");
            Equal(N("72000"), latest[second.DeliveryDay], "unchanged second day");
            var payments = result.Cash.Where(c => c.Kind == HeatRateCallCashKind.Exercise).ToArray();
            Equal(3, payments.Length, "two exercises and one adjustment");
            foreach (var line in payments)
            {
                var evidence = result.History.Single(d => d.Record.Id == line.DeterminationId);
                Equal(evidence.Record.DeliveryDay, line.DeliveryDay, "cash delivery day");
                Equal(evidence.Contribution.Amount, line.Holding.Quantity.Amount, "cash contribution");
            }
            Equal(latest.Values.Aggregate((sum, amount) => sum + amount),
                payments.Aggregate(default(ExactDecimal), (sum, line) => sum + line.Holding.Quantity.Amount), "exercise cash");
        });
        Check("HR-20: hourly exercise refuses block-forward valuation (engine)", () =>
        {
            var strip = new HeatRateCallChecks.Strip();
            var hourly = strip.Instrument(strip.Terms with { ExerciseStyle = HeatRateCallTerms.HourlyAutomaticCash });
            RefuseFuel("heat_rate_call_exercise", () => strip.Run(hourly, "500"));
        });
        Check("HR-20: two hourly options pay 14500 while one two-hour block pays zero (engine)", () =>
        {
            foreach (var minutes in new[] { 60, 15 })
            {
                var plan = Days(9, minutes: minutes);
                var inputs = plan[0].Intervals.Select(i => Price(first.Power, date, thermal.PowerQuote,
                    i.HourBeginning == 7 ? "60" : "0", i)).ToArray();
                var hourly = Open(plan, hourly: true, intervalPrices: true);
                var value = hourly.Record(Record(inputs)).History.Single();
                Equal(Cash("14500"), value.Total, "hourly");
                Equal(N("500"), value.ExercisedEnergy, "exercised MWh");
                if (minutes == 15)
                {
                    // Each hour averages 30. Flooring each quarter instead would pay 14,500.
                    var alternating = plan[0].Intervals.Select(i => Price(first.Power, date, thermal.PowerQuote,
                        i.Minute < 30 ? "60" : "0", i)).ToArray();
                    Equal(Cash("0"), hourly.Record(Record(alternating)).History.Single().Total, "floor once per hour");
                }
                Equal(Cash("0"), Open(plan, intervalPrices: true).Record(Record(inputs)).History.Single().Total, "daily");
                RefuseFuel("heat_rate_call_fixing", () => hourly.Record(Record(inputs[1..])));
                RefuseFuel("heat_rate_call_fixing", () => hourly.Record(Record([inputs[0], .. inputs[..^1]])));
                RefuseFuel("heat_rate_call_fixing", () => hourly.Record(Record(high)));
            }
        });
    }
}
