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

// D512 Increment 8 — Slice 8C (D577): independent mathematical oracles, physical constraint parity,
// and shared risk-engine checks for extrinsic thermal power tolling across all three stochastic models:
// 1) thermal_toll_1f_spark_lattice_dp_v1
// 2) thermal_toll_2f_lattice_dp_v1
// 3) thermal_toll_2f_lsmc_v1
internal static class ThermalTollExtrinsicChecks
{
    private static readonly DateTimeOffset BaseAt = Fixture.Utc("2040-12-01T00:00:00Z");
    private static readonly DateOnly JanDay = new(2041, 1, 10);
    private static readonly DateOnly JanMonth = new(2041, 1, 1);

    internal static void Run()
    {
        Check("scenario toll commitment, ramp, startup and loss economics", ThermalScenarios);
        Check("dark and clean dark spread payoffs", DarkSpreadProducts);
        Check("zero-volatility collapse reproduces exact deterministic intrinsic DP across all three models and beats suboptimal supplied plan", ZeroVolatilityCollapseAndSuppliedPlan);
        Check("single-interval unconstrained thermal toll matches closed-form Margrabe/Bachelier PV and Gamma oracles even under asymmetric mean reversion", SingleIntervalAnalyticalOracles);
        Check("physical unit-commitment, min up/down, startup lead, ramp, minOut==maxOut shutdown guard, ladder anchors, start cap and forced outage match ThermalToll physics", PhysicalConstraintsAndForcedOutage);
        Check("Fréchet-Hoeffding 2F coupling and 1F spark DP stay valid across rho in [-1, 1], handle negative spark spreads natively, and refuse non-positive forwards", CorrelationVolMonotonicityAndNegativeSpark);
        Check("2F antithetic out-of-sample LSMC is bit-deterministic by seed and tracks 2F lattice DP closely across constrained multi-hour dispatch", TwoFactorLsmcDeterminismAndConvergence);
        Check("a one-hour binding notice prices a day on 24 hourly 2F price blocks without new grids for each block", HourlyNoticeWorkingMemory);
        Check("a short binding notice limits the 2F lattice horizon, names the cause and leaves 2F LSMC available", ShortNoticeHorizonLimit);
        Check("shared ConnectedScenario and RiskEngine deliver Power/Fuel Delta/Gamma, monthly Power/Fuel Vegas, Joint Vanna/Volga and access-fee parity", SharedRiskEngineGreeksAndAccessFee);
        Check("D417 composition, InstrumentIdentityMap.Retain, payment/fee ValuationTimeDependency, started-term guard and zero-silent-default refusals", CompositionIdentityAndRefusals);
        Console.WriteLine("Thermal toll extrinsic checks passed.");
    }

    private static void Check(string name, Action action)
    {
        action();
        Console.WriteLine("PASS thermal toll extrinsic: " + name);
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

    internal sealed class ThermalEnv
    {
        public required Fixture Fixture { get; init; }
        public required CurveModel Model { get; init; }
        public required MarketSnapshot Snapshot { get; init; }
        public required CurveKey PowerCurve { get; init; }
        public required CurveKey FuelCurve { get; init; }
        public required QuoteSpecification PowerQuote { get; init; }
        public required QuoteSpecification FuelQuote { get; init; }
        public required QuantitySpecification PowerSpec { get; init; }
        public required QuantitySpecification EnergySpec { get; init; }
        public required QuantitySpecification FuelSpec { get; init; }
        public required QuantitySpecification RightSpec { get; init; }
        public required ReferenceKey Currency { get; init; }
        public required PowerClock Clock { get; init; }
        public required ReferenceKey ClockKey { get; init; }
        public required CurveRequest PowerRequest { get; init; }
        public required CurveRequest FuelRequest { get; init; }
        public required ContractKey PowerContract { get; init; }
        public required ContractKey FuelContract { get; init; }

        public static ThermalEnv Create(string powerPrice, string fuelPrice, DateTimeOffset? valuationAt = null)
        {
            var f = new Fixture();
            var r = f.Reference;
            var currency = f.Quotes[0].Currency;
            var powerSpec = new QuantitySpecification(f.R("power_mw"), f.R("power"), f.R("net"), f.R("megawatt"), f.R("power"));
            var energySpec = new QuantitySpecification(f.R("power_mwh"), f.R("power"), f.R("net"), f.R("megawatt_hour"), f.R("energy"));
            var fuelSpec = new QuantitySpecification(f.R("gas_mmbtu"), f.R("natural_gas"), f.R("net"), f.R("mmbtu"), f.R("energy"));
            var rightSpec = new QuantitySpecification(f.R("thermal_right"), f.R("power"), f.R("complete"), f.R("resource_right"), f.R("dimensionless"));
            var powerQuote = f.Quotes[0] with { Key = f.R("power_quote"), Kind = QuoteKind.Outright, Currency = currency, Quantity = energySpec.Key, Multiplier = D("1") };
            var fuelQuote = f.Quotes[0] with { Key = f.R("fuel_quote"), Kind = QuoteKind.Outright, Currency = currency, Quantity = fuelSpec.Key, Multiplier = D("1") };

            var powerCurve = new CurveKey(f.Revision, "hub_power");
            var fuelCurve = new CurveKey(f.Revision, "hub_gas");
            var source = f.R("synthetic_source");
            var at = valuationAt ?? BaseAt;

            var pCid = new ContractKey(f.Revision, Guid.NewGuid());
            var pSid = new SeriesKey(f.Revision, Guid.NewGuid());
            var fCid = new ContractKey(f.Revision, Guid.NewGuid());
            var fSid = new SeriesKey(f.Revision, Guid.NewGuid());
            var start = JanMonth;
            var end = JanMonth.AddMonths(1);
            var defaultExpiry = new DateTimeOffset(start.AddDays(-5).ToDateTime(new TimeOnly(18, 0), DateTimeKind.Utc));
            var expiry = at >= defaultExpiry ? at.AddDays(5) : defaultExpiry;

            ImmutableArray<MarketContract> contracts =
            [
                new(pCid, ContractKind.Forward, start, end, expiry, null),
                new(fCid, ContractKind.Forward, start, end, expiry, null)
            ];
            ImmutableArray<MarketSeries> series =
            [
                new(pSid, pCid, powerQuote.Key, null),
                new(fSid, fCid, fuelQuote.Key, null)
            ];
            ImmutableArray<SelectedObservation> observations =
            [
                new(new(pSid, InputUse.Variable), new MarketObservation(new(f.Revision.CatalogId, Guid.NewGuid()), pSid, source, ObservationRole.TraderMark, PublicationState.Final, at, D(powerPrice))),
                new(new(fSid, InputUse.Variable), new MarketObservation(new(f.Revision.CatalogId, Guid.NewGuid()), fSid, source, ObservationRole.TraderMark, PublicationState.Final, at, D(fuelPrice)))
            ];
            ImmutableArray<Curve> curves =
            [
                new(powerCurve, powerQuote.Key, f.R("power_node"), f.R("all_hours"), new(SettlementKind.Index, f.R("power_index"), null), CurveRule.Direct, [pCid], [], ObservationRole.TraderMark, source, null),
                new(fuelCurve, fuelQuote.Key, f.R("gas_node"), f.R("all_hours"), new(SettlementKind.Index, f.R("gas_index"), null), CurveRule.Direct, [fCid], [], ObservationRole.TraderMark, source, null)
            ];

            var model = new CurveModel(
                f.Revision, r,
                [.. f.Quantities, powerSpec, energySpec, fuelSpec, rightSpec],
                [.. f.Quotes, powerQuote, fuelQuote],
                contracts, curves, [], [], series);
            var snapshot = new MarketSnapshot(Guid.NewGuid(), f.Revision, at, at, InputSelectionPolicy.ExactPinnedFinalObservationsNoAgeFiltering, observations)
                .WithKnowledge(Guid.NewGuid(), at);

            var clockKey = f.R("utc_clock");
            var clock = PowerClock.Capture(TimeZoneInfo.Utc);

            return new ThermalEnv
            {
                Fixture = f,
                Model = model,
                Snapshot = snapshot,
                PowerCurve = powerCurve,
                FuelCurve = fuelCurve,
                PowerQuote = powerQuote,
                FuelQuote = fuelQuote,
                PowerSpec = powerSpec,
                EnergySpec = energySpec,
                FuelSpec = fuelSpec,
                RightSpec = rightSpec,
                Currency = currency,
                Clock = clock,
                ClockKey = clockKey,
                PowerRequest = new CurveRequest(powerCurve, pCid),
                FuelRequest = new CurveRequest(fuelCurve, fCid),
                PowerContract = pCid,
                FuelContract = fCid
            };
        }

        public Quantity Mw(string amount) => new(D(amount), PowerSpec.Key);
        public Quantity FuelQ(string amount) => new(D(amount), FuelSpec.Key);
        public ThermalFuelTerms FuelTerms(string heatRate, string noLoad, string startup) =>
            new(new QuantityFactor(D(heatRate), FuelSpec.Key, EnergySpec.Key, QuantityFactor.Implementation), FuelQ(noLoad), FuelQ(startup));

        public ThermalTollTerms BuildTerms(
            string minOut = "40",
            string maxOut = "100",
            string rampUp = "60",
            string rampDown = "60",
            string startupMax = "60",
            string shutdownMax = "60",
            int minUpHours = 2,
            int minDownHours = 2,
            int leadHours = 1,
            int maxStarts = 4,
            string heatRate = "8",
            string noLoad = "40",
            string startupFuel = "120",
            int intervalMinutes = 60)
        {
            var from = Fixture.Utc("2040-01-01T00:00:00Z");
            var to = Fixture.Utc("2042-01-01T00:00:00Z");
            var fuel = FuelTerms(heatRate, noLoad, startupFuel);
            var facility = new ThermalFacilityParameters(
                new AssetVersionKey(new AssetKey(Fixture.Revision, "ccgt_unit_1"), from), to,
                ClockKey, Clock, intervalMinutes,
                PowerSpec, EnergySpec, FuelSpec,
                Mw(minOut), Mw(maxOut), D(rampUp), D(rampDown),
                Mw(startupMax), Mw(shutdownMax),
                TimeSpan.FromHours(minUpHours), TimeSpan.FromHours(minDownHours), TimeSpan.FromHours(leadHours),
                maxStarts, fuel, ThermalToll.Implementation);
            return new ThermalTollTerms(facility, fuel, ThermalTerminalPolicy.RequireMinimumTimesSatisfied, ThermalToll.NumericalPolicy);
        }

        public (ImmutableArray<ThermalTollExtrinsicIntervalSpec> Specs, ImmutableArray<ThermalDispatchInterval> Supplied, ThermalInitialState Initial)
            BuildHorizon(
                int hours,
                ThermalCommitment initialCommitment = ThermalCommitment.Offline,
                int elapsedMinutes = 240,
                string previousOutput = "0",
                int startsUsed = 0,
                Func<int, string>? availableMw = null,
                Func<int, (ThermalCommitment Comm, string Out, bool StartNotice)>? suppliedFn = null)
        {
            var compiled = new List<DeliveryInterval>(hours);
            var day = JanDay;
            while (compiled.Count < hours)
            {
                compiled.AddRange(PowerHours.Compile(day, day.AddDays(1), Clock, TimeOfUse.All(60), [], 60).Select(x => x.Delivery));
                day = day.AddDays(1);
            }
            var grid = compiled.Take(hours).ToArray();
            var payAt = new DateTimeOffset(new DateOnly(2041, 2, 20).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc));

            var specs = ImmutableArray.CreateBuilder<ThermalTollExtrinsicIntervalSpec>(hours);
            var supplied = ImmutableArray.CreateBuilder<ThermalDispatchInterval>(hours);
            for (var i = 0; i < hours; i++)
            {
                var avail = Mw(availableMw?.Invoke(i) ?? "100");
                specs.Add(new ThermalTollExtrinsicIntervalSpec(
                    grid[i], avail, PowerRequest, FuelRequest,
                    payAt, ValueTimingKind.UtcPaymentDay, payAt, ValueTimingKind.UtcPaymentDay));
                if (suppliedFn is not null)
                {
                    var (c, o, notice) = suppliedFn(i);
                    supplied.Add(new ThermalDispatchInterval(grid[i], c, Mw(o), avail, notice ? grid[i].Start.AddHours(-1) : null));
                }
                else
                {
                    var comm = initialCommitment;
                    var outMw = comm == ThermalCommitment.Online ? previousOutput : "0";
                    supplied.Add(new ThermalDispatchInterval(grid[i], comm, Mw(outMw), avail, null));
                }
            }
            var initial = new ThermalInitialState(grid[0].Start, initialCommitment, TimeSpan.FromMinutes(elapsedMinutes), Mw(previousOutput), startsUsed);
            return (specs.MoveToImmutable(), supplied.MoveToImmutable(), initial);
        }

        public ThermalTollExtrinsicMarks Marks(string powerVol, string fuelVol, string corr)
        {
            static string CanonVol(string text) =>
                SignedRatio.TryParse(text, out var r) ? r.Format(30, MidpointRounding.ToEven) : text;
            var pTarget = CurveVolatilityTermStructures.TargetId(Fixture.Revision.CatalogId, Fixture.Revision.RevisionId, PowerCurve.Code);
            var fTarget = CurveVolatilityTermStructures.TargetId(Fixture.Revision.CatalogId, Fixture.Revision.RevisionId, FuelCurve.Code);
            var pVol = new VolatilityInput(Guid.NewGuid(), CanonVol(powerVol), VolatilityInput.Annualized)
            {
                SurfaceId = pTarget,
                BucketMonth = JanMonth,
                SourceKind = VolatilityInput.CurveTermStructureSource
            };
            var fVol = new VolatilityInput(Guid.NewGuid(), CanonVol(fuelVol), VolatilityInput.Annualized)
            {
                SurfaceId = fTarget,
                BucketMonth = JanMonth,
                SourceKind = VolatilityInput.CurveTermStructureSource
            };
            var (c1, c2) = ThermalTollExtrinsicMarks.CanonicalPair(PowerCurve, FuelCurve);
            return new ThermalTollExtrinsicMarks(
                [new(PowerCurve, JanMonth, pVol), new(FuelCurve, JanMonth, fVol)],
                [new(c1, c2, JanMonth, corr, Guid.NewGuid())],
                ExerciseMarks.HeldLogReturn);
        }

        public ThermalTollExtrinsicValuationDetail Evaluate(ThermalTollExtrinsicInstrument instrument)
        {
            var build = Model.Build(Snapshot, instrument.Dependencies);
            var disc = new ExplicitDiscounting(D("1"), DiscountFactorSource.Undiscounted);
            return instrument.EvaluateDetail(build, disc);
        }
    }

