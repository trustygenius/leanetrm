using System.Collections.Immutable;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Power;
using OpenEtrm.MarketData.Power.Structured;
using OpenEtrm.MarketData.Risk;
using OpenEtrm.MarketData.Trading;
using OpenEtrm.Shared.Temporal;
using static PpaAcceptanceFixture;

internal sealed partial class PowerAcceptanceChecks
{
    private void Toll()
    {
        TollFeesAndWriter();
        TollDelivery();

        Check("TL-08: available capacity limits generation to 400 MW", () =>
        {
            var result = Dispatch(Plant(), [50], availableMw: "400");
            Equal(400m, result.ExpectedMwh, "available MWh");
            Equal(7600m, result.OperatingPv, "operating margin");
        });

        Check("TL-11: derating leaves the full 500 MW available when the limit lifts", () =>
        {
            var plant = Plant();
            var derated = Dispatch(plant, [50], availableMw: "400");
            Equal(400m, derated.ExpectedMwh, "derated MWh");
            Equal(7600m, derated.OperatingPv, "derated margin");
            Equal(500m, Dispatch(plant, [50], availableMw: "500").ExpectedMwh, "full output MWh");
        });

        Check("TL-13: three profitable hours cover the 25,000 startup cost", () =>
        {
            decimal[] margins = [0, 0, 3500, 13000];
            for (var hours = 1; hours <= margins.Length; hours++)
            {
                decimal[] prices = [.. Enumerable.Repeat(50m, hours), 0, 0];
                var result = Dispatch(Plant(), prices, startup: 25000);
                Equal(margins[hours - 1], result.OperatingPv, $"margin for {hours} profitable hours");
            }
        });

        Check("TL-15: maximum generation holds at a power price of 1,000", () =>
            Equal(500m, Dispatch(Plant(), [1000]).ExpectedMwh, "generation MWh"));

        Check("TL-16: a 100 MW hourly ramp gives 200, 300, 400 and 500 MW", () =>
        {
            var ramped = Plant() with
            {
                StartupMaximumOutput = thermal.Mw("200"),
                RampUpMwPerHour = ExactDecimal.Parse("100"),
                RampDownMwPerHour = ExactDecimal.Parse("100")
            };
            // The solver returns totals. Check each prefix of the flat profitable horizon.
            Equal(200m, Dispatch(ramped, [50], levels: 4).ExpectedMwh, "first hour MWh");
            Equal(500m, Dispatch(ramped, [50, 50], levels: 4).ExpectedMwh, "two hours MWh");
            Equal(900m, Dispatch(ramped, [50, 50, 50], levels: 4).ExpectedMwh, "three hours MWh");
            var result = Dispatch(ramped, [50, 50, 50, 50], levels: 4);
            Equal(1400m, result.ExpectedMwh, "four hours MWh");
            Equal(26600m, result.OperatingPv, "four hours margin");
        });

        Check("TL-17: four-hour minimum run requires a loss-making final hour", () =>
        {
            decimal[] prices = [50, 50, 50, 0];
            var result = Dispatch(Plant(minUp: 4), prices);
            Equal(1700m, result.ExpectedMwh, "generation MWh");
            Equal(22300m, result.OperatingPv, "constrained margin");
            Equal(28500m, Dispatch(Plant(minUp: 1), prices).OperatingPv, "unconstrained margin");
        });

        Check("TL-18: three-hour minimum downtime prevents a restart after two hours", () =>
        {
            decimal[] prices = [50, 0, 0, 50];
            var constrained = Dispatch(Plant(minDown: 3), prices);
            Equal(1m, constrained.ExpectedStarts, "constrained starts");
            Equal(9500m, constrained.OperatingPv, "constrained margin");
            var restart = Dispatch(Plant(minDown: 2), prices);
            Equal(2m, restart.ExpectedStarts, "permitted starts");
            Equal(19000m, restart.OperatingPv, "margin with restart");
        });

        Check("VAL-13: an offline unit can commit at valuation through the exact startup cutoff", () =>
        {
            foreach (var policy in TollPolicies())
            {
                // Lead exceeds the length of this right. Use the full lead even on a one-hour grid.
                var atCutoff = EvaluateBeforeOpen(policy, TimeSpan.FromHours(2), lead: 2, minDown: 2);
                Equal(D("1"), atCutoff.ExpectedTotalStarts, $"{policy.Model} at cutoff");
                Equal("9500", atCutoff.OperatingPresentValue.ToExactString(), "opening margin");
                var late = EvaluateBeforeOpen(policy, TimeSpan.FromHours(2) - TimeSpan.FromSeconds(1), lead: 2, minDown: 2);
                Equal(D("0"), late.ExpectedTotalStarts, $"{policy.Model} after cutoff");
                // Commit while the unit is still resting and issue notice one second later.
                var early = EvaluateBeforeOpen(policy, TimeSpan.FromHours(2) + TimeSpan.FromSeconds(1), lead: 2, minDown: 2);
                Equal(D("1"), early.ExpectedTotalStarts, $"{policy.Model} before cutoff");
                var plant = Plant(lead: 2, minDown: 2);
                Equal(D("0"), thermal.Evaluate(BookedToll(policy, plant with { MaximumStarts = 0 }, 1, "0"))
                    .ExpectedTotalStarts, "no starts left");

                var outage = thermal.Evaluate(BookedToll(policy, plant, 2, "0", i => i == 0 ? "0" : "500"));
                Equal(D("0"), outage.ExpectedIntervals[0].ExpectedStartProbability, "outage");
                Equal(D("1"), outage.ExpectedIntervals[1].ExpectedStartProbability, "commit to second hour");
            }
        });

        Check("VAL-13: each early start needs minimum downtime plus lead by its own start time", () =>
        {
            var plant = Plant(lead: 2, minDown: 2);
            foreach (var policy in TollPolicies())
            {
                // Three hours offline at opening become exactly four at the second hour.
                var ready = thermal.Evaluate(BookedToll(policy, plant, 2, "0", elapsedMinutes: 180));
                Equal(D("0"), ready.ExpectedIntervals[0].ExpectedStartProbability, $"{policy.Model} too early");
                Equal(D("1"), ready.ExpectedIntervals[1].ExpectedStartProbability, $"{policy.Model} exactly rested");
                var shortRest = thermal.Evaluate(BookedToll(policy, plant, 2, "0", elapsedMinutes: 179));
                Equal(D("0"), shortRest.ExpectedTotalStarts, $"{policy.Model} one minute short");
            }
        });

        Check("VAL-13: booked starts require advance notice, including after a forced stop", () =>
        {
            foreach (var policy in TollPolicies())
            {
                // Valuation is too late to issue the two-hour notice before the horizon.
                // Issue at 0, start at 2, stop at 3, rest one hour, issue at 4, restart at 6.
                static string Available(int i) => i switch { 3 or 4 => "0", 5 => "200", _ => "500" };
                var result = EvaluateBeforeOpen(policy, TimeSpan.FromMinutes(30), lead: 2, minDown: 1, hours: 7,
                    availability: Available);
                for (int t = 0; t < 7; t++)
                    Equal(D(t is 2 or 6 ? "1" : "0"), result.ExpectedIntervals[t].ExpectedStartProbability,
                        $"{policy.Model} start at {t}");
                Equal(D("1000"), result.ExpectedTotalEnergyMwh, "two hours at full capacity");

                var early = thermal.Evaluate(BookedToll(policy, Plant(lead: 2, minDown: 1), 7, "0", Available));
                for (int t = 0; t < 7; t++)
                    Equal(D(t is 0 or 6 ? "1" : "0"), early.ExpectedIntervals[t].ExpectedStartProbability,
                        $"{policy.Model} pre-horizon notice changes only the first start at {t}");
                Equal(D("2000"), early.ExpectedTotalEnergyMwh, "four hours at full capacity");

                var deferred = EvaluateBeforeOpen(policy, TimeSpan.FromMinutes(30), lead: 1, minDown: 0, volatility: "0.5");
                Equal(D("0"), deferred.ExpectedTotalStarts, $"{policy.Model} unannounced starts");
                var immediate = thermal.Evaluate(BookedToll(policy, Plant(), 1, "0.5"));
                Equal(true, immediate.ExpectedTotalStarts.CompareTo(default) > 0, $"{policy.Model} immediate starts");
            }
        });

        Check("VAL-13: a lattice price block never spans a notice and its start", () =>
        {
            foreach (var policy in TollPolicies().Where(p => p.TwoFactorLsmc is null))
            {
                // Just past the normal block compression threshold for each lattice.
                int hours = policy.OneFactorSparkLattice is null ? 9 : 97;
                var result = thermal.Evaluate(BookedToll(policy, Plant(lead: 1), hours,
                    "0.5", i => i == 1 ? "500" : "0"));
                Equal(hours, result.Work.LatticeEpochs, policy.Model);
            }
        });

        Check("VAL-13: a fractional notice cannot be rounded to a different decision time", () =>
        {
            var plant = Plant() with { StartupLeadTime = TimeSpan.FromMinutes(30) };
            try { BookedToll(TollPolicies()[0], plant, 2, "0.5"); }
            catch (MarketDataException error) when (error.Code == "thermal_toll_extrinsic_terms") { return; }
            throw new InvalidOperationException("Expected refusal of a half-hour notice on an hourly grid.");
        });
    }

