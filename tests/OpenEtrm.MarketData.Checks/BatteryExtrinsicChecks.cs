using System.Collections.Immutable;
using System.Globalization;
using OpenEtrm.MarketData;
using OpenEtrm.MarketData.Calculation;
using OpenEtrm.MarketData.Options;
using OpenEtrm.MarketData.Power;
using OpenEtrm.MarketData.Power.Structured;
using OpenEtrm.MarketData.Risk;
using OpenEtrm.MarketData.Trading;
using OpenEtrm.Shared.Numerics;

// D512 Increment 8 — Slice 8D (D579): independent mathematical oracles, physical constraint parity,
// degradation policy verification, dual-curve correlation checks, and shared risk-engine checks
// across all three stochastic extrinsic battery models:
// 1) battery_1f_ou_lattice_dp_v1
// 2) battery_2f_lsmc_v1
// 3) battery_rolling_intrinsic_spread_v1
internal static class BatteryExtrinsicChecks
{
    private static readonly DateTimeOffset BaseAt = Fixture.Utc("2040-12-01T00:00:00Z");
    private static readonly DateOnly JanDay = new(2041, 1, 10);
    private static readonly DateOnly JanMonth = new(2041, 1, 1);
    private static readonly DateOnly FebMonth = new(2041, 2, 1);

    internal static void Run()
    {
        Check("zero-volatility collapse reproduces exact deterministic intrinsic DP across all 3 models and beats suboptimal supplied plan", ZeroVolatilityCollapseAndSuppliedPlan);
        Check("round-trip efficiency idle threshold, exact arbitrage formula, negative realized price arbitrage and non-positive forward refusal", EfficiencyThresholdAndNegativeRealizedPrices);
        Check("analytical 2-interval Bachelier OU mean-reversion oracle, Rolling Bachelier/Kirk spread oracles and ATM Gamma", AnalyticalSpreadAndOuOracles);
        Check("hard throughput cap, partial availability/outage derating, terminal SoC enforcement and 15-minute intervals", PhysicalConstraintsAndIntervalGranularity);
        Check("explicit cycling degradation policies (none_v1, deduct_from_pv, dispatch_hurdle_only) and all 3 wear bases", CyclingDegradationPolicies);
        Check("dual charge/discharge curves, cross-curve correlation monotonicity and 1F rho<1 refusal", DualCurvesAndCorrelationMonotonicity);
        Check("2F antithetic out-of-sample LSMC bit-exact determinism and 1F limit convergence against 1F OU lattice DP", TwoFactorLsmcDeterminismAndConvergence);
        Check("shared ConnectedScenario and RiskEngine deliver Delta/Gamma, Euler monthly Vegas, ATM surface, Joint Vanna/Volga and D417 identity/refusals", SharedRiskEngineAndCompositionRefusals);
        Check("adversarial numerics: dfVar discounting parity, 96-interval OU martingale, interior tpGrid snap, Rolling Intrinsic conservation and 2F LSMC degeneracy/scale invariance", AdversarialNumericsRegressions);
        Console.WriteLine("Battery extrinsic checks passed.");
    }

    private static void Check(string name, Action action)
    {
        action();
        Console.WriteLine("PASS battery extrinsic: " + name);
    }

    private static ExactDecimal D(string text) => ExactDecimal.Parse(text);

    private static double ToDouble(ExactMoney money) =>
        double.Parse(money.Format(new AmountFormat(12, CashTieRule.ToEven, false, true)), CultureInfo.InvariantCulture);

    private static double ToDouble(ExactDecimal value) =>
        double.Parse(value.ToString(), CultureInfo.InvariantCulture);

    private static void Near(double expected, double actual, double absTol, string label)
    {
        if (Math.Abs(expected - actual) > absTol)
            throw new Exception($"{label}: expected {expected:G15} (±{absTol:G4}), got {actual:G15} (diff={Math.Abs(expected - actual):G6}).");
    }