    /// <summary>Supplies one composed extrinsic thermal tolling contract to the shared Instrument schedule contract check.</summary>
    internal static void InspectSchedules(Action<SidedInstrument, SideValuationContext> inspect)
    {
        var env = ThermalEnv.Create("55", "5");
        var terms = env.BuildTerms(minOut: "40", maxOut: "100", rampUp: "60", rampDown: "60",
            startupMax: "60", shutdownMax: "60", minUpHours: 2, minDownHours: 2, leadHours: 1, maxStarts: 2,
            heatRate: "8", noLoad: "20", startupFuel: "100");
        var (specs, supplied, initial) = env.BuildHorizon(6);
        var marks = env.Marks("0.45", "0.35", "0.5");
        var policy = ThermalTollExtrinsicPolicy.ForOneFactorSparkLattice(new(D("2.0"), 5));
        var instrument = ThermalTollExtrinsicInstrument.Compose(
            Guid.NewGuid(), terms, initial, supplied, env.RightSpec, env.PowerQuote, env.FuelQuote,
            "guaranteed", D("2.5"), specs, [], policy, marks);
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
        // Power = $55/MWh, Fuel = $5/MMBtu, HeatRate = 8 -> Spark spread = $15/MWh (in the money!)
        // Supplied plan stays offline (PV = 0), whereas optimal intrinsic starts and dispatches at max!
        var env = ThermalEnv.Create("55", "5");
        var terms = env.BuildTerms(minOut: "40", maxOut: "100", rampUp: "60", rampDown: "60",
            startupMax: "60", shutdownMax: "60", minUpHours: 2, minDownHours: 2, leadHours: 1, maxStarts: 2,
            heatRate: "8", noLoad: "20", startupFuel: "100");
        var (specs, supplied, initial) = env.BuildHorizon(12);
        var marks = env.Marks("0", "0", "0.5");

        var p1 = ThermalTollExtrinsicPolicy.ForOneFactorSparkLattice(new(D("2.0"), 5));
        var p2 = ThermalTollExtrinsicPolicy.ForTwoFactorLattice(new(D("2.0"), D("1.5"), 5));
        var p3 = ThermalTollExtrinsicPolicy.ForTwoFactorLsmc(new(D("2.0"), D("1.5"), 5, 256, 42, 2));

        ThermalTollExtrinsicValuationDetail Eval(ThermalTollExtrinsicPolicy pol) => env.Evaluate(
            ThermalTollExtrinsicInstrument.Compose(
                Guid.NewGuid(), terms, initial, supplied, env.RightSpec, env.PowerQuote, env.FuelQuote,
                "guaranteed", D("2.5"), specs, [], pol, marks));

        var d1 = Eval(p1);
        var d2 = Eval(p2);
        var d3 = Eval(p3);

        var intr = ToDouble(d1.IntrinsicPresentValue);
        var sup = ToDouble(d1.SuppliedPlanPresentValue);
        Near(0.0, sup, 1e-9, "offline supplied plan PV");
        if (intr <= 1000.0) throw new Exception($"Expected strong positive intrinsic PV on ITM spark spread, got {intr}.");
        Equal(d1.TotalPresentValue, d1.IntrinsicPresentValue, "1F zero-vol total == intrinsic");
        Equal(d2.TotalPresentValue, d2.IntrinsicPresentValue, "2F lattice zero-vol total == intrinsic");
        Equal(d3.TotalPresentValue, d3.IntrinsicPresentValue, "2F LSMC zero-vol total == intrinsic");
        Near(0.0, ToDouble(d1.ExtrinsicValue), 1e-9, "1F zero-vol extrinsic == 0");
        Near(0.0, ToDouble(d2.ExtrinsicValue), 1e-9, "2F lattice zero-vol extrinsic == 0");
        Near(0.0, ToDouble(d3.ExtrinsicValue), 1e-9, "2F LSMC zero-vol extrinsic == 0");
        Near(intr, ToDouble(d2.TotalPresentValue), 1e-9, "1F vs 2F zero-vol match");
        Near(intr, ToDouble(d3.TotalPresentValue), 1e-9, "1F vs LSMC zero-vol match");
        if (ToDouble(d1.ExpectedTotalStarts) != 1.0)
            throw new Exception($"Expected exactly 1 start on 12h ITM intrinsic dispatch, got {d1.ExpectedTotalStarts}.");
    }