    private void TollFeesAndWriter()
    {
        var payment = new PaymentRule(PaymentFrequency.Monthly, PaymentDateRule.DaysAfterPeriodEnd, 10, null,
            PaymentDayBasis.CalendarDays, null, DateRoll.Unadjusted, null, PaymentRule.Implementation);
        var capacity = new ThermalTollMonthlyCapacityFee(new(D("1000000"), thermal.Currency), payment);
        ThermalTollExtrinsicInstrument Right(ThermalTollPerspective perspective, ThermalTollMonthlyCapacityFee? fee,
            string available = "500", string volatility = "0", ThermalTollExtrinsicPolicy? policy = null,
            ImmutableArray<ThermalTollFixedFeeItem> fixedFees = default)
        {
            var (grid, plan, initial) = thermal.BuildHorizon(2, availableMw: _ => available);
            return ThermalTollExtrinsicInstrument.Compose(Guid.NewGuid(), Plant(), initial, plan,
                thermal.RightSpec, thermal.PowerQuote, thermal.FuelQuote, "consumption", D("3"), grid,
                fixedFees.IsDefault ? [] : fixedFees, policy ?? TollPolicies()[0], thermal.Marks(volatility, "0", "0"),
                perspective, fee);
        }

        Check("TL-03: the full monthly toll is due during dispatch, derating and outage", () =>
        {
            foreach (var (mw, mwh, net) in new[] { ("500", "1000", "-981000"), ("400", "800", "-984800"), ("0", "0", "-1000000") })
            {
                var right = Right(ThermalTollPerspective.Holder, capacity, mw);
                var detail = thermal.Evaluate(right);
                Equal(D(mwh), detail.ExpectedTotalEnergyMwh, "generation");
                Equal("-1000000", detail.AccessFeePresentValue.ToExactString(), "monthly fee");
                Equal("-1000000", detail.SuppliedPlanPresentValue.ToExactString(), "idle supplied plan");
                Equal(net, detail.TotalPresentValue.ToExactString(), "two hours at a 19 per MWh margin");
                Equal(net, detail.IntrinsicPresentValue.ToExactString(), "intrinsic net of fee");
                Equal("0", detail.ExtrinsicValue.ToExactString(), "fixed fee adds no optionality");
            }
        });

        Check("TL-02: the writer owes the same dispatch and receives the toll across all three models", () =>
        {
            foreach (var policy in TollPolicies())
            {
                var held = Right(ThermalTollPerspective.Holder, capacity, volatility: "0.8", policy: policy);
                var written = Right(ThermalTollPerspective.Writer, capacity, volatility: "0.8", policy: policy);
                var holder = thermal.Evaluate(held);
                var writer = thermal.Evaluate(written);
                Equal(ThermalTollPerspective.Holder, held.Perspective, "holder perspective");
                Equal(ThermalTollPerspective.Writer, written.Perspective, "writer perspective");
                Equal(false, held.EconomicIdentity == written.EconomicIdentity, "membership direction");
                Equal(true, writer.ExpectedIntervals.SequenceEqual(holder.ExpectedIntervals), "physical obligations");
                Equal(holder.ExpectedTotalFuel, writer.ExpectedTotalFuel, "fuel requirement");
                Equal(holder.ExpectedTotalStarts, writer.ExpectedTotalStarts, "start requirement");
                Equal(true, writer.ExpectedTotalEnergyMwh.Sign > 0, "writer serves the holder's dispatch");
                Equal("1000000", writer.AccessFeePresentValue.ToExactString(), "fee received");
                Equal("1000000", writer.SuppliedPlanPresentValue.ToExactString(), "idle writer");
                Equal("-19000", writer.IntrinsicOperatingPresentValue.ToExactString(), "intrinsic operating obligation");
                Equal("981000", writer.IntrinsicPresentValue.ToExactString(), "writer intrinsic");
                Equal("0", writer.OperatingPresentValue.Add(holder.OperatingPresentValue).ToExactString(), "operating PV");
                Equal("0", writer.ExtrinsicValue.Add(holder.ExtrinsicValue).ToExactString(), "extrinsic PV");
                Equal("0", writer.TotalPresentValue.Add(holder.TotalPresentValue).ToExactString(), "total PV");
            }
        });

        Check("TL-02: signed memberships and valuation detail agree with discounted one-off and monthly fees", () =>
        {
            var writer = Right(ThermalTollPerspective.Writer, capacity, fixedFees:
                [new("access", D("-1"), D("500"), At("2041-01-01T00:00:00Z"), ValueTimingKind.UtcPaymentDay)]);
            var setup = new ValuationSetup(ValuationMeasure.PresentValue, ImmutableDictionary<Guid, FuturesMarketBinding>.Empty,
                new ExplicitDiscounting(D("0.9"), DiscountFactorSource.Explicit));
            var portfolio = ValuationPortfolio.FromTrades(
                [new Trade(Guid.NewGuid(), Guid.NewGuid(), [new TradeInstrument(Guid.NewGuid(), writer, writer.UnitQuantity)])], setup);
            var risk = RiskEngine.Prepare(thermal.Model, thermal.Snapshot, [portfolio]);
            var context = new UnitValuationContext(thermal.Snapshot, setup, risk.Market.Pricing, risk.Contracts[0][0]).SideContext();
            var value = writer.PV(context);
            Equal("-17100", value.Sides[0].Contribution.ToExactString(), "dispatch obligation");
            Equal("900450", value.Sides[1].Contribution.ToExactString(), "both fees");
            Equal("883350", value.PresentValue.ToExactString(), "discounted PV");
            Equal(value.PresentValue, writer.EvaluateDetail(context).TotalPresentValue, "detail");
            Equal("-19000", thermal.Evaluate(Right(ThermalTollPerspective.Writer, null)).TotalPresentValue.ToExactString(),
                "writer without fees");
        });

        Check("TL-02: a running supplied plan obliges the writer even with no further starts", () =>
        {
            var (grid, plan, initial) = thermal.BuildHorizon(2, ThermalCommitment.Online,
                previousOutput: "400", availableMw: _ => "500");
            var writer = ThermalTollExtrinsicInstrument.Compose(Guid.NewGuid(), Plant() with { MaximumStarts = 0 },
                initial, plan, thermal.RightSpec, thermal.PowerQuote, thermal.FuelQuote, "consumption", D("3"),
                grid, [], TollPolicies()[0], thermal.Marks("0", "0", "0"), ThermalTollPerspective.Writer, capacity);
            var detail = thermal.Evaluate(writer);
            Equal("984800", detail.SuppliedPlanPresentValue.ToExactString(), "writer supplies 800 MWh");
            Equal("981000", detail.TotalPresentValue.ToExactString(), "holder dispatches 1,000 MWh");
            Equal(D("0"), detail.ExpectedTotalStarts, "no new starts");
        });

        Check("TL-03: one payment per operating month, including partial months", () =>
        {
            // All four intervals start in February UTC, straddling midnight in New York.
            var plant = Plant() with { Clock = thermal.Fixture.R("eastern"), OperatingClock = EasternClock() };
            var hours = PowerHours.Compile(new(2041, 1, 31), new(2041, 2, 2), plant.OperatingClock,
                TimeOfUse.All(60), [], 60).Skip(22).Take(4).Select(h => h.Delivery).ToArray();
            var (grid, plan, initial) = thermal.BuildHorizon(4, availableMw: _ => "500");
            var right = ThermalTollExtrinsicInstrument.Compose(Guid.NewGuid(), plant, initial with { At = hours[0].Start },
                [.. plan.Select((r, i) => r with { Interval = hours[i] })], thermal.RightSpec, thermal.PowerQuote,
                thermal.FuelQuote, "consumption", D("3"), [.. grid.Select((r, i) => r with { Interval = hours[i] })],
                [], TollPolicies()[0], null, ThermalTollPerspective.Holder, capacity);
            var fees = right.AccessFeeSide!.Fees;
            Equal(2, fees.Length, "monthly payments");
            Equal(At("2041-02-10T00:00:00Z"), fees[0].PaymentAt, "January due date");
            Equal(At("2041-03-10T00:00:00Z"), fees[1].PaymentAt, "February due date");
            foreach (var fee in fees)
            {
                Equal(ValueTimingKind.UtcPaymentDay, fee.Timing, "contractual payment day");
                Equal(D("-1000000"), fee.Amount * fee.Coefficient, "full fee per month");
            }
        });

        Check("TL-02/TL-03: refuse an unknown party or invalid monthly payment terms", () =>
        {
            Refused("thermal_toll_extrinsic_terms", () => Right(default, capacity));
            Refused("thermal_toll_extrinsic_terms", () => Right(ThermalTollPerspective.Holder, capacity with { Amount = null! }));
            Refused("thermal_toll_extrinsic_terms", () => Right(ThermalTollPerspective.Writer, capacity with { Payment = null! }));
            Refused("thermal_toll_extrinsic_terms", () => Right(ThermalTollPerspective.Holder,
                capacity with { Amount = new(D("-1"), thermal.Currency) }));
            Refused("thermal_toll_extrinsic_terms", () => Right(ThermalTollPerspective.Holder,
                capacity with { Amount = new(D("1000000"), thermal.Fixture.R("eur")) }));
        });
    }