    private static void Equal<T>(T expected, T actual, string label)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new Exception($"{label}: expected {expected}, got {actual}.");
    }

    private static void Reject(string expectedCode, Action action)
    {
        try { action(); }
        catch (MarketDataException ex) when (ex.Code == expectedCode) { return; }
        catch (MarketDataException ex) { throw new Exception($"Expected refusal '{expectedCode}', got '{ex.Code}': {ex.Message}"); }
        throw new Exception($"Expected refusal '{expectedCode}', but succeeded.");
    }

    private static double NormalCdf(double x) => 0.5 * (1.0 + Erf(x / Math.Sqrt(2.0)));
    private static double NormalPdf(double x) => Math.Exp(-0.5 * x * x) / Math.Sqrt(2.0 * Math.PI);

    // Abramowitz-Stegun 7.1.26 erf approximation (< 1.5e-7 error, independent of production code).
    private static double Erf(double x)
    {
        var sign = x < 0 ? -1.0 : 1.0;
        var a = Math.Abs(x);
        var t = 1.0 / (1.0 + 0.3275911 * a);
        var y = 1.0 - (((((1.061405429 * t - 1.453152027) * t) + 1.421413741) * t - 0.284496736) * t + 0.254829592) * t * Math.Exp(-a * a);
        return sign * y;
    }

    private sealed class BatteryEnv
    {
        public required Fixture Fixture { get; init; }
        public required CurveModel Model { get; init; }
        public required MarketSnapshot Snapshot { get; init; }
        public required CurveKey PrimaryCurve { get; init; }
        public required CurveKey SecondaryCurve { get; init; }
        public required QuoteSpecification EnergyQuote { get; init; }
        public required QuantitySpecification PowerSpec { get; init; }
        public required QuantitySpecification EnergySpec { get; init; }
        public required QuantitySpecification RightSpec { get; init; }
        public required ReferenceKey Currency { get; init; }
        public required PowerClock Clock { get; init; }
        public required ReferenceKey ClockKey { get; init; }
        public required CurveRequest PrimaryJan { get; init; }
        public required CurveRequest PrimaryFeb { get; init; }
        public required CurveRequest SecondaryJan { get; init; }
        public required CurveRequest SecondaryFeb { get; init; }
        public required ContractKey PrimaryJanContract { get; init; }
        public required ContractKey PrimaryFebContract { get; init; }
        public required ContractKey SecondaryJanContract { get; init; }

        public static BatteryEnv Create(
            string primaryJanPrice,
            string? primaryFebPrice = null,
            string? secondaryJanPrice = null,
            string? secondaryFebPrice = null,
            DateTimeOffset? valuationAt = null)
        {
            var f = new Fixture();
            var r = f.Reference;
            var currency = f.Quotes[0].Currency;
            var powerSpec = new QuantitySpecification(f.R("power_mw"), f.R("power"), f.R("net"), f.R("megawatt"), f.R("power"));
            var energySpec = new QuantitySpecification(f.R("power_mwh"), f.R("power"), f.R("net"), f.R("megawatt_hour"), f.R("energy"));
            var rightSpec = new QuantitySpecification(f.R("battery_right"), f.R("power"), f.R("complete"), f.R("resource_right"), f.R("dimensionless"));
            var energyQuote = f.Quotes[0] with { Key = f.R("power_quote"), Kind = QuoteKind.Outright, Currency = currency, Quantity = energySpec.Key, Multiplier = D("1") };

            var primaryCurve = new CurveKey(f.Revision, "hub_power_peak");
            var secondaryCurve = new CurveKey(f.Revision, "hub_power_offpeak");
            var source = f.R("synthetic_source");
            var at = valuationAt ?? BaseAt;

            var pJanCid = new ContractKey(f.Revision, Guid.NewGuid());
            var pJanSid = new SeriesKey(f.Revision, Guid.NewGuid());
            var pFebCid = new ContractKey(f.Revision, Guid.NewGuid());
            var pFebSid = new SeriesKey(f.Revision, Guid.NewGuid());
            var sJanCid = new ContractKey(f.Revision, Guid.NewGuid());
            var sJanSid = new SeriesKey(f.Revision, Guid.NewGuid());
            var sFebCid = new ContractKey(f.Revision, Guid.NewGuid());
            var sFebSid = new SeriesKey(f.Revision, Guid.NewGuid());

            DateTimeOffset Expiry(DateOnly start)
            {
                var def = new DateTimeOffset(start.AddDays(-5).ToDateTime(new TimeOnly(18, 0), DateTimeKind.Utc));
                return at >= def ? at.AddDays(5) : def;
            }

            ImmutableArray<MarketContract> contracts =
            [
                new(pJanCid, ContractKind.Forward, JanMonth, FebMonth, Expiry(JanMonth), null),
                new(pFebCid, ContractKind.Forward, FebMonth, FebMonth.AddMonths(1), Expiry(FebMonth), null),
                new(sJanCid, ContractKind.Forward, JanMonth, FebMonth, Expiry(JanMonth), null),
                new(sFebCid, ContractKind.Forward, FebMonth, FebMonth.AddMonths(1), Expiry(FebMonth), null)
            ];
            ImmutableArray<MarketSeries> series =
            [
                new(pJanSid, pJanCid, energyQuote.Key, null),
                new(pFebSid, pFebCid, energyQuote.Key, null),
                new(sJanSid, sJanCid, energyQuote.Key, null),
                new(sFebSid, sFebCid, energyQuote.Key, null)
            ];
            ImmutableArray<SelectedObservation> observations =
            [
                new(new(pJanSid, InputUse.Variable), new MarketObservation(new(f.Revision.CatalogId, Guid.NewGuid()), pJanSid, source, ObservationRole.TraderMark, PublicationState.Final, at, D(primaryJanPrice))),
                new(new(pFebSid, InputUse.Variable), new MarketObservation(new(f.Revision.CatalogId, Guid.NewGuid()), pFebSid, source, ObservationRole.TraderMark, PublicationState.Final, at, D(primaryFebPrice ?? primaryJanPrice))),
                new(new(sJanSid, InputUse.Variable), new MarketObservation(new(f.Revision.CatalogId, Guid.NewGuid()), sJanSid, source, ObservationRole.TraderMark, PublicationState.Final, at, D(secondaryJanPrice ?? primaryJanPrice))),
                new(new(sFebSid, InputUse.Variable), new MarketObservation(new(f.Revision.CatalogId, Guid.NewGuid()), sFebSid, source, ObservationRole.TraderMark, PublicationState.Final, at, D(secondaryFebPrice ?? secondaryJanPrice ?? primaryFebPrice ?? primaryJanPrice)))
            ];
            ImmutableArray<Curve> curves =
            [
                new(primaryCurve, energyQuote.Key, f.R("power_node"), f.R("all_hours"), new(SettlementKind.Index, f.R("power_index"), null), CurveRule.Direct, [pJanCid, pFebCid], [], ObservationRole.TraderMark, source, null),
                new(secondaryCurve, energyQuote.Key, f.R("power_node_off"), f.R("all_hours"), new(SettlementKind.Index, f.R("power_index_off"), null), CurveRule.Direct, [sJanCid, sFebCid], [], ObservationRole.TraderMark, source, null)
            ];

            var model = new CurveModel(
                f.Revision, r,
                [.. f.Quantities, powerSpec, energySpec, rightSpec],
                [.. f.Quotes, energyQuote],
                contracts, curves, [], [], series);
            var snapshot = new MarketSnapshot(Guid.NewGuid(), f.Revision, at, at, InputSelectionPolicy.ExactPinnedFinalObservationsNoAgeFiltering, observations)
                .WithKnowledge(Guid.NewGuid(), at);

            var clockKey = f.R("utc_clock");
            var clock = PowerClock.Capture(TimeZoneInfo.Utc);

            return new BatteryEnv
            {
                Fixture = f,
                Model = model,
                Snapshot = snapshot,
                PrimaryCurve = primaryCurve,
                SecondaryCurve = secondaryCurve,
                EnergyQuote = energyQuote,
                PowerSpec = powerSpec,
                EnergySpec = energySpec,
                RightSpec = rightSpec,
                Currency = currency,
                Clock = clock,
                ClockKey = clockKey,
                PrimaryJan = new CurveRequest(primaryCurve, pJanCid),
                PrimaryFeb = new CurveRequest(primaryCurve, pFebCid),
                SecondaryJan = new CurveRequest(secondaryCurve, sJanCid),
                SecondaryFeb = new CurveRequest(secondaryCurve, sFebCid),
                PrimaryJanContract = pJanCid,
                PrimaryFebContract = pFebCid,
                SecondaryJanContract = sJanCid
            };
        }

        public Quantity Mw(string amount) => new(D(amount), PowerSpec.Key);
        public Quantity Mwh(string amount) => new(D(amount), EnergySpec.Key);
        public ExactQuantity ExactMwh(string amount) => ExactQuantity.FromQuantity(Mwh(amount));

        public BatteryResource BuildResource(
            string maxChargeMw = "10",
            string maxDischargeMw = "10",
            string minSocMwh = "0",
            string maxSocMwh = "20",
            string etaC = "0.90",
            string etaD = "0.90",
            int intervalMinutes = 60) =>
            new(
                Fixture.Revision,
                "bess_unit_1",
                Fixture.R("power_node"),
                ClockKey,
                Clock,
                intervalMinutes,
                PowerSpec,
                EnergySpec,
                new BatteryOperatingLimits(Mw(maxChargeMw), Mw(maxDischargeMw), Mwh(minSocMwh), Mwh(maxSocMwh)),
                new BatteryOperatingPolicy(D(etaC), D(etaD),
                    BatteryMeterBoundary.GridSideAc,
                    BatteryLossPolicy.ZeroAuxiliaryAndSelfDischarge,
                    BatteryCapacityPolicy.Fixed,
                    BatterySimultaneousPolicy.Prohibited));

        public (ImmutableArray<BatteryExtrinsicIntervalSpec> Specs, ImmutableArray<BatteryDispatchInterval> Supplied, BatteryState Opening)
            BuildHorizon(
                int count,
                int intervalMinutes = 60,
                DateOnly? startDay = null,
                int startHourOffset = 0,
                string openingSoc = "0",
                string openingThroughput = "0",
                Func<int, string>? availableFn = null,
                Func<int, (CurveRequest? DisCurve, ExactDecimal? FixedDis, CurveRequest? ChgCurve, ExactDecimal? FixedChg)>? pricingFn = null,
                Func<int, (string ChargeMw, string DischargeMw)>? suppliedFn = null)
        {
            var compiled = new List<DeliveryInterval>(count + startHourOffset + 24);
            var day = startDay ?? JanDay;
            while (compiled.Count < count + startHourOffset)
            {
                compiled.AddRange(PowerHours.Compile(day, day.AddDays(1), Clock, TimeOfUse.All(intervalMinutes), [], intervalMinutes).Select(x => x.Delivery));
                day = day.AddDays(1);
            }
            var grid = compiled.Skip(startHourOffset).Take(count).ToArray();
            var specs = ImmutableArray.CreateBuilder<BatteryExtrinsicIntervalSpec>(count);
            var supplied = ImmutableArray.CreateBuilder<BatteryDispatchInterval>(count);
            for (var i = 0; i < count; i++)
            {
                var month = new DateOnly(grid[i].OperatingDate.Year, grid[i].OperatingDate.Month, 1);
                var payAt = new DateTimeOffset(month.AddMonths(1).AddDays(19).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc));
                var avail = D(availableFn?.Invoke(i) ?? "1");
                var defaultReq = month == JanMonth ? PrimaryJan : PrimaryFeb;
                var (dC, fD, cC, fC) = pricingFn?.Invoke(i) ?? (defaultReq, (ExactDecimal?)null, defaultReq, (ExactDecimal?)null);
                specs.Add(new BatteryExtrinsicIntervalSpec(
                    grid[i], avail, dC, fD, cC, fC,
                    payAt, ValueTimingKind.UtcPaymentDay,
                    payAt, ValueTimingKind.UtcPaymentDay,
                    payAt, ValueTimingKind.UtcPaymentDay));
                var (cMw, dMw) = suppliedFn?.Invoke(i) ?? ("0", "0");
                supplied.Add(new BatteryDispatchInterval(grid[i], Mw(cMw), Mw(dMw), avail, BatteryChargingOrigin.Grid));
            }
            var opening = new BatteryState(grid[0].Start, ExactMwh(openingSoc), ExactMwh(openingThroughput));
            return (specs.MoveToImmutable(), supplied.MoveToImmutable(), opening);
        }

        public VolatilityInput MakeVol(CurveKey curve, DateOnly month, string vol, SurfaceSliceTransport? transport = null)
        {
            static string CanonVol(string text) =>
                SignedRatio.TryParse(text, out var r) ? r.Format(30, MidpointRounding.ToEven) : text;
            var target = CurveVolatilityTermStructures.TargetId(Fixture.Revision.CatalogId, Fixture.Revision.RevisionId, curve.Code);
            return new VolatilityInput(Guid.NewGuid(), CanonVol(vol), VolatilityInput.Annualized)
            {
                SurfaceId = target,
                BucketMonth = month,
                SourceKind = transport is null ? VolatilityInput.CurveTermStructureSource : VolatilityInput.SurfaceAtmForwardSource,
                Transport = transport
            };
        }

        public BatteryExtrinsicMarks SingleCurveMarks(string janVol, string? febVol = null)
        {
            var vols = ImmutableArray.CreateBuilder<BatteryMonthlyVolatilityMark>();
            vols.Add(new(PrimaryCurve, JanMonth, MakeVol(PrimaryCurve, JanMonth, janVol)));
            if (febVol is not null)
                vols.Add(new(PrimaryCurve, FebMonth, MakeVol(PrimaryCurve, FebMonth, febVol)));
            return new BatteryExtrinsicMarks(vols.ToImmutable(), [], ExerciseMarks.HeldLogReturn);
        }

        public BatteryExtrinsicMarks DualCurveMarks(string primaryVol, string secondaryVol, string corr, string? primaryFebVol = null, string? secondaryFebVol = null, string? febCorr = null)
        {
            var vols = ImmutableArray.CreateBuilder<BatteryMonthlyVolatilityMark>();
            vols.Add(new(PrimaryCurve, JanMonth, MakeVol(PrimaryCurve, JanMonth, primaryVol)));
            vols.Add(new(SecondaryCurve, JanMonth, MakeVol(SecondaryCurve, JanMonth, secondaryVol)));
            var (c1, c2) = BatteryExtrinsicSide.CanonicalPair(PrimaryCurve, SecondaryCurve);
            var corrs = ImmutableArray.CreateBuilder<BatteryCrossCurveCorrelationMark>();
            corrs.Add(new(c1, c2, JanMonth, corr, Guid.NewGuid()));
            if (primaryFebVol is not null)
            {
                vols.Add(new(PrimaryCurve, FebMonth, MakeVol(PrimaryCurve, FebMonth, primaryFebVol)));
                vols.Add(new(SecondaryCurve, FebMonth, MakeVol(SecondaryCurve, FebMonth, secondaryFebVol ?? secondaryVol)));
                corrs.Add(new(c1, c2, FebMonth, febCorr ?? corr, Guid.NewGuid()));
            }
            return new BatteryExtrinsicMarks(vols.ToImmutable(), corrs.ToImmutable(), ExerciseMarks.HeldLogReturn);
        }

        public BatteryExtrinsicEvaluation Evaluate(BatteryExtrinsicInstrument instrument)
        {
            var build = Model.Build(Snapshot, instrument.Dependencies);
            var disc = new ExplicitDiscounting(D("1"), DiscountFactorSource.Undiscounted);
            return instrument.EvaluateDetail(build, disc);
        }
    }

    /// <summary>Supplies one composed extrinsic battery storage contract to the shared Instrument schedule contract check.</summary>
    internal static void InspectSchedules(Action<SidedInstrument, SideValuationContext> inspect)
    {
        var env = BatteryEnv.Create("45");
        var res = env.BuildResource(maxChargeMw: "10", maxDischargeMw: "10", minSocMwh: "0", maxSocMwh: "20", etaC: "0.95", etaD: "0.95");
        var (specs, supplied, opening) = env.BuildHorizon(6, openingSoc: "10");
        var term = new BatteryTerminalConstraint(env.Mwh("5"), env.Mwh("15"));
        var thr = new BatteryThroughputConstraint(BatteryThroughputPolicy.GridChargePlusDischarge, env.Mwh("40"));
        var marks = env.SingleCurveMarks("0.55");
        var deg = BatteryDegradationPolicy.Linear(D("5"), BatteryDegradationPolicy.BasisGridThroughput, BatteryDegradationPolicy.ValuationDeductFromPv);
        var policy = BatteryExtrinsicPolicy.ForOneFactorOuLattice(new(D("3.5"), 9, 5, deg));
        var instrument = BatteryExtrinsicInstrument.Compose(
            Guid.NewGuid(), res, opening, term, thr, supplied, env.RightSpec,
            env.EnergyQuote, env.EnergyQuote, D("0.5"), specs, [], policy, marks);
        var setup = new ValuationSetup(
            ValuationMeasure.PresentValue,
            ImmutableDictionary<Guid, FuturesMarketBinding>.Empty,
            new ExplicitDiscounting(D("1"), DiscountFactorSource.Undiscounted));
        var portfolio = ValuationPortfolio.FromTrades(
            [new Trade(Guid.NewGuid(), Guid.NewGuid(), [new TradeInstrument(Guid.NewGuid(), instrument, instrument.UnitQuantity)])],
            setup);
        var prepared = RiskEngine.Prepare(env.Model, env.Snapshot, [portfolio]);
        inspect(instrument, new UnitValuationContext(env.Snapshot, setup, prepared.Market.Pricing, prepared.Contracts[0][0]).SideContext());
    }

    private static void ZeroVolatilityCollapseAndSuppliedPlan()
    {
        // Primary peak price = $75/MWh, Secondary off-peak price = $25/MWh!
        // Battery charges off-peak (intervals 0..3), discharges peak (intervals 4..7).
        // Supplied plan idles (PV = 0), while deterministic Bellman intrinsic captures strong spread!
        var env = BatteryEnv.Create("75", secondaryJanPrice: "25");
        var res = env.BuildResource(maxChargeMw: "10", maxDischargeMw: "10", minSocMwh: "0", maxSocMwh: "20", etaC: "0.90", etaD: "0.90");
        var (specs, supplied, opening) = env.BuildHorizon(8, openingSoc: "0",
            pricingFn: i => i < 4
                ? (env.SecondaryJan, null, env.SecondaryJan, null)
                : (env.PrimaryJan, null, env.PrimaryJan, null));
        var term = new BatteryTerminalConstraint(env.Mwh("0"), env.Mwh("0"));
        var thr = new BatteryThroughputConstraint(BatteryThroughputPolicy.Uncapped, null);
        var marksDualZero = env.DualCurveMarks("0", "0", "1");

        var deg = BatteryDegradationPolicy.NoDegradation();
        var p1 = BatteryExtrinsicPolicy.ForOneFactorOuLattice(new(D("4.0"), 11, 1, deg));
        var p2 = BatteryExtrinsicPolicy.ForTwoFactorLsmc(new(D("8.0"), D("1.0"), D("0.7"), D("0.3"), D("0.2"), 11, 1, 256, 42, 2, deg));
        var p3 = BatteryExtrinsicPolicy.ForRollingIntrinsicSpread(new(11, 1, BatteryRollingIntrinsicSpreadParameters.BachelierNormal, D("0.15"), BatteryRollingIntrinsicSpreadParameters.IntradayGreedyEnvelope, deg));
        var p3Kirk = BatteryExtrinsicPolicy.ForRollingIntrinsicSpread(new(11, 1, BatteryRollingIntrinsicSpreadParameters.KirkLognormal, D("0.15"), BatteryRollingIntrinsicSpreadParameters.IntradayGreedyEnvelope, deg));

        BatteryExtrinsicEvaluation Eval(BatteryExtrinsicPolicy pol) => env.Evaluate(
            BatteryExtrinsicInstrument.Compose(
                Guid.NewGuid(), res, opening, term, thr, supplied, env.RightSpec,
                env.EnergyQuote, env.EnergyQuote, D("1.0"), specs, [], pol, marksDualZero));

        var d1 = Eval(p1);
        var d2 = Eval(p2);
        var d3 = Eval(p3);
        var d3k = Eval(p3Kirk);

        // Exact analytical arbitrage: store 20 MWh inside battery -> grid charge = 20 / 0.90 MWh, grid discharge = 20 * 0.90 = 18 MWh.
        // Variable throughput cost = $1/MWh * (20/0.9 + 18).
        // Exact PV = 75 * 18 - 25 * (20 / 0.9) - 1 * (20 / 0.9 + 18) = 1350 - 555.5555555556 - 40.2222222222 = 754.2222222222.
        var expectedIntrinsic = 75.0 * 18.0 - 25.0 * (20.0 / 0.9) - 1.0 * (20.0 / 0.9 + 18.0);
        Near(0.0, ToDouble(d1.SuppliedPlanPresentValue), 1e-9, "idle supplied plan PV");
        Near(expectedIntrinsic, ToDouble(d1.IntrinsicPresentValue), 1e-6, "exact Bellman intrinsic PV");
        Equal(d1.TotalPresentValue, d1.IntrinsicPresentValue, "1F zero-vol total == intrinsic");
        Equal(d2.TotalPresentValue, d2.IntrinsicPresentValue, "2F LSMC zero-vol total == intrinsic");
        Equal(d3.TotalPresentValue, d3.IntrinsicPresentValue, "Rolling Bachelier zero-vol total == intrinsic");
        Equal(d3k.TotalPresentValue, d3k.IntrinsicPresentValue, "Rolling Kirk zero-vol total == intrinsic");
        Near(0.0, ToDouble(d1.ExtrinsicValue), 1e-9, "1F zero-vol extrinsic == 0");
        Near(0.0, ToDouble(d2.ExtrinsicValue), 1e-9, "2F LSMC zero-vol extrinsic == 0");
        Near(0.0, ToDouble(d3.ExtrinsicValue), 1e-9, "Rolling zero-vol extrinsic == 0");
    }

    private static void EfficiencyThresholdAndNegativeRealizedPrices()
    {
        // Round-trip efficiency threshold: eta_c = 0.90, eta_d = 0.90 => eta_c * eta_d = 0.81.
        // Charge at $40, discharge at $46 => 46 * 0.81 = 37.26 < 40 => MUST IDLE at sigma = 0!
        var idleEnv = BatteryEnv.Create("46", secondaryJanPrice: "40");
        var res = idleEnv.BuildResource(maxChargeMw: "10", maxDischargeMw: "10", minSocMwh: "0", maxSocMwh: "10", etaC: "0.90", etaD: "0.90");
        var (specs, supplied, opening) = idleEnv.BuildHorizon(2, openingSoc: "0",
            pricingFn: i => i == 0
                ? (idleEnv.SecondaryJan, null, idleEnv.SecondaryJan, null)
                : (idleEnv.PrimaryJan, null, idleEnv.PrimaryJan, null));
        var term = new BatteryTerminalConstraint(idleEnv.Mwh("0"), idleEnv.Mwh("0"));
        var thr = new BatteryThroughputConstraint(BatteryThroughputPolicy.Uncapped, null);
        var zeroMarks = idleEnv.DualCurveMarks("0", "0", "1");
        var deg = BatteryDegradationPolicy.NoDegradation();

        foreach (var pol in new[]
        {
            BatteryExtrinsicPolicy.ForOneFactorOuLattice(new(D("3.0"), 9, 1, deg)),
            BatteryExtrinsicPolicy.ForTwoFactorLsmc(new(D("6.0"), D("1.0"), D("0.7"), D("0.3"), D("0.2"), 9, 1, 256, 11, 2, deg)),
            BatteryExtrinsicPolicy.ForRollingIntrinsicSpread(new(9, 1, BatteryRollingIntrinsicSpreadParameters.BachelierNormal, D("0.1"), BatteryRollingIntrinsicSpreadParameters.IntradayGreedyEnvelope, deg))
        })
        {
            var r = idleEnv.Evaluate(BatteryExtrinsicInstrument.Compose(
                Guid.NewGuid(), res, opening, term, thr, supplied, idleEnv.RightSpec,
                idleEnv.EnergyQuote, idleEnv.EnergyQuote, default, specs, [], pol, zeroMarks));
            Near(0.0, ToDouble(r.TotalPresentValue), 1e-9, $"{pol.Model} below-RTE threshold PV == 0");
            Near(0.0, ToDouble(r.ExpectedTotalChargeMwh), 1e-9, $"{pol.Model} below-RTE threshold charge == 0");
            Near(0.0, ToDouble(r.ExpectedTotalDischargeMwh), 1e-9, $"{pol.Model} below-RTE threshold discharge == 0");
        }

        // Negative realized power price arbitrage under 1F Arithmetic OU Lattice DP:
        // 1) Positive flat forward $12/MWh with high vol 1.80 -> arithmetic OU realizes negative spot prices
        //    (curtailment charging revenue!), generating positive extrinsic value (> $2.0) even with 0.81 RTE!
        var negRealEnv = BatteryEnv.Create("12");
        var negRes = negRealEnv.BuildResource(maxChargeMw: "10", maxDischargeMw: "10", minSocMwh: "0", maxSocMwh: "10", etaC: "0.90", etaD: "0.90");
        var (nSpecs, nSupplied, nOpening) = negRealEnv.BuildHorizon(8, openingSoc: "0");
        var highVolMarks = negRealEnv.SingleCurveMarks("1.80");
        var ouRes = negRealEnv.Evaluate(BatteryExtrinsicInstrument.Compose(
            Guid.NewGuid(), negRes, nOpening,
            new BatteryTerminalConstraint(negRealEnv.Mwh("0"), negRealEnv.Mwh("10")),
            thr, nSupplied, negRealEnv.RightSpec, negRealEnv.EnergyQuote, negRealEnv.EnergyQuote, default,
            nSpecs, [], BatteryExtrinsicPolicy.ForOneFactorOuLattice(new(D("12.0"), 11, 1, deg)), highVolMarks));
        Near(0.0, ToDouble(ouRes.IntrinsicPresentValue), 1e-9, "flat forward intrinsic == 0");
        if (ToDouble(ouRes.ExtrinsicValue) <= 2.0)
            throw new Exception($"Expected positive 1F OU negative-price curtailment arbitrage (> $2), got extrinsic={ouRes.ExtrinsicValue}.");

        // 2) Exact closed-form negative-price curtailment oracle: 1-interval battery with fixed discharge=$0,
        //    floating charge F=$5, sigma=2.50, eta_c=1, E_open=0, E_term=[0,10].
        //    Payoff = 10 * max(-P_charge, 0) = Bachelier put at strike K=0!
        var negPutEnv = BatteryEnv.Create("5");
        var negPutRes = negPutEnv.BuildResource(maxChargeMw: "10", maxDischargeMw: "10", minSocMwh: "0", maxSocMwh: "10", etaC: "1", etaD: "1");
        var (npSpecs, npSup, npOpen) = negPutEnv.BuildHorizon(1, openingSoc: "0",
            pricingFn: _ => ((CurveRequest?)null, (ExactDecimal?)D("0"), negPutEnv.PrimaryJan, (ExactDecimal?)null));
        var tNp = (npSpecs[0].Interval.Start - BaseAt).Ticks / (365.0 * TimeSpan.TicksPerDay);
        var sigNp = 2.50 * 5.0 * Math.Sqrt(tNp);
        var dNp = -5.0 / sigNp;
        var bachelierZeroPutOracle = 10.0 * (sigNp * NormalPdf(dNp) - 5.0 * NormalCdf(dNp));
        var npEval = negPutEnv.Evaluate(BatteryExtrinsicInstrument.Compose(
            Guid.NewGuid(), negPutRes, npOpen,
            new BatteryTerminalConstraint(negPutEnv.Mwh("0"), negPutEnv.Mwh("10")),
            thr, npSup, negPutEnv.RightSpec, negPutEnv.EnergyQuote, negPutEnv.EnergyQuote, default,
            npSpecs, [], BatteryExtrinsicPolicy.ForOneFactorOuLattice(new(D("4.0"), 5, 1, deg)), negPutEnv.SingleCurveMarks("2.50")));
        Near(bachelierZeroPutOracle, ToDouble(npEval.TotalPresentValue), bachelierZeroPutOracle * 0.01, "1F OU exact negative-price Bachelier put (K=0) oracle");

        // Non-positive forward prices MUST be refused across ALL THREE models under curve_marks_log_return_held_v1!
        foreach (var badPrice in new[] { "0", "-10" })
        {
            var badEnv = BatteryEnv.Create(badPrice);
            var badRes = badEnv.BuildResource();
            var (bSpecs, bSupplied, bOpening) = badEnv.BuildHorizon(4);
            var bTerm = new BatteryTerminalConstraint(badEnv.Mwh("0"), badEnv.Mwh("20"));
            var bMarks = badEnv.SingleCurveMarks("0.50");
            foreach (var pol in new[]
            {
                BatteryExtrinsicPolicy.ForOneFactorOuLattice(new(D("4.0"), 7, 1, deg)),
                BatteryExtrinsicPolicy.ForTwoFactorLsmc(new(D("6.0"), D("1.0"), D("0.7"), D("0.3"), D("0.2"), 7, 1, 128, 7, 2, deg)),
                BatteryExtrinsicPolicy.ForRollingIntrinsicSpread(new(7, 1, BatteryRollingIntrinsicSpreadParameters.BachelierNormal, D("0.1"), BatteryRollingIntrinsicSpreadParameters.IntradayGreedyEnvelope, deg)),
                BatteryExtrinsicPolicy.ForRollingIntrinsicSpread(new(7, 1, BatteryRollingIntrinsicSpreadParameters.KirkLognormal, D("0.1"), BatteryRollingIntrinsicSpreadParameters.IntradayGreedyEnvelope, deg))
            })
            {
                Reject("battery_extrinsic_price", () => badEnv.Evaluate(BatteryExtrinsicInstrument.Compose(
                    Guid.NewGuid(), badRes, bOpening, bTerm, thr, bSupplied, badEnv.RightSpec,
                    badEnv.EnergyQuote, badEnv.EnergyQuote, default, bSpecs, [], pol, bMarks)));
            }
        }
    }

    private static void AnalyticalSpreadAndOuOracles()
    {
        // 1) Exact 2-interval 1F Arithmetic OU analytical oracles:
        //    Battery: 10 MW / 10 MWh, eta_c = eta_d = 1, E_open = 0, E_term = [0, 0], flat F_0 = F_1 = $40/MWh, sigma_rel = 0.60.
        //    Forward-calibrated OU std devs: W_t = sigma_rel * F * sqrt(T_t), with standardized correlation
        //    c_lead = exp(-alpha * dt) * sqrt(OuVar(alpha, T_0) / OuVar(alpha, T_1)).
        //    (a) At alpha = 0 (pure Brownian motion): c_lead = sqrt(T_0 / T_1) => c_lead * W_1 == W_0 => exact martingale (E[P_1 - P_0 | P_0] == 0, PV == 0)!
        //    (b) At alpha = 25/yr: E[P_1 - P_0 | z_0] = -(W_0 - c_lead * W_1) * z_0 => exact Bachelier closed form:
        //        V_exact = 10 * (W_0 - c_lead * W_1) * phi(0)!
        var ouEnv = BatteryEnv.Create("40");
        var unitRes = ouEnv.BuildResource(maxChargeMw: "10", maxDischargeMw: "10", minSocMwh: "0", maxSocMwh: "10", etaC: "1", etaD: "1");
        var (ouSpecs, ouSupplied, ouOpen) = ouEnv.BuildHorizon(2, openingSoc: "0");
        var termZero = new BatteryTerminalConstraint(ouEnv.Mwh("0"), ouEnv.Mwh("0"));
        var thr = new BatteryThroughputConstraint(BatteryThroughputPolicy.Uncapped, null);
        var deg = BatteryDegradationPolicy.NoDegradation();
        var ouMarks = ouEnv.SingleCurveMarks("0.60");
        var t0 = (ouSpecs[0].Interval.Start - BaseAt).Ticks / (365.0 * TimeSpan.TicksPerDay);
        var t1 = (ouSpecs[1].Interval.Start - BaseAt).Ticks / (365.0 * TimeSpan.TicksPerDay);
        var dt = t1 - t0;

        // (a) alpha = 0 martingale parity:
        var ouMartingale = ouEnv.Evaluate(BatteryExtrinsicInstrument.Compose(
            Guid.NewGuid(), unitRes, ouOpen, termZero, thr, ouSupplied, ouEnv.RightSpec,
            ouEnv.EnergyQuote, ouEnv.EnergyQuote, default, ouSpecs, [],
            BatteryExtrinsicPolicy.ForOneFactorOuLattice(new(D("0"), 5, 1, deg)), ouMarks));
        Near(0.0, ToDouble(ouMartingale.TotalPresentValue), 1e-6, "2-interval 1F OU alpha=0 martingale PV == 0");

        // (b) alpha = 25/yr exact forward-calibrated OU mean-reversion oracle:
        var alpha = 25.0;
        var v0 = (1.0 - Math.Exp(-2.0 * alpha * t0)) / (2.0 * alpha);
        var v1 = (1.0 - Math.Exp(-2.0 * alpha * t1)) / (2.0 * alpha);
        var cLead = Math.Exp(-alpha * dt) * Math.Sqrt(v0 / v1);
        var w0 = 0.60 * 40.0 * Math.Sqrt(t0);
        var w1 = 0.60 * 40.0 * Math.Sqrt(t1);
        var expectedOuPv = 10.0 * (w0 - cLead * w1) * NormalPdf(0.0);

        var ouInst = BatteryExtrinsicInstrument.Compose(
            Guid.NewGuid(), unitRes, ouOpen, termZero, thr, ouSupplied, ouEnv.RightSpec,
            ouEnv.EnergyQuote, ouEnv.EnergyQuote, default, ouSpecs, [],
            BatteryExtrinsicPolicy.ForOneFactorOuLattice(new(D("25"), 5, 1, deg)), ouMarks);
        var ouEval = ouEnv.Evaluate(ouInst);
        // 64-node Gaussian midpoint quadrature matches the analytical OU mean-reversion oracle to < 0.25%!
        Near(expectedOuPv, ToDouble(ouEval.TotalPresentValue), expectedOuPv * 0.0025, "2-interval 1F OU exact mean-reversion oracle");

        // 2) Exact 2-interval Rolling Intrinsic Spread Option oracles (Bachelier Normal & Kirk/Margrabe Lognormal + ATM Gamma):
        //    Interval 0 priced on SecondaryJan ($40, vol 0.35), Interval 1 priced on PrimaryJan ($40, vol 0.45), rho_cd = 0.30, decay lambda = 0!
        //    Because E_open = 0 and E_term = [0, 0], only one 10 MWh arbitrage leg (charge t=0 -> discharge t=1) fits inside the envelope.
        var spEnv = BatteryEnv.Create("40", secondaryJanPrice: "40");
        var spRes = spEnv.BuildResource(maxChargeMw: "10", maxDischargeMw: "10", minSocMwh: "0", maxSocMwh: "10", etaC: "1", etaD: "1");
        var (spSpecs, spSupplied, spOpen) = spEnv.BuildHorizon(2, openingSoc: "0",
            pricingFn: i => i == 0
                ? (spEnv.SecondaryJan, null, spEnv.SecondaryJan, null)
                : (spEnv.PrimaryJan, null, spEnv.PrimaryJan, null));
        var spMarks = spEnv.DualCurveMarks("0.45", "0.35", "0.30");
        var tSp = (spSpecs[0].Interval.Start - BaseAt).Ticks / (365.0 * TimeSpan.TicksPerDay);
        var sigD = 0.45;
        var sigC = 0.35;
        var rho = 0.30;
        var sigSpreadRel = Math.Sqrt(sigD * sigD + sigC * sigC - 2.0 * rho * sigD * sigC);
        var bachelierOracle = 10.0 * (40.0 * sigSpreadRel * Math.Sqrt(tSp)) * NormalPdf(0.0);
        var volT = sigSpreadRel * Math.Sqrt(tSp);
        var margrabeOracle = 10.0 * (40.0 * NormalCdf(0.5 * volT) - 40.0 * NormalCdf(-0.5 * volT));
        var margrabeGammaOracle = 10.0 * NormalPdf(0.5 * volT) / (40.0 * volT);

        var spTermZero = new BatteryTerminalConstraint(spEnv.Mwh("0"), spEnv.Mwh("0"));
        var rollBach = BatteryExtrinsicInstrument.Compose(
            Guid.NewGuid(), spRes, spOpen, spTermZero, thr, spSupplied, spEnv.RightSpec,
            spEnv.EnergyQuote, spEnv.EnergyQuote, default, spSpecs, [],
            BatteryExtrinsicPolicy.ForRollingIntrinsicSpread(new(5, 1, BatteryRollingIntrinsicSpreadParameters.BachelierNormal, D("0"), BatteryRollingIntrinsicSpreadParameters.IntradayGreedyEnvelope, deg)), spMarks);
        var rollKirk = BatteryExtrinsicInstrument.Compose(
            Guid.NewGuid(), spRes, spOpen, spTermZero, thr, spSupplied, spEnv.RightSpec,
            spEnv.EnergyQuote, spEnv.EnergyQuote, default, spSpecs, [],
            BatteryExtrinsicPolicy.ForRollingIntrinsicSpread(new(5, 1, BatteryRollingIntrinsicSpreadParameters.KirkLognormal, D("0"), BatteryRollingIntrinsicSpreadParameters.IntradayGreedyEnvelope, deg)), spMarks);

        var rbEval = spEnv.Evaluate(rollBach);
        var rkEval = spEnv.Evaluate(rollKirk);
        Near(bachelierOracle, ToDouble(rbEval.TotalPresentValue), 1e-4, "Rolling Bachelier exact spread-option oracle");
        Near(margrabeOracle, ToDouble(rkEval.TotalPresentValue), 1e-4, "Rolling Kirk exact Margrabe spread-option oracle");
        Equal(1, rbEval.SpreadBasket.Length, "Rolling basket has exactly 1 replicating spread leg");
        Equal(false, rbEval.SpreadBasket[0].IsReverseCycle, "Forward cycle leg");
        Near(10.0, ToDouble(rbEval.SpreadBasket[0].InternalEnergyMwh), 1e-9, "Leg volume matches 10 MWh battery envelope");

        // A symmetric at-the-money spread exercises half the time, even when the intrinsic plan is idle.
        Near(5, ToDouble(rbEval.ExpectedTotalChargeMwh), 1e-6, "Expected charge for a 10 MWh at-the-money spread");
        Near(5, ToDouble(rbEval.ExpectedTotalDischargeMwh), 1e-6, "Expected discharge for the paired leg");
        Near(10, ToDouble(rbEval.ExpectedTotalThroughputMwh), 1e-6, "Both grid transfers count toward throughput");
        Near(5, ToDouble(rbEval.ExpectedIntervals[0].ExpectedClosingSocMwh), 1e-6, "Expected stored energy after charging");
        Near(5, ToDouble(rbEval.ExpectedIntervals[1].ExpectedOpeningSocMwh), 1e-6, "Expected energy carries into discharge");
        Near(0, ToDouble(rbEval.ExpectedClosingSocMwh), 1e-6, "The pair preserves terminal energy");

        // Analytical ATM Discharge Gamma parity via RiskEngine on Rolling Kirk:
        var build = spEnv.Model.Build(spEnv.Snapshot, rollKirk.Dependencies);
        var disc = new ExplicitDiscounting(D("1"), DiscountFactorSource.Undiscounted);
        var setup = new ValuationSetup(ValuationMeasure.PresentValue, ImmutableDictionary<Guid, FuturesMarketBinding>.Empty, disc);
        var port = ValuationPortfolio.FromTrades([new Trade(Guid.NewGuid(), Guid.NewGuid(), [new TradeInstrument(Guid.NewGuid(), rollKirk, rollKirk.UnitQuantity)])], setup);
        var prep = RiskEngine.PrepareConnected(build.Connected, build.PricingBindings, [port], build, CancellationToken.None);
        var unit = PriceUnit.FromQuote(spEnv.EnergyQuote);
        var bump = new ConnectedRiskBump(CurveShockCoordinate.MarketQuote, new ParallelCurveTarget(spEnv.PrimaryCurve), unit, D("0.25"), ConnectedRiskBump.Convention);
        var gamma = ToDouble(RiskEngine.CalculateExact(prep, [bump], [], RiskEngine.ExactNumericalPolicy, detail: RiskDetail.Holdings)
            .Groups.Single().Factors[0].Totals.Single().Values.Gamma.Value);
        Near(margrabeGammaOracle, gamma, margrabeGammaOracle * 0.01, "Rolling Kirk ATM Discharge Gamma vs Margrabe oracle");
    }

    private static void PhysicalConstraintsAndIntervalGranularity()
    {
        // Multi-cycle 8-interval day with 2 charge/discharge swings ($20 -> $80 -> $20 -> $80):
        // Verify hard cumulative throughput cap monotonically reduces throughput & PV, availability outage forces 0 MW,
        // and terminal SoC constraint [8, 12] MWh is honored across ALL THREE models!
        var env = BatteryEnv.Create("80", secondaryJanPrice: "20");
        var res = env.BuildResource(maxChargeMw: "10", maxDischargeMw: "10", minSocMwh: "0", maxSocMwh: "20", etaC: "0.90", etaD: "0.90");
        var (specs, supplied, opening) = env.BuildHorizon(8, openingSoc: "10",
            availableFn: i => i == 3 ? "0" : (i == 4 ? "0.5" : "1"),
            pricingFn: i => (i is 0 or 1 or 4 or 5)
                ? (env.SecondaryJan, null, env.SecondaryJan, null)
                : (env.PrimaryJan, null, env.PrimaryJan, null));
        var term = new BatteryTerminalConstraint(env.Mwh("8"), env.Mwh("12"));
        var uncapped = new BatteryThroughputConstraint(BatteryThroughputPolicy.Uncapped, null);
        var capped = new BatteryThroughputConstraint(BatteryThroughputPolicy.GridChargePlusDischarge, env.Mwh("25"));
        var marks = env.DualCurveMarks("0.45", "0.35", "0.30");
        var marks1F = env.DualCurveMarks("0.45", "0.45", "1");
        var deg = BatteryDegradationPolicy.NoDegradation();

        var pairs = new[]
        {
            (
                BatteryExtrinsicPolicy.ForOneFactorOuLattice(new(D("6.0"), 11, 1, deg)),
                BatteryExtrinsicPolicy.ForOneFactorOuLattice(new(D("6.0"), 11, 9, deg)),
                marks1F
            ),
            (
                BatteryExtrinsicPolicy.ForTwoFactorLsmc(new(D("10.0"), D("1.5"), D("0.7"), D("0.3"), D("0.2"), 11, 1, 512, 101, 2, deg)),
                BatteryExtrinsicPolicy.ForTwoFactorLsmc(new(D("10.0"), D("1.5"), D("0.7"), D("0.3"), D("0.2"), 11, 9, 512, 101, 2, deg)),
                marks
            ),
            (
                BatteryExtrinsicPolicy.ForRollingIntrinsicSpread(new(11, 1, BatteryRollingIntrinsicSpreadParameters.BachelierNormal, D("0.1"), BatteryRollingIntrinsicSpreadParameters.IntradayGreedyEnvelope, deg)),
                BatteryExtrinsicPolicy.ForRollingIntrinsicSpread(new(11, 9, BatteryRollingIntrinsicSpreadParameters.BachelierNormal, D("0.1"), BatteryRollingIntrinsicSpreadParameters.IntradayGreedyEnvelope, deg)),
                marks
            )
        };

        foreach (var (polUncap, polCap, m) in pairs)
        {
            var rUncap = env.Evaluate(BatteryExtrinsicInstrument.Compose(
                Guid.NewGuid(), res, opening, term, uncapped, supplied, env.RightSpec,
                env.EnergyQuote, env.EnergyQuote, default, specs, [], polUncap, m));
            var rCap = env.Evaluate(BatteryExtrinsicInstrument.Compose(
                Guid.NewGuid(), res, opening, term, capped, supplied, env.RightSpec,
                env.EnergyQuote, env.EnergyQuote, default, specs, [], polCap, m));

            if (ToDouble(rCap.TotalPresentValue) >= ToDouble(rUncap.TotalPresentValue))
                throw new Exception($"{polCap.Model} binding throughput cap (25 MWh) must reduce PV: capped={rCap.TotalPresentValue}, uncapped={rUncap.TotalPresentValue}.");
            if (ToDouble(rCap.ExpectedTotalThroughputMwh) > 25.0 + 1e-6)
                throw new Exception($"{polCap.Model} expected throughput exceeded 25 MWh cap: {rCap.ExpectedTotalThroughputMwh}.");

            foreach (var r in new[] { rUncap, rCap })
            {
                var closeSoc = ToDouble(r.ExpectedClosingSocMwh);
                if (closeSoc < 8.0 - 1e-6 || closeSoc > 12.0 + 1e-6)
                    throw new Exception($"{polCap.Model} expected closing SoC {closeSoc} violated terminal bounds [8, 12].");
                // Outage interval 3 (AvailableFraction = 0) MUST have zero charge and discharge!
                Near(0.0, ToDouble(r.ExpectedIntervals[3].ExpectedChargeMw), 1e-9, $"{polCap.Model} outage charge MW");
                Near(0.0, ToDouble(r.ExpectedIntervals[3].ExpectedDischargeMw), 1e-9, $"{polCap.Model} outage discharge MW");
                // Derated interval 4 (AvailableFraction = 0.5 -> max 5 MW):
                if (ToDouble(r.ExpectedIntervals[4].ExpectedChargeMw) > 5.0 + 1e-6 ||
                    ToDouble(r.ExpectedIntervals[4].ExpectedDischargeMw) > 5.0 + 1e-6)
                    throw new Exception($"{polCap.Model} derated interval 4 exceeded 5 MW limit.");
            }
        }

        // Verify 15-minute sub-hourly interval granularity works cleanly (4 intervals = 1 hour -> 2.5 MWh per 15m at 10 MW):
        var res15 = env.BuildResource(maxChargeMw: "10", maxDischargeMw: "10", minSocMwh: "0", maxSocMwh: "10", etaC: "1", etaD: "1", intervalMinutes: 15);
        var (specs15, sup15, open15) = env.BuildHorizon(8, intervalMinutes: 15, openingSoc: "0",
            pricingFn: i => i < 4
                ? (env.SecondaryJan, null, env.SecondaryJan, null)
                : (env.PrimaryJan, null, env.PrimaryJan, null));
        var r15 = env.Evaluate(BatteryExtrinsicInstrument.Compose(
            Guid.NewGuid(), res15, open15, new BatteryTerminalConstraint(env.Mwh("0"), env.Mwh("0")),
            uncapped, sup15, env.RightSpec, env.EnergyQuote, env.EnergyQuote, default, specs15, [],
            BatteryExtrinsicPolicy.ForOneFactorOuLattice(new(D("5.0"), 9, 1, deg)), env.DualCurveMarks("0", "0", "1")));
        // 4 x 15-min intervals at 10 MW = 10 MWh charged at $20, discharged at $80 => $600!
        Near(600.0, ToDouble(r15.TotalPresentValue), 1e-6, "15-minute sub-hourly interval arbitrage PV");

        // ThroughputLevels mismatch refusal: uncapped requires throughputLevels == 1; capped requires >= 2!
        Reject("battery_extrinsic_policy", () => BatteryExtrinsicInstrument.Compose(
            Guid.NewGuid(), res, opening, term, uncapped, supplied, env.RightSpec,
            env.EnergyQuote, env.EnergyQuote, default, specs, [],
            BatteryExtrinsicPolicy.ForOneFactorOuLattice(new(D("5.0"), 9, 5, deg)), marks1F));
        Reject("battery_extrinsic_policy", () => BatteryExtrinsicInstrument.Compose(
            Guid.NewGuid(), res, opening, term, capped, supplied, env.RightSpec,
            env.EnergyQuote, env.EnergyQuote, default, specs, [],
            BatteryExtrinsicPolicy.ForOneFactorOuLattice(new(D("5.0"), 9, 1, deg)), marks1F));
    }

    private static void CyclingDegradationPolicies()
    {
        // Marginal spread: charge at $40, discharge at $55 with eta_c = eta_d = 1 -> gross spread = $15/MWh.
        // 1) none_v1: cycles full 10 MWh -> PV = $150, deg = $0.
        // 2) linear_throughput_v1 ($4/MWh, grid_charge_plus_discharge -> $8 per round-trip MWh):
        //    - deduct_from_pv: cycles 10 MWh (since $15 > $8), PV = $150 - $80 = $70, deg = $80!
        //    - dispatch_hurdle_only: identical dispatch (10 MWh), PV = $150 (contractual cash only!), deg = $80!
        // 3) linear_throughput_v1 ($10/MWh, grid_charge_plus_discharge -> $20/round-trip MWh > $15 spread):
        //    - BOTH deduct_from_pv and dispatch_hurdle_only suppress uneconomic cycling completely at sigma=0 (PV = $0, charge = 0)!
        var env = BatteryEnv.Create("55", secondaryJanPrice: "40");
        var res = env.BuildResource(maxChargeMw: "10", maxDischargeMw: "10", minSocMwh: "0", maxSocMwh: "10", etaC: "1", etaD: "1");
        var (specs, supplied, opening) = env.BuildHorizon(2, openingSoc: "0",
            pricingFn: i => i == 0
                ? (env.SecondaryJan, null, env.SecondaryJan, null)
                : (env.PrimaryJan, null, env.PrimaryJan, null));
        var term = new BatteryTerminalConstraint(env.Mwh("0"), env.Mwh("0"));
        var thr = new BatteryThroughputConstraint(BatteryThroughputPolicy.Uncapped, null);
        var zeroMarks = env.DualCurveMarks("0", "0", "1");
        var volMarks = env.DualCurveMarks("0.45", "0.35", "0.25");

        BatteryExtrinsicEvaluation Eval(BatteryDegradationPolicy deg, BatteryExtrinsicMarks marks, string model = BatteryExtrinsicPolicy.TwoFactorLsmcModel)
        {
            var pol = model switch
            {
                BatteryExtrinsicPolicy.OneFactorOuLatticeDp => BatteryExtrinsicPolicy.ForOneFactorOuLattice(new(D("5"), 7, 1, deg)),
                BatteryExtrinsicPolicy.RollingIntrinsicSpreadModel => BatteryExtrinsicPolicy.ForRollingIntrinsicSpread(new(7, 1, BatteryRollingIntrinsicSpreadParameters.BachelierNormal, D("0.1"), BatteryRollingIntrinsicSpreadParameters.IntradayGreedyEnvelope, deg)),
                _ => BatteryExtrinsicPolicy.ForTwoFactorLsmc(new(D("8"), D("1"), D("0.7"), D("0.3"), D("0.2"), 7, 1, 512, 77, 2, deg))
            };
            return env.Evaluate(BatteryExtrinsicInstrument.Compose(
                Guid.NewGuid(), res, opening, term, thr, supplied, env.RightSpec,
                env.EnergyQuote, env.EnergyQuote, default, specs, [], pol, marks));
        }

        var dNone = Eval(BatteryDegradationPolicy.NoDegradation(), zeroMarks);
        var dDeduct = Eval(BatteryDegradationPolicy.Linear(D("4"), BatteryDegradationPolicy.BasisGridThroughput, BatteryDegradationPolicy.ValuationDeductFromPv), zeroMarks);
        var dHurdle = Eval(BatteryDegradationPolicy.Linear(D("4"), BatteryDegradationPolicy.BasisGridThroughput, BatteryDegradationPolicy.ValuationDispatchHurdleOnly), zeroMarks);
        var dHighHurdle = Eval(BatteryDegradationPolicy.Linear(D("10"), BatteryDegradationPolicy.BasisGridThroughput, BatteryDegradationPolicy.ValuationDispatchHurdleOnly), zeroMarks);

        Near(150.0, ToDouble(dNone.TotalPresentValue), 1e-6, "none_v1 PV");
        Near(0.0, ToDouble(dNone.ExpectedDegradationCost), 1e-9, "none_v1 deg == 0");
        Near(70.0, ToDouble(dDeduct.TotalPresentValue), 1e-6, "deduct_from_pv PV = 150 - 80");
        Near(80.0, ToDouble(dDeduct.ExpectedDegradationCost), 1e-6, "deduct_from_pv deg = 80");
        Near(150.0, ToDouble(dHurdle.TotalPresentValue), 1e-6, "dispatch_hurdle_only preserves contractual cash PV = 150");
        Near(80.0, ToDouble(dHurdle.ExpectedDegradationCost), 1e-6, "dispatch_hurdle_only still reports expected wear = 80");
        Near(0.0, ToDouble(dHighHurdle.TotalPresentValue), 1e-6, "high hurdle suppresses uneconomic cycling completely");
        Near(0.0, ToDouble(dHighHurdle.ExpectedTotalChargeMwh), 1e-9, "high hurdle zero charge");

        // Verify all 3 wear bases on a 10 MWh round trip (charge = 10, discharge = 10, throughput = 20, FCE = 10 / 10 = 1.0):
        var dDisBasis = Eval(BatteryDegradationPolicy.Linear(D("6"), BatteryDegradationPolicy.BasisDischargedEnergy, BatteryDegradationPolicy.ValuationDeductFromPv), zeroMarks);
        var dFceBasis = Eval(BatteryDegradationPolicy.Linear(D("6"), BatteryDegradationPolicy.BasisFullCycleEquivalent, BatteryDegradationPolicy.ValuationDeductFromPv), zeroMarks);
        Near(60.0, ToDouble(dDisBasis.ExpectedDegradationCost), 1e-6, "discharged_energy basis: 6 * 10 MWh = 60");
        Near(60.0, ToDouble(dFceBasis.ExpectedDegradationCost), 1e-6, "full_cycle_equivalent basis: 6 * 10 MWh (1 FCE * 10 MWh) = 60");

        // Stochastic exact algebraic parity across ALL 3 models:
        // Under identical paths/lattice states, dispatch_hurdle_only executes the exact same dispatch as deduct_from_pv,
        // so hurdleOnly.TotalPV == deductFromPv.TotalPV + deductFromPv.ExpectedDegradationCost!
        foreach (var (model, m) in new[]
        {
            (BatteryExtrinsicPolicy.OneFactorOuLatticeDp, env.DualCurveMarks("0.45", "0.45", "1")),
            (BatteryExtrinsicPolicy.TwoFactorLsmcModel, volMarks),
            (BatteryExtrinsicPolicy.RollingIntrinsicSpreadModel, volMarks)
        })
        {
            var degDed = BatteryDegradationPolicy.Linear(D("3"), BatteryDegradationPolicy.BasisGridThroughput, BatteryDegradationPolicy.ValuationDeductFromPv);
            var degHurd = BatteryDegradationPolicy.Linear(D("3"), BatteryDegradationPolicy.BasisGridThroughput, BatteryDegradationPolicy.ValuationDispatchHurdleOnly);
            var rDed = Eval(degDed, m, model);
            var rHurd = Eval(degHurd, m, model);
            if (ToDouble(rDed.ExpectedDegradationCost) <= 0.0)
                throw new Exception($"{model} expected positive degradation cost under stochastic dispatch.");
            Near(ToDouble(rDed.ExpectedTotalChargeMwh), ToDouble(rHurd.ExpectedTotalChargeMwh), 1e-6, $"{model} deduct vs hurdle same charge dispatch");
            Near(ToDouble(rDed.TotalPresentValue) + ToDouble(rDed.ExpectedDegradationCost), ToDouble(rHurd.TotalPresentValue), 1e-5,
                $"{model} exact algebraic identity: hurdlePV == deductPV + expectedDegradation");
        }
    }

    private static void DualCurvesAndCorrelationMonotonicity()
    {
        var env = BatteryEnv.Create("45", secondaryJanPrice: "40");
        var res = env.BuildResource(maxChargeMw: "10", maxDischargeMw: "10", minSocMwh: "0", maxSocMwh: "20", etaC: "0.92", etaD: "0.92");
        var (specs, supplied, opening) = env.BuildHorizon(6, openingSoc: "10",
            pricingFn: _ => (env.PrimaryJan, null, env.SecondaryJan, null));
        var term = new BatteryTerminalConstraint(env.Mwh("5"), env.Mwh("15"));
        var thr = new BatteryThroughputConstraint(BatteryThroughputPolicy.Uncapped, null);
        var deg = BatteryDegradationPolicy.NoDegradation();

        // 1F OU Lattice DP MUST refuse distinct floating charge/discharge curves when rho_cd < 1!
        var dualLowCorr = env.DualCurveMarks("0.45", "0.35", "0.60");
        Reject("battery_extrinsic_correlation", () => env.Evaluate(BatteryExtrinsicInstrument.Compose(
            Guid.NewGuid(), res, opening, term, thr, supplied, env.RightSpec,
            env.EnergyQuote, env.EnergyQuote, default, specs, [],
            BatteryExtrinsicPolicy.ForOneFactorOuLattice(new(D("5"), 7, 1, deg)), dualLowCorr)));

        // And 1F OU Lattice DP succeeds when distinct floating curves are perfectly correlated (rho_cd == 1)!
        var dualPerfCorr = env.DualCurveMarks("0.45", "0.35", "1");
        var r1fPerf = env.Evaluate(BatteryExtrinsicInstrument.Compose(
            Guid.NewGuid(), res, opening, term, thr, supplied, env.RightSpec,
            env.EnergyQuote, env.EnergyQuote, default, specs, [],
            BatteryExtrinsicPolicy.ForOneFactorOuLattice(new(D("5"), 7, 1, deg)), dualPerfCorr));
        if (ToDouble(r1fPerf.ExtrinsicValue) < -1e-6)
            throw new Exception($"1F OU with rho_cd==1 must have nonnegative extrinsic, got {r1fPerf.ExtrinsicValue}.");

        // 2F LSMC and Rolling Intrinsic both support arbitrary rho_cd in [-1, 1] and PV decreases monotonically as rho increases!
        var rhos = new[] { "-0.8", "0.0", "0.8" };
        double prevLsmc = double.PositiveInfinity, prevRoll = double.PositiveInfinity;
        foreach (var rho in rhos)
        {
            var m = env.DualCurveMarks("0.45", "0.35", rho);
            var rLsmc = env.Evaluate(BatteryExtrinsicInstrument.Compose(
                Guid.NewGuid(), res, opening, term, thr, supplied, env.RightSpec,
                env.EnergyQuote, env.EnergyQuote, default, specs, [],
                BatteryExtrinsicPolicy.ForTwoFactorLsmc(new(D("8"), D("1.5"), D("0.7"), D("0.3"), D("0.2"), 9, 1, 1024, 555, 2, deg)), m));
            var rRoll = env.Evaluate(BatteryExtrinsicInstrument.Compose(
                Guid.NewGuid(), res, opening, term, thr, supplied, env.RightSpec,
                env.EnergyQuote, env.EnergyQuote, default, specs, [],
                BatteryExtrinsicPolicy.ForRollingIntrinsicSpread(new(9, 1, BatteryRollingIntrinsicSpreadParameters.BachelierNormal, D("0.05"), BatteryRollingIntrinsicSpreadParameters.IntradayGreedyEnvelope, deg)), m));
            var vLsmc = ToDouble(rLsmc.TotalPresentValue);
            var vRoll = ToDouble(rRoll.TotalPresentValue);
            if (vLsmc >= prevLsmc) throw new Exception($"2F LSMC PV must decrease as rho_cd increases: rho={rho}, v={vLsmc} >= prev={prevLsmc}.");
            if (vRoll >= prevRoll) throw new Exception($"Rolling Intrinsic PV must decrease as rho_cd increases: rho={rho}, v={vRoll} >= prev={prevRoll}.");
            prevLsmc = vLsmc;
            prevRoll = vRoll;
        }
    }

    private static void TwoFactorLsmcDeterminismAndConvergence()
    {
        // Compare 2F LSMC in the 1-factor limit (wS=1, wL=0, alphaS=15) against 1F OU Lattice DP (alpha=15)
        // on an 8-hour near-ATM peak/off-peak intraday battery arbitrage horizon ($38 off-peak -> $47 peak,
        // 81% RTE hurdle => 47*0.81 = $38.07 near ATM, rho=1 so 1F & 2F share exact same single-factor dynamics)!
        var env = BatteryEnv.Create("47", secondaryJanPrice: "38");
        var res = env.BuildResource(maxChargeMw: "10", maxDischargeMw: "10", minSocMwh: "0", maxSocMwh: "20", etaC: "0.90", etaD: "0.90");
        var (specs, supplied, opening) = env.BuildHorizon(8, openingSoc: "0",
            pricingFn: i => i < 4
                ? (env.SecondaryJan, null, env.SecondaryJan, null)
                : (env.PrimaryJan, null, env.PrimaryJan, null));
        var term = new BatteryTerminalConstraint(env.Mwh("0"), env.Mwh("0"));
        var thr = new BatteryThroughputConstraint(BatteryThroughputPolicy.Uncapped, null);
        var marks = env.DualCurveMarks("0.75", "0.25", "1");
        var deg = BatteryDegradationPolicy.NoDegradation();

        var dp = env.Evaluate(BatteryExtrinsicInstrument.Compose(
            Guid.NewGuid(), res, opening, term, thr, supplied, env.RightSpec,
            env.EnergyQuote, env.EnergyQuote, default, specs, [],
            BatteryExtrinsicPolicy.ForOneFactorOuLattice(new(D("15"), 9, 1, deg)), marks));

        var lsmcPol = BatteryExtrinsicPolicy.ForTwoFactorLsmc(new(D("15"), D("1"), D("1"), D("0"), D("0"), 9, 1, 2048, 20261209, 2, deg));
        var lsmc1 = env.Evaluate(BatteryExtrinsicInstrument.Compose(
            Guid.NewGuid(), res, opening, term, thr, supplied, env.RightSpec,
            env.EnergyQuote, env.EnergyQuote, default, specs, [], lsmcPol, marks));
        var lsmc2 = env.Evaluate(BatteryExtrinsicInstrument.Compose(
            Guid.NewGuid(), res, opening, term, thr, supplied, env.RightSpec,
            env.EnergyQuote, env.EnergyQuote, default, specs, [], lsmcPol, marks));

        Equal(lsmc1.TotalPresentValue, lsmc2.TotalPresentValue, "2F LSMC bit-exact seed repeatability");
        Equal(lsmc1.ExpectedTotalChargeMwh, lsmc2.ExpectedTotalChargeMwh, "2F LSMC bit-exact expected charge");
        Equal(lsmc1.ExpectedTotalDischargeMwh, lsmc2.ExpectedTotalDischargeMwh, "2F LSMC bit-exact expected discharge");

        var dpVal = ToDouble(dp.TotalPresentValue);
        var lsmcVal = ToDouble(lsmc1.TotalPresentValue);
        if (ToDouble(dp.ExtrinsicValue) <= 1.0 || ToDouble(lsmc1.ExtrinsicValue) <= 1.0)
            throw new Exception($"Expected strong positive extrinsic value in both 1F OU DP ({dp.ExtrinsicValue}) and 2F LSMC ({lsmc1.ExtrinsicValue}).");
        // In the exact 1-factor limit (wS=1, wL=0, rho=1), arithmetic 2F LSMC converges tightly to 1F OU Lattice DP!
        var relDiff = Math.Abs(lsmcVal - dpVal) / Math.Max(1.0, Math.Abs(dpVal));
        if (relDiff > 0.08)
            throw new Exception($"2F LSMC (1F limit) diverged from 1F OU Lattice DP: DP={dpVal:F2}, LSMC={lsmcVal:F2}, relDiff={relDiff:P2}.");

        // Verify linear basisOrder = 1 also executes cleanly and produces positive extrinsic value:
        var lsmcLin = env.Evaluate(BatteryExtrinsicInstrument.Compose(
            Guid.NewGuid(), res, opening, term, thr, supplied, env.RightSpec,
            env.EnergyQuote, env.EnergyQuote, default, specs, [],
            BatteryExtrinsicPolicy.ForTwoFactorLsmc(new(D("15"), D("1"), D("0.7"), D("0.3"), D("0.2"), 9, 1, 512, 20261209, 1, deg)), marks));
        if (ToDouble(lsmcLin.ExtrinsicValue) <= 1.0)
            throw new Exception($"Linear-basis 2F LSMC must capture positive extrinsic value, got {lsmcLin.ExtrinsicValue}.");
    }

    private static void SharedRiskEngineAndCompositionRefusals()
    {
        // Horizon spanning Jan 31 21:00 -> Feb 1 03:00 (6 hours across Jan + Feb months!)
        // to prove Euler-additive monthly bucket Vegas + ATM k=0 surface slice + Joint Vanna/Volga + Access Fee!
        var env = BatteryEnv.Create("48", primaryFebPrice: "52", secondaryJanPrice: "36", secondaryFebPrice: "38");
        var res = env.BuildResource(maxChargeMw: "10", maxDischargeMw: "10", minSocMwh: "0", maxSocMwh: "20", etaC: "0.90", etaD: "0.90");
        var (specs, supplied, opening) = env.BuildHorizon(6, startDay: new DateOnly(2041, 1, 31), startHourOffset: 21, openingSoc: "10",
            pricingFn: i =>
            {
                var isJan = i < 3;
                var dReq = isJan ? env.PrimaryJan : env.PrimaryFeb;
                var cReq = isJan ? env.SecondaryJan : env.SecondaryFeb;
                return (dReq, null, cReq, null);
            });
        var term = new BatteryTerminalConstraint(env.Mwh("5"), env.Mwh("15"));
        var thr = new BatteryThroughputConstraint(BatteryThroughputPolicy.Uncapped, null);
        var marks = env.DualCurveMarks("0.45", "0.35", "0.30", primaryFebVol: "0.50", secondaryFebVol: "0.40", febCorr: "0.30");
        var feePayAt = new DateTimeOffset(new DateOnly(2041, 3, 20).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc));
        ImmutableArray<BatteryFixedFeeItem> fees = [new("access_fee", D("-1"), D("250"), feePayAt, ValueTimingKind.UtcPaymentDay)];
        var deg = BatteryDegradationPolicy.Linear(D("1.5"), BatteryDegradationPolicy.BasisGridThroughput, BatteryDegradationPolicy.ValuationDeductFromPv);

        var inst = BatteryExtrinsicInstrument.Compose(
            Guid.NewGuid(), res, opening, term, thr, supplied, env.RightSpec,
            env.EnergyQuote, env.EnergyQuote, D("0.5"), specs, fees,
            BatteryExtrinsicPolicy.ForRollingIntrinsicSpread(new(9, 1, BatteryRollingIntrinsicSpreadParameters.BachelierNormal, D("0.1"), BatteryRollingIntrinsicSpreadParameters.IntradayGreedyEnvelope, deg)),
            marks);

        var build = env.Model.Build(env.Snapshot, inst.Dependencies);
        var disc = new ExplicitDiscounting(D("1"), DiscountFactorSource.Undiscounted);
        var detail = inst.EvaluateDetail(build, disc);
        Near(-250.0, ToDouble(detail.AccessFeePresentValue), 1e-9, "access fee PV");
        Near(ToDouble(detail.OperatingPresentValue) - 250.0, ToDouble(detail.TotalPresentValue), 1e-9, "total == operating + access fee");

        var setup = new ValuationSetup(ValuationMeasure.PresentValue, ImmutableDictionary<Guid, FuturesMarketBinding>.Empty, disc);
        var portfolio = ValuationPortfolio.FromTrades([new Trade(Guid.NewGuid(), Guid.NewGuid(), [new TradeInstrument(Guid.NewGuid(), inst, inst.UnitQuantity)])], setup);
        var prepared = RiskEngine.PrepareConnected(build.Connected, build.PricingBindings, [portfolio], build, CancellationToken.None);

        var unit = PriceUnit.FromQuote(env.EnergyQuote);
        var pBump = new ConnectedRiskBump(CurveShockCoordinate.MarketQuote, new ParallelCurveTarget(env.PrimaryCurve), unit, D("0.50"), ConnectedRiskBump.Convention);
        var sBump = new ConnectedRiskBump(CurveShockCoordinate.MarketQuote, new ParallelCurveTarget(env.SecondaryCurve), unit, D("0.50"), ConnectedRiskBump.Convention);
        var pTarget = CurveVolatilityTermStructures.TargetId(env.Fixture.Revision.CatalogId, env.Fixture.Revision.RevisionId, env.PrimaryCurve.Code);
        var vPar = new ConnectedVolatilityBump(pTarget, VolSurfaceShockDefault.Absolute, D("0.01"), ConnectedVolatilityBump.AbsoluteConvention);
        var vJan = new ConnectedVolatilityBump(pTarget, VolSurfaceShockDefault.Absolute, D("0.01"), ConnectedVolatilityBump.AbsoluteConvention) { BucketMonth = JanMonth };
        var vFeb = new ConnectedVolatilityBump(pTarget, VolSurfaceShockDefault.Absolute, D("0.01"), ConnectedVolatilityBump.AbsoluteConvention) { BucketMonth = FebMonth };

        var risk = RiskEngine.CalculateExact(prepared, [pBump, sBump], [vPar, vJan, vFeb], RiskEngine.ExactNumericalPolicy, detail: RiskDetail.Holdings);
        var group = risk.Groups.Single();
        Equal(detail.TotalPresentValue, group.BasePositions.Single().Value, "RiskEngine base PV == EvaluateDetail TotalPresentValue");

        var pDelta = ToDouble(group.Factors[0].Totals.Single().Values.Delta.Value);
        var sDelta = ToDouble(group.Factors[1].Totals.Single().Values.Delta.Value);
        var pGamma = ToDouble(group.Factors[0].Totals.Single().Values.Gamma.Value);
        var vParVal = ToDouble(group.VolatilityFactors[0].Totals.Single().Values.Sensitivity.Value);
        var vJanVal = ToDouble(group.VolatilityFactors[1].Totals.Single().Values.Sensitivity.Value);
        var vFebVal = ToDouble(group.VolatilityFactors[2].Totals.Single().Values.Sensitivity.Value);

        if (pDelta <= 0.0) throw new Exception($"Expected positive discharge-curve Delta, got {pDelta}.");
        if (sDelta >= 0.0) throw new Exception($"Expected negative charge-curve Delta, got {sDelta}.");
        if (pGamma <= 0.0) throw new Exception($"Expected positive discharge-curve Gamma, got {pGamma}.");
        if (vParVal <= 0.0 || vJanVal <= 0.0 || vFebVal <= 0.0)
            throw new Exception($"Expected positive parallel & monthly Vegas: par={vParVal}, jan={vJanVal}, feb={vFebVal}.");
        // Euler additivity of first-order monthly bucket Vegas vs parallel Vega:
        Near(vParVal, vJanVal + vFebVal, Math.Max(1.0, Math.Abs(vParVal) * 0.02), "monthly bucket Vegas sum to parallel Vega");

        // Joint Vanna & Volga via RiskEngine.CalculateFiniteDifferences:
        var priceAxis = new ConnectedSensitivityAxis("bess_discharge", new PriceSensitivityInput(pBump), new(D("5"), D("0.10")), new(D("25"), D("0.10")));
        var volAxis = new ConnectedSensitivityAxis("bess_discharge_vol",
            new ParallelVolatilitySensitivityInput(pTarget, D("0.02"), VolSurfaceShockDefault.Absolute, ParallelVolatilitySensitivityInput.Convention),
            new(D("5"), D("0.10")), new(D("50"), D("0.10")));
        var vannaSpec = new ConnectedMixedSensitivity("bess_vanna", "bess_discharge", "bess_discharge_vol", new(D("50"), D("0.10")));
        var fd = RiskEngine.CalculateFiniteDifferences(
            prepared,
            new(ConnectedFiniteDifferenceRequest.HalfNominalDouble, [priceAxis, volAxis], [vannaSpec]),
            RiskEngine.ExactNumericalPolicy,
            detail: RiskDetail.Holdings);
        Equal(2, fd.Derivatives.Single(d => d.Id == "bess_discharge_vol" && d.Formula == RiskEngine.CentralGamma).FactorUnits.Length, "Volga has 2 volatility units");
        Equal(2, fd.Derivatives.Single(d => d.Id == "bess_vanna" && d.Formula == RiskEngine.CentralMixedGamma).FactorUnits.Length, "Vanna has 1 price + 1 volatility unit");

        // ATM k=0 SurfaceSliceTransport parity check:
        var sliceKey = new SurfaceSliceKey(
            new DateTimeOffset(JanMonth.AddDays(-2).ToDateTime(new TimeOnly(18, 0), DateTimeKind.Utc)),
            "PWRF2041");
        var atmTransport = new SurfaceSliceTransport(
            env.PrimaryJan, LatticeDecimal.From(D("48")), D("48"),
            "flat_v1",
            "active",
            null, null, null, null)
        {
            Slice = sliceKey,
            CoordinateKind = SurfaceCoordinateKind.AtmForward,
            YearFraction = LatticeDecimal.From(D("0.1"))
        };
        var surfMarks = new BatteryExtrinsicMarks(
            [
                new(env.PrimaryCurve, JanMonth, env.MakeVol(env.PrimaryCurve, JanMonth, "0.45", atmTransport)),
                new(env.PrimaryCurve, FebMonth, env.MakeVol(env.PrimaryCurve, FebMonth, "0.50")),
                new(env.SecondaryCurve, JanMonth, env.MakeVol(env.SecondaryCurve, JanMonth, "0.35")),
                new(env.SecondaryCurve, FebMonth, env.MakeVol(env.SecondaryCurve, FebMonth, "0.40"))
            ],
            marks.Correlations,
            ExerciseMarks.HeldLogReturn);
        var surfInst = BatteryExtrinsicInstrument.Compose(
            Guid.NewGuid(), res, opening, term, thr, supplied, env.RightSpec,
            env.EnergyQuote, env.EnergyQuote, D("0.5"), specs, fees, inst.Policy, surfMarks);
        Equal(detail.TotalPresentValue, env.Evaluate(surfInst).TotalPresentValue, "ATM k=0 SurfaceSliceTransport matches identical scalar vol PV");

        // D417 composition, InstrumentIdentityMap.Retain, PricingBindingIdentity & upfront fee ValuationTimeDependency:
        var (s4, sup4, op4) = env.BuildHorizon(4, openingSoc: "10");
        var (_, sup4Alt, _) = env.BuildHorizon(4, openingSoc: "10", suppliedFn: i => i == 0 ? ("5", "0") : ("0", "0"));
        var t4 = new BatteryTerminalConstraint(env.Mwh("0"), env.Mwh("20"));
        var m4 = env.SingleCurveMarks("0.45");
        var m4b = env.SingleCurveMarks("0.50");
        var pol1 = BatteryExtrinsicPolicy.ForOneFactorOuLattice(new(D("5"), 7, 1, BatteryDegradationPolicy.NoDegradation()));
        var pol1Deg = BatteryExtrinsicPolicy.ForOneFactorOuLattice(new(D("5"), 7, 1, deg));
        var pol2 = BatteryExtrinsicPolicy.ForTwoFactorLsmc(new(D("8"), D("1"), D("0.7"), D("0.3"), D("0.2"), 7, 1, 256, 42, 2, deg));
        var pol3 = BatteryExtrinsicPolicy.ForRollingIntrinsicSpread(new(7, 1, BatteryRollingIntrinsicSpreadParameters.KirkLognormal, D("0.1"), BatteryRollingIntrinsicSpreadParameters.IntradayGreedyEnvelope, deg));

        var i1 = BatteryExtrinsicInstrument.Compose(Guid.NewGuid(), res, op4, t4, thr, sup4, env.RightSpec, env.EnergyQuote, env.EnergyQuote, default, s4, [], pol1, m4);
        var i1Dup = BatteryExtrinsicInstrument.Compose(Guid.NewGuid(), res, op4, t4, thr, sup4, env.RightSpec, env.EnergyQuote, env.EnergyQuote, default, s4, [], pol1, m4);
        var i1DiffSup = BatteryExtrinsicInstrument.Compose(Guid.NewGuid(), res, op4, t4, thr, sup4Alt, env.RightSpec, env.EnergyQuote, env.EnergyQuote, default, s4, [], pol1, m4);
        var i1DiffDeg = BatteryExtrinsicInstrument.Compose(Guid.NewGuid(), res, op4, t4, thr, sup4, env.RightSpec, env.EnergyQuote, env.EnergyQuote, default, s4, [], pol1Deg, m4);
        var i1DiffMarks = BatteryExtrinsicInstrument.Compose(i1.Id, res, op4, t4, thr, sup4, env.RightSpec, env.EnergyQuote, env.EnergyQuote, default, s4, [], pol1, m4b);
        var i2 = BatteryExtrinsicInstrument.Compose(Guid.NewGuid(), res, op4, t4, thr, sup4, env.RightSpec, env.EnergyQuote, env.EnergyQuote, default, s4, fees, pol2, m4);
        var i3 = BatteryExtrinsicInstrument.Compose(Guid.NewGuid(), res, op4, t4, thr, sup4, env.RightSpec, env.EnergyQuote, env.EnergyQuote, default, s4, [], pol3, m4);

        var idMap = new InstrumentIdentityMap(env.Fixture.Revision.CatalogId);
        Equal(i1.Id, idMap.Retain(i1).Id, "InstrumentIdentityMap retains 1F OU battery instrument");
        Equal(i2.Id, idMap.Retain(i2).Id, "InstrumentIdentityMap retains 2F LSMC battery instrument with access fee");
        Equal(i3.Id, idMap.Retain(i3).Id, "InstrumentIdentityMap retains Rolling Intrinsic battery instrument");
        Reject("instrument_identity", () => idMap.Retain(i1Dup));
        Equal(DefinitionIdentity.For(i1), DefinitionIdentity.For(i1Dup), "identical economics share DefinitionIdentity");
        if (DefinitionIdentity.For(i1) == DefinitionIdentity.For(i1DiffSup))
            throw new Exception("Distinct SuppliedDispatch schedules must produce distinct DefinitionIdentity.");
        if (DefinitionIdentity.For(i1) == DefinitionIdentity.For(i1DiffDeg))
            throw new Exception("Distinct degradation policies must produce distinct DefinitionIdentity.");
        if (i1.PricingBindingIdentity == i1DiffMarks.PricingBindingIdentity)
            throw new Exception("Distinct vol marks must produce distinct PricingBindingIdentity.");

        // Upfront access fee bounds ValuationTimeDependency.To and past fee refuses with operating_delivery_lifecycle!
        var upfrontDay = new DateTimeOffset(new DateOnly(2040, 12, 20).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc));
        var upfrontInst = BatteryExtrinsicInstrument.Compose(
            Guid.NewGuid(), res, op4, t4, thr, sup4, env.RightSpec, env.EnergyQuote, env.EnergyQuote, default, s4,
            [new("access_fee", D("-1"), D("100"), upfrontDay, ValueTimingKind.UtcPaymentDay)], pol1, m4);
        var decl = upfrontInst.Declare(new UnitValuationContext(env.Snapshot, setup));
        Equal((DateTimeOffset?)PaymentDatePolicy.OverdueBoundary(upfrontDay), decl.Time.To, "ValuationTimeDependency ends at earliest upfront access-fee overdue boundary");

        var pastFeeDay = new DateTimeOffset(new DateOnly(2040, 11, 15).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc));
        var pastFeeInst = BatteryExtrinsicInstrument.Compose(
            Guid.NewGuid(), res, op4, t4, thr, sup4, env.RightSpec, env.EnergyQuote, env.EnergyQuote, default, s4,
            [new("access_fee", D("-1"), D("100"), pastFeeDay, ValueTimingKind.UtcPaymentDay)], pol1, m4);
        Reject("operating_delivery_lifecycle", () => env.Evaluate(pastFeeInst));

        // Started-term refusal:
        var startedEnv = BatteryEnv.Create("45", valuationAt: s4[0].Interval.Start);
        var startedRes = startedEnv.BuildResource();
        var (stSpecs, stSup, stOpen) = startedEnv.BuildHorizon(4, openingSoc: "10");
        var startedInst = BatteryExtrinsicInstrument.Compose(
            Guid.NewGuid(), startedRes, stOpen, new BatteryTerminalConstraint(startedEnv.Mwh("0"), startedEnv.Mwh("20")),
            thr, stSup, startedEnv.RightSpec, startedEnv.EnergyQuote, startedEnv.EnergyQuote, default, stSpecs, [], pol1, startedEnv.SingleCurveMarks("0.45"));
        Reject("operating_delivery_lifecycle", () => startedEnv.Evaluate(startedInst));

        // Zero-silent-default policy, degradation & mark refusals:
        Reject("battery_extrinsic_policy", () => new BatteryDegradationPolicy("unknown", null, null, null).Validate());
        Reject("battery_extrinsic_policy", () => new BatteryDegradationPolicy(BatteryDegradationPolicy.None, D("1"), null, null).Validate());
        Reject("battery_extrinsic_policy", () => BatteryDegradationPolicy.Linear(D("-1"), BatteryDegradationPolicy.BasisGridThroughput, BatteryDegradationPolicy.ValuationDeductFromPv).Validate());
        Reject("battery_extrinsic_policy", () => BatteryDegradationPolicy.Linear(D("1"), "invalid_basis", BatteryDegradationPolicy.ValuationDeductFromPv).Validate());
        Reject("battery_extrinsic_policy", () => BatteryDegradationPolicy.Linear(D("1"), BatteryDegradationPolicy.BasisGridThroughput, "invalid_mode").Validate());
        Reject("battery_extrinsic_policy", () => BatteryExtrinsicPolicy.ForOneFactorOuLattice(new(D("-0.1"), 9, 1, BatteryDegradationPolicy.NoDegradation())).Validate());
        Reject("battery_extrinsic_policy", () => BatteryExtrinsicPolicy.ForOneFactorOuLattice(new(D("50.1"), 9, 1, BatteryDegradationPolicy.NoDegradation())).Validate());
        Reject("battery_extrinsic_policy", () => BatteryExtrinsicPolicy.ForOneFactorOuLattice(new(D("5"), 4, 1, BatteryDegradationPolicy.NoDegradation())).Validate());
        Reject("battery_extrinsic_policy", () => BatteryExtrinsicPolicy.ForTwoFactorLsmc(new(D("2"), D("5"), D("0.5"), D("0.5"), D("0"), 9, 1, 256, 1, 2, BatteryDegradationPolicy.NoDegradation())).Validate());
        Reject("battery_extrinsic_policy", () => BatteryExtrinsicPolicy.ForTwoFactorLsmc(new(D("5"), D("1"), D("0"), D("0"), D("0"), 9, 1, 256, 1, 2, BatteryDegradationPolicy.NoDegradation())).Validate());
        Reject("battery_extrinsic_policy", () => BatteryExtrinsicPolicy.ForTwoFactorLsmc(new(D("5"), D("1"), D("0.5"), D("0.5"), D("0"), 9, 1, 255, 1, 2, BatteryDegradationPolicy.NoDegradation())).Validate());
        Reject("battery_extrinsic_policy", () => BatteryExtrinsicPolicy.ForTwoFactorLsmc(new(D("5"), D("1"), D("0.5"), D("0.5"), D("0"), 9, 1, 256, 9_007_199_254_740_992L, 2, BatteryDegradationPolicy.NoDegradation())).Validate());
        Reject("battery_extrinsic_policy", () => BatteryExtrinsicPolicy.ForRollingIntrinsicSpread(new(9, 1, "unknown", D("0.1"), BatteryRollingIntrinsicSpreadParameters.IntradayGreedyEnvelope, BatteryDegradationPolicy.NoDegradation())).Validate());
        Reject("battery_extrinsic_policy", () => new BatteryExtrinsicPolicy(BatteryExtrinsicPolicy.SuppliedPlan, BatteryExtrinsicPolicy.DayCountActual365, BatteryExtrinsicPolicy.OneFactorOuNumericalPolicy, null, null, null).Validate());

        // Missing marks refusal:
        var unmarked = BatteryExtrinsicInstrument.Compose(Guid.NewGuid(), res, op4, t4, thr, sup4, env.RightSpec, env.EnergyQuote, env.EnergyQuote, default, s4, [], pol1, null);
        Reject("battery_extrinsic_marks", () => env.Evaluate(unmarked));
    }

    private sealed class DatedTestDiscounting(Func<DateTimeOffset, ExactDecimal> factorForDate) : ISideDiscounting
    {
        public ImmutableArray<SidePaymentFactor> Resolve(SidePaymentSchedule schedule, MarketSnapshot snapshot) =>
            Resolve(schedule.Payments.Select(p => p.Key).ToImmutableArray(), snapshot);

        public ImmutableArray<SidePaymentFactor> Resolve(ImmutableArray<SidePaymentKey> payments, MarketSnapshot snapshot)
        {
            SideValuationContext.Validate(snapshot, this);
            foreach (var p in payments) p.RequireUndue(snapshot);
            return payments.Select(p => new SidePaymentFactor(p, factorForDate(p.PaymentAt), snapshot, DiscountFactorSource.Explicit)).ToImmutableArray();
        }

        public ImmutableArray<SidePaymentFactor> ResolveForValuation(ImmutableArray<SidePaymentKey> payments, MarketSnapshot snapshot, DateTimeOffset calculationAt, string? clockPolicy) =>
            Resolve(payments, snapshot);
    }

    private static void AdversarialNumericsRegressions()
    {
        var degNone = BatteryDegradationPolicy.NoDegradation();
        var uncapped = new BatteryThroughputConstraint(BatteryThroughputPolicy.Uncapped, null);

        // 1) Non-unit discounting across months (DF_dis != DF_chg != DF_var) with cycling degradation:
        //    Interval 0 (Jan 31 23:00): charge at $30 (DF_chg = 0.90), throughput paid Feb 20 (DF_var = 0.80)
        //    Interval 1 (Feb 1 00:00): discharge at $90 (DF_dis = 0.85), throughput paid Mar 20 (DF_var = 0.70)
        //    etaC = etaD = 1, 10 MW / 10 MWh, deg = $4/MWh on grid_charge_plus_discharge:
        //    Expected cash = 0.85 * 90 * 10 - 0.90 * 30 * 10 = 765 - 270 = 495.
        //    Expected deg  = 0.80 * 4 * 10 + 0.70 * 4 * 10 = 32 + 28 = 60.
        //    Expected deduct PV = 495 - 60 = 435; hurdle-only PV = 495.
        {
            var env = BatteryEnv.Create("30", primaryFebPrice: "90");
            var res = env.BuildResource(maxChargeMw: "10", maxDischargeMw: "10", minSocMwh: "0", maxSocMwh: "10", etaC: "1", etaD: "1");
            var (baseSpecs, supplied, opening) = env.BuildHorizon(2, startDay: new DateOnly(2041, 1, 31), startHourOffset: 23, openingSoc: "0");
            var payJanChg = new DateTimeOffset(new DateOnly(2041, 2, 10).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc));
            var payJanVar = new DateTimeOffset(new DateOnly(2041, 2, 20).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc));
            var payFebDis = new DateTimeOffset(new DateOnly(2041, 3, 10).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc));
            var payFebVar = new DateTimeOffset(new DateOnly(2041, 3, 20).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc));
            ImmutableArray<BatteryExtrinsicIntervalSpec> specs =
            [
                baseSpecs[0] with
                {
                    DischargePaymentAt = payJanChg, ChargePaymentAt = payJanChg, ThroughputPaymentAt = payJanVar
                },
                baseSpecs[1] with
                {
                    DischargePaymentAt = payFebDis, ChargePaymentAt = payFebDis, ThroughputPaymentAt = payFebVar
                }
            ];
            var disc = new DatedTestDiscounting(at =>
            {
                if (at == payJanChg) return D("0.90");
                if (at == payJanVar) return D("0.80");
                if (at == payFebDis) return D("0.85");
                if (at == payFebVar) return D("0.70");
                return D("1");
            });
            var term = new BatteryTerminalConstraint(env.Mwh("0"), env.Mwh("0"));
            var degDed = BatteryDegradationPolicy.Linear(D("4"), BatteryDegradationPolicy.BasisGridThroughput, BatteryDegradationPolicy.ValuationDeductFromPv);
            var degHurd = BatteryDegradationPolicy.Linear(D("4"), BatteryDegradationPolicy.BasisGridThroughput, BatteryDegradationPolicy.ValuationDispatchHurdleOnly);
            var marksZero = env.SingleCurveMarks("0", "0");
            var marksVol = env.SingleCurveMarks("0.45", "0.50");

            foreach (var pol in new[]
            {
                BatteryExtrinsicPolicy.ForOneFactorOuLattice(new(D("5"), 5, 1, degDed)),
                BatteryExtrinsicPolicy.ForTwoFactorLsmc(new(D("8"), D("1"), D("0.7"), D("0.3"), D("0.2"), 5, 1, 256, 42, 2, degDed)),
                BatteryExtrinsicPolicy.ForRollingIntrinsicSpread(new(5, 1, BatteryRollingIntrinsicSpreadParameters.BachelierNormal, D("0.1"), BatteryRollingIntrinsicSpreadParameters.IntradayGreedyEnvelope, degDed))
            })
            {
                var inst = BatteryExtrinsicInstrument.Compose(
                    Guid.NewGuid(), res, opening, term, uncapped, supplied, env.RightSpec,
                    env.EnergyQuote, env.EnergyQuote, default, specs, [], pol, marksZero);
                var build = env.Model.Build(env.Snapshot, inst.Dependencies);
                var d = inst.EvaluateDetail(build, disc);
                Near(435.0, ToDouble(d.TotalPresentValue), 1e-6, $"{pol.Model} zero-vol cross-month dfVar deduct PV");
                Near(60.0, ToDouble(d.ExpectedDegradationCost), 1e-6, $"{pol.Model} zero-vol cross-month dfVar deg");
            }

            // Under positive vol, check hurdlePV == deductPV + expectedDegradation across ALL 3 models under non-unit dfVar!
            foreach (var (pDed, pHurd) in new[]
            {
                (BatteryExtrinsicPolicy.ForOneFactorOuLattice(new(D("5"), 5, 1, degDed)),
                 BatteryExtrinsicPolicy.ForOneFactorOuLattice(new(D("5"), 5, 1, degHurd))),
                (BatteryExtrinsicPolicy.ForTwoFactorLsmc(new(D("8"), D("1"), D("0.7"), D("0.3"), D("0.2"), 5, 1, 512, 42, 2, degDed)),
                 BatteryExtrinsicPolicy.ForTwoFactorLsmc(new(D("8"), D("1"), D("0.7"), D("0.3"), D("0.2"), 5, 1, 512, 42, 2, degHurd))),
                (BatteryExtrinsicPolicy.ForRollingIntrinsicSpread(new(5, 1, BatteryRollingIntrinsicSpreadParameters.BachelierNormal, D("0.1"), BatteryRollingIntrinsicSpreadParameters.IntradayGreedyEnvelope, degDed)),
                 BatteryExtrinsicPolicy.ForRollingIntrinsicSpread(new(5, 1, BatteryRollingIntrinsicSpreadParameters.BachelierNormal, D("0.1"), BatteryRollingIntrinsicSpreadParameters.IntradayGreedyEnvelope, degHurd)))
            })
            {
                var iDed = BatteryExtrinsicInstrument.Compose(Guid.NewGuid(), res, opening, term, uncapped, supplied, env.RightSpec, env.EnergyQuote, env.EnergyQuote, default, specs, [], pDed, marksVol);
                var iHurd = BatteryExtrinsicInstrument.Compose(Guid.NewGuid(), res, opening, term, uncapped, supplied, env.RightSpec, env.EnergyQuote, env.EnergyQuote, default, specs, [], pHurd, marksVol);
                var rDed = iDed.EvaluateDetail(env.Model.Build(env.Snapshot, iDed.Dependencies), disc);
                var rHurd = iHurd.EvaluateDetail(env.Model.Build(env.Snapshot, iHurd.Dependencies), disc);
                Near(ToDouble(rDed.TotalPresentValue) + ToDouble(rDed.ExpectedDegradationCost), ToDouble(rHurd.TotalPresentValue), 1e-5,
                    $"{pDed.Model} non-unit dfVar stochastic hurdlePV == deductPV + expectedDeg");
                if (pDed.Model == BatteryExtrinsicPolicy.RollingIntrinsicSpreadModel)
                {
                    var sumIntDeg = rDed.ExpectedIntervals.Sum(x => ToDouble(x.ExpectedDegradationCost));
                    Near(ToDouble(rDed.ExpectedDegradationCost), sumIntDeg, 1e-6, "Rolling non-unit dfVar interval degradation sums to total");
                    foreach (var leg in rHurd.SpreadBasket)
                    {
                        Near(ToDouble(leg.OptionUnitValue) - ToDouble(leg.IntrinsicUnitValue), ToDouble(leg.ExtrinsicUnitValue), 1e-6,
                            "Rolling hurdle leg OptionUnitValue - IntrinsicUnitValue == ExtrinsicUnitValue");
                    }
                }
            }
        }

        // 2) n = 96 (15-min intervals, > OneFactorMaxEpochs = 48) at alpha = 0, flat forward, eta = 1:
        //    Exact martingale property requires PV == 0!
        {
            var env = BatteryEnv.Create("45");
            var res = env.BuildResource(maxChargeMw: "10", maxDischargeMw: "10", minSocMwh: "0", maxSocMwh: "10", etaC: "1", etaD: "1", intervalMinutes: 15);
            var (specs, supplied, opening) = env.BuildHorizon(96, intervalMinutes: 15, openingSoc: "0");
            var term = new BatteryTerminalConstraint(env.Mwh("0"), env.Mwh("0"));
            var inst = BatteryExtrinsicInstrument.Compose(
                Guid.NewGuid(), res, opening, term, uncapped, supplied, env.RightSpec,
                env.EnergyQuote, env.EnergyQuote, default, specs, [],
                BatteryExtrinsicPolicy.ForOneFactorOuLattice(new(D("0"), 5, 1, degNone)),
                env.SingleCurveMarks("0.60"));
            var r = env.Evaluate(inst);
            Near(0.0, ToDouble(r.TotalPresentValue), 1e-5, "96-interval (>48 epoch) 1F OU alpha=0 martingale PV == 0");
        }

        // 3) Interior tpGrid exact-hit on reachability boundary:
        //    n=2, MaxChg=[5,5], MaxTp=10, TpLevels=3 (grid = [0, 5, 10]), Terminal=[10,10]:
        //    Must succeed cleanly across all 3 models without false infeasibility!
        {
            var env = BatteryEnv.Create("40");
            var res = env.BuildResource(maxChargeMw: "5", maxDischargeMw: "5", minSocMwh: "0", maxSocMwh: "10", etaC: "1", etaD: "1");
            var (specs, supplied, opening) = env.BuildHorizon(2, openingSoc: "0", suppliedFn: _ => ("5", "0"));
            var term = new BatteryTerminalConstraint(env.Mwh("10"), env.Mwh("10"));
            var capped10 = new BatteryThroughputConstraint(BatteryThroughputPolicy.GridChargePlusDischarge, env.Mwh("10"));
            var marks = env.SingleCurveMarks("0.40");
            foreach (var pol in new[]
            {
                BatteryExtrinsicPolicy.ForOneFactorOuLattice(new(D("5"), 5, 3, degNone)),
                BatteryExtrinsicPolicy.ForTwoFactorLsmc(new(D("8"), D("1"), D("0.7"), D("0.3"), D("0.2"), 5, 3, 128, 7, 2, degNone)),
                BatteryExtrinsicPolicy.ForRollingIntrinsicSpread(new(5, 3, BatteryRollingIntrinsicSpreadParameters.BachelierNormal, D("0.1"), BatteryRollingIntrinsicSpreadParameters.IntradayGreedyEnvelope, degNone))
            })
            {
                var r = env.Evaluate(BatteryExtrinsicInstrument.Compose(
                    Guid.NewGuid(), res, opening, term, capped10, supplied, env.RightSpec,
                    env.EnergyQuote, env.EnergyQuote, default, specs, [], pol, marks));
                Near(10.0, ToDouble(r.ExpectedClosingSocMwh), 1e-6, $"{pol.Model} interior tpGrid exact-hit reaches terminal SoC=10");
                Near(10.0, ToDouble(r.ExpectedTotalThroughputMwh), 1e-6, $"{pol.Model} interior tpGrid exact-hit throughput=10");
            }
        }

        // 4) Rolling Intrinsic physical conservation checks (empty start, mid-range, forced fill, exhausted throughput cap):
        {
            var rollPol = BatteryExtrinsicPolicy.ForRollingIntrinsicSpread(new(
                5, 1, BatteryRollingIntrinsicSpreadParameters.BachelierNormal, D("0"),
                BatteryRollingIntrinsicSpreadParameters.IntradayGreedyEnvelope, degNone));

            // (a) Empty battery (OpeningSoc=0, F=[49,40], Terminal=[0,0]): CANNOT discharge first -> zero reverse legs!
            var emptyEnv = BatteryEnv.Create("40", secondaryJanPrice: "49");
            var res10 = emptyEnv.BuildResource(maxChargeMw: "10", maxDischargeMw: "10", minSocMwh: "0", maxSocMwh: "10", etaC: "1", etaD: "1");
            var (eSpecs, eSup, eOpen) = emptyEnv.BuildHorizon(2, openingSoc: "0",
                pricingFn: i => i == 0 ? (emptyEnv.SecondaryJan, null, emptyEnv.SecondaryJan, null) : (emptyEnv.PrimaryJan, null, emptyEnv.PrimaryJan, null));
            var eEval = emptyEnv.Evaluate(BatteryExtrinsicInstrument.Compose(
                Guid.NewGuid(), res10, eOpen, new BatteryTerminalConstraint(emptyEnv.Mwh("0"), emptyEnv.Mwh("0")),
                uncapped, eSup, emptyEnv.RightSpec, emptyEnv.EnergyQuote, emptyEnv.EnergyQuote, default,
                eSpecs, [], rollPol, emptyEnv.DualCurveMarks("0.40", "0.40", "0.20")));
            if (eEval.SpreadBasket.Any(l => l.IsReverseCycle))
                throw new Exception("Rolling Intrinsic empty battery (OpeningSoc=0) must never allocate a reverse-cycle discharge leg.");

            // (b) Mid-range battery (OpeningSoc=5, MaxSoc=10, Terminal=[5,5], F=[40,40]): max 5 MWh allocation!
            var midEnv = BatteryEnv.Create("40");
            var midRes = midEnv.BuildResource(maxChargeMw: "10", maxDischargeMw: "10", minSocMwh: "0", maxSocMwh: "10", etaC: "1", etaD: "1");
            var (mSpecs, mSup, mOpen) = midEnv.BuildHorizon(2, openingSoc: "5");
            var mEval = midEnv.Evaluate(BatteryExtrinsicInstrument.Compose(
                Guid.NewGuid(), midRes, mOpen, new BatteryTerminalConstraint(midEnv.Mwh("5"), midEnv.Mwh("5")),
                uncapped, mSup, midEnv.RightSpec, midEnv.EnergyQuote, midEnv.EnergyQuote, default,
                mSpecs, [], BatteryExtrinsicPolicy.ForRollingIntrinsicSpread(new(
                    5, 1, BatteryRollingIntrinsicSpreadParameters.BachelierNormal, D("0.1"),
                    BatteryRollingIntrinsicSpreadParameters.IntradayGreedyEnvelope, degNone)),
                midEnv.SingleCurveMarks("0.50")));
            var totalMidAlloc = mEval.SpreadBasket.Sum(l => ToDouble(l.InternalEnergyMwh));
            if (totalMidAlloc > 5.0 + 1e-6)
                throw new Exception($"Rolling Intrinsic mid-range (Opening=5, Max=10, Term=[5,5]) allocated {totalMidAlloc} MWh > 5 MWh physical limit.");

            // (c) Forced full fill (OpeningSoc=0, MaxSoc=10, Terminal=[10,10]): ZERO round-trip spread legs!
            var (fSpecs, fSup, fOpen) = midEnv.BuildHorizon(2, openingSoc: "0", suppliedFn: i => i == 0 ? ("10", "0") : ("0", "0"));
            var fillEval = midEnv.Evaluate(BatteryExtrinsicInstrument.Compose(
                Guid.NewGuid(), midRes, fOpen,
                new BatteryTerminalConstraint(midEnv.Mwh("10"), midEnv.Mwh("10")),
                uncapped, fSup, midEnv.RightSpec, midEnv.EnergyQuote, midEnv.EnergyQuote, default,
                fSpecs, [], BatteryExtrinsicPolicy.ForRollingIntrinsicSpread(new(
                    5, 1, BatteryRollingIntrinsicSpreadParameters.BachelierNormal, D("0.1"),
                    BatteryRollingIntrinsicSpreadParameters.IntradayGreedyEnvelope, degNone)),
                midEnv.SingleCurveMarks("0.50")));
            Equal(0, fillEval.SpreadBasket.Length, "Rolling Intrinsic Terminal=[10,10] from Opening=0 has zero round-trip legs");

            // (d) Exhausted throughput cap (MaxTp=20, F=[20,80,40,40], eta=1): intrinsic uses full 20 MWh on (0->1);
            //     Phase A unwinds (0->1) without extra throughput, Phase B allocates ZERO phantom legs on (2->3)!
            var capEnv = BatteryEnv.Create("80", primaryFebPrice: "40", secondaryJanPrice: "20");
            var capRes = capEnv.BuildResource(maxChargeMw: "10", maxDischargeMw: "10", minSocMwh: "0", maxSocMwh: "10", etaC: "1", etaD: "1");
            var (cSpecs, cSup, cOpen) = capEnv.BuildHorizon(4, openingSoc: "0",
                pricingFn: i => i switch
                {
                    0 => (capEnv.SecondaryJan, null, capEnv.SecondaryJan, null),
                    1 => (capEnv.PrimaryJan, null, capEnv.PrimaryJan, null),
                    _ => (capEnv.PrimaryFeb, null, capEnv.PrimaryFeb, null)
                });
            var capMarks = capEnv.DualCurveMarks("0.45", "0.45", "0.20", primaryFebVol: "0.45", secondaryFebVol: "0.45", febCorr: "0.20");
            var capEval = capEnv.Evaluate(BatteryExtrinsicInstrument.Compose(
                Guid.NewGuid(), capRes, cOpen, new BatteryTerminalConstraint(capEnv.Mwh("0"), capEnv.Mwh("0")),
                new BatteryThroughputConstraint(BatteryThroughputPolicy.GridChargePlusDischarge, capEnv.Mwh("20")),
                cSup, capEnv.RightSpec, capEnv.EnergyQuote, capEnv.EnergyQuote, default,
                cSpecs, [], BatteryExtrinsicPolicy.ForRollingIntrinsicSpread(new(
                    5, 5, BatteryRollingIntrinsicSpreadParameters.BachelierNormal, D("0.1"),
                    BatteryRollingIntrinsicSpreadParameters.IntradayGreedyEnvelope, degNone)),
                capMarks));
            if (capEval.SpreadBasket.Any(l => l.ChargeIntervalIndex >= 2 || l.DischargeIntervalIndex >= 2))
                throw new Exception("Rolling Intrinsic with exhausted throughput cap (20 MWh used on 0->1) must not allocate phantom legs on intervals 2..3.");
            if (capEval.SpreadBasket.Length != 1 || capEval.SpreadBasket[0].ChargeIntervalIndex != 0 || capEval.SpreadBasket[0].DischargeIntervalIndex != 1)
                throw new Exception($"Expected single unwind leg (0->1) under exhausted throughput cap, got {capEval.SpreadBasket.Length} legs.");
        }

        // 5) Degenerate cancelling 2F LSMC (alphaS==alphaL, wS==wL, rhoSL==-1) rejected,
        //    and small-weight scale invariance (wS=1e-6, wL=0) matches (wS=1, wL=0)!
        {
            Reject("battery_extrinsic_policy", () => BatteryExtrinsicPolicy.ForTwoFactorLsmc(
                new(D("5"), D("5"), D("1"), D("1"), D("-1"), 9, 1, 256, 1, 2, degNone)).Validate());

            var env = BatteryEnv.Create("45");
            var res = env.BuildResource(maxChargeMw: "10", maxDischargeMw: "10", minSocMwh: "0", maxSocMwh: "10", etaC: "0.90", etaD: "0.90");
            var (specs, sup, open) = env.BuildHorizon(4, openingSoc: "0");
            var term = new BatteryTerminalConstraint(env.Mwh("0"), env.Mwh("0"));
            var marks = env.SingleCurveMarks("0.60");
            var rFull = env.Evaluate(BatteryExtrinsicInstrument.Compose(
                Guid.NewGuid(), res, open, term, uncapped, sup, env.RightSpec, env.EnergyQuote, env.EnergyQuote, default, specs, [],
                BatteryExtrinsicPolicy.ForTwoFactorLsmc(new(D("12"), D("1"), D("1"), D("0"), D("0"), 7, 1, 512, 99, 2, degNone)), marks));
            var rTiny = env.Evaluate(BatteryExtrinsicInstrument.Compose(
                Guid.NewGuid(), res, open, term, uncapped, sup, env.RightSpec, env.EnergyQuote, env.EnergyQuote, default, specs, [],
                BatteryExtrinsicPolicy.ForTwoFactorLsmc(new(D("12"), D("1"), D("0.000001"), D("0"), D("0"), 7, 1, 512, 99, 2, degNone)), marks));
            Near(ToDouble(rFull.TotalPresentValue), ToDouble(rTiny.TotalPresentValue), 1e-9, "2F LSMC small-weight scale invariance");
        }
    }
}