    private static void SingleIntervalAnalyticalOracles()
    {
        // Unconstrained 1-hour thermal unit: 100 MW max, 0 minUp/minDown/lead, 0 noLoad, 0 startupFuel, 0 varCost.
        // Payoff = 100 * max(P - 8 * F, 0) at T = 40 days = 40/365 yr.
        var env = ThermalEnv.Create("40", "5"); // Exact ATM spark spread: 40 - 8*5 = 0!
        var terms = env.BuildTerms(minOut: "0", maxOut: "100", rampUp: "100", rampDown: "100",
            startupMax: "100", shutdownMax: "100", minUpHours: 0, minDownHours: 0, leadHours: 0, maxStarts: 1,
            heatRate: "8", noLoad: "0", startupFuel: "0");
        var (specs, supplied, initial) = env.BuildHorizon(1);
        var marks = env.Marks("0.50", "0.30", "0.40");

        var tYears = (specs[0].Interval.Start - BaseAt).Ticks / (365.0 * TimeSpan.TicksPerDay);
        // 1) Exact Margrabe exchange option oracle for 2F lognormal (strike = 0):
        //    sigma_M = sqrt(sigP^2 + sigF^2 - 2*rho*sigP*sigF), V = 100 * (F_P * N(d1) - H*F_F * N(d2))
        var sigM = Math.Sqrt(0.50 * 0.50 + 0.30 * 0.30 - 2.0 * 0.40 * 0.50 * 0.30);
        var volT = sigM * Math.Sqrt(tYears);
        var margrabeOracle = 100.0 * (40.0 * NormalCdf(0.5 * volT) - 40.0 * NormalCdf(-0.5 * volT));
        // Analytical ATM Margrabe Power Gamma = 100 * phi(d1) / (F_P * sigma_M * sqrt(T))
        var margrabeGammaOracle = 100.0 * NormalPdf(0.5 * volT) / (40.0 * volT);

        // 2) Exact Bachelier normal spread call oracle for 1F arithmetic spark spread:
        var sigS = 40.0 * sigM;
        var bachelierOracle = 100.0 * sigS * Math.Sqrt(tYears) * NormalPdf(0.0);
        // Note: under relative vol scaling sigma_S(F_P), local normal Gamma also includes d(sigma_S)/dF_P curvature.
        var inst1 = ThermalTollExtrinsicInstrument.Compose(
            Guid.NewGuid(), terms, initial, supplied, env.RightSpec, env.PowerQuote, env.FuelQuote,
            "guaranteed", default, specs, [],
            ThermalTollExtrinsicPolicy.ForOneFactorSparkLattice(new(D("1.5"), 2)), marks);

        var inst2 = ThermalTollExtrinsicInstrument.Compose(
            Guid.NewGuid(), terms, initial, supplied, env.RightSpec, env.PowerQuote, env.FuelQuote,
            "guaranteed", default, specs, [],
            ThermalTollExtrinsicPolicy.ForTwoFactorLattice(new(D("1.5"), D("1.0"), 2)), marks);

        var inst3 = ThermalTollExtrinsicInstrument.Compose(
            Guid.NewGuid(), terms, initial, supplied, env.RightSpec, env.PowerQuote, env.FuelQuote,
            "guaranteed", default, specs, [],
            ThermalTollExtrinsicPolicy.ForTwoFactorLsmc(new(D("1.5"), D("1.0"), 2, 8192, 12345, 2)), marks);

        var d1 = env.Evaluate(inst1);
        var d2 = env.Evaluate(inst2);
        var d3 = env.Evaluate(inst3);

        // Fine single-epoch quadrature delivers < 0.25% error vs closed-form Bachelier & Margrabe oracles.
        Near(bachelierOracle, ToDouble(d1.TotalPresentValue), bachelierOracle * 0.0025, "1F spark DP vs Bachelier ATM oracle");
        Near(margrabeOracle, ToDouble(d2.TotalPresentValue), margrabeOracle * 0.0025, "2F lattice DP vs Margrabe ATM oracle");
        Near(margrabeOracle, ToDouble(d3.TotalPresentValue), margrabeOracle * 0.025, "2F LSMC 8192 paths vs Margrabe ATM oracle");

        // Regression (Adversarial Finding #4): high-asymmetry mean reversion (alphaP = 20, alphaF = 1, rho = 0.80)
        // must NOT attenuate marked terminal correlation rho[0] over the lead interval [0, T_0]!
        var asymMarks = env.Marks("0.50", "0.50", "0.80");
        var sigMAsym = Math.Sqrt(0.50 * 0.50 + 0.50 * 0.50 - 2.0 * 0.80 * 0.50 * 0.50);
        var volTAsym = sigMAsym * Math.Sqrt(tYears);
        var margrabeAsym = 100.0 * (40.0 * NormalCdf(0.5 * volTAsym) - 40.0 * NormalCdf(-0.5 * volTAsym));

        var d2Asym = env.Evaluate(ThermalTollExtrinsicInstrument.Compose(
            Guid.NewGuid(), terms, initial, supplied, env.RightSpec, env.PowerQuote, env.FuelQuote,
            "guaranteed", default, specs, [],
            ThermalTollExtrinsicPolicy.ForTwoFactorLattice(new(D("20"), D("1"), 2)), asymMarks));
        var d3Asym = env.Evaluate(ThermalTollExtrinsicInstrument.Compose(
            Guid.NewGuid(), terms, initial, supplied, env.RightSpec, env.PowerQuote, env.FuelQuote,
            "guaranteed", default, specs, [],
            ThermalTollExtrinsicPolicy.ForTwoFactorLsmc(new(D("20"), D("1"), 2, 8192, 12345, 2)), asymMarks));
        Near(margrabeAsym, ToDouble(d2Asym.TotalPresentValue), margrabeAsym * 0.005, "2F lattice DP asymmetric alphaP=20/alphaF=1 vs Margrabe");
        Near(margrabeAsym, ToDouble(d3Asym.TotalPresentValue), margrabeAsym * 0.03, "2F LSMC asymmetric alphaP=20/alphaF=1 vs Margrabe");

        // Regression (Adversarial Finding #3): smooth finite-difference Power Gamma accuracy on single-interval 2F & 1F under $0.50 and $0.10 bumps!
        var build = env.Model.Build(env.Snapshot, inst2.Dependencies);
        var disc = new ExplicitDiscounting(D("1"), DiscountFactorSource.Undiscounted);
        var setup = new ValuationSetup(ValuationMeasure.PresentValue, ImmutableDictionary<Guid, FuturesMarketBinding>.Empty, disc);
        var powerUnit = PriceUnit.FromQuote(env.PowerQuote);
        foreach (var bumpText in new[] { "0.50", "0.10" })
        {
            var bump = new ConnectedRiskBump(CurveShockCoordinate.MarketQuote, new ParallelCurveTarget(env.PowerCurve), powerUnit, D(bumpText), ConnectedRiskBump.Convention);
            var port2 = ValuationPortfolio.FromTrades([new Trade(Guid.NewGuid(), Guid.NewGuid(), [new TradeInstrument(Guid.NewGuid(), inst2, inst2.UnitQuantity)])], setup);
            var prep2 = RiskEngine.PrepareConnected(build.Connected, build.PricingBindings, [port2], build, CancellationToken.None);
            var gamma2 = ToDouble(RiskEngine.CalculateExact(prep2, [bump], [], RiskEngine.ExactNumericalPolicy, detail: RiskDetail.Holdings)
                .Groups.Single().Factors[0].Totals.Single().Values.Gamma.Value);
            Near(margrabeGammaOracle, gamma2, margrabeGammaOracle * 0.08, $"2F single-interval ATM Power Gamma (bump={bumpText}) vs Margrabe oracle");

            var port1 = ValuationPortfolio.FromTrades([new Trade(Guid.NewGuid(), Guid.NewGuid(), [new TradeInstrument(Guid.NewGuid(), inst1, inst1.UnitQuantity)])], setup);
            var prep1 = RiskEngine.PrepareConnected(build.Connected, build.PricingBindings, [port1], build, CancellationToken.None);
            var gamma1 = ToDouble(RiskEngine.CalculateExact(prep1, [bump], [], RiskEngine.ExactNumericalPolicy, detail: RiskDetail.Holdings)
                .Groups.Single().Factors[0].Totals.Single().Values.Gamma.Value);
            if (gamma1 <= margrabeGammaOracle * 0.5 || gamma1 >= margrabeGammaOracle * 1.6)
                throw new Exception($"1F single-interval ATM Power Gamma (bump={bumpText}) out of analytical range: got {gamma1}, oracle~{margrabeGammaOracle}.");
        }
    }