    private ThermalTollExtrinsicValuationDetail EvaluateBeforeOpen(ThermalTollExtrinsicPolicy policy,
        TimeSpan gap, int lead, int minDown, int hours = 1, string volatility = "0", Func<int, string>? availability = null)
    {
        var at = thermal.BuildHorizon(1).Initial.At - gap;
        var env = ThermalTollExtrinsicChecks.ThermalEnv.Create("50", "4", at);
        var plant = env.BuildTerms(minOut: "200", maxOut: "500", rampUp: "500", rampDown: "500",
            startupMax: "500", shutdownMax: "500", minUpHours: 1, minDownHours: minDown,
            leadHours: lead, maxStarts: 8, heatRate: "7", noLoad: "0", startupFuel: "0");
        return env.Evaluate(BookedToll(policy, plant, hours, volatility, availability, market: env, elapsedMinutes: 240));
    }

    private static ThermalTollExtrinsicPolicy[] TollPolicies() =>
    [
        ThermalTollExtrinsicPolicy.ForOneFactorSparkLattice(new(D("2"), 3)),
        ThermalTollExtrinsicPolicy.ForTwoFactorLattice(new(D("2"), D("1"), 3)),
        ThermalTollExtrinsicPolicy.ForTwoFactorLsmc(new(D("2"), D("1"), 3, 512, 42, 2))
    ];

    // The standard market is forty days before delivery. Retain a unit already offline then.
    private ThermalTollExtrinsicInstrument BookedToll(ThermalTollExtrinsicPolicy policy,
        ThermalTollTerms plant, int hours, string volatility, Func<int, string>? availability = null,
        string variableCost = "3", ThermalTollExtrinsicChecks.ThermalEnv? market = null, int elapsedMinutes = 41 * 24 * 60)
    {
        var env = market ?? thermal;
        var (grid, plan, initial) = env.BuildHorizon(hours, elapsedMinutes: elapsedMinutes,
            availableMw: availability ?? (_ => "500"));
        return ThermalTollExtrinsicInstrument.Compose(Guid.NewGuid(), plant, initial, plan,
            env.RightSpec, env.PowerQuote, env.FuelQuote, "consumption", D(variableCost),
            grid, [], policy, env.Marks(volatility, "0", "0"));
    }
}