    private static void PhysicalConstraintsAndForcedOutage()
    {
        var env = ThermalEnv.Create("44", "5"); // Spark = +4, moderate vol creates rich cycling optionality
        var marks = env.Marks("0.45", "0.25", "0.30");
        var pol = ThermalTollExtrinsicPolicy.ForTwoFactorLattice(new(D("3.0"), D("2.0"), 4));

        // Flexible baseline vs constrained plant (longer min up/down, startup lead, tighter ramp, capped starts).
        var flexTerms = env.BuildTerms(minOut: "40", maxOut: "100", rampUp: "60", rampDown: "60",
            startupMax: "100", shutdownMax: "100", minUpHours: 1, minDownHours: 1, leadHours: 0, maxStarts: 10,
            heatRate: "8", noLoad: "10", startupFuel: "50");
        var tightTerms = env.BuildTerms(minOut: "40", maxOut: "100", rampUp: "20", rampDown: "20",
            startupMax: "50", shutdownMax: "50", minUpHours: 4, minDownHours: 4, leadHours: 2, maxStarts: 1,
            heatRate: "8", noLoad: "10", startupFuel: "50");

        var (specs, supplied, initial) = env.BuildHorizon(12, elapsedMinutes: 480);
        var dFlex = env.Evaluate(ThermalTollExtrinsicInstrument.Compose(
            Guid.NewGuid(), flexTerms, initial, supplied, env.RightSpec, env.PowerQuote, env.FuelQuote,
            "guaranteed", D("1"), specs, [], pol, marks));
        var dTight = env.Evaluate(ThermalTollExtrinsicInstrument.Compose(
            Guid.NewGuid(), tightTerms, initial, supplied, env.RightSpec, env.PowerQuote, env.FuelQuote,
            "guaranteed", D("1"), specs, [], pol, marks));

        if (ToDouble(dTight.TotalPresentValue) >= ToDouble(dFlex.TotalPresentValue))
            throw new Exception($"Tighter thermal constraints must reduce stochastic PV: tight={dTight.TotalPresentValue}, flex={dFlex.TotalPresentValue}.");
        if (ToDouble(dTight.ExpectedTotalStarts) > 1.0 + 1e-6)
            throw new Exception($"Expected starts must respect MaximumStarts=1, got {dTight.ExpectedTotalStarts}.");

        // Regression (Adversarial Finding #2): MinimumOutput == MaximumOutput > ShutdownMaximumOutput while initially online.
        // ThermalToll.Evaluate forbids shutting down because 100 MW > ShutdownMaximumOutput (60 MW) — solver must NEVER shut down!
        var deeplyOtmEnv = ThermalEnv.Create("10", "5"); // Spark = 10 - 40 = -30/MWh
        var noStopTerms = deeplyOtmEnv.BuildTerms(minOut: "100", maxOut: "100", rampUp: "0", rampDown: "0",
            startupMax: "100", shutdownMax: "60", minUpHours: 1, minDownHours: 1, leadHours: 0, maxStarts: 2,
            heatRate: "8", noLoad: "0", startupFuel: "0");
        var (nsSpecs, nsSupplied, nsInit) = deeplyOtmEnv.BuildHorizon(4,
            initialCommitment: ThermalCommitment.Online, elapsedMinutes: 240, previousOutput: "100");
        var nsMarks = deeplyOtmEnv.Marks("0", "0", "0.2");
        var nsRes = deeplyOtmEnv.Evaluate(ThermalTollExtrinsicInstrument.Compose(
            Guid.NewGuid(), noStopTerms, nsInit, nsSupplied, deeplyOtmEnv.RightSpec, deeplyOtmEnv.PowerQuote, deeplyOtmEnv.FuelQuote,
            "guaranteed", default, nsSpecs, [], ThermalTollExtrinsicPolicy.ForOneFactorSparkLattice(new(D("2"), 2)), nsMarks));
        for (var h = 0; h < 4; h++)
            Near(1.0, ToDouble(nsRes.ExpectedIntervals[h].ExpectedOnlineProbability), 1e-9, $"minOut==maxOut>shutdownMax must stay online at h={h}");
        Near(-12000.0, ToDouble(nsRes.TotalPresentValue), 1e-6, "minOut==maxOut>shutdownMax must realize full -12000 forced-online loss");

        // Regression (Adversarial Finding #10): tight ramp where initial PreviousOutput (53 MW) and ShutdownMaximumOutput (47 MW)
        // lie strictly between uniform dispatchLevels=2 endpoints (40 MW, 100 MW) must remain feasible via anchored ladder levels!
        var anchorTerms = env.BuildTerms(minOut: "40", maxOut: "100", rampUp: "6", rampDown: "6",
            startupMax: "47", shutdownMax: "47", minUpHours: 1, minDownHours: 1, leadHours: 0, maxStarts: 2,
            heatRate: "8", noLoad: "0", startupFuel: "0");
        var (ancSpecs, ancSupplied, ancInit) = env.BuildHorizon(4,
            initialCommitment: ThermalCommitment.Online, elapsedMinutes: 120, previousOutput: "53",
            suppliedFn: h => (ThermalCommitment.Online, h == 0 ? "53" : "47", false));
        var ancRes = env.Evaluate(ThermalTollExtrinsicInstrument.Compose(
            Guid.NewGuid(), anchorTerms, ancInit, ancSupplied, env.RightSpec, env.PowerQuote, env.FuelQuote,
            "guaranteed", default, ancSpecs, [], ThermalTollExtrinsicPolicy.ForOneFactorSparkLattice(new(D("2"), 2)), marks));
        if (ToDouble(ancRes.TotalPresentValue) < ToDouble(ancRes.SuppliedPlanPresentValue) - 1e-6)
            throw new Exception($"Anchored ladder must be feasible and at least as valuable as supplied plan: got {ancRes.TotalPresentValue} vs {ancRes.SuppliedPlanPresentValue}.");

        // The opening 53 MW is the only feasible output in every hour, including after the first transition.
        var fixedTerms = env.BuildTerms(minOut: "40", maxOut: "100", rampUp: "0", rampDown: "0",
            startupMax: "47", shutdownMax: "47", minUpHours: 1, minDownHours: 1, leadHours: 0, maxStarts: 2,
            heatRate: "8", noLoad: "0", startupFuel: "0");
        var (fixedSpecs, fixedPlan, fixedState) = env.BuildHorizon(4,
            initialCommitment: ThermalCommitment.Online, elapsedMinutes: 120, previousOutput: "53",
            suppliedFn: _ => (ThermalCommitment.Online, "53", false));
        var fixedResult = env.Evaluate(ThermalTollExtrinsicInstrument.Compose(
            Guid.NewGuid(), fixedTerms, fixedState, fixedPlan, env.RightSpec, env.PowerQuote, env.FuelQuote,
            "guaranteed", default, fixedSpecs, [], ThermalTollExtrinsicPolicy.ForOneFactorSparkLattice(new(D("2"), 2)), env.Marks("0", "0", "0.2")));
        Near(4 * 53 * (44 - 8 * 5), ToDouble(fixedResult.TotalPresentValue), 1e-6, "Four hours of fixed output at the opening level");
        foreach (var hour in fixedResult.ExpectedIntervals)
            Near(53, ToDouble(hour.ExpectedOutputMw), 1e-9, "Zero ramp must preserve opening output");

        // Forced outage at hours 4 & 5 (Available = 0 MW < MinimumOutput 40 MW).
        var (outageSpecs, outageSupplied, outageInit) = env.BuildHorizon(12, elapsedMinutes: 480,
            availableMw: h => h is 4 or 5 ? "0" : "100");
        foreach (var modelPolicy in new[]
        {
            ThermalTollExtrinsicPolicy.ForOneFactorSparkLattice(new(D("3.0"), 4)),
            ThermalTollExtrinsicPolicy.ForTwoFactorLattice(new(D("3.0"), D("2.0"), 4)),
            ThermalTollExtrinsicPolicy.ForTwoFactorLsmc(new(D("3.0"), D("2.0"), 4, 256, 77, 2))
        })
        {
            var res = env.Evaluate(ThermalTollExtrinsicInstrument.Compose(
                Guid.NewGuid(), flexTerms, outageInit, outageSupplied, env.RightSpec, env.PowerQuote, env.FuelQuote,
                "guaranteed", D("1"), outageSpecs, [], modelPolicy, marks));
            for (var h = 4; h <= 5; h++)
            {
                Near(0.0, ToDouble(res.ExpectedIntervals[h].ExpectedOutputMw), 1e-9, $"{modelPolicy.Model} forced outage h={h} output");
                Near(0.0, ToDouble(res.ExpectedIntervals[h].ExpectedOnlineProbability), 1e-9, $"{modelPolicy.Model} forced outage h={h} online");
            }
        }

        // Terminal infeasibility: minDown = 6h on 4h horizon with 0 elapsed offline -> ThermalToll.Evaluate rejects.
        var (badSpecs, badSupplied, badInit) = env.BuildHorizon(4,
            initialCommitment: ThermalCommitment.Offline, elapsedMinutes: 0, previousOutput: "0",
            availableMw: _ => "100");
        var impossibleTerms = env.BuildTerms(minUpHours: 2, minDownHours: 6, leadHours: 0);
        Reject("thermal_terminal", () => ThermalTollExtrinsicInstrument.Compose(
            Guid.NewGuid(), impossibleTerms, badInit, badSupplied, env.RightSpec, env.PowerQuote, env.FuelQuote,
            "guaranteed", default, badSpecs, [], pol, marks));
    }

    private static void CorrelationVolMonotonicityAndNegativeSpark()
    {
        var env = ThermalEnv.Create("42", "5"); // Near-ATM spark spread = +2
        var terms = env.BuildTerms(minOut: "40", maxOut: "100", rampUp: "60", rampDown: "60",
            startupMax: "60", shutdownMax: "60", minUpHours: 2, minDownHours: 2, leadHours: 1, maxStarts: 4,
            heatRate: "8", noLoad: "15", startupFuel: "80");
        var (specs, supplied, initial) = env.BuildHorizon(12, elapsedMinutes: 300);

        // Sweep correlation across [-1.0, -0.98, -0.5, 0.0, 0.5, 0.98, 1.0] for both 1F spark and 2F Fréchet-Hoeffding DP!
        var rhos = new[] { "-1", "-0.98", "-0.5", "0", "0.5", "0.98", "1" };
        double prev1F = double.PositiveInfinity, prev2F = double.PositiveInfinity;
        foreach (var r in rhos)
        {
            var m = env.Marks("0.45", "0.35", r);
            var d1 = env.Evaluate(ThermalTollExtrinsicInstrument.Compose(
                Guid.NewGuid(), terms, initial, supplied, env.RightSpec, env.PowerQuote, env.FuelQuote,
                "guaranteed", D("1"), specs, [], ThermalTollExtrinsicPolicy.ForOneFactorSparkLattice(new(D("2.5"), 3)), m));
            var d2 = env.Evaluate(ThermalTollExtrinsicInstrument.Compose(
                Guid.NewGuid(), terms, initial, supplied, env.RightSpec, env.PowerQuote, env.FuelQuote,
                "guaranteed", D("1"), specs, [], ThermalTollExtrinsicPolicy.ForTwoFactorLattice(new(D("2.5"), D("1.5"), 3)), m));

            var v1 = ToDouble(d1.TotalPresentValue);
            var v2 = ToDouble(d2.TotalPresentValue);
            if (ToDouble(d1.ExtrinsicValue) < -1e-6) throw new Exception($"1F extrinsic must be >= 0 at rho={r}, got {d1.ExtrinsicValue}.");
            if (ToDouble(d2.ExtrinsicValue) < -1e-6) throw new Exception($"2F extrinsic must be >= 0 at rho={r}, got {d2.ExtrinsicValue}.");
            if (v1 > prev1F + 1e-6) throw new Exception($"1F PV must decrease with correlation: rho={r} gave {v1} > prev {prev1F}.");
            if (v2 > prev2F + 1e-6) throw new Exception($"2F PV must decrease with correlation: rho={r} gave {v2} > prev {prev2F}.");
            prev1F = v1;
            prev2F = v2;
        }

        // Vol monotonicity: raising power vol from 0.20 -> 0.55 strictly increases PV across all 3 models.
        var mLo = env.Marks("0.20", "0.25", "0.35");
        var mHi = env.Marks("0.55", "0.25", "0.35");
        foreach (var pol in new[]
        {
            ThermalTollExtrinsicPolicy.ForOneFactorSparkLattice(new(D("2.5"), 3)),
            ThermalTollExtrinsicPolicy.ForTwoFactorLattice(new(D("2.5"), D("1.5"), 3)),
            ThermalTollExtrinsicPolicy.ForTwoFactorLsmc(new(D("2.5"), D("1.5"), 3, 1024, 99, 2))
        })
        {
            var lo = ToDouble(env.Evaluate(ThermalTollExtrinsicInstrument.Compose(
                Guid.NewGuid(), terms, initial, supplied, env.RightSpec, env.PowerQuote, env.FuelQuote,
                "guaranteed", D("1"), specs, [], pol, mLo)).TotalPresentValue);
            var hi = ToDouble(env.Evaluate(ThermalTollExtrinsicInstrument.Compose(
                Guid.NewGuid(), terms, initial, supplied, env.RightSpec, env.PowerQuote, env.FuelQuote,
                "guaranteed", D("1"), specs, [], pol, mHi)).TotalPresentValue);
            if (hi <= lo) throw new Exception($"{pol.Model} PV must increase strictly in power vol: lo={lo}, hi={hi}.");
        }

        // Negative forward spark spread (-$12/MWh) with strictly positive forwards ($28 power, $5 gas, HR=8):
        // all three models succeed natively and capture strictly positive optionality above 0 intrinsic!
        var negSparkEnv = ThermalEnv.Create("28", "5");
        var negSparkTerms = negSparkEnv.BuildTerms(noLoad: "10", startupFuel: "40");
        var (nsSpecs, nsSupplied, nsInit) = negSparkEnv.BuildHorizon(6, elapsedMinutes: 300);
        var nsMarks = negSparkEnv.Marks("0.60", "0.35", "0.20");
        foreach (var pol in new[]
        {
            ThermalTollExtrinsicPolicy.ForOneFactorSparkLattice(new(D("2"), 3)),
            ThermalTollExtrinsicPolicy.ForTwoFactorLattice(new(D("2"), D("1"), 3)),
            ThermalTollExtrinsicPolicy.ForTwoFactorLsmc(new(D("2"), D("1"), 3, 512, 7, 2))
        })
        {
            var res = negSparkEnv.Evaluate(ThermalTollExtrinsicInstrument.Compose(
                Guid.NewGuid(), negSparkTerms, nsInit, nsSupplied, negSparkEnv.RightSpec, negSparkEnv.PowerQuote, negSparkEnv.FuelQuote,
                "guaranteed", default, nsSpecs, [], pol, nsMarks));
            if (ToDouble(res.TotalPresentValue) < 0.0)
                throw new Exception($"{pol.Model} negative spark spread with positive forwards must stay >= 0, got {res.TotalPresentValue}.");
        }

        // Regression (Adversarial Finding #1): non-positive forward power or fuel price MUST be refused across ALL THREE models
        // calibrated to relative log-return volatility marks (curve_marks_log_return_held_v1)!
        foreach (var (badPower, badFuel) in new[] { ("-5", "4"), ("0", "4"), ("40", "0") })
        {
            var negEnv = ThermalEnv.Create(badPower, badFuel);
            var negTerms = negEnv.BuildTerms();
            var (negSpecs, negSupplied, negInit) = negEnv.BuildHorizon(6, elapsedMinutes: 300);
            var negMarks = negEnv.Marks("0.60", "0.30", "0.20");
            Reject("thermal_toll_extrinsic_price", () => negEnv.Evaluate(ThermalTollExtrinsicInstrument.Compose(
                Guid.NewGuid(), negTerms, negInit, negSupplied, negEnv.RightSpec, negEnv.PowerQuote, negEnv.FuelQuote,
                "guaranteed", default, negSpecs, [], ThermalTollExtrinsicPolicy.ForOneFactorSparkLattice(new(D("2"), 3)), negMarks)));
            Reject("thermal_toll_extrinsic_price", () => negEnv.Evaluate(ThermalTollExtrinsicInstrument.Compose(
                Guid.NewGuid(), negTerms, negInit, negSupplied, negEnv.RightSpec, negEnv.PowerQuote, negEnv.FuelQuote,
                "guaranteed", default, negSpecs, [], ThermalTollExtrinsicPolicy.ForTwoFactorLattice(new(D("2"), D("1"), 3)), negMarks)));
            Reject("thermal_toll_extrinsic_price", () => negEnv.Evaluate(ThermalTollExtrinsicInstrument.Compose(
                Guid.NewGuid(), negTerms, negInit, negSupplied, negEnv.RightSpec, negEnv.PowerQuote, negEnv.FuelQuote,
                "guaranteed", default, negSpecs, [], ThermalTollExtrinsicPolicy.ForTwoFactorLsmc(new(D("2"), D("1"), 3, 256, 7, 2)), negMarks)));
        }
    }

    private static void TwoFactorLsmcDeterminismAndConvergence()
    {
        var env = ThermalEnv.Create("44", "5");
        var terms = env.BuildTerms(minOut: "40", maxOut: "100", rampUp: "60", rampDown: "60",
            startupMax: "60", shutdownMax: "60", minUpHours: 2, minDownHours: 2, leadHours: 1, maxStarts: 4,
            heatRate: "8", noLoad: "20", startupFuel: "100");
        var (specs, supplied, initial) = env.BuildHorizon(12, elapsedMinutes: 300);
        var marks = env.Marks("0.50", "0.30", "0.35");

        var dp = env.Evaluate(ThermalTollExtrinsicInstrument.Compose(
            Guid.NewGuid(), terms, initial, supplied, env.RightSpec, env.PowerQuote, env.FuelQuote,
            "guaranteed", D("1.5"), specs, [], ThermalTollExtrinsicPolicy.ForTwoFactorLattice(new(D("3.0"), D("1.5"), 4)), marks));

        var lsmcPol = ThermalTollExtrinsicPolicy.ForTwoFactorLsmc(new(D("3.0"), D("1.5"), 4, 2048, 20261208, 2));
        var lsmc1 = env.Evaluate(ThermalTollExtrinsicInstrument.Compose(
            Guid.NewGuid(), terms, initial, supplied, env.RightSpec, env.PowerQuote, env.FuelQuote,
            "guaranteed", D("1.5"), specs, [], lsmcPol, marks));
        var lsmc2 = env.Evaluate(ThermalTollExtrinsicInstrument.Compose(
            Guid.NewGuid(), terms, initial, supplied, env.RightSpec, env.PowerQuote, env.FuelQuote,
            "guaranteed", D("1.5"), specs, [], lsmcPol, marks));

        Equal(lsmc1.TotalPresentValue, lsmc2.TotalPresentValue, "LSMC bit-exact seed repeatability");
        Equal(lsmc1.ExpectedTotalEnergyMwh, lsmc2.ExpectedTotalEnergyMwh, "LSMC bit-exact expected energy");

        var dpVal = ToDouble(dp.TotalPresentValue);
        var lsmcVal = ToDouble(lsmc1.TotalPresentValue);
        var relDiff = Math.Abs(lsmcVal - dpVal) / Math.Max(1.0, Math.Abs(dpVal));
        if (relDiff > 0.08)
            throw new Exception($"2F out-of-sample LSMC (2048 paths) diverged from 2F Lattice DP: DP={dpVal:F2}, LSMC={lsmcVal:F2}, relDiff={relDiff:P2}.");

        // Verify linear basis order = 1 also runs cleanly.
        var lsmcLin = env.Evaluate(ThermalTollExtrinsicInstrument.Compose(
            Guid.NewGuid(), terms, initial, supplied, env.RightSpec, env.PowerQuote, env.FuelQuote,
            "guaranteed", D("1.5"), specs, [], ThermalTollExtrinsicPolicy.ForTwoFactorLsmc(new(D("3.0"), D("1.5"), 4, 512, 20261208, 1)), marks));
        if (ToDouble(lsmcLin.TotalPresentValue) <= ToDouble(lsmcLin.IntrinsicPresentValue))
            throw new Exception($"Linear-basis 2F LSMC should capture positive extrinsic value, got total={lsmcLin.TotalPresentValue}, intr={lsmcLin.IntrinsicPresentValue}.");
    }

    // Greeks reprice the day a dozen times in one request. A binding notice needs one block per hour,
    // so memory must follow the largest block and not the number of blocks.
    private static void HourlyNoticeWorkingMemory()
    {
        const long limit = 64L << 20;
        var env = ThermalEnv.Create("55", "5");
        var terms = env.BuildTerms(leadHours: 1, maxStarts: 3, heatRate: "8.5", noLoad: "10", startupFuel: "40");
        var (specs, supplied, initial) = env.BuildHorizon(24);
        var instrument = ThermalTollExtrinsicInstrument.Compose(
            Guid.NewGuid(), terms, initial, supplied, env.RightSpec, env.PowerQuote, env.FuelQuote,
            "guaranteed", default, specs, [], ThermalTollExtrinsicPolicy.ForTwoFactorLattice(new(D("2.5"), D("1.25"), 5)),
            env.Marks("0.55", "0.40", "0.35"));
        Equal(24, env.Evaluate(instrument).Work.LatticeEpochs, "one price block per hour of notice");

        var setup = new ValuationSetup(ValuationMeasure.PresentValue,
            ImmutableDictionary<Guid, FuturesMarketBinding>.Empty,
            new ExplicitDiscounting(D("1"), DiscountFactorSource.Undiscounted));
        var portfolio = ValuationPortfolio.FromTrades(
            [new Trade(Guid.NewGuid(), Guid.NewGuid(), [new TradeInstrument(Guid.NewGuid(), instrument, instrument.UnitQuantity)])],
            setup);
        var prepared = RiskEngine.Prepare(env.Model, env.Snapshot, [portfolio]);
        var context = new UnitValuationContext(env.Snapshot, setup, prepared.Market.Pricing, prepared.Contracts[0][0]).SideContext();
        var before = GC.GetTotalAllocatedBytes(true);
        instrument.ExtrinsicSide.PV(context);
        var allocated = GC.GetTotalAllocatedBytes(true) - before;
        if (allocated > limit)
            throw new Exception($"One repricing allocated {allocated >> 20} MB, above {limit >> 20} MB.");
    }

    // A short notice needs many price blocks, so the 2F lattice reaches its work limit early. The detail
    // also prices waiting at the opening, which doubles the work. docs/structured-power-trading.md states
    // these limits for users who choose a model.
    private static void ShortNoticeHorizonLimit()
    {
        var env = ThermalEnv.Create("55", "5");
        var lattice = ThermalTollExtrinsicPolicy.ForTwoFactorLattice(new(D("2.5"), D("1.25"), 2));
        var lsmc = ThermalTollExtrinsicPolicy.ForTwoFactorLsmc(new(D("2.5"), D("1.25"), 2, 256, 42, 1));
        ThermalTollExtrinsicInstrument Toll(ThermalTollExtrinsicPolicy policy, int hours, int leadHours)
        {
            var terms = env.BuildTerms(leadHours: leadHours, minUpHours: 4, minDownHours: 4, maxStarts: 400,
                rampUp: "100", rampDown: "100", startupMax: "100", shutdownMax: "100");
            var (specs, supplied, initial) = env.BuildHorizon(hours, elapsedMinutes: 1440);
            return ThermalTollExtrinsicInstrument.Compose(Guid.NewGuid(), terms, initial, supplied,
                env.RightSpec, env.PowerQuote, env.FuelQuote, "guaranteed", default, specs, [], policy,
                env.Marks("0.55", "0.40", "0.35"));
        }
        ThermalTollExtrinsicWork Work(ThermalTollExtrinsicPolicy policy, int hours, int leadHours) =>
            env.Evaluate(Toll(policy, hours, leadHours)).Work;
        // The blotter and Portfolio Risk read the present value alone.
        void Value(int hours, int leadHours)
        {
            var toll = Toll(lattice, hours, leadHours);
            var setup = new ValuationSetup(ValuationMeasure.PresentValue,
                ImmutableDictionary<Guid, FuturesMarketBinding>.Empty,
                new ExplicitDiscounting(D("1"), DiscountFactorSource.Undiscounted));
            var portfolio = ValuationPortfolio.FromTrades(
                [new Trade(Guid.NewGuid(), Guid.NewGuid(), [new TradeInstrument(Guid.NewGuid(), toll, toll.UnitQuantity)])], setup);
            var prepared = RiskEngine.Prepare(env.Model, env.Snapshot, [portfolio]);
            toll.ExtrinsicSide.PV(new UnitValuationContext(env.Snapshot, setup, prepared.Market.Pricing,
                prepared.Contracts[0][0]).SideContext());
        }

        Value(72, 1);
        Value(96, 4);
        Reject("thermal_toll_extrinsic_work", () => Value(96, 1));
        Reject("thermal_toll_extrinsic_work", () => Value(120, 4));
        Equal(48, Work(lattice, 48, 1).LatticeEpochs, "two days with a one-hour notice");
        Equal(18, Work(lattice, 72, 4).LatticeEpochs, "three days with a four-hour notice");
        Equal(8, Work(lattice, 168, 0).LatticeEpochs, "a week without notice");
        foreach (var (hours, leadHours) in new[] { (72, 1), (96, 4) })
        {
            try { Work(lattice, hours, leadHours); }
            catch (MarketDataException error) when (error.Code == "thermal_toll_extrinsic_work")
            {
                if (!error.Message.Contains("startup notice") || !error.Message.Contains("thermal_toll_2f_lsmc_v1"))
                    throw new Exception($"The refusal must name the notice and the alternative model: {error.Message}");
                Equal(hours, Work(lsmc, hours, leadHours).Intervals, "2F LSMC prices the refused horizon");
                continue;
            }
            throw new Exception($"Expected the work limit for {hours} hours with a {leadHours}-hour notice.");
        }
    }

    private static void SharedRiskEngineGreeksAndAccessFee()
    {
        var env = ThermalEnv.Create("44", "5");
        var terms = env.BuildTerms(minOut: "40", maxOut: "100", rampUp: "60", rampDown: "60",
            startupMax: "60", shutdownMax: "60", minUpHours: 2, minDownHours: 2, leadHours: 1, maxStarts: 4,
            heatRate: "8", noLoad: "15", startupFuel: "80");
        var (specs, supplied, initial) = env.BuildHorizon(8, elapsedMinutes: 300);
        var marks = env.Marks("0.45", "0.30", "0.35");
        var feePayAt = new DateTimeOffset(new DateOnly(2041, 2, 20).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc));
        ImmutableArray<ThermalTollFixedFeeItem> fees = [new("access_fee", D("-1"), D("500"), feePayAt, ValueTimingKind.UtcPaymentDay)];

        var inst = ThermalTollExtrinsicInstrument.Compose(
            Guid.NewGuid(), terms, initial, supplied, env.RightSpec, env.PowerQuote, env.FuelQuote,
            "guaranteed", D("1"), specs, fees,
            ThermalTollExtrinsicPolicy.ForTwoFactorLattice(new(D("2.5"), D("1.5"), 3)), marks);

        var build = env.Model.Build(env.Snapshot, inst.Dependencies);
        var disc = new ExplicitDiscounting(D("1"), DiscountFactorSource.Undiscounted);
        var detail = inst.EvaluateDetail(build, disc);
        Near(-500.0, ToDouble(detail.AccessFeePresentValue), 1e-9, "access fee PV");
        Near(ToDouble(detail.OperatingPresentValue) - 500.0, ToDouble(detail.TotalPresentValue), 1e-9, "total == operating + access fee");

        var bookId = Guid.NewGuid();
        var tradeId = Guid.NewGuid();
        var bindingId = Guid.NewGuid();
        var setup = new ValuationSetup(ValuationMeasure.PresentValue, ImmutableDictionary<Guid, FuturesMarketBinding>.Empty, disc);
        var portfolio = ValuationPortfolio.FromTrades([new Trade(tradeId, bookId, [new TradeInstrument(bindingId, inst, inst.UnitQuantity)])], setup);
        var prepared = RiskEngine.PrepareConnected(build.Connected, build.PricingBindings, [portfolio], build, CancellationToken.None);

        var powerUnit = PriceUnit.FromQuote(env.PowerQuote);
        var fuelUnit = PriceUnit.FromQuote(env.FuelQuote);
        var powerBump = new ConnectedRiskBump(CurveShockCoordinate.MarketQuote, new ParallelCurveTarget(env.PowerCurve), powerUnit, D("0.50"), ConnectedRiskBump.Convention);
        var fuelBump = new ConnectedRiskBump(CurveShockCoordinate.MarketQuote, new ParallelCurveTarget(env.FuelCurve), fuelUnit, D("0.10"), ConnectedRiskBump.Convention);

        var pTarget = CurveVolatilityTermStructures.TargetId(env.Fixture.Revision.CatalogId, env.Fixture.Revision.RevisionId, env.PowerCurve.Code);
        var fTarget = CurveVolatilityTermStructures.TargetId(env.Fixture.Revision.CatalogId, env.Fixture.Revision.RevisionId, env.FuelCurve.Code);
        var pVegaBump = new ConnectedVolatilityBump(pTarget, VolSurfaceShockDefault.Absolute, D("0.02"), ConnectedVolatilityBump.AbsoluteConvention) { BucketMonth = JanMonth };
        var fVegaBump = new ConnectedVolatilityBump(fTarget, VolSurfaceShockDefault.Absolute, D("0.02"), ConnectedVolatilityBump.AbsoluteConvention) { BucketMonth = JanMonth };

        var risk = RiskEngine.CalculateExact(prepared, [powerBump, fuelBump], [pVegaBump, fVegaBump], RiskEngine.ExactNumericalPolicy, detail: RiskDetail.Holdings);
        var group = risk.Groups.Single();
        Equal(detail.TotalPresentValue, group.BasePositions.Single().Value, "RiskEngine base PV == EvaluateDetail TotalPresentValue");

        var pRisk = group.Factors[0].Totals.Single().Values;
        var fRisk = group.Factors[1].Totals.Single().Values;
        var pVega = group.VolatilityFactors[0].Totals.Single().Values;
        var fVega = group.VolatilityFactors[1].Totals.Single().Values;

        var pDelta = ToDouble(pRisk.Delta.Value);
        var pGamma = ToDouble(pRisk.Gamma.Value);
        var fDelta = ToDouble(fRisk.Delta.Value);
        var fGamma = ToDouble(fRisk.Gamma.Value);
        var pv = ToDouble(pVega.Sensitivity.Value);
        var fv = ToDouble(fVega.Sensitivity.Value);

        if (pDelta <= 0.0) throw new Exception($"Expected positive Power Delta, got {pDelta}.");
        if (fDelta >= 0.0) throw new Exception($"Expected negative Fuel Delta, got {fDelta}.");
        if (pGamma <= 0.0) throw new Exception($"Expected positive Power Gamma (convex dispatch optionality), got {pGamma}.");
        if (fGamma <= 0.0) throw new Exception($"Expected positive Fuel Gamma, got {fGamma}.");
        if (pv <= 0.0) throw new Exception($"Expected positive Power Vega, got {pv}.");
        if (fv <= 0.0) throw new Exception($"Expected positive Fuel Vega, got {fv}.");

        // Joint Vanna (Power x PowerVol) and Volga (PowerVol x PowerVol) via RiskEngine.CalculateFiniteDifferences.
        var priceAxis = new ConnectedSensitivityAxis(
            "thermal_power",
            new PriceSensitivityInput(powerBump),
            new(D("5"), D("0.10")), new(D("25"), D("0.10")));
        var volAxis = new ConnectedSensitivityAxis(
            "thermal_power_vol",
            new ParallelVolatilitySensitivityInput(pTarget, D("0.02"), VolSurfaceShockDefault.Absolute, ParallelVolatilitySensitivityInput.Convention)
            { BucketMonth = JanMonth },
            new(D("5"), D("0.10")), new(D("50"), D("0.10")));
        var vannaSpec = new ConnectedMixedSensitivity("thermal_vanna", "thermal_power", "thermal_power_vol", new(D("50"), D("0.10")));
        var fd = RiskEngine.CalculateFiniteDifferences(
            prepared,
            new(ConnectedFiniteDifferenceRequest.HalfNominalDouble, [priceAxis, volAxis], [vannaSpec]),
            RiskEngine.ExactNumericalPolicy,
            detail: RiskDetail.Holdings);
        var volga = fd.Derivatives.Single(d => d.Id == "thermal_power_vol" && d.Formula == RiskEngine.CentralGamma);
        var vanna = fd.Derivatives.Single(d => d.Id == "thermal_vanna" && d.Formula == RiskEngine.CentralMixedGamma);
        Equal(2, volga.FactorUnits.Length, "volga has 2 volatility units");
        Equal(2, vanna.FactorUnits.Length, "vanna has 1 price + 1 volatility unit");
    }

    private static void CompositionIdentityAndRefusals()
    {
        var env = ThermalEnv.Create("44", "5");
        var terms = env.BuildTerms();
        var (specs, supplied, initial) = env.BuildHorizon(6, elapsedMinutes: 300);
        var (_, suppliedOnline, _) = env.BuildHorizon(6, elapsedMinutes: 300,
            suppliedFn: h => h == 0
                ? (ThermalCommitment.Online, "60", true)
                : (ThermalCommitment.Online, "100", false));
        var marks1 = env.Marks("0.40", "0.25", "0.30");
        var marks2 = env.Marks("0.45", "0.25", "0.30");
        var feePayAt = new DateTimeOffset(new DateOnly(2041, 2, 20).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc));

        var pol1 = ThermalTollExtrinsicPolicy.ForOneFactorSparkLattice(new(D("2"), 3));
        var pol2 = ThermalTollExtrinsicPolicy.ForTwoFactorLattice(new(D("2"), D("1"), 3));
        var pol3 = ThermalTollExtrinsicPolicy.ForTwoFactorLsmc(new(D("2"), D("1"), 3, 256, 42, 2));

        var id1 = Guid.NewGuid();
        var inst1 = ThermalTollExtrinsicInstrument.Compose(id1, terms, initial, supplied, env.RightSpec, env.PowerQuote, env.FuelQuote, "guaranteed", D("1"), specs, [], pol1, marks1);
        var inst1Dup = ThermalTollExtrinsicInstrument.Compose(Guid.NewGuid(), terms, initial, supplied, env.RightSpec, env.PowerQuote, env.FuelQuote, "guaranteed", D("1"), specs, [], pol1, marks1);
        var inst1DiffSupplied = ThermalTollExtrinsicInstrument.Compose(Guid.NewGuid(), terms, initial, suppliedOnline, env.RightSpec, env.PowerQuote, env.FuelQuote, "guaranteed", D("1"), specs, [], pol1, marks1);
        var inst1OtherMarks = ThermalTollExtrinsicInstrument.Compose(id1, terms, initial, supplied, env.RightSpec, env.PowerQuote, env.FuelQuote, "guaranteed", D("1"), specs, [], pol1, marks2);
        var inst2 = ThermalTollExtrinsicInstrument.Compose(Guid.NewGuid(), terms, initial, supplied, env.RightSpec, env.PowerQuote, env.FuelQuote, "guaranteed", D("1"), specs, [new("access_fee", D("-1"), D("250"), feePayAt, ValueTimingKind.UtcPaymentDay)], pol2, marks1);
        var inst3 = ThermalTollExtrinsicInstrument.Compose(Guid.NewGuid(), terms, initial, supplied, env.RightSpec, env.PowerQuote, env.FuelQuote, "guaranteed", D("1"), specs, [], pol3, marks1);

        // Verify D417 composition & InstrumentIdentityMap.Retain across all 3 models (with and without access fee side).
        var map = new InstrumentIdentityMap(env.Fixture.Revision.CatalogId);
        var r1 = map.Retain(inst1);
        var r2 = map.Retain(inst2);
        var r3 = map.Retain(inst3);
        Equal(inst1.Id, r1.Id, "InstrumentIdentityMap retains 1F spark instrument");
        Equal(inst2.Id, r2.Id, "InstrumentIdentityMap retains 2F lattice instrument with access fee");
        Equal(inst3.Id, r3.Id, "InstrumentIdentityMap retains 2F LSMC instrument");
        Reject("instrument_identity", () => map.Retain(inst1Dup));
        Equal(DefinitionIdentity.For(inst1), DefinitionIdentity.For(inst1Dup), "identical economics share canonical DefinitionIdentity");
        if (DefinitionIdentity.For(inst1) == DefinitionIdentity.For(inst1DiffSupplied))
            throw new Exception("Distinct SuppliedDispatch schedules must produce distinct DefinitionIdentity (Finding #7).");
        if (DefinitionIdentity.For(inst1) == DefinitionIdentity.For(inst2))
            throw new Exception("Distinct models/fees must have distinct DefinitionIdentity.");
        if (inst1.PricingBindingIdentity == inst1OtherMarks.PricingBindingIdentity)
            throw new Exception("Distinct vol marks must produce distinct PricingBindingIdentity.");

        // Regression (Adversarial Finding #6): upfront access fee before Intervals[0].Start bounds ValuationTimeDependency
        // and past access fee before CalculationAt refuses with operating_delivery_lifecycle.
        var upfrontFeeDay = new DateTimeOffset(new DateOnly(2040, 12, 20).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc));
        var upfrontInst = ThermalTollExtrinsicInstrument.Compose(
            Guid.NewGuid(), terms, initial, supplied, env.RightSpec, env.PowerQuote, env.FuelQuote, "guaranteed", D("1"), specs,
            [new("access_fee", D("-1"), D("250"), upfrontFeeDay, ValueTimingKind.UtcPaymentDay)], pol1, marks1);
        var disc = new ExplicitDiscounting(D("1"), DiscountFactorSource.Undiscounted);
        var decl = upfrontInst.Declare(new UnitValuationContext(env.Snapshot, new ValuationSetup(
            ValuationMeasure.PresentValue, ImmutableDictionary<Guid, FuturesMarketBinding>.Empty, disc)));
        var expectedFeeBoundary = PaymentDatePolicy.OverdueBoundary(upfrontFeeDay);
        Equal((DateTimeOffset?)expectedFeeBoundary, decl.Time.To, "ValuationTimeDependency ends at earliest upfront access-fee overdue boundary");

        var pastFeeDay = new DateTimeOffset(new DateOnly(2040, 11, 15).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc));
        var pastFeeInst = ThermalTollExtrinsicInstrument.Compose(
            Guid.NewGuid(), terms, initial, supplied, env.RightSpec, env.PowerQuote, env.FuelQuote, "guaranteed", D("1"), specs,
            [new("access_fee", D("-1"), D("250"), pastFeeDay, ValueTimingKind.UtcPaymentDay)], pol1, marks1);
        Reject("operating_delivery_lifecycle", () => env.Evaluate(pastFeeInst));

        // Started-term refusal.
        var startedEnv = ThermalEnv.Create("44", "5", valuationAt: specs[0].Interval.Start);
        var startedTerms = startedEnv.BuildTerms();
        var (startedSpecs, startedSupplied, startedInitial) = startedEnv.BuildHorizon(6, elapsedMinutes: 300);
        var startedInst = ThermalTollExtrinsicInstrument.Compose(Guid.NewGuid(), startedTerms, startedInitial, startedSupplied, startedEnv.RightSpec, startedEnv.PowerQuote, startedEnv.FuelQuote,
            "guaranteed", default, startedSpecs, [], pol1, startedEnv.Marks("0.40", "0.25", "0.30"));
        Reject("operating_delivery_lifecycle", () => startedEnv.Evaluate(startedInst));

        // Zero-silent-default policy & mark refusals.
        Reject("thermal_toll_extrinsic_policy", () => ThermalTollExtrinsicPolicy.ForOneFactorSparkLattice(new(D("-0.1"), 3)).Validate());
        Reject("thermal_toll_extrinsic_policy", () => ThermalTollExtrinsicPolicy.ForOneFactorSparkLattice(new(D("50.1"), 3)).Validate());
        Reject("thermal_toll_extrinsic_policy", () => ThermalTollExtrinsicPolicy.ForOneFactorSparkLattice(new(D("2"), 1)).Validate());
        Reject("thermal_toll_extrinsic_policy", () => ThermalTollExtrinsicPolicy.ForOneFactorSparkLattice(new(D("2"), 10)).Validate());
        Reject("thermal_toll_extrinsic_policy", () => ThermalTollExtrinsicPolicy.ForTwoFactorLattice(new(D("-1"), D("1"), 3)).Validate());
        Reject("thermal_toll_extrinsic_policy", () => ThermalTollExtrinsicPolicy.ForTwoFactorLsmc(new(D("2"), D("1"), 3, 255, 1, 2)).Validate());
        Reject("thermal_toll_extrinsic_policy", () => ThermalTollExtrinsicPolicy.ForTwoFactorLsmc(new(D("2"), D("1"), 3, 32, 1, 2)).Validate());
        Reject("thermal_toll_extrinsic_policy", () => ThermalTollExtrinsicPolicy.ForTwoFactorLsmc(new(D("2"), D("1"), 3, 256, 1, 3)).Validate());
        Reject("thermal_toll_extrinsic_policy", () => new ThermalTollExtrinsicPolicy(
            ThermalTollExtrinsicPolicy.OneFactorSparkLatticeDp, ThermalTollExtrinsicPolicy.DayCountActual365,
            ThermalTollExtrinsicPolicy.TwoFactorLatticeNumericalPolicy, new(D("2"), 3), null, null).Validate());
        Reject("thermal_toll_extrinsic_policy", () => new ThermalTollExtrinsicPolicy(
            ThermalTollExtrinsicPolicy.SuppliedPlan, ThermalTollExtrinsicPolicy.DayCountActual365,
            ThermalTollExtrinsicPolicy.OneFactorSparkNumericalPolicy, null, null, null).Validate());

        // Missing marks refusal at valuation time.
        var unmarked = ThermalTollExtrinsicInstrument.Compose(Guid.NewGuid(), terms, initial, supplied, env.RightSpec, env.PowerQuote, env.FuelQuote, "guaranteed", default, specs, [], pol1, null);
        Reject("thermal_toll_extrinsic_marks", () => env.Evaluate(unmarked));

        // Missing correlation mark refusal at composition time.
        var noCorrMarks = new ThermalTollExtrinsicMarks(marks1.Volatilities, [], ExerciseMarks.HeldLogReturn);
        Reject("thermal_toll_extrinsic_marks", () => ThermalTollExtrinsicInstrument.Compose(
            Guid.NewGuid(), terms, initial, supplied, env.RightSpec, env.PowerQuote, env.FuelQuote, "guaranteed", default, specs, [], pol1, noCorrMarks));
    }
    private static void ThermalScenarios()
    {
        var env = ThermalEnv.Create("50", "3");
        var plant = env.BuildTerms(minOut: "40", maxOut: "100", rampUp: "30", rampDown: "30",
            startupMax: "40", shutdownMax: "40", minUpHours: 1, minDownHours: 0,
            leadHours: 0, noLoad: "0", startupFuel: "0");
        ThermalScenarioResult Value(ThermalTollTerms terms, ThermalScenarioStep[] steps,
            decimal start = 0, decimal stop = 0, Func<int, string>? available = null)
        {
            var (specs, dispatch, initial) = env.BuildHorizon(steps.Length, availableMw: available);
            return ThermalScenarioToll.Price(terms, initial, dispatch, specs, "consumption", D("0"),
                new ThermalScenarioInputs(3, start, stop, [.. steps]));
        }
        ThermalScenarioStep Step(int i, params ThermalPriceNode[] nodes) =>
            new(env.BuildHorizon(i + 1).Specs[i].Interval.Start, 1, 1, 0, 0, 0, [.. nodes]);
        ThermalPriceNode Price(decimal power, int parent = 0) => new(parent, 1, power, 3);
        var result = Value(plant, [Step(0, Price(50, -1)), Step(1, Price(50)), Step(2, Price(50)),
            Step(3, Price(50))], 30, 20, i => i == 3 ? "0" : "100");
        Equal(3850m, result.OperatingPv, "two directional ramps before an outage");
        Equal(150m, result.ExpectedMwh, "40, 70, 40, off");
        Equal(1m, result.ExpectedStarts, "charged once");
        Equal(1m, result.ExpectedStops, "shutdown charged once");
        Equal(0m, result.ExtrinsicPv, "deterministic price strip");

        var wide = plant with { RampUpMwPerHour = D("60"), RampDownMwPerHour = D("60") };
        var horizon = env.BuildHorizon(4, availableMw: i => i == 3 ? "0" : "100");
        var timings = new ThermalScenarioInputs(3, 0, 0, [Step(0, Price(50, -1)), Step(1, Price(50)),
            Step(2, Price(50)), Step(3, Price(50))]);
        ThermalScenarioResult WithRates(ThermalScenarioInputs inputs) =>
            ThermalScenarioToll.Price(wide, horizon.Initial, horizon.Supplied, horizon.Specs,
                "consumption", D("0"), inputs);
        Equal(180m, WithRates(timings).ExpectedMwh, "full traversal in one hour");
        Equal(150m, WithRates(timings with { RampUpMinutes = 120 }).ExpectedMwh, "two-hour ramp up");
        Equal(150m, WithRates(timings with { RampDownMinutes = 120 }).ExpectedMwh, "two-hour ramp down");
        Equal(180m, WithRates(timings with { RampUpMinutes = 15 }).ExpectedMwh, "respect the facility rate");
        Reject("thermal_scenario_input", () => WithRates(timings with { RampDownMinutes = 0 }));
        var block = plant with { RampUpMwPerHour = D("0"), RampDownMwPerHour = D("0") };
        var bridge = Value(block, [Step(0, Price(50, -1)), Step(1, Price(20)), Step(2, Price(50))], 200);
        Equal(1720m, bridge.OperatingPv, "pay 160 to stay online instead of 200 to restart");
        Equal(1m, bridge.ExpectedStarts, "stay online overnight");
        Equal(2m, Value(block, [Step(0, Price(50, -1)), Step(1, Price(20)), Step(2, Price(50))], 100)
            .ExpectedStarts, "restart when cheaper");
        var option = Value(block, [Step(0, new(-1, .5m, 10, 3), new(-1, .5m, 50, 3))]);
        Equal(520m, option.OperatingPv, "exercise only high branch");
        Equal(240m, option.IntrinsicPv, "optimize on unconditional mean prices");
        Equal(280m, option.ExtrinsicPv, "incremental flexibility");
        var notice = Value(block with { StartupLeadTime = TimeSpan.FromHours(1) },
            [Step(0, Price(10, -1)), Step(1, new(0, .5m, 10, 3), new(0, .5m, 50, 3))]);
        Equal(240m, notice.OperatingPv, "binding start decided before the price fork");
        Equal(1m, notice.ExpectedStarts, "both branches carry the commitment");
        var immediate = block with { StartupLeadTime = TimeSpan.FromHours(1) };
        ThermalScenarioStep[] gap = [Step(0, Price(-10, -1)), Step(1, Price(50)),
            Step(2, Price(-10)), Step(3, Price(50))];
        var restart = Value(immediate, gap, 25, 10);
        Equal(2020m, restart.OperatingPv, "zero minimum downtime permits notice at the shutdown boundary");
        Equal(2m, restart.ExpectedStarts, "a second start requires notice even after a stop");
        Equal(1015m, Value(immediate with { MinimumDownTime = TimeSpan.FromHours(1) }, gap, 25, 10)
            .OperatingPv, "downtime precedes notice");
        Equal(1015m, Value(immediate with { MaximumStarts = 1 }, gap, 25, 10)
            .OperatingPv, "one start cap chooses the last peak");
        Equal(0m, Value(immediate, [Step(0, Price(1000, -1))]).OperatingPv, "no pending notice at inception");
        Reject("thermal_scenario_input", () => Value(block with { StartupLeadTime = TimeSpan.FromMinutes(15) },
            [Step(0, Price(30, -1))]));
        Reject("thermal_scenario_input", () => Value(block,
            [Step(0, new(-1, .5m, 10, 3), new(-1, .5m, 50, 3)), Step(1, Price(40))]));
        var longLead = block with { StartupLeadTime = TimeSpan.FromHours(2) };
        var tree = Value(longLead, [Step(0, Price(10, -1)), Step(1, new(0, .5m, 20, 3), new(0, .5m, 40, 3)),
            Step(2, Price(0, 0), Price(60, 1))]);
        Equal(240m, tree.OperatingPv, "two-hour binding notice across distinct price histories");
        var adjusted = Value(block, [Step(0, Price(50, -1)) with { PowerLossFraction = .1m,
            FuelTransportFraction = .25m, FuelAdder = 1, FuelDiscount = .5m }]);
        Equal(1000m, adjusted.OperatingPv, "net output and delivered fuel with separate discounting");
        Reject("thermal_scenario_input", () => Value(block, [Step(0, new ThermalPriceNode(-1, .9m, 10, 3))]));
        Reject("thermal_scenario_input", () => Value(block, [Step(0, Price(40, -1)), Step(1, Price(40, 1))]));
        Reject("thermal_scenario_input", () => Value(block, [Step(1, Price(40, -1))]));
    }

    private static void DarkSpreadProducts()
    {
        var swap = new DarkSpreadTrade(DarkSpreadKind.Dark, SpreadPayoff.Swap, "USD", 10, 5,
            5, .4m, null, .95m, [new(.5m, 40, 100, null), new(.5m, 100, 100, null)]);
        // One tonne yields two electric MWh. The gross margins are -10 and 50.
        Equal(20m, DarkSpread.Price(swap).ForwardSpread, "coal conversion");
        Equal(142.5m, DarkSpread.Price(swap).PresentValue, "dark swap");
        var call = DarkSpread.Price(swap with { Payoff = SpreadPayoff.Call });
        var put = DarkSpread.Price(swap with { Payoff = SpreadPayoff.Put });
        Equal(213.75m, call.PresentValue, "positive part before expectation");
        Equal(142.5m, call.PresentValue - put.PresentValue, "put-call parity");
        var clean = swap with { Kind = DarkSpreadKind.CleanDark, TonnesCo2PerMwh = .8m,
            Cases = [new(1, 70, 100, 25)] };
        Equal(0m, DarkSpread.Price(clean).ForwardSpread, "clean dark carbon charge");
        Equal(-47.5m, DarkSpread.Price(clean).PresentValue, "negative swap is not floored");
        Equal(47.5m, DarkSpread.Price(clean with { SignedMwh = -10 }).PresentValue, "short");
        Reject("dark_spread_input", () => DarkSpread.Price(clean with { Cases = swap.Cases }));
        Reject("dark_spread_input", () => DarkSpread.Price(swap with { Cases = clean.Cases }));
        Reject("dark_spread_input", () => DarkSpread.Price(swap with { Efficiency = 0 }));
        Reject("dark_spread_input", () => DarkSpread.Price(swap with { Cases = [new(.5m, 1, 1, null)] }));
    }

}
